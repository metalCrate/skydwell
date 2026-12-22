using System;
using System.Collections.Generic;
using System.IO;
using System.Linq;
using System.Text.RegularExpressions;
using AircraftTuner.Engine;
using AircraftTuner.Model;
using AircraftTuner.Spec;
using Xunit;

namespace AircraftTuner.Tests;

public sealed class ArchitectureSpecTests
{
    [Fact]
    public void GenericEngineAndAdapterSourcesContainNoAircraftSpecificNamesConstantsOrPaths()
    {
        string engineDirectory = Path.Combine(TestSupport.TunerDirectory, "Engine");
        string[] files = Directory.EnumerateFiles(engineDirectory, "*.cs").Append(Path.Combine(TestSupport.TunerDirectory, "Adapters", "GenericFbwAdapter.cs")).ToArray();
        string[] forbidden = ["f16", "f-16", "f16-test", "9300", "synthetic-trainer", "synthetic-fbw", "artifacts/aircraft-tuning/f16"];
        foreach (string file in files)
        {
            string source = File.ReadAllText(file);
            foreach (string token in forbidden)
            {
                Assert.DoesNotContain(token, source, StringComparison.OrdinalIgnoreCase);
            }
        }

        // The engine depends only on the controller-adapter interface and registry in Adapters/.
        // A future controller family adds an adapter plus a registry entry, not an Engine change.
        foreach (string file in Directory.EnumerateFiles(engineDirectory, "*.cs"))
        {
            string source = File.ReadAllText(file);
            Assert.DoesNotContain("GenericFbwAdapter", source, StringComparison.Ordinal);
            Assert.DoesNotContain("new GenericFbw", source, StringComparison.Ordinal);
        }

        string candidateEvaluator = File.ReadAllText(Path.Combine(engineDirectory, "CandidateEvaluator.cs"));
        Assert.Contains("ControllerAdapterCatalog.Resolve(spec.Controller.Adapter)", candidateEvaluator, StringComparison.Ordinal);

        string profileCatalog = File.ReadAllText(Path.Combine(TestSupport.TunerDirectory, "Profiles", "ProfileCatalog.cs"));
        Assert.Contains("f16-test", profileCatalog, StringComparison.Ordinal);
        Assert.Contains("synthetic-fbw", profileCatalog, StringComparison.Ordinal);
        Assert.Contains("f16a-supersonic", profileCatalog, StringComparison.Ordinal);
    }

    [Fact]
    public void ProductionAndSimTestsProjectsNeverReferenceCalibrationTooling()
    {
        string[] projectFiles =
        [
            "SimCore/SimCore.csproj",
            "SimCli/SimCli.csproj",
            "SimTests/SimTests.csproj",
            "SimCore.Analyzers/SimCore.Analyzers.csproj",
        ];
        foreach (string relative in projectFiles)
        {
            string text = File.ReadAllText(Path.Combine(TestSupport.Root, relative));
            foreach (string line in text.Split('\n'))
            {
                if (line.Contains("ProjectReference", StringComparison.Ordinal))
                {
                    Assert.DoesNotContain("AircraftTuner", line, StringComparison.OrdinalIgnoreCase);
                    Assert.DoesNotContain("Calibration.Optimization", line, StringComparison.OrdinalIgnoreCase);
                    Assert.DoesNotContain("RadarFitter", line, StringComparison.OrdinalIgnoreCase);
                }
            }

            if (relative != "SimCli/SimCli.csproj")
            {
                Assert.DoesNotContain("AircraftTuner", text, StringComparison.OrdinalIgnoreCase);
            }

            Assert.DoesNotContain("Calibration.Optimization", text, StringComparison.OrdinalIgnoreCase);
            Assert.DoesNotContain("RadarFitter", text, StringComparison.OrdinalIgnoreCase);
        }

        string tunerProject = File.ReadAllText(Path.Combine(TestSupport.TunerDirectory, "AircraftTuner.csproj"));
        Assert.Contains("../../../SimCore/SimCore.csproj", tunerProject, StringComparison.Ordinal);
        Assert.Contains("../../../SimCli/SimCli.csproj", tunerProject, StringComparison.Ordinal);
        Assert.Contains("../Calibration.Optimization/Calibration.Optimization.csproj", tunerProject, StringComparison.Ordinal);

        string simCli = File.ReadAllText(Path.Combine(TestSupport.Root, "SimCli", "SimCli.csproj"));
        Assert.Contains("InternalsVisibleTo Include=\"AircraftTuner\"", simCli, StringComparison.Ordinal);
        foreach (string line in simCli.Split('\n'))
        {
            if (line.Contains("ProjectReference", StringComparison.Ordinal))
            {
                Assert.DoesNotContain("AircraftTuner", line, StringComparison.OrdinalIgnoreCase);
                Assert.DoesNotContain("Calibration.Optimization", line, StringComparison.OrdinalIgnoreCase);
            }
        }
    }

    [Fact]
    public void SimCoreHasZeroEditsOrUntrackedChangesAgainstApprovedBase()
    {
        // Track B1 deliberately changed SimCore (engine-out validation and intake behavior) before
        // 3e3afdc. Track B2 tuning work builds on that base and must again leave SimCore untouched.
        const string approvedBase = "3e3afdcbba69178a5bd48d83d9f111f05d90a921";
        (int diffExit, string diffOut, string diffErr) = TestSupport.Git("diff", "--name-only", approvedBase, "--", "SimCore/");
        Assert.True(diffExit == 0, diffErr);
        Assert.Equal(string.Empty, diffOut.Trim());

        (int statusExit, string statusOut, string statusErr) = TestSupport.Git("status", "--porcelain", "--", "SimCore/");
        Assert.True(statusExit == 0, statusErr);
        Assert.Equal(string.Empty, statusOut.Trim());
    }

    [Theory]
    [InlineData("unknown key")]
    [InlineData("duplicate key")]
    [InlineData("non-finite number")]
    [InlineData("out-of-range scenario Mach")]
    [InlineData("missing airframe asset")]
    [InlineData("missing holdout split")]
    [InlineData("unsupported perturbation")]
    [InlineData("baseline hash mismatch")]
    [InlineData("unsupported adapter target")]
    [InlineData("out-of-range parameter default")]
    [InlineData("unknown controller adapter")]
    [InlineData("duplicate holdout seed")]
    [InlineData("duplicate holdout condition")]
    [InlineData("gross mass mismatch")]
    public void StrictSpecRejectsMalformedInputsWithActionableErrors(string mutation)
    {
        string original = TestSupport.ReadSpec(TestSupport.F16Spec);
        string mutated = mutation switch
        {
            "unknown key" => original.Replace("schema_version: 1\n", "schema_version: 1\nunexpected_root_key: 1\n", StringComparison.Ordinal),
            "duplicate key" => original.Replace("schema_version: 1\n", "schema_version: 1\nschema_version: 1\n", StringComparison.Ordinal),
            "non-finite number" => original.Replace("gross_mass_kg: 9300", "gross_mass_kg: .nan", StringComparison.Ordinal),
            "out-of-range scenario Mach" => original.Replace("mach: 0.65", "mach: 9.0", StringComparison.Ordinal),
            "missing airframe asset" => original.Replace("airframe_yaml: configs/f16-test-airframe.yaml", "airframe_yaml: configs/does-not-exist.yaml", StringComparison.Ordinal),
            "missing holdout split" => RemoveHoldoutBlock(original),
            "unsupported perturbation" => original.Replace("kind: actuator_slew_scale", "kind: cg_shift", StringComparison.Ordinal),
            "baseline hash mismatch" => original.Replace("a1a4d3e128b0f36e96efc25f59a8c8f96f869a74917040281ea6a3a45c703071", new string('0', 64), StringComparison.Ordinal),
            "unsupported adapter target" => original.Replace("target: damping.roll_s", "target: damping.warp_s", StringComparison.Ordinal),
            "out-of-range parameter default" => original.Replace("default: 0.35", "default: 0.99", StringComparison.Ordinal),
            "unknown controller adapter" => original.Replace("adapter: generic-fbw", "adapter: unknown-fbw", StringComparison.Ordinal),
            "duplicate holdout seed" => original.Replace("      seed: 201\n", "      seed: 101\n", StringComparison.Ordinal),
            "duplicate holdout condition" => DuplicateFirstTrainAsFirstHoldout(original),
            "gross mass mismatch" => original.Replace("gross_mass_kg: 9300", "gross_mass_kg: 9400", StringComparison.Ordinal),
            _ => throw new ArgumentOutOfRangeException(nameof(mutation)),
        };
        Assert.NotEqual(original, mutated);
        string temp = TestSupport.WriteTempFile(mutated);
        try
        {
            TuningSpecException error = Assert.Throws<TuningSpecException>(() => TuningSession.Load(temp, TestSupport.Root));
            Assert.False(string.IsNullOrWhiteSpace(error.Message));
            switch (mutation)
            {
                case "unknown key":
                    Assert.Contains("unknown key", error.Message, StringComparison.OrdinalIgnoreCase);
                    Assert.Contains("unexpected_root_key", error.Message, StringComparison.Ordinal);
                    break;
                case "duplicate key":
                    Assert.Contains("duplicate", error.Message, StringComparison.OrdinalIgnoreCase);
                    break;
                case "non-finite number":
                    Assert.Contains("finite", error.Message, StringComparison.OrdinalIgnoreCase);
                    break;
                case "out-of-range scenario Mach":
                    Assert.Contains("mach", error.Message, StringComparison.OrdinalIgnoreCase);
                    break;
                case "missing airframe asset":
                    Assert.Contains("could not be resolved", error.Message, StringComparison.OrdinalIgnoreCase);
                    break;
                case "missing holdout split":
                    Assert.Contains("holdout", error.Message, StringComparison.OrdinalIgnoreCase);
                    break;
                case "unsupported perturbation":
                    Assert.Contains("does not support perturbation kind", error.Message, StringComparison.OrdinalIgnoreCase);
                    break;
                case "baseline hash mismatch":
                    Assert.Contains("mismatch", error.Message, StringComparison.OrdinalIgnoreCase);
                    break;
                case "unsupported adapter target":
                    Assert.Contains("not supported", error.Message, StringComparison.OrdinalIgnoreCase);
                    break;
                case "out-of-range parameter default":
                    Assert.Contains("default", error.Message, StringComparison.OrdinalIgnoreCase);
                    break;
                case "unknown controller adapter":
                    Assert.Contains("not registered", error.Message, StringComparison.OrdinalIgnoreCase);
                    Assert.Contains("generic-fbw", error.Message, StringComparison.Ordinal);
                    break;
                case "duplicate holdout seed":
                    Assert.Contains("seed 101", error.Message, StringComparison.Ordinal);
                    Assert.Contains("already used", error.Message, StringComparison.Ordinal);
                    Assert.Contains("distinct", error.Message, StringComparison.Ordinal);
                    break;
                case "duplicate holdout condition":
                    Assert.Contains("duplicates", error.Message, StringComparison.OrdinalIgnoreCase);
                    Assert.Contains("train_pitch_pull_trimmed", error.Message, StringComparison.Ordinal);
                    Assert.Contains("independent", error.Message, StringComparison.OrdinalIgnoreCase);
                    break;
                case "gross mass mismatch":
                    Assert.Contains("gross_mass_kg", error.Message, StringComparison.Ordinal);
                    Assert.Contains("must match", error.Message, StringComparison.OrdinalIgnoreCase);
                    break;
            }
        }
        finally
        {
            File.Delete(temp);
        }
    }

    [Fact]
    public void F16SpecIsStrictVersionOneAndFreezesAuthoredBaselineIdentity()
    {
        TuningSession session = TestSupport.F16Session.Value;
        TuningSpec spec = session.Spec;
        Assert.Equal(1, spec.SchemaVersion);
        Assert.Equal("f16-test", spec.Profile);
        Assert.Equal("generic-fbw", spec.Controller.Adapter);
        Assert.Equal(4, spec.Controller.Parameters.Count);
        Assert.Equal(2, spec.Perturbations.Count);
        Assert.All(spec.Perturbations, p => Assert.Equal("actuator_slew_scale", p.Kind));
        Assert.Contains(spec.Perturbations, p => p.Multiplier < 1.0);
        Assert.Contains(spec.Perturbations, p => p.Multiplier > 1.0);
        Assert.Equal(File.ReadAllText(spec.Aircraft.AirframeYaml), session.Baseline.RawAirframeYaml);
        Assert.Equal(spec.Baseline.AirframeYamlSha256, session.Baseline.AirframeYamlSha256);
        Assert.Equal(spec.Baseline.AirframePackSha256, session.Baseline.AirframePackSha256);
        Assert.Equal(spec.Baseline.AtmospherePackSha256, session.Baseline.AtmospherePackSha256);
        Assert.Equal(spec.Baseline.AirframePackSha256, TestSupport.Sha256FileBytes(session.Baseline.RawAirframePack));
    }

    [Fact]
    public void DefaultParameterVectorReproducesAuthoredControlBytesAndScoresBaselineThroughTheSamePath()
    {
        TuningSession session = TestSupport.F16Session.Value;
        CandidateEvaluation baseline = session.BaselineEvaluation;
        Assert.True(baseline.TrainFeasible);
        Assert.True(baseline.HoldoutPassed);
        Assert.NotNull(baseline.Asset);
        Assert.Equal(session.Baseline.RawAirframeYaml, baseline.Asset!.YamlText);
        Assert.Equal(session.Baseline.RawAirframePack, baseline.Asset.PackBytes);
        Assert.Equal(0.0, baseline.RegularizationCost);
        Assert.Equal(baseline.PerformanceCost, baseline.TotalCost);
        Assert.Equal("baseline", baseline.Source);

        CandidateEvaluation again = session.Evaluator.EvaluateFull(session.Evaluator.DefaultUnit, 0, "probe");
        Assert.Equal(session.Baseline.RawAirframePack, again.Asset!.PackBytes);
        Assert.Equal(baseline.PerformanceCost, again.PerformanceCost);
        Assert.Equal(baseline.TotalCost, again.TotalCost);
        Assert.Equal(baseline.Conditions.Count, again.Conditions.Count);
        foreach ((string key, ScenarioEvaluation evaluation) in baseline.Conditions)
        {
            ScenarioEvaluation repeated = again.Conditions[key];
            Assert.Equal(evaluation.Passed, repeated.Passed);
            Assert.Equal(evaluation.Metrics.Count, repeated.Metrics.Count);
            foreach ((string metric, double value) in evaluation.Metrics)
            {
                Assert.Equal(value, repeated.Metrics[metric]);
            }
        }
    }

    [Fact]
    public void BothProfilesUseIndependentStrictSpecsAndTheSameEngine()
    {
        TuningSession f16 = TestSupport.F16Session.Value;
        TuningSession synthetic = TestSupport.SyntheticSession.Value;
        Assert.NotEqual(f16.Spec.Profile, synthetic.Spec.Profile);
        Assert.Equal(4, synthetic.Spec.Controller.Parameters.Count);
        Assert.Equal(f16.Spec.Controller.Parameters.Select(p => p.Target), synthetic.Spec.Controller.Parameters.Select(p => p.Target));
        Assert.Equal(2, synthetic.Spec.Perturbations.Count);
        Assert.True(synthetic.BaselineEvaluation.TrainFeasible);
        Assert.True(synthetic.BaselineEvaluation.HoldoutPassed);
        Assert.NotEqual(f16.Baseline.AirframePackSha256, synthetic.Baseline.AirframePackSha256);
        Assert.Equal(Path.Combine(TestSupport.TunerDirectory, "Fixtures", "synthetic-trainer.yaml"), synthetic.Spec.Aircraft.AirframeYaml);
        Assert.EndsWith("synthetic-trainer.yaml", TestSupport.RepoRelative(synthetic.Spec.Aircraft.AirframeYaml), StringComparison.Ordinal);
    }

    private static string RemoveHoldoutBlock(string text)
    {
        int start = text.IndexOf("  holdout:\n", StringComparison.Ordinal);
        int end = text.IndexOf("\nperturbations:", start, StringComparison.Ordinal);
        Assert.True(start > 0 && end > start);
        return text[..start] + "  holdout: []\n" + text[(end + 1)..];
    }

    private static string DuplicateFirstTrainAsFirstHoldout(string text)
    {
        const string trainMarker = "  train:\n";
        int trainStart = text.IndexOf(trainMarker, StringComparison.Ordinal) + trainMarker.Length;
        int trainEnd = text.IndexOf("\n    - id: train_pitch_pull_untrimmed", trainStart, StringComparison.Ordinal);
        Assert.True(trainStart > 0 && trainEnd > trainStart);
        string block = text[trainStart..trainEnd]
            .Replace("    - id: train_pitch_pull_trimmed", "    - id: holdout_duplicate_of_train_pitch_pull", StringComparison.Ordinal)
            .Replace("      seed: 101\n", "      seed: 991\n", StringComparison.Ordinal);
        int holdStart = text.IndexOf("    - id: holdout_pitch_pull_trimmed", StringComparison.Ordinal);
        int holdEnd = text.IndexOf("\n    - id: holdout_pitch_pull_untrimmed", holdStart, StringComparison.Ordinal);
        Assert.True(holdStart > 0 && holdEnd > holdStart);
        return text[..holdStart] + block + text[holdEnd..];
    }
}
