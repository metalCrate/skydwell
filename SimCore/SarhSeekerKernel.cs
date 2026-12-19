using System;
using SimCore.Contracts;

namespace SimCore;

/// <summary>
/// Pure, stateless, zero-allocation passive SARH seeker kernel. It consumes only
/// the tick's RF bus emissions, physical target descriptors, terrain service,
/// atmosphere model and chaff cloud descriptors. It never reads an illuminator's
/// tracker state or a launcher's TrackSlot.
///
/// Receiver-side modelling conventions shared with <see cref="FrontEndReceiver"/>:
/// binary mainlobe/sidelobe selection (no intra-mainlobe taper), thermal noise
/// k*T0*F*B, coherent processing gain, closed-form Swerling Pd, a single uniform
/// draw for detection, and Cramer-Rao/glint sigmas. The illuminator is eligible
/// when it emits a compatible-band dwell while in STT/RAM mode or a CW/HPRF
/// waveform; the dwell mode is provided alongside the emission because
/// <see cref="RfEmission"/> does not carry <see cref="RfRadarMode"/>.
/// </summary>
public static class SarhSeekerKernel
{
    private const double MinSnrForCramerRao = 1e-3;
    private const double MinSnrLin = 1e-30;
    private const double LosAlpha = 0.25;
    private const double LosRateBeta = 0.03;
    private const double ClosingSmoothing = 0.6;

    public static readonly FrontEndConfig DefaultFrontEndConfig = new()
    {
        FalseAlarmProbabilityPfa = 1e-6,
        CfarReferenceCellsHalfN = 8,
        NonCoherentIntegrationsN = 1,
        MlcNotchHalfWidthMps = 25.0,
        BlindSpeedHalfWidthMps = 5.0,
        MonopulseSlopeKm = 1.6,
        GlintFactor = 0.25,
        LookDownClutterSigma0Lin = 1e-3,
        ChaffInCellRcsM2 = 0.0,
        OriginAltitudeM = 0.0,
    };

    /// <summary>CCM thresholds used when seeker detections are passed through CounterCountermeasureGate (R2-E seeker CCM/DRFM).</summary>
    public static readonly CcmConfig DefaultCcmConfig = new()
    {
        SlbGuardRatioLin = 4.0,
        SlcNullDepthLin = 0.01,
        LeadingEdgeRangeGateM = 75.0,
        RangeRateConsistencyTolMps = 40.0,
        ConicalScanAmSensitivityRad = 0.1,
        CrossEyeAngleScaleRad = 0.05,
        CrossEyePhaseAnomalyTolRad = 0.3,
    };

    /// <summary>True for waveform/mode combinations that can illuminate a SARH target.</summary>
    public static bool IsIlluminatorEligible(in RfEmission emission, RfRadarMode mode, in RfReceiverSpec seekerReceiver,
        bool allowUnmatchedChannel = false)
    {
        if (!Enum.IsDefined(mode) ||
            !Enum.IsDefined(emission.WaveformKind) ||
            !Enum.IsDefined(emission.PrfRegime) ||
            emission.WaveformKind is RfWaveformKind.NoiseJammer or RfWaveformKind.DrfmRepeater or
                RfWaveformKind.PassiveReturn or RfWaveformKind.ReservedSar or RfWaveformKind.ReservedGmti)
        {
            return false;
        }

        bool modeEligible = mode is RfRadarMode.Stt or RfRadarMode.Ram;
        bool waveformEligible = emission.PrfRegime is RfPrfRegime.Cw or RfPrfRegime.Hprf;
        if (!modeEligible && !waveformEligible)
        {
            return false;
        }

        if (!double.IsFinite(emission.PeakPowerW) || emission.PeakPowerW <= 0.0 ||
            !double.IsFinite(emission.CenterFrequencyHz) || emission.CenterFrequencyHz <= 0.0 ||
            !double.IsFinite(emission.BandwidthHz) || emission.BandwidthHz < 0.0)
        {
            return false;
        }

        if (!HasFrequencyOverlap(in emission, in seekerReceiver))
        {
            return false;
        }

        // Tuned frequency/channel-code match: the seeker's tuned carrier must lie within one
        // emission channel bandwidth of the illuminator's centre. A different radar merely
        // overlapping a wide receiver passband is not a valid illuminator unless an explicit
        // flood/HOJ illumination mode bypass is configured.
        if (!allowUnmatchedChannel &&
            Math.Abs(emission.CenterFrequencyHz - seekerReceiver.CenterFrequencyHz) > Math.Max(1.0, emission.BandwidthHz))
        {
            return false;
        }

        return true;
    }

    /// <summary>
    /// Advances one ordnance seeker by one world tick. Returns true when the seeker
    /// detected a gated target return on this tick. Pure: no heap allocation.
    /// </summary>
    public static bool EvaluateSarhSeeker(
        ReadOnlySpan<RfEmission> busEmissions,
        ReadOnlySpan<RfRadarMode> busModes,
        ReadOnlySpan<RfTargetDescriptor> targets,
        ITerrainService terrain,
        in SarhSeekerSpec spec,
        in SarhSeekerState prior,
        in Vec3d missilePosM,
        in Vec3d missileVelMps,
        in Quatd missileBodyToWorld,
        double simTimeS,
        double dt,
        in FrontEndConfig frontEndConfig,
        ReadOnlySpan<ChaffCloudDescriptor> chaffClouds,
        EntityHandle preferredIlluminator,
        ref Xoroshiro128Plus rng,
        out SarhSeekerState next,
        out OrdnanceTrackEstimate estimate,
        out SarhSeekerDiagnostics diagnostics,
        double nominalClosingSpeedMps = 0.0)
    {
        ArgumentNullException.ThrowIfNull(spec);
        ArgumentNullException.ThrowIfNull(terrain);
        if (busModes.Length != busEmissions.Length)
        {
            throw new ArgumentException("Emission mode span must match the emission bus span.", nameof(busModes));
        }

        if (!double.IsFinite(simTimeS) || !double.IsFinite(dt) || dt <= 0.0)
        {
            throw new ArgumentOutOfRangeException(nameof(dt));
        }

        if (!IsFinite(missilePosM) || !IsFinite(missileVelMps))
        {
            throw new ArgumentOutOfRangeException(nameof(missilePosM));
        }

        if (!double.IsFinite(nominalClosingSpeedMps) || nominalClosingSpeedMps < 0.0)
        {
            throw new ArgumentOutOfRangeException(nameof(nominalClosingSpeedMps));
        }

        SarhSeekerDiagnostics diag = default;
        Vec3d missileForward = Normalize(FrameRotation.Rotate(missileBodyToWorld, new Vec3d(1.0, 0.0, 0.0)));
        Vec3d receiveBoresight = ComputeReceiveBoresight(missileForward, in prior, spec.GimbalLimitRad);

        int illumIndex = SelectIllumination(busEmissions, busModes, spec.Receiver, prior.Illuminator, preferredIlluminator,
            spec.FloodIllumination);
        if (illumIndex < 0)
        {
            diag = diag with { IlluminationValid = false };
            next = AdvanceMiss(in prior, spec, simTimeS, dt, clearLatch: false);
            estimate = BuildEstimate(in next, simTimeS);
            diagnostics = diag;
            return false;
        }

        ref readonly RfEmission emission = ref busEmissions[illumIndex];
        RfRadarMode mode = busModes[illumIndex];
        diag = diag with { IlluminationValid = true, Illuminator = emission.Emitter };
        SarhSeekerState latched = prior with
        {
            Illuminator = emission.Emitter,
            CenterFrequencyHz = emission.CenterFrequencyHz,
        };

        // Independent rear/direct reference receiver path. It uses its own
        // pattern and the actual illuminator emission pointing, never the main
        // seeker look direction or the target LOS as a transmitter beam.
        bool rearValid = true;
        double rearPowerW = 0.0;
        double rearRefPathRateMps = 0.0;
        if (spec.RequireRearReference)
        {
            rearValid = EvaluateRearReference(
                in emission,
                busEmissions,
                spec,
                in missilePosM,
                in missileVelMps,
                missileForward,
                terrain,
                frontEndConfig,
                chaffClouds,
                out rearRefPathRateMps,
                out rearPowerW,
                out bool rearBand,
                out bool rearHorizon,
                out bool rearTerrain);
            diag = diag with
            {
                RearReferenceRequired = true,
                RearReferenceValid = rearValid,
                RearReferencePowerW = rearPowerW,
                CulledBand = diag.CulledBand || rearBand,
                CulledHorizon = diag.CulledHorizon || rearHorizon,
                CulledTerrain = diag.CulledTerrain || rearTerrain,
                RearReferencePathRateMps = rearRefPathRateMps,
            };
            latched = latched with { RearReferenceValid = rearValid };
            if (!rearValid)
            {
                next = AdvanceMiss(in latched, spec, simTimeS, dt, clearLatch: false);
                estimate = BuildEstimate(in next, simTimeS);
                diagnostics = diag with { Detected = false };
                return false;
            }
        }
        else
        {
            latched = latched with { RearReferenceValid = false };
        }

        bool trackingAssociation = prior.Target != default &&
            (prior.Phase is SarhSeekerPhase.Locked or SarhSeekerPhase.Coasting ||
             (prior.Phase == SarhSeekerPhase.Lost && LengthSq(prior.LosDirWorld) > 0.5));
        bool gateDoppler = trackingAssociation;
        double trackedPathRate = prior.TrackedPathRateMps;

        SarhTargetReturn bestReturn = default;
        SarhSeekerDiagnostics bestDiag = diag;
        bool anyDetected = false;
        int evaluated = 0;
        double bestProcessed = double.NegativeInfinity;
        for (int i = 0; i < targets.Length; i++)
        {
            ref readonly RfTargetDescriptor target = ref targets[i];
            if (target.Target == emission.Emitter || target.Target == default)
            {
                continue;
            }

            evaluated++;
            SarhSeekerDiagnostics candDiag = EvaluateTarget(
                in emission,
                in target,
                spec,
                in missilePosM,
                in missileVelMps,
                missileForward,
                receiveBoresight,
                terrain,
                frontEndConfig,
                chaffClouds,
                busEmissions,
                gateDoppler,
                trackedPathRate,
                ref rng,
                diag,
                out SarhTargetReturn candReturn);
            if (candReturn.Detected)
            {
                if (!anyDetected || candReturn.ProcessedSignalW > bestProcessed)
                {
                    anyDetected = true;
                    bestProcessed = candReturn.ProcessedSignalW;
                    bestReturn = candReturn;
                    bestDiag = candDiag;
                }
            }
            else if (!anyDetected && evaluated == 1)
            {
                bestDiag = candDiag;
            }
        }

        diag = bestDiag with { CandidatesEvaluated = evaluated, Detected = anyDetected };
        if (!anyDetected)
        {
            next = AdvanceMiss(in latched, spec, simTimeS, dt, clearLatch: false);
            estimate = BuildEstimate(in next, simTimeS);
            diagnostics = diag;
            return false;
        }

        // All candidates passing the physical gimbal/antenna and Doppler gates compete on
        // processed signal; the prior track has no EntityHandle identity privilege, so a
        // stronger gate-matched scatterer (resolved chaff, decoy or wingman) can capture lock.
        // Gate continuity around the tracked path rate stands in for the range/angle track gate.
        diag = diag with { EvaluatedTarget = bestReturn.Target };
        double wavelength = RfMath.SpeedOfLightMps / emission.CenterFrequencyHz;
        double measuredPathRate = -wavelength * bestReturn.DopplerMeasuredHz;

        bool sameTargetPrior = prior.Target == bestReturn.Target && prior.Target != default &&
            LengthSq(prior.LosDirWorld) > 0.5;
        Vec3d losDir;
        Vec3d losRate;
        double dtDetect = simTimeS - prior.LastDetectTimeS;
        if (sameTargetPrior && dtDetect > 1e-6)
        {
            Vec3d predicted = RotateLos(prior.LosDirWorld, prior.LosRateWorldRadps, dtDetect);
            losDir = Normalize(Add(predicted, Scale(Sub(bestReturn.LosUnitMeasuredWorld, predicted), LosAlpha)));
            Vec3d innov = Cross(predicted, bestReturn.LosUnitMeasuredWorld);
            losRate = Add(prior.LosRateWorldRadps, Scale(innov, LosRateBeta / dtDetect));
            losRate = Sub(losRate, Scale(losDir, Dot(losRate, losDir)));
        }
        else
        {
            losDir = bestReturn.LosUnitMeasuredWorld;
            losRate = sameTargetPrior ? prior.LosRateWorldRadps : default;
            losRate = Sub(losRate, Scale(losDir, Dot(losRate, losDir)));
        }

        // Range-free closing-velocity estimate for PN, from measurable seeker
        // observables only. measuredPathRate = -lambda * Doppler_front is the
        // measured bistatic range rate of the target return; no ground-truth
        // platform velocity or un-noised LOS unit vector enters this estimate.
        double closingSpeed = 0.0;
        if (spec.RequireRearReference)
        {
            // The receiver mixer beats the front target return against the
            // direct rear reference. Subtracting the measured reference path
            // rate cancels the illuminator's motion and leaves -2 * Leg-2
            // closing speed for a forward engagement.
            double vcEstimate = -0.5 * (measuredPathRate - rearRefPathRateMps);
            if (!double.IsFinite(vcEstimate))
            {
                vcEstimate = 0.0;
            }

            vcEstimate = Math.Max(0.0, vcEstimate);
            closingSpeed = sameTargetPrior
                ? (ClosingSmoothing * vcEstimate) + ((1.0 - ClosingSmoothing) * prior.ClosingSpeedMps)
                : vcEstimate;
        }
        else if (nominalClosingSpeedMps > 0.0)
        {
            // Pure angle-only seeker with no Doppler speed estimator: emit zero
            // measured closure so StepGuided uses guidance.NominalClosingSpeedMps.
            closingSpeed = 0.0;
        }
        else
        {
            // No rear reference and no nominal fallback: the front-dish Doppler
            // is the only speed observable, approximating forward-engagement
            // closure as -0.5 * measuredPathRate.
            double vcEstimate = -0.5 * measuredPathRate;
            if (!double.IsFinite(vcEstimate))
            {
                vcEstimate = 0.0;
            }

            vcEstimate = Math.Max(0.0, vcEstimate);
            closingSpeed = sameTargetPrior
                ? (ClosingSmoothing * vcEstimate) + ((1.0 - ClosingSmoothing) * prior.ClosingSpeedMps)
                : vcEstimate;
        }

        if (!double.IsFinite(closingSpeed) || closingSpeed < 0.0)
        {
            closingSpeed = 0.0;
        }

        next = new SarhSeekerState(
            SarhSeekerPhase.Locked,
            emission.Emitter,
            bestReturn.Target,
            emission.CenterFrequencyHz,
            simTimeS,
            measuredPathRate,
            bestReturn.DopplerMeasuredHz,
            losDir,
            losRate,
            closingSpeed,
            0.0,
            bestReturn.SnrLin,
            bestReturn.SinrLin,
            spec.RequireRearReference ? true : false);
        estimate = BuildEstimate(in next, simTimeS);
        diagnostics = diag;
        return true;
    }

    /// <summary>
    /// Builds the range-free PN/APN guidance estimate from the seeker's filtered
    /// LOS direction, LOS angular rate and observable closing-speed estimate.
    /// The returned estimate is always <see cref="OrdnanceTrackKind.AngleRateOnly"/>
    /// with zero Cartesian fields: no target range or world position/velocity is
    /// synthesized for an unobservable CW/HPRF return. Returns default outside
    /// the Locked and Coasting phases.
    /// </summary>
    public static OrdnanceTrackEstimate BuildEstimate(
        in SarhSeekerState state,
        double simTimeS)
    {
        if (state.Phase is not (SarhSeekerPhase.Locked or SarhSeekerPhase.Coasting))
        {
            return default;
        }

        double elapsed = Math.Max(0.0, simTimeS - state.LastDetectTimeS);
        Vec3d losDir = Normalize(RotateLos(state.LosDirWorld, state.LosRateWorldRadps, elapsed));
        if (!IsFinite(losDir) || LengthSq(losDir) <= 0.5 ||
            !IsFinite(state.LosRateWorldRadps) || !double.IsFinite(state.ClosingSpeedMps))
        {
            return default;
        }

        // Keep the LOS rate orthogonal to the (propagated) LOS direction.
        Vec3d losRate = Sub(state.LosRateWorldRadps, Scale(losDir, Dot(state.LosRateWorldRadps, losDir)));
        if (!IsFinite(losRate))
        {
            return default;
        }

        return OrdnanceTrackEstimate.FromAngleRate(
            losDir,
            losRate,
            state.ClosingSpeedMps,
            ClosingSpeedSource.MeasuredDoppler);
    }

    /// <summary>
    /// Selects the illumination emission deterministically: the latched emitter
    /// if still eligible, else the preferred launcher hint, else the first
    /// eligible bus emission. Exposed so <see cref="SimWorld"/> can build the
    /// seeker's chaff-partitioned target pool against the same actual dwell.
    /// </summary>
    public static int SelectIllumination(
        ReadOnlySpan<RfEmission> bus,
        ReadOnlySpan<RfRadarMode> modes,
        RfReceiverSpec receiver,
        EntityHandle latched,
        EntityHandle preferred,
        bool allowUnmatchedChannel = false)
    {
        if (modes.Length != bus.Length)
        {
            throw new ArgumentException("Emission mode span must match the emission bus span.", nameof(modes));
        }

        if (latched != default)
        {
            for (int i = 0; i < bus.Length; i++)
            {
                if (bus[i].Emitter == latched && IsIlluminatorEligible(in bus[i], modes[i], in receiver, allowUnmatchedChannel))
                {
                    return i;
                }
            }
        }

        if (preferred != default && preferred != latched)
        {
            for (int i = 0; i < bus.Length; i++)
            {
                if (bus[i].Emitter == preferred && IsIlluminatorEligible(in bus[i], modes[i], in receiver, allowUnmatchedChannel))
                {
                    return i;
                }
            }
        }

        for (int i = 0; i < bus.Length; i++)
        {
            if (IsIlluminatorEligible(in bus[i], modes[i], in receiver, allowUnmatchedChannel))
            {
                return i;
            }
        }

        return -1;
    }

    private static SarhSeekerState AdvanceMiss(in SarhSeekerState prior, in SarhSeekerSpec spec, double simTimeS, double dt, bool clearLatch)
    {
        if (clearLatch)
        {
            return default;
        }

        if (prior.Phase is SarhSeekerPhase.Locked or SarhSeekerPhase.Coasting or SarhSeekerPhase.Lost)
        {
            double elapsed = simTimeS - prior.LastDetectTimeS;
            if (elapsed >= spec.DropThresholdS)
            {
                return default;
            }

            if (elapsed >= spec.CoastDurationS)
            {
                return prior with { Phase = SarhSeekerPhase.Lost };
            }

            return prior with { Phase = SarhSeekerPhase.Coasting };
        }

        return prior with { Phase = SarhSeekerPhase.Searching };
    }

    private struct SarhTargetReturn
    {
        public bool Detected;
        public EntityHandle Target;
        public double ProcessedSignalW;
        public double SnrLin;
        public double SinrLin;
        public double DopplerMeasuredHz;
        public Vec3d LosUnitMeasuredWorld;
    }

    private static SarhSeekerDiagnostics EvaluateTarget(
        in RfEmission emission,
        in RfTargetDescriptor target,
        in SarhSeekerSpec spec,
        in Vec3d missilePosM,
        in Vec3d missileVelMps,
        Vec3d missileForward,
        Vec3d receiveBoresightWorld,
        ITerrainService terrain,
        in FrontEndConfig frontEndConfig,
        ReadOnlySpan<ChaffCloudDescriptor> chaffClouds,
        ReadOnlySpan<RfEmission> busEmissions,
        bool gateDoppler,
        double trackedPathRate,
        ref Xoroshiro128Plus rng,
        in SarhSeekerDiagnostics baseDiag,
        out SarhTargetReturn ret)
    {
        ret = default;
        SarhSeekerDiagnostics diag = baseDiag with
        {
            EvaluatedTarget = target.Target,
            CulledBand = false,
            CulledGimbal = false,
            CulledHorizon = false,
            CulledTerrain = false,
            CulledPower = false,
            CulledDopplerGate = false,
            CulledMinClosing = false,
            CulledMlc = false,
        };

        Vec3d txPos = emission.PositionM;
        Vec3d txVel = emission.VelocityMps;
        Vec3d tPos = target.PositionM;
        Vec3d tVel = target.VelocityMps;
        Vec3d rel1 = Sub(tPos, txPos);
        Vec3d rel2 = Sub(tPos, missilePosM);
        double r1 = Length(rel1);
        double r2 = Length(rel2);
        if (r1 <= 1e-6 || r2 <= 1e-6 || !IsFinite(rel1) || !IsFinite(rel2))
        {
            return diag with { CulledPower = true };
        }

        Vec3d u1 = Scale(rel1, 1.0 / r1);
        Vec3d u2 = Scale(rel2, 1.0 / r2);
        Vec3d beamDir = Normalize(emission.BeamDirection);
        if (LengthSq(beamDir) <= 0.5)
        {
            return diag with { CulledPower = true };
        }

        // Leg 1 transmit gain from the ACTUAL emitted boresight (C.1/C.2) through the
        // shared frozen off-boresight taper.
        double txDot = Dot(beamDir, u1);
        RfAntennaPattern emissionPattern = emission.Antenna;
        double txGain = RfCulling.EvaluateAntennaGainLin(in emissionPattern, txDot);
        diag = diag with { TxGainLin = txGain };
        if (!double.IsFinite(txGain) || txGain <= 0.0)
        {
            return diag with { CulledPower = true };
        }

        // Leg 2 hard gimbal bound is measured from missile body +X. The receive
        // mainlobe follows the tracked gimbal steering direction (clamped to the
        // gimbal cone, or body +X while searching), not the airframe nose.
        double forwardDot = Math.Clamp(Dot(missileForward, u2), -1.0, 1.0);
        double offBoresight = Math.Acos(forwardDot);
        if (offBoresight > spec.GimbalLimitRad + 1e-12)
        {
            return diag with { CulledGimbal = true };
        }

        double rxHalfBeam = spec.Receiver.Antenna.HalfBeamwidthRad;
        double rxMain = spec.Receiver.Antenna.MainlobeGainLin;
        double rxSide = spec.Receiver.Antenna.SidelobeGainLin;
        double receiveDot = Dot(receiveBoresightWorld, u2);
        RfAntennaPattern seekerPattern = spec.Receiver.Antenna;
        double rxGain = RfCulling.EvaluateAntennaGainLin(in seekerPattern, receiveDot);
        diag = diag with { RxGainLin = rxGain };
        if (!double.IsFinite(rxGain) || rxGain <= 0.0)
        {
            return diag with { CulledPower = true };
        }

        double originAlt = frontEndConfig.OriginAltitudeM;
        double txAlt = txPos.Z + originAlt;
        double tgtAlt = tPos.Z + originAlt;
        double mslAlt = missilePosM.Z + originAlt;
        if (r1 > RfMath.ComputeRadioHorizonM(txAlt, tgtAlt) ||
            r2 > RfMath.ComputeRadioHorizonM(tgtAlt, mslAlt))
        {
            return diag with { CulledHorizon = true };
        }

        if (terrain.RaycastLos(txPos, tPos).Occluded ||
            terrain.RaycastLos(tPos, missilePosM).Occluded)
        {
            return diag with { CulledTerrain = true };
        }

        double f = emission.CenterFrequencyHz;
        double l1Atm = RfMath.ComputeAtmosphericLossLin(r1, f, 0.5 * (txAlt + tgtAlt), twoWay: false);
        double l2Atm = RfMath.ComputeAtmosphericLossLin(r2, f, 0.5 * (tgtAlt + mslAlt), twoWay: false);
        // Unified 3F-1 chaff chord extinction on both legs. A resolved chaff
        // descriptor's own cloud is excluded from both legs so its return is
        // not attenuated by the cloud that produced it.
        EntityHandle excludeCloud = target.Target;
        double l1Chaff = ChaffObscuration.ComputeChaffPathAttenuationLin(
            txPos, tPos, f, chaffClouds, ChaffObscuration.DefaultMaxOpticalDepth, excludeCloud);
        double l2Chaff = ChaffObscuration.ComputeChaffPathAttenuationLin(
            tPos, missilePosM, f, chaffClouds, ChaffObscuration.DefaultMaxOpticalDepth, excludeCloud);
        diag = diag with
        {
            Leg1AtmLossLin = l1Atm,
            Leg2AtmLossLin = l2Atm,
            Leg1ChaffLossLin = l1Chaff,
            Leg2ChaffLossLin = l2Chaff,
        };

        // Bistatic RCS from the target aspect toward both endpoints.
        Quatd bodyInverse = FrameRotation.Inverse(target.BodyToWorld);
        Vec3d txDirLocal = Normalize(FrameRotation.Rotate(bodyInverse, Scale(u1, -1.0)));
        Vec3d rxDirLocal = Normalize(FrameRotation.Rotate(bodyInverse, Scale(u2, -1.0)));
        if (LengthSq(txDirLocal) <= 0.5 || LengthSq(rxDirLocal) <= 0.5)
        {
            return diag with { CulledPower = true };
        }

        RcsProfile rcsProfile = target.Rcs;
        double sigmaB;
        try
        {
            sigmaB = RfMath.QueryRcsM2(in rcsProfile, txDirLocal, rxDirLocal, emission.Band);
        }
        catch (ArgumentException)
        {
            return diag with { CulledPower = true };
        }

        double totalLoss = emission.SystemLossLin * spec.Receiver.SystemLossLin * l1Atm * l2Atm * l1Chaff * l2Chaff;
        double wavelength = RfMath.SpeedOfLightMps / f;
        double receivedW = RfMath.ComputeBistaticReceivedPowerW(
            emission.PeakPowerW,
            txGain,
            rxGain,
            wavelength,
            sigmaB,
            txPos,
            tPos,
            missilePosM,
            totalLoss);
        diag = diag with
        {
            ReceivedPowerW = receivedW,
            BistaticRcsM2 = sigmaB,
            TotalLossLin = totalLoss,
        };
        if (!double.IsFinite(receivedW) || receivedW < spec.Receiver.MinDetectableSignalW)
        {
            return diag with { CulledPower = true };
        }

        // Bistatic path-rate and Doppler: f_d = -[(v_t-v_tx).u1 + (v_t-v_msl).u2]/lambda.
        Vec3d relVTx = Sub(tVel, txVel);
        Vec3d relVMsl = Sub(tVel, missileVelMps);
        double leg1Rate = Dot(relVTx, u1);
        double leg2Rate = Dot(relVMsl, u2);
        double pathRate = leg1Rate + leg2Rate;
        double trueDopplerHz = -pathRate / wavelength;
        diag = diag with { PathRateMps = pathRate, DopplerHz = trueDopplerHz };

        if (gateDoppler && Math.Abs(pathRate - trackedPathRate) > spec.DopplerGateHalfWidthMps)
        {
            return diag with { CulledDopplerGate = true };
        }

        double closingSpeed = -pathRate;
        if (spec.MinClosingSpeedMps > 0.0 && closingSpeed < spec.MinClosingSpeedMps)
        {
            return diag with { CulledMinClosing = true };
        }

        double processingGain = ComputeCoherentProcessingGain(in emission);
        double pulseCompGain = emission.Coherence == RfCoherenceMode.NonCoherent
            ? 1.0
            : Math.Max(1.0, emission.BandwidthHz * emission.PulseWidthS);
        double cpiTimeS = Math.Max(1e-6, emission.DwellS > 0.0 ? emission.DwellS : 1e-3);
        double effBwHz = Math.Max(spec.Receiver.BandwidthHz, emission.BandwidthHz);

        // Look-down ground clutter and MLC notch along Leg 2, consistent with
        // FrontEndReceiver's monostatic formula but evaluated on the bistatic link.
        double clutterPowerW = 0.0;
        if (u2.Z < -1e-4 && !frontEndConfig.BypassCoherentFilter && frontEndConfig.LookDownClutterSigma0Lin > 0.0)
        {
            double groundRadialBistatic = 0.5 * Dot(tVel, Add(u1, u2));
            double rangeCellM = 0.5 * RfMath.SpeedOfLightMps / effBwHz;
            double patchRcs = frontEndConfig.LookDownClutterSigma0Lin *
                (2.0 * r2 * rxHalfBeam) * rangeCellM;
            double rawClutterW = RfMath.ComputeBistaticReceivedPowerW(
                emission.PeakPowerW,
                txGain,
                rxGain,
                wavelength,
                patchRcs,
                txPos,
                tPos,
                missilePosM,
                totalLoss);
            if (spec.Receiver.Coherence == RfCoherenceMode.NonCoherent)
            {
                clutterPowerW += rawClutterW * processingGain;
            }
            else
            {
                if (Math.Abs(groundRadialBistatic) <= frontEndConfig.MlcNotchHalfWidthMps)
                {
                    return diag with { CulledMlc = true };
                }

                clutterPowerW += rawClutterW * (rxSide / rxMain) * pulseCompGain;
            }
        }

        // In-band wideband noise jamming received on the seeker's own gimballed
        // aperture, with the same horizon, terrain, atmosphere and chaff path
        // constraints as the target return.
        double totalJamNoiseW = 0.0;
        for (int j = 0; j < busEmissions.Length; j++)
        {
            ref readonly RfEmission jam = ref busEmissions[j];
            if (jam.WaveformKind != RfWaveformKind.NoiseJammer || !HasFrequencyOverlap(in jam, spec.Receiver))
            {
                continue;
            }
            totalJamNoiseW += ComputeJammerNoiseW(
                in jam,
                in missilePosM,
                receiveBoresightWorld,
                spec.Receiver.Antenna,
                terrain,
                spec.Receiver,
                in frontEndConfig,
                chaffClouds,
                originAlt);
        }

        // Bistatic equivalent of same-cell chaff interference. The unified partition
        // stamps per-target same-cell chaff RCS on the descriptor after dipole
        // resonance at the illuminator carrier and coherent Doppler decorrelation;
        // it is added at the target's bistatic range/gains as a consistent
        // approximation to an in-cell chaff return. A cloud is either in this cell
        // or a resolved target descriptor, never both, so there is no double count.
        if (!double.IsFinite(target.InCellChaffRcsM2) || target.InCellChaffRcsM2 < 0.0 ||
            !double.IsFinite(frontEndConfig.ChaffInCellRcsM2) || frontEndConfig.ChaffInCellRcsM2 < 0.0)
        {
            throw new ArgumentOutOfRangeException(nameof(target), "In-cell chaff RCS must be finite and nonnegative.");
        }

        double inCellChaffRcsM2 = target.InCellChaffRcsM2 + frontEndConfig.ChaffInCellRcsM2;
        double chaffCellPowerW = inCellChaffRcsM2 > 0.0
            ? RfMath.ComputeBistaticReceivedPowerW(
                emission.PeakPowerW,
                txGain,
                rxGain,
                wavelength,
                inCellChaffRcsM2,
                txPos,
                tPos,
                missilePosM,
                totalLoss) * processingGain
            : 0.0;

        double thermalNoiseW = RfMath.ComputeThermalNoisePowerW(spec.Receiver.NoiseFigureLin, spec.Receiver.BandwidthHz);
        double cfarLossLin = ComputeCfarLossLin(
            frontEndConfig.CfarReferenceCellsHalfN,
            frontEndConfig.FalseAlarmProbabilityPfa,
            frontEndConfig.BypassCfarThreshold);
        double signalProcessedW = receivedW * processingGain;
        double snrLin = signalProcessedW / thermalNoiseW;
        double interferenceW = thermalNoiseW + totalJamNoiseW + clutterPowerW + chaffCellPowerW;
        double sinrLin = signalProcessedW / (cfarLossLin * Math.Max(MinSnrLin, interferenceW));
        double pd = frontEndConfig.BypassCfarThreshold
            ? 1.0
            : FrontEndReceiver.ComputeDetectionProbabilityPd(
                sinrLin,
                frontEndConfig.FalseAlarmProbabilityPfa,
                target.SwerlingCase,
                frontEndConfig.NonCoherentIntegrationsN);
        double draw = NextUnitDouble(ref rng);
        bool detected = draw < pd;
        diag = diag with
        {
            ProcessedSignalW = signalProcessedW,
            SnrLin = snrLin,
            SinrLin = sinrLin,
            Pd = pd,
            Draw = draw,
            Detected = detected,
        };

        double crSnr = Math.Max(MinSnrForCramerRao, sinrLin);
        double km = Math.Max(0.5, frontEndConfig.MonopulseSlopeKm);
        double sigmaThetaThermal = (2.0 * rxHalfBeam) / (km * Math.Sqrt(2.0 * crSnr));
        double sigmaGlint = (frontEndConfig.GlintFactor * target.PhysicalLengthM) / r2;
        double sigmaTheta = Math.Max(
            FrontEndReceiver.MinAngleSigmaRad,
            Math.Sqrt((sigmaThetaThermal * sigmaThetaThermal) + (sigmaGlint * sigmaGlint)));
        double sigmaVr = wavelength / (2.0 * cpiTimeS * Math.Sqrt(2.0 * crSnr));
        double sigmaDoppler = Math.Max(FrontEndReceiver.MinDopplerSigmaHz, (2.0 * sigmaVr) / wavelength);
        diag = diag with { AngleSigmaRad = sigmaTheta, DopplerSigmaHz = sigmaDoppler };
        if (!detected)
        {
            return diag;
        }

        double trueAz = Math.Atan2(u2.Y, u2.X);
        double trueEl = Math.Atan2(u2.Z, Math.Sqrt((u2.X * u2.X) + (u2.Y * u2.Y)));
        double azMeasured = trueAz + (NextGaussian(ref rng) * sigmaTheta);
        double elMeasured = trueEl + (NextGaussian(ref rng) * sigmaTheta);
        double dopplerMeasured = trueDopplerHz + (NextGaussian(ref rng) * sigmaDoppler);
        bool rangeValid = emission.PrfRegime is RfPrfRegime.Lprf or RfPrfRegime.Mprf;
        bool dopplerValid = spec.Receiver.Coherence == RfCoherenceMode.CoherentPulseDoppler;

        // R2-E seeker CCM/DRFM: consume collocated repeater/noise-jammer deception only as
        // measured observables, then run the resulting seeker detection through the shared
        // CounterCountermeasureGate. Emitter identity is never consulted; association is by
        // in-band arrival inside the seeker receive mainlobe and collocated with the target return.
        bool ccmDeceptionObserved = false;
        RfDeceptionParams ccmDeception = default;
        double cosRxHalfBeam = Math.Cos(rxHalfBeam);
        for (int j = 0; j < busEmissions.Length; j++)
        {
            ref readonly RfEmission jam = ref busEmissions[j];
            if (jam.WaveformKind is not (RfWaveformKind.DrfmRepeater or RfWaveformKind.NoiseJammer) ||
                !HasFrequencyOverlap(in jam, spec.Receiver))
            {
                continue;
            }

            double jdx = jam.PositionM.X - missilePosM.X;
            double jdy = jam.PositionM.Y - missilePosM.Y;
            double jdz = jam.PositionM.Z - missilePosM.Z;
            double jLenSq = (jdx * jdx) + (jdy * jdy) + (jdz * jdz);
            if (jLenSq <= 1e-6)
            {
                continue;
            }

            Vec3d jDir = Scale(new Vec3d(jdx, jdy, jdz), 1.0 / Math.Sqrt(jLenSq));
            if (Dot(jDir, receiveBoresightWorld) < cosRxHalfBeam || Dot(jDir, u2) < cosRxHalfBeam)
            {
                continue;
            }

            ccmDeceptionObserved = true;
            ccmDeception = jam.WaveformKind == RfWaveformKind.DrfmRepeater
                ? jam.Deception
                : jam.Deception with { RangeOffsetM = 0.0, DopplerOffsetMps = 0.0 };
            break;
        }

        double measuredQAnomalyRad = 0.0;
        if (ccmDeceptionObserved && ccmDeception.CrossEyeGainRatio > 0.0)
        {
            measuredQAnomalyRad = ccmDeception.CrossEyePhaseRad - Math.PI;
            measuredQAnomalyRad %= 2.0 * Math.PI;
            if (measuredQAnomalyRad > Math.PI)
            {
                measuredQAnomalyRad -= 2.0 * Math.PI;
            }
            else if (measuredQAnomalyRad < -Math.PI)
            {
                measuredQAnomalyRad += 2.0 * Math.PI;
            }
        }

        // Convert the authored bistatic path-rate offset V into the shared gate's monostatic
        // radial-velocity convention: gate Doppler shift = -2*Vg/lambda_rx. Passing
        // Vg = 0.5*V*f_emission/f_receiver makes the shift -V/lambda_emission, so the seeker's
        // measured path rate (-lambda_emission*Doppler) shifts by +V, including when the
        // receiver center frequency differs from the emission carrier.
        double vgpoGateOffsetMps = ccmDeceptionObserved
            ? 0.5 * ccmDeception.DopplerOffsetMps * (emission.CenterFrequencyHz / spec.Receiver.CenterFrequencyHz)
            : 0.0;

        Span<RfDetection> ccmDetections = stackalloc RfDetection[1];
        Span<CcmOutcome> ccmOutcomes = stackalloc CcmOutcome[1];
        ccmDetections[0] = new RfDetection
        {
            Kind = rangeValid ? RfMeasurementKind.Full3D : RfMeasurementKind.AngleOnlyStrobe,
            Mask = MeasurementMask.Azimuth | MeasurementMask.Elevation |
                (rangeValid ? MeasurementMask.Range : MeasurementMask.None) |
                (dopplerValid ? MeasurementMask.Doppler : MeasurementMask.None),
            Band = emission.Band,
            Mode = RfRadarMode.Stt,
            CenterFrequencyHz = emission.CenterFrequencyHz,
            BandwidthHz = emission.BandwidthHz,
            PrfHz = emission.PrfHz,
            RangeM = rangeValid ? r1 + r2 : 0.0,
            AzRad = azMeasured,
            ElRad = elMeasured,
            DopplerHz = dopplerMeasured,
            RangeSigmaM = 0.0,
            AngleSigmaRad = sigmaTheta,
            DopplerSigmaHz = sigmaDoppler,
            SinrLin = sinrLin,
            SnrLin = snrLin,
            JsRatioLin = 0.0,
            MainlobeJsRatioLin = 0.0,
            SidelobeJsRatioLin = 0.0,
            EccmFlags = spec.Receiver.EccmFlags,
            LeadingEdgeOffsetM = ccmDeceptionObserved ? ccmDeception.RangeOffsetM : 0.0,
            VelocityGateOffsetMps = vgpoGateOffsetMps,
            ConicalScanAmDepth = ccmDeceptionObserved ? ccmDeception.AmModDepth : 0.0,
            CrossEyeGainRatio = ccmDeceptionObserved ? ccmDeception.CrossEyeGainRatio : 0.0,
            MonopulseQuadratureAnomalyRad = measuredQAnomalyRad,
            AuxGuardPowerRatioLin = 0.0,
            ExpectedTrackRangeRateMps = 0.0,
            HasExpectedTrackRangeRate = false,
        };
        RfReceiverSpec ccmReceiver = spec.Receiver;
        CcmConfig ccmConfig = spec.CcmConfig;
        CounterCountermeasureGate.Evaluate(ccmDetections, in ccmReceiver, in ccmConfig, ccmOutcomes);
        CcmOutcome ccmOutcome = ccmOutcomes[0];
        if (!ccmOutcome.Accepted)
        {
            return diag with
            {
                RangeValid = rangeValid,
                BistaticRangeM = r1 + r2,
                Detected = false,
                CcmDeceptionObserved = ccmDeceptionObserved,
                CcmRejected = true,
                CcmRejectionReason = ccmOutcome.RejectionReason,
            };
        }

        azMeasured = ccmOutcome.Detection.AzRad;
        elMeasured = ccmOutcome.Detection.ElRad;
        dopplerMeasured = ccmOutcome.Detection.DopplerHz;
        diag = diag with
        {
            CcmDeceptionObserved = ccmDeceptionObserved,
            CcmInducedAngleBiasRad = ccmOutcome.InducedAngleBiasRad,
        };
        double cosEl = Math.Cos(elMeasured);
        Vec3d measuredLos = new(cosEl * Math.Cos(azMeasured), cosEl * Math.Sin(azMeasured), Math.Sin(elMeasured));
        if (!IsFinite(measuredLos) || LengthSq(measuredLos) <= 0.5)
        {
            measuredLos = u2;
        }
        else
        {
            measuredLos = Normalize(measuredLos);
        }

        diag = diag with { RangeValid = rangeValid, BistaticRangeM = r1 + r2 };
        ret = new SarhTargetReturn
        {
            Detected = true,
            Target = target.Target,
            ProcessedSignalW = signalProcessedW,
            SnrLin = snrLin,
            SinrLin = sinrLin,
            DopplerMeasuredHz = dopplerMeasured,
            LosUnitMeasuredWorld = measuredLos,
        };
        return diag;
    }

    private static bool EvaluateRearReference(
        in RfEmission emission,
        ReadOnlySpan<RfEmission> busEmissions,
        in SarhSeekerSpec spec,
        in Vec3d missilePosM,
        in Vec3d missileVelMps,
        Vec3d missileForward,
        ITerrainService terrain,
        in FrontEndConfig frontEndConfig,
        ReadOnlySpan<ChaffCloudDescriptor> chaffClouds,
        out double rearRefPathRateMps,
        out double receivedPowerW,
        out bool culledBand,
        out bool culledHorizon,
        out bool culledTerrain)
    {
        rearRefPathRateMps = 0.0;
        receivedPowerW = 0.0;
        culledBand = false;
        culledHorizon = false;
        culledTerrain = false;
        if (!HasFrequencyOverlap(in emission, spec.Receiver))
        {
            culledBand = true;
            return false;
        }

        Vec3d toIlluminator = Sub(emission.PositionM, missilePosM);
        double rangeM = Length(toIlluminator);
        if (rangeM <= 1e-6 || !IsFinite(toIlluminator))
        {
            return false;
        }

        Vec3d uToIlluminator = Scale(toIlluminator, 1.0 / rangeM);
        Vec3d rearBoresight = Scale(missileForward, -1.0);
        RfAntennaPattern rear = spec.RearReferenceAntenna;
        double rearGain = RfCulling.EvaluateAntennaGainLin(in rear, Dot(rearBoresight, uToIlluminator));
        if (!double.IsFinite(rearGain) || rearGain <= 0.0)
        {
            return false;
        }

        double originAlt = frontEndConfig.OriginAltitudeM;
        double txAlt = emission.PositionM.Z + originAlt;
        double mslAlt = missilePosM.Z + originAlt;
        if (rangeM > RfMath.ComputeRadioHorizonM(txAlt, mslAlt))
        {
            culledHorizon = true;
            return false;
        }

        if (terrain.RaycastLos(emission.PositionM, missilePosM).Occluded)
        {
            culledTerrain = true;
            return false;
        }

        // Actual illuminator transmit pattern toward the missile, using the
        // emitted boresight rather than assuming the beam points at the missile.
        Vec3d txToMissile = Scale(uToIlluminator, -1.0);
        Vec3d beamDir = Normalize(emission.BeamDirection);
        if (LengthSq(beamDir) <= 0.5)
        {
            return false;
        }

        RfAntennaPattern rearTxPattern = emission.Antenna;
        double txGain = RfCulling.EvaluateAntennaGainLin(in rearTxPattern, Dot(beamDir, txToMissile));
        if (!double.IsFinite(txGain) || txGain <= 0.0)
        {
            return false;
        }

        double f = emission.CenterFrequencyHz;
        double wavelength = RfMath.SpeedOfLightMps / f;
        double atm = RfMath.ComputeAtmosphericLossLin(rangeM, f, 0.5 * (txAlt + mslAlt), twoWay: false);
        double chaff = ChaffObscuration.ComputeChaffPathAttenuationLin(
            emission.PositionM, missilePosM, f, chaffClouds, ChaffObscuration.DefaultMaxOpticalDepth, default);
        double loss = emission.SystemLossLin * spec.Receiver.SystemLossLin * atm * chaff;
        receivedPowerW = RfMath.ComputeOneWayReceivedPowerW(
            emission.PeakPowerW,
            txGain,
            rearGain,
            wavelength,
            rangeM,
            loss);

        // The reference link must overcome both thermal noise and in-band noise
        // jamming received by its own aft/sidelobe pattern; jammers follow the
        // same horizon/terrain/atmosphere/chaff path constraints as the seeker.
        double rearJamNoiseW = 0.0;
        for (int j = 0; j < busEmissions.Length; j++)
        {
            ref readonly RfEmission jam = ref busEmissions[j];
            if (jam.WaveformKind != RfWaveformKind.NoiseJammer || !HasFrequencyOverlap(in jam, spec.Receiver))
            {
                continue;
            }

            rearJamNoiseW += ComputeJammerNoiseW(
                in jam,
                in missilePosM,
                rearBoresight,
                rear,
                terrain,
                spec.Receiver,
                in frontEndConfig,
                chaffClouds,
                originAlt);
        }

        double thermalNoiseW = RfMath.ComputeThermalNoisePowerW(spec.Receiver.NoiseFigureLin, spec.Receiver.BandwidthHz);
        double rearSinrLin = receivedPowerW / Math.Max(1e-30, thermalNoiseW + rearJamNoiseW);
        bool valid = double.IsFinite(receivedPowerW) && double.IsFinite(rearSinrLin) &&
            receivedPowerW >= spec.Receiver.MinDetectableSignalW && rearSinrLin >= 1.0;
        if (!valid)
        {
            return false;
        }

        // Physical direct-path illuminator-to-missile carrier Doppler. This is
        // the measured rear-reference observable (deterministic, noiseless
        // carrier Doppler) that the mixer beats against the front return:
        //   f_d,ref = -(1/lambda) * (v_msl - v_tx) . u_{tx->msl}
        //   rearRefPathRateMps = -lambda * f_d,ref
        // Closing speed is derived only from the measured front-minus-rear beat
        // rate, so the illuminator's motion cancels there.
        double rearRefDopplerMeasuredHz = -Dot(Sub(missileVelMps, emission.VelocityMps), txToMissile) / wavelength;
        rearRefPathRateMps = -wavelength * rearRefDopplerMeasuredHz;
        if (!double.IsFinite(rearRefPathRateMps))
        {
            rearRefPathRateMps = 0.0;
            return false;
        }

        return true;
    }

    private static Vec3d ComputeReceiveBoresight(in Vec3d missileForward, in SarhSeekerState prior, double gimbalLimitRad)
    {
        if (prior.Phase == SarhSeekerPhase.Searching || LengthSq(prior.LosDirWorld) <= 0.5)
        {
            return missileForward;
        }

        Vec3d desired = Normalize(prior.LosDirWorld);
        double cosAngle = Math.Clamp(Dot(missileForward, desired), -1.0, 1.0);
        double angle = Math.Acos(cosAngle);
        if (angle <= gimbalLimitRad)
        {
            return desired;
        }

        Vec3d perpendicular = Sub(desired, Scale(missileForward, cosAngle));
        if (LengthSq(perpendicular) <= 1e-12)
        {
            return missileForward;
        }

        perpendicular = Normalize(perpendicular);
        return Normalize(Add(
            Scale(missileForward, Math.Cos(gimbalLimitRad)),
            Scale(perpendicular, Math.Sin(gimbalLimitRad))));
    }

    private static double ComputeJammerNoiseW(
        in RfEmission jam,
        in Vec3d missilePosM,
        Vec3d receiveBoresightWorld,
        in RfAntennaPattern receivePattern,
        ITerrainService terrain,
        RfReceiverSpec receiver,
        in FrontEndConfig frontEndConfig,
        ReadOnlySpan<ChaffCloudDescriptor> chaffClouds,
        double originAlt)
    {
        Vec3d jr = Sub(jam.PositionM, missilePosM);
        double jRange = Length(jr);
        if (jRange <= 1e-6 || !double.IsFinite(jRange))
        {
            return 0.0;
        }

        Vec3d jDir = Scale(jr, 1.0 / jRange);
        double jGain = RfCulling.EvaluateAntennaGainLin(in receivePattern, Dot(receiveBoresightWorld, jDir));
        if (!double.IsFinite(jGain) || jGain <= 0.0)
        {
            return 0.0;
        }

        // Jammer transmit pattern toward the missile uses the same frozen taper as
        // FrontEndReceiver's jammer link; invalid/missing aiming falls to sidelobe floor.
        double jamTxGain = RfCulling.ComputeEmitterGainTowardReceiver(in jam, missilePosM);
        if (!double.IsFinite(jamTxGain) || jamTxGain <= 0.0)
        {
            return 0.0;
        }

        double jammerErpW = (jam.PeakPowerW * jamTxGain) / jam.SystemLossLin;

        double jAlt = jam.PositionM.Z + originAlt;
        double mslAlt = missilePosM.Z + originAlt;
        if (jRange > RfMath.ComputeRadioHorizonM(jAlt, mslAlt))
        {
            return 0.0;
        }

        if (terrain.RaycastLos(jam.PositionM, missilePosM).Occluded)
        {
            return 0.0;
        }

        double jAtm = RfMath.ComputeAtmosphericLossLin(
            jRange,
            jam.CenterFrequencyHz,
            0.5 * (mslAlt + jAlt),
            twoWay: false);
        double jChaff = ChaffObscuration.ComputeChaffPathAttenuationLin(
            jam.PositionM,
            missilePosM,
            jam.CenterFrequencyHz,
            chaffClouds,
            ChaffObscuration.DefaultMaxOpticalDepth);
        double bwRatio = Math.Min(1.0, receiver.BandwidthHz / Math.Max(1.0, jam.BandwidthHz));
        double jamLambda = RfMath.SpeedOfLightMps / jam.CenterFrequencyHz;
        return RfMath.ComputeOneWayReceivedPowerW(
            jammerErpW,
            1.0,
            jGain,
            jamLambda,
            jRange,
            receiver.SystemLossLin * jAtm * jChaff) * bwRatio;
    }

    private static double ComputeCoherentProcessingGain(in RfEmission tx)
    {
        double dwellS = tx.DwellS > 0.0 ? tx.DwellS : 1e-3;
        return WaveformEmitter.ComputeProcessingGainLin(
            tx.Coherence,
            tx.WaveformKind,
            tx.PrfRegime,
            tx.BandwidthHz,
            tx.PrfHz,
            tx.PulseWidthS,
            dwellS);
    }

    private static double ComputeCfarLossLin(int halfN, double pfa, bool bypass)
    {
        if (bypass || halfN <= 0)
        {
            return 1.0;
        }

        int twoN = 2 * halfN;
        double alpha = twoN * (Math.Pow(pfa, -1.0 / twoN) - 1.0);
        return Math.Max(1.0, alpha / (-Math.Log(pfa)));
    }

    private static bool HasFrequencyOverlap(in RfEmission e, in RfReceiverSpec rx)
    {
        if ((e.Band & rx.Passband) == 0)
        {
            return false;
        }

        double eMin = e.CenterFrequencyHz - (0.5 * e.BandwidthHz);
        double eMax = e.CenterFrequencyHz + (0.5 * e.BandwidthHz);
        double rxMin = rx.CenterFrequencyHz - (0.5 * rx.BandwidthHz);
        double rxMax = rx.CenterFrequencyHz + (0.5 * rx.BandwidthHz);
        return eMax >= rxMin && rxMax >= eMin;
    }

    private static double NextUnitDouble(ref Xoroshiro128Plus rng) =>
        (rng.NextUInt64() >> 11) * (1.0 / (1UL << 53));

    private static double NextGaussian(ref Xoroshiro128Plus rng)
    {
        double u1 = Math.Max(1e-12, NextUnitDouble(ref rng));
        double u2 = NextUnitDouble(ref rng);
        return Math.Sqrt(-2.0 * Math.Log(u1)) * Math.Cos(2.0 * Math.PI * u2);
    }

    /// <summary>Rotates a unit vector about an angular-velocity vector by dt (Rodrigues).</summary>
    private static Vec3d RotateLos(Vec3d u, Vec3d omega, double dt)
    {
        if (dt <= 0.0 || LengthSq(omega) <= 1e-18)
        {
            return u;
        }

        double omegaMag = Length(omega);
        double angle = omegaMag * dt;
        Vec3d axis = Scale(omega, 1.0 / omegaMag);
        Vec3d perpendicular = Cross(axis, u);
        double cos = Math.Cos(angle);
        double sin = Math.Sin(angle);
        Vec3d rotated = Add(Add(Scale(u, cos), Scale(perpendicular, sin)), Scale(axis, Dot(axis, u) * (1.0 - cos)));
        return Normalize(rotated);
    }

    private static bool IsFinite(Vec3d v) => double.IsFinite(v.X) && double.IsFinite(v.Y) && double.IsFinite(v.Z);
    private static double LengthSq(Vec3d v) => (v.X * v.X) + (v.Y * v.Y) + (v.Z * v.Z);
    private static double Length(Vec3d v) => Math.Sqrt(LengthSq(v));
    private static double Dot(Vec3d a, Vec3d b) => (a.X * b.X) + (a.Y * b.Y) + (a.Z * b.Z);
    private static Vec3d Add(Vec3d a, Vec3d b) => new(a.X + b.X, a.Y + b.Y, a.Z + b.Z);
    private static Vec3d Sub(Vec3d a, Vec3d b) => new(a.X - b.X, a.Y - b.Y, a.Z - b.Z);
    private static Vec3d Scale(Vec3d v, double s) => new(v.X * s, v.Y * s, v.Z * s);
    private static Vec3d Cross(Vec3d a, Vec3d b) => new(
        (a.Y * b.Z) - (a.Z * b.Y),
        (a.Z * b.X) - (a.X * b.Z),
        (a.X * b.Y) - (a.Y * b.X));

    private static Vec3d Normalize(Vec3d v)
    {
        double lenSq = LengthSq(v);
        if (!double.IsFinite(lenSq) || lenSq <= 1e-30)
        {
            return default;
        }

        return Scale(v, 1.0 / Math.Sqrt(lenSq));
    }
}
