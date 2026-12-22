using System;
using System.Collections.Generic;
using System.Linq;
using System.Threading.Tasks;
using AircraftTuner.Model;
using Calibration.Optimization;

namespace AircraftTuner.Engine;

public sealed record SearchOutcome(
    IReadOnlyList<CandidateEvaluation> Trials,
    CandidateEvaluation Best,
    int EvaluationsUsed,
    int ScreenCount,
    int RestartsRun,
    int OptimizerEvaluations,
    string Method,
    ulong Seed,
    double Tolerance,
    int Budget);

/// <summary>
/// Deterministic bounded regularized search. A low-discrepancy screening batch is evaluated concurrently
/// (candidate-index ordered), then the shared pattern/Nelder-Mead/hybrid optimizer refines from the best
/// screening point using the remaining fixed evaluation budget. Infeasible candidates have objective +inf
/// and can never win. Ties keep the lower candidate index.
/// </summary>
public static class TuningSearch
{
    private static readonly int[] HaltonBases = [2, 3, 5, 7, 11];

    public static SearchOutcome Run(
        TuningSpec spec,
        CandidateEvaluator evaluator,
        int? workersOverride = null,
        IReadOnlyList<double[]>? screeningOverride = null,
        int? budgetOverride = null)
    {
        int dimensions = spec.Controller.Parameters.Count;
        int budget = budgetOverride ?? spec.Search.MaxEvaluations;
        if (budget < 1 || budget > 5000)
        {
            throw new ArgumentOutOfRangeException(nameof(budgetOverride), "budget override must lie in [1, 5000]");
        }

        int minimumScreenCount = Math.Max(spec.Search.ScreenCandidates, 1 + spec.Search.SeedCandidates.Count);
        if (screeningOverride is null && minimumScreenCount > budget)
        {
            throw new ArgumentOutOfRangeException(nameof(budgetOverride), "budget override cannot be smaller than the baseline/seed screening count");
        }

        int workers = workersOverride ?? spec.Search.Workers;
        if (workers < 1 || workers > 32)
        {
            throw new ArgumentOutOfRangeException(nameof(workersOverride), "workers must lie in [1, 32]");
        }

        double[] defaultUnit = (double[])evaluator.DefaultUnit.Clone();
        IReadOnlyList<double[]> screeningUnits;
        if (screeningOverride is null)
        {
            int screenCount = spec.Search.ScreenCandidates;
            int actualMinimum = Math.Max(screenCount, 1 + spec.Search.SeedCandidates.Count);
            var generated = new List<double[]>(actualMinimum) { (double[])defaultUnit.Clone() };
            foreach (IReadOnlyDictionary<string, double> seed in spec.Search.SeedCandidates)
            {
                double[] unit = (double[])defaultUnit.Clone();
                for (int parameterIndex = 0; parameterIndex < spec.Controller.Parameters.Count; parameterIndex++)
                {
                    ParameterSpec parameter = spec.Controller.Parameters[parameterIndex];
                    if (seed.TryGetValue(parameter.Id, out double physical))
                    {
                        unit[parameterIndex] = parameter.UnitFromPhysical(physical);
                    }
                }

                generated.Add(unit);
            }

            for (int index = 1; generated.Count < actualMinimum; index++)
            {
                generated.Add(HaltonPoint(index, dimensions));
            }

            screeningUnits = generated;
        }
        else
        {
            if (screeningOverride.Count == 0 || screeningOverride.Count > budget)
            {
                throw new ArgumentOutOfRangeException(nameof(screeningOverride), "screening override must contain between 1 and budget candidates");
            }

            screeningUnits = screeningOverride.Select(u => (double[])u.Clone()).ToArray();
            foreach (double[] unit in screeningUnits)
            {
                if (unit.Length != dimensions)
                {
                    throw new ArgumentException($"screening candidate has {unit.Length} dimensions; expected {dimensions}", nameof(screeningOverride));
                }
            }
        }

        int screenCountActual = screeningUnits.Count;
        var screening = new CandidateEvaluation[screenCountActual];
        if (workers == 1)
        {
            for (int index = 0; index < screenCountActual; index++)
            {
                screening[index] = evaluator.EvaluateTrain(screeningUnits[index], index, "screen");
            }
        }
        else
        {
            // Each candidate owns its baked pack, SimDefSet and SimWorlds. Results are stored by candidate index,
            // so completion order and worker count cannot affect ordering, scores, warnings or tie-breaking.
            Parallel.For(
                0,
                screenCountActual,
                new ParallelOptions { MaxDegreeOfParallelism = workers },
                index => screening[index] = evaluator.EvaluateTrain(screeningUnits[index], index, "screen"));
        }

        var trials = new List<CandidateEvaluation>(budget);
        trials.AddRange(screening);
        CandidateEvaluation best = SelectBest(trials)
            ?? throw new InvalidOperationException("no feasible baseline, declared seed or low-discrepancy screening candidate exists; supply at least one feasible search.seed_candidates point");

        int optimizerEvaluations = 0;
        int restartsRun = 0;
        int remaining = budget - screenCountActual;
        if (remaining > 0)
        {
            OptimizerOptions options = new()
            {
                Method = ToOptimizerMethod(spec.Search.Method),
                MaxEvaluations = remaining,
                Restarts = spec.Search.Restarts,
                Tolerance = spec.Search.Tolerance,
            };
            int nextIndex = screenCountActual;
            var optimizerTrials = new List<CandidateEvaluation>();
            double[] initialUnit = (double[])best.Unit.Clone();
            OptimizationResult result = Optimizer.Fit(
                dimensions,
                options,
                spec.Search.Seed,
                unit =>
                {
                    int index = nextIndex++;
                    double[] copy = (double[])unit.Clone();
                    CandidateEvaluation evaluation = evaluator.EvaluateTrain(copy, index, "optimizer");
                    optimizerTrials.Add(evaluation);
                    return evaluation.ObjectiveValue;
                },
                initialUnit);
            optimizerEvaluations = result.EvaluationsUsed;
            restartsRun = result.RestartsRun;
            trials.AddRange(optimizerTrials);
            CandidateEvaluation? refreshed = SelectBest(trials);
            if (refreshed is not null)
            {
                best = refreshed;
            }
        }

        if (best.ObjectiveValue == double.PositiveInfinity)
        {
            throw new InvalidOperationException("search ended without a finite feasible best candidate");
        }

        return new SearchOutcome(
            trials,
            best,
            trials.Count,
            screenCountActual,
            restartsRun,
            optimizerEvaluations,
            spec.Search.Method.ToString(),
            spec.Search.Seed,
            spec.Search.Tolerance,
            budget);
    }

    /// <summary>Strictly lower feasible objective wins; ties keep the lower candidate index. Infeasible never beats feasible.</summary>
    public static bool IsBetter(CandidateEvaluation candidate, CandidateEvaluation? incumbent)
    {
        if (incumbent is null)
        {
            return candidate.TrainFeasible && double.IsFinite(candidate.ObjectiveValue);
        }

        if (candidate.TrainFeasible != incumbent.TrainFeasible)
        {
            return candidate.TrainFeasible;
        }

        if (!candidate.TrainFeasible)
        {
            return candidate.Index < incumbent.Index;
        }

        if (candidate.ObjectiveValue != incumbent.ObjectiveValue)
        {
            return candidate.ObjectiveValue < incumbent.ObjectiveValue;
        }

        return candidate.Index < incumbent.Index;
    }

    public static CandidateEvaluation? SelectBest(IEnumerable<CandidateEvaluation> candidates)
    {
        CandidateEvaluation? best = null;
        foreach (CandidateEvaluation candidate in candidates.OrderBy(c => c.Index))
        {
            if (IsBetter(candidate, best))
            {
                best = candidate;
            }
        }

        return best;
    }

    /// <summary>Top train-feasible candidates ordered by objective then candidate index.</summary>
    public static IReadOnlyList<CandidateEvaluation> TopFeasible(IEnumerable<CandidateEvaluation> candidates, int count) =>
        candidates
            .Where(c => c.TrainFeasible && double.IsFinite(c.ObjectiveValue))
            .OrderBy(c => c.ObjectiveValue)
            .ThenBy(c => c.Index)
            .Take(count)
            .ToArray();

    public static IReadOnlyList<CandidateEvaluation> WorstCases(IEnumerable<CandidateEvaluation> candidates, int count) =>
        candidates
            .Where(c => !c.TrainFeasible)
            .OrderByDescending(c => double.IsFinite(c.PerformanceCost) ? c.PerformanceCost : double.PositiveInfinity)
            .ThenBy(c => c.Index)
            .Take(count)
            .ToArray();

    internal static double[] HaltonPoint(int index, int dimensions)
    {
        double[] point = new double[dimensions];
        for (int dimension = 0; dimension < dimensions; dimension++)
        {
            int baseValue = HaltonBases[dimension % HaltonBases.Length];
            int value = index;
            double fraction = 1.0;
            double result = 0.0;
            while (value > 0)
            {
                fraction /= baseValue;
                result += fraction * (value % baseValue);
                value /= baseValue;
            }

            point[dimension] = Math.Clamp(result, 0.0, 1.0);
        }

        return point;
    }

    private static OptimizerMethod ToOptimizerMethod(SearchMethod method) => method switch
    {
        SearchMethod.PatternSearch => OptimizerMethod.PatternSearch,
        SearchMethod.NelderMead => OptimizerMethod.NelderMead,
        SearchMethod.Hybrid => OptimizerMethod.Hybrid,
        _ => throw new ArgumentOutOfRangeException(nameof(method)),
    };
}
