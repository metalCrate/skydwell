using System;
using SimCore;
using SimCore.Contracts;
using Xunit;
using Xunit.Abstractions;

namespace SimTests;

public sealed class ScaffoldTests(ITestOutputHelper output)
{
    private const double Dt = 1.0 / 120;

    [Fact]
    public void RandomStreamsMatchReferenceVectors()
    {
        var seeder = new SplitMix64(1);
        Assert.Equal(0x910A2DEC89025CC1UL, seeder.NextUInt64());
        Assert.Equal(0xBEEB8DA1658EEC67UL, seeder.NextUInt64());
        var stream = Xoroshiro128Plus.FromSeed(1);
        Assert.Equal(0x4FF5BB8DEE914928UL, stream.NextUInt64());
        Assert.Equal(0xF4BB636399EFC448UL, stream.NextUInt64());
        Assert.Equal(0x676CE74BB045E184UL, stream.NextUInt64());
        Assert.Equal(0x85A5E2153B0D8255UL, stream.NextUInt64());
        Assert.Equal(0xCE7F0A02DE29BA2DUL, stream.NextUInt64());
    }

    [Fact]
    public void FramesMatchReference()
    {
        var forward = new Vec3d(1, 0, 0);
        var right = new Vec3d(0, 1, 0);
        var down = new Vec3d(0, 0, 1);
        Quatd reference = FrameRotation.BodyToWorld(0, 0, 0);
        Near(new Vec3d(0, 1, 0), FrameRotation.Rotate(reference, forward));
        Near(new Vec3d(1, 0, 0), FrameRotation.Rotate(reference, right));
        Near(new Vec3d(0, 0, -1), FrameRotation.Rotate(reference, down));
        Near(new Vec3d(1, 0, 0), FrameRotation.Rotate(FrameRotation.BodyToWorld(Math.PI / 2, 0, 0), forward));
        double diagonal = Math.Sqrt(0.5);
        Near(new Vec3d(0, diagonal, diagonal), FrameRotation.Rotate(FrameRotation.BodyToWorld(0, Math.PI / 4, 0), forward));
        Near(new Vec3d(diagonal, 0, -diagonal), FrameRotation.Rotate(FrameRotation.BodyToWorld(0, 0, Math.PI / 4), right));
        var vector = new Vec3d(0.1, 0.2, 0.3);
        Quatd rotation = FrameRotation.BodyToWorld(0.3, 0.4, 0.5);
        Near(vector, FrameRotation.Rotate(FrameRotation.Inverse(rotation), FrameRotation.Rotate(rotation, vector)));
    }

    [Fact]
    public void ReplayAndScratchPreserveState()
    {
        SimWorld live = NewWorld();
        SimWorld repeat = NewWorld();
        var input = new PlayerInput { ThrottleLin = 0.3 };
        SimWorld.AdvanceSteps(ref live, in input, 20, Dt);
        SimSnapshot checkpoint = SimWorld.CaptureSnapshot(in live);
        SimWorld.AdvanceSteps(ref live, in input, 30, Dt);
        SimWorld.AdvanceSteps(ref repeat, in input, 50, Dt);
        byte[] expected = Hash(live);
        Assert.Equal(expected, Hash(repeat));
        Assert.True(SimWorld.TryRestoreSnapshot(in checkpoint, ref repeat));
        SimWorld.AdvanceSteps(ref repeat, in input, 30, Dt);
        Assert.Equal(expected, Hash(repeat));

        SimWorld scratch = NewWorld();
        SimWorld.CloneForScratch(in live, ref scratch);
        Assert.Equal(expected, Hash(scratch));
        Assert.True(scratch.Entities.TryAllocate(out _));
        Assert.True(scratch.Events.TryAppend(new CausalEvent { Tick = 3 }));
        SimWorld.AdvanceSteps(ref scratch, in input, 1, Dt);
        Assert.Equal(expected, Hash(live));

        SimWorld incompatible = new(Dt, 1, 3, 4, 999);
        byte[] before = Hash(incompatible);
        Assert.False(SimWorld.TryRestoreSnapshot(in checkpoint, ref incompatible));
        Assert.Equal(before, Hash(incompatible));
        incompatible = new SimWorld(Dt, 1, 8, 4, 17);
        before = Hash(incompatible);
        Assert.False(SimWorld.TryRestoreSnapshot(in checkpoint, ref incompatible));
        Assert.Equal(before, Hash(incompatible));
    }

    [Fact]
    public void FixedStorageRejectsStaleHandlesAndPreservesFifo()
    {
        var pool = new EntityPool(1);
        Assert.True(pool.TryAllocate(out EntityHandle first));
        Assert.False(pool.TryAllocate(out _));
        Assert.True(pool.TryRelease(first));
        Assert.True(pool.TryAllocate(out EntityHandle second));
        Assert.Equal(first.Index, second.Index);
        Assert.False(pool.TryRelease(first));
        Assert.True(pool.IsAlive(second));

        var ring = new CausalEventRing(2);
        Assert.True(ring.TryAppend(new CausalEvent { Tick = 1 }));
        Assert.True(ring.TryAppend(new CausalEvent { Tick = 2 }));
        Assert.False(ring.TryAppend(new CausalEvent { Tick = 3 }));
        Span<CausalEvent> events = stackalloc CausalEvent[2];
        Assert.Equal(1, ring.Drain(events[..1]));
        Assert.Equal(1UL, events[0].Tick);
        Assert.True(ring.TryAppend(new CausalEvent { Tick = 4 }));
        Assert.Equal(2, ring.Drain(events));
        Assert.Equal(2UL, events[0].Tick);
        Assert.Equal(4UL, events[1].Tick);
        Assert.Equal(1UL, ring.DroppedEventCount);
    }

    [Fact]
    public void GenerationExhaustionRetiresSlot()
    {
        var pool = new EntityPool(2);
        pool.Generations[0] = uint.MaxValue;
        Assert.True(pool.TryAllocate(out EntityHandle last));
        Assert.Equal(uint.MaxValue, last.Generation);
        Assert.True(pool.TryRelease(last));
        Assert.False(pool.IsAlive(last));
        Assert.False(pool.IsAlive(EntityHandle.Create(last.Index, 1)));

        Assert.True(pool.TryAllocate(out EntityHandle next));
        Assert.Equal(1U, next.Index);
        Assert.False(pool.TryAllocate(out _));
    }

    [Fact]
    public void SafeMathHonorsItsInputAndFallbackContracts()
    {
        Assert.Equal(0, SimMath.SafeAcos(1.0000000000000002));
        Assert.Equal(-Math.PI / 2, SimMath.SafeAsin(-1.0000000000000002));
        Near(default, SimMath.SafeNormalize(default));
        Assert.Equal(7, SimMath.SafeDiv(1, 0, 7));

        // Invalid normalization input stays visible to the invariant sweep.
        Assert.False(double.IsFinite(SimMath.SafeNormalize(new Vec3d(double.NaN, 0, 0)).X));
        Assert.False(double.IsFinite(SimMath.SafeNormalize(new Vec3d(double.PositiveInfinity, 0, 0)).X));
    }

    [Fact]
    public void WarmedTickAllocatesNothing()
    {
        SimWorld world = NewWorld();
        PlayerInput input = default;
        SimWorld.AdvanceSteps(ref world, in input, 20_000, Dt);
        long max = 0;
        int collections = GC.CollectionCount(0);
        for (int step = 0; step < 1_000; step++)
        {
            long before = GC.GetAllocatedBytesForCurrentThread();
            SimWorld.AdvanceSteps(ref world, in input, 1, Dt);
            long allocated = GC.GetAllocatedBytesForCurrentThread() - before;
            max = Math.Max(max, allocated);
        }

        int collected = GC.CollectionCount(0) - collections;
        long controlBefore = GC.GetAllocatedBytesForCurrentThread();
        var control = new byte[128];
        long controlBytes = GC.GetAllocatedBytesForCurrentThread() - controlBefore;
        GC.KeepAlive(control);
        output.WriteLine($"Max bytes per step: {max}; Gen 0: {collected}; allocating control: {controlBytes} bytes.");
        Assert.Equal(0, max);
        Assert.Equal(0, collected);
        Assert.True(controlBytes > 0);
    }

#if SIM_INVARIANTS
    [Fact]
    public void InvariantSweepAcceptsFiniteAndRejectsNonfinitePosition()
    {
        SimWorld world = NewWorld();
        PlayerInput input = default;
        SimWorld.AdvanceSteps(ref world, in input, 1, Dt);
        world.Position = new Vec3d(double.NaN, 0, 0);
        Assert.Throws<InvalidOperationException>(() => SimWorld.AdvanceSteps(ref world, in input, 1, Dt));
    }

    [Fact]
    public void InvariantSweepRejectsNonfiniteFlightVelocityAndNonUnitQuaternion()
    {
        string configRoot = System.IO.Path.Combine(AppContext.BaseDirectory, "FlightFixtures");
        SimDefSet assets = SimCli.ConfigBaker.VerifyDirectory(configRoot);
        var initial = new FlightState(
            new Vec3d(0, 0, 1000),
            new Vec3d(120, 0, 0),
            new Quatd(0, 0, 0, 1),
            default);

        SimWorld velWorld = SimWorld.CreateFlight(Dt, 7, 4, 4, assets, "synthetic-airframe.simdef", "air.simdef", in initial);
        SimWorld.AdvanceSteps(ref velWorld, default, 1, Dt);
        velWorld.SetFlightStateForTest(initial with { VelocityMps = new Vec3d(double.NaN, 0, 0) });
        Assert.Throws<InvalidOperationException>(() => SimWorld.AdvanceSteps(ref velWorld, default, 1, Dt));

        SimWorld quatWorld = SimWorld.CreateFlight(Dt, 7, 4, 4, assets, "synthetic-airframe.simdef", "air.simdef", in initial);
        SimWorld.AdvanceSteps(ref quatWorld, default, 1, Dt);
        quatWorld.SetFlightStateForTest(initial with { BodyToWorld = new Quatd(0, 0, 0, 2.0) });
        Assert.Throws<InvalidOperationException>(() => quatWorld.FlushLifecycleAndLogForTest());
    }
#endif

    [Fact]
    public void ScaffoldRejectsNonfinitePlayerInputAndClampsThrottle()
    {
        SimWorld world = NewWorld();
        var badInput = new PlayerInput { ThrottleLin = double.NaN };
        Assert.Throws<ArgumentOutOfRangeException>(() => SimWorld.AdvanceSteps(ref world, in badInput, 1, Dt));

        SimWorld worldA = NewWorld();
        SimWorld worldB = NewWorld();
        SimWorld.AdvanceSteps(ref worldA, new PlayerInput { ThrottleLin = 1.0 }, 2, Dt);
        SimWorld.AdvanceSteps(ref worldB, new PlayerInput { ThrottleLin = 50.0 }, 2, Dt);
        Assert.Equal(worldA.Position, worldB.Position);
    }

    [Theory]
    [InlineData(0)]
    [InlineData(1)]
    [InlineData(2)]
    [InlineData(3)]
    public void RejectsCorruptedSnapshotHeadersBeforeMutation(int field)
    {
        SimWorld world = NewWorld();
        SimSnapshot capture = SimWorld.CaptureSnapshot(in world);
        SimSnapshotHeader original = capture.Header;
        var corrupt = new SimSnapshot(new SimSnapshotHeader
        {
            SchemaVersion = field == 0 ? original.SchemaVersion + 1 : original.SchemaVersion,
            BuildId = field == 1 ? original.BuildId + 1 : original.BuildId,
            ConfigSetHash = field == 2 ? original.ConfigSetHash ^ 1 : original.ConfigSetHash,
            RngStateHash = field == 3 ? original.RngStateHash ^ 1 : original.RngStateHash,
            Tick = original.Tick,
        }, capture.State);
        PlayerInput input = default;
        SimWorld.AdvanceSteps(ref world, in input, 2, Dt);
        byte[] before = Hash(world);
        Assert.False(SimWorld.TryRestoreSnapshot(in corrupt, ref world));
        Assert.Equal(before, Hash(world));
    }

    private static SimWorld NewWorld() => new(Dt, 1, 3, 4, 17);

    private static byte[] Hash(SimWorld world)
    {
        var digest = new byte[32];
        SimWorld.ComputeStateHash(in world, digest);
        return digest;
    }

    private static void Near(Vec3d expected, Vec3d actual)
    {
        Assert.InRange(Math.Abs(actual.X - expected.X), 0, 1e-12);
        Assert.InRange(Math.Abs(actual.Y - expected.Y), 0, 1e-12);
        Assert.InRange(Math.Abs(actual.Z - expected.Z), 0, 1e-12);
    }
}
