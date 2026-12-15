using System;
using SimCore.Contracts;

namespace SimCore;

/// <summary>
/// Per-stage cull counts emitted by <see cref="RfCulling"/>.
/// </summary>
public readonly struct RfCullStats
{
    public int TotalInput { get; init; }
    public int CulledByBand { get; init; }
    public int CulledByRangeHorizonMds { get; init; }
    public int CulledByAperture { get; init; }
    public int CulledByTerrainLos { get; init; }
    public int Survived { get; init; }
}

/// <summary>
/// 5-step cheapest-first RF signal-bus culling funnel (zero managed allocations):
/// 1. Band bitmask -> 2. Free-space range / 4/3-Earth horizon / MDS -> 3. Aperture + sidelobe floor ->
/// 4. Terrain LOS raycast -> 5. Emit surviving index for Stage 3 DSP.
/// </summary>
public static class RfCulling
{
    /// <summary>
    /// Filters 1-way RF bus <paramref name="emissions"/> (RWR/ESM intercepts, and 1-way jamming emissions
    /// entering a radar receiver) at <paramref name="receiverPosM"/> pointing along <paramref name="receiverBoresight"/>.
    /// </summary>
    public static int FilterEmissions(
        ReadOnlySpan<RfEmission> emissions,
        in RfReceiverSpec receiver,
        Vec3d receiverPosM,
        Vec3d receiverBoresight,
        ITerrainService terrain,
        Span<int> survivingIndices,
        out RfCullStats stats,
        double originAltitudeM = 0.0)
    {
        ValidateReceiver(in receiver, receiverPosM, receiverBoresight, terrain, originAltitudeM);

        Vec3d boresight = SimMath.SafeNormalize(receiverBoresight);
        double cosHalfBeam = Math.Cos(receiver.Antenna.HalfBeamwidthRad);
        bool fullSphere = receiver.Antenna.HalfBeamwidthRad >= Math.PI - 1e-12;
        bool hasSidelobeFloor = receiver.Antenna.SidelobeFloorLin > 0.0;
        double rxAltMsl = receiverPosM.Z + originAltitudeM;

        int culledBand = 0;
        int culledRangeHorizon = 0;
        int culledAperture = 0;
        int culledTerrain = 0;
        int count = 0;

        for (int i = 0; i < emissions.Length; i++)
        {
            ref readonly RfEmission e = ref emissions[i];

            // Step 1: Band bitmask (1 CPU op). Active TwoWayRadar receivers only consume jamming/repeater emissions here.
            if ((e.Band & receiver.Passband) == 0 ||
                (receiver.Role == RfReceiverRole.TwoWayRadar &&
                 e.WaveformKind != RfWaveformKind.NoiseJammer &&
                 e.WaveformKind != RfWaveformKind.DrfmRepeater))
            {
                culledBand++;
                continue;
            }

            if (!IsFinite(e.PositionM) ||
                !double.IsFinite(e.CenterFrequencyHz) || e.CenterFrequencyHz <= 0.0 ||
                !double.IsFinite(e.ErpW) || e.ErpW < 0.0)
            {
                throw new ArgumentOutOfRangeException(nameof(emissions));
            }

            double dx = e.PositionM.X - receiverPosM.X;
            double dy = e.PositionM.Y - receiverPosM.Y;
            double dz = e.PositionM.Z - receiverPosM.Z;
            double slantRangeM = Math.Sqrt((dx * dx) + (dy * dy) + (dz * dz));

            // Step 2: Free-space 1-way R^-2 sensitivity range & 4/3-Earth RF horizon.
            double horizonM = RfMath.ComputeRadioHorizonM(rxAltMsl, e.PositionM.Z + originAltitudeM);
            if (slantRangeM > horizonM)
            {
                culledRangeHorizon++;
                continue;
            }

            double wavelengthM = RfMath.SpeedOfLightMps / e.CenterFrequencyHz;
            double maxRxPowerW = RfMath.ComputeOneWayReceivedPowerW(
                e.ErpW,
                1.0,
                receiver.Antenna.MainlobeGainLin,
                wavelengthM,
                slantRangeM,
                receiver.SystemLossLin);

            if (maxRxPowerW < receiver.MinDetectableSignalW)
            {
                culledRangeHorizon++;
                continue;
            }

            // Step 3: Aperture / FOV dot product + explicit sidelobe floor (never culls off-boresight jammers/RWR by mainlobe alone).
            if (!fullSphere)
            {
                Vec3d toEmitter = SimMath.SafeNormalize(new Vec3d(dx, dy, dz));
                double dot = (toEmitter.X * boresight.X) + (toEmitter.Y * boresight.Y) + (toEmitter.Z * boresight.Z);
                if (dot < cosHalfBeam)
                {
                    if (!hasSidelobeFloor || (maxRxPowerW * receiver.Antenna.SidelobeFloorLin) < receiver.MinDetectableSignalW)
                    {
                        culledAperture++;
                        continue;
                    }
                }
            }

            // Step 4: Terrain LOS raycast (only for candidates surviving steps 1-3).
            TerrainRayHit los = terrain.RaycastLos(receiverPosM, e.PositionM);
            if (los.Occluded)
            {
                culledTerrain++;
                continue;
            }

            // Step 5: Emit surviving index for Stage 3 DSP evaluation.
            if (count >= survivingIndices.Length)
            {
                throw new ArgumentException("Surviving indices buffer is too small.", nameof(survivingIndices));
            }

            survivingIndices[count++] = i;
        }

        stats = new RfCullStats
        {
            TotalInput = emissions.Length,
            CulledByBand = culledBand,
            CulledByRangeHorizonMds = culledRangeHorizon,
            CulledByAperture = culledAperture,
            CulledByTerrainLos = culledTerrain,
            Survived = count,
        };
        return count;
    }

    /// <summary>
    /// Filters 2-way monostatic radar skin-return <paramref name="targets"/> illuminated by <paramref name="radarTx"/>
    /// and received by <paramref name="radarRx"/> using target-specific aspect/band RCS via <see cref="RfMath.QueryRcsM2"/>.
    /// </summary>
    public static int FilterTargets(
        ReadOnlySpan<RfTargetDescriptor> targets,
        in RfEmission radarTx,
        in RfReceiverSpec radarRx,
        Vec3d radarPosM,
        Vec3d radarBoresight,
        ITerrainService terrain,
        Span<int> survivingIndices,
        out RfCullStats stats,
        double originAltitudeM = 0.0)
    {
        ValidateReceiver(in radarRx, radarPosM, radarBoresight, terrain, originAltitudeM);
        if (radarRx.Role != RfReceiverRole.TwoWayRadar)
        {
            throw new ArgumentOutOfRangeException(nameof(radarRx), "Target skin culling requires TwoWayRadar receiver role.");
        }

        if (!double.IsFinite(radarTx.CenterFrequencyHz) || radarTx.CenterFrequencyHz <= 0.0 ||
            !double.IsFinite(radarTx.PeakPowerW) || radarTx.PeakPowerW < 0.0 ||
            !double.IsFinite(radarTx.Antenna.MainlobeGainLin) || radarTx.Antenna.MainlobeGainLin <= 0.0 ||
            !double.IsFinite(radarTx.SystemLossLin) || radarTx.SystemLossLin <= 0.0)
        {
            throw new ArgumentOutOfRangeException(nameof(radarTx));
        }

        Vec3d boresight = SimMath.SafeNormalize(radarBoresight);
        double cosHalfBeam = Math.Cos(radarRx.Antenna.HalfBeamwidthRad);
        bool fullSphere = radarRx.Antenna.HalfBeamwidthRad >= Math.PI - 1e-12;
        bool hasSidelobeFloor = radarRx.Antenna.SidelobeFloorLin > 0.0;
        double rxAltMsl = radarPosM.Z + originAltitudeM;
        double wavelengthM = RfMath.SpeedOfLightMps / radarTx.CenterFrequencyHz;
        double combinedLoss = radarTx.SystemLossLin * radarRx.SystemLossLin;

        int culledBand = 0;
        int culledRangeHorizon = 0;
        int culledAperture = 0;
        int culledTerrain = 0;
        int count = 0;

        // Step 1: Band bitmask check between radar transmitter and receiver passband.
        if ((radarTx.Band & radarRx.Passband) == 0)
        {
            stats = new RfCullStats
            {
                TotalInput = targets.Length,
                CulledByBand = targets.Length,
            };
            return 0;
        }

        for (int i = 0; i < targets.Length; i++)
        {
            ref readonly RfTargetDescriptor t = ref targets[i];
            if (!IsFinite(t.PositionM))
            {
                throw new ArgumentOutOfRangeException(nameof(targets));
            }

            double dx = t.PositionM.X - radarPosM.X;
            double dy = t.PositionM.Y - radarPosM.Y;
            double dz = t.PositionM.Z - radarPosM.Z;
            double slantRangeM = Math.Sqrt((dx * dx) + (dy * dy) + (dz * dz));

            // Step 2: 4/3-Earth RF horizon & 2-way R^-4 sensitivity range using target aspect/band RCS.
            double horizonM = RfMath.ComputeRadioHorizonM(rxAltMsl, t.PositionM.Z + originAltitudeM);
            if (slantRangeM > horizonM)
            {
                culledRangeHorizon++;
                continue;
            }

            Vec3d targetToRadarWorld = SimMath.SafeNormalize(new Vec3d(-dx, -dy, -dz));
            Vec3d dirLocal = RotateWorldToBody(t.BodyToWorld, targetToRadarWorld);
            RcsProfile rcs = t.Rcs;
            double rcsM2 = RfMath.QueryRcsM2(in rcs, dirLocal, dirLocal, radarTx.Band);

            double maxRxPowerW = RfMath.ComputeTwoWayReceivedPowerW(
                radarTx.PeakPowerW,
                radarTx.Antenna.MainlobeGainLin,
                radarRx.Antenna.MainlobeGainLin,
                wavelengthM,
                rcsM2,
                slantRangeM,
                combinedLoss);

            if (maxRxPowerW < radarRx.MinDetectableSignalW)
            {
                culledRangeHorizon++;
                continue;
            }

            // Step 3: Aperture / FOV dot product + sidelobe floor.
            if (!fullSphere)
            {
                Vec3d radarToTarget = new Vec3d(-targetToRadarWorld.X, -targetToRadarWorld.Y, -targetToRadarWorld.Z);
                double dot = (radarToTarget.X * boresight.X) + (radarToTarget.Y * boresight.Y) + (radarToTarget.Z * boresight.Z);
                if (dot < cosHalfBeam)
                {
                    if (!hasSidelobeFloor || (maxRxPowerW * radarRx.Antenna.SidelobeFloorLin) < radarRx.MinDetectableSignalW)
                    {
                        culledAperture++;
                        continue;
                    }
                }
            }

            // Step 4: Terrain LOS raycast (only for candidates surviving steps 1-3).
            TerrainRayHit los = terrain.RaycastLos(radarPosM, t.PositionM);
            if (los.Occluded)
            {
                culledTerrain++;
                continue;
            }

            // Step 5: Emit surviving index for Stage 3 DSP evaluation.
            if (count >= survivingIndices.Length)
            {
                throw new ArgumentException("Surviving indices buffer is too small.", nameof(survivingIndices));
            }

            survivingIndices[count++] = i;
        }

        stats = new RfCullStats
        {
            TotalInput = targets.Length,
            CulledByBand = culledBand,
            CulledByRangeHorizonMds = culledRangeHorizon,
            CulledByAperture = culledAperture,
            CulledByTerrainLos = culledTerrain,
            Survived = count,
        };
        return count;
    }

    private static void ValidateReceiver(
        in RfReceiverSpec receiver,
        Vec3d receiverPosM,
        Vec3d receiverBoresight,
        ITerrainService terrain,
        double originAltitudeM)
    {
        RequireFinite(receiverPosM, nameof(receiverPosM));
        RequireFinite(receiverBoresight, nameof(receiverBoresight));
        ArgumentNullException.ThrowIfNull(terrain);

        if (!double.IsFinite(originAltitudeM))
        {
            throw new ArgumentOutOfRangeException(nameof(originAltitudeM));
        }

        if (!double.IsFinite(receiver.MinDetectableSignalW) || receiver.MinDetectableSignalW <= 0.0 ||
            !double.IsFinite(receiver.SystemLossLin) || receiver.SystemLossLin <= 0.0 ||
            !double.IsFinite(receiver.Antenna.MainlobeGainLin) || receiver.Antenna.MainlobeGainLin <= 0.0 ||
            !double.IsFinite(receiver.Antenna.HalfBeamwidthRad) ||
            receiver.Antenna.HalfBeamwidthRad < 0.0 || receiver.Antenna.HalfBeamwidthRad > Math.PI ||
            !double.IsFinite(receiver.Antenna.SidelobeFloorLin) || receiver.Antenna.SidelobeFloorLin < 0.0)
        {
            throw new ArgumentOutOfRangeException(nameof(receiver));
        }
    }

    private static Vec3d RotateWorldToBody(Quatd bodyToWorld, Vec3d v)
    {
        // Inverse of unit quaternion (x, y, z, w) is conjugate (-x, -y, -z, w).
        double x = -bodyToWorld.X;
        double y = -bodyToWorld.Y;
        double z = -bodyToWorld.Z;
        double w = bodyToWorld.W;
        if (x == 0.0 && y == 0.0 && z == 0.0 && (w == 0.0 || w == 1.0))
        {
            return v;
        }

        double tx = 2.0 * ((y * v.Z) - (z * v.Y));
        double ty = 2.0 * ((z * v.X) - (x * v.Z));
        double tz = 2.0 * ((x * v.Y) - (y * v.X));
        return new Vec3d(
            v.X + (w * tx) + ((y * tz) - (z * ty)),
            v.Y + (w * ty) + ((z * tx) - (x * tz)),
            v.Z + (w * tz) + ((x * ty) - (y * tx)));
    }

    private static bool IsFinite(Vec3d v) =>
        double.IsFinite(v.X) && double.IsFinite(v.Y) && double.IsFinite(v.Z);

    private static void RequireFinite(Vec3d v, string name)
    {
        if (!IsFinite(v))
        {
            throw new ArgumentOutOfRangeException(name);
        }
    }
}
