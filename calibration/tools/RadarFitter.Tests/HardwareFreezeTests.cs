using System;
using System.IO;
using SimCore.Contracts;
using Xunit;

namespace RadarFitter.Tests;

public sealed class HardwareFreezeTests
{
    [Theory]
    [InlineData("waveform.peak_power_w")]
    [InlineData("aperture.antenna.mainlobe_gain_lin")]
    [InlineData("waveform.center_frequency_hz")]
    [InlineData("receiver.bandwidth_hz")]
    [InlineData("aperture.bar_count")]
    [InlineData("waveform.pulse_width_s")]
    [InlineData("mode_profiles[0].waveform.peak_power_w")]
    public void HardwareFreeze_RejectsFrozenFields(string path)
    {
        string yaml = MiniSpecs.OneParameter(path, 1.0, 10.0);
        FitSpecException error = Assert.Throws<FitSpecException>(() => FitSpecLoader.Parse(yaml, "hardware.fit.yaml"));
        Assert.Contains("hardware freeze", error.Message, StringComparison.Ordinal);
        Assert.Contains(path, error.Message, StringComparison.Ordinal);
    }

    [Fact]
    public void HardwareOverride_RequiresExplicitFlag_AndPatchesFrozenFields()
    {
        string peakSpecYaml = MiniSpecs.OneParameter("waveform.peak_power_w", 10000.0, 200000.0);
        FitSpecException error = Assert.Throws<FitSpecException>(() => FitSpecLoader.Parse(peakSpecYaml, "peak.fit.yaml"));
        Assert.Contains("peak_power_w", error.Message, StringComparison.Ordinal);

        FitSpec peakSpec = FitSpecLoader.Parse(peakSpecYaml, "peak.fit.yaml", allowHardwareOverride: true);
        Assert.True(peakSpec.AllowHardwareOverride);
        string peakWarning = Assert.Single(peakSpec.Warnings);
        Assert.Contains("hardware override enabled", peakWarning, StringComparison.Ordinal);
        Assert.Contains("waveform.peak_power_w", peakWarning, StringComparison.Ordinal);

        RadarSource peakSource = RadarSource.Load(peakSpec);
        double[] peakInitial = peakSource.ReadInitialValues(peakSpec.Parameters);
        Assert.Equal(50000.0, Assert.Single(peakInitial), 9);
        double[] peakChanged = [60000.0];
        CandidateRadar peakCandidate = peakSource.BuildCandidate(peakSpec.Parameters, peakChanged);
        Assert.Equal(60000.0, peakCandidate.Definition.Waveform.PeakPowerW, 9);
        Assert.True(peakCandidate.Pack.Length > 0);

        string gainSpecYaml = MiniSpecs.OneParameter("aperture.antenna.mainlobe_gain_lin", 500.0, 5000.0);
        FitSpec gainSpec = FitSpecLoader.Parse(gainSpecYaml, "gain.fit.yaml", allowHardwareOverride: true);
        RadarSource gainSource = RadarSource.Load(gainSpec);
        double[] gainInitial = gainSource.ReadInitialValues(gainSpec.Parameters);
        Assert.Equal(2000.0, Assert.Single(gainInitial), 9);
        double[] gainChanged = [2500.0];
        CandidateRadar gainCandidate = gainSource.BuildCandidate(gainSpec.Parameters, gainChanged);
        Assert.Equal(2500.0, gainCandidate.Definition.Aperture.Antenna.MainlobeGainLin, 9);
    }

    [Theory]
    [InlineData("front_end.cfar_reference_cells_half_n")]
    [InlineData("front_end.non_coherent_integrations_n")]
    [InlineData("front_end.bypass_coherent_filter")]
    [InlineData("ccm.bypass_ccm_gates")]
    [InlineData("tracker.not_a_real_field")]
    [InlineData("waveform.not_a_real_field")]
    [InlineData("tracker.imm.not_a_real_field")]
    public void NonTunableOrUnknownFields_AreRejected(string path)
    {
        string yaml = MiniSpecs.OneParameter(path, 1.0, 10.0);
        // FitSpec rejects unknown waveform/tracker fields while parsing; non-tunable, non-numeric,
        // and unknown tracker.imm leaves are rejected when RadarSource binds them to the radar asset.
        string? message = null;
        try
        {
            FitSpec spec = FitSpecLoader.Parse(yaml, "non-tunable.fit.yaml");
            RadarSource.Load(spec);
        }
        catch (FitSpecException error)
        {
            message = error.Message;
        }

        Assert.NotNull(message);
        Assert.True(
            message!.Contains("not an allowed", StringComparison.Ordinal)
                || message.Contains("not a continuous numeric tunable", StringComparison.Ordinal)
                || message.Contains("unknown tracker.imm field", StringComparison.Ordinal),
            $"expected a tunable-allowlist rejection, got: {message}");
    }

    [Fact]
    public void AlphaBetaGains_AreOnlyValidForAlphaBetaTrackers()
    {
        string immYaml = MiniSpecs.OneParameter("tracker.alpha_gain", 0.1, 0.9);
        FitSpec immSpec = FitSpecLoader.Parse(immYaml, "alpha-gain-imm.fit.yaml");
        FitSpecException error = Assert.Throws<FitSpecException>(() => RadarSource.Load(immSpec));
        Assert.Contains("alpha_beta", error.Message, StringComparison.Ordinal);

        using var temp = new TempDirectory();
        string radarText = File.ReadAllText(TestPaths.ColdWarRadarYaml);
        int trackerStart = radarText.IndexOf("\ntracker:\n", StringComparison.Ordinal);
        Assert.True(trackerStart > 0, "fixture assumption: cold-war radar has a top-level tracker mapping");
        string alphaBetaTracker =
            "tracker:\n" +
            "  kind: alpha_beta\n" +
            "  init_m: 2\n" +
            "  init_n: 9\n" +
            "  coast_threshold_s: 2.0\n" +
            "  drop_threshold_s: 5.0\n" +
            "  gate_gamma: 25.0\n" +
            "  default_angle_range_m: 100000.0\n" +
            "  accel_decay_tau_s: 1.5\n" +
            "  alpha_gain: 0.55\n" +
            "  beta_gain: 0.22\n";
        string alphaRadarPath = temp.Write("alpha-beta-radar.yaml", radarText[..(trackerStart + 1)] + alphaBetaTracker);

        string alphaYaml = MiniSpecs.OneParameter("tracker.alpha_gain", 0.1, 0.9, radarYaml: alphaRadarPath);
        FitSpec alphaSpec = FitSpecLoader.Parse(alphaYaml, "alpha-gain.fit.yaml");
        RadarSource alphaSource = RadarSource.Load(alphaSpec);
        double[] alphaInitial = alphaSource.ReadInitialValues(alphaSpec.Parameters);
        Assert.Equal(0.55, Assert.Single(alphaInitial), 12);
        CandidateRadar alphaCandidate = alphaSource.BuildCandidate(alphaSpec.Parameters, [0.65]);
        Assert.Equal(RadarTrackerKind.AlphaBeta, alphaCandidate.Definition.Tracker.Kind);
        Assert.Equal(0.65, alphaCandidate.Definition.Tracker.AlphaGain, 12);
        Assert.Equal(0.22, alphaCandidate.Definition.Tracker.BetaGain, 12);
    }

    [Fact]
    public void FrontEndAndCcmContinuousFields_AutoCreateWithLegacyDefaults()
    {
        string yaml = $$"""
            radar_yaml: {{TestPaths.ToYamlPath(TestPaths.ColdWarRadarYaml)}}
            config_root: {{TestPaths.ToYamlPath(TestPaths.ConfigRoot)}}
            seed: 123456789
            trials: 20
            parameters:
              - path: front_end.mlc_notch_half_width_mps
                min: 5.0
                max: 50.0
                scale: linear
              - path: ccm.slb_guard_ratio_lin
                min: 1.0
                max: 10.0
                scale: linear
            anchors:
              - id: pd-single
                kind: pd_at_range
                radar_mode: rws
                geometry: look_up
                radar_alt_m: 6000.0
                target_alt_m: 9000.0
                target_rcs_m2: 5.0
                target_speed_mps: 250.0
                target_aspect_deg: 0.0
                range_m: 30000.0
                expected_pd: 0.5
                tolerance_pd: 0.1
            """;
        FitSpec spec = FitSpecLoader.Parse(yaml, "front-end-ccm.fit.yaml");
        Assert.True(spec.IsUnderdetermined);
        RadarSource source = RadarSource.Load(spec);
        double[] initial = source.ReadInitialValues(spec.Parameters);
        Assert.Equal(2, initial.Length);
        Assert.Equal(25.0, initial[0], 12);
        Assert.Equal(4.0, initial[1], 12);

        CandidateRadar candidate = source.BuildCandidate(spec.Parameters, [31.0, 6.5]);
        Assert.Equal(31.0, candidate.Definition.FrontEnd.MlcNotchHalfWidthMps, 12);
        Assert.Equal(6.5, candidate.Definition.Ccm.SlbGuardRatioLin, 12);
        // Siblings that were not tuned keep the legacy radar defaults.
        Assert.Equal(1.0e-3, candidate.Definition.FrontEnd.LookDownClutterSigma0Lin, 15);
        Assert.Equal(0.01, candidate.Definition.Ccm.SlcNullDepthLin, 15);
    }
}
