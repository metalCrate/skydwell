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
    private const uint SchemaVersion = 1;
#if SIM_INVARIANTS
    private const uint BuildId = 2;
#else
    private const uint BuildId = 1;
#endif
    private readonly Xoroshiro128Plus[] random = new Xoroshiro128Plus[2];
    private PlayerInput input;

    public SimWorld(double dt, ulong seed, int entityCapacity, int eventCapacity, ulong configSetHash)
    {
        if (!double.IsFinite(dt) || dt <= 0)
        {
            throw new ArgumentOutOfRangeException(nameof(dt));
        }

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
    public Vec3d Position { get; set; }

    public static void AdvanceSteps(ref SimWorld world, in PlayerInput input, int steps, double dt)
    {
        ArgumentOutOfRangeException.ThrowIfNegative(steps);
        ArgumentOutOfRangeException.ThrowIfNotEqual(dt, world.Dt);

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
        var copy = new SimWorld(world.Dt, 0, world.Entities.Generations.Length, world.Events.Entries.Length, world.ConfigSetHash);
        world.CopyTo(copy);
        return new SimSnapshot(new SimSnapshotHeader
        {
            SchemaVersion = SchemaVersion,
            BuildId = BuildId,
            Tick = world.Tick,
            ConfigSetHash = world.ConfigSetHash,
            RngStateHash = world.ComputeRngStateHash(),
        }, copy);
    }

    public static bool TryRestoreSnapshot(in SimSnapshot snapshot, ref SimWorld world)
    {
        SimSnapshotHeader header = snapshot.Header;
        if (header.SchemaVersion != SchemaVersion || header.BuildId != BuildId ||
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
        if (ReferenceEquals(src, dst) || !src.IsCompatible(dst))
        {
            throw new ArgumentException("Scratch storage must be distinct and compatible.", nameof(dst));
        }

        src.CopyTo(dst);
    }

    private bool IsCompatible(SimWorld other) =>
        Dt == other.Dt && ConfigSetHash == other.ConfigSetHash &&
        Entities.Generations.Length == other.Entities.Generations.Length &&
        Events.Entries.Length == other.Events.Entries.Length;

    private void CopyTo(SimWorld destination)
    {
        destination.Tick = Tick;
        destination.Position = Position;
        destination.input = input;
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

        SHA256.HashData(buffer.GetBuffer().AsSpan(0, (int)buffer.Length), destination);
    }
}
