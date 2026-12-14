using System;
using System.Collections.Generic;
using System.IO;
using SimCli;
using SimCore;
using SimCore.Contracts;
using Xunit;

namespace SimTests;

public sealed class PerformanceSolverTests
{
    private const double Dt = 1.0 / 120;

    private static readonly string Source = File.ReadAllText(
        Path.Combine(AppContext.BaseDirectory, "FlightFixtures", "synthetic-airframe.yaml")).ReplaceLineEndings("\n");

    [Theory]
    [InlineData(false)]
    [InlineData(true)]
    public void ASolvedConditionStaysSteadyInTheSimulationTick(bool turning)
    {
        AirframeDefinition aircraft = Load(Source);
        var solver = new PerformanceSolver(aircraft, 0);
        PerformanceSolver.Point point = (turning ? solver.BestSustainedTurn(1000) : solver.MaximumLevelSpeed(1000))!.Value;
        var setup = new FlightSetup(aircraft, new AtmosphereService(0, []), "", "");
        var input = new PlayerInput
        {
            ThrottleLin = 1,
            PitchLin = point.PitchLin,
            RollLin = point.RollLin,
            YawLin = point.YawLin,
        };
        FlightState state = solver.State(1000, point);
        double start = Math.Atan2(state.VelocityMps.X, state.VelocityMps.Y);
        for (int tick = 0; tick < 120; tick++)
        {
            state = FlightDynamics.Step(setup, state, input, tick * Dt, Dt);
        }

        Vec3d v = state.VelocityMps;
        Assert.InRange(double.Hypot(v.X, v.Y), point.SpeedMps - 0.1, point.SpeedMps + 0.1);
        Assert.InRange(state.PositionM.Z, 999.5, 1000.5);
        double turned = Math.Atan2(v.X, v.Y) - start;
        Assert.InRange(turned - point.TurnRateRadps, -0.005, 0.005);
        Assert.Equal(turning, point.TurnRateRadps > 0.05);
    }

    [Fact]
    public void ResultsFollowWeightRollControlAndElevatorAuthority()
    {
        var light = new PerformanceSolver(Load(Source), 0);
        var heavy = new PerformanceSolver(Load(Source.Replace("mass_kg: 1000", "mass_kg: 1200", StringComparison.Ordinal)), 0);
        Assert.True(heavy.BestClimb(0)!.Value.ClimbMps < light.BestClimb(0)!.Value.ClimbMps);
        Assert.True(heavy.MinimumSpeed(0)!.Value.Point.SpeedMps > light.MinimumSpeed(0)!.Value.Point.SpeedMps);
        // Constant thrust never reaches a ceiling inside the search range. A lapse rate creates one.
        Assert.Null(light.Ceiling(PerformanceSolver.ServiceRateMps));
        var lapsed = new PerformanceSolver(Load(Source + "\nthrust_table:\n  mach: [0, 1]\n  rows:\n" +
            "    - { altitude_m: 0, multiplier_lin: [1, 1] }\n    - { altitude_m: 10000, multiplier_lin: [0, 0] }\n"), 0);
        Assert.InRange(lapsed.Ceiling(PerformanceSolver.ServiceRateMps)!.Value, 500, 9_000);

        AirframeDefinition aircraft = Load(Source);
        PerformanceSolver.Point level = light.MaximumLevelSpeed(0)!.Value;
        double expected = aircraft.RightWing.ControlLimitRad * level.SpeedMps / aircraft.RightWing.OffsetM.Y;
        Assert.InRange(light.RollRate(0, level)!.Value, 0.9 * expected, 1.1 * expected);

        PerformanceSolver.Stall weak = WithElevator(aircraft, 0.02).MinimumSpeed(0)!.Value;
        PerformanceSolver.Stall strong = WithElevator(aircraft, 0.6).MinimumSpeed(0)!.Value;
        Assert.True(weak.ElevatorLimited, $"{weak.Point} / {strong.Point}");
        Assert.False(strong.ElevatorLimited);
        Assert.True(weak.Trimmable!.Value.SpeedMps > strong.Trimmable!.Value.SpeedMps);
        Assert.True(weak.Point.SpeedMps < weak.Trimmable.Value.SpeedMps);
        Assert.Equal(strong.Point.SpeedMps, strong.Trimmable.Value.SpeedMps, 6);
    }

    [Fact]
    public void GrossMassUsesFuelFirstAndBallastOutsideTheTank()
    {
        AirframeDefinition aircraft = Load(Source);
        var light = PerformanceSolver.ForGrossMass(aircraft, 900);
        Assert.Equal(900, light.MassKg);
        Assert.Equal(-100, light.BallastKg(aircraft));
        Assert.Equal(0, PerformanceSolver.ForGrossMass(aircraft, 1000).BallastKg(aircraft));
        Assert.Throws<ArgumentOutOfRangeException>(() => PerformanceSolver.ForGrossMass(aircraft, 0));
    }

    [Theory]
    [InlineData(0)]
    [InlineData(4000)]
    public void CalibratedAirspeedInvertsAndEqualsTrueAirspeedAtSeaLevel(double altitudeM)
    {
        var solver = new PerformanceSolver(Load(Source), 0);
        double tas = solver.TasFromCas(altitudeM, 100);
        Assert.Equal(100, solver.Cas(altitudeM, tas), 9);
        Assert.InRange(tas, altitudeM == 0 ? 99.9 : 119, altitudeM == 0 ? 100.1 : 125);
    }

    [Fact]
    public void AerodynamicRatesOpposeRotationAboutEveryAxis()
    {
        AirframeDefinition aircraft = Load(Source);
        var atmosphere = new AtmosphereService(0, []);
        var solver = new PerformanceSolver(aircraft, 0);
        FlightState still = solver.State(0, solver.MaximumLevelSpeed(0)!.Value);
        Vec3d Moment(Vec3d rates) => FlightDynamics.Evaluate(aircraft, atmosphere,
            still with { BodyRatesRadps = rates }, default, 0).MomentBodyNm;
        Vec3d none = Moment(default);
        Assert.True(Moment(new Vec3d(0.1, 0, 0)).X < none.X);
        Assert.True(Moment(new Vec3d(0, 0.1, 0)).Y < none.Y);
        Assert.True(Moment(new Vec3d(0, 0, 0.1)).Z < none.Z);
    }

    [Fact]
    public void AFlownRollApproachesTheSteadyRollRate()
    {
        var solver = new PerformanceSolver(Load(Source), 0);
        PerformanceSolver.Point level = solver.MaximumLevelSpeed(0)!.Value;
        double steady = solver.RollRate(0, level)!.Value;
        var samples = new List<PerformanceSolver.RollSample>();
        PerformanceSolver.Roll flown = solver.FlyRoll(0, level.SpeedMps, 1, 2 * Math.PI, samples.Add)!.Value;
        Assert.InRange(flown.AverageRadps, 0.85 * steady, 1.1 * steady);
        Assert.InRange(flown.PeakRadps, flown.AverageRadps, 1.2 * steady);
        Assert.Equal(flown.TimeS, samples[^1].TimeS);
        Assert.True(samples[0].AccelerationRadps2 > 0 && samples[^1].RollMomentNm < samples[0].RollMomentNm);
        Assert.True(solver.FlyRoll(0, level.SpeedMps, 2, Math.PI) is { AverageRadps: > 0 });
        Assert.Null(solver.FlyRoll(0, level.SpeedMps, 20, Math.PI));
        Assert.Throws<ArgumentException>(() =>
            PerformanceSolver.ForGrossMass(Load(Source), 900).FlyRoll(0, level.SpeedMps, 1, Math.PI));
        Assert.Null(WithElevator(Load(Source), 0).FlyRoll(0, level.SpeedMps, 2, Math.PI));
    }

    [Theory]
    [InlineData(1)]
    [InlineData(2)]
    public void ARollStartsFromASteadyLevelLeftTurn(double loadFactor)
    {
        AirframeDefinition aircraft = Load(Source);
        var solver = new PerformanceSolver(aircraft, 0);
        (FlightState state, double pitch) = solver.RollStart(1000, 55, loadFactor)!.Value;

        Vec3d turn = FrameRotation.Rotate(state.BodyToWorld, state.BodyRatesRadps);
        Assert.Equal(0, turn.X, 9);
        Assert.Equal(0, turn.Y, 9);
        Assert.Equal(9.80665 * Math.Sqrt((loadFactor * loadFactor) - 1) / 55, turn.Z, 9);
        Assert.Equal(0, state.VelocityMps.Z, 9);
        FlightLoads loads = FlightDynamics.Evaluate(aircraft, new AtmosphereService(0, []), state,
            new PlayerInput { PitchLin = pitch }, 0);
        Assert.Equal(loadFactor, -loads.ForceBodyN.Z / (1000 * 9.80665), 6);
    }

    [Fact]
    public void CeilingsAndPathForcesAreConsistent()
    {
        var solver = new PerformanceSolver(Load(Source + "\nthrust_table:\n  mach: [0, 1]\n  rows:\n" +
            "    - { altitude_m: 0, multiplier_lin: [1, 1] }\n    - { altitude_m: 10000, multiplier_lin: [0, 0] }\n"), 0);
        Assert.True(solver.Ceiling(0)!.Value > solver.Ceiling(PerformanceSolver.ServiceRateMps)!.Value);
        PerformanceSolver.Point climb = solver.Climb(0, 45)!.Value;
        (double thrust, double drag) = solver.PathForces(0, climb);
        Assert.Equal(1800, thrust, 6);
        Assert.Equal(climb.ClimbMps, (thrust * Math.Cos(climb.AlphaRad) - drag) * climb.SpeedMps / (1000 * 9.80665), 9);
    }

    [Fact]
    public void TotalLiftInducedDragIsOptInAndCostsGlideRatio()
    {
        AirframeDefinition legacy = Load(Source);
        AirframeDefinition total = Load(Source + "\ninduced_drag_basis: total_lift\n");
        Assert.False(legacy.RightWing.TotalLiftInducedDrag);
        Assert.True(total.RightWing.TotalLiftInducedDrag);
        Assert.Equal(ConfigBaker.Bake(Source), ConfigBaker.Bake(Source + "\ninduced_drag_basis: lift_increment\n"));
        Assert.True(new PerformanceSolver(total, 0).MinimumSpeed(0)!.Value.MaximumLiftToDrag <
            new PerformanceSolver(legacy, 0).MinimumSpeed(0)!.Value.MaximumLiftToDrag);
        Assert.Throws<InvalidDataException>(() => ConfigBaker.Bake(Source + "\ninduced_drag_basis: other\n"));
    }

    private static PerformanceSolver WithElevator(AirframeDefinition aircraft, double controlLimitRad) =>
        new(new AirframeDefinition(aircraft.MassKg, aircraft.InertiaKgM2, aircraft.MaximumThrustN, aircraft.RightWing,
            aircraft.HorizontalTail with { ControlLimitRad = controlLimitRad }, aircraft.VerticalTail, aircraft.Fuselage), 0);

    [Fact]
    public void FuelLoadCoversTheWholeTankIncludingEmpty()
    {
        AirframeDefinition aircraft = Load(Source + "\nfuel:\n  capacity_kg: 200\n  maximum_flow_kg_per_s: 0.1\n" +
            "  full_inertia: { x_kg_m2: 2000, y_kg_m2: 2500, z_kg_m2: 4000 }\n  full_cg_shift_x_m: 0\n");
        var empty = new PerformanceSolver(aircraft, 0);
        var full = new PerformanceSolver(aircraft, 200);
        Assert.Equal(1000, empty.MassKg);
        Assert.Equal(1200, full.MassKg);
        Assert.Null(empty.MaximumLevelSpeed(0));
        Assert.True(full.MinimumSpeed(0)!.Value.Point.SpeedMps > empty.MinimumSpeed(0)!.Value.Point.SpeedMps);
        Assert.Throws<ArgumentOutOfRangeException>(() => new PerformanceSolver(aircraft, 201));
        Assert.Throws<ArgumentOutOfRangeException>(() => new PerformanceSolver(Load(Source), 1));
    }

    [Fact]
    public void TheStallSearchReachesTheConfiguredWingLimit()
    {
        AirframeDefinition aircraft = Load(Source);
        AeroStation wing = aircraft.RightWing with { IncidenceLimitRad = 1.05 };
        AeroStation tail = aircraft.HorizontalTail with { IncidenceLimitRad = 1.4, ControlLimitRad = 1.4 };
        PerformanceSolver.Stall stall = new PerformanceSolver(new AirframeDefinition(aircraft.MassKg, aircraft.InertiaKgM2,
            aircraft.MaximumThrustN, wing, tail, aircraft.VerticalTail, aircraft.Fuselage), 0).MinimumSpeed(0)!.Value;
        Assert.False(stall.ElevatorLimited);
        Assert.InRange(stall.Point.AlphaRad, 0.95, 1.05);
    }

    [Theory]
    [InlineData(1, true)]
    [InlineData(-1, true)]
    [InlineData(1.01, false)]
    [InlineData(-1.01, false)]
    public void TheWingIncidenceLimitBoundsBothSigns(double fractionOfLimit, bool flyable)
    {
        AirframeDefinition aircraft = Load(Source);
        var point = new PerformanceSolver.Point(60, fractionOfLimit * aircraft.RightWing.IncidenceLimitRad, 0, 0, 0, 0, 0, 0);
        Assert.Equal(flyable, new PerformanceSolver(aircraft, 0).Flyable(point));
    }

    private static AirframeDefinition Load(string yaml) =>
        SimDef.Load(new Dictionary<string, ReadOnlyMemory<byte>>
        {
            ["a.simdef"] = ConfigBaker.Bake(yaml)
        }).Airframes["a.simdef"];
}
