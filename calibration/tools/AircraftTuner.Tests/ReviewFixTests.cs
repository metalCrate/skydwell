using System;
using System.Collections.Generic;
using System.IO;
using System.Linq;
using System.Reflection;
using AircraftTuner.Adapters;
using AircraftTuner.Engine;
using AircraftTuner.Model;
using Xunit;

namespace AircraftTuner.Tests;

/// <summary>Regression coverage for the findings raised by independent review 1642.</summary>
public sealed class ReviewFixTests
{
    [Theory]
    [InlineData("f16")]
    [InlineData("synthetic")]
    public void ShippedSpecsGateSurfaceAndSlewSaturationAndUseDeclaredTargetLoadFactor(string profile)
    {
        TuningSession session = profile == "f16" ? TestSupport.F16Session.Value : TestSupport.SyntheticSession.Value;
        TuningSpec spec = session.Spec;
        Assert.Equal(34, spec.Gates.Rules.Count);

        GateRuleSpec surface = spec.Gates.Rules.Single(rule => rule.Id == "handling_surface_saturation");
        Assert.Equal(GateCategory.Handling, surface.Category);
        Assert.Equal("surface_saturation_fraction", surface.Metric);
        Assert.Equal(0.02, surface.Max);
        Assert.Null(surface.Min);

        GateRuleSpec slew = spec.Gates.Rules.Single(rule => rule.Id == "handling_slew_saturation");
        Assert.Equal(GateCategory.Handling, slew.Category);
        Assert.Equal("slew_saturation_fraction", slew.Metric);
        Assert.Equal(0.20, slew.Max);
        Assert.Null(slew.Min);

        GateRuleSpec targetRule = spec.Gates.Rules.Single(rule => rule.Id == "handling_loaded_pull_attains_target");
        Assert.Equal(GateCategory.Handling, targetRule.Category);
        Assert.Equal("load_factor_target_attainment_ratio", targetRule.Metric);
        Assert.Equal(new[] { ScenarioProtocol.LoadedRollingPull }, targetRule.Protocols);
        double expectedMinimum = profile == "f16" ? 1.08 : 16.0 / 17.0;
        Assert.Equal(expectedMinimum, targetRule.Min!.Value, 14);
        Assert.Null(targetRule.Max);

        ScenarioSpec loadedTrain = spec.Scenarios.Train.Single(scenario => scenario.Protocol == ScenarioProtocol.LoadedRollingPull);
        Assert.NotNull(loadedTrain.TargetLoadFactor);
        double target = loadedTrain.TargetLoadFactor!.Value;
        ScenarioEvaluation baselineLoaded = session.BaselineEvaluation.Find("train", loadedTrain.Id)!;
        Assert.True(baselineLoaded.Passed);
        Assert.Equal(baselineLoaded.Metrics["load_factor_max"] / target, baselineLoaded.Metrics["load_factor_target_attainment_ratio"], 12);
        Assert.True(baselineLoaded.Metrics["load_factor_target_attainment_ratio"] >= targetRule.Min.Value);
        Assert.True(baselineLoaded.Metrics["surface_saturation_fraction"] <= surface.Max!.Value);
        Assert.True(baselineLoaded.Metrics["slew_saturation_fraction"] <= slew.Max!.Value);

        ScenarioSpec loadedHoldout = spec.Scenarios.Holdout.Single(scenario => scenario.Protocol == ScenarioProtocol.LoadedRollingPull);
        Assert.Equal(target, loadedHoldout.TargetLoadFactor);
        ScenarioEvaluation baselineHoldout = session.BaselineEvaluation.Find("holdout", loadedHoldout.Id)!;
        Assert.True(baselineHoldout.Passed);
        Assert.Equal(baselineHoldout.Metrics["load_factor_max"] / target, baselineHoldout.Metrics["load_factor_target_attainment_ratio"], 12);

        ScenarioSpec pitchPull = spec.Scenarios.Train.First(scenario => scenario.Protocol == ScenarioProtocol.PitchPull && scenario.Trim == ScenarioTrim.Trimmed);
        Assert.Equal(1.0, session.BaselineEvaluation.Find("train", pitchPull.Id)!.Metrics["load_factor_target_attainment_ratio"]);
    }

    [Fact]
    public void SaturationGateFailuresAreHandlingFailuresAndCannotBeOffsetByBaselineSoftCost()
    {
        TuningRunResult run = TestSupport.F16Run.Value;
        TuningSpec spec = run.Session.Spec;
        ScenarioSpec scenario = spec.Scenarios.Train.Single(s => s.Protocol == ScenarioProtocol.LoadedRollingPull);
        ScenarioEvaluation baseline = run.BaselineEvaluation.Find("train", scenario.Id)!;
        Assert.True(baseline.Passed);

        var baselineMetrics = new Dictionary<string, double>(baseline.Metrics, StringComparer.Ordinal);
        Assert.Empty(GateEngine.EvaluateScenario(scenario, "train", "train", "nominal", baselineMetrics, null, run.BaselineReference, spec.Gates));

        var slewOnly = new Dictionary<string, double>(baseline.Metrics, StringComparer.Ordinal) { ["slew_saturation_fraction"] = 0.21 };
        IReadOnlyList<GateFailure> slewFailures = GateEngine.EvaluateScenario(scenario, "train", "train", "nominal", slewOnly, null, run.BaselineReference, spec.Gates);
        GateFailure slewFailure = Assert.Single(slewFailures);
        Assert.Equal("handling_slew_saturation", slewFailure.RuleId);
        Assert.Equal(GateCategory.Handling, slewFailure.Category);
        Assert.Contains("exceeds max 0.2", slewFailure.Message, StringComparison.OrdinalIgnoreCase);

        var both = new Dictionary<string, double>(baseline.Metrics, StringComparer.Ordinal)
        {
            ["slew_saturation_fraction"] = 0.21,
            ["surface_saturation_fraction"] = 0.021,
        };
        IReadOnlyList<GateFailure> failures = GateEngine.EvaluateScenario(scenario, "train", "train", "nominal", both, null, run.BaselineReference, spec.Gates);
        Assert.Equal(2, failures.Count);
        Assert.Contains(failures, failure => failure.RuleId == "handling_surface_saturation" && failure.Category == GateCategory.Handling);
        Assert.Contains(failures, failure => failure.RuleId == "handling_slew_saturation" && failure.Category == GateCategory.Handling);
        Assert.All(failures, failure => Assert.Equal(GateCategory.Handling, failure.Category));
    }

    [Fact]
    public void ValidityFailuresAreClassifiedFirstAheadOfEnvelopeRules()
    {
        TuningRunResult run = TestSupport.F16Run.Value;
        TuningSpec spec = run.Session.Spec;
        ScenarioSpec scenario = spec.Scenarios.Train.First(s => s.Protocol == ScenarioProtocol.PitchPull && s.Trim == ScenarioTrim.Trimmed);
        ScenarioEvaluation baseline = run.BaselineEvaluation.Find("train", scenario.Id)!;
        var metrics = new Dictionary<string, double>(baseline.Metrics, StringComparer.Ordinal)
        {
            ["state_finite"] = 0.0,
            ["load_factor_max"] = 99.0,
        };
        IReadOnlyList<GateFailure> failures = GateEngine.EvaluateScenario(scenario, "train", "train", "nominal", metrics, null, run.BaselineReference, spec.Gates);
        Assert.Contains(failures, failure => failure.RuleId == "validity.state_finite" && failure.Category == GateCategory.Validity);
        Assert.Contains(failures, failure => failure.RuleId == "envelope_load_factor_max" && failure.Category == GateCategory.Envelope);
        Assert.Equal("validity.state_finite", failures[0].RuleId);
        Assert.Equal(GateCategory.Validity, failures[0].Category);
        Assert.Equal(0, failures.Count(failure => failure.Category == GateCategory.Validity && failure.RuleId == "envelope_load_factor_max"));

        IReadOnlyList<GateFailure> simulationErrors = GateEngine.EvaluateScenario(scenario, "train", "train", "nominal", new Dictionary<string, double>(StringComparer.Ordinal), "simulated failure", run.BaselineReference, spec.Gates);
        GateFailure simulation = Assert.Single(simulationErrors);
        Assert.Equal("validity.simulation", simulation.RuleId);
        Assert.Equal(GateCategory.Validity, simulation.Category);

        CandidateEvaluation bad = run.Session.EvaluateUnit(new[] { double.NaN, double.NaN, 9.0, 0.5 }, includeHoldout: true, source: "invalid_probe");
        Assert.False(bad.TrainFeasible);
        Assert.False(bad.Accepted);
        Assert.Equal(GateCategory.Validity, bad.Failures[0].Category);
        Assert.Equal("validity.candidate_build", bad.Failures[0].RuleId);
        Assert.Equal(GateCategory.Validity, bad.HoldoutFailures[0].Category);
    }

    [Fact]
    public void TargetLoadFactorChangesAttainmentMetricGateAndReportedScenarioValue()
    {
        TuningRunResult run = TestSupport.F16Run.Value;
        TuningSpec spec = run.Session.Spec;
        ScenarioSpec loaded = spec.Scenarios.Train.Single(s => s.Id == "train_loaded_rolling_pull");
        Assert.Equal(2.5, loaded.TargetLoadFactor);
        ScenarioEvaluation baseline = run.BaselineEvaluation.Find("train", loaded.Id)!;
        var metrics = new Dictionary<string, double>(baseline.Metrics, StringComparer.Ordinal);
        metrics["load_factor_target_attainment_ratio"] = 1.07;
        IReadOnlyList<GateFailure> failed = GateEngine.EvaluateScenario(loaded, "train", "train", "nominal", metrics, null, run.BaselineReference, spec.Gates);
        Assert.Contains(failed, failure => failure.RuleId == "handling_loaded_pull_attains_target" && failure.Category == GateCategory.Handling);
        metrics["load_factor_target_attainment_ratio"] = 1.08;
        IReadOnlyList<GateFailure> boundary = GateEngine.EvaluateScenario(loaded, "train", "train", "nominal", metrics, null, run.BaselineReference, spec.Gates);
        Assert.DoesNotContain(boundary, failure => failure.RuleId == "handling_loaded_pull_attains_target");

        ScenarioSpec[] changedTrain = spec.Scenarios.Train
            .Select(scenario => scenario.Id == loaded.Id ? scenario with { TargetLoadFactor = 2.6 } : scenario)
            .ToArray();
        TuningSpec changedSpec = spec with { Scenarios = new ScenarioSuite(changedTrain, spec.Scenarios.Holdout) };
        BaselineAssets changedAssets = BaselineLoader.Load(changedSpec);
        CandidateEvaluator changedEvaluator = CandidateEvaluator.Create(changedSpec, changedAssets, changedSpec.Profile);
        CandidateEvaluation changedBaseline = changedEvaluator.EvaluateTrain(changedEvaluator.DefaultUnit, 0, "target_probe");
        Assert.True(changedBaseline.TrainFeasible);
        ScenarioEvaluation changed = changedBaseline.Find("train", loaded.Id)!;
        Assert.Equal(2.6, changed.Scenario.TargetLoadFactor);
        Assert.Equal(changed.Metrics["load_factor_max"] / 2.6, changed.Metrics["load_factor_target_attainment_ratio"], 12);
        double originalRatio = baseline.Metrics["load_factor_target_attainment_ratio"];
        double changedRatio = changed.Metrics["load_factor_target_attainment_ratio"];
        Assert.Equal(originalRatio * 2.5 / 2.6, changedRatio, 12);
        Assert.NotEqual(originalRatio, changedRatio);

        IReadOnlyDictionary<string, string> files = ReportWriter.Render(run);
        string report = files[ReportWriter.ReportFile];
        Assert.Contains("Loaded rolling-pull target load factor(s): `2.5 g`", report, StringComparison.Ordinal);
        Assert.Contains("handling_surface_saturation", report, StringComparison.Ordinal);
        Assert.Contains("handling_slew_saturation", report, StringComparison.Ordinal);
        Assert.Contains("handling_loaded_pull_attains_target", report, StringComparison.Ordinal);

        string[] lines = files[ReportWriter.ScenariosFile].Split('\n', StringSplitOptions.RemoveEmptyEntries);
        string[] header = lines[0].Split(',');
        int targetColumn = Array.IndexOf(header, "target_load_factor");
        int ratioColumn = Array.IndexOf(header, "load_factor_target_attainment_ratio");
        int scenarioColumn = Array.IndexOf(header, "scenario_id");
        int conditionColumn = Array.IndexOf(header, "condition");
        Assert.True(targetColumn >= 0 && ratioColumn >= 0 && scenarioColumn >= 0 && conditionColumn >= 0);
        string[][] loadedRows = lines.Skip(1)
            .Select(line => line.Split(','))
            .Where(fields => fields[scenarioColumn] == loaded.Id && fields[conditionColumn] == "train")
            .ToArray();
        Assert.Equal(2, loadedRows.Length);
        Assert.All(loadedRows, fields => Assert.Equal("2.5", fields[targetColumn]));
        Assert.All(loadedRows, fields => Assert.True(double.Parse(fields[ratioColumn], System.Globalization.CultureInfo.InvariantCulture) > 1.0));

        using var document = System.Text.Json.JsonDocument.Parse(files[ReportWriter.SummaryFile]);
        var scenarioResults = document.RootElement.GetProperty("scenario_results").EnumerateArray().ToArray();
        var loadedJson = scenarioResults.Where(row => row.GetProperty("scenario").GetString() == loaded.Id).ToArray();
        Assert.NotEmpty(loadedJson);
        Assert.All(loadedJson, row => Assert.Equal(2.5, row.GetProperty("target_load_factor").GetDouble()));
        var nonLoadedJson = scenarioResults.First(row => row.GetProperty("protocol").GetString() == "pitch_pull");
        Assert.Equal(System.Text.Json.JsonValueKind.Null, nonLoadedJson.GetProperty("target_load_factor").ValueKind);
    }

    [Fact]
    public void ControllerAdapterIsResolvedThroughCatalogAndEngineDependsOnlyOnInterface()
    {
        IControllerAdapter adapter = ControllerAdapterCatalog.Resolve("generic-fbw");
        Assert.IsType<GenericFbwAdapter>(adapter);
        Assert.Equal("generic-fbw", adapter.Name);
        Assert.Contains("generic-fbw", ControllerAdapterCatalog.Available);

        TuningSpecException error = Assert.Throws<TuningSpecException>(() => ControllerAdapterCatalog.Resolve("missing-controller"));
        Assert.Contains("not registered", error.Message, StringComparison.OrdinalIgnoreCase);
        Assert.Contains("generic-fbw", error.Message, StringComparison.Ordinal);

        FieldInfo? field = typeof(CandidateEvaluator).GetField("adapter", BindingFlags.Instance | BindingFlags.NonPublic);
        Assert.NotNull(field);
        Assert.Equal(typeof(IControllerAdapter), field!.FieldType);
        string engineDirectory = Path.Combine(TestSupport.TunerDirectory, "Engine");
        foreach (string file in Directory.EnumerateFiles(engineDirectory, "*.cs"))
        {
            string source = File.ReadAllText(file);
            Assert.DoesNotContain("GenericFbwAdapter", source, StringComparison.Ordinal);
            Assert.DoesNotContain("DampingS", source, StringComparison.Ordinal);
        }
    }

    [Fact]
    public void CandidateFailureOrderingPutsCornerAndHoldoutValidityAheadOfNominalDeclaredRules()
    {
        MethodInfo? order = typeof(CandidateEvaluator).GetMethod("OrderFailures", BindingFlags.NonPublic | BindingFlags.Static);
        Assert.NotNull(order);
        var nominalEnvelope = new GateFailure("envelope_load_factor_max", GateCategory.Envelope, "train", "train_pitch_pull_trimmed", "nominal envelope failure");
        var cornerValidity = new GateFailure("validity.perturbation_build", GateCategory.Validity, "train@slew_reduced_20pct", "-", "corner build failed");
        var nominalHandling = new GateFailure("handling_slew_saturation", GateCategory.Handling, "train", "train_roll_pulse", "nominal handling failure");
        var holdoutValidity = new GateFailure("validity.holdout_not_built", GateCategory.Validity, "holdout", "-", "holdout unavailable");
        var nominalValidity = new GateFailure("validity.state_finite", GateCategory.Validity, "train", "train_yaw_doublet", "nominal state failure");
        var input = new[] { nominalEnvelope, cornerValidity, nominalHandling, holdoutValidity, nominalValidity };
        IReadOnlyList<GateFailure> ordered = Assert.IsAssignableFrom<IReadOnlyList<GateFailure>>(order!.Invoke(null, new object[] { input }));
        Assert.Equal(
            new[] { "validity.state_finite", "validity.perturbation_build", "validity.holdout_not_built", "envelope_load_factor_max", "handling_slew_saturation" },
            ordered.Select(failure => failure.RuleId).ToArray());
        Assert.Equal(GateCategory.Validity, ordered[0].Category);
        Assert.Equal(GateCategory.Validity, ordered[1].Category);
        Assert.Equal(GateCategory.Validity, ordered[2].Category);
        Assert.Equal(GateCategory.Envelope, ordered[3].Category);
        Assert.Equal(GateCategory.Handling, ordered[4].Category);
    }

    [Fact]
    public void FixedMassSpecMustDeclareAuthoredMassWhileMatchingSpecLoads()
    {
        TuningSession session = TestSupport.F16Session.Value;
        Assert.Equal(9300.0, session.Spec.Aircraft.GrossMassKg);
        Assert.Null(session.Baseline.Definition.Fuel);
        Assert.Equal(9300.0, session.Baseline.Definition.MassKg);

        TuningSpec mismatched = session.Spec with { Aircraft = session.Spec.Aircraft with { GrossMassKg = session.Spec.Aircraft.GrossMassKg + 100.0 } };
        TuningSpecException error = Assert.Throws<TuningSpecException>(() => BaselineLoader.Load(mismatched));
        Assert.Contains("gross_mass_kg", error.Message, StringComparison.Ordinal);
        Assert.Contains("must match", error.Message, StringComparison.OrdinalIgnoreCase);
        Assert.Contains("mass_kg", error.Message, StringComparison.Ordinal);

        TuningSpec matching = session.Spec with { Aircraft = session.Spec.Aircraft with { GrossMassKg = session.Baseline.Definition.MassKg } };
        BaselineAssets assets = BaselineLoader.Load(matching);
        Assert.Equal(9300.0, assets.Definition.MassKg);
    }
}
