using System;
using System.Collections.Generic;
using System.Diagnostics;
using System.Globalization;
using System.IO;
using System.Text;
using Calibration.Optimization;
using SimCore;
using YamlDotNet.Core;

namespace RadarFitter;

/// <summary>
/// Offline radar parameter-fitting CLI: validate-spec | eval | fit.
/// Reads radar YAML assets and writes reports only to stdout or user-specified output paths;
/// it never modifies files under configs/.
/// </summary>
public static class Program
{
    private const string Usage =
        "Usage:\n" +
        "  RadarFitter validate-spec <spec.fit.yaml> [--allow-hardware-override]\n" +
        "  RadarFitter eval <spec.fit.yaml> [--allow-hardware-override]\n" +
        "  RadarFitter fit <spec.fit.yaml> [--out-report <report.md>] [--out-json <report.json>] [--allow-hardware-override]\n" +
        "\n" +
        "Commands:\n" +
        "  validate-spec  Strictly validate the spec, hardware-freeze policy, parameter paths and base radar bake.\n" +
        "  eval           Score the authored radar (clamped to parameter bounds) against every RL anchor; no optimization.\n" +
        "  fit            Optimize the tunable parameters within bounds and print a calibration report + YAML patch.\n" +
        "\n" +
        "Options:\n" +
        "  --allow-hardware-override  Explicit escape hatch allowing frozen [SOURCE] hardware fields to be optimized.\n" +
        "  --out-report <path>        Write the Markdown report (fit only).\n" +
        "  --out-json <path>          Write the JSON summary (fit only).\n" +
        "  -h, --help                 Show this help.\n";

    /// <summary>Process entry point.</summary>
    public static int Main(string[] args) => Run(args, Console.Out, Console.Error);

    /// <summary>Testable CLI entry point: runs one command with explicit output writers and returns the process exit code.</summary>
    public static int Run(string[] args, TextWriter stdout, TextWriter stderr)
    {
        ArgumentNullException.ThrowIfNull(stdout);
        ArgumentNullException.ThrowIfNull(stderr);
        if (args is null || args.Length == 0)
        {
            stderr.Write(Usage);
            return 2;
        }

        string command = args[0];
        if (command is "-h" or "--help" or "help")
        {
            stdout.Write(Usage);
            return 0;
        }

        if (command is not ("validate-spec" or "eval" or "fit"))
        {
            stderr.WriteLine($"error: unknown command '{command}'");
            stderr.Write(Usage);
            return 2;
        }

        bool allowHardwareOverride = false;
        string? specPath = null;
        string? outReport = null;
        string? outJson = null;
        for (int i = 1; i < args.Length; i++)
        {
            string arg = args[i];
            if (arg == "--allow-hardware-override")
            {
                allowHardwareOverride = true;
            }
            else if (arg == "--out-report" || arg == "--out-json")
            {
                if (command != "fit")
                {
                    stderr.WriteLine($"error: option '{arg}' is only valid for the fit command");
                    stderr.Write(Usage);
                    return 2;
                }

                if (i + 1 >= args.Length || string.IsNullOrWhiteSpace(args[i + 1]) || args[i + 1].StartsWith("--", StringComparison.Ordinal))
                {
                    stderr.WriteLine($"error: option '{arg}' requires a non-empty path argument");
                    stderr.Write(Usage);
                    return 2;
                }

                i++;
                if (arg == "--out-report")
                {
                    outReport = args[i];
                }
                else
                {
                    outJson = args[i];
                }
            }
            else if (arg is "-h" or "--help")
            {
                stdout.Write(Usage);
                return 0;
            }
            else if (arg.StartsWith("--", StringComparison.Ordinal))
            {
                stderr.WriteLine($"error: unknown option '{arg}'");
                stderr.Write(Usage);
                return 2;
            }
            else if (specPath is null)
            {
                specPath = arg;
            }
            else
            {
                stderr.WriteLine($"error: unexpected argument '{arg}' (only one fit spec path is accepted)");
                stderr.Write(Usage);
                return 2;
            }
        }

        if (string.IsNullOrWhiteSpace(specPath))
        {
            stderr.WriteLine("error: a <spec.fit.yaml> path is required");
            stderr.Write(Usage);
            return 2;
        }

        try
        {
            return command switch
            {
                "validate-spec" => RunValidateSpec(specPath, allowHardwareOverride, stdout, stderr),
                "eval" => RunEval(specPath, allowHardwareOverride, stdout, stderr),
                _ => RunFit(specPath, allowHardwareOverride, outReport, outJson, stdout, stderr),
            };
        }
        catch (FitSpecException error)
        {
            stderr.WriteLine("error: " + error.Message);
            return 1;
        }
        catch (InvalidCandidateException error)
        {
            stderr.WriteLine("error: invalid candidate configuration: " + error.Message);
            return 1;
        }
        catch (YamlException error)
        {
            stderr.WriteLine("error: YAML failure: " + error.Message);
            return 1;
        }
        catch (Exception error) when (error is IOException or UnauthorizedAccessException or ArgumentException or InvalidOperationException or NotSupportedException)
        {
            stderr.WriteLine("error: " + error.Message);
            return 1;
        }
    }

    private static int RunValidateSpec(string specPath, bool allowHardwareOverride, TextWriter stdout, TextWriter stderr)
    {
        FitSpec spec = FitSpecLoader.Load(specPath, allowHardwareOverride);
        RadarSource source = RadarSource.Load(spec);
        double[] authored = source.ReadInitialValues(spec.Parameters);
        List<ReportWarning> warnings = BuildSpecWarnings(spec);
        ComputeInitialPoint(spec, authored, out _, out double[] initialValues, warnings);

        // The projected initial point is exactly where fit/eval will start; it must bake too.
        if (!source.TryBuildCandidate(spec.Parameters, initialValues, out CandidateRadar? _, out string? initialError))
        {
            throw new FitSpecException(
                "the initial parameter point (authored values clamped to the declared bounds) does not bake into a valid radar definition: " + initialError);
        }

        WriteWarnings(stderr, warnings);
        stdout.Write(RenderValidationSummary(spec, source, warnings));
        return 0;
    }

    private static int RunEval(string specPath, bool allowHardwareOverride, TextWriter stdout, TextWriter stderr)
    {
        FitSpec spec = FitSpecLoader.Load(specPath, allowHardwareOverride);
        RadarSource source = RadarSource.Load(spec);
        double[] authored = source.ReadInitialValues(spec.Parameters);
        List<ReportWarning> warnings = BuildSpecWarnings(spec);
        ComputeInitialPoint(spec, authored, out double[] initialU, out double[] initialValues, warnings);
        _ = initialU;

        var evaluator = new ScenarioEvaluator(spec);
        var stopwatch = Stopwatch.StartNew();
        CandidateRadar initial = source.BuildCandidate(spec.Parameters, initialValues);
        EvaluationResult initialResult = EvaluateOrThrow(evaluator, initial, "initial");
        stopwatch.Stop();
        if (!initialResult.Valid)
        {
            throw new FitSpecException("evaluation of the initial radar configuration failed: " + initialResult.Error);
        }

        if (!double.IsFinite(initialResult.Loss))
        {
            throw new FitSpecException("evaluation of the initial radar configuration produced a non-finite loss; check anchor targets and the base radar");
        }

        var metadata = new RunMetadata
        {
            Seed = spec.Seed,
            Method = ReportWriter.MethodName(spec.Optimizer.Method),
            Trials = spec.Trials,
            MaxEvaluations = spec.Optimizer.MaxEvaluations,
            Restarts = spec.Optimizer.Restarts,
            RestartsRun = 0,
            Tolerance = spec.Optimizer.Tolerance,
            EvaluationsUsed = 1,
            InvalidCandidates = 0,
            InitialLoss = initialResult.Loss,
            FittedLoss = null,
            ElapsedMs = stopwatch.Elapsed.TotalMilliseconds,
            IsFit = false,
        };
        FitReport report = BuildReport(spec, source, "eval", initialValues, initialResult, fittedValues: null, fittedResult: null, metadata, warnings);

        WriteWarnings(stderr, warnings);
        stdout.Write(ReportWriter.RenderConsole(report));
        return 0;
    }

    private static int RunFit(string specPath, bool allowHardwareOverride, string? outReport, string? outJson, TextWriter stdout, TextWriter stderr)
    {
        FitSpec spec = FitSpecLoader.Load(specPath, allowHardwareOverride);
        RadarSource source = RadarSource.Load(spec);
        if (!TryValidateOutputPaths(outReport, outJson, spec, stderr))
        {
            return 2;
        }

        double[] authored = source.ReadInitialValues(spec.Parameters);
        List<ReportWarning> warnings = BuildSpecWarnings(spec);
        ComputeInitialPoint(spec, authored, out double[] initialU, out double[] initialValues, warnings);

        int dimensions = spec.Parameters.Count;
        var evaluator = new ScenarioEvaluator(spec);
        var stopwatch = Stopwatch.StartNew();

        CandidateRadar initial = source.BuildCandidate(spec.Parameters, initialValues);
        EvaluationResult initialResult = EvaluateOrThrow(evaluator, initial, "initial");
        if (!initialResult.Valid || !double.IsFinite(initialResult.Loss))
        {
            throw new FitSpecException(
                "the initial radar configuration failed evaluation: " +
                (initialResult.Valid ? "loss is not finite" : initialResult.Error));
        }

        double[] physical = new double[dimensions];
        int invalidCandidates = 0;
        string lastInvalidError = string.Empty;

#pragma warning disable CA1031 // A candidate that bakes but throws during simulation is penalized, never fatal to the optimizer.
        double Objective(double[] u)
        {
            if (u is null || u.Length != dimensions)
            {
                return double.PositiveInfinity;
            }

            for (int i = 0; i < dimensions; i++)
            {
                physical[i] = spec.Parameters[i].FromUnit(u[i]);
            }

            if (!source.TryBuildCandidate(spec.Parameters, physical, out CandidateRadar? candidate, out string? bakeError) || candidate is null)
            {
                invalidCandidates++;
                lastInvalidError = bakeError ?? "candidate did not bake";
                return double.PositiveInfinity;
            }

            try
            {
                EvaluationResult result = evaluator.Evaluate(candidate);
                if (!result.Valid)
                {
                    invalidCandidates++;
                    lastInvalidError = result.Error;
                    return double.PositiveInfinity;
                }

                return result.Loss;
            }
            catch (Exception error) when (error is not OutOfMemoryException)
            {
                invalidCandidates++;
                lastInvalidError = error.GetType().Name + ": " + error.Message;
                return double.PositiveInfinity;
            }
        }
#pragma warning restore CA1031

        OptimizationResult optimization = Optimizer.Fit(dimensions, spec.Optimizer, spec.Seed, Objective, initialU);
        if (optimization.BestUnit is null || optimization.BestUnit.Length != dimensions)
        {
            throw new FitSpecException("optimizer returned a malformed result vector");
        }

        var fittedValues = new double[dimensions];
        for (int i = 0; i < dimensions; i++)
        {
            fittedValues[i] = spec.Parameters[i].FromUnit(optimization.BestUnit[i]);
            if (fittedValues[i] < spec.Parameters[i].Min || fittedValues[i] > spec.Parameters[i].Max)
            {
                throw new FitSpecException($"internal bounds safety violation for parameter '{spec.Parameters[i].Path}'");
            }
        }

        CandidateRadar fitted;
        try
        {
            fitted = source.BuildCandidate(spec.Parameters, fittedValues);
        }
        catch (InvalidCandidateException error)
        {
            throw new FitSpecException("the best parameter vector returned by the optimizer does not bake into a valid radar definition: " + error.Message, error);
        }

        EvaluationResult fittedResult = EvaluateOrThrow(evaluator, fitted, "fitted");
        if (!fittedResult.Valid || !double.IsFinite(fittedResult.Loss))
        {
            throw new FitSpecException("the best parameter vector returned by the optimizer did not produce a finite valid evaluation");
        }

        stopwatch.Stop();
        warnings.AddRange(BuildFitWarnings(spec, fittedValues, invalidCandidates, lastInvalidError, fittedResult));

        var metadata = new RunMetadata
        {
            Seed = spec.Seed,
            Method = ReportWriter.MethodName(spec.Optimizer.Method),
            Trials = spec.Trials,
            MaxEvaluations = spec.Optimizer.MaxEvaluations,
            Restarts = spec.Optimizer.Restarts,
            RestartsRun = optimization.RestartsRun,
            Tolerance = spec.Optimizer.Tolerance,
            EvaluationsUsed = optimization.EvaluationsUsed,
            InvalidCandidates = invalidCandidates,
            InitialLoss = initialResult.Loss,
            FittedLoss = fittedResult.Loss,
            ElapsedMs = stopwatch.Elapsed.TotalMilliseconds,
            IsFit = true,
        };
        FitReport report = BuildReport(spec, source, "fit", initialValues, initialResult, fittedValues, fittedResult, metadata, warnings);

        // Stage both documents and commit them together: an IO failure on either output rolls back the
        // other one, so a failed fit never leaves a first report behind while exiting 1.
        (string? writtenReport, string? writtenJson) = WriteFitOutputs(
            outReport,
            outJson,
            ReportWriter.RenderMarkdown(report),
            ReportWriter.RenderJson(report));

        WriteWarnings(stderr, warnings);
        stdout.Write(ReportWriter.RenderConsole(report));
        if (writtenReport is not null)
        {
            stdout.WriteLine("Markdown report written: " + writtenReport);
        }

        if (writtenJson is not null)
        {
            stdout.WriteLine("JSON summary written: " + writtenJson);
        }

        return 0;
    }

    private static EvaluationResult EvaluateOrThrow(ScenarioEvaluator evaluator, CandidateRadar candidate, string label)
    {
        try
        {
            EvaluationResult result = evaluator.Evaluate(candidate);
            if (!result.Valid)
            {
                throw new FitSpecException($"{label} radar configuration failed evaluation: {result.Error}");
            }

            return result;
        }
        catch (FitSpecException)
        {
            throw;
        }
#pragma warning disable CA1031 // Surface any simulation failure as a clear domain error (exit code 1) instead of an unhandled crash.
        catch (Exception error) when (error is not OutOfMemoryException)
        {
            throw new FitSpecException($"{label} radar evaluation failed: {error.GetType().Name}: {error.Message}", error);
        }
#pragma warning restore CA1031
    }

    private static List<ReportWarning> BuildSpecWarnings(FitSpec spec)
    {
        var warnings = new List<ReportWarning>();
        foreach (string message in spec.Warnings)
        {
            string code = "spec";
            if (message.StartsWith("underdetermined:", StringComparison.Ordinal))
            {
                code = "underdetermined";
            }
            else if (message.StartsWith("hardware override enabled:", StringComparison.Ordinal))
            {
                code = "hardware_override";
            }

            warnings.Add(new ReportWarning(code, message));
        }

        return warnings;
    }

    private static void ComputeInitialPoint(FitSpec spec, double[] authored, out double[] initialUnit, out double[] initialValues, List<ReportWarning> warnings)
    {
        int n = spec.Parameters.Count;
        initialUnit = new double[n];
        initialValues = new double[n];
        for (int i = 0; i < n; i++)
        {
            FitParameter parameter = spec.Parameters[i];
            initialUnit[i] = parameter.ToUnit(authored[i]);
            initialValues[i] = parameter.FromUnit(initialUnit[i]);
            if (authored[i] < parameter.Min || authored[i] > parameter.Max)
            {
                warnings.Add(new ReportWarning(
                    "initial_value_clamped",
                    $"initial value clamped: parameter '{parameter.Path}' authored value {ReportWriter.FormatPatchValue(authored[i])} lies outside declared bounds " +
                    $"[{ReportWriter.FormatPatchValue(parameter.Min)}, {ReportWriter.FormatPatchValue(parameter.Max)}]; " +
                    $"the initial point is projected to {ReportWriter.FormatPatchValue(initialValues[i])}."));
            }
        }
    }

    private static List<ReportWarning> BuildFitWarnings(
        FitSpec spec,
        double[] fittedValues,
        int invalidCandidates,
        string lastInvalidError,
        EvaluationResult fittedResult)
    {
        var warnings = new List<ReportWarning>();
        if (invalidCandidates > 0)
        {
            string detail = string.IsNullOrEmpty(lastInvalidError) ? string.Empty : $" (last error: {lastInvalidError})";
            warnings.Add(new ReportWarning(
                "invalid_candidates",
                $"invalid candidates: {invalidCandidates.ToString(CultureInfo.InvariantCulture)} candidate(s) failed Bake/SimDef validation or simulation during the search and were scored +inf{detail}"));
        }

        for (int i = 0; i < spec.Parameters.Count; i++)
        {
            FitParameter parameter = spec.Parameters[i];
            string? side = parameter.BoundSide(fittedValues[i]);
            if (side is not null)
            {
                warnings.Add(new ReportWarning(
                    "parameter_hit_bound",
                    $"parameter hit bound: '{parameter.Path}' fitted value {ReportWriter.FormatPatchValue(fittedValues[i])} sits on its {side} bound " +
                    $"[{ReportWriter.FormatPatchValue(parameter.Min)}, {ReportWriter.FormatPatchValue(parameter.Max)}]. " +
                    "The anchors pull outside the declared box; review the physical bound or add anchors. The bound value is not a calibrated estimate beyond the box."));
            }
        }

        for (int i = 0; i < spec.Anchors.Count; i++)
        {
            string note = fittedResult.Anchors[i].Note;
            FitAnchor anchor = spec.Anchors[i];
            bool rangeAnchor = anchor.Kind is AnchorKind.DetectionRange or AnchorKind.FirmTrackRange;
            if (rangeAnchor && !string.IsNullOrEmpty(note))
            {
                warnings.Add(new ReportWarning(
                    "anchor_out_of_bracket",
                    $"anchor '{anchor.Id}' out of bracket: {note}"));
            }
        }

        return warnings;
    }

    /// <summary>
    /// Guards the fit command's report outputs before any optimization or write. The tool never writes
    /// inside the resolved config root (including any configs/ directory) or over one of its input files;
    /// an offending path is an exit-2 usage error and no output file is produced.
    /// </summary>
    private static bool TryValidateOutputPaths(string? outReport, string? outJson, FitSpec spec, TextWriter stderr)
    {
        string? error = ValidateOutputPath(outReport, "--out-report", spec)
            ?? ValidateOutputPath(outJson, "--out-json", spec);
        if (error is null && !string.IsNullOrWhiteSpace(outReport) && !string.IsNullOrWhiteSpace(outJson))
        {
            try
            {
                string reportFull = Path.GetFullPath(outReport);
                string jsonFull = Path.GetFullPath(outJson);
                string? reportReal = TryResolveRealPath(reportFull);
                string? jsonReal = TryResolveRealPath(jsonFull);
                if (PathEquals(reportFull, jsonFull) ||
                    (reportReal is not null && jsonReal is not null && PathEquals(reportReal, jsonReal)))
                {
                    error = $"--out-report and --out-json must name different files (both resolve to '{reportReal ?? reportFull}')";
                }
            }
            catch (Exception pathError) when (pathError is ArgumentException or NotSupportedException or PathTooLongException)
            {
                error = "invalid output path: " + pathError.Message;
            }
        }

        if (error is null)
        {
            return true;
        }

        stderr.WriteLine("error: " + error);
        stderr.Write(Usage);
        return false;
    }

    private static string? ValidateOutputPath(string? path, string option, FitSpec spec)
    {
        if (string.IsNullOrWhiteSpace(path))
        {
            return null;
        }

        string full;
        try
        {
            full = Path.GetFullPath(path);
        }
        catch (Exception error) when (error is ArgumentException or NotSupportedException or PathTooLongException)
        {
            return $"option '{option}' has an invalid path '{path}': {error.Message}";
        }

        // Resolve links/junctions in every existing output path component (including a symlinked file or a
        // dangling link target). Containment and input-file checks use the real target, so a junction into
        // config_root or a file symlink to the radar/spec cannot bypass the guard.
        string? realOutput = TryResolveRealPath(full);
        if (realOutput is null)
        {
            return $"option '{option}' path '{path}' could not be resolved through its existing path components; choose a plain output path";
        }

        string radarFull = Path.GetFullPath(spec.RadarYamlPath);
        string? realRadar = TryResolveRealPath(radarFull) ?? radarFull;
        if (PathEquals(realOutput, realRadar) || PathEquals(full, radarFull))
        {
            return $"option '{option}' path '{path}' would overwrite the radar YAML asset; choose a separate output path";
        }

        string specFull = Path.GetFullPath(spec.SpecPath);
        string? realSpec = TryResolveRealPath(specFull) ?? specFull;
        if (PathEquals(realOutput, realSpec) || PathEquals(full, specFull))
        {
            return $"option '{option}' path '{path}' would overwrite the fit spec; choose a separate output path";
        }

        string configRoot = Path.GetFullPath(spec.ConfigRootPath);
        string realConfigRoot = TryResolveRealPath(configRoot) ?? configRoot;
        if (IsSameOrUnder(realOutput, realConfigRoot) || IsSameOrUnder(full, configRoot))
        {
            return $"option '{option}' path '{path}' resolves inside config_root '{spec.ConfigRootPath}'; choose an output path outside the authoring root";
        }

        if (HasConfigsSegment(realOutput) || HasConfigsSegment(full))
        {
            return $"option '{option}' path '{path}' resolves under a 'configs' directory; RadarFitter never writes under configs/";
        }

        return null;
    }

    private static bool PathEquals(string left, string right) => string.Equals(left, right, StringComparison.OrdinalIgnoreCase);

    private static bool HasConfigsSegment(string path)
    {
        string[] segments = path.Split([Path.DirectorySeparatorChar, Path.AltDirectorySeparatorChar], StringSplitOptions.RemoveEmptyEntries);
        foreach (string segment in segments)
        {
            if (string.Equals(segment, "configs", StringComparison.OrdinalIgnoreCase))
            {
                return true;
            }
        }

        return false;
    }

    /// <summary>
    /// Resolves symlinks and junctions in existing components of a full path so guard checks compare real
    /// targets. Non-existing trailing components are appended to the resolved parent. Returns null when the
    /// link chain is too deep or unreadable, which the output guard treats as an unacceptable path.
    /// </summary>
    private static string? TryResolveRealPath(string fullPath)
    {
        try
        {
            string current = Path.GetFullPath(fullPath);
            for (int pass = 0; pass < 32; pass++)
            {
                string next = ResolveExistingLinksOnce(current);
                if (string.Equals(next, current, StringComparison.Ordinal))
                {
                    return next;
                }

                current = next;
            }

            return null;
        }
        catch (Exception error) when (error is IOException or UnauthorizedAccessException or ArgumentException or NotSupportedException or PathTooLongException)
        {
            return null;
        }
    }

    private static string ResolveExistingLinksOnce(string fullPath)
    {
        string? root = Path.GetPathRoot(fullPath);
        if (string.IsNullOrEmpty(root))
        {
            return fullPath;
        }

        string[] parts = fullPath[root.Length..].Split([Path.DirectorySeparatorChar, Path.AltDirectorySeparatorChar], StringSplitOptions.RemoveEmptyEntries);
        string current = root;
        for (int i = 0; i < parts.Length; i++)
        {
            string candidate = Path.Combine(current, parts[i]);
            FileSystemInfo? info = TryGetFileSystemInfo(candidate);
            if (info is null)
            {
                string? danglingTarget = TryGetLinkTarget(candidate);
                if (danglingTarget is not null)
                {
                    current = Path.GetFullPath(danglingTarget, Path.GetDirectoryName(candidate) ?? current);
                    for (int j = i + 1; j < parts.Length; j++)
                    {
                        current = Path.Combine(current, parts[j]);
                    }

                    return Path.GetFullPath(current);
                }

                current = candidate;
                for (int j = i + 1; j < parts.Length; j++)
                {
                    current = Path.Combine(current, parts[j]);
                }

                return Path.GetFullPath(current);
            }

            FileSystemInfo? target;
            try
            {
                target = info.ResolveLinkTarget(returnFinalTarget: true);
            }
            catch (Exception error) when (error is IOException or UnauthorizedAccessException or NotSupportedException or ArgumentException)
            {
                target = null;
            }

            if (target is null)
            {
                // A dangling file link may fail full target resolution; its raw link target still tells us where
                // a write would land, so resolve that path (the next pass walks its existing prefix).
                string? rawTarget;
                try
                {
                    rawTarget = info.LinkTarget;
                }
                catch (Exception error) when (error is IOException or UnauthorizedAccessException or NotSupportedException or ArgumentException)
                {
                    rawTarget = null;
                }

                if (!string.IsNullOrEmpty(rawTarget))
                {
                    current = Path.GetFullPath(rawTarget, Path.GetDirectoryName(candidate) ?? current);
                    continue;
                }
            }

            current = target is not null ? Path.GetFullPath(target.FullName) : candidate;
        }

        return Path.GetFullPath(current);
    }

    private static FileSystemInfo? TryGetFileSystemInfo(string path)
    {
        try
        {
            FileAttributes attributes = File.GetAttributes(path);
            return (attributes & FileAttributes.Directory) != 0 ? new DirectoryInfo(path) : new FileInfo(path);
        }
        catch (Exception error) when (error is FileNotFoundException or DirectoryNotFoundException)
        {
            return null;
        }
        catch (Exception error) when (error is IOException or UnauthorizedAccessException)
        {
            return null;
        }
    }

    private static string? TryGetLinkTarget(string path)
    {
        try
        {
            string? target = new FileInfo(path).LinkTarget;
            if (!string.IsNullOrEmpty(target))
            {
                return target;
            }
        }
        catch (Exception error) when (error is IOException or UnauthorizedAccessException or ArgumentException or NotSupportedException)
        {
            // Not a readable file link; try the directory view for a junction or dangling directory link.
        }

        try
        {
            string? target = new DirectoryInfo(path).LinkTarget;
            if (!string.IsNullOrEmpty(target))
            {
                return target;
            }
        }
        catch (Exception error) when (error is IOException or UnauthorizedAccessException or ArgumentException or NotSupportedException)
        {
            // Not a readable directory link either.
        }

        return null;
    }

    private static bool IsSameOrUnder(string fullPath, string directory)
    {
        string relative = Path.GetRelativePath(directory, fullPath);
        return relative == "." ||
            (!Path.IsPathRooted(relative) && relative != ".." &&
                !relative.StartsWith(".." + Path.DirectorySeparatorChar, StringComparison.Ordinal) &&
                !relative.StartsWith(".." + Path.AltDirectorySeparatorChar, StringComparison.Ordinal));
    }

    /// <summary>
    /// Writes the requested fit outputs as one best-effort transaction: both documents are rendered and staged
    /// in their destination directories first, then each staged file replaces its target. If staging or either
    /// commit fails, already-committed targets are rolled back (new files removed, pre-existing files restored
    /// from hidden backups) and temporary files are removed before the original exception propagates as exit 1.
    /// </summary>
    private static (string? ReportPath, string? JsonPath) WriteFitOutputs(string? outReport, string? outJson, string reportContent, string jsonContent)
    {
        var staged = new List<(string FinalPath, string StagePath)>();
        string? reportFinal = null;
        string? jsonFinal = null;
        try
        {
            if (!string.IsNullOrWhiteSpace(outReport))
            {
                (reportFinal, string stage) = StageOutput(outReport, reportContent);
                staged.Add((reportFinal, stage));
            }

            if (!string.IsNullOrWhiteSpace(outJson))
            {
                (jsonFinal, string stage) = StageOutput(outJson, jsonContent);
                staged.Add((jsonFinal, stage));
            }

            var committed = new List<(string FinalPath, string? BackupPath)>();
            try
            {
                foreach ((string finalPath, string stagePath) in staged)
                {
                    string? backupPath = null;
                    bool backedUp = false;
                    try
                    {
                        // Directory targets fail at commit time (after staging and any earlier commits), so
                        // the rollback below removes/restores the first output instead of leaving it behind.
                        if (Directory.Exists(finalPath))
                        {
                            throw new IOException($"cannot write report output '{finalPath}': a directory exists at that path");
                        }

                        if (File.Exists(finalPath))
                        {
                            backupPath = Path.Combine(
                                Path.GetDirectoryName(finalPath) ?? ".",
                                "." + Path.GetFileName(finalPath) + ".radarfit-backup-" + Guid.NewGuid().ToString("N"));
                            File.Move(finalPath, backupPath);
                            backedUp = true;
                        }

                        File.Move(stagePath, finalPath, overwrite: true);
                        committed.Add((finalPath, backupPath));
                    }
                    catch
                    {
                        if (backedUp && backupPath is not null && File.Exists(backupPath))
                        {
                            try
                            {
                                File.Move(backupPath, finalPath, overwrite: true);
                            }
                            catch (Exception restoreError) when (restoreError is IOException or UnauthorizedAccessException)
                            {
                                // Keep the original failure as the reported error; best-effort restore only.
                            }
                        }

                        throw;
                    }
                }
            }
            catch
            {
                for (int i = committed.Count - 1; i >= 0; i--)
                {
                    (string finalPath, string? backupPath) = committed[i];
                    try
                    {
                        if (File.Exists(finalPath))
                        {
                            File.Delete(finalPath);
                        }

                        if (backupPath is not null && File.Exists(backupPath))
                        {
                            File.Move(backupPath, finalPath, overwrite: true);
                        }
                    }
                    catch (Exception rollbackError) when (rollbackError is IOException or UnauthorizedAccessException)
                    {
                        // Keep the original failure as the reported error; best-effort rollback only.
                    }
                }

                throw;
            }

            foreach ((_, string? backupPath) in committed)
            {
                if (backupPath is null)
                {
                    continue;
                }

                try
                {
                    if (File.Exists(backupPath))
                    {
                        File.Delete(backupPath);
                    }
                }
                catch (Exception cleanupError) when (cleanupError is IOException or UnauthorizedAccessException)
                {
                    // The new reports are committed; a leftover hidden backup is preferable to failing the fit.
                }
            }

            return (reportFinal, jsonFinal);
        }
        finally
        {
            foreach ((_, string stagePath) in staged)
            {
                try
                {
                    if (File.Exists(stagePath))
                    {
                        File.Delete(stagePath);
                    }
                }
                catch (Exception cleanupError) when (cleanupError is IOException or UnauthorizedAccessException)
                {
                    // Best-effort cleanup of a staging file.
                }
            }
        }
    }

    private static (string FinalPath, string StagePath) StageOutput(string path, string content)
    {
        string finalPath = Path.GetFullPath(path);
        string directory = Path.GetDirectoryName(finalPath) ?? ".";
        if (!Directory.Exists(directory))
        {
            Directory.CreateDirectory(directory);
        }

        string stagePath = Path.Combine(
            directory,
            "." + Path.GetFileName(finalPath) + ".radarfit-stage-" + Guid.NewGuid().ToString("N"));
        try
        {
            File.WriteAllText(stagePath, content, new UTF8Encoding(encoderShouldEmitUTF8Identifier: false));
        }
        catch
        {
            try
            {
                if (File.Exists(stagePath))
                {
                    File.Delete(stagePath);
                }
            }
            catch (Exception cleanupError) when (cleanupError is IOException or UnauthorizedAccessException)
            {
                // Best-effort cleanup of a partially written staging file.
            }

            throw;
        }

        return (finalPath, stagePath);
    }

    private static FitReport BuildReport(
        FitSpec spec,
        RadarSource source,
        string command,
        double[] initialValues,
        EvaluationResult initialResult,
        double[]? fittedValues,
        EvaluationResult? fittedResult,
        RunMetadata metadata,
        List<ReportWarning> warnings)
    {
        bool isFit = fittedValues is not null && fittedResult is not null;
        if (initialResult.Anchors.Count != spec.Anchors.Count)
        {
            throw new InvalidOperationException("evaluator returned a mismatched number of anchor results");
        }

        var parameterRows = new List<ParameterReportRow>(spec.Parameters.Count);
        for (int i = 0; i < spec.Parameters.Count; i++)
        {
            FitParameter parameter = spec.Parameters[i];
            double? fitted = isFit ? fittedValues![i] : null;
            parameterRows.Add(new ParameterReportRow
            {
                Path = parameter.Path,
                Scale = parameter.Scale == ParameterScale.Log10 ? "log10" : "linear",
                Min = parameter.Min,
                Max = parameter.Max,
                Initial = initialValues[i],
                Fitted = fitted,
                AtBound = fitted.HasValue ? parameter.IsAtBound(fitted.Value) : null,
                BoundSide = fitted.HasValue ? parameter.BoundSide(fitted.Value) : null,
            });
        }

        var anchorRows = new List<AnchorReportRow>(spec.Anchors.Count);
        for (int i = 0; i < spec.Anchors.Count; i++)
        {
            FitAnchor anchor = spec.Anchors[i];
            AnchorResult initial = initialResult.Anchors[i];
            AnchorResult? fitted = fittedResult is null ? null : fittedResult.Anchors[i];
            double initialResidual = anchor.ComputeResidual(initial.SimValue);
            anchorRows.Add(new AnchorReportRow
            {
                Id = anchor.Id,
                Kind = anchor.KindName,
                RadarMode = anchor.RadarModeName,
                PrfRegime = anchor.PrfRegime.HasValue ? anchor.PrfRegimeName : null,
                Geometry = anchor.GeometryName,
                Weight = anchor.Weight,
                Metric = anchor.MetricName,
                Bound = anchor.BoundKind switch
                {
                    TargetBoundKind.Equality => "equality",
                    TargetBoundKind.UpperBound => "upper",
                    TargetBoundKind.LowerBound => "lower",
                    _ => "equality",
                },
                RlTarget = anchor.ConstraintValue,
                RlTargetDisplay = anchor.FormatTarget(),
                Tolerance = anchor.Tolerance,
                InitialSim = initial.SimValue,
                InitialResidual = initialResidual,
                InitialAdditionalLoss = initial.AdditionalLoss,
                InitialNote = initial.Note ?? string.Empty,
                FittedSim = fitted?.SimValue,
                FittedResidual = fitted is not null ? anchor.ComputeResidual(fitted.SimValue) : null,
                FittedAdditionalLoss = fitted?.AdditionalLoss,
                FittedNote = fitted?.Note ?? string.Empty,
            });
        }

        IReadOnlyList<KeyValuePair<string, string>> supportingDefaults = isFit
            ? source.GetSupportingPatchValues(spec.Parameters, fittedValues!)
            : [];
        string patch = isFit
            ? ReportWriter.BuildYamlPatch(spec.Parameters, fittedValues!, spec.Seed, fittedResult!.Loss, spec.RadarYaml, supportingDefaults)
            : string.Empty;

        return new FitReport
        {
            Command = command,
            SpecPath = spec.SpecPath,
            RadarYaml = spec.RadarYaml,
            RadarYamlPath = source.RadarPath,
            ConfigRoot = spec.ConfigRoot,
            ConfigRootPath = source.ConfigRoot,
            Metadata = metadata,
            IsUnderdetermined = spec.IsUnderdetermined,
            HardwareOverrideUsed = spec.AllowHardwareOverride,
            Warnings = warnings,
            Parameters = parameterRows,
            Anchors = anchorRows,
            YamlPatch = patch,
        };
    }

    private static string RenderValidationSummary(FitSpec spec, RadarSource source, List<ReportWarning> warnings)
    {
        int linear = 0;
        int log10 = 0;
        foreach (FitParameter parameter in spec.Parameters)
        {
            if (parameter.Scale == ParameterScale.Log10)
            {
                log10++;
            }
            else
            {
                linear++;
            }
        }

        var kinds = new Dictionary<string, int>(StringComparer.Ordinal);
        foreach (FitAnchor anchor in spec.Anchors)
        {
            kinds.TryGetValue(anchor.KindName, out int count);
            kinds[anchor.KindName] = count + 1;
        }

        var builder = new StringBuilder();
        builder.Append("RadarFitter validate-spec: OK\n");
        builder.Append("Spec: ").Append(spec.SpecPath).Append('\n');
        builder.Append("Radar YAML: ").Append(spec.RadarYaml).Append(" -> ").Append(source.RadarPath).Append('\n');
        builder.Append("Config root: ").Append(spec.ConfigRoot).Append(" -> ").Append(source.ConfigRoot).Append('\n');
        builder.Append("Mode profiles: ").Append(source.ModeProfileCount.ToString(CultureInfo.InvariantCulture)).Append('\n');
        builder.Append("Seed: ").Append(spec.Seed.ToString(CultureInfo.InvariantCulture))
            .Append("; Trials: ").Append(spec.Trials.ToString(CultureInfo.InvariantCulture))
            .Append("; Optimizer: ").Append(ReportWriter.MethodName(spec.Optimizer.Method))
            .Append(" (max_evaluations=").Append(spec.Optimizer.MaxEvaluations.ToString(CultureInfo.InvariantCulture))
            .Append(", restarts=").Append(spec.Optimizer.Restarts.ToString(CultureInfo.InvariantCulture))
            .Append(", tolerance=").Append(ReportWriter.FormatValue(spec.Optimizer.Tolerance)).Append(")\n");
        builder.Append("Parameters: ").Append(spec.Parameters.Count.ToString(CultureInfo.InvariantCulture))
            .Append(" (linear=").Append(linear.ToString(CultureInfo.InvariantCulture))
            .Append(", log10=").Append(log10.ToString(CultureInfo.InvariantCulture)).Append(")\n");
        builder.Append("Anchors: ").Append(spec.Anchors.Count.ToString(CultureInfo.InvariantCulture)).Append(" (")
            .Append(string.Join(", ", new[]
            {
                "detection_range=" + KindCount(kinds, "detection_range"),
                "pd_at_range=" + KindCount(kinds, "pd_at_range"),
                "firm_track_range=" + KindCount(kinds, "firm_track_range"),
                "track_rms_error=" + KindCount(kinds, "track_rms_error"),
            })).Append(")\n");
        builder.Append("Initial point and base radar bake: OK\n");
        if (warnings.Count == 0)
        {
            builder.Append("Warnings: none\n");
        }
        else
        {
            builder.Append("Warnings:\n");
            foreach (ReportWarning warning in warnings)
            {
                builder.Append("  - warning: ").Append(warning.Message).Append('\n');
            }
        }

        return builder.ToString();
    }

    private static string KindCount(Dictionary<string, int> kinds, string kind) =>
        (kinds.TryGetValue(kind, out int count) ? count : 0).ToString(CultureInfo.InvariantCulture);

    private static void WriteWarnings(TextWriter stderr, List<ReportWarning> warnings)
    {
        foreach (ReportWarning warning in warnings)
        {
            stderr.WriteLine("warning: " + warning.Message);
        }
    }
}
