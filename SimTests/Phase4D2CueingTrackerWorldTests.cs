using System;
using System.IO;
using SimCli;
using SimCore;
using SimCore.Contracts;
using Xunit;

namespace SimTests;

public sealed class Phase4D2CueingTrackerWorldTests
{
    private static readonly Quatd IdentityQuat = new(0.0, 0.0, 0.0, 1.0);

    private static ApertureConfig MakeMsaAperture() => new()
    {
        Steering = RfSteeringKind.Msa,
        AngleTracker = RfAngleTrackerKind.Monopulse,
        Antenna = new RfAntennaPattern
        {
            MainlobeGainLin = 1000.0,
            HalfBeamwidthRad = 0.015,
            SidelobeGainLin = 1.0,
        },
        AzimuthHalfWidthRad = Math.PI / 3.0,
        ElevationHalfWidthRad = Math.PI / 6.0,
        BarCount = 3,
        MechanicalSlewRateRadps = 2.0,
        DwellBudgetSPerSec = 1.0,
        TotalTrModules = 1000,
        NominalDwellS = 0.005,
        RamDwellS = 0.002,
        SearchRateHz = 5.0,
        TrackRateHz = 10.0,
        TerminalSttRateHz = 20.0,
    };

    private static TrackerConfig MakeImmConfig() => new()
    {
        InitM = 2,
        InitN = 3,
        CoastThresholdS = 2.0,
        DropThresholdS = 5.0,
        GateGamma = 25.0,
        DefaultAngleRangeM = 30_000.0,
        AccelDecayTauS = 1.5,
        MaxTracks = 16,
        Kind = RadarTrackerKind.ImmKalman,
        Imm = new ImmModelParams
        {
            CvProcessNoiseM2ps3 = 2.0,
            CaProcessNoiseM2ps5 = 100.0,
            TransitionCvToCv = 0.96,
            TransitionCaToCa = 0.92,
            InitialVelSigmaMps = 30.0,
            InitialAccelSigmaMps2 = 15.0,
        },
    };

    private static CovMatrix9 DiagCov9(double rx, double ry, double rz, double vVar, double aVar)
    {
        CovMatrix9 p = default;
        p[(0 * 9) + 0] = rx;
        p[(1 * 9) + 1] = ry;
        p[(2 * 9) + 2] = rz;
        p[(3 * 9) + 3] = vVar;
        p[(4 * 9) + 4] = vVar;
        p[(5 * 9) + 5] = vVar;
        p[(6 * 9) + 6] = aVar;
        p[(7 * 9) + 7] = aVar;
        p[(8 * 9) + 8] = aVar;
        return p;
    }

    private static double ProjectPos(in CovMatrix9 p, Vec3d v)
    {
        double sum = 0.0;
        for (int r = 0; r < 3; r++)
        {
            double vr = r == 0 ? v.X : (r == 1 ? v.Y : v.Z);
            for (int c = 0; c < 3; c++)
            {
                double vc = c == 0 ? v.X : (c == 1 ? v.Y : v.Z);
                sum += vr * p[(r * 9) + c] * vc;
            }
        }

        return sum;
    }

    private static void AssertCov9Spd(in CovMatrix9 p)
    {
        for (int k = 0; k < 81; k++)
        {
            Assert.True(double.IsFinite(p[k]));
        }

        for (int r = 0; r < 9; r++)
        {
            for (int c = r + 1; c < 9; c++)
            {
                Assert.True(Math.Abs(p[(r * 9) + c] - p[(c * 9) + r]) <= 1e-8 * (1.0 + Math.Abs(p[(r * 9) + c])));
            }
        }

        Span<double> l = stackalloc double[81];
        for (int i = 0; i < 9; i++)
        {
            for (int j = 0; j <= i; j++)
            {
                double sum = p[(i * 9) + j];
                for (int k = 0; k < j; k++)
                {
                    sum -= l[(i * 9) + k] * l[(j * 9) + k];
                }

                if (i == j)
                {
                    Assert.True(sum > 0.0 && double.IsFinite(sum), "CovMatrix9 must be strictly SPD.");
                    l[(i * 9) + i] = Math.Sqrt(sum);
                }
                else
                {
                    l[(i * 9) + j] = sum / l[(j * 9) + j];
                }
            }
        }
    }

    [Fact]
    public void CrossDomainCueingBuildsNarrowBasketForIrstWideForRwrAndNarrowGateForPromotedTrack()
    {
        ApertureConfig aperture = MakeMsaAperture();
        var pool = new BearingTrackPool(8);

        // 1. 2D IRST bearing-only track -> narrow angular basket, FullInstrumentedRange = true.
        var irstObs = new BearingStrobeObservation
        {
            ShipId = 1,
            ShipPosM = new Vec3d(0, 0, 5000),
            AzRad = 0.1,
            ElRad = 0.05,
            AzSigmaRad = 0.0005,
            ElSigmaRad = 0.0005,
            Mask = MeasurementMask.Azimuth | MeasurementMask.Elevation,
            Domain = SensorDomain.Irst,
            BandMask = 0x0C,
            TimestampS = 1.0,
        };
        int irstIdx = pool.Update(in irstObs, 100U);
        BearingTrack irstTrk = pool.AsSpan()[irstIdx];
        Assert.False(irstTrk.HasValidRange);
        Assert.Equal(0.0, irstTrk.RangeM);

        DwellRequest irstReq = CrossDomainCueing.BuildDwellRequest(
            in irstTrk, irstObs.ShipPosM, IdentityQuat, in aperture, RfRadarMode.Stt,
            minInstrumentedRangeM: 500.0, maxInstrumentedRangeM: 120_000.0);
        Assert.True(irstReq.FullInstrumentedRange);
        Assert.True(irstReq.RangeGate.FullInstrumentedRange);
        Assert.Equal(500.0, irstReq.MinRangeM);
        Assert.Equal(120_000.0, irstReq.MaxRangeM);
        Assert.Equal(aperture.Antenna.HalfBeamwidthRad, irstReq.AzimuthHalfWidthRad, 12);
        Assert.Equal(aperture.Antenna.HalfBeamwidthRad, irstReq.ElevationHalfWidthRad, 12);

        // 2. 1D RWR strobe (5 deg sigma, no elevation) -> wide azimuth + full elevation, FullInstrumentedRange = true.
        double rwrSigma = 5.0 * Math.PI / 180.0;
        var rwrObs = new BearingStrobeObservation
        {
            ShipId = 1,
            ShipPosM = new Vec3d(0, 0, 5000),
            AzRad = 0.0,
            ElRad = 0.0,
            AzSigmaRad = rwrSigma,
            ElSigmaRad = 0.0,
            Mask = MeasurementMask.Azimuth,
            Domain = SensorDomain.Rwr,
            BandMask = 0x10,
            FrequencyHz = 9.5e9,
            FrequencySigmaHz = 1e6,
            PriS = 0.001,
            TimestampS = 1.0,
        };
        int rwrIdx = pool.Update(in rwrObs, 100U);
        BearingTrack rwrTrk = pool.AsSpan()[rwrIdx];
        DwellRequest rwrReq = CrossDomainCueing.BuildDwellRequest(in rwrTrk, rwrObs.ShipPosM, IdentityQuat, in aperture, RfRadarMode.Stt);
        Assert.True(rwrReq.FullInstrumentedRange);
        Assert.Equal(Math.Min(aperture.AzimuthHalfWidthRad, 6.0 * rwrSigma), rwrReq.AzimuthHalfWidthRad, 12);
        Assert.Equal(aperture.ElevationHalfWidthRad, rwrReq.ElevationHalfWidthRad, 12);

        // 3. Promoted nominal Track3D -> narrow range gate R +/- 3 sigma_R.
        Track3D nominal = new()
        {
            TrackId = 42,
            Valid = true,
            State = TrackLifecycleState.Firm,
            Confidence = TrackConfidence.Nominal,
            SourceDomain = SensorDomain.Radar,
            MeasurementMask = MeasurementMask.Range | MeasurementMask.Azimuth | MeasurementMask.Elevation,
            HasValidRange = true,
            HasAcceleration = true,
            PositionM = new Vec3d(10_000.0, 0.0, 0.0),
            VelocityMps = new Vec3d(-100.0, 0.0, 0.0),
            Covariance = DiagCov9(2500.0, 100.0, 100.0, 100.0, 10.0),
            TimestampS = 1.0,
        };
        DwellRequest rangedReq = CrossDomainCueing.BuildDwellRequest(in nominal, default, IdentityQuat, in aperture, RfRadarMode.Stt);
        Assert.False(rangedReq.FullInstrumentedRange);
        Assert.False(rangedReq.RangeGate.FullInstrumentedRange);
        Assert.Equal(10_000.0, rangedReq.RangeGate.CenterRangeM, 9);
        Assert.Equal(150.0, rangedReq.RangeGate.HalfWidthM, 9);
        Assert.Equal(9_850.0, rangedReq.RangeGate.MinRangeM, 9);
        Assert.Equal(10_150.0, rangedReq.RangeGate.MaxRangeM, 9);

        // 4. Ghost-ambiguous ranged Track3D -> FullInstrumentedRange = true, weapon binding blocked.
        Track3D ghost = nominal with { Confidence = TrackConfidence.TentativeGhostAmbiguous, TrackId = 43 };
        DwellRequest ghostReq = CrossDomainCueing.BuildDwellRequest(in ghost, default, IdentityQuat, in aperture, RfRadarMode.Stt);
        Assert.True(ghostReq.FullInstrumentedRange);
        Assert.True(ghostReq.RangeGate.FullInstrumentedRange);

        TrackerConfig cfg = MakeImmConfig();
        TrackSlot[] slots = new TrackSlot[4];
        TrackerAndFusion.WriteTrack3D(ref slots[0], in ghost, in cfg, 100U);
        OrdnanceTrackEstimate est = TrackerAndFusion.QueryOrdnanceTrackEstimate(slots, 43U, 1.0, in cfg);
        Assert.False(est.Valid);
        var basket = new SeekerAcquisitionBasket(ghost.PositionM, ghost.VelocityMps, 50_000.0, 0.5, 1.0);
        Assert.Equal(0U, TrackerAndFusion.SelectBasketTrack(slots, 1.0, default, in basket, in cfg));
    }

    [Fact]
    public void ApertureSchedulerEmitsScheduledDwellCarryingCueBasketParameters()
    {
        ApertureConfig aperture = MakeMsaAperture();
        ApertureState state = default;
        var cue = new Track3D
        {
            TrackId = 9,
            Valid = true,
            State = TrackLifecycleState.Firm,
            Confidence = TrackConfidence.Nominal,
            HasValidRange = true,
            HasAcceleration = true,
            PositionM = new Vec3d(20_000.0, 0.0, 0.0),
            Covariance = DiagCov9(900.0, 400.0, 400.0, 100.0, 10.0),
            TimestampS = 0.0,
        };
        DwellRequest req = CrossDomainCueing.BuildDwellRequest(in cue, default, IdentityQuat, in aperture, RfRadarMode.Stt, priority: 220, desiredRateHz: 20.0);
        DwellRequest[] requests = [req];
        ScheduledDwell[] dwells = new ScheduledDwell[2];

        int emitted = ApertureScheduler.Step(in aperture, ref state, requests, default, IdentityQuat, 0.05, dwells);
        Assert.Equal(1, emitted);
        Assert.Equal(req.AzimuthHalfWidthRad, dwells[0].AzimuthHalfWidthRad, 12);
        Assert.Equal(req.ElevationHalfWidthRad, dwells[0].ElevationHalfWidthRad, 12);
        Assert.Equal(req.FullInstrumentedRange, dwells[0].FullInstrumentedRange);
        Assert.Equal(req.RangeGate, dwells[0].RangeGate);
    }

    [Fact]
    public void BearingOnlyUpdateOnPromotedTrackContractsCrossRangeWhilePreservingRadialVariance()
    {
        TrackerConfig cfg = MakeImmConfig();
        Vec3d sensorPos = new(0.0, 0.0, 0.0);
        Vec3d pos = new(10_000.0, 0.0, 1_000.0);
        double range = Math.Sqrt((pos.X * pos.X) + (pos.Y * pos.Y) + (pos.Z * pos.Z));
        Vec3d u = new(pos.X / range, pos.Y / range, pos.Z / range);
        double az = Math.Atan2(pos.Y, pos.X);
        double el = Math.Atan2(pos.Z, Math.Sqrt((pos.X * pos.X) + (pos.Y * pos.Y)));
        Vec3d eAz = new(-Math.Sin(az), Math.Cos(az), 0.0);

        Track3D initial = new()
        {
            TrackId = 7,
            Valid = true,
            State = TrackLifecycleState.Firm,
            Confidence = TrackConfidence.Nominal,
            SourceDomain = SensorDomain.Radar,
            MeasurementMask = MeasurementMask.Range | MeasurementMask.Azimuth | MeasurementMask.Elevation,
            HasValidRange = true,
            HasAcceleration = true,
            PositionM = pos,
            VelocityMps = new Vec3d(100.0, 0.0, 0.0),
            Covariance = DiagCov9(1_600.0, 90_000.0, 90_000.0, 900.0, 100.0),
            TimestampS = 0.0,
        };

        TrackSlot slot = default;
        TrackerAndFusion.WriteTrack3D(ref slot, in initial, in cfg, 0U);
        Track3D before = TrackerAndFusion.QueryTrack3D(in slot, in cfg, 0.0, 0U);
        double radialBefore = ProjectPos(in before.Covariance, u);
        double crossBefore = ProjectPos(in before.Covariance, eAz);

        Assert.True(TrackerAndFusion.ApplyBearingOnlyUpdate(
            ref slot, sensorPos, az, el, hasElevation: true, azSigmaRad: 0.0005, elSigmaRad: 0.0005, timeS: 0.0, in cfg));

        Track3D after = TrackerAndFusion.QueryTrack3D(in slot, in cfg, 0.0, 0U);
        double radialAfter = ProjectPos(in after.Covariance, u);
        double crossAfter = ProjectPos(in after.Covariance, eAz);

        Assert.True(Math.Abs(radialAfter - radialBefore) <= 1e-9 * Math.Max(1.0, radialBefore),
            $"Radial variance drifted: before={radialBefore} after={radialAfter}");
        Assert.True(crossAfter < crossBefore * 0.1,
            $"Cross-range variance should contract sharply: before={crossBefore} after={crossAfter}");
        AssertCov9Spd(in after.Covariance);

        // Unpromoted / angle-only slot or non-IMM tracker must return false without mutation.
        TrackSlot empty = default;
        Assert.False(TrackerAndFusion.ApplyBearingOnlyUpdate(ref empty, sensorPos, az, el, true, 0.001, 0.001, 0.0, in cfg));
        Assert.Equal(TrackLifecycleState.Dropped, empty.State);

        TrackerConfig alphaBeta = cfg with { Kind = RadarTrackerKind.AlphaBeta };
        Assert.False(TrackerAndFusion.ApplyBearingOnlyUpdate(ref slot, sensorPos, az, el, true, 0.001, 0.001, 0.0, in alphaBeta));
    }

    internal static SimDefSet BuildFusionWorldAssets()
    {
        string tempDir = Path.Combine(Path.GetTempPath(), $"skydwell_4d2_{Guid.NewGuid():N}");
        Directory.CreateDirectory(tempDir);
        try
        {
            string airYaml = File.ReadAllText(Path.Combine(AppContext.BaseDirectory, "FlightFixtures", "air.yaml"));
            string basePlane = File.ReadAllText(Path.Combine(AppContext.BaseDirectory, "FlightFixtures", "synthetic-airframe.yaml"));

            string fighterYaml = basePlane + """

                rcs:
                  nose_m2: 2.0
                  beam_m2: 10.0
                  tail_m2: 4.0
                thermal_source:
                  profile: default_aircraft
                sensor_mounts:
                  - kind: radar
                    asset: radar.simdef
                    offset_body_m: [4.0, 0.0, 0.0]
                  - kind: irst
                    asset: irst.simdef
                    offset_body_m: [2.0, 0.0, -0.4]
                  - kind: rwr
                    asset: rwr.simdef
                    offset_body_m: [-2.0, 0.0, 0.4]
                """;

            string targetYaml = basePlane + """

                rcs:
                  nose_m2: 5.0
                  beam_m2: 20.0
                  tail_m2: 8.0
                thermal_source:
                  profile: default_aircraft
                sensor_mounts:
                  - kind: radar
                    asset: radar.simdef
                    offset_body_m: [4.0, 0.0, 0.0]
                """;

            // Radar-less sensorless relay/transport airframe for Link-16 relay and SA receipt tests.
            string relayYaml = basePlane + """

                rcs:
                  nose_m2: 2.0
                  beam_m2: 10.0
                  tail_m2: 4.0
                thermal_source:
                  profile: default_aircraft
                """;

            // Radar-less single-ship ISR platform: IRST + RWR only, no fire-control radar.
            string sensorOnlyYaml = basePlane + """

                rcs:
                  nose_m2: 2.0
                  beam_m2: 10.0
                  tail_m2: 4.0
                thermal_source:
                  profile: default_aircraft
                sensor_mounts:
                  - kind: irst
                    asset: irst.simdef
                    offset_body_m: [0.0, 0.0, 0.0]
                  - kind: rwr
                    asset: rwr.simdef
                    offset_body_m: [-2.0, 0.0, 0.4]
                """;

            // Radar + LRF IRST platform. The IRST is co-located with the platform body origin so
            // world-bearing tests can verify FRD->ENU conversion directly against geometry.
            string fighterLrfYaml = basePlane + """

                rcs:
                  nose_m2: 2.0
                  beam_m2: 10.0
                  tail_m2: 4.0
                thermal_source:
                  profile: default_aircraft
                sensor_mounts:
                  - kind: radar
                    asset: radar.simdef
                    offset_body_m: [4.0, 0.0, 0.0]
                  - kind: irst
                    asset: irst_lrf.simdef
                    offset_body_m: [0.0, 0.0, 0.0]
                  - kind: rwr
                    asset: rwr.simdef
                    offset_body_m: [-2.0, 0.0, 0.4]
                """;

            string esmYaml = basePlane + """

                rcs:
                  nose_m2: 2.0
                  beam_m2: 10.0
                  tail_m2: 4.0
                thermal_source:
                  profile: default_aircraft
                sensor_mounts:
                  - kind: rwr
                    asset: esm_lband.simdef
                    offset_body_m: [-2.0, 0.0, 0.4]
                """;

            string esmXBandYaml = basePlane + """

                rcs:
                  nose_m2: 2.0
                  beam_m2: 10.0
                  tail_m2: 4.0
                thermal_source:
                  profile: default_aircraft
                sensor_mounts:
                  - kind: rwr
                    asset: rwr.simdef
                    offset_body_m: [-2.0, 0.0, 0.4]
                """;

            string esmDetunedYaml = basePlane + """

                rcs:
                  nose_m2: 2.0
                  beam_m2: 10.0
                  tail_m2: 4.0
                thermal_source:
                  profile: default_aircraft
                sensor_mounts:
                  - kind: rwr
                    asset: esm_lband_detuned.simdef
                    offset_body_m: [-2.0, 0.0, 0.4]
                """;

            const string radarYaml = """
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
                  eccm_flags: [slb, slc]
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
                  eccm_flags: [slb, slc]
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
                  init_m: 1
                  init_n: 1
                  coast_threshold_s: 2.0
                  drop_threshold_s: 9.0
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

            const string irstYaml = """
                role: irst
                has_lrf: false
                search_frame_period_s: 1.5
                stt_rate_hz: 20.0
                sensitivity_threshold_wm2: 1e-12
                """;

            const string irstLrfYaml = """
                role: irst
                has_lrf: true
                search_frame_period_s: 1.5
                stt_rate_hz: 20.0
                sensitivity_threshold_wm2: 1e-12
                """;

            const string rwrYaml = """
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

            // Ku-band (15 GHz) RWR used by the MADL/IFDL LPI enemy receiver. Its sensitivity is
            // deliberately low enough that an on-axis MADL emitter at ~6 km is detectable while
            // the directional/LPI gate still has to be the reason an off-axis emitter is not.
            const string rwrKuYaml = """
                role: rwr
                receiver:
                  role: one_way_intercept
                  passband: ku
                  coherence: non_coherent
                  angle_tracker: monopulse
                  steering: esa
                  polarization: horizontal
                  center_frequency_hz: 15000000000.0
                  bandwidth_hz: 2000000000.0
                  noise_figure_lin: 3.0
                  min_detectable_signal_w: 1e-12
                  system_loss_lin: 1.2
                  antenna:
                    mainlobe_gain_lin: 4.0
                    sidelobe_gain_lin: 1.0
                    half_beamwidth_rad: 3.141592653589793
                """;

            string fighterKuRwrYaml = basePlane + """

                rcs:
                  nose_m2: 2.0
                  beam_m2: 10.0
                  tail_m2: 4.0
                sensor_mounts:
                  - kind: rwr
                    asset: rwr_ku.simdef
                    offset_body_m: [0.0, 0.0, 0.0]
                """;

            const string esmLBandYaml = """
                role: rwr
                receiver:
                  role: one_way_intercept
                  passband: l
                  coherence: non_coherent
                  angle_tracker: monopulse
                  steering: esa
                  polarization: horizontal
                  center_frequency_hz: 1000000000.0
                  bandwidth_hz: 500000000.0
                  noise_figure_lin: 3.0
                  min_detectable_signal_w: 1e-11
                  system_loss_lin: 1.2
                  antenna:
                    mainlobe_gain_lin: 4.0
                    sidelobe_gain_lin: 1.0
                    half_beamwidth_rad: 3.141592653589793
                """;

            // Same L-band passband as esm_lband, but tuned to 1.3 GHz +/- 250 MHz (1.05-1.55 GHz),
            // which excludes Link-16's 1.0 GHz carrier despite sharing the coarse L passband.
            const string esmLBandDetunedYaml = """
                role: rwr
                receiver:
                  role: one_way_intercept
                  passband: l
                  coherence: non_coherent
                  angle_tracker: monopulse
                  steering: esa
                  polarization: horizontal
                  center_frequency_hz: 1300000000.0
                  bandwidth_hz: 500000000.0
                  noise_figure_lin: 3.0
                  min_detectable_signal_w: 1e-11
                  system_loss_lin: 1.2
                  antenna:
                    mainlobe_gain_lin: 4.0
                    sidelobe_gain_lin: 1.0
                    half_beamwidth_rad: 3.141592653589793
                """;

            File.WriteAllText(Path.Combine(tempDir, "air.yaml"), airYaml);
            File.WriteAllText(Path.Combine(tempDir, "fighter.yaml"), fighterYaml);
            File.WriteAllText(Path.Combine(tempDir, "target.yaml"), targetYaml);
            File.WriteAllText(Path.Combine(tempDir, "relay.yaml"), relayYaml);
            File.WriteAllText(Path.Combine(tempDir, "sensor_only.yaml"), sensorOnlyYaml);
            File.WriteAllText(Path.Combine(tempDir, "fighter_lrf.yaml"), fighterLrfYaml);
            File.WriteAllText(Path.Combine(tempDir, "esm.yaml"), esmYaml);
            File.WriteAllText(Path.Combine(tempDir, "esm_x.yaml"), esmXBandYaml);
            File.WriteAllText(Path.Combine(tempDir, "esm_detuned.yaml"), esmDetunedYaml);
            File.WriteAllText(Path.Combine(tempDir, "radar.yaml"), radarYaml);
            File.WriteAllText(Path.Combine(tempDir, "irst.yaml"), irstYaml);
            File.WriteAllText(Path.Combine(tempDir, "irst_lrf.yaml"), irstLrfYaml);
            File.WriteAllText(Path.Combine(tempDir, "rwr.yaml"), rwrYaml);
            File.WriteAllText(Path.Combine(tempDir, "rwr_ku.yaml"), rwrKuYaml);
            File.WriteAllText(Path.Combine(tempDir, "fighter_ku_rwr.yaml"), fighterKuRwrYaml);
            File.WriteAllText(Path.Combine(tempDir, "esm_lband.yaml"), esmLBandYaml);
            File.WriteAllText(Path.Combine(tempDir, "esm_lband_detuned.yaml"), esmLBandDetunedYaml);
            return ConfigBaker.VerifyDirectory(tempDir);
        }
        finally
        {
            Directory.Delete(tempDir, recursive: true);
        }
    }

    private static void PopulateFusionWorld(
        SimWorld world,
        SimDefSet assets,
        out EntityHandle shipA,
        out EntityHandle shipB,
        out EntityHandle shipC,
        out EntityHandle target)
    {
        Quatd faceNorth = FrameRotation.BodyToWorld(Math.PI * 0.5, 0.0, 0.0);
        Quatd faceSouth = FrameRotation.BodyToWorld(-Math.PI * 0.5, 0.0, 0.0);

        var initA = new FlightState(new Vec3d(-6_000.0, 0.0, 5_000.0), new Vec3d(0.0, 200.0, 0.0), faceNorth, default);
        var initB = new FlightState(new Vec3d(6_000.0, 0.0, 5_000.0), new Vec3d(0.0, 200.0, 0.0), faceNorth, default);
        var initC = new FlightState(new Vec3d(0.0, -3_000.0, 5_000.0), new Vec3d(0.0, 200.0, 0.0), faceNorth, default);
        var initT = new FlightState(new Vec3d(0.0, 15_000.0, 5_000.0), new Vec3d(0.0, -150.0, 0.0), faceSouth, default);

        shipA = world.SpawnAirframe(assets, "fighter.simdef", "air.simdef", null, in initA, faction: 1);
        shipB = world.SpawnAirframe(assets, "fighter.simdef", "air.simdef", null, in initB, faction: 1);
        shipC = world.SpawnAirframe(assets, "fighter.simdef", "air.simdef", null, in initC, faction: 1);
        target = world.SpawnAirframe(assets, "target.simdef", "air.simdef", null, in initT, faction: 2);

        DatalinkSpec link16 = DatalinkKernel.ForKind(DatalinkKind.Link16) with { CadenceS = 0.25, LatencyS = 0.05 };
        world.SetDatalink(shipA, link16);
        world.SetDatalink(shipB, link16);
        world.SetDatalink(shipC, link16);

        world.SetRadarCommand(shipA, new RadarCommand { PowerOn = true, Mode = RfRadarMode.Rws });
        world.SetRadarCommand(shipB, new RadarCommand { PowerOn = true, Mode = RfRadarMode.Rws });
        world.SetRadarCommand(shipC, new RadarCommand { PowerOn = true, Mode = RfRadarMode.Rws });
        world.SetRadarCommand(target, new RadarCommand { PowerOn = true, Mode = RfRadarMode.Rws });

        world.SetCrossDomainCueing(shipA, true);
        world.SetCrossDomainCueing(shipB, true);
        world.SetCrossDomainCueing(shipC, true);

        world.SetIrstCommand(shipA, new IrstCommand { Mode = IrstMode.Stt, CueDirectionWorld = SimMath.SafeNormalize(new Vec3d(6_000.0, 15_000.0, 0.0)) });
        world.SetIrstCommand(shipB, new IrstCommand { Mode = IrstMode.Stt, CueDirectionWorld = SimMath.SafeNormalize(new Vec3d(-6_000.0, 15_000.0, 0.0)) });
        world.SetIrstCommand(shipC, new IrstCommand { Mode = IrstMode.Stt, CueDirectionWorld = new Vec3d(0.0, 1.0, 0.0) });
    }

    [Fact]
    public void SimWorldFusionRunsZeroAllocWithTwinDeterminismCloneAndSnapshotParity()
    {
        SimDefSet assets = BuildFusionWorldAssets();
        const double dt = 0.01;
        SimWorld worldA = SimWorld.CreateMultiBody(dt, 1337UL, 16, 128, assets.ConfigSetHash);
        SimWorld worldB = SimWorld.CreateMultiBody(dt, 1337UL, 16, 128, assets.ConfigSetHash);
        PopulateFusionWorld(worldA, assets, out EntityHandle aA, out EntityHandle bA, out EntityHandle cA, out _);
        PopulateFusionWorld(worldB, assets, out _, out _, out _, out _);

        PlayerInput input = new() { ThrottleLin = 0.7 };
        bool sawTriangulated = false;
        Track3D[] triScratch = new Track3D[8];
        int warmTicks = 200;
        for (int i = 0; i < warmTicks; i++)
        {
            SimWorld.AdvanceSteps(ref worldA, in input, 1, dt);
            SimWorld.AdvanceSteps(ref worldB, in input, 1, dt);
            if (worldA.GetTriangulatedTracks(triScratch) > 0)
            {
                sawTriangulated = true;
            }
        }

        int gen0Before = GC.CollectionCount(0);
        long allocBefore = GC.GetAllocatedBytesForCurrentThread();
        for (int i = 0; i < 1000; i++)
        {
            SimWorld.AdvanceSteps(ref worldA, in input, 1, dt);
            if (worldA.GetTriangulatedTracks(triScratch) > 0)
            {
                sawTriangulated = true;
            }
        }

        long allocDelta = GC.GetAllocatedBytesForCurrentThread() - allocBefore;
        int gen0Delta = GC.CollectionCount(0) - gen0Before;
        Assert.Equal(0L, allocDelta);
        Assert.Equal(0, gen0Delta);

        // Advance twin to matching tick 1200.
        SimWorld.AdvanceSteps(ref worldB, in input, 1000, dt);

        Span<byte> hashA = stackalloc byte[32];
        Span<byte> hashB = stackalloc byte[32];
        SimWorld.ComputeStateHash(in worldA, hashA);
        SimWorld.ComputeStateHash(in worldB, hashB);
        Assert.True(hashA.SequenceEqual(hashB), "Twin multi-body fusion worlds must produce bit-identical state hashes.");

        // Confirm bearing tracks, triangulation, and datalink OOSM/Fast CI genuinely ran.
        int activeBearing = 0;
        ReadOnlySpan<BearingTrack> bearingA = worldA.GetBearingTracks(aA);
        for (int i = 0; i < bearingA.Length; i++)
        {
            if (bearingA[i].State != TrackLifecycleState.Dropped)
            {
                activeBearing++;
            }
        }

        Assert.True(activeBearing > 0, "Expected active bearing tracks on ship A.");
        Assert.True(sawTriangulated, "Expected multi-ship blind triangulation to emit tracks.");

        Assert.True(worldA.TryGetDatalinkState(aA, out DatalinkState dsA));
        Assert.True(worldA.TryGetDatalinkState(bA, out DatalinkState dsB));
        Assert.True(worldA.TryGetDatalinkState(cA, out DatalinkState dsC));
        Assert.True(dsA.PacketsSent + dsB.PacketsSent + dsC.PacketsSent > 0U, "Expected datalink packets sent.");
        Assert.True(dsA.PacketsReceived + dsB.PacketsReceived + dsC.PacketsReceived > 0U, "Expected datalink packets received.");
        Assert.True(dsA.PacketsFused + dsB.PacketsFused + dsC.PacketsFused > 0U, "Expected OOSM/Fast CI packets fused.");

        // CloneForScratch isolation parity.
        SimWorld scratch = SimWorld.CreateMultiBody(dt, 0UL, 16, 128, assets.ConfigSetHash);
        SimWorld.CloneForScratch(in worldA, ref scratch);
        Span<byte> hashScratch = stackalloc byte[32];
        SimWorld.ComputeStateHash(in scratch, hashScratch);
        Assert.True(hashA.SequenceEqual(hashScratch));

        SimWorld.AdvanceSteps(ref scratch, in input, 10, dt);
        Span<byte> hashAAfterScratch = stackalloc byte[32];
        SimWorld.ComputeStateHash(in worldA, hashAAfterScratch);
        Assert.True(hashA.SequenceEqual(hashAAfterScratch), "Advancing scratch clone must not mutate live world.");

        SimWorld.AdvanceSteps(ref worldA, in input, 10, dt);
        SimWorld.ComputeStateHash(in worldA, hashA);
        SimWorld.ComputeStateHash(in scratch, hashScratch);
        Assert.True(hashA.SequenceEqual(hashScratch));

        // Snapshot capture/restore parity (schema version remains 18).
        SimSnapshot snapshot = SimWorld.CaptureSnapshot(in worldA);
        Assert.Equal(18u, snapshot.Header.SchemaVersion);
        SimWorld restored = SimWorld.CreateMultiBody(dt, 0UL, 16, 128, assets.ConfigSetHash);
        Assert.True(SimWorld.TryRestoreSnapshot(in snapshot, ref restored));
        Span<byte> hashRestored = stackalloc byte[32];
        SimWorld.ComputeStateHash(in restored, hashRestored);
        Assert.True(hashA.SequenceEqual(hashRestored));

        SimWorld.AdvanceSteps(ref worldA, in input, 10, dt);
        SimWorld.AdvanceSteps(ref restored, in input, 10, dt);
        SimWorld.ComputeStateHash(in worldA, hashA);
        SimWorld.ComputeStateHash(in restored, hashRestored);
        Assert.True(hashA.SequenceEqual(hashRestored));
    }

    [Fact]
    public void SimWorldFusionApiValidatesHandlesSpecsAndBuffers()
    {
        SimDefSet assets = BuildFusionWorldAssets();
        SimWorld world = SimWorld.CreateMultiBody(0.01, 7UL, 8, 64, assets.ConfigSetHash);
        EntityHandle invalid = EntityHandle.Create(0, 99);
        DatalinkSpec link16 = DatalinkKernel.ForKind(DatalinkKind.Link16);

        Assert.Throws<ArgumentException>(() => world.SetDatalink(invalid, link16));
        Assert.Throws<ArgumentException>(() => world.ClearDatalink(invalid));
        Assert.Throws<ArgumentException>(() => world.SetCrossDomainCueing(invalid, true));

        var init = new FlightState(new Vec3d(0, 0, 5000), new Vec3d(0, 200, 0), IdentityQuat, default);
        EntityHandle fighter = world.SpawnAirframe(assets, "fighter.simdef", "air.simdef", null, in init, faction: 1);
        Assert.Throws<ArgumentNullException>(() => world.SetDatalink(fighter, null!));
        Assert.Throws<ArgumentOutOfRangeException>(() =>
            world.SetDatalink(fighter, DatalinkKernel.ForKind(DatalinkKind.VoiceGciWw2) with { SupportsThreeDimensionalFusion = true }));

        world.SetDatalink(fighter, link16);
        Assert.True(world.TryGetDatalinkState(fighter, out DatalinkState ds));
        Assert.True(ds.Configured);
        world.ClearDatalink(fighter);
        Assert.False(world.TryGetDatalinkState(fighter, out _));
        Assert.Equal(0, world.GetDatalinkPackets(fighter, new DatalinkTrackPacket[4]));
    }

    [Fact]
    public void ApertureSchedulerRejectsInconsistentCueRangeGates()
    {
        ApertureConfig aperture = MakeMsaAperture();
        ApertureState state = default;
        ScheduledDwell[] dwells = new ScheduledDwell[2];
        DwellRequest baseReq = new()
        {
            TargetPosM = new Vec3d(10_000.0, 0.0, 0.0),
            RequestedMode = RfRadarMode.Stt,
            Priority = 200,
            DesiredRateHz = 20.0,
        };

        Assert.Throws<ArgumentOutOfRangeException>(() =>
            ApertureScheduler.Step(in aperture, ref state, [baseReq with { MinRangeM = 500.0, MaxRangeM = 0.0 }], default, IdentityQuat, 0.05, dwells));
        Assert.Throws<ArgumentOutOfRangeException>(() =>
            ApertureScheduler.Step(in aperture, ref state, [baseReq with { FullInstrumentedRange = true, MaxRangeM = 0.0 }], default, IdentityQuat, 0.05, dwells));
        Assert.Throws<ArgumentOutOfRangeException>(() =>
            ApertureScheduler.Step(in aperture, ref state, [baseReq with { RangeGate = new CueRangeGateM(false, 5000.0, 1000.0, 3000.0, 2000.0) }], default, IdentityQuat, 0.05, dwells));
        Assert.Throws<ArgumentOutOfRangeException>(() =>
            ApertureScheduler.Step(in aperture, ref state, [baseReq with { RangeGate = new CueRangeGateM(true, 0.0, 0.0, 0.0, 0.0) }], default, IdentityQuat, 0.05, dwells));
    }

    [Fact]
    public void WorldFusionEnforcesCoalitionConnectivityMadlForEraPayloadsEsmAndCueTargets()
    {
        SimDefSet assets = BuildFusionWorldAssets();
        const double dt = 0.01;
        Quatd faceNorth = FrameRotation.BodyToWorld(Math.PI * 0.5, 0.0, 0.0);
        Quatd faceSouth = FrameRotation.BodyToWorld(-Math.PI * 0.5, 0.0, 0.0);
        PlayerInput input = new() { ThrottleLin = 0.5 };

        // 1. Cross-faction Link-16 nodes must not exchange packets or share bearing strobes.
        SimWorld crossFaction = SimWorld.CreateMultiBody(dt, 99UL, 16, 128, assets.ConfigSetHash);
        EntityHandle blue = crossFaction.SpawnAirframe(assets, "fighter.simdef", "air.simdef", null,
            new FlightState(new Vec3d(-6_000, 0, 5_000), new Vec3d(0, 180, 0), faceNorth, default), faction: 1);
        EntityHandle red = crossFaction.SpawnAirframe(assets, "fighter.simdef", "air.simdef", null,
            new FlightState(new Vec3d(6_000, 0, 5_000), new Vec3d(0, 180, 0), faceNorth, default), faction: 2);
        EntityHandle target = crossFaction.SpawnAirframe(assets, "target.simdef", "air.simdef", null,
            new FlightState(new Vec3d(0, 15_000, 5_000), new Vec3d(0, -150, 0), faceSouth, default), faction: 3);
        DatalinkSpec link16Fast = DatalinkKernel.ForKind(DatalinkKind.Link16) with { CadenceS = 0.1, LatencyS = 0.05 };
        crossFaction.SetDatalink(blue, link16Fast);
        crossFaction.SetDatalink(red, link16Fast);
        crossFaction.SetRadarCommand(blue, new RadarCommand { PowerOn = true, Mode = RfRadarMode.Rws });
        crossFaction.SetRadarCommand(red, new RadarCommand { PowerOn = true, Mode = RfRadarMode.Rws });
        crossFaction.SetRadarCommand(target, new RadarCommand { PowerOn = true, Mode = RfRadarMode.Rws });
        crossFaction.SetIrstCommand(blue, new IrstCommand { Mode = IrstMode.Stt, CueDirectionWorld = SimMath.SafeNormalize(new Vec3d(6_000, 15_000, 0)) });
        crossFaction.SetIrstCommand(red, new IrstCommand { Mode = IrstMode.Stt, CueDirectionWorld = SimMath.SafeNormalize(new Vec3d(-6_000, 15_000, 0)) });

        Track3D[] tri = new Track3D[8];
        bool sawCrossTri = false;
        for (int i = 0; i < 80; i++)
        {
            SimWorld.AdvanceSteps(ref crossFaction, in input, 1, dt);
            if (crossFaction.GetTriangulatedTracks(tri) > 0)
            {
                sawCrossTri = true;
            }
        }

        Assert.False(sawCrossTri, "Opposing factions must never cooperatively triangulate.");
        Assert.True(crossFaction.TryGetDatalinkState(blue, out DatalinkState blueDs));
        Assert.True(crossFaction.TryGetDatalinkState(red, out DatalinkState redDs));
        Assert.Equal(0U, blueDs.PacketsSent);
        Assert.Equal(0U, redDs.PacketsSent);

        // 2. MADL/IFDL: mA and mB face each other so directional MADL packets are genuinely
        //    transmitted. An opposing Ku-band (15 GHz) RWR mEnemy must stay blind off-axis
        //    (directional LPI gate) and detect the same MADL emission on-axis, including a
        //    causal EventCode.RwrDetected event.
        static (bool SawBearing, bool SawEvent, uint SentA, uint SentB) RunMadlScenario(
            SimDefSet assets, ulong seed, double enemyX, double enemyY)
        {
            const double dt = 0.01;
            SimWorld world = SimWorld.CreateMultiBody(dt, seed, 16, 128, assets.ConfigSetHash);
            Quatd east = FrameRotation.BodyToWorld(Math.PI * 0.5, 0.0, 0.0);
            Quatd west = FrameRotation.BodyToWorld(-Math.PI * 0.5, 0.0, 0.0);
            EntityHandle a = world.SpawnAirframe(assets, "fighter.simdef", "air.simdef", null,
                new FlightState(new Vec3d(-6_000, 0, 5_000), default, east, default), faction: 1);
            EntityHandle b = world.SpawnAirframe(assets, "fighter.simdef", "air.simdef", null,
                new FlightState(new Vec3d(6_000, 0, 5_000), default, west, default), faction: 1);
            EntityHandle enemy = world.SpawnAirframe(assets, "fighter_ku_rwr.simdef", "air.simdef", null,
                new FlightState(new Vec3d(enemyX, enemyY, 5_000), default, east, default), faction: 2);
            DatalinkSpec madlFast = DatalinkKernel.ForKind(DatalinkKind.MadlIfdl) with { CadenceS = 0.1, LatencyS = 0.05 };
            world.SetDatalink(a, madlFast);
            world.SetDatalink(b, madlFast);
            world.SetRadarCommand(a, new RadarCommand { PowerOn = true, Mode = RfRadarMode.Rws });
            world.SetRadarCommand(b, new RadarCommand { PowerOn = true, Mode = RfRadarMode.Rws });
            PlayerInput madlInput = new() { ThrottleLin = 0.0 };
            CausalEvent[] events = new CausalEvent[256];
            bool sawBearing = false;
            bool sawEvent = false;
            for (int step = 0; step < 30; step++)
            {
                SimWorld.AdvanceSteps(ref world, in madlInput, 1, dt);
                int n = world.Events.Drain(events);
                for (int e = 0; e < n; e++)
                {
                    if (events[e].Code == EventCode.RwrDetected &&
                        events[e].Subject == enemy &&
                        (events[e].Target == a || events[e].Target == b))
                    {
                        sawEvent = true;
                    }
                }

                ReadOnlySpan<BearingTrack> enemyTracks = world.GetBearingTracks(enemy);
                for (int t = 0; t < enemyTracks.Length; t++)
                {
                    if (enemyTracks[t].State != TrackLifecycleState.Dropped &&
                        enemyTracks[t].Domain == SensorDomain.Rwr &&
                        Math.Abs(enemyTracks[t].FrequencyHz - 15.0e9) < 1.0e6)
                    {
                        sawBearing = true;
                    }
                }
            }

            world.TryGetDatalinkState(a, out DatalinkState dsA);
            world.TryGetDatalinkState(b, out DatalinkState dsB);
            return (sawBearing, sawEvent, dsA.PacketsSent, dsB.PacketsSent);
        }

        (bool sawBearing, bool sawEvent, uint sentA, uint sentB) = RunMadlScenario(assets, 100UL, 0.0, 6_000.0);
        Assert.True(sentA > 0 && sentB > 0, "mA and mB must actually transmit MADL packets for the RWR test to be meaningful.");
        Assert.False(sawBearing, "Off-axis enemy Ku-band RWR must not detect directional LPI MADL emissions.");
        Assert.False(sawEvent, "Off-axis enemy RWR must not receive a causal RwrDetected event from MADL.");

        (bool sawBearingOn, bool sawEventOn, uint sentAOn, uint sentBOn) = RunMadlScenario(assets, 101UL, 0.0, 0.0);
        Assert.True(sentAOn > 0 && sentBOn > 0, "On-axis MADL scenario must transmit packets from both fighters.");
        Assert.True(sawBearingOn, "On-axis enemy Ku-band RWR must detect MADL emissions.");
        Assert.True(sawEventOn, "On-axis enemy RWR must receive a causal RwrDetected event from MADL.");

        // Lone omni Link-16 transmitter (no friendly receiver) still emits an opposing-faction
        // ESM bearing track on a band-compatible L-band RWR, while an X-band-only RWR ignores it.
        SimWorld esmWorld = SimWorld.CreateMultiBody(dt, 101UL, 16, 128, assets.ConfigSetHash);
        EntityHandle lA = esmWorld.SpawnAirframe(assets, "fighter.simdef", "air.simdef", null,
            new FlightState(new Vec3d(-6_000, 0, 5_000), new Vec3d(0, 180, 0), faceNorth, default), faction: 1);
        EntityHandle lTgt = esmWorld.SpawnAirframe(assets, "target.simdef", "air.simdef", null,
            new FlightState(new Vec3d(0, 15_000, 5_000), new Vec3d(0, -150, 0), faceSouth, default), faction: 2);
        EntityHandle lEsm = esmWorld.SpawnAirframe(assets, "esm.simdef", "air.simdef", null,
            new FlightState(new Vec3d(-6_000, 10_000, 5_000), new Vec3d(0, -150, 0), faceSouth, default), faction: 2);
        EntityHandle lEsmX = esmWorld.SpawnAirframe(assets, "esm_x.simdef", "air.simdef", null,
            new FlightState(new Vec3d(-6_000, 10_000, 5_000), new Vec3d(0, -150, 0), faceSouth, default), faction: 2);
        EntityHandle lEsmDetuned = esmWorld.SpawnAirframe(assets, "esm_detuned.simdef", "air.simdef", null,
            new FlightState(new Vec3d(-6_000, 10_000, 5_000), new Vec3d(0, -150, 0), faceSouth, default), faction: 2);
        esmWorld.SetDatalink(lA, link16Fast);
        esmWorld.SetRadarCommand(lA, new RadarCommand { PowerOn = true, Mode = RfRadarMode.Rws });
        esmWorld.SetRadarCommand(lTgt, new RadarCommand { PowerOn = true, Mode = RfRadarMode.Rws });
        bool sawLBandDatalinkEsm = false;
        bool sawLBandOnXBandRwr = false;
        bool sawLBandOnDetunedRwr = false;
        for (int step = 0; step < 250; step++)
        {
            SimWorld.AdvanceSteps(ref esmWorld, in input, 1, dt);
            ReadOnlySpan<BearingTrack> esmTracks = esmWorld.GetBearingTracks(lEsm);
            for (int i = 0; i < esmTracks.Length; i++)
            {
                if (esmTracks[i].State != TrackLifecycleState.Dropped &&
                    esmTracks[i].Domain == SensorDomain.Rwr &&
                    Math.Abs(esmTracks[i].FrequencyHz - link16Fast.CenterFrequencyHz) < 1e6)
                {
                    sawLBandDatalinkEsm = true;
                }
            }

            ReadOnlySpan<BearingTrack> esmXTracks = esmWorld.GetBearingTracks(lEsmX);
            for (int i = 0; i < esmXTracks.Length; i++)
            {
                if (esmXTracks[i].State != TrackLifecycleState.Dropped &&
                    esmXTracks[i].Domain == SensorDomain.Rwr &&
                    Math.Abs(esmXTracks[i].FrequencyHz - link16Fast.CenterFrequencyHz) < 1e6)
                {
                    sawLBandOnXBandRwr = true;
                }
            }

            ReadOnlySpan<BearingTrack> esmDetunedTracks = esmWorld.GetBearingTracks(lEsmDetuned);
            for (int i = 0; i < esmDetunedTracks.Length; i++)
            {
                if (esmDetunedTracks[i].State != TrackLifecycleState.Dropped &&
                    esmDetunedTracks[i].Domain == SensorDomain.Rwr &&
                    Math.Abs(esmDetunedTracks[i].FrequencyHz - link16Fast.CenterFrequencyHz) < 1e6)
                {
                    sawLBandOnDetunedRwr = true;
                }
            }

            if (sawLBandDatalinkEsm && step >= 120)
            {
                break;
            }
        }

        Assert.True(esmWorld.TryGetDatalinkState(lA, out DatalinkState lADs));
        Assert.Equal(0U, lADs.PacketsSent);
        Assert.True(sawLBandDatalinkEsm, "Lone omni Link-16 transmitter must still emit to a band-compatible L-band RWR.");
        Assert.False(sawLBandOnXBandRwr, "X-band-only RWR must not intercept L-band Link-16 transmissions.");
        Assert.False(sawLBandOnDetunedRwr, "Same-passband L-band RWR tuned outside Link-16's 1.0 GHz carrier must not intercept it.");

        // 3. BuildCuedDwellRequests passes default for blind BearingTrack cues and never self-handle.
        DwellRequest[] cued = new DwellRequest[8];
        int cueCount = esmWorld.BuildCuedDwellRequests(
            (int)lA.Index,
            new Vec3d(-6_000, 0, 5_000),
            faceNorth,
            esmWorld.Tick * dt,
            MakeMsaAperture(),
            cued);
        for (int i = 0; i < cueCount; i++)
        {
            Assert.NotEqual(lA, cued[i].Target);
        }

        // 4. VoiceGciWw2 sends quantized SA-only packets (HasValidRange=false, zero vel/acc) and never fuses into 3D IMM.
        SimWorld voiceWorld = SimWorld.CreateMultiBody(dt, 102UL, 16, 128, assets.ConfigSetHash);
        EntityHandle gci = voiceWorld.SpawnAirframe(assets, "fighter.simdef", "air.simdef", null,
            new FlightState(new Vec3d(0, 0, 5_000), new Vec3d(0, 150, 0), faceNorth, default), faction: 1);
        EntityHandle ftr = voiceWorld.SpawnAirframe(assets, "fighter.simdef", "air.simdef", null,
            new FlightState(new Vec3d(5_000, 0, 5_000), new Vec3d(0, 150, 0), faceNorth, default), faction: 1);
        EntityHandle bogey = voiceWorld.SpawnAirframe(assets, "target.simdef", "air.simdef", null,
            new FlightState(new Vec3d(0, 15_000, 5_000), new Vec3d(0, -150, 0), faceSouth, default), faction: 2);
        DatalinkSpec voiceHub = DatalinkKernel.ForKind(DatalinkKind.VoiceGciWw2, DatalinkNodeRole.AwacsGci) with { CadenceS = 0.2, LatencyS = 0.5 };
        DatalinkSpec voiceFtr = DatalinkKernel.ForKind(DatalinkKind.VoiceGciWw2, DatalinkNodeRole.Fighter);
        voiceWorld.SetDatalink(gci, voiceHub);
        voiceWorld.SetDatalink(ftr, voiceFtr);
        voiceWorld.SetRadarCommand(gci, new RadarCommand { PowerOn = true, Mode = RfRadarMode.Rws });
        voiceWorld.SetRadarCommand(bogey, new RadarCommand { PowerOn = true, Mode = RfRadarMode.Rws });
        DatalinkTrackPacket[] pending = new DatalinkTrackPacket[8];
        bool sawVoicePacket = false;
        for (int i = 0; i < 80; i++)
        {
            SimWorld.AdvanceSteps(ref voiceWorld, in input, 1, dt);
            int pc = voiceWorld.GetDatalinkPackets(ftr, pending);
            if (pc > 0)
            {
                sawVoicePacket = true;
                Assert.False(pending[0].HasValidRange);
                Assert.False(pending[0].HasAcceleration);
                Assert.Equal(default, pending[0].VelocityMps);
                Assert.Equal(default, pending[0].AccelerationMps2);
            }
        }

        Assert.True(sawVoicePacket, "AWACS/GCI should queue era-limited VoiceGciWw2 SA packets.");
        Assert.True(voiceWorld.TryGetDatalinkState(ftr, out DatalinkState ftrDs));
        Assert.Equal(0U, ftrDs.PacketsFused);
    }
}
