using System;
using System.Globalization;
using System.Text;
using Calibration.Optimization;

namespace OptimizerGolden;

/// <summary>
/// Deterministic optimizer-focused golden for the G10 extraction. It drives the public
/// Optimizer.Fit surface over small analytic objectives that need no simulator, and prints
/// the exact bit patterns of every returned value plus an FNV-1a digest of the complete
/// sequence of objective inputs and returned values. The same program is compiled against
/// RadarFitter (before extraction) and Calibration.Optimization (after extraction); the two
/// stdout transcripts must be byte-identical.
/// </summary>
internal static class Program
{
    private static int Main()
    {
        var builder = new StringBuilder();
        builder.Append("OptimizerGolden v1\n");
        builder.Append("cases=15\n");

        // 1-3. Two-dimensional quadratic, all three methods, mirroring OptimizerTests settings.
        double[] start2 = [-2.0, 3.0];
        foreach (OptimizerMethod method in new[] { OptimizerMethod.PatternSearch, OptimizerMethod.NelderMead, OptimizerMethod.Hybrid })
        {
            RunCase(
                builder,
                "quadratic2-" + method,
                2,
                new OptimizerOptions { Method = method, MaxEvaluations = 70, Restarts = 2, Tolerance = 1.0e-4 },
                42UL,
                start2,
                Quadratic2);
        }

        // 4. Three-dimensional curved valley from the sample-like seed, starting inside the cube.
        RunCase(
            builder,
            "curved-valley3-hybrid",
            3,
            new OptimizerOptions { Method = OptimizerMethod.Hybrid, MaxEvaluations = 160, Restarts = 2, Tolerance = 1.0e-4 },
            123456789UL,
            [0.37, 0.61, 0.88],
            CurvedValley3);

        // 5. Five-dimensional multimodal objective, four restarts, large seed.
        RunCase(
            builder,
            "multimodal5-hybrid-restarts4",
            5,
            new OptimizerOptions { Method = OptimizerMethod.Hybrid, MaxEvaluations = 300, Restarts = 4, Tolerance = 1.0e-5 },
            0x0123456789ABCDEFUL,
            null,
            Multimodal5);

        // 6. One-dimensional objective with NaN and both infinities; +inf, -inf and NaN map to +inf.
        RunCase(
            builder,
            "nonfinite1-patternsearch",
            1,
            new OptimizerOptions { Method = OptimizerMethod.PatternSearch, MaxEvaluations = 60, Restarts = 3, Tolerance = 1.0e-2 },
            7UL,
            [0.1],
            NonFinite1);

        // 7. Four-dimensional negative-valued objective with a tiny budget: restart shares and budget edges.
        RunCase(
            builder,
            "negative4-nelder-mead-tiny-budget",
            4,
            new OptimizerOptions { Method = OptimizerMethod.NelderMead, MaxEvaluations = 37, Restarts = 1, Tolerance = 1.0e-4 },
            2024UL,
            [0.95, 0.05, 0.5, 0.33],
            Negative4);

        // 8. Hybrid with 11 evaluations and 4 restarts on a non-finite objective (hard budget/restart edge).
        RunCase(
            builder,
            "nonfinite2-hybrid-budget11-restarts4",
            2,
            new OptimizerOptions { Method = OptimizerMethod.Hybrid, MaxEvaluations = 11, Restarts = 4, Tolerance = 1.0e-4 },
            7UL,
            null,
            NonFinite2);

        // 9. Larger dimension and budget with no restarts.
        RunCase(
            builder,
            "bowl8-hybrid-restarts0",
            8,
            new OptimizerOptions { Method = OptimizerMethod.Hybrid, MaxEvaluations = 1200, Restarts = 0, Tolerance = 1.0e-5 },
            2024UL,
            null,
            Bowl8);

        // 10. Tiny tolerance with restarts forces budget exhaustion rather than early convergence.
        RunCase(
            builder,
            "tiny-tolerance3-nelder-mead",
            3,
            new OptimizerOptions { Method = OptimizerMethod.NelderMead, MaxEvaluations = 400, Restarts = 2, Tolerance = 1.0e-12 },
            99UL,
            [0.25, 0.75, 0.5],
            Quadratic3);

        // 11. Constant objective: every evaluation ties, so pattern search must never move.
        RunCase(
            builder,
            "constant3-patternsearch-ties",
            3,
            new OptimizerOptions { Method = OptimizerMethod.PatternSearch, MaxEvaluations = 500, Restarts = 1, Tolerance = 1.0e-8 },
            5UL,
            [0.2, 0.4, 0.8],
            Constant);

        // 12. Constant objective through hybrid/Nelder-Mead: tie handling inside simplex and hybrid phases.
        RunCase(
            builder,
            "constant2-hybrid-ties",
            2,
            new OptimizerOptions { Method = OptimizerMethod.Hybrid, MaxEvaluations = 41, Restarts = 3, Tolerance = 1.0e-4 },
            5UL,
            [0.9, 0.1],
            Constant);

        // 13. Quantized plateaus: many equal losses, forcing strict-improvement and stable-sort paths.
        RunCase(
            builder,
            "plateau2-hybrid",
            2,
            new OptimizerOptions { Method = OptimizerMethod.Hybrid, MaxEvaluations = 120, Restarts = 2, Tolerance = 1.0e-4 },
            17UL,
            [0.6, 0.4],
            Plateau2);

        // 14. Non-finite initial coordinates: NaN -> 0.5, +inf -> 1.0, -inf -> 0.0, out-of-range clamped.
        RunCase(
            builder,
            "sanitized-initial4-patternsearch",
            4,
            new OptimizerOptions { Method = OptimizerMethod.PatternSearch, MaxEvaluations = 120, Restarts = 1, Tolerance = 1.0e-4 },
            11UL,
            [double.NaN, double.PositiveInfinity, double.NegativeInfinity, 1.25],
            Quadratic4);

        // 15. Restarts far beyond the budget must be capped by MaxEvaluations without overflowing.
        RunCase(
            builder,
            "restarts-int-max-hybrid-budget5",
            1,
            new OptimizerOptions { Method = OptimizerMethod.Hybrid, MaxEvaluations = 5, Restarts = int.MaxValue, Tolerance = 1.0e-4 },
            99UL,
            null,
            Constant1);

        Console.Out.Write(builder.ToString());
        return 0;
    }

    private static void RunCase(
        StringBuilder builder,
        string name,
        int dimensions,
        OptimizerOptions options,
        ulong seed,
        double[]? initialUnit,
        Func<double[], double> rawObjective)
    {
        var tracker = new TrajectoryTracker();
        Func<double[], double> tracked = point =>
        {
            double value = rawObjective(point);
            tracker.Record(point, value);
            return value;
        };

        OptimizationResult result = Optimizer.Fit(dimensions, options, seed, tracked, initialUnit);

        builder.Append("=== ").Append(name).Append(" ===\n");
        builder.Append("Method=").Append(options.Method.ToString()).Append('\n');
        builder.Append("Seed=0x").Append(seed.ToString("X16", CultureInfo.InvariantCulture)).Append('\n');
        builder.Append("EvaluationsUsed=").Append(result.EvaluationsUsed.ToString(CultureInfo.InvariantCulture)).Append('\n');
        builder.Append("RestartsRun=").Append(result.RestartsRun.ToString(CultureInfo.InvariantCulture)).Append('\n');
        builder.Append("ResultMethod=").Append(result.Method.ToString()).Append('\n');
        builder.Append("BestLoss=").Append(result.BestLoss.ToString("R", CultureInfo.InvariantCulture)).Append('\n');
        builder.Append("BestLossBits=0x").Append(BitConverter.DoubleToInt64Bits(result.BestLoss).ToString("X16", CultureInfo.InvariantCulture)).Append('\n');
        builder.Append("BestUnitBits=");
        for (int i = 0; i < result.BestUnit.Length; i++)
        {
            if (i > 0)
            {
                builder.Append(',');
            }

            builder.Append("0x").Append(BitConverter.DoubleToInt64Bits(result.BestUnit[i]).ToString("X16", CultureInfo.InvariantCulture));
        }

        builder.Append('\n');
        builder.Append("TrajectoryCalls=").Append(tracker.Calls.ToString(CultureInfo.InvariantCulture)).Append('\n');
        builder.Append("TrajectoryDigest=0x").Append(tracker.Digest.ToString("X16", CultureInfo.InvariantCulture)).Append('\n');
    }

    // Simple smooth two-dimensional quadratic with an off-centre minimum and a cross term.
    private static double Quadratic2(double[] u)
    {
        double dx = u[0] - 0.25;
        double dy = u[1] - 0.75;
        return (dx * dx) + (2.0 * dy * dy) + (0.3 * u[0] * u[1]);
    }

    // Three-dimensional version centred at (0.2, 0.4, 0.7) with mild cross terms.
    private static double Quadratic3(double[] u)
    {
        double dx = u[0] - 0.2;
        double dy = u[1] - 0.4;
        double dz = u[2] - 0.7;
        return (dx * dx) + (2.0 * dy * dy) + (3.0 * dz * dz) + (0.25 * dx * dy) - (0.15 * dy * dz);
    }

    // Four-dimensional convex quadratic used for the sanitized-initial-point case.
    private static double Quadratic4(double[] u)
    {
        double[] centres = [0.44, 0.12, 0.66, 0.9];
        double sum = 0.0;
        for (int i = 0; i < 4; i++)
        {
            double d = u[i] - centres[i];
            sum += (i + 1) * d * d;
        }

        return sum + (0.1 * u[0] * u[3]);
    }

    // Curved three-dimensional valley: bounded Rosenbrock-style terms plus a linear pull.
    private static double CurvedValley3(double[] u)
    {
        double x = (4.0 * u[0]) - 1.6;
        double y = (4.0 * u[1]) - 1.6;
        double z = (4.0 * u[2]) - 1.6;
        double a = 1.0 - x;
        double b = y - (x * x);
        double c = z - (y * y);
        return (a * a) + (5.0 * b * b) + (0.5 * c * c) + (0.1 * x);
    }

    // Five-dimensional oscillating multimodal bowl, centres and frequencies fixed.
    private static double Multimodal5(double[] u)
    {
        double[] centres = [0.13, 0.82, 0.37, 0.64, 0.05];
        double sum = 0.0;
        for (int i = 0; i < 5; i++)
        {
            double d = u[i] - centres[i];
            double a = Math.Abs(d);
            sum += (a * (1.0 + (0.3 * Math.Sin(17.0 * d)))) + (0.25 * d * d);
        }

        return sum;
    }

    // One-dimensional objective with NaN and both infinities in different regions.
    private static double NonFinite1(double[] u)
    {
        double x = u[0];
        if (x < 0.2)
        {
            return double.NaN;
        }

        if (x < 0.45)
        {
            return double.PositiveInfinity;
        }

        if (x > 0.8)
        {
            return double.NegativeInfinity;
        }

        double d = x - 0.62;
        return d * d;
    }

    // Four-dimensional negative-valued bowl with an absolute-value kink.
    private static double Negative4(double[] u)
    {
        double[] centres = [0.31, 0.72, 0.14, 0.58];
        double sum = -1.5;
        for (int i = 0; i < 4; i++)
        {
            double d = u[i] - centres[i];
            sum += ((i + 1) * 0.5 * d * d) + (0.05 * Math.Abs(d));
        }

        return sum;
    }

    // Two-dimensional objective with regions of NaN, +inf and -inf around a finite centre.
    private static double NonFinite2(double[] u)
    {
        if (u[0] + u[1] < 0.5)
        {
            return double.NaN;
        }

        if (u[0] > 0.8)
        {
            return double.PositiveInfinity;
        }

        if (u[1] < 0.1)
        {
            return double.NegativeInfinity;
        }

        double dx = u[0] - 0.6;
        double dy = u[1] - 0.55;
        return (dx * dx) + (dy * dy);
    }

    // Eight-dimensional anisotropic bowl centred at (0.05, 0.95, 0.05, ...).
    private static double Bowl8(double[] u)
    {
        double sum = 0.0;
        for (int i = 0; i < 8; i++)
        {
            double centre = (i % 2) == 0 ? 0.05 : 0.95;
            double d = u[i] - centre;
            double weight = 1.0 + (0.5 * i);
            sum += weight * d * d;
        }

        return sum;
    }

    private static double Constant(double[] u)
    {
        _ = u;
        return 3.5;
    }

    private static double Constant1(double[] u)
    {
        _ = u;
        return 0.25;
    }

    // Step-quantized plateaus with many ties, plus a small smooth tilt that breaks some ties.
    private static double Plateau2(double[] u)
    {
        double a = u[0] - 0.33;
        double b = u[1] - 0.66;
        double quantized = (Math.Floor(u[0] * 4.0) * 0.25) + (Math.Floor(u[1] * 4.0) * 0.125);
        return quantized + (0.02 * a * a) + (0.01 * Math.Abs(b));
    }

    /// <summary>Records an FNV-1a digest over every candidate (all unit coordinates) and raw objective value.</summary>
    private sealed class TrajectoryTracker
    {
        private const ulong FnvOffsetBasis = 14695981039346656037UL;
        private const ulong FnvPrime = 1099511628211UL;

        private ulong _digest = FnvOffsetBasis;

        public int Calls { get; private set; }

        public ulong Digest => _digest;

        public void Record(double[] point, double value)
        {
            Calls++;
            for (int i = 0; i < point.Length; i++)
            {
                Mix((ulong)BitConverter.DoubleToInt64Bits(point[i]));
            }

            Mix((ulong)BitConverter.DoubleToInt64Bits(value));
        }

        private void Mix(ulong bits)
        {
            unchecked
            {
                for (int shift = 0; shift < 64; shift += 8)
                {
                    _digest ^= (bits >> shift) & 0xFFUL;
                    _digest *= FnvPrime;
                }
            }
        }
    }
}
