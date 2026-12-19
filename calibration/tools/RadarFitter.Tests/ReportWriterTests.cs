using System;
using System.Collections.Generic;
using System.Globalization;
using System.IO;
using System.Text.Json;
using Xunit;
using YamlDotNet.RepresentationModel;

namespace RadarFitter.Tests;

public sealed class ReportWriterTests
{
    [Fact]
    public void YamlPatch_NestsValuesAndParsesAsYaml()
    {
        FitParameter[] parameters =
        [
            new FitParameter { Path = "waveform.system_loss_lin", Min = 1.2, Max = 6.0, Scale = ParameterScale.Linear },
            new FitParameter { Path = "mode_profiles[0].waveform.system_loss_lin", Min = 1.2, Max = 6.0, Scale = ParameterScale.Linear },
            new FitParameter { Path = "mode_profiles[0].front_end.mlc_notch_half_width_mps", Min = 5.0, Max = 50.0, Scale = ParameterScale.Linear },
            new FitParameter { Path = "mode_profiles[1].ccm.slb_guard_ratio_lin", Min = 1.0, Max = 10.0, Scale = ParameterScale.Linear },
            new FitParameter { Path = "tracker.imm.ca_process_noise_m2ps5", Min = 10.0, Max = 500.0, Scale = ParameterScale.Linear },
            new FitParameter { Path = "front_end.look_down_clutter_sigma0_lin", Min = 1.0e-5, Max = 1.0e-1, Scale = ParameterScale.Log10 },
        ];
        double[] values = [2.35, 3.5, 31.0, 6.5, 120.0, 0.0025];

        string snippet = ReportWriter.BuildYamlPatch(parameters, values, 123456789UL, 0.00123456789, "configs/reference/cold-war/mprf-fighter-radar.yaml");

        Assert.Contains("# [CALIBRATED] seed=123456789 loss=0.00123456789", snippet, StringComparison.Ordinal);
        Assert.Contains("waveform:\n  system_loss_lin: 2.35\n", snippet, StringComparison.Ordinal);
        Assert.Contains("front_end:\n  look_down_clutter_sigma0_lin: 0.0025\n", snippet, StringComparison.Ordinal);
        Assert.Contains("tracker:\n  imm:\n    ca_process_noise_m2ps5: 120\n", snippet, StringComparison.Ordinal);
        Assert.Contains("# merge into existing mode_profiles[0]\n  - waveform:\n      system_loss_lin: 3.5\n    front_end:\n      mlc_notch_half_width_mps: 31\n", snippet, StringComparison.Ordinal);
        Assert.Contains("# merge into existing mode_profiles[1]\n  - ccm:\n      slb_guard_ratio_lin: 6.5\n", snippet, StringComparison.Ordinal);

        var stream = new YamlStream();
        stream.Load(new StringReader(snippet));
        var root = Assert.IsType<YamlMappingNode>(Assert.Single(stream.Documents).RootNode);

        Assert.Equal(2.35, ChildScalar(root, "waveform", "system_loss_lin"), 12);
        Assert.Equal(0.0025, ChildScalar(root, "front_end", "look_down_clutter_sigma0_lin"), 15);
        Assert.Equal(120.0, ChildScalar(root, "tracker", "imm", "ca_process_noise_m2ps5"), 12);

        var profiles = Assert.IsType<YamlSequenceNode>(FindChild(root, "mode_profiles"));
        Assert.Equal(2, profiles.Children.Count);
        var profile0 = Assert.IsType<YamlMappingNode>(profiles.Children[0]);
        Assert.Equal(3.5, ChildScalar(profile0, "waveform", "system_loss_lin"), 12);
        Assert.Equal(31.0, ChildScalar(profile0, "front_end", "mlc_notch_half_width_mps"), 12);
        var profile1 = Assert.IsType<YamlMappingNode>(profiles.Children[1]);
        Assert.Equal(6.5, ChildScalar(profile1, "ccm", "slb_guard_ratio_lin"), 12);
    }

    [Fact]
    public void ConsoleMarkdownAndJson_RenderTheReportShape()
    {
        FitReport report = BuildSampleReport();

        string console = ReportWriter.RenderConsole(report);
        Assert.Contains("RadarFitter fit", console, StringComparison.Ordinal);
        Assert.Matches(@"Parameter Path\s+\|\s+Scale\s+\|\s+Bounds\s+\|\s+Initial\s+\|\s+Fitted\s+\|\s+At Bound\?", console);
        Assert.Contains("waveform.system_loss_lin", console, StringComparison.Ordinal);
        Assert.Contains("yes (min)", console, StringComparison.Ordinal);
        Assert.Matches(@"Anchor ID\s+\|\s+Kind\s+\|\s+RL Target\s+\|\s+Initial Sim\s+\|\s+Fitted Sim\s+\|\s+Residual\s+\|\s+Weight", console);
        Assert.Contains("look-up-detection", console, StringComparison.Ordinal);
        Assert.Contains("Seed: 123456789", console, StringComparison.Ordinal);
        Assert.Contains("Method: hybrid", console, StringComparison.Ordinal);
        Assert.Contains("Evaluations Used: 7 / 40 budget", console, StringComparison.Ordinal);
        Assert.Contains("Initial Loss -> Fitted Loss: 4.5 -> 0.25", console, StringComparison.Ordinal);
        Assert.Contains("Elapsed ms: 12.5", console, StringComparison.Ordinal);
        Assert.Contains("warning: underdetermined:", console, StringComparison.Ordinal);
        Assert.Contains("--- YAML patch (proposal; not applied) ---", console, StringComparison.Ordinal);
        Assert.Contains("# [CALIBRATED] seed=123456789 loss=0.25", console, StringComparison.Ordinal);

        string markdown = ReportWriter.RenderMarkdown(report);
        Assert.Contains("# RadarFitter calibration report", markdown, StringComparison.Ordinal);
        Assert.Contains("> - **underdetermined:**", markdown, StringComparison.Ordinal);
        Assert.Contains("| Parameter Path | Scale | Bounds | Initial | Fitted | At Bound? |", markdown, StringComparison.Ordinal);
        Assert.Contains("| look-up-detection | detection_range |", markdown, StringComparison.Ordinal);
        Assert.Contains("| Initial Loss -> Fitted Loss | 4.5 -> 0.25 |", markdown, StringComparison.Ordinal);
        Assert.Contains("```yaml\n# [CALIBRATED] seed=123456789 loss=0.25", markdown, StringComparison.Ordinal);

        string json = ReportWriter.RenderJson(report);
        using JsonDocument document = JsonDocument.Parse(json);
        JsonElement root = document.RootElement;
        Assert.Equal("RadarFitter", root.GetProperty("tool").GetString());
        Assert.Equal(1, root.GetProperty("schema_version").GetInt32());
        Assert.Equal("fit", root.GetProperty("command").GetString());
        Assert.True(root.GetProperty("is_underdetermined").GetBoolean());
        Assert.False(root.GetProperty("hardware_override_used").GetBoolean());
        Assert.Equal(123456789UL, root.GetProperty("metadata").GetProperty("seed").GetUInt64());
        Assert.Equal("hybrid", root.GetProperty("metadata").GetProperty("method").GetString());
        Assert.Equal(7, root.GetProperty("metadata").GetProperty("evaluations_used").GetInt32());
        Assert.Equal(40, root.GetProperty("metadata").GetProperty("max_evaluations").GetInt32());
        Assert.Equal(4.5, root.GetProperty("metadata").GetProperty("initial_loss").GetDouble(), 12);
        Assert.Equal(0.25, root.GetProperty("metadata").GetProperty("fitted_loss").GetDouble(), 12);
        Assert.True(root.GetProperty("metadata").GetProperty("is_fit").GetBoolean());

        JsonElement warning = Assert.Single(root.GetProperty("warnings").EnumerateArray());
        Assert.Equal("underdetermined", warning.GetProperty("code").GetString());
        Assert.StartsWith("underdetermined:", warning.GetProperty("message").GetString(), StringComparison.Ordinal);

        JsonElement parameter = Assert.Single(root.GetProperty("parameters").EnumerateArray());
        Assert.Equal("waveform.system_loss_lin", parameter.GetProperty("path").GetString());
        Assert.Equal("linear", parameter.GetProperty("scale").GetString());
        Assert.Equal(1.2, parameter.GetProperty("min").GetDouble(), 12);
        Assert.Equal(6.0, parameter.GetProperty("max").GetDouble(), 12);
        Assert.Equal(1.6, parameter.GetProperty("initial").GetDouble(), 12);
        Assert.Equal(1.2, parameter.GetProperty("fitted").GetDouble(), 12);
        Assert.True(parameter.GetProperty("at_bound").GetBoolean());
        Assert.Equal("min", parameter.GetProperty("bound_side").GetString());

        JsonElement anchor = Assert.Single(root.GetProperty("anchors").EnumerateArray());
        Assert.Equal("look-up-detection", anchor.GetProperty("id").GetString());
        Assert.Equal("detection_range", anchor.GetProperty("kind").GetString());
        Assert.Equal("equality", anchor.GetProperty("bound").GetString());
        Assert.Equal("range_m", anchor.GetProperty("metric").GetString());
        Assert.Equal(74080.0, anchor.GetProperty("rl_target").GetDouble(), 9);
        Assert.Equal(80000.0, anchor.GetProperty("initial_sim").GetDouble(), 9);
        Assert.Equal(74080.0, anchor.GetProperty("fitted_sim").GetDouble(), 9);
        Assert.Equal(5.92, anchor.GetProperty("initial_residual").GetDouble(), 9);
        Assert.Equal(0.0, anchor.GetProperty("fitted_residual").GetDouble(), 9);
        Assert.Equal(string.Empty, anchor.GetProperty("fitted_note").GetString());
        Assert.Contains("# [CALIBRATED] seed=123456789 loss=0.25", root.GetProperty("yaml_patch").GetString(), StringComparison.Ordinal);
    }

    [Fact]
    public void WriteOutputFile_CreatesParentsAndWritesExactText()
    {
        using var temp = new TempDirectory();
        string path = temp.Combine("nested", "reports", "summary.json");
        string written = ReportWriter.WriteOutputFile(path, "{\"ok\":true}\n");
        Assert.Equal(Path.GetFullPath(path), written);
        Assert.Equal("{\"ok\":true}\n", File.ReadAllText(written));
    }

    private static FitReport BuildSampleReport()
    {
        var parameter = new ParameterReportRow
        {
            Path = "waveform.system_loss_lin",
            Scale = "linear",
            Min = 1.2,
            Max = 6.0,
            Initial = 1.6,
            Fitted = 1.2,
            AtBound = true,
            BoundSide = "min",
        };
        var anchor = new AnchorReportRow
        {
            Id = "look-up-detection",
            Kind = "detection_range",
            RadarMode = "rws",
            PrfRegime = null,
            Geometry = "look_up",
            Weight = 1.0,
            Metric = "range_m",
            Bound = "equality",
            RlTarget = 74080.0,
            RlTargetDisplay = "74080 m",
            Tolerance = 1000.0,
            InitialSim = 80000.0,
            InitialResidual = 5.92,
            InitialAdditionalLoss = 0.0,
            InitialNote = string.Empty,
            FittedSim = 74080.0,
            FittedResidual = 0.0,
            FittedAdditionalLoss = 0.0,
            FittedNote = string.Empty,
        };
        FitParameter[] fitParameters = [new FitParameter { Path = "waveform.system_loss_lin", Min = 1.2, Max = 6.0, Scale = ParameterScale.Linear }];
        double[] fittedValues = [1.2];
        return new FitReport
        {
            Command = "fit",
            SpecPath = "sample.fit.yaml",
            RadarYaml = "configs/reference/cold-war/mprf-fighter-radar.yaml",
            RadarYamlPath = "C:/repo/configs/reference/cold-war/mprf-fighter-radar.yaml",
            ConfigRoot = "configs",
            ConfigRootPath = "C:/repo/configs",
            Metadata = new RunMetadata
            {
                Seed = 123456789UL,
                Method = "hybrid",
                Trials = 20,
                MaxEvaluations = 40,
                Restarts = 1,
                RestartsRun = 2,
                Tolerance = 1.0e-4,
                EvaluationsUsed = 7,
                InvalidCandidates = 0,
                InitialLoss = 4.5,
                FittedLoss = 0.25,
                ElapsedMs = 12.5,
                IsFit = true,
            },
            IsUnderdetermined = true,
            HardwareOverrideUsed = false,
            Warnings = [new ReportWarning("underdetermined", "underdetermined: 2 parameters > 1 anchors; the solution is not unique.")],
            Parameters = [parameter],
            Anchors = [anchor],
            YamlPatch = ReportWriter.BuildYamlPatch(fitParameters, fittedValues, 123456789UL, 0.25, "configs/reference/cold-war/mprf-fighter-radar.yaml"),
        };
    }

    private static YamlNode FindChild(YamlMappingNode mapping, string key)
    {
        foreach (KeyValuePair<YamlNode, YamlNode> pair in mapping.Children)
        {
            if (pair.Key is YamlScalarNode { Value: string text } && string.Equals(text, key, StringComparison.Ordinal))
            {
                return pair.Value;
            }
        }

        throw new InvalidOperationException("missing YAML key '" + key + "'");
    }

    private static double ChildScalar(YamlMappingNode root, params string[] keys)
    {
        YamlMappingNode current = root;
        for (int i = 0; i < keys.Length - 1; i++)
        {
            current = Assert.IsType<YamlMappingNode>(FindChild(current, keys[i]));
        }

        var scalar = Assert.IsType<YamlScalarNode>(FindChild(current, keys[^1]));
        return double.Parse(scalar.Value ?? string.Empty, NumberStyles.Float, CultureInfo.InvariantCulture);
    }
}
