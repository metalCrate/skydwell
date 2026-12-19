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
/// Reference-config acceptance tests for the modular early F-16A AN/APG-66 asset
/// under configs/radars/an-apg-66.yaml. Covers the baked pack and provenance
/// shape, alpha-beta/single-target tracker fields, all mode-profile resolutions,
/// a warmed zero-allocation RWS MPRF/LPRF bus switch, and mounted live
/// acquisition/retention of a co-altitude target in RWS MPRF and in the
/// STT/ACM/SAM profiles.
/// </summary>
public sealed class Apg66ConfigTests
{
    private const double Dt = 1.0 / 120.0;
    private const string RadarKey = "radars/an-apg-66.simdef";
    private const string PlatformKey = "test/apg66-platform.simdef";
    private const string AirKey = "standard-atmosphere.simdef";
    private const string TerrainKey = "flat-grass.simdef";
    private const ulong Seed = 12345UL;
    // Recalibrated RadarFitter values after review-1142 recentered the look-down
    // anchor on the 46 km band midpoint: seed 20261219, loss 1.0735897361.
    // The MPRF value is the declared 4.0 upper bound (parameter_hit_bound warning).
    private const double ExpectedMprfSystemLossLin = 4.0;
    private const double ExpectedLprfSystemLossLin = 1.5966462219098325;
    private const string ExpectedApg66PackSha256 = "79FA11F0FAF0771E1D3FAAB9AC1638C6A01D5FFD9499BD769FFB1F960DDE1B5F";

    [Fact]
    public void Apg66ModularAssetBakesAndResolvesEveryAuthoredModeProfile()
    {
        string root = RepoConfigRoot();
        SortedDictionary<string, ReadOnlyMemory<byte>> packs = ConfigBaker.BakeDirectory(root);

        // Components are validated as bake-time components only and never become
        // standalone packs; the one new pack is radars/an-apg-66.simdef.
        Assert.True(packs.ContainsKey(RadarKey));
        Assert.False(packs.ContainsKey("components/radar/apg66/waveform-mprf.simdef"));
        Assert.False(packs.ContainsKey("components/radar/apg66/aperture.simdef"));
        Assert.Equal(ExpectedApg66PackSha256, Convert.ToHexString(SHA256.HashData(packs[RadarKey].Span)));

        SimDefSet assets = SimDef.Load(packs);
        RadarDefinition radar = assets.Radars[RadarKey];

        // Aperture: 1970s mechanically scanned planar array with a nonzero elevation
        // field of regard, and the MSA total_tr_modules sentinel.
        Assert.Equal(RfSteeringKind.Msa, radar.Aperture.Steering);
        Assert.Equal(RfAngleTrackerKind.Monopulse, radar.Aperture.AngleTracker);
        Assert.Equal(1, radar.Aperture.TotalTrModules);
        Assert.Equal(Math.PI / 3.0, radar.Aperture.AzimuthHalfWidthRad, 12);
        Assert.Equal(Math.PI / 3.0, radar.Aperture.ElevationHalfWidthRad, 12);
        Assert.True(radar.Aperture.ElevationHalfWidthRad > 0.0);
        Assert.Equal(1, radar.Aperture.BarCount);
        Assert.Equal(2864.0, radar.Aperture.Antenna.MainlobeGainLin);
        Assert.Equal(9.06, radar.Aperture.Antenna.SidelobeGainLin);
        Assert.True(radar.Aperture.Antenna.SidelobeGainLin <= radar.Aperture.Antenna.MainlobeGainLin);
        Assert.Equal(0.03111, radar.Aperture.Antenna.HalfBeamwidthRad);
        Assert.Equal(20.0, radar.Aperture.SearchRateHz);
        Assert.Equal(10.0, radar.Aperture.TrackRateHz);
        Assert.Equal(40.0, radar.Aperture.TerminalSttRateHz);
        Assert.Equal(0.25, radar.Aperture.DwellBudgetSPerSec);

        // Era-appropriate single-target alpha-beta tracker; no IMM tier and no
        // modern wide association gate.
        TrackerConfig tracker = radar.Tracker;
        Assert.Equal(RadarTrackerKind.AlphaBeta, tracker.Kind);
        Assert.Equal(1, tracker.MaxTracks);
        Assert.Equal(0.60, tracker.ResolveAlphaGain());
        Assert.Equal(0.30, tracker.ResolveBetaGain());
        Assert.Equal(1, tracker.InitM);
        Assert.Equal(1, tracker.InitN);
        Assert.Equal(2.5, tracker.CoastThresholdS);
        Assert.Equal(5.0, tracker.DropThresholdS);
        Assert.Equal(25.0, tracker.GateGamma);
        Assert.True(tracker.GateGamma < 100.0, "APG-66 gate should remain far below the legacy 500.0 wide gate.");

        // Only frequency agility is authored; the optional stage components are
        // omitted, so legacy stage defaults apply with every bypass flag false.
        Assert.Equal(RfEccmCapabilities.FrequencyAgility, radar.Waveform.EccmFlags);
        Assert.Equal(RfEccmCapabilities.FrequencyAgility, radar.Receiver.EccmFlags);
        Assert.False(radar.FrontEnd.BypassCoherentFilter);
        Assert.False(radar.FrontEnd.BypassCfarThreshold);
        Assert.False(radar.Ccm.BypassCcmGates);
        Assert.Equal(FrontEndConfig.LegacyRadarDefault.FalseAlarmProbabilityPfa, radar.FrontEnd.FalseAlarmProbabilityPfa);
        Assert.Equal(CcmConfig.LegacyRadarDefault.RangeRateConsistencyTolMps, radar.Ccm.RangeRateConsistencyTolMps);

        // Receiver: X-band coherent two-way set tuned across the agile span.
        Assert.Equal(RfReceiverRole.TwoWayRadar, radar.Receiver.Role);
        Assert.Equal(RfBand.X, radar.Receiver.Passband);
        Assert.Equal(RfCoherenceMode.CoherentPulseDoppler, radar.Receiver.Coherence);
        Assert.Equal(RfAngleTrackerKind.Monopulse, radar.Receiver.AngleTracker);
        Assert.Equal(RfSteeringKind.Msa, radar.Receiver.Steering);
        Assert.Equal(RfPolarization.Vertical, radar.Receiver.Polarization);
        Assert.Equal(9.8e9, radar.Receiver.CenterFrequencyHz);
        Assert.Equal(8.0e6, radar.Receiver.BandwidthHz);
        Assert.Equal(3.16, radar.Receiver.NoiseFigureLin);
        Assert.Equal(1.0e-17, radar.Receiver.MinDetectableSignalW);
        Assert.Equal(1.5, radar.Receiver.SystemLossLin);
        Assert.Equal(2864.0, radar.Receiver.Antenna.MainlobeGainLin);
        Assert.Equal(9.06, radar.Receiver.Antenna.SidelobeGainLin);
        Assert.Equal(0.03111, radar.Receiver.Antenna.HalfBeamwidthRad);

        // Root default is the look-down MPRF waveform.
        Assert.Equal(RfWaveformKind.PulseDopplerMprf, radar.Waveform.WaveformKind);
        Assert.Equal(RfPrfRegime.Mprf, radar.Waveform.PrfRegime);
        Assert.Equal(ExpectedMprfSystemLossLin, radar.Waveform.SystemLossLin);
        Assert.Equal(7, radar.ModeProfiles.Length);
        AssertProfilePair(radar.ModeProfiles[0], RfRadarMode.Rws, RfPrfRegime.Mprf);
        AssertProfilePair(radar.ModeProfiles[1], RfRadarMode.Rws, RfPrfRegime.Lprf);
        AssertProfilePair(radar.ModeProfiles[2], RfRadarMode.Sam, RfPrfRegime.Mprf);
        AssertProfilePair(radar.ModeProfiles[3], RfRadarMode.Sam, RfPrfRegime.Lprf);
        AssertProfilePair(radar.ModeProfiles[4], RfRadarMode.Stt, RfPrfRegime.Mprf);
        AssertProfilePair(radar.ModeProfiles[5], RfRadarMode.Stt, RfPrfRegime.Lprf);
        AssertProfilePair(radar.ModeProfiles[6], RfRadarMode.Acm, RfPrfRegime.Lprf);

        // RWS: default MPRF look-down, explicit LPRF look-up override; no profile
        // selection by geometry or automatic switching is encoded.
        ResolvedRadarProfile rwsDefault = radar.ResolveProfile(RfRadarMode.Rws, false, RfPrfRegime.Mprf);
        Assert.Equal(0, rwsDefault.ProfileIndex);
        AssertWaveform(rwsDefault.Waveform, RfWaveformKind.PulseDopplerMprf, RfPrfRegime.Mprf, 12500.0, 0.000001);
        ResolvedRadarProfile rwsDefaultIgnoresRequestedPrf = radar.ResolveProfile(RfRadarMode.Rws, false, RfPrfRegime.Lprf);
        Assert.Equal(0, rwsDefaultIgnoresRequestedPrf.ProfileIndex);
        Assert.Equal(RfPrfRegime.Mprf, rwsDefaultIgnoresRequestedPrf.Waveform.PrfRegime);
        ResolvedRadarProfile rwsLprf = radar.ResolveProfile(RfRadarMode.Rws, true, RfPrfRegime.Lprf);
        Assert.Equal(1, rwsLprf.ProfileIndex);
        AssertWaveform(rwsLprf.Waveform, RfWaveformKind.PulseDopplerLprf, RfPrfRegime.Lprf, 2000.0, 0.000004);
        Assert.Equal(0, radar.ResolveProfile(RfRadarMode.Rws, true, RfPrfRegime.Mprf).ProfileIndex);

        // SAM (situational awareness track-and-scan): MPRF default, LPRF override.
        ResolvedRadarProfile samDefault = radar.ResolveProfile(RfRadarMode.Sam, false, RfPrfRegime.Mprf);
        Assert.Equal(2, samDefault.ProfileIndex);
        AssertWaveform(samDefault.Waveform, RfWaveformKind.PulseDopplerMprf, RfPrfRegime.Mprf, 12500.0, 0.000001);
        ResolvedRadarProfile samLprf = radar.ResolveProfile(RfRadarMode.Sam, true, RfPrfRegime.Lprf);
        Assert.Equal(3, samLprf.ProfileIndex);
        AssertWaveform(samLprf.Waveform, RfWaveformKind.PulseDopplerLprf, RfPrfRegime.Lprf, 2000.0, 0.000004);

        // STT: first authored STT profile is MPRF with its 15 kHz dedicated-track
        // override; explicit LPRF selects the 2.5 kHz STT profile.
        ResolvedRadarProfile sttDefault = radar.ResolveProfile(RfRadarMode.Stt, false, RfPrfRegime.Mprf);
        Assert.Equal(4, sttDefault.ProfileIndex);
        AssertWaveform(sttDefault.Waveform, RfWaveformKind.PulseDopplerMprf, RfPrfRegime.Mprf, 15000.0, 0.000001);
        ResolvedRadarProfile sttMprf = radar.ResolveProfile(RfRadarMode.Stt, true, RfPrfRegime.Mprf);
        Assert.Equal(4, sttMprf.ProfileIndex);
        Assert.Equal(15000.0, sttMprf.Waveform.PrfHz);
        ResolvedRadarProfile sttLprf = radar.ResolveProfile(RfRadarMode.Stt, true, RfPrfRegime.Lprf);
        Assert.Equal(5, sttLprf.ProfileIndex);
        AssertWaveform(sttLprf.Waveform, RfWaveformKind.PulseDopplerLprf, RfPrfRegime.Lprf, 2500.0, 0.000004);

        // ACM: only LPRF, with the close-in 4 kHz / 1 us override.
        ResolvedRadarProfile acm = radar.ResolveProfile(RfRadarMode.Acm, false, RfPrfRegime.Mprf);
        Assert.Equal(6, acm.ProfileIndex);
        AssertWaveform(acm.Waveform, RfWaveformKind.PulseDopplerLprf, RfPrfRegime.Lprf, 4000.0, 0.000001);
        Assert.Equal(6, radar.ResolveProfile(RfRadarMode.Acm, true, RfPrfRegime.Lprf).ProfileIndex);

        // Unconfigured modes or PRF overrides fall back to the root base profile.
        ResolvedRadarProfile twsFallback = radar.ResolveProfile(RfRadarMode.Tws, false, RfPrfRegime.Mprf);
        Assert.Equal(-1, twsFallback.ProfileIndex);
        Assert.Equal(RfWaveformKind.PulseDopplerMprf, twsFallback.Waveform.WaveformKind);
        Assert.Equal(12500.0, twsFallback.Waveform.PrfHz);
        ResolvedRadarProfile ramFallback = radar.ResolveProfile(RfRadarMode.Ram, true, RfPrfRegime.Lprf);
        Assert.Equal(-1, ramFallback.ProfileIndex);
        Assert.Equal(12500.0, ramFallback.Waveform.PrfHz);

        // Every profile inherits the base receiver/front-end/CCM stages and is a
        // distinct (radar_mode, prf_regime) pair by construction.
        for (int i = 0; i < radar.ModeProfiles.Length; i++)
        {
            RadarModeProfile profile = radar.ModeProfiles[i];
            Assert.False(profile.HasReceiverOverride);
            Assert.False(profile.HasFrontEndOverride);
            Assert.False(profile.HasCcmOverride);
            ResolvedRadarProfile resolved = radar.ResolveProfileByIndex(i);
            Assert.Equal(i, resolved.ProfileIndex);
            Assert.Equal(RfEccmCapabilities.FrequencyAgility, resolved.Waveform.EccmFlags);
            Assert.Equal(4, resolved.Waveform.HopSetSize);
            Assert.Equal(9.8e9, resolved.Waveform.CenterFrequencyHz);
            Assert.Equal(8.0e6, resolved.Waveform.BandwidthHz);
            Assert.Equal(20000.0, resolved.Waveform.PeakPowerW);
            Assert.Equal(
                resolved.Waveform.PrfRegime == RfPrfRegime.Mprf ? ExpectedMprfSystemLossLin : ExpectedLprfSystemLossLin,
                resolved.Waveform.SystemLossLin);
            Assert.True(resolved.Waveform.PulseWidthS * resolved.Waveform.PrfHz <= 1.0);
            Assert.Equal(radar.Receiver, resolved.Receiver);
            Assert.Equal(radar.FrontEnd, resolved.FrontEnd);
            Assert.Equal(radar.Ccm, resolved.Ccm);
        }
    }

    [Fact]
    public void MountedApg66RwsMprfAndLprfSwitchCleanlyWithZeroWarmAllocations()
    {
        string root = RepoConfigRoot();
        SortedDictionary<string, ReadOnlyMemory<byte>> packs = ConfigBaker.BakeDirectory(root);
        string basePlane = File.ReadAllText(Path.Combine(root, "synthetic-airframe.yaml"));
        packs[PlatformKey] = ConfigBaker.Bake(AppendRadarMount(basePlane, RadarKey));
        SimDefSet assets = SimDef.Load(packs);
        assets.VerifySensorMounts();
        Assert.True(assets.Radars.ContainsKey(RadarKey));
        Assert.True(assets.Airframes.ContainsKey(PlatformKey));

        SimWorld world = SimWorld.CreateMultiBody(Dt, Seed, 8, 1024, assets.ConfigSetHash);
        FlightState init = Flight(0.0, 0.0, 5000.0, 200.0, 0.0, 0.0, 0.0);
        EntityHandle radar = world.SpawnAirframe(assets, PlatformKey, AirKey, TerrainKey, in init, faction: 1);
        world.SetAirframeInput(radar, new PlayerInput { ThrottleLin = 1.0 });

        var mprfCommand = new RadarCommand { PowerOn = true, Mode = RfRadarMode.Rws };
        var lprfCommand = new RadarCommand
        {
            PowerOn = true,
            Mode = RfRadarMode.Rws,
            OverridePrfRegime = true,
            PrfRegime = RfPrfRegime.Lprf,
        };
        RadarCommand[] commands = [mprfCommand, lprfCommand];
        world.SetRadarCommand(radar, in mprfCommand);

        // Warm the same switching, emitter and bus-reading paths used by the
        // measured region: 12 steps (100 ms) per command at 20 Hz search rate.
        for (int step = 0; step < 144; step++)
        {
            if ((step % 12) == 0)
            {
                int commandIndex = (step / 12) & 1;
                world.SetRadarCommand(radar, in commands[commandIndex]);
            }

            SimWorld.AdvanceSteps(ref world, default, 1, Dt);
            ReadOnlySpan<RfEmission> warmEmissions = world.GetRfBusEmissionsForTest();
            ReadOnlySpan<RfRadarMode> warmModes = world.GetRfBusModesForTest();
            for (int e = 0; e < warmEmissions.Length; e++)
            {
                _ = warmEmissions[e];
                _ = warmModes[e];
            }
        }

        // Measured region: 48 steps (400 ms), alternating MPRF/LPRF each 12 steps.
        // No assertions or formatting here so allocation counters are not perturbed.
        long allocBefore = GC.GetAllocatedBytesForCurrentThread();
        int gen0Before = GC.CollectionCount(0);
        int totalEmits = 0;
        int mprfEmits = 0;
        int lprfEmits = 0;
        int wrongCommandWindow = 0;
        int wrongMode = 0;
        int wrongWaveformKind = 0;
        int wrongPrf = 0;
        int wrongBandwidth = 0;
        int wrongHopSet = 0;
        int wrongHopCenter = 0;
        int hopMatches = 0;
        int hopMask = 0;
        int wrongEccmFlags = 0;
        int wrongPeakPower = 0;
        for (int step = 0; step < 48; step++)
        {
            if ((step % 12) == 0)
            {
                int commandIndex = (step / 12) & 1;
                world.SetRadarCommand(radar, in commands[commandIndex]);
            }

            SimWorld.AdvanceSteps(ref world, default, 1, Dt);
            ReadOnlySpan<RfEmission> emissions = world.GetRfBusEmissionsForTest();
            ReadOnlySpan<RfRadarMode> modes = world.GetRfBusModesForTest();
            RfPrfRegime expectedRegime = ((step / 12) & 1) == 0 ? RfPrfRegime.Mprf : RfPrfRegime.Lprf;
            for (int e = 0; e < emissions.Length; e++)
            {
                if (emissions[e].Emitter != radar)
                {
                    continue;
                }

                RfEmission emission = emissions[e];
                RfRadarMode mode = modes[e];
                totalEmits++;
                if (mode != RfRadarMode.Rws)
                {
                    wrongMode++;
                }

                if (emission.PrfRegime == RfPrfRegime.Mprf)
                {
                    mprfEmits++;
                    if (emission.WaveformKind != RfWaveformKind.PulseDopplerMprf)
                    {
                        wrongWaveformKind++;
                    }

                    if (emission.PrfHz != 12500.0)
                    {
                        wrongPrf++;
                    }
                }
                else if (emission.PrfRegime == RfPrfRegime.Lprf)
                {
                    lprfEmits++;
                    if (emission.WaveformKind != RfWaveformKind.PulseDopplerLprf)
                    {
                        wrongWaveformKind++;
                    }

                    if (emission.PrfHz != 2000.0)
                    {
                        wrongPrf++;
                    }
                }
                else
                {
                    wrongWaveformKind++;
                }

                if (emission.PrfRegime != expectedRegime)
                {
                    wrongCommandWindow++;
                }

                if (emission.BandwidthHz != 1.6e6)
                {
                    wrongBandwidth++;
                }

                // Four guard-spaced channels over 8 MHz at 9.8 GHz: centres are
                // 9.797, 9.799, 9.801 and 9.803 GHz. Frequency agility must emit
                // exactly one of these centres per emission and visit all four.
                const double hopToleranceHz = 1.0;
                int hopIndex = -1;
                if (Math.Abs(emission.CenterFrequencyHz - 9.797e9) <= hopToleranceHz)
                {
                    hopIndex = 0;
                }
                else if (Math.Abs(emission.CenterFrequencyHz - 9.799e9) <= hopToleranceHz)
                {
                    hopIndex = 1;
                }
                else if (Math.Abs(emission.CenterFrequencyHz - 9.801e9) <= hopToleranceHz)
                {
                    hopIndex = 2;
                }
                else if (Math.Abs(emission.CenterFrequencyHz - 9.803e9) <= hopToleranceHz)
                {
                    hopIndex = 3;
                }

                if (hopIndex < 0)
                {
                    wrongHopCenter++;
                }
                else
                {
                    hopMatches++;
                    hopMask |= 1 << hopIndex;
                }

                if (emission.HopSetSize != 4)
                {
                    wrongHopSet++;
                }

                if (emission.EccmFlags != RfEccmCapabilities.FrequencyAgility)
                {
                    wrongEccmFlags++;
                }

                if (emission.PeakPowerW != 20000.0)
                {
                    wrongPeakPower++;
                }
            }
        }

        long allocAfter = GC.GetAllocatedBytesForCurrentThread();
        int gen0After = GC.CollectionCount(0);

        Assert.Equal(0L, allocAfter - allocBefore);
        Assert.Equal(gen0Before, gen0After);
        Assert.True(totalEmits >= 8, $"Expected at least 8 APG-66 emissions over 400 ms at 20 Hz, got {totalEmits}.");
        Assert.True(mprfEmits >= 2, $"Expected MPRF emissions in MPRF command windows, got {mprfEmits}.");
        Assert.True(lprfEmits >= 2, $"Expected LPRF emissions in LPRF command windows, got {lprfEmits}.");
        Assert.Equal(0, wrongCommandWindow);
        Assert.Equal(0, wrongMode);
        Assert.Equal(0, wrongWaveformKind);
        Assert.Equal(0, wrongPrf);
        Assert.Equal(0, wrongBandwidth);
        Assert.Equal(totalEmits, hopMatches);
        Assert.Equal(0, wrongHopCenter);
        Assert.Equal(0b1111, hopMask);
        Assert.Equal(0, wrongHopSet);
        Assert.Equal(0, wrongEccmFlags);
        Assert.Equal(0, wrongPeakPower);
    }

    [Fact]
    public void MountedApg66RwsMprfDetectsAndRetainsFirmCoAltitudeTrackAcrossSweeps()
    {
        SimDefSet assets = LoadMountedApg66Assets();
        var command = new RadarCommand { PowerOn = true, Mode = RfRadarMode.Rws };
        SimWorld world = CreateCoAltitudeTargetWorld(assets, command, targetSpeedX: 200.0, radarSpeedX: 300.0, out EntityHandle radar, out EntityHandle target);
        TrackSlot[] tracks = new TrackSlot[SimWorld.MaxTracksPerSlot];
        bool sawRwsEmission = false;
        bool sawFirmTarget = false;
        int rwsEmits = 0;
        for (int step = 0; step < 270; step++)
        {
            StabilizeAirframe(world, radar, 300.0);
            StabilizeAirframe(world, target, 200.0);
            SimWorld.AdvanceSteps(ref world, default, 1, Dt);
            ReadOnlySpan<RfEmission> emissions = world.GetRfBusEmissionsForTest();
            ReadOnlySpan<RfRadarMode> modes = world.GetRfBusModesForTest();
            for (int e = 0; e < emissions.Length; e++)
            {
                if (emissions[e].Emitter == radar)
                {
                    Assert.Equal(RfRadarMode.Rws, modes[e]);
                    Assert.Equal(RfWaveformKind.PulseDopplerMprf, emissions[e].WaveformKind);
                    rwsEmits++;
                    sawRwsEmission = true;
                }
            }

            int count = world.GetActiveRadarTracks(radar, tracks);
            if (TryFindTargetTrack(tracks.AsSpan(0, count), target, out TrackLifecycleState state, out _) &&
                state == TrackLifecycleState.Firm)
            {
                sawFirmTarget = true;
            }
        }

        int finalCount = world.GetActiveRadarTracks(radar, tracks);
        bool activeAtEnd = TryFindTargetTrack(tracks.AsSpan(0, finalCount), target, out TrackLifecycleState finalState, out uint finalTrackId);
        double nowS = world.Tick * Dt;
        double lastDetectionAgeS = double.PositiveInfinity;
        for (int t = 0; t < finalCount; t++)
        {
            if (tracks[t].TrackId == finalTrackId)
            {
                lastDetectionAgeS = nowS - tracks[t].LastDetectionTimeS;
            }
        }

        Assert.True(sawRwsEmission, "Expected RWS raster emissions from the mounted APG-66.");
        Assert.True(rwsEmits >= 8, $"Expected a sustained RWS raster across two sweeps, got {rwsEmits} emissions.");
        Assert.True(sawFirmTarget, "Expected the single co-altitude RWS bar to detect and promote a Firm target track.");
        Assert.True(activeAtEnd, "Expected the RWS target track to remain active after the second sweep.");
        Assert.Equal(TrackLifecycleState.Firm, finalState);
        Assert.True(lastDetectionAgeS <= 0.25,
            $"Expected a fresh detection on the return sweep (~2.094 s revisit); last detection age was {lastDetectionAgeS:F3} s.");
        Assert.NotEqual(0u, finalTrackId);
        Assert.True(world.TryGetRadarTrackEstimate(radar, finalTrackId, nowS, out OrdnanceTrackEstimate estimate));
        Assert.True(estimate.Valid);
        Assert.InRange(estimate.PositionM.X, 14000.0, 18000.0);
    }

    [Theory]
    // Live mounted-radar smoke coverage for the other five authored profiles: STT
    // MPRF/LPRF, ACM LPRF and SAM MPRF/LPRF. The target is co-altitude on the
    // boresight 15 km ahead; both airframes are pitch-stabilized by the helper
    // below because the synthetic test platform has no autopilot. SAM is a
    // track-while-scan mode, so its 10 Hz dedicated dwells legitimately interleave
    // with RWS raster emissions; those raster emissions are accepted only for SAM.
    [InlineData(RfRadarMode.Stt, false, RfPrfRegime.Mprf, RfWaveformKind.PulseDopplerMprf, 15000.0)]
    [InlineData(RfRadarMode.Stt, true, RfPrfRegime.Lprf, RfWaveformKind.PulseDopplerLprf, 2500.0)]
    [InlineData(RfRadarMode.Acm, false, RfPrfRegime.Lprf, RfWaveformKind.PulseDopplerLprf, 4000.0)]
    [InlineData(RfRadarMode.Sam, false, RfPrfRegime.Mprf, RfWaveformKind.PulseDopplerMprf, 12500.0)]
    [InlineData(RfRadarMode.Sam, true, RfPrfRegime.Lprf, RfWaveformKind.PulseDopplerLprf, 2000.0)]
    public void MountedApg66DedicatedAndTrackWhileScanProfilesAcquireCoAltitudeTarget(
        RfRadarMode mode, bool overridePrf, RfPrfRegime requestedRegime, RfWaveformKind expectedKind, double expectedPrfHz)
    {
        SimDefSet assets = LoadMountedApg66Assets();
        var command = new RadarCommand
        {
            PowerOn = true,
            Mode = mode,
            OverridePrfRegime = overridePrf,
            PrfRegime = requestedRegime,
        };
        SimWorld world = CreateCoAltitudeTargetWorld(assets, command, targetSpeedX: 200.0, radarSpeedX: 300.0, out EntityHandle radar, out EntityHandle target);
        TrackSlot[] tracks = new TrackSlot[SimWorld.MaxTracksPerSlot];
        bool sawExpectedEmission = false;
        bool sawSelectedMode = false;
        int matchingEmits = 0;
        bool sawFirmTarget = false;
        bool sawDedicatedSamRefresh = false;
        for (int step = 0; step < 150; step++)
        {
            // Capture the target track's last detection timestamp before this
            // tick. For SAM, a refresh counts only if the timestamp strictly
            // advances on a tick where the radar emitted a SAM dwell and no
            // RWS raster dwell, so neither a prior-tick detection nor an RWS
            // interleave update can satisfy the check.
            double lastDetectionBeforeS = double.NegativeInfinity;
            int beforeCount = world.GetActiveRadarTracks(radar, tracks);
            if (TryFindTargetTrack(tracks.AsSpan(0, beforeCount), target, out _, out uint beforeTrackId))
            {
                for (int t = 0; t < beforeCount; t++)
                {
                    if (tracks[t].TrackId == beforeTrackId)
                    {
                        lastDetectionBeforeS = tracks[t].LastDetectionTimeS;
                    }
                }
            }

            StabilizeAirframe(world, radar, 300.0);
            StabilizeAirframe(world, target, 200.0);
            SimWorld.AdvanceSteps(ref world, default, 1, Dt);
            ReadOnlySpan<RfEmission> emissions = world.GetRfBusEmissionsForTest();
            ReadOnlySpan<RfRadarMode> modes = world.GetRfBusModesForTest();
            bool radarSamDwellThisTick = false;
            bool radarRasterDwellThisTick = false;
            for (int e = 0; e < emissions.Length; e++)
            {
                if (emissions[e].Emitter != radar)
                {
                    continue;
                }

                RfEmission emission = emissions[e];
                RfRadarMode modeOnBus = modes[e];
                bool selectedMode = modeOnBus == mode;
                bool samRasterInterleave = mode == RfRadarMode.Sam && modeOnBus == RfRadarMode.Rws;
                Assert.True(selectedMode || samRasterInterleave,
                    $"Unexpected bus mode {modes[e]} for radar commanded to {mode}.");
                sawSelectedMode |= selectedMode;
                radarSamDwellThisTick |= modeOnBus == RfRadarMode.Sam;
                radarRasterDwellThisTick |= modeOnBus == RfRadarMode.Rws;
                Assert.Equal(expectedKind, emission.WaveformKind);
                Assert.Equal(expectedPrfHz, emission.PrfHz);
                Assert.Equal(expectedKind == RfWaveformKind.PulseDopplerMprf ? RfPrfRegime.Mprf : RfPrfRegime.Lprf, emission.PrfRegime);
                matchingEmits++;
                sawExpectedEmission = true;
            }

            if (mode == RfRadarMode.Sam && radarSamDwellThisTick && !radarRasterDwellThisTick)
            {
                int trackCount = world.GetActiveRadarTracks(radar, tracks);
                if (TryFindTargetTrack(tracks.AsSpan(0, trackCount), target, out TrackLifecycleState state, out uint currentTrackId) &&
                    state == TrackLifecycleState.Firm)
                {
                    for (int t = 0; t < trackCount; t++)
                    {
                        if (tracks[t].TrackId == currentTrackId &&
                            tracks[t].LastDetectionTimeS > lastDetectionBeforeS + 1e-9 &&
                            ((world.Tick * Dt) - tracks[t].LastDetectionTimeS) <= Dt + 1e-6)
                        {
                            sawDedicatedSamRefresh = true;
                        }
                    }
                }
            }

            int trackCountAfter = world.GetActiveRadarTracks(radar, tracks);
            if (TryFindTargetTrack(tracks.AsSpan(0, trackCountAfter), target, out TrackLifecycleState stateAfter, out _) &&
                stateAfter == TrackLifecycleState.Firm)
            {
                sawFirmTarget = true;
            }
        }

        int finalCount = world.GetActiveRadarTracks(radar, tracks);
        bool foundFinal = TryFindTargetTrack(tracks.AsSpan(0, finalCount), target, out TrackLifecycleState finalState, out uint finalTrackId);
        double nowS = world.Tick * Dt;
        double lastDetectionAgeS = 0.0;
        if (foundFinal)
        {
            for (int t = 0; t < finalCount; t++)
            {
                if (tracks[t].TrackId == finalTrackId)
                {
                    lastDetectionAgeS = nowS - tracks[t].LastDetectionTimeS;
                }
            }
        }

        Assert.True(sawExpectedEmission, "Expected the mounted APG-66 to emit the selected mode/profile waveform.");
        Assert.True(sawSelectedMode, $"Expected at least one dedicated {mode} dwell while commanded to {mode}.");
        Assert.True(matchingEmits >= 2, $"Expected repeated {mode} emissions, got {matchingEmits}.");
        Assert.True(sawFirmTarget, $"Expected {mode} with its selected waveform to promote a Firm co-altitude target track.");
        Assert.True(foundFinal, $"Expected an active target track at the end of the {mode} run.");
        Assert.NotEqual(0u, finalTrackId);
        if (mode is RfRadarMode.Stt or RfRadarMode.Acm)
        {
            Assert.Equal(TrackLifecycleState.Firm, finalState);
            Assert.True(lastDetectionAgeS <= 0.15, $"Expected a fresh {mode} track detection; age was {lastDetectionAgeS:F3} s.");
            Assert.True(world.TryGetRadarTrackEstimate(radar, finalTrackId, nowS, out OrdnanceTrackEstimate estimate));
            Assert.True(estimate.Valid);
            Assert.InRange(estimate.PositionM.X, 13500.0, 16500.0);
        }
        else
        {
            // SAM interleaves a 10 Hz track-and-scan dwell with the raster, so the
            // Firm track may be refreshed by either the dedicated or raster dwell.
            Assert.True(sawDedicatedSamRefresh,
                "Expected a dedicated SAM dwell to refresh the Firm target track within 50 ms.");
            Assert.True(finalState is TrackLifecycleState.Firm or TrackLifecycleState.Coasting);
            Assert.True(lastDetectionAgeS < 2.5, $"Expected the SAM track to still be Firm, not past coast; age was {lastDetectionAgeS:F3} s.");
        }
    }

    private static void AssertProfilePair(in RadarModeProfile profile, RfRadarMode mode, RfPrfRegime regime)
    {
        Assert.Equal(mode, profile.Mode);
        Assert.Equal(regime, profile.Waveform.PrfRegime);
    }

    private static void AssertWaveform(in WaveformConfig waveform, RfWaveformKind kind, RfPrfRegime regime,
        double prfHz, double pulseWidthS)
    {
        Assert.Equal(RfBand.X, waveform.Band);
        Assert.Equal(kind, waveform.WaveformKind);
        Assert.Equal(RfCoherenceMode.CoherentPulseDoppler, waveform.Coherence);
        Assert.Equal(regime, waveform.PrfRegime);
        Assert.Equal(RfPolarization.Vertical, waveform.Polarization);
        Assert.Equal(RfEccmCapabilities.FrequencyAgility, waveform.EccmFlags);
        Assert.Equal(9.8e9, waveform.CenterFrequencyHz);
        Assert.Equal(8.0e6, waveform.BandwidthHz);
        Assert.Equal(prfHz, waveform.PrfHz);
        Assert.Equal(pulseWidthS, waveform.PulseWidthS);
        Assert.Equal(4, waveform.HopSetSize);
        Assert.Equal(20000.0, waveform.PeakPowerW);
        Assert.Equal(
            regime == RfPrfRegime.Mprf ? ExpectedMprfSystemLossLin : ExpectedLprfSystemLossLin,
            waveform.SystemLossLin);
        Assert.True(waveform.PulseWidthS * waveform.PrfHz <= 1.0);
    }

    private static SimDefSet LoadMountedApg66Assets()
    {
        string root = RepoConfigRoot();
        SortedDictionary<string, ReadOnlyMemory<byte>> packs = ConfigBaker.BakeDirectory(root);
        string basePlane = File.ReadAllText(Path.Combine(root, "synthetic-airframe.yaml"));
        packs[PlatformKey] = ConfigBaker.Bake(AppendRadarMount(basePlane, RadarKey));
        SimDefSet assets = SimDef.Load(packs);
        assets.VerifySensorMounts();
        return assets;
    }

    private static SimWorld CreateCoAltitudeTargetWorld(SimDefSet assets, RadarCommand command, double targetSpeedX, double radarSpeedX,
        out EntityHandle radar, out EntityHandle target)
    {
        SimWorld world = SimWorld.CreateMultiBody(Dt, Seed, 8, 1024, assets.ConfigSetHash);
        FlightState radarInit = Flight(0.0, 0.0, 5000.0, radarSpeedX, 0.0, 0.0, 0.0);
        radar = world.SpawnAirframe(assets, PlatformKey, AirKey, TerrainKey, in radarInit, faction: 1);
        world.SetAirframeInput(radar, new PlayerInput { ThrottleLin = 0.0 });
        world.SetRadarCommand(radar, in command);
        FlightState targetInit = Flight(15000.0, 0.0, 5000.0, targetSpeedX, 0.0, 0.0, 0.0);
        target = world.SpawnAirframe(assets, PlatformKey, AirKey, TerrainKey, in targetInit, faction: 2);
        world.SetAirframeInput(target, new PlayerInput { ThrottleLin = 1.0 });
        return world;
    }

    // The synthetic airframe has no autopilot; neutral controls dive within a few hundred milliseconds.
    // A small test-side pitch damper keeps both airframes flying nearly level at the same
    // altitude (they still descend gently as speed bleeds off) so the engagement exercises
    // the radar rather than the open-loop airframe's pitch divergence. This is test harness
    // stabilization only; no autopilot or SimCore/SimCli code is changed.
    private static void StabilizeAirframe(SimWorld world, EntityHandle handle, double desiredSpeedMps)
    {
        if (!world.TryGetAirframeState(handle, out FlightState state, out _))
        {
            return;
        }

        Vec3d forward = FrameRotation.Rotate(state.BodyToWorld, new Vec3d(1.0, 0.0, 0.0));
        double pitchRad = Math.Asin(Math.Clamp(forward.Z, -1.0, 1.0));
        double trim = desiredSpeedMps > 250.0 ? -0.236 : -0.30;
        double pitchCmd = Math.Clamp(trim + (pitchRad * 8.0), -0.5, 0.2);
        double throttle = Math.Clamp(1.0 + (0.03 * (desiredSpeedMps - state.VelocityMps.X)), 0.0, 1.0);
        world.SetAirframeInput(handle, new PlayerInput { ThrottleLin = throttle, PitchLin = pitchCmd });
    }

    private static bool TryFindTargetTrack(ReadOnlySpan<TrackSlot> tracks, EntityHandle target,
        out TrackLifecycleState state, out uint trackId)
    {
        state = default;
        trackId = 0;
        for (int i = 0; i < tracks.Length; i++)
        {
            if (tracks[i].LastTargetHint == target && tracks[i].TrackId != 0)
            {
                state = tracks[i].State;
                trackId = tracks[i].TrackId;
                return true;
            }
        }

        return false;
    }

    private static string RepoConfigRoot()
    {
        foreach (string start in new[] { AppContext.BaseDirectory, Directory.GetCurrentDirectory() })
        {
            for (DirectoryInfo? directory = new(start); directory is not null; directory = directory.Parent)
            {
                string candidate = Path.Combine(directory.FullName, "configs");
                if (File.Exists(Path.Combine(candidate, "radars", "an-apg-66.yaml")) &&
                    File.Exists(Path.Combine(candidate, "reference", "README.md")))
                {
                    return candidate;
                }
            }
        }

        throw new DirectoryNotFoundException("Could not locate the repository configs/ directory from the test host.");
    }

    private static string AppendRadarMount(string basePlane, string radarAsset) =>
        basePlane + "\nrcs:\n  nose_m2: 3.0\n  beam_m2: 12.0\n  tail_m2: 6.0\nsensor_mounts:\n  - kind: radar\n    asset: " +
        radarAsset + "\n    offset_body_m: [0.0, 0.0, 0.0]\n";

    private static FlightState Flight(double x, double y, double z, double vx, double vy, double vz, double yaw)
    {
        double half = yaw * 0.5;
        return new FlightState(new Vec3d(x, y, z), new Vec3d(vx, vy, vz), new Quatd(0.0, 0.0, Math.Sin(half), Math.Cos(half)), default);
    }
}
