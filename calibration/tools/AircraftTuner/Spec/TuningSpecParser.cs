using System;
using System.Collections.Generic;
using System.Globalization;
using System.IO;
using System.Linq;
using System.Text.RegularExpressions;
using AircraftTuner.Engine;
using AircraftTuner.Model;
using YamlDotNet.RepresentationModel;

namespace AircraftTuner.Spec;

/// <summary>Parses the strict versioned aircraft tuning specification.</summary>
public static class TuningSpecParser
{
    public const int SupportedSchemaVersion = 1;

    private static readonly Regex Sha256Pattern = new("^[0-9a-fA-F]{64}$", RegexOptions.CultureInvariant);

    public static TuningSpec Load(string specPath, string? baseDirectory = null)
    {
        if (string.IsNullOrWhiteSpace(specPath))
        {
            throw new TuningSpecException("spec path must be non-empty");
        }

        string fullSpecPath = Path.GetFullPath(specPath);
        string baseDir = string.IsNullOrWhiteSpace(baseDirectory) ? Directory.GetCurrentDirectory() : Path.GetFullPath(baseDirectory);
        string specDir = Path.GetDirectoryName(fullSpecPath) ?? baseDir;
        YamlMappingNode rootNode;
        try
        {
            rootNode = YamlStrictLoader.LoadRootMapping(fullSpecPath);
        }
        catch (TuningSpecException)
        {
            throw;
        }

        var root = new SpecMapping(rootNode, "tuning spec");
        root.RequireOnly(
            "schema_version",
            "profile",
            "aircraft",
            "baseline",
            "controller",
            "scenarios",
            "perturbations",
            "gates",
            "soft_cost",
            "evaluation",
            "search",
            "output");

        int schemaVersion = root.RequireInt("schema_version");
        if (schemaVersion != SupportedSchemaVersion)
        {
            throw new TuningSpecException(
                $"unsupported schema_version {schemaVersion}; this build supports schema_version {SupportedSchemaVersion}");
        }

        string profile = root.RequireNonEmptyString("profile");
        AircraftSpec aircraft = ParseAircraft(root.RequireNode("aircraft"), baseDir, specDir);
        BaselineSpec baseline = ParseBaseline(root.RequireNode("baseline"));
        ControllerSpec controller = ParseController(root.RequireNode("controller"));
        ScenarioSuite scenarios = ParseScenarios(root.RequireNode("scenarios"));
        IReadOnlyList<PerturbationSpec> perturbations = ParsePerturbations(root, profile);
        GateSpec gates = ParseGates(root.RequireNode("gates"));
        SoftCostSpec softCost = ParseSoftCost(root.RequireNode("soft_cost"));
        EvaluationSpec evaluation = ParseEvaluation(root.RequireNode("evaluation"), scenarios);
        SearchSpec search = ParseSearch(root.RequireNode("search"));
        OutputSpec output = ParseOutput(root.RequireNode("output"));
        ValidateCrossReferences(baseline, controller, scenarios, perturbations, gates, softCost, search);

        return new TuningSpec(
            schemaVersion,
            profile,
            fullSpecPath,
            aircraft,
            baseline,
            controller,
            scenarios,
            perturbations,
            gates,
            softCost,
            evaluation,
            search,
            output);
    }

    private static AircraftSpec ParseAircraft(YamlNode node, string baseDir, string specDir)
    {
        var mapping = new SpecMapping(node, "aircraft");
        mapping.RequireOnly("config_root", "airframe_yaml", "airframe_key", "atmosphere_yaml", "atmosphere_key", "gross_mass_kg");
        string configRoot = ResolveInputPath(mapping.RequireNonEmptyString("config_root"), baseDir, specDir, "aircraft.config_root", wantDirectory: true);
        string airframeYaml = ResolveInputPath(mapping.RequireNonEmptyString("airframe_yaml"), baseDir, specDir, "aircraft.airframe_yaml", wantDirectory: false);
        string airframeKey = mapping.RequireNonEmptyString("airframe_key");
        string atmosphereYaml = ResolveInputPath(mapping.RequireNonEmptyString("atmosphere_yaml"), baseDir, specDir, "aircraft.atmosphere_yaml", wantDirectory: false);
        string atmosphereKey = mapping.RequireNonEmptyString("atmosphere_key");
        double grossMassKg = mapping.RequireDouble("gross_mass_kg");
        if (!(grossMassKg > 0))
        {
            throw new TuningSpecException("aircraft.gross_mass_kg must be greater than zero");
        }

        return new AircraftSpec(configRoot, airframeYaml, airframeKey, atmosphereYaml, atmosphereKey, grossMassKg);
    }

    private static BaselineSpec ParseBaseline(YamlNode node)
    {
        var mapping = new SpecMapping(node, "baseline");
        mapping.RequireOnly("id", "airframe_yaml_sha256", "airframe_pack_sha256", "atmosphere_pack_sha256", "gate_waivers");
        string id = mapping.RequireNonEmptyString("id");
        IReadOnlyList<string> waivers = mapping.Has("gate_waivers")
            ? mapping.RequireStringSequence("gate_waivers")
            : Array.Empty<string>();
        var seenWaivers = new HashSet<string>(StringComparer.Ordinal);
        foreach (string ruleId in waivers)
        {
            if (ruleId.StartsWith("validity.", StringComparison.Ordinal))
            {
                throw new TuningSpecException($"baseline.gate_waivers cannot waive validity rule '{ruleId}'");
            }

            if (!seenWaivers.Add(ruleId))
            {
                throw new TuningSpecException($"baseline.gate_waivers repeats rule '{ruleId}'");
            }
        }

        return new BaselineSpec(
            id,
            RequireSha256(mapping, "airframe_yaml_sha256"),
            RequireSha256(mapping, "airframe_pack_sha256"),
            RequireSha256(mapping, "atmosphere_pack_sha256"))
        {
            GateWaivers = waivers,
        };
    }

    private static string RequireSha256(SpecMapping mapping, string key)
    {
        string value = mapping.RequireNonEmptyString(key);
        if (!Sha256Pattern.IsMatch(value))
        {
            throw new TuningSpecException($"baseline.{key} must be a 64-character hexadecimal SHA-256 digest");
        }

        return value.ToLowerInvariant();
    }

    private static ControllerSpec ParseController(YamlNode node)
    {
        var mapping = new SpecMapping(node, "controller");
        mapping.RequireOnly("adapter", "parameters");
        string adapter = mapping.RequireNonEmptyString("adapter");
        IReadOnlyList<SpecMapping> items = mapping.RequireMappingSequence("parameters");
        if (items.Count < 3 || items.Count > 8)
        {
            throw new TuningSpecException($"controller.parameters must define 3 to 8 bounded parameters; found {items.Count}");
        }

        var parameters = new List<ParameterSpec>(items.Count);
        var ids = new HashSet<string>(StringComparer.Ordinal);
        var targets = new HashSet<string>(StringComparer.Ordinal);
        foreach (SpecMapping item in items)
        {
            item.RequireOnly("id", "target", "min", "max", "default", "scale", "regularization_weight");
            string id = item.RequireIdentifier("id");
            if (!ids.Add(id))
            {
                throw new TuningSpecException($"controller.parameters has duplicate id '{id}'");
            }

            string target = item.RequireNonEmptyString("target");
            if (!targets.Add(target))
            {
                throw new TuningSpecException($"controller.parameters has duplicate target '{target}'");
            }

            double min = item.RequireDouble("min");
            double max = item.RequireDouble("max");
            double defaultValue = item.RequireDouble("default");
            if (!(min < max))
            {
                throw new TuningSpecException($"controller.parameters[{id}]: min must be strictly less than max");
            }

            if (!(defaultValue >= min && defaultValue <= max))
            {
                throw new TuningSpecException($"controller.parameters[{id}]: default must lie inside [min, max]");
            }

            ParameterScale scale = ParseScale(item.OptionalString("scale", "linear"), $"controller.parameters[{id}].scale");
            if (scale == ParameterScale.Log10 && !(min > 0))
            {
                throw new TuningSpecException($"controller.parameters[{id}]: log10 scale requires min > 0");
            }

            double weight = item.RequireDouble("regularization_weight");
            if (!(weight >= 0))
            {
                throw new TuningSpecException($"controller.parameters[{id}]: regularization_weight must be non-negative");
            }

            parameters.Add(new ParameterSpec(id, target, min, max, defaultValue, scale, weight));
        }

        return new ControllerSpec(adapter, parameters);
    }

    private static ParameterScale ParseScale(string text, string at) => text switch
    {
        "linear" => ParameterScale.Linear,
        "log10" => ParameterScale.Log10,
        _ => throw new TuningSpecException($"{at}: unknown scale '{text}'; expected linear or log10"),
    };

    private static ScenarioSuite ParseScenarios(YamlNode node)
    {
        var mapping = new SpecMapping(node, "scenarios");
        mapping.RequireOnly("train", "holdout");
        IReadOnlyList<ScenarioSpec> train = ParseScenarioSet(mapping, "train");
        IReadOnlyList<ScenarioSpec> holdout = ParseScenarioSet(mapping, "holdout");
        if (train.Count == 0 || holdout.Count == 0)
        {
            throw new TuningSpecException("scenarios.train and scenarios.holdout are both required and must be non-empty");
        }

        var ids = new HashSet<string>(StringComparer.Ordinal);
        foreach (ScenarioSpec scenario in train)
        {
            if (!ids.Add(scenario.Id))
            {
                throw new TuningSpecException($"scenarios has duplicate id '{scenario.Id}'");
            }
        }

        foreach (ScenarioSpec scenario in holdout)
        {
            if (!ids.Add(scenario.Id))
            {
                throw new TuningSpecException($"scenarios has duplicate id '{scenario.Id}'");
            }
        }

        var seeds = new Dictionary<ulong, (string Split, string Id)>();
        foreach ((string split, IReadOnlyList<ScenarioSpec> set) in new[] { ("train", train), ("holdout", holdout) })
        {
            foreach (ScenarioSpec scenario in set)
            {
                if (seeds.TryGetValue(scenario.Seed, out (string Split, string Id) other))
                {
                    throw new TuningSpecException(
                        $"scenarios.{split}[{scenario.Id}]: seed {scenario.Seed} is already used by scenarios.{other.Split}[{other.Id}]; train and held-out validation seeds must be distinct");
                }

                seeds[scenario.Seed] = (split, scenario.Id);
            }
        }

        var trainConditions = new Dictionary<string, string>(StringComparer.Ordinal);
        foreach (ScenarioSpec scenario in train)
        {
            trainConditions.TryAdd(ConditionSignature(scenario), scenario.Id);
        }

        foreach (ScenarioSpec scenario in holdout)
        {
            if (trainConditions.TryGetValue(ConditionSignature(scenario), out string? trainId))
            {
                throw new TuningSpecException(
                    $"scenarios.holdout[{scenario.Id}] duplicates the condition declared by scenarios.train[{trainId}] (protocol, altitude, Mach, trim, throttle, settle, duration, target load factor and stick history); held-out validation conditions must be independent of the search set");
            }
        }

        return new ScenarioSuite(train, holdout);
    }

    private static string ConditionSignature(ScenarioSpec scenario)
    {
        static string Number(double value) => value.ToString("R", CultureInfo.InvariantCulture);

        string stick = string.Join(";", scenario.Stick.Select(segment =>
            $"{Number(segment.FromS)},{Number(segment.ToS)},{Number(segment.Pitch)},{Number(segment.Roll)},{Number(segment.Yaw)}"));
        string target = scenario.TargetLoadFactor is { } value ? Number(value) : "none";
        return $"{scenario.Protocol}|{Number(scenario.AltitudeM)}|{Number(scenario.Mach)}|{scenario.Trim}|{Number(scenario.Throttle)}|{Number(scenario.SettleS)}|{Number(scenario.DurationS)}|{target}|{stick}";
    }

    private static IReadOnlyList<ScenarioSpec> ParseScenarioSet(SpecMapping parent, string key)
    {
        var result = new List<ScenarioSpec>();
        foreach (SpecMapping item in parent.RequireMappingSequence(key))
        {
            string at = $"scenarios.{key}[{result.Count}]";
            item.RequireOnly(
                "id",
                "protocol",
                "altitude_m",
                "mach",
                "trim",
                "throttle",
                "settle_s",
                "duration_s",
                "seed",
                "stick",
                "target_load_factor");
            string id = item.RequireIdentifier("id");
            at = $"scenarios.{key}[{id}]";
            ScenarioProtocol protocol = ParseProtocol(item.RequireNonEmptyString("protocol"), at + ".protocol");
            double altitude = item.RequireDouble("altitude_m");
            double mach = item.RequireDouble("mach");
            double throttle = item.RequireDouble("throttle");
            double settle = item.OptionalDouble("settle_s", 0.0);
            double duration = item.RequireDouble("duration_s");
            ulong seed = item.RequireULong("seed");
            ScenarioTrim trim = ParseTrim(item.RequireNonEmptyString("trim"), at + ".trim");
            if (altitude < 0.0 || altitude > 25000.0)
            {
                throw new TuningSpecException($"{at}: altitude_m must lie in [0, 25000]");
            }

            if (!(mach > 0.0) || mach > 3.0)
            {
                throw new TuningSpecException($"{at}: mach must lie in (0, 3]");
            }

            if (throttle < 0.0 || throttle > 1.0)
            {
                throw new TuningSpecException($"{at}: throttle must lie in [0, 1]");
            }

            if (settle < 0.0 || settle > 10.0)
            {
                throw new TuningSpecException($"{at}: settle_s must lie in [0, 10]");
            }

            if (trim == ScenarioTrim.Untrimmed && settle != 0.0)
            {
                throw new TuningSpecException($"{at}: untrimmed scenarios must use settle_s: 0");
            }

            if (!(duration > 0.0) || duration > 60.0)
            {
                throw new TuningSpecException($"{at}: duration_s must lie in (0, 60]");
            }

            IReadOnlyList<StickSegment> stick = ParseStick(item, duration, at);
            double? targetLoad = item.OptionalNullableDouble("target_load_factor");
            if (protocol == ScenarioProtocol.LoadedRollingPull)
            {
                if (targetLoad is not { } target || !(target > 1.0) || target > 12.0)
                {
                    throw new TuningSpecException($"{at}: loaded_rolling_pull requires target_load_factor in (1, 12]");
                }
            }
            else if (targetLoad.HasValue)
            {
                throw new TuningSpecException($"{at}: target_load_factor is accepted only on loaded_rolling_pull scenarios");
            }

            result.Add(new ScenarioSpec(id, protocol, altitude, mach, trim, throttle, settle, duration, seed, stick, targetLoad));
        }

        return result;
    }

    private static IReadOnlyList<StickSegment> ParseStick(SpecMapping scenario, double duration, string at)
    {
        IReadOnlyList<SpecMapping> items = scenario.RequireMappingSequence("stick");
        if (items.Count == 0)
        {
            throw new TuningSpecException($"{at}.stick must contain at least one segment");
        }

        var segments = new List<StickSegment>(items.Count);
        double previousTo = -1.0;
        foreach (SpecMapping item in items)
        {
            int index = segments.Count;
            item.RequireOnly("from_s", "to_s", "pitch", "roll", "yaw");
            double from = item.RequireDouble("from_s");
            double to = item.RequireDouble("to_s");
            double pitch = item.OptionalDouble("pitch", 0.0);
            double roll = item.OptionalDouble("roll", 0.0);
            double yaw = item.OptionalDouble("yaw", 0.0);
            if (from < 0.0 || !(to > from) || to > duration + 1e-9)
            {
                throw new TuningSpecException($"{at}.stick[{index}]: require 0 <= from_s < to_s <= duration_s");
            }

            if (from < previousTo - 1e-9)
            {
                throw new TuningSpecException($"{at}.stick[{index}]: segments must be ordered and non-overlapping");
            }

            foreach ((string axis, double value) in new[] { ("pitch", pitch), ("roll", roll), ("yaw", yaw) })
            {
                if (value < -1.0 || value > 1.0)
                {
                    throw new TuningSpecException($"{at}.stick[{index}].{axis} must lie in [-1, 1]");
                }
            }

            if (pitch == 0.0 && roll == 0.0 && yaw == 0.0)
            {
                throw new TuningSpecException($"{at}.stick[{index}] must command at least one non-zero axis increment");
            }

            segments.Add(new StickSegment(from, to, pitch, roll, yaw));
            previousTo = to;
        }

        return segments;
    }

    private static ScenarioProtocol ParseProtocol(string text, string at) => text switch
    {
        "pitch_pull" => ScenarioProtocol.PitchPull,
        "pitch_reversal" => ScenarioProtocol.PitchReversal,
        "roll_pulse" => ScenarioProtocol.RollPulse,
        "yaw_doublet" => ScenarioProtocol.YawDoublet,
        "opposite_stick_reversal" => ScenarioProtocol.OppositeStickReversal,
        "loaded_rolling_pull" => ScenarioProtocol.LoadedRollingPull,
        _ => throw new TuningSpecException($"{at}: unknown protocol '{text}'"),
    };

    private static ScenarioTrim ParseTrim(string text, string at) => text switch
    {
        "trimmed" => ScenarioTrim.Trimmed,
        "untrimmed" => ScenarioTrim.Untrimmed,
        _ => throw new TuningSpecException($"{at}: unknown trim '{text}'; expected trimmed or untrimmed"),
    };

    private static IReadOnlyList<PerturbationSpec> ParsePerturbations(SpecMapping root, string profile)
    {
        var result = new List<PerturbationSpec>();
        if (!root.Has("perturbations"))
        {
            return result;
        }

        var ids = new HashSet<string>(StringComparer.Ordinal);
        foreach (SpecMapping item in root.RequireMappingSequence("perturbations"))
        {
            int index = result.Count;
            item.RequireOnly("id", "kind", "multiplier");
            string at = $"perturbations[{index}]";
            string id = item.RequireIdentifier("id");
            if (string.Equals(id, "nominal", StringComparison.Ordinal))
            {
                throw new TuningSpecException($"{at}: perturbation id 'nominal' is reserved");
            }

            if (!ids.Add(id))
            {
                throw new TuningSpecException($"perturbations has duplicate id '{id}'");
            }

            string kind = item.RequireNonEmptyString("kind");
            double multiplier = item.RequireDouble("multiplier");
            if (!(multiplier > 0.0) || multiplier > 10.0)
            {
                throw new TuningSpecException($"{at}: multiplier must lie in (0, 10]");
            }

            result.Add(new PerturbationSpec(id, kind, multiplier));
        }

        _ = profile;
        return result;
    }

    private static GateSpec ParseGates(YamlNode node)
    {
        var mapping = new SpecMapping(node, "gates");
        mapping.RequireOnly("rules");
        IReadOnlyList<SpecMapping> items = mapping.RequireMappingSequence("rules");
        if (items.Count == 0)
        {
            throw new TuningSpecException("gates.rules must contain at least one rule");
        }

        var rules = new List<GateRuleSpec>(items.Count);
        var ids = new HashSet<string>(StringComparer.Ordinal);
        foreach (SpecMapping item in items)
        {
            item.RequireOnly(
                "id",
                "category",
                "metric",
                "protocols",
                "min",
                "max",
                "baseline_max_regression_fraction",
                "baseline_min_retention_fraction",
                "corner_overrides");
            string id = item.RequireIdentifier("id");
            if (id.StartsWith("validity.", StringComparison.Ordinal))
            {
                throw new TuningSpecException($"gates.rules cannot declare reserved validity rule id '{id}'");
            }

            if (!ids.Add(id))
            {
                throw new TuningSpecException($"gates.rules has duplicate id '{id}'");
            }

            GateCategory category = ParseGateCategory(item.RequireNonEmptyString("category"), $"gates.rules[{id}].category");
            string metric = item.RequireNonEmptyString("metric");
            if (!MetricCatalog.IsKnown(metric))
            {
                throw new TuningSpecException($"gates.rules[{id}]: unknown metric '{metric}'");
            }

            IReadOnlyList<ScenarioProtocol> protocols = ParseProtocolList(item, id);
            double? min = item.OptionalNullableDouble("min");
            double? max = item.OptionalNullableDouble("max");
            double? maxRegression = item.OptionalNullableDouble("baseline_max_regression_fraction");
            double? minRetention = item.OptionalNullableDouble("baseline_min_retention_fraction");
            if (min.HasValue && max.HasValue && min.Value > max.Value)
            {
                throw new TuningSpecException($"gates.rules[{id}]: min cannot exceed max");
            }

            if (!min.HasValue && !max.HasValue && !maxRegression.HasValue && !minRetention.HasValue)
            {
                throw new TuningSpecException($"gates.rules[{id}] must declare min, max or a baseline relative limit");
            }

            if (maxRegression is { } regression && !(regression >= 0.0 && regression <= 5.0))
            {
                throw new TuningSpecException($"gates.rules[{id}]: baseline_max_regression_fraction must lie in [0, 5]");
            }

            if (minRetention is { } retention && !(retention >= 0.0 && retention < 1.0))
            {
                throw new TuningSpecException($"gates.rules[{id}]: baseline_min_retention_fraction must lie in [0, 1)");
            }

            IReadOnlyList<GateCornerOverride> cornerOverrides = ParseCornerOverrides(item, id, protocols);
            rules.Add(new GateRuleSpec(id, category, metric, protocols, min, max, maxRegression, minRetention)
            {
                CornerOverrides = cornerOverrides,
            });
        }

        return new GateSpec(rules);
    }

    private static IReadOnlyList<GateCornerOverride> ParseCornerOverrides(
        SpecMapping item,
        string ruleId,
        IReadOnlyList<ScenarioProtocol> protocols)
    {
        if (!item.Has("corner_overrides"))
        {
            return Array.Empty<GateCornerOverride>();
        }

        IReadOnlyList<SpecMapping> entries = item.RequireMappingSequence("corner_overrides");
        if (entries.Count == 0)
        {
            throw new TuningSpecException($"gates.rules[{ruleId}].corner_overrides must not be empty when present");
        }

        var overrides = new List<GateCornerOverride>(entries.Count);
        var targets = new HashSet<string>(StringComparer.Ordinal);
        for (int index = 0; index < entries.Count; index++)
        {
            SpecMapping entry = entries[index];
            entry.RequireOnly(
                "scenario",
                "perturbation",
                "min",
                "max",
                "baseline_max_regression_fraction",
                "baseline_min_retention_fraction");
            string at = $"gates.rules[{ruleId}].corner_overrides[{index}]";
            string scenarioId = entry.RequireIdentifier("scenario");
            string perturbationId = entry.RequireIdentifier("perturbation");
            if (!targets.Add(scenarioId + "\u001f" + perturbationId))
            {
                throw new TuningSpecException($"{at}: duplicate override for scenario '{scenarioId}' at perturbation '{perturbationId}'");
            }

            double? min = entry.OptionalNullableDouble("min");
            double? max = entry.OptionalNullableDouble("max");
            double? maxRegression = entry.OptionalNullableDouble("baseline_max_regression_fraction");
            double? minRetention = entry.OptionalNullableDouble("baseline_min_retention_fraction");
            if (min.HasValue && max.HasValue && min.Value > max.Value)
            {
                throw new TuningSpecException($"{at}: min cannot exceed max");
            }

            if (!min.HasValue && !max.HasValue && !maxRegression.HasValue && !minRetention.HasValue)
            {
                throw new TuningSpecException($"{at} must declare min, max or a baseline relative limit");
            }

            if (maxRegression is { } regression && !(regression >= 0.0 && regression <= 5.0))
            {
                throw new TuningSpecException($"{at}: baseline_max_regression_fraction must lie in [0, 5]");
            }

            if (minRetention is { } retention && !(retention >= 0.0 && retention < 1.0))
            {
                throw new TuningSpecException($"{at}: baseline_min_retention_fraction must lie in [0, 1)");
            }

            overrides.Add(new GateCornerOverride(scenarioId, perturbationId, min, max, maxRegression, minRetention));
        }

        _ = protocols;
        return overrides;
    }

    private static GateCategory ParseGateCategory(string text, string at) => text switch
    {
        "envelope" => GateCategory.Envelope,
        "handling" => GateCategory.Handling,
        "non_regression" => GateCategory.NonRegression,
        _ => throw new TuningSpecException($"{at}: unknown category '{text}'; expected envelope, handling or non_regression"),
    };

    private static IReadOnlyList<ScenarioProtocol> ParseProtocolList(SpecMapping item, string ruleId)
    {
        if (!item.Has("protocols"))
        {
            return Array.Empty<ScenarioProtocol>();
        }

        IReadOnlyList<string> names = item.RequireStringSequence("protocols");
        if (names.Count == 0)
        {
            throw new TuningSpecException($"gates.rules[{ruleId}].protocols must not be empty when present");
        }

        var protocols = new List<ScenarioProtocol>(names.Count);
        foreach (string name in names)
        {
            ScenarioProtocol protocol = ParseProtocol(name, $"gates.rules[{ruleId}].protocols");
            if (!protocols.Contains(protocol))
            {
                protocols.Add(protocol);
            }
        }

        return protocols;
    }

    private static SoftCostSpec ParseSoftCost(YamlNode node)
    {
        var mapping = new SpecMapping(node, "soft_cost");
        mapping.RequireOnly("terms");
        IReadOnlyList<SpecMapping> items = mapping.RequireMappingSequence("terms");
        if (items.Count == 0)
        {
            throw new TuningSpecException("soft_cost.terms must contain at least one term");
        }

        var terms = new List<CostTermSpec>(items.Count);
        foreach (SpecMapping item in items)
        {
            int index = terms.Count;
            item.RequireOnly("metric", "protocols", "weight", "target", "scale");
            string metric = item.RequireNonEmptyString("metric");
            if (!MetricCatalog.IsKnown(metric))
            {
                throw new TuningSpecException($"soft_cost.terms[{index}]: unknown metric '{metric}'");
            }

            IReadOnlyList<ScenarioProtocol> protocols = item.Has("protocols")
                ? ParseProtocolList(item, $"soft_cost.terms[{index}]")
                : Array.Empty<ScenarioProtocol>();
            double weight = item.RequireDouble("weight");
            double target = item.OptionalDouble("target", 0.0);
            double scale = item.RequireDouble("scale");
            if (!(weight > 0.0))
            {
                throw new TuningSpecException($"soft_cost.terms[{index}]: weight must be greater than zero");
            }

            if (!(scale > 0.0))
            {
                throw new TuningSpecException($"soft_cost.terms[{index}]: scale must be greater than zero");
            }

            if (!double.IsFinite(target))
            {
                throw new TuningSpecException($"soft_cost.terms[{index}]: target must be finite");
            }

            terms.Add(new CostTermSpec(metric, protocols, weight, target, scale));
        }

        return new SoftCostSpec(terms);
    }

    private static EvaluationSpec ParseEvaluation(YamlNode node, ScenarioSuite scenarios)
    {
        var mapping = new SpecMapping(node, "evaluation");
        mapping.RequireOnly("dt_s", "late_window_s", "settle_band_fraction", "reversal_settle_band_g");
        double dt = mapping.RequireDouble("dt_s");
        double lateWindow = mapping.RequireDouble("late_window_s");
        double band = mapping.RequireDouble("settle_band_fraction");
        double reversalBand = mapping.OptionalDouble("reversal_settle_band_g", EvaluationSpec.DefaultReversalSettleBandG);
        if (!(dt >= 0.001 && dt <= 0.1))
        {
            throw new TuningSpecException("evaluation.dt_s must lie in [0.001, 0.1]");
        }

        if (!(lateWindow > 0.0))
        {
            throw new TuningSpecException("evaluation.late_window_s must be greater than zero");
        }

        if (!(band > 0.0 && band <= 0.5))
        {
            throw new TuningSpecException("evaluation.settle_band_fraction must lie in (0, 0.5]");
        }

        if (!(reversalBand > 0.0 && reversalBand <= 5.0))
        {
            throw new TuningSpecException("evaluation.reversal_settle_band_g must lie in (0, 5]");
        }

        double minimumDuration = double.MaxValue;
        foreach (ScenarioSpec scenario in scenarios.Train)
        {
            minimumDuration = Math.Min(minimumDuration, scenario.DurationS);
        }

        foreach (ScenarioSpec scenario in scenarios.Holdout)
        {
            minimumDuration = Math.Min(minimumDuration, scenario.DurationS);
        }

        if (lateWindow >= minimumDuration)
        {
            throw new TuningSpecException($"evaluation.late_window_s must be smaller than every scenario duration (minimum {minimumDuration.ToString("R", CultureInfo.InvariantCulture)} s)");
        }

        return new EvaluationSpec(dt, lateWindow, band, reversalBand);
    }

    private static SearchSpec ParseSearch(YamlNode node)
    {
        var mapping = new SpecMapping(node, "search");
        mapping.RequireOnly(
            "method",
            "max_evaluations",
            "restarts",
            "tolerance",
            "seed",
            "screen_candidates",
            "workers",
            "seed_candidates");
        SearchMethod method = mapping.RequireNonEmptyString("method") switch
        {
            "pattern_search" => SearchMethod.PatternSearch,
            "nelder_mead" => SearchMethod.NelderMead,
            "hybrid" => SearchMethod.Hybrid,
            string other => throw new TuningSpecException($"search.method: unknown method '{other}'; expected pattern_search, nelder_mead or hybrid"),
        };
        int maxEvaluations = mapping.RequireInt("max_evaluations");
        int restarts = mapping.RequireInt("restarts");
        double tolerance = mapping.RequireDouble("tolerance");
        ulong seed = mapping.RequireULong("seed");
        int screenCandidates = mapping.RequireInt("screen_candidates");
        int workers = mapping.OptionalInt("workers", 1);
        if (maxEvaluations < 4 || maxEvaluations > 5000)
        {
            throw new TuningSpecException("search.max_evaluations must lie in [4, 5000]");
        }

        if (restarts < 0 || restarts > 32)
        {
            throw new TuningSpecException("search.restarts must lie in [0, 32]");
        }

        if (!(tolerance > 0.0 && tolerance <= 1.0))
        {
            throw new TuningSpecException("search.tolerance must lie in (0, 1]");
        }

        if (screenCandidates < 1 || screenCandidates > maxEvaluations)
        {
            throw new TuningSpecException("search.screen_candidates must lie in [1, search.max_evaluations]");
        }

        if (workers < 1 || workers > 32)
        {
            throw new TuningSpecException("search.workers must lie in [1, 32]");
        }

        var seeds = new List<IReadOnlyDictionary<string, double>>();
        if (mapping.Has("seed_candidates"))
        {
            foreach (SpecMapping seedMapping in mapping.RequireMappingSequence("seed_candidates"))
            {
                if (seedMapping.Keys.Count == 0)
                {
                    throw new TuningSpecException($"{seedMapping.Context} must set at least one parameter");
                }

                var values = new Dictionary<string, double>(StringComparer.Ordinal);
                foreach (string key in seedMapping.Keys)
                {
                    values.Add(key, seedMapping.RequireDouble(key));
                }

                seeds.Add(values);
            }
        }

        if (1 + seeds.Count > maxEvaluations)
        {
            throw new TuningSpecException("search.seed_candidates plus the baseline seed must fit inside search.max_evaluations");
        }

        return new SearchSpec(method, maxEvaluations, restarts, tolerance, seed, screenCandidates, workers)
        {
            SeedCandidates = seeds,
        };
    }

    private static OutputSpec ParseOutput(YamlNode node)
    {
        var mapping = new SpecMapping(node, "output");
        mapping.RequireOnly("directory");
        return new OutputSpec(mapping.RequireNonEmptyString("directory"));
    }

    private static void ValidateCrossReferences(
        BaselineSpec baseline,
        ControllerSpec controller,
        ScenarioSuite scenarios,
        IReadOnlyList<PerturbationSpec> perturbations,
        GateSpec gates,
        SoftCostSpec softCost,
        SearchSpec search)
    {
        var ruleIds = new HashSet<string>(gates.Rules.Select(rule => rule.Id), StringComparer.Ordinal);
        foreach (string ruleId in baseline.GateWaivers)
        {
            if (!ruleIds.Contains(ruleId))
            {
                throw new TuningSpecException($"baseline.gate_waivers references unknown rule '{ruleId}'");
            }
        }

        for (int index = 0; index < search.SeedCandidates.Count; index++)
        {
            foreach ((string id, double value) in search.SeedCandidates[index])
            {
                ParameterSpec? parameter = controller.Parameters.SingleOrDefault(p => p.Id == id);
                if (parameter is null)
                {
                    throw new TuningSpecException($"search.seed_candidates[{index}] references unknown parameter '{id}'");
                }

                if (value < parameter.Min || value > parameter.Max)
                {
                    throw new TuningSpecException(
                        $"search.seed_candidates[{index}].{id}={value.ToString("R", CultureInfo.InvariantCulture)} lies outside [{parameter.Min.ToString("R", CultureInfo.InvariantCulture)}, {parameter.Max.ToString("R", CultureInfo.InvariantCulture)}]");
                }
            }
        }

        foreach (GateRuleSpec rule in gates.Rules)
        {
            foreach (ScenarioProtocol protocol in rule.Protocols)
            {
                if (!scenarios.Train.Any(s => s.Protocol == protocol) && !scenarios.Holdout.Any(s => s.Protocol == protocol))
                {
                    throw new TuningSpecException($"gates.rules[{rule.Id}] references protocol '{ProtocolNames.ToSpecName(protocol)}' with no scenario in either split");
                }
            }

            foreach (GateCornerOverride cornerOverride in rule.CornerOverrides)
            {
                ScenarioSpec? scenario = scenarios.Train.SingleOrDefault(s => string.Equals(s.Id, cornerOverride.ScenarioId, StringComparison.Ordinal));
                if (scenario is null)
                {
                    throw new TuningSpecException(
                        $"gates.rules[{rule.Id}].corner_overrides references scenario '{cornerOverride.ScenarioId}' that is not a declared train scenario");
                }

                if (!perturbations.Any(p => string.Equals(p.Id, cornerOverride.PerturbationId, StringComparison.Ordinal)))
                {
                    throw new TuningSpecException(
                        $"gates.rules[{rule.Id}].corner_overrides references perturbation '{cornerOverride.PerturbationId}' that is not declared in perturbations");
                }

                if (rule.Protocols.Count > 0 && !rule.Protocols.Contains(scenario.Protocol))
                {
                    throw new TuningSpecException(
                        $"gates.rules[{rule.Id}].corner_overrides targets scenario '{cornerOverride.ScenarioId}' whose protocol '{ProtocolNames.ToSpecName(scenario.Protocol)}' is excluded by the rule's protocols filter");
                }
            }
        }

        foreach (CostTermSpec term in softCost.Terms)
        {
            foreach (ScenarioProtocol protocol in term.Protocols)
            {
                if (!scenarios.Train.Any(s => s.Protocol == protocol))
                {
                    throw new TuningSpecException($"soft_cost term for '{term.Metric}' references protocol '{ProtocolNames.ToSpecName(protocol)}' with no train scenario");
                }
            }
        }
    }

    private static string ResolveInputPath(string relativeOrAbsolute, string baseDir, string specDir, string key, bool wantDirectory)
    {
        if (Path.IsPathRooted(relativeOrAbsolute))
        {
            string full = Path.GetFullPath(relativeOrAbsolute);
            bool exists = wantDirectory ? Directory.Exists(full) : File.Exists(full);
            if (!exists)
            {
                throw new TuningSpecException($"'{key}' path not found: {full}");
            }

            return full;
        }

        string normalized = relativeOrAbsolute.Replace('\\', Path.DirectorySeparatorChar).Replace('/', Path.DirectorySeparatorChar);
        var candidates = new List<string>();
        var seen = new HashSet<string>(StringComparer.OrdinalIgnoreCase);
        void AddRoot(string? root)
        {
            if (string.IsNullOrEmpty(root))
            {
                return;
            }

            string full = Path.GetFullPath(Path.Combine(root, normalized));
            if (seen.Add(full))
            {
                candidates.Add(full);
            }
        }

        AddRoot(baseDir);
        AddRoot(specDir);
        foreach (string start in new[] { specDir, baseDir })
        {
            AddRoot(FindRepositoryRoot(start));
        }

        foreach (string candidate in candidates)
        {
            bool exists = wantDirectory ? Directory.Exists(candidate) : File.Exists(candidate);
            if (exists)
            {
                return candidate;
            }
        }

        throw new TuningSpecException(
            $"'{key}' ('{relativeOrAbsolute}') could not be resolved relative to the working directory, the spec directory, or a repository root containing Skydwell.sln. Tried: {string.Join("; ", candidates)}");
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
}
