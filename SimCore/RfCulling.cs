using System;
using SimCore.Contracts;

namespace SimCore;

/// <summary>
/// Per-stage cull counts emitted by <see cref="RfCulling.FilterEmissions"/>.
/// </summary>
public readonly struct RfCullStats
{
    public int TotalInput { get; init; }
    public int CulledByBand { get; init; }
    public int CulledByHorizon { get; init; }
    public int CulledBySensitivityRange { get; init; }
    public int CulledByAperture { get; init; }
    public int CulledByTerrainLos { get; init; }
    public int Survived { get; init; }
}

/// <summary>
/// 5-step cheapest-first RF signal-bus culling funnel (zero managed allocations).
/// </summary>
public static class RfCulling
{
    /// <summary>
    /// Filters <paramref name="emissions"/> for a receiver at <paramref name="receiverPosM"/> pointing along
    /// <paramref name="receiverBoresight"/>, writing surviving emission indices into <paramref name="survivingIndices"/>.
    /// Order:
    /// (1) Frequency/band overlap ->
    /// (2) 4/3-Earth RF horizon ->
    /// (3) Physical sensitivity range (1-way R^-2 for RWR/ESM/jammers; 2-way R^-4 for radar skin returns) ->
    /// (4) Antenna-pattern + sidelobe floor check (never culls off-boresight jammers/RWR by mainlobe alone) ->
    /// (5) Terrain LOS occlusion via <see cref="ITerrainService.RaycastLos"/>.
    /// </summary>
    public static int FilterEmissions(
        ReadOnlySpan<RfEmission> emissions,
        in RfReceiverSpec receiver,
        Vec3d receiverPosM,
        Vec3d receiverBoresight,
        ITerrainService terrain,
        Span<int> survivingIndices,
        out RfCullStats stats)
    {
        RequireFinite(receiverPosM, nameof(receiverPosM));
        RequireFinite(receiverBoresight, nameof(receiverBoresight));
        ArgumentNullException.ThrowIfNull(terrain);

        if (!double.IsFinite(receiver.MinDetectableSignalW) || receiver.MinDetectableSignalW <= 0.0 ||
            !double.IsFinite(receiver.Antenna.MainlobeGainLin) || receiver.Antenna.MainlobeGainLin <= 0.0 ||
            !double.IsFinite(receiver.Antenna.HalfBeamwidthRad) ||
            receiver.Antenna.HalfBeamwidthRad < 0.0 || receiver.Antenna.HalfBeamwidthRad > Math.PI ||
            !double.IsFinite(receiver.Antenna.SidelobeFloorLin) || receiver.Antenna.SidelobeFloorLin < 0.0 ||
            (receiver.Role == RfReceiverRole.TwoWayRadar &&
             (!double.IsFinite(receiver.ReferenceRcsM2) || receiver.ReferenceRcsM2 <= 0.0)))
        {
            throw new ArgumentOutOfRangeException(nameof(receiver));
        }

        Vec3d boresight = SimMath.SafeNormalize(receiverBoresight);
        double cosHalfBeam = Math.Cos(receiver.Antenna.HalfBeamwidthRad);
        bool fullSphere = receiver.Antenna.HalfBeamwidthRad >= Math.PI - 1e-12;
        bool hasSidelobeFloor = receiver.Antenna.SidelobeFloorLin > 0.0;

        int culledBand = 0;
        int culledHorizon = 0;
        int culledRange = 0;
        int culledAperture = 0;
        int culledTerrain = 0;
        int count = 0;

        for (int i = 0; i < emissions.Length; i++)
        {
            ref readonly RfEmission e = ref emissions[i];

            // Step 1: Frequency / Band bitmask (1 CPU op).
            if ((e.Band & receiver.Passband) == 0)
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

            // Step 2: 4/3-Earth RF horizon (ITU-R P.834).
            double horizonM = RfMath.ComputeRadioHorizonM(receiverPosM.Z, e.PositionM.Z);
            if (slantRangeM > horizonM)
            {
                culledHorizon++;
                continue;
            }

            // Step 3: Physical sensitivity range (1-way R^-2 for RWR/ESM/jammers; 2-way R^-4 for radar skin returns).
            double wavelengthM = RfMath.SpeedOfLightMps / e.CenterFrequencyHz;
            double lossSys = receiver.SystemLossLin > 0.0 && double.IsFinite(receiver.SystemLossLin)
                ? receiver.SystemLossLin
                : 1.0;

            bool useTwoWay = receiver.Role == RfReceiverRole.TwoWayRadar &&
                             e.WaveformKind != RfWaveformKind.NoiseJammer &&
                             e.WaveformKind != RfWaveformKind.DrfmRepeater;

            double maxRxPowerW;
            if (useTwoWay)
            {
                maxRxPowerW = RfMath.ComputeTwoWayReceivedPowerW(
                    e.ErpW,
                    1.0, // ERP already includes emitter transmit gain
                    receiver.Antenna.MainlobeGainLin,
                    wavelengthM,
                    receiver.ReferenceRcsM2,
                    slantRangeM,
                    lossSys);
            }
            else
            {
                maxRxPowerW = RfMath.ComputeOneWayReceivedPowerW(
                    e.ErpW,
                    1.0,
                    receiver.Antenna.MainlobeGainLin,
                    wavelengthM,
                    slantRangeM,
                    lossSys);
            }

            if (maxRxPowerW < receiver.MinDetectableSignalW)
            {
                culledRange++;
                continue;
            }

            // Step 4: Antenna-pattern + sidelobe floor check.
            // Never cull off-boresight jammers or wide-angle RWR/ESM receivers by mainlobe beamwidth alone
            // when an explicit sidelobe floor keeps received power above MDS.
            if (!fullSphere)
            {
                Vec3d toEmitter = SimMath.SafeNormalize(new Vec3d(dx, dy, dz));
                double dot = (toEmitter.X * boresight.X) + (toEmitter.Y * boresight.Y) + (toEmitter.Z * boresight.Z);
                bool inMainlobe = dot >= cosHalfBeam;
                if (!inMainlobe)
                {
                    if (!hasSidelobeFloor)
                    {
                        culledAperture++;
                        continue;
                    }

                    double sidelobePowerW = maxRxPowerW * receiver.Antenna.SidelobeFloorLin;
                    if (sidelobePowerW < receiver.MinDetectableSignalW)
                    {
                        culledAperture++;
                        continue;
                    }
                }
            }

            // Step 5: Terrain LOS occlusion via ITerrainService (only for pairs surviving steps 1-4).
            TerrainRayHit los = terrain.RaycastLos(receiverPosM, e.PositionM);
            if (los.Occluded)
            {
                culledTerrain++;
                continue;
            }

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
            CulledByHorizon = culledHorizon,
            CulledBySensitivityRange = culledRange,
            CulledByAperture = culledAperture,
            CulledByTerrainLos = culledTerrain,
            Survived = count,
        };
        return count;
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
