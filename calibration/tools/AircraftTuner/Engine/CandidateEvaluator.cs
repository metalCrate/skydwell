using System;
using System.Collections.Generic;
using System.IO;
using System.Linq;
using AircraftTuner.Adapters;
using AircraftTuner.Model;
using AircraftTuner.Profiles;
using SimCore;
using SimCore.Contracts;

namespace AircraftTuner.Engine;

/// <summary>
/// Stateless, thread-safe candidate evaluator. Every condition builds its own in-memory candidate pack,
/// immutable SimDefSet and fresh SimWorld per scenario; no mutable simulation or scratch state is shared.
/// Train nominal and configured plant corners form the hard feasibility set. Holdout is evaluated only on
/// demand for validation and never participates in search ranking or feasibility.
/// </summary>
public sealed class CandidateEvaluator
{
    private readonly TuningSpec spec;
    private readonly BaselineAssets baseline;
    private readonly IControllerAdapter adapter;
    private readonly BaselineReference reference;

    private CandidateEvaluator(TuningSpec spec, BaselineAssets baseline, IControllerAdapter adapter, BaselineReference reference, double[] defaultUnit)
    {
        this.spec = spec;
        this.baseline = baseline;
        this.adapter = adapter;
        this.reference = reference;
        DefaultUnit = defaultUnit;
    }

    public double[] DefaultUnit { get; }

    public static CandidateEvaluator Create(TuningSpec spec, BaselineAssets baseline, string profileId)
    {
        AircraftProfile profile = Profiles.ProfileCatalog.Resolve(profileId);
        Profiles.ProfileCatalog.ValidatePerturbations(profile, spec.Perturbations);
        IControllerAdapter adapter = ControllerAdapterCatalog.Resolve(spec.Controller.Adapter);
        adapter.Validate(spec, baseline);
        double[] defaultUnit = adapter.ComputeDefaultUnit(spec, baseline);
        BaselineReference reference = BuildBaselineReference(spec, baseline, adapter, defaultUnit);
        return new CandidateEvaluator(spec, baseline, adapter, reference, defaultUnit);
    }

    /// <summary>Evaluates the authored baseline with the same builder, simulator, metrics and gates as candidates.</summary>
    public CandidateEvaluation EvaluateBaseline() => EvaluateFull(DefaultUnit, 0, "baseline");

    /// <summary>Evaluates train nominal and every configured plant-perturbation corner. No holdout data is touched.</summary>
    public CandidateEvaluation EvaluateTrain(double[] unit, int index, string source = "candidate")
    {
        double[] copy = unit is null ? Array.Empty<double>() : (double[])unit.Clone();
        IReadOnlyDictionary<string, double> parameters = MapParameters(copy);
        IReadOnlyList<string> boundHits = ComputeBoundHits(copy);
        double regularization = copy.Length == spec.Controller.Parameters.Count && copy.All(double.IsFinite) && copy.All(v => v >= 0.0 && v <= 1.0)
            ? adapter.RegularizationCost(spec, copy)
            : 1.0;

        CandidateAsset asset;
        try
        {
            asset = adapter.Build(spec, baseline, copy, perturbation: null);
        }
        catch (CandidateBuildException error)
        {
            var buildFailure = new GateFailure("validity.candidate_build", GateCategory.Validity, "train", "-", "candidate build failed: " + error.Message);
            return new CandidateEvaluation
            {
                Index = index,
                Source = source,
                Unit = copy,
                Parameters = parameters,
                BuildError = error.Message,
                RegularizationCost = regularization,
                PerformanceCost = double.PositiveInfinity,
                TotalCost = double.PositiveInfinity,
                TrainFeasible = false,
                Failures = new[] { buildFailure },
                BoundHits = boundHits,
            };
        }

        var conditions = new Dictionary<string, ScenarioEvaluation>(StringComparer.Ordinal);
        var failures = new List<GateFailure>();
        var nominalTrain = new List<ScenarioEvaluation>();
        foreach (ScenarioSpec scenario in spec.Scenarios.Train)
        {
            ScenarioEvaluation evaluation = EvaluateScenario(asset, scenario, "train", "train", "nominal", reference);
            conditions[ConditionKey("train", scenario.Id)] = evaluation;
            nominalTrain.Add(evaluation);
            failures.AddRange(evaluation.Failures);
        }

        foreach (PerturbationSpec perturbation in spec.Perturbations)
        {
            string conditionId = CornerCondition(perturbation.Id);
            CandidateAsset cornerAsset;
            try
            {
                cornerAsset = adapter.Build(spec, baseline, copy, perturbation);
            }
            catch (CandidateBuildException error)
            {
                var cornerFailure = new GateFailure("validity.perturbation_build", GateCategory.Validity, conditionId, "-", $"corner '{perturbation.Id}' build failed: {error.Message}");
                failures.Add(cornerFailure);
                conditions[conditionId + "\u001f-"] = new ScenarioEvaluation(
                    new ScenarioSpec("-", ScenarioProtocol.PitchPull, 0, 1, ScenarioTrim.Trimmed, 0, 0, 1, 0, Array.Empty<StickSegment>(), null),
                    "train",
                    conditionId,
                    perturbation.Id,
                    new Dictionary<string, double>(StringComparer.Ordinal),
                    "error",
                    error.Message,
                    new[] { cornerFailure });
                continue;
            }

            foreach (ScenarioSpec scenario in spec.Scenarios.Train)
            {
                ScenarioEvaluation evaluation = EvaluateScenario(cornerAsset, scenario, "train", conditionId, perturbation.Id, reference);
                conditions[ConditionKey(conditionId, scenario.Id)] = evaluation;
                failures.AddRange(evaluation.Failures);
            }
        }

        double performanceCost = ComputePerformanceCost(nominalTrain);
        double totalCost = double.IsFinite(performanceCost) ? performanceCost + regularization : double.PositiveInfinity;
        bool feasible = failures.Count == 0 && nominalTrain.All(s => s.Passed) && double.IsFinite(totalCost);
        return new CandidateEvaluation
        {
            Index = index,
            Source = source,
            Unit = copy,
            Parameters = parameters,
            Asset = asset,
            Conditions = conditions,
            PerformanceCost = performanceCost,
            RegularizationCost = regularization,
            TotalCost = totalCost,
            TrainFeasible = feasible,
            Failures = OrderFailures(failures),
            BoundHits = boundHits,
        };
    }

    /// <summary>Evaluates held-out nominal cases once for validation; never called by the optimizer objective.</summary>
    public CandidateEvaluation EvaluateHoldout(CandidateEvaluation candidate)
    {
        if (candidate.HoldoutEvaluated)
        {
            return candidate;
        }

        var conditions = new Dictionary<string, ScenarioEvaluation>(candidate.Conditions, StringComparer.Ordinal);
        if (candidate.Asset is null)
        {
            var failure = new GateFailure("validity.holdout_not_built", GateCategory.Validity, "holdout", "-", "candidate could not be built, so holdout validation is unavailable");
            return candidate with
            {
                Conditions = conditions,
                HoldoutEvaluated = true,
                HoldoutPassed = false,
                HoldoutFailures = new[] { failure },
            };
        }

        var holdoutFailures = new List<GateFailure>();
        bool passed = true;
        foreach (ScenarioSpec scenario in spec.Scenarios.Holdout)
        {
            ScenarioEvaluation evaluation = EvaluateScenario(candidate.Asset, scenario, "holdout", "holdout", "nominal", reference);
            conditions[ConditionKey("holdout", scenario.Id)] = evaluation;
            holdoutFailures.AddRange(evaluation.Failures);
            if (!evaluation.Passed)
            {
                passed = false;
            }
        }

        return candidate with
        {
            Conditions = conditions,
            HoldoutEvaluated = true,
            HoldoutPassed = passed,
            HoldoutFailures = OrderFailures(holdoutFailures),
        };
    }

    public CandidateEvaluation EvaluateFull(double[] unit, int index, string source = "candidate") =>
        EvaluateHoldout(EvaluateTrain(unit, index, source));

    private ScenarioEvaluation EvaluateScenario(
        CandidateAsset asset,
        ScenarioSpec scenario,
        string split,
        string conditionId,
        string perturbationId,
        BaselineReference baselineReference)
    {
        ScenarioRunResult run;
        try
        {
            var perturbation = perturbationId == "nominal"
                ? null
                : spec.Perturbations.Single(p => p.Id == perturbationId);
            run = FlightSimulator.Run(spec, asset, scenario, split, conditionId, perturbation);
        }
        catch (Exception error) when (error is InvalidOperationException or ArgumentException or InvalidDataException)
        {
            IReadOnlyList<GateFailure> failures = GateEngine.EvaluateScenario(
                scenario,
                conditionId,
                split,
                perturbationId,
                new Dictionary<string, double>(StringComparer.Ordinal),
                error.Message,
                baselineReference,
                spec.Gates);
            return new ScenarioEvaluation(scenario, split, conditionId, perturbationId, new Dictionary<string, double>(StringComparer.Ordinal), "error", error.Message, failures);
        }

        IReadOnlyDictionary<string, double> metrics;
        try
        {
            metrics = MetricsCalculator.Compute(run, spec.Evaluation, asset.Definition);
        }
        catch (Exception error) when (error is InvalidOperationException or ArgumentException)
        {
            IReadOnlyList<GateFailure> failures = GateEngine.EvaluateScenario(
                scenario,
                conditionId,
                split,
                perturbationId,
                new Dictionary<string, double>(StringComparer.Ordinal),
                "metric calculation failed: " + error.Message,
                baselineReference,
                spec.Gates);
            return new ScenarioEvaluation(scenario, split, conditionId, perturbationId, new Dictionary<string, double>(StringComparer.Ordinal), run.AeroFlags, error.Message, failures);
        }

        IReadOnlyList<GateFailure> gateFailures = GateEngine.EvaluateScenario(
            scenario,
            conditionId,
            split,
            perturbationId,
            metrics,
            error: null,
            baselineReference,
            spec.Gates);
        return new ScenarioEvaluation(scenario, split, conditionId, perturbationId, metrics, run.AeroFlags, null, gateFailures);
    }

    private double ComputePerformanceCost(IReadOnlyList<ScenarioEvaluation> nominalTrain)
    {
        double cost = 0.0;
        foreach (CostTermSpec term in spec.SoftCost.Terms)
        {
            foreach (ScenarioEvaluation evaluation in nominalTrain)
            {
                if (term.Protocols.Count > 0 && !term.Protocols.Contains(evaluation.Scenario.Protocol))
                {
                    continue;
                }

                if (evaluation.Error is not null || !evaluation.Metrics.TryGetValue(term.Metric, out double value) || !double.IsFinite(value))
                {
                    return double.PositiveInfinity;
                }

                double normalized = (value - term.Target) / term.Scale;
                cost += term.Weight * normalized * normalized;
            }
        }

        return cost;
    }

    private Dictionary<string, double> MapParameters(double[] unit)
    {
        var parameters = new Dictionary<string, double>(StringComparer.Ordinal);
        for (int index = 0; index < spec.Controller.Parameters.Count; index++)
        {
            ParameterSpec parameter = spec.Controller.Parameters[index];
            double value = index < unit.Length && double.IsFinite(unit[index])
                ? parameter.PhysicalFromUnit(Math.Clamp(unit[index], 0.0, 1.0))
                : parameter.Default;
            parameters[parameter.Id] = MetricCatalog.Normalize(value);
        }

        return parameters;
    }

    private IReadOnlyList<string> ComputeBoundHits(double[] unit)
    {
        var hits = new List<string>();
        if (unit.Length != spec.Controller.Parameters.Count)
        {
            return hits;
        }

        for (int index = 0; index < unit.Length; index++)
        {
            if (!double.IsFinite(unit[index]))
            {
                continue;
            }

            if (unit[index] <= 1e-6)
            {
                hits.Add(spec.Controller.Parameters[index].Id + ":min");
            }
            else if (unit[index] >= 1.0 - 1e-6)
            {
                hits.Add(spec.Controller.Parameters[index].Id + ":max");
            }
        }

        return hits;
    }

    private static IReadOnlyList<GateFailure> OrderFailures(IEnumerable<GateFailure> failures)
    {
        // Validity failures rank ahead of every declared rule across all conditions. After that,
        // keep condition order (nominal train, then configured corners, then holdout) and order
        // declared failures within a condition by lexicographic category, scenario and rule.
        return failures
            .Select((failure, position) => (failure, position))
            .OrderBy(item => item.failure.Category == GateCategory.Validity ? 0 : 1)
            .ThenBy(item => ConditionRank(item.failure.ConditionId))
            .ThenBy(item => item.failure.ConditionId, StringComparer.Ordinal)
            .ThenBy(item => GateEngine.CategoryOrder(item.failure.Category))
            .ThenBy(item => item.failure.ScenarioId, StringComparer.Ordinal)
            .ThenBy(item => item.failure.RuleId, StringComparer.Ordinal)
            .ThenBy(item => item.failure.Message, StringComparer.Ordinal)
            .ThenBy(item => item.position)
            .Select(item => item.failure)
            .ToArray();
    }

    private static int ConditionRank(string conditionId) =>
        conditionId == "train" ? 0 : conditionId == "holdout" ? 2 : 1;

    private static string ConditionKey(string conditionId, string scenarioId) => conditionId + "\u001f" + scenarioId;

    public static string CornerCondition(string perturbationId) => "train@" + perturbationId;

    private static BaselineReference BuildBaselineReference(TuningSpec spec, BaselineAssets baseline, IControllerAdapter adapter, double[] defaultUnit)
    {
        var metrics = new Dictionary<string, IReadOnlyDictionary<string, double>>(StringComparer.Ordinal);
        foreach (PerturbationSpec? perturbation in new[] { (PerturbationSpec?)null }.Concat(spec.Perturbations))
        {
            string conditionId = perturbation is null ? "train" : CornerCondition(perturbation.Id);
            string perturbationId = perturbation?.Id ?? "nominal";
            CandidateAsset asset;
            try
            {
                asset = adapter.Build(spec, baseline, defaultUnit, perturbation);
            }
            catch (CandidateBuildException error)
            {
                throw new TuningSpecException($"frozen baseline could not be built for condition '{conditionId}': {error.Message}", error);
            }

            foreach (ScenarioSpec scenario in spec.Scenarios.Train)
            {
                AddBaselineMetric(spec, baseline, conditionId, scenario, asset, perturbation, metrics);
            }
        }

        foreach (ScenarioSpec scenario in spec.Scenarios.Holdout)
        {
            CandidateAsset asset;
            try
            {
                asset = adapter.Build(spec, baseline, defaultUnit, perturbation: null);
            }
            catch (CandidateBuildException error)
            {
                throw new TuningSpecException($"frozen baseline could not be built for holdout: {error.Message}", error);
            }

            AddBaselineMetric(spec, baseline, "holdout", scenario, asset, null, metrics);
        }

        return new BaselineReference(metrics);
    }

    private static void AddBaselineMetric(
        TuningSpec spec,
        BaselineAssets baseline,
        string conditionId,
        ScenarioSpec scenario,
        CandidateAsset asset,
        PerturbationSpec? perturbation,
        IDictionary<string, IReadOnlyDictionary<string, double>> metrics)
    {
        string split = conditionId == "holdout" ? "holdout" : "train";
        try
        {
            ScenarioRunResult run = FlightSimulator.Run(spec, asset, scenario, split, conditionId, perturbation);
            IReadOnlyDictionary<string, double> computed = MetricsCalculator.Compute(run, spec.Evaluation, asset.Definition);
            foreach (string key in computed.Keys)
            {
                if (!double.IsFinite(computed[key]))
                {
                    throw new TuningSpecException($"frozen baseline metric '{key}' is non-finite in condition '{conditionId}', scenario '{scenario.Id}'");
                }
            }

            metrics[conditionId + "\u001f" + scenario.Id] = computed;
        }
        catch (Exception error) when (error is InvalidOperationException or ArgumentException or InvalidDataException)
        {
            throw new TuningSpecException($"frozen baseline failed scenario '{scenario.Id}' in condition '{conditionId}': {error.Message}", error);
        }
    }
}
