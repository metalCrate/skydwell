using System;
using System.Collections.Generic;
using System.Globalization;
using System.IO;
using System.Linq;
using System.Text;
using Xunit;

namespace RadarFitter.Tests;

/// <summary>Regression tests for the findings of the independent review of commit 4ea8be1.</summary>
public sealed class ReviewFixTests
{
    [Fact]
    public void AutoCreatedImmPatch_ContainsAllSixDefaultsAndBakesAfterManualMerge()
    {
        using var temp = new TempDirectory();
        string alphaBetaRadar = temp.Write("alpha-beta-no-imm.yaml", AlphaBetaWithoutImm());
        string alphaBetaText = File.ReadAllText(alphaBetaRadar);

        // Only a non-IMM alpha-beta radar can legitimately omit tracker.imm; for it the raw baker fills
        // the non-IMM defaults and tuning tracker.imm.* auto-creates the six-field mapping.
        foreach (string radarPath in new[] { alphaBetaRadar })
        {
            string yaml = MiniSpecs.OneParameter("tracker.imm.cv_process_noise_m2ps3", 1.0, 10.0, radarYaml: radarPath);
            FitSpec spec = FitSpecLoader.Parse(yaml, temp.Combine("imm.fit.yaml"));
            RadarSource source = RadarSource.Load(spec);
            double[] fitted = [4.5];
            Assert.True(source.TryBuildCandidate(spec.Parameters, fitted, out CandidateRadar? candidate, out string? error), error);
            Assert.NotNull(candidate);

            IReadOnlyList<KeyValuePair<string, string>> supporting = source.GetSupportingPatchValues(spec.Parameters, fitted);
            Assert.Equal(
                [
                    "tracker.imm.cv_process_noise_m2ps3",
                    "tracker.imm.ca_process_noise_m2ps5",
                    "tracker.imm.transition_cv_to_cv",
                    "tracker.imm.transition_ca_to_ca",
                    "tracker.imm.initial_vel_sigma_mps",
                    "tracker.imm.initial_accel_sigma_mps2",
                ],
                supporting.Select(entry => entry.Key).ToArray());
            Assert.Equal("4.5", supporting[0].Value);
            Assert.Equal("20.0", supporting[1].Value);
            Assert.Equal("0.96", supporting[2].Value);
            Assert.Equal("0.92", supporting[3].Value);
            Assert.Equal("40.0", supporting[4].Value);
            Assert.Equal("20.0", supporting[5].Value);

            string patch = ReportWriter.BuildYamlPatch(spec.Parameters, fitted, 123456789UL, 0.25, "radar.yaml", supporting);
            Assert.Contains(
                "tracker:\n  imm:\n    cv_process_noise_m2ps3: 4.5\n    ca_process_noise_m2ps5: 20.0\n    transition_cv_to_cv: 0.96\n    transition_ca_to_ca: 0.92\n    initial_vel_sigma_mps: 40.0\n    initial_accel_sigma_mps2: 20.0\n",
                patch,
                StringComparison.Ordinal);

            string mergedText = MergeImmIntoExistingTracker(alphaBetaText, patch);
            string mergedPath = temp.Write(Path.GetFileNameWithoutExtension(radarPath) + "-merged.yaml", mergedText);
            string probeYaml = MiniSpecs.OneParameter("waveform.system_loss_lin", 1.2, 6.0, radarYaml: mergedPath);
            FitSpec probe = FitSpecLoader.Parse(probeYaml, temp.Combine("merged-probe.fit.yaml"));
            _ = RadarSource.Load(probe);
        }

    }

    [Fact]
    public void AutoCreatedFrontEndAndCcmPatch_ContainsCompleteLegacyBlocksAndBakesAfterManualMerge()
    {
        using var temp = new TempDirectory();
        string yaml = MiniSpecs.OneParameter("front_end.mlc_notch_half_width_mps", 5.0, 50.0);
        const string firstScale = "    scale: linear\n";
        Assert.Contains(firstScale, yaml, StringComparison.Ordinal);
        yaml = yaml.Replace(
            firstScale,
            firstScale +
            "  - path: ccm.slb_guard_ratio_lin\n" +
            "    min: 1.0\n" +
            "    max: 10.0\n" +
            "    scale: linear\n",
            StringComparison.Ordinal);

        string specPath = temp.Write("front-end-ccm.fit.yaml", yaml);
        FitSpec spec = FitSpecLoader.Load(specPath);
        RadarSource source = RadarSource.Load(spec);
        double[] fitted = [31.0, 6.5];
        IReadOnlyList<KeyValuePair<string, string>> supporting = source.GetSupportingPatchValues(spec.Parameters, fitted);
        Assert.Equal(12 + 8, supporting.Count);
        Assert.Equal("front_end.false_alarm_probability_pfa", supporting[0].Key);
        Assert.Contains(supporting, entry => entry.Key == "front_end.mlc_notch_half_width_mps" && entry.Value == "31");
        Assert.Contains(supporting, entry => entry.Key == "front_end.bypass_coherent_filter");
        Assert.Contains(supporting, entry => entry.Key == "front_end.cfar_reference_cells_half_n");
        Assert.Contains(supporting, entry => entry.Key == "ccm.bypass_ccm_gates");
        Assert.Contains(supporting, entry => entry.Key == "ccm.slb_guard_ratio_lin" && entry.Value == "6.5");

        string patch = ReportWriter.BuildYamlPatch(spec.Parameters, fitted, 123456789UL, 0.25, "configs/reference/cold-war/mprf-fighter-radar.yaml", supporting);
        Assert.Contains("front_end:\n  false_alarm_probability_pfa: ", patch, StringComparison.Ordinal);
        Assert.Contains("  mlc_notch_half_width_mps: 31\n", patch, StringComparison.Ordinal);
        Assert.Contains("  cfar_reference_cells_half_n: 8\n", patch, StringComparison.Ordinal);
        Assert.Contains("\nccm:\n  slb_guard_ratio_lin: 6.5\n", patch, StringComparison.Ordinal);
        Assert.Contains("  bypass_ccm_gates: false\n", patch, StringComparison.Ordinal);

        // Merging the emitted blocks into the authored cold-war radar (which omits both) must produce a
        // document that the raw baker accepts; a partial block would be rejected.
        string mergedPath = temp.Write("cold-war-with-stages.yaml", AppendRootPatch(ColdWarRadar(), patch));
        string probeYaml = MiniSpecs.OneParameter("waveform.system_loss_lin", 1.2, 6.0, radarYaml: mergedPath);
        _ = RadarSource.Load(FitSpecLoader.Parse(probeYaml, temp.Combine("stages-probe.fit.yaml")));
    }

    [Fact]
    public void RawAuthoredRadar_IsValidatedBeforeAnyAutoCreation()
    {
        using var temp = new TempDirectory();
        string immKalmanNoImm = temp.Write("imm-kalman-no-imm.yaml", WithoutImm(ColdWarRadar()));
        string invalidYaml = MiniSpecs.OneParameter("tracker.imm.cv_process_noise_m2ps3", 1.0, 10.0, radarYaml: immKalmanNoImm);
        FitSpec invalidSpec = FitSpecLoader.Parse(invalidYaml, temp.Combine("invalid-imm.fit.yaml"));
        FitSpecException error = Assert.Throws<FitSpecException>(() => RadarSource.Load(invalidSpec));
        Assert.Contains("does not bake into a valid radar definition", error.Message, StringComparison.Ordinal);
        Assert.Contains("imm", error.Message, StringComparison.OrdinalIgnoreCase);

        // A non-IMM alpha-beta radar may legitimately omit tracker.imm; the raw baker fills non-IMM defaults.
        string alphaBetaNoImm = temp.Write("alpha-beta-no-imm.yaml", AlphaBetaWithoutImm());
        string alphaYaml = MiniSpecs.OneParameter("tracker.imm.cv_process_noise_m2ps3", 1.0, 10.0, radarYaml: alphaBetaNoImm);
        FitSpec alphaSpec = FitSpecLoader.Parse(alphaYaml, temp.Combine("alpha.fit.yaml"));
        RadarSource alphaSource = RadarSource.Load(alphaSpec);
        Assert.NotNull(alphaSource.BuildCandidate(alphaSpec.Parameters, [2.0]));
    }

    [Fact]
    public void YamlStructureValidation_RejectsAnchorsTagsMergeKeysAndExcessDepthLikeConfigBaker()
    {
        using var temp = new TempDirectory();
        string baseRadar = ColdWarRadar();
        var rejected = new (string Label, string RadarText, string ExpectedFragment)[]
        {
            ("anchor and alias", baseRadar + "\nx_anchor: &a 1\nx_alias: *a\n", "YAML aliases, anchors and explicit tags are unsupported"),
            ("explicit tag", baseRadar + "\nx_tag: !!str hello\n", "YAML aliases, anchors and explicit tags are unsupported"),
            ("merge key", baseRadar + "\nx_merge:\n  <<: {a: 1}\n", "unique scalar keys and no merge keys"),
            ("duplicate key", baseRadar + "\nrole: radar\n", "Duplicate key"),
            ("excess depth", baseRadar + "\n" + DeepMapping("x_deep", 20), "YAML nesting exceeds the supported depth"),
        };

        foreach ((string label, string radarText, string expectedFragment) in rejected)
        {
            string radarPath = temp.Write("bad-" + label.Replace(' ', '-') + ".yaml", radarText);
            string yaml = MiniSpecs.OneParameter("waveform.system_loss_lin", 1.2, 6.0, radarYaml: radarPath);
            FitSpec spec = FitSpecLoader.Parse(yaml, temp.Combine("bad.fit.yaml"));
            FitSpecException error = Assert.Throws<FitSpecException>(() => RadarSource.Load(spec));
            Assert.True(error.Message.Contains(expectedFragment, StringComparison.Ordinal), $"{label}: expected '{expectedFragment}', got: {error.Message}");
        }

        string oversized = baseRadar + "\n# " + new string('x', 1024 * 1024 + 16) + "\n";
        string oversizedPath = temp.Write("oversized-radar.yaml", oversized);
        FitSpec oversizedSpec = FitSpecLoader.Parse(
            MiniSpecs.OneParameter("waveform.system_loss_lin", 1.2, 6.0, radarYaml: oversizedPath),
            temp.Combine("oversized.fit.yaml"));
        FitSpecException sizeError = Assert.Throws<FitSpecException>(() => RadarSource.Load(oversizedSpec));
        Assert.Contains("exceeds the supported size", sizeError.Message, StringComparison.Ordinal);
    }

    [Fact]
    public void ModularComponentValidation_RejectsAnchorsAndOversizeFilesAndStillAcceptsValidRefs()
    {
        using var temp = new TempDirectory();
        string configRoot = temp.Combine("configs");
        string radarPath = temp.Combine("configs", "radars", "modular.yaml");
        string componentPath = temp.Combine("configs", "components", "waveform.yaml");
        string specPath = temp.Combine("modular.fit.yaml");

        (string validComponent, string modularRadar) = ModularRadarWithWaveformComponent(string.Empty);
        _ = temp.Write("configs/components/waveform.yaml", validComponent);
        _ = temp.Write("configs/radars/modular.yaml", modularRadar);
        string specYaml = MiniSpecs.OneParameter("waveform.system_loss_lin", 1.2, 6.0, radarYaml: radarPath, configRoot: configRoot);
        _ = temp.Write("modular.fit.yaml", specYaml);
        FitSpec validSpec = FitSpecLoader.Load(specPath, baseDirectory: temp.Path);
        _ = RadarSource.Load(validSpec);

        (_, string anchoredRadar) = ModularRadarWithWaveformComponent("  x_anchor: &a 1\n  x_alias: *a\n");
        _ = temp.Write("configs/components/waveform.yaml", validComponent + "  x_anchor: &a 1\n  x_alias: *a\n");
        _ = temp.Write("configs/radars/modular.yaml", anchoredRadar);
        FitSpec anchoredSpec = FitSpecLoader.Load(specPath, baseDirectory: temp.Path);
        FitSpecException anchorError = Assert.Throws<FitSpecException>(() => RadarSource.Load(anchoredSpec));
        Assert.Contains("aliases, anchors and explicit tags are unsupported", anchorError.Message, StringComparison.Ordinal);

        _ = temp.Write("configs/components/waveform.yaml", validComponent + "\n# " + new string('x', 1024 * 1024 + 16) + "\n");
        _ = temp.Write("configs/radars/modular.yaml", modularRadar);
        FitSpec oversizedSpec = FitSpecLoader.Load(specPath, baseDirectory: temp.Path);
        FitSpecException sizeError = Assert.Throws<FitSpecException>(() => RadarSource.Load(oversizedSpec));
        Assert.Contains("exceeds the supported size", sizeError.Message, StringComparison.Ordinal);

        _ = temp.Write("configs/components/waveform.yaml", validComponent);
        string linkedComponent = temp.Combine("outside-waveform.yaml");
        _ = temp.Write("outside-waveform.yaml", validComponent);
        try
        {
            File.Delete(componentPath);
            File.CreateSymbolicLink(componentPath, linkedComponent);
        }
        catch (Exception linkError) when (linkError is IOException or UnauthorizedAccessException or PlatformNotSupportedException)
        {
            // Creating symlinks may be forbidden on this host; the root-jail/reparse walk is still covered by source review.
            return;
        }

        FitSpec linkedSpec = FitSpecLoader.Load(specPath, baseDirectory: temp.Path);
        FitSpecException linkFailure = Assert.Throws<FitSpecException>(() => RadarSource.Load(linkedSpec));
        Assert.Contains("must not traverse links", linkFailure.Message, StringComparison.Ordinal);
    }

    [Fact]
    public void OutputPathsInsideAuthoringTreeAreUsageErrorsAndNoFilesAreWritten()
    {
        string radarBefore = File.ReadAllText(TestPaths.ColdWarRadarYaml);
        string forbiddenReport = Path.Combine(TestPaths.ConfigRoot, "radarfit-should-not-exist.md");
        Assert.False(File.Exists(forbiddenReport));

        (int configExit, string configOut, string configErr) = Cli.Run("fit", TestPaths.SampleSpec, "--out-report", forbiddenReport);
        Assert.Equal(2, configExit);
        Assert.Equal(string.Empty, configOut);
        Assert.Contains("inside config_root", configErr, StringComparison.Ordinal);
        Assert.Contains("Usage:", configErr, StringComparison.Ordinal);
        Assert.False(File.Exists(forbiddenReport));

        (int overwriteExit, _, string overwriteErr) = Cli.Run("fit", TestPaths.SampleSpec, "--out-report", TestPaths.ColdWarRadarYaml);
        Assert.Equal(2, overwriteExit);
        Assert.Contains("overwrite", overwriteErr, StringComparison.Ordinal);
        Assert.Contains("Usage:", overwriteErr, StringComparison.Ordinal);
        Assert.Equal(radarBefore, File.ReadAllText(TestPaths.ColdWarRadarYaml));

        using var temp = new TempDirectory();
        string underNamedConfigs = temp.Combine("configs", "report.md");
        (int configsExit, _, string configsErr) = Cli.Run("fit", TestPaths.SampleSpec, "--out-report", underNamedConfigs);
        Assert.Equal(2, configsExit);
        Assert.Contains("configs", configsErr, StringComparison.Ordinal);
        Assert.False(File.Exists(underNamedConfigs));

        string same = temp.Combine("same-output.txt");
        (int sameExit, _, string sameErr) = Cli.Run("fit", TestPaths.SampleSpec, "--out-report", same, "--out-json", same);
        Assert.Equal(2, sameExit);
        Assert.Contains("different files", sameErr, StringComparison.Ordinal);
        Assert.False(File.Exists(same));

        string jsonInside = Path.Combine(TestPaths.ConfigRoot, "radarfit-should-not-exist.json");
        (int jsonExit, _, string jsonErr) = Cli.Run("fit", TestPaths.SampleSpec, "--out-json", jsonInside);
        Assert.Equal(2, jsonExit);
        Assert.Contains("inside config_root", jsonErr, StringComparison.Ordinal);
        Assert.False(File.Exists(jsonInside));
    }

    private static string ColdWarRadar() => File.ReadAllText(TestPaths.ColdWarRadarYaml);

    private static string WithoutImm(string radarText)
    {
        int immStart = radarText.IndexOf("\n  imm:\n", StringComparison.Ordinal);
        Assert.True(immStart > 0, "fixture assumption: cold-war radar has a tracker.imm block");
        string result = radarText[..(immStart + 1)];
        Assert.DoesNotContain("\n  imm:\n", result, StringComparison.Ordinal);
        return result;
    }

    private static string AlphaBetaWithoutImm()
    {
        string radarText = ColdWarRadar();
        int trackerStart = radarText.IndexOf("\ntracker:\n", StringComparison.Ordinal);
        Assert.True(trackerStart > 0, "fixture assumption: cold-war radar has a top-level tracker mapping");
        const string alphaBetaTracker =
            "tracker:\n" +
            "  kind: alpha_beta\n" +
            "  init_m: 2\n" +
            "  init_n: 9\n" +
            "  coast_threshold_s: 2.0\n" +
            "  drop_threshold_s: 5.0\n" +
            "  gate_gamma: 25.0\n" +
            "  default_angle_range_m: 100000.0\n" +
            "  accel_decay_tau_s: 1.5\n" +
            "  alpha_gain: 0.55\n" +
            "  beta_gain: 0.22\n";
        return radarText[..(trackerStart + 1)] + alphaBetaTracker;
    }

    private static string PatchBody(string patch) =>
        string.Join("\n", patch.Split('\n').Where(line => line.Length > 0 && !line.StartsWith('#'))) + "\n";

    private static string MergeImmIntoExistingTracker(string radarText, string patch)
    {
        // Manual merge into an existing tracker block: keep the authored tracker fields (kind, init_m, ...)
        // and add the emitted imm sub-block at the same indentation. The fragment only contributes tracker.imm.
        string[] lines = PatchBody(patch).Split('\n', StringSplitOptions.RemoveEmptyEntries);
        Assert.Equal("tracker:", lines[0]);
        Assert.Equal("  imm:", lines[1]);
        Assert.EndsWith("\n", radarText, StringComparison.Ordinal);
        Assert.Contains("\ntracker:\n", radarText, StringComparison.Ordinal);
        return radarText + string.Join("\n", lines.Skip(1)) + "\n";
    }

    private static string AppendRootPatch(string radarText, string patch) =>
        radarText.TrimEnd('\n') + "\n" + PatchBody(patch);

    private static string DeepMapping(string rootKey, int levels)
    {
        var builder = new StringBuilder();
        builder.Append(rootKey).Append(":\n");
        for (int level = 0; level < levels; level++)
        {
            builder.Append(new string(' ', 2 * (level + 1))).Append("level").Append(level.ToString(CultureInfo.InvariantCulture)).Append(":\n");
        }

        builder.Append(new string(' ', 2 * (levels + 1))).Append("value: 1\n");
        return builder.ToString();
    }

    private static (string Component, string Radar) ModularRadarWithWaveformComponent(string extraComponentLines)
    {
        string radarText = ColdWarRadar();
        int waveformStart = radarText.IndexOf("\nwaveform:\n", StringComparison.Ordinal);
        int receiverStart = radarText.IndexOf("\nreceiver:\n", StringComparison.Ordinal);
        Assert.True(waveformStart > 0 && receiverStart > waveformStart, "fixture assumption: cold-war radar has inline waveform followed by receiver");
        string[] waveformLines = radarText[(waveformStart + 1)..receiverStart].Split('\n', StringSplitOptions.RemoveEmptyEntries);
        var component = new StringBuilder("component: rf_waveform\nspec:\n");
        foreach (string line in waveformLines.Skip(1))
        {
            component.Append("  ").Append(line.TrimStart()).Append('\n');
        }

        component.Append(extraComponentLines);
        string modularRadar = radarText[..(waveformStart + 1)] +
            "waveform:\n  ref: components/waveform.yaml\n" +
            radarText[(receiverStart + 1)..];
        return (component.ToString(), modularRadar);
    }
}
