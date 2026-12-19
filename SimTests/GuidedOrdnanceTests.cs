using System;
using System.Buffers.Binary;
using System.Collections.Generic;
using System.Globalization;
using System.IO;
using System.Security.Cryptography;
using SimCli;
using SimCore;
using SimCore.Contracts;
using Xunit;

namespace SimTests;

public sealed class GuidedOrdnanceTests
{
    private const double Dt = 1.0 / 120.0;
    private static readonly string[] PackFiles = ["air.simdef", "ord.simdef"];

    [Fact]
    public void GuidedBakeAndLoadRoundTripsAndReportsFilePathOnInvalidInput()
    {
        string tempDir = Path.Combine(Path.GetTempPath(), $"skydwell-guided-{Guid.NewGuid():N}");
        Directory.CreateDirectory(tempDir);
        try
        {
            string airYaml = Path.Combine(AppContext.BaseDirectory, "FlightFixtures", "air.yaml");
            string ordYaml = Path.Combine(tempDir, "guided.yaml");
            File.WriteAllText(ordYaml, BuildGuidedYaml());

            byte[] first = ConfigBaker.Bake(File.ReadAllText(ordYaml));
            Assert.Equal(first, ConfigBaker.Bake(File.ReadAllText(ordYaml)));

            string airPack = Path.Combine(tempDir, "air.simdef");
            string ordPack = Path.Combine(tempDir, "ord.simdef");
            File.WriteAllBytes(airPack, ConfigBaker.Bake(File.ReadAllText(airYaml)));
            File.WriteAllBytes(ordPack, first);

            SimDefSet loaded = SimDef.LoadDirectory(tempDir, PackFiles);
            Assert.True(loaded.Ordnances.TryGetValue("ord.simdef", out OrdnanceDefinition? def));
            Assert.NotNull(def.Guidance);
            Assert.Equal(25.0, def.Guidance.MidcourseHz, 6);
            Assert.Equal(80.0, def.Guidance.TerminalHz, 6);
            Assert.Equal(4.0, def.Guidance.PnGain, 6);

            // Invalid midcourse_hz outside the relaxed [0, 240] range and BakeDirectory includes file path.
            string badDir = Path.Combine(tempDir, "bad");
            Directory.CreateDirectory(badDir);
            File.WriteAllText(Path.Combine(badDir, "bad-missile.yaml"), BuildGuidedYaml(midcourseHz: -1.0));
            var ex = Assert.Throws<InvalidDataException>(() => ConfigBaker.BakeDirectory(badDir));
            Assert.Contains("bad-missile.yaml", ex.Message, StringComparison.Ordinal);

            Assert.Throws<ArgumentOutOfRangeException>(() => new OrdnanceGuidanceDefinition(
                25.0, -1.0, 4.0, 0.5, 12.0, 4.5, 0.12, 2.5, 1.1, 0.35, 6.0, 0.2, 8.0, 1.3, 350.0, 0.45, 6.0, 1.0, 12.0, 4.0));
        }
        finally
        {
            Directory.Delete(tempDir, recursive: true);
        }
    }

    [Fact]
    public void WeathercockCnAlphaRestoresNoseAndInducedDragBleedsSpeed()
    {
        SimDefSet assets = LoadGuidedAssets(hasMotor: false);
        var pitchUp = QuatdFromAxisAngle(new Vec3d(0, 1, 0), -0.15);
        var initial = new OrdnanceState(
            new Vec3d(0, 0, 5000),
            new Vec3d(600, 0, 0),
            pitchUp,
            new Vec3d(0, 0, 0),
            0.0);

        SimWorld world = SimWorld.CreateOrdnance(Dt, 1, 4, 8, assets, "ord.simdef", "air.simdef", in initial);
        SimWorld.AdvanceSteps(ref world, default, 1, Dt);
        // Pitching nose-up (negative Y rotation) yields positive Y restoring rate and upward (-Z? Wait: +Z is up in SimCore) lift.
        Assert.True(world.OrdnanceState.BodyRatesRadps.Y > 0.05);
        Assert.True(world.OrdnanceState.VelocityMps.Z > 0.1);

        // Burnout high-G turn bleeds substantially more speed than straight coasting.
        SimWorld straight = SimWorld.CreateOrdnance(Dt, 1, 4, 8, assets, "ord.simdef", "air.simdef",
            new OrdnanceState(new Vec3d(0, 0, 5000), new Vec3d(600, 0, 0), new Quatd(0, 0, 0, 1), default, 0.0));
        SimWorld turning = SimWorld.CreateOrdnance(Dt, 1, 4, 8, assets, "ord.simdef", "air.simdef",
            new OrdnanceState(new Vec3d(0, 0, 5000), new Vec3d(600, 0, 0), new Quatd(0, 0, 0, 1), default, 0.0));
        turning.SetOrdnanceTrack(new OrdnanceTrackEstimate(true, new Vec3d(2000, 1500, 5000), default, default));

        for (int i = 0; i < 240; i++)
        {
            SimWorld.AdvanceSteps(ref straight, default, 1, Dt);
            SimWorld.AdvanceSteps(ref turning, default, 1, Dt);
        }

        double straightSpeed = Length(straight.OrdnanceState.VelocityMps);
        double turningSpeed = Length(turning.OrdnanceState.VelocityMps);
        Assert.True(straightSpeed - turningSpeed > 50.0,
            $"Expected > 50 m/s induced-drag speed bleed in high-G turn, got {straightSpeed - turningSpeed:F2} m/s.");
    }

    [Fact]
    public void IsolatedTvcTurnsNoseTowardTargetWithoutFins()
    {
        SimDefSet assets = LoadGuidedAssets(finMaxRad: 0.0, tvcMaxRad: 0.25, hasMotor: true);
        var initial = new OrdnanceState(
            new Vec3d(0, 0, 3000),
            new Vec3d(10, 0, 0),
            new Quatd(0, 0, 0, 1),
            default,
            0.0);

        SimWorld world = SimWorld.CreateOrdnance(Dt, 1, 4, 8, assets, "ord.simdef", "air.simdef", in initial);
        var targetPos = new Vec3d(0, 500, 3000);
        world.SetOrdnanceTrack(new OrdnanceTrackEstimate(true, targetPos, default, default));

        double initialObs = OffBoresightRad(world.OrdnanceState, targetPos);
        SimWorld.AdvanceSteps(ref world, default, 12, Dt);
        Assert.Equal(0.0, world.OrdnanceGuidanceState.FinPitchRad, 9);
        Assert.Equal(0.0, world.OrdnanceGuidanceState.FinYawRad, 9);
        Assert.True(Math.Abs(world.OrdnanceGuidanceState.TvcYawRad) > 0.01 || Math.Abs(world.OrdnanceGuidanceState.TvcPitchRad) > 0.01);

        SimWorld.AdvanceSteps(ref world, default, 48, Dt);
        double afterObs = OffBoresightRad(world.OrdnanceState, targetPos);
        Assert.True(afterObs < initialObs - 0.2,
            $"Expected TVC alone to turn nose toward target (initial {initialObs:F3} rad, after {afterObs:F3} rad).");
    }

    [Fact]
    public void FinOnlyAuthorityDoesNotDependOnUnusedTvcArmMoment()
    {
        // The fin-only missile still authors tvc_arm_m and has thrust, but tvc_max_rad = 0 disables TVC.
        // Its fins must receive the same command as an otherwise identical missile with no TVC arm at all.
        SimDefSet withUnusedTvcArm = LoadGuidedAssets(finMaxRad: 0.35, tvcMaxRad: 0.0, tvcArmM: 1.3, hasMotor: true);
        SimDefSet withoutTvcArm = LoadGuidedAssets(finMaxRad: 0.35, tvcMaxRad: 0.0, tvcArmM: 0.0, hasMotor: true);
        var initial = new OrdnanceState(
            new Vec3d(0, 0, 5000),
            new Vec3d(150, 0, 0),
            new Quatd(0, 0, 0, 1),
            default,
            0.0);
        var targetPos = new Vec3d(0, 500, 5200);

        SimWorld withUnused = SimWorld.CreateOrdnance(Dt, 1, 4, 8, withUnusedTvcArm, "ord.simdef", "air.simdef", in initial);
        SimWorld without = SimWorld.CreateOrdnance(Dt, 1, 4, 8, withoutTvcArm, "ord.simdef", "air.simdef", in initial);
        withUnused.SetOrdnanceTrack(new OrdnanceTrackEstimate(true, targetPos, default, default));
        without.SetOrdnanceTrack(new OrdnanceTrackEstimate(true, targetPos, default, default));

        SimWorld.AdvanceSteps(ref withUnused, default, 12, Dt);
        SimWorld.AdvanceSteps(ref without, default, 12, Dt);

        OrdnanceGuidanceState a = withUnused.OrdnanceGuidanceState;
        OrdnanceGuidanceState b = without.OrdnanceGuidanceState;
        Assert.True(Math.Abs(a.FinYawRad) > 0.01 || Math.Abs(a.FinPitchRad) > 0.01,
            "Expected the fin-only probe to command a nonzero fin deflection.");
        Assert.Equal(0.0, a.TvcPitchRad, 12);
        Assert.Equal(0.0, a.TvcYawRad, 12);
        Assert.Equal(b.FinPitchRad, a.FinPitchRad, 12);
        Assert.Equal(b.FinYawRad, a.FinYawRad, 12);
        Assert.Equal(without.OrdnanceState.PositionM.X, withUnused.OrdnanceState.PositionM.X, 9);
        Assert.Equal(without.OrdnanceState.PositionM.Y, withUnused.OrdnanceState.PositionM.Y, 9);
        Assert.Equal(without.OrdnanceState.PositionM.Z, withUnused.OrdnanceState.PositionM.Z, 9);
    }

    [Fact]
    public void TvcOnlyAuthorityDoesNotDependOnUnusedFinAerodynamics()
    {
        // A TVC-only missile has fin_max_rad = 0, but its fin geometry fields remain authored.
        // Those disabled fins must not enter the authority denominator or dilute TVC commands.
        SimDefSet withUnusedFinAero = LoadGuidedAssets(finMaxRad: 0.0, tvcMaxRad: 0.25, finCnPerRad: 6.0, hasMotor: true);
        SimDefSet withoutFinAero = LoadGuidedAssets(finMaxRad: 0.0, tvcMaxRad: 0.25, finCnPerRad: 0.0, hasMotor: true);
        var initial = new OrdnanceState(
            new Vec3d(0, 0, 5000),
            new Vec3d(600, 0, 0),
            new Quatd(0, 0, 0, 1),
            default,
            0.0);
        var targetPos = new Vec3d(1000, 500, 5000);

        SimWorld withUnused = SimWorld.CreateOrdnance(Dt, 1, 4, 8, withUnusedFinAero, "ord.simdef", "air.simdef", in initial);
        SimWorld without = SimWorld.CreateOrdnance(Dt, 1, 4, 8, withoutFinAero, "ord.simdef", "air.simdef", in initial);
        withUnused.SetOrdnanceTrack(new OrdnanceTrackEstimate(true, targetPos, default, default));
        without.SetOrdnanceTrack(new OrdnanceTrackEstimate(true, targetPos, default, default));

        SimWorld.AdvanceSteps(ref withUnused, default, 12, Dt);
        SimWorld.AdvanceSteps(ref without, default, 12, Dt);

        OrdnanceGuidanceState a = withUnused.OrdnanceGuidanceState;
        OrdnanceGuidanceState b = without.OrdnanceGuidanceState;
        Assert.True(Math.Abs(a.TvcYawRad) > 0.01 || Math.Abs(a.TvcPitchRad) > 0.01,
            "Expected the TVC-only probe to command a nonzero TVC deflection.");
        Assert.Equal(0.0, a.FinPitchRad, 12);
        Assert.Equal(0.0, a.FinYawRad, 12);
        Assert.Equal(b.TvcPitchRad, a.TvcPitchRad, 12);
        Assert.Equal(b.TvcYawRad, a.TvcYawRad, 12);
        Assert.Equal(without.OrdnanceState.PositionM.X, withUnused.OrdnanceState.PositionM.X, 9);
        Assert.Equal(without.OrdnanceState.PositionM.Y, withUnused.OrdnanceState.PositionM.Y, 9);
        Assert.Equal(without.OrdnanceState.PositionM.Z, withUnused.OrdnanceState.PositionM.Z, 9);
    }

    [Theory]
    [InlineData(4000.0, 0.0, 0.0, 0.05)]      // Stationary target
    [InlineData(4000.0, 200.0, 0.0, 0.17)]    // Crossing target (200 m/s)
    [InlineData(2500.0, 100.0, 49.03, 1.11)] // Maneuvering target (~5 G)
    public void InterceptsStationaryCrossingAndManeuveringTargets(double targetXM, double targetVyMps, double targetAyMps2, double maxMissM)
    {
        SimDefSet assets = LoadGuidedAssets(hasMotor: true);
        var initial = new OrdnanceState(
            new Vec3d(0, 0, 5000),
            new Vec3d(300, 0, 0),
            new Quatd(0, 0, 0, 1),
            default,
            0.0);

        SimWorld world = SimWorld.CreateOrdnance(Dt, 1, 4, 8, assets, "ord.simdef", "air.simdef", in initial);
        var targetPos = new Vec3d(targetXM, 0, 5000);
        var targetVel = new Vec3d(0, targetVyMps, 0);
        var targetAccel = new Vec3d(0, targetAyMps2, 0);

        double minMiss = MeasureMinimumMissDistance(ref world, targetPos, targetVel, targetAccel, maxSteps: 1200);
        Assert.True(minMiss < maxMissM, $"Expected miss < {maxMissM} m, got {minMiss:F3} m.");
    }

    [Fact]
    public void Hobs120DegreeTurnInLatchesAndCoastsBallisticallyPostCpa()
    {
        SimDefSet assets = LoadGuidedAssets(hasMotor: true, tvcMaxRad: 0.25, areaM2: 0.025, maxAccelMps2: 600.0, maxAoaRad: 0.60);
        var initial = new OrdnanceState(
            new Vec3d(0, 0, 1000),
            new Vec3d(150, 0, 0),
            new Quatd(0, 0, 0, 1),
            default,
            0.0);

        SimWorld world = SimWorld.CreateOrdnance(Dt, 1, 4, 8, assets, "ord.simdef", "air.simdef", in initial);
        var targetPos = new Vec3d(-1500, 2598.08, 1000);
        double minMiss = MeasureMinimumMissDistance(ref world, targetPos, default, default, maxSteps: 2400);
        Assert.True(world.OrdnanceGuidanceState.HobsLatched);
        Assert.True(minMiss < 0.13, $"Expected 120-deg HOBS swept CPA miss < 0.13 m, got {minMiss:F4} m.");

        // Post-CPA: place missile past target with negative closing speed; latch must stay true and missile must drop ballistically.
        SimWorld postCpa = SimWorld.CreateOrdnance(Dt, 1, 4, 8, assets, "ord.simdef", "air.simdef",
            new OrdnanceState(new Vec3d(1000, 0, 5000), new Vec3d(600, 0, 0), new Quatd(0, 0, 0, 1), default, 6.0));
        postCpa.SetOrdnanceTrack(new OrdnanceTrackEstimate(true, new Vec3d(1100, 0, 5000), default, default));
        SimWorld.AdvanceSteps(ref postCpa, default, 1, Dt);
        Assert.True(postCpa.OrdnanceGuidanceState.HobsLatched);

        // Now move target behind missile (post-CPA, closingSpeed < 0) and verify ballistic gravity drop.
        postCpa.SetOrdnanceTrack(new OrdnanceTrackEstimate(true, new Vec3d(0, 0, 5000), default, default));
        double vzBefore = postCpa.OrdnanceState.VelocityMps.Z;
        SimWorld.AdvanceSteps(ref postCpa, default, 12, Dt);
        double vzAfter = postCpa.OrdnanceState.VelocityMps.Z;
        Assert.True(postCpa.OrdnanceGuidanceState.HobsLatched);
        Assert.Equal(0.0, postCpa.OrdnanceGuidanceState.CmdRatePitchRadps, 9);
        Assert.Equal(0.0, postCpa.OrdnanceGuidanceState.CmdRateYawRadps, 9);
        Assert.True(vzAfter - vzBefore < -0.5, $"Expected ballistic drop post-CPA, got dVz={vzAfter - vzBefore:F3} m/s.");
    }

    [Fact]
    public void CanonicalGuidanceClockSwitchesAtTwoSecondsWithoutDrift()
    {
        SimDefSet assets = LoadGuidedAssets(hasMotor: false);
        var initial = new OrdnanceState(
            new Vec3d(0, 0, 5000),
            new Vec3d(500, 0, 0),
            new Quatd(0, 0, 0, 1),
            default,
            0.0);

        // Midcourse (t_go = 5000 / 500 = 10 s >= 2 s): 25 Hz => period 0.04 s.
        SimWorld world = SimWorld.CreateOrdnance(Dt, 1, 4, 8, assets, "ord.simdef", "air.simdef", in initial);
        world.SetOrdnanceTrack(new OrdnanceTrackEstimate(true, new Vec3d(5000, 0, 5000), default, default));
        SimWorld.AdvanceSteps(ref world, default, 1, Dt);
        Assert.True(world.OrdnanceGuidanceState.GuidanceInitialized);
        Assert.Equal(0.0, world.OrdnanceGuidanceState.GuidanceElapsedS, 12);

        // Run 600 ticks (5.0 s, exact multiple of 0.04 s): elapsed must remain < 0.04 s with zero drift.
        for (int i = 0; i < 600; i++)
        {
            world.SetOrdnanceTrack(new OrdnanceTrackEstimate(true, new Vec3d(10000, 0, 5000), default, default));
            SimWorld.AdvanceSteps(ref world, default, 1, Dt);
        }

        Assert.InRange(world.OrdnanceGuidanceState.GuidanceElapsedS, 0.0, 0.04);

        // Terminal (t_go = 500 / 500 = 1.0 s < 2 s): 80 Hz => period 0.0125 s.
        SimWorld terminal = SimWorld.CreateOrdnance(Dt, 1, 4, 8, assets, "ord.simdef", "air.simdef", in initial);
        terminal.SetOrdnanceTrack(new OrdnanceTrackEstimate(true, new Vec3d(500, 0, 5000), default, default));
        SimWorld.AdvanceSteps(ref terminal, default, 1, Dt);
        Assert.Equal(0.0, terminal.OrdnanceGuidanceState.GuidanceElapsedS, 12);
        SimWorld.AdvanceSteps(ref terminal, default, 2, Dt);
        // After 2 ticks (1/60 s = 0.016667 s > 0.0125 s), terminal clock must have fired and wrapped to ~0.004167 s.
        Assert.InRange(terminal.OrdnanceGuidanceState.GuidanceElapsedS, 0.003, 0.005);

        // Coarse world dt (30 Hz > 80 Hz terminal period): elapsed must still wrap into [0, 0.0125).
        double coarseDt = 1.0 / 30.0;
        SimWorld coarse = SimWorld.CreateOrdnance(coarseDt, 1, 4, 8, assets, "ord.simdef", "air.simdef", in initial);
        coarse.SetOrdnanceTrack(new OrdnanceTrackEstimate(true, new Vec3d(500, 0, 5000), default, default));
        SimWorld.AdvanceSteps(ref coarse, default, 5, coarseDt);
        Assert.InRange(coarse.OrdnanceGuidanceState.GuidanceElapsedS, 0.0, 0.0125);
    }

    [Fact]
    public void ExcessAoaAboveLimitIsActivelyDrivenBackNotPinned()
    {
        SimDefSet assets = LoadGuidedAssets(hasMotor: false, maxAoaRad: 0.05);
        // Pitch nose up by 0.12 rad (> max_aoa_rad = 0.05) while moving +X at 500 m/s, latched onto target ahead.
        var initial = new OrdnanceState(
            new Vec3d(0, 0, 5000),
            new Vec3d(500, 0, 0),
            QuatdFromAxisAngle(new Vec3d(0, 1, 0), -0.12),
            default,
            0.0);

        SimWorld world = SimWorld.CreateOrdnance(Dt, 1, 4, 8, assets, "ord.simdef", "air.simdef", in initial);
        world.SetOrdnanceTrack(new OrdnanceTrackEstimate(true, new Vec3d(2000, 0, 4800), default, default));
        SimWorld.AdvanceSteps(ref world, default, 1, Dt);

        Assert.True(world.OrdnanceGuidanceState.HobsLatched);
        // Excess nose-up AoA (alphaZ < -0.05) must command positive pitch-down rate, not zero.
        Assert.True(world.OrdnanceGuidanceState.CmdRatePitchRadps > 0.1,
            $"Expected nonzero pitch-down rate command to recover excess AoA, got {world.OrdnanceGuidanceState.CmdRatePitchRadps:F4}.");
    }

    [Fact]
    public void GuidedSnapshotSchema9AndZeroAllocationGate()
    {
        SimDefSet assets = LoadGuidedAssets(hasMotor: true);
        var initial = new OrdnanceState(
            new Vec3d(0, 0, 5000),
            new Vec3d(300, 0, 0),
            new Quatd(0, 0, 0, 1),
            default,
            0.0);

        SimWorld world = SimWorld.CreateOrdnance(Dt, 42, 4, 8, assets, "ord.simdef", "air.simdef", in initial);
        world.SetOrdnanceTrack(new OrdnanceTrackEstimate(true, new Vec3d(3000, 400, 5000), new Vec3d(0, 50, 0), default));
        SimWorld.AdvanceSteps(ref world, default, 60, Dt);

        SimSnapshot snapshot = SimWorld.CaptureSnapshot(in world);
        Assert.Equal(9u, snapshot.Header.SchemaVersion);

        SimWorld scratch = SimWorld.CreateOrdnance(Dt, 42, 4, 8, assets, "ord.simdef", "air.simdef", in initial);
        SimWorld.CloneForScratch(in world, ref scratch);
        byte[] beforeHash = new byte[32];
        SimWorld.ComputeStateHash(in world, beforeHash);

        SimWorld.AdvanceSteps(ref scratch, default, 30, Dt);
        byte[] afterScratchHash = new byte[32];
        SimWorld.ComputeStateHash(in world, afterScratchHash);
        Assert.Equal(beforeHash, afterScratchHash);

        Assert.True(SimWorld.TryRestoreSnapshot(in snapshot, ref scratch));
        SimWorld.AdvanceSteps(ref world, default, 120, Dt);
        SimWorld.AdvanceSteps(ref scratch, default, 120, Dt);
        byte[] finalWorldHash = new byte[32];
        byte[] finalScratchHash = new byte[32];
        SimWorld.ComputeStateHash(in world, finalWorldHash);
        SimWorld.ComputeStateHash(in scratch, finalScratchHash);
        Assert.Equal(finalWorldHash, finalScratchHash);

        // Warmup then measure zero managed allocations per substep.
        SimWorld.AdvanceSteps(ref world, default, 20, Dt);
        int gen0Before = GC.CollectionCount(0);
        long allocBefore = GC.GetAllocatedBytesForCurrentThread();
        SimWorld.AdvanceSteps(ref world, default, 120, Dt);
        long allocAfter = GC.GetAllocatedBytesForCurrentThread();
        int gen0After = GC.CollectionCount(0);

        Assert.Equal(0L, allocAfter - allocBefore);
        Assert.Equal(gen0Before, gen0After);
    }

    private static double MeasureMinimumMissDistance(
        ref SimWorld world,
        Vec3d targetPos,
        Vec3d targetVel,
        Vec3d targetAccel,
        int maxSteps)
    {
        double minMiss = double.PositiveInfinity;
        for (int i = 0; i < maxSteps; i++)
        {
            Vec3d w0 = world.OrdnanceState.PositionM;
            Vec3d t0 = targetPos;
            double tStart = world.OrdnanceState.FlightTimeS;

            world.SetOrdnanceTrack(new OrdnanceTrackEstimate(true, targetPos, targetVel, targetAccel));
            SimWorld.AdvanceSteps(ref world, default, 1, Dt);

            Vec3d w1 = world.OrdnanceState.PositionM;
            targetVel = new Vec3d(
                targetVel.X + targetAccel.X * Dt,
                targetVel.Y + targetAccel.Y * Dt,
                targetVel.Z + targetAccel.Z * Dt);
            targetPos = new Vec3d(
                targetPos.X + targetVel.X * Dt,
                targetPos.Y + targetVel.Y * Dt,
                targetPos.Z + targetVel.Z * Dt);

            SweptCpaResult cpa = TerminalLethality.ComputeSweptCpa(w0, w1, t0, targetPos, tStart, Dt);
            if (cpa.MissDistanceM < minMiss)
            {
                minMiss = cpa.MissDistanceM;
            }
        }

        return minMiss;
    }

    private static double OffBoresightRad(in OrdnanceState state, Vec3d targetPos)
    {
        Vec3d los = new(targetPos.X - state.PositionM.X, targetPos.Y - state.PositionM.Y, targetPos.Z - state.PositionM.Z);
        double len = Length(los);
        Vec3d fwd = FrameRotation.Rotate(state.BodyToWorld, new Vec3d(1, 0, 0));
        double dot = (fwd.X * los.X + fwd.Y * los.Y + fwd.Z * los.Z) / len;
        return Math.Acos(Math.Clamp(dot, -1.0, 1.0));
    }

    private static double Length(Vec3d v) => Math.Sqrt(v.X * v.X + v.Y * v.Y + v.Z * v.Z);

    private static Quatd QuatdFromAxisAngle(Vec3d axis, double angleRad)
    {
        (double sin, double cos) = Math.SinCos(angleRad * 0.5);
        return new Quatd(axis.X * sin, axis.Y * sin, axis.Z * sin, cos);
    }

    private static SimDefSet LoadGuidedAssets(
        bool hasMotor = true,
        double finMaxRad = 0.35,
        double tvcMaxRad = 0.20,
        double burnTimeS = 3.0,
        double propellantKg = 27.0,
        double areaM2 = 0.0127,
        double maxAccelMps2 = 400.0,
        double maxAoaRad = 0.45,
        double finCnPerRad = 6.0,
        double tvcArmM = 1.3,
        double midcourseHz = 25.0,
        double terminalHz = 80.0,
        double pnGain = 4.0,
        string? navigationSuite = null,
        string? guidanceLaw = null,
        string? handoffMode = null,
        double? nominalClosingSpeedMps = null,
        double aoaKp = 5.0,
        double? finHingeQRefPa = null)
    {
        string tempDir = Path.Combine(Path.GetTempPath(), $"skydwell-guided-assets-{Guid.NewGuid():N}");
        Directory.CreateDirectory(tempDir);
        try
        {
            string airYaml = Path.Combine(AppContext.BaseDirectory, "FlightFixtures", "air.yaml");
            string ordYaml = Path.Combine(tempDir, "ord.yaml");
            File.WriteAllText(ordYaml, BuildGuidedYaml(
                hasMotor: hasMotor,
                finMaxRad: finMaxRad,
                tvcMaxRad: tvcMaxRad,
                burnTimeS: burnTimeS,
                propellantKg: propellantKg,
                areaM2: areaM2,
                maxAccelMps2: maxAccelMps2,
                maxAoaRad: maxAoaRad,
                finCnPerRad: finCnPerRad,
                tvcArmM: tvcArmM,
                midcourseHz: midcourseHz,
                terminalHz: terminalHz,
                pnGain: pnGain,
                navigationSuite: navigationSuite,
                guidanceLaw: guidanceLaw,
                handoffMode: handoffMode,
                nominalClosingSpeedMps: nominalClosingSpeedMps,
                aoaKp: aoaKp,
                finHingeQRefPa: finHingeQRefPa));

            File.WriteAllBytes(Path.Combine(tempDir, "air.simdef"), ConfigBaker.Bake(File.ReadAllText(airYaml)));
            File.WriteAllBytes(Path.Combine(tempDir, "ord.simdef"), ConfigBaker.Bake(File.ReadAllText(ordYaml)));
            return SimDef.LoadDirectory(tempDir, PackFiles);
        }
        finally
        {
            Directory.Delete(tempDir, recursive: true);
        }
    }

    private static string BuildGuidedYaml(
        bool hasMotor = true,
        double midcourseHz = 25.0,
        double finMaxRad = 0.35,
        double tvcMaxRad = 0.20,
        double burnTimeS = 3.0,
        double propellantKg = 27.0,
        double areaM2 = 0.0127,
        double maxAccelMps2 = 400.0,
        double maxAoaRad = 0.45,
        double finCnPerRad = 6.0,
        double tvcArmM = 1.3,
        double terminalHz = 80.0,
        double pnGain = 4.0,
        string? navigationSuite = null,
        string? guidanceLaw = null,
        string? handoffMode = null,
        double? nominalClosingSpeedMps = null,
        double aoaKp = 5.0,
        double? finHingeQRefPa = null)
    {
        string motorBlock = hasMotor
            ? $"""
              motor:
                stages:
                  - delay_s: 0.0
                    burn_time_s: {burnTimeS.ToString(CultureInfo.InvariantCulture)}
                    propellant_mass_kg: {propellantKg.ToString(CultureInfo.InvariantCulture)}
                    sea_level_thrust_n: 12000.0
                    vacuum_thrust_n: 13500.0
              """
            : string.Empty;

        string yaml = $"""
            role: ordnance
            launch_mass_kg: 85.0
            inertia_kgm2: [0.25, 42.0]
            reference:
              area_m2: {areaM2.ToString(CultureInfo.InvariantCulture)}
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
            {motorBlock}
            guidance:
              midcourse_hz: {midcourseHz.ToString(CultureInfo.InvariantCulture)}
              terminal_hz: {terminalHz.ToString(CultureInfo.InvariantCulture)}
              pn_gain: {pnGain.ToString(CultureInfo.InvariantCulture)}
              apn_gain: 2.0
              cn_alpha_per_rad: 24.0
              cn_max: 10.0
              induced_drag_k: 0.03
              fin_cn_per_rad: {finCnPerRad.ToString(CultureInfo.InvariantCulture)}
              fin_arm_m: 1.1
              fin_max_rad: {finMaxRad.ToString(CultureInfo.InvariantCulture)}
              fin_rate_radps: 8.0
              tvc_max_rad: {tvcMaxRad.ToString(CultureInfo.InvariantCulture)}
              tvc_rate_radps: 8.0
              tvc_arm_m: {tvcArmM.ToString(CultureInfo.InvariantCulture)}
              max_accel_mps2: {maxAccelMps2.ToString(CultureInfo.InvariantCulture)}
              max_aoa_rad: {maxAoaRad.ToString(CultureInfo.InvariantCulture)}
              max_rate_radps: 6.0
              handoff_cone_rad: 1.0471975511965976
              rate_kp: 12.0
              aoa_kp: {aoaKp.ToString(CultureInfo.InvariantCulture)}
            """;
        var capabilities = new List<string>();
        if (navigationSuite is not null)
        {
            capabilities.Add($"  navigation_suite: {navigationSuite}");
        }

        if (guidanceLaw is not null)
        {
            capabilities.Add($"  guidance_law: {guidanceLaw}");
        }

        if (handoffMode is not null)
        {
            capabilities.Add($"  handoff_mode: {handoffMode}");
        }

        if (nominalClosingSpeedMps is { } nominalClosing)
        {
            capabilities.Add(
                $"  nominal_closing_speed_mps: {nominalClosing.ToString(CultureInfo.InvariantCulture)}");
        }

        if (finHingeQRefPa is { } finHingeQRef)
        {
            capabilities.Add(
                $"  fin_hinge_q_ref_pa: {finHingeQRef.ToString(CultureInfo.InvariantCulture)}");
        }

        return capabilities.Count == 0 ? yaml : yaml + "\n" + string.Join("\n", capabilities);
    }

    [Fact]
    public void StoredTvcDeflectionIsRadiallyClampedToTvcMaxDisk()
    {
        // F6: Diagonal pitch+yaw demand must never store a TVC corner magnitude > TvcMaxRad.
        const double tvcMax = 0.20;
        SimDefSet assets = LoadGuidedAssets(finMaxRad: 0.0, tvcMaxRad: tvcMax, hasMotor: true);
        var initial = new OrdnanceState(new Vec3d(0, 0, 5000), new Vec3d(20, 0, 0), new Quatd(0, 0, 0, 1), default, 0.0);
        SimWorld world = SimWorld.CreateOrdnance(Dt, 7, 4, 8, assets, "ord.simdef", "air.simdef", in initial);
        world.SetOrdnanceTrack(new OrdnanceTrackEstimate(true, new Vec3d(-500, 1500, 3500), default, default));

        for (int step = 0; step < 120; step++)
        {
            SimWorld.AdvanceSteps(ref world, default, 1, Dt);
            OrdnanceGuidanceState g = world.OrdnanceGuidanceState;
            double mag = Math.Sqrt(g.TvcPitchRad * g.TvcPitchRad + g.TvcYawRad * g.TvcYawRad);
            Assert.True(mag <= tvcMax + 1e-12, $"TVC magnitude {mag:F6} exceeded TvcMaxRad={tvcMax:F6} at step {step}.");
        }
    }

    [Fact]
    public void FinHingeDeratingRoundTripsOmitsZeroAndRejectsInvalidInputs()
    {
        byte[] legacy = ConfigBaker.Bake(BuildGuidedYaml());
        byte[] explicitZero = ConfigBaker.Bake(BuildGuidedYaml(finHingeQRefPa: 0.0));
        Assert.Equal(legacy, explicitZero);
        Assert.Equal(-1, FindSectionPayloadOffset(legacy, 17));
        Assert.Equal(-1, FindSectionPayloadOffset(legacy, 19));

        const double QRefPa = 125_000.5;
        byte[] positive = ConfigBaker.Bake(BuildGuidedYaml(finHingeQRefPa: QRefPa));
        Assert.Equal(positive, ConfigBaker.Bake(BuildGuidedYaml(finHingeQRefPa: QRefPa)));
        // Hinge derating is not a section-17 capability: a positive hinge reference
        // alone emits section 19 and leaves section 17 absent.
        Assert.Equal(-1, FindSectionPayloadOffset(positive, 17));
        int offset = FindSectionPayloadOffset(positive, 19);
        Assert.True(offset > 0, "Expected optional ordnance fin hinge section 19.");
        int header = offset - SimDef.SectionHeaderSize;
        Assert.Equal((ushort)19, BinaryPrimitives.ReadUInt16LittleEndian(positive.AsSpan(header, 2)));
        Assert.Equal((ushort)0, BinaryPrimitives.ReadUInt16LittleEndian(positive.AsSpan(header + 2, 2)));
        Assert.Equal((ushort)1, BinaryPrimitives.ReadUInt16LittleEndian(positive.AsSpan(header + 4, 2)));
        Assert.Equal((ushort)0, BinaryPrimitives.ReadUInt16LittleEndian(positive.AsSpan(header + 6, 2)));
        Assert.Equal(8u, BinaryPrimitives.ReadUInt32LittleEndian(positive.AsSpan(header + 8, 4)));
        Assert.Equal(QRefPa, BinaryPrimitives.ReadDoubleLittleEndian(positive.AsSpan(offset, 8)));
        SimDefSet loaded = SimDef.Load(new Dictionary<string, ReadOnlyMemory<byte>>
        {
            ["ordnance.simdef"] = positive,
        });
        OrdnanceGuidanceDefinition guidance = loaded.Ordnances["ordnance.simdef"].Guidance!;
        Assert.Equal(QRefPa, guidance.FinHingeQRefPa);
        Assert.False(guidance.HasNonDefaultCapabilities);

        // Section 17 (when its capabilities are also non-default) precedes section 19.
        byte[] combined = ConfigBaker.Bake(BuildGuidedYaml(
            nominalClosingSpeedMps: 321.5,
            finHingeQRefPa: QRefPa));
        int capabilityOffset = FindSectionPayloadOffset(combined, 17);
        int hingeOffset = FindSectionPayloadOffset(combined, 19);
        Assert.True(capabilityOffset > 0);
        Assert.True(hingeOffset > capabilityOffset);
        OrdnanceGuidanceDefinition combinedGuidance = SimDef.Load(new Dictionary<string, ReadOnlyMemory<byte>>
        {
            ["ordnance.simdef"] = combined,
        }).Ordnances["ordnance.simdef"].Guidance!;
        Assert.Equal(321.5, combinedGuidance.NominalClosingSpeedMps);
        Assert.Equal(QRefPa, combinedGuidance.FinHingeQRefPa);

        foreach (double invalid in new[] { -1.0, double.NaN, double.PositiveInfinity, double.NegativeInfinity })
        {
            Assert.Throws<ArgumentOutOfRangeException>(() => new OrdnanceGuidanceDefinition(
                25.0, 80.0, 4.0, 2.0, 24.0, 10.0, 0.03, 6.0, 1.1, 0.35, 8.0, 0.2, 8.0, 1.3,
                400.0, 0.45, 6.0, 1.0471975511965976, 12.0, 5.0, finHingeQRefPa: invalid));
            Assert.Throws<InvalidDataException>(() => ConfigBaker.Bake(
                BuildGuidedYaml(finHingeQRefPa: invalid)));
            byte[] tamperedPayload = (byte[])positive.Clone();
            BinaryPrimitives.WriteDoubleLittleEndian(tamperedPayload.AsSpan(offset, 8), invalid);
            Assert.Throws<InvalidDataException>(() => SimDef.Load(new Dictionary<string, ReadOnlyMemory<byte>>
            {
                ["ordnance.simdef"] = tamperedPayload,
            }));
        }

        foreach ((int fieldOffset, ushort badValue) in new[] { (2, (ushort)1), (4, (ushort)2), (6, (ushort)1) })
        {
            byte[] tamperedHeader = (byte[])positive.Clone();
            BinaryPrimitives.WriteUInt16LittleEndian(tamperedHeader.AsSpan(header + fieldOffset, 2), badValue);
            Assert.Throws<InvalidDataException>(() => SimDef.Load(new Dictionary<string, ReadOnlyMemory<byte>>
            {
                ["ordnance.simdef"] = tamperedHeader,
            }));
        }

        // Declared length 7 with matching total pack length is rejected by the layout check.
        byte[] shortPayload = ((byte[])positive.Clone())[..^1];
        BinaryPrimitives.WriteUInt32LittleEndian(shortPayload.AsSpan(header + 8, 4), 7);
        BinaryPrimitives.WriteUInt32LittleEndian(shortPayload.AsSpan(16, 4), (uint)(shortPayload.Length - SimDef.HeaderSize));
        Assert.Throws<InvalidDataException>(() => SimDef.Load(new Dictionary<string, ReadOnlyMemory<byte>>
        {
            ["ordnance.simdef"] = shortPayload,
        }));

        // Section 19 requires guided ordnance and is corrupt on any other role.
        byte[] unguided = ConfigBaker.Bake(File.ReadAllText(
            Path.Combine(AppContext.BaseDirectory, "OrdnanceFixtures", "synthetic-ordnance.yaml")));
        Assert.Throws<InvalidDataException>(() => SimDef.Load(new Dictionary<string, ReadOnlyMemory<byte>>
        {
            ["ordnance.simdef"] = AppendFinHingeSection(unguided, 100_000.0),
        }));
        byte[] air = ConfigBaker.Bake(File.ReadAllText(
            Path.Combine(AppContext.BaseDirectory, "FlightFixtures", "air.yaml")));
        Assert.Throws<InvalidDataException>(() => SimDef.Load(new Dictionary<string, ReadOnlyMemory<byte>>
        {
            ["air.simdef"] = AppendFinHingeSection(air, 100_000.0),
        }));
    }

    [Fact]
    public void FinHingeDeratingLimitsThrowAndRateByLocalDynamicPressure()
    {
        const double QRefPa = 100_000.0;
        SimDefSet legacy = LoadGuidedAssets(finMaxRad: 0.35, tvcMaxRad: 0.0, hasMotor: false, finCnPerRad: 0.5);
        SimDefSet derated = LoadGuidedAssets(
            finMaxRad: 0.35, tvcMaxRad: 0.0, hasMotor: false, finCnPerRad: 0.5, finHingeQRefPa: QRefPa);
        Assert.Equal(0.0, legacy.Ordnances["ord.simdef"].Guidance!.FinHingeQRefPa);
        Assert.Equal(QRefPa, derated.Ordnances["ord.simdef"].Guidance!.FinHingeQRefPa);

        double legacyLowAltMax = MeasureFinResponse(legacy, new Vec3d(0, 0, 500), 0.0);
        double deratedLowAltMax = MeasureFinResponse(derated, new Vec3d(0, 0, 500), QRefPa);
        double deratedHighAltMax = MeasureFinResponse(derated, new Vec3d(0, 0, 15_000), QRefPa);

        // At 500 m MSL and 800 m/s the local dynamic pressure is huge relative to qRef,
        // so the available fin deflection collapses; at 15 km the thinner air keeps most
        // of the fin authority. Both derated cases are below the legacy throw envelope.
        Assert.True(legacyLowAltMax > 0.30, $"Legacy fin should reach near full throw (got {legacyLowAltMax:F4} rad).");
        Assert.True(deratedLowAltMax > 0.0 && deratedLowAltMax < legacyLowAltMax * 0.60,
            $"Low-altitude derated fin {deratedLowAltMax:F4} rad should be far below legacy {legacyLowAltMax:F4} rad.");
        Assert.True(deratedHighAltMax > deratedLowAltMax * 1.8,
            $"High-altitude fin {deratedHighAltMax:F4} rad should retain much more authority than low-altitude {deratedLowAltMax:F4} rad.");
        Assert.True(deratedHighAltMax < legacyLowAltMax * 0.90,
            $"Even at 15 km the thin-air derated fin {deratedHighAltMax:F4} rad should remain below legacy {legacyLowAltMax:F4} rad.");
    }

    [Fact]
    public void AngleOnlyPnAngleRateTracksInterceptCrossingTargetWithMeasuredAndNominalClosingSpeed()
    {
        foreach (bool measured in new[] { true, false })
        {
            double nominal = measured ? 0.0 : 500.0;
            SimDefSet assets = LoadGuidedAssets(
                hasMotor: true,
                terminalHz: 120.0,
                guidanceLaw: "angle_only_pn",
                handoffMode: "lobl_fov_only",
                nominalClosingSpeedMps: nominal);
            var initial = new OrdnanceState(
                new Vec3d(0, 0, 5000),
                new Vec3d(300, 0, 0),
                new Quatd(0, 0, 0, 1),
                default,
                0.0);
            SimWorld world = SimWorld.CreateOrdnance(Dt, 1, 4, 8, assets, "ord.simdef", "air.simdef", in initial);
            double minMiss = MeasureAngleRateMissDistance(
                ref world,
                new Vec3d(4000, 0, 5000),
                new Vec3d(0, 120, 0),
                feedMeasuredClosing: measured,
                stopWhenClosingNonPositive: measured,
                maxSteps: 1200);
            Assert.True(world.OrdnanceGuidanceState.GuidanceInitialized);
            Assert.False(world.OrdnanceGuidanceState.HobsLatched);
            double bound = measured ? 0.1 : 1.5;
            Assert.True(minMiss < bound, $"Expected angle-only PN miss < {bound:F1} m (measured={measured}), got {minMiss:F3} m.");
        }
    }

    [Fact]
    public void AngleOnlyPnAlsoInterceptsFromCartesianTracksWithoutApn()
    {
        SimDefSet assets = LoadGuidedAssets(
            hasMotor: true,
            terminalHz: 120.0,
            guidanceLaw: "angle_only_pn",
            handoffMode: "lobl_fov_only");
        var initial = new OrdnanceState(
            new Vec3d(0, 0, 5000),
            new Vec3d(300, 0, 0),
            new Quatd(0, 0, 0, 1),
            default,
            0.0);
        SimWorld world = SimWorld.CreateOrdnance(Dt, 2, 4, 8, assets, "ord.simdef", "air.simdef", in initial);
        double minMiss = MeasureMinimumMissDistance(
            ref world,
            new Vec3d(4000, 0, 5000),
            new Vec3d(0, 120, 0),
            default,
            maxSteps: 1200);
        Assert.True(world.OrdnanceGuidanceState.GuidanceInitialized);
        Assert.False(world.OrdnanceGuidanceState.HobsLatched);
        Assert.True(minMiss < 0.1, $"Expected Cartesian AngleOnlyPn miss < 0.1 m, got {minMiss:F3} m.");
    }

    [Fact]
    public void PnApnOnAngleRateTrackFallsBackToIdenticalAngleOnlyPnWithZeroApn()
    {
        SimDefSet pnApnAssets = LoadGuidedAssets(
            hasMotor: true,
            terminalHz: 120.0,
            handoffMode: "lobl_fov_only",
            nominalClosingSpeedMps: 500.0);
        SimDefSet angleOnlyAssets = LoadGuidedAssets(
            hasMotor: true,
            terminalHz: 120.0,
            guidanceLaw: "angle_only_pn",
            handoffMode: "lobl_fov_only",
            nominalClosingSpeedMps: 500.0);
        var initial = new OrdnanceState(
            new Vec3d(0, 0, 5000),
            new Vec3d(300, 0, 0),
            new Quatd(0, 0, 0, 1),
            default,
            0.0);
        SimWorld pnWorld = SimWorld.CreateOrdnance(Dt, 3, 4, 8, pnApnAssets, "ord.simdef", "air.simdef", in initial);
        SimWorld angleWorld = SimWorld.CreateOrdnance(Dt, 3, 4, 8, angleOnlyAssets, "ord.simdef", "air.simdef", in initial);
        OrdnanceTrackEstimate track = OrdnanceTrackEstimate.FromAngleRate(
            new Vec3d(1, 0, 0),
            new Vec3d(0, 0.05, 0),
            0.0);
        for (int step = 0; step < 60; step++)
        {
            pnWorld.SetOrdnanceTrack(track);
            angleWorld.SetOrdnanceTrack(track);
            SimWorld.AdvanceSteps(ref pnWorld, default, 1, Dt);
            SimWorld.AdvanceSteps(ref angleWorld, default, 1, Dt);
        }

        Assert.Equal(angleWorld.OrdnanceState, pnWorld.OrdnanceState);
        Assert.Equal(angleWorld.OrdnanceGuidanceState, pnWorld.OrdnanceGuidanceState);
    }

    [Fact]
    public void AngleRatePnTrackValidationRequiresPositiveClosingAndValidUnitAngleFields()
    {
        var initial = new OrdnanceState(
            new Vec3d(0, 0, 5000),
            new Vec3d(500, 0, 0),
            new Quatd(0, 0, 0, 1),
            default,
            0.0);
        var losDir = new Vec3d(1, 0, 0);
        foreach (string law in new[] { "pn_apn", "angle_only_pn" })
        {
            SimDefSet noFallbackAssets = LoadGuidedAssets(
                hasMotor: false,
                terminalHz: 120.0,
                guidanceLaw: law == "pn_apn" ? null : law,
                handoffMode: "lobl_fov_only");
            SimWorld world = SimWorld.CreateOrdnance(Dt, 4, 4, 8, noFallbackAssets, "ord.simdef", "air.simdef", in initial);
            Assert.Throws<ArgumentOutOfRangeException>(() =>
                world.SetOrdnanceTrack(OrdnanceTrackEstimate.FromAngleRate(losDir, default, 0.0)));
            Assert.Throws<ArgumentOutOfRangeException>(() =>
                world.SetOrdnanceTrack(OrdnanceTrackEstimate.FromAngleRate(losDir, default, -1.0)));
            world.SetOrdnanceTrack(OrdnanceTrackEstimate.FromAngleRate(losDir, default, 25.0));
            Assert.Throws<ArgumentOutOfRangeException>(() => world.SetOrdnanceTrack(
                new OrdnanceTrackEstimate(
                    true,
                    default,
                    default,
                    default,
                    OrdnanceTrackKind.AngleRateOnly,
                    new Vec3d(2, 0, 0),
                    default,
                    25.0)));
            Assert.Throws<ArgumentOutOfRangeException>(() => world.SetOrdnanceTrack(
                new OrdnanceTrackEstimate(
                    true,
                    default,
                    default,
                    default,
                    (OrdnanceTrackKind)9,
                    losDir,
                    default,
                    25.0)));
        }

        SimDefSet nominalFallbackAssets = LoadGuidedAssets(
            hasMotor: false,
            terminalHz: 120.0,
            guidanceLaw: "angle_only_pn",
            handoffMode: "lobl_fov_only",
            nominalClosingSpeedMps: 500.0);
        SimWorld fallback = SimWorld.CreateOrdnance(Dt, 4, 4, 8, nominalFallbackAssets, "ord.simdef", "air.simdef", in initial);
        fallback.SetOrdnanceTrack(OrdnanceTrackEstimate.FromAngleRate(losDir, default, 0.0));
        SimWorld.AdvanceSteps(ref fallback, default, 1, Dt);
        Assert.True(fallback.OrdnanceGuidanceState.GuidanceInitialized);
    }

    [Fact]
    public void PurePursuitTailChaseUsesOnlyLosDirectionWithZeroRangeClosingAndPnGain()
    {
        SimDefSet assets = LoadGuidedAssets(
            hasMotor: true,
            tvcMaxRad: 0.25,
            areaM2: 0.025,
            maxAccelMps2: 600.0,
            maxAoaRad: 0.60,
            terminalHz: 120.0,
            pnGain: 0.0,
            guidanceLaw: "pure_pursuit",
            handoffMode: "lobl_fov_only",
            aoaKp: 10.0);
        Assert.NotNull(assets.Ordnances["ord.simdef"].Guidance);
        Assert.Equal(0.0, assets.Ordnances["ord.simdef"].Guidance!.PnGain);
        var initial = new OrdnanceState(
            new Vec3d(0, 0, 5000),
            new Vec3d(300, 0, 0),
            new Quatd(0, 0, 0, 1),
            default,
            0.0);
        SimWorld world = SimWorld.CreateOrdnance(Dt, 9, 4, 8, assets, "ord.simdef", "air.simdef", in initial);
        double minMiss = MeasurePurePursuitMissDistance(
            ref world,
            new Vec3d(1200, 150, 5000),
            new Vec3d(100, 0, 0),
            maxSteps: 1500,
            out bool sawSteering,
            out Vec3d missVector);
        Assert.True(sawSteering, "Expected off-axis pure-pursuit tail chase to command a turn.");
        Assert.True(world.OrdnanceGuidanceState.GuidanceInitialized);
        Assert.False(world.OrdnanceGuidanceState.HobsLatched);
        // Pure pursuit steers the nose at the instantaneous LOS without lead or gravity compensation;
        // finite airframe/actuator lag leaves a bounded first-pass offset at this high closing speed.
        Assert.True(minMiss < 10.0,
            $"Expected pure-pursuit miss < 10 m, got {minMiss:F3} m at offset ({missVector.X:F3}, {missVector.Y:F3}, {missVector.Z:F3}).");
    }

    [Fact]
    public void NavigationSuiteGatesGravityCompensationOnZeroLosRateLevelFlight()
    {
        var initial = new OrdnanceState(
            new Vec3d(0, 0, 5000),
            new Vec3d(500, 0, 0),
            new Quatd(0, 0, 0, 1),
            default,
            0.0);
        OrdnanceTrackEstimate levelTrack = OrdnanceTrackEstimate.FromAngleRate(
            new Vec3d(1, 0, 0),
            default,
            500.0);

        SimDefSet noSuiteAssets = LoadGuidedAssets(
            hasMotor: false,
            terminalHz: 120.0,
            guidanceLaw: "angle_only_pn",
            handoffMode: "lobl_fov_only",
            nominalClosingSpeedMps: 500.0,
            navigationSuite: "none");
        SimWorld noSuite = SimWorld.CreateOrdnance(Dt, 1, 4, 8, noSuiteAssets, "ord.simdef", "air.simdef", in initial);
        noSuite.SetOrdnanceTrack(levelTrack);
        SimWorld.AdvanceSteps(ref noSuite, default, 1, Dt);
        Assert.True(noSuite.OrdnanceGuidanceState.GuidanceInitialized);
        Assert.Equal(0.0, noSuite.OrdnanceGuidanceState.CmdRatePitchRadps, 12);
        Assert.Equal(0.0, noSuite.OrdnanceGuidanceState.CmdRateYawRadps, 12);

        SimDefSet verticalAssets = LoadGuidedAssets(
            hasMotor: false,
            terminalHz: 120.0,
            guidanceLaw: "angle_only_pn",
            handoffMode: "lobl_fov_only",
            nominalClosingSpeedMps: 500.0,
            navigationSuite: "vertical_gyro");
        SimWorld vertical = SimWorld.CreateOrdnance(Dt, 1, 4, 8, verticalAssets, "ord.simdef", "air.simdef", in initial);
        vertical.SetOrdnanceTrack(levelTrack);
        SimWorld.AdvanceSteps(ref vertical, default, 1, Dt);
        Assert.True(vertical.OrdnanceGuidanceState.GuidanceInitialized);
        Assert.True(
            vertical.OrdnanceGuidanceState.CmdRatePitchRadps < -1e-3,
            $"Expected upward 1 g compensation to command negative pitch rate, got {vertical.OrdnanceGuidanceState.CmdRatePitchRadps:F6}.");
        Assert.Equal(0.0, vertical.OrdnanceGuidanceState.CmdRateYawRadps, 12);

        SimWorld.AdvanceSteps(ref noSuite, default, 12, Dt);
        SimWorld.AdvanceSteps(ref vertical, default, 12, Dt);
        Assert.True(noSuite.OrdnanceState.VelocityMps.Z < -0.5,
            $"Expected NavigationSuite.None to droop under gravity, got vz={noSuite.OrdnanceState.VelocityMps.Z:F4}.");
        Assert.True(noSuite.OrdnanceState.PositionM.Z < 5000.0 - 0.01,
            $"Expected physical altitude loss without gravity compensation, got z={noSuite.OrdnanceState.PositionM.Z:F4}.");
        Assert.True(vertical.OrdnanceState.VelocityMps.Z > noSuite.OrdnanceState.VelocityMps.Z,
            "Expected VerticalGyro gravity compensation to reduce downward velocity relative to None.");
    }

    [Fact]
    public void LoblFovOnlyRejectsOutsideConeTurnInWhileOmniscientHobsStillIntercepts()
    {
        const double tvcMax = 0.25;
        const double areaM2 = 0.025;
        const double maxAccel = 600.0;
        const double maxAoa = 0.60;
        var initial = new OrdnanceState(
            new Vec3d(0, 0, 1000),
            new Vec3d(150, 0, 0),
            new Quatd(0, 0, 0, 1),
            default,
            0.0);
        var targetPos = new Vec3d(-1500, 2598.08, 1000);

        SimDefSet loblAssets = LoadGuidedAssets(
            hasMotor: true,
            tvcMaxRad: tvcMax,
            areaM2: areaM2,
            maxAccelMps2: maxAccel,
            maxAoaRad: maxAoa,
            handoffMode: "lobl_fov_only");
        SimWorld lobl = SimWorld.CreateOrdnance(Dt, 1, 4, 8, loblAssets, "ord.simdef", "air.simdef", in initial);
        double initialDistance = Length(new Vec3d(
            targetPos.X - initial.PositionM.X,
            targetPos.Y - initial.PositionM.Y,
            targetPos.Z - initial.PositionM.Z));
        double minRange = double.PositiveInfinity;
        for (int step = 0; step < 120; step++)
        {
            lobl.SetOrdnanceTrack(new OrdnanceTrackEstimate(true, targetPos, default, default));
            SimWorld.AdvanceSteps(ref lobl, default, 1, Dt);
            Assert.Equal(0.0, lobl.OrdnanceGuidanceState.CmdRatePitchRadps, 12);
            Assert.Equal(0.0, lobl.OrdnanceGuidanceState.CmdRateYawRadps, 12);
            Assert.False(lobl.OrdnanceGuidanceState.HobsLatched);
            Vec3d w = lobl.OrdnanceState.PositionM;
            double distance = Length(new Vec3d(targetPos.X - w.X, targetPos.Y - w.Y, targetPos.Z - w.Z));
            minRange = Math.Min(minRange, distance);
            OrdnanceState loblState = lobl.OrdnanceState;
            Assert.True(OffBoresightRad(in loblState, targetPos) > loblAssets.Ordnances["ord.simdef"].Guidance!.HandoffConeRad);
        }

        Assert.True(minRange > initialDistance - 1.0,
            $"Expected LoblFovOnly outside-cone no-turn miss to stay near/beyond initial range {initialDistance:F1} m, got {minRange:F1} m.");

        SimDefSet hobsAssets = LoadGuidedAssets(
            hasMotor: true,
            tvcMaxRad: tvcMax,
            areaM2: areaM2,
            maxAccelMps2: maxAccel,
            maxAoaRad: maxAoa);
        SimWorld hobs = SimWorld.CreateOrdnance(Dt, 1, 4, 8, hobsAssets, "ord.simdef", "air.simdef", in initial);
        double minMiss = MeasureMinimumMissDistance(ref hobs, targetPos, default, default, maxSteps: 2400);
        Assert.True(hobs.OrdnanceGuidanceState.HobsLatched);
        Assert.True(minMiss < 0.13,
            $"Expected OmniscientHobs 120-degree swept CPA miss < 0.13 m, got {minMiss:F4} m.");
    }

    [Fact]
    public void ContinuousAnalogClockUpdatesEverySubstepAndStepsDeterministically()
    {
        SimDefSet assets = LoadGuidedAssets(
            hasMotor: false,
            terminalHz: 0.0,
            guidanceLaw: "angle_only_pn",
            handoffMode: "lobl_fov_only",
            nominalClosingSpeedMps: 500.0);
        OrdnanceGuidanceDefinition guidance = assets.Ordnances["ord.simdef"].Guidance!;
        Assert.Equal(0.0, guidance.TerminalHz);
        Assert.Equal(25.0, guidance.MidcourseHz);

        var initial = new OrdnanceState(
            new Vec3d(0, 0, 5000),
            new Vec3d(500, 0, 0),
            new Quatd(0, 0, 0, 1),
            default,
            0.0);
        SimWorld a = SimWorld.CreateOrdnance(Dt, 21, 4, 8, assets, "ord.simdef", "air.simdef", in initial);
        SimWorld b = SimWorld.CreateOrdnance(Dt, 21, 4, 8, assets, "ord.simdef", "air.simdef", in initial);
        var losDir = new Vec3d(1, 0, 0);
        for (int step = 0; step < 24; step++)
        {
            double omegaY = step % 2 == 0 ? 0.05 : -0.05;
            OrdnanceTrackEstimate track = OrdnanceTrackEstimate.FromAngleRate(
                losDir,
                new Vec3d(0, omegaY, 0),
                500.0);
            a.SetOrdnanceTrack(track);
            b.SetOrdnanceTrack(track);
            SimWorld.AdvanceSteps(ref a, default, 1, Dt);
            SimWorld.AdvanceSteps(ref b, default, 1, Dt);
            Assert.True(a.OrdnanceGuidanceState.GuidanceInitialized);
            Assert.Equal(0.0, a.OrdnanceGuidanceState.GuidanceElapsedS, 12);
            Assert.Equal(0.0, b.OrdnanceGuidanceState.GuidanceElapsedS, 12);
            double pitch = a.OrdnanceGuidanceState.CmdRatePitchRadps;
            Assert.True(Math.Abs(pitch) > 0.1,
                $"Expected continuous analog command response at step {step}, got pitch rate {pitch:F6}.");
            Assert.Equal(step % 2 == 0, pitch > 0.0);
        }

        byte[] hashA = new byte[32];
        byte[] hashB = new byte[32];
        SimWorld.ComputeStateHash(in a, hashA);
        SimWorld.ComputeStateHash(in b, hashB);
        Assert.Equal(hashA, hashB);
        Assert.Equal(a.OrdnanceState, b.OrdnanceState);
        Assert.Equal(a.OrdnanceGuidanceState, b.OrdnanceGuidanceState);
    }

    [Fact]
    public void LowRateMidcourseClockValidatesRoundTripsAndStepsDeterministically()
    {
        byte[] firstPack = ConfigBaker.Bake(BuildGuidedYaml(midcourseHz: 2.0));
        byte[] secondPack = ConfigBaker.Bake(BuildGuidedYaml(midcourseHz: 2.0));
        Assert.Equal(firstPack, secondPack);
        SimDefSet assets = LoadGuidedAssets(midcourseHz: 2.0);
        Assert.Equal(2.0, assets.Ordnances["ord.simdef"].Guidance!.MidcourseHz);
        Assert.Equal(80.0, assets.Ordnances["ord.simdef"].Guidance!.TerminalHz);

        var initial = new OrdnanceState(
            new Vec3d(0, 0, 5000),
            new Vec3d(500, 0, 0),
            new Quatd(0, 0, 0, 1),
            default,
            0.0);
        SimWorld a = SimWorld.CreateOrdnance(Dt, 22, 4, 8, assets, "ord.simdef", "air.simdef", in initial);
        SimWorld b = SimWorld.CreateOrdnance(Dt, 22, 4, 8, assets, "ord.simdef", "air.simdef", in initial);
        var track = new OrdnanceTrackEstimate(true, new Vec3d(5000, 0, 5000), default, default);
        for (int step = 0; step < 30; step++)
        {
            a.SetOrdnanceTrack(track);
            b.SetOrdnanceTrack(track);
            SimWorld.AdvanceSteps(ref a, default, 1, Dt);
            SimWorld.AdvanceSteps(ref b, default, 1, Dt);
        }

        double expectedElapsed = 29.0 * Dt;
        Assert.InRange(a.OrdnanceGuidanceState.GuidanceElapsedS, expectedElapsed - 1e-9, expectedElapsed + 1e-9);
        Assert.Equal(a.OrdnanceGuidanceState.GuidanceElapsedS, b.OrdnanceGuidanceState.GuidanceElapsedS);
        for (int step = 30; step < 120; step++)
        {
            a.SetOrdnanceTrack(track);
            b.SetOrdnanceTrack(track);
            SimWorld.AdvanceSteps(ref a, default, 1, Dt);
            SimWorld.AdvanceSteps(ref b, default, 1, Dt);
        }

        byte[] hashA = new byte[32];
        byte[] hashB = new byte[32];
        SimWorld.ComputeStateHash(in a, hashA);
        SimWorld.ComputeStateHash(in b, hashB);
        Assert.Equal(hashA, hashB);
        Assert.Equal(a.OrdnanceState, b.OrdnanceState);
        Assert.Equal(a.OrdnanceGuidanceState, b.OrdnanceGuidanceState);
    }

    [Theory]
    [InlineData(-0.001, 80.0)]
    [InlineData(240.001, 80.0)]
    [InlineData(25.0, -0.001)]
    [InlineData(25.0, 240.001)]
    public void GuidanceClocksRejectNegativeAndAbove240Hz(double midcourseHz, double terminalHz)
    {
        Assert.Throws<ArgumentOutOfRangeException>(() => new OrdnanceGuidanceDefinition(
            midcourseHz, terminalHz, 4.0, 2.0, 24.0, 10.0, 0.03, 6.0, 1.1, 0.35, 8.0, 0.2, 8.0, 1.3,
            400.0, 0.45, 6.0, 1.0471975511965976, 12.0, 5.0));
        Assert.Throws<InvalidDataException>(() => ConfigBaker.Bake(BuildGuidedYaml(
            midcourseHz: midcourseHz,
            terminalHz: terminalHz)));
    }

    [Fact]
    public void GuidanceClockBoundariesAndPnGainRulesValidateForDirectAndYamlInputs()
    {
        var maxClock = new OrdnanceGuidanceDefinition(
            240.0, 240.0, 4.0, 2.0, 24.0, 10.0, 0.03, 6.0, 1.1, 0.35, 8.0, 0.2, 8.0, 1.3,
            400.0, 0.45, 6.0, 1.0471975511965976, 12.0, 5.0);
        Assert.Equal(240.0, maxClock.MidcourseHz);
        Assert.Equal(240.0, maxClock.TerminalHz);
        SimDefSet boundaries = LoadGuidedAssets(midcourseHz: 0.0, terminalHz: 240.0);
        Assert.Equal(0.0, boundaries.Ordnances["ord.simdef"].Guidance!.MidcourseHz);
        Assert.Equal(240.0, boundaries.Ordnances["ord.simdef"].Guidance!.TerminalHz);

        Assert.Throws<ArgumentOutOfRangeException>(() => new OrdnanceGuidanceDefinition(
            25.0, 80.0, 0.0, 2.0, 24.0, 10.0, 0.03, 6.0, 1.1, 0.35, 8.0, 0.2, 8.0, 1.3,
            400.0, 0.45, 6.0, 1.0471975511965976, 12.0, 5.0));
        Assert.Throws<ArgumentOutOfRangeException>(() => new OrdnanceGuidanceDefinition(
            25.0, 80.0, 0.0, 2.0, 24.0, 10.0, 0.03, 6.0, 1.1, 0.35, 8.0, 0.2, 8.0, 1.3,
            400.0, 0.45, 6.0, 1.0471975511965976, 12.0, 5.0, guidanceLaw: OrdnanceGuidanceLaw.AngleOnlyPn));
        Assert.Throws<InvalidDataException>(() => ConfigBaker.Bake(BuildGuidedYaml(pnGain: 0.0)));
        Assert.Throws<InvalidDataException>(() => ConfigBaker.Bake(BuildGuidedYaml(
            pnGain: 0.0,
            guidanceLaw: "angle_only_pn")));
    }

    [Fact]
    public void ModularGuidanceCapabilitiesRoundTripAndRejectUnknownOrTamperedData()
    {
        string yaml = BuildGuidedYaml(
            midcourseHz: 2.0,
            terminalHz: 240.0,
            navigationSuite: "vertical_gyro",
            guidanceLaw: "angle_only_pn",
            handoffMode: "lobl_fov_only",
            nominalClosingSpeedMps: 321.5);
        byte[] pack = ConfigBaker.Bake(yaml);
        Assert.Equal(pack, ConfigBaker.Bake(yaml));
        SimDefSet loaded = SimDef.Load(new Dictionary<string, ReadOnlyMemory<byte>>
        {
            ["ordnance.simdef"] = pack,
        });
        OrdnanceGuidanceDefinition guidance = loaded.Ordnances["ordnance.simdef"].Guidance!;
        Assert.Equal(2.0, guidance.MidcourseHz);
        Assert.Equal(240.0, guidance.TerminalHz);
        Assert.Equal(OrdnanceNavigationSuite.VerticalGyro, guidance.NavigationSuite);
        Assert.Equal(OrdnanceGuidanceLaw.AngleOnlyPn, guidance.GuidanceLaw);
        Assert.Equal(OrdnanceHandoffMode.LoblFovOnly, guidance.HandoffMode);
        Assert.Equal(321.5, guidance.NominalClosingSpeedMps);

        int extensionOffset = FindSectionPayloadOffset(pack, 17);
        Assert.True(extensionOffset > 0, "Expected optional ordnance guidance capability section 17.");
        Assert.Equal(12u, BinaryPrimitives.ReadUInt32LittleEndian(pack.AsSpan(extensionOffset - 4, 4)));
        Assert.Equal((byte)OrdnanceNavigationSuite.VerticalGyro, pack[extensionOffset]);
        Assert.Equal((byte)OrdnanceGuidanceLaw.AngleOnlyPn, pack[extensionOffset + 1]);
        Assert.Equal((byte)OrdnanceHandoffMode.LoblFovOnly, pack[extensionOffset + 2]);
        Assert.Equal(0, pack[extensionOffset + 3]);
        Assert.Equal(321.5, BinaryPrimitives.ReadDoubleLittleEndian(pack.AsSpan(extensionOffset + 4, 8)));

        foreach ((int offset, byte value) in new[] { (0, (byte)4), (1, (byte)3), (2, (byte)2), (3, (byte)1) })
        {
            byte[] tampered = (byte[])pack.Clone();
            tampered[extensionOffset + offset] = value;
            Assert.Throws<InvalidDataException>(() => SimDef.Load(new Dictionary<string, ReadOnlyMemory<byte>>
            {
                ["ordnance.simdef"] = tampered,
            }));
        }

        foreach (double badNominal in new[] { double.NaN, -1.0 })
        {
            byte[] tampered = (byte[])pack.Clone();
            BinaryPrimitives.WriteDoubleLittleEndian(tampered.AsSpan(extensionOffset + 4, 8), badNominal);
            Assert.Throws<InvalidDataException>(() => SimDef.Load(new Dictionary<string, ReadOnlyMemory<byte>>
            {
                ["ordnance.simdef"] = tampered,
            }));
        }

        Assert.Throws<InvalidDataException>(() => ConfigBaker.Bake(
            BuildGuidedYaml(guidanceLaw: "not_a_guidance_law")));
        Assert.Throws<InvalidDataException>(() => ConfigBaker.Bake(
            BuildGuidedYaml(navigationSuite: "not_a_navigation_suite")));
        Assert.Throws<InvalidDataException>(() => ConfigBaker.Bake(
            BuildGuidedYaml(handoffMode: "not_a_handoff_mode")));
        Assert.Throws<InvalidDataException>(() => ConfigBaker.Bake(
            BuildGuidedYaml(nominalClosingSpeedMps: -1.0)));
        Assert.Throws<InvalidDataException>(() => ConfigBaker.Bake(
            BuildGuidedYaml() + "\n  unknown_guidance_key: 1"));
        Assert.Throws<ArgumentOutOfRangeException>(() => new OrdnanceGuidanceDefinition(
            25.0, 80.0, 4.0, 2.0, 24.0, 10.0, 0.03, 6.0, 1.1, 0.35, 8.0, 0.2, 8.0, 1.3,
            400.0, 0.45, 6.0, 1.0471975511965976, 12.0, 5.0,
            navigationSuite: (OrdnanceNavigationSuite)4));
        Assert.Throws<ArgumentOutOfRangeException>(() => new OrdnanceGuidanceDefinition(
            25.0, 80.0, 4.0, 2.0, 24.0, 10.0, 0.03, 6.0, 1.1, 0.35, 8.0, 0.2, 8.0, 1.3,
            400.0, 0.45, 6.0, 1.0471975511965976, 12.0, 5.0,
            guidanceLaw: (OrdnanceGuidanceLaw)3));
        Assert.Throws<ArgumentOutOfRangeException>(() => new OrdnanceGuidanceDefinition(
            25.0, 80.0, 4.0, 2.0, 24.0, 10.0, 0.03, 6.0, 1.1, 0.35, 8.0, 0.2, 8.0, 1.3,
            400.0, 0.45, 6.0, 1.0471975511965976, 12.0, 5.0,
            handoffMode: (OrdnanceHandoffMode)2));

        byte[] unguided = ConfigBaker.Bake(File.ReadAllText(
            Path.Combine(AppContext.BaseDirectory, "OrdnanceFixtures", "synthetic-ordnance.yaml")));
        Assert.Equal(-1, FindSectionPayloadOffset(unguided, 17));
        byte[] withOrphan = AppendGuidanceCapabilitiesSection(unguided);
        Assert.Throws<InvalidDataException>(() => SimDef.Load(new Dictionary<string, ReadOnlyMemory<byte>>
        {
            ["ordnance.simdef"] = withOrphan,
        }));
    }

    [Fact]
    public void LegacyGuidancePackAndStateHashRemainByteIdentical()
    {
        byte[] legacyPack = ConfigBaker.Bake(BuildGuidedYaml());
        Assert.Equal(
            "72D7C8D6D64722BA114DA67939E669541862A3324B96E332F28EF276DCDFEED5",
            Convert.ToHexString(SHA256.HashData(legacyPack)));
        Assert.Equal(-1, FindSectionPayloadOffset(legacyPack, 17));

        SimDefSet assets = LoadGuidedAssets(hasMotor: true);
        var initial = new OrdnanceState(
            new Vec3d(0, 0, 5000),
            new Vec3d(300, 0, 0),
            new Quatd(0, 0, 0, 1),
            default,
            0.0);
        SimWorld world = SimWorld.CreateOrdnance(Dt, 42, 4, 8, assets, "ord.simdef", "air.simdef", in initial);
        for (int i = 0; i < 120; i++)
        {
            world.SetOrdnanceTrack(new OrdnanceTrackEstimate(
                true,
                new Vec3d(3000 - (4 * i), 400 + (0.4 * i), 5000),
                new Vec3d(0, 50, 0),
                default));
            SimWorld.AdvanceSteps(ref world, default, 1, Dt);
        }

        byte[] digest = new byte[32];
        SimWorld.ComputeStateHash(in world, digest);
        Assert.Equal("48863ADA653988C4C6A02D867B98D9CC009EA5AC0C7601BFE52DAC9CC4514291", Convert.ToHexString(digest));
        Assert.Equal(
            new Vec3d(374.0649188946568, 14.041567413747586, 4998.340599998359),
            world.OrdnanceState.PositionM);
    }

    [Fact]
    public void AngleRateTrackCopySnapshotCloneAndHashIncludeAllNewFields()
    {
        SimDefSet assets = LoadGuidedAssets(
            hasMotor: false,
            terminalHz: 120.0,
            guidanceLaw: "angle_only_pn",
            handoffMode: "lobl_fov_only",
            nominalClosingSpeedMps: 500.0);
        var initial = new OrdnanceState(
            new Vec3d(0, 0, 5000),
            new Vec3d(500, 0, 0),
            new Quatd(0, 0, 0, 1),
            default,
            0.0);
        SimWorld world = SimWorld.CreateOrdnance(Dt, 31, 4, 8, assets, "ord.simdef", "air.simdef", in initial);
        var losDir = new Vec3d(0.6, 0.8, 0);
        var losRate = new Vec3d(0, 0.01, -0.02);
        OrdnanceTrackEstimate track = OrdnanceTrackEstimate.FromAngleRate(losDir, losRate, 350.0);
        world.SetOrdnanceTrack(track);
        SimWorld scratch = SimWorld.CreateOrdnance(Dt, 0, 4, 8, assets, "ord.simdef", "air.simdef", in initial);
        SimWorld.CloneForScratch(in world, ref scratch);
        Assert.Equal(track, scratch.OrdnanceTrack);
        byte[] beforeLive = new byte[32];
        byte[] beforeScratch = new byte[32];
        SimWorld.ComputeStateHash(in world, beforeLive);
        SimWorld.ComputeStateHash(in scratch, beforeScratch);
        Assert.Equal(beforeLive, beforeScratch);

        SimSnapshot snapshot = SimWorld.CaptureSnapshot(in world);
        SimWorld.AdvanceSteps(ref scratch, default, 30, Dt);
        byte[] afterScratch = new byte[32];
        SimWorld.ComputeStateHash(in world, afterScratch);
        Assert.Equal(beforeLive, afterScratch);
        Assert.True(SimWorld.TryRestoreSnapshot(in snapshot, ref scratch));
        Assert.Equal(track, scratch.OrdnanceTrack);
        SimWorld.AdvanceSteps(ref world, default, 30, Dt);
        SimWorld.AdvanceSteps(ref scratch, default, 30, Dt);
        byte[] finalLive = new byte[32];
        byte[] finalScratch = new byte[32];
        SimWorld.ComputeStateHash(in world, finalLive);
        SimWorld.ComputeStateHash(in scratch, finalScratch);
        Assert.Equal(finalLive, finalScratch);

        OrdnanceTrackEstimate[] variants =
        [
            new OrdnanceTrackEstimate(true, default, default, default, OrdnanceTrackKind.Cartesian3D, losDir, losRate, 350.0),
            track with { LosDirWorld = new Vec3d(0.8, 0.6, 0) },
            track with { LosRateRadpsWorld = new Vec3d(0, 0.03, -0.02) },
            track with { ClosingSpeedMps = 450.0 },
        ];
        string[] fields = ["Kind", "LosDirWorld", "LosRateRadpsWorld", "ClosingSpeedMps"];
        for (int i = 0; i < variants.Length; i++)
        {
            world.SetOrdnanceTrack(variants[i]);
            byte[] variantHash = new byte[32];
            SimWorld.ComputeStateHash(in world, variantHash);
            Assert.False(finalLive.AsSpan().SequenceEqual(variantHash),
                $"Expected {fields[i]} to contribute to ComputeStateHash.");
        }
    }

    [Fact]
    public void MultiBodyAngleRateTrackCopyCloneAndHashParity()
    {
        SimDefSet assets = LoadGuidedAssets(
            hasMotor: false,
            terminalHz: 120.0,
            guidanceLaw: "angle_only_pn",
            handoffMode: "lobl_fov_only",
            nominalClosingSpeedMps: 500.0);
        SimWorld world = SimWorld.CreateMultiBody(Dt, 32UL, 8, 32, assets.ConfigSetHash);
        var initial = new OrdnanceState(
            new Vec3d(0, 0, 5000),
            new Vec3d(500, 0, 0),
            new Quatd(0, 0, 0, 1),
            default,
            0.0);
        EntityHandle missile = world.SpawnOrdnance(assets, "ord.simdef", "air.simdef", in initial);
        OrdnanceTrackEstimate track = OrdnanceTrackEstimate.FromAngleRate(
            new Vec3d(0.6, 0.8, 0),
            new Vec3d(0, 0.01, -0.02),
            350.0);
        world.SetOrdnanceTrack(missile, track);
        SimWorld scratch = SimWorld.CreateMultiBody(Dt, 0UL, 8, 32, assets.ConfigSetHash);
        SimWorld.CloneForScratch(in world, ref scratch);
        Assert.Equal(track, scratch.GetOrdnanceTrackForTest(missile));
        byte[] beforeLive = new byte[32];
        byte[] beforeScratch = new byte[32];
        SimWorld.ComputeStateHash(in world, beforeLive);
        SimWorld.ComputeStateHash(in scratch, beforeScratch);
        Assert.Equal(beforeLive, beforeScratch);
        SimWorld.AdvanceSteps(ref scratch, default, 12, Dt);
        byte[] afterScratch = new byte[32];
        SimWorld.ComputeStateHash(in world, afterScratch);
        Assert.Equal(beforeLive, afterScratch);
        SimWorld.AdvanceSteps(ref world, default, 12, Dt);
        byte[] afterLive = new byte[32];
        SimWorld.ComputeStateHash(in scratch, afterScratch);
        SimWorld.ComputeStateHash(in world, afterLive);
        Assert.Equal(afterLive, afterScratch);
    }

    [Fact]
    public void AngleRateGuidanceWarmedSteppingHasZeroAllocationAndZeroGen0()
    {
        SimDefSet assets = LoadGuidedAssets(
            hasMotor: false,
            terminalHz: 0.0,
            guidanceLaw: "angle_only_pn",
            handoffMode: "lobl_fov_only",
            nominalClosingSpeedMps: 500.0);
        var initial = new OrdnanceState(
            new Vec3d(0, 0, 5000),
            new Vec3d(500, 0, 0),
            new Quatd(0, 0, 0, 1),
            default,
            0.0);
        SimWorld world = SimWorld.CreateOrdnance(Dt, 33, 4, 8, assets, "ord.simdef", "air.simdef", in initial);
        world.SetOrdnanceTrack(OrdnanceTrackEstimate.FromAngleRate(
            new Vec3d(1, 0, 0),
            new Vec3d(0, 0.02, 0),
            500.0));
        SimWorld.AdvanceSteps(ref world, default, 20, Dt);
        int gen0Before = GC.CollectionCount(0);
        long allocBefore = GC.GetAllocatedBytesForCurrentThread();
        SimWorld.AdvanceSteps(ref world, default, 120, Dt);
        long allocated = GC.GetAllocatedBytesForCurrentThread() - allocBefore;
        int gen0After = GC.CollectionCount(0);
        Assert.Equal(0L, allocated);
        Assert.Equal(gen0Before, gen0After);
    }

#if SIM_INVARIANTS
    [Fact]
    public void InvariantSweepRejectsNonfiniteOrNonUnitAngleRateTrackFields()
    {
        SimDefSet assets = LoadGuidedAssets(
            hasMotor: false,
            terminalHz: 0.0,
            guidanceLaw: "angle_only_pn",
            handoffMode: "lobl_fov_only",
            nominalClosingSpeedMps: 500.0);
        var initial = new OrdnanceState(
            new Vec3d(0, 0, 5000),
            new Vec3d(500, 0, 0),
            new Quatd(0, 0, 0, 1),
            default,
            0.0);
        SimWorld world = SimWorld.CreateOrdnance(Dt, 34, 4, 8, assets, "ord.simdef", "air.simdef", in initial);
        OrdnanceTrackEstimate valid = OrdnanceTrackEstimate.FromAngleRate(
            new Vec3d(1, 0, 0),
            new Vec3d(0, 0.02, 0),
            500.0);
        world.SetOrdnanceTrack(valid);
        SimWorld.AdvanceSteps(ref world, default, 1, Dt);

        OrdnanceTrackEstimate[] invalid =
        [
            valid with { LosDirWorld = new Vec3d(double.NaN, 0, 0) },
            valid with { LosDirWorld = new Vec3d(2, 0, 0) },
            valid with { LosRateRadpsWorld = new Vec3d(0, double.PositiveInfinity, 0) },
            valid with { ClosingSpeedMps = double.NaN },
            valid with { ClosingSpeedMps = double.NegativeInfinity },
            valid with { Kind = (OrdnanceTrackKind)7 },
        ];
        for (int i = 0; i < invalid.Length; i++)
        {
            world.SetOrdnanceTrackForTest(invalid[i]);
            Assert.Throws<InvalidOperationException>(() => world.FlushLifecycleAndLogForTest());
        }
    }

    [Fact]
    public void MultiBodyInvariantSweepRejectsNonfiniteOrNonUnitAngleRateTrackFields()
    {
        SimDefSet assets = LoadGuidedAssets(
            hasMotor: false,
            terminalHz: 0.0,
            guidanceLaw: "angle_only_pn",
            handoffMode: "lobl_fov_only",
            nominalClosingSpeedMps: 500.0);
        SimWorld world = SimWorld.CreateMultiBody(Dt, 35UL, 8, 32, assets.ConfigSetHash);
        var initial = new OrdnanceState(
            new Vec3d(0, 0, 5000),
            new Vec3d(500, 0, 0),
            new Quatd(0, 0, 0, 1),
            default,
            0.0);
        EntityHandle missile = world.SpawnOrdnance(assets, "ord.simdef", "air.simdef", in initial);
        OrdnanceTrackEstimate valid = OrdnanceTrackEstimate.FromAngleRate(
            new Vec3d(1, 0, 0),
            new Vec3d(0, 0.02, 0),
            500.0);
        world.SetOrdnanceTrack(missile, valid);
        SimWorld.AdvanceSteps(ref world, default, 1, Dt);

        OrdnanceTrackEstimate[] invalid =
        [
            valid with { LosDirWorld = new Vec3d(double.PositiveInfinity, 0, 0) },
            valid with { LosDirWorld = new Vec3d(0, 2, 0) },
            valid with { LosRateRadpsWorld = new Vec3d(double.NaN, 0, 0) },
            valid with { ClosingSpeedMps = double.PositiveInfinity },
            valid with { Kind = (OrdnanceTrackKind)7 },
        ];
        for (int i = 0; i < invalid.Length; i++)
        {
            world.SetOrdnanceTrackForTest(missile, invalid[i]);
            Assert.Throws<InvalidOperationException>(() => world.FlushLifecycleAndLogForTest());
        }
    }

    [Fact]
    public void InvariantSweepRejectsZeroClosureAngleRatePnTrackWithoutNominalFallback()
    {
        SimDefSet assets = LoadGuidedAssets(
            hasMotor: false,
            terminalHz: 0.0,
            guidanceLaw: "angle_only_pn",
            handoffMode: "lobl_fov_only");
        var initial = new OrdnanceState(
            new Vec3d(0, 0, 5000),
            new Vec3d(500, 0, 0),
            new Quatd(0, 0, 0, 1),
            default,
            0.0);
        SimWorld world = SimWorld.CreateOrdnance(Dt, 36, 4, 8, assets, "ord.simdef", "air.simdef", in initial);
        OrdnanceTrackEstimate zeroClosure = OrdnanceTrackEstimate.FromAngleRate(
            new Vec3d(1, 0, 0),
            new Vec3d(0, 0.02, 0),
            0.0);
        Assert.Throws<ArgumentOutOfRangeException>(() => world.SetOrdnanceTrack(zeroClosure));
        world.SetOrdnanceTrackForTest(zeroClosure);
        Assert.Throws<InvalidOperationException>(() => world.FlushLifecycleAndLogForTest());
        world.SetOrdnanceTrackForTest(zeroClosure with { ClosingSpeedMps = -10.0 });
        Assert.Throws<InvalidOperationException>(() => world.FlushLifecycleAndLogForTest());
    }

    [Fact]
    public void MultiBodyInvariantSweepRejectsZeroClosureAngleRatePnTrackWithoutNominalFallback()
    {
        SimDefSet assets = LoadGuidedAssets(
            hasMotor: false,
            terminalHz: 0.0,
            guidanceLaw: "angle_only_pn",
            handoffMode: "lobl_fov_only");
        SimWorld world = SimWorld.CreateMultiBody(Dt, 37UL, 8, 32, assets.ConfigSetHash);
        var initial = new OrdnanceState(
            new Vec3d(0, 0, 5000),
            new Vec3d(500, 0, 0),
            new Quatd(0, 0, 0, 1),
            default,
            0.0);
        EntityHandle missile = world.SpawnOrdnance(assets, "ord.simdef", "air.simdef", in initial);
        OrdnanceTrackEstimate zeroClosure = OrdnanceTrackEstimate.FromAngleRate(
            new Vec3d(1, 0, 0),
            new Vec3d(0, 0.02, 0),
            0.0);
        Assert.Throws<ArgumentOutOfRangeException>(() => world.SetOrdnanceTrack(missile, zeroClosure));
        world.SetOrdnanceTrackForTest(missile, zeroClosure);
        Assert.Throws<InvalidOperationException>(() => world.FlushLifecycleAndLogForTest());
        world.SetOrdnanceTrackForTest(missile, zeroClosure with { ClosingSpeedMps = -10.0 });
        Assert.Throws<InvalidOperationException>(() => world.FlushLifecycleAndLogForTest());
    }
#endif

    private static double MeasureAngleRateMissDistance(
        ref SimWorld world,
        Vec3d targetPos,
        Vec3d targetVel,
        bool feedMeasuredClosing,
        bool stopWhenClosingNonPositive,
        int maxSteps)
    {
        double minMiss = double.PositiveInfinity;
        for (int i = 0; i < maxSteps; i++)
        {
            OrdnanceState missile = world.OrdnanceState;
            Vec3d relativePosition = SubtractVec(targetPos, missile.PositionM);
            double range = Length(relativePosition);
            Vec3d relativeVelocity = SubtractVec(targetVel, missile.VelocityMps);
            Vec3d losDir = range > 1e-9 ? ScaleVec(relativePosition, 1.0 / range) : new Vec3d(1, 0, 0);
            Vec3d losRate = range > 1e-9
                ? ScaleVec(CrossVec(relativePosition, relativeVelocity), 1.0 / (range * range))
                : default;
            double closing = range > 1e-9 ? -DotVec(losDir, relativeVelocity) : 0.0;
            if (stopWhenClosingNonPositive && closing <= 0.0)
            {
                break;
            }

            world.SetOrdnanceTrack(OrdnanceTrackEstimate.FromAngleRate(
                losDir,
                losRate,
                feedMeasuredClosing ? closing : 0.0));
            Vec3d w0 = missile.PositionM;
            Vec3d t0 = targetPos;
            double tStart = missile.FlightTimeS;
            SimWorld.AdvanceSteps(ref world, default, 1, Dt);
            Vec3d w1 = world.OrdnanceState.PositionM;
            targetPos = new Vec3d(
                targetPos.X + (targetVel.X * Dt),
                targetPos.Y + (targetVel.Y * Dt),
                targetPos.Z + (targetVel.Z * Dt));
            SweptCpaResult cpa = TerminalLethality.ComputeSweptCpa(w0, w1, t0, targetPos, tStart, Dt);
            if (cpa.MissDistanceM < minMiss)
            {
                minMiss = cpa.MissDistanceM;
            }
        }

        return minMiss;
    }

    private static double MeasurePurePursuitMissDistance(
        ref SimWorld world,
        Vec3d targetPos,
        Vec3d targetVel,
        int maxSteps,
        out bool sawSteering,
        out Vec3d missVector)
    {
        double minMiss = double.PositiveInfinity;
        sawSteering = false;
        missVector = default;
        for (int i = 0; i < maxSteps; i++)
        {
            OrdnanceState missile = world.OrdnanceState;
            Vec3d relativePosition = SubtractVec(targetPos, missile.PositionM);
            double range = Length(relativePosition);
            Vec3d losDir = range > 1e-9 ? ScaleVec(relativePosition, 1.0 / range) : new Vec3d(1, 0, 0);
            world.SetOrdnanceTrack(OrdnanceTrackEstimate.FromAngleRate(losDir, default, 0.0));
            Vec3d w0 = missile.PositionM;
            Vec3d t0 = targetPos;
            double tStart = missile.FlightTimeS;
            SimWorld.AdvanceSteps(ref world, default, 1, Dt);
            OrdnanceGuidanceState guidance = world.OrdnanceGuidanceState;
            if (Math.Abs(guidance.CmdRatePitchRadps) > 1e-4 || Math.Abs(guidance.CmdRateYawRadps) > 1e-4)
            {
                sawSteering = true;
            }

            Vec3d w1 = world.OrdnanceState.PositionM;
            targetPos = new Vec3d(
                targetPos.X + (targetVel.X * Dt),
                targetPos.Y + (targetVel.Y * Dt),
                targetPos.Z + (targetVel.Z * Dt));
            SweptCpaResult cpa = TerminalLethality.ComputeSweptCpa(w0, w1, t0, targetPos, tStart, Dt);
            if (cpa.MissDistanceM < minMiss)
            {
                minMiss = cpa.MissDistanceM;
                missVector = SubtractVec(cpa.TargetCpaM, cpa.WeaponCpaM);
            }
        }

        return minMiss;
    }

    private static Vec3d CrossVec(Vec3d a, Vec3d b) => new(
        (a.Y * b.Z) - (a.Z * b.Y),
        (a.Z * b.X) - (a.X * b.Z),
        (a.X * b.Y) - (a.Y * b.X));

    private static double DotVec(Vec3d a, Vec3d b) => (a.X * b.X) + (a.Y * b.Y) + (a.Z * b.Z);

    private static Vec3d SubtractVec(Vec3d a, Vec3d b) => new(a.X - b.X, a.Y - b.Y, a.Z - b.Z);

    private static Vec3d ScaleVec(Vec3d v, double scale) => new(v.X * scale, v.Y * scale, v.Z * scale);

    private static int FindSectionPayloadOffset(byte[] pack, ushort sectionId)
    {
        ushort count = BinaryPrimitives.ReadUInt16LittleEndian(pack.AsSpan(14, 2));
        int offset = SimDef.HeaderSize;
        for (int i = 0; i < count; i++)
        {
            ushort id = BinaryPrimitives.ReadUInt16LittleEndian(pack.AsSpan(offset, 2));
            uint length = BinaryPrimitives.ReadUInt32LittleEndian(pack.AsSpan(offset + 8, 4));
            if (id == sectionId)
            {
                return offset + SimDef.SectionHeaderSize;
            }

            offset += SimDef.SectionHeaderSize + checked((int)length);
        }

        return -1;
    }

    private static byte[] AppendGuidanceCapabilitiesSection(byte[] pack)
    {
        const int SectionBytes = SimDef.SectionHeaderSize + 4 + sizeof(double);
        byte[] result = new byte[pack.Length + SectionBytes];
        pack.CopyTo(result, 0);
        int offset = pack.Length;
        BinaryPrimitives.WriteUInt16LittleEndian(result.AsSpan(offset, 2), 17);
        BinaryPrimitives.WriteUInt16LittleEndian(result.AsSpan(offset + 2, 2), 0);
        BinaryPrimitives.WriteUInt16LittleEndian(result.AsSpan(offset + 4, 2), 1);
        BinaryPrimitives.WriteUInt16LittleEndian(result.AsSpan(offset + 6, 2), 0);
        BinaryPrimitives.WriteUInt32LittleEndian(result.AsSpan(offset + 8, 4), 12);
        result[offset + SimDef.SectionHeaderSize] = (byte)OrdnanceNavigationSuite.VerticalGyro;
        result[offset + SimDef.SectionHeaderSize + 1] = (byte)OrdnanceGuidanceLaw.AngleOnlyPn;
        result[offset + SimDef.SectionHeaderSize + 2] = (byte)OrdnanceHandoffMode.LoblFovOnly;
        result[offset + SimDef.SectionHeaderSize + 3] = 0;
        BinaryPrimitives.WriteDoubleLittleEndian(result.AsSpan(offset + SimDef.SectionHeaderSize + 4, 8), 300.0);
        ushort count = BinaryPrimitives.ReadUInt16LittleEndian(pack.AsSpan(14, 2));
        BinaryPrimitives.WriteUInt16LittleEndian(result.AsSpan(14, 2), (ushort)(count + 1));
        BinaryPrimitives.WriteUInt32LittleEndian(
            result.AsSpan(16, 4),
            checked((uint)(result.Length - SimDef.HeaderSize)));
        return result;
    }

    private static byte[] AppendFinHingeSection(byte[] pack, double qRefPa)
    {
        const int SectionBytes = SimDef.SectionHeaderSize + sizeof(double);
        byte[] result = new byte[pack.Length + SectionBytes];
        pack.CopyTo(result, 0);
        int offset = pack.Length;
        BinaryPrimitives.WriteUInt16LittleEndian(result.AsSpan(offset, 2), 19);
        BinaryPrimitives.WriteUInt16LittleEndian(result.AsSpan(offset + 2, 2), 0);
        BinaryPrimitives.WriteUInt16LittleEndian(result.AsSpan(offset + 4, 2), 1);
        BinaryPrimitives.WriteUInt16LittleEndian(result.AsSpan(offset + 6, 2), 0);
        BinaryPrimitives.WriteUInt32LittleEndian(result.AsSpan(offset + 8, 4), sizeof(double));
        BinaryPrimitives.WriteDoubleLittleEndian(result.AsSpan(offset + SimDef.SectionHeaderSize, 8), qRefPa);
        ushort count = BinaryPrimitives.ReadUInt16LittleEndian(pack.AsSpan(14, 2));
        BinaryPrimitives.WriteUInt16LittleEndian(result.AsSpan(14, 2), (ushort)(count + 1));
        BinaryPrimitives.WriteUInt32LittleEndian(
            result.AsSpan(16, 4),
            checked((uint)(result.Length - SimDef.HeaderSize)));
        return result;
    }

    private static double MeasureFinResponse(SimDefSet assets, Vec3d initialPosM, double qRefPa)
    {
        OrdnanceGuidanceDefinition guidance = assets.Ordnances["ord.simdef"].Guidance!;
        var initial = new OrdnanceState(
            initialPosM,
            new Vec3d(800, 0, 0),
            new Quatd(0, 0, 0, 1),
            default,
            0.0);
        SimWorld world = SimWorld.CreateOrdnance(Dt, 11, 4, 8, assets, "ord.simdef", "air.simdef", in initial);
        world.SetOrdnanceTrack(new OrdnanceTrackEstimate(
            true,
            new Vec3d(initialPosM.X + 5000.0, initialPosM.Y + 1800.0, initialPosM.Z),
            default,
            default));
        AtmosphereService atmosphere = assets.Atmospheres["air.simdef"];
        double maxFinRad = 0.0;
        for (int step = 0; step < 36; step++)
        {
            OrdnanceState before = world.OrdnanceState;
            double previousPitch = world.OrdnanceGuidanceState.FinPitchRad;
            double previousYaw = world.OrdnanceGuidanceState.FinYawRad;
            AtmosphereSample air = atmosphere.Sample(before.PositionM, before.FlightTimeS);
            Vec3d relWind = new(
                before.VelocityMps.X - air.WindMps.X,
                before.VelocityMps.Y - air.WindMps.Y,
                before.VelocityMps.Z - air.WindMps.Z);
            double speed = Length(relWind);
            double qBar = 0.5 * air.DensityKgM3 * speed * speed;
            SimWorld.AdvanceSteps(ref world, default, 1, Dt);
            OrdnanceGuidanceState next = world.OrdnanceGuidanceState;
            double finMagnitude = Math.Sqrt(
                (next.FinPitchRad * next.FinPitchRad) + (next.FinYawRad * next.FinYawRad));
            maxFinRad = Math.Max(maxFinRad, finMagnitude);
            if (qRefPa > 0.0)
            {
                double scale = 1.0 / (1.0 + (qBar / qRefPa));
                double allowedMaxRad = guidance.FinMaxRad * scale;
                double allowedStepRad = guidance.FinRateRadps * scale * Dt;
                Assert.True(finMagnitude <= allowedMaxRad + 1e-10,
                    $"step {step} at q={qBar:F0} Pa: fin magnitude {finMagnitude:F6} rad exceeded derated limit {allowedMaxRad:F6} rad.");
                Assert.True(Math.Abs(next.FinPitchRad - previousPitch) <= allowedStepRad + 1e-10,
                    $"step {step}: pitch fin slew exceeded derated step limit {allowedStepRad:F6} rad.");
                Assert.True(Math.Abs(next.FinYawRad - previousYaw) <= allowedStepRad + 1e-10,
                    $"step {step}: yaw fin slew exceeded derated step limit {allowedStepRad:F6} rad.");
            }
        }

        return maxFinRad;
    }
}
