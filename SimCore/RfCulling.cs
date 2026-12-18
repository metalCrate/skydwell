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
    public int CulledByRole { get; init; }
    public int CulledByRangeHorizonMds { get; init; }
    public int CulledByAperture { get; init; }
    public int CulledByTerrainLos { get; init; }
    public int Survived { get; init; }
}

/// <summary>
/// 5-step cheapest-first RF signal-bus culling funnel (zero managed allocations):
/// 1. Frequency/band overlap -> 2. Free-space range / 4/3-Earth horizon / atmospheric loss / MDS ->
/// 3. Aperture + absolute sidelobe gain -> 4. Terrain LOS raycast -> 5. Emit surviving index for Stage 3 DSP.
/// </summary>
public static class RfCulling
{
    private const double UnitQuatTolerance = 1e-6;

    /// <summary>
    /// Transmit antenna gain of an emitter toward <paramref name="receiverPosM"/>: mainlobe only
    /// when the normalized emitted beam points within the emitter half-beamwidth of the
    /// emitter-to-receiver direction; otherwise (or for missing/non-finite aiming) the absolute
    /// sidelobe gain applies. Shared by 1-way RWR/ESM intercepts, jammer power and culling.
    /// </summary>
    public static double ComputeEmitterGainTowardReceiver(in RfEmission emission, Vec3d receiverPosM)
    {
        double sidelobeGain = emission.Antenna.SidelobeGainLin;
        if (emission.Antenna.HalfBeamwidthRad >= Math.PI - 1e-9)
        {
            // Full-sphere/isotropic pattern: the mainlobe covers every direction.
            return emission.Antenna.MainlobeGainLin;
        }

        double dx = receiverPosM.X - emission.PositionM.X;
        double dy = receiverPosM.Y - emission.PositionM.Y;
        double dz = receiverPosM.Z - emission.PositionM.Z;
        double rangeSq = (dx * dx) + (dy * dy) + (dz * dz);
        if (!double.IsFinite(rangeSq) || rangeSq <= 1e-18)
        {
            return sidelobeGain;
        }

        Vec3d beam = SimMath.SafeNormalize(emission.BeamDirection);
        double beamLenSq = (beam.X * beam.X) + (beam.Y * beam.Y) + (beam.Z * beam.Z);
        if (!double.IsFinite(beamLenSq) || beamLenSq <= 0.5)
        {
            return sidelobeGain;
        }

        double invRange = 1.0 / Math.Sqrt(rangeSq);
        double aimDot = ((beam.X * dx) + (beam.Y * dy) + (beam.Z * dz)) * invRange;
        return aimDot >= Math.Cos(emission.Antenna.HalfBeamwidthRad) ? emission.Antenna.MainlobeGainLin : sidelobeGain;
    }

    /// <summary>
    /// Receive antenna gain of <paramref name="receiver"/> toward <paramref name="emitterPosM"/>:
    /// full-sphere patterns (`HalfBeamwidthRad >= pi - 1e-9`) always use mainlobe gain; directional
    /// receivers use mainlobe only when the unit receiver→emitter vector lies inside the cone about
    /// <paramref name="receiverBoresightWorld"/>, otherwise absolute sidelobe gain.
    /// </summary>
    public static double ComputeReceiverGainTowardEmitter(
        in RfReceiverSpec receiver,
        Vec3d receiverBoresightWorld,
        Vec3d emitterPosM,
        Vec3d receiverPosM)
    {
        if (receiver.Antenna.HalfBeamwidthRad >= Math.PI - 1e-9)
        {
            return receiver.Antenna.MainlobeGainLin;
        }

        double sidelobeGain = receiver.Antenna.SidelobeGainLin;
        double dx = emitterPosM.X - receiverPosM.X;
        double dy = emitterPosM.Y - receiverPosM.Y;
        double dz = emitterPosM.Z - receiverPosM.Z;
        double rangeSq = (dx * dx) + (dy * dy) + (dz * dz);
        if (!double.IsFinite(rangeSq) || rangeSq <= 1e-18)
        {
            return sidelobeGain;
        }

        Vec3d boresight = SimMath.SafeNormalize(receiverBoresightWorld);
        double boreLenSq = (boresight.X * boresight.X) + (boresight.Y * boresight.Y) + (boresight.Z * boresight.Z);
        if (!double.IsFinite(boreLenSq) || boreLenSq <= 0.5)
        {
            return sidelobeGain;
        }

        double invRange = 1.0 / Math.Sqrt(rangeSq);
        double dot = ((boresight.X * dx) + (boresight.Y * dy) + (boresight.Z * dz)) * invRange;
        return dot >= Math.Cos(receiver.Antenna.HalfBeamwidthRad) ? receiver.Antenna.MainlobeGainLin : sidelobeGain;
    }

    /// <summary>
    /// Filters 1-way RF bus <paramref name="emissions"/> (RWR/ESM intercepts, 1-way jammers, and passive returns)
    /// at <paramref name="receiverPosM"/> pointing along <paramref name="receiverBoresight"/>.
    /// </summary>
    public static int FilterEmissions(
        ReadOnlySpan<RfEmission> emissions,
        in RfReceiverSpec receiver,
        Vec3d receiverPosM,
        Vec3d receiverBoresight,
        ITerrainService terrain,
        Span<int> survivingIndices,
        out RfCullStats stats,
        double originAltitudeM = 0.0,
        ReadOnlySpan<ChaffCloudDescriptor> chaffClouds = default)
    {
        ValidateReceiver(in receiver, receiverPosM, receiverBoresight, terrain, originAltitudeM);

        // F1: Unconditional validation of all emissions before any band/horizon culling.
        for (int i = 0; i < emissions.Length; i++)
        {
            ValidateEmission(in emissions[i], nameof(emissions));
        }

        for (int i = 0; i < chaffClouds.Length; i++)
        {
            ChaffObscuration.ValidateCloud(in chaffClouds[i]);
        }

        return FilterEmissionsCore(
            emissions,
            in receiver,
            receiverPosM,
            receiverBoresight,
            terrain,
            survivingIndices,
            Span<double>.Empty,
            out stats,
            originAltitudeM,
            chaffClouds);
    }

    internal static int FilterEmissionsPrevalidated(
        ReadOnlySpan<RfEmission> emissions,
        in RfReceiverSpec receiver,
        Vec3d receiverPosM,
        Vec3d receiverBoresight,
        ITerrainService terrain,
        Span<int> survivingIndices,
        Span<double> survivingRxPowerW,
        out RfCullStats stats,
        double originAltitudeM = 0.0,
        ReadOnlySpan<ChaffCloudDescriptor> chaffClouds = default)
    {
        ValidateReceiver(in receiver, receiverPosM, receiverBoresight, terrain, originAltitudeM);
        return FilterEmissionsCore(
            emissions,
            in receiver,
            receiverPosM,
            receiverBoresight,
            terrain,
            survivingIndices,
            survivingRxPowerW,
            out stats,
            originAltitudeM,
            chaffClouds);
    }

    private static int FilterEmissionsCore(
        ReadOnlySpan<RfEmission> emissions,
        in RfReceiverSpec receiver,
        Vec3d receiverPosM,
        Vec3d receiverBoresight,
        ITerrainService terrain,
        Span<int> survivingIndices,
        Span<double> survivingRxPowerW,
        out RfCullStats stats,
        double originAltitudeM,
        ReadOnlySpan<ChaffCloudDescriptor> chaffClouds)
    {
        if (survivingRxPowerW.Length > 0 && survivingRxPowerW.Length < emissions.Length)
        {
            throw new ArgumentException("Surviving power buffer is too small.", nameof(survivingRxPowerW));
        }

        Vec3d boresight = SimMath.SafeNormalize(receiverBoresight);
        bool fullSphere = receiver.Antenna.HalfBeamwidthRad >= Math.PI - 1e-9;
        double rxAltMsl = receiverPosM.Z + originAltitudeM;
        double rxHalfBw = receiver.BandwidthHz * 0.5;
        double rxLowHz = receiver.CenterFrequencyHz - rxHalfBw;
        double rxHighHz = receiver.CenterFrequencyHz + rxHalfBw;

        int culledBand = 0;
        int culledRole = 0;
        int culledRangeHorizon = 0;
        int culledAperture = 0;
        int culledTerrain = 0;
        int count = 0;

        for (int i = 0; i < emissions.Length; i++)
        {
            ref readonly RfEmission e = ref emissions[i];

            // Step 1: Frequency & band overlap ([f - B/2, f + B/2] vs receiver passband).
            if ((e.Band & receiver.Passband) == 0 || !IntervalsOverlap(e.CenterFrequencyHz, e.BandwidthHz, rxLowHz, rxHighHz))
            {
                culledBand++;
                continue;
            }

            // Role discriminator: TwoWayRadar receives only jammers/repeaters and passive returns (chaff/decoys)
            // on the 1-way bus; OneWayIntercept (RWR/ESM) receives all active/passive emissions.
            if (receiver.Role == RfReceiverRole.TwoWayRadar &&
                e.WaveformKind != RfWaveformKind.NoiseJammer &&
                e.WaveformKind != RfWaveformKind.DrfmRepeater &&
                e.WaveformKind != RfWaveformKind.PassiveReturn)
            {
                culledRole++;
                continue;
            }

            double dx = e.PositionM.X - receiverPosM.X;
            double dy = e.PositionM.Y - receiverPosM.Y;
            double dz = e.PositionM.Z - receiverPosM.Z;
            double slantRangeM = Math.Sqrt((dx * dx) + (dy * dy) + (dz * dz));

            // Step 2: 4/3-Earth RF horizon + 1-way R^-2 sensitivity range with ITU-R P.676 atmospheric loss.
            double txAltMsl = e.PositionM.Z + originAltitudeM;
            double horizonM = RfMath.ComputeRadioHorizonM(rxAltMsl, txAltMsl);
            if (slantRangeM > horizonM)
            {
                culledRangeHorizon++;
                continue;
            }

            // Optional chaff extinction on the 1-way link (unity when no clouds are supplied).
            double chaffLossLin = 1.0;
            if (!chaffClouds.IsEmpty)
            {
                chaffLossLin = ChaffObscuration.ComputeChaffPathAttenuationLin(receiverPosM, e.PositionM, e.CenterFrequencyHz, chaffClouds);
            }

            double wavelengthM = RfMath.SpeedOfLightMps / e.CenterFrequencyHz;
            double emitterGainLin = ComputeEmitterGainTowardReceiver(in e, receiverPosM);
            if (!double.IsFinite(emitterGainLin) || emitterGainLin <= 0.0)
            {
                culledRangeHorizon++;
                continue;
            }

            double erpW = (e.PeakPowerW * emitterGainLin) / e.SystemLossLin;
            double freeSpaceRxPowerW = RfMath.ComputeOneWayReceivedPowerW(
                erpW,
                1.0,
                receiver.Antenna.MainlobeGainLin,
                wavelengthM,
                slantRangeM,
                receiver.SystemLossLin);
            if (freeSpaceRxPowerW < receiver.MinDetectableSignalW)
            {
                culledRangeHorizon++;
                continue;
            }

            double avgAltM = 0.5 * (rxAltMsl + txAltMsl);
            double atmLoss = RfMath.ComputeAtmosphericLossLin(slantRangeM, e.CenterFrequencyHz, avgAltM, twoWay: false);
            double totalLoss = receiver.SystemLossLin * atmLoss * chaffLossLin;

            double maxRxPowerW = RfMath.ComputeOneWayReceivedPowerW(
                erpW,
                1.0,
                receiver.Antenna.MainlobeGainLin,
                wavelengthM,
                slantRangeM,
                totalLoss);

            if (maxRxPowerW < receiver.MinDetectableSignalW)
            {
                culledRangeHorizon++;
                continue;
            }

            // Step 3: receiver aperture/pattern toward emitter, including absolute sidelobe gain.
            double rxGainLin = ComputeReceiverGainTowardEmitter(in receiver, boresight, e.PositionM, receiverPosM);
            double actualRxPowerW = rxGainLin > 0.0 && double.IsFinite(rxGainLin)
                ? RfMath.ComputeOneWayReceivedPowerW(
                    erpW,
                    1.0,
                    rxGainLin,
                    wavelengthM,
                    slantRangeM,
                    totalLoss)
                : 0.0;
            if (!double.IsFinite(actualRxPowerW) || actualRxPowerW < receiver.MinDetectableSignalW)
            {
                if (!fullSphere)
                {
                    culledAperture++;
                }
                else
                {
                    culledRangeHorizon++;
                }

                continue;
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

            if (survivingRxPowerW.Length > 0)
            {
                survivingRxPowerW[count] = actualRxPowerW;
            }

            survivingIndices[count++] = i;
        }

        stats = new RfCullStats
        {
            TotalInput = emissions.Length,
            CulledByBand = culledBand,
            CulledByRole = culledRole,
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
        double originAltitudeM = 0.0,
        ReadOnlySpan<ChaffCloudDescriptor> chaffClouds = default)
    {
        ValidateReceiver(in radarRx, radarPosM, radarBoresight, terrain, originAltitudeM);
        if (radarRx.Role != RfReceiverRole.TwoWayRadar)
        {
            throw new ArgumentOutOfRangeException(nameof(radarRx), "Target skin culling requires TwoWayRadar receiver role.");
        }

        ValidateEmission(in radarTx, nameof(radarTx));

        // F1: Unconditional validation of all targets before any band/horizon culling.
        for (int i = 0; i < targets.Length; i++)
        {
            ValidateTarget(in targets[i]);
        }

        for (int i = 0; i < chaffClouds.Length; i++)
        {
            ChaffObscuration.ValidateCloud(in chaffClouds[i]);
        }

        return FilterTargetsCore(
            targets,
            in radarTx,
            in radarRx,
            radarPosM,
            radarBoresight,
            terrain,
            survivingIndices,
            Span<double>.Empty,
            Span<double>.Empty,
            out stats,
            originAltitudeM,
            fastCull: false,
            chaffClouds);
    }

    internal static int FilterTargetsPrevalidated(
        ReadOnlySpan<RfTargetDescriptor> targets,
        in RfEmission radarTx,
        in RfReceiverSpec radarRx,
        Vec3d radarPosM,
        Vec3d radarBoresight,
        ITerrainService terrain,
        Span<int> survivingIndices,
        Span<double> survivingRcsM2,
        Span<double> survivingTotalLoss,
        out RfCullStats stats,
        double originAltitudeM = 0.0,
        ReadOnlySpan<ChaffCloudDescriptor> chaffClouds = default)
    {
        ValidateReceiver(in radarRx, radarPosM, radarBoresight, terrain, originAltitudeM);
        if (radarRx.Role != RfReceiverRole.TwoWayRadar)
        {
            throw new ArgumentOutOfRangeException(nameof(radarRx), "Target skin culling requires TwoWayRadar receiver role.");
        }

        return FilterTargetsCore(
            targets,
            in radarTx,
            in radarRx,
            radarPosM,
            radarBoresight,
            terrain,
            survivingIndices,
            survivingRcsM2,
            survivingTotalLoss,
            out stats,
            originAltitudeM,
            fastCull: true,
            chaffClouds);
    }

    private static int FilterTargetsCore(
        ReadOnlySpan<RfTargetDescriptor> targets,
        in RfEmission radarTx,
        in RfReceiverSpec radarRx,
        Vec3d radarPosM,
        Vec3d radarBoresight,
        ITerrainService terrain,
        Span<int> survivingIndices,
        Span<double> survivingRcsM2,
        Span<double> survivingTotalLoss,
        out RfCullStats stats,
        double originAltitudeM,
        bool fastCull,
        ReadOnlySpan<ChaffCloudDescriptor> chaffClouds)
    {
        if ((survivingRcsM2.Length > 0 || survivingTotalLoss.Length > 0) &&
            (survivingRcsM2.Length < targets.Length || survivingTotalLoss.Length != survivingRcsM2.Length))
        {
            throw new ArgumentException("Surviving target caches are inconsistent.", nameof(survivingRcsM2));
        }

        double rxHalfBw = radarRx.BandwidthHz * 0.5;
        double rxLowHz = radarRx.CenterFrequencyHz - rxHalfBw;
        double rxHighHz = radarRx.CenterFrequencyHz + rxHalfBw;

        // Step 1: Frequency & band overlap between radarTx and radarRx.
        if ((radarTx.Band & radarRx.Passband) == 0 ||
            !IntervalsOverlap(radarTx.CenterFrequencyHz, radarTx.BandwidthHz, rxLowHz, rxHighHz))
        {
            stats = new RfCullStats
            {
                TotalInput = targets.Length,
                CulledByBand = targets.Length,
            };
            return 0;
        }

        Vec3d boresight = SimMath.SafeNormalize(radarBoresight);
        double cosHalfBeam = Math.Cos(radarRx.Antenna.HalfBeamwidthRad);
        bool fullSphere = radarRx.Antenna.HalfBeamwidthRad >= Math.PI - 1e-12;
        bool hasSidelobeGain = radarRx.Antenna.SidelobeGainLin > 0.0;
        double rxAltMsl = radarPosM.Z + originAltitudeM;
        double wavelengthM = RfMath.SpeedOfLightMps / radarTx.CenterFrequencyHz;
        double combinedSysLoss = radarTx.SystemLossLin * radarRx.SystemLossLin;

        int culledRangeHorizon = 0;
        int culledAperture = 0;
        int culledTerrain = 0;
        int count = 0;

        for (int i = 0; i < targets.Length; i++)
        {
            ref readonly RfTargetDescriptor t = ref targets[i];

            double dx = t.PositionM.X - radarPosM.X;
            double dy = t.PositionM.Y - radarPosM.Y;
            double dz = t.PositionM.Z - radarPosM.Z;
            double slantRangeM = Math.Sqrt((dx * dx) + (dy * dy) + (dz * dz));

            // Step 2: 4/3-Earth RF horizon + 2-way R^-4 sensitivity range with atmospheric loss & target RCS.
            double tgtAltMsl = t.PositionM.Z + originAltitudeM;
            double horizonM = RfMath.ComputeRadioHorizonM(rxAltMsl, tgtAltMsl);
            if (slantRangeM > horizonM)
            {
                culledRangeHorizon++;
                continue;
            }

            // Optional chaff extinction on the 2-way radar->target->radar path: L_chaff^2 folded into totalLoss.
            // A resolved chaff scatterer excludes its own cloud so it cannot attenuate its own return.
            double chaffTwoWayLossLin = 1.0;
            if (!chaffClouds.IsEmpty)
            {
                double chaffOneWayLossLin = ChaffObscuration.ComputeChaffPathAttenuationLin(
                    radarPosM, t.PositionM, radarTx.CenterFrequencyHz, chaffClouds, excludeCloud: t.Target);
                chaffTwoWayLossLin = chaffOneWayLossLin * chaffOneWayLossLin;
            }

            Vec3d targetToRadarWorld = SimMath.SafeNormalize(new Vec3d(-dx, -dy, -dz));
            Vec3d dirLocal = RotateWorldToBody(t.BodyToWorld, targetToRadarWorld);
            RcsProfile rcs = t.Rcs;
            double rcsM2 = RfMath.QueryRcsM2(in rcs, dirLocal, dirLocal, radarTx.Band);

            double totalLoss;
            if (fastCull)
            {
                bool inAperture = fullSphere;
                if (!fullSphere)
                {
                    Vec3d radarToTarget = new Vec3d(-targetToRadarWorld.X, -targetToRadarWorld.Y, -targetToRadarWorld.Z);
                    double dot = (radarToTarget.X * boresight.X) + (radarToTarget.Y * boresight.Y) + (radarToTarget.Z * boresight.Z);
                    inAperture = dot >= cosHalfBeam;
                }

                if (inAperture)
                {
                    // Mainlobe ordering is identical to the public funnel.
                    double mainlobeFreeSpaceW = RfMath.ComputeTwoWayReceivedPowerW(
                        radarTx.PeakPowerW,
                        radarTx.Antenna.MainlobeGainLin,
                        radarRx.Antenna.MainlobeGainLin,
                        wavelengthM,
                        rcsM2,
                        slantRangeM,
                        combinedSysLoss);
                    if (mainlobeFreeSpaceW < radarRx.MinDetectableSignalW)
                    {
                        culledRangeHorizon++;
                        continue;
                    }

                    double avgAltM = 0.5 * (rxAltMsl + tgtAltMsl);
                    double atmLossTwoWay = RfMath.ComputeAtmosphericLossLin(slantRangeM, radarTx.CenterFrequencyHz, avgAltM, twoWay: true);
                    totalLoss = combinedSysLoss * atmLossTwoWay * chaffTwoWayLossLin;
                    double maxRxPowerW = RfMath.ComputeTwoWayReceivedPowerW(
                        radarTx.PeakPowerW,
                        radarTx.Antenna.MainlobeGainLin,
                        radarRx.Antenna.MainlobeGainLin,
                        wavelengthM,
                        rcsM2,
                        slantRangeM,
                        totalLoss);
                    if (maxRxPowerW < radarRx.MinDetectableSignalW)
                    {
                        culledRangeHorizon++;
                        continue;
                    }
                }
                else if (!hasSidelobeGain)
                {
                    // The public funnel checks mainlobe range/MDS before aperture. Mirror that
                    // attribution here so diagnostic stats stay identical to FilterTargets.
                    double mainlobeFreeSpaceW = RfMath.ComputeTwoWayReceivedPowerW(
                        radarTx.PeakPowerW,
                        radarTx.Antenna.MainlobeGainLin,
                        radarRx.Antenna.MainlobeGainLin,
                        wavelengthM,
                        rcsM2,
                        slantRangeM,
                        combinedSysLoss);
                    if (mainlobeFreeSpaceW < radarRx.MinDetectableSignalW)
                    {
                        culledRangeHorizon++;
                        continue;
                    }

                    double avgAltM = 0.5 * (rxAltMsl + tgtAltMsl);
                    double atmLossTwoWay = RfMath.ComputeAtmosphericLossLin(slantRangeM, radarTx.CenterFrequencyHz, avgAltM, twoWay: true);
                    double maxRxPowerW = RfMath.ComputeTwoWayReceivedPowerW(
                        radarTx.PeakPowerW,
                        radarTx.Antenna.MainlobeGainLin,
                        radarRx.Antenna.MainlobeGainLin,
                        wavelengthM,
                        rcsM2,
                        slantRangeM,
                        combinedSysLoss * atmLossTwoWay * chaffTwoWayLossLin);
                    if (maxRxPowerW < radarRx.MinDetectableSignalW)
                    {
                        culledRangeHorizon++;
                        continue;
                    }

                    culledAperture++;
                    continue;
                }
                else
                {
                    // Off-boresight with sidelobe gain: test the cheap sidelobe upper bound before
                    // computing atmosphere. If it culls, attribute the rejection exactly as the
                    // public mainlobe-first funnel would have reported it.
                    double sidelobeFreeSpaceW = RfMath.ComputeTwoWayReceivedPowerW(
                        radarTx.PeakPowerW,
                        radarTx.Antenna.MainlobeGainLin,
                        radarRx.Antenna.SidelobeGainLin,
                        wavelengthM,
                        rcsM2,
                        slantRangeM,
                        combinedSysLoss);
                    if (sidelobeFreeSpaceW < radarRx.MinDetectableSignalW)
                    {
                        double mainlobeFreeSpaceW = RfMath.ComputeTwoWayReceivedPowerW(
                            radarTx.PeakPowerW,
                            radarTx.Antenna.MainlobeGainLin,
                            radarRx.Antenna.MainlobeGainLin,
                            wavelengthM,
                            rcsM2,
                            slantRangeM,
                            combinedSysLoss);
                        if (mainlobeFreeSpaceW < radarRx.MinDetectableSignalW)
                        {
                            culledRangeHorizon++;
                            continue;
                        }

                        double attributionAltM = 0.5 * (rxAltMsl + tgtAltMsl);
                        double attributionAtmLoss = RfMath.ComputeAtmosphericLossLin(slantRangeM, radarTx.CenterFrequencyHz, attributionAltM, twoWay: true);
                        double mainlobeExactW = RfMath.ComputeTwoWayReceivedPowerW(
                            radarTx.PeakPowerW,
                            radarTx.Antenna.MainlobeGainLin,
                            radarRx.Antenna.MainlobeGainLin,
                            wavelengthM,
                            rcsM2,
                            slantRangeM,
                            combinedSysLoss * attributionAtmLoss * chaffTwoWayLossLin);
                        if (mainlobeExactW < radarRx.MinDetectableSignalW)
                        {
                            culledRangeHorizon++;
                        }
                        else
                        {
                            culledAperture++;
                        }

                        continue;
                    }

                    double avgAltM = 0.5 * (rxAltMsl + tgtAltMsl);
                    double atmLossTwoWay = RfMath.ComputeAtmosphericLossLin(slantRangeM, radarTx.CenterFrequencyHz, avgAltM, twoWay: true);
                    totalLoss = combinedSysLoss * atmLossTwoWay * chaffTwoWayLossLin;
                    double sidelobeExactW = RfMath.ComputeTwoWayReceivedPowerW(
                        radarTx.PeakPowerW,
                        radarTx.Antenna.MainlobeGainLin,
                        radarRx.Antenna.SidelobeGainLin,
                        wavelengthM,
                        rcsM2,
                        slantRangeM,
                        totalLoss);
                    if (sidelobeExactW < radarRx.MinDetectableSignalW)
                    {
                        // Sidelobe upper bound passed, so the mainlobe upper bound also passed.
                        // Public attribution is range if the mainlobe exact check would have failed.
                        double mainlobeExactW = RfMath.ComputeTwoWayReceivedPowerW(
                            radarTx.PeakPowerW,
                            radarTx.Antenna.MainlobeGainLin,
                            radarRx.Antenna.MainlobeGainLin,
                            wavelengthM,
                            rcsM2,
                            slantRangeM,
                            totalLoss);
                        if (mainlobeExactW < radarRx.MinDetectableSignalW)
                        {
                            culledRangeHorizon++;
                        }
                        else
                        {
                            culledAperture++;
                        }

                        continue;
                    }
                }
            }
            else
            {
                double freeSpaceRxPowerW = RfMath.ComputeTwoWayReceivedPowerW(
                    radarTx.PeakPowerW,
                    radarTx.Antenna.MainlobeGainLin,
                    radarRx.Antenna.MainlobeGainLin,
                    wavelengthM,
                    rcsM2,
                    slantRangeM,
                    combinedSysLoss);
                if (freeSpaceRxPowerW < radarRx.MinDetectableSignalW)
                {
                    culledRangeHorizon++;
                    continue;
                }

                double avgAltM = 0.5 * (rxAltMsl + tgtAltMsl);
                double atmLossTwoWay = RfMath.ComputeAtmosphericLossLin(slantRangeM, radarTx.CenterFrequencyHz, avgAltM, twoWay: true);
                totalLoss = combinedSysLoss * atmLossTwoWay * chaffTwoWayLossLin;

                double maxRxPowerW = RfMath.ComputeTwoWayReceivedPowerW(
                    radarTx.PeakPowerW,
                    radarTx.Antenna.MainlobeGainLin,
                    radarRx.Antenna.MainlobeGainLin,
                    wavelengthM,
                    rcsM2,
                    slantRangeM,
                    totalLoss);

                if (maxRxPowerW < radarRx.MinDetectableSignalW)
                {
                    culledRangeHorizon++;
                    continue;
                }

                // Step 3: Aperture / FOV dot product + absolute sidelobe gain check.
                if (!fullSphere)
                {
                    Vec3d radarToTarget = new Vec3d(-targetToRadarWorld.X, -targetToRadarWorld.Y, -targetToRadarWorld.Z);
                    double dot = (radarToTarget.X * boresight.X) + (radarToTarget.Y * boresight.Y) + (radarToTarget.Z * boresight.Z);
                    if (dot < cosHalfBeam)
                    {
                        if (!hasSidelobeGain)
                        {
                            culledAperture++;
                            continue;
                        }

                        double sidelobeRxPowerW = RfMath.ComputeTwoWayReceivedPowerW(
                            radarTx.PeakPowerW,
                            radarTx.Antenna.MainlobeGainLin,
                            radarRx.Antenna.SidelobeGainLin,
                            wavelengthM,
                            rcsM2,
                            slantRangeM,
                            totalLoss);
                        if (sidelobeRxPowerW < radarRx.MinDetectableSignalW)
                        {
                            culledAperture++;
                            continue;
                        }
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

            if (survivingRcsM2.Length > 0)
            {
                survivingRcsM2[count] = rcsM2;
                survivingTotalLoss[count] = totalLoss;
            }

            survivingIndices[count++] = i;
        }

        stats = new RfCullStats
        {
            TotalInput = targets.Length,
            CulledByBand = 0,
            CulledByRangeHorizonMds = culledRangeHorizon,
            CulledByAperture = culledAperture,
            CulledByTerrainLos = culledTerrain,
            Survived = count,
        };
        return count;
    }

    private static bool IntervalsOverlap(double centerHz, double bandwidthHz, double rxLowHz, double rxHighHz)
    {
        double halfBw = bandwidthHz * 0.5;
        return (centerHz + halfBw) >= rxLowHz && (centerHz - halfBw) <= rxHighHz;
    }

    internal static void ValidateEmissionList(ReadOnlySpan<RfEmission> emissions)
    {
        for (int i = 0; i < emissions.Length; i++)
        {
            ValidateEmission(in emissions[i], nameof(emissions));
        }
    }

    internal static void ValidateTargetList(ReadOnlySpan<RfTargetDescriptor> targets)
    {
        for (int i = 0; i < targets.Length; i++)
        {
            ValidateTarget(in targets[i]);
        }
    }

    private static void ValidateReceiver(
        in RfReceiverSpec receiver,
        Vec3d receiverPosM,
        Vec3d receiverBoresight,
        ITerrainService terrain,
        double originAltitudeM)
    {
        RequireFinite(receiverPosM, nameof(receiverPosM));
        RequireFiniteNonZero(receiverBoresight, nameof(receiverBoresight));
        ArgumentNullException.ThrowIfNull(terrain);

        if (!double.IsFinite(originAltitudeM))
        {
            throw new ArgumentOutOfRangeException(nameof(originAltitudeM));
        }

        if (!Enum.IsDefined(receiver.Role) ||
            !Enum.IsDefined(receiver.Coherence) ||
            !Enum.IsDefined(receiver.AngleTracker) ||
            !Enum.IsDefined(receiver.Steering) ||
            !double.IsFinite(receiver.CenterFrequencyHz) || receiver.CenterFrequencyHz <= 0.0 ||
            !double.IsFinite(receiver.BandwidthHz) || receiver.BandwidthHz < 1.0 ||
            !double.IsFinite(receiver.NoiseFigureLin) || receiver.NoiseFigureLin <= 0.0 ||
            !double.IsFinite(receiver.MinDetectableSignalW) || receiver.MinDetectableSignalW <= 0.0 ||
            !double.IsFinite(receiver.SystemLossLin) || receiver.SystemLossLin <= 0.0)
        {
            throw new ArgumentOutOfRangeException(nameof(receiver));
        }

        ValidateAntenna(receiver.Antenna, nameof(receiver));
    }

    private static void ValidateEmission(in RfEmission e, string paramName)
    {
        RequireFinite(e.PositionM, paramName);
        RequireFinite(e.VelocityMps, paramName);
        RequireFinite(e.BeamDirection, paramName);

        if (!Enum.IsDefined(e.WaveformKind) ||
            !Enum.IsDefined(e.Coherence) ||
            !Enum.IsDefined(e.PrfRegime) ||
            !double.IsFinite(e.CenterFrequencyHz) || e.CenterFrequencyHz <= 0.0 ||
            !double.IsFinite(e.BandwidthHz) || e.BandwidthHz < 0.0 ||
            !double.IsFinite(e.PrfHz) || e.PrfHz < 0.0 ||
            !double.IsFinite(e.PulseWidthS) || e.PulseWidthS < 0.0 ||
            !double.IsFinite(e.DwellS) || e.DwellS < 0.0 ||
            !double.IsFinite(e.PeakPowerW) || e.PeakPowerW < 0.0 ||
            !double.IsFinite(e.SystemLossLin) || e.SystemLossLin <= 0.0 ||
            !double.IsFinite(e.Deception.RangeOffsetM) ||
            !double.IsFinite(e.Deception.DopplerOffsetMps) ||
            !double.IsFinite(e.Deception.AmModDepth) || e.Deception.AmModDepth < 0.0 ||
            !double.IsFinite(e.Deception.CrossEyeGainRatio) || e.Deception.CrossEyeGainRatio < 0.0 ||
            !double.IsFinite(e.Deception.CrossEyePhaseRad))
        {
            throw new ArgumentOutOfRangeException(paramName);
        }

        ValidateAntenna(e.Antenna, paramName);
    }

    private static void ValidateTarget(in RfTargetDescriptor t)
    {
        RequireFinite(t.PositionM, nameof(t));
        RequireFinite(t.VelocityMps, nameof(t));

        Quatd q = t.BodyToWorld;
        if (!double.IsFinite(q.X) || !double.IsFinite(q.Y) || !double.IsFinite(q.Z) || !double.IsFinite(q.W))
        {
            throw new ArgumentOutOfRangeException(nameof(t));
        }

        double normSq = (q.X * q.X) + (q.Y * q.Y) + (q.Z * q.Z) + (q.W * q.W);
        if (!double.IsFinite(normSq) || Math.Abs(normSq - 1.0) > UnitQuatTolerance)
        {
            throw new ArgumentOutOfRangeException(nameof(t));
        }

        if (!double.IsFinite(t.Rcs.NoseRcsM2) || t.Rcs.NoseRcsM2 <= 0.0 ||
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

    internal static void ValidateAntenna(RfAntennaPattern antenna, string paramName)
    {
        if (!double.IsFinite(antenna.MainlobeGainLin) || antenna.MainlobeGainLin <= 0.0 ||
            !double.IsFinite(antenna.HalfBeamwidthRad) ||
            antenna.HalfBeamwidthRad <= 0.0 || antenna.HalfBeamwidthRad > Math.PI ||
            !double.IsFinite(antenna.SidelobeGainLin) ||
            antenna.SidelobeGainLin < 0.0 ||
            antenna.SidelobeGainLin > antenna.MainlobeGainLin)
        {
            throw new ArgumentOutOfRangeException(paramName);
        }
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

    private static bool IsFinite(Vec3d v) =>
        double.IsFinite(v.X) && double.IsFinite(v.Y) && double.IsFinite(v.Z);

    private static void RequireFinite(Vec3d v, string name)
    {
        if (!IsFinite(v))
        {
            throw new ArgumentOutOfRangeException(name);
        }
    }

    private static void RequireFiniteNonZero(Vec3d v, string name)
    {
        RequireFinite(v, name);
        if ((v.X * v.X) + (v.Y * v.Y) + (v.Z * v.Z) <= 0.0)
        {
            throw new ArgumentOutOfRangeException(name);
        }
    }
}
