using System;
using System.Collections.Generic;
using System.IO;
using SimCli;
using SimCore;
using SimCore.Contracts;
using Xunit;

namespace SimTests;

public sealed class MultiBodyRfCombatTests
{
    private const double Dt = 1.0 / 120.0;

    private sealed class BlockingRidgeTerrain : ITerrainService, IDeterministicTerrainDigest
    {
        public ulong ComputeStateDigest() => 0x52494447455F3031UL;

        public TerrainRayHit RaycastLos(Vec3d aM, Vec3d bM) => new()
        {
            Occluded = true,
            HitDistanceM = 1000.0,
            HitPosM = new Vec3d((aM.X + bM.X) * 0.5, (aM.Y + bM.Y) * 0.5, (aM.Z + bM.Z) * 0.5),
            HitNormal = new Vec3d(0, 0, 1),
            MaterialId = SurfaceMaterialId.RockMountain,
        };

        public SurfaceSample SampleSurface(double xM, double yM) => new()
        {
            HeightM = 0.0,
            Normal = new Vec3d(0, 0, 1),
            MaterialId = SurfaceMaterialId.RockMountain,
            LocalRoughnessSigmaHM = 1.0,
        };
    }

    private static string BuildRadarYaml(bool withEccm)
    {
        string eccm = withEccm ? "[slb, slc, leading_edge, range_doppler_consistency]" : "[]";
        return $$"""
            role: radar
            aperture:
              steering: esa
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
            waveform:
              band: x
              kind: pulse_doppler_mprf
              coherence: coherent_pulse_doppler
              prf_regime: mprf
              polarization: horizontal
              eccm_flags: {{eccm}}
              center_frequency_hz: 10000000000.0
              bandwidth_hz: 200000.0
              prf_hz: 15000.0
              pulse_width_s: 0.000002
              hop_set_size: 4
              peak_power_w: 25000.0
              system_loss_lin: 1.5
            receiver:
              role: two_way_radar
              passband: x
              coherence: coherent_pulse_doppler
              angle_tracker: monopulse
              steering: esa
              polarization: horizontal
              eccm_flags: {{eccm}}
              center_frequency_hz: 10000000000.0
              bandwidth_hz: 200000.0
              noise_figure_lin: 2.5
              min_detectable_signal_w: 1e-14
              system_loss_lin: 1.5
              antenna:
                mainlobe_gain_lin: 4000.0
                sidelobe_gain_lin: 0.5
                half_beamwidth_rad: 0.6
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

    private const string RwrYaml = """
        role: rwr
        receiver:
          role: one_way_intercept
          passband: x
          coherence: non_coherent
          angle_tracker: monopulse
          steering: esa
          polarization: horizontal
          center_frequency_hz: 10000000000.0
          bandwidth_hz: 1000000000.0
          noise_figure_lin: 3.0
          min_detectable_signal_w: 1e-11
          system_loss_lin: 1.2
          antenna:
            mainlobe_gain_lin: 4.0
            sidelobe_gain_lin: 1.0
            half_beamwidth_rad: 3.141592653589793
        """;

    private const string EwPodYaml = """
        role: ew_pod
        receiver:
          role: one_way_intercept
          passband: x
          coherence: non_coherent
          angle_tracker: monopulse
          steering: esa
          polarization: horizontal
          center_frequency_hz: 10000000000.0
          bandwidth_hz: 1000000000.0
          noise_figure_lin: 3.0
          min_detectable_signal_w: 1e-11
          system_loss_lin: 1.2
          antenna:
            mainlobe_gain_lin: 10.0
            sidelobe_gain_lin: 2.0
            half_beamwidth_rad: 3.141592653589793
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
            range_offset_m: 0.0
            doppler_offset_mps: 0.0
            am_mod_depth: 0.0
            cross_eye_gain_ratio: 0.0
            cross_eye_phase_rad: 0.0
        jammer:
          capture_time_s: 0.05
          range_walk_off_rate_mps: 120.0
          velocity_walk_off_rate_mps2: 0.0
          max_range_offset_m: 180.0
          max_velocity_offset_mps: 0.0
          dump_duration_s: 1.0
        """;

    private static SimDefSet LoadCombatAssets(bool withEccm = true, bool freezeEwDuringEmission = false)
    {
        string airYaml = File.ReadAllText(Path.Combine(AppContext.BaseDirectory, "FlightFixtures", "air.yaml"));
        string basePlane = File.ReadAllText(Path.Combine(AppContext.BaseDirectory, "FlightFixtures", "synthetic-airframe.yaml"));
        string shooterYaml = basePlane + "\nrcs:\n  nose_m2: 2.0\n  beam_m2: 10.0\n  tail_m2: 4.0\nsensor_mounts:\n  - kind: radar\n    asset: sensors/radar.simdef\n    offset_body_m: [4.0, 0.0, 0.0]\n";
        string targetYaml = basePlane + "\nrcs:\n  nose_m2: 3.0\n  beam_m2: 15.0\n  tail_m2: 5.0\nsensor_mounts:\n  - kind: rwr\n    asset: sensors/rwr.simdef\n    offset_body_m: [-2.0, 0.0, 0.5]\n  - kind: ew_pod\n    asset: sensors/ew.simdef\n    offset_body_m: [0.0, 0.0, -0.5]\n";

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
              pn_gain: 4.0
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
              bloom_time_s: 0.1
              bloom_area_multiplier: 15.0
              burn_time_s: 10.0
              peak_intensity: 1.0
            peak_rcs_m2: 30.0
            """;

        var set = SimDef.Load(new Dictionary<string, ReadOnlyMemory<byte>>
        {
            ["air.simdef"] = ConfigBaker.Bake(airYaml),
            ["sensors/radar.simdef"] = ConfigBaker.Bake(BuildRadarYaml(withEccm)),
            ["sensors/rwr.simdef"] = ConfigBaker.Bake(RwrYaml),
            ["sensors/ew.simdef"] = ConfigBaker.Bake(freezeEwDuringEmission
                ? EwPodYaml.Replace("max_range_offset_m: 180.0", "max_range_offset_m: 900.0") +
                  "\npod_limits:\n  receive_while_transmitting: false\n  hold_timeout_s: 10.0\n"
                : EwPodYaml),
            ["shooter.simdef"] = ConfigBaker.Bake(shooterYaml),
            ["target.simdef"] = ConfigBaker.Bake(targetYaml),
            ["ord.simdef"] = ConfigBaker.Bake(ordYaml),
            ["chaff.simdef"] = ConfigBaker.Bake(chaffYaml),
        });
        set.VerifySensorMounts();
        return set;
    }

    [Fact]
    public void TargetRwrCausallyInterceptsRadarAndStaysIdleWhenSilentOrMasked()
    {
        SimDefSet assets = LoadCombatAssets();
        var shooterInit = new FlightState(new Vec3d(0, 0, 5000), new Vec3d(200, 0, 0), new Quatd(0, 0, 0, 1), default);
        var targetInit = new FlightState(new Vec3d(4000, 0, 5000), new Vec3d(-150, 0, 0), new Quatd(0, 0, 1, 0), default);

        // 1. Silent radar -> target EW pod remains Idle
        SimWorld silentWorld = SimWorld.CreateMultiBody(Dt, 101UL, 8, 16, assets.ConfigSetHash);
        EntityHandle shooterSilent = silentWorld.SpawnAirframe(assets, "shooter.simdef", "air.simdef", null, in shooterInit, faction: 1);
        EntityHandle targetSilent = silentWorld.SpawnAirframe(assets, "target.simdef", "air.simdef", null, in targetInit, faction: 2);
        silentWorld.SetRadarCommand(shooterSilent, new RadarCommand { PowerOn = false, Mode = RfRadarMode.Tws });
        SimWorld.AdvanceSteps(ref silentWorld, default, 24, Dt);
        Assert.True(silentWorld.TryGetJammerState(targetSilent, out EwJammerState jamSilent));
        Assert.Equal(EwJammerPhase.Idle, jamSilent.Phase);
        Span<CausalEvent> silentEvents = stackalloc CausalEvent[16];
        Assert.Equal(0, silentWorld.Events.Drain(silentEvents));

        // 2. Terrain-masked radar -> target EW pod remains Idle and no RwrDetected event
        SimWorld maskedWorld = SimWorld.CreateMultiBody(Dt, 101UL, 8, 16, assets.ConfigSetHash);
        maskedWorld.SetMultiBodyTerrain(new BlockingRidgeTerrain());
        EntityHandle shooterMasked = maskedWorld.SpawnAirframe(assets, "shooter.simdef", "air.simdef", null, in shooterInit, faction: 1);
        EntityHandle targetMasked = maskedWorld.SpawnAirframe(assets, "target.simdef", "air.simdef", null, in targetInit, faction: 2);
        maskedWorld.SetRadarCommand(shooterMasked, new RadarCommand { PowerOn = true, Mode = RfRadarMode.Tws });
        SimWorld.AdvanceSteps(ref maskedWorld, default, 24, Dt);
        Assert.True(maskedWorld.TryGetJammerState(targetMasked, out EwJammerState jamMasked));
        Assert.Equal(EwJammerPhase.Idle, jamMasked.Phase);
        Assert.Equal(0, maskedWorld.Events.Drain(silentEvents));

        // 3. Clear LOS + PowerOn -> RwrDetected event emitted and EW pod transitions Idle -> Capture -> WalkOff
        SimWorld liveWorld = SimWorld.CreateMultiBody(Dt, 101UL, 8, 16, assets.ConfigSetHash);
        EntityHandle shooter = liveWorld.SpawnAirframe(assets, "shooter.simdef", "air.simdef", null, in shooterInit, faction: 1);
        EntityHandle target = liveWorld.SpawnAirframe(assets, "target.simdef", "air.simdef", null, in targetInit, faction: 2);
        liveWorld.SetRadarCommand(shooter, new RadarCommand { PowerOn = true, Mode = RfRadarMode.Tws });

        bool sawCapture = false;
        bool sawWalkOff = false;
        bool sawRwrEvent = false;
        Span<CausalEvent> liveEvents = stackalloc CausalEvent[16];
        for (int i = 0; i < 60; i++)
        {
            SimWorld.AdvanceSteps(ref liveWorld, default, 1, Dt);
            int nEv = liveWorld.Events.Drain(liveEvents);
            for (int e = 0; e < nEv; e++)
            {
                if (liveEvents[e].Code == EventCode.RwrDetected && liveEvents[e].Subject == target && liveEvents[e].Target == shooter)
                {
                    sawRwrEvent = true;
                }
            }

            Assert.True(liveWorld.TryGetJammerState(target, out EwJammerState js));
            if (js.Phase == EwJammerPhase.Capture)
            {
                sawCapture = true;
                Assert.True(js.LatchedCenterFreqHz > 0.0);
                Assert.True(js.LatchedBandwidthHz > 0.0);
            }
            else if (js.Phase == EwJammerPhase.WalkOff && js.ActiveDeception.RangeOffsetM > 0.0)
            {
                sawWalkOff = true;
                break;
            }
        }

        Assert.True(sawRwrEvent, "Expected target RWR to emit EventCode.RwrDetected causally.");
        Assert.True(sawCapture, "Expected target EW pod to enter Capture causally.");
        Assert.True(sawWalkOff, "Expected target EW pod to advance to RGPO WalkOff.");
    }

    [Fact]
    public void OwnShipSensorErrorSuppressesRwrInterceptAndEwPodCaptureVersusNoErrorControl()
    {
        SimDefSet assets = LoadCombatAssets();
        var shooterInit = new FlightState(new Vec3d(0, 0, 5000), new Vec3d(200, 0, 0), new Quatd(0, 0, 0, 1), default);
        var targetInit = new FlightState(new Vec3d(4000, 0, 5000), new Vec3d(-150, 0, 0), new Quatd(0, 0, 1, 0), default);
        SimWorld control = SimWorld.CreateMultiBody(Dt, 101UL, 8, 16, assets.ConfigSetHash);
        SimWorld errorWorld = SimWorld.CreateMultiBody(Dt, 101UL, 8, 16, assets.ConfigSetHash);
        EntityHandle controlShooter = control.SpawnAirframe(assets, "shooter.simdef", "air.simdef", null, in shooterInit, faction: 1);
        EntityHandle controlTarget = control.SpawnAirframe(assets, "target.simdef", "air.simdef", null, in targetInit, faction: 2);
        EntityHandle errorShooter = errorWorld.SpawnAirframe(assets, "shooter.simdef", "air.simdef", null, in shooterInit, faction: 1);
        EntityHandle errorTarget = errorWorld.SpawnAirframe(assets, "target.simdef", "air.simdef", null, in targetInit, faction: 2);
        control.SetRadarCommand(controlShooter, new RadarCommand { PowerOn = true, Mode = RfRadarMode.Tws });
        errorWorld.SetRadarCommand(errorShooter, new RadarCommand { PowerOn = true, Mode = RfRadarMode.Tws });
        // Displace only the target's own sensors by 1e9 m; the target RWR and EW pod then see
        // negligible emitter power and must not intercept or latch the shooter.
        errorWorld.SetOwnShipSensorError(errorTarget, new Vec3d(0, 1.0e9, 0), default, default);

        bool controlRwr = false, controlCapture = false, controlWalkOff = false;
        bool errorRwr = false, errorCapture = false, errorWalkOff = false;
        Span<CausalEvent> events = stackalloc CausalEvent[32];
        for (int i = 0; i < 60; i++)
        {
            SimWorld.AdvanceSteps(ref control, default, 1, Dt);
            int nControl = control.Events.Drain(events);
            for (int e = 0; e < nControl; e++)
            {
                if (events[e].Code == EventCode.RwrDetected && events[e].Subject == controlTarget && events[e].Target == controlShooter)
                {
                    controlRwr = true;
                }
            }
            Assert.True(control.TryGetJammerState(controlTarget, out EwJammerState controlJammer));
            controlCapture |= controlJammer.Phase == EwJammerPhase.Capture;
            controlWalkOff |= controlJammer.Phase == EwJammerPhase.WalkOff && controlJammer.ActiveDeception.RangeOffsetM > 0.0;

            SimWorld.AdvanceSteps(ref errorWorld, default, 1, Dt);
            int nError = errorWorld.Events.Drain(events);
            for (int e = 0; e < nError; e++)
            {
                if (events[e].Code == EventCode.RwrDetected && events[e].Subject == errorTarget && events[e].Target == errorShooter)
                {
                    errorRwr = true;
                }
            }
            Assert.True(errorWorld.TryGetJammerState(errorTarget, out EwJammerState errorJammer));
            errorCapture |= errorJammer.Phase == EwJammerPhase.Capture;
            errorWalkOff |= errorJammer.Phase == EwJammerPhase.WalkOff && errorJammer.ActiveDeception.RangeOffsetM > 0.0;
        }

        Assert.True(controlRwr, "No-error control RWR should intercept the emitting radar.");
        Assert.True(controlCapture, "No-error control EW pod should capture the emitting radar.");
        Assert.True(controlWalkOff, "No-error control EW pod should advance to RGPO WalkOff.");
        Assert.False(errorRwr, "1e9 m own-ship sensor error must suppress target RWR intercept events.");
        Assert.False(errorCapture, "1e9 m own-ship sensor error must prevent EW pod Capture.");
        Assert.False(errorWalkOff, "1e9 m own-ship sensor error must prevent EW pod RGPO WalkOff.");
        Assert.True(errorWorld.TryGetJammerState(errorTarget, out EwJammerState finalErrorJammer));
        Assert.Equal(EwJammerPhase.Idle, finalErrorJammer.Phase);
    }

    [Fact]
    public void EccmRadarRejectsRgpoWhileNonEccmDegrades()
    {
        SimDefSet eccmAssets = LoadCombatAssets(withEccm: true);
        SimDefSet nonEccmAssets = LoadCombatAssets(withEccm: false);

        var shooterInit = new FlightState(new Vec3d(0, 0, 5000), new Vec3d(200, 0, 0), new Quatd(0, 0, 0, 1), default);
        var targetInit = new FlightState(new Vec3d(5000, 0, 5000), new Vec3d(-150, 0, 0), new Quatd(0, 0, 1, 0), default);

        SimWorld eccmWorld = SimWorld.CreateMultiBody(Dt, 202UL, 8, 16, eccmAssets.ConfigSetHash);
        EntityHandle sEccm = eccmWorld.SpawnAirframe(eccmAssets, "shooter.simdef", "air.simdef", null, in shooterInit, faction: 1);
        EntityHandle tEccm = eccmWorld.SpawnAirframe(eccmAssets, "target.simdef", "air.simdef", null, in targetInit, faction: 2);
        eccmWorld.SpawnBallistic(eccmAssets, "chaff.simdef", "air.simdef",
            new BallisticState(new Vec3d(4950, 10, 5000), new Vec3d(-150, 0, 0), 0.0, true, 1.0), owner: tEccm, faction: 2);
        eccmWorld.SetRadarCommand(sEccm, new RadarCommand { PowerOn = true, Mode = RfRadarMode.Stt });

        SimWorld noEccmWorld = SimWorld.CreateMultiBody(Dt, 202UL, 8, 16, nonEccmAssets.ConfigSetHash);
        EntityHandle sNoEccm = noEccmWorld.SpawnAirframe(nonEccmAssets, "shooter.simdef", "air.simdef", null, in shooterInit, faction: 1);
        EntityHandle tNoEccm = noEccmWorld.SpawnAirframe(nonEccmAssets, "target.simdef", "air.simdef", null, in targetInit, faction: 2);
        noEccmWorld.SpawnBallistic(nonEccmAssets, "chaff.simdef", "air.simdef",
            new BallisticState(new Vec3d(4950, 10, 5000), new Vec3d(-150, 0, 0), 0.0, true, 1.0), owner: tNoEccm, faction: 2);
        noEccmWorld.SetRadarCommand(sNoEccm, new RadarCommand { PowerOn = true, Mode = RfRadarMode.Stt });

        SimWorld.AdvanceSteps(ref eccmWorld, default, 180, Dt);
        SimWorld.AdvanceSteps(ref noEccmWorld, default, 180, Dt);

        Span<TrackSlot> eccmTracks = stackalloc TrackSlot[SimWorld.MaxTracksPerSlot];
        int eccmCount = eccmWorld.GetActiveRadarTracks(sEccm, eccmTracks);
        Assert.True(eccmCount >= 1);

        // Find the active target tracks on ECCM radar and assert max error is tight (< 50 m) despite RGPO walk-off
        Assert.True(eccmWorld.TryGetAirframeState(tEccm, out FlightState trueTargetEccm, out _));
        double maxEccmErr = 0.0;
        int eccmTargetTracks = 0;
        for (int i = 0; i < eccmCount; i++)
        {
            if (eccmTracks[i].State is TrackLifecycleState.Firm or TrackLifecycleState.Coasting &&
                eccmTracks[i].LastTargetHint == tEccm &&
                eccmWorld.TryGetRadarTrackEstimate(sEccm, eccmTracks[i].TrackId, 180 * Dt, out OrdnanceTrackEstimate est))
            {
                eccmTargetTracks++;
                double dx = est.PositionM.X - trueTargetEccm.PositionM.X;
                double dy = est.PositionM.Y - trueTargetEccm.PositionM.Y;
                double dz = est.PositionM.Z - trueTargetEccm.PositionM.Z;
                maxEccmErr = Math.Max(maxEccmErr, Math.Sqrt((dx * dx) + (dy * dy) + (dz * dz)));
            }
        }

        Assert.True(eccmTargetTracks >= 1);
        Assert.True(maxEccmErr < 100.0, $"Expected ECCM radar to bound RGPO error (< 100 m), got {maxEccmErr:F2} m.");

        // Non-ECCM radar is seduced by RGPO walk-off (> 100 m error on pulled track)
        Span<TrackSlot> noEccmTracks = stackalloc TrackSlot[SimWorld.MaxTracksPerSlot];
        int noEccmCount = noEccmWorld.GetActiveRadarTracks(sNoEccm, noEccmTracks);
        Assert.True(noEccmWorld.TryGetAirframeState(tNoEccm, out FlightState trueTargetNoEccm, out _));
        double maxNoEccmErr = 0.0;
        int noEccmTargetTracks = 0;
        for (int i = 0; i < noEccmCount; i++)
        {
            if (noEccmTracks[i].State is TrackLifecycleState.Firm or TrackLifecycleState.Coasting &&
                noEccmTracks[i].LastTargetHint == tNoEccm &&
                noEccmWorld.TryGetRadarTrackEstimate(sNoEccm, noEccmTracks[i].TrackId, 180 * Dt, out OrdnanceTrackEstimate est))
            {
                noEccmTargetTracks++;
                double dx = est.PositionM.X - trueTargetNoEccm.PositionM.X;
                double dy = est.PositionM.Y - trueTargetNoEccm.PositionM.Y;
                double dz = est.PositionM.Z - trueTargetNoEccm.PositionM.Z;
                maxNoEccmErr = Math.Max(maxNoEccmErr, Math.Sqrt((dx * dx) + (dy * dy) + (dz * dz)));
            }
        }

        Assert.True(noEccmTargetTracks >= 1);
        Assert.True(maxNoEccmErr > 120.0 && maxNoEccmErr > maxEccmErr, $"Expected non-ECCM radar max error ({maxNoEccmErr:F2} m) > 120 m and > ECCM ({maxEccmErr:F2} m).");
    }

    [Fact]
    public void LateOwnShipSensorErrorOnEmittingEwPodRemovesRgpoSeductionVersusNoErrorControl()
    {
        SimDefSet assets = LoadCombatAssets(withEccm: false, freezeEwDuringEmission: true);
        var shooterInit = new FlightState(new Vec3d(0, 0, 5000), new Vec3d(200, 0, 0), new Quatd(0, 0, 0, 1), default);
        var targetInit = new FlightState(new Vec3d(5000, 0, 5000), new Vec3d(-150, 0, 0), new Quatd(0, 0, 1, 0), default);
        SimWorld control = SimWorld.CreateMultiBody(Dt, 202UL, 8, 16, assets.ConfigSetHash);
        SimWorld errorWorld = SimWorld.CreateMultiBody(Dt, 202UL, 8, 16, assets.ConfigSetHash);
        EntityHandle controlShooter = control.SpawnAirframe(assets, "shooter.simdef", "air.simdef", null, in shooterInit, faction: 1);
        EntityHandle controlTarget = control.SpawnAirframe(assets, "target.simdef", "air.simdef", null, in targetInit, faction: 2);
        _ = control.SpawnBallistic(assets, "chaff.simdef", "air.simdef",
            new BallisticState(new Vec3d(4950, 10, 5000), new Vec3d(-150, 0, 0), 0.0, true, 1.0), owner: controlTarget, faction: 2);
        control.SetRadarCommand(controlShooter, new RadarCommand { PowerOn = true, Mode = RfRadarMode.Stt });
        EntityHandle errorShooter = errorWorld.SpawnAirframe(assets, "shooter.simdef", "air.simdef", null, in shooterInit, faction: 1);
        EntityHandle errorTarget = errorWorld.SpawnAirframe(assets, "target.simdef", "air.simdef", null, in targetInit, faction: 2);
        _ = errorWorld.SpawnBallistic(assets, "chaff.simdef", "air.simdef",
            new BallisticState(new Vec3d(4950, 10, 5000), new Vec3d(-150, 0, 0), 0.0, true, 1.0), owner: errorTarget, faction: 2);
        errorWorld.SetRadarCommand(errorShooter, new RadarCommand { PowerOn = true, Mode = RfRadarMode.Stt });

        // Advance both identical worlds until the error-world EW pod is emitting RGPO WalkOff,
        // then displace that pod's own-ship position by 1e9 m. Its receive/latch history is
        // already complete; only subsequent EW emission geometry is affected.
        bool installed = false;
        for (int tick = 0; tick < 180; tick++)
        {
            SimWorld.AdvanceSteps(ref control, default, 1, Dt);
            SimWorld.AdvanceSteps(ref errorWorld, default, 1, Dt);
            if (!installed && errorWorld.TryGetJammerState(errorTarget, out EwJammerState errorJammer) &&
                errorJammer.Phase == EwJammerPhase.WalkOff && errorJammer.ActiveDeception.RangeOffsetM > 0.0)
            {
                errorWorld.SetOwnShipSensorError(errorTarget, new Vec3d(0, 1.0e9, 0), default, default);
                installed = true;
            }
        }
        Assert.True(installed, "Expected the error-world EW pod to reach RGPO WalkOff before the own-ship error was installed.");

        Assert.True(errorWorld.TryGetJammerState(errorTarget, out EwJammerState finalErrorJammer));
        Assert.Equal(EwJammerPhase.WalkOff, finalErrorJammer.Phase);
        Assert.True(finalErrorJammer.ActiveDeception.RangeOffsetM > 0.0, "Error-world EW pod must still be actively emitting RGPO WalkOff at tick 180.");
        (double controlError, int controlTrackCount) = MaxTargetTrackError(control, controlShooter, controlTarget, 180 * Dt);
        (double errorError, int errorTrackCount) = MaxTargetTrackError(errorWorld, errorShooter, errorTarget, 180 * Dt);
        Assert.True(controlTrackCount >= 1, "No-error control radar must retain a target track.");
        Assert.True(errorTrackCount >= 1, "Error-world radar must retain a valid target track for the accuracy comparison.");
        Assert.True(controlError > 120.0, $"No-error non-ECCM control should be seduced by RGPO (>120 m), got {controlError:F2} m.");
        Assert.True(errorError < 100.0, $"Late 1e9 m own-ship error on the emitting EW pod should remove RGPO seduction (<100 m), got {errorError:F2} m.");
        Assert.True(errorError < controlError, $"Expected displaced-emitter error ({errorError:F2} m) < control ({controlError:F2} m).");
    }

    private static (double MaxErrorM, int TargetTracks) MaxTargetTrackError(SimWorld world, EntityHandle shooter, EntityHandle target, double timeS)
    {
        Span<TrackSlot> tracks = stackalloc TrackSlot[SimWorld.MaxTracksPerSlot];
        int count = world.GetActiveRadarTracks(shooter, tracks);
        Assert.True(world.TryGetAirframeState(target, out FlightState truth, out _));
        double maxError = 0.0;
        int targetTracks = 0;
        for (int i = 0; i < count; i++)
        {
            if (tracks[i].State is TrackLifecycleState.Firm or TrackLifecycleState.Coasting &&
                tracks[i].LastTargetHint == target &&
                world.TryGetRadarTrackEstimate(shooter, tracks[i].TrackId, timeS, out OrdnanceTrackEstimate estimate))
            {
                targetTracks++;
                double dx = estimate.PositionM.X - truth.PositionM.X;
                double dy = estimate.PositionM.Y - truth.PositionM.Y;
                double dz = estimate.PositionM.Z - truth.PositionM.Z;
                maxError = Math.Max(maxError, Math.Sqrt((dx * dx) + (dy * dy) + (dz * dz)));
            }
        }
        return (maxError, targetTracks);
    }

    [Fact]
    public void ClosedLoopMissileInterceptsTargetViaTrackerSnapshotParityAndZeroAlloc()
    {
        SimDefSet assets = LoadCombatAssets(withEccm: true);
        // Use a target with RWR + delayed EW pod so ECCM radar maintains continuous Firm track through intercept
        string airYaml = File.ReadAllText(Path.Combine(AppContext.BaseDirectory, "FlightFixtures", "air.yaml"));
        string basePlane = File.ReadAllText(Path.Combine(AppContext.BaseDirectory, "FlightFixtures", "synthetic-airframe.yaml"));
        string targetDelayedEwYaml = basePlane + "\nrcs:\n  nose_m2: 3.0\n  beam_m2: 15.0\n  tail_m2: 5.0\nsensor_mounts:\n  - kind: rwr\n    asset: sensors/rwr.simdef\n    offset_body_m: [-2.0, 0.0, 0.5]\n  - kind: ew_pod\n    asset: sensors/ew_delayed.simdef\n    offset_body_m: [0.0, 0.0, -0.5]\n";
        string ewDelayedYaml = EwPodYaml
            .Replace("peak_power_w: 500.0", "peak_power_w: 10.0")
            .Replace("capture_time_s: 0.05", "capture_time_s: 4.0");
        SimDefSet combatAssets = SimDef.Load(new Dictionary<string, ReadOnlyMemory<byte>>
        {
            ["air.simdef"] = ConfigBaker.Bake(airYaml),
            ["sensors/radar.simdef"] = ConfigBaker.Bake(BuildRadarYaml(true).Replace("half_beamwidth_rad: 0.6", "half_beamwidth_rad: 0.35").Replace("elevation_half_width_rad: 0.5235987755982988", "elevation_half_width_rad: 1.0471975511965976").Replace("bandwidth_hz: 200000.0", "bandwidth_hz: 2000000.0")),
            ["sensors/rwr.simdef"] = ConfigBaker.Bake(RwrYaml),
            ["sensors/ew_delayed.simdef"] = ConfigBaker.Bake(ewDelayedYaml),
            ["shooter.simdef"] = ConfigBaker.Bake(basePlane + "\nrcs:\n  nose_m2: 2.0\n  beam_m2: 10.0\n  tail_m2: 4.0\nsensor_mounts:\n  - kind: radar\n    asset: sensors/radar.simdef\n    offset_body_m: [4.0, 0.0, 0.0]\n"),
            ["target.simdef"] = ConfigBaker.Bake(targetDelayedEwYaml),
            ["ord.simdef"] = ConfigBaker.Bake(File.ReadAllText(Path.Combine(AppContext.BaseDirectory, "FlightFixtures", "air.yaml")).Length > 0 ? """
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
                  pn_gain: 4.0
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
                """ : ""),
            ["chaff.simdef"] = ConfigBaker.Bake("""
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
                """),
        });
        assets = combatAssets;
        SimWorld world = SimWorld.CreateMultiBody(Dt, 303UL, 16, 1024, assets.ConfigSetHash);

        var shooterInit = new FlightState(new Vec3d(0, 0, 5000), new Vec3d(220, 0, 0), new Quatd(0, 0, 0, 1), default);
        var targetInit = new FlightState(new Vec3d(2200, 20, 5000), new Vec3d(-160, 0, 0), new Quatd(0, 0, 1, 0), default);

        EntityHandle shooter = world.SpawnAirframe(assets, "shooter.simdef", "air.simdef", null, in shooterInit, faction: 1);
        EntityHandle target = world.SpawnAirframe(assets, "target.simdef", "air.simdef", null, in targetInit, faction: 2);
        world.SetAirframeInput(shooter, new PlayerInput { ThrottleLin = 0.7 });
        world.SetAirframeInput(target, new PlayerInput { ThrottleLin = 0.7 });
        world.SpawnBallistic(assets, "chaff.simdef", "air.simdef",
            new BallisticState(new Vec3d(2150, 20, 5000), new Vec3d(-160, 0, 0), 0.0, true, 1.0), owner: target, faction: 2);
        world.SetRadarCommand(shooter, new RadarCommand { PowerOn = true, Mode = RfRadarMode.Stt });

        // Acquire firm radar track before launching missile (no ground-truth track injection!)
        uint firmTrackId = 0;
        Span<TrackSlot> tracks = stackalloc TrackSlot[SimWorld.MaxTracksPerSlot];
        for (int i = 0; i < 60 && firmTrackId == 0; i++)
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

        Assert.True(world.TryGetAirframeState(shooter, out FlightState sNow, out _));
        var wh = new WarheadParameters(0.2, 22.0, 0.7, 5.0, 100.0, 2.0);
        EntityHandle missile = world.SpawnOrdnance(
            assets,
            "ord.simdef",
            "air.simdef",
            new OrdnanceState(new Vec3d(sNow.PositionM.X + 20.0, sNow.PositionM.Y, sNow.PositionM.Z), new Vec3d(260, 0, 0), new Quatd(0, 0, 0, 1), default, 0.0),
            owner: shooter,
            warhead: in wh,
            hasWarhead: true,
            faction: 1);
        world.BindOrdnanceToLauncherTrack(missile, shooter, firmTrackId);

        // Mid-engagement CopyTo / CloneForScratch parity check
        SimWorld scratch = SimWorld.CreateMultiBody(Dt, 0UL, 16, 1024, assets.ConfigSetHash);
        SimWorld.AdvanceSteps(ref world, default, 10, Dt);
        SimWorld.CloneForScratch(in world, ref scratch);

        Span<byte> hashWorld = stackalloc byte[32];
        Span<byte> hashScratch = stackalloc byte[32];
        SimWorld.ComputeStateHash(in world, hashWorld);
        SimWorld.ComputeStateHash(in scratch, hashScratch);
        Assert.Equal(hashWorld.ToArray(), hashScratch.ToArray());

        // Advance both and confirm bit-exact hash parity
        SimWorld.AdvanceSteps(ref world, default, 15, Dt);
        SimWorld.AdvanceSteps(ref scratch, default, 15, Dt);
        SimWorld.ComputeStateHash(in world, hashWorld);
        SimWorld.ComputeStateHash(in scratch, hashScratch);
        Assert.Equal(hashWorld.ToArray(), hashScratch.ToArray());

        // Warm scratch through intercept first, then measure 0 B / 0 Gen-0 across live combat loop
        for (int step = 0; step < 1200 && scratch.Entities.IsAlive(missile); step++)
        {
            SimWorld.AdvanceSteps(ref scratch, default, 1, Dt);
        }

        int gen0Before = GC.CollectionCount(0);
        long allocBefore = GC.GetAllocatedBytesForCurrentThread();
        bool killed = false;
        for (int step = 0; step < 1200; step++)
        {
            if (!world.Entities.IsAlive(missile))
            {
                killed = true;
                break;
            }

            SimWorld.AdvanceSteps(ref world, default, 1, Dt);
        }

        long allocBytes = GC.GetAllocatedBytesForCurrentThread() - allocBefore;
        int gen0Delta = GC.CollectionCount(0) - gen0Before;
        Assert.Equal(0L, allocBytes);
        Assert.Equal(0, gen0Delta);

        Assert.True(killed, "Expected closed-loop radar-guided missile to intercept target.");
        Assert.True(world.TryGetAirframeState(target, out _, out SubsystemKills kills));
        Assert.True((kills & SubsystemKills.AirframeDestroyed) != 0);

        Span<CausalEvent> events = stackalloc CausalEvent[512];
        int evCount = world.Events.Drain(events);
        bool sawDestroyed = false;
        for (int i = 0; i < evCount; i++)
        {
            if (events[i].Code == EventCode.EntityDestroyed && events[i].Subject == missile && events[i].Target == target)
            {
                sawDestroyed = true;
                break;
            }
        }

        Assert.True(sawDestroyed, "Expected EntityDestroyed causal event.");
    }

    [Fact]
    public void DespawnedLauncherInvalidatesTrackAndTerrainAffectsStateHash()
    {
        SimDefSet assets = LoadCombatAssets();
        SimWorld worldA = SimWorld.CreateMultiBody(Dt, 404UL, 8, 32, assets.ConfigSetHash);
        SimWorld worldB = SimWorld.CreateMultiBody(Dt, 404UL, 8, 32, assets.ConfigSetHash);

        var shooterInit = new FlightState(new Vec3d(0, 0, 5000), new Vec3d(200, 0, 0), new Quatd(0, 0, 0, 1), default);
        var targetInit = new FlightState(new Vec3d(2500, 0, 5000), new Vec3d(-150, 0, 0), new Quatd(0, 0, 1, 0), default);
        EntityHandle shooter = worldA.SpawnAirframe(assets, "shooter.simdef", "air.simdef", null, in shooterInit, faction: 1);
        EntityHandle target = worldA.SpawnAirframe(assets, "target.simdef", "air.simdef", null, in targetInit, faction: 2);
        EntityHandle chaff = worldA.SpawnBallistic(assets, "chaff.simdef", "air.simdef",
            new BallisticState(new Vec3d(2450, 30, 5000), new Vec3d(-150, 0, 0), 0.0, true, 1.0), owner: target, faction: 2);
        worldA.SetRadarCommand(shooter, new RadarCommand { PowerOn = true, Mode = RfRadarMode.Stt });

        // Verify chaff scatterer produces its own radar track
        bool sawChaffTrack = false;
        uint firmTrackId = 0;
        Span<TrackSlot> tracks = stackalloc TrackSlot[SimWorld.MaxTracksPerSlot];
        for (int i = 0; i < 60; i++)
        {
            SimWorld.AdvanceSteps(ref worldA, default, 1, Dt);
            int n = worldA.GetActiveRadarTracks(shooter, tracks);
            for (int t = 0; t < n; t++)
            {
                if (tracks[t].LastTargetHint == chaff)
                {
                    sawChaffTrack = true;
                }

                if (tracks[t].State == TrackLifecycleState.Firm && tracks[t].LastTargetHint == target)
                {
                    firmTrackId = tracks[t].TrackId;
                }
            }
        }

        Assert.True(sawChaffTrack, "Expected active chaff cloud to appear as a separate radar scatterer track.");
        Assert.NotEqual(0u, firmTrackId);

        // Zero trackId binding rejected
        EntityHandle missile = worldA.SpawnOrdnance(assets, "ord.simdef", "air.simdef",
            new OrdnanceState(new Vec3d(50, 0, 5000), new Vec3d(300, 0, 0), new Quatd(0, 0, 0, 1), default, 0.0),
            owner: shooter, faction: 1);
        Assert.Throws<ArgumentOutOfRangeException>(() => worldA.BindOrdnanceToLauncherTrack(missile, shooter, 0));
        worldA.BindOrdnanceToLauncherTrack(missile, shooter, firmTrackId);
        SimWorld.AdvanceSteps(ref worldA, default, 1, Dt);

        // Despawning launcher must invalidate ordnanceTracks[w] directly (no stale Valid=true forever)
        Assert.True(worldA.GetOrdnanceTrackForTest(missile).Valid);
        Assert.True(worldA.Despawn(shooter));
        SimWorld.AdvanceSteps(ref worldA, default, 1, Dt);
        Assert.False(worldA.GetOrdnanceTrackForTest(missile).Valid);

        // Identical worlds differing only in RF terrain (including same-type PlanarTerrainService with different slopes) produce different hashes
        SimWorld slopeA = SimWorld.CreateMultiBody(Dt, 404UL, 8, 32, assets.ConfigSetHash);
        SimWorld slopeB = SimWorld.CreateMultiBody(Dt, 404UL, 8, 32, assets.ConfigSetHash);
        slopeA.SetMultiBodyTerrain(new PlanarTerrainService(new TerrainBounds(-1e6, -1e6, 1e6, 1e6), 0.0, 0.01, 0.0, SurfaceMaterialId.SoilDryFlat, 0.0));
        slopeB.SetMultiBodyTerrain(new PlanarTerrainService(new TerrainBounds(-1e6, -1e6, 1e6, 1e6), 0.0, 0.50, 0.0, SurfaceMaterialId.SoilDryFlat, 0.0));
        Span<byte> hashSlopeA = stackalloc byte[32];
        Span<byte> hashSlopeB = stackalloc byte[32];
        SimWorld.ComputeStateHash(in slopeA, hashSlopeA);
        SimWorld.ComputeStateHash(in slopeB, hashSlopeB);
        Assert.NotEqual(hashSlopeA.ToArray(), hashSlopeB.ToArray());
        Assert.Throws<ArgumentException>(() => SimWorld.CloneForScratch(in slopeA, ref slopeB));

        // Two instances of the same custom ITerrainService class with different occlusion state produce different hashes
        SimWorld customA = SimWorld.CreateMultiBody(Dt, 404UL, 8, 32, assets.ConfigSetHash);
        SimWorld customB = SimWorld.CreateMultiBody(Dt, 404UL, 8, 32, assets.ConfigSetHash);
        customA.SetMultiBodyTerrain(new ConfigurableCustomTerrain(false));
        customB.SetMultiBodyTerrain(new ConfigurableCustomTerrain(true));
        Span<byte> hashCustomA = stackalloc byte[32];
        Span<byte> hashCustomB = stackalloc byte[32];
        SimWorld.ComputeStateHash(in customA, hashCustomA);
        SimWorld.ComputeStateHash(in customB, hashCustomB);
        Assert.NotEqual(hashCustomA.ToArray(), hashCustomB.ToArray());
        Assert.Throws<ArgumentException>(() => SimWorld.CloneForScratch(in customA, ref customB));

    }

    [Fact]
    public void UnhashableCustomTerrainThrowsAtomicallyWithoutMutatingState()
    {
        SimDefSet assets = LoadCombatAssets();
        SimWorld world = SimWorld.CreateMultiBody(Dt, 404UL, 8, 32, assets.ConfigSetHash);
        var initialTerrain = new ConfigurableCustomTerrain(true);
        world.SetMultiBodyTerrain(initialTerrain);

        Span<byte> hashBefore = stackalloc byte[32];
        SimWorld.ComputeStateHash(in world, hashBefore);

        Assert.Throws<ArgumentException>(() => world.SetMultiBodyTerrain(new UnhashableCustomTerrain()));

        Span<byte> hashAfter = stackalloc byte[32];
        SimWorld.ComputeStateHash(in world, hashAfter);
        Assert.Equal(hashBefore.ToArray(), hashAfter.ToArray());
    }

    [Fact]
    public void DeterministicTerrainDigestFeedsStateHashWithZeroAllocation()
    {
        SimDefSet assets = LoadCombatAssets();
        SimWorld worldA = SimWorld.CreateMultiBody(Dt, 404UL, 8, 32, assets.ConfigSetHash);
        SimWorld worldB = SimWorld.CreateMultiBody(Dt, 404UL, 8, 32, assets.ConfigSetHash);
        SimWorld worldC = SimWorld.CreateMultiBody(Dt, 404UL, 8, 32, assets.ConfigSetHash);

        var tA = new DeterministicDigestTerrain(0x1122334455667788UL);
        var tB = new DeterministicDigestTerrain(0x1122334455667788UL);
        var tC = new DeterministicDigestTerrain(0x8877665544332211UL);

        // Warmup before allocation measurement
        worldA.SetMultiBodyTerrain(tA);
        long allocBefore = GC.GetAllocatedBytesForCurrentThread();
        worldA.SetMultiBodyTerrain(tA);
        long allocBytes = GC.GetAllocatedBytesForCurrentThread() - allocBefore;
        Assert.Equal(0, allocBytes);

        worldB.SetMultiBodyTerrain(tB);
        worldC.SetMultiBodyTerrain(tC);

        Span<byte> hashA = stackalloc byte[32];
        Span<byte> hashB = stackalloc byte[32];
        Span<byte> hashC = stackalloc byte[32];
        SimWorld.ComputeStateHash(in worldA, hashA);
        SimWorld.ComputeStateHash(in worldB, hashB);
        SimWorld.ComputeStateHash(in worldC, hashC);

        Assert.Equal(hashA.ToArray(), hashB.ToArray());
        Assert.NotEqual(hashA.ToArray(), hashC.ToArray());
        Assert.Throws<ArgumentException>(() => SimWorld.CloneForScratch(in worldA, ref worldC));
    }

    private sealed class UnhashableCustomTerrain : ITerrainService
    {
        public TerrainRayHit RaycastLos(Vec3d aM, Vec3d bM) => new() { Occluded = false, MaterialId = SurfaceMaterialId.SoilDryFlat };
        public SurfaceSample SampleSurface(double xM, double yM) => new() { HeightM = 0.0, Normal = new Vec3d(0, 0, 1), MaterialId = SurfaceMaterialId.SoilDryFlat };
    }

    private sealed class DeterministicDigestTerrain(ulong digest) : ITerrainService, IDeterministicTerrainDigest
    {
        public ulong ComputeStateDigest() => digest;
        public TerrainRayHit RaycastLos(Vec3d aM, Vec3d bM) => new() { Occluded = false, MaterialId = SurfaceMaterialId.SoilDryFlat };
        public SurfaceSample SampleSurface(double xM, double yM) => new() { HeightM = 0.0, Normal = new Vec3d(0, 0, 1), MaterialId = SurfaceMaterialId.SoilDryFlat };
    }

    private sealed class ConfigurableCustomTerrain(bool occluded) : ITerrainService, IDeterministicTerrainDigest
    {
        public ulong ComputeStateDigest() => occluded ? 1UL : 0UL;

        public TerrainRayHit RaycastLos(Vec3d aM, Vec3d bM) => new()
        {
            Occluded = occluded,
            HitDistanceM = occluded ? 1000.0 : 0.0,
            HitPosM = occluded ? new Vec3d((aM.X + bM.X) * 0.5, (aM.Y + bM.Y) * 0.5, (aM.Z + bM.Z) * 0.5) : default,
            HitNormal = new Vec3d(0, 0, 1),
            MaterialId = SurfaceMaterialId.RockMountain,
        };

        public SurfaceSample SampleSurface(double xM, double yM) => new()
        {
            HeightM = 0.0,
            Normal = new Vec3d(0, 0, 1),
            MaterialId = SurfaceMaterialId.RockMountain,
            LocalRoughnessSigmaHM = 1.0,
        };
    }

    [Fact]
    public void ActiveOnboardSeekerTracksTargetWithoutLauncherBinding()
    {
        string airYaml = File.ReadAllText(Path.Combine(AppContext.BaseDirectory, "FlightFixtures", "air.yaml"));
        string basePlane = File.ReadAllText(Path.Combine(AppContext.BaseDirectory, "FlightFixtures", "synthetic-airframe.yaml"));
        const string seekerOrdYaml = """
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
            guidance:
              midcourse_hz: 25.0
              terminal_hz: 80.0
              pn_gain: 4.0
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
            rcs:
              nose_m2: 0.05
              beam_m2: 0.2
              tail_m2: 0.1
            sensor_mounts:
              - kind: radar
                asset: sensors/radar.simdef
                offset_body_m: [1.0, 0.0, 0.0]
            """;

        SimDefSet assets = SimDef.Load(new Dictionary<string, ReadOnlyMemory<byte>>
        {
            ["air.simdef"] = ConfigBaker.Bake(airYaml),
            ["sensors/radar.simdef"] = ConfigBaker.Bake(BuildRadarYaml(true)),
            ["plane.simdef"] = ConfigBaker.Bake(basePlane + "\nrcs:\n  nose_m2: 3.0\n  beam_m2: 15.0\n  tail_m2: 5.0\n"),
            ["seeker_ord.simdef"] = ConfigBaker.Bake(seekerOrdYaml),
        });
        assets.VerifySensorMounts();

        SimWorld world = SimWorld.CreateMultiBody(Dt, 505UL, 8, 32, assets.ConfigSetHash);
        EntityHandle target = world.SpawnAirframe(assets, "plane.simdef", "air.simdef", null,
            new FlightState(new Vec3d(2000, 0, 5000), new Vec3d(-150, 0, 0), new Quatd(0, 0, 1, 0), default), faction: 2);
        EntityHandle missile = world.SpawnOrdnance(assets, "seeker_ord.simdef", "air.simdef",
            new OrdnanceState(new Vec3d(0, 0, 5000), new Vec3d(300, 0, 0), new Quatd(0, 0, 0, 1), default, 0.0), faction: 1);

        world.SetRadarCommand(missile, new RadarCommand { PowerOn = true, Mode = RfRadarMode.Stt });
        world.SetOrdnanceActiveSeeker(missile, true);

        SimWorld.AdvanceSteps(ref world, default, 20, Dt);
        Assert.True(world.GetOrdnanceTrackForTest(missile).Valid);

        // INS/datalink-cued acquisition basket (R3-X / #8 partial): a basket far from the only
        // Firm track suppresses acquisition, while a basket around the predicted cue selects it.
        world.SetOrdnanceActiveSeeker(missile, true);
        world.SetOrdnanceActiveSeekerBasket(missile, new Vec3d(2000, 5000, 0), default, 500.0, 0.1);
        SimWorld.AdvanceSteps(ref world, default, 1, Dt);
        Assert.False(world.GetOrdnanceTrackForTest(missile).Valid);
        world.SetOrdnanceActiveSeekerBasket(missile, new Vec3d(2000, 0, 5000), new Vec3d(-150, 0, 0), 5000.0, 0.3);
        SimWorld.AdvanceSteps(ref world, default, 1, Dt);
        Assert.True(world.GetOrdnanceTrackForTest(missile).Valid);

        // Basket state is covered by snapshot schema 16, hash and restore.
        SimSnapshot snapshot = SimWorld.CaptureSnapshot(in world);
        Assert.Equal(16u, snapshot.Header.SchemaVersion);
        SimWorld scratchWorld = SimWorld.CreateMultiBody(Dt, 0UL, 8, 32, world.ConfigSetHash);
        SimWorld.CloneForScratch(in world, ref scratchWorld);
        Assert.True(SimWorld.TryRestoreSnapshot(in snapshot, ref scratchWorld));
        Span<byte> hashWorld = stackalloc byte[32];
        Span<byte> hashScratch = stackalloc byte[32];
        SimWorld.ComputeStateHash(in world, hashWorld);
        SimWorld.ComputeStateHash(in scratchWorld, hashScratch);
        Assert.Equal(hashWorld.ToArray(), hashScratch.ToArray());

        // Explicit seekerTrackId and radar DesignatedTrackId take precedence over an installed
        // basket even when the basket is far from every track.
        Span<TrackSlot> activeTracks = stackalloc TrackSlot[SimWorld.MaxTracksPerSlot];
        int activeTrackCount = world.GetActiveRadarTracks(missile, activeTracks);
        uint firmTrackId = 0;
        for (int t = 0; t < activeTrackCount; t++)
        {
            if (activeTracks[t].State == TrackLifecycleState.Firm)
            {
                firmTrackId = activeTracks[t].TrackId;
                break;
            }
        }
        Assert.NotEqual(0u, firmTrackId);
        world.SetOrdnanceActiveSeeker(missile, true, seekerTrackId: firmTrackId);
        world.SetOrdnanceActiveSeekerBasket(missile, new Vec3d(2000, 5000, 0), default, 500.0, 0.1);
        SimWorld.AdvanceSteps(ref world, default, 1, Dt);
        Assert.True(world.GetOrdnanceTrackForTest(missile).Valid);
        world.SetRadarCommand(missile, new RadarCommand { PowerOn = true, Mode = RfRadarMode.Stt, DesignatedTrackId = firmTrackId });
        world.SetOrdnanceActiveSeeker(missile, true);
        world.SetOrdnanceActiveSeekerBasket(missile, new Vec3d(2000, 5000, 0), default, 500.0, 0.1);
        SimWorld.AdvanceSteps(ref world, default, 1, Dt);
        Assert.True(world.GetOrdnanceTrackForTest(missile).Valid);
        world.SetRadarCommand(missile, new RadarCommand { PowerOn = true, Mode = RfRadarMode.Stt });

        // Clearing the basket restores the legacy first-Firm fallback.
        world.ClearOrdnanceActiveSeekerBasket(missile);
        SimWorld.AdvanceSteps(ref world, default, 1, Dt);
        Assert.True(world.GetOrdnanceTrackForTest(missile).Valid);
        Assert.Throws<ArgumentOutOfRangeException>(() => world.SetOrdnanceActiveSeekerBasket(
            missile, new Vec3d(2000, 0, 5000), default, 0.0, 0.3));
        Assert.Throws<ArgumentOutOfRangeException>(() => world.SetOrdnanceActiveSeekerBasket(
            missile, new Vec3d(2000, 0, 5000), default, 5000.0, 0.0));

        // Optional own-ship sensor error injection (R3-D/E #13 partial): runtime state is
        // snapshotted/hashed, clearable and validated; zero errors preserve legacy behavior.
        world.SetOwnShipSensorError(missile, new Vec3d(12, -4, 1), new Vec3d(0.5, 0, 0), new Vec3d(0, 0, 0.05));
        SimSnapshot errorSnapshot = SimWorld.CaptureSnapshot(in world);
        Assert.Equal(16u, errorSnapshot.Header.SchemaVersion);
        SimWorld errorScratch = SimWorld.CreateMultiBody(Dt, 0UL, 8, 32, world.ConfigSetHash);
        SimWorld.CloneForScratch(in world, ref errorScratch);
        Assert.True(SimWorld.TryRestoreSnapshot(in errorSnapshot, ref errorScratch));
        SimWorld.ComputeStateHash(in world, hashWorld);
        SimWorld.ComputeStateHash(in errorScratch, hashScratch);
        Assert.Equal(hashWorld.ToArray(), hashScratch.ToArray());
        // Exercise corrected radar transmit/receive geometry and the corrected ARH acquisition-basket
        // selection branch with the non-zero own-ship error installed.
        world.SetOrdnanceActiveSeekerBasket(missile, new Vec3d(2000, 0, 5000), new Vec3d(-150, 0, 0), 5000.0, 0.3);
        SimWorld.AdvanceSteps(ref world, default, 1, Dt);
        Assert.True(world.GetOrdnanceTrackForTest(missile).Valid);
        world.ClearOwnShipSensorError(missile);
        SimWorld.AdvanceSteps(ref world, default, 1, Dt);
        Assert.True(world.GetOrdnanceTrackForTest(missile).Valid);
        ArgumentOutOfRangeException badErrorMessage = Assert.Throws<ArgumentOutOfRangeException>(() => world.SetOwnShipSensorError(
            missile, new Vec3d(double.NaN, 0, 0), default, default));
        Assert.Equal("positionErrorM", badErrorMessage.ParamName);
        ArgumentOutOfRangeException badErrorVelocity = Assert.Throws<ArgumentOutOfRangeException>(() => world.SetOwnShipSensorError(
            missile, default, new Vec3d(0, double.PositiveInfinity, 0), default));
        Assert.Equal("velocityErrorMps", badErrorVelocity.ParamName);
        ArgumentOutOfRangeException badErrorAttitude = Assert.Throws<ArgumentOutOfRangeException>(() => world.SetOwnShipSensorError(
            missile, default, default, new Vec3d(1e200, 0, 0)));
        Assert.Equal("attitudeErrorRad", badErrorAttitude.ParamName);

        // Behavioural differential: with the acquisition basket removed, a very large own-ship
        // position error displaces the onboard radar sensor away from the target so the radar stops
        // producing fresh detections; an identical no-error control keeps refreshing its Firm track.
        world.ClearOrdnanceActiveSeekerBasket(missile);
        Span<TrackSlot> baselineTracks = stackalloc TrackSlot[SimWorld.MaxTracksPerSlot];
        int baselineCount = world.GetActiveRadarTracks(missile, baselineTracks);
        uint observedTrackId = 0;
        double baselineDetectionTimeS = 0.0;
        for (int t = 0; t < baselineCount; t++)
        {
            if (baselineTracks[t].State == TrackLifecycleState.Firm)
            {
                observedTrackId = baselineTracks[t].TrackId;
                baselineDetectionTimeS = baselineTracks[t].LastDetectionTimeS;
                break;
            }
        }
        Assert.NotEqual(0u, observedTrackId);
        SimWorld controlWorld = SimWorld.CreateMultiBody(Dt, 0UL, 8, 32, world.ConfigSetHash);
        SimWorld.CloneForScratch(in world, ref controlWorld);
        world.SetOwnShipSensorError(missile, new Vec3d(500000.0, 0, 0), default, default);
        SimWorld.AdvanceSteps(ref world, default, 10, Dt);
        SimWorld.AdvanceSteps(ref controlWorld, default, 10, Dt);
        Span<TrackSlot> controlAfter = stackalloc TrackSlot[SimWorld.MaxTracksPerSlot];
        Span<TrackSlot> errorAfter = stackalloc TrackSlot[SimWorld.MaxTracksPerSlot];
        int controlCount = controlWorld.GetActiveRadarTracks(missile, controlAfter);
        int errorCount = world.GetActiveRadarTracks(missile, errorAfter);
        bool controlRefreshed = false;
        for (int t = 0; t < controlCount; t++)
        {
            if (controlAfter[t].TrackId == observedTrackId && controlAfter[t].State == TrackLifecycleState.Firm &&
                controlAfter[t].LastDetectionTimeS > baselineDetectionTimeS)
            {
                controlRefreshed = true;
            }
        }
        bool errorRefreshed = false;
        for (int t = 0; t < errorCount; t++)
        {
            if (errorAfter[t].TrackId == observedTrackId && errorAfter[t].LastDetectionTimeS > baselineDetectionTimeS)
            {
                errorRefreshed = true;
            }
        }
        Assert.True(controlRefreshed, "No-error control should keep producing fresh radar detections for the Firm track.");
        Assert.False(errorRefreshed, "500 km own-ship position error must stop fresh onboard radar detections for the track.");
    }

    [Fact]
    public void RadarSearchPhaseInitializesPerSlotAndSurvivesPowerAndModeTransitions()
    {
        SimDefSet assets = LoadCombatAssets();
        SimWorld world = SimWorld.CreateMultiBody(Dt, 707UL, 8, 32, assets.ConfigSetHash);
        var radar0Init = new FlightState(new Vec3d(0, 0, 5000), new Vec3d(200, 0, 0), new Quatd(0, 0, 0, 1), default);
        var radar1Init = new FlightState(new Vec3d(2000, 2000, 5200), new Vec3d(200, 0, 0), new Quatd(0, 0, 0, 1), default);
        EntityHandle radar0 = world.SpawnAirframe(assets, "shooter.simdef", "air.simdef", null, in radar0Init, faction: 1);
        EntityHandle radar1 = world.SpawnAirframe(assets, "shooter.simdef", "air.simdef", null, in radar1Init, faction: 1);
        Assert.Equal(0u, radar0.Index);
        Assert.Equal(1u, radar1.Index);

        var apertureField = typeof(SimWorld).GetField("slotApertureStates", System.Reflection.BindingFlags.NonPublic | System.Reflection.BindingFlags.Instance)!;
        var states = (ApertureState[])apertureField.GetValue(world)!;
        Assert.Equal(0.0, states[radar0.Index].SearchAccumS);
        Assert.Equal(0.6180339887498949, states[radar1.Index].SearchAccumS, 12);
        double phaseBefore = states[radar1.Index].SearchAccumS;

        world.SetRadarCommand(radar0, new RadarCommand { PowerOn = true, Mode = RfRadarMode.Rws, AzimuthHalfWidthRad = Math.PI * 0.5 });
        world.SetRadarCommand(radar1, new RadarCommand { PowerOn = true, Mode = RfRadarMode.Rws, AzimuthHalfWidthRad = Math.PI * 0.5 });
        SimWorld.AdvanceSteps(ref world, default, 1, Dt);
        Assert.Equal(0.0, states[radar0.Index].SearchAccumS);
        Assert.Equal(phaseBefore, states[radar1.Index].SearchAccumS);
        Assert.Equal(1.0 / 120.0, states[radar1.Index].SttAccumS, 12);

        world.SetRadarCommand(radar1, new RadarCommand { PowerOn = false, Mode = RfRadarMode.Rws });
        SimWorld.AdvanceSteps(ref world, default, 16, Dt);
        Assert.Equal(phaseBefore, states[radar1.Index].SearchAccumS);
        double sttWhileOff = states[radar1.Index].SttAccumS;
        Assert.Equal(1.0 / 120.0, sttWhileOff, 12);

        world.SetRadarCommand(radar1, new RadarCommand { PowerOn = true, Mode = RfRadarMode.Tws, AzimuthHalfWidthRad = Math.PI * 0.5 });
        SimWorld.AdvanceSteps(ref world, default, 1, Dt);
        Assert.Equal(phaseBefore, states[radar1.Index].SearchAccumS);
        Assert.Equal(2.0 / 120.0, states[radar1.Index].SttAccumS, 12);

        world.SetRadarCommand(radar1, new RadarCommand { PowerOn = true, Mode = RfRadarMode.Stt, AzimuthCenterRad = 0.02 });
        SimWorld.AdvanceSteps(ref world, default, 12, Dt);
        Assert.Equal(phaseBefore, states[radar1.Index].SearchAccumS);
        Assert.True(states[radar1.Index].SttAccumS > 2.0 / 120.0);
        Assert.Equal(0.0, states[radar0.Index].SearchAccumS);
    }

    [Fact]
    public void SixteenPlatformRadarRwrWorldDoesNotTruncateRwrDetectedEvents()
    {
        string airYaml = File.ReadAllText(Path.Combine(AppContext.BaseDirectory, "FlightFixtures", "air.yaml"));
        string basePlane = File.ReadAllText(Path.Combine(AppContext.BaseDirectory, "FlightFixtures", "synthetic-airframe.yaml"));
        string platformYaml = basePlane + "\nrcs:\n  nose_m2: 2.0\n  beam_m2: 10.0\n  tail_m2: 4.0\nsensor_mounts:\n  - kind: radar\n    asset: sensors/radar.simdef\n    offset_body_m: [4.0, 0.0, 0.0]\n  - kind: rwr\n    asset: sensors/rwr.simdef\n    offset_body_m: [-2.0, 0.0, 0.5]\n";

        SimDefSet assets = SimDef.Load(new Dictionary<string, ReadOnlyMemory<byte>>
        {
            ["air.simdef"] = ConfigBaker.Bake(airYaml),
            ["sensors/radar.simdef"] = ConfigBaker.Bake(BuildRadarYaml(true)),
            ["sensors/rwr.simdef"] = ConfigBaker.Bake(RwrYaml),
            ["platform.simdef"] = ConfigBaker.Bake(platformYaml),
        });
        assets.VerifySensorMounts();

        const int count = 16;
        SimWorld world = SimWorld.CreateMultiBody(Dt, 606UL, count, 4096, assets.ConfigSetHash);
        for (int i = 0; i < count; i++)
        {
            double angle = (2.0 * Math.PI * i) / count;
            double x = 2000.0 * Math.Cos(angle);
            double y = 2000.0 * Math.Sin(angle);
            double yaw = angle + Math.PI;
            Quatd q = new(Math.Cos(yaw * 0.5), 0.0, 0.0, Math.Sin(yaw * 0.5));
            EntityHandle h = world.SpawnAirframe(
                assets,
                "platform.simdef",
                "air.simdef",
                null,
                new FlightState(new Vec3d(x, y, 5000.0), new Vec3d(200.0 * Math.Cos(yaw), 200.0 * Math.Sin(yaw), 0.0), q, default),
                faction: (byte)((i % 2) + 1));
            world.SetRadarCommand(h, new RadarCommand { PowerOn = true, Mode = RfRadarMode.Rws, AzimuthHalfWidthRad = Math.PI * 0.5 });
        }

        int maxSingleTickRwrEvents = 0;
        int totalRwrEvents = 0;
        int emittingTicksWithEvents = 0;
        Span<CausalEvent> events = stackalloc CausalEvent[512];
        for (int step = 0; step < 8; step++)
        {
            SimWorld.AdvanceSteps(ref world, default, 1, Dt);
            int nEv = world.Events.Drain(events);
            int rwrEvents = 0;
            for (int i = 0; i < nEv; i++)
            {
                if (events[i].Code == EventCode.RwrDetected)
                {
                    rwrEvents++;
                }
            }

            totalRwrEvents += rwrEvents;
            if (rwrEvents > 0)
            {
                emittingTicksWithEvents++;
            }

            if (rwrEvents > maxSingleTickRwrEvents)
            {
                maxSingleTickRwrEvents = rwrEvents;
            }
        }

        // One search period (8 ticks at 120 Hz / 15 Hz) emits every radar once;
        // stagger spreads the count*(count-1) intercepts over several ticks.
        Assert.Equal(count * (count - 1), totalRwrEvents);
        Assert.True(emittingTicksWithEvents > 1, "Expected staggered radar search emissions across multiple ticks.");
        Assert.True(maxSingleTickRwrEvents < count * (count - 1), "Expected no synchronized full RWR burst.");
        Assert.Equal(0UL, world.Events.DroppedEventCount);
    }

    [Fact]
    public void PendingEventsOverflowPreservesFifoEventOrder()
    {
        string airYaml = File.ReadAllText(Path.Combine(AppContext.BaseDirectory, "FlightFixtures", "air.yaml"));
        string basePlane = File.ReadAllText(Path.Combine(AppContext.BaseDirectory, "FlightFixtures", "synthetic-airframe.yaml"));
        string platformYaml = basePlane + "\nrcs:\n  nose_m2: 2.0\n  beam_m2: 10.0\n  tail_m2: 4.0\nsensor_mounts:\n  - kind: radar\n    asset: sensors/radar.simdef\n    offset_body_m: [4.0, 0.0, 0.0]\n  - kind: rwr\n    asset: sensors/rwr.simdef\n    offset_body_m: [-2.0, 0.0, 0.5]\n";

        SimDefSet assets = SimDef.Load(new Dictionary<string, ReadOnlyMemory<byte>>
        {
            ["air.simdef"] = ConfigBaker.Bake(airYaml),
            ["sensors/radar.simdef"] = ConfigBaker.Bake(BuildRadarYaml(true)),
            ["sensors/rwr.simdef"] = ConfigBaker.Bake(RwrYaml),
            ["platform.simdef"] = ConfigBaker.Bake(platformYaml),
        });
        assets.VerifySensorMounts();

        const int count = 130;
        SimWorld world = SimWorld.CreateMultiBody(Dt, 707UL, count, 30000, assets.ConfigSetHash);
        for (int i = 0; i < count; i++)
        {
            double angle = (2.0 * Math.PI * i) / count;
            double x = 2000.0 * Math.Cos(angle);
            double y = 2000.0 * Math.Sin(angle);
            double yaw = angle + Math.PI;
            Quatd q = new(Math.Cos(yaw * 0.5), 0.0, 0.0, Math.Sin(yaw * 0.5));
            EntityHandle h = world.SpawnAirframe(
                assets,
                "platform.simdef",
                "air.simdef",
                null,
                new FlightState(new Vec3d(x, y, 5000.0), new Vec3d(200.0 * Math.Cos(yaw), 200.0 * Math.Sin(yaw), 0.0), q, default),
                faction: (byte)((i % 2) + 1));
            world.SetRadarCommand(h, new RadarCommand { PowerOn = true, Mode = RfRadarMode.Rws, AzimuthHalfWidthRad = Math.PI * 0.5 });
        }

        // Force all radars into the same search phase to exercise pending-event overflow FIFO ordering.
        var apertureField = typeof(SimWorld).GetField("slotApertureStates", System.Reflection.BindingFlags.NonPublic | System.Reflection.BindingFlags.Instance)!;
        var apertureStates = (ApertureState[])apertureField.GetValue(world)!;
        for (int i = 0; i < apertureStates.Length; i++)
        {
            apertureStates[i] = apertureStates[i] with { SearchAccumS = 0.0 };
        }

        CausalEvent[] events = new CausalEvent[30000];
        bool sawFullBurst = false;
        for (int step = 0; step < 20; step++)
        {
            SimWorld.AdvanceSteps(ref world, default, 1, Dt);
            int nEv = world.Events.Drain(events);
            if (nEv > 0)
            {
                Assert.Equal(count * (count - 1), nEv);
                uint prevSubj = 0;
                for (int i = 0; i < nEv; i++)
                {
                    Assert.Equal(EventCode.RwrDetected, events[i].Code);
                    Assert.True(events[i].Subject.Index >= prevSubj, $"Out-of-order FIFO event at index {i}: {events[i].Subject.Index} < {prevSubj}");
                    prevSubj = events[i].Subject.Index;
                }

                sawFullBurst = true;
                break;
            }
        }

        Assert.True(sawFullBurst);
        Assert.Equal(0UL, world.Events.DroppedEventCount);
    }
}
