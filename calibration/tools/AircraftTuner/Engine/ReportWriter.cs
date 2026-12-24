using System;
using System.Collections.Generic;
using System.Globalization;
using System.IO;
using System.Linq;
using System.Text;
using System.Text.Json;
using AircraftTuner.Model;
using AircraftTuner.Profiles;

namespace AircraftTuner.Engine;

/// <summary>Renders deterministic Markdown, JSON and CSV reports. No elapsed timings or worker counts are included.</summary>
public static class ReportWriter
{
    public const string ReportFile = "report.md";
    public const string SummaryFile = "summary.json";
    public const string ScenariosFile = "scenarios.csv";
    public const string TrialsFile = "trials.csv";
    public const string SensitivityFile = "sensitivity.csv";

    private static readonly string[] Files = [ReportFile, SummaryFile, ScenariosFile, TrialsFile, SensitivityFile];

    public static IReadOnlyDictionary<string, string> Render(TuningRunResult run)
    {
        var files = new Dictionary<string, string>(StringComparer.Ordinal)
        {
            [ReportFile] = NormalizeNewlines(RenderMarkdown(run)),
            [SummaryFile] = NormalizeNewlines(RenderJson(run)),
            [ScenariosFile] = NormalizeNewlines(RenderScenariosCsv(run)),
            [TrialsFile] = NormalizeNewlines(RenderTrialsCsv(run)),
            [SensitivityFile] = NormalizeNewlines(RenderSensitivityCsv(run)),
        };
        return files;
    }

    public static IReadOnlyList<string> FileNames => Files;

    private static string NormalizeNewlines(string content) => content.Replace("\r\n", "\n", StringComparison.Ordinal).Replace("\r", "\n", StringComparison.Ordinal);

    private static string RenderMarkdown(TuningRunResult run)
    {
        TuningSpec spec = run.Session.Spec;
        SearchOutcome search = run.Search;
        CandidateEvaluation winner = run.Winner;
        var builder = new StringBuilder();
        builder.AppendLine("# Aircraft control-tuning report");
        builder.AppendLine();
        builder.AppendLine("> Offline engineering experiment only. Candidates are built in memory; no file under `configs/` is written and no gain is promoted. Any promotion requires a separate approved objective, reviewed diff and independent review.");
        builder.AppendLine();
        builder.AppendLine("## Specification and frozen baseline");
        builder.AppendLine();
        builder.AppendLine($"- Profile: `{spec.Profile}`");
        builder.AppendLine($"- Spec: `{Path.GetFileName(spec.SpecPath)}` (schema version {spec.SchemaVersion})");
        builder.AppendLine($"- Airframe YAML: `{DisplayPath(spec.Aircraft.AirframeYaml, spec)}`");
        builder.AppendLine($"- Atmosphere YAML: `{DisplayPath(spec.Aircraft.AtmosphereYaml, spec)}`");
        builder.AppendLine($"- Frozen baseline id: `{spec.Baseline.Id}`");
        builder.AppendLine($"- Airframe YAML SHA-256: `{spec.Baseline.AirframeYamlSha256}`");
        builder.AppendLine($"- Airframe pack SHA-256: `{spec.Baseline.AirframePackSha256}`");
        builder.AppendLine($"- Atmosphere pack SHA-256: `{spec.Baseline.AtmospherePackSha256}`");
        builder.AppendLine($"- Controller adapter: `{spec.Controller.Adapter}`");
        builder.AppendLine(string.Create(
            CultureInfo.InvariantCulture,
            $"- Evaluation: `dt_s={spec.Evaluation.DtS:R}`, `late_window_s={spec.Evaluation.LateWindowS:R}`, `settle_band_fraction={spec.Evaluation.SettleBandFraction:R}`, `reversal_settle_band_g={spec.Evaluation.ReversalSettleBandG:R}`"));
        double[] targets = spec.Scenarios.Train.Concat(spec.Scenarios.Holdout)
            .Where(scenario => scenario.TargetLoadFactor.HasValue)
            .Select(scenario => scenario.TargetLoadFactor!.Value)
            .Distinct()
            .OrderBy(value => value)
            .ToArray();
        if (targets.Length > 0)
        {
            builder.AppendLine($"- Loaded rolling-pull target load factor(s): {string.Join(", ", targets.Select(value => "`" + value.ToString("R", CultureInfo.InvariantCulture) + " g`"))}; peak load factor is compared with the declared target through `load_factor_target_attainment_ratio = load_factor_max / target_load_factor`.");
        }

        List<GateFailure> baselineFailures = run.BaselineEvaluation.Failures.Concat(run.BaselineEvaluation.HoldoutFailures).ToList();
        if (spec.Baseline.GateWaivers.Count > 0)
        {
            builder.AppendLine();
            builder.AppendLine("### Baseline gate waivers");
            builder.AppendLine();
            builder.AppendLine("Waivers apply to frozen-baseline validation only. The baseline is evaluated under every rule and its actual failures are recorded below; only the listed rule IDs are waived for the baseline. Every candidate and the winner remain subject to every hard rule, and the winner must be train/corner feasible and hold-out clean.");
            builder.AppendLine();
            builder.AppendLine($"- Declared waived baseline rule IDs: {string.Join(", ", spec.Baseline.GateWaivers.Select(id => "`" + id + "`"))}");
            builder.AppendLine($"- Recorded baseline failures on waived rules: `{baselineFailures.Count}` condition-rule pairs (`{baselineFailures.Count(f => f.ConditionId != "holdout")}` train/corner, `{baselineFailures.Count(f => f.ConditionId == "holdout")}` held-out)");
            builder.AppendLine();
            builder.AppendLine("| Waived rule | Train/corner baseline failures | Held-out baseline failures |");
            builder.AppendLine("| --- | ---: | ---: |");
            foreach (string ruleId in spec.Baseline.GateWaivers)
            {
                int trainCount = baselineFailures.Count(failure => failure.RuleId == ruleId && failure.ConditionId != "holdout");
                int holdoutCount = baselineFailures.Count(failure => failure.RuleId == ruleId && failure.ConditionId == "holdout");
                builder.AppendLine($"| `{ruleId}` | {trainCount.ToString(CultureInfo.InvariantCulture)} | {holdoutCount.ToString(CultureInfo.InvariantCulture)} |");
            }

            builder.AppendLine();
            builder.AppendLine("Per-condition baseline pass/fail is shown in the baseline-versus-winner table below; full failure messages are in `scenarios.csv` and `summary.json`.");
        }

        builder.AppendLine();
        builder.AppendLine("## Parameters");
        builder.AppendLine();
        builder.AppendLine("| Id | Target | Bounds | Default | Winner | Winner unit | At bound | Regularization weight |");
        builder.AppendLine("| --- | --- | --- | --- | --- | --- | --- | --- |");
        foreach (ParameterSpec parameter in spec.Controller.Parameters)
        {
            int index = spec.Controller.Parameters.ToList().IndexOf(parameter);
            double unit = index < winner.Unit.Length ? winner.Unit[index] : double.NaN;
            string atBound = winner.BoundHits.FirstOrDefault(h => h.StartsWith(parameter.Id + ":", StringComparison.Ordinal)) ?? "no";
            builder.AppendLine(string.Create(
                CultureInfo.InvariantCulture,
                $"| `{parameter.Id}` | `{parameter.Target}` | [{parameter.Min:R}, {parameter.Max:R}] {parameter.Scale} | {parameter.Default:R} | {winner.Parameters[parameter.Id]:R} | {unit:R} | {Md(atBound)} | {parameter.RegularizationWeight:R} |"));
        }

        builder.AppendLine();
        builder.AppendLine("## Search");
        builder.AppendLine();
        builder.AppendLine($"- Method: `{search.Method}`");
        builder.AppendLine($"- Seed: `{search.Seed}`");
        builder.AppendLine($"- Fixed evaluation budget: `{search.Budget}` candidate evaluations");
        if (spec.Search.SeedCandidates.Count == 0)
        {
            builder.AppendLine($"- Evaluations used: `{search.EvaluationsUsed}` (`{search.ScreenCount}` low-discrepancy screening + `{search.OptimizerEvaluations}` shared-optimizer calls)");
        }
        else
        {
            int seedCount = spec.Search.SeedCandidates.Count;
            int haltonCount = Math.Max(0, search.ScreenCount - 1 - seedCount);
            string expandedNote = search.ScreenCount > spec.Search.ScreenCandidates
                ? $", expanded from configured {spec.Search.ScreenCandidates}"
                : string.Empty;
            string haltonPart = haltonCount > 0 ? $" + {haltonCount} Halton" : ", 0 Halton";
            builder.AppendLine($"- Evaluations used: `{search.EvaluationsUsed}` (`{search.ScreenCount}` screening [1 baseline + {seedCount} seed(s){haltonPart}{expandedNote}] + `{search.OptimizerEvaluations}` shared-optimizer calls)");
            string seeds = string.Join("; ", spec.Search.SeedCandidates.Select((seed, index) =>
                "seed " + (index + 1).ToString(CultureInfo.InvariantCulture) + ": " + string.Join(", ", seed.OrderBy(pair => pair.Key, StringComparer.Ordinal).Select(pair => pair.Key + "=" + pair.Value.ToString("R", CultureInfo.InvariantCulture)))));
            string fillNote = haltonCount > 0
                ? "evaluated after the baseline and before Halton fill"
                : "evaluated after the baseline; no Halton fill needed";
            builder.AppendLine($"- Declared screening seeds ({fillNote}): `{seedCount}` — {Md(seeds)}");
        }

        builder.AppendLine($"- Restarts run: `{search.RestartsRun}`");
        builder.AppendLine($"- Tolerance: `{search.Tolerance:R}`");
        if (spec.Search.SeedCandidates.Count == 0)
        {
            builder.AppendLine("- Screening candidates are ordered baseline first, then deterministic Halton points. Parallel candidate evaluation assigns results by candidate index; ties keep the lower index.");
        }
        else if (search.ScreenCount > 1 + spec.Search.SeedCandidates.Count)
        {
            builder.AppendLine("- Screening candidates are ordered baseline first, then declared seed candidates, then deterministic Halton points. Parallel candidate evaluation assigns results by candidate index; ties keep the lower index.");
        }
        else
        {
            builder.AppendLine("- Screening candidates are ordered baseline first, then declared seed candidates (no Halton fill points were needed). Parallel candidate evaluation assigns results by candidate index; ties keep the lower index.");
        }
        builder.AppendLine("- Infeasible candidates have objective `+inf`; regularization is `sum(weight * (unit - default_unit)^2)` and is added only to train nominal soft cost.");
        builder.AppendLine();
        builder.AppendLine("## Winner and validation");
        builder.AppendLine();
        builder.AppendLine($"- Best train-feasible candidate index: `{winner.Index}` ({winner.Source})");
        builder.AppendLine($"- Train performance cost: `{FormatCost(winner.PerformanceCost)}`");
        builder.AppendLine($"- Regularization cost: `{FormatCost(winner.RegularizationCost)}`");
        builder.AppendLine($"- Total objective: `{FormatCost(winner.TotalCost)}`");
        builder.AppendLine($"- Train + configured-corner feasibility: `{(winner.TrainFeasible ? "pass" : "fail")}`");
        builder.AppendLine($"- Held-out validation: `{(winner.HoldoutEvaluated ? (winner.HoldoutPassed ? "pass" : "fail") : "not evaluated")}`");
        builder.AppendLine($"- Recommended for separate human review: `{(run.WinnerValidated ? "yes" : "no")}`");
        builder.AppendLine($"- Status: `{run.Status}`");
        builder.AppendLine("- Held-out cases are evaluated only after the train winner is fixed; they never change ranking, cost or feasibility. A winner that fails held-out validation is reported as not validated.");
        if (winner.Failures.Count > 0)
        {
            builder.AppendLine($"- First train failure: `{Md(winner.Failures[0].RuleId)}` — {Md(winner.Failures[0].Message)}");
        }

        if (winner.HoldoutFailures.Count > 0)
        {
            builder.AppendLine($"- First held-out failure: `{Md(winner.HoldoutFailures[0].RuleId)}` — {Md(winner.HoldoutFailures[0].Message)}");
        }

        builder.AppendLine();
        builder.AppendLine("## Soft cost terms");
        builder.AppendLine();
        builder.AppendLine("| Metric | Protocols | Target | Scale | Weight |");
        builder.AppendLine("| --- | --- | --- | --- | --- |");
        foreach (CostTermSpec term in spec.SoftCost.Terms)
        {
            string protocols = term.Protocols.Count == 0 ? "all" : string.Join(", ", term.Protocols.Select(ProtocolNames.ToSpecName));
            builder.AppendLine(string.Create(CultureInfo.InvariantCulture, $"| `{term.Metric}` | {protocols} | {term.Target:R} | {term.Scale:R} | {term.Weight:R} |"));
        }

        builder.AppendLine();
        builder.AppendLine("## Declared hard gates");
        builder.AppendLine();
        builder.AppendLine("| Rule | Category | Metric | Protocols | Limits |");
        builder.AppendLine("| --- | --- | --- | --- | --- |");
        foreach (GateRuleSpec rule in spec.Gates.Rules)
        {
            string protocols = rule.Protocols.Count == 0 ? "all" : string.Join(", ", rule.Protocols.Select(ProtocolNames.ToSpecName));
            var limits = new List<string>();
            AddLimits(limits, rule.Min, rule.Max, rule.BaselineMaxRegressionFraction, rule.BaselineMinRetentionFraction);
            foreach (GateCornerOverride cornerOverride in rule.CornerOverrides)
            {
                var overrideLimits = new List<string>();
                AddLimits(
                    overrideLimits,
                    cornerOverride.Min,
                    cornerOverride.Max,
                    cornerOverride.BaselineMaxRegressionFraction,
                    cornerOverride.BaselineMinRetentionFraction);
                limits.Add(string.Create(
                    CultureInfo.InvariantCulture,
                    $"corner override `{cornerOverride.ScenarioId}` @ `{cornerOverride.PerturbationId}`: {string.Join(", ", overrideLimits)}"));
            }

            builder.AppendLine($"| `{rule.Id}` | {rule.Category.ToString().ToLowerInvariant()} | `{rule.Metric}` | {protocols} | {Md(string.Join("; ", limits))} |");
        }

        builder.AppendLine();
        builder.AppendLine("Validity is checked before category rules in lexicographic order: finite/unflagged state, then envelope, handling and non-regression rules. Any failure makes the candidate infeasible; soft cost cannot compensate.");
        builder.AppendLine(string.Create(
            CultureInfo.InvariantCulture,
            $"Pitch-reversal evaluation: `pitch_reversal_onset_s` is the `from_s` of the first nonzero-pitch stick segment whose pitch sign differs from the preceding nonzero-pitch segment. The shaped target uses the FBW load-factor soft ceiling/floor; `load_factor_step_overshoot_g` and `load_factor_step_overshoot_pct` compare the post-onset load-factor peak in the commanded direction with that target relative to the shaped step from the last pre-onset sample. `load_factor_settling_time_from_reversal_s` is measured from onset into an absolute `+/-{spec.Evaluation.ReversalSettleBandG:R} g` band around the final shaped target (a trace that ends outside gives duration - onset), and `pitch_elevator_reversal_count` counts whole-trace normalized pitch-surface sign changes outside a 0.01 deadband. These metrics are neutral `0` outside applicable FBW `pitch_reversal` cases, including scripts whose nonzero pitch never changes sign."));
        builder.AppendLine();
        builder.AppendLine("## Baseline versus winner by scenario");
        builder.AppendLine();
        builder.AppendLine("| Condition | Split | Scenario | Protocol | Baseline gates | Winner gates | Winner key metrics |");
        builder.AppendLine("| --- | --- | --- | --- | --- | --- | --- |");
        foreach ((string conditionId, string split, string perturbation) in Conditions(spec))
        {
            IReadOnlyList<ScenarioSpec> scenarios = split == "holdout" ? spec.Scenarios.Holdout : spec.Scenarios.Train;
            foreach (ScenarioSpec scenario in scenarios)
            {
                ScenarioEvaluation baselineScenario = run.BaselineEvaluation.Find(conditionId, scenario.Id)
                    ?? throw new InvalidOperationException($"baseline missing {conditionId}/{scenario.Id}");
                ScenarioEvaluation winnerScenario = winner.Find(conditionId, scenario.Id)
                    ?? throw new InvalidOperationException($"winner missing {conditionId}/{scenario.Id}");
                string keyMetrics = string.Join(", ", KeyMetrics(scenario.Protocol).Select(metric =>
                    $"{metric}={FormatMetric(winnerScenario.Metrics.TryGetValue(metric, out double value) ? value : double.NaN)}"));
                builder.AppendLine(string.Create(
                    CultureInfo.InvariantCulture,
                    $"| {Md(conditionId)} | {split} | `{scenario.Id}` | {ProtocolNames.ToSpecName(scenario.Protocol)} | {(baselineScenario.Passed ? "pass" : "fail")} | {(winnerScenario.Passed ? "pass" : "fail")} | {Md(keyMetrics)} |"));
            }
        }

        builder.AppendLine();
        builder.AppendLine("Full per-scenario metrics, pass/fail and failures are in `scenarios.csv` and `summary.json`. Perturbed corners (`train@<id>`) use the profile-declared test-side plant multipliers; their metrics are gate evidence, not MIL or structural claims.");
        builder.AppendLine();
        builder.AppendLine("## Top train-feasible candidates");
        builder.AppendLine();
        builder.AppendLine("| Index | Source | Total | Performance | Regularization | Train feasible | Holdout passed | Bound hits | Parameter values |");
        builder.AppendLine("| --- | --- | --- | --- | --- | --- | --- | --- | --- |");
        foreach (CandidateEvaluation candidate in run.TopCandidates)
        {
            string parameters = string.Join(", ", spec.Controller.Parameters.Select(p => $"{p.Id}={candidate.Parameters[p.Id].ToString("R", CultureInfo.InvariantCulture)}"));
            string holdout = candidate.HoldoutEvaluated ? (candidate.HoldoutPassed ? "pass" : "fail") : "not evaluated";
            builder.AppendLine($"| {candidate.Index} | {candidate.Source} | {FormatCost(candidate.TotalCost)} | {FormatCost(candidate.PerformanceCost)} | {FormatCost(candidate.RegularizationCost)} | {(candidate.TrainFeasible ? "yes" : "no")} | {holdout} | {Md(string.Join(", ", candidate.BoundHits))} | {Md(parameters)} |");
        }

        builder.AppendLine();
        builder.AppendLine("## Sensitivity (one-at-a-time around frozen baseline)");
        builder.AppendLine();
        builder.AppendLine("| Parameter | Direction | Physical value | Train feasible | Performance | Regularization | Total | Delta total | First failure |");
        builder.AppendLine("| --- | --- | --- | --- | --- | --- | --- | --- | --- |");
        foreach (SensitivityResult term in run.Sensitivity)
        {
            builder.AppendLine(string.Create(
                CultureInfo.InvariantCulture,
                $"| `{term.ParameterId}` | {term.Direction} | {term.PhysicalValue:R} | {(term.TrainFeasible ? "yes" : "no")} | {FormatCost(term.PerformanceCost)} | {FormatCost(term.RegularizationCost)} | {FormatCost(term.TotalCost)} | {(double.IsFinite(term.DeltaTotalCost) ? term.DeltaTotalCost.ToString("+0.######;-0.######;0", CultureInfo.InvariantCulture) : "n/a")} | {Md(term.FirstFailure ?? "none")} |"));
        }

        builder.AppendLine();
        builder.AppendLine("## Worst cases and hard-gate rejections");
        builder.AppendLine();
        builder.AppendLine("| Index | Source | Train feasible | Performance cost | First failure |");
        builder.AppendLine("| --- | --- | --- | --- | --- |");
        foreach (CandidateEvaluation candidate in run.WorstCases)
        {
            builder.AppendLine($"| {candidate.Index} | {candidate.Source} | {(candidate.TrainFeasible ? "yes" : "no")} | {FormatCost(candidate.PerformanceCost)} | {Md(candidate.FirstFailure ?? "none")} |");
        }

        builder.AppendLine();
        builder.AppendLine("## Hard-gate failure counts across search and sensitivity evaluations");
        builder.AppendLine();
        builder.AppendLine("| Rule | Failures |");
        builder.AppendLine("| --- | --- |");
        foreach ((string rule, int count) in FailureCounts(run))
        {
            builder.AppendLine($"| `{rule}` | {count.ToString(CultureInfo.InvariantCulture)} |");
        }

        builder.AppendLine();
        builder.AppendLine("## Held-out validation detail");
        builder.AppendLine();
        builder.AppendLine("| Candidate | Scenario | Passed | Failures |");
        builder.AppendLine("| --- | --- | --- | --- |");
        foreach (CandidateEvaluation candidate in run.TopCandidates)
        {
            foreach (ScenarioSpec scenario in spec.Scenarios.Holdout)
            {
                ScenarioEvaluation? evaluation = candidate.Find("holdout", scenario.Id);
                if (evaluation is null)
                {
                    continue;
                }

                string failures = evaluation.Failures.Count == 0 ? "none" : string.Join("; ", evaluation.Failures.Select(f => f.RuleId + ": " + f.Message));
                builder.AppendLine($"| {candidate.Index} | `{scenario.Id}` | {(evaluation.Passed ? "pass" : "fail")} | {Md(failures)} |");
            }
        }

        builder.AppendLine();
        builder.AppendLine("## Scope, limits and promotion boundary");
        builder.AppendLine();
        builder.AppendLine("- Thresholds are test-side engineering limits declared by the strict spec; they are not universal MIL-STD, structural-clearance, gain/phase-margin, store or CG claims.");
        builder.AppendLine($"- {FormatPerturbationBoilerplate(spec.Profile)}");
        builder.AppendLine("- Energy / specific excess power metrics are diagnostics only and never enter gates or soft cost.");
        builder.AppendLine("- No candidate is written into `configs/`; no self-tuning, runtime feedback or SimCore change is introduced. Promotion requires a separate approved objective, reviewed config diff and independent project-bound review.");
        builder.AppendLine("- Only deterministic report content is written. Wall-clock timings and worker counts are never written, so repeated runs and different worker counts produce bit-identical files.");
        builder.AppendLine();
        builder.AppendLine("## Files");
        builder.AppendLine();
        foreach (string file in Files)
        {
            builder.AppendLine($"- `{file}`");
        }

        return builder.ToString();
    }

    private static string RenderJson(TuningRunResult run)
    {
        TuningSpec spec = run.Session.Spec;
        SearchOutcome search = run.Search;
        var document = new Dictionary<string, object?>(StringComparer.Ordinal)
        {
            ["schema_version"] = spec.SchemaVersion,
            ["tool"] = "AircraftTuner",
            ["profile"] = spec.Profile,
            ["spec"] = Path.GetFileName(spec.SpecPath),
            ["adapter"] = spec.Controller.Adapter,
            ["promotion_performed"] = false,
            ["status"] = run.Status,
            ["baseline"] = new Dictionary<string, object?>
            {
                ["id"] = spec.Baseline.Id,
                ["airframe_yaml"] = DisplayPath(spec.Aircraft.AirframeYaml, spec),
                ["atmosphere_yaml"] = DisplayPath(spec.Aircraft.AtmosphereYaml, spec),
                ["airframe_yaml_sha256"] = spec.Baseline.AirframeYamlSha256,
                ["airframe_pack_sha256"] = spec.Baseline.AirframePackSha256,
                ["atmosphere_pack_sha256"] = spec.Baseline.AtmospherePackSha256,
                ["gate_waivers"] = spec.Baseline.GateWaivers.ToArray(),
                ["known_residual_failures"] = run.BaselineEvaluation.Failures.Concat(run.BaselineEvaluation.HoldoutFailures).Select(failure => new Dictionary<string, object?>
                {
                    ["rule"] = failure.RuleId,
                    ["category"] = failure.Category.ToString(),
                    ["condition"] = failure.ConditionId,
                    ["scenario"] = failure.ScenarioId,
                    ["message"] = failure.Message,
                    ["waived_for_baseline"] = spec.Baseline.GateWaivers.Contains(failure.RuleId, StringComparer.Ordinal),
                }).ToArray(),
            },
            ["evaluation"] = new Dictionary<string, object?>
            {
                ["dt_s"] = spec.Evaluation.DtS,
                ["late_window_s"] = spec.Evaluation.LateWindowS,
                ["settle_band_fraction"] = spec.Evaluation.SettleBandFraction,
                ["reversal_settle_band_g"] = spec.Evaluation.ReversalSettleBandG,
                ["train_cases"] = spec.Scenarios.Train.Count,
                ["holdout_cases"] = spec.Scenarios.Holdout.Count,
                ["perturbation_corners"] = spec.Perturbations.Select(p => new Dictionary<string, object?>
                {
                    ["id"] = p.Id,
                    ["kind"] = p.Kind,
                    ["multiplier"] = p.Multiplier,
                }).ToArray(),
            },
            ["search"] = new Dictionary<string, object?>
            {
                ["method"] = search.Method,
                ["seed"] = search.Seed,
                ["budget"] = search.Budget,
                ["evaluations_used"] = search.EvaluationsUsed,
                ["screen_candidates"] = search.ScreenCount,
                ["optimizer_evaluations"] = search.OptimizerEvaluations,
                ["restarts_run"] = search.RestartsRun,
                ["tolerance"] = search.Tolerance,
                ["screen_candidates_configured"] = spec.Search.ScreenCandidates,
                ["seed_candidates"] = spec.Search.SeedCandidates.Select(seed => seed.OrderBy(pair => pair.Key, StringComparer.Ordinal).ToDictionary(pair => pair.Key, pair => pair.Value, StringComparer.Ordinal)).ToArray(),
            },
            ["baseline_evaluation"] = CandidateJson(spec, run.BaselineEvaluation, includeConditions: false),
            ["winner"] = CandidateJson(spec, run.Winner, includeConditions: false),
            ["winner_validated"] = run.WinnerValidated,
            ["top_candidates"] = run.TopCandidates.Select(c => CandidateJson(spec, c, includeConditions: false)).ToArray(),
            ["sensitivity"] = run.Sensitivity.Select(term => new Dictionary<string, object?>
            {
                ["parameter"] = term.ParameterId,
                ["direction"] = term.Direction,
                ["unit_value"] = term.UnitValue,
                ["physical_value"] = term.PhysicalValue,
                ["performance_cost"] = Finite(term.PerformanceCost),
                ["regularization_cost"] = Finite(term.RegularizationCost),
                ["total_cost"] = Finite(term.TotalCost),
                ["delta_total_cost"] = Finite(term.DeltaTotalCost),
                ["train_feasible"] = term.TrainFeasible,
                ["first_failure"] = term.FirstFailure,
            }).ToArray(),
            ["worst_cases"] = run.WorstCases.Select(c => CandidateJson(spec, c, includeConditions: false)).ToArray(),
            ["gate_failure_counts"] = FailureCounts(run).ToDictionary(pair => pair.Rule, pair => pair.Count, StringComparer.Ordinal),
            ["scenario_results"] = ScenarioResultJson(run),
        };
        return JsonSerializer.Serialize(document, new JsonSerializerOptions { WriteIndented = true }) + "\n";
    }

    private static Dictionary<string, object?> CandidateJson(TuningSpec spec, CandidateEvaluation candidate, bool includeConditions)
    {
        _ = includeConditions;
        var result = new Dictionary<string, object?>
        {
            ["index"] = candidate.Index,
            ["source"] = candidate.Source,
            ["train_feasible"] = candidate.TrainFeasible,
            ["performance_cost"] = Finite(candidate.PerformanceCost),
            ["regularization_cost"] = Finite(candidate.RegularizationCost),
            ["total_cost"] = Finite(candidate.TotalCost),
            ["objective"] = Finite(candidate.ObjectiveValue),
            ["holdout_evaluated"] = candidate.HoldoutEvaluated,
            ["holdout_passed"] = candidate.HoldoutEvaluated ? candidate.HoldoutPassed : null,
            ["accepted_for_review"] = candidate.Accepted,
            ["build_error"] = candidate.BuildError,
            ["bound_hits"] = candidate.BoundHits,
            ["parameters"] = spec.Controller.Parameters.Select((p, index) => new Dictionary<string, object?>
            {
                ["id"] = p.Id,
                ["target"] = p.Target,
                ["value"] = candidate.Parameters.TryGetValue(p.Id, out double value) ? value : p.Default,
                ["unit"] = index < candidate.Unit.Length && double.IsFinite(candidate.Unit[index]) ? candidate.Unit[index] : null,
            }).ToArray(),
            ["failures"] = candidate.Failures.Select(FailureJson).ToArray(),
            ["holdout_failures"] = candidate.HoldoutFailures.Select(FailureJson).ToArray(),
        };
        return result;
    }

    private static Dictionary<string, object?> FailureJson(GateFailure failure) => new()
    {
        ["rule"] = failure.RuleId,
        ["category"] = failure.Category.ToString().ToLowerInvariant(),
        ["condition"] = failure.ConditionId,
        ["scenario"] = failure.ScenarioId,
        ["message"] = failure.Message,
    };

    private static object[] ScenarioResultJson(TuningRunResult run)
    {
        TuningSpec spec = run.Session.Spec;
        var rows = new List<object>();
        foreach ((string label, CandidateEvaluation candidate) in new[] { ("baseline", run.BaselineEvaluation), ("winner", run.Winner) })
        {
            foreach ((string conditionId, string split, string perturbation) in Conditions(spec))
            {
                IReadOnlyList<ScenarioSpec> scenarios = split == "holdout" ? spec.Scenarios.Holdout : spec.Scenarios.Train;
                foreach (ScenarioSpec scenario in scenarios)
                {
                    ScenarioEvaluation? evaluation = candidate.Find(conditionId, scenario.Id);
                    if (evaluation is null)
                    {
                        continue;
                    }

                    rows.Add(new Dictionary<string, object?>
                    {
                        ["candidate"] = label,
                        ["candidate_index"] = candidate.Index,
                        ["split"] = split,
                        ["condition"] = conditionId,
                        ["perturbation"] = perturbation,
                        ["scenario"] = scenario.Id,
                        ["protocol"] = ProtocolNames.ToSpecName(scenario.Protocol),
                        ["seed"] = scenario.Seed,
                        ["target_load_factor"] = scenario.TargetLoadFactor,
                        ["passed"] = evaluation.Passed,
                        ["aero_flags"] = evaluation.AeroFlags,
                        ["error"] = evaluation.Error,
                        ["failures"] = evaluation.Failures.Select(FailureJson).ToArray(),
                        ["metrics"] = evaluation.Metrics.OrderBy(pair => pair.Key, StringComparer.Ordinal).ToDictionary(pair => pair.Key, pair => Finite(pair.Value), StringComparer.Ordinal),
                    });
                }
            }
        }

        return rows.ToArray();
    }

    private static string RenderScenariosCsv(TuningRunResult run)
    {
        TuningSpec spec = run.Session.Spec;
        var header = new List<string>
        {
            "candidate", "candidate_index", "split", "condition", "perturbation", "scenario_id", "protocol", "trim",
            "altitude_m", "mach", "seed", "target_load_factor", "passed", "aero_flags", "failure_count", "failures",
        };
        header.AddRange(MetricCatalog.All);
        var builder = new StringBuilder();
        builder.AppendLine(string.Join(",", header));
        foreach ((string label, CandidateEvaluation candidate) in new[] { ("baseline", run.BaselineEvaluation), ("winner", run.Winner) })
        {
            foreach ((string conditionId, string split, string perturbation) in Conditions(spec))
            {
                IReadOnlyList<ScenarioSpec> scenarios = split == "holdout" ? spec.Scenarios.Holdout : spec.Scenarios.Train;
                foreach (ScenarioSpec scenario in scenarios)
                {
                    ScenarioEvaluation? evaluation = candidate.Find(conditionId, scenario.Id);
                    if (evaluation is null)
                    {
                        continue;
                    }

                    var row = new List<string>
                    {
                        Csv(label),
                        candidate.Index.ToString(CultureInfo.InvariantCulture),
                        Csv(split),
                        Csv(conditionId),
                        Csv(perturbation),
                        Csv(scenario.Id),
                        Csv(ProtocolNames.ToSpecName(scenario.Protocol)),
                        Csv(scenario.Trim.ToString().ToLowerInvariant()),
                        FormatMetric(scenario.AltitudeM),
                        FormatMetric(scenario.Mach),
                        scenario.Seed.ToString(CultureInfo.InvariantCulture),
                        scenario.TargetLoadFactor.HasValue ? FormatMetric(scenario.TargetLoadFactor.Value) : string.Empty,
                        evaluation.Passed ? "true" : "false",
                        Csv(evaluation.AeroFlags),
                        evaluation.Failures.Count.ToString(CultureInfo.InvariantCulture),
                        Csv(string.Join("; ", evaluation.Failures.Select(f => f.RuleId + ": " + f.Message))),
                    };
                    foreach (string metric in MetricCatalog.All)
                    {
                        row.Add(evaluation.Metrics.TryGetValue(metric, out double value) && double.IsFinite(value) ? FormatMetric(value) : string.Empty);
                    }

                    builder.AppendLine(string.Join(",", row));
                }
            }
        }

        return builder.ToString();
    }

    private static string RenderTrialsCsv(TuningRunResult run)
    {
        TuningSpec spec = run.Session.Spec;
        var header = new List<string>
        {
            "index", "source", "train_feasible", "performance_cost", "regularization_cost", "total_cost", "objective", "failure_count", "first_failure", "bound_hits",
        };
        foreach (ParameterSpec parameter in spec.Controller.Parameters)
        {
            header.Add("unit_" + parameter.Id);
            header.Add("value_" + parameter.Id);
        }

        var builder = new StringBuilder();
        builder.AppendLine(string.Join(",", header));
        foreach (CandidateEvaluation candidate in run.Search.Trials.OrderBy(c => c.Index))
        {
            var row = new List<string>
            {
                candidate.Index.ToString(CultureInfo.InvariantCulture),
                Csv(candidate.Source),
                candidate.TrainFeasible ? "true" : "false",
                FormatCost(candidate.PerformanceCost),
                FormatCost(candidate.RegularizationCost),
                FormatCost(candidate.TotalCost),
                FormatCost(candidate.ObjectiveValue),
                candidate.Failures.Count.ToString(CultureInfo.InvariantCulture),
                Csv(candidate.FirstFailure ?? string.Empty),
                Csv(string.Join(";", candidate.BoundHits)),
            };
            for (int index = 0; index < spec.Controller.Parameters.Count; index++)
            {
                ParameterSpec parameter = spec.Controller.Parameters[index];
                row.Add(index < candidate.Unit.Length ? FormatMetric(candidate.Unit[index]) : string.Empty);
                row.Add(candidate.Parameters.TryGetValue(parameter.Id, out double value) ? FormatMetric(value) : string.Empty);
            }

            builder.AppendLine(string.Join(",", row));
        }

        return builder.ToString();
    }

    private static string RenderSensitivityCsv(TuningRunResult run)
    {
        var builder = new StringBuilder();
        builder.AppendLine("parameter,direction,unit_value,physical_value,train_feasible,performance_cost,regularization_cost,total_cost,delta_total_cost,first_failure");
        foreach (SensitivityResult term in run.Sensitivity)
        {
            builder.AppendLine(string.Join(",", new[]
            {
                Csv(term.ParameterId),
                Csv(term.Direction),
                FormatMetric(term.UnitValue),
                FormatMetric(term.PhysicalValue),
                term.TrainFeasible ? "true" : "false",
                FormatCost(term.PerformanceCost),
                FormatCost(term.RegularizationCost),
                FormatCost(term.TotalCost),
                double.IsFinite(term.DeltaTotalCost) ? FormatMetric(term.DeltaTotalCost) : string.Empty,
                Csv(term.FirstFailure ?? string.Empty),
            }));
        }

        return builder.ToString();
    }

    private static IEnumerable<(string ConditionId, string Split, string Perturbation)> Conditions(TuningSpec spec)
    {
        yield return ("train", "train", "nominal");
        foreach (PerturbationSpec perturbation in spec.Perturbations)
        {
            yield return (CandidateEvaluator.CornerCondition(perturbation.Id), "train", perturbation.Id);
        }

        yield return ("holdout", "holdout", "nominal");
    }

    private static (string Rule, int Count)[] FailureCounts(TuningRunResult run)
    {
        var counts = new SortedDictionary<string, int>(StringComparer.Ordinal);
        foreach (CandidateEvaluation candidate in run.Search.Trials.Concat(run.Sensitivity.Select(s => s.Evaluation)))
        {
            foreach (GateFailure failure in candidate.Failures)
            {
                counts[failure.RuleId] = counts.GetValueOrDefault(failure.RuleId) + 1;
            }
        }

        return counts.Select(pair => (pair.Key, pair.Value)).ToArray();

    }

    private static IReadOnlyList<string> KeyMetrics(ScenarioProtocol protocol) => protocol switch
    {
        ScenarioProtocol.PitchPull =>
            ["load_factor_max", "load_factor_overshoot_ratio", "pitch_rate_dps_peak_abs", "pitch_rate_dps_settling_time_s", "pitch_rate_dps_late_zero_crossings", "load_factor_late_amplitude_ratio"],
        ScenarioProtocol.PitchReversal =>
            ["load_factor_max", "pitch_reversal_onset_s", "load_factor_step_overshoot_g", "load_factor_step_overshoot_pct", "load_factor_settling_time_from_reversal_s", "pitch_elevator_reversal_count", "pitch_rate_dps_peak_abs", "pitch_rate_dps_settling_time_s", "pitch_rate_dps_late_zero_crossings", "load_factor_late_amplitude_ratio"],
        ScenarioProtocol.RollPulse =>
            ["roll_rate_dps_peak_abs", "roll_rate_dps_settling_time_s", "roll_rate_dps_late_amplitude_ratio", "sideslip_deg_peak_abs", "yaw_rate_dps_peak_abs"],
        ScenarioProtocol.YawDoublet =>
            ["sideslip_deg_peak_abs", "sideslip_deg_settling_time_s", "yaw_rate_dps_peak_abs", "yaw_rate_dps_late_amplitude_ratio", "roll_rate_dps_peak_abs"],
        ScenarioProtocol.OppositeStickReversal =>
            ["roll_rate_dps_peak_abs", "roll_rate_dps_settling_time_s", "roll_rate_dps_late_amplitude_ratio", "sideslip_deg_peak_abs", "yaw_rate_dps_peak_abs"],
        ScenarioProtocol.LoadedRollingPull =>
            ["load_factor_max", "load_factor_target_attainment_ratio", "roll_rate_dps_peak_abs", "alpha_deg_peak_abs", "sideslip_deg_peak_abs", "pitch_rate_dps_settling_time_s"],
        _ => ["state_finite", "aero_flags_none"],
    };

    private static string DisplayPath(string absolutePath, TuningSpec spec)
    {
        string? root = FindRepositoryRoot(Path.GetDirectoryName(spec.SpecPath)) ?? FindRepositoryRoot(Directory.GetCurrentDirectory());
        if (root is not null)
        {
            string relative = Path.GetRelativePath(root, absolutePath);
            if (!relative.StartsWith("..", StringComparison.Ordinal) && !Path.IsPathRooted(relative))
            {
                return relative.Replace('\\', '/');
            }
        }

        return Path.GetFileName(absolutePath);
    }

    private static string? FindRepositoryRoot(string? start)
    {
        string? current = start;
        while (!string.IsNullOrEmpty(current))
        {
            if (File.Exists(Path.Combine(current, "Skydwell.sln")))
            {
                return current;
            }

            current = Directory.GetParent(current)?.FullName;
        }

        return null;
    }

    private static double? Finite(double value) => double.IsFinite(value) ? value : null;

    private static string FormatCost(double value) => double.IsPositiveInfinity(value) ? "+inf" : double.IsNaN(value) ? "n/a" : value.ToString("R", CultureInfo.InvariantCulture);

    private static string FormatMetric(double value) => double.IsFinite(value) ? MetricCatalog.Format(value) : "n/a";

    private static void AddLimits(
        List<string> limits,
        double? min,
        double? max,
        double? maxRegression,
        double? minRetention)
    {
        if (min.HasValue)
        {
            limits.Add("min " + min.Value.ToString("R", CultureInfo.InvariantCulture));
        }

        if (max.HasValue)
        {
            limits.Add("max " + max.Value.ToString("R", CultureInfo.InvariantCulture));
        }

        if (maxRegression.HasValue)
        {
            limits.Add("baseline max regression " + maxRegression.Value.ToString("R", CultureInfo.InvariantCulture));
        }

        if (minRetention.HasValue)
        {
            limits.Add("baseline min retention " + minRetention.Value.ToString("R", CultureInfo.InvariantCulture));
        }
    }

    private static string Csv(string value)
    {
        if (value.IndexOfAny([',', '"', '\n', '\r']) < 0)
        {
            return value;
        }

        return "\"" + value.Replace("\"", "\"\"", StringComparison.Ordinal) + "\"";
    }

    private static string FormatPerturbationBoilerplate(string profileId)
    {
        IReadOnlyDictionary<string, string>? supported = null;
        try
        {
            supported = ProfileCatalog.Resolve(profileId).SupportedPerturbations;
        }
        catch (TuningSpecException)
        {
            supported = null;
        }

        var parts = new List<string>
        {
            "Supported perturbations are first-class schema inputs and are evaluated as hard gates only when configured.",
        };
        if (supported is null || supported.ContainsKey("actuator_slew_scale"))
        {
            parts.Add("`actuator_slew_scale` perturbs the three existing actuator slew fields.");
        }

        if (supported is not null && supported.ContainsKey("mass_scale"))
        {
            parts.Add("`mass_scale` perturbs `mass_kg` alone as ballast at the reference CG.");
        }

        if (supported is not null && supported.ContainsKey("elevator_control_power_scale"))
        {
            parts.Add("`elevator_control_power_scale` scales only single-control-axis elevator aerodynamic increments (`T0 + k * (T - T0)`).");
        }

        if (supported is not null && supported.ContainsKey("aileron_control_power_scale"))
        {
            parts.Add("`aileron_control_power_scale` scales only single-control-axis aileron aerodynamic increments (`T0 + k * (T - T0)`).");
        }

        parts.Add("CG shift, store changes, delay and other unsupported perturbations are not claimed or simulated.");
        return string.Join(" ", parts);
    }

    private static string Md(string value) => value.Replace("|", "\\|", StringComparison.Ordinal).Replace("\r", " ", StringComparison.Ordinal).Replace("\n", " ", StringComparison.Ordinal);
}
