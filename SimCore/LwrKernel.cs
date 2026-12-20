using System;
using System.IO;
using System.Runtime.CompilerServices;
using SimCore.Contracts;

namespace SimCore;

/// <summary>
/// Physical laser emission placed on the shared, zero-allocation optical laser bus.
/// Strictly blind: carries geometry, wavelength band, power, divergence, PRF, and pulse width only.
/// Zero entity handles, target handles, or faction fields.
/// </summary>
public readonly record struct LaserEmission
{
    public bool Emitting { get; init; }
    public Vec3d OriginM { get; init; }
    public Vec3d DirectionWorld { get; init; }
    public SpectralBand Band { get; init; }
    public double PeakPowerW { get; init; }
    public double DivergenceRad { get; init; }
    public double PrfHz { get; init; }
    public double PulseWidthS { get; init; }
}

/// <summary>
/// Classified laser threat emitter type inferred strictly from PRF and pulse characteristics.
/// </summary>
public enum LwrSignalClass : byte
{
    None = 0,
    Rangefinder = 1,
    Designator = 2,
    BeamRiderOrDircm = 3,
}

/// <summary>
/// Authored Laser Warning Receiver (LWR) specification.
/// Standard aircraft LWR passband defaults to Laser1064 | Laser1540 (excluding MwirCont).
/// </summary>
public sealed class LwrSpec
{
    public const int MaxWarnings = 4;

    public SpectralBandMask SpectralBandMask { get; init; } =
        SpectralBandMask.Laser1064 | SpectralBandMask.Laser1540;

    /// <summary>Number of angular quadrants around the body frame (4 or 6).</summary>
    public int QuadrantCount { get; init; } = 4;

    /// <summary>Half-angle elevation FOR bound in radians (positive up; e.g., pi/3 = +-60 deg).</summary>
    public double ElevationHalfAngleRad { get; init; } = Math.PI / 3.0;

    /// <summary>Minimum in-band irradiance (W/m^2) required to trigger a warning.</summary>
    public double SensitivityThresholdWm2 { get; init; } = 1e-6;

    /// <summary>Mainlobe multiplier k_main applied to beam divergence.</summary>
    public double MainlobeAngleMultiplier { get; init; } = 1.5;

    /// <summary>Effective near-miss aerosol scatter coupling coefficient.</summary>
    public double AerosolScatterGain { get; init; } = 0.05;

    public void Validate()
    {
        SpectralBands.Validate(SpectralBandMask);
        if (SpectralBandMask == SpectralBandMask.None)
        {
            throw new ArgumentOutOfRangeException(nameof(SpectralBandMask), "LWR SpectralBandMask must be nonzero.");
        }

        if ((SpectralBandMask & ~SpectralBandMask.AllLasers) != 0)
        {
            throw new ArgumentOutOfRangeException(nameof(SpectralBandMask), "LWR SpectralBandMask may contain only laser lines (Laser1064, Laser1540, Laser10600).");
        }

        if (QuadrantCount != 4 && QuadrantCount != 6)
        {
            throw new ArgumentOutOfRangeException(nameof(QuadrantCount), QuadrantCount, "LWR QuadrantCount must be 4 or 6.");
        }

        if (!double.IsFinite(ElevationHalfAngleRad) || ElevationHalfAngleRad <= 0.0 || ElevationHalfAngleRad > Math.PI * 0.5)
        {
            throw new ArgumentOutOfRangeException(nameof(ElevationHalfAngleRad), ElevationHalfAngleRad, "ElevationHalfAngleRad must be in (0, pi/2].");
        }

        if (!double.IsFinite(SensitivityThresholdWm2) || SensitivityThresholdWm2 <= 0.0)
        {
            throw new ArgumentOutOfRangeException(nameof(SensitivityThresholdWm2), SensitivityThresholdWm2, "SensitivityThresholdWm2 must be finite and positive.");
        }

        if (!double.IsFinite(MainlobeAngleMultiplier) || MainlobeAngleMultiplier <= 0.0)
        {
            throw new ArgumentOutOfRangeException(nameof(MainlobeAngleMultiplier), MainlobeAngleMultiplier, "MainlobeAngleMultiplier must be finite and positive.");
        }

        if (!double.IsFinite(AerosolScatterGain) || AerosolScatterGain < 0.0)
        {
            throw new ArgumentOutOfRangeException(nameof(AerosolScatterGain), AerosolScatterGain, "AerosolScatterGain must be finite and nonnegative.");
        }
    }
}

public readonly record struct LwrWarning
{
    public bool Valid { get; init; }
    public SpectralBand Band { get; init; }
    public double PrfHz { get; init; }
    public LwrSignalClass SignalClass { get; init; }
    public int QuadrantIndex { get; init; }
    public Vec3d AoAWorld { get; init; }
    public double IrradianceWm2 { get; init; }
    public bool IsNearMissScatter { get; init; }
}

[InlineArray(LwrSpec.MaxWarnings)]
public struct LwrWarningBuffer
{
    private LwrWarning _element0;
}

public struct LwrState
{
    public int ActiveCount { get; set; }
    public LwrWarningBuffer Warnings { get; set; }
    public double LastEvaluateTimeS { get; set; }
}

public readonly record struct LwrDiagnostics
{
    public int EvaluatedBeams { get; init; }
    public int RejectedPassband { get; init; }
    public int RejectedFor { get; init; }
    public int RejectedOccluded { get; init; }
    public int AcceptedDirect { get; init; }
    public int AcceptedScatter { get; init; }
}

/// <summary>
/// Blind, causal Laser Warning Receiver kernel.
/// Consumes only physical <see cref="LaserEmission"/> spans and <see cref="OpticalEnvironment"/>.
/// Uses Body FRD (+X forward, +Y right, +Z down; positive elevation UP is -Z).
/// Zero entity, target-handle, or faction fields cross this boundary.
/// </summary>
public static class LwrKernel
{
    private const double DenseCloudOpticalDepth = 6.9;

    public static LwrState InitializeState() => default;

    public static LwrSignalClass ClassifyPrf(double prfHz)
    {
        if (!double.IsFinite(prfHz) || prfHz < 0.0)
        {
            return LwrSignalClass.None;
        }

        // Single-shot (0 Hz) or 1-2 Hz burst (up to 5 Hz) => Rangefinder.
        if (prfHz <= 5.0)
        {
            return LwrSignalClass.Rangefinder;
        }

        // 10-20 Hz (5..50 Hz) => Designator.
        if (prfHz <= 50.0)
        {
            return LwrSignalClass.Designator;
        }

        // High-PRF / CW => BeamRiderOrDircm.
        return LwrSignalClass.BeamRiderOrDircm;
    }

    /// <summary>
    /// Computes local aerosol extinction beta_aer (1/m) matching <see cref="OpticalPathIntegrator"/>'s
    /// reference visibility and exponential altitude scale height (1,500 m).
    /// </summary>
    public static double ComputeLocalAerosolExtinctionPerM(SpectralBand band, double altitudeM, in OpticalEnvironment environment)
    {
        double basePerKm = band switch
        {
            SpectralBand.Uvc => 0.35,
            SpectralBand.NearUv => 0.25,
            SpectralBand.Swir => 0.09,
            SpectralBand.MwirCont => 0.04,
            SpectralBand.MwirPlume => 0.04,
            SpectralBand.Lwir => 0.02,
            SpectralBand.Laser1064 => 0.10,
            SpectralBand.Laser1540 => 0.07,
            SpectralBand.Laser10600 => 0.02,
            _ => 0.05,
        };
        double visKm = double.IsFinite(environment.VisibilityKm) && environment.VisibilityKm > 0.0
            ? environment.VisibilityKm
            : OpticalPathIntegrator.ReferenceVisibilityKm;
        double altClamped = Math.Max(0.0, double.IsFinite(altitudeM) ? altitudeM : 0.0);
        double scale = (OpticalPathIntegrator.ReferenceVisibilityKm / visKm) *
            Math.Exp(-altClamped / OpticalPathIntegrator.AerosolScaleHeightM);
        return (basePerKm * scale) / 1000.0;
    }

    public static void Evaluate(
        LwrSpec spec,
        in LwrState prior,
        ReadOnlySpan<LaserEmission> emissions,
        in OpticalEnvironment environment,
        Vec3d receiverPosM,
        Quatd receiverBodyToWorld,
        double simTimeS,
        out LwrState nextState,
        out LwrDiagnostics diagnostics)
    {
        ArgumentNullException.ThrowIfNull(spec);
        spec.Validate();

        ArgumentNullException.ThrowIfNull(environment);

        if (!IsFiniteUnitQuat(receiverBodyToWorld))
        {
            throw new ArgumentOutOfRangeException(nameof(receiverBodyToWorld), "LWR receiver attitude must be a finite unit quaternion.");
        }

        if (!double.IsFinite(prior.LastEvaluateTimeS) || prior.LastEvaluateTimeS < 0.0)
        {
            throw new ArgumentOutOfRangeException(nameof(prior), "LWR LastEvaluateTimeS must be finite and nonnegative.");
        }

        if (!IsFiniteVec3(receiverPosM) || !double.IsFinite(simTimeS))
        {
            throw new ArgumentOutOfRangeException(nameof(receiverPosM), "LWR receiver position and simTimeS must be finite.");
        }

        nextState = new LwrState { LastEvaluateTimeS = simTimeS };

        int evaluated = 0;
        int rejPassband = 0;
        int rejFor = 0;
        int rejOccluded = 0;
        int accDirect = 0;
        int accScatter = 0;
        int outCount = 0;
        LwrWarningBuffer warnings = default;
        Quatd worldToBody = FrameRotation.Inverse(receiverBodyToWorld);

        for (int i = 0; i < emissions.Length; i++)
        {
            LaserEmission beam = emissions[i];
            if (!beam.Emitting || !double.IsFinite(beam.PeakPowerW) || beam.PeakPowerW <= 0.0 ||
                !double.IsFinite(beam.DivergenceRad) || beam.DivergenceRad <= 0.0 ||
                !double.IsFinite(beam.PrfHz) || beam.PrfHz < 0.0 ||
                !double.IsFinite(beam.PulseWidthS) || beam.PulseWidthS < 0.0 ||
                !IsFiniteVec3(beam.OriginM) || !IsFiniteVec3(beam.DirectionWorld))
            {
                continue;
            }

            evaluated++;

            if (!SpectralBands.Includes(spec.SpectralBandMask, beam.Band))
            {
                rejPassband++;
                continue;
            }

            double dirNorm = Norm(beam.DirectionWorld);
            if (!(dirNorm > 1e-9) || !double.IsFinite(dirNorm))
            {
                continue;
            }

            Vec3d beamDir = Scale(beam.DirectionWorld, 1.0 / dirNorm);
            Vec3d toReceiver = Sub(receiverPosM, beam.OriginM);
            double rangeM = Norm(toReceiver);
            if (!(rangeM > 1e-3) || !double.IsFinite(rangeM))
            {
                continue;
            }

            // Vector from receiver back toward laser source (for quadrant AoA).
            Vec3d toSourceWorld = Scale(toReceiver, -1.0 / rangeM);
            Vec3d toSourceBody = FrameRotation.Rotate(worldToBody, toSourceWorld);

            double horiz = Math.Sqrt((toSourceBody.X * toSourceBody.X) + (toSourceBody.Y * toSourceBody.Y));
            double az = Math.Atan2(toSourceBody.Y, toSourceBody.X);
            // Body FRD: +X forward, +Y right, +Z down => positive elevation UP is -Z.
            double el = Math.Atan2(-toSourceBody.Z, horiz);
            if (Math.Abs(el) > spec.ElevationHalfAngleRad)
            {
                rejFor++;
                continue;
            }

            int quadrant = QuantizeQuadrant(az, spec.QuadrantCount);
            double qCenterAz = QuadrantCenterAzimuth(quadrant, spec.QuadrantCount);
            Vec3d qCenterBody = new(Math.Cos(qCenterAz), Math.Sin(qCenterAz), 0.0);
            Vec3d aoaWorld = FrameRotation.Rotate(receiverBodyToWorld, qCenterBody);

            // Closest-point-on-ray parameter t along beamDir.
            double t = Dot(toReceiver, beamDir);
            if (!(t > 0.0) || !double.IsFinite(t))
            {
                continue;
            }

            Vec3d closestPoint = Add(beam.OriginM, Scale(beamDir, t));
            double missDistM = Norm(Sub(receiverPosM, closestPoint));
            double offAxisRad = Math.Atan2(missDistM, t);
            double mainlobeLimitRad = spec.MainlobeAngleMultiplier * beam.DivergenceRad * 0.5;

            bool isMainlobe = offAxisRad <= mainlobeLimitRad;
            double irradianceWm2 = 0.0;
            bool isScatter = false;

            if (isMainlobe)
            {
                OpticalPathResult directPath = OpticalPathIntegrator.Evaluate(in environment, new OpticalPathRequest
                {
                    FromM = beam.OriginM,
                    ToM = receiverPosM,
                    Bands = SpectralBands.ToMask(beam.Band),
                });

                if (directPath.Occluded || directPath.CloudOpticalDepth >= DenseCloudOpticalDepth)
                {
                    rejOccluded++;
                    continue;
                }

                double tau = directPath.GetTransmittanceLin(beam.Band);
                if (!(tau > 0.0))
                {
                    rejOccluded++;
                    continue;
                }

                // Gaussian beam profile aligned with DircmKernel.cs:904: exp(-2 * offAxis^2 / theta_div^2)
                double spotRadius = Math.Max(0.05, rangeM * beam.DivergenceRad * 0.5);
                double spotArea = Math.PI * spotRadius * spotRadius;
                double divSq = Math.Max(1e-12, beam.DivergenceRad * beam.DivergenceRad);
                double gaussian = Math.Exp(-2.0 * offAxisRad * offAxisRad / divSq);
                irradianceWm2 = (beam.PeakPowerW / spotArea) * tau * gaussian;
            }
            else
            {
                // Skip directPath for off-axis beams; clamp the scatter point strictly to
                // 0 < tScatter <= t_occluded instead of rejecting occluded near-miss paths.
                OpticalPathResult rayToClosest = OpticalPathIntegrator.Evaluate(in environment, new OpticalPathRequest
                {
                    FromM = beam.OriginM,
                    ToM = closestPoint,
                    Bands = SpectralBands.ToMask(beam.Band),
                });

                double tScatter = t;
                bool clamped = false;
                if (rayToClosest.Occluded)
                {
                    double occluderDist = double.NaN;
                    if (rayToClosest.OccludedByTerrain && environment.Terrain is not null)
                    {
                        TerrainRayHit hit = environment.Terrain.RaycastLos(beam.OriginM, closestPoint, HorizonModel.OpticalGeometric);
                        if (hit.Occluded && double.IsFinite(hit.HitDistanceM) && hit.HitDistanceM > 0.0)
                        {
                            occluderDist = hit.HitDistanceM;
                        }
                    }
                    else if (rayToClosest.OccludedByHorizon && double.IsFinite(rayToClosest.HorizonLimitM) && rayToClosest.HorizonLimitM > 0.0)
                    {
                        occluderDist = rayToClosest.HorizonLimitM;
                    }

                    if (!(occluderDist > 0.0) || !double.IsFinite(occluderDist))
                    {
                        rejOccluded++;
                        continue;
                    }

                    if (occluderDist < tScatter)
                    {
                        tScatter = occluderDist;
                        clamped = true;
                    }
                }

                if (rayToClosest.CloudOpticalDepth >= DenseCloudOpticalDepth)
                {
                    if (environment.Clouds is not null &&
                        environment.Clouds.TryFindFirstCloudEntry(beam.OriginM, beamDir, t, out double cloudEntryM) &&
                        cloudEntryM > 0.0 && double.IsFinite(cloudEntryM))
                    {
                        if (cloudEntryM < tScatter)
                        {
                            tScatter = cloudEntryM;
                            clamped = true;
                        }
                    }
                    else if (!rayToClosest.Occluded)
                    {
                        rejOccluded++;
                        continue;
                    }
                }

                if (!(tScatter > 1e-6) || !double.IsFinite(tScatter))
                {
                    rejOccluded++;
                    continue;
                }

                if (clamped)
                {
                    // Back the scatter point off the occluder boundary into the clear segment.
                    // Probing the exact terrain/horizon/cloud hit point self-occludes on
                    // PlanarTerrainService (clearance <= TangencyToleranceM), yielding zero
                    // transmittance for the origin -> scatter and scatter -> receiver paths.
                    tScatter = Math.Max(1e-3, tScatter - 1e-2);
                }

                Vec3d scatterPoint = Add(beam.OriginM, Scale(beamDir, tScatter));
                double missAtScatterM = Norm(Sub(receiverPosM, scatterPoint));

                // Also require receiver to have an unoccluded line of sight to the scatter
                // volume at the (possibly clamped) scatter point.
                OpticalPathResult scatterToRx = OpticalPathIntegrator.Evaluate(in environment, new OpticalPathRequest
                {
                    FromM = scatterPoint,
                    ToM = receiverPosM,
                    Bands = SpectralBands.ToMask(beam.Band),
                });

                if (scatterToRx.Occluded || scatterToRx.CloudOpticalDepth >= DenseCloudOpticalDepth)
                {
                    rejOccluded++;
                    continue;
                }

                OpticalPathResult pathToScatter = rayToClosest;
                if (clamped)
                {
                    // The terrain-occluded full-path result carries zero transmittance; evaluate
                    // the clear segment from the laser origin up to the clamped scatter point.
                    pathToScatter = OpticalPathIntegrator.Evaluate(in environment, new OpticalPathRequest
                    {
                        FromM = beam.OriginM,
                        ToM = scatterPoint,
                        Bands = SpectralBands.ToMask(beam.Band),
                    });
                    if (pathToScatter.CloudOpticalDepth >= DenseCloudOpticalDepth)
                    {
                        rejOccluded++;
                        continue;
                    }
                }

                double tau1 = pathToScatter.GetTransmittanceLin(beam.Band);
                double tau2 = scatterToRx.GetTransmittanceLin(beam.Band);
                // Local aerosol extinction follows geometric altitude above mean sea level,
                // consistent with OpticalPathIntegrator's slant-column model (not raw ENU Z).
                double scatterAltitudeM = environment.Atmosphere is not null
                    ? environment.Atmosphere.GeometricAltitudeM(scatterPoint)
                    : scatterPoint.Z;
                double betaAer = ComputeLocalAerosolExtinctionPerM(beam.Band, scatterAltitudeM, in environment);
                double scatterDenom = Math.Max(1.0, 4.0 * Math.PI * missAtScatterM * missAtScatterM);
                irradianceWm2 = (beam.PeakPowerW * betaAer * spec.AerosolScatterGain * tau1 * tau2) / scatterDenom;
                isScatter = true;
            }

            if (!double.IsFinite(irradianceWm2) || irradianceWm2 < spec.SensitivityThresholdWm2)
            {
                continue;
            }

            LwrWarning candidate = new()
            {
                Valid = true,
                Band = beam.Band,
                PrfHz = beam.PrfHz,
                SignalClass = ClassifyPrf(beam.PrfHz),
                QuadrantIndex = quadrant,
                AoAWorld = aoaWorld,
                IrradianceWm2 = irradianceWm2,
                IsNearMissScatter = isScatter,
            };

            InsertPrioritizedWarning(ref warnings, ref outCount, in candidate);

            if (isScatter)
            {
                accScatter++;
            }
            else
            {
                accDirect++;
            }
        }

        nextState.ActiveCount = outCount;
        nextState.Warnings = warnings;
        diagnostics = new LwrDiagnostics
        {
            EvaluatedBeams = evaluated,
            RejectedPassband = rejPassband,
            RejectedFor = rejFor,
            RejectedOccluded = rejOccluded,
            AcceptedDirect = accDirect,
            AcceptedScatter = accScatter,
        };
    }

    private static void InsertPrioritizedWarning(ref LwrWarningBuffer buffer, ref int count, in LwrWarning candidate)
    {
        if (count < LwrSpec.MaxWarnings)
        {
            buffer[count++] = candidate;
            return;
        }

        // Replace weakest entry: prefer direct over scatter, then higher irradiance.
        int weakestIdx = 0;
        for (int i = 1; i < LwrSpec.MaxWarnings; i++)
        {
            if (IsWeaker(in buffer[i], in buffer[weakestIdx]))
            {
                weakestIdx = i;
            }
        }

        if (IsWeaker(in buffer[weakestIdx], in candidate))
        {
            buffer[weakestIdx] = candidate;
        }
    }

    private static bool IsWeaker(in LwrWarning a, in LwrWarning b)
    {
        if (a.IsNearMissScatter != b.IsNearMissScatter)
        {
            return a.IsNearMissScatter;
        }

        return a.IrradianceWm2 < b.IrradianceWm2;
    }

    public static void WriteStateHash(in LwrState state, BinaryWriter writer)
    {
        writer.Write(state.ActiveCount);
        writer.Write(state.LastEvaluateTimeS);
        for (int i = 0; i < LwrSpec.MaxWarnings; i++)
        {
            LwrWarning w = state.Warnings[i];
            writer.Write(w.Valid);
            writer.Write((byte)w.Band);
            writer.Write(w.PrfHz);
            writer.Write((byte)w.SignalClass);
            writer.Write(w.QuadrantIndex);
            writer.Write(w.AoAWorld.X);
            writer.Write(w.AoAWorld.Y);
            writer.Write(w.AoAWorld.Z);
            writer.Write(w.IrradianceWm2);
            writer.Write(w.IsNearMissScatter);
        }
    }

    private static int QuantizeQuadrant(double azRad, int count)
    {
        double normalized = azRad < 0.0 ? azRad + (2.0 * Math.PI) : azRad;
        double sector = (2.0 * Math.PI) / count;
        int idx = (int)Math.Floor((normalized + (sector * 0.5)) / sector) % count;
        return Math.Clamp(idx, 0, count - 1);
    }

    private static double QuadrantCenterAzimuth(int quadrant, int count)
    {
        double sector = (2.0 * Math.PI) / count;
        double az = quadrant * sector;
        return az > Math.PI ? az - (2.0 * Math.PI) : az;
    }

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

    private static double Dot(Vec3d a, Vec3d b) => (a.X * b.X) + (a.Y * b.Y) + (a.Z * b.Z);
    private static Vec3d Add(Vec3d a, Vec3d b) => new(a.X + b.X, a.Y + b.Y, a.Z + b.Z);
    private static Vec3d Sub(Vec3d a, Vec3d b) => new(a.X - b.X, a.Y - b.Y, a.Z - b.Z);
    private static Vec3d Scale(Vec3d v, double s) => new(v.X * s, v.Y * s, v.Z * s);
    private static double Norm(Vec3d v) => Math.Sqrt((v.X * v.X) + (v.Y * v.Y) + (v.Z * v.Z));
}
