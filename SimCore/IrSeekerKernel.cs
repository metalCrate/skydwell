using System;
using System.IO;
using SimCore.Contracts;

namespace SimCore;

/// <summary>
/// Pure, zero-allocation, deterministic blind Gen 1-3 infrared seeker kernel.
/// <para>
/// The kernel consumes only blind physical observables: <see cref="RadiantPrimitive"/> band
/// intensities routed through <see cref="OpticalPathIntegrator"/> (optical-geometric horizon,
/// terrain, cloud field, two-layer signed contrast and background/path radiance) and
/// <see cref="DircmBeam"/> on-dome irradiance. It never inspects entity identity of any kind.
/// </para>
/// <para>
/// Signal / noise model. Per dwell k the in-band contrast irradiance is the signed contrast
/// reported by the integrator. Hot-source channels use the positive part (a colder-than-sky
/// silhouette is not an emitter); the Gen 3 Near-UV channel uses the negative part (silhouette).
/// The effective band noise irradiance is
/// <c>N_eff^2 = NEI_eff^2 + c_blip,b * E_bgPixel,b</c>, where <c>E_bgPixel,b</c> is the
/// integrator's in-band background-pixel irradiance (target-plane sky/terrain radiance plus
/// foreground path radiance L_path over the seeker IFOV) and <c>c_blip,b</c> is the per-band
/// BLIP shot-noise coefficient (W/m^2). The read-noise NEI therefore sets the cooled/un cooled
/// detector floor while the foreground BLIP term sets the sky-background-limited acquisition
/// range. SNR = sum of admitted in-band dwell irradiance / effective noise of the strongest
/// admitted dwell.
/// </para>
/// </summary>
public static class IrSeekerKernel
{
    private const double TwoPi = 6.2831853071795864769;
    private const double Epsilon = 1e-12;

    // =====================================================================================
    // Public API
    // =====================================================================================

    /// <summary>Creates the explicit initial state: Searching, caged along body +X, full coolant bottle, zero memory.</summary>
    public static IrSeekerState InitializeState(in IrSeekerSpec spec, ulong noiseSeed = 0, int cadencePhaseTicks = 0)
    {
        ArgumentNullException.ThrowIfNull(spec);

        spec.Validate();
        if (spec.Kind == IrSeekerKind.Gen4Iir)
        {
            Gen4IirState iir = Gen4IirKernel.InitializeState(in spec, noiseSeed, cadencePhaseTicks);
            return new IrSeekerState
            {
                Phase = IrSeekerPhase.Searching,
                Mode = IrSeekerMode.ImagingFpa,
                GimbalDirBody = iir.GimbalDirBody,
                Iir = iir,
            };
        }

        bool cooled = spec.Kind != IrSeekerKind.Gen1Reticle;
        bool exhausted = cooled && !(spec.CoolantDurationS > 0.0);
        return new IrSeekerState
        {
            Phase = IrSeekerPhase.Searching,
            Mode = ResolveBaseMode(spec),
            GimbalDirBody = new Vec3d(1.0, 0.0, 0.0),
            CoolantRemainingS = cooled ? (exhausted ? 0.0 : spec.CoolantDurationS) : 0.0,
            CoolantExhausted = exhausted,
        };
    }

    /// <summary>
    /// Evaluates one seeker tick. Returns true when the seeker has a usable tone (phase Locked or
    /// Coasting) and <paramref name="estimate"/> is valid; otherwise the estimate is default.
    /// </summary>
    public static bool Evaluate(
        in IrSeekerSpec spec,
        in IrSeekerState prior,
        ReadOnlySpan<RadiantPrimitive> primitives,
        ReadOnlySpan<DircmBeam> dircmBeams,
        in OpticalEnvironment environment,
        Vec3d sensorPositionM,
        Vec3d sensorVelocityMps,
        Quatd sensorBodyToWorld,
        double simTimeS,
        double dt,
        out IrSeekerState next,
        out OrdnanceTrackEstimate estimate,
        out IrSeekerDiagnostics diagnostics,
        IIirRasterizer? iirRasterizer = null,
        bool digitalHybridGnc = true,
        bool imuInsActive = true,
        ulong noiseSeed = 0,
        int cadencePhaseTicks = 0)
    {
        ArgumentNullException.ThrowIfNull(spec);

        spec.Validate();
        ArgumentNullException.ThrowIfNull(environment);

        if (!IsFinite(sensorPositionM) || !IsFinite(sensorVelocityMps))
        {
            throw new ArgumentOutOfRangeException(nameof(sensorPositionM), "Sensor position and velocity must be finite.");
        }

        Quatd q = NormalizeQuaternion(sensorBodyToWorld);
        Quatd qInv = FrameRotation.Inverse(q);
        if (!double.IsFinite(simTimeS) || simTimeS < 0.0)
        {
            throw new ArgumentOutOfRangeException(nameof(simTimeS), "Simulation time must be finite and nonnegative.");
        }

        if (!double.IsFinite(dt) || dt < 0.0)
        {
            throw new ArgumentOutOfRangeException(nameof(dt), "Time step must be finite and nonnegative.");
        }

        if (spec.Kind == IrSeekerKind.Gen4Iir)
        {
            return Gen4IirKernel.Evaluate(
                in spec,
                in prior,
                primitives,
                dircmBeams,
                in environment,
                sensorPositionM,
                sensorVelocityMps,
                q,
                simTimeS,
                dt,
                digitalHybridGnc,
                imuInsActive,
                noiseSeed,
                cadencePhaseTicks,
                iirRasterizer,
                out next,
                out estimate,
                out diagnostics);
        }

        // A zero gimbal direction marks the default pre-first-tick state; start from the explicit initial state.
        IrSeekerState p = prior;
        if (!IsFinite(p.GimbalDirBody) || NormSq(p.GimbalDirBody) < 0.25)
        {
            p = InitializeState(in spec);
        }

        IrSeekerKind kind = spec.Kind;
        IrSeekerMode baseMode = ResolveBaseMode(spec);

        // ------------------------------------------------------------------ cryo-coolant / effective NEI
        double coolantRemaining = p.CoolantRemainingS;
        bool exhausted = p.CoolantExhausted;
        if (kind != IrSeekerKind.Gen1Reticle)
        {
            if (exhausted)
            {
                coolantRemaining = 0.0;
            }
            else
            {
                coolantRemaining = p.CoolantRemainingS - dt;
                if (!(coolantRemaining > 0.0))
                {
                    coolantRemaining = 0.0;
                    exhausted = true;
                }
            }
        }
        else
        {
            coolantRemaining = 0.0;
            exhausted = false;
        }

        double nei = (kind != IrSeekerKind.Gen1Reticle && exhausted) ? spec.UncooledNoiseEquivalentIrradianceWm2 : spec.NoiseEquivalentIrradianceWm2;

        // ------------------------------------------------------------------ boresight, gimbal basis, coast advance
        Vec3d gimbalPriorBody = NormalizeOrZero(p.GimbalDirBody);
        if (IsZero(gimbalPriorBody))
        {
            gimbalPriorBody = new Vec3d(1.0, 0.0, 0.0);
        }

        Vec3d boresightPriorWorld = NormalizeOrZero(Rotate(q, gimbalPriorBody));
        bool wasCoasting = p.Phase == IrSeekerPhase.Coasting;
        bool settling = p.Phase == IrSeekerPhase.Locked && p.PostCoastHoldS > 0.0;
        Vec3d rateMemory = default;
        Vec3d gateBody = gimbalPriorBody;
        if (wasCoasting)
        {
            rateMemory = ClampRate(p.CoastRateMemoryWorldRadps, spec.MaxLosRateRadps);
            Vec3d advancedWorld = NormalizeOrZero(RotateAboutAxis(boresightPriorWorld, rateMemory, dt));
            if (!IsZero(advancedWorld))
            {
                gateBody = NormalizeOrZero(Rotate(qInv, advancedWorld));
            }
        }

        // During a coast and during the short post-coast settling hold the seeker only accepts energy
        // inside the narrowed dwell gate; full scan-FOV tracking resumes after the hold, by which time a
        // flare that separated from the target has drifted out of the instantaneous field of view.
        // The gate is the scan/tracking FOV (ScanFovRad); the detector pixel solid angle (IfovRad) only
        // enters the optical path's background/BLIP irradiance.
        double gateRad = (wasCoasting || settling) ? Math.Min(spec.IrccmNarrowGateRad, spec.ScanFovRad) : spec.ScanFovRad;
        Vec3d rightB;
        Vec3d downB;
        BuildGimbalBasis(gateBody, out rightB, out downB);
        Vec3d gateWorld = NormalizeOrZero(Rotate(q, gateBody));

        // ------------------------------------------------------------------ mode selection (Gen 3 Near-UV day / night fallback)
        IrSeekerMode mode = baseMode;
        bool nearUvVariant = kind == IrSeekerKind.Gen3TwoColor &&
            (spec.PreferredMode == IrSeekerMode.TwoColorNearUv || baseMode == IrSeekerMode.TwoColorNearUv);
        if (nearUvVariant)
        {
            double nearUvBackgroundWm2 = EvaluateNearUvBackground(environment, sensorPositionM, gateWorld, spec.IfovRad);
            bool daytime = nearUvBackgroundWm2 > spec.NearUvDaylightThresholdWm2;
            mode = daytime ? IrSeekerMode.TwoColorNearUv : IrSeekerMode.RosetteFallback;
        }

        // ------------------------------------------------------------------ sun exclusion cone (environment part)
        Vec3d sunDir = NormalizeOrZero(environment.SunDirectionWorld);
        bool sunDirValid = !IsZero(sunDir);
        double sunAngle = sunDirValid ? AngleBetween(gateWorld, sunDir) : Math.PI;
        bool withinSunCone = sunDirValid && sunAngle <= spec.SunExclusionHalfAngleRad;
        double envSunInBand = 0.0;
        if (sunDirValid && sunDir.Z > 0.0)
        {
            // Environment sun irradiance is authored above the atmosphere. Attenuate each
            // channel along the physical sensor-to-sun path (clear air, clouds, terrain) so
            // dense cloud or terrain between the seeker and the sun removes the dazzle,
            // matching the path-integrated solar primitive and the optical contract.
            double sunSwirAtSensor = CleanNonNegative(environment.SunSwirIrradianceWm2) *
                OpticalPathIntegrator.ComputeSunTransmittance(SpectralBand.Swir, sensorPositionM, in environment);
            double sunMwirContAtSensor = CleanNonNegative(environment.SunMwirContIrradianceWm2) *
                OpticalPathIntegrator.ComputeSunTransmittance(SpectralBand.MwirCont, sensorPositionM, in environment);
            double sunMwirPlumeAtSensor = CleanNonNegative(environment.SunMwirPlumeIrradianceWm2) *
                OpticalPathIntegrator.ComputeSunTransmittance(SpectralBand.MwirPlume, sensorPositionM, in environment);
            double sunNearUvAtSensor = CleanNonNegative(environment.SunNearUvIrradianceWm2) *
                OpticalPathIntegrator.ComputeSunTransmittance(SpectralBand.NearUv, sensorPositionM, in environment);
            if (kind == IrSeekerKind.Gen1Reticle)
            {
                envSunInBand = sunSwirAtSensor;
            }
            else if (kind == IrSeekerKind.Gen2Rosette)
            {
                envSunInBand = sunMwirContAtSensor + sunMwirPlumeAtSensor;
            }
            else
            {
                switch (mode)
                {
                    case IrSeekerMode.TwoColorNearUv:
                        envSunInBand = sunNearUvAtSensor + sunMwirContAtSensor + sunMwirPlumeAtSensor;
                        break;
                    case IrSeekerMode.RosetteFallback:
                        envSunInBand = sunMwirContAtSensor + sunMwirPlumeAtSensor;
                        break;
                    default:
                        envSunInBand = sunSwirAtSensor + sunMwirContAtSensor + sunMwirPlumeAtSensor;
                        break;
                }
            }
        }

        if (!(envSunInBand > 0.0) || !double.IsFinite(envSunInBand))
        {
            envSunInBand = 0.0;
        }

        // ------------------------------------------------------------------ DIRCM beams: in-band jam totals and reticle-frequency lamp pull vector
        double jamSwirTotal = 0.0;
        double jamMwirTotal = 0.0;
        double jamNearUvTotal = 0.0;
        double jamInBand = 0.0;
        double laserJamInBand = 0.0;
        double lampPullR = 0.0;
        double lampPullD = 0.0;
        double lampPullTotal = 0.0;
        bool lampKindEligible = kind == IrSeekerKind.Gen1Reticle || kind == IrSeekerKind.Gen2Rosette;
        for (int j = 0; j < dircmBeams.Length; j++)
        {
            DircmBeam beam = dircmBeams[j];
            if (!beam.Emitting)
            {
                continue;
            }

            // The beam record's OnDomeIrradianceWm2 is pre-baked for the cued victim and is
            // never used here. Evaluate the physical emitter at THIS seeker's actual position
            // and body-fixed front dome: divergence cone around the actual aim, 1/R^2 range
            // coupling at the real receiver range, cos^1.5(alpha) front-hemisphere dome
            // transmission, and the terrain/cloud/horizon optical path from beam origin to
            // receiver. An unrelated seeker outside the aimed cone or behind an occluder gets
            // an all-zero link even when the turret is at full power and cued on another missile.
            if (!DircmKernel.EvaluateReceiverLink(in beam, sensorPositionM, q, in environment, out DircmReceiverLink link))
            {
                continue;
            }

            SpectralBandValues values = link.OnDomeIrradianceWm2;
            double bSwir = CleanNonNegative(values[(int)SpectralBand.Swir]) +
                CleanNonNegative(values[(int)SpectralBand.Laser1064]) +
                CleanNonNegative(values[(int)SpectralBand.Laser1540]);
            double bMwir = CleanNonNegative(values[(int)SpectralBand.MwirCont]) +
                CleanNonNegative(values[(int)SpectralBand.MwirPlume]);
            double bUv = CleanNonNegative(values[(int)SpectralBand.NearUv]) +
                CleanNonNegative(values[(int)SpectralBand.Uvc]);

            double inBand;
            double lampBand = 0.0;
            if (kind == IrSeekerKind.Gen1Reticle)
            {
                inBand = bSwir;
                lampBand = bSwir;
                jamSwirTotal += bSwir;
            }
            else if (kind == IrSeekerKind.Gen2Rosette)
            {
                inBand = bMwir;
                lampBand = bMwir;
                jamMwirTotal += bMwir;
            }
            else
            {
                switch (mode)
                {
                    case IrSeekerMode.TwoColorNearUv:
                        inBand = bUv + bMwir;
                        jamNearUvTotal += bUv;
                        jamMwirTotal += bMwir;
                        break;
                    case IrSeekerMode.RosetteFallback:
                        inBand = bMwir;
                        jamMwirTotal += bMwir;
                        break;
                    default:
                        inBand = bSwir + bMwir;
                        jamSwirTotal += bSwir;
                        jamMwirTotal += bMwir;
                        break;
                }
            }

            jamInBand += inBand;
            if (beam.Kind == DircmKind.Laser)
            {
                laserJamInBand += inBand;
            }

            if (lampKindEligible && beam.Kind == DircmKind.ArcLamp && beam.ModulatedAtReticle && lampBand > 0.0)
            {
                double freq = beam.ModulationFrequencyHz;
                if (double.IsFinite(freq) && Math.Abs(freq - spec.ReticleSpinHz) <= spec.IrccmLampFrequencyToleranceHz)
                {
                    Vec3d apparent = NormalizeOrZero(Sub(beam.OriginM, sensorPositionM));
                    if (IsZero(apparent))
                    {
                        apparent = NormalizeOrZero(Scale(beam.DirectionWorld, -1.0));
                    }

                    if (!IsZero(apparent))
                    {
                        Vec3d appBody = NormalizeOrZero(Rotate(qInv, apparent));
                        double jr = Dot(appBody, rightB);
                        double jd = Dot(appBody, downB);
                        double jf = Dot(appBody, gateBody);
                        double jSin = Math.Sqrt((jr * jr) + (jd * jd));
                        double jTheta = Math.Atan2(jSin, jf);
                        if (jTheta <= spec.ScanFovRad + 1e-12)
                        {
                            double phiJ = jSin > 1e-12 ? Math.Atan2(jd, jr) : 0.0;
                            double deltaPhi = beam.ModulationPhaseOffsetRad + (TwoPi * (freq - spec.ReticleSpinHz) * simTimeS);
                            if (!double.IsFinite(deltaPhi))
                            {
                                deltaPhi = 0.0;
                            }

                            double thetaJ = phiJ + deltaPhi;
                            lampPullR += lampBand * Math.Cos(thetaJ);
                            lampPullD += lampBand * Math.Sin(thetaJ);
                            lampPullTotal += lampBand;
                        }
                    }
                }
            }
        }

        if (!double.IsFinite(jamInBand) || jamInBand < 0.0)
        {
            jamInBand = 0.0;
        }

        if (!double.IsFinite(laserJamInBand) || laserJamInBand < 0.0)
        {
            laserJamInBand = 0.0;
        }

        bool dazzled = laserJamInBand >= spec.LaserDazzleThresholdWm2;

        // ------------------------------------------------------------------ dwell accumulation over blind primitives
        SpectralBandMask bands;
        if (kind == IrSeekerKind.Gen1Reticle)
        {
            bands = SpectralBandMask.Swir;
        }
        else if (kind == IrSeekerKind.Gen2Rosette)
        {
            bands = SpectralBandMask.MwirCont | SpectralBandMask.MwirPlume;
        }
        else if (mode == IrSeekerMode.TwoColorRatio)
        {
            bands = SpectralBandMask.Swir | SpectralBandMask.MwirCont | SpectralBandMask.MwirPlume;
        }
        else
        {
            // Near-UV mode and night rosette fallback both evaluate Near-UV/SWIR/MWIR so every diagnostic is populated.
            bands = SpectralBandMask.NearUv | SpectralBandMask.Swir | SpectralBandMask.MwirCont | SpectralBandMask.MwirPlume;
        }

        double nearUvNei = spec.NearUvNoiseEquivalentIrradianceWm2;
        double nearUvNeiSq = nearUvNei * nearUvNei;
        double neiSq = nei * nei;

        int inField = 0;
        int rejected = 0;
        int domState = 0;
        double domMetric = 0.0;
        double domMwir = 0.0;
        double domSwir = 0.0;
        double domUv = 0.0;

        double sumTrack = 0.0;
        double sumEw = 0.0;
        double numR = 0.0;
        double numD = 0.0;
        double numWR = 0.0;
        double numWD = 0.0;
        double centroidWX = 0.0;
        double centroidWY = 0.0;
        double centroidWZ = 0.0;
        double bestSignal = 0.0;
        double bestNoise = nei;
        bool sunPrimDazzle = false;

        for (int k = 0; k < primitives.Length; k++)
        {
            RadiantPrimitive pr = primitives[k];
            Vec3d rel = Sub(pr.PositionM, sensorPositionM);
            double rangeSq = Dot(rel, rel);
            if (!double.IsFinite(rangeSq) || rangeSq <= Epsilon)
            {
                continue;
            }

            double range = Math.Sqrt(rangeSq);
            Vec3d dWorld = new Vec3d(rel.X / range, rel.Y / range, rel.Z / range);
            Vec3d dBody = Rotate(qInv, dWorld);
            double rcomp = Dot(dBody, rightB);
            double dcomp = Dot(dBody, downB);
            double fcomp = Dot(dBody, gateBody);
            double sinTheta = Math.Sqrt((rcomp * rcomp) + (dcomp * dcomp));
            double theta = Math.Atan2(sinTheta, fcomp);

            // Solar exclusion is decided for any unoccluded emitter inside the solar cone,
            // even when it lies outside the tracking gate (a solar disk at the edge of the
            // 15-degree exclusion cone is normally far outside the 2-degree IFOV). Evaluate
            // that primitive's physical path once here and reuse the result for tracking.
            OpticalPathResult result = default;
            bool pathEvaluated = false;
            if (sunDirValid && AngleBetween(dWorld, sunDir) <= spec.SunExclusionHalfAngleRad)
            {
                var sunRequest = new OpticalPathRequest
                {
                    FromM = sensorPositionM,
                    ToM = pr.PositionM,
                    Bands = bands,
                    Target = pr,
                    IfovRad = spec.IfovRad,
                };
                result = OpticalPathIntegrator.Evaluate(in environment, in sunRequest);
                pathEvaluated = true;
                if (!result.Occluded && result.CloudOpticalDepth < CloudVolumeField.EarlyExitOpticalDepth)
                {
                    double sunSwir = FiniteOrZero(result.GetSignedContrastIrradianceWm2(SpectralBand.Swir));
                    double sunMwirCont = FiniteOrZero(result.GetSignedContrastIrradianceWm2(SpectralBand.MwirCont));
                    double sunMwirPlume = FiniteOrZero(result.GetSignedContrastIrradianceWm2(SpectralBand.MwirPlume));
                    double sunNearUv = FiniteOrZero(result.GetSignedContrastIrradianceWm2(SpectralBand.NearUv));
                    double sunInBand = (sunSwir > 0.0 ? sunSwir : 0.0) +
                        (sunMwirCont > 0.0 ? sunMwirCont : 0.0) +
                        (sunMwirPlume > 0.0 ? sunMwirPlume : 0.0) +
                        (sunNearUv > 0.0 ? sunNearUv : 0.0);
                    if (sunInBand >= spec.SunDazzleThresholdWm2)
                    {
                        sunPrimDazzle = true;
                    }
                }
            }

            if (theta > gateRad + 1e-12)
            {
                continue;
            }

            double cosPhi = sinTheta > 1e-12 ? rcomp / sinTheta : 0.0;
            double sinPhi = sinTheta > 1e-12 ? dcomp / sinTheta : 1.0;
            double rNorm = theta / spec.ScanFovRad;
            if (rNorm > 1.0)
            {
                rNorm = 1.0;
            }

            if (rNorm < 0.0)
            {
                rNorm = 0.0;
            }

            if (!pathEvaluated)
            {
                var request = new OpticalPathRequest
                {
                    FromM = sensorPositionM,
                    ToM = pr.PositionM,
                    Bands = bands,
                    Target = pr,
                    IfovRad = spec.IfovRad,
                };
                result = OpticalPathIntegrator.Evaluate(in environment, in request);
            }

            if (result.Occluded)
            {
                continue;
            }

            inField++;

            double dSwir = FiniteOrZero(result.GetSignedContrastIrradianceWm2(SpectralBand.Swir));
            double dMc = FiniteOrZero(result.GetSignedContrastIrradianceWm2(SpectralBand.MwirCont));
            double dMp = FiniteOrZero(result.GetSignedContrastIrradianceWm2(SpectralBand.MwirPlume));
            double dUv = FiniteOrZero(result.GetSignedContrastIrradianceWm2(SpectralBand.NearUv));
            double swPos = dSwir > 0.0 ? dSwir : 0.0;
            double mcPos = dMc > 0.0 ? dMc : 0.0;
            double mpPos = dMp > 0.0 ? dMp : 0.0;
            double mwir = mcPos + mpPos;

            double bgSw = CleanNonNegative(result.GetBackgroundPixelIrradianceWm2(SpectralBand.Swir));
            double bgMc = CleanNonNegative(result.GetBackgroundPixelIrradianceWm2(SpectralBand.MwirCont));
            double bgMp = CleanNonNegative(result.GetBackgroundPixelIrradianceWm2(SpectralBand.MwirPlume));
            double bgUv = CleanNonNegative(result.GetBackgroundPixelIrradianceWm2(SpectralBand.NearUv));

            double nSw = Math.Sqrt(neiSq + (spec.SwirBlipNoiseCoefficientWm2 * bgSw));
            double nMw = Math.Sqrt(neiSq + (spec.MwirBlipNoiseCoefficientWm2 * (bgMc + bgMp)));
            double nUv = Math.Sqrt(nearUvNeiSq + (spec.NearUvBlipNoiseCoefficientWm2 * bgUv));
            if (!double.IsFinite(nSw) || !(nSw > 0.0))
            {
                nSw = nei;
            }

            if (!double.IsFinite(nMw) || !(nMw > 0.0))
            {
                nMw = nei;
            }

            if (!double.IsFinite(nUv) || !(nUv > 0.0))
            {
                nUv = nearUvNei;
            }

            if (kind == IrSeekerKind.Gen1Reticle)
            {
                // Polar AM reticle summation with central dead-zone window w_dead(r) = clamp((r - r_dead) / (r_lin - r_dead), 0, 1).
                double e = swPos;
                double w;
                if (rNorm <= spec.DeadZoneRadius)
                {
                    w = 0.0;
                }
                else
                {
                    w = (rNorm - spec.DeadZoneRadius) / (spec.LinearZoneRadius - spec.DeadZoneRadius);
                    if (w > 1.0)
                    {
                        w = 1.0;
                    }
                }

                sumEw += e * w;
                numWR += e * w * rNorm * cosPhi;
                numWD += e * w * rNorm * sinPhi;

                sumTrack += e;
                numR += e * rNorm * cosPhi;
                numD += e * rNorm * sinPhi;
                centroidWX += e * dWorld.X;
                centroidWY += e * dWorld.Y;
                centroidWZ += e * dWorld.Z;

                if (e > bestSignal)
                {
                    bestSignal = e;
                    bestNoise = nSw;
                }

                if (domState == 0 || swPos > domMetric)
                {
                    domState = 1;
                    domMetric = swPos;
                    domMwir = 0.0;
                    domSwir = swPos;
                    domUv = 0.0;
                }
            }
            else if (kind == IrSeekerKind.Gen2Rosette)
            {
                double e = mwir;
                sumTrack += e;
                numR += e * rNorm * cosPhi;
                numD += e * rNorm * sinPhi;
                centroidWX += e * dWorld.X;
                centroidWY += e * dWorld.Y;
                centroidWZ += e * dWorld.Z;

                if (e > bestSignal)
                {
                    bestSignal = e;
                    bestNoise = nMw;
                }

                if (domState == 0 || mwir > domMetric)
                {
                    domState = 1;
                    domMetric = mwir;
                    domMwir = mwir;
                    domSwir = 0.0;
                    domUv = 0.0;
                }
            }
            else if (mode == IrSeekerMode.TwoColorRatio)
            {
                // Per-dwell two-colour gate. In-band laser jam is added to the band channels it lands in:
                // SWIR jam collapses the ratio, MWIR jam raises the numerator.
                double denom = Math.Max(dSwir + jamSwirTotal, spec.TwoColorNoiseFloorWm2);
                double numer = mwir + jamMwirTotal;
                double ratioK = denom > 0.0 ? numer / denom : 0.0;
                bool admitted = mwir > 0.0 && ratioK >= spec.TwoColorRatioThreshold;
                if (admitted)
                {
                    double e = mwir;
                    sumTrack += e;
                    numR += e * rNorm * cosPhi;
                    numD += e * rNorm * sinPhi;
                    centroidWX += e * dWorld.X;
                    centroidWY += e * dWorld.Y;
                    centroidWZ += e * dWorld.Z;
                    if (e > bestSignal)
                    {
                        bestSignal = e;
                        bestNoise = nMw;
                    }
                }
                else if (mwir > 0.0 || swPos > 0.0)
                {
                    rejected++;
                }

                if (domState == 0 || mwir > domMetric)
                {
                    domState = 1;
                    domMetric = mwir;
                    domMwir = mwir;
                    domSwir = dSwir;
                    domUv = dUv;
                }
            }
            else if (mode == IrSeekerMode.TwoColorNearUv)
            {
                // Daytime negative-contrast silhouette gate: positive-emission UV dwells (MTV) are rejected.
                double uv = dUv + jamNearUvTotal;
                bool silhouette = uv < -spec.NearUvNegativeThresholdWm2;
                if (silhouette)
                {
                    double e = -uv;
                    sumTrack += e;
                    numR += e * rNorm * cosPhi;
                    numD += e * rNorm * sinPhi;
                    centroidWX += e * dWorld.X;
                    centroidWY += e * dWorld.Y;
                    centroidWZ += e * dWorld.Z;
                    if (e > bestSignal)
                    {
                        bestSignal = e;
                        bestNoise = nUv;
                    }
                }
                else if (dUv != 0.0 || mwir > 0.0 || swPos > 0.0)
                {
                    rejected++;
                }

                double metric = Math.Abs(dUv);
                if (domState == 0 || metric > domMetric)
                {
                    domState = 1;
                    domMetric = metric;
                    domMwir = mwir;
                    domSwir = dSwir;
                    domUv = dUv;
                }
            }
            else
            {
                // Gen 3 night fallback: MWIR + rosette kinematic IRCCM, no spectral gate.
                double e = mwir;
                sumTrack += e;
                numR += e * rNorm * cosPhi;
                numD += e * rNorm * sinPhi;
                centroidWX += e * dWorld.X;
                centroidWY += e * dWorld.Y;
                centroidWZ += e * dWorld.Z;

                if (e > bestSignal)
                {
                    bestSignal = e;
                    bestNoise = nMw;
                }

                if (domState == 0 || mwir > domMetric)
                {
                    domState = 1;
                    domMetric = mwir;
                    domMwir = mwir;
                    domSwir = dSwir;
                    domUv = dUv;
                }
            }
        }

        // ------------------------------------------------------------------ aggregate measurement
        double snr = bestNoise > 0.0 ? sumTrack / bestNoise : 0.0;
        if (!double.IsFinite(snr) || snr < 0.0)
        {
            snr = 0.0;
        }

        Vec3d centroidWorld = NormalizeOrZero(new Vec3d(centroidWX, centroidWY, centroidWZ));
        bool hasCentroid = !IsZero(centroidWorld);
        double eTR = sumTrack > 0.0 ? numR / sumTrack : 0.0;
        double eTD = sumTrack > 0.0 ? numD / sumTrack : 0.0;
        if (!double.IsFinite(eTR) || !double.IsFinite(eTD))
        {
            eTR = 0.0;
            eTD = 0.0;
        }

        // Gimbal command error: Gen 1 uses the dead-zone AM discriminant; Gen 2 uses the
        // energy-weighted centroid plus reticle-frequency lamp pull; Gen 3 uses the target centroid only.
        double cmdR;
        double cmdD;
        if (kind == IrSeekerKind.Gen1Reticle)
        {
            double den = Math.Max(sumEw, bestNoise);
            cmdR = den > 0.0 ? (numWR + lampPullR) / den : 0.0;
            cmdD = den > 0.0 ? (numWD + lampPullD) / den : 0.0;
        }
        else if (kind == IrSeekerKind.Gen2Rosette)
        {
            double den = Math.Max(sumTrack, bestNoise);
            cmdR = den > 0.0 ? (numR + lampPullR) / den : 0.0;
            cmdD = den > 0.0 ? (numD + lampPullD) / den : 0.0;
        }
        else
        {
            cmdR = eTR;
            cmdD = eTD;
        }

        if (!double.IsFinite(cmdR) || !double.IsFinite(cmdD))
        {
            cmdR = 0.0;
            cmdD = 0.0;
        }

        // ------------------------------------------------------------------ diagnostics scalars (dominant dwell)
        double diagMwir = 0.0;
        double diagSwir = 0.0;
        double diagUv = 0.0;
        double diagRatio = 0.0;
        if (domState != 0)
        {
            if (kind == IrSeekerKind.Gen1Reticle)
            {
                diagMwir = 0.0;
                diagSwir = domSwir;
            }
            else if (kind == IrSeekerKind.Gen2Rosette)
            {
                diagMwir = domMwir;
                diagSwir = 0.0;
            }
            else
            {
                diagMwir = domMwir;
                diagSwir = domSwir;
                diagUv = domUv;
                double denom = Math.Max(domSwir, spec.TwoColorNoiseFloorWm2);
                diagRatio = denom > 0.0 ? domMwir / denom : 0.0;
            }
        }

        if (!double.IsFinite(diagMwir) || diagMwir < 0.0)
        {
            diagMwir = 0.0;
        }

        if (!double.IsFinite(diagSwir))
        {
            diagSwir = 0.0;
        }

        if (!double.IsFinite(diagUv))
        {
            diagUv = 0.0;
        }

        if (!double.IsFinite(diagRatio) || diagRatio < 0.0)
        {
            diagRatio = 0.0;
        }

        // ------------------------------------------------------------------ decisions
        bool sunExcluded = withinSunCone && (envSunInBand >= spec.SunDazzleThresholdWm2 || sunPrimDazzle);
        bool tone = false;
        bool brightJump = false;
        bool centJump = false;
        double jumpRad = 0.0;
        bool gimbalAtLimitFlag = false;
        bool slewSaturatedFlag = false;
        OrdnanceTrackEstimate est = default;

        IrSeekerState ns = p with
        {
            Mode = mode,
            SimTimeS = simTimeS,
            LastDtS = dt,
            TickCount = p.TickCount + 1,
            CoolantRemainingS = coolantRemaining,
            CoolantExhausted = exhausted,
        };

        if (sunExcluded || dazzled)
        {
            // Sun exclusion / laser dazzle: break an existing lock or refuse to acquire. The caged
            // gimbal holds its current direction until the cone clears.
            ns = ResetTrack(ns) with
            {
                Phase = p.Phase == IrSeekerPhase.Searching ? IrSeekerPhase.Searching : IrSeekerPhase.Lost,
                GimbalDirBody = gimbalPriorBody,
            };
        }
        else if (p.Phase == IrSeekerPhase.Locked)
        {
            bool trackValid = sumTrack > 0.0 && hasCentroid && snr >= spec.TrackSnrThreshold;
            if (!trackValid)
            {
                ns = ResetTrack(ns) with
                {
                    Phase = IrSeekerPhase.Lost,
                    GimbalDirBody = gimbalPriorBody,
                };
            }
            else
            {
                bool irccmActive = (kind == IrSeekerKind.Gen2Rosette || (kind == IrSeekerKind.Gen3TwoColor && mode == IrSeekerMode.RosetteFallback)) && !settling;
                if (irccmActive)
                {
                    // Brightness jump: current in-gate energy exceeds eta times the tracked reference
                    // baseline (an EMA of prior tracked energy) AND the raw one-tick step excess is a
                    // large enough fraction of that EMA-lag excess. The EMA gate catches a flare ignition
                    // that ramps over tens of milliseconds; the abruptness guard rejects smooth
                    // range-closure ramps, where the EMA ratio can exceed eta at high closure rates while
                    // each raw one-tick step is only a few percent (raw excess / EMA excess ~ dt/tau).
                    double baselineE = p.TrackIrradianceWm2;
                    double previousInstantE = p.TrackInstantIrradianceWm2;
                    double emaExcess = sumTrack - baselineE;
                    double rawExcess = sumTrack - previousInstantE;
                    bool abruptStep = !(previousInstantE > 0.0) || spec.IrccmBrightnessMinStepRatio <= 0.0 || rawExcess * baselineE > spec.IrccmBrightnessMinStepRatio * emaExcess * previousInstantE;
                    if (baselineE > 0.0 && sumTrack > spec.IrccmBrightnessJumpEta * baselineE && abruptStep)
                    {
                        brightJump = true;
                    }

                    // Centroid jump: deviation of the bright centroid LOS from the constant-rate prediction
                    // built from the previous tracked LOS and LOS rate. Skipped on the first two locked
                    // ticks because no measured LOS rate exists yet.
                    if (p.LockTimeS >= (2.0 * dt) - 1e-12 && !IsZero(p.LosDirWorld))
                    {
                        Vec3d prevU = NormalizeOrZero(p.LosDirWorld);
                        Vec3d predicted = NormalizeOrZero(RotateAboutAxis(prevU, ClampRate(p.LosRateWorldRadps, spec.MaxLosRateRadps), dt));
                        if (!IsZero(predicted))
                        {
                            jumpRad = AngleBetween(centroidWorld, predicted);
                            if (jumpRad > spec.IrccmCentroidStepRad)
                            {
                                centJump = true;
                            }
                        }
                    }
                }

                if (brightJump || centJump)
                {
                    double duration = Math.Clamp(spec.IrccmCoastDurationS, spec.IrccmCoastMinS, spec.IrccmCoastMaxS);
                    Vec3d mem = ClampRate(p.LosRateWorldRadps, spec.MaxLosRateRadps);
                    Vec3d freeWorld = NormalizeOrZero(RotateAboutAxis(boresightPriorWorld, mem, dt));
                    if (IsZero(freeWorld))
                    {
                        freeWorld = boresightPriorWorld;
                    }

                    Vec3d actualWorld = ClampGimbalWorld(freeWorld, q, qInv, spec.GimbalLimitRad, out bool coastClamped);
                    Vec3d actualBody = NormalizeOrZero(Rotate(qInv, actualWorld));
                    if (IsZero(actualBody))
                    {
                        actualBody = gimbalPriorBody;
                    }

                    gimbalAtLimitFlag = coastClamped;
                    double remaining = duration - dt;
                    double elapsed = 0.0;
                    bool diverged = AngleBetween(freeWorld, actualWorld) > spec.ScanFovRad;
                    if (diverged || remaining <= 0.0)
                    {
                        ns = ResetTrack(ns) with
                        {
                            Phase = IrSeekerPhase.Lost,
                            GimbalDirBody = actualBody,
                            CoastTriggerCount = p.CoastTriggerCount + 1,
                        };
                    }
                    else
                    {
                        ns = ns with
                        {
                            Phase = IrSeekerPhase.Coasting,
                            GimbalDirBody = actualBody,
                            CoastRateMemoryWorldRadps = mem,
                            CoastAnchorLosDirWorld = IsZero(p.LosDirWorld) ? boresightPriorWorld : NormalizeOrZero(p.LosDirWorld),
                            CoastRemainingS = remaining,
                            CoastElapsedS = elapsed,
                            PostCoastHoldS = 0.0,
                            LosDirWorld = actualWorld,
                            LosRateWorldRadps = mem,
                            CoastTriggerCount = p.CoastTriggerCount + 1,
                        };
                        est = OrdnanceTrackEstimate.FromAngleRate(actualWorld, mem, closingSpeedMps: 0.0, closingSpeedSource: ClosingSpeedSource.NominalConstant);
                        tone = true;
                    }
                }
                else
                {
                    SlewGimbal(gimbalPriorBody, rightB, downB, cmdR, cmdD, dt, spec.MaxSlewRateRadps, spec.ReticleGainRadpsPerUnit, spec.GimbalLimitRad, out Vec3d newGimbalBody, out bool atLimit, out bool saturated);
                    gimbalAtLimitFlag = atLimit;
                    slewSaturatedFlag = saturated;
                    Vec3d newBoresightWorld = NormalizeOrZero(Rotate(q, newGimbalBody));
                    bool centroidOut = IsZero(newBoresightWorld) || AngleBetween(centroidWorld, newBoresightWorld) > spec.ScanFovRad;
                    if (centroidOut)
                    {
                        // Gimbal stop or slew saturation let the tracked centroid exit the IFOV: clean break.
                        ns = ResetTrack(ns) with
                        {
                            Phase = IrSeekerPhase.Lost,
                            GimbalDirBody = newGimbalBody,
                        };
                    }
                    else
                    {
                        Vec3d rate = default;
                        if (dt > 0.0 && !IsZero(p.LosDirWorld))
                        {
                            Vec3d prevU = NormalizeOrZero(p.LosDirWorld);
                            Vec3d du = Scale(Sub(centroidWorld, prevU), 1.0 / dt);
                            rate = ClampRate(Cross(centroidWorld, du), spec.MaxLosRateRadps);
                        }

                        // Adapt the tracked reference-energy baseline towards the current in-gate energy.
                        double baselineAlpha = dt > 0.0 ? 1.0 - Math.Exp(-dt / spec.IrccmBrightnessBaselineTauS) : 0.0;
                        double updatedBaseline = p.TrackIrradianceWm2 + ((sumTrack - p.TrackIrradianceWm2) * baselineAlpha);
                        if (!(updatedBaseline > 0.0) || !double.IsFinite(updatedBaseline))
                        {
                            updatedBaseline = sumTrack;
                        }

                        ns = ns with
                        {
                            Phase = IrSeekerPhase.Locked,
                            GimbalDirBody = newGimbalBody,
                            LosDirWorld = centroidWorld,
                            LosRateWorldRadps = rate,
                            TrackCentroidDirBody = Rotate(qInv, centroidWorld),
                            LastCentroidErrorRd = new Vec3d(eTR, eTD, 0.0),
                            CoastRateMemoryWorldRadps = default,
                            CoastAnchorLosDirWorld = default,
                            CoastRemainingS = 0.0,
                            CoastElapsedS = 0.0,
                            PostCoastHoldS = p.PostCoastHoldS > 0.0 ? Math.Max(0.0, p.PostCoastHoldS - dt) : 0.0,
                            TrackIrradianceWm2 = updatedBaseline,
                            TrackInstantIrradianceWm2 = sumTrack,
                            TrackSnr = snr,
                            LockTimeS = p.LockTimeS + dt,
                        };
                        est = OrdnanceTrackEstimate.FromAngleRate(centroidWorld, rate, closingSpeedMps: 0.0, closingSpeedSource: ClosingSpeedSource.NominalConstant);
                        tone = true;
                    }
                }
            }
        }
        else if (p.Phase == IrSeekerPhase.Coasting)
        {
            // The gate/geometry this tick were evaluated around the free (inertially advanced) boresight.
            Vec3d freeWorld = gateWorld;
            Vec3d actualWorld = ClampGimbalWorld(freeWorld, q, qInv, spec.GimbalLimitRad, out bool coastClamped);
            Vec3d actualBody = NormalizeOrZero(Rotate(qInv, actualWorld));
            if (IsZero(actualBody))
            {
                actualBody = gimbalPriorBody;
            }

            gimbalAtLimitFlag = coastClamped;
            bool diverged = AngleBetween(freeWorld, actualWorld) > spec.ScanFovRad;
            double elapsed = p.CoastElapsedS + dt;
            double remaining = p.CoastRemainingS - dt;
            double decay = Math.Exp(-spec.IrccmCoastRateDecayPerS * elapsed);
            if (!double.IsFinite(decay) || decay < 0.0)
            {
                decay = 0.0;
            }

            Vec3d memOut = SanitizeZero(Scale(rateMemory, decay));
            if (diverged)
            {
                // Gimbal stop prevented the memory-predicted trajectory from being followed: the predicted
                // tracked centroid left the IFOV.
                ns = ResetTrack(ns) with
                {
                    Phase = IrSeekerPhase.Lost,
                    GimbalDirBody = actualBody,
                };
            }
            else if (remaining > 0.0)
            {
                ns = ns with
                {
                    Phase = IrSeekerPhase.Coasting,
                    GimbalDirBody = actualBody,
                    CoastRemainingS = remaining,
                    CoastElapsedS = elapsed,
                    PostCoastHoldS = 0.0,
                    LosDirWorld = actualWorld,
                    LosRateWorldRadps = memOut,
                };
                est = OrdnanceTrackEstimate.FromAngleRate(actualWorld, memOut, closingSpeedMps: 0.0, closingSpeedSource: ClosingSpeedSource.NominalConstant);
                tone = true;
            }
            else
            {
                // Coast complete: reacquire the first post-coast peak inside the narrowed gate closest to
                // the extrapolated trajectory, or declare the lock lost.
                bool reacquired = sumTrack > 0.0 && hasCentroid && snr >= spec.TrackSnrThreshold;
                Vec3d newGimbalBody = actualBody;
                bool reacquiredOk = false;
                if (reacquired)
                {
                    double reCmdR = eTR;
                    double reCmdD = eTD;
                    SlewGimbal(gateBody, rightB, downB, reCmdR, reCmdD, dt, spec.MaxSlewRateRadps, spec.ReticleGainRadpsPerUnit, spec.GimbalLimitRad, out newGimbalBody, out bool reAtLimit, out bool reSaturated);
                    gimbalAtLimitFlag = reAtLimit;
                    slewSaturatedFlag = reSaturated;
                    Vec3d newBoresightWorld = NormalizeOrZero(Rotate(q, newGimbalBody));
                    reacquiredOk = !IsZero(newBoresightWorld) && AngleBetween(centroidWorld, newBoresightWorld) <= spec.ScanFovRad;
                }

                if (reacquired && reacquiredOk)
                {
                    ns = ns with
                    {
                        Phase = IrSeekerPhase.Locked,
                        GimbalDirBody = newGimbalBody,
                        LosDirWorld = centroidWorld,
                        LosRateWorldRadps = memOut,
                        TrackCentroidDirBody = Rotate(qInv, centroidWorld),
                        LastCentroidErrorRd = new Vec3d(eTR, eTD, 0.0),
                        CoastRateMemoryWorldRadps = default,
                        CoastAnchorLosDirWorld = default,
                        CoastRemainingS = 0.0,
                        CoastElapsedS = 0.0,
                        PostCoastHoldS = spec.IrccmCoastMinS,
                        TrackIrradianceWm2 = sumTrack,
                        TrackInstantIrradianceWm2 = sumTrack,
                        TrackSnr = snr,
                        LockTimeS = p.LockTimeS + dt,
                    };
                    est = OrdnanceTrackEstimate.FromAngleRate(centroidWorld, memOut, closingSpeedMps: 0.0, closingSpeedSource: ClosingSpeedSource.NominalConstant);
                    tone = true;
                }
                else
                {
                    ns = ResetTrack(ns) with
                    {
                        Phase = IrSeekerPhase.Lost,
                        GimbalDirBody = actualBody,
                    };
                }
            }
        }
        else
        {
            // Searching or Lost: caged / slaved boresight holds until a tone is established.
            bool acquired = sumTrack > 0.0 && hasCentroid && snr >= spec.AcquisitionSnrThreshold;
            if (acquired)
            {
                SlewGimbal(gimbalPriorBody, rightB, downB, cmdR, cmdD, dt, spec.MaxSlewRateRadps, spec.ReticleGainRadpsPerUnit, spec.GimbalLimitRad, out Vec3d newGimbalBody, out bool atLimit, out bool saturated);
                gimbalAtLimitFlag = atLimit;
                slewSaturatedFlag = saturated;
                Vec3d newBoresightWorld = NormalizeOrZero(Rotate(q, newGimbalBody));
                bool centroidOut = IsZero(newBoresightWorld) || AngleBetween(centroidWorld, newBoresightWorld) > spec.ScanFovRad;
                if (centroidOut)
                {
                    ns = ResetTrack(ns) with
                    {
                        Phase = IrSeekerPhase.Lost,
                        GimbalDirBody = newGimbalBody,
                    };
                }
                else
                {
                    ns = ns with
                    {
                        Phase = IrSeekerPhase.Locked,
                        GimbalDirBody = newGimbalBody,
                        LosDirWorld = centroidWorld,
                        LosRateWorldRadps = default,
                        TrackCentroidDirBody = Rotate(qInv, centroidWorld),
                        LastCentroidErrorRd = new Vec3d(eTR, eTD, 0.0),
                        CoastRateMemoryWorldRadps = default,
                        CoastAnchorLosDirWorld = default,
                        CoastRemainingS = 0.0,
                        CoastElapsedS = 0.0,
                        PostCoastHoldS = 0.0,
                        TrackIrradianceWm2 = sumTrack,
                        TrackInstantIrradianceWm2 = sumTrack,
                        TrackSnr = snr,
                        LockTimeS = dt,
                    };
                    est = OrdnanceTrackEstimate.FromAngleRate(centroidWorld, default, closingSpeedMps: 0.0, closingSpeedSource: ClosingSpeedSource.NominalConstant);
                    tone = true;
                }
            }
            else
            {
                ns = ResetTrack(ns) with
                {
                    Phase = p.Phase == IrSeekerPhase.Lost ? IrSeekerPhase.Lost : IrSeekerPhase.Searching,
                    GimbalDirBody = gimbalPriorBody,
                    TrackSnr = 0.0,
                };
            }
        }

        diagnostics = new IrSeekerDiagnostics
        {
            Mode = mode,
            Tone = tone,
            Snr = snr,
            MwirIrradianceWm2 = diagMwir,
            SwirIrradianceWm2 = diagSwir,
            NearUvContrastWm2 = diagUv,
            Ratio = diagRatio,
            SunExcluded = sunExcluded,
            IrccmCoasting = ns.Phase == IrSeekerPhase.Coasting,
            CoastRemainingS = ns.Phase == IrSeekerPhase.Coasting ? ns.CoastRemainingS : 0.0,
            EffectiveNei = nei,
            JamIrradianceWm2 = jamInBand,
            PrimitivesInField = inField,
            TrackedIrradianceWm2 = sumTrack,
            LampPullIrradianceWm2 = lampPullTotal,
            Dazzled = dazzled,
            IrccmBrightnessJump = brightJump,
            IrccmCentroidJump = centJump,
            CentroidJumpRad = jumpRad,
            SpectralRejectedPrimitives = rejected,
            CoastTriggerCount = ns.CoastTriggerCount,
            GimbalAtLimit = gimbalAtLimitFlag,
            SlewSaturated = slewSaturatedFlag,
        };

        next = ns;
        estimate = est;
#if SIM_INVARIANTS
        ValidateState(in ns, in spec);
#endif
        return tone;
    }

    /// <summary>
    /// Writes every field of <paramref name="state"/> to <paramref name="writer"/> in a fixed
    /// little-endian order (phase, mode, seven vectors, coolant/coast/track scalars, counters).
    /// The byte sequence is deterministic and covers the complete state.
    /// </summary>
    public static void WriteStateHash(in IrSeekerState state, BinaryWriter writer)
    {
        ArgumentNullException.ThrowIfNull(writer);

        if (state.Mode == IrSeekerMode.ImagingFpa || state.Iir.Initialized)
        {
            Gen4IirState iir = state.Iir;
            Gen4IirKernel.WriteStateHash(in iir, writer);
            return;
        }

        writer.Write((byte)state.Phase);
        writer.Write((byte)state.Mode);
        WriteVector(writer, state.GimbalDirBody);
        WriteVector(writer, state.LosDirWorld);
        WriteVector(writer, state.LosRateWorldRadps);
        WriteVector(writer, state.TrackCentroidDirBody);
        WriteVector(writer, state.LastCentroidErrorRd);
        WriteVector(writer, state.CoastRateMemoryWorldRadps);
        WriteVector(writer, state.CoastAnchorLosDirWorld);
        writer.Write(state.CoolantRemainingS);
        writer.Write(state.CoolantExhausted);
        writer.Write(state.CoastRemainingS);
        writer.Write(state.CoastElapsedS);
        writer.Write(state.PostCoastHoldS);
        writer.Write(state.TrackIrradianceWm2);
        writer.Write(state.TrackInstantIrradianceWm2);
        writer.Write(state.TrackSnr);
        writer.Write(state.LockTimeS);
        writer.Write(state.SimTimeS);
        writer.Write(state.LastDtS);
        writer.Write(state.TickCount);
        writer.Write(state.CoastTriggerCount);
    }

    /// <summary>
    /// Validates a seeker state against its spec. Throws <see cref="InvalidOperationException"/>
    /// for non-finite or out-of-domain values, undefined enums, non-unit directions, a gimbal
    /// beyond its mechanical limit, an inconsistent cooling/coast/track combination, or a tracked
    /// centroid outside the IFOV. <c>default(IrSeekerState)</c> and <see cref="InitializeState"/>
    /// are valid pre-first-tick states.
    /// </summary>
    public static void ValidateState(in IrSeekerState state, in IrSeekerSpec spec)
    {
        if (spec is null)
        {
            throw new InvalidOperationException("IR seeker spec is null.");
        }

        try
        {
            spec.Validate();
        }
        catch (ArgumentException ex)
        {
            throw new InvalidOperationException("IR seeker spec is invalid.", ex);
        }

        if (spec.Kind == IrSeekerKind.Gen4Iir && (state.Iir.Initialized || state.Mode == IrSeekerMode.ImagingFpa || state.TickCount > 0))
        {
            Gen4IirKernel.ValidateState(in state, in spec);
            return;
        }

        if (state.Phase is not (IrSeekerPhase.Searching or IrSeekerPhase.Locked or IrSeekerPhase.Coasting or IrSeekerPhase.Lost))
        {
            throw new InvalidOperationException("IR seeker state has an undefined phase.");
        }

        if (state.Mode != IrSeekerMode.None && !ModeValidForKind(state.Mode, spec.Kind))
        {
            throw new InvalidOperationException("IR seeker state has a mode that is invalid for its kind.");
        }

        if (state.TickCount == 0 && state.Mode == IrSeekerMode.None && state.Phase != IrSeekerPhase.Searching)
        {
            throw new InvalidOperationException("Pre-first-tick IR seeker state must be Searching.");
        }

        // Every numeric field must be finite.
        if (!IsFinite(state.GimbalDirBody) || !IsFinite(state.LosDirWorld) || !IsFinite(state.LosRateWorldRadps) ||
            !IsFinite(state.TrackCentroidDirBody) || !IsFinite(state.LastCentroidErrorRd) ||
            !IsFinite(state.CoastRateMemoryWorldRadps) || !IsFinite(state.CoastAnchorLosDirWorld) ||
            !double.IsFinite(state.CoolantRemainingS) || !double.IsFinite(state.CoastRemainingS) ||
            !double.IsFinite(state.CoastElapsedS) || !double.IsFinite(state.PostCoastHoldS) || !double.IsFinite(state.TrackIrradianceWm2) ||
            !double.IsFinite(state.TrackInstantIrradianceWm2) ||
            !double.IsFinite(state.TrackSnr) || !double.IsFinite(state.LockTimeS) ||
            !double.IsFinite(state.SimTimeS) || !double.IsFinite(state.LastDtS))
        {
            throw new InvalidOperationException("IR seeker state contains a non-finite value.");
        }

        if (state.CoolantRemainingS < 0.0 || state.CoastRemainingS < 0.0 || state.CoastElapsedS < 0.0 ||
            state.PostCoastHoldS < 0.0 || state.TrackIrradianceWm2 < 0.0 || state.TrackInstantIrradianceWm2 < 0.0 || state.TrackSnr < 0.0 || state.LockTimeS < 0.0 ||
            state.SimTimeS < 0.0 || state.LastDtS < 0.0 || state.CoastTriggerCount != 0 && state.TickCount == 0)
        {
            throw new InvalidOperationException("IR seeker state contains a negative scalar or a counter inconsistent with its tick count.");
        }

        bool preFirstTick = state.TickCount == 0 && IsZero(state.GimbalDirBody);
        if (preFirstTick)
        {
            // default(IrSeekerState): all-zero, Searching, no track, no memory, coolant not yet drawn.
            if (state.Phase != IrSeekerPhase.Searching || state.Mode != IrSeekerMode.None)
            {
                throw new InvalidOperationException("Default pre-first-tick IR seeker state must be Searching with Mode None.");
            }

            if (!IsZero(state.LosDirWorld) || !IsZero(state.LosRateWorldRadps) || !IsZero(state.TrackCentroidDirBody) ||
                !IsZero(state.LastCentroidErrorRd) || !IsZero(state.CoastRateMemoryWorldRadps) ||
                !IsZero(state.CoastAnchorLosDirWorld) || state.CoolantRemainingS != 0.0 || state.CoolantExhausted ||
                state.CoastRemainingS != 0.0 || state.CoastElapsedS != 0.0 || state.PostCoastHoldS != 0.0 || state.TrackIrradianceWm2 != 0.0 || state.TrackInstantIrradianceWm2 != 0.0 ||
                state.TrackSnr != 0.0 || state.LockTimeS != 0.0 || state.LastDtS != 0.0)
            {
                throw new InvalidOperationException("Default pre-first-tick IR seeker state must have zero track, memory and coolant fields.");
            }

            return;
        }

        if (!IsUnit(state.GimbalDirBody))
        {
            throw new InvalidOperationException("IR seeker gimbal direction is not a unit vector.");
        }

        double gimbalAngle = Math.Acos(Math.Clamp(state.GimbalDirBody.X, -1.0, 1.0));
        if (gimbalAngle > spec.GimbalLimitRad + 1e-6)
        {
            throw new InvalidOperationException("IR seeker gimbal direction exceeds GimbalLimitRad.");
        }

        if (state.Mode == IrSeekerMode.None)
        {
            throw new InvalidOperationException("Evaluated IR seeker state must carry a resolved mode.");
        }

        if (state.TickCount == 0 && state.Phase != IrSeekerPhase.Searching)
        {
            throw new InvalidOperationException("Initialized IR seeker state must be Searching.");
        }

        // LockTimeS accumulates one dt per locked tick. Evaluate records SimTimeS as the
        // tick-start time and LastDtS as that tick's step, so at tick k the accumulated lock
        // duration can legitimately reach SimTimeS + LastDtS (the first tick at t=0 already
        // contributes dt). Keep the bound tied to the elapsed step rather than start time.
        double lockUpperBound = state.SimTimeS + (double.IsFinite(state.LastDtS) ? state.LastDtS : 0.0);
        if (!double.IsFinite(state.LockTimeS) || state.LockTimeS > lockUpperBound + 1e-9)
        {
            throw new InvalidOperationException("IR seeker LockTimeS exceeds elapsed simulation time.");
        }

        if (!double.IsFinite(state.CoolantRemainingS) || state.CoolantRemainingS > spec.CoolantDurationS + 1e-9)
        {
            throw new InvalidOperationException("IR seeker coolant remaining exceeds the coolant bottle duration.");
        }

        if (spec.Kind == IrSeekerKind.Gen1Reticle)
        {
            if (state.CoolantExhausted || state.CoolantRemainingS != 0.0)
            {
                throw new InvalidOperationException("Uncooled Gen 1 IR seeker state must not carry coolant.");
            }
        }
        else if (state.CoolantExhausted)
        {
            if (state.CoolantRemainingS != 0.0)
            {
                throw new InvalidOperationException("Exhausted IR seeker coolant must have zero remaining endurance.");
            }
        }
        else if (!(state.CoolantRemainingS > 0.0))
        {
            throw new InvalidOperationException("Cooled IR seeker state must have positive coolant remaining unless exhausted.");
        }

        if (state.Phase == IrSeekerPhase.Searching || state.Phase == IrSeekerPhase.Lost)
        {
            if (!IsZero(state.LosDirWorld) || !IsZero(state.LosRateWorldRadps) || !IsZero(state.TrackCentroidDirBody) ||
                !IsZero(state.LastCentroidErrorRd) || !IsZero(state.CoastRateMemoryWorldRadps) ||
                !IsZero(state.CoastAnchorLosDirWorld) || state.CoastRemainingS != 0.0 || state.CoastElapsedS != 0.0 ||
                state.PostCoastHoldS != 0.0 || state.TrackIrradianceWm2 != 0.0 || state.TrackInstantIrradianceWm2 != 0.0 || state.TrackSnr != 0.0 || state.LockTimeS != 0.0)
            {
                throw new InvalidOperationException("Searching/Lost IR seeker state must not carry track or coast memory.");
            }

            return;
        }

        if (!IsUnit(state.LosDirWorld) || !IsUnit(state.TrackCentroidDirBody))
        {
            throw new InvalidOperationException("Tracked IR seeker LOS/centroid direction is not a unit vector.");
        }

        if (state.LastCentroidErrorRd.Z != 0.0 || Math.Abs(state.LastCentroidErrorRd.X) > 2.0 || Math.Abs(state.LastCentroidErrorRd.Y) > 2.0)
        {
            throw new InvalidOperationException("IR seeker centroid error is outside its valid domain.");
        }

        double rateMag = Math.Sqrt(NormSq(state.LosRateWorldRadps));
        if (rateMag > spec.MaxLosRateRadps + 1e-6)
        {
            throw new InvalidOperationException("IR seeker LOS rate exceeds MaxLosRateRadps.");
        }

        if (state.Phase == IrSeekerPhase.Locked)
        {
            if (state.CoastRemainingS != 0.0 || state.CoastElapsedS != 0.0 || !IsZero(state.CoastRateMemoryWorldRadps) ||
                !IsZero(state.CoastAnchorLosDirWorld))
            {
                throw new InvalidOperationException("Locked IR seeker state must not carry coast memory.");
            }

            if (!(state.TrackIrradianceWm2 > 0.0) || !(state.TrackInstantIrradianceWm2 > 0.0) || state.TrackSnr + 1e-9 < spec.TrackSnrThreshold)
            {
                throw new InvalidOperationException("Locked IR seeker state must carry tracked baseline and instantaneous energies and a signal at or above TrackSnrThreshold.");
            }

            if (state.PostCoastHoldS > spec.IrccmCoastMinS + 1e-9)
            {
                throw new InvalidOperationException("Locked IR seeker post-coast hold exceeds the allowed settling window.");
            }

            double centroidOffset = AngleBetween(state.TrackCentroidDirBody, state.GimbalDirBody);
            if (centroidOffset > spec.ScanFovRad + 1e-6)
            {
                throw new InvalidOperationException("Locked IR seeker centroid lies outside the IFOV of its gimbal boresight.");
            }
        }
        else
        {
            // Coasting.
            if (!(state.CoastRemainingS > 0.0) || state.CoastElapsedS < 0.0)
            {
                throw new InvalidOperationException("Coasting IR seeker state must have positive remaining coast time.");
            }

            if (state.PostCoastHoldS != 0.0)
            {
                throw new InvalidOperationException("Coasting IR seeker state must not carry a post-coast hold.");
            }

            // Coasting keeps the last tracked baseline and raw instantaneous energies from the
            // Locked tick that entered the coast (they are not updated while coasting and are
            // cleared by ResetTrack on loss/reacquisition failure). Both must therefore be
            // present and strictly positive, just as in Locked; stale or zeroed track-energy
            // memory on a coasting state is an inconsistent combination.
            if (!(state.TrackIrradianceWm2 > 0.0) || !(state.TrackInstantIrradianceWm2 > 0.0))
            {
                throw new InvalidOperationException("Coasting IR seeker state must carry the last tracked baseline and instantaneous energies.");
            }

            if (state.CoastRemainingS > Math.Max(spec.IrccmCoastMaxS, spec.IrccmCoastDurationS) + 1e-9)
            {
                throw new InvalidOperationException("Coasting IR seeker state has an out-of-range remaining coast time.");
            }

            if (!IsUnit(state.CoastAnchorLosDirWorld))
            {
                throw new InvalidOperationException("Coasting IR seeker state has an invalid coast anchor LOS.");
            }
        }
    }

    // =====================================================================================
    // Private helpers
    // =====================================================================================

    private static IrSeekerMode ResolveBaseMode(in IrSeekerSpec spec)
    {
        switch (spec.Kind)
        {
            case IrSeekerKind.Gen1Reticle:
                return IrSeekerMode.ReticleAm;
            case IrSeekerKind.Gen2Rosette:
                return IrSeekerMode.RosetteFm;
            case IrSeekerKind.Gen3TwoColor:
                return spec.PreferredMode == IrSeekerMode.TwoColorNearUv ? IrSeekerMode.TwoColorNearUv : IrSeekerMode.TwoColorRatio;
            case IrSeekerKind.Gen4Iir:
                return IrSeekerMode.ImagingFpa;
            default:
                throw new ArgumentOutOfRangeException(nameof(spec), "Undefined IR seeker kind.");
        }
    }

    private static bool ModeValidForKind(IrSeekerMode mode, IrSeekerKind kind)
    {
        return kind switch
        {
            IrSeekerKind.Gen1Reticle => mode == IrSeekerMode.ReticleAm,
            IrSeekerKind.Gen2Rosette => mode == IrSeekerMode.RosetteFm,
            IrSeekerKind.Gen3TwoColor => mode is IrSeekerMode.TwoColorRatio or IrSeekerMode.TwoColorNearUv or IrSeekerMode.RosetteFallback,
            IrSeekerKind.Gen4Iir => mode == IrSeekerMode.ImagingFpa,
            _ => false,
        };
    }

    private static IrSeekerState ResetTrack(IrSeekerState state)
    {
        return state with
        {
            LosDirWorld = default,
            LosRateWorldRadps = default,
            TrackCentroidDirBody = default,
            LastCentroidErrorRd = default,
            CoastRateMemoryWorldRadps = default,
            CoastAnchorLosDirWorld = default,
            CoastRemainingS = 0.0,
            CoastElapsedS = 0.0,
            PostCoastHoldS = 0.0,
            TrackIrradianceWm2 = 0.0,
            TrackInstantIrradianceWm2 = 0.0,
            TrackSnr = 0.0,
            LockTimeS = 0.0,
        };
    }

    private static double EvaluateNearUvBackground(OpticalEnvironment environment, Vec3d sensorPositionM, Vec3d boresightWorld, double fovRad)
    {
        if (IsZero(boresightWorld))
        {
            return 0.0;
        }

        ReadOnlySpan<double> ranges = [5000.0, 1000.0, 200.0];
        for (int i = 0; i < ranges.Length; i++)
        {
            double range = ranges[i];
            var request = new OpticalPathRequest
            {
                FromM = sensorPositionM,
                ToM = new Vec3d(
                    sensorPositionM.X + (boresightWorld.X * range),
                    sensorPositionM.Y + (boresightWorld.Y * range),
                    sensorPositionM.Z + (boresightWorld.Z * range)),
                Bands = SpectralBandMask.NearUv,
                Target = default,
                IfovRad = fovRad,
            };
            OpticalPathResult result = OpticalPathIntegrator.Evaluate(in environment, in request);
            if (!result.Occluded)
            {
                double value = FiniteOrZero(result.GetBackgroundPixelIrradianceWm2(SpectralBand.NearUv));
                return value > 0.0 ? value : 0.0;
            }
        }

        return 0.0;
    }

    private static void SlewGimbal(
        Vec3d startBody,
        Vec3d rightB,
        Vec3d downB,
        double errorR,
        double errorD,
        double dt,
        double maxSlewRate,
        double gain,
        double gimbalLimit,
        out Vec3d newGimbalBody,
        out bool atLimit,
        out bool saturated)
    {
        double rateR = gain * errorR;
        double rateD = gain * errorD;
        if (!double.IsFinite(rateR) || !double.IsFinite(rateD))
        {
            rateR = 0.0;
            rateD = 0.0;
        }

        double rateMag = Math.Sqrt((rateR * rateR) + (rateD * rateD));
        saturated = rateMag > maxSlewRate;
        if (saturated && rateMag > 0.0)
        {
            double scale = maxSlewRate / rateMag;
            rateR *= scale;
            rateD *= scale;
        }

        double aR = Math.Clamp(rateR * dt, -0.5, 0.5);
        double aD = Math.Clamp(rateD * dt, -0.5, 0.5);
        Vec3d moved = NormalizeOrZero(new Vec3d(
            startBody.X + (rightB.X * Math.Tan(aR)) + (downB.X * Math.Tan(aD)),
            startBody.Y + (rightB.Y * Math.Tan(aR)) + (downB.Y * Math.Tan(aD)),
            startBody.Z + (rightB.Z * Math.Tan(aR)) + (downB.Z * Math.Tan(aD))));
        if (IsZero(moved))
        {
            moved = startBody;
        }

        newGimbalBody = ClampGimbalBody(moved, gimbalLimit, out atLimit);
    }

    private static Vec3d ClampGimbalBody(Vec3d directionBody, double limitRad, out bool clamped)
    {
        Vec3d dir = NormalizeOrZero(directionBody);
        if (IsZero(dir))
        {
            clamped = true;
            return new Vec3d(1.0, 0.0, 0.0);
        }

        double cosAngle = Math.Clamp(dir.X, -1.0, 1.0);
        double angle = Math.Acos(cosAngle);
        if (angle <= limitRad)
        {
            clamped = false;
            return dir;
        }

        clamped = true;
        // Rotate body +X toward dir by exactly limitRad in the plane spanned by +X and dir.
        double px = dir.X - cosAngle;
        double py = dir.Y;
        double pz = dir.Z;
        double pLen = Math.Sqrt((px * px) + (py * py) + (pz * pz));
        double cosL = Math.Cos(limitRad);
        double sinL = Math.Sin(limitRad);
        if (pLen < 1e-12)
        {
            return new Vec3d(1.0, 0.0, 0.0);
        }

        double ux = px / pLen;
        double uy = py / pLen;
        double uz = pz / pLen;
        return NormalizeOrZero(new Vec3d(cosL + (ux * sinL), uy * sinL, uz * sinL));
    }

    private static Vec3d ClampGimbalWorld(Vec3d directionWorld, Quatd q, Quatd qInv, double limitRad, out bool clamped)
    {
        Vec3d dir = NormalizeOrZero(directionWorld);
        if (IsZero(dir))
        {
            clamped = true;
            return Rotate(q, new Vec3d(1.0, 0.0, 0.0));
        }

        Vec3d body = NormalizeOrZero(Rotate(qInv, dir));
        if (IsZero(body))
        {
            clamped = true;
            return dir;
        }

        Vec3d clampedBody = ClampGimbalBody(body, limitRad, out clamped);
        return NormalizeOrZero(Rotate(q, clampedBody));
    }

    private static void BuildGimbalBasis(Vec3d boresightBody, out Vec3d right, out Vec3d down)
    {
        // right = normalise(body +Y - (body +Y . B) B); down = B x right (FRD right-handed).
        double proj = boresightBody.Y;
        Vec3d r = new Vec3d(-boresightBody.X * proj, 1.0 - (boresightBody.Y * proj), -boresightBody.Z * proj);
        double rLen = Math.Sqrt(NormSq(r));
        if (rLen < 1e-6)
        {
            double projZ = boresightBody.Z;
            r = new Vec3d(-boresightBody.X * projZ, -boresightBody.Y * projZ, 1.0 - (boresightBody.Z * projZ));
            rLen = Math.Sqrt(NormSq(r));
            if (rLen < 1e-9)
            {
                r = new Vec3d(0.0, 1.0, 0.0);
                rLen = 1.0;
            }
        }

        right = new Vec3d(r.X / rLen, r.Y / rLen, r.Z / rLen);
        down = Cross(boresightBody, right);
    }

    private static Vec3d RotateAboutAxis(Vec3d vector, Vec3d omega, double dt)
    {
        double mag = Math.Sqrt(NormSq(omega));
        if (!(mag > 0.0) || !double.IsFinite(mag) || dt == 0.0)
        {
            return vector;
        }

        double angle = mag * dt;
        if (Math.Abs(angle) < 1e-15)
        {
            return vector;
        }

        double ax = omega.X / mag;
        double ay = omega.Y / mag;
        double az = omega.Z / mag;
        double c = Math.Cos(angle);
        double s = Math.Sin(angle);
        double dot = (ax * vector.X) + (ay * vector.Y) + (az * vector.Z);
        double cx = (ay * vector.Z) - (az * vector.Y);
        double cy = (az * vector.X) - (ax * vector.Z);
        double cz = (ax * vector.Y) - (ay * vector.X);
        return new Vec3d(
            (vector.X * c) + (cx * s) + (ax * dot * (1.0 - c)),
            (vector.Y * c) + (cy * s) + (ay * dot * (1.0 - c)),
            (vector.Z * c) + (cz * s) + (az * dot * (1.0 - c)));
    }

    private static Vec3d ClampRate(Vec3d omega, double maxMagnitude)
    {
        if (!IsFinite(omega))
        {
            return default;
        }

        double mag = Math.Sqrt(NormSq(omega));
        if (!(mag > maxMagnitude) || mag <= 0.0)
        {
            return omega;
        }

        double scale = maxMagnitude / mag;
        return new Vec3d(omega.X * scale, omega.Y * scale, omega.Z * scale);
    }

    private static Vec3d SanitizeZero(Vec3d value)
    {
        if (!IsFinite(value))
        {
            return default;
        }

        return new Vec3d(CleanZero(value.X), CleanZero(value.Y), CleanZero(value.Z));
    }

    private static double CleanZero(double value)
    {
        if (!double.IsFinite(value) || value == 0.0)
        {
            return 0.0;
        }

        return value;
    }

    private static double FiniteOrZero(double value) => double.IsFinite(value) ? value : 0.0;

    private static double CleanNonNegative(double value) => double.IsFinite(value) && value > 0.0 ? value : 0.0;

    private static void WriteVector(BinaryWriter writer, Vec3d value)
    {
        writer.Write(value.X);
        writer.Write(value.Y);
        writer.Write(value.Z);
    }

    private static double Dot(Vec3d a, Vec3d b) => (a.X * b.X) + (a.Y * b.Y) + (a.Z * b.Z);

    private static Vec3d Cross(Vec3d a, Vec3d b) => new(
        (a.Y * b.Z) - (a.Z * b.Y),
        (a.Z * b.X) - (a.X * b.Z),
        (a.X * b.Y) - (a.Y * b.X));

    private static Vec3d Sub(Vec3d a, Vec3d b) => new(a.X - b.X, a.Y - b.Y, a.Z - b.Z);

    private static Vec3d Scale(Vec3d a, double scalar) => new(a.X * scalar, a.Y * scalar, a.Z * scalar);

    private static double NormSq(Vec3d value) => (value.X * value.X) + (value.Y * value.Y) + (value.Z * value.Z);

    private static bool IsFinite(double value) => double.IsFinite(value);

    private static bool IsFinite(Vec3d value) => double.IsFinite(value.X) && double.IsFinite(value.Y) && double.IsFinite(value.Z);

    private static bool IsZero(Vec3d value) => NormSq(value) < 1e-24;

    private static bool IsUnit(Vec3d value) => Math.Abs(NormSq(value) - 1.0) <= 1e-8;

    private static Vec3d NormalizeOrZero(Vec3d value)
    {
        if (!IsFinite(value))
        {
            return default;
        }

        double lengthSq = NormSq(value);
        if (!(lengthSq > 1e-24) || !double.IsFinite(lengthSq))
        {
            return default;
        }

        double inv = 1.0 / Math.Sqrt(lengthSq);
        return new Vec3d(value.X * inv, value.Y * inv, value.Z * inv);
    }

    private static double AngleBetween(Vec3d a, Vec3d b)
    {
        double cos = Math.Clamp(Dot(a, b), -1.0, 1.0);
        return Math.Acos(cos);
    }

    private static Vec3d Rotate(Quatd q, Vec3d vector) => FrameRotation.Rotate(q, vector);

    private static Quatd NormalizeQuaternion(Quatd q)
    {
        double normSq = (q.X * q.X) + (q.Y * q.Y) + (q.Z * q.Z) + (q.W * q.W);
        if (!double.IsFinite(normSq) || !(normSq > 1e-12))
        {
            throw new ArgumentOutOfRangeException(nameof(q), "Sensor body-to-world quaternion must be finite and nonzero.");
        }

        if (Math.Abs(normSq - 1.0) <= 1e-12)
        {
            return q;
        }

        double inv = 1.0 / Math.Sqrt(normSq);
        return new Quatd(q.X * inv, q.Y * inv, q.Z * inv, q.W * inv);
    }
}
