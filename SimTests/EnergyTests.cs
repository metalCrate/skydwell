using System;
using System.Collections.Generic;
using System.IO;
using SimCli;
using SimCore;
using SimCore.Contracts;
using Xunit;

namespace SimTests;

public sealed class EnergyTests
{
    private static PerformanceSolver Solver() => PerformanceSolver.ForGrossMass(Aircraft(), 1000);

    [Fact]
    public void ExcessPowerIsZeroWherePerformanceIsSteady()
    {
        PerformanceSolver solver = Solver();
        PerformanceSolver.Point top = solver.MaximumLevelSpeed(0)!.Value;
        Assert.InRange(solver.Turning(0, top.SpeedMps, 1)!.Value.PsMps, -1e-5, 1e-5);

        PerformanceSolver.Point turn = solver.BestSustainedTurn(0)!.Value;
        PerformanceSolver.EnergyPoint held = solver.SustainedTurn(0, turn.SpeedMps)!.Value;
        Assert.InRange(held.PsMps, 0, 0.01);
        Assert.Equal(turn.TurnRateRadps, held.Point.TurnRateRadps, 3);
    }

    [Fact]
    public void ExcessPowerMatchesTheRateOfClimbInLevelFlight()
    {
        PerformanceSolver solver = Solver();
        double climb = solver.Climb(0, 40)!.Value.ClimbMps;

        // The climb solution tilts the weight out of the lift direction, so the two agree only closely.
        Assert.InRange(solver.Turning(0, 40, 1)!.Value.PsMps, 0.98 * climb, 1.02 * climb);
    }

    [Theory]
    [InlineData(2)]
    [InlineData(3)]
    public void ExcessPowerInATurnIsTheWorkRateOfAirAndThrust(double load)
    {
        PerformanceSolver solver = Solver();
        PerformanceSolver.EnergyPoint turn = solver.Turning(0, 50, load)!.Value;
        FlightState state = solver.State(0, turn.Point);
        FlightLoads loads = FlightDynamics.Evaluate(Aircraft(), new AtmosphereService(0, []), state, new PlayerInput
        {
            ThrottleLin = 1,
            PitchLin = turn.Point.PitchLin,
            RollLin = turn.Point.RollLin,
            YawLin = turn.Point.YawLin,
        }, 0);
        Vec3d force = FrameRotation.Rotate(state.BodyToWorld, loads.ForceBodyN);
        Vec3d v = state.VelocityMps;

        Assert.Equal(((force.X * v.X) + (force.Y * v.Y) + (force.Z * v.Z)) / (solver.MassKg * 9.80665), turn.PsMps, 6);
    }

    [Fact]
    public void TheInstantaneousTurnStopsAtASurfaceOrAlphaLimit()
    {
        PerformanceSolver solver = Solver();
        PerformanceSolver.EnergyPoint limit = solver.InstantaneousTurn(0, 50)!.Value;

        Assert.True(limit.LoadFactor > 2);
        Assert.Null(solver.Turning(0, 50, limit.LoadFactor + 0.01, limit.Point));
        double surface = Math.Max(Math.Abs(limit.Point.PitchLin),
            limit.Point.AlphaRad / Aircraft().MaximumAlphaRad);
        Assert.InRange(surface, 0.99, 1.0 + 1e-6);
        Assert.True(limit.PsMps < solver.SustainedTurn(0, 50)!.Value.PsMps);
    }

    [Fact]
    public void ExcessPowerFallsAsTheLoadRises()
    {
        PerformanceSolver solver = Solver();
        double previous = double.MaxValue;
        for (double load = 1; load <= 3; load += 0.5)
        {
            double power = solver.Turning(0, 50, load)!.Value.PsMps;
            Assert.True(power < previous);
            previous = power;
        }
    }

    private static AirframeDefinition Aircraft() => SimDef.Load(new Dictionary<string, ReadOnlyMemory<byte>>
    {
        ["a.simdef"] = ConfigBaker.Bake(File.ReadAllText(
            Path.Combine(AppContext.BaseDirectory, "FlightFixtures", "synthetic-airframe.yaml"))),
    }).Airframes["a.simdef"];
}
