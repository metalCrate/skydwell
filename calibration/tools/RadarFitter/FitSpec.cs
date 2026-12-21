using System;
using System.Collections.Generic;
using System.Globalization;
using System.IO;
using System.Text.RegularExpressions;
using Calibration.Optimization;
using SimCore.Contracts;
using YamlDotNet.Core;
using YamlDotNet.RepresentationModel;

namespace RadarFitter;

/// <summary>Raised when a <c>*.fit.yaml</c> specification is malformed or violates the hardware freeze policy.</summary>
public sealed class FitSpecException : Exception
{
    public FitSpecException(string message)
        : base(message)
    {
    }

    public FitSpecException(string message, Exception innerException)
        : base(message, innerException)
    {
    }
}

/// <summary>Search-space parameterisation for one fit parameter.</summary>
public enum ParameterScale
{
    Linear,
    Log10,
}

/// <summary>Which simulation metric an anchor measures.</summary>
public enum AnchorKind
{
    DetectionRange,
    PdAtRange,
    FirmTrackRange,
    TrackRmsError,
}

/// <summary>Line-of-sight geometry between the radar platform and the target.</summary>
public enum RadarGeometry
{
    LookUp,
    LookDown,
}

/// <summary>How the simulated metric is compared with the RL target.</summary>
public enum TargetBoundKind
{
    Equality,
    UpperBound,
    LowerBound,
}

/// <summary>
/// Hardware freeze policy. Published <c>[SOURCE]</c> hardware values are refused by default;
/// only explicitly listed <c>[DERIVE]</c>/<c>[MODEL]</c> parameters may be optimized.
/// </summary>
public static class HardwarePolicy
{
    // Matched against every path segment (after stripping any [i] index), at top level or
    // under mode_profiles[i]. A segment also matches when it ends with "_<key>" so that
    // prefixed hardware variants cannot slip through the denylist.
    private static readonly string[] FrozenKeys =
    [
        "peak_power_w",
        "center_frequency_hz",
        "bandwidth_hz",
        "prf_hz",
        "pulse_width_s",
        "hop_set_size",
        "mainlobe_gain_lin",
        "half_beamwidth_rad",
        "azimuth_half_width_rad",
        "elevation_half_width_rad",
        "bar_count",
        "mechanical_slew_rate_radps",
        "total_tr_modules",
        "max_tracks",
        "kind",
    ];

    // Tunables addressed by their final key anywhere in the radar document (including
    // mode_profiles[i].waveform.system_loss_lin and receiver.antenna.sidelobe_gain_lin).
    private static readonly string[] TunableLeafKeys =
    [
        "system_loss_lin",
        "noise_figure_lin",
        "min_detectable_signal_w",
        "sidelobe_gain_lin",
        "dwell_budget_s_per_sec",
        "nominal_dwell_s",
        "ram_dwell_s",
        "search_rate_hz",
        "track_rate_hz",
        "terminal_stt_rate_hz",
    ];

    // Tunables addressed relative to the radar root (or the profile root under mode_profiles[i]).
    private static readonly string[] TunableTrackerPaths =
    [
        "tracker.alpha_gain",
        "tracker.beta_gain",
        "tracker.gate_gamma",
        "tracker.coast_threshold_s",
        "tracker.drop_threshold_s",
        "tracker.accel_decay_tau_s",
    ];

    private static readonly string[] TunablePrefixes =
    [
        "front_end.",
        "ccm.",
        "tracker.imm.",
    ];

    private static readonly Regex PathSegmentPattern = new(
        "^[a-z][a-z0-9_]*(?:\\[[0-9]+\\])?$",
        RegexOptions.CultureInvariant | RegexOptions.Compiled);

    /// <summary>Returns the frozen hardware key matched by <paramref name="path"/>, or null when none matches.</summary>
    public static string? FrozenHardwareKey(string path)
    {
        foreach (string segment in path.Split('.'))
        {
            string name = StripIndex(segment);
            foreach (string key in FrozenKeys)
            {
                if (string.Equals(name, key, StringComparison.Ordinal) ||
                    name.EndsWith("_" + key, StringComparison.Ordinal))
                {
                    return key;
                }
            }
        }

        return null;
    }

    /// <summary>Returns true when <paramref name="path"/> may be optimized without a hardware override.</summary>
    public static bool IsTunable(string path)
    {
        if (!TrySplitPath(path, out string[] segments, out _))
        {
            return false;
        }

        string tail = StripProfilePrefix(segments, out bool _);
        if (tail.Length == 0)
        {
            return false;
        }

        foreach (string prefix in TunablePrefixes)
        {
            if (tail.StartsWith(prefix, StringComparison.Ordinal))
            {
                return true;
            }
        }

        foreach (string trackerPath in TunableTrackerPaths)
        {
            if (string.Equals(tail, trackerPath, StringComparison.Ordinal))
            {
                return true;
            }
        }

        int lastDot = tail.LastIndexOf('.');
        string leaf = lastDot < 0 ? tail : tail[(lastDot + 1)..];
        foreach (string key in TunableLeafKeys)
        {
            if (string.Equals(leaf, key, StringComparison.Ordinal))
            {
                return true;
            }
        }

        return false;
    }

    /// <summary>Validates syntax and the hardware freeze policy for one parameter path.</summary>
    public static void ValidateParameterPath(string path, bool allowHardwareOverride)
    {
        if (string.IsNullOrWhiteSpace(path))
        {
            throw new FitSpecException("parameter path must be a non-empty string");
        }

        if (!TrySplitPath(path, out _, out string? syntaxError))
        {
            throw new FitSpecException($"invalid parameter path '{path}': {syntaxError}");
        }

        string? frozenKey = FrozenHardwareKey(path);
        if (frozenKey is not null)
        {
            if (allowHardwareOverride)
            {
                return;
            }

            throw new FitSpecException(
                $"hardware freeze: parameter '{path}' targets frozen [SOURCE] hardware field '{frozenKey}'. " +
                "Refusing to optimize published radar hardware by default; pass --allow-hardware-override only for a " +
                "deliberate hardware study.");
        }

        if (!IsTunable(path))
        {
            throw new FitSpecException(
                $"parameter '{path}' is not an allowed [DERIVE]/[MODEL] tunable. " +
                "Allowed tunables: system_loss_lin, noise_figure_lin, min_detectable_signal_w, sidelobe_gain_lin, " +
                "dwell_budget_s_per_sec, nominal_dwell_s, ram_dwell_s, search_rate_hz, track_rate_hz, " +
                "terminal_stt_rate_hz, front_end.*, ccm.*, tracker.{alpha_gain,beta_gain,gate_gamma,coast_threshold_s," +
                "drop_threshold_s,accel_decay_tau_s}, tracker.imm.* (at top level or under mode_profiles[i]).");
        }
    }

    internal static bool TrySplitPath(string path, out string[] segments, out string? error)
    {
        segments = path.Split('.');
        error = null;
        for (int i = 0; i < segments.Length; i++)
        {
            string segment = segments[i];
            if (segment.Length == 0)
            {
                error = "empty path segment";
                return false;
            }

            if (!PathSegmentPattern.IsMatch(segment))
            {
                error = $"invalid segment '{segment}' (expected lower_snake_case, optional [index] only on mode_profiles)";
                return false;
            }

            int bracket = segment.IndexOf('[', StringComparison.Ordinal);
            if (bracket >= 0 && !string.Equals(segment[..bracket], "mode_profiles", StringComparison.Ordinal))
            {
                error = $"indexing is only supported on 'mode_profiles', not '{segment}'";
                return false;
            }
        }

        return true;
    }

    internal static string StripIndex(string segment)
    {
        int bracket = segment.IndexOf('[', StringComparison.Ordinal);
        return bracket < 0 ? segment : segment[..bracket];
    }

    internal static int ParseIndex(string segment)
    {
        int bracket = segment.IndexOf('[', StringComparison.Ordinal);
        if (bracket < 0)
        {
            return -1;
        }

        string digits = segment[(bracket + 1)..^1];
        return int.TryParse(digits, NumberStyles.None, CultureInfo.InvariantCulture, out int index) ? index : -1;
    }

    // Removes an optional leading "mode_profiles[i]." and returns the remainder relative to the
    // profile root. A bare "mode_profiles[i]" has an empty tail.
    internal static string StripProfilePrefix(string[] segments, out bool indexed)
    {
        indexed = false;
        if (segments.Length == 0)
        {
            return string.Empty;
        }

        if (!segments[0].StartsWith("mode_profiles[", StringComparison.Ordinal))
        {
            return string.Join('.', segments);
        }

        indexed = true;
        return segments.Length == 1 ? string.Empty : string.Join('.', segments, 1, segments.Length - 1);
    }
}

/// <summary>One bounded tunable parameter; the optimizer works in normalised units u in [0, 1].</summary>
public sealed class FitParameter
{
    public required string Path { get; init; }

    public required double Min { get; init; }

    public required double Max { get; init; }

    public required ParameterScale Scale { get; init; }

    /// <summary>Maps a normalised coordinate u (clamped to [0, 1]) into the physical parameter value.</summary>
    public double FromUnit(double u)
    {
        double clamped = Math.Clamp(u, 0.0, 1.0);
        if (Scale == ParameterScale.Log10)
        {
            double logMin = Math.Log10(Min);
            double logMax = Math.Log10(Max);
            double value = Math.Pow(10.0, logMin + (clamped * (logMax - logMin)));
            return Math.Clamp(value, Min, Max);
        }

        return Math.Clamp(Min + (clamped * (Max - Min)), Min, Max);
    }

    /// <summary>Maps a physical value (clamped into [min, max]) back to its normalised coordinate.</summary>
    public double ToUnit(double value)
    {
        double clamped = Math.Clamp(value, Min, Max);
        if (Scale == ParameterScale.Log10)
        {
            double logMin = Math.Log10(Min);
            double logMax = Math.Log10(Max);
            return Math.Clamp((Math.Log10(clamped) - logMin) / (logMax - logMin), 0.0, 1.0);
        }

        return Math.Clamp((clamped - Min) / (Max - Min), 0.0, 1.0);
    }

    /// <summary>True when the physical value lies within 1e-6 of either bound (in normalised space).</summary>
    public bool IsAtBound(double value)
    {
        double u = ToUnit(value);
        return u <= 1.0e-6 || u >= 1.0 - 1.0e-6;
    }

    /// <summary>Returns "min" or "max" when <paramref name="value"/> sits on that bound, otherwise null.</summary>
    public string? BoundSide(double value)
    {
        double u = ToUnit(value);
        if (u <= 1.0e-6)
        {
            return "min";
        }

        if (u >= 1.0 - 1.0e-6)
        {
            return "max";
        }

        return null;
    }
}

/// <summary>One RL performance anchor and the runner parameters needed to reproduce it.</summary>
public sealed class FitAnchor
{
    public required int Index { get; init; }

    public required string Id { get; init; }

    public required AnchorKind Kind { get; init; }

    public required RfRadarMode RadarMode { get; init; }

    /// <summary>Optional PRF-regime override; null means the radar's own configured regime is used.</summary>
    public RfPrfRegime? PrfRegime { get; init; }

    public required RadarGeometry Geometry { get; init; }

    public required double RadarAltM { get; init; }

    public required double TargetAltM { get; init; }

    public required double TargetRcsM2 { get; init; }

    public required double TargetSpeedMps { get; init; }

    public required double TargetAspectDeg { get; init; }

    public byte SwerlingCase { get; init; } = 1;

    public double Weight { get; init; } = 1.0;

    // detection_range only: the Pd at which the crossing range is measured.
    public double? TargetPd { get; init; }

    // detection_range and firm_track_range: bracket and expected crossing range.
    public double? RangeMinM { get; init; }

    public double? RangeMaxM { get; init; }

    // pd_at_range and track_rms_error: the fixed range of the measurement.
    public double? RangeM { get; init; }

    // firm_track_range only.
    public double? MaxScanTimeS { get; init; }

    public double? RequiredFirmFraction { get; init; }

    // track_rms_error only.
    public double? TargetManeuverG { get; init; }

    public double? DurationS { get; init; }

    /// <summary>Normalisation scale for the residual (metres for range/RMS anchors, probability for Pd anchors).</summary>
    public required double Tolerance { get; init; }

    public required TargetBoundKind BoundKind { get; init; }

    /// <summary>The RL target for equality anchors.</summary>
    public double? ExpectedValue { get; init; }

    /// <summary>The RL target for lower-bound anchors (simulated value must be at least this).</summary>
    public double? MinValue { get; init; }

    /// <summary>The RL target for upper-bound anchors (simulated value must be at most this).</summary>
    public double? MaxValue { get; init; }

    /// <summary>True when the anchor compares a range in metres rather than a probability.</summary>
    public bool MetricIsRange => Kind is AnchorKind.DetectionRange or AnchorKind.FirmTrackRange or AnchorKind.TrackRmsError;

    /// <summary>Name of the simulated metric: "range_m", "pd", or "pos_rms_m".</summary>
    public string MetricName => Kind switch
    {
        AnchorKind.PdAtRange => "pd",
        AnchorKind.TrackRmsError => "pos_rms_m",
        _ => "range_m",
    };

    /// <summary>Short unit label for the metric: "m" or "Pd".</summary>
    public string MetricUnit => Kind == AnchorKind.PdAtRange ? "Pd" : "m";

    /// <summary>Display name of the anchor kind as authored in YAML.</summary>
    public string KindName => Kind switch
    {
        AnchorKind.DetectionRange => "detection_range",
        AnchorKind.PdAtRange => "pd_at_range",
        AnchorKind.FirmTrackRange => "firm_track_range",
        AnchorKind.TrackRmsError => "track_rms_error",
        _ => "unknown",
    };

    /// <summary>Display name of the radar mode as authored in YAML.</summary>
    public string RadarModeName => RadarMode.ToString().ToLowerInvariant();

    /// <summary>Display name of the PRF regime as authored in YAML, or "radar default" when not overridden.</summary>
    public string PrfRegimeName => PrfRegime switch
    {
        RfPrfRegime.Lprf => "lprf",
        RfPrfRegime.Mprf => "mprf",
        RfPrfRegime.Hprf => "hprf",
        RfPrfRegime.Cw => "cw",
        _ => "radar default",
    };

    /// <summary>Display name of the geometry as authored in YAML.</summary>
    public string GeometryName => Geometry == RadarGeometry.LookDown ? "look_down" : "look_up";

    /// <summary>The single RL target value used in the loss, regardless of constraint kind.</summary>
    public double ConstraintValue => BoundKind switch
    {
        TargetBoundKind.Equality => ExpectedValue ?? throw new InvalidOperationException("Equality anchor is missing its expected value."),
        TargetBoundKind.UpperBound => MaxValue ?? throw new InvalidOperationException("Upper-bound anchor is missing its max value."),
        TargetBoundKind.LowerBound => MinValue ?? throw new InvalidOperationException("Lower-bound anchor is missing its min value."),
        _ => throw new InvalidOperationException("Unknown bound kind."),
    };

    /// <summary>Formats the RL target as it appears in reports, e.g. "74080 m" or "&lt;= 0.05 Pd".</summary>
    public string FormatTarget()
    {
        string value = ConstraintValue.ToString("0.######", CultureInfo.InvariantCulture);
        string unit = MetricUnit;
        return BoundKind switch
        {
            TargetBoundKind.Equality => MetricIsRange ? $"{value} {unit}" : $"{value} {unit}",
            TargetBoundKind.UpperBound => $"<= {value} {unit}",
            TargetBoundKind.LowerBound => $">= {value} {unit}",
            _ => value,
        };
    }

    /// <summary>
    /// Computes the signed normalised residual e for the weighted squared loss:
    /// equality e=(sim-expected)/tolerance; upper e=max(0,sim-max)/tolerance;
    /// lower e=max(0,min-sim)/tolerance.
    /// </summary>
    public double ComputeResidual(double simulated)
    {
        if (!double.IsFinite(simulated))
        {
            return double.PositiveInfinity;
        }

        return BoundKind switch
        {
            TargetBoundKind.Equality => (simulated - ConstraintValue) / Tolerance,
            TargetBoundKind.UpperBound => Math.Max(0.0, simulated - ConstraintValue) / Tolerance,
            TargetBoundKind.LowerBound => Math.Max(0.0, ConstraintValue - simulated) / Tolerance,
            _ => double.PositiveInfinity,
        };
    }

    /// <summary>Weighted squared residual e^2 * weight for this anchor (excluding evaluator smoothing penalties).</summary>
    public double ComputeLoss(double simulated)
    {
        double residual = ComputeResidual(simulated);
        double loss = Weight * residual * residual;
        return double.IsFinite(loss) ? loss : double.PositiveInfinity;
    }
}

/// <summary>A validated, immutable fit specification loaded from a <c>*.fit.yaml</c> file.</summary>
public sealed class FitSpec
{
    /// <summary>Full path of the loaded spec file (or a descriptive empty value for in-memory parses).</summary>
    public string SpecPath { get; init; } = string.Empty;

    /// <summary>The radar YAML path exactly as authored in the spec.</summary>
    public string RadarYaml { get; init; } = string.Empty;

    /// <summary>Resolved absolute path of the radar YAML asset to calibrate.</summary>
    public string RadarYamlPath { get; init; } = string.Empty;

    /// <summary>The config root exactly as authored in the spec.</summary>
    public string ConfigRoot { get; init; } = "configs";

    /// <summary>Resolved absolute path of the config/component authoring root.</summary>
    public string ConfigRootPath { get; init; } = string.Empty;

    public ulong Seed { get; init; } = 123456789UL;

    public int Trials { get; init; } = 80;

    /// <summary>Optimizer settings; defaults are hybrid / 160 evaluations / 2 restarts / 1e-4 tolerance.</summary>
    public OptimizerOptions Optimizer { get; init; } = new();

    public IReadOnlyList<FitParameter> Parameters { get; init; } = [];

    public IReadOnlyList<FitAnchor> Anchors { get; init; } = [];

    /// <summary>True when the spec was loaded with the explicit hardware-override escape hatch.</summary>
    public bool AllowHardwareOverride { get; init; }

    /// <summary>True when there are more parameters than anchors; the fit is not uniquely determined.</summary>
    public bool IsUnderdetermined => Parameters.Count > Anchors.Count;

    /// <summary>Validation warnings that apply before any simulation is run.</summary>
    public IReadOnlyList<string> Warnings { get; init; } = [];

    /// <summary>True when at least one spec warning is present.</summary>
    public bool HasWarnings => Warnings.Count > 0;
}

/// <summary>Strict YAML loader and validator for <c>*.fit.yaml</c> calibration specifications.</summary>
public static class FitSpecLoader
{
    private const string DefaultConfigRoot = "configs";
    private const ulong DefaultSeed = 123456789UL;
    private const int DefaultTrials = 80;
    private const int DefaultMaxEvaluations = 160;
    private const int DefaultRestarts = 2;
    private const double DefaultTolerance = 1.0e-4;

    private static readonly string[] TopLevelKeys =
        ["radar_yaml", "config_root", "seed", "trials", "optimizer", "parameters", "anchors"];

    private static readonly string[] OptimizerKeys = ["method", "max_evaluations", "restarts", "tolerance"];

    private static readonly string[] ParameterKeys = ["path", "min", "max", "scale"];

    private static readonly string[] CommonAnchorKeys =
    [
        "id", "kind", "radar_mode", "prf_regime", "geometry", "radar_alt_m", "target_alt_m",
        "target_rcs_m2", "target_speed_mps", "target_aspect_deg", "weight",
    ];

    private static readonly string[] DetectionRangeKeys =
        ["swerling_case", "target_pd", "expected_range_m", "range_min_m", "range_max_m", "tolerance_m"];

    private static readonly string[] PdAtRangeKeys =
        ["range_m", "swerling_case", "expected_pd", "min_pd", "max_pd", "tolerance_pd"];

    private static readonly string[] FirmTrackRangeKeys =
        ["max_scan_time_s", "required_firm_fraction", "expected_range_m", "range_min_m", "range_max_m", "tolerance_m"];

    private static readonly string[] TrackRmsErrorKeys =
        ["range_m", "target_maneuver_g", "duration_s", "expected_pos_rms_m", "min_pos_rms_m", "max_pos_rms_m", "tolerance_m"];

    private static readonly Regex IdPattern = new(
        "^[A-Za-z0-9][A-Za-z0-9_.-]*$",
        RegexOptions.CultureInvariant | RegexOptions.Compiled);

    /// <summary>Loads and validates a fit spec from disk. Throws <see cref="FitSpecException"/> on any violation.</summary>
    public static FitSpec Load(string specPath, bool allowHardwareOverride = false, string? baseDirectory = null)
    {
        if (string.IsNullOrWhiteSpace(specPath))
        {
            throw new FitSpecException("a fit spec path is required");
        }

        string baseDir = Path.GetFullPath(baseDirectory ?? Environment.CurrentDirectory);
        string fullSpecPath;
        try
        {
            fullSpecPath = Path.IsPathRooted(specPath) ? Path.GetFullPath(specPath) : Path.GetFullPath(specPath, baseDir);
        }
        catch (Exception error) when (error is ArgumentException or NotSupportedException or PathTooLongException)
        {
            throw new FitSpecException($"invalid fit spec path '{specPath}': {error.Message}", error);
        }

        string text;
        try
        {
            text = File.ReadAllText(fullSpecPath);
        }
        catch (Exception error) when (error is IOException or UnauthorizedAccessException)
        {
            throw new FitSpecException($"unable to read fit spec '{fullSpecPath}': {error.Message}", error);
        }

        return Parse(text, fullSpecPath, allowHardwareOverride, baseDir);
    }

    /// <summary>Parses and validates fit spec YAML text. <paramref name="specPath"/> is used for messages and relative path resolution.</summary>
    public static FitSpec Parse(string yaml, string specPath, bool allowHardwareOverride = false, string? baseDirectory = null)
    {
        if (yaml is null)
        {
            throw new FitSpecException("fit spec YAML text is required");
        }

        string baseDir = Path.GetFullPath(baseDirectory ?? Environment.CurrentDirectory);
        string fullSpecPath;
        try
        {
            fullSpecPath = Path.IsPathRooted(specPath) ? Path.GetFullPath(specPath) : Path.GetFullPath(specPath, baseDir);
        }
        catch (Exception error) when (error is ArgumentException or NotSupportedException or PathTooLongException)
        {
            fullSpecPath = Path.Combine(baseDir, "spec.fit.yaml");
            _ = error;
        }

        YamlMappingNode rootNode = ParseRootMapping(yaml, fullSpecPath);
        var root = new SpecMapping(rootNode, $"fit spec '{fullSpecPath}'");
        root.RequireOnly(TopLevelKeys);

        string radarYaml = root.RequireNonEmptyString("radar_yaml");
        string configRoot = root.OptionalNonEmptyString("config_root", DefaultConfigRoot);
        ulong seed = root.OptionalULong("seed", DefaultSeed);
        int trials = root.OptionalInt("trials", DefaultTrials);
        if (trials < 10 || trials > 2000)
        {
            throw new FitSpecException($"'trials' must be in [10, 2000], got {trials}");
        }

        OptimizerOptions optimizer = ParseOptimizer(root, fullSpecPath);
        List<FitParameter> parameters = ParseParameters(root, allowHardwareOverride);
        List<FitAnchor> anchors = ParseAnchors(root);

        string specDir = Path.GetDirectoryName(fullSpecPath) ?? baseDir;
        string radarPath = ResolveInputPath(radarYaml, baseDir, specDir, "radar_yaml", wantDirectory: false);
        string configRootPath = ResolveInputPath(configRoot, baseDir, specDir, "config_root", wantDirectory: true);

        var warnings = new List<string>();
        if (parameters.Count > anchors.Count)
        {
            warnings.Add(
                $"underdetermined: {parameters.Count} parameters > {anchors.Count} anchors; the solution is not unique. " +
                "Add RL anchors or freeze parameters before trusting individual fitted values.");
        }

        if (allowHardwareOverride)
        {
            var overridden = new List<string>();
            foreach (FitParameter parameter in parameters)
            {
                if (HardwarePolicy.FrozenHardwareKey(parameter.Path) is not null)
                {
                    overridden.Add(parameter.Path);
                }
            }

            if (overridden.Count > 0)
            {
                warnings.Add(
                    "hardware override enabled: optimizing frozen [SOURCE] hardware field(s): " +
                    string.Join(", ", overridden) + ". Do not commit such values without explicit provenance review.");
            }
        }

        return new FitSpec
        {
            SpecPath = fullSpecPath,
            RadarYaml = radarYaml,
            RadarYamlPath = radarPath,
            ConfigRoot = configRoot,
            ConfigRootPath = configRootPath,
            Seed = seed,
            Trials = trials,
            Optimizer = optimizer,
            Parameters = parameters,
            Anchors = anchors,
            AllowHardwareOverride = allowHardwareOverride,
            Warnings = warnings,
        };
    }

    private static OptimizerOptions ParseOptimizer(SpecMapping root, string specPath)
    {
        SpecMapping? map = root.OptionalMapping("optimizer");
        if (map is null)
        {
            return new OptimizerOptions
            {
                Method = OptimizerMethod.Hybrid,
                MaxEvaluations = DefaultMaxEvaluations,
                Restarts = DefaultRestarts,
                Tolerance = DefaultTolerance,
            };
        }

        string context = $"optimizer in '{specPath}'";
        map = new SpecMapping(map.Node, context);
        map.RequireOnly(OptimizerKeys);
        OptimizerMethod method = ParseOptimizerMethod(map.OptionalString("method", "hybrid"), context);
        int maxEvaluations = map.OptionalInt("max_evaluations", DefaultMaxEvaluations);
        if (maxEvaluations < 10 || maxEvaluations > 5000)
        {
            throw new FitSpecException($"'optimizer.max_evaluations' must be in [10, 5000], got {maxEvaluations}");
        }

        int restarts = map.OptionalInt("restarts", DefaultRestarts);
        if (restarts < 0 || restarts > 16)
        {
            throw new FitSpecException($"'optimizer.restarts' must be in [0, 16], got {restarts}");
        }

        double tolerance = map.OptionalDouble("tolerance", DefaultTolerance);
        if (!(tolerance > 0.0))
        {
            throw new FitSpecException($"'optimizer.tolerance' must be a finite number > 0, got {tolerance.ToString("R", CultureInfo.InvariantCulture)}");
        }

        return new OptimizerOptions
        {
            Method = method,
            MaxEvaluations = maxEvaluations,
            Restarts = restarts,
            Tolerance = tolerance,
        };
    }

    private static OptimizerMethod ParseOptimizerMethod(string text, string context) => text switch
    {
        "pattern_search" => OptimizerMethod.PatternSearch,
        "nelder_mead" => OptimizerMethod.NelderMead,
        "hybrid" => OptimizerMethod.Hybrid,
        _ => throw new FitSpecException($"unknown optimizer.method '{text}' in {context}; expected pattern_search, nelder_mead or hybrid"),
    };

    private static List<FitParameter> ParseParameters(SpecMapping root, bool allowHardwareOverride)
    {
        YamlSequenceNode sequence = root.RequireSequence("parameters");
        if (sequence.Children.Count == 0)
        {
            throw new FitSpecException("'parameters' must contain at least one tunable parameter");
        }

        var parameters = new List<FitParameter>();
        var seen = new HashSet<string>(StringComparer.Ordinal);
        for (int index = 0; index < sequence.Children.Count; index++)
        {
            string context = $"parameters[{index}]";
            var map = new SpecMapping(sequence.Children[index], context);
            map.RequireOnly(ParameterKeys);
            string path = map.RequireNonEmptyString("path");
            try
            {
                HardwarePolicy.ValidateParameterPath(path, allowHardwareOverride);
            }
            catch (FitSpecException error)
            {
                throw new FitSpecException($"{context} ('{path}'): {error.Message}", error);
            }

            if (!seen.Add(CanonicalParameterPath(path)))
            {
                throw new FitSpecException($"duplicate parameter path '{path}' in parameters[{index}]");
            }

            double min = map.RequireDouble("min");
            double max = map.RequireDouble("max");
            if (!(min < max))
            {
                throw new FitSpecException($"parameter '{path}': min ({min.ToString("R", CultureInfo.InvariantCulture)}) must be strictly less than max ({max.ToString("R", CultureInfo.InvariantCulture)})");
            }

            ParameterScale scale = ParseScale(map.OptionalString("scale", "linear"), path);
            if (scale == ParameterScale.Log10 && !(min > 0.0))
            {
                throw new FitSpecException($"parameter '{path}': log10 scale requires min > 0 (got {min.ToString("R", CultureInfo.InvariantCulture)})");
            }

            parameters.Add(new FitParameter { Path = path, Min = min, Max = max, Scale = scale });
        }

        return parameters;
    }

    /// <summary>
    /// Canonical spelling of a parameter path for duplicate detection. HardwarePolicy.ParseIndex accepts
    /// leading zeros, so mode_profiles[00] and mode_profiles[0] address the same field and must collide.
    /// </summary>
    private static string CanonicalParameterPath(string path)
    {
        HardwarePolicy.TrySplitPath(path, out string[] segments, out _);
        for (int i = 0; i < segments.Length; i++)
        {
            if (segments[i].StartsWith("mode_profiles[", StringComparison.Ordinal))
            {
                int index = HardwarePolicy.ParseIndex(segments[i]);
                if (index >= 0)
                {
                    segments[i] = "mode_profiles[" + index.ToString(CultureInfo.InvariantCulture) + "]";
                }
            }
        }

        return string.Join('.', segments);
    }

    private static ParameterScale ParseScale(string text, string path) => text switch
    {
        "linear" => ParameterScale.Linear,
        "log10" => ParameterScale.Log10,
        _ => throw new FitSpecException($"parameter '{path}': unknown scale '{text}'; expected linear or log10"),
    };

    private static List<FitAnchor> ParseAnchors(SpecMapping root)
    {
        YamlSequenceNode sequence = root.RequireSequence("anchors");
        if (sequence.Children.Count == 0)
        {
            throw new FitSpecException("'anchors' must contain at least one RL performance anchor");
        }

        var anchors = new List<FitAnchor>();
        var seenIds = new HashSet<string>(StringComparer.Ordinal);
        for (int index = 0; index < sequence.Children.Count; index++)
        {
            string context = $"anchors[{index}]";
            var map = new SpecMapping(sequence.Children[index], context);
            string id = map.RequireNonEmptyString("id");
            if (!IdPattern.IsMatch(id))
            {
                throw new FitSpecException($"{context}: anchor id '{id}' must match [A-Za-z0-9][A-Za-z0-9_.-]*");
            }

            if (!seenIds.Add(id))
            {
                throw new FitSpecException($"{context}: duplicate anchor id '{id}'");
            }

            string at = $"anchor '{id}'";
            string kindText = map.RequireNonEmptyString("kind");
            AnchorKind kind = kindText switch
            {
                "detection_range" => AnchorKind.DetectionRange,
                "pd_at_range" => AnchorKind.PdAtRange,
                "firm_track_range" => AnchorKind.FirmTrackRange,
                "track_rms_error" => AnchorKind.TrackRmsError,
                _ => throw new FitSpecException(
                    $"{at}: unknown anchor kind '{kindText}'; expected detection_range, pd_at_range, firm_track_range or track_rms_error"),
            };

            string[] extraKeys = kind switch
            {
                AnchorKind.DetectionRange => DetectionRangeKeys,
                AnchorKind.PdAtRange => PdAtRangeKeys,
                AnchorKind.FirmTrackRange => FirmTrackRangeKeys,
                AnchorKind.TrackRmsError => TrackRmsErrorKeys,
                _ => [],
            };
            var allowed = new HashSet<string>(CommonAnchorKeys, StringComparer.Ordinal);
            foreach (string key in extraKeys)
            {
                allowed.Add(key);
            }

            map.RequireOnly(allowed, at);

            // Common anchor fields.
            RfRadarMode radarMode = ParseRadarMode(map.RequireNonEmptyString("radar_mode"), at);
            RfPrfRegime? prfRegime = null;
            string? prfText = map.OptionalString("prf_regime", string.Empty);
            if (!string.IsNullOrEmpty(prfText))
            {
                prfRegime = ParsePrfRegime(prfText, at);
            }

            RadarGeometry geometry = ParseGeometry(map.OptionalString("geometry", "look_up"), at);
            double radarAltM = map.RequireDouble("radar_alt_m");
            double targetAltM = map.RequireDouble("target_alt_m");
            double targetRcsM2 = map.RequireDouble("target_rcs_m2");
            double targetSpeedMps = map.RequireDouble("target_speed_mps");
            double targetAspectDeg = map.OptionalDouble("target_aspect_deg", 0.0);
            double weight = map.OptionalDouble("weight", 1.0);
            if (weight <= 0.0)
            {
                throw new FitSpecException($"{at}: 'weight' must be > 0");
            }

            if (radarAltM < 0.0)
            {
                throw new FitSpecException($"{at}: 'radar_alt_m' must be >= 0");
            }

            if (targetAltM < 0.0)
            {
                throw new FitSpecException($"{at}: 'target_alt_m' must be >= 0");
            }

            if (geometry == RadarGeometry.LookDown && radarAltM <= 0.0)
            {
                throw new FitSpecException($"{at}: look_down geometry requires 'radar_alt_m' > 0");
            }

            if (geometry == RadarGeometry.LookUp && targetAltM < radarAltM)
            {
                throw new FitSpecException($"{at}: look_up geometry requires target_alt_m >= radar_alt_m");
            }

            if (geometry == RadarGeometry.LookDown && targetAltM > radarAltM)
            {
                throw new FitSpecException($"{at}: look_down geometry requires target_alt_m <= radar_alt_m");
            }

            if (targetRcsM2 <= 0.0)
            {
                throw new FitSpecException($"{at}: 'target_rcs_m2' must be > 0");
            }

            if (targetSpeedMps <= 0.0)
            {
                throw new FitSpecException($"{at}: 'target_speed_mps' must be > 0");
            }

            if (!double.IsFinite(targetAspectDeg))
            {
                throw new FitSpecException($"{at}: 'target_aspect_deg' must be finite");
            }

            FitAnchor anchor = kind switch
            {
                AnchorKind.DetectionRange => ParseDetectionRange(map, index, id, radarMode, prfRegime, geometry, radarAltM, targetAltM, targetRcsM2, targetSpeedMps, targetAspectDeg, weight, at),
                AnchorKind.PdAtRange => ParsePdAtRange(map, index, id, radarMode, prfRegime, geometry, radarAltM, targetAltM, targetRcsM2, targetSpeedMps, targetAspectDeg, weight, at),
                AnchorKind.FirmTrackRange => ParseFirmTrackRange(map, index, id, radarMode, prfRegime, geometry, radarAltM, targetAltM, targetRcsM2, targetSpeedMps, targetAspectDeg, weight, at),
                AnchorKind.TrackRmsError => ParseTrackRmsError(map, index, id, radarMode, prfRegime, geometry, radarAltM, targetAltM, targetRcsM2, targetSpeedMps, targetAspectDeg, weight, at),
                _ => throw new FitSpecException($"{at}: unsupported anchor kind"),
            };
            anchors.Add(anchor);
        }

        return anchors;
    }

    private static FitAnchor ParseDetectionRange(
        SpecMapping map, int index, string id, RfRadarMode radarMode, RfPrfRegime? prfRegime, RadarGeometry geometry,
        double radarAltM, double targetAltM, double targetRcsM2, double targetSpeedMps, double targetAspectDeg, double weight, string at)
    {
        byte swerling = ParseSwerling(map.OptionalInt("swerling_case", 1), at);
        double targetPd = map.RequireDouble("target_pd");
        if (!(targetPd > 0.0 && targetPd < 1.0))
        {
            throw new FitSpecException($"{at}: 'target_pd' must be in (0, 1)");
        }

        double expected = map.RequireDouble("expected_range_m");
        double rangeMin = map.RequireDouble("range_min_m");
        double rangeMax = map.RequireDouble("range_max_m");
        double tolerance = map.RequireDouble("tolerance_m");
        ValidateRangeBracket(at, expected, rangeMin, rangeMax, tolerance);
        return new FitAnchor
        {
            Index = index,
            Id = id,
            Kind = AnchorKind.DetectionRange,
            RadarMode = radarMode,
            PrfRegime = prfRegime,
            Geometry = geometry,
            RadarAltM = radarAltM,
            TargetAltM = targetAltM,
            TargetRcsM2 = targetRcsM2,
            TargetSpeedMps = targetSpeedMps,
            TargetAspectDeg = targetAspectDeg,
            SwerlingCase = swerling,
            Weight = weight,
            TargetPd = targetPd,
            RangeMinM = rangeMin,
            RangeMaxM = rangeMax,
            Tolerance = tolerance,
            BoundKind = TargetBoundKind.Equality,
            ExpectedValue = expected,
        };
    }

    private static FitAnchor ParsePdAtRange(
        SpecMapping map, int index, string id, RfRadarMode radarMode, RfPrfRegime? prfRegime, RadarGeometry geometry,
        double radarAltM, double targetAltM, double targetRcsM2, double targetSpeedMps, double targetAspectDeg, double weight, string at)
    {
        byte swerling = ParseSwerling(map.OptionalInt("swerling_case", 1), at);
        double rangeM = map.RequireDouble("range_m");
        if (rangeM <= 0.0)
        {
            throw new FitSpecException($"{at}: 'range_m' must be > 0");
        }

        double tolerance = map.RequireDouble("tolerance_pd");
        if (tolerance <= 0.0)
        {
            throw new FitSpecException($"{at}: 'tolerance_pd' must be > 0");
        }

        double? expectedPd = map.OptionalNullableDouble("expected_pd");
        double? minPd = map.OptionalNullableDouble("min_pd");
        double? maxPd = map.OptionalNullableDouble("max_pd");
        int specified = (expectedPd.HasValue ? 1 : 0) + (minPd.HasValue ? 1 : 0) + (maxPd.HasValue ? 1 : 0);
        if (specified != 1)
        {
            throw new FitSpecException($"{at}: pd_at_range requires exactly one of 'expected_pd', 'min_pd' or 'max_pd'");
        }

        TargetBoundKind boundKind;
        double expectedValue = 0.0;
        double? minValue = null;
        double? maxValue = null;
        string? valueName;
        double value;
        if (expectedPd.HasValue)
        {
            boundKind = TargetBoundKind.Equality;
            expectedValue = expectedPd.Value;
            valueName = "expected_pd";
            value = expectedValue;
        }
        else if (minPd.HasValue)
        {
            boundKind = TargetBoundKind.LowerBound;
            minValue = minPd.Value;
            valueName = "min_pd";
            value = minValue.Value;
        }
        else
        {
            boundKind = TargetBoundKind.UpperBound;
            maxValue = maxPd!.Value;
            valueName = "max_pd";
            value = maxValue.Value;
        }

        if (!(value > 0.0 && value < 1.0))
        {
            throw new FitSpecException($"{at}: '{valueName}' must be in (0, 1)");
        }

        return new FitAnchor
        {
            Index = index,
            Id = id,
            Kind = AnchorKind.PdAtRange,
            RadarMode = radarMode,
            PrfRegime = prfRegime,
            Geometry = geometry,
            RadarAltM = radarAltM,
            TargetAltM = targetAltM,
            TargetRcsM2 = targetRcsM2,
            TargetSpeedMps = targetSpeedMps,
            TargetAspectDeg = targetAspectDeg,
            SwerlingCase = swerling,
            Weight = weight,
            RangeM = rangeM,
            Tolerance = tolerance,
            BoundKind = boundKind,
            ExpectedValue = expectedPd,
            MinValue = minValue,
            MaxValue = maxValue,
        };
    }

    private static FitAnchor ParseFirmTrackRange(
        SpecMapping map, int index, string id, RfRadarMode radarMode, RfPrfRegime? prfRegime, RadarGeometry geometry,
        double radarAltM, double targetAltM, double targetRcsM2, double targetSpeedMps, double targetAspectDeg, double weight, string at)
    {
        double maxScanTimeS = map.RequireDouble("max_scan_time_s");
        if (maxScanTimeS <= 0.0)
        {
            throw new FitSpecException($"{at}: 'max_scan_time_s' must be > 0");
        }

        double requiredFirmFraction = map.RequireDouble("required_firm_fraction");
        if (!(requiredFirmFraction > 0.0 && requiredFirmFraction <= 1.0))
        {
            throw new FitSpecException($"{at}: 'required_firm_fraction' must be in (0, 1]");
        }

        double expected = map.RequireDouble("expected_range_m");
        double rangeMin = map.RequireDouble("range_min_m");
        double rangeMax = map.RequireDouble("range_max_m");
        double tolerance = map.RequireDouble("tolerance_m");
        ValidateRangeBracket(at, expected, rangeMin, rangeMax, tolerance);
        return new FitAnchor
        {
            Index = index,
            Id = id,
            Kind = AnchorKind.FirmTrackRange,
            RadarMode = radarMode,
            PrfRegime = prfRegime,
            Geometry = geometry,
            RadarAltM = radarAltM,
            TargetAltM = targetAltM,
            TargetRcsM2 = targetRcsM2,
            TargetSpeedMps = targetSpeedMps,
            TargetAspectDeg = targetAspectDeg,
            Weight = weight,
            MaxScanTimeS = maxScanTimeS,
            RequiredFirmFraction = requiredFirmFraction,
            RangeMinM = rangeMin,
            RangeMaxM = rangeMax,
            Tolerance = tolerance,
            BoundKind = TargetBoundKind.Equality,
            ExpectedValue = expected,
        };
    }

    private static FitAnchor ParseTrackRmsError(
        SpecMapping map, int index, string id, RfRadarMode radarMode, RfPrfRegime? prfRegime, RadarGeometry geometry,
        double radarAltM, double targetAltM, double targetRcsM2, double targetSpeedMps, double targetAspectDeg, double weight, string at)
    {
        double rangeM = map.RequireDouble("range_m");
        if (rangeM <= 0.0)
        {
            throw new FitSpecException($"{at}: 'range_m' must be > 0");
        }

        double maneuverG = map.RequireDouble("target_maneuver_g");
        if (maneuverG < 0.0)
        {
            throw new FitSpecException($"{at}: 'target_maneuver_g' must be >= 0");
        }

        double durationS = map.RequireDouble("duration_s");
        if (!(durationS > 1.5))
        {
            throw new FitSpecException($"{at}: 'duration_s' must be > 1.5 (the 1.5 s tracker warm-up)");
        }

        double tolerance = map.RequireDouble("tolerance_m");
        if (tolerance <= 0.0)
        {
            throw new FitSpecException($"{at}: 'tolerance_m' must be > 0");
        }

        double? expected = map.OptionalNullableDouble("expected_pos_rms_m");
        double? minValue = map.OptionalNullableDouble("min_pos_rms_m");
        double? maxValue = map.OptionalNullableDouble("max_pos_rms_m");
        int specified = (expected.HasValue ? 1 : 0) + (minValue.HasValue ? 1 : 0) + (maxValue.HasValue ? 1 : 0);
        if (specified != 1)
        {
            throw new FitSpecException($"{at}: track_rms_error requires exactly one of 'expected_pos_rms_m', 'min_pos_rms_m' or 'max_pos_rms_m'");
        }

        foreach ((string name, double? value) in new[] { ("expected_pos_rms_m", expected), ("min_pos_rms_m", minValue), ("max_pos_rms_m", maxValue) })
        {
            if (value.HasValue && value.Value < 0.0)
            {
                throw new FitSpecException($"{at}: '{name}' must be >= 0");
            }
        }

        TargetBoundKind boundKind = expected.HasValue
            ? TargetBoundKind.Equality
            : (minValue.HasValue ? TargetBoundKind.LowerBound : TargetBoundKind.UpperBound);
        return new FitAnchor
        {
            Index = index,
            Id = id,
            Kind = AnchorKind.TrackRmsError,
            RadarMode = radarMode,
            PrfRegime = prfRegime,
            Geometry = geometry,
            RadarAltM = radarAltM,
            TargetAltM = targetAltM,
            TargetRcsM2 = targetRcsM2,
            TargetSpeedMps = targetSpeedMps,
            TargetAspectDeg = targetAspectDeg,
            Weight = weight,
            RangeM = rangeM,
            TargetManeuverG = maneuverG,
            DurationS = durationS,
            Tolerance = tolerance,
            BoundKind = boundKind,
            ExpectedValue = expected,
            MinValue = minValue,
            MaxValue = maxValue,
        };
    }

    private static void ValidateRangeBracket(string at, double expected, double rangeMin, double rangeMax, double tolerance)
    {
        if (rangeMin <= 0.0)
        {
            throw new FitSpecException($"{at}: 'range_min_m' must be > 0");
        }

        if (!(rangeMin < rangeMax))
        {
            throw new FitSpecException($"{at}: 'range_min_m' must be strictly less than 'range_max_m'");
        }

        if (expected < rangeMin || expected > rangeMax)
        {
            throw new FitSpecException($"{at}: 'expected_range_m' must lie inside [range_min_m, range_max_m]");
        }

        if (tolerance <= 0.0)
        {
            throw new FitSpecException($"{at}: 'tolerance_m' must be > 0");
        }
    }

    private static byte ParseSwerling(int value, string at)
    {
        if (value < 0 || value > 4)
        {
            throw new FitSpecException($"{at}: 'swerling_case' must be in 0..4");
        }

        return (byte)value;
    }

    private static RfRadarMode ParseRadarMode(string text, string at) => text switch
    {
        "rws" => RfRadarMode.Rws,
        "vs" => RfRadarMode.Vs,
        "tws" => RfRadarMode.Tws,
        "sam" => RfRadarMode.Sam,
        "stt" => RfRadarMode.Stt,
        "acm" => RfRadarMode.Acm,
        "ram" => RfRadarMode.Ram,
        _ => throw new FitSpecException($"{at}: unknown radar_mode '{text}'; expected rws, vs, tws, sam, stt, acm or ram"),
    };

    private static RfPrfRegime ParsePrfRegime(string text, string at) => text switch
    {
        "lprf" => RfPrfRegime.Lprf,
        "mprf" => RfPrfRegime.Mprf,
        "hprf" => RfPrfRegime.Hprf,
        "cw" => RfPrfRegime.Cw,
        _ => throw new FitSpecException($"{at}: unknown prf_regime '{text}'; expected lprf, mprf, hprf or cw"),
    };

    private static RadarGeometry ParseGeometry(string text, string at) => text switch
    {
        "look_up" => RadarGeometry.LookUp,
        "look_down" => RadarGeometry.LookDown,
        _ => throw new FitSpecException($"{at}: unknown geometry '{text}'; expected look_up or look_down"),
    };

    private static YamlMappingNode ParseRootMapping(string yaml, string specPath)
    {
        try
        {
            var stream = new YamlStream();
            stream.Load(new StringReader(yaml));
            if (stream.Documents.Count != 1)
            {
                throw new FitSpecException($"fit spec '{specPath}' must contain exactly one YAML document");
            }

            return stream.Documents[0].RootNode as YamlMappingNode
                ?? throw new FitSpecException($"fit spec '{specPath}' must have a mapping at the document root");
        }
        catch (YamlException error)
        {
            throw new FitSpecException($"fit spec '{specPath}' is not valid YAML: {error.Message}", error);
        }
        catch (ArgumentException error)
        {
            throw new FitSpecException($"fit spec '{specPath}' has duplicate or invalid mapping keys: {error.Message}", error);
        }
    }

    private static string ResolveInputPath(string relativeOrAbsolute, string baseDir, string specDir, string key, bool wantDirectory)
    {
        if (string.IsNullOrWhiteSpace(relativeOrAbsolute))
        {
            throw new FitSpecException($"'{key}' must be a non-empty path");
        }

        if (Path.IsPathRooted(relativeOrAbsolute))
        {
            string full = Path.GetFullPath(relativeOrAbsolute);
            bool exists = wantDirectory ? Directory.Exists(full) : File.Exists(full);
            if (!exists)
            {
                throw new FitSpecException($"'{key}' path not found: {full}");
            }

            return full;
        }

        string normalizedRelative = relativeOrAbsolute.Replace('\\', Path.DirectorySeparatorChar).Replace('/', Path.DirectorySeparatorChar);
        var candidates = new List<string>();
        var seen = new HashSet<string>(StringComparer.OrdinalIgnoreCase);
        void AddRoot(string? root)
        {
            if (string.IsNullOrEmpty(root))
            {
                return;
            }

            string full = Path.GetFullPath(Path.Combine(root, normalizedRelative));
            if (seen.Add(full))
            {
                candidates.Add(full);
            }
        }

        AddRoot(baseDir);
        AddRoot(specDir);

        foreach (string start in new[] { specDir, baseDir })
        {
            string? root = FindRepositoryRoot(start);
            AddRoot(root);
        }

        foreach (string candidate in candidates)
        {
            bool exists = wantDirectory ? Directory.Exists(candidate) : File.Exists(candidate);
            if (exists)
            {
                return candidate;
            }
        }

        string tried = string.Join("; ", candidates);
        throw new FitSpecException(
            $"'{key}' ('{relativeOrAbsolute}') could not be resolved relative to the working directory, the spec directory, or a repository root containing Skydwell.sln. Tried: {tried}");
    }

    private static string? FindRepositoryRoot(string startDirectory)
    {
        string? current = startDirectory;
        while (!string.IsNullOrEmpty(current))
        {
            if (File.Exists(Path.Combine(current, "Skydwell.sln")))
            {
                return current;
            }

            DirectoryInfo? parent = Directory.GetParent(current);
            current = parent?.FullName;
        }

        return null;
    }

    /// <summary>Strict mapping reader that tracks consumed keys and rejects unknown or mistyped entries.</summary>
    private sealed class SpecMapping
    {
        private readonly Dictionary<string, YamlNode> values;
        private readonly string context;
        private readonly YamlNode node;

        public SpecMapping(YamlNode node, string context)
        {
            this.context = context;
            this.node = node;
            if (node is not YamlMappingNode mapping)
            {
                throw new FitSpecException($"{context} must be a mapping");
            }

            values = new Dictionary<string, YamlNode>(StringComparer.Ordinal);
            try
            {
                foreach (KeyValuePair<YamlNode, YamlNode> pair in mapping.Children)
                {
                    if (pair.Key is not YamlScalarNode { Value: string key })
                    {
                        throw new FitSpecException($"{context} has a non-scalar mapping key");
                    }

                    if (!values.TryAdd(key, pair.Value))
                    {
                        throw new FitSpecException($"{context} has duplicate key '{key}'");
                    }
                }
            }
            catch (ArgumentException error)
            {
                throw new FitSpecException($"{context} has duplicate keys: {error.Message}", error);
            }
        }

        public YamlNode Node => node;

        public void RequireOnly(IEnumerable<string> allowedKeys, string? subject = null)
        {
            var allowed = new HashSet<string>(allowedKeys, StringComparer.Ordinal);
            foreach (string key in values.Keys)
            {
                if (!allowed.Contains(key))
                {
                    throw new FitSpecException($"unknown key '{key}' in {(subject is null ? context : $"{context} ({subject})")}");
                }
            }
        }

        public bool Has(string key) => values.ContainsKey(key);

        public string RequireNonEmptyString(string key)
        {
            string value = RequireString(key);
            if (string.IsNullOrWhiteSpace(value))
            {
                throw new FitSpecException($"{context}: '{key}' must be a non-empty string");
            }

            return value;
        }

        public string OptionalNonEmptyString(string key, string fallback)
        {
            if (!values.ContainsKey(key))
            {
                return fallback;
            }

            return RequireNonEmptyString(key);
        }

        public string OptionalString(string key, string fallback)
        {
            if (!values.ContainsKey(key))
            {
                return fallback;
            }

            return RequireString(key);
        }

        private string RequireString(string key)
        {
            if (!values.TryGetValue(key, out YamlNode? node))
            {
                throw new FitSpecException($"{context}: missing required key '{key}'");
            }

            if (node is not YamlScalarNode { Value: string text })
            {
                throw new FitSpecException($"{context}: key '{key}' must be a scalar string");
            }

            return text;
        }

        public double RequireDouble(string key)
        {
            if (!values.TryGetValue(key, out YamlNode? node))
            {
                throw new FitSpecException($"{context}: missing required key '{key}'");
            }

            return AsDouble(key, node);
        }

        public double OptionalDouble(string key, double fallback)
        {
            if (!values.ContainsKey(key))
            {
                return fallback;
            }

            return RequireDouble(key);
        }

        public double? OptionalNullableDouble(string key)
        {
            if (!values.ContainsKey(key))
            {
                return null;
            }

            return RequireDouble(key);
        }

        public int OptionalInt(string key, int fallback)
        {
            if (!values.ContainsKey(key))
            {
                return fallback;
            }

            return RequireInt(key);
        }

        private int RequireInt(string key)
        {
            if (!values.TryGetValue(key, out YamlNode? node))
            {
                throw new FitSpecException($"{context}: missing required key '{key}'");
            }

            if (node is not YamlScalarNode { Value: string text } ||
                !int.TryParse(text, NumberStyles.Integer, CultureInfo.InvariantCulture, out int value))
            {
                throw new FitSpecException($"{context}: key '{key}' must be an integer");
            }

            return value;
        }

        public ulong OptionalULong(string key, ulong fallback)
        {
            if (!values.TryGetValue(key, out YamlNode? node))
            {
                return fallback;
            }

            if (node is not YamlScalarNode { Value: string text } ||
                !ulong.TryParse(text, NumberStyles.None, CultureInfo.InvariantCulture, out ulong value))
            {
                throw new FitSpecException($"{context}: key '{key}' must be an unsigned integer in [0, {ulong.MaxValue}]");
            }

            return value;
        }

        public SpecMapping? OptionalMapping(string key)
        {
            if (!values.TryGetValue(key, out YamlNode? node))
            {
                return null;
            }

            if (node is not YamlMappingNode)
            {
                throw new FitSpecException($"{context}: key '{key}' must be a mapping");
            }

            return new SpecMapping(node, $"{context}.{key}");
        }

        public YamlSequenceNode RequireSequence(string key)
        {
            if (!values.TryGetValue(key, out YamlNode? node))
            {
                throw new FitSpecException($"{context}: missing required key '{key}'");
            }

            if (node is not YamlSequenceNode sequence)
            {
                throw new FitSpecException($"{context}: key '{key}' must be a sequence");
            }

            return sequence;
        }

        private double AsDouble(string key, YamlNode node)
        {
            if (node is not YamlScalarNode { Value: string text } ||
                !double.TryParse(text, NumberStyles.Float, CultureInfo.InvariantCulture, out double value) ||
                !double.IsFinite(value))
            {
                throw new FitSpecException($"{context}: key '{key}' must be a finite number");
            }

            return value;
        }
    }
}
