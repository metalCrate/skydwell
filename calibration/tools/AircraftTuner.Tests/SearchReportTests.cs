using System;
using System.Collections.Generic;
using System.IO;
using System.Linq;
using System.Text.Json;
using System.Threading.Tasks;
using AircraftTuner.Engine;
using AircraftTuner.Model;
using Xunit;

namespace AircraftTuner.Tests;

public sealed class SearchReportTests
{
    [Fact]
    public void SearchUsesFixedBudgetAndIsBitIdenticalAcrossWorkerCountsWithoutTouchingHoldout()
    {
        TuningSession session = TestSupport.F16Session.Value;
        SearchOutcome sequential = session.RunSearch(workersOverride: 1);
        SearchOutcome parallel = session.RunSearch(workersOverride: 4);

        Assert.Equal(session.Spec.Search.MaxEvaluations, sequential.Budget);
        Assert.Equal(sequential.Budget, sequential.EvaluationsUsed);
        Assert.Equal(sequential.Budget, sequential.Trials.Count);
        Assert.Equal(session.Spec.Search.ScreenCandidates, sequential.ScreenCount);
        Assert.Equal(sequential.Budget - sequential.ScreenCount, sequential.OptimizerEvaluations);
        Assert.True(sequential.RestartsRun >= 1);
        for (int index = 0; index < sequential.Trials.Count; index++)
        {
            Assert.Equal(index, sequential.Trials[index].Index);
            Assert.Equal(index < sequential.ScreenCount ? "screen" : "optimizer", sequential.Trials[index].Source);
            Assert.False(sequential.Trials[index].HoldoutEvaluated);
            Assert.DoesNotContain(sequential.Trials[index].Conditions.Keys, key => key.Contains("holdout", StringComparison.Ordinal));
        }

        Assert.NotNull(sequential.Best);
        Assert.True(sequential.Best.TrainFeasible);
        Assert.True(double.IsFinite(sequential.Best.ObjectiveValue));
        Assert.False(sequential.Best.HoldoutEvaluated);
        Assert.Equal(parallel.Best.Index, sequential.Best.Index);
        Assert.Equal(parallel.Best.ObjectiveValue, sequential.Best.ObjectiveValue);
        Assert.Equal(parallel.EvaluationsUsed, sequential.EvaluationsUsed);
        Assert.Equal(parallel.RestartsRun, sequential.RestartsRun);
        Assert.Equal(parallel.Best.Unit, sequential.Best.Unit);
        Assert.Equal(parallel.Best.Parameters, sequential.Best.Parameters);
        Assert.Equal(parallel.Trials.Count, sequential.Trials.Count);

        for (int index = 0; index < sequential.Trials.Count; index++)
        {
            CandidateEvaluation left = sequential.Trials[index];
            CandidateEvaluation right = parallel.Trials[index];
            Assert.Equal(left.Index, right.Index);
            Assert.Equal(left.Source, right.Source);
            Assert.Equal(left.TrainFeasible, right.TrainFeasible);
            Assert.Equal(left.PerformanceCost, right.PerformanceCost);
            Assert.Equal(left.RegularizationCost, right.RegularizationCost);
            Assert.Equal(left.TotalCost, right.TotalCost);
            Assert.Equal(left.ObjectiveValue, right.ObjectiveValue);
            Assert.Equal(left.BoundHits, right.BoundHits);
            Assert.Equal(left.Failures, right.Failures);
            Assert.Equal(left.Unit, right.Unit);
            Assert.Equal(left.Parameters, right.Parameters);
        }
    }

    [Fact]
    public void FullTuneReportsAreBitIdenticalAcrossWorkersRepeatsAndNeverModifyConfigs()
    {
        TuningRunResult cachedSequential = TestSupport.F16Run.Value;
        TuningSession session = TestSupport.F16Session.Value;
        string configsDirectory = Path.Combine(TestSupport.Root, "configs");
        string configsBefore = TestSupport.TreeHash(configsDirectory);
        string specBefore = TestSupport.Sha256File(session.Spec.SpecPath);
        string airframeBefore = TestSupport.Sha256File(session.Spec.Aircraft.AirframeYaml);

        TuningRunResult repeatedSequential = session.RunTune(workersOverride: 1);
        TuningRunResult parallel = session.RunTune(workersOverride: 4);

        Assert.Equal(configsBefore, TestSupport.TreeHash(configsDirectory));
        Assert.Equal(specBefore, TestSupport.Sha256File(session.Spec.SpecPath));
        Assert.Equal(airframeBefore, TestSupport.Sha256File(session.Spec.Aircraft.AirframeYaml));
        (int gitExit, string gitStatus, string gitErr) = TestSupport.Git("status", "--porcelain", "--", "configs/");
        Assert.True(gitExit == 0, gitErr);
        Assert.Equal(string.Empty, gitStatus.Trim());

        IReadOnlyDictionary<string, string> cachedFiles = ReportWriter.Render(cachedSequential);
        IReadOnlyDictionary<string, string> sequentialFiles = ReportWriter.Render(repeatedSequential);
        IReadOnlyDictionary<string, string> parallelFiles = ReportWriter.Render(parallel);
        Assert.Equal(ReportWriter.FileNames.OrderBy(n => n, StringComparer.Ordinal), cachedFiles.Keys.OrderBy(n => n, StringComparer.Ordinal));
        foreach (string file in ReportWriter.FileNames)
        {
            Assert.Equal(cachedFiles[file], sequentialFiles[file]);
            Assert.Equal(cachedFiles[file], parallelFiles[file]);
            Assert.DoesNotContain("\r\n", cachedFiles[file], StringComparison.Ordinal);
        }

        string outputRoot = Path.Combine(TestSupport.Root, "artifacts", "aircraft-tuning", "test-temp", "determinism-" + Guid.NewGuid().ToString("N"));
        string outputSequential = Path.Combine(outputRoot, "workers1");
        string outputParallel = Path.Combine(outputRoot, "workers4");
        try
        {
            OutputGuard.WriteAll(outputSequential, cachedFiles);
            OutputGuard.WriteAll(outputParallel, parallelFiles);
            foreach (string file in ReportWriter.FileNames)
            {
                byte[] left = File.ReadAllBytes(Path.Combine(outputSequential, file));
                byte[] right = File.ReadAllBytes(Path.Combine(outputParallel, file));
                Assert.Equal(left, right);
            }
        }
        finally
        {
            if (Directory.Exists(outputRoot))
            {
                Directory.Delete(outputRoot, recursive: true);
            }
        }

        Assert.Equal(cachedSequential.Winner.Index, repeatedSequential.Winner.Index);
        Assert.Equal(cachedSequential.Winner.Index, parallel.Winner.Index);
        Assert.Equal(cachedSequential.Winner.TotalCost, repeatedSequential.Winner.TotalCost);
        Assert.Equal(cachedSequential.Winner.TotalCost, parallel.Winner.TotalCost);
        Assert.Equal(cachedSequential.Search.SearchResultsDigest(), repeatedSequential.Search.SearchResultsDigest());
        Assert.Equal(cachedSequential.Search.SearchResultsDigest(), parallel.Search.SearchResultsDigest());
    }

    [Fact]
    public void F16TuneReportsBoundsTopSensitivityWorstCasesHoldoutAndNoPromotion()
    {
        TuningRunResult run = TestSupport.F16Run.Value;
        TuningSpec spec = run.Session.Spec;
        Assert.True(run.Winner.TrainFeasible);
        Assert.True(run.Winner.HoldoutPassed);
        Assert.True(run.WinnerValidated);
        Assert.True(run.Winner.Accepted);
        Assert.Equal(run.Search.Best.Index, run.Winner.Index);
        Assert.False(run.Search.Best.HoldoutEvaluated);
        Assert.True(run.Winner.HoldoutEvaluated);
        Assert.Equal("train_feasible_holdout_passed_no_promotion", run.Status);
        Assert.Equal(spec.Search.MaxEvaluations, run.Search.EvaluationsUsed);
        Assert.Equal(spec.Search.MaxEvaluations, run.Search.Trials.Count);
        Assert.Contains("no_promotion", run.Status, StringComparison.Ordinal);
        Assert.Contains(run.Search.Trials, trial => trial.BoundHits.Count > 0);
        Assert.True(run.Winner.BoundHits.Count > 0, "the baseline-anchored lateral exponent is expected to be reported at its lower bound");
        Assert.Contains("lateral_tail_exponent:min", run.Winner.BoundHits);
        Assert.NotEmpty(run.TopCandidates);
        Assert.True(run.TopCandidates.Count <= 5);
        Assert.All(run.TopCandidates, candidate => Assert.True(candidate.HoldoutEvaluated));
        for (int index = 1; index < run.TopCandidates.Count; index++)
        {
            CandidateEvaluation previous = run.TopCandidates[index - 1];
            CandidateEvaluation current = run.TopCandidates[index];
            Assert.True(previous.ObjectiveValue < current.ObjectiveValue ||
                (previous.ObjectiveValue == current.ObjectiveValue && previous.Index < current.Index));
        }

        Assert.Equal(7, run.Sensitivity.Count);
        Assert.Equal(new[] { "roll_damping_s", "roll_damping_s", "yaw_damping_s", "yaw_damping_s", "pitch_tail_exponent", "pitch_tail_exponent", "lateral_tail_exponent" }, run.Sensitivity.Select(s => s.ParameterId).ToArray());
        foreach (SensitivityResult term in run.Sensitivity)
        {
            if (double.IsFinite(term.TotalCost) && double.IsFinite(run.BaselineEvaluation.TotalCost))
            {
                Assert.Equal(term.TotalCost - run.BaselineEvaluation.TotalCost, term.DeltaTotalCost, 10);
            }
        }

        Assert.NotEmpty(run.WorstCases);
        Assert.All(run.WorstCases, candidate => Assert.False(candidate.TrainFeasible));
        Assert.Contains(run.WorstCases, candidate => candidate.Failures.Count > 0);

        double expectedRegularization = 0.0;
        for (int index = 0; index < spec.Controller.Parameters.Count; index++)
        {
            ParameterSpec parameter = spec.Controller.Parameters[index];
            double difference = run.Winner.Unit[index] - parameter.DefaultUnit;
            expectedRegularization += parameter.RegularizationWeight * difference * difference;
        }

        Assert.Equal(expectedRegularization, run.Winner.RegularizationCost, 12);
        Assert.True(run.Winner.RegularizationCost > 0.0);
        Assert.Equal(run.Winner.PerformanceCost + run.Winner.RegularizationCost, run.Winner.TotalCost, 10);
        Assert.Equal(run.Winner.TotalCost, run.Winner.ObjectiveValue);
        Assert.True(run.Winner.TotalCost < run.BaselineEvaluation.TotalCost);
        Assert.Equal(0.0, run.BaselineEvaluation.RegularizationCost);
        Assert.Equal(run.BaselineEvaluation.PerformanceCost, run.BaselineEvaluation.TotalCost);

        IReadOnlyDictionary<string, string> files = ReportWriter.Render(run);
        string report = files[ReportWriter.ReportFile];
        foreach (string expected in new[]
                 {
                     "# Aircraft control-tuning report", "no gain is promoted", "Bounds", "Winner", "Held-out validation",
                     "## Sensitivity", "## Worst cases", "## Top train-feasible candidates", "nonregression_pitch_rate_peak",
                     "scenarios.csv", "trials.csv", "sensitivity.csv",
                 })
        {
            Assert.Contains(expected, report, StringComparison.OrdinalIgnoreCase);
        }

        Assert.DoesNotContain("Elapsed", report, StringComparison.OrdinalIgnoreCase);
        Assert.DoesNotContain("elapsed", files[ReportWriter.SummaryFile], StringComparison.OrdinalIgnoreCase);
        Assert.DoesNotContain("\"workers\"", files[ReportWriter.SummaryFile], StringComparison.OrdinalIgnoreCase);
        Assert.DoesNotContain("elapsed", files[ReportWriter.TrialsFile], StringComparison.OrdinalIgnoreCase);
        Assert.DoesNotContain("worker", files[ReportWriter.ScenariosFile], StringComparison.OrdinalIgnoreCase);

        string[] csvLines = files[ReportWriter.TrialsFile].Split('\n', StringSplitOptions.RemoveEmptyEntries);
        Assert.Equal(spec.Search.MaxEvaluations + 1, csvLines.Length);
        Assert.Contains("unit_roll_damping_s", csvLines[0], StringComparison.Ordinal);
        Assert.Contains("value_lateral_tail_exponent", csvLines[0], StringComparison.Ordinal);
        string[] sensitivityLines = files[ReportWriter.SensitivityFile].Split('\n', StringSplitOptions.RemoveEmptyEntries);
        Assert.Equal(run.Sensitivity.Count + 1, sensitivityLines.Length);
        string[] scenarioLines = files[ReportWriter.ScenariosFile].Split('\n', StringSplitOptions.RemoveEmptyEntries);
        Assert.Equal(1 + (run.BaselineEvaluation.Conditions.Count + run.Winner.Conditions.Count), scenarioLines.Length);
        foreach (string metric in MetricCatalog.All)
        {
            Assert.Contains(metric, scenarioLines[0], StringComparison.Ordinal);
        }

        using JsonDocument document = JsonDocument.Parse(files[ReportWriter.SummaryFile]);
        JsonElement root = document.RootElement;
        Assert.Equal("AircraftTuner", root.GetProperty("tool").GetString());
        Assert.Equal("f16-test", root.GetProperty("profile").GetString());
        Assert.False(root.GetProperty("promotion_performed").GetBoolean());
        Assert.Equal(run.Winner.Index, root.GetProperty("winner").GetProperty("index").GetInt32());
        Assert.True(root.GetProperty("winner_validated").GetBoolean());
        Assert.Equal(spec.Search.MaxEvaluations, root.GetProperty("search").GetProperty("evaluations_used").GetInt32());
        Assert.Equal(run.TopCandidates.Count, root.GetProperty("top_candidates").GetArrayLength());
        Assert.Equal(run.Sensitivity.Count, root.GetProperty("sensitivity").GetArrayLength());
        Assert.True(root.GetProperty("gate_failure_counts").EnumerateObject().Any());
        Assert.Contains("\"nonregression_pitch_rate_settling\"", files[ReportWriter.SummaryFile], StringComparison.Ordinal);
    }

    [Fact]
    public void SyntheticProfileTuneValidatesThroughTheSameSearchReportingPipeline()
    {
        TuningRunResult run = TestSupport.SyntheticRun.Value;
        TuningSpec spec = run.Session.Spec;
        Assert.Equal("synthetic-fbw", spec.Profile);
        Assert.True(run.Winner.TrainFeasible);
        Assert.True(run.Winner.HoldoutPassed);
        Assert.True(run.WinnerValidated);
        Assert.True(run.Winner.Accepted);
        Assert.Equal(spec.Search.MaxEvaluations, run.Search.EvaluationsUsed);
        Assert.Equal(spec.Search.MaxEvaluations, run.Search.Trials.Count);
        Assert.Equal(spec.Search.ScreenCandidates, run.Search.ScreenCount);
        Assert.Equal(7, run.Sensitivity.Count);
        Assert.Contains("no_promotion", run.Status, StringComparison.Ordinal);
        IReadOnlyDictionary<string, string> files = ReportWriter.Render(run);
        Assert.Contains("synthetic-trainer-authored", files[ReportWriter.ReportFile], StringComparison.Ordinal);
        Assert.DoesNotContain("f16", files[ReportWriter.ReportFile], StringComparison.OrdinalIgnoreCase);
        using JsonDocument document = JsonDocument.Parse(files[ReportWriter.SummaryFile]);
        Assert.Equal("synthetic-fbw", document.RootElement.GetProperty("profile").GetString());
        Assert.Equal("synthetic-trainer-authored", document.RootElement.GetProperty("baseline").GetProperty("id").GetString());
        Assert.True(document.RootElement.GetProperty("winner").GetProperty("accepted_for_review").GetBoolean());
        Assert.NotEmpty(run.WorstCases);
    }

    [Fact]
    public void TieBreakingIsStrictlyLowerObjectiveThenLowerCandidateIndexAndInfeasibleNeverWins()
    {
        CandidateEvaluation feasibleLate = Feasible(2, 5.0);
        CandidateEvaluation feasibleTieEarlier = Feasible(1, 5.0);
        CandidateEvaluation feasibleBest = Feasible(3, 4.0);
        CandidateEvaluation infeasibleCheap = Infeasible(0, 0.1);

        Assert.Equal(3, TuningSearch.SelectBest(new[] { feasibleLate, feasibleTieEarlier, feasibleBest, infeasibleCheap })!.Index);
        Assert.Equal(3, TuningSearch.SelectBest(new[] { infeasibleCheap, feasibleBest, feasibleLate, feasibleTieEarlier })!.Index);
        Assert.Equal(1, TuningSearch.SelectBest(new[] { feasibleLate, feasibleTieEarlier })!.Index);
        Assert.Equal(1, TuningSearch.SelectBest(new[] { feasibleTieEarlier, feasibleLate })!.Index);
        Assert.True(TuningSearch.IsBetter(feasibleLate, infeasibleCheap));
        Assert.False(TuningSearch.IsBetter(infeasibleCheap, feasibleLate));
        Assert.False(TuningSearch.IsBetter(feasibleBest, feasibleBest));
        Assert.Equal(new[] { 3, 1, 2 }, TuningSearch.TopFeasible(new[] { feasibleLate, feasibleBest, feasibleTieEarlier, infeasibleCheap }, 5).Select(c => c.Index).ToArray());
        Assert.Equal(new[] { 0 }, TuningSearch.WorstCases(new[] { feasibleLate, infeasibleCheap, feasibleBest }, 5).Select(c => c.Index).ToArray());
    }

    [Fact]
    public void CandidateEvaluatorIsStatelessForConcurrentIndependentCalls()
    {
        TuningSession session = TestSupport.F16Session.Value;
        double[] defaultUnit = session.Evaluator.DefaultUnit;
        var units = new[]
        {
            (double[])defaultUnit.Clone(),
            TestSupport.UnitForPhysical(session, new Dictionary<string, double> { ["roll_damping_s"] = 0.2657 }),
            TestSupport.UnitForPhysical(session, new Dictionary<string, double> { ["pitch_tail_exponent"] = 1.105 }),
            TestSupport.UnitForPhysical(session, new Dictionary<string, double> { ["roll_damping_s"] = 0.5, ["yaw_damping_s"] = 1.8 }),
            TestSupport.UnitForPhysical(session, new Dictionary<string, double> { ["lateral_tail_exponent"] = 0.5 }),
            TestSupport.UnitForPhysical(session, new Dictionary<string, double> { ["yaw_damping_s"] = 0.9 }),
        };
        CandidateEvaluation[] sequential = new CandidateEvaluation[units.Length];
        CandidateEvaluation[] concurrent = new CandidateEvaluation[units.Length];
        for (int index = 0; index < units.Length; index++)
        {
            sequential[index] = session.Evaluator.EvaluateTrain(units[index], index, "sequential");
        }

        Parallel.For(0, units.Length, new ParallelOptions { MaxDegreeOfParallelism = 4 }, index =>
        {
            concurrent[index] = session.Evaluator.EvaluateTrain(units[index], index, "concurrent");
        });

        for (int index = 0; index < units.Length; index++)
        {
            CandidateEvaluation left = sequential[index];
            CandidateEvaluation right = concurrent[index];
            Assert.Equal(left.TrainFeasible, right.TrainFeasible);
            Assert.Equal(left.PerformanceCost, right.PerformanceCost);
            Assert.Equal(left.RegularizationCost, right.RegularizationCost);
            Assert.Equal(left.TotalCost, right.TotalCost);
            Assert.Equal(left.Failures, right.Failures);
            Assert.Equal(left.BoundHits, right.BoundHits);
            foreach ((string key, ScenarioEvaluation evaluation) in left.Conditions)
            {
                ScenarioEvaluation other = right.Conditions[key];
                Assert.Equal(evaluation.Passed, other.Passed);
                Assert.Equal(evaluation.AeroFlags, other.AeroFlags);
                Assert.Equal(evaluation.Metrics.Count, other.Metrics.Count);
                foreach ((string metric, double value) in evaluation.Metrics)
                {
                    Assert.Equal(value, other.Metrics[metric]);
                }
            }
        }
    }

    [Fact]
    public void OutputGuardRejectsConfigTreeInputsAndConfigsNamedDirectories()
    {
        TuningSession session = TestSupport.F16Session.Value;
        TuningSpec spec = session.Spec;
        string configRoot = Path.Combine(TestSupport.Root, "configs");
        foreach (string directory in new[]
                 {
                     configRoot,
                     Path.Combine(configRoot, "tuning-out"),
                     Path.Combine(TestSupport.Root, "calibration", "tools", "AircraftTuner", "configs", "out"),
                     Path.Combine(TestSupport.Root, "configs", "sub"),
                 })
        {
            Assert.Throws<TuningSpecException>(() => OutputGuard.ResolveAndValidate(spec, directory, TestSupport.Root));
        }

        string allowed = Path.Combine(TestSupport.Root, "artifacts", "aircraft-tuning", "guard-allowed");
        Assert.Equal(Path.GetFullPath(allowed), OutputGuard.ResolveAndValidate(spec, allowed, TestSupport.Root));
    }

    private static CandidateEvaluation Feasible(int index, double totalCost) => new()
    {
        Index = index,
        Source = "test",
        Unit = new[] { 0.5, 0.5, 0.5, 0.5 },
        Parameters = new Dictionary<string, double>(StringComparer.Ordinal),
        PerformanceCost = totalCost,
        RegularizationCost = 0.0,
        TotalCost = totalCost,
        TrainFeasible = true,
    };

    private static CandidateEvaluation Infeasible(int index, double totalCost) => new()
    {
        Index = index,
        Source = "test",
        Unit = new[] { 0.5, 0.5, 0.5, 0.5 },
        Parameters = new Dictionary<string, double>(StringComparer.Ordinal),
        PerformanceCost = totalCost,
        RegularizationCost = 0.0,
        TotalCost = totalCost,
        TrainFeasible = false,
        Failures = new[] { new GateFailure("test_failure", GateCategory.Handling, "train", "scenario", "test failure") },
    };
}

internal static class SearchOutcomeDigestExtensions
{
    public static string SearchResultsDigest(this SearchOutcome outcome)
    {
        var parts = new List<string>();
        foreach (CandidateEvaluation trial in outcome.Trials)
        {
            parts.Add(string.Join("|", trial.Index, trial.Source, trial.TrainFeasible, trial.PerformanceCost.ToString("R"), trial.RegularizationCost.ToString("R"), trial.TotalCost.ToString("R"), string.Join(",", trial.Unit.Select(u => u.ToString("R")))));
        }

        return string.Join("\n", parts);
    }
}
