using System;
using System.Collections.Generic;
using System.Globalization;
using System.IO;
using SimCli;
using SimCore;
using SimCore.Contracts;
using Xunit;

namespace SimTests;

/// <summary>
/// World-level Slice 3F-1 tests: deterministic chaff dispenser + ChaffDeployed events, chaff cloud scratch,
/// single-owner in-cell absorption vs resolved false tracks, two-way path extinction, snapshot/hash parity,
/// zero-allocation warmed ticks and SIM_INVARIANTS coverage of the new scratch state.
/// </summary>
public sealed class ChaffWorldTests
{
    private const double Dt = 1.0 / 120.0;

    private static readonly Vec3d ShooterInitPos = new(0, 0, 5000);
    private static readonly Vec3d ShooterInitVel = new(200, 0, 0);
    private static readonly Vec3d TargetInitVel = new(-150, 0, 0);
    private static readonly Quatd TargetFacingShooter = new(0, 0, 1, 0);

    [Fact]
    public void DispenseChaffEmitsCausalEventsBuildsCorridorAndKeepsReplayAndZeroAllocGates()
    {
        SimDefSet assets = LoadWorldAssets(coherent: true);
        SimWorld worldA = SimWorld.CreateMultiBody(Dt, 33UL, 16, 512, assets.ConfigSetHash);
        SimWorld worldB = SimWorld.CreateMultiBody(Dt, 33UL, 16, 512, assets.ConfigSetHash);
        EntityHandle shooterA = worldA.SpawnAirframe(assets, "shooter.simdef", "air.simdef", null, ShooterInit(), faction: 1);
        EntityHandle targetA = worldA.SpawnAirframe(assets, "target.simdef", "air.simdef", null, TargetInit(), faction: 2);
        EntityHandle shooterB = worldB.SpawnAirframe(assets, "shooter.simdef", "air.simdef", null, ShooterInit(), faction: 1);
        EntityHandle targetB = worldB.SpawnAirframe(assets, "target.simdef", "air.simdef", null, TargetInit(), faction: 2);
        worldA.SetRadarCommand(shooterA, new RadarCommand { PowerOn = true, Mode = RfRadarMode.Stt });
        worldB.SetRadarCommand(shooterB, new RadarCommand { PowerOn = true, Mode = RfRadarMode.Stt });
        SimWorld.AdvanceSteps(ref worldA, default, 5, Dt);
        SimWorld.AdvanceSteps(ref worldB, default, 5, Dt);
        Assert.Equal(5UL, worldA.Tick);
        Span<byte> hashBefore = stackalloc byte[32];
        Span<byte> hashA = stackalloc byte[32];
        Span<byte> hashB = stackalloc byte[32];
        SimWorld.ComputeStateHash(in worldA, hashBefore);

        Assert.True(worldA.TryGetAirframeState(targetA, out FlightState parent, out _));
        // Body-frame ejection: the target nose faces roughly -X (about 180 deg about Z), so body (4, 0, -3) maps to
        // roughly world (-4, 0, -3); use the live quaternion for the exact expected vector.
        var ejectionBody = new Vec3d(4.0, 0.0, -3.0);
        Vec3d ejectionWorld = FrameRotation.Rotate(parent.BodyToWorld, ejectionBody);
        Assert.InRange(ejectionWorld.X, -4.1, -3.9); // body +X points toward the shooter (-X world)
        Assert.InRange(ejectionWorld.Z, -3.05, -2.95);
        Assert.True(Math.Abs(ejectionWorld.Y) < 0.1, "The ejection must rotate with the target body frame.");

        int spawned = worldA.DispenseChaff(assets, "chaff.simdef", "air.simdef", targetA, out EntityHandle firstCloud, cloudCount: 4, releaseSpanS: 0.4, ejectionVelocityBodyMps: ejectionBody);
        int spawnedB = worldB.DispenseChaff(assets, "chaff.simdef", "air.simdef", targetB, out EntityHandle firstCloudB, cloudCount: 4, releaseSpanS: 0.4, ejectionVelocityBodyMps: ejectionBody);
        Assert.Equal(4, spawned);
        Assert.Equal(4, spawnedB);
        Assert.NotEqual(default, firstCloud);
        Assert.NotEqual(default, firstCloudB);
        Assert.Equal(5UL, worldA.Tick); // dispenser itself does not advance time

        // Both identical worlds hashed identically after dispense; the event ring changed the hash.
        SimWorld.ComputeStateHash(in worldA, hashA);
        SimWorld.ComputeStateHash(in worldB, hashB);
        Assert.Equal(hashA.ToArray(), hashB.ToArray());
        Assert.NotEqual(hashBefore.ToArray(), hashA.ToArray());

        // Causal events: one ChaffDeployed per cloud, stamped at the command tick, parent as Subject, cloud as Target.
        CausalEvent[] events = new CausalEvent[32];
        CausalEvent[] eventsB = new CausalEvent[32];
        int eventCount = worldA.Events.Drain(events);
        Assert.Equal(4, eventCount);
        Assert.Equal(4, worldB.Events.Drain(eventsB));
        Assert.Equal(0UL, worldA.Events.DroppedEventCount);
        Assert.Equal(firstCloud, events[0].Target);
        EntityHandle[] expectedClouds = new EntityHandle[4];
        for (int i = 0; i < 4; i++)
        {
            CausalEvent evt = events[i];
            Assert.Equal(EventCode.ChaffDeployed, evt.Code);
            Assert.Equal(ReasonCode.None, evt.Reason);
            Assert.Equal(5UL, evt.Tick);
            Assert.Equal(targetA, evt.Subject);
            Assert.True(worldA.TryGetBallisticState(evt.Target, out BallisticState cloud), $"Cloud {i} must be a live ballistic entity.");
            expectedClouds[i] = evt.Target;
            double fraction = i / 3.0;
            double trailS = fraction * 0.4;
            Assert.Equal(parent.PositionM.X - (parent.VelocityMps.X * trailS), cloud.PositionM.X, 9);
            Assert.Equal(parent.PositionM.Y - (parent.VelocityMps.Y * trailS), cloud.PositionM.Y, 9);
            Assert.Equal(parent.PositionM.Z - (parent.VelocityMps.Z * trailS), cloud.PositionM.Z, 9);
            Assert.Equal(parent.VelocityMps.X + ejectionWorld.X, cloud.VelocityMps.X, 9);
            Assert.Equal(parent.VelocityMps.Y + ejectionWorld.Y, cloud.VelocityMps.Y, 9);
            Assert.Equal(parent.VelocityMps.Z + ejectionWorld.Z, cloud.VelocityMps.Z, 9);
            Assert.Equal(0.0, cloud.FlightTimeS);
            Assert.True(cloud.Active);
            Assert.Equal(0.2, cloud.Intensity, 9); // release intensity = PeakIntensity * (0.2 + 0.8 * 0)
        }

        Assert.Equal(4, new HashSet<EntityHandle>(expectedClouds).Count);

        // Drain from B too so both hashed worlds remain identical before snapshot/scratch checks.
        worldB.Events.Drain(eventsB);
        SimWorld.ComputeStateHash(in worldA, hashA);
        SimWorld.ComputeStateHash(in worldB, hashB);
        Assert.Equal(hashA.ToArray(), hashB.ToArray());

        // Snapshot / scratch clone / resume parity with four dispensed clouds in flight.
        SimSnapshot snapshot = SimWorld.CaptureSnapshot(in worldA);
        SimWorld scratch = SimWorld.CreateMultiBody(Dt, 0UL, 16, 512, assets.ConfigSetHash);
        SimWorld.CloneForScratch(in worldA, ref scratch);
        SimWorld.AdvanceSteps(ref worldA, default, 24, Dt);
        SimWorld.AdvanceSteps(ref scratch, default, 24, Dt);
        Span<byte> hashAfter24 = stackalloc byte[32];
        Span<byte> hashScratch = stackalloc byte[32];
        SimWorld.ComputeStateHash(in worldA, hashAfter24);
        SimWorld.ComputeStateHash(in scratch, hashScratch);
        Assert.Equal(hashAfter24.ToArray(), hashScratch.ToArray());

        Assert.True(SimWorld.TryRestoreSnapshot(in snapshot, ref scratch));
        SimWorld.AdvanceSteps(ref scratch, default, 24, Dt);
        SimWorld.ComputeStateHash(in scratch, hashScratch);
        Assert.Equal(hashAfter24.ToArray(), hashScratch.ToArray());
        SimWorld.AdvanceSteps(ref worldA, default, 40, Dt);
        SimWorld.AdvanceSteps(ref scratch, default, 40, Dt);
        SimWorld.ComputeStateHash(in worldA, hashA);
        SimWorld.ComputeStateHash(in scratch, hashScratch);
        Assert.Equal(hashA.ToArray(), hashScratch.ToArray());
        Assert.Equal(0UL, worldA.Events.DroppedEventCount);

        // Warm a fresh obscuring burst right in front of the target (in-cell same-cell masking plus path extinction),
        // then measure warmed ticks: zero managed allocations and zero Gen-0 collections.
        int extra = worldA.DispenseChaff(assets, "screen.simdef", "air.simdef", targetA, out _, cloudCount: 8, releaseSpanS: 0.16);
        Assert.Equal(8, extra);
        SimWorld.AdvanceSteps(ref worldA, default, 12, Dt);
        int gen0Before = GC.CollectionCount(0);
        long allocBefore = GC.GetAllocatedBytesForCurrentThread();
        SimWorld.AdvanceSteps(ref worldA, default, 24, Dt);
        long allocAfter = GC.GetAllocatedBytesForCurrentThread();
        int gen0After = GC.CollectionCount(0);
        Assert.Equal(0L, allocAfter - allocBefore);
        Assert.Equal(gen0Before, gen0After);
    }

    [Fact]
    public void DispenseChaffValidatesEverythingBeforeMutatingSoFailuresLeaveHashAndRngIntact()
    {
        SimDefSet assets = LoadWorldAssets(coherent: true);
        SimWorld world = SimWorld.CreateMultiBody(Dt, 44UL, 16, 64, assets.ConfigSetHash);
        EntityHandle shooter = world.SpawnAirframe(assets, "shooter.simdef", "air.simdef", null, ShooterInit(), faction: 1);
        EntityHandle target = world.SpawnAirframe(assets, "target.simdef", "air.simdef", null, TargetInit(), faction: 2);
        world.SetRadarCommand(shooter, new RadarCommand { PowerOn = true, Mode = RfRadarMode.Stt });
        SimWorld.AdvanceSteps(ref world, default, 3, Dt);
        Span<byte> hashBefore = stackalloc byte[32];
        Span<byte> hashAfter = stackalloc byte[32];
        SimWorld.ComputeStateHash(in world, hashBefore);
        ulong rngBefore = world.GetRng1HashForTest();
        int occupiedBefore = CountOccupied(world);
        ulong tickBefore = world.Tick;

        // Invalid parent handle (default and fabricated), missing keys, wrong asset kind.
        Assert.Throws<ArgumentException>(() => world.DispenseChaff(assets, "chaff.simdef", "air.simdef", default, out _));
        Assert.Throws<ArgumentException>(() => world.DispenseChaff(assets, "chaff.simdef", "air.simdef", EntityHandle.Create(15, 1), out _));
        Assert.Throws<ArgumentException>(() => world.DispenseChaff(assets, "missing.simdef", "air.simdef", target, out _));
        Assert.Throws<ArgumentException>(() => world.DispenseChaff(assets, "chaff.simdef", "missing.simdef", target, out _));
        Assert.Throws<ArgumentException>(() => world.DispenseChaff(assets, "flare.simdef", "air.simdef", target, out _));
        Assert.Throws<ArgumentException>(() => world.DispenseChaff(assets, "", "air.simdef", target, out _));

        // Invalid burst arguments.
        Assert.Throws<ArgumentOutOfRangeException>(() => world.DispenseChaff(assets, "chaff.simdef", "air.simdef", target, out _, cloudCount: 0));
        Assert.Throws<ArgumentOutOfRangeException>(() => world.DispenseChaff(assets, "chaff.simdef", "air.simdef", target, out _, cloudCount: -2));
        Assert.Throws<ArgumentOutOfRangeException>(() => world.DispenseChaff(assets, "chaff.simdef", "air.simdef", target, out _, cloudCount: 17));
        Assert.Throws<ArgumentOutOfRangeException>(() => world.DispenseChaff(assets, "chaff.simdef", "air.simdef", target, out _, releaseSpanS: -0.01));
        Assert.Throws<ArgumentOutOfRangeException>(() => world.DispenseChaff(assets, "chaff.simdef", "air.simdef", target, out _, releaseSpanS: double.NaN));
        Assert.Throws<ArgumentOutOfRangeException>(() => world.DispenseChaff(assets, "chaff.simdef", "air.simdef", target, out _, ejectionVelocityBodyMps: new Vec3d(0.0, double.NaN, 0.0)));
        Assert.Throws<ArgumentOutOfRangeException>(() => world.DispenseChaff(assets, "chaff.simdef", "air.simdef", target, out _, ejectionVelocityBodyMps: new Vec3d(0.0, 0.0, double.PositiveInfinity)));

        // Extreme but finite release span: cloud 1's derived trail position overflows.
        // Must reject before spawning cloud 0 or consuming dispersion RNG.
        int eventsBeforeOverflow = world.Events.Count;
        Assert.Throws<ArgumentOutOfRangeException>(() => world.DispenseChaff(
            assets, "dispersed.simdef", "air.simdef", target, out _, cloudCount: 2,
            releaseSpanS: double.MaxValue, applyDispersion: true));
        SimWorld.ComputeStateHash(in world, hashAfter);
        Assert.Equal(hashBefore.ToArray(), hashAfter.ToArray());
        Assert.Equal(rngBefore, world.GetRng1HashForTest());
        Assert.Equal(occupiedBefore, CountOccupied(world));
        Assert.Equal(eventsBeforeOverflow, world.Events.Count);

        // Dead parent: despawn after capturing a fresh baseline, then dispense from the stale handle.
        Assert.Equal(rngBefore, world.GetRng1HashForTest());
        Assert.True(world.Despawn(target));
        SimWorld.ComputeStateHash(in world, hashBefore);
        rngBefore = world.GetRng1HashForTest();
        occupiedBefore = CountOccupied(world);
        Assert.Throws<ArgumentException>(() => world.DispenseChaff(assets, "chaff.simdef", "air.simdef", target, out _));
        SimWorld.ComputeStateHash(in world, hashAfter);
        Assert.Equal(hashBefore.ToArray(), hashAfter.ToArray());
        Assert.Equal(rngBefore, world.GetRng1HashForTest());
        Assert.Equal(occupiedBefore, CountOccupied(world));
        Assert.Equal(tickBefore, world.Tick);

        // Entity capacity: capacity 3 with shooter + target leaves one free slot. A 2-cloud burst (with dispersion on,
        // which would consume RNG) must fail atomically; a 1-cloud burst then succeeds.
        SimWorld tight = SimWorld.CreateMultiBody(Dt, 45UL, 3, 64, assets.ConfigSetHash);
        _ = tight.SpawnAirframe(assets, "shooter.simdef", "air.simdef", null, ShooterInit(), faction: 1);
        EntityHandle tightTarget = tight.SpawnAirframe(assets, "target.simdef", "air.simdef", null, TargetInit(), faction: 2);
        Span<byte> tightBefore = stackalloc byte[32];
        Span<byte> tightAfter = stackalloc byte[32];
        SimWorld.ComputeStateHash(in tight, tightBefore);
        ulong tightRng = tight.GetRng1HashForTest();
        Assert.Throws<InvalidOperationException>(() =>
            tight.DispenseChaff(assets, "dispersed.simdef", "air.simdef", tightTarget, out _, cloudCount: 2, applyDispersion: true));
        SimWorld.ComputeStateHash(in tight, tightAfter);
        Assert.Equal(tightBefore.ToArray(), tightAfter.ToArray());
        Assert.Equal(tightRng, tight.GetRng1HashForTest());
        Assert.Equal(2, CountOccupied(tight));
        Assert.Equal(1, tight.DispenseChaff(assets, "dispersed.simdef", "air.simdef", tightTarget, out EntityHandle onlyCloud, applyDispersion: true));
        Assert.True(tight.TryGetBallisticState(onlyCloud, out _));
        Assert.Equal(3, CountOccupied(tight));

        // Event ring: two-slot ring cannot accept a 3-cloud burst; nothing is spawned.
        SimWorld tinyEvents = SimWorld.CreateMultiBody(Dt, 46UL, 16, 2, assets.ConfigSetHash);
        _ = tinyEvents.SpawnAirframe(assets, "shooter.simdef", "air.simdef", null, ShooterInit(), faction: 1);
        EntityHandle tinyTarget = tinyEvents.SpawnAirframe(assets, "target.simdef", "air.simdef", null, TargetInit(), faction: 2);
        Span<byte> ringBefore = stackalloc byte[32];
        Span<byte> ringAfter = stackalloc byte[32];
        SimWorld.ComputeStateHash(in tinyEvents, ringBefore);
        Assert.Throws<InvalidOperationException>(() =>
            tinyEvents.DispenseChaff(assets, "chaff.simdef", "air.simdef", tinyTarget, out _, cloudCount: 3));
        SimWorld.ComputeStateHash(in tinyEvents, ringAfter);
        Assert.Equal(ringBefore.ToArray(), ringAfter.ToArray());
        Assert.Equal(2, CountOccupied(tinyEvents));
        Assert.Equal(0, tinyEvents.Events.Count);
        Assert.Equal(2, tinyEvents.DispenseChaff(assets, "chaff.simdef", "air.simdef", tinyTarget, out _, cloudCount: 2));
        Assert.Equal(2, tinyEvents.Events.Count);
        Assert.Equal(0UL, tinyEvents.Events.DroppedEventCount);
    }

    [Fact]
    public void WorldInCellChaffIsAbsorbedAndCanMaskWhileResolvedChaffBecomesACompetingTrack()
    {
        // Non-coherent pulse radar: no Doppler resolution, so a dragged cloud released near the target stays in the
        // range cell and is absorbed as same-cell interference rather than emitted as its own scatterer track.
        SimDefSet assets = LoadWorldAssets(coherent: false);

        // Control: no chaff -> target track forms.
        SimWorld control = SimWorld.CreateMultiBody(Dt, 61UL, 16, 256, assets.ConfigSetHash);
        (EntityHandle controlShooter, EntityHandle controlTarget) = SpawnPair(control, assets);
        control.SetRadarCommand(controlShooter, new RadarCommand { PowerOn = true, Mode = RfRadarMode.Stt });
        (bool controlChaff, bool controlTargetTrack) = AdvanceAndSurveyTracks(ref control, controlShooter, controlTarget, default, 90);
        Assert.False(controlChaff);
        Assert.True(controlTargetTrack, "Control: target must be tracked without chaff.");

        // Resolved: cloud 600 m short of the target is outside the cw/(4B) = 374.7 m range cell -> own false track.
        SimWorld resolved = SimWorld.CreateMultiBody(Dt, 62UL, 16, 256, assets.ConfigSetHash);
        (EntityHandle resolvedShooter, EntityHandle resolvedTarget) = SpawnPair(resolved, assets);
        EntityHandle resolvedCloud = resolved.SpawnBallistic(assets, "chaff.simdef", "air.simdef",
            new BallisticState(new Vec3d(1900, 20, 5000), TargetInitVel, 0.0, true, 1.0), owner: resolvedTarget, faction: 2);
        resolved.SetRadarCommand(resolvedShooter, new RadarCommand { PowerOn = true, Mode = RfRadarMode.Stt });
        (bool resolvedChaffTrack, bool resolvedTargetTrack) = AdvanceAndSurveyTracks(ref resolved, resolvedShooter, resolvedTarget, resolvedCloud, 90);
        Assert.True(resolvedChaffTrack, "Resolved chaff outside every target cell must appear as a competing radar scatterer track.");
        Assert.True(resolvedTargetTrack, "Target must still be tracked alongside resolved chaff.");

        // In-cell with a low-RCS cloud (0.05 m^2 vs the target's 3 m^2 nose aspect): absorbed (no chaff track) and
        // weak enough that the target is still tracked.
        SimWorld absorbed = SimWorld.CreateMultiBody(Dt, 63UL, 16, 256, assets.ConfigSetHash);
        (EntityHandle absorbedShooter, EntityHandle absorbedTarget) = SpawnPair(absorbed, assets);
        EntityHandle inCellCloud = absorbed.SpawnBallistic(assets, "low.simdef", "air.simdef",
            new BallisticState(new Vec3d(2450, 20, 5000), TargetInitVel, 0.0, true, 1.0), owner: absorbedTarget, faction: 2);
        absorbed.SetRadarCommand(absorbedShooter, new RadarCommand { PowerOn = true, Mode = RfRadarMode.Stt });
        (bool absorbedChaffTrack, bool absorbedTargetTrack) = AdvanceAndSurveyTracks(ref absorbed, absorbedShooter, absorbedTarget, inCellCloud, 90);
        Assert.False(absorbedChaffTrack, "In-cell chaff must be absorbed as same-cell interference, never emitted as a resolved descriptor.");
        Assert.True(absorbedTargetTrack, "Target track should survive a modest in-cell chaff load.");

        // In-cell with a heavy cloud: absorbed and masks the aircraft (no detections -> neither track forms).
        SimWorld masked = SimWorld.CreateMultiBody(Dt, 64UL, 16, 256, assets.ConfigSetHash);
        (EntityHandle maskedShooter, EntityHandle maskedTarget) = SpawnPair(masked, assets);
        EntityHandle heavyCloud = masked.SpawnBallistic(assets, "heavy.simdef", "air.simdef",
            new BallisticState(new Vec3d(2450, 20, 5000), TargetInitVel, 0.0, true, 1.0), owner: maskedTarget, faction: 2);
        masked.SetRadarCommand(maskedShooter, new RadarCommand { PowerOn = true, Mode = RfRadarMode.Stt });
        (bool maskedChaffTrack, bool maskedTargetTrack) = AdvanceAndSurveyTracks(ref masked, maskedShooter, maskedTarget, heavyCloud, 90);
        Assert.False(maskedChaffTrack, "Heavy in-cell chaff is absorbed, so it must not form a false track.");
        Assert.False(maskedTargetTrack, "Heavy same-cell chaff interference must mask the target (no firm/coasting target track).");
    }

    [Fact]
    public void WorldObscuringCloudAttenuatesTwoWayTargetPathButNotItsOwnReturn()
    {
        SimDefSet assets = LoadWorldAssets(coherent: true);

        static (bool targetTrack, bool cloudTrack) Run(SimWorld world, SimDefSet set, string cloudAsset)
        {
            EntityHandle shooter = world.SpawnAirframe(set, "shooter.simdef", "air.simdef", null, ShooterInit(), faction: 1);
            EntityHandle target = world.SpawnAirframe(set, "target.simdef", "air.simdef", null, TargetInit(), faction: 2);
            EntityHandle cloud = world.SpawnBallistic(set, cloudAsset, "air.simdef",
                new BallisticState(new Vec3d(1200, 10, 5000), TargetInitVel, 0.0, true, 1.0), owner: target, faction: 2);
            world.SetRadarCommand(shooter, new RadarCommand { PowerOn = true, Mode = RfRadarMode.Stt });
            bool targetTrack = false;
            bool cloudTrack = false;
            Span<TrackSlot> tracks = stackalloc TrackSlot[SimWorld.MaxTracksPerSlot];
            for (int tick = 0; tick < 90; tick++)
            {
                SimWorld.AdvanceSteps(ref world, default, 1, Dt);
                int n = world.GetActiveRadarTracks(shooter, tracks);
                for (int t = 0; t < n; t++)
                {
                    if (tracks[t].State is TrackLifecycleState.Firm or TrackLifecycleState.Coasting && tracks[t].LastTargetHint == target)
                    {
                        targetTrack = true;
                    }

                    if (tracks[t].State is TrackLifecycleState.Firm or TrackLifecycleState.Coasting && tracks[t].LastTargetHint == cloud)
                    {
                        cloudTrack = true;
                    }
                }
            }

            return (targetTrack, cloudTrack);
        }

        // Control: plain low-RCS chaff at 1200 m is resolved (no obscuration) -> both target and chaff are tracked.
        SimWorld plainWorld = SimWorld.CreateMultiBody(Dt, 71UL, 16, 256, assets.ConfigSetHash);
        (bool plainTarget, bool plainCloud) = Run(plainWorld, assets, "plain.simdef");
        Assert.True(plainTarget, "Control: plain resolved chaff must not obscure the target.");
        Assert.True(plainCloud, "Control: plain resolved chaff should be tracked as its own scatterer.");

        // Screen: same geometry, but the cloud at 1200 m carries dodecahedral-style extinction (sigma_m = 100000 m^2/kg,
        // 0.2 kg, blooming 5 m -> 20 m). The radar->target->radar path is attenuated by L^2 >> noise margin, so the
        // aircraft never forms a track; the cloud's own return excludes its own cloud and is still tracked.
        SimDefSet screenAssets = LoadWorldAssets(coherent: true);
        SimWorld screenWorld = SimWorld.CreateMultiBody(Dt, 72UL, 16, 256, screenAssets.ConfigSetHash);
        (bool screenTarget, bool screenCloud) = Run(screenWorld, screenAssets, "screen.simdef");
        Assert.False(screenTarget, "A dense obscuring cloud on the radar->target LOS must attenuate the two-way target return below track formation.");
        Assert.True(screenCloud, "The resolved screen cloud excludes its own cloud from path extinction, so its own return is still tracked.");
    }

    // ------------------------------------------------------------------ helpers

    private static FlightState ShooterInit() => new(ShooterInitPos, ShooterInitVel, new Quatd(0, 0, 0, 1), default);

    private static FlightState TargetInit() => new(new Vec3d(2500, 20, 5000), TargetInitVel, TargetFacingShooter, default);

    private static (EntityHandle Shooter, EntityHandle Target) SpawnPair(SimWorld world, SimDefSet assets)
    {
        EntityHandle shooter = world.SpawnAirframe(assets, "shooter.simdef", "air.simdef", null, ShooterInit(), faction: 1);
        EntityHandle target = world.SpawnAirframe(assets, "target.simdef", "air.simdef", null, TargetInit(), faction: 2);
        return (shooter, target);
    }

    private static (bool ChaffTrack, bool TargetTrack) AdvanceAndSurveyTracks(
        ref SimWorld world, EntityHandle shooter, EntityHandle target, EntityHandle chaff, int ticks)
    {
        bool chaffTrack = false;
        bool targetTrack = false;
        Span<TrackSlot> tracks = stackalloc TrackSlot[SimWorld.MaxTracksPerSlot];
        for (int tick = 0; tick < ticks; tick++)
        {
            SimWorld.AdvanceSteps(ref world, default, 1, Dt);
            int n = world.GetActiveRadarTracks(shooter, tracks);
            for (int t = 0; t < n; t++)
            {
                TrackSlot trk = tracks[t];
                if (chaff != default && trk.LastTargetHint == chaff)
                {
                    chaffTrack = true;
                }

                if (trk.State is TrackLifecycleState.Firm or TrackLifecycleState.Coasting && trk.LastTargetHint == target)
                {
                    targetTrack = true;
                }
            }
        }

        return (chaffTrack, targetTrack);
    }

    [Fact]
    public void WorldResolvedChaffReturnUsesDipoleResonanceRatherThanBandScale()
    {
        // Ka-band radar (band multiplier 0.85) looking at resolved chaff whose authored dipole design is 10 GHz.
        // At 35 GHz the Lorentzian is 1/(1+12.5^2) ~= 0.00636, far below the old aircraft-style 0.85 band scale.
        const double carrierHz = 35.0e9;
        SimDefSet assets = LoadWorldAssets(coherent: true, radarBand: "ka", radarFrequencyHz: carrierHz);
        SimWorld world = SimWorld.CreateMultiBody(Dt, 81UL, 16, 256, assets.ConfigSetHash);
        (EntityHandle shooter, EntityHandle target) = SpawnPair(world, assets);
        EntityHandle cloud = world.SpawnBallistic(assets, "resonant.simdef", "air.simdef",
            new BallisticState(new Vec3d(1900, 20, 5000), TargetInitVel, 0.0, true, 1.0), owner: target, faction: 2);
        world.SetRadarCommand(shooter, new RadarCommand { PowerOn = true, Mode = RfRadarMode.Stt });

        RfTargetDescriptor descriptor = default;
        bool found = false;
        for (int tick = 0; tick < 10 && !found; tick++)
        {
            SimWorld.AdvanceSteps(ref world, default, 1, Dt);
            ReadOnlySpan<RfTargetDescriptor> pool = world.GetRadarTargetPoolForTest();
            for (int i = 0; i < pool.Length; i++)
            {
                if (pool[i].Target == cloud)
                {
                    descriptor = pool[i];
                    found = true;
                    break;
                }
            }
        }

        Assert.True(found, "Expected the resolved resonant cloud in the radar target pool built by SimWorld.");
        Assert.Equal(0.0, descriptor.InCellChaffRcsM2, 12);
        Assert.True(world.TryGetBallisticState(cloud, out BallisticState cloudState));
        BallisticDefinition chaffDefinition = assets.Ballistics["resonant.simdef"];
        double effectiveRcsM2 = chaffDefinition.PeakRcsM2!.Value * cloudState.Intensity;
        double expectedResolvedRcsM2 = effectiveRcsM2 * ChaffObscuration.ResonanceLin(carrierHz, 10.0e9, 2.0e9);

        // QueryRcsM2 is the path actually used by RfCulling/FrontEndReceiver/SarhSeekerKernel on the descriptor.
        RcsProfile resolvedProfile = descriptor.Rcs;
        double evaluatedRcsM2 = RfMath.QueryRcsM2(in resolvedProfile, new Vec3d(1, 0, 0), new Vec3d(1, 0, 0), RfBand.Ka);
        Assert.Equal(expectedResolvedRcsM2, evaluatedRcsM2, 12);
        Assert.True(evaluatedRcsM2 < effectiveRcsM2 * 0.01,
            $"Expected off-resonance resolved chaff RCS << effective RCS, got {evaluatedRcsM2:E4} from effective {effectiveRcsM2:E4}.");
        Assert.True(evaluatedRcsM2 < effectiveRcsM2 * 0.85 * 0.1,
            "Resolved chaff RCS must not use the aircraft-style 0.85 Ka band multiplier.");
    }

    private static int CountOccupied(SimWorld world)
    {
        int occupied = 0;
        for (int i = 0; i < world.Entities.Generations.Length; i++)
        {
            if (world.Entities.Occupied[i])
            {
                occupied++;
            }
        }

        return occupied;
    }

    private static SimDefSet LoadWorldAssets(bool coherent, string radarBand = "x", double radarFrequencyHz = 10.0e9)
    {
        string airYaml = File.ReadAllText(Path.Combine(AppContext.BaseDirectory, "FlightFixtures", "air.yaml"));
        string basePlane = File.ReadAllText(Path.Combine(AppContext.BaseDirectory, "FlightFixtures", "synthetic-airframe.yaml"));
        string shooterYaml = basePlane + "\nrcs:\n  nose_m2: 2.0\n  beam_m2: 10.0\n  tail_m2: 4.0\nsensor_mounts:\n  - kind: radar\n    asset: sensors/radar.simdef\n    offset_body_m: [4.0, 0.0, 0.0]\n";
        string targetYaml = basePlane + "\nrcs:\n  nose_m2: 3.0\n  beam_m2: 15.0\n  tail_m2: 5.0\n";
        var set = SimDef.Load(new Dictionary<string, ReadOnlyMemory<byte>>
        {
            ["air.simdef"] = ConfigBaker.Bake(airYaml),
            ["sensors/radar.simdef"] = ConfigBaker.Bake(BuildRadarYaml(coherent, radarBand, radarFrequencyHz)),
            ["shooter.simdef"] = ConfigBaker.Bake(shooterYaml),
            ["target.simdef"] = ConfigBaker.Bake(targetYaml),
            ["plain.simdef"] = ConfigBaker.Bake(ChaffYaml("chaff", cd: 1.2, peakRcsM2: 5.0, obscuration: string.Empty)),
            ["low.simdef"] = ConfigBaker.Bake(ChaffYaml("chaff", cd: 1.2, peakRcsM2: 0.05, obscuration: string.Empty)),
            ["chaff.simdef"] = ConfigBaker.Bake(ChaffYaml("chaff", cd: 1.2, peakRcsM2: 30.0, obscuration: string.Empty)),
            ["heavy.simdef"] = ConfigBaker.Bake(ChaffYaml("chaff", cd: 1.2, peakRcsM2: 30000.0, obscuration: string.Empty)),
            ["screen.simdef"] = ConfigBaker.Bake(ChaffYaml("chaff", cd: 1.2, peakRcsM2: 5.0, obscuration: ObscurationBlock(5.0, 20.0, 0.05, 100000.0, 10.0e9, 2.0e9, 1.0))),
            ["resonant.simdef"] = ConfigBaker.Bake(ChaffYaml("chaff", cd: 1.2, peakRcsM2: 5.0, obscuration: ObscurationBlock(5.0, 20.0, 0.05, 2500.0, 10.0e9, 2.0e9, 1.0))),
            ["dispersed.simdef"] = ConfigBaker.Bake(ChaffYaml("chaff", cd: 1.2, peakRcsM2: 30.0, obscuration: string.Empty, dispersionRad: 0.05)),
            ["flare.simdef"] = ConfigBaker.Bake(ChaffYaml("flare", cd: 1.2, peakRcsM2: 0.0, obscuration: string.Empty, decoy: true)),
        });
        set.VerifySensorMounts();
        return set;
    }

    private static string ObscurationBlock(double initialRadius, double maxRadius, double bloomTime, double sigmaPerKg, double resonanceHz, double halfWidthHz, double spreadMps) => string.Create(CultureInfo.InvariantCulture, $"""
        chaff_obscuration:
          initial_radius_m: {initialRadius:R}
          max_cloud_radius_m: {maxRadius:R}
          bloom_time_s: {bloomTime:R}
          extinction_cross_section_m2_per_kg: {sigmaPerKg:R}
          band_extinction_scale: 1
          resonance_frequency_hz: {resonanceHz:R}
          resonance_half_width_hz: {halfWidthHz:R}
          doppler_spread_mps: {spreadMps:R}

        """);

    private static string ChaffYaml(string kind, double cd, double peakRcsM2, string obscuration, double dispersionRad = 0.0, bool decoy = true) =>
        "role: ballistic\n" +
        $"kind: {kind}\n" +
        "mass_kg: 0.2\n" +
        "caliber_m: 0.05\n" +
        $"dispersion_rad: {dispersionRad.ToString("R", CultureInfo.InvariantCulture)}\n" +
        "cd_curve:\n" +
        $"  - [0.0, {cd.ToString("R", CultureInfo.InvariantCulture)}]\n" +
        $"  - [2.0, {cd.ToString("R", CultureInfo.InvariantCulture)}]\n" +
        (decoy ? "decoy:\n  bloom_time_s: 0.1\n  bloom_area_multiplier: 15.0\n  burn_time_s: 10.0\n  peak_intensity: 1.0\n" : string.Empty) +
        (peakRcsM2 > 0.0 ? $"peak_rcs_m2: {peakRcsM2.ToString("R", CultureInfo.InvariantCulture)}\n" : string.Empty) +
        obscuration;

    private static string BuildRadarYaml(bool coherent, string band = "x", double centerFrequencyHz = 10.0e9)
    {
        string kind = coherent ? "pulse_doppler_mprf" : "non_coherent_pulse";
        string coherence = coherent ? "coherent_pulse_doppler" : "non_coherent";
        string prfRegime = coherent ? "mprf" : "lprf";
        double prfHz = coherent ? 15000.0 : 10000.0;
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
              band: {{band}}
              kind: {{kind}}
              coherence: {{coherence}}
              prf_regime: {{prfRegime}}
              polarization: horizontal
              eccm_flags: []
              center_frequency_hz: {{centerFrequencyHz.ToString("R", CultureInfo.InvariantCulture)}}
              bandwidth_hz: 200000.0
              prf_hz: {{prfHz.ToString("R", CultureInfo.InvariantCulture)}}
              pulse_width_s: 0.000002
              hop_set_size: 4
              peak_power_w: 25000.0
              system_loss_lin: 1.5
            receiver:
              role: two_way_radar
              passband: {{band}}
              coherence: {{coherence}}
              angle_tracker: monopulse
              steering: esa
              polarization: horizontal
              eccm_flags: []
              center_frequency_hz: {{centerFrequencyHz.ToString("R", CultureInfo.InvariantCulture)}}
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
}
