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
    public const string PitchDampingTarget = "damping.pitch_s";
    public const string PitchTailExponentTarget = "gain_schedule.exponent";
    public const string LateralTailExponentTarget = "lateral_gain_schedule.exponent";
    public const string LoadFactorProportionalTarget = "load_factor.proportional_lin";
    public const string LoadFactorIntegralTarget = "load_factor.integral_per_s";
    public const string ElevatorControlPowerKind = "elevator_control_power_scale";
    public const string AileronControlPowerKind = "aileron_control_power_scale";

    private static readonly HashSet<string> SupportedTargets = new(StringComparer.Ordinal)
    {
        RollDampingTarget,
        YawDampingTarget,
        PitchDampingTarget,
        PitchTailExponentTarget,
        LateralTailExponentTarget,
        LoadFactorProportionalTarget,
        LoadFactorIntegralTarget,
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

        LoadFactorLaw loadFactor = law.LoadFactor
            ?? throw new TuningSpecException("generic-fbw requires a fly-by-wire baseline with a control.load_factor law");
        YamlMappingNode root = ParseDocument(baseline.RawAirframeYaml);
        YamlMappingNode control = RequireMapping(root, "control", "baseline airframe");
        _ = RequireMapping(control, "damping", "baseline airframe control");
        _ = RequireMapping(control, "actuators", "baseline airframe control");
        _ = RequireMapping(control, "load_factor", "baseline airframe control");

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
                case PitchDampingTarget:
                    RequireDefault(parameter, law.DampingS.X, "baseline control.damping.pitch_s");
                    break;
                case PitchTailExponentTarget:
                    RequireDefault(parameter, 1.0, "anchored pitch tail exponent (1.0 reproduces authored high-q knots)");
                    ValidatePitchSchedule(law, spec, parameter);
                    break;
                case LateralTailExponentTarget:
                    RequireDefault(parameter, 0.0, "anchored lateral tail exponent (0.0 preserves the authored two-knot hold)");
                    ValidateLateralSchedule(law, spec, parameter);
                    break;
                case LoadFactorProportionalTarget:
                    RequireDefault(parameter, loadFactor.ProportionalLin, "baseline control.load_factor.proportional_lin");
                    break;
                case LoadFactorIntegralTarget:
                    RequireDefault(parameter, loadFactor.IntegralPerS, "baseline control.load_factor.integral_per_s");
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
        LoadFactorLaw loadFactor = law.LoadFactor
            ?? throw new TuningSpecException("generic-fbw requires a fly-by-wire baseline with a control.load_factor law");
        double[] unit = new double[spec.Controller.Parameters.Count];
        for (int index = 0; index < unit.Length; index++)
        {
            ParameterSpec parameter = spec.Controller.Parameters[index];
            double authored = parameter.Target switch
            {
                RollDampingTarget => law.DampingS.Y,
                YawDampingTarget => law.DampingS.Z,
                PitchDampingTarget => law.DampingS.X,
                PitchTailExponentTarget => 1.0,
                LateralTailExponentTarget => 0.0,
                LoadFactorProportionalTarget => loadFactor.ProportionalLin,
                LoadFactorIntegralTarget => loadFactor.IntegralPerS,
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

        if (mapped.TryGetValue(PitchDampingTarget, out double pitchDamping) && pitchDamping != DefaultOf(spec, PitchDampingTarget))
        {
            SetScalar(RequireMapping(control, "damping", "control"), "pitch_s", pitchDamping);
        }

        YamlMappingNode? loadFactorMapping = null;
        if (mapped.TryGetValue(LoadFactorProportionalTarget, out double loadFactorProportional) &&
            loadFactorProportional != DefaultOf(spec, LoadFactorProportionalTarget))
        {
            loadFactorMapping = RequireMapping(control, "load_factor", "control");
            SetScalar(loadFactorMapping, "proportional_lin", loadFactorProportional);
        }

        if (mapped.TryGetValue(LoadFactorIntegralTarget, out double loadFactorIntegral) &&
            loadFactorIntegral != DefaultOf(spec, LoadFactorIntegralTarget))
        {
            loadFactorMapping ??= RequireMapping(control, "load_factor", "control");
            SetScalar(loadFactorMapping, "integral_per_s", loadFactorIntegral);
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

        if (mapped.TryGetValue(PitchDampingTarget, out double pitchDamping) && Math.Abs(candidateLaw.DampingS.X - pitchDamping) > 1e-12 * Math.Max(1.0, Math.Abs(pitchDamping)))
        {
            throw new CandidateBuildException($"candidate bake did not preserve mapped pitch damping {pitchDamping.ToString("R", CultureInfo.InvariantCulture)}");
        }

        if (mapped.ContainsKey(LoadFactorProportionalTarget) || mapped.ContainsKey(LoadFactorIntegralTarget))
        {
            LoadFactorLaw candidateLoadFactor = candidateLaw.LoadFactor
                ?? throw new CandidateBuildException("candidate bake lost the fly-by-wire load-factor law");
            if (mapped.TryGetValue(LoadFactorProportionalTarget, out double proportional) &&
                Math.Abs(candidateLoadFactor.ProportionalLin - proportional) > 1e-12 * Math.Max(1.0, Math.Abs(proportional)))
            {
                throw new CandidateBuildException($"candidate bake did not preserve mapped load-factor proportional gain {proportional.ToString("R", CultureInfo.InvariantCulture)}");
            }

            if (mapped.TryGetValue(LoadFactorIntegralTarget, out double integral) &&
                Math.Abs(candidateLoadFactor.IntegralPerS - integral) > 1e-12 * Math.Max(1.0, Math.Abs(integral)))
            {
                throw new CandidateBuildException($"candidate bake did not preserve mapped load-factor integral gain {integral.ToString("R", CultureInfo.InvariantCulture)}");
            }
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
        else
        {
            VerifyGainScheduleEqual("pitch", baselineLaw.GainSchedule, candidateLaw.GainSchedule);
        }

        if (Math.Abs(lateralExponent) > 1e-12)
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
        else
        {
            if (baselineLaw.HasLateralGainSchedule != candidateLaw.HasLateralGainSchedule)
            {
                throw new CandidateBuildException("candidate bake unexpectedly changed lateral gain schedule presence");
            }

            if (baselineLaw.HasLateralGainSchedule)
            {
                VerifyGainScheduleEqual("lateral", baselineLaw.LateralGainSchedule, candidateLaw.LateralGainSchedule);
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

                    VerifyAerodynamicsUnchanged(perturbation.Kind, baselineDefinition, candidateDefinition);
                    break;
                case "mass_scale":
                    double expectedMass = baselineDefinition.MassKg * perturbation.Multiplier;
                    if (Math.Abs(candidateDefinition.MassKg - expectedMass) > 1e-9 * Math.Max(1.0, expectedMass))
                    {
                        throw new CandidateBuildException("candidate bake did not preserve the mass perturbation");
                    }

                    VerifyAerodynamicsUnchanged(perturbation.Kind, baselineDefinition, candidateDefinition);
                    break;
                case ElevatorControlPowerKind:
                case AileronControlPowerKind:
                    VerifyControlPower(perturbation, baselineLaw, candidateLaw, baselineDefinition, candidateDefinition, mapped);
                    break;
                default:
                    throw new CandidateBuildException($"unsupported perturbation kind '{perturbation.Kind}'");
            }
        }
    }

    private static readonly double[] RepresentativeAlphaFractions = [0.15, 0.5, 0.85];
    private static readonly double[] RepresentativeBetaFractions = [0.2, 0.5, 0.8];
    private static readonly double[] RepresentativeMach = [0.6, 0.95, 1.8];
    private static readonly (double RollHat, double PitchHat, double YawHat)[] RepresentativeBodyRates =
    [
        (0.0, 0.0, 0.0),
        (0.08, -0.05, 0.04),
    ];
    private static readonly double[] TargetDeflectionFractions = [0.25, 0.5, 0.75, 1.0, -0.25, -0.5, -0.75, -1.0];
    private static readonly double[] NonTargetDeflectionFractions = [0.5, -0.5, 1.0, -1.0];

    private static AeroInputs AeroAt(
        double alphaRad,
        double betaRad,
        double elevatorRad,
        double aileronRad,
        double rudderRad,
        double mach,
        double rollRateHat = 0.0,
        double pitchRateHat = 0.0,
        double yawRateHat = 0.0) =>
        new(alphaRad, betaRad, elevatorRad, aileronRad, rudderRad, mach, RollRateHat: rollRateHat, PitchRateHat: pitchRateHat, YawRateHat: yawRateHat);

    private static double[] RepresentativeAlpha(AerodynamicTables tables) =>
        RepresentativeSamples(tables.Alpha.MinimumRad, tables.Alpha.MaximumRad, RepresentativeAlphaFractions);

    private static double[] RepresentativeBeta(AerodynamicTables tables) =>
        RepresentativeSamples(tables.Beta.MinimumRad, tables.Beta.MaximumRad, RepresentativeBetaFractions);

    private static double[] RepresentativeSamples(double minimum, double maximum, double[] fractions)
    {
        double span = maximum - minimum;
        if (!(span > 0.0) || !double.IsFinite(span))
        {
            return [minimum];
        }

        var samples = new double[fractions.Length];
        for (int index = 0; index < fractions.Length; index++)
        {
            samples[index] = minimum + fractions[index] * span;
        }

        return samples;
    }

    // Independent check that a pure aerodynamic control-power perturbation only rescales the target
    // control's aerodynamic increments. Everything is evaluated through the public AerodynamicTables
    // API on the baked baseline and candidate definitions, not on the rewritten YAML.
    private static void VerifyControlPower(
        PerturbationSpec perturbation,
        ControlSystem baselineLaw,
        ControlSystem candidateLaw,
        AirframeDefinition baselineDefinition,
        AirframeDefinition candidateDefinition,
        IReadOnlyDictionary<string, double> mapped)
    {
        string kind = perturbation.Kind;
        bool elevator = kind == ElevatorControlPowerKind;
        double k = perturbation.Multiplier;

        AerodynamicTables baselineAero = baselineDefinition.Aerodynamics
            ?? throw new CandidateBuildException($"{kind} verification failed: the baked baseline has no aerodynamic tables");
        AerodynamicTables candidateAero = candidateDefinition.Aerodynamics
            ?? throw new CandidateBuildException($"{kind} verification failed: the candidate bake lost the aerodynamic tables");

        // A control-power corner is purely aerodynamic: the actuator-rate fields and the mass properties
        // stay at their baseline values, and the control-law fields keep exactly the mapped values.
        double expectedPitchDamping = mapped.TryGetValue(PitchDampingTarget, out double mappedPitchDamping) ? mappedPitchDamping : baselineLaw.DampingS.X;
        double expectedRollDamping = mapped.TryGetValue(RollDampingTarget, out double mappedRollDamping) ? mappedRollDamping : baselineLaw.DampingS.Y;
        double expectedYawDamping = mapped.TryGetValue(YawDampingTarget, out double mappedYawDamping) ? mappedYawDamping : baselineLaw.DampingS.Z;
        RequireUnchanged(kind, "pitch slew rate", baselineLaw.SlewRadPerS.X, candidateLaw.SlewRadPerS.X);
        RequireUnchanged(kind, "roll slew rate", baselineLaw.SlewRadPerS.Y, candidateLaw.SlewRadPerS.Y);
        RequireUnchanged(kind, "yaw slew rate", baselineLaw.SlewRadPerS.Z, candidateLaw.SlewRadPerS.Z);
        RequireUnchanged(kind, "pitch damping", expectedPitchDamping, candidateLaw.DampingS.X);
        RequireUnchanged(kind, "roll damping", expectedRollDamping, candidateLaw.DampingS.Y);
        RequireUnchanged(kind, "yaw damping", expectedYawDamping, candidateLaw.DampingS.Z);
        if (candidateLaw.Mode != baselineLaw.Mode)
        {
            throw new CandidateBuildException($"{kind} verification failed: control mode changed from {baselineLaw.Mode} to {candidateLaw.Mode}");
        }

        LoadFactorLaw baselineLoadFactor = baselineLaw.LoadFactor
            ?? throw new CandidateBuildException($"{kind} verification failed: the baseline has no load-factor law");
        LoadFactorLaw candidateLoadFactor = candidateLaw.LoadFactor
            ?? throw new CandidateBuildException($"{kind} verification failed: the candidate bake lost the load-factor law");
        double expectedProportional = mapped.TryGetValue(LoadFactorProportionalTarget, out double mappedProportional) ? mappedProportional : baselineLoadFactor.ProportionalLin;
        double expectedIntegral = mapped.TryGetValue(LoadFactorIntegralTarget, out double mappedIntegral) ? mappedIntegral : baselineLoadFactor.IntegralPerS;
        RequireUnchanged(kind, "maximum load factor", baselineLoadFactor.MaximumLin, candidateLoadFactor.MaximumLin);
        RequireUnchanged(kind, "minimum load factor", baselineLoadFactor.MinimumLin, candidateLoadFactor.MinimumLin);
        RequireUnchanged(kind, "load-factor knee", baselineLoadFactor.KneeLin, candidateLoadFactor.KneeLin);
        RequireUnchanged(kind, "load-factor proportional gain", expectedProportional, candidateLoadFactor.ProportionalLin);
        RequireUnchanged(kind, "load-factor integral gain", expectedIntegral, candidateLoadFactor.IntegralPerS);

        // Mass, inertia and fuel stay untouched; only the aerodynamic control power is scaled.
        RequireUnchanged(kind, "mass_kg", baselineDefinition.MassKg, candidateDefinition.MassKg);
        RequireUnchanged(kind, "roll inertia", baselineDefinition.InertiaKgM2.X, candidateDefinition.InertiaKgM2.X);
        RequireUnchanged(kind, "pitch inertia", baselineDefinition.InertiaKgM2.Y, candidateDefinition.InertiaKgM2.Y);
        RequireUnchanged(kind, "yaw inertia", baselineDefinition.InertiaKgM2.Z, candidateDefinition.InertiaKgM2.Z);
        if ((baselineDefinition.Fuel is null) != (candidateDefinition.Fuel is null))
        {
            throw new CandidateBuildException($"{kind} verification failed: fuel-system presence changed");
        }

        if ((baselineDefinition.MachCorrections is null) != (candidateDefinition.MachCorrections is null))
        {
            throw new CandidateBuildException($"{kind} verification failed: Mach-correction presence changed");
        }

        RequireUnchanged(kind, "pitch limit", baselineAero.Limits.PitchRad, candidateAero.Limits.PitchRad);
        RequireUnchanged(kind, "roll limit", baselineAero.Limits.RollRad, candidateAero.Limits.RollRad);
        RequireUnchanged(kind, "yaw limit", baselineAero.Limits.YawRad, candidateAero.Limits.YawRad);

        double targetLimit = elevator ? baselineAero.Limits.PitchRad : baselineAero.Limits.RollRad;
        if (!(targetLimit > 0.0) || !double.IsFinite(targetLimit))
        {
            throw new CandidateBuildException($"{kind} verification failed: baseline {(elevator ? "pitch" : "roll")} control limit is not positive");
        }

        double pitchLimit = baselineAero.Limits.PitchRad;
        double rollLimit = baselineAero.Limits.RollRad;
        double yawLimit = baselineAero.Limits.YawRad;
        double[] alphas = RepresentativeAlpha(baselineAero);
        double[] betas = RepresentativeBeta(baselineAero);
        foreach (double alpha in alphas)
        {
            foreach (double beta in betas)
            {
                foreach (double mach in RepresentativeMach)
                {
                    foreach ((double rollHat, double pitchHat, double yawHat) in RepresentativeBodyRates)
                    {
                        string where = $"alpha={alpha.ToString("R", CultureInfo.InvariantCulture)} rad, beta={beta.ToString("R", CultureInfo.InvariantCulture)} rad, mach={mach.ToString("R", CultureInfo.InvariantCulture)}, rates=({rollHat.ToString("R", CultureInfo.InvariantCulture)},{pitchHat.ToString("R", CultureInfo.InvariantCulture)},{yawHat.ToString("R", CultureInfo.InvariantCulture)})";
                        AeroInputs zeroInputs = AeroAt(alpha, beta, 0.0, 0.0, 0.0, mach, rollHat, pitchHat, yawHat);
                        AeroCoefficients baselineZero = baselineAero.Evaluate(zeroInputs);
                        AeroCoefficients candidateZero = candidateAero.Evaluate(zeroInputs);
                        VerifyCoefficientsEqual(kind, "zero-control coefficients", where, baselineZero, candidateZero);

                        foreach (double fraction in TargetDeflectionFractions)
                        {
                            double deflection = fraction * targetLimit;
                            AeroInputs deflectedInputs = elevator
                                ? AeroAt(alpha, beta, deflection, 0.0, 0.0, mach, rollHat, pitchHat, yawHat)
                                : AeroAt(alpha, beta, 0.0, deflection, 0.0, mach, rollHat, pitchHat, yawHat);
                            AeroCoefficients baselineDeflected = baselineAero.Evaluate(deflectedInputs);
                            AeroCoefficients candidateDeflected = candidateAero.Evaluate(deflectedInputs);
                            VerifyIncrementsScaled(
                                kind,
                                $"{(elevator ? "elevator" : "aileron")} deflection {fraction.ToString("R", CultureInfo.InvariantCulture)} x limit",
                                where,
                                baselineZero,
                                baselineDeflected,
                                candidateZero,
                                candidateDeflected,
                                k);
                        }

                        // Non-target control increments must be unchanged both with the target control at zero
                        // and with the target control deflected. The target equilibrium itself may differ.
                        double halfTarget = 0.5 * targetLimit;
                        AeroInputs halfTargetInputs = elevator
                            ? AeroAt(alpha, beta, halfTarget, 0.0, 0.0, mach, rollHat, pitchHat, yawHat)
                            : AeroAt(alpha, beta, 0.0, halfTarget, 0.0, mach, rollHat, pitchHat, yawHat);
                        AeroCoefficients baselineHalfTarget = baselineAero.Evaluate(halfTargetInputs);
                        AeroCoefficients candidateHalfTarget = candidateAero.Evaluate(halfTargetInputs);
                        foreach (double fraction in NonTargetDeflectionFractions)
                        {
                            if (elevator)
                            {
                                foreach ((string name, double limit) in new[] { ("aileron", rollLimit), ("rudder", yawLimit) })
                                {
                                    double deflection = fraction * limit;
                                    AeroInputs atZero = name == "aileron"
                                        ? AeroAt(alpha, beta, 0.0, deflection, 0.0, mach, rollHat, pitchHat, yawHat)
                                        : AeroAt(alpha, beta, 0.0, 0.0, deflection, mach, rollHat, pitchHat, yawHat);
                                    AeroInputs atHalf = name == "aileron"
                                        ? AeroAt(alpha, beta, halfTarget, deflection, 0.0, mach, rollHat, pitchHat, yawHat)
                                        : AeroAt(alpha, beta, halfTarget, 0.0, deflection, mach, rollHat, pitchHat, yawHat);
                                    VerifyNonTargetIncrement(kind, name, fraction, where, baselineAero, candidateAero, baselineZero, candidateZero, atZero);
                                    VerifyNonTargetIncrement(kind, name, fraction, where, baselineAero, candidateAero, baselineHalfTarget, candidateHalfTarget, atHalf);
                                }
                            }
                            else
                            {
                                foreach ((string name, double limit) in new[] { ("elevator", pitchLimit), ("rudder", yawLimit) })
                                {
                                    double deflection = fraction * limit;
                                    AeroInputs atZero = name == "elevator"
                                        ? AeroAt(alpha, beta, deflection, 0.0, 0.0, mach, rollHat, pitchHat, yawHat)
                                        : AeroAt(alpha, beta, 0.0, 0.0, deflection, mach, rollHat, pitchHat, yawHat);
                                    AeroInputs atHalf = name == "elevator"
                                        ? AeroAt(alpha, beta, deflection, halfTarget, 0.0, mach, rollHat, pitchHat, yawHat)
                                        : AeroAt(alpha, beta, 0.0, halfTarget, deflection, mach, rollHat, pitchHat, yawHat);
                                    VerifyNonTargetIncrement(kind, name, fraction, where, baselineAero, candidateAero, baselineZero, candidateZero, atZero);
                                    VerifyNonTargetIncrement(kind, name, fraction, where, baselineAero, candidateAero, baselineHalfTarget, candidateHalfTarget, atHalf);
                                }
                            }
                        }
                    }
                }
            }
        }
    }

    private static void VerifyNonTargetIncrement(
        string kind,
        string controlName,
        double fraction,
        string where,
        AerodynamicTables baselineAero,
        AerodynamicTables candidateAero,
        AeroCoefficients baselineReference,
        AeroCoefficients candidateReference,
        AeroInputs deflectedInputs)
    {
        AeroCoefficients baselineDeflected = baselineAero.Evaluate(deflectedInputs);
        AeroCoefficients candidateDeflected = candidateAero.Evaluate(deflectedInputs);
        double expectedCx = baselineDeflected.Cx - baselineReference.Cx;
        double actualCx = candidateDeflected.Cx - candidateReference.Cx;
        CompareIncrement(kind, $"non-target {controlName} increment at {fraction.ToString("R", CultureInfo.InvariantCulture)} x limit", where, "Cx", expectedCx, actualCx, 1.0);
        CompareIncrement(kind, $"non-target {controlName} increment at {fraction.ToString("R", CultureInfo.InvariantCulture)} x limit", where, "Cy", baselineDeflected.Cy - baselineReference.Cy, candidateDeflected.Cy - candidateReference.Cy, 1.0);
        CompareIncrement(kind, $"non-target {controlName} increment at {fraction.ToString("R", CultureInfo.InvariantCulture)} x limit", where, "Cz", baselineDeflected.Cz - baselineReference.Cz, candidateDeflected.Cz - candidateReference.Cz, 1.0);
        CompareIncrement(kind, $"non-target {controlName} increment at {fraction.ToString("R", CultureInfo.InvariantCulture)} x limit", where, "Cl", baselineDeflected.Cl - baselineReference.Cl, candidateDeflected.Cl - candidateReference.Cl, 1.0);
        CompareIncrement(kind, $"non-target {controlName} increment at {fraction.ToString("R", CultureInfo.InvariantCulture)} x limit", where, "Cm", baselineDeflected.Cm - baselineReference.Cm, candidateDeflected.Cm - candidateReference.Cm, 1.0);
        CompareIncrement(kind, $"non-target {controlName} increment at {fraction.ToString("R", CultureInfo.InvariantCulture)} x limit", where, "Cn", baselineDeflected.Cn - baselineReference.Cn, candidateDeflected.Cn - candidateReference.Cn, 1.0);
    }

    // Slew and mass corners leave every aerodynamic coefficient at the baseline value, including at
    // representative nonzero control deflections where the zero-control slice alone would be too weak.
    private static void VerifyAerodynamicsUnchanged(string kind, AirframeDefinition baselineDefinition, AirframeDefinition candidateDefinition)
    {
        bool baselineHasTables = baselineDefinition.Aerodynamics is not null;
        bool candidateHasTables = candidateDefinition.Aerodynamics is not null;
        if (baselineHasTables != candidateHasTables)
        {
            throw new CandidateBuildException($"{kind} verification failed: aerodynamic table presence changed");
        }

        if (!baselineHasTables)
        {
            return;
        }

        AerodynamicTables baselineAero = baselineDefinition.Aerodynamics!;
        AerodynamicTables candidateAero = candidateDefinition.Aerodynamics!;
        double pitchLimit = baselineAero.Limits.PitchRad;
        double rollLimit = baselineAero.Limits.RollRad;
        double yawLimit = baselineAero.Limits.YawRad;
        double[] alphas = RepresentativeAlpha(baselineAero);
        double[] betas = RepresentativeBeta(baselineAero);
        foreach (double alpha in alphas)
        {
            foreach (double beta in betas)
            {
                foreach (double mach in RepresentativeMach)
                {
                    foreach ((double rollHat, double pitchHat, double yawHat) in RepresentativeBodyRates)
                    {
                        string where = $"alpha={alpha.ToString("R", CultureInfo.InvariantCulture)} rad, beta={beta.ToString("R", CultureInfo.InvariantCulture)} rad, mach={mach.ToString("R", CultureInfo.InvariantCulture)}, rates=({rollHat.ToString("R", CultureInfo.InvariantCulture)},{pitchHat.ToString("R", CultureInfo.InvariantCulture)},{yawHat.ToString("R", CultureInfo.InvariantCulture)})";
                        foreach (double fraction in new[] { 0.0, 0.5, -0.5, 1.0, -1.0 })
                        {
                            AeroInputs inputs = AeroAt(alpha, beta, fraction * pitchLimit, fraction * rollLimit, fraction * yawLimit, mach, rollHat, pitchHat, yawHat);
                            VerifyCoefficientsEqual(
                                kind,
                                $"aerodynamic coefficients at control fraction {fraction.ToString("R", CultureInfo.InvariantCulture)}",
                                where,
                                baselineAero.Evaluate(inputs),
                                candidateAero.Evaluate(inputs));
                        }
                    }
                }
            }
        }
    }

    private static void VerifyCoefficientsEqual(string kind, string check, string where, AeroCoefficients baseline, AeroCoefficients candidate)
    {
        CompareEqual(kind, check, where, "Cx", baseline.Cx, candidate.Cx);
        CompareEqual(kind, check, where, "Cy", baseline.Cy, candidate.Cy);
        CompareEqual(kind, check, where, "Cz", baseline.Cz, candidate.Cz);
        CompareEqual(kind, check, where, "Cl", baseline.Cl, candidate.Cl);
        CompareEqual(kind, check, where, "Cm", baseline.Cm, candidate.Cm);
        CompareEqual(kind, check, where, "Cn", baseline.Cn, candidate.Cn);
    }

    private static void CompareEqual(string kind, string check, string where, string coefficient, double baseline, double candidate)
    {
        double tolerance = 1e-12 * Math.Max(1.0, Math.Abs(baseline));
        if (Math.Abs(candidate - baseline) > tolerance)
        {
            throw new CandidateBuildException(
                $"{kind} verification failed: {check} {where} {coefficient} changed from {baseline.ToString("R", CultureInfo.InvariantCulture)} to {candidate.ToString("R", CultureInfo.InvariantCulture)} (tolerance {tolerance.ToString("R", CultureInfo.InvariantCulture)})");
        }
    }

    private static void VerifyIncrementsScaled(
        string kind,
        string check,
        string where,
        AeroCoefficients baselineZero,
        AeroCoefficients baselineDeflected,
        AeroCoefficients candidateZero,
        AeroCoefficients candidateDeflected,
        double multiplier)
    {
        CompareIncrement(kind, check, where, "Cx", baselineDeflected.Cx - baselineZero.Cx, candidateDeflected.Cx - candidateZero.Cx, multiplier);
        CompareIncrement(kind, check, where, "Cy", baselineDeflected.Cy - baselineZero.Cy, candidateDeflected.Cy - candidateZero.Cy, multiplier);
        CompareIncrement(kind, check, where, "Cz", baselineDeflected.Cz - baselineZero.Cz, candidateDeflected.Cz - candidateZero.Cz, multiplier);
        CompareIncrement(kind, check, where, "Cl", baselineDeflected.Cl - baselineZero.Cl, candidateDeflected.Cl - candidateZero.Cl, multiplier);
        CompareIncrement(kind, check, where, "Cm", baselineDeflected.Cm - baselineZero.Cm, candidateDeflected.Cm - candidateZero.Cm, multiplier);
        CompareIncrement(kind, check, where, "Cn", baselineDeflected.Cn - baselineZero.Cn, candidateDeflected.Cn - candidateZero.Cn, multiplier);
    }

    private static void CompareIncrement(string kind, string check, string where, string coefficient, double baselineIncrement, double candidateIncrement, double multiplier)
    {
        double expected = multiplier * baselineIncrement;
        double tolerance = 1e-11 * Math.Max(1.0, Math.Max(Math.Abs(expected), Math.Abs(baselineIncrement)));
        if (Math.Abs(candidateIncrement - expected) > tolerance)
        {
            throw new CandidateBuildException(
                $"{kind} verification failed: {check} {where} {coefficient} candidate increment {candidateIncrement.ToString("R", CultureInfo.InvariantCulture)} does not match {multiplier.ToString("R", CultureInfo.InvariantCulture)} x baseline increment {expected.ToString("R", CultureInfo.InvariantCulture)} (tolerance {tolerance.ToString("R", CultureInfo.InvariantCulture)})");
        }
    }

    private static void RequireUnchanged(string kind, string what, double baseline, double candidate)
    {
        double tolerance = 1e-12 * Math.Max(1.0, Math.Abs(baseline));
        if (Math.Abs(candidate - baseline) > tolerance)
        {
            throw new CandidateBuildException(
                $"{kind} verification failed: {what} changed from {baseline.ToString("R", CultureInfo.InvariantCulture)} to {candidate.ToString("R", CultureInfo.InvariantCulture)}");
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

            case ElevatorControlPowerKind:
                ApplyControlPowerPerturbation(root, perturbation, AeroVariable.Elevator);
                break;

            case AileronControlPowerKind:
                ApplyControlPowerPerturbation(root, perturbation, AeroVariable.Aileron);
                break;

            default:
                throw new CandidateBuildException($"unsupported perturbation kind '{perturbation.Kind}'");
        }
    }

    // Rewrites only the target-control dependence of single-control-axis aerodynamic terms. The
    // zero-control slice T0 stays exact; deflected values become T0 + k * (T - T0). When zero is not
    // a breakpoint and T0 is nonzero, the term is split into a T0 base term plus a pure increment term.
    private static void ApplyControlPowerPerturbation(YamlMappingNode root, PerturbationSpec perturbation, AeroVariable target)
    {
        string kind = perturbation.Kind;
        string targetVariable = target == AeroVariable.Elevator ? "elevator" : "aileron";
        double multiplier = perturbation.Multiplier;
        if (!double.IsFinite(multiplier) || !(multiplier > 0.0) || multiplier > 10.0)
        {
            throw new CandidateBuildException(
                $"{kind}: multiplier must be a finite value in (0, 10]; got {multiplier.ToString("R", CultureInfo.InvariantCulture)}");
        }

        YamlNode? aerodynamicsNode = FindChild(root, "aerodynamics");
        if (aerodynamicsNode is null)
        {
            throw new CandidateBuildException(
                $"perturbation '{perturbation.Id}' (kind '{kind}') requires an airframe with an 'aerodynamics' table; the baseline has no aerodynamics table, so {targetVariable} control power cannot be scaled");
        }

        if (aerodynamicsNode is not YamlMappingNode aerodynamics)
        {
            throw new CandidateBuildException($"{kind}: baseline 'aerodynamics' must be a mapping with a 'terms' sequence");
        }

        YamlNode? termsNode = FindChild(aerodynamics, "terms");
        if (termsNode is not YamlSequenceNode terms)
        {
            throw new CandidateBuildException(
                $"perturbation '{perturbation.Id}' (kind '{kind}') requires an airframe with an 'aerodynamics.terms' sequence; the baseline cannot be used for {targetVariable} control-power scaling");
        }

        if (terms.Children.Count == 0)
        {
            throw new CandidateBuildException($"{kind}: baseline 'aerodynamics.terms' is empty, so {targetVariable} control power cannot be scaled");
        }

        var parsed = new List<ParsedAeroTerm>(terms.Children.Count);
        for (int index = 0; index < terms.Children.Count; index++)
        {
            YamlMappingNode node = AsMapping(terms.Children[index], $"aerodynamics.terms[{index}]");
            parsed.Add(ParseAeroTerm(node, index));
        }

        // Classify every term before mutating any of them so a rejected candidate never leaves a partial rewrite.
        foreach (ParsedAeroTerm term in parsed)
        {
            List<ParsedAeroAxis> controlAxes = term.Axes.Where(axis => axis.IsControl).ToList();
            if (controlAxes.Count >= 2)
            {
                throw new CandidateBuildException(
                    $"{kind}: aerodynamic term {term.Index} (coefficient {term.Coefficient}) has {controlAxes.Count} control axes ({string.Join(", ", controlAxes.Select(axis => axis.Variable))}); control-power scaling supports only terms with at most one control axis because a multi-control term cannot be attributed to a single control's power");
            }
        }

        if (multiplier == 1.0)
        {
            // Unit scaling is the identity on the authored tables; keep the YAML untouched.
            return;
        }

        var replacement = new List<YamlNode>(terms.Children.Count);
        foreach (ParsedAeroTerm term in parsed)
        {
            ParsedAeroAxis? controlAxis = null;
            int controlAxisIndex = -1;
            for (int index = 0; index < term.Axes.Count; index++)
            {
                if (term.Axes[index].IsControl)
                {
                    controlAxis = term.Axes[index];
                    controlAxisIndex = index;
                    break;
                }
            }

            if (controlAxis is null || controlAxis.Known != target)
            {
                // Terms without the target axis, constants and rate-only terms are untouched.
                replacement.Add(term.Node);
                continue;
            }

            double[] zeroSlice = ComputeZeroControlSlice(term, controlAxisIndex, out bool hasZeroBreakpoint, out int zeroBreakpointIndex);
            bool allZeroSlice = true;
            foreach (double value in zeroSlice)
            {
                if (value != 0.0)
                {
                    allZeroSlice = false;
                    break;
                }
            }

            if (allZeroSlice)
            {
                // Pure control-power term: T(delta) = k * T(delta) leaves the zero slice at zero.
                var scaled = new double[term.Values.Length];
                for (int index = 0; index < scaled.Length; index++)
                {
                    scaled[index] = term.Values[index] * multiplier;
                }

                SetSequenceValues(term.ValuesNode, scaled, $"{kind}: aerodynamic term {term.Index} (coefficient {term.Coefficient}) values");
                replacement.Add(term.Node);
                continue;
            }

            if (hasZeroBreakpoint)
            {
                // In-place rewrite: every non-slice value becomes T0 + k * (T - T0); the slice scalar at
                // the zero breakpoint is left exactly as authored, even when k == 1 is not involved.
                ParsedAeroAxis axis = term.Axes[controlAxisIndex];
                int controlCount = axis.Breakpoints.Length;
                int stride = ControlStride(term, controlAxisIndex);
                int block = controlCount * stride;
                int otherCount = zeroSlice.Length;
                for (int other = 0; other < otherCount; other++)
                {
                    double zeroValue = zeroSlice[other];
                    int outer = other / stride;
                    int inner = other % stride;
                    int blockBase = outer * block + inner;
                    for (int m = 0; m < controlCount; m++)
                    {
                        if (m == zeroBreakpointIndex)
                        {
                            continue;
                        }

                        int flat = blockBase + m * stride;
                        double rewritten = zeroValue + multiplier * (term.Values[flat] - zeroValue);
                        SetSequenceValue(term.ValuesNode, flat, rewritten, $"{kind}: aerodynamic term {term.Index} (coefficient {term.Coefficient}) values");
                    }
                }

                replacement.Add(term.Node);
                continue;
            }

            // Zero is not a breakpoint and the zero-control slice is nonzero: split into a base term
            // without the control axis holding T0 plus the original term as a pure k * (T - T0) increment.
            int fallbackControlCount = controlAxis.Breakpoints.Length;
            int fallbackStride = ControlStride(term, controlAxisIndex);
            int fallbackBlock = fallbackControlCount * fallbackStride;
            var increments = new double[term.Values.Length];
            for (int other = 0; other < zeroSlice.Length; other++)
            {
                double zeroValue = zeroSlice[other];
                int outer = other / fallbackStride;
                int inner = other % fallbackStride;
                int blockBase = outer * fallbackBlock + inner;
                for (int m = 0; m < fallbackControlCount; m++)
                {
                    int flat = blockBase + m * fallbackStride;
                    increments[flat] = multiplier * (term.Values[flat] - zeroValue);
                }
            }

            SetSequenceValues(term.ValuesNode, increments, $"{kind}: aerodynamic term {term.Index} (coefficient {term.Coefficient}) increment values");
            YamlMappingNode baseTerm = BuildSplitBaseTerm(term, controlAxisIndex, zeroSlice);
            replacement.Add(baseTerm);
            replacement.Add(term.Node);
        }

        terms.Children.Clear();
        foreach (YamlNode node in replacement)
        {
            terms.Children.Add(node);
        }
    }

    private sealed record ParsedAeroAxis(string Variable, AeroVariable? Known, string BreakpointKey, double[] Breakpoints)
    {
        public bool IsControl => Known is AeroVariable.Elevator or AeroVariable.Aileron or AeroVariable.Rudder;
    }

    private sealed record ParsedAeroTerm(int Index, string Coefficient, string? Rate, List<ParsedAeroAxis> Axes, YamlMappingNode Node, YamlSequenceNode ValuesNode, double[] Values);

    private static ParsedAeroTerm ParseAeroTerm(YamlMappingNode node, int index)
    {
        string context = $"aerodynamics.terms[{index}]";
        string coefficient = RequireScalarText(node, "coefficient", context);
        string? rate = null;
        if (FindChild(node, "rate") is not null)
        {
            rate = RequireScalarText(node, "rate", context);
        }

        var axes = new List<ParsedAeroAxis>();
        YamlNode? axesNode = FindChild(node, "axes");
        if (axesNode is not null)
        {
            if (axesNode is not YamlSequenceNode axesSequence)
            {
                throw new CandidateBuildException($"{context}: 'axes' must be a sequence");
            }

            for (int axisIndex = 0; axisIndex < axesSequence.Children.Count; axisIndex++)
            {
                axes.Add(ParseAeroAxis(axesSequence.Children[axisIndex], $"{context}.axes[{axisIndex}]"));
            }
        }

        if (FindChild(node, "values") is not YamlSequenceNode valuesNode)
        {
            throw new CandidateBuildException($"{context}: missing 'values' sequence");
        }

        double[] values = ParseNumberSequence(valuesNode, $"{context}.values");
        long expectedCount = 1;
        foreach (ParsedAeroAxis axis in axes)
        {
            expectedCount *= axis.Breakpoints.Length;
            if (expectedCount > AerodynamicTables.MaximumValues)
            {
                throw new CandidateBuildException($"{context}: aerodynamic term is larger than the supported table size");
            }
        }

        if (values.Length != expectedCount)
        {
            throw new CandidateBuildException($"{context}: term has {values.Length} values but its axes require {expectedCount}");
        }

        return new ParsedAeroTerm(index, coefficient, rate, axes, node, valuesNode, values);
    }

    private static ParsedAeroAxis ParseAeroAxis(YamlNode node, string context)
    {
        YamlMappingNode mapping = AsMapping(node, context);
        string variable = RequireScalarText(mapping, "variable", context);
        AeroVariable? known = variable switch
        {
            "alpha" => AeroVariable.Alpha,
            "beta" => AeroVariable.Beta,
            "elevator" => AeroVariable.Elevator,
            "aileron" => AeroVariable.Aileron,
            "rudder" => AeroVariable.Rudder,
            "mach" => AeroVariable.Mach,
            _ => null,
        };
        if (known is null)
        {
            throw new CandidateBuildException($"{context}: unknown aerodynamic axis variable '{variable}'");
        }

        string? breakpointKey = null;
        YamlNode? breakpointsNode = null;
        foreach (string candidateKey in new[] { "breakpoints_deg", "breakpoints_rad", "breakpoints_lin" })
        {
            YamlNode? candidateNode = FindChild(mapping, candidateKey);
            if (candidateNode is not null)
            {
                breakpointKey = candidateKey;
                breakpointsNode = candidateNode;
                break;
            }
        }

        if (breakpointKey is null || breakpointsNode is not YamlSequenceNode breakpointsSequence)
        {
            throw new CandidateBuildException($"{context}: axis '{variable}' needs a breakpoints sequence");
        }

        double[] breakpoints = ParseNumberSequence(breakpointsSequence, $"{context}.{breakpointKey}");
        if (breakpoints.Length < 2)
        {
            throw new CandidateBuildException($"{context}: axis '{variable}' needs at least two breakpoints");
        }

        for (int index = 1; index < breakpoints.Length; index++)
        {
            if (!(breakpoints[index] > breakpoints[index - 1]))
            {
                throw new CandidateBuildException($"{context}: axis '{variable}' breakpoints must be strictly increasing");
            }
        }

        return new ParsedAeroAxis(variable, known, breakpointKey, breakpoints);
    }

    // Flat value layout has the last axis fastest. This is the spacing between adjacent breakpoints
    // of one axis; for the control axis it is the number of values in each zero-control slice element.
    private static int ControlStride(ParsedAeroTerm term, int controlAxisIndex)
    {
        int stride = 1;
        for (int axis = controlAxisIndex + 1; axis < term.Axes.Count; axis++)
        {
            stride = checked(stride * term.Axes[axis].Breakpoints.Length);
        }

        return stride;
    }

    // T0 at the target-control coordinate zero: the authored slice when zero is a breakpoint, otherwise
    // the same multilinear interpolation the runtime uses (clamped at the axis edges).
    private static double[] ComputeZeroControlSlice(ParsedAeroTerm term, int controlAxisIndex, out bool hasZeroBreakpoint, out int zeroBreakpointIndex)
    {
        ParsedAeroAxis axis = term.Axes[controlAxisIndex];
        double[] breakpoints = axis.Breakpoints;
        int controlCount = breakpoints.Length;
        hasZeroBreakpoint = false;
        zeroBreakpointIndex = -1;
        for (int m = 0; m < controlCount; m++)
        {
            if (breakpoints[m] == 0.0)
            {
                hasZeroBreakpoint = true;
                zeroBreakpointIndex = m;
                break;
            }
        }

        int stride = ControlStride(term, controlAxisIndex);
        int block = checked(controlCount * stride);
        int otherCount = term.Values.Length / controlCount;
        var slice = new double[otherCount];
        if (hasZeroBreakpoint)
        {
            for (int other = 0; other < otherCount; other++)
            {
                int outer = other / stride;
                int inner = other % stride;
                slice[other] = term.Values[(outer * block) + (zeroBreakpointIndex * stride) + inner];
            }

            return slice;
        }

        int lowerIndex;
        double weight;
        if (0.0 <= breakpoints[0])
        {
            // Zero is at or below the first breakpoint: the runtime holds the first value.
            lowerIndex = 0;
            weight = 0.0;
        }
        else if (0.0 >= breakpoints[controlCount - 1])
        {
            // Zero is at or above the last breakpoint: the runtime holds the last value.
            lowerIndex = controlCount - 2;
            weight = 1.0;
        }
        else
        {
            lowerIndex = 0;
            while (lowerIndex + 1 < controlCount - 1 && breakpoints[lowerIndex + 1] <= 0.0)
            {
                lowerIndex++;
            }

            weight = Math.Clamp((0.0 - breakpoints[lowerIndex]) / (breakpoints[lowerIndex + 1] - breakpoints[lowerIndex]), 0.0, 1.0);
        }

        for (int other = 0; other < otherCount; other++)
        {
            int outer = other / stride;
            int inner = other % stride;
            int blockBase = (outer * block) + inner;
            double lowerValue = term.Values[blockBase + (lowerIndex * stride)];
            double upperValue = term.Values[blockBase + ((lowerIndex + 1) * stride)];
            slice[other] = ((1.0 - weight) * lowerValue) + (weight * upperValue);
        }

        return slice;
    }

    private static YamlMappingNode BuildSplitBaseTerm(ParsedAeroTerm term, int controlAxisIndex, double[] zeroSlice)
    {
        var baseTerm = new YamlMappingNode
        {
            { new YamlScalarNode("coefficient"), new YamlScalarNode(term.Coefficient) },
        };
        if (term.Rate is not null)
        {
            baseTerm.Add(new YamlScalarNode("rate"), new YamlScalarNode(term.Rate));
        }

        if (term.Axes.Count > 1)
        {
            var axes = new YamlSequenceNode();
            for (int index = 0; index < term.Axes.Count; index++)
            {
                if (index == controlAxisIndex)
                {
                    continue;
                }

                ParsedAeroAxis axis = term.Axes[index];
                var breakpoints = new YamlSequenceNode();
                foreach (double breakpoint in axis.Breakpoints)
                {
                    breakpoints.Add(new YamlScalarNode(Format(breakpoint)));
                }

                axes.Add(new YamlMappingNode
                {
                    { new YamlScalarNode("variable"), new YamlScalarNode(axis.Variable) },
                    { new YamlScalarNode(axis.BreakpointKey), breakpoints },
                });
            }

            baseTerm.Add(new YamlScalarNode("axes"), axes);
        }

        var values = new YamlSequenceNode();
        foreach (double value in zeroSlice)
        {
            values.Add(new YamlScalarNode(Format(value)));
        }

        baseTerm.Add(new YamlScalarNode("values"), values);
        return baseTerm;
    }

    private static string RequireScalarText(YamlMappingNode mapping, string key, string context)
    {
        YamlNode node = FindChild(mapping, key) ?? throw new CandidateBuildException($"{context}: missing '{key}'");
        return node is YamlScalarNode { Value: string text } && text.Length > 0
            ? text
            : throw new CandidateBuildException($"{context}: expected scalar text for '{key}'");
    }

    private static double[] ParseNumberSequence(YamlSequenceNode sequence, string context)
    {
        var values = new double[sequence.Children.Count];
        for (int index = 0; index < values.Length; index++)
        {
            if (sequence.Children[index] is not YamlScalarNode { Value: string text } ||
                !double.TryParse(text, NumberStyles.Float, CultureInfo.InvariantCulture, out double value) ||
                !double.IsFinite(value))
            {
                throw new CandidateBuildException($"{context}[{index}]: expected a finite number");
            }

            values[index] = value;
        }

        return values;
    }

    private static void SetSequenceValues(YamlSequenceNode sequence, double[] values, string context)
    {
        if (sequence.Children.Count != values.Length)
        {
            throw new CandidateBuildException($"{context}: expected {values.Length} existing scalars, found {sequence.Children.Count}");
        }

        for (int index = 0; index < values.Length; index++)
        {
            SetSequenceValue(sequence, index, values[index], context);
        }
    }

    private static void SetSequenceValue(YamlSequenceNode sequence, int index, double value, string context)
    {
        if (sequence.Children[index] is not YamlScalarNode scalar)
        {
            throw new CandidateBuildException($"{context}[{index}]: existing value is not a scalar");
        }

        scalar.Value = Format(value);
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

    private static void VerifyGainScheduleEqual(string axisName, ReadOnlySpan<GainKnot> baseline, ReadOnlySpan<GainKnot> candidate)
    {
        if (candidate.Length != baseline.Length)
        {
            throw new CandidateBuildException($"candidate bake changed the number of {axisName} gain knots unexpectedly");
        }

        for (int index = 0; index < baseline.Length; index++)
        {
            if (candidate[index].DynamicPressurePa != baseline[index].DynamicPressurePa ||
                Math.Abs(candidate[index].GainMultiplierLin - baseline[index].GainMultiplierLin) > 1e-12 * Math.Max(1.0, baseline[index].GainMultiplierLin))
            {
                throw new CandidateBuildException($"candidate bake {axisName} knot {index} unexpectedly changed from baseline");
            }
        }
    }

    private static void ValidatePitchSchedule(ControlSystem law, TuningSpec spec, ParameterSpec parameter)
    {
        _ = spec;
        if (parameter.Min < 0.0)
        {
            throw new TuningSpecException(
                $"controller.parameters[{parameter.Id}]: pitch tail exponent min must be >= 0.0 so the gain schedule stays strictly falling");
        }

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
        if (parameter.Min < 0.0)
        {
            throw new TuningSpecException(
                $"controller.parameters[{parameter.Id}]: lateral tail exponent min must be >= 0.0 so the lateral gain schedule stays strictly falling");
        }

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
