using System;
using System.Collections.Generic;
using System.IO;
using SimCli;
using SimCore;
using SimCore.Contracts;
using Xunit;

namespace SimTests;

// Optional structural load-factor cap on the full-throttle turn searches. The stock synthetic airframe is
// power-limited in a turn: its instantaneous limit stays near 2-4 g, so a non-grid 1.7 g cap binds below its zero-Ps
// root at sea level and 50 m/s. A higher-thrust variant of the same fixture (same aerodynamics, 12000 N instead of
// 1800 N) is used where a non-grid 7.3 g cap or the 9 g cap itself has to bind.
public sealed class PerformanceSolverCapTests
{
    private static readonly string Source = File.ReadAllText(
        Path.Combine(AppContext.BaseDirectory, "FlightFixtures", "synthetic-airframe.yaml")).ReplaceLineEndings("\n");

    private static readonly AirframeDefinition Synthetic = Load(Source);

    private static readonly AirframeDefinition Strong = Load(Source.Replace("maximum_thrust_n: 1800",
        "maximum_thrust_n: 12000", StringComparison.Ordinal));

    private static PerformanceSolver Solver() => PerformanceSolver.ForGrossMass(Synthetic, 1000);

    private static PerformanceSolver StrongSolver() => PerformanceSolver.ForGrossMass(Strong, 1000);

    [Theory]
    [InlineData(0.0, 50.0, 1.0)]
    [InlineData(0.0, 50.0, 1.1)]
    [InlineData(0.0, 50.0, 1.5)]
    [InlineData(0.0, 50.0, 1.7)]
    [InlineData(0.0, 50.0, 2.0)]
    [InlineData(0.0, 50.0, 2.2)]
    [InlineData(1000.0, 40.0, 1.7)]
    [InlineData(1000.0, 50.0, 1.7)]
    [InlineData(4600.0, 60.0, 1.7)]
    public void CapBelowTheUncappedSustainedTurnReturnsTheCapWithPositiveExcessPower(double altitudeM,
        double speedMps, double cap)
    {
        PerformanceSolver solver = Solver();
        PerformanceSolver.EnergyPoint uncapped = solver.SustainedTurn(altitudeM, speedMps)!.Value;
        Assert.True(cap < uncapped.LoadFactor, $"Cap {cap} should bind below the uncapped sustained {uncapped.LoadFactor}.");

        PerformanceSolver.EnergyPoint instantaneous = solver.InstantaneousTurn(altitudeM, speedMps, cap)!.Value;
        PerformanceSolver.EnergyPoint sustained = solver.SustainedTurn(altitudeM, speedMps, cap)!.Value;
        PerformanceSolver.EnergyPoint trimmed = solver.Turning(altitudeM, speedMps, cap)!.Value;

        Assert.Equal(cap, instantaneous.LoadFactor);
        Assert.True(instantaneous.PsMps > 0, $"The capped instantaneous limit should have positive Ps, got {instantaneous.PsMps}.");
        Assert.Equal(instantaneous, trimmed);
        Assert.Equal(instantaneous, sustained);
        Assert.Equal(cap, sustained.LoadFactor);
        Assert.True(sustained.PsMps > 0, $"A binding cap should leave positive Ps, got {sustained.PsMps}.");
        Assert.Equal(cap, 1 / Math.Cos(sustained.Point.BankRad), 9);
    }

    [Fact]
    public void CappedInstantaneousSearchStopsAtTheCapInsteadOfSteppingPastIt()
    {
        PerformanceSolver solver = Solver();
        // Without the cap the grid trims 2.75 g here; a 2.6 g cap must return the tested 2.6 g point, not step to 2.75 g.
        PerformanceSolver.EnergyPoint legacy = solver.InstantaneousTurn(0, 50)!.Value;
        Assert.True(legacy.LoadFactor > 3.0);
        PerformanceSolver.EnergyPoint capped = solver.InstantaneousTurn(0, 50, 2.6)!.Value;
        Assert.Equal(2.6, capped.LoadFactor);
        Assert.Equal(solver.Turning(0, 50, 2.6)!.Value, capped);
        Assert.True(capped.PsMps < 0);
        Assert.NotNull(solver.Turning(0, 50, 2.75));
        // 2.9 g lies between the 2.75 g and 3.0 g grid steps and is the largest load factor the cap allows.
        PerformanceSolver.EnergyPoint nonGrid = solver.InstantaneousTurn(0, 50, 2.9)!.Value;
        Assert.Equal(2.9, nonGrid.LoadFactor);
        Assert.Equal(solver.Turning(0, 50, 2.9)!.Value, nonGrid);
    }

    [Fact]
    public void CapOfOneGReturnsWingLevelFlightWithPositiveExcessPower()
    {
        PerformanceSolver solver = Solver();
        PerformanceSolver.EnergyPoint level = solver.Turning(0, 50, 1)!.Value;
        Assert.Equal(1.0, level.LoadFactor);
        Assert.True(level.PsMps > 0);
        Assert.Equal(0.0, level.Point.TurnRateRadps, 12);
        Assert.Equal(1.0, 1 / Math.Cos(level.Point.BankRad), 12);
        Assert.Equal(level, solver.InstantaneousTurn(0, 50, 1.0));
        Assert.Equal(level, solver.SustainedTurn(0, 50, 1.0));
    }

    [Theory]
    [InlineData(0.0, 50.0)]
    [InlineData(1000.0, 50.0)]
    [InlineData(4600.0, 50.0)]
    public void OmittedAndNullCapsMatchTheLegacyTurnSearches(double altitudeM, double speedMps)
    {
        PerformanceSolver solver = Solver();
        PerformanceSolver.EnergyPoint instant = solver.InstantaneousTurn(altitudeM, speedMps)!.Value;
        Assert.Equal(instant, solver.InstantaneousTurn(altitudeM, speedMps, null));
        PerformanceSolver.EnergyPoint sustained = solver.SustainedTurn(altitudeM, speedMps)!.Value;
        Assert.Equal(sustained, solver.SustainedTurn(altitudeM, speedMps, null));
    }

    [Theory]
    [InlineData(1000.0)]
    [InlineData(4600.0)]
    public void OmittedAndNullCapsMatchTheLegacyBestSustainedTurn(double altitudeM)
    {
        PerformanceSolver solver = Solver();
        PerformanceSolver.Point legacy = solver.BestSustainedTurn(altitudeM)!.Value;
        Assert.Equal(legacy, solver.BestSustainedTurn(altitudeM, null)!.Value);
        Assert.Equal(legacy, solver.BestSustainedTurnResult(altitudeM, null)!.Value.Point);
        Assert.Equal(solver.BestSustainedTurnResult(altitudeM, null), solver.BestSustainedTurnResult(altitudeM));
    }

    [Theory]
    [InlineData(1000.0)]
    [InlineData(4600.0)]
    public void UncappedBestSustainedTurnResultWrapsTheLegacyPoint(double altitudeM)
    {
        PerformanceSolver solver = Solver();
        PerformanceSolver.Point legacy = solver.BestSustainedTurn(altitudeM)!.Value;
        PerformanceSolver.EnergyPoint wrapped = solver.BestSustainedTurnResult(altitudeM)!.Value;
        Assert.Equal(legacy, wrapped.Point);
        Assert.Equal(1 / Math.Cos(legacy.BankRad), wrapped.LoadFactor, 9);
        Assert.InRange(wrapped.LoadFactor, 1, 30);
        // A full-throttle steady turn has zero along-path excess power up to the solver tolerance.
        Assert.InRange(wrapped.PsMps, -1e-3, 1e-3);
        Assert.True(wrapped.Point.TurnRateRadps > 0);
    }

    [Theory]
    [InlineData(2.25)]
    [InlineData(2.6)]
    [InlineData(2.9)]
    [InlineData(3.0)]
    [InlineData(3.03)]
    public void CapBetweenTheZeroPowerRootAndTheInstantaneousLimitReturnsTheUncappedRoot(double cap)
    {
        PerformanceSolver solver = Solver();
        PerformanceSolver.EnergyPoint uncappedInstant = solver.InstantaneousTurn(0, 50)!.Value;
        PerformanceSolver.EnergyPoint uncappedRoot = solver.SustainedTurn(0, 50)!.Value;
        Assert.InRange(uncappedRoot.LoadFactor, 1, cap - 1e-9);
        Assert.InRange(cap, uncappedRoot.LoadFactor + 1e-9, uncappedInstant.LoadFactor - 1e-9);
        Assert.InRange(uncappedRoot.PsMps, 0, 1e-3);

        PerformanceSolver.EnergyPoint cappedInstant = solver.InstantaneousTurn(0, 50, cap)!.Value;
        Assert.Equal(cap, cappedInstant.LoadFactor);
        Assert.True(cappedInstant.PsMps < 0, $"Ps at {cap} g should be negative, got {cappedInstant.PsMps}.");

        PerformanceSolver.EnergyPoint cappedRoot = solver.SustainedTurn(0, 50, cap)!.Value;
        Assert.True(cappedRoot.PsMps >= 0, $"The root returned for cap {cap} should have non-negative Ps, got {cappedRoot.PsMps}.");
        Assert.InRange(cappedRoot.PsMps, 0, 1e-3);
        Assert.True(cappedRoot.LoadFactor < cap);
        Assert.InRange(cappedRoot.LoadFactor, uncappedRoot.LoadFactor - 1e-4, uncappedRoot.LoadFactor + 1e-4);
        Assert.Equal(uncappedRoot.LoadFactor, cappedRoot.LoadFactor, 3);
        Assert.Equal(cappedRoot.LoadFactor, 1 / Math.Cos(cappedRoot.Point.BankRad), 9);
    }

    [Theory]
    [InlineData(0.0, 50.0)]
    [InlineData(1000.0, 40.0)]
    [InlineData(4600.0, 50.0)]
    public void CapAtOrAboveTheUncappedLimitMatchesLegacy(double altitudeM, double speedMps)
    {
        PerformanceSolver solver = Solver();
        PerformanceSolver.EnergyPoint legacyInstant = solver.InstantaneousTurn(altitudeM, speedMps)!.Value;
        PerformanceSolver.EnergyPoint legacySustained = solver.SustainedTurn(altitudeM, speedMps)!.Value;
        double[] caps =
        [
            legacyInstant.LoadFactor, legacyInstant.LoadFactor + 0.0001, legacyInstant.LoadFactor + 0.05,
            legacyInstant.LoadFactor + 0.25, 5.0, 7.3, 30.0, 100.0, double.MaxValue,
        ];
        foreach (double cap in caps)
        {
            Assert.Equal(legacyInstant, solver.InstantaneousTurn(altitudeM, speedMps, cap));
            Assert.Equal(legacySustained, solver.SustainedTurn(altitudeM, speedMps, cap));
        }
    }

    [Fact]
    public void CapAboveTheThirtyGCeilingChangesNothing()
    {
        PerformanceSolver solver = Solver();
        PerformanceSolver.EnergyPoint instant = solver.InstantaneousTurn(0, 50)!.Value;
        PerformanceSolver.EnergyPoint sustained = solver.SustainedTurn(0, 50)!.Value;
        foreach (double cap in new[] { 30.0, 30.5, 35.0, 100.0, 1e6, double.MaxValue })
        {
            Assert.Equal(instant, solver.InstantaneousTurn(0, 50, cap));
            Assert.Equal(sustained, solver.SustainedTurn(0, 50, cap));
        }

        // The capped best-turn sweep uses the same effective ceiling as the point searches.
        PerformanceSolver.EnergyPoint atThirty = solver.BestSustainedTurnResult(1000, 30.0)!.Value;
        Assert.Equal(atThirty, solver.BestSustainedTurnResult(1000, 35.0)!.Value);
        Assert.Equal(atThirty, solver.BestSustainedTurnResult(1000, 1e6)!.Value);
        Assert.Equal(atThirty.Point, solver.BestSustainedTurn(1000, 35.0)!.Value);
        Assert.InRange(atThirty.LoadFactor, 1, 30.0 + 1e-9);
    }

    [Theory]
    [InlineData(1000.0)]
    [InlineData(4600.0)]
    public void CappedBestSustainedTurnRespectsTheNineGCapAndReportsAConsistentEnergyPoint(double altitudeM)
    {
        PerformanceSolver solver = Solver();
        PerformanceSolver.Point point = solver.BestSustainedTurn(altitudeM, 9.0)!.Value;
        PerformanceSolver.EnergyPoint result = solver.BestSustainedTurnResult(altitudeM, 9.0)!.Value;

        Assert.Equal(result.Point, point);
        Assert.Equal(result, solver.BestSustainedTurnResult(altitudeM, 9.0)!.Value);
        double bankLoadFactor = 1 / Math.Cos(result.Point.BankRad);
        Assert.Equal(result.LoadFactor, bankLoadFactor, 9);
        Assert.InRange(result.LoadFactor, 1, 9.0 + 1e-9);
        Assert.InRange(bankLoadFactor, 1, 9.0 + 1e-9);
        Assert.True(bankLoadFactor <= 9.0 + 1e-9);
        Assert.True(result.PsMps >= 0, $"A sustained turn needs non-negative Ps, got {result.PsMps}.");
        Assert.True(result.Point.TurnRateRadps > 0);
        // The sweep's answer is the SustainedTurn energy point at its own speed and cap.
        Assert.Equal(result, solver.SustainedTurn(altitudeM, result.Point.SpeedMps, 9.0)!.Value);
        // The stock synthetic is power-limited: the 9 g cap does not bind and the sweep beats the legacy seeds.
        PerformanceSolver.Point legacy = solver.BestSustainedTurn(altitudeM)!.Value;
        Assert.True(result.LoadFactor < 9.0);
        Assert.True(result.Point.TurnRateRadps >= legacy.TurnRateRadps,
            $"Capped sweep {result.Point.TurnRateRadps} should not lose to legacy {legacy.TurnRateRadps}.");
    }

    [Theory]
    [InlineData(1000.0)]
    [InlineData(4600.0)]
    public void NonGridCapAboveTheNaturalBestLeavesTheCappedSweepUnchanged(double altitudeM)
    {
        PerformanceSolver solver = Solver();
        PerformanceSolver.EnergyPoint nine = solver.BestSustainedTurnResult(altitudeM, 9.0)!.Value;
        Assert.True(nine.LoadFactor < 7.3);
        Assert.Equal(nine, solver.BestSustainedTurnResult(altitudeM, 7.3)!.Value);
        Assert.Equal(nine.Point, solver.BestSustainedTurn(altitudeM, 7.3)!.Value);
    }

    [Theory]
    [InlineData(7.3)]
    [InlineData(9.0)]
    public void CappedSustainedTurnIsNullWhereLevelFlightLosesEnergy(double cap)
    {
        PerformanceSolver solver = Solver();
        // 65 m/s is above the 58.8 m/s sea-level top speed, so even level flight loses energy there.
        Assert.True(solver.MaximumLevelSpeed(0)!.Value.SpeedMps < 65);
        Assert.NotNull(solver.InstantaneousTurn(0, 65, cap));
        Assert.Null(solver.SustainedTurn(0, 65));
        Assert.Null(solver.SustainedTurn(0, 65, cap));
    }

    [Fact]
    public void NonGridSevenPointThreeAndNineGCapsBindOnTheHighThrustAirframe()
    {
        PerformanceSolver solver = StrongSolver();
        PerformanceSolver.EnergyPoint uncapped = solver.SustainedTurn(0, 100)!.Value;
        Assert.True(uncapped.LoadFactor > 12.0);
        Assert.True(uncapped.PsMps > 0);

        foreach (double cap in new[] { 7.3, 9.0 })
        {
            Assert.True(cap < uncapped.LoadFactor);
            PerformanceSolver.EnergyPoint instant = solver.InstantaneousTurn(0, 100, cap)!.Value;
            PerformanceSolver.EnergyPoint sustained = solver.SustainedTurn(0, 100, cap)!.Value;
            Assert.Equal(cap, instant.LoadFactor);
            Assert.Equal(cap, sustained.LoadFactor);
            Assert.Equal(instant, sustained);
            Assert.Equal(instant, solver.Turning(0, 100, cap)!.Value);
            Assert.True(sustained.PsMps > 0, $"Cap {cap} should bind with positive Ps, got {sustained.PsMps}.");
            Assert.Equal(cap, 1 / Math.Cos(sustained.Point.BankRad), 9);
        }
    }

    [Fact]
    public void CappedBestSustainedTurnFindsTheNineGAndNonGridCornersOnTheHighThrustAirframe()
    {
        PerformanceSolver solver = StrongSolver();
        PerformanceSolver.EnergyPoint bestNine = solver.BestSustainedTurnResult(0, 9.0)!.Value;
        PerformanceSolver.EnergyPoint bestSevenThree = solver.BestSustainedTurnResult(0, 7.3)!.Value;

        Assert.Equal(bestNine.Point, solver.BestSustainedTurn(0, 9.0)!.Value);
        Assert.Equal(bestNine, solver.SustainedTurn(0, bestNine.Point.SpeedMps, 9.0)!.Value);
        Assert.InRange(bestNine.LoadFactor, 8.9, 9.0 + 1e-9);
        Assert.InRange(1 / Math.Cos(bestNine.Point.BankRad), 8.9, 9.0 + 1e-9);
        Assert.True(1 / Math.Cos(bestNine.Point.BankRad) <= 9.0 + 1e-9);
        Assert.True(bestNine.PsMps > 0);
        Assert.True(bestNine.Point.TurnRateRadps > 0);

        Assert.Equal(bestSevenThree.Point, solver.BestSustainedTurn(0, 7.3)!.Value);
        Assert.Equal(bestSevenThree, solver.SustainedTurn(0, bestSevenThree.Point.SpeedMps, 7.3)!.Value);
        Assert.Equal(7.3, bestSevenThree.LoadFactor, 9);
        Assert.Equal(7.3, 1 / Math.Cos(bestSevenThree.Point.BankRad), 9);
        Assert.True(bestSevenThree.LoadFactor <= 7.3 + 1e-9);
        Assert.True(bestSevenThree.PsMps > 0);
        Assert.True(bestSevenThree.Point.TurnRateRadps > 0);
        // At the 7.3 g point the uncapped sustained turn is still higher, so the cap is what limits it.
        Assert.True(solver.SustainedTurn(0, bestSevenThree.Point.SpeedMps)!.Value.LoadFactor > 7.3);
        Assert.True(bestNine.Point.TurnRateRadps > bestSevenThree.Point.TurnRateRadps);
    }

    [Theory]
    [InlineData(0.5)]
    [InlineData(double.NaN)]
    [InlineData(double.PositiveInfinity)]
    [InlineData(-1.0)]
    [InlineData(double.NegativeInfinity)]
    [InlineData(0.0)]
    [InlineData(0.999)]
    public void InvalidCapsAreRejectedByEveryTurnApi(double cap)
    {
        PerformanceSolver solver = Solver();
        Assert.Equal("maxLoadFactor",
            Assert.Throws<ArgumentOutOfRangeException>(() => solver.InstantaneousTurn(0, 50, cap)).ParamName);
        Assert.Equal("maxLoadFactor",
            Assert.Throws<ArgumentOutOfRangeException>(() => solver.SustainedTurn(0, 50, cap)).ParamName);
        Assert.Equal("maxLoadFactor",
            Assert.Throws<ArgumentOutOfRangeException>(() => solver.BestSustainedTurn(1000, cap)).ParamName);
        Assert.Equal("maxLoadFactor",
            Assert.Throws<ArgumentOutOfRangeException>(() => solver.BestSustainedTurnResult(1000, cap)).ParamName);
    }

    private static AirframeDefinition Load(string yaml) => SimDef.Load(new Dictionary<string, ReadOnlyMemory<byte>>
    {
        ["a.simdef"] = ConfigBaker.Bake(yaml),
    }).Airframes["a.simdef"];
}
