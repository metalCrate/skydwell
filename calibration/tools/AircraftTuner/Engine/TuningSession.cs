using System;
using System.Collections.Generic;
using System.Linq;
using AircraftTuner.Model;
using AircraftTuner.Profiles;
using AircraftTuner.Spec;

namespace AircraftTuner.Engine;

public sealed record SensitivityResult(
    string ParameterId,
    string Direction,
    double UnitValue,
    double PhysicalValue,
    double PerformanceCost,
    double RegularizationCost,
    double TotalCost,
    bool TrainFeasible,
    string? FirstFailure,
    CandidateEvaluation Evaluation,
    double DeltaTotalCost);

public sealed record TuningRunResult(
    TuningSession Session,
    BaselineReference BaselineReference,
    SearchOutcome Search,
    CandidateEvaluation BaselineEvaluation,
    CandidateEvaluation Winner,
    IReadOnlyList<CandidateEvaluation> TopCandidates,
    IReadOnlyList<SensitivityResult> Sensitivity,
    IReadOnlyList<CandidateEvaluation> WorstCases,
    bool WinnerValidated,
    string Status);

/// <summary>Loaded, validated tuning problem. All methods are deterministic for fixed inputs and worker-independent.</summary>
public sealed class TuningSession
{
    private TuningSession(TuningSpec spec, BaselineAssets baseline, CandidateEvaluator evaluator, CandidateEvaluation baselineEvaluation)
    {
        Spec = spec;
        Baseline = baseline;
        Evaluator = evaluator;
        BaselineEvaluation = baselineEvaluation;
    }

    public TuningSpec Spec { get; }

    public BaselineAssets Baseline { get; }

    public CandidateEvaluator Evaluator { get; }

    public CandidateEvaluation BaselineEvaluation { get; }

    public static TuningSession Load(string specPath, string? baseDirectory = null)
    {
        TuningSpec spec = TuningSpecParser.Load(specPath, baseDirectory);
        AircraftProfile profile = ProfileCatalog.Resolve(spec.Profile);
        ProfileCatalog.ValidatePerturbations(profile, spec.Perturbations);
        BaselineAssets baseline = BaselineLoader.Load(spec);
        CandidateEvaluator evaluator = CandidateEvaluator.Create(spec, baseline, profile.Id);
        CandidateEvaluation baselineEvaluation = evaluator.EvaluateBaseline();
        var waivers = new HashSet<string>(spec.Baseline.GateWaivers, StringComparer.Ordinal);
        List<GateFailure> unwaivedTrain = baselineEvaluation.Failures.Where(failure => !waivers.Contains(failure.RuleId)).ToList();
        List<GateFailure> unwaivedHoldout = baselineEvaluation.HoldoutFailures.Where(failure => !waivers.Contains(failure.RuleId)).ToList();
        if (!baselineEvaluation.TrainFeasible && (unwaivedTrain.Count > 0 || baselineEvaluation.Failures.Count == 0))
        {
            string detail = unwaivedTrain.Count == 0
                ? (baselineEvaluation.BuildError ?? "non-finite cost")
                : unwaivedTrain[0].RuleId + " (" + unwaivedTrain[0].ConditionId + "/" + unwaivedTrain[0].ScenarioId + "): " + unwaivedTrain[0].Message;
            throw new TuningSpecException($"frozen baseline is rejected by the declared train/perturbation gates: {detail}");
        }

        if (!baselineEvaluation.HoldoutPassed && (unwaivedHoldout.Count > 0 || baselineEvaluation.HoldoutFailures.Count == 0))
        {
            GateFailure? first = unwaivedHoldout.Count > 0 ? unwaivedHoldout[0] : null;
            string detail = first is null ? "holdout validation failed" : $"{first.RuleId} ({first.ScenarioId}): {first.Message}";
            throw new TuningSpecException($"frozen baseline is rejected by the declared held-out gates: {detail}");
        }

        return new TuningSession(spec, baseline, evaluator, baselineEvaluation);
    }

    /// <summary>Evaluates a physical parameter override map (defaults for omitted parameters) through the normal candidate path.</summary>
    public CandidateEvaluation EvaluatePhysical(IReadOnlyDictionary<string, double> overrides, bool includeHoldout = true, string source = "physical")
    {
        double[] unit = (double[])Evaluator.DefaultUnit.Clone();
        foreach ((string id, double physical) in overrides)
        {
            ParameterSpec parameter = Spec.Controller.Parameters.SingleOrDefault(p => p.Id == id)
                ?? throw new ArgumentException($"unknown parameter id '{id}'", nameof(overrides));
            if (!double.IsFinite(physical) || physical < parameter.Min || physical > parameter.Max)
            {
                throw new ArgumentOutOfRangeException(nameof(overrides), $"parameter '{id}' value {physical} is outside [{parameter.Min}, {parameter.Max}]");
            }

            int index = IndexOf(parameter);
            unit[index] = parameter.UnitFromPhysical(physical);
        }

        CandidateEvaluation evaluation = Evaluator.EvaluateTrain(unit, 0, source);
        return includeHoldout ? Evaluator.EvaluateHoldout(evaluation) : evaluation;
    }

    /// <summary>Evaluates an arbitrary unit vector, including deliberately invalid vectors for error-handling tests.</summary>
    public CandidateEvaluation EvaluateUnit(double[] unit, bool includeHoldout = false, string source = "api")
    {
        CandidateEvaluation evaluation = Evaluator.EvaluateTrain(unit, 0, source);
        return includeHoldout ? Evaluator.EvaluateHoldout(evaluation) : evaluation;
    }

    public SearchOutcome RunSearch(
        int? workersOverride = null,
        IReadOnlyList<double[]>? screeningOverride = null,
        int? budgetOverride = null) =>
        TuningSearch.Run(Spec, Evaluator, workersOverride, screeningOverride, budgetOverride);

    /// <summary>Runs search, then held-out validation only for reporting, plus one-at-a-time sensitivity diagnostics.</summary>
    public TuningRunResult RunTune(
        int? workersOverride = null,
        IReadOnlyList<double[]>? screeningOverride = null,
        int? budgetOverride = null)
    {
        SearchOutcome search = RunSearch(workersOverride, screeningOverride, budgetOverride);
        var sensitivity = new List<SensitivityResult>();
        double baselineTotal = BaselineEvaluation.TotalCost;
        for (int parameterIndex = 0; parameterIndex < Spec.Controller.Parameters.Count; parameterIndex++)
        {
            ParameterSpec parameter = Spec.Controller.Parameters[parameterIndex];
            foreach (int sign in new[] { -1, 1 })
            {
                double value = Math.Clamp(Evaluator.DefaultUnit[parameterIndex] + (sign * 0.10), 0.0, 1.0);
                if (Math.Abs(value - Evaluator.DefaultUnit[parameterIndex]) <= 1e-12)
                {
                    continue;
                }

                double[] unit = (double[])Evaluator.DefaultUnit.Clone();
                unit[parameterIndex] = value;
                CandidateEvaluation evaluation = Evaluator.EvaluateTrain(unit, 100000 + sensitivity.Count, "sensitivity");
                double delta = double.IsFinite(evaluation.TotalCost) && double.IsFinite(baselineTotal)
                    ? evaluation.TotalCost - baselineTotal
                    : double.NaN;
                sensitivity.Add(new SensitivityResult(
                    parameter.Id,
                    sign < 0 ? "decrease" : "increase",
                    value,
                    parameter.PhysicalFromUnit(value),
                    evaluation.PerformanceCost,
                    evaluation.RegularizationCost,
                    evaluation.TotalCost,
                    evaluation.TrainFeasible,
                    evaluation.FirstFailure,
                    evaluation,
                    delta));
            }
        }

        // Held-out validation is deliberately after the winner is fixed. It cannot change ranking or feasibility.
        var topTrain = TuningSearch.TopFeasible(search.Trials, 5);
        var updatedByIndex = new Dictionary<int, CandidateEvaluation>();
        CandidateEvaluation winner = search.Best;
        foreach (CandidateEvaluation candidate in topTrain)
        {
            CandidateEvaluation validated = Evaluator.EvaluateHoldout(candidate);
            updatedByIndex[candidate.Index] = validated;
            if (candidate.Index == search.Best.Index)
            {
                winner = validated;
            }
        }

        CandidateEvaluation[] topCandidates = topTrain
            .Select(c => updatedByIndex.TryGetValue(c.Index, out CandidateEvaluation? updated) ? updated : c)
            .ToArray();
        bool validatedWinner = winner.TrainFeasible && winner.HoldoutEvaluated && winner.HoldoutPassed;
        string status = validatedWinner ? "train_feasible_holdout_passed_no_promotion" : "train_feasible_holdout_failed_no_promotion";
        var worst = TuningSearch.WorstCases(search.Trials.Concat(sensitivity.Select(s => s.Evaluation)), 5);
        return new TuningRunResult(this, BuildReferenceCopy(), search, BaselineEvaluation, winner, topCandidates, sensitivity, worst, validatedWinner, status);
    }

    private BaselineReference BuildReferenceCopy()
    {
        // Baseline metrics are already embedded in the baseline evaluation; relative rules for finalist validation
        // used the evaluator's immutable reference. Expose a read-only lookup built from baseline conditions.
        var metrics = new Dictionary<string, IReadOnlyDictionary<string, double>>(StringComparer.Ordinal);
        foreach ((string key, ScenarioEvaluation evaluation) in BaselineEvaluation.Conditions)
        {
            if (evaluation.Scenario.Id != "-")
            {
                metrics[key] = evaluation.Metrics;
            }
        }

        return new BaselineReference(metrics);
    }

    private int IndexOf(ParameterSpec parameter)
    {
        for (int index = 0; index < Spec.Controller.Parameters.Count; index++)
        {
            if (ReferenceEquals(Spec.Controller.Parameters[index], parameter))
            {
                return index;
            }
        }

        throw new InvalidOperationException("parameter is not part of this tuning spec");
    }
}
