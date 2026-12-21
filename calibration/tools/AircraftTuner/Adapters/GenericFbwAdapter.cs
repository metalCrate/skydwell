using System;
using System.Collections.Generic;
using System.Globalization;
using System.IO;
using System.Linq;
using AircraftTuner.Engine;
using AircraftTuner.Model;
using SimCli;
using SimCore;
using YamlDotNet.RepresentationModel;

namespace AircraftTuner.Adapters;

/// <summary>Thrown when a parameter vector cannot be mapped to a valid candidate asset.</summary>
public sealed class CandidateBuildException : Exception
{
    public CandidateBuildException(string message)
        : base(message)
    {
    }

    public CandidateBuildException(string message, Exception inner)
        : base(message, inner)
    {
    }
}

/// <summary>
/// Generic-FBW adapter. It maps bounded parameter bindings onto existing control fields of a
/// compatible airframe YAML and bakes the result in memory through ConfigBaker/SimDef. It never
/// edits a file or a SimCore type.
/// </summary>
public sealed class GenericFbwAdapter : IControllerAdapter
{
    public const string AdapterName = "generic-fbw";
    public const string RollDampingTarget = "damping.roll_s";
    public const string YawDampingTarget = "damping.yaw_s";
    public const string PitchTailExponentTarget = "gain_schedule.exponent";
    public const string LateralTailExponentTarget = "lateral_gain_schedule.exponent";

    private static readonly HashSet<string> SupportedTargets = new(StringComparer.Ordinal)
    {
        RollDampingTarget,
        YawDampingTarget,
        PitchTailExponentTarget,
        LateralTailExponentTarget,
    };

    public static IReadOnlyCollection<string> Targets => SupportedTargets;

    public string Name => AdapterName;

    void IControllerAdapter.Validate(TuningSpec spec, BaselineAssets baseline) => Validate(spec, baseline);

    double[] IControllerAdapter.ComputeDefaultUnit(TuningSpec spec, BaselineAssets baseline) => ComputeDefaultUnit(spec, baseline);

    double IControllerAdapter.RegularizationCost(TuningSpec spec, double[] unit) => RegularizationCost(spec, unit);

    CandidateAsset IControllerAdapter.Build(TuningSpec spec, BaselineAssets baseline, double[] unit, PerturbationSpec? perturbation) => Build(spec, baseline, unit, perturbation);

    public static void Validate(TuningSpec spec, BaselineAssets baseline)
    {
        if (!string.Equals(spec.Controller.Adapter, AdapterName, StringComparison.Ordinal))
        {
            throw new TuningSpecException(
                $"controller.adapter '{spec.Controller.Adapter}' is not registered; available adapters: {AdapterName}");
        }

        ControlSystem law = RequireLaw(baseline);
        if (law.Mode != ControlMode.Fbw)
        {
            throw new TuningSpecException($"generic-fbw requires an airframe with control.mode: fbw; baseline mode is {law.Mode}");
        }

        YamlMappingNode root = ParseDocument(baseline.RawAirframeYaml);
        YamlMappingNode control = RequireMapping(root, "control", "baseline airframe");
        _ = RequireMapping(control, "damping", "baseline airframe control");
        _ = RequireMapping(control, "actuators", "baseline airframe control");

        foreach (ParameterSpec parameter in spec.Controller.Parameters)
        {
            if (!SupportedTargets.Contains(parameter.Target))
            {
                throw new TuningSpecException(
                    $"controller.parameters[{parameter.Id}]: target '{parameter.Target}' is not supported by {AdapterName}; supported targets: {string.Join(", ", SupportedTargets.OrderBy(t => t, StringComparer.Ordinal))}");
            }
        }

        foreach (ParameterSpec parameter in spec.Controller.Parameters)
        {
            switch (parameter.Target)
            {
                case RollDampingTarget:
                    RequireDefault(parameter, law.DampingS.Y, "baseline control.damping.roll_s");
                    break;
                case YawDampingTarget:
                    RequireDefault(parameter, law.DampingS.Z, "baseline control.damping.yaw_s");
                    break;
                case PitchTailExponentTarget:
                    RequireDefault(parameter, 1.0, "anchored pitch tail exponent (1.0 reproduces authored high-q knots)");
                    ValidatePitchSchedule(law, spec, parameter);
                    break;
                case LateralTailExponentTarget:
                    RequireDefault(parameter, 0.0, "anchored lateral tail exponent (0.0 preserves the authored two-knot hold)");
                    ValidateLateralSchedule(law, spec, parameter);
                    break;
                default:
                    throw new TuningSpecException($"controller.parameters[{parameter.Id}]: unsupported target '{parameter.Target}'");
            }
        }

        // The shape is anchored on the authored schedules. Validate even when an exponent binding is omitted so
        // a compatible controller cannot silently fall back to an unrelated schedule shape.
        ValidatePitchScheduleShape(law);
        ValidateLateralScheduleShape(law);
    }

    public static double[] ComputeDefaultUnit(TuningSpec spec, BaselineAssets baseline)
    {
        ControlSystem law = RequireLaw(baseline);
        double[] unit = new double[spec.Controller.Parameters.Count];
        for (int index = 0; index < unit.Length; index++)
        {
            ParameterSpec parameter = spec.Controller.Parameters[index];
            double authored = parameter.Target switch
            {
                RollDampingTarget => law.DampingS.Y,
                YawDampingTarget => law.DampingS.Z,
                PitchTailExponentTarget => 1.0,
                LateralTailExponentTarget => 0.0,
                _ => throw new TuningSpecException($"controller.parameters[{parameter.Id}]: unsupported target '{parameter.Target}'"),
            };
            if (Math.Abs(authored - parameter.Default) > 1e-9 * Math.Max(1.0, Math.Abs(authored)))
            {
                throw new TuningSpecException(
                    $"controller.parameters[{parameter.Id}]: default {BaselineLoader.Format(parameter.Default)} does not match authored baseline value {BaselineLoader.Format(authored)} for target '{parameter.Target}'");
            }

            unit[index] = parameter.DefaultUnit;
        }

        return unit;
    }

    public static double RegularizationCost(TuningSpec spec, double[] unit)
    {
        double cost = 0.0;
        for (int index = 0; index < spec.Controller.Parameters.Count; index++)
        {
            ParameterSpec parameter = spec.Controller.Parameters[index];
            double difference = unit[index] - parameter.DefaultUnit;
            cost += parameter.RegularizationWeight * difference * difference;
        }

        return cost;
    }

    public CandidateAsset Build(TuningSpec spec, BaselineAssets baseline, double[] unit, PerturbationSpec? perturbation)
    {
        if (unit is null || unit.Length != spec.Controller.Parameters.Count)
        {
            throw new CandidateBuildException($"candidate unit vector must have exactly {spec.Controller.Parameters.Count} components");
        }

        for (int index = 0; index < unit.Length; index++)
        {
            if (!double.IsFinite(unit[index]) || unit[index] < 0.0 || unit[index] > 1.0)
            {
                throw new CandidateBuildException(
                    $"candidate unit component {index} is not a finite value in [0, 1]: {unit[index].ToString("R", CultureInfo.InvariantCulture)}");
            }
        }

        ControlSystem baselineLaw = RequireLaw(baseline);
        AirframeDefinition baselineDefinition = baseline.Definition;
        var values = new Dictionary<string, double>(StringComparer.Ordinal);
        var mapped = new Dictionary<string, double>(StringComparer.Ordinal);
        bool changed = false;
        for (int index = 0; index < unit.Length; index++)
        {
            ParameterSpec parameter = spec.Controller.Parameters[index];
            double value = parameter.PhysicalFromUnit(unit[index]);
            if (Math.Abs(value - parameter.Default) <= 1e-12 * Math.Max(1.0, Math.Abs(parameter.Default)))
            {
                value = parameter.Default;
            }

            values[parameter.Id] = value;
            mapped[parameter.Target] = value;
            if (value != parameter.Default)
            {
                changed = true;
            }
        }

        if (!changed && perturbation is null)
        {
            return new CandidateAsset(
                baseline.RawAirframeYaml,
                baseline.RawAirframePack,
                baseline.LoadSet(baseline.RawAirframePack),
                baselineDefinition,
                values,
                IsDefaultControl: true);
        }

        YamlMappingNode root = ParseDocument(baseline.RawAirframeYaml);
        YamlMappingNode control = RequireMapping(root, "control", "baseline airframe");
        if (mapped.TryGetValue(RollDampingTarget, out double roll) && roll != DefaultOf(spec, RollDampingTarget))
        {
            SetScalar(RequireMapping(control, "damping", "control"), "roll_s", roll);
        }

        if (mapped.TryGetValue(YawDampingTarget, out double yaw) && yaw != DefaultOf(spec, YawDampingTarget))
        {
            SetScalar(RequireMapping(control, "damping", "control"), "yaw_s", yaw);
        }

        if (mapped.TryGetValue(PitchTailExponentTarget, out double pitchExponent) && pitchExponent != 1.0)
        {
            RewritePitchTail(control, baselineLaw, pitchExponent);
        }

        if (mapped.TryGetValue(LateralTailExponentTarget, out double lateralExponent) && lateralExponent != 0.0)
        {
            RewriteLateralTail(control, baselineLaw, lateralExponent);
        }

        if (perturbation is not null)
        {
            ApplyPerturbation(root, control, baselineLaw, baselineDefinition, perturbation);
        }

        string yamlText;
        try
        {
            var writer = new StringWriter(CultureInfo.InvariantCulture);
            var stream = new YamlStream();
            // Build a fresh stream around the modified root so serialization never mutates the baseline text.
            stream.Documents.Add(new YamlDocument(root));
            stream.Save(writer, assignAnchors: false);
            yamlText = writer.ToString();
        }
        catch (Exception error) when (error is YamlDotNet.Core.YamlException or ArgumentException or InvalidOperationException)
        {
            throw new CandidateBuildException($"candidate YAML serialization failed: {error.Message}", error);
        }

        byte[] packBytes;
        SimDefSet loaded;
        try
        {
            packBytes = ConfigBaker.Bake(yamlText, spec.Aircraft.ConfigRoot);
            loaded = baseline.LoadSet(packBytes);
        }
        catch (Exception error) when (error is InvalidDataException or ArgumentException or IOException or YamlDotNet.Core.YamlException)
        {
            throw new CandidateBuildException($"candidate failed ConfigBaker.Bake/SimDef.Load: {error.Message}", error);
        }

        AirframeDefinition definition = loaded.Airframes[SimDef.NormalizePackPath(spec.Aircraft.AirframeKey)];
        ControlSystem law = definition.Control
            ?? throw new CandidateBuildException("candidate airframe has no control law after baking");
        VerifyMapping(spec, baselineLaw, law, baselineDefinition, definition, mapped, perturbation);
        return new CandidateAsset(yamlText, packBytes, loaded, definition, values, IsDefaultControl: !changed);
    }

    private static double DefaultOf(TuningSpec spec, string target)
    {
        ParameterSpec parameter = spec.Controller.Parameters.Single(p => p.Target == target);
        return parameter.Default;
    }

    private static void VerifyMapping(
        TuningSpec spec,
        ControlSystem baselineLaw,
        ControlSystem candidateLaw,
        AirframeDefinition baselineDefinition,
        AirframeDefinition candidateDefinition,
        IReadOnlyDictionary<string, double> mapped,
        PerturbationSpec? perturbation)
    {
        if (mapped.TryGetValue(RollDampingTarget, out double roll) && Math.Abs(candidateLaw.DampingS.Y - roll) > 1e-12 * Math.Max(1.0, Math.Abs(roll)))
        {
            throw new CandidateBuildException($"candidate bake did not preserve mapped roll damping {roll.ToString("R", CultureInfo.InvariantCulture)}");
        }

        if (mapped.TryGetValue(YawDampingTarget, out double yaw) && Math.Abs(candidateLaw.DampingS.Z - yaw) > 1e-12 * Math.Max(1.0, Math.Abs(yaw)))
        {
            throw new CandidateBuildException($"candidate bake did not preserve mapped yaw damping {yaw.ToString("R", CultureInfo.InvariantCulture)}");
        }

        double pitchExponent = mapped.TryGetValue(PitchTailExponentTarget, out double pe) ? pe : 1.0;
        double lateralExponent = mapped.TryGetValue(LateralTailExponentTarget, out double le) ? le : 0.0;
        if (Math.Abs(pitchExponent - 1.0) > 1e-12)
        {
            GainKnot[] expected = BuildPitchKnots(baselineLaw, pitchExponent);
            ReadOnlySpan<GainKnot> actual = candidateLaw.GainSchedule;
            if (actual.Length != expected.Length)
            {
                throw new CandidateBuildException("candidate bake changed the number of pitch gain knots unexpectedly");
            }

            for (int index = 0; index < expected.Length; index++)
            {
                if (actual[index].DynamicPressurePa != expected[index].DynamicPressurePa ||
                    Math.Abs(actual[index].GainMultiplierLin - expected[index].GainMultiplierLin) > 1e-12 * Math.Max(1.0, expected[index].GainMultiplierLin))
                {
                    throw new CandidateBuildException($"candidate bake pitch knot {index} does not match the mapped shape");
                }
            }
        }

        if (lateralExponent > 0.0)
        {
            GainKnot[] expected = BuildLateralKnots(baselineLaw, lateralExponent);
            ReadOnlySpan<GainKnot> actual = candidateLaw.LateralGainSchedule;
            if (!candidateLaw.HasLateralGainSchedule || actual.Length != expected.Length)
            {
                throw new CandidateBuildException("candidate bake did not preserve the mapped lateral gain schedule shape");
            }

            for (int index = 0; index < expected.Length; index++)
            {
                if (actual[index].DynamicPressurePa != expected[index].DynamicPressurePa ||
                    Math.Abs(actual[index].GainMultiplierLin - expected[index].GainMultiplierLin) > 1e-12 * Math.Max(1.0, expected[index].GainMultiplierLin))
                {
                    throw new CandidateBuildException($"candidate bake lateral knot {index} does not match the mapped shape");
                }
            }
        }

        if (perturbation is not null)
        {
            switch (perturbation.Kind)
            {
                case "actuator_slew_scale":
                    if (Math.Abs(candidateLaw.SlewRadPerS.X - baselineLaw.SlewRadPerS.X * perturbation.Multiplier) > 1e-12 * Math.Max(1.0, baselineLaw.SlewRadPerS.X) ||
                        Math.Abs(candidateLaw.SlewRadPerS.Y - baselineLaw.SlewRadPerS.Y * perturbation.Multiplier) > 1e-12 * Math.Max(1.0, baselineLaw.SlewRadPerS.Y) ||
                        Math.Abs(candidateLaw.SlewRadPerS.Z - baselineLaw.SlewRadPerS.Z * perturbation.Multiplier) > 1e-12 * Math.Max(1.0, baselineLaw.SlewRadPerS.Z))
                    {
                        throw new CandidateBuildException("candidate bake did not preserve the actuator-slew perturbation");
                    }

                    break;
                case "mass_scale":
                    double expectedMass = baselineDefinition.MassKg * perturbation.Multiplier;
                    if (Math.Abs(candidateDefinition.MassKg - expectedMass) > 1e-9 * Math.Max(1.0, expectedMass))
                    {
                        throw new CandidateBuildException("candidate bake did not preserve the mass perturbation");
                    }

                    break;
            }
        }
    }

    private static void ApplyPerturbation(
        YamlMappingNode root,
        YamlMappingNode control,
        ControlSystem baselineLaw,
        AirframeDefinition baselineDefinition,
        PerturbationSpec perturbation)
    {
        switch (perturbation.Kind)
        {
            case "actuator_slew_scale":
                {
                    YamlMappingNode actuators = RequireMapping(control, "actuators", "control");
                    SetScalar(actuators, "pitch_slew_rad_per_s", baselineLaw.SlewRadPerS.X * perturbation.Multiplier);
                    SetScalar(actuators, "roll_slew_rad_per_s", baselineLaw.SlewRadPerS.Y * perturbation.Multiplier);
                    SetScalar(actuators, "yaw_slew_rad_per_s", baselineLaw.SlewRadPerS.Z * perturbation.Multiplier);
                    break;
                }

            case "mass_scale":
                {
                    if (baselineDefinition.Fuel is not null)
                    {
                        throw new CandidateBuildException("mass_scale is not supported for a fueled baseline (mass_kg is empty mass; fuel loading would be ambiguous)");
                    }

                    SetScalar(root, "mass_kg", baselineDefinition.MassKg * perturbation.Multiplier);
                    break;
                }

            default:
                throw new CandidateBuildException($"unsupported perturbation kind '{perturbation.Kind}'");
        }
    }

    private static void RewritePitchTail(YamlMappingNode control, ControlSystem baselineLaw, double exponent)
    {
        GainKnot[] expected = BuildPitchKnots(baselineLaw, exponent);
        YamlSequenceNode schedule = RequireSequence(control, "gain_schedule", "control");
        if (exponent == 0.0)
        {
            // Rebuild the legacy two-knot flat tail; keep the authored anchor scalars verbatim.
            schedule.Children.Clear();
            foreach (GainKnot knot in expected)
            {
                schedule.Children.Add(new YamlMappingNode
                {
                    { new YamlScalarNode("dynamic_pressure_pa"), new YamlScalarNode(Format(knot.DynamicPressurePa)) },
                    { new YamlScalarNode("gain_multiplier_lin"), new YamlScalarNode(Format(knot.GainMultiplierLin)) },
                });
            }

            return;
        }

        if (schedule.Children.Count != expected.Length)
        {
            throw new CandidateBuildException("control.gain_schedule knot count changed unexpectedly while mapping the pitch shape");
        }

        for (int index = 2; index < expected.Length; index++)
        {
            YamlMappingNode knot = AsMapping(schedule.Children[index], $"control.gain_schedule[{index}]");
            SetScalar(knot, "gain_multiplier_lin", expected[index].GainMultiplierLin);
        }
    }

    private static void RewriteLateralTail(YamlMappingNode control, ControlSystem baselineLaw, double exponent)
    {
        GainKnot[] expected = BuildLateralKnots(baselineLaw, exponent);
        YamlSequenceNode schedule = RequireSequence(control, "lateral_gain_schedule", "control");
        schedule.Children.Clear();
        foreach (GainKnot knot in expected)
        {
            schedule.Children.Add(new YamlMappingNode
            {
                { new YamlScalarNode("dynamic_pressure_pa"), new YamlScalarNode(Format(knot.DynamicPressurePa)) },
                { new YamlScalarNode("gain_multiplier_lin"), new YamlScalarNode(Format(knot.GainMultiplierLin)) },
            });
        }
    }

    private static GainKnot[] BuildPitchKnots(ControlSystem law, double exponent)
    {
        ReadOnlySpan<GainKnot> authored = law.GainSchedule;
        if (authored.Length < 3)
        {
            throw new CandidateBuildException("pitch tail exponent requires at least three authored pitch gain knots");
        }

        // Exponent zero is the original flat tail: keep only the two authored anchors so the
        // second gain holds above its knot, exactly matching the legacy two-knot schedule.
        if (exponent == 0.0)
        {
            return [authored[0], authored[1]];
        }

        GainKnot[] result = authored.ToArray();
        double anchorPressure = authored[1].DynamicPressurePa;
        double anchorGain = authored[1].GainMultiplierLin;
        for (int index = 2; index < result.Length; index++)
        {
            double pressure = result[index].DynamicPressurePa;
            result[index] = new GainKnot(pressure, anchorGain * Math.Pow(anchorPressure / pressure, exponent));
        }

        return result;
    }

    private static GainKnot[] BuildLateralKnots(ControlSystem law, double exponent)
    {
        ReadOnlySpan<GainKnot> lateral = law.LateralGainSchedule;
        if (lateral.Length != 2)
        {
            throw new CandidateBuildException("lateral tail exponent requires an authored two-knot lateral schedule");
        }

        ReadOnlySpan<GainKnot> pitch = law.GainSchedule;
        double anchorPressure = lateral[1].DynamicPressurePa;
        double anchorGain = lateral[1].GainMultiplierLin;
        var knots = new List<GainKnot>
        {
            new(lateral[0].DynamicPressurePa, lateral[0].GainMultiplierLin),
            new(lateral[1].DynamicPressurePa, lateral[1].GainMultiplierLin),
        };
        foreach (GainKnot knot in pitch)
        {
            if (knot.DynamicPressurePa <= anchorPressure)
            {
                continue;
            }

            knots.Add(new GainKnot(knot.DynamicPressurePa, anchorGain * Math.Pow(anchorPressure / knot.DynamicPressurePa, exponent)));
        }

        if (knots.Count <= 2)
        {
            throw new CandidateBuildException("lateral tail exponent requires at least one authored pitch gain knot above the lateral anchor pressure");
        }

        return knots.ToArray();
    }

    private static void ValidatePitchSchedule(ControlSystem law, TuningSpec spec, ParameterSpec parameter)
    {
        _ = spec;
        _ = parameter;
        ValidatePitchScheduleShape(law);
    }

    private static void ValidatePitchScheduleShape(ControlSystem law)
    {
        ReadOnlySpan<GainKnot> schedule = law.GainSchedule;
        if (schedule.Length < 3)
        {
            throw new TuningSpecException("generic-fbw requires at least three baseline pitch gain knots for the anchored pitch tail exponent");
        }

        double anchorPressure = schedule[1].DynamicPressurePa;
        double anchorGain = schedule[1].GainMultiplierLin;
        if (!(anchorPressure > 0.0) || !(anchorGain > 0.0))
        {
            throw new TuningSpecException("generic-fbw requires positive pressure and gain at the second baseline pitch knot");
        }

        for (int index = 2; index < schedule.Length; index++)
        {
            GainKnot knot = schedule[index];
            double expected = anchorGain * anchorPressure / knot.DynamicPressurePa;
            if (Math.Abs(knot.GainMultiplierLin - expected) > 1e-6 * Math.Max(1.0, expected))
            {
                throw new TuningSpecException(
                    $"generic-fbw pitch tail anchor is incompatible at knot {index}: authored {BaselineLoader.Format(knot.GainMultiplierLin)} is not the reciprocal tail {BaselineLoader.Format(expected)} of the second knot");
            }
        }
    }

    private static void ValidateLateralSchedule(ControlSystem law, TuningSpec spec, ParameterSpec parameter)
    {
        _ = spec;
        _ = parameter;
        ValidateLateralScheduleShape(law);
    }

    private static void ValidateLateralScheduleShape(ControlSystem law)
    {
        if (!law.HasLateralGainSchedule || law.LateralGainSchedule.Length != 2)
        {
            throw new TuningSpecException("generic-fbw requires a baseline two-knot lateral_gain_schedule for the anchored lateral hold/exponent shape");
        }

        GainKnot first = law.LateralGainSchedule[0];
        GainKnot second = law.LateralGainSchedule[1];
        if (!(second.DynamicPressurePa > first.DynamicPressurePa) || !(first.GainMultiplierLin > second.GainMultiplierLin))
        {
            throw new TuningSpecException("generic-fbw baseline lateral schedule must rise in pressure and fall in gain");
        }

        bool hasHigherPitchKnot = false;
        foreach (GainKnot knot in law.GainSchedule)
        {
            if (knot.DynamicPressurePa > second.DynamicPressurePa)
            {
                hasHigherPitchKnot = true;
                break;
            }
        }

        if (!hasHigherPitchKnot)
        {
            throw new TuningSpecException("generic-fbw baseline pitch schedule needs a knot above the lateral anchor pressure");
        }
    }

    private static void RequireDefault(ParameterSpec parameter, double authored, string what)
    {
        if (Math.Abs(parameter.Default - authored) > 1e-9 * Math.Max(1.0, Math.Abs(authored)))
        {
            throw new TuningSpecException(
                $"controller.parameters[{parameter.Id}]: default {BaselineLoader.Format(parameter.Default)} does not match {what} ({BaselineLoader.Format(authored)})");
        }
    }

    private static ControlSystem RequireLaw(BaselineAssets baseline) =>
        baseline.Definition.Control ?? throw new TuningSpecException("baseline airframe has no control law; generic-fbw cannot anchor onto it");

    private static YamlMappingNode ParseDocument(string yaml)
    {
        try
        {
            var stream = new YamlStream();
            stream.Load(new StringReader(yaml));
            if (stream.Documents.Count != 1 || stream.Documents[0].RootNode is not YamlMappingNode root)
            {
                throw new CandidateBuildException("baseline airframe YAML must contain one mapping document");
            }

            return root;
        }
        catch (YamlDotNet.Core.YamlException error)
        {
            throw new CandidateBuildException($"baseline airframe YAML cannot be parsed: {error.Message}", error);
        }
        catch (ArgumentException error)
        {
            throw new CandidateBuildException($"baseline airframe YAML has duplicate or invalid keys: {error.Message}", error);
        }
    }

    private static YamlMappingNode RequireMapping(YamlMappingNode parent, string key, string context)
    {
        YamlNode node = FindChild(parent, key) ?? throw new CandidateBuildException($"{context}: missing mapping '{key}'");
        return node as YamlMappingNode ?? throw new CandidateBuildException($"{context}: expected '{key}' to be a mapping");
    }

    private static YamlSequenceNode RequireSequence(YamlMappingNode parent, string key, string context)
    {
        YamlNode node = FindChild(parent, key) ?? throw new CandidateBuildException($"{context}: missing sequence '{key}'");
        return node as YamlSequenceNode ?? throw new CandidateBuildException($"{context}: expected '{key}' to be a sequence");
    }

    private static YamlMappingNode AsMapping(YamlNode node, string context) =>
        node as YamlMappingNode ?? throw new CandidateBuildException($"{context}: expected a mapping");

    private static YamlNode? FindChild(YamlMappingNode parent, string key)
    {
        foreach (KeyValuePair<YamlNode, YamlNode> pair in parent.Children)
        {
            if (pair.Key is YamlScalarNode { Value: string text } && text == key)
            {
                return pair.Value;
            }
        }

        return null;
    }

    private static void SetScalar(YamlMappingNode parent, string key, double value)
    {
        YamlNode? existingKey = null;
        foreach (YamlNode candidate in parent.Children.Keys)
        {
            if (candidate is YamlScalarNode { Value: string text } && text == key)
            {
                existingKey = candidate;
                break;
            }
        }

        if (existingKey is null)
        {
            parent.Children[new YamlScalarNode(key)] = new YamlScalarNode(Format(value));
            return;
        }

        if (parent.Children[existingKey] is not YamlScalarNode scalar)
        {
            throw new CandidateBuildException($"existing key '{key}' is not a scalar and cannot be mapped");
        }

        scalar.Value = Format(value);
    }

    private static string Format(double value) => value.ToString("R", CultureInfo.InvariantCulture);
}
