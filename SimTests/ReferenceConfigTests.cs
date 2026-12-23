using System;
using System.Collections.Generic;
using System.IO;
using System.Security.Cryptography;
using SimCli;
using SimCore;
using SimCore.Contracts;
using Xunit;

namespace SimTests;

/// <summary>
/// Acceptance tests for the illustrative Roadmap Phase 3 reference configuration
/// packages under configs/reference: WWII conical-scan radars, the Cold War MPRF
/// fighter radar plus passive SARH missile (see configs/reference/README.md), and
/// the modern AESA fighter + ARH missile + DRFM pod + RWR/ESM package.
/// </summary>
public sealed class ReferenceConfigTests
{
    private const double Dt = 1.0 / 120.0;
    private const ulong ExpectedConfigSetHash = 0xc39bf38f8520837cUL;
    private const string AirKey = "standard-atmosphere.simdef";
    private const string TerrainKey = "flat-grass.simdef";

    private const string FreyaKey = "reference/wwii/freya-1940.simdef";
    private const string WurzburgKey = "reference/wwii/wuerzburg-riese-1943.simdef";
    private const string ColdWarFighterKey = "reference/cold-war/mprf-fighter.simdef";
    private const string ColdWarRadarKey = "reference/cold-war/mprf-fighter-radar.simdef";
    private const string ModernFighterKey = "reference/modern/aesa-fighter.simdef";
    private const string AesaRadarKey = "reference/modern/aesa-radar.simdef";
    private const string RwrEsmKey = "reference/modern/rwr-esm.simdef";
    private const string DrfmPodKey = "reference/modern/drfm-pod.simdef";
    private const string ArhSeekerKey = "reference/modern/arh-seeker.simdef";
    private const string ArhMissileKey = "reference/modern/arh-missile.simdef";
    private const string SarhMissileKey = "reference/cold-war/sarh-missile.simdef";
    private const string Apg66RadarKey = "radars/an-apg-66.simdef";
    private const string R74M2Key = "ordnance/r74m2.simdef";

    private const string FreyaTestPlatformKey = "test/reference-radar-platform-freya.simdef";
    private const string WurzburgTestPlatformKey = "test/reference-radar-platform-wurzburg.simdef";

    [Fact]
    public void ReferenceConfigInventoryBakesDeterministicallyAndResolvesMounts()
    {
        string root = RepoConfigRoot();
        SimDefSet first = ConfigBaker.VerifyDirectory(root);
        SimDefSet second = ConfigBaker.VerifyDirectory(root);

        Assert.Equal(ExpectedConfigSetHash, first.ConfigSetHash);
        Assert.Equal(ExpectedConfigSetHash, second.ConfigSetHash);
        first.VerifySensorMounts();

        // Full inventory of the configs/ root: the synthetic airframe, the approximate
        // F-16 test fixture and the two reference fighter platforms plus the
        // reference packages. The CLI summary currently reports only atmospheres,
        // terrains, config-set hash and airframes, so the remaining counts are
        // asserted here rather than inferred from CLI output.
        Assert.Single(first.Atmospheres);
        Assert.Single(first.Terrains);
        Assert.Equal(4, first.Airframes.Count);
        Assert.Equal(3, first.Ordnances.Count);
        Assert.Empty(first.Ballistics);
        Assert.Empty(first.DlzTables);
        Assert.Equal(6, first.Radars.Count);
        Assert.Single(first.Rwrs);
        Assert.Single(first.EwPods);

        Assert.True(first.Airframes.ContainsKey(ColdWarFighterKey));
        Assert.True(first.Airframes.ContainsKey(ModernFighterKey));
        Assert.True(first.Airframes.ContainsKey("f16-test-airframe.simdef"));
        Assert.True(first.Radars.ContainsKey(FreyaKey));
        Assert.True(first.Radars.ContainsKey(WurzburgKey));
        Assert.True(first.Radars.ContainsKey(ColdWarRadarKey));
        Assert.True(first.Radars.ContainsKey(AesaRadarKey));
        Assert.True(first.Radars.ContainsKey(ArhSeekerKey));
        Assert.True(first.Radars.ContainsKey(Apg66RadarKey));
        Assert.True(first.Rwrs.ContainsKey(RwrEsmKey));
        Assert.True(first.EwPods.ContainsKey(DrfmPodKey));
        Assert.True(first.Ordnances.ContainsKey(ArhMissileKey));
        Assert.True(first.Ordnances.ContainsKey(SarhMissileKey));
        Assert.True(first.Ordnances.ContainsKey(R74M2Key));

        // Both supported homing forms are shipped: modern active radar homing and
        // the Cold War passive SARH missile. Standalone seeker radar assets remain
        // active-radar-only; SARH is an inline `seeker:` block on the ordnance.
        Assert.DoesNotContain(first.Radars.Keys, key => key.Contains("sarh", StringComparison.OrdinalIgnoreCase));
        Assert.DoesNotContain(first.Airframes.Keys, key => key.Contains("sarh", StringComparison.OrdinalIgnoreCase));
        Assert.Contains(first.Ordnances.Keys, key => key.StartsWith("reference/cold-war/", StringComparison.Ordinal));
    }

    [Fact]
    public void WorldWarTwoConicalScanRadarsAreAmBiasedWhileMonopulseIsImmune()
    {
        SimDefSet assets = LoadReferenceAssets(withTestPlatforms: false);
        RadarDefinition freya = assets.Radars[FreyaKey];
        RadarDefinition wurzburg = assets.Radars[WurzburgKey];
        RadarDefinition coldWarMprf = assets.Radars[ColdWarRadarKey];
        RadarDefinition aesa = assets.Radars[AesaRadarKey];

        AssertConicalScanRadar(freya, RfBand.Vhf, 125_000_000.0, 200.0, 0.12);
        AssertConicalScanRadar(wurzburg, RfBand.Uhf, 560_000_000.0, 1000.0, 0.035);

        // Loaded receiver specs drive Stage 4: conical-scan AM deception induces an
        // angle bias on both WWII sets, while the later monopulse sets ignore it.
        CcmOutcome freyaOutcome = EvaluateAmDeceivedDetection(freya);
        Assert.True(freyaOutcome.Accepted, "Freya conical-scan receiver should accept an AM-deceived detection into the tracker.");
        Assert.True(freyaOutcome.InducedAngleBiasRad > 0.1, $"Freya conical-scan AM bias was {freyaOutcome.InducedAngleBiasRad:F3} rad.");

        CcmOutcome wurzburgOutcome = EvaluateAmDeceivedDetection(wurzburg);
        Assert.True(wurzburgOutcome.Accepted, "Würzburg-Riese conical-scan receiver should accept an AM-deceived detection into the tracker.");
        Assert.True(wurzburgOutcome.InducedAngleBiasRad > 0.1, $"Würzburg-Riese conical-scan AM bias was {wurzburgOutcome.InducedAngleBiasRad:F3} rad.");

        CcmOutcome coldWarOutcome = EvaluateAmDeceivedDetection(coldWarMprf);
        Assert.True(coldWarOutcome.Accepted);
        Assert.Equal(0.0, coldWarOutcome.InducedAngleBiasRad, 9);

        CcmOutcome aesaOutcome = EvaluateAmDeceivedDetection(aesa);
        Assert.True(aesaOutcome.Accepted);
        Assert.Equal(0.0, aesaOutcome.InducedAngleBiasRad, 9);
    }

    [Fact]
    public void ReferenceRadarPackHashesPinLegacyImmAndWorldWarTwoRawBlipTiers()
    {
        SortedDictionary<string, ReadOnlyMemory<byte>> packs = ConfigBaker.BakeDirectory(RepoConfigRoot());

        // Unchanged legacy imm_kalman radars must stay byte-identical to the pre-tier baseline
        // (no section 20 emitted): these are golden regression hashes from main @ 6d39114.
        Assert.Equal("3106BC72172776012ACF0309B8A747A3C546D0FF3DCE3396AF9B33C1BEB355C6", PackSha256(packs[ColdWarRadarKey]));
        Assert.Equal("C839495E399BE4E9BBEB424365B58CD5D9F437AB17DDD2B587A6C1A25EB7CF51", PackSha256(packs[AesaRadarKey]));
        Assert.Equal("7C12F1FAFE1B181C07A60ED113893E03825FD404B72257543977FAF683AC201C", PackSha256(packs[ArhSeekerKey]));
        Assert.Equal("7617790227E05EE7012BC874A55039CDBF6619727F4BD4A49F0886DEF6D8A40F", PackSha256(packs[RwrEsmKey]));

        // The two WWII raw_blip packs change (section 20, plus section 18 for Würzburg).
        Assert.Equal("F52C63F6E7C126DB9CF88169F387189E4EE4656194D1B271FC2FA59A7CB27CF0", PackSha256(packs[FreyaKey]));
        Assert.Equal("08C0DD6CAA1412A7082B207212920F7E1123FDDCFB8293726072F4C7D1EF404C", PackSha256(packs[WurzburgKey]));
    }

    [Fact]
    public void WorldWarTwoRadarsUseRawBlipWhileColdWarAndModernRadarsRemainImmKalman()
    {
        SimDefSet assets = LoadReferenceAssets(withTestPlatforms: false);

        // Freya: raw blips, first detection is Firm, default 16-slot capacity, omitted imm gets fixed defaults.
        RadarDefinition freya = assets.Radars[FreyaKey];
        Assert.Equal(RadarTrackerKind.RawBlip, freya.Tracker.Kind);
        Assert.Equal(1, freya.Tracker.InitM);
        Assert.Equal(1, freya.Tracker.InitN);
        Assert.Equal(0, freya.Tracker.MaxTracks);
        Assert.Equal(TrackerConfig.DefaultMaxTracks, freya.Tracker.ResolveMaxTracks());
        Assert.Equal(0.0, freya.Tracker.AlphaGain);
        Assert.Equal(0.0, freya.Tracker.BetaGain);
        Assert.Equal(2.0, freya.Tracker.Imm.CvProcessNoiseM2ps3);
        Assert.Equal(20.0, freya.Tracker.Imm.CaProcessNoiseM2ps5);
        Assert.Equal(0.96, freya.Tracker.Imm.TransitionCvToCv);
        Assert.Equal(0.92, freya.Tracker.Imm.TransitionCaToCa);
        Assert.Equal(40.0, freya.Tracker.Imm.InitialVelSigmaMps);
        Assert.Equal(20.0, freya.Tracker.Imm.InitialAccelSigmaMps2);

        // Würzburg-Riese: raw blips but a single-slot fire-control plot, authored imm preserved though inert.
        RadarDefinition wurzburg = assets.Radars[WurzburgKey];
        Assert.Equal(RadarTrackerKind.RawBlip, wurzburg.Tracker.Kind);
        Assert.Equal(1, wurzburg.Tracker.MaxTracks);
        Assert.Equal(1, wurzburg.Tracker.ResolveMaxTracks());
        Assert.Equal(2, wurzburg.Tracker.InitM);
        Assert.Equal(9, wurzburg.Tracker.InitN);
        Assert.Equal(0.0, wurzburg.Tracker.AlphaGain);
        Assert.Equal(0.0, wurzburg.Tracker.BetaGain);
        Assert.Equal(2.0, wurzburg.Tracker.Imm.CvProcessNoiseM2ps3);
        Assert.Equal(20.0, wurzburg.Tracker.Imm.CaProcessNoiseM2ps5);
        Assert.Equal(30.0, wurzburg.Tracker.Imm.InitialVelSigmaMps);
        Assert.Equal(15.0, wurzburg.Tracker.Imm.InitialAccelSigmaMps2);

        // Cold War MPRF, modern AESA and ARH seeker keep the legacy IMM tier and zero raw gains.
        foreach (string key in new[] { ColdWarRadarKey, AesaRadarKey, ArhSeekerKey })
        {
            RadarDefinition radar = assets.Radars[key];
            Assert.Equal(RadarTrackerKind.ImmKalman, radar.Tracker.Kind);
            Assert.Equal(0.0, radar.Tracker.AlphaGain);
            Assert.Equal(0.0, radar.Tracker.BetaGain);
            Assert.Equal(TrackerConfig.DefaultMaxTracks, radar.Tracker.ResolveMaxTracks());
        }
    }

    [Fact]
    public void ColdWarPackageCarriesMprfRadarAndPassiveSarhMissile()
    {
        SimDefSet assets = LoadReferenceAssets(withTestPlatforms: false);

        AirframeDefinition fighter = assets.Airframes[ColdWarFighterKey];
        Assert.NotNull(fighter.Rcs);
        Assert.Equal(3.0, fighter.Rcs!.Value.NoseRcsM2);
        Assert.Equal(12.0, fighter.Rcs!.Value.BeamRcsM2);
        SensorMountSpec mount = Assert.Single(fighter.SensorMounts);
        Assert.Equal(SensorMountKind.Radar, mount.Kind);
        Assert.Equal(ColdWarRadarKey, mount.AssetPath);

        RadarDefinition radar = assets.Radars[ColdWarRadarKey];
        Assert.Equal(RfSteeringKind.Msa, radar.Aperture.Steering);
        Assert.Equal(RfAngleTrackerKind.Monopulse, radar.Aperture.AngleTracker);
        Assert.Equal(RfSteeringKind.Msa, radar.Receiver.Steering);
        Assert.Equal(RfAngleTrackerKind.Monopulse, radar.Receiver.AngleTracker);
        Assert.Equal(RfReceiverRole.TwoWayRadar, radar.Receiver.Role);
        Assert.Equal(RfWaveformKind.PulseDopplerMprf, radar.Waveform.WaveformKind);
        Assert.Equal(RfCoherenceMode.CoherentPulseDoppler, radar.Waveform.Coherence);
        Assert.Equal(RfPrfRegime.Mprf, radar.Waveform.PrfRegime);
        Assert.Equal(RfBand.X, radar.Waveform.Band);
        Assert.Equal(RfBand.X, radar.Receiver.Passband);
        Assert.Equal(9_500_000_000.0, radar.Waveform.CenterFrequencyHz);
        Assert.Equal(9_500_000_000.0, radar.Receiver.CenterFrequencyHz);
        Assert.Equal(15_000.0, radar.Waveform.PrfHz);
        Assert.Equal(0.04, radar.Aperture.Antenna.HalfBeamwidthRad);

        // Cold War set carries limited ECCM and lacks modern LPI/agility/home-on-jam;
        // that is what distinguishes it from the modern AESA asset.
        const RfEccmCapabilities ColdWarEccm = RfEccmCapabilities.SidelobeBlanking | RfEccmCapabilities.LeadingEdge;
        Assert.Equal(ColdWarEccm, radar.Receiver.EccmFlags);
        Assert.Equal(ColdWarEccm, radar.Waveform.EccmFlags);
        Assert.False(radar.Receiver.EccmFlags.HasFlag(RfEccmCapabilities.LpiWaveform));
        Assert.False(radar.Receiver.EccmFlags.HasFlag(RfEccmCapabilities.FrequencyAgility));
        Assert.False(radar.Receiver.EccmFlags.HasFlag(RfEccmCapabilities.HomeOnJam));

        Assert.True(assets.Ordnances.TryGetValue(SarhMissileKey, out OrdnanceDefinition? sarhMissile));
        Assert.NotNull(sarhMissile.SarhSeeker);
        Assert.Equal(OrdnanceSeekerKind.SemiActiveRadar, sarhMissile.SeekerKind);
        Assert.NotNull(sarhMissile.Guidance);
        // Cold War SARH asset explicitly opts out of modern/legacy-default aids:
        // vertical gyro (no INS/GNSS), LOBl/FOV-only handoff (no omniscient HOBS
        // turn-in), angle-only PN (no APN/closing-speed aid), and no TVC.
        Assert.Equal(OrdnanceNavigationSuite.VerticalGyro, sarhMissile.Guidance!.NavigationSuite);
        Assert.Equal(OrdnanceHandoffMode.LoblFovOnly, sarhMissile.Guidance.HandoffMode);
        Assert.Equal(OrdnanceGuidanceLaw.AngleOnlyPn, sarhMissile.Guidance.GuidanceLaw);
        Assert.Equal(0.0, sarhMissile.Guidance.TvcMaxRad);
        Assert.Equal(8.0, sarhMissile.Guidance.TvcRateRadps);
        Assert.Equal(1.3, sarhMissile.Guidance.TvcArmM);
        SarhSeekerSpec seeker = sarhMissile.SarhSeeker!;
        // Seeker tuning matches the Cold War illuminator's X-band centre frequency
        // and is an independent passive receiver, not the radar's receiver.
        Assert.Equal(RfReceiverRole.OneWayIntercept, seeker.Receiver.Role);
        Assert.Equal(RfBand.X, seeker.Receiver.Passband);
        Assert.Equal(9_500_000_000.0, seeker.Receiver.CenterFrequencyHz);
        Assert.Equal(RfAngleTrackerKind.Monopulse, seeker.Receiver.AngleTracker);
        Assert.Equal(RfSteeringKind.Msa, seeker.Receiver.Steering);
        Assert.Equal(80.0, seeker.Receiver.Antenna.MainlobeGainLin);
        Assert.Equal(1.0, seeker.GimbalLimitRad);
        Assert.Equal(90.0, seeker.DopplerGateHalfWidthMps);
        Assert.Equal(50.0, seeker.MinClosingSpeedMps);
        Assert.Equal(0.25, seeker.CoastDurationS);
        Assert.Equal(1.0, seeker.DropThresholdS);
        Assert.True(seeker.RequireContinuousIllumination);
        Assert.False(seeker.RequireRearReference);
        Assert.Equal(1500.0, seeker.HandoffRangeM);
        Assert.Equal(950.0, sarhMissile.Guidance!.NominalClosingSpeedMps);
        // Strict 3D chi-square gate: nominal (>99.99% acceptance) without ~22-sigma outliers.
        Assert.Equal(25.0, radar.Tracker.GateGamma);
    }

    [Fact]
    public void ModernPackageCarriesAesaArhSeekerDrfmAndRwrEsmTraits()
    {
        SimDefSet assets = LoadReferenceAssets(withTestPlatforms: false);

        RadarDefinition aesa = assets.Radars[AesaRadarKey];
        Assert.Equal(RfSteeringKind.Esa, aesa.Aperture.Steering);
        Assert.Equal(RfAngleTrackerKind.Monopulse, aesa.Aperture.AngleTracker);
        Assert.Equal(RfSteeringKind.Esa, aesa.Receiver.Steering);
        Assert.Equal(RfAngleTrackerKind.Monopulse, aesa.Receiver.AngleTracker);
        Assert.Equal(RfReceiverRole.TwoWayRadar, aesa.Receiver.Role);
        Assert.Equal(RfWaveformKind.LpiAgile, aesa.Waveform.WaveformKind);
        Assert.Equal(RfCoherenceMode.CoherentPulseDoppler, aesa.Waveform.Coherence);
        Assert.Equal(RfPrfRegime.Mprf, aesa.Waveform.PrfRegime);
        Assert.Equal(RfBand.X, aesa.Waveform.Band);
        Assert.Equal(RfBand.X, aesa.Receiver.Passband);
        Assert.Equal(10_000_000_000.0, aesa.Waveform.CenterFrequencyHz);
        Assert.Equal(10_000_000_000.0, aesa.Receiver.CenterFrequencyHz);
        Assert.Equal(500_000_000.0, aesa.Waveform.BandwidthHz);
        Assert.Equal(500_000_000.0, aesa.Receiver.BandwidthHz);
        Assert.Equal(32, aesa.Waveform.HopSetSize);
        Assert.Equal(1200, aesa.Aperture.TotalTrModules);
        Assert.Equal(0.04, aesa.Aperture.Antenna.HalfBeamwidthRad);
        Assert.Equal(15.0, aesa.Aperture.SearchRateHz);
        Assert.Equal(30.0, aesa.Aperture.TrackRateHz);
        Assert.Equal(60.0, aesa.Aperture.TerminalSttRateHz);

        const RfEccmCapabilities ModernEccm = RfEccmCapabilities.SidelobeBlanking | RfEccmCapabilities.SidelobeCancellation |
            RfEccmCapabilities.LeadingEdge | RfEccmCapabilities.RangeDopplerConsistency | RfEccmCapabilities.PhaseAnomaly |
            RfEccmCapabilities.FrequencyAgility | RfEccmCapabilities.LpiWaveform | RfEccmCapabilities.PriJitter |
            RfEccmCapabilities.HomeOnJam;
        Assert.Equal(ModernEccm, aesa.Waveform.EccmFlags);
        Assert.Equal(ModernEccm, aesa.Receiver.EccmFlags);

        // ARH seeker: small ESA active radar mounted on the missile.
        RadarDefinition seeker = assets.Radars[ArhSeekerKey];
        Assert.Equal(RfSteeringKind.Esa, seeker.Aperture.Steering);
        Assert.Equal(RfAngleTrackerKind.Monopulse, seeker.Aperture.AngleTracker);
        Assert.Equal(RfSteeringKind.Esa, seeker.Receiver.Steering);
        Assert.Equal(RfReceiverRole.TwoWayRadar, seeker.Receiver.Role);
        Assert.Equal(RfWaveformKind.PulseDopplerMprf, seeker.Waveform.WaveformKind);
        Assert.Equal(RfCoherenceMode.CoherentPulseDoppler, seeker.Waveform.Coherence);
        Assert.Equal(RfPrfRegime.Mprf, seeker.Waveform.PrfRegime);
        Assert.Equal(RfBand.X, seeker.Waveform.Band);
        Assert.Equal(10_000_000_000.0, seeker.Waveform.CenterFrequencyHz);
        Assert.Equal(256, seeker.Aperture.TotalTrModules);
        Assert.Equal(60.0, seeker.Aperture.TerminalSttRateHz);

        // RWR/ESM: one-way intercept, wide multi-band passband, full-sphere pattern.
        RwrDefinition rwr = assets.Rwrs[RwrEsmKey];
        Assert.Equal(RfReceiverRole.OneWayIntercept, rwr.Receiver.Role);
        Assert.Equal(RfBand.S | RfBand.C | RfBand.X | RfBand.Ku | RfBand.K | RfBand.Ka, rwr.Receiver.Passband);
        Assert.Equal(RfCoherenceMode.NonCoherent, rwr.Receiver.Coherence);
        Assert.Equal(Math.PI, rwr.Receiver.Antenna.HalfBeamwidthRad);
        Assert.Equal(RfEccmCapabilities.None, rwr.Receiver.EccmFlags);
        Assert.Equal(4.0, rwr.Receiver.Antenna.MainlobeGainLin);

        // DRFM pod: one-way intercept receiver plus coherent repeater and walk-off parameters.
        EwPodDefinition pod = assets.EwPods[DrfmPodKey];
        Assert.Equal(RfReceiverRole.OneWayIntercept, pod.Receiver.Role);
        Assert.Equal(RfWaveformKind.DrfmRepeater, pod.Waveform.WaveformKind);
        Assert.Equal(RfCoherenceMode.CoherentPulseDoppler, pod.Waveform.Coherence);
        Assert.Equal(RfPrfRegime.Mprf, pod.Waveform.PrfRegime);
        Assert.Equal(RfBand.X, pod.Waveform.Band);
        Assert.Equal(10_000_000_000.0, pod.Waveform.CenterFrequencyHz);
        Assert.Equal(120.0, pod.Waveform.Deception.RangeOffsetM);
        Assert.Equal(30.0, pod.Waveform.Deception.DopplerOffsetMps);
        Assert.Equal(0.25, pod.Waveform.Deception.AmModDepth);
        Assert.Equal(0.0, pod.Waveform.Deception.CrossEyeGainRatio);
        Assert.Equal(0.05, pod.Jammer.CaptureTimeS);
        Assert.Equal(120.0, pod.Jammer.RangeWalkOffRateMps);
        Assert.Equal(20.0, pod.Jammer.VelocityWalkOffRateMps2);
        Assert.Equal(1500.0, pod.Jammer.MaxRangeOffsetM);
        Assert.Equal(250.0, pod.Jammer.MaxVelocityOffsetMps);
        Assert.Equal(0.5, pod.Jammer.DumpDurationS);

        // ARH missile: guided 6-DOF body with an onboard active radar mount.
        OrdnanceDefinition arh = assets.Ordnances[ArhMissileKey];
        Assert.NotNull(arh.Guidance);
        Assert.NotNull(arh.Rcs);
        Assert.Null(arh.SarhSeeker);
        Assert.Equal(OrdnanceSeekerKind.ActiveRadar, arh.SeekerKind);
        Assert.Equal(150.0, arh.LaunchMassKg);
        Assert.Equal(1, arh.MotorStages.Length);
        SensorMountSpec seekerMount = Assert.Single(arh.SensorMounts);
        Assert.Equal(SensorMountKind.Radar, seekerMount.Kind);
        Assert.Equal(ArhSeekerKey, seekerMount.AssetPath);
        Assert.Equal(0.02, arh.Rcs!.Value.NoseRcsM2);

        // Modern fighter mounts AESA radar, RWR/ESM and DRFM pod on one platform.
        AirframeDefinition fighter = assets.Airframes[ModernFighterKey];
        Assert.NotNull(fighter.Rcs);
        Assert.Equal(0.1, fighter.Rcs!.Value.NoseRcsM2);
        Assert.Equal(1.5, fighter.Rcs!.Value.BeamRcsM2);
        Assert.Equal(3, fighter.SensorMounts.Count);
        Assert.Equal(SensorMountKind.Radar, fighter.SensorMounts[0].Kind);
        Assert.Equal(AesaRadarKey, fighter.SensorMounts[0].AssetPath);
        Assert.Equal(SensorMountKind.Rwr, fighter.SensorMounts[1].Kind);
        Assert.Equal(RwrEsmKey, fighter.SensorMounts[1].AssetPath);
        Assert.Equal(SensorMountKind.EwPod, fighter.SensorMounts[2].Kind);
        Assert.Equal(DrfmPodKey, fighter.SensorMounts[2].AssetPath);
        Assert.Equal(3.0, fighter.SensorMounts[0].OffsetBodyM.X);
        Assert.Equal(-4.0, fighter.SensorMounts[1].OffsetBodyM.X);
        Assert.Equal(2.0, fighter.SensorMounts[2].OffsetBodyM.Y);
    }

    [Theory]
    [InlineData("Freya RWS search", FreyaTestPlatformKey, ColdWarFighterKey, 35000.0, RfRadarMode.Rws, true, 600, 2000.0)]
    [InlineData("Würzburg-Riese MSA STT", WurzburgTestPlatformKey, ColdWarFighterKey, 25000.0, RfRadarMode.Stt, false, 240, 500.0)]
    [InlineData("Cold War MPRF MSA STT", ColdWarFighterKey, ColdWarFighterKey, 40000.0, RfRadarMode.Stt, false, 240, 500.0)]
    [InlineData("Modern AESA STT", ModernFighterKey, ModernFighterKey, 40000.0, RfRadarMode.Stt, false, 240, 500.0)]
    public void ReferenceRadarDefinitionsTrackTargetsInWorld(string label, string radarAirframe, string targetAirframe,
        double rangeM, RfRadarMode mode, bool targetBeamAspect, int maxTicks, double maxTrackErrorM)
    {
        SimDefSet assets = LoadReferenceAssets(withTestPlatforms: true);
        SimWorld world = SimWorld.CreateMultiBody(Dt, 1001UL, 16, 4096, assets.ConfigSetHash);
        FlightState shooterInit = Flight(0, 0, 5000, 200, 0, 0, 0);
        FlightState targetInit = targetBeamAspect
            ? Flight(rangeM, 0, 5000, 0, 150, 0, Math.PI / 2)
            : Flight(rangeM, 0, 5000, -150, 0, 0, Math.PI);
        EntityHandle shooter = world.SpawnAirframe(assets, radarAirframe, AirKey, TerrainKey, in shooterInit, faction: 1);
        EntityHandle target = world.SpawnAirframe(assets, targetAirframe, AirKey, TerrainKey, in targetInit, faction: 2);
        world.SetAirframeInput(shooter, new PlayerInput { ThrottleLin = 0.7 });
        world.SetAirframeInput(target, new PlayerInput { ThrottleLin = 0.7 });
        world.SetRadarCommand(shooter, new RadarCommand { PowerOn = true, Mode = mode });

        Span<TrackSlot> tracks = stackalloc TrackSlot[SimWorld.MaxTracksPerSlot];
        long firmTick = -1;
        uint firmTrackId = 0;
        for (int step = 0; step < maxTicks; step++)
        {
            SimWorld.AdvanceSteps(ref world, default, 1, Dt);
            int count = world.GetActiveRadarTracks(shooter, tracks);
            for (int t = 0; t < count; t++)
            {
                if (tracks[t].LastTargetHint == target && tracks[t].State == TrackLifecycleState.Firm)
                {
                    firmTick = (long)world.Tick;
                    firmTrackId = tracks[t].TrackId;
                }
            }

            if (firmTick > 0 && (long)world.Tick >= firmTick + 12)
            {
                break;
            }
        }

        Assert.True(firmTick > 0, $"{label}: expected a firm radar track on the reference target.");
        Assert.NotEqual(0u, firmTrackId);
        Assert.True(world.TryGetAirframeState(target, out FlightState truth, out _));
        Assert.True(world.TryGetRadarTrackEstimate(shooter, firmTrackId, world.Tick * Dt, out OrdnanceTrackEstimate estimate),
            $"{label}: expected a track estimate for firm track {firmTrackId}.");
        Assert.True(estimate.Valid);
        double dx = estimate.PositionM.X - truth.PositionM.X;
        double dy = estimate.PositionM.Y - truth.PositionM.Y;
        double dz = estimate.PositionM.Z - truth.PositionM.Z;
        double errorM = Math.Sqrt((dx * dx) + (dy * dy) + (dz * dz));
        // The wide-beam, non-coherent WWII Freya set only gets a few hits during
        // its first raster pass, so its early track is allowed a looser (but still
        // bounded) error than the narrow-beam coherent fire-control sets.
        Assert.True(errorM < maxTrackErrorM, $"{label}: firm track error {errorM:F1} m exceeded {maxTrackErrorM:F0} m.");
    }

    [Fact]
    public void ModernRwrEsmInterceptsAesaWhileDrfmPodCapturesAndWalksOff()
    {
        SimDefSet assets = LoadReferenceAssets(withTestPlatforms: false);
        SimWorld world = SimWorld.CreateMultiBody(Dt, 2002UL, 16, 4096, assets.ConfigSetHash);
        FlightState shooterInit = Flight(0, 0, 5000, 200, 0, 0, 0);
        FlightState targetInit = Flight(5000, 0, 5000, -150, 0, 0, Math.PI);
        EntityHandle shooter = world.SpawnAirframe(assets, ModernFighterKey, AirKey, TerrainKey, in shooterInit, faction: 1);
        EntityHandle target = world.SpawnAirframe(assets, ModernFighterKey, AirKey, TerrainKey, in targetInit, faction: 2);
        world.SetRadarCommand(shooter, new RadarCommand { PowerOn = true, Mode = RfRadarMode.Stt });

        bool sawRwr = false;
        bool sawCapture = false;
        bool sawWalkOff = false;
        double maxRangeOffsetM = 0.0;
        EwJammerState lastWalkOff = default;
        Span<CausalEvent> events = stackalloc CausalEvent[512];
        for (int tick = 0; tick < 120; tick++)
        {
            SimWorld.AdvanceSteps(ref world, default, 1, Dt);
            int eventCount = world.Events.Drain(events);
            for (int e = 0; e < eventCount; e++)
            {
                if (events[e].Code == EventCode.RwrDetected && events[e].Subject == target && events[e].Target == shooter)
                {
                    sawRwr = true;
                }
            }

            if (world.TryGetJammerState(target, out EwJammerState jammer))
            {
                if (jammer.Phase == EwJammerPhase.Capture)
                {
                    sawCapture = true;
                }
                else if (jammer.Phase == EwJammerPhase.WalkOff)
                {
                    sawWalkOff = true;
                    lastWalkOff = jammer;
                    maxRangeOffsetM = Math.Max(maxRangeOffsetM, jammer.ActiveDeception.RangeOffsetM);
                }
            }
        }

        Assert.True(sawRwr, "Expected the modern target RWR/ESM to causally intercept the AESA radar and emit RwrDetected.");
        Assert.True(sawCapture, "Expected the modern DRFM pod to enter Capture from the RWR/ESM intercept.");
        Assert.True(sawWalkOff, "Expected the modern DRFM pod to advance to WalkOff.");
        Assert.True(maxRangeOffsetM > 50.0, $"Expected RGPO range walk-off above 50 m, got {maxRangeOffsetM:F1} m.");
        Assert.Equal(RfBand.X, lastWalkOff.LatchedBand);
        // The modern AESA radar is frequency-agile: RWR/DRFM latch the actual hopped
        // channel, not the nominal band centre. Channels are guard-spaced across the
        // 500 MHz hop band (32 hops, 80% channel duty).
        double hopSpacingHz = 500_000_000.0 / 32.0;
        double hopIndex = ((lastWalkOff.LatchedCenterFreqHz - 10_000_000_000.0) / hopSpacingHz) + (0.5 * (32 - 1));
        Assert.InRange(hopIndex, -1e-9, 31.0 + 1e-9);
        Assert.Equal(Math.Round(hopIndex), hopIndex, 9);
        Assert.Equal(0.8 * hopSpacingHz, lastWalkOff.LatchedBandwidthHz, 6);
        Assert.Equal(0.25, lastWalkOff.ActiveDeception.AmModDepth);
    }

    [Fact]
    public void ArhMissileActiveOnboardSeekerTracksWithoutLauncherBinding()
    {
        SimDefSet assets = LoadReferenceAssets(withTestPlatforms: false);
        SimWorld world = SimWorld.CreateMultiBody(Dt, 3003UL, 16, 4096, assets.ConfigSetHash);
        EntityHandle target = world.SpawnAirframe(assets, ModernFighterKey, AirKey, TerrainKey,
            Flight(2000, 0, 5000, -150, 0, 0, Math.PI), faction: 2);
        EntityHandle missile = world.SpawnOrdnance(assets, ArhMissileKey, AirKey,
            new OrdnanceState(new Vec3d(0, 0, 5000), new Vec3d(300, 0, 0), new Quatd(0, 0, 0, 1), default, 0.0), faction: 1);
        world.SetRadarCommand(missile, new RadarCommand { PowerOn = true, Mode = RfRadarMode.Stt });

        // A guided missile with no launcher track binding and no active-seeker flag
        // has no track source: the onboard radar alone is not silently activated.
        SimWorld.AdvanceSteps(ref world, default, 10, Dt);
        Assert.False(world.GetOrdnanceTrackForTest(missile).Valid);

        // Activate the missile's own mounted seeker; no BindOrdnanceToLauncherTrack call.
        world.SetOrdnanceActiveSeeker(missile, true);
        SimWorld.AdvanceSteps(ref world, default, 40, Dt);

        OrdnanceTrackEstimate estimate = world.GetOrdnanceTrackForTest(missile);
        Assert.True(estimate.Valid, "Expected the ARH missile's active onboard seeker to provide a track without launcher binding.");
        Assert.True(world.TryGetAirframeState(target, out FlightState truth, out _));
        double dx = estimate.PositionM.X - truth.PositionM.X;
        double dy = estimate.PositionM.Y - truth.PositionM.Y;
        double dz = estimate.PositionM.Z - truth.PositionM.Z;
        double errorM = Math.Sqrt((dx * dx) + (dy * dy) + (dz * dz));
        Assert.True(errorM < 50.0, $"Expected active-seeker track within 50 m of truth, got {errorM:F2} m.");
    }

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

    private static string PackSha256(ReadOnlyMemory<byte> pack) => Convert.ToHexString(SHA256.HashData(pack.Span));

    private static SimDefSet LoadReferenceAssets(bool withTestPlatforms)
    {
        string root = RepoConfigRoot();
        SortedDictionary<string, ReadOnlyMemory<byte>> packs = ConfigBaker.BakeDirectory(root);
        if (withTestPlatforms)
        {
            // Synthetic radar carriers used only to mount the standalone WWII radar
            // definitions in world scenarios. They are not repository config assets.
            string basePlane = File.ReadAllText(Path.Combine(root, "synthetic-airframe.yaml"));
            packs["test/reference-radar-platform-freya.simdef"] = ConfigBaker.Bake(AppendRadarMount(basePlane, FreyaKey));
            packs["test/reference-radar-platform-wurzburg.simdef"] = ConfigBaker.Bake(AppendRadarMount(basePlane, WurzburgKey));
        }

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

    private static void AssertConicalScanRadar(RadarDefinition radar, RfBand expectedBand, double expectedFrequencyHz,
        double expectedMainlobeGainLin, double expectedHalfBeamwidthRad)
    {
        Assert.Equal(RfSteeringKind.Msa, radar.Aperture.Steering);
        Assert.Equal(RfAngleTrackerKind.ConicalScan, radar.Aperture.AngleTracker);
        Assert.Equal(RfSteeringKind.Msa, radar.Receiver.Steering);
        Assert.Equal(RfAngleTrackerKind.ConicalScan, radar.Receiver.AngleTracker);
        Assert.Equal(RfReceiverRole.TwoWayRadar, radar.Receiver.Role);
        Assert.Equal(RfWaveformKind.NonCoherentPulse, radar.Waveform.WaveformKind);
        Assert.Equal(RfCoherenceMode.NonCoherent, radar.Waveform.Coherence);
        Assert.Equal(RfCoherenceMode.NonCoherent, radar.Receiver.Coherence);
        Assert.Equal(RfPrfRegime.Lprf, radar.Waveform.PrfRegime);
        Assert.Equal(expectedBand, radar.Waveform.Band);
        Assert.Equal(expectedBand, radar.Receiver.Passband);
        Assert.Equal(expectedFrequencyHz, radar.Waveform.CenterFrequencyHz);
        Assert.Equal(expectedFrequencyHz, radar.Receiver.CenterFrequencyHz);
        Assert.Equal(expectedMainlobeGainLin, radar.Aperture.Antenna.MainlobeGainLin);
        Assert.Equal(expectedMainlobeGainLin, radar.Receiver.Antenna.MainlobeGainLin);
        Assert.Equal(expectedHalfBeamwidthRad, radar.Aperture.Antenna.HalfBeamwidthRad);
        Assert.Equal(RfEccmCapabilities.None, radar.Waveform.EccmFlags);
        Assert.Equal(RfEccmCapabilities.None, radar.Receiver.EccmFlags);
        Assert.Equal(1, radar.Aperture.BarCount);
        Assert.Equal(0.0, radar.Aperture.ElevationHalfWidthRad);
        Assert.Equal(RfBand.None, radar.Waveform.Band & ~expectedBand);
    }

    private static CcmOutcome EvaluateAmDeceivedDetection(RadarDefinition radar)
    {
        // Same illustrative Stage 4 parameters as FrontEndEccmTests: AM-only
        // deception, no range/velocity offset, no guard-channel power.
        var ccm = new CcmConfig
        {
            SlbGuardRatioLin = 1.0,
            SlcNullDepthLin = 0.01,
            LeadingEdgeRangeGateM = 150.0,
            RangeRateConsistencyTolMps = 40.0,
            ConicalScanAmSensitivityRad = 0.15,
            CrossEyeAngleScaleRad = 0.10,
            CrossEyePhaseAnomalyTolRad = 0.35,
        };
        RfDetection[] detections =
        [
            new RfDetection
            {
                Source = EntityHandle.Create(1, 1),
                Target = EntityHandle.Create(2, 1),
                Kind = RfMeasurementKind.Full3D,
                Mask = MeasurementMask.Range | MeasurementMask.Azimuth | MeasurementMask.Elevation | MeasurementMask.Doppler,
                Band = radar.Receiver.Passband,
                Mode = RfRadarMode.Stt,
                PrfHz = 15_000.0,
                RangeM = 20_000.0,
                DopplerHz = 20_000.0,
                SinrLin = 50.0,
                SnrLin = 50.0,
                HasDeception = true,
                ConicalScanAmDepth = 0.8,
                Deception = new RfDeceptionParams { AmModDepth = 0.8 },
            },
        ];
        Span<CcmOutcome> outcomes = stackalloc CcmOutcome[1];
        RfReceiverSpec receiver = radar.Receiver;
        CounterCountermeasureGate.Evaluate(detections, in receiver, in ccm, expectedTrackRangeRateMps: -300.0,
            auxGuardPowerRatioLin: 0.0, outcomes);
        return outcomes[0];
    }

    [Fact]
    public void DesignatedTrackIdWithoutHintResolvesTargetAndGatesItsVgpoDetection()
    {
        EntityHandle target = EntityHandle.Create(22, 1);
        EntityHandle unrelated = EntityHandle.Create(23, 1);
        TrackSlot[] tracks =
        [
            new TrackSlot { TrackId = 7, LastTargetHint = target },
            new TrackSlot { TrackId = 8, LastTargetHint = default },
        ];

        // Explicit hint wins; otherwise the designated track's LastTargetHint is derived.
        Assert.Equal(target, SimWorld.ResolveDesignatedTargetHint(tracks, 7, default));
        Assert.Equal(unrelated, SimWorld.ResolveDesignatedTargetHint(tracks, 7, unrelated));
        Assert.Equal(default, SimWorld.ResolveDesignatedTargetHint(tracks, 8, default));
        Assert.Equal(default, SimWorld.ResolveDesignatedTargetHint(tracks, 0, default));

        // A designated track whose handle cannot be resolved keeps legacy whole-dwell
        // association; a resolved handle associates only its own detections.
        EntityHandle resolved = SimWorld.ResolveDesignatedTargetHint(tracks, 7, default);
        Assert.True(SimWorld.DetectionHasExpectedTrackRangeRate(resolved, designatedWithoutHint: false, target));
        Assert.False(SimWorld.DetectionHasExpectedTrackRangeRate(resolved, designatedWithoutHint: false, unrelated));
        Assert.True(SimWorld.DetectionHasExpectedTrackRangeRate(default, designatedWithoutHint: true, unrelated));
        Assert.False(SimWorld.DetectionHasExpectedTrackRangeRate(default, designatedWithoutHint: false, target));

        // End-to-end through the per-detection CCM overload: the designated target's
        // VGPO detection (measured -180 m/s vs expected -300 m/s) is rejected, while an
        // unrelated detection without an expectation is accepted and still Doppler-shifted.
        SimDefSet assets = LoadReferenceAssets(withTestPlatforms: false);
        RfReceiverSpec rx = assets.Radars[AesaRadarKey].Receiver;
        var ccm = new CcmConfig
        {
            SlbGuardRatioLin = 1.0,
            SlcNullDepthLin = 0.01,
            LeadingEdgeRangeGateM = 150.0,
            RangeRateConsistencyTolMps = 40.0,
            ConicalScanAmSensitivityRad = 0.1,
            CrossEyeAngleScaleRad = 0.05,
            CrossEyePhaseAnomalyTolRad = 0.3,
        };
        RfDetection baseDet = new()
        {
            Source = EntityHandle.Create(1, 1),
            Target = target,
            Kind = RfMeasurementKind.Full3D,
            Mask = MeasurementMask.Range | MeasurementMask.Azimuth | MeasurementMask.Elevation | MeasurementMask.Doppler,
            Band = RfBand.X,
            Mode = RfRadarMode.Stt,
            PrfHz = 15_000.0,
            RangeM = 20_000.0,
            DopplerHz = 20_000.0,
            VelocityGateOffsetMps = 120.0,
            SinrLin = 50.0,
            SnrLin = 50.0,
            ExpectedTrackRangeRateMps = -300.0,
            HasExpectedTrackRangeRate = SimWorld.DetectionHasExpectedTrackRangeRate(resolved, designatedWithoutHint: false, target),
        };
        RfDetection unrelatedDet = baseDet with
        {
            Target = unrelated,
            ExpectedTrackRangeRateMps = 0.0,
            HasExpectedTrackRangeRate = SimWorld.DetectionHasExpectedTrackRangeRate(resolved, designatedWithoutHint: false, unrelated),
        };
        CcmOutcome[] outcomes = new CcmOutcome[2];
        CounterCountermeasureGate.Evaluate([baseDet, unrelatedDet], in rx, in ccm, outcomes);
        Assert.False(outcomes[0].Accepted);
        Assert.Equal(ReasonCode.KinematicGateMismatch, outcomes[0].RejectionReason);
        Assert.True(outcomes[1].Accepted);
        Assert.Equal(20_000.0 + ((-2.0 * 120.0) / (RfMath.SpeedOfLightMps / rx.CenterFrequencyHz)), outcomes[1].Detection.DopplerHz, 9);
    }

    [Fact]
    public void RwrElevationCoverageOptionalSectionBakesAndLoadsLegacyDefaultFullSphere()
    {
        string root = RepoConfigRoot();
        string baseYaml = File.ReadAllText(Path.Combine(root, "reference", "modern", "rwr-esm.yaml"));
        byte[] legacyPack = ConfigBaker.Bake(baseYaml);
        string extendedYaml = baseYaml +
            "\nelevation_coverage:\n  min_elevation_rad: -0.6\n  max_elevation_rad: 0.5\n  has_elevation_measurement: false\n";
        byte[] extendedPack = ConfigBaker.Bake(extendedYaml);
        Assert.NotEqual(legacyPack.Length, extendedPack.Length);

        // Load each separately under the canonical rwr.simdef key so role validation applies.
        SimDefSet legacySet = SimDef.Load(new Dictionary<string, ReadOnlyMemory<byte>> { ["rwr.simdef"] = legacyPack });
        SimDefSet extendedSet = SimDef.Load(new Dictionary<string, ReadOnlyMemory<byte>> { ["rwr.simdef"] = extendedPack });
        RwrDefinition legacyRwr = legacySet.Rwrs["rwr.simdef"];
        Assert.Equal(RwrCoverage.FullSphere, legacyRwr.Coverage);
        Assert.True(legacyRwr.Coverage.HasElevationMeasurement);
        RwrDefinition extendedRwr = extendedSet.Rwrs["rwr.simdef"];
        Assert.Equal(-0.6, extendedRwr.Coverage.MinElevationRad, 12);
        Assert.Equal(0.5, extendedRwr.Coverage.MaxElevationRad, 12);
        Assert.False(extendedRwr.Coverage.HasElevationMeasurement);
        Assert.Equal(legacyRwr.Receiver.CenterFrequencyHz, extendedRwr.Receiver.CenterFrequencyHz);
    }

    [Fact]
    public void RwrMeasurementQualityOptionalSectionBakesAndLoadsLegacyIdeal()
    {
        string root = RepoConfigRoot();
        string baseYaml = File.ReadAllText(Path.Combine(root, "reference", "modern", "rwr-esm.yaml"));
        byte[] legacyPack = ConfigBaker.Bake(baseYaml);
        string extendedYaml = baseYaml +
            "\nelevation_coverage:\n  min_elevation_rad: -0.6\n  max_elevation_rad: 0.5\n  has_elevation_measurement: true\n" +
            "measurement_quality:\n  frequency_sigma_hz: 2000000.0\n  bandwidth_relative_sigma: 0.05\n  pri_relative_sigma: 0.02\n";
        byte[] extendedPack = ConfigBaker.Bake(extendedYaml);
        SimDefSet legacySet = SimDef.Load(new Dictionary<string, ReadOnlyMemory<byte>> { ["rwr.simdef"] = legacyPack });
        SimDefSet extendedSet = SimDef.Load(new Dictionary<string, ReadOnlyMemory<byte>> { ["rwr.simdef"] = extendedPack });
        RwrDefinition legacyRwr = legacySet.Rwrs["rwr.simdef"];
        Assert.Equal(RwrMeasurementQuality.Ideal, legacyRwr.Quality);
        Assert.True(legacyRwr.Quality.IsIdeal);
        RwrDefinition extendedRwr = extendedSet.Rwrs["rwr.simdef"];
        Assert.Equal(2.0e6, extendedRwr.Quality.FrequencySigmaHz, 6);
        Assert.Equal(0.05, extendedRwr.Quality.BandwidthRelativeSigma, 12);
        Assert.Equal(0.02, extendedRwr.Quality.PriRelativeSigma, 12);
        Assert.False(extendedRwr.Quality.IsIdeal);
        Assert.Equal(-0.6, extendedRwr.Coverage.MinElevationRad, 12);
        Assert.Equal(0.5, extendedRwr.Coverage.MaxElevationRad, 12);
        Assert.True(extendedRwr.Coverage.HasElevationMeasurement);
        Assert.Equal(legacyRwr.Receiver.CenterFrequencyHz, extendedRwr.Receiver.CenterFrequencyHz);

        Assert.Throws<InvalidDataException>(() => ConfigBaker.Bake(baseYaml +
            "\nmeasurement_quality:\n  frequency_sigma_hz: -1.0\n  bandwidth_relative_sigma: 0.0\n  pri_relative_sigma: 0.0\n"));
    }

    [Fact]
    public void EwPodMeasurementQualityOptionalSectionBakesAndLoadsLegacyIdeal()
    {
        string root = RepoConfigRoot();
        string baseYaml = File.ReadAllText(Path.Combine(root, "reference", "modern", "drfm-pod.yaml"));
        byte[] legacyPack = ConfigBaker.Bake(baseYaml);
        string extendedYaml = baseYaml +
            "\nmeasurement_quality:\n  frequency_sigma_hz: 1500000.0\n  bandwidth_relative_sigma: 0.04\n  pri_relative_sigma: 0.015\n";
        byte[] extendedPack = ConfigBaker.Bake(extendedYaml);
        SimDefSet legacySet = SimDef.Load(new Dictionary<string, ReadOnlyMemory<byte>> { ["ew.simdef"] = legacyPack });
        SimDefSet extendedSet = SimDef.Load(new Dictionary<string, ReadOnlyMemory<byte>> { ["ew.simdef"] = extendedPack });
        EwPodDefinition legacyPod = legacySet.EwPods["ew.simdef"];
        Assert.Equal(RwrMeasurementQuality.Ideal, legacyPod.Quality);
        EwPodDefinition extendedPod = extendedSet.EwPods["ew.simdef"];
        Assert.Equal(1.5e6, extendedPod.Quality.FrequencySigmaHz, 6);
        Assert.Equal(0.04, extendedPod.Quality.BandwidthRelativeSigma, 12);
        Assert.Equal(0.015, extendedPod.Quality.PriRelativeSigma, 12);
        Assert.Equal(legacyPod.Receiver.CenterFrequencyHz, extendedPod.Receiver.CenterFrequencyHz);
        Assert.Equal(legacyPod.Waveform.WaveformKind, extendedPod.Waveform.WaveformKind);
    }

    [Fact]
    public void AirframePropulsionKindOptionalSectionBakesAndLoadsLegacyUnknown()
    {
        string root = RepoConfigRoot();
        string baseYaml = File.ReadAllText(Path.Combine(root, "reference", "modern", "aesa-fighter.yaml"));
        byte[] legacyPack = ConfigBaker.Bake(baseYaml);
        byte[] extendedPack = ConfigBaker.Bake(baseYaml + "\npropulsion_kind: jet\n");
        SimDefSet legacySet = SimDef.Load(new Dictionary<string, ReadOnlyMemory<byte>> { ["airframe.simdef"] = legacyPack });
        SimDefSet extendedSet = SimDef.Load(new Dictionary<string, ReadOnlyMemory<byte>> { ["airframe.simdef"] = extendedPack });
        AirframeDefinition legacyAirframe = legacySet.Airframes["airframe.simdef"];
        AirframeDefinition extendedAirframe = extendedSet.Airframes["airframe.simdef"];
        Assert.Equal(RfTargetPropulsionKind.Unknown, legacyAirframe.PropulsionKind);
        Assert.Equal(RfTargetPropulsionKind.Jet, extendedAirframe.PropulsionKind);
        Assert.Equal(legacyAirframe.MassKg, extendedAirframe.MassKg);
        Assert.Equal(legacyAirframe.SensorMounts.Count, extendedAirframe.SensorMounts.Count);
        Assert.Throws<InvalidDataException>(() => ConfigBaker.Bake(baseYaml + "\npropulsion_kind: missile\n"));
        Assert.Throws<InvalidDataException>(() => ConfigBaker.Bake(baseYaml + "\npropulsion_kind: warp\n"));
    }

    [Fact]
    public void WaveformAndReceiverNctrCapabilityFlagsBakeLoadAndEmit()
    {
        string root = RepoConfigRoot();
        string baseYaml = File.ReadAllText(Path.Combine(root, "reference", "modern", "aesa-radar.yaml"));
        string nctrYaml = baseYaml.Replace("home_on_jam]", "home_on_jam, nctr_hrr, nctr_jem]", StringComparison.Ordinal);
        Assert.NotEqual(baseYaml, nctrYaml);
        byte[] pack = ConfigBaker.Bake(nctrYaml);
        SimDefSet assets = SimDef.Load(new Dictionary<string, ReadOnlyMemory<byte>> { ["radar.simdef"] = pack });
        RfEccmCapabilities expected = RfEccmCapabilities.NctrHighRangeResolution | RfEccmCapabilities.NctrJetEngineModulation;
        RadarDefinition radar = assets.Radars["radar.simdef"];
        Assert.Equal(expected, radar.Receiver.EccmFlags & expected);
        Assert.Equal(expected, radar.Waveform.EccmFlags & expected);
        var dwell = new ScheduledDwell
        {
            Mode = RfRadarMode.Tws,
            ScheduleStep = 0,
            BeamDirectionWorld = new Vec3d(1, 0, 0),
            DwellS = 0.005,
            AllocatedTrFraction = 1.0,
            EffectiveGainLin = radar.Aperture.Antenna.MainlobeGainLin,
        };
        ApertureConfig ap = radar.Aperture;
        WaveformConfig wf = radar.Waveform;
        WaveformEmitter.Emit(in ap, in wf, in dwell, EntityHandle.Create(1, 1), default, default, out RfEmission emission);
        Assert.Equal(expected, emission.EccmFlags & expected);
        Assert.Throws<InvalidDataException>(() => ConfigBaker.Bake(nctrYaml.Replace("nctr_jem]", "nctr_jem, nctr_unknown]", StringComparison.Ordinal)));
    }

    [Fact]
    public void EwPodLimitsOptionalSectionBakesAndLoadsLegacyAndAuthored()
    {
        string root = RepoConfigRoot();
        string baseYaml = File.ReadAllText(Path.Combine(root, "reference", "modern", "drfm-pod.yaml"));
        byte[] legacyPack = ConfigBaker.Bake(baseYaml);
        SimDefSet legacySet = SimDef.Load(new Dictionary<string, ReadOnlyMemory<byte>> { ["ew.simdef"] = legacyPack });
        EwPodDefinition legacyPod = legacySet.EwPods["ew.simdef"];
        Assert.Equal(Math.PI, legacyPod.Limits.FieldOfViewHalfAngleRad, 12);
        Assert.True(legacyPod.Limits.ReceiveWhileTransmitting);
        Assert.Equal(0.5, legacyPod.Limits.HoldTimeoutS, 12);
        Assert.Equal(legacyPod.Receiver.Antenna, legacyPod.Limits.TxAntenna);

        string authoredYaml = baseYaml +
            "\npod_limits:\n  field_of_view_half_angle_rad: 1.1\n  receive_while_transmitting: false\n  hold_timeout_s: 1.25\n" +
            "  tx_antenna:\n    mainlobe_gain_lin: 50.0\n    sidelobe_gain_lin: 1.5\n    half_beamwidth_rad: 0.25\n";
        byte[] authoredPack = ConfigBaker.Bake(authoredYaml);
        Assert.NotEqual(legacyPack.Length, authoredPack.Length);
        SimDefSet authoredSet = SimDef.Load(new Dictionary<string, ReadOnlyMemory<byte>> { ["ew.simdef"] = authoredPack });
        EwPodDefinition authoredPod = authoredSet.EwPods["ew.simdef"];
        Assert.Equal(1.1, authoredPod.Limits.FieldOfViewHalfAngleRad, 12);
        Assert.False(authoredPod.Limits.ReceiveWhileTransmitting);
        Assert.Equal(1.25, authoredPod.Limits.HoldTimeoutS, 12);
        Assert.Equal(50.0, authoredPod.Limits.TxAntenna.MainlobeGainLin, 12);
        Assert.Equal(1.5, authoredPod.Limits.TxAntenna.SidelobeGainLin, 12);
        Assert.Equal(0.25, authoredPod.Limits.TxAntenna.HalfBeamwidthRad, 12);
        Assert.Equal(legacyPod.Receiver.CenterFrequencyHz, authoredPod.Receiver.CenterFrequencyHz);
        Assert.Equal(legacyPod.Waveform.WaveformKind, authoredPod.Waveform.WaveformKind);

        // Partial mapping inherits legacy defaults for omitted limits and Tx antenna from receiver.
        string partialYaml = baseYaml + "\npod_limits:\n  hold_timeout_s: 2.0\n";
        SimDefSet partialSet = SimDef.Load(new Dictionary<string, ReadOnlyMemory<byte>> { ["ew.simdef"] = ConfigBaker.Bake(partialYaml) });
        EwPodDefinition partialPod = partialSet.EwPods["ew.simdef"];
        Assert.Equal(Math.PI, partialPod.Limits.FieldOfViewHalfAngleRad, 12);
        Assert.True(partialPod.Limits.ReceiveWhileTransmitting);
        Assert.Equal(2.0, partialPod.Limits.HoldTimeoutS, 12);
        Assert.Equal(partialPod.Receiver.Antenna, partialPod.Limits.TxAntenna);

        Assert.Throws<InvalidDataException>(() => ConfigBaker.Bake(baseYaml + "\npod_limits:\n  hold_timeout_s: -1.0\n"));
        Assert.Throws<InvalidDataException>(() => ConfigBaker.Bake(baseYaml + "\npod_limits:\n  field_of_view_half_angle_rad: 4.0\n"));
    }

    [Fact]
    public void SarhSeekerCcmOptionalSectionBakesAndLoadsLegacyAndAuthored()
    {
        string root = RepoConfigRoot();
        string baseYaml = File.ReadAllText(Path.Combine(root, "reference", "cold-war", "sarh-missile.yaml"));
        byte[] legacyPack = ConfigBaker.Bake(baseYaml);
        SimDefSet legacySet = SimDef.Load(new Dictionary<string, ReadOnlyMemory<byte>> { ["ordnance.simdef"] = legacyPack });
        SarhSeekerSpec legacySeeker = legacySet.Ordnances["ordnance.simdef"].SarhSeeker!;
        CcmConfig defaults = SarhSeekerKernel.DefaultCcmConfig;
        Assert.Equal(defaults.SlbGuardRatioLin, legacySeeker.CcmConfig.SlbGuardRatioLin, 12);
        Assert.Equal(defaults.LeadingEdgeRangeGateM, legacySeeker.CcmConfig.LeadingEdgeRangeGateM, 12);
        Assert.Equal(defaults.ConicalScanAmSensitivityRad, legacySeeker.CcmConfig.ConicalScanAmSensitivityRad, 12);
        Assert.Equal(defaults.BypassCcmGates, legacySeeker.CcmConfig.BypassCcmGates);

        string authoredYaml = baseYaml.Replace("seeker:\n",
            "seeker:\n  ccm:\n    conical_scan_am_sensitivity_rad: 0.22\n    leading_edge_range_gate_m: 120.0\n    bypass_ccm_gates: true\n",
            StringComparison.Ordinal);
        Assert.NotEqual(baseYaml, authoredYaml);
        byte[] authoredPack = ConfigBaker.Bake(authoredYaml);
        Assert.NotEqual(legacyPack.Length, authoredPack.Length);
        SimDefSet authoredSet = SimDef.Load(new Dictionary<string, ReadOnlyMemory<byte>> { ["ordnance.simdef"] = authoredPack });
        SarhSeekerSpec authoredSeeker = authoredSet.Ordnances["ordnance.simdef"].SarhSeeker!;
        Assert.Equal(0.22, authoredSeeker.CcmConfig.ConicalScanAmSensitivityRad, 12);
        Assert.Equal(120.0, authoredSeeker.CcmConfig.LeadingEdgeRangeGateM, 12);
        Assert.True(authoredSeeker.CcmConfig.BypassCcmGates);
        Assert.Equal(defaults.SlbGuardRatioLin, authoredSeeker.CcmConfig.SlbGuardRatioLin, 12);
        Assert.Equal(defaults.CrossEyeAngleScaleRad, authoredSeeker.CcmConfig.CrossEyeAngleScaleRad, 12);
        Assert.Equal(legacySeeker.Receiver.CenterFrequencyHz, authoredSeeker.Receiver.CenterFrequencyHz, 6);
        Assert.Equal(legacySeeker.GimbalLimitRad, authoredSeeker.GimbalLimitRad, 12);

        Assert.Throws<InvalidDataException>(() => ConfigBaker.Bake(baseYaml.Replace("seeker:\n",
            "seeker:\n  ccm:\n    slc_null_depth_lin: 2.0\n", StringComparison.Ordinal)));
        Assert.Throws<InvalidDataException>(() => ConfigBaker.Bake(baseYaml.Replace("seeker:\n",
            "seeker:\n  ccm:\n    unknown_gate: 1.0\n", StringComparison.Ordinal)));
    }

    [Fact]
    public void SarhSeekerFloodIlluminationFlagBakesAndLoads()
    {
        string root = RepoConfigRoot();
        string baseYaml = File.ReadAllText(Path.Combine(root, "reference", "cold-war", "sarh-missile.yaml"));
        byte[] legacyPack = ConfigBaker.Bake(baseYaml);
        SimDefSet legacySet = SimDef.Load(new Dictionary<string, ReadOnlyMemory<byte>> { ["ordnance.simdef"] = legacyPack });
        SarhSeekerSpec legacySeeker = legacySet.Ordnances["ordnance.simdef"].SarhSeeker!;
        Assert.False(legacySeeker.FloodIllumination);
        Assert.Equal(SarhSeekerKernel.DefaultCcmConfig.LeadingEdgeRangeGateM, legacySeeker.CcmConfig.LeadingEdgeRangeGateM, 12);

        string floodYaml = baseYaml.Replace("seeker:\n", "seeker:\n  flood_illumination: true\n", StringComparison.Ordinal);
        Assert.NotEqual(baseYaml, floodYaml);
        byte[] floodPack = ConfigBaker.Bake(floodYaml);
        // Only flag bit 3 changes; the section-7 payload length stays 151 bytes.
        Assert.Equal(legacyPack.Length, floodPack.Length);
        SimDefSet floodSet = SimDef.Load(new Dictionary<string, ReadOnlyMemory<byte>> { ["ordnance.simdef"] = floodPack });
        SarhSeekerSpec floodSeeker = floodSet.Ordnances["ordnance.simdef"].SarhSeeker!;
        Assert.True(floodSeeker.FloodIllumination);
        Assert.Equal(legacySeeker.Receiver.CenterFrequencyHz, floodSeeker.Receiver.CenterFrequencyHz, 6);
        Assert.Equal(legacySeeker.GimbalLimitRad, floodSeeker.GimbalLimitRad, 12);
        Assert.Equal(legacySeeker.CcmConfig.ConicalScanAmSensitivityRad, floodSeeker.CcmConfig.ConicalScanAmSensitivityRad, 12);
        Assert.Throws<InvalidDataException>(() => ConfigBaker.Bake(baseYaml.Replace("seeker:\n",
            "seeker:\n  flood_illumination: maybe\n", StringComparison.Ordinal)));
    }

    [Fact]
    public void RadarStageConfigsOptionalSectionBakesAndLoadsLegacyAndAuthored()
    {
        string root = RepoConfigRoot();
        string baseYaml = File.ReadAllText(Path.Combine(root, "reference", "modern", "aesa-radar.yaml"));
        byte[] legacyPack = ConfigBaker.Bake(baseYaml);
        SimDefSet legacySet = SimDef.Load(new Dictionary<string, ReadOnlyMemory<byte>> { ["radar.simdef"] = legacyPack });
        RadarDefinition legacyRadar = legacySet.Radars["radar.simdef"];
        FrontEndConfig legacyFe = legacyRadar.FrontEnd;
        CcmConfig legacyCcm = legacyRadar.Ccm;
        Assert.Equal(1e-6, legacyFe.FalseAlarmProbabilityPfa, 15);
        Assert.Equal(8, legacyFe.CfarReferenceCellsHalfN);
        Assert.Equal(25.0, legacyFe.MlcNotchHalfWidthMps, 12);
        Assert.Equal(1.6, legacyFe.MonopulseSlopeKm, 12);
        Assert.Equal(4.0, legacyCcm.SlbGuardRatioLin, 12);
        Assert.Equal(75.0, legacyCcm.LeadingEdgeRangeGateM, 12);
        Assert.False(legacyCcm.BypassCcmGates);

        string authoredYaml = baseYaml +
            "\nfront_end:\n  false_alarm_probability_pfa: 1.0e-4\n  cfar_reference_cells_half_n: 4\n  non_coherent_integrations_n: 3\n  origin_altitude_m: 250.0\n  bypass_cfar_threshold: true\n" +
            "ccm:\n  slb_guard_ratio_lin: 6.0\n  range_rate_consistency_tol_mps: 55.0\n  bypass_ccm_gates: true\n";
        byte[] authoredPack = ConfigBaker.Bake(authoredYaml);
        Assert.NotEqual(legacyPack.Length, authoredPack.Length);
        SimDefSet authoredSet = SimDef.Load(new Dictionary<string, ReadOnlyMemory<byte>> { ["radar.simdef"] = authoredPack });
        RadarDefinition authoredRadar = authoredSet.Radars["radar.simdef"];
        FrontEndConfig authoredFe = authoredRadar.FrontEnd;
        CcmConfig authoredCcm = authoredRadar.Ccm;
        Assert.Equal(1.0e-4, authoredFe.FalseAlarmProbabilityPfa, 15);
        Assert.Equal(4, authoredFe.CfarReferenceCellsHalfN);
        Assert.Equal(3, authoredFe.NonCoherentIntegrationsN);
        Assert.Equal(250.0, authoredFe.OriginAltitudeM, 12);
        Assert.True(authoredFe.BypassCfarThreshold);
        Assert.Equal(25.0, authoredFe.MlcNotchHalfWidthMps, 12);
        Assert.Equal(1.6, authoredFe.MonopulseSlopeKm, 12);
        Assert.Equal(6.0, authoredCcm.SlbGuardRatioLin, 12);
        Assert.Equal(55.0, authoredCcm.RangeRateConsistencyTolMps, 12);
        Assert.True(authoredCcm.BypassCcmGates);
        Assert.Equal(75.0, authoredCcm.LeadingEdgeRangeGateM, 12);
        Assert.Equal(legacyRadar.Receiver.CenterFrequencyHz, authoredRadar.Receiver.CenterFrequencyHz, 6);
        Assert.Equal(legacyRadar.Waveform.PeakPowerW, authoredRadar.Waveform.PeakPowerW, 6);
        Assert.Equal(legacyRadar.Aperture.TotalTrModules, authoredRadar.Aperture.TotalTrModules);

        // Front-end-only authoring leaves CCM at legacy defaults.
        string frontOnlyYaml = baseYaml + "\nfront_end:\n  glint_factor: 0.1\n";
        SimDefSet frontOnlySet = SimDef.Load(new Dictionary<string, ReadOnlyMemory<byte>> { ["radar.simdef"] = ConfigBaker.Bake(frontOnlyYaml) });
        RadarDefinition frontOnlyRadar = frontOnlySet.Radars["radar.simdef"];
        Assert.Equal(0.1, frontOnlyRadar.FrontEnd.GlintFactor, 12);
        Assert.Equal(legacyCcm.SlbGuardRatioLin, frontOnlyRadar.Ccm.SlbGuardRatioLin, 12);
        Assert.Equal(legacyFe.OriginAltitudeM, frontOnlyRadar.FrontEnd.OriginAltitudeM, 12);

        Assert.Throws<InvalidDataException>(() => ConfigBaker.Bake(baseYaml + "\nfront_end:\n  false_alarm_probability_pfa: 0.0\n"));
        Assert.Throws<InvalidDataException>(() => ConfigBaker.Bake(baseYaml + "\nfront_end:\n  cfar_reference_cells_half_n: 1.5\n"));
        Assert.Throws<InvalidDataException>(() => ConfigBaker.Bake(baseYaml + "\nccm:\n  unknown_gate: 1.0\n"));
    }

    [Fact]
    public void RwrEwPodAndSeekerFrontEndSectionsBakeAndLoad()
    {
        string root = RepoConfigRoot();

        // RWR optional section 15: front_end override persists with coverage/quality defaults intact.
        string rwrYaml = File.ReadAllText(Path.Combine(root, "reference", "modern", "rwr-esm.yaml"));
        SimDefSet rwrLegacySet = SimDef.Load(new Dictionary<string, ReadOnlyMemory<byte>>
        {
            ["rwr.simdef"] = ConfigBaker.Bake(rwrYaml),
        });
        RwrDefinition rwrLegacy = rwrLegacySet.Rwrs["rwr.simdef"];
        FrontEndConfig feLegacy = FrontEndConfig.LegacyRadarDefault;
        Assert.Equal(feLegacy.FalseAlarmProbabilityPfa, rwrLegacy.FrontEnd.FalseAlarmProbabilityPfa, 15);
        string rwrAuthoredYaml = rwrYaml +
            "\nfront_end:\n  false_alarm_probability_pfa: 1.0e-5\n  cfar_reference_cells_half_n: 6\n  non_coherent_integrations_n: 2\n  origin_altitude_m: 120.0\n  bypass_cfar_threshold: true\n";
        byte[] rwrLegacyPack = ConfigBaker.Bake(rwrYaml);
        byte[] rwrAuthoredPack = ConfigBaker.Bake(rwrAuthoredYaml);
        Assert.NotEqual(rwrLegacyPack.Length, rwrAuthoredPack.Length);
        RwrDefinition rwrAuthored = SimDef.Load(new Dictionary<string, ReadOnlyMemory<byte>>
        {
            ["rwr.simdef"] = rwrAuthoredPack,
        }).Rwrs["rwr.simdef"];
        Assert.Equal(1.0e-5, rwrAuthored.FrontEnd.FalseAlarmProbabilityPfa, 15);
        Assert.Equal(6, rwrAuthored.FrontEnd.CfarReferenceCellsHalfN);
        Assert.Equal(2, rwrAuthored.FrontEnd.NonCoherentIntegrationsN);
        Assert.Equal(120.0, rwrAuthored.FrontEnd.OriginAltitudeM, 12);
        Assert.True(rwrAuthored.FrontEnd.BypassCfarThreshold);
        Assert.Equal(feLegacy.MlcNotchHalfWidthMps, rwrAuthored.FrontEnd.MlcNotchHalfWidthMps, 12);
        Assert.Equal(rwrLegacy.Receiver.CenterFrequencyHz, rwrAuthored.Receiver.CenterFrequencyHz, 6);
        Assert.Equal(rwrLegacy.Coverage, rwrAuthored.Coverage);
        Assert.Equal(rwrLegacy.Quality, rwrAuthored.Quality);

        // EW pod optional section 15: front_end override persists with limits/quality defaults intact.
        string ewYaml = File.ReadAllText(Path.Combine(root, "reference", "modern", "drfm-pod.yaml"));
        EwPodDefinition ewLegacy = SimDef.Load(new Dictionary<string, ReadOnlyMemory<byte>>
        {
            ["ew.simdef"] = ConfigBaker.Bake(ewYaml),
        }).EwPods["ew.simdef"];
        string ewAuthoredYaml = ewYaml +
            "\nfront_end:\n  false_alarm_probability_pfa: 2.0e-5\n  glint_factor: 0.1\n  bypass_coherent_filter: true\n";
        Assert.NotEqual(ConfigBaker.Bake(ewYaml).Length, ConfigBaker.Bake(ewAuthoredYaml).Length);
        EwPodDefinition ewAuthored = SimDef.Load(new Dictionary<string, ReadOnlyMemory<byte>>
        {
            ["ew.simdef"] = ConfigBaker.Bake(ewAuthoredYaml),
        }).EwPods["ew.simdef"];
        Assert.Equal(2.0e-5, ewAuthored.FrontEnd.FalseAlarmProbabilityPfa, 15);
        Assert.Equal(0.1, ewAuthored.FrontEnd.GlintFactor, 12);
        Assert.True(ewAuthored.FrontEnd.BypassCoherentFilter);
        Assert.Equal(feLegacy.CfarReferenceCellsHalfN, ewAuthored.FrontEnd.CfarReferenceCellsHalfN);
        Assert.Equal(ewLegacy.Receiver.CenterFrequencyHz, ewAuthored.Receiver.CenterFrequencyHz, 6);
        Assert.Equal(ewLegacy.Limits.HoldTimeoutS, ewAuthored.Limits.HoldTimeoutS, 12);
        Assert.Equal(ewLegacy.Quality, ewAuthored.Quality);

        // SARH seeker optional section 16: seeker.front_end override persists with CCM/other defaults intact.
        string seekerYaml = File.ReadAllText(Path.Combine(root, "reference", "cold-war", "sarh-missile.yaml"));
        SarhSeekerSpec seekerLegacy = SimDef.Load(new Dictionary<string, ReadOnlyMemory<byte>>
        {
            ["ordnance.simdef"] = ConfigBaker.Bake(seekerYaml),
        }).Ordnances["ordnance.simdef"].SarhSeeker!;
        string seekerAuthoredYaml = seekerYaml.Replace("seeker:\n",
            "seeker:\n  front_end:\n    false_alarm_probability_pfa: 5.0e-6\n    monopulse_slope_km: 2.2\n    bypass_cfar_threshold: true\n", StringComparison.Ordinal);
        byte[] seekerLegacyPack = ConfigBaker.Bake(seekerYaml);
        byte[] seekerAuthoredPack = ConfigBaker.Bake(seekerAuthoredYaml);
        Assert.NotEqual(seekerLegacyPack.Length, seekerAuthoredPack.Length);
        SarhSeekerSpec seekerAuthored = SimDef.Load(new Dictionary<string, ReadOnlyMemory<byte>>
        {
            ["ordnance.simdef"] = seekerAuthoredPack,
        }).Ordnances["ordnance.simdef"].SarhSeeker!;
        Assert.Equal(5.0e-6, seekerAuthored.FrontEnd.FalseAlarmProbabilityPfa, 15);
        Assert.Equal(2.2, seekerAuthored.FrontEnd.MonopulseSlopeKm, 12);
        Assert.True(seekerAuthored.FrontEnd.BypassCfarThreshold);
        Assert.Equal(feLegacy.MlcNotchHalfWidthMps, seekerAuthored.FrontEnd.MlcNotchHalfWidthMps, 12);
        Assert.False(seekerAuthored.FloodIllumination);
        Assert.Equal(seekerLegacy.CcmConfig.LeadingEdgeRangeGateM, seekerAuthored.CcmConfig.LeadingEdgeRangeGateM, 12);
        Assert.Equal(seekerLegacy.Receiver.CenterFrequencyHz, seekerAuthored.Receiver.CenterFrequencyHz, 6);
        Assert.Equal(seekerLegacy.HandoffRangeM, seekerAuthored.HandoffRangeM, 12);

        // Invalid values reject on every new mapping.
        Assert.Throws<InvalidDataException>(() => ConfigBaker.Bake(rwrYaml + "\nfront_end:\n  false_alarm_probability_pfa: 0.0\n"));
        Assert.Throws<InvalidDataException>(() => ConfigBaker.Bake(ewYaml + "\nfront_end:\n  cfar_reference_cells_half_n: 1.5\n"));
        Assert.Throws<InvalidDataException>(() => ConfigBaker.Bake(seekerYaml.Replace("seeker:\n",
            "seeker:\n  front_end:\n    glint_factor: -0.2\n", StringComparison.Ordinal)));
    }
}
