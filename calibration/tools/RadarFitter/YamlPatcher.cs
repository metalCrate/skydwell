using System;
using System.Collections.Generic;
using System.Diagnostics.CodeAnalysis;
using System.Globalization;
using System.IO;
using System.Text;
using SimCli;
using SimCore;
using SimCore.Contracts;
using YamlDotNet.Core;
using YamlDotNet.Core.Events;
using YamlDotNet.RepresentationModel;

namespace RadarFitter;

// RadarFitter resolves and patches radar YAML locally but never writes sources. Parsing and component
// resolution deliberately mirror SimCli.ConfigBaker: bounded reads, no anchors/aliases/tags or merge keys,
// bounded YAML nesting, and component references confined to config_root without traversing links.

/// <summary>Raised when a candidate parameter vector cannot be baked into a valid radar definition.</summary>
public sealed class InvalidCandidateException : Exception
{
    public InvalidCandidateException(string message)
        : base(message)
    {
    }

    public InvalidCandidateException(string message, Exception innerException)
        : base(message, innerException)
    {
    }
}

/// <summary>A validated candidate radar: its loaded definition and the baked pack bytes used to mount it in SimWorld.</summary>
public sealed class CandidateRadar
{
    public CandidateRadar(RadarDefinition definition, byte[] pack)
    {
        Definition = definition;
        Pack = pack;
    }

    /// <summary>Loaded and validated radar definition (profiles, front-end, CCM and tracker included).</summary>
    public RadarDefinition Definition { get; }

    /// <summary>Baked <c>.simdef</c> pack bytes; the same bytes SimDef.Load produced <see cref="Definition"/> from.</summary>
    public byte[] Pack { get; }
}

/// <summary>
/// Resolves a radar YAML asset (inlining modular <c>ref:</c>/<c>override:</c> components), validates
/// parameter paths against the resolved document, and patches numeric values in memory.
/// The authored files are never modified.
/// </summary>
public sealed class RadarSource
{
    /// <summary>Pack key used for the radar asset when loading the baked definition through SimDef.Load.</summary>
    public const string RadarPackKey = "radar.simdef";

    private const string RefKey = "ref";
    private const string OverrideKey = "override";

    private static readonly (string Field, string ComponentType)[] RadarComponentFields =
    [
        ("aperture", "radar_aperture"),
        ("waveform", "rf_waveform"),
        ("receiver", "rf_receiver"),
        ("tracker", "radar_tracker"),
        ("front_end", "rf_front_end"),
        ("ccm", "rf_ccm"),
    ];

    private static readonly string[] ProfileComponentFields = ["waveform", "receiver", "front_end", "ccm"];

    private static readonly string[] FrontEndContinuousFields =
    [
        "false_alarm_probability_pfa",
        "mlc_notch_half_width_mps",
        "blind_speed_half_width_mps",
        "monopulse_slope_km",
        "glint_factor",
        "look_down_clutter_sigma0_lin",
        "chaff_in_cell_rcs_m2",
        "origin_altitude_m",
    ];

    private static readonly string[] FrontEndNonContinuousFields =
    [
        "cfar_reference_cells_half_n",
        "non_coherent_integrations_n",
        "bypass_coherent_filter",
        "bypass_cfar_threshold",
    ];

    private static readonly string[] CcmContinuousFields =
    [
        "slb_guard_ratio_lin",
        "slc_null_depth_lin",
        "leading_edge_range_gate_m",
        "range_rate_consistency_tol_mps",
        "conical_scan_am_sensitivity_rad",
        "cross_eye_angle_scale_rad",
        "cross_eye_phase_anomaly_tol_rad",
    ];

    private static readonly string[] CcmNonContinuousFields = ["bypass_ccm_gates"];

    private static readonly string[] ImmFields =
    [
        "cv_process_noise_m2ps3",
        "ca_process_noise_m2ps5",
        "transition_cv_to_cv",
        "transition_ca_to_ca",
        "initial_vel_sigma_mps",
        "initial_accel_sigma_mps2",
    ];

    // Fallback imm values mirror ConfigBaker.NonImmDefault* used when a non-IMM radar omits `imm:`.
    private static readonly (string Key, string Value)[] ImmDefaults =
    [
        ("cv_process_noise_m2ps3", "2.0"),
        ("ca_process_noise_m2ps5", "20.0"),
        ("transition_cv_to_cv", "0.96"),
        ("transition_ca_to_ca", "0.92"),
        ("initial_vel_sigma_mps", "40.0"),
        ("initial_accel_sigma_mps2", "20.0"),
    ];

    // Mirrors SimCli.ConfigBaker's MaxYamlCharacters, YAML nesting limit and MaxComponentDepth.
    private const int MaxYamlCharacters = 1024 * 1024;
    private const int MaxYamlNestingDepth = 16;
    private const int MaxComponentNestingDepth = 4;

    private readonly YamlMappingNode resolvedRoot;
    private readonly List<ParameterBinding> bindings;

    private RadarSource(string radarPath, string configRoot, YamlMappingNode resolvedRoot, int modeProfileCount, List<ParameterBinding> bindings)
    {
        RadarPath = radarPath;
        ConfigRoot = configRoot;
        this.resolvedRoot = resolvedRoot;
        ModeProfileCount = modeProfileCount;
        this.bindings = bindings;
    }

    /// <summary>Absolute path of the radar YAML asset.</summary>
    public string RadarPath { get; }

    /// <summary>Absolute authoring root used to resolve modular components and to bake.</summary>
    public string ConfigRoot { get; }

    /// <summary>Number of authored mode profiles in the resolved radar document (0 for a single-profile radar).</summary>
    public int ModeProfileCount { get; }

    /// <summary>
    /// Loads the radar YAML referenced by <paramref name="spec"/>, inlines modular components, validates that
    /// every parameter path binds to a continuous numeric value (or a known auto-creatable field), and
    /// verifies that the unmodified base configuration bakes and loads.
    /// </summary>
    public static RadarSource Load(FitSpec spec)
    {
        ArgumentNullException.ThrowIfNull(spec);
        string configRoot = spec.ConfigRootPath;
        if (!Directory.Exists(configRoot))
        {
            throw new FitSpecException($"config_root directory not found: {configRoot}");
        }

        string radarPath = spec.RadarYamlPath;
        if (!File.Exists(radarPath))
        {
            throw new FitSpecException($"radar_yaml file not found: {radarPath}");
        }

        try
        {
            if ((File.GetAttributes(radarPath) & FileAttributes.ReparsePoint) != 0)
            {
                throw new FitSpecException($"radar YAML '{radarPath}' must not be a link or reparse point");
            }
        }
        catch (Exception error) when (error is IOException or UnauthorizedAccessException)
        {
            throw new FitSpecException($"unable to read radar YAML '{radarPath}': {error.Message}", error);
        }

        string source;
        try
        {
            source = ReadBoundedYaml(radarPath);
            ValidateYamlStructure(source, $"radar YAML '{radarPath}'");
        }
        catch (InvalidDataException error)
        {
            throw new FitSpecException($"radar YAML '{radarPath}': {error.Message}", error);
        }
        catch (Exception error) when (error is IOException or UnauthorizedAccessException)
        {
            throw new FitSpecException($"unable to read radar YAML '{radarPath}': {error.Message}", error);
        }

        YamlMappingNode parsed = ParseMapping(source, $"radar YAML '{radarPath}'");
        string? role = ScalarText(parsed, "role");
        if (!string.Equals(role, "radar", StringComparison.Ordinal))
        {
            throw new FitSpecException($"radar_yaml '{radarPath}' must be a 'role: radar' asset (found role '{role ?? "<missing>"}')");
        }

        // Validate the raw authored asset and its components with the real baker before any parameter
        // patching. Auto-created blocks are a candidate/proposal convenience; they must never make an
        // otherwise invalid authored radar (for example an imm_kalman radar missing tracker.imm) pass.
        try
        {
            _ = ConfigBaker.Bake(source, configRoot);
        }
        catch (Exception error) when (error is InvalidDataException or ArgumentException or YamlException or InvalidOperationException or IOException or FormatException or OverflowException)
        {
            throw new FitSpecException($"radar YAML '{radarPath}' does not bake into a valid radar definition: {error.Message}", error);
        }

        YamlMappingNode resolved;
        try
        {
            resolved = (YamlMappingNode)ResolveOwnerMapping(parsed, "radar", configRoot, new List<string>());
        }
        catch (InvalidDataException error)
        {
            throw new FitSpecException($"radar YAML '{radarPath}': {error.Message}", error);
        }

        int modeProfileCount = 0;
        if (TryGetMapping(resolved, "mode_profiles", out YamlNode? profilesNode))
        {
            if (profilesNode is not YamlSequenceNode profiles)
            {
                throw new FitSpecException($"radar YAML '{radarPath}': 'mode_profiles' must be a sequence");
            }

            modeProfileCount = profiles.Children.Count;
        }

        var bindings = new List<ParameterBinding>();
        foreach (FitParameter parameter in spec.Parameters)
        {
            bindings.Add(BindParameter(resolved, modeProfileCount, parameter, radarPath));
        }

        return new RadarSource(radarPath, configRoot, resolved, modeProfileCount, bindings);
    }

    /// <summary>Reads the authored value for each parameter from the resolved radar YAML (before any bound clamping).</summary>
    public double[] ReadInitialValues(IReadOnlyList<FitParameter> parameters)
    {
        ArgumentNullException.ThrowIfNull(parameters);
        if (parameters.Count != bindings.Count)
        {
            throw new ArgumentException("Parameter list does not match the bindings captured at load time.", nameof(parameters));
        }

        var values = new double[parameters.Count];
        for (int i = 0; i < parameters.Count; i++)
        {
            if (!string.Equals(parameters[i].Path, bindings[i].Path, StringComparison.Ordinal))
            {
                throw new ArgumentException($"Parameter at index {i} ('{parameters[i].Path}') does not match the loaded spec binding ('{bindings[i].Path}').", nameof(parameters));
            }

            values[i] = bindings[i].InitialValue;
        }

        return values;
    }

    /// <summary>
    /// Returns extra sibling defaults (raw YAML scalar text) that a mergeable patch proposal needs when a
    /// fitted parameter targets a block the authored radar omitted and the candidate patcher auto-created:
    /// all six <c>tracker.imm</c> fields, or the complete legacy <c>front_end</c>/<c>ccm</c> block at the root
    /// or on a mode profile. Tuned leaves are filled with their fitted values; the rest keep the same defaults
    /// used to bake the candidate. Blocks already present in the authored radar produce no extra entries, so
    /// only the tuned leaves are proposed for them.
    /// </summary>
    public IReadOnlyList<KeyValuePair<string, string>> GetSupportingPatchValues(IReadOnlyList<FitParameter> parameters, IReadOnlyList<double> values)
    {
        ArgumentNullException.ThrowIfNull(parameters);
        ArgumentNullException.ThrowIfNull(values);
        if (parameters.Count != bindings.Count || values.Count != bindings.Count)
        {
            throw new ArgumentException("Parameter/value lists do not match the bindings captured at load time.");
        }

        var tuned = new Dictionary<string, string>(StringComparer.Ordinal);
        for (int i = 0; i < bindings.Count; i++)
        {
            if (!string.Equals(parameters[i].Path, bindings[i].Path, StringComparison.Ordinal))
            {
                throw new ArgumentException($"Parameter at index {i} ('{parameters[i].Path}') does not match the loaded spec binding ('{bindings[i].Path}').");
            }

            if (!double.IsFinite(values[i]))
            {
                throw new InvalidCandidateException($"parameter '{bindings[i].Path}' received a non-finite value");
            }

            tuned[CanonicalBindingPath(bindings[i])] = FormatNumber(values[i]);
        }

        var result = new List<KeyValuePair<string, string>>();
        if (bindings.Exists(binding => binding.Kind == BindingKind.TrackerImm) &&
            TryGetMapping(resolvedRoot, "tracker", out YamlNode? trackerNode) && trackerNode is YamlMappingNode trackerMapping &&
            !TryGetMapping(trackerMapping, "imm", out _))
        {
            foreach ((string key, string defaultValue) in ImmDefaults)
            {
                string path = "tracker.imm." + key;
                result.Add(new KeyValuePair<string, string>(path, tuned.TryGetValue(path, out string? fitted) ? fitted : defaultValue));
            }
        }

        var seenBlocks = new HashSet<string>(StringComparer.Ordinal);
        foreach (ParameterBinding binding in bindings)
        {
            if (binding.Kind is not (BindingKind.FrontEnd or BindingKind.Ccm))
            {
                continue;
            }

            string blockName = binding.Kind == BindingKind.FrontEnd ? "front_end" : "ccm";
            string prefix = binding.ProfileIndex >= 0
                ? "mode_profiles[" + binding.ProfileIndex.ToString(CultureInfo.InvariantCulture) + "]."
                : string.Empty;
            string blockPath = prefix + blockName;
            if (!seenBlocks.Add(blockPath))
            {
                continue;
            }

            YamlMappingNode scope = binding.ProfileIndex >= 0 ? GetProfileScope(resolvedRoot, binding.ProfileIndex) : resolvedRoot;
            if (TryGetMapping(scope, blockName, out _))
            {
                continue;
            }

            (string Key, string Value)[] defaults = binding.Kind == BindingKind.FrontEnd ? FrontEndDefaults() : CcmDefaults();
            foreach ((string key, string defaultValue) in defaults)
            {
                string path = blockPath + "." + key;
                result.Add(new KeyValuePair<string, string>(path, tuned.TryGetValue(path, out string? fitted) ? fitted : defaultValue));
            }
        }

        return result;
    }

    private static string CanonicalBindingPath(ParameterBinding binding) =>
        binding.ProfileIndex >= 0
            ? "mode_profiles[" + binding.ProfileIndex.ToString(CultureInfo.InvariantCulture) + "]." + binding.Tail
            : binding.Tail;

    /// <summary>
    /// Builds a radar definition from physical parameter values. Never throws for an invalid candidate:
    /// callers receive false and an error message describing the Bake/validation failure.
    /// </summary>
    public bool TryBuildCandidate(IReadOnlyList<FitParameter> parameters, IReadOnlyList<double> values, out CandidateRadar? candidate, out string? error)
    {
        candidate = null;
        error = null;
        try
        {
            string patchedYaml = Patch(parameters, values);
            byte[] pack = ConfigBaker.Bake(patchedYaml, ConfigRoot);
            SimDefSet set = SimDef.Load(new Dictionary<string, ReadOnlyMemory<byte>>(StringComparer.Ordinal)
            {
                [RadarPackKey] = pack,
            });
            if (!set.Radars.TryGetValue(RadarPackKey, out RadarDefinition? radar))
            {
                error = "baked pack did not produce a radar definition";
                return false;
            }

            candidate = new CandidateRadar(radar, pack);
            return true;
        }
        catch (Exception candidateError) when (
            candidateError is InvalidDataException or ArgumentException or YamlException or
            InvalidOperationException or IOException or FormatException or OverflowException or
            InvalidCandidateException)
        {
            error = candidateError.Message;
            return false;
        }
    }

    /// <summary>Builds the loaded radar definition and baked pack for a candidate, discarding the pack bytes.</summary>
    public bool TryBuildDefinition(IReadOnlyList<FitParameter> parameters, IReadOnlyList<double> values, out RadarDefinition? definition, out string? error)
    {
        bool ok = TryBuildCandidate(parameters, values, out CandidateRadar? candidate, out error);
        definition = candidate?.Definition;
        return ok;
    }

    /// <summary>Builds a candidate radar definition and pack bytes, throwing <see cref="InvalidCandidateException"/> when invalid.</summary>
    public CandidateRadar BuildCandidate(IReadOnlyList<FitParameter> parameters, IReadOnlyList<double> values)
    {
        if (!TryBuildCandidate(parameters, values, out CandidateRadar? candidate, out string? error) || candidate is null)
        {
            throw new InvalidCandidateException(error ?? "candidate configuration is invalid");
        }

        return candidate;
    }

    /// <summary>Builds a radar definition from physical parameter values, throwing <see cref="InvalidCandidateException"/> when invalid.</summary>
    public RadarDefinition BuildDefinition(IReadOnlyList<FitParameter> parameters, IReadOnlyList<double> values)
    {
        return BuildCandidate(parameters, values).Definition;
    }

    /// <summary>Applies parameter values to a cloned YAML AST and returns the patched YAML text (never writes to disk).</summary>
    public string Patch(IReadOnlyList<FitParameter> parameters, IReadOnlyList<double> values)
    {
        ArgumentNullException.ThrowIfNull(parameters);
        ArgumentNullException.ThrowIfNull(values);
        if (parameters.Count != bindings.Count || values.Count != bindings.Count)
        {
            throw new ArgumentException("Parameter/value lists do not match the bindings captured at load time.");
        }

        var root = (YamlMappingNode)CloneNode(resolvedRoot);
        for (int i = 0; i < bindings.Count; i++)
        {
            if (!string.Equals(parameters[i].Path, bindings[i].Path, StringComparison.Ordinal))
            {
                throw new ArgumentException($"Parameter at index {i} ('{parameters[i].Path}') does not match the loaded spec binding ('{bindings[i].Path}').");
            }

            double value = values[i];
            if (!double.IsFinite(value))
            {
                throw new InvalidCandidateException($"parameter '{bindings[i].Path}' received a non-finite value");
            }

            ApplyBinding(root, bindings[i], value);
        }

        return Serialize(root);
    }

    private static void ApplyBinding(YamlMappingNode root, ParameterBinding binding, double value)
    {
        YamlMappingNode scope = binding.ProfileIndex >= 0
            ? GetProfileScope(root, binding.ProfileIndex)
            : root;
        string formatted = FormatNumber(value);
        switch (binding.Kind)
        {
            case BindingKind.FrontEnd:
            case BindingKind.Ccm:
                {
                    string blockName = binding.Kind == BindingKind.FrontEnd ? "front_end" : "ccm";
                    YamlMappingNode block = GetOrCreateBlock(scope, blockName, binding.Kind == BindingKind.FrontEnd ? FrontEndDefaults() : CcmDefaults());
                    SetScalar(block, binding.Leaf, formatted);
                    break;
                }

            case BindingKind.TrackerImm:
                {
                    YamlMappingNode tracker = GetRequiredMapping(scope, "tracker", binding.Path);
                    YamlMappingNode imm;
                    if (!TryGetMapping(tracker, "imm", out YamlNode? immNode))
                    {
                        imm = BuildMapping(ImmDefaults);
                        tracker.Add(new YamlScalarNode("imm"), imm);
                    }
                    else
                    {
                        imm = immNode as YamlMappingNode
                            ?? throw new InvalidCandidateException($"'{binding.Path}': tracker.imm is not a mapping");
                    }

                    SetScalar(imm, binding.Leaf, formatted);
                    break;
                }

            case BindingKind.TrackerGain:
                {
                    YamlMappingNode tracker = GetRequiredMapping(scope, "tracker", binding.Path);
                    SetScalar(tracker, binding.Leaf, formatted);
                    break;
                }

            default:
                {
                    YamlMappingNode current = scope;
                    string[] segments = binding.Tail.Split('.');
                    for (int s = 0; s < segments.Length - 1; s++)
                    {
                        current = GetRequiredMapping(current, segments[s], binding.Path);
                    }

                    YamlMappingNode parent = current;
                    SetScalar(parent, segments[^1], formatted);
                    break;
                }
        }
    }

    private static ParameterBinding BindParameter(YamlMappingNode root, int modeProfileCount, FitParameter parameter, string radarPath)
    {
        string path = parameter.Path;
        HardwarePolicy.TrySplitPath(path, out string[] segments, out _);
        bool inProfile = false;
        int profileIndex = -1;
        YamlMappingNode scope = root;
        int start = 0;
        if (segments.Length > 0 && segments[0].StartsWith("mode_profiles[", StringComparison.Ordinal))
        {
            inProfile = true;
            profileIndex = HardwarePolicy.ParseIndex(segments[0]);
            if (profileIndex < 0 || profileIndex >= modeProfileCount)
            {
                throw new FitSpecException(
                    $"parameter '{path}': mode profile index {profileIndex} is out of range; radar YAML '{radarPath}' has {modeProfileCount} mode_profiles entr{(modeProfileCount == 1 ? "y" : "ies")}");
            }

            scope = GetProfileScope(root, profileIndex);
            start = 1;
        }

        string tail = string.Join('.', segments, start, segments.Length - start);
        if (tail.Length == 0)
        {
            throw new FitSpecException($"parameter '{path}' does not address a numeric field");
        }

        if (inProfile && (tail.StartsWith("tracker.", StringComparison.Ordinal) || tail == "tracker"))
        {
            throw new FitSpecException($"parameter '{path}': tracker fields are only tunable at the top level; mode_profiles do not carry tracker overrides");
        }

        // Auto-creatable front_end / ccm blocks (top-level or per-profile overrides).
        foreach ((string blockName, BindingKind kind, string[] continuous, string[] nonContinuous) in new[]
        {
            ("front_end", BindingKind.FrontEnd, FrontEndContinuousFields, FrontEndNonContinuousFields),
            ("ccm", BindingKind.Ccm, CcmContinuousFields, CcmNonContinuousFields),
        })
        {
            if (tail.StartsWith(blockName + ".", StringComparison.Ordinal))
            {
                string leaf = tail[(blockName.Length + 1)..];
                if (leaf.Contains('.', StringComparison.Ordinal))
                {
                    throw new FitSpecException($"parameter '{path}': unknown {blockName} field '{leaf}'");
                }

                if (Array.IndexOf(nonContinuous, leaf) >= 0)
                {
                    throw new FitSpecException(
                        $"parameter '{path}': {blockName}.{leaf} is an integer/boolean field and is not a continuous numeric tunable");
                }

                if (Array.IndexOf(continuous, leaf) < 0)
                {
                    throw new FitSpecException(
                        $"parameter '{path}': unknown {blockName} field '{leaf}'. Continuous tunables: {string.Join(", ", continuous)}");
                }

                double initial = kind == BindingKind.FrontEnd ? FrontEndDefault(leaf) : CcmDefault(leaf);
                if (TryGetMapping(scope, blockName, out YamlNode? blockNode))
                {
                    if (blockNode is not YamlMappingNode blockMapping)
                    {
                        throw new FitSpecException($"parameter '{path}': '{blockName}' in radar YAML is not a mapping");
                    }

                    if (TryGetMapping(blockMapping, leaf, out YamlNode? leafNode))
                    {
                        initial = ParseNumericLeaf(leafNode, path);
                    }
                }

                return new ParameterBinding(path, inProfile ? profileIndex : -1, kind, leaf, tail, initial);
            }
        }

        if (tail.StartsWith("tracker.imm.", StringComparison.Ordinal))
        {
            string leaf = tail["tracker.imm.".Length..];
            if (Array.IndexOf(ImmFields, leaf) < 0)
            {
                throw new FitSpecException($"parameter '{path}': unknown tracker.imm field '{leaf}'. Tunables: {string.Join(", ", ImmFields)}");
            }

            if (!TryGetMapping(scope, "tracker", out YamlNode? trackerNode) || trackerNode is not YamlMappingNode trackerMapping)
            {
                throw new FitSpecException($"parameter '{path}': radar YAML '{radarPath}' has no 'tracker' mapping");
            }

            double initial = ImmDefault(leaf);
            if (TryGetMapping(trackerMapping, "imm", out YamlNode? immNode))
            {
                if (immNode is not YamlMappingNode immMapping)
                {
                    throw new FitSpecException($"parameter '{path}': 'tracker.imm' in radar YAML is not a mapping");
                }

                if (TryGetMapping(immMapping, leaf, out YamlNode? leafNode))
                {
                    initial = ParseNumericLeaf(leafNode, path);
                }
            }

            return new ParameterBinding(path, -1, BindingKind.TrackerImm, leaf, tail, initial);
        }

        if (tail is "tracker.alpha_gain" or "tracker.beta_gain")
        {
            if (!TryGetMapping(scope, "tracker", out YamlNode? trackerNode) || trackerNode is not YamlMappingNode trackerMapping)
            {
                throw new FitSpecException($"parameter '{path}': radar YAML '{radarPath}' has no 'tracker' mapping");
            }

            string trackerKind = ScalarText(trackerMapping, "kind") ?? "imm_kalman";
            if (!string.Equals(trackerKind, "alpha_beta", StringComparison.Ordinal))
            {
                throw new FitSpecException(
                    $"parameter '{path}' is only valid when tracker.kind is 'alpha_beta'; radar YAML '{radarPath}' uses tracker kind '{trackerKind}'. " +
                    "Choose an alpha-beta tracker radar or tune an IMM-compatible tracker field instead.");
            }

            string leaf = tail["tracker.".Length..];
            double initial = leaf == "alpha_gain" ? TrackerConfig.DefaultAlphaGain : TrackerConfig.DefaultBetaGain;
            if (TryGetMapping(trackerMapping, leaf, out YamlNode? leafNode))
            {
                initial = ParseNumericLeaf(leafNode, path);
            }

            return new ParameterBinding(path, -1, BindingKind.TrackerGain, leaf, tail, initial);
        }

        // Hardware-override or other existing numeric scalar: it must exist and parse as a finite number.
        YamlMappingNode current = scope;
        string[] existingSegments = tail.Split('.');
        for (int s = 0; s < existingSegments.Length - 1; s++)
        {
            string segment = existingSegments[s];
            if (!TryGetMapping(current, segment, out YamlNode? next))
            {
                throw new FitSpecException($"parameter '{path}' does not exist in radar YAML '{radarPath}' (missing '{segment}')");
            }

            current = next as YamlMappingNode
                ?? throw new FitSpecException($"parameter '{path}' does not exist in radar YAML '{radarPath}' ('{segment}' is not a mapping)");
        }

        string leafKey = existingSegments[^1];
        if (!TryGetMapping(current, leafKey, out YamlNode? existingLeaf))
        {
            throw new FitSpecException($"parameter '{path}' does not exist in radar YAML '{radarPath}'");
        }

        double existingValue = ParseNumericLeaf(existingLeaf, path);
        return new ParameterBinding(path, inProfile ? profileIndex : -1, BindingKind.Existing, leafKey, tail, existingValue);
    }

    private static double ParseNumericLeaf(YamlNode node, string path)
    {
        if (node is not YamlScalarNode { Value: string text } ||
            !double.TryParse(text, NumberStyles.Float, CultureInfo.InvariantCulture, out double value) ||
            !double.IsFinite(value))
        {
            throw new FitSpecException($"parameter '{path}' must address a finite numeric scalar value in the radar YAML");
        }

        return value;
    }

    private static double ImmDefault(string field)
    {
        foreach ((string key, string value) in ImmDefaults)
        {
            if (string.Equals(key, field, StringComparison.Ordinal))
            {
                return double.Parse(value, NumberStyles.Float, CultureInfo.InvariantCulture);
            }
        }

        throw new ArgumentOutOfRangeException(nameof(field));
    }

    private static double FrontEndDefault(string field)
    {
        FrontEndConfig d = FrontEndConfig.LegacyRadarDefault;
        return field switch
        {
            "false_alarm_probability_pfa" => d.FalseAlarmProbabilityPfa,
            "mlc_notch_half_width_mps" => d.MlcNotchHalfWidthMps,
            "blind_speed_half_width_mps" => d.BlindSpeedHalfWidthMps,
            "monopulse_slope_km" => d.MonopulseSlopeKm,
            "glint_factor" => d.GlintFactor,
            "look_down_clutter_sigma0_lin" => d.LookDownClutterSigma0Lin,
            "chaff_in_cell_rcs_m2" => d.ChaffInCellRcsM2,
            "origin_altitude_m" => d.OriginAltitudeM,
            _ => throw new ArgumentOutOfRangeException(nameof(field)),
        };
    }

    private static double CcmDefault(string field)
    {
        CcmConfig d = CcmConfig.LegacyRadarDefault;
        return field switch
        {
            "slb_guard_ratio_lin" => d.SlbGuardRatioLin,
            "slc_null_depth_lin" => d.SlcNullDepthLin,
            "leading_edge_range_gate_m" => d.LeadingEdgeRangeGateM,
            "range_rate_consistency_tol_mps" => d.RangeRateConsistencyTolMps,
            "conical_scan_am_sensitivity_rad" => d.ConicalScanAmSensitivityRad,
            "cross_eye_angle_scale_rad" => d.CrossEyeAngleScaleRad,
            "cross_eye_phase_anomaly_tol_rad" => d.CrossEyePhaseAnomalyTolRad,
            _ => throw new ArgumentOutOfRangeException(nameof(field)),
        };
    }

    private static (string Key, string Value)[] FrontEndDefaults()
    {
        FrontEndConfig d = FrontEndConfig.LegacyRadarDefault;
        return
        [
            ("false_alarm_probability_pfa", FormatNumber(d.FalseAlarmProbabilityPfa)),
            ("cfar_reference_cells_half_n", d.CfarReferenceCellsHalfN.ToString(CultureInfo.InvariantCulture)),
            ("non_coherent_integrations_n", d.NonCoherentIntegrationsN.ToString(CultureInfo.InvariantCulture)),
            ("mlc_notch_half_width_mps", FormatNumber(d.MlcNotchHalfWidthMps)),
            ("blind_speed_half_width_mps", FormatNumber(d.BlindSpeedHalfWidthMps)),
            ("monopulse_slope_km", FormatNumber(d.MonopulseSlopeKm)),
            ("glint_factor", FormatNumber(d.GlintFactor)),
            ("look_down_clutter_sigma0_lin", FormatNumber(d.LookDownClutterSigma0Lin)),
            ("chaff_in_cell_rcs_m2", FormatNumber(d.ChaffInCellRcsM2)),
            ("origin_altitude_m", FormatNumber(d.OriginAltitudeM)),
            ("bypass_coherent_filter", d.BypassCoherentFilter ? "true" : "false"),
            ("bypass_cfar_threshold", d.BypassCfarThreshold ? "true" : "false"),
        ];
    }

    private static (string Key, string Value)[] CcmDefaults()
    {
        CcmConfig d = CcmConfig.LegacyRadarDefault;
        return
        [
            ("slb_guard_ratio_lin", FormatNumber(d.SlbGuardRatioLin)),
            ("slc_null_depth_lin", FormatNumber(d.SlcNullDepthLin)),
            ("leading_edge_range_gate_m", FormatNumber(d.LeadingEdgeRangeGateM)),
            ("range_rate_consistency_tol_mps", FormatNumber(d.RangeRateConsistencyTolMps)),
            ("conical_scan_am_sensitivity_rad", FormatNumber(d.ConicalScanAmSensitivityRad)),
            ("cross_eye_angle_scale_rad", FormatNumber(d.CrossEyeAngleScaleRad)),
            ("cross_eye_phase_anomaly_tol_rad", FormatNumber(d.CrossEyePhaseAnomalyTolRad)),
            ("bypass_ccm_gates", d.BypassCcmGates ? "true" : "false"),
        ];
    }

    private static string FormatNumber(double value) => value.ToString("R", CultureInfo.InvariantCulture);

    internal static YamlMappingNode GetProfileScope(YamlMappingNode root, int profileIndex)
    {
        if (!TryGetMapping(root, "mode_profiles", out YamlNode? node) || node is not YamlSequenceNode sequence ||
            profileIndex < 0 || profileIndex >= sequence.Children.Count)
        {
            throw new InvalidCandidateException($"mode_profiles[{profileIndex}] is not available in the radar YAML");
        }

        return sequence.Children[profileIndex] as YamlMappingNode
            ?? throw new InvalidCandidateException($"mode_profiles[{profileIndex}] is not a mapping");
    }

    private static YamlMappingNode GetRequiredMapping(YamlMappingNode parent, string key, string path)
    {
        if (!TryGetMapping(parent, key, out YamlNode? node) || node is not YamlMappingNode mapping)
        {
            throw new InvalidCandidateException($"parameter '{path}': '{key}' is missing or not a mapping in the radar YAML");
        }

        return mapping;
    }

    private static YamlMappingNode GetOrCreateBlock(YamlMappingNode parent, string blockName, (string Key, string Value)[] defaults)
    {
        if (TryGetMapping(parent, blockName, out YamlNode? node))
        {
            return node as YamlMappingNode
                ?? throw new InvalidCandidateException($"'{blockName}' in the radar YAML is not a mapping");
        }

        YamlMappingNode block = BuildMapping(defaults);
        parent.Add(new YamlScalarNode(blockName), block);
        return block;
    }

    private static YamlMappingNode BuildMapping((string Key, string Value)[] entries)
    {
        var mapping = new YamlMappingNode();
        foreach ((string key, string value) in entries)
        {
            mapping.Add(new YamlScalarNode(key), new YamlScalarNode(value) { Style = ScalarStyle.Plain });
        }

        return mapping;
    }

    private static void SetScalar(YamlMappingNode parent, string key, string formattedValue)
    {
        var replacement = new YamlScalarNode(formattedValue) { Style = ScalarStyle.Plain };
        YamlNode? keyNode = null;
        foreach (KeyValuePair<YamlNode, YamlNode> pair in parent.Children)
        {
            if (pair.Key is YamlScalarNode { Value: string existingKey } && string.Equals(existingKey, key, StringComparison.Ordinal))
            {
                keyNode = pair.Key;
                break;
            }
        }

        if (keyNode is not null)
        {
            parent.Children[keyNode] = replacement;
            return;
        }

        parent.Add(new YamlScalarNode(key), replacement);
    }

    private static bool TryGetMapping(YamlMappingNode mapping, string key, [NotNullWhen(true)] out YamlNode? value)
    {
        foreach (KeyValuePair<YamlNode, YamlNode> pair in mapping.Children)
        {
            if (pair.Key is YamlScalarNode { Value: string existingKey } && string.Equals(existingKey, key, StringComparison.Ordinal))
            {
                value = pair.Value;
                return true;
            }
        }

        value = null;
        return false;
    }

    private static string? ScalarText(YamlMappingNode mapping, string key) =>
        TryGetMapping(mapping, key, out YamlNode? node) && node is YamlScalarNode { Value: string text } ? text : null;

    private static string Serialize(YamlMappingNode root)
    {
        var document = new YamlDocument(root);
        var stream = new YamlStream(document);
        using var writer = new StringWriter(CultureInfo.InvariantCulture);
        stream.Save(writer, assignAnchors: false);
        return writer.ToString();
    }

    // ---------------------------------------------------------------------------------------------
    // Modular component resolution (radar): mirrors ConfigBaker's ref/override rules so that the
    // patched document can be handed to ConfigBaker.Bake(patchedYaml, configRoot) with no refs left.
    // ---------------------------------------------------------------------------------------------

    /// <summary>Reads at most ConfigBaker's 1 MiB YAML character budget from a file without writing anything.</summary>
    private static string ReadBoundedYaml(string path)
    {
        using var reader = new StreamReader(path, Encoding.UTF8, detectEncodingFromByteOrderMarks: true);
        var buffer = new char[MaxYamlCharacters + 1];
        int length = reader.ReadBlock(buffer, 0, buffer.Length);
        if (length > MaxYamlCharacters)
        {
            throw new InvalidDataException("YAML asset exceeds the supported size.");
        }

        return new string(buffer, 0, length);
    }

    /// <summary>
    /// Mirrors ConfigBaker.ValidateYamlStructure: rejects anchors, aliases, explicit tags, merge keys,
    /// non-scalar or duplicate mapping keys, and nesting deeper than 16. Called for the radar YAML and for
    /// every referenced component before they are parsed into the representational model.
    /// </summary>
    private static void ValidateYamlStructure(string source, string description)
    {
        try
        {
            var parser = new Parser(new StringReader(source));
            int depth = 0;
            while (parser.MoveNext())
            {
                switch (parser.Current)
                {
                    case AnchorAlias:
                    case NodeEvent node when !node.Anchor.IsEmpty || !node.Tag.IsEmpty:
                        throw new InvalidDataException("YAML aliases, anchors and explicit tags are unsupported.");
                    case MappingStart or SequenceStart:
                        if (++depth > MaxYamlNestingDepth)
                        {
                            throw new InvalidDataException("YAML nesting exceeds the supported depth.");
                        }

                        break;
                    case MappingEnd or SequenceEnd:
                        depth--;
                        break;
                }
            }

            var yaml = new YamlStream();
            yaml.Load(new StringReader(source));
            foreach (YamlDocument document in yaml.Documents)
            {
                ValidateYamlMappingKeys(document.RootNode);
            }
        }
        catch (YamlException error)
        {
            throw new InvalidDataException($"{description} is not valid YAML: {error.Message}", error);
        }
    }

    private static void ValidateYamlMappingKeys(YamlNode node)
    {
        switch (node)
        {
            case YamlMappingNode mapping:
                var keys = new HashSet<string>(StringComparer.Ordinal);
                foreach (KeyValuePair<YamlNode, YamlNode> pair in mapping.Children)
                {
                    if (pair.Key is not YamlScalarNode { Value: string key } || key == "<<" || !keys.Add(key))
                    {
                        throw new InvalidDataException("YAML mappings require unique scalar keys and no merge keys.");
                    }

                    ValidateYamlMappingKeys(pair.Value);
                }

                break;
            case YamlSequenceNode sequence:
                foreach (YamlNode child in sequence.Children)
                {
                    ValidateYamlMappingKeys(child);
                }

                break;
        }
    }

    private static YamlMappingNode ParseMapping(string source, string description)
    {
        try
        {
            var stream = new YamlStream();
            stream.Load(new StringReader(source));
            if (stream.Documents.Count != 1)
            {
                throw new InvalidDataException($"{description} must contain exactly one YAML document");
            }

            return stream.Documents[0].RootNode as YamlMappingNode
                ?? throw new InvalidDataException($"{description} must have a mapping at the document root");
        }
        catch (YamlException error)
        {
            throw new InvalidDataException($"{description} is not valid YAML: {error.Message}", error);
        }
        catch (ArgumentException error)
        {
            throw new InvalidDataException($"{description} has duplicate or invalid mapping keys: {error.Message}", error);
        }
    }

    private static YamlMappingNode ResolveOwnerMapping(YamlMappingNode owner, string ownerKind, string configRoot, List<string> active)
    {
        var result = new YamlMappingNode();
        foreach (KeyValuePair<YamlNode, YamlNode> pair in owner.Children)
        {
            if (pair.Key is not YamlScalarNode { Value: string key })
            {
                throw new InvalidDataException("expected scalar mapping keys");
            }

            if (string.Equals(key, RefKey, StringComparison.Ordinal))
            {
                throw new InvalidDataException("'ref' is only permitted inside an allowed component field");
            }

            YamlNode value;
            if (ownerKind == "radar" && string.Equals(key, "mode_profiles", StringComparison.Ordinal) && pair.Value is YamlSequenceNode sequence)
            {
                value = ResolveModeProfiles(sequence, configRoot, active);
            }
            else if (ownerKind == "radar" && IsComponentField(key))
            {
                value = ResolveOwnerField(key, pair.Value, configRoot, active);
            }
            else
            {
                value = ClonePlain(pair.Value);
            }

            result.Add(new YamlScalarNode(key), value);
        }

        return result;
    }

    private static bool IsComponentField(string key)
    {
        foreach ((string field, string _) in RadarComponentFields)
        {
            if (string.Equals(field, key, StringComparison.Ordinal))
            {
                return true;
            }
        }

        return false;
    }

    private static string? ExpectedComponentType(string fieldKey)
    {
        foreach ((string field, string type) in RadarComponentFields)
        {
            if (string.Equals(field, fieldKey, StringComparison.Ordinal))
            {
                return type;
            }
        }

        return null;
    }

    private static YamlSequenceNode ResolveModeProfiles(YamlSequenceNode profiles, string configRoot, List<string> active)
    {
        var result = new YamlSequenceNode();
        foreach (YamlNode profileNode in profiles.Children)
        {
            if (profileNode is not YamlMappingNode profileMapping)
            {
                result.Add(ClonePlain(profileNode));
                continue;
            }

            var transformed = new YamlMappingNode();
            foreach (KeyValuePair<YamlNode, YamlNode> pair in profileMapping.Children)
            {
                if (pair.Key is not YamlScalarNode { Value: string key })
                {
                    throw new InvalidDataException("expected scalar mapping keys in a mode_profiles entry");
                }

                if (string.Equals(key, RefKey, StringComparison.Ordinal))
                {
                    throw new InvalidDataException("'ref' is only permitted inside an allowed component field");
                }

                YamlNode value = Array.IndexOf(ProfileComponentFields, key) >= 0
                    ? ResolveOwnerField(key, pair.Value, configRoot, active)
                    : ClonePlain(pair.Value);
                transformed.Add(new YamlScalarNode(key), value);
            }

            result.Add(transformed);
        }

        return result;
    }

    private static YamlNode ResolveOwnerField(string fieldKey, YamlNode value, string configRoot, List<string> active)
    {
        string? expectedType = ExpectedComponentType(fieldKey);
        if (expectedType is not null && value is YamlMappingNode mapping && HasKey(mapping, RefKey))
        {
            return ResolveReference(fieldKey, expectedType, mapping, configRoot, active);
        }

        return ClonePlain(value);
    }

    private static YamlMappingNode ResolveReference(string fieldKey, string expectedType, YamlMappingNode referenceNode, string configRoot, List<string> active)
    {
        string? rawRef = null;
        YamlMappingNode? overrideMapping = null;
        foreach (KeyValuePair<YamlNode, YamlNode> pair in referenceNode.Children)
        {
            if (pair.Key is not YamlScalarNode { Value: string key })
            {
                throw new InvalidDataException("expected scalar mapping keys in a component reference");
            }

            if (string.Equals(key, RefKey, StringComparison.Ordinal))
            {
                if (pair.Value is not YamlScalarNode { Value: string text } || string.IsNullOrEmpty(text))
                {
                    throw new InvalidDataException($"'{fieldKey}': component 'ref' must be a non-empty scalar path");
                }

                rawRef = text;
            }
            else if (string.Equals(key, OverrideKey, StringComparison.Ordinal))
            {
                overrideMapping = pair.Value as YamlMappingNode
                    ?? throw new InvalidDataException($"'{fieldKey}': component 'override' must be a non-null mapping");
            }
            else
            {
                throw new InvalidDataException($"'{fieldKey}': a component reference permits only 'ref' and optional 'override' (found '{key}')");
            }
        }

        if (rawRef is null)
        {
            throw new InvalidDataException($"'{fieldKey}': missing key 'ref'");
        }

        if (!(rawRef.EndsWith(".yaml", StringComparison.Ordinal) || rawRef.EndsWith(".yml", StringComparison.Ordinal)))
        {
            throw new InvalidDataException($"'{fieldKey}': component reference '{rawRef}' must be a relative .yaml or .yml path");
        }

        string normalized;
        try
        {
            normalized = SimDef.NormalizePackPath(rawRef);
        }
        catch (Exception error) when (error is ArgumentException or InvalidDataException)
        {
            throw new InvalidDataException($"'{fieldKey}': invalid component reference '{rawRef}': {error.Message}", error);
        }

        if (active.Exists(path => string.Equals(path, normalized, StringComparison.Ordinal)))
        {
            throw new InvalidDataException($"circular component reference '{normalized}'");
        }

        if (active.Count >= MaxComponentNestingDepth)
        {
            throw new InvalidDataException($"component nesting exceeds the maximum depth of {MaxComponentNestingDepth}");
        }

        string fullRoot = Path.GetFullPath(configRoot);
        FileAttributes rootAttributes;
        try
        {
            rootAttributes = File.GetAttributes(fullRoot);
        }
        catch (Exception error) when (error is IOException or UnauthorizedAccessException)
        {
            throw new InvalidDataException($"unable to load component '{normalized}': {error.Message}", error);
        }

        if ((rootAttributes & FileAttributes.ReparsePoint) != 0)
        {
            throw new InvalidDataException("component source root must not be a link or reparse point");
        }

        if ((rootAttributes & FileAttributes.Directory) == 0)
        {
            throw new InvalidDataException("component source root must be a directory");
        }

        // Resolve and validate every path segment the same way ConfigBaker's file component resolver
        // does: stay under config_root and refuse reparse points (symlinks/junctions) on the way.
        string fullPath = fullRoot;
        string[] pathParts = normalized.Split('/');
        for (int index = 0; index < pathParts.Length; index++)
        {
            fullPath = Path.Combine(fullPath, pathParts[index]);
            string full = Path.GetFullPath(fullPath);
            string relative = Path.GetRelativePath(fullRoot, full);
            if (relative == "." || Path.IsPathRooted(relative) || relative == ".." ||
                relative.StartsWith(".." + Path.DirectorySeparatorChar, StringComparison.Ordinal) ||
                relative.StartsWith(".." + Path.AltDirectorySeparatorChar, StringComparison.Ordinal))
            {
                throw new InvalidDataException($"component reference '{normalized}' escapes the config root");
            }

            FileAttributes attributes;
            try
            {
                attributes = File.GetAttributes(full);
            }
            catch (Exception error) when (error is FileNotFoundException or DirectoryNotFoundException)
            {
                throw new InvalidDataException($"unable to load component '{normalized}': file not found under config root '{fullRoot}'");
            }
            catch (Exception error) when (error is IOException or UnauthorizedAccessException)
            {
                throw new InvalidDataException($"unable to load component '{normalized}': {error.Message}", error);
            }

            if ((attributes & FileAttributes.ReparsePoint) != 0)
            {
                throw new InvalidDataException($"component reference '{normalized}' must not traverse links");
            }

            bool directory = (attributes & FileAttributes.Directory) != 0;
            if ((index < pathParts.Length - 1 && !directory) || (index == pathParts.Length - 1 && directory))
            {
                throw new InvalidDataException($"component reference '{normalized}' is not a regular file under the config root");
            }

            fullPath = full;
        }

        string source;
        try
        {
            source = ReadBoundedYaml(fullPath);
            ValidateYamlStructure(source, $"component '{normalized}'");
        }
        catch (InvalidDataException error)
        {
            throw new InvalidDataException($"unable to load component '{normalized}': {error.Message}", error);
        }
        catch (Exception error) when (error is IOException or UnauthorizedAccessException)
        {
            throw new InvalidDataException($"unable to load component '{normalized}': {error.Message}", error);
        }

        YamlMappingNode componentRoot = ParseMapping(source, $"component '{normalized}'");
        string? componentType = null;
        YamlMappingNode? spec = null;
        foreach (KeyValuePair<YamlNode, YamlNode> pair in componentRoot.Children)
        {
            if (pair.Key is not YamlScalarNode { Value: string key })
            {
                throw new InvalidDataException($"component '{normalized}': expected scalar mapping keys");
            }

            if (string.Equals(key, "component", StringComparison.Ordinal))
            {
                componentType = pair.Value is YamlScalarNode { Value: string type } ? type : null;
            }
            else if (string.Equals(key, "spec", StringComparison.Ordinal))
            {
                spec = pair.Value as YamlMappingNode;
            }
            else
            {
                throw new InvalidDataException($"component '{normalized}': unknown root key '{key}' in a component YAML file");
            }
        }

        if (string.IsNullOrEmpty(componentType))
        {
            throw new InvalidDataException($"component '{normalized}': missing or invalid 'component' type");
        }

        if (spec is null)
        {
            throw new InvalidDataException($"component '{normalized}': a component YAML requires a non-null 'spec' mapping");
        }

        if (!string.Equals(componentType, expectedType, StringComparison.Ordinal))
        {
            throw new InvalidDataException($"component '{normalized}' has type '{componentType}', expected '{expectedType}' for field '{fieldKey}'");
        }

        active.Add(normalized);
        try
        {
            var merged = (YamlMappingNode)CloneNode(spec);
            if (overrideMapping is not null)
            {
                MergeMappings(merged, overrideMapping);
            }

            RejectNestedReferences(merged, $"component '{normalized}'");
            return merged;
        }
        finally
        {
            active.RemoveAt(active.Count - 1);
        }
    }

    private static void MergeMappings(YamlMappingNode target, YamlMappingNode overrides)
    {
        foreach (KeyValuePair<YamlNode, YamlNode> pair in overrides.Children)
        {
            if (pair.Key is not YamlScalarNode { Value: string key })
            {
                throw new InvalidDataException("expected scalar mapping keys in a component override");
            }

            YamlNode? existing = null;
            bool found = false;
            foreach (KeyValuePair<YamlNode, YamlNode> targetPair in target.Children)
            {
                if (targetPair.Key is YamlScalarNode { Value: string targetKey } && string.Equals(targetKey, key, StringComparison.Ordinal))
                {
                    existing = targetPair.Value;
                    found = true;
                    break;
                }
            }

            if (!found)
            {
                target.Add(new YamlScalarNode(key), CloneNode(pair.Value));
                continue;
            }

            if (existing is YamlMappingNode || pair.Value is YamlMappingNode)
            {
                if (existing is not YamlMappingNode targetMapping || pair.Value is not YamlMappingNode overrideMapping)
                {
                    throw new InvalidDataException($"cannot override YAML {YamlKind(existing!)} with {YamlKind(pair.Value)} at '{key}'");
                }

                MergeMappings(targetMapping, overrideMapping);
            }
            else
            {
                target.Children[new YamlScalarNode(key)] = CloneNode(pair.Value);
            }
        }
    }

    private static string YamlKind(YamlNode node) => node switch
    {
        YamlMappingNode => "mapping",
        YamlSequenceNode => "sequence",
        _ => "scalar",
    };

    private static bool HasKey(YamlMappingNode mapping, string name)
    {
        foreach (KeyValuePair<YamlNode, YamlNode> pair in mapping.Children)
        {
            if (pair.Key is YamlScalarNode { Value: string key } && string.Equals(key, name, StringComparison.Ordinal))
            {
                return true;
            }
        }

        return false;
    }

    private static void RejectNestedReferences(YamlNode node, string description)
    {
        switch (node)
        {
            case YamlMappingNode mapping:
                foreach (KeyValuePair<YamlNode, YamlNode> pair in mapping.Children)
                {
                    if (pair.Key is not YamlScalarNode { Value: string key })
                    {
                        throw new InvalidDataException($"{description}: expected scalar mapping keys");
                    }

                    if (string.Equals(key, RefKey, StringComparison.Ordinal))
                    {
                        throw new InvalidDataException($"{description}: component references are not permitted at this field");
                    }

                    RejectNestedReferences(pair.Value, description);
                }

                break;
            case YamlSequenceNode sequence:
                foreach (YamlNode child in sequence.Children)
                {
                    RejectNestedReferences(child, description);
                }

                break;
        }
    }

    private static YamlNode ClonePlain(YamlNode value)
    {
        RejectNestedReferences(value, "plain field");
        return CloneNode(value);
    }

    private static YamlNode CloneNode(YamlNode node) => node switch
    {
        YamlMappingNode mapping => CloneMapping(mapping),
        YamlSequenceNode sequence => CloneSequence(sequence),
        YamlScalarNode scalar => new YamlScalarNode(scalar.Value ?? string.Empty) { Style = scalar.Style },
        _ => throw new InvalidDataException("unsupported YAML node"),
    };

    private static YamlMappingNode CloneMapping(YamlMappingNode mapping)
    {
        var clone = new YamlMappingNode();
        foreach (KeyValuePair<YamlNode, YamlNode> pair in mapping.Children)
        {
            clone.Add(CloneNode(pair.Key), CloneNode(pair.Value));
        }

        return clone;
    }

    private static YamlSequenceNode CloneSequence(YamlSequenceNode sequence)
    {
        var clone = new YamlSequenceNode();
        foreach (YamlNode child in sequence.Children)
        {
            clone.Add(CloneNode(child));
        }

        return clone;
    }

    private enum BindingKind
    {
        Existing,
        FrontEnd,
        Ccm,
        TrackerImm,
        TrackerGain,
    }

    private sealed class ParameterBinding
    {
        public ParameterBinding(string path, int profileIndex, BindingKind kind, string leaf, string tail, double initialValue)
        {
            Path = path;
            ProfileIndex = profileIndex;
            Kind = kind;
            Leaf = leaf;
            Tail = tail;
            InitialValue = initialValue;
        }

        public string Path { get; }

        /// <summary>Authored mode_profiles index, or -1 for the top-level radar document.</summary>
        public int ProfileIndex { get; }

        public BindingKind Kind { get; }

        public string Leaf { get; }

        /// <summary>Path relative to the profile scope (or the top-level radar root).</summary>
        public string Tail { get; }

        public double InitialValue { get; }
    }
}
