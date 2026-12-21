using System;
using System.Collections.Generic;
using System.Globalization;
using System.IO;
using System.Linq;
using SimCli;
using SimCore;
using SimCore.Contracts;
using Xunit;

namespace SimTests;

// B1 required-throttle equilibrium trim. The fixture is a synthetic Mach-coupled table airframe with a dual-regime
// dry/afterburner engine; every value is synthetic test data and describes no real aircraft. Existing Turning and
// MaximumLevelSpeed remain full-throttle performance APIs with the along-path force free; the trim APIs solve
// required thrust as a free continuous unknown and report Ps == 0 equilibria with an explicit throttle status.
public sealed class TrimEquilibriumTests
{
    private const double GravityMps2 = 9.80665;
    private const double AltitudeM = 11_000;
    private const double DashAltitudeM = 15_000;
    private const double FuelKg = 800;
    private const double StepDt = 1.0 / 120;

    // Aero Mach knots include every transonic knot of the engine grid and extra supersonic knots.
    private static readonly double[] AeroMachs = [0.2, 0.8, 0.9, 0.95, 1.0, 1.05, 1.1, 1.2, 1.4, 1.7, 2.0, 2.2, 2.3];
    private static readonly double[] ClAlpha = [4.2, 4.4, 4.0, 3.6, 3.2, 2.8, 2.6, 2.4, 2.2, 2.0, 1.8, 1.7, 1.65];
    private static readonly double[] Cd0 = [0.020, 0.022, 0.028, 0.040, 0.055, 0.060, 0.058, 0.050, 0.042, 0.038, 0.036, 0.036, 0.036];
    private static readonly double[] KInduced = [0.10, 0.10, 0.10, 0.11, 0.11, 0.12, 0.12, 0.12, 0.12, 0.12, 0.12, 0.12, 0.12];
    private static readonly double[] Cm0Table = [-0.030, -0.030, -0.032, -0.035, -0.040, -0.045, -0.050, -0.055, -0.060, -0.065, -0.070, -0.070, -0.070];
    private static readonly double[] AlphaDeg = [-12, -6, 0, 6, 12, 18, 24, 30];
    private static readonly double[] EngineMachs = [0.2, 0.4, 0.6, 0.8, 0.9, 0.95, 1.0, 1.05, 1.1, 1.2, 1.4, 1.7, 2.0, 2.2];
    private static readonly double[] Idle11 = [1500, 1450, 1400, 1400, 1350, 1300, 1250, 1200, 1150, 1100, 1050, 1000, 950, 900];
    private const double Mil11 = 16_300;
    private const double AbMax11 = 52_000;

    private static readonly string LegacySource = File.ReadAllText(
        Path.Combine(AppContext.BaseDirectory, "FlightFixtures", "synthetic-airframe.yaml")).ReplaceLineEndings("\n");

    private static readonly AirframeDefinition BaseAircraft = Load(Fixture());
    private static readonly AirframeDefinition GapAircraft = Load(Fixture(abMin: 0.5));
    private static readonly AirframeDefinition BinaryAircraft = Load(Fixture(abMin: 1.0));
    private static readonly AirframeDefinition DryOnlyAircraft = Load(Fixture(milThrottle: 1.0, afterburner: false));
    private static readonly AirframeDefinition WaveAircraft = Load(Fixture(waveDrag: true));
    private static readonly AirframeDefinition LegacyAircraft = Load(LegacySource);

    private static string Num(double value) => value.ToString("R", CultureInfo.InvariantCulture);

    private static string Arr(IEnumerable<double> values) => string.Join(", ", values.Select(Num));

    // Builds the synthetic trim fixture. ab_min_fraction selects the throttle map variant: 0 continuous branches,
    // 0.5 a distinct light-off gap, 1.0 a binary afterburner. mil_throttle 1 with no AB tables is dry-only.
    private static string Fixture(double abMin = 0.0, double milThrottle = 0.8, bool afterburner = true, bool waveDrag = false)
    {
        double[] alphaRad = AlphaDeg.Select(deg => deg * Math.PI / 180).ToArray();
        var cx = new List<double>();
        var cz = new List<double>();
        for (int a = 0; a < alphaRad.Length; a++)
        {
            for (int m = 0; m < AeroMachs.Length; m++)
            {
                double alpha = alphaRad[a];
                double cl = ClAlpha[m] * alpha;
                double cd = Cd0[m] + (KInduced[m] * cl * cl);
                // Wind-axis CL/CD expressed in body axes so lift is normal to and drag opposite the wind.
                cx.Add((-cd * Math.Cos(alpha)) + (cl * Math.Sin(alpha)));
                cz.Add((-cd * Math.Sin(alpha)) - (cl * Math.Cos(alpha)));
            }
        }

        double[] cmAlpha = alphaRad.Select(a => -0.30 * a).ToArray();
        double pitchTravel = 25 * Math.PI / 180;
        var yaml = new List<string>
        {
            "role: airframe",
            "meta:",
            "  schema_version: 1",
            "  status: draft",
            "  sources: []",
            "  estimates:",
            "    - \"Synthetic trim fixture; describes no real aircraft.\"",
            "mass_kg: 1000",
            "inertia: { x_kg_m2: 1600, y_kg_m2: 2100, z_kg_m2: 3200 }",
            "fuel:",
            "  capacity_kg: 800",
            "  full_inertia: { x_kg_m2: 1600, y_kg_m2: 2100, z_kg_m2: 3200 }",
            "  full_cg_shift_x_m: 0",
            "aerodynamics:",
            "  reference: { area_m2: 20, span_m: 9, chord_m: 2.22 }",
            "  moment_reference: { x_m: 0, y_m: 0, z_m: 0 }",
            "  surface_limits: { roll_deg: 20, pitch_deg: 25, yaw_deg: 30 }",
            "  alpha_range: { minimum_deg: -12, maximum_deg: 30 }",
            "  beta_range: { minimum_deg: -15, maximum_deg: 15 }",
            "  terms:",
            "    - coefficient: cx",
            "      axes:",
            "        - { variable: alpha, breakpoints_deg: [" + Arr(AlphaDeg) + "] }",
            "        - { variable: mach, breakpoints_lin: [" + Arr(AeroMachs) + "] }",
            "      values: [" + Arr(cx) + "]",
            "    - coefficient: cy",
            "      axes:",
            "        - { variable: beta, breakpoints_deg: [-15, 0, 15] }",
            "      values: [0.15, 0, -0.15]",
            "    - coefficient: cz",
            "      axes:",
            "        - { variable: alpha, breakpoints_deg: [" + Arr(AlphaDeg) + "] }",
            "        - { variable: mach, breakpoints_lin: [" + Arr(AeroMachs) + "] }",
            "      values: [" + Arr(cz) + "]",
            "    - coefficient: cl",
            "      axes:",
            "        - { variable: beta, breakpoints_deg: [-15, 0, 15] }",
            "      values: [0.01309, 0, -0.01309]",
            "    - { coefficient: cl, axes: [{ variable: aileron, breakpoints_deg: [-20, 20] }], values: [-0.05236, 0.05236] }",
            "    - { coefficient: cl, rate: roll, values: [-0.4] }",
            "    - coefficient: cm",
            "      axes:",
            "        - { variable: mach, breakpoints_lin: [" + Arr(AeroMachs) + "] }",
            "      values: [" + Arr(Cm0Table) + "]",
            "    - coefficient: cm",
            "      axes:",
            "        - { variable: alpha, breakpoints_deg: [" + Arr(AlphaDeg) + "] }",
            "      values: [" + Arr(cmAlpha) + "]",
            "    - { coefficient: cm, axes: [{ variable: elevator, breakpoints_deg: [-25, 25] }], values: [" +
                Num(-0.75 * pitchTravel) + ", " + Num(0.75 * pitchTravel) + "] }",
            "    - { coefficient: cm, rate: pitch, values: [-6.0] }",
            "    - coefficient: cn",
            "      axes:",
            "        - { variable: beta, breakpoints_deg: [-15, 0, 15] }",
            "      values: [-0.02, 0, 0.02]",
            "    - { coefficient: cn, axes: [{ variable: rudder, breakpoints_deg: [-30, 30] }], values: [-0.10, 0.10] }",
            "    - { coefficient: cn, rate: yaw, values: [-0.15] }",
        };

        if (waveDrag)
        {
            // Whole-aircraft wave drag on the dense 0.05 Mach grid. Stacking with the per-term Mach tables is
            // explicitly allowed; trim must see the corrected drag through FlightDynamics.
            yaml.Add("allow_mach_term_stacking: true");
            yaml.Add("mach_wave_drag:");
            yaml.Add("  cl: [-0.5, 0.0, 0.5, 1.0, 1.5]");
            yaml.Add("  rows:");
            for (int i = 0; i <= 9; i++)
            {
                double mach = 0.80 + (0.05 * i);
                double peak = Math.Exp(-Math.Pow((mach - 1.03) / 0.10, 2));
                double d = 0.022 * peak;
                yaml.Add($"    - {{ mach: {Num(mach)}, delta_cd_wave: [{Num(d * 0.8)}, {Num(d * 0.9)}, {Num(d)}, {Num(d * 1.08)}, {Num(d * 1.15)}] }}");
            }
        }

        int count = EngineMachs.Length;
        double[] Scale(double[] values, double factor) => values.Select(value => value * factor).ToArray();
        string Table(string name, string valueKey, double[] seaLevel, double[] atElevenKm) => string.Join("\n",
        [
            "  " + name + ":",
            "    mach: [" + Arr(EngineMachs) + "]",
            "    rows:",
            "      - { altitude_m: 0, " + valueKey + ": [" + Arr(seaLevel) + "] }",
            "      - { altitude_m: 11000, " + valueKey + ": [" + Arr(atElevenKm) + "] }",
        ]);

        double[] mil11 = Enumerable.Repeat(Mil11, count).ToArray();
        double[] abMax11 = Enumerable.Repeat(AbMax11, count).ToArray();
        double[] tsfcDry11 = Enumerable.Repeat(0.000030, count).ToArray();
        double[] tsfcAb11 = Enumerable.Repeat(0.000060, count).ToArray();

        yaml.Add("dual_regime_propulsion:");
        yaml.Add("  mil_throttle: " + Num(milThrottle));
        if (milThrottle < 1)
        {
            yaml.Add("  ab_min_fraction: " + Num(abMin));
        }

        yaml.Add("  dry_lag_up_s: 0.5");
        yaml.Add("  dry_lag_down_s: 0.6");
        yaml.Add("  ab_lag_up_s: 0.3");
        yaml.Add("  ab_lag_down_s: 0.4");
        yaml.Add(Table("dry_idle_thrust_table", "thrust_n", Scale(Idle11, 2), Idle11));
        yaml.Add(Table("dry_mil_thrust_table", "thrust_n", Scale(mil11, 2), mil11));
        yaml.Add(Table("tsfc_dry_kg_per_n_s_table", "tsfc_kg_per_n_s", Scale(tsfcDry11, 1.2), tsfcDry11));
        if (afterburner)
        {
            yaml.Add(Table("ab_max_thrust_table", "thrust_n", Scale(abMax11, 2), abMax11));
            yaml.Add(Table("tsfc_ab_total_kg_per_n_s_table", "tsfc_kg_per_n_s", Scale(tsfcAb11, 1.1), tsfcAb11));
        }

        return string.Join("\n", yaml) + "\n";
    }

    private static AirframeDefinition Load(string yaml) =>
        SimDef.Load(new Dictionary<string, ReadOnlyMemory<byte>>
        {
            ["a.simdef"] = ConfigBaker.Bake(yaml),
        }).Airframes["a.simdef"];

    // Smallest double strictly above/below a finite value, for boundary tests at plus/minus one ulp.
    private static double NextUp(double value)
    {
        if (value == 0)
        {
            return double.Epsilon;
        }

        long bits = BitConverter.DoubleToInt64Bits(value);
        return BitConverter.Int64BitsToDouble(value > 0 ? bits + 1 : bits - 1);
    }

    private static double NextDown(double value) => -NextUp(-value);

    private static double Norm3(double[] rows, int a, int b, int c) =>
        Math.Sqrt((rows[a] * rows[a]) + (rows[b] * rows[b]) + (rows[c] * rows[c]));

    private static double Norm6(double[] rows) =>
        Math.Sqrt((rows[0] * rows[0]) + (rows[1] * rows[1]) + (rows[2] * rows[2]) +
            (rows[3] * rows[3]) + (rows[4] * rows[4]) + (rows[5] * rows[5]));

    // Independent evaluation of the six normalized equilibrium rows at a point and command throttle, using the
    // runtime FlightDynamics.Evaluate path rather than the solver's residual helper. Rows 0..2 are world
    // accelerations in g, rows 3..5 are body moments per unit weight.
    private static double[] ResidualRows(AirframeDefinition aircraft, PerformanceSolver solver, double altitudeM,
        double throttle, PerformanceSolver.Point point)
    {
        FlightState state = solver.State(altitudeM, point);
        var input = new PlayerInput
        {
            ThrottleLin = throttle,
            PitchLin = point.PitchLin,
            RollLin = point.RollLin,
            YawLin = point.YawLin,
        };
        FlightLoads loads = FlightDynamics.Evaluate(aircraft, new AtmosphereService(0, []), state, input, 0);
        var mass = FlightDynamics.Mass(aircraft, state.FuelBurnedKg);
        Vec3d force = FrameRotation.Rotate(state.BodyToWorld, loads.ForceBodyN);
        Vec3d v = state.VelocityMps;
        double omega = -point.TurnRateRadps;
        Vec3d w = state.BodyRatesRadps;
        Vec3d inertia = mass.InertiaKgM2;
        double weight = mass.MassKg * GravityMps2;
        double product = mass.ProductXzKgM2;
        double[] rows = new double[6];
        rows[0] = ((force.X / mass.MassKg) + (omega * v.Y)) / GravityMps2;
        rows[1] = ((force.Y / mass.MassKg) - (omega * v.X)) / GravityMps2;
        rows[2] = (force.Z / mass.MassKg / GravityMps2) - 1;
        rows[3] = (loads.MomentBodyNm.X - (w.Y * w.Z * (inertia.Z - inertia.Y)) + (product * w.X * w.Y)) / weight;
        rows[4] = (loads.MomentBodyNm.Y - (w.Z * w.X * (inertia.X - inertia.Z)) - (product * ((w.X * w.X) - (w.Z * w.Z)))) / weight;
        rows[5] = (loads.MomentBodyNm.Z - (w.X * w.Y * (inertia.Y - inertia.X)) - (product * w.Y * w.Z)) / weight;
        return rows;
    }

    private static void AssertRowsMatchResult(PerformanceSolver.TrimEquilibrium trim, double[] rows, bool turn = false)
    {
        double expectedResidual = turn ? Norm6(rows) : Norm3(rows, 1, 2, 4);
        Assert.InRange(Math.Abs(trim.ResidualNorm - expectedResidual), 0.0, 1e-11);
        Assert.InRange(Math.Abs(trim.SymmetryResidualNorm - Norm3(rows, 0, 3, 5)), 0.0, 1e-11);
        Assert.InRange(Math.Abs(trim.FullResidualNorm - Norm6(rows)), 0.0, 1e-11);
    }

    private static void AssertSteadyLevelRows(AirframeDefinition aircraft, PerformanceSolver solver,
        PerformanceSolver.TrimEquilibrium trim)
    {
        double[] rows = ResidualRows(aircraft, solver, trim.AltitudeM, trim.Throttle, trim.Point);
        double longitudinal = Norm3(rows, 1, 2, 4);
        double symmetry = Norm3(rows, 0, 3, 5);
        Assert.InRange(longitudinal, 0.0, 1e-8);
        Assert.InRange(symmetry, 0.0, 1e-8);
        Assert.InRange(Norm6(rows), 0.0, 1e-8);
        AssertRowsMatchResult(trim, rows);
    }

    private static void AssertSteadyTurnRows(AirframeDefinition aircraft, PerformanceSolver solver,
        PerformanceSolver.TrimEquilibrium trim)
    {
        double[] rows = ResidualRows(aircraft, solver, trim.AltitudeM, trim.Throttle, trim.Point);
        Assert.InRange(Norm6(rows), 0.0, 1e-8);
        Assert.InRange(Norm3(rows, 0, 3, 5), 0.0, 1e-8);
        AssertRowsMatchResult(trim, rows, turn: true);
    }

    // A complete engine scenario at one altitude and speed: sampled thrust boundaries, throttle detent and the
    // analytic one-sided delivered-thrust slopes of the map (dry slope below u_mil, AB slope above it).
    private readonly record struct EngineScenario(
        PerformanceSolver Solver,
        DualRegimePropulsion Prop,
        double AltitudeM,
        double SpeedMps,
        double Idle,
        double Mil,
        double AbMax,
        double UMil,
        double AbMin,
        double TMinAb,
        double DrySlope,
        double AbSlope)
    {
        internal bool HasAfterburner => Prop.HasAfterburnerTables;
    }

    private static EngineScenario Scenario(AirframeDefinition aircraft, double mach = 1.0, double fuelKg = FuelKg,
        double altitudeM = AltitudeM)
    {
        var solver = new PerformanceSolver(aircraft, fuelKg);
        DualRegimePropulsion prop = aircraft.DualRegimePropulsion!;
        double speed = mach * solver.SpeedOfSoundMps(altitudeM);
        // Same Mach the trim maps use: speed divided by the speed of sound at the trim altitude.
        double exactMach = speed / solver.SpeedOfSoundMps(altitudeM);
        prop.Sample(altitudeM, exactMach, out double idle, out double mil, out _, out double abMax, out _);
        bool hasAb = prop.HasAfterburnerTables;
        double tMinAb = hasAb ? mil + (prop.AbMinFraction * (abMax - mil)) : mil;
        double drySlope = (mil - idle) / prop.MilThrottle;
        double abSlope = hasAb && prop.AbMinFraction < 1.0
            ? (1.0 - prop.AbMinFraction) * (abMax - mil) / (1.0 - prop.MilThrottle)
            : 0.0;
        return new(solver, prop, altitudeM, speed, idle, mil, abMax, prop.MilThrottle, prop.AbMinFraction, tMinAb,
            drySlope, abSlope);
    }

    private static PerformanceSolver.TrimThrottle Map(in EngineScenario scenario, double requiredThrustN) =>
        scenario.Solver.MapRequiredThrust(scenario.AltitudeM, scenario.SpeedMps, requiredThrustN);

    private static double Delivered(in EngineScenario scenario, double throttle) =>
        scenario.Solver.ThrustAtThrottle(scenario.AltitudeM, scenario.SpeedMps, throttle);

    // Asserts the full mapping result: status, exact command u in [0, 1], delivered thrust against both the
    // engine model and the engine-at-command value, and that a Trimmed projection delivers the requirement.
    private static PerformanceSolver.TrimThrottle AssertMap(in EngineScenario scenario, double requiredThrustN,
        PerformanceSolver.TrimStatus status, double expectedThrottle, double expectedDelivered)
    {
        PerformanceSolver.TrimThrottle map = Map(scenario, requiredThrustN);
        Assert.Equal(status, map.Status);
        Assert.Equal(expectedThrottle, map.Throttle);
        Assert.InRange(map.Throttle, 0.0, 1.0);
        Assert.InRange(Math.Abs(map.DeliveredThrustN - expectedDelivered), 0.0, 1e-6);
        Assert.Equal(map.DeliveredThrustN, Delivered(scenario, map.Throttle));
        if (status == PerformanceSolver.TrimStatus.Trimmed)
        {
            Assert.InRange(Math.Abs(map.DeliveredThrustN - requiredThrustN), 0.0, 1e-6);
        }

        return map;
    }

    // ------------------------------------------------------------------------------------------------------------
    // Level and turn interior solutions across the Mach envelope.
    // ------------------------------------------------------------------------------------------------------------

    [Theory]
    [InlineData(0.2)]
    [InlineData(0.3)]
    [InlineData(0.5)]
    [InlineData(0.6)]
    [InlineData(0.8)]
    [InlineData(0.85)]
    [InlineData(0.9)]
    [InlineData(0.95)]
    [InlineData(0.975)]
    [InlineData(0.99)]
    [InlineData(1.0)]
    [InlineData(1.01)]
    [InlineData(1.025)]
    [InlineData(1.05)]
    [InlineData(1.1)]
    [InlineData(1.2)]
    [InlineData(1.4)]
    [InlineData(1.7)]
    [InlineData(2.0)]
    [InlineData(2.05)]
    [InlineData(2.1)]
    public void LevelTrimSolvesInteriorDryAndAfterburnerBranches(double mach)
    {
        AirframeDefinition aircraft = BaseAircraft;
        var solver = new PerformanceSolver(aircraft, FuelKg);
        double sound = solver.SpeedOfSoundMps(AltitudeM);
        double speed = mach * sound;
        PerformanceSolver.TrimEquilibrium? found = solver.TrimLevelEquilibrium(AltitudeM, speed);
        Assert.True(found.HasValue, $"No level equilibrium at M={mach}.");
        PerformanceSolver.TrimEquilibrium trim = found!.Value;

        Assert.Equal(PerformanceSolver.TrimStatus.Trimmed, trim.Status);
        Assert.True(trim.IsTrimmed);
        Assert.Equal(1.0, trim.LoadFactor);
        Assert.Equal(AltitudeM, trim.AltitudeM);
        Assert.Equal(speed, trim.Point.SpeedMps, 12);
        Assert.Equal(trim.Point.SpeedMps, trim.SpeedMps);
        Assert.Equal(0.0, trim.Point.PathRad);
        Assert.Equal(0.0, trim.Point.BankRad);
        Assert.Equal(0.0, trim.Point.TurnRateRadps);
        Assert.Equal(0.0, trim.Point.RollLin);
        Assert.Equal(0.0, trim.Point.YawLin);
        Assert.True(double.IsFinite(trim.Point.AlphaRad) && double.IsFinite(trim.Point.PitchLin));
        Assert.True(solver.Flyable(trim.Point));
        Assert.Equal(AeroRanges.None, trim.OutOfRange);
        Assert.InRange(trim.Throttle, 0.0, 1.0);
        Assert.InRange(trim.RequiredThrustN, 1.0, 1_000_000.0);

        AssertSteadyLevelRows(aircraft, solver, trim);

        // Dry side below the detent, afterburner side above it. M = 0.99 is the last dry point and M = 1.0 the
        // first afterburner point, so the 0.99 -> 1.0 pair straddles u_mil and the M = 1.0 transonic knot.
        DualRegimePropulsion prop = aircraft.DualRegimePropulsion!;
        double exactMach = speed / sound;
        prop.Sample(AltitudeM, exactMach, out double idle, out double mil, out _, out double abMax, out _);
        double uMil = prop.MilThrottle;
        double tMinAb = mil + (prop.AbMinFraction * (abMax - mil));
        if (mach <= 0.99)
        {
            Assert.InRange(trim.RequiredThrustN, idle, mil);
            double expected = uMil * ((trim.RequiredThrustN - idle) / (mil - idle));
            Assert.Equal(expected, trim.Throttle, 10);
            Assert.True(trim.Throttle <= uMil);
            Assert.InRange(trim.DeliveredThrustN, idle, mil);
        }
        else
        {
            Assert.InRange(trim.RequiredThrustN, tMinAb, abMax);
            Assert.True(trim.RequiredThrustN > mil);
            double expected = uMil + ((1.0 - uMil) * ((trim.RequiredThrustN - tMinAb) / (abMax - tMinAb)));
            Assert.Equal(expected, trim.Throttle, 10);
            Assert.True(trim.Throttle > uMil && trim.Throttle <= 1.0);
            Assert.InRange(trim.DeliveredThrustN, mil, abMax);
        }

        // The delivered thrust at the reported command reproduces the requirement, and the full-power path uses
        // the same engine tables: full throttle is dry + full afterburner.
        Assert.InRange(Math.Abs(trim.DeliveredThrustN - trim.RequiredThrustN), 0.0, 1e-6);
        Assert.Equal(prop.ThrustN(AltitudeM, exactMach, 1.0, prop.HasAfterburnerTables ? 1.0 : 0.0), abMax, 6);
        Assert.InRange(trim.DeliveredThrustN, idle + 1e-6, abMax - 1e-6);
    }

    [Fact]
    public void LevelTrimProjectsThrottleAtBothSaturationEnds()
    {
        // M = 0.4 at full fuel needs less thrust than idle: saturated low, projected to u = 0.
        var solver = new PerformanceSolver(BaseAircraft, FuelKg);
        double sound = solver.SpeedOfSoundMps(AltitudeM);
        PerformanceSolver.TrimEquilibrium low = solver.TrimLevelEquilibrium(AltitudeM, 0.4 * sound)!.Value;
        Assert.Equal(PerformanceSolver.TrimStatus.ThrottleSaturatedLow, low.Status);
        Assert.False(low.IsTrimmed);
        Assert.Equal(0.0, low.Throttle);
        DualRegimePropulsion prop = BaseAircraft.DualRegimePropulsion!;
        prop.Sample(AltitudeM, (0.4 * sound) / sound, out double lowIdle, out double lowMil, out _, out _, out _);
        Assert.InRange(low.RequiredThrustN, 1.0, lowIdle - 1.0);
        Assert.InRange(low.DeliveredThrustN, lowIdle - 1e-6, lowIdle + 1e-6);
        double[] lowRows = ResidualRows(BaseAircraft, solver, AltitudeM, low.Throttle, low.Point);
        Assert.InRange(Norm3(lowRows, 1, 2, 4), 1e-8, 1.0);
        Assert.True(lowRows[1] > 0.0 && double.IsFinite(lowRows[1])); // idle thrust exceeds drag: the aircraft would accelerate
        AssertRowsMatchResult(low, lowRows);

        // A lighter gross mass at M = 0.2 needs even less thrust and is clearly below idle.
        var light = PerformanceSolver.ForGrossMass(BaseAircraft, 1050);
        double lightSound = light.SpeedOfSoundMps(AltitudeM);
        PerformanceSolver.TrimEquilibrium lightLow = light.TrimLevelEquilibrium(AltitudeM, 0.2 * lightSound)!.Value;
        Assert.Equal(PerformanceSolver.TrimStatus.ThrottleSaturatedLow, lightLow.Status);
        Assert.False(lightLow.IsTrimmed);
        Assert.Equal(0.0, lightLow.Throttle);
        prop.Sample(AltitudeM, (0.2 * lightSound) / lightSound, out double lightIdle, out _, out _, out _, out _);
        Assert.True(lightLow.RequiredThrustN < lightIdle - 100);
        Assert.InRange(lightLow.DeliveredThrustN, lightIdle - 1e-6, lightIdle + 1e-6);
        double[] lightRows = ResidualRows(BaseAircraft, light, AltitudeM, lightLow.Throttle, lightLow.Point);
        Assert.InRange(Norm3(lightRows, 1, 2, 4), 1e-3, 1.0);
        Assert.True(lightRows[1] > 0.0 && double.IsFinite(lightRows[1]));
        Assert.InRange(Norm3(lightRows, 0, 3, 5), 0.0, 1e-9);
        AssertRowsMatchResult(lightLow, lightRows);

        // M = 2.2 at 11 km at full fuel needs more than maximum afterburner thrust: saturated high at u = 1.
        PerformanceSolver.TrimEquilibrium high = solver.TrimLevelEquilibrium(AltitudeM, 2.2 * sound)!.Value;
        Assert.Equal(PerformanceSolver.TrimStatus.ThrottleSaturatedHigh, high.Status);
        Assert.False(high.IsTrimmed);
        Assert.Equal(1.0, high.Throttle);
        prop.Sample(AltitudeM, (2.2 * sound) / sound, out _, out _, out _, out double abMax, out _);
        Assert.True(high.RequiredThrustN > abMax + 100);
        Assert.InRange(high.DeliveredThrustN, abMax - 1e-6, abMax + 1e-6);
        double[] highRows = ResidualRows(BaseAircraft, solver, AltitudeM, high.Throttle, high.Point);
        Assert.InRange(Norm3(highRows, 1, 2, 4), 1e-3, 1.0);
        Assert.True(highRows[1] < 0.0 && double.IsFinite(highRows[1])); // full afterburner is short of drag: the aircraft would decelerate
        Assert.InRange(Norm3(highRows, 0, 3, 5), 0.0, 1e-9);
        AssertRowsMatchResult(high, highRows);
    }

    [Theory]
    [InlineData(2.05)]
    [InlineData(2.1)]
    [InlineData(2.2)]
    public void MachTwoPointTwoIsTrimmedWhereThrustCoversDrag(double mach)
    {
        // Thrust tables hold their 11 km row above 11 km. At 15 km the lower drag lets M = 2.05-2.2 trim on the
        // smooth afterburner branch, including the top of the requested Mach range.
        var solver = new PerformanceSolver(BaseAircraft, FuelKg);
        double speed = mach * solver.SpeedOfSoundMps(DashAltitudeM);
        PerformanceSolver.TrimEquilibrium trim = solver.TrimLevelEquilibrium(DashAltitudeM, speed)!.Value;
        Assert.Equal(PerformanceSolver.TrimStatus.Trimmed, trim.Status);
        Assert.Equal(DashAltitudeM, trim.AltitudeM);
        Assert.Equal(AeroRanges.None, trim.OutOfRange);
        Assert.True(trim.Throttle > BaseAircraft.DualRegimePropulsion!.MilThrottle && trim.Throttle < 1.0);
        Assert.InRange(trim.DeliveredThrustN, trim.RequiredThrustN - 1e-6, trim.RequiredThrustN + 1e-6);
        AssertSteadyLevelRows(BaseAircraft, solver, trim);
    }

    [Fact]
    public void DryAndAfterburnerBranchesStraddleTheDetentAtMachOne()
    {
        var solver = new PerformanceSolver(BaseAircraft, FuelKg);
        double sound = solver.SpeedOfSoundMps(AltitudeM);
        DualRegimePropulsion prop = BaseAircraft.DualRegimePropulsion!;
        PerformanceSolver.TrimEquilibrium dry = solver.TrimLevelEquilibrium(AltitudeM, 0.99 * sound)!.Value;
        PerformanceSolver.TrimEquilibrium ab = solver.TrimLevelEquilibrium(AltitudeM, 1.0 * sound)!.Value;
        Assert.Equal(PerformanceSolver.TrimStatus.Trimmed, dry.Status);
        Assert.Equal(PerformanceSolver.TrimStatus.Trimmed, ab.Status);
        prop.Sample(AltitudeM, (0.99 * sound) / sound, out double dryIdle, out double dryMil, out _, out double dryAbMax, out _);
        prop.Sample(AltitudeM, (1.0 * sound) / sound, out double abIdle, out double abMil, out _, out double abMax, out _);
        // M = 0.99 sits just below the detent on the dry branch.
        Assert.InRange(dry.Throttle, prop.MilThrottle - 0.1, prop.MilThrottle);
        Assert.True(dry.RequiredThrustN <= dryMil && dry.RequiredThrustN > dryIdle);
        // M = 1.0 sits just above the detent on the afterburner branch, with a tiny afterburner fraction.
        Assert.InRange(ab.Throttle, prop.MilThrottle, prop.MilThrottle + 0.02);
        Assert.True(ab.RequiredThrustN > abMil && ab.RequiredThrustN < abMax);
        // The detent itself: dry at exactly u_mil delivers military thrust.
        PerformanceSolver.TrimThrottle atDetent = solver.MapRequiredThrust(AltitudeM, 1.0 * sound, abMil);
        Assert.Equal(PerformanceSolver.TrimStatus.Trimmed, atDetent.Status);
        Assert.Equal(prop.MilThrottle, atDetent.Throttle);
        Assert.InRange(Math.Abs(atDetent.DeliveredThrustN - abMil), 0.0, 1e-6);
        // Ignition is single valued, so the AB branch approaches T_mil from above with no hysteresis.
        PerformanceSolver.TrimThrottle justAbove = solver.MapRequiredThrust(AltitudeM, 1.0 * sound, NextUp(abMil));
        Assert.Equal(PerformanceSolver.TrimStatus.Trimmed, justAbove.Status);
        Assert.True(justAbove.Throttle > prop.MilThrottle);
        Assert.InRange(justAbove.DeliveredThrustN, abMil, abMil + 1e-6);
        // Legacy arithmetic is untouched: the base fixture still computes its old full-power results.
        Assert.Equal(dryAbMax, abMax);
    }

    [Theory]
    [InlineData(0.6, 2.0, 11000.0)]
    [InlineData(0.8, 2.5, 11000.0)]
    [InlineData(0.8, 3.0, 11000.0)]
    [InlineData(1.0, 2.0, 11000.0)]
    [InlineData(1.4, 2.0, 11000.0)]
    [InlineData(1.7, 2.0, 11000.0)]
    [InlineData(1.7, 8.0, 11000.0)]
    [InlineData(2.0, 2.0, 11000.0)]
    [InlineData(2.2, 2.0, 15000.0)]
    public void TurnTrimSolvesAllSixCoupledEquations(double mach, double loadFactor, double altitudeM)
    {
        AirframeDefinition aircraft = BaseAircraft;
        var solver = new PerformanceSolver(aircraft, FuelKg);
        double sound = solver.SpeedOfSoundMps(altitudeM);
        double speed = mach * sound;
        PerformanceSolver.TrimEquilibrium? found = solver.TrimTurnEquilibrium(altitudeM, speed, loadFactor);
        Assert.True(found.HasValue, $"No turn equilibrium at M={mach}, n={loadFactor}, h={altitudeM}.");
        PerformanceSolver.TrimEquilibrium trim = found!.Value;

        Assert.Equal(PerformanceSolver.TrimStatus.Trimmed, trim.Status);
        Assert.True(trim.IsTrimmed);
        Assert.Equal(loadFactor, trim.LoadFactor);
        Assert.Equal(altitudeM, trim.AltitudeM);
        Assert.Equal(speed, trim.Point.SpeedMps, 12);
        Assert.Equal(0.0, trim.Point.PathRad);
        Assert.Equal(Math.Acos(1.0 / loadFactor), trim.Point.BankRad, 12);
        Assert.True(trim.Point.TurnRateRadps > 0);
        Assert.True(solver.Flyable(trim.Point));
        Assert.Equal(AeroRanges.None, trim.OutOfRange);
        Assert.InRange(trim.Throttle, 0.0, 1.0);
        Assert.True(trim.Throttle > 0.0);
        Assert.InRange(Math.Abs(trim.DeliveredThrustN - trim.RequiredThrustN), 0.0, 1e-6);

        AssertSteadyTurnRows(aircraft, solver, trim);

        // Solved banked-turn rates are close to the coordinated seed g*tan(bank)/V and well inside the limits.
        double coordinated = GravityMps2 * Math.Tan(trim.Point.BankRad) / speed;
        Assert.InRange(trim.Point.TurnRateRadps, 0.9 * coordinated, 1.1 * coordinated);
        Assert.InRange(Math.Abs(trim.Point.AlphaRad), 0.0, aircraft.MaximumAlphaRad);
        Assert.InRange(Math.Abs(trim.Point.PitchLin), 0.0, 1.0);
        Assert.InRange(Math.Abs(trim.Point.RollLin), 0.0, 1.0);
        Assert.InRange(Math.Abs(trim.Point.YawLin), 0.0, 1.0);
    }

    [Fact]
    public void TurnTrimAtLoadFactorOneMatchesLevelTrim()
    {
        var solver = new PerformanceSolver(BaseAircraft, FuelKg);
        double speed = 1.7 * solver.SpeedOfSoundMps(AltitudeM);
        PerformanceSolver.TrimEquilibrium level = solver.TrimLevelEquilibrium(AltitudeM, speed)!.Value;
        PerformanceSolver.TrimEquilibrium turn = solver.TrimTurnEquilibrium(AltitudeM, speed, 1.0)!.Value;
        Assert.Equal(PerformanceSolver.TrimStatus.Trimmed, level.Status);
        Assert.Equal(PerformanceSolver.TrimStatus.Trimmed, turn.Status);
        Assert.Equal(0.0, turn.Point.BankRad);
        Assert.Equal(0.0, turn.Point.TurnRateRadps, 9);
        Assert.Equal(0.0, turn.Point.RollLin, 9);
        Assert.Equal(0.0, turn.Point.YawLin, 9);
        Assert.InRange(Math.Abs(turn.Point.AlphaRad - level.Point.AlphaRad), 0.0, 1e-8);
        Assert.InRange(Math.Abs(turn.Point.PitchLin - level.Point.PitchLin), 0.0, 1e-8);
        Assert.InRange(Math.Abs(turn.RequiredThrustN - level.RequiredThrustN), 0.0, 1e-6);
        Assert.InRange(Math.Abs(turn.Throttle - level.Throttle), 0.0, 1e-9);
        Assert.InRange(Math.Abs(turn.DeliveredThrustN - level.DeliveredThrustN), 0.0, 1e-6);
        Assert.Equal(level.Status, turn.Status);
        AssertSteadyTurnRows(BaseAircraft, solver, turn);
    }

    // ------------------------------------------------------------------------------------------------------------
    // Throttle map: exact boundary and one-sided classifications.
    // ------------------------------------------------------------------------------------------------------------

    [Theory]
    [InlineData(0.0)]
    [InlineData(0.5)]
    [InlineData(1.0)]
    public void MapAtIdleMilitaryAndMaximumAfterburnerEndpoints(double abMin)
    {
        AirframeDefinition aircraft = abMin switch
        {
            0.0 => BaseAircraft,
            0.5 => GapAircraft,
            _ => BinaryAircraft,
        };
        EngineScenario s = Scenario(aircraft, 1.0);
        // Idle: T == T_idle is Trimmed at u = 0; anything below is saturated low projected to u = 0.
        AssertMap(s, s.Idle, PerformanceSolver.TrimStatus.Trimmed, 0.0, s.Idle);
        AssertMap(s, NextDown(s.Idle), PerformanceSolver.TrimStatus.ThrottleSaturatedLow, 0.0, s.Idle);
        AssertMap(s, s.Idle - 100, PerformanceSolver.TrimStatus.ThrottleSaturatedLow, 0.0, s.Idle);
        AssertMap(s, -500, PerformanceSolver.TrimStatus.ThrottleSaturatedLow, 0.0, s.Idle);
        // Just above idle is the dry branch, with u > 0.
        double aboveIdle = NextUp(s.Idle);
        double expectedAboveIdle = s.UMil * ((aboveIdle - s.Idle) / (s.Mil - s.Idle));
        Assert.True(expectedAboveIdle > 0);
        AssertMap(s, aboveIdle, PerformanceSolver.TrimStatus.Trimmed, expectedAboveIdle, aboveIdle);
        // Military: T == T_mil is Trimmed at u = u_mil exactly; one ulp below is still dry and below u_mil.
        AssertMap(s, s.Mil, PerformanceSolver.TrimStatus.Trimmed, s.UMil, s.Mil);
        double belowMil = NextDown(s.Mil);
        double expectedBelowMil = s.UMil * ((belowMil - s.Idle) / (s.Mil - s.Idle));
        AssertMap(s, belowMil, PerformanceSolver.TrimStatus.Trimmed, expectedBelowMil, belowMil);
        // Maximum afterburner: T == T_ab_max pins u = 1.0; anything above is saturated high projected to u = 1.
        AssertMap(s, s.AbMax, PerformanceSolver.TrimStatus.Trimmed, 1.0, s.AbMax);
        AssertMap(s, NextUp(s.AbMax), PerformanceSolver.TrimStatus.ThrottleSaturatedHigh, 1.0, s.AbMax);
        AssertMap(s, s.AbMax + 100, PerformanceSolver.TrimStatus.ThrottleSaturatedHigh, 1.0, s.AbMax);
        AssertMap(s, s.AbMax * 3, PerformanceSolver.TrimStatus.ThrottleSaturatedHigh, 1.0, s.AbMax);
    }

    [Fact]
    public void MapAtDetentAndGapEdgesForIntermediateAbMin()
    {
        EngineScenario s = Scenario(GapAircraft, 1.0);
        Assert.Equal(0.5, s.AbMin);
        Assert.Equal(0.8, s.UMil);
        double tMinAb = s.TMinAb; // T_mil + ab_min * (T_ab_max - T_mil)
        Assert.Equal(s.Mil + (0.5 * (s.AbMax - s.Mil)), tMinAb);

        // At the detent: dry at u_mil, no gap on the dry side.
        AssertMap(s, s.Mil, PerformanceSolver.TrimStatus.Trimmed, s.UMil, s.Mil);
        // One ulp and a small step above T_mil fall in the gap: projected to u_mil, delivering T_mil.
        AssertMap(s, NextUp(s.Mil), PerformanceSolver.TrimStatus.AfterburnerLightOffGap, s.UMil, s.Mil);
        AssertMap(s, s.Mil + 1e-3, PerformanceSolver.TrimStatus.AfterburnerLightOffGap, s.UMil, s.Mil);
        // Exact T_req == T_min_ab is the gap, not an afterburner trim.
        AssertMap(s, tMinAb, PerformanceSolver.TrimStatus.AfterburnerLightOffGap, s.UMil, s.Mil);
        AssertMap(s, NextDown(tMinAb), PerformanceSolver.TrimStatus.AfterburnerLightOffGap, s.UMil, s.Mil);
        AssertMap(s, 0.5 * (s.Mil + tMinAb), PerformanceSolver.TrimStatus.AfterburnerLightOffGap, s.UMil, s.Mil);

        // One ulp above T_min_ab is the smooth afterburner branch and a real trim; the command stays strictly
        // above u_mil and above the light-off minimum.
        double aboveGap = NextUp(tMinAb);
        PerformanceSolver.TrimThrottle oneUlp = AssertMap(s, aboveGap, PerformanceSolver.TrimStatus.Trimmed, NextUp(s.UMil), aboveGap);
        Assert.True(oneUlp.Throttle > s.UMil);
        double smallStep = tMinAb + 1e-3;
        double expectedSmall = s.UMil + ((1.0 - s.UMil) * ((smallStep - tMinAb) / (s.AbMax - tMinAb)));
        PerformanceSolver.TrimThrottle stepped = AssertMap(s, smallStep, PerformanceSolver.TrimStatus.Trimmed, expectedSmall, smallStep);
        Assert.True(stepped.Throttle > s.UMil && stepped.Throttle < s.UMil + 1e-3);

        // Up to (but not including at the top endpoint) T_ab_max the smooth branch keeps trimming.
        double belowMax = NextDown(s.AbMax);
        double expectedBelowMax = s.UMil + ((1.0 - s.UMil) * ((belowMax - tMinAb) / (s.AbMax - tMinAb)));
        PerformanceSolver.TrimThrottle top = AssertMap(s, belowMax, PerformanceSolver.TrimStatus.Trimmed, expectedBelowMax, belowMax);
        Assert.True(top.Throttle <= 1.0);
        double midpoint = 0.5 * (tMinAb + s.AbMax);
        double expectedMid = s.UMil + ((1.0 - s.UMil) * ((midpoint - tMinAb) / (s.AbMax - tMinAb)));
        AssertMap(s, midpoint, PerformanceSolver.TrimStatus.Trimmed, expectedMid, midpoint);
        // T_ab_max pins u = 1.0; only above it is saturation high.
        AssertMap(s, s.AbMax, PerformanceSolver.TrimStatus.Trimmed, 1.0, s.AbMax);
        AssertMap(s, NextUp(s.AbMax), PerformanceSolver.TrimStatus.ThrottleSaturatedHigh, 1.0, s.AbMax);
        AssertMap(s, s.AbMax + 100, PerformanceSolver.TrimStatus.ThrottleSaturatedHigh, 1.0, s.AbMax);
        // Nothing in (T_mil, T_min_ab] is reported as Trimmed.
        Assert.NotEqual(PerformanceSolver.TrimStatus.Trimmed, Map(s, s.Mil + 1e-9).Status);
        Assert.NotEqual(PerformanceSolver.TrimStatus.Trimmed, Map(s, tMinAb - 1e-9).Status);
        Assert.NotEqual(PerformanceSolver.TrimStatus.Trimmed, Map(s, tMinAb).Status);
    }

    [Fact]
    public void BinaryAfterburnerPinsExactMaximumThrustWithoutAPlateauNewtonStep()
    {
        EngineScenario s = Scenario(BinaryAircraft, 1.0);
        Assert.Equal(1.0, s.AbMin);
        Assert.True(s.HasAfterburner);
        Assert.Equal(s.AbMax, s.TMinAb);

        // Dry side: T_mil is still dry at u_mil.
        AssertMap(s, s.Mil, PerformanceSolver.TrimStatus.Trimmed, s.UMil, s.Mil);
        AssertMap(s, NextDown(s.Mil), PerformanceSolver.TrimStatus.Trimmed,
            s.UMil * ((NextDown(s.Mil) - s.Idle) / (s.Mil - s.Idle)), NextDown(s.Mil));
        // Every real requirement above T_mil and below T_ab_max is in the open-right gap: projected to u_mil.
        AssertMap(s, NextUp(s.Mil), PerformanceSolver.TrimStatus.AfterburnerLightOffGap, s.UMil, s.Mil);
        AssertMap(s, s.Mil + 1e-3, PerformanceSolver.TrimStatus.AfterburnerLightOffGap, s.UMil, s.Mil);
        AssertMap(s, s.Mil + 1.0, PerformanceSolver.TrimStatus.AfterburnerLightOffGap, s.UMil, s.Mil);
        AssertMap(s, 0.5 * (s.Mil + s.AbMax), PerformanceSolver.TrimStatus.AfterburnerLightOffGap, s.UMil, s.Mil);
        AssertMap(s, s.AbMax - 1e-3, PerformanceSolver.TrimStatus.AfterburnerLightOffGap, s.UMil, s.Mil);
        AssertMap(s, NextDown(s.AbMax), PerformanceSolver.TrimStatus.AfterburnerLightOffGap, s.UMil, s.Mil);
        // The gap is open on the right: exactly T_ab_max is the only afterburner trim, pinned at u = 1.0.
        PerformanceSolver.TrimThrottle pinned = AssertMap(s, s.AbMax, PerformanceSolver.TrimStatus.Trimmed, 1.0, s.AbMax);
        Assert.Equal(1.0, pinned.Throttle);
        Assert.True(pinned.Throttle > s.UMil);
        // Above T_ab_max: saturated high at u = 1, still delivering T_ab_max.
        AssertMap(s, NextUp(s.AbMax), PerformanceSolver.TrimStatus.ThrottleSaturatedHigh, 1.0, s.AbMax);
        AssertMap(s, s.AbMax + 1e-3, PerformanceSolver.TrimStatus.ThrottleSaturatedHigh, 1.0, s.AbMax);
        // The whole open interval is a gap: no tested requirement in it is Trimmed.
        Assert.NotEqual(PerformanceSolver.TrimStatus.Trimmed, Map(s, NextUp(s.Mil)).Status);
        Assert.NotEqual(PerformanceSolver.TrimStatus.Trimmed, Map(s, 30_000.0).Status);
        Assert.NotEqual(PerformanceSolver.TrimStatus.Trimmed, Map(s, NextDown(s.AbMax)).Status);
    }

    [Fact]
    public void ContinuousBranchesMeetAtMilitaryThrustWhenAbMinIsZero()
    {
        EngineScenario s = Scenario(BaseAircraft, 1.0);
        Assert.Equal(0.0, s.AbMin);
        Assert.Equal(s.Mil, s.TMinAb);
        AssertMap(s, s.Mil, PerformanceSolver.TrimStatus.Trimmed, s.UMil, s.Mil);
        // T_mil itself is dry at u_mil; one ulp either side is on the respective branch and Trimmed.
        AssertMap(s, NextDown(s.Mil), PerformanceSolver.TrimStatus.Trimmed,
            s.UMil * ((NextDown(s.Mil) - s.Idle) / (s.Mil - s.Idle)), NextDown(s.Mil));
        double above = NextUp(s.Mil);
        PerformanceSolver.TrimThrottle plus = AssertMap(s, above, PerformanceSolver.TrimStatus.Trimmed, NextUp(s.UMil), above);
        Assert.True(plus.Throttle > s.UMil);
        Assert.True(plus.DeliveredThrustN >= s.Mil);
        // A small step above T_mil maps to a command just above u_mil on the afterburner slope.
        double steppedRequired = s.Mil + 1e-3;
        double expectedStepped = s.UMil + ((1.0 - s.UMil) * ((steppedRequired - s.Mil) / (s.AbMax - s.Mil)));
        PerformanceSolver.TrimThrottle stepped = AssertMap(s, steppedRequired, PerformanceSolver.TrimStatus.Trimmed, expectedStepped, steppedRequired);
        Assert.True(stepped.Throttle > s.UMil && stepped.Throttle < s.UMil + 1e-4);
        // The midpoint between military and maximum afterburner is a real trim on the smooth AB branch.
        double midpoint = 0.5 * (s.Mil + s.AbMax);
        double expectedMid = s.UMil + ((1.0 - s.UMil) * ((midpoint - s.Mil) / (s.AbMax - s.Mil)));
        PerformanceSolver.TrimThrottle mid = AssertMap(s, midpoint, PerformanceSolver.TrimStatus.Trimmed, expectedMid, midpoint);
        Assert.True(mid.Throttle > s.UMil && mid.Throttle < 1.0);
        // No requirement in the whole range leaves a gap.
        foreach (double required in new[] { s.Mil + 1.0, s.Mil + 100.0, 30_000.0, s.AbMax - 1.0 })
        {
            Assert.Equal(PerformanceSolver.TrimStatus.Trimmed, Map(s, required).Status);
        }
    }

    [Fact]
    public void DryOnlyConfigurationHasNoAfterburnerOrGapAndSaturatesAboveMilitary()
    {
        EngineScenario s = Scenario(DryOnlyAircraft, 1.0);
        Assert.False(s.HasAfterburner);
        Assert.Equal(1.0, s.UMil);
        Assert.Equal(s.Mil, s.AbMax);
        AssertMap(s, s.Idle, PerformanceSolver.TrimStatus.Trimmed, 0.0, s.Idle);
        AssertMap(s, NextUp(s.Idle), PerformanceSolver.TrimStatus.Trimmed,
            (NextUp(s.Idle) - s.Idle) / (s.Mil - s.Idle), NextUp(s.Idle));
        AssertMap(s, s.Mil, PerformanceSolver.TrimStatus.Trimmed, 1.0, s.Mil);
        AssertMap(s, NextDown(s.Mil), PerformanceSolver.TrimStatus.Trimmed,
            (NextDown(s.Mil) - s.Idle) / (s.Mil - s.Idle), NextDown(s.Mil));
        AssertMap(s, NextUp(s.Mil), PerformanceSolver.TrimStatus.ThrottleSaturatedHigh, 1.0, s.Mil);
        AssertMap(s, s.Mil + 1.0, PerformanceSolver.TrimStatus.ThrottleSaturatedHigh, 1.0, s.Mil);
        foreach (double required in new[] { s.Idle + 1.0, 0.5 * (s.Idle + s.Mil), s.Mil - 1.0 })
        {
            PerformanceSolver.TrimThrottle map = Map(s, required);
            Assert.Equal(PerformanceSolver.TrimStatus.Trimmed, map.Status);
            Assert.InRange(Math.Abs(map.DeliveredThrustN - required), 0.0, 1e-6);
        }
    }

    [Theory]
    [InlineData(0.0, 18812.5, 178500.0)]
    [InlineData(0.5, 18812.5, 89250.0)]
    [InlineData(1.0, 18812.5, 0.0)]
    public void OneSidedDeliveredThrustSlopesAtZeroDetentAndFullThrottle(double abMin, double expectedDry, double expectedAb)
    {
        AirframeDefinition aircraft = abMin switch
        {
            0.0 => BaseAircraft,
            0.5 => GapAircraft,
            _ => BinaryAircraft,
        };
        EngineScenario s = Scenario(aircraft, 1.0);
        Assert.Equal(expectedDry, s.DrySlope, 9);
        Assert.Equal(expectedAb, s.AbSlope, 9);
        const double h = 1e-5;

        // One-sided finite differences of the delivered thrust at 0+ and u_mil- give the dry slope. Throttle is
        // never differentiated across the jump; the AB side is measured from inside its own branch.
        double dryFromRight = (Delivered(s, h) - Delivered(s, 0)) / h;
        double dryFromLeft = (Delivered(s, s.UMil) - Delivered(s, s.UMil - h)) / h;
        AssertRelative(dryFromRight, expectedDry, 1e-5);
        AssertRelative(dryFromLeft, expectedDry, 1e-5);

        // u_mil+ : for ab_min < 1 the AB branch starts with the finite one-sided slope; for ab_min == 1 the whole
        // interval above u_mil is the flat plateau (zero slope) that starts with a jump to T_ab_max.
        double abFromRight = (Delivered(s, s.UMil + (2 * h)) - Delivered(s, s.UMil + h)) / h;
        AssertRelative(abFromRight, expectedAb, 0.0, expectedAb == 0.0 ? 1e-6 : 1e-5);
        if (abMin == 1.0)
        {
            Assert.Equal(s.AbMax, Delivered(s, s.UMil + h), 6);
            Assert.Equal(s.AbMax, Delivered(s, s.UMil + (2 * h)), 6);
        }

        // One-sided slope from the left at full throttle, and the AB branch is flat from u_mil+ to 1-.
        double atOneFromLeft = (Delivered(s, 1.0) - Delivered(s, 1.0 - h)) / h;
        AssertRelative(atOneFromLeft, expectedAb, 0.0, expectedAb == 0.0 ? 1e-6 : 1e-5);

        // The jump at u_mil+ itself is the light-off step: for ab_min > 0 the delivered thrust jumps from T_mil to
        // at least T_min_ab; for ab_min == 0 it is continuous (only the dry slope times h).
        double jump = Delivered(s, s.UMil + h) - Delivered(s, s.UMil);
        double expectedJump = (s.TMinAb - s.Mil) + (expectedAb * h);
        Assert.InRange(jump, expectedJump - 1e-3, expectedJump + 1e-3);
    }

    private static void AssertRelative(double actual, double expected, double relative, double absolute = 1e-9)
    {
        double tolerance = Math.Max(absolute, relative * Math.Abs(expected));
        Assert.InRange(actual, expected - tolerance, expected + tolerance);
    }

    [Theory]
    [InlineData(0.0)]
    [InlineData(0.5)]
    [InlineData(1.0)]
    public void OneSidedThrottleLimitsAtDetentAreClassifiedWithoutFalseTrims(double abMin)
    {
        AirframeDefinition aircraft = abMin switch
        {
            0.0 => BaseAircraft,
            0.5 => GapAircraft,
            _ => BinaryAircraft,
        };
        EngineScenario s = Scenario(aircraft, 1.0);
        const double h = 1e-5;
        double thrustBelow = Delivered(s, s.UMil - h);
        double thrustAt = Delivered(s, s.UMil);
        double thrustAbove = Delivered(s, s.UMil + h);
        Assert.InRange(Math.Abs(thrustAt - s.Mil), 0.0, 1e-6);
        Assert.True(thrustBelow < s.Mil);

        // u_mil- : a genuine dry trim below the detent.
        PerformanceSolver.TrimThrottle left = Map(s, thrustBelow);
        Assert.Equal(PerformanceSolver.TrimStatus.Trimmed, left.Status);
        Assert.True(left.Throttle < s.UMil);
        Assert.InRange(Math.Abs(left.DeliveredThrustN - thrustBelow), 0.0, 1e-6);
        // At u_mil exactly: a genuine dry trim pinned at the detent.
        PerformanceSolver.TrimThrottle at = Map(s, thrustAt);
        Assert.Equal(PerformanceSolver.TrimStatus.Trimmed, at.Status);
        Assert.Equal(s.UMil, at.Throttle);
        Assert.InRange(Math.Abs(at.DeliveredThrustN - s.Mil), 0.0, 1e-6);

        if (abMin == 0.0)
        {
            // Continuous branches: u_mil+ is a genuine afterburner trim just above the detent.
            Assert.True(thrustAbove > s.Mil);
            PerformanceSolver.TrimThrottle right = Map(s, thrustAbove);
            Assert.Equal(PerformanceSolver.TrimStatus.Trimmed, right.Status);
            Assert.True(right.Throttle > s.UMil && right.Throttle < s.UMil + 1e-3);
            Assert.InRange(Math.Abs(right.DeliveredThrustN - thrustAbove), 0.0, 1e-6);
            Assert.Equal(PerformanceSolver.TrimStatus.Trimmed, Map(s, s.Mil).Status);
            // No gap endpoints exist with ab_min == 0; the branches meet at T_mil.
            Assert.Equal(s.UMil, Map(s, s.Mil).Throttle);
        }
        else if (abMin < 1.0)
        {
            // u_mil+ : the first attainable afterburner thrust is just above T_min_ab and trims.
            Assert.True(thrustAbove > s.TMinAb);
            Assert.InRange(thrustAbove - s.TMinAb, s.AbSlope * h * 0.99, s.AbSlope * h * 1.01);
            PerformanceSolver.TrimThrottle right = Map(s, thrustAbove);
            Assert.Equal(PerformanceSolver.TrimStatus.Trimmed, right.Status);
            Assert.True(right.Throttle > s.UMil && right.Throttle < s.UMil + 1e-3);
            Assert.InRange(Math.Abs(right.DeliveredThrustN - thrustAbove), 0.0, 1e-6);
            // The one-sided limit T -> T_min_ab from above is the gap endpoint, never a returned trim.
            PerformanceSolver.TrimThrottle limit = Map(s, s.TMinAb);
            Assert.Equal(PerformanceSolver.TrimStatus.AfterburnerLightOffGap, limit.Status);
            Assert.Equal(s.UMil, limit.Throttle);
            Assert.InRange(Math.Abs(limit.DeliveredThrustN - s.Mil), 0.0, 1e-6);
            Assert.NotEqual(PerformanceSolver.TrimStatus.Trimmed, limit.Status);
            Assert.Equal(PerformanceSolver.TrimStatus.AfterburnerLightOffGap, Map(s, NextDown(s.TMinAb)).Status);
            Assert.Equal(PerformanceSolver.TrimStatus.AfterburnerLightOffGap, Map(s, s.Mil + 1e-3).Status);
            Assert.Equal(PerformanceSolver.TrimStatus.Trimmed, Map(s, s.Mil).Status);
        }
        else
        {
            // Binary afterburner: u_mil+ already delivers T_ab_max, which pins u = 1.0 analytically. The one-sided
            // limit from below T_ab_max and every interior point of the plateau's gap stay gaps.
            Assert.Equal(s.AbMax, thrustAbove, 6);
            PerformanceSolver.TrimThrottle right = Map(s, thrustAbove);
            Assert.Equal(PerformanceSolver.TrimStatus.Trimmed, right.Status);
            Assert.Equal(1.0, right.Throttle);
            Assert.True(right.Throttle > s.UMil + 1e-9);
            Assert.InRange(Math.Abs(right.DeliveredThrustN - s.AbMax), 0.0, 1e-6);
            Assert.Equal(PerformanceSolver.TrimStatus.AfterburnerLightOffGap, Map(s, NextDown(s.AbMax)).Status);
            Assert.Equal(PerformanceSolver.TrimStatus.AfterburnerLightOffGap, Map(s, s.AbMax - 1e-3).Status);
            Assert.Equal(PerformanceSolver.TrimStatus.AfterburnerLightOffGap, Map(s, NextUp(s.Mil)).Status);
            // For ab_min == 1 the light-off minimum is T_ab_max itself, and the gap is open on the right, so the
            // only afterburner-side requirement outside the gap is T_min_ab == T_ab_max, pinned at u = 1.
            Assert.Equal(s.AbMax, s.TMinAb);
            PerformanceSolver.TrimThrottle atLightOffMinimum = Map(s, s.TMinAb);
            Assert.Equal(PerformanceSolver.TrimStatus.Trimmed, atLightOffMinimum.Status);
            Assert.Equal(1.0, atLightOffMinimum.Throttle);
            Assert.InRange(Math.Abs(atLightOffMinimum.DeliveredThrustN - s.AbMax), 0.0, 1e-6);
            Assert.Equal(PerformanceSolver.TrimStatus.Trimmed, Map(s, s.Mil).Status);
        }

        // Near full throttle: from the left every configuration trims; only above T_ab_max saturates high.
        double nearOne = Delivered(s, 1.0 - h);
        PerformanceSolver.TrimThrottle atTop = Map(s, nearOne);
        Assert.Equal(PerformanceSolver.TrimStatus.Trimmed, atTop.Status);
        Assert.InRange(atTop.Throttle, 1.0 - (2 * h), 1.0);
        Assert.InRange(Math.Abs(atTop.DeliveredThrustN - nearOne), 0.0, 1e-6);
        if (abMin < 1.0)
        {
            Assert.True(nearOne < s.AbMax);
            PerformanceSolver.TrimThrottle exactTop = Map(s, s.AbMax);
            Assert.Equal(PerformanceSolver.TrimStatus.Trimmed, exactTop.Status);
            Assert.Equal(1.0, exactTop.Throttle);
        }

        PerformanceSolver.TrimThrottle above = Map(s, NextUp(s.AbMax));
        Assert.Equal(PerformanceSolver.TrimStatus.ThrottleSaturatedHigh, above.Status);
        Assert.Equal(1.0, above.Throttle);
        Assert.InRange(Math.Abs(above.DeliveredThrustN - s.AbMax), 0.0, 1e-6);

        // Near zero: from u = 0+ the dry branch is a genuine trim; below idle saturates low at u = 0.
        double nearZero = Delivered(s, h);
        Assert.True(nearZero > s.Idle);
        PerformanceSolver.TrimThrottle atZero = Map(s, nearZero);
        Assert.Equal(PerformanceSolver.TrimStatus.Trimmed, atZero.Status);
        Assert.True(atZero.Throttle > 0 && atZero.Throttle < 1e-3);
        Assert.InRange(Math.Abs(atZero.DeliveredThrustN - nearZero), 0.0, 1e-6);
        PerformanceSolver.TrimThrottle belowIdle = Map(s, NextDown(s.Idle));
        Assert.Equal(PerformanceSolver.TrimStatus.ThrottleSaturatedLow, belowIdle.Status);
        Assert.Equal(0.0, belowIdle.Throttle);
        Assert.InRange(Math.Abs(belowIdle.DeliveredThrustN - s.Idle), 0.0, 1e-6);
    }

    [Fact]
    public void DryOnlyOneSidedSlopesEndAtMilitaryThrust()
    {
        EngineScenario s = Scenario(DryOnlyAircraft, 1.0);
        Assert.Equal(1.0, s.UMil);
        Assert.Equal(s.DrySlope, (s.Mil - s.Idle) / 1.0, 9);
        const double h = 1e-5;
        AssertRelative((Delivered(s, h) - Delivered(s, 0)) / h, s.DrySlope, 1e-5);
        AssertRelative((Delivered(s, 1.0) - Delivered(s, 1.0 - h)) / h, s.DrySlope, 1e-5);
        // u_mil = 1 is also full throttle: above it there is only saturation high, never an afterburner branch.
        Assert.Equal(PerformanceSolver.TrimStatus.Trimmed, Map(s, s.Mil).Status);
        Assert.Equal(1.0, Map(s, s.Mil).Throttle);
        Assert.Equal(PerformanceSolver.TrimStatus.ThrottleSaturatedHigh, Map(s, NextUp(s.Mil)).Status);
        Assert.Equal(1.0, Map(s, NextUp(s.Mil)).Throttle);
    }

    [Fact]
    public void LegacyEngineMapIsLinearWithoutIdleFloorOrGap()
    {
        var solver = new PerformanceSolver(LegacyAircraft, 0);
        double sound = solver.SpeedOfSoundMps(1000);
        Assert.True(sound > 0 && double.IsFinite(sound));
        double available = solver.ThrustAtThrottle(1000, 60, 1.0);
        Assert.Equal(1800.0, available, 9);
        double expected = available * ((1400.0 - 0.0) / available);
        PerformanceSolver.TrimThrottle map = solver.MapRequiredThrust(1000, 60, 1400.0);
        Assert.Equal(PerformanceSolver.TrimStatus.Trimmed, map.Status);
        Assert.Equal(1400.0 / available, map.Throttle, 12);
        Assert.Equal(expected, map.DeliveredThrustN, 9);
        PerformanceSolver.TrimThrottle zero = solver.MapRequiredThrust(1000, 60, 0.0);
        Assert.Equal(PerformanceSolver.TrimStatus.Trimmed, zero.Status);
        Assert.Equal(0.0, zero.Throttle);
        Assert.Equal(0.0, zero.DeliveredThrustN, 9);
        PerformanceSolver.TrimThrottle negative = solver.MapRequiredThrust(1000, 60, -10.0);
        Assert.Equal(PerformanceSolver.TrimStatus.ThrottleSaturatedLow, negative.Status);
        Assert.Equal(0.0, negative.Throttle);
        Assert.Equal(0.0, negative.DeliveredThrustN, 9);
        PerformanceSolver.TrimThrottle full = solver.MapRequiredThrust(1000, 60, available);
        Assert.Equal(PerformanceSolver.TrimStatus.Trimmed, full.Status);
        Assert.Equal(1.0, full.Throttle);
        PerformanceSolver.TrimThrottle over = solver.MapRequiredThrust(1000, 60, available + 10.0);
        Assert.Equal(PerformanceSolver.TrimStatus.ThrottleSaturatedHigh, over.Status);
        Assert.Equal(1.0, over.Throttle);
        Assert.Equal(available, over.DeliveredThrustN, 9);
    }

    // ------------------------------------------------------------------------------------------------------------
    // Statuses through the full trim APIs with each engine variant.
    // ------------------------------------------------------------------------------------------------------------

    [Theory]
    [InlineData(0.99, "Trimmed")]
    [InlineData(1.0, "AfterburnerLightOffGap")]
    [InlineData(1.01, "AfterburnerLightOffGap")]
    [InlineData(1.05, "AfterburnerLightOffGap")]
    [InlineData(1.2, "AfterburnerLightOffGap")]
    [InlineData(1.4, "AfterburnerLightOffGap")]
    [InlineData(1.7, "AfterburnerLightOffGap")]
    [InlineData(2.0, "Trimmed")]
    [InlineData(2.2, "ThrottleSaturatedHigh")]
    public void IntermediateAbMinReportsDryTrimGapAfterburnerTrimAndHighSaturation(
        double mach, string expectedName)
    {
        PerformanceSolver.TrimStatus expected = Enum.Parse<PerformanceSolver.TrimStatus>(expectedName);
        AirframeDefinition aircraft = GapAircraft;
        var solver = new PerformanceSolver(aircraft, FuelKg);
        double sound = solver.SpeedOfSoundMps(AltitudeM);
        double speed = mach * sound;
        PerformanceSolver.TrimEquilibrium? found = solver.TrimLevelEquilibrium(AltitudeM, speed);
        Assert.True(found.HasValue, $"No equilibrium at M={mach}.");
        PerformanceSolver.TrimEquilibrium trim = found!.Value;
        Assert.Equal(expected, trim.Status);
        Assert.Equal(expected == PerformanceSolver.TrimStatus.Trimmed, trim.IsTrimmed);
        Assert.Equal(1.0, trim.LoadFactor);

        DualRegimePropulsion prop = aircraft.DualRegimePropulsion!;
        prop.Sample(AltitudeM, speed / sound, out double idle, out double mil, out _, out double abMax, out _);
        double tMinAb = mil + (0.5 * (abMax - mil));
        double[] rows = ResidualRows(aircraft, solver, AltitudeM, trim.Throttle, trim.Point);
        Assert.InRange(Norm3(rows, 0, 3, 5), 0.0, 1e-8);
        AssertRowsMatchResult(trim, rows);

        if (expected == PerformanceSolver.TrimStatus.Trimmed)
        {
            Assert.InRange(Norm3(rows, 1, 2, 4), 0.0, 1e-8);
            Assert.InRange(trim.RequiredThrustN, idle, abMax);
            Assert.InRange(Math.Abs(trim.DeliveredThrustN - trim.RequiredThrustN), 0.0, 1e-6);
            if (trim.RequiredThrustN <= mil)
            {
                Assert.True(trim.Throttle <= prop.MilThrottle);
            }
            else
            {
                Assert.True(trim.RequiredThrustN > tMinAb && trim.Throttle > prop.MilThrottle);
            }

            return;
        }

        Assert.InRange(Norm3(rows, 1, 2, 4), 1e-8, 2.0);
        Assert.InRange(Math.Abs(trim.DeliveredThrustN - trim.RequiredThrustN), 1e-3, 1e6);
        if (expected == PerformanceSolver.TrimStatus.AfterburnerLightOffGap)
        {
            Assert.InRange(trim.RequiredThrustN, mil, tMinAb);
            Assert.True(trim.RequiredThrustN > mil && trim.RequiredThrustN <= tMinAb);
            Assert.Equal(prop.MilThrottle, trim.Throttle);
            Assert.InRange(Math.Abs(trim.DeliveredThrustN - mil), 0.0, 1e-6);
            // Projected to the dry side, so the shortfall leaves a decelerating along-track residual.
            Assert.True(rows[1] < 0.0 && double.IsFinite(rows[1]));
            Assert.NotEqual(PerformanceSolver.TrimStatus.Trimmed, trim.Status);
        }
        else
        {
            Assert.True(trim.RequiredThrustN > abMax);
            Assert.Equal(1.0, trim.Throttle);
            Assert.InRange(Math.Abs(trim.DeliveredThrustN - abMax), 0.0, 1e-6);
            Assert.True(rows[1] < 0.0 && double.IsFinite(rows[1]));
        }
    }

    [Theory]
    [InlineData(0.95, "Trimmed")]
    [InlineData(0.99, "Trimmed")]
    [InlineData(1.0, "AfterburnerLightOffGap")]
    [InlineData(1.05, "AfterburnerLightOffGap")]
    [InlineData(1.4, "AfterburnerLightOffGap")]
    [InlineData(2.0, "AfterburnerLightOffGap")]
    [InlineData(2.1, "AfterburnerLightOffGap")]
    [InlineData(2.2, "ThrottleSaturatedHigh")]
    public void BinaryAfterburnerTrimsOnlyAtTheExactMaximumOrOnTheDryBranch(
        double mach, string expectedName)
    {
        PerformanceSolver.TrimStatus expected = Enum.Parse<PerformanceSolver.TrimStatus>(expectedName);
        AirframeDefinition aircraft = BinaryAircraft;
        var solver = new PerformanceSolver(aircraft, FuelKg);
        double sound = solver.SpeedOfSoundMps(AltitudeM);
        double speed = mach * sound;
        PerformanceSolver.TrimEquilibrium trim = solver.TrimLevelEquilibrium(AltitudeM, speed)!.Value;
        Assert.Equal(expected, trim.Status);
        DualRegimePropulsion prop = aircraft.DualRegimePropulsion!;
        prop.Sample(AltitudeM, speed / sound, out double idle, out double mil, out _, out double abMax, out _);
        double[] rows = ResidualRows(aircraft, solver, AltitudeM, trim.Throttle, trim.Point);
        Assert.InRange(Norm3(rows, 0, 3, 5), 0.0, 1e-8);
        AssertRowsMatchResult(trim, rows);
        if (expected == PerformanceSolver.TrimStatus.Trimmed)
        {
            Assert.InRange(Norm3(rows, 1, 2, 4), 0.0, 1e-8);
            Assert.InRange(trim.RequiredThrustN, idle, mil);
            Assert.True(trim.Throttle <= prop.MilThrottle);
            Assert.InRange(Math.Abs(trim.DeliveredThrustN - trim.RequiredThrustN), 0.0, 1e-6);

            return;
        }

        Assert.InRange(Norm3(rows, 1, 2, 4), 1e-8, 2.0);
        if (expected == PerformanceSolver.TrimStatus.AfterburnerLightOffGap)
        {
            Assert.InRange(trim.RequiredThrustN, mil, abMax);
            Assert.True(trim.RequiredThrustN > mil && trim.RequiredThrustN < abMax);
            Assert.Equal(prop.MilThrottle, trim.Throttle);
            Assert.InRange(Math.Abs(trim.DeliveredThrustN - mil), 0.0, 1e-6);
            Assert.True(rows[1] < 0.0 && double.IsFinite(rows[1]));
        }
        else
        {
            Assert.True(trim.RequiredThrustN > abMax);
            Assert.Equal(1.0, trim.Throttle);
            Assert.InRange(Math.Abs(trim.DeliveredThrustN - abMax), 0.0, 1e-6);
            Assert.True(rows[1] < 0.0 && double.IsFinite(rows[1]));
        }
    }

    [Theory]
    [InlineData(0.2, "Trimmed")]
    [InlineData(0.8, "Trimmed")]
    [InlineData(0.99, "Trimmed")]
    [InlineData(1.0, "ThrottleSaturatedHigh")]
    [InlineData(1.05, "ThrottleSaturatedHigh")]
    [InlineData(2.0, "ThrottleSaturatedHigh")]
    public void DryOnlyAirframeSaturatesHighAboveMilitaryThrust(double mach, string expectedName)
    {
        PerformanceSolver.TrimStatus expected = Enum.Parse<PerformanceSolver.TrimStatus>(expectedName);
        AirframeDefinition aircraft = DryOnlyAircraft;
        var solver = new PerformanceSolver(aircraft, FuelKg);
        double sound = solver.SpeedOfSoundMps(AltitudeM);
        double speed = mach * sound;
        PerformanceSolver.TrimEquilibrium trim = solver.TrimLevelEquilibrium(AltitudeM, speed)!.Value;
        Assert.Equal(expected, trim.Status);
        DualRegimePropulsion prop = aircraft.DualRegimePropulsion!;
        prop.Sample(AltitudeM, speed / sound, out double idle, out double mil, out _, out double abMax, out _);
        Assert.Equal(mil, abMax);
        double[] rows = ResidualRows(aircraft, solver, AltitudeM, trim.Throttle, trim.Point);
        Assert.InRange(Norm3(rows, 0, 3, 5), 0.0, 1e-8);
        AssertRowsMatchResult(trim, rows);
        if (expected == PerformanceSolver.TrimStatus.Trimmed)
        {
            Assert.InRange(Norm3(rows, 1, 2, 4), 0.0, 1e-8);
            Assert.InRange(trim.RequiredThrustN, idle, mil);
            Assert.True(trim.Throttle <= 1.0);
            Assert.InRange(Math.Abs(trim.DeliveredThrustN - trim.RequiredThrustN), 0.0, 1e-6);
        }
        else
        {
            Assert.InRange(Norm3(rows, 1, 2, 4), 1e-8, 2.0);
            Assert.True(trim.RequiredThrustN > mil);
            Assert.Equal(1.0, trim.Throttle);
            Assert.InRange(Math.Abs(trim.DeliveredThrustN - mil), 0.0, 1e-6);
            Assert.True(rows[1] < 0.0 && double.IsFinite(rows[1]));
        }
    }

    [Theory]
    [InlineData(0.8, 2.5, "Trimmed")]
    [InlineData(1.2, 2.5, "AfterburnerLightOffGap")]
    [InlineData(1.7, 2.0, "AfterburnerLightOffGap")]
    [InlineData(2.2, 3.0, "ThrottleSaturatedHigh")]
    public void TurnTrimUsesTheSameGapAndSaturationSemantics(double mach, double loadFactor,
        string expectedName)
    {
        PerformanceSolver.TrimStatus expected = Enum.Parse<PerformanceSolver.TrimStatus>(expectedName);
        AirframeDefinition aircraft = GapAircraft;
        var solver = new PerformanceSolver(aircraft, FuelKg);
        double sound = solver.SpeedOfSoundMps(AltitudeM);
        double speed = mach * sound;
        PerformanceSolver.TrimEquilibrium? found = solver.TrimTurnEquilibrium(AltitudeM, speed, loadFactor);
        Assert.True(found.HasValue, $"No turn equilibrium at M={mach}, n={loadFactor}.");
        PerformanceSolver.TrimEquilibrium trim = found!.Value;
        Assert.Equal(expected, trim.Status);
        Assert.Equal(expected == PerformanceSolver.TrimStatus.Trimmed, trim.IsTrimmed);
        Assert.Equal(loadFactor, trim.LoadFactor);
        Assert.Equal(Math.Acos(1.0 / loadFactor), trim.Point.BankRad, 12);
        double[] rows = ResidualRows(aircraft, solver, AltitudeM, trim.Throttle, trim.Point);
        AssertRowsMatchResult(trim, rows, turn: true);

        DualRegimePropulsion prop = aircraft.DualRegimePropulsion!;
        prop.Sample(AltitudeM, speed / sound, out double idle, out double mil, out _, out double abMax, out _);
        double tMinAb = mil + (0.5 * (abMax - mil));
        if (expected == PerformanceSolver.TrimStatus.Trimmed)
        {
            Assert.InRange(Norm6(rows), 0.0, 1e-8);
            Assert.InRange(trim.RequiredThrustN, idle, abMax);
            Assert.InRange(Math.Abs(trim.DeliveredThrustN - trim.RequiredThrustN), 0.0, 1e-6);
            return;
        }

        Assert.InRange(Norm6(rows), 1e-8, 3.0);
        Assert.InRange(Math.Abs(trim.DeliveredThrustN - trim.RequiredThrustN), 1e-3, 1e6);
        if (expected == PerformanceSolver.TrimStatus.AfterburnerLightOffGap)
        {
            Assert.InRange(trim.RequiredThrustN, mil, tMinAb);
            Assert.Equal(prop.MilThrottle, trim.Throttle);
            Assert.InRange(Math.Abs(trim.DeliveredThrustN - mil), 0.0, 1e-6);
        }
        else
        {
            Assert.True(trim.RequiredThrustN > abMax);
            Assert.Equal(1.0, trim.Throttle);
            Assert.InRange(Math.Abs(trim.DeliveredThrustN - abMax), 0.0, 1e-6);
        }
    }

    [Theory]
    [InlineData(1.4, 2.0, "AfterburnerLightOffGap")]
    [InlineData(2.0, 2.0, "AfterburnerLightOffGap")]
    [InlineData(2.2, 3.0, "ThrottleSaturatedHigh")]
    public void BinaryAfterburnerTurnTrimNeverTreatsThePlateauAsSmooth(double mach, double loadFactor,
        string expectedName)
    {
        PerformanceSolver.TrimStatus expected = Enum.Parse<PerformanceSolver.TrimStatus>(expectedName);
        AirframeDefinition aircraft = BinaryAircraft;
        var solver = new PerformanceSolver(aircraft, FuelKg);
        double sound = solver.SpeedOfSoundMps(AltitudeM);
        double speed = mach * sound;
        PerformanceSolver.TrimEquilibrium trim = solver.TrimTurnEquilibrium(AltitudeM, speed, loadFactor)!.Value;
        Assert.Equal(expected, trim.Status);
        DualRegimePropulsion prop = aircraft.DualRegimePropulsion!;
        prop.Sample(AltitudeM, speed / sound, out _, out double mil, out _, out double abMax, out _);
        double[] rows = ResidualRows(aircraft, solver, AltitudeM, trim.Throttle, trim.Point);
        AssertRowsMatchResult(trim, rows, turn: true);
        Assert.InRange(Norm6(rows), 1e-8, 3.0);
        if (expected == PerformanceSolver.TrimStatus.AfterburnerLightOffGap)
        {
            Assert.InRange(trim.RequiredThrustN, mil, abMax);
            Assert.True(trim.RequiredThrustN > mil && trim.RequiredThrustN < abMax);
            Assert.Equal(prop.MilThrottle, trim.Throttle);
            Assert.InRange(Math.Abs(trim.DeliveredThrustN - mil), 0.0, 1e-6);
        }
        else
        {
            Assert.True(trim.RequiredThrustN > abMax);
            Assert.Equal(1.0, trim.Throttle);
            Assert.InRange(Math.Abs(trim.DeliveredThrustN - abMax), 0.0, 1e-6);
        }
    }

    // ------------------------------------------------------------------------------------------------------------
    // Runtime steadiness, Mach-correction sensitivity, legacy compatibility and validation.
    // ------------------------------------------------------------------------------------------------------------

    [Theory]
    [InlineData(0.8, 1.0, 11000.0)]
    [InlineData(1.0, 1.0, 11000.0)]
    [InlineData(1.7, 1.0, 11000.0)]
    [InlineData(0.8, 2.5, 11000.0)]
    [InlineData(1.0, 2.0, 11000.0)]
    [InlineData(1.7, 2.0, 11000.0)]
    public void TrimmedEquilibriumStaysSteadyUnderSimulationTicks(double mach, double loadFactor, double altitudeM)
    {
        AirframeDefinition aircraft = BaseAircraft;
        var solver = new PerformanceSolver(aircraft, FuelKg);
        double sound = solver.SpeedOfSoundMps(altitudeM);
        double speed = mach * sound;
        bool turning = loadFactor > 1.0;
        PerformanceSolver.TrimEquilibrium trim = turning
            ? solver.TrimTurnEquilibrium(altitudeM, speed, loadFactor)!.Value
            : solver.TrimLevelEquilibrium(altitudeM, speed)!.Value;
        Assert.Equal(PerformanceSolver.TrimStatus.Trimmed, trim.Status);

        var setup = new FlightSetup(aircraft, new AtmosphereService(0, []), "", "");
        FlightState state = solver.State(altitudeM, trim.Point);
        var input = new PlayerInput
        {
            ThrottleLin = trim.Throttle,
            PitchLin = trim.Point.PitchLin,
            RollLin = trim.Point.RollLin,
            YawLin = trim.Point.YawLin,
        };
        Vec3d startVelocity = state.VelocityMps;
        double startHeading = Math.Atan2(startVelocity.X, startVelocity.Y);
        for (int tick = 0; tick < 120; tick++)
        {
            state = FlightDynamics.Step(setup, state, input, tick * StepDt, StepDt);
        }

        Vec3d v = state.VelocityMps;
        double endSpeed = double.Hypot(double.Hypot(v.X, v.Y), v.Z);
        double turned = Math.Atan2(v.X, v.Y) - startHeading;
        Assert.InRange(endSpeed, speed - 0.15, speed + 0.15);
        Assert.InRange(state.PositionM.Z, altitudeM - 1.0, altitudeM + 1.0);
        Assert.InRange(turned - trim.Point.TurnRateRadps, -0.006, 0.006);
        Assert.Equal(turning, trim.Point.TurnRateRadps > 0.005);
        // The engine actually burned fuel at the equilibrium thrust; the first tick starts at the command split,
        // so the steady state does not depend on a lag transient.
        Assert.True(state.FuelBurnedKg > 0 && state.FuelBurnedKg < 10);
        Assert.True(state.Engine.Initialized);
        aircraft.DualRegimePropulsion!.CommandFractions(trim.Throttle, out double dry, out double ab);
        Assert.Equal(dry, state.Engine.DryPowerFrac, 12);
        Assert.Equal(ab, state.Engine.AbPowerFrac, 12);
    }

    [Fact]
    public void WholeAircraftWaveDragRaisesTheRequiredThrustAndThrottle()
    {
        var plain = new PerformanceSolver(BaseAircraft, FuelKg);
        var wavy = new PerformanceSolver(WaveAircraft, FuelKg);
        double sound = plain.SpeedOfSoundMps(AltitudeM);
        double speed = 1.0 * sound;
        PerformanceSolver.TrimEquilibrium baseTrim = plain.TrimLevelEquilibrium(AltitudeM, speed)!.Value;
        PerformanceSolver.TrimEquilibrium waveTrim = wavy.TrimLevelEquilibrium(AltitudeM, speed)!.Value;
        Assert.Equal(PerformanceSolver.TrimStatus.Trimmed, baseTrim.Status);
        Assert.Equal(PerformanceSolver.TrimStatus.Trimmed, waveTrim.Status);
        Assert.Equal(AeroRanges.None, waveTrim.OutOfRange);
        // Wave drag is large at the M = 1.0 transonic knot: the same level point needs visibly more thrust.
        Assert.True(waveTrim.RequiredThrustN > baseTrim.RequiredThrustN + 3000.0);
        Assert.True(waveTrim.Throttle > baseTrim.Throttle + 0.02);
        AssertSteadyLevelRows(WaveAircraft, wavy, waveTrim);
        // A point away from the transonic peak still trims on the same afterburner branch.
        double fast = 2.0 * sound;
        PerformanceSolver.TrimEquilibrium plainFast = plain.TrimLevelEquilibrium(AltitudeM, fast)!.Value;
        PerformanceSolver.TrimEquilibrium waveFast = wavy.TrimLevelEquilibrium(AltitudeM, fast)!.Value;
        Assert.Equal(PerformanceSolver.TrimStatus.Trimmed, waveFast.Status);
        Assert.True(waveFast.RequiredThrustN > plainFast.RequiredThrustN);
        AssertSteadyLevelRows(WaveAircraft, wavy, waveFast);
    }

    [Fact]
    public void LegacyAirframeTrimAndFullPowerPerformanceApisAreUnchanged()
    {
        var solver = new PerformanceSolver(LegacyAircraft, 0);
        // Legacy trim: linear thrust range [0, 1800 N], no idle floor and no gap.
        PerformanceSolver.TrimEquilibrium low = solver.TrimLevelEquilibrium(1000, 40)!.Value;
        Assert.Equal(PerformanceSolver.TrimStatus.Trimmed, low.Status);
        Assert.InRange(low.Throttle, 0.0, 1.0);
        Assert.InRange(Math.Abs(low.DeliveredThrustN - low.RequiredThrustN), 0.0, 1e-6);
        Assert.Equal(low.RequiredThrustN / 1800.0, low.Throttle, 9);
        AssertSteadyLevelRows(LegacyAircraft, solver, low);

        PerformanceSolver.TrimEquilibrium clamped = solver.TrimLevelEquilibrium(1000, 80)!.Value;
        Assert.Equal(PerformanceSolver.TrimStatus.ThrottleSaturatedHigh, clamped.Status);
        Assert.Equal(1.0, clamped.Throttle);
        Assert.Equal(1800.0, clamped.DeliveredThrustN, 6);
        Assert.True(clamped.RequiredThrustN > 1800.0);
        double[] rows = ResidualRows(LegacyAircraft, solver, 1000, clamped.Throttle, clamped.Point);
        Assert.InRange(Norm3(rows, 1, 2, 4), 1e-8, 2.0);
        Assert.InRange(Norm3(rows, 0, 3, 5), 0.0, 1e-9);
        AssertRowsMatchResult(clamped, rows);

        PerformanceSolver.TrimEquilibrium turn = solver.TrimTurnEquilibrium(1000, 55, 2.0)!.Value;
        Assert.Equal(PerformanceSolver.TrimStatus.Trimmed, turn.Status);
        Assert.Equal(2.0, turn.LoadFactor);
        Assert.InRange(Math.Abs(turn.DeliveredThrustN - turn.RequiredThrustN), 0.0, 1e-6);
        AssertSteadyTurnRows(LegacyAircraft, solver, turn);

        // Existing max-power API still returns the full-throttle top speed and is now allowed above 600 m/s for
        // high-thrust fixtures; for the legacy fixture it remains far below.
        PerformanceSolver.Point top = solver.MaximumLevelSpeed(0)!.Value;
        Assert.InRange(top.SpeedMps, 30.0, 300.0);
        Assert.Equal(0.0, top.TurnRateRadps);
        PerformanceSolver.EnergyPoint turning = solver.Turning(1000, 55, 2.0)!.Value;
        Assert.True(turning.PsMps > 0);
        Assert.Equal(2.0, turning.LoadFactor);

        // PathForces of a non-dual airframe keeps the legacy formula: maximum thrust at full throttle.
        PerformanceSolver.Point climb = solver.Climb(0, 45)!.Value;
        (double thrust, double drag) = solver.PathForces(0, climb);
        Assert.Equal(1800.0, thrust, 9);
        Assert.Equal(climb.ClimbMps, (thrust * Math.Cos(climb.AlphaRad) - drag) * climb.SpeedMps / (1000 * 9.80665), 9);
    }

    [Fact]
    public void PathForcesUsesFullThrottlePowerForDualAirframes()
    {
        var solver = new PerformanceSolver(BaseAircraft, FuelKg);
        double sound = solver.SpeedOfSoundMps(AltitudeM);
        double speed = 1.7 * sound;
        PerformanceSolver.TrimEquilibrium trim = solver.TrimLevelEquilibrium(AltitudeM, speed)!.Value;
        Assert.Equal(PerformanceSolver.TrimStatus.Trimmed, trim.Status);
        DualRegimePropulsion prop = BaseAircraft.DualRegimePropulsion!;
        double exactMach = speed / sound;
        prop.Sample(AltitudeM, exactMach, out _, out double mil, out _, out double abMax, out _);
        (double thrust, double drag) = solver.PathForces(AltitudeM, trim.Point);
        Assert.Equal(prop.ThrustN(AltitudeM, exactMach, 1.0, 1.0), thrust, 9);
        Assert.Equal(abMax, thrust, 6);
        Assert.True(thrust > mil);
        Assert.Equal((thrust * Math.Cos(trim.Point.AlphaRad)) - (solver.MassKg * GravityMps2 * Math.Sin(trim.Point.PathRad)), drag, 9);

        // Dry-only dual airframes at full throttle deliver military thrust; an empty tank delivers nothing.
        var dryOnly = new PerformanceSolver(DryOnlyAircraft, FuelKg);
        prop = DryOnlyAircraft.DualRegimePropulsion!;
        PerformanceSolver.TrimEquilibrium dryTrim = dryOnly.TrimLevelEquilibrium(AltitudeM, 0.8 * dryOnly.SpeedOfSoundMps(AltitudeM))!.Value;
        (double dryThrust, _) = dryOnly.PathForces(AltitudeM, dryTrim.Point);
        Assert.InRange(Math.Abs(dryThrust - prop.ThrustN(AltitudeM, 0.8, 1.0, 0.0)), 0.0, 1e-6);
        var empty = new PerformanceSolver(BaseAircraft, 0);
        (double emptyThrust, double emptyDrag) = empty.PathForces(AltitudeM, trim.Point);
        Assert.Equal(0.0, emptyThrust);
        Assert.Equal(-(empty.MassKg * GravityMps2 * Math.Sin(trim.Point.PathRad)), emptyDrag, 9);
    }

    [Fact]
    public void MaximumLevelSpeedAtElevenKilometersReachesMachTwoPointZeroFiveToTwoPointTwo()
    {
        var solver = new PerformanceSolver(BaseAircraft, FuelKg);
        double sound = solver.SpeedOfSoundMps(AltitudeM);
        PerformanceSolver.Point? found = solver.MaximumLevelSpeed(AltitudeM);
        Assert.True(found.HasValue, "No level top speed at 11 km.");
        PerformanceSolver.Point top = found!.Value;
        double mach = top.SpeedMps / sound;
        Assert.InRange(top.SpeedMps, 600.0, 900.0);
        Assert.InRange(mach, 2.05, 2.2);
        Assert.True(solver.Flyable(top));
        Assert.Equal(AeroRanges.None, solver.OutOfRange(AltitudeM, top));
        Assert.InRange(top.BankRad, 0.0, 0.0);
        Assert.InRange(top.TurnRateRadps, 0.0, 0.0);
        // Full-throttle performance: just below the top speed the trim API uses an afterburner command near u = 1
        // with the requirement below T_ab_max; above the top speed no equilibrium is attainable at any command.
        PerformanceSolver.TrimEquilibrium atTop = solver.TrimLevelEquilibrium(AltitudeM, (mach - 0.005) * sound)!.Value;
        Assert.Equal(PerformanceSolver.TrimStatus.Trimmed, atTop.Status);
        Assert.InRange(atTop.Throttle, 0.98, 1.0);
        DualRegimePropulsion prop = BaseAircraft.DualRegimePropulsion!;
        prop.Sample(AltitudeM, top.SpeedMps / sound, out _, out _, out _, out double abMax, out _);
        Assert.InRange(atTop.RequiredThrustN, abMax - 1000.0, abMax);
        PerformanceSolver.TrimEquilibrium faster = solver.TrimLevelEquilibrium(AltitudeM, (mach + 0.15) * sound)!.Value;
        Assert.Equal(PerformanceSolver.TrimStatus.ThrottleSaturatedHigh, faster.Status);
        Assert.True(faster.RequiredThrustN > abMax);
    }

    [Fact]
    public void EmptyTankDualTrimCannotRealizeThrustAndIsNeverTrimmed()
    {
        // A dual airframe with no fuel remaining delivers no thrust at any command; a positive required thrust is
        // therefore saturated high projected to u = 1 with zero delivered thrust, never a Trimmed result.
        var empty = new PerformanceSolver(BaseAircraft, 0);
        double sound = empty.SpeedOfSoundMps(AltitudeM);
        double speed = 0.8 * sound;
        PerformanceSolver.TrimEquilibrium trim = empty.TrimLevelEquilibrium(AltitudeM, speed)!.Value;
        Assert.Equal(PerformanceSolver.TrimStatus.ThrottleSaturatedHigh, trim.Status);
        Assert.False(trim.IsTrimmed);
        Assert.Equal(1.0, trim.Throttle);
        Assert.Equal(0.0, trim.DeliveredThrustN);
        Assert.True(trim.RequiredThrustN > 0);
        double[] rows = ResidualRows(BaseAircraft, empty, AltitudeM, trim.Throttle, trim.Point);
        Assert.True(rows[1] < 0.0 && double.IsFinite(rows[1]));
        Assert.InRange(Norm3(rows, 0, 3, 5), 0.0, 1e-8);
        AssertRowsMatchResult(trim, rows);

        PerformanceSolver.TrimThrottle map = empty.MapRequiredThrust(AltitudeM, speed, 1000.0);
        Assert.Equal(PerformanceSolver.TrimStatus.ThrottleSaturatedHigh, map.Status);
        Assert.Equal(1.0, map.Throttle);
        Assert.Equal(0.0, map.DeliveredThrustN);
        PerformanceSolver.TrimThrottle negative = empty.MapRequiredThrust(AltitudeM, speed, -1.0);
        Assert.Equal(PerformanceSolver.TrimStatus.ThrottleSaturatedLow, negative.Status);
        Assert.Equal(0.0, negative.Throttle);
        Assert.Equal(0.0, negative.DeliveredThrustN);
        PerformanceSolver.TrimThrottle zero = empty.MapRequiredThrust(AltitudeM, speed, 0.0);
        Assert.Equal(PerformanceSolver.TrimStatus.Trimmed, zero.Status);
        Assert.Equal(0.0, zero.Throttle);
        Assert.Equal(0.0, zero.DeliveredThrustN);
    }

    [Fact]
    public void InvalidTrimArgumentsAreRejectedAndUntrimmableSpeedsReturnNull()
    {
        var solver = new PerformanceSolver(BaseAircraft, FuelKg);
        double sound = solver.SpeedOfSoundMps(AltitudeM);
        Assert.Throws<ArgumentOutOfRangeException>(() => solver.TrimLevelEquilibrium(double.NaN, 100));
        Assert.Throws<ArgumentOutOfRangeException>(() => solver.TrimLevelEquilibrium(-1, 100));
        Assert.Throws<ArgumentOutOfRangeException>(() => solver.TrimLevelEquilibrium(1000, 0));
        Assert.Throws<ArgumentOutOfRangeException>(() => solver.TrimLevelEquilibrium(1000, 1));
        Assert.Throws<ArgumentOutOfRangeException>(() => solver.TrimLevelEquilibrium(1000, double.NaN));
        Assert.Throws<ArgumentOutOfRangeException>(() => solver.TrimLevelEquilibrium(1000, double.PositiveInfinity));
        Assert.Throws<ArgumentOutOfRangeException>(() => solver.TrimTurnEquilibrium(1000, 100, 0.5));
        Assert.Throws<ArgumentOutOfRangeException>(() => solver.TrimTurnEquilibrium(1000, 100, double.NaN));
        Assert.Throws<ArgumentOutOfRangeException>(() => solver.TrimTurnEquilibrium(1000, 0, 2));
        Assert.Throws<ArgumentOutOfRangeException>(() => solver.MapRequiredThrust(AltitudeM, 100, double.NaN));
        Assert.Throws<ArgumentOutOfRangeException>(() => solver.MapRequiredThrust(AltitudeM, 100, double.PositiveInfinity));
        Assert.Throws<ArgumentOutOfRangeException>(() => solver.MapRequiredThrust(-1, 100, 1000));

        // Lift-starved speeds have no flyable equilibrium inside the alpha range and travel; they are null, never a
        // fabricated Trimmed result.
        Assert.Null(solver.TrimLevelEquilibrium(AltitudeM, 0.05 * sound));
        Assert.Null(solver.TrimTurnEquilibrium(AltitudeM, 0.2 * sound, 5.0));
        var legacy = new PerformanceSolver(LegacyAircraft, 0);
        Assert.Null(legacy.TrimLevelEquilibrium(0, 3.0));
    }
}
