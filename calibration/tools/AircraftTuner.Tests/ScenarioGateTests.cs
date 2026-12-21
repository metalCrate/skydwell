using System;
using System.Collections.Generic;
using System.Linq;
using AircraftTuner.Engine;
using AircraftTuner.Model;
using Xunit;

namespace AircraftTuner.Tests;

public sealed class ScenarioGateTests
{
    [Fact]
    public void F16ScenarioMatrixCoversRequiredProtocolsMetricsAndDistinctHeldOutDensity()
    {
        TuningSession session = TestSupport.F16Session.Value;
        TuningSpec spec = session.Spec;
        ScenarioProtocol[] required =
        [
            ScenarioProtocol.PitchPull,
            ScenarioProtocol.PitchReversal,
            ScenarioProtocol.RollPulse,
            ScenarioProtocol.YawDoublet,
            ScenarioProtocol.OppositeStickReversal,
            ScenarioProtocol.LoadedRollingPull,
        ];
        foreach (ScenarioProtocol protocol in required)
        {
            Assert.Contains(spec.Scenarios.Train, s => s.Protocol == protocol);
            Assert.Contains(spec.Scenarios.Holdout, s => s.Protocol == protocol);
        }

        Assert.Contains(spec.Scenarios.Train, s => s.Protocol == ScenarioProtocol.PitchPull && s.Trim == ScenarioTrim.Trimmed);
        Assert.Contains(spec.Scenarios.Train, s => s.Protocol == ScenarioProtocol.PitchPull && s.Trim == ScenarioTrim.Untrimmed);
        ScenarioSpec loaded = Assert.Single(spec.Scenarios.Train, s => s.Protocol == ScenarioProtocol.LoadedRollingPull);
        Assert.Equal(2.5, loaded.TargetLoadFactor);
        Assert.True(loaded.Stick.Sum(s => s.Pitch) > 0.0 && loaded.Stick.Sum(s => s.Roll) > 0.0);

        Assert.DoesNotContain(spec.Scenarios.Train.Select(s => s.Seed), seed => spec.Scenarios.Holdout.Any(h => h.Seed == seed));
        var trainConditions = spec.Scenarios.Train.Select(s => (s.AltitudeM, s.Mach)).ToHashSet();
        var holdoutConditions = spec.Scenarios.Holdout.Select(s => (s.AltitudeM, s.Mach)).ToHashSet();
        Assert.True(holdoutConditions.Count >= 5);
        Assert.Contains(holdoutConditions, c => !trainConditions.Contains(c));
        Assert.True(spec.Scenarios.Holdout.Count >= 5);
        Assert.True(spec.Scenarios.Holdout.Sum(s => s.DurationS) > 0);
        Assert.All(spec.Scenarios.Holdout, s => Assert.Contains("holdout", s.Id, StringComparison.Ordinal));

        CandidateEvaluation baseline = session.BaselineEvaluation;
        Assert.Equal(spec.Scenarios.Train.Count * (1 + spec.Perturbations.Count) + spec.Scenarios.Holdout.Count, baseline.Conditions.Count);
        foreach (ScenarioEvaluation evaluation in baseline.Conditions.Values)
        {
            Assert.True(evaluation.Passed, evaluation.Scenario.Id + " " + evaluation.ConditionId + " " + string.Join("; ", evaluation.Failures.Select(f => f.Message)));
            Assert.Equal("None", evaluation.AeroFlags);
            Assert.Equal(MetricCatalog.All.Count, evaluation.Metrics.Count);
            foreach ((string metric, double value) in evaluation.Metrics)
            {
                Assert.True(double.IsFinite(value), metric);
            }

            Assert.Equal(1.0, evaluation.Metrics["state_finite"]);
            Assert.Equal(1.0, evaluation.Metrics["aero_flags_none"]);
        }

        ScenarioEvaluation sample = baseline.Find("train", "train_pitch_pull_trimmed")!;
        foreach (string requiredMetric in new[]
                 {
                     "load_factor_onset_time_s", "load_factor_rise_time_s", "load_factor_overshoot_ratio",
                     "pitch_rate_dps_settling_time_s", "pitch_rate_dps_late_amplitude_ratio",
                     "pitch_rate_dps_late_zero_crossings", "max_slew_usage_fraction", "surface_saturation_fraction",
                     "stick_saturation_fraction", "roll_rate_dps_peak_abs", "roll_rate_dps_final_abs",
                     "yaw_rate_dps_peak_abs", "sideslip_deg_peak_abs", "sideslip_deg_final_abs",
                     "load_factor_max", "load_factor_min", "mean_specific_excess_power_mps",
                 })
        {
            Assert.True(sample.Metrics.ContainsKey(requiredMetric), $"missing metric {requiredMetric}");
        }

        Assert.All(spec.Gates.Rules, rule => Assert.DoesNotContain("specific_excess_power", rule.Metric, StringComparison.Ordinal));
        Assert.All(spec.SoftCost.Terms, term => Assert.DoesNotContain("specific_excess_power", term.Metric, StringComparison.Ordinal));
    }

    [Fact]
    public void F16GatesRejectFlatTailPitchCandidateAcrossEnvelopeHandlingAndNonRegressionCategories()
    {
        TuningSession session = TestSupport.F16Session.Value;
        CandidateEvaluation flat = session.EvaluatePhysical(new Dictionary<string, double> { ["pitch_tail_exponent"] = 0.0 }, includeHoldout: true);
        Assert.NotNull(flat.Asset);
        Assert.Null(flat.BuildError);
        Assert.False(flat.TrainFeasible);
        Assert.False(flat.Accepted);
        Assert.Equal(double.PositiveInfinity, flat.ObjectiveValue);
        Assert.Contains("pitch_tail_exponent:min", flat.BoundHits);

        Assert.Contains(flat.Failures, f => f.RuleId == "envelope_load_factor_max" && f.ConditionId == "train");
        Assert.Contains(flat.Failures, f => f.RuleId == "handling_pitch_load_late_oscillation" && f.ConditionId == "train");
        Assert.Contains(flat.Failures, f => f.RuleId == "nonregression_pitch_rate_peak" && f.ConditionId == "train");
        Assert.Contains(flat.Failures, f => f.Category == GateCategory.Envelope);
        Assert.Contains(flat.Failures, f => f.Category == GateCategory.Handling);
        Assert.Contains(flat.Failures, f => f.Category == GateCategory.NonRegression);
        Assert.NotEmpty(flat.HoldoutFailures);

        CandidateEvaluation baseline = session.BaselineEvaluation;
        Assert.True(TuningSearch.IsBetter(baseline, flat));
        Assert.False(TuningSearch.IsBetter(flat, baseline));
    }

    [Fact]
    public void F16GatesRejectTrackAUnderDampedLateralCandidateOnEnvelopeHandlingAndNonRegression()
    {
        TuningSession session = TestSupport.F16Session.Value;
        CandidateEvaluation trackA = session.EvaluatePhysical(new Dictionary<string, double> { ["lateral_tail_exponent"] = 1.0 }, includeHoldout: true);
        Assert.NotNull(trackA.Asset);
        Assert.False(trackA.TrainFeasible);
        Assert.False(trackA.HoldoutPassed);
        Assert.False(trackA.Accepted);
        Assert.Equal(double.PositiveInfinity, trackA.ObjectiveValue);

        foreach (string rule in new[]
                 {
                     "envelope_roll_rate_peak",
                     "nonregression_roll_rate_peak",
                     "nonregression_sideslip_peak",
                     "nonregression_yaw_rate_peak",
                 })
        {
            Assert.Contains(trackA.Failures, f => f.RuleId == rule && f.ConditionId == "train");
        }

        Assert.Contains(trackA.HoldoutFailures, f => f.RuleId == "handling_sideslip_late_oscillation");
        Assert.Contains(trackA.HoldoutFailures, f => f.RuleId == "handling_yaw_rate_late_oscillation");
        Assert.Contains(trackA.Failures, f => f.Category == GateCategory.Envelope);
        Assert.Contains(trackA.Failures, f => f.Category == GateCategory.NonRegression);
        Assert.Contains(trackA.HoldoutFailures, f => f.Category == GateCategory.Handling);
    }

    [Fact]
    public void CandidatePassingNominalButFailingASlewCornerIsInfeasibleAndCannotWin()
    {
        TuningSession session = TestSupport.F16Session.Value;
        double[] cornerOnlyUnit = TestSupport.UnitForPhysical(session, new Dictionary<string, double> { ["roll_damping_s"] = 0.2657 });
        CandidateEvaluation candidate = session.Evaluator.EvaluateTrain(cornerOnlyUnit, 0, "corner_probe");
        Assert.NotNull(candidate.Asset);
        Assert.False(candidate.TrainFeasible);
        Assert.Equal(double.PositiveInfinity, candidate.ObjectiveValue);

        // Every nominal train case passes; at least the increased-slew corner fails, so the candidate is infeasible.
        foreach (ScenarioSpec scenario in session.Spec.Scenarios.Train)
        {
            ScenarioEvaluation nominal = candidate.Find("train", scenario.Id)!;
            Assert.True(nominal.Passed, $"{scenario.Id}: {string.Join("; ", nominal.Failures.Select(f => f.RuleId + ": " + f.Message))}");
        }

        Assert.Contains(candidate.Failures, f => f.ConditionId == "train@slew_increased_20pct" && f.RuleId == "nonregression_roll_rate_peak");
        Assert.All(candidate.Failures, f => Assert.NotEqual("train", f.ConditionId));

        SearchOutcome search = TuningSearch.Run(
            session.Spec,
            session.Evaluator,
            workersOverride: 1,
            screeningOverride: new[] { cornerOnlyUnit, (double[])session.Evaluator.DefaultUnit.Clone() },
            budgetOverride: 2);
        Assert.Equal(2, search.Budget);
        Assert.Equal(2, search.Trials.Count);
        Assert.False(search.Trials[0].TrainFeasible);
        Assert.Equal(double.PositiveInfinity, search.Trials[0].ObjectiveValue);
        Assert.Equal(1, search.Best.Index);
        Assert.True(search.Best.TrainFeasible);
        Assert.Equal(search.Budget, search.EvaluationsUsed);
    }

    [Fact]
    public void TrainFeasibleCandidateFailingHeldOutIsReportedAsNotValidatedAndNotRecommended()
    {
        TuningSession session = TestSupport.F16Session.Value;
        double[] holdoutFailUnit = TestSupport.UnitForPhysical(session, new Dictionary<string, double> { ["pitch_tail_exponent"] = 1.105 });
        CandidateEvaluation candidate = session.Evaluator.EvaluateTrain(holdoutFailUnit, 0, "holdout_probe");
        Assert.True(candidate.TrainFeasible);
        Assert.False(candidate.HoldoutEvaluated);
        Assert.True(double.IsFinite(candidate.ObjectiveValue));
        Assert.True(candidate.ObjectiveValue < session.BaselineEvaluation.ObjectiveValue);

        CandidateEvaluation validated = session.Evaluator.EvaluateHoldout(candidate);
        Assert.True(validated.HoldoutEvaluated);
        Assert.False(validated.HoldoutPassed);
        Assert.False(validated.Accepted);
        Assert.Contains(validated.HoldoutFailures, f => f.ConditionId == "holdout" && f.RuleId == "nonregression_pitch_rate_settling");

        TuningRunResult run = session.RunTune(
            workersOverride: 1,
            screeningOverride: new[] { holdoutFailUnit, (double[])session.Evaluator.DefaultUnit.Clone() },
            budgetOverride: 2);
        Assert.Equal(2, run.Search.Budget);
        Assert.Equal(2, run.Search.EvaluationsUsed);
        Assert.Equal(0, run.Search.Best.Index);
        Assert.Equal(0, run.Winner.Index);
        Assert.True(run.Winner.TrainFeasible);
        Assert.False(run.Winner.HoldoutPassed);
        Assert.False(run.Winner.Accepted);
        Assert.False(run.WinnerValidated);
        Assert.Contains("holdout_failed", run.Status, StringComparison.Ordinal);
        Assert.Equal(0, run.Search.Best.Index);

        // The baseline itself validates, so the veto is the candidate's held-out failure, not a broken reference.
        Assert.True(session.BaselineEvaluation.HoldoutPassed);
    }

    [Fact]
    public void SyntheticProfileExercisesTheSameGateEngineWithItsOwnSpecAndBaseline()
    {
        TuningSession synthetic = TestSupport.SyntheticSession.Value;
        CandidateEvaluation baseline = synthetic.BaselineEvaluation;
        Assert.True(baseline.TrainFeasible);
        Assert.True(baseline.HoldoutPassed);
        Assert.Contains(synthetic.Spec.Gates.Rules, r => r.Category == GateCategory.Envelope);
        Assert.Contains(synthetic.Spec.Gates.Rules, r => r.Category == GateCategory.Handling);
        Assert.Contains(synthetic.Spec.Gates.Rules, r => r.Category == GateCategory.NonRegression);
        Assert.Contains(baseline.Conditions.Values, c => c.ConditionId == "train@slew_reduced_20pct");
        Assert.Contains(baseline.Conditions.Values, c => c.ConditionId == "train@slew_increased_20pct");
        Assert.All(baseline.Conditions.Values, c => Assert.True(c.Passed));
        GateRuleSpec f16Overshoot = TestSupport.F16Session.Value.Spec.Gates.Rules.Single(r => r.Id == "handling_pitch_load_overshoot");
        GateRuleSpec syntheticOvershoot = synthetic.Spec.Gates.Rules.Single(r => r.Id == "handling_pitch_load_overshoot");
        Assert.NotEqual(f16Overshoot.Max, syntheticOvershoot.Max);
    }
}
