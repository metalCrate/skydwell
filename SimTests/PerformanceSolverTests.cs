using System;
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
        Assert.Null(light.ServiceCeiling());
        var lapsed = new PerformanceSolver(Load(Source + "\nthrust_table:\n  mach: [0, 1]\n  rows:\n" +
            "    - { altitude_m: 0, multiplier_lin: [1, 1] }\n    - { altitude_m: 10000, multiplier_lin: [0, 0] }\n"), 0);
        Assert.InRange(lapsed.ServiceCeiling()!.Value, 500, 9_000);

        AirframeDefinition aircraft = Load(Source);
        PerformanceSolver.Point level = light.MaximumLevelSpeed(0)!.Value;
        double expected = aircraft.RightWing.ControlLimitRad * level.SpeedMps / aircraft.RightWing.OffsetM.Y;
        Assert.InRange(light.RollRate(0, level)!.Value, 0.9 * expected, 1.1 * expected);

        PerformanceSolver.Stall weak = WithElevator(aircraft, 0.02).MinimumSpeed(0)!.Value;
        PerformanceSolver.Stall strong = WithElevator(aircraft, 0.6).MinimumSpeed(0)!.Value;
        Assert.True(weak.ElevatorLimited, $"{weak.Point} / {strong.Point}");
        Assert.False(strong.ElevatorLimited);
        Assert.True(weak.Point.SpeedMps > strong.Point.SpeedMps);
    }

    private static PerformanceSolver WithElevator(AirframeDefinition aircraft, double controlLimitRad) =>
        new(new AirframeDefinition(aircraft.MassKg, aircraft.InertiaKgM2, aircraft.MaximumThrustN, aircraft.RightWing,
            aircraft.HorizontalTail with { ControlLimitRad = controlLimitRad }, aircraft.VerticalTail, aircraft.Fuselage), 0);

    [Fact]
    public void FuelOutsideTheTankIsRejected() =>
        Assert.Throws<ArgumentOutOfRangeException>(() => new PerformanceSolver(Load(Source), 1));

    private static AirframeDefinition Load(string yaml) =>
        SimDef.Load(new System.Collections.Generic.Dictionary<string, ReadOnlyMemory<byte>>
        {
            ["a.simdef"] = ConfigBaker.Bake(yaml)
        }).Airframes["a.simdef"];
}
