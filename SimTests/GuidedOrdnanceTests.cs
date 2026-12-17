using System;
using System.Collections.Generic;
using System.Globalization;
using System.IO;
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

            // Invalid midcourse_hz outside [20, 30] and BakeDirectory includes file path.
            string badDir = Path.Combine(tempDir, "bad");
            Directory.CreateDirectory(badDir);
            File.WriteAllText(Path.Combine(badDir, "bad-missile.yaml"), BuildGuidedYaml(midcourseHz: 15.0));
            var ex = Assert.Throws<InvalidDataException>(() => ConfigBaker.BakeDirectory(badDir));
            Assert.Contains("bad-missile.yaml", ex.Message, StringComparison.Ordinal);

            Assert.Throws<ArgumentOutOfRangeException>(() => new OrdnanceGuidanceDefinition(
                25.0, 45.0, 4.0, 0.5, 12.0, 4.5, 0.12, 2.5, 1.1, 0.35, 6.0, 0.2, 8.0, 1.3, 350.0, 0.45, 6.0, 1.0, 12.0, 4.0));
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
        double tvcArmM = 1.3)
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
                tvcArmM: tvcArmM));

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
        double tvcArmM = 1.3)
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

        return $"""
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
              terminal_hz: 80.0
              pn_gain: 4.0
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
              aoa_kp: 5.0
            """;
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
}
