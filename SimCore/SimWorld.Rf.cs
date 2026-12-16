using System;
using System.IO;
using SimCore.Contracts;

namespace SimCore;

public sealed partial class SimWorld
{
    public const int MaxTracksPerSlot = 16;
    private const int MaxDwellsPerRadar = 16;

    private static readonly FrontEndConfig DefaultFrontEndConfig = new()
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

    private static readonly CcmConfig DefaultCcmConfig = new()
    {
        SlbGuardRatioLin = 4.0,
        SlcNullDepthLin = 0.01,
        LeadingEdgeRangeGateM = 75.0,
        RangeRateConsistencyTolMps = 40.0,
        ConicalScanAmSensitivityRad = 0.1,
        CrossEyeAngleScaleRad = 0.05,
        CrossEyePhaseAnomalyTolRad = 0.3,
    };

    private RadarDefinition?[]? slotRadars;
    private RadarCommand[]? slotRadarCommands;
    private ApertureState[]? slotApertureStates;
    private TrackSlot[]? slotTracks;
    private uint[]? slotNextTrackId;

    private RwrDefinition?[]? slotRwrs;
    private EwPodDefinition?[]? slotEwPods;
    private EwJammerState[]? slotJammerStates;

    private EntityHandle[]? ordnanceTrackOwners;
    private uint[]? ordnanceTrackIds;
    private bool[]? ordnanceUseActiveSeeker;

    private ITerrainService? rfTerrain;
    private string? rfTerrainPath;

    // Pre-allocated scratch / bus buffers (zero heap allocation per tick).
    private RfEmission[]? rfBusEmissions;
    private int rfBusCount;
    private int[]? rfEmittingSlots;
    private ScheduledDwell[]? rfEmittingDwells;
    private int[]? rfEmittingBusIndices;
    private int rfEmittingRadarCount;

    private RfEmission[]? rfFilteredEmissions;
    private RfEmission[]? rfSurvivingEmissions;
    private int[]? rfSurvivingIndices;
    private RfTargetDescriptor[]? rfTargetPool;
    private RfTargetDescriptor[]? rfFilteredTargets;
    private ScheduledDwell[]? rfDwellScratch;
    private DwellRequest[]? rfDwellRequestScratch;
    private RfDetection[]? rfDetectionScratch;
    private CcmOutcome[]? rfCcmOutcomeScratch;

    private void AllocateRfPools(int entityCapacity)
    {
        slotRadars = new RadarDefinition?[entityCapacity];
        slotRadarCommands = new RadarCommand[entityCapacity];
        slotApertureStates = new ApertureState[entityCapacity];
        slotTracks = new TrackSlot[entityCapacity * MaxTracksPerSlot];
        slotNextTrackId = new uint[entityCapacity];
        for (int i = 0; i < entityCapacity; i++)
        {
            slotNextTrackId[i] = 1;
        }

        slotRwrs = new RwrDefinition?[entityCapacity];
        slotEwPods = new EwPodDefinition?[entityCapacity];
        slotJammerStates = new EwJammerState[entityCapacity];

        ordnanceTrackOwners = new EntityHandle[entityCapacity];
        ordnanceTrackIds = new uint[entityCapacity];
        ordnanceUseActiveSeeker = new bool[entityCapacity];

        rfTerrain = new PlanarTerrainService(
            new TerrainBounds(-1e9, -1e9, 1e9, 1e9), 0.0, 0.0, 0.0, SurfaceMaterialId.SoilDryFlat, 0.0);

        int busCap = Math.Max(16, entityCapacity * 4);
        rfBusEmissions = new RfEmission[busCap];
        rfEmittingSlots = new int[busCap];
        rfEmittingDwells = new ScheduledDwell[busCap];
        rfEmittingBusIndices = new int[busCap];

        rfFilteredEmissions = new RfEmission[busCap];
        rfSurvivingEmissions = new RfEmission[busCap];
        rfSurvivingIndices = new int[busCap];
        rfTargetPool = new RfTargetDescriptor[entityCapacity];
        rfFilteredTargets = new RfTargetDescriptor[entityCapacity];
        rfDwellScratch = new ScheduledDwell[MaxDwellsPerRadar];
        rfDwellRequestScratch = new DwellRequest[1];
        rfDetectionScratch = new RfDetection[Math.Max(busCap, entityCapacity)];
        rfCcmOutcomeScratch = new CcmOutcome[Math.Max(busCap, entityCapacity)];
    }

    public void SetMultiBodyTerrain(SimDefSet assets, string terrainKey)
    {
        EnsureMultiBody();
        ArgumentNullException.ThrowIfNull(assets);
        string key = SimDef.NormalizePackPath(terrainKey);
        if (!assets.Terrains.TryGetValue(key, out PlanarTerrainService? planar))
        {
            throw new ArgumentException("Unknown terrain config key.", nameof(terrainKey));
        }

        rfTerrain = planar;
        rfTerrainPath = key;
    }

    public void SetMultiBodyTerrain(ITerrainService terrain)
    {
        EnsureMultiBody();
        ArgumentNullException.ThrowIfNull(terrain);
        rfTerrain = terrain;
        rfTerrainPath = null;
    }

    public void SetRadarCommand(EntityHandle handle, in RadarCommand command)
    {
        EnsureMultiBody();
        if (!Entities.IsAlive(handle) || slotRadars![handle.Index] is null)
        {
            throw new ArgumentException("Handle does not reference a live entity with a mounted radar.", nameof(handle));
        }

        if (!Enum.IsDefined(command.Mode) ||
            !double.IsFinite(command.AzimuthCenterRad) ||
            !double.IsFinite(command.ElevationTiltRad) ||
            !double.IsFinite(command.AzimuthHalfWidthRad) || command.AzimuthHalfWidthRad < 0.0)
        {
            throw new ArgumentOutOfRangeException(nameof(command));
        }

        slotRadarCommands![handle.Index] = command;
    }

    public void BindOrdnanceToLauncherTrack(EntityHandle ordnanceHandle, EntityHandle launcherHandle, uint trackId)
    {
        EnsureMultiBody();
        if (!Entities.IsAlive(ordnanceHandle) || slotKind![ordnanceHandle.Index] != SimEntityKind.Ordnance ||
            ordnanceSetups![ordnanceHandle.Index]?.Definition.Guidance is null)
        {
            throw new ArgumentException("Handle does not reference a live guided ordnance.", nameof(ordnanceHandle));
        }

        if (!Entities.IsAlive(launcherHandle) || slotRadars![launcherHandle.Index] is null)
        {
            throw new ArgumentException("Launcher handle does not reference a live entity with a radar.", nameof(launcherHandle));
        }

        ordnanceTrackOwners![ordnanceHandle.Index] = launcherHandle;
        ordnanceTrackIds![ordnanceHandle.Index] = trackId;
    }

    public void SetOrdnanceActiveSeeker(EntityHandle ordnanceHandle, bool active)
    {
        EnsureMultiBody();
        if (!Entities.IsAlive(ordnanceHandle) || slotKind![ordnanceHandle.Index] != SimEntityKind.Ordnance ||
            ordnanceSetups![ordnanceHandle.Index]?.Definition.Guidance is null)
        {
            throw new ArgumentException("Handle does not reference a live guided ordnance.", nameof(ordnanceHandle));
        }

        if (active && slotRadars![ordnanceHandle.Index] is null)
        {
            throw new ArgumentException("Ordnance does not have an onboard radar mounted.", nameof(ordnanceHandle));
        }

        ordnanceUseActiveSeeker![ordnanceHandle.Index] = active;
    }

    public bool TryGetJammerState(EntityHandle handle, out EwJammerState stateOut)
    {
        if (isMultiBody && Entities.IsAlive(handle) && slotEwPods![handle.Index] is not null)
        {
            stateOut = slotJammerStates![handle.Index];
            return true;
        }

        stateOut = default;
        return false;
    }

    public bool TryGetRadarTrackEstimate(EntityHandle radarOwner, uint trackId, double queryTimeS, out OrdnanceTrackEstimate estimate)
    {
        if (isMultiBody && Entities.IsAlive(radarOwner) && slotRadars![radarOwner.Index] is { } radarDef)
        {
            int trackBase = (int)radarOwner.Index * MaxTracksPerSlot;
            TrackerConfig trackerCfg = radarDef.Tracker;
            estimate = TrackerAndFusion.QueryOrdnanceTrackEstimate(
                slotTracks.AsSpan(trackBase, MaxTracksPerSlot),
                trackId,
                queryTimeS,
                in trackerCfg);
            return estimate.Valid;
        }

        estimate = default;
        return false;
    }

    public int GetActiveRadarTracks(EntityHandle radarOwner, Span<TrackSlot> destination)
    {
        EnsureMultiBody();
        if (!Entities.IsAlive(radarOwner) || slotRadars![radarOwner.Index] is null)
        {
            return 0;
        }

        int trackBase = (int)radarOwner.Index * MaxTracksPerSlot;
        int written = 0;
        for (int i = 0; i < MaxTracksPerSlot && written < destination.Length; i++)
        {
            if (slotTracks![trackBase + i].State != TrackLifecycleState.Dropped)
            {
                destination[written++] = slotTracks[trackBase + i];
            }
        }

        return written;
    }

    private static void ResolveMounts(
        SimDefSet assets,
        System.Collections.Generic.IReadOnlyList<SensorMountSpec> mounts,
        out RadarDefinition? radar,
        out RwrDefinition? rwr,
        out EwPodDefinition? ewPod)
    {
        radar = null;
        rwr = null;
        ewPod = null;
        for (int i = 0; i < mounts.Count; i++)
        {
            SensorMountSpec m = mounts[i];
            string path = SimDef.NormalizePackPath(m.AssetPath);
            switch (m.Kind)
            {
                case SensorMountKind.Radar:
                    if (!assets.Radars.TryGetValue(path, out RadarDefinition? r))
                    {
                        throw new ArgumentException("Mounted radar asset not found in SimDefSet.", nameof(assets));
                    }

                    radar = r;
                    break;
                case SensorMountKind.Rwr:
                    if (!assets.Rwrs.TryGetValue(path, out RwrDefinition? rwrDef))
                    {
                        throw new ArgumentException("Mounted RWR asset not found in SimDefSet.", nameof(assets));
                    }

                    rwr = rwrDef;
                    break;
                case SensorMountKind.EwPod:
                    if (!assets.EwPods.TryGetValue(path, out EwPodDefinition? ewDef))
                    {
                        throw new ArgumentException("Mounted EW pod asset not found in SimDefSet.", nameof(assets));
                    }

                    ewPod = ewDef;
                    break;
            }
        }
    }

    private bool TryGetSlotKinematics(int slot, out Vec3d posM, out Vec3d velMps, out Quatd bodyToWorld)
    {
        switch (slotKind![slot])
        {
            case SimEntityKind.Airframe:
                if ((airframeKills![slot] & SubsystemKills.AirframeDestroyed) != 0)
                {
                    posM = default;
                    velMps = default;
                    bodyToWorld = default;
                    return false;
                }

                posM = airframeStates![slot].PositionM;
                velMps = airframeStates[slot].VelocityMps;
                bodyToWorld = airframeStates[slot].BodyToWorld;
                return true;

            case SimEntityKind.Ordnance:
                posM = ordnanceStates![slot].PositionM;
                velMps = ordnanceStates[slot].VelocityMps;
                bodyToWorld = ordnanceStates[slot].BodyToWorld;
                return true;

            default:
                posM = default;
                velMps = default;
                bodyToWorld = default;
                return false;
        }
    }

    private void PublishMultiBodySignalBuses()
    {
        rfBusCount = 0;
        rfEmittingRadarCount = 0;
        int capacity = Entities.Generations.Length;
        double simTimeS = Tick * Dt;

        // Barrier 1: Radar ApertureScheduler + WaveformEmitter -> shared RfEmission bus.
        for (int i = 0; i < capacity; i++)
        {
            if (!Entities.Occupied[i] || pendingDespawn![i] || slotRadars![i] is not { } radar)
            {
                continue;
            }

            RadarCommand cmd = slotRadarCommands![i];
            if (!cmd.PowerOn || !TryGetSlotKinematics(i, out Vec3d posM, out Vec3d velMps, out Quatd bodyToWorld))
            {
                continue;
            }

            ApertureConfig apertureCfg = radar.Aperture;
            WaveformConfig waveformCfg = radar.Waveform;
            TrackerConfig trackerCfg = radar.Tracker;

            EntityHandle selfHandle = EntityHandle.Create((uint)i, Entities.Generations[i]);
            int reqCount = 0;
            if (cmd.DesignatedTrackId != 0)
            {
                int trackBase = i * MaxTracksPerSlot;
                OrdnanceTrackEstimate est = TrackerAndFusion.QueryOrdnanceTrackEstimate(
                    slotTracks.AsSpan(trackBase, MaxTracksPerSlot),
                    cmd.DesignatedTrackId,
                    simTimeS,
                    in trackerCfg);
                if (est.Valid)
                {
                    rfDwellRequestScratch![0] = new DwellRequest
                    {
                        Target = cmd.DesignatedTargetHint,
                        TargetPosM = est.PositionM,
                        RequestedMode = cmd.Mode,
                        Priority = 255,
                        DesiredRateHz = apertureCfg.TerminalSttRateHz,
                        IsActiveTerminalSeeker = slotKind![i] == SimEntityKind.Ordnance,
                    };
                    reqCount = 1;
                }
            }
            else if (cmd.Mode is RfRadarMode.Stt or RfRadarMode.Sam)
            {
                double cosEl = Math.Cos(cmd.ElevationTiltRad);
                Vec3d localDir = new(cosEl * Math.Cos(cmd.AzimuthCenterRad), cosEl * Math.Sin(cmd.AzimuthCenterRad), Math.Sin(cmd.ElevationTiltRad));
                Vec3d worldDir = FrameRotation.Rotate(bodyToWorld, localDir);
                rfDwellRequestScratch![0] = new DwellRequest
                {
                    Target = cmd.DesignatedTargetHint,
                    TargetPosM = new Vec3d(posM.X + (worldDir.X * 10_000.0), posM.Y + (worldDir.Y * 10_000.0), posM.Z + (worldDir.Z * 10_000.0)),
                    RequestedMode = cmd.Mode,
                    Priority = 255,
                    DesiredRateHz = apertureCfg.TerminalSttRateHz,
                    IsActiveTerminalSeeker = slotKind![i] == SimEntityKind.Ordnance,
                };
                reqCount = 1;
            }

            int dwellCount = ApertureScheduler.Step(
                in apertureCfg,
                ref slotApertureStates![i],
                rfDwellRequestScratch.AsSpan(0, reqCount),
                posM,
                bodyToWorld,
                Dt,
                rfDwellScratch!);

            for (int d = 0; d < dwellCount; d++)
            {
                if (rfBusCount >= rfBusEmissions!.Length)
                {
                    break;
                }

                WaveformEmitter.Emit(
                    in apertureCfg,
                    in waveformCfg,
                    in rfDwellScratch![d],
                    selfHandle,
                    posM,
                    velMps,
                    out rfBusEmissions[rfBusCount]);

                rfEmittingSlots![rfEmittingRadarCount] = i;
                rfEmittingDwells![rfEmittingRadarCount] = rfDwellScratch[d];
                rfEmittingBusIndices![rfEmittingRadarCount] = rfBusCount;
                rfEmittingRadarCount++;
                rfBusCount++;
            }
        }

        // Barrier 2: Active EW pods emit from current EwJammerState (1-tick causal delay from prior intercepts).
        for (int i = 0; i < capacity; i++)
        {
            if (!Entities.Occupied[i] || pendingDespawn![i] || slotEwPods![i] is not { } ewPod)
            {
                continue;
            }

            if (!TryGetSlotKinematics(i, out Vec3d posM, out Vec3d velMps, out _))
            {
                continue;
            }

            EntityHandle selfHandle = EntityHandle.Create((uint)i, Entities.Generations[i]);
            if (rfBusCount < rfBusEmissions!.Length &&
                EwJammerKernel.TryBuildEmission(in ewPod, in slotJammerStates![i], selfHandle, posM, velMps, Dt, out RfEmission jamEmission))
            {
                rfBusEmissions[rfBusCount++] = jamEmission;
            }
        }
    }

    private void StepMultiBodySensorsAndTrackers()
    {
        int capacity = Entities.Generations.Length;
        double simTimeS = Tick * Dt;
        ReadOnlySpan<RfEmission> busSpan = rfBusEmissions.AsSpan(0, rfBusCount);

        // Barrier 3: RWR / EW Pod receivers intercept bus (excluding self) and advance EwJammerState.
        for (int i = 0; i < capacity; i++)
        {
            if (!Entities.Occupied[i] || pendingDespawn![i])
            {
                continue;
            }

            RwrDefinition? rwrDef = slotRwrs![i];
            EwPodDefinition? ewDef = slotEwPods![i];
            if (rwrDef is null && ewDef is null)
            {
                continue;
            }

            if (!TryGetSlotKinematics(i, out Vec3d posM, out _, out Quatd bodyToWorld))
            {
                continue;
            }

            EntityHandle selfHandle = EntityHandle.Create((uint)i, Entities.Generations[i]);
            Vec3d boresight = FrameRotation.Rotate(bodyToWorld, new Vec3d(1.0, 0.0, 0.0));
            int otherCount = CopyOtherEmissions(busSpan, selfHandle, rfFilteredEmissions!);

            if (ewDef is not null)
            {
                RfReceiverSpec ewRx = ewDef.Receiver;
                int survCount = RfCulling.FilterEmissions(
                    rfFilteredEmissions.AsSpan(0, otherCount),
                    in ewRx,
                    posM,
                    boresight,
                    rfTerrain!,
                    rfSurvivingIndices!,
                    out _);
                GatherSurvivingEmissions(rfFilteredEmissions!, rfSurvivingIndices.AsSpan(0, survCount), rfSurvivingEmissions!);
                int detCount = FrontEndReceiver.EvaluateRwrEsm(
                    rfSurvivingEmissions.AsSpan(0, survCount),
                    in ewRx,
                    in DefaultFrontEndConfig,
                    posM,
                    ref random[0],
                    rfDetectionScratch!);
                EwJammerKernel.Step(in ewDef, rfDetectionScratch.AsSpan(0, detCount), posM, Dt, ref slotJammerStates![i]);
            }
            else if (rwrDef is not null)
            {
                RfReceiverSpec rwrRx = rwrDef.Receiver;
                int survCount = RfCulling.FilterEmissions(
                    rfFilteredEmissions.AsSpan(0, otherCount),
                    in rwrRx,
                    posM,
                    boresight,
                    rfTerrain!,
                    rfSurvivingIndices!,
                    out _);
                GatherSurvivingEmissions(rfFilteredEmissions!, rfSurvivingIndices.AsSpan(0, survCount), rfSurvivingEmissions!);
                _ = FrontEndReceiver.EvaluateRwrEsm(
                    rfSurvivingEmissions.AsSpan(0, survCount),
                    in rwrRx,
                    in DefaultFrontEndConfig,
                    posM,
                    ref random[0],
                    rfDetectionScratch!);
            }
        }

        // Barrier 4: Emitting radars cull, receive, arbitrate ECCM, and step TrackerAndFusion.
        // Inactive/silent radars still step TrackerAndFusion with empty outcomes to coast/drop tracks.
        for (int i = 0; i < capacity; i++)
        {
            if (!Entities.Occupied[i] || pendingDespawn![i] || slotRadars![i] is not { } radar)
            {
                continue;
            }

            if (!TryGetSlotKinematics(i, out Vec3d posM, out Vec3d velMps, out Quatd bodyToWorld))
            {
                continue;
            }

            int trackBase = i * MaxTracksPerSlot;
            Span<TrackSlot> tracks = slotTracks.AsSpan(trackBase, MaxTracksPerSlot);
            RfReceiverSpec radarRx = radar.Receiver;
            TrackerConfig trackerCfg = radar.Tracker;
            bool emittedThisTick = false;

            for (int r = 0; r < rfEmittingRadarCount; r++)
            {
                if (rfEmittingSlots![r] != i)
                {
                    continue;
                }

                emittedThisTick = true;
                EntityHandle selfHandle = EntityHandle.Create((uint)i, Entities.Generations[i]);
                ref readonly ScheduledDwell dwell = ref rfEmittingDwells![r];
                ref readonly RfEmission radarTx = ref rfBusEmissions![rfEmittingBusIndices![r]];

                int targetCount = BuildRadarTargetDescriptors(i, selfHandle, rfTargetPool!);
                int survTargetCount = RfCulling.FilterTargets(
                    rfTargetPool.AsSpan(0, targetCount),
                    in radarTx,
                    in radarRx,
                    posM,
                    dwell.BeamDirectionWorld,
                    rfTerrain!,
                    rfSurvivingIndices!,
                    out _);
                for (int k = 0; k < survTargetCount; k++)
                {
                    rfFilteredTargets![k] = rfTargetPool![rfSurvivingIndices![k]];
                }

                int otherEmissionCount = CopyOtherEmissions(busSpan, selfHandle, rfFilteredEmissions!);
                int survEmissionCount = RfCulling.FilterEmissions(
                    rfFilteredEmissions.AsSpan(0, otherEmissionCount),
                    in radarRx,
                    posM,
                    dwell.BeamDirectionWorld,
                    rfTerrain!,
                    rfSurvivingIndices!,
                    out _);
                GatherSurvivingEmissions(rfFilteredEmissions!, rfSurvivingIndices.AsSpan(0, survEmissionCount), rfSurvivingEmissions!);

                Vec3d bodyForward = FrameRotation.Rotate(bodyToWorld, new Vec3d(1.0, 0.0, 0.0));
                double cosScan = Math.Clamp(
                    (bodyForward.X * dwell.BeamDirectionWorld.X) +
                    (bodyForward.Y * dwell.BeamDirectionWorld.Y) +
                    (bodyForward.Z * dwell.BeamDirectionWorld.Z),
                    -1.0, 1.0);
                double scanAngleRad = Math.Acos(cosScan);

                int detCount = FrontEndReceiver.EvaluateRadarTargets(
                    rfFilteredTargets.AsSpan(0, survTargetCount),
                    rfSurvivingEmissions.AsSpan(0, survEmissionCount),
                    in radarTx,
                    in radarRx,
                    in DefaultFrontEndConfig,
                    posM,
                    velMps,
                    dwell.BeamDirectionWorld,
                    scanAngleRad,
                    dwell.Mode,
                    ref random[0],
                    rfDetectionScratch!);

                double expectedRangeRate = ResolveExpectedTrackRangeRate(tracks, slotRadarCommands![i].DesignatedTrackId, posM, velMps, simTimeS, in trackerCfg);
                int outCount = CounterCountermeasureGate.Evaluate(
                    rfDetectionScratch.AsSpan(0, detCount),
                    in radarRx,
                    in DefaultCcmConfig,
                    expectedRangeRate,
                    0.0,
                    rfCcmOutcomeScratch!);

                TrackerAndFusion.Step(
                    tracks,
                    rfCcmOutcomeScratch.AsSpan(0, outCount),
                    simTimeS,
                    posM,
                    velMps,
                    radarRx.CenterFrequencyHz,
                    in trackerCfg,
                    ref slotNextTrackId![i]);
            }

            if (!emittedThisTick)
            {
                TrackerAndFusion.Step(
                    tracks,
                    ReadOnlySpan<CcmOutcome>.Empty,
                    simTimeS,
                    posM,
                    velMps,
                    radarRx.CenterFrequencyHz,
                    in trackerCfg,
                    ref slotNextTrackId![i]);
            }
        }

        // Barrier 5: Update guided ordnance tracks strictly via TrackerAndFusion.QueryOrdnanceTrackEstimate.
        for (int w = 0; w < capacity; w++)
        {
            if (!Entities.Occupied[w] || pendingDespawn![w] || slotKind![w] != SimEntityKind.Ordnance ||
                ordnanceSetups![w]?.Definition.Guidance is null)
            {
                continue;
            }

            EntityHandle sourceOwner = ordnanceUseActiveSeeker![w]
                ? EntityHandle.Create((uint)w, Entities.Generations[w])
                : ordnanceTrackOwners![w];
            uint trackId = ordnanceTrackIds![w];
            if (trackId == 0 || !Entities.IsAlive(sourceOwner) || slotRadars![sourceOwner.Index] is not { } sourceRadar)
            {
                continue;
            }

            int trackBase = (int)sourceOwner.Index * MaxTracksPerSlot;
            TrackerConfig sourceTracker = sourceRadar.Tracker;
            ordnanceTracks![w] = TrackerAndFusion.QueryOrdnanceTrackEstimate(
                slotTracks.AsSpan(trackBase, MaxTracksPerSlot),
                trackId,
                simTimeS,
                in sourceTracker);
        }
    }

    private int BuildRadarTargetDescriptors(int radarSlot, EntityHandle selfHandle, RfTargetDescriptor[] dest)
    {
        int capacity = Entities.Generations.Length;
        int count = 0;
        for (int t = 0; t < capacity; t++)
        {
            if (!Entities.Occupied[t] || pendingDespawn![t] || t == radarSlot)
            {
                continue;
            }

            EntityHandle tHandle = EntityHandle.Create((uint)t, Entities.Generations[t]);
            switch (slotKind![t])
            {
                case SimEntityKind.Airframe:
                    if ((airframeKills![t] & SubsystemKills.AirframeDestroyed) != 0)
                    {
                        continue;
                    }

                    AirframeDefinition afDef = airframeSetups![t]!.Definition;
                    dest[count++] = new RfTargetDescriptor
                    {
                        Target = tHandle,
                        PositionM = airframeStates![t].PositionM,
                        VelocityMps = airframeStates[t].VelocityMps,
                        BodyToWorld = airframeStates[t].BodyToWorld,
                        Rcs = afDef.Rcs ?? new RcsProfile { NoseRcsM2 = 1.0, BeamRcsM2 = 5.0, TailRcsM2 = 2.0 },
                        PhysicalLengthM = 15.0,
                        SwerlingCase = 1,
                    };
                    break;

                case SimEntityKind.Ballistic:
                    BallisticDefinition balDef = ballisticSetups![t]!.Definition;
                    BallisticState bs = ballisticStates![t];
                    if (balDef.Kind == BallisticKind.Chaff && bs.Active && balDef.PeakRcsM2 is { } peakRcs && bs.Intensity > 0.0)
                    {
                        double rcs = peakRcs * bs.Intensity;
                        dest[count++] = new RfTargetDescriptor
                        {
                            Target = tHandle,
                            PositionM = bs.PositionM,
                            VelocityMps = bs.VelocityMps,
                            BodyToWorld = new Quatd(0.0, 0.0, 0.0, 1.0),
                            Rcs = new RcsProfile { NoseRcsM2 = rcs, BeamRcsM2 = rcs, TailRcsM2 = rcs },
                            PhysicalLengthM = balDef.CaliberM,
                            SwerlingCase = 1,
                        };
                    }

                    break;
            }
        }

        return count;
    }

    private static int CopyOtherEmissions(ReadOnlySpan<RfEmission> bus, EntityHandle selfHandle, RfEmission[] dest)
    {
        int count = 0;
        for (int i = 0; i < bus.Length; i++)
        {
            if (bus[i].Emitter != selfHandle)
            {
                dest[count++] = bus[i];
            }
        }

        return count;
    }

    private static void GatherSurvivingEmissions(RfEmission[] source, ReadOnlySpan<int> indices, RfEmission[] dest)
    {
        for (int i = 0; i < indices.Length; i++)
        {
            dest[i] = source[indices[i]];
        }
    }

    private static double ResolveExpectedTrackRangeRate(
        ReadOnlySpan<TrackSlot> tracks,
        uint trackId,
        Vec3d radarPosM,
        Vec3d radarVelMps,
        double simTimeS,
        in TrackerConfig cfg)
    {
        if (trackId == 0)
        {
            return 0.0;
        }

        OrdnanceTrackEstimate est = TrackerAndFusion.QueryOrdnanceTrackEstimate(tracks, trackId, simTimeS, in cfg);
        if (!est.Valid)
        {
            return 0.0;
        }

        Vec3d los = new(est.PositionM.X - radarPosM.X, est.PositionM.Y - radarPosM.Y, est.PositionM.Z - radarPosM.Z);
        double dist = Math.Sqrt((los.X * los.X) + (los.Y * los.Y) + (los.Z * los.Z));
        if (dist <= 1e-6)
        {
            return 0.0;
        }

        Vec3d relVel = new(est.VelocityMps.X - radarVelMps.X, est.VelocityMps.Y - radarVelMps.Y, est.VelocityMps.Z - radarVelMps.Z);
        return ((los.X * relVel.X) + (los.Y * relVel.Y) + (los.Z * relVel.Z)) / dist;
    }

    private void ClearRfSlot(uint idx)
    {
        slotRadars![idx] = null;
        slotRadarCommands![idx] = default;
        slotApertureStates![idx] = default;
        Array.Clear(slotTracks!, (int)idx * MaxTracksPerSlot, MaxTracksPerSlot);
        slotNextTrackId![idx] = 1;

        slotRwrs![idx] = null;
        slotEwPods![idx] = null;
        slotJammerStates![idx] = default;

        ordnanceTrackOwners![idx] = default;
        ordnanceTrackIds![idx] = 0;
        ordnanceUseActiveSeeker![idx] = false;
    }

    private void CopyRfTo(SimWorld destination)
    {
        slotRadars!.CopyTo(destination.slotRadars!, 0);
        slotRadarCommands!.CopyTo(destination.slotRadarCommands!, 0);
        slotApertureStates!.CopyTo(destination.slotApertureStates!, 0);
        slotTracks!.CopyTo(destination.slotTracks!, 0);
        slotNextTrackId!.CopyTo(destination.slotNextTrackId!, 0);

        slotRwrs!.CopyTo(destination.slotRwrs!, 0);
        slotEwPods!.CopyTo(destination.slotEwPods!, 0);
        slotJammerStates!.CopyTo(destination.slotJammerStates!, 0);

        ordnanceTrackOwners!.CopyTo(destination.ordnanceTrackOwners!, 0);
        ordnanceTrackIds!.CopyTo(destination.ordnanceTrackIds!, 0);
        ordnanceUseActiveSeeker!.CopyTo(destination.ordnanceUseActiveSeeker!, 0);

        destination.rfTerrain = rfTerrain;
        destination.rfTerrainPath = rfTerrainPath;
    }

    private static void WriteRfHash(in SimWorld world, int slot, BinaryWriter writer)
    {
        writer.Write(world.slotRadars![slot] is not null);
        if (world.slotRadars[slot] is not null)
        {
            RadarCommand cmd = world.slotRadarCommands![slot];
            writer.Write(cmd.PowerOn);
            writer.Write((byte)cmd.Mode);
            writer.Write(cmd.AzimuthCenterRad);
            writer.Write(cmd.ElevationTiltRad);
            writer.Write(cmd.AzimuthHalfWidthRad);
            writer.Write(cmd.DesignatedTrackId);
            writer.Write(cmd.DesignatedTargetHint.Raw);

            ApertureState ap = world.slotApertureStates![slot];
            writer.Write(ap.AzimuthLocalRad);
            writer.Write(ap.ElevationLocalRad);
            writer.Write(ap.CurrentBar);
            writer.Write(ap.AzScanDir);
            writer.Write(ap.SearchAccumS);
            writer.Write(ap.TrackAccumS);
            writer.Write(ap.SttAccumS);
            writer.Write(ap.BudgetWindowS);
            writer.Write(ap.UsedDwellSInWindow);
            writer.Write(ap.PrfScheduleStep);
            writer.Write(world.slotNextTrackId![slot]);

            int trackBase = slot * MaxTracksPerSlot;
            for (int t = 0; t < MaxTracksPerSlot; t++)
            {
                ref readonly TrackSlot trk = ref world.slotTracks![trackBase + t];
                writer.Write((byte)trk.State);
                if (trk.State == TrackLifecycleState.Dropped)
                {
                    continue;
                }

                writer.Write(trk.TrackId);
                writer.Write(trk.LastTargetHint.Raw);
                writer.Write(trk.LastUpdateTimeS);
                writer.Write(trk.LastDetectionTimeS);
                writer.Write(trk.HitHistoryMask);
                writer.Write(trk.HitCount);
                writer.Write(trk.WindowCount);
                writer.Write(trk.IsAngleOnly);
                writer.Write((byte)trk.Nctr);
                writer.Write(trk.LastAzRad);
                writer.Write(trk.LastElRad);
                writer.Write(trk.LastRangeRateMps);
                writer.Write(trk.ModeProbCv);
                writer.Write(trk.ModeProbCa);
                for (int k = 0; k < 9; k++)
                {
                    writer.Write(trk.CvState.X[k]);
                    writer.Write(trk.CaState.X[k]);
                }

                for (int k = 0; k < 81; k++)
                {
                    writer.Write(trk.CvState.P[k]);
                    writer.Write(trk.CaState.P[k]);
                }
            }
        }

        writer.Write(world.slotRwrs![slot] is not null);
        writer.Write(world.slotEwPods![slot] is not null);
        if (world.slotEwPods[slot] is not null)
        {
            EwJammerState js = world.slotJammerStates![slot];
            writer.Write((byte)js.Phase);
            writer.Write(js.PhaseElapsedS);
            writer.Write(js.TimeSinceInterceptS);
            writer.Write((ushort)js.LatchedBand);
            writer.Write(js.LatchedCenterFreqHz);
            writer.Write(js.LatchedBandwidthHz);
            writer.Write(js.LatchedEmitter.Raw);
            WriteVector(writer, js.LatchedThreatDirWorld);
            writer.Write(js.ActiveDeception.RangeOffsetM);
            writer.Write(js.ActiveDeception.DopplerOffsetMps);
            writer.Write(js.ActiveDeception.AmModDepth);
            writer.Write(js.ActiveDeception.CrossEyeGainRatio);
            writer.Write(js.ActiveDeception.CrossEyePhaseRad);
        }

        if (world.slotKind![slot] == SimEntityKind.Ordnance)
        {
            writer.Write(world.ordnanceTrackOwners![slot].Raw);
            writer.Write(world.ordnanceTrackIds![slot]);
            writer.Write(world.ordnanceUseActiveSeeker![slot]);
        }
    }

#if SIM_INVARIANTS
    private void CheckRfInvariants(int slot)
    {
        if (slotRadars![slot] is not null)
        {
            RadarCommand cmd = slotRadarCommands![slot];
            if (!Enum.IsDefined(cmd.Mode) ||
                !double.IsFinite(cmd.AzimuthCenterRad) ||
                !double.IsFinite(cmd.ElevationTiltRad) ||
                !double.IsFinite(cmd.AzimuthHalfWidthRad) || cmd.AzimuthHalfWidthRad < 0.0)
            {
                throw new InvalidOperationException("Invalid SoA RadarCommand.");
            }

            ApertureState ap = slotApertureStates![slot];
            if (!double.IsFinite(ap.AzimuthLocalRad) || !double.IsFinite(ap.ElevationLocalRad) ||
                !double.IsFinite(ap.SearchAccumS) || !double.IsFinite(ap.TrackAccumS) ||
                !double.IsFinite(ap.SttAccumS) || !double.IsFinite(ap.BudgetWindowS) ||
                !double.IsFinite(ap.UsedDwellSInWindow))
            {
                throw new InvalidOperationException("Invalid SoA ApertureState.");
            }

            int trackBase = slot * MaxTracksPerSlot;
            for (int t = 0; t < MaxTracksPerSlot; t++)
            {
                ref readonly TrackSlot trk = ref slotTracks![trackBase + t];
                if (trk.State != TrackLifecycleState.Dropped)
                {
                    TrackerAndFusion.AssertTrackInvariants(in trk);
                }
            }
        }

        if (slotEwPods![slot] is not null)
        {
            EwJammerState js = slotJammerStates![slot];
            if (!Enum.IsDefined(js.Phase) ||
                !double.IsFinite(js.PhaseElapsedS) || js.PhaseElapsedS < 0.0 ||
                !double.IsFinite(js.TimeSinceInterceptS) || js.TimeSinceInterceptS < 0.0 ||
                !double.IsFinite(js.LatchedCenterFreqHz) || !double.IsFinite(js.LatchedBandwidthHz) ||
                !double.IsFinite(js.ActiveDeception.RangeOffsetM) ||
                !double.IsFinite(js.ActiveDeception.DopplerOffsetMps) ||
                !double.IsFinite(js.ActiveDeception.AmModDepth) ||
                !double.IsFinite(js.ActiveDeception.CrossEyeGainRatio) ||
                !double.IsFinite(js.ActiveDeception.CrossEyePhaseRad))
            {
                throw new InvalidOperationException("Invalid SoA EwJammerState.");
            }

            RequireFiniteVec3(js.LatchedThreatDirWorld, "Nonfinite SoA jammer threat direction.");
        }
    }
#endif
}
