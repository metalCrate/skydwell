using System;
using System.IO;
using Xunit;

namespace RadarFitter.Tests;

public sealed class ModularConfigTests
{
    private const string WaveformComponent = """
        component: rf_waveform
        spec:
          band: x
          kind: pulse_doppler_mprf
          coherence: coherent_pulse_doppler
          prf_regime: mprf
          polarization: horizontal
          eccm_flags: [slb]
          center_frequency_hz: 9500000000.0
          bandwidth_hz: 2000000.0
          prf_hz: 15000.0
          pulse_width_s: 0.000002
          hop_set_size: 1
          peak_power_w: 40000.0
          system_loss_lin: 1.8
        """;

    private const string ReceiverComponent = """
        component: rf_receiver
        spec:
          role: two_way_radar
          passband: x
          coherence: coherent_pulse_doppler
          angle_tracker: monopulse
          steering: msa
          polarization: horizontal
          eccm_flags: [slb]
          center_frequency_hz: 9500000000.0
          bandwidth_hz: 2000000.0
          noise_figure_lin: 3.0
          min_detectable_signal_w: 1.0e-17
          system_loss_lin: 1.8
          antenna:
            mainlobe_gain_lin: 2000.0
            sidelobe_gain_lin: 0.5
            half_beamwidth_rad: 0.04
        """;

    private const string FrontEndComponent = """
        component: rf_front_end
        spec:
          false_alarm_probability_pfa: 1.0e-6
          cfar_reference_cells_half_n: 8
          non_coherent_integrations_n: 1
          mlc_notch_half_width_mps: 22.0
          blind_speed_half_width_mps: 5.0
          monopulse_slope_km: 1.6
          glint_factor: 0.25
          look_down_clutter_sigma0_lin: 0.002
          chaff_in_cell_rcs_m2: 0.0
          origin_altitude_m: 0.0
        """;

    private const string ModularRadar = """
        role: radar
        aperture:
          steering: msa
          angle_tracker: monopulse
          antenna:
            mainlobe_gain_lin: 2000.0
            sidelobe_gain_lin: 0.5
            half_beamwidth_rad: 0.04
          azimuth_half_width_rad: 1.0471975511965976
          elevation_half_width_rad: 0.0
          bar_count: 1
          mechanical_slew_rate_radps: 0.5
          dwell_budget_s_per_sec: 0.9
          total_tr_modules: 1
          nominal_dwell_s: 0.01
          ram_dwell_s: 0.004
          search_rate_hz: 20.0
          track_rate_hz: 20.0
          terminal_stt_rate_hz: 30.0
        waveform:
          ref: components/waveform.yaml
          override:
            system_loss_lin: 2.2
        receiver:
          role: two_way_radar
          passband: x
          coherence: coherent_pulse_doppler
          angle_tracker: monopulse
          steering: msa
          polarization: horizontal
          eccm_flags: [slb]
          center_frequency_hz: 9500000000.0
          bandwidth_hz: 2000000.0
          noise_figure_lin: 3.0
          min_detectable_signal_w: 1.0e-17
          system_loss_lin: 1.8
          antenna:
            mainlobe_gain_lin: 2000.0
            sidelobe_gain_lin: 0.5
            half_beamwidth_rad: 0.04
        tracker:
          init_m: 2
          init_n: 9
          coast_threshold_s: 2.0
          drop_threshold_s: 5.0
          gate_gamma: 25.0
          default_angle_range_m: 100000.0
          accel_decay_tau_s: 1.5
          imm:
            cv_process_noise_m2ps3: 2.0
            ca_process_noise_m2ps5: 100.0
            transition_cv_to_cv: 0.96
            transition_ca_to_ca: 0.92
            initial_vel_sigma_mps: 40.0
            initial_accel_sigma_mps2: 20.0
        mode_profiles:
          - radar_mode: rws
            waveform:
              ref: components/waveform.yaml
              override:
                prf_hz: 10000.0
            receiver:
              ref: components/receiver.yaml
            front_end:
              ref: components/frontend.yaml
            ccm:
              slb_guard_ratio_lin: 4.0
              slc_null_depth_lin: 0.01
              leading_edge_range_gate_m: 75.0
              range_rate_consistency_tol_mps: 20.0
              conical_scan_am_sensitivity_rad: 0.1
              cross_eye_angle_scale_rad: 0.05
              cross_eye_phase_anomaly_tol_rad: 0.1
              bypass_ccm_gates: false
        """;

    private const string ModularSpec = """
        radar_yaml: configs/radars/modular.yaml
        config_root: configs
        seed: 42
        trials: 10
        parameters:
          - path: waveform.system_loss_lin
            min: 1.2
            max: 6.0
          - path: receiver.noise_figure_lin
            min: 1.6
            max: 8.0
          - path: mode_profiles[0].waveform.system_loss_lin
            min: 1.2
            max: 6.0
          - path: mode_profiles[0].receiver.noise_figure_lin
            min: 1.6
            max: 8.0
          - path: front_end.mlc_notch_half_width_mps
            min: 5.0
            max: 50.0
          - path: ccm.slb_guard_ratio_lin
            min: 1.0
            max: 10.0
          - path: mode_profiles[0].front_end.mlc_notch_half_width_mps
            min: 5.0
            max: 50.0
        anchors:
          - id: modular-pd
            kind: pd_at_range
            radar_mode: rws
            geometry: look_up
            radar_alt_m: 6000.0
            target_alt_m: 9000.0
            range_m: 30000.0
            target_rcs_m2: 5.0
            target_speed_mps: 250.0
            expected_pd: 0.5
            tolerance_pd: 0.05
        """;

    private static (FitSpec Spec, RadarSource Source) BuildModular(TempDirectory temp)
    {
        temp.Write("configs/components/waveform.yaml", WaveformComponent);
        temp.Write("configs/components/receiver.yaml", ReceiverComponent);
        temp.Write("configs/components/frontend.yaml", FrontEndComponent);
        temp.Write("configs/radars/modular.yaml", ModularRadar);
        string specPath = temp.Write("modular.fit.yaml", ModularSpec);
        FitSpec spec = FitSpecLoader.Load(specPath, baseDirectory: temp.Path);
        return (spec, RadarSource.Load(spec));
    }

    [Fact]
    public void ModularRadar_ResolvesRefsOverridesAndModeProfiles()
    {
        using var temp = new TempDirectory();
        (FitSpec spec, RadarSource source) = BuildModular(temp);

        Assert.Equal(Path.Combine(temp.Path, "configs", "radars", "modular.yaml"), spec.RadarYamlPath);
        Assert.Equal(Path.Combine(temp.Path, "configs"), spec.ConfigRootPath);
        Assert.Equal(1, source.ModeProfileCount);
        Assert.True(spec.IsUnderdetermined);

        double[] initial = source.ReadInitialValues(spec.Parameters);
        Assert.Equal(7, initial.Length);
        Assert.Equal(2.2, initial[0], 12);   // base waveform override wins over component spec
        Assert.Equal(3.0, initial[1], 12);   // inline base receiver
        Assert.Equal(1.8, initial[2], 12);   // profile waveform from referenced component
        Assert.Equal(3.0, initial[3], 12);   // profile receiver from referenced component
        Assert.Equal(25.0, initial[4], 12);  // base front_end missing: legacy radar default, auto-created
        Assert.Equal(4.0, initial[5], 12);   // base ccm missing: legacy radar default, auto-created
        Assert.Equal(22.0, initial[6], 12);  // profile front_end from referenced component

        double[] changed = [2.9, 4.1, 3.3, 5.2, 12.5, 7.5, 31.0];
        CandidateRadar candidate = source.BuildCandidate(spec.Parameters, changed);
        Assert.Equal(2.9, candidate.Definition.Waveform.SystemLossLin, 12);
        Assert.Equal(4.1, candidate.Definition.Receiver.NoiseFigureLin, 12);
        Assert.Equal(12.5, candidate.Definition.FrontEnd.MlcNotchHalfWidthMps, 12);
        Assert.Equal(7.5, candidate.Definition.Ccm.SlbGuardRatioLin, 12);
        Assert.Equal(1, candidate.Definition.ModeProfiles.Length);

        var profile = candidate.Definition.ModeProfiles[0];
        Assert.Equal(3.3, profile.Waveform.SystemLossLin, 12);
        Assert.Equal(5.2, profile.Receiver.NoiseFigureLin, 12);
        Assert.Equal(31.0, profile.FrontEnd.MlcNotchHalfWidthMps, 12);
        Assert.Equal(40000.0, profile.Waveform.PeakPowerW, 9);
        Assert.Equal(10000.0, profile.Waveform.PrfHz, 9);
        Assert.True(candidate.Pack.Length > 0);
    }

    [Fact]
    public void ModularRadar_RejectsWrongComponentType()
    {
        using var temp = new TempDirectory();
        temp.Write("configs/components/waveform.yaml", WaveformComponent);
        temp.Write("configs/components/receiver.yaml", ReceiverComponent);
        temp.Write("configs/components/frontend.yaml", FrontEndComponent);
        string wrong = ModularRadar.Replace(
            "ref: components/waveform.yaml",
            "ref: components/receiver.yaml",
            StringComparison.Ordinal);
        Assert.NotEqual(ModularRadar, wrong);
        temp.Write("configs/radars/modular.yaml", wrong);
        string specPath = temp.Write("modular.fit.yaml", ModularSpec);
        FitSpec spec = FitSpecLoader.Load(specPath, baseDirectory: temp.Path);
        FitSpecException error = Assert.Throws<FitSpecException>(() => RadarSource.Load(spec));
        Assert.Contains("rf_waveform", error.Message, StringComparison.Ordinal);
        Assert.Contains("rf_receiver", error.Message, StringComparison.Ordinal);
    }

    [Fact]
    public void ModularRadar_RejectsReferenceEscapingConfigRoot()
    {
        using var temp = new TempDirectory();
        temp.Write("outside.yaml", WaveformComponent);
        temp.Write("configs/components/receiver.yaml", ReceiverComponent);
        temp.Write("configs/components/frontend.yaml", FrontEndComponent);
        string escaping = ModularRadar.Replace(
            "ref: components/waveform.yaml",
            "ref: ../outside.yaml",
            StringComparison.Ordinal);
        Assert.NotEqual(ModularRadar, escaping);
        temp.Write("configs/radars/modular.yaml", escaping);
        string specPath = temp.Write("modular.fit.yaml", ModularSpec);
        FitSpec spec = FitSpecLoader.Load(specPath, baseDirectory: temp.Path);
        Assert.Throws<FitSpecException>(() => RadarSource.Load(spec));
    }
}
