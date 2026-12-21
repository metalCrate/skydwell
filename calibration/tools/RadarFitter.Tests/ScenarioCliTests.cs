using System;
using System.Globalization;
using System.IO;
using System.Text.Json;
using System.Text.RegularExpressions;
using Calibration.Optimization;
using Xunit;

namespace RadarFitter.Tests;

public sealed class ScenarioCliTests
{
    [Fact]
    public void Recovery_FitReducesLossAndMatchesTrueDetectionRange()
    {
        // Synthetic ground truth: two hardware-independent loss terms changed from the authored radar.
        // The optimiser only sees the synthetic RL detection range, never the true values.
        const double trueSystemLoss = 2.3;
        const double trueNoiseFigure = 3.6;

        string placeholderYaml = MiniSpecs.Detection(74080.0, toleranceM: 1000.0, trials: 20, maxEvaluations: 120, restarts: 1);
        FitSpec truthSpec = FitSpecLoader.Parse(placeholderYaml, "recovery-truth.fit.yaml");
        RadarSource truthSource = RadarSource.Load(truthSpec);
        CandidateRadar truthCandidate = truthSource.BuildCandidate(truthSpec.Parameters, [trueSystemLoss, trueNoiseFigure]);
        var truthEvaluator = new ScenarioEvaluator(truthSpec);
        EvaluationResult truthEval = truthEvaluator.Evaluate(truthCandidate);
        Assert.True(truthEval.Valid, truthEval.Error);
        AnchorResult truthAnchor = Assert.Single(truthEval.Anchors);
        double trueRange = truthAnchor.SimValue;
        Assert.True(double.IsFinite(trueRange) && trueRange > 30000.0 && trueRange < 130000.0, "synthetic true range should lie inside the bracket, got " + trueRange.ToString("R", CultureInfo.InvariantCulture));
        Assert.Equal(0.0, truthAnchor.AdditionalLoss, 15);

        string fitYaml = MiniSpecs.Detection(trueRange, toleranceM: 1000.0, trials: 20, maxEvaluations: 120, restarts: 1);
        FitSpec fitSpec = FitSpecLoader.Parse(fitYaml, "recovery-fit.fit.yaml");
        RadarSource source = RadarSource.Load(fitSpec);
        var evaluator = new ScenarioEvaluator(fitSpec);

        double[] initialValues = source.ReadInitialValues(fitSpec.Parameters);
        Assert.Equal(1.6, initialValues[0], 12);
        Assert.Equal(3.0, initialValues[1], 12);
        CandidateRadar initialCandidate = source.BuildCandidate(fitSpec.Parameters, initialValues);
        EvaluationResult initialEval = evaluator.Evaluate(initialCandidate);
        Assert.True(initialEval.Valid, initialEval.Error);
        double initialLoss = initialEval.Loss;
        Assert.True(double.IsFinite(initialLoss) && initialLoss > 5.0, "initial configuration should be visibly wrong, loss=" + initialLoss.ToString("R", CultureInfo.InvariantCulture));

        int dimensions = fitSpec.Parameters.Count;
        double[] initialU = new double[dimensions];
        for (int i = 0; i < dimensions; i++)
        {
            initialU[i] = fitSpec.Parameters[i].ToUnit(initialValues[i]);
        }

        int objectiveCalls = 0;
        bool allInCube = true;
        var options = new OptimizerOptions
        {
            Method = fitSpec.Optimizer.Method,
            MaxEvaluations = fitSpec.Optimizer.MaxEvaluations,
            Restarts = fitSpec.Optimizer.Restarts,
            Tolerance = fitSpec.Optimizer.Tolerance,
        };

        double Objective(double[] u)
        {
            objectiveCalls++;
            var values = new double[dimensions];
            for (int i = 0; i < dimensions; i++)
            {
                if (!double.IsFinite(u[i]) || u[i] < 0.0 || u[i] > 1.0)
                {
                    allInCube = false;
                }

                values[i] = fitSpec.Parameters[i].FromUnit(u[i]);
                if (values[i] < fitSpec.Parameters[i].Min || values[i] > fitSpec.Parameters[i].Max)
                {
                    allInCube = false;
                }
            }

            if (!source.TryBuildCandidate(fitSpec.Parameters, values, out CandidateRadar? candidate, out _) || candidate is null)
            {
                return double.PositiveInfinity;
            }

            EvaluationResult result = evaluator.Evaluate(candidate);
            return result.Valid ? result.Loss : double.PositiveInfinity;
        }

        OptimizationResult optimized = Optimizer.Fit(dimensions, options, fitSpec.Seed, Objective, initialU);

        Assert.True(allInCube, "optimizer evaluated a point outside the unit cube or mapped outside the physical bounds");
        Assert.Equal(objectiveCalls, optimized.EvaluationsUsed);
        Assert.InRange(objectiveCalls, 1, 120);
        Assert.True(optimized.BestLoss <= initialLoss * 0.1, $"loss should drop by more than 90%: initial={initialLoss.ToString("R", CultureInfo.InvariantCulture)}, fitted={optimized.BestLoss.ToString("R", CultureInfo.InvariantCulture)}");

        var fittedValues = new double[dimensions];
        for (int i = 0; i < dimensions; i++)
        {
            fittedValues[i] = fitSpec.Parameters[i].FromUnit(optimized.BestUnit[i]);
            Assert.InRange(fittedValues[i], fitSpec.Parameters[i].Min, fitSpec.Parameters[i].Max);
        }

        CandidateRadar fittedCandidate = source.BuildCandidate(fitSpec.Parameters, fittedValues);
        EvaluationResult fittedEval = evaluator.Evaluate(fittedCandidate);
        Assert.True(fittedEval.Valid, fittedEval.Error);
        AnchorResult fittedAnchor = Assert.Single(fittedEval.Anchors);
        Assert.Equal(0.0, fittedAnchor.AdditionalLoss, 15);
        double relativeError = Math.Abs(fittedAnchor.SimValue - trueRange) / trueRange;
        Assert.True(relativeError < 0.05, $"recovered range {fittedAnchor.SimValue.ToString("R", CultureInfo.InvariantCulture)} m vs synthetic RL {trueRange.ToString("R", CultureInfo.InvariantCulture)} m ({relativeError.ToString("P2", CultureInfo.InvariantCulture)} relative error)");
        Assert.True(fittedEval.Loss <= initialLoss * 0.1, "re-evaluated fitted loss should also drop by more than 90%");
        Assert.Equal(fittedEval.Loss, optimized.BestLoss, 12);
    }

    [Fact]
    public void CliFit_IsBitIdenticalAcrossRuns_AndWritesReports()
    {
        // Synthetic RL target: detection range of the same radar with system loss 2.3 (authored 1.6).
        string placeholderYaml = MiniSpecs.SingleParameterDetection(74080.0, trials: 16, maxEvaluations: 36, restarts: 1);
        FitSpec truthSpec = FitSpecLoader.Parse(placeholderYaml, "cli-truth.fit.yaml");
        RadarSource truthSource = RadarSource.Load(truthSpec);
        CandidateRadar truthCandidate = truthSource.BuildCandidate(truthSpec.Parameters, [2.3]);
        double trueRange = Assert.Single(new ScenarioEvaluator(truthSpec).Evaluate(truthCandidate).Anchors).SimValue;

        using var temp = new TempDirectory();
        string specPath = temp.Write("cli.fit.yaml", MiniSpecs.SingleParameterDetection(trueRange, trials: 16, maxEvaluations: 36, restarts: 1));
        string report1 = temp.Combine("run1", "report.md");
        string json1 = temp.Combine("run1", "summary.json");
        string report2 = temp.Combine("run2", "report.md");
        string json2 = temp.Combine("run2", "summary.json");
        string radarBefore = File.ReadAllText(TestPaths.ColdWarRadarYaml);

        (int ExitCode, string Stdout, string Stderr) first = Cli.Run("fit", specPath, "--out-report", report1, "--out-json", json1);
        (int ExitCode, string Stdout, string Stderr) second = Cli.Run("fit", specPath, "--out-report", report2, "--out-json", json2);

        Assert.Equal(0, first.ExitCode);
        Assert.Equal(0, second.ExitCode);
        Assert.Equal(string.Empty, first.Stderr);
        Assert.Equal(string.Empty, second.Stderr);
        Assert.True(File.Exists(report1) && File.Exists(json1) && File.Exists(report2) && File.Exists(json2), "fit should write the requested report files");
        Assert.Equal(radarBefore, File.ReadAllText(TestPaths.ColdWarRadarYaml));

        string stdout = first.Stdout;
        Assert.Contains("RadarFitter fit", stdout, StringComparison.Ordinal);
        Assert.Matches(@"Parameter Path\s+\|\s+Scale\s+\|\s+Bounds\s+\|\s+Initial\s+\|\s+Fitted\s+\|\s+At Bound\?", stdout);
        Assert.Matches(@"Anchor ID\s+\|\s+Kind\s+\|\s+RL Target\s+\|\s+Initial Sim\s+\|\s+Fitted Sim\s+\|\s+Residual\s+\|\s+Weight", stdout);
        Assert.Contains("Seed: 987654321", stdout, StringComparison.Ordinal);
        Assert.Contains("Method: hybrid", stdout, StringComparison.Ordinal);
        Assert.Contains("Evaluations Used:", stdout, StringComparison.Ordinal);
        Assert.Contains("Initial Loss -> Fitted Loss:", stdout, StringComparison.Ordinal);
        Assert.Contains("Elapsed ms:", stdout, StringComparison.Ordinal);
        Assert.Contains("--- YAML patch (proposal; not applied) ---", stdout, StringComparison.Ordinal);
        Assert.Contains("# [CALIBRATED] seed=987654321 loss=", stdout, StringComparison.Ordinal);
        Assert.Contains("waveform:\n  system_loss_lin:", stdout, StringComparison.Ordinal);
        Assert.Contains("Markdown report written: " + Path.GetFullPath(report1), stdout, StringComparison.Ordinal);
        Assert.Contains("JSON summary written: " + Path.GetFullPath(json1), stdout, StringComparison.Ordinal);

        string markdown = File.ReadAllText(report1);
        Assert.Contains("# RadarFitter calibration report", markdown, StringComparison.Ordinal);
        Assert.Contains("```yaml\n# [CALIBRATED] seed=987654321 loss=", markdown, StringComparison.Ordinal);
        Assert.Contains("waveform:\n  system_loss_lin:", markdown, StringComparison.Ordinal);

        using JsonDocument doc1 = JsonDocument.Parse(File.ReadAllText(json1));
        using JsonDocument doc2 = JsonDocument.Parse(File.ReadAllText(json2));
        JsonElement root1 = doc1.RootElement;
        JsonElement root2 = doc2.RootElement;

        Assert.Equal("fit", root1.GetProperty("command").GetString());
        Assert.Equal(987654321UL, root1.GetProperty("metadata").GetProperty("seed").GetUInt64());
        Assert.Equal("hybrid", root1.GetProperty("metadata").GetProperty("method").GetString());
        Assert.True(root1.GetProperty("metadata").GetProperty("is_fit").GetBoolean());
        Assert.Empty(root1.GetProperty("warnings").EnumerateArray());

        JsonElement parameter = Assert.Single(root1.GetProperty("parameters").EnumerateArray());
        JsonElement anchor = Assert.Single(root1.GetProperty("anchors").EnumerateArray());
        Assert.Equal(trueRange, anchor.GetProperty("rl_target").GetDouble(), 9);
        Assert.Equal("detection_range", anchor.GetProperty("kind").GetString());
        Assert.Equal("equality", anchor.GetProperty("bound").GetString());
        Assert.Equal("waveform.system_loss_lin", parameter.GetProperty("path").GetString());
        Assert.Equal(1.6, parameter.GetProperty("initial").GetDouble(), 12);
        Assert.False(parameter.GetProperty("at_bound").GetBoolean());
        Assert.Equal(0.0, anchor.GetProperty("initial_additional_loss").GetDouble(), 15);
        Assert.Equal(0.0, anchor.GetProperty("fitted_additional_loss").GetDouble(), 15);

        Assert.Equal(root1.GetProperty("metadata").GetProperty("evaluations_used").GetInt32(), root2.GetProperty("metadata").GetProperty("evaluations_used").GetInt32());
        Assert.Equal(BitConverter.DoubleToInt64Bits(root1.GetProperty("metadata").GetProperty("initial_loss").GetDouble()), BitConverter.DoubleToInt64Bits(root2.GetProperty("metadata").GetProperty("initial_loss").GetDouble()));
        Assert.Equal(BitConverter.DoubleToInt64Bits(root1.GetProperty("metadata").GetProperty("fitted_loss").GetDouble()), BitConverter.DoubleToInt64Bits(root2.GetProperty("metadata").GetProperty("fitted_loss").GetDouble()));
        Assert.Equal(BitConverter.DoubleToInt64Bits(parameter.GetProperty("fitted").GetDouble()), BitConverter.DoubleToInt64Bits(root2.GetProperty("parameters")[0].GetProperty("fitted").GetDouble()));
        Assert.Equal(BitConverter.DoubleToInt64Bits(anchor.GetProperty("fitted_sim").GetDouble()), BitConverter.DoubleToInt64Bits(root2.GetProperty("anchors")[0].GetProperty("fitted_sim").GetDouble()));
        Assert.Equal(root1.GetProperty("yaml_patch").GetString(), root2.GetProperty("yaml_patch").GetString());
        // The elapsed-time line is the only expected difference between two otherwise identical runs.
        static string NormalizeElapsed(string text) => Regex.Replace(text, @"\| Elapsed ms \| [0-9.]+ \|", "| Elapsed ms | <elapsed> |", RegexOptions.CultureInvariant);
        Assert.Equal(NormalizeElapsed(markdown), NormalizeElapsed(File.ReadAllText(report2)));
        Assert.Contains("| Elapsed ms | <elapsed> |", NormalizeElapsed(markdown), StringComparison.Ordinal);

        double initialLoss = root1.GetProperty("metadata").GetProperty("initial_loss").GetDouble();
        double fittedLoss = root1.GetProperty("metadata").GetProperty("fitted_loss").GetDouble();
        double fittedLoss2 = root2.GetProperty("metadata").GetProperty("fitted_loss").GetDouble();
        Assert.True(fittedLoss <= initialLoss * 0.1, $"CLI fit should drop loss by >90%: {initialLoss} -> {fittedLoss}");
        Assert.Equal(fittedLoss, fittedLoss2, 15);
        double fittedRange = anchor.GetProperty("fitted_sim").GetDouble();
        double relativeError = Math.Abs(fittedRange - trueRange) / trueRange;
        Assert.True(relativeError < 0.05, $"CLI fitted range {fittedRange} m vs RL {trueRange} m ({relativeError.ToString("P2", CultureInfo.InvariantCulture)})");
        double fittedLossValue = parameter.GetProperty("fitted").GetDouble();
        Assert.InRange(fittedLossValue, 1.2, 6.0);
    }

    [Fact]
    public void CliUsageErrors_ReturnExitCodeTwo()
    {
        (int noArgsExit, string noArgsOut, string noArgsErr) = Cli.Run();
        Assert.Equal(2, noArgsExit);
        Assert.Contains("Usage:", noArgsErr, StringComparison.Ordinal);
        _ = noArgsOut;

        (int helpExit, string helpOut, string helpErr) = Cli.Run("--help");
        Assert.Equal(0, helpExit);
        Assert.Contains("validate-spec", helpOut, StringComparison.Ordinal);
        Assert.Equal(string.Empty, helpErr);

        (int unknownExit, _, string unknownErr) = Cli.Run("calibrate-everything");
        Assert.Equal(2, unknownExit);
        Assert.Contains("unknown command", unknownErr, StringComparison.Ordinal);

        (int missingSpecExit, _, string missingSpecErr) = Cli.Run("validate-spec");
        Assert.Equal(2, missingSpecExit);
        Assert.Contains("required", missingSpecErr, StringComparison.Ordinal);

        (int badOptionExit, _, string badOptionErr) = Cli.Run("validate-spec", "whatever.fit.yaml", "--out-json", "x.json");
        Assert.Equal(2, badOptionExit);
        Assert.Contains("only valid for the fit command", badOptionErr, StringComparison.Ordinal);
        Assert.Contains("Usage:", badOptionErr, StringComparison.Ordinal);

        (int danglingExit, _, string danglingErr) = Cli.Run("fit", "whatever.fit.yaml", "--out-report");
        Assert.Equal(2, danglingExit);
        Assert.Contains("requires a non-empty path", danglingErr, StringComparison.Ordinal);
        Assert.Contains("Usage:", danglingErr, StringComparison.Ordinal);

        (int unknownOptionExit, _, string unknownOptionErr) = Cli.Run("eval", "whatever.fit.yaml", "--bogus");
        Assert.Equal(2, unknownOptionExit);
        Assert.Contains("unknown option", unknownOptionErr, StringComparison.Ordinal);
    }

    [Fact]
    public void CliDomainErrors_ReturnExitCodeOne()
    {
        using var temp = new TempDirectory();
        (int missingExit, _, string missingErr) = Cli.Run("validate-spec", temp.Combine("does-not-exist.fit.yaml"));
        Assert.Equal(1, missingExit);
        Assert.Contains("error:", missingErr, StringComparison.Ordinal);

        string invalidSpec = temp.Write("invalid.fit.yaml", MiniSpecs.Detection(74080.0).Replace("trials: 20", "trials: 20\nbogus_key: 1", StringComparison.Ordinal));
        (int invalidExit, string invalidOut, string invalidErr) = Cli.Run("validate-spec", invalidSpec);
        Assert.Equal(1, invalidExit);
        Assert.Equal(string.Empty, invalidOut);
        Assert.Contains("error:", invalidErr, StringComparison.Ordinal);
        Assert.Contains("bogus_key", invalidErr, StringComparison.Ordinal);

        string hardwareSpec = temp.Write("hardware.fit.yaml", MiniSpecs.OneParameter("waveform.peak_power_w", 10000.0, 200000.0));
        (int hwExit, _, string hwErr) = Cli.Run("validate-spec", hardwareSpec);
        Assert.Equal(1, hwExit);
        Assert.Contains("hardware freeze", hwErr, StringComparison.Ordinal);
        Assert.Contains("--allow-hardware-override", hwErr, StringComparison.Ordinal);

        (int hwOkExit, string hwOkOut, string hwOkErr) = Cli.Run("validate-spec", hardwareSpec, "--allow-hardware-override");
        Assert.Equal(0, hwOkExit);
        Assert.Contains("validate-spec: OK", hwOkOut, StringComparison.Ordinal);
        Assert.Contains("warning: hardware override enabled:", hwOkErr, StringComparison.Ordinal);
    }
}
