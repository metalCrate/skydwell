using System;
using System.Collections.Generic;
using System.IO;
using System.Linq;
using AircraftTuner.Engine;
using AircraftTuner.Model;
using AircraftTuner.Spec;
using Xunit;

namespace AircraftTuner.Tests;

/// <summary>
/// B2R_3 opt-in tuner extensions: frozen-baseline gate waivers (baseline only) and declared screening
/// seeds. Existing specs without these keys keep the original strict baseline and Halton-only behavior.
/// </summary>
public sealed class B2RBaselineWaiverTests
{
    private static string SyntheticText() => File.ReadAllText(TestSupport.SyntheticSpec);

    private static string AddBaselineWaivers(string text, params string[] ruleIds)
    {
        string anchor = "  atmosphere_pack_sha256:";
        int index = text.IndexOf(anchor, StringComparison.Ordinal);
        Assert.True(index >= 0);
        int lineEnd = text.IndexOf('\n', index);
        string insertion = "\n  gate_waivers: [" + string.Join(", ", ruleIds) + "]";
        return text[..(lineEnd + 1)] + insertion + text[(lineEnd + 1)..];
    }

    private static string AddSearchBlockLine(string text, string block)
    {
        string anchor = "  workers: 1\n";
        return text.Replace(anchor, anchor + block, StringComparison.Ordinal);
    }

    private static string AddRulesAfterHeader(string text, string rules)
    {
        string anchor = "gates:\n  rules:\n";
        Assert.Contains(anchor, text, StringComparison.Ordinal);
        return text.Replace(anchor, anchor + rules, StringComparison.Ordinal);
    }

    private static string ImpossibleRule(string id) =>
        $"    - {{id: {id}, category: handling, metric: load_factor_max, protocols: [roll_pulse], min: 1000.0}}\n";

    [Fact]
    public void ParserAcceptsOptionalBaselineWaiversAndPartialSeedCandidates()
    {
        string text = AddBaselineWaivers(SyntheticText(), "handling_pitch_load_late_oscillation");
        text = AddSearchBlockLine(text,
            "  seed_candidates:\n" +
            "    - {roll_damping_s: 0.50, yaw_damping_s: 0.50}\n" +
            "    - {pitch_tail_exponent: 0.80}\n");
        string temp = TestSupport.WriteTempFile(text, ".tune.yaml");
        TuningSpec spec = TuningSpecParser.Load(temp, TestSupport.Root);

        Assert.Equal(new[] { "handling_pitch_load_late_oscillation" }, spec.Baseline.GateWaivers);
        Assert.Equal(2, spec.Search.SeedCandidates.Count);
        Assert.Equal(0.50, spec.Search.SeedCandidates[0]["roll_damping_s"]);
        Assert.Equal(0.50, spec.Search.SeedCandidates[0]["yaw_damping_s"]);
        Assert.False(spec.Search.SeedCandidates[0].ContainsKey("pitch_tail_exponent"));
        Assert.Equal(0.80, spec.Search.SeedCandidates[1]["pitch_tail_exponent"]);
        Assert.Single(spec.Search.SeedCandidates[1]);
    }

    [Fact]
    public void ExistingSpecsKeepEmptyWaiversAndSeeds()
    {
        TuningSpec spec = TuningSpecParser.Load(TestSupport.SyntheticSpec, TestSupport.Root);
        Assert.Empty(spec.Baseline.GateWaivers);
        Assert.Empty(spec.Search.SeedCandidates);
    }

    [Theory]
    [InlineData("gate_waivers: [not_a_declared_rule]", "unknown rule 'not_a_declared_rule'")]
    [InlineData("gate_waivers: [handling_pitch_load_late_oscillation, handling_pitch_load_late_oscillation]", "repeats rule 'handling_pitch_load_late_oscillation'")]
    [InlineData("gate_waivers: [\"\"]", "must be a non-empty string")]
    [InlineData("gate_waivers: [validity.state_finite]", "cannot waive validity rule 'validity.state_finite'")]
    [InlineData("gate_waivers: [validity.simulation]", "cannot waive validity rule 'validity.simulation'")]
    [InlineData("gate_waivers: [validity.aero_flags]", "cannot waive validity rule 'validity.aero_flags'")]
    public void InvalidBaselineWaiversAreRejected(string waiverLine, string expectedMessage)
    {
        string text = SyntheticText().Replace(
            "  atmosphere_pack_sha256: 9a805b4b2ac760697a8f6f1d212c1020402dc23b4f91b05a42fac1d130837824\n",
            "  atmosphere_pack_sha256: 9a805b4b2ac760697a8f6f1d212c1020402dc23b4f91b05a42fac1d130837824\n  " + waiverLine + "\n",
            StringComparison.Ordinal);
        string temp = TestSupport.WriteTempFile(text, ".tune.yaml");
        TuningSpecException error = Assert.Throws<TuningSpecException>(() => TuningSpecParser.Load(temp, TestSupport.Root));
        Assert.Contains(expectedMessage, error.Message, StringComparison.Ordinal);
    }

    [Fact]
    public void InvalidSeedCandidatesAreRejectedAtParseTime()
    {
        string baseText = SyntheticText();
        (string Block, string Expected)[] cases =
        [
            ("  seed_candidates:\n    - {no_such_parameter: 1.0}\n", "unknown parameter 'no_such_parameter'"),
            ("  seed_candidates:\n    - {roll_damping_s: 9.0}\n", "lies outside"),
            ("  seed_candidates:\n    - {}\n", "must set at least one parameter"),
            ("  seed_candidates:\n    - {roll_damping_s: .nan}\n", "must be a finite number"),
        ];
        foreach ((string block, string expected) in cases)
        {
            string temp = TestSupport.WriteTempFile(AddSearchBlockLine(baseText, block), ".tune.yaml");
            TuningSpecException error = Assert.Throws<TuningSpecException>(() => TuningSpecParser.Load(temp, TestSupport.Root));
            Assert.Contains(expected, error.Message, StringComparison.Ordinal);
        }

        var manySeeds = new System.Text.StringBuilder("  seed_candidates:\n");
        for (int index = 0; index < 24; index++)
        {
            manySeeds.Append("    - {roll_damping_s: 0.3").Append(index % 10).Append("}\n");
        }

        string tooMany = TestSupport.WriteTempFile(AddSearchBlockLine(baseText, manySeeds.ToString()), ".tune.yaml");
        TuningSpecException tooManyError = Assert.Throws<TuningSpecException>(() => TuningSpecParser.Load(tooMany, TestSupport.Root));
        Assert.Contains("must fit inside search.max_evaluations", tooManyError.Message, StringComparison.Ordinal);
    }

    [Fact]
    public void WaiverAllowsOnlyDeclaredBaselineResidualsAndStillGatesCandidates()
    {
        const string rule = "b2r_test_baseline_only";
        string failing = AddRulesAfterHeader(SyntheticText(), ImpossibleRule(rule));

        string unwaivedTemp = TestSupport.WriteTempFile(failing, ".tune.yaml");
        TuningSpecException error = Assert.Throws<TuningSpecException>(() => TuningSession.Load(unwaivedTemp, TestSupport.Root));
        Assert.Contains("frozen baseline is rejected by the declared train/perturbation gates", error.Message, StringComparison.Ordinal);
        Assert.Contains(rule, error.Message, StringComparison.Ordinal);

        string waivedTemp = TestSupport.WriteTempFile(AddBaselineWaivers(failing, rule), ".tune.yaml");
        TuningSession waived = TuningSession.Load(waivedTemp, TestSupport.Root);
        Assert.False(waived.BaselineEvaluation.TrainFeasible);
        Assert.Contains(waived.BaselineEvaluation.Failures, failure => failure.RuleId == rule && failure.ConditionId == "train");
        Assert.Contains(waived.BaselineEvaluation.HoldoutFailures, failure => failure.RuleId == rule && failure.ConditionId == "holdout");

        // The waiver is for loading/validating the baseline only. A candidate (even the default map)
        // is still evaluated against the declared rule and remains infeasible while it fails.
        CandidateEvaluation candidate = waived.EvaluatePhysical(new Dictionary<string, double>(), includeHoldout: true, source: "test");
        Assert.False(candidate.TrainFeasible);
        Assert.Contains(candidate.Failures, failure => failure.RuleId == rule);
        Assert.False(candidate.Accepted);
    }

    [Fact]
    public void UnwaivedBaselineFailureStillFailsLoadWhenAnotherFailureIsWaived()
    {
        string text = AddRulesAfterHeader(SyntheticText(), ImpossibleRule("b2r_test_waived") + ImpossibleRule("b2r_test_unwaived"));
        text = AddBaselineWaivers(text, "b2r_test_waived");
        string temp = TestSupport.WriteTempFile(text, ".tune.yaml");
        TuningSpecException error = Assert.Throws<TuningSpecException>(() => TuningSession.Load(temp, TestSupport.Root));
        Assert.Contains("frozen baseline is rejected by the declared train/perturbation gates", error.Message, StringComparison.Ordinal);
        Assert.Contains("b2r_test_unwaived", error.Message, StringComparison.Ordinal);
        Assert.DoesNotContain("b2r_test_waived (", error.Message, StringComparison.Ordinal);
    }

    [Fact]
    public void DeclaredSeedsAreScreenedInOrderAfterBaselineBeforeHaltonFill()
    {
        string text = AddSearchBlockLine(SyntheticText(),
            "  seed_candidates:\n" +
            "    - {roll_damping_s: 0.50, yaw_damping_s: 0.50}\n" +
            "    - {pitch_tail_exponent: 0.80}\n");
        string temp = TestSupport.WriteTempFile(text, ".tune.yaml");
        TuningSession session = TuningSession.Load(temp, TestSupport.Root);

        // Synthetic sample: screen_candidates=5. Baseline + two seeds + two Halton fills = five screening trials.
        SearchOutcome first = session.RunSearch(workersOverride: 1, budgetOverride: 5);
        SearchOutcome second = session.RunSearch(workersOverride: 2, budgetOverride: 5);
        Assert.Equal(5, first.Budget);
        Assert.Equal(5, first.ScreenCount);
        Assert.Equal(5, first.Trials.Count);
        Assert.Equal(0, first.EvaluationsUsed - first.Budget);

        CandidateEvaluation baseline = first.Trials[0];
        Assert.Equal("screen", baseline.Source);
        Assert.Equal(session.Spec.Controller.Parameters.Select(p => p.Default).ToArray(), session.Spec.Controller.Parameters.Select(p => baseline.Parameters[p.Id]).ToArray());
        Assert.Equal(0.50, first.Trials[1].Parameters["roll_damping_s"]);
        Assert.Equal(0.50, first.Trials[1].Parameters["yaw_damping_s"]);
        Assert.Equal(1.0, first.Trials[1].Parameters["pitch_tail_exponent"]);
        Assert.Equal(0.40, first.Trials[2].Parameters["roll_damping_s"]);
        Assert.Equal(0.80, first.Trials[2].Parameters["pitch_tail_exponent"]);
        Assert.All(first.Trials, trial => Assert.Equal("screen", trial.Source));

        // Workers 1 and 2 produce identical screening trials in identical index order.
        Assert.Equal(first.Trials.Count, second.Trials.Count);
        for (int index = 0; index < first.Trials.Count; index++)
        {
            Assert.Equal(first.Trials[index].Parameters, second.Trials[index].Parameters);
            Assert.Equal(first.Trials[index].PerformanceCost, second.Trials[index].PerformanceCost);
            Assert.Equal(first.Trials[index].TrainFeasible, second.Trials[index].TrainFeasible);
        }
    }

    [Fact]
    public void SeedsBeyondConfiguredScreenCountExpandScreeningWithinBudget()
    {
        string text = AddSearchBlockLine(SyntheticText(),
            "  seed_candidates:\n" +
            "    - {roll_damping_s: 0.45}\n" +
            "    - {roll_damping_s: 0.50}\n" +
            "    - {roll_damping_s: 0.55}\n" +
            "    - {roll_damping_s: 0.60}\n" +
            "    - {roll_damping_s: 0.65}\n");
        TuningSession session = TuningSession.Load(TestSupport.WriteTempFile(text, ".tune.yaml"), TestSupport.Root);
        SearchOutcome outcome = session.RunSearch(workersOverride: 1, budgetOverride: 6);
        Assert.Equal(6, outcome.ScreenCount);
        Assert.Equal(6, outcome.Trials.Count);
        Assert.Equal(0.45, outcome.Trials[1].Parameters["roll_damping_s"]);
        Assert.Equal(0.65, outcome.Trials[5].Parameters["roll_damping_s"]);

        Assert.Throws<ArgumentOutOfRangeException>(() => session.RunSearch(workersOverride: 1, budgetOverride: 5));
    }

    [Fact]
    public void ReservedNominalPerturbationIdAndValidityRuleIdAreRejected()
    {
        string nominalPerturbation = SyntheticText().Replace(
            "  - id: slew_reduced_20pct\n",
            "  - id: nominal\n",
            StringComparison.Ordinal);
        string nominalTemp = TestSupport.WriteTempFile(nominalPerturbation, ".tune.yaml");
        TuningSpecException nominalError = Assert.Throws<TuningSpecException>(() => TuningSpecParser.Load(nominalTemp, TestSupport.Root));
        Assert.Contains("perturbation id 'nominal' is reserved", nominalError.Message, StringComparison.Ordinal);

        string validityRule = AddRulesAfterHeader(SyntheticText(), ImpossibleRule("validity.custom_override"));
        string validityTemp = TestSupport.WriteTempFile(validityRule, ".tune.yaml");
        TuningSpecException validityError = Assert.Throws<TuningSpecException>(() => TuningSpecParser.Load(validityTemp, TestSupport.Root));
        Assert.Contains("reserved validity rule id 'validity.custom_override'", validityError.Message, StringComparison.Ordinal);
    }

    [Fact]
    public void ScreeningConsumingFullBudgetOrExceedingConfiguredScreenCountReportsAccurately()
    {
        // Configure screen_candidates=4, max_evaluations=6, and 5 seeds (1 + 5 = 6 == budget > screen_candidates).
        string text = SyntheticText()
            .Replace("  max_evaluations: 24\n", "  max_evaluations: 6\n", StringComparison.Ordinal)
            .Replace("  screen_candidates: 5\n", "  screen_candidates: 4\n", StringComparison.Ordinal);
        text = AddSearchBlockLine(text,
            "  seed_candidates:\n" +
            "    - {roll_damping_s: 0.45}\n" +
            "    - {roll_damping_s: 0.50}\n" +
            "    - {roll_damping_s: 0.55}\n" +
            "    - {roll_damping_s: 0.60}\n" +
            "    - {roll_damping_s: 0.65}\n");
        string temp = TestSupport.WriteTempFile(text, ".tune.yaml");
        TuningSession session = TuningSession.Load(temp, TestSupport.Root);
        TuningRunResult run = session.RunTune(workersOverride: 1);

        Assert.Equal(6, run.Search.Budget);
        Assert.Equal(6, run.Search.EvaluationsUsed);
        Assert.Equal(6, run.Search.ScreenCount);
        Assert.Equal(0, run.Search.OptimizerEvaluations);
        Assert.Equal(0, run.Search.RestartsRun);
        Assert.All(run.Search.Trials, trial => Assert.Equal("screen", trial.Source));

        IReadOnlyDictionary<string, string> files = ReportWriter.Render(run);
        string report = files[ReportWriter.ReportFile];
        Assert.Contains("6` screening [1 baseline + 5 seed(s), 0 Halton, expanded from configured 4] + `0` shared-optimizer calls", report, StringComparison.Ordinal);
        Assert.Contains("no Halton fill needed", report, StringComparison.Ordinal);
        Assert.Contains("no Halton fill points were needed", report, StringComparison.Ordinal);

        using System.Text.Json.JsonDocument document = System.Text.Json.JsonDocument.Parse(files[ReportWriter.SummaryFile]);
        System.Text.Json.JsonElement search = document.RootElement.GetProperty("search");
        Assert.Equal(6, search.GetProperty("screen_candidates").GetInt32());
        Assert.Equal(4, search.GetProperty("screen_candidates_configured").GetInt32());
        Assert.Equal(0, search.GetProperty("optimizer_evaluations").GetInt32());
        Assert.Equal(0, search.GetProperty("restarts_run").GetInt32());
    }

    [Fact]
    public void HaltonPointsUseEightDistinctPrimesWithoutCollapsingSixToEightDimensions()
    {
        double[] first = TuningSearch.HaltonPoint(1, 8);
        double[] second = TuningSearch.HaltonPoint(2, 8);
        double[] expectedFirst = [1.0 / 2.0, 1.0 / 3.0, 1.0 / 5.0, 1.0 / 7.0, 1.0 / 11.0, 1.0 / 13.0, 1.0 / 17.0, 1.0 / 19.0];
        for (int dimension = 0; dimension < 8; dimension++)
        {
            Assert.Equal(expectedFirst[dimension], first[dimension], 12);
        }

        // Dimensions 5..7 must remain distinct from dimensions 0..2 at every index.
        Assert.NotEqual(first[0], first[5]);
        Assert.NotEqual(first[1], first[6]);
        Assert.NotEqual(first[2], first[7]);
        Assert.NotEqual(second[0], second[5]);
        Assert.NotEqual(second[1], second[6]);
        Assert.NotEqual(second[2], second[7]);
    }
}
