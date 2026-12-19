using System;
using System.Buffers.Binary;
using System.Collections.Generic;
using System.IO;
using System.Security.Cryptography;
using SimCli;
using SimCore;
using SimCore.Contracts;
using Xunit;

namespace SimTests;

/// <summary>
/// Audit #9 radar tracker tiers: YAML/binary section 20 round-trip and rejection, AlphaBeta and
/// RawBlip kernel behavior, and a mixed-tier SimWorld (WWII Freya/Würzburg raw blips plus a modern
/// IMM AESA) covering snapshot/hash parity, positive-definite covariances and warmed zero allocation.
/// </summary>
public sealed class TrackerTierTests
{
    private const double Dt = 1.0 / 120.0;
    private const double SensorCenterFreqHz = 10.0e9;
    private const int HeaderSize = 20;
    private const int SectionHeaderSize = 12;
    private const int TrackerSectionId = 20;
    private const int MaxTracksSectionId = 18;
    private const int TrackerPayloadBytes = 17;

    private const string AirKey = "standard-atmosphere.simdef";
    private const string TerrainKey = "flat-grass.simdef";
    private const string FreyaKey = "reference/wwii/freya-1940.simdef";
    private const string WurzburgKey = "reference/wwii/wuerzburg-riese-1943.simdef";
    private const string ColdWarFighterKey = "reference/cold-war/mprf-fighter.simdef";
    private const string ModernFighterKey = "reference/modern/aesa-fighter.simdef";
    private const string FreyaTestPlatformKey = "test/reference-radar-platform-freya.simdef";
    private const string WurzburgTestPlatformKey = "test/reference-radar-platform-wurzburg.simdef";

    private const string RadarBodyYaml = """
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
        """;

    private const string LegacyTrackerKeys =
        "  init_m: 3\n" +
        "  init_n: 5\n" +
        "  coast_threshold_s: 2.0\n" +
        "  drop_threshold_s: 5.0\n" +
        "  gate_gamma: 16.0\n" +
        "  default_angle_range_m: 30000.0\n" +
        "  accel_decay_tau_s: 1.5\n";

    private const string DefaultImmBlock =
        "  imm:\n" +
        "    cv_process_noise_m2ps3: 2.0\n" +
        "    ca_process_noise_m2ps5: 25.0\n" +
        "    transition_cv_to_cv: 0.96\n" +
        "    transition_ca_to_ca: 0.92\n" +
        "    initial_vel_sigma_mps: 30.0\n" +
        "    initial_accel_sigma_mps2: 15.0\n";

    private const string CustomImmBlock =
        "  imm:\n" +
        "    cv_process_noise_m2ps3: 5.0\n" +
        "    ca_process_noise_m2ps5: 30.0\n" +
        "    transition_cv_to_cv: 0.95\n" +
        "    transition_ca_to_ca: 0.91\n" +
        "    initial_vel_sigma_mps: 35.0\n" +
        "    initial_accel_sigma_mps2: 12.0\n";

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

    // ---------------------------------------------------------------------
    // YAML and binary section 20 round-trip
    // ---------------------------------------------------------------------

    [Fact]
    public void LegacyImmKalmanOmittedAndExplicitBakeByteIdenticallyWithoutSection20()
    {
        string aesaYaml = File.ReadAllText(Path.Combine(RepoConfigRoot(), "reference", "modern", "aesa-radar.yaml"));
        byte[] legacyPack = ConfigBaker.Bake(aesaYaml);
        Assert.Equal(
            "C839495E399BE4E9BBEB424365B58CD5D9F437AB17DDD2B587A6C1A25EB7CF51",
            Convert.ToHexString(SHA256.HashData(legacyPack)));
        Assert.Equal(-1, FindSectionOffset(legacyPack, TrackerSectionId));

        // Authoring the default tier explicitly must consume the key without emitting section 20.
        string explicitYaml = aesaYaml.Replace("tracker:\n", "tracker:\n  kind: imm_kalman\n", StringComparison.Ordinal);
        Assert.NotEqual(aesaYaml, explicitYaml);
        byte[] explicitPack = ConfigBaker.Bake(explicitYaml);
        Assert.Equal(legacyPack, explicitPack);
        Assert.Equal(-1, FindSectionOffset(explicitPack, TrackerSectionId));

        // Same contract on the synthetic fixture and with the explicit key omitted vs authored.
        byte[] syntheticLegacy = ConfigBaker.Bake(RadarYaml(LegacyTrackerKeys + DefaultImmBlock));
        byte[] syntheticExplicit = ConfigBaker.Bake(RadarYaml("  kind: imm_kalman\n" + LegacyTrackerKeys + DefaultImmBlock));
        Assert.Equal(syntheticLegacy, syntheticExplicit);
        Assert.Equal(-1, FindSectionOffset(syntheticLegacy, TrackerSectionId));

        SimDefSet set = LoadRadar("radar.simdef", explicitPack);
        TrackerConfig tracker = set.Radars["radar.simdef"].Tracker;
        Assert.Equal(RadarTrackerKind.ImmKalman, tracker.Kind);
        Assert.Equal(0.0, tracker.AlphaGain);
        Assert.Equal(0.0, tracker.BetaGain);
        Assert.Equal(2, tracker.InitM);
        Assert.Equal(5, tracker.InitN);
        Assert.Equal(500.0, tracker.GateGamma);
        Assert.Equal(2.0, tracker.Imm.CvProcessNoiseM2ps3);
        Assert.Equal(100.0, tracker.Imm.CaProcessNoiseM2ps5);
        Assert.Equal(50.0, tracker.Imm.InitialVelSigmaMps);
        Assert.Equal(TrackerConfig.DefaultMaxTracks, tracker.ResolveMaxTracks());
        TrackerAndFusion.ValidateConfig(in tracker);
    }

    [Fact]
    public void AlphaBetaDefaultAndCustomGainsRoundTripWithOmittedImm()
    {
        byte[] legacyPack = ConfigBaker.Bake(RadarYaml(LegacyTrackerKeys + DefaultImmBlock));

        // Default gains: kind alpha_beta only, imm omitted -> inert schema defaults written to base payload.
        string defaultYaml = RadarYaml("  kind: alpha_beta\n" + LegacyTrackerKeys);
        byte[] defaultPack = ConfigBaker.Bake(defaultYaml);
        Assert.Equal(legacyPack.Length + SectionHeaderSize + TrackerPayloadBytes, defaultPack.Length);
        Assert.Equal(ReadSectionCount(legacyPack) + 1, ReadSectionCount(defaultPack));
        int offset = FindSectionOffset(defaultPack, TrackerSectionId);
        Assert.True(offset >= HeaderSize);
        Assert.Equal(defaultPack.Length, offset + SectionHeaderSize + TrackerPayloadBytes);
        AssertSection20Header(defaultPack, offset);
        Assert.Equal((byte)RadarTrackerKind.AlphaBeta, defaultPack[offset + SectionHeaderSize]);
        Assert.Equal(TrackerConfig.DefaultAlphaGain, ReadDouble(defaultPack, offset + SectionHeaderSize + 1));
        Assert.Equal(TrackerConfig.DefaultBetaGain, ReadDouble(defaultPack, offset + SectionHeaderSize + 9));

        TrackerConfig defaultTracker = LoadRadar("radar.simdef", defaultPack).Radars["radar.simdef"].Tracker;
        Assert.Equal(RadarTrackerKind.AlphaBeta, defaultTracker.Kind);
        Assert.Equal(0.45, defaultTracker.AlphaGain);
        Assert.Equal(0.15, defaultTracker.BetaGain);
        Assert.Equal(0.45, defaultTracker.ResolveAlphaGain());
        Assert.Equal(0.15, defaultTracker.ResolveBetaGain());
        AssertNonImmInertDefaults(defaultTracker);
        TrackerAndFusion.ValidateConfig(in defaultTracker);

        // Custom gains.
        string customYaml = RadarYaml("  kind: alpha_beta\n  alpha_gain: 0.6\n  beta_gain: 0.25\n" + LegacyTrackerKeys);
        byte[] customPack = ConfigBaker.Bake(customYaml);
        Assert.Equal(legacyPack.Length + SectionHeaderSize + TrackerPayloadBytes, customPack.Length);
        int customOffset = FindSectionOffset(customPack, TrackerSectionId);
        Assert.True(customOffset >= HeaderSize);
        AssertSection20Header(customPack, customOffset);
        Assert.Equal((byte)RadarTrackerKind.AlphaBeta, customPack[customOffset + SectionHeaderSize]);
        Assert.Equal(0.6, ReadDouble(customPack, customOffset + SectionHeaderSize + 1));
        Assert.Equal(0.25, ReadDouble(customPack, customOffset + SectionHeaderSize + 9));

        TrackerConfig customTracker = LoadRadar("radar.simdef", customPack).Radars["radar.simdef"].Tracker;
        Assert.Equal(RadarTrackerKind.AlphaBeta, customTracker.Kind);
        Assert.Equal(0.6, customTracker.AlphaGain);
        Assert.Equal(0.25, customTracker.BetaGain);
        AssertNonImmInertDefaults(customTracker);

        // An explicitly authored imm mapping on alpha_beta is parsed and preserved as before.
        byte[] explicitImmPack = ConfigBaker.Bake(RadarYaml("  kind: alpha_beta\n" + LegacyTrackerKeys + CustomImmBlock));
        TrackerConfig explicitImm = LoadRadar("radar.simdef", explicitImmPack).Radars["radar.simdef"].Tracker;
        Assert.Equal(RadarTrackerKind.AlphaBeta, explicitImm.Kind);
        Assert.Equal(0.45, explicitImm.AlphaGain);
        Assert.Equal(0.15, explicitImm.BetaGain);
        Assert.Equal(5.0, explicitImm.Imm.CvProcessNoiseM2ps3);
        Assert.Equal(30.0, explicitImm.Imm.CaProcessNoiseM2ps5);
        Assert.Equal(0.95, explicitImm.Imm.TransitionCvToCv);
        Assert.Equal(0.91, explicitImm.Imm.TransitionCaToCa);
        Assert.Equal(35.0, explicitImm.Imm.InitialVelSigmaMps);
        Assert.Equal(12.0, explicitImm.Imm.InitialAccelSigmaMps2);
    }

    [Fact]
    public void RawBlipRoundTripsWithOmittedImmAndEmitsZeroGains()
    {
        byte[] legacyPack = ConfigBaker.Bake(RadarYaml(LegacyTrackerKeys + DefaultImmBlock));

        byte[] rawPack = ConfigBaker.Bake(RadarYaml("  kind: raw_blip\n" + LegacyTrackerKeys));
        Assert.Equal(legacyPack.Length + SectionHeaderSize + TrackerPayloadBytes, rawPack.Length);
        Assert.Equal(ReadSectionCount(legacyPack) + 1, ReadSectionCount(rawPack));
        int offset = FindSectionOffset(rawPack, TrackerSectionId);
        Assert.True(offset >= HeaderSize);
        Assert.Equal(rawPack.Length, offset + SectionHeaderSize + TrackerPayloadBytes);
        AssertSection20Header(rawPack, offset);
        Assert.Equal((byte)RadarTrackerKind.RawBlip, rawPack[offset + SectionHeaderSize]);
        Assert.Equal(0.0, ReadDouble(rawPack, offset + SectionHeaderSize + 1));
        Assert.Equal(0.0, ReadDouble(rawPack, offset + SectionHeaderSize + 9));

        TrackerConfig rawTracker = LoadRadar("radar.simdef", rawPack).Radars["radar.simdef"].Tracker;
        Assert.Equal(RadarTrackerKind.RawBlip, rawTracker.Kind);
        Assert.Equal(0.0, rawTracker.AlphaGain);
        Assert.Equal(0.0, rawTracker.BetaGain);
        // raw_blip authored without imm: the baker writes the inert schema defaults into the pack.
        AssertNonImmInertDefaults(rawTracker);
        TrackerAndFusion.ValidateConfig(in rawTracker);

        // raw_blip + max_tracks: both optional radar sections 18 and 20 are emitted in increasing id order.
        byte[] rawOneSlotPack = ConfigBaker.Bake(RadarYaml("  kind: raw_blip\n  max_tracks: 1\n" + LegacyTrackerKeys));
        Assert.Equal(ReadSectionCount(legacyPack) + 2, ReadSectionCount(rawOneSlotPack));
        int maxTracksOffset = FindSectionOffset(rawOneSlotPack, MaxTracksSectionId);
        int tierOffset = FindSectionOffset(rawOneSlotPack, TrackerSectionId);
        Assert.True(maxTracksOffset >= HeaderSize);
        Assert.True(tierOffset > maxTracksOffset);
        Assert.Equal(1, BinaryPrimitives.ReadInt32LittleEndian(rawOneSlotPack.AsSpan(maxTracksOffset + SectionHeaderSize)));
        AssertSection20Header(rawOneSlotPack, tierOffset);
        Assert.Equal((byte)RadarTrackerKind.RawBlip, rawOneSlotPack[tierOffset + SectionHeaderSize]);

        TrackerConfig oneSlot = LoadRadar("radar.simdef", rawOneSlotPack).Radars["radar.simdef"].Tracker;
        Assert.Equal(RadarTrackerKind.RawBlip, oneSlot.Kind);
        Assert.Equal(1, oneSlot.MaxTracks);
        Assert.Equal(1, oneSlot.ResolveMaxTracks());
        Assert.Equal(0.0, oneSlot.AlphaGain);
        Assert.Equal(0.0, oneSlot.BetaGain);
        AssertNonImmInertDefaults(oneSlot);

        // An explicitly authored imm on raw_blip round-trips (inert for the math).
        TrackerConfig explicitImm = LoadRadar(
            "radar.simdef",
            ConfigBaker.Bake(RadarYaml("  kind: raw_blip\n" + LegacyTrackerKeys + CustomImmBlock))).Radars["radar.simdef"].Tracker;
        Assert.Equal(RadarTrackerKind.RawBlip, explicitImm.Kind);
        Assert.Equal(5.0, explicitImm.Imm.CvProcessNoiseM2ps3);
        Assert.Equal(30.0, explicitImm.Imm.CaProcessNoiseM2ps5);
        Assert.Equal(0.95, explicitImm.Imm.TransitionCvToCv);
        Assert.Equal(0.91, explicitImm.Imm.TransitionCaToCa);
        Assert.Equal(35.0, explicitImm.Imm.InitialVelSigmaMps);
        Assert.Equal(12.0, explicitImm.Imm.InitialAccelSigmaMps2);
    }

    [Fact]
    public void ModularRadarTrackerComponentComposesByteIdentically()
    {
        string[] bodies =
        [
            LegacyTrackerKeys + DefaultImmBlock,
            "  kind: imm_kalman\n" + LegacyTrackerKeys + DefaultImmBlock,
            "  kind: alpha_beta\n" + LegacyTrackerKeys,
            "  kind: alpha_beta\n  alpha_gain: 0.6\n  beta_gain: 0.25\n" + LegacyTrackerKeys,
            "  kind: raw_blip\n" + LegacyTrackerKeys,
            "  kind: raw_blip\n  max_tracks: 1\n" + LegacyTrackerKeys,
        ];
        foreach (string body in bodies)
        {
            string inlineYaml = RadarYaml(body);
            byte[] inlinePack = ConfigBaker.Bake(inlineYaml);
            byte[] modularPack = BakeModularTracker(inlineYaml, body);
            Assert.Equal(inlinePack, modularPack);
            Assert.Equal(SHA256.HashData(inlinePack), SHA256.HashData(modularPack));
        }

        // Load the modular raw_blip and custom alpha_beta packs to confirm the resolved tier survives composition.
        string alphaBody = "  kind: alpha_beta\n  alpha_gain: 0.6\n  beta_gain: 0.25\n" + LegacyTrackerKeys;
        TrackerConfig alpha = LoadRadar("radar.simdef", BakeModularTracker(RadarYaml(alphaBody), alphaBody))
            .Radars["radar.simdef"].Tracker;
        Assert.Equal(RadarTrackerKind.AlphaBeta, alpha.Kind);
        Assert.Equal(0.6, alpha.AlphaGain);
        Assert.Equal(0.25, alpha.BetaGain);
        AssertNonImmInertDefaults(alpha);

        string rawBody = "  kind: raw_blip\n" + LegacyTrackerKeys;
        TrackerConfig raw = LoadRadar("radar.simdef", BakeModularTracker(RadarYaml(rawBody), rawBody))
            .Radars["radar.simdef"].Tracker;
        Assert.Equal(RadarTrackerKind.RawBlip, raw.Kind);
        Assert.Equal(0.0, raw.AlphaGain);
        Assert.Equal(0.0, raw.BetaGain);
        AssertNonImmInertDefaults(raw);
    }

    [Fact]
    public void TrackerYamlRejectsUnknownKind()
    {
        foreach (string kind in new[] { "kalman", "AlphaBeta", "RAW_BLIP", "raw-blip", "imm", "rawBlip", "imm-kalman" })
        {
            AssertBakeRejected(RadarYaml("  kind: " + kind + "\n" + LegacyTrackerKeys + DefaultImmBlock));
        }

        AssertBakeRejected(RadarYaml("  kind: \n" + LegacyTrackerKeys + DefaultImmBlock));
    }

    [Fact]
    public void TrackerYamlRejectsGainsOutsideAlphaBetaTier()
    {
        string[] invalidYamls =
        [
            // Omitted kind defaults to imm_kalman: gains are rejected even at the default values.
            RadarYaml(LegacyTrackerKeys + DefaultImmBlock + "  alpha_gain: 0.45\n"),
            RadarYaml(LegacyTrackerKeys + DefaultImmBlock + "  beta_gain: 0.15\n"),
            RadarYaml(LegacyTrackerKeys + DefaultImmBlock + "  alpha_gain: 0.5\n  beta_gain: 0.2\n"),
            // Explicit imm_kalman.
            RadarYaml("  kind: imm_kalman\n" + LegacyTrackerKeys + DefaultImmBlock + "  alpha_gain: 0.5\n"),
            RadarYaml("  kind: imm_kalman\n" + LegacyTrackerKeys + DefaultImmBlock + "  beta_gain: 0.0\n"),
            // raw_blip.
            RadarYaml("  kind: raw_blip\n" + LegacyTrackerKeys + "  alpha_gain: 0.5\n"),
            RadarYaml("  kind: raw_blip\n" + LegacyTrackerKeys + "  beta_gain: 0.0\n"),
            RadarYaml("  kind: raw_blip\n" + LegacyTrackerKeys + "  alpha_gain: 0.45\n  beta_gain: 0.15\n"),
            RadarYaml("  kind: raw_blip\n" + LegacyTrackerKeys + CustomImmBlock + "  alpha_gain: 0.5\n"),
        ];
        foreach (string yaml in invalidYamls)
        {
            AssertBakeRejected(yaml);
        }
    }

    [Fact]
    public void TrackerYamlRejectsInvalidAlphaBetaGains()
    {
        string[] invalidValues = ["0.0", "0", "-0.1", "-1.0", "1.0001", "2.0", "NaN", "Infinity", "-Infinity"];
        foreach (string value in invalidValues)
        {
            AssertBakeRejected(RadarYaml("  kind: alpha_beta\n  alpha_gain: " + value + "\n" + LegacyTrackerKeys));
            AssertBakeRejected(RadarYaml("  kind: alpha_beta\n  beta_gain: " + value + "\n" + LegacyTrackerKeys));
        }

        // Boundary values 1.0 and 1.0 are valid for both gains.
        byte[] boundaryPack = ConfigBaker.Bake(RadarYaml("  kind: alpha_beta\n  alpha_gain: 1.0\n  beta_gain: 1.0\n" + LegacyTrackerKeys));
        int offset = FindSectionOffset(boundaryPack, TrackerSectionId);
        Assert.True(offset >= HeaderSize);
        Assert.Equal(1.0, ReadDouble(boundaryPack, offset + SectionHeaderSize + 1));
        Assert.Equal(1.0, ReadDouble(boundaryPack, offset + SectionHeaderSize + 9));
        TrackerConfig boundary = LoadRadar("radar.simdef", boundaryPack).Radars["radar.simdef"].Tracker;
        Assert.Equal(1.0, boundary.ResolveAlphaGain());
        Assert.Equal(1.0, boundary.ResolveBetaGain());

        // An unknown tracker key is rejected by the strict field consumer.
        AssertBakeRejected(RadarYaml("  kind: alpha_beta\n  alphaGain: 0.5\n" + LegacyTrackerKeys));
    }

    [Fact]
    public void TrackerYamlRequiresImmForImmKalmanAndAllowsOmissionForOtherTiers()
    {
        // Omitting kind defaults to imm_kalman, so a missing imm block is rejected.
        AssertBakeRejected(RadarYaml(LegacyTrackerKeys));
        AssertBakeRejected(RadarYaml("  kind: imm_kalman\n" + LegacyTrackerKeys));

        // alpha_beta and raw_blip accept omitted imm (round-trip tested above) and explicit imm.
        TrackerConfig alpha = LoadRadar("radar.simdef", ConfigBaker.Bake(RadarYaml("  kind: alpha_beta\n" + LegacyTrackerKeys)))
            .Radars["radar.simdef"].Tracker;
        Assert.Equal(RadarTrackerKind.AlphaBeta, alpha.Kind);
        AssertNonImmInertDefaults(alpha);
        TrackerConfig raw = LoadRadar("radar.simdef", ConfigBaker.Bake(RadarYaml("  kind: raw_blip\n" + LegacyTrackerKeys)))
            .Radars["radar.simdef"].Tracker;
        Assert.Equal(RadarTrackerKind.RawBlip, raw.Kind);
        AssertNonImmInertDefaults(raw);
    }

    // ---------------------------------------------------------------------
    // Binary section 20 load rules and malformed packs
    // ---------------------------------------------------------------------

    [Fact]
    public void BinaryAlphaBetaConcreteGainsAndRawBlipZerosLoad()
    {
        byte[] legacy = ConfigBaker.Bake(RadarYaml(LegacyTrackerKeys + DefaultImmBlock));

        // Wire-encoded AlphaBeta gains are concrete: both-zero and partial-zero payloads are rejected
        // (covered by MalformedTrackerSection20PacksAreRejected); valid concrete gains load exactly.
        byte[] custom = AppendSection(legacy, TrackerSectionId, 0, 1, TrackerPayload((byte)RadarTrackerKind.AlphaBeta, 0.3, 0.1));
        TrackerConfig customTracker = LoadRadar("radar.simdef", custom).Radars["radar.simdef"].Tracker;
        Assert.Equal(RadarTrackerKind.AlphaBeta, customTracker.Kind);
        Assert.Equal(0.3, customTracker.AlphaGain);
        Assert.Equal(0.1, customTracker.BetaGain);
        Assert.Equal(0.3, customTracker.ResolveAlphaGain());
        Assert.Equal(0.1, customTracker.ResolveBetaGain());

        // Baker-emitted default gains (0.45/0.15) are concrete on the wire and round-trip through the loader.
        byte[] bakedDefaults = ConfigBaker.Bake(RadarYaml("  kind: alpha_beta\n" + LegacyTrackerKeys));
        int bakedOffset = FindSectionOffset(bakedDefaults, TrackerSectionId);
        Assert.True(bakedOffset >= HeaderSize);
        Assert.Equal(0.45, ReadDouble(bakedDefaults, bakedOffset + SectionHeaderSize + 1));
        Assert.Equal(0.15, ReadDouble(bakedDefaults, bakedOffset + SectionHeaderSize + 9));
        TrackerConfig bakedTracker = LoadRadar("radar.simdef", bakedDefaults).Radars["radar.simdef"].Tracker;
        Assert.Equal(RadarTrackerKind.AlphaBeta, bakedTracker.Kind);
        Assert.Equal(0.45, bakedTracker.AlphaGain);
        Assert.Equal(0.15, bakedTracker.BetaGain);
        Assert.Equal(0.45, bakedTracker.ResolveAlphaGain());
        Assert.Equal(0.15, bakedTracker.ResolveBetaGain());

        byte[] handDefaults = AppendSection(legacy, TrackerSectionId, 0, 1, TrackerPayload((byte)RadarTrackerKind.AlphaBeta, 0.45, 0.15));
        TrackerConfig handTracker = LoadRadar("radar.simdef", handDefaults).Radars["radar.simdef"].Tracker;
        Assert.Equal(RadarTrackerKind.AlphaBeta, handTracker.Kind);
        Assert.Equal(0.45, handTracker.AlphaGain);
        Assert.Equal(0.15, handTracker.BetaGain);

        // A hand-framed RawBlip section must carry 0.0/0.0 and loads both the tier and zero gains.
        byte[] raw = AppendSection(legacy, TrackerSectionId, 0, 1, TrackerPayload((byte)RadarTrackerKind.RawBlip, 0.0, 0.0));
        TrackerConfig rawTracker = LoadRadar("radar.simdef", raw).Radars["radar.simdef"].Tracker;
        Assert.Equal(RadarTrackerKind.RawBlip, rawTracker.Kind);
        Assert.Equal(0.0, rawTracker.AlphaGain);
        Assert.Equal(0.0, rawTracker.BetaGain);
        // Section 20 overlays only the tier/gains on the legacy pack, whose explicit imm block stays authored.
        Assert.Equal(2.0, rawTracker.Imm.CvProcessNoiseM2ps3);
        Assert.Equal(25.0, rawTracker.Imm.CaProcessNoiseM2ps5);
        Assert.Equal(0.96, rawTracker.Imm.TransitionCvToCv);
        Assert.Equal(0.92, rawTracker.Imm.TransitionCaToCa);
        Assert.Equal(30.0, rawTracker.Imm.InitialVelSigmaMps);
        Assert.Equal(15.0, rawTracker.Imm.InitialAccelSigmaMps2);

        // AlphaBeta boundary 1.0/1.0 loads.
        byte[] boundary = AppendSection(legacy, TrackerSectionId, 0, 1, TrackerPayload((byte)RadarTrackerKind.AlphaBeta, 1.0, 1.0));
        TrackerConfig boundaryTracker = LoadRadar("radar.simdef", boundary).Radars["radar.simdef"].Tracker;
        Assert.Equal(1.0, boundaryTracker.AlphaGain);
        Assert.Equal(1.0, boundaryTracker.BetaGain);
    }

    [Theory]
    [InlineData("truncated-header")]
    [InlineData("truncated-payload")]
    [InlineData("short-declared-payload")]
    [InlineData("empty-payload")]
    [InlineData("short-payload")]
    [InlineData("oversized-payload")]
    [InlineData("wrong-flags")]
    [InlineData("wrong-version")]
    [InlineData("duplicate-section")]
    [InlineData("imm-kind-in-section")]
    [InlineData("unknown-kind-3")]
    [InlineData("unknown-kind-255")]
    [InlineData("alpha-beta-zero-gains")]
    [InlineData("alpha-beta-zero-alpha")]
    [InlineData("alpha-beta-zero-beta")]
    [InlineData("alpha-beta-negative-alpha")]
    [InlineData("alpha-beta-alpha-above-one")]
    [InlineData("alpha-beta-nan-alpha")]
    [InlineData("alpha-beta-inf-beta")]
    [InlineData("alpha-beta-negative-beta")]
    [InlineData("raw-blip-alpha-gain")]
    [InlineData("raw-blip-beta-gain")]
    [InlineData("raw-blip-both-gains")]
    [InlineData("raw-blip-nan-alpha")]
    [InlineData("raw-blip-negative-beta")]
    public void MalformedTrackerSection20PacksAreRejected(string mutation)
    {
        byte[] pack = BuildMalformedTrackerPack(mutation);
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
    public void TrackerSection20OnNonRadarRolesIsRejected(string label, string relativePath)
    {
        string yaml = File.ReadAllText(Path.Combine(RepoConfigRoot(), relativePath.Replace('/', Path.DirectorySeparatorChar)));
        byte[] basePack = ConfigBaker.Bake(yaml);
        SimDefSet baseline = SimDef.Load(new Dictionary<string, ReadOnlyMemory<byte>> { ["pack.simdef"] = basePack });
        Assert.NotNull(baseline);
        byte[] mutated = AppendSection(basePack, TrackerSectionId, 0, 1, TrackerPayload((byte)RadarTrackerKind.AlphaBeta, 0.45, 0.15));
        Assert.Throws<InvalidDataException>(() => SimDef.Load(new Dictionary<string, ReadOnlyMemory<byte>> { ["pack.simdef"] = mutated }));
        Assert.True(label.Length > 0);
    }

    [Fact]
    public void TrackerSection20OnBallisticRoleIsRejected()
    {
        byte[] basePack = ConfigBaker.Bake(ChaffYaml);
        byte[] mutated = AppendSection(basePack, TrackerSectionId, 0, 1, TrackerPayload((byte)RadarTrackerKind.RawBlip, 0.0, 0.0));
        Assert.Throws<InvalidDataException>(() => SimDef.Load(new Dictionary<string, ReadOnlyMemory<byte>> { ["pack.simdef"] = mutated }));
    }

    // ---------------------------------------------------------------------
    // C# configuration validation and gain sentinels
    // ---------------------------------------------------------------------

    [Fact]
    public void TrackerConfigZeroRawGainsResolveToDefaultsAndPassValidationInPureCSharp()
    {
        // The raw-0.0 default sentinel is a C# TrackerConfig/YAML concept only; encoded section 20 must be concrete.
        TrackerConfig zeroRaw = MakeConfig() with { Kind = RadarTrackerKind.AlphaBeta, AlphaGain = 0.0, BetaGain = 0.0 };
        Assert.Equal(RadarTrackerKind.AlphaBeta, zeroRaw.Kind);
        Assert.Equal(0.0, zeroRaw.AlphaGain);
        Assert.Equal(0.0, zeroRaw.BetaGain);
        Assert.Equal(0.45, zeroRaw.ResolveAlphaGain());
        Assert.Equal(0.15, zeroRaw.ResolveBetaGain());
        TrackerAndFusion.ValidateConfig(in zeroRaw);

        // Partial-zero sentinels resolve per field and remain valid in C#.
        TrackerConfig zeroAlpha = zeroRaw with { AlphaGain = 0.0, BetaGain = 0.15 };
        Assert.Equal(0.45, zeroAlpha.ResolveAlphaGain());
        Assert.Equal(0.15, zeroAlpha.ResolveBetaGain());
        TrackerAndFusion.ValidateConfig(in zeroAlpha);
        TrackerConfig zeroBeta = zeroRaw with { AlphaGain = 0.6, BetaGain = 0.0 };
        Assert.Equal(0.6, zeroBeta.ResolveAlphaGain());
        Assert.Equal(0.15, zeroBeta.ResolveBetaGain());
        TrackerAndFusion.ValidateConfig(in zeroBeta);

        // A default-initialized TrackerConfig still has the ImmKalman kind and resolves both zero fields.
        TrackerConfig defaultStruct = default;
        Assert.Equal(RadarTrackerKind.ImmKalman, defaultStruct.Kind);
        Assert.Equal(0.45, defaultStruct.ResolveAlphaGain());
        Assert.Equal(0.15, defaultStruct.ResolveBetaGain());
        TrackerConfig defaultKindAlphaBeta = defaultStruct with { Kind = RadarTrackerKind.AlphaBeta };
        Assert.Equal(0.45, defaultKindAlphaBeta.ResolveAlphaGain());
        Assert.Equal(0.15, defaultKindAlphaBeta.ResolveBetaGain());
    }

    [Fact]
    public void TrackerConfigGainSentinelsAndValidation()
    {
        Assert.Equal(RadarTrackerKind.ImmKalman, default(TrackerConfig).Kind);
        Assert.Equal(0, (int)RadarTrackerKind.ImmKalman);
        Assert.Equal(1, (int)RadarTrackerKind.AlphaBeta);
        Assert.Equal(2, (int)RadarTrackerKind.RawBlip);
        Assert.Equal(0.45, TrackerConfig.DefaultAlphaGain);
        Assert.Equal(0.15, TrackerConfig.DefaultBetaGain);

        TrackerConfig alphaDefault = MakeConfig(RadarTrackerKind.AlphaBeta);
        Assert.Equal(0.0, alphaDefault.AlphaGain);
        Assert.Equal(0.0, alphaDefault.BetaGain);
        Assert.Equal(0.45, alphaDefault.ResolveAlphaGain());
        Assert.Equal(0.15, alphaDefault.ResolveBetaGain());
        TrackerConfig alphaExplicit = MakeConfig(RadarTrackerKind.AlphaBeta, 0.6, 0.25);
        Assert.Equal(0.6, alphaExplicit.ResolveAlphaGain());
        Assert.Equal(0.25, alphaExplicit.ResolveBetaGain());
        TrackerConfig raw = MakeConfig(RadarTrackerKind.RawBlip);
        Assert.Equal(0.0, raw.AlphaGain);
        Assert.Equal(0.0, raw.BetaGain);
        Assert.Equal(0, raw.MaxTracks);
        Assert.Equal(16, raw.ResolveMaxTracks());

        SimDefSet legacySet = LoadRadar("sensors/radar.simdef", ConfigBaker.Bake(RadarYaml(LegacyTrackerKeys + DefaultImmBlock)));
        RadarDefinition baseline = legacySet.Radars["sensors/radar.simdef"];
        TrackerConfig validImm = baseline.Tracker;
        ApertureConfig baselineAperture = baseline.Aperture;
        WaveformConfig baselineWaveform = baseline.Waveform;
        RfReceiverSpec baselineReceiver = baseline.Receiver;

        TrackerConfig[] valid =
        [
            validImm,
            MakeConfig(RadarTrackerKind.ImmKalman),
            validImm with { Kind = RadarTrackerKind.AlphaBeta, AlphaGain = 0.0, BetaGain = 0.0 },
            validImm with { Kind = RadarTrackerKind.AlphaBeta, AlphaGain = 0.45, BetaGain = 0.0 },
            validImm with { Kind = RadarTrackerKind.AlphaBeta, AlphaGain = 0.0, BetaGain = 0.15 },
            validImm with { Kind = RadarTrackerKind.AlphaBeta, AlphaGain = 1.0, BetaGain = 1.0 },
            validImm with { Kind = RadarTrackerKind.RawBlip, AlphaGain = 0.0, BetaGain = 0.0 },
        ];
        foreach (TrackerConfig cfg in valid)
        {
            TrackerConfig copy = cfg;
            TrackerAndFusion.ValidateConfig(in copy);
            _ = new RadarDefinition(in baselineAperture, in baselineWaveform, in baselineReceiver, in copy);
        }

        TrackerConfig[] invalid =
        [
            validImm with { Kind = (RadarTrackerKind)3 },
            validImm with { Kind = (RadarTrackerKind)255 },
            validImm with { Kind = RadarTrackerKind.ImmKalman, AlphaGain = 0.5 },
            validImm with { Kind = RadarTrackerKind.ImmKalman, BetaGain = 0.5 },
            validImm with { Kind = RadarTrackerKind.ImmKalman, AlphaGain = double.NaN },
            validImm with { Kind = RadarTrackerKind.ImmKalman, BetaGain = double.PositiveInfinity },
            validImm with { Kind = RadarTrackerKind.RawBlip, AlphaGain = 0.45 },
            validImm with { Kind = RadarTrackerKind.RawBlip, BetaGain = 0.15 },
            validImm with { Kind = RadarTrackerKind.RawBlip, AlphaGain = 0.45, BetaGain = 0.15 },
            validImm with { Kind = RadarTrackerKind.RawBlip, AlphaGain = double.NaN },
            validImm with { Kind = RadarTrackerKind.RawBlip, BetaGain = double.NegativeInfinity },
            validImm with { Kind = RadarTrackerKind.AlphaBeta, AlphaGain = -0.1 },
            validImm with { Kind = RadarTrackerKind.AlphaBeta, AlphaGain = 1.0001 },
            validImm with { Kind = RadarTrackerKind.AlphaBeta, AlphaGain = 2.0 },
            validImm with { Kind = RadarTrackerKind.AlphaBeta, AlphaGain = double.NaN },
            validImm with { Kind = RadarTrackerKind.AlphaBeta, AlphaGain = double.PositiveInfinity },
            validImm with { Kind = RadarTrackerKind.AlphaBeta, AlphaGain = double.NegativeInfinity },
            validImm with { Kind = RadarTrackerKind.AlphaBeta, BetaGain = -0.1 },
            validImm with { Kind = RadarTrackerKind.AlphaBeta, BetaGain = 1.0001 },
            validImm with { Kind = RadarTrackerKind.AlphaBeta, BetaGain = double.NaN },
            validImm with { Kind = RadarTrackerKind.AlphaBeta, BetaGain = double.PositiveInfinity },
        ];
        TrackSlot[] tracks = new TrackSlot[16];
        CcmOutcome[] outcomes = [];
        foreach (TrackerConfig bad in invalid)
        {
            TrackerConfig copy = bad;
            Assert.Throws<ArgumentOutOfRangeException>(() => TrackerAndFusion.ValidateConfig(in copy));
            Assert.Throws<ArgumentOutOfRangeException>(() => new RadarDefinition(in baselineAperture, in baselineWaveform, in baselineReceiver, in copy));
            uint nextId = 1;
            Assert.Throws<ArgumentOutOfRangeException>(() =>
                TrackerAndFusion.Step(tracks, outcomes, 0.0, default, default, SensorCenterFreqHz, in copy, ref nextId));
            Assert.Throws<ArgumentOutOfRangeException>(() =>
                TrackerAndFusion.QueryOrdnanceTrackEstimate(tracks, 1u, 0.0, in copy));
        }
    }

    // ---------------------------------------------------------------------
    // RawBlip behavior
    // ---------------------------------------------------------------------

    [Fact]
    public void RawBlipHoldsLastPlottedPositionWithoutExtrapolationVelocityOrAcceleration()
    {
        TrackerConfig cfg = MakeConfig(RadarTrackerKind.RawBlip, initM: 2, initN: 3) with { GateGamma = 500.0 };
        TrackSlot[] tracks = new TrackSlot[16];
        uint nextId = 1;
        EntityHandle target = EntityHandle.Create(7, 1);

        // Sweep 0: first plot, Tentative (init 2/3); sweep 1 at t=0.2: second plot, Firm.
        Vec3d plot0 = new(10000.0, 0.0, 5000.0);
        Vec3d plot1 = new(9950.0, 0.0, 5000.0);
        StepOne(tracks, MakeAccepted3D(plot0, new Vec3d(-250.0, 0.0, 0.0), target, includeDoppler: false), 0.0, in cfg, ref nextId);
        Assert.Equal(TrackLifecycleState.Tentative, tracks[0].State);
        Assert.Equal(0u, TrackerAndFusion.QueryOrdnanceTrackEstimate(tracks, 1u, 0.0, in cfg).Valid ? 1u : 0u);

        StepOne(tracks, MakeAccepted3D(plot1, new Vec3d(-250.0, 0.0, 0.0), target, includeDoppler: false), 0.2, in cfg, ref nextId);
        Assert.Equal(TrackLifecycleState.Firm, tracks[0].State);
        Assert.Equal(1u, tracks[0].TrackId);
        Assert.Equal(target, tracks[0].LastTargetHint);
        AssertRawBlipZeroRate(in tracks[0]);
        AssertCaMirrorsCv(in tracks[0]);
        Assert.Equal(1.0, tracks[0].ModeProbCv);
        Assert.Equal(plot1.X, tracks[0].CvState.X[0], 6);
        Assert.Equal(plot1.Y, tracks[0].CvState.X[1], 6);
        Assert.Equal(plot1.Z, tracks[0].CvState.X[2], 6);

        // Query 0.5 s later (t=0.7): exactly the stale plotted position, no extrapolation.
        OrdnanceTrackEstimate atSweep = TrackerAndFusion.QueryOrdnanceTrackEstimate(tracks, 1u, 0.2, in cfg);
        OrdnanceTrackEstimate later = TrackerAndFusion.QueryOrdnanceTrackEstimate(tracks, 1u, 0.7, in cfg);
        Assert.True(atSweep.Valid);
        Assert.True(later.Valid);
        Assert.Equal(atSweep.PositionM.X, later.PositionM.X);
        Assert.Equal(atSweep.PositionM.Y, later.PositionM.Y);
        Assert.Equal(atSweep.PositionM.Z, later.PositionM.Z);
        Assert.Equal(tracks[0].CvState.X[0], later.PositionM.X);
        Assert.Equal(tracks[0].CvState.X[1], later.PositionM.Y);
        Assert.Equal(tracks[0].CvState.X[2], later.PositionM.Z);
        Assert.Equal(plot1.X, later.PositionM.X, 6);
        Assert.Equal(plot1.Y, later.PositionM.Y, 6);
        Assert.Equal(plot1.Z, later.PositionM.Z, 6);
        AssertZeroVector(later.VelocityMps);
        AssertZeroVector(later.AccelerationMps2);
        // Actual target moved another 125 m; the raw blip did not.
        Assert.True(Math.Abs(later.PositionM.X - 9825.0) > 100.0);

        // Coasting predict keeps the last plotted position and zero rates; covariance gets no process noise.
        TrackerConfig coastCfg = cfg;
        double pBefore0 = tracks[0].CvState.P[0];
        double pBefore3 = tracks[0].CvState.P[30];
        StepNone(tracks, 0.5, in coastCfg, ref nextId);
        Assert.Equal(TrackLifecycleState.Coasting, tracks[0].State);
        Assert.Equal(atSweep.PositionM.X, tracks[0].CvState.X[0]);
        Assert.Equal(atSweep.PositionM.Y, tracks[0].CvState.X[1]);
        Assert.Equal(atSweep.PositionM.Z, tracks[0].CvState.X[2]);
        AssertRawBlipZeroRate(in tracks[0]);
        AssertCaMirrorsCv(in tracks[0]);
        AssertSameBits(pBefore0, tracks[0].CvState.P[0], "RawBlip predict must not add process noise to Pxx");
        AssertSameBits(pBefore3, tracks[0].CvState.P[30], "RawBlip predict must not add process noise to Pvv");
        OrdnanceTrackEstimate coasted = TrackerAndFusion.QueryOrdnanceTrackEstimate(tracks, 1u, 0.7, in coastCfg);
        Assert.True(coasted.Valid);
        Assert.Equal(atSweep.PositionM.X, coasted.PositionM.X);
        Assert.Equal(atSweep.PositionM.Y, coasted.PositionM.Y);
        Assert.Equal(atSweep.PositionM.Z, coasted.PositionM.Z);
        AssertZeroVector(coasted.VelocityMps);
        AssertZeroVector(coasted.AccelerationMps2);

        // Query at exactly LastDetectionTimeS + DropThresholdS (0.2 + 1.0) is already invalid.
        Assert.False(TrackerAndFusion.QueryOrdnanceTrackEstimate(tracks, 1u, 0.2 + cfg.DropThresholdS, in coastCfg).Valid);
        Assert.True(TrackerAndFusion.QueryOrdnanceTrackEstimate(tracks, 1u, 0.2 + cfg.DropThresholdS - 1e-6, in coastCfg).Valid);

        // Step at DropThresholdS clears the slot.
        StepNone(tracks, 0.2 + cfg.DropThresholdS, in coastCfg, ref nextId);
        Assert.Equal(TrackLifecycleState.Dropped, tracks[0].State);
        Assert.False(TrackerAndFusion.QueryOrdnanceTrackEstimate(tracks, 1u, 0.2 + cfg.DropThresholdS, in coastCfg).Valid);
    }

    [Fact]
    public void RawBlipGnnUpdatesMovingTracksAndAssociatesWithDopplerPresent()
    {
        TrackerConfig cfg = MakeConfig(RadarTrackerKind.RawBlip, initM: 2, initN: 3) with { GateGamma = 500.0 };
        TrackSlot[] tracks = new TrackSlot[16];
        uint nextId = 1;
        EntityHandle targetA = EntityHandle.Create(41, 1);
        EntityHandle targetB = EntityHandle.Create(42, 1);
        Vec3d vel = new(-250.0, 0.0, 0.0);

        // Two parallel targets 400 m apart in y move together at -250 m/s in x; detections carry Doppler.
        double[] times = [0.0, 0.2, 0.4];
        for (int k = 0; k < times.Length; k++)
        {
            double t = times[k];
            Vec3d pa = new(10000.0 - (250.0 * t), 0.0, 5000.0);
            Vec3d pb = new(10000.0 - (250.0 * t), 400.0, 5000.0);
            CcmOutcome[] dwell =
            [
                MakeAccepted3D(pa, vel, targetA, includeDoppler: true),
                MakeAccepted3D(pb, vel, targetB, includeDoppler: true),
            ];
            TrackerAndFusion.Step(tracks, dwell, t, default, default, SensorCenterFreqHz, in cfg, ref nextId);

            Assert.Equal(k == 0 ? TrackLifecycleState.Tentative : TrackLifecycleState.Firm, tracks[0].State);
            Assert.Equal(k == 0 ? TrackLifecycleState.Tentative : TrackLifecycleState.Firm, tracks[1].State);
            Assert.Equal(1u, tracks[0].TrackId);
            Assert.Equal(2u, tracks[1].TrackId);
            Assert.Equal(targetA, tracks[0].LastTargetHint);
            Assert.Equal(targetB, tracks[1].LastTargetHint);
            Assert.Equal(3u, nextId);

            // RawBlip plots the newest measured position exactly; GNN kept each target on its own track.
            Assert.Equal(pa.X, tracks[0].CvState.X[0], 6);
            Assert.Equal(pa.Y, tracks[0].CvState.X[1], 6);
            Assert.Equal(pa.Z, tracks[0].CvState.X[2], 6);
            Assert.Equal(pb.X, tracks[1].CvState.X[0], 6);
            Assert.Equal(pb.Y, tracks[1].CvState.X[1], 6);
            Assert.Equal(pb.Z, tracks[1].CvState.X[2], 6);
            for (int i = 2; i < 16; i++)
            {
                Assert.Equal(TrackLifecycleState.Dropped, tracks[i].State);
            }

            for (int i = 0; i < 2; i++)
            {
                AssertRawBlipZeroRate(in tracks[i]);
                AssertCaMirrorsCv(in tracks[i]);
                // RawBlip never stores a Doppler/range-rate diagnostic, even when the detection has Doppler.
                Assert.Equal(0.0, tracks[i].LastRangeRateMps);
                Assert.False(tracks[i].IsAngleOnly);
            }
        }
    }

    [Fact]
    public void RawBlipIgnoresDopplerForGatingAndDopplerOnlyCannotAssociate()
    {
        TrackerConfig cfg = MakeConfig(RadarTrackerKind.RawBlip, initM: 1, initN: 2);
        TrackSlot[] tracks = new TrackSlot[16];
        uint nextId = 1;
        EntityHandle target = EntityHandle.Create(51, 1);
        Vec3d vel = new(-250.0, 0.0, 0.0);

        // Full3D + Doppler on a fast radial target: the Doppler term would be ~20,000 in d^2 if gated,
        // so association succeeding here proves RawBlip gating uses plotted position only.
        StepOne(tracks, MakeAccepted3D(new Vec3d(10000.0, 0.0, 5000.0), vel, target, includeDoppler: true), 0.0, in cfg, ref nextId);
        Assert.Equal(TrackLifecycleState.Firm, tracks[0].State);
        Assert.Equal(1u, tracks[0].TrackId);
        Assert.Equal(2u, nextId);

        StepOne(tracks, MakeAccepted3D(new Vec3d(9950.0, 0.0, 5000.0), vel, target, includeDoppler: true), 0.2, in cfg, ref nextId);
        Assert.Equal(1u, tracks[0].TrackId);
        Assert.Equal(TrackLifecycleState.Firm, tracks[0].State);
        Assert.Equal(target, tracks[0].LastTargetHint);
        Assert.Equal(9950.0, tracks[0].CvState.X[0], 6);
        Assert.Equal(0.0, tracks[0].CvState.X[1], 6);
        Assert.Equal(5000.0, tracks[0].CvState.X[2], 6);
        Assert.Equal(0.0, tracks[0].LastRangeRateMps);
        AssertRawBlipZeroRate(in tracks[0]);
        AssertCaMirrorsCv(in tracks[0]);
        Assert.Equal(2u, nextId);
        for (int i = 1; i < 16; i++)
        {
            Assert.Equal(TrackLifecycleState.Dropped, tracks[i].State);
        }

        // A Doppler-only return cannot be gated (even with matching radial velocity) and cannot initiate.
        CcmOutcome dopplerOnly = MakeDopplerOnly(new Vec3d(9900.0, 0.0, 5000.0), vel, target);
        StepOne(tracks, dopplerOnly, 0.4, in cfg, ref nextId);
        Assert.Equal(1u, tracks[0].TrackId);
        Assert.Equal(TrackLifecycleState.Firm, tracks[0].State);
        Assert.Equal(target, tracks[0].LastTargetHint);
        Assert.Equal(0.2, tracks[0].LastDetectionTimeS);
        Assert.Equal(9950.0, tracks[0].CvState.X[0], 6);
        Assert.Equal(0.0, tracks[0].LastRangeRateMps);
        AssertRawBlipZeroRate(in tracks[0]);
        Assert.Equal(2u, nextId);
        for (int i = 1; i < 16; i++)
        {
            Assert.Equal(TrackLifecycleState.Dropped, tracks[i].State);
        }
    }

    [Fact]
    public void RawBlipAngleOnlyUpdateRetainsPlotCovarianceAndZeroRates()
    {
        TrackerConfig cfg = MakeConfig(RadarTrackerKind.RawBlip, initM: 1, initN: 2);
        TrackSlot[] tracks = new TrackSlot[16];
        uint nextId = 1;
        EntityHandle target = EntityHandle.Create(61, 1);
        Vec3d plotted = new(10000.0, 0.0, 5000.0);
        double el = Math.Atan2(5000.0, 10000.0);

        StepOne(tracks, MakeAccepted3D(plotted, new Vec3d(-250.0, 0.0, 0.0), target, 5.0, 0.005, includeDoppler: false), 0.0, in cfg, ref nextId);
        Assert.Equal(TrackLifecycleState.Firm, tracks[0].State);
        Assert.False(tracks[0].IsAngleOnly);
        TrackSlot before = tracks[0];

        // Angle-only strobe 0.02 rad away: position, covariance and zero rates stay untouched; angles are recorded.
        CcmOutcome angleOnly = MakeAngleOnly(0.02, el, target, 0.005);
        StepOne(tracks, angleOnly, 0.1, in cfg, ref nextId);
        Assert.Equal(1u, tracks[0].TrackId);
        Assert.Equal(TrackLifecycleState.Firm, tracks[0].State);
        Assert.True(tracks[0].IsAngleOnly);
        Assert.Equal(0.02, tracks[0].LastAzRad);
        Assert.Equal(el, tracks[0].LastElRad);
        Assert.Equal(target, tracks[0].LastTargetHint);
        AssertRawBlipZeroRate(in tracks[0]);
        AssertCaMirrorsCv(in tracks[0]);
        Assert.Equal(0.0, tracks[0].LastRangeRateMps);
        for (int i = 0; i < 9; i++)
        {
            AssertSameBits(before.CvState.X[i], tracks[0].CvState.X[i], $"RawBlip angle-only X[{i}] must be unchanged");
            AssertSameBits(before.CvState.X[i], tracks[0].CaState.X[i], $"RawBlip angle-only Ca.X[{i}] must mirror unchanged Cv");
        }

        for (int i = 0; i < 81; i++)
        {
            AssertSameBits(before.CvState.P[i], tracks[0].CvState.P[i], $"RawBlip angle-only P[{i}] must be unchanged");
            AssertSameBits(before.CvState.P[i], tracks[0].CaState.P[i], $"RawBlip angle-only Ca.P[{i}] must mirror unchanged Cv");
        }

        Assert.Equal(2u, nextId);
        for (int i = 1; i < 16; i++)
        {
            Assert.Equal(TrackLifecycleState.Dropped, tracks[i].State);
        }

        // Query still returns the raw plotted position with zero velocity/acceleration for any dt.
        OrdnanceTrackEstimate atSweep = TrackerAndFusion.QueryOrdnanceTrackEstimate(tracks, 1u, 0.1, in cfg);
        OrdnanceTrackEstimate later = TrackerAndFusion.QueryOrdnanceTrackEstimate(tracks, 1u, 0.6, in cfg);
        Assert.True(atSweep.Valid);
        Assert.True(later.Valid);
        Assert.Equal(plotted.X, later.PositionM.X, 6);
        Assert.Equal(plotted.Y, later.PositionM.Y, 6);
        Assert.Equal(plotted.Z, later.PositionM.Z, 6);
        AssertZeroVector(later.VelocityMps);
        AssertZeroVector(later.AccelerationMps2);
    }

    // ---------------------------------------------------------------------
    // AlphaBeta behavior
    // ---------------------------------------------------------------------

    [Fact]
    public void AlphaBetaTracksConstantVelocityWithLinearQueryAndZeroAcceleration()
    {
        TrackerConfig cfg = MakeConfig(RadarTrackerKind.AlphaBeta, initM: 2, initN: 3);
        TrackSlot[] tracks = new TrackSlot[16];
        uint nextId = 1;
        EntityHandle target = EntityHandle.Create(71, 1);
        Vec3d p0 = new(10000.0, 0.0, 5000.0);
        Vec3d vTrue = new(-200.0, 60.0, 0.0);
        const double h = 0.1;
        const int Dwells = 80;

        double lastTime = 0.0;
        for (int k = 0; k < Dwells; k++)
        {
            double t = k * h;
            lastTime = t;
            Vec3d pTrue = new(p0.X + (vTrue.X * t), p0.Y + (vTrue.Y * t), p0.Z + (vTrue.Z * t));
            StepOne(tracks, MakeAccepted3D(pTrue, vTrue, target, includeDoppler: false), t, in cfg, ref nextId);
            Assert.Equal(k == 0 ? TrackLifecycleState.Tentative : TrackLifecycleState.Firm, tracks[0].State);
        }

        Assert.Equal(TrackLifecycleState.Firm, tracks[0].State);
        Assert.Equal(1u, tracks[0].TrackId);
        Assert.Equal(2u, nextId);
        TrackSlot trk = tracks[0];
        Assert.Equal(1.0, trk.ModeProbCv);
        Assert.Equal(0.0, trk.ModeProbCa);
        AssertCaMirrorsCv(in trk);
        AssertZeroComponents(in trk, 6, 8);
        AssertPositiveDefinite(in trk.CvState.P);
        AssertPositiveDefinite(in trk.CaState.P);
        AssertCovarianceIsDiagonal(in trk.CvState, 1e-9, "AlphaBeta steady-state covariance");

        // Converged to the constant-velocity truth: velocity within 0.05 m/s and position within 0.5 m.
        double vxErr = trk.CvState.X[3] - vTrue.X;
        double vyErr = trk.CvState.X[4] - vTrue.Y;
        double vzErr = trk.CvState.X[5] - vTrue.Z;
        Assert.True(Math.Sqrt((vxErr * vxErr) + (vyErr * vyErr) + (vzErr * vzErr)) < 0.05,
            $"AlphaBeta constant-velocity velocity error was {vxErr:F4},{vyErr:F4},{vzErr:F4} m/s.");
        Vec3d pTruthEnd = new(p0.X + (vTrue.X * lastTime), p0.Y + (vTrue.Y * lastTime), p0.Z + (vTrue.Z * lastTime));
        double endPosErr = Distance(new Vec3d(trk.CvState.X[0], trk.CvState.X[1], trk.CvState.X[2]), pTruthEnd);
        Assert.True(endPosErr < 0.5, $"AlphaBeta constant-velocity position error was {endPosErr:F4} m.");

        // Query extrapolates linearly from the filtered state: p + v * dt, v, zero acceleration.
        const double dtQuery = 0.5;
        OrdnanceTrackEstimate est = TrackerAndFusion.QueryOrdnanceTrackEstimate(tracks, 1u, lastTime + dtQuery, in cfg);
        Assert.True(est.Valid);
        Assert.Equal(trk.CvState.X[0] + (trk.CvState.X[3] * dtQuery), est.PositionM.X, 9);
        Assert.Equal(trk.CvState.X[1] + (trk.CvState.X[4] * dtQuery), est.PositionM.Y, 9);
        Assert.Equal(trk.CvState.X[2] + (trk.CvState.X[5] * dtQuery), est.PositionM.Z, 9);
        Assert.Equal(trk.CvState.X[3], est.VelocityMps.X, 12);
        Assert.Equal(trk.CvState.X[4], est.VelocityMps.Y, 12);
        Assert.Equal(trk.CvState.X[5], est.VelocityMps.Z, 12);
        AssertZeroVector(est.AccelerationMps2);

        // The linear extrapolation matches the true constant-velocity target at the query time.
        Vec3d pTruthQuery = new(p0.X + (vTrue.X * (lastTime + dtQuery)), p0.Y + (vTrue.Y * (lastTime + dtQuery)), p0.Z);
        Assert.True(Distance(est.PositionM, pTruthQuery) < 0.5,
            $"AlphaBeta linear query position error was {Distance(est.PositionM, pTruthQuery):F4} m.");
    }

    [Fact]
    public void AlphaBetaUpdateMatchesFrozenFixedGainEquations()
    {
        const double alpha = 0.4;
        const double beta = 0.2;
        TrackerConfig cfg = MakeConfig(RadarTrackerKind.AlphaBeta, alpha, beta, initM: 1, initN: 2);
        TrackSlot[] tracks = new TrackSlot[16];
        uint nextId = 1;
        EntityHandle target = EntityHandle.Create(81, 1);
        Vec3d vTrue = new(-200.0, 0.0, 0.0);

        // First detection along +x at t=0: position (10000,0,0), R_cart diagonal [sigmaR^2, (r*sigmaTheta)^2, (r*sigmaTheta)^2].
        StepOne(tracks, MakeAccepted3D(new Vec3d(10000.0, 0.0, 0.0), vTrue, target, 5.0, 0.002, includeDoppler: false), 0.0, in cfg, ref nextId);
        Assert.Equal(TrackLifecycleState.Firm, tracks[0].State);
        // R_cart = J diag(sigmaR^2, sigmaTheta^2, sigmaTheta^2) J^T + 1e-6 I on the position block.
        double[] expectedInitDiag = [25.000001, 400.000001, 400.000001, 2500.0, 2500.0, 2500.0, 1e-6, 1e-6, 1e-6];
        AssertDiagonalCovariance(in tracks[0].CvState, expectedInitDiag, 1e-9, "AlphaBeta init covariance");
        for (int i = 0; i < 9; i++)
        {
            Assert.Equal(i == 0 ? 10000.0 : 0.0, tracks[0].CvState.X[i]);
        }

        // Second detection at t=0.0005 (dtMeas floor 1e-3): range 10010 along +x -> residual +10 m in x.
        // Predict: p unchanged (v=0), cov inflated by q*dt^3/3 (pos) and q*dt (vel), then replaced by update.
        StepOne(tracks, MakeAccepted3D(new Vec3d(10010.0, 0.0, 0.0), vTrue, target, 5.0, 0.002, includeDoppler: false), 0.0005, in cfg, ref nextId);
        const double dtMeas = 1e-3;
        const double velGain = beta / dtMeas;
        const double r = 10.0;
        Assert.Equal(1u, tracks[0].TrackId);
        Assert.Equal(TrackLifecycleState.Firm, tracks[0].State);
        Assert.Equal(10000.0 + (alpha * r), tracks[0].CvState.X[0], 9);
        Assert.Equal(0.0, tracks[0].CvState.X[1]);
        Assert.Equal(0.0, tracks[0].CvState.X[2]);
        Assert.Equal(velGain * r, tracks[0].CvState.X[3], 9);
        Assert.Equal(0.0, tracks[0].CvState.X[4]);
        Assert.Equal(0.0, tracks[0].CvState.X[5]);
        AssertZeroComponents(in tracks[0], 6, 8);
        double r1 = 10010.0;
        double cross2 = ((r1 * 0.002) * (r1 * 0.002)) + 1e-6;
        const double rDiag = 25.000001;
        double[] expectedUpdateDiag =
        [
            rDiag, cross2, cross2,
            velGain * velGain * rDiag, velGain * velGain * cross2, velGain * velGain * cross2,
            1e-6, 1e-6, 1e-6,
        ];
        AssertDiagonalCovariance(in tracks[0].CvState, expectedUpdateDiag, 1e-9, "AlphaBeta update covariance");
        Assert.Equal(1.0, tracks[0].ModeProbCv);
        Assert.Equal(0.0, tracks[0].ModeProbCa);
        AssertCaMirrorsCv(in tracks[0]);
        Assert.Equal(0.0, tracks[0].LastRangeRateMps);

        // Query: linear p + v*dt, v, zero acceleration.
        const double dtQuery = 0.5;
        OrdnanceTrackEstimate est = TrackerAndFusion.QueryOrdnanceTrackEstimate(tracks, 1u, 0.0005 + dtQuery, in cfg);
        Assert.True(est.Valid);
        Assert.Equal(10000.0 + (alpha * r) + (velGain * r * dtQuery), est.PositionM.X, 9);
        Assert.Equal(0.0, est.PositionM.Y);
        Assert.Equal(0.0, est.PositionM.Z);
        Assert.Equal(velGain * r, est.VelocityMps.X, 9);
        Assert.Equal(0.0, est.VelocityMps.Y);
        Assert.Equal(0.0, est.VelocityMps.Z);
        AssertZeroVector(est.AccelerationMps2);

        // q is consumed from Imm.CvProcessNoiseM2ps3 by the prediction step (shown in the coasting test);
        // the other imm fields are inert for AlphaBeta. Also verify default-sentinel gains equal explicit defaults.
        TrackerConfig explicitDefaults = cfg with { AlphaGain = TrackerConfig.DefaultAlphaGain, BetaGain = TrackerConfig.DefaultBetaGain };
        TrackerConfig sentinel = cfg with { AlphaGain = 0.0, BetaGain = 0.0 };
        TrackSlot[] a = new TrackSlot[16];
        TrackSlot[] b = new TrackSlot[16];
        uint idA = 1;
        uint idB = 1;
        for (int k = 0; k < 12; k++)
        {
            double t = k * 0.1;
            Vec3d p = new(12000.0 - (180.0 * t), 300.0 - (40.0 * t), 4500.0);
            CcmOutcome det = MakeAccepted3D(p, new Vec3d(-180.0, -40.0, 0.0), target, includeDoppler: false);
            TrackerAndFusion.Step(a, [det], t, default, default, SensorCenterFreqHz, in sentinel, ref idA);
            TrackerAndFusion.Step(b, [det], t, default, default, SensorCenterFreqHz, in explicitDefaults, ref idB);
        }

        for (int k = 0; k < 16; k++)
        {
            AssertTrackBitwiseEqual(in a[k], in b[k]);
        }

        Assert.Equal(idA, idB);
        OrdnanceTrackEstimate qa = TrackerAndFusion.QueryOrdnanceTrackEstimate(a, 1u, 1.3, in sentinel);
        OrdnanceTrackEstimate qb = TrackerAndFusion.QueryOrdnanceTrackEstimate(b, 1u, 1.3, in explicitDefaults);
        AssertEstimatesBitwiseEqual(in qa, in qb);
        Assert.True(qa.Valid);
    }

    [Fact]
    public void AlphaBetaPredictInflatesDiagonalCovarianceWhileCoasting()
    {
        const double q = 0.2;
        TrackerConfig cfg = MakeConfig(RadarTrackerKind.AlphaBeta, initM: 1, initN: 2);
        Assert.Equal(q, cfg.Imm.CvProcessNoiseM2ps3);
        TrackSlot[] tracks = new TrackSlot[16];
        uint nextId = 1;
        EntityHandle target = EntityHandle.Create(91, 1);

        // Along +x, moving radially toward the sensor: Doppler seeds velocity (-200,0,0).
        StepOne(tracks, MakeAccepted3D(new Vec3d(10000.0, 0.0, 0.0), new Vec3d(-200.0, 0.0, 0.0), target, 5.0, 0.002, includeDoppler: true), 0.0, in cfg, ref nextId);
        Assert.Equal(TrackLifecycleState.Firm, tracks[0].State);
        Assert.Equal(10000.0, tracks[0].CvState.X[0]);
        Assert.Equal(-200.0, tracks[0].CvState.X[3], 9);
        Assert.Equal(-200.0, tracks[0].LastRangeRateMps, 9);

        // Coast for 0.5 s with no outcome: p += v*dt, pos diag += q*dt^3/3, vel diag += q*dt, accel 1e-6.
        const double dt = 0.5;
        StepNone(tracks, dt, in cfg, ref nextId);
        Assert.Equal(TrackLifecycleState.Coasting, tracks[0].State);
        Assert.Equal(10000.0 - (200.0 * dt), tracks[0].CvState.X[0], 9);
        Assert.Equal(0.0, tracks[0].CvState.X[1]);
        Assert.Equal(0.0, tracks[0].CvState.X[2]);
        Assert.Equal(-200.0, tracks[0].CvState.X[3], 9);
        Assert.Equal(0.0, tracks[0].CvState.X[4]);
        Assert.Equal(0.0, tracks[0].CvState.X[5]);
        AssertZeroComponents(in tracks[0], 6, 8);
        double posInflation = q * dt * dt * dt / 3.0;
        double velInflation = q * dt;
        double[] expectedDiag =
        [
            25.000001 + posInflation, 400.000001 + posInflation, 400.000001 + posInflation,
            2500.0 + velInflation, 2500.0 + velInflation, 2500.0 + velInflation,
            1e-6, 1e-6, 1e-6,
        ];
        AssertDiagonalCovariance(in tracks[0].CvState, expectedDiag, 1e-12, "AlphaBeta coast covariance");
        Assert.Equal(1.0, tracks[0].ModeProbCv);
        Assert.Equal(0.0, tracks[0].ModeProbCa);
        AssertCaMirrorsCv(in tracks[0]);
        AssertPositiveDefinite(in tracks[0].CvState.P);
        AssertPositiveDefinite(in tracks[0].CaState.P);

        // Coasting query keeps linear extrapolation with no acceleration decay.
        OrdnanceTrackEstimate est = TrackerAndFusion.QueryOrdnanceTrackEstimate(tracks, 1u, dt + 0.2, in cfg);
        Assert.True(est.Valid);
        Assert.Equal(10000.0 - (200.0 * dt) - (200.0 * 0.2), est.PositionM.X, 9);
        Assert.Equal(-200.0, est.VelocityMps.X, 9);
        AssertZeroVector(est.AccelerationMps2);
    }

    [Fact]
    public void AlphaBetaAngleOnlyUpdateCorrectsTransverselyWithoutCorruptingRange()
    {
        const double q = 0.2;
        TrackerConfig cfg = MakeConfig(RadarTrackerKind.AlphaBeta, initM: 1, initN: 2);
        TrackSlot[] tracks = new TrackSlot[16];
        uint nextId = 1;
        EntityHandle target = EntityHandle.Create(101, 1);
        Vec3d pos = new(20000.0, 0.0, 5000.0);
        double el = Math.Atan2(5000.0, 20000.0);

        StepOne(tracks, MakeAccepted3D(pos, default, target, 5.0, 0.005, includeDoppler: false), 0.0, in cfg, ref nextId);
        Assert.Equal(TrackLifecycleState.Firm, tracks[0].State);
        TrackSlot before = tracks[0];
        Assert.False(before.IsAngleOnly);
        double predRange = Math.Sqrt((pos.X * pos.X) + (pos.Y * pos.Y) + (pos.Z * pos.Z));
        double losX = pos.X / predRange;
        double losY = pos.Y / predRange;
        double losZ = pos.Z / predRange;

        // Angle-only strobe at t=0.1: az changes 0 -> 0.02 rad, range unchanged.
        const double dt = 0.1;
        const double newAz = 0.02;
        StepOne(tracks, MakeAngleOnly(newAz, el, target, 0.005), dt, in cfg, ref nextId);

        Assert.Equal(1u, tracks[0].TrackId);
        Assert.Equal(TrackLifecycleState.Firm, tracks[0].State);
        Assert.True(tracks[0].IsAngleOnly);
        Assert.Equal(newAz, tracks[0].LastAzRad);
        Assert.Equal(el, tracks[0].LastElRad);
        Assert.Equal(1.0, tracks[0].ModeProbCv);
        Assert.Equal(0.0, tracks[0].ModeProbCa);
        AssertCaMirrorsCv(in tracks[0]);
        AssertZeroComponents(in tracks[0], 6, 8);

        double px = tracks[0].CvState.X[0];
        double py = tracks[0].CvState.X[1];
        double pz = tracks[0].CvState.X[2];
        double vx = tracks[0].CvState.X[3];
        double vy = tracks[0].CvState.X[4];
        double vz = tracks[0].CvState.X[5];
        double dx = px - before.CvState.X[0];
        double dy = py - before.CvState.X[1];
        double dz = pz - before.CvState.X[2];
        double moved = Math.Sqrt((dx * dx) + (dy * dy) + (dz * dz));
        Assert.True(moved > 10.0, $"Expected a transverse angle-only correction, moved {moved:F3} m.");

        // Radial component along the old LOS is unchanged, so the 3D range state is not corrupted.
        double radialMove = (dx * losX) + (dy * losY) + (dz * losZ);
        Assert.True(Math.Abs(radialMove) < 1e-9, $"Angle-only radial position change {radialMove:E3} m must be zero.");
        double rangeAfter = Math.Sqrt((px * px) + (py * py) + (pz * pz));
        Assert.True(Math.Abs(rangeAfter - predRange) < 2.0,
            $"Angle-only update changed range by {rangeAfter - predRange:F4} m; expected only a second-order transverse effect.");
        double radialVel = (vx * losX) + (vy * losY) + (vz * losZ);
        Assert.True(Math.Abs(radialVel) < 1e-9, $"Angle-only radial velocity change {radialVel:E3} m/s must be zero.");
        double speed = Math.Sqrt((vx * vx) + (vy * vy) + (vz * vz));
        Assert.True(speed > 10.0, $"Expected transverse velocity from angle-only update, got {speed:F3} m/s.");

        // Exact fixed-gain update on the transverse residual r = (p_after - p_before) / alpha.
        const double alpha = 0.45;
        const double velGain = 0.15 / dt;
        Assert.Equal(before.CvState.X[0] + dx, px, 9);
        Assert.Equal(before.CvState.X[1] + dy, py, 9);
        Assert.Equal(before.CvState.X[2] + dz, pz, 9);
        Assert.Equal(velGain * (dx / alpha), vx, 9);
        Assert.Equal(velGain * (dy / alpha), vy, 9);
        Assert.Equal(velGain * (dz / alpha), vz, 9);

        // Covariance is left as predicted: the init rCart position block (rotated at non-zero elevation)
        // is inflated on the diagonal by q*dt^3/3 (position) and q*dt (velocity); nothing is reset.
        double posInflation = q * dt * dt * dt / 3.0;
        double velInflation = q * dt;
        for (int r = 0; r < 9; r++)
        {
            for (int c = 0; c < 9; c++)
            {
                int index = (r * 9) + c;
                double expected = before.CvState.P[index];
                if (r == c)
                {
                    if (r < 3)
                    {
                        expected += posInflation;
                    }
                    else if (r < 6)
                    {
                        expected += velInflation;
                    }
                }

                double actual = tracks[0].CvState.P[index];
                double allowed = 1e-12 * Math.Max(1.0, Math.Abs(expected));
                Assert.True(Math.Abs(actual - expected) <= allowed,
                    $"AlphaBeta angle-only covariance: P[{r},{c}] expected {expected:R}, got {actual:R}.");
            }
        }

        AssertPositiveDefinite(in tracks[0].CvState.P);
        AssertPositiveDefinite(in tracks[0].CaState.P);
    }

    [Fact]
    public void AlphaBetaFiveGManeuverShowsLargerSteadyStateLagThanImmKalman()
    {
        const double h = 0.2;
        const double accelMps2 = 49.05; // 5 g
        const int Updates = 40;
        const int Warmup = 20;
        Vec3d p0 = new(20000.0, 0.0, 5000.0);
        Vec3d v0 = new(0.0, 200.0, 0.0);
        Vec3d accel = new(-accelMps2, 0.0, 0.0);
        // Clean synthetic Full3D Range+Az+El stream (no Doppler) with a wide gate so the comparison
        // isolates steady-state kinematic lag rather than gate rejection: AlphaBeta's steady residual
        // (~-13 m along x) is accepted by both trackers.
        TrackerConfig immCfg = MakeConfig(RadarTrackerKind.ImmKalman, initM: 2, initN: 3) with { GateGamma = 1000.0 };
        TrackerConfig alphaBetaCfg = MakeConfig(RadarTrackerKind.AlphaBeta, initM: 2, initN: 3) with { GateGamma = 1000.0 };
        TrackSlot[] immTracks = new TrackSlot[16];
        TrackSlot[] alphaBetaTracks = new TrackSlot[16];
        uint immNextId = 1;
        uint alphaBetaNextId = 1;
        EntityHandle target = EntityHandle.Create(111, 1);

        double immPosErrSum = 0.0;
        double alphaBetaPosErrSum = 0.0;
        double immVelErrSum = 0.0;
        double alphaBetaVelErrSum = 0.0;
        int samples = 0;
        for (int k = 0; k < Updates; k++)
        {
            double t = k * h;
            Vec3d pTrue = new(p0.X + (v0.X * t) + (0.5 * accel.X * t * t), p0.Y + (v0.Y * t), p0.Z);
            Vec3d vTrue = new(v0.X + (accel.X * t), v0.Y + (accel.Y * t), v0.Z);
            CcmOutcome det = MakeAccepted3D(pTrue, vTrue, target, 1.0, 0.0002, includeDoppler: false);
            TrackerAndFusion.Step(immTracks, [det], t, default, default, SensorCenterFreqHz, in immCfg, ref immNextId);
            TrackerAndFusion.Step(alphaBetaTracks, [det], t, default, default, SensorCenterFreqHz, in alphaBetaCfg, ref alphaBetaNextId);

            Assert.Equal(k == 0 ? TrackLifecycleState.Tentative : TrackLifecycleState.Firm, immTracks[0].State);
            Assert.Equal(k == 0 ? TrackLifecycleState.Tentative : TrackLifecycleState.Firm, alphaBetaTracks[0].State);
            if (k < 1)
            {
                continue;
            }

            Assert.Equal(1u, immTracks[0].TrackId);
            Assert.Equal(1u, alphaBetaTracks[0].TrackId);
            Assert.Equal(target, immTracks[0].LastTargetHint);
            Assert.Equal(target, alphaBetaTracks[0].LastTargetHint);

            OrdnanceTrackEstimate immEst = TrackerAndFusion.QueryOrdnanceTrackEstimate(immTracks, 1u, t, in immCfg);
            OrdnanceTrackEstimate alphaBetaEst = TrackerAndFusion.QueryOrdnanceTrackEstimate(alphaBetaTracks, 1u, t, in alphaBetaCfg);
            Assert.True(immEst.Valid);
            Assert.True(alphaBetaEst.Valid);
            if (k >= Warmup)
            {
                immPosErrSum += Distance(immEst.PositionM, pTrue);
                alphaBetaPosErrSum += Distance(alphaBetaEst.PositionM, pTrue);
                immVelErrSum += Distance(immEst.VelocityMps, vTrue);
                alphaBetaVelErrSum += Distance(alphaBetaEst.VelocityMps, vTrue);
                samples++;
            }
        }

        Assert.Equal(Updates - Warmup, samples);
        Assert.Equal(TrackLifecycleState.Firm, immTracks[0].State);
        Assert.Equal(TrackLifecycleState.Firm, alphaBetaTracks[0].State);
        Assert.Equal(2u, immNextId);
        Assert.Equal(2u, alphaBetaNextId);
        AssertCaMirrorsCv(in alphaBetaTracks[0]);
        AssertZeroComponents(in alphaBetaTracks[0], 6, 8);
        Assert.True(immTracks[0].ModeProbCa > 0.5,
            $"Expected the IMM CA mode to engage during the 5G maneuver, got CA={immTracks[0].ModeProbCa:F3}.");
        AssertPositiveDefinite(in immTracks[0].CvState.P);
        AssertPositiveDefinite(in immTracks[0].CaState.P);
        AssertPositiveDefinite(in alphaBetaTracks[0].CvState.P);
        AssertPositiveDefinite(in alphaBetaTracks[0].CaState.P);

        double immMeanPos = immPosErrSum / samples;
        double alphaBetaMeanPos = alphaBetaPosErrSum / samples;
        double immMeanVel = immVelErrSum / samples;
        double alphaBetaMeanVel = alphaBetaVelErrSum / samples;
        Assert.True(alphaBetaMeanPos > immMeanPos + 2.0,
            $"Expected AlphaBeta 5G steady-state position lag > IMM + 2 m; AlphaBeta={alphaBetaMeanPos:F3} m, IMM={immMeanPos:F3} m.");
        Assert.True(alphaBetaMeanPos > 1.5 * immMeanPos,
            $"Expected AlphaBeta 5G position lag > 1.5x IMM; AlphaBeta={alphaBetaMeanPos:F3} m, IMM={immMeanPos:F3} m.");
        Assert.True(alphaBetaMeanVel > immMeanVel + 5.0,
            $"Expected AlphaBeta 5G velocity lag > IMM + 5 m/s; AlphaBeta={alphaBetaMeanVel:F3} m/s, IMM={immMeanVel:F3} m/s.");
    }

    // ---------------------------------------------------------------------
    // ImmKalman parity and Pk baseline digest
    // ---------------------------------------------------------------------

    [Fact]
    public void ImmKalmanDefaultAndExplicitProduceBitwiseIdenticalTrajectoryAndQuery()
    {
        TrackerConfig implicitCfg = MakeConfig();
        TrackerConfig explicitCfg = MakeConfig() with { Kind = RadarTrackerKind.ImmKalman, AlphaGain = 0.0, BetaGain = 0.0 };
        Assert.Equal(RadarTrackerKind.ImmKalman, implicitCfg.Kind);
        Assert.Equal(implicitCfg, explicitCfg);
        TrackSlot[] implicitTracks = new TrackSlot[16];
        TrackSlot[] explicitTracks = new TrackSlot[16];
        uint implicitId = 1;
        uint explicitId = 1;
        EntityHandle target = EntityHandle.Create(121, 1);
        Vec3d p0 = new(20000.0, 400.0, 5000.0);
        Vec3d v0 = new(0.0, 200.0, 0.0);
        Vec3d accel = new(-49.05, 0.0, 0.0);
        const double h = 0.1;

        for (int k = 0; k < 40; k++)
        {
            double t = k * h;
            Vec3d pTrue = new(p0.X + (0.5 * accel.X * t * t), p0.Y + (v0.Y * t), p0.Z);
            Vec3d vTrue = new(accel.X * t, v0.Y, 0.0);
            CcmOutcome det = MakeAccepted3D(pTrue, vTrue, target, includeDoppler: true);
            TrackerAndFusion.Step(implicitTracks, [det], t, default, default, SensorCenterFreqHz, in implicitCfg, ref implicitId);
            TrackerAndFusion.Step(explicitTracks, [det], t, default, default, SensorCenterFreqHz, in explicitCfg, ref explicitId);

            for (int i = 0; i < 16; i++)
            {
                AssertTrackBitwiseEqual(in implicitTracks[i], in explicitTracks[i]);
            }

            Assert.Equal(implicitId, explicitId);
            if (k >= 1)
            {
                for (double dtQuery = 0.0; dtQuery <= 0.5; dtQuery += 0.25)
                {
                    OrdnanceTrackEstimate a = TrackerAndFusion.QueryOrdnanceTrackEstimate(implicitTracks, 1u, t + dtQuery, in implicitCfg);
                    OrdnanceTrackEstimate b = TrackerAndFusion.QueryOrdnanceTrackEstimate(explicitTracks, 1u, t + dtQuery, in explicitCfg);
                    AssertEstimatesBitwiseEqual(in a, in b);
                    Assert.True(a.Valid);
                }
            }
        }

        Assert.Equal(TrackLifecycleState.Firm, implicitTracks[0].State);
        Assert.Equal(TrackLifecycleState.Firm, explicitTracks[0].State);
    }

    [Fact]
    public void DefaultPkMonteCarloDigestRemainsBaseline()
    {
        PkSuiteResult result = PkMonteCarlo.Run();
        Assert.Equal(0x6d20f4d89a5dd4c9UL, result.OutcomeDigest);
    }

    // ---------------------------------------------------------------------
    // Mixed-tier SimWorld integration, invariants and allocations
    // ---------------------------------------------------------------------

    [Fact]
    public void MixedTierWorldTracksAllErasWithCopyHashParityAndPositiveDefiniteCovariances()
    {
        SimDefSet assets = LoadReferenceWorldAssets();
        SimWorld world = CreateMixedTierWorld(assets, 7101UL, out MixedTierHandles handles);

        TrackSlot[] freyaTracks = new TrackSlot[SimWorld.MaxTracksPerSlot];
        TrackSlot[] wurzburgTracks = new TrackSlot[SimWorld.MaxTracksPerSlot];
        TrackSlot[] modernTracks = new TrackSlot[SimWorld.MaxTracksPerSlot];
        int nFreya = 0;
        int nWurzburg = 0;
        int nModern = 0;
        int firmTick = -1;
        for (int step = 0; step < 600; step++)
        {
            SimWorld.AdvanceSteps(ref world, default, 1, Dt);
            nFreya = world.GetActiveRadarTracks(handles.Freya, freyaTracks);
            nWurzburg = world.GetActiveRadarTracks(handles.Wurzburg, wurzburgTracks);
            nModern = world.GetActiveRadarTracks(handles.Modern, modernTracks);
            if (CountFirm(freyaTracks, nFreya) >= 1 && CountFirm(wurzburgTracks, nWurzburg) >= 1 && CountFirm(modernTracks, nModern) >= 1)
            {
                firmTick = (int)world.Tick;
                break;
            }
        }

        Assert.True(firmTick > 0,
            $"Expected Firm tracks on Freya, Würzburg and the modern AESA simultaneously; active counts were {nFreya}/{nWurzburg}/{nModern}.");
        Assert.Equal(16, world.GetRadarTrackCapacity(handles.Freya));
        Assert.Equal(1, world.GetRadarTrackCapacity(handles.Wurzburg));
        Assert.Equal(16, world.GetRadarTrackCapacity(handles.Modern));
        Assert.Equal(RadarTrackerKind.RawBlip, assets.Radars[FreyaKey].Tracker.Kind);
        Assert.Equal(RadarTrackerKind.RawBlip, assets.Radars[WurzburgKey].Tracker.Kind);
        Assert.Equal(RadarTrackerKind.ImmKalman, assets.Radars["reference/modern/aesa-radar.simdef"].Tracker.Kind);

        double simTime = world.Tick * Dt;

        // Freya: default 16-slot raw_blip radar with the broad WWII search beam; tracks at least Freya's beam-aspect target.
        Assert.Equal(TrackLifecycleState.Firm, freyaTracks[0].State);
        int freyaFirm = CountFirm(freyaTracks, nFreya);
        Assert.True(freyaFirm >= 1);
        bool freyaTracksTargetA = false;
        for (int i = 0; i < nFreya; i++)
        {
            AssertNotDropped(freyaTracks[i]);
            if (freyaTracks[i].State == TrackLifecycleState.Firm && freyaTracks[i].LastTargetHint == handles.FreyaTarget)
            {
                freyaTracksTargetA = true;
            }

            AssertRawBlipTrack(in freyaTracks[i], "Freya");
            if (freyaTracks[i].State == TrackLifecycleState.Firm)
            {
                Assert.True(world.TryGetRadarTrackEstimate(handles.Freya, freyaTracks[i].TrackId, simTime, out OrdnanceTrackEstimate est));
                Assert.True(est.Valid);
                Assert.Equal(freyaTracks[i].CvState.X[0], est.PositionM.X);
                Assert.Equal(freyaTracks[i].CvState.X[1], est.PositionM.Y);
                Assert.Equal(freyaTracks[i].CvState.X[2], est.PositionM.Z);
                AssertZeroVector(est.VelocityMps);
                AssertZeroVector(est.AccelerationMps2);
            }
        }

        Assert.True(freyaTracksTargetA, "Freya expected a Firm raw-blip track on the WWII beam-aspect target.");

        // Würzburg-Riese: raw_blip capped at one track slot by max_tracks: 1.
        Assert.Equal(1, nWurzburg);
        Assert.Equal(TrackLifecycleState.Firm, wurzburgTracks[0].State);
        AssertNotDropped(wurzburgTracks[0]);
        AssertRawBlipTrack(in wurzburgTracks[0], "Würzburg");
        Assert.True(world.TryGetRadarTrackEstimate(handles.Wurzburg, wurzburgTracks[0].TrackId, simTime, out OrdnanceTrackEstimate wurzburgEst));
        Assert.True(wurzburgEst.Valid);
        Assert.Equal(wurzburgTracks[0].CvState.X[0], wurzburgEst.PositionM.X);
        Assert.Equal(wurzburgTracks[0].CvState.X[1], wurzburgEst.PositionM.Y);
        Assert.Equal(wurzburgTracks[0].CvState.X[2], wurzburgEst.PositionM.Z);
        AssertZeroVector(wurzburgEst.VelocityMps);
        AssertZeroVector(wurzburgEst.AccelerationMps2);

        // Modern AESA: legacy 2-model IMM, non-degenerate mode probabilities and a live kinematic estimate.
        Assert.True(nModern >= 1);
        int modernFirm = CountFirm(modernTracks, nModern);
        Assert.True(modernFirm >= 1);
        bool modernFirmVelocity = false;
        for (int i = 0; i < nModern; i++)
        {
            AssertNotDropped(modernTracks[i]);
            TrackSlot trk = modernTracks[i];
            Assert.Equal(RadarTrackerKind.ImmKalman, assets.Radars["reference/modern/aesa-radar.simdef"].Tracker.Kind);
            Assert.True(trk.ModeProbCv > 0.0 && trk.ModeProbCa > 0.0);
            Assert.True(Math.Abs((trk.ModeProbCv + trk.ModeProbCa) - 1.0) <= 1e-9);
            Assert.True(trk.IsAngleOnly == false);
            AssertPositiveDefinite(in trk.CvState.P);
            AssertPositiveDefinite(in trk.CaState.P);
            if (trk.State == TrackLifecycleState.Firm)
            {
                Assert.True(world.TryGetRadarTrackEstimate(handles.Modern, trk.TrackId, simTime, out OrdnanceTrackEstimate est));
                Assert.True(est.Valid);
                double speed = Math.Sqrt((est.VelocityMps.X * est.VelocityMps.X) + (est.VelocityMps.Y * est.VelocityMps.Y) + (est.VelocityMps.Z * est.VelocityMps.Z));
                if (speed > 20.0)
                {
                    modernFirmVelocity = true;
                }
            }
        }

        Assert.True(modernFirmVelocity, "Expected the modern IMM track to report a live non-zero velocity estimate.");

#if SIM_INVARIANTS
        for (int i = 0; i < nFreya; i++)
        {
            TrackerAndFusion.AssertTrackInvariants(in freyaTracks[i], RadarTrackerKind.RawBlip);
        }

        for (int i = 0; i < nWurzburg; i++)
        {
            TrackerAndFusion.AssertTrackInvariants(in wurzburgTracks[i], RadarTrackerKind.RawBlip);
        }

        for (int i = 0; i < nModern; i++)
        {
            TrackerAndFusion.AssertTrackInvariants(in modernTracks[i], RadarTrackerKind.ImmKalman);
        }
#endif

        // CopyTo / ComputeStateHash parity: capture snapshot, scratch clone isolation, restore and replay.
        byte[] hashWorld = Hash(in world);
        SimSnapshot snapshot = SimWorld.CaptureSnapshot(in world);
        Assert.Equal(world.Tick, snapshot.State.Tick);
        SimWorld snapshotState = snapshot.State;
        byte[] hashSnapshot = Hash(in snapshotState);
        Assert.Equal(hashWorld, hashSnapshot);

        SimWorld scratch = SimWorld.CreateMultiBody(Dt, 0UL, 16, 4096, assets.ConfigSetHash, trackPoolCapacity: world.TrackPoolCapacity);
        SimWorld.CloneForScratch(in world, ref scratch);
        Assert.Equal(hashWorld, Hash(in scratch));

        SimWorld.AdvanceSteps(ref scratch, default, 12, Dt);
        Assert.Equal(hashWorld, Hash(in world)); // scratch work cannot perturb the source world
        Assert.NotEqual(hashWorld, Hash(in scratch));

        SimWorld.AdvanceSteps(ref world, default, 12, Dt);
        Assert.Equal(Hash(in world), Hash(in scratch)); // same state -> same continuation

        SimWorld replay = SimWorld.CreateMultiBody(Dt, 0UL, 16, 4096, assets.ConfigSetHash, trackPoolCapacity: world.TrackPoolCapacity);
        Assert.True(SimWorld.TryRestoreSnapshot(in snapshot, ref replay));
        Assert.Equal(hashSnapshot, Hash(in replay));
        SimWorld.AdvanceSteps(ref replay, default, 12, Dt);
        Assert.Equal(Hash(in scratch), Hash(in replay));
        SimWorld.AdvanceSteps(ref world, default, 12, Dt);
        SimWorld.AdvanceSteps(ref replay, default, 12, Dt);
        Assert.Equal(Hash(in world), Hash(in replay));

        // The tiers are still alive after restore/replay.
        Assert.True(world.GetActiveRadarTracks(handles.Freya, freyaTracks) >= 1);
        Assert.Equal(1, world.GetActiveRadarTracks(handles.Wurzburg, wurzburgTracks));
        Assert.True(world.GetActiveRadarTracks(handles.Modern, modernTracks) >= 1);
    }

    [Fact]
    public void WarmedMixedTierWorldAdvanceAllocatesZeroBytesAndGen0()
    {
        SimDefSet assets = LoadReferenceWorldAssets();
        SimWorld world = CreateMixedTierWorld(assets, 7102UL, out MixedTierHandles handles);
        TrackSlot[] freyaTracks = new TrackSlot[SimWorld.MaxTracksPerSlot];
        TrackSlot[] wurzburgTracks = new TrackSlot[SimWorld.MaxTracksPerSlot];
        TrackSlot[] modernTracks = new TrackSlot[SimWorld.MaxTracksPerSlot];
        uint freyaTrackId = 0;
        uint wurzburgTrackId = 0;
        uint modernTrackId = 0;

        // Warm up every tier until all three radars hold Firm tracks, then let JIT/tiering settle.
        for (int step = 0; step < 600; step++)
        {
            SimWorld.AdvanceSteps(ref world, default, 1, Dt);
            int nFreya = world.GetActiveRadarTracks(handles.Freya, freyaTracks);
            int nWurzburg = world.GetActiveRadarTracks(handles.Wurzburg, wurzburgTracks);
            int nModern = world.GetActiveRadarTracks(handles.Modern, modernTracks);
            freyaTrackId = FirstFirmTrackId(freyaTracks, nFreya);
            wurzburgTrackId = FirstFirmTrackId(wurzburgTracks, nWurzburg);
            modernTrackId = FirstFirmTrackId(modernTracks, nModern);
            if (freyaTrackId != 0 && wurzburgTrackId != 0 && modernTrackId != 0)
            {
                break;
            }
        }

        Assert.NotEqual(0u, freyaTrackId);
        Assert.NotEqual(0u, wurzburgTrackId);
        Assert.NotEqual(0u, modernTrackId);
        SimWorld.AdvanceSteps(ref world, default, 24, Dt);
        bool warmFreya = world.TryGetRadarTrackEstimate(handles.Freya, freyaTrackId, world.Tick * Dt, out _);
        bool warmWurzburg = world.TryGetRadarTrackEstimate(handles.Wurzburg, wurzburgTrackId, world.Tick * Dt, out _);
        bool warmModern = world.TryGetRadarTrackEstimate(handles.Modern, modernTrackId, world.Tick * Dt, out _);
        Assert.True(warmFreya);
        Assert.True(warmWurzburg);
        Assert.True(warmModern);

        long allocBefore = GC.GetAllocatedBytesForCurrentThread();
        int gen0Before = GC.CollectionCount(0);
        SimWorld.AdvanceSteps(ref world, default, 24, Dt);
        double queryTimeS = world.Tick * Dt;
        int freyaCapacity = world.GetRadarTrackCapacity(handles.Freya);
        int wurzburgCapacity = world.GetRadarTrackCapacity(handles.Wurzburg);
        int modernCapacity = world.GetRadarTrackCapacity(handles.Modern);
        int activeFreya = world.GetActiveRadarTracks(handles.Freya, freyaTracks);
        int activeWurzburg = world.GetActiveRadarTracks(handles.Wurzburg, wurzburgTracks);
        int activeModern = world.GetActiveRadarTracks(handles.Modern, modernTracks);
        bool qFreya = world.TryGetRadarTrackEstimate(handles.Freya, freyaTrackId, queryTimeS, out OrdnanceTrackEstimate freyaEstimate);
        bool qWurzburg = world.TryGetRadarTrackEstimate(handles.Wurzburg, wurzburgTrackId, queryTimeS, out OrdnanceTrackEstimate wurzburgEstimate);
        bool qModern = world.TryGetRadarTrackEstimate(handles.Modern, modernTrackId, queryTimeS, out OrdnanceTrackEstimate modernEstimate);
        long allocAfter = GC.GetAllocatedBytesForCurrentThread();
        int gen0After = GC.CollectionCount(0);

        // Assertions run after the measured region so failure formatting cannot perturb the counters.
        Assert.Equal(0L, allocAfter - allocBefore);
        Assert.Equal(gen0Before, gen0After);
        Assert.Equal(16, freyaCapacity);
        Assert.Equal(1, wurzburgCapacity);
        Assert.Equal(16, modernCapacity);
        Assert.True(activeFreya >= 1);
        Assert.Equal(1, activeWurzburg);
        Assert.True(activeModern >= 1);
        Assert.True(qFreya);
        Assert.True(qWurzburg);
        Assert.True(qModern);
        Assert.True(freyaEstimate.Valid);
        Assert.True(wurzburgEstimate.Valid);
        Assert.True(modernEstimate.Valid);
        AssertZeroVector(freyaEstimate.VelocityMps);
        AssertZeroVector(wurzburgEstimate.VelocityMps);
        double modernSpeed = Math.Sqrt(
            (modernEstimate.VelocityMps.X * modernEstimate.VelocityMps.X) +
            (modernEstimate.VelocityMps.Y * modernEstimate.VelocityMps.Y) +
            (modernEstimate.VelocityMps.Z * modernEstimate.VelocityMps.Z));
        Assert.True(modernSpeed > 20.0, $"Expected a live modern IMM velocity estimate, got {modernSpeed:F2} m/s.");
    }

    [Fact]
    public void WarmedKernelStepAndQueryAllocateZeroAcrossAllThreeTiers()
    {
        (long bytes, int gen0) imm = MeasureWarmedTierAllocation(MakeConfig(RadarTrackerKind.ImmKalman, initM: 2, initN: 3));
        (long bytes, int gen0) alphaBeta = MeasureWarmedTierAllocation(MakeConfig(RadarTrackerKind.AlphaBeta, initM: 2, initN: 3));
        (long bytes, int gen0) rawBlip = MeasureWarmedTierAllocation(MakeConfig(RadarTrackerKind.RawBlip, initM: 2, initN: 3) with { GateGamma = 500.0 });
        Assert.Equal(0L, imm.bytes);
        Assert.Equal(0, imm.gen0);
        Assert.Equal(0L, alphaBeta.bytes);
        Assert.Equal(0, alphaBeta.gen0);
        Assert.Equal(0L, rawBlip.bytes);
        Assert.Equal(0, rawBlip.gen0);
    }

    // ---------------------------------------------------------------------
    // Helpers: tracker configs and detections
    // ---------------------------------------------------------------------

    private static TrackerConfig MakeConfig(RadarTrackerKind kind = RadarTrackerKind.ImmKalman, double alphaGain = 0.0, double betaGain = 0.0, byte initM = 2, byte initN = 3) => new()
    {
        InitM = initM,
        InitN = initN,
        CoastThresholdS = 0.25,
        DropThresholdS = 1.0,
        GateGamma = 25.0,
        DefaultAngleRangeM = 15_000.0,
        AccelDecayTauS = 2.0,
        Imm = new ImmModelParams
        {
            CvProcessNoiseM2ps3 = 0.2,
            CaProcessNoiseM2ps5 = 50.0,
            TransitionCvToCv = 0.92,
            TransitionCaToCa = 0.92,
            InitialVelSigmaMps = 50.0,
            InitialAccelSigmaMps2 = 10.0,
        },
        Kind = kind,
        AlphaGain = alphaGain,
        BetaGain = betaGain,
    };

    private static CcmOutcome MakeAccepted3D(Vec3d posM, Vec3d velMps, EntityHandle target, double rangeSigmaM = 5.0, double angleSigmaRad = 0.002, bool includeDoppler = true)
    {
        double r = Math.Sqrt((posM.X * posM.X) + (posM.Y * posM.Y) + (posM.Z * posM.Z));
        double az = Math.Atan2(posM.Y, posM.X);
        double el = Math.Atan2(posM.Z, Math.Sqrt((posM.X * posM.X) + (posM.Y * posM.Y)));
        double vr = ((velMps.X * posM.X) + (velMps.Y * posM.Y) + (velMps.Z * posM.Z)) / Math.Max(1.0, r);
        double lambda = RfMath.SpeedOfLightMps / SensorCenterFreqHz;
        MeasurementMask mask = MeasurementMask.Range | MeasurementMask.Azimuth | MeasurementMask.Elevation;
        if (includeDoppler)
        {
            mask |= MeasurementMask.Doppler;
        }

        return new CcmOutcome
        {
            Accepted = true,
            Detection = new RfDetection
            {
                Source = EntityHandle.Create(1, 1),
                Target = target,
                Kind = RfMeasurementKind.Full3D,
                Mask = mask,
                Band = RfBand.X,
                CenterFrequencyHz = SensorCenterFreqHz,
                RangeM = r,
                AzRad = az,
                ElRad = el,
                DopplerHz = includeDoppler ? (-2.0 * vr) / lambda : 0.0,
                RangeSigmaM = rangeSigmaM,
                AngleSigmaRad = angleSigmaRad,
                DopplerSigmaHz = 100.0,
                SinrLin = 20.0,
                SnrLin = 20.0,
            },
        };
    }

    private static CcmOutcome MakeAngleOnly(double azRad, double elRad, EntityHandle target, double angleSigmaRad)
    {
        return new CcmOutcome
        {
            Accepted = true,
            HojFallback = true,
            Detection = new RfDetection
            {
                Source = EntityHandle.Create(1, 1),
                Target = target,
                Kind = RfMeasurementKind.AngleOnlyStrobe,
                Mask = MeasurementMask.Azimuth | MeasurementMask.Elevation,
                Band = RfBand.X,
                CenterFrequencyHz = SensorCenterFreqHz,
                AzRad = azRad,
                ElRad = elRad,
                AngleSigmaRad = angleSigmaRad,
                SinrLin = 20.0,
                SnrLin = 20.0,
            },
        };
    }

    private static CcmOutcome MakeDopplerOnly(Vec3d posM, Vec3d velMps, EntityHandle target)
    {
        double r = Math.Sqrt((posM.X * posM.X) + (posM.Y * posM.Y) + (posM.Z * posM.Z));
        double vr = ((velMps.X * posM.X) + (velMps.Y * posM.Y) + (velMps.Z * posM.Z)) / Math.Max(1.0, r);
        double lambda = RfMath.SpeedOfLightMps / SensorCenterFreqHz;
        return new CcmOutcome
        {
            Accepted = true,
            Detection = new RfDetection
            {
                Source = EntityHandle.Create(1, 1),
                Target = target,
                Kind = RfMeasurementKind.VelocityAngleOnly,
                Mask = MeasurementMask.Doppler,
                Band = RfBand.X,
                CenterFrequencyHz = SensorCenterFreqHz,
                DopplerHz = (-2.0 * vr) / lambda,
                DopplerSigmaHz = 100.0,
                SinrLin = 20.0,
                SnrLin = 20.0,
            },
        };
    }

    private static void StepOne(TrackSlot[] tracks, CcmOutcome outcome, double timeS, in TrackerConfig cfg, ref uint nextId)
    {
        CcmOutcome[] outcomes = [outcome];
        TrackerAndFusion.Step(tracks, outcomes, timeS, default, default, SensorCenterFreqHz, in cfg, ref nextId);
    }

    private static void StepNone(TrackSlot[] tracks, double timeS, in TrackerConfig cfg, ref uint nextId)
    {
        TrackerAndFusion.Step(tracks, [], timeS, default, default, SensorCenterFreqHz, in cfg, ref nextId);
    }

    private static (long Bytes, int Gen0) MeasureWarmedTierAllocation(TrackerConfig cfg)
    {
        const int WarmupSteps = 24;
        const int MeasuredSteps = 48;
        TrackSlot[] tracks = new TrackSlot[16];
        CcmOutcome[] outcomes = new CcmOutcome[1];
        uint nextId = 1;
        double t = 0.0;
        long measuredBytes = -1;
        int measuredGen0 = -1;
        for (int phase = 0; phase < 2; phase++)
        {
            int steps = phase == 0 ? WarmupSteps : MeasuredSteps;
            long allocBefore = GC.GetAllocatedBytesForCurrentThread();
            int gen0Before = GC.CollectionCount(0);
            for (int k = 0; k < steps; k++)
            {
                t += 0.1;
                int stepIndex = (phase * WarmupSteps) + k;
                Vec3d targetPos = new(10000.0 - (20.0 * stepIndex), 0.0, 5000.0);
                outcomes[0] = MakeAccepted3D(targetPos, new Vec3d(-200.0, 0.0, 0.0), EntityHandle.Create(2, 1), 5.0, 0.002, includeDoppler: true);
                TrackerAndFusion.Step(tracks, outcomes, t, default, default, SensorCenterFreqHz, in cfg, ref nextId);
                _ = TrackerAndFusion.QueryOrdnanceTrackEstimate(tracks, 1u, t + 0.05, in cfg);
            }

            long allocated = GC.GetAllocatedBytesForCurrentThread() - allocBefore;
            int gen0 = GC.CollectionCount(0) - gen0Before;
            if (phase == 1)
            {
                measuredBytes = allocated;
                measuredGen0 = gen0;
            }
        }

        // The warmed measured region must have tracked a Firm target and answered a valid query,
        // so zero-allocation success cannot be vacuous.
        Assert.Equal(1u, tracks[0].TrackId);
        Assert.Equal(TrackLifecycleState.Firm, tracks[0].State);
        Assert.True(TrackerAndFusion.QueryOrdnanceTrackEstimate(tracks, 1u, t + 0.05, in cfg).Valid);

        return (measuredBytes, measuredGen0);
    }

    // ---------------------------------------------------------------------
    // Helpers: YAML, binary packs and validation
    // ---------------------------------------------------------------------

    private static string RadarYaml(string trackerBlock) => RadarBodyYaml + "\ntracker:\n" + trackerBlock;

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

    private static void AssertBakeRejected(string yaml) =>
        Assert.Throws<InvalidDataException>(() => ConfigBaker.Bake(yaml));

    private static void AssertNonImmInertDefaults(TrackerConfig tracker)
    {
        Assert.Equal(2.0, tracker.Imm.CvProcessNoiseM2ps3);
        Assert.Equal(20.0, tracker.Imm.CaProcessNoiseM2ps5);
        Assert.Equal(0.96, tracker.Imm.TransitionCvToCv);
        Assert.Equal(0.92, tracker.Imm.TransitionCaToCa);
        Assert.Equal(40.0, tracker.Imm.InitialVelSigmaMps);
        Assert.Equal(20.0, tracker.Imm.InitialAccelSigmaMps2);
    }

    private static byte[] BakeModularTracker(string inlineYaml, string trackerBody)
    {
        const string Marker = "\ntracker:\n";
        int index = inlineYaml.IndexOf(Marker, StringComparison.Ordinal);
        Assert.True(index >= 0, "Inline radar YAML must contain a tracker mapping.");
        string head = inlineYaml[..(index + Marker.Length)];
        string modularYaml = head + "  ref: components/radar_tracker.yaml\n";
        string component = "component: radar_tracker\nspec:\n" + trackerBody;
        return ConfigBaker.Bake(modularYaml, path => path == "components/radar_tracker.yaml"
            ? component
            : throw new InvalidDataException($"Unexpected component reference '{path}'."));
    }

    private static byte[] TrackerPayload(byte kind, double alphaGain, double betaGain)
    {
        byte[] payload = new byte[TrackerPayloadBytes];
        payload[0] = kind;
        BinaryPrimitives.WriteDoubleLittleEndian(payload.AsSpan(1), alphaGain);
        BinaryPrimitives.WriteDoubleLittleEndian(payload.AsSpan(9), betaGain);
        return payload;
    }

    private static double ReadDouble(byte[] pack, int offset) =>
        BinaryPrimitives.ReadDoubleLittleEndian(pack.AsSpan(offset));

    private static void AssertSection20Header(byte[] pack, int offset)
    {
        Assert.Equal((ushort)TrackerSectionId, BinaryPrimitives.ReadUInt16LittleEndian(pack.AsSpan(offset)));
        Assert.Equal((ushort)0, BinaryPrimitives.ReadUInt16LittleEndian(pack.AsSpan(offset + 2)));
        Assert.Equal((ushort)1, BinaryPrimitives.ReadUInt16LittleEndian(pack.AsSpan(offset + 4)));
        Assert.Equal((ushort)0, BinaryPrimitives.ReadUInt16LittleEndian(pack.AsSpan(offset + 6)));
        Assert.Equal((uint)TrackerPayloadBytes, BinaryPrimitives.ReadUInt32LittleEndian(pack.AsSpan(offset + 8)));
    }

    private static int ReadSectionCount(byte[] pack) =>
        BinaryPrimitives.ReadUInt16LittleEndian(pack.AsSpan(14));

    private static int FindSectionOffset(byte[] pack, ushort targetSectionId)
    {
        int count = ReadSectionCount(pack);
        int offset = HeaderSize;
        for (int i = 0; i < count; i++)
        {
            ushort id = BinaryPrimitives.ReadUInt16LittleEndian(pack.AsSpan(offset));
            uint len = BinaryPrimitives.ReadUInt32LittleEndian(pack.AsSpan(offset + 8));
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

    private static byte[] TruncatePack(byte[] pack, int length)
    {
        byte[] result = new byte[length];
        Array.Copy(pack, result, length);
        BinaryPrimitives.WriteUInt32LittleEndian(result.AsSpan(16), (uint)(length - HeaderSize));
        return result;
    }

    private static byte[] BuildMalformedTrackerPack(string mutation)
    {
        byte[] legacy = ConfigBaker.Bake(RadarYaml(LegacyTrackerKeys + DefaultImmBlock));
        byte[] alphaBeta = ConfigBaker.Bake(RadarYaml("  kind: alpha_beta\n  alpha_gain: 0.6\n  beta_gain: 0.25\n" + LegacyTrackerKeys));
        int offset = FindSectionOffset(alphaBeta, TrackerSectionId);
        Assert.True(offset >= HeaderSize);
        switch (mutation)
        {
            case "truncated-header":
                return TruncatePack(alphaBeta, offset + 6);
            case "truncated-payload":
                return TruncatePack(alphaBeta, offset + SectionHeaderSize + 9);
            case "short-declared-payload":
                {
                    byte[] mutated = (byte[])alphaBeta.Clone();
                    BinaryPrimitives.WriteUInt32LittleEndian(mutated.AsSpan(offset + 8), 16u);
                    return TruncatePack(mutated, offset + SectionHeaderSize + 16);
                }

            case "empty-payload":
                return AppendSection(legacy, TrackerSectionId, 0, 1, ReadOnlySpan<byte>.Empty);
            case "short-payload":
                return AppendSection(legacy, TrackerSectionId, 0, 1, new byte[] { 1 });
            case "oversized-payload":
                return AppendSection(legacy, TrackerSectionId, 0, 1, new byte[TrackerPayloadBytes + 1]);
            case "wrong-flags":
                return AppendSection(legacy, TrackerSectionId, 1, 1, TrackerPayload((byte)RadarTrackerKind.AlphaBeta, 0.45, 0.15));
            case "wrong-version":
                return AppendSection(legacy, TrackerSectionId, 0, 2, TrackerPayload((byte)RadarTrackerKind.AlphaBeta, 0.45, 0.15));
            case "duplicate-section":
                return AppendSection(alphaBeta, TrackerSectionId, 0, 1, TrackerPayload((byte)RadarTrackerKind.RawBlip, 0.0, 0.0));
            case "imm-kind-in-section":
                return AppendSection(legacy, TrackerSectionId, 0, 1, TrackerPayload((byte)RadarTrackerKind.ImmKalman, 0.45, 0.15));
            case "unknown-kind-3":
                return AppendSection(legacy, TrackerSectionId, 0, 1, TrackerPayload(3, 0.45, 0.15));
            case "unknown-kind-255":
                return AppendSection(legacy, TrackerSectionId, 0, 1, TrackerPayload(255, 0.45, 0.15));
            case "alpha-beta-zero-gains":
                return AppendSection(legacy, TrackerSectionId, 0, 1, TrackerPayload((byte)RadarTrackerKind.AlphaBeta, 0.0, 0.0));
            case "alpha-beta-zero-alpha":
                return AppendSection(legacy, TrackerSectionId, 0, 1, TrackerPayload((byte)RadarTrackerKind.AlphaBeta, 0.0, 0.15));
            case "alpha-beta-zero-beta":
                return AppendSection(legacy, TrackerSectionId, 0, 1, TrackerPayload((byte)RadarTrackerKind.AlphaBeta, 0.45, 0.0));
            case "alpha-beta-negative-alpha":
                return AppendSection(legacy, TrackerSectionId, 0, 1, TrackerPayload((byte)RadarTrackerKind.AlphaBeta, -0.2, 0.15));
            case "alpha-beta-alpha-above-one":
                return AppendSection(legacy, TrackerSectionId, 0, 1, TrackerPayload((byte)RadarTrackerKind.AlphaBeta, 1.0001, 0.15));
            case "alpha-beta-nan-alpha":
                return AppendSection(legacy, TrackerSectionId, 0, 1, TrackerPayload((byte)RadarTrackerKind.AlphaBeta, double.NaN, 0.15));
            case "alpha-beta-inf-beta":
                return AppendSection(legacy, TrackerSectionId, 0, 1, TrackerPayload((byte)RadarTrackerKind.AlphaBeta, 0.45, double.PositiveInfinity));
            case "alpha-beta-negative-beta":
                return AppendSection(legacy, TrackerSectionId, 0, 1, TrackerPayload((byte)RadarTrackerKind.AlphaBeta, 0.45, -0.1));
            case "raw-blip-alpha-gain":
                return AppendSection(legacy, TrackerSectionId, 0, 1, TrackerPayload((byte)RadarTrackerKind.RawBlip, 0.45, 0.0));
            case "raw-blip-beta-gain":
                return AppendSection(legacy, TrackerSectionId, 0, 1, TrackerPayload((byte)RadarTrackerKind.RawBlip, 0.0, 0.15));
            case "raw-blip-both-gains":
                return AppendSection(legacy, TrackerSectionId, 0, 1, TrackerPayload((byte)RadarTrackerKind.RawBlip, 0.45, 0.15));
            case "raw-blip-nan-alpha":
                return AppendSection(legacy, TrackerSectionId, 0, 1, TrackerPayload((byte)RadarTrackerKind.RawBlip, double.NaN, 0.0));
            case "raw-blip-negative-beta":
                return AppendSection(legacy, TrackerSectionId, 0, 1, TrackerPayload((byte)RadarTrackerKind.RawBlip, 0.0, -0.15));
            default:
                throw new InvalidOperationException($"Unknown malformed-pack mutation '{mutation}'.");
        }
    }

    // ---------------------------------------------------------------------
    // Helpers: state/covariance assertions
    // ---------------------------------------------------------------------

    private static void AssertSameBits(double expected, double actual, string what)
    {
        long e = BitConverter.DoubleToInt64Bits(expected);
        long a = BitConverter.DoubleToInt64Bits(actual);
        Assert.True(e == a, $"{what}: expected 0x{e:X16} ({expected:R}), got 0x{a:X16} ({actual:R}).");
    }

    private static void AssertZeroVector(Vec3d v)
    {
        Assert.Equal(0.0, v.X);
        Assert.Equal(0.0, v.Y);
        Assert.Equal(0.0, v.Z);
    }

    private static void AssertZeroComponents(in TrackSlot trk, int first, int last)
    {
        for (int i = first; i <= last; i++)
        {
            Assert.Equal(0.0, trk.CvState.X[i]);
            Assert.Equal(0.0, trk.CaState.X[i]);
        }
    }

    private static void AssertRawBlipZeroRate(in TrackSlot trk)
    {
        for (int i = 3; i < 9; i++)
        {
            AssertSameBits(0.0, trk.CvState.X[i], $"RawBlip Cv.X[{i}] must be exactly zero");
            AssertSameBits(0.0, trk.CaState.X[i], $"RawBlip Ca.X[{i}] must be exactly zero");
        }
    }

    private static void AssertCaMirrorsCv(in TrackSlot trk)
    {
        Assert.Equal(1.0, trk.ModeProbCv);
        Assert.Equal(0.0, trk.ModeProbCa);
        for (int i = 0; i < 9; i++)
        {
            AssertSameBits(trk.CvState.X[i], trk.CaState.X[i], $"Ca.X[{i}] must mirror Cv.X[{i}] bit-for-bit");
        }

        for (int i = 0; i < 81; i++)
        {
            AssertSameBits(trk.CvState.P[i], trk.CaState.P[i], $"Ca.P[{i}] must mirror Cv.P[{i}] bit-for-bit");
        }
    }

    private static void AssertPositiveDefinite(in CovMatrix9 p)
    {
        Span<double> l = stackalloc double[81];
        l.Clear();
        for (int r = 0; r < 9; r++)
        {
            for (int c = 0; c <= r; c++)
            {
                double prc = p[(r * 9) + c];
                double pcr = p[(c * 9) + r];
                Assert.True(double.IsFinite(prc) && double.IsFinite(pcr), $"Covariance entry ({r},{c}) is non-finite.");
                Assert.True(Math.Abs(prc - pcr) <= 1e-6 * Math.Max(1.0, Math.Abs(prc)),
                    $"Covariance is asymmetric at ({r},{c}): {prc:R} vs {pcr:R}.");
                double sum = prc;
                for (int k = 0; k < c; k++)
                {
                    sum -= l[(r * 9) + k] * l[(c * 9) + k];
                }

                if (r == c)
                {
                    Assert.True(sum > 0.0, $"Covariance is not positive definite: pivot {r} = {sum:R}.");
                    l[(r * 9) + c] = Math.Sqrt(sum);
                }
                else
                {
                    l[(r * 9) + c] = sum / l[(c * 9) + c];
                }
            }
        }
    }

    private static void AssertCovarianceIsDiagonal(in ImmFilterState state, double tolerance, string label)
    {
        for (int r = 0; r < 9; r++)
        {
            for (int c = 0; c < 9; c++)
            {
                double value = state.P[(r * 9) + c];
                if (r == c)
                {
                    Assert.True(double.IsFinite(value) && value > 0.0, $"{label}: diagonal P[{r},{r}] = {value:R} must be positive.");
                }
                else
                {
                    Assert.True(Math.Abs(value) <= tolerance, $"{label}: off-diagonal P[{r},{c}] = {value:R} must be zero.");
                }
            }
        }
    }

    private static void AssertDiagonalCovariance(in ImmFilterState state, double[] expectedDiag, double tolerance, string label)
    {
        for (int r = 0; r < 9; r++)
        {
            for (int c = 0; c < 9; c++)
            {
                double actual = state.P[(r * 9) + c];
                if (r == c)
                {
                    double expected = expectedDiag[r];
                    double allowed = tolerance * Math.Max(1.0, Math.Abs(expected));
                    Assert.True(Math.Abs(actual - expected) <= allowed,
                        $"{label}: P[{r},{r}] expected {expected:R}, got {actual:R} (allowed {allowed:R}).");
                }
                else
                {
                    Assert.Equal(0.0, actual);
                }
            }
        }
    }

    private static void AssertTrackBitwiseEqual(in TrackSlot expected, in TrackSlot actual)
    {
        Assert.Equal(expected.State, actual.State);
        Assert.Equal(expected.TrackId, actual.TrackId);
        Assert.Equal(expected.LastTargetHint, actual.LastTargetHint);
        Assert.Equal(expected.HitHistoryMask, actual.HitHistoryMask);
        Assert.Equal(expected.HitCount, actual.HitCount);
        Assert.Equal(expected.WindowCount, actual.WindowCount);
        Assert.Equal(expected.IsAngleOnly, actual.IsAngleOnly);
        Assert.Equal(expected.Nctr, actual.Nctr);
        AssertSameBits(expected.LastUpdateTimeS, actual.LastUpdateTimeS, "LastUpdateTimeS");
        AssertSameBits(expected.LastDetectionTimeS, actual.LastDetectionTimeS, "LastDetectionTimeS");
        AssertSameBits(expected.LastAzRad, actual.LastAzRad, "LastAzRad");
        AssertSameBits(expected.LastElRad, actual.LastElRad, "LastElRad");
        AssertSameBits(expected.LastRangeRateMps, actual.LastRangeRateMps, "LastRangeRateMps");
        AssertSameBits(expected.ModeProbCv, actual.ModeProbCv, "ModeProbCv");
        AssertSameBits(expected.ModeProbCa, actual.ModeProbCa, "ModeProbCa");
        for (int i = 0; i < 9; i++)
        {
            AssertSameBits(expected.CvState.X[i], actual.CvState.X[i], $"Cv.X[{i}]");
            AssertSameBits(expected.CaState.X[i], actual.CaState.X[i], $"Ca.X[{i}]");
        }

        for (int i = 0; i < 81; i++)
        {
            AssertSameBits(expected.CvState.P[i], actual.CvState.P[i], $"Cv.P[{i}]");
            AssertSameBits(expected.CaState.P[i], actual.CaState.P[i], $"Ca.P[{i}]");
        }
    }

    private static void AssertEstimatesBitwiseEqual(in OrdnanceTrackEstimate expected, in OrdnanceTrackEstimate actual)
    {
        Assert.Equal(expected.Valid, actual.Valid);
        AssertSameBits(expected.PositionM.X, actual.PositionM.X, "PositionM.X");
        AssertSameBits(expected.PositionM.Y, actual.PositionM.Y, "PositionM.Y");
        AssertSameBits(expected.PositionM.Z, actual.PositionM.Z, "PositionM.Z");
        AssertSameBits(expected.VelocityMps.X, actual.VelocityMps.X, "VelocityMps.X");
        AssertSameBits(expected.VelocityMps.Y, actual.VelocityMps.Y, "VelocityMps.Y");
        AssertSameBits(expected.VelocityMps.Z, actual.VelocityMps.Z, "VelocityMps.Z");
        AssertSameBits(expected.AccelerationMps2.X, actual.AccelerationMps2.X, "AccelerationMps2.X");
        AssertSameBits(expected.AccelerationMps2.Y, actual.AccelerationMps2.Y, "AccelerationMps2.Y");
        AssertSameBits(expected.AccelerationMps2.Z, actual.AccelerationMps2.Z, "AccelerationMps2.Z");
    }

    // ---------------------------------------------------------------------
    // Helpers: mixed-tier SimWorld
    // ---------------------------------------------------------------------

    private struct MixedTierHandles
    {
        public EntityHandle Freya;
        public EntityHandle Wurzburg;
        public EntityHandle Modern;
        public EntityHandle FreyaTarget;
        public EntityHandle CommonTarget;
    }

    private static SimDefSet LoadReferenceWorldAssets()
    {
        string root = RepoConfigRoot();
        SortedDictionary<string, ReadOnlyMemory<byte>> packs = ConfigBaker.BakeDirectory(root);
        string basePlane = File.ReadAllText(Path.Combine(root, "synthetic-airframe.yaml"));
        packs[FreyaTestPlatformKey] = ConfigBaker.Bake(AppendRadarMount(basePlane, FreyaKey));
        packs[WurzburgTestPlatformKey] = ConfigBaker.Bake(AppendRadarMount(basePlane, WurzburgKey));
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

    private static SimWorld CreateMixedTierWorld(SimDefSet assets, ulong seed, out MixedTierHandles handles)
    {
        handles = default;
        SimWorld world = SimWorld.CreateMultiBody(Dt, seed, 16, 4096, assets.ConfigSetHash);

        // Three radars on one side: Freya (raw_blip, 16 slots, init 1/1), Würzburg-Riese (raw_blip, 1 slot)
        // and a modern AESA fighter (legacy imm_kalman, 16 slots), all pointing along +x.
        handles.Freya = SpawnRadar(world, assets, FreyaTestPlatformKey, 0.0, -300.0, 5000.0, RfRadarMode.Rws);
        handles.Wurzburg = SpawnRadar(world, assets, WurzburgTestPlatformKey, 0.0, 0.0, 5000.0, RfRadarMode.Stt);
        handles.Modern = SpawnRadar(world, assets, ModernFighterKey, 0.0, 200.0, 5000.0, RfRadarMode.Stt);

        // Two hostile Cold War fighters on the shared +x boresight: one beam-aspect WWII target, one nose-aspect target.
        FlightState targetAInit = Flight(35000.0, 0.0, 5000.0, 0.0, 150.0, 0.0, Math.PI / 2);
        handles.FreyaTarget = world.SpawnAirframe(assets, ColdWarFighterKey, AirKey, TerrainKey, in targetAInit, faction: 2);
        world.SetAirframeInput(handles.FreyaTarget, new PlayerInput { ThrottleLin = 0.7 });
        FlightState targetBInit = Flight(25000.0, 0.0, 5000.0, -150.0, 0.0, 0.0, Math.PI);
        handles.CommonTarget = world.SpawnAirframe(assets, ColdWarFighterKey, AirKey, TerrainKey, in targetBInit, faction: 2);
        world.SetAirframeInput(handles.CommonTarget, new PlayerInput { ThrottleLin = 0.7 });
        return world;
    }

    private static EntityHandle SpawnRadar(SimWorld world, SimDefSet assets, string platformKey, double x, double y, double z, RfRadarMode mode)
    {
        FlightState init = Flight(x, y, z, 200.0, 0.0, 0.0, 0.0);
        EntityHandle handle = world.SpawnAirframe(assets, platformKey, AirKey, TerrainKey, in init, faction: 1);
        world.SetAirframeInput(handle, new PlayerInput { ThrottleLin = 0.7 });
        world.SetRadarCommand(handle, new RadarCommand { PowerOn = true, Mode = mode });
        return handle;
    }

    private static byte[] Hash(in SimWorld world)
    {
        byte[] hash = new byte[32];
        SimWorld.ComputeStateHash(in world, hash);
        return hash;
    }

    private static int CountFirm(TrackSlot[] tracks, int count)
    {
        int firm = 0;
        for (int i = 0; i < count; i++)
        {
            if (tracks[i].State == TrackLifecycleState.Firm)
            {
                firm++;
            }
        }

        return firm;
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

    private static void AssertNotDropped(in TrackSlot trk) =>
        Assert.NotEqual(TrackLifecycleState.Dropped, trk.State);

    private static void AssertRawBlipTrack(in TrackSlot trk, string radarLabel)
    {
        Assert.Equal(1.0, trk.ModeProbCv);
        Assert.Equal(0.0, trk.ModeProbCa);
        for (int i = 3; i < 9; i++)
        {
            Assert.True(trk.CvState.X[i] == 0.0, $"{radarLabel}: RawBlip velocity/acceleration X[{i}] was {trk.CvState.X[i]:R}.");
            Assert.True(trk.CaState.X[i] == 0.0, $"{radarLabel}: RawBlip velocity/acceleration Ca.X[{i}] was {trk.CaState.X[i]:R}.");
        }

        for (int i = 0; i < 9; i++)
        {
            Assert.Equal(0.0, trk.CaState.X[i] - trk.CvState.X[i]);
        }

        for (int i = 0; i < 81; i++)
        {
            Assert.Equal(0.0, trk.CaState.P[i] - trk.CvState.P[i]);
        }

        AssertPositiveDefinite(in trk.CvState.P);
        AssertPositiveDefinite(in trk.CaState.P);
    }

    // ---------------------------------------------------------------------
    // Helpers: geometry
    // ---------------------------------------------------------------------

    private static double Distance(Vec3d a, Vec3d b)
    {
        double dx = a.X - b.X;
        double dy = a.Y - b.Y;
        double dz = a.Z - b.Z;
        return Math.Sqrt((dx * dx) + (dy * dy) + (dz * dz));
    }
}
