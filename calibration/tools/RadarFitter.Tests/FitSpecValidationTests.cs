using System;
using System.Collections.Generic;
using System.Globalization;
using Xunit;

namespace RadarFitter.Tests;

public sealed class FitSpecValidationTests
{
    [Fact]
    public void UnderdeterminedSpec_IsFlaggedAndWarned()
    {
        FitSpec twoParamsOneAnchor = FitSpecLoader.Parse(MiniSpecs.Detection(74080.0), "underdetermined.fit.yaml");
        Assert.True(twoParamsOneAnchor.IsUnderdetermined);
        string warning = Assert.Single(twoParamsOneAnchor.Warnings);
        Assert.StartsWith("underdetermined:", warning, StringComparison.Ordinal);
        Assert.Contains("2 parameters", warning, StringComparison.Ordinal);
        Assert.Contains("1 anchors", warning, StringComparison.Ordinal);

        FitSpec oneParamOneAnchor = FitSpecLoader.Parse(MiniSpecs.SingleParameterDetection(74080.0), "determined.fit.yaml");
        Assert.False(oneParamOneAnchor.IsUnderdetermined);
        Assert.Empty(oneParamOneAnchor.Warnings);
    }

    [Fact]
    public void UnknownWrongTypedAndOutOfRangeValues_AreRejected()
    {
        string valid = MiniSpecs.Detection(74080.0);
        (string Label, string Yaml, string Fragment)[] cases =
        [
            ("unknown top-level key", valid.Replace("trials: 20", "trials: 20\nbogus_top_key: 1", StringComparison.Ordinal), "bogus_top_key"),
            ("unknown optimizer key", valid.Replace("  tolerance: 1.0e-4", "  tolerance: 1.0e-4\n  bogus_optimizer_key: 1", StringComparison.Ordinal), "bogus_optimizer_key"),
            ("unknown parameter key", valid.Replace("    min: 1.2", "    min: 1.2\n    bogus_param_key: 1", StringComparison.Ordinal), "bogus_param_key"),
            ("unknown anchor key", valid.Replace("    weight: 1.0", "    weight: 1.0\n    bogus_anchor_key: 1", StringComparison.Ordinal), "bogus_anchor_key"),
            ("missing target_pd", valid.Replace("    target_pd: 0.50\n", string.Empty, StringComparison.Ordinal), "target_pd"),
            ("wrong type trials", valid.Replace("trials: 20", "trials: many", StringComparison.Ordinal), "trials"),
            ("wrong type target_pd", valid.Replace("    target_pd: 0.50", "    target_pd: half", StringComparison.Ordinal), "target_pd"),
            ("zero weight", valid.Replace("    weight: 1.0", "    weight: 0.0", StringComparison.Ordinal), "weight"),
            ("expected range outside bracket", valid.Replace("expected_range_m: 74080", "expected_range_m: 200000", StringComparison.Ordinal), "expected_range_m"),
            ("non-positive range minimum", valid.Replace("range_min_m: 5000.0", "range_min_m: 0.0", StringComparison.Ordinal), "range_min_m"),
            ("probability above one", valid.Replace("    target_pd: 0.50", "    target_pd: 1.5", StringComparison.Ordinal), "target_pd"),
            ("malformed anchor id", valid.Replace("id: look-up-detection", "id: bad id!", StringComparison.Ordinal), "id"),
            ("duplicate parameter path", valid.Replace("- path: receiver.noise_figure_lin", "- path: waveform.system_loss_lin", StringComparison.Ordinal), "duplicate"),
            ("duplicate leading-zero profile path", valid.Replace("- path: waveform.system_loss_lin", "- path: mode_profiles[00].waveform.system_loss_lin", StringComparison.Ordinal).Replace("- path: receiver.noise_figure_lin", "- path: mode_profiles[0].waveform.system_loss_lin", StringComparison.Ordinal), "duplicate"),
            ("unknown anchor kind", valid.Replace("kind: detection_range", "kind: magic_range", StringComparison.Ordinal), "kind"),
            ("unknown geometry", valid.Replace("geometry: look_up", "geometry: sideways", StringComparison.Ordinal), "geometry"),
            ("non-finite aspect", valid.Replace("target_aspect_deg: 0.0", "target_aspect_deg: .nan", StringComparison.Ordinal), "target_aspect_deg"),
            ("track maneuver on detection anchor", valid.Replace("    weight: 1.0", "    target_maneuver_g: 5.0\n    weight: 1.0", StringComparison.Ordinal), "target_maneuver_g"),
        ];

        var problems = new List<string>();
        foreach ((string label, string yaml, string fragment) in cases)
        {
            try
            {
                FitSpecLoader.Parse(yaml, "invalid.fit.yaml");
                problems.Add($"{label}: no FitSpecException was thrown");
            }
            catch (FitSpecException error)
            {
                if (!error.Message.Contains(fragment, StringComparison.Ordinal))
                {
                    problems.Add($"{label}: expected error mentioning '{fragment}', got: {error.Message}");
                }
            }
        }

        Assert.True(problems.Count == 0, string.Join(" || ", problems));
    }

    [Fact]
    public void FirmTrackAnchor_RejectsSwerlingCase()
    {
        string yaml = $$"""
            radar_yaml: {{TestPaths.ToYamlPath(TestPaths.ColdWarRadarYaml)}}
            config_root: {{TestPaths.ToYamlPath(TestPaths.ConfigRoot)}}
            seed: 123456789
            trials: 12
            parameters:
              - path: waveform.system_loss_lin
                min: 1.2
                max: 6.0
            anchors:
              - id: firm-track
                kind: firm_track_range
                radar_mode: rws
                geometry: look_up
                radar_alt_m: 6000.0
                target_alt_m: 5000.0
                target_rcs_m2: 5.0
                target_speed_mps: 250.0
                target_aspect_deg: 0.0
                swerling_case: 3
                max_scan_time_s: 4.0
                required_firm_fraction: 0.8
                expected_range_m: 50000.0
                range_min_m: 5000.0
                range_max_m: 120000.0
                tolerance_m: 3000.0
                weight: 1.0
            """;

        FitSpecException error = Assert.Throws<FitSpecException>(() => FitSpecLoader.Parse(yaml, "firm-swerling.fit.yaml"));
        Assert.Contains("swerling_case", error.Message, StringComparison.Ordinal);
    }

    [Fact]
    public void LossFormulas_MatchEqualityAndOneSidedTargets()
    {
        FitSpec detection = FitSpecLoader.Parse(MiniSpecs.Detection(74080.0, toleranceM: 1500.0), "detection-loss.fit.yaml");
        FitAnchor equality = detection.Anchors[0];
        Assert.Equal(TargetBoundKind.Equality, equality.BoundKind);
        Assert.Equal(74080.0, equality.ConstraintValue, 9);
        Assert.Equal(2.0, equality.ComputeResidual(77080.0), 12);
        Assert.Equal(-0.5, equality.ComputeResidual(73330.0), 12);
        Assert.Equal(0.0, equality.ComputeResidual(74080.0), 12);
        Assert.Equal(1.0, equality.ComputeLoss(75580.0), 12);
        Assert.Equal(0.0, equality.ComputeLoss(74080.0), 12);
        Assert.Contains("74080", equality.FormatTarget(), StringComparison.Ordinal);
        Assert.Contains("m", equality.MetricUnit, StringComparison.Ordinal);

        FitSpec upper = FitSpecLoader.Parse(PdSpec("max_pd: 0.05\ntolerance_pd: 0.02", weight: 2.0), "pd-upper.fit.yaml");
        FitAnchor upperAnchor = upper.Anchors[0];
        Assert.Equal(TargetBoundKind.UpperBound, upperAnchor.BoundKind);
        Assert.Equal(0.05, upperAnchor.ConstraintValue, 12);
        Assert.Equal(0.0, upperAnchor.ComputeResidual(0.03), 12);
        Assert.Equal(0.0, upperAnchor.ComputeResidual(0.05), 12);
        Assert.Equal(0.5, upperAnchor.ComputeResidual(0.06), 12);
        Assert.Equal(8.0, upperAnchor.ComputeLoss(0.09), 12);
        Assert.Equal(0.0, upperAnchor.ComputeLoss(0.01), 12);
        Assert.Contains("0.05", upperAnchor.FormatTarget(), StringComparison.Ordinal);

        FitSpec lower = FitSpecLoader.Parse(PdSpec("min_pd: 0.80\ntolerance_pd: 0.10", weight: 1.5), "pd-lower.fit.yaml");
        FitAnchor lowerAnchor = lower.Anchors[0];
        Assert.Equal(TargetBoundKind.LowerBound, lowerAnchor.BoundKind);
        Assert.Equal(0.80, lowerAnchor.ConstraintValue, 12);
        Assert.Equal(0.0, lowerAnchor.ComputeResidual(0.90), 12);
        Assert.Equal(0.0, lowerAnchor.ComputeResidual(0.80), 12);
        Assert.Equal(1.0, lowerAnchor.ComputeResidual(0.70), 12);
        Assert.Equal(6.0, lowerAnchor.ComputeLoss(0.60), 12);
        Assert.Equal(0.0, lowerAnchor.ComputeLoss(0.85), 12);
    }

    [Fact]
    public void LogAndLinearScaling_RoundTripAndClamp()
    {
        var linear = new FitParameter { Path = "waveform.system_loss_lin", Min = 1.2, Max = 6.0, Scale = ParameterScale.Linear };
        Assert.Equal(1.2, linear.FromUnit(0.0), 12);
        Assert.Equal(6.0, linear.FromUnit(1.0), 12);
        Assert.Equal(3.6, linear.FromUnit(0.5), 12);
        Assert.Equal(1.2, linear.FromUnit(-3.0), 12);
        Assert.Equal(6.0, linear.FromUnit(3.0), 12);
        Assert.Equal(0.0, linear.ToUnit(1.2), 12);
        Assert.Equal(1.0, linear.ToUnit(6.0), 12);
        Assert.Equal(0.5, linear.ToUnit(3.6), 12);
        Assert.Equal(0.0, linear.ToUnit(0.1), 12);
        Assert.Equal(1.0, linear.ToUnit(100.0), 12);

        var log = new FitParameter { Path = "receiver.min_detectable_signal_w", Min = 1.0e-18, Max = 1.0e-12, Scale = ParameterScale.Log10 };
        Assert.True(Math.Abs(log.FromUnit(0.0) - 1.0e-18) <= 1.0e-33, "log unit 0 should map to the minimum 1e-18");
        Assert.True(Math.Abs(log.FromUnit(1.0) - 1.0e-12) <= 1.0e-27, "log unit 1 should map to the maximum 1e-12");
        Assert.True(Math.Abs(log.FromUnit(0.5) - 1.0e-15) <= 1.0e-27, "log midpoint should be the geometric mean 1e-15");
        Assert.True(Math.Abs(log.FromUnit(-2.0) - 1.0e-18) <= 1.0e-30, "negative unit must clamp to min");
        Assert.True(Math.Abs(log.FromUnit(2.0) - 1.0e-12) <= 1.0e-24, "unit above one must clamp to max");
        Assert.Equal(0.0, log.ToUnit(1.0e-18), 12);
        Assert.Equal(1.0, log.ToUnit(1.0e-12), 12);
        Assert.Equal(0.5, log.ToUnit(1.0e-15), 12);
        Assert.Equal(0.0, log.ToUnit(1.0e-25), 12);
        Assert.Equal(1.0, log.ToUnit(1.0e-3), 12);
        Assert.True(Math.Abs(log.FromUnit(log.ToUnit(3.0e-16)) - 3.0e-16) <= 3.0e-28, "log round trip");

        Assert.True(linear.IsAtBound(linear.Min));
        Assert.True(linear.IsAtBound(linear.Max));
        Assert.False(linear.IsAtBound(3.6));
        Assert.Equal("min", linear.BoundSide(linear.Min));
        Assert.Equal("max", linear.BoundSide(linear.Max));
        Assert.Null(linear.BoundSide(3.6));
        Assert.Equal("min", linear.BoundSide(0.5));
        Assert.Equal("max", linear.BoundSide(99.0));
        Assert.True(log.IsAtBound(1.0e-18 * (1.0 + 1.0e-9)));
        Assert.True(log.IsAtBound(1.0e-12 * (1.0 - 1.0e-9)));
        Assert.False(log.IsAtBound(1.0e-15));
        Assert.Equal("min", log.BoundSide(1.0e-18 * 0.5));
        Assert.Equal("max", log.BoundSide(1.0e-12 * 2.0));
    }

    private static string PdSpec(string constraintYaml, double weight)
    {
        return $$"""
            radar_yaml: {{TestPaths.ToYamlPath(TestPaths.ColdWarRadarYaml)}}
            config_root: {{TestPaths.ToYamlPath(TestPaths.ConfigRoot)}}
            seed: 123456789
            trials: 20
            parameters:
              - path: waveform.system_loss_lin
                min: 1.2
                max: 6.0
            anchors:
              - id: pd-at-range
                kind: pd_at_range
                radar_mode: rws
                geometry: look_up
                radar_alt_m: 6000.0
                target_alt_m: 9000.0
                target_rcs_m2: 5.0
                target_speed_mps: 250.0
                target_aspect_deg: 0.0
                range_m: 30000.0
                {{constraintYaml.Replace("\n", "\n    ", StringComparison.Ordinal)}}
                weight: {{weight.ToString("R", CultureInfo.InvariantCulture)}}
            """;
    }
}
