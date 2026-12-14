using System;
using System.Buffers.Binary;
using System.Collections.Generic;
using System.IO;
using SimCli;
using SimCore;
using SimCore.Contracts;
using Xunit;

namespace SimTests;

public sealed class ThrustTableTests
{
    private const double Dt = 1.0 / 120;
    private static readonly double[] Altitudes = [0, 10000];
    private static readonly double[] Machs = [0, 0.5, 1];

    // Synthetic shapes only: thrust falls with Mach for the propeller-like curve and rises for the jet-like one.
    private static readonly ThrustTable Prop = new(Altitudes, Machs, [1.0, 0.6, 0.3, 0.8, 0.5, 0.2]);
    private static readonly ThrustTable Jet = new(Altitudes, Machs, [1.0, 1.2, 1.6, 0.5, 0.6, 0.9]);

    [Theory]
    [InlineData(false, 0, 0.5, 0.6)]
    [InlineData(false, 5000, 0.25, 0.725)]
    [InlineData(false, -500, -1, 1.0)]
    [InlineData(false, 20000, 3, 0.2)]
    [InlineData(false, 20000, 0.75, 0.35)]
    [InlineData(true, 0, 0.75, 1.4)]
    [InlineData(true, 5000, 0.75, 1.075)]
    [InlineData(true, -500, 3, 1.6)]
    [InlineData(true, 20000, -1, 0.5)]
    public void InterpolatesBilinearlyAndClampsAtTheEdges(bool jet, double altitude, double mach, double expected) =>
        Assert.Equal(expected, (jet ? Jet : Prop).Evaluate(altitude, mach), 12);

    [Theory]
    [InlineData(false)]
    [InlineData(true)]
    public void ThrustScalesTheSpooledThrottleAtLocalAltitudeAndMachWithoutChangingFuelFlow(bool jet)
    {
        ThrustTable table = jet ? Jet : Prop;
        var air = new TestAir(2000);
        var setup = new FlightSetup(MakeDefinition(table), air, "airframe.simdef", "air.simdef");
        var plain = new FlightSetup(MakeDefinition(null), air, "airframe.simdef", "air.simdef");
        // 85 m/s through the air at a sound speed of 340 m/s is Mach 0.25; the origin adds 2000 m to z = 1000 m.
        FlightState state = State(new Vec3d(95, 0, 0));
        var idle = new PlayerInput { ThrottleLin = 0.2 };
        var full = new PlayerInput { ThrottleLin = 1 };
        state = FlightDynamics.Step(setup, state, idle, 0, Dt) with
        {
            PositionM = state.PositionM,
            VelocityMps = state.VelocityMps
        };

        FlightState next = FlightDynamics.Step(setup, state, full, Dt, Dt);
        FlightState reference = FlightDynamics.Step(plain, state, full, Dt, Dt);
        double multiplier = table.Evaluate(3000, 0.25);
        double spooled = 0.2 + (0.8 * (1 - Math.Exp(-Dt / 0.5)));
        Assert.Equal(1000 * multiplier * spooled / (1100 - state.FuelBurnedKg) * Dt, next.VelocityMps.X - state.VelocityMps.X, 9);
        Assert.Equal(reference.Thrust, next.Thrust);
        Assert.Equal(reference.FuelBurnedKg, next.FuelBurnedKg);
    }

    [Fact]
    public void AFlatTableFliesLikeNoTableAndTableFlightDoesNotAllocate()
    {
        var flat = new ThrustTable(Altitudes, Machs, [1, 1, 1, 1, 1, 1]);
        var air = new TestAir(0);
        var world = new SimWorld(Dt, 7, 4, 4, 23,
            new FlightSetup(MakeDefinition(flat), air, "airframe.simdef", "air.simdef"), State(new Vec3d(95, 0, 3)));
        var plain = new SimWorld(Dt, 7, 4, 4, 23,
            new FlightSetup(MakeDefinition(null), air, "airframe.simdef", "air.simdef"), State(new Vec3d(95, 0, 3)));
        var input = new PlayerInput { ThrottleLin = 0.7, PitchLin = 0.1 };
        SimWorld.AdvanceSteps(ref world, in input, 240, Dt);
        SimWorld.AdvanceSteps(ref plain, in input, 240, Dt);
        Assert.Equal(plain.AirframeState, world.AirframeState);

        var jet = new SimWorld(Dt, 7, 4, 4, 23,
            new FlightSetup(MakeDefinition(Jet), air, "airframe.simdef", "air.simdef"), State(new Vec3d(95, 0, 3)));
        SimWorld.AdvanceSteps(ref jet, in input, 600, Dt);
        long before = GC.GetAllocatedBytesForCurrentThread();
        SimWorld.AdvanceSteps(ref jet, in input, 1000, Dt);
        Assert.Equal(0, GC.GetAllocatedBytesForCurrentThread() - before);
    }

    [Fact]
    public void RaisedAtmosphereOriginRaisesTheTableAltitude()
    {
        var raised = new AtmosphereService(1500, []);
        Assert.Equal(2500, ((IAtmosphereService)raised).GeometricAltitudeM(new Vec3d(0, 0, 1000)));
    }

    [Fact]
    public void TableBakesAsSchemaSevenAloneOrWithControlAndInvalidTablesAreRejected()
    {
        string baseline = File.ReadAllText(Path.Combine(AppContext.BaseDirectory, "FlightFixtures", "synthetic-airframe.yaml"));
        string source = baseline + Yaml;
        foreach (string extra in new[] { "", ControlLawTests.Control("fbw") })
        {
            byte[] pack = ConfigBaker.Bake(source + extra);
            Assert.Equal(7, BinaryPrimitives.ReadUInt16LittleEndian(pack.AsSpan(SimDef.HeaderSize + 4)));
            AirframeDefinition aircraft = Load(pack);
            Assert.Equal(extra.Length > 0, aircraft.Control is not null);
            Assert.Equal(0.55, aircraft.ThrustTable!.Evaluate(5000, 0.5), 12);
        }

        foreach ((string from, string to) in new[]
        {
            ("mach: [0, 0.5, 1]", "mach: [0, 0.5, 0.5]"),
            ("mach: [0, 0.5, 1]", "mach: [-1, 0.5, 1]"),
            ("altitude_m: 10000", "altitude_m: 0"),
            ("[1.0, 0.6, 0.3]", "[1.0, -0.1, 0.3]"),
            ("[1.0, 0.6, 0.3]", "[1.0, 0.6]"),
            ("    - { altitude_m: 10000, multiplier_lin: [0.8, 0.5, 0.2] }\n", "")
        })
        {
            Assert.Contains(from, source, StringComparison.Ordinal);
            Assert.Throws<InvalidDataException>(() => Load(ConfigBaker.Bake(source.Replace(from, to, StringComparison.Ordinal))));
        }
    }

    [Fact]
    public void TheDocumentedSchemaExampleBakesAndLoads()
    {
        string document = File.ReadAllText(Path.Combine(AppContext.BaseDirectory, "AIRFRAME_SCHEMA.md")).ReplaceLineEndings("\n");
        int start = document.IndexOf("```yaml\n", StringComparison.Ordinal) + "```yaml\n".Length;
        int end = document.IndexOf("\n```", start, StringComparison.Ordinal);
        AirframeDefinition aircraft = Load(ConfigBaker.Bake(document[start..end]));
        Assert.NotNull(aircraft.ThrustTable);
        Assert.NotNull(aircraft.Control);
        Assert.NotNull(aircraft.Fuel);
    }

    internal const string Yaml = "\nthrust_table:\n  mach: [0, 0.5, 1]\n  rows:\n" +
        "    - { altitude_m: 0, multiplier_lin: [1.0, 0.6, 0.3] }\n" +
        "    - { altitude_m: 10000, multiplier_lin: [0.8, 0.5, 0.2] }\n";

    private static AirframeDefinition Load(byte[] pack) =>
        SimDef.Load(new Dictionary<string, ReadOnlyMemory<byte>> { ["airframe.simdef"] = pack }).Airframes["airframe.simdef"];

    private static FlightState State(Vec3d velocity) =>
        new(new Vec3d(0, 0, 1000), velocity, new Quatd(0, 0, 0, 1), default);

    private static AirframeDefinition MakeDefinition(ThrustTable? table)
    {
        var inert = new AeroStation(default, 1, 0, 0, 0, 0, 0, 0);
        return new AirframeDefinition(1000, new Vec3d(1600, 2100, 3200), 1000,
            inert with { OffsetM = new Vec3d(0, 2, 0) }, inert, inert, inert, thrustLagS: 0.5,
            fuel: new FuelSystem(100, 10, new Vec3d(1800, 2300, 3400), 0), thrustTable: table);
    }

    private sealed class TestAir(double originAltitudeM) : IAtmosphereService
    {
        public AtmosphereSample Sample(Vec3d positionM, double simTimeS) => new()
        {
            TemperatureK = 288.15,
            DensityKgM3 = 1.2,
            SpeedOfSoundMps = 340,
            WindMps = new Vec3d(10, 0, 0)
        };

        public double GeometricAltitudeM(Vec3d positionM) => originAltitudeM + positionM.Z;
    }
}
