using System;
using System.IO;
using SimCore.Contracts;

namespace SimCore;

public enum IrstMode : byte
{
    Search = 0,
    Stt = 1,
}

public readonly record struct IrstCommand
{
    public IrstMode Mode { get; init; }
    public Vec3d CueDirectionWorld { get; init; }
    public bool FireLrf { get; init; }
}

/// <summary>
/// Authored passive IRST (+ optional co-aligned LRF) specification.
/// Strictly blind: consumes only RadiantPrimitive spans and OpticalEnvironment.
/// </summary>
public sealed class IrstSpec
{
    public SpectralBandMask SpectralBandMask { get; init; } =
        SpectralBandMask.MwirCont | SpectralBandMask.MwirPlume | SpectralBandMask.Lwir;

    /// <summary>Body-frame FRD azimuth FOR bounds in radians (default nose +-60 deg).</summary>
    public double AzimuthMinRad { get; init; } = -Math.PI / 3.0;
    public double AzimuthMaxRad { get; init; } = Math.PI / 3.0;

    /// <summary>Body-frame FRD elevation FOR bounds in radians (default -15..+60 deg, positive up).</summary>
    public double ElevationMinRad { get; init; } = -Math.PI / 12.0;
    public double ElevationMaxRad { get; init; } = Math.PI / 3.0;

    /// <summary>Solar-disk exclusion cone half-angle in radians (3-5 deg).</summary>
    public double SolarExclusionHalfAngleRad { get; init; } = 4.0 * Math.PI / 180.0;

    /// <summary>Minimum sun transmittance above which the solar-disk exclusion cone is enforced.</summary>
    public double SolarExclusionMinTransmittance { get; init; } = 0.01;

    /// <summary>Search scan-volume revisit period in seconds (1.5-4.0 s).</summary>
    public double SearchFramePeriodS { get; init; } = 2.0;

    /// <summary>Single-Target Track (STT) revisit rate in Hz (10-30 Hz).</summary>
    public double SttRateHz { get; init; } = 20.0;

    /// <summary>Half-angle angular gate in radians around <see cref="IrstCommand.CueDirectionWorld"/> in STT mode.</summary>
    public double SttCueGateHalfAngleRad { get; init; } = 0.06;

    /// <summary>Minimum signed contrast irradiance (W/m^2) to detect a target. Calibrated default 8.2e-8 W/m^2 gives ~98 km AB / ~60 km MIL rear-aspect look-up, ~29 km head-on subsonic MIL and ~47% look-down reduction.</summary>
    public double SensitivityThresholdWm2 { get; init; } = 8.2e-8;

    /// <summary>Look-down clutter penalty multiplier applied to effective SNR/range against non-sky backgrounds (0.3-0.6).</summary>
    public double LookDownClutterFactor { get; init; } = 0.45;

    /// <summary>Bearing-only angular noise standard deviation in radians (search vs STT).</summary>
    public double SearchAngleNoiseRad { get; init; } = 0.0005;
    public double SttAngleNoiseRad { get; init; } = 0.0002;

    /// <summary>Opt-in modern Gen 4 own-ship passive ranging. Disabled by default for Cold War IRSTs.</summary>
    public bool SupportsOwnShipPassiveRanging { get; init; }

    // Optional co-aligned Laser Rangefinder (LRF) parameters.
    public bool HasLrf { get; init; }
    public SpectralBand LrfBand { get; init; } = SpectralBand.Laser1540;
    public double LrfPeakPowerW { get; init; } = 100000.0;
    public double LrfDivergenceRad { get; init; } = 0.001;
    public double LrfPointingJitterRad { get; init; } = 0.0002;
    public double LrfCooldownS { get; init; } = 0.5;
    public double LrfMaxRangeM { get; init; } = 20000.0;
    public double LrfMinReturnIrradianceWm2 { get; init; } = 1e-9;
    public double LrfSurfaceAlbedo { get; init; } = 0.25;

    public void Validate()
    {
        SpectralBands.Validate(SpectralBandMask);
        if (SpectralBandMask == SpectralBandMask.None ||
            (SpectralBandMask & ~SpectralBandMask.AllRadiometric) != 0)
        {
            throw new ArgumentOutOfRangeException(nameof(SpectralBandMask), "IRST spectral mask must be a nonzero subset of passive radiometric bands.");
        }

        if (!double.IsFinite(AzimuthMinRad) || !double.IsFinite(AzimuthMaxRad) ||
            AzimuthMinRad < -Math.PI || AzimuthMaxRad > Math.PI || !(AzimuthMinRad < AzimuthMaxRad))
        {
            throw new ArgumentOutOfRangeException(nameof(AzimuthMinRad));
        }

        if (!double.IsFinite(ElevationMinRad) || !double.IsFinite(ElevationMaxRad) ||
            ElevationMinRad < -Math.PI * 0.5 || ElevationMaxRad > Math.PI * 0.5 || !(ElevationMinRad < ElevationMaxRad))
        {
            throw new ArgumentOutOfRangeException(nameof(ElevationMinRad));
        }

        if (!double.IsFinite(SolarExclusionHalfAngleRad) ||
            SolarExclusionHalfAngleRad < 3.0 * Math.PI / 180.0 - 1e-12 ||
            SolarExclusionHalfAngleRad > 5.0 * Math.PI / 180.0 + 1e-12)
        {
            throw new ArgumentOutOfRangeException(nameof(SolarExclusionHalfAngleRad), "SolarExclusionHalfAngleRad must be within the 3-5 degree operating band.");
        }

        if (!double.IsFinite(SolarExclusionMinTransmittance) || SolarExclusionMinTransmittance < 0.0 || SolarExclusionMinTransmittance > 1.0)
        {
            throw new ArgumentOutOfRangeException(nameof(SolarExclusionMinTransmittance));
        }

        if (!double.IsFinite(SearchFramePeriodS) || SearchFramePeriodS < 1.5 || SearchFramePeriodS > 4.0)
        {
            throw new ArgumentOutOfRangeException(nameof(SearchFramePeriodS), "SearchFramePeriodS must be within the documented 1.5-4.0 s search revisit band.");
        }

        if (!double.IsFinite(SttRateHz) || SttRateHz < 10.0 || SttRateHz > 30.0)
        {
            throw new ArgumentOutOfRangeException(nameof(SttRateHz), "SttRateHz must be within the documented 10-30 Hz STT revisit band.");
        }

        if (!double.IsFinite(SttCueGateHalfAngleRad) || SttCueGateHalfAngleRad <= 0.0 || SttCueGateHalfAngleRad > Math.PI)
        {
            throw new ArgumentOutOfRangeException(nameof(SttCueGateHalfAngleRad));
        }

        if (!double.IsFinite(SensitivityThresholdWm2) || SensitivityThresholdWm2 <= 0.0)
        {
            throw new ArgumentOutOfRangeException(nameof(SensitivityThresholdWm2));
        }

        if (!double.IsFinite(LookDownClutterFactor) || LookDownClutterFactor < 0.3 || LookDownClutterFactor > 0.6)
        {
            throw new ArgumentOutOfRangeException(nameof(LookDownClutterFactor), "LookDownClutterFactor must be within the documented 0.3-0.6 clutter band.");
        }

        if (!double.IsFinite(SearchAngleNoiseRad) || SearchAngleNoiseRad < 0.0 || SearchAngleNoiseRad > 0.001)
        {
            throw new ArgumentOutOfRangeException(nameof(SearchAngleNoiseRad), "SearchAngleNoiseRad must be within [0, 1.0] mrad (0 disables noise).");
        }

        if (!double.IsFinite(SttAngleNoiseRad) || SttAngleNoiseRad < 0.0 || SttAngleNoiseRad > 0.00025)
        {
            throw new ArgumentOutOfRangeException(nameof(SttAngleNoiseRad), "SttAngleNoiseRad must be within [0, 0.25] mrad (0 disables noise).");
        }

        if (HasLrf)
        {
            SpectralBands.Validate(LrfBand);
            if (LrfBand is not (SpectralBand.Laser1064 or SpectralBand.Laser1540 or SpectralBand.Laser10600))
            {
                throw new ArgumentOutOfRangeException(nameof(LrfBand), "LRF band must be a laser line (Laser1064, Laser1540, or Laser10600).");
            }

            if (!double.IsFinite(LrfPeakPowerW) || LrfPeakPowerW <= 0.0 ||
                !double.IsFinite(LrfDivergenceRad) || LrfDivergenceRad <= 0.0 ||
                !double.IsFinite(LrfPointingJitterRad) || LrfPointingJitterRad < 0.0 ||
                !double.IsFinite(LrfMaxRangeM) || LrfMaxRangeM <= 0.0 ||
                !double.IsFinite(LrfCooldownS) || LrfCooldownS < 0.0 ||
                !double.IsFinite(LrfMinReturnIrradianceWm2) || LrfMinReturnIrradianceWm2 <= 0.0 ||
                !double.IsFinite(LrfSurfaceAlbedo) || LrfSurfaceAlbedo <= 0.0 || LrfSurfaceAlbedo > 1.0)
            {
                throw new ArgumentOutOfRangeException(nameof(LrfPeakPowerW));
            }
        }
    }
}

public struct IrstState
{
    public IrstMode Mode { get; set; }
    public double FrameAccumulatorS { get; set; }
    public double LrfCooldownRemainingS { get; set; }
    public uint FrameCounter { get; set; }
    public ulong NoiseSeed { get; set; }
    public DetectionMeasurement LastDetection { get; set; }
    public bool LrfFalseShortReturn { get; set; }
}

public readonly record struct IrstDiagnostics
{
    public bool FrameExecuted { get; init; }
    public int EvaluatedPrimitives { get; init; }
    public int RejectedFor { get; init; }
    public int RejectedCueGate { get; init; }
    public int RejectedSun { get; init; }
    public int RejectedSensitivity { get; init; }
    public bool Detected { get; init; }
    public double SignedContrastWm2 { get; init; }
    public bool LrfFired { get; init; }
    public bool LrfMissedTarget { get; init; }
    public bool LrfFalseShortReturn { get; init; }
}

/// <summary>
/// Blind passive IRST + optional co-aligned LRF kernel.
/// Never emits onto the RF bus; emits physical LaserEmission only when FireLrf is commanded.
/// Uses Body FRD (+X forward, +Y right, +Z down; positive elevation UP is -Z).
/// Zero entity, faction, flare, or ThermalSourceKind fields cross this boundary.
/// </summary>
public static class IrstKernel
{
    private const double DenseCloudOpticalDepth = 6.9;

    public static IrstState InitializeState(ulong noiseSeed = 0x51A7D0E14B29C3UL) => new()
    {
        NoiseSeed = noiseSeed == 0 ? 0x51A7D0E14B29C3UL : noiseSeed,
    };

    public static void Evaluate(
        IrstSpec spec,
        in IrstState prior,
        in IrstCommand command,
        ReadOnlySpan<RadiantPrimitive> primitives,
        in OpticalEnvironment environment,
        Vec3d sensorPosM,
        Quatd sensorBodyToWorld,
        double simTimeS,
        double dt,
        out IrstState nextState,
        out DetectionMeasurement detection,
        out LaserEmission lrfEmission,
        out IrstDiagnostics diagnostics)
    {
        ArgumentNullException.ThrowIfNull(spec);
        spec.Validate();

        ArgumentNullException.ThrowIfNull(environment);

        if (!IsFiniteUnitQuat(sensorBodyToWorld))
        {
            throw new ArgumentOutOfRangeException(nameof(sensorBodyToWorld), "IRST sensor attitude must be a finite unit quaternion.");
        }

        if (!double.IsFinite(prior.FrameAccumulatorS) || prior.FrameAccumulatorS < 0.0)
        {
            throw new ArgumentOutOfRangeException(nameof(prior), "IRST FrameAccumulatorS must be finite and nonnegative.");
        }

        if (!double.IsFinite(prior.LrfCooldownRemainingS) || prior.LrfCooldownRemainingS < 0.0)
        {
            throw new ArgumentOutOfRangeException(nameof(prior), "IRST LrfCooldownRemainingS must be finite and nonnegative.");
        }

        if (!IsFiniteVec3(sensorPosM) || !double.IsFinite(simTimeS) || !double.IsFinite(dt) || dt < 0.0)
        {
            throw new ArgumentOutOfRangeException(nameof(dt), "IRST sensor position, simTimeS, and dt must be finite (dt >= 0).");
        }

        nextState = prior;
        if (nextState.NoiseSeed == 0)
        {
            nextState.NoiseSeed = 0x51A7D0E14B29C3UL;
        }

        nextState.Mode = command.Mode;
        nextState.LrfCooldownRemainingS = Math.Max(0.0, prior.LrfCooldownRemainingS - dt);
        lrfEmission = default;
        detection = default;

        double requiredPeriod = command.Mode == IrstMode.Stt
            ? 1.0 / spec.SttRateHz
            : spec.SearchFramePeriodS;

        double acc = prior.FrameAccumulatorS + dt;
        if (acc < requiredPeriod - 1e-12)
        {
            nextState.FrameAccumulatorS = acc;
            // On silent ticks, carry forward bearing-only angles if previously detected,
            // but NEVER re-emit a stale LRF RangeM measurement.
            DetectionMeasurement last = prior.LastDetection;
            if ((last.Mask & MeasurementMask.Range) != 0)
            {
                last = last with
                {
                    Mask = last.Mask & ~MeasurementMask.Range,
                    RangeM = 0.0,
                    RangeVarM2 = 0.0,
                };
            }

            detection = last;
            diagnostics = new IrstDiagnostics
            {
                FrameExecuted = false,
                Detected = detection.Mask != MeasurementMask.None,
            };
            return;
        }

        // Subtract requiredPeriod to avoid cadence drift; cap leftover below one period.
        double remainder = acc - requiredPeriod;
        nextState.FrameAccumulatorS = remainder >= requiredPeriod ? remainder % requiredPeriod : Math.Max(0.0, remainder);
        nextState.FrameCounter = prior.FrameCounter + 1;

        bool hasCue = TryNormalize(command.CueDirectionWorld, out Vec3d cueUnitWorld);
        bool enforceCueGate = command.Mode == IrstMode.Stt && hasCue;
        double cosCueGate = Math.Cos(spec.SttCueGateHalfAngleRad);

        // Normalize sun vector and evaluate sun transmittance along the ray toward the sun
        // using the strongest radiometric band actually authored on this IRST.
        bool sunActive = false;
        Vec3d sunUnitWorld = default;
        if (TryNormalize(environment.SunDirectionWorld, out sunUnitWorld) && sunUnitWorld.Z > 0.0)
        {
            SpectralBand sunBand = SelectSolarBand(spec.SpectralBandMask);
            double sunTau = OpticalPathIntegrator.ComputeSunTransmittance(sunBand, sensorPosM, in environment);
            sunActive = double.IsFinite(sunTau) && sunTau > spec.SolarExclusionMinTransmittance;
        }

        int evalCount = 0;
        int rejFor = 0;
        int rejCue = 0;
        int rejSun = 0;
        int rejSens = 0;

        bool found = false;
        double bestEffMag = 0.0;
        double bestSignedContrast = 0.0;
        double bestAz = 0.0;
        double bestEl = 0.0;
        double bestRangeM = 0.0;
        Vec3d bestLosWorld = default;
        RadiantPrimitive bestPrim = default;

        Quatd worldToBody = FrameRotation.Inverse(sensorBodyToWorld);

        for (int i = 0; i < primitives.Length; i++)
        {
            RadiantPrimitive prim = primitives[i];
            if (!(prim.TotalRadiometricIntensityWsr > 0.0) || !IsFiniteVec3(prim.PositionM))
            {
                continue;
            }

            evalCount++;
            Vec3d toTarget = Sub(prim.PositionM, sensorPosM);
            double rangeM = Norm(toTarget);
            if (!(rangeM > 1.0) || !double.IsFinite(rangeM))
            {
                continue;
            }

            Vec3d losWorld = Scale(toTarget, 1.0 / rangeM);
            Vec3d losBody = FrameRotation.Rotate(worldToBody, losWorld);
            double horiz = Math.Sqrt((losBody.X * losBody.X) + (losBody.Y * losBody.Y));
            double az = Math.Atan2(losBody.Y, losBody.X);
            // Body FRD: +X forward, +Y right, +Z down => positive elevation UP is -Z.
            double el = Math.Atan2(-losBody.Z, horiz);

            if (az < spec.AzimuthMinRad || az > spec.AzimuthMaxRad ||
                el < spec.ElevationMinRad || el > spec.ElevationMaxRad)
            {
                rejFor++;
                continue;
            }

            if (enforceCueGate && Dot(losWorld, cueUnitWorld) < cosCueGate)
            {
                rejCue++;
                continue;
            }

            if (sunActive)
            {
                double sunAngle = Math.Acos(Math.Clamp(Dot(losWorld, sunUnitWorld), -1.0, 1.0));
                if (sunAngle <= spec.SolarExclusionHalfAngleRad)
                {
                    rejSun++;
                    continue;
                }
            }

            OpticalPathResult path = OpticalPathIntegrator.Evaluate(in environment, new OpticalPathRequest
            {
                FromM = sensorPosM,
                ToM = prim.PositionM,
                Bands = spec.SpectralBandMask,
                Target = prim,
            });

            if (path.Occluded)
            {
                continue;
            }

            double signedContrast = 0.0;
            for (int b = 0; b < 6; b++)
            {
                var band = (SpectralBand)b;
                if (!SpectralBands.Includes(spec.SpectralBandMask, band))
                {
                    continue;
                }

                signedContrast += path.GetSignedContrastIrradianceWm2(band);
            }

            if (!double.IsFinite(signedContrast))
            {
                continue;
            }

            double effMag = Math.Abs(signedContrast);
            bool isLookDown = path.Background is BackgroundKind.Terrain
                or BackgroundKind.Water
                or BackgroundKind.CloudDeck
                or BackgroundKind.EarthLimb;
            if (isLookDown)
            {
                // Apply LookDownClutterFactor once (range scales ~sqrt(effMag), so raising
                // threshold via 1/LookDownClutterFactor reduces range cleanly when factor < 1).
                effMag *= spec.LookDownClutterFactor;
            }

            if (!double.IsFinite(effMag) || effMag < spec.SensitivityThresholdWm2)
            {
                rejSens++;
                continue;
            }

            if (effMag > bestEffMag)
            {
                found = true;
                bestEffMag = effMag;
                bestSignedContrast = signedContrast;
                bestAz = az;
                bestEl = el;
                bestRangeM = rangeM;
                bestLosWorld = losWorld;
                bestPrim = prim;
            }
        }

        bool lrfFired = false;
        bool lrfMissed = false;
        bool lrfFalseShort = false;
        MeasurementMask mask = MeasurementMask.None;
        double outRangeM = 0.0;
        double sigma = command.Mode == IrstMode.Stt ? spec.SttAngleNoiseRad : spec.SearchAngleNoiseRad;

        if (found)
        {
            mask = MeasurementMask.Azimuth | MeasurementMask.Elevation;

            // Deterministic zero-alloc angular measurement noise.
            double azNoise = sigma * NextGaussian(nextState.NoiseSeed, nextState.FrameCounter, 0);
            double elNoise = sigma * NextGaussian(nextState.NoiseSeed, nextState.FrameCounter, 1);
            double measuredAz = Math.Clamp(bestAz + azNoise, -Math.PI, Math.PI);
            double measuredEl = Math.Clamp(bestEl + elNoise, -Math.PI * 0.5, Math.PI * 0.5);

            // LRF fires strictly in dedicated Single-Target Track (STT) mode with finite cooldown.
            bool lrfAllowed = spec.HasLrf && command.FireLrf &&
                command.Mode == IrstMode.Stt &&
                nextState.LrfCooldownRemainingS <= 0.0;

            if (lrfAllowed)
            {
                lrfFired = true;
                nextState.LrfCooldownRemainingS = spec.LrfCooldownS;

                double jitX = spec.LrfPointingJitterRad * NextGaussian(nextState.NoiseSeed, nextState.FrameCounter, 2);
                double jitY = spec.LrfPointingJitterRad * NextGaussian(nextState.NoiseSeed, nextState.FrameCounter, 3);
                Vec3d lrfDir = ApplyTangentJitter(bestLosWorld, jitX, jitY);
                double jitterAngle = Math.Sqrt((jitX * jitX) + (jitY * jitY));

                lrfEmission = new LaserEmission
                {
                    Emitting = true,
                    OriginM = sensorPosM,
                    DirectionWorld = lrfDir,
                    Band = spec.LrfBand,
                    PeakPowerW = spec.LrfPeakPowerW,
                    DivergenceRad = spec.LrfDivergenceRad,
                    PrfHz = 0.0, // single-shot Rangefinder
                    PulseWidthS = 20e-9,
                };

                // Check real cloud / terrain hit distances along the actual jittered LRF ray.
                double maxRayM = Math.Min(bestRangeM, spec.LrfMaxRangeM);
                double terrainHitM = double.PositiveInfinity;
                if (environment.Terrain is not null)
                {
                    Vec3d rayEnd = Add(sensorPosM, Scale(lrfDir, maxRayM));
                    TerrainRayHit hit = environment.Terrain.RaycastLos(sensorPosM, rayEnd, HorizonModel.OpticalGeometric);
                    if (hit.Occluded && double.IsFinite(hit.HitDistanceM) && hit.HitDistanceM > 0.0)
                    {
                        terrainHitM = hit.HitDistanceM;
                    }
                }

                double cloudHitM = double.PositiveInfinity;
                if (environment.Clouds is not null &&
                    environment.Clouds.TryFindFirstCloudEntry(sensorPosM, lrfDir, maxRayM, out double cDist) &&
                    double.IsFinite(cDist) && cDist > 0.0)
                {
                    // Check optical depth at/through cloud to distinguish dense clouds.
                    Vec3d probeEnd = Add(sensorPosM, Scale(lrfDir, Math.Min(maxRayM, cDist + 500.0)));
                    double tauOpt = environment.Clouds.ComputeOpticalDepth(sensorPosM, probeEnd, spec.LrfBand);
                    if (tauOpt >= DenseCloudOpticalDepth)
                    {
                        cloudHitM = cDist;
                    }
                }

                double firstOccM = Math.Min(terrainHitM, cloudHitM);
                if (double.IsFinite(firstOccM) && firstOccM < bestRangeM && firstOccM <= spec.LrfMaxRangeM)
                {
                    // A terrain hit lies exactly on the surface (clearance 0); evaluating the
                    // optical path to that exact point self-occludes on PlanarTerrainService
                    // (TangencyToleranceM = 1e-9 -> TransmittanceLin = 0). Probe inside the
                    // clear segment just before the hit instead.
                    double probeM = terrainHitM <= cloudHitM ? Math.Max(1e-3, firstOccM - 1e-2) : firstOccM;
                    OpticalPathResult occPath = OpticalPathIntegrator.Evaluate(in environment, new OpticalPathRequest
                    {
                        FromM = sensorPosM,
                        ToM = Add(sensorPosM, Scale(lrfDir, probeM)),
                        Bands = SpectralBands.ToMask(spec.LrfBand),
                    });
                    double tau = occPath.GetTransmittanceLin(spec.LrfBand);
                    double returned = (spec.LrfPeakPowerW * spec.LrfSurfaceAlbedo * tau * tau) /
                        Math.Max(1.0, Math.PI * firstOccM * firstOccM);
                    if (double.IsFinite(returned) && returned >= spec.LrfMinReturnIrradianceWm2)
                    {
                        mask |= MeasurementMask.Range;
                        outRangeM = firstOccM;
                        lrfFalseShort = true;
                    }
                }
                else
                {
                    // Check actual beam-on-target intersection against noisy pointing jitter.
                    double beamHalfRadiusAtTarget = bestRangeM * spec.LrfDivergenceRad * 0.5;
                    double targetRadiusM = bestPrim.RadiusM > 0.0
                        ? bestPrim.RadiusM
                        : Math.Sqrt(Math.Max(0.05, bestPrim.ProjectedAreaM2) / Math.PI);
                    double missAtTargetM = bestRangeM * Math.Sin(Math.Min(Math.PI * 0.5, jitterAngle));

                    if (missAtTargetM > targetRadiusM + beamHalfRadiusAtTarget)
                    {
                        lrfMissed = true;
                    }
                    else if (bestRangeM <= spec.LrfMaxRangeM)
                    {
                        OpticalPathResult lrfPath = OpticalPathIntegrator.Evaluate(in environment, new OpticalPathRequest
                        {
                            FromM = sensorPosM,
                            ToM = bestPrim.PositionM,
                            Bands = SpectralBands.ToMask(spec.LrfBand),
                            Target = bestPrim,
                        });

                        if (!lrfPath.Occluded && lrfPath.CloudOpticalDepth < DenseCloudOpticalDepth)
                        {
                            double tau = lrfPath.GetTransmittanceLin(spec.LrfBand);
                            double twoWay = tau * tau;
                            double spotArea = Math.Max(0.1, Math.PI * beamHalfRadiusAtTarget * beamHalfRadiusAtTarget);
                            double targetArea = Math.Max(0.05, bestPrim.ProjectedAreaM2);
                            double returned = (spec.LrfPeakPowerW * twoWay * Math.Min(1.0, targetArea / spotArea)) /
                                (4.0 * Math.PI * bestRangeM * bestRangeM);
                            if (double.IsFinite(returned) && returned >= spec.LrfMinReturnIrradianceWm2)
                            {
                                mask |= MeasurementMask.Range;
                                outRangeM = bestRangeM;
                            }
                        }
                    }
                }
            }

            detection = new DetectionMeasurement
            {
                Mask = mask,
                RangeM = outRangeM, // finite 0.0 when bearing-only
                AzRad = measuredAz,
                ElRad = measuredEl,
                DopplerHz = 0.0,
                RangeVarM2 = (mask & MeasurementMask.Range) != 0 ? 25.0 : 0.0,
                AzVarRad2 = sigma * sigma,
                ElVarRad2 = sigma * sigma,
                DopplerVarHz2 = 0.0,
                SnrLin = bestEffMag / spec.SensitivityThresholdWm2,
            };
        }
        else if (spec.HasLrf && command.FireLrf && command.Mode == IrstMode.Stt && enforceCueGate &&
                 nextState.LrfCooldownRemainingS <= 0.0 &&
                 IsInBodyFor(spec, worldToBody, cueUnitWorld))
        {
            // Cued blind LRF shot (e.g., lasing a cloud bank or terrain ridge before IRST sees a target behind it).
            lrfFired = true;
            nextState.LrfCooldownRemainingS = spec.LrfCooldownS;
            lrfEmission = new LaserEmission
            {
                Emitting = true,
                OriginM = sensorPosM,
                DirectionWorld = cueUnitWorld,
                Band = spec.LrfBand,
                PeakPowerW = spec.LrfPeakPowerW,
                DivergenceRad = spec.LrfDivergenceRad,
                PrfHz = 0.0,
                PulseWidthS = 20e-9,
            };

            double maxRayM = spec.LrfMaxRangeM;
            double terrainHitM = double.PositiveInfinity;
            if (environment.Terrain is not null)
            {
                TerrainRayHit hit = environment.Terrain.RaycastLos(sensorPosM, Add(sensorPosM, Scale(cueUnitWorld, maxRayM)), HorizonModel.OpticalGeometric);
                if (hit.Occluded && double.IsFinite(hit.HitDistanceM) && hit.HitDistanceM > 0.0)
                {
                    terrainHitM = hit.HitDistanceM;
                }
            }

            double cloudHitM = double.PositiveInfinity;
            if (environment.Clouds is not null &&
                environment.Clouds.TryFindFirstCloudEntry(sensorPosM, cueUnitWorld, maxRayM, out double cDist) &&
                double.IsFinite(cDist) && cDist > 0.0)
            {
                Vec3d probeEnd = Add(sensorPosM, Scale(cueUnitWorld, Math.Min(maxRayM, cDist + 500.0)));
                if (environment.Clouds.ComputeOpticalDepth(sensorPosM, probeEnd, spec.LrfBand) >= DenseCloudOpticalDepth)
                {
                    cloudHitM = cDist;
                }
            }

            double firstOccM = Math.Min(terrainHitM, cloudHitM);
            if (double.IsFinite(firstOccM) && firstOccM <= spec.LrfMaxRangeM)
            {
                // Probe inside the clear segment before a terrain hit so the optical path
                // does not self-occlude on PlanarTerrainService's tangency tolerance.
                double probeM = terrainHitM <= cloudHitM ? Math.Max(1e-3, firstOccM - 1e-2) : firstOccM;
                OpticalPathResult occPath = OpticalPathIntegrator.Evaluate(in environment, new OpticalPathRequest
                {
                    FromM = sensorPosM,
                    ToM = Add(sensorPosM, Scale(cueUnitWorld, probeM)),
                    Bands = SpectralBands.ToMask(spec.LrfBand),
                });
                double tau = occPath.GetTransmittanceLin(spec.LrfBand);
                double returned = (spec.LrfPeakPowerW * spec.LrfSurfaceAlbedo * tau * tau) /
                    Math.Max(1.0, Math.PI * firstOccM * firstOccM);
                if (double.IsFinite(returned) && returned >= spec.LrfMinReturnIrradianceWm2)
                {
                    Vec3d cueBody = FrameRotation.Rotate(worldToBody, cueUnitWorld);
                    double horiz = Math.Sqrt((cueBody.X * cueBody.X) + (cueBody.Y * cueBody.Y));
                    lrfFalseShort = true;
                    detection = new DetectionMeasurement
                    {
                        Mask = MeasurementMask.Range | MeasurementMask.Azimuth | MeasurementMask.Elevation,
                        RangeM = firstOccM,
                        AzRad = Math.Atan2(cueBody.Y, cueBody.X),
                        ElRad = Math.Atan2(-cueBody.Z, horiz),
                        RangeVarM2 = 25.0,
                        AzVarRad2 = sigma * sigma,
                        ElVarRad2 = sigma * sigma,
                    };
                }
            }
        }

        _ = simTimeS;
        nextState.LastDetection = detection;
        nextState.LrfFalseShortReturn = lrfFalseShort;
        diagnostics = new IrstDiagnostics
        {
            FrameExecuted = true,
            EvaluatedPrimitives = evalCount,
            RejectedFor = rejFor,
            RejectedCueGate = rejCue,
            RejectedSun = rejSun,
            RejectedSensitivity = rejSens,
            Detected = found,
            SignedContrastWm2 = bestSignedContrast,
            LrfFired = lrfFired,
            LrfMissedTarget = lrfMissed,
            LrfFalseShortReturn = lrfFalseShort,
        };
    }

    public static void WriteStateHash(in IrstState state, BinaryWriter writer)
    {
        writer.Write((byte)state.Mode);
        writer.Write(state.FrameAccumulatorS);
        writer.Write(state.LrfCooldownRemainingS);
        writer.Write(state.FrameCounter);
        writer.Write(state.NoiseSeed);
        writer.Write(state.LrfFalseShortReturn);
        writer.Write((byte)state.LastDetection.Mask);
        writer.Write(state.LastDetection.RangeM);
        writer.Write(state.LastDetection.AzRad);
        writer.Write(state.LastDetection.ElRad);
        writer.Write(state.LastDetection.SnrLin);
    }

    private static bool IsInBodyFor(IrstSpec spec, Quatd worldToBody, Vec3d losWorld)
    {
        Vec3d body = FrameRotation.Rotate(worldToBody, losWorld);
        double horiz = Math.Sqrt((body.X * body.X) + (body.Y * body.Y));
        double az = Math.Atan2(body.Y, body.X);
        double el = Math.Atan2(-body.Z, horiz);
        return az >= spec.AzimuthMinRad && az <= spec.AzimuthMaxRad &&
            el >= spec.ElevationMinRad && el <= spec.ElevationMaxRad;
    }

    private static SpectralBand SelectSolarBand(SpectralBandMask mask)
    {
        ReadOnlySpan<SpectralBand> preference = stackalloc SpectralBand[]
        {
            SpectralBand.MwirCont,
            SpectralBand.MwirPlume,
            SpectralBand.Lwir,
            SpectralBand.Swir,
            SpectralBand.NearUv,
            SpectralBand.Uvc,
        };
        for (int i = 0; i < preference.Length; i++)
        {
            if (SpectralBands.Includes(mask, preference[i]))
            {
                return preference[i];
            }
        }

        return SpectralBand.MwirCont;
    }

    private static double NextGaussian(ulong seed, uint frame, uint channel)
    {
        double u1 = Math.Max(1e-12, NextUniform(seed ^ ((ulong)frame * 0x9E3779B97F4A7C15UL) ^ ((ulong)channel * 2UL + 1UL)));
        double u2 = NextUniform(seed ^ ((ulong)frame * 0xBF58476D1CE4E5B9UL) ^ ((ulong)channel * 2UL + 2UL));
        return Math.Sqrt(-2.0 * Math.Log(u1)) * Math.Cos(2.0 * Math.PI * u2);
    }

    private static double NextUniform(ulong x)
    {
        x = (x ^ (x >> 30)) * 0xBF58476D1CE4E5B9UL;
        x = (x ^ (x >> 27)) * 0x94D049BB133111EBUL;
        x ^= x >> 31;
        return (x >> 11) * (1.0 / (1UL << 53));
    }

    private static Vec3d ApplyTangentJitter(Vec3d unitDir, double jitX, double jitY)
    {
        if (jitX == 0.0 && jitY == 0.0)
        {
            return unitDir;
        }

        Vec3d refUp = Math.Abs(unitDir.Z) < 0.9 ? new Vec3d(0.0, 0.0, 1.0) : new Vec3d(1.0, 0.0, 0.0);
        Vec3d right = NormalizeOrDefault(Cross(unitDir, refUp), new Vec3d(0.0, 1.0, 0.0));
        Vec3d up = NormalizeOrDefault(Cross(right, unitDir), new Vec3d(0.0, 0.0, 1.0));
        return NormalizeOrDefault(new Vec3d(
            unitDir.X + (right.X * jitX) + (up.X * jitY),
            unitDir.Y + (right.Y * jitX) + (up.Y * jitY),
            unitDir.Z + (right.Z * jitX) + (up.Z * jitY)), unitDir);
    }

    private static bool TryNormalize(Vec3d v, out Vec3d unit)
    {
        if (!IsFiniteVec3(v))
        {
            unit = default;
            return false;
        }

        double n = Norm(v);
        if (!(n > 1e-9) || !double.IsFinite(n))
        {
            unit = default;
            return false;
        }

        unit = Scale(v, 1.0 / n);
        return true;
    }

    private static Vec3d NormalizeOrDefault(Vec3d v, Vec3d fallback) =>
        TryNormalize(v, out Vec3d u) ? u : fallback;

    private static bool IsFiniteVec3(Vec3d v) =>
        double.IsFinite(v.X) && double.IsFinite(v.Y) && double.IsFinite(v.Z);

    private static bool IsFiniteUnitQuat(Quatd q)
    {
        if (!double.IsFinite(q.X) || !double.IsFinite(q.Y) || !double.IsFinite(q.Z) || !double.IsFinite(q.W))
        {
            return false;
        }

        double normSq = (q.X * q.X) + (q.Y * q.Y) + (q.Z * q.Z) + (q.W * q.W);
        return Math.Abs(normSq - 1.0) <= 1e-6;
    }

    private static Vec3d Cross(Vec3d a, Vec3d b) => new(
        (a.Y * b.Z) - (a.Z * b.Y),
        (a.Z * b.X) - (a.X * b.Z),
        (a.X * b.Y) - (a.Y * b.X));

    private static double Dot(Vec3d a, Vec3d b) => (a.X * b.X) + (a.Y * b.Y) + (a.Z * b.Z);
    private static Vec3d Add(Vec3d a, Vec3d b) => new(a.X + b.X, a.Y + b.Y, a.Z + b.Z);
    private static Vec3d Sub(Vec3d a, Vec3d b) => new(a.X - b.X, a.Y - b.Y, a.Z - b.Z);
    private static Vec3d Scale(Vec3d v, double s) => new(v.X * s, v.Y * s, v.Z * s);
    private static double Norm(Vec3d v) => Math.Sqrt((v.X * v.X) + (v.Y * v.Y) + (v.Z * v.Z));
}
