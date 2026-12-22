using System;
using System.Collections.Generic;
using System.Globalization;
using System.IO;
using System.Linq;
using System.Text;
using AircraftTuner.Adapters;
using AircraftTuner.Engine;
using AircraftTuner.Model;

namespace AircraftTuner;

public static class Program
{
    private const string Usage =
        "Usage:\n" +
        "  AircraftTuner validate-spec <spec.tune.yaml>\n" +
        "  AircraftTuner eval <spec.tune.yaml> [--set <parameter_id>=<physical_value>]...\n" +
        "  AircraftTuner tune <spec.tune.yaml> [--out-dir <directory>] [--workers <1..32>]\n" +
        "  AircraftTuner bake-identity <airframe_yaml> <atmosphere_yaml> <config_root>\n" +
        "\n" +
        "Commands:\n" +
        "  validate-spec   Strictly parse the spec, verify frozen baseline hashes/bakes, and validate baseline train, corner and holdout gates. Writes nothing.\n" +
        "  eval            Evaluate the frozen baseline (or physical --set overrides) through the same candidate path and print train/corner/holdout results. Writes nothing.\n" +
        "  tune            Run deterministic regularized search, held-out validation and sensitivity diagnostics, then write report.md, summary.json, scenarios.csv, trials.csv and sensitivity.csv.\n" +
        "  bake-identity   Print the raw YAML and baked pack SHA-256 identities needed to author a frozen baseline block.\n" +
        "\n" +
        "Exit codes: 0 success, 1 validation/runtime failure, 2 usage error.\n";

    public static int Main(string[] args) => Run(args, Console.Out, Console.Error);

    public static int Run(string[] args, TextWriter stdout, TextWriter stderr)
    {
        if (args.Length == 0 || args[0] is "-h" or "--help" or "help")
        {
            stdout.Write(Usage);
            return 0;
        }

        try
        {
            return args[0] switch
            {
                "validate-spec" => RunValidate(args, stdout, stderr),
                "eval" => RunEval(args, stdout, stderr),
                "tune" => RunTune(args, stdout, stderr),
                "bake-identity" => RunBakeIdentity(args, stdout, stderr),
                _ => UsageError(stderr, $"unknown command '{args[0]}'"),
            };
        }
        catch (Exception error) when (error is TuningSpecException or CandidateBuildException or IOException or UnauthorizedAccessException or ArgumentException or InvalidDataException or InvalidOperationException)
        {
            stderr.WriteLine("error: " + error.Message);
            return 1;
        }
    }

    private static int RunValidate(string[] args, TextWriter stdout, TextWriter stderr)
    {
        if (args.Length != 2 || args[1].StartsWith("-", StringComparison.Ordinal))
        {
            return UsageError(stderr, "validate-spec expects exactly one tuning spec path");
        }

        TuningSession session = TuningSession.Load(args[1]);
        TuningSpec spec = session.Spec;
        stdout.WriteLine("AircraftTuner validate-spec: OK");
        stdout.WriteLine($"  profile: {spec.Profile} ({Profiles.ProfileCatalog.Resolve(spec.Profile).Description})");
        stdout.WriteLine($"  adapter: {spec.Controller.Adapter}");
        stdout.WriteLine($"  schema_version: {spec.SchemaVersion}");
        stdout.WriteLine($"  spec: {spec.SpecPath}");
        stdout.WriteLine($"  airframe_yaml: {spec.Aircraft.AirframeYaml}");
        stdout.WriteLine($"  atmosphere_yaml: {spec.Aircraft.AtmosphereYaml}");
        stdout.WriteLine($"  frozen baseline: {spec.Baseline.Id}");
        stdout.WriteLine($"  airframe YAML SHA-256: {spec.Baseline.AirframeYamlSha256}");
        stdout.WriteLine($"  airframe pack SHA-256: {spec.Baseline.AirframePackSha256}");
        stdout.WriteLine($"  atmosphere pack SHA-256: {spec.Baseline.AtmospherePackSha256}");
        stdout.WriteLine($"  parameters: {spec.Controller.Parameters.Count} ({string.Join(", ", spec.Controller.Parameters.Select(p => p.Id))})");
        stdout.WriteLine($"  scenarios: {spec.Scenarios.Train.Count} train, {spec.Scenarios.Holdout.Count} held-out");
        stdout.WriteLine($"  perturbations: {(spec.Perturbations.Count == 0 ? "none" : string.Join(", ", spec.Perturbations.Select(p => $"{p.Id}={p.Kind}*{p.Multiplier.ToString("R", CultureInfo.InvariantCulture)}")))}");
        stdout.WriteLine($"  gates: {spec.Gates.Rules.Count} hard rules; soft cost terms: {spec.SoftCost.Terms.Count}");
        stdout.WriteLine($"  search: {spec.Search.Method}, budget {spec.Search.MaxEvaluations}, screen {spec.Search.ScreenCandidates}, seed candidates {spec.Search.SeedCandidates.Count}, restarts {spec.Search.Restarts}, seed {spec.Search.Seed}, tolerance {spec.Search.Tolerance.ToString("R", CultureInfo.InvariantCulture)}");
        stdout.WriteLine($"  baseline evaluation: train+corner feasible={session.BaselineEvaluation.TrainFeasible}, holdout passed={session.BaselineEvaluation.HoldoutPassed}, total cost={Format(session.BaselineEvaluation.TotalCost)}");
        if (spec.Baseline.GateWaivers.Count > 0)
        {
            stdout.WriteLine($"  baseline gate waivers: {string.Join(", ", spec.Baseline.GateWaivers)}");
            foreach (GateFailure failure in session.BaselineEvaluation.Failures.Concat(session.BaselineEvaluation.HoldoutFailures))
            {
                stdout.WriteLine($"    waived baseline failure: {failure.RuleId} ({failure.ConditionId}/{failure.ScenarioId}): {failure.Message}");
            }

            stdout.WriteLine("  raw authored assets baked and loaded; frozen hashes matched; default candidate equals authored control; baseline accepted on non-waived gates only (candidates and winner are still gated by every rule)");
        }
        else
        {
            stdout.WriteLine("  raw authored assets baked and loaded; frozen hashes matched; default candidate equals authored control; baseline accepted by all declared gates");
        }

        return 0;
    }

    private static int RunEval(string[] args, TextWriter stdout, TextWriter stderr)
    {
        string? specPath = null;
        var overrides = new Dictionary<string, double>(StringComparer.Ordinal);
        for (int index = 1; index < args.Length; index++)
        {
            string arg = args[index];
            if (arg == "--set")
            {
                if (index + 1 >= args.Length)
                {
                    return UsageError(stderr, "--set expects <parameter_id>=<physical_value>");
                }

                string assignment = args[++index];
                int split = assignment.IndexOf('=', StringComparison.Ordinal);
                if (split <= 0 || split == assignment.Length - 1 ||
                    !double.TryParse(assignment[(split + 1)..], NumberStyles.Float, CultureInfo.InvariantCulture, out double value) || !double.IsFinite(value))
                {
                    return UsageError(stderr, $"--set expects <parameter_id>=<finite physical_value>; got '{assignment}'");
                }

                string id = assignment[..split];
                if (!overrides.TryAdd(id, value))
                {
                    return UsageError(stderr, $"--set repeats parameter '{id}'");
                }
            }
            else if (arg.StartsWith('-'))
            {
                return UsageError(stderr, $"unknown option '{arg}'");
            }
            else if (specPath is not null)
            {
                return UsageError(stderr, "eval expects exactly one tuning spec path");
            }
            else
            {
                specPath = arg;
            }
        }

        if (specPath is null)
        {
            return UsageError(stderr, "eval expects a tuning spec path");
        }

        TuningSession session = TuningSession.Load(specPath);
        TuningSpec spec = session.Spec;
        CandidateEvaluation baseline = overrides.Count == 0
            ? session.BaselineEvaluation
            : session.EvaluatePhysical(overrides, includeHoldout: true, source: "physical");
        stdout.WriteLine($"AircraftTuner eval: {spec.Profile} / {spec.Baseline.Id}{(overrides.Count == 0 ? " (frozen baseline)" : " (physical overrides)")}");
        stdout.WriteLine($"  parameters: {string.Join(", ", spec.Controller.Parameters.Select(p => $"{p.Id}={baseline.Parameters[p.Id].ToString("R", CultureInfo.InvariantCulture)}"))}");
        stdout.WriteLine($"  performance cost: {Format(baseline.PerformanceCost)}; regularization: {Format(baseline.RegularizationCost)}; total: {Format(baseline.TotalCost)}; train feasible: {baseline.TrainFeasible}; holdout passed: {baseline.HoldoutPassed}");
        if (baseline.Asset is null)
        {
            stdout.WriteLine($"  candidate build failed: {baseline.BuildError}");
            return 1;
        }

        if (baseline.FirstFailure is { } firstFailure)
        {
            stdout.WriteLine($"  first train failure: {firstFailure}");
        }

        if (baseline.HoldoutFailures.Count > 0)
        {
            stdout.WriteLine($"  first holdout failure: {baseline.HoldoutFailures[0].RuleId}: {baseline.HoldoutFailures[0].Message}");
        }

        stdout.WriteLine("  scenario,split,condition,passed,key metrics");
        foreach ((string conditionId, string split) in new[] { ("train", "train") }.Concat(spec.Perturbations.Select(p => (CandidateEvaluator.CornerCondition(p.Id), "train"))).Concat(new[] { ("holdout", "holdout") }))
        {
            IReadOnlyList<ScenarioSpec> scenarios = split == "holdout" ? spec.Scenarios.Holdout : spec.Scenarios.Train;
            foreach (ScenarioSpec scenario in scenarios)
            {
                ScenarioEvaluation evaluation = baseline.Find(conditionId, scenario.Id)
                    ?? throw new InvalidOperationException($"baseline missing condition {conditionId}, scenario {scenario.Id}");
                var pieces = new List<string>();
                foreach (string metric in new[]
                         {
                             "load_factor_max", "load_factor_overshoot_ratio", "load_factor_late_zero_crossings", "load_factor_late_amplitude_ratio",
                             "pitch_rate_dps_peak_abs", "pitch_rate_dps_settling_time_s", "pitch_rate_dps_late_zero_crossings", "pitch_rate_dps_late_amplitude_ratio",
                             "roll_rate_dps_peak_abs", "roll_rate_dps_settling_time_s", "roll_rate_dps_late_zero_crossings", "roll_rate_dps_late_amplitude_ratio",
                             "yaw_rate_dps_peak_abs", "yaw_rate_dps_settling_time_s", "yaw_rate_dps_late_zero_crossings", "yaw_rate_dps_late_amplitude_ratio",
                             "sideslip_deg_peak_abs", "sideslip_deg_settling_time_s", "sideslip_deg_late_zero_crossings", "sideslip_deg_late_amplitude_ratio",
                             "alpha_deg_peak_abs",
                             "pitch_reversal_onset_s", "load_factor_step_overshoot_g", "load_factor_step_overshoot_pct",
                             "load_factor_settling_time_from_reversal_s", "pitch_elevator_reversal_count",
                         })
                {
                    if (evaluation.Metrics.TryGetValue(metric, out double value))
                    {
                        pieces.Add($"{metric}={Format(value)}");
                    }
                }

                stdout.WriteLine($"  {scenario.Id},{split},{conditionId},{(evaluation.Passed ? "pass" : "fail")},{string.Join("; ", pieces)}");
                foreach (GateFailure failure in evaluation.Failures)
                {
                    stdout.WriteLine($"    failure: {failure.RuleId}: {failure.Message}");
                }
            }
        }

        return 0;
    }

    private static int RunTune(string[] args, TextWriter stdout, TextWriter stderr)
    {
        string? specPath = null;
        string? outDir = null;
        int? workers = null;
        for (int index = 1; index < args.Length; index++)
        {
            string arg = args[index];
            if (arg == "--out-dir")
            {
                if (index + 1 >= args.Length || outDir is not null)
                {
                    return UsageError(stderr, "--out-dir expects exactly one path");
                }

                outDir = args[++index];
            }
            else if (arg == "--workers")
            {
                if (index + 1 >= args.Length || workers is not null ||
                    !int.TryParse(args[++index], NumberStyles.None, CultureInfo.InvariantCulture, out int parsed) || parsed < 1 || parsed > 32)
                {
                    return UsageError(stderr, "--workers expects one integer in [1, 32]");
                }

                workers = parsed;
            }
            else if (arg.StartsWith("-", StringComparison.Ordinal))
            {
                return UsageError(stderr, $"unknown option '{arg}'");
            }
            else if (specPath is not null)
            {
                return UsageError(stderr, "tune expects exactly one tuning spec path");
            }
            else
            {
                specPath = arg;
            }
        }

        if (specPath is null)
        {
            return UsageError(stderr, "tune expects a tuning spec path");
        }

        TuningSession session = TuningSession.Load(specPath);
        string outputDirectory = OutputGuard.ResolveAndValidate(session.Spec, outDir, Directory.GetCurrentDirectory());
        TuningRunResult run = session.RunTune(workers);
        IReadOnlyDictionary<string, string> files = ReportWriter.Render(run);
        OutputGuard.WriteAll(outputDirectory, files);

        stdout.WriteLine($"AircraftTuner tune: {run.Session.Spec.Profile} / {run.Session.Spec.Baseline.Id}");
        stdout.WriteLine($"  status: {run.Status}");
        stdout.WriteLine($"  evaluations used: {run.Search.EvaluationsUsed} / {run.Search.Budget}");
        if (run.Session.Spec.Baseline.GateWaivers.Count > 0)
        {
            stdout.WriteLine($"  baseline gate waivers (baseline only; candidates and winner are gated by every rule): {string.Join(", ", run.Session.Spec.Baseline.GateWaivers)}");
        }

        stdout.WriteLine($"  winner index: {run.Winner.Index}; train feasible: {run.Winner.TrainFeasible}; holdout passed: {run.Winner.HoldoutPassed}; recommended for separate review: {run.WinnerValidated}");
        stdout.WriteLine($"  costs: performance={Format(run.Winner.PerformanceCost)}, regularization={Format(run.Winner.RegularizationCost)}, total={Format(run.Winner.TotalCost)}");
        foreach (ParameterSpec parameter in run.Session.Spec.Controller.Parameters)
        {
            stdout.WriteLine($"  {parameter.Id}={run.Winner.Parameters[parameter.Id].ToString("R", CultureInfo.InvariantCulture)}");
        }

        stdout.WriteLine($"  bound hits: {(run.Winner.BoundHits.Count == 0 ? "none" : string.Join(", ", run.Winner.BoundHits))}");
        stdout.WriteLine("  no files under configs/ were written; no gain was promoted");
        foreach (string file in ReportWriter.FileNames)
        {
            stdout.WriteLine($"  wrote: {Path.Combine(outputDirectory, file)}");
        }

        return 0;
    }

    private static int RunBakeIdentity(string[] args, TextWriter stdout, TextWriter stderr)
    {
        if (args.Length != 4)
        {
            return UsageError(stderr, "bake-identity expects <airframe_yaml> <atmosphere_yaml> <config_root>");
        }

        (string yaml, string pack, string atmosphere) = BaselineLoader.ComputeIdentity(args[1], args[2], args[3]);
        stdout.WriteLine("airframe_yaml_sha256: " + yaml);
        stdout.WriteLine("airframe_pack_sha256: " + pack);
        stdout.WriteLine("atmosphere_pack_sha256: " + atmosphere);
        return 0;
    }

    private static int UsageError(TextWriter stderr, string message)
    {
        stderr.WriteLine("error: " + message);
        stderr.Write(Usage);
        return 2;
    }

    private static string Format(double value) => double.IsPositiveInfinity(value)
        ? "+inf"
        : double.IsNaN(value)
            ? "n/a"
            : value.ToString("R", CultureInfo.InvariantCulture);
}
