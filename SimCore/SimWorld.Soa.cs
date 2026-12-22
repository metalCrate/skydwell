using System;
using System.IO;
using SimCore.Contracts;

namespace SimCore;

public sealed partial class SimWorld
{
    private const uint MultiBodySchemaVersion = 18;
    private const uint MultiBodyDualRegimeSchemaVersion = 20;
    private const int MaxDispenseClouds = 16;

    private readonly bool isMultiBody;
    // Sticky for the world's lifetime: any dual-regime airframe spawn selects schema 20, including after despawn.
    private bool hasDualRegimeAirframe;
    private readonly SimEntityKind[]? slotKind;
    private readonly byte[]? slotFaction;
    private readonly Vec3d[]? slotPrevPosM;

    private readonly FlightSetup[]? airframeSetups;
    private readonly FlightState[]? airframeStates;
    private readonly Vec3d[]? airframePrevVelMps;
    private readonly PlayerInput[]? airframeInputs;
    private readonly SubsystemKills[]? airframeKills;

    private readonly OrdnanceSetup[]? ordnanceSetups;
    private readonly OrdnanceState[]? ordnancePrevStates;
    private readonly OrdnanceState[]? ordnanceStates;
    private readonly OrdnanceGuidanceState[]? ordnanceGuidanceStates;
    private readonly OrdnanceTrackEstimate[]? ordnanceTracks;
    private readonly SarhSeekerState[]? ordnanceSarhStates;
    private readonly IrSeekerState[]? ordnanceIrStates;
    private readonly IrSeekerDiagnostics[]? ordnanceIrDiagnostics;
    private readonly WarheadParameters[]? ordnanceWarheads;
    private readonly bool[]? ordnanceHasWarhead;
    private readonly EntityHandle[]? ordnanceOwners;

    private readonly BallisticSetup[]? ballisticSetups;
    private readonly BallisticState[]? ballisticStates;
    private readonly EntityHandle[]? ballisticOwners;

    private readonly DircmSpec?[]? dircmSpecs;
    private readonly SensorMountSpec[]? dircmMounts;
    private readonly DircmState[]? dircmStates;
    private readonly DircmBeam[]? dircmBeams;
    private readonly DircmDiagnostics[]? dircmDiagnostics;
    private readonly DircmCue[]? dircmCues;

    private readonly bool[]? pendingDespawn;
    private readonly CausalEvent[]? pendingEvents;
    private int pendingEventCount;
    private readonly PendingFailureReplay[]? pendingReplays;
    private int pendingReplayCount;

    private Stream? failureReplayStream;

    private struct PendingFailureReplay
    {
        public ulong Tick;
        public ulong RngStateHash;
        public WarheadParameters Warhead;
        public LethalityOutcome Outcome;
        public OrdnanceState WeaponBefore;
        public OrdnanceState WeaponAfter;
        public Vec3d TargetStartM;
        public Vec3d TargetEndM;
        public CausalEvent Event;
    }

    private SimWorld(double dt, ulong seed, int entityCapacity, int eventCapacity, ulong configSetHash, bool multiBody,
        int? trackPoolCapacity = null)
        : this(dt, seed, entityCapacity, eventCapacity, configSetHash, null, default, null, default)
    {
        isMultiBody = multiBody;
        if (multiBody)
        {
            int resolvedTrackPoolCapacity = ResolveTrackPoolCapacity(entityCapacity, trackPoolCapacity);
            slotKind = new SimEntityKind[entityCapacity];
            slotFaction = new byte[entityCapacity];
            slotPrevPosM = new Vec3d[entityCapacity];

            airframeSetups = new FlightSetup[entityCapacity];
            airframeStates = new FlightState[entityCapacity];
            airframePrevVelMps = new Vec3d[entityCapacity];
            airframeInputs = new PlayerInput[entityCapacity];
            airframeKills = new SubsystemKills[entityCapacity];

            ordnanceSetups = new OrdnanceSetup[entityCapacity];
            ordnancePrevStates = new OrdnanceState[entityCapacity];
            ordnanceStates = new OrdnanceState[entityCapacity];
            ordnanceGuidanceStates = new OrdnanceGuidanceState[entityCapacity];
            ordnanceTracks = new OrdnanceTrackEstimate[entityCapacity];
            ordnanceSarhStates = new SarhSeekerState[entityCapacity];
            ordnanceIrStates = new IrSeekerState[entityCapacity];
            ordnanceIrDiagnostics = new IrSeekerDiagnostics[entityCapacity];
            ordnanceWarheads = new WarheadParameters[entityCapacity];
            ordnanceHasWarhead = new bool[entityCapacity];
            ordnanceOwners = new EntityHandle[entityCapacity];

            ballisticSetups = new BallisticSetup[entityCapacity];
            ballisticStates = new BallisticState[entityCapacity];
            ballisticOwners = new EntityHandle[entityCapacity];

            dircmSpecs = new DircmSpec?[entityCapacity];
            dircmMounts = new SensorMountSpec[entityCapacity];
            dircmStates = new DircmState[entityCapacity];
            dircmBeams = new DircmBeam[entityCapacity];
            dircmDiagnostics = new DircmDiagnostics[entityCapacity];
            dircmCues = new DircmCue[entityCapacity];

            pendingDespawn = new bool[entityCapacity];
            pendingEvents = new CausalEvent[Math.Max(entityCapacity * 6, Math.Min(eventCapacity, 16384))];
            pendingReplays = new PendingFailureReplay[entityCapacity];

            AllocateRfPools(entityCapacity, resolvedTrackPoolCapacity);
            AllocateEoIrPools(entityCapacity);
            AllocateFusionPools(entityCapacity);
        }
    }

    public bool IsMultiBody => isMultiBody;

    public static SimWorld CreateMultiBody(double dt, ulong seed, int entityCapacity, int eventCapacity, ulong configSetHash,
        int? trackPoolCapacity = null) =>
        new(dt, seed, entityCapacity, eventCapacity, configSetHash, multiBody: true, trackPoolCapacity);

    public void SetFailureReplayStream(Stream? stream) => failureReplayStream = stream;

    public SimEntityKind GetEntityKind(EntityHandle handle) =>
        isMultiBody && Entities.IsAlive(handle) ? slotKind![handle.Index] : SimEntityKind.None;

    public EntityHandle SpawnAirframe(
        SimDefSet assets,
        string airframeKey,
        string atmosphereKey,
        string? terrainKey,
        in FlightState initial,
        byte faction = 0)
    {
        EnsureMultiBody();
        ArgumentNullException.ThrowIfNull(assets);
        string frameKey = SimDef.NormalizePackPath(airframeKey);
        string airKey = SimDef.NormalizePackPath(atmosphereKey);
        if (!assets.Airframes.TryGetValue(frameKey, out AirframeDefinition? airframe))
        {
            throw new ArgumentException("Unknown airframe config key.", nameof(airframeKey));
        }

        if (!assets.Atmospheres.TryGetValue(airKey, out AtmosphereService? atmosphere))
        {
            throw new ArgumentException("Unknown atmosphere config key.", nameof(atmosphereKey));
        }

        ITerrainService? terrain = null;
        string? groundKey = null;
        if (terrainKey is not null)
        {
            string normalizedGroundKey = SimDef.NormalizePackPath(terrainKey);
            if (!assets.Terrains.TryGetValue(normalizedGroundKey, out PlanarTerrainService? planar))
            {
                throw new ArgumentException("Unknown terrain config key.", nameof(terrainKey));
            }

            if (airframe.GroundEffect is not null || airframe.Gear is not null)
            {
                terrain = planar;
                groundKey = normalizedGroundKey;
            }
        }

        double capacityKg = airframe.Fuel?.CapacityKg ?? 0.0;
        if (!(initial.FuelBurnedKg >= 0.0 && initial.FuelBurnedKg <= capacityKg))
        {
            throw new ArgumentOutOfRangeException(nameof(initial), "Burned fuel must lie within the tank capacity.");
        }

        FlightState prepared = FlightDynamics.Prepare(initial);
        ResolveMounts(assets, airframe.SensorMounts, out RadarDefinition? radar, out SensorMountSpec radarMount, out RwrDefinition? rwr, out SensorMountSpec rwrMount, out EwPodDefinition? ewPod, out SensorMountSpec ewMount, out DircmSpec? dircm, out SensorMountSpec dircmMount);
        int trackOffset = ReserveRadarTrackBlock(radar);
        if (!Entities.TryAllocate(out EntityHandle handle))
        {
            RollBackReservedTrackBlock(radar, trackOffset);
            throw new InvalidOperationException("Entity capacity exhausted.");
        }

        uint idx = handle.Index;
        ClearSoaSlot(idx);
        slotKind![idx] = SimEntityKind.Airframe;
        slotFaction![idx] = faction;
        airframeSetups![idx] = new FlightSetup(airframe, atmosphere, frameKey, airKey)
        {
            Terrain = terrain,
            TerrainPath = groundKey,
        };
        if (airframe.HasDualRegimePropulsion)
        {
            hasDualRegimeAirframe = true;
        }

        airframeStates![idx] = prepared;
        airframePrevVelMps![idx] = prepared.VelocityMps;
        slotPrevPosM![idx] = prepared.PositionM;
        slotRadars![idx] = radar;
        slotTrackOffsets![idx] = trackOffset;
        slotTrackCounts![idx] = radar is null ? 0 : radar.Tracker.ResolveMaxTracks();
        slotRadarMounts![idx] = radarMount;
        InitializeRadarAperture(idx, radar);
        slotRwrs![idx] = rwr;
        slotRwrMounts![idx] = rwrMount;
        slotEwPods![idx] = ewPod;
        slotEwPodMounts![idx] = ewMount;
        InitializeDircmSlot(idx, dircm, dircmMount);
        InitializeEoIr4D1Slots(idx, assets, airframe.SensorMounts);
        return handle;
    }

    public EntityHandle SpawnOrdnance(
        SimDefSet assets,
        string ordnanceKey,
        string atmosphereKey,
        in OrdnanceState initial,
        EntityHandle owner = default,
        in WarheadParameters warhead = default,
        bool hasWarhead = false,
        byte faction = 0)
    {
        EnsureMultiBody();
        ArgumentNullException.ThrowIfNull(assets);
        string ordKey = SimDef.NormalizePackPath(ordnanceKey);
        string airKey = SimDef.NormalizePackPath(atmosphereKey);
        if (!assets.Ordnances.TryGetValue(ordKey, out OrdnanceDefinition? ordnanceDef))
        {
            throw new ArgumentException("Unknown ordnance config key.", nameof(ordnanceKey));
        }

        if (!assets.Atmospheres.TryGetValue(airKey, out AtmosphereService? atmosphere))
        {
            throw new ArgumentException("Unknown atmosphere config key.", nameof(atmosphereKey));
        }

        if (hasWarhead)
        {
            if (!double.IsFinite(warhead.ArmingDelayS) || warhead.ArmingDelayS < 0.0 ||
                !double.IsFinite(warhead.ProximityRadiusM) || warhead.ProximityRadiusM < 0.0 ||
                !double.IsFinite(warhead.FragConeHalfAngleRad) || warhead.FragConeHalfAngleRad <= 0.0 || warhead.FragConeHalfAngleRad > Math.PI * 0.5 ||
                !double.IsFinite(warhead.FragMassKg) || warhead.FragMassKg < 0.0 ||
                !double.IsFinite(warhead.LethalEnergyThresholdJ) || warhead.LethalEnergyThresholdJ <= 0.0 ||
                !double.IsFinite(warhead.TargetRadiusM) || warhead.TargetRadiusM <= 0.0)
            {
                throw new ArgumentOutOfRangeException(nameof(warhead));
            }
        }

        OrdnanceState prepared = OrdnanceDynamics.Prepare(in initial);
        ResolveMounts(assets, ordnanceDef.SensorMounts, out RadarDefinition? radar, out SensorMountSpec radarMount, out RwrDefinition? rwr, out SensorMountSpec rwrMount, out EwPodDefinition? ewPod, out SensorMountSpec ewMount, out DircmSpec? dircm, out SensorMountSpec dircmMount);
        int trackOffset = ReserveRadarTrackBlock(radar);
        if (!Entities.TryAllocate(out EntityHandle handle))
        {
            RollBackReservedTrackBlock(radar, trackOffset);
            throw new InvalidOperationException("Entity capacity exhausted.");
        }

        uint idx = handle.Index;
        ClearSoaSlot(idx);
        slotKind![idx] = SimEntityKind.Ordnance;
        slotFaction![idx] = faction;
        ordnanceSetups![idx] = new OrdnanceSetup(ordnanceDef, atmosphere, ordKey, airKey);
        ordnanceStates![idx] = prepared;
        ordnancePrevStates![idx] = prepared;
        ordnanceWarheads![idx] = warhead;
        ordnanceHasWarhead![idx] = hasWarhead;
        ordnanceOwners![idx] = owner;
        ordnanceSarhStates![idx] = default;
        slotPrevPosM![idx] = prepared.PositionM;
        slotRadars![idx] = radar;
        slotTrackOffsets![idx] = trackOffset;
        slotTrackCounts![idx] = radar is null ? 0 : radar.Tracker.ResolveMaxTracks();
        slotRadarMounts![idx] = radarMount;
        InitializeRadarAperture(idx, radar);
        slotRwrs![idx] = rwr;
        slotRwrMounts![idx] = rwrMount;
        slotEwPods![idx] = ewPod;
        slotEwPodMounts![idx] = ewMount;
        if (ordnanceDef.Guidance is { } spawnGuidance)
        {
            ordnanceGuidanceStates![idx] = ordnanceGuidanceStates[idx] with
            {
                ActiveNavSensors = spawnGuidance.InstalledNavSensors,
            };
            ordnanceNavStates![idx] = OrdnanceNavState.CreateDefault(spawnGuidance.InstalledNavSensors);
        }

        InitializeDircmSlot(idx, dircm, dircmMount);
        InitializeEoIr4D1Slots(idx, assets, ordnanceDef.SensorMounts);
        return handle;
    }

    public EntityHandle SpawnBallistic(
        SimDefSet assets,
        string ballisticKey,
        string atmosphereKey,
        in BallisticState initial,
        EntityHandle owner = default,
        bool applyDispersion = false,
        byte faction = 0)
    {
        EnsureMultiBody();
        ArgumentNullException.ThrowIfNull(assets);
        string balKey = SimDef.NormalizePackPath(ballisticKey);
        string airKey = SimDef.NormalizePackPath(atmosphereKey);
        if (!assets.Ballistics.TryGetValue(balKey, out BallisticDefinition? balDef))
        {
            throw new ArgumentException("Unknown ballistic config key.", nameof(ballisticKey));
        }

        if (!assets.Atmospheres.TryGetValue(airKey, out AtmosphereService? atmosphere))
        {
            throw new ArgumentException("Unknown atmosphere config key.", nameof(atmosphereKey));
        }

        Xoroshiro128Plus rngCopy = random[0];
        BallisticState prepared = BallisticDynamics.Prepare(balDef, in initial, applyDispersion, ref rngCopy);
        ResolveMounts(assets, balDef.SensorMounts, out RadarDefinition? radar, out SensorMountSpec radarMount, out RwrDefinition? rwr, out SensorMountSpec rwrMount, out EwPodDefinition? ewPod, out SensorMountSpec ewMount, out DircmSpec? dircm, out SensorMountSpec dircmMount);
        int trackOffset = ReserveRadarTrackBlock(radar);
        if (!Entities.TryAllocate(out EntityHandle handle))
        {
            RollBackReservedTrackBlock(radar, trackOffset);
            throw new InvalidOperationException("Entity capacity exhausted.");
        }

        random[0] = rngCopy;

        uint idx = handle.Index;
        ClearSoaSlot(idx);
        slotKind![idx] = SimEntityKind.Ballistic;
        slotFaction![idx] = faction;
        ballisticSetups![idx] = new BallisticSetup(balDef, atmosphere, balKey, airKey);
        ballisticStates![idx] = prepared;
        ballisticOwners![idx] = owner;
        slotPrevPosM![idx] = prepared.PositionM;
        slotRadars![idx] = radar;
        slotTrackOffsets![idx] = trackOffset;
        slotTrackCounts![idx] = radar is null ? 0 : radar.Tracker.ResolveMaxTracks();
        slotRadarMounts![idx] = radarMount;
        InitializeRadarAperture(idx, radar);
        slotRwrs![idx] = rwr;
        slotRwrMounts![idx] = rwrMount;
        slotEwPods![idx] = ewPod;
        slotEwPodMounts![idx] = ewMount;
        InitializeDircmSlot(idx, dircm, dircmMount);
        InitializeEoIr4D1Slots(idx, assets, balDef.SensorMounts);
        return handle;
    }

    /// <summary>
    /// Deterministic chaff dispenser / corridor release from a live parent platform. Spawns
    /// <paramref name="cloudCount"/> chaff clouds (in ascending index order) that inherit the parent's position
    /// and velocity plus a body-frame ejection impulse. Cloud i is laid back along the parent's recent
    /// straight-line path by <c>i / (cloudCount - 1) * releaseSpanS</c> seconds of parent motion, with a fresh
    /// release state (FlightTimeS = 0) so every cloud blooms from the same initial intensity. Each cloud emits
    /// <see cref="EventCode.ChaffDeployed"/> with <c>Subject = parent</c>, <c>Target = cloud</c>. Every argument,
    /// the entity/event capacity and the parent state are validated before the first mutation, so a failed call
    /// leaves the entity pool, RNG streams, event ring and state hash untouched.
    /// </summary>
    /// <param name="applyDispersion">When true, applies the ballot definition's Gaussian launch dispersion from the world RNG.</param>
    /// <param name="firstCloud">Handle of the first spawned cloud (cloud 0), or default on failure (exception).</param>
    /// <returns>Number of clouds spawned (equal to <paramref name="cloudCount"/>).</returns>
    public int DispenseChaff(
        SimDefSet assets,
        string ballisticKey,
        string atmosphereKey,
        EntityHandle parent,
        out EntityHandle firstCloud,
        int cloudCount = 1,
        double releaseSpanS = 0.0,
        in Vec3d ejectionVelocityBodyMps = default,
        bool applyDispersion = false)
    {
        return DispenseDecoy(
            assets,
            ballisticKey,
            atmosphereKey,
            BallisticKind.Chaff,
            EventCode.ChaffDeployed,
            "DispenseChaff",
            "chaff",
            parent,
            out firstCloud,
            cloudCount,
            releaseSpanS,
            in ejectionVelocityBodyMps,
            applyDispersion);
    }

    /// <summary>
    /// Deterministic physical-flare dispenser release from a live parent platform. Mirrors
    /// <see cref="DispenseChaff"/>: spawns <paramref name="flareCount"/> flares in ascending
    /// index order with inherited parent position/velocity plus a body-frame ejection impulse,
    /// each laid back along the parent track by <c>i / (flareCount - 1) * releaseSpanS</c>
    /// seconds of parent motion at FlightTimeS = 0. Every flare emits
    /// <see cref="EventCode.FlareDeployed"/> with <c>Subject = parent</c>, <c>Target = flare</c>.
    /// All arguments, derived states, capacities and the parent state are validated before
    /// the first mutation, so a failed call leaves entity pool, RNG, event ring and hash untouched.
    /// </summary>
    public int DispenseFlare(
        SimDefSet assets,
        string ballisticKey,
        string atmosphereKey,
        EntityHandle parent,
        out EntityHandle firstFlare,
        int flareCount = 1,
        double releaseSpanS = 0.0,
        in Vec3d ejectionVelocityBodyMps = default,
        bool applyDispersion = false)
    {
        return DispenseDecoy(
            assets,
            ballisticKey,
            atmosphereKey,
            BallisticKind.Flare,
            EventCode.FlareDeployed,
            "DispenseFlare",
            "flare",
            parent,
            out firstFlare,
            flareCount,
            releaseSpanS,
            in ejectionVelocityBodyMps,
            applyDispersion);
    }

    private int DispenseDecoy(
        SimDefSet assets,
        string ballisticKey,
        string atmosphereKey,
        BallisticKind requiredKind,
        EventCode deployedEvent,
        string methodName,
        string noun,
        EntityHandle parent,
        out EntityHandle firstDecoy,
        int cloudCount = 1,
        double releaseSpanS = 0.0,
        in Vec3d ejectionVelocityBodyMps = default,
        bool applyDispersion = false)
    {
        EnsureMultiBody();
        ArgumentNullException.ThrowIfNull(assets);
        string balKey = SimDef.NormalizePackPath(ballisticKey);
        string airKey = SimDef.NormalizePackPath(atmosphereKey);
        if (!assets.Ballistics.TryGetValue(balKey, out BallisticDefinition? balDef))
        {
            throw new ArgumentException("Unknown ballistic config key.", nameof(ballisticKey));
        }

        if (balDef.Kind != requiredKind)
        {
            throw new ArgumentException("Dispenser method requires a matching ballistic definition kind.", nameof(ballisticKey));
        }

        if (!assets.Atmospheres.TryGetValue(airKey, out _))
        {
            throw new ArgumentException("Unknown atmosphere config key.", nameof(atmosphereKey));
        }

        if (!Entities.IsAlive(parent))
        {
            throw new ArgumentException("Handle does not reference a live dispenser parent.", nameof(parent));
        }

        if (!TryGetSlotKinematics((int)parent.Index, out Vec3d parentPosM, out Vec3d parentVelMps, out Quatd parentBodyToWorld))
        {
            throw new ArgumentException("Dispenser parent has no live kinematics.", nameof(parent));
        }

        if (cloudCount < 1 || cloudCount > MaxDispenseClouds)
        {
            throw new ArgumentOutOfRangeException(nameof(cloudCount), "Burst size must be between 1 and MaxDispenseClouds.");
        }

        if (!double.IsFinite(releaseSpanS) || releaseSpanS < 0.0)
        {
            throw new ArgumentOutOfRangeException(nameof(releaseSpanS), "Decoy release span must be finite and nonnegative.");
        }

        if (!double.IsFinite(ejectionVelocityBodyMps.X) || !double.IsFinite(ejectionVelocityBodyMps.Y) ||
            !double.IsFinite(ejectionVelocityBodyMps.Z))
        {
            throw new ArgumentOutOfRangeException(nameof(ejectionVelocityBodyMps), "Decoy ejection velocity must be finite.");
        }

        int capacity = Entities.Generations.Length;
        int occupied = 0;
        for (int i = 0; i < capacity; i++)
        {
            if (Entities.Occupied[i])
            {
                occupied++;
            }
        }

        if (capacity - occupied < cloudCount)
        {
            throw new InvalidOperationException("Entity capacity exhausted.");
        }

        if (Events.Count + cloudCount > Events.Entries.Length)
        {
            throw new InvalidOperationException("Causal event ring capacity exhausted.");
        }

        // A chaff ballistic asset may mount a radar. Preflight the whole burst's
        // contiguous radar track blocks, then release them so the per-cloud spawns
        // below see the same arena state and cannot fail halfway through the burst.
        ResolveMounts(assets, balDef.SensorMounts, out RadarDefinition? cloudRadar, out _, out _, out _, out _, out _, out _, out _);
        if (cloudRadar is not null)
        {
            int perCloudTracks = cloudRadar.Tracker.ResolveMaxTracks();
            Span<int> reservedOffsets = stackalloc int[MaxDispenseClouds];
            int reservedCount = 0;
            bool arenaFits = true;
            for (; reservedCount < cloudCount; reservedCount++)
            {
                if (!TryAllocateTrackBlock(perCloudTracks, out int reservedOffset))
                {
                    arenaFits = false;
                    break;
                }

                reservedOffsets[reservedCount] = reservedOffset;
            }

            for (int r = 0; r < reservedCount; r++)
            {
                FreeTrackBlock(reservedOffsets[r], perCloudTracks);
            }

            if (!arenaFits)
            {
                throw new InvalidOperationException("Radar track pool exhausted for decoy burst.");
            }
        }

        Vec3d ejectionWorldMps = FrameRotation.Rotate(parentBodyToWorld, ejectionVelocityBodyMps);
        if (!double.IsFinite(ejectionWorldMps.X) || !double.IsFinite(ejectionWorldMps.Y) || !double.IsFinite(ejectionWorldMps.Z))
        {
            throw new ArgumentOutOfRangeException(nameof(ejectionVelocityBodyMps), "Rotated decoy ejection velocity must be finite.");
        }

        // Precompute and validate every derived release state before the first
        // mutation so an extreme finite span/velocity cannot leave a partial burst.
        Span<Vec3d> releasePositions = stackalloc Vec3d[MaxDispenseClouds];
        Span<Vec3d> releaseVelocities = stackalloc Vec3d[MaxDispenseClouds];
        for (int i = 0; i < cloudCount; i++)
        {
            double fraction = cloudCount == 1 ? 0.0 : (double)i / (cloudCount - 1);
            double trailS = fraction * releaseSpanS;
            var pos = new Vec3d(
                parentPosM.X - (parentVelMps.X * trailS),
                parentPosM.Y - (parentVelMps.Y * trailS),
                parentPosM.Z - (parentVelMps.Z * trailS));
            var vel = new Vec3d(
                parentVelMps.X + ejectionWorldMps.X,
                parentVelMps.Y + ejectionWorldMps.Y,
                parentVelMps.Z + ejectionWorldMps.Z);
            double speedSq = (vel.X * vel.X) + (vel.Y * vel.Y) + (vel.Z * vel.Z);
            if (!double.IsFinite(pos.X) || !double.IsFinite(pos.Y) || !double.IsFinite(pos.Z) ||
                !double.IsFinite(vel.X) || !double.IsFinite(vel.Y) || !double.IsFinite(vel.Z) ||
                !double.IsFinite(speedSq))
            {
                throw new ArgumentOutOfRangeException(nameof(releaseSpanS),
                    "Decoy release span and ejection velocity must produce finite per-decoy positions and speeds.");
            }

            releasePositions[i] = pos;
            releaseVelocities[i] = vel;
        }

        byte faction = slotFaction![parent.Index];
        EntityHandle first = default;
        for (int i = 0; i < cloudCount; i++)
        {
            var initial = new BallisticState(releasePositions[i], releaseVelocities[i], 0.0, true, balDef.EvaluateIntensity(0.0));
            EntityHandle cloud = SpawnBallistic(
                assets,
                ballisticKey,
                atmosphereKey,
                in initial,
                owner: parent,
                applyDispersion: applyDispersion,
                faction: faction);
            if (i == 0)
            {
                first = cloud;
            }

            var evt = new CausalEvent
            {
                Tick = Tick,
                Code = deployedEvent,
                Reason = ReasonCode.None,
                Subject = parent,
                Target = cloud,
            };
            Events.TryAppend(in evt);
        }

        firstDecoy = first;
        return cloudCount;
    }

    public bool Despawn(EntityHandle handle)
    {
        if (!isMultiBody || !Entities.TryRelease(handle))
        {
            return false;
        }

        ClearSoaSlot(handle.Index);
        return true;
    }

    public void SetAirframeInput(EntityHandle handle, in PlayerInput nextInput)
    {
        EnsureMultiBody();
        if (!Entities.IsAlive(handle) || slotKind![handle.Index] != SimEntityKind.Airframe)
        {
            throw new ArgumentException("Handle does not reference a live airframe.", nameof(handle));
        }

        ValidateFinitePlayerInput(in nextInput);
        airframeInputs![handle.Index] = nextInput;
    }

    public void SetOrdnanceTrack(EntityHandle handle, in OrdnanceTrackEstimate track)
    {
        EnsureMultiBody();
        if (!Entities.IsAlive(handle) || slotKind![handle.Index] != SimEntityKind.Ordnance ||
            ordnanceSetups![handle.Index].Definition.Guidance is null)
        {
            throw new ArgumentException("Handle does not reference a live guided ordnance.", nameof(handle));
        }

        if (ordnanceSetups[handle.Index]!.Definition.SarhSeeker is not null)
        {
            throw new InvalidOperationException("A passive SARH ordnance derives its track from its seeker and does not accept injected tracks.");
        }

        if (ordnanceSetups[handle.Index]!.Definition.IrSeeker is not null)
        {
            throw new InvalidOperationException("A passive IR ordnance derives its track from its seeker and does not accept injected tracks.");
        }

        OrdnanceDynamics.ValidateTrackInput(in track, ordnanceSetups[handle.Index]!.Definition.Guidance);
        ordnanceTracks![handle.Index] = track;
    }

    /// <summary>
    /// Sets the runtime navigation-sensor jamming mask for a live guided ordnance. The stored
    /// <see cref="OrdnanceGuidanceState.ActiveNavSensors"/> is immediately refreshed to
    /// <c>InstalledNavSensors &amp; ~JammedMask</c>; guidance applies it on the next tick.
    /// </summary>
    public void SetOrdnanceNavJammedMask(EntityHandle handle, NavSensorMask jammedMask)
    {
        EnsureMultiBody();
        if (!Entities.IsAlive(handle) || slotKind![handle.Index] != SimEntityKind.Ordnance)
        {
            throw new ArgumentException("Handle does not reference a live ordnance.", nameof(handle));
        }

        OrdnanceGuidanceDefinition? guidance = ordnanceSetups![handle.Index].Definition.Guidance;
        if (guidance is null)
        {
            throw new ArgumentException("Handle does not reference a live guided ordnance.", nameof(handle));
        }

        if ((jammedMask & ~NavSensorMapping.DefinedMask) != 0)
        {
            throw new ArgumentOutOfRangeException(nameof(jammedMask), "Undefined navigation sensor flag bits.");
        }

        ordnanceGuidanceStates![handle.Index] = ordnanceGuidanceStates[handle.Index] with
        {
            JammedMask = (ushort)jammedMask,
            ActiveNavSensors = guidance.InstalledNavSensors & ~jammedMask,
        };
        ordnanceNavStates![handle.Index].JammedMask = jammedMask;
    }

    public bool TryGetAirframeState(EntityHandle handle, out FlightState flightState, out SubsystemKills kills)
    {
        if (isMultiBody && Entities.IsAlive(handle) && slotKind![handle.Index] == SimEntityKind.Airframe)
        {
            flightState = airframeStates![handle.Index];
            kills = airframeKills![handle.Index];
            return true;
        }

        flightState = default;
        kills = SubsystemKills.None;
        return false;
    }

    public bool TryGetOrdnanceState(EntityHandle handle, out OrdnanceState stateOut, out OrdnanceGuidanceState guidanceOut)
    {
        if (isMultiBody && Entities.IsAlive(handle) && slotKind![handle.Index] == SimEntityKind.Ordnance)
        {
            stateOut = ordnanceStates![handle.Index];
            guidanceOut = ordnanceGuidanceStates![handle.Index];
            return true;
        }

        stateOut = default;
        guidanceOut = default;
        return false;
    }

    /// <summary>Returns the passive SARH seeker state of a live SARH ordnance (or default for non-SARH).</summary>
    public bool TryGetOrdnanceSeekerState(EntityHandle handle, out SarhSeekerState seekerState)
    {
        if (isMultiBody && Entities.IsAlive(handle) && slotKind![handle.Index] == SimEntityKind.Ordnance &&
            ordnanceSetups![handle.Index].Definition.SarhSeeker is not null)
        {
            seekerState = ordnanceSarhStates![handle.Index];
            return true;
        }

        seekerState = default;
        return false;
    }

    public bool TryGetBallisticState(EntityHandle handle, out BallisticState stateOut)
    {
        if (isMultiBody && Entities.IsAlive(handle) && slotKind![handle.Index] == SimEntityKind.Ballistic)
        {
            stateOut = ballisticStates![handle.Index];
            return true;
        }

        stateOut = default;
        return false;
    }

    private void StepMultiBodyKinematics()
    {
        int capacity = Entities.Generations.Length;
        double timeS = Tick * Dt;
        for (int i = 0; i < capacity; i++)
        {
            if (!Entities.Occupied[i])
            {
                continue;
            }

            switch (slotKind![i])
            {
                case SimEntityKind.Airframe:
                    {
                        slotPrevPosM![i] = airframeStates![i].PositionM;
                        airframePrevVelMps![i] = airframeStates[i].VelocityMps;
                        if ((airframeKills![i] & SubsystemKills.AirframeDestroyed) == 0)
                        {
                            PlayerInput effInput = (airframeKills[i] & SubsystemKills.EngineFailed) != 0
                                ? airframeInputs![i] with { ThrottleLin = 0.0 }
                                : airframeInputs![i];
                            airframeStates[i] = FlightDynamics.Step(airframeSetups![i]!, airframeStates[i], effInput, timeS, Dt, out _);
                        }

                        break;
                    }

                case SimEntityKind.Ordnance:
                    {
                        slotPrevPosM![i] = ordnanceStates![i].PositionM;
                        ordnancePrevStates![i] = ordnanceStates[i];
                        OrdnanceSetup setup = ordnanceSetups![i]!;
                        if (!setup.Definition.HasBatteryBudgetForStep(ordnanceStates[i].FlightTimeS, Dt))
                        {
                            pendingDespawn![i] = true;
                            var expired = new CausalEvent
                            {
                                Tick = Tick,
                                Code = EventCode.BatteryExpired,
                                Reason = ReasonCode.None,
                                Subject = EntityHandle.Create((uint)i, Entities.Generations[i]),
                                Target = default,
                            };
                            StagePendingEvent(in expired);
                            continue;
                        }

                        ordnanceStates[i] = setup.Definition.Guidance is not null
                            ? OrdnanceDynamics.StepGuided(setup, in ordnanceStates[i], in ordnanceGuidanceStates![i], in ordnanceTracks![i], timeS, Dt, ref ordnanceNavStates![i], ref ordnanceChannelBanks![i], out ordnanceGuidanceStates[i])
                            : OrdnanceDynamics.Step(setup, in ordnanceStates[i], timeS, Dt);
                        break;
                    }

                case SimEntityKind.Ballistic:
                    {
                        slotPrevPosM![i] = ballisticStates![i].PositionM;
                        ballisticStates[i] = BallisticDynamics.Step(ballisticSetups![i]!, in ballisticStates[i], timeS, Dt);
                        break;
                    }
            }
        }
    }

    private void ResolveMultiBodyFuzesAndLethality()
    {
        int capacity = Entities.Generations.Length;
        for (int w = 0; w < capacity; w++)
        {
            if (!Entities.Occupied[w] || pendingDespawn![w] || slotKind![w] != SimEntityKind.Ordnance || !ordnanceHasWarhead![w])
            {
                continue;
            }

            EntityHandle wHandle = EntityHandle.Create((uint)w, Entities.Generations[w]);
            double flightStartS = ordnancePrevStates![w].FlightTimeS;
            Vec3d wForward = FrameRotation.Rotate(ordnanceStates![w].BodyToWorld, new Vec3d(1, 0, 0));

            bool anyDetonated = false;
            int bestTargetIdx = -1;
            LethalityOutcome bestOutcome = default;
            ulong bestRngHashBefore = 0;

            for (int t = 0; t < capacity; t++)
            {
                if (!Entities.Occupied[t] || slotKind[t] != SimEntityKind.Airframe ||
                    (airframeKills![t] & SubsystemKills.AirframeDestroyed) != 0)
                {
                    continue;
                }

                EntityHandle tHandle = EntityHandle.Create((uint)t, Entities.Generations[t]);
                if (ordnanceOwners![w] == tHandle)
                {
                    continue;
                }

                Vec3d los = new(
                    slotPrevPosM![t].X - slotPrevPosM[w].X,
                    slotPrevPosM[t].Y - slotPrevPosM[w].Y,
                    slotPrevPosM[t].Z - slotPrevPosM[w].Z);
                double distStart = Math.Sqrt((los.X * los.X) + (los.Y * los.Y) + (los.Z * los.Z));
                Vec3d relVel = new(
                    ordnancePrevStates[w].VelocityMps.X - airframePrevVelMps![t].X,
                    ordnancePrevStates[w].VelocityMps.Y - airframePrevVelMps[t].Y,
                    ordnancePrevStates[w].VelocityMps.Z - airframePrevVelMps[t].Z);
                double closingSpeed = distStart > 1e-9
                    ? Math.Max(0.0, ((los.X * relVel.X) + (los.Y * relVel.Y) + (los.Z * relVel.Z)) / distStart)
                    : 0.0;

                ulong rngHashBefore = TerminalLethality.ComputeRngHash(in random[1]);
                LethalityOutcome outcome = TerminalLethality.Evaluate(
                    in ordnanceWarheads![w],
                    slotPrevPosM[w],
                    ordnanceStates[w].PositionM,
                    wForward,
                    slotPrevPosM[t],
                    airframeStates![t].PositionM,
                    flightStartS,
                    Dt,
                    closingSpeed,
                    ref random[1]);

                if (outcome.Detonated && (!anyDetonated || outcome.Cpa.FractionS < bestOutcome.Cpa.FractionS))
                {
                    anyDetonated = true;
                    bestTargetIdx = t;
                    bestOutcome = outcome;
                    bestRngHashBefore = rngHashBefore;
                }
            }

            if (!anyDetonated)
            {
                continue;
            }

            EntityHandle hitTarget = EntityHandle.Create((uint)bestTargetIdx, Entities.Generations[bestTargetIdx]);
            airframeKills![bestTargetIdx] |= bestOutcome.Kills;
            pendingDespawn![w] = true;

            ReasonCode reason = bestOutcome.Cpa.MissDistanceM <= ordnanceWarheads![w].TargetRadiusM
                ? ReasonCode.DirectImpact
                : ReasonCode.SweptCpa;

            var fuzeEvt = new CausalEvent
            {
                Tick = Tick,
                Code = EventCode.FuzeTriggered,
                Reason = reason,
                Subject = wHandle,
                Target = hitTarget,
            };
            StagePendingEvent(in fuzeEvt);

            if ((bestOutcome.Kills & ~SubsystemKills.AirframeDestroyed) != 0)
            {
                var subEvt = new CausalEvent
                {
                    Tick = Tick,
                    Code = EventCode.SubsystemDisabled,
                    Reason = reason,
                    Subject = wHandle,
                    Target = hitTarget,
                };
                StagePendingEvent(in subEvt);
            }

            if ((bestOutcome.Kills & SubsystemKills.AirframeDestroyed) != 0)
            {
                var killEvt = new CausalEvent
                {
                    Tick = Tick,
                    Code = EventCode.EntityDestroyed,
                    Reason = reason,
                    Subject = wHandle,
                    Target = hitTarget,
                };
                StagePendingEvent(in killEvt);
            }

            if (bestOutcome.Kills == SubsystemKills.None && failureReplayStream is not null)
            {
                pendingReplays![pendingReplayCount++] = new PendingFailureReplay
                {
                    Tick = Tick,
                    RngStateHash = bestRngHashBefore,
                    Warhead = ordnanceWarheads[w],
                    Outcome = bestOutcome,
                    WeaponBefore = ordnancePrevStates![w],
                    WeaponAfter = ordnanceStates[w],
                    TargetStartM = slotPrevPosM![bestTargetIdx],
                    TargetEndM = airframeStates![bestTargetIdx].PositionM,
                    Event = fuzeEvt,
                };
            }
        }
    }

    private void StagePendingEvent(in CausalEvent evt)
    {
        if (pendingEventCount >= pendingEvents!.Length)
        {
            for (int i = 0; i < pendingEventCount; i++)
            {
                Events.TryAppend(in pendingEvents[i]);
            }

            pendingEventCount = 0;
        }

        pendingEvents[pendingEventCount++] = evt;
    }

    private void FlushMultiBodyLifecycle()
    {
        for (int i = 0; i < pendingEventCount; i++)
        {
            Events.TryAppend(in pendingEvents![i]);
        }

        pendingEventCount = 0;

        if (failureReplayStream is not null)
        {
            for (int i = 0; i < pendingReplayCount; i++)
            {
                ref readonly PendingFailureReplay r = ref pendingReplays![i];
                ReadOnlySpan<CausalEvent> singleEvt = [r.Event];
                TerminalLethality.WriteFailureReplay(
                    failureReplayStream,
                    ConfigSetHash,
                    r.Tick,
                    Dt,
                    r.RngStateHash,
                    in r.Warhead,
                    in r.Outcome,
                    in r.WeaponBefore,
                    in r.WeaponAfter,
                    r.TargetStartM,
                    r.TargetEndM,
                    singleEvt,
                    "Multi-body proximity miss with zero subsystem kills");
            }
        }

        pendingReplayCount = 0;

        int capacity = Entities.Generations.Length;
        for (int i = 0; i < capacity; i++)
        {
            if (pendingDespawn![i])
            {
                pendingDespawn[i] = false;
                if (Entities.Occupied[i])
                {
                    Despawn(EntityHandle.Create((uint)i, Entities.Generations[i]));
                }
            }
        }
    }

#if SIM_INVARIANTS
    private void CheckMultiBodyInvariants()
    {
        int capacity = Entities.Generations.Length;
        for (int i = 0; i < capacity; i++)
        {
            if (!Entities.Occupied[i])
            {
                continue;
            }

            switch (slotKind![i])
            {
                case SimEntityKind.Airframe:
                {
                    FlightState fs = airframeStates![i];
                    RequireFiniteVec3(fs.PositionM, "Nonfinite SoA airframe position.");
                    RequireFiniteVec3(fs.VelocityMps, "Nonfinite SoA airframe velocity.");
                    RequireUnitQuat(fs.BodyToWorld, "Invalid SoA airframe quaternion.");
                    RequireFiniteVec3(fs.BodyRatesRadps, "Nonfinite SoA airframe body rates.");
                    if (!double.IsFinite(fs.FuelBurnedKg) || fs.FuelBurnedKg < 0.0 ||
                        FlightDynamics.Mass(airframeSetups![i]!.Definition, fs.FuelBurnedKg).MassKg <= 0.0 ||
                        !double.IsFinite(fs.Thrust.ThrottleLin) ||
                        !double.IsFinite(fs.TailFlow.Horizontal.IncidenceRad) ||
                        !double.IsFinite(fs.TailFlow.Vertical.IncidenceRad) ||
                        !double.IsFinite(fs.Control.PitchLin) ||
                        !double.IsFinite(fs.Control.RollLin) ||
                        !double.IsFinite(fs.Control.YawLin) ||
                        !double.IsFinite(fs.Control.PitchIntegralLin) ||
                        !double.IsFinite(fs.Control.LoadFactorLin))
                    {
                        throw new InvalidOperationException("Invalid SoA airframe mass, fuel, thrust, tail flow, or control state.");
                    }

                    break;
                }

                case SimEntityKind.Ordnance:
                {
                    OrdnanceState os = ordnanceStates![i];
                    RequireFiniteVec3(os.PositionM, "Nonfinite SoA ordnance position.");
                    RequireFiniteVec3(os.VelocityMps, "Nonfinite SoA ordnance velocity.");
                    RequireUnitQuat(os.BodyToWorld, "Invalid SoA ordnance quaternion.");
                    RequireFiniteVec3(os.BodyRatesRadps, "Nonfinite SoA ordnance body rates.");
                    if (!double.IsFinite(os.FlightTimeS) || os.FlightTimeS < 0.0 ||
                        ordnanceSetups![i]!.Definition.EvaluateMassKg(os.FlightTimeS) <= 0.0)
                    {
                        throw new InvalidOperationException("Invalid SoA ordnance mass or flight time.");
                    }

                    if (ordnanceSetups[i]!.Definition.Guidance is { } invariantGuidance)
                    {
                        OrdnanceGuidanceState gs = ordnanceGuidanceStates![i];
                        if (!double.IsFinite(gs.FinPitchRad) || !double.IsFinite(gs.FinYawRad) ||
                            !double.IsFinite(gs.TvcPitchRad) || !double.IsFinite(gs.TvcYawRad) ||
                            !double.IsFinite(gs.GuidanceElapsedS) ||
                            !double.IsFinite(gs.CmdRatePitchRadps) || !double.IsFinite(gs.CmdRateYawRadps) ||
                            !double.IsFinite(gs.AnalogFilteredLosRateWorld.X) ||
                            !double.IsFinite(gs.AnalogFilteredLosRateWorld.Y) ||
                            !double.IsFinite(gs.AnalogFilteredLosRateWorld.Z))
                        {
                            throw new InvalidOperationException("Nonfinite SoA ordnance guidance state.");
                        }

                        RequireValidGuidanceExtension(gs, invariantGuidance);
                        RequireValidOrdnanceTrack(in ordnanceTracks![i], invariantGuidance);
                    }

                    if (ordnanceSetups[i]!.Definition.SarhSeeker is not null)
                    {
                        SarhSeekerState ss = ordnanceSarhStates![i];
                        RequireFiniteVec3(ss.LosDirWorld, "Nonfinite SoA ordnance SARH LOS.");
                        RequireFiniteVec3(ss.LosRateWorldRadps, "Nonfinite SoA ordnance SARH LOS rate.");
                        if (!Enum.IsDefined(ss.Phase) ||
                            !double.IsFinite(ss.CenterFrequencyHz) || ss.CenterFrequencyHz < 0.0 ||
                            !double.IsFinite(ss.LastDetectTimeS) || ss.LastDetectTimeS < 0.0 ||
                            !double.IsFinite(ss.TrackedPathRateMps) || !double.IsFinite(ss.DopplerHz) ||
                            !double.IsFinite(ss.ClosingSpeedMps) || !double.IsFinite(ss.RangeAssumedM) || ss.RangeAssumedM < 0.0 ||
                            !double.IsFinite(ss.LastSnrLin) || !double.IsFinite(ss.LastSinrLin) ||
                            (ss.Phase is SarhSeekerPhase.Locked or SarhSeekerPhase.Coasting &&
                             Math.Abs((ss.LosDirWorld.X * ss.LosDirWorld.X) + (ss.LosDirWorld.Y * ss.LosDirWorld.Y) + (ss.LosDirWorld.Z * ss.LosDirWorld.Z) - 1.0) > 1e-6))
                        {
                            throw new InvalidOperationException("Invalid SoA ordnance SARH seeker state.");
                        }
                    }

                    if (ordnanceSetups[i]!.Definition.IrSeeker is not null)
                    {
                        IrSeekerState ir = ordnanceIrStates![i];
                        IrSeekerKernel.ValidateState(in ir, ordnanceSetups[i]!.Definition.IrSeeker!);
                    }

                    break;
                }

                case SimEntityKind.Ballistic:
                {
                    BallisticState bs = ballisticStates![i];
                    RequireFiniteVec3(bs.PositionM, "Nonfinite SoA ballistic position.");
                    RequireFiniteVec3(bs.VelocityMps, "Nonfinite SoA ballistic velocity.");
                    if (!double.IsFinite(bs.FlightTimeS) || bs.FlightTimeS < 0.0 ||
                        !double.IsFinite(bs.Intensity) || bs.Intensity < 0.0 ||
                        ballisticSetups![i]!.Definition.MassKg <= 0.0)
                    {
                        throw new InvalidOperationException("Invalid SoA ballistic state.");
                    }

                    if (ballisticSetups![i]!.Definition.FlareThermal is { } thermal)
                    {
                        RadiantPrimitive primitive = ballisticSetups[i]!.Definition.EvaluateRadiantPrimitive(in bs);
                        for (int bandIndex = 0; bandIndex < SpectralBands.Count; bandIndex++)
                        {
                            double value = primitive.GetIntensityWsr((SpectralBand)bandIndex);
                            if (!double.IsFinite(value) || value < 0.0)
                            {
                                throw new InvalidOperationException("Nonfinite or negative thermal flare primitive intensity.");
                            }
                        }

                        if (bs.FlightTimeS >= thermal.BurnTimeS && primitive.TotalRadiometricIntensityWsr != 0.0)
                        {
                            throw new InvalidOperationException("Thermal flare primitive must be zero at or after burnout.");
                        }

                        if (bs.Active != (bs.FlightTimeS < thermal.BurnTimeS))
                        {
                            throw new InvalidOperationException("Thermal flare active flag disagrees with the burn envelope.");
                        }
                    }

                    break;
                }

                default:
                    throw new InvalidOperationException("Occupied SoA slot has invalid entity kind.");
            }

            CheckRfInvariants(i);
            CheckDircmInvariants(i);
            CheckEoIr4D1Invariants(i);
        }

        CheckTrackArenaInvariants();
        CheckFusionInvariants();
    }
#endif

    private void CopyMultiBodyTo(SimWorld destination)
    {
        destination.hasDualRegimeAirframe = hasDualRegimeAirframe;
        // EO/IR world configuration is part of the world state seen by clones, scratch
        // storage and in-memory snapshots; carry it with the SoA slots and drop any cached
        // optical environments that were built for the destination's previous settings.
        destination.eoIrCloudField = eoIrCloudField;
        destination.eoIrSunDirectionWorld = eoIrSunDirectionWorld;
        destination.RefreshEoIrEnvironments();

        slotKind!.CopyTo(destination.slotKind!, 0);
        slotFaction!.CopyTo(destination.slotFaction!, 0);
        slotPrevPosM!.CopyTo(destination.slotPrevPosM!, 0);

        airframeSetups!.CopyTo(destination.airframeSetups!, 0);
        airframeStates!.CopyTo(destination.airframeStates!, 0);
        airframePrevVelMps!.CopyTo(destination.airframePrevVelMps!, 0);
        airframeInputs!.CopyTo(destination.airframeInputs!, 0);
        airframeKills!.CopyTo(destination.airframeKills!, 0);

        ordnanceSetups!.CopyTo(destination.ordnanceSetups!, 0);
        ordnancePrevStates!.CopyTo(destination.ordnancePrevStates!, 0);
        ordnanceStates!.CopyTo(destination.ordnanceStates!, 0);
        ordnanceGuidanceStates!.CopyTo(destination.ordnanceGuidanceStates!, 0);
        ordnanceTracks!.CopyTo(destination.ordnanceTracks!, 0);
        ordnanceSarhStates!.CopyTo(destination.ordnanceSarhStates!, 0);
        ordnanceIrStates!.CopyTo(destination.ordnanceIrStates!, 0);
        ordnanceIrDiagnostics!.CopyTo(destination.ordnanceIrDiagnostics!, 0);
        ordnanceWarheads!.CopyTo(destination.ordnanceWarheads!, 0);
        ordnanceHasWarhead!.CopyTo(destination.ordnanceHasWarhead!, 0);
        ordnanceOwners!.CopyTo(destination.ordnanceOwners!, 0);

        ballisticSetups!.CopyTo(destination.ballisticSetups!, 0);
        ballisticStates!.CopyTo(destination.ballisticStates!, 0);
        ballisticOwners!.CopyTo(destination.ballisticOwners!, 0);

        dircmSpecs!.CopyTo(destination.dircmSpecs!, 0);
        dircmMounts!.CopyTo(destination.dircmMounts!, 0);
        dircmStates!.CopyTo(destination.dircmStates!, 0);
        dircmBeams!.CopyTo(destination.dircmBeams!, 0);
        dircmDiagnostics!.CopyTo(destination.dircmDiagnostics!, 0);
        dircmCues!.CopyTo(destination.dircmCues!, 0);

        pendingDespawn!.CopyTo(destination.pendingDespawn!, 0);
        pendingEvents!.CopyTo(destination.pendingEvents!, 0);
        destination.pendingEventCount = pendingEventCount;
        pendingReplays!.CopyTo(destination.pendingReplays!, 0);
        destination.pendingReplayCount = pendingReplayCount;

        CopyEoIr4D1To(destination);
        CopyRfTo(destination);
        CopyFusionTo(destination);
    }

    private static void WriteMultiBodyHash(in SimWorld world, BinaryWriter writer)
    {
        writer.Write(world.SnapshotSchemaVersion);
        writer.Write(world.rfTerrainIsDefault);
        writer.Write(world.rfTerrainPath ?? string.Empty);
        writer.Write(world.rfTerrain?.GetType().FullName ?? string.Empty);
        if (world.rfTerrain is PlanarTerrainService planar)
        {
            planar.WriteHash(writer);
        }
        else
        {
            writer.Write(world.rfCustomTerrainDigest);
        }

        // EO/IR world configuration changes the blind scene and every optical link, so both
        // the sun direction and a deterministic digest of the cloud field are part of the
        // multi-body state hash (including the empty-cloud sentinel).
        WriteVector(writer, world.eoIrSunDirectionWorld);
        writer.Write(world.eoIrCloudField is not null);
        writer.Write(world.eoIrCloudField?.ComputeStateDigest() ?? 0UL);
        writer.Write(world.pendingEventCount);
        writer.Write(world.pendingReplayCount);
        int capacity = world.Entities.Generations.Length;
        for (int i = 0; i < capacity; i++)
        {
            if (!world.Entities.Occupied[i])
            {
                continue;
            }

            writer.Write(i);
            writer.Write((byte)world.slotKind![i]);
            writer.Write(world.slotFaction![i]);
            writer.Write(world.pendingDespawn![i]);
            WriteVector(writer, world.slotPrevPosM![i]);

            switch (world.slotKind[i])
            {
                case SimEntityKind.Airframe:
                    {
                        FlightSetup setup = world.airframeSetups![i]!;
                        writer.Write(setup.AirframePath);
                        writer.Write(setup.AtmospherePath);
                        writer.Write(setup.TerrainPath ?? string.Empty);
                        FlightState fs = world.airframeStates![i];
                        WriteVector(writer, world.airframePrevVelMps![i]);
                        WriteVector(writer, fs.PositionM);
                        WriteVector(writer, fs.VelocityMps);
                        writer.Write(fs.BodyToWorld.X);
                        writer.Write(fs.BodyToWorld.Y);
                        writer.Write(fs.BodyToWorld.Z);
                        writer.Write(fs.BodyToWorld.W);
                        WriteVector(writer, fs.BodyRatesRadps);
                        writer.Write(fs.FuelBurnedKg);
                        writer.Write(fs.Thrust.Initialized);
                        writer.Write(fs.Thrust.ThrottleLin);
                        WriteTailFlow(writer, fs.TailFlow.Horizontal);
                        WriteTailFlow(writer, fs.TailFlow.Vertical);
                        writer.Write(fs.Control.Initialized);
                        writer.Write(fs.Control.PitchLin);
                        writer.Write(fs.Control.RollLin);
                        writer.Write(fs.Control.YawLin);
                        writer.Write(fs.Control.PitchIntegralLin);
                        writer.Write(fs.Control.LoadFactorLin);
                        writer.Write((uint)world.airframeKills![i]);
                        PlayerInput pi = world.airframeInputs![i];
                        writer.Write(pi.PitchLin);
                        writer.Write(pi.RollLin);
                        writer.Write(pi.YawLin);
                        writer.Write(pi.ThrottleLin);
                        writer.Write(pi.BrakeLin);
                        writer.Write(pi.GearDown);
                        writer.Write(pi.RadarMode);
                        writer.Write(pi.EwMode);
                        writer.Write(pi.WeaponRelease);
                        if (setup.Definition.HasDualRegimePropulsion)
                        {
                            WriteDualRegimeEngine(writer, fs.Engine);
                        }

                        break;
                    }

                case SimEntityKind.Ordnance:
                    {
                        OrdnanceSetup setup = world.ordnanceSetups![i]!;
                        writer.Write(setup.OrdnancePath);
                        writer.Write(setup.AtmospherePath);
                        OrdnanceState prev = world.ordnancePrevStates![i];
                        WriteVector(writer, prev.PositionM);
                        WriteVector(writer, prev.VelocityMps);
                        writer.Write(prev.BodyToWorld.X);
                        writer.Write(prev.BodyToWorld.Y);
                        writer.Write(prev.BodyToWorld.Z);
                        writer.Write(prev.BodyToWorld.W);
                        WriteVector(writer, prev.BodyRatesRadps);
                        writer.Write(prev.FlightTimeS);
                        OrdnanceState os = world.ordnanceStates![i];
                        WriteVector(writer, os.PositionM);
                        WriteVector(writer, os.VelocityMps);
                        writer.Write(os.BodyToWorld.X);
                        writer.Write(os.BodyToWorld.Y);
                        writer.Write(os.BodyToWorld.Z);
                        writer.Write(os.BodyToWorld.W);
                        WriteVector(writer, os.BodyRatesRadps);
                        writer.Write(os.FlightTimeS);
                        writer.Write(world.ordnanceOwners![i].Raw);
                        writer.Write(world.ordnanceHasWarhead![i]);
                        if (world.ordnanceHasWarhead[i])
                        {
                            WarheadParameters wh = world.ordnanceWarheads![i];
                            writer.Write(wh.ArmingDelayS);
                            writer.Write(wh.ProximityRadiusM);
                            writer.Write(wh.FragConeHalfAngleRad);
                            writer.Write(wh.FragMassKg);
                            writer.Write(wh.LethalEnergyThresholdJ);
                            writer.Write(wh.TargetRadiusM);
                        }

                        if (setup.Definition.Guidance is not null)
                        {
                            OrdnanceGuidanceState gs = world.ordnanceGuidanceStates![i];
                            writer.Write(gs.FinPitchRad);
                            writer.Write(gs.FinYawRad);
                            writer.Write(gs.TvcPitchRad);
                            writer.Write(gs.TvcYawRad);
                            writer.Write(gs.GuidanceElapsedS);
                            writer.Write(gs.CmdRatePitchRadps);
                            writer.Write(gs.CmdRateYawRadps);
                            writer.Write(gs.GuidanceInitialized);
                            writer.Write(gs.HobsLatched);
                            WriteGuidanceExtensionHash(writer, in gs, setup.Definition.Guidance);
                            OrdnanceTrackEstimate trk = world.ordnanceTracks![i];
                            WriteOrdnanceTrackHash(writer, in trk);
                        }

                        if (setup.Definition.SarhSeeker is not null)
                        {
                            SarhSeekerState ss = world.ordnanceSarhStates![i];
                            writer.Write((byte)ss.Phase);
                            writer.Write(ss.Illuminator.Raw);
                            writer.Write(ss.Target.Raw);
                            writer.Write(ss.CenterFrequencyHz);
                            writer.Write(ss.LastDetectTimeS);
                            writer.Write(ss.TrackedPathRateMps);
                            writer.Write(ss.DopplerHz);
                            WriteVector(writer, ss.LosDirWorld);
                            WriteVector(writer, ss.LosRateWorldRadps);
                            writer.Write(ss.ClosingSpeedMps);
                            writer.Write(ss.RangeAssumedM);
                            writer.Write(ss.LastSnrLin);
                            writer.Write(ss.LastSinrLin);
                            writer.Write(ss.RearReferenceValid);
                        }

                        if (setup.Definition.IrSeeker is not null)
                        {
                            WriteIrSeekerStateHash(writer, in world.ordnanceIrStates![i]);
                        }

                        break;
                    }

                case SimEntityKind.Ballistic:
                    {
                        BallisticSetup setup = world.ballisticSetups![i]!;
                        writer.Write(setup.BallisticPath);
                        writer.Write(setup.AtmospherePath);
                        BallisticState bs = world.ballisticStates![i];
                        WriteVector(writer, bs.PositionM);
                        WriteVector(writer, bs.VelocityMps);
                        writer.Write(bs.FlightTimeS);
                        writer.Write(bs.Active);
                        writer.Write(bs.Intensity);
                        writer.Write(world.ballisticOwners![i].Raw);
                        break;
                    }
            }

            WriteRfHash(in world, i, writer);
            WriteDircmStateHash(in world, i, writer);
            WriteEoIr4D1StateHash(in world, i, writer);
        }

        // Track arena free-block layout is part of the allocation state: first-fit placement
        // determines whether later radar spawns fit. Slot offsets/counts are hashed with each
        // radar in WriteRfHash.
        writer.Write(world.freeBlockCount);
        for (int f = 0; f < world.freeBlockCount; f++)
        {
            writer.Write(world.freeBlockOffsets![f]);
            writer.Write(world.freeBlockLengths![f]);
        }

        WriteFusionHash(in world, writer);
    }

    private void ClearSoaSlot(uint idx)
    {
        slotKind![idx] = SimEntityKind.None;
        slotFaction![idx] = 0;
        slotPrevPosM![idx] = default;

        airframeSetups![idx] = default;
        airframeStates![idx] = default;
        airframePrevVelMps![idx] = default;
        airframeInputs![idx] = default;
        airframeKills![idx] = SubsystemKills.None;

        ordnanceSetups![idx] = default;
        ordnancePrevStates![idx] = default;
        ordnanceStates![idx] = default;
        ordnanceGuidanceStates![idx] = default;
        ordnanceTracks![idx] = default;
        ordnanceSarhStates![idx] = default;
        ordnanceIrStates![idx] = default;
        ordnanceIrDiagnostics![idx] = default;
        ordnanceWarheads![idx] = default;
        ordnanceHasWarhead![idx] = false;
        ordnanceOwners![idx] = default;

        ballisticSetups![idx] = default;
        ballisticStates![idx] = default;
        ballisticOwners![idx] = default;
        pendingDespawn![idx] = false;

        dircmSpecs![idx] = null;
        dircmMounts![idx] = default;
        dircmStates![idx] = default;
        dircmBeams![idx] = default;
        dircmDiagnostics![idx] = default;
        dircmCues![idx] = default;
        dircmEnvironments![idx] = null;
        irEnvironments![idx] = null;
        ClearEoIr4D1Slot(idx);

        ClearRfSlot(idx);
        ClearFusionSlot(idx);
    }

    private void EnsureMultiBody()
    {
        if (!isMultiBody)
        {
            throw new InvalidOperationException("World was not created with CreateMultiBody.");
        }
    }

    internal ulong GetRng1HashForTest() => TerminalLethality.ComputeRngHash(in random[1]);

#if SIM_INVARIANTS
    internal void SetOrdnanceTrackForTest(EntityHandle handle, in OrdnanceTrackEstimate track) =>
        ordnanceTracks![handle.Index] = track;
#endif

    private static void ValidateFinitePlayerInput(in PlayerInput input)
    {
        if (!double.IsFinite(input.BrakeLin) || !double.IsFinite(input.ThrottleLin) ||
            !double.IsFinite(input.PitchLin) || !double.IsFinite(input.RollLin) || !double.IsFinite(input.YawLin))
        {
            throw new ArgumentOutOfRangeException(nameof(input));
        }
    }
}
