using System;
using System.Collections.Generic;
using System.Globalization;
using System.IO;
using System.Linq;
using AircraftTuner.Adapters;
using AircraftTuner.Engine;
using AircraftTuner.Model;
using SimCore;
using Xunit;
using YamlDotNet.RepresentationModel;

namespace AircraftTuner.Tests;

public sealed class AdapterMappingTests
{
    [Fact]
    public void AdapterMapsBoundedParametersOnlyOntoExistingPublicControlFields()
    {
        TuningSession session = TestSupport.F16Session.Value;
        TuningSpec spec = session.Spec;
        double[] unit = TestSupport.UnitForPhysical(session, new Dictionary<string, double>
        {
            ["roll_damping_s"] = 0.50,
            ["yaw_damping_s"] = 1.80,
            ["pitch_tail_exponent"] = 1.08,
            ["lateral_tail_exponent"] = 0.30,
        });
        var adapter = new GenericFbwAdapter();
        CandidateAsset asset = adapter.Build(spec, session.Baseline, unit, perturbation: null);
        ControlSystem law = asset.Definition.Control!;
        Assert.Equal(0.50, law.DampingS.Y, 12);
        Assert.Equal(1.80, law.DampingS.Z, 12);
        Assert.Equal(session.Baseline.Definition.Control!.DampingS.X, law.DampingS.X, 12);
        Assert.Equal(0.50, law.DampingS.Y, 12);

        GainKnot anchor0 = session.Baseline.Definition.Control.GainSchedule[0];
        GainKnot anchor1 = session.Baseline.Definition.Control.GainSchedule[1];
        Assert.Equal(anchor0.GainMultiplierLin, law.GainSchedule[0].GainMultiplierLin, 12);
        Assert.Equal(anchor1.GainMultiplierLin, law.GainSchedule[1].GainMultiplierLin, 12);
        for (int index = 2; index < law.GainSchedule.Length; index++)
        {
            double expected = anchor1.GainMultiplierLin * Math.Pow(anchor1.DynamicPressurePa / law.GainSchedule[index].DynamicPressurePa, 1.08);
            Assert.Equal(expected, law.GainSchedule[index].GainMultiplierLin, 11);
        }

        Assert.True(law.HasLateralGainSchedule);
        Assert.Equal(8, law.LateralGainSchedule.Length);
        Assert.Equal(anchor0.GainMultiplierLin, law.LateralGainSchedule[0].GainMultiplierLin, 12);
        Assert.Equal(anchor1.GainMultiplierLin, law.LateralGainSchedule[1].GainMultiplierLin, 12);
        for (int index = 2; index < law.LateralGainSchedule.Length; index++)
        {
            GainKnot knot = law.LateralGainSchedule[index];
            double expected = anchor1.GainMultiplierLin * Math.Pow(anchor1.DynamicPressurePa / knot.DynamicPressurePa, 0.30);
            Assert.Equal(expected, knot.GainMultiplierLin, 11);
            Assert.Equal(law.GainSchedule[index].DynamicPressurePa, knot.DynamicPressurePa);
            Assert.True(knot.GainMultiplierLin < law.LateralGainSchedule[index - 1].GainMultiplierLin);
        }

        string original = session.Baseline.RawAirframeYaml;
        string candidate = asset.YamlText;
        AssertOnlyAllowedPathsChanged(original, candidate, path =>
            path is "control.damping.roll_s" or "control.damping.yaw_s" ||
            path.StartsWith("control.gain_schedule[", StringComparison.Ordinal) && path.EndsWith(".gain_multiplier_lin", StringComparison.Ordinal) ||
            path.StartsWith("control.lateral_gain_schedule", StringComparison.Ordinal));
    }

    [Fact]
    public void ActuatorSlewPerturbationChangesOnlyExistingSlewFields()
    {
        TuningSession session = TestSupport.F16Session.Value;
        var adapter = new GenericFbwAdapter();
        var perturbation = new PerturbationSpec("slew_test", "actuator_slew_scale", 0.8);
        CandidateAsset asset = adapter.Build(spec: session.Spec, baseline: session.Baseline, session.Evaluator.DefaultUnit, perturbation);
        ControlSystem baselineLaw = session.Baseline.Definition.Control!;
        ControlSystem candidateLaw = asset.Definition.Control!;
        Assert.Equal(baselineLaw.SlewRadPerS.X * 0.8, candidateLaw.SlewRadPerS.X, 12);
        Assert.Equal(baselineLaw.SlewRadPerS.Y * 0.8, candidateLaw.SlewRadPerS.Y, 12);
        Assert.Equal(baselineLaw.SlewRadPerS.Z * 0.8, candidateLaw.SlewRadPerS.Z, 12);
        Assert.Equal(baselineLaw.DampingS.Y, candidateLaw.DampingS.Y, 12);
        Assert.Equal(baselineLaw.GainSchedule.Length, candidateLaw.GainSchedule.Length);
        Assert.True(asset.IsDefaultControl);
        AssertOnlyAllowedPathsChanged(session.Baseline.RawAirframeYaml, asset.YamlText, path =>
            path is "control.actuators.pitch_slew_rad_per_s" or "control.actuators.roll_slew_rad_per_s" or "control.actuators.yaw_slew_rad_per_s");
    }

    [Fact]
    public void MassScalePerturbationIsSupportedThroughExistingMassFieldOnly()
    {
        TuningSession session = TestSupport.F16Session.Value;
        var adapter = new GenericFbwAdapter();
        var perturbation = new PerturbationSpec("mass_test", "mass_scale", 1.10);
        CandidateAsset asset = adapter.Build(session.Spec, session.Baseline, session.Evaluator.DefaultUnit, perturbation);
        AirframeDefinition baselineDefinition = session.Baseline.Definition;
        Assert.Equal(baselineDefinition.MassKg * 1.10, asset.Definition.MassKg, 9);
        Assert.Equal(baselineDefinition.InertiaKgM2.X, asset.Definition.InertiaKgM2.X, 12);
        Assert.Equal(baselineDefinition.InertiaKgM2.Y, asset.Definition.InertiaKgM2.Y, 12);
        Assert.Equal(baselineDefinition.InertiaKgM2.Z, asset.Definition.InertiaKgM2.Z, 12);
        Assert.Null(asset.Definition.Fuel);
        Assert.True(asset.IsDefaultControl);
        AssertOnlyAllowedPathsChanged(session.Baseline.RawAirframeYaml, asset.YamlText, path => path == "mass_kg");
        Assert.Equal(baselineDefinition.Control!.SlewRadPerS.X, asset.Definition.Control!.SlewRadPerS.X, 12);
    }

    [Fact]
    public void ExponentZeroReproducesLegacyFlatPitchTailAndExponentOneReproducesReciprocalLateralTail()
    {
        foreach (TuningSession session in new[] { TestSupport.F16Session.Value, TestSupport.SyntheticSession.Value })
        {
            var adapter = new GenericFbwAdapter();
            double[] flatUnit = TestSupport.UnitForPhysical(session, new Dictionary<string, double> { ["pitch_tail_exponent"] = 0.0 });
            CandidateAsset flat = adapter.Build(session.Spec, session.Baseline, flatUnit, perturbation: null);
            ControlSystem baselineLaw = session.Baseline.Definition.Control!;
            ControlSystem flatLaw = flat.Definition.Control!;
            Assert.Equal(2, flatLaw.GainSchedule.Length);
            Assert.Equal(baselineLaw.GainSchedule[0].DynamicPressurePa, flatLaw.GainSchedule[0].DynamicPressurePa);
            Assert.Equal(baselineLaw.GainSchedule[0].GainMultiplierLin, flatLaw.GainSchedule[0].GainMultiplierLin, 12);
            Assert.Equal(baselineLaw.GainSchedule[1].DynamicPressurePa, flatLaw.GainSchedule[1].DynamicPressurePa);
            Assert.Equal(baselineLaw.GainSchedule[1].GainMultiplierLin, flatLaw.GainSchedule[1].GainMultiplierLin, 12);

            double[] trackAUnit = TestSupport.UnitForPhysical(session, new Dictionary<string, double> { ["lateral_tail_exponent"] = 1.0 });
            CandidateAsset trackA = adapter.Build(session.Spec, session.Baseline, trackAUnit, perturbation: null);
            ControlSystem trackALaw = trackA.Definition.Control!;
            GainKnot[] reciprocal = baselineLaw.GainSchedule.ToArray();
            Assert.Equal(reciprocal.Length, trackALaw.LateralGainSchedule.Length);
            for (int index = 0; index < reciprocal.Length; index++)
            {
                Assert.Equal(reciprocal[index].DynamicPressurePa, trackALaw.LateralGainSchedule[index].DynamicPressurePa);
                Assert.Equal(reciprocal[index].GainMultiplierLin, trackALaw.LateralGainSchedule[index].GainMultiplierLin, 11);
            }
        }
    }

    [Fact]
    public void InvalidCandidateVectorsAreRejectedAsInfeasibleWithInfiniteObjective()
    {
        TuningSession session = TestSupport.F16Session.Value;
        CandidateEvaluation baseline = session.BaselineEvaluation;
        foreach (double[] invalid in new[]
                 {
                     new[] { -0.1, 0.5, 0.5, 0.5 },
                     new[] { 0.1, double.NaN, 0.5, 0.5 },
                     new[] { 0.1, 0.5 },
                 })
        {
            CandidateEvaluation evaluation = session.EvaluateUnit(invalid, includeHoldout: true);
            Assert.Null(evaluation.Asset);
            Assert.False(string.IsNullOrWhiteSpace(evaluation.BuildError));
            Assert.False(evaluation.TrainFeasible);
            Assert.False(evaluation.Accepted);
            Assert.Equal(double.PositiveInfinity, evaluation.ObjectiveValue);
            Assert.Equal(double.PositiveInfinity, evaluation.TotalCost);
            Assert.NotEmpty(evaluation.Failures);
            Assert.Equal("validity.candidate_build", evaluation.Failures[0].RuleId);
            Assert.False(TuningSearch.IsBetter(evaluation, baseline));
        }

        var adapter = new GenericFbwAdapter();
        Assert.Throws<CandidateBuildException>(() => adapter.Build(session.Spec, session.Baseline, new[] { double.PositiveInfinity, 0.5, 0.5, 0.5 }, perturbation: null));
    }

    private static void AssertOnlyAllowedPathsChanged(string originalYaml, string candidateYaml, Func<string, bool> allowed)
    {
        Dictionary<string, string> before = Flatten(ParseMapping(originalYaml));
        Dictionary<string, string> after = Flatten(ParseMapping(candidateYaml));
        foreach ((string path, string value) in before)
        {
            if (after.TryGetValue(path, out string? newValue))
            {
                if (!string.Equals(value, newValue, StringComparison.Ordinal))
                {
                    Assert.True(allowed(path), $"unexpected changed YAML path '{path}': {value} -> {newValue}");
                }
            }
            else
            {
                Assert.True(allowed(path), $"unexpected removed YAML path '{path}'");
            }
        }

        foreach (string path in after.Keys)
        {
            if (!before.ContainsKey(path))
            {
                Assert.True(allowed(path), $"unexpected added YAML path '{path}'");
            }
        }

        // Top-level role and meta must never be rewritten by the adapter.
        Assert.Equal(before["role"], after["role"]);
    }

    private static YamlMappingNode ParseMapping(string yaml)
    {
        var stream = new YamlStream();
        stream.Load(new StringReader(yaml));
        return Assert.IsType<YamlMappingNode>(stream.Documents[0].RootNode);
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
                    FlattenInto(pair.Value, child, result);
                }

                break;
            case YamlSequenceNode sequence:
                for (int index = 0; index < sequence.Children.Count; index++)
                {
                    FlattenInto(sequence.Children[index], prefix + "[" + index.ToString(CultureInfo.InvariantCulture) + "]", result);
                }

                break;
            default:
                result[prefix] = ((YamlScalarNode)node).Value ?? string.Empty;
                break;
        }

        return result;
    }

    private static void FlattenInto(YamlNode node, string prefix, Dictionary<string, string> result)
    {
        foreach ((string key, string value) in Flatten(node, prefix))
        {
            result[key] = value;
        }
    }
}
