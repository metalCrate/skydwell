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

    [Fact]
    public void OnlyTheWingsFeelTheGround()
    {
        // The checkout may use either line ending.
        string source = Source().ReplaceLineEndings("\n");
        string bigger = source.Replace("area_m2: 2\n", "area_m2: 4\n", StringComparison.Ordinal)
            .Replace("area_m2: 1.5\n", "area_m2: 3\n", StringComparison.Ordinal)
            .Replace("area_m2: 1\n", "area_m2: 2\n", StringComparison.Ordinal);
        Assert.NotEqual(source, bigger);

        FlightLoads small = Gain(Source() + Effect, "ground.simdef", Level(1));
        FlightLoads large = Gain(bigger + Effect, "ground.simdef", Level(1));

        Assert.True(Math.Abs(small.ForceBodyN.Z) > 10);
        Assert.Equal(small.ForceBodyN.X, large.ForceBodyN.X, 9);
        Assert.Equal(small.ForceBodyN.Z, large.ForceBodyN.Z, 9);
        Assert.Equal(small.MomentBodyNm.Y, large.MomentBodyNm.Y, 9);
    }

    [Fact]
    public void EachWingTakesTheHeightUnderItself()
    {
        // The ground rises toward the east, which is the right wing when heading north.
        string sloped = Fixture("flat-grass.yaml").Replace("slope_x_rad: 0", "slope_x_rad: 0.2", StringComparison.Ordinal);
        Assert.NotEqual(Fixture("flat-grass.yaml"), sloped);
        SimDefSet assets = Assets(Source() + Effect, sloped);

        FlightLoads gain = Gain(assets, "ground.simdef", Level(1.5));

        // The right wing gains more lift, so it rolls left. A single height at the center of gravity would not.
        Assert.True(gain.MomentBodyNm.X < -10, $"roll moment {gain.MomentBodyNm.X}");
        Assert.InRange(Gain(Source() + Effect, "ground.simdef", Level(1.5)).MomentBodyNm.X, -1e-6, 1e-6);
    }

    [Fact]
    public void AWingOutsideTheTerrainThrows()
    {
        const double edgeM = 40 * 1852;
        SimDefSet fitted = Assets(Source() + Effect);
        SimDefSet plain = Assets(Source());
        FlightState At(double x) => Level(10) with { PositionM = new Vec3d(x, 0, 10) };
        void Step(SimDefSet assets, double x)
        {
            SimWorld world = SimWorld.CreateFlight(Dt, 1, 4, 4, assets, "a.simdef", "air.simdef", At(x), "ground.simdef");
            SimWorld.AdvanceSteps(ref world, default, 1, Dt);
        }

        Step(fitted, edgeM - 4);
        Assert.Throws<ArgumentOutOfRangeException>(() => Step(fitted, edgeM + 100));
        // The center of gravity is inside; the right wing station, 3 m out, is not.
        Assert.Throws<ArgumentOutOfRangeException>(() => Step(fitted, edgeM - 1));
        Step(plain, edgeM + 100);
    }

    [Fact]
    public void TheStateHashNamesTheTerrainInUse()
    {
        SimDefSet assets = Assets(Source() + Effect);
        byte[] Hash(string? terrain)
        {
            var digest = new byte[32];
            SimWorld.ComputeStateHash(World(assets, terrain), digest);
            return digest;
        }

        Assert.NotEqual(Hash(null), Hash("ground.simdef"));
        Assert.NotEqual(Hash("ground.simdef"), Hash("other.simdef"));
        Assert.Equal(Hash("ground.simdef"), Hash("ground.simdef"));
    }

    [Fact]
    public void ATableAirframeTakesNoGroundEffect()
    {
        byte[] pack = ConfigBaker.Bake(TableSource());
        Assert.Throws<InvalidDataException>(() => ConfigBaker.Bake(TableSource() + Effect));

        // The same section appended by hand to a table airframe.
        byte[] donor = ConfigBaker.Bake(Source() + Effect);
        byte[] section = donor[^(SimDef.SectionHeaderSize + (2 * sizeof(double)))..];
        byte[] forged = [.. pack, .. section];
        forged[14] = 2;
        BitConverter.TryWriteBytes(forged.AsSpan(16), forged.Length - SimDef.HeaderSize);
        Assert.Throws<InvalidDataException>(() => Load(forged));

        // And to an atmosphere, where the section is unknown.
        byte[] wrongRole = [.. ConfigBaker.Bake(Fixture("air.yaml")), .. section];
        wrongRole[14] = 2;
        BitConverter.TryWriteBytes(wrongRole.AsSpan(16), wrongRole.Length - SimDef.HeaderSize);
        Assert.Throws<InvalidDataException>(() => Load(wrongRole));
    }

    // What the ground adds to the loads at one state.
    private static FlightLoads Gain(string airframe, string terrain, FlightState state) =>
        Gain(Assets(airframe), terrain, state);

    private static FlightLoads Gain(SimDefSet assets, string terrain, FlightState state)
    {
        var air = new AtmosphereService(0, []);
        TailFlowState tail = default;
        FlightLoads near = FlightDynamics.Evaluate(assets.Airframes["a.simdef"], air, state, default, 0, 0, ref tail,
            assets.Terrains[terrain]);
        FlightLoads free = FlightDynamics.Evaluate(assets.Airframes["a.simdef"], air, state, default, 0);
        return new FlightLoads(
            new Vec3d(near.ForceBodyN.X - free.ForceBodyN.X, near.ForceBodyN.Y - free.ForceBodyN.Y,
                near.ForceBodyN.Z - free.ForceBodyN.Z),
            new Vec3d(near.MomentBodyNm.X - free.MomentBodyNm.X, near.MomentBodyNm.Y - free.MomentBodyNm.Y,
                near.MomentBodyNm.Z - free.MomentBodyNm.Z));
    }

    private static string TableSource() => """
        role: airframe
        meta: { schema_version: 1, status: draft, sources: [], estimates: ["Synthetic test data."] }
        mass_kg: 1000
        inertia: { x_kg_m2: 1600, y_kg_m2: 2100, z_kg_m2: 3200 }
        maximum_thrust_n: 0
        aerodynamics:
          reference: { area_m2: 16, span_m: 10, chord_m: 1.6 }
          moment_reference: { x_m: 0, y_m: 0, z_m: 0 }
          surface_limits: { roll_deg: 20, pitch_deg: 25, yaw_deg: 25 }
          alpha_range: { minimum_deg: -10, maximum_deg: 20 }
          beta_range: { minimum_deg: -20, maximum_deg: 20 }
          terms:
            - { coefficient: cx, values: [-0.03] }
            - { coefficient: cy, values: [0] }
            - { coefficient: cz, values: [-0.3] }
            - { coefficient: cl, values: [0] }
            - { coefficient: cm, values: [0] }
            - { coefficient: cn, values: [0] }
        """;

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

        // Span, then lift gain.
        foreach ((int fromEnd, double value) in new (int, double)[]
            { (16, -1), (16, double.NaN), (8, -0.1), (8, 1.1), (8, double.PositiveInfinity) })
        {
            var damaged = (byte[])pack.Clone();
            BitConverter.TryWriteBytes(damaged.AsSpan(damaged.Length - fromEnd), value);
            Assert.Throws<InvalidDataException>(() => Load(damaged));
        }
    }

    private const string Gear = """

        landing_gear:
          nose: { x_m: 2, y_m: 0, z_m: 1 }
          right_main: { x_m: -1, y_m: 1, z_m: 1 }
          spring_n_per_m: 40000
          damping_ns_per_m: 3000
          mu_lin: 0.6
          slip_mps: 1
          area_m2: 10
          delta_cd0_lin: 0.02

        """;

    [Fact]
    public void ContactSupportsBrakesAndResistsYaw()
    {
        SimDefSet assets = Assets(Source() + Gear);
        var air = new AtmosphereService(0, []);
        FlightLoads Loads(double brake, double yaw, double vertical, bool ground = true, bool down = true)
        {
            TailFlowState tail = default;
            var state = new FlightState(new Vec3d(0, 0, 0.9), new Vec3d(0, 10, vertical),
                FrameRotation.BodyToWorld(0, 0, 0), new Vec3d(0, 0, yaw));
            return FlightDynamics.Evaluate(assets.Airframes["a.simdef"], air, state,
                new PlayerInput { GearDown = down, BrakeLin = brake }, 0, 0, ref tail,
                ground ? assets.Terrains["ground.simdef"] : null);
        }

        FlightLoads rolling = Loads(0, 0, 0);
        FlightLoads free = Loads(0, 0, 0, false);
        Assert.Equal(12000, free.ForceBodyN.Z - rolling.ForceBodyN.Z, 7);
        Assert.Equal(4800, rolling.ForceBodyN.X - Loads(1, 0, 0).ForceBodyN.X, 7);
        Assert.Equal(2400, rolling.ForceBodyN.X - Loads(0.5, 0, 0).ForceBodyN.X, 7);
        Assert.True(Loads(0, 0.5, 0).MomentBodyNm.Z < Loads(0, 0.5, 0, false).MomentBodyNm.Z);
        Assert.Equal(21000, Loads(0, 0, -1, false).ForceBodyN.Z - Loads(0, 0, -1).ForceBodyN.Z, 7);
        Assert.Equal(Loads(0, 0, 2, false), Loads(0, 0, 2));
        FlightLoads clean = Loads(0, 0, 0, true, false);
        Assert.Equal(0.5 * air.Sample(new Vec3d(0, 0, 0.9), 0).DensityKgM3 * 100 * 10 * 0.02,
            clean.ForceBodyN.X - free.ForceBodyN.X, 8);
        Assert.Equal(clean.MomentBodyNm, free.MomentBodyNm);
        Assert.Equal(free.MomentBodyNm.X, rolling.MomentBodyNm.X, 7);
        Assert.Equal(1024, FlightDynamics.GearSteps(10));
    }

    [Fact]
    public void GearInputChangesHashEvenWithoutContactOrDrag()
    {
        SimDefSet assets = Assets(Source() + Gear.Replace("0.02", "0", StringComparison.Ordinal));
        byte[] Hash(PlayerInput input)
        {
            SimWorld world = World(assets, null);
            SimWorld.AdvanceSteps(ref world, input, 1, Dt);
            Assert.Equal(7u, SimWorld.CaptureSnapshot(world).Header.SchemaVersion);
            byte[] hash = new byte[32];
            SimWorld.ComputeStateHash(world, hash);
            return hash;
        }

        Assert.NotEqual(Hash(default), Hash(new PlayerInput { BrakeLin = 1 }));
        Assert.NotEqual(Hash(default), Hash(new PlayerInput { GearDown = true }));
    }

    [Fact]
    public void HigherRightMainContactRollsLeft()
    {
        string slope = Fixture("flat-grass.yaml").Replace("slope_x_rad: 0", "slope_x_rad: 0.2", StringComparison.Ordinal);
        SimDefSet assets = Assets(Source() + Gear, slope);
        var state = new FlightState(new Vec3d(0, 0, 1), default, FrameRotation.BodyToWorld(0, 0, 0), default);
        TailFlowState tail = default;
        FlightLoads loads = FlightDynamics.Evaluate(assets.Airframes["a.simdef"], new AtmosphereService(0, []),
            state, new PlayerInput { GearDown = true }, 0, 0, ref tail, assets.Terrains["ground.simdef"]);
        Assert.True(loads.MomentBodyNm.X < -1000);
    }

    [Fact]
    public void GearSubstepsRepeatRestoreAndAllocateNothing()
    {
        SimDefSet assets = Assets(Source() + Effect + Gear);
        SimWorld Start(double dt) => SimWorld.CreateFlight(dt, 1, 4, 4, assets, "a.simdef", "air.simdef",
            Level(0.9), "ground.simdef");
        SimWorld coarse = Start(2 * Dt);
        SimWorld fine = Start(Dt);
        var input = new PlayerInput { GearDown = true, BrakeLin = 1 };
        SimWorld.AdvanceSteps(ref coarse, input, 1, 2 * Dt);
        SimWorld.AdvanceSteps(ref fine, input, 2, Dt);
        Assert.Equal(fine.AirframeState, coarse.AirframeState);
        SimSnapshot snapshot = SimWorld.CaptureSnapshot(coarse);
        long before = GC.GetAllocatedBytesForCurrentThread();
        SimWorld.AdvanceSteps(ref coarse, input, 20, 2 * Dt);
        Assert.Equal(0, GC.GetAllocatedBytesForCurrentThread() - before);
        FlightState expected = coarse.AirframeState;
        Assert.True(SimWorld.TryRestoreSnapshot(snapshot, ref coarse));
        SimWorld.AdvanceSteps(ref coarse, input, 20, 2 * Dt);
        Assert.Equal(expected, coarse.AirframeState);
    }

    [Fact]
    public void InvalidGearIsRejected()
    {
        Assert.Throws<InvalidDataException>(() => ConfigBaker.Bake(Source() + Gear.Replace("40000", "-1", StringComparison.Ordinal)));
        byte[] pack = ConfigBaker.Bake(Source() + Gear);
        int section = pack.Length - 96 - SimDef.SectionHeaderSize;
        foreach ((int offset, byte value) in new (int, byte)[] { (12, 2), (section + 2, 0), (section + 4, 2), (section + 8, 8) })
        {
            byte[] copy = (byte[])pack.Clone();
            copy[offset] = value;
            Assert.Throws<InvalidDataException>(() => Load(copy));
        }

        foreach ((int index, double value) in new (int, double)[] { (0, -1), (1, 1), (2, 0), (4, 0), (5, 0),
            (6, 0), (7, -1), (8, 0), (9, 0), (10, 0), (11, -1) })
        {
            byte[] copy = (byte[])pack.Clone();
            BitConverter.TryWriteBytes(copy.AsSpan(copy.Length - 96 + index * sizeof(double)), value);
            Assert.Throws<InvalidDataException>(() => Load(copy));
        }

        for (int i = 1; i <= 12; i++)
        {
            byte[] copy = (byte[])pack.Clone();
            BitConverter.TryWriteBytes(copy.AsSpan(copy.Length - i * sizeof(double)), double.NaN);
            Assert.Throws<InvalidDataException>(() => Load(copy));
        }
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

    private static SimDefSet Assets(string airframe, string? ground = null) =>
        SimDef.Load(new Dictionary<string, ReadOnlyMemory<byte>>
        {
            ["a.simdef"] = ConfigBaker.Bake(airframe),
            ["air.simdef"] = ConfigBaker.Bake(Fixture("air.yaml")),
            ["ground.simdef"] = ConfigBaker.Bake(ground ?? Fixture("flat-grass.yaml")),
            ["other.simdef"] = ConfigBaker.Bake(ground ?? Fixture("flat-grass.yaml")),
        });
}
