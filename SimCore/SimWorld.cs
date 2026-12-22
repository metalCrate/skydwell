using System;
using System.Buffers.Binary;
using System.IO;
using System.Security.Cryptography;
using SimCore.Contracts;

namespace SimCore;

public sealed class SimSnapshot
{
    internal SimSnapshot(SimSnapshotHeader header, SimWorld state)
    {
        Header = header;
        State = state;
    }

    public SimSnapshotHeader Header { get; }
    internal SimWorld State { get; }
}

public sealed partial class SimWorld
{
    private const uint ScaffoldSchemaVersion = 1;
    private const uint FlightSchemaVersion = 2;
    private const uint LaggedFlightSchemaVersion = 3;
    private const uint SpoolFlightSchemaVersion = 4;
    private const uint FuelFlightSchemaVersion = 5;
    private const uint ControlFlightSchemaVersion = 6;
    private const uint DualRegimeFlightSchemaVersion = 19;
    private const uint OrdnanceSchemaVersion = 8;
    private const uint GuidedOrdnanceSchemaVersion = 9;
    private const uint BallisticSchemaVersion = 10;
#if SIM_INVARIANTS
    private const uint BuildId = 2;
#else
    private const uint BuildId = 1;
#endif
    private readonly Xoroshiro128Plus[] random = new Xoroshiro128Plus[2];
    private readonly FlightSetup? flight;
    private readonly OrdnanceSetup? ordnance;
    private readonly BallisticSetup? ballistic;
    private PlayerInput input;
    private FlightState state;
    private OrdnanceState ordnanceState;
    private OrdnanceGuidanceState ordnanceGuidanceState;
    private OrdnanceTrackEstimate ordnanceTrack;
    private BallisticState ballisticState;

    public SimWorld(double dt, ulong seed, int entityCapacity, int eventCapacity, ulong configSetHash)
        : this(dt, seed, entityCapacity, eventCapacity, configSetHash, null, default, null, default)
    {
    }

    internal SimWorld(double dt, ulong seed, int entityCapacity, int eventCapacity, ulong configSetHash,
        FlightSetup? flight, in FlightState initial, OrdnanceSetup? ordnance = null, in OrdnanceState initialOrdnance = default,
        BallisticSetup? ballistic = null, in BallisticState initialBallistic = default, bool applyBallisticDispersion = false)
    {
        if (!double.IsFinite(dt) || dt <= 0)
        {
            throw new ArgumentOutOfRangeException(nameof(dt));
        }

        double capacityKg = flight?.Definition.Fuel?.CapacityKg ?? 0;
        if (flight is not null && !(initial.FuelBurnedKg >= 0 && initial.FuelBurnedKg <= capacityKg))
        {
            throw new ArgumentOutOfRangeException(nameof(initial), "Burned fuel must lie within the tank capacity.");
        }

        this.flight = flight;
        this.ordnance = ordnance;
        this.ballistic = ballistic;
        state = flight is null ? default : FlightDynamics.Prepare(initial);
        ordnanceState = ordnance is null ? default : OrdnanceDynamics.Prepare(in initialOrdnance);
        Dt = dt;
        ConfigSetHash = configSetHash;
        Entities = new EntityPool(entityCapacity);
        Events = new CausalEventRing(eventCapacity);
        var seeds = new SplitMix64(seed);
        for (int index = 0; index < random.Length; index++)
        {
            random[index] = Xoroshiro128Plus.FromSeed(seeds.NextUInt64());
        }

        ballisticState = ballistic is null
            ? default
            : BallisticDynamics.Prepare(ballistic.Value.Definition, in initialBallistic, applyBallisticDispersion, ref random[0]);
    }

    public double Dt { get; }
    public ulong ConfigSetHash { get; }
    public EntityPool Entities { get; }
    public CausalEventRing Events { get; }
    public ulong Tick { get; private set; }
    public Vec3d Position
    {
        get => ballistic is not null ? ballisticState.PositionM
            : ordnance is not null ? ordnanceState.PositionM
            : state.PositionM;
        set
        {
            if (ballistic is not null)
            {
                ballisticState = ballisticState with { PositionM = value };
            }
            else if (ordnance is not null)
            {
                ordnanceState = ordnanceState with { PositionM = value };
            }
            else
            {
                state = state with { PositionM = value };
            }
        }
    }

    // Table variables held at an edge in the last tick. Diagnostic only: not simulation state, not hashed.
    public AeroRanges LastAerodynamicRanges { get; private set; }

    public FlightState AirframeState => flight is null
        ? throw new InvalidOperationException("The world has no configured airframe.")
        : state;

    internal bool HasGuidedOrdnance => ordnance?.Definition.Guidance is not null;

    public OrdnanceState OrdnanceState => ordnance is null
        ? throw new InvalidOperationException("The world has no configured ordnance.")
        : ordnanceState;

    public OrdnanceGuidanceState OrdnanceGuidanceState => ordnance?.Definition.Guidance is null
        ? throw new InvalidOperationException("The world has no configured guided ordnance.")
        : ordnanceGuidanceState;

    public OrdnanceTrackEstimate OrdnanceTrack => ordnance?.Definition.Guidance is null
        ? throw new InvalidOperationException("The world has no configured guided ordnance.")
        : ordnanceTrack;

    /// <summary>
    /// True when the single-body ordnance has no battery budget for another complete
    /// timestep. Multi-body ordnances are despawned at expiry instead.
    /// </summary>
    public bool HasOrdnanceBatteryExpired => ordnance is not null &&
        !ordnance.Value.Definition.HasBatteryBudgetForStep(ordnanceState.FlightTimeS, Dt);

    public BallisticState BallisticState => ballistic is null
        ? throw new InvalidOperationException("The world has no configured ballistic object.")
        : ballisticState;

    public void SetOrdnanceTrack(in OrdnanceTrackEstimate track)
    {
        if (ordnance?.Definition.Guidance is null)
        {
            throw new InvalidOperationException("The world has no configured guided ordnance.");
        }

        if (ordnance.Value.Definition.SarhSeeker is not null)
        {
            throw new InvalidOperationException("A passive SARH ordnance derives its track from its seeker and does not accept injected tracks.");
        }

        if (ordnance.Value.Definition.IrSeeker is not null)
        {
            throw new InvalidOperationException("A passive IR ordnance derives its track from its seeker and does not accept injected tracks.");
        }

        OrdnanceDynamics.ValidateTrackInput(in track, ordnance.Value.Definition.Guidance);
        ordnanceTrack = track;
    }

    /// <summary>
    /// Sets the runtime navigation-sensor jamming mask for the single-body guided ordnance.
    /// Active sensors immediately become <c>InstalledNavSensors &amp; ~JammedMask</c> and the
    /// next guidance tick gates gravity compensation on the resulting VerticalReference bit.
    /// </summary>
    public void SetOrdnanceNavJammedMask(NavSensorMask jammedMask)
    {
        if (ordnance?.Definition.Guidance is null)
        {
            throw new InvalidOperationException("The world has no configured guided ordnance.");
        }

        ValidateNavJammedMask(jammedMask);
        ordnanceGuidanceState = ordnanceGuidanceState with
        {
            JammedMask = (ushort)jammedMask,
            ActiveNavSensors = ordnance.Value.Definition.Guidance.InstalledNavSensors & ~jammedMask,
        };
    }

    private static void ValidateNavJammedMask(NavSensorMask jammedMask)
    {
        if ((jammedMask & ~NavSensorMapping.DefinedMask) != 0)
        {
            throw new ArgumentOutOfRangeException(nameof(jammedMask), "Undefined navigation sensor flag bits.");
        }
    }

    private uint SnapshotSchemaVersion => isMultiBody
        ? (hasDualRegimeAirframe ? MultiBodyDualRegimeSchemaVersion : MultiBodySchemaVersion)
        : ballistic is not null ? BallisticSchemaVersion
        : ordnance is not null
        ? (ordnance.Value.Definition.Guidance is not null ? GuidedOrdnanceSchemaVersion : OrdnanceSchemaVersion)
        : flight is null ? ScaffoldSchemaVersion
        : flight.Value.Definition.HasDualRegimePropulsion ? DualRegimeFlightSchemaVersion
        : flight.Value.Definition.Gear is not null ? 7u
        : flight.Value.Definition.Control is not null ? ControlFlightSchemaVersion
        : flight.Value.Definition.Fuel is not null ? FuelFlightSchemaVersion
        : flight.Value.Definition.ThrustLagS > 0 ? SpoolFlightSchemaVersion
        : flight.Value.Definition.HasTailFlowLag ? LaggedFlightSchemaVersion : FlightSchemaVersion;

    public static SimWorld CreateFlight(double dt, ulong seed, int entityCapacity, int eventCapacity,
        SimDefSet assets, string airframePath, string atmospherePath, in FlightState initial, string? terrainPath = null)
    {
        ArgumentNullException.ThrowIfNull(assets);
        string frameKey = SimDef.NormalizePackPath(airframePath);
        string airKey = SimDef.NormalizePackPath(atmospherePath);
        if (!assets.Airframes.TryGetValue(frameKey, out var airframe) || !assets.Atmospheres.TryGetValue(airKey, out var atmosphere))
        {
            throw new ArgumentException("The specified airframe and atmosphere must be present in the loaded pack set.");
        }

        var setup = new FlightSetup(airframe, atmosphere, frameKey, airKey);
        if (terrainPath is not null)
        {
            string groundKey = SimDef.NormalizePackPath(terrainPath);
            if (!assets.Terrains.TryGetValue(groundKey, out var ground))
            {
                throw new ArgumentException("The specified terrain must be present in the loaded pack set.", nameof(terrainPath));
            }

            // An airframe that ignores the ground keeps the same replay state with or without it.
            if (airframe.GroundEffect is not null || airframe.Gear is not null)
            {
                setup = setup with { Terrain = ground, TerrainPath = groundKey };
            }
        }

        return new SimWorld(dt, seed, entityCapacity, eventCapacity, assets.ConfigSetHash, setup, in initial);
    }

    public static SimWorld CreateOrdnance(double dt, ulong seed, int entityCapacity, int eventCapacity,
        SimDefSet assets, string ordnancePath, string atmospherePath, in OrdnanceState initial)
    {
        ArgumentNullException.ThrowIfNull(assets);
        string ordnanceKey = SimDef.NormalizePackPath(ordnancePath);
        string airKey = SimDef.NormalizePackPath(atmospherePath);
        if (!assets.Ordnances.TryGetValue(ordnanceKey, out var ordnanceDef) ||
            !assets.Atmospheres.TryGetValue(airKey, out var atmosphere))
        {
            throw new ArgumentException("The specified ordnance and atmosphere must be present in the loaded pack set.");
        }

        var setup = new OrdnanceSetup(ordnanceDef, atmosphere, ordnanceKey, airKey);
        var world = new SimWorld(dt, seed, entityCapacity, eventCapacity, assets.ConfigSetHash, null, default, setup, in initial);
        if (ordnanceDef.Guidance is { } guidance)
        {
            world.ordnanceGuidanceState = world.ordnanceGuidanceState with
            {
                ActiveNavSensors = guidance.InstalledNavSensors,
            };
        }

        return world;
    }

    public static SimWorld CreateBallistic(double dt, ulong seed, int entityCapacity, int eventCapacity,
        SimDefSet assets, string ballisticPath, string atmospherePath, in BallisticState initial, bool applyDispersion = false)
    {
        ArgumentNullException.ThrowIfNull(assets);
        string ballisticKey = SimDef.NormalizePackPath(ballisticPath);
        string airKey = SimDef.NormalizePackPath(atmospherePath);
        if (!assets.Ballistics.TryGetValue(ballisticKey, out var ballisticDef) ||
            !assets.Atmospheres.TryGetValue(airKey, out var atmosphere))
        {
            throw new ArgumentException("The specified ballistic asset and atmosphere must be present in the loaded pack set.");
        }

        var setup = new BallisticSetup(ballisticDef, atmosphere, ballisticKey, airKey);
        return new SimWorld(dt, seed, entityCapacity, eventCapacity, assets.ConfigSetHash,
            null, default, null, default, setup, in initial, applyDispersion);
    }

    public static void AdvanceSteps(ref SimWorld world, in PlayerInput input, int steps, double dt)
    {
        ArgumentOutOfRangeException.ThrowIfNegative(steps);
        ArgumentOutOfRangeException.ThrowIfNotEqual(dt, world.Dt);

        if (steps > 0 &&
            (!double.IsFinite(input.BrakeLin) || !double.IsFinite(input.ThrottleLin) || !double.IsFinite(input.PitchLin) ||
            !double.IsFinite(input.RollLin) || !double.IsFinite(input.YawLin)))
        {
            throw new ArgumentOutOfRangeException(nameof(input));
        }

        for (int index = 0; index < steps; index++)
        {
            world.IngestInputsAndAI(in input);
            world.StepAtmosphereAndKinematics();
            world.ResolveFuzesAndLethality();
            world.PublishSignalBuses();
            world.StepSensorsAndTrackers();
            world.FlushLifecycleAndLog();
        }
    }

    private void IngestInputsAndAI(in PlayerInput nextInput) => input = nextInput;

    private void StepAtmosphereAndKinematics()
    {
        if (isMultiBody)
        {
            StepMultiBodyKinematics();
            return;
        }

        if (ballistic is not null)
        {
            ballisticState = BallisticDynamics.Step(ballistic.Value, in ballisticState, Tick * Dt, Dt);
            return;
        }

        if (ordnance is not null)
        {
            if (HasOrdnanceBatteryExpired)
            {
                return;
            }

            if (ordnance.Value.Definition.Guidance is not null)
            {
                ordnanceState = OrdnanceDynamics.StepGuided(
                    ordnance.Value,
                    in ordnanceState,
                    in ordnanceGuidanceState,
                    in ordnanceTrack,
                    Tick * Dt,
                    Dt,
                    out ordnanceGuidanceState);
            }
            else
            {
                ordnanceState = OrdnanceDynamics.Step(ordnance.Value, in ordnanceState, Tick * Dt, Dt);
            }

            return;
        }

        if (flight is not null)
        {
            state = FlightDynamics.Step(flight.Value, state, input, Tick * Dt, Dt, out AeroRanges outOfRange);
            LastAerodynamicRanges = outOfRange;
            return;
        }

        double clampedThrottle = Math.Clamp(input.ThrottleLin, 0.0, 1.0);
        double sample = (random[0].NextUInt64() >> 11) * (1.0 / (1UL << 53));
        Position = new Vec3d(Position.X + (clampedThrottle + sample) * Dt, Position.Y, Position.Z);
    }

    private void ResolveFuzesAndLethality()
    {
        if (isMultiBody)
        {
            ResolveMultiBodyFuzesAndLethality();
        }
    }
    private void PublishSignalBuses()
    {
        if (isMultiBody)
        {
            PublishMultiBodySignalBuses();
        }
    }

    private void StepSensorsAndTrackers()
    {
        if (isMultiBody)
        {
            StepMultiBodySensorsAndTrackers();
        }
    }

    private void FlushLifecycleAndLog()
    {
        if (isMultiBody)
        {
            FlushMultiBodyLifecycle();
        }

#if SIM_INVARIANTS
        if (isMultiBody)
        {
            CheckMultiBodyInvariants();
        }
        else if (!double.IsFinite(Position.X) || !double.IsFinite(Position.Y) || !double.IsFinite(Position.Z))
        {
            throw new InvalidOperationException("Nonfinite synthetic position.");
        }

        if (flight is not null)
        {
            RequireFiniteVec3(state.PositionM, "Nonfinite flight position.");
            RequireFiniteVec3(state.VelocityMps, "Nonfinite flight velocity.");
            RequireUnitQuat(state.BodyToWorld, "Invalid flight attitude quaternion.");
            RequireFiniteVec3(state.BodyRatesRadps, "Nonfinite flight body rates.");
            if (!double.IsFinite(state.FuelBurnedKg) || state.FuelBurnedKg < 0.0 ||
                FlightDynamics.Mass(flight.Value.Definition, state.FuelBurnedKg).MassKg <= 0.0)
            {
                throw new InvalidOperationException("Invalid flight mass or fuel state.");
            }

            if (!double.IsFinite(state.Thrust.ThrottleLin))
            {
                throw new InvalidOperationException("Nonfinite flight thrust state.");
            }
        }

        if (ordnance is not null)
        {
            RequireFiniteVec3(ordnanceState.PositionM, "Nonfinite ordnance position.");
            RequireFiniteVec3(ordnanceState.VelocityMps, "Nonfinite ordnance velocity.");
            RequireUnitQuat(ordnanceState.BodyToWorld, "Invalid ordnance attitude quaternion.");
            RequireFiniteVec3(ordnanceState.BodyRatesRadps, "Nonfinite ordnance body rates.");
            if (!double.IsFinite(ordnanceState.FlightTimeS) || ordnanceState.FlightTimeS < 0.0 ||
                ordnance.Value.Definition.EvaluateMassKg(ordnanceState.FlightTimeS) <= 0.0)
            {
                throw new InvalidOperationException("Invalid ordnance mass or flight time.");
            }

            if (ordnance.Value.Definition.Guidance is not null &&
                (!double.IsFinite(ordnanceGuidanceState.FinPitchRad) ||
                 !double.IsFinite(ordnanceGuidanceState.FinYawRad) ||
                 !double.IsFinite(ordnanceGuidanceState.TvcPitchRad) ||
                 !double.IsFinite(ordnanceGuidanceState.TvcYawRad) ||
                 !double.IsFinite(ordnanceGuidanceState.GuidanceElapsedS) ||
                 !double.IsFinite(ordnanceGuidanceState.AnalogFilteredLosRateWorld.X) ||
                 !double.IsFinite(ordnanceGuidanceState.AnalogFilteredLosRateWorld.Y) ||
                 !double.IsFinite(ordnanceGuidanceState.AnalogFilteredLosRateWorld.Z)))
            {
                throw new InvalidOperationException("Nonfinite ordnance guidance state.");
            }

            if (ordnance.Value.Definition.Guidance is not null)
            {
                RequireValidGuidanceExtension(ordnanceGuidanceState, ordnance.Value.Definition.Guidance);
                RequireValidOrdnanceTrack(in ordnanceTrack, ordnance.Value.Definition.Guidance);
            }
        }

        if (ballistic is not null)
        {
            RequireFiniteVec3(ballisticState.PositionM, "Nonfinite ballistic position.");
            RequireFiniteVec3(ballisticState.VelocityMps, "Nonfinite ballistic velocity.");
            if (!double.IsFinite(ballisticState.FlightTimeS) || ballisticState.FlightTimeS < 0.0 ||
                !double.IsFinite(ballisticState.Intensity) || ballisticState.Intensity < 0.0 ||
                ballistic.Value.Definition.MassKg <= 0.0)
            {
                throw new InvalidOperationException("Invalid ballistic state.");
            }
        }
#endif
        Tick++;
    }

#if SIM_INVARIANTS
    internal void SetFlightStateForTest(in FlightState next) => state = next;
    internal void SetOrdnanceTrackForTest(in OrdnanceTrackEstimate next) => ordnanceTrack = next;
    internal void FlushLifecycleAndLogForTest() => FlushLifecycleAndLog();

    private static void RequireValidOrdnanceTrack(
        in OrdnanceTrackEstimate track,
        OrdnanceGuidanceDefinition? guidance)
    {
        if (track.Kind is not (OrdnanceTrackKind.Cartesian3D or OrdnanceTrackKind.AngleRateOnly))
        {
            throw new InvalidOperationException("Invalid ordnance track kind.");
        }

        if (!track.Valid || track.Kind != OrdnanceTrackKind.AngleRateOnly)
        {
            return;
        }

        if (!double.IsFinite(track.LosDirWorld.X) || !double.IsFinite(track.LosDirWorld.Y) ||
            !double.IsFinite(track.LosDirWorld.Z) || !double.IsFinite(track.LosRateRadpsWorld.X) ||
            !double.IsFinite(track.LosRateRadpsWorld.Y) || !double.IsFinite(track.LosRateRadpsWorld.Z) ||
            !double.IsFinite(track.ClosingSpeedMps) || !double.IsFinite(track.EstimatedTimeToGoS) ||
            track.EstimatedTimeToGoS < 0.0)
        {
            throw new InvalidOperationException("Nonfinite ordnance angle-rate track.");
        }

        if (track.ClosingSpeedSource is not (ClosingSpeedSource.None or ClosingSpeedSource.MeasuredDoppler or
            ClosingSpeedSource.NominalConstant or ClosingSpeedSource.InsOrOpticalExpansion))
        {
            throw new InvalidOperationException("Undefined ordnance closing speed source.");
        }

        double normSq = (track.LosDirWorld.X * track.LosDirWorld.X) +
            (track.LosDirWorld.Y * track.LosDirWorld.Y) +
            (track.LosDirWorld.Z * track.LosDirWorld.Z);
        if (!double.IsFinite(normSq) || Math.Abs(normSq - 1.0) > 1e-6)
        {
            throw new InvalidOperationException("Invalid ordnance angle-rate track LOS direction.");
        }

        if (!OrdnanceDynamics.AngleRateTrackHasUsablePnClosure(in track, guidance))
        {
            throw new InvalidOperationException(
                "Angle-rate PN guidance requires a positive measured or nominal closing speed.");
        }
    }

    private static void RequireValidGuidanceExtension(
        in OrdnanceGuidanceState state,
        OrdnanceGuidanceDefinition guidance)
    {
        if ((state.ActiveNavSensors & ~NavSensorMapping.DefinedMask) != 0 ||
            (((NavSensorMask)state.JammedMask) & ~NavSensorMapping.DefinedMask) != 0)
        {
            throw new InvalidOperationException("Undefined navigation sensor flag bits in guidance state.");
        }

        NavSensorMask expectedActive = guidance.InstalledNavSensors & ~(NavSensorMask)state.JammedMask;
        if (state.ActiveNavSensors != expectedActive)
        {
            throw new InvalidOperationException("Active navigation sensors disagree with installed and jammed masks.");
        }
    }

    private static void RequireFiniteVec3(Vec3d v, string message)
    {
        if (!double.IsFinite(v.X) || !double.IsFinite(v.Y) || !double.IsFinite(v.Z))
        {
            throw new InvalidOperationException(message);
        }
    }

    private static void RequireUnitQuat(Quatd q, string message)
    {
        if (!double.IsFinite(q.X) || !double.IsFinite(q.Y) || !double.IsFinite(q.Z) || !double.IsFinite(q.W))
        {
            throw new InvalidOperationException(message);
        }

        double normSq = (q.X * q.X) + (q.Y * q.Y) + (q.Z * q.Z) + (q.W * q.W);
        if (Math.Abs(normSq - 1.0) > 1e-6)
        {
            throw new InvalidOperationException(message);
        }
    }
#endif

    public static SimSnapshot CaptureSnapshot(in SimWorld world)
    {
        SimWorld copy = world.isMultiBody
            ? CreateMultiBody(world.Dt, 0, world.Entities.Generations.Length, world.Events.Entries.Length, world.ConfigSetHash,
                world.TrackPoolCapacity)
            : new SimWorld(world.Dt, 0, world.Entities.Generations.Length, world.Events.Entries.Length,
                world.ConfigSetHash, world.flight, world.state, world.ordnance, world.ordnanceState,
                world.ballistic, world.ballisticState);
        world.CopyTo(copy);
        return new SimSnapshot(new SimSnapshotHeader
        {
            SchemaVersion = world.SnapshotSchemaVersion,
            BuildId = BuildId,
            Tick = world.Tick,
            ConfigSetHash = world.ConfigSetHash,
            RngStateHash = world.ComputeRngStateHash(),
        }, copy);
    }

    public static bool TryRestoreSnapshot(in SimSnapshot snapshot, ref SimWorld world)
    {
        SimSnapshotHeader header = snapshot.Header;
        bool schemaMatches = header.SchemaVersion == world.SnapshotSchemaVersion ||
            (world.isMultiBody && world.HasNoOccupiedEntities() &&
             header.SchemaVersion is MultiBodySchemaVersion or MultiBodyDualRegimeSchemaVersion &&
             header.SchemaVersion == snapshot.State.SnapshotSchemaVersion);
        if (!schemaMatches || header.BuildId != BuildId ||
            header.ConfigSetHash != world.ConfigSetHash || header.Tick != snapshot.State.Tick ||
            header.RngStateHash != snapshot.State.ComputeRngStateHash() || !snapshot.State.IsCompatible(world))
        {
            return false;
        }

        snapshot.State.CopyTo(world);
        return true;
    }

    private bool HasNoOccupiedEntities()
    {
        for (int index = 0; index < Entities.Occupied.Length; index++)
        {
            if (Entities.Occupied[index])
            {
                return false;
            }
        }

        return true;
    }

    public static void CloneForScratch(in SimWorld src, ref SimWorld dst)
    {
        ArgumentNullException.ThrowIfNull(dst);
        if (ReferenceEquals(src, dst) || !src.IsCompatible(dst))
        {
            throw new ArgumentException("Scratch storage must be distinct and compatible.", nameof(dst));
        }

        src.CopyTo(dst);
    }

    private bool IsCompatible(SimWorld other) =>
        isMultiBody == other.isMultiBody &&
        Dt == other.Dt && ConfigSetHash == other.ConfigSetHash &&
        (isMultiBody
            ? hasDualRegimeAirframe || !other.hasDualRegimeAirframe
            : SnapshotSchemaVersion == other.SnapshotSchemaVersion) &&
        Entities.Generations.Length == other.Entities.Generations.Length &&
        Events.Entries.Length == other.Events.Entries.Length &&
        TrackPoolCapacity == other.TrackPoolCapacity &&
        string.Equals(flight?.AirframePath, other.flight?.AirframePath, StringComparison.Ordinal) &&
        string.Equals(flight?.AtmospherePath, other.flight?.AtmospherePath, StringComparison.Ordinal) &&
        string.Equals(flight?.TerrainPath, other.flight?.TerrainPath, StringComparison.Ordinal) &&
        string.Equals(ordnance?.OrdnancePath, other.ordnance?.OrdnancePath, StringComparison.Ordinal) &&
        string.Equals(ordnance?.AtmospherePath, other.ordnance?.AtmospherePath, StringComparison.Ordinal) &&
        string.Equals(ballistic?.BallisticPath, other.ballistic?.BallisticPath, StringComparison.Ordinal) &&
        string.Equals(ballistic?.AtmospherePath, other.ballistic?.AtmospherePath, StringComparison.Ordinal) &&
        (!isMultiBody || (string.Equals(rfTerrainPath, other.rfTerrainPath, StringComparison.Ordinal) &&
            (rfTerrainPath is not null || (rfTerrainIsDefault && other.rfTerrainIsDefault) || ReferenceEquals(rfTerrain, other.rfTerrain))));

    private void CopyTo(SimWorld destination)
    {
        destination.Tick = Tick;
        destination.state = state;
        destination.ordnanceState = ordnanceState;
        destination.ordnanceGuidanceState = ordnanceGuidanceState;
        destination.ordnanceTrack = ordnanceTrack;
        destination.ballisticState = ballisticState;
        destination.input = input;
        destination.LastAerodynamicRanges = LastAerodynamicRanges;
        random.CopyTo(destination.random, 0);
        Entities.Generations.CopyTo(destination.Entities.Generations, 0);
        Entities.Occupied.CopyTo(destination.Entities.Occupied, 0);
        Events.Entries.CopyTo(destination.Events.Entries, 0);
        destination.Events.Head = Events.Head;
        destination.Events.Count = Events.Count;
        destination.Events.DroppedEventCount = Events.DroppedEventCount;
        if (isMultiBody)
        {
            CopyMultiBodyTo(destination);
        }
    }

    private ulong ComputeRngStateHash()
    {
        Span<byte> bytes = stackalloc byte[32];
        for (int index = 0; index < random.Length; index++)
        {
            BinaryPrimitives.WriteUInt64LittleEndian(bytes[(16 * index)..], random[index].State0);
            BinaryPrimitives.WriteUInt64LittleEndian(bytes[(16 * index + 8)..], random[index].State1);
        }

        Span<byte> digest = stackalloc byte[32];
        SHA256.HashData(bytes, digest);
        return BinaryPrimitives.ReadUInt64BigEndian(digest);
    }

    public static void ComputeStateHash(in SimWorld world, Span<byte> destination)
    {
        if (destination.Length < 32)
        {
            throw new ArgumentException("SHA-256 requires 32 bytes.", nameof(destination));
        }

        using var buffer = new MemoryStream();
        using var writer = new BinaryWriter(buffer);
        writer.Write(world.Dt);
        writer.Write(world.ConfigSetHash);
        writer.Write(world.Tick);
        writer.Write(world.Position.X);
        writer.Write(world.Position.Y);
        writer.Write(world.Position.Z);
        writer.Write(world.input.PitchLin);
        writer.Write(world.input.RollLin);
        writer.Write(world.input.YawLin);
        writer.Write(world.input.ThrottleLin);
        if (world.flight?.Definition.Gear is not null)
        {
            writer.Write(world.input.BrakeLin);
            writer.Write(world.input.GearDown);
        }

        writer.Write(world.input.RadarMode);
        writer.Write(world.input.EwMode);
        writer.Write(world.input.WeaponRelease);
        foreach (Xoroshiro128Plus stream in world.random)
        {
            writer.Write(stream.State0);
            writer.Write(stream.State1);
        }

        writer.Write(world.Entities.Generations.Length);
        for (int index = 0; index < world.Entities.Generations.Length; index++)
        {
            writer.Write(world.Entities.Generations[index]);
            writer.Write(world.Entities.Occupied[index]);
        }

        writer.Write(world.Events.Head);
        writer.Write(world.Events.Count);
        writer.Write(world.Events.DroppedEventCount);
        writer.Write(world.Events.Entries.Length);
        foreach (CausalEvent entry in world.Events.Entries)
        {
            writer.Write(entry.Tick);
            writer.Write((ushort)entry.Code);
            writer.Write((ushort)entry.Reason);
            writer.Write(entry.Subject.Raw);
            writer.Write(entry.Target.Raw);
        }

        if (world.flight is { } flightSetup)
        {
            writer.Write(world.SnapshotSchemaVersion);
            writer.Write(flightSetup.AirframePath);
            writer.Write(flightSetup.AtmospherePath);
            if (flightSetup.TerrainPath is { } terrainPath)
            {
                writer.Write(terrainPath);
            }

            WriteVector(writer, world.state.VelocityMps);
            Quatd attitude = world.state.BodyToWorld;
            writer.Write(attitude.X);
            writer.Write(attitude.Y);
            writer.Write(attitude.Z);
            writer.Write(attitude.W);
            WriteVector(writer, world.state.BodyRatesRadps);
            bool hasControl = flightSetup.Definition.Control is not null;
            bool hasFuel = hasControl || flightSetup.Definition.Fuel is not null;
            bool hasSpool = hasFuel || flightSetup.Definition.ThrustLagS > 0;
            if (hasSpool || flightSetup.Definition.HasTailFlowLag)
            {
                WriteTailFlow(writer, world.state.TailFlow.Horizontal);
                WriteTailFlow(writer, world.state.TailFlow.Vertical);
            }

            if (hasSpool)
            {
                writer.Write(world.state.Thrust.Initialized);
                writer.Write(world.state.Thrust.ThrottleLin);
            }

            if (hasFuel)
            {
                writer.Write(world.state.FuelBurnedKg);
            }

            if (hasControl)
            {
                ControlState control = world.state.Control;
                writer.Write(control.Initialized);
                writer.Write(control.PitchLin);
                writer.Write(control.RollLin);
                writer.Write(control.YawLin);
                writer.Write(control.PitchIntegralLin);
                writer.Write(control.LoadFactorLin);
            }

            if (flightSetup.Definition.HasDualRegimePropulsion)
            {
                WriteDualRegimeEngine(writer, world.state.Engine);
            }
        }
        else if (world.ordnance is { } ordnanceSetup)
        {
            writer.Write(world.SnapshotSchemaVersion);
            writer.Write(ordnanceSetup.OrdnancePath);
            writer.Write(ordnanceSetup.AtmospherePath);
            WriteVector(writer, world.ordnanceState.VelocityMps);
            Quatd attitude = world.ordnanceState.BodyToWorld;
            writer.Write(attitude.X);
            writer.Write(attitude.Y);
            writer.Write(attitude.Z);
            writer.Write(attitude.W);
            WriteVector(writer, world.ordnanceState.BodyRatesRadps);
            writer.Write(world.ordnanceState.FlightTimeS);
            if (ordnanceSetup.Definition.Guidance is not null)
            {
                WriteVector(writer, world.ordnanceState.PositionM);
                writer.Write(world.ordnanceGuidanceState.FinPitchRad);
                writer.Write(world.ordnanceGuidanceState.FinYawRad);
                writer.Write(world.ordnanceGuidanceState.TvcPitchRad);
                writer.Write(world.ordnanceGuidanceState.TvcYawRad);
                writer.Write(world.ordnanceGuidanceState.GuidanceElapsedS);
                writer.Write(world.ordnanceGuidanceState.CmdRatePitchRadps);
                writer.Write(world.ordnanceGuidanceState.CmdRateYawRadps);
                writer.Write(world.ordnanceGuidanceState.GuidanceInitialized);
                writer.Write(world.ordnanceGuidanceState.HobsLatched);
                WriteGuidanceExtensionHash(writer, in world.ordnanceGuidanceState, ordnanceSetup.Definition.Guidance);
                WriteOrdnanceTrackHash(writer, in world.ordnanceTrack);
            }
        }
        else if (world.ballistic is { } ballisticSetup)
        {
            writer.Write(world.SnapshotSchemaVersion);
            writer.Write(ballisticSetup.BallisticPath);
            writer.Write(ballisticSetup.AtmospherePath);
            WriteVector(writer, world.ballisticState.PositionM);
            WriteVector(writer, world.ballisticState.VelocityMps);
            writer.Write(world.ballisticState.FlightTimeS);
            writer.Write(world.ballisticState.Active);
            writer.Write(world.ballisticState.Intensity);
        }
        else if (world.isMultiBody)
        {
            WriteMultiBodyHash(in world, writer);
        }

        SHA256.HashData(buffer.GetBuffer().AsSpan(0, (int)buffer.Length), destination);
    }


    private static void WriteTailFlow(BinaryWriter writer, TailFlowSample tail)
    {
        writer.Write(tail.Initialized);
        writer.Write(tail.IncidenceRad);
    }

    internal static void WriteDualRegimeEngine(BinaryWriter writer, in DualRegimeState engine)
    {
        writer.Write(engine.DryPowerFrac);
        writer.Write(engine.AbPowerFrac);
    }

    private static void WriteOrdnanceTrackHash(BinaryWriter writer, in OrdnanceTrackEstimate track)
    {
        writer.Write(track.Valid);
        WriteVector(writer, track.PositionM);
        WriteVector(writer, track.VelocityMps);
        WriteVector(writer, track.AccelerationMps2);
        if (track.Kind != OrdnanceTrackKind.Cartesian3D ||
            track.LosDirWorld.X != 0.0 || track.LosDirWorld.Y != 0.0 || track.LosDirWorld.Z != 0.0 ||
            track.LosRateRadpsWorld.X != 0.0 || track.LosRateRadpsWorld.Y != 0.0 ||
            track.LosRateRadpsWorld.Z != 0.0 || track.ClosingSpeedMps != 0.0 ||
            track.EstimatedTimeToGoS != 0.0)
        {
            writer.Write((byte)track.Kind);
            WriteVector(writer, track.LosDirWorld);
            WriteVector(writer, track.LosRateRadpsWorld);
            writer.Write(track.ClosingSpeedMps);
            if (track.ClosingSpeedSource != ClosingSpeedSource.None)
            {
                writer.Write((byte)track.ClosingSpeedSource);
            }

            if (track.EstimatedTimeToGoS != 0.0)
            {
                writer.Write(track.EstimatedTimeToGoS);
            }
        }
    }

    /// <summary>
    /// Hashes the additive Phase 4B guidance-loop state only when it differs from the
    /// pre-4B legacy default. Legacy packs and tracks therefore keep their exact SHA-256
    /// state hash while analog filters, nav-sensor masks and jammed masks are fully covered.
    /// </summary>
    private static void WriteGuidanceExtensionHash(
        BinaryWriter writer,
        in OrdnanceGuidanceState state,
        OrdnanceGuidanceDefinition guidance)
    {
        bool extended = state.AnalogLosRateFilterInitialized ||
            state.AnalogFilteredLosRateWorld.X != 0.0 || state.AnalogFilteredLosRateWorld.Y != 0.0 ||
            state.AnalogFilteredLosRateWorld.Z != 0.0 ||
            state.JammedMask != 0 ||
            state.ActiveNavSensors != guidance.InstalledNavSensors;
        if (extended)
        {
            writer.Write(state.AnalogLosRateFilterInitialized);
            WriteVector(writer, state.AnalogFilteredLosRateWorld);
            writer.Write((ushort)state.ActiveNavSensors);
            writer.Write(state.JammedMask);
        }
    }

    private static void WriteVector(BinaryWriter writer, Vec3d value)
    {
        writer.Write(value.X);
        writer.Write(value.Y);
        writer.Write(value.Z);
    }
}
