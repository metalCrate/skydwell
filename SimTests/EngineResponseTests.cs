using System;
using System.Buffers.Binary;
using System.Collections.Generic;
using System.IO;
using SimCli;
using SimCore;
using SimCore.Contracts;
using Xunit;

namespace SimTests;

public sealed class EngineResponseTests
{
    private const double Dt = 1.0 / 120;
    private const double Tau = 0.8;

    [Fact]
    public void ThrustStartsAtTheFirstCommandThenFollowsItWithFirstOrderLag()
    {
        var setup = new FlightSetup(MakeDefinition(Tau), new TestAir(), "airframe.simdef", "air.simdef");
        FlightState state = FlightDynamics.Step(setup, Stopped(), new PlayerInput { ThrottleLin = 0.25 }, 0, Dt);
        Assert.Equal(new ThrustSample(true, 0.25), state.Thrust);

        var full = new PlayerInput { ThrottleLin = 1.5 };
        double expected = 1 - (0.75 * Math.Exp(-Dt / Tau));
        TailFlowState tail = default;
        Assert.Equal(1000 * expected,
            FlightDynamics.Evaluate(setup.Definition, setup.Atmosphere, state with { VelocityMps = default }, full, Dt, Dt,
                ref tail).ForceBodyN.X, 9);
        for (int tick = 1; tick <= 96; tick++)
        {
            state = FlightDynamics.Step(setup, state, full, tick * Dt, Dt);
        }

        Assert.Equal(1 - (0.75 * Math.Exp(-96 * Dt / Tau)), state.Thrust.ThrottleLin, 12);
    }

    [Fact]
    public void EngineStateSurvivesHashSnapshotAndScratchWithoutAllocating()
    {
        var setup = new FlightSetup(MakeDefinition(Tau), new TestAir(), "airframe.simdef", "air.simdef");
        var world = new SimWorld(Dt, 7, 4, 4, 23, setup, Stopped());
        var scratch = new SimWorld(Dt, 7, 4, 4, 23, setup, Stopped());
        var direct = new SimWorld(Dt, 7, 4, 4, 23, setup with { Definition = MakeDefinition(0) }, Stopped());
        var idle = new PlayerInput();
        var full = new PlayerInput { ThrottleLin = 1 };
        SimWorld.AdvanceSteps(ref world, in idle, 1, Dt);
        SimWorld.AdvanceSteps(ref world, in full, 20, Dt);
        SimSnapshot capture = SimWorld.CaptureSnapshot(in world);
        Assert.Equal(4u, capture.Header.SchemaVersion);
        byte[] captured = Digest(world);
        Assert.False(SimWorld.TryRestoreSnapshot(in capture, ref direct));
        SimWorld.CloneForScratch(in world, ref scratch);
        SimWorld.AdvanceSteps(ref scratch, in full, 20, Dt);
        Assert.Equal(captured, Digest(world));
        SimWorld.AdvanceSteps(ref world, in full, 20, Dt);
        Assert.Equal(Digest(world), Digest(scratch));
        Assert.True(SimWorld.TryRestoreSnapshot(in capture, ref scratch));
        Assert.Equal(captured, Digest(scratch));

        var spooled = new SimWorld(Dt, 7, 4, 4, 23, setup, Stopped() with { Thrust = new ThrustSample(true, 0.5) });
        var cold = new SimWorld(Dt, 7, 4, 4, 23, setup, Stopped());
        Assert.NotEqual(Digest(cold), Digest(spooled));

        SimWorld.AdvanceSteps(ref world, in full, 2000, Dt);
        long before = GC.GetAllocatedBytesForCurrentThread();
        SimWorld.AdvanceSteps(ref world, in full, 1000, Dt);
        Assert.Equal(0, GC.GetAllocatedBytesForCurrentThread() - before);
    }

    [Fact]
    public void OptionalThrustConstantBakesAsSchemaFourAndInvalidValuesAreRejected()
    {
        string source = File.ReadAllText(Path.Combine(AppContext.BaseDirectory, "FlightFixtures", "synthetic-airframe.yaml"));
        Assert.Equal(1, Schema(ConfigBaker.Bake(source)));
        byte[] pack = ConfigBaker.Bake(source + "\nthrust_lag_ms: 800\n");
        Assert.Equal(4, Schema(pack));
        AirframeDefinition aircraft = Load(pack);
        Assert.Equal(Tau, aircraft.ThrustLagS, 12);
        Assert.Equal(0, aircraft.HorizontalTailLagS);
        Assert.Throws<InvalidDataException>(() => ConfigBaker.Bake(source + "\nthrust_lag_s: -1\n"));

        foreach (double invalid in new[] { 0, -1, double.NaN, double.PositiveInfinity })
        {
            byte[] crafted = (byte[])pack.Clone();
            BinaryPrimitives.WriteDoubleLittleEndian(crafted.AsSpan(crafted.Length - sizeof(double)), invalid);
            Assert.Throws<InvalidDataException>(() => Load(crafted));
        }
    }

    private static int Schema(byte[] pack) => BinaryPrimitives.ReadUInt16LittleEndian(pack.AsSpan(SimDef.HeaderSize + 4));

    private static AirframeDefinition Load(byte[] pack) =>
        SimDef.Load(new Dictionary<string, ReadOnlyMemory<byte>> { ["airframe.simdef"] = pack }).Airframes["airframe.simdef"];

    private static FlightState Stopped() => new(new Vec3d(0, 0, 1000), default, new Quatd(0, 0, 0, 1), default);

    private static byte[] Digest(SimWorld world)
    {
        var digest = new byte[32];
        SimWorld.ComputeStateHash(in world, digest);
        return digest;
    }

    private static AirframeDefinition MakeDefinition(double thrustLag)
    {
        var inert = new AeroStation(default, 1, 0, 0, 0, 0, 0, 0);
        return new AirframeDefinition(1000, new Vec3d(1600, 2100, 3200), 1000,
            inert with { OffsetM = new Vec3d(0, 2, 0) }, inert, inert, inert, thrustLagS: thrustLag);
    }

    private sealed class TestAir : IAtmosphereService
    {
        public AtmosphereSample Sample(Vec3d positionM, double simTimeS) => new()
        {
            TemperatureK = 288.15,
            DensityKgM3 = 1.2,
            SpeedOfSoundMps = 340
        };
    }
}
