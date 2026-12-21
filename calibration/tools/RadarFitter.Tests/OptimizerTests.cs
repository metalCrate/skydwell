using System;
using Calibration.Optimization;
using Xunit;

namespace RadarFitter.Tests;

public sealed class OptimizerTests
{
    [Fact]
    public void Optimizer_NeverEvaluatesOutsideUnitCube_AndIsDeterministic()
    {
        OptimizerMethod[] methods = [OptimizerMethod.PatternSearch, OptimizerMethod.NelderMead, OptimizerMethod.Hybrid];
        foreach (OptimizerMethod method in methods)
        {
            var options = new OptimizerOptions { Method = method, MaxEvaluations = 70, Restarts = 2, Tolerance = 1.0e-4 };
            double[] initial = [-2.0, 3.0];
            int calls = 0;
            bool allInCube = true;
            double minSeen = double.PositiveInfinity;
            double maxSeen = double.NegativeInfinity;

            double Objective(double[] u)
            {
                calls++;
                for (int i = 0; i < u.Length; i++)
                {
                    if (!double.IsFinite(u[i]) || u[i] < 0.0 || u[i] > 1.0)
                    {
                        allInCube = false;
                    }

                    minSeen = Math.Min(minSeen, u[i]);
                    maxSeen = Math.Max(maxSeen, u[i]);
                }

                double dx = u[0] - 0.25;
                double dy = u[1] - 0.75;
                return (dx * dx) + (dy * dy);
            }

            OptimizationResult result = Optimizer.Fit(2, options, 42UL, Objective, initial);

            Assert.True(allInCube, $"{method}: objective received a point outside [0,1] (min={minSeen}, max={maxSeen})");
            Assert.InRange(calls, 1, 70);
            Assert.Equal(calls, result.EvaluationsUsed);
            Assert.Equal(2, result.BestUnit.Length);
            Assert.True(result.BestUnit[0] >= 0.0 && result.BestUnit[0] <= 1.0, $"{method}: best u0 outside cube");
            Assert.True(result.BestUnit[1] >= 0.0 && result.BestUnit[1] <= 1.0, $"{method}: best u1 outside cube");
            Assert.True(result.BestLoss < 1.0e-3, $"{method}: expected a near-zero loss on the convex quadratic, got {result.BestLoss}");
            Assert.Equal(method, result.Method);
            Assert.Equal(-2.0, initial[0], 12);
            Assert.Equal(3.0, initial[1], 12);
        }
    }

    [Fact]
    public void Optimizer_RepeatedHybridFits_AreBitIdentical()
    {
        double[] initial = [0.9, 0.1, 0.4];

        OptimizationResult Run(out int calls, out ulong trajectoryHash)
        {
            int localCalls = 0;
            ulong hash = 14695981039346656037UL;
            double Objective(double[] u)
            {
                localCalls++;
                for (int i = 0; i < u.Length; i++)
                {
                    hash ^= (ulong)BitConverter.DoubleToInt64Bits(u[i]);
                    hash *= 1099511628211UL;
                }

                double dx = u[0] - 0.2;
                double dy = u[1] - 0.8;
                double dz = u[2] - 0.35;
                return (dx * dx) + (dy * dy) + (dz * dz) + (0.02 * Math.Sin(20.0 * u[0]));
            }

            OptimizationResult result = Optimizer.Fit(
                3,
                new OptimizerOptions { Method = OptimizerMethod.Hybrid, MaxEvaluations = 90, Restarts = 2, Tolerance = 1.0e-4 },
                0xDEADBEEFCAFEF00DUL,
                Objective,
                initial);
            calls = localCalls;
            trajectoryHash = hash;
            return result;
        }

        OptimizationResult first = Run(out int firstCalls, out ulong firstHash);
        OptimizationResult second = Run(out int secondCalls, out ulong secondHash);

        Assert.Equal(firstCalls, secondCalls);
        Assert.Equal(firstHash, secondHash);
        Assert.Equal(first.EvaluationsUsed, second.EvaluationsUsed);
        Assert.Equal(first.RestartsRun, second.RestartsRun);
        Assert.Equal(BitConverter.DoubleToInt64Bits(first.BestLoss), BitConverter.DoubleToInt64Bits(second.BestLoss));
        Assert.Equal(3, first.BestUnit.Length);
        for (int i = 0; i < 3; i++)
        {
            Assert.Equal(BitConverter.DoubleToInt64Bits(first.BestUnit[i]), BitConverter.DoubleToInt64Bits(second.BestUnit[i]));
        }
    }

    [Fact]
    public void Optimizer_HardBudgetHoldsForNonFiniteObjectives()
    {
        int calls = 0;
        double AlwaysNaN(double[] u)
        {
            calls++;
            _ = u;
            return double.NaN;
        }

        OptimizationResult result = Optimizer.Fit(
            3,
            new OptimizerOptions { Method = OptimizerMethod.Hybrid, MaxEvaluations = 11, Restarts = 4, Tolerance = 1.0e-4 },
            7UL,
            AlwaysNaN,
            null);

        Assert.InRange(calls, 1, 11);
        Assert.Equal(calls, result.EvaluationsUsed);
        Assert.Equal(3, result.BestUnit.Length);
        foreach (double u in result.BestUnit)
        {
            Assert.True(double.IsFinite(u) && u >= 0.0 && u <= 1.0, "best point must stay in the unit cube even if every evaluation is invalid");
        }

        Assert.True(double.IsPositiveInfinity(result.BestLoss), "all-invalid objective should report +infinity loss");
    }
}
