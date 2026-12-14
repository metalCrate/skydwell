using System;
using System.Buffers.Binary;
using System.Collections.Generic;
using System.IO;
using SimCli;
using SimCore;
using SimCore.Contracts;
using Xunit;

namespace SimTests;

public sealed class FuelMassTests
{
    private const double Dt = 1.0 / 120;
    private static readonly FuelSystem Tank = new(200, 24, new Vec3d(2000, 2500, 4000), 0.5);

    [Fact]
    public void StationArmsFollowTheCgOfTheRemainingFuel()
    {
        AirframeDefinition aircraft = MakeDefinition(Tank);
        FlightState state = State(new Vec3d(60, 0, 6));
        foreach ((double burned, double cg) in new[] { (0.0, 0.5), (100.0, 0.25), (200.0, 0.0) })
        {
            FlightLoads loads = FlightDynamics.Evaluate(aircraft, new TestAir(),
                state with { FuelBurnedKg = burned }, default, 0);
            Assert.NotEqual(0, loads.ForceBodyN.Z);
            Assert.Equal((4 + cg) * loads.ForceBodyN.Z, loads.MomentBodyNm.Y, 8);
        }
    }

    [Fact]
    public void MassAndInertiaInterpolateAndFuelBurnsWithThrottle()
    {
        var setup = new FlightSetup(MakeDefinition(Tank), new TestAir(), "airframe.simdef", "air.simdef");
        var half = new PlayerInput { ThrottleLin = 0.5 };
        FlightState full = State(default);
        FlightState next = FlightDynamics.Step(setup, full, half, 0, Dt);
        Assert.Equal(12 * Dt, next.FuelBurnedKg, 12);
        Assert.Equal(500.0 / 1200 * Dt, next.VelocityMps.X, 12);

        FlightState partial = FlightDynamics.Step(setup, full with { FuelBurnedKg = 100 }, half, 0, Dt);
        Assert.Equal(500.0 / 1100 * Dt, partial.VelocityMps.X, 12);

        FlightState spinning = full with { FuelBurnedKg = 100, BodyRatesRadps = new Vec3d(1, 0, 1) };
        FlightState spun = FlightDynamics.Step(setup, spinning, default, 0, Dt);
        // Half fuel: inertia (1800, 2300, 3600). Pitch rate change is (Iz - Ix) p r / Iy.
        Assert.Equal(1800.0 / 2300 * Dt, spun.BodyRatesRadps.Y, 6);
    }

    [Fact]
    public void AnEmptyTankStopsThrustAndBurn()
    {
        var setup = new FlightSetup(MakeDefinition(Tank), new TestAir(), "airframe.simdef", "air.simdef");
        var full = new PlayerInput { ThrottleLin = 1 };
        FlightState last = FlightDynamics.Step(setup, State(default) with { FuelBurnedKg = 199.9 }, full, 0, Dt);
        Assert.Equal(200, last.FuelBurnedKg);
        FlightState dry = FlightDynamics.Step(setup, last with { VelocityMps = default }, full, Dt, Dt);
        Assert.Equal(200, dry.FuelBurnedKg);
        Assert.Equal(0, dry.VelocityMps.X);
    }

    [Fact]
    public void BurnedFuelSurvivesHashSnapshotAndScratchWithoutAllocating()
    {
        var setup = new FlightSetup(MakeDefinition(Tank), new TestAir(), "airframe.simdef", "air.simdef");
        FlightState initial = State(new Vec3d(60, 0, 0));
        var world = new SimWorld(Dt, 7, 4, 4, 23, setup, initial);
        var scratch = new SimWorld(Dt, 7, 4, 4, 23, setup, initial);
        var full = new PlayerInput { ThrottleLin = 1 };
        SimWorld.AdvanceSteps(ref world, in full, 20, Dt);
        SimSnapshot capture = SimWorld.CaptureSnapshot(in world);
        Assert.Equal(5u, capture.Header.SchemaVersion);
        byte[] captured = Digest(world);
        SimWorld.CloneForScratch(in world, ref scratch);
        SimWorld.AdvanceSteps(ref scratch, in full, 20, Dt);
        Assert.Equal(captured, Digest(world));
        SimWorld.AdvanceSteps(ref world, in full, 20, Dt);
        Assert.Equal(Digest(world), Digest(scratch));
        Assert.True(SimWorld.TryRestoreSnapshot(in capture, ref scratch));
        Assert.Equal(captured, Digest(scratch));

        var lighter = new SimWorld(Dt, 7, 4, 4, 23, setup, initial with { FuelBurnedKg = 1 });
        var heavier = new SimWorld(Dt, 7, 4, 4, 23, setup, initial);
        Assert.NotEqual(Digest(heavier), Digest(lighter));

        SimWorld.AdvanceSteps(ref world, in full, 2000, Dt);
        long before = GC.GetAllocatedBytesForCurrentThread();
        SimWorld.AdvanceSteps(ref world, in full, 1000, Dt);
        Assert.Equal(0, GC.GetAllocatedBytesForCurrentThread() - before);
    }

    [Theory]
    [InlineData(true, -1)]
    [InlineData(true, 201)]
    [InlineData(true, double.NaN)]
    [InlineData(false, 1)]
    public void InitialFuelOutsideTheTankIsRejected(bool fuelled, double burned)
    {
        var setup = new FlightSetup(MakeDefinition(fuelled ? Tank : null), new TestAir(), "airframe.simdef", "air.simdef");
        Assert.Throws<ArgumentOutOfRangeException>(() =>
            new SimWorld(Dt, 7, 4, 4, 23, setup, State(default) with { FuelBurnedKg = burned }));
    }

    [Fact]
    public void FuelDefinitionBakesAsSchemaFiveAndInvalidValuesAreRejected()
    {
        string source = File.ReadAllText(Path.Combine(AppContext.BaseDirectory, "FlightFixtures", "synthetic-airframe.yaml")) +
            "\nfuel:\n  capacity_kg: 200\n  maximum_flow_kg_per_s: 24\n" +
            "  full_inertia: { x_kg_m2: 2000, y_kg_m2: 2500, z_kg_m2: 4000 }\n  full_cg_shift_x_m: 0.5\n";
        byte[] pack = ConfigBaker.Bake(source);
        Assert.Equal(5, BinaryPrimitives.ReadUInt16LittleEndian(pack.AsSpan(SimDef.HeaderSize + 4)));
        Assert.Equal(Tank, Load(pack).Fuel);
        Assert.Throws<InvalidDataException>(() => Load(ConfigBaker.Bake(
            source.Replace("capacity_kg: 200", "capacity_kg: 0", StringComparison.Ordinal))));

        byte[] crafted = (byte[])pack.Clone();
        BinaryPrimitives.WriteDoubleLittleEndian(crafted.AsSpan(crafted.Length - (6 * sizeof(double))), double.NaN);
        Assert.Throws<InvalidDataException>(() => Load(crafted));
    }

    private static AirframeDefinition Load(byte[] pack) =>
        SimDef.Load(new Dictionary<string, ReadOnlyMemory<byte>> { ["airframe.simdef"] = pack }).Airframes["airframe.simdef"];

    private static FlightState State(Vec3d velocity) =>
        new(new Vec3d(0, 0, 1000), velocity, new Quatd(0, 0, 0, 1), default);

    private static byte[] Digest(SimWorld world)
    {
        var digest = new byte[32];
        SimWorld.ComputeStateHash(in world, digest);
        return digest;
    }

    private static AirframeDefinition MakeDefinition(FuelSystem? fuel)
    {
        var inert = new AeroStation(default, 1, 0, 0, 0, 0, 0, 0);
        var tail = new AeroStation(new Vec3d(-4, 0, 0), 2, 0, 3, 0, 0, 0.3, 0.2);
        return new AirframeDefinition(1000, new Vec3d(1600, 2100, 3200), 1000,
            inert with { OffsetM = new Vec3d(0, 2, 0) }, tail, inert, inert, fuel: fuel);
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
