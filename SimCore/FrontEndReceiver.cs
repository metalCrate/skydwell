using System;
using SimCore.Contracts;

namespace SimCore;

/// <summary>
/// Configuration for Stage 3A <see cref="FrontEndReceiver"/>.
/// </summary>
public readonly struct FrontEndConfig
{
    public double FalseAlarmProbabilityPfa { get; init; }
    public int CfarReferenceCellsHalfN { get; init; }
    public int NonCoherentIntegrationsN { get; init; }
    public double MlcNotchHalfWidthMps { get; init; }
    public double BlindSpeedHalfWidthMps { get; init; }
    public double MonopulseSlopeKm { get; init; }
    public double GlintFactor { get; init; }
    public double LookDownClutterSigma0Lin { get; init; }
    public double ChaffInCellRcsM2 { get; init; }
    public double OriginAltitudeM { get; init; }
    public bool BypassCoherentFilter { get; init; }
    public bool BypassCfarThreshold { get; init; }

    /// <summary>Legacy world-radar front-end defaults (pre-per-radar authoring); preserved for assets that omit overrides.</summary>
    public static FrontEndConfig LegacyRadarDefault => new()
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

    /// <summary>Validates a radar front-end configuration (finite/range rules shared by kernels and radar definitions).</summary>
    public static void ValidateConfig(in FrontEndConfig config)
    {
        if (!double.IsFinite(config.FalseAlarmProbabilityPfa) || config.FalseAlarmProbabilityPfa <= 0.0 || config.FalseAlarmProbabilityPfa >= 1.0 ||
            config.CfarReferenceCellsHalfN < 0 || config.NonCoherentIntegrationsN < 1 ||
            !double.IsFinite(config.MlcNotchHalfWidthMps) || config.MlcNotchHalfWidthMps < 0.0 ||
            !double.IsFinite(config.BlindSpeedHalfWidthMps) || config.BlindSpeedHalfWidthMps < 0.0 ||
            !double.IsFinite(config.MonopulseSlopeKm) || config.MonopulseSlopeKm <= 0.0 ||
            !double.IsFinite(config.GlintFactor) || config.GlintFactor < 0.0 ||
            !double.IsFinite(config.LookDownClutterSigma0Lin) || config.LookDownClutterSigma0Lin < 0.0 ||
            !double.IsFinite(config.ChaffInCellRcsM2) || config.ChaffInCellRcsM2 < 0.0 ||
            !double.IsFinite(config.OriginAltitudeM))
        {
            throw new ArgumentOutOfRangeException(nameof(config));
        }
    }
}

/// <summary>
/// Stage 3A: Pure, stateless, zero-allocation RF front-end receiver kernel
/// (2-way skin + 1-way jamming/RWR, MLC/SLC clutter, HPRF eclipsing, LPRF blind speeds,
/// CA-CFAR desensitization, Swerling 0-4 Pd, Cramér-Rao + glint noise, and NCTR hook).
/// </summary>
public static class FrontEndReceiver
{
    public const double MinRangeSigmaM = 0.05;
    public const double MinAngleSigmaRad = 1e-4;
    public const double MinDopplerSigmaHz = 1.0;

    private const double MinSnrForCramerRao = 1e-3;
    private const double MinRangeM = 1.0;

    /// <summary>
    /// Computes single-CPI or noncoherently integrated detection probability Pd for Swerling cases 0-4.
    /// Swerling 1 and 3 (N = 1) use exact closed-form equations; Swerling 0/2/4 and N > 1 use Shnidman/Albersheim.
    /// </summary>
    public static double ComputeDetectionProbabilityPd(double sinrLin, double pfa, byte swerlingCase, int nonCoherentN = 1)
    {
        if (!double.IsFinite(sinrLin) || sinrLin < 0.0)
        {
            throw new ArgumentOutOfRangeException(nameof(sinrLin));
        }

        if (!double.IsFinite(pfa) || pfa <= 0.0 || pfa >= 1.0)
        {
            throw new ArgumentOutOfRangeException(nameof(pfa));
        }

        if (swerlingCase > 4)
        {
            throw new ArgumentOutOfRangeException(nameof(swerlingCase));
        }

        ArgumentOutOfRangeException.ThrowIfLessThan(nonCoherentN, 1);

        if (sinrLin == 0.0)
        {
            return pfa;
        }

        if (nonCoherentN == 1)
        {
            if (swerlingCase == 1)
            {
                return Math.Clamp(Math.Pow(pfa, 1.0 / (1.0 + sinrLin)), 0.0, 1.0);
            }

            if (swerlingCase == 3)
            {
                double u = -Math.Log(pfa);
                double a = 2.0 + sinrLin;
                double pd3 = (1.0 + (2.0 * sinrLin * u) / (a * a)) * Math.Exp((-2.0 * u) / a);
                return Math.Clamp(pd3, 0.0, 1.0);
            }
        }

        // Invert Shnidman/Albersheim required SNR(Pd, Pfa, N, swerling) monotonically over [pfa, 1 - 1e-9].
        double lo = pfa;
        double hi = 1.0 - 1e-9;
        for (int iter = 0; iter < 20; iter++)
        {
            double mid = 0.5 * (lo + hi);
            double reqSnr = ShnidmanRequiredSnrLin(mid, pfa, swerlingCase, nonCoherentN);
            if (reqSnr <= sinrLin)
            {
                lo = mid;
            }
            else
            {
                hi = mid;
            }
        }

        return Math.Clamp(lo, pfa, 1.0);
    }

    /// <summary>
    /// Evaluates radar target detections against 2-way skin returns, active jamming emissions on the RF bus,
    /// look-down clutter (MLC/SLC), HPRF eclipsing, LPRF blind speeds, CA-CFAR, Swerling Pd, and Cramér-Rao + glint noise.
    /// </summary>
    public static int EvaluateRadarTargets(
        ReadOnlySpan<RfTargetDescriptor> targets,
        ReadOnlySpan<RfEmission> busEmissions,
        in RfEmission radarTx,
        in RfReceiverSpec radarRx,
        in FrontEndConfig config,
        Vec3d radarPosM,
        Vec3d radarVelMps,
        Vec3d radarBoresightWorld,
        double offBoresightScanAngleRad,
        RfRadarMode mode,
        ref Xoroshiro128Plus rng,
        Span<RfDetection> detections) =>
        EvaluateRadarTargets(
            targets,
            busEmissions,
            in radarTx,
            in radarRx,
            in config,
            radarPosM,
            radarVelMps,
            radarBoresightWorld,
            offBoresightScanAngleRad,
            mode,
            ReadOnlySpan<ChaffCloudDescriptor>.Empty,
            ref rng,
            detections);

    /// <summary>
    /// Evaluates radar detections with chaff-cloud path extinction applied to noise-jammer links only.
    /// Target skin-path chaff extinction is not computed from this span; callers that need it must supply
    /// cached total losses (as SimWorld does via RfCulling) or apply it outside the kernel.
    /// </summary>
    public static int EvaluateRadarTargets(
        ReadOnlySpan<RfTargetDescriptor> targets,
        ReadOnlySpan<RfEmission> busEmissions,
        in RfEmission radarTx,
        in RfReceiverSpec radarRx,
        in FrontEndConfig config,
        Vec3d radarPosM,
        Vec3d radarVelMps,
        Vec3d radarBoresightWorld,
        double offBoresightScanAngleRad,
        RfRadarMode mode,
        ReadOnlySpan<ChaffCloudDescriptor> chaffClouds,
        ref Xoroshiro128Plus rng,
        Span<RfDetection> detections)
    {
        ValidateCommon(in radarRx, in config, radarPosM, radarVelMps, radarBoresightWorld, offBoresightScanAngleRad);
        ValidateEmissionBasic(in radarTx, nameof(radarTx));
        if (radarRx.Role != RfReceiverRole.TwoWayRadar)
        {
            throw new ArgumentOutOfRangeException(nameof(radarRx));
        }

        if (!Enum.IsDefined(mode))
        {
            throw new ArgumentOutOfRangeException(nameof(mode));
        }

        for (int i = 0; i < targets.Length; i++)
        {
            ValidateTargetBasic(in targets[i]);
        }

        for (int i = 0; i < busEmissions.Length; i++)
        {
            ValidateEmissionBasic(in busEmissions[i], nameof(busEmissions));
        }

        for (int i = 0; i < chaffClouds.Length; i++)
        {
            ChaffObscuration.ValidateCloud(in chaffClouds[i]);
        }

        return EvaluateRadarTargetsCore(
            targets,
            busEmissions,
            in radarTx,
            in radarRx,
            in config,
            radarPosM,
            radarVelMps,
            radarBoresightWorld,
            offBoresightScanAngleRad,
            mode,
            ReadOnlySpan<double>.Empty,
            ReadOnlySpan<double>.Empty,
            chaffClouds,
            ref rng,
            detections);
    }

    internal static int EvaluateRadarTargetsPrevalidated(
        ReadOnlySpan<RfTargetDescriptor> targets,
        ReadOnlySpan<RfEmission> busEmissions,
        in RfEmission radarTx,
        in RfReceiverSpec radarRx,
        in FrontEndConfig config,
        Vec3d radarPosM,
        Vec3d radarVelMps,
        Vec3d radarBoresightWorld,
        double offBoresightScanAngleRad,
        RfRadarMode mode,
        ReadOnlySpan<double> cachedRcsM2,
        ReadOnlySpan<double> cachedTotalLoss,
        ref Xoroshiro128Plus rng,
        Span<RfDetection> detections) =>
        EvaluateRadarTargetsPrevalidated(
            targets,
            busEmissions,
            in radarTx,
            in radarRx,
            in config,
            radarPosM,
            radarVelMps,
            radarBoresightWorld,
            offBoresightScanAngleRad,
            mode,
            cachedRcsM2,
            cachedTotalLoss,
            ReadOnlySpan<ChaffCloudDescriptor>.Empty,
            ref rng,
            detections);

    internal static int EvaluateRadarTargetsPrevalidated(
        ReadOnlySpan<RfTargetDescriptor> targets,
        ReadOnlySpan<RfEmission> busEmissions,
        in RfEmission radarTx,
        in RfReceiverSpec radarRx,
        in FrontEndConfig config,
        Vec3d radarPosM,
        Vec3d radarVelMps,
        Vec3d radarBoresightWorld,
        double offBoresightScanAngleRad,
        RfRadarMode mode,
        ReadOnlySpan<double> cachedRcsM2,
        ReadOnlySpan<double> cachedTotalLoss,
        ReadOnlySpan<ChaffCloudDescriptor> chaffClouds,
        ref Xoroshiro128Plus rng,
        Span<RfDetection> detections)
    {
        ValidateCommon(in radarRx, in config, radarPosM, radarVelMps, radarBoresightWorld, offBoresightScanAngleRad);
        if (radarRx.Role != RfReceiverRole.TwoWayRadar)
        {
            throw new ArgumentOutOfRangeException(nameof(radarRx));
        }

        if (!Enum.IsDefined(mode))
        {
            throw new ArgumentOutOfRangeException(nameof(mode));
        }

        if (cachedRcsM2.Length != targets.Length || cachedTotalLoss.Length != targets.Length)
        {
            throw new ArgumentException("Cached target propagation spans must match targets.", nameof(cachedRcsM2));
        }

        return EvaluateRadarTargetsCore(
            targets,
            busEmissions,
            in radarTx,
            in radarRx,
            in config,
            radarPosM,
            radarVelMps,
            radarBoresightWorld,
            offBoresightScanAngleRad,
            mode,
            cachedRcsM2,
            cachedTotalLoss,
            chaffClouds,
            ref rng,
            detections);
    }

    /// <summary>
    /// Effective receiver for one emitted dwell: retunes to an actively frequency-agile
    /// transmitter's channel and applies the transient sub-array beamwidth/gain scale
    /// (gain scales with 1/BeamwidthScale^2 = trFraction for partitioned ESA dwells).
    /// Shared by FrontEndReceiver and SimWorld culling/chaff/CCM wiring.
    /// </summary>
    public static RfReceiverSpec ComputeEffectiveReceiver(in RfReceiverSpec configuredReceiver, in RfEmission radarTx)
    {
        RfReceiverSpec rxEffective = configuredReceiver;
        if (WaveformEmitter.IsFrequencyAgilityActive(in radarTx))
        {
            rxEffective = rxEffective with
            {
                CenterFrequencyHz = radarTx.CenterFrequencyHz,
                BandwidthHz = radarTx.BandwidthHz,
            };
        }

        if (radarTx.BeamwidthScale > 1.0 && double.IsFinite(radarTx.BeamwidthScale))
        {
            double gainFactor = 1.0 / (radarTx.BeamwidthScale * radarTx.BeamwidthScale);
            rxEffective = rxEffective with
            {
                Antenna = new RfAntennaPattern
                {
                    MainlobeGainLin = rxEffective.Antenna.MainlobeGainLin * gainFactor,
                    HalfBeamwidthRad = Math.Min(Math.PI, rxEffective.Antenna.HalfBeamwidthRad * radarTx.BeamwidthScale),
                    SidelobeGainLin = rxEffective.Antenna.SidelobeGainLin * gainFactor,
                },
            };
        }

        return rxEffective;
    }

    private static int EvaluateRadarTargetsCore(
        ReadOnlySpan<RfTargetDescriptor> targets,
        ReadOnlySpan<RfEmission> busEmissions,
        in RfEmission radarTx,
        in RfReceiverSpec radarRx,
        in FrontEndConfig config,
        Vec3d radarPosM,
        Vec3d radarVelMps,
        Vec3d radarBoresightWorld,
        double offBoresightScanAngleRad,
        RfRadarMode mode,
        ReadOnlySpan<double> cachedRcsM2,
        ReadOnlySpan<double> cachedTotalLoss,
        ReadOnlySpan<ChaffCloudDescriptor> chaffClouds,
        ref Xoroshiro128Plus rng,
        Span<RfDetection> detections)
    {
        RfReceiverSpec rxEffective = ComputeEffectiveReceiver(in radarRx, in radarTx);

        if (!HasFrequencyOverlap(in radarTx, in rxEffective))
        {
            return 0;
        }

        double wavelengthM = RfMath.SpeedOfLightMps / radarTx.CenterFrequencyHz;
        double rxBwHz = rxEffective.BandwidthHz;
        double effBwHz = Math.Max(rxBwHz, radarTx.BandwidthHz);
        double thermalNoiseW = RfMath.ComputeThermalNoisePowerW(rxEffective.NoiseFigureLin, rxBwHz);
        double cfarLossLin = ComputeCfarLossLin(config.CfarReferenceCellsHalfN, config.FalseAlarmProbabilityPfa, config.BypassCfarThreshold);

        // ESA off-boresight scan loss (deferred from Phase 3B): cos(theta_scan)^1.3
        double esaScanGainScale = rxEffective.Steering == RfSteeringKind.Esa
            ? Math.Pow(Math.Max(0.1, Math.Cos(Math.Min(Math.PI * 0.45, Math.Abs(offBoresightScanAngleRad)))), 1.3)
            : 1.0;

        double processingGain = ComputeCoherentProcessingGain(in radarTx);
        double pulseCompGain = radarTx.Coherence == RfCoherenceMode.NonCoherent
            ? 1.0
            : Math.Max(1.0, radarTx.BandwidthHz * radarTx.PulseWidthS);
        double cpiTimeS = Math.Max(1e-6, radarTx.DwellS > 0.0 ? radarTx.DwellS : 1e-3);
        double vUnamb = radarTx.PrfHz > 0.0 ? RfMath.ComputeUnambiguousVelocityMps(wavelengthM, radarTx.PrfHz) : double.PositiveInfinity;

        Vec3d boresight = SimMath.SafeNormalize(radarBoresightWorld);
        double cosRxHalfBeam = Math.Cos(rxEffective.Antenna.HalfBeamwidthRad);
        double cosHalfBeam = cosRxHalfBeam;

        // Accumulate 1-way wideband noise jamming entering mainlobe/sidelobe from busEmissions.
        // Sidelobe cancellation may null only the sidelobe bucket; self-screening/mainlobe jamming stays.
        double mainlobeJamNoiseW = 0.0;
        double sidelobeJamNoiseW = 0.0;
        Vec3d strongestJammerDir = boresight;
        double strongestJamPowerW = 0.0;
        bool strongestJammerInMainlobe = false;

        for (int j = 0; j < busEmissions.Length; j++)
        {
            ref readonly RfEmission e = ref busEmissions[j];
            double spectralFraction = ComputeSpectralOverlapFraction(in e, in rxEffective);
            if (e.WaveformKind != RfWaveformKind.NoiseJammer || spectralFraction <= 0.0)
            {
                continue;
            }

            double jDx = e.PositionM.X - radarPosM.X;
            double jDy = e.PositionM.Y - radarPosM.Y;
            double jDz = e.PositionM.Z - radarPosM.Z;
            double jRange = Math.Max(MinRangeM, Math.Sqrt((jDx * jDx) + (jDy * jDy) + (jDz * jDz)));
            Vec3d jDir = SimMath.SafeNormalize(new Vec3d(jDx, jDy, jDz));
            double jDot = (jDir.X * boresight.X) + (jDir.Y * boresight.Y) + (jDir.Z * boresight.Z);
            bool jammerInMainlobe = jDot >= cosHalfBeam;
            // Exact continuous receive taper toward the jammer, with the separate ESA scan-loss
            // factor applied to the aperture gain. jammerInMainlobe remains only the mainlobe /
            // sidelobe interference-bucket classification used by sidelobe cancellation.
            RfAntennaPattern rxPattern = rxEffective.Antenna;
            double rxGain = RfCulling.EvaluateAntennaGainLin(in rxPattern, jDot) * esaScanGainScale;

            // Jammer transmit pattern toward the victim radar (shared frozen taper):
            // missing/invalid aiming uses the absolute sidelobe floor.
            double jamTxGain = RfCulling.ComputeEmitterGainTowardReceiver(in e, radarPosM);

            if (!double.IsFinite(jamTxGain) || jamTxGain <= 0.0)
            {
                continue;
            }

            double jammerErpW = (e.PeakPowerW * jamTxGain) / e.SystemLossLin;
            double avgAlt = 0.5 * (radarPosM.Z + e.PositionM.Z) + config.OriginAltitudeM;
            double atmLoss = RfMath.ComputeAtmosphericLossLin(jRange, e.CenterFrequencyHz, avgAlt, twoWay: false);
            double chaffLoss = ChaffObscuration.ComputeChaffPathAttenuationLin(
                e.PositionM,
                radarPosM,
                e.CenterFrequencyHz,
                chaffClouds,
                ChaffObscuration.DefaultMaxOpticalDepth);
            double pJam = RfMath.ComputeOneWayReceivedPowerW(
                jammerErpW,
                1.0,
                rxGain,
                wavelengthM,
                jRange,
                rxEffective.SystemLossLin * atmLoss * chaffLoss) * spectralFraction;

            if (jammerInMainlobe)
            {
                mainlobeJamNoiseW += pJam;
            }
            else
            {
                sidelobeJamNoiseW += pJam;
            }

            if (pJam > strongestJamPowerW)
            {
                strongestJamPowerW = pJam;
                strongestJammerDir = jDir;
                strongestJammerInMainlobe = jammerInMainlobe;
            }
        }

        double totalJamNoiseW = mainlobeJamNoiseW + sidelobeJamNoiseW;

        // Flat-ground mainlobe clutter geometry (R1-D7 / #36). The illuminated
        // ground patch is where the downward mainlobe ray (boresight when it points
        // below the horizon, otherwise the lower cone edge) meets the horizontal
        // ground plane z=0. Clutter power uses that ground-intercept slant range and
        // its own atmosphere/chaff path loss instead of the target slant range and
        // loss, and exists only when the mainlobe cone reaches ground within radio
        // horizon. Sloped/heightfield terrain geometry is deferred R4 work.
        bool hasGroundClutterPatch = false;
        double groundClutterRangeM = 0.0;
        double rawGroundClutterW = 0.0;
        double radarAglM = radarPosM.Z;
        if (!config.BypassCoherentFilter && config.LookDownClutterSigma0Lin > 0.0 && radarAglM > 0.0)
        {
            double boresightElRad = Math.Asin(Math.Clamp(boresight.Z, -1.0, 1.0));
            double coneHalfRad = Math.Min(radarTx.Antenna.HalfBeamwidthRad, rxEffective.Antenna.HalfBeamwidthRad);
            double lowestConeElRad = boresightElRad - coneHalfRad;
            if (lowestConeElRad < -1e-9)
            {
                Vec3d groundRayDir;
                if (boresightElRad < -1e-9)
                {
                    groundRayDir = boresight;
                }
                else
                {
                    double azX = boresight.X;
                    double azY = boresight.Y;
                    double azLen = Math.Sqrt((azX * azX) + (azY * azY));
                    if (azLen <= 1e-12)
                    {
                        azX = 1.0;
                        azY = 0.0;
                    }
                    else
                    {
                        azX /= azLen;
                        azY /= azLen;
                    }

                    double cosLow = Math.Cos(lowestConeElRad);
                    groundRayDir = new Vec3d(cosLow * azX, cosLow * azY, Math.Sin(lowestConeElRad));
                }

                double downwardSin = -groundRayDir.Z;
                if (downwardSin > 1e-9)
                {
                    double candidateRangeM = radarAglM / downwardSin;
                    double radarSeaAltM = radarAglM + config.OriginAltitudeM;
                    double horizonM = RfMath.ComputeRadioHorizonM(radarSeaAltM, config.OriginAltitudeM);
                    if (double.IsFinite(candidateRangeM) && candidateRangeM > 0.0 && candidateRangeM <= horizonM)
                    {
                        Vec3d groundPoint = new(
                            radarPosM.X + (groundRayDir.X * candidateRangeM),
                            radarPosM.Y + (groundRayDir.Y * candidateRangeM),
                            radarPosM.Z + (groundRayDir.Z * candidateRangeM));
                        double rangeCellM = 0.5 * RfMath.SpeedOfLightMps / effBwHz;
                        double patchRcs = config.LookDownClutterSigma0Lin *
                            (2.0 * candidateRangeM * rxEffective.Antenna.HalfBeamwidthRad) * rangeCellM;
                        double groundChaffLoss = ChaffObscuration.ComputeChaffPathAttenuationLin(
                            radarPosM,
                            groundPoint,
                            radarTx.CenterFrequencyHz,
                            chaffClouds,
                            ChaffObscuration.DefaultMaxOpticalDepth);
                        double groundAtmTwoWay = RfMath.ComputeAtmosphericLossLin(
                            candidateRangeM,
                            radarTx.CenterFrequencyHz,
                            0.5 * radarAglM + config.OriginAltitudeM,
                            twoWay: true);
                        double groundTotalLoss = radarTx.SystemLossLin * rxEffective.SystemLossLin *
                            groundAtmTwoWay * groundChaffLoss * groundChaffLoss;
                        rawGroundClutterW = RfMath.ComputeTwoWayReceivedPowerW(
                            radarTx.PeakPowerW,
                            radarTx.Antenna.MainlobeGainLin * esaScanGainScale,
                            rxEffective.Antenna.MainlobeGainLin * esaScanGainScale,
                            wavelengthM,
                            patchRcs,
                            candidateRangeM,
                            groundTotalLoss);
                        hasGroundClutterPatch = double.IsFinite(rawGroundClutterW) && rawGroundClutterW > 0.0;
                        groundClutterRangeM = candidateRangeM;
                    }
                }
            }
        }

        // Chaff in cell acts as additive interference power at the target's range: per-target partitioned RCS
        // from the unified chaff cell kernel plus the legacy caller-supplied scalar (SimWorld keeps the scalar 0).
        int outCount = 0;
        bool jammerDetectedBySkin = false;
        for (int i = 0; i < targets.Length; i++)
        {
            ref readonly RfTargetDescriptor t = ref targets[i];
            double dx = t.PositionM.X - radarPosM.X;
            double dy = t.PositionM.Y - radarPosM.Y;
            double dz = t.PositionM.Z - radarPosM.Z;
            double rangeM = Math.Max(MinRangeM, Math.Sqrt((dx * dx) + (dy * dy) + (dz * dz)));
            Vec3d losUnit = SimMath.SafeNormalize(new Vec3d(dx, dy, dz));
            double tgtDot = (losUnit.X * boresight.X) + (losUnit.Y * boresight.Y) + (losUnit.Z * boresight.Z);
            // Both ends of the skin link use the same frozen off-boresight taper as culling,
            // RWR/ESM and jamming; ESA scan loss scales the aperture gain as before.
            RfAntennaPattern txPattern = radarTx.Antenna;
            RfAntennaPattern rxPattern = rxEffective.Antenna;
            double tgtTxGain = RfCulling.EvaluateAntennaGainLin(in txPattern, tgtDot) * esaScanGainScale;
            double tgtRxGain = RfCulling.EvaluateAntennaGainLin(in rxPattern, tgtDot) * esaScanGainScale;

            // 1. Target aspect/band RCS & 2-way skin power
            Vec3d tgtToRadarLocal = RotateWorldToBody(t.BodyToWorld, new Vec3d(-losUnit.X, -losUnit.Y, -losUnit.Z));
            double rcsM2;
            double totalLoss;
            if (cachedRcsM2.Length > 0)
            {
                rcsM2 = cachedRcsM2[i];
                totalLoss = cachedTotalLoss[i];
            }
            else
            {
                RcsProfile rcs = t.Rcs;
                rcsM2 = RfMath.QueryRcsM2(in rcs, tgtToRadarLocal, tgtToRadarLocal, radarTx.Band);
                double avgAlt = 0.5 * (radarPosM.Z + t.PositionM.Z) + config.OriginAltitudeM;
                double atmTwoWay = RfMath.ComputeAtmosphericLossLin(rangeM, radarTx.CenterFrequencyHz, avgAlt, twoWay: true);
                totalLoss = radarTx.SystemLossLin * rxEffective.SystemLossLin * atmTwoWay;
            }

            double skinPowerW = RfMath.ComputeTwoWayReceivedPowerW(
                radarTx.PeakPowerW,
                tgtTxGain,
                tgtRxGain,
                wavelengthM,
                rcsM2,
                rangeM,
                totalLoss);

            if (skinPowerW < rxEffective.MinDetectableSignalW)
            {
                continue;
            }

            // 2. Ground-referenced radial velocity & closing Doppler
            double targetGroundRadialV = (t.VelocityMps.X * losUnit.X) + (t.VelocityMps.Y * losUnit.Y) + (t.VelocityMps.Z * losUnit.Z);
            double relRadialV = ((t.VelocityMps.X - radarVelMps.X) * losUnit.X) +
                                ((t.VelocityMps.Y - radarVelMps.Y) * losUnit.Y) +
                                ((t.VelocityMps.Z - radarVelMps.Z) * losUnit.Z);
            double trueDopplerHz = (-2.0 * relRadialV) / wavelengthM;

            // 3. Ground-intersection clutter, MLC notch, HPRF eclipsing, LPRF blind speeds
            double clutterPowerW = 0.0;
            if (hasGroundClutterPatch && !config.BypassCoherentFilter && config.LookDownClutterSigma0Lin > 0.0)
            {
                double clutterCellWidthM = 0.5 * RfMath.SpeedOfLightMps / effBwHz;
                bool sameRangeCell = Math.Abs(rangeM - groundClutterRangeM) <= clutterCellWidthM;
                if (rxEffective.Coherence == RfCoherenceMode.NonCoherent)
                {
                    if (sameRangeCell)
                    {
                        clutterPowerW += rawGroundClutterW * processingGain;
                    }
                }
                else
                {
                    // Coherent MLC notch on ground-referenced radial velocity
                    if (Math.Abs(targetGroundRadialV) <= config.MlcNotchHalfWidthMps)
                    {
                        continue; // Target is in the MLC Doppler notch
                    }

                    // Sidelobe clutter floor for a target return in the ground patch's range cell.
                    if (sameRangeCell)
                    {
                        clutterPowerW += rawGroundClutterW * (rxEffective.Antenna.SidelobeGainLin / rxEffective.Antenna.MainlobeGainLin) * pulseCompGain;
                    }
                }
            }

            // HPRF range eclipsing
            if (radarTx.PrfRegime == RfPrfRegime.Hprf && radarTx.PrfHz > 0.0 && radarTx.PulseWidthS > 0.0)
            {
                double pri = 1.0 / radarTx.PrfHz;
                double roundTrip = (2.0 * rangeM) / RfMath.SpeedOfLightMps;
                double phaseInPri = roundTrip - (Math.Floor(roundTrip / pri) * pri);
                if (phaseInPri < radarTx.PulseWidthS)
                {
                    continue; // Return eclipsed by active transmit pulse
                }
            }

            // LPRF MTI blind speeds apply only to coherent pulse-Doppler processing;
            // non-coherent (e.g. WWII) radars have no coherent Doppler filter to notch them.
            if (radarTx.PrfRegime == RfPrfRegime.Lprf &&
                rxEffective.Coherence == RfCoherenceMode.CoherentPulseDoppler &&
                double.IsFinite(vUnamb) && vUnamb > 0.0 && !config.BypassCoherentFilter)
            {
                double modV = Math.Abs(relRadialV) % vUnamb;
                double distToBlind = Math.Min(modV, vUnamb - modV);
                if (distToBlind <= config.BlindSpeedHalfWidthMps)
                {
                    continue; // Cancelled by LPRF MTI blind speed
                }
            }

            // Chaff in same range-Doppler cell receives full coherent processingGain
            double inCellChaffRcsM2 = t.InCellChaffRcsM2 + config.ChaffInCellRcsM2;
            double chaffPowerW = inCellChaffRcsM2 > 0.0
                ? RfMath.ComputeTwoWayReceivedPowerW(
                    radarTx.PeakPowerW,
                    radarTx.Antenna.MainlobeGainLin * esaScanGainScale,
                    rxEffective.Antenna.MainlobeGainLin * esaScanGainScale,
                    wavelengthM,
                    inCellChaffRcsM2,
                    rangeM,
                    totalLoss) * processingGain
                : 0.0;

            // Signal gets coherent processing gain; wideband noise jamming does NOT!
            double signalProcessedW = skinPowerW * processingGain;
            double snrLin = signalProcessedW / thermalNoiseW;
            double interferenceW = thermalNoiseW + totalJamNoiseW + clutterPowerW + chaffPowerW;
            double sinrLin = signalProcessedW / (cfarLossLin * interferenceW);
            double jsRatioLin = totalJamNoiseW / Math.Max(1e-30, signalProcessedW);
            double mainlobeJsRatioLin = mainlobeJamNoiseW / Math.Max(1e-30, signalProcessedW);
            double sidelobeJsRatioLin = sidelobeJamNoiseW / Math.Max(1e-30, signalProcessedW);

            // Escort/stand-off DRFM association is physical: any in-band repeater or
            // noise jammer whose arrival direction is in the receive mainlobe and
            // angularly collocated with this target return (within the receive
            // half-beam) can inject deception. Emitter identity is never consulted,
            // so a jammer with a different EntityHandle than the protected target
            // still deceives when it appears in the same radar resolution beam.
            bool hasDeception = false;
            RfDeceptionParams deception = default;
            for (int j = 0; j < busEmissions.Length; j++)
            {
                ref readonly RfEmission e = ref busEmissions[j];
                if ((e.WaveformKind is RfWaveformKind.DrfmRepeater or RfWaveformKind.NoiseJammer) &&
                    HasFrequencyOverlap(in e, in rxEffective))
                {
                    double eDx = e.PositionM.X - radarPosM.X;
                    double eDy = e.PositionM.Y - radarPosM.Y;
                    double eDz = e.PositionM.Z - radarPosM.Z;
                    double eLenSq = (eDx * eDx) + (eDy * eDy) + (eDz * eDz);
                    if (eLenSq <= 1e-6)
                    {
                        continue;
                    }

                    Vec3d eDir = SimMath.SafeNormalize(new Vec3d(eDx, eDy, eDz));
                    double eDotBore = (eDir.X * boresight.X) + (eDir.Y * boresight.Y) + (eDir.Z * boresight.Z);
                    if (eDotBore < cosRxHalfBeam)
                    {
                        continue;
                    }

                    double eDotTarget = (eDir.X * losUnit.X) + (eDir.Y * losUnit.Y) + (eDir.Z * losUnit.Z);
                    if (eDotTarget < cosRxHalfBeam)
                    {
                        continue;
                    }

                    hasDeception = true;
                    deception = e.WaveformKind == RfWaveformKind.DrfmRepeater
                        ? e.Deception
                        : e.Deception with { RangeOffsetM = 0.0, DopplerOffsetMps = 0.0 };
                    break;
                }
            }

            // Physical observable extraction for CCM (#26): the receiver reports what it can
            // measure (pulse leading-edge walk, Doppler-gate shift, scan AM depth, cross-eye
            // gain/quadrature anomaly), never the jammer's internal deception configuration.
            double measuredQAnomalyRad = 0.0;
            if (hasDeception && deception.CrossEyeGainRatio > 0.0)
            {
                measuredQAnomalyRad = deception.CrossEyePhaseRad - Math.PI;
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

            // 4. Detection draw (skin return only; HOJ strobes are emitted toward the strongest jammer below)
            double pd = config.BypassCfarThreshold
                ? 1.0
                : ComputeDetectionProbabilityPd(sinrLin, config.FalseAlarmProbabilityPfa, t.SwerlingCase, config.NonCoherentIntegrationsN);
            double draw = NextUnitDouble(ref rng);

            if (draw >= pd)
            {
                continue;
            }

            // A detected skin return unresolved from the strongest jammer (same
            // angular receive beam) already supplies the target measurement, so no
            // separate angle-only HOJ strobe is needed. This is angular collocation,
            // not EntityHandle equality between target and jammer.
            if (strongestJamPowerW > 0.0 &&
                ((losUnit.X * strongestJammerDir.X) + (losUnit.Y * strongestJammerDir.Y) + (losUnit.Z * strongestJammerDir.Z)) >= cosRxHalfBeam)
            {
                jammerDetectedBySkin = true;
            }

            // 5. Cramér-Rao + Glint measurement noise (with positive hardware/quantization floors)
            double crSnr = Math.Max(MinSnrForCramerRao, sinrLin);
            double sigmaR = Math.Max(MinRangeSigmaM, RfMath.SpeedOfLightMps / (2.0 * effBwHz * Math.Sqrt(2.0 * crSnr)));
            double km = Math.Max(0.5, config.MonopulseSlopeKm);
            double sigmaThetaThermal = (2.0 * rxEffective.Antenna.HalfBeamwidthRad) / (km * Math.Sqrt(2.0 * crSnr));
            double sigmaGlint = (config.GlintFactor * t.PhysicalLengthM) / rangeM;
            double sigmaTheta = Math.Max(MinAngleSigmaRad, Math.Sqrt((sigmaThetaThermal * sigmaThetaThermal) + (sigmaGlint * sigmaGlint)));
            double sigmaVr = wavelengthM / (2.0 * cpiTimeS * Math.Sqrt(2.0 * crSnr));
            double sigmaDoppler = Math.Max(MinDopplerSigmaHz, (2.0 * sigmaVr) / wavelengthM);

            double trueAz = Math.Atan2(losUnit.Y, losUnit.X);
            double trueEl = Math.Atan2(losUnit.Z, Math.Sqrt((losUnit.X * losUnit.X) + (losUnit.Y * losUnit.Y)));

            double nR = NextGaussian(ref rng) * sigmaR;
            double nAz = NextGaussian(ref rng) * sigmaTheta;
            double nEl = NextGaussian(ref rng) * sigmaTheta;
            double nDop = NextGaussian(ref rng) * sigmaDoppler;

            bool rangeValid = mode != RfRadarMode.Vs && radarTx.PrfRegime is not (RfPrfRegime.Hprf or RfPrfRegime.Cw);
            bool dopplerValid = rxEffective.Coherence == RfCoherenceMode.CoherentPulseDoppler;
            RfMeasurementKind measKind = rangeValid
                ? RfMeasurementKind.Full3D
                : (dopplerValid ? RfMeasurementKind.VelocityAngleOnly : RfMeasurementKind.AngleOnlyStrobe);

            MeasurementMask mask = MeasurementMask.Azimuth | MeasurementMask.Elevation;
            if (rangeValid)
            {
                mask |= MeasurementMask.Range;
            }

            if (dopplerValid)
            {
                mask |= MeasurementMask.Doppler;
            }

            // R2-D-8 gated NCTR: explicit receiver capability + coherent pulse-Doppler +
            // physical target class. Unknown/unclassified targets, missiles, chaff and
            // non-emitting bodies never receive JEM/HRR classification.
            NctrKind nctr = NctrKind.None;
            bool nctrCoherent = rxEffective.Coherence == RfCoherenceMode.CoherentPulseDoppler;
            bool targetAircraft = t.PropulsionKind is RfTargetPropulsionKind.Jet or RfTargetPropulsionKind.PistonPropeller;
            if (draw < pd && snrLin >= 10.0 && nctrCoherent && targetAircraft)
            {
                if ((rxEffective.EccmFlags & RfEccmCapabilities.NctrHighRangeResolution) != 0 && effBwHz >= 100e6)
                {
                    nctr = NctrKind.HighRangeResolution;
                }
                else if ((rxEffective.EccmFlags & RfEccmCapabilities.NctrJetEngineModulation) != 0 &&
                    t.PropulsionKind == RfTargetPropulsionKind.Jet && Math.Abs(tgtToRadarLocal.X) >= 0.7)
                {
                    nctr = NctrKind.JetEngineModulation;
                }
            }

            if (outCount >= detections.Length)
            {
                throw new ArgumentException("Detections span is too small.", nameof(detections));
            }

            detections[outCount++] = new RfDetection
            {
                Source = radarTx.Emitter,
                Target = t.Target,
                Kind = measKind,
                Nctr = nctr,
                Mask = mask,
                Band = radarTx.Band,
                CenterFrequencyHz = radarTx.CenterFrequencyHz,
                BandwidthHz = radarTx.BandwidthHz,
                Mode = mode,
                PrfHz = radarTx.PrfHz,
                RangeM = rangeValid ? Math.Max(MinRangeM, rangeM + nR) : 0.0,
                AzRad = trueAz + nAz,
                ElRad = trueEl + nEl,
                DopplerHz = dopplerValid ? trueDopplerHz + nDop : 0.0,
                RangeSigmaM = rangeValid ? sigmaR : 0.0,
                AngleSigmaRad = sigmaTheta,
                DopplerSigmaHz = dopplerValid ? sigmaDoppler : 0.0,
                SinrLin = sinrLin,
                SnrLin = snrLin,
                JsRatioLin = jsRatioLin,
                MainlobeJsRatioLin = mainlobeJsRatioLin,
                SidelobeJsRatioLin = sidelobeJsRatioLin,
                EccmFlags = rxEffective.EccmFlags,
                HasDeception = hasDeception,
                LeadingEdgeOffsetM = hasDeception ? deception.RangeOffsetM : 0.0,
                VelocityGateOffsetMps = hasDeception ? deception.DopplerOffsetMps : 0.0,
                ConicalScanAmDepth = hasDeception ? deception.AmModDepth : 0.0,
                CrossEyeGainRatio = hasDeception ? deception.CrossEyeGainRatio : 0.0,
                MonopulseQuadratureAnomalyRad = measuredQAnomalyRad,
                Deception = deception,
            };
        }

        // Emit HOJ strobe toward strongest jammer when HOJ is enabled and the jammer was not already detected via skin return.
        if ((rxEffective.EccmFlags & RfEccmCapabilities.HomeOnJam) != 0 && strongestJamPowerW > thermalNoiseW && !jammerDetectedBySkin)
        {
            if (outCount >= detections.Length)
            {
                throw new ArgumentException("Detections span is too small.", nameof(detections));
            }

            double jAzTrue = Math.Atan2(strongestJammerDir.Y, strongestJammerDir.X);
            double jElTrue = Math.Atan2(strongestJammerDir.Z, Math.Sqrt((strongestJammerDir.X * strongestJammerDir.X) + (strongestJammerDir.Y * strongestJammerDir.Y)));
            double hojAngleSigmaRad = rxEffective.Antenna.HalfBeamwidthRad;
            double jAz = jAzTrue + (NextGaussian(ref rng) * hojAngleSigmaRad);
            double jEl = jElTrue + (NextGaussian(ref rng) * hojAngleSigmaRad);
            double strongestJsRatio = strongestJamPowerW / thermalNoiseW;
            detections[outCount++] = new RfDetection
            {
                Source = radarTx.Emitter,
                // Home-on-jam gives a noisy bearing to an unresolved emitter, not a tracked entity identity.
                Target = default,
                Kind = RfMeasurementKind.AngleOnlyStrobe,
                Nctr = NctrKind.None,
                Mask = MeasurementMask.Azimuth | MeasurementMask.Elevation,
                Band = radarTx.Band,
                CenterFrequencyHz = radarTx.CenterFrequencyHz,
                BandwidthHz = radarTx.BandwidthHz,
                Mode = mode,
                PrfHz = radarTx.PrfHz,
                AzRad = jAz,
                ElRad = jEl,
                AngleSigmaRad = hojAngleSigmaRad,
                SinrLin = 0.0,
                SnrLin = 0.0,
                JsRatioLin = strongestJsRatio,
                MainlobeJsRatioLin = strongestJammerInMainlobe ? strongestJsRatio : 0.0,
                SidelobeJsRatioLin = strongestJammerInMainlobe ? 0.0 : strongestJsRatio,
                EccmFlags = rxEffective.EccmFlags,
            };
        }

        return outCount;
    }

    /// <summary>
    /// Evaluates 1-way RWR/ESM intercepts, applying LPI processing-gain penalty on <see cref="RfWaveformKind.LpiAgile"/>
    /// emissions and emitting <see cref="RfMeasurementKind.AngleOnlyStrobe"/> detections.
    /// </summary>
    public static int EvaluateRwrEsm(
        ReadOnlySpan<RfEmission> busEmissions,
        in RfReceiverSpec rwrRx,
        in FrontEndConfig config,
        Vec3d rwrPosM,
        ref Xoroshiro128Plus rng,
        Span<RfDetection> detections)
    {
        // Legacy direct overload without orientation: local boresight is +X. Full-sphere receiver
        // patterns (the shipped RWR/ESM assets) are orientation-independent; directional receivers
        // should call the overload taking rwrBoresightWorld.
        return EvaluateRwrEsm(busEmissions, in rwrRx, in config, rwrPosM, new Vec3d(1, 0, 0), ref rng, detections);
    }

    /// <summary>Evaluates 1-way RWR/ESM intercepts with a directional receiver pattern about rwrBoresightWorld.</summary>
    public static int EvaluateRwrEsm(
        ReadOnlySpan<RfEmission> busEmissions,
        in RfReceiverSpec rwrRx,
        in FrontEndConfig config,
        Vec3d rwrPosM,
        Vec3d rwrBoresightWorld,
        ref Xoroshiro128Plus rng,
        Span<RfDetection> detections)
    {
        return EvaluateRwrEsm(busEmissions, in rwrRx, in config, rwrPosM, rwrBoresightWorld,
            new Vec3d(0, 0, 1), RwrCoverage.FullSphere, ref rng, detections);
    }

    /// <summary>
    /// Evaluates 1-way RWR/ESM intercepts with directional receiver pattern, receiver-local
    /// elevation coverage (min/max radians about rwrUpWorld) and optional azimuth-only capability.
    /// </summary>
    public static int EvaluateRwrEsm(
        ReadOnlySpan<RfEmission> busEmissions,
        in RfReceiverSpec rwrRx,
        in FrontEndConfig config,
        Vec3d rwrPosM,
        Vec3d rwrBoresightWorld,
        Vec3d rwrUpWorld,
        in RwrCoverage coverage,
        ref Xoroshiro128Plus rng,
        Span<RfDetection> detections)
    {
        return EvaluateRwrEsm(busEmissions, in rwrRx, in config, rwrPosM, rwrBoresightWorld, rwrUpWorld,
            in coverage, RwrMeasurementQuality.Ideal, ref rng, detections);
    }

    /// <summary>
    /// Full 1-way RWR/ESM overload including optional IFM/PDW measurement quality (noisy
    /// frequency/bandwidth/PRI). Ideal (zero) quality leaves reported measurements exactly equal
    /// to the emission truth and consumes no extra RNG draws.
    /// </summary>
    public static int EvaluateRwrEsm(
        ReadOnlySpan<RfEmission> busEmissions,
        in RfReceiverSpec rwrRx,
        in FrontEndConfig config,
        Vec3d rwrPosM,
        Vec3d rwrBoresightWorld,
        Vec3d rwrUpWorld,
        in RwrCoverage coverage,
        in RwrMeasurementQuality quality,
        ref Xoroshiro128Plus rng,
        Span<RfDetection> detections)
    {
        coverage.Validate();
        quality.Validate();
        ValidateCommon(in rwrRx, in config, rwrPosM, default, rwrBoresightWorld, 0.0);
        if (rwrRx.Role != RfReceiverRole.OneWayIntercept)
        {
            throw new ArgumentOutOfRangeException(nameof(rwrRx));
        }

        for (int i = 0; i < busEmissions.Length; i++)
        {
            ValidateEmissionBasic(in busEmissions[i], nameof(busEmissions));
        }

        return EvaluateRwrEsmCore(
            busEmissions,
            in rwrRx,
            in config,
            rwrPosM,
            rwrBoresightWorld,
            rwrUpWorld,
            coverage,
            quality,
            ReadOnlySpan<double>.Empty,
            ref rng,
            detections);
    }

    internal static int EvaluateRwrEsmPrevalidated(
        ReadOnlySpan<RfEmission> busEmissions,
        in RfReceiverSpec rwrRx,
        in FrontEndConfig config,
        Vec3d rwrPosM,
        Vec3d rwrBoresightWorld,
        ReadOnlySpan<double> precomputedRxPowerW,
        ref Xoroshiro128Plus rng,
        Span<RfDetection> detections,
        RwrCoverage coverage = default,
        Vec3d rwrUpWorld = default,
        RwrMeasurementQuality quality = default)
    {
        if (coverage == default)
        {
            coverage = RwrCoverage.FullSphere;
        }

        double requestedUpLenSq = (rwrUpWorld.X * rwrUpWorld.X) + (rwrUpWorld.Y * rwrUpWorld.Y) + (rwrUpWorld.Z * rwrUpWorld.Z);
        if (!double.IsFinite(requestedUpLenSq) || requestedUpLenSq <= 1e-18)
        {
            rwrUpWorld = new Vec3d(0, 0, 1);
        }

        coverage.Validate();
        ValidateCommon(in rwrRx, in config, rwrPosM, default, rwrBoresightWorld, 0.0);
        if (rwrRx.Role != RfReceiverRole.OneWayIntercept)
        {
            throw new ArgumentOutOfRangeException(nameof(rwrRx));
        }

        if (precomputedRxPowerW.Length != 0 && precomputedRxPowerW.Length != busEmissions.Length)
        {
            throw new ArgumentException("Precomputed power span must match emissions.", nameof(precomputedRxPowerW));
        }

        return EvaluateRwrEsmCore(
            busEmissions,
            in rwrRx,
            in config,
            rwrPosM,
            rwrBoresightWorld,
            rwrUpWorld,
            coverage,
            quality,
            precomputedRxPowerW,
            ref rng,
            detections);
    }

    private static int EvaluateRwrEsmCore(
        ReadOnlySpan<RfEmission> busEmissions,
        in RfReceiverSpec rwrRx,
        in FrontEndConfig config,
        Vec3d rwrPosM,
        Vec3d rwrBoresightWorld,
        Vec3d rwrUpWorld,
        RwrCoverage coverage,
        RwrMeasurementQuality quality,
        ReadOnlySpan<double> precomputedRxPowerW,
        ref Xoroshiro128Plus rng,
        Span<RfDetection> detections)
    {
        coverage.Validate();
        quality.Validate();
        Vec3d up = SimMath.SafeNormalize(rwrUpWorld);
        double upLenSq = (up.X * up.X) + (up.Y * up.Y) + (up.Z * up.Z);
        if (!double.IsFinite(upLenSq) || upLenSq <= 0.5)
        {
            throw new ArgumentOutOfRangeException(nameof(rwrUpWorld));
        }

        double thermalNoiseW = RfMath.ComputeThermalNoisePowerW(rwrRx.NoiseFigureLin, Math.Max(1.0, rwrRx.BandwidthHz));
        int count = 0;

        for (int i = 0; i < busEmissions.Length; i++)
        {
            ref readonly RfEmission e = ref busEmissions[i];
            if (!HasFrequencyOverlap(in e, in rwrRx))
            {
                continue;
            }

            double dx = e.PositionM.X - rwrPosM.X;
            double dy = e.PositionM.Y - rwrPosM.Y;
            double dz = e.PositionM.Z - rwrPosM.Z;
            double rangeForElevation = Math.Max(MinRangeM, Math.Sqrt((dx * dx) + (dy * dy) + (dz * dz)));
            double sinLocalEl = ((dx * up.X) + (dy * up.Y) + (dz * up.Z)) / rangeForElevation;
            double localElRad = Math.Asin(Math.Clamp(sinLocalEl, -1.0, 1.0));
            if (coverage.HasElevationMeasurement &&
                (localElRad < coverage.MinElevationRad - 1e-12 || localElRad > coverage.MaxElevationRad + 1e-12))
            {
                continue;
            }

            double rxPowerW;
            if (precomputedRxPowerW.Length > 0)
            {
                rxPowerW = precomputedRxPowerW[i];
            }
            else
            {
                double rangeM = Math.Max(MinRangeM, Math.Sqrt((dx * dx) + (dy * dy) + (dz * dz)));
                double wavelengthM = RfMath.SpeedOfLightMps / e.CenterFrequencyHz;
                double avgAlt = 0.5 * (e.PositionM.Z + rwrPosM.Z) + config.OriginAltitudeM;
                double atmLoss = RfMath.ComputeAtmosphericLossLin(rangeM, e.CenterFrequencyHz, avgAlt, twoWay: false);
                double emitterGainLin = RfCulling.ComputeEmitterGainTowardReceiver(in e, rwrPosM);
                double receiverGainLin = RfCulling.ComputeReceiverGainTowardEmitter(in rwrRx, rwrBoresightWorld, e.PositionM, rwrPosM);
                if (!double.IsFinite(emitterGainLin) || emitterGainLin <= 0.0 ||
                    !double.IsFinite(receiverGainLin) || receiverGainLin <= 0.0)
                {
                    continue;
                }

                rxPowerW = RfMath.ComputeOneWayReceivedPowerW(
                    e.PeakPowerW,
                    emitterGainLin,
                    receiverGainLin,
                    wavelengthM,
                    rangeM,
                    rwrRx.SystemLossLin * atmLoss * e.SystemLossLin);
            }

            // LPI processing-gain penalty: wideband/hopped LPI waveforms dilute intercepted energy in a non-matched RWR.
            if (e.WaveformKind == RfWaveformKind.LpiAgile || (e.EccmFlags & RfEccmCapabilities.LpiWaveform) != 0)
            {
                double hopFactor = Math.Max(1.0, e.HopSetSize);
                double tbProduct = Math.Max(1.0, e.BandwidthHz * Math.Max(1e-4, e.DwellS));
                double lpiPenalty = Math.Max(1.0, hopFactor * Math.Sqrt(tbProduct) * 0.01);
                rxPowerW /= lpiPenalty;
            }

            if (rxPowerW < rwrRx.MinDetectableSignalW)
            {
                continue;
            }

            double snrLin = rxPowerW / thermalNoiseW;
            double angleSigma = Math.Max(0.01, rwrRx.Antenna.HalfBeamwidthRad / Math.Sqrt(Math.Max(1.0, 2.0 * snrLin)));
            double az = Math.Atan2(dy, dx) + NextGaussian(ref rng) * angleSigma;
            double el = Math.Atan2(dz, Math.Sqrt((dx * dx) + (dy * dy))) + NextGaussian(ref rng) * angleSigma;
            bool hasElevation = coverage.HasElevationMeasurement;
            double measuredCenterFrequencyHz = e.CenterFrequencyHz;
            double measuredBandwidthHz = e.BandwidthHz;
            double measuredPrfHz = e.PrfHz;
            if (!quality.IsIdeal)
            {
                if (quality.FrequencySigmaHz > 0.0)
                {
                    measuredCenterFrequencyHz = Math.Max(1.0, measuredCenterFrequencyHz + (NextGaussian(ref rng) * quality.FrequencySigmaHz));
                }

                if (quality.BandwidthRelativeSigma > 0.0)
                {
                    measuredBandwidthHz = Math.Max(1.0, e.BandwidthHz * (1.0 + (NextGaussian(ref rng) * quality.BandwidthRelativeSigma)));
                }

                if (quality.PriRelativeSigma > 0.0 && e.PrfHz > 0.0)
                {
                    measuredPrfHz = Math.Max(1.0, e.PrfHz * (1.0 + (NextGaussian(ref rng) * quality.PriRelativeSigma)));
                }

                if (!double.IsFinite(measuredCenterFrequencyHz))
                {
                    measuredCenterFrequencyHz = e.CenterFrequencyHz;
                }

                if (!double.IsFinite(measuredBandwidthHz))
                {
                    measuredBandwidthHz = e.BandwidthHz;
                }

                if (!double.IsFinite(measuredPrfHz))
                {
                    measuredPrfHz = e.PrfHz;
                }
            }

            if (count >= detections.Length)
            {
                throw new ArgumentException("Detections span is too small.", nameof(detections));
            }

            detections[count++] = new RfDetection
            {
                Source = e.Emitter,
                Target = e.Emitter,
                Kind = RfMeasurementKind.AngleOnlyStrobe,
                Nctr = NctrKind.None,
                Mask = hasElevation ? (MeasurementMask.Azimuth | MeasurementMask.Elevation) : MeasurementMask.Azimuth,
                Band = e.Band,
                Mode = e.PrfRegime == RfPrfRegime.Cw ? RfRadarMode.Stt : RfRadarMode.Rws,
                CenterFrequencyHz = measuredCenterFrequencyHz,
                BandwidthHz = measuredBandwidthHz,
                PrfHz = measuredPrfHz,
                AzRad = az,
                ElRad = hasElevation ? el : 0.0,
                AngleSigmaRad = angleSigma,
                SinrLin = snrLin,
                SnrLin = snrLin,
                EccmFlags = rwrRx.EccmFlags,
            };
        }

        return count;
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

    private static double ShnidmanRequiredSnrLin(double pd, double pfa, byte swerlingCase, int n)
    {
        double k = swerlingCase switch
        {
            0 => double.PositiveInfinity,
            1 => 1.0,
            2 => n,
            3 => 2.0,
            4 => 2.0 * n,
            _ => 1.0,
        };

        double alpha = n < 40 ? 0.0 : 0.25;
        double eta = Math.Sqrt(-0.8 * Math.Log(4.0 * pfa * (1.0 - pfa))) +
                     Math.Sign(pd - 0.5) * Math.Sqrt(-0.8 * Math.Log(4.0 * pd * (1.0 - pd)));
        double xInf = eta * (eta + 2.0 * Math.Sqrt((n / 2.0) + (alpha - 0.25)));
        double c1 = (((17.7006 * pd - 18.4496) * pd + 14.5339) * pd - 3.525) / k;
        double c2 = (1.0 / k) * (Math.Exp(27.31 * pd - 25.14) + (pd - 0.8) * (0.7 * Math.Log(1e-5 / pfa) + (2.0 * n - 20.0) / 80.0));
        double cDb = double.IsInfinity(k) ? 0.0 : (c1 + (pd >= 0.872 ? c2 : 0.0));
        double cLin = Math.Pow(10.0, cDb * 0.1);
        return Math.Max(0.0, (cLin * xInf) / n);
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

    private static double ComputeSpectralOverlapFraction(in RfEmission e, in RfReceiverSpec rx)
    {
        if ((e.Band & rx.Passband) == 0 || !double.IsFinite(e.BandwidthHz) || !double.IsFinite(rx.BandwidthHz) ||
            e.BandwidthHz <= 0.0 || rx.BandwidthHz <= 0.0)
        {
            return 0.0;
        }

        double eMin = e.CenterFrequencyHz - (0.5 * e.BandwidthHz);
        double eMax = e.CenterFrequencyHz + (0.5 * e.BandwidthHz);
        double rxMin = rx.CenterFrequencyHz - (0.5 * rx.BandwidthHz);
        double rxMax = rx.CenterFrequencyHz + (0.5 * rx.BandwidthHz);
        double overlapHz = Math.Min(eMax, rxMax) - Math.Max(eMin, rxMin);
        if (!double.IsFinite(overlapHz) || overlapHz <= 0.0)
        {
            return 0.0;
        }

        return Math.Min(1.0, overlapHz / e.BandwidthHz);
    }

    private static double NextUnitDouble(ref Xoroshiro128Plus rng) =>
        (rng.NextUInt64() >> 11) * (1.0 / (1UL << 53));

    private static double NextGaussian(ref Xoroshiro128Plus rng)
    {
        double u1 = Math.Max(1e-12, NextUnitDouble(ref rng));
        double u2 = NextUnitDouble(ref rng);
        return Math.Sqrt(-2.0 * Math.Log(u1)) * Math.Cos(2.0 * Math.PI * u2);
    }

    private static Vec3d RotateWorldToBody(Quatd bodyToWorld, Vec3d v)
    {
        double x = -bodyToWorld.X;
        double y = -bodyToWorld.Y;
        double z = -bodyToWorld.Z;
        double w = bodyToWorld.W;
        double tx = 2.0 * ((y * v.Z) - (z * v.Y));
        double ty = 2.0 * ((z * v.X) - (x * v.Z));
        double tz = 2.0 * ((x * v.Y) - (y * v.X));
        return new Vec3d(
            v.X + (w * tx) + ((y * tz) - (z * ty)),
            v.Y + (w * ty) + ((z * tx) - (x * tz)),
            v.Z + (w * tz) + ((x * ty) - (y * tx)));
    }

    private static void ValidateCommon(
        in RfReceiverSpec rx,
        in FrontEndConfig cfg,
        Vec3d pos,
        Vec3d vel,
        Vec3d boresight,
        double scanAngle)
    {
        if (!Enum.IsDefined(rx.Role) ||
            !Enum.IsDefined(rx.Coherence) ||
            !Enum.IsDefined(rx.AngleTracker) ||
            !Enum.IsDefined(rx.Steering) ||
            !double.IsFinite(rx.CenterFrequencyHz) || rx.CenterFrequencyHz <= 0.0 ||
            !double.IsFinite(rx.BandwidthHz) || rx.BandwidthHz < 1.0 ||
            !double.IsFinite(rx.NoiseFigureLin) || rx.NoiseFigureLin <= 0.0 ||
            !double.IsFinite(rx.MinDetectableSignalW) || rx.MinDetectableSignalW <= 0.0 ||
            !double.IsFinite(rx.SystemLossLin) || rx.SystemLossLin <= 0.0 ||
            !double.IsFinite(rx.Antenna.MainlobeGainLin) || rx.Antenna.MainlobeGainLin <= 0.0 ||
            !double.IsFinite(rx.Antenna.HalfBeamwidthRad) || rx.Antenna.HalfBeamwidthRad <= 0.0 || rx.Antenna.HalfBeamwidthRad > Math.PI ||
            !double.IsFinite(rx.Antenna.SidelobeGainLin) || rx.Antenna.SidelobeGainLin < 0.0 || rx.Antenna.SidelobeGainLin > rx.Antenna.MainlobeGainLin)
        {
            throw new ArgumentOutOfRangeException(nameof(rx));
        }

        FrontEndConfig.ValidateConfig(in cfg);

        if (!double.IsFinite(pos.X) || !double.IsFinite(pos.Y) || !double.IsFinite(pos.Z) ||
            !double.IsFinite(vel.X) || !double.IsFinite(vel.Y) || !double.IsFinite(vel.Z) ||
            !double.IsFinite(boresight.X) || !double.IsFinite(boresight.Y) || !double.IsFinite(boresight.Z) ||
            ((boresight.X * boresight.X) + (boresight.Y * boresight.Y) + (boresight.Z * boresight.Z)) <= 0.0 ||
            !double.IsFinite(scanAngle))
        {
            throw new ArgumentOutOfRangeException(nameof(pos));
        }
    }

    private static void ValidateEmissionBasic(in RfEmission e, string paramName)
    {
        if (!Enum.IsDefined(e.WaveformKind) ||
            !Enum.IsDefined(e.Coherence) ||
            !Enum.IsDefined(e.PrfRegime) ||
            !double.IsFinite(e.PositionM.X) || !double.IsFinite(e.PositionM.Y) || !double.IsFinite(e.PositionM.Z) ||
            !double.IsFinite(e.CenterFrequencyHz) || e.CenterFrequencyHz <= 0.0 ||
            !double.IsFinite(e.BandwidthHz) || e.BandwidthHz < 0.0 ||
            !double.IsFinite(e.PrfHz) || e.PrfHz < 0.0 ||
            !double.IsFinite(e.PulseWidthS) || e.PulseWidthS < 0.0 ||
            !double.IsFinite(e.DwellS) || e.DwellS < 0.0 ||
            !double.IsFinite(e.PeakPowerW) || e.PeakPowerW < 0.0 ||
            !double.IsFinite(e.SystemLossLin) || e.SystemLossLin <= 0.0 ||
            !double.IsFinite(e.Antenna.MainlobeGainLin) || e.Antenna.MainlobeGainLin <= 0.0 ||
            !double.IsFinite(e.Antenna.HalfBeamwidthRad) || e.Antenna.HalfBeamwidthRad <= 0.0 || e.Antenna.HalfBeamwidthRad > Math.PI ||
            !double.IsFinite(e.Antenna.SidelobeGainLin) || e.Antenna.SidelobeGainLin < 0.0 ||
            e.Antenna.SidelobeGainLin > e.Antenna.MainlobeGainLin ||
            !double.IsFinite(e.Deception.RangeOffsetM) ||
            !double.IsFinite(e.Deception.DopplerOffsetMps) ||
            !double.IsFinite(e.Deception.AmModDepth) || e.Deception.AmModDepth < 0.0 ||
            !double.IsFinite(e.Deception.CrossEyeGainRatio) || e.Deception.CrossEyeGainRatio < 0.0 ||
            !double.IsFinite(e.Deception.CrossEyePhaseRad))
        {
            throw new ArgumentOutOfRangeException(paramName);
        }
    }

    private static void ValidateTargetBasic(in RfTargetDescriptor t)
    {
        if (!double.IsFinite(t.PositionM.X) || !double.IsFinite(t.PositionM.Y) || !double.IsFinite(t.PositionM.Z) ||
            !double.IsFinite(t.VelocityMps.X) || !double.IsFinite(t.VelocityMps.Y) || !double.IsFinite(t.VelocityMps.Z) ||
            !double.IsFinite(t.BodyToWorld.X) || !double.IsFinite(t.BodyToWorld.Y) || !double.IsFinite(t.BodyToWorld.Z) || !double.IsFinite(t.BodyToWorld.W) ||
            Math.Abs((t.BodyToWorld.X * t.BodyToWorld.X) + (t.BodyToWorld.Y * t.BodyToWorld.Y) + (t.BodyToWorld.Z * t.BodyToWorld.Z) + (t.BodyToWorld.W * t.BodyToWorld.W) - 1.0) > 1e-6 ||
            !double.IsFinite(t.Rcs.NoseRcsM2) || t.Rcs.NoseRcsM2 <= 0.0 ||
            !double.IsFinite(t.Rcs.BeamRcsM2) || t.Rcs.BeamRcsM2 <= 0.0 ||
            !double.IsFinite(t.Rcs.TailRcsM2) || t.Rcs.TailRcsM2 <= 0.0 ||
            !double.IsFinite(t.PhysicalLengthM) || t.PhysicalLengthM < 0.0 ||
            t.SwerlingCase > 4 ||
            !Enum.IsDefined(t.PropulsionKind) ||
            !double.IsFinite(t.InCellChaffRcsM2) || t.InCellChaffRcsM2 < 0.0)
        {
            throw new ArgumentOutOfRangeException(nameof(t));
        }
    }
}
