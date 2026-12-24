using System;
using System.Collections.Generic;
using System.Globalization;
using System.IO;
using System.Linq;
using System.Text.RegularExpressions;
using AircraftTuner.Adapters;
using AircraftTuner.Engine;
using AircraftTuner.Model;
using AircraftTuner.Profiles;
using AircraftTuner.Spec;
using SimCore;
using Xunit;
using YamlDotNet.RepresentationModel;

namespace AircraftTuner.Tests;

/// <summary>
/// Adapter-level tests for the aerodynamic control-power perturbations (k_deltae, k_deltaa) and for
/// the pitch-authority / load-factor parameter targets added for the supersonic profile. They use the
/// committed Track B2 generated airframe as an ordinary table airframe and compute every baseline
/// identity dynamically, so calibration changes to that asset do not stale these tests.
/// </summary>
public sealed class ControlPowerPerturbationTests
{
    private const string B2AssetRelativePath = "calibration/f16a_supersonic/generated/f16a_supersonic.yaml";

    private static readonly double[] VerificationAlphaDeg = [-5.2, 0.0, 4.8, 14.8, 25.2];
    private static readonly double[] VerificationBetaDeg = [-18.0, -6.0, 0.0, 12.0, 18.0];
    private static readonly double[] VerificationMach = [0.6, 0.9, 1.5, 1.95];
    private static readonly double[] VerificationDeflectionFractions = [0.25, -0.25, 0.5, -0.5, 0.75, -0.75, 1.0, -1.0];
    private static readonly double[] NonTargetDeflectionFractions = [0.5, -0.5, 1.0, -1.0];

    [Fact]
    public void ProfileCatalogAddsSupersonicControlPowerKindsAndKeepsLegacyProfilesUnchanged()
    {
        AircraftProfile f16 = ProfileCatalog.Resolve("f16-test");
        AircraftProfile synthetic = ProfileCatalog.Resolve("synthetic-fbw");
        AircraftProfile supersonic = ProfileCatalog.Resolve("f16a-supersonic");

        // The shipped subsonic fixtures keep exactly the two kinds they were published with.
        Assert.Equal(["actuator_slew_scale", "mass_scale"], f16.SupportedPerturbations.Keys);
        Assert.Equal(["actuator_slew_scale", "mass_scale"], synthetic.SupportedPerturbations.Keys);

        // The fueled supersonic profile supports true aerodynamic control-power scaling plus slew,
        // and deliberately does not support mass_scale (its mass_kg is empty mass).
        Assert.Equal(["actuator_slew_scale", "elevator_control_power_scale", "aileron_control_power_scale"], supersonic.SupportedPerturbations.Keys);
        Assert.False(supersonic.SupportedPerturbations.ContainsKey("mass_scale"));
        Assert.Contains("Generic FBW", supersonic.Description, StringComparison.Ordinal);
        Assert.Contains("9g/-3g", supersonic.Description, StringComparison.Ordinal);
        Assert.Contains("supersonic", supersonic.Description, StringComparison.Ordinal);
        Assert.Contains("fueled", supersonic.Description, StringComparison.Ordinal);

        Assert.Contains("k_deltae", supersonic.SupportedPerturbations["elevator_control_power_scale"], StringComparison.Ordinal);
        Assert.Contains("k_deltaa", supersonic.SupportedPerturbations["aileron_control_power_scale"], StringComparison.Ordinal);

        ProfileCatalog.ValidatePerturbations(supersonic,
        [
            new PerturbationSpec("slew_reduced", "actuator_slew_scale", 0.80),
            new PerturbationSpec("elevator_reduced", "elevator_control_power_scale", 0.80),
            new PerturbationSpec("elevator_increased", "elevator_control_power_scale", 1.20),
            new PerturbationSpec("aileron_reduced", "aileron_control_power_scale", 0.80),
            new PerturbationSpec("aileron_increased", "aileron_control_power_scale", 1.20),
        ]);

        TuningSpecException supersonicMass = Assert.Throws<TuningSpecException>(() =>
            ProfileCatalog.ValidatePerturbations(supersonic, [new PerturbationSpec("mass", "mass_scale", 1.10)]));
        Assert.Contains("does not support perturbation kind 'mass_scale'", supersonicMass.Message, StringComparison.Ordinal);
        Assert.Contains("elevator_control_power_scale", supersonicMass.Message, StringComparison.Ordinal);
        Assert.Contains("aileron_control_power_scale", supersonicMass.Message, StringComparison.Ordinal);

        TuningSpecException legacyElevator = Assert.Throws<TuningSpecException>(() =>
            ProfileCatalog.ValidatePerturbations(f16, [new PerturbationSpec("elevator", "elevator_control_power_scale", 0.80)]));
        Assert.Contains("does not support perturbation kind 'elevator_control_power_scale'", legacyElevator.Message, StringComparison.Ordinal);

        TuningSpecException legacyAileron = Assert.Throws<TuningSpecException>(() =>
            ProfileCatalog.ValidatePerturbations(synthetic, [new PerturbationSpec("aileron", "aileron_control_power_scale", 0.80)]));
        Assert.Contains("does not support perturbation kind 'aileron_control_power_scale'", legacyAileron.Message, StringComparison.Ordinal);

        TuningSpecException unknown = Assert.Throws<TuningSpecException>(() => ProfileCatalog.Resolve("missing-profile"));
        Assert.Contains("unknown profile", unknown.Message, StringComparison.Ordinal);
        Assert.Contains("f16a-supersonic", unknown.Message, StringComparison.Ordinal);
    }

    [Theory]
    [InlineData(0.80)]
    [InlineData(1.20)]
    public void ElevatorControlPowerScalesOnlyElevatorIncrementsAndKeepsNonzeroZeroSliceInvariant(double k)
    {
        using Fixture fixture = LoadB2Fixture();
        TuningSpec spec = fixture.Spec;
        BaselineAssets baseline = fixture.Baseline;
        var adapter = new GenericFbwAdapter();
        double[] defaultUnit = GenericFbwAdapter.ComputeDefaultUnit(spec, baseline);
        var perturbation = new PerturbationSpec("elevator_power", GenericFbwAdapter.ElevatorControlPowerKind, k);
        CandidateAsset candidate = adapter.Build(spec, baseline, defaultUnit, perturbation);

        AirframeDefinition baselineDefinition = baseline.Definition;
        AirframeDefinition candidateDefinition = candidate.Definition;
        AerodynamicTables baselineAero = baselineDefinition.Aerodynamics!;
        AerodynamicTables candidateAero = candidateDefinition.Aerodynamics!;
        ControlSystem baselineLaw = baselineDefinition.Control!;
        ControlSystem candidateLaw = candidateDefinition.Control!;

        Assert.True(candidate.IsDefaultControl);
        Assert.True(baselineDefinition.HasMachCorrections);
        Assert.True(candidateDefinition.HasMachCorrections);
        Assert.NotNull(candidateDefinition.MachCorrections);
        Assert.Equal(baselineDefinition.Fuel is not null, candidateDefinition.Fuel is not null);
        Assert.True(candidateDefinition.Fuel is not null);

        // Control power is purely aerodynamic: slew and damping are untouched by the perturbation.
        Assert.Equal(baselineLaw.SlewRadPerS.X, candidateLaw.SlewRadPerS.X);
        Assert.Equal(baselineLaw.SlewRadPerS.Y, candidateLaw.SlewRadPerS.Y);
        Assert.Equal(baselineLaw.SlewRadPerS.Z, candidateLaw.SlewRadPerS.Z);
        Assert.Equal(baselineLaw.DampingS.X, candidateLaw.DampingS.X);
        Assert.Equal(baselineLaw.DampingS.Y, candidateLaw.DampingS.Y);
        Assert.Equal(baselineLaw.DampingS.Z, candidateLaw.DampingS.Z);
        Assert.Equal(baselineDefinition.MassKg, candidateDefinition.MassKg);

        // The zero is a knot for the elevator-axis terms in this airframe, so the rewrite is in place
        // and does not change the number of aerodynamic terms.
        Assert.Equal(AerodynamicTermCount(baseline.RawAirframeYaml), AerodynamicTermCount(candidate.YamlText));
        Assert.NotEqual(baseline.RawAirframeYaml, candidate.YamlText);

        AssertControlPowerAero(elevator: true, k, baselineAero, candidateAero);

        // Explicit nonzero zero-elevator slice: at alpha = beta = 0 the authored Cx and Cm slices are
        // nonzero and must be bit-identical in the candidate, while the deflected increments scale by k.
        AeroInputs zeroInputs = AeroInputsAt(0.0, 0.0, 0.0, 0.0, 0.0, 0.9);
        AeroCoefficients baselineZero = baselineAero.Evaluate(zeroInputs);
        AeroCoefficients candidateZero = candidateAero.Evaluate(zeroInputs);
        Assert.NotEqual(0.0, baselineZero.Cx);
        Assert.NotEqual(0.0, baselineZero.Cm);
        Assert.Equal(baselineZero.Cx, candidateZero.Cx);
        Assert.Equal(baselineZero.Cm, candidateZero.Cm);
        Assert.Equal(baselineZero.Cy, candidateZero.Cy);
        Assert.Equal(baselineZero.Cz, candidateZero.Cz);
        Assert.Equal(baselineZero.Cl, candidateZero.Cl);
        Assert.Equal(baselineZero.Cn, candidateZero.Cn);

        double pitchLimit = baselineAero.Limits.PitchRad;
        AeroInputs deflectedInputs = AeroInputsAt(0.0, 0.0, 0.5 * pitchLimit, 0.0, 0.0, 0.9);
        AeroCoefficients baselineDeflected = baselineAero.Evaluate(deflectedInputs);
        AeroCoefficients candidateDeflected = candidateAero.Evaluate(deflectedInputs);
        double baselineCxIncrement = baselineDeflected.Cx - baselineZero.Cx;
        double baselineCzIncrement = baselineDeflected.Cz - baselineZero.Cz;
        double baselineCmIncrement = baselineDeflected.Cm - baselineZero.Cm;
        Assert.NotEqual(0.0, baselineCxIncrement);
        Assert.NotEqual(0.0, baselineCzIncrement);
        Assert.NotEqual(0.0, baselineCmIncrement);
        AssertScaledIncrement("Cx", baselineCxIncrement, candidateDeflected.Cx - candidateZero.Cx, k, 1e-11, "elevator spot Cx increment");
        AssertScaledIncrement("Cz", baselineCzIncrement, candidateDeflected.Cz - candidateZero.Cz, k, 1e-11, "elevator spot Cz increment");
        AssertScaledIncrement("Cm", baselineCmIncrement, candidateDeflected.Cm - candidateZero.Cm, k, 1e-11, "elevator spot Cm increment");
        // Elevator has no side-force, roll or yaw control-power terms in this airframe.
        Assert.Equal(0.0, baselineDeflected.Cy - baselineZero.Cy);
        Assert.Equal(0.0, baselineDeflected.Cl - baselineZero.Cl);
        Assert.Equal(0.0, baselineDeflected.Cn - baselineZero.Cn);
        Assert.Equal(0.0, candidateDeflected.Cy - candidateZero.Cy);
        Assert.Equal(0.0, candidateDeflected.Cl - candidateZero.Cl);
        Assert.Equal(0.0, candidateDeflected.Cn - candidateZero.Cn);
    }

    [Theory]
    [InlineData(0.80)]
    [InlineData(1.20)]
    public void AileronControlPowerScalesOnlyAileronIncrementsAndLeavesAllZeroAileronCoefficientsInvariant(double k)
    {
        using Fixture fixture = LoadB2Fixture();
        TuningSpec spec = fixture.Spec;
        BaselineAssets baseline = fixture.Baseline;
        var adapter = new GenericFbwAdapter();
        double[] defaultUnit = GenericFbwAdapter.ComputeDefaultUnit(spec, baseline);
        var perturbation = new PerturbationSpec("aileron_power", GenericFbwAdapter.AileronControlPowerKind, k);
        CandidateAsset candidate = adapter.Build(spec, baseline, defaultUnit, perturbation);

        AirframeDefinition baselineDefinition = baseline.Definition;
        AirframeDefinition candidateDefinition = candidate.Definition;
        AerodynamicTables baselineAero = baselineDefinition.Aerodynamics!;
        AerodynamicTables candidateAero = candidateDefinition.Aerodynamics!;
        ControlSystem baselineLaw = baselineDefinition.Control!;
        ControlSystem candidateLaw = candidateDefinition.Control!;

        Assert.True(candidate.IsDefaultControl);
        Assert.True(baselineDefinition.HasMachCorrections);
        Assert.True(candidateDefinition.HasMachCorrections);
        Assert.NotNull(candidateDefinition.MachCorrections);
        Assert.True(candidateDefinition.Fuel is not null);
        Assert.Equal(baselineDefinition.MassKg, candidateDefinition.MassKg);
        Assert.Equal(baselineLaw.SlewRadPerS.X, candidateLaw.SlewRadPerS.X);
        Assert.Equal(baselineLaw.SlewRadPerS.Y, candidateLaw.SlewRadPerS.Y);
        Assert.Equal(baselineLaw.SlewRadPerS.Z, candidateLaw.SlewRadPerS.Z);
        Assert.Equal(baselineLaw.DampingS.X, candidateLaw.DampingS.X);
        Assert.Equal(baselineLaw.DampingS.Y, candidateLaw.DampingS.Y);
        Assert.Equal(baselineLaw.DampingS.Z, candidateLaw.DampingS.Z);

        // The aileron-axis terms have a zero zero-control slice (pure or symmetric cross-axis
        // tables), so the rewrite scales values in place and does not add terms.
        Assert.Equal(AerodynamicTermCount(baseline.RawAirframeYaml), AerodynamicTermCount(candidate.YamlText));
        Assert.NotEqual(baseline.RawAirframeYaml, candidate.YamlText);

        AssertControlPowerAero(elevator: false, k, baselineAero, candidateAero);

        // Cross-axis terms with beta: every coefficient is invariant at aileron = 0.
        AeroInputs zeroInputs = AeroInputsAt(0.0, 5.0, 0.0, 0.0, 0.0, 0.9);
        AeroCoefficients baselineZero = baselineAero.Evaluate(zeroInputs);
        AeroCoefficients candidateZero = candidateAero.Evaluate(zeroInputs);
        // Scaled symmetric aileron values can differ from the baseline zero-control sum by a last-bit
        // rounding residue, so the invariance check here is the same tolerance-based one as in VerifyMapping.
        AssertNearlyEqual("zero-aileron Cx", baselineZero.Cx, candidateZero.Cx);
        AssertNearlyEqual("zero-aileron Cy", baselineZero.Cy, candidateZero.Cy);
        AssertNearlyEqual("zero-aileron Cz", baselineZero.Cz, candidateZero.Cz);
        AssertNearlyEqual("zero-aileron Cl", baselineZero.Cl, candidateZero.Cl);
        AssertNearlyEqual("zero-aileron Cm", baselineZero.Cm, candidateZero.Cm);
        AssertNearlyEqual("zero-aileron Cn", baselineZero.Cn, candidateZero.Cn);

        double rollLimit = baselineAero.Limits.RollRad;
        AeroInputs deflectedInputs = AeroInputsAt(0.0, 5.0, 0.0, 0.25 * rollLimit, 0.0, 0.9);
        AeroCoefficients baselineDeflected = baselineAero.Evaluate(deflectedInputs);
        AeroCoefficients candidateDeflected = candidateAero.Evaluate(deflectedInputs);
        double baselineCyIncrement = baselineDeflected.Cy - baselineZero.Cy;
        double baselineClIncrement = baselineDeflected.Cl - baselineZero.Cl;
        double baselineCnIncrement = baselineDeflected.Cn - baselineZero.Cn;
        Assert.NotEqual(0.0, baselineCyIncrement);
        Assert.NotEqual(0.0, baselineClIncrement);
        Assert.NotEqual(0.0, baselineCnIncrement);
        AssertScaledIncrement("Cy", baselineCyIncrement, candidateDeflected.Cy - candidateZero.Cy, k, 1e-11, "aileron spot Cy increment");
        AssertScaledIncrement("Cl", baselineClIncrement, candidateDeflected.Cl - candidateZero.Cl, k, 1e-11, "aileron spot Cl increment");
        AssertScaledIncrement("Cn", baselineCnIncrement, candidateDeflected.Cn - candidateZero.Cn, k, 1e-11, "aileron spot Cn increment");
        // Aileron has no longitudinal control-power terms in this airframe.
        Assert.Equal(0.0, baselineDeflected.Cx - baselineZero.Cx);
        Assert.Equal(0.0, baselineDeflected.Cz - baselineZero.Cz);
        Assert.Equal(0.0, baselineDeflected.Cm - baselineZero.Cm);
        Assert.Equal(0.0, candidateDeflected.Cx - candidateZero.Cx);
        Assert.Equal(0.0, candidateDeflected.Cz - candidateZero.Cz);
        Assert.Equal(0.0, candidateDeflected.Cm - candidateZero.Cm);
    }

    [Fact]
    public void ActuatorSlewPerturbationLeavesAerodynamicsUnchanged()
    {
        using Fixture fixture = LoadB2Fixture();
        TuningSpec spec = fixture.Spec;
        BaselineAssets baseline = fixture.Baseline;
        var adapter = new GenericFbwAdapter();
        double[] defaultUnit = GenericFbwAdapter.ComputeDefaultUnit(spec, baseline);
        var perturbation = new PerturbationSpec("slew_80", "actuator_slew_scale", 0.80);
        CandidateAsset candidate = adapter.Build(spec, baseline, defaultUnit, perturbation);

        AirframeDefinition baselineDefinition = baseline.Definition;
        AirframeDefinition candidateDefinition = candidate.Definition;
        ControlSystem baselineLaw = baselineDefinition.Control!;
        ControlSystem candidateLaw = candidateDefinition.Control!;
        Assert.True(candidate.IsDefaultControl);
        Assert.Equal(baselineLaw.SlewRadPerS.X * 0.80, candidateLaw.SlewRadPerS.X, 12);
        Assert.Equal(baselineLaw.SlewRadPerS.Y * 0.80, candidateLaw.SlewRadPerS.Y, 12);
        Assert.Equal(baselineLaw.SlewRadPerS.Z * 0.80, candidateLaw.SlewRadPerS.Z, 12);
        Assert.Equal(baselineLaw.DampingS.X, candidateLaw.DampingS.X);
        Assert.Equal(baselineLaw.DampingS.Y, candidateLaw.DampingS.Y);
        Assert.Equal(baselineLaw.DampingS.Z, candidateLaw.DampingS.Z);
        Assert.True(candidateDefinition.HasMachCorrections);
        Assert.NotNull(candidateDefinition.MachCorrections);
        Assert.Equal(AerodynamicTermCount(baseline.RawAirframeYaml), AerodynamicTermCount(candidate.YamlText));

        AssertAerodynamicsUnchanged(baselineDefinition.Aerodynamics!, candidateDefinition.Aerodynamics!, 1e-12);
    }

    [Theory]
    [InlineData("elevator_control_power_scale")]
    [InlineData("aileron_control_power_scale")]
    public void UnitControlPowerMultiplierReproducesBaselineAerodynamics(string kind)
    {
        using Fixture fixture = LoadB2Fixture();
        TuningSpec spec = fixture.Spec;
        BaselineAssets baseline = fixture.Baseline;
        var adapter = new GenericFbwAdapter();
        double[] defaultUnit = GenericFbwAdapter.ComputeDefaultUnit(spec, baseline);
        var perturbation = new PerturbationSpec("unit_power", kind, 1.0);
        CandidateAsset candidate = adapter.Build(spec, baseline, defaultUnit, perturbation);

        AirframeDefinition baselineDefinition = baseline.Definition;
        AirframeDefinition candidateDefinition = candidate.Definition;
        AerodynamicTables baselineAero = baselineDefinition.Aerodynamics!;
        AerodynamicTables candidateAero = candidateDefinition.Aerodynamics!;
        ControlSystem baselineLaw = baselineDefinition.Control!;
        ControlSystem candidateLaw = candidateDefinition.Control!;
        Assert.True(candidate.IsDefaultControl);
        Assert.True(candidateDefinition.HasMachCorrections);
        Assert.Equal(baselineLaw.SlewRadPerS.X, candidateLaw.SlewRadPerS.X);
        Assert.Equal(baselineLaw.SlewRadPerS.Y, candidateLaw.SlewRadPerS.Y);
        Assert.Equal(baselineLaw.SlewRadPerS.Z, candidateLaw.SlewRadPerS.Z);
        Assert.Equal(baselineLaw.DampingS.X, candidateLaw.DampingS.X);
        Assert.Equal(baselineLaw.DampingS.Y, candidateLaw.DampingS.Y);
        Assert.Equal(baselineLaw.DampingS.Z, candidateLaw.DampingS.Z);
        Assert.Equal(AerodynamicTermCount(baseline.RawAirframeYaml), AerodynamicTermCount(candidate.YamlText));

        double pitchLimit = baselineAero.Limits.PitchRad;
        double rollLimit = baselineAero.Limits.RollRad;
        double yawLimit = baselineAero.Limits.YawRad;
        foreach (double alphaDeg in VerificationAlphaDeg)
        {
            foreach (double betaDeg in VerificationBetaDeg)
            {
                foreach (double mach in VerificationMach)
                {
                    foreach (double fraction in new[] { 0.0, 0.25, -0.25, 0.5, -0.5, 0.75, -0.75, 1.0, -1.0 })
                    {
                        AeroInputs inputs = kind == GenericFbwAdapter.ElevatorControlPowerKind
                            ? AeroInputsAt(alphaDeg, betaDeg, fraction * pitchLimit, 0.0, 0.0, mach)
                            : AeroInputsAt(alphaDeg, betaDeg, 0.0, fraction * rollLimit, 0.0, mach);
                        AssertCoefficientsEqual(
                            baselineAero.Evaluate(inputs),
                            candidateAero.Evaluate(inputs),
                            1e-12,
                            $"unit {kind} alpha_deg={alphaDeg:R} beta_deg={betaDeg:R} mach={mach:R} fraction={fraction:R}");
                    }
                }
            }
        }
    }

    [Theory]
    [InlineData(0.80)]
    [InlineData(1.20)]
    public void ZeroNotAKnotFallbackEmitsBaseAndIncrementTermsAndPreservesBehaviour(double k)
    {
        // Replace the pure elevator cz term (elevator knots [-24, -12, 0, 12, 24]) by a two-knot table
        // [-24, 24] with a nonzero interpolated zero-control slice T0 = 0.5 * (-0.10) + 0.5 * 0.20 = 0.05.
        const string replacement = """
            - coefficient: cz
              axes: [ { variable: elevator, breakpoints_deg: [-24, 24] } ]
              values: [-0.10, 0.20]
            """;
        using Fixture fixture = LoadB2Fixture(transform: yaml => ReplaceCzElevatorTerm(yaml, replacement));
        TuningSpec spec = fixture.Spec;
        BaselineAssets baseline = fixture.Baseline;
        AirframeDefinition baselineDefinition = baseline.Definition;
        AerodynamicTables baselineAero = baselineDefinition.Aerodynamics!;
        int baselineTerms = AerodynamicTermCount(baseline.RawAirframeYaml);

        var adapter = new GenericFbwAdapter();
        double[] defaultUnit = GenericFbwAdapter.ComputeDefaultUnit(spec, baseline);
        CandidateAsset candidate = adapter.Build(spec, baseline, defaultUnit, new PerturbationSpec("elevator_power", GenericFbwAdapter.ElevatorControlPowerKind, k));
        AirframeDefinition candidateDefinition = candidate.Definition;
        AerodynamicTables candidateAero = candidateDefinition.Aerodynamics!;
        Assert.True(candidate.IsDefaultControl);
        Assert.True(candidateDefinition.HasMachCorrections);
        Assert.NotNull(candidateDefinition.MachCorrections);
        Assert.Equal(baselineDefinition.Control!.SlewRadPerS.X, candidateDefinition.Control!.SlewRadPerS.X);
        Assert.Equal(baselineDefinition.Control!.DampingS.X, candidateDefinition.Control!.DampingS.X);

        // One split term becomes two: a constant base term holding T0 and the original elevator-axis
        // term rewritten as the pure increment k * (T - T0).
        Assert.Equal(baselineTerms + 1, AerodynamicTermCount(candidate.YamlText));
        List<YamlMappingNode> candidateCzTerms = TermsByCoefficient(candidate.YamlText, "cz");
        YamlMappingNode? constantBase = candidateCzTerms.SingleOrDefault(term => TermAxisVariables(term).Count == 0 && FindChild(term, "rate") is null && TermValues(term).Length == 1 && Math.Abs(TermValues(term)[0] - 0.05) <= 1e-12);
        YamlMappingNode? incrementTerm = candidateCzTerms.SingleOrDefault(term => TermAxisVariables(term) is [var variable] && variable == "elevator" && FindChild(term, "rate") is null && TermValues(term).Length == 2);
        Assert.NotNull(constantBase);
        Assert.NotNull(incrementTerm);
        double[] incrementValues = TermValues(incrementTerm!);
        AssertNearlyEqual("fallback increment at elevator -24 deg", k * (-0.10 - 0.05), incrementValues[0], 1e-12);
        AssertNearlyEqual("fallback increment at elevator +24 deg", k * (0.20 - 0.05), incrementValues[1], 1e-12);
        // The base term is a constant: no axes key at all.
        Assert.Null(FindChild(constantBase!, "axes"));

        double pitchLimit = baselineAero.Limits.PitchRad;
        foreach (double alphaDeg in VerificationAlphaDeg)
        {
            foreach (double betaDeg in VerificationBetaDeg)
            {
                foreach (double mach in VerificationMach)
                {
                    string where = $"alpha_deg={alphaDeg:R} beta_deg={betaDeg:R} mach={mach:R}";
                    AeroInputs zeroInputs = AeroInputsAt(alphaDeg, betaDeg, 0.0, 0.0, 0.0, mach);
                    AeroCoefficients baselineZero = baselineAero.Evaluate(zeroInputs);
                    AeroCoefficients candidateZero = candidateAero.Evaluate(zeroInputs);
                    AssertCoefficientsEqual(baselineZero, candidateZero, 1e-12, $"fallback zero-elevator {where}");
                    foreach (double fraction in new[] { 0.25, -0.25, 0.5, -0.5, 0.75, -0.75, 1.0, -1.0 })
                    {
                        AeroInputs deflectedInputs = AeroInputsAt(alphaDeg, betaDeg, fraction * pitchLimit, 0.0, 0.0, mach);
                        AeroCoefficients baselineDeflected = baselineAero.Evaluate(deflectedInputs);
                        AeroCoefficients candidateDeflected = candidateAero.Evaluate(deflectedInputs);
                        string context = $"fallback elevator {fraction:R} x limit {where}";
                        AssertScaledIncrement("Cx", baselineDeflected.Cx - baselineZero.Cx, candidateDeflected.Cx - candidateZero.Cx, k, 1e-11, context);
                        AssertScaledIncrement("Cy", baselineDeflected.Cy - baselineZero.Cy, candidateDeflected.Cy - candidateZero.Cy, k, 1e-11, context);
                        AssertScaledIncrement("Cz", baselineDeflected.Cz - baselineZero.Cz, candidateDeflected.Cz - candidateZero.Cz, k, 1e-11, context);
                        AssertScaledIncrement("Cl", baselineDeflected.Cl - baselineZero.Cl, candidateDeflected.Cl - candidateZero.Cl, k, 1e-11, context);
                        AssertScaledIncrement("Cm", baselineDeflected.Cm - baselineZero.Cm, candidateDeflected.Cm - candidateZero.Cm, k, 1e-11, context);
                        AssertScaledIncrement("Cn", baselineDeflected.Cn - baselineZero.Cn, candidateDeflected.Cn - candidateZero.Cn, k, 1e-11, context);
                    }
                }
            }
        }

        // Concrete endpoint: at elevator = +24 deg the replaced contribution is 0.20, its zero slice
        // is 0.05 and the candidate contribution is 0.05 + k * 0.15, so the increment scales by k.
        AeroInputs zeroEndpoint = AeroInputsAt(0.0, 0.0, 0.0, 0.0, 0.0, 0.9);
        AeroInputs plusEndpoint = AeroInputsAt(0.0, 0.0, pitchLimit, 0.0, 0.0, 0.9);
        AeroCoefficients baselineZeroEndpoint = baselineAero.Evaluate(zeroEndpoint);
        AeroCoefficients candidateZeroEndpoint = candidateAero.Evaluate(zeroEndpoint);
        AeroCoefficients baselinePlusEndpoint = baselineAero.Evaluate(plusEndpoint);
        AeroCoefficients candidatePlusEndpoint = candidateAero.Evaluate(plusEndpoint);
        Assert.Equal(baselineZeroEndpoint.Cz, candidateZeroEndpoint.Cz);
        AssertScaledIncrement("Cz", baselinePlusEndpoint.Cz - baselineZeroEndpoint.Cz, candidatePlusEndpoint.Cz - candidateZeroEndpoint.Cz, k, 1e-11, "fallback +24 deg Cz endpoint");
        AssertNearlyEqual("baseline cz endpoint increment", 0.15, baselinePlusEndpoint.Cz - baselineZeroEndpoint.Cz, 1e-12);
    }

    [Fact]
    public void ZeroNotAKnotFallbackWithNonLastControlAxisEmitsMultiAxisBaseAndIncrementTerms()
    {
        // Replace the pure elevator cz term by an elevator x alpha table whose control axis is not the
        // last axis and where zero is not an elevator knot. Rows are elevator = -24 deg and +24 deg;
        // alpha varies fastest over [-10, 0, 10] deg. The interpolated zero-elevator slice per alpha is
        // T0 = 0.5 * (row(-24) + row(+24)) = [-0.05, 0.05, 0.15], all nonzero.
        const string replacement = """
            - coefficient: cz
              axes:
                - { variable: elevator, breakpoints_deg: [-24, 24] }
                - { variable: alpha, breakpoints_deg: [-10, 0, 10] }
              values: [-0.20, -0.10, 0.00, 0.10, 0.20, 0.30]
            """;
        using Fixture fixture = LoadB2Fixture(transform: yaml => ReplaceCzElevatorTerm(yaml, replacement));
        TuningSpec spec = fixture.Spec;
        BaselineAssets baseline = fixture.Baseline;
        AirframeDefinition baselineDefinition = baseline.Definition;
        AerodynamicTables baselineAero = baselineDefinition.Aerodynamics!;
        int baselineTerms = AerodynamicTermCount(baseline.RawAirframeYaml);
        double pitchLimit = baselineAero.Limits.PitchRad;

        var adapter = new GenericFbwAdapter();
        double[] defaultUnit = GenericFbwAdapter.ComputeDefaultUnit(spec, baseline);
        foreach (double k in new[] { 0.80, 1.20 })
        {
            CandidateAsset candidate = adapter.Build(spec, baseline, defaultUnit, new PerturbationSpec("elevator_power", GenericFbwAdapter.ElevatorControlPowerKind, k));
            AerodynamicTables candidateAero = candidate.Definition.Aerodynamics!;
            Assert.True(candidate.IsDefaultControl);
            Assert.True(candidate.Definition.HasMachCorrections);
            Assert.Equal(baselineTerms + 1, AerodynamicTermCount(candidate.YamlText));

            List<YamlMappingNode> candidateCzTerms = TermsByCoefficient(candidate.YamlText, "cz")
                .Where(term => FindChild(term, "rate") is null)
                .ToList();
            YamlMappingNode baseTerm = candidateCzTerms.Single(term => TermAxisVariables(term) is ["alpha"]);
            YamlMappingNode incrementTerm = candidateCzTerms.Single(term => TermAxisVariables(term) is ["elevator", "alpha"]);
            double[] baseValues = TermValues(baseTerm);
            Assert.Equal(3, baseValues.Length);
            AssertNearlyEqual("multi-axis fallback base value at alpha -10 deg", -0.05, baseValues[0]);
            AssertNearlyEqual("multi-axis fallback base value at alpha 0 deg", 0.05, baseValues[1]);
            AssertNearlyEqual("multi-axis fallback base value at alpha 10 deg", 0.15, baseValues[2]);
            double[] incrementValues = TermValues(incrementTerm);
            Assert.Equal(6, incrementValues.Length);
            for (int index = 0; index < 3; index++)
            {
                AssertNearlyEqual($"multi-axis fallback increment at elevator -24 deg alpha index {index}", k * -0.15, incrementValues[index]);
                AssertNearlyEqual($"multi-axis fallback increment at elevator +24 deg alpha index {index}", k * 0.15, incrementValues[index + 3]);
            }

            foreach (double alphaDeg in VerificationAlphaDeg)
            {
                foreach (double betaDeg in VerificationBetaDeg)
                {
                    foreach (double mach in VerificationMach)
                    {
                        string where = $"alpha_deg={alphaDeg.ToString("R", CultureInfo.InvariantCulture)} beta_deg={betaDeg.ToString("R", CultureInfo.InvariantCulture)} mach={mach.ToString("R", CultureInfo.InvariantCulture)} k={k.ToString("R", CultureInfo.InvariantCulture)}";
                        AeroInputs zeroInputs = AeroInputsAt(alphaDeg, betaDeg, 0.0, 0.0, 0.0, mach);
                        AeroCoefficients baselineZero = baselineAero.Evaluate(zeroInputs);
                        AeroCoefficients candidateZero = candidateAero.Evaluate(zeroInputs);
                        AssertCoefficientsEqual(baselineZero, candidateZero, 1e-12, $"multi-axis fallback zero-elevator {where}");
                        foreach (double fraction in new[] { 0.25, -0.25, 0.5, -0.5, 0.75, -0.75, 1.0, -1.0 })
                        {
                            AeroInputs deflectedInputs = AeroInputsAt(alphaDeg, betaDeg, fraction * pitchLimit, 0.0, 0.0, mach);
                            AeroCoefficients baselineDeflected = baselineAero.Evaluate(deflectedInputs);
                            AeroCoefficients candidateDeflected = candidateAero.Evaluate(deflectedInputs);
                            string context = $"multi-axis fallback elevator {fraction.ToString("R", CultureInfo.InvariantCulture)} x limit {where}";
                            AssertScaledIncrement("Cx", baselineDeflected.Cx - baselineZero.Cx, candidateDeflected.Cx - candidateZero.Cx, k, 1e-11, context);
                            AssertScaledIncrement("Cy", baselineDeflected.Cy - baselineZero.Cy, candidateDeflected.Cy - candidateZero.Cy, k, 1e-11, context);
                            AssertScaledIncrement("Cz", baselineDeflected.Cz - baselineZero.Cz, candidateDeflected.Cz - candidateZero.Cz, k, 1e-11, context);
                            AssertScaledIncrement("Cl", baselineDeflected.Cl - baselineZero.Cl, candidateDeflected.Cl - candidateZero.Cl, k, 1e-11, context);
                            AssertScaledIncrement("Cm", baselineDeflected.Cm - baselineZero.Cm, candidateDeflected.Cm - candidateZero.Cm, k, 1e-11, context);
                            AssertScaledIncrement("Cn", baselineDeflected.Cn - baselineZero.Cn, candidateDeflected.Cn - candidateZero.Cn, k, 1e-11, context);
                        }
                    }
                }
            }

            // Concrete endpoint at alpha = 0: T0 = 0.05; at +24 deg the replaced contribution is 0.20,
            // so the increment 0.15 must scale by k through both the base and increment terms.
            AeroInputs zeroInputsAtAlpha0 = AeroInputsAt(0.0, 0.0, 0.0, 0.0, 0.0, 0.9);
            AeroInputs plusInputsAtAlpha0 = AeroInputsAt(0.0, 0.0, pitchLimit, 0.0, 0.0, 0.9);
            AeroCoefficients baselineZeroAtAlpha0 = baselineAero.Evaluate(zeroInputsAtAlpha0);
            AeroCoefficients candidateZeroAtAlpha0 = candidateAero.Evaluate(zeroInputsAtAlpha0);
            AeroCoefficients baselinePlusAtAlpha0 = baselineAero.Evaluate(plusInputsAtAlpha0);
            AeroCoefficients candidatePlusAtAlpha0 = candidateAero.Evaluate(plusInputsAtAlpha0);
            AssertCoefficientsEqual(baselineZeroAtAlpha0, candidateZeroAtAlpha0, 1e-12, "multi-axis fallback zero-elevator endpoint");
            Assert.NotEqual(0.0, baselinePlusAtAlpha0.Cz - baselineZeroAtAlpha0.Cz);
            AssertScaledIncrement("Cz", baselinePlusAtAlpha0.Cz - baselineZeroAtAlpha0.Cz, candidatePlusAtAlpha0.Cz - candidateZeroAtAlpha0.Cz, k, 1e-11, "multi-axis fallback +24 deg Cz endpoint");
        }
    }

    [Fact]
    public void TermsWithMultipleControlAxesAreRejectedWithActionableError()
    {
        const string replacement = """
            - coefficient: cz
              axes:
                - { variable: elevator, breakpoints_deg: [-24, 24] }
                - { variable: aileron, breakpoints_deg: [-20, 20] }
              values: [-0.10, -0.05, 0.10, 0.15]
            """;
        using Fixture fixture = LoadB2Fixture(transform: yaml => ReplaceCzElevatorTerm(yaml, replacement));
        TuningSpec spec = fixture.Spec;
        BaselineAssets baseline = fixture.Baseline;
        Assert.NotNull(baseline.Definition.Aerodynamics);
        var adapter = new GenericFbwAdapter();
        double[] defaultUnit = GenericFbwAdapter.ComputeDefaultUnit(spec, baseline);
        foreach (string kind in new[] { GenericFbwAdapter.ElevatorControlPowerKind, GenericFbwAdapter.AileronControlPowerKind })
        {
            CandidateBuildException error = Assert.Throws<CandidateBuildException>(() =>
                adapter.Build(spec, baseline, defaultUnit, new PerturbationSpec("multi_control", kind, 0.80)));
            Assert.Contains("2 control axes", error.Message, StringComparison.Ordinal);
            Assert.Contains("elevator", error.Message, StringComparison.Ordinal);
            Assert.Contains("aileron", error.Message, StringComparison.Ordinal);
            Assert.Contains("cz", error.Message, StringComparison.Ordinal);
            Assert.Contains(kind, error.Message, StringComparison.Ordinal);
            Assert.Contains("at most one control axis", error.Message, StringComparison.Ordinal);

            // Unit multiplier k=1.0 must still validate and reject multi-control-axis tables.
            CandidateBuildException unitError = Assert.Throws<CandidateBuildException>(() =>
                adapter.Build(spec, baseline, defaultUnit, new PerturbationSpec("multi_control_unit", kind, 1.0)));
            Assert.Contains("2 control axes", unitError.Message, StringComparison.Ordinal);
        }

        // Non-target multi-control pairs (aileron+rudder under elevator scaling, elevator+rudder under aileron scaling) are also rejected.
        const string lateralPair = """
            - coefficient: cz
              axes:
                - { variable: aileron, breakpoints_deg: [-20, 20] }
                - { variable: rudder, breakpoints_deg: [-30, 30] }
              values: [-0.05, 0.00, 0.00, 0.05]
            """;
        using Fixture lateralFixture = LoadB2Fixture(transform: yaml => ReplaceCzElevatorTerm(yaml, lateralPair));
        CandidateBuildException lateralError = Assert.Throws<CandidateBuildException>(() =>
            adapter.Build(lateralFixture.Spec, lateralFixture.Baseline, GenericFbwAdapter.ComputeDefaultUnit(lateralFixture.Spec, lateralFixture.Baseline),
                new PerturbationSpec("lateral_pair", GenericFbwAdapter.ElevatorControlPowerKind, 0.80)));
        Assert.Contains("2 control axes", lateralError.Message, StringComparison.Ordinal);
        Assert.Contains("aileron", lateralError.Message, StringComparison.Ordinal);
        Assert.Contains("rudder", lateralError.Message, StringComparison.Ordinal);
    }

    [Theory]
    [InlineData(0.80)]
    [InlineData(1.20)]
    public void RateCoupledControlTermScalesWithNonzeroBodyRatesAndPreservesRateOnlyTerms(double k)
    {
        const string rateCoupledTerm = """
            - coefficient: cz
              rate: pitch
              axes:
                - { variable: elevator, breakpoints_deg: [-24, 0, 24] }
              values: [-0.12, 0.04, 0.20]
            """;
        using Fixture fixture = LoadB2Fixture(transform: yaml => ReplaceCzElevatorTerm(yaml, rateCoupledTerm));
        var adapter = new GenericFbwAdapter();
        double[] defaultUnit = GenericFbwAdapter.ComputeDefaultUnit(fixture.Spec, fixture.Baseline);
        CandidateAsset candidate = adapter.Build(fixture.Spec, fixture.Baseline, defaultUnit,
            new PerturbationSpec("elevator_power_rate", GenericFbwAdapter.ElevatorControlPowerKind, k));

        AerodynamicTables baselineAero = fixture.Baseline.Definition.Aerodynamics!;
        AerodynamicTables candidateAero = candidate.Definition.Aerodynamics!;
        AssertControlPowerAero(elevator: true, k, baselineAero, candidateAero);

        double pitchLimit = baselineAero.Limits.PitchRad;
        AeroInputs zeroDeflectionWithRate = AeroInputsAt(5.0, 0.0, 0.0, 0.0, 0.0, 0.9, rollRateHat: 0.08, pitchRateHat: -0.05, yawRateHat: 0.04);
        AeroInputs deflectedWithRate = AeroInputsAt(5.0, 0.0, 0.5 * pitchLimit, 0.0, 0.0, 0.9, rollRateHat: 0.08, pitchRateHat: -0.05, yawRateHat: 0.04);
        AeroCoefficients baseZero = baselineAero.Evaluate(zeroDeflectionWithRate);
        AeroCoefficients candZero = candidateAero.Evaluate(zeroDeflectionWithRate);
        AeroCoefficients baseDefl = baselineAero.Evaluate(deflectedWithRate);
        AeroCoefficients candDefl = candidateAero.Evaluate(deflectedWithRate);
        AssertScaledIncrement("Cz", baseDefl.Cz - baseZero.Cz, candDefl.Cz - candZero.Cz, k, 1e-11, "rate-coupled elevator Cz");
    }

    [Fact]
    public void NegativeExponentBoundsAreRejectedByValidateForPitchAndLateralSchedules()
    {
        string negativeLateral = ParametersYaml(
            ("roll_damping_s", GenericFbwAdapter.RollDampingTarget, 0.15, 0.90, 0.35, 0.50),
            ("yaw_damping_s", GenericFbwAdapter.YawDampingTarget, 0.50, 3.00, 1.50, 0.50),
            ("lateral_tail_exponent", GenericFbwAdapter.LateralTailExponentTarget, -0.50, 1.00, 0.0, 0.50));
        string assetPath = Path.Combine(TestSupport.Root, B2AssetRelativePath.Replace('/', Path.DirectorySeparatorChar));
        string yaml = File.ReadAllText(assetPath);
        using Fixture lateralFixture = LoadFixture(yaml, negativeLateral);
        TuningSpecException lateralError = Assert.Throws<TuningSpecException>(() =>
            GenericFbwAdapter.Validate(lateralFixture.Spec, lateralFixture.Baseline));
        Assert.Contains("lateral tail exponent min must be >= 0.0", lateralError.Message, StringComparison.Ordinal);

        string negativePitch = ParametersYaml(
            ("roll_damping_s", GenericFbwAdapter.RollDampingTarget, 0.15, 0.90, 0.35, 0.50),
            ("yaw_damping_s", GenericFbwAdapter.YawDampingTarget, 0.50, 3.00, 1.50, 0.50),
            ("pitch_tail_exponent", GenericFbwAdapter.PitchTailExponentTarget, -0.50, 1.20, 1.0, 0.50));
        using Fixture pitchFixture = LoadFixture(yaml, negativePitch);
        TuningSpecException pitchError = Assert.Throws<TuningSpecException>(() =>
            GenericFbwAdapter.Validate(pitchFixture.Spec, pitchFixture.Baseline));
        Assert.Contains("pitch tail exponent min must be >= 0.0", pitchError.Message, StringComparison.Ordinal);
    }

    [Fact]
    public void ControlPowerPerturbationsRejectBaselinesWithoutAerodynamicTables()
    {
        TuningSession session = TestSupport.SyntheticSession.Value;
        Assert.Null(session.Baseline.Definition.Aerodynamics);
        var adapter = new GenericFbwAdapter();
        foreach ((string kind, string targetName) in new[]
                 {
                     (GenericFbwAdapter.ElevatorControlPowerKind, "elevator"),
                     (GenericFbwAdapter.AileronControlPowerKind, "aileron"),
                 })
        {
            CandidateBuildException error = Assert.Throws<CandidateBuildException>(() =>
                adapter.Build(session.Spec, session.Baseline, session.Evaluator.DefaultUnit, new PerturbationSpec("no_aero", kind, 0.80)));
            Assert.Contains("aerodynamics", error.Message, StringComparison.OrdinalIgnoreCase);
            Assert.Contains(kind, error.Message, StringComparison.Ordinal);
            Assert.Contains(targetName, error.Message, StringComparison.Ordinal);
            Assert.Contains("no aerodynamics table", error.Message, StringComparison.Ordinal);
            Assert.DoesNotContain("f16", error.Message, StringComparison.OrdinalIgnoreCase);
            Assert.DoesNotContain("9300", error.Message, StringComparison.Ordinal);
        }
    }

    [Fact]
    public void MassScaleRemainsRejectedForTheFueledSupersonicBaseline()
    {
        using Fixture fixture = LoadB2Fixture();
        BaselineAssets baseline = fixture.Baseline;
        Assert.NotNull(baseline.Definition.Fuel);
        var adapter = new GenericFbwAdapter();
        double[] defaultUnit = GenericFbwAdapter.ComputeDefaultUnit(fixture.Spec, baseline);
        CandidateBuildException error = Assert.Throws<CandidateBuildException>(() =>
            adapter.Build(fixture.Spec, baseline, defaultUnit, new PerturbationSpec("mass", "mass_scale", 1.10)));
        Assert.Contains("fueled", error.Message, StringComparison.OrdinalIgnoreCase);
        Assert.Contains("mass_scale", error.Message, StringComparison.Ordinal);
    }

    [Fact]
    public void ControlLawTargetsMapOntoExistingFieldsAndDefaultVectorIsIdentity()
    {
        using Fixture fixture = LoadB2Fixture(AuthorityParameters());
        TuningSpec spec = fixture.Spec;
        BaselineAssets baseline = fixture.Baseline;
        var adapter = new GenericFbwAdapter();
        GenericFbwAdapter.Validate(spec, baseline);

        string[] expectedTargets =
        [
            GenericFbwAdapter.RollDampingTarget,
            GenericFbwAdapter.YawDampingTarget,
            GenericFbwAdapter.PitchDampingTarget,
            GenericFbwAdapter.PitchTailExponentTarget,
            GenericFbwAdapter.LateralTailExponentTarget,
            GenericFbwAdapter.LoadFactorProportionalTarget,
            GenericFbwAdapter.LoadFactorIntegralTarget,
        ];
        Assert.Equal(
            expectedTargets.OrderBy(target => target, StringComparer.Ordinal),
            GenericFbwAdapter.Targets.OrderBy(target => target, StringComparer.Ordinal));
        Assert.Equal("damping.pitch_s", GenericFbwAdapter.PitchDampingTarget);
        Assert.Equal("load_factor.proportional_lin", GenericFbwAdapter.LoadFactorProportionalTarget);
        Assert.Equal("load_factor.integral_per_s", GenericFbwAdapter.LoadFactorIntegralTarget);
        Assert.Equal("elevator_control_power_scale", GenericFbwAdapter.ElevatorControlPowerKind);
        Assert.Equal("aileron_control_power_scale", GenericFbwAdapter.AileronControlPowerKind);

        double[] defaultUnit = GenericFbwAdapter.ComputeDefaultUnit(spec, baseline);
        Assert.Equal(spec.Controller.Parameters.Count, defaultUnit.Length);
        for (int index = 0; index < defaultUnit.Length; index++)
        {
            Assert.Equal(spec.Controller.Parameters[index].DefaultUnit, defaultUnit[index], 12);
        }

        Assert.Equal(0.0, GenericFbwAdapter.RegularizationCost(spec, defaultUnit), 12);
        CandidateAsset identity = adapter.Build(spec, baseline, defaultUnit, perturbation: null);
        Assert.True(identity.IsDefaultControl);
        Assert.Equal(baseline.RawAirframeYaml, identity.YamlText);
        Assert.Equal(baseline.RawAirframePack, identity.PackBytes);

        ControlSystem baseLaw = baseline.Definition.Control!;
        ControlSystem law = identity.Definition.Control!;
        AssertNearlyEqual("authored pitch damping", baseLaw.DampingS.X, law.DampingS.X);
        AssertNearlyEqual("authored pitch damping value", 2.49, law.DampingS.X);
        AssertNearlyEqual("authored roll damping value", 0.35, law.DampingS.Y);
        AssertNearlyEqual("authored yaw damping value", 1.50, law.DampingS.Z);
        Assert.True(law.LoadFactor.HasValue);
        AssertNearlyEqual("authored load-factor proportional gain", 0.0635, law.LoadFactor!.Value.ProportionalLin);
        AssertNearlyEqual("authored load-factor integral gain", 0.3155, law.LoadFactor.Value.IntegralPerS);
        AssertNearlyEqual("authored maximum load factor", 9.0, law.LoadFactor.Value.MaximumLin);
        AssertNearlyEqual("authored minimum load factor", -3.0, law.LoadFactor.Value.MinimumLin);
        AssertNearlyEqual("authored load-factor knee", 0.1, law.LoadFactor.Value.KneeLin);
        AssertNearlyEqual("default parameter value pitch_damping_s", 2.49, identity.ParameterValues["pitch_damping_s"]);
        AssertNearlyEqual("default parameter value lf_proportional", 0.0635, identity.ParameterValues["lf_proportional"]);
        AssertNearlyEqual("default parameter value lf_integral", 0.3155, identity.ParameterValues["lf_integral"]);
    }

    [Fact]
    public void PitchAuthorityAndLoadFactorOverridesRewriteOnlyTheirExistingControlFields()
    {
        using Fixture fixture = LoadB2Fixture(AuthorityParameters());
        TuningSpec spec = fixture.Spec;
        BaselineAssets baseline = fixture.Baseline;
        var adapter = new GenericFbwAdapter();
        double[] defaultUnit = GenericFbwAdapter.ComputeDefaultUnit(spec, baseline);
        ControlSystem baseLaw = baseline.Definition.Control!;
        LoadFactorLaw baseLoadFactor = baseLaw.LoadFactor!.Value;
        AerodynamicTables baselineAero = baseline.Definition.Aerodynamics!;

        var cases = new (Dictionary<string, double> Overrides, string[] ExpectedPaths)[]
        {
            (new Dictionary<string, double> { ["pitch_damping_s"] = 3.6 }, ["control.damping.pitch_s"]),
            (new Dictionary<string, double> { ["lf_proportional"] = 0.14 }, ["control.load_factor.proportional_lin"]),
            (new Dictionary<string, double> { ["lf_integral"] = 0.6 }, ["control.load_factor.integral_per_s"]),
            (
                new Dictionary<string, double> { ["pitch_damping_s"] = 1.8, ["lf_proportional"] = 0.12, ["lf_integral"] = 0.55 },
                ["control.damping.pitch_s", "control.load_factor.proportional_lin", "control.load_factor.integral_per_s"]
            ),
        };
        foreach ((Dictionary<string, double> overrides, string[] expectedPaths) in cases)
        {
            double[] unit = UnitForPhysical(spec, defaultUnit, overrides);
            CandidateAsset asset = adapter.Build(spec, baseline, unit, perturbation: null);
            Assert.False(asset.IsDefaultControl);
            ControlSystem law = asset.Definition.Control!;
            LoadFactorLaw loadFactor = law.LoadFactor!.Value;

            double expectedPitchDamping = overrides.TryGetValue("pitch_damping_s", out double pitchDamping) ? pitchDamping : baseLaw.DampingS.X;
            double expectedProportional = overrides.TryGetValue("lf_proportional", out double proportional) ? proportional : baseLoadFactor.ProportionalLin;
            double expectedIntegral = overrides.TryGetValue("lf_integral", out double integral) ? integral : baseLoadFactor.IntegralPerS;
            AssertNearlyEqual("mapped pitch damping", expectedPitchDamping, law.DampingS.X);
            AssertNearlyEqual("roll damping unchanged", baseLaw.DampingS.Y, law.DampingS.Y);
            AssertNearlyEqual("yaw damping unchanged", baseLaw.DampingS.Z, law.DampingS.Z);
            AssertNearlyEqual("pitch slew unchanged", baseLaw.SlewRadPerS.X, law.SlewRadPerS.X);
            AssertNearlyEqual("roll slew unchanged", baseLaw.SlewRadPerS.Y, law.SlewRadPerS.Y);
            AssertNearlyEqual("yaw slew unchanged", baseLaw.SlewRadPerS.Z, law.SlewRadPerS.Z);
            AssertNearlyEqual("mapped load-factor proportional gain", expectedProportional, loadFactor.ProportionalLin);
            AssertNearlyEqual("mapped load-factor integral gain", expectedIntegral, loadFactor.IntegralPerS);
            AssertNearlyEqual("maximum load factor unchanged", baseLoadFactor.MaximumLin, loadFactor.MaximumLin);
            AssertNearlyEqual("minimum load factor unchanged", baseLoadFactor.MinimumLin, loadFactor.MinimumLin);
            AssertNearlyEqual("load-factor knee unchanged", baseLoadFactor.KneeLin, loadFactor.KneeLin);

            // Schedules and the aerodynamic plant are not touched by these control-law targets.
            Assert.Equal(baseLaw.GainSchedule.Length, law.GainSchedule.Length);
            for (int index = 0; index < baseLaw.GainSchedule.Length; index++)
            {
                Assert.Equal(baseLaw.GainSchedule[index].DynamicPressurePa, law.GainSchedule[index].DynamicPressurePa);
                Assert.Equal(baseLaw.GainSchedule[index].GainMultiplierLin, law.GainSchedule[index].GainMultiplierLin, 12);
            }

            Assert.True(law.HasLateralGainSchedule);
            Assert.Equal(baseLaw.LateralGainSchedule.Length, law.LateralGainSchedule.Length);
            for (int index = 0; index < baseLaw.LateralGainSchedule.Length; index++)
            {
                Assert.Equal(baseLaw.LateralGainSchedule[index].DynamicPressurePa, law.LateralGainSchedule[index].DynamicPressurePa);
                Assert.Equal(baseLaw.LateralGainSchedule[index].GainMultiplierLin, law.LateralGainSchedule[index].GainMultiplierLin, 12);
            }

            AssertNearlyEqual("mass unchanged", baseline.Definition.MassKg, asset.Definition.MassKg);
            Assert.True(asset.Definition.HasMachCorrections);
            Assert.NotNull(asset.Definition.MachCorrections);
            AssertAerodynamicsUnchanged(baselineAero, asset.Definition.Aerodynamics!, 1e-12);

            string[] changedPaths = ChangedScalarPaths(baseline.RawAirframeYaml, asset.YamlText);
            Assert.Equal(expectedPaths.OrderBy(path => path, StringComparer.Ordinal), changedPaths);
        }
    }

    [Fact]
    public void ControlPowerCornersCombineWithMappedPitchAuthorityAndLoadFactorTargets()
    {
        using Fixture fixture = LoadB2Fixture(AuthorityParameters());
        TuningSpec spec = fixture.Spec;
        BaselineAssets baseline = fixture.Baseline;
        var adapter = new GenericFbwAdapter();
        double[] defaultUnit = GenericFbwAdapter.ComputeDefaultUnit(spec, baseline);
        ControlSystem baseLaw = baseline.Definition.Control!;
        AerodynamicTables baselineAero = baseline.Definition.Aerodynamics!;

        // Corners are evaluated on the same candidate unit vector, so a control-power perturbation has
        // to compose with mapped control-law values: the mapped pitch damping is preserved and the
        // aerodynamic increment is rescaled relative to the frozen baseline tables.
        double pitchDamping = 4.2;
        double[] pitchUnit = UnitForPhysical(spec, defaultUnit, new Dictionary<string, double> { ["pitch_damping_s"] = pitchDamping });
        CandidateAsset elevatorCorner = adapter.Build(spec, baseline, pitchUnit, new PerturbationSpec("elevator_reduced", GenericFbwAdapter.ElevatorControlPowerKind, 0.80));
        ControlSystem elevatorLaw = elevatorCorner.Definition.Control!;
        AssertNearlyEqual("combined pitch damping", pitchDamping, elevatorLaw.DampingS.X);
        AssertNearlyEqual("combined roll damping", baseLaw.DampingS.Y, elevatorLaw.DampingS.Y);
        AssertNearlyEqual("combined pitch slew", baseLaw.SlewRadPerS.X, elevatorLaw.SlewRadPerS.X);
        AssertNearlyEqual("combined roll slew", baseLaw.SlewRadPerS.Y, elevatorLaw.SlewRadPerS.Y);
        AssertNearlyEqual("combined yaw slew", baseLaw.SlewRadPerS.Z, elevatorLaw.SlewRadPerS.Z);
        Assert.True(elevatorCorner.Definition.HasMachCorrections);
        Assert.True(elevatorCorner.Definition.Fuel is not null);
        AssertControlPowerAero(elevator: true, 0.80, baselineAero, elevatorCorner.Definition.Aerodynamics!);

        double[] loadFactorUnit = UnitForPhysical(spec, defaultUnit, new Dictionary<string, double> { ["lf_proportional"] = 0.14, ["lf_integral"] = 0.6 });
        CandidateAsset aileronCorner = adapter.Build(spec, baseline, loadFactorUnit, new PerturbationSpec("aileron_increased", GenericFbwAdapter.AileronControlPowerKind, 1.20));
        ControlSystem aileronLaw = aileronCorner.Definition.Control!;
        AssertNearlyEqual("combined pitch damping default", baseLaw.DampingS.X, aileronLaw.DampingS.X);
        AssertNearlyEqual("combined load-factor proportional gain", 0.14, aileronLaw.LoadFactor!.Value.ProportionalLin);
        AssertNearlyEqual("combined load-factor integral gain", 0.6, aileronLaw.LoadFactor.Value.IntegralPerS);
        AssertNearlyEqual("combined maximum load factor", baseLaw.LoadFactor!.Value.MaximumLin, aileronLaw.LoadFactor.Value.MaximumLin);
        AssertNearlyEqual("combined pitch slew", baseLaw.SlewRadPerS.X, aileronLaw.SlewRadPerS.X);
        AssertNearlyEqual("combined roll slew", baseLaw.SlewRadPerS.Y, aileronLaw.SlewRadPerS.Y);
        AssertNearlyEqual("combined yaw slew", baseLaw.SlewRadPerS.Z, aileronLaw.SlewRadPerS.Z);
        Assert.True(aileronCorner.Definition.HasMachCorrections);
        AssertControlPowerAero(elevator: false, 1.20, baselineAero, aileronCorner.Definition.Aerodynamics!);
    }

    [Fact]
    public void NewTargetsAreCheckedAgainstAuthoredDefaultsAndParserBounds()
    {
        using Fixture fixture = LoadB2Fixture(AuthorityParameters());
        var adapter = new GenericFbwAdapter();
        GenericFbwAdapter.Validate(fixture.Spec, fixture.Baseline);
        string specText = File.ReadAllText(fixture.SpecPath);

        // Existing strict-parser bounds still apply to the new parameters: default outside [min, max].
        string invalidDefault = ReplaceOnce(specText, "default: 2.49", "default: 7.0");
        string invalidDefaultPath = TestSupport.WriteTempFile(invalidDefault, ".tune.yaml");
        try
        {
            TuningSpecException parserError = Assert.Throws<TuningSpecException>(() => TuningSpecParser.Load(invalidDefaultPath, TestSupport.Root));
            Assert.Contains("pitch_damping_s", parserError.Message, StringComparison.Ordinal);
            Assert.Contains("default", parserError.Message, StringComparison.OrdinalIgnoreCase);
            Assert.Contains("inside [min, max]", parserError.Message, StringComparison.Ordinal);
        }
        finally
        {
            File.Delete(invalidDefaultPath);
        }

        // A default inside the declared bounds but different from the authored field is rejected by the adapter.
        var mismatches = new (string OldText, string NewText, string Target)[]
        {
            ("default: 2.49", "default: 2.48", "damping.pitch_s"),
            ("default: 0.0635", "default: 0.064", "load_factor.proportional_lin"),
            ("default: 0.3155\n", "default: 0.3156\n", "load_factor.integral_per_s"),
        };
        foreach ((string oldText, string newText, string target) in mismatches)
        {
            string mismatchedText = ReplaceOnce(specText, oldText, newText);
            string mismatchedPath = TestSupport.WriteTempFile(mismatchedText, ".tune.yaml");
            try
            {
                TuningSpec mismatchedSpec = TuningSpecParser.Load(mismatchedPath, TestSupport.Root);
                BaselineAssets mismatchedBaseline = BaselineLoader.Load(mismatchedSpec);
                TuningSpecException validateError = Assert.Throws<TuningSpecException>(() => GenericFbwAdapter.Validate(mismatchedSpec, mismatchedBaseline));
                Assert.Contains("does not match", validateError.Message, StringComparison.Ordinal);
                Assert.Contains(target, validateError.Message, StringComparison.Ordinal);
                TuningSpecException defaultUnitError = Assert.Throws<TuningSpecException>(() => GenericFbwAdapter.ComputeDefaultUnit(mismatchedSpec, mismatchedBaseline));
                Assert.Contains("does not match", defaultUnitError.Message, StringComparison.Ordinal);
                Assert.Contains(target, defaultUnitError.Message, StringComparison.Ordinal);
            }
            finally
            {
                File.Delete(mismatchedPath);
            }
        }
    }

    private static readonly (double RollHat, double PitchHat, double YawHat)[] VerificationBodyRates =
    [
        (0.0, 0.0, 0.0),
        (0.08, -0.05, 0.04),
    ];

    private static void AssertControlPowerAero(bool elevator, double k, AerodynamicTables baseline, AerodynamicTables candidate)
    {
        double pitchLimit = baseline.Limits.PitchRad;
        double rollLimit = baseline.Limits.RollRad;
        double yawLimit = baseline.Limits.YawRad;
        AssertNearlyEqual("pitch control limit unchanged", pitchLimit, candidate.Limits.PitchRad);
        AssertNearlyEqual("roll control limit unchanged", rollLimit, candidate.Limits.RollRad);
        AssertNearlyEqual("yaw control limit unchanged", yawLimit, candidate.Limits.YawRad);
        string kind = elevator ? "elevator" : "aileron";
        double targetLimit = elevator ? pitchLimit : rollLimit;
        string[] nonTargetNames = elevator ? ["aileron", "rudder"] : ["elevator", "rudder"];
        double[] nonTargetLimits = elevator ? [rollLimit, yawLimit] : [pitchLimit, yawLimit];

        foreach (double alphaDeg in VerificationAlphaDeg)
        {
            foreach (double betaDeg in VerificationBetaDeg)
            {
                foreach (double mach in VerificationMach)
                {
                    foreach ((double rollHat, double pitchHat, double yawHat) in VerificationBodyRates)
                    {
                        string where = $"alpha_deg={alphaDeg.ToString("R", CultureInfo.InvariantCulture)} beta_deg={betaDeg.ToString("R", CultureInfo.InvariantCulture)} mach={mach.ToString("R", CultureInfo.InvariantCulture)} rates=({rollHat.ToString("R", CultureInfo.InvariantCulture)},{pitchHat.ToString("R", CultureInfo.InvariantCulture)},{yawHat.ToString("R", CultureInfo.InvariantCulture)}) k={k.ToString("R", CultureInfo.InvariantCulture)}";
                        AeroInputs zeroInputs = AeroInputsAt(alphaDeg, betaDeg, 0.0, 0.0, 0.0, mach, rollHat, pitchHat, yawHat);
                        AeroCoefficients baselineZero = baseline.Evaluate(zeroInputs);
                        AeroCoefficients candidateZero = candidate.Evaluate(zeroInputs);
                        AssertCoefficientsEqual(baselineZero, candidateZero, 1e-12, $"zero-{kind} control {where}");

                        foreach (double fraction in VerificationDeflectionFractions)
                        {
                            double targetDeflection = fraction * targetLimit;
                            AeroInputs deflectedInputs = elevator
                                ? AeroInputsAt(alphaDeg, betaDeg, targetDeflection, 0.0, 0.0, mach, rollHat, pitchHat, yawHat)
                                : AeroInputsAt(alphaDeg, betaDeg, 0.0, targetDeflection, 0.0, mach, rollHat, pitchHat, yawHat);
                            AeroCoefficients baselineDeflected = baseline.Evaluate(deflectedInputs);
                            AeroCoefficients candidateDeflected = candidate.Evaluate(deflectedInputs);
                            string context = $"{kind} deflection {fraction.ToString("R", CultureInfo.InvariantCulture)} x limit {where}";
                            AssertScaledIncrement("Cx", baselineDeflected.Cx - baselineZero.Cx, candidateDeflected.Cx - candidateZero.Cx, k, 1e-11, context);
                            AssertScaledIncrement("Cy", baselineDeflected.Cy - baselineZero.Cy, candidateDeflected.Cy - candidateZero.Cy, k, 1e-11, context);
                            AssertScaledIncrement("Cz", baselineDeflected.Cz - baselineZero.Cz, candidateDeflected.Cz - candidateZero.Cz, k, 1e-11, context);
                            AssertScaledIncrement("Cl", baselineDeflected.Cl - baselineZero.Cl, candidateDeflected.Cl - candidateZero.Cl, k, 1e-11, context);
                            AssertScaledIncrement("Cm", baselineDeflected.Cm - baselineZero.Cm, candidateDeflected.Cm - candidateZero.Cm, k, 1e-11, context);
                            AssertScaledIncrement("Cn", baselineDeflected.Cn - baselineZero.Cn, candidateDeflected.Cn - candidateZero.Cn, k, 1e-11, context);
                        }

                        // Non-target control increments are identical to the baseline, both with the target
                        // control at zero and at half deflection where the target equilibrium itself differs.
                        foreach (double targetFraction in new[] { 0.0, 0.5 })
                        {
                            double targetDeflection = targetFraction * targetLimit;
                            for (int controlIndex = 0; controlIndex < nonTargetNames.Length; controlIndex++)
                            {
                                string name = nonTargetNames[controlIndex];
                                double limit = nonTargetLimits[controlIndex];
                                foreach (double fraction in NonTargetDeflectionFractions)
                                {
                                    double deflection = fraction * limit;
                                    double elevatorRad = elevator ? targetDeflection : name == "elevator" ? deflection : 0.0;
                                    double aileronRad = elevator ? name == "aileron" ? deflection : 0.0 : targetDeflection;
                                    double rudderRad = name == "rudder" ? deflection : 0.0;
                                    AeroInputs referenceInputs = elevator
                                        ? AeroInputsAt(alphaDeg, betaDeg, targetDeflection, 0.0, 0.0, mach, rollHat, pitchHat, yawHat)
                                        : AeroInputsAt(alphaDeg, betaDeg, 0.0, targetDeflection, 0.0, mach, rollHat, pitchHat, yawHat);
                                    AeroInputs deflectedInputs = AeroInputsAt(alphaDeg, betaDeg, elevatorRad, aileronRad, rudderRad, mach, rollHat, pitchHat, yawHat);
                                    AeroCoefficients baselineReference = baseline.Evaluate(referenceInputs);
                                    AeroCoefficients candidateReference = candidate.Evaluate(referenceInputs);
                                    AeroCoefficients baselineDeflected = baseline.Evaluate(deflectedInputs);
                                    AeroCoefficients candidateDeflected = candidate.Evaluate(deflectedInputs);
                                    string context = $"non-target {name} increment at {fraction.ToString("R", CultureInfo.InvariantCulture)} x limit with {kind} at {targetFraction.ToString("R", CultureInfo.InvariantCulture)} x limit {where}";
                                    AssertUnchangedIncrement("Cx", baselineDeflected.Cx - baselineReference.Cx, candidateDeflected.Cx - candidateReference.Cx, 1e-12, context);
                                    AssertUnchangedIncrement("Cy", baselineDeflected.Cy - baselineReference.Cy, candidateDeflected.Cy - candidateReference.Cy, 1e-12, context);
                                    AssertUnchangedIncrement("Cz", baselineDeflected.Cz - baselineReference.Cz, candidateDeflected.Cz - candidateReference.Cz, 1e-12, context);
                                    AssertUnchangedIncrement("Cl", baselineDeflected.Cl - baselineReference.Cl, candidateDeflected.Cl - candidateReference.Cl, 1e-12, context);
                                    AssertUnchangedIncrement("Cm", baselineDeflected.Cm - baselineReference.Cm, candidateDeflected.Cm - candidateReference.Cm, 1e-12, context);
                                    AssertUnchangedIncrement("Cn", baselineDeflected.Cn - baselineReference.Cn, candidateDeflected.Cn - candidateReference.Cn, 1e-12, context);
                                }
                            }
                        }
                    }
                }
            }
        }
    }

    private static void AssertAerodynamicsUnchanged(AerodynamicTables baseline, AerodynamicTables candidate, double relativeTolerance)
    {
        double pitchLimit = baseline.Limits.PitchRad;
        double rollLimit = baseline.Limits.RollRad;
        double yawLimit = baseline.Limits.YawRad;
        AssertNearlyEqual("pitch control limit unchanged", pitchLimit, candidate.Limits.PitchRad);
        AssertNearlyEqual("roll control limit unchanged", rollLimit, candidate.Limits.RollRad);
        AssertNearlyEqual("yaw control limit unchanged", yawLimit, candidate.Limits.YawRad);
        foreach (double alphaDeg in VerificationAlphaDeg)
        {
            foreach (double betaDeg in VerificationBetaDeg)
            {
                foreach (double mach in VerificationMach)
                {
                    foreach ((double rollHat, double pitchHat, double yawHat) in VerificationBodyRates)
                    {
                        foreach (double fraction in new[] { 0.0, 0.5, -0.5, 1.0, -1.0 })
                        {
                            AeroInputs inputs = AeroInputsAt(alphaDeg, betaDeg, fraction * pitchLimit, fraction * rollLimit, fraction * yawLimit, mach, rollHat, pitchHat, yawHat);
                            AssertCoefficientsEqual(
                                baseline.Evaluate(inputs),
                                candidate.Evaluate(inputs),
                                relativeTolerance,
                                $"unchanged aero alpha_deg={alphaDeg.ToString("R", CultureInfo.InvariantCulture)} beta_deg={betaDeg.ToString("R", CultureInfo.InvariantCulture)} mach={mach.ToString("R", CultureInfo.InvariantCulture)} rates=({rollHat.ToString("R", CultureInfo.InvariantCulture)},{pitchHat.ToString("R", CultureInfo.InvariantCulture)},{yawHat.ToString("R", CultureInfo.InvariantCulture)}) fraction={fraction.ToString("R", CultureInfo.InvariantCulture)}");
                        }
                    }
                }
            }
        }
    }

    private static AeroInputs AeroInputsAt(
        double alphaDeg,
        double betaDeg,
        double elevatorRad,
        double aileronRad,
        double rudderRad,
        double mach,
        double rollRateHat = 0.0,
        double pitchRateHat = 0.0,
        double yawRateHat = 0.0) =>
        new(
            alphaDeg * Math.PI / 180.0,
            betaDeg * Math.PI / 180.0,
            elevatorRad,
            aileronRad,
            rudderRad,
            mach,
            RollRateHat: rollRateHat,
            PitchRateHat: pitchRateHat,
            YawRateHat: yawRateHat);

    private static void AssertCoefficientsEqual(AeroCoefficients expected, AeroCoefficients actual, double relativeTolerance, string context)
    {
        AssertCoefficient("Cx", expected.Cx, actual.Cx, relativeTolerance, context);
        AssertCoefficient("Cy", expected.Cy, actual.Cy, relativeTolerance, context);
        AssertCoefficient("Cz", expected.Cz, actual.Cz, relativeTolerance, context);
        AssertCoefficient("Cl", expected.Cl, actual.Cl, relativeTolerance, context);
        AssertCoefficient("Cm", expected.Cm, actual.Cm, relativeTolerance, context);
        AssertCoefficient("Cn", expected.Cn, actual.Cn, relativeTolerance, context);
    }

    private static void AssertCoefficient(string name, double expected, double actual, double relativeTolerance, string context)
    {
        double tolerance = relativeTolerance * Math.Max(1.0, Math.Abs(expected));
        Assert.True(
            Math.Abs(actual - expected) <= tolerance,
            $"{context}: {name} expected {expected.ToString("R", CultureInfo.InvariantCulture)}, got {actual.ToString("R", CultureInfo.InvariantCulture)} (difference {Math.Abs(actual - expected).ToString("E3", CultureInfo.InvariantCulture)}, tolerance {tolerance.ToString("E3", CultureInfo.InvariantCulture)})");
    }

    private static void AssertScaledIncrement(string name, double baselineIncrement, double candidateIncrement, double multiplier, double relativeTolerance, string context)
    {
        double expected = multiplier * baselineIncrement;
        double tolerance = relativeTolerance * Math.Max(1.0, Math.Max(Math.Abs(expected), Math.Abs(baselineIncrement)));
        Assert.True(
            Math.Abs(candidateIncrement - expected) <= tolerance,
            $"{context}: {name} candidate increment expected {expected.ToString("R", CultureInfo.InvariantCulture)} (= {multiplier.ToString("R", CultureInfo.InvariantCulture)} x baseline increment {baselineIncrement.ToString("R", CultureInfo.InvariantCulture)}), got {candidateIncrement.ToString("R", CultureInfo.InvariantCulture)} (tolerance {tolerance.ToString("E3", CultureInfo.InvariantCulture)})");
    }

    private static void AssertUnchangedIncrement(string name, double baselineIncrement, double candidateIncrement, double relativeTolerance, string context)
    {
        double tolerance = relativeTolerance * Math.Max(1.0, Math.Max(Math.Abs(baselineIncrement), Math.Abs(candidateIncrement)));
        Assert.True(
            Math.Abs(candidateIncrement - baselineIncrement) <= tolerance,
            $"{context}: {name} non-target increment expected {baselineIncrement.ToString("R", CultureInfo.InvariantCulture)}, got {candidateIncrement.ToString("R", CultureInfo.InvariantCulture)} (tolerance {tolerance.ToString("E3", CultureInfo.InvariantCulture)})");
    }

    private static void AssertNearlyEqual(string what, double expected, double actual, double relativeTolerance = 1e-12)
    {
        double tolerance = relativeTolerance * Math.Max(1.0, Math.Abs(expected));
        Assert.True(
            Math.Abs(actual - expected) <= tolerance,
            $"{what}: expected {expected.ToString("R", CultureInfo.InvariantCulture)}, got {actual.ToString("R", CultureInfo.InvariantCulture)} (tolerance {tolerance.ToString("E3", CultureInfo.InvariantCulture)})");
    }

    private static string AuthorityParameters() => ParametersYaml(
        ("roll_damping_s", GenericFbwAdapter.RollDampingTarget, 0.15, 0.90, 0.35, 0.50),
        ("yaw_damping_s", GenericFbwAdapter.YawDampingTarget, 0.50, 3.00, 1.50, 0.50),
        ("pitch_damping_s", GenericFbwAdapter.PitchDampingTarget, 0.80, 6.00, 2.49, 0.50),
        ("lf_proportional", GenericFbwAdapter.LoadFactorProportionalTarget, 0.02, 0.25, 0.0635, 0.50),
        ("lf_integral", GenericFbwAdapter.LoadFactorIntegralTarget, 0.05, 1.50, 0.3155, 0.50));

    private static string ParametersYaml(params (string Id, string Target, double Min, double Max, double Default, double Weight)[] parameters)
    {
        var lines = new List<string>();
        foreach ((string id, string target, double min, double max, double defaultValue, double weight) in parameters)
        {
            lines.Add("    - id: " + id);
            lines.Add("      target: " + target);
            lines.Add("      min: " + min.ToString("R", CultureInfo.InvariantCulture));
            lines.Add("      max: " + max.ToString("R", CultureInfo.InvariantCulture));
            lines.Add("      default: " + defaultValue.ToString("R", CultureInfo.InvariantCulture));
            lines.Add("      scale: linear");
            lines.Add("      regularization_weight: " + weight.ToString("R", CultureInfo.InvariantCulture));
        }

        return string.Join("\n", lines) + "\n";
    }

    private static double[] UnitForPhysical(TuningSpec spec, double[] defaultUnit, IReadOnlyDictionary<string, double> overrides)
    {
        double[] unit = (double[])defaultUnit.Clone();
        foreach ((string id, double physical) in overrides)
        {
            ParameterSpec parameter = spec.Controller.Parameters.Single(p => p.Id == id);
            int index = spec.Controller.Parameters.ToList().IndexOf(parameter);
            unit[index] = parameter.UnitFromPhysical(physical);
        }

        return unit;
    }

    private static Fixture LoadB2Fixture(string? parametersYaml = null, Func<string, string>? transform = null)
    {
        // The supersonic asset bakes the reviewed B2R_3 winner, so its authored defaults no longer
        // equal the generic subsonic template's three defaults. Always supply the current B2
        // defaults/bounds unless a test overrides the parameter block explicitly.
        parametersYaml ??= AuthorityParameters();
        string assetPath = Path.Combine(TestSupport.Root, B2AssetRelativePath.Replace('/', Path.DirectorySeparatorChar));
        Assert.True(File.Exists(assetPath), $"Track B2 generated airframe is missing: {assetPath}");
        string yaml = File.ReadAllText(assetPath);
        if (transform is not null)
        {
            yaml = transform(yaml);
        }

        return LoadFixture(yaml, parametersYaml);
    }

    private static Fixture LoadFixture(string airframeYamlText, string? parametersYaml = null)
    {
        // Snapshot the airframe and a spec that freezes its identity, so concurrent asset calibration
        // cannot change the file between the hash computation and the baseline load.
        string airframePath = TestSupport.WriteTempFile(airframeYamlText);
        string atmospherePath = Path.Combine(TestSupport.Root, "configs", "standard-atmosphere.yaml");
        string configRoot = Path.Combine(TestSupport.Root, "configs");
        (string airframeYamlSha, string airframePackSha, string atmospherePackSha) = BaselineLoader.ComputeIdentity(airframePath, atmospherePath, configRoot);

        string specText = File.ReadAllText(TestSupport.F16Spec);
        specText = Regex.Replace(specText, @"(?m)^profile: .*$", "profile: f16a-supersonic");
        string slashPath = airframePath.Replace('\\', '/');
        specText = Regex.Replace(specText, @"(?m)^  airframe_yaml: .*$", _ => "  airframe_yaml: " + slashPath);
        specText = Regex.Replace(specText, @"(?m)^  airframe_key: .*$", "  airframe_key: tuner-test-airframe.simdef");
        specText = Regex.Replace(specText, @"(?m)^  airframe_yaml_sha256: .*$", "  airframe_yaml_sha256: " + airframeYamlSha);
        specText = Regex.Replace(specText, @"(?m)^  airframe_pack_sha256: .*$", "  airframe_pack_sha256: " + airframePackSha);
        specText = Regex.Replace(specText, @"(?m)^  atmosphere_pack_sha256: .*$", "  atmosphere_pack_sha256: " + atmospherePackSha);
        if (parametersYaml is not null)
        {
            const string parametersMarker = "  parameters:\n";
            int start = specText.IndexOf(parametersMarker, StringComparison.Ordinal);
            int end = specText.IndexOf("\nscenarios:", start, StringComparison.Ordinal);
            Assert.True(start > 0 && end > start, "template spec must contain a controller.parameters block before scenarios");
            string block = parametersYaml.EndsWith('\n') ? parametersYaml : parametersYaml + "\n";
            specText = specText[..(start + parametersMarker.Length)] + block + specText[end..];
        }

        string specPath = TestSupport.WriteTempFile(specText, ".tune.yaml");
        try
        {
            TuningSpec spec = TuningSpecParser.Load(specPath, TestSupport.Root);
            BaselineAssets baseline = BaselineLoader.Load(spec);
            return new Fixture(spec, baseline, specPath, airframePath);
        }
        catch
        {
            TryDelete(specPath);
            TryDelete(airframePath);
            throw;
        }
    }

    private static string ReplaceOnce(string text, string oldValue, string newValue)
    {
        int index = text.IndexOf(oldValue, StringComparison.Ordinal);
        Assert.True(index >= 0, $"expected to find '{oldValue}' in the spec template");
        Assert.Equal(index, text.LastIndexOf(oldValue, StringComparison.Ordinal));
        return text[..index] + newValue + text[(index + oldValue.Length)..];
    }

    private static void TryDelete(string path)
    {
        try
        {
            if (File.Exists(path))
            {
                File.Delete(path);
            }
        }
        catch (IOException)
        {
        }
        catch (UnauthorizedAccessException)
        {
        }
    }

    private static string ReplaceCzElevatorTerm(string yamlText, string replacementTermYaml)
    {
        YamlMappingNode root = ParseRoot(yamlText);
        YamlSequenceNode terms = AeroTerms(root);
        int replaced = 0;
        for (int index = 0; index < terms.Children.Count; index++)
        {
            if (terms.Children[index] is not YamlMappingNode term)
            {
                continue;
            }

            if (FindChild(term, "coefficient") is not YamlScalarNode { Value: "cz" })
            {
                continue;
            }

            if (FindChild(term, "rate") is not null)
            {
                continue;
            }

            if (FindChild(term, "axes") is not YamlSequenceNode axes || axes.Children.Count != 1)
            {
                continue;
            }

            if (axes.Children[0] is not YamlMappingNode axis || ScalarText(axis, "variable") != "elevator")
            {
                continue;
            }

            terms.Children[index] = ParseTermSnippet(replacementTermYaml);
            replaced++;
        }

        Assert.Equal(1, replaced);
        return SerializeYaml(root);
    }

    private static YamlMappingNode ParseTermSnippet(string snippet)
    {
        var stream = new YamlStream();
        stream.Load(new StringReader(snippet));
        var sequence = Assert.IsType<YamlSequenceNode>(stream.Documents[0].RootNode);
        return Assert.IsType<YamlMappingNode>(sequence.Children[0]);
    }

    private static string SerializeYaml(YamlMappingNode root)
    {
        var stream = new YamlStream();
        stream.Documents.Add(new YamlDocument(root));
        using var writer = new StringWriter(CultureInfo.InvariantCulture);
        stream.Save(writer, assignAnchors: false);
        return writer.ToString();
    }

    private static int AerodynamicTermCount(string yaml) => AeroTerms(ParseRoot(yaml)).Children.Count;

    private static List<YamlMappingNode> TermsByCoefficient(string yaml, string coefficient)
    {
        var result = new List<YamlMappingNode>();
        foreach (YamlNode node in AeroTerms(ParseRoot(yaml)).Children)
        {
            if (node is YamlMappingNode term && FindChild(term, "coefficient") is YamlScalarNode { Value: string name } && name == coefficient)
            {
                result.Add(term);
            }
        }

        return result;
    }

    private static List<string> TermAxisVariables(YamlMappingNode term)
    {
        var result = new List<string>();
        if (FindChild(term, "axes") is YamlSequenceNode axes)
        {
            foreach (YamlNode node in axes.Children)
            {
                var axis = Assert.IsType<YamlMappingNode>(node);
                result.Add(ScalarText(axis, "variable"));
            }
        }

        return result;
    }

    private static double[] TermValues(YamlMappingNode term)
    {
        var values = Assert.IsType<YamlSequenceNode>(FindChild(term, "values"));
        return values.Children
            .Select(node => double.Parse(Assert.IsType<YamlScalarNode>(node).Value ?? string.Empty, NumberStyles.Float, CultureInfo.InvariantCulture))
            .ToArray();
    }

    private static YamlSequenceNode AeroTerms(YamlMappingNode root)
    {
        var aerodynamics = Assert.IsType<YamlMappingNode>(FindChild(root, "aerodynamics"));
        return Assert.IsType<YamlSequenceNode>(FindChild(aerodynamics, "terms"));
    }

    private static YamlMappingNode ParseRoot(string yaml)
    {
        var stream = new YamlStream();
        stream.Load(new StringReader(yaml));
        Assert.Single(stream.Documents);
        return Assert.IsType<YamlMappingNode>(stream.Documents[0].RootNode);
    }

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

    private static string ScalarText(YamlMappingNode mapping, string key) =>
        FindChild(mapping, key) is YamlScalarNode { Value: string text }
            ? text
            : throw new InvalidOperationException($"missing scalar '{key}'");

    private static string[] ChangedScalarPaths(string beforeYaml, string afterYaml)
    {
        Dictionary<string, string> before = Flatten(ParseRoot(beforeYaml));
        Dictionary<string, string> after = Flatten(ParseRoot(afterYaml));
        var changed = new SortedSet<string>(StringComparer.Ordinal);
        foreach ((string path, string value) in before)
        {
            if (!after.TryGetValue(path, out string? newValue))
            {
                changed.Add(path + " (removed)");
            }
            else if (!string.Equals(value, newValue, StringComparison.Ordinal))
            {
                changed.Add(path);
            }
        }

        foreach (string path in after.Keys)
        {
            if (!before.ContainsKey(path))
            {
                changed.Add(path + " (added)");
            }
        }

        return changed.ToArray();
    }

    private static Dictionary<string, string> Flatten(YamlNode node, string prefix = "")
    {
        var result = new Dictionary<string, string>(StringComparer.Ordinal);
        switch (node)
        {
            case YamlMappingNode mapping:
                foreach (KeyValuePair<YamlNode, YamlNode> pair in mapping.Children)
                {
                    string key = ((YamlScalarNode)pair.Key).Value ?? string.Empty;
                    string child = prefix.Length == 0 ? key : prefix + "." + key;
                    foreach ((string path, string value) in Flatten(pair.Value, child))
                    {
                        result[path] = value;
                    }
                }

                break;
            case YamlSequenceNode sequence:
                for (int index = 0; index < sequence.Children.Count; index++)
                {
                    foreach ((string path, string value) in Flatten(sequence.Children[index], prefix + "[" + index.ToString(CultureInfo.InvariantCulture) + "]"))
                    {
                        result[path] = value;
                    }
                }

                break;
            default:
                result[prefix] = ((YamlScalarNode)node).Value ?? string.Empty;
                break;
        }

        return result;
    }

    private sealed class Fixture : IDisposable
    {
        public Fixture(TuningSpec spec, BaselineAssets baseline, string specPath, string airframePath)
        {
            Spec = spec;
            Baseline = baseline;
            SpecPath = specPath;
            AirframePath = airframePath;
        }

        public TuningSpec Spec { get; }

        public BaselineAssets Baseline { get; }

        public string SpecPath { get; }

        public string AirframePath { get; }

        public void Dispose()
        {
            TryDelete(SpecPath);
            TryDelete(AirframePath);
        }
    }
}
