using System;
using System.Collections.Generic;
using System.Globalization;
using System.IO;
using System.Linq;
using System.Text;
using SimCli;
using SimCore;
using SimCore.Contracts;
using Xunit;

namespace SimTests;

/// <summary>
/// Track A follow-up for the F-16 draft's generic FBW: the reciprocal high-q pitch
/// tail reduced roll/yaw damping because one scheduled gain scaled all three axes.
/// These tests pin the parent 59f10da, promoted 913a7c8 and candidate lateral
/// responses under one protocol. They are software-robustness checks of the
/// approximate fixture, not F-16 flying-qualities, structural-load or supersonic
/// validation.
/// </summary>
public sealed class F16LateralDampingTests
{
    private const double Dt = 1.0 / 120.0;
    private const double Degree = Math.PI / 180.0;
    private const double Throttle = 1.0;
    private const string AirframeKey = "f16-test-airframe.simdef";
    private const string AirKey = "standard-atmosphere.simdef";
    private static readonly Lazy<SimDefSet> Configs = new(() => ConfigBaker.VerifyDirectory(RepoConfigRoot()));

    private static readonly (double AltitudeM, double Mach)[] Sweep =
    [
        (0.0, 0.6), (0.0, 0.8), (0.0, 1.0), (0.0, 1.2), (0.0, 1.4), (0.0, 1.6), (0.0, 1.8), (0.0, 2.0),
        (3000.0, 0.6), (3000.0, 0.8), (3000.0, 1.0), (3000.0, 1.2), (3000.0, 1.4), (3000.0, 1.6),
        (3000.0, 1.8), (3000.0, 2.0),
        (9000.0, 0.6), (9000.0, 0.8), (9000.0, 1.0), (9000.0, 1.2), (9000.0, 1.4), (9000.0, 1.6),
        (9000.0, 1.8), (9000.0, 2.0),
    ];

    [Fact]
    public void RollPulseSweepRestoresParentDampingAndReducesPromotedOvershoot()
    {
        var rows = new List<(double AltitudeM, double Mach, Run Parent, Run Promoted, Run Candidate)>();
        foreach ((double altitude, double mach) in Sweep)
        {
            rows.Add((altitude, mach, Fly("parent", altitude, mach, yawDoublet: false),
                Fly("promoted", altitude, mach, yawDoublet: false), Fly("candidate", altitude, mach, yawDoublet: false)));
        }

        WriteCsv("f16-lateral-baselines-roll.csv", "roll", rows);
        int gatedHighQ = 0;
        int materiallyReduced = 0;
        foreach ((double altitude, double mach, Run parent, Run promoted, Run candidate) in rows)
        {
            string label = $"roll {altitude:F0} m M{mach:F1}";
            AssertFinite(label, parent);
            AssertFinite(label, promoted);
            AssertFinite(label, candidate);

            // The promoted regression must be present in this protocol, and the
            // candidate must recover the parent peak rate rather than slow the roll.
            Assert.True(candidate.PeakRollRate <= parent.PeakRollRate * 1.05,
                $"{label}: candidate peak roll {candidate.PeakRollRate:F2} dps > 1.05 * parent {parent.PeakRollRate:F2} dps");
            Assert.True(candidate.PeakRollRate >= parent.PeakRollRate * 0.85,
                $"{label}: candidate peak roll {candidate.PeakRollRate:F2} dps is suspiciously below parent {parent.PeakRollRate:F2} dps");
            Assert.True(candidate.FinalAbsRollRate <= 1.0,
                $"{label}: candidate final roll rate {candidate.FinalAbsRollRate:F2} dps");
            Assert.True(candidate.FinalAbsYawRate <= 2.0,
                $"{label}: candidate final yaw rate {candidate.FinalAbsYawRate:F2} dps");
            Assert.True(candidate.FinalAbsBeta <= 0.5,
                $"{label}: candidate final sideslip {candidate.FinalAbsBeta:F3} deg");

            if (parent.InitialQKPa <= 50.0)
            {
                continue;
            }

            gatedHighQ++;
            Assert.True(promoted.PeakRollRate > parent.PeakRollRate * 1.04,
                $"{label}: promoted peak roll {promoted.PeakRollRate:F2} dps should exceed parent {parent.PeakRollRate:F2} dps at q={parent.InitialQKPa:F1} kPa");
            Assert.True(candidate.PeakRollRate < promoted.PeakRollRate,
                $"{label}: candidate peak roll {candidate.PeakRollRate:F2} dps did not improve on promoted {promoted.PeakRollRate:F2} dps");
            if (parent.InitialQKPa >= 65.0)
            {
                Assert.True(candidate.PeakRollRate <= promoted.PeakRollRate * 0.90,
                    $"{label}: candidate peak roll {candidate.PeakRollRate:F2} dps is not at least 10% below promoted {promoted.PeakRollRate:F2} dps");
                materiallyReduced++;
            }

            // Release decay: time for |p| to fall below 5% of its own peak and stay
            // there, plus the residual one second after release. High-q loops should
            // decay at least as quickly as the parent (small timing tolerance).
            Assert.True(candidate.RollT5S <= parent.RollT5S + 0.02,
                $"{label}: candidate roll t5 {candidate.RollT5S:F3} s exceeds parent {parent.RollT5S:F3} s + 0.02 s");
            Assert.True(candidate.RollResidual1SFraction <= parent.RollResidual1SFraction + 0.0005,
                $"{label}: candidate one-second roll residual {candidate.RollResidual1SFraction:F4} exceeds parent {parent.RollResidual1SFraction:F4} + 0.0005");
            Assert.True(candidate.FinalAbsRollRate <= 0.5,
                $"{label}: high-q candidate final roll rate {candidate.FinalAbsRollRate:F2} dps");
            Assert.True(candidate.FinalAbsYawRate <= 1.0,
                $"{label}: high-q candidate final yaw rate {candidate.FinalAbsYawRate:F2} dps");
            Assert.True(candidate.FinalAbsBeta <= 0.15,
                $"{label}: high-q candidate final sideslip {candidate.FinalAbsBeta:F3} deg");
        }

        Assert.Equal(14, gatedHighQ);
        Assert.Equal(13, materiallyReduced);
        Assert.Equal(24, rows.Count);
        Assert.Contains(rows, r => r.AltitudeM == 0.0 && r.Mach == 1.0);
        Assert.Contains(rows, r => r.AltitudeM == 0.0 && r.Mach == 1.2);
        Assert.Contains(rows, r => r.AltitudeM == 0.0 && r.Mach == 1.6);
        Assert.Contains(rows, r => r.AltitudeM == 0.0 && r.Mach == 2.0);
        Assert.Contains(rows, r => r.AltitudeM == 3000.0 && r.Mach == 1.6);
    }

    [Fact]
    public void YawDoubletSweepRestoresParentSideslipDampingAndReducesPromotedCoupledRoll()
    {
        var rows = new List<(double AltitudeM, double Mach, Run Parent, Run Promoted, Run Candidate)>();
        foreach ((double altitude, double mach) in Sweep)
        {
            rows.Add((altitude, mach, Fly("parent", altitude, mach, yawDoublet: true),
                Fly("promoted", altitude, mach, yawDoublet: true), Fly("candidate", altitude, mach, yawDoublet: true)));
        }

        WriteCsv("f16-lateral-baselines-yaw.csv", "yaw", rows);
        int gatedHighQ = 0;
        int materiallyReduced = 0;
        foreach ((double altitude, double mach, Run parent, Run promoted, Run candidate) in rows)
        {
            string label = $"yaw {altitude:F0} m M{mach:F1}";
            AssertFinite(label, parent);
            AssertFinite(label, promoted);
            AssertFinite(label, candidate);

            Assert.True(candidate.PeakAbsBeta <= parent.PeakAbsBeta * 1.05,
                $"{label}: candidate peak sideslip {candidate.PeakAbsBeta:F3} deg > 1.05 * parent {parent.PeakAbsBeta:F3} deg");
            Assert.True(candidate.PeakAbsBeta >= parent.PeakAbsBeta * 0.85,
                $"{label}: candidate peak sideslip {candidate.PeakAbsBeta:F3} deg is suspiciously below parent {parent.PeakAbsBeta:F3} deg");
            Assert.True(candidate.MaxAbsRollRate <= parent.MaxAbsRollRate * 1.05,
                $"{label}: candidate coupled roll {candidate.MaxAbsRollRate:F2} dps > 1.05 * parent {parent.MaxAbsRollRate:F2} dps");
            Assert.True(candidate.FinalAbsRollRate <= 1.0,
                $"{label}: candidate final roll rate {candidate.FinalAbsRollRate:F2} dps");
            Assert.True(candidate.FinalAbsYawRate <= 0.5,
                $"{label}: candidate final yaw rate {candidate.FinalAbsYawRate:F2} dps");
            Assert.True(candidate.FinalAbsBeta <= 0.1,
                $"{label}: candidate final sideslip {candidate.FinalAbsBeta:F3} deg");

            if (parent.InitialQKPa <= 50.0)
            {
                continue;
            }

            gatedHighQ++;
            Assert.True(promoted.PeakAbsBeta > parent.PeakAbsBeta * 1.03,
                $"{label}: promoted sideslip {promoted.PeakAbsBeta:F3} deg should exceed parent {parent.PeakAbsBeta:F3} deg at q={parent.InitialQKPa:F1} kPa");
            Assert.True(promoted.MaxAbsRollRate > parent.MaxAbsRollRate * 1.05,
                $"{label}: promoted coupled roll {promoted.MaxAbsRollRate:F2} dps should exceed parent {parent.MaxAbsRollRate:F2} dps at q={parent.InitialQKPa:F1} kPa");
            Assert.True(candidate.PeakAbsBeta < promoted.PeakAbsBeta,
                $"{label}: candidate sideslip {candidate.PeakAbsBeta:F3} deg did not improve on promoted {promoted.PeakAbsBeta:F3} deg");
            Assert.True(candidate.MaxAbsRollRate < promoted.MaxAbsRollRate,
                $"{label}: candidate coupled roll {candidate.MaxAbsRollRate:F2} dps did not improve on promoted {promoted.MaxAbsRollRate:F2} dps");
            if (parent.InitialQKPa >= 65.0)
            {
                Assert.True(candidate.PeakAbsBeta <= promoted.PeakAbsBeta * 0.90,
                    $"{label}: candidate sideslip {candidate.PeakAbsBeta:F3} deg is not at least 10% below promoted {promoted.PeakAbsBeta:F3} deg");
                Assert.True(candidate.MaxAbsRollRate <= promoted.MaxAbsRollRate * 0.90,
                    $"{label}: candidate coupled roll {candidate.MaxAbsRollRate:F2} dps is not at least 10% below promoted {promoted.MaxAbsRollRate:F2} dps");
                materiallyReduced++;
            }

            Assert.True(candidate.YawT5S <= parent.YawT5S + 0.02,
                $"{label}: candidate yaw-rate t5 {candidate.YawT5S:F3} s exceeds parent {parent.YawT5S:F3} s + 0.02 s");
            Assert.True(candidate.BetaT5S <= parent.BetaT5S + 0.02,
                $"{label}: candidate sideslip t5 {candidate.BetaT5S:F3} s exceeds parent {parent.BetaT5S:F3} s + 0.02 s");
            Assert.True(candidate.FinalAbsRollRate <= 0.5,
                $"{label}: high-q candidate final roll rate {candidate.FinalAbsRollRate:F2} dps");
            Assert.True(candidate.FinalAbsYawRate <= 0.25,
                $"{label}: high-q candidate final yaw rate {candidate.FinalAbsYawRate:F2} dps");
        }

        Assert.Equal(14, gatedHighQ);
        Assert.Equal(13, materiallyReduced);
        Assert.Equal(24, rows.Count);
        Assert.Contains(rows, r => r.AltitudeM == 0.0 && r.Mach == 1.0);
        Assert.Contains(rows, r => r.AltitudeM == 0.0 && r.Mach == 1.2);
        Assert.Contains(rows, r => r.AltitudeM == 0.0 && r.Mach == 1.6);
        Assert.Contains(rows, r => r.AltitudeM == 0.0 && r.Mach == 2.0);
        Assert.Contains(rows, r => r.AltitudeM == 3000.0 && r.Mach == 1.6);
        Assert.Contains(rows, r => r.AltitudeM == 9000.0 && r.Mach == 1.6);
    }

    // With zero sideslip and no roll/yaw stick, pitch and lateral motion should
    // decouple. The candidate's pitch tail and pitch arithmetic are untouched;
    // existing F16HighQScheduleTests cover the same candidate under the standard
    // atmosphere with its 5 m/s crosswind above 2 km. The multibody integrator
    // still leaks roundoff-level lateral rates into a nominal pure-pitch run, so
    // the lateral schedule can perturb those tiny rates. Bound that numerical
    // difference and check the pitch response specifically rather than claiming
    // a bit-identical trajectory.
    [Theory]
    [InlineData(0.0, 1.6, "full_up")]
    [InlineData(0.0, 2.0, "full_up")]
    [InlineData(3000.0, 2.0, "full_up")]
    [InlineData(0.0, 1.2, "reversal")]
    public void PurePitchResponseIsNumericallyUnchangedFromPromotedSchedule(double altitude, double mach, string protocol)
    {
        SimWorld promoted = CreateSymmetricWorld("promoted", altitude, mach);
        SimWorld candidate = CreateSymmetricWorld("candidate", altitude, mach);
        var flagsPromoted = AeroRanges.None;
        var flagsCandidate = AeroRanges.None;
        double maxLateralRateDiff = 0;
        double maxPitchRateDiff = 0;
        double maxVelocityDiff = 0;
        double maxPositionDiff = 0;
        double maxAttitudeDiff = 0;
        double maxPitchControlDiff = 0;
        for (int tick = 1; tick <= 2400; tick++)
        {
            PlayerInput input = protocol == "reversal"
                ? new PlayerInput { ThrottleLin = Throttle, PitchLin = tick <= 120 ? -1.0 : 1.0 }
                : new PlayerInput { ThrottleLin = Throttle, PitchLin = 1.0 };
            SimWorld.AdvanceSteps(ref promoted, in input, 1, Dt);
            SimWorld.AdvanceSteps(ref candidate, in input, 1, Dt);
            flagsPromoted |= promoted.LastAerodynamicRanges;
            flagsCandidate |= candidate.LastAerodynamicRanges;
            FlightState p = promoted.AirframeState;
            FlightState c = candidate.AirframeState;
            maxLateralRateDiff = Math.Max(maxLateralRateDiff,
                Math.Max(Math.Abs(p.BodyRatesRadps.X - c.BodyRatesRadps.X), Math.Abs(p.BodyRatesRadps.Z - c.BodyRatesRadps.Z)));
            maxPitchRateDiff = Math.Max(maxPitchRateDiff, Math.Abs(p.BodyRatesRadps.Y - c.BodyRatesRadps.Y));
            maxVelocityDiff = Math.Max(maxVelocityDiff, Math.Abs(p.VelocityMps.Z - c.VelocityMps.Z));
            maxPositionDiff = Math.Max(maxPositionDiff, Math.Abs(p.PositionM.Z - c.PositionM.Z));
            maxAttitudeDiff = Math.Max(maxAttitudeDiff,
                Math.Max(Math.Abs(p.BodyToWorld.W - c.BodyToWorld.W), Math.Abs(p.BodyToWorld.X - c.BodyToWorld.X)));
            maxPitchControlDiff = Math.Max(maxPitchControlDiff, Math.Abs(p.Control.PitchLin - c.Control.PitchLin));
        }

        Assert.Equal(AeroRanges.None, flagsPromoted);
        Assert.Equal(flagsPromoted, flagsCandidate);
        Assert.True(maxLateralRateDiff < 2e-3 && maxPitchRateDiff < 1e-5 && maxVelocityDiff < 1e-3 &&
            maxPositionDiff < 1e-3 && maxAttitudeDiff < 1e-3 && maxPitchControlDiff < 1e-6,
            $"max diffs: lateralRate={maxLateralRateDiff:E3} rad/s pitchRate={maxPitchRateDiff:E3} rad/s " +
            $"verticalVelocity={maxVelocityDiff:E3} m/s altitude={maxPositionDiff:E3} m " +
            $"attitude={maxAttitudeDiff:E3} pitchCommand={maxPitchControlDiff:E3}");
    }

    private static Run Fly(string variant, double altitude, double targetMach, bool yawDoublet)
    {
        AirframeDefinition aircraft = Variant(variant);
        AtmosphereService atmosphere = Configs.Value.Atmospheres[AirKey];
        AtmosphereSample sample = atmosphere.Sample(new Vec3d(0, 0, altitude), 0);
        double speed = targetMach * sample.SpeedOfSoundMps;
        var initial = new FlightState(new Vec3d(0, 0, altitude), new Vec3d(0, speed, 0),
            FrameRotation.BodyToWorld(0, 0, 0), default);
        var setup = new FlightSetup(aircraft, atmosphere, AirframeKey, AirKey);
        var world = new SimWorld(Dt, 1, 4, 4, 0, setup, initial);
        var rows = new List<Row>(961);
        AeroRanges flags = AeroRanges.None;
        for (int tick = 0; tick <= 960; tick++)
        {
            FlightState state = world.AirframeState;
            AtmosphereSample air = atmosphere.Sample(state.PositionM, tick * Dt);
            var relativeWorld = new Vec3d(state.VelocityMps.X - air.WindMps.X, state.VelocityMps.Y - air.WindMps.Y,
                state.VelocityMps.Z - air.WindMps.Z);
            Vec3d flow = FrameRotation.Rotate(FrameRotation.Inverse(state.BodyToWorld), relativeWorld);
            double airspeed = Math.Sqrt((flow.X * flow.X) + (flow.Y * flow.Y) + (flow.Z * flow.Z));
            Vec3d right = FrameRotation.Rotate(state.BodyToWorld, new Vec3d(0, 1, 0));
            Vec3d rates = state.BodyRatesRadps;
            rows.Add(new Row(
                Math.Atan2(flow.Z, flow.X) / Degree,
                Math.Asin(Math.Clamp(flow.Y / airspeed, -1.0, 1.0)) / Degree,
                Math.Atan2(-right.Z, right.X) / Degree,
                rates.X / Degree,
                rates.Y / Degree,
                rates.Z / Degree,
                state.Control.LoadFactorLin,
                0.5 * air.DensityKgM3 * airspeed * airspeed));
            if (tick < 960)
            {
                PlayerInput input = new()
                {
                    ThrottleLin = Throttle,
                    RollLin = !yawDoublet && tick is >= 120 and < 180 ? 1.0 : 0.0,
                    YawLin = yawDoublet ? (tick is >= 120 and < 180 ? 0.6 : tick is >= 180 and < 240 ? -0.6 : 0.0) : 0.0,
                };
                SimWorld.AdvanceSteps(ref world, in input, 1, Dt);
                flags |= world.LastAerodynamicRanges;
            }
        }

        double initialQPa = 0.5 * sample.DensityKgM3 * speed * speed;
        return new Run(rows, flags, initialQPa / 1000.0);
    }

    private static SimWorld CreateSymmetricWorld(string variant, double altitude, double targetMach)
    {
        AirframeDefinition aircraft = Variant(variant);
        AtmosphereService atmosphere = Configs.Value.Atmospheres[AirKey];
        AtmosphereSample sample = atmosphere.Sample(new Vec3d(0, 0, altitude), 0);
        double speed = targetMach * sample.SpeedOfSoundMps;
        // Set the world velocity to the local wind plus a body-forward airspeed so
        // initial sideslip is exactly zero even in the wind-shear layer above 2 km.
        var velocity = new Vec3d(sample.WindMps.X, speed + sample.WindMps.Y, sample.WindMps.Z);
        var initial = new FlightState(new Vec3d(0, 0, altitude), velocity, FrameRotation.BodyToWorld(0, 0, 0), default);
        var setup = new FlightSetup(aircraft, atmosphere, AirframeKey, AirKey);
        return new SimWorld(Dt, 1, 4, 4, 0, setup, initial);
    }

    private static AirframeDefinition Variant(string variant)
    {
        AirframeDefinition aircraft = Configs.Value.Airframes[AirframeKey];
        ControlSystem control = aircraft.Control!;
        Assert.True(control.HasLateralGainSchedule);
        switch (variant)
        {
            case "candidate":
                return aircraft;
            case "parent":
                var parent = new ControlSystem(control.Mode, control.SlewRadPerS, control.DampingS,
                    [control.GainSchedule[0], control.GainSchedule[1]], control.LoadFactor, control.Alpha);
                Assert.False(parent.HasLateralGainSchedule);
                return new AirframeDefinition(aircraft.MassKg, aircraft.InertiaKgM2, aircraft.MaximumThrustN,
                    aircraft.Aerodynamics!, aircraft.ThrustLagS, aircraft.Fuel, parent, aircraft.ThrustTable,
                    aircraft.ProductXzKgM2, aircraft.FullProductXzKgM2);
            case "promoted":
                var promoted = new ControlSystem(control.Mode, control.SlewRadPerS, control.DampingS,
                    control.GainSchedule, control.LoadFactor, control.Alpha);
                Assert.False(promoted.HasLateralGainSchedule);
                return new AirframeDefinition(aircraft.MassKg, aircraft.InertiaKgM2, aircraft.MaximumThrustN,
                    aircraft.Aerodynamics!, aircraft.ThrustLagS, aircraft.Fuel, promoted, aircraft.ThrustTable,
                    aircraft.ProductXzKgM2, aircraft.FullProductXzKgM2);
            default:
                throw new ArgumentOutOfRangeException(nameof(variant));
        }
    }

    private static void AssertFinite(string label, Run run)
    {
        Assert.Equal(AeroRanges.None, run.Flags);
        Assert.All(run.Rows, row => Assert.True(
            double.IsFinite(row.AlphaDeg) && double.IsFinite(row.BetaDeg) && double.IsFinite(row.RollAngleDeg) &&
            double.IsFinite(row.RollRateDps) && double.IsFinite(row.PitchRateDps) && double.IsFinite(row.YawRateDps) &&
            double.IsFinite(row.G) && double.IsFinite(row.QPa),
            $"{label}: non-finite sampled state"));
    }

    private static void WriteCsv(string fileName, string protocol,
        List<(double AltitudeM, double Mach, Run Parent, Run Promoted, Run Candidate)> rows)
    {
        string testBin = Path.GetDirectoryName(typeof(F16LateralDampingTests).Assembly.Location)!;
        string directory = Path.Combine(testBin, "artifacts", "f16-test-tmp");
        Directory.CreateDirectory(directory);
        var csv = new StringBuilder(
            "protocol,variant,altitude_m,target_mach,initial_q_kPa,min_g,max_g,peak_roll_rate_dps,peak_abs_roll_rate_dps," +
            "final_abs_roll_rate_dps,peak_abs_beta_deg,final_abs_beta_deg,peak_abs_yaw_rate_dps,final_abs_yaw_rate_dps," +
            "max_abs_bank_deg,final_roll_angle_deg,roll_t5_s,roll_residual_1s_fraction,yaw_t5_s,beta_t5_s,flags\n");
        foreach ((double altitude, double mach, Run parent, Run promoted, Run candidate) in rows)
        {
            foreach ((string variant, Run run) in new[] { ("parent", parent), ("promoted", promoted), ("candidate", candidate) })
            {
                string rollT5 = protocol == "roll" ? run.RollT5S.ToString("F3", CultureInfo.InvariantCulture) : "";
                string rollResidual = protocol == "roll"
                    ? run.RollResidual1SFraction.ToString("F4", CultureInfo.InvariantCulture) : "";
                string yawT5 = protocol == "yaw" ? run.YawT5S.ToString("F3", CultureInfo.InvariantCulture) : "";
                string betaT5 = protocol == "yaw" ? run.BetaT5S.ToString("F3", CultureInfo.InvariantCulture) : "";
                csv.AppendLine(string.Create(CultureInfo.InvariantCulture,
                    $"{protocol},{variant},{altitude:F0},{mach:F1},{run.InitialQKPa:F3},{run.MinG:F4},{run.MaxG:F4}," +
                    $"{run.PeakRollRate:F2},{run.MaxAbsRollRate:F2},{run.FinalAbsRollRate:F2},{run.PeakAbsBeta:F3}," +
                    $"{run.FinalAbsBeta:F3},{run.PeakAbsYawRate:F2},{run.FinalAbsYawRate:F2},{run.MaxAbsBank:F3}," +
                    $"{run.FinalRollAngle:F3},{rollT5},{rollResidual},{yawT5},{betaT5},{run.Flags}"));
            }
        }

        File.WriteAllText(Path.Combine(directory, fileName), csv.ToString());
    }

    private static string RepoConfigRoot()
    {
        foreach (string start in new[] { AppContext.BaseDirectory, Directory.GetCurrentDirectory() })
        {
            for (DirectoryInfo? directory = new(start); directory is not null; directory = directory.Parent)
            {
                string candidate = Path.Combine(directory.FullName, "configs");
                if (File.Exists(Path.Combine(candidate, "radars", "an-apg-66.yaml")) &&
                    File.Exists(Path.Combine(candidate, "reference", "README.md")))
                {
                    return candidate;
                }
            }
        }

        throw new InvalidOperationException("Could not locate repository configs directory.");
    }

    private sealed record Run(List<Row> Rows, AeroRanges Flags, double InitialQKPa)
    {
        public double MinG => Rows.Skip(1).Min(r => r.G);
        public double MaxG => Rows.Skip(1).Max(r => r.G);
        public double PeakRollRate => Rows.Skip(1).Max(r => r.RollRateDps);
        public double MaxAbsRollRate => Rows.Skip(1).Max(r => Math.Abs(r.RollRateDps));
        public double FinalAbsRollRate => Math.Abs(Rows[^1].RollRateDps);
        public double PeakAbsBeta => Rows.Skip(1).Max(r => Math.Abs(r.BetaDeg));
        public double FinalAbsBeta => Math.Abs(Rows[^1].BetaDeg);
        public double FinalRollAngle => Rows[^1].RollAngleDeg;
        public double PeakAbsYawRate => Rows.Skip(1).Max(r => Math.Abs(r.YawRateDps));
        public double FinalAbsYawRate => Math.Abs(Rows[^1].YawRateDps);
        public double MaxAbsBank => Rows.Skip(1).Max(r => Math.Abs(r.RollAngleDeg));
        public double RollT5S => ExitTime(Rows, r => Math.Abs(r.RollRateDps), 0.05 * MaxAbsRollRate, 180);
        public double RollResidual1SFraction => Math.Abs(Rows[300].RollRateDps) / MaxAbsRollRate;
        public double YawT5S => ExitTime(Rows, r => Math.Abs(r.YawRateDps), 0.05 * PeakAbsYawRate, 240);
        public double BetaT5S => ExitTime(Rows, r => Math.Abs(r.BetaDeg), 0.05 * PeakAbsBeta, 240);

        private static double ExitTime(List<Row> rows, Func<Row, double> select, double threshold, int fromTick)
        {
            int lastAbove = fromTick - 1;
            for (int tick = fromTick; tick < rows.Count; tick++)
            {
                if (select(rows[tick]) >= threshold)
                {
                    lastAbove = tick;
                }
            }

            return (lastAbove + 1 - fromTick) * Dt;
        }
    }

    private readonly record struct Row(double AlphaDeg, double BetaDeg, double RollAngleDeg, double RollRateDps,
        double PitchRateDps, double YawRateDps, double G, double QPa);
}
