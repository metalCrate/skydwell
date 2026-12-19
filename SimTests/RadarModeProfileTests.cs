using System;
using System.Buffers.Binary;
using System.Collections.Generic;
using System.IO;
using System.Security.Cryptography;
using System.Text;
using SimCli;
using SimCore;
using SimCore.Contracts;
using Xunit;

namespace SimTests;

/// <summary>
/// Radar mode profiles: YAML/binary section 21 round-trip, modular component composition,
/// strict negative/corruption rejection, C# validation, runtime PRF/processing selection,
/// physical blind-speed and override behavior, snapshot/hash parity and warmed zero allocation.
/// </summary>
public sealed class RadarModeProfileTests
{
    private const double Dt = 1.0 / 120.0;
    private const int HeaderSize = 20;
    private const int SectionHeaderSize = 12;
    private const int ModeProfilesSectionId = 21;
    private const int TrackerSectionId = 20;
    private const int WaveformBytes = 102;
    private const int ReceiverBytes = 77;
    private const int FrontEndBytes = 74;
    private const int CcmBytes = 57;
    private const int ProfileFixedBytes = 2 + WaveformBytes;
    private const int CountOffset = 0;
    private const int Profile0Start = 1;
    private const int Profile1Start = Profile0Start + ProfileFixedBytes;
    private const int Profile2Start = Profile1Start + ProfileFixedBytes;
    private const int Profile0WaveformStart = Profile0Start + 2;
    private const int Profile1WaveformStart = Profile1Start + 2;
    private const int Profile2WaveformStart = Profile2Start + 2;
    private const int Profile2ReceiverStart = Profile2WaveformStart + WaveformBytes;
    private const int Profile2FrontEndStart = Profile2ReceiverStart + ReceiverBytes;
    private const int Profile2CcmStart = Profile2FrontEndStart + FrontEndBytes;
    private const int ApgPayloadBytes = Profile2CcmStart + CcmBytes;

    private const string RadarKey = "test/mode-profile-radar.simdef";
    private const string PlatformKey = "test/mode-profile-platform.simdef";
    private const string AirKey = "standard-atmosphere.simdef";
    private const string TerrainKey = "flat-grass.simdef";
    private const string TargetKey = "reference/cold-war/mprf-fighter.simdef";
    private const string ColdWarRadarKey = "reference/cold-war/mprf-fighter-radar.simdef";
    private const string AesaRadarKey = "reference/modern/aesa-radar.simdef";

    private const string ApertureFields = """
        steering: msa
        angle_tracker: monopulse
        antenna:
          mainlobe_gain_lin: 4000.0
          sidelobe_gain_lin: 0.5
          half_beamwidth_rad: 0.6
        azimuth_half_width_rad: 1.0471975511965976
        elevation_half_width_rad: 0.5235987755982988
        bar_count: 1
        mechanical_slew_rate_radps: 2.0
        dwell_budget_s_per_sec: 1.0
        total_tr_modules: 1000
        nominal_dwell_s: 0.008
        ram_dwell_s: 0.004
        search_rate_hz: 15.0
        track_rate_hz: 30.0
        terminal_stt_rate_hz: 60.0
        """;

    private const string MprfWaveformFields = """
        band: x
        kind: pulse_doppler_mprf
        coherence: coherent_pulse_doppler
        prf_regime: mprf
        polarization: horizontal
        eccm_flags: [slb, slc, leading_edge, range_doppler_consistency]
        center_frequency_hz: 10000000000.0
        bandwidth_hz: 200000.0
        prf_hz: 15000.0
        pulse_width_s: 0.000002
        hop_set_size: 4
        peak_power_w: 25000.0
        system_loss_lin: 1.5
        """;

    private const string LprfWaveformFields = """
        band: x
        kind: pulse_doppler_lprf
        coherence: coherent_pulse_doppler
        prf_regime: lprf
        polarization: horizontal
        eccm_flags: [slb]
        center_frequency_hz: 10000000000.0
        bandwidth_hz: 1000000.0
        prf_hz: 2000.0
        pulse_width_s: 0.000005
        hop_set_size: 1
        peak_power_w: 20000.0
        system_loss_lin: 1.6
        """;

    private const string HprfWaveformFields = """
        band: x
        kind: pulse_doppler_hprf
        coherence: coherent_pulse_doppler
        prf_regime: hprf
        polarization: horizontal
        eccm_flags: [slb]
        center_frequency_hz: 10000000000.0
        bandwidth_hz: 500000.0
        prf_hz: 60000.0
        pulse_width_s: 0.000001
        hop_set_size: 2
        peak_power_w: 22000.0
        system_loss_lin: 1.5
        """;

    private const string CwWaveformFields = """
        band: x
        kind: continuous_wave
        coherence: coherent_pulse_doppler
        prf_regime: cw
        polarization: horizontal
        eccm_flags: []
        center_frequency_hz: 10000000000.0
        bandwidth_hz: 100000.0
        prf_hz: 0.0
        pulse_width_s: 0.0
        hop_set_size: 1
        peak_power_w: 10000.0
        system_loss_lin: 1.5
        """;

    private const string SttMprfWaveformFields = """
        band: x
        kind: pulse_doppler_mprf
        coherence: coherent_pulse_doppler
        prf_regime: mprf
        polarization: horizontal
        eccm_flags: [slb, slc, leading_edge, range_doppler_consistency]
        center_frequency_hz: 10000000000.0
        bandwidth_hz: 250000.0
        prf_hz: 15000.0
        pulse_width_s: 0.000002
        hop_set_size: 4
        peak_power_w: 24000.0
        system_loss_lin: 1.55
        """;

    private const string BaseReceiverFields = """
        role: two_way_radar
        passband: x
        coherence: coherent_pulse_doppler
        angle_tracker: monopulse
        steering: msa
        polarization: horizontal
        eccm_flags: [slb, slc, leading_edge, range_doppler_consistency]
        center_frequency_hz: 10000000000.0
        bandwidth_hz: 200000.0
        noise_figure_lin: 2.5
        min_detectable_signal_w: 1e-14
        system_loss_lin: 1.5
        antenna:
          mainlobe_gain_lin: 4000.0
          sidelobe_gain_lin: 0.5
          half_beamwidth_rad: 0.6
        """;

    private const string SttReceiverFields = """
        role: two_way_radar
        passband: x
        coherence: coherent_pulse_doppler
        angle_tracker: monopulse
        steering: msa
        polarization: horizontal
        eccm_flags: [slb, slc]
        center_frequency_hz: 10000000000.0
        bandwidth_hz: 250000.0
        noise_figure_lin: 2.2
        min_detectable_signal_w: 5e-15
        system_loss_lin: 1.4
        antenna:
          mainlobe_gain_lin: 4200.0
          sidelobe_gain_lin: 0.4
          half_beamwidth_rad: 0.55
        """;

    private const string AcmReceiverFields = """
        role: two_way_radar
        passband: x
        coherence: coherent_pulse_doppler
        angle_tracker: monopulse
        steering: msa
        polarization: horizontal
        eccm_flags: [slb, slc, leading_edge, range_doppler_consistency]
        center_frequency_hz: 10000000000.0
        bandwidth_hz: 200000.0
        noise_figure_lin: 2.5
        min_detectable_signal_w: 1.0
        system_loss_lin: 1.5
        antenna:
          mainlobe_gain_lin: 4000.0
          sidelobe_gain_lin: 0.5
          half_beamwidth_rad: 0.6
        """;

    private const string SttFrontEndFields = """
        false_alarm_probability_pfa: 5e-7
        cfar_reference_cells_half_n: 6
        non_coherent_integrations_n: 2
        mlc_notch_half_width_mps: 20.0
        blind_speed_half_width_mps: 4.0
        monopulse_slope_km: 1.8
        glint_factor: 0.2
        look_down_clutter_sigma0_lin: 0.0005
        chaff_in_cell_rcs_m2: 0.1
        origin_altitude_m: 100.0
        bypass_coherent_filter: false
        bypass_cfar_threshold: false
        """;

    private const string SttCcmFields = """
        slb_guard_ratio_lin: 3.5
        slc_null_depth_lin: 0.02
        leading_edge_range_gate_m: 60.0
        range_rate_consistency_tol_mps: 35.0
        conical_scan_am_sensitivity_rad: 0.12
        cross_eye_angle_scale_rad: 0.04
        cross_eye_phase_anomaly_tol_rad: 0.25
        bypass_ccm_gates: false
        """;

    private const string TrackerFields = """
        init_m: 2
        init_n: 3
        coast_threshold_s: 2.0
        drop_threshold_s: 5.0
        gate_gamma: 500.0
        default_angle_range_m: 30000.0
        accel_decay_tau_s: 1.5
        imm:
          cv_process_noise_m2ps3: 2.0
          ca_process_noise_m2ps5: 400.0
          transition_cv_to_cv: 0.96
          transition_ca_to_ca: 0.92
          initial_vel_sigma_mps: 30.0
          initial_accel_sigma_mps2: 15.0
        """;

    private const string BaseStageYaml = """
        front_end:
          false_alarm_probability_pfa: 2e-6
          cfar_reference_cells_half_n: 7
          non_coherent_integrations_n: 1
          mlc_notch_half_width_mps: 22.0
          blind_speed_half_width_mps: 6.0
          monopulse_slope_km: 1.7
          glint_factor: 0.3
          look_down_clutter_sigma0_lin: 0.0008
          chaff_in_cell_rcs_m2: 0.05
          origin_altitude_m: 250.0
        ccm:
          slb_guard_ratio_lin: 4.5
          slc_null_depth_lin: 0.03
          leading_edge_range_gate_m: 80.0
          range_rate_consistency_tol_mps: 42.0
          conical_scan_am_sensitivity_rad: 0.09
          cross_eye_angle_scale_rad: 0.06
          cross_eye_phase_anomaly_tol_rad: 0.35
          bypass_ccm_gates: false
        """;

    private const string ChaffYaml = """
        role: ballistic
        kind: chaff
        mass_kg: 0.2
        caliber_m: 0.05
        dispersion_rad: 0.0
        cd_curve:
          - [0.0, 1.2]
          - [2.0, 1.2]
        decoy:
          bloom_time_s: 0.1
          bloom_area_multiplier: 15.0
          burn_time_s: 10.0
          peak_intensity: 1.0
        peak_rcs_m2: 30.0
        """;

    private static readonly string BaseRadarYaml = BuildBaseRadarYaml();
    private static readonly string ApgModeProfilesYaml = BuildApgModeProfilesYaml();
    private static readonly string ApgRadarYaml = BaseRadarYaml + "\n" + ApgModeProfilesYaml;
    private static readonly string RuntimeModeProfilesYaml = BuildRuntimeModeProfilesYaml();
    private static readonly string RuntimeRadarYaml = BaseRadarYaml + "\n" + RuntimeModeProfilesYaml;

    // ---------------------------------------------------------------------
    // A. YAML and binary round-trip
    // ---------------------------------------------------------------------

    [Fact]
    public void ApgStyleProfilesRoundTripThroughYamlAndSection21()
    {
        // Section 21 payload: count byte + per profile (mode + override flags + 102-byte waveform)
        // + only the optional 77-byte receiver, 74-byte front-end and 57-byte CCM override blocks.
        Assert.Equal(521, 1 + (3 * (2 + WaveformBytes)) + ReceiverBytes + FrontEndBytes + CcmBytes);
        Assert.Equal(521, ApgPayloadBytes);
        byte[] legacyPack = ConfigBaker.Bake(BaseRadarYaml);
        byte[] multiPack = ConfigBaker.Bake(ApgRadarYaml);

        // Legacy single-waveform radar emits no section 21; adding profiles appends exactly one section.
        Assert.Equal(-1, FindSectionOffset(legacyPack, ModeProfilesSectionId));
        Assert.Equal(legacyPack.Length + SectionHeaderSize + ApgPayloadBytes, multiPack.Length);
        Assert.Equal(ReadSectionCount(legacyPack) + 1, ReadSectionCount(multiPack));
        int offset = FindSectionOffset(multiPack, ModeProfilesSectionId);
        Assert.True(offset >= HeaderSize);
        Assert.Equal(multiPack.Length, offset + SectionHeaderSize + ApgPayloadBytes);
        Assert.Equal((ushort)ModeProfilesSectionId, ReadUInt16(multiPack, offset));
        Assert.Equal((ushort)0, ReadUInt16(multiPack, offset + 2));
        Assert.Equal((ushort)1, ReadUInt16(multiPack, offset + 4));
        Assert.Equal((ushort)0, ReadUInt16(multiPack, offset + 6));
        Assert.Equal((uint)ApgPayloadBytes, ReadUInt32(multiPack, offset + 8));
        int p = offset + SectionHeaderSize;
        Assert.Equal((byte)3, multiPack[p + CountOffset]);

        // Profile 0: rws / MPRF default waveform, no overrides.
        AssertApgProfile0Bytes(multiPack, p + Profile0Start, p + Profile0WaveformStart);

        // Profile 1: rws / LPRF alternate waveform, no processing overrides.
        AssertApgProfile1Bytes(multiPack, p + Profile1Start, p + Profile1WaveformStart);

        // Profile 2: stt / MPRF with receiver, front-end and CCM overrides (flags 0x07).
        AssertApgProfile2Bytes(
            multiPack,
            p + Profile2Start,
            p + Profile2WaveformStart,
            p + Profile2ReceiverStart,
            p + Profile2FrontEndStart,
            p + Profile2CcmStart);

        // Loader round-trip: base values, authored order, flags and concrete override values.
        SimDefSet loaded = LoadRadar("radar.simdef", multiPack);
        RadarDefinition radar = loaded.Radars["radar.simdef"];
        Assert.Equal(RfRadarMode.Rws, radar.ModeProfiles[0].Mode);
        Assert.Equal(RfRadarMode.Rws, radar.ModeProfiles[1].Mode);
        Assert.Equal(RfRadarMode.Stt, radar.ModeProfiles[2].Mode);
        Assert.Equal(3, radar.ModeProfiles.Length);

        RadarModeProfile p0 = radar.ModeProfiles[0];
        Assert.False(p0.HasReceiverOverride);
        Assert.False(p0.HasFrontEndOverride);
        Assert.False(p0.HasCcmOverride);
        Assert.Equal(RfWaveformKind.PulseDopplerMprf, p0.Waveform.WaveformKind);
        Assert.Equal(RfPrfRegime.Mprf, p0.Waveform.PrfRegime);
        Assert.Equal(15000.0, p0.Waveform.PrfHz);
        Assert.Equal(2.0e-6, p0.Waveform.PulseWidthS);
        Assert.Equal(25000.0, p0.Waveform.PeakPowerW);

        RadarModeProfile p1 = radar.ModeProfiles[1];
        Assert.False(p1.HasReceiverOverride);
        Assert.False(p1.HasFrontEndOverride);
        Assert.False(p1.HasCcmOverride);
        Assert.Equal(RfWaveformKind.PulseDopplerLprf, p1.Waveform.WaveformKind);
        Assert.Equal(RfPrfRegime.Lprf, p1.Waveform.PrfRegime);
        Assert.Equal(2000.0, p1.Waveform.PrfHz);
        Assert.Equal(5.0e-6, p1.Waveform.PulseWidthS);
        Assert.Equal(1.0e6, p1.Waveform.BandwidthHz);
        Assert.Equal(1.0, p1.Waveform.HopSetSize);
        Assert.Equal(20000.0, p1.Waveform.PeakPowerW);
        Assert.Equal(1.6, p1.Waveform.SystemLossLin);

        RadarModeProfile p2 = radar.ModeProfiles[2];
        Assert.True(p2.HasReceiverOverride);
        Assert.True(p2.HasFrontEndOverride);
        Assert.True(p2.HasCcmOverride);
        Assert.Equal(RfWaveformKind.PulseDopplerMprf, p2.Waveform.WaveformKind);
        Assert.Equal(RfPrfRegime.Mprf, p2.Waveform.PrfRegime);
        Assert.Equal(15000.0, p2.Waveform.PrfHz);
        Assert.Equal(250000.0, p2.Waveform.BandwidthHz);
        Assert.Equal(24000.0, p2.Waveform.PeakPowerW);
        Assert.Equal(1.55, p2.Waveform.SystemLossLin);
        Assert.Equal(RfReceiverRole.TwoWayRadar, p2.Receiver.Role);
        Assert.Equal(RfCoherenceMode.CoherentPulseDoppler, p2.Receiver.Coherence);
        Assert.Equal(RfSteeringKind.Msa, p2.Receiver.Steering);
        Assert.Equal(2.2, p2.Receiver.NoiseFigureLin);
        Assert.Equal(5.0e-15, p2.Receiver.MinDetectableSignalW);
        Assert.Equal(1.4, p2.Receiver.SystemLossLin);
        Assert.Equal(4200.0, p2.Receiver.Antenna.MainlobeGainLin);
        Assert.Equal(0.4, p2.Receiver.Antenna.SidelobeGainLin);
        Assert.Equal(0.55, p2.Receiver.Antenna.HalfBeamwidthRad);
        Assert.Equal(5.0e-7, p2.FrontEnd.FalseAlarmProbabilityPfa);
        Assert.Equal(6, p2.FrontEnd.CfarReferenceCellsHalfN);
        Assert.Equal(2, p2.FrontEnd.NonCoherentIntegrationsN);
        Assert.Equal(20.0, p2.FrontEnd.MlcNotchHalfWidthMps);
        Assert.Equal(4.0, p2.FrontEnd.BlindSpeedHalfWidthMps);
        Assert.Equal(1.8, p2.FrontEnd.MonopulseSlopeKm);
        Assert.Equal(0.2, p2.FrontEnd.GlintFactor);
        Assert.Equal(0.0005, p2.FrontEnd.LookDownClutterSigma0Lin);
        Assert.Equal(0.1, p2.FrontEnd.ChaffInCellRcsM2);
        Assert.Equal(100.0, p2.FrontEnd.OriginAltitudeM);
        Assert.False(p2.FrontEnd.BypassCoherentFilter);
        Assert.False(p2.FrontEnd.BypassCfarThreshold);
        Assert.Equal(3.5, p2.Ccm.SlbGuardRatioLin);
        Assert.Equal(0.02, p2.Ccm.SlcNullDepthLin);
        Assert.Equal(60.0, p2.Ccm.LeadingEdgeRangeGateM);
        Assert.Equal(35.0, p2.Ccm.RangeRateConsistencyTolMps);
        Assert.Equal(0.12, p2.Ccm.ConicalScanAmSensitivityRad);
        Assert.Equal(0.04, p2.Ccm.CrossEyeAngleScaleRad);
        Assert.Equal(0.25, p2.Ccm.CrossEyePhaseAnomalyTolRad);
        Assert.False(p2.Ccm.BypassCcmGates);
        Assert.Equal(2, radar.ResolveProfile(RfRadarMode.Stt, false, RfPrfRegime.Mprf).ProfileIndex);

        // The base radar fields are unchanged by carrying profiles (legacy inheritance sources).
        Assert.Equal(15000.0, radar.Waveform.PrfHz);
        Assert.Equal(RfPrfRegime.Mprf, radar.Waveform.PrfRegime);
        Assert.Equal(25000.0, radar.Waveform.PeakPowerW);
        Assert.Equal(4000.0, radar.Receiver.Antenna.MainlobeGainLin);
        Assert.Equal(FrontEndConfig.LegacyRadarDefault, radar.FrontEnd);
        Assert.Equal(CcmConfig.LegacyRadarDefault, radar.Ccm);
        TrackerConfig trackerCfg = radar.Tracker;
        TrackerAndFusion.ValidateConfig(in trackerCfg);

        // A legacy pack still round-trips with an empty profile list and base-only behavior.
        RadarDefinition legacyRadar = LoadRadar("radar.simdef", legacyPack).Radars["radar.simdef"];
        Assert.True(legacyRadar.ModeProfiles.IsEmpty);
        ResolvedRadarProfile legacyResolved = legacyRadar.ResolveProfile(RfRadarMode.Rws, true, RfPrfRegime.Lprf);
        Assert.Equal(-1, legacyResolved.ProfileIndex);
        Assert.Equal(legacyRadar.Waveform, legacyResolved.Waveform);
        Assert.Equal(legacyRadar.Receiver, legacyResolved.Receiver);
        Assert.Equal(legacyRadar.FrontEnd, legacyResolved.FrontEnd);
        Assert.Equal(legacyRadar.Ccm, legacyResolved.Ccm);
    }

    [Fact]
    public void ReferenceRadarPacksOmitSection21AndKeepPinnedLegacyHashes()
    {
        SortedDictionary<string, ReadOnlyMemory<byte>> packs = ConfigBaker.BakeDirectory(RepoConfigRoot());
        byte[] coldWar = packs[ColdWarRadarKey].ToArray();
        byte[] aesa = packs[AesaRadarKey].ToArray();
        Assert.Equal(-1, FindSectionOffset(coldWar, ModeProfilesSectionId));
        Assert.Equal(-1, FindSectionOffset(aesa, ModeProfilesSectionId));
        Assert.Equal("3106BC72172776012ACF0309B8A747A3C546D0FF3DCE3396AF9B33C1BEB355C6", PackSha256(coldWar));
        Assert.Equal("C839495E399BE4E9BBEB424365B58CD5D9F437AB17DDD2B587A6C1A25EB7CF51", PackSha256(aesa));
        SimDefSet set = SimDef.Load(packs);
        Assert.True(set.Radars[ColdWarRadarKey].ModeProfiles.IsEmpty);
        Assert.True(set.Radars[AesaRadarKey].ModeProfiles.IsEmpty);
    }

    [Fact]
    public void ProfilesWithoutOverridesInheritAuthoredBaseStageConfig()
    {
        string stagedYaml = BaseRadarYaml + "\n" + BaseStageYaml + "\n" + ApgModeProfilesYaml;
        byte[] pack = ConfigBaker.Bake(stagedYaml);
        RadarDefinition radar = LoadRadar("radar.simdef", pack).Radars["radar.simdef"];
        Assert.Equal(3, radar.ModeProfiles.Length);
        Assert.Equal(2.0e-6, radar.FrontEnd.FalseAlarmProbabilityPfa);
        Assert.Equal(0.03, radar.Ccm.SlcNullDepthLin);
        Assert.Equal(7, radar.FrontEnd.CfarReferenceCellsHalfN);
        Assert.Equal(4.5, radar.Ccm.SlbGuardRatioLin);

        ResolvedRadarProfile plainMprf = radar.ResolveProfile(RfRadarMode.Rws, false, RfPrfRegime.Mprf);
        ResolvedRadarProfile plainLprf = radar.ResolveProfile(RfRadarMode.Rws, true, RfPrfRegime.Lprf);
        Assert.Equal(0, plainMprf.ProfileIndex);
        Assert.Equal(1, plainLprf.ProfileIndex);
        foreach (ResolvedRadarProfile resolved in new[] { plainMprf, plainLprf })
        {
            Assert.Equal(radar.Receiver, resolved.Receiver);
            Assert.Equal(radar.FrontEnd, resolved.FrontEnd);
            Assert.Equal(radar.Ccm, resolved.Ccm);
            Assert.Equal(2.0e-6, resolved.FrontEnd.FalseAlarmProbabilityPfa);
            Assert.Equal(0.03, resolved.Ccm.SlcNullDepthLin);
        }

        ResolvedRadarProfile overridden = radar.ResolveProfile(RfRadarMode.Stt, true, RfPrfRegime.Mprf);
        Assert.Equal(2, overridden.ProfileIndex);
        Assert.Equal(5.0e-7, overridden.FrontEnd.FalseAlarmProbabilityPfa);
        Assert.Equal(0.02, overridden.Ccm.SlcNullDepthLin);
        Assert.Equal(2.2, overridden.Receiver.NoiseFigureLin);
        Assert.NotEqual(radar.FrontEnd, overridden.FrontEnd);
        Assert.NotEqual(radar.Ccm, overridden.Ccm);
        Assert.NotEqual(radar.Receiver, overridden.Receiver);
    }

    [Fact]
    public void ModularModeProfileReferencesComposeByteIdenticallyToInline()
    {
        Dictionary<string, string> resolver = ComponentResolver();
        string modularYaml = BaseRadarYaml + "\n" + BuildModularModeProfilesYaml();
        byte[] inlinePack = ConfigBaker.Bake(ApgRadarYaml);
        byte[] modularPack = ConfigBaker.Bake(modularYaml, path => resolver.TryGetValue(path, out string? source)
            ? source
            : throw new InvalidDataException($"Unexpected component reference '{path}'."));
        Assert.Equal(inlinePack, modularPack);
    }

    [Fact]
    public void StandaloneComponentFilesValidateAndComposeByteIdentically()
    {
        string waveformComponent = ComponentYaml("rf_waveform", MprfWaveformFields);
        string receiverComponent = ComponentYaml("rf_receiver", ReceiverComponentFields());
        string frontEndComponent = ComponentYaml("rf_front_end", FrontEndComponentFields());
        string ccmComponent = ComponentYaml("rf_ccm", CcmComponentFields());
        string baseReceiverComponent = ComponentYaml("rf_receiver", BaseReceiverFields);

        // A standalone component YAML is not a .simdef pack and cannot be baked directly.
        InvalidDataException direct = Assert.Throws<InvalidDataException>(() => ConfigBaker.Bake(waveformComponent));
        Assert.Contains("standalone component", direct.Message, StringComparison.OrdinalIgnoreCase);

        using var temp = new TemporaryDirectory();
        string root = temp.Path;
        Directory.CreateDirectory(Path.Combine(root, "components"));
        Directory.CreateDirectory(Path.Combine(root, "assets"));
        File.WriteAllText(Path.Combine(root, "components", "rf-waveform.yaml"), waveformComponent);
        File.WriteAllText(Path.Combine(root, "components", "rf-receiver.yaml"), receiverComponent);
        File.WriteAllText(Path.Combine(root, "components", "rf-front-end.yaml"), frontEndComponent);
        File.WriteAllText(Path.Combine(root, "components", "rf-ccm.yaml"), ccmComponent);
        File.WriteAllText(Path.Combine(root, "components", "base-receiver.yaml"), baseReceiverComponent);

        string baseModular = BaseRadarYaml
            .Replace("waveform:\n" + Indent(MprfWaveformFields, 2) + "\n", "waveform:\n  ref: components/rf-waveform.yaml\n", StringComparison.Ordinal)
            .Replace("receiver:\n" + Indent(BaseReceiverFields, 2) + "\n", "receiver:\n  ref: components/base-receiver.yaml\n", StringComparison.Ordinal);
        Assert.Contains("ref: components/rf-waveform.yaml", baseModular, StringComparison.Ordinal);
        Assert.Contains("ref: components/base-receiver.yaml", baseModular, StringComparison.Ordinal);
        File.WriteAllText(Path.Combine(root, "assets", "base-radar.yaml"), baseModular);
        File.WriteAllText(Path.Combine(root, "assets", "radar.yaml"), BaseRadarYaml + "\n" + BuildModularModeProfilesYaml());

        SortedDictionary<string, ReadOnlyMemory<byte>> packs = ConfigBaker.BakeDirectory(root);
        Assert.Equal(2, packs.Count);
        Assert.True(packs.ContainsKey("assets/base-radar.simdef"));
        Assert.True(packs.ContainsKey("assets/radar.simdef"));
        Assert.False(packs.ContainsKey("components/rf-waveform.simdef"));
        Assert.Equal(ConfigBaker.Bake(BaseRadarYaml), packs["assets/base-radar.simdef"].ToArray());
        Assert.Equal(ConfigBaker.Bake(ApgRadarYaml), packs["assets/radar.simdef"].ToArray());
        SimDefSet set = SimDef.Load(packs);
        Assert.Equal(3, set.Radars["assets/radar.simdef"].ModeProfiles.Length);
        Assert.True(set.Radars["assets/base-radar.simdef"].ModeProfiles.IsEmpty);
        Assert.Equal(-1, set.Radars["assets/base-radar.simdef"].ResolveProfile(RfRadarMode.Rws, false, RfPrfRegime.Mprf).ProfileIndex);
    }

    [Theory]
    [InlineData("waveform-references-receiver")]
    [InlineData("waveform-references-ccm")]
    [InlineData("receiver-references-waveform")]
    [InlineData("front-end-references-ccm")]
    [InlineData("ccm-references-front-end")]
    public void ModularModeProfileReferencesRejectWrongComponentType(string mutation)
    {
        Dictionary<string, string> resolver = ComponentResolver();
        string modularYaml = BaseRadarYaml + "\n" + BuildModularModeProfilesYaml();
        string mutated = mutation switch
        {
            "waveform-references-receiver" => modularYaml.Replace("ref: components/rf-waveform.yaml", "ref: components/rf-receiver.yaml", StringComparison.Ordinal),
            "waveform-references-ccm" => modularYaml.Replace("ref: components/rf-waveform.yaml", "ref: components/rf-ccm.yaml", StringComparison.Ordinal),
            "receiver-references-waveform" => modularYaml.Replace("ref: components/rf-receiver.yaml", "ref: components/rf-waveform.yaml", StringComparison.Ordinal),
            "front-end-references-ccm" => modularYaml.Replace("ref: components/rf-front-end.yaml", "ref: components/rf-ccm.yaml", StringComparison.Ordinal),
            "ccm-references-front-end" => modularYaml.Replace("ref: components/rf-ccm.yaml", "ref: components/rf-front-end.yaml", StringComparison.Ordinal),
            _ => throw new InvalidOperationException($"Unknown component mutation '{mutation}'."),
        };
        Assert.NotEqual(modularYaml, mutated);
        InvalidDataException error = Assert.Throws<InvalidDataException>(() => ConfigBaker.Bake(mutated, path => resolver.TryGetValue(path, out string? source)
            ? source
            : throw new InvalidDataException($"Unexpected component reference '{path}'.")));
        Assert.Contains("has type", error.Message, StringComparison.Ordinal);
        Assert.Contains("expected", error.Message, StringComparison.Ordinal);
    }

    [Fact]
    public void MaxUniqueProfileGridAllowsSharedModesAndPrfsInAuthoredOrder()
    {
        RfRadarMode[] modes = [RfRadarMode.Rws, RfRadarMode.Vs, RfRadarMode.Tws, RfRadarMode.Sam, RfRadarMode.Stt, RfRadarMode.Acm, RfRadarMode.Ram];
        RfPrfRegime[] prfs = [RfPrfRegime.Mprf, RfPrfRegime.Lprf, RfPrfRegime.Hprf, RfPrfRegime.Cw];
        string yaml = BaseRadarYaml + "\n" + BuildGridModeProfilesYaml(modes, prfs);
        byte[] pack = ConfigBaker.Bake(yaml);
        int offset = FindSectionOffset(pack, ModeProfilesSectionId);
        Assert.True(offset >= HeaderSize);
        const int GridEntries = 28;
        const int GridPayloadBytes = 1 + (GridEntries * ProfileFixedBytes);
        Assert.Equal(GridPayloadBytes, (int)ReadUInt32(pack, offset + 8));
        Assert.Equal(pack.Length, offset + SectionHeaderSize + GridPayloadBytes);
        Assert.Equal((byte)GridEntries, pack[offset + SectionHeaderSize]);

        RadarDefinition radar = LoadRadar("radar.simdef", pack).Radars["radar.simdef"];
        Assert.Equal(GridEntries, radar.ModeProfiles.Length);
        for (int m = 0; m < modes.Length; m++)
        {
            for (int r = 0; r < prfs.Length; r++)
            {
                int index = (m * prfs.Length) + r;
                RadarModeProfile profile = radar.ModeProfiles[index];
                Assert.Equal(modes[m], profile.Mode);
                Assert.Equal(prfs[r], profile.Waveform.PrfRegime);
                Assert.Equal(prfs[r], radar.ResolveProfile(modes[m], true, prfs[r]).Waveform.PrfRegime);
                Assert.Equal(index, radar.ResolveProfile(modes[m], true, prfs[r]).ProfileIndex);
                Assert.Equal(index, radar.ResolveProfileByIndex(index).ProfileIndex);
                Assert.Equal(modes[m], radar.ModeProfiles[m * prfs.Length].Mode);
                Assert.Equal(m * prfs.Length, radar.ResolveProfile(modes[m], false, RfPrfRegime.Cw).ProfileIndex);
            }

            // Raw section order follows authored order.
            int profileOffset = offset + SectionHeaderSize + Profile0Start + (m * prfs.Length * ProfileFixedBytes);
            for (int r = 0; r < prfs.Length; r++)
            {
                Assert.Equal((byte)modes[m], pack[profileOffset + (r * ProfileFixedBytes)]);
                Assert.Equal((byte)prfs[r], pack[profileOffset + (r * ProfileFixedBytes) + 2 + 6]);
            }
        }

        RadarDefinition baseRadar = LoadRadar("radar.simdef", ConfigBaker.Bake(BaseRadarYaml)).Radars["radar.simdef"];
        RadarDefinition fromCSharp = baseRadar.WithModeProfiles(radar.ModeProfiles);
        Assert.Equal(GridEntries, fromCSharp.ModeProfiles.Length);
        Assert.Equal(RfRadarMode.Rws, fromCSharp.ModeProfiles[0].Mode);
        Assert.Equal(RfRadarMode.Ram, fromCSharp.ModeProfiles[GridEntries - 1].Mode);
        Assert.Equal(RfPrfRegime.Cw, fromCSharp.ModeProfiles[GridEntries - 1].Waveform.PrfRegime);
    }

    [Fact]
    public void ResolveProfileSelectsFirstAuthoredMatchAndFallsBackToBase()
    {
        RadarDefinition radar = LoadRadar("radar.simdef", ConfigBaker.Bake(ApgRadarYaml)).Radars["radar.simdef"];
        Assert.Equal(3, radar.ModeProfiles.Length);

        ResolvedRadarProfile rwsDefault = radar.ResolveProfile(RfRadarMode.Rws, false, RfPrfRegime.Hprf);
        Assert.Equal(0, rwsDefault.ProfileIndex);
        Assert.Equal(RfPrfRegime.Mprf, rwsDefault.Waveform.PrfRegime);
        Assert.Equal(15000.0, rwsDefault.Waveform.PrfHz);
        Assert.Equal(radar.Receiver, rwsDefault.Receiver);
        Assert.Equal(radar.FrontEnd, rwsDefault.FrontEnd);
        Assert.Equal(radar.Ccm, rwsDefault.Ccm);

        Assert.Equal(1, radar.ResolveProfile(RfRadarMode.Rws, true, RfPrfRegime.Lprf).ProfileIndex);
        ResolvedRadarProfile rwsLprf = radar.ResolveProfile(RfRadarMode.Rws, true, RfPrfRegime.Lprf);
        Assert.Equal(RfPrfRegime.Lprf, rwsLprf.Waveform.PrfRegime);
        Assert.Equal(2000.0, rwsLprf.Waveform.PrfHz);
        Assert.Equal(radar.Receiver, rwsLprf.Receiver);
        Assert.Equal(radar.FrontEnd, rwsLprf.FrontEnd);
        Assert.Equal(radar.Ccm, rwsLprf.Ccm);
        Assert.Equal(radar.Receiver, rwsLprf.Receiver);
        Assert.Equal(radar.FrontEnd, rwsLprf.FrontEnd);
        Assert.Equal(radar.Ccm, rwsLprf.Ccm);

        ResolvedRadarProfile stt = radar.ResolveProfile(RfRadarMode.Stt, true, RfPrfRegime.Mprf);
        Assert.Equal(2, stt.ProfileIndex);
        Assert.Equal(RfRadarMode.Stt, radar.ModeProfiles[2].Mode);
        Assert.Equal(RfPrfRegime.Mprf, stt.Waveform.PrfRegime);
        Assert.Equal(24000.0, stt.Waveform.PeakPowerW);
        Assert.Equal(250000.0, stt.Waveform.BandwidthHz);
        Assert.Equal(radar.ModeProfiles[2].Receiver, stt.Receiver);
        Assert.Equal(radar.ModeProfiles[2].FrontEnd, stt.FrontEnd);
        Assert.Equal(radar.ModeProfiles[2].Ccm, stt.Ccm);

        // Override-selected misses fall back to the base waveform/receiver/front-end/CCM.
        ResolvedRadarProfile baseFromRwsHprf = radar.ResolveProfile(RfRadarMode.Rws, true, RfPrfRegime.Hprf);
        ResolvedRadarProfile baseFromSttHprf = radar.ResolveProfile(RfRadarMode.Stt, true, RfPrfRegime.Hprf);
        ResolvedRadarProfile baseFromTws = radar.ResolveProfile(RfRadarMode.Tws, false, RfPrfRegime.Mprf);
        ResolvedRadarProfile baseFromUnconfiguredOverride = radar.ResolveProfile(RfRadarMode.Tws, true, RfPrfRegime.Lprf);
        foreach (ResolvedRadarProfile fallback in new[] { baseFromRwsHprf, baseFromSttHprf, baseFromTws, baseFromUnconfiguredOverride })
        {
            Assert.Equal(-1, fallback.ProfileIndex);
            Assert.Equal(radar.Waveform, fallback.Waveform);
            Assert.Equal(radar.Receiver, fallback.Receiver);
            Assert.Equal(radar.FrontEnd, fallback.FrontEnd);
            Assert.Equal(radar.Ccm, fallback.Ccm);
        }

        // Without override selection, the first authored mode entry wins regardless of the PRF argument.
        foreach (RfPrfRegime prf in new[] { RfPrfRegime.Lprf, RfPrfRegime.Mprf, RfPrfRegime.Hprf, RfPrfRegime.Cw })
        {
            ResolvedRadarProfile rwsFirst = radar.ResolveProfile(RfRadarMode.Rws, false, prf);
            Assert.Equal(0, rwsFirst.ProfileIndex);
            Assert.Equal(RfPrfRegime.Mprf, rwsFirst.Waveform.PrfRegime);
            ResolvedRadarProfile sttFirst = radar.ResolveProfile(RfRadarMode.Stt, false, prf);
            Assert.Equal(2, sttFirst.ProfileIndex);
            Assert.Equal(RfPrfRegime.Mprf, sttFirst.Waveform.PrfRegime);
        }

        foreach (RfRadarMode unconfigured in new[] { RfRadarMode.Vs, RfRadarMode.Tws, RfRadarMode.Sam, RfRadarMode.Acm, RfRadarMode.Ram })
        {
            ResolvedRadarProfile fallback = radar.ResolveProfile(unconfigured, false, RfPrfRegime.Mprf);
            Assert.Equal(-1, fallback.ProfileIndex);
            Assert.Equal(radar.Waveform, fallback.Waveform);
        }

        ResolvedRadarProfile byBaseIndex = radar.ResolveProfileByIndex(-1);
        Assert.Equal(-1, byBaseIndex.ProfileIndex);
        Assert.Equal(radar.Waveform, byBaseIndex.Waveform);
        for (int i = 0; i < radar.ModeProfiles.Length; i++)
        {
            ResolvedRadarProfile byIndex = radar.ResolveProfileByIndex(i);
            Assert.Equal(i, byIndex.ProfileIndex);
            Assert.Equal(radar.ModeProfiles[i].Waveform, byIndex.Waveform);
        }

        Assert.Throws<ArgumentOutOfRangeException>(() => radar.ResolveProfileByIndex(-2));
        Assert.Throws<ArgumentOutOfRangeException>(() => radar.ResolveProfileByIndex(int.MinValue));
        Assert.Throws<ArgumentOutOfRangeException>(() => radar.ResolveProfileByIndex(radar.ModeProfiles.Length));
        Assert.Throws<ArgumentOutOfRangeException>(() => radar.ResolveProfileByIndex(radar.ModeProfiles.Length + 1));
    }

    [Fact]
    public void WithModeProfilesPreservesBaseAndCopiesProfilesDefensively()
    {
        RadarDefinition baseRadar = LoadRadar("radar.simdef", ConfigBaker.Bake(BaseRadarYaml)).Radars["radar.simdef"];
        RadarDefinition loaded = LoadRadar("radar.simdef", ConfigBaker.Bake(ApgRadarYaml)).Radars["radar.simdef"];
        RadarModeProfile[] source = new RadarModeProfile[3];
        loaded.ModeProfiles.CopyTo(source);

        Assert.True(baseRadar.ModeProfiles.IsEmpty);
        RadarDefinition withProfiles = baseRadar.WithModeProfiles(source);
        Assert.True(baseRadar.ModeProfiles.IsEmpty);
        Assert.Equal(3, withProfiles.ModeProfiles.Length);
        Assert.Equal(baseRadar.Waveform, withProfiles.Waveform);
        Assert.Equal(baseRadar.Receiver, withProfiles.Receiver);
        Assert.Equal(baseRadar.FrontEnd, withProfiles.FrontEnd);
        Assert.Equal(baseRadar.Ccm, withProfiles.Ccm);
        Assert.Equal(baseRadar.Tracker, withProfiles.Tracker);
        Assert.Equal(baseRadar.Aperture, withProfiles.Aperture);

        // Mutating the caller's array after the call cannot alter the immutable definition.
        source[0] = source[0] with { Mode = RfRadarMode.Stt, Waveform = source[0].Waveform with { PeakPowerW = 1.0 } };
        source[2] = source[2] with { HasReceiverOverride = false };
        Assert.Equal(RfRadarMode.Rws, withProfiles.ModeProfiles[0].Mode);
        Assert.Equal(25000.0, withProfiles.ModeProfiles[0].Waveform.PeakPowerW);
        Assert.True(withProfiles.ModeProfiles[2].HasReceiverOverride);

        // Replacing profiles returns a new definition and leaves the previous one untouched.
        RadarDefinition replaced = withProfiles.WithModeProfiles([loaded.ModeProfiles[1]]);
        Assert.Equal(3, withProfiles.ModeProfiles.Length);
        Assert.Equal(RfRadarMode.Rws, withProfiles.ModeProfiles[0].Mode);
        Assert.Equal(1, replaced.ModeProfiles.Length);
        Assert.Equal(RfRadarMode.Rws, replaced.ModeProfiles[0].Mode);
        Assert.Equal(RfPrfRegime.Lprf, replaced.ModeProfiles[0].Waveform.PrfRegime);
        Assert.Equal(-1, replaced.ResolveProfile(RfRadarMode.Stt, true, RfPrfRegime.Mprf).ProfileIndex);
        Assert.Equal(2, withProfiles.ResolveProfile(RfRadarMode.Stt, true, RfPrfRegime.Mprf).ProfileIndex);

        RadarDefinition cleared = replaced.WithModeProfiles(ReadOnlySpan<RadarModeProfile>.Empty);
        Assert.True(cleared.ModeProfiles.IsEmpty);
        Assert.Equal(1, replaced.ModeProfiles.Length);
        Assert.Equal(baseRadar.Waveform, cleared.Waveform);
        Assert.Equal(baseRadar.Receiver, cleared.Receiver);
        Assert.Equal(-1, cleared.ResolveProfile(RfRadarMode.Rws, true, RfPrfRegime.Lprf).ProfileIndex);
    }

    // ---------------------------------------------------------------------
    // B. Strict negative and corruption rejection
    // ---------------------------------------------------------------------

    [Theory]
    [InlineData("duplicate-pair")]
    [InlineData("empty-list")]
    [InlineData("too-many-33")]
    [InlineData("unknown-mode-upper")]
    [InlineData("unknown-mode-mixed")]
    [InlineData("unknown-mode-unknown")]
    [InlineData("unknown-mode-empty")]
    [InlineData("missing-mode")]
    [InlineData("missing-waveform")]
    [InlineData("unknown-entry-key")]
    [InlineData("unknown-waveform-key")]
    [InlineData("unknown-receiver-key")]
    [InlineData("unknown-front-end-key")]
    [InlineData("unknown-ccm-key")]
    [InlineData("invalid-duty-cycle")]
    [InlineData("reserved-kind-sar")]
    [InlineData("reserved-kind-gmti")]
    [InlineData("reserved-kind-passive-return")]
    [InlineData("one-way-receiver-override")]
    [InlineData("invalid-receiver-override-noise")]
    [InlineData("invalid-front-end-pfa-zero")]
    [InlineData("invalid-front-end-pfa-one")]
    [InlineData("invalid-front-end-pfa-above-one")]
    [InlineData("invalid-ccm-slc-zero")]
    [InlineData("invalid-ccm-slc-above-one")]
    [InlineData("missing-top-level-aperture-field")]
    [InlineData("missing-top-level-peak-power")]
    public void YamlRejectsInvalidModeProfiles(string mutation)
    {
        string yaml = BuildInvalidModeProfileYaml(mutation);
        InvalidDataException error = Assert.Throws<InvalidDataException>(() => ConfigBaker.Bake(yaml));
        Assert.NotEqual(string.Empty, error.Message);
        if (mutation == "missing-top-level-aperture-field")
        {
            Assert.Contains("mechanical_slew_rate_radps", error.Message, StringComparison.Ordinal);
        }
        else if (mutation == "missing-top-level-peak-power")
        {
            Assert.Contains("peak_power_w", error.Message, StringComparison.Ordinal);
        }
    }

    [Fact]
    public void YamlAcceptsDutyCycleBoundaryOne()
    {
        // A pulse width that fills the entire PRI is still valid (the kernel rejects only duty > 1 + 1e-12).
        string boundaryYaml = BaseRadarYaml + "\n" + ApgModeProfilesYaml.Replace("      pulse_width_s: 0.000005\n", "      pulse_width_s: 0.0005\n", StringComparison.Ordinal);
        Assert.NotEqual(ApgRadarYaml, boundaryYaml);
        byte[] pack = ConfigBaker.Bake(boundaryYaml);
        RadarDefinition radar = LoadRadar("radar.simdef", pack).Radars["radar.simdef"];
        Assert.Equal(0.0005, radar.ModeProfiles[1].Waveform.PulseWidthS);
        Assert.Equal(1.0, radar.ModeProfiles[1].Waveform.PulseWidthS * radar.ModeProfiles[1].Waveform.PrfHz, 12);
    }

    [Theory]
    [InlineData("undefined-mode")]
    [InlineData("reserved-sar")]
    [InlineData("reserved-gmti")]
    [InlineData("passive-return")]
    [InlineData("duty-above-one")]
    [InlineData("zero-center-frequency")]
    [InlineData("invalid-prf-negative")]
    [InlineData("one-way-receiver")]
    [InlineData("invalid-receiver-noise")]
    [InlineData("invalid-front-end-pfa-zero")]
    [InlineData("invalid-front-end-pfa-above-one")]
    [InlineData("invalid-front-end-cfar-negative")]
    [InlineData("invalid-ccm-slc-zero")]
    [InlineData("invalid-ccm-slc-above-one")]
    [InlineData("invalid-ccm-slb-zero")]
    [InlineData("duplicate-pair")]
    [InlineData("too-many-33")]
    public void CSharpWithModeProfilesRejectsInvalidProfiles(string mutation)
    {
        AssertCSharpProfileRejected(mutation);
    }

    [Theory]
    [InlineData("truncated-section-header")]
    [InlineData("truncated-section-payload-raw")]
    [InlineData("payload-short-by-one")]
    [InlineData("payload-short-mid-profile")]
    [InlineData("payload-only-count")]
    [InlineData("empty-payload")]
    [InlineData("payload-trailing-byte")]
    [InlineData("count-zero")]
    [InlineData("count-33")]
    [InlineData("count-255")]
    [InlineData("count-32-short")]
    [InlineData("override-flags-0x08")]
    [InlineData("override-flags-0x80")]
    [InlineData("section-flags-one")]
    [InlineData("section-flags-two")]
    [InlineData("section-version-two")]
    [InlineData("section-reserved-nonzero")]
    [InlineData("duplicate-section")]
    [InlineData("out-of-order-section-21-before-20")]
    [InlineData("declared-length-short-unconsumed")]
    [InlineData("declared-length-long-past-body")]
    [InlineData("undefined-mode-7")]
    [InlineData("undefined-mode-255")]
    [InlineData("reserved-kind-sar-byte")]
    [InlineData("reserved-kind-gmti-byte")]
    [InlineData("passive-return-kind-byte")]
    [InlineData("undefined-kind-255")]
    [InlineData("duty-above-one")]
    [InlineData("nan-waveform-center")]
    [InlineData("one-way-receiver")]
    [InlineData("invalid-receiver-noise")]
    [InlineData("invalid-front-end-pfa-zero")]
    [InlineData("invalid-front-end-pfa-above-one")]
    [InlineData("invalid-front-end-cfar-negative")]
    [InlineData("invalid-ccm-slc-zero")]
    [InlineData("invalid-ccm-slc-above-one")]
    [InlineData("invalid-ccm-slb-zero")]
    [InlineData("duplicate-pair")]
    public void BinaryMalformedSection21PacksAreRejected(string mutation)
    {
        byte[] pack = BuildMalformedModeProfilePack(mutation);
        var packs = new Dictionary<string, ReadOnlyMemory<byte>>
        {
            ["radar.simdef"] = pack,
        };
        Assert.Throws<InvalidDataException>(() => SimDef.Load(packs));
    }

    [Theory]
    [InlineData("rwr", "reference/modern/rwr-esm.yaml")]
    [InlineData("ew_pod", "reference/modern/drfm-pod.yaml")]
    [InlineData("airframe", "reference/modern/aesa-fighter.yaml")]
    [InlineData("ordnance", "reference/modern/arh-missile.yaml")]
    [InlineData("atmosphere", "standard-atmosphere.yaml")]
    [InlineData("terrain", "flat-grass.yaml")]
    public void Section21OnNonRadarRolesIsRejected(string label, string relativePath)
    {
        string yaml = File.ReadAllText(Path.Combine(RepoConfigRoot(), relativePath.Replace('/', Path.DirectorySeparatorChar)));
        byte[] basePack = ConfigBaker.Bake(yaml);
        SimDefSet baseline = SimDef.Load(new Dictionary<string, ReadOnlyMemory<byte>> { ["pack.simdef"] = basePack });
        Assert.NotNull(baseline);
        byte[] mutated = AppendSection(basePack, ModeProfilesSectionId, 0, 1, ApgPayload());
        Assert.Throws<InvalidDataException>(() => SimDef.Load(new Dictionary<string, ReadOnlyMemory<byte>> { ["pack.simdef"] = mutated }));
        Assert.NotEqual(string.Empty, label);
    }

    [Fact]
    public void Section21OnBallisticRoleIsRejected()
    {
        byte[] basePack = ConfigBaker.Bake(ChaffYaml);
        byte[] mutated = AppendSection(basePack, ModeProfilesSectionId, 0, 1, ApgPayload());
        Assert.Throws<InvalidDataException>(() => SimDef.Load(new Dictionary<string, ReadOnlyMemory<byte>> { ["pack.simdef"] = mutated }));
    }

    // ---------------------------------------------------------------------
    // Runtime profile selection, bus, physical processing, snapshot/hash, allocation
    // ---------------------------------------------------------------------

    [Fact]
    public void RuntimeBusReflectsAuthoredProfileSelectionAcrossModeAndPrfSwitches()
    {
        SimDefSet assets = LoadRuntimeAssets();
        RadarDefinition runtime = assets.Radars[RadarKey];
        Assert.Equal(6, runtime.ModeProfiles.Length);
        Assert.Equal(RfRadarMode.Rws, runtime.ModeProfiles[0].Mode);
        Assert.Equal(RfPrfRegime.Mprf, runtime.ModeProfiles[0].Waveform.PrfRegime);
        Assert.Equal(RfPrfRegime.Lprf, runtime.ModeProfiles[1].Waveform.PrfRegime);
        Assert.Equal(RfRadarMode.Stt, runtime.ModeProfiles[2].Mode);
        Assert.Equal(RfPrfRegime.Mprf, runtime.ModeProfiles[2].Waveform.PrfRegime);
        Assert.Equal(RfPrfRegime.Lprf, runtime.ModeProfiles[3].Waveform.PrfRegime);
        Assert.Equal(50.0, runtime.ModeProfiles[3].FrontEnd.BlindSpeedHalfWidthMps);
        Assert.True(runtime.ModeProfiles[4].HasFrontEndOverride);
        Assert.True(runtime.ModeProfiles[4].FrontEnd.BypassCoherentFilter);
        Assert.False(runtime.ModeProfiles[4].HasReceiverOverride);
        Assert.Equal(RfRadarMode.Acm, runtime.ModeProfiles[5].Mode);
        Assert.True(runtime.ModeProfiles[5].HasReceiverOverride);
        Assert.Equal(1.0, runtime.ModeProfiles[5].Receiver.MinDetectableSignalW);

        RadarCommand initial = new() { PowerOn = true, Mode = RfRadarMode.Rws };
        SimWorld world = CreateSingleRadarWorld(assets, 12345UL, initial, out EntityHandle radar);

        // Default RWS selects the first authored RWS profile: MPRF at 15 kHz.
        Assert.True(AdvanceUntilRadarEmission(ref world, radar, 40, out RfEmission emission, out RfRadarMode mode));
        AssertRwsMprfDefaultEmission(in emission, mode);

        // OverridePrfRegime selects the exact authored (rws, lprf) profile.
        world.SetRadarCommand(radar, new RadarCommand
        {
            PowerOn = true,
            Mode = RfRadarMode.Rws,
            OverridePrfRegime = true,
            PrfRegime = RfPrfRegime.Lprf,
        });
        Assert.True(AdvanceUntilRadarEmission(ref world, radar, 40, out emission, out mode));
        Assert.Equal(RfRadarMode.Rws, mode);
        Assert.Equal(RfPrfRegime.Lprf, emission.PrfRegime);
        Assert.Equal(2000.0, emission.PrfHz);
        Assert.Equal(RfWaveformKind.PulseDopplerLprf, emission.WaveformKind);
        Assert.Equal(RfBand.X, emission.Band);
        Assert.Equal(10.0e9, emission.CenterFrequencyHz);
        Assert.Equal(1000000.0, emission.BandwidthHz);
        Assert.Equal(5.0e-6, emission.PulseWidthS);
        Assert.Equal(20000.0, emission.PeakPowerW);
        Assert.Equal(1.6, emission.SystemLossLin);
        Assert.Equal((ushort)1, emission.HopSetSize);
        Assert.Equal(RfPolarization.Horizontal, emission.Polarization);

        // Turning the override off ignores the supplied PRF regime and returns to the first RWS profile.
        world.SetRadarCommand(radar, new RadarCommand
        {
            PowerOn = true,
            Mode = RfRadarMode.Rws,
            OverridePrfRegime = false,
            PrfRegime = RfPrfRegime.Lprf,
        });
        Assert.True(AdvanceUntilRadarEmission(ref world, radar, 40, out emission, out mode));
        AssertRwsMprfDefaultEmission(in emission, mode);

        // STT + override + MPRF selects the fully overridden profile (24 kW, 250 kHz, 1.55 loss).
        world.SetRadarCommand(radar, new RadarCommand
        {
            PowerOn = true,
            Mode = RfRadarMode.Stt,
            OverridePrfRegime = true,
            PrfRegime = RfPrfRegime.Mprf,
        });
        Assert.True(AdvanceUntilRadarEmission(ref world, radar, 40, out emission, out mode));
        Assert.Equal(RfRadarMode.Stt, mode);
        Assert.Equal(RfPrfRegime.Mprf, emission.PrfRegime);
        Assert.Equal(15000.0, emission.PrfHz);
        Assert.Equal(RfWaveformKind.PulseDopplerMprf, emission.WaveformKind);
        Assert.Equal(250000.0, emission.BandwidthHz);
        Assert.Equal(24000.0, emission.PeakPowerW);
        Assert.Equal(1.55, emission.SystemLossLin);
        Assert.Equal(10.0e9, emission.CenterFrequencyHz);
        Assert.Equal(RfPolarization.Horizontal, emission.Polarization);

        // STT with an unconfigured PRF override falls back to the base radar waveform, not the STT profile.
        world.SetRadarCommand(radar, new RadarCommand
        {
            PowerOn = true,
            Mode = RfRadarMode.Stt,
            OverridePrfRegime = true,
            PrfRegime = RfPrfRegime.Hprf,
        });
        Assert.True(AdvanceUntilRadarEmission(ref world, radar, 40, out emission, out mode));
        Assert.Equal(RfRadarMode.Stt, mode);
        Assert.Equal(RfPrfRegime.Mprf, emission.PrfRegime);
        Assert.Equal(15000.0, emission.PrfHz);
        Assert.Equal(RfWaveformKind.PulseDopplerMprf, emission.WaveformKind);
        Assert.Equal(200000.0, emission.BandwidthHz);
        Assert.Equal(25000.0, emission.PeakPowerW);
        Assert.Equal(1.5, emission.SystemLossLin);

        // Without override selection the first authored STT profile wins even when a different PRF is named.
        world.SetRadarCommand(radar, new RadarCommand
        {
            PowerOn = true,
            Mode = RfRadarMode.Stt,
            OverridePrfRegime = false,
            PrfRegime = RfPrfRegime.Hprf,
        });
        Assert.True(AdvanceUntilRadarEmission(ref world, radar, 40, out emission, out mode));
        Assert.Equal(RfRadarMode.Stt, mode);
        Assert.Equal(RfPrfRegime.Mprf, emission.PrfRegime);
        Assert.Equal(15000.0, emission.PrfHz);
        Assert.Equal(250000.0, emission.BandwidthHz);
        Assert.Equal(24000.0, emission.PeakPowerW);
        Assert.Equal(1.55, emission.SystemLossLin);

        // An unconfigured mode (Tws) falls back to the base waveform even when an override is requested.
        world.SetRadarCommand(radar, new RadarCommand
        {
            PowerOn = true,
            Mode = RfRadarMode.Tws,
            OverridePrfRegime = true,
            PrfRegime = RfPrfRegime.Hprf,
        });
        Assert.True(AdvanceUntilRadarEmission(ref world, radar, 40, out emission, out mode));
        Assert.Equal(RfRadarMode.Tws, mode);
        Assert.Equal(RfPrfRegime.Mprf, emission.PrfRegime);
        Assert.Equal(15000.0, emission.PrfHz);
        Assert.Equal(RfWaveformKind.PulseDopplerMprf, emission.WaveformKind);
        Assert.Equal(200000.0, emission.BandwidthHz);
        Assert.Equal(25000.0, emission.PeakPowerW);
        Assert.Equal(1.5, emission.SystemLossLin);
    }

    [Fact]
    public void SetRadarCommandRejectsUndefinedPrfRegimeOnlyWhenOverrideIsEnabled()
    {
        SimDefSet assets = LoadRuntimeAssets();
        RadarCommand initial = new()
        {
            PowerOn = true,
            Mode = RfRadarMode.Rws,
            OverridePrfRegime = true,
            PrfRegime = RfPrfRegime.Lprf,
        };
        SimWorld world = CreateSingleRadarWorld(assets, 12345UL, initial, out EntityHandle radar);
        Assert.True(AdvanceUntilRadarEmission(ref world, radar, 40, out RfEmission emission, out RfRadarMode mode));
        Assert.Equal(RfRadarMode.Rws, mode);
        Assert.Equal(RfPrfRegime.Lprf, emission.PrfRegime);
        Assert.Equal(2000.0, emission.PrfHz);

        // Undefined PrfRegime is rejected when the override is active, and the stored command is unchanged.
        ArgumentOutOfRangeException rejected = Assert.Throws<ArgumentOutOfRangeException>(() =>
            world.SetRadarCommand(radar, new RadarCommand
            {
                PowerOn = true,
                Mode = RfRadarMode.Rws,
                OverridePrfRegime = true,
                PrfRegime = (RfPrfRegime)250,
            }));
        Assert.Equal("command", rejected.ParamName);
        Assert.True(AdvanceUntilRadarEmission(ref world, radar, 40, out emission, out mode));
        Assert.Equal(RfRadarMode.Rws, mode);
        Assert.Equal(RfPrfRegime.Lprf, emission.PrfRegime);
        Assert.Equal(2000.0, emission.PrfHz);

        Assert.Throws<ArgumentOutOfRangeException>(() =>
            world.SetRadarCommand(radar, new RadarCommand { PowerOn = true, Mode = (RfRadarMode)250 }));

        // The same undefined PrfRegime is ignored when OverridePrfRegime is false: selection uses the
        // first authored RWS profile and the world continues to advance normally.
        world.SetRadarCommand(radar, new RadarCommand
        {
            PowerOn = true,
            Mode = RfRadarMode.Rws,
            OverridePrfRegime = false,
            PrfRegime = (RfPrfRegime)250,
        });
        Assert.True(AdvanceUntilRadarEmission(ref world, radar, 40, out emission, out mode));
        AssertRwsMprfDefaultEmission(in emission, mode);
        SimWorld.AdvanceSteps(ref world, default, 8, Dt);
        Assert.True(world.Tick >= 8);
        Assert.Equal(32, Hash(in world).Length);
    }

    [Fact]
    public void RuntimeProfileReceiverCenterFrequencyDrivesDetectionAndTracking()
    {
        const double ProfileFrequencyHz = 9.5e9;
        string profileWaveform = MprfWaveformFields.Replace(
            "center_frequency_hz: 10000000000.0",
            "center_frequency_hz: 9500000000.0",
            StringComparison.Ordinal);
        string profileReceiver = SttReceiverFields.Replace(
            "center_frequency_hz: 10000000000.0",
            "center_frequency_hz: 9500000000.0",
            StringComparison.Ordinal);
        Assert.NotEqual(MprfWaveformFields, profileWaveform);
        Assert.NotEqual(SttReceiverFields, profileReceiver);
        string yaml = BaseRadarYaml + "\nmode_profiles:\n  - radar_mode: stt\n    waveform:\n" +
            Indent(profileWaveform, 6) + "\n    receiver:\n" + Indent(profileReceiver, 6) + "\n";
        SimDefSet assets = LoadAssetsWithRadar(yaml);
        RadarDefinition radarDef = assets.Radars[RadarKey];
        Assert.Equal(10.0e9, radarDef.Receiver.CenterFrequencyHz);
        Assert.True(radarDef.ModeProfiles[0].HasReceiverOverride);
        Assert.Equal(ProfileFrequencyHz, radarDef.ModeProfiles[0].Waveform.CenterFrequencyHz);
        Assert.Equal(ProfileFrequencyHz, radarDef.ModeProfiles[0].Receiver.CenterFrequencyHz);

        RadarCommand command = new()
        {
            PowerOn = true,
            Mode = RfRadarMode.Stt,
            OverridePrfRegime = true,
            PrfRegime = RfPrfRegime.Mprf,
        };
        SimWorld world = CreateSingleRadarWorld(assets, 12345UL, command, out EntityHandle radar);
        FlightState targetInit = Flight(30000.0, 0.0, 5000.0, 231.56, 0.0, 0.0, 0.0);
        EntityHandle target = world.SpawnAirframe(assets, TargetKey, AirKey, TerrainKey, in targetInit, faction: 2);
        world.SetAirframeInput(target, new PlayerInput { ThrottleLin = 0.0 });
        bool sawEmission = false;
        RfEmission observed = default;
        RfRadarMode observedMode = default;
        TrackSlot[] tracks = new TrackSlot[SimWorld.MaxTracksPerSlot];
        for (int step = 0; step < 100; step++)
        {
            SimWorld.AdvanceSteps(ref world, default, 1, Dt);
            ReadOnlySpan<RfEmission> emissions = world.GetRfBusEmissionsForTest();
            ReadOnlySpan<RfRadarMode> modes = world.GetRfBusModesForTest();
            for (int e = 0; e < emissions.Length; e++)
            {
                if (emissions[e].Emitter == radar)
                {
                    observed = emissions[e];
                    observedMode = modes[e];
                    sawEmission = true;
                }
            }
        }

        // The base receiver is tuned to 10 GHz; only the resolved profile's 9.5 GHz receiver can receive the
        // 9.5 GHz profile transmission, so detection, Firm tracking and the estimate below exercise the
        // profile receiver (including its center frequency) on the emitting tracker path.
        Assert.True(sawEmission);
        Assert.Equal(RfRadarMode.Stt, observedMode);
        Assert.Equal(ProfileFrequencyHz, observed.CenterFrequencyHz);
        Assert.Equal(RfPrfRegime.Mprf, observed.PrfRegime);
        Assert.Equal(15000.0, observed.PrfHz);
        Assert.Equal(RfWaveformKind.PulseDopplerMprf, observed.WaveformKind);
        int count = world.GetActiveRadarTracks(radar, tracks);
        Assert.True(CountFirmTarget(tracks, count, target) >= 1, "Expected a Firm target track when the non-base 9.5 GHz profile receiver is used.");
        uint trackId = FirstFirmTrackId(tracks, count);
        Assert.NotEqual(0u, trackId);
        Assert.True(world.TryGetRadarTrackEstimate(radar, trackId, world.Tick * Dt, out OrdnanceTrackEstimate estimate));
        Assert.True(estimate.Valid);
        Assert.InRange(estimate.PositionM.X, 20000.0, 40000.0);
    }

    [Fact]
    public void RuntimeProcessingOverridesChangeDetectabilityInSameEngagement()
    {
        SimDefSet assets = LoadRuntimeAssets();
        SimWorld world = CreateEngagementWorld(assets, 12345UL, out EngagementHandles handles);
        TrackSlot[] sttMprfTracks = new TrackSlot[SimWorld.MaxTracksPerSlot];
        TrackSlot[] sttLprfTracks = new TrackSlot[SimWorld.MaxTracksPerSlot];
        TrackSlot[] acmMprfTracks = new TrackSlot[SimWorld.MaxTracksPerSlot];
        TrackSlot[] samLprfTracks = new TrackSlot[SimWorld.MaxTracksPerSlot];
        int sttMprfEmits = 0;
        int sttLprfEmits = 0;
        int acmMprfEmits = 0;
        int samLprfEmits = 0;
        int samDwellEmits = 0;
        int lprfMaxTracks = 0;
        int acmMaxTracks = 0;
        int sttMprfFinal = 0;
        int samLprfFinal = 0;
        for (int step = 0; step < 80; step++)
        {
            SimWorld.AdvanceSteps(ref world, default, 1, Dt);
            ReadOnlySpan<RfEmission> emissions = world.GetRfBusEmissionsForTest();
            ReadOnlySpan<RfRadarMode> modes = world.GetRfBusModesForTest();
            Assert.Equal(emissions.Length, modes.Length);
            for (int e = 0; e < emissions.Length; e++)
            {
                RfEmission emission = emissions[e];
                RfRadarMode mode = modes[e];
                if (emission.Emitter == handles.SttMprf)
                {
                    sttMprfEmits++;
                    Assert.Equal(RfRadarMode.Stt, mode);
                    Assert.Equal(RfPrfRegime.Mprf, emission.PrfRegime);
                    Assert.Equal(15000.0, emission.PrfHz);
                    Assert.Equal(RfWaveformKind.PulseDopplerMprf, emission.WaveformKind);
                }
                else if (emission.Emitter == handles.SttLprf)
                {
                    sttLprfEmits++;
                    Assert.Equal(RfRadarMode.Stt, mode);
                    Assert.Equal(RfPrfRegime.Lprf, emission.PrfRegime);
                    Assert.Equal(2000.0, emission.PrfHz);
                    Assert.Equal(RfWaveformKind.PulseDopplerLprf, emission.WaveformKind);
                }
                else if (emission.Emitter == handles.AcmMprf)
                {
                    acmMprfEmits++;
                    Assert.Equal(RfRadarMode.Acm, mode);
                    Assert.Equal(RfPrfRegime.Mprf, emission.PrfRegime);
                    Assert.Equal(15000.0, emission.PrfHz);
                    Assert.Equal(RfWaveformKind.PulseDopplerMprf, emission.WaveformKind);
                    Assert.Equal(25000.0, emission.PeakPowerW);
                }
                else if (emission.Emitter == handles.SamLprf)
                {
                    samLprfEmits++;
                    // The mechanical scheduler may interleave background RWS raster dwells between
                    // directed Sam dwells; both resolve the LPRF waveform while only Sam carries the
                    // bypass-coherent-filter front-end override.
                    Assert.True(mode is RfRadarMode.Sam or RfRadarMode.Rws, $"Unexpected Sam radar bus mode {mode}.");
                    if (mode == RfRadarMode.Sam)
                    {
                        samDwellEmits++;
                    }

                    Assert.Equal(RfPrfRegime.Lprf, emission.PrfRegime);
                    Assert.Equal(2000.0, emission.PrfHz);
                    Assert.Equal(RfWaveformKind.PulseDopplerLprf, emission.WaveformKind);
                }
            }

            int nSttLprf = world.GetActiveRadarTracks(handles.SttLprf, sttLprfTracks);
            int nAcm = world.GetActiveRadarTracks(handles.AcmMprf, acmMprfTracks);
            if (nSttLprf > lprfMaxTracks)
            {
                lprfMaxTracks = nSttLprf;
            }

            if (nAcm > acmMaxTracks)
            {
                acmMaxTracks = nAcm;
            }

            sttMprfFinal = world.GetActiveRadarTracks(handles.SttMprf, sttMprfTracks);
            samLprfFinal = world.GetActiveRadarTracks(handles.SamLprf, samLprfTracks);
        }

        // Geometry sanity: both radars fly +200 m/s; the target recedes at +231.56 m/s.
        // Relative radial speed is ~31.56 m/s, within the LPRF blind half-width around vUnamb ~29.979 m/s.
        const double WavelengthM = 299792458.0 / 10.0e9;
        double vUnambLprf = WavelengthM * 2000.0 * 0.5;
        double relRadialMps = 231.56 - 200.0;
        double blindDistance = Math.Min(relRadialMps % vUnambLprf, vUnambLprf - (relRadialMps % vUnambLprf));
        Assert.True(blindDistance < 50.0, $"Fixture must put the target inside the LPRF blind zone; distance was {blindDistance:R} m/s.");
        Assert.True(vUnambLprf > 25.0 && vUnambLprf < 35.0);

        Assert.True(sttMprfEmits > 0);
        Assert.True(sttLprfEmits > 0);
        Assert.True(acmMprfEmits > 0);
        Assert.True(samLprfEmits > 0);
        Assert.True(samDwellEmits > 0);

        // MPRF STT with the authored profile overrides detects the target and forms a Firm track.
        Assert.True(sttMprfFinal >= 1, $"Expected MPRF STT to hold an active track, got {sttMprfFinal}.");
        int sttMprfFirmTarget = CountFirmTarget(sttMprfTracks, sttMprfFinal, handles.Target);
        Assert.True(sttMprfFirmTarget >= 1, "Expected MPRF STT to form a Firm track on the target.");
        uint sttTrackId = FirstFirmTrackId(sttMprfTracks, sttMprfFinal);
        Assert.NotEqual(0u, sttTrackId);
        Assert.True(world.TryGetRadarTrackEstimate(handles.SttMprf, sttTrackId, world.Tick * Dt, out OrdnanceTrackEstimate sttEstimate));
        Assert.True(sttEstimate.Valid);
        Assert.InRange(sttEstimate.PositionM.X, 20000.0, 40000.0);

        // Same LPRF waveform but with front_end.bypass_coherent_filter=true recovers detection despite blind speed.
        Assert.True(samLprfFinal >= 1, $"Expected bypassed-LPRF Sam to hold an active track, got {samLprfFinal}.");
        int samFirmTarget = CountFirmTarget(samLprfTracks, samLprfFinal, handles.Target);
        Assert.True(samFirmTarget >= 1, "Expected LPRF Sam with bypass_coherent_filter=true to form a Firm track on the blind-speed target.");
        uint samTrackId = FirstFirmTrackId(samLprfTracks, samLprfFinal);
        Assert.NotEqual(0u, samTrackId);
        Assert.True(world.TryGetRadarTrackEstimate(handles.SamLprf, samTrackId, world.Tick * Dt, out OrdnanceTrackEstimate samEstimate));
        Assert.True(samEstimate.Valid);
        Assert.InRange(samEstimate.PositionM.X, 20000.0, 40000.0);

        // Plain LPRF STT is cancelled by the blind-speed notch; the receiver override on Acm MPRF raises the
        // detection threshold to 1 W so the same MPRF waveform also produces no tracks.
        Assert.Equal(0, lprfMaxTracks);
        Assert.Equal(0, acmMaxTracks);
        Assert.Equal(0, world.GetActiveRadarTracks(handles.SttLprf, sttLprfTracks));
        Assert.Equal(0, world.GetActiveRadarTracks(handles.AcmMprf, acmMprfTracks));
    }

    [Fact]
    public void StateHashCoversPrfOverrideCommandFields()
    {
        SimDefSet assets = LoadRuntimeAssets();
        const ulong Seed = 12345UL;
        RadarCommand aCommand = new() { PowerOn = true, Mode = RfRadarMode.Rws };
        RadarCommand bCommand = new()
        {
            PowerOn = true,
            Mode = RfRadarMode.Rws,
            OverridePrfRegime = true,
            PrfRegime = RfPrfRegime.Mprf,
        };
        RadarCommand cCommand = new()
        {
            PowerOn = true,
            Mode = RfRadarMode.Rws,
            OverridePrfRegime = true,
            PrfRegime = RfPrfRegime.Lprf,
        };
        SimWorld worldA = CreateSingleRadarWorld(assets, Seed, aCommand, out EntityHandle radarA);
        SimWorld worldB = CreateSingleRadarWorld(assets, Seed, bCommand, out EntityHandle radarB);
        SimWorld worldC = CreateSingleRadarWorld(assets, Seed, cCommand, out EntityHandle radarC);
        RfEmission emissionA = default;
        RfEmission emissionB = default;
        RfEmission emissionC = default;
        bool sawA = false;
        bool sawB = false;
        bool sawC = false;
        for (int step = 0; step < 24; step++)
        {
            SimWorld.AdvanceSteps(ref worldA, default, 1, Dt);
            SimWorld.AdvanceSteps(ref worldB, default, 1, Dt);
            SimWorld.AdvanceSteps(ref worldC, default, 1, Dt);
            if (TryGetRadarEmission(worldA, radarA, out RfEmission eA, out RfRadarMode mA))
            {
                emissionA = eA;
                sawA = true;
                Assert.Equal(RfRadarMode.Rws, mA);
            }

            if (TryGetRadarEmission(worldB, radarB, out RfEmission eB, out RfRadarMode mB))
            {
                emissionB = eB;
                sawB = true;
                Assert.Equal(RfRadarMode.Rws, mB);
            }

            if (TryGetRadarEmission(worldC, radarC, out RfEmission eC, out RfRadarMode mC))
            {
                emissionC = eC;
                sawC = true;
                Assert.Equal(RfRadarMode.Rws, mC);
            }
        }

        Assert.True(sawA && sawB && sawC);
        // A (override off) and B (override on + MPRF) select the same first RWS profile and emit identical waveforms.
        Assert.Equal(RfPrfRegime.Mprf, emissionA.PrfRegime);
        Assert.Equal(RfPrfRegime.Mprf, emissionB.PrfRegime);
        Assert.Equal(15000.0, emissionA.PrfHz);
        Assert.Equal(15000.0, emissionB.PrfHz);
        Assert.Equal(RfWaveformKind.PulseDopplerMprf, emissionA.WaveformKind);
        Assert.Equal(RfWaveformKind.PulseDopplerMprf, emissionB.WaveformKind);
        Assert.Equal(emissionA.CenterFrequencyHz, emissionB.CenterFrequencyHz);
        Assert.Equal(emissionA.BandwidthHz, emissionB.BandwidthHz);
        Assert.Equal(emissionA.PeakPowerW, emissionB.PeakPowerW);
        Assert.Equal(RfPrfRegime.Lprf, emissionC.PrfRegime);
        Assert.Equal(2000.0, emissionC.PrfHz);
        Assert.Equal(RfWaveformKind.PulseDopplerLprf, emissionC.WaveformKind);

        byte[] hashA = Hash(in worldA);
        byte[] hashB = Hash(in worldB);
        byte[] hashC = Hash(in worldC);
        Assert.NotEqual(hashA, hashB);
        Assert.NotEqual(hashA, hashC);
        Assert.NotEqual(hashB, hashC);
        Assert.Equal(worldA.Tick, worldB.Tick);
        Assert.Equal(worldA.Tick, worldC.Tick);
    }

    [Fact]
    public void SnapshotRestorePreservesOverridesAndEngagementContinuation()
    {
        SimDefSet assets = LoadRuntimeAssets();
        SimWorld world = CreateEngagementWorld(assets, 12345UL, out EngagementHandles handles);
        TrackSlot[] sttTracks = new TrackSlot[SimWorld.MaxTracksPerSlot];
        TrackSlot[] samTracks = new TrackSlot[SimWorld.MaxTracksPerSlot];
        for (int step = 0; step < 80; step++)
        {
            SimWorld.AdvanceSteps(ref world, default, 1, Dt);
        }

        int sttCount = world.GetActiveRadarTracks(handles.SttMprf, sttTracks);
        int samCount = world.GetActiveRadarTracks(handles.SamLprf, samTracks);
        Assert.True(CountFirmTarget(sttTracks, sttCount, handles.Target) >= 1);
        Assert.True(CountFirmTarget(samTracks, samCount, handles.Target) >= 1);
        uint sttTrackId = FirstFirmTrackId(sttTracks, sttCount);
        uint samTrackId = FirstFirmTrackId(samTracks, samCount);
        Assert.NotEqual(0u, sttTrackId);
        Assert.NotEqual(0u, samTrackId);

        SimSnapshot snapshot = SimWorld.CaptureSnapshot(in world);
        Assert.Equal(18u, snapshot.Header.SchemaVersion);
        Assert.Equal(world.Tick, snapshot.State.Tick);
        Assert.Equal(world.ConfigSetHash, snapshot.Header.ConfigSetHash);
        byte[] hashWorld = Hash(in world);
        SimWorld snapshotState = snapshot.State;
        Assert.Equal(hashWorld, Hash(in snapshotState));

        // Scratch clone isolation and parity.
        SimWorld scratch = SimWorld.CreateMultiBody(Dt, 0UL, 16, 4096, assets.ConfigSetHash);
        SimWorld.CloneForScratch(in world, ref scratch);
        Assert.Equal(hashWorld, Hash(in scratch));
        SimWorld.AdvanceSteps(ref scratch, default, 6, Dt);
        Assert.Equal(hashWorld, Hash(in world));
        Assert.NotEqual(hashWorld, Hash(in scratch));

        // Restore into a fresh world: immediate hash parity, then lockstep continuation with identical emissions.
        SimWorld replay = SimWorld.CreateMultiBody(Dt, 0UL, 16, 4096, assets.ConfigSetHash);
        Assert.True(SimWorld.TryRestoreSnapshot(in snapshot, ref replay));
        Assert.Equal(hashWorld, Hash(in replay));
        Assert.Equal(world.Tick, replay.Tick);
        bool sttMprfSeen = false;
        bool sttLprfSeen = false;
        bool acmMprfSeen = false;
        bool samLprfSeen = false;
        bool samDwellSeen = false;
        for (int step = 0; step < 12; step++)
        {
            SimWorld.AdvanceSteps(ref world, default, 1, Dt);
            SimWorld.AdvanceSteps(ref replay, default, 1, Dt);
            Assert.Equal(Hash(in world), Hash(in replay));
            ReadOnlySpan<RfEmission> emissions = replay.GetRfBusEmissionsForTest();
            ReadOnlySpan<RfRadarMode> modes = replay.GetRfBusModesForTest();
            Assert.Equal(emissions.Length, modes.Length);
            for (int e = 0; e < emissions.Length; e++)
            {
                RfEmission emission = emissions[e];
                RfRadarMode mode = modes[e];
                if (emission.Emitter == handles.SttMprf)
                {
                    sttMprfSeen = true;
                    Assert.Equal(RfRadarMode.Stt, mode);
                    Assert.Equal(RfPrfRegime.Mprf, emission.PrfRegime);
                    Assert.Equal(15000.0, emission.PrfHz);
                    Assert.Equal(24000.0, emission.PeakPowerW);
                }
                else if (emission.Emitter == handles.SttLprf)
                {
                    sttLprfSeen = true;
                    Assert.Equal(RfRadarMode.Stt, mode);
                    Assert.Equal(RfPrfRegime.Lprf, emission.PrfRegime);
                    Assert.Equal(2000.0, emission.PrfHz);
                }
                else if (emission.Emitter == handles.AcmMprf)
                {
                    acmMprfSeen = true;
                    Assert.Equal(RfRadarMode.Acm, mode);
                    Assert.Equal(RfPrfRegime.Mprf, emission.PrfRegime);
                    Assert.Equal(15000.0, emission.PrfHz);
                }
                else if (emission.Emitter == handles.SamLprf)
                {
                    samLprfSeen = true;
                    Assert.True(mode is RfRadarMode.Sam or RfRadarMode.Rws, $"Unexpected Sam radar bus mode {mode}.");
                    if (mode == RfRadarMode.Sam)
                    {
                        samDwellSeen = true;
                    }

                    Assert.Equal(RfPrfRegime.Lprf, emission.PrfRegime);
                    Assert.Equal(2000.0, emission.PrfHz);
                }
            }
        }

        Assert.True(sttMprfSeen && sttLprfSeen && acmMprfSeen && samLprfSeen && samDwellSeen);
        int sttAfter = replay.GetActiveRadarTracks(handles.SttMprf, sttTracks);
        int samAfter = replay.GetActiveRadarTracks(handles.SamLprf, samTracks);
        Assert.True(CountFirmTarget(sttTracks, sttAfter, handles.Target) >= 1);
        Assert.True(CountFirmTarget(samTracks, samAfter, handles.Target) >= 1);
        Assert.True(replay.TryGetRadarTrackEstimate(handles.SttMprf, sttTrackId, replay.Tick * Dt, out OrdnanceTrackEstimate sttEstimate));
        Assert.True(sttEstimate.Valid);
        Assert.True(replay.TryGetRadarTrackEstimate(handles.SamLprf, samTrackId, replay.Tick * Dt, out OrdnanceTrackEstimate samEstimate));
        Assert.True(samEstimate.Valid);
    }

    [Fact]
    public void WarmedModeSwitchingAndBusObservationAllocateZeroBytesAndGen0()
    {
        SimDefSet assets = LoadRuntimeAssets();
        SimWorld world = CreateEngagementWorld(assets, 12345UL, out EngagementHandles handles);
        RadarCommand[] switchCommands =
        [
            new RadarCommand { PowerOn = true, Mode = RfRadarMode.Rws },
            new RadarCommand { PowerOn = true, Mode = RfRadarMode.Rws, OverridePrfRegime = true, PrfRegime = RfPrfRegime.Lprf },
            new RadarCommand { PowerOn = true, Mode = RfRadarMode.Stt, OverridePrfRegime = true, PrfRegime = RfPrfRegime.Lprf },
            new RadarCommand { PowerOn = true, Mode = RfRadarMode.Stt, OverridePrfRegime = true, PrfRegime = RfPrfRegime.Mprf },
        ];
        TrackSlot[] stableTracks = new TrackSlot[SimWorld.MaxTracksPerSlot];

        // Warm up detection/track paths on all four radars until the always-on Sam detector holds a Firm track.
        uint stableTrackId = 0;
        for (int step = 0; step < 120; step++)
        {
            SimWorld.AdvanceSteps(ref world, default, 1, Dt);
            int n = world.GetActiveRadarTracks(handles.SamLprf, stableTracks);
            stableTrackId = FirstFirmTrackId(stableTracks, n);
            if (stableTrackId != 0 && world.GetActiveRadarTracks(handles.SttMprf, stableTracks) > 0)
            {
                break;
            }
        }

        Assert.NotEqual(0u, stableTrackId);

        // Warm every switching/bus/query branch with the same pattern used for the measured region.
        for (int warm = 0; warm < 64; warm++)
        {
            if ((warm & 7) == 0)
            {
                int commandIndex = (warm >> 3) & 3;
                world.SetRadarCommand(handles.SttMprf, in switchCommands[commandIndex]);
            }

            SimWorld.AdvanceSteps(ref world, default, 1, Dt);
            ReadOnlySpan<RfEmission> warmEmissions = world.GetRfBusEmissionsForTest();
            ReadOnlySpan<RfRadarMode> warmModes = world.GetRfBusModesForTest();
            for (int e = 0; e < warmEmissions.Length; e++)
            {
                _ = warmModes[e];
            }

            _ = world.GetActiveRadarTracks(handles.SamLprf, stableTracks);
            _ = world.TryGetRadarTrackEstimate(handles.SamLprf, stableTrackId, world.Tick * Dt, out _);
        }

        // Re-verify the stable track before measuring; the measured region itself performs no assertions or formatting.
        stableTracks = new TrackSlot[SimWorld.MaxTracksPerSlot];
        int stableBefore = world.GetActiveRadarTracks(handles.SamLprf, stableTracks);
        stableTrackId = FirstFirmTrackId(stableTracks, stableBefore);
        Assert.NotEqual(0u, stableTrackId);
        Assert.True(CountFirmTarget(stableTracks, stableBefore, handles.Target) >= 1);
        SimWorld.AdvanceSteps(ref world, default, 16, Dt);

        long allocBefore = GC.GetAllocatedBytesForCurrentThread();
        int gen0Before = GC.CollectionCount(0);
        int switcherEmits = 0;
        int mprfEmits = 0;
        int lprfEmits = 0;
        int rwsModeEmits = 0;
        int sttModeEmits = 0;
        int totalBusObserved = 0;
        int stableEmits = 0;
        bool stableFirmEveryTick = true;
        bool stableEstimateOk = true;
        for (int step = 0; step < 32; step++)
        {
            if ((step & 7) == 0)
            {
                int commandIndex = (step >> 3) & 3;
                world.SetRadarCommand(handles.SttMprf, in switchCommands[commandIndex]);
            }

            SimWorld.AdvanceSteps(ref world, default, 1, Dt);
            ReadOnlySpan<RfEmission> emissions = world.GetRfBusEmissionsForTest();
            ReadOnlySpan<RfRadarMode> modes = world.GetRfBusModesForTest();
            totalBusObserved += emissions.Length;
            for (int e = 0; e < emissions.Length; e++)
            {
                RfEmission emission = emissions[e];
                RfRadarMode mode = modes[e];
                if (emission.Emitter == handles.SttMprf)
                {
                    switcherEmits++;
                    if (emission.PrfRegime == RfPrfRegime.Mprf)
                    {
                        mprfEmits++;
                    }
                    else if (emission.PrfRegime == RfPrfRegime.Lprf)
                    {
                        lprfEmits++;
                    }

                    if (mode == RfRadarMode.Rws)
                    {
                        rwsModeEmits++;
                    }
                    else if (mode == RfRadarMode.Stt)
                    {
                        sttModeEmits++;
                    }
                }
                else if (emission.Emitter == handles.SamLprf)
                {
                    stableEmits++;
                }
            }

            int activeStable = world.GetActiveRadarTracks(handles.SamLprf, stableTracks);
            bool foundFirm = false;
            for (int t = 0; t < activeStable; t++)
            {
                if (stableTracks[t].State == TrackLifecycleState.Firm && stableTracks[t].TrackId == stableTrackId && stableTracks[t].LastTargetHint == handles.Target)
                {
                    foundFirm = true;
                }
            }

            if (!foundFirm)
            {
                stableFirmEveryTick = false;
            }

            if (!world.TryGetRadarTrackEstimate(handles.SamLprf, stableTrackId, world.Tick * Dt, out _))
            {
                stableEstimateOk = false;
            }
        }

        long allocAfter = GC.GetAllocatedBytesForCurrentThread();
        int gen0After = GC.CollectionCount(0);

        // Assertions run after the measured region so failure formatting cannot perturb the counters.
        Assert.Equal(0L, allocAfter - allocBefore);
        Assert.Equal(gen0Before, gen0After);
        Assert.True(switcherEmits > 0, $"Expected emitted dwells from the switching radar, got {switcherEmits}.");
        Assert.True(mprfEmits > 0, $"Expected MPRF emissions during switching, got {mprfEmits}.");
        Assert.True(lprfEmits > 0, $"Expected LPRF emissions during switching, got {lprfEmits}.");
        Assert.True(rwsModeEmits > 0, $"Expected RWS emissions during switching, got {rwsModeEmits}.");
        Assert.True(sttModeEmits > 0, $"Expected STT emissions during switching, got {sttModeEmits}.");
        Assert.True(stableEmits > 0, $"Expected stable radar emissions during measurement, got {stableEmits}.");
        Assert.True(totalBusObserved > 0);
        Assert.True(stableFirmEveryTick, "Expected the stable Sam LPRF radar to hold its Firm track every measured tick.");
        Assert.True(stableEstimateOk, "Expected TryGetRadarTrackEstimate to succeed on every measured tick.");
    }

    // ---------------------------------------------------------------------
    // Helpers: YAML fixtures
    // ---------------------------------------------------------------------

    private static string Indent(string text, int spaces)
    {
        string pad = new(' ', spaces);
        return pad + text.Replace("\n", "\n" + pad, StringComparison.Ordinal);
    }

    private static string BuildBaseRadarYaml()
    {
        var builder = new StringBuilder();
        builder.Append("role: radar\n");
        builder.Append("aperture:\n").Append(Indent(ApertureFields, 2)).Append('\n');
        builder.Append("waveform:\n").Append(Indent(MprfWaveformFields, 2)).Append('\n');
        builder.Append("receiver:\n").Append(Indent(BaseReceiverFields, 2)).Append('\n');
        builder.Append("tracker:\n").Append(Indent(TrackerFields, 2)).Append('\n');
        return builder.ToString();
    }

    private static string BuildApgModeProfilesYaml()
    {
        var builder = new StringBuilder();
        builder.Append("mode_profiles:\n");
        builder.Append("  - radar_mode: rws\n");
        builder.Append("    waveform:\n").Append(Indent(MprfWaveformFields, 6)).Append('\n');
        builder.Append("  - radar_mode: rws\n");
        builder.Append("    waveform:\n").Append(Indent(LprfWaveformFields, 6)).Append('\n');
        builder.Append("  - radar_mode: stt\n");
        builder.Append("    waveform:\n").Append(Indent(SttMprfWaveformFields, 6)).Append('\n');
        builder.Append("    receiver:\n").Append(Indent(SttReceiverFields, 6)).Append('\n');
        builder.Append("    front_end:\n").Append(Indent(SttFrontEndFields, 6)).Append('\n');
        builder.Append("    ccm:\n").Append(Indent(SttCcmFields, 6)).Append('\n');
        return builder.ToString();
    }

    private static string BuildRuntimeModeProfilesYaml()
    {
        // APG-style rws MPRF default, rws LPRF override and fully overridden stt MPRF, plus three
        // profiles used to isolate physical processing effects: plain LPRF STT (blind-speed notch
        // widened to 50 m/s), bypassed-coherent-filter LPRF Sam (front_end override) and high-threshold
        // MPRF Acm (receiver override min_detectable_signal_w = 1 W).
        var builder = new StringBuilder(ApgModeProfilesYaml);
        builder.Append("  - radar_mode: stt\n");
        builder.Append("    waveform:\n").Append(Indent(LprfWaveformFields, 6)).Append('\n');
        builder.Append("    front_end:\n");
        builder.Append("      blind_speed_half_width_mps: 50.0\n");
        builder.Append("  - radar_mode: sam\n");
        builder.Append("    waveform:\n").Append(Indent(LprfWaveformFields, 6)).Append('\n');
        builder.Append("    front_end:\n");
        builder.Append("      bypass_coherent_filter: true\n");
        builder.Append("  - radar_mode: acm\n");
        builder.Append("    waveform:\n").Append(Indent(MprfWaveformFields, 6)).Append('\n');
        builder.Append("    receiver:\n").Append(Indent(AcmReceiverFields, 6)).Append('\n');
        return builder.ToString();
    }

    private static string BuildGridModeProfilesYaml(RfRadarMode[] modes, RfPrfRegime[] prfs)
    {
        var builder = new StringBuilder();
        builder.Append("mode_profiles:\n");
        for (int m = 0; m < modes.Length; m++)
        {
            for (int r = 0; r < prfs.Length; r++)
            {
                string fields = prfs[r] switch
                {
                    RfPrfRegime.Mprf => MprfWaveformFields,
                    RfPrfRegime.Lprf => LprfWaveformFields,
                    RfPrfRegime.Hprf => HprfWaveformFields,
                    RfPrfRegime.Cw => CwWaveformFields,
                    _ => throw new InvalidOperationException("Unexpected PRF regime."),
                };
                builder.Append("  - radar_mode: ").Append(RadarModeYaml(modes[m])).Append('\n');
                builder.Append("    waveform:\n").Append(Indent(fields, 6)).Append('\n');
            }
        }

        return builder.ToString();
    }

    private static string RadarModeYaml(RfRadarMode mode) => mode switch
    {
        RfRadarMode.Rws => "rws",
        RfRadarMode.Vs => "vs",
        RfRadarMode.Tws => "tws",
        RfRadarMode.Sam => "sam",
        RfRadarMode.Stt => "stt",
        RfRadarMode.Acm => "acm",
        RfRadarMode.Ram => "ram",
        _ => throw new InvalidOperationException("Unexpected radar mode."),
    };

    private static string ComponentYaml(string type, string fields) =>
        "component: " + type + "\nspec:\n" + Indent(fields, 2) + "\n";

    private static string ReceiverComponentFields() =>
        SttReceiverFields.Replace("noise_figure_lin: 2.2", "noise_figure_lin: 2.9", StringComparison.Ordinal);

    private static string FrontEndComponentFields() =>
        SttFrontEndFields.Replace("blind_speed_half_width_mps: 4.0", "blind_speed_half_width_mps: 9.0", StringComparison.Ordinal);

    private static string CcmComponentFields() =>
        SttCcmFields.Replace("slc_null_depth_lin: 0.02", "slc_null_depth_lin: 0.05", StringComparison.Ordinal);

    private static Dictionary<string, string> ComponentResolver() => new(StringComparer.Ordinal)
    {
        ["components/rf-waveform.yaml"] = ComponentYaml("rf_waveform", MprfWaveformFields),
        ["components/rf-receiver.yaml"] = ComponentYaml("rf_receiver", ReceiverComponentFields()),
        ["components/rf-front-end.yaml"] = ComponentYaml("rf_front_end", FrontEndComponentFields()),
        ["components/rf-ccm.yaml"] = ComponentYaml("rf_ccm", CcmComponentFields()),
        ["components/base-receiver.yaml"] = ComponentYaml("rf_receiver", BaseReceiverFields),
    };

    private static string BuildModularModeProfilesYaml() => """
        mode_profiles:
          - radar_mode: rws
            waveform:
              ref: components/rf-waveform.yaml
          - radar_mode: rws
            waveform:
              ref: components/rf-waveform.yaml
              override:
                kind: pulse_doppler_lprf
                prf_regime: lprf
                eccm_flags: [slb]
                bandwidth_hz: 1000000.0
                prf_hz: 2000.0
                pulse_width_s: 0.000005
                hop_set_size: 1
                peak_power_w: 20000.0
                system_loss_lin: 1.6
          - radar_mode: stt
            waveform:
              ref: components/rf-waveform.yaml
              override:
                bandwidth_hz: 250000.0
                peak_power_w: 24000.0
                system_loss_lin: 1.55
            receiver:
              ref: components/rf-receiver.yaml
              override:
                noise_figure_lin: 2.2
            front_end:
              ref: components/rf-front-end.yaml
              override:
                blind_speed_half_width_mps: 4.0
            ccm:
              ref: components/rf-ccm.yaml
              override:
                slc_null_depth_lin: 0.02
        """;

    private static string BuildInvalidModeProfileYaml(string mutation)
    {
        static string Apg(string profiles) => BaseRadarYaml + "\n" + profiles;
        static string MutateProfile(string oldValue, string newValue)
        {
            string mutated = ApgModeProfilesYaml.Replace(oldValue, newValue, StringComparison.Ordinal);
            Assert.NotEqual(ApgModeProfilesYaml, mutated);
            return Apg(mutated);
        }

        switch (mutation)
        {
            case "duplicate-pair":
                return MutateProfile("  - radar_mode: stt\n", "  - radar_mode: rws\n");
            case "empty-list":
                return Apg("mode_profiles: []\n");
            case "too-many-33":
                {
                    var builder = new StringBuilder("mode_profiles:\n");
                    for (int i = 0; i < 33; i++)
                    {
                        builder.Append("  - radar_mode: rws\n");
                        builder.Append("    waveform:\n").Append(Indent(MprfWaveformFields, 6)).Append('\n');
                    }

                    return Apg(builder.ToString());
                }

            case "unknown-mode-upper":
                return MutateProfile("  - radar_mode: stt\n", "  - radar_mode: STT\n");
            case "unknown-mode-mixed":
                return MutateProfile("  - radar_mode: stt\n", "  - radar_mode: Rws\n");
            case "unknown-mode-unknown":
                return MutateProfile("  - radar_mode: stt\n", "  - radar_mode: foo\n");
            case "unknown-mode-empty":
                return MutateProfile("  - radar_mode: stt\n", "  - radar_mode: \"\"\n");
            case "missing-mode":
                return Apg("mode_profiles:\n  - waveform:\n" + Indent(MprfWaveformFields, 6) + "\n");
            case "missing-waveform":
                return Apg("mode_profiles:\n  - radar_mode: stt\n");
            case "unknown-entry-key":
                return MutateProfile("  - radar_mode: stt\n", "  - radar_mode: stt\n    bogus_entry_key: 1\n");
            case "unknown-waveform-key":
                return MutateProfile("      peak_power_w: 25000.0\n", "      peak_power_w: 25000.0\n      bogus_waveform_key: 1\n");
            case "unknown-receiver-key":
                return MutateProfile("      noise_figure_lin: 2.2\n", "      noise_figure_lin: 2.2\n      bogus_receiver_key: 1\n");
            case "unknown-front-end-key":
                return MutateProfile("      false_alarm_probability_pfa: 5e-7\n", "      false_alarm_probability_pfa: 5e-7\n      bogus_front_end_key: 1\n");
            case "unknown-ccm-key":
                return MutateProfile("      slb_guard_ratio_lin: 3.5\n", "      slb_guard_ratio_lin: 3.5\n      bogus_ccm_key: 1\n");
            case "invalid-duty-cycle":
                return MutateProfile("      pulse_width_s: 0.000005\n", "      pulse_width_s: 0.0006\n");
            case "reserved-kind-sar":
                return MutateProfile("      kind: pulse_doppler_lprf\n", "      kind: reserved_sar\n");
            case "reserved-kind-gmti":
                return MutateProfile("      kind: pulse_doppler_lprf\n", "      kind: reserved_gmti\n");
            case "reserved-kind-passive-return":
                return MutateProfile("      kind: pulse_doppler_lprf\n", "      kind: passive_return\n");
            case "one-way-receiver-override":
                return MutateProfile("      role: two_way_radar\n", "      role: one_way_intercept\n");
            case "invalid-receiver-override-noise":
                return MutateProfile("      noise_figure_lin: 2.2\n", "      noise_figure_lin: 0.0\n");
            case "invalid-front-end-pfa-zero":
                return MutateProfile("      false_alarm_probability_pfa: 5e-7\n", "      false_alarm_probability_pfa: 0.0\n");
            case "invalid-front-end-pfa-one":
                return MutateProfile("      false_alarm_probability_pfa: 5e-7\n", "      false_alarm_probability_pfa: 1.0\n");
            case "invalid-front-end-pfa-above-one":
                return MutateProfile("      false_alarm_probability_pfa: 5e-7\n", "      false_alarm_probability_pfa: 1.5\n");
            case "invalid-ccm-slc-zero":
                return MutateProfile("      slc_null_depth_lin: 0.02\n", "      slc_null_depth_lin: 0.0\n");
            case "invalid-ccm-slc-above-one":
                return MutateProfile("      slc_null_depth_lin: 0.02\n", "      slc_null_depth_lin: 1.25\n");
            case "missing-top-level-aperture-field":
                {
                    string baseMissing = BaseRadarYaml.Replace("  mechanical_slew_rate_radps: 2.0\n", string.Empty, StringComparison.Ordinal);
                    Assert.NotEqual(BaseRadarYaml, baseMissing);
                    return baseMissing + "\n" + ApgModeProfilesYaml;
                }

            case "missing-top-level-peak-power":
                {
                    string baseMissing = BaseRadarYaml.Replace(
                        "  peak_power_w: 25000.0\n  system_loss_lin: 1.5\nreceiver:",
                        "  system_loss_lin: 1.5\nreceiver:",
                        StringComparison.Ordinal);
                    Assert.NotEqual(BaseRadarYaml, baseMissing);
                    return baseMissing + "\n" + ApgModeProfilesYaml;
                }

            default:
                throw new InvalidOperationException($"Unknown invalid mode-profile YAML mutation '{mutation}'.");
        }
    }

    // ---------------------------------------------------------------------
    // Helpers: C# validation
    // ---------------------------------------------------------------------

    private static void AssertCSharpProfileRejected(string mutation)
    {
        RadarDefinition baseRadar = LoadRadar("radar.simdef", ConfigBaker.Bake(BaseRadarYaml)).Radars["radar.simdef"];
        RadarDefinition loaded = LoadRadar("radar.simdef", ConfigBaker.Bake(ApgRadarYaml)).Radars["radar.simdef"];
        RadarModeProfile[] valid = new RadarModeProfile[3];
        loaded.ModeProfiles.CopyTo(valid);
        RadarModeProfile[] profiles = (RadarModeProfile[])valid.Clone();
        bool expectArgumentException = false;
        switch (mutation)
        {
            case "undefined-mode":
                profiles[0] = profiles[0] with { Mode = (RfRadarMode)7 };
                break;
            case "reserved-sar":
                profiles[0] = profiles[0] with { Waveform = profiles[0].Waveform with { WaveformKind = RfWaveformKind.ReservedSar } };
                break;
            case "reserved-gmti":
                profiles[0] = profiles[0] with { Waveform = profiles[0].Waveform with { WaveformKind = RfWaveformKind.ReservedGmti } };
                break;
            case "passive-return":
                profiles[0] = profiles[0] with { Waveform = profiles[0].Waveform with { WaveformKind = RfWaveformKind.PassiveReturn } };
                break;
            case "duty-above-one":
                profiles[0] = profiles[0] with { Waveform = profiles[0].Waveform with { PulseWidthS = 0.001 } };
                break;
            case "zero-center-frequency":
                profiles[0] = profiles[0] with { Waveform = profiles[0].Waveform with { CenterFrequencyHz = 0.0 } };
                break;
            case "invalid-prf-negative":
                profiles[0] = profiles[0] with { Waveform = profiles[0].Waveform with { PrfHz = -1.0 } };
                break;
            case "one-way-receiver":
                profiles[2] = profiles[2] with { Receiver = profiles[2].Receiver with { Role = RfReceiverRole.OneWayIntercept } };
                break;
            case "invalid-receiver-noise":
                profiles[2] = profiles[2] with { Receiver = profiles[2].Receiver with { NoiseFigureLin = 0.0 } };
                break;
            case "invalid-front-end-pfa-zero":
                profiles[2] = profiles[2] with { FrontEnd = profiles[2].FrontEnd with { FalseAlarmProbabilityPfa = 0.0 } };
                break;
            case "invalid-front-end-pfa-above-one":
                profiles[2] = profiles[2] with { FrontEnd = profiles[2].FrontEnd with { FalseAlarmProbabilityPfa = 1.5 } };
                break;
            case "invalid-front-end-cfar-negative":
                profiles[2] = profiles[2] with { FrontEnd = profiles[2].FrontEnd with { CfarReferenceCellsHalfN = -1 } };
                break;
            case "invalid-ccm-slc-zero":
                profiles[2] = profiles[2] with { Ccm = profiles[2].Ccm with { SlcNullDepthLin = 0.0 } };
                break;
            case "invalid-ccm-slc-above-one":
                profiles[2] = profiles[2] with { Ccm = profiles[2].Ccm with { SlcNullDepthLin = 1.5 } };
                break;
            case "invalid-ccm-slb-zero":
                profiles[2] = profiles[2] with { Ccm = profiles[2].Ccm with { SlbGuardRatioLin = 0.0 } };
                break;
            case "duplicate-pair":
                profiles = [valid[0], valid[0] with { Waveform = valid[0].Waveform with { PeakPowerW = 1000.0 } }];
                expectArgumentException = true;
                break;
            case "too-many-33":
                profiles = new RadarModeProfile[33];
                for (int i = 0; i < profiles.Length; i++)
                {
                    profiles[i] = valid[i % valid.Length];
                }

                expectArgumentException = false;
                break;
            default:
                throw new InvalidOperationException($"Unknown C# profile mutation '{mutation}'.");
        }

        Exception? error = Record.Exception(() => baseRadar.WithModeProfiles(profiles));
        if (expectArgumentException)
        {
            Assert.IsType<ArgumentException>(error);
        }
        else
        {
            ArgumentOutOfRangeException outOfRange = Assert.IsType<ArgumentOutOfRangeException>(error);
            Assert.NotEqual(string.Empty, outOfRange.Message);
        }
    }

    // ---------------------------------------------------------------------
    // Helpers: binary section framing and tampering
    // ---------------------------------------------------------------------

    private static byte[] ApgPayload()
    {
        byte[] baked = ConfigBaker.Bake(ApgRadarYaml);
        int offset = FindSectionOffset(baked, ModeProfilesSectionId);
        Assert.True(offset >= HeaderSize);
        Assert.Equal(ApgPayloadBytes, (int)ReadUInt32(baked, offset + 8));
        byte[] payload = new byte[ApgPayloadBytes];
        Array.Copy(baked, offset + SectionHeaderSize, payload, 0, payload.Length);
        return payload;
    }

    private static byte[] BuildMalformedModeProfilePack(string mutation)
    {
        byte[] multi = ConfigBaker.Bake(ApgRadarYaml);
        byte[] legacy = ConfigBaker.Bake(BaseRadarYaml);
        byte[] payload = ApgPayload();
        int offset = FindSectionOffset(multi, ModeProfilesSectionId);
        Assert.True(offset >= HeaderSize);
        switch (mutation)
        {
            case "truncated-section-header":
                return TruncatePack(multi, offset + 6);
            case "truncated-section-payload-raw":
                return TruncatePack(multi, multi.Length - 1);
            case "payload-short-by-one":
                return ReplaceSection(multi, ModeProfilesSectionId, 0, 1, payload.AsSpan(0, payload.Length - 1));
            case "payload-short-mid-profile":
                return ReplaceSection(multi, ModeProfilesSectionId, 0, 1, payload.AsSpan(0, 100));
            case "payload-only-count":
                return ReplaceSection(multi, ModeProfilesSectionId, 0, 1, payload.AsSpan(0, 1));
            case "empty-payload":
                return AppendSection(legacy, ModeProfilesSectionId, 0, 1, ReadOnlySpan<byte>.Empty);
            case "payload-trailing-byte":
                {
                    byte[] trailing = new byte[payload.Length + 1];
                    payload.CopyTo(trailing, 0);
                    trailing[^1] = 0;
                    return ReplaceSection(multi, ModeProfilesSectionId, 0, 1, trailing);
                }

            case "count-zero":
                return ReplaceSection(multi, ModeProfilesSectionId, 0, 1, new byte[] { 0 });
            case "count-33":
                return ReplaceSection(multi, ModeProfilesSectionId, 0, 1, new byte[] { 33 });
            case "count-255":
                return ReplaceSection(multi, ModeProfilesSectionId, 0, 1, new byte[] { 255 });
            case "count-32-short":
                return ReplaceSection(multi, ModeProfilesSectionId, 0, 1, new byte[] { 32, 0, 0 });
            case "override-flags-0x08":
                return PatchPayloadByte(multi, Profile0Start + 1, 0x08);
            case "override-flags-0x80":
                return PatchPayloadByte(multi, Profile0Start + 1, 0x80);
            case "section-flags-one":
                return PatchUInt16(multi, offset + 2, 1);
            case "section-flags-two":
                return PatchUInt16(multi, offset + 2, 2);
            case "section-version-two":
                return PatchUInt16(multi, offset + 4, 2);
            case "section-reserved-nonzero":
                return PatchUInt16(multi, offset + 6, 1);
            case "duplicate-section":
                return AppendSection(multi, ModeProfilesSectionId, 0, 1, payload);
            case "out-of-order-section-21-before-20":
                {
                    string alphaBetaBase = BaseRadarYaml.Replace("tracker:\n  init_m: 2", "tracker:\n  kind: alpha_beta\n  init_m: 2", StringComparison.Ordinal);
                    Assert.NotEqual(BaseRadarYaml, alphaBetaBase);
                    byte[] alphaBeta = ConfigBaker.Bake(alphaBetaBase + "\n" + ApgModeProfilesYaml);
                    int tierOffset = FindSectionOffset(alphaBeta, TrackerSectionId);
                    int profilesOffset = FindSectionOffset(alphaBeta, ModeProfilesSectionId);
                    Assert.True(tierOffset >= HeaderSize && profilesOffset > tierOffset);
                    return SwapLastTwoSections(alphaBeta);
                }

            case "declared-length-short-unconsumed":
                return PatchUInt32(multi, offset + 8, (uint)(ApgPayloadBytes - 1));
            case "declared-length-long-past-body":
                return PatchUInt32(multi, offset + 8, (uint)(ApgPayloadBytes + 1));
            case "undefined-mode-7":
                return PatchPayloadByte(multi, Profile0Start, 7);
            case "undefined-mode-255":
                return PatchPayloadByte(multi, Profile0Start, 255);
            case "reserved-kind-sar-byte":
                return PatchPayloadByte(multi, Profile0WaveformStart + 4, (byte)RfWaveformKind.ReservedSar);
            case "reserved-kind-gmti-byte":
                return PatchPayloadByte(multi, Profile0WaveformStart + 4, (byte)RfWaveformKind.ReservedGmti);
            case "passive-return-kind-byte":
                return PatchPayloadByte(multi, Profile0WaveformStart + 4, (byte)RfWaveformKind.PassiveReturn);
            case "undefined-kind-255":
                return PatchPayloadByte(multi, Profile0WaveformStart + 4, 255);
            case "duty-above-one":
                return PatchPayloadDouble(multi, Profile0WaveformStart + 36, 0.001);
            case "nan-waveform-center":
                return PatchPayloadDouble(multi, Profile0WaveformStart + 12, double.NaN);
            case "one-way-receiver":
                return PatchPayloadByte(multi, Profile2ReceiverStart, (byte)RfReceiverRole.OneWayIntercept);
            case "invalid-receiver-noise":
                return PatchPayloadDouble(multi, Profile2ReceiverStart + 29, 0.0);
            case "invalid-front-end-pfa-zero":
                return PatchPayloadDouble(multi, Profile2FrontEndStart, 0.0);
            case "invalid-front-end-pfa-above-one":
                return PatchPayloadDouble(multi, Profile2FrontEndStart, 1.5);
            case "invalid-front-end-cfar-negative":
                return PatchPayloadInt32(multi, Profile2FrontEndStart + 64, -1);
            case "invalid-ccm-slc-zero":
                return PatchPayloadDouble(multi, Profile2CcmStart + 8, 0.0);
            case "invalid-ccm-slc-above-one":
                return PatchPayloadDouble(multi, Profile2CcmStart + 8, 1.5);
            case "invalid-ccm-slb-zero":
                return PatchPayloadDouble(multi, Profile2CcmStart, 0.0);
            case "duplicate-pair":
                return PatchPayloadByte(multi, Profile2Start, (byte)RfRadarMode.Rws);
            default:
                throw new InvalidOperationException($"Unknown malformed section 21 mutation '{mutation}'.");
        }
    }

    private static byte[] PatchPayloadByte(byte[] pack, int payloadOffset, byte value)
    {
        byte[] clone = (byte[])pack.Clone();
        int offset = FindSectionOffset(clone, ModeProfilesSectionId);
        Assert.True(offset >= HeaderSize);
        clone[offset + SectionHeaderSize + payloadOffset] = value;
        return clone;
    }

    private static byte[] PatchPayloadDouble(byte[] pack, int payloadOffset, double value)
    {
        byte[] clone = (byte[])pack.Clone();
        int offset = FindSectionOffset(clone, ModeProfilesSectionId);
        Assert.True(offset >= HeaderSize);
        BinaryPrimitives.WriteDoubleLittleEndian(clone.AsSpan(offset + SectionHeaderSize + payloadOffset), value);
        return clone;
    }

    private static byte[] PatchPayloadInt32(byte[] pack, int payloadOffset, int value)
    {
        byte[] clone = (byte[])pack.Clone();
        int offset = FindSectionOffset(clone, ModeProfilesSectionId);
        Assert.True(offset >= HeaderSize);
        BinaryPrimitives.WriteInt32LittleEndian(clone.AsSpan(offset + SectionHeaderSize + payloadOffset), value);
        return clone;
    }

    private static byte[] PatchUInt16(byte[] pack, int offset, ushort value)
    {
        byte[] clone = (byte[])pack.Clone();
        BinaryPrimitives.WriteUInt16LittleEndian(clone.AsSpan(offset), value);
        return clone;
    }

    private static byte[] PatchUInt32(byte[] pack, int offset, uint value)
    {
        byte[] clone = (byte[])pack.Clone();
        BinaryPrimitives.WriteUInt32LittleEndian(clone.AsSpan(offset), value);
        return clone;
    }

    private static byte[] SwapLastTwoSections(byte[] pack)
    {
        int count = ReadSectionCount(pack);
        Assert.True(count >= 2);
        int[] offsets = new int[count];
        int[] lengths = new int[count];
        int cursor = HeaderSize;
        for (int i = 0; i < count; i++)
        {
            offsets[i] = cursor;
            lengths[i] = (int)ReadUInt32(pack, cursor + 8);
            cursor += SectionHeaderSize + lengths[i];
        }

        Assert.Equal(pack.Length, cursor);
        byte[] result = new byte[pack.Length];
        Array.Copy(pack, 0, result, 0, HeaderSize);
        int write = HeaderSize;
        for (int i = 0; i < count; i++)
        {
            int sourceIndex = i == count - 2 ? count - 1 : i == count - 1 ? count - 2 : i;
            int total = SectionHeaderSize + lengths[sourceIndex];
            Array.Copy(pack, offsets[sourceIndex], result, write, total);
            write += total;
        }

        Assert.Equal(result.Length, write);
        return result;
    }

    private static int ReadSectionCount(byte[] pack) => BinaryPrimitives.ReadUInt16LittleEndian(pack.AsSpan(14));

    private static int FindSectionOffset(byte[] pack, ushort targetSectionId)
    {
        int count = ReadSectionCount(pack);
        int offset = HeaderSize;
        for (int i = 0; i < count; i++)
        {
            ushort id = ReadUInt16(pack, offset);
            uint len = ReadUInt32(pack, offset + 8);
            if (id == targetSectionId)
            {
                return offset;
            }

            offset += SectionHeaderSize + (int)len;
        }

        return -1;
    }

    private static byte[] AppendSection(byte[] pack, ushort id, ushort flags, ushort version, ReadOnlySpan<byte> payload)
    {
        byte[] result = new byte[pack.Length + SectionHeaderSize + payload.Length];
        pack.CopyTo(result, 0);
        int offset = pack.Length;
        BinaryPrimitives.WriteUInt16LittleEndian(result.AsSpan(offset), id);
        BinaryPrimitives.WriteUInt16LittleEndian(result.AsSpan(offset + 2), flags);
        BinaryPrimitives.WriteUInt16LittleEndian(result.AsSpan(offset + 4), version);
        BinaryPrimitives.WriteUInt16LittleEndian(result.AsSpan(offset + 6), 0);
        BinaryPrimitives.WriteUInt32LittleEndian(result.AsSpan(offset + 8), (uint)payload.Length);
        payload.CopyTo(result.AsSpan(offset + SectionHeaderSize));
        BinaryPrimitives.WriteUInt16LittleEndian(result.AsSpan(14), (ushort)(ReadSectionCount(pack) + 1));
        BinaryPrimitives.WriteUInt32LittleEndian(result.AsSpan(16), (uint)(result.Length - HeaderSize));
        return result;
    }

    private static byte[] ReplaceSection(byte[] pack, ushort id, ushort flags, ushort version, ReadOnlySpan<byte> payload)
    {
        int offset = FindSectionOffset(pack, id);
        Assert.True(offset >= HeaderSize, $"Expected section {id}.");
        int oldLength = (int)ReadUInt32(pack, offset + 8);
        int oldTotal = SectionHeaderSize + oldLength;
        int newTotal = SectionHeaderSize + payload.Length;
        byte[] result = new byte[pack.Length - oldTotal + newTotal];
        Array.Copy(pack, 0, result, 0, offset);
        BinaryPrimitives.WriteUInt16LittleEndian(result.AsSpan(offset), id);
        BinaryPrimitives.WriteUInt16LittleEndian(result.AsSpan(offset + 2), flags);
        BinaryPrimitives.WriteUInt16LittleEndian(result.AsSpan(offset + 4), version);
        BinaryPrimitives.WriteUInt16LittleEndian(result.AsSpan(offset + 6), 0);
        BinaryPrimitives.WriteUInt32LittleEndian(result.AsSpan(offset + 8), (uint)payload.Length);
        payload.CopyTo(result.AsSpan(offset + SectionHeaderSize));
        Array.Copy(pack, offset + oldTotal, result, offset + newTotal, pack.Length - offset - oldTotal);
        BinaryPrimitives.WriteUInt32LittleEndian(result.AsSpan(16), (uint)(result.Length - HeaderSize));
        return result;
    }

    private static byte[] TruncatePack(byte[] pack, int length)
    {
        byte[] result = new byte[length];
        Array.Copy(pack, result, length);
        BinaryPrimitives.WriteUInt32LittleEndian(result.AsSpan(16), (uint)(length - HeaderSize));
        return result;
    }

    private static ushort ReadUInt16(byte[] data, int offset) => BinaryPrimitives.ReadUInt16LittleEndian(data.AsSpan(offset));

    private static uint ReadUInt32(byte[] data, int offset) => BinaryPrimitives.ReadUInt32LittleEndian(data.AsSpan(offset));

    private static double ReadDouble(byte[] data, int offset) => BinaryPrimitives.ReadDoubleLittleEndian(data.AsSpan(offset));

    private static int ReadInt32(byte[] data, int offset) => BinaryPrimitives.ReadInt32LittleEndian(data.AsSpan(offset));

    private static string PackSha256(byte[] pack) => Convert.ToHexString(SHA256.HashData(pack));

    private static string RepoConfigRoot()
    {
        foreach (string start in new[] { AppContext.BaseDirectory, Directory.GetCurrentDirectory() })
        {
            for (DirectoryInfo? directory = new(start); directory is not null; directory = directory.Parent)
            {
                string candidate = Path.Combine(directory.FullName, "configs");
                if (File.Exists(Path.Combine(candidate, "reference", "README.md")))
                {
                    return candidate;
                }
            }
        }

        throw new DirectoryNotFoundException("Could not locate the repository configs/ directory from the test host.");
    }

    private static SimDefSet LoadRadar(string key, byte[] pack) =>
        SimDef.Load(new Dictionary<string, ReadOnlyMemory<byte>>
        {
            [key] = pack,
        });

    private static void AssertApgProfile0Bytes(byte[] pack, int profileStart, int waveformStart)
    {
        RfEccmCapabilities eccm = RfEccmCapabilities.SidelobeBlanking | RfEccmCapabilities.SidelobeCancellation |
            RfEccmCapabilities.LeadingEdge | RfEccmCapabilities.RangeDopplerConsistency;
        Assert.Equal((byte)RfRadarMode.Rws, pack[profileStart]);
        Assert.Equal((byte)0, pack[profileStart + 1]);
        Assert.Equal((uint)RfBand.X, ReadUInt32(pack, waveformStart));
        Assert.Equal((byte)RfWaveformKind.PulseDopplerMprf, pack[waveformStart + 4]);
        Assert.Equal((byte)RfCoherenceMode.CoherentPulseDoppler, pack[waveformStart + 5]);
        Assert.Equal((byte)RfPrfRegime.Mprf, pack[waveformStart + 6]);
        Assert.Equal((byte)RfPolarization.Horizontal, pack[waveformStart + 7]);
        Assert.Equal((uint)eccm, ReadUInt32(pack, waveformStart + 8));
        Assert.Equal(10.0e9, ReadDouble(pack, waveformStart + 12));
        Assert.Equal(200000.0, ReadDouble(pack, waveformStart + 20));
        Assert.Equal(15000.0, ReadDouble(pack, waveformStart + 28));
        Assert.Equal(0.000002, ReadDouble(pack, waveformStart + 36));
        Assert.Equal((ushort)4, ReadUInt16(pack, waveformStart + 44));
        Assert.Equal(25000.0, ReadDouble(pack, waveformStart + 46));
        Assert.Equal(1.5, ReadDouble(pack, waveformStart + 54));
        for (int i = 0; i < 5; i++)
        {
            Assert.Equal(0.0, ReadDouble(pack, waveformStart + 62 + (i * 8)));
        }
    }

    private static void AssertApgProfile1Bytes(byte[] pack, int profileStart, int waveformStart)
    {
        Assert.Equal((byte)RfRadarMode.Rws, pack[profileStart]);
        Assert.Equal((byte)0, pack[profileStart + 1]);
        Assert.Equal((uint)RfBand.X, ReadUInt32(pack, waveformStart));
        Assert.Equal((byte)RfWaveformKind.PulseDopplerLprf, pack[waveformStart + 4]);
        Assert.Equal((byte)RfCoherenceMode.CoherentPulseDoppler, pack[waveformStart + 5]);
        Assert.Equal((byte)RfPrfRegime.Lprf, pack[waveformStart + 6]);
        Assert.Equal((byte)RfPolarization.Horizontal, pack[waveformStart + 7]);
        Assert.Equal((uint)RfEccmCapabilities.SidelobeBlanking, ReadUInt32(pack, waveformStart + 8));
        Assert.Equal(10.0e9, ReadDouble(pack, waveformStart + 12));
        Assert.Equal(1000000.0, ReadDouble(pack, waveformStart + 20));
        Assert.Equal(2000.0, ReadDouble(pack, waveformStart + 28));
        Assert.Equal(0.000005, ReadDouble(pack, waveformStart + 36));
        Assert.Equal((ushort)1, ReadUInt16(pack, waveformStart + 44));
        Assert.Equal(20000.0, ReadDouble(pack, waveformStart + 46));
        Assert.Equal(1.6, ReadDouble(pack, waveformStart + 54));
        for (int i = 0; i < 5; i++)
        {
            Assert.Equal(0.0, ReadDouble(pack, waveformStart + 62 + (i * 8)));
        }
    }

    private static void AssertApgProfile2Bytes(byte[] pack, int profileStart, int waveformStart, int receiverStart, int frontEndStart, int ccmStart)
    {
        RfEccmCapabilities waveformEccm = RfEccmCapabilities.SidelobeBlanking | RfEccmCapabilities.SidelobeCancellation |
            RfEccmCapabilities.LeadingEdge | RfEccmCapabilities.RangeDopplerConsistency;
        Assert.Equal((byte)RfRadarMode.Stt, pack[profileStart]);
        Assert.Equal((byte)0x07, pack[profileStart + 1]);
        Assert.Equal((uint)RfBand.X, ReadUInt32(pack, waveformStart));
        Assert.Equal((byte)RfWaveformKind.PulseDopplerMprf, pack[waveformStart + 4]);
        Assert.Equal((byte)RfCoherenceMode.CoherentPulseDoppler, pack[waveformStart + 5]);
        Assert.Equal((byte)RfPrfRegime.Mprf, pack[waveformStart + 6]);
        Assert.Equal((byte)RfPolarization.Horizontal, pack[waveformStart + 7]);
        Assert.Equal((uint)waveformEccm, ReadUInt32(pack, waveformStart + 8));
        Assert.Equal(10.0e9, ReadDouble(pack, waveformStart + 12));
        Assert.Equal(250000.0, ReadDouble(pack, waveformStart + 20));
        Assert.Equal(15000.0, ReadDouble(pack, waveformStart + 28));
        Assert.Equal(0.000002, ReadDouble(pack, waveformStart + 36));
        Assert.Equal((ushort)4, ReadUInt16(pack, waveformStart + 44));
        Assert.Equal(24000.0, ReadDouble(pack, waveformStart + 46));
        Assert.Equal(1.55, ReadDouble(pack, waveformStart + 54));
        for (int i = 0; i < 5; i++)
        {
            Assert.Equal(0.0, ReadDouble(pack, waveformStart + 62 + (i * 8)));
        }

        Assert.Equal((byte)RfReceiverRole.TwoWayRadar, pack[receiverStart]);
        Assert.Equal((uint)RfBand.X, ReadUInt32(pack, receiverStart + 1));
        Assert.Equal((byte)RfCoherenceMode.CoherentPulseDoppler, pack[receiverStart + 5]);
        Assert.Equal((byte)RfAngleTrackerKind.Monopulse, pack[receiverStart + 6]);
        Assert.Equal((byte)RfSteeringKind.Msa, pack[receiverStart + 7]);
        Assert.Equal((byte)RfPolarization.Horizontal, pack[receiverStart + 8]);
        Assert.Equal((uint)(RfEccmCapabilities.SidelobeBlanking | RfEccmCapabilities.SidelobeCancellation), ReadUInt32(pack, receiverStart + 9));
        Assert.Equal(10.0e9, ReadDouble(pack, receiverStart + 13));
        Assert.Equal(250000.0, ReadDouble(pack, receiverStart + 21));
        Assert.Equal(2.2, ReadDouble(pack, receiverStart + 29));
        Assert.Equal(5.0e-15, ReadDouble(pack, receiverStart + 37));
        Assert.Equal(1.4, ReadDouble(pack, receiverStart + 45));
        Assert.Equal(4200.0, ReadDouble(pack, receiverStart + 53));
        Assert.Equal(0.4, ReadDouble(pack, receiverStart + 61));
        Assert.Equal(0.55, ReadDouble(pack, receiverStart + 69));

        Assert.Equal(5.0e-7, ReadDouble(pack, frontEndStart));
        Assert.Equal(20.0, ReadDouble(pack, frontEndStart + 8));
        Assert.Equal(4.0, ReadDouble(pack, frontEndStart + 16));
        Assert.Equal(1.8, ReadDouble(pack, frontEndStart + 24));
        Assert.Equal(0.2, ReadDouble(pack, frontEndStart + 32));
        Assert.Equal(0.0005, ReadDouble(pack, frontEndStart + 40));
        Assert.Equal(0.1, ReadDouble(pack, frontEndStart + 48));
        Assert.Equal(100.0, ReadDouble(pack, frontEndStart + 56));
        Assert.Equal(6, ReadInt32(pack, frontEndStart + 64));
        Assert.Equal(2, ReadInt32(pack, frontEndStart + 68));
        Assert.Equal((byte)0, pack[frontEndStart + 72]);
        Assert.Equal((byte)0, pack[frontEndStart + 73]);

        Assert.Equal(3.5, ReadDouble(pack, ccmStart));
        Assert.Equal(0.02, ReadDouble(pack, ccmStart + 8));
        Assert.Equal(60.0, ReadDouble(pack, ccmStart + 16));
        Assert.Equal(35.0, ReadDouble(pack, ccmStart + 24));
        Assert.Equal(0.12, ReadDouble(pack, ccmStart + 32));
        Assert.Equal(0.04, ReadDouble(pack, ccmStart + 40));
        Assert.Equal(0.25, ReadDouble(pack, ccmStart + 48));
        Assert.Equal((byte)0, pack[ccmStart + 56]);
    }

    // ---------------------------------------------------------------------
    // Helpers: runtime world
    // ---------------------------------------------------------------------

    private struct EngagementHandles
    {
        public EntityHandle SttMprf;
        public EntityHandle SttLprf;
        public EntityHandle AcmMprf;
        public EntityHandle SamLprf;
        public EntityHandle Target;
    }

    private static SimDefSet LoadRuntimeAssets()
    {
        SimDefSet assets = LoadAssetsWithRadar(RuntimeRadarYaml);
        Assert.Equal(6, assets.Radars[RadarKey].ModeProfiles.Length);
        Assert.False(assets.Radars[RadarKey].ModeProfiles[3].FrontEnd.BypassCoherentFilter);
        Assert.True(assets.Radars[RadarKey].ModeProfiles[4].FrontEnd.BypassCoherentFilter);
        return assets;
    }

    private static SimDefSet LoadAssetsWithRadar(string radarYaml)
    {
        string root = RepoConfigRoot();
        SortedDictionary<string, ReadOnlyMemory<byte>> packs = ConfigBaker.BakeDirectory(root);
        packs[RadarKey] = ConfigBaker.Bake(radarYaml);
        string basePlane = File.ReadAllText(Path.Combine(root, "synthetic-airframe.yaml"));
        packs[PlatformKey] = ConfigBaker.Bake(AppendRadarMount(basePlane, RadarKey));
        SimDefSet assets = SimDef.Load(packs);
        assets.VerifySensorMounts();
        return assets;
    }

    private static string AppendRadarMount(string basePlane, string radarAsset) =>
        basePlane + "\nrcs:\n  nose_m2: 3.0\n  beam_m2: 12.0\n  tail_m2: 6.0\nsensor_mounts:\n  - kind: radar\n    asset: " +
        radarAsset + "\n    offset_body_m: [0.0, 0.0, 0.0]\n";

    private static FlightState Flight(double x, double y, double z, double vx, double vy, double vz, double yaw)
    {
        double half = yaw * 0.5;
        return new FlightState(new Vec3d(x, y, z), new Vec3d(vx, vy, vz), new Quatd(0.0, 0.0, Math.Sin(half), Math.Cos(half)), default);
    }

    private static EntityHandle SpawnModeRadar(SimWorld world, SimDefSet assets, double x, double y, double z, RadarCommand command)
    {
        FlightState init = Flight(x, y, z, 200.0, 0.0, 0.0, 0.0);
        EntityHandle handle = world.SpawnAirframe(assets, PlatformKey, AirKey, TerrainKey, in init, faction: 1);
        world.SetAirframeInput(handle, new PlayerInput { ThrottleLin = 0.0 });
        world.SetRadarCommand(handle, in command);
        return handle;
    }

    private static SimWorld CreateSingleRadarWorld(SimDefSet assets, ulong seed, RadarCommand command, out EntityHandle radar)
    {
        SimWorld world = SimWorld.CreateMultiBody(Dt, seed, 8, 1024, assets.ConfigSetHash);
        radar = SpawnModeRadar(world, assets, 0.0, 0.0, 5000.0, command);
        return world;
    }

    private static SimWorld CreateEngagementWorld(SimDefSet assets, ulong seed, out EngagementHandles handles)
    {
        handles = default;
        SimWorld world = SimWorld.CreateMultiBody(Dt, seed, 16, 4096, assets.ConfigSetHash);

        // Four radars on a shared +x boresight at slightly different lateral offsets, all flying +200 m/s.
        RadarCommand sttMprf = new() { PowerOn = true, Mode = RfRadarMode.Stt };
        RadarCommand sttLprf = new() { PowerOn = true, Mode = RfRadarMode.Stt, OverridePrfRegime = true, PrfRegime = RfPrfRegime.Lprf };
        RadarCommand acmMprf = new() { PowerOn = true, Mode = RfRadarMode.Acm, OverridePrfRegime = true, PrfRegime = RfPrfRegime.Mprf };
        RadarCommand samLprf = new() { PowerOn = true, Mode = RfRadarMode.Sam, OverridePrfRegime = true, PrfRegime = RfPrfRegime.Lprf };
        handles.SttMprf = SpawnModeRadar(world, assets, 0.0, 100.0, 5000.0, sttMprf);
        handles.SttLprf = SpawnModeRadar(world, assets, 0.0, -100.0, 5000.0, sttLprf);
        handles.AcmMprf = SpawnModeRadar(world, assets, 0.0, 300.0, 5000.0, acmMprf);
        handles.SamLprf = SpawnModeRadar(world, assets, 0.0, -300.0, 5000.0, samLprf);

        // Target 30 km ahead, receding at +231.56 m/s: relative radial speed ~31.56 m/s is just above the
        // 10 GHz / 2000 Hz LPRF unambiguous velocity (~29.98 m/s), inside the widened 50 m/s blind notch.
        FlightState targetInit = Flight(30000.0, 0.0, 5000.0, 231.56, 0.0, 0.0, 0.0);
        handles.Target = world.SpawnAirframe(assets, TargetKey, AirKey, TerrainKey, in targetInit, faction: 2);
        world.SetAirframeInput(handles.Target, new PlayerInput { ThrottleLin = 0.0 });
        return world;
    }

    private static bool TryGetRadarEmission(SimWorld world, EntityHandle emitter, out RfEmission emission, out RfRadarMode mode)
    {
        ReadOnlySpan<RfEmission> emissions = world.GetRfBusEmissionsForTest();
        ReadOnlySpan<RfRadarMode> modes = world.GetRfBusModesForTest();
        Assert.Equal(emissions.Length, modes.Length);
        emission = default;
        mode = default;
        bool found = false;
        for (int i = 0; i < emissions.Length; i++)
        {
            if (emissions[i].Emitter == emitter)
            {
                emission = emissions[i];
                mode = modes[i];
                found = true;
            }
        }

        return found;
    }

    private static bool AdvanceUntilRadarEmission(ref SimWorld world, EntityHandle radar, int maxTicks, out RfEmission emission, out RfRadarMode mode)
    {
        for (int i = 0; i < maxTicks; i++)
        {
            SimWorld.AdvanceSteps(ref world, default, 1, Dt);
            if (TryGetRadarEmission(world, radar, out emission, out mode))
            {
                return true;
            }
        }

        emission = default;
        mode = default;
        return false;
    }

    private static void AssertRwsMprfDefaultEmission(in RfEmission emission, RfRadarMode mode)
    {
        Assert.Equal(RfRadarMode.Rws, mode);
        Assert.Equal(RfBand.X, emission.Band);
        Assert.Equal(RfWaveformKind.PulseDopplerMprf, emission.WaveformKind);
        Assert.Equal(RfCoherenceMode.CoherentPulseDoppler, emission.Coherence);
        Assert.Equal(RfPrfRegime.Mprf, emission.PrfRegime);
        Assert.Equal(10.0e9, emission.CenterFrequencyHz);
        Assert.Equal(200000.0, emission.BandwidthHz);
        Assert.Equal(15000.0, emission.PrfHz);
        Assert.Equal(0.000002, emission.PulseWidthS);
        Assert.InRange(emission.DutyCycleLin, 0.029999, 0.030001);
        Assert.Equal((ushort)4, emission.HopSetSize);
        Assert.Equal(25000.0, emission.PeakPowerW);
        Assert.Equal(1.5, emission.SystemLossLin);
        Assert.Equal(RfPolarization.Horizontal, emission.Polarization);
    }

    private static byte[] Hash(in SimWorld world)
    {
        byte[] hash = new byte[32];
        SimWorld.ComputeStateHash(in world, hash);
        return hash;
    }

    private static uint FirstFirmTrackId(TrackSlot[] tracks, int count)
    {
        for (int i = 0; i < count; i++)
        {
            if (tracks[i].State == TrackLifecycleState.Firm)
            {
                return tracks[i].TrackId;
            }
        }

        return 0;
    }

    private static int CountFirmTarget(TrackSlot[] tracks, int count, EntityHandle target)
    {
        int firm = 0;
        for (int i = 0; i < count; i++)
        {
            if (tracks[i].State == TrackLifecycleState.Firm && tracks[i].LastTargetHint == target)
            {
                firm++;
            }
        }

        return firm;
    }

    private sealed class TemporaryDirectory : IDisposable
    {
        public string Path { get; } = Directory.CreateTempSubdirectory("skydwell-mode-profile-").FullName;

        public void Dispose() => Directory.Delete(Path, recursive: true);
    }
}
