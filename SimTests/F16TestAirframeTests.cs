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

/// <summary>
/// Acceptance checks for the approximate F-16 subsonic test fixture under configs/.
/// These pin the sourced DAVE-ML/NESC content, the documented approximations and
/// tuned generic FBW behavior. They do not validate a production F-16 or its FLCS.
/// </summary>
public sealed class F16TestAirframeTests
{
    private const double Dt = 1.0 / 120.0;
    private const double Degree = Math.PI / 180.0;
    private const double PoundForceN = 4.4482216152605;
    private const string AirframeKey = "f16-test-airframe.simdef";
    private const string AirKey = "standard-atmosphere.simdef";
    private static readonly Lazy<SimDefSet> Configs = new(() => ConfigBaker.VerifyDirectory(RepoConfigRoot()));
    private static readonly Lazy<AirframeDefinition> Aircraft = new(() => Configs.Value.Airframes[AirframeKey]);

    [Fact]
    public void FixtureIsAnApproximateDraftBuiltFromNescMassGeometryAndLabelledEstimates()
    {
        AirframeDefinition aircraft = Aircraft.Value;
        AerodynamicTables aero = Assert.IsType<AerodynamicTables>(aircraft.Aerodynamics);
        string yaml = File.ReadAllText(Path.Combine(RepoConfigRoot(), "f16-test-airframe.yaml"));

        Assert.Equal(9300.0, aircraft.MassKg);
        Assert.Equal(new Vec3d(12874.8, 75673.6, 85552.1), aircraft.InertiaKgM2);
        Assert.Equal(27.870912, aero.Reference.AreaM2);
        Assert.Equal(9.144, aero.Reference.SpanM);
        Assert.Equal(3.450336, aero.Reference.ChordM);
        Assert.Equal(20.0 * Degree, aero.Limits.RollRad, 12);
        Assert.Equal(24.0 * Degree, aero.Limits.PitchRad, 12);
        Assert.Equal(30.0 * Degree, aero.Limits.YawRad, 12);
        Assert.Equal(-10.0 * Degree, aero.Alpha.MinimumRad, 12);
        Assert.Equal(30.0 * Degree, aero.Alpha.MaximumRad, 12);
        Assert.Equal(-30.0 * Degree, aero.Beta.MinimumRad, 12);
        Assert.Equal(30.0 * Degree, aero.Beta.MaximumRad, 12);
        Assert.Null(aircraft.Fuel);
        Assert.Equal(0.5, aircraft.ThrustLagS);

        Assert.Contains("APPROXIMATE F-16 SUBSONIC RESEARCH/TEST FIXTURE", yaml, StringComparison.Ordinal);
        Assert.Contains("status: draft", yaml, StringComparison.Ordinal);
        Assert.Contains("guessed first-order engine spool lag", yaml, StringComparison.Ordinal);
        Assert.Contains("guessed/tuned test gains", yaml, StringComparison.Ordinal);
        Assert.Contains("half-degree beta grid", yaml, StringComparison.Ordinal);
        Assert.Contains("not F-16 FLCS laws", yaml, StringComparison.Ordinal);
        // The F-16C wind-tunnel report and provisional F-16A trace samples are deliberately not inputs.
        Assert.DoesNotContain("TP3355", yaml, StringComparison.Ordinal);
        Assert.DoesNotContain("CR158922", yaml, StringComparison.Ordinal);
    }

    [Fact]
    public void PropulsionIsTheNescMaximumPowerDeckWithConsistentStaticThrustAndBilinearInterpolation()
    {
        AirframeDefinition aircraft = Aircraft.Value;
        ThrustTable table = Assert.IsType<ThrustTable>(aircraft.ThrustTable);
        double[] machs = [0.0, 0.2, 0.4, 0.6, 0.8, 1.0];
        double[] altitudes = [0.0, 3048.0, 6096.0, 9144.0, 12192.0, 15240.0];
        double[,] maximumLbf =
        {
            { 20000, 21420, 22700, 24240, 28070, 28885 },
            { 15000, 15700, 16860, 18910, 21075, 23319 },
            { 10800, 11225, 12250, 13760, 15975, 18300 },
            { 7000, 7323, 8154, 9285, 11115, 13484 },
            { 4000, 4435, 5000, 5700, 6860, 8642 },
            { 2500, 2600, 2835, 3215.3, 3950, 5057 },
        };

        Assert.Equal(20000.0 * PoundForceN, aircraft.MaximumThrustN, 6);
        Assert.Equal(machs, table.Machs.ToArray());
        Assert.Equal(altitudes, table.AltitudesM.ToArray());
        for (int row = 0; row < altitudes.Length; row++)
        {
            for (int column = 0; column < machs.Length; column++)
            {
                double actual = aircraft.MaximumThrustN * table.Evaluate(altitudes[row], machs[column]);
                Assert.Equal(maximumLbf[row, column] * PoundForceN, actual, 5);
            }
        }

        // Half-way in altitude and Mach between four knots: the bilinear result is their mean.
        double expectedMiddleLbf = (maximumLbf[2, 2] + maximumLbf[2, 3] + maximumLbf[3, 2] + maximumLbf[3, 3]) / 4.0;
        double middle = aircraft.MaximumThrustN * table.Evaluate((altitudes[2] + altitudes[3]) / 2.0, 0.5);
        Assert.Equal(expectedMiddleLbf * PoundForceN, middle, 5);
    }

    [Fact]
    public void ControlBlockIsTheDocumentedTunedGenericFbwRatherThanAnF16FlightControlLaw()
    {
        ControlSystem control = Assert.IsType<ControlSystem>(Aircraft.Value.Control);

        Assert.Equal(ControlMode.Fbw, control.Mode);
        Assert.Equal(new Vec3d(1.0472, 1.3963, 2.0944), control.SlewRadPerS);
        Assert.Equal(new Vec3d(2.4, 0.35, 1.2), control.DampingS);
        // The original two knots stay anchored. Above 50 kPa the generic law now falls as
        // 0.35 * 50000 / q to keep high-q loop gain bounded; this is not an F-16 FLCS schedule.
        (double PressurePa, double Gain)[] expectedSchedule =
        [
            (1000.0, 1.0), (50000.0, 0.35), (75000.0, 0.35 * 50000.0 / 75000.0),
            (100000.0, 0.35 * 50000.0 / 100000.0), (150000.0, 0.35 * 50000.0 / 150000.0),
            (200000.0, 0.35 * 50000.0 / 200000.0), (250000.0, 0.35 * 50000.0 / 250000.0),
            (300000.0, 0.35 * 50000.0 / 300000.0),
        ];
        Assert.Equal(expectedSchedule.Length, control.GainSchedule.Length);
        for (int index = 0; index < expectedSchedule.Length; index++)
        {
            Assert.Equal(expectedSchedule[index].PressurePa, control.GainSchedule[index].DynamicPressurePa);
            Assert.Equal(expectedSchedule[index].Gain, control.GainSchedule[index].GainMultiplierLin, 11);
        }

        // Roll/yaw damping opts into the original two-knot schedule. Above 50 kPa the
        // last knot holds at 0.35, so lateral damping no longer follows the reciprocal
        // pitch tail; the pitch tail itself above is unchanged.
        Assert.True(control.HasLateralGainSchedule);
        (double PressurePa, double Gain)[] expectedLateral = [(1000.0, 1.0), (50000.0, 0.35)];
        Assert.Equal(expectedLateral.Length, control.LateralGainSchedule.Length);
        for (int index = 0; index < expectedLateral.Length; index++)
        {
            Assert.Equal(expectedLateral[index].PressurePa, control.LateralGainSchedule[index].DynamicPressurePa);
            Assert.Equal(expectedLateral[index].Gain, control.LateralGainSchedule[index].GainMultiplierLin, 12);
        }

        Assert.Equal(0.175, control.Multiplier(100000.0), 12);
        Assert.Equal(0.35, control.LateralMultiplier(70000.0), 12);
        Assert.Equal(0.35, control.LateralMultiplier(100000.0), 12);
        Assert.Equal(0.35, control.LateralMultiplier(300000.0), 12);

        LoadFactorLaw load = Assert.IsType<LoadFactorLaw>(control.LoadFactor);
        Assert.Equal(new LoadFactorLaw(4.0, -1.0, 0.5, 0.18, 0.8), load);
        AlphaLimit alpha = Assert.IsType<AlphaLimit>(control.Alpha);
        Assert.Equal(25.0 * Degree, alpha.MaximumRad, 12);
        Assert.Equal(-8.0 * Degree, alpha.MinimumRad, 12);
        Assert.Equal(0.2, alpha.KneeLin);
        Assert.Equal(8.0, alpha.GainPerRad);
    }

    [Theory]
    [MemberData(nameof(DmlStaticChecks))]
    public void DmlSubsonicStaticCheckShotsAreReproducedIncludingTheSingleCgTransfer(
        string name, double[] input, double[] expected)
    {
        AirframeDefinition aircraft = Aircraft.Value;
        // Still atmosphere: the shipped standard atmosphere includes a wind shear layer that would add sideslip.
        var atmosphere = new AtmosphereService(0, []);
        double speed = 300.0 * 0.3048;
        double alpha = input[0] * Degree;
        double beta = input[1] * Degree;
        var bodyVelocity = new Vec3d(speed * Math.Cos(alpha) * Math.Cos(beta), speed * Math.Sin(beta),
            speed * Math.Sin(alpha) * Math.Cos(beta));
        Quatd level = FrameRotation.BodyToWorld(0, 0, 0);
        var state = new FlightState(new Vec3d(0, 0, 3000), FrameRotation.Rotate(level, bodyVelocity), level,
            new Vec3d(input[2], input[3], input[4]));
        // DAVE-ML positive surfaces use the opposite sign from the solver's positive-stick surfaces.
        var sticks = new PlayerInput
        {
            PitchLin = -input[5] / 24.0,
            RollLin = -input[6] / 20.0,
            YawLin = -input[7] / 30.0,
        };

        FlightLoads loads = FlightDynamics.Evaluate(aircraft, atmosphere, state, sticks, 0);
        AtmosphereSample air = atmosphere.Sample(state.PositionM, 0);
        var relative = new Vec3d(state.VelocityMps.X - air.WindMps.X, state.VelocityMps.Y - air.WindMps.Y,
            state.VelocityMps.Z - air.WindMps.Z);
        double pressureArea = 0.5 * air.DensityKgM3 *
            ((relative.X * relative.X) + (relative.Y * relative.Y) + (relative.Z * relative.Z)) *
            aircraft.Aerodynamics!.Reference.AreaM2;
        ReferenceGeometry geometry = aircraft.Aerodynamics.Reference;
        double[] actual =
        [
            loads.ForceBodyN.X / pressureArea,
            loads.ForceBodyN.Y / pressureArea,
            loads.ForceBodyN.Z / pressureArea,
            loads.MomentBodyNm.X / (pressureArea * geometry.SpanM),
            loads.MomentBodyNm.Y / (pressureArea * geometry.ChordM),
            loads.MomentBodyNm.Z / (pressureArea * geometry.SpanM),
        ];

        Assert.Equal(AeroRanges.None, loads.OutOfRange);
        for (int i = 0; i < actual.Length; i++)
        {
            // CZ's beta-squared term is a documented half-degree sampled approximation; the rest match the source model.
            double tolerance = i == 2 ? 3e-5 : 2e-5;
            Assert.True(Math.Abs(actual[i] - expected[i]) <= tolerance,
                string.Create(CultureInfo.InvariantCulture,
                    $"{name}: coefficient[{i}] expected {expected[i]:G12}, got {actual[i]:G12}."));
        }
    }

    [Fact]
    public void AileronTravelAtTheTwentyDegreeFixtureLimitHasTheExpectedRightRollAuthority()
    {
        AerodynamicTables aero = Aircraft.Value.Aerodynamics!;
        AeroCoefficients right = aero.Evaluate(new AeroInputs(5 * Degree, 0, 0, 20 * Degree, 0, 0.3, 0, 0, 0));
        AeroCoefficients left = aero.Evaluate(new AeroInputs(5 * Degree, 0, 0, -20 * Degree, 0, 0.3, 0, 0, 0));

        Assert.Equal(AeroRanges.None, right.OutOfRange);
        Assert.Equal(0.052, right.Cl, 6);
        Assert.Equal(0.009, right.Cn, 6);
        Assert.Equal(-0.021, right.Cy, 6);
        Assert.Equal(-right.Cy, left.Cy, 12);
        Assert.Equal(-right.Cl, left.Cl, 12);
        Assert.Equal(-right.Cn, left.Cn, 12);
    }

    [Theory]
    [InlineData(1000.0, 150.0, 0.6)]
    [InlineData(1000.0, 130.0, 0.35)]
    [InlineData(3000.0, 180.0, 0.8)]
    [InlineData(8000.0, 200.0, 0.8)]
    public void HandsOffGenericFbwSettlesToRoughlyOneGInsideTheDeclaredAerodynamicRange(
        double altitude, double speed, double throttle)
    {
        FlightTrace trace = Fly(altitude, speed, 8.0, _ => new PlayerInput { ThrottleLin = throttle });
        FlightSample last = trace.Samples[^1];

        AssertFiniteInsideRanges(trace);
        Assert.InRange(trace.Maximum(sample => Math.Abs(sample.AlphaDeg)), 0.1, 10.0);
        Assert.InRange(trace.Maximum(sample => Math.Abs(sample.BetaDeg)), 0.1, 5.0);
        Assert.InRange(last.AltitudeM, altitude - 40.0, altitude + 10.0);
        Assert.True(last.SpeedMps > speed, "Positive throttle should accelerate the initially slow level test point.");
        Assert.InRange(last.SpeedMps, 0.0, 300.0);
        Assert.InRange(last.LoadFactor, 0.97, 1.03);
        Assert.InRange(Math.Abs(last.PitchRateDps), 0.0, 0.5);
        Assert.InRange(Math.Abs(last.RollRateDps), 0.0, 0.5);
        Assert.InRange(Math.Abs(last.YawRateDps), 0.0, 0.5);
    }

    [Fact]
    public void FullPullAndPushProduceBoundedLoadFactorAndRecoverToTrim()
    {
        const double altitude = 3000.0;
        const double speed = 200.0;
        FlightTrace pull = Fly(altitude, speed, 8.0, tick =>
            new PlayerInput { ThrottleLin = 1.0, PitchLin = tick is >= 120 and < 180 ? 1.0 : 0.0 });
        FlightTrace push = Fly(altitude, speed, 8.0, tick =>
            new PlayerInput { ThrottleLin = 0.8, PitchLin = tick is >= 120 and < 150 ? -1.0 : 0.0 });

        AssertFiniteInsideRanges(pull);
        // The generic law's 4 g soft ceiling shapes the command; the plant transient overshoots it briefly.
        Assert.InRange(pull.Maximum(sample => sample.LoadFactor), 3.0, 4.3);
        Assert.InRange(pull.Maximum(sample => sample.PitchRateDps), 10.0, 25.0);
        Assert.InRange(pull.Maximum(sample => sample.PitchLin), 0.2, 1.0);
        Assert.InRange(pull.Minimum(sample => sample.AlphaDeg), -10.0, 0.0);
        Assert.InRange(pull.Maximum(sample => sample.AlphaDeg), 4.0, 20.0);
        Assert.InRange(pull.Samples[^1].LoadFactor, 0.97, 1.03);
        Assert.InRange(Math.Abs(pull.Samples[^1].PitchRateDps), 0.0, 0.5);
        Assert.InRange(Math.Abs(pull.Samples[^1].PitchLin), 0.0, 0.15);

        AssertFiniteInsideRanges(push);
        // The first sample precedes the first control-law update and reports the default zero load factor.
        // A brief full nose-down push overshoots toward slight negative g before the loop recovers.
        Assert.InRange(push.Samples.Skip(1).Min(sample => sample.LoadFactor), -0.1, 0.8);
        Assert.InRange(push.Minimum(sample => sample.PitchLin), -1.0, -0.02);
        Assert.InRange(push.Minimum(sample => sample.AlphaDeg), -10.0, 0.0);
        Assert.InRange(push.Samples[^1].LoadFactor, 0.97, 1.03);
        Assert.InRange(Math.Abs(push.Samples[^1].PitchRateDps), 0.0, 0.5);
    }

    [Fact]
    public void FullRollInputGivesFastRollRateDampsWhenReleasedAndHoldsTheResultingBank()
    {
        FlightTrace trace = Fly(3000.0, 200.0, 8.0, tick =>
            new PlayerInput { ThrottleLin = 0.8, RollLin = tick is >= 120 and < 180 ? 1.0 : 0.0 });
        FlightSample last = trace.Samples[^1];

        AssertFiniteInsideRanges(trace);
        Assert.InRange(trace.Maximum(sample => sample.RollRateDps), 80.0, 250.0);
        Assert.InRange(trace.Maximum(sample => sample.RollAngleDeg), 30.0, 120.0);
        Assert.InRange(trace.Maximum(sample => sample.RollLin), 0.4, 1.0);
        Assert.InRange(trace.Maximum(sample => Math.Abs(sample.BetaDeg)), 0.1, 5.0);
        Assert.InRange(Math.Abs(last.RollRateDps), 0.0, 2.0);
        Assert.InRange(Math.Abs(last.RollLin), 0.0, 0.08);
        // Generic FBW damps rate; it is not a bank-angle hold or auto-level law.
        Assert.InRange(last.RollAngleDeg, 30.0, 120.0);
        Assert.InRange(last.LoadFactor, 0.95, 1.05);
    }

    [Fact]
    public void YawDoubletExcitesBoundedDutchRollThatDampsWithoutLosingControl()
    {
        FlightTrace trace = Fly(3000.0, 180.0, 8.0, tick =>
            new PlayerInput
            {
                ThrottleLin = 0.8,
                YawLin = tick is >= 120 and < 180 ? 0.6 : tick is >= 180 and < 240 ? -0.6 : 0.0,
            });
        FlightSample last = trace.Samples[^1];

        AssertFiniteInsideRanges(trace);
        Assert.InRange(trace.Maximum(sample => Math.Abs(sample.BetaDeg)), 3.0, 10.0);
        Assert.InRange(trace.Maximum(sample => Math.Abs(sample.YawRateDps)), 10.0, 40.0);
        Assert.InRange(trace.Maximum(sample => Math.Abs(sample.RollRateDps)), 5.0, 50.0);
        Assert.InRange(trace.Maximum(sample => Math.Abs(sample.RollAngleDeg)), 1.0, 15.0);
        Assert.InRange(Math.Abs(last.BetaDeg), 0.0, 3.0);
        Assert.InRange(Math.Abs(last.YawRateDps), 0.0, 0.5);
        Assert.InRange(Math.Abs(last.RollRateDps), 0.0, 0.5);
        Assert.InRange(last.LoadFactor, 0.95, 1.05);
    }

    [Fact]
    public void PerformanceSolverFindsTrimAndBankedTurnsInsideTheDeclaredRanges()
    {
        var solver = PerformanceSolver.ForGrossMass(Aircraft.Value, 9300.0);
        foreach (double altitude in new[] { 1000.0, 3000.0, 6000.0, 8000.0 })
        {
            foreach (double speed in new[] { 150.0, 180.0, 200.0, 230.0 })
            {
                PerformanceSolver.Point point = solver.Climb(altitude, speed)!.Value;
                Assert.Equal(AeroRanges.None, solver.OutOfRange(altitude, point));
                Assert.InRange(point.AlphaRad, -10.0 * Degree, 30.0 * Degree);
                Assert.InRange(point.PathRad, 0.0, Math.PI / 2.0);
                Assert.True(double.IsFinite(point.SpeedMps) && double.IsFinite(point.PitchLin));
                // Full-throttle NESC thrust against this low-speed drag model gives optimistic climb angles.
                // These are solver diagnostics for the test fixture, not validated F-16 climb performance.
            }
        }

        foreach ((double altitude, double speed, double load) in new[]
                 {
                     (3000.0, 180.0, 1.5), (3000.0, 180.0, 2.0), (6000.0, 200.0, 1.5),
                 })
        {
            PerformanceSolver.EnergyPoint turn = solver.Turning(altitude, speed, load)!.Value;
            Assert.Equal(AeroRanges.None, solver.OutOfRange(altitude, turn.Point));
            Assert.Equal(load, turn.LoadFactor);
            Assert.InRange(turn.Point.AlphaRad, -10.0 * Degree, 30.0 * Degree);
            Assert.InRange(turn.Point.BankRad, 1.0 * Degree, 75.0 * Degree);
            Assert.InRange(turn.Point.TurnRateRadps, 1.0 * Degree, 15.0 * Degree);
            Assert.True(double.IsFinite(turn.PsMps));
        }
    }

    public static IEnumerable<object[]> DmlStaticChecks()
    {
        // Names, solver-independent inputs (alpha deg, beta deg, p/q/r rad/s, DAVE-ML positive el/ail/rdr deg),
        // and outputs (CX,CY,CZ,Cl,Cm,Cn) from F16_aero.dml Mod K checkData. The two +/-24.1-degree aileron shots
        // are outside this fixture's declared 20-degree aileron limit and are not claimed.
        yield return new object[]
        {
            "Nominal", new double[] { 5, 0, 0, 0, 0, 0, 0, 0 },
            new double[] { -0.004, 0, -0.416, 0, -0.0466, 0 },
        };
        yield return new object[]
        {
            "Positive sideslip", new double[] { 5, 2.34, 0, 0, 0, 0, 0, 0 },
            new double[] { -0.004, -0.0468, -0.41530612733219, -0.005616, -0.04653061273322, 0.01065792 },
        };
        yield return new object[]
        {
            "Negative sideslip", new double[] { 5, -2.34, 0, 0, 0, 0, 0, 0 },
            new double[] { -0.004, 0.0468, -0.41530612733219, 0.005616, -0.04653061273322, -0.01065792 },
        };
        yield return new object[]
        {
            "Positive roll rate", new double[] { 5, 0, 3.42, 0, 0, 0, 0, 0 },
            new double[] { -0.004, 0.01881, -0.416, -0.07182, -0.0466, -0.002761764 },
        };
        yield return new object[]
        {
            "Negative roll rate", new double[] { 5, 0, -3.42, 0, 0, 0, 0, 0 },
            new double[] { -0.004, -0.01881, -0.416, 0.07182, -0.0466, 0.002761764 },
        };
        yield return new object[]
        {
            "Positive pitch rate", new double[] { 5, 0, 0, 0.98, 0, 0, 0, 0 },
            new double[] { 0.02077570666667, 0, -0.99656506666667, 0, -0.2019104, 0 },
        };
        yield return new object[]
        {
            "Negative pitch rate", new double[] { 5, 0, 0, -0.98, 0, 0, 0, 0 },
            new double[] { -0.02877570666667, 0, 0.16456506666667, 0, 0.1087104, 0 },
        };
        yield return new object[]
        {
            "Positive yaw rate", new double[] { 5, 0, 0, 0, 2.92, 0, 0, 0 },
            new double[] { -0.004, 0.139868, -0.416, 0.016498, -0.0466, -0.06163368586667 },
        };
        yield return new object[]
        {
            "Negative yaw rate", new double[] { 5, 0, 0, 0, -2.92, 0, 0, 0 },
            new double[] { -0.004, -0.139868, -0.416, -0.016498, -0.0466, 0.06163368586667 },
        };
        yield return new object[]
        {
            "Positive elevator", new double[] { 5, 0, 0, 0, 0, 12.92, 0, 0 },
            new double[] { -0.02860333333333, 0, -0.514192, 0, -0.1834792, 0 },
        };
        yield return new object[]
        {
            "Negative elevator", new double[] { 5, 0, 0, 0, 0, -12.92, 0, 0 },
            new double[] { -0.02422, 0, -0.317808, 0, 0.08481253333333, 0 },
        };
        yield return new object[]
        {
            "Positive rudder", new double[] { 5, 0, 0, 0, 0, 0, 0, 12.03 },
            new double[] { -0.004, 0.034486, -0.416, 0.005614, -0.0466, -0.01934627173333 },
        };
        yield return new object[]
        {
            "Negative rudder", new double[] { 5, 0, 0, 0, 0, 0, 0, -12.03 },
            new double[] { -0.004, -0.034486, -0.416, -0.005614, -0.0466, 0.01934627173333 },
        };
        yield return new object[]
        {
            "Skewed inputs", new double[] { 16.2, -3.24, 0.56, -0.76, -0.94, 4.567, 7.654, -2.991 },
            new double[]
            {
                // DAVE-ML's skewed shot uses xcg=0.123 MAC. Re-expressed at this fixture's 0.25 MAC CG,
                // its published reference coefficients move from Cm -0.10638585796503 to -0.01375859522101
                // and from Cn 0.01118365476765 to 0.01249448821066 by the single Cm/Cn transfer.
                0.04794994533333, 0.02735386000000, -0.72934852554344, -0.02691784012800,
                -0.01375859522101, 0.01249448821066,
            },
        };
    }

    private static void AssertFiniteInsideRanges(FlightTrace trace)
    {
        Assert.Equal(AeroRanges.None, trace.RangeFlags);
        Assert.All(trace.Samples, sample => Assert.True(
            double.IsFinite(sample.AltitudeM) && double.IsFinite(sample.SpeedMps) &&
            double.IsFinite(sample.AlphaDeg) && double.IsFinite(sample.BetaDeg) &&
            double.IsFinite(sample.RollAngleDeg) && double.IsFinite(sample.PitchAngleDeg) &&
            double.IsFinite(sample.RollRateDps) && double.IsFinite(sample.PitchRateDps) &&
            double.IsFinite(sample.YawRateDps) && double.IsFinite(sample.LoadFactor) &&
            double.IsFinite(sample.PitchLin) && double.IsFinite(sample.RollLin) && double.IsFinite(sample.YawLin),
            "Flight state and control positions must remain finite."));
        Assert.All(trace.Samples, sample =>
        {
            Assert.InRange(sample.AlphaDeg, -10.0, 30.0);
            Assert.InRange(sample.BetaDeg, -30.0, 30.0);
            Assert.InRange(sample.PitchLin, -1.0, 1.0);
            Assert.InRange(sample.RollLin, -1.0, 1.0);
            Assert.InRange(sample.YawLin, -1.0, 1.0);
        });
    }

    private static FlightTrace Fly(double altitude, double speed, double seconds, Func<int, PlayerInput> inputAt)
    {
        var initial = new FlightState(new Vec3d(0, 0, altitude), new Vec3d(0, speed, 0),
            FrameRotation.BodyToWorld(0, 0, 0), default);
        SimWorld world = SimWorld.CreateFlight(Dt, 1, 4, 4, Configs.Value, AirframeKey, AirKey, initial);
        var samples = new List<FlightSample>();
        AeroRanges flags = AeroRanges.None;
        int ticks = (int)Math.Round(seconds / Dt);
        for (int tick = 0; tick <= ticks; tick++)
        {
            FlightState state = world.AirframeState;
            Vec3d flow = FrameRotation.Rotate(FrameRotation.Inverse(state.BodyToWorld), state.VelocityMps);
            double speedMps = Math.Sqrt((flow.X * flow.X) + (flow.Y * flow.Y) + (flow.Z * flow.Z));
            Vec3d forward = FrameRotation.Rotate(state.BodyToWorld, new Vec3d(1, 0, 0));
            Vec3d right = FrameRotation.Rotate(state.BodyToWorld, new Vec3d(0, 1, 0));
            Vec3d rates = state.BodyRatesRadps;
            samples.Add(new FlightSample(
                state.PositionM.Z,
                speedMps,
                Math.Atan2(flow.Z, flow.X) / Degree,
                Math.Asin(Math.Clamp(flow.Y / speedMps, -1.0, 1.0)) / Degree,
                Math.Atan2(-right.Z, right.X) / Degree,
                Math.Asin(Math.Clamp(forward.Z, -1.0, 1.0)) / Degree,
                rates.X / Degree,
                rates.Y / Degree,
                rates.Z / Degree,
                state.Control.LoadFactorLin,
                state.Control.PitchLin,
                state.Control.RollLin,
                state.Control.YawLin));
            if (tick < ticks)
            {
                PlayerInput input = inputAt(tick);
                SimWorld.AdvanceSteps(ref world, in input, 1, Dt);
                flags |= world.LastAerodynamicRanges;
            }
        }

        return new FlightTrace(samples, flags);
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

    private sealed record FlightTrace(List<FlightSample> Samples, AeroRanges RangeFlags)
    {
        internal double Minimum(Func<FlightSample, double> select) => Samples.Min(select);
        internal double Maximum(Func<FlightSample, double> select) => Samples.Max(select);
    }

    private readonly record struct FlightSample(
        double AltitudeM,
        double SpeedMps,
        double AlphaDeg,
        double BetaDeg,
        double RollAngleDeg,
        double PitchAngleDeg,
        double RollRateDps,
        double PitchRateDps,
        double YawRateDps,
        double LoadFactor,
        double PitchLin,
        double RollLin,
        double YawLin);
}
