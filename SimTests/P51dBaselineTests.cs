using System;
using System.Collections.Generic;
using System.IO;
using SimCli;
using SimCore;
using Xunit;

namespace SimTests;

// Freezes what the shared solver computes for the provisional P-51D draft, frozen 2026-12-14. These are model outputs,
// not historical targets; calibration/p51d/TARGETS.md compares them. A failure means solver behavior or the draft moved.
public sealed class P51dBaselineTests
{
    private const double Knot = 0.514444;
    private const double MilePerHour = 0.44704;

    private static readonly AirframeDefinition Aircraft = Load();

    [Theory]
    [InlineData(0, 4400, 169.7)]
    [InlineData(1524, 4391, 177.8)]
    [InlineData(3048, 4382, 187.4)]
    [InlineData(4572, 4373, 186.9)]
    [InlineData(6096, 4364, 193.1)]
    [InlineData(7620, 4354, 200.1)]
    [InlineData(7925, 4350, 201.1)]
    [InlineData(9144, 4341, 196.1)]
    [InlineData(10668, 4323, 183.4)]
    public void LevelSpeedIsUnchanged(double altitudeM, double massKg, double tasMps) =>
        Assert.Equal(tasMps, Solver(massKg).MaximumLevelSpeed(altitudeM)!.Value.SpeedMps, 0.1);

    [Theory]
    [InlineData(0, 4427, 165.0, 18.4)]
    [InlineData(1463, 4416, 165.0, 18.3)]
    [InlineData(3048, 4404, 165.0, 15.1)]
    [InlineData(4572, 4392, 159.5, 12.0)]
    [InlineData(4877, 4391, 158.5, 17.3)]
    [InlineData(5791, 4383, 158.0, 16.3)]
    [InlineData(6096, 4382, 158.0, 15.6)]
    [InlineData(7620, 4368, 156.5, 12.2)]
    [InlineData(9144, 4354, 151.5, 8.4)]
    [InlineData(10668, 4336, 146.5, 5.1)]
    [InlineData(12192, 4311, 141.5, 1.7)]
    [InlineData(12680, 4300, 141.5, 0.6)]
    public void ClimbAtTheReportSpeedIsUnchanged(double altitudeM, double massKg, double iasMph, double climbMps)
    {
        PerformanceSolver solver = Solver(massKg);
        double speed = solver.TasFromCas(altitudeM, iasMph * MilePerHour);
        Assert.Equal(climbMps, solver.Climb(altitudeM, speed)!.Value.ClimbMps, 0.1);
    }

    [Theory]
    [InlineData(3629, 42.4)]
    [InlineData(4082, 44.9)]
    [InlineData(4536, 47.0)]
    public void StallSpeedIsUnchanged(double massKg, double casMps)
    {
        PerformanceSolver solver = Solver(massKg);
        Assert.Equal(casMps, solver.Cas(0, solver.MinimumSpeed(0)!.Value.Point.SpeedMps), 0.1);
    }

    [Fact]
    public void CeilingsAndLiftToDragAreUnchanged()
    {
        PerformanceSolver solver = Solver(4300);
        Assert.Equal(12_769, solver.Ceiling(PerformanceSolver.ServiceRateMps)!.Value, 2.0);
        Assert.Equal(13_257, solver.Ceiling(0)!.Value, 2.0);
        Assert.Equal(14.8, solver.MinimumSpeed(0)!.Value.MaximumLiftToDrag, 0.1);
    }

    [Theory]
    [InlineData(200, 1, 360, 65.8, 71.9)]
    [InlineData(220, 3, 180, 66.1, 72.9)]
    public void RollRatesAreUnchanged(double iasKt, double loadFactor, double angleDeg, double averageDegPerS,
        double peakDegPerS)
    {
        PerformanceSolver solver = Solver(4037);
        PerformanceSolver.Roll roll = solver.FlyRoll(3048, solver.TasFromCas(3048, iasKt * Knot), loadFactor,
            angleDeg * Math.PI / 180)!.Value;
        Assert.Equal(averageDegPerS, roll.AverageRadps * 180 / Math.PI, 0.2);
        Assert.Equal(peakDegPerS, roll.PeakRadps * 180 / Math.PI, 0.2);
    }

    private static PerformanceSolver Solver(double massKg) => PerformanceSolver.ForGrossMass(Aircraft, massKg);

    private static AirframeDefinition Load()
    {
        string source = File.ReadAllText(Path.Combine(AppContext.BaseDirectory, "DraftFixtures", "p51d_mustang.yaml"));
        return SimDef.Load(new Dictionary<string, ReadOnlyMemory<byte>>
        {
            ["p51d.simdef"] = ConfigBaker.Bake(source),
        }).Airframes["p51d.simdef"];
    }
}
