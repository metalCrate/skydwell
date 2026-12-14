using System;
using System.Collections.Generic;
using System.IO;
using SimCli;
using SimCore;
using SimCore.Contracts;
using Xunit;

namespace SimTests;

// Stick steps on the synthetic airframe in each control mode. It has no compressibility, so this checks the control
// laws and the fixed tick for sustained oscillation and says nothing about an aircraft at high Mach. The gain
// schedule is extended here so feedback keeps falling with dynamic pressure up to Mach 2.
public sealed class StepResponseTests
{
    private const double Dt = 1.0 / 120;
    private const double AltitudeM = 3000;
    private const int Second = 120;

    public static TheoryData<string, double> Cases()
    {
        var data = new TheoryData<string, double>();
        foreach (string mode in new[] { "direct", "sas", "fbw" })
        {
            foreach (double mach in new[] { 0.15, 0.25, 0.4, 0.6, 0.9, 1.2, 2.0 })
            {
                data.Add(mode, mach);
            }
        }

        return data;
    }

    // Angle of attack moves to a new value. It may then drift with airspeed, smoothly, but not oscillate.
    [Theory]
    [MemberData(nameof(Cases))]
    public void APitchStepSettles(string mode, double mach)
    {
        (double change, double wobble) = PitchStep(Trimmed(mode, mach, ScheduledControl(mode)), mode);
        Assert.True(change > 0.002, $"the step did nothing: {change}");
        Assert.True(wobble < 0.05, $"still moving, ratio {wobble}");
    }

    // The check has to catch a real one: without the extended schedule the fly-by-wire loop gain is far too high at
    // Mach 1.2 and the elevator runs from slew limit to slew limit.
    [Fact]
    public void GainsThatDoNotFallWithDynamicPressureAreCaught()
    {
        double wobble = PitchStep(Trimmed("fbw", 1.2, ControlLawTests.Control("fbw")), "fbw").Wobble;
        Assert.True(wobble > 0.5, $"only ratio {wobble}");
    }

    // Settled change in angle of attack, and what a smooth drift fails to explain after four seconds. Oscillations
    // slower than the windows are flight-path motion and are not judged.
    private static (double Change, double Wobble) PitchStep(Flight flight, string mode)
    {
        double before = flight.Alpha();
        var alpha = new List<double>();
        var input = new PlayerInput { PitchLin = flight.Pitch + (mode == "fbw" ? 0.1 - flight.Pitch : 0.05) };
        for (int tick = 0; tick < 13 * Second; tick++)
        {
            flight.Step(input);
            alpha.Add(flight.Alpha());
        }

        return (Math.Abs(alpha[3 * Second] - before), Math.Max(Wobble(4, 8), Wobble(8, 13)));

        // Relative to the change held as the window opens, so an early overshoot cannot inflate the allowance. Two
        // windows, because a slow oscillation that one parabola absorbs shows in another.
        double Wobble(int fromS, int toS) => Residual(alpha.GetRange(fromS * Second, (toS - fromS) * Second)) /
            Math.Abs(alpha[fromS * Second] - before);
    }

    // Largest distance from the least-squares parabola through the values.
    private static double Residual(List<double> values)
    {
        // Orthogonal polynomials over equally spaced points centered on zero.
        int count = values.Count;
        double middle = (count - 1) / 2.0, meanSquare = 0;
        for (int i = 0; i < count; i++)
        {
            meanSquare += (i - middle) * (i - middle) / count;
        }

        double sum = 0, slope = 0, slopeNorm = 0, curve = 0, curveNorm = 0;
        for (int i = 0; i < count; i++)
        {
            double x = i - middle, square = (x * x) - meanSquare;
            sum += values[i];
            slope += x * values[i];
            slopeNorm += x * x;
            curve += square * values[i];
            curveNorm += square * square;
        }

        double worst = 0;
        for (int i = 0; i < count; i++)
        {
            double x = i - middle;
            double fit = (sum / count) + (slope / slopeNorm * x) + (curve / curveNorm * ((x * x) - meanSquare));
            worst = Math.Max(worst, Math.Abs(values[i] - fit));
        }

        return worst;
    }

    // A one-second roll pulse: the roll rate dies away after the stick returns.
    [Theory]
    [MemberData(nameof(Cases))]
    public void ARollPulseSettles(string mode, double mach)
    {
        (double peak, double tail) = RollPulse(Trimmed(mode, mach, ScheduledControl(mode)), mode);
        Assert.True(peak > 0.05, $"the pulse did nothing: {peak}");
        Assert.True(tail < 0.05 * peak, $"still rolling at {tail} of {peak}");
    }

    // Peak roll rate from the pulse, and the largest rate left after four seconds.
    private static (double Peak, double Tail) RollPulse(Flight flight, string mode)
    {
        var rate = new List<double>();
        for (int tick = 0; tick < 6 * Second; tick++)
        {
            flight.Step(new PlayerInput
            {
                PitchLin = mode == "fbw" ? 0 : flight.Pitch,
                RollLin = tick < Second ? 0.3 : 0,
            });
            rate.Add(flight.State.BodyRatesRadps.X);
        }

        return (Swing(rate, 0, 2, 0), Swing(rate, 4, 6, 0));
    }

    // Rate damping that does not fall with dynamic pressure rings at Mach 2 until the speed has bled off.
    [Fact]
    public void RollDampingThatDoesNotFallWithDynamicPressureIsCaught()
    {
        (double peak, double tail) = RollPulse(Trimmed("sas", 2.0, ControlLawTests.Control("sas")), "sas");
        Assert.True(tail > 0.05 * peak, $"only {tail} of {peak}");
    }

    // Peak to peak over a window in seconds, or the largest distance from a reference.
    private static double Swing(List<double> values, int fromS, int toS, double? reference = null)
    {
        List<double> window = values.GetRange(fromS * Second, (toS - fromS) * Second);
        double low = double.MaxValue, high = double.MinValue, far = 0;
        foreach (double value in window)
        {
            low = Math.Min(low, value);
            high = Math.Max(high, value);
            far = Math.Max(far, Math.Abs(value - (reference ?? value)));
        }

        return reference is null ? high - low : far;
    }

    // Straight flight trimmed in lift and moments, with the actuators already at the trim.
    private static Flight Trimmed(string mode, double mach, string control)
    {
        SimDefSet assets = SimDef.Load(new Dictionary<string, ReadOnlyMemory<byte>>
        {
            ["a.simdef"] = ConfigBaker.Bake(Source("synthetic-airframe.yaml") + control),
            ["air.simdef"] = ConfigBaker.Bake(Source("air.yaml")),
        });
        var solver = PerformanceSolver.ForGrossMass(assets.Airframes["a.simdef"], 1000);
        double speed = mach * solver.SpeedOfSoundMps(AltitudeM);
        PerformanceSolver.Point trim = solver.Turning(AltitudeM, speed, 1)!.Value.Point;
        FlightState start = solver.State(AltitudeM, trim) with
        {
            Control = new ControlState(true, trim.PitchLin, trim.RollLin, trim.YawLin, mode == "fbw" ? trim.PitchLin : 0, 1),
        };
        SimWorld world = SimWorld.CreateFlight(Dt, 1, 4, 4, assets, "a.simdef", "air.simdef", start);
        return new Flight(world, trim.PitchLin);
    }

    private static string ScheduledControl(string mode) => ControlLawTests.Control(mode).Replace(
        "gain_multiplier_lin: 0.5 }\n",
        "gain_multiplier_lin: 0.5 }\n    - { dynamic_pressure_pa: 20000, gain_multiplier_lin: 0.12 }\n" +
        "    - { dynamic_pressure_pa: 80000, gain_multiplier_lin: 0.03 }\n" +
        "    - { dynamic_pressure_pa: 300000, gain_multiplier_lin: 0.008 }\n",
        StringComparison.Ordinal);

    private static string Source(string name) =>
        File.ReadAllText(Path.Combine(AppContext.BaseDirectory, "FlightFixtures", name));

    private sealed class Flight(SimWorld world, double pitch)
    {
        private SimWorld world = world;

        public double Pitch { get; } = pitch;
        public FlightState State => world.AirframeState;

        public void Step(in PlayerInput input) =>
            SimWorld.AdvanceSteps(ref world, input with { ThrottleLin = 1 }, 1, Dt);

        public double Alpha()
        {
            Vec3d body = FrameRotation.Rotate(FrameRotation.Inverse(State.BodyToWorld), State.VelocityMps);
            return Math.Atan2(body.Z, body.X);
        }
    }
}
