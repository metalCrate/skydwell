using System;
using System.Collections.Generic;
using System.IO;
using SimCli;
using SimCore;
using SimCore.Contracts;
using Xunit;

namespace SimTests;

// Analytically constructed aircraft that describe nothing real.
public sealed class TableFlightTests
{
    private const double Degree = Math.PI / 180;
    private const double Dt = 1.0 / 120;
    private const double Area = 16, Span = 10, Chord = 1.6;
    private static readonly AtmosphereService Still = new(0, []);

    [Fact]
    public void MomentsMoveFromTheirReferenceToTheCenterOfGravityOnce()
    {
        AirframeDefinition aircraft = Load(Source());
        FlightState state = Level(100);
        FlightLoads loads = FlightDynamics.Evaluate(aircraft, Still, state, new PlayerInput { ThrottleLin = 1 }, 0);

        // At zero incidence: Cz -0.3 and Cm 0.04, referred to a point 0.5 m aft and 0.2 m below.
        double qs = DynamicPressure(state) * Area;
        double fx = -0.03 * qs, fz = -0.3 * qs;
        Near(fx + 4000, loads.ForceBodyN.X);
        Near(0, loads.ForceBodyN.Y);
        Near(fz, loads.ForceBodyN.Z);
        Near(0, loads.MomentBodyNm.X);
        Near((qs * Chord * 0.04) + (0.2 * fx) + (0.5 * fz), loads.MomentBodyNm.Y);
        Near(0, loads.MomentBodyNm.Z);
        Assert.Equal(AeroRanges.None, loads.OutOfRange);
    }

    [Fact]
    public void TheArmFollowsTheCenterOfGravityAsFuelBurns()
    {
        AirframeDefinition aircraft = Load(Source() + "\nfuel:\n  capacity_kg: 100\n  maximum_flow_kg_per_s: 0.1\n" +
            "  full_inertia: { x_kg_m2: 1700, y_kg_m2: 2200, z_kg_m2: 3300, xz_kg_m2: 100 }\n  full_cg_shift_x_m: 0.25\n");
        FlightState full = Level(100);
        FlightLoads heavy = FlightDynamics.Evaluate(aircraft, Still, full, default, 0);
        FlightLoads empty = FlightDynamics.Evaluate(aircraft, Still, full with { FuelBurnedKg = 100 }, default, 0);

        Near(0.25 * heavy.ForceBodyN.Z, heavy.MomentBodyNm.Y - empty.MomentBodyNm.Y);
    }

    [Fact]
    public void SurfacesRatesAndSideslipDriveTheirOwnTables()
    {
        AirframeDefinition aircraft = Load(Source(reference: "x_m: 0, y_m: 0, z_m: 0"));
        FlightState state = Level(100);
        double qs = DynamicPressure(state) * Area;
        var input = new PlayerInput { PitchLin = 0.5, RollLin = -0.5, YawLin = 1 };
        FlightLoads deflected = FlightDynamics.Evaluate(aircraft, Still, state, input, 0);
        Near(qs * Span * (-0.5 * 20 * Degree * 0.15), deflected.MomentBodyNm.X);
        Near(qs * Chord * (0.04 + (0.8 * 12.5 * Degree)), deflected.MomentBodyNm.Y);
        Near(qs * Span * (25 * Degree * 0.06), deflected.MomentBodyNm.Z);

        var rates = new Vec3d(0.4, 0.3, 0.2);
        FlightLoads rotating = FlightDynamics.Evaluate(aircraft, Still, state with { BodyRatesRadps = rates }, default, 0);
        Near(qs * Span * (-0.4 * rates.X * Span / 200), rotating.MomentBodyNm.X);
        Near(qs * Chord * (0.04 - (8 * rates.Y * Chord / 200)), rotating.MomentBodyNm.Y);
        Near(qs * Span * (-0.12 * rates.Z * Span / 200), rotating.MomentBodyNm.Z);

        // Wind from the right: side force left, nose right.
        FlightState slipping = state with { VelocityMps = new Vec3d(10, 100, 0) };
        double beta = Math.Atan2(10, 100), slipQs = DynamicPressure(slipping) * Area;
        FlightLoads slip = FlightDynamics.Evaluate(aircraft, Still, slipping, default, 0);
        Near(slipQs * -0.5 * beta, slip.ForceBodyN.Y);
        Near(slipQs * Span * 0.1 * beta, slip.MomentBodyNm.Z);
    }

    [Fact]
    public void TheWorldReportsEdgeHoldingAndFliesTheSame()
    {
        // The declared range is narrower than the table, so only the declaration can raise this flag.
        SimDefSet assets = Assets(Source(alphaRange: "minimum_deg: -5, maximum_deg: 5"));
        FlightState inside = Level(100);
        FlightState steep = inside with { VelocityMps = new Vec3d(0, 100, -20) };

        SimWorld world = World(assets, inside);
        SimWorld.AdvanceSteps(ref world, default, 1, Dt);
        Assert.Equal(AeroRanges.None, world.LastAerodynamicRanges);

        world = World(assets, steep);
        SimWorld.AdvanceSteps(ref world, default, 1, Dt);
        Assert.Equal(AeroRanges.Alpha, world.LastAerodynamicRanges);

        // The same tables with a wide declaration raise no flag and reach the same state.
        SimWorld undeclared = World(Assets(Source()), steep);
        SimWorld.AdvanceSteps(ref undeclared, default, 1, Dt);
        Assert.Equal(AeroRanges.None, undeclared.LastAerodynamicRanges);
        Assert.Equal(undeclared.AirframeState, world.AirframeState);
    }

    [Fact]
    public void TableFlightIsDeterministicRestorableAndAllocationFree()
    {
        SimDefSet assets = Assets(Source() + ControlLawTests.Control("fbw"));
        var input = new PlayerInput { ThrottleLin = 0.8, PitchLin = 0.3, RollLin = 0.5, YawLin = -0.2 };
        SimWorld first = World(assets, Level(100));
        SimWorld second = World(assets, Level(100));
        SimWorld.AdvanceSteps(ref first, input, 60, Dt);
        SimWorld.AdvanceSteps(ref second, input, 60, Dt);
        SimSnapshot snapshot = SimWorld.CaptureSnapshot(first);

        long before = GC.GetAllocatedBytesForCurrentThread();
        SimWorld.AdvanceSteps(ref first, input, 240, Dt);
        Assert.Equal(0, GC.GetAllocatedBytesForCurrentThread() - before);

        SimWorld.AdvanceSteps(ref second, input, 240, Dt);
        Assert.Equal(Hash(first), Hash(second));
        Assert.True(SimWorld.TryRestoreSnapshot(snapshot, ref second));
        SimWorld.AdvanceSteps(ref second, input, 240, Dt);
        Assert.Equal(Hash(first), Hash(second));
    }

    [Fact]
    public void TheSolverTrimsATableAircraftAndRollsAtTheAnalyticRate()
    {
        var solver = PerformanceSolver.ForGrossMass(Load(Source()), 1000);
        PerformanceSolver.Point top = solver.MaximumLevelSpeed(0)!.Value;
        Assert.Equal(AeroRanges.None, solver.OutOfRange(0, top));
        Assert.True(solver.BestClimb(0)!.Value.ClimbMps > 1);
        Assert.NotNull(solver.BestSustainedTurn(0));

        // Steady roll: aileron moment balances damping, pb/2V = Cl_da * da / -Cl_p.
        PerformanceSolver.Roll roll = solver.FlyRoll(0, 80, 1, Math.PI / 2)!.Value;
        double expected = 0.15 * 20 * Degree / 0.4 * 2 * 80 / Span;
        Assert.InRange(roll.PeakRadps, 0.9 * expected, 1.1 * expected);
    }

    [Fact]
    public void AStallIsReportedOnlyWhereLiftPeaksInsideTheData()
    {
        // Moments about the center of gravity keep the trim within the elevator data.
        const string atCg = "x_m: 0, y_m: 0, z_m: 0";
        var rising = PerformanceSolver.ForGrossMass(Load(Source(atCg)), 1000);
        Assert.True(rising.MinimumSpeed(0)!.Value.NotFound);

        var peaked = PerformanceSolver.ForGrossMass(Load(Source(atCg, lift: "[0.54, -0.3, -1.35, -0.9]",
            liftAxis: "[-12, 0, 15, 30]")), 1000);
        PerformanceSolver.Stall stall = peaked.MinimumSpeed(0)!.Value;
        Assert.False(stall.NotFound);
        Assert.InRange(stall.Point.AlphaRad, 14 * Degree, 16 * Degree);
    }

    [Fact]
    public void TheSolverKeepsInsideBothEndsOfTheAlphaRange()
    {
        // Level flight here needs about -3 degrees.
        var narrow = PerformanceSolver.ForGrossMass(Load(Source(alphaRange: "minimum_deg: -1, maximum_deg: 30")), 1000);
        Assert.Null(narrow.MaximumLevelSpeed(0));
        Assert.False(narrow.Flyable(new PerformanceSolver.Point(100, -2 * Degree, 0, 0, 0, 0, 0, 0)));
        Assert.Null(narrow.RollStart(0, 120, 1));

        var positive = PerformanceSolver.ForGrossMass(Load(Source("x_m: 0, y_m: 0, z_m: 0",
            alphaRange: "minimum_deg: 4, maximum_deg: 30")), 1000);
        Assert.True(positive.MinimumSpeed(0)!.Value.LiftToDragAlphaRad >= 4 * Degree);
    }

    [Fact]
    public void ReportedResultsCarryTheEdgesTheyHeld()
    {
        // Full aileron is 20 degrees; the data stops at 10.
        string source = Source().Replace("variable: aileron, breakpoints_deg: [-20, 20]",
            "variable: aileron, breakpoints_deg: [-10, 10]", StringComparison.Ordinal);
        var solver = PerformanceSolver.ForGrossMass(Load(source), 1000);
        Assert.NotNull(solver.RollRate(0, solver.MaximumLevelSpeed(0)!.Value, out AeroRanges steady));
        Assert.Equal(AeroRanges.Aileron, steady);
        Assert.Equal(AeroRanges.Aileron, solver.FlyRoll(0, 80, 1, Math.PI / 2)!.Value.OutOfRange);

        string[] lines = Run(source, ["performance", "0"], ["roll", "0", "80", "1", "90"]);
        Assert.Contains("out-of-range=Aileron", lines[1], StringComparison.Ordinal);
        Assert.Contains("out-of-range=Aileron", lines[^1], StringComparison.Ordinal);
    }

    [Fact]
    public void EveryReportedLineAndTraceRowCarriesItsEdges()
    {
        // A zero side force over a narrow alpha axis raises the flag without changing the flight.
        string narrow = Source("x_m: 0, y_m: 0, z_m: 0").Replace("- { coefficient: cx, values: [-0.03] }",
            "- { coefficient: cx, values: [-0.03] }\n    - { coefficient: cy, axes: [ { variable: alpha, breakpoints_deg: [2, 5] } ], values: [0, 0] }",
            StringComparison.Ordinal);
        var solver = PerformanceSolver.ForGrossMass(Load(narrow), 1000);
        PerformanceSolver.Stall slowest = solver.MinimumSpeed(0)!.Value;
        Assert.True(slowest.NotFound);
        Assert.Equal(AeroRanges.Alpha, slowest.OutOfRange);
        Assert.NotNull(slowest.Trimmable);
        Assert.Equal(AeroRanges.Alpha, slowest.TrimmableOutOfRange);
        Assert.Equal(AeroRanges.Alpha, slowest.LiftToDragOutOfRange);

        string[] lines = Run(narrow, ["performance", "0"], ["roll", "0", "80", "1", "90", "trace"]);
        Assert.Contains("out-of-range=Alpha", lines[0], StringComparison.Ordinal);
        Assert.Contains("stall=not-found-within-alpha-range", lines[1], StringComparison.Ordinal);
        Assert.Contains("out-of-range=Alpha", lines[1], StringComparison.Ordinal);
        Assert.EndsWith(",out-of-range", lines[2].TrimEnd(), StringComparison.Ordinal);
        Assert.All(lines[3..^1], row => Assert.Equal(15, row.Split(',').Length));
        Assert.Contains(lines[3..^1], row => row.TrimEnd().EndsWith(",Alpha", StringComparison.Ordinal));
    }

    [Fact]
    public void TheMinimumTrimSpeedCarriesEdgesTheStallDoesNot()
    {
        // A glider, so the line holds only the stall and the minimum trim. Short elevator travel keeps the trim
        // near 10 degrees, below the narrow axis, while the stall at 15 degrees lies inside it.
        string source = Source("x_m: 0, y_m: 0, z_m: 0", liftAxis: "[-12, 0, 15, 30]", lift: "[0.54, -0.3, -1.35, -0.9]")
            .Replace("maximum_thrust_n: 4000", "maximum_thrust_n: 0", StringComparison.Ordinal)
            .Replace("pitch_deg: 25", "pitch_deg: 5", StringComparison.Ordinal)
            .Replace("- { coefficient: cx, values: [-0.03] }",
                "- { coefficient: cx, values: [-0.03] }\n    - { coefficient: cy, axes: [ { variable: alpha, breakpoints_deg: [12, 30] } ], values: [0, 0] }",
                StringComparison.Ordinal);
        PerformanceSolver.Stall stall = PerformanceSolver.ForGrossMass(Load(source), 1000).MinimumSpeed(0)!.Value;
        Assert.False(stall.NotFound);
        Assert.Equal(AeroRanges.None, stall.OutOfRange);
        Assert.Equal(AeroRanges.Alpha, stall.TrimmableOutOfRange);

        string line = Run(source, ["performance", "0"])[1];
        Assert.Contains("min-trim-cas-mps=", line, StringComparison.Ordinal);
        Assert.Contains("out-of-range=Alpha", line, StringComparison.Ordinal);
    }

    [Fact]
    public void EnergyRowsNameTheEdgesTheyHeld()
    {
        string[] lines = Run(Source(alphaRange: "minimum_deg: -10, maximum_deg: 30"), ["em", "0"]);
        Assert.EndsWith(",out-of-range", lines[0].TrimEnd(), StringComparison.Ordinal);
        Assert.All(lines, line => Assert.Equal(10, line.Split(',').Length));
        Assert.Contains(lines, line => line.StartsWith("instantaneous,", StringComparison.Ordinal));
        Assert.Contains(lines, line => line.StartsWith("sustained,", StringComparison.Ordinal));
    }

    // Runs SimCli commands against the airframe at 1000 kg and returns the printed lines.
    private static string[] Run(string airframe, params string[][] commands)
    {
        string folder = Path.Combine(Path.GetTempPath(), "skydwell-table-" + Guid.NewGuid().ToString("N"));
        TextWriter console = Console.Out;
        try
        {
            string sources = Directory.CreateDirectory(Path.Combine(folder, "yaml")).FullName;
            File.WriteAllText(Path.Combine(sources, "a.yaml"), airframe);
            File.Copy(Path.Combine(AppContext.BaseDirectory, "FlightFixtures", "air.yaml"), Path.Combine(sources, "air.yaml"));
            string packs = Path.Combine(folder, "packs");
            ConfigBaker.PublishDirectory(sources, packs);

            using var output = new StringWriter();
            Console.SetOut(output);
            var main = typeof(ConfigBaker).Assembly.EntryPoint!;
            foreach (string[] command in commands)
            {
                string[] arguments = [command[0], packs, "a.simdef", "1000", .. command[1..]];
                Assert.Equal(0, main.Invoke(null, [arguments]));
            }

            return output.ToString().Split('\n', StringSplitOptions.RemoveEmptyEntries);
        }
        finally
        {
            Console.SetOut(console);
            Directory.Delete(folder, true);
        }
    }

    [Theory]
    [InlineData("\nright_wing: { area_m2: 1 }")]
    [InlineData("\nfuselage: { area_m2: 1 }")]
    [InlineData("\nhorizontal_tail_lag_s: 0.1")]
    public void ATableAirframeTakesNoStationKeys(string extra) =>
        Assert.Throws<InvalidDataException>(() => ConfigBaker.Bake(Source() + extra));

    [Fact]
    public void TruncatedTablePacksAreRejected()
    {
        byte[] pack = ConfigBaker.Bake(Source() + ControlLawTests.Control("fbw"));
        for (int cut = 1; cut <= pack.Length - SimDef.HeaderSize - SimDef.SectionHeaderSize; cut += 5)
        {
            byte[] shortened = pack.AsSpan(0, pack.Length - cut).ToArray();
            BitConverter.TryWriteBytes(shortened.AsSpan(16), shortened.Length - SimDef.HeaderSize);
            BitConverter.TryWriteBytes(shortened.AsSpan(SimDef.HeaderSize + 8),
                shortened.Length - SimDef.HeaderSize - SimDef.SectionHeaderSize);
            Assert.Throws<InvalidDataException>(() => SimDef.Load(
                new Dictionary<string, ReadOnlyMemory<byte>> { ["a.simdef"] = shortened }));
        }
    }

    private static void Near(double expected, double actual) =>
        Assert.InRange(actual - expected, -1e-6, 1e-6);

    private static FlightState Level(double speed) =>
        new(new Vec3d(0, 0, 100), new Vec3d(0, speed, 0), FrameRotation.BodyToWorld(0, 0, 0), default);

    private static double DynamicPressure(in FlightState state)
    {
        Vec3d v = state.VelocityMps;
        return 0.5 * Still.Sample(state.PositionM, 0).DensityKgM3 * ((v.X * v.X) + (v.Y * v.Y) + (v.Z * v.Z));
    }

    private static byte[] Hash(SimWorld world)
    {
        var digest = new byte[32];
        SimWorld.ComputeStateHash(world, digest);
        return digest;
    }

    private static AirframeDefinition Load(string yaml) => Assets(yaml).Airframes["a.simdef"];

    private static SimDefSet Assets(string yaml) => SimDef.Load(new Dictionary<string, ReadOnlyMemory<byte>>
    {
        ["a.simdef"] = ConfigBaker.Bake(yaml),
        ["air.simdef"] = ConfigBaker.Bake(File.ReadAllText(
            Path.Combine(AppContext.BaseDirectory, "FlightFixtures", "air.yaml"))),
    });

    private static SimWorld World(SimDefSet assets, FlightState initial) =>
        SimWorld.CreateFlight(Dt, 1, 4, 4, assets, "a.simdef", "air.simdef", initial);

    // Level and facing north, so body forward is world +Y, right is +X and incidence comes from the velocity alone.
    private static string Source(string reference = "x_m: -0.5, y_m: 0, z_m: 0.2",
        string alphaRange = "minimum_deg: -10, maximum_deg: 30", string liftAxis = "[-10, 0, 30]",
        string? lift = null)
    {
        lift ??= FormattableString.Invariant($"[{-0.3 + (4.2 * 10 * Degree)}, -0.3, {-0.3 - (4.2 * 30 * Degree)}]");
        return FormattableString.Invariant($$"""
            role: airframe
            meta:
              schema_version: 1
              status: draft
              sources: []
              estimates:
                - "Every value is synthetic test data and describes no real aircraft."
            mass_kg: 1000
            inertia: { x_kg_m2: 1600, y_kg_m2: 2100, z_kg_m2: 3200, xz_kg_m2: 100 }
            maximum_thrust_n: 4000
            aerodynamics:
              reference: { area_m2: {{Area}}, span_m: {{Span}}, chord_m: {{Chord}} }
              moment_reference: { {{reference}} }
              surface_limits: { roll_deg: 20, pitch_deg: 25, yaw_deg: 25 }
              alpha_range: { {{alphaRange}} }
              beta_range: { minimum_deg: -20, maximum_deg: 20 }
              terms:
                - { coefficient: cx, values: [-0.03] }
                - coefficient: cy
                  axes: [ { variable: beta, breakpoints_deg: [-20, 20] } ]
                  values: [{{0.5 * 20 * Degree}}, {{-0.5 * 20 * Degree}}]
                - coefficient: cz
                  axes: [ { variable: alpha, breakpoints_deg: {{liftAxis}} } ]
                  values: {{lift}}
                - coefficient: cl
                  axes: [ { variable: aileron, breakpoints_deg: [-20, 20] } ]
                  values: [{{-0.15 * 20 * Degree}}, {{0.15 * 20 * Degree}}]
                - { coefficient: cl, rate: roll, values: [-0.4] }
                - { coefficient: cm, values: [0.04] }
                - coefficient: cm
                  axes: [ { variable: alpha, breakpoints_deg: [-30, 30] } ]
                  values: [{{0.6 * 30 * Degree}}, {{-0.6 * 30 * Degree}}]
                - coefficient: cm
                  axes: [ { variable: elevator, breakpoints_deg: [-25, 25] } ]
                  values: [{{-0.8 * 25 * Degree}}, {{0.8 * 25 * Degree}}]
                - { coefficient: cm, rate: pitch, values: [-8] }
                - coefficient: cn
                  axes: [ { variable: beta, breakpoints_deg: [-20, 20] } ]
                  values: [{{-0.1 * 20 * Degree}}, {{0.1 * 20 * Degree}}]
                - coefficient: cn
                  axes: [ { variable: rudder, breakpoints_deg: [-25, 25] } ]
                  values: [{{-0.06 * 25 * Degree}}, {{0.06 * 25 * Degree}}]
                - { coefficient: cn, rate: yaw, values: [-0.12] }
            """);
    }
}
