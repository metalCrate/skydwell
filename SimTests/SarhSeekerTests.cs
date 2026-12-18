using System;
using System.Buffers.Binary;
using System.Collections.Generic;
using System.IO;
using SimCli;
using SimCore;
using SimCore.Contracts;
using Xunit;

namespace SimTests;

public sealed class SarhSeekerTests
{
    private const double Dt = 1.0 / 120.0;
    private const double Pi = Math.PI;

    private sealed class ClearTerrain : ITerrainService, IDeterministicTerrainDigest
    {
        public ulong ComputeStateDigest() => 0x534152485F434C52UL;

        public TerrainRayHit RaycastLos(Vec3d aM, Vec3d bM) => new()
        {
            Occluded = false,
            HitDistanceM = 0.0,
            HitPosM = default,
            HitNormal = new Vec3d(0, 0, 1),
            MaterialId = SurfaceMaterialId.SoilDryFlat,
        };

        public SurfaceSample SampleSurface(double xM, double yM) => new()
        {
            HeightM = 0.0,
            Normal = new Vec3d(0, 0, 1),
            MaterialId = SurfaceMaterialId.SoilDryFlat,
            LocalRoughnessSigmaHM = 0.0,
        };
    }

    private sealed class LegSelectiveTerrain : ITerrainService, IDeterministicTerrainDigest
    {
        private readonly Vec3d blockPointM;
        private readonly double radiusM;

        public LegSelectiveTerrain(Vec3d blockPointM, double radiusM)
        {
            this.blockPointM = blockPointM;
            this.radiusM = radiusM;
        }

        public ulong ComputeStateDigest() => 0x534152485F424C4BUL;

        public TerrainRayHit RaycastLos(Vec3d aM, Vec3d bM)
        {
            double abx = bM.X - aM.X;
            double aby = bM.Y - aM.Y;
            double abz = bM.Z - aM.Z;
            double lenSq = (abx * abx) + (aby * aby) + (abz * abz);
            double t = lenSq <= 1e-12 ? 0.0 : (((blockPointM.X - aM.X) * abx) + ((blockPointM.Y - aM.Y) * aby) + ((blockPointM.Z - aM.Z) * abz)) / lenSq;
            t = Math.Clamp(t, 0.0, 1.0);
            double cx = aM.X + (t * abx);
            double cy = aM.Y + (t * aby);
            double cz = aM.Z + (t * abz);
            double dx = blockPointM.X - cx;
            double dy = blockPointM.Y - cy;
            double dz = blockPointM.Z - cz;
            bool occluded = (dx * dx) + (dy * dy) + (dz * dz) <= radiusM * radiusM;
            return new TerrainRayHit
            {
                Occluded = occluded,
                HitDistanceM = occluded ? t * Math.Sqrt(lenSq) : 0.0,
                HitPosM = occluded ? new Vec3d(cx, cy, cz) : default,
                HitNormal = new Vec3d(0, 0, 1),
                MaterialId = SurfaceMaterialId.RockMountain,
            };
        }

        public SurfaceSample SampleSurface(double xM, double yM) => new()
        {
            HeightM = 0.0,
            Normal = new Vec3d(0, 0, 1),
            MaterialId = SurfaceMaterialId.SoilDryFlat,
            LocalRoughnessSigmaHM = 0.0,
        };
    }

    private static string BuildSarhRadarYaml()
    {
        return """
            role: radar
            aperture:
              steering: esa
              angle_tracker: monopulse
              antenna:
                mainlobe_gain_lin: 100.0
                sidelobe_gain_lin: 0.5
                half_beamwidth_rad: 0.25
              azimuth_half_width_rad: 3.141592653589793
              elevation_half_width_rad: 1.5707963267948966
              bar_count: 1
              mechanical_slew_rate_radps: 2.0
              dwell_budget_s_per_sec: 1.0
              total_tr_modules: 1000
              nominal_dwell_s: 0.008
              ram_dwell_s: 0.004
              search_rate_hz: 15.0
              track_rate_hz: 30.0
              terminal_stt_rate_hz: 60.0
            waveform:
              band: x
              kind: pulse_doppler_mprf
              coherence: coherent_pulse_doppler
              prf_regime: mprf
              polarization: horizontal
              eccm_flags: []
              center_frequency_hz: 10000000000.0
              bandwidth_hz: 2000000.0
              prf_hz: 15000.0
              pulse_width_s: 0.000002
              hop_set_size: 4
              peak_power_w: 1000.0
              system_loss_lin: 1.5
            receiver:
              role: two_way_radar
              passband: x
              coherence: coherent_pulse_doppler
              angle_tracker: monopulse
              steering: esa
              polarization: horizontal
              eccm_flags: []
              center_frequency_hz: 10000000000.0
              bandwidth_hz: 2000000.0
              noise_figure_lin: 3.0
              min_detectable_signal_w: 1.0e-16
              system_loss_lin: 1.5
              antenna:
                mainlobe_gain_lin: 100.0
                sidelobe_gain_lin: 0.5
                half_beamwidth_rad: 0.25
            tracker:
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
    }

    private static string BuildSarhOrdnanceYaml(
        bool includeSeeker = true,
        bool includeGuidance = true,
        double gimbalLimitRad = 1.0,
        double dopplerGateHalfWidthMps = 90.0,
        double minClosingSpeedMps = 50.0,
        double coastDurationS = 0.25,
        double dropThresholdS = 1.0,
        bool requireContinuousIllumination = true,
        bool requireRearReference = false,
        bool midcourseDatalink = false,
        double handoffRangeM = 1500.0,
        double rxMainlobeGain = 80.0,
        double rxHalfBeamwidthRad = 0.25,
        double rxSystemLoss = 2.0,
        double? rearMainlobeGain = null,
        double rearSidelobeGain = 0.5,
        double rearHalfBeamwidthRad = 1.2)
    {
        string seekerBlock = string.Empty;
        if (includeSeeker)
        {
            string rearBlock = rearMainlobeGain is { } rg
                ? $"""
                    rear_reference:
                      antenna:
                        mainlobe_gain_lin: {rg.ToString(System.Globalization.CultureInfo.InvariantCulture)}
                        sidelobe_gain_lin: {rearSidelobeGain.ToString(System.Globalization.CultureInfo.InvariantCulture)}
                        half_beamwidth_rad: {rearHalfBeamwidthRad.ToString(System.Globalization.CultureInfo.InvariantCulture)}
                  """
                : string.Empty;
            var inv = System.Globalization.CultureInfo.InvariantCulture;
            seekerBlock = $"""
                seeker:
                  receiver:
                    role: one_way_intercept
                    passband: x
                    coherence: coherent_pulse_doppler
                    angle_tracker: monopulse
                    steering: msa
                    polarization: horizontal
                    eccm_flags: []
                    center_frequency_hz: 10000000000.0
                    bandwidth_hz: 2000000.0
                    noise_figure_lin: 3.0
                    min_detectable_signal_w: 1.0e-16
                    system_loss_lin: {rxSystemLoss.ToString(inv)}
                    antenna:
                      mainlobe_gain_lin: {rxMainlobeGain.ToString(inv)}
                      sidelobe_gain_lin: 0.3
                      half_beamwidth_rad: {rxHalfBeamwidthRad.ToString(inv)}
                  gimbal_limit_rad: {gimbalLimitRad.ToString(inv)}
                  doppler_gate_half_width_mps: {dopplerGateHalfWidthMps.ToString(inv)}
                  min_closing_speed_mps: {minClosingSpeedMps.ToString(inv)}
                  coast_duration_s: {coastDurationS.ToString(inv)}
                  drop_threshold_s: {dropThresholdS.ToString(inv)}
                  require_continuous_illumination: {(requireContinuousIllumination ? "true" : "false")}
                  require_rear_reference: {(requireRearReference ? "true" : "false")}
                  midcourse_datalink: {(midcourseDatalink ? "true" : "false")}
                  handoff_range_m: {handoffRangeM.ToString(inv)}
                {rearBlock}
                """;
        }

        string guidanceBlock = includeGuidance
            ? """
            guidance:
              midcourse_hz: 25.0
              terminal_hz: 80.0
              pn_gain: 5.0
              apn_gain: 2.0
              cn_alpha_per_rad: 24.0
              cn_max: 10.0
              induced_drag_k: 0.03
              fin_cn_per_rad: 6.0
              fin_arm_m: 1.1
              fin_max_rad: 0.35
              fin_rate_radps: 8.0
              tvc_max_rad: 0.20
              tvc_rate_radps: 8.0
              tvc_arm_m: 1.3
              max_accel_mps2: 400.0
              max_aoa_rad: 0.45
              max_rate_radps: 6.0
              handoff_cone_rad: 1.0471975511965976
              rate_kp: 12.0
              aoa_kp: 5.0
            """
            : string.Empty;

        return $"""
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
                - [0.8, 0.28]
                - [1.2, 0.65]
                - [3.0, 0.42]
            motor:
              stages:
                - delay_s: 0.0
                  burn_time_s: 4.0
                  propellant_mass_kg: 27.0
                  sea_level_thrust_n: 12000.0
                  vacuum_thrust_n: 13500.0
            {guidanceBlock}
            {seekerBlock}
            """;
    }

    private static SimDefSet LoadSarhCombatAssets(
        bool requireContinuousIllumination = true,
        double handoffRangeM = 1500.0,
        bool midcourseDatalink = false)
    {
        string airYaml = File.ReadAllText(Path.Combine(AppContext.BaseDirectory, "FlightFixtures", "air.yaml"));
        string basePlane = File.ReadAllText(Path.Combine(AppContext.BaseDirectory, "FlightFixtures", "synthetic-airframe.yaml"));
        string shooterYaml = basePlane + "\nrcs:\n  nose_m2: 2.0\n  beam_m2: 10.0\n  tail_m2: 4.0\nsensor_mounts:\n  - kind: radar\n    asset: sensors/radar.simdef\n    offset_body_m: [4.0, 0.0, 0.0]\n";
        string targetYaml = basePlane + "\nrcs:\n  nose_m2: 12.0\n  beam_m2: 20.0\n  tail_m2: 5.0\n";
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
              bloom_time_s: 0.1
              bloom_area_multiplier: 15.0
              burn_time_s: 10.0
              peak_intensity: 1.0
            peak_rcs_m2: 30.0
            chaff_obscuration:
              initial_radius_m: 5.0
              max_cloud_radius_m: 20.0
              bloom_time_s: 0.05
              extinction_cross_section_m2_per_kg: 100000.0
              band_extinction_scale: 1.0
              resonance_frequency_hz: 10000000000.0
              resonance_half_width_hz: 2000000000.0
              doppler_spread_mps: 3.0
            """;
        var set = SimDef.Load(new Dictionary<string, ReadOnlyMemory<byte>>
        {
            ["air.simdef"] = ConfigBaker.Bake(airYaml),
            ["sensors/radar.simdef"] = ConfigBaker.Bake(BuildSarhRadarYaml()),
            ["shooter.simdef"] = ConfigBaker.Bake(shooterYaml),
            ["target.simdef"] = ConfigBaker.Bake(targetYaml),
            ["sarh-ord.simdef"] = ConfigBaker.Bake(BuildSarhOrdnanceYaml(
                requireContinuousIllumination: requireContinuousIllumination,
                midcourseDatalink: midcourseDatalink,
                handoffRangeM: handoffRangeM)),
            ["chaff.simdef"] = ConfigBaker.Bake(chaffYaml),
        });
        set.VerifySensorMounts();
        return set;
    }

    private static Quatd QuatZ(double angleRad)
    {
        (double sin, double cos) = Math.SinCos(angleRad * 0.5);
        return new Quatd(0.0, 0.0, sin, cos);
    }

    private static Vec3d Unit(Vec3d v)
    {
        double len = Math.Sqrt((v.X * v.X) + (v.Y * v.Y) + (v.Z * v.Z));
        return new Vec3d(v.X / len, v.Y / len, v.Z / len);
    }

    private static double Dot(Vec3d a, Vec3d b) => (a.X * b.X) + (a.Y * b.Y) + (a.Z * b.Z);
    private static Vec3d Scale(Vec3d v, double s) => new(v.X * s, v.Y * s, v.Z * s);
    private static Vec3d Cross(Vec3d a, Vec3d b) => new(
        (a.Y * b.Z) - (a.Z * b.Y),
        (a.Z * b.X) - (a.X * b.Z),
        (a.X * b.Y) - (a.Y * b.X));
    private static Vec3d Sub(Vec3d a, Vec3d b) => new(a.X - b.X, a.Y - b.Y, a.Z - b.Z);
    private static Vec3d Add(Vec3d a, Vec3d b) => new(a.X + b.X, a.Y + b.Y, a.Z + b.Z);
    private static double Length(Vec3d v) => Math.Sqrt(Dot(v, v));

    private static SarhSeekerSpec MakeSpec(
        double gimbalLimitRad = 1.0,
        double dopplerGateHalfWidthMps = 90.0,
        double minClosingSpeedMps = 50.0,
        double coastDurationS = 0.25,
        double dropThresholdS = 1.0,
        bool requireContinuousIllumination = true,
        bool requireRearReference = false,
        bool midcourseDatalinkEnabled = false,
        double handoffRangeM = 1500.0,
        RfAntennaPattern? rearAntenna = null,
        RfReceiverSpec? receiver = null,
        CcmConfig? ccm = null,
        bool floodIllumination = false)
    {
        RfReceiverSpec rx = receiver ?? new()
        {
            Role = RfReceiverRole.OneWayIntercept,
            Passband = RfBand.X,
            Coherence = RfCoherenceMode.CoherentPulseDoppler,
            AngleTracker = RfAngleTrackerKind.Monopulse,
            Steering = RfSteeringKind.Msa,
            Polarization = RfPolarization.Horizontal,
            EccmFlags = RfEccmCapabilities.None,
            CenterFrequencyHz = 10.0e9,
            BandwidthHz = 2.0e6,
            NoiseFigureLin = 3.0,
            MinDetectableSignalW = 1.0e-16,
            SystemLossLin = 2.0,
            Antenna = new RfAntennaPattern { MainlobeGainLin = 80.0, SidelobeGainLin = 0.3, HalfBeamwidthRad = 0.25 },
        };
        return new SarhSeekerSpec(
            rx,
            gimbalLimitRad,
            dopplerGateHalfWidthMps,
            minClosingSpeedMps,
            coastDurationS,
            dropThresholdS,
            requireContinuousIllumination,
            requireRearReference,
            midcourseDatalinkEnabled,
            handoffRangeM,
            rearAntenna ?? default,
            ccm,
            floodIllumination);
    }

    private static RfEmission MakeEmission(
        Vec3d txPosM,
        Vec3d txVelMps,
        Vec3d beamDir,
        Vec3d? targetPosM = null,
        double peakPowerW = 1000.0,
        double mainlobeGainLin = 100.0,
        double sidelobeGainLin = 0.5,
        double halfBeamwidthRad = 0.25,
        RfPrfRegime prfRegime = RfPrfRegime.Mprf,
        RfWaveformKind waveformKind = RfWaveformKind.PulseDopplerMprf,
        RfRadarMode mode = RfRadarMode.Stt,
        EntityHandle? emitter = null)
    {
        _ = mode;
        return new RfEmission
        {
            Emitter = emitter ?? EntityHandle.Create(1, 1),
            Band = RfBand.X,
            WaveformKind = waveformKind,
            Coherence = RfCoherenceMode.CoherentPulseDoppler,
            PrfRegime = prfRegime,
            AngleTracker = RfAngleTrackerKind.Monopulse,
            Steering = RfSteeringKind.Esa,
            Polarization = RfPolarization.Horizontal,
            EccmFlags = RfEccmCapabilities.None,
            PositionM = txPosM,
            VelocityMps = txVelMps,
            BeamDirection = beamDir,
            CenterFrequencyHz = 10.0e9,
            BandwidthHz = 2.0e6,
            PrfHz = prfRegime == RfPrfRegime.Cw ? 0.0 : 15000.0,
            PulseWidthS = 2.0e-6,
            DwellS = 0.008,
            DutyCycleLin = 0.03,
            HopSetSize = 4,
            PeakPowerW = peakPowerW,
            Antenna = new RfAntennaPattern
            {
                MainlobeGainLin = mainlobeGainLin,
                HalfBeamwidthRad = halfBeamwidthRad,
                SidelobeGainLin = sidelobeGainLin,
            },
            SystemLossLin = 1.5,
        };
    }

    private static RfTargetDescriptor MakeTarget(
        Vec3d posM,
        Vec3d velMps,
        Quatd bodyToWorld,
        double noseM2 = 12.0,
        double beamM2 = 20.0,
        double tailM2 = 5.0,
        double lengthM = 10.0,
        byte swerling = 1,
        EntityHandle? handle = null)
    {
        return new RfTargetDescriptor
        {
            Target = handle ?? EntityHandle.Create(2, 1),
            PositionM = posM,
            VelocityMps = velMps,
            BodyToWorld = bodyToWorld,
            Rcs = new RcsProfile { NoseRcsM2 = noseM2, BeamRcsM2 = beamM2, TailRcsM2 = tailM2 },
            PhysicalLengthM = lengthM,
            SwerlingCase = swerling,
        };
    }

    private static Xoroshiro128Plus SeededRng(ulong seed)
    {
        var split = new SplitMix64(seed);
        return Xoroshiro128Plus.FromSeed(split.NextUInt64());
    }

    [Fact]
    public void SarhSeekerSectionBakesLoadsRoundTripsAndRejectsInvalidInput()
    {
        string validYaml = BuildSarhOrdnanceYaml();
        byte[] first = ConfigBaker.Bake(validYaml);
        byte[] second = ConfigBaker.Bake(validYaml);
        Assert.Equal(first, second);

        SimDefSet set = SimDef.Load(new Dictionary<string, ReadOnlyMemory<byte>> { ["sarh.simdef"] = first });
        Assert.True(set.Ordnances.TryGetValue("sarh.simdef", out OrdnanceDefinition? def));
        Assert.NotNull(def.SarhSeeker);
        Assert.Equal(OrdnanceSeekerKind.SemiActiveRadar, def.SeekerKind);
        Assert.NotNull(def.Guidance);
        SarhSeekerSpec spec = def.SarhSeeker!;
        Assert.Equal(1.0, spec.GimbalLimitRad, 9);
        Assert.Equal(90.0, spec.DopplerGateHalfWidthMps, 9);
        Assert.Equal(50.0, spec.MinClosingSpeedMps, 9);
        Assert.Equal(0.25, spec.CoastDurationS, 9);
        Assert.Equal(1.0, spec.DropThresholdS, 9);
        Assert.Equal(1500.0, spec.HandoffRangeM, 9);
        Assert.True(spec.RequireContinuousIllumination);
        Assert.False(spec.RequireRearReference);
        Assert.Equal(RfReceiverRole.OneWayIntercept, spec.Receiver.Role);
        Assert.Equal(80.0, spec.Receiver.Antenna.MainlobeGainLin, 9);

        // Positive rear-reference block round-trips its antenna values and flag bit.
        byte[] rearPack = ConfigBaker.Bake(BuildSarhOrdnanceYaml(
            requireRearReference: true, rearMainlobeGain: 10.0, rearSidelobeGain: 0.5, rearHalfBeamwidthRad: 1.2));
        SimDefSet rearSet = SimDef.Load(new Dictionary<string, ReadOnlyMemory<byte>> { ["rear.simdef"] = rearPack });
        SarhSeekerSpec rearSpec = rearSet.Ordnances["rear.simdef"].SarhSeeker!;
        Assert.True(rearSpec.RequireRearReference);
        Assert.Equal(10.0, rearSpec.RearReferenceAntenna.MainlobeGainLin, 9);
        Assert.Equal(0.5, rearSpec.RearReferenceAntenna.SidelobeGainLin, 9);
        Assert.Equal(1.2, rearSpec.RearReferenceAntenna.HalfBeamwidthRad, 9);
        Assert.Equal((byte)3, rearSpec.FlagsByte);

        // Legacy guided ordnance (no seeker section) keeps launcher-track behavior
        // and does not acquire a SARH spec; pack layout for it is unchanged.
        byte[] legacyPack = ConfigBaker.Bake(BuildSarhOrdnanceYaml(includeSeeker: false));
        SimDefSet legacySet = SimDef.Load(new Dictionary<string, ReadOnlyMemory<byte>> { ["legacy.simdef"] = legacyPack });
        Assert.True(legacySet.Ordnances.TryGetValue("legacy.simdef", out OrdnanceDefinition? legacyDef));
        Assert.Null(legacyDef.SarhSeeker);
        Assert.Equal(OrdnanceSeekerKind.LauncherTrackDatalink, legacyDef.SeekerKind);
        Assert.Equal(2u, BinaryPrimitives.ReadUInt16LittleEndian(legacyPack.AsSpan(SimDef.HeaderSize + 4)));

        string unguidedYaml = File.ReadAllText(Path.Combine(AppContext.BaseDirectory, "OrdnanceFixtures", "synthetic-ordnance.yaml"));
        SimDefSet unguidedSet = SimDef.Load(new Dictionary<string, ReadOnlyMemory<byte>> { ["unguided.simdef"] = ConfigBaker.Bake(unguidedYaml) });
        Assert.Equal(OrdnanceSeekerKind.None, unguidedSet.Ordnances["unguided.simdef"].SeekerKind);

        // A seeker block on unguided ordnance (no guidance:) is rejected at bake time.
        Assert.Throws<InvalidDataException>(() => ConfigBaker.Bake(BuildSarhOrdnanceYaml(includeGuidance: false)));

        // Wrong gimbal, wrong timer ordering, missing rear antenna and unknown key all fail closed.
        Assert.Throws<InvalidDataException>(() => ConfigBaker.Bake(BuildSarhOrdnanceYaml(gimbalLimitRad: 0.0)));
        Assert.Throws<InvalidDataException>(() => ConfigBaker.Bake(BuildSarhOrdnanceYaml(coastDurationS: 0.5, dropThresholdS: 0.4)));
        Assert.Throws<InvalidDataException>(() => ConfigBaker.Bake(BuildSarhOrdnanceYaml(requireRearReference: true)));
        Assert.Throws<InvalidDataException>(() => ConfigBaker.Bake(validYaml.Replace("handoff_range_m: 1500", "handoff_range_m: 1500\n  unknown_key: 1")));
        Assert.Throws<InvalidDataException>(() => ConfigBaker.Bake(validYaml.Replace("role: one_way_intercept", "role: two_way_radar")));
        Assert.Throws<ArgumentOutOfRangeException>(() => new SarhSeekerSpec(
            MakeSpec().Receiver, 0.0, 90.0, 50.0, 0.25, 1.0, true, false, false, 1500.0, default));
        Assert.Throws<ArgumentOutOfRangeException>(() => new SarhSeekerSpec(
            MakeSpec().Receiver, 1.0, 90.0, 50.0, 0.25, 1.0, true, false, true, 1500.0, default));

        // Explicit midcourse datalink capability is opt-in (flag bit 2) and only
        // legal for a non-continuous seeker; absent key defaults to false.
        Assert.False(spec.MidcourseDatalinkEnabled);
        byte[] midcoursePack = ConfigBaker.Bake(BuildSarhOrdnanceYaml(
            requireContinuousIllumination: false, midcourseDatalink: true, handoffRangeM: 900.0));
        SimDefSet midcourseSet = SimDef.Load(new Dictionary<string, ReadOnlyMemory<byte>> { ["midcourse.simdef"] = midcoursePack });
        SarhSeekerSpec midcourseSpec = midcourseSet.Ordnances["midcourse.simdef"].SarhSeeker!;
        Assert.False(midcourseSpec.RequireContinuousIllumination);
        Assert.True(midcourseSpec.MidcourseDatalinkEnabled);
        Assert.Equal(900.0, midcourseSpec.HandoffRangeM, 9);
        Assert.Equal((byte)4, midcourseSpec.FlagsByte);

        // Raw binary validation: corrupt seeker section kind and flags.
        int defLen = (int)BinaryPrimitives.ReadUInt32LittleEndian(first.AsSpan(SimDef.HeaderSize + 8));
        int seekerSectionStart = SimDef.HeaderSize + SimDef.SectionHeaderSize + defLen;
        Assert.Equal((ushort)7, BinaryPrimitives.ReadUInt16LittleEndian(first.AsSpan(seekerSectionStart)));
        Assert.Equal((ushort)1, BinaryPrimitives.ReadUInt16LittleEndian(first.AsSpan(seekerSectionStart + 2)));
        int payloadStart = seekerSectionStart + SimDef.SectionHeaderSize;

        byte[] badKind = (byte[])first.Clone();
        badKind[payloadStart] = 0;
        Assert.Throws<InvalidDataException>(() => SimDef.Load(new Dictionary<string, ReadOnlyMemory<byte>> { ["bad.simdef"] = badKind }));

        byte[] badFlags = (byte[])first.Clone();
        badFlags[seekerSectionStart + 2] = 0;
        badFlags[seekerSectionStart + 3] = 0;
        Assert.Throws<InvalidDataException>(() => SimDef.Load(new Dictionary<string, ReadOnlyMemory<byte>> { ["bad.simdef"] = badFlags }));

        byte[] badLength = first[..^1];
        Assert.Throws<InvalidDataException>(() => SimDef.Load(new Dictionary<string, ReadOnlyMemory<byte>> { ["bad.simdef"] = badLength }));

        // Raw tamper: append the valid SARH section to an unguided schema-1 pack.
        // The loader must reject a seeker on an ordnance without guidance.
        byte[] unguidedPack = ConfigBaker.Bake(unguidedYaml);
        int seekerLen = (int)BinaryPrimitives.ReadUInt32LittleEndian(first.AsSpan(seekerSectionStart + 8));
        byte[] tampered = new byte[unguidedPack.Length + SimDef.SectionHeaderSize + seekerLen];
        unguidedPack.CopyTo(tampered, 0);
        int append = unguidedPack.Length;
        BinaryPrimitives.WriteUInt16LittleEndian(tampered.AsSpan(append), 7);
        BinaryPrimitives.WriteUInt16LittleEndian(tampered.AsSpan(append + 2), 1);
        BinaryPrimitives.WriteUInt16LittleEndian(tampered.AsSpan(append + 4), 1);
        BinaryPrimitives.WriteUInt32LittleEndian(tampered.AsSpan(append + 8), (uint)seekerLen);
        first.AsSpan(payloadStart, seekerLen).CopyTo(tampered.AsSpan(append + SimDef.SectionHeaderSize));
        ushort oldCount = BinaryPrimitives.ReadUInt16LittleEndian(tampered.AsSpan(14));
        BinaryPrimitives.WriteUInt16LittleEndian(tampered.AsSpan(14), (ushort)(oldCount + 1));
        BinaryPrimitives.WriteUInt32LittleEndian(tampered.AsSpan(16), (uint)(tampered.Length - SimDef.HeaderSize));
        Assert.Throws<InvalidDataException>(() => SimDef.Load(new Dictionary<string, ReadOnlyMemory<byte>> { ["tampered.simdef"] = tampered }));
    }

    [Fact]
    public void KernelBistaticBudgetMatchesAnalyticalAndProducesGuidanceTrack()
    {
        SarhSeekerSpec spec = MakeSpec();
        var terrain = new ClearTerrain();
        var targetPos = new Vec3d(3000.0, 0.0, 5000.0);
        var targetVel = new Vec3d(-160.0, 0.0, 0.0);
        var txPos = new Vec3d(0.0, 0.0, 5000.0);
        var txVel = new Vec3d(220.0, 0.0, 0.0);
        var mslPos = new Vec3d(20.0, 500.0, 5000.0);
        Vec3d los = Sub(targetPos, mslPos);
        Vec3d u2 = Unit(los);
        var mslVel = new Vec3d(520.0, 0.0, 0.0);
        Quatd mslBody = QuatZ(0.0);
        Vec3d mslFwd = FrameRotation.Rotate(mslBody, new Vec3d(1, 0, 0));
        Assert.True(Dot(mslFwd, u2) > 0.98);
        Vec3d u1 = Unit(Sub(targetPos, txPos));
        RfEmission emission = MakeEmission(txPos, txVel, u1, targetPos);
        EntityHandle targetHandle = EntityHandle.Create(2, 1);
        RfTargetDescriptor target = MakeTarget(targetPos, targetVel, QuatZ(Pi), handle: targetHandle);
        Xoroshiro128Plus rng = SeededRng(1234);
        FrontEndConfig fe = SarhSeekerKernel.DefaultFrontEndConfig with { BypassCfarThreshold = true };
        bool detected = SarhSeekerKernel.EvaluateSarhSeeker(
            [emission], [RfRadarMode.Stt], [target], terrain, spec, default,
            mslPos, mslVel, mslBody, 0.0, Dt, fe, ReadOnlySpan<ChaffCloudDescriptor>.Empty,
            default, ref rng, out SarhSeekerState next, out OrdnanceTrackEstimate estimate, out SarhSeekerDiagnostics diag);
        Assert.True(detected);
        Assert.True(diag.IlluminationValid);
        Assert.Equal(100.0, diag.TxGainLin, 9);
        Assert.Equal(80.0, diag.RxGainLin, 9);
        Assert.Equal(1.0, diag.Leg1ChaffLossLin, 12);
        Assert.Equal(1.0, diag.Leg2ChaffLossLin, 12);

        double r1 = Length(Sub(targetPos, txPos));
        double r2 = Length(Sub(targetPos, mslPos));
        double l1Atm = RfMath.ComputeAtmosphericLossLin(r1, emission.CenterFrequencyHz, 5000.0, false);
        double l2Atm = RfMath.ComputeAtmosphericLossLin(r2, emission.CenterFrequencyHz, 5000.0, false);
        Assert.Equal(l1Atm, diag.Leg1AtmLossLin, 12);
        Assert.Equal(l2Atm, diag.Leg2AtmLossLin, 12);
        Quatd inv = FrameRotation.Inverse(target.BodyToWorld);
        RcsProfile rcs = target.Rcs;
        double expectedRcs = RfMath.QueryRcsM2(in rcs, FrameRotation.Rotate(inv, new Vec3d(-u1.X, -u1.Y, -u1.Z)), FrameRotation.Rotate(inv, new Vec3d(-u2.X, -u2.Y, -u2.Z)), RfBand.X);
        double expectedLoss = emission.SystemLossLin * spec.Receiver.SystemLossLin * l1Atm * l2Atm;
        double expectedPower = RfMath.ComputeBistaticReceivedPowerW(1000.0, 100.0, 80.0, RfMath.SpeedOfLightMps / emission.CenterFrequencyHz, expectedRcs, txPos, targetPos, mslPos, expectedLoss);
        Assert.Equal(expectedRcs, diag.BistaticRcsM2, 9);
        Assert.Equal(expectedLoss, diag.TotalLossLin, 9);
        Assert.True(Math.Abs(expectedPower - diag.ReceivedPowerW) <= 1e-12 * Math.Abs(expectedPower),
            $"Expected analytical bistatic power {expectedPower:E6} W, got {diag.ReceivedPowerW:E6} W.");
        double wavelength = RfMath.SpeedOfLightMps / emission.CenterFrequencyHz;
        double expectedPathRate = Dot(Sub(targetVel, txVel), u1) + Dot(Sub(targetVel, mslVel), u2);
        Assert.Equal(expectedPathRate, diag.PathRateMps, 9);
        Assert.Equal(-expectedPathRate / wavelength, diag.DopplerHz, 9);
        Assert.True(diag.SinrLin > 1.0);
        Assert.InRange(diag.Pd, 0.0, 1.0);

        Assert.Equal(SarhSeekerPhase.Locked, next.Phase);
        Assert.True(next.Locked);
        Assert.False(next.Coasting);
        Assert.False(next.Lost);
        Assert.Equal(emission.Emitter, next.Illuminator);
        Assert.Equal(targetHandle, next.Target);
        Assert.Equal(10.0e9, next.CenterFrequencyHz, 0);
        Assert.Equal(0.0, next.LastDetectTimeS, 12);
        Assert.InRange(Math.Abs(Length(next.LosDirWorld) - 1.0), 0.0, 1e-9);
        Assert.True(next.ClosingSpeedMps > 0.0);
        Assert.True(estimate.Valid);
        Assert.Equal(targetHandle, next.Target);
        double estRange = Length(Sub(estimate.PositionM, mslPos));
        Assert.Equal(SarhSeekerKernel.DefaultAssumedRangeM, estRange, 6);

        // The synthetic estimate must reproduce the seeker's closing speed and
        // LOS angular rate when consumed by StepGuided's PN equations.
        Vec3d estRel = Sub(estimate.VelocityMps, mslVel);
        Vec3d estLos = Sub(estimate.PositionM, mslPos);
        double estClosure = -Dot(estLos, estRel) / Length(estLos);
        Assert.Equal(next.ClosingSpeedMps, estClosure, 6);
        Vec3d omegaEst = new(
            ((estLos.Y * estRel.Z) - (estLos.Z * estRel.Y)) / (estRange * estRange),
            ((estLos.Z * estRel.X) - (estLos.X * estRel.Z)) / (estRange * estRange),
            ((estLos.X * estRel.Y) - (estLos.Y * estRel.X)) / (estRange * estRange));
        Assert.True(Length(Sub(omegaEst, next.LosRateWorldRadps)) < 1e-9);

        // Second dwell in a rotating LOS geometry: the alpha-beta observer
        // produces a non-zero LOS rate and the estimate reproduces it.
        var mslPos2 = new Vec3d(mslPos.X + (mslVel.X * Dt), mslPos.Y + (mslVel.Y * Dt), mslPos.Z + (mslVel.Z * Dt));
        var targetPos2 = new Vec3d(targetPos.X + (targetVel.X * Dt), targetPos.Y + (targetVel.Y * Dt), targetPos.Z + (targetVel.Z * Dt));
        var txPos2 = new Vec3d(txPos.X + (txVel.X * Dt), txPos.Y + (txVel.Y * Dt), txPos.Z + (txVel.Z * Dt));
        Vec3d u1b = Unit(Sub(targetPos2, txPos2));
        RfEmission emission2 = MakeEmission(txPos2, txVel, u1b, targetPos2);
        RfTargetDescriptor target2 = MakeTarget(targetPos2, targetVel, QuatZ(Pi), handle: targetHandle);
        Xoroshiro128Plus rng2 = SeededRng(1235);
        bool detected2 = SarhSeekerKernel.EvaluateSarhSeeker(
            [emission2], [RfRadarMode.Stt], [target2], terrain, spec, next,
            mslPos2, mslVel, mslBody, Dt, Dt, fe, ReadOnlySpan<ChaffCloudDescriptor>.Empty,
            default, ref rng2, out SarhSeekerState next2, out OrdnanceTrackEstimate estimate2, out _);
        Assert.True(detected2);
        Assert.Equal(SarhSeekerPhase.Locked, next2.Phase);
        Assert.True(Length(next2.LosRateWorldRadps) > 1e-6);
        Assert.True(estimate2.Valid);
        Vec3d rel2 = Sub(estimate2.VelocityMps, mslVel);
        Vec3d los2 = Sub(estimate2.PositionM, mslPos2);
        double range2 = Length(los2);
        Assert.Equal(SarhSeekerKernel.DefaultAssumedRangeM, range2, 6);
        double closure2 = -Dot(los2, rel2) / range2;
        Assert.Equal(next2.ClosingSpeedMps, closure2, 6);
        Vec3d omega2 = new(
            ((los2.Y * rel2.Z) - (los2.Z * rel2.Y)) / (range2 * range2),
            ((los2.Z * rel2.X) - (los2.X * rel2.Z)) / (range2 * range2),
            ((los2.X * rel2.Y) - (los2.Y * rel2.X)) / (range2 * range2));
        Assert.True(Length(Sub(omega2, next2.LosRateWorldRadps)) < 1e-9);
    }

    [Fact]
    public void KernelIlluminatorPowerOffSlewOffGimbalAndHorizonCull()
    {
        SarhSeekerSpec spec = MakeSpec();
        var terrain = new ClearTerrain();
        var targetPos = new Vec3d(3000.0, 0.0, 5000.0);
        var targetVel = new Vec3d(-160.0, 0.0, 0.0);
        var txPos = new Vec3d(0.0, 0.0, 5000.0);
        var txVel = new Vec3d(220.0, 0.0, 0.0);
        var mslPos = new Vec3d(20.0, 500.0, 5000.0);
        Vec3d u2 = Unit(Sub(targetPos, mslPos));
        var mslVel = new Vec3d(u2.X * 520.0, u2.Y * 520.0, 0.0);
        Quatd mslBody = QuatZ(Math.Atan2(u2.Y, u2.X));
        Vec3d u1 = Unit(Sub(targetPos, txPos));
        RfTargetDescriptor target = MakeTarget(targetPos, targetVel, QuatZ(Pi));
        EntityHandle emitter = EntityHandle.Create(1, 1);

        // Clear emission detects with bypassed CFAR.
        FrontEndConfig byPass = SarhSeekerKernel.DefaultFrontEndConfig with { BypassCfarThreshold = true };
        RfEmission clear = MakeEmission(txPos, txVel, u1, emitter: emitter);
        Xoroshiro128Plus rng0 = SeededRng(1);
        bool ok = SarhSeekerKernel.EvaluateSarhSeeker([clear], [RfRadarMode.Stt], [target], terrain, spec, default,
            mslPos, mslVel, mslBody, 0.0, Dt, byPass, ReadOnlySpan<ChaffCloudDescriptor>.Empty, default, ref rng0, out _, out _, out SarhSeekerDiagnostics diagOk);
        Assert.True(ok);
        Assert.False(diagOk.CulledPower);

        // Power-off: PeakPowerW=0 is not an eligible illuminator emission.
        RfEmission off = MakeEmission(txPos, txVel, u1, peakPowerW: 0.0, emitter: emitter);
        Xoroshiro128Plus rng1 = SeededRng(1);
        bool okOff = SarhSeekerKernel.EvaluateSarhSeeker([off], [RfRadarMode.Stt], [target], terrain, spec, default,
            mslPos, mslVel, mslBody, 0.0, Dt, byPass, ReadOnlySpan<ChaffCloudDescriptor>.Empty, default, ref rng1, out _, out _, out SarhSeekerDiagnostics diagOff);
        Assert.False(okOff);
        Assert.False(diagOff.IlluminationValid);

        // Slew-off: emitted boresight points 90 deg from target LOS -> only
        // illuminator sidelobe gain applies, received power falls below MDS.
        Vec3d sideDir = new(-u1.Y, u1.X, 0.0);
        RfEmission slewed = MakeEmission(txPos, txVel, sideDir, sidelobeGainLin: 0.01, emitter: emitter);
        Xoroshiro128Plus rng2 = SeededRng(1);
        bool okSlewed = SarhSeekerKernel.EvaluateSarhSeeker([slewed], [RfRadarMode.Stt], [target], terrain, spec, default,
            mslPos, mslVel, mslBody, 0.0, Dt, byPass, ReadOnlySpan<ChaffCloudDescriptor>.Empty, default, ref rng2, out _, out _, out SarhSeekerDiagnostics diagSlewed);
        Assert.False(okSlewed);
        Assert.True(diagSlewed.CulledPower);
        Assert.Equal(0.01, diagSlewed.TxGainLin, 9);

        // Gimbal: target 75 deg off missile +X with GimbalLimitRad=1.0 rad.
        Quatd offBody = QuatZ(0.0);
        Vec3d sideTargetPos = new(mslPos.X + (1000.0 * Math.Cos(75.0 * Pi / 180.0)), mslPos.Y + (1000.0 * Math.Sin(75.0 * Pi / 180.0)), mslPos.Z);
        RfTargetDescriptor sideTarget = MakeTarget(sideTargetPos, new Vec3d(0, -50, 0), QuatZ(Pi));
        RfEmission towardSide = MakeEmission(txPos, txVel, Unit(Sub(sideTargetPos, txPos)), emitter: emitter);
        Xoroshiro128Plus rng3 = SeededRng(1);
        bool okGimbal = SarhSeekerKernel.EvaluateSarhSeeker([towardSide], [RfRadarMode.Stt], [sideTarget], terrain, spec, default,
            mslPos, new Vec3d(500, 0, 0), offBody, 0.0, Dt, byPass, ReadOnlySpan<ChaffCloudDescriptor>.Empty, default, ref rng3, out _, out _, out SarhSeekerDiagnostics diagGimbal);
        Assert.False(okGimbal);
        Assert.True(diagGimbal.CulledGimbal);

        // Inside gimbal but outside the 0.25 rad mainlobe: seeker sidelobe gain
        // (0.3) is used, not the mainlobe gain.
        SarhSeekerSpec wideGimbal = MakeSpec(gimbalLimitRad: 1.4, minClosingSpeedMps: 0.0);
        Vec3d offAxisTargetPos = new(mslPos.X + (1000.0 * Math.Cos(0.5)), mslPos.Y + (1000.0 * Math.Sin(0.5)), mslPos.Z);
        RfTargetDescriptor offAxisTarget = MakeTarget(offAxisTargetPos, new Vec3d(-100, -50, 0), QuatZ(Pi), noseM2: 100.0, beamM2: 100.0, tailM2: 100.0);
        RfEmission towardOffAxis = MakeEmission(txPos, txVel, Unit(Sub(offAxisTargetPos, txPos)), emitter: emitter);
        Xoroshiro128Plus rng4 = SeededRng(1);
        _ = SarhSeekerKernel.EvaluateSarhSeeker([towardOffAxis], [RfRadarMode.Stt], [offAxisTarget], terrain, wideGimbal, default,
            mslPos, new Vec3d(500, 0, 0), offBody, 0.0, Dt, byPass, ReadOnlySpan<ChaffCloudDescriptor>.Empty, default, ref rng4, out _, out _, out SarhSeekerDiagnostics diagSide);
        Assert.False(diagSide.CulledGimbal);
        Assert.Equal(0.3, diagSide.RxGainLin, 9);

        // Horizon: target beyond 4/3-Earth radio horizon at low altitude.
        var lowTargetPos = new Vec3d(500_000.0, 0.0, 10.0);
        RfTargetDescriptor farTarget = MakeTarget(lowTargetPos, default, QuatZ(Pi));
        RfEmission farEmission = MakeEmission(txPos, txVel, Unit(Sub(lowTargetPos, txPos)), emitter: emitter);
        Xoroshiro128Plus rng5 = SeededRng(1);
        bool okFar = SarhSeekerKernel.EvaluateSarhSeeker([farEmission], [RfRadarMode.Stt], [farTarget], terrain, spec, default,
            mslPos, mslVel, mslBody, 0.0, Dt, byPass, ReadOnlySpan<ChaffCloudDescriptor>.Empty, default, ref rng5, out _, out _, out SarhSeekerDiagnostics diagFar);
        Assert.False(okFar);
        Assert.True(diagFar.CulledHorizon);
    }

    [Fact]
    public void KernelDopplerGateMinClosingAndLookDownMlc()
    {
        SarhSeekerSpec spec = MakeSpec(minClosingSpeedMps: 0.0);
        var terrain = new ClearTerrain();
        var targetPos = new Vec3d(3000.0, 0.0, 5000.0);
        var targetVel = new Vec3d(-160.0, 0.0, 0.0);
        var txPos = new Vec3d(0.0, 0.0, 5000.0);
        var txVel = new Vec3d(220.0, 0.0, 0.0);
        var mslPos = new Vec3d(20.0, 500.0, 5000.0);
        Vec3d u2 = Unit(Sub(targetPos, mslPos));
        var mslVel = new Vec3d(u2.X * 520.0, u2.Y * 520.0, 0.0);
        Quatd mslBody = QuatZ(Math.Atan2(u2.Y, u2.X));
        RfEmission emission = MakeEmission(txPos, txVel, Unit(Sub(targetPos, txPos)));
        EntityHandle targetHandle = EntityHandle.Create(2, 1);
        RfTargetDescriptor target = MakeTarget(targetPos, targetVel, QuatZ(Pi), handle: targetHandle);
        FrontEndConfig byPass = SarhSeekerKernel.DefaultFrontEndConfig with { BypassCfarThreshold = true };

        Xoroshiro128Plus rng = SeededRng(77);
        bool first = SarhSeekerKernel.EvaluateSarhSeeker([emission], [RfRadarMode.Stt], [target], terrain, spec, default,
            mslPos, mslVel, mslBody, 0.0, Dt, byPass, ReadOnlySpan<ChaffCloudDescriptor>.Empty, default, ref rng, out SarhSeekerState locked, out _, out _);
        Assert.True(first);
        Assert.True(locked.Locked);

        // Next dwell: target reverses to +x; its bistatic path rate moves far
        // outside the gate around the tracked target Doppler.
        RfTargetDescriptor receding = MakeTarget(targetPos, new Vec3d(160.0, 0.0, 0.0), QuatZ(Pi), handle: targetHandle);
        Xoroshiro128Plus rng2 = SeededRng(78);
        bool gated = SarhSeekerKernel.EvaluateSarhSeeker([emission], [RfRadarMode.Stt], [receding], terrain, spec, locked,
            mslPos, mslVel, mslBody, Dt, Dt, byPass, ReadOnlySpan<ChaffCloudDescriptor>.Empty, default, ref rng2, out SarhSeekerState coast, out OrdnanceTrackEstimate coastEst, out SarhSeekerDiagnostics diagGate);
        Assert.False(gated);
        Assert.True(diagGate.CulledDopplerGate);
        Assert.Equal(SarhSeekerPhase.Coasting, coast.Phase);
        Assert.True(coastEst.Valid);

        // Min closing speed rejects a rapidly receding target even on first detection:
        // bistatic closing ~= 740 - 2*400 = -60 m/s < 100 m/s.
        SarhSeekerSpec closingSpec = MakeSpec(minClosingSpeedMps: 100.0);
        RfTargetDescriptor recedingFast = MakeTarget(targetPos, new Vec3d(400.0, 0.0, 0.0), QuatZ(Pi));
        Xoroshiro128Plus rng3 = SeededRng(79);
        bool stationaryDetected = SarhSeekerKernel.EvaluateSarhSeeker([emission], [RfRadarMode.Stt], [recedingFast], terrain, closingSpec, default,
            mslPos, mslVel, mslBody, 0.0, Dt, byPass, ReadOnlySpan<ChaffCloudDescriptor>.Empty, default, ref rng3, out _, out _, out SarhSeekerDiagnostics diagClosing);
        Assert.False(stationaryDetected);
        Assert.True(diagClosing.CulledMinClosing);

        // Look-down coherent MLC notch: stationary-in-ground-radial target is
        // rejected when the seeker looks down at it.
        var highMsl = new Vec3d(20.0, 0.0, 6000.0);
        var lowTgt = new Vec3d(3020.0, 0.0, 5000.0);
        Vec3d lookDir = Unit(Sub(lowTgt, highMsl));
        Quatd lookBody = QuatZ(Math.Atan2(lookDir.Y, lookDir.X));
        // Small pitch not needed for body +X gimbal within 1 rad; forward +X
        // remains 0.319 rad below target LOS, inside gimbal and mainlobe.
        var slowTgtVel = new Vec3d(-160.0, 0.0, 0.0);
        // Ground-referenced bistatic radial of a target moving along -x while
        // both u1,u2 point mostly +x is non-zero; choose a target moving
        // perpendicular so its radial component is ~0 in the notch.
        var notchVel = new Vec3d(0.0, 0.0, -0.0);
        RfTargetDescriptor notchTarget = MakeTarget(lowTgt, notchVel, QuatZ(Pi));
        RfEmission notchEmission = MakeEmission(txPos, txVel, Unit(Sub(lowTgt, txPos)));
        SarhSeekerSpec mlcSpec = MakeSpec(minClosingSpeedMps: 0.0);
        Xoroshiro128Plus rng4 = SeededRng(80);
        bool mlcDetected = SarhSeekerKernel.EvaluateSarhSeeker([notchEmission], [RfRadarMode.Stt], [notchTarget], terrain, mlcSpec, default,
            highMsl, new Vec3d(500, 0, 0), lookBody, 0.0, Dt, byPass, ReadOnlySpan<ChaffCloudDescriptor>.Empty, default, ref rng4, out _, out _, out SarhSeekerDiagnostics diagMlc);
        Assert.False(mlcDetected);
        Assert.True(diagMlc.CulledMlc);
        _ = slowTgtVel;
    }

    [Fact]
    public void KernelRearReferenceGatesLockAndUsesActualEmissionGeometry()
    {
        var terrain = new ClearTerrain();
        var targetPos = new Vec3d(3000.0, 0.0, 5000.0);
        var targetVel = new Vec3d(-160.0, 0.0, 0.0);
        var txPos = new Vec3d(0.0, 0.0, 5000.0);
        var txVel = new Vec3d(220.0, 0.0, 0.0);
        var mslPos = new Vec3d(20.0, 500.0, 5000.0);
        Vec3d u2 = Unit(Sub(targetPos, mslPos));
        var mslVel = new Vec3d(u2.X * 520.0, u2.Y * 520.0, 0.0);
        Quatd mslBody = QuatZ(Math.Atan2(u2.Y, u2.X));
        RfEmission emission = MakeEmission(txPos, txVel, Unit(Sub(targetPos, txPos)));
        RfTargetDescriptor target = MakeTarget(targetPos, targetVel, QuatZ(Pi));
        FrontEndConfig byPass = SarhSeekerKernel.DefaultFrontEndConfig with { BypassCfarThreshold = true };

        // Rear antenna mostly aft-facing but wide enough to collect direct
        // illuminator leakage; link is strong at 500 m.
        RfAntennaPattern rear = new() { MainlobeGainLin = 10.0, SidelobeGainLin = 0.5, HalfBeamwidthRad = 1.2 };
        SarhSeekerSpec withRear = MakeSpec(requireRearReference: true, rearAntenna: rear);
        Xoroshiro128Plus rng = SeededRng(90);
        bool detected = SarhSeekerKernel.EvaluateSarhSeeker([emission], [RfRadarMode.Stt], [target], terrain, withRear, default,
            mslPos, mslVel, mslBody, 0.0, Dt, byPass, ReadOnlySpan<ChaffCloudDescriptor>.Empty, default, ref rng, out SarhSeekerState locked, out _, out SarhSeekerDiagnostics diag);
        Assert.True(detected);
        Assert.True(diag.RearReferenceRequired);
        Assert.True(diag.RearReferenceValid);
        Assert.True(diag.RearReferencePowerW > withRear.Receiver.MinDetectableSignalW);
        Assert.True(locked.RearReferenceValid);

        // Expected direct-path power uses illuminator tx gain toward the missile
        // from the actual emitted boresight (+x target beam -> rearward missile
        // lies in sidelobe: 0.5), the separate rear pattern and one-way loss.
        double directRange = Length(Sub(txPos, mslPos));
        double atm = RfMath.ComputeAtmosphericLossLin(directRange, emission.CenterFrequencyHz, 5000.0, false);
        Vec3d toMsl = Unit(Sub(mslPos, txPos));
        double txGainToMsl = Dot(Unit(emission.BeamDirection), toMsl) >= Math.Cos(emission.Antenna.HalfBeamwidthRad)
            ? emission.Antenna.MainlobeGainLin : emission.Antenna.SidelobeGainLin;
        Vec3d mslFwd = FrameRotation.Rotate(mslBody, new Vec3d(1, 0, 0));
        double rearGain = Dot(Scale(mslFwd, -1.0), Unit(Sub(txPos, mslPos))) >= Math.Cos(rear.HalfBeamwidthRad)
            ? rear.MainlobeGainLin : rear.SidelobeGainLin;
        double expectedRearPower = RfMath.ComputeOneWayReceivedPowerW(emission.PeakPowerW, txGainToMsl, rearGain,
            RfMath.SpeedOfLightMps / emission.CenterFrequencyHz, directRange, emission.SystemLossLin * withRear.Receiver.SystemLossLin * atm);
        Assert.Equal(expectedRearPower, diag.RearReferencePowerW, 15);

        // Narrow zero-sidelobe rear antenna pointed away from the illuminator:
        // direct reference fails, so no lock even though the main return is strong.
        RfAntennaPattern narrowRear = new() { MainlobeGainLin = 10.0, SidelobeGainLin = 0.0, HalfBeamwidthRad = 0.05 };
        SarhSeekerSpec rearGate = MakeSpec(requireRearReference: true, rearAntenna: narrowRear);
        Xoroshiro128Plus rng2 = SeededRng(91);
        bool gated = SarhSeekerKernel.EvaluateSarhSeeker([emission], [RfRadarMode.Stt], [target], terrain, rearGate, default,
            mslPos, mslVel, mslBody, 0.0, Dt, byPass, ReadOnlySpan<ChaffCloudDescriptor>.Empty, default, ref rng2, out SarhSeekerState blocked, out OrdnanceTrackEstimate blockedEst, out SarhSeekerDiagnostics diagBlocked);
        Assert.False(gated);
        Assert.True(diagBlocked.IlluminationValid);
        Assert.False(diagBlocked.RearReferenceValid);
        Assert.False(blockedEst.Valid);
        Assert.NotEqual(SarhSeekerPhase.Locked, blocked.Phase);

        // If already locked, loss of the rear reference makes the seeker coast.
        SarhSeekerSpec gatedSpec = MakeSpec(requireRearReference: true, rearAntenna: narrowRear);
        Xoroshiro128Plus rng3 = SeededRng(92);
        bool coasted = SarhSeekerKernel.EvaluateSarhSeeker([emission], [RfRadarMode.Stt], [target], terrain, gatedSpec, locked,
            mslPos, mslVel, mslBody, Dt, Dt, byPass, ReadOnlySpan<ChaffCloudDescriptor>.Empty, default, ref rng3, out SarhSeekerState after, out OrdnanceTrackEstimate afterEst, out _);
        Assert.False(coasted);
        Assert.True(after.Coasting);
        Assert.True(afterEst.Valid);
    }

    [Fact]
    public void KernelLatchedIlluminatorFallsBackWhenUnavailableAndClearsSearchingDeadlock()
    {
        SarhSeekerSpec spec = MakeSpec();
        var terrain = new ClearTerrain();
        var targetPos = new Vec3d(3000.0, 0.0, 5000.0);
        var targetVel = new Vec3d(-160.0, 0.0, 0.0);
        var txPos = new Vec3d(0.0, 0.0, 5000.0);
        var txVel = new Vec3d(220.0, 0.0, 0.0);
        var mslPos = new Vec3d(20.0, 500.0, 5000.0);
        Vec3d u2 = Unit(Sub(targetPos, mslPos));
        var mslVel = new Vec3d(u2.X * 520.0, u2.Y * 520.0, 0.0);
        Quatd mslBody = QuatZ(Math.Atan2(u2.Y, u2.X));
        Vec3d beam = Unit(Sub(targetPos, txPos));
        EntityHandle emitterA = EntityHandle.Create(11, 1);
        EntityHandle emitterB = EntityHandle.Create(12, 1);
        RfEmission emissionA = MakeEmission(txPos, txVel, beam, emitter: emitterA);
        RfEmission emissionB = MakeEmission(txPos, txVel, beam, emitter: emitterB);
        RfTargetDescriptor target = MakeTarget(targetPos, targetVel, QuatZ(Pi));
        FrontEndConfig byPass = SarhSeekerKernel.DefaultFrontEndConfig with { BypassCfarThreshold = true };

        // First valid illumination dwell without any target latches emitter A while Searching.
        Xoroshiro128Plus rng = SeededRng(111);
        _ = SarhSeekerKernel.EvaluateSarhSeeker([emissionA], [RfRadarMode.Stt], ReadOnlySpan<RfTargetDescriptor>.Empty,
            terrain, spec, default, mslPos, mslVel, mslBody, 0.0, Dt, byPass,
            ReadOnlySpan<ChaffCloudDescriptor>.Empty, default, ref rng,
            out SarhSeekerState searching, out _, out _);
        Assert.Equal(SarhSeekerPhase.Searching, searching.Phase);
        Assert.Equal(emitterA, searching.Illuminator);

        // Emitter A shuts down; only emitter B is on the bus. The old early return
        // kept latch A forever and never evaluated emitter B or the target.
        Xoroshiro128Plus rng2 = SeededRng(112);
        bool detected = SarhSeekerKernel.EvaluateSarhSeeker([emissionB], [RfRadarMode.Stt], [target],
            terrain, spec, searching, mslPos, mslVel, mslBody, Dt, Dt, byPass,
            ReadOnlySpan<ChaffCloudDescriptor>.Empty, default, ref rng2,
            out SarhSeekerState locked, out OrdnanceTrackEstimate estimate, out SarhSeekerDiagnostics diag);
        Assert.True(detected);
        Assert.True(diag.IlluminationValid);
        Assert.Equal(emitterB, diag.Illuminator);
        Assert.Equal(SarhSeekerPhase.Locked, locked.Phase);
        Assert.Equal(emitterB, locked.Illuminator);
        Assert.True(estimate.Valid);
    }

    [Fact]
    public void KernelResolvedChaffCompetesThenDopplerGateRejectsItsDeceleratingReturn()
    {
        SarhSeekerSpec spec = MakeSpec(dopplerGateHalfWidthMps: 90.0);
        var terrain = new ClearTerrain();
        var chaffPos = new Vec3d(2500.0, 0.0, 5000.0);
        var chaffVel = new Vec3d(-160.0, 0.0, 0.0);
        var txPos = new Vec3d(0.0, 0.0, 5000.0);
        var txVel = new Vec3d(220.0, 0.0, 0.0);
        var mslPos = new Vec3d(20.0, 500.0, 5000.0);
        Vec3d u2 = Unit(Sub(chaffPos, mslPos));
        var mslVel = new Vec3d(u2.X * 520.0, u2.Y * 520.0, 0.0);
        Quatd mslBody = QuatZ(Math.Atan2(u2.Y, u2.X));
        Vec3d beam = Unit(Sub(chaffPos, txPos));
        RfEmission emission = MakeEmission(txPos, txVel, beam);
        EntityHandle cloudHandle = EntityHandle.Create(9, 1);
        RfTargetDescriptor chaffTarget = MakeTarget(chaffPos, chaffVel, new Quatd(0, 0, 0, 1),
            noseM2: 30.0, beamM2: 30.0, tailM2: 30.0, lengthM: 0.05, handle: cloudHandle);
        ChaffCloudDescriptor noObscuration = new()
        {
            Cloud = cloudHandle,
            PositionM = chaffPos,
            VelocityMps = chaffVel,
            RadiusM = 15.0,
            EffectiveRcsM2 = 30.0,
            ExtinctionCoeffPerM = 0.0,
        };
        FrontEndConfig byPass = SarhSeekerKernel.DefaultFrontEndConfig with { BypassCfarThreshold = true };

        // Search acquisition may compete on a resolved chaff return: with only the
        // chaff scatterer in the target pool the seeker locks onto its handle.
        Xoroshiro128Plus rng = SeededRng(113);
        bool detected = SarhSeekerKernel.EvaluateSarhSeeker([emission], [RfRadarMode.Stt], [chaffTarget],
            terrain, spec, default, mslPos, mslVel, mslBody, 0.0, Dt, byPass,
            [noObscuration], default, ref rng, out SarhSeekerState locked,
            out OrdnanceTrackEstimate estimate, out SarhSeekerDiagnostics diag);
        Assert.True(detected);
        Assert.True(locked.Locked);
        Assert.Equal(cloudHandle, locked.Target);
        Assert.Equal(cloudHandle, diag.EvaluatedTarget);
        Assert.Equal(1.0, diag.Leg1ChaffLossLin, 12);
        Assert.Equal(1.0, diag.Leg2ChaffLossLin, 12);
        Assert.True(estimate.Valid);

        // The line-of-sight geometry is unchanged, but the cloud's velocity shifts
        // the bistatic path rate by 200 m/s, far outside the 90 m/s gate.
        Vec3d u1 = Unit(Sub(chaffPos, txPos));
        var shiftedVel = new Vec3d(chaffVel.X + (200.0 * u1.X), chaffVel.Y + (200.0 * u1.Y), chaffVel.Z + (200.0 * u1.Z));
        RfTargetDescriptor chaffShifted = chaffTarget with { VelocityMps = shiftedVel };
        Xoroshiro128Plus rng2 = SeededRng(114);
        bool detectedAfterShift = SarhSeekerKernel.EvaluateSarhSeeker([emission], [RfRadarMode.Stt], [chaffShifted],
            terrain, spec, locked, mslPos, mslVel, mslBody, Dt, Dt, byPass,
            [noObscuration], default, ref rng2, out SarhSeekerState coasting,
            out _, out SarhSeekerDiagnostics diagShift);
        Assert.False(detectedAfterShift);
        Assert.True(diagShift.CulledDopplerGate);
        Assert.True(coasting.Coasting);
    }

    [Fact]
    public void KernelStrongerGatedScattererCanCaptureAnAlreadyLockedSeeker()
    {
        SarhSeekerSpec spec = MakeSpec(dopplerGateHalfWidthMps: 90.0);
        var terrain = new ClearTerrain();
        var targetPos = new Vec3d(3000.0, 0.0, 5000.0);
        var targetVel = new Vec3d(-160.0, 0.0, 0.0);
        var txPos = new Vec3d(0.0, 0.0, 5000.0);
        var txVel = new Vec3d(220.0, 0.0, 0.0);
        var mslPos = new Vec3d(20.0, 500.0, 5000.0);
        Vec3d u2 = Unit(Sub(targetPos, mslPos));
        var mslVel = new Vec3d(u2.X * 520.0, u2.Y * 520.0, 0.0);
        Quatd mslBody = QuatZ(Math.Atan2(u2.Y, u2.X));
        Vec3d beam = Unit(Sub(targetPos, txPos));
        RfEmission emission = MakeEmission(txPos, txVel, beam);
        EntityHandle targetHandle = EntityHandle.Create(2, 1);
        EntityHandle cloudHandle = EntityHandle.Create(9, 1);
        RfTargetDescriptor target = MakeTarget(targetPos, targetVel, QuatZ(Pi),
            noseM2: 5.0, beamM2: 5.0, tailM2: 5.0, lengthM: 15.0, handle: targetHandle);
        RfTargetDescriptor chaff = MakeTarget(targetPos, targetVel, new Quatd(0, 0, 0, 1),
            noseM2: 30.0, beamM2: 30.0, tailM2: 30.0, lengthM: 0.05, handle: cloudHandle);
        ChaffCloudDescriptor noObscuration = new()
        {
            Cloud = cloudHandle,
            PositionM = targetPos,
            VelocityMps = targetVel,
            RadiusM = 15.0,
            EffectiveRcsM2 = 30.0,
            ExtinctionCoeffPerM = 0.0,
        };
        FrontEndConfig byPass = SarhSeekerKernel.DefaultFrontEndConfig with { BypassCfarThreshold = true };

        // Acquire the weaker airframe first.
        Xoroshiro128Plus rng = SeededRng(115);
        bool acquired = SarhSeekerKernel.EvaluateSarhSeeker([emission], [RfRadarMode.Stt], [target],
            terrain, spec, default, mslPos, mslVel, mslBody, 0.0, Dt, byPass,
            [noObscuration], default, ref rng, out SarhSeekerState locked, out _, out _);
        Assert.True(acquired);
        Assert.True(locked.Locked);
        Assert.Equal(targetHandle, locked.Target);

        // Next dwell both returns are inside the gimbal/antenna and Doppler gates at the same geometry.
        // The stronger resolved chaff scatterer must be allowed to capture the existing airframe lock.
        Xoroshiro128Plus rng2 = SeededRng(116);
        bool captured = SarhSeekerKernel.EvaluateSarhSeeker([emission], [RfRadarMode.Stt], [target, chaff],
            terrain, spec, locked, mslPos, mslVel, mslBody, Dt, Dt, byPass,
            [noObscuration], default, ref rng2, out SarhSeekerState seduced, out OrdnanceTrackEstimate estimate,
            out SarhSeekerDiagnostics diag);
        Assert.True(captured);
        Assert.True(seduced.Locked);
        Assert.Equal(cloudHandle, seduced.Target);
        Assert.Equal(cloudHandle, diag.EvaluatedTarget);
        Assert.Equal(2, diag.CandidatesEvaluated);
        Assert.True(estimate.Valid);
    }

    [Fact]
    public void KernelGimbalSteersReceiveMainlobeTowardTrackedLos()
    {
        SarhSeekerSpec spec = MakeSpec(gimbalLimitRad: 1.4, minClosingSpeedMps: 0.0);
        var terrain = new ClearTerrain();
        var mslPos = new Vec3d(20.0, 500.0, 5000.0);
        var txPos = new Vec3d(0.0, 0.0, 5000.0);
        var txVel = new Vec3d(220.0, 0.0, 0.0);
        EntityHandle emitter = EntityHandle.Create(1, 1);

        // Target 0.5 rad off the missile nose: outside the 0.25 rad mainlobe but inside the 1.4 rad gimbal.
        Vec3d targetPos = new(mslPos.X + (1000.0 * Math.Cos(0.5)), mslPos.Y + (1000.0 * Math.Sin(0.5)), mslPos.Z);
        RfTargetDescriptor target = MakeTarget(targetPos, new Vec3d(-100, -50, 0), QuatZ(Pi),
            noseM2: 100.0, beamM2: 100.0, tailM2: 100.0);
        RfEmission emission = MakeEmission(txPos, txVel, Unit(Sub(targetPos, txPos)), emitter: emitter);
        FrontEndConfig byPass = SarhSeekerKernel.DefaultFrontEndConfig with { BypassCfarThreshold = true };
        var identity = new Quatd(0, 0, 0, 1);

        // Search fallback points the receiver at body +X, so the off-axis target is seen in the sidelobe.
        Xoroshiro128Plus rng = SeededRng(120);
        bool acquired = SarhSeekerKernel.EvaluateSarhSeeker([emission], [RfRadarMode.Stt], [target], terrain, spec, default,
            mslPos, new Vec3d(500, 0, 0), identity, 0.0, Dt, byPass,
            ReadOnlySpan<ChaffCloudDescriptor>.Empty, default, ref rng, out SarhSeekerState locked,
            out _, out SarhSeekerDiagnostics searchDiag);
        Assert.True(acquired);
        Assert.True(locked.Locked);
        Assert.Equal(0.3, searchDiag.RxGainLin, 9);

        // Once tracking, the gimbal steers the receive mainlobe along the prior LOS instead of the nose.
        Xoroshiro128Plus rng2 = SeededRng(121);
        bool tracked = SarhSeekerKernel.EvaluateSarhSeeker([emission], [RfRadarMode.Stt], [target], terrain, spec, locked,
            mslPos, new Vec3d(500, 0, 0), identity, Dt, Dt, byPass,
            ReadOnlySpan<ChaffCloudDescriptor>.Empty, default, ref rng2, out SarhSeekerState nextLocked,
            out _, out SarhSeekerDiagnostics trackDiag);
        Assert.True(tracked);
        Assert.True(nextLocked.Locked);
        Assert.False(trackDiag.CulledGimbal);
        Assert.Equal(80.0, trackDiag.RxGainLin, 9);
        Assert.True(trackDiag.ProcessedSignalW > searchDiag.ProcessedSignalW * 100.0,
            $"Steered mainlobe should dominate nose sidelobe reception (search {searchDiag.ProcessedSignalW:E3} W, track {trackDiag.ProcessedSignalW:E3} W).");
    }

    [Fact]
    public void KernelJammerNoiseRespectsTerrainAndChaffPaths()
    {
        SarhSeekerSpec spec = MakeSpec(minClosingSpeedMps: 0.0);
        var targetPos = new Vec3d(3000.0, 0.0, 5000.0);
        var targetVel = new Vec3d(-160.0, 0.0, 0.0);
        var txPos = new Vec3d(0.0, 0.0, 5000.0);
        var txVel = new Vec3d(220.0, 0.0, 0.0);
        var mslPos = new Vec3d(20.0, 500.0, 5000.0);
        Vec3d u2 = Unit(Sub(targetPos, mslPos));
        var mslVel = new Vec3d(u2.X * 520.0, u2.Y * 520.0, 0.0);
        Quatd mslBody = QuatZ(Math.Atan2(u2.Y, u2.X));
        RfEmission emission = MakeEmission(txPos, txVel, Unit(Sub(targetPos, txPos)));
        RfTargetDescriptor target = MakeTarget(targetPos, targetVel, QuatZ(Pi));
        FrontEndConfig byPass = SarhSeekerKernel.DefaultFrontEndConfig with { BypassCfarThreshold = true };

        // Jammer 0.1 rad off the target line from the missile: inside the steered/nose mainlobe,
        // and far enough off the target paths that a terrain blocker at its position touches only its ray.
        double cosA = Math.Cos(0.1);
        double sinA = Math.Sin(0.1);
        Vec3d jDir = new((u2.X * cosA) - (u2.Y * sinA), (u2.X * sinA) + (u2.Y * cosA), 0.0);
        Vec3d jammerPos = Add(mslPos, Scale(jDir, 400.0));
        RfEmission jammer = MakeEmission(jammerPos, default, Unit(Sub(mslPos, jammerPos)),
            peakPowerW: 20000.0, mainlobeGainLin: 20.0, halfBeamwidthRad: 0.3,
            waveformKind: RfWaveformKind.NoiseJammer, emitter: EntityHandle.Create(30, 1));
        RfRadarMode[] modes = [RfRadarMode.Stt, RfRadarMode.Stt];

        Xoroshiro128Plus rngClear = SeededRng(130);
        _ = SarhSeekerKernel.EvaluateSarhSeeker([emission], [RfRadarMode.Stt], [target], new ClearTerrain(), spec, default,
            mslPos, mslVel, mslBody, 0.0, Dt, byPass, ReadOnlySpan<ChaffCloudDescriptor>.Empty, default, ref rngClear,
            out _, out _, out SarhSeekerDiagnostics diagClear);

        Xoroshiro128Plus rngJammed = SeededRng(131);
        bool detectedJammed = SarhSeekerKernel.EvaluateSarhSeeker([emission, jammer], modes, [target], new ClearTerrain(), spec, default,
            mslPos, mslVel, mslBody, 0.0, Dt, byPass, ReadOnlySpan<ChaffCloudDescriptor>.Empty, default, ref rngJammed,
            out _, out _, out SarhSeekerDiagnostics diagJammed);
        Assert.True(detectedJammed);
        Assert.True(diagJammed.SinrLin < diagClear.SinrLin * 0.1,
            $"In-band noise jammer should degrade SINR (clear {diagClear.SinrLin:E3}, jammed {diagJammed.SinrLin:E3}).");

        // Terrain blocks the jammer->missile ray only; jamming contribution vanishes.
        var terrain = new LegSelectiveTerrain(jammerPos, 25.0);
        Xoroshiro128Plus rngTerrain = SeededRng(132);
        _ = SarhSeekerKernel.EvaluateSarhSeeker([emission, jammer], modes, [target], terrain, spec, default,
            mslPos, mslVel, mslBody, 0.0, Dt, byPass, ReadOnlySpan<ChaffCloudDescriptor>.Empty, default, ref rngTerrain,
            out _, out _, out SarhSeekerDiagnostics diagTerrain);
        Assert.Equal(diagClear.SinrLin, diagTerrain.SinrLin, 9);

        // Thick chaff on the jammer->missile ray only: jammer is extinguished while target paths stay clear.
        ChaffCloudDescriptor screen = new()
        {
            Cloud = EntityHandle.Create(77, 1),
            PositionM = Add(jammerPos, Scale(jDir, -100.0)),
            RadiusM = 15.0,
            EffectiveRcsM2 = 0.0,
            ExtinctionCoeffPerM = 2.0,
        };
        Xoroshiro128Plus rngChaff = SeededRng(133);
        _ = SarhSeekerKernel.EvaluateSarhSeeker([emission, jammer], modes, [target], new ClearTerrain(), spec, default,
            mslPos, mslVel, mslBody, 0.0, Dt, byPass, [screen], default, ref rngChaff,
            out _, out _, out SarhSeekerDiagnostics diagChaff);
        Assert.Equal(diagClear.SinrLin, diagChaff.SinrLin, 9);
    }

    [Fact]
    public void KernelRearReferenceRequiresSinrAgainstInBandJamming()
    {
        SarhSeekerSpec spec = MakeSpec(minClosingSpeedMps: 0.0, requireRearReference: true,
            rearAntenna: new RfAntennaPattern { MainlobeGainLin = 10.0, SidelobeGainLin = 0.5, HalfBeamwidthRad = 1.2 });
        var targetPos = new Vec3d(3000.0, 0.0, 5000.0);
        var targetVel = new Vec3d(-160.0, 0.0, 0.0);
        var txPos = new Vec3d(0.0, 0.0, 5000.0);
        var txVel = new Vec3d(220.0, 0.0, 0.0);
        var mslPos = new Vec3d(20.0, 500.0, 5000.0);
        Vec3d u2 = Unit(Sub(targetPos, mslPos));
        var mslVel = new Vec3d(u2.X * 520.0, u2.Y * 520.0, 0.0);
        Quatd mslBody = QuatZ(Math.Atan2(u2.Y, u2.X));
        RfEmission emission = MakeEmission(txPos, txVel, Unit(Sub(targetPos, txPos)));
        RfTargetDescriptor target = MakeTarget(targetPos, targetVel, QuatZ(Pi));
        FrontEndConfig byPass = SarhSeekerKernel.DefaultFrontEndConfig with { BypassCfarThreshold = true };

        // Baseline: clear rear direct path is valid and the target is detected.
        Xoroshiro128Plus rngClear = SeededRng(140);
        bool detectedClear = SarhSeekerKernel.EvaluateSarhSeeker([emission], [RfRadarMode.Stt], [target], new ClearTerrain(), spec, default,
            mslPos, mslVel, mslBody, 0.0, Dt, byPass, ReadOnlySpan<ChaffCloudDescriptor>.Empty, default, ref rngClear,
            out _, out _, out SarhSeekerDiagnostics diagClear);
        Assert.True(detectedClear);
        Assert.True(diagClear.RearReferenceValid);

        // Strong in-band noise jammer behind the missile, in the rear-reference antenna's mainlobe.
        Vec3d jammerPos = Add(mslPos, Scale(u2, -300.0));
        RfEmission rearJammer = MakeEmission(jammerPos, default, Unit(Sub(mslPos, jammerPos)),
            peakPowerW: 20_000.0, mainlobeGainLin: 20.0, halfBeamwidthRad: 0.3,
            waveformKind: RfWaveformKind.NoiseJammer, emitter: EntityHandle.Create(31, 1));
        RfRadarMode[] modes = [RfRadarMode.Stt, RfRadarMode.Stt];
        Xoroshiro128Plus rngJam = SeededRng(141);
        bool detectedJam = SarhSeekerKernel.EvaluateSarhSeeker([emission, rearJammer], modes, [target], new ClearTerrain(), spec, default,
            mslPos, mslVel, mslBody, 0.0, Dt, byPass, ReadOnlySpan<ChaffCloudDescriptor>.Empty, default, ref rngJam,
            out SarhSeekerState jamState, out _, out SarhSeekerDiagnostics diagJam);
        Assert.True(diagJam.IlluminationValid);
        Assert.False(diagJam.RearReferenceValid);
        Assert.False(detectedJam);
        Assert.NotEqual(SarhSeekerPhase.Locked, jamState.Phase);

        // Terrain masking the jammer->missile ray restores the rear reference despite the jammer.
        Xoroshiro128Plus rngMasked = SeededRng(142);
        bool detectedMasked = SarhSeekerKernel.EvaluateSarhSeeker([emission, rearJammer], modes, [target],
            new LegSelectiveTerrain(jammerPos, 25.0), spec, default,
            mslPos, mslVel, mslBody, 0.0, Dt, byPass, ReadOnlySpan<ChaffCloudDescriptor>.Empty, default, ref rngMasked,
            out _, out _, out SarhSeekerDiagnostics diagMasked);
        Assert.True(detectedMasked);
        Assert.True(diagMasked.RearReferenceValid);
        Assert.Equal(diagClear.RearReferencePowerW, diagMasked.RearReferencePowerW, 15);
    }

    [Fact]
    public void KernelLockCoastsThenDropsAndClearsGuidanceEstimate()
    {
        SarhSeekerSpec spec = MakeSpec(coastDurationS: 0.25, dropThresholdS: 1.0);
        var terrain = new ClearTerrain();
        var targetPos = new Vec3d(3000.0, 0.0, 5000.0);
        var targetVel = new Vec3d(-160.0, 0.0, 0.0);
        var txPos = new Vec3d(0.0, 0.0, 5000.0);
        var txVel = new Vec3d(220.0, 0.0, 0.0);
        var mslPos = new Vec3d(20.0, 500.0, 5000.0);
        Vec3d u2 = Unit(Sub(targetPos, mslPos));
        var mslVel = new Vec3d(u2.X * 520.0, u2.Y * 520.0, 0.0);
        Quatd mslBody = QuatZ(Math.Atan2(u2.Y, u2.X));
        RfEmission emission = MakeEmission(txPos, txVel, Unit(Sub(targetPos, txPos)));
        RfTargetDescriptor target = MakeTarget(targetPos, targetVel, QuatZ(Pi));
        FrontEndConfig byPass = SarhSeekerKernel.DefaultFrontEndConfig with { BypassCfarThreshold = true };

        Xoroshiro128Plus rng = SeededRng(100);
        Assert.True(SarhSeekerKernel.EvaluateSarhSeeker([emission], [RfRadarMode.Stt], [target], terrain, spec, default,
            mslPos, mslVel, mslBody, 0.0, Dt, byPass, ReadOnlySpan<ChaffCloudDescriptor>.Empty, default, ref rng, out SarhSeekerState locked, out OrdnanceTrackEstimate lockEst, out _));
        Assert.True(lockEst.Valid);
        Assert.True(locked.Locked);

        // No illumination next tick: coast, estimate still extrapolates.
        Xoroshiro128Plus rng2 = SeededRng(101);
        bool detected = SarhSeekerKernel.EvaluateSarhSeeker(ReadOnlySpan<RfEmission>.Empty, ReadOnlySpan<RfRadarMode>.Empty, ReadOnlySpan<RfTargetDescriptor>.Empty,
            terrain, spec, locked, mslPos, mslVel, mslBody, 0.10, Dt, byPass, ReadOnlySpan<ChaffCloudDescriptor>.Empty, default, ref rng2,
            out SarhSeekerState coasting, out OrdnanceTrackEstimate coastEst, out SarhSeekerDiagnostics diagCoast);
        Assert.False(detected);
        Assert.False(diagCoast.IlluminationValid);
        Assert.Equal(SarhSeekerPhase.Coasting, coasting.Phase);
        Assert.True(coasting.Coasting);
        Assert.False(coasting.Locked);
        Assert.True(coastEst.Valid);
        Assert.True(Length(coastEst.PositionM) > 0.0);

        // Coast expiry: Lost and guidance estimate invalid.
        Xoroshiro128Plus rng3 = SeededRng(102);
        _ = SarhSeekerKernel.EvaluateSarhSeeker(ReadOnlySpan<RfEmission>.Empty, ReadOnlySpan<RfRadarMode>.Empty, ReadOnlySpan<RfTargetDescriptor>.Empty,
            terrain, spec, coasting, mslPos, mslVel, mslBody, 0.25, Dt, byPass, ReadOnlySpan<ChaffCloudDescriptor>.Empty, default, ref rng3,
            out SarhSeekerState lost, out OrdnanceTrackEstimate lostEst, out _);
        Assert.Equal(SarhSeekerPhase.Lost, lost.Phase);
        Assert.True(lost.Lost);
        Assert.False(lostEst.Valid);

        // Drop threshold clears the latch/filter and returns to Searching.
        Xoroshiro128Plus rng4 = SeededRng(103);
        _ = SarhSeekerKernel.EvaluateSarhSeeker(ReadOnlySpan<RfEmission>.Empty, ReadOnlySpan<RfRadarMode>.Empty, ReadOnlySpan<RfTargetDescriptor>.Empty,
            terrain, spec, lost, mslPos, mslVel, mslBody, 1.0, Dt, byPass, ReadOnlySpan<ChaffCloudDescriptor>.Empty, default, ref rng4,
            out SarhSeekerState dropped, out OrdnanceTrackEstimate droppedEst, out _);
        Assert.Equal(SarhSeekerPhase.Searching, dropped.Phase);
        Assert.Equal(default, dropped.Illuminator);
        Assert.False(droppedEst.Valid);

        // A real non-bypassed detection uses Swerling Pd and finite CRLB noise.
        Xoroshiro128Plus rng5 = SeededRng(104);
        _ = SarhSeekerKernel.EvaluateSarhSeeker([emission], [RfRadarMode.Stt], [target], terrain, spec, default,
            mslPos, mslVel, mslBody, 0.0, Dt, SarhSeekerKernel.DefaultFrontEndConfig, ReadOnlySpan<ChaffCloudDescriptor>.Empty, default, ref rng5,
            out _, out _, out SarhSeekerDiagnostics diagReal);
        Assert.InRange(diagReal.Pd, 0.0, 1.0);
        Assert.True(diagReal.SnrLin > 0.0);
        Assert.True(diagReal.SinrLin > 0.0);
        Assert.True(diagReal.AngleSigmaRad >= FrontEndReceiver.MinAngleSigmaRad);
        Assert.True(diagReal.DopplerSigmaHz >= FrontEndReceiver.MinDopplerSigmaHz);
    }

    [Fact]
    public void KernelUsesUnifiedChaffExtinctionExcludesOwnCloudAndConsumesInCellInterference()
    {
        SarhSeekerSpec spec = MakeSpec();
        var terrain = new ClearTerrain();
        var targetPos = new Vec3d(3000.0, 0.0, 5000.0);
        var targetVel = new Vec3d(-160.0, 0.0, 0.0);
        var txPos = new Vec3d(0.0, 0.0, 5000.0);
        var txVel = new Vec3d(220.0, 0.0, 0.0);
        var mslPos = new Vec3d(20.0, 500.0, 5000.0);
        Vec3d u2 = Unit(Sub(targetPos, mslPos));
        var mslVel = new Vec3d(u2.X * 520.0, u2.Y * 520.0, 0.0);
        Quatd mslBody = QuatZ(Math.Atan2(u2.Y, u2.X));
        RfEmission emission = MakeEmission(txPos, txVel, Unit(Sub(targetPos, txPos)));
        EntityHandle targetHandle = EntityHandle.Create(2, 1);
        RfTargetDescriptor target = MakeTarget(targetPos, targetVel, QuatZ(Pi), handle: targetHandle);
        FrontEndConfig fe = SarhSeekerKernel.DefaultFrontEndConfig with { BypassCfarThreshold = true };
        const double frequency = 10.0e9;

        ChaffCloudDescriptor otherCloud = new()
        {
            Cloud = EntityHandle.Create(9, 1),
            PositionM = new Vec3d(1500.0, 0.0, 5000.0),
            VelocityMps = new Vec3d(-160.0, 0.0, 0.0),
            RadiusM = 20.0,
            EffectiveRcsM2 = 30.0,
            ExtinctionCoeffPerM = 0.5,
            DesignFrequencyHz = frequency,
            ResonanceHalfWidthHz = 2.0e9,
            DopplerSpreadMps = 3.0,
        };
        ChaffCloudDescriptor ownCloud = otherCloud with { Cloud = targetHandle };

        // A cloud with the target's own handle is excluded from BOTH legs, so a
        // resolved chaff target is not attenuated by its own cloud.
        Xoroshiro128Plus rngOwn = SeededRng(201);
        bool ownDetected = SarhSeekerKernel.EvaluateSarhSeeker(
            [emission], [RfRadarMode.Stt], [target], terrain, spec, default,
            mslPos, mslVel, mslBody, 0.0, Dt, fe, [ownCloud], default, ref rngOwn,
            out _, out _, out SarhSeekerDiagnostics diagOwn);
        Assert.True(ownDetected);
        Assert.Equal(1.0, diagOwn.Leg1ChaffLossLin, 12);
        Assert.Equal(1.0, diagOwn.Leg2ChaffLossLin, 12);

        // Another cloud on Leg 1 attenuates Leg 1 by exactly the unified kernel's
        // chord/resonance factor; it is off Leg 2 because the missile has +Y offset.
        ChaffCloudDescriptor[] clouds = [otherCloud];
        double expectedLeg1 = ChaffObscuration.ComputeChaffPathAttenuationLin(
            txPos, targetPos, frequency, clouds, ChaffObscuration.DefaultMaxOpticalDepth, targetHandle);
        double expectedLeg2 = ChaffObscuration.ComputeChaffPathAttenuationLin(
            targetPos, mslPos, frequency, clouds, ChaffObscuration.DefaultMaxOpticalDepth, targetHandle);
        Assert.True(expectedLeg1 > 1.0e3);
        Assert.Equal(1.0, expectedLeg2, 12);
        Xoroshiro128Plus rngCloud = SeededRng(202);
        bool cloudDetected = SarhSeekerKernel.EvaluateSarhSeeker(
            [emission], [RfRadarMode.Stt], [target], terrain, spec, default,
            mslPos, mslVel, mslBody, 0.0, Dt, fe, clouds, default, ref rngCloud,
            out _, out _, out SarhSeekerDiagnostics diagCloud);
        Assert.False(cloudDetected);
        Assert.Equal(expectedLeg1, diagCloud.Leg1ChaffLossLin, 9);
        Assert.Equal(expectedLeg2, diagCloud.Leg2ChaffLossLin, 12);
        Assert.True(diagCloud.CulledPower);

        // Per-target InCellChaffRcsM2 from unified partitioning enters the SINR
        // denominator as bistatic interference while thermal SNR is unchanged.
        FrontEndConfig realFe = SarhSeekerKernel.DefaultFrontEndConfig;
        RfTargetDescriptor cleanTarget = target with { InCellChaffRcsM2 = 0.0 };
        RfTargetDescriptor maskedTarget = target with { InCellChaffRcsM2 = 1.0e6 };
        Xoroshiro128Plus rngClean = SeededRng(203);
        _ = SarhSeekerKernel.EvaluateSarhSeeker(
            [emission], [RfRadarMode.Stt], [cleanTarget], terrain, spec, default,
            mslPos, mslVel, mslBody, 0.0, Dt, realFe, ReadOnlySpan<ChaffCloudDescriptor>.Empty, default, ref rngClean,
            out _, out _, out SarhSeekerDiagnostics diagClean);
        Xoroshiro128Plus rngMasked = SeededRng(203);
        _ = SarhSeekerKernel.EvaluateSarhSeeker(
            [emission], [RfRadarMode.Stt], [maskedTarget], terrain, spec, default,
            mslPos, mslVel, mslBody, 0.0, Dt, realFe, ReadOnlySpan<ChaffCloudDescriptor>.Empty, default, ref rngMasked,
            out _, out _, out SarhSeekerDiagnostics diagMasked);
        Assert.Equal(diagClean.SnrLin, diagMasked.SnrLin, 9);
        Assert.True(diagMasked.SinrLin < diagClean.SinrLin * 1e-3,
            $"Expected in-cell chaff to collapse SINR: clean={diagClean.SinrLin:E3}, masked={diagMasked.SinrLin:E3}.");
        Assert.True(diagMasked.Pd <= diagClean.Pd);
        Assert.True(diagClean.Pd > 0.5);

        // Argument guards on invalid per-target chaff RCS.
        RfTargetDescriptor invalidTarget = target with { InCellChaffRcsM2 = -1.0 };
        Xoroshiro128Plus rngBad = SeededRng(204);
        Assert.Throws<ArgumentOutOfRangeException>(() => SarhSeekerKernel.EvaluateSarhSeeker(
            [emission], [RfRadarMode.Stt], [invalidTarget], terrain, spec, default,
            mslPos, mslVel, mslBody, 0.0, Dt, fe, ReadOnlySpan<ChaffCloudDescriptor>.Empty, default, ref rngBad,
            out _, out _, out _));
    }

    private static void SpawnChaffCloud(SimWorld world, SimDefSet assets, Vec3d positionM, EntityHandle target)
    {
        world.SpawnBallistic(
            assets,
            "chaff.simdef",
            "air.simdef",
            new BallisticState(positionM, default, 0.1, true, 1.0),
            owner: target,
            faction: 2);
    }

    private sealed class SarhWorldRun
    {
        public bool TargetDestroyed;
        public bool MissileAliveAtEnd;
        public bool SeekerEverLocked;
        public bool SeekerEverLost;
        public bool SeekerEverCoasted;
        public int LockedSteps;
        public int CoastingSteps;
        public int LostSteps;
        public int SearchingSteps;
        public int FirstLockStep = -1;
        public int FirstLostStep = -1;
        public bool SeekerEndedLost;
        public bool LauncherFirmAtEnd;
        public int Steps;
        public double MinMissDistanceM = double.PositiveInfinity;
        public SarhSeekerState FinalSeekerState;
        public SarhSeekerState FirstLostState;
        public SarhSeekerDiagnostics FirstLostDiagnostics;
        public SarhSeekerDiagnostics LastDiagnostics;
        public double MaxSnrWhileLocked;
        public double MinSnrWhileLocked = double.PositiveInfinity;
        public double MinSinrWhileLocked = double.PositiveInfinity;
        public SubsystemKills TargetKills;
    }

    private static SarhWorldRun RunSarhScenario(SimWorld world, SimDefSet assets, EntityHandle shooter, EntityHandle target, EntityHandle missile, int maxSteps, string chaffLeg)
    {
        var run = new SarhWorldRun();
        Span<TrackSlot> tracks = stackalloc TrackSlot[SimWorld.MaxTracksPerSlot];
        bool spawning = true;
        for (int step = 0; step < maxSteps; step++)
        {
            if (spawning && world.Entities.IsAlive(missile) && world.TryGetOrdnanceSeekerState(missile, out SarhSeekerState pre) && pre.Lost)
            {
                spawning = false;
            }

            if (spawning && run.SeekerEverLocked && world.Entities.IsAlive(missile) && world.TryGetAirframeState(target, out FlightState tState, out _) &&
                world.TryGetOrdnanceState(missile, out OrdnanceState mState, out _))
            {
                if (chaffLeg == "leg1" && step % 12 == 0)
                {
                    // Clouds sit on the illuminator -> target segment, off the
                    // missile -> target leg because the missile is offset in +Y.
                    if (world.TryGetAirframeState(shooter, out FlightState sState, out _))
                    {
                        double[] fractions = [0.15, 0.35, 0.55, 0.72];
                        for (int f = 0; f < fractions.Length; f++)
                        {
                            double frac = fractions[f];
                            var cloudPos = new Vec3d(
                                sState.PositionM.X + (frac * (tState.PositionM.X - sState.PositionM.X)),
                                sState.PositionM.Y + (frac * (tState.PositionM.Y - sState.PositionM.Y)),
                                sState.PositionM.Z + (frac * (tState.PositionM.Z - sState.PositionM.Z)));
                            SpawnChaffCloud(world, assets, cloudPos, target);
                        }
                    }
                }
                else if (chaffLeg == "leg2" && step % 6 == 0 && mState.PositionM.Y > 120.0)
                {
                    // A forward screen on the missile -> target LOS, well away
                    // from the illuminator -> target leg (which lies at y ~= 0).
                    const double frac = 0.25;
                    var cloudPos = new Vec3d(
                        mState.PositionM.X + (frac * (tState.PositionM.X - mState.PositionM.X)),
                        mState.PositionM.Y + (frac * (tState.PositionM.Y - mState.PositionM.Y)),
                        mState.PositionM.Z + (frac * (tState.PositionM.Z - mState.PositionM.Z)));
                    SpawnChaffCloud(world, assets, cloudPos, target);
                }
                else if (chaffLeg == "offaxis" && step % 12 == 0)
                {
                    // Non-obscuring resolved chaff: 800 m abeam of the target,
                    // clear of both the illuminator->target (y~0) and
                    // missile->target (y in [0,500]) legs.
                    var cloudPos = new Vec3d(tState.PositionM.X, tState.PositionM.Y - 800.0, tState.PositionM.Z);
                    SpawnChaffCloud(world, assets, cloudPos, target);
                }
            }

            SimWorld.AdvanceSteps(ref world, default, 1, Dt);
            run.Steps = step + 1;
            if (world.Entities.IsAlive(missile) && world.TryGetAirframeState(target, out tState, out _) &&
                world.TryGetOrdnanceState(missile, out mState, out _))
            {
                double dist = Length(Sub(mState.PositionM, tState.PositionM));
                if (dist < run.MinMissDistanceM)
                {
                    run.MinMissDistanceM = dist;
                }
            }

            if (world.TryGetOrdnanceSeekerState(missile, out SarhSeekerState ss))
            {
                run.FinalSeekerState = ss;
                run.LastDiagnostics = world.GetSarhSeekerDiagnosticsForTest(missile);
                if (ss.Locked)
                {
                    run.SeekerEverLocked = true;
                    run.LockedSteps++;
                    if (ss.LastSnrLin > run.MaxSnrWhileLocked)
                    {
                        run.MaxSnrWhileLocked = ss.LastSnrLin;
                    }

                    if (ss.LastSnrLin < run.MinSnrWhileLocked)
                    {
                        run.MinSnrWhileLocked = ss.LastSnrLin;
                    }

                    if (ss.LastSinrLin < run.MinSinrWhileLocked)
                    {
                        run.MinSinrWhileLocked = ss.LastSinrLin;
                    }

                    if (run.FirstLockStep < 0)
                    {
                        run.FirstLockStep = step + 1;
                    }
                }

                if (ss.Lost)
                {
                    run.SeekerEverLost = true;
                    run.LostSteps++;
                    if (run.FirstLostStep < 0)
                    {
                        run.FirstLostStep = step + 1;
                        run.FirstLostState = ss;
                        run.FirstLostDiagnostics = world.GetSarhSeekerDiagnosticsForTest(missile);
                    }
                }

                if (ss.Coasting)
                {
                    run.SeekerEverCoasted = true;
                    run.CoastingSteps++;
                }

                if (ss.Searching)
                {
                    run.SearchingSteps++;
                }
            }

            if (world.Entities.IsAlive(target))
            {
                world.TryGetAirframeState(target, out _, out SubsystemKills kills);
                if ((kills & SubsystemKills.AirframeDestroyed) != 0)
                {
                    run.TargetDestroyed = true;
                    run.TargetKills = kills;
                    break;
                }
            }
            else
            {
                run.TargetDestroyed = true;
                run.TargetKills = SubsystemKills.AirframeDestroyed;
                break;
            }
        }

        run.MissileAliveAtEnd = world.Entities.IsAlive(missile);
        run.SeekerEndedLost = run.FinalSeekerState.Lost;
        if (world.TryGetAirframeState(target, out _, out SubsystemKills finalKills))
        {
            run.TargetKills = finalKills;
            run.TargetDestroyed |= (finalKills & SubsystemKills.AirframeDestroyed) != 0;
        }

        if (world.Entities.IsAlive(shooter))
        {
            int count = world.GetActiveRadarTracks(shooter, tracks);
            for (int t = 0; t < count; t++)
            {
                if (tracks[t].State == TrackLifecycleState.Firm && tracks[t].LastTargetHint == target)
                {
                    run.LauncherFirmAtEnd = true;
                    break;
                }
            }
        }

        return run;
    }

    [Fact]
    public void OwnShipSensorErrorSuppressesSarhSeekerLockVersusNoErrorControl()
    {
        (SimWorld control, _, _, _, EntityHandle controlMissile, _) = CreateSarhWorld(606UL);
        (SimWorld errorWorld, _, _, _, EntityHandle errorMissile, _) = CreateSarhWorld(606UL);
        errorWorld.SetOwnShipSensorError(errorMissile, new Vec3d(500000.0, 0, 0), default, default);
        for (int i = 0; i < 90; i++)
        {
            SimWorld.AdvanceSteps(ref control, default, 1, Dt);
            SimWorld.AdvanceSteps(ref errorWorld, default, 1, Dt);
        }

        Assert.True(control.TryGetOrdnanceSeekerState(controlMissile, out SarhSeekerState controlState));
        Assert.True(controlState.Locked || controlState.Coasting, $"No-error SARH control should track by 90 ticks, got {controlState}.");
        Assert.True(errorWorld.TryGetOrdnanceSeekerState(errorMissile, out SarhSeekerState errorState));
        Assert.False(errorState.Locked || errorState.Coasting, $"500 km own-ship sensor error must prevent SARH lock, got {errorState}.");
    }

    private static (SimWorld World, SimDefSet Assets, EntityHandle Shooter, EntityHandle Target, EntityHandle Missile, uint TrackId) CreateSarhWorld(
        ulong seed,
        bool launch = true,
        bool requireContinuousIllumination = true,
        double handoffRangeM = 1500.0,
        bool bindFirmTrackId = false,
        bool midcourseDatalink = false)
    {
        SimDefSet assets = LoadSarhCombatAssets(requireContinuousIllumination, handoffRangeM, midcourseDatalink);
        SimWorld world = SimWorld.CreateMultiBody(Dt, seed, 512, 8192, assets.ConfigSetHash);
        var shooterInit = new FlightState(new Vec3d(0, 0, 5000), new Vec3d(220, 0, 0), new Quatd(0, 0, 0, 1), default);
        var targetInit = new FlightState(new Vec3d(3000, 0, 5000), new Vec3d(-160, 0, 0), new Quatd(0, 0, 1, 0), default);
        EntityHandle shooter = world.SpawnAirframe(assets, "shooter.simdef", "air.simdef", null, in shooterInit, faction: 1);
        EntityHandle target = world.SpawnAirframe(assets, "target.simdef", "air.simdef", null, in targetInit, faction: 2);
        world.SetAirframeInput(shooter, new PlayerInput { ThrottleLin = 0.7 });
        world.SetAirframeInput(target, new PlayerInput { ThrottleLin = 0.7 });
        world.SetRadarCommand(shooter, new RadarCommand { PowerOn = true, Mode = RfRadarMode.Stt });

        uint firmTrackId = 0;
        Span<TrackSlot> tracks = stackalloc TrackSlot[SimWorld.MaxTracksPerSlot];
        for (int i = 0; i < 180 && firmTrackId == 0; i++)
        {
            SimWorld.AdvanceSteps(ref world, default, 1, Dt);
            int n = world.GetActiveRadarTracks(shooter, tracks);
            for (int t = 0; t < n; t++)
            {
                if (tracks[t].State == TrackLifecycleState.Firm && tracks[t].LastTargetHint == target)
                {
                    firmTrackId = tracks[t].TrackId;
                    break;
                }
            }
        }

        Assert.NotEqual(0u, firmTrackId);
        world.SetRadarCommand(shooter, new RadarCommand
        {
            PowerOn = true,
            Mode = RfRadarMode.Stt,
            DesignatedTrackId = firmTrackId,
            DesignatedTargetHint = target,
        });

        EntityHandle missile = default;
        if (launch)
        {
            Assert.True(world.TryGetAirframeState(shooter, out FlightState sNow, out _));
            Assert.True(world.TryGetAirframeState(target, out FlightState tNow, out _));
            var mslInitPos = new Vec3d(sNow.PositionM.X + 20.0, sNow.PositionM.Y + 500.0, sNow.PositionM.Z);
            Vec3d toTarget = Sub(tNow.PositionM, mslInitPos);
            Vec3d dir = Unit(toTarget);
            double yaw = Math.Atan2(dir.Y, dir.X);
            const double missileSpeedMps = 330.0;
            var mslInit = new OrdnanceState(
                mslInitPos,
                new Vec3d(dir.X * missileSpeedMps, dir.Y * missileSpeedMps, dir.Z * missileSpeedMps),
                QuatZ(yaw),
                default,
                0.0);
            var wh = new WarheadParameters(0.2, 22.0, 0.7, 5.0, 100.0, 2.0);
            missile = world.SpawnOrdnance(assets, "sarh-ord.simdef", "air.simdef", in mslInit, owner: shooter, warhead: in wh, hasWarhead: true, faction: 1);
            // Pure SARH binding is an illuminator hint only (track id 0 allowed).
            // Non-continuous SARH may bind the launcher's firm track for midcourse.
            world.BindOrdnanceToLauncherTrack(missile, shooter, bindFirmTrackId ? firmTrackId : 0u);
        }

        return (world, assets, shooter, target, missile, firmTrackId);
    }

    [Fact]
    public void ClosedLoopSarhMissileInterceptsNonManeuveringTarget()
    {
        (SimWorld world, SimDefSet assets, EntityHandle shooter, EntityHandle target, EntityHandle missile, _) = CreateSarhWorld(303UL);
        _ = assets;
        _ = shooter;
        SarhWorldRun run = RunSarhScenario(world, assets, shooter, target, missile, 1600, chaffLeg: string.Empty);
        Assert.True(run.SeekerEverLocked, $"Seeker never locked; final state {run.FinalSeekerState}, min miss {run.MinMissDistanceM:F1} m.");
        Assert.True(run.TargetDestroyed, $"Expected SARH missile to destroy target; steps={run.Steps}, minMiss={run.MinMissDistanceM:F1} m, firstLock={run.FirstLockStep}, firstLost={run.FirstLostStep}, locked={run.LockedSteps}, coasting={run.CoastingSteps}, lost={run.LostSteps}, searching={run.SearchingSteps}, snrLocked=[{run.MinSnrWhileLocked:F1},{run.MaxSnrWhileLocked:F1}], sinrMin={run.MinSinrWhileLocked:F1}, firstLostDiag={run.FirstLostDiagnostics}, lastDiag={run.LastDiagnostics}, firstLostState={run.FirstLostState}.");
        Assert.True((run.TargetKills & SubsystemKills.AirframeDestroyed) != 0);
    }

    [Fact]
    public void ClosedLoopSarhLeg1ChaffOnlyBreaksSeekerLockAndMisses()
    {
        (SimWorld world, SimDefSet assets, EntityHandle shooter, EntityHandle target, EntityHandle missile, _) = CreateSarhWorld(404UL);
        SarhWorldRun run = RunSarhScenario(world, assets, shooter, target, missile, 1000, chaffLeg: "leg1");
        Assert.True(run.SeekerEverLocked, "Expected SARH seeker to acquire before Leg-1 chaff screen.");
        Assert.False(run.TargetDestroyed, $"Leg-1-only chaff should break SARH lock and miss; steps={run.Steps}, minMiss={run.MinMissDistanceM:F1} m, final={run.FinalSeekerState}.");
        Assert.True(run.SeekerEverLost, $"Expected seeker to reach Lost after Leg-1 chaff; final={run.FinalSeekerState}");
        Assert.True(run.FirstLostDiagnostics.Leg1ChaffLossLin > 1.0,
            $"Expected the Leg-1-only screen to attenuate illuminator->target; diag={run.FirstLostDiagnostics}.");
        Assert.Equal(1.0, run.FirstLostDiagnostics.Leg2ChaffLossLin, 12);
    }

    [Fact]
    public void ClosedLoopSarhLeg2ChaffOnlyBreaksSeekerLockAndMissesWhileLauncherKeepsFirmTrack()
    {
        (SimWorld world, SimDefSet assets, EntityHandle shooter, EntityHandle target, EntityHandle missile, _) = CreateSarhWorld(505UL);
        SarhWorldRun run = RunSarhScenario(world, assets, shooter, target, missile, 1000, chaffLeg: "leg2");
        Assert.True(run.SeekerEverLocked, "Expected SARH seeker to acquire before Leg-2 chaff screen.");
        Assert.False(run.TargetDestroyed, $"Leg-2-only chaff should break SARH lock and miss even with clear illuminator->target LOS; steps={run.Steps}, minMiss={run.MinMissDistanceM:F1} m, final={run.FinalSeekerState}.");
        Assert.True(run.SeekerEverLost, $"Expected seeker to reach Lost after Leg-2 chaff; final={run.FinalSeekerState}");
        Assert.True(run.LauncherFirmAtEnd, "Launcher radar should retain a firm monostatic target track while Leg-2-only chaff screens the missile seeker.");
        Assert.Equal(1.0, run.FirstLostDiagnostics.Leg1ChaffLossLin, 12);
        Assert.True(run.FirstLostDiagnostics.Leg2ChaffLossLin > 1.0,
            $"Expected the Leg-2-only screen to attenuate target->missile; diag={run.FirstLostDiagnostics}.");
    }

    [Fact]
    public void ClosedLoopSarhOffAxisResolvedChaffDoesNotBreakLockOrPreventIntercept()
    {
        (SimWorld world, SimDefSet assets, EntityHandle shooter, EntityHandle target, EntityHandle missile, _) = CreateSarhWorld(303UL);
        SarhWorldRun run = RunSarhScenario(world, assets, shooter, target, missile, 1600, chaffLeg: "offaxis");
        Assert.True(run.SeekerEverLocked, "Expected SARH seeker to acquire before off-axis chaff.");
        Assert.False(run.SeekerEverLost,
            $"Off-axis chaff clear of both legs must not break lock; steps={run.Steps}, lost={run.FirstLostStep}, diag={run.FirstLostDiagnostics}.");
        Assert.True(run.TargetDestroyed,
            $"Expected intercept to succeed with non-obscuring off-axis chaff; steps={run.Steps}, minMiss={run.MinMissDistanceM:F1} m, state={run.FinalSeekerState}.");
    }

    [Fact]
    public void MidcourseDatalinkIsOptInAndOnlyActiveWhenExplicitlyConfigured()
    {
        // Capability absent: handoff_range_m is inert and a datalink-less missile
        // never reads the bound launcher track, even while still far away.
        (SimWorld noDl, SimDefSet noDlAssets, EntityHandle noDlShooter, _, EntityHandle noDlMissile, uint noDlTrack) = CreateSarhWorld(
            909UL, requireContinuousIllumination: false, handoffRangeM: 1500.0,
            bindFirmTrackId: true, midcourseDatalink: false);
        _ = noDlShooter;
        _ = noDlTrack;
        SarhSeekerState noDlSeeker = default;
        for (int i = 0; i < 20 && !noDlSeeker.Locked; i++)
        {
            SimWorld.AdvanceSteps(ref noDl, default, 1, Dt);
            _ = noDl.TryGetOrdnanceSeekerState(noDlMissile, out noDlSeeker);
        }

        Assert.True(noDlSeeker.Locked);
        Assert.False(noDlAssets.Ordnances["sarh-ord.simdef"].SarhSeeker!.MidcourseDatalinkEnabled);
        // Tick increments in FlushLifecycleAndLog after the sensor barrier, so
        // the estimate written during the last tick is stamped at (Tick - 1) * Dt.
        double noDlTime = (noDl.Tick - 1) * Dt;
        Assert.True(noDl.TryGetOrdnanceState(noDlMissile, out OrdnanceState noDlMsl, out _));
        OrdnanceTrackEstimate noDlGuidance = noDl.GetOrdnanceTrackForTest(noDlMissile);
        Vec3d noDlPos = noDlMsl.PositionM;
        Vec3d noDlVel = noDlMsl.VelocityMps;
        OrdnanceTrackEstimate noDlExpected = SarhSeekerKernel.BuildEstimate(
            in noDlSeeker, in noDlPos, in noDlVel, noDlTime);
        Assert.True(noDlGuidance.Valid);
        Assert.Equal(noDlExpected.PositionM.X, noDlGuidance.PositionM.X, 9);
        Assert.Equal(noDlExpected.PositionM.Y, noDlGuidance.PositionM.Y, 9);
        Assert.Equal(noDlExpected.VelocityMps.X, noDlGuidance.VelocityMps.X, 9);
        Assert.Equal(noDlExpected.VelocityMps.Y, noDlGuidance.VelocityMps.Y, 9);

        // Capability present and a nonzero firm track bound: while outside
        // HandoffRangeM the guidance estimate is the launcher track estimate.
        (SimWorld dl, SimDefSet dlAssets, EntityHandle dlShooter, _, EntityHandle dlMissile, uint dlTrack) = CreateSarhWorld(
            910UL, requireContinuousIllumination: false, handoffRangeM: 1500.0,
            bindFirmTrackId: true, midcourseDatalink: true);
        SarhSeekerState dlSeeker = default;
        for (int i = 0; i < 20; i++)
        {
            SimWorld.AdvanceSteps(ref dl, default, 1, Dt);
            _ = dl.TryGetOrdnanceSeekerState(dlMissile, out dlSeeker);
            if (dlSeeker.Locked)
            {
                break;
            }
        }

        Assert.True(dlSeeker.Locked);
        Assert.True(dlAssets.Ordnances["sarh-ord.simdef"].SarhSeeker!.MidcourseDatalinkEnabled);
        double dlTime = (dl.Tick - 1) * Dt;
        Assert.True(dl.TryGetOrdnanceState(dlMissile, out OrdnanceState dlMsl, out _));
        Assert.True(dl.TryGetRadarTrackEstimate(dlShooter, dlTrack, dlTime, out OrdnanceTrackEstimate launcherBefore));
        double rangeBefore = Length(Sub(launcherBefore.PositionM, dlMsl.PositionM));
        Assert.True(rangeBefore > 1500.0, $"Expected launch range beyond handoff, got {rangeBefore:F1} m.");
        OrdnanceTrackEstimate dlGuidanceBefore = dl.GetOrdnanceTrackForTest(dlMissile);
        Assert.True(dlGuidanceBefore.Valid);
        Assert.Equal(launcherBefore.PositionM.X, dlGuidanceBefore.PositionM.X, 9);
        Assert.Equal(launcherBefore.PositionM.Y, dlGuidanceBefore.PositionM.Y, 9);
        Assert.Equal(launcherBefore.VelocityMps.X, dlGuidanceBefore.VelocityMps.X, 9);
        Assert.Equal(launcherBefore.VelocityMps.Y, dlGuidanceBefore.VelocityMps.Y, 9);

        // Once inside handoff range the powered seeker estimate takes over.
        bool sawOwnEstimate = false;
        for (int i = 0; i < 400; i++)
        {
            SimWorld.AdvanceSteps(ref dl, default, 1, Dt);
            if (!dl.TryGetOrdnanceSeekerState(dlMissile, out dlSeeker) || !dlSeeker.Locked ||
                !dl.TryGetOrdnanceState(dlMissile, out dlMsl, out _))
            {
                continue;
            }

            double time = (dl.Tick - 1) * Dt;
            if (!dl.TryGetRadarTrackEstimate(dlShooter, dlTrack, time, out OrdnanceTrackEstimate launcherNow))
            {
                continue;
            }

            if (Length(Sub(launcherNow.PositionM, dlMsl.PositionM)) <= 1500.0)
            {
                Vec3d ownPos = dlMsl.PositionM;
                Vec3d ownVel = dlMsl.VelocityMps;
                OrdnanceTrackEstimate ownExpected = SarhSeekerKernel.BuildEstimate(
                    in dlSeeker, in ownPos, in ownVel, time);
                OrdnanceTrackEstimate guidance = dl.GetOrdnanceTrackForTest(dlMissile);
                Assert.True(guidance.Valid);
                Assert.Equal(ownExpected.PositionM.X, guidance.PositionM.X, 9);
                Assert.Equal(ownExpected.PositionM.Y, guidance.PositionM.Y, 9);
                Assert.Equal(ownExpected.VelocityMps.X, guidance.VelocityMps.X, 9);
                Assert.Equal(ownExpected.VelocityMps.Y, guidance.VelocityMps.Y, 9);
                sawOwnEstimate = true;
                break;
            }
        }

        Assert.True(sawOwnEstimate, "Expected the non-continuous datalink missile to hand over to its own seeker estimate inside handoff range.");
    }

    [Fact]
    public void ClosedLoopSarhTargetDispensesChaffThroughWorldApiAndBreaksLock()
    {
        (SimWorld world, SimDefSet assets, EntityHandle shooter, EntityHandle target, EntityHandle missile, _) = CreateSarhWorld(808UL);
        _ = shooter;
        CausalEvent[] drained = new CausalEvent[8192];
        EntityHandle firstCloud = default;
        EntityHandle secondCloud = default;
        int dispensedAt = -1;
        int firstLostAt = -1;
        bool cloudMoved = false;
        bool targetDestroyed = false;
        double minMissM = double.PositiveInfinity;
        SarhSeekerDiagnostics firstLostDiagnostics = default;

        for (int step = 0; step < 800; step++)
        {
            // Release after lock, early enough that a correctly clipped (rather than full-diameter
            // overcounted) target-dispensed cloud screen still breaks guidance before impact.
            if (dispensedAt < 0 && step >= 30 && world.TryGetOrdnanceSeekerState(missile, out SarhSeekerState pre) && pre.Locked)
            {
                _ = world.Events.Drain(drained);
                int spawned = world.DispenseChaff(
                    assets, "chaff.simdef", "air.simdef", target, out firstCloud,
                    cloudCount: 2, releaseSpanS: 0.04, ejectionVelocityBodyMps: new Vec3d(0.0, 30.0, 0.0));
                Assert.Equal(2, spawned);
                dispensedAt = step;
                int eventCount = world.Events.Drain(drained);
                Assert.Equal(2, eventCount);
                int chaffEvents = 0;
                for (int e = 0; e < eventCount; e++)
                {
                    if (drained[e].Code == EventCode.ChaffDeployed)
                    {
                        chaffEvents++;
                        Assert.Equal(target, drained[e].Subject);
                        if (drained[e].Target != firstCloud)
                        {
                            secondCloud = drained[e].Target;
                        }
                    }
                }

                Assert.Equal(2, chaffEvents);
                Assert.True(world.Entities.IsAlive(firstCloud));
                Assert.True(secondCloud != default && world.Entities.IsAlive(secondCloud));
            }

            SimWorld.AdvanceSteps(ref world, default, 1, Dt);
            if (dispensedAt >= 0 && world.TryGetBallisticState(firstCloud, out BallisticState cloud) && cloud.FlightTimeS > 0.0)
            {
                cloudMoved = true;
            }

            if (world.Entities.IsAlive(missile) && world.Entities.IsAlive(target) &&
                world.TryGetOrdnanceState(missile, out OrdnanceState mState, out _) &&
                world.TryGetAirframeState(target, out FlightState tState, out _))
            {
                double miss = Length(Sub(mState.PositionM, tState.PositionM));
                if (miss < minMissM)
                {
                    minMissM = miss;
                }
            }

            if (dispensedAt >= 0 && firstLostAt < 0 && world.TryGetOrdnanceSeekerState(missile, out SarhSeekerState state) && state.Lost)
            {
                firstLostAt = step + 1;
                firstLostDiagnostics = world.GetSarhSeekerDiagnosticsForTest(missile);
            }

            if (world.Entities.IsAlive(target))
            {
                world.TryGetAirframeState(target, out _, out SubsystemKills kills);
                if ((kills & SubsystemKills.AirframeDestroyed) != 0)
                {
                    targetDestroyed = true;
                    break;
                }
            }
            else
            {
                targetDestroyed = true;
                break;
            }
        }

        Assert.True(dispensedAt >= 0, "Seeker never acquired before the target dispensed chaff.");
        Assert.True(cloudMoved, "Dispensed chaff cloud should advance in the world after the release tick.");
        Assert.False(targetDestroyed, $"Target-dispensed chaff released after lock should break SARH guidance; minMiss={minMissM:F1} m, dispensedAt={dispensedAt}, firstLostAt={firstLostAt}, lostDiag={firstLostDiagnostics}.");
        Assert.True(firstLostAt > dispensedAt, $"Expected seeker Lost after dispensed chaff; dispensedAt={dispensedAt}, lostAt={firstLostAt}.");
        Assert.True(Math.Max(firstLostDiagnostics.Leg1ChaffLossLin, firstLostDiagnostics.Leg2ChaffLossLin) > 1.0,
            $"Expected dispensed obscuring chaff on the passive leg budget; diag={firstLostDiagnostics}.");
    }

    [Fact]
    public void SarhWorldSnapshotScratchHashInvariantsAndZeroAllocation()
    {
        (SimWorld world, SimDefSet assets, EntityHandle shooter, EntityHandle target, EntityHandle missile, _) = CreateSarhWorld(606UL);
        _ = assets;
        _ = shooter;
        _ = target;
        Assert.Throws<InvalidOperationException>(() => world.SetOrdnanceActiveSeekerBasket(
            missile, new Vec3d(1000, 0, 5000), default, 5000.0, 0.3));
        // Advance into active lock/terminal guidance.
        for (int i = 0; i < 90; i++)
        {
            SimWorld.AdvanceSteps(ref world, default, 1, Dt);
        }

        Assert.True(world.TryGetOrdnanceSeekerState(missile, out SarhSeekerState liveState));
        Assert.True(liveState.Locked || liveState.Coasting, $"Expected seeker tracking at snapshot point, got {liveState}.");
        SimSnapshot snapshot = SimWorld.CaptureSnapshot(in world);
        Assert.Equal(16u, snapshot.Header.SchemaVersion);

        SimWorld scratch = SimWorld.CreateMultiBody(Dt, 0UL, 512, 8192, world.ConfigSetHash);
        SimWorld.CloneForScratch(in world, ref scratch);
        Span<byte> hashWorld = stackalloc byte[32];
        Span<byte> hashScratch = stackalloc byte[32];
        SimWorld.ComputeStateHash(in world, hashWorld);
        SimWorld.ComputeStateHash(in scratch, hashScratch);
        Assert.Equal(hashWorld.ToArray(), hashScratch.ToArray());
        Assert.True(scratch.TryGetOrdnanceSeekerState(missile, out SarhSeekerState cloned));
        Assert.Equal(liveState, cloned);

        SimWorld.AdvanceSteps(ref world, default, 25, Dt);
        SimWorld.AdvanceSteps(ref scratch, default, 25, Dt);
        SimWorld.ComputeStateHash(in world, hashWorld);
        SimWorld.ComputeStateHash(in scratch, hashScratch);
        Assert.Equal(hashWorld.ToArray(), hashScratch.ToArray());
        byte[] expectedResumedHash = hashWorld.ToArray();

        // Restore snapshot, advance the restored world the same 25 ticks, and
        // compare the resumed continuation state hash bit-exactly.
        Assert.True(SimWorld.TryRestoreSnapshot(in snapshot, ref scratch));
        Assert.True(scratch.TryGetOrdnanceSeekerState(missile, out SarhSeekerState restored));
        Assert.Equal(liveState, restored);
        SimWorld.AdvanceSteps(ref scratch, default, 25, Dt);
        SimWorld.ComputeStateHash(in scratch, hashScratch);
        Assert.Equal(expectedResumedHash, hashScratch.ToArray());

        // Warm then measure zero allocations per tick across live SARH seeker updates.
        (SimWorld allocWorld, _, _, _, EntityHandle allocMissile, _) = CreateSarhWorld(707UL);
        for (int i = 0; i < 30; i++)
        {
            SimWorld.AdvanceSteps(ref allocWorld, default, 1, Dt);
        }

        int gen0Before = GC.CollectionCount(0);
        long allocBefore = GC.GetAllocatedBytesForCurrentThread();
        for (int i = 0; i < 90 && allocWorld.Entities.IsAlive(allocMissile); i++)
        {
            SimWorld.AdvanceSteps(ref allocWorld, default, 1, Dt);
        }

        long allocBytes = GC.GetAllocatedBytesForCurrentThread() - allocBefore;
        int gen0Delta = GC.CollectionCount(0) - gen0Before;
        Assert.Equal(0L, allocBytes);
        Assert.Equal(0, gen0Delta);
    }

    [Fact]
    public void SeekerCcmConsumesCollocatedDrfmObservablesAndAppliesAngleTrackerGates()
    {
        var terrain = new ClearTerrain();
        var targetPos = new Vec3d(3000.0, 0.0, 5000.0);
        var targetVel = new Vec3d(-160.0, 0.0, 0.0);
        var txPos = new Vec3d(0.0, 0.0, 5000.0);
        var txVel = new Vec3d(220.0, 0.0, 0.0);
        var mslPos = new Vec3d(20.0, 500.0, 5000.0);
        Vec3d los = Sub(targetPos, mslPos);
        Vec3d u2 = Unit(los);
        var mslVel = new Vec3d(520.0, 0.0, 0.0);
        Quatd mslBody = QuatZ(0.0);
        Vec3d u1 = Unit(Sub(targetPos, txPos));
        RfEmission emission = MakeEmission(txPos, txVel, u1, targetPos);
        RfTargetDescriptor target = MakeTarget(targetPos, targetVel, QuatZ(Pi), handle: EntityHandle.Create(2, 1));
        FrontEndConfig fe = SarhSeekerKernel.DefaultFrontEndConfig with { BypassCfarThreshold = true };
        SarhSeekerSpec monopulseSpec = MakeSpec();
        RfReceiverSpec conicalRx = monopulseSpec.Receiver with { AngleTracker = RfAngleTrackerKind.ConicalScan };
        SarhSeekerSpec conicalSpec = MakeSpec(receiver: conicalRx);
        RfEmission drfmAm = MakeEmission(targetPos, targetVel, u2, targetPos,
            waveformKind: RfWaveformKind.DrfmRepeater, emitter: EntityHandle.Create(3, 1)) with
        {
            Deception = new RfDeceptionParams { AmModDepth = 0.5 },
        };

        (bool Detected, SarhSeekerState State, SarhSeekerDiagnostics Diag) Run(SarhSeekerSpec spec, RfEmission[] bus, ulong seed)
        {
            RfRadarMode[] modes = new RfRadarMode[bus.Length];
            for (int i = 0; i < modes.Length; i++)
            {
                modes[i] = RfRadarMode.Stt;
            }

            Xoroshiro128Plus rng = SeededRng(seed);
            bool detected = SarhSeekerKernel.EvaluateSarhSeeker(
                bus, modes, [target], terrain, spec, default, mslPos, mslVel, mslBody, 0.0, Dt, fe,
                ReadOnlySpan<ChaffCloudDescriptor>.Empty, default, ref rng, out SarhSeekerState next,
                out OrdnanceTrackEstimate estimate, out SarhSeekerDiagnostics diag);
            _ = estimate;
            return (detected, next, diag);
        }

        var monoBaseline = Run(monopulseSpec, [emission], 1234);
        var monoAm = Run(monopulseSpec, [emission, drfmAm], 1234);
        Assert.True(monoAm.Detected);
        Assert.True(monoAm.Diag.CcmDeceptionObserved);
        Assert.False(monoAm.Diag.CcmRejected);
        Assert.Equal(0.0, monoAm.Diag.CcmInducedAngleBiasRad, 12);
        // Monopulse is immune to conical-scan AM: measured LOS is unchanged.
        Assert.Equal(monoBaseline.State.LosDirWorld.X, monoAm.State.LosDirWorld.X, 12);
        Assert.Equal(monoBaseline.State.LosDirWorld.Y, monoAm.State.LosDirWorld.Y, 12);
        Assert.Equal(monoBaseline.State.LosDirWorld.Z, monoAm.State.LosDirWorld.Z, 12);

        var conicalBaseline = Run(conicalSpec, [emission], 1234);
        var conicalAm = Run(conicalSpec, [emission, drfmAm], 1234);
        Assert.True(conicalAm.Detected);
        Assert.True(conicalAm.Diag.CcmDeceptionObserved);
        Assert.Equal(0.5 * SarhSeekerKernel.DefaultCcmConfig.ConicalScanAmSensitivityRad, conicalAm.Diag.CcmInducedAngleBiasRad, 12);
        double conicalDot = Dot(conicalBaseline.State.LosDirWorld, conicalAm.State.LosDirWorld);
        Assert.True(conicalDot < Math.Cos(0.02), $"Conical-scan AM should bias seeker LOS; dot={conicalDot:F6}.");

        // Non-collocated DRFM is not associated with this target return.
        RfEmission drfmOff = drfmAm with { PositionM = Add(mslPos, new Vec3d(0, 0, 1000)) };
        var monoOff = Run(monopulseSpec, [emission, drfmOff], 1234);
        Assert.True(monoOff.Detected);
        Assert.False(monoOff.Diag.CcmDeceptionObserved);
        Assert.Equal(monoBaseline.State.LosDirWorld.X, monoOff.State.LosDirWorld.X, 12);

        // RGPO leading-edge rejection requires the receiver's LeadingEdge capability; unprotected
        // seekers still see the shifted range but do not reject the return.
        RfEmission drfmRange = drfmAm with { Deception = new RfDeceptionParams { RangeOffsetM = 500 } };
        var monoRange = Run(monopulseSpec, [emission, drfmRange], 1234);
        Assert.True(monoRange.Detected);
        Assert.False(monoRange.Diag.CcmRejected);
        RfReceiverSpec leadingRx = monopulseSpec.Receiver with { EccmFlags = RfEccmCapabilities.LeadingEdge };
        var leadingSpec = MakeSpec(receiver: leadingRx);
        var leadingRange = Run(leadingSpec, [emission, drfmRange], 1234);
        Assert.False(leadingRange.Detected);
        Assert.True(leadingRange.Diag.CcmRejected);
        Assert.Equal(ReasonCode.KinematicGateMismatch, leadingRange.Diag.CcmRejectionReason);

        // Cross-eye deception biases an unprotected monopulse seeker; PhaseAnomaly capability
        // rejects the same high-gain, near-anti-phase repeater return.
        RfEmission drfmCrossEye = drfmAm with
        {
            Deception = new RfDeceptionParams { CrossEyeGainRatio = 0.9, CrossEyePhaseRad = Math.PI + 0.05 },
        };
        var monoCrossEye = Run(monopulseSpec, [emission, drfmCrossEye], 1234);
        Assert.True(monoCrossEye.Detected);
        Assert.False(monoCrossEye.Diag.CcmRejected);
        Assert.NotEqual(0.0, monoCrossEye.Diag.CcmInducedAngleBiasRad);
        RfReceiverSpec phaseRx = monopulseSpec.Receiver with { EccmFlags = RfEccmCapabilities.PhaseAnomaly };
        var phaseSpec = MakeSpec(receiver: phaseRx);
        var phaseCrossEye = Run(phaseSpec, [emission, drfmCrossEye], 1234);
        Assert.False(phaseCrossEye.Detected);
        Assert.True(phaseCrossEye.Diag.CcmRejected);
        Assert.Equal(ReasonCode.SpectralRatioMismatch, phaseCrossEye.Diag.CcmRejectionReason);

        // VGPO: the authored bistatic path-rate offset V shifts measured path rate by +V (and
        // measured Doppler by -V/lambda_emission), even when the receiver center differs from the
        // emission carrier frequency used by the shared gate's wavelength.
        RfEmission drfmVgpo = drfmAm with { Deception = new RfDeceptionParams { DopplerOffsetMps = 25.0 } };
        var monoVgpo = Run(monopulseSpec, [emission, drfmVgpo], 1234);
        Assert.True(monoVgpo.Detected);
        Assert.False(monoVgpo.Diag.CcmRejected);
        double wavelengthM = RfMath.SpeedOfLightMps / emission.CenterFrequencyHz;
        Assert.Equal(25.0, monoVgpo.State.TrackedPathRateMps - monoBaseline.State.TrackedPathRateMps, 9);
        Assert.Equal(-25.0 / wavelengthM, monoVgpo.State.DopplerHz - monoBaseline.State.DopplerHz, 6);
        RfReceiverSpec offsetRx = monopulseSpec.Receiver with { CenterFrequencyHz = 10.001e9, BandwidthHz = 10.0e6 };
        var offsetSpec = MakeSpec(receiver: offsetRx);
        var offsetBaseline = Run(offsetSpec, [emission], 1234);
        var offsetVgpo = Run(offsetSpec, [emission, drfmVgpo], 1234);
        Assert.True(offsetVgpo.Detected);
        Assert.Equal(25.0, offsetVgpo.State.TrackedPathRateMps - offsetBaseline.State.TrackedPathRateMps, 6);

        // Per-seeker CCM config is consumed: a higher authored AM sensitivity doubles the
        // conical-scan bias, and bypass_ccm_gates lets the LeadingEdge receiver accept RGPO.
        CcmConfig defaults = SarhSeekerKernel.DefaultCcmConfig;
        var doubleSensitivity = new CcmConfig
        {
            SlbGuardRatioLin = defaults.SlbGuardRatioLin,
            SlcNullDepthLin = defaults.SlcNullDepthLin,
            LeadingEdgeRangeGateM = defaults.LeadingEdgeRangeGateM,
            RangeRateConsistencyTolMps = defaults.RangeRateConsistencyTolMps,
            ConicalScanAmSensitivityRad = 0.2,
            CrossEyeAngleScaleRad = defaults.CrossEyeAngleScaleRad,
            CrossEyePhaseAnomalyTolRad = defaults.CrossEyePhaseAnomalyTolRad,
            BypassCcmGates = false,
        };
        var sensitiveConicalSpec = MakeSpec(receiver: conicalRx, ccm: doubleSensitivity);
        var sensitiveAm = Run(sensitiveConicalSpec, [emission, drfmAm], 1234);
        Assert.True(sensitiveAm.Detected);
        Assert.Equal(0.1, sensitiveAm.Diag.CcmInducedAngleBiasRad, 12);
        var bypassCcm = new CcmConfig
        {
            SlbGuardRatioLin = defaults.SlbGuardRatioLin,
            SlcNullDepthLin = defaults.SlcNullDepthLin,
            LeadingEdgeRangeGateM = defaults.LeadingEdgeRangeGateM,
            RangeRateConsistencyTolMps = defaults.RangeRateConsistencyTolMps,
            ConicalScanAmSensitivityRad = defaults.ConicalScanAmSensitivityRad,
            CrossEyeAngleScaleRad = defaults.CrossEyeAngleScaleRad,
            CrossEyePhaseAnomalyTolRad = defaults.CrossEyePhaseAnomalyTolRad,
            BypassCcmGates = true,
        };
        var bypassSpec = MakeSpec(receiver: leadingRx, ccm: bypassCcm);
        var leadingBypass = Run(bypassSpec, [emission, drfmRange], 1234);
        Assert.True(leadingBypass.Detected);
        Assert.False(leadingBypass.Diag.CcmRejected);
        Assert.True(leadingBypass.Diag.CcmDeceptionObserved);
    }

    [Fact]
    public void IlluminatorChannelMatchingRequiresTunedCenterUnlessFloodEnabled()
    {
        SarhSeekerSpec baseSpec = MakeSpec();
        RfReceiverSpec wideRx = baseSpec.Receiver with { CenterFrequencyHz = 10.0e9, BandwidthHz = 20.0e6 };
        RfEmission desired = MakeEmission(default, default, new Vec3d(1, 0, 0), emitter: EntityHandle.Create(1, 1)) with
        {
            CenterFrequencyHz = 10.0e9,
            BandwidthHz = 2.0e6,
        };
        // Hostile radar 6 MHz away: within the wide 20 MHz receiver passband but outside one
        // 2 MHz emission channel around the tuned center.
        RfEmission hostile = desired with { Emitter = EntityHandle.Create(9, 1), CenterFrequencyHz = 10.006e9 };
        // Within one emission bandwidth (1.9 MHz < 2 MHz) is still the tuned channel.
        RfEmission nearTuned = desired with { Emitter = EntityHandle.Create(8, 1), CenterFrequencyHz = 10.0019e9 };
        Assert.True(SarhSeekerKernel.IsIlluminatorEligible(in desired, RfRadarMode.Stt, in wideRx));
        Assert.True(SarhSeekerKernel.IsIlluminatorEligible(in nearTuned, RfRadarMode.Stt, in wideRx));
        Assert.False(SarhSeekerKernel.IsIlluminatorEligible(in hostile, RfRadarMode.Stt, in wideRx));
        Assert.True(SarhSeekerKernel.IsIlluminatorEligible(in hostile, RfRadarMode.Stt, in wideRx, allowUnmatchedChannel: true));

        RfEmission[] bus = [hostile, desired];
        RfRadarMode[] modes = [RfRadarMode.Stt, RfRadarMode.Stt];
        Assert.Equal(1, SarhSeekerKernel.SelectIllumination(bus, modes, wideRx, default, default));
        // A previously latched emitter on an unrelated channel is no longer eligible.
        Assert.Equal(1, SarhSeekerKernel.SelectIllumination(bus, modes, wideRx, hostile.Emitter, default));
        Assert.Equal(1, SarhSeekerKernel.SelectIllumination(bus, modes, wideRx, hostile.Emitter, desired.Emitter));
        // Explicit flood/HOJ bypass accepts the first eligible in-passband channel.
        Assert.Equal(0, SarhSeekerKernel.SelectIllumination(bus, modes, wideRx, default, default,
            allowUnmatchedChannel: true));

        // EvaluateSarhSeeker consumes spec.FloodIllumination through the same selection.
        var terrain = new ClearTerrain();
        var targetPos = new Vec3d(3000.0, 0.0, 5000.0);
        var targetVel = new Vec3d(-160.0, 0.0, 0.0);
        var txPos = new Vec3d(0.0, 0.0, 5000.0);
        var mslPos = new Vec3d(20.0, 500.0, 5000.0);
        Vec3d u1 = Unit(Sub(targetPos, txPos));
        Vec3d u2 = Unit(Sub(targetPos, mslPos));
        RfEmission radarDesired = MakeEmission(txPos, new Vec3d(220, 0, 0), u1, targetPos);
        radarDesired = radarDesired with { CenterFrequencyHz = 10.0e9, BandwidthHz = 2.0e6 };
        RfEmission radarHostile = radarDesired with { Emitter = EntityHandle.Create(9, 1), CenterFrequencyHz = 10.006e9 };
        RfTargetDescriptor target = MakeTarget(targetPos, targetVel, QuatZ(0.0), handle: EntityHandle.Create(2, 1));
        FrontEndConfig fe = SarhSeekerKernel.DefaultFrontEndConfig with { BypassCfarThreshold = true };
        RfReceiverSpec rxWide = baseSpec.Receiver with { CenterFrequencyHz = 10.0e9, BandwidthHz = 20.0e6 };
        SarhSeekerSpec strictSpec = MakeSpec(receiver: rxWide);
        SarhSeekerSpec floodSpec = MakeSpec(receiver: rxWide, floodIllumination: true);
        RfEmission[] evalBus = [radarHostile, radarDesired];
        RfRadarMode[] evalModes = [RfRadarMode.Stt, RfRadarMode.Stt];
        Xoroshiro128Plus rngStrict = SeededRng(777);
        _ = SarhSeekerKernel.EvaluateSarhSeeker(evalBus, evalModes, [target], terrain, strictSpec, default, mslPos,
            new Vec3d(520, 0, 0), QuatZ(0.0), 0.0, Dt, fe, ReadOnlySpan<ChaffCloudDescriptor>.Empty, default, ref rngStrict,
            out _, out _, out SarhSeekerDiagnostics strictDiag);
        Assert.Equal(radarDesired.Emitter, strictDiag.Illuminator);
        Xoroshiro128Plus rngFlood = SeededRng(777);
        _ = SarhSeekerKernel.EvaluateSarhSeeker(evalBus, evalModes, [target], terrain, floodSpec, default, mslPos,
            new Vec3d(520, 0, 0), QuatZ(0.0), 0.0, Dt, fe, ReadOnlySpan<ChaffCloudDescriptor>.Empty, default, ref rngFlood,
            out _, out _, out SarhSeekerDiagnostics floodDiag);
        Assert.Equal(radarHostile.Emitter, floodDiag.Illuminator);
    }
}
