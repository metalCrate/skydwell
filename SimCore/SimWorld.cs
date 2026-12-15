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

public sealed class SimWorld
{
    private const uint ScaffoldSchemaVersion = 1;
    private const uint FlightSchemaVersion = 2;
    private const uint LaggedFlightSchemaVersion = 3;
    private const uint SpoolFlightSchemaVersion = 4;
    private const uint FuelFlightSchemaVersion = 5;
    private const uint ControlFlightSchemaVersion = 6;
    private const uint OrdnanceSnapshotSchemaVersion = 8;
    private const uint GuidedOrdnanceSnapshotSchemaVersion = 10;
#if SIM_INVARIANTS
    private const uint BuildId = 2;
#else
    private const uint BuildId = 1;
#endif
    private readonly Xoroshiro128Plus[] random = new Xoroshiro128Plus[2];
    private readonly FlightSetup? flight;
    private readonly OrdnanceSetup? ordnance;
    private PlayerInput input;
    private FlightState state;
    private OrdnanceState ordnanceState;
    private OrdnanceTargetTrack targetTrack;

    public SimWorld(double dt, ulong seed, int entityCapacity, int eventCapacity, ulong configSetHash)
        : this(dt, seed, entityCapacity, eventCapacity, configSetHash, null, default)
    {
    }

    internal SimWorld(double dt, ulong seed, int entityCapacity, int eventCapacity, ulong configSetHash,
        FlightSetup? flight, in FlightState initial)
        : this(dt, seed, entityCapacity, eventCapacity, configSetHash, flight, in initial, null, default)
    {
    }

    internal SimWorld(double dt, ulong seed, int entityCapacity, int eventCapacity, ulong configSetHash,
        FlightSetup? flight, in FlightState initial, OrdnanceSetup? ordnance, in OrdnanceState ordnanceInitial)
    {
        if (flight is not null && ordnance is not null)
        {
            throw new ArgumentException("A world holds either an airframe or an ordnance body.");
        }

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
        state = flight is null ? default : FlightDynamics.Prepare(initial);
        ordnanceState = ordnance is null ? default : OrdnanceDynamics.Prepare(ordnance.Definition, ordnanceInitial);
        Dt = dt;
        ConfigSetHash = configSetHash;
        Entities = new EntityPool(entityCapacity);
        Events = new CausalEventRing(eventCapacity);
        var seeds = new SplitMix64(seed);
        for (int index = 0; index < random.Length; index++)
        {
            random[index] = Xoroshiro128Plus.FromSeed(seeds.NextUInt64());
        }
    }

    public double Dt { get; }
    public ulong ConfigSetHash { get; }
    public EntityPool Entities { get; }
    public CausalEventRing Events { get; }
    public ulong Tick { get; private set; }
    public Vec3d Position
    {
        get => ordnance is not null ? ordnanceState.PositionM : state.PositionM;
        set
        {
            if (ordnance is not null)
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

    public OrdnanceState Ordnance => ordnance is null
        ? throw new InvalidOperationException("The world has no configured ordnance.")
        : ordnanceState;

    public OrdnanceTargetTrack TargetTrack => ordnance?.Definition.Guidance is null
        ? throw new InvalidOperationException("The world has no guided ordnance.")
        : targetTrack;

    public void SetOrdnanceTargetTrack(in OrdnanceTargetTrack track)
    {
        if (ordnance?.Definition.Guidance is null)
        {
            throw new InvalidOperationException("The world has no guided ordnance.");
        }

        if (!AtmosphereService.IsFinite(track.PositionM) || !AtmosphereService.IsFinite(track.VelocityMps) ||
            !AtmosphereService.IsFinite(track.AccelerationMps2))
        {
            throw new ArgumentOutOfRangeException(nameof(track), "Track values must be finite.");
        }

        targetTrack = track;
    }

    private uint SnapshotSchemaVersion => ordnance is not null
        ? ordnance.Definition.Guidance is null ? OrdnanceSnapshotSchemaVersion : GuidedOrdnanceSnapshotSchemaVersion
        : flight is null ? ScaffoldSchemaVersion
        : flight.Definition.Gear is not null ? 7u
        : flight.Definition.Control is not null ? ControlFlightSchemaVersion
        : flight.Definition.Fuel is not null ? FuelFlightSchemaVersion
        : flight.Definition.ThrustLagS > 0 ? SpoolFlightSchemaVersion
        : flight.Definition.HasTailFlowLag ? LaggedFlightSchemaVersion : FlightSchemaVersion;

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
        string frameKey = SimDef.NormalizePackPath(ordnancePath);
        string airKey = SimDef.NormalizePackPath(atmospherePath);
        if (!assets.Ordnances.TryGetValue(frameKey, out var definition) ||
            !assets.Atmospheres.TryGetValue(airKey, out var atmosphere))
        {
            throw new ArgumentException("The specified ordnance and atmosphere must be present in the loaded pack set.");
        }

        var setup = new OrdnanceSetup(definition, atmosphere, frameKey, airKey);
        return new SimWorld(dt, seed, entityCapacity, eventCapacity, assets.ConfigSetHash, null, default, setup, in initial);
    }

    public static SimWorld CreateOrdnance(double dt, ulong seed, int entityCapacity, int eventCapacity,
        SimDefSet assets, string ordnancePath, string atmospherePath, in OrdnanceState initial,
        in OrdnanceTargetTrack track)
    {
        SimWorld world = CreateOrdnance(dt, seed, entityCapacity, eventCapacity, assets, ordnancePath, atmospherePath,
            initial);
        world.SetOrdnanceTargetTrack(track);
        return world;
    }

    public static void AdvanceSteps(ref SimWorld world, in PlayerInput input, int steps, double dt)
    {
        ArgumentOutOfRangeException.ThrowIfNegative(steps);
        ArgumentOutOfRangeException.ThrowIfNotEqual(dt, world.Dt);

        if (steps > 0 && world.flight is not null &&
            (!double.IsFinite(input.BrakeLin) || !double.IsFinite(input.ThrottleLin) || !double.IsFinite(input.PitchLin) ||
            !double.IsFinite(input.RollLin) || !double.IsFinite(input.YawLin)))
        {
            throw new ArgumentOutOfRangeException(nameof(input));
        }

        for (int index = 0; index < steps; index++)
        {
            world.IngestInputsAndAI(in input);
            world.StepAtmosphereAndKinematics();
            ResolveFuzesAndLethality();
            PublishSignalBuses();
            StepSensorsAndTrackers();
            world.FlushLifecycleAndLog();
        }
    }

    private void IngestInputsAndAI(in PlayerInput nextInput) => input = nextInput;

    private void StepAtmosphereAndKinematics()
    {
        if (flight is not null)
        {
            state = FlightDynamics.Step(flight, state, input, Tick * Dt, Dt, out AeroRanges outOfRange);
            LastAerodynamicRanges = outOfRange;
            return;
        }

        if (ordnance is not null)
        {
            ordnanceState = OrdnanceDynamics.Step(ordnance, ordnanceState, Tick * Dt, Dt, targetTrack);
            return;
        }

        double sample = (random[0].NextUInt64() >> 11) * (1.0 / (1UL << 53));
        Position = new Vec3d(Position.X + (input.ThrottleLin + sample) * Dt, Position.Y, Position.Z);
    }

    private static void ResolveFuzesAndLethality() { }
    private static void PublishSignalBuses() { }
    private static void StepSensorsAndTrackers() { }

    private void FlushLifecycleAndLog()
    {
#if SIM_INVARIANTS
        if (!double.IsFinite(Position.X) || !double.IsFinite(Position.Y) || !double.IsFinite(Position.Z))
        {
            throw new InvalidOperationException("Nonfinite synthetic position.");
        }
#endif
        Tick++;
    }

    public static SimSnapshot CaptureSnapshot(in SimWorld world)
    {
        var copy = new SimWorld(world.Dt, 0, world.Entities.Generations.Length, world.Events.Entries.Length,
            world.ConfigSetHash, world.flight, world.state, world.ordnance, world.ordnanceState);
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
        if (header.SchemaVersion != world.SnapshotSchemaVersion || header.BuildId != BuildId ||
            header.ConfigSetHash != world.ConfigSetHash || header.Tick != snapshot.State.Tick ||
            header.RngStateHash != snapshot.State.ComputeRngStateHash() || !snapshot.State.IsCompatible(world))
        {
            return false;
        }

        snapshot.State.CopyTo(world);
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
        Dt == other.Dt && ConfigSetHash == other.ConfigSetHash && SnapshotSchemaVersion == other.SnapshotSchemaVersion &&
        Entities.Generations.Length == other.Entities.Generations.Length &&
        Events.Entries.Length == other.Events.Entries.Length &&
        string.Equals(flight?.AirframePath, other.flight?.AirframePath, StringComparison.Ordinal) &&
        string.Equals(flight?.AtmospherePath, other.flight?.AtmospherePath, StringComparison.Ordinal) &&
        string.Equals(flight?.TerrainPath, other.flight?.TerrainPath, StringComparison.Ordinal) &&
        (ordnance is null) == (other.ordnance is null) &&
        string.Equals(ordnance?.OrdnancePath, other.ordnance?.OrdnancePath, StringComparison.Ordinal) &&
        string.Equals(ordnance?.AtmospherePath, other.ordnance?.AtmospherePath, StringComparison.Ordinal);

    private void CopyTo(SimWorld destination)
    {
        destination.Tick = Tick;
        destination.state = state;
        // Snapshots and scratch clones copy the whole mutable state. For ordnance this includes every guided
        // field inside ordnanceState and the world-owned target track.
        destination.ordnanceState = ordnanceState;
        destination.targetTrack = targetTrack;
        destination.input = input;
        destination.LastAerodynamicRanges = LastAerodynamicRanges;
        random.CopyTo(destination.random, 0);
        Entities.Generations.CopyTo(destination.Entities.Generations, 0);
        Entities.Occupied.CopyTo(destination.Entities.Occupied, 0);
        Events.Entries.CopyTo(destination.Events.Entries, 0);
        destination.Events.Head = Events.Head;
        destination.Events.Count = Events.Count;
        destination.Events.DroppedEventCount = Events.DroppedEventCount;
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

        if (world.flight is not null)
        {
            writer.Write(world.SnapshotSchemaVersion);
            writer.Write(world.flight.AirframePath);
            writer.Write(world.flight.AtmospherePath);
            if (world.flight.TerrainPath is { } terrainPath)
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
            bool hasControl = world.flight.Definition.Control is not null;
            bool hasFuel = hasControl || world.flight.Definition.Fuel is not null;
            bool hasSpool = hasFuel || world.flight.Definition.ThrustLagS > 0;
            if (hasSpool || world.flight.Definition.HasTailFlowLag)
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
        }

        if (world.ordnance is not null)
        {
            writer.Write(world.SnapshotSchemaVersion);
            writer.Write(world.ordnance.OrdnancePath);
            writer.Write(world.ordnance.AtmospherePath);
            WriteVector(writer, world.ordnanceState.VelocityMps);
            Quatd attitude = world.ordnanceState.BodyToWorld;
            writer.Write(attitude.X);
            writer.Write(attitude.Y);
            writer.Write(attitude.Z);
            writer.Write(attitude.W);
            WriteVector(writer, world.ordnanceState.BodyRatesRadps);
            writer.Write(world.ordnanceState.ElapsedS);
            if (world.ordnance.Definition.Guidance is not null)
            {
                WriteVector(writer, world.ordnanceState.CommandedAccelerationMps2);
                writer.Write(world.ordnanceState.NextGuidanceTimeS);
                writer.Write(world.ordnanceState.TvcInitialized);
                writer.Write(world.ordnanceState.TvcPitchRad);
                writer.Write(world.ordnanceState.TvcYawRad);
                writer.Write(world.ordnanceState.FinInitialized);
                writer.Write(world.ordnanceState.FinPitchRad);
                writer.Write(world.ordnanceState.FinYawRad);
                writer.Write(world.ordnanceState.TurnInLatched);
                WriteVector(writer, world.targetTrack.PositionM);
                WriteVector(writer, world.targetTrack.VelocityMps);
                WriteVector(writer, world.targetTrack.AccelerationMps2);
                writer.Write(world.targetTrack.Valid);
            }
        }

        SHA256.HashData(buffer.GetBuffer().AsSpan(0, (int)buffer.Length), destination);
    }


    private static void WriteTailFlow(BinaryWriter writer, TailFlowSample tail)
    {
        writer.Write(tail.Initialized);
        writer.Write(tail.IncidenceRad);
    }

    private static void WriteVector(BinaryWriter writer, Vec3d value)
    {
        writer.Write(value.X);
        writer.Write(value.Y);
        writer.Write(value.Z);
    }
}
