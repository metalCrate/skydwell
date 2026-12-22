using System;
using System.Collections.Generic;
using System.IO;
using SimCli;
using SimCore;
using SimCore.Contracts;
using Xunit;

namespace SimTests;

public sealed class SensorConfigTests
{
    private const string ValidRadarYaml = """
        role: radar
        aperture:
          steering: esa
          angle_tracker: monopulse
          antenna:
            mainlobe_gain_lin: 2500.0
            sidelobe_gain_lin: 0.5
            half_beamwidth_rad: 0.03
          azimuth_half_width_rad: 1.0471975511965976
          elevation_half_width_rad: 0.5235987755982988
          bar_count: 4
          mechanical_slew_rate_radps: 2.0
          dwell_budget_s_per_sec: 0.9
          total_tr_modules: 1000
          nominal_dwell_s: 0.01
          ram_dwell_s: 0.004
          search_rate_hz: 10.0
          track_rate_hz: 25.0
          terminal_stt_rate_hz: 50.0
        waveform:
          band: x
          kind: pulse_doppler_mprf
          coherence: coherent_pulse_doppler
          prf_regime: mprf
          polarization: horizontal
          eccm_flags: [slb, slc, leading_edge]
          center_frequency_hz: 10000000000.0
          bandwidth_hz: 1000000.0
          prf_hz: 15000.0
          pulse_width_s: 0.000002
          hop_set_size: 8
          peak_power_w: 10000.0
          system_loss_lin: 2.0
        receiver:
          role: two_way_radar
          passband: x
          coherence: coherent_pulse_doppler
          angle_tracker: monopulse
          steering: esa
          polarization: horizontal
          eccm_flags: [slb, slc]
          center_frequency_hz: 10000000000.0
          bandwidth_hz: 1000000.0
          noise_figure_lin: 2.5
          min_detectable_signal_w: 1e-13
          system_loss_lin: 2.0
          antenna:
            mainlobe_gain_lin: 2500.0
            sidelobe_gain_lin: 0.5
            half_beamwidth_rad: 0.03
        tracker:
          init_m: 3
          init_n: 5
          coast_threshold_s: 2.0
          drop_threshold_s: 5.0
          gate_gamma: 16.0
          default_angle_range_m: 30000.0
          accel_decay_tau_s: 1.5
          imm:
            cv_process_noise_m2ps3: 2.0
            ca_process_noise_m2ps5: 25.0
            transition_cv_to_cv: 0.96
            transition_ca_to_ca: 0.92
            initial_vel_sigma_mps: 30.0
            initial_accel_sigma_mps2: 15.0
        """;

    private const string ValidRwrYaml = """
        role: rwr
        receiver:
          role: one_way_intercept
          passband: [x, ku]
          coherence: non_coherent
          angle_tracker: monopulse
          steering: esa
          polarization: circular
          center_frequency_hz: 12000000000.0
          bandwidth_hz: 6000000000.0
          noise_figure_lin: 4.0
          min_detectable_signal_w: 1e-11
          system_loss_lin: 1.5
          antenna:
            mainlobe_gain_lin: 4.0
            sidelobe_gain_lin: 1.0
            half_beamwidth_rad: 0.7853981633974483
        """;

    private const string ValidEwPodYaml = """
        role: ew_pod
        receiver:
          role: one_way_intercept
          passband: x
          coherence: non_coherent
          angle_tracker: monopulse
          steering: esa
          polarization: horizontal
          center_frequency_hz: 10000000000.0
          bandwidth_hz: 500000000.0
          noise_figure_lin: 3.5
          min_detectable_signal_w: 1e-11
          system_loss_lin: 1.4
          antenna:
            mainlobe_gain_lin: 10.0
            sidelobe_gain_lin: 0.5
            half_beamwidth_rad: 0.5
        waveform:
          band: x
          kind: drfm_repeater
          coherence: coherent_pulse_doppler
          prf_regime: mprf
          polarization: horizontal
          center_frequency_hz: 10000000000.0
          bandwidth_hz: 10000000.0
          prf_hz: 15000.0
          pulse_width_s: 0.000002
          peak_power_w: 500.0
          system_loss_lin: 1.2
          deception:
            range_offset_m: 120.0
            doppler_offset_mps: 30.0
            am_mod_depth: 0.25
            cross_eye_gain_ratio: 0.0
            cross_eye_phase_rad: 0.0
        jammer:
          capture_time_s: 0.4
          range_walk_off_rate_mps: 80.0
          velocity_walk_off_rate_mps2: 20.0
          max_range_offset_m: 1500.0
          max_velocity_offset_mps: 250.0
          dump_duration_s: 0.5
        """;

    [Fact]
    public void SensorAndBodyMountRoundTripAndVerificationSucceed()
    {
        string planeYaml = File.ReadAllText(Path.Combine(AppContext.BaseDirectory, "FlightFixtures", "synthetic-airframe.yaml"))
            + "\nrcs:\n  nose_m2: 1.5\n  beam_m2: 12.0\n  tail_m2: 4.0\nsensor_mounts:\n  - kind: radar\n    asset: sensors/apg.simdef\n    offset_body_m: [4.5, 0.0, 0.0]\n  - kind: rwr\n    asset: sensors/rwr.simdef\n    offset_body_m: [-3.0, 0.0, 0.5]\n    mount_to_body: [0.0, 0.0, 1.0, 0.0]\n  - kind: ew_pod\n    asset: sensors/alq.simdef\n    offset_body_m: [0.0, 2.0, -0.5]\n";

        const string ordYaml = """
            role: ordnance
            launch_mass_kg: 85.0
            inertia_kgm2: [0.25, 42.0]
            reference:
              area_m2: 0.0127
              length_m: 2.87
            aero:
              cx_k_lin: 1.0
              dist_from_cm_to_stab_m: 0.25
              wdk_lin: [0.1, 0.2, 0.2]
              drag_curve:
                - [0.0, 0.25]
                - [1.2, 0.65]
            rcs:
              nose_m2: 0.05
              beam_m2: 0.4
              tail_m2: 0.1
            sensor_mounts:
              - kind: radar
                asset: sensors/apg.simdef
                offset_body_m: [1.2, 0.0, 0.0]
            """;

        const string chaffYaml = """
            role: ballistic
            kind: chaff
            mass_kg: 0.2
            caliber_m: 0.05
            dispersion_rad: 0.0
            cd_curve:
              - [0.0, 1.2]
              - [2.0, 1.2]
            decoy:
              bloom_time_s: 0.2
              bloom_area_multiplier: 15.0
              burn_time_s: 10.0
              peak_intensity: 1.0
            peak_rcs_m2: 25.0
            """;

        var packs = new Dictionary<string, ReadOnlyMemory<byte>>
        {
            ["sensors/apg.simdef"] = ConfigBaker.Bake(ValidRadarYaml),
            ["sensors/rwr.simdef"] = ConfigBaker.Bake(ValidRwrYaml),
            ["sensors/alq.simdef"] = ConfigBaker.Bake(ValidEwPodYaml),
            ["plane.simdef"] = ConfigBaker.Bake(planeYaml),
            ["ord.simdef"] = ConfigBaker.Bake(ordYaml),
            ["chaff.simdef"] = ConfigBaker.Bake(chaffYaml),
        };

        SimDefSet set = SimDef.Load(packs);
        set.VerifySensorMounts();

        Assert.Single(set.Radars);
        Assert.Single(set.Rwrs);
        Assert.Single(set.EwPods);

        RadarDefinition radar = set.Radars["sensors/apg.simdef"];
        Assert.Equal(RfSteeringKind.Esa, radar.Aperture.Steering);
        Assert.Equal(1000, radar.Aperture.TotalTrModules);
        Assert.Equal(RfWaveformKind.PulseDopplerMprf, radar.Waveform.WaveformKind);
        Assert.Equal(8, radar.Waveform.HopSetSize);
        Assert.Equal(3, radar.Tracker.InitM);

        RwrDefinition rwr = set.Rwrs["sensors/rwr.simdef"];
        Assert.Equal(RfBand.X | RfBand.Ku, rwr.Receiver.Passband);

        EwPodDefinition ew = set.EwPods["sensors/alq.simdef"];
        Assert.Equal(120.0, ew.Waveform.Deception.RangeOffsetM);
        Assert.Equal(1500.0, ew.Jammer.MaxRangeOffsetM);

        AirframeDefinition plane = set.Airframes["plane.simdef"];
        Assert.NotNull(plane.Rcs);
        Assert.Equal(1.5, plane.Rcs!.Value.NoseRcsM2);
        Assert.Equal(3, plane.SensorMounts.Count);
        Assert.Equal(SensorMountKind.EwPod, plane.SensorMounts[2].Kind);
        Assert.Equal(4.5, plane.SensorMounts[0].OffsetBodyM.X);
        Assert.Equal(1.0, plane.SensorMounts[1].MountToBody.Z);
        Assert.Equal(0.0, plane.SensorMounts[1].MountToBody.W);
        Assert.Equal(1.0, plane.SensorMounts[0].MountToBody.W);

        // Verify derived airframes preserve Rcs and SensorMounts
        AirframeDefinition derived = plane.WithMass(plane.MassKg * 0.9);
        Assert.Equal(plane.Rcs, derived.Rcs);
        Assert.Equal(3, derived.SensorMounts.Count);

        OrdnanceDefinition ord = set.Ordnances["ord.simdef"];
        Assert.NotNull(ord.Rcs);
        Assert.Single(ord.SensorMounts);

        BallisticDefinition chaff = set.Ballistics["chaff.simdef"];
        Assert.Equal(25.0, chaff.PeakRcsM2);
    }

    [Fact]
    public void LegacyAssetsWithoutRcsOrMountsRemainCompatible()
    {
        string planeYaml = File.ReadAllText(Path.Combine(AppContext.BaseDirectory, "FlightFixtures", "synthetic-airframe.yaml"));
        SimDefSet set = SimDef.Load(new Dictionary<string, ReadOnlyMemory<byte>>
        {
            ["plane.simdef"] = ConfigBaker.Bake(planeYaml),
        });
        set.VerifySensorMounts();

        AirframeDefinition plane = set.Airframes["plane.simdef"];
        Assert.Null(plane.Rcs);
        Assert.Empty(plane.SensorMounts);

        string repoConfigs = Path.GetFullPath(Path.Combine(AppContext.BaseDirectory, "..", "..", "..", "..", "configs"));
        if (Directory.Exists(repoConfigs))
        {
            SimDefSet cfg = ConfigBaker.VerifyDirectory(repoConfigs);
            Assert.Equal(0x2f4fb5ed70f418f2UL, cfg.ConfigSetHash);
        }
    }

    [Fact]
    public void InvalidYamlAndParametersAreRejectedByBaker()
    {
        // Unknown key
        Assert.Throws<InvalidDataException>(() => ConfigBaker.Bake(ValidRwrYaml + "\nextra_key: 1\n"));
        // Anchor/tag
        Assert.Throws<InvalidDataException>(() => ConfigBaker.Bake(ValidRwrYaml.Replace("passband: [x, ku]", "passband: &p [x, ku]")));
        // Invalid sidelobe > mainlobe
        Assert.Throws<InvalidDataException>(() => ConfigBaker.Bake(ValidRwrYaml.Replace("sidelobe_gain_lin: 1.0", "sidelobe_gain_lin: 5.0")));
        // Invalid duty cycle (PulseWidthS * PrfHz > 1.0)
        Assert.Throws<InvalidDataException>(() => ConfigBaker.Bake(ValidRadarYaml.Replace("pulse_width_s: 0.000002", "pulse_width_s: 0.001")));
        // Unknown enum
        Assert.Throws<InvalidDataException>(() => ConfigBaker.Bake(ValidRwrYaml.Replace("polarization: circular", "polarization: diagonal")));
        // Mismatched receiver roles
        Assert.Throws<InvalidDataException>(() => ConfigBaker.Bake(ValidRadarYaml.Replace("role: two_way_radar", "role: one_way_intercept")));
        Assert.Throws<InvalidDataException>(() => ConfigBaker.Bake(ValidRwrYaml.Replace("role: one_way_intercept", "role: two_way_radar")));
        Assert.Throws<InvalidDataException>(() => ConfigBaker.Bake(ValidEwPodYaml.Replace("role: one_way_intercept", "role: two_way_radar")));
        // Empty sensor_mounts asset throws InvalidDataException (not ArgumentException)
        string planeEmptyMount = File.ReadAllText(Path.Combine(AppContext.BaseDirectory, "FlightFixtures", "synthetic-airframe.yaml"))
            + "\nsensor_mounts:\n  - kind: radar\n    asset: \"\"\n    offset_body_m: [1.0, 0.0, 0.0]\n";
        Assert.Throws<InvalidDataException>(() => ConfigBaker.Bake(planeEmptyMount));

        // peak_rcs_m2 on projectile (non-chaff) rejected
        const string badBulletYaml = """
            role: ballistic
            kind: projectile
            mass_kg: 0.1
            caliber_m: 0.02
            dispersion_rad: 0.0
            cd_curve:
              - [0.0, 0.3]
              - [2.0, 0.3]
            peak_rcs_m2: 1.0
            """;
        Assert.Throws<InvalidDataException>(() => ConfigBaker.Bake(badBulletYaml));
    }

    [Fact]
    public void CorruptedBinaryAndDanglingOrMismatchedMountsAreRejected()
    {
        byte[] validRadar = ConfigBaker.Bake(ValidRadarYaml);
        byte[] truncated = validRadar[..(validRadar.Length - 4)];
        Assert.Throws<InvalidDataException>(() => SimDef.Load(new Dictionary<string, ReadOnlyMemory<byte>> { ["r.simdef"] = truncated }));

        // Truncated section 1 payload with consistent header lengths exercises ReadRadar bounds
        byte[] shortPayloadRadar = validRadar[..(validRadar.Length - 8)];
        System.Buffers.Binary.BinaryPrimitives.WriteUInt32LittleEndian(shortPayloadRadar.AsSpan(16), (uint)(shortPayloadRadar.Length - SimDef.HeaderSize));
        System.Buffers.Binary.BinaryPrimitives.WriteUInt32LittleEndian(shortPayloadRadar.AsSpan(SimDef.HeaderSize + 8), (uint)(shortPayloadRadar.Length - SimDef.HeaderSize - SimDef.SectionHeaderSize));
        Assert.Throws<InvalidDataException>(() => SimDef.Load(new Dictionary<string, ReadOnlyMemory<byte>> { ["r.simdef"] = shortPayloadRadar }));

        // High-bit RfBand (0x00010020) in RWR receiver passband (header 20 + section 12 + role 1 = offset 33)
        byte[] badBandRwr = ConfigBaker.Bake(ValidRwrYaml);
        System.Buffers.Binary.BinaryPrimitives.WriteUInt32LittleEndian(badBandRwr.AsSpan(SimDef.HeaderSize + SimDef.SectionHeaderSize + 1), 0x00010020u);
        Assert.Throws<InvalidDataException>(() => SimDef.Load(new Dictionary<string, ReadOnlyMemory<byte>> { ["rwr.simdef"] = badBandRwr }));

        // Unknown ECCM bit (0x1000; 0x0200/0x0400 are now the explicit NCTR capability bits) in RWR receiver EccmFlags
        byte[] badEccmRwr = ConfigBaker.Bake(ValidRwrYaml);
        System.Buffers.Binary.BinaryPrimitives.WriteUInt32LittleEndian(badEccmRwr.AsSpan(SimDef.HeaderSize + SimDef.SectionHeaderSize + 9), 0x1000u);
        Assert.Throws<InvalidDataException>(() => SimDef.Load(new Dictionary<string, ReadOnlyMemory<byte>> { ["rwr.simdef"] = badEccmRwr }));

        // Zero-length section 5 on an airframe pack must be rejected
        string planeWithMount = File.ReadAllText(Path.Combine(AppContext.BaseDirectory, "FlightFixtures", "synthetic-airframe.yaml"))
            + "\nsensor_mounts:\n  - kind: rwr\n    asset: sensors/rwr.simdef\n    offset_body_m: [0.0, 0.0, 0.0]\n";
        byte[] validMountPack = ConfigBaker.Bake(planeWithMount);
        // Strip section 5 payload (keep section 1 + section 5 header with length=0)
        int sec5HeaderOffset = FindSectionHeaderOffset(validMountPack, 5);
        byte[] zeroSec5Pack = validMountPack[..(sec5HeaderOffset + SimDef.SectionHeaderSize)];
        System.Buffers.Binary.BinaryPrimitives.WriteUInt32LittleEndian(zeroSec5Pack.AsSpan(16), (uint)(zeroSec5Pack.Length - SimDef.HeaderSize));
        System.Buffers.Binary.BinaryPrimitives.WriteUInt32LittleEndian(zeroSec5Pack.AsSpan(sec5HeaderOffset + 8), 0u);
        Assert.Throws<InvalidDataException>(() => SimDef.Load(new Dictionary<string, ReadOnlyMemory<byte>> { ["plane.simdef"] = zeroSec5Pack }));

        // VerifyDirectory automatically rejects dangling mounts
        string tempDir = Path.Combine(Path.GetTempPath(), "skydwell_3e2_test_" + Guid.NewGuid().ToString("N"));
        Directory.CreateDirectory(tempDir);
        try
        {
            File.WriteAllText(Path.Combine(tempDir, "plane.yaml"), planeWithMount);
            Assert.Throws<InvalidDataException>(() => ConfigBaker.VerifyDirectory(tempDir));
        }
        finally
        {
            Directory.Delete(tempDir, recursive: true);
        }

        // Dangling mount
        string planeDangling = File.ReadAllText(Path.Combine(AppContext.BaseDirectory, "FlightFixtures", "synthetic-airframe.yaml"))
            + "\nsensor_mounts:\n  - kind: radar\n    asset: sensors/missing.simdef\n    offset_body_m: [1.0, 0.0, 0.0]\n";
        SimDefSet danglingSet = SimDef.Load(new Dictionary<string, ReadOnlyMemory<byte>>
        {
            ["plane.simdef"] = ConfigBaker.Bake(planeDangling),
        });
        Assert.Throws<InvalidDataException>(() => danglingSet.VerifySensorMounts());

        // Role mismatch: mount declares radar, points to RWR pack
        string planeMismatch = File.ReadAllText(Path.Combine(AppContext.BaseDirectory, "FlightFixtures", "synthetic-airframe.yaml"))
            + "\nsensor_mounts:\n  - kind: radar\n    asset: sensors/rwr.simdef\n    offset_body_m: [1.0, 0.0, 0.0]\n";
        SimDefSet mismatchSet = SimDef.Load(new Dictionary<string, ReadOnlyMemory<byte>>
        {
            ["sensors/rwr.simdef"] = ConfigBaker.Bake(ValidRwrYaml),
            ["plane.simdef"] = ConfigBaker.Bake(planeMismatch),
        });
        Assert.Throws<InvalidDataException>(() => mismatchSet.VerifySensorMounts());
    }

    private static int FindSectionHeaderOffset(byte[] pack, ushort targetSectionId)
    {
        int count = System.Buffers.Binary.BinaryPrimitives.ReadUInt16LittleEndian(pack.AsSpan(14));
        int offset = SimDef.HeaderSize;
        for (int i = 0; i < count; i++)
        {
            ushort id = System.Buffers.Binary.BinaryPrimitives.ReadUInt16LittleEndian(pack.AsSpan(offset));
            uint len = System.Buffers.Binary.BinaryPrimitives.ReadUInt32LittleEndian(pack.AsSpan(offset + 8));
            if (id == targetSectionId)
            {
                return offset;
            }

            offset += SimDef.SectionHeaderSize + (int)len;
        }

        throw new InvalidOperationException("Section not found.");
    }
}
