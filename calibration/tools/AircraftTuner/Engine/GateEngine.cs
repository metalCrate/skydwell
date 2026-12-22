using System;
using System.Collections.Generic;
using System.Globalization;
using System.Linq;
using AircraftTuner.Model;

namespace AircraftTuner.Engine;

/// <summary>One hard-gate failure with its lexicographic category and condition.</summary>
public sealed record GateFailure(
    string RuleId,
    GateCategory Category,
    string ConditionId,
    string ScenarioId,
    string Message);

/// <summary>Candidate-level evaluation result. Search consumes only train conditions; holdout is validation.</summary>
public sealed record CandidateEvaluation
{
    public int Index { get; init; }

    public string Source { get; init; } = string.Empty;

    public double[] Unit { get; init; } = Array.Empty<double>();

    public IReadOnlyDictionary<string, double> Parameters { get; init; } = new Dictionary<string, double>(StringComparer.Ordinal);

    public CandidateAsset? Asset { get; init; }

    public string? BuildError { get; init; }

    public IReadOnlyDictionary<string, ScenarioEvaluation> Conditions { get; init; } = new Dictionary<string, ScenarioEvaluation>(StringComparer.Ordinal);

    public double PerformanceCost { get; init; } = double.PositiveInfinity;

    public double RegularizationCost { get; init; }

    public double TotalCost { get; init; } = double.PositiveInfinity;

    public bool TrainFeasible { get; init; }

    public IReadOnlyList<GateFailure> Failures { get; init; } = Array.Empty<GateFailure>();

    public IReadOnlyList<string> BoundHits { get; init; } = Array.Empty<string>();

    public bool HoldoutEvaluated { get; init; }

    public bool HoldoutPassed { get; init; }

    public IReadOnlyList<GateFailure> HoldoutFailures { get; init; } = Array.Empty<GateFailure>();

    /// <summary>Optimizer objective: finite total cost only for valid, train-feasible candidates; otherwise +infinity.</summary>
    public double ObjectiveValue => TrainFeasible && double.IsFinite(TotalCost) ? TotalCost : double.PositiveInfinity;

    public bool Accepted => TrainFeasible && HoldoutEvaluated && HoldoutPassed;

    public string? FirstFailure => Failures.Count == 0 ? null : Failures[0].RuleId + ": " + Failures[0].Message;

    public ScenarioEvaluation? Find(string conditionId, string scenarioId) =>
        Conditions.TryGetValue(conditionId + "\u001f" + scenarioId, out ScenarioEvaluation? value) ? value : null;
}

public sealed record ScenarioEvaluation(
    ScenarioSpec Scenario,
    string Split,
    string ConditionId,
    string PerturbationId,
    IReadOnlyDictionary<string, double> Metrics,
    string AeroFlags,
    string? Error,
    IReadOnlyList<GateFailure> Failures)
{
    public bool Passed => Error is null && Failures.Count == 0;
}

/// <summary>Frozen baseline metric lookup for relative non-regression rules.</summary>
public sealed class BaselineReference
{
    private readonly Dictionary<string, IReadOnlyDictionary<string, double>> metrics;

    internal BaselineReference(Dictionary<string, IReadOnlyDictionary<string, double>> metrics)
    {
        this.metrics = metrics;
    }

    public IReadOnlyDictionary<string, double> For(string conditionId, string scenarioId)
    {
        string key = conditionId + "\u001f" + scenarioId;
        return metrics.TryGetValue(key, out IReadOnlyDictionary<string, double>? value)
            ? value
            : throw new InvalidOperationException($"baseline reference has no metrics for condition '{conditionId}', scenario '{scenarioId}'");
    }

    internal IReadOnlyDictionary<string, IReadOnlyDictionary<string, double>> All => metrics;
}

/// <summary>Enforces validity and profile-declared hard gates; no soft score can override a failure.</summary>
public static class GateEngine
{
    private const double Tolerance = 1e-12;

    public static IReadOnlyList<GateFailure> EvaluateScenario(
        ScenarioSpec scenario,
        string conditionId,
        string split,
        string perturbationId,
        IReadOnlyDictionary<string, double> metrics,
        string? error,
        BaselineReference baseline,
        GateSpec gates)
    {
        var failures = new List<GateFailure>();
        if (error is not null)
        {
            failures.Add(new GateFailure("validity.simulation", GateCategory.Validity, conditionId, scenario.Id, "validity: " + error));
            return Order(failures);
        }

        foreach (string metric in MetricCatalog.All)
        {
            if (!metrics.TryGetValue(metric, out double value) || !double.IsFinite(value))
            {
                failures.Add(new GateFailure("validity.finite_metrics", GateCategory.Validity, conditionId, scenario.Id, $"metric '{metric}' is missing or non-finite"));
                break;
            }
        }

        if (metrics.TryGetValue("state_finite", out double finite) && finite != 1.0)
        {
            failures.Add(new GateFailure("validity.state_finite", GateCategory.Validity, conditionId, scenario.Id, "flight state or kinematic telemetry is non-finite"));
        }

        if (metrics.TryGetValue("aero_flags_none", out double flags) && flags != 1.0)
        {
            failures.Add(new GateFailure("validity.aero_flags", GateCategory.Validity, conditionId, scenario.Id, "aerodynamic tables reported out-of-range flags"));
        }

        IReadOnlyDictionary<string, double>? baseMetrics = null;
        try
        {
            baseMetrics = baseline.For(conditionId, scenario.Id);
        }
        catch (InvalidOperationException)
        {
            baseMetrics = null;
        }

        foreach (GateRuleSpec rule in gates.Rules)
        {
            if (rule.Protocols.Count > 0 && !rule.Protocols.Contains(scenario.Protocol))
            {
                continue;
            }

            if (!metrics.TryGetValue(rule.Metric, out double value) || !double.IsFinite(value))
            {
                continue;
            }

            // A corner override is an exact (scenario id, perturbation id) match and replaces every
            // limit declared by the base rule for that one condition. No wildcard or fallback: any
            // other nominal/corner scenario keeps the base rule's limits.
            double? min = rule.Min;
            double? max = rule.Max;
            double? maxRegression = rule.BaselineMaxRegressionFraction;
            double? minRetention = rule.BaselineMinRetentionFraction;
            foreach (GateCornerOverride cornerOverride in rule.CornerOverrides)
            {
                if (string.Equals(cornerOverride.ScenarioId, scenario.Id, StringComparison.Ordinal) &&
                    string.Equals(cornerOverride.PerturbationId, perturbationId, StringComparison.Ordinal))
                {
                    min = cornerOverride.Min;
                    max = cornerOverride.Max;
                    maxRegression = cornerOverride.BaselineMaxRegressionFraction;
                    minRetention = cornerOverride.BaselineMinRetentionFraction;
                    break;
                }
            }

            if (min is { } minimum && value < minimum - Tolerance)
            {
                failures.Add(new GateFailure(
                    rule.Id,
                    rule.Category,
                    conditionId,
                    scenario.Id,
                    string.Create(CultureInfo.InvariantCulture, $"{rule.Metric}={value:R} is below min {minimum:R}")));
            }

            if (max is { } maximum && value > maximum + Tolerance)
            {
                failures.Add(new GateFailure(
                    rule.Id,
                    rule.Category,
                    conditionId,
                    scenario.Id,
                    string.Create(CultureInfo.InvariantCulture, $"{rule.Metric}={value:R} exceeds max {maximum:R}")));
            }

            if (maxRegression is { } regression)
            {
                if (baseMetrics is null || !baseMetrics.TryGetValue(rule.Metric, out double baselineValue) || !double.IsFinite(baselineValue))
                {
                    failures.Add(new GateFailure(rule.Id + ".baseline_missing", rule.Category, conditionId, scenario.Id, $"baseline metric '{rule.Metric}' is unavailable for relative non-regression"));
                }
                else
                {
                    double allowed = baselineValue + (regression * Math.Max(Math.Abs(baselineValue), 1e-9));
                    if (value > allowed + Tolerance)
                    {
                        failures.Add(new GateFailure(
                            rule.Id,
                            rule.Category,
                            conditionId,
                            scenario.Id,
                            string.Create(CultureInfo.InvariantCulture, $"{rule.Metric}={value:R} regresses beyond baseline {baselineValue:R} + {regression:R} relative allowance ({allowed:R})")));
                    }
                }
            }

            if (minRetention is { } retention)
            {
                if (baseMetrics is null || !baseMetrics.TryGetValue(rule.Metric, out double baselineValue) || !double.IsFinite(baselineValue))
                {
                    failures.Add(new GateFailure(rule.Id + ".baseline_missing", rule.Category, conditionId, scenario.Id, $"baseline metric '{rule.Metric}' is unavailable for relative retention"));
                }
                else
                {
                    double allowed = baselineValue - (retention * Math.Max(Math.Abs(baselineValue), 1e-9));
                    if (value < allowed - Tolerance)
                    {
                        failures.Add(new GateFailure(
                            rule.Id,
                            rule.Category,
                            conditionId,
                            scenario.Id,
                            string.Create(CultureInfo.InvariantCulture, $"{rule.Metric}={value:R} falls below baseline {baselineValue:R} minus {retention:R} relative allowance ({allowed:R})")));
                    }
                }
            }
        }

        _ = split;
        return Order(failures);
    }

    internal static IReadOnlyList<GateFailure> Order(IEnumerable<GateFailure> failures) =>
        failures
            .OrderBy(f => CategoryOrder(f.Category))
            .ThenBy(f => f.ConditionId, StringComparer.Ordinal)
            .ThenBy(f => f.ScenarioId, StringComparer.Ordinal)
            .ThenBy(f => f.RuleId, StringComparer.Ordinal)
            .ThenBy(f => f.Message, StringComparer.Ordinal)
            .ToArray();

    internal static int CategoryOrder(GateCategory category) => category switch
    {
        GateCategory.Validity => 0,
        GateCategory.Envelope => 1,
        GateCategory.Handling => 2,
        GateCategory.NonRegression => 3,
        _ => 4,
    };
}
