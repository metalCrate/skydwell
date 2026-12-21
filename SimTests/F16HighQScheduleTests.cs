using System;
using System.Collections.Generic;
using System.Linq;
using SimCli;
using SimCore;
using SimCore.Contracts;
using Xunit;

namespace SimTests;

/// <summary>
/// Track A regression coverage for the F-16 draft's generic FBW dynamic-pressure tail.
/// These are software robustness tests of the approximate fixture, not F-16 handling-qualities or
/// supersonic-envelope validation. The original 1 kPa and 50 kPa schedule values remain unchanged;
/// only the response above the corner is new.
/// </summary>
public sealed class F16HighQScheduleTests
{
    private const double Dt = 1.0 / 120.0;
    private const double Degree = Math.PI / 180.0;
    private const double CommandedG = 3.88;
    private const string AirframeKey = "f16-test-airframe.simdef";
    private const string AirKey = "standard-atmosphere.simdef";
    private static readonly Lazy<SimDefSet> Configs = new(() => ConfigBaker.VerifyDirectory(RepoConfigRoot()));

    public static TheoryData<string, string> HighQCases()
    {
        var data = new TheoryData<string, string>();
        foreach (string start in new[] { "untrimmed", "trimmed" })
        {
            foreach (string caseName in new[] { "sl_m1p6", "sl_m1p8", "sl_m2p0", "threekm_m2p0" })
            {
                data.Add(start, caseName);
            }
        }

        return data;
    }

    public static TheoryData<string, double> AuthorityCases()
    {
        var data = new TheoryData<string, double>();
        foreach (string protocol in new[]
                 {
                     "full_up_trimmed", "full_up_untrimmed", "nose_down_0p5s_then_up", "nose_down_1p0s_then_up",
                 })
        {
            foreach (double mach in new[] { 0.9, 1.0, 1.1, 1.2 })
            {
                data.Add(protocol, mach);
            }
        }

        return data;
    }

    // Full nose-up stick for 20 s from initial q = 181.6-283.7 kPa. With the extended tail the untrimmed
    // starts bounce once from their excessive spawn lift into the band; trimmed starts have no
    // overshoot. Before the extension all eight cases sustained ~2 Hz, 11-26 g oscillations.
    [Theory]
    [MemberData(nameof(HighQCases))]
    public void HighQFullPullIsBoundedAndDamped(string start, string caseName)
    {
        (double altitude, double mach) = caseName == "threekm_m2p0"
            ? (3000.0, 2.0)
            : (0.0, double.Parse(caseName[4..].Replace("p", "."), System.Globalization.CultureInfo.InvariantCulture));
        Run run = Fly(start, "full_up", mach, altitude);
        List<Row> rows = run.Rows;
        Row peak = rows.MaxBy(r => r.G)!;
        List<Row> late = rows.Where(r => r.TimeS > 10.0).ToList();
        List<Row> lastFive = rows.Where(r => r.TimeS > 15.0).ToList();
        Row lastOutside = rows.Last(r => Math.Abs(r.G - CommandedG) > 0.25);
        Row last = rows[^1];

        Assert.Equal(AeroRanges.None, run.Flags);
        Assert.All(rows, r => Assert.True(double.IsFinite(r.QKPa) && double.IsFinite(r.AlphaDeg) &&
            double.IsFinite(r.PitchRateDps) && double.IsFinite(r.G) && double.IsFinite(r.Elev)));
        Assert.InRange(late.Min(r => r.G), 3.80, 3.90);
        Assert.InRange(late.Max(r => r.G), 3.84, 3.95);
        Assert.True(lastFive.Max(r => r.G) - lastFive.Min(r => r.G) < 0.05,
            $"late load-factor span {lastFive.Max(r => r.G) - lastFive.Min(r => r.G):F4} g");
        Assert.True(late.Max(r => Math.Abs(r.PitchRateDps)) < 6.0,
            $"late pitch-rate peak {late.Max(r => Math.Abs(r.PitchRateDps)):F2} deg/s");
        Assert.True(Reversals(rows) <= 3);
        Assert.True(lastOutside.TimeS < 2.0, $"still outside +/-0.25 g at {lastOutside.TimeS:F3} s");
        Assert.InRange(last.G, 3.80, 3.90);
        if (start == "trimmed")
        {
            Assert.Equal(AeroRanges.None, run.TrimFlags);
            double overshoot = Math.Max(0.0, (peak.G - CommandedG) / CommandedG * 100.0);
            Assert.True(overshoot <= 15.0, $"trimmed full-pull overshoot {overshoot:F2}%");
        }
        else
        {
            // The largest reported g is the aerodynamic launch load at alpha=0 before the first
            // corrective surface motion, not a feedback overshoot. It is gone after the first tick.
            Assert.True(peak.TimeS <= 0.02, $"unexpected untrimmed peak at {peak.TimeS:F3} s");
        }
    }

    // Sea-level Mach 0.9-1.2 from initial q = 57.5-102.1 kPa: the new tail starts reducing gain
    // above 50 kPa, so these checks guard against making the ordinary low-altitude stick response
    // sluggish while fixing high q. The band crosses Mach 1; this is not a supersonic aero test.
    // Step-pull rise time to 3.5 g, reversal response, overshoot and damping are bounded broadly.
    [Theory]
    [MemberData(nameof(AuthorityCases))]
    public void SeaLevelStickAuthorityAndDampingArePreserved(string protocol, double mach)
    {
        Run run = protocol switch
        {
            "full_up_trimmed" => Fly("trimmed", "full_up", mach, 0),
            "full_up_untrimmed" => Fly("untrimmed", "full_up", mach, 0),
            "nose_down_0p5s_then_up" => Fly("untrimmed", "nose_down", mach, 0, 60),
            "nose_down_1p0s_then_up" => Fly("untrimmed", "nose_down", mach, 0, 120),
            _ => throw new ArgumentOutOfRangeException(nameof(protocol)),
        };
        List<Row> rows = run.Rows;
        Row peak = rows.MaxBy(r => r.G)!;
        Row firstAbove3p5 = rows.First(r => r.G >= 3.5);
        List<Row> late = rows.Where(r => r.TimeS > 10.0).ToList();
        List<Row> lastFive = rows.Where(r => r.TimeS > 15.0).ToList();
        Row lastOutside = rows.Last(r => Math.Abs(r.G - CommandedG) > 0.25);
        double overshoot = Math.Max(0.0, (peak.G - CommandedG) / CommandedG * 100.0);
        double maxRate = rows.Max(r => Math.Abs(r.PitchRateDps));
        int reversals = Reversals(rows);

        Assert.Equal(AeroRanges.None, run.Flags);
        Assert.All(rows, r => Assert.True(double.IsFinite(r.QKPa) && double.IsFinite(r.AlphaDeg) &&
            double.IsFinite(r.PitchRateDps) && double.IsFinite(r.G) && double.IsFinite(r.Elev)));
        Assert.InRange(peak.G, 3.85, CommandedG * 1.15);
        Assert.True(overshoot <= 15.0, $"overshoot {overshoot:F2}%");
        Assert.InRange(late.Min(r => r.G), 3.78, 3.86);
        Assert.InRange(late.Max(r => r.G), 3.84, 3.92);
        Assert.True(lastFive.Max(r => r.G) - lastFive.Min(r => r.G) < 0.05);
        Assert.True(reversals <= 3, $"elevator reversals {reversals}");
        Assert.True(lastOutside.TimeS < 1.6, $"still outside +/-0.25 g at {lastOutside.TimeS:F3} s");

        if (protocol == "full_up_trimmed")
        {
            Assert.True(firstAbove3p5.TimeS <= 0.5, $"time to 3.5 g {firstAbove3p5.TimeS:F3} s");
            Assert.InRange(maxRate, 6.0, 12.0);
        }
        else if (protocol == "full_up_untrimmed")
        {
            Assert.True(firstAbove3p5.TimeS <= 0.8, $"time to 3.5 g {firstAbove3p5.TimeS:F3} s");
            Assert.InRange(maxRate, 4.0, 10.0);
        }
        else
        {
            Assert.True(rows.Min(r => r.G) >= -2.2, $"minimum g {rows.Min(r => r.G):F3}");
            Assert.True(firstAbove3p5.TimeS <= 1.6, $"time to 3.5 g {firstAbove3p5.TimeS:F3} s");
            // Full opposite stick still produces a responsive pull, but no longer the 15-19 deg/s
            // excursions with 20%+ overshoot that the unscheduled tail showed at Mach 1.2.
            Assert.InRange(maxRate, 10.0, 20.0);
            Assert.True(lastOutside.TimeS < 1.5);
        }
    }

    private static Run Fly(string start, string motion, double targetMach, double altitudeM, int downTicks = 0)
    {
        SimDefSet configs = Configs.Value;
        AirframeDefinition aircraft = configs.Airframes[AirframeKey];
        AtmosphereService atmosphere = configs.Atmospheres[AirKey];
        AtmosphereSample air0 = atmosphere.Sample(new Vec3d(0, 0, altitudeM), 0);
        double speed = targetMach * air0.SpeedOfSoundMps;
        var initial = new FlightState(new Vec3d(0, 0, altitudeM), new Vec3d(0, speed, 0),
            FrameRotation.BodyToWorld(0, 0, 0), default);
        AeroRanges trimFlags = AeroRanges.None;
        if (start == "trimmed")
        {
            var solver = PerformanceSolver.ForGrossMass(aircraft, aircraft.MassKg);
            PerformanceSolver.EnergyPoint level = solver.Turning(altitudeM, speed, 1.0)
                ?? throw new InvalidOperationException($"No level trim at {altitudeM} m, Mach {targetMach}.");
            trimFlags = solver.OutOfRange(altitudeM, level.Point);
            initial = solver.State(altitudeM, level.Point) with
            {
                // Seed the actuator and measured load at trim, then command full nose-up on tick one.
                Control = new ControlState(true, level.Point.PitchLin, level.Point.RollLin, level.Point.YawLin,
                    level.Point.PitchLin, 1.0),
            };
        }

        SimWorld world = SimWorld.CreateFlight(Dt, 1, 4, 4, configs, AirframeKey, AirKey, initial);
        AeroRanges flags = AeroRanges.None;
        var rows = new List<Row>(2400);
        for (int tick = 1; tick <= 2400; tick++)
        {
            double pitch = motion == "nose_down" && tick <= downTicks ? -1.0 : 1.0;
            var input = new PlayerInput { ThrottleLin = 1.0, PitchLin = pitch };
            SimWorld.AdvanceSteps(ref world, in input, 1, Dt);
            flags |= world.LastAerodynamicRanges;
            FlightState s = world.AirframeState;
            double time = tick * Dt;
            AtmosphereSample air = atmosphere.Sample(s.PositionM, time);
            Vec3d relative = new(s.VelocityMps.X - air.WindMps.X, s.VelocityMps.Y - air.WindMps.Y,
                s.VelocityMps.Z - air.WindMps.Z);
            Vec3d flow = FrameRotation.Rotate(FrameRotation.Inverse(s.BodyToWorld), relative);
            double speedNow = Math.Sqrt((flow.X * flow.X) + (flow.Y * flow.Y) + (flow.Z * flow.Z));
            double qKPa = 0.5 * air.DensityKgM3 * speedNow * speedNow / 1000.0;
            rows.Add(new Row(time, qKPa, Math.Atan2(flow.Z, flow.X) / Degree,
                s.BodyRatesRadps.Y / Degree, s.Control.LoadFactorLin, s.Control.PitchLin));
        }

        return new Run(rows, flags, trimFlags);
    }

    private static int Reversals(List<Row> rows)
    {
        int reversals = 0;
        for (int index = 1; index < rows.Count; index++)
        {
            if (rows[index - 1].Elev * rows[index].Elev < 0)
            {
                reversals++;
            }
        }

        return reversals;
    }

    private static string RepoConfigRoot()
    {
        foreach (string start in new[] { AppContext.BaseDirectory, System.IO.Directory.GetCurrentDirectory() })
        {
            for (System.IO.DirectoryInfo? directory = new(start); directory is not null; directory = directory.Parent)
            {
                string candidate = System.IO.Path.Combine(directory.FullName, "configs");
                if (System.IO.File.Exists(System.IO.Path.Combine(candidate, "radars", "an-apg-66.yaml")))
                {
                    return candidate;
                }
            }
        }

        throw new InvalidOperationException("Could not locate repository configs directory.");
    }

    private sealed record Run(List<Row> Rows, AeroRanges Flags, AeroRanges TrimFlags);

    private sealed record Row(double TimeS, double QKPa, double AlphaDeg, double PitchRateDps, double G, double Elev);
}
