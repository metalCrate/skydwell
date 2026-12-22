using System;
using System.Collections.Generic;

namespace AircraftTuner.Model;

/// <summary>Thrown when a tuning specification is malformed, inconsistent or unsupported.</summary>
public sealed class TuningSpecException : Exception
{
    public TuningSpecException(string message)
        : base(message)
    {
    }

    public TuningSpecException(string message, Exception inner)
        : base(message, inner)
    {
    }
}

public enum ParameterScale
{
    Linear,
    Log10,
}

public enum ScenarioProtocol
{
    PitchPull,
    PitchReversal,
    RollPulse,
    YawDoublet,
    OppositeStickReversal,
    LoadedRollingPull,
}

public enum ScenarioTrim
{
    Trimmed,
    Untrimmed,
}

public enum GateCategory
{
    Validity,
    Envelope,
    Handling,
    NonRegression,
}

public enum SearchMethod
{
    PatternSearch,
    NelderMead,
    Hybrid,
}

public sealed record AircraftSpec(
    string ConfigRoot,
    string AirframeYaml,
    string AirframeKey,
    string AtmosphereYaml,
    string AtmosphereKey,
    double GrossMassKg);

public sealed record BaselineSpec(
    string Id,
    string AirframeYamlSha256,
    string AirframePackSha256,
    string AtmospherePackSha256)
{
    /// <summary>
    /// Declared hard-rule IDs that the frozen baseline is known to fail.  Waivers apply to baseline
    /// validation only: every candidate and the winner are still judged against every hard rule.
    /// </summary>
    public IReadOnlyList<string> GateWaivers { get; init; } = Array.Empty<string>();
}

public sealed record ParameterSpec(
    string Id,
    string Target,
    double Min,
    double Max,
    double Default,
    ParameterScale Scale,
    double RegularizationWeight)
{
    public double UnitFromPhysical(double value)
    {
        if (Scale == ParameterScale.Log10)
        {
            double lo = Math.Log10(Min);
            double hi = Math.Log10(Max);
            return (Math.Log10(value) - lo) / (hi - lo);
        }

        return (value - Min) / (Max - Min);
    }

    public double PhysicalFromUnit(double unit)
    {
        double clamped = Math.Clamp(unit, 0.0, 1.0);
        double value = Scale == ParameterScale.Log10
            ? Math.Pow(10.0, Math.Log10(Min) + clamped * (Math.Log10(Max) - Math.Log10(Min)))
            : Min + clamped * (Max - Min);
        return Math.Clamp(value, Min, Max);
    }

    public double DefaultUnit => Math.Clamp(UnitFromPhysical(Default), 0.0, 1.0);
}

public sealed record ControllerSpec(string Adapter, IReadOnlyList<ParameterSpec> Parameters);

public sealed record StickSegment(double FromS, double ToS, double Pitch, double Roll, double Yaw);

public sealed record ScenarioSpec(
    string Id,
    ScenarioProtocol Protocol,
    double AltitudeM,
    double Mach,
    ScenarioTrim Trim,
    double Throttle,
    double SettleS,
    double DurationS,
    ulong Seed,
    IReadOnlyList<StickSegment> Stick,
    double? TargetLoadFactor);

public sealed record ScenarioSuite(IReadOnlyList<ScenarioSpec> Train, IReadOnlyList<ScenarioSpec> Holdout);

public sealed record PerturbationSpec(string Id, string Kind, double Multiplier);

public sealed record GateRuleSpec(
    string Id,
    GateCategory Category,
    string Metric,
    IReadOnlyList<ScenarioProtocol> Protocols,
    double? Min,
    double? Max,
    double? BaselineMaxRegressionFraction,
    double? BaselineMinRetentionFraction)
{
    /// <summary>
    /// Optional narrow exceptions for one declared train condition: a scenario under one named plant
    /// perturbation corner. The override replaces every limit declared by the base rule for exactly
    /// that (scenario, perturbation) pair; all other nominal and corner conditions keep the base limits.
    /// </summary>
    public IReadOnlyList<GateCornerOverride> CornerOverrides { get; init; } = Array.Empty<GateCornerOverride>();
}

/// <summary>Condition-scoped limit replacement for one train scenario under one perturbation corner.</summary>
public sealed record GateCornerOverride(
    string ScenarioId,
    string PerturbationId,
    double? Min,
    double? Max,
    double? BaselineMaxRegressionFraction,
    double? BaselineMinRetentionFraction);

public sealed record GateSpec(IReadOnlyList<GateRuleSpec> Rules);

public sealed record CostTermSpec(
    string Metric,
    IReadOnlyList<ScenarioProtocol> Protocols,
    double Weight,
    double Target,
    double Scale);

public sealed record SoftCostSpec(IReadOnlyList<CostTermSpec> Terms);

public sealed record EvaluationSpec(double DtS, double LateWindowS, double SettleBandFraction, double ReversalSettleBandG = EvaluationSpec.DefaultReversalSettleBandG)
{
    /// <summary>Default absolute load-factor band (g) used to settle the shaped pitch-reversal step.</summary>
    public const double DefaultReversalSettleBandG = 0.5;
}

public sealed record SearchSpec(
    SearchMethod Method,
    int MaxEvaluations,
    int Restarts,
    double Tolerance,
    ulong Seed,
    int ScreenCandidates,
    int Workers)
{
    /// <summary>
    /// Optional physical parameter maps evaluated as screening trials immediately after the baseline
    /// and before the Halton fill.  Omitted parameters take their authored defaults.
    /// </summary>
    public IReadOnlyList<IReadOnlyDictionary<string, double>> SeedCandidates { get; init; } =
        Array.Empty<IReadOnlyDictionary<string, double>>();
}

public sealed record OutputSpec(string Directory);

public sealed record TuningSpec(
    int SchemaVersion,
    string Profile,
    string SpecPath,
    AircraftSpec Aircraft,
    BaselineSpec Baseline,
    ControllerSpec Controller,
    ScenarioSuite Scenarios,
    IReadOnlyList<PerturbationSpec> Perturbations,
    GateSpec Gates,
    SoftCostSpec SoftCost,
    EvaluationSpec Evaluation,
    SearchSpec Search,
    OutputSpec Output);

internal static class ProtocolNames
{
    public static string ToSpecName(ScenarioProtocol protocol) => protocol switch
    {
        ScenarioProtocol.PitchPull => "pitch_pull",
        ScenarioProtocol.PitchReversal => "pitch_reversal",
        ScenarioProtocol.RollPulse => "roll_pulse",
        ScenarioProtocol.YawDoublet => "yaw_doublet",
        ScenarioProtocol.OppositeStickReversal => "opposite_stick_reversal",
        ScenarioProtocol.LoadedRollingPull => "loaded_rolling_pull",
        _ => throw new ArgumentOutOfRangeException(nameof(protocol)),
    };

}
