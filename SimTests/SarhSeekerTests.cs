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
        double gimbalLimitRad = 1.0,
        double dopplerGateHalfWidthMps = 90.0,
        double minClosingSpeedMps = 50.0,
        double coastDurationS = 0.25,
        double dropThresholdS = 1.0,
        bool requireContinuousIllumination = true,
        bool requireRearReference = false,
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
                  handoff_range_m: {handoffRangeM.ToString(inv)}
                {rearBlock}
                """;
        }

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
            {seekerBlock}
            """;
    }

    private static SimDefSet LoadSarhCombatAssets()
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
            ["sarh-ord.simdef"] = ConfigBaker.Bake(BuildSarhOrdnanceYaml()),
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
    private static double Length(Vec3d v) => Math.Sqrt(Dot(v, v));

    private static SarhSeekerSpec MakeSpec(
        double gimbalLimitRad = 1.0,
        double dopplerGateHalfWidthMps = 90.0,
        double minClosingSpeedMps = 50.0,
        double coastDurationS = 0.25,
        double dropThresholdS = 1.0,
        bool requireContinuousIllumination = true,
        bool requireRearReference = false,
        double handoffRangeM = 1500.0,
        RfAntennaPattern? rearAntenna = null)
    {
        RfReceiverSpec rx = new()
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
            handoffRangeM,
            rearAntenna ?? default);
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

        // Wrong gimbal, wrong timer ordering, missing rear antenna and unknown key all fail closed.
        Assert.Throws<InvalidDataException>(() => ConfigBaker.Bake(BuildSarhOrdnanceYaml(gimbalLimitRad: 0.0)));
        Assert.Throws<InvalidDataException>(() => ConfigBaker.Bake(BuildSarhOrdnanceYaml(coastDurationS: 0.5, dropThresholdS: 0.4)));
        Assert.Throws<InvalidDataException>(() => ConfigBaker.Bake(BuildSarhOrdnanceYaml(requireRearReference: true)));
        Assert.Throws<InvalidDataException>(() => ConfigBaker.Bake(validYaml.Replace("handoff_range_m: 1500", "handoff_range_m: 1500\n  unknown_key: 1")));
        Assert.Throws<InvalidDataException>(() => ConfigBaker.Bake(validYaml.Replace("role: one_way_intercept", "role: two_way_radar")));
        Assert.Throws<ArgumentOutOfRangeException>(() => new SarhSeekerSpec(
            MakeSpec().Receiver, 0.0, 90.0, 50.0, 0.25, 1.0, true, false, 1500.0, default));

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

    private static (SimWorld World, SimDefSet Assets, EntityHandle Shooter, EntityHandle Target, EntityHandle Missile, uint TrackId) CreateSarhWorld(ulong seed, bool launch = true)
    {
        SimDefSet assets = LoadSarhCombatAssets();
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
            // Passive SARH binding is an illuminator hint; track id 0 is allowed
            // and no launcher TrackSlot is consulted by the pure seeker.
            world.BindOrdnanceToLauncherTrack(missile, shooter, 0);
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
    public void SarhWorldSnapshotScratchHashInvariantsAndZeroAllocation()
    {
        (SimWorld world, SimDefSet assets, EntityHandle shooter, EntityHandle target, EntityHandle missile, _) = CreateSarhWorld(606UL);
        _ = assets;
        _ = shooter;
        _ = target;
        // Advance into active lock/terminal guidance.
        for (int i = 0; i < 90; i++)
        {
            SimWorld.AdvanceSteps(ref world, default, 1, Dt);
        }

        Assert.True(world.TryGetOrdnanceSeekerState(missile, out SarhSeekerState liveState));
        Assert.True(liveState.Locked || liveState.Coasting, $"Expected seeker tracking at snapshot point, got {liveState}.");
        SimSnapshot snapshot = SimWorld.CaptureSnapshot(in world);
        Assert.Equal(13u, snapshot.Header.SchemaVersion);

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

        // Restore snapshot and compare a resumed continuation bit-exactly.
        Assert.True(SimWorld.TryRestoreSnapshot(in snapshot, ref scratch));
        Assert.True(scratch.TryGetOrdnanceSeekerState(missile, out SarhSeekerState restored));
        Assert.Equal(liveState, restored);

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
}
