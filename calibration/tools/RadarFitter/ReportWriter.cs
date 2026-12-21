using System;
using System.Collections.Generic;
using System.Globalization;
using System.IO;
using System.Text;
using System.Text.Json;
using System.Text.Json.Serialization;
using Calibration.Optimization;

namespace RadarFitter;

/// <summary>A structured warning emitted by validation, evaluation or fitting.</summary>
public sealed record ReportWarning(
    [property: JsonPropertyName("code")] string Code,
    [property: JsonPropertyName("message")] string Message);

/// <summary>One row of the fitted-parameter table.</summary>
public sealed class ParameterReportRow
{
    [JsonPropertyName("path")]
    public required string Path { get; init; }

    [JsonPropertyName("scale")]
    public required string Scale { get; init; }

    [JsonPropertyName("min")]
    public required double Min { get; init; }

    [JsonPropertyName("max")]
    public required double Max { get; init; }

    [JsonPropertyName("initial")]
    public required double Initial { get; init; }

    [JsonPropertyName("fitted")]
    public double? Fitted { get; init; }

    [JsonPropertyName("at_bound")]
    public bool? AtBound { get; init; }

    [JsonPropertyName("bound_side")]
    public string? BoundSide { get; init; }
}

/// <summary>One row of the anchor-fit table, including both initial and fitted simulations.</summary>
public sealed class AnchorReportRow
{
    [JsonPropertyName("id")]
    public required string Id { get; init; }

    [JsonPropertyName("kind")]
    public required string Kind { get; init; }

    [JsonPropertyName("radar_mode")]
    public required string RadarMode { get; init; }

    [JsonPropertyName("prf_regime")]
    public string? PrfRegime { get; init; }

    [JsonPropertyName("geometry")]
    public required string Geometry { get; init; }

    [JsonPropertyName("weight")]
    public required double Weight { get; init; }

    [JsonPropertyName("metric")]
    public required string Metric { get; init; }

    [JsonPropertyName("bound")]
    public required string Bound { get; init; }

    [JsonPropertyName("rl_target")]
    public required double RlTarget { get; init; }

    [JsonPropertyName("rl_target_display")]
    public required string RlTargetDisplay { get; init; }

    [JsonPropertyName("tolerance")]
    public required double Tolerance { get; init; }

    [JsonPropertyName("initial_sim")]
    public required double InitialSim { get; init; }

    [JsonPropertyName("initial_residual")]
    public required double InitialResidual { get; init; }

    [JsonPropertyName("initial_additional_loss")]
    public required double InitialAdditionalLoss { get; init; }

    [JsonPropertyName("initial_note")]
    public string InitialNote { get; init; } = string.Empty;

    [JsonPropertyName("fitted_sim")]
    public double? FittedSim { get; init; }

    [JsonPropertyName("fitted_residual")]
    public double? FittedResidual { get; init; }

    [JsonPropertyName("fitted_additional_loss")]
    public double? FittedAdditionalLoss { get; init; }

    [JsonPropertyName("fitted_note")]
    public string? FittedNote { get; init; }
}

/// <summary>Run metadata printed in the summary, Markdown and JSON outputs.</summary>
public sealed class RunMetadata
{
    [JsonPropertyName("seed")]
    public required ulong Seed { get; init; }

    [JsonPropertyName("method")]
    public required string Method { get; init; }

    [JsonPropertyName("trials")]
    public required int Trials { get; init; }

    [JsonPropertyName("max_evaluations")]
    public required int MaxEvaluations { get; init; }

    [JsonPropertyName("restarts")]
    public required int Restarts { get; init; }

    [JsonPropertyName("restarts_run")]
    public required int RestartsRun { get; init; }

    [JsonPropertyName("tolerance")]
    public required double Tolerance { get; init; }

    [JsonPropertyName("evaluations_used")]
    public required int EvaluationsUsed { get; init; }

    [JsonPropertyName("invalid_candidates")]
    public required int InvalidCandidates { get; init; }

    [JsonPropertyName("initial_loss")]
    public required double InitialLoss { get; init; }

    [JsonPropertyName("fitted_loss")]
    public double? FittedLoss { get; init; }

    [JsonPropertyName("elapsed_ms")]
    public required double ElapsedMs { get; init; }

    [JsonPropertyName("is_fit")]
    public required bool IsFit { get; init; }
}

/// <summary>Complete report for a <c>fit</c> or <c>eval</c> run; also the JSON summary shape.</summary>
public sealed class FitReport
{
    [JsonPropertyName("tool")]
    public string Tool { get; init; } = "RadarFitter";

    [JsonPropertyName("schema_version")]
    public int SchemaVersion { get; init; } = 1;

    [JsonPropertyName("command")]
    public required string Command { get; init; }

    [JsonPropertyName("spec_path")]
    public required string SpecPath { get; init; }

    [JsonPropertyName("radar_yaml")]
    public required string RadarYaml { get; init; }

    [JsonPropertyName("radar_yaml_path")]
    public required string RadarYamlPath { get; init; }

    [JsonPropertyName("config_root")]
    public required string ConfigRoot { get; init; }

    [JsonPropertyName("config_root_path")]
    public required string ConfigRootPath { get; init; }

    [JsonPropertyName("metadata")]
    public required RunMetadata Metadata { get; init; }

    [JsonPropertyName("is_underdetermined")]
    public required bool IsUnderdetermined { get; init; }

    [JsonPropertyName("hardware_override_used")]
    public required bool HardwareOverrideUsed { get; init; }

    [JsonPropertyName("warnings")]
    public required IReadOnlyList<ReportWarning> Warnings { get; init; }

    [JsonPropertyName("parameters")]
    public required IReadOnlyList<ParameterReportRow> Parameters { get; init; }

    [JsonPropertyName("anchors")]
    public required IReadOnlyList<AnchorReportRow> Anchors { get; init; }

    [JsonPropertyName("yaml_patch")]
    public string YamlPatch { get; init; } = string.Empty;
}

/// <summary>Renders console tables, Markdown reports, JSON summaries and copy-paste YAML patch snippets.</summary>
public static class ReportWriter
{
    internal const string ParameterHeader = "Parameter Path | Scale | Bounds | Initial | Fitted | At Bound?";
    internal const string AnchorHeader = "Anchor ID | Kind | RL Target | Initial Sim | Fitted Sim | Residual | Weight";

    private static readonly JsonSerializerOptions JsonOptions = new()
    {
        WriteIndented = true,
        NumberHandling = JsonNumberHandling.AllowNamedFloatingPointLiterals,
    };

    /// <summary>Formats a double compactly and round-trip-safe enough for tables (8 significant digits).</summary>
    public static string FormatValue(double value)
    {
        if (double.IsNaN(value))
        {
            return "NaN";
        }

        if (double.IsPositiveInfinity(value))
        {
            return "+inf";
        }

        if (double.IsNegativeInfinity(value))
        {
            return "-inf";
        }

        return value.ToString("G8", CultureInfo.InvariantCulture);
    }

    /// <summary>Formats a physical parameter value for the YAML patch snippet using shortest round-trip text.</summary>
    public static string FormatPatchValue(double value) => value.ToString("R", CultureInfo.InvariantCulture);

    private static string FormatSim(AnchorReportRow anchor, double value)
    {
        if (!double.IsFinite(value))
        {
            return "n/a";
        }

        return anchor.Kind switch
        {
            "pd_at_range" => value.ToString("0.0000", CultureInfo.InvariantCulture),
            "track_rms_error" => value.ToString("G6", CultureInfo.InvariantCulture),
            _ => value.ToString("G8", CultureInfo.InvariantCulture),
        };
    }

    private static string FormatResidual(double residual)
    {
        if (!double.IsFinite(residual))
        {
            return residual > 0 ? "+inf" : "n/a";
        }

        if (residual == 0.0)
        {
            return "0";
        }

        string text = residual.ToString("G5", CultureInfo.InvariantCulture);
        return residual > 0.0 ? "+" + text : text;
    }

    private static string FormatElapsed(double elapsedMs) => elapsedMs.ToString("0.0", CultureInfo.InvariantCulture);

    private static string FormatLoss(double loss) => double.IsFinite(loss) ? loss.ToString("G8", CultureInfo.InvariantCulture) : "+inf";

    /// <summary>
    /// Builds the copy-paste YAML patch snippet with the <c>[CALIBRATED]</c> header comment.
    /// <paramref name="supportingDefaults"/> carries raw scalar values for sibling fields of blocks that the
    /// candidate patcher had to auto-create (a missing tracker.imm, front_end or ccm block); they are inserted
    /// first so the fitted parameter leaves overwrite them and the emitted block is complete after a manual merge.
    /// </summary>
    public static string BuildYamlPatch(
        IReadOnlyList<FitParameter> parameters,
        IReadOnlyList<double> values,
        ulong seed,
        double loss,
        string? radarPath = null,
        IReadOnlyList<KeyValuePair<string, string>>? supportingDefaults = null)
    {
        ArgumentNullException.ThrowIfNull(parameters);
        ArgumentNullException.ThrowIfNull(values);
        if (parameters.Count != values.Count)
        {
            throw new ArgumentException("Parameter and value lists must have the same length.", nameof(values));
        }

        var root = new SnippetNode();
        if (supportingDefaults is not null)
        {
            foreach (KeyValuePair<string, string> supporting in supportingDefaults)
            {
                InsertSnippetValue(root, supporting.Key.Split('.'), 0, supporting.Value);
            }
        }

        for (int i = 0; i < parameters.Count; i++)
        {
            InsertSnippetValue(root, parameters[i].Path.Split('.'), 0, FormatPatchValue(values[i]));
        }

        var builder = new StringBuilder();
        builder.Append("# [CALIBRATED] seed=").Append(seed.ToString(CultureInfo.InvariantCulture))
            .Append(" loss=").Append(loss.ToString("G10", CultureInfo.InvariantCulture)).Append('\n');
        if (!string.IsNullOrEmpty(radarPath))
        {
            builder.Append("# target radar asset: ").Append(radarPath).Append('\n');
        }

        builder.Append("# Proposal only: RadarFitter never edits configs/. Review provenance and paste manually.\n");
        RenderSnippetNode(root, builder, 0);
        return builder.ToString();
    }

    /// <summary>Renders the concise console summary (tables, metadata, warnings, YAML patch block).</summary>
    public static string RenderConsole(FitReport report)
    {
        ArgumentNullException.ThrowIfNull(report);
        var builder = new StringBuilder();
        bool isFit = report.Metadata.IsFit;
        builder.Append("RadarFitter ").Append(report.Command).Append('\n');
        builder.Append("Spec: ").Append(report.SpecPath).Append('\n');
        builder.Append("Radar YAML: ").Append(report.RadarYaml).Append(" -> ").Append(report.RadarYamlPath).Append('\n');
        builder.Append("Config root: ").Append(report.ConfigRoot).Append(" -> ").Append(report.ConfigRootPath).Append('\n');
        builder.Append('\n');

        List<string[]> parameterRows = BuildParameterCells(report, isFit);
        AppendPlainTable(builder, "Parameters", ParameterHeader, parameterRows);
        builder.Append('\n');

        List<string[]> anchorRows = BuildAnchorCells(report, isFit);
        AppendPlainTable(builder, "Anchor fit", AnchorHeader, anchorRows);
        AppendAnchorNotes(builder, report, isFit);
        builder.Append('\n');

        AppendMetadata(builder, report);
        builder.Append('\n');

        if (isFit)
        {
            builder.Append("--- YAML patch (proposal; not applied) ---\n");
            builder.Append(report.YamlPatch);
        }
        else
        {
            builder.Append("YAML patch: not produced by eval; run fit to generate calibrated values.\n");
        }

        return builder.ToString();
    }

    /// <summary>Renders the Markdown report, including prominent warnings, tables, metadata and the YAML patch.</summary>
    public static string RenderMarkdown(FitReport report)
    {
        ArgumentNullException.ThrowIfNull(report);
        var builder = new StringBuilder();
        bool isFit = report.Metadata.IsFit;
        builder.Append("# RadarFitter ").Append(isFit ? "calibration report" : "evaluation report").Append("\n\n");
        builder.Append("Generated by `RadarFitter ").Append(report.Command).Append("`; this report is a proposal and changes no configuration files.\n\n");

        if (report.Warnings.Count > 0)
        {
            builder.Append("> **Warnings**\n>\n");
            foreach (ReportWarning warning in report.Warnings)
            {
                builder.Append("> - **").Append(EscapeMarkdownInline(warning.Code)).Append(":** ")
                    .Append(EscapeMarkdownInline(warning.Message)).Append('\n');
            }

            builder.Append('\n');
        }

        builder.Append("## Run inputs\n\n");
        builder.Append("- Spec: `").Append(report.SpecPath).Append("`\n");
        builder.Append("- Radar YAML: `").Append(report.RadarYaml).Append("` (`").Append(report.RadarYamlPath).Append("`)\n");
        builder.Append("- Config root: `").Append(report.ConfigRoot).Append("` (`").Append(report.ConfigRootPath).Append("`)\n\n");

        builder.Append("## Parameters\n\n");
        AppendMarkdownTable(builder, ParameterHeader, BuildParameterCells(report, isFit));
        builder.Append('\n');

        builder.Append("## Anchor fit\n\n");
        AppendMarkdownTable(builder, AnchorHeader, BuildAnchorCells(report, isFit));
        builder.Append('\n');
        AppendAnchorNotes(builder, report, isFit);
        if (report.Anchors.Count > 0)
        {
            builder.Append('\n');
        }

        builder.Append("## Run metadata\n\n");
        builder.Append("| Field | Value |\n| --- | --- |\n");
        builder.Append("| Seed | ").Append(report.Metadata.Seed.ToString(CultureInfo.InvariantCulture)).Append(" |\n");
        builder.Append("| Method | ").Append(report.Metadata.Method).Append(" |\n");
        builder.Append("| Evaluations Used | ").Append(report.Metadata.EvaluationsUsed.ToString(CultureInfo.InvariantCulture))
            .Append(" / ").Append(report.Metadata.MaxEvaluations.ToString(CultureInfo.InvariantCulture)).Append(" budget |\n");
        builder.Append("| Restarts started | ").Append(report.Metadata.RestartsRun.ToString(CultureInfo.InvariantCulture))
            .Append(" of ").Append(report.Metadata.Restarts.ToString(CultureInfo.InvariantCulture)).Append(" requested plus initial point |\n");
        builder.Append("| Trials per anchor | ").Append(report.Metadata.Trials.ToString(CultureInfo.InvariantCulture)).Append(" |\n");
        builder.Append("| Invalid candidates | ").Append(report.Metadata.InvalidCandidates.ToString(CultureInfo.InvariantCulture)).Append(" |\n");
        builder.Append("| Initial Loss -> Fitted Loss | ").Append(FormatLoss(report.Metadata.InitialLoss)).Append(" -> ")
            .Append(report.Metadata.FittedLoss.HasValue ? FormatLoss(report.Metadata.FittedLoss.Value) : "-").Append(" |\n");
        builder.Append("| Elapsed ms | ").Append(FormatElapsed(report.Metadata.ElapsedMs)).Append(" |\n\n");

        if (report.Warnings.Count > 0)
        {
            builder.Append("## Warnings\n\n");
            foreach (ReportWarning warning in report.Warnings)
            {
                builder.Append("- **").Append(EscapeMarkdownInline(warning.Code)).Append(":** ")
                    .Append(EscapeMarkdownInline(warning.Message)).Append('\n');
            }

            builder.Append('\n');
        }

        if (isFit)
        {
            builder.Append("## Copy-paste YAML patch\n\n");
            builder.Append("Merge these values into the authored radar or component YAML after review. The tool never writes to `configs/`.\n\n");
            builder.Append("```yaml\n").Append(report.YamlPatch);
            if (!report.YamlPatch.EndsWith('\n'))
            {
                builder.Append('\n');
            }

            builder.Append("```\n");
        }
        else
        {
            builder.Append("## YAML patch\n\nNo YAML patch is produced by `eval`; run `fit` to generate calibrated values.\n");
        }

        return builder.ToString();
    }

    /// <summary>Renders the machine-readable JSON summary.</summary>
    public static string RenderJson(FitReport report)
    {
        ArgumentNullException.ThrowIfNull(report);
        return JsonSerializer.Serialize(report, JsonOptions) + "\n";
    }

    /// <summary>Writes report text to a user-specified output path, creating the parent directory when needed. Never writes unless called.</summary>
    public static string WriteOutputFile(string path, string content)
    {
        if (string.IsNullOrWhiteSpace(path))
        {
            throw new ArgumentException("output path must be non-empty", nameof(path));
        }

        string full = Path.GetFullPath(path);
        string? directory = Path.GetDirectoryName(full);
        if (!string.IsNullOrEmpty(directory) && !Directory.Exists(directory))
        {
            Directory.CreateDirectory(directory);
        }

        File.WriteAllText(full, content, new UTF8Encoding(encoderShouldEmitUTF8Identifier: false));
        return full;
    }

    /// <summary>Formats display names for optimizer methods as authored in YAML.</summary>
    public static string MethodName(OptimizerMethod method) => method switch
    {
        OptimizerMethod.PatternSearch => "pattern_search",
        OptimizerMethod.NelderMead => "nelder_mead",
        OptimizerMethod.Hybrid => "hybrid",
        _ => "hybrid",
    };

    private static List<string[]> BuildParameterCells(FitReport report, bool isFit)
    {
        var rows = new List<string[]>(report.Parameters.Count);
        foreach (ParameterReportRow parameter in report.Parameters)
        {
            string bounds = "[" + FormatValue(parameter.Min) + ", " + FormatValue(parameter.Max) + "]";
            string fitted = isFit && parameter.Fitted.HasValue ? FormatValue(parameter.Fitted.Value) : "-";
            string atBound = isFit ? (parameter.AtBound == true ? "yes (" + (parameter.BoundSide ?? "bound") + ")" : "no") : "-";
            rows.Add(
            [
                parameter.Path,
                parameter.Scale,
                bounds,
                FormatValue(parameter.Initial),
                fitted,
                atBound,
            ]);
        }

        return rows;
    }

    private static List<string[]> BuildAnchorCells(FitReport report, bool isFit)
    {
        var rows = new List<string[]>(report.Anchors.Count);
        foreach (AnchorReportRow anchor in report.Anchors)
        {
            double residual = isFit && anchor.FittedResidual.HasValue ? anchor.FittedResidual.Value : anchor.InitialResidual;
            string residualText = FormatResidual(residual);
            string? note = isFit ? anchor.FittedNote : anchor.InitialNote;
            if (!string.IsNullOrEmpty(note))
            {
                residualText += " *";
            }

            rows.Add(
            [
                anchor.Id,
                anchor.Kind,
                anchor.RlTargetDisplay,
                FormatSim(anchor, anchor.InitialSim),
                isFit && anchor.FittedSim.HasValue ? FormatSim(anchor, anchor.FittedSim.Value) : "-",
                residualText,
                FormatValue(anchor.Weight),
            ]);
        }

        return rows;
    }

    private static void AppendAnchorNotes(StringBuilder builder, FitReport report, bool isFit)
    {
        bool any = false;
        foreach (AnchorReportRow anchor in report.Anchors)
        {
            string? note = isFit ? anchor.FittedNote : anchor.InitialNote;
            if (!string.IsNullOrEmpty(note))
            {
                if (!any)
                {
                    builder.Append("* anchor notes:\n");
                    any = true;
                }

                builder.Append("  ").Append(anchor.Id).Append(": ").Append(note).Append('\n');
            }
        }
    }

    private static void AppendMetadata(StringBuilder builder, FitReport report)
    {
        RunMetadata metadata = report.Metadata;
        builder.Append("Run metadata\n");
        builder.Append("  Seed: ").Append(metadata.Seed.ToString(CultureInfo.InvariantCulture)).Append('\n');
        builder.Append("  Method: ").Append(metadata.Method).Append('\n');
        builder.Append("  Evaluations Used: ").Append(metadata.EvaluationsUsed.ToString(CultureInfo.InvariantCulture))
            .Append(" / ").Append(metadata.MaxEvaluations.ToString(CultureInfo.InvariantCulture)).Append(" budget\n");
        builder.Append("  Restarts Started: ").Append(metadata.RestartsRun.ToString(CultureInfo.InvariantCulture))
            .Append(" of ").Append(metadata.Restarts.ToString(CultureInfo.InvariantCulture)).Append(" requested (plus initial point)\n");
        builder.Append("  Trials per Anchor: ").Append(metadata.Trials.ToString(CultureInfo.InvariantCulture)).Append('\n');
        builder.Append("  Tolerance: ").Append(FormatValue(metadata.Tolerance)).Append('\n');
        builder.Append("  Invalid Candidates: ").Append(metadata.InvalidCandidates.ToString(CultureInfo.InvariantCulture)).Append('\n');
        string fittedLoss = metadata.FittedLoss.HasValue ? FormatLoss(metadata.FittedLoss.Value) : "-";
        builder.Append("  Initial Loss -> Fitted Loss: ").Append(FormatLoss(metadata.InitialLoss)).Append(" -> ").Append(fittedLoss).Append('\n');
        builder.Append("  Elapsed ms: ").Append(FormatElapsed(metadata.ElapsedMs)).Append('\n');
        builder.Append("  Warnings: ").Append(report.Warnings.Count == 0 ? "none" : report.Warnings.Count.ToString(CultureInfo.InvariantCulture)).Append('\n');
        foreach (ReportWarning warning in report.Warnings)
        {
            builder.Append("    - warning: ").Append(warning.Message).Append('\n');
        }
    }

    private static void AppendPlainTable(StringBuilder builder, string title, string header, List<string[]> rows)
    {
        string[] headers = header.Split(" | ");
        int columns = headers.Length;
        var widths = new int[columns];
        for (int c = 0; c < columns; c++)
        {
            widths[c] = headers[c].Length;
        }

        foreach (string[] row in rows)
        {
            for (int c = 0; c < columns; c++)
            {
                widths[c] = Math.Max(widths[c], row[c].Length);
            }
        }

        builder.Append(title).Append('\n');
        AppendPlainRow(builder, headers, widths);
        var separator = new string[columns];
        for (int c = 0; c < columns; c++)
        {
            separator[c] = new string('-', widths[c]);
        }

        AppendPlainRow(builder, separator, widths);
        foreach (string[] row in rows)
        {
            AppendPlainRow(builder, row, widths);
        }
    }

    private static void AppendPlainRow(StringBuilder builder, string[] cells, int[] widths)
    {
        for (int c = 0; c < cells.Length; c++)
        {
            if (c > 0)
            {
                builder.Append(" | ");
            }

            builder.Append(c == cells.Length - 1 ? cells[c] : cells[c].PadRight(widths[c]));
        }

        builder.Append('\n');
    }

    private static void AppendMarkdownTable(StringBuilder builder, string header, List<string[]> rows)
    {
        string[] headers = header.Split(" | ");
        builder.Append("| ").Append(string.Join(" | ", headers)).Append(" |\n");
        builder.Append('|');
        for (int c = 0; c < headers.Length; c++)
        {
            builder.Append(" --- |");
        }

        builder.Append('\n');
        foreach (string[] row in rows)
        {
            builder.Append("| ");
            for (int c = 0; c < row.Length; c++)
            {
                if (c > 0)
                {
                    builder.Append(" | ");
                }

                builder.Append(EscapeMarkdownCell(row[c]));
            }

            builder.Append(" |\n");
        }
    }

    private static string EscapeMarkdownInline(string text) => text.Replace("|", "\\|", StringComparison.Ordinal).Replace("\r", " ", StringComparison.Ordinal).Replace("\n", " ", StringComparison.Ordinal);

    private static string EscapeMarkdownCell(string text) => EscapeMarkdownInline(text);

    // ---------------------------------------------------------------------------------------------
    // YAML patch snippet tree
    // ---------------------------------------------------------------------------------------------

    private sealed class SnippetNode
    {
        public List<SnippetEntry>? Map { get; set; }

        public List<SnippetItem>? Sequence { get; set; }

        public string? Leaf { get; set; }
    }

    private sealed class SnippetEntry
    {
        public SnippetEntry(string key)
        {
            Key = key;
        }

        public string Key { get; }

        public SnippetNode Node { get; } = new();
    }

    private sealed class SnippetItem
    {
        public SnippetItem(int index)
        {
            Index = index;
        }

        public int Index { get; }

        public SnippetNode Node { get; } = new();
    }

    private static void InsertSnippetValue(SnippetNode root, string[] segments, int position, string value)
    {
        SnippetNode current = root;
        for (int i = position; i < segments.Length; i++)
        {
            string segment = segments[i];
            int bracket = segment.IndexOf('[', StringComparison.Ordinal);
            if (bracket >= 0)
            {
                string name = segment[..bracket];
                int index = int.Parse(segment[(bracket + 1)..^1], NumberStyles.None, CultureInfo.InvariantCulture);
                SnippetNode container = GetOrCreateMapChild(current, name);
                container.Sequence ??= [];
                SnippetItem? item = null;
                foreach (SnippetItem candidate in container.Sequence)
                {
                    if (candidate.Index == index)
                    {
                        item = candidate;
                        break;
                    }
                }

                if (item is null)
                {
                    item = new SnippetItem(index);
                    container.Sequence.Add(item);
                }

                current = item.Node;
            }
            else if (i == segments.Length - 1)
            {
                current.Map ??= [];
                SnippetEntry? existing = null;
                foreach (SnippetEntry candidate in current.Map)
                {
                    if (string.Equals(candidate.Key, segment, StringComparison.Ordinal))
                    {
                        existing = candidate;
                        break;
                    }
                }

                if (existing is null)
                {
                    existing = new SnippetEntry(segment);
                    current.Map.Add(existing);
                }

                existing.Node.Leaf = value;
                return;
            }
            else
            {
                current = GetOrCreateMapChild(current, segment);
            }
        }
    }

    private static SnippetNode GetOrCreateMapChild(SnippetNode parent, string key)
    {
        parent.Map ??= [];
        foreach (SnippetEntry candidate in parent.Map)
        {
            if (string.Equals(candidate.Key, key, StringComparison.Ordinal))
            {
                return candidate.Node;
            }
        }

        var entry = new SnippetEntry(key);
        parent.Map.Add(entry);
        return entry.Node;
    }

    private static void RenderSnippetNode(SnippetNode node, StringBuilder builder, int indent)
    {
        if (node.Map is not null)
        {
            foreach (SnippetEntry entry in node.Map)
            {
                RenderSnippetEntry(entry, builder, indent);
            }
        }
        else if (node.Sequence is not null)
        {
            foreach (SnippetItem item in node.Sequence)
            {
                builder.Append(new string(' ', indent)).Append("# merge into existing mode_profiles[").Append(item.Index.ToString(CultureInfo.InvariantCulture)).Append("]\n");
                RenderSnippetSequenceItem(item.Node, builder, indent);
            }
        }
    }

    private static void RenderSnippetEntry(SnippetEntry entry, StringBuilder builder, int indent)
    {
        string pad = new(' ', indent);
        SnippetNode node = entry.Node;
        if (node.Leaf is not null)
        {
            builder.Append(pad).Append(entry.Key).Append(": ").Append(node.Leaf).Append('\n');
            return;
        }

        builder.Append(pad).Append(entry.Key).Append(":\n");
        if (node.Map is not null)
        {
            foreach (SnippetEntry child in node.Map)
            {
                RenderSnippetEntry(child, builder, indent + 2);
            }
        }
        else if (node.Sequence is not null)
        {
            foreach (SnippetItem item in node.Sequence)
            {
                builder.Append(new string(' ', indent + 2)).Append("# merge into existing mode_profiles[").Append(item.Index.ToString(CultureInfo.InvariantCulture)).Append("]\n");
                RenderSnippetSequenceItem(item.Node, builder, indent + 2);
            }
        }
    }

    private static void RenderSnippetSequenceItem(SnippetNode node, StringBuilder builder, int sequenceIndent)
    {
        // A sequence item is a mapping (mode_profiles[i] holds waveform/receiver/front_end/...).
        // First child shares the "- " line; later children align under the first key.
        if (node.Map is null || node.Map.Count == 0)
        {
            builder.Append(new string(' ', sequenceIndent)).Append("- {}\n");
            return;
        }

        string itemPad = new(' ', sequenceIndent);
        int keyIndent = sequenceIndent + 2;
        string childPad = new(' ', keyIndent);
        for (int i = 0; i < node.Map.Count; i++)
        {
            SnippetEntry entry = node.Map[i];
            string prefix = i == 0 ? itemPad + "- " : childPad;
            SnippetNode child = entry.Node;
            if (child.Leaf is not null)
            {
                builder.Append(prefix).Append(entry.Key).Append(": ").Append(child.Leaf).Append('\n');
            }
            else
            {
                builder.Append(prefix).Append(entry.Key).Append(":\n");
                RenderSnippetNode(child, builder, keyIndent + 2);
            }
        }
    }
}
