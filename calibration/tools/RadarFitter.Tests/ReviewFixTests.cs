using System;
using System.Collections.Generic;
using System.Diagnostics;
using System.Globalization;
using System.IO;
using System.Linq;
using System.Text;
using Xunit;

namespace RadarFitter.Tests;

/// <summary>Regression tests for the findings of independent reviews of commits 4ea8be1 and 267fc1e.</summary>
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

    [Fact]
    public void OutputGuardResolvesDirectoryJunctionsAndLinkedInputsToRealTargets()
    {
        using var temp = new TempDirectory();
        string configRoot = temp.Combine("configs");
        string radarDir = Path.Combine(configRoot, "radars");
        Directory.CreateDirectory(radarDir);
        string radarPath = Path.Combine(radarDir, "cold-war.yaml");
        File.Copy(TestPaths.ColdWarRadarYaml, radarPath);
        string specYaml = MiniSpecs.OneParameter("waveform.system_loss_lin", 1.2, 6.0, radarYaml: radarPath, configRoot: configRoot);
        string specPath = temp.Write("junction.fit.yaml", specYaml);

        // A directory junction whose name has no "configs" segment points at the temp config_root. A write
        // through it would land inside the authoring tree, so the guard must resolve the link and reject it.
        string junction = temp.Combine("looks-like-output");
        Assert.True(TryCreateDirectoryLink(junction, configRoot), "could not create a temporary directory junction for the output-guard regression test");
        string viaJunction = Path.Combine(junction, "report.md");
        (int junctionExit, string junctionOut, string junctionErr) = Cli.Run("fit", specPath, "--out-report", viaJunction);
        Assert.Equal(2, junctionExit);
        Assert.Equal(string.Empty, junctionOut);
        Assert.Contains("inside config_root", junctionErr, StringComparison.Ordinal);
        Assert.Contains("Usage:", junctionErr, StringComparison.Ordinal);
        Assert.False(File.Exists(Path.Combine(configRoot, "report.md")));

        // File symlinks need extra privileges on Windows. Where the host allows them, a symlinked output file
        // that targets the radar asset or the fit spec must be rejected and the targets left unchanged.
        string linkedRadar = temp.Combine("radar-link.yaml");
        if (TryCreateFileLink(linkedRadar, radarPath))
        {
            string before = File.ReadAllText(radarPath);
            (int radarExit, string radarOut, string radarErr) = Cli.Run("fit", specPath, "--out-report", linkedRadar);
            Assert.Equal(2, radarExit);
            Assert.Equal(string.Empty, radarOut);
            Assert.Contains("overwrite the radar YAML asset", radarErr, StringComparison.Ordinal);
            Assert.Equal(before, File.ReadAllText(radarPath));

            string linkedSpec = temp.Combine("spec-link.yaml");
            Assert.True(TryCreateFileLink(linkedSpec, specPath));
            (int specExit, _, string specErr) = Cli.Run("fit", specPath, "--out-report", linkedSpec);
            Assert.Equal(2, specExit);
            Assert.Contains("overwrite the fit spec", specErr, StringComparison.Ordinal);
            Assert.Equal(specYaml, File.ReadAllText(specPath));
        }

        // The guard resolves links instead of banning them: a junction to an ordinary output directory is fine.
        string realOut = temp.Combine("real-out");
        Directory.CreateDirectory(realOut);
        string outLink = temp.Combine("out-link");
        Assert.True(TryCreateDirectoryLink(outLink, realOut), "could not create a temporary output-directory link");
        string linkedReport = Path.Combine(realOut, "linked-report.md");
        string requestedLinkedReport = Path.Combine(outLink, "linked-report.md");
        (int okExit, string okOut, string okErr) = Cli.Run("fit", specPath, "--out-report", requestedLinkedReport);
        Assert.Equal(0, okExit);
        Assert.DoesNotContain("error:", okErr, StringComparison.Ordinal);
        Assert.True(File.Exists(linkedReport));
        Assert.Contains("Markdown report written: " + requestedLinkedReport, okOut, StringComparison.Ordinal);
    }

    [Fact]
    public void FailedSecondOutput_RollsBackFirstReportAndPreservesExistingTargets()
    {
        using var temp = new TempDirectory();
        string specPath = temp.Write("rollback.fit.yaml", MiniSpecs.OneParameter("waveform.system_loss_lin", 1.2, 6.0));
        string reportPath = temp.Combine("fit-report.md");
        string jsonDirectory = temp.Combine("json-target-is-a-directory");
        Directory.CreateDirectory(jsonDirectory);

        // Report staging and commit succeed first, then the JSON commit fails because its target is a directory.
        // The newly created report must be rolled back and stdout must stay empty on exit 1.
        (int newExit, string newOut, string newErr) = Cli.Run("fit", specPath, "--out-report", reportPath, "--out-json", jsonDirectory);
        Assert.Equal(1, newExit);
        Assert.Equal(string.Empty, newOut);
        Assert.Contains("error:", newErr, StringComparison.Ordinal);
        Assert.Contains("directory exists at that path", newErr, StringComparison.Ordinal);
        Assert.False(File.Exists(reportPath));
        Assert.True(Directory.Exists(jsonDirectory));
        AssertNoOutputStagingLeftovers(temp.Path);

        // If the report target already existed, a failed JSON commit must restore its previous content.
        const string previousReport = "PRE-EXISTING REPORT\n";
        File.WriteAllText(reportPath, previousReport);
        (int restoreExit, string restoreOut, string restoreErr) = Cli.Run("fit", specPath, "--out-report", reportPath, "--out-json", jsonDirectory);
        Assert.Equal(1, restoreExit);
        Assert.Equal(string.Empty, restoreOut);
        Assert.Contains("error:", restoreErr, StringComparison.Ordinal);
        Assert.Equal(previousReport, File.ReadAllText(reportPath));
        Assert.True(Directory.Exists(jsonDirectory));
        AssertNoOutputStagingLeftovers(temp.Path);

        // Reverse failure: the first requested output (report) is itself a directory, so the first commit
        // fails before either final file is touched; an existing JSON file must keep its previous content.
        string jsonPath = temp.Combine("fit-summary.json");
        const string previousJson = "PRE-EXISTING JSON\n";
        File.WriteAllText(jsonPath, previousJson);
        string reportDirectory = temp.Combine("report-target-is-a-directory");
        Directory.CreateDirectory(reportDirectory);
        (int firstExit, string firstOut, string firstErr) = Cli.Run("fit", specPath, "--out-json", jsonPath, "--out-report", reportDirectory);
        Assert.Equal(1, firstExit);
        Assert.Equal(string.Empty, firstOut);
        Assert.Contains("error:", firstErr, StringComparison.Ordinal);
        Assert.Equal(previousJson, File.ReadAllText(jsonPath));
        Assert.True(Directory.Exists(reportDirectory));
        AssertNoOutputStagingLeftovers(temp.Path);

        // With both targets valid the transaction commits both files, replaces the old contents and reports
        // the written paths on stdout as before.
        (int okExit, string okOut, string okErr) = Cli.Run("fit", specPath, "--out-report", reportPath, "--out-json", jsonPath);
        Assert.Equal(0, okExit);
        Assert.DoesNotContain("error:", okErr, StringComparison.Ordinal);
        Assert.Contains("Markdown report written: " + reportPath, okOut, StringComparison.Ordinal);
        Assert.Contains("JSON summary written: " + jsonPath, okOut, StringComparison.Ordinal);
        Assert.NotEqual(previousReport, File.ReadAllText(reportPath));
        Assert.NotEqual(previousJson, File.ReadAllText(jsonPath));
        AssertNoOutputStagingLeftovers(temp.Path);
    }

    [Fact]
    public void CommitTimeBackupFailureOnSecondOutput_RollsBackFirstCommitAndPreservesLockedJson()
    {
        if (!OperatingSystem.IsWindows())
        {
            return; // FileShare.None does not prevent a same-volume rename on Unix; the directory-target case covers commit rollback there.
        }

        using var temp = new TempDirectory();
        string specPath = temp.Write("locked-rollback.fit.yaml", MiniSpecs.OneParameter("waveform.system_loss_lin", 1.2, 6.0));
        string reportPath = temp.Combine("fit-report.md");
        string jsonPath = temp.Combine("fit-summary.json");
        const string previousJson = "LOCKED PRE-EXISTING JSON\n";
        File.WriteAllText(jsonPath, previousJson);

        // Case 1: a newly created report commits first; the second output already exists but is held exclusively
        // by another handle, so backing it up for replacement fails at commit time and the new report is removed.
        using (var jsonLock = new FileStream(jsonPath, FileMode.Open, FileAccess.ReadWrite, FileShare.None))
        {
            (int exit, string stdout, string stderr) = Cli.Run("fit", specPath, "--out-report", reportPath, "--out-json", jsonPath);
            Assert.Equal(1, exit);
            Assert.Equal(string.Empty, stdout);
            Assert.Contains("error:", stderr, StringComparison.Ordinal);
            Assert.False(File.Exists(reportPath));
            Assert.True(File.Exists(jsonPath));
        }

        Assert.Equal(previousJson, File.ReadAllText(jsonPath));
        AssertNoOutputStagingLeftovers(temp.Path);

        // Case 2: an existing report is backed up and replaced by the first commit; when the second output's
        // backup fails, the first commit is undone and the report is restored byte-for-byte from its backup.
        const string previousReport = "PRE-EXISTING REPORT\n";
        File.WriteAllText(reportPath, previousReport);
        using (var jsonLock = new FileStream(jsonPath, FileMode.Open, FileAccess.ReadWrite, FileShare.None))
        {
            (int exit, string stdout, string stderr) = Cli.Run("fit", specPath, "--out-report", reportPath, "--out-json", jsonPath);
            Assert.Equal(1, exit);
            Assert.Equal(string.Empty, stdout);
            Assert.Contains("error:", stderr, StringComparison.Ordinal);
            Assert.True(File.Exists(reportPath));
        }

        Assert.Equal(previousReport, File.ReadAllText(reportPath));
        Assert.Equal(previousJson, File.ReadAllText(jsonPath));
        AssertNoOutputStagingLeftovers(temp.Path);
    }

    private static void AssertNoOutputStagingLeftovers(string directory)
    {
        string[] leftovers = Directory.GetFiles(directory, "*", SearchOption.AllDirectories)
            .Where(file => Path.GetFileName(file).Contains(".radarfit-", StringComparison.Ordinal))
            .ToArray();
        Assert.Empty(leftovers);
    }

    private static bool TryCreateDirectoryLink(string linkPath, string targetPath)
    {
        try
        {
            Directory.CreateSymbolicLink(linkPath, targetPath);
            return Directory.Exists(linkPath);
        }
        catch (Exception error) when (error is IOException or UnauthorizedAccessException or PlatformNotSupportedException)
        {
            // Fall back to an NTFS junction, which does not require symlink privilege on Windows.
        }

        if (!OperatingSystem.IsWindows())
        {
            return false;
        }

        try
        {
            var startInfo = new ProcessStartInfo("cmd.exe")
            {
                UseShellExecute = false,
                RedirectStandardOutput = true,
                RedirectStandardError = true,
                CreateNoWindow = true,
            };
            startInfo.ArgumentList.Add("/c");
            startInfo.ArgumentList.Add("mklink");
            startInfo.ArgumentList.Add("/J");
            startInfo.ArgumentList.Add(linkPath);
            startInfo.ArgumentList.Add(targetPath);
            using Process? process = Process.Start(startInfo);
            if (process is null)
            {
                return false;
            }

            process.WaitForExit(10000);
            return process.ExitCode == 0 && Directory.Exists(linkPath);
        }
        catch (Exception error) when (error is IOException or InvalidOperationException or System.ComponentModel.Win32Exception)
        {
            return false;
        }
    }

    private static bool TryCreateFileLink(string linkPath, string targetPath)
    {
        try
        {
            File.CreateSymbolicLink(linkPath, targetPath);
            return File.Exists(linkPath);
        }
        catch (Exception error) when (error is IOException or UnauthorizedAccessException or PlatformNotSupportedException)
        {
            return false;
        }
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
