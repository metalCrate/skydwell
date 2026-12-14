using System;
using System.Collections.Generic;
using System.IO;
using SimCli;
using SimCore;
using SimCore.Contracts;
using Xunit;

namespace SimTests;

public sealed class GroundEffectTests
{
    private const double Dt = 1.0 / 120;
    private const string Effect = "\nground_effect: { span_m: 6, lift_gain_lin: 0.1 }\n";

    [Fact]
    public void TheFactorsFollowTheHeightOverSpan()
    {
        var effect = new GroundEffect(16, 0.1);

        Assert.Equal((1.1, 0.0), FlightDynamics.GroundFactors(effect, 0));
        Assert.Equal((1.1, 0.0), FlightDynamics.GroundFactors(effect, -3));
        (double lift, double induced) = FlightDynamics.GroundFactors(effect, 1);
        Assert.Equal(1.05, lift, 12);
        Assert.Equal(0.5, induced, 12);
        Assert.InRange(FlightDynamics.GroundFactors(effect, 16).InducedDrag, 0.996, 1);
    }

    [Fact]
    public void NearTheSurfaceTheWingsLiftMoreWithLessDrag()
    {
        SimDefSet assets = Assets(Source() + Effect);
        AirframeDefinition aircraft = assets.Airframes["a.simdef"];
        var terrain = assets.Terrains["ground.simdef"];
        var air = new AtmosphereService(0, []);
        FlightLoads Loads(double height, bool withGround)
        {
            TailFlowState tail = default;
            return FlightDynamics.Evaluate(aircraft, air, Level(height), default, 0, 0, ref tail,
                withGround ? terrain : null);
        }

        FlightLoads near = Loads(1, true);
        FlightLoads free = Loads(1, false);
        // Body Z is down and X forward: more negative Z is more lift, larger X is less drag.
        Assert.True(near.ForceBodyN.Z < free.ForceBodyN.Z - 10);
        Assert.True(near.ForceBodyN.X > free.ForceBodyN.X + 1);
        Assert.InRange(Loads(60, true).ForceBodyN.Z - Loads(60, false).ForceBodyN.Z, -1, 0);
    }

    [Fact]
    public void WithoutTheSectionOrTheTerrainFlightIsUnchanged()
    {
        SimDefSet plain = Assets(Source());
        SimDefSet fitted = Assets(Source() + Effect);

        Assert.Null(plain.Airframes["a.simdef"].GroundEffect);
        Assert.Equal(new GroundEffect(6, 0.1), fitted.Airframes["a.simdef"].GroundEffect);
        Assert.Equal(Fly(plain, null), Fly(plain, "ground.simdef"));
        Assert.Equal(Fly(plain, null), Fly(fitted, null));
        Assert.NotEqual(Fly(fitted, null), Fly(fitted, "ground.simdef"));
    }

    [Fact]
    public void FlightInGroundEffectRepeatsRestoresAndDoesNotAllocate()
    {
        SimDefSet assets = Assets(Source() + Effect);
        SimWorld first = World(assets, "ground.simdef");
        SimWorld second = World(assets, "ground.simdef");
        var input = new PlayerInput { ThrottleLin = 0.5, RollLin = 0.1 };
        SimWorld.AdvanceSteps(ref first, input, 30, Dt);
        SimSnapshot snapshot = SimWorld.CaptureSnapshot(first);
        long before = GC.GetAllocatedBytesForCurrentThread();
        SimWorld.AdvanceSteps(ref first, input, 90, Dt);
        Assert.Equal(0, GC.GetAllocatedBytesForCurrentThread() - before);

        SimWorld.AdvanceSteps(ref second, input, 120, Dt);
        Assert.Equal(first.AirframeState, second.AirframeState);
        Assert.True(SimWorld.TryRestoreSnapshot(snapshot, ref second));
        SimWorld.AdvanceSteps(ref second, input, 90, Dt);
        Assert.Equal(first.AirframeState, second.AirframeState);

        SimWorld elsewhere = World(assets, null);
        Assert.False(SimWorld.TryRestoreSnapshot(snapshot, ref elsewhere));
    }

    [Theory]
    [InlineData("\nground_effect: { span_m: 0, lift_gain_lin: 0.1 }\n")]
    [InlineData("\nground_effect: { span_m: 6, lift_gain_lin: 1.5 }\n")]
    [InlineData("\nground_effect: { span_m: 6, lift_gain_lin: -0.1 }\n")]
    [InlineData("\nground_effect: { span_m: 6 }\n")]
    [InlineData("\nground_effect: { span_m: 6, lift_gain_lin: 0.1, extra: 1 }\n")]
    public void MalformedGroundEffectIsRejected(string block) =>
        Assert.Throws<InvalidDataException>(() => ConfigBaker.Bake(Source() + block));

    [Fact]
    public void DamagedGroundEffectSectionsAreRejected()
    {
        byte[] pack = ConfigBaker.Bake(Source() + Effect);
        int section = pack.Length - (SimDef.SectionHeaderSize + (2 * sizeof(double)));
        foreach ((int offset, byte value) in new (int, byte)[] { (section + 2, 0), (section + 4, 2), (section + 8, 8) })
        {
            var damaged = (byte[])pack.Clone();
            damaged[offset] = value;
            Assert.Throws<InvalidDataException>(() => Load(damaged));
        }

        var negative = (byte[])pack.Clone();
        BitConverter.TryWriteBytes(negative.AsSpan(negative.Length - (2 * sizeof(double))), -1.0);
        Assert.Throws<InvalidDataException>(() => Load(negative));
    }

    private static void Load(byte[] pack) =>
        SimDef.Load(new Dictionary<string, ReadOnlyMemory<byte>> { ["a.simdef"] = pack });

    private static FlightState Level(double height) =>
        new(new Vec3d(0, 0, height), new Vec3d(0, 50, -1), FrameRotation.BodyToWorld(0, 0.05, 0), default);

    private static (Vec3d Position, Vec3d Velocity) Fly(SimDefSet assets, string? terrain)
    {
        SimWorld world = World(assets, terrain);
        SimWorld.AdvanceSteps(ref world, new PlayerInput { ThrottleLin = 0.5 }, 60, Dt);
        return (world.AirframeState.PositionM, world.AirframeState.VelocityMps);
    }

    private static SimWorld World(SimDefSet assets, string? terrain) =>
        SimWorld.CreateFlight(Dt, 1, 4, 4, assets, "a.simdef", "air.simdef", Level(3), terrain);

    private static string Fixture(string name) =>
        File.ReadAllText(Path.Combine(AppContext.BaseDirectory, "FlightFixtures", name));

    private static string Source() => Fixture("synthetic-airframe.yaml");

    private static SimDefSet Assets(string airframe) => SimDef.Load(new Dictionary<string, ReadOnlyMemory<byte>>
    {
        ["a.simdef"] = ConfigBaker.Bake(airframe),
        ["air.simdef"] = ConfigBaker.Bake(Fixture("air.yaml")),
        ["ground.simdef"] = ConfigBaker.Bake(Fixture("flat-grass.yaml")),
    });
}
