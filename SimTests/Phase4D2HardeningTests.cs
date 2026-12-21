using System;
using System.IO;
using SimCli;
using SimCore;
using SimCore.Contracts;
using Xunit;

namespace SimTests;

/// <summary>
/// World and exit-gate coverage for the Phase 4D-2 hardening pass: honest source
/// timestamps through cyclic datalink meshes, silent-tick IRST/LRF handling, radar-less
/// datalink participation, relay routing, and non-level FRD->ENU bearing conversion.
/// </summary>
public sealed class Phase4D2HardeningTests
{
    private static readonly Quatd East = FrameRotation.BodyToWorld(Math.PI * 0.5, 0.0, 0.0);
    private static readonly Quatd West = FrameRotation.BodyToWorld(-Math.PI * 0.5, 0.0, 0.0);
    private static readonly PlayerInput IdleInput = new() { ThrottleLin = 0.0 };

    private const double Dt = 0.01;

    private static void AssertCov9Spd(in CovMatrix9 p)
    {
        for (int k = 0; k < 81; k++)
        {
            Assert.True(double.IsFinite(p[k]), "CovMatrix9 entry must be finite.");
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

    private static double PositionTrace(in TrackSlot trk) =>
        trk.CvState.P[0] + trk.CvState.P[10] + trk.CvState.P[20];

    private static double MaxPositionTrace(SimWorld world, EntityHandle node)
    {
        TrackSlot[] buffer = new TrackSlot[16];
        int count = world.GetActiveRadarTracks(node, buffer);
        double max = 0.0;
        for (int i = 0; i < count; i++)
        {
            AssertCov9Spd(in buffer[i].CvState.P);
            max = Math.Max(max, PositionTrace(in buffer[i]));
        }

        return max;
    }

    private static Vec3d Normalize(Vec3d v)
    {
        double length = Math.Sqrt((v.X * v.X) + (v.Y * v.Y) + (v.Z * v.Z));
        return new Vec3d(v.X / length, v.Y / length, v.Z / length);
    }

    private static bool TryAdvanceToIrstFrame(
        ref SimWorld world,
        EntityHandle ship,
        int maxTicks,
        out int executedTick,
        out double executedTimeS,
        out IrstDiagnostics diagnostics)
    {
        executedTick = -1;
        executedTimeS = 0.0;
        diagnostics = default;
        for (int tick = 0; tick < maxTicks; tick++)
        {
            double simTimeS = world.Tick * Dt;
            SimWorld.AdvanceSteps(ref world, in IdleInput, 1, Dt);
            if (!world.TryGetIrstState(ship, out _, out diagnostics))
            {
                return false;
            }

            if (diagnostics.FrameExecuted)
            {
                executedTick = tick;
                executedTimeS = simTimeS;
                return true;
            }
        }

        return false;
    }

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

    private static (int Active, double MaxLastDetectionS, double MaxLastUpdateS) TrackTiming(SimWorld world, EntityHandle node)
    {
        TrackSlot[] buffer = new TrackSlot[16];
        int count = world.GetActiveRadarTracks(node, buffer);
        double maxDetection = double.NegativeInfinity;
        double maxUpdate = double.NegativeInfinity;
        for (int i = 0; i < count; i++)
        {
            maxDetection = Math.Max(maxDetection, buffer[i].LastDetectionTimeS);
            maxUpdate = Math.Max(maxUpdate, buffer[i].LastUpdateTimeS);
        }

        return (count, maxDetection, maxUpdate);
    }

    [Fact]
    public void ThreeNodeSilentCyclicMeshSuppressesRumorKeepsCovarianceAndExpiresTracks()
    {
        SimDefSet assets = Phase4D2CueingTrackerWorldTests.BuildFusionWorldAssets();
        SimWorld world = SimWorld.CreateMultiBody(Dt, 700UL, 16, 256, assets.ConfigSetHash);

        // Three radar-only nodes in a cyclic Link-16 mesh. A target crossing their line of
        // sight with closure produces real radar measurements while the radars are live.
        EntityHandle a = world.SpawnAirframe(assets, "target.simdef", "air.simdef", null,
            new FlightState(new Vec3d(-3_000, -3_000, 5_000), new Vec3d(150, 0, 0), East, default), faction: 1);
        EntityHandle b = world.SpawnAirframe(assets, "target.simdef", "air.simdef", null,
            new FlightState(new Vec3d(0, -3_000, 5_000), new Vec3d(150, 0, 0), East, default), faction: 1);
        EntityHandle c = world.SpawnAirframe(assets, "target.simdef", "air.simdef", null,
            new FlightState(new Vec3d(3_000, -3_000, 5_000), new Vec3d(150, 0, 0), East, default), faction: 1);
        _ = world.SpawnAirframe(assets, "target.simdef", "air.simdef", null,
            new FlightState(new Vec3d(12_000, -3_000, 5_000), new Vec3d(-150, 0, 0), West, default), faction: 2);

        DatalinkSpec link16 = DatalinkKernel.ForKind(DatalinkKind.Link16) with { CadenceS = 0.1, LatencyS = 0.05 };
        world.SetDatalink(a, link16);
        world.SetDatalink(b, link16);
        world.SetDatalink(c, link16);
        world.SetRadarCommand(a, new RadarCommand { PowerOn = true, Mode = RfRadarMode.Rws });
        world.SetRadarCommand(b, new RadarCommand { PowerOn = true, Mode = RfRadarMode.Rws });
        world.SetRadarCommand(c, new RadarCommand { PowerOn = true, Mode = RfRadarMode.Rws });

        // 2.0 s of live radar tracks and cyclic Link-16 fusion.
        for (int i = 0; i < 200; i++)
        {
            SimWorld.AdvanceSteps(ref world, in IdleInput, 1, Dt);
        }

        Assert.True(world.TryGetDatalinkState(a, out DatalinkState dsA));
        Assert.True(world.TryGetDatalinkState(b, out DatalinkState dsB));
        Assert.True(world.TryGetDatalinkState(c, out DatalinkState dsC));
        Assert.True(dsA.PacketsFused > 0 && dsB.PacketsFused > 0 && dsC.PacketsFused > 0,
            "All three nodes must fuse peer Link-16 tracks before the silence window.");
        Assert.True(dsA.PacketsSent > 0 && dsB.PacketsSent > 0 && dsC.PacketsSent > 0);

        (int activeBeforeA, _, _) = TrackTiming(world, a);
        (int activeBeforeB, _, _) = TrackTiming(world, b);
        (int activeBeforeC, _, _) = TrackTiming(world, c);
        Assert.True(activeBeforeA > 0 && activeBeforeB > 0 && activeBeforeC > 0);
        double traceBeforeA = MaxPositionTrace(world, a);
        double traceBeforeB = MaxPositionTrace(world, b);
        double traceBeforeC = MaxPositionTrace(world, c);
        Assert.True(traceBeforeA > 0.0 && traceBeforeB > 0.0 && traceBeforeC > 0.0);

        uint skippedBefore = dsA.PacketsSkippedRumor + dsB.PacketsSkippedRumor + dsC.PacketsSkippedRumor;
        double silenceTimeS = 2.0;
        world.SetRadarCommand(a, new RadarCommand { PowerOn = false, Mode = RfRadarMode.Rws });
        world.SetRadarCommand(b, new RadarCommand { PowerOn = false, Mode = RfRadarMode.Rws });
        world.SetRadarCommand(c, new RadarCommand { PowerOn = false, Mode = RfRadarMode.Rws });

        // 1.5 s of silence: no new radar measurements, so echoes carry old source ticks and
        // must be rejected by the contributor/tick rumor gate instead of double-counted.
        for (int i = 0; i < 150; i++)
        {
            SimWorld.AdvanceSteps(ref world, in IdleInput, 1, Dt);
        }

        world.TryGetDatalinkState(a, out dsA);
        world.TryGetDatalinkState(b, out dsB);
        world.TryGetDatalinkState(c, out dsC);
        uint skippedAfter = dsA.PacketsSkippedRumor + dsB.PacketsSkippedRumor + dsC.PacketsSkippedRumor;
        Assert.True(skippedAfter > skippedBefore, "Silent-radar cyclic echoes must increment PacketsSkippedRumor.");
        Assert.True(dsA.PacketsSkippedRumor + dsB.PacketsSkippedRumor + dsC.PacketsSkippedRumor > 0);

        (int activeMidA, double detMidA, double updMidA) = TrackTiming(world, a);
        (int activeMidB, double detMidB, double updMidB) = TrackTiming(world, b);
        (int activeMidC, double detMidC, double updMidC) = TrackTiming(world, c);
        Assert.True(activeMidA > 0 && activeMidB > 0 && activeMidC > 0, "Tracks should still be coasting 1.5 s into silence.");
        Assert.True(detMidA <= silenceTimeS + 1e-6 && detMidB <= silenceTimeS + 1e-6 && detMidC <= silenceTimeS + 1e-6,
            "Datalink-only fusion/adoption must not advance LastDetectionTimeS past the last radar measurement.");
        Assert.True(updMidA > detMidA + 1.0 && updMidB > detMidB + 1.0 && updMidC > detMidC + 1.0,
            "State time LastUpdateTimeS should advance while LastDetectionTimeS stays the source measurement time.");

        // A coasted packet carries state predicted to the send time, so its state timestamp
        // must be distinct from and newer than its frozen source measurement timestamp.
        DatalinkTrackPacket[] pending = new DatalinkTrackPacket[128];
        int pendingCount = world.GetDatalinkPackets(b, pending);
        bool sawCoastedPacket = false;
        for (int i = 0; i < pendingCount; i++)
        {
            DatalinkTrackPacket packet = pending[i];
            if (packet.SenderId == b.Index + 1u)
            {
                continue;
            }

            if (packet.TimestampS <= silenceTimeS + 1e-6 && packet.StateTimestampS > 2.0)
            {
                sawCoastedPacket = true;
                Assert.True(packet.StateTimestampS > packet.TimestampS + 0.5,
                    "Coasted packet state timestamp must describe the predicted send-time state, not the old source time.");
                Assert.True(packet.HasValidRange);
            }
        }

        Assert.True(sawCoastedPacket,
            "Pending cyclic packets must carry both the frozen source timestamp and the current state timestamp.");

        // StateTimestampS is an in-memory packet field (snapshots copy the packet ring), not a
        // positional serialized stream field; a capture/restore round trip must preserve it.
        SimSnapshot snapshot = SimWorld.CaptureSnapshot(in world);
        SimWorld restored = SimWorld.CreateMultiBody(Dt, 700UL, 16, 256, assets.ConfigSetHash);
        Assert.True(SimWorld.TryRestoreSnapshot(in snapshot, ref restored));
        DatalinkTrackPacket[] restoredPending = new DatalinkTrackPacket[128];
        int restoredCount = restored.GetDatalinkPackets(b, restoredPending);
        Assert.Equal(pendingCount, restoredCount);
        for (int i = 0; i < pendingCount; i++)
        {
            Assert.Equal(pending[i].StateTimestampS, restoredPending[i].StateTimestampS, 12);
        }

        double traceMidA = MaxPositionTrace(world, a);
        double traceMidB = MaxPositionTrace(world, b);
        double traceMidC = MaxPositionTrace(world, c);
        Assert.True(traceMidA > traceBeforeA * 0.95 && traceMidB > traceBeforeB * 0.95 && traceMidC > traceBeforeC * 0.95,
            "Covariance must not collapse while rumor echoes are suppressed.");
        Assert.True(traceMidA > traceBeforeA || traceMidB > traceBeforeB || traceMidC > traceBeforeC,
            "Coasting process noise should grow covariance while no fresh measurements arrive.");

        // Advance beyond the 6 s fighter stale cutoff: coasting senders still emit packets
        // stamped with the old measurement time, so receivers must discard them as stale and
        // inflate covariance with Q_man until the track expires at the drop threshold.
        for (int i = 0; i < 500; i++)
        {
            SimWorld.AdvanceSteps(ref world, in IdleInput, 1, Dt);
        }

        world.TryGetDatalinkState(a, out dsA);
        world.TryGetDatalinkState(b, out dsB);
        world.TryGetDatalinkState(c, out dsC);
        uint staleDropped = dsA.PacketsDroppedStale + dsB.PacketsDroppedStale + dsC.PacketsDroppedStale;
        Assert.True(staleDropped > 0,
            "Packets older than the 6 s fighter OOSM cutoff must be dropped as stale.");

        (int activeStaleA, double detStaleA, _) = TrackTiming(world, a);
        (int activeStaleB, double detStaleB, _) = TrackTiming(world, b);
        (int activeStaleC, double detStaleC, _) = TrackTiming(world, c);
        Assert.True(activeStaleA > 0 && activeStaleB > 0 && activeStaleC > 0, "Tracks must still exist just past the 6 s stale cutoff (drop threshold 9 s).");
        Assert.True(detStaleA <= silenceTimeS + 1e-6 && detStaleB <= silenceTimeS + 1e-6 && detStaleC <= silenceTimeS + 1e-6,
            "Source detection timestamps must stay frozen during the long silence.");
        Assert.True(detStaleA <= detMidA + 1e-6 && detStaleB <= detMidB + 1e-6 && detStaleC <= detMidC + 1e-6,
            "LastDetectionTimeS must not advance on pure coasting ticks.");
        Assert.True(MaxPositionTrace(world, a) > 0.0 && MaxPositionTrace(world, b) > 0.0 && MaxPositionTrace(world, c) > 0.0);

        // Run past the 9 s drop threshold: all three local tracks must coast to expiry.
        for (int i = 0; i < 450; i++)
        {
            SimWorld.AdvanceSteps(ref world, in IdleInput, 1, Dt);
        }

        Assert.Equal(0, TrackTiming(world, a).Active);
        Assert.Equal(0, TrackTiming(world, b).Active);
        Assert.Equal(0, TrackTiming(world, c).Active);
    }

    [Fact]
    public void ValidLrfPromotionWritesRadarTrackSlotAndSilentTicksDoNotReingestLastDetection()
    {
        SimDefSet assets = Phase4D2CueingTrackerWorldTests.BuildFusionWorldAssets();
        SimWorld world = SimWorld.CreateMultiBody(Dt, 711UL, 16, 128, assets.ConfigSetHash);
        EntityHandle ship = world.SpawnAirframe(assets, "fighter_lrf.simdef", "air.simdef", null,
            new FlightState(new Vec3d(-6_000, 0, 5_000), default, East, default), faction: 1);
        // An off-axis radar emitter gives the LRF ship's RWR an independent first bearing track.
        // The IRST track therefore gets a later bearing ID, while the new radar TrackSlot must
        // allocate ID 1 from the radar slot counter rather than copying the bearing track ID.
        EntityHandle emitter = world.SpawnAirframe(assets, "target.simdef", "air.simdef", null,
            new FlightState(new Vec3d(0, 9_000, 5_000), default, West, default), faction: 2);
        world.SetRadarCommand(emitter, new RadarCommand { PowerOn = true, Mode = RfRadarMode.Rws });

        // Keep the radar silent so any TrackSlot must come from the LRF promotion path.
        world.SetRadarCommand(ship, new RadarCommand { PowerOn = false, Mode = RfRadarMode.Rws });
        for (int i = 0; i < 20; i++)
        {
            SimWorld.AdvanceSteps(ref world, in IdleInput, 1, Dt);
        }

        _ = world.SpawnAirframe(assets, "target.simdef", "air.simdef", null,
            new FlightState(new Vec3d(6_000, 0, 5_000), default, West, default), faction: 2);
        world.SetIrstCommand(ship, new IrstCommand
        {
            Mode = IrstMode.Stt,
            FireLrf = true,
            CueDirectionWorld = new Vec3d(1, 0, 0),
        });

        Assert.True(TryAdvanceToIrstFrame(ref world, ship, 20, out _, out double frameTimeS, out IrstDiagnostics diag));
        Assert.True(diag.Detected, "LRF test target must be detected by the IRST.");
        Assert.True(diag.LrfFired, "LRF must fire on the executed STT frame.");
        Assert.False(diag.LrfFalseShortReturn, "A clean target LRF return must not be flagged as a false short return.");

        ReadOnlySpan<BearingTrack> bearingTracks = world.GetBearingTracks(ship);
        int promotedIndex = -1;
        for (int i = 0; i < bearingTracks.Length; i++)
        {
            if (bearingTracks[i].State != TrackLifecycleState.Dropped && bearingTracks[i].Promoted)
            {
                promotedIndex = i;
                break;
            }
        }

        Assert.True(promotedIndex >= 0, "Valid executed LRF return must promote the IRST bearing track.");
        BearingTrack promotedBearing = bearingTracks[promotedIndex];
        Assert.True(promotedBearing.HasValidRange);
        Assert.InRange(promotedBearing.RangeM, 11_900.0, 12_100.0);
        uint promotedBearingId = promotedBearing.TrackId;
        Assert.True(promotedBearingId > 1u,
            "The RWR track should consume bearing ID 1 so the LRF track has an independent ID.");

        TrackSlot[] slots = new TrackSlot[16];
        int slotCount = world.GetActiveRadarTracks(ship, slots);
        Assert.Equal(1, slotCount);
        Assert.Equal(TrackLifecycleState.Firm, slots[0].State);
        Assert.True(slots[0].HasValidRange);
        Assert.Equal(1u, slots[0].TrackId);
        Assert.NotEqual(promotedBearingId, slots[0].TrackId);
        Assert.Equal(frameTimeS, slots[0].LastDetectionTimeS, 9);
        Assert.Equal(frameTimeS, slots[0].LastUpdateTimeS, 9);
        AssertCov9Spd(in slots[0].CvState.P);
        AssertCov9Spd(in slots[0].CaState.P);

        // The next tick is a silent IRST frame (cadence not elapsed). The bearing track must
        // keep its state exactly, and no new detection may be synthesized from LastDetection.
        double silentTimeS = world.Tick * Dt;
        SimWorld.AdvanceSteps(ref world, in IdleInput, 1, Dt);
        Assert.True(world.TryGetIrstState(ship, out _, out IrstDiagnostics silentDiag));
        Assert.False(silentDiag.FrameExecuted, "Fixture cadence should make the tick after execution silent.");

        BearingTrack afterSilent = world.GetBearingTracks(ship)[promotedIndex];
        Assert.Equal(promotedBearing.UpdateCount, afterSilent.UpdateCount);
        Assert.Equal(promotedBearing.DeltaSPerpM, afterSilent.DeltaSPerpM, 12);
        Assert.Equal(promotedBearing.LastUpdateTimeS, afterSilent.LastUpdateTimeS, 12);
        Assert.Equal((double)promotedBearing.Covariance[0], (double)afterSilent.Covariance[0], 12);
        Assert.Equal(promotedBearing.RangeM, afterSilent.RangeM, 9);
        Assert.True(afterSilent.Promoted);

        Assert.Equal(1, world.GetActiveRadarTracks(ship, slots));
        Assert.Equal(frameTimeS, slots[0].LastDetectionTimeS, 9);
        Assert.Equal(silentTimeS, slots[0].LastUpdateTimeS, 9);
        AssertCov9Spd(in slots[0].CvState.P);
    }

    [Fact]
    public void LrfFalseShortReturnNeverPromotesOnExecutedOrFollowingSilentTick()
    {
        SimDefSet assets = Phase4D2CueingTrackerWorldTests.BuildFusionWorldAssets();
        SimWorld world = SimWorld.CreateMultiBody(Dt, 712UL, 16, 128, assets.ConfigSetHash);
        EntityHandle ship = world.SpawnAirframe(assets, "fighter_lrf.simdef", "air.simdef", null,
            new FlightState(new Vec3d(0, 0, 1_000), default, East, default), faction: 1);
        world.SetRadarCommand(ship, new RadarCommand { PowerOn = false, Mode = RfRadarMode.Rws });

        // A blind STT LRF shot into the flat terrain ~5.7 km ahead; there is no target, so the
        // LRF receives a false short terrain return. Cue elevation -10 deg is inside the IRST FOR.
        Vec3d cue = Normalize(new Vec3d(1, 0, -Math.Tan(10.0 * Math.PI / 180.0)));
        world.SetIrstCommand(ship, new IrstCommand
        {
            Mode = IrstMode.Stt,
            FireLrf = true,
            CueDirectionWorld = cue,
        });

        Assert.True(TryAdvanceToIrstFrame(ref world, ship, 20, out _, out double frameTimeS, out IrstDiagnostics diag));
        Assert.True(diag.LrfFired, "Blind LRF shot must fire.");
        Assert.True(diag.LrfFalseShortReturn, "Blind terrain return must be flagged as a false short return.");
        Assert.False(diag.Detected, "A blind LRF terrain return must not be reported as a target detection.");
        Assert.Equal(0, world.GetActiveRadarTracks(ship, new TrackSlot[16]));

        static int ActiveBearingCount(SimWorld w, EntityHandle h)
        {
            ReadOnlySpan<BearingTrack> tracks = w.GetBearingTracks(h);
            int count = 0;
            for (int i = 0; i < tracks.Length; i++)
            {
                if (tracks[i].State != TrackLifecycleState.Dropped)
                {
                    count++;
                }
            }

            return count;
        }

        Assert.Equal(0, ActiveBearingCount(world, ship));

        // Following tick: cadence is not elapsed (FrameExecuted == false) while IrstState
        // still carries the LRF false-short LastDetection. Nothing may be promoted.
        SimWorld.AdvanceSteps(ref world, in IdleInput, 1, Dt);
        Assert.True(world.TryGetIrstState(ship, out IrstState irstState, out IrstDiagnostics silentDiag));
        Assert.False(silentDiag.FrameExecuted);
        Assert.True((irstState.LastDetection.Mask & MeasurementMask.Range) != 0,
            "The stale LastDetection intentionally retains its LRF range; the feed gate must ignore it.");
        Assert.Equal(0, ActiveBearingCount(world, ship));
        Assert.Equal(0, world.GetActiveRadarTracks(ship, new TrackSlot[16]));
        _ = frameTimeS;
    }

    private static (SimWorld World, EntityHandle A, EntityHandle B, EntityHandle C) BuildLink16RelayWorld(
        SimDefSet assets,
        ulong seed,
        bool relayHasLineOfSight)
    {
        SimWorld world = SimWorld.CreateMultiBody(Dt, seed, 16, 256, assets.ConfigSetHash);
        const double altitudeM = 8_000.0;
        EntityHandle a = world.SpawnAirframe(assets, "target.simdef", "air.simdef", null,
            new FlightState(new Vec3d(0, 0, altitudeM), new Vec3d(120, 0, 0), East, default), faction: 1);
        EntityHandle c = world.SpawnAirframe(assets, "target.simdef", "air.simdef", null,
            new FlightState(new Vec3d(1_200_000, 0, altitudeM), new Vec3d(120, 0, 0), East, default), faction: 1);
        _ = world.SpawnAirframe(assets, "target.simdef", "air.simdef", null,
            new FlightState(new Vec3d(10_000, 0, altitudeM), new Vec3d(-120, 0, 0), West, default), faction: 2);
        _ = world.SpawnAirframe(assets, "target.simdef", "air.simdef", null,
            new FlightState(new Vec3d(1_210_000, 0, altitudeM), new Vec3d(-120, 0, 0), West, default), faction: 2);

        // The relay is intentionally radar-less: only its Link-16 radio and geometry matter.
        // With the relay at the midpoint it has LOS to both ends while A-C (1200 km apart at
        // 8 km altitude) is beyond the 4/3-Earth RF horizon (~737 km). Moving it 1,000 km off
        // axis puts it beyond the horizon from both ends as the negative control.
        double relayY = relayHasLineOfSight ? 0.0 : 1_000_000.0;
        EntityHandle b = world.SpawnAirframe(assets, "relay.simdef", "air.simdef", null,
            new FlightState(new Vec3d(600_000, relayY, altitudeM), default, East, default), faction: 1);

        DatalinkSpec link16 = DatalinkKernel.ForKind(DatalinkKind.Link16) with { CadenceS = 0.1, LatencyS = 0.05 };
        world.SetDatalink(a, link16);
        world.SetDatalink(b, link16);
        world.SetDatalink(c, link16);
        world.SetRadarCommand(a, new RadarCommand { PowerOn = true, Mode = RfRadarMode.Rws });
        world.SetRadarCommand(c, new RadarCommand { PowerOn = true, Mode = RfRadarMode.Rws });
        return (world, a, b, c);
    }

    [Fact]
    public void Link16TwoHopRelayCarriesTracksBetweenBeyondHorizonEndsAndFailsWithoutLiveRelay()
    {
        SimDefSet assets = Phase4D2CueingTrackerWorldTests.BuildFusionWorldAssets();

        (SimWorld relayWorld, EntityHandle a, EntityHandle b, EntityHandle c) = BuildLink16RelayWorld(assets, 721UL, relayHasLineOfSight: true);
        for (int i = 0; i < 200; i++)
        {
            SimWorld.AdvanceSteps(ref relayWorld, in IdleInput, 1, Dt);
        }

        Assert.True(relayWorld.TryGetDatalinkState(a, out DatalinkState dsA));
        Assert.True(relayWorld.TryGetDatalinkState(b, out DatalinkState dsB));
        Assert.True(relayWorld.TryGetDatalinkState(c, out DatalinkState dsC));
        Assert.True(dsA.PacketsSent > 0, "End node A must queue Link-16 packets through the live relay.");
        Assert.True(dsB.PacketsReceived > 0, "Live relay B must receive A's direct-hop packets.");
        Assert.True(dsC.PacketsReceived > 0, "End node C must receive A's packets via the 2-hop relay path.");
        Assert.True(dsC.PacketsFused > 0, "C must fuse the relayed remote track (adoption is sufficient).");
        Assert.True(dsA.PacketsFused > 0, "A must also receive C's relayed track.");
        Assert.Equal(0, relayWorld.GetRadarTrackCapacity(b));
        Assert.Equal(0, relayWorld.GetActiveRadarTracks(b, new TrackSlot[16]));

        // Negative control: no relay has LOS to both ends, and A-C have no direct path.
        (SimWorld noRelayWorld, EntityHandle na, EntityHandle nb, EntityHandle nc) = BuildLink16RelayWorld(assets, 722UL, relayHasLineOfSight: false);
        for (int i = 0; i < 200; i++)
        {
            SimWorld.AdvanceSteps(ref noRelayWorld, in IdleInput, 1, Dt);
        }

        Assert.True(noRelayWorld.TryGetDatalinkState(na, out DatalinkState ndsA));
        Assert.True(noRelayWorld.TryGetDatalinkState(nb, out DatalinkState ndsB));
        Assert.True(noRelayWorld.TryGetDatalinkState(nc, out DatalinkState ndsC));
        Assert.Equal(0U, ndsA.PacketsSent);
        Assert.Equal(0U, ndsB.PacketsReceived);
        Assert.Equal(0U, ndsC.PacketsReceived);
    }

    [Fact]
    public void RadarLessSingleShipIrstRwrWorldCreatesOnlyUnpromotedBearingTracks()
    {
        SimDefSet assets = Phase4D2CueingTrackerWorldTests.BuildFusionWorldAssets();
        SimWorld world = SimWorld.CreateMultiBody(Dt, 731UL, 16, 128, assets.ConfigSetHash);
        EntityHandle ship = world.SpawnAirframe(assets, "sensor_only.simdef", "air.simdef", null,
            new FlightState(new Vec3d(-3_000, 0, 5_000), default, East, default), faction: 1);
        EntityHandle emitter = world.SpawnAirframe(assets, "target.simdef", "air.simdef", null,
            new FlightState(new Vec3d(7_000, 0, 5_000), default, West, default), faction: 2);
        world.SetRadarCommand(emitter, new RadarCommand { PowerOn = true, Mode = RfRadarMode.Rws });
        world.SetIrstCommand(ship, new IrstCommand { Mode = IrstMode.Stt, CueDirectionWorld = new Vec3d(1, 0, 0) });

        for (int i = 0; i < 120; i++)
        {
            SimWorld.AdvanceSteps(ref world, in IdleInput, 1, Dt);
        }

        Assert.Equal(0, world.GetRadarTrackCapacity(ship));
        Assert.Equal(0, world.GetActiveRadarTracks(ship, new TrackSlot[16]));

        ReadOnlySpan<BearingTrack> tracks = world.GetBearingTracks(ship);
        int irstTracks = 0;
        int rwrTracks = 0;
        for (int i = 0; i < tracks.Length; i++)
        {
            BearingTrack trk = tracks[i];
            if (trk.State == TrackLifecycleState.Dropped)
            {
                continue;
            }

            Assert.False(trk.Promoted, "Single-ship passive tracks must remain unpromoted without an explicit range source.");
            Assert.False(trk.HasValidRange);
            Assert.Equal(0.0, trk.RangeM);
            Assert.Equal(0.0, trk.RangeSigmaM);
            if (trk.Domain == SensorDomain.Irst)
            {
                irstTracks++;
                Assert.Equal(MeasurementMask.Azimuth | MeasurementMask.Elevation, trk.MeasurementMask);
            }
            else if (trk.Domain == SensorDomain.Rwr)
            {
                rwrTracks++;
                Assert.True((trk.MeasurementMask & MeasurementMask.Azimuth) != 0);
                Assert.True((trk.MeasurementMask & MeasurementMask.Range) == 0);
            }
        }

        Assert.True(irstTracks > 0, "IRST-only ship must create an unpromoted IRST bearing track for the thermal target.");
        Assert.True(rwrTracks > 0, "RWR-only ship must create an unpromoted RWR bearing track for the X-band radar emitter.");
    }

    [Fact]
    public void RadarLessIrstFighterPromotesBearingTrackFromLink16Datalink()
    {
        SimDefSet assets = Phase4D2CueingTrackerWorldTests.BuildFusionWorldAssets();
        SimWorld world = SimWorld.CreateMultiBody(Dt, 732UL, 16, 128, assets.ConfigSetHash);
        EntityHandle receiver = world.SpawnAirframe(assets, "sensor_only.simdef", "air.simdef", null,
            new FlightState(new Vec3d(-6_000, 0, 5_000), default, East, default), faction: 1);
        EntityHandle sender = world.SpawnAirframe(assets, "target.simdef", "air.simdef", null,
            new FlightState(new Vec3d(0, 6_000, 5_000), default, East, default), faction: 1);
        EntityHandle listener = world.SpawnAirframe(assets, "relay.simdef", "air.simdef", null,
            new FlightState(new Vec3d(-3_000, 9_000, 5_000), default, East, default), faction: 1);
        _ = world.SpawnAirframe(assets, "target.simdef", "air.simdef", null,
            new FlightState(new Vec3d(6_000, 0, 5_000), new Vec3d(-150, 0, 0), West, default), faction: 2);

        DatalinkSpec link16 = DatalinkKernel.ForKind(DatalinkKind.Link16) with { CadenceS = 0.1, LatencyS = 0.05 };
        world.SetDatalink(sender, link16);
        world.SetDatalink(receiver, link16);
        world.SetDatalink(listener, link16);
        world.SetRadarCommand(sender, new RadarCommand { PowerOn = true, Mode = RfRadarMode.Rws });
        world.SetIrstCommand(receiver, new IrstCommand { Mode = IrstMode.Stt, CueDirectionWorld = new Vec3d(1, 0, 0) });

        for (int i = 0; i < 220; i++)
        {
            SimWorld.AdvanceSteps(ref world, in IdleInput, 1, Dt);
        }

        Assert.True(world.TryGetDatalinkState(sender, out DatalinkState senderState));
        Assert.True(senderState.PacketsSent > 0, "Radar-equipped sender must emit Link-16 3D packets.");
        Assert.True(world.TryGetDatalinkState(receiver, out DatalinkState receiverState));
        Assert.True(receiverState.PacketsReceived > 0, "Radar-less Link-16 receiver must receive the sender's packets.");
        Assert.True(world.TryGetDatalinkState(listener, out DatalinkState listenerState));
        Assert.Equal(0, world.GetRadarTrackCapacity(receiver));
        Assert.Equal(0, world.GetActiveRadarTracks(receiver, new TrackSlot[16]));
        Assert.True(receiverState.PacketsSent > 0,
            "A radar-less platform must originate packets once its bearing track has a promoted range.");
        Assert.True(listenerState.PacketsReceived > 0,
            "A radar-less listener must receive packets originated by the promoted bearing track of a radar-less sender.");
        Assert.Equal(0U, receiverState.PacketsFused);
        Assert.Equal(0U, listenerState.PacketsFused);

        DatalinkTrackPacket[] pending = new DatalinkTrackPacket[128];
        int pendingCount = world.GetDatalinkPackets(listener, pending);
        bool sawRadarLessOrigin = false;
        for (int i = 0; i < pendingCount; i++)
        {
            DatalinkTrackPacket packet = pending[i];
            if (packet.SenderId != receiver.Index + 1u)
            {
                continue;
            }

            sawRadarLessOrigin = true;
            Assert.True(packet.HasValidRange);
            Assert.Equal(DatalinkKind.Link16, packet.Kind);
            Assert.True(packet.StateTimestampS > 0.0);
            Assert.Equal(packet.TimestampS, packet.StateTimestampS, 9);
            ulong senderBit = 1UL << (int)receiver.Index;
            Assert.True((packet.ContributorMask & senderBit) != 0UL,
                "Radar-less originated packet must carry the sender's own contributor bit.");
        }

        Assert.True(sawRadarLessOrigin,
            "Pending packets queued by the radar-less sender must carry its promoted 3D bearing-track state.");

        ReadOnlySpan<BearingTrack> tracks = world.GetBearingTracks(receiver);
        bool sawPromoted = false;
        for (int i = 0; i < tracks.Length; i++)
        {
            BearingTrack trk = tracks[i];
            if (trk.State == TrackLifecycleState.Dropped || trk.Domain != SensorDomain.Irst)
            {
                continue;
            }

            if (trk.Promoted)
            {
                sawPromoted = true;
                Assert.True(trk.HasValidRange);
                Assert.Equal(TrackConfidence.Nominal, trk.Confidence);
                Assert.InRange(trk.RangeM, 11_000.0, 13_200.0);
                Assert.True(trk.RangeSigmaM > 0.0 && double.IsFinite(trk.RangeSigmaM));
                Assert.True(trk.Covariance[0] > 0.0 && double.IsFinite(trk.Covariance[0]));
            }
        }

        Assert.True(sawPromoted, "Radar-less IRST fighter must promote its bearing track from the angularly gated 3D Link-16 track.");
    }

    [Fact]
    public void ColdWarGciLink4HubReachesRadarlessFightersButPeerFightersAreBlocked()
    {
        SimDefSet assets = Phase4D2CueingTrackerWorldTests.BuildFusionWorldAssets();
        DatalinkSpec hubSpec = DatalinkKernel.ForKind(DatalinkKind.ColdWarGciLink4, DatalinkNodeRole.AwacsGci) with
        {
            CadenceS = 0.2,
            LatencyS = 0.1,
        };
        DatalinkSpec fighterSpec = DatalinkKernel.ForKind(DatalinkKind.ColdWarGciLink4, DatalinkNodeRole.Fighter);

        // Hub-and-spoke: an AWACS/GCI radar tracks a target and sends SA to two radar-less
        // fighters. Receivers may consume the SA packets but never fuse 3D tracks.
        SimWorld hubWorld = SimWorld.CreateMultiBody(Dt, 741UL, 16, 128, assets.ConfigSetHash);
        EntityHandle hub = hubWorld.SpawnAirframe(assets, "fighter.simdef", "air.simdef", null,
            new FlightState(new Vec3d(0, 0, 5_000), default, East, default), faction: 1);
        EntityHandle wingA = hubWorld.SpawnAirframe(assets, "relay.simdef", "air.simdef", null,
            new FlightState(new Vec3d(-3_000, 3_000, 5_000), default, East, default), faction: 1);
        EntityHandle wingB = hubWorld.SpawnAirframe(assets, "relay.simdef", "air.simdef", null,
            new FlightState(new Vec3d(-3_000, -3_000, 5_000), default, East, default), faction: 1);
        _ = hubWorld.SpawnAirframe(assets, "target.simdef", "air.simdef", null,
            new FlightState(new Vec3d(12_000, 0, 5_000), new Vec3d(-150, 0, 0), West, default), faction: 2);
        hubWorld.SetDatalink(hub, hubSpec);
        hubWorld.SetDatalink(wingA, fighterSpec);
        hubWorld.SetDatalink(wingB, fighterSpec);
        hubWorld.SetRadarCommand(hub, new RadarCommand { PowerOn = true, Mode = RfRadarMode.Rws });

        for (int i = 0; i < 250; i++)
        {
            SimWorld.AdvanceSteps(ref hubWorld, in IdleInput, 1, Dt);
        }

        Assert.True(hubWorld.TryGetDatalinkState(hub, out DatalinkState hubState));
        Assert.True(hubState.PacketsSent > 0, "Cold War GCI hub must queue SA packets to fighter receivers.");
        Assert.True(hubWorld.TryGetDatalinkState(wingA, out DatalinkState wingAState));
        Assert.True(hubWorld.TryGetDatalinkState(wingB, out DatalinkState wingBState));
        Assert.True(wingAState.PacketsReceived > 0, "Radar-less wingman A must receive Cold War Link-4A SA packets.");
        Assert.True(wingBState.PacketsReceived > 0, "Radar-less wingman B must receive Cold War Link-4A SA packets.");
        Assert.Equal(0U, wingAState.PacketsFused);
        Assert.Equal(0U, wingBState.PacketsFused);
        Assert.Equal(0, hubWorld.GetRadarTrackCapacity(wingA));
        Assert.Equal(0, hubWorld.GetRadarTrackCapacity(wingB));

        // Peer-to-peer control: two Cold War fighters with their own radar tracks and links
        // must not exchange packets with each other (no fighter-originated exchange).
        SimWorld peerWorld = SimWorld.CreateMultiBody(Dt, 742UL, 16, 128, assets.ConfigSetHash);
        EntityHandle peerA = peerWorld.SpawnAirframe(assets, "fighter.simdef", "air.simdef", null,
            new FlightState(new Vec3d(-3_000, 6_000, 5_000), default, East, default), faction: 1);
        EntityHandle peerB = peerWorld.SpawnAirframe(assets, "fighter.simdef", "air.simdef", null,
            new FlightState(new Vec3d(3_000, -6_000, 5_000), default, East, default), faction: 1);
        _ = peerWorld.SpawnAirframe(assets, "target.simdef", "air.simdef", null,
            new FlightState(new Vec3d(9_000, 6_000, 5_000), new Vec3d(-150, 0, 0), West, default), faction: 2);
        _ = peerWorld.SpawnAirframe(assets, "target.simdef", "air.simdef", null,
            new FlightState(new Vec3d(15_000, -6_000, 5_000), new Vec3d(-150, 0, 0), West, default), faction: 2);
        peerWorld.SetDatalink(peerA, fighterSpec);
        peerWorld.SetDatalink(peerB, fighterSpec);
        peerWorld.SetRadarCommand(peerA, new RadarCommand { PowerOn = true, Mode = RfRadarMode.Rws });
        peerWorld.SetRadarCommand(peerB, new RadarCommand { PowerOn = true, Mode = RfRadarMode.Rws });

        for (int i = 0; i < 200; i++)
        {
            SimWorld.AdvanceSteps(ref peerWorld, in IdleInput, 1, Dt);
        }

        Assert.True(peerWorld.TryGetDatalinkState(peerA, out DatalinkState peerAState));
        Assert.True(peerWorld.TryGetDatalinkState(peerB, out DatalinkState peerBState));
        Assert.Equal(0U, peerAState.PacketsSent);
        Assert.Equal(0U, peerBState.PacketsSent);
        Assert.Equal(0U, peerAState.PacketsReceived);
        Assert.Equal(0U, peerBState.PacketsReceived);
    }

    [Fact]
    public void NonLevelPitchedBankedIrstConvertsFrdToEnuAndCuesWorldBearing()
    {
        SimDefSet assets = Phase4D2CueingTrackerWorldTests.BuildFusionWorldAssets();
        SimWorld world = SimWorld.CreateMultiBody(Dt, 751UL, 16, 128, assets.ConfigSetHash);
        Vec3d basePos = new(-3_000, -2_000, 5_000);
        Quatd attitude = FrameRotation.BodyToWorld(yaw: 0.70, pitch: 0.35, roll: -0.30);
        EntityHandle ship = world.SpawnAirframe(assets, "sensor_only.simdef", "air.simdef", null,
            new FlightState(basePos, default, attitude, default), faction: 1);

        // Target placed in body FRD coordinates forward/right/up (up is -Z in FRD), so it has
        // non-zero elevation and the pitched/banked sensor sees it through a rotated LOS.
        Vec3d bodyTarget = new(15_000, 3_000, -8_000);
        Vec3d worldOffset = FrameRotation.Rotate(attitude, bodyTarget);
        Vec3d targetPos = new(basePos.X + worldOffset.X, basePos.Y + worldOffset.Y, basePos.Z + worldOffset.Z);
        _ = world.SpawnAirframe(assets, "target.simdef", "air.simdef", null,
            new FlightState(targetPos, default, East, default), faction: 2);

        Vec3d cueWorld = Normalize(worldOffset);
        world.SetIrstCommand(ship, new IrstCommand
        {
            Mode = IrstMode.Stt,
            CueDirectionWorld = cueWorld,
        });

        Assert.True(TryAdvanceToIrstFrame(ref world, ship, 20, out _, out double frameTimeS, out IrstDiagnostics diag));
        Assert.True(diag.Detected, "Non-level IRST must detect the raised target within its body FOR.");
        Assert.True(world.TryGetIrstState(ship, out IrstState irstState, out _));
        Assert.Equal(MeasurementMask.Azimuth | MeasurementMask.Elevation, irstState.LastDetection.Mask);

        Assert.True(world.TryGetAirframeState(ship, out FlightState shipState, out _));
        Vec3d relWorld = new(targetPos.X - shipState.PositionM.X, targetPos.Y - shipState.PositionM.Y, targetPos.Z - shipState.PositionM.Z);
        double expectedWorldAz = Math.Atan2(relWorld.Y, relWorld.X);
        double expectedWorldEl = Math.Atan2(relWorld.Z, Math.Sqrt((relWorld.X * relWorld.X) + (relWorld.Y * relWorld.Y)));

        ReadOnlySpan<BearingTrack> tracks = world.GetBearingTracks(ship);
        BearingTrack? found = null;
        for (int i = 0; i < tracks.Length; i++)
        {
            if (tracks[i].State != TrackLifecycleState.Dropped && tracks[i].Domain == SensorDomain.Irst)
            {
                found = tracks[i];
                break;
            }
        }

        Assert.True(found.HasValue, "Non-level pitched/banked IRST must create a world-ENU bearing track.");
        BearingTrack bearing = found.Value;
        Assert.False(bearing.Promoted);
        Assert.InRange(Math.Abs(TriangulationKernel.WrapAngle(bearing.PsiRad - expectedWorldAz)), 0.0, 0.02);
        Assert.InRange(Math.Abs(bearing.ThetaRad - expectedWorldEl), 0.0, 0.02);

        // The body-frame detection angles and world-ENU bearing must differ materially because
        // of the pitch/bank/yaw; a naive FRD passthrough would fail the comparisons above.
        double bodyAz = irstState.LastDetection.AzRad;
        double bodyEl = irstState.LastDetection.ElRad;
        Assert.True(Math.Abs(TriangulationKernel.WrapAngle(bearing.PsiRad - bodyAz)) > 0.05,
            "World bearing must not equal the body-frame azimuth on a yawed/pitched/banked platform.");
        Assert.True(Math.Abs(bearing.ThetaRad - bodyEl) > 0.05,
            "World elevation must not equal the body-frame elevation on a rolled/pitched platform.");

        // CrossDomainCueing consumes the same unpromoted bearing state and points a narrow
        // world-space cue back at the target's true world bearing.
        DwellRequest[] cues = new DwellRequest[8];
        ApertureConfig aperture = MakeMsaAperture();
        int cueCount = world.BuildCuedDwellRequests(
            (int)ship.Index,
            shipState.PositionM,
            shipState.BodyToWorld,
            frameTimeS,
            in aperture,
            cues);
        Assert.True(cueCount > 0, "Unpromoted bearing track must generate a cross-domain cue.");
        bool matchedCue = false;
        for (int i = 0; i < cueCount; i++)
        {
            Vec3d cueRel = new(
                cues[i].TargetPosM.X - shipState.PositionM.X,
                cues[i].TargetPosM.Y - shipState.PositionM.Y,
                cues[i].TargetPosM.Z - shipState.PositionM.Z);
            double cueRange = Math.Sqrt((cueRel.X * cueRel.X) + (cueRel.Y * cueRel.Y) + (cueRel.Z * cueRel.Z));
            if (!(cueRange > 1.0))
            {
                continue;
            }

            double cueAz = Math.Atan2(cueRel.Y, cueRel.X);
            double cueEl = Math.Atan2(cueRel.Z, Math.Sqrt((cueRel.X * cueRel.X) + (cueRel.Y * cueRel.Y)));
            if (Math.Abs(TriangulationKernel.WrapAngle(cueAz - expectedWorldAz)) < 0.02 &&
                Math.Abs(cueEl - expectedWorldEl) < 0.02)
            {
                matchedCue = true;
                Assert.Equal(CrossDomainCueing.DefaultMinInstrumentedRangeM, cues[i].MinRangeM);
                Assert.Equal(CrossDomainCueing.DefaultMaxInstrumentedRangeM, cues[i].MaxRangeM);
                break;
            }
        }

        Assert.True(matchedCue, "CrossDomainCueing dwell request must aim along the FRD->ENU world bearing.");
    }

    [Fact]
    public void OosmPropagatesFromStateTimestampWhileStalenessAgesFromSourceTimestamp()
    {
        CovMatrix9 covariance = default;
        for (int axis = 0; axis < 3; axis++)
        {
            covariance[(axis * 9) + axis] = 100.0;
            covariance[((3 + axis) * 9) + 3 + axis] = 25.0;
            covariance[((6 + axis) * 9) + 6 + axis] = 4.0;
        }

        // State is at t=2.0 s (send time), while the source measurement is at t=0.0 s.
        // Receiving at t=2.5 s must propagate only 0.5 s from the state time, not 2.5 s from
        // the source timestamp. Staleness still ages from the source timestamp.
        DatalinkTrackPacket coasted = new()
        {
            PacketId = 1,
            SenderId = 1,
            Kind = DatalinkKind.Link16,
            SenderRole = DatalinkNodeRole.Fighter,
            TimestampTick = 0,
            TimestampS = 0.0,
            StateTimestampS = 2.0,
            DeliveryTick = 250,
            PositionM = default,
            VelocityMps = new Vec3d(100.0, 0.0, 0.0),
            AccelerationMps2 = default,
            Covariance = covariance,
            ContributorMask = 1UL,
            LastFusedTick = 0,
            HasAcceleration = false,
            HasValidRange = true,
            Confidence = TrackConfidence.Nominal,
            TrackId = 1,
            QuantizationM = 0.0,
        };

        Assert.True(OosmPropagator.TryForwardPropagate(in coasted, 2.5, 250, out Track3D propagated));
        Assert.Equal(50.0, propagated.PositionM.X, 6);
        Assert.Equal(100.0, propagated.VelocityMps.X, 6);
        Assert.True(propagated.HasAcceleration);

        // Source timestamp is 0: at current time 6.5 s the measurement is older than the 6 s
        // fighter cutoff even though its state timestamp is only 2.0 s old.
        Assert.False(OosmPropagator.TryForwardPropagate(in coasted, 6.5, 650, out _));

        // Legacy/kernel packets with StateTimestampS == 0 continue to propagate from TimestampS.
        DatalinkTrackPacket legacy = coasted with
        {
            TimestampTick = 200,
            TimestampS = 2.0,
            StateTimestampS = 0.0,
        };
        Assert.True(OosmPropagator.TryForwardPropagate(in legacy, 2.5, 250, out Track3D legacyPropagated));
        Assert.Equal(50.0, legacyPropagated.PositionM.X, 6);

        // A state timestamp older than the source measurement is inconsistent and rejected.
        DatalinkTrackPacket invalid = coasted with
        {
            TimestampS = 1.0,
            StateTimestampS = 0.5,
        };
        Assert.False(OosmPropagator.TryForwardPropagate(in invalid, 2.0, 200, out _));
        DatalinkTrackPacket nanState = coasted with { StateTimestampS = double.NaN };
        DatalinkTrackPacket negativeState = coasted with { StateTimestampS = -1.0 };
        Assert.False(OosmPropagator.TryForwardPropagate(in nanState, 2.5, 250, out _));
        Assert.False(OosmPropagator.TryForwardPropagate(in negativeState, 2.5, 250, out _));
        DatalinkTrackPacket legacyNanSource = legacy with { TimestampS = double.NaN, StateTimestampS = 0.0 };
        DatalinkTrackPacket legacyNegativeSource = legacy with { TimestampS = -1.0, StateTimestampS = 0.0 };
        Assert.False(OosmPropagator.TryForwardPropagate(in legacyNanSource, 2.5, 250, out _));
        Assert.False(OosmPropagator.TryForwardPropagate(in legacyNegativeSource, 2.5, 250, out _));
    }
}
