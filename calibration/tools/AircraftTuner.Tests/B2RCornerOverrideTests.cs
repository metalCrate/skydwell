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
/// B2R_3 approved targeted corner bound: a gate rule may declare exact (train scenario, declared
/// perturbation) limit replacements. The override applies only to that pair; every nominal and other
/// corner condition keeps the base rule's limits. No wildcard, prefix or holdout matching.
/// </summary>
public sealed class B2RCornerOverrideTests
{
    private const string ProbeRuleId = "b2r_corner_override_probe";

    private static string SyntheticText() => File.ReadAllText(TestSupport.SyntheticSpec);

    private static string AddRulesAfterHeader(string text, string rules)
    {
        const string anchor = "gates:\n  rules:\n";
        Assert.Contains(anchor, text, StringComparison.Ordinal);
        return text.Replace(anchor, anchor + rules, StringComparison.Ordinal);
    }

    private static string ProbeRule(string overrides) =>
        "    - id: " + ProbeRuleId + "\n" +
        "      category: handling\n" +
        "      metric: load_factor_late_zero_crossings\n" +
        "      protocols: [pitch_pull]\n" +
        "      max: 100.0\n" +
        "      corner_overrides:\n" +
        overrides;

    private static string Override(
        string scenario = "train_pitch_pull_trimmed",
        string perturbation = "slew_increased_20pct",
        string limits = "          max: 101.0\n") =>
        "        - scenario: " + scenario + "\n" +
        "          perturbation: " + perturbation + "\n" +
        limits;

    private static TuningSpecException LoadFailure(string rule)
    {
        string temp = TestSupport.WriteTempFile(AddRulesAfterHeader(SyntheticText(), rule), ".tune.yaml");
        return Assert.Throws<TuningSpecException>(() => TuningSpecParser.Load(temp, TestSupport.Root));
    }

    [Fact]
    public void ParserAcceptsExactTrainScenarioAndPerturbationOverride()
    {
        string temp = TestSupport.WriteTempFile(
            AddRulesAfterHeader(SyntheticText(), ProbeRule(Override())),
            ".tune.yaml");
        TuningSpec spec = TuningSpecParser.Load(temp, TestSupport.Root);
        GateRuleSpec rule = Assert.Single(spec.Gates.Rules, candidate => candidate.Id == ProbeRuleId);
        Assert.Equal(100.0, rule.Max);
        GateCornerOverride cornerOverride = Assert.Single(rule.CornerOverrides);
        Assert.Equal("train_pitch_pull_trimmed", cornerOverride.ScenarioId);
        Assert.Equal("slew_increased_20pct", cornerOverride.PerturbationId);
        Assert.Null(cornerOverride.Min);
        Assert.Equal(101.0, cornerOverride.Max);
        Assert.Null(cornerOverride.BaselineMaxRegressionFraction);
        Assert.Null(cornerOverride.BaselineMinRetentionFraction);
        Assert.All(spec.Gates.Rules.Where(candidate => candidate.Id != ProbeRuleId), candidate => Assert.Empty(candidate.CornerOverrides));
    }

    [Fact]
    public void ExistingSamplesKeepEmptyCornerOverrides()
    {
        Assert.All(TuningSpecParser.Load(TestSupport.SyntheticSpec, TestSupport.Root).Gates.Rules, rule => Assert.Empty(rule.CornerOverrides));
        Assert.All(TuningSpecParser.Load(TestSupport.F16Spec, TestSupport.Root).Gates.Rules, rule => Assert.Empty(rule.CornerOverrides));
    }

    [Fact]
    public void TrackedSupersonicSpecDeclaresOnlyTheApprovedLowqElevatorPowerCornerOverride()
    {
        string path = Path.Combine(TestSupport.Root, "calibration", "f16a_supersonic", "f16a-supersonic.tune.yaml");
        TuningSpec spec = TuningSpecParser.Load(path, TestSupport.Root);
        GateRuleSpec overshoot = Assert.Single(spec.Gates.Rules, rule => rule.Id == "handling_pitch_pull_load_overshoot");
        Assert.Equal(0.65, overshoot.Max);
        GateCornerOverride cornerOverride = Assert.Single(overshoot.CornerOverrides);
        Assert.Equal("train_lowq_aoa_pull_11km_m090", cornerOverride.ScenarioId);
        Assert.Equal("elevator_power_increased_20pct", cornerOverride.PerturbationId);
        Assert.Equal(0.70, cornerOverride.Max);
        Assert.All(
            spec.Gates.Rules.Where(rule => rule.Id != "handling_pitch_pull_load_overshoot"),
            rule => Assert.Empty(rule.CornerOverrides));
    }

    [Theory]
    [InlineData("not_a_train_scenario", "slew_increased_20pct", "          max: 101.0\n", "not a declared train scenario")]
    [InlineData("holdout_pitch_pull_trimmed", "slew_increased_20pct", "          max: 101.0\n", "not a declared train scenario")]
    [InlineData("train_pitch_pull_trimmed", "not_a_perturbation", "          max: 101.0\n", "not declared in perturbations")]
    public void UnknownScenarioOrPerturbationOrHoldoutOnlyTargetIsRejected(string scenario, string perturbation, string limits, string expected)
    {
        string rule = ProbeRule(Override(scenario, perturbation, limits));
        TuningSpecException error = LoadFailure(rule);
        Assert.Contains(expected, error.Message, StringComparison.Ordinal);
    }

    [Fact]
    public void InvalidOverridesAreRejectedAtParseTime()
    {
        (string Rule, string Expected)[] cases =
        [
            (ProbeRule("        - scenario: train_pitch_pull_trimmed\n          perturbation: slew_increased_20pct\n          max: 101.0\n        - scenario: train_pitch_pull_trimmed\n          perturbation: slew_increased_20pct\n          max: 102.0\n"), "duplicate override"),
            (ProbeRule("        - scenario: train_pitch_pull_trimmed\n          perturbation: slew_increased_20pct\n"), "must declare min, max or a baseline relative limit"),
            (ProbeRule("        - scenario: train_pitch_pull_trimmed\n          perturbation: slew_increased_20pct\n          min: 2.0\n          max: 1.0\n"), "min cannot exceed max"),
        ];
        foreach ((string rule, string expected) in cases)
        {
            Assert.Contains(expected, LoadFailure(rule).Message, StringComparison.Ordinal);
        }

        string wrongProtocolRule =
            "    - id: " + ProbeRuleId + "\n" +
            "      category: handling\n" +
            "      metric: load_factor_late_zero_crossings\n" +
            "      protocols: [roll_pulse]\n" +
            "      max: 100.0\n" +
            "      corner_overrides:\n" +
            Override();
        Assert.Contains(
            "excluded by the rule's protocols filter",
            LoadFailure(wrongProtocolRule).Message,
            StringComparison.Ordinal);

        Assert.Contains(
            "must not be empty when present",
            LoadFailure("    - id: " + ProbeRuleId + "\n      category: handling\n      metric: load_factor_late_zero_crossings\n      protocols: [pitch_pull]\n      max: 100.0\n      corner_overrides: []\n").Message,
            StringComparison.Ordinal);
    }

    [Fact]
    public void OverrideIsExactMatchOnlyAndDoesNotAffectNominalOtherCornersOrOtherScenarios()
    {
        TuningRunResult run = TestSupport.SyntheticRun.Value;
        TuningSpec spec = run.Session.Spec;
        ScenarioSpec target = spec.Scenarios.Train.Single(scenario => scenario.Id == "train_pitch_pull_trimmed");
        ScenarioSpec other = spec.Scenarios.Train.Single(scenario => scenario.Id == "train_pitch_pull_untrimmed");
        ScenarioSpec holdout = spec.Scenarios.Holdout.Single(scenario => scenario.Id == "holdout_pitch_pull_trimmed");
        var rule = new GateRuleSpec(
            ProbeRuleId,
            GateCategory.Handling,
            "load_factor_overshoot_ratio",
            new[] { ScenarioProtocol.PitchPull },
            null,
            0.65,
            null,
            null)
        {
            CornerOverrides =
            [
                new GateCornerOverride(target.Id, "slew_increased_20pct", null, 0.70, null, null),
            ],
        };
        var gates = new GateSpec(new[] { rule });
        ScenarioEvaluation baseline = run.BaselineEvaluation.Find("train", target.Id)!;

        IReadOnlyDictionary<string, double> With(double value)
        {
            var metrics = new Dictionary<string, double>(baseline.Metrics, StringComparer.Ordinal);
            metrics["load_factor_overshoot_ratio"] = value;
            return metrics;
        }

        IReadOnlyList<GateFailure> Gate(ScenarioSpec scenario, string conditionId, string perturbationId, double value) =>
            GateEngine.EvaluateScenario(scenario, conditionId, scenario.Id.StartsWith("holdout", StringComparison.Ordinal) ? "holdout" : "train", perturbationId, With(value), null, run.BaselineReference, gates);

        // Target corner: the override replaces 0.65 with 0.70.
        Assert.Empty(Gate(target, "train@slew_increased_20pct", "slew_increased_20pct", 0.65));
        Assert.Empty(Gate(target, "train@slew_increased_20pct", "slew_increased_20pct", 0.68));
        Assert.Empty(Gate(target, "train@slew_increased_20pct", "slew_increased_20pct", 0.70));
        GateFailure over = Assert.Single(Gate(target, "train@slew_increased_20pct", "slew_increased_20pct", 0.70 + 1e-6));
        Assert.Equal(ProbeRuleId, over.RuleId);
        Assert.Contains("exceeds max 0.7", over.Message, StringComparison.Ordinal);

        // Same scenario, nominal and another perturbation keep 0.65.
        GateFailure nominal = Assert.Single(Gate(target, "train", "nominal", 0.68));
        Assert.Contains("exceeds max 0.65", nominal.Message, StringComparison.Ordinal);
        GateFailure otherCorner = Assert.Single(Gate(target, "train@slew_reduced_20pct", "slew_reduced_20pct", 0.68));
        Assert.Contains("exceeds max 0.65", otherCorner.Message, StringComparison.Ordinal);

        // Another pitch_pull scenario under the same named perturbation keeps 0.65.
        GateFailure otherScenario = Assert.Single(Gate(other, "train@slew_increased_20pct", "slew_increased_20pct", 0.68));
        Assert.Contains("exceeds max 0.65", otherScenario.Message, StringComparison.Ordinal);

        // Held-out nominal conditions are never matched by a train-corner override.
        GateFailure holdoutNominal = Assert.Single(Gate(holdout, "holdout", "nominal", 0.68));
        Assert.Contains("exceeds max 0.65", holdoutNominal.Message, StringComparison.Ordinal);
    }

    [Fact]
    public void ReportListsBaseLimitAndCornerOverrideException()
    {
        string temp = TestSupport.WriteTempFile(AddRulesAfterHeader(SyntheticText(), ProbeRule(Override())), ".tune.yaml");
        TuningSession session = TuningSession.Load(temp, TestSupport.Root);
        TuningRunResult run = session.RunTune(workersOverride: 1);
        string report = ReportWriter.Render(run)[ReportWriter.ReportFile];
        Assert.Contains("corner override `train_pitch_pull_trimmed` @ `slew_increased_20pct`: max 101", report, StringComparison.Ordinal);
        Assert.Contains("| `" + ProbeRuleId + "` | handling | `load_factor_late_zero_crossings` | pitch_pull | max 100; corner override", report, StringComparison.Ordinal);
    }

    [Fact]
    public void OverrideReplacesAllBaseLimitsIncludingMinAndBaselineRelativeLimits()
    {
        TuningRunResult run = TestSupport.SyntheticRun.Value;
        TuningSpec spec = run.Session.Spec;
        ScenarioSpec target = spec.Scenarios.Train.Single(scenario => scenario.Id == "train_pitch_pull_trimmed");
        ScenarioEvaluation baseline = run.BaselineEvaluation.Find("train", target.Id)!;
        double baseOvershoot = baseline.Metrics["load_factor_overshoot_ratio"];

        var rule = new GateRuleSpec(
            ProbeRuleId,
            GateCategory.NonRegression,
            "load_factor_overshoot_ratio",
            new[] { ScenarioProtocol.PitchPull },
            0.50,
            1.00,
            0.05,
            null)
        {
            CornerOverrides =
            [
                // Replace all base limits (min 0.50, max 1.00, baseline_max_regression_fraction 0.05) with only a looser min 0.10.
                new GateCornerOverride(target.Id, "slew_increased_20pct", 0.10, null, null, null),
                // Replace with baseline_max_regression_fraction 0.50.
                new GateCornerOverride(target.Id, "slew_reduced_20pct", null, null, 0.50, null),
            ],
        };
        var gates = new GateSpec(new[] { rule });

        IReadOnlyDictionary<string, double> With(double value)
        {
            var metrics = new Dictionary<string, double>(baseline.Metrics, StringComparer.Ordinal);
            metrics["load_factor_overshoot_ratio"] = value;
            return metrics;
        }

        IReadOnlyList<GateFailure> Gate(string conditionId, string perturbationId, double value) =>
            GateEngine.EvaluateScenario(target, conditionId, "train", perturbationId, With(value), null, run.BaselineReference, gates);

        // On slew_increased_20pct, base max (1.00) and regression limit are completely replaced by min 0.10.
        Assert.Empty(Gate("train@slew_increased_20pct", "slew_increased_20pct", 1.50));
        GateFailure belowOverrideMin = Assert.Single(Gate("train@slew_increased_20pct", "slew_increased_20pct", 0.05));
        Assert.Contains("below min 0.1", belowOverrideMin.Message, StringComparison.Ordinal);

        // Nominal still enforces base min 0.50 and baseline_max_regression_fraction 0.05.
        Assert.NotEmpty(Gate("train", "nominal", 0.40));
        Assert.NotEmpty(Gate("train", "nominal", baseOvershoot * 1.10));

        // On slew_reduced_20pct, baseline_max_regression_fraction 0.50 replaces base limits.
        ScenarioEvaluation cornerBaseline = run.BaselineEvaluation.Find("train@slew_reduced_20pct", target.Id)!;
        double cornerBaseOvershoot = cornerBaseline.Metrics["load_factor_overshoot_ratio"];
        Assert.Empty(Gate("train@slew_reduced_20pct", "slew_reduced_20pct", cornerBaseOvershoot * 1.25));
        GateFailure regressionOver = Assert.Single(Gate("train@slew_reduced_20pct", "slew_reduced_20pct", cornerBaseOvershoot * 1.60 + 0.01));
        Assert.Contains("regresses beyond baseline", regressionOver.Message, StringComparison.Ordinal);
    }

    [Theory]
    [InlineData("train_pitch_pull_trimmed", "nominal", "          max: 101.0\n", "not declared in perturbations")]
    [InlineData("train_pitch_pull_trimmed", "slew_increased_20pct", "          baseline_max_regression_fraction: -0.1\n", "baseline_max_regression_fraction must lie in [0, 5]")]
    [InlineData("train_pitch_pull_trimmed", "slew_increased_20pct", "          baseline_max_regression_fraction: 5.1\n", "baseline_max_regression_fraction must lie in [0, 5]")]
    [InlineData("train_pitch_pull_trimmed", "slew_increased_20pct", "          baseline_min_retention_fraction: -0.1\n", "baseline_min_retention_fraction must lie in [0, 1)")]
    [InlineData("train_pitch_pull_trimmed", "slew_increased_20pct", "          baseline_min_retention_fraction: 1.0\n", "baseline_min_retention_fraction must lie in [0, 1)")]
    public void InvalidOverrideBoundsAndNominalPerturbationAreRejected(string scenario, string perturbation, string limits, string expected)
    {
        string rule = ProbeRule(Override(scenario, perturbation, limits));
        TuningSpecException error = LoadFailure(rule);
        Assert.Contains(expected, error.Message, StringComparison.Ordinal);
    }
}
