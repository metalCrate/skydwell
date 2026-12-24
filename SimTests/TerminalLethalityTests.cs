using System;
using System.IO;
using System.Text;
using SimCore;
using SimCore.Contracts;
using Xunit;

namespace SimTests;

public sealed class TerminalLethalityTests
{
    private static readonly WarheadParameters DefaultWarhead = new(
        ArmingDelayS: 0.5,
        ProximityRadiusM: 12.0,
        FragConeHalfAngleRad: Math.PI / 3.0,
        FragMassKg: 4.5,
        LethalEnergyThresholdJ: 50000.0,
        TargetRadiusM: 2.0);

    [Theory]
    [InlineData(1.0 / 120.0)]
    [InlineData(1.0 / 25.0)]
    public void SweptCpaHitsMach5HeadOnWithinOneMillimeterAt120HzAnd25Hz(double dt)
    {
        // Weapon at Mach 5 (+1700 m/s), target head-on at Mach 2 (-680 m/s) -> 2380 m/s closure.
        var w0 = new Vec3d(0, 0, 5000);
        var w1 = new Vec3d(1700.0 * dt, 0, 5000);
        double impactT = 0.43 * dt;
        var t0 = new Vec3d(2380.0 * impactT, 0, 5000);
        var t1 = new Vec3d(t0.X - 680.0 * dt, 0, 5000);

        var rng = Xoroshiro128Plus.FromSeed(42);
        LethalityOutcome outcome = TerminalLethality.Evaluate(
            in DefaultWarhead, w0, w1, new Vec3d(1, 0, 0), t0, t1,
            flightTimeStartS: 1.0, dt: dt, closingSpeedMps: 2380.0, ref rng);

        Assert.True(outcome.Armed);
        Assert.True(outcome.Detonated);
        Assert.True(outcome.Cpa.MissDistanceM < 1e-3,
            $"Expected swept CPA miss < 1e-3 m at dt={dt}, got {outcome.Cpa.MissDistanceM:E3} m.");
        Assert.True(outcome.Kills.HasFlag(SubsystemKills.AirframeDestroyed));
    }

    [Fact]
    public void ContactFuzedFragmentationTriggersOnlyOnDirectHit()
    {
        var contactFrag = new WarheadParameters(
            ArmingDelayS: 0.5,
            ProximityRadiusM: 0.0,
            FragConeHalfAngleRad: Math.PI / 3.0,
            FragMassKg: 4.5,
            LethalEnergyThresholdJ: 50000.0,
            TargetRadiusM: 2.0);

        // 1.5 m miss is inside the 2 m target radius: direct contact hit detonates and kills.
        var rngHit = Xoroshiro128Plus.FromSeed(51);
        LethalityOutcome hit = TerminalLethality.Evaluate(
            in contactFrag, new Vec3d(-10, 1.5, 5000), new Vec3d(10, 1.5, 5000), new Vec3d(1, 0, 0),
            new Vec3d(0, 0, 5000), new Vec3d(0, 0, 5000),
            flightTimeStartS: 1.0, dt: 1.0 / 120.0, closingSpeedMps: 1000.0, ref rngHit);
        Assert.True(hit.Armed);
        Assert.True(hit.Detonated);
        Assert.True(hit.Cpa.MissDistanceM <= 2.0);
        Assert.True(hit.Kills.HasFlag(SubsystemKills.AirframeDestroyed));

        // 5 m miss would be inside the legacy 12 m proximity envelope, but ProximityRadiusM=0
        // is a pure contact fuze and must not detonate without a direct hit.
        var rngMiss = Xoroshiro128Plus.FromSeed(51);
        LethalityOutcome miss = TerminalLethality.Evaluate(
            in contactFrag, new Vec3d(-10, 5, 5000), new Vec3d(10, 5, 5000), new Vec3d(1, 0, 0),
            new Vec3d(0, 0, 5000), new Vec3d(0, 0, 5000),
            flightTimeStartS: 1.0, dt: 1.0 / 120.0, closingSpeedMps: 1000.0, ref rngMiss);
        Assert.True(miss.Armed);
        Assert.False(miss.Detonated);
        Assert.Equal(SubsystemKills.None, miss.Kills);

        WarheadParameters negativeProximity = contactFrag with { ProximityRadiusM = -0.1 };
        var rngNegative = Xoroshiro128Plus.FromSeed(51);
        Assert.Throws<ArgumentOutOfRangeException>(() => TerminalLethality.Evaluate(
            in negativeProximity, new Vec3d(-10, 1.5, 5000), new Vec3d(10, 1.5, 5000), new Vec3d(1, 0, 0),
            new Vec3d(0, 0, 5000), new Vec3d(0, 0, 5000),
            flightTimeStartS: 1.0, dt: 1.0 / 120.0, closingSpeedMps: 1000.0, ref rngNegative));
    }

    [Fact]
    public void KineticHitToKillTriggersOnlyOnDirectImpactAndIgnoresProximityRadius()
    {
        var kinetic = new WarheadParameters(
            ArmingDelayS: 0.5,
            ProximityRadiusM: 12.0,
            FragConeHalfAngleRad: Math.PI / 3.0,
            FragMassKg: 0.0,
            LethalEnergyThresholdJ: 50000.0,
            TargetRadiusM: 2.0);
        var rngHit = Xoroshiro128Plus.FromSeed(52);
        LethalityOutcome hit = TerminalLethality.Evaluate(
            in kinetic, new Vec3d(-10, 1.0, 5000), new Vec3d(10, 1.0, 5000), new Vec3d(1, 0, 0),
            new Vec3d(0, 0, 5000), new Vec3d(0, 0, 5000),
            flightTimeStartS: 1.0, dt: 1.0 / 120.0, closingSpeedMps: 1000.0, ref rngHit);
        Assert.True(hit.Detonated);
        Assert.Equal(0.0, hit.FragDensityPerM2);
        Assert.Equal(0.0, hit.DepositedEnergyJ);
        Assert.Equal(SubsystemKills.AirframeDestroyed, hit.Kills);

        // FragMassKg=0 is kinetic-only even when a positive proximity radius is configured:
        // a 5 m miss detonates nothing and kills nothing.
        var rngMiss = Xoroshiro128Plus.FromSeed(52);
        LethalityOutcome miss = TerminalLethality.Evaluate(
            in kinetic, new Vec3d(-10, 5, 5000), new Vec3d(10, 5, 5000), new Vec3d(1, 0, 0),
            new Vec3d(0, 0, 5000), new Vec3d(0, 0, 5000),
            flightTimeStartS: 1.0, dt: 1.0 / 120.0, closingSpeedMps: 1000.0, ref rngMiss);
        Assert.False(miss.Detonated);
        Assert.Equal(SubsystemKills.None, miss.Kills);

        // Arming delay still gates a kinetic direct hit.
        var rngEarly = Xoroshiro128Plus.FromSeed(52);
        LethalityOutcome early = TerminalLethality.Evaluate(
            in kinetic, new Vec3d(-10, 1.0, 5000), new Vec3d(10, 1.0, 5000), new Vec3d(1, 0, 0),
            new Vec3d(0, 0, 5000), new Vec3d(0, 0, 5000),
            flightTimeStartS: 0.1, dt: 1.0 / 120.0, closingSpeedMps: 1000.0, ref rngEarly);
        Assert.False(early.Armed);
        Assert.False(early.Detonated);
        Assert.Equal(SubsystemKills.None, early.Kills);

        Assert.Throws<ArgumentOutOfRangeException>(() => TerminalLethality.Evaluate(
            kinetic with { FragMassKg = -0.1 }, new Vec3d(-10, 1.0, 5000), new Vec3d(10, 1.0, 5000), new Vec3d(1, 0, 0),
            new Vec3d(0, 0, 5000), new Vec3d(0, 0, 5000),
            flightTimeStartS: 1.0, dt: 1.0 / 120.0, closingSpeedMps: 1000.0, ref rngHit));
    }

    [Fact]
    public void ArmingDelayPreventsEarlyDetonation()
    {
        var rng = Xoroshiro128Plus.FromSeed(1);
        LethalityOutcome outcome = TerminalLethality.Evaluate(
            in DefaultWarhead,
            new Vec3d(0, 0, 1000), new Vec3d(50, 0, 1000), new Vec3d(1, 0, 0),
            new Vec3d(25, 0, 1000), new Vec3d(25, 0, 1000),
            flightTimeStartS: 0.1, dt: 1.0 / 120.0, closingSpeedMps: 1000.0, ref rng);

        Assert.False(outcome.Armed);
        Assert.False(outcome.Detonated);
        Assert.Equal(SubsystemKills.None, outcome.Kills);
    }

    [Fact]
    public void FragConeRejectsOutsideAngleAndScalesDensityByRange()
    {
        var rng = Xoroshiro128Plus.FromSeed(7);
        // Target 10 m behind weapon (180 deg off-boresight, outside 60 deg frag cone).
        LethalityOutcome behind = TerminalLethality.Evaluate(
            in DefaultWarhead,
            new Vec3d(0, 0, 1000), new Vec3d(10, 0, 1000), new Vec3d(1, 0, 0),
            new Vec3d(-5, 0, 1000), new Vec3d(-5, 0, 1000),
            flightTimeStartS: 2.0, dt: 1.0 / 120.0, closingSpeedMps: 800.0, ref rng);
        Assert.True(behind.Armed);
        Assert.False(behind.Detonated);

        // Closer CPA inside annular blast belt (90 deg off-boresight) yields higher frag density than farther CPA.
        LethalityOutcome closeHit = TerminalLethality.Evaluate(
            in DefaultWarhead,
            new Vec3d(0, 0, 1000), new Vec3d(10, 0, 1000), new Vec3d(1, 0, 0),
            new Vec3d(5, 2.5, 1000), new Vec3d(5, 2.5, 1000),
            flightTimeStartS: 2.0, dt: 1.0 / 120.0, closingSpeedMps: 800.0, ref rng);

        LethalityOutcome farHit = TerminalLethality.Evaluate(
            in DefaultWarhead,
            new Vec3d(0, 0, 1000), new Vec3d(10, 0, 1000), new Vec3d(1, 0, 0),
            new Vec3d(5, 8.0, 1000), new Vec3d(5, 8.0, 1000),
            flightTimeStartS: 2.0, dt: 1.0 / 120.0, closingSpeedMps: 800.0, ref rng);

        Assert.True(closeHit.Detonated);
        Assert.True(farHit.Detonated);
        Assert.True(closeHit.FragDensityPerM2 > farHit.FragDensityPerM2);
        Assert.True(closeHit.DepositedEnergyJ > farHit.DepositedEnergyJ);
    }

    [Fact]
    public void SubsystemKillsAreDeterministicAndZeroAllocation()
    {
        var rngA = Xoroshiro128Plus.FromSeed(99);
        var rngB = Xoroshiro128Plus.FromSeed(99);

        // Target at (5, 2.5, 1000) is at true CPA s*=0.5, 90 deg off-boresight (center of annular blast belt).
        LethalityOutcome outA = TerminalLethality.Evaluate(
            in DefaultWarhead,
            new Vec3d(0, 0, 1000), new Vec3d(10, 0, 1000), new Vec3d(1, 0, 0),
            new Vec3d(5, 2.5, 1000), new Vec3d(5, 2.5, 1000),
            flightTimeStartS: 2.0, dt: 1.0 / 120.0, closingSpeedMps: 600.0, ref rngA);
        LethalityOutcome outB = TerminalLethality.Evaluate(
            in DefaultWarhead,
            new Vec3d(0, 0, 1000), new Vec3d(10, 0, 1000), new Vec3d(1, 0, 0),
            new Vec3d(5, 2.5, 1000), new Vec3d(5, 2.5, 1000),
            flightTimeStartS: 2.0, dt: 1.0 / 120.0, closingSpeedMps: 600.0, ref rngB);

        Assert.True(outA.Detonated);
        Assert.NotEqual(SubsystemKills.None, outA.Kills);
        Assert.Equal(outA, outB);

        // Warmup then verify zero managed allocations across the kill-evaluation path.
        int gen0Before = GC.CollectionCount(0);
        long allocBefore = GC.GetAllocatedBytesForCurrentThread();
        for (int i = 0; i < 100; i++)
        {
            _ = TerminalLethality.Evaluate(
                in DefaultWarhead,
                new Vec3d(0, 0, 1000), new Vec3d(10, 0, 1000), new Vec3d(1, 0, 0),
                new Vec3d(5, 2.5, 1000), new Vec3d(5, 2.5, 1000),
                flightTimeStartS: 2.0, dt: 1.0 / 120.0, closingSpeedMps: 600.0, ref rngA);
        }

        long allocAfter = GC.GetAllocatedBytesForCurrentThread();
        int gen0After = GC.CollectionCount(0);
        Assert.Equal(0L, allocAfter - allocBefore);
        Assert.Equal(gen0Before, gen0After);
    }

    [Fact]
    public void FailingShotEmitsDeterministicReplayDumpAndRejectsNonfiniteInputs()
    {
        var rng = Xoroshiro128Plus.FromSeed(5);
        Assert.Throws<ArgumentOutOfRangeException>(() => TerminalLethality.Evaluate(
            in DefaultWarhead,
            new Vec3d(double.NaN, 0, 1000), new Vec3d(10, 0, 1000), new Vec3d(1, 0, 0),
            new Vec3d(5, 0, 1000), new Vec3d(5, 0, 1000),
            flightTimeStartS: 2.0, dt: 1.0 / 120.0, closingSpeedMps: 500.0, ref rng));

        string tempFileA = Path.Combine(Path.GetTempPath(), $"skydwell-fail-a-{Guid.NewGuid():N}.replay");
        string tempFileB = Path.Combine(Path.GetTempPath(), $"skydwell-fail-b-{Guid.NewGuid():N}.replay");
        string tempSuccess = Path.Combine(Path.GetTempPath(), $"skydwell-hit-{Guid.NewGuid():N}.replay");
        try
        {
            var wBefore = new OrdnanceState(new Vec3d(0, 0, 1000), new Vec3d(1200, 0, 0), new Quatd(0, 0, 0, 1), default, 2.0);
            var wAfter = new OrdnanceState(new Vec3d(10, 0, 1000), new Vec3d(1200, 0, 0), new Quatd(0, 0, 0, 1), default, 2.0 + 1.0 / 120.0);
            var rngA = Xoroshiro128Plus.FromSeed(5);
            var rngB = Xoroshiro128Plus.FromSeed(5);
            LethalityOutcome missA;
            using (var streamA = File.Create(tempFileA))
            {
                missA = TerminalLethality.EvaluateShotAndDumpOnFailure(
                    in DefaultWarhead, in wBefore, in wAfter,
                    new Vec3d(5, 50, 1000), new Vec3d(5, 50, 1000),
                    1.0 / 120.0, 500.0, 0x123456789abcdef0UL, 240, ref rngA, streamA);
            }

            LethalityOutcome missB;
            using (var streamB = File.Create(tempFileB))
            {
                missB = TerminalLethality.EvaluateShotAndDumpOnFailure(
                    in DefaultWarhead, in wBefore, in wAfter,
                    new Vec3d(5, 50, 1000), new Vec3d(5, 50, 1000),
                    1.0 / 120.0, 500.0, 0x123456789abcdef0UL, 240, ref rngB, streamB);
            }

            Assert.False(missA.Detonated);
            Assert.True(File.Exists(tempFileA));
            byte[] bytesA = File.ReadAllBytes(tempFileA);
            byte[] bytesB = File.ReadAllBytes(tempFileB);
            Assert.Equal(bytesA, bytesB);

            // Parse and verify full binary layout contents.
            using (var reader = new BinaryReader(new MemoryStream(bytesA), Encoding.UTF8))
            {
                Assert.Equal("SKYDWELL_REPLAY_V1", Encoding.ASCII.GetString(reader.ReadBytes(18)));
                Assert.Equal(0x123456789abcdef0UL, reader.ReadUInt64());
                Assert.Equal(240UL, reader.ReadUInt64());
                Assert.Equal(1.0 / 120.0, reader.ReadDouble(), 12);
                Assert.NotEqual(0UL, reader.ReadUInt64()); // SHA-256 folded rngStateHash
                Assert.Equal(DefaultWarhead.ArmingDelayS, reader.ReadDouble(), 12);
                Assert.Equal(DefaultWarhead.ProximityRadiusM, reader.ReadDouble(), 12);
                Assert.Equal(DefaultWarhead.FragConeHalfAngleRad, reader.ReadDouble(), 12);
                Assert.Equal(DefaultWarhead.FragMassKg, reader.ReadDouble(), 12);
                Assert.Equal(DefaultWarhead.LethalEnergyThresholdJ, reader.ReadDouble(), 12);
                Assert.Equal(DefaultWarhead.TargetRadiusM, reader.ReadDouble(), 12);
                Assert.True(reader.ReadBoolean());  // Armed
                Assert.False(reader.ReadBoolean()); // Detonated
                Assert.Equal(missA.Cpa.MissDistanceM, reader.ReadDouble(), 9);
                Assert.Equal(missA.Cpa.FlightTimeS, reader.ReadDouble(), 9);
                Assert.Equal(0.0, reader.ReadDouble(), 9); // DepositedEnergyJ
                Assert.Equal(0u, reader.ReadUInt32());     // Kills
                Assert.Equal(wBefore.PositionM.X, reader.ReadDouble(), 9);
                for (int i = 0; i < 13; i++)
                {
                    _ = reader.ReadDouble();
                }

                Assert.Equal(wAfter.PositionM.X, reader.ReadDouble(), 9);
                for (int i = 0; i < 13; i++)
                {
                    _ = reader.ReadDouble();
                }

                Assert.Equal(5.0, reader.ReadDouble(), 9);  // targetStartM.X
                Assert.Equal(50.0, reader.ReadDouble(), 9); // targetStartM.Y
                Assert.Equal(1000.0, reader.ReadDouble(), 9);
                Assert.Equal(5.0, reader.ReadDouble(), 9);  // targetEndM.X
                Assert.Equal(50.0, reader.ReadDouble(), 9); // targetEndM.Y
                Assert.Equal(1000.0, reader.ReadDouble(), 9);
                Assert.Equal(0u, reader.ReadUInt32());     // eventCount
                Assert.Equal("Miss distance or cone exceeded", reader.ReadString());
            }

            // Successful shot must NOT write to the failure replay stream.
            using var hitStream = new MemoryStream();
            LethalityOutcome hit = TerminalLethality.EvaluateShotAndDumpOnFailure(
                in DefaultWarhead, in wBefore, in wAfter,
                new Vec3d(5, 2.5, 1000), new Vec3d(5, 2.5, 1000),
                1.0 / 120.0, 600.0, 0x123456789abcdef0UL, 240, ref rngA, hitStream);
            Assert.True(hit.Detonated);
            Assert.Equal(0L, hitStream.Length);
        }
        finally
        {
            if (File.Exists(tempFileA))
            {
                File.Delete(tempFileA);
            }

            if (File.Exists(tempFileB))
            {
                File.Delete(tempFileB);
            }

            if (File.Exists(tempSuccess))
            {
                File.Delete(tempSuccess);
            }
        }
    }

    [Fact]
    public void RunShotAutomaticallyDumpsExactCpaSegmentOnFailureAndSkipsOnHit()
    {
        string tempDir = Path.Combine(Path.GetTempPath(), $"skydwell-world-replay-{Guid.NewGuid():N}");
        Directory.CreateDirectory(tempDir);
        string replayPath = Path.Combine(tempDir, "missed-shot.replay");
        string hitReplayPath = Path.Combine(tempDir, "hit-shot.replay");
        try
        {
            string airYaml = Path.Combine(AppContext.BaseDirectory, "FlightFixtures", "air.yaml");
            string ordYaml = """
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
                    - [2.0, 0.25]
                guidance:
                  midcourse_hz: 25.0
                  terminal_hz: 80.0
                  pn_gain: 4.0
                  apn_gain: 0.0
                  cn_alpha_per_rad: 18.0
                  cn_max: 6.0
                  induced_drag_k: 0.03
                  fin_cn_per_rad: 3.5
                  fin_arm_m: 1.1
                  fin_max_rad: 0.35
                  fin_rate_radps: 8.0
                  tvc_max_rad: 0.0
                  tvc_rate_radps: 8.0
                  tvc_arm_m: 1.3
                  max_accel_mps2: 400.0
                  max_aoa_rad: 0.45
                  max_rate_radps: 6.0
                  handoff_cone_rad: 1.0471975511965976
                  rate_kp: 12.0
                  aoa_kp: 5.0
                """;
            File.WriteAllBytes(Path.Combine(tempDir, "air.simdef"), SimCli.ConfigBaker.Bake(File.ReadAllText(airYaml)));
            File.WriteAllBytes(Path.Combine(tempDir, "ord.simdef"), SimCli.ConfigBaker.Bake(ordYaml));
            SimDefSet assets = SimDef.LoadDirectory(tempDir, ["air.simdef", "ord.simdef"]);

            var initial = new OrdnanceState(new Vec3d(0, 0, 5000), new Vec3d(600, 0, 0), new Quatd(0, 0, 0, 1), default, 1.0);
            SimWorld missWorld = SimWorld.CreateOrdnance(1.0 / 120.0, 11, 4, 8, assets, "ord.simdef", "air.simdef", in initial);
            var rng = Xoroshiro128Plus.FromSeed(11);
            var targetAccel = new Vec3d(0, 20.0, 0);
            LethalityOutcome missOutcome;
            using (var missStream = File.Create(replayPath))
            {
                missOutcome = TerminalLethality.RunShot(
                    ref missWorld, in DefaultWarhead, new Vec3d(10, 100, 5000), new Vec3d(0, 10.0, 0), targetAccel, 5, ref rng, missStream);
            }

            Assert.False(missOutcome.Detonated);
            Assert.True(File.Exists(replayPath));
            using (var reader = new BinaryReader(File.OpenRead(replayPath), Encoding.UTF8))
            {
                Assert.Equal("SKYDWELL_REPLAY_V1", Encoding.ASCII.GetString(reader.ReadBytes(18)));
                Assert.Equal(missWorld.ConfigSetHash, reader.ReadUInt64());
                ulong cpaTick = reader.ReadUInt64();
                Assert.Equal(1UL, cpaTick); // Pre-increment tick of the CPA segment (X=5..10 vs targetX=10)
                double dtRead = reader.ReadDouble();
                Assert.Equal(1.0 / 120.0, dtRead, 12);
                Assert.NotEqual(0UL, reader.ReadUInt64()); // rngStateHash
                for (int i = 0; i < 6; i++)
                {
                    _ = reader.ReadDouble(); // WarheadParameters
                }

                Assert.True(reader.ReadBoolean());  // Armed
                Assert.False(reader.ReadBoolean()); // Detonated
                Assert.Equal(missOutcome.Cpa.MissDistanceM, reader.ReadDouble(), 9);
                Assert.Equal(missOutcome.Cpa.FlightTimeS, reader.ReadDouble(), 9);
                Assert.Equal(0.0, reader.ReadDouble(), 9);
                Assert.Equal(0u, reader.ReadUInt32());
                for (int i = 0; i < 28; i++)
                {
                    _ = reader.ReadDouble(); // weaponBefore + weaponAfter
                }

                double tStartX = reader.ReadDouble();
                double tStartY = reader.ReadDouble();
                _ = reader.ReadDouble();
                double tEndX = reader.ReadDouble();
                double tEndY = reader.ReadDouble();
                _ = reader.ReadDouble();
                Assert.Equal(10.0, tStartX, 9);
                // Verify exact p + v*dt + 0.5*a*dt^2 kinematic integration over tick 1 (t = 1*dt..2*dt).
                double expectedDeltaY = (10.0 + 20.0 * (1.0 * dtRead)) * dtRead + 0.5 * 20.0 * dtRead * dtRead;
                Assert.Equal(expectedDeltaY, tEndY - tStartY, 12);
                Assert.Equal(0u, reader.ReadUInt32()); // eventCount
                Assert.Equal("Shot missed without detonation", reader.ReadString());
            }

            // Direct hit must detonate and NOT write to the failure replay stream.
            SimWorld hitWorld = SimWorld.CreateOrdnance(1.0 / 120.0, 11, 4, 8, assets, "ord.simdef", "air.simdef", in initial);
            using var hitStream = new MemoryStream();
            LethalityOutcome hitOutcome = TerminalLethality.RunShot(
                ref hitWorld, in DefaultWarhead, new Vec3d(8, 1.5, 5000), default, default, 5, ref rng, hitStream);
            Assert.True(hitOutcome.Detonated);
            Assert.Equal(0L, hitStream.Length);
        }
        finally
        {
            Directory.Delete(tempDir, recursive: true);
        }
    }

    [Theory]
    [InlineData(0.03)]
    [InlineData(3.0)]
    public void ProximityAndDirectHitMissDistancesAreInvariantAcrossTimesteps(double lateralOffsetM)
    {
        double[] dts = [1.0 / 120.0, 1.0 / 60.0, 1.0 / 25.0];
        double[] misses = new double[dts.Length];

        for (int idx = 0; idx < dts.Length; idx++)
        {
            double dt = dts[idx];
            var rng = Xoroshiro128Plus.FromSeed(42);
            double wSpeed = 1200.0;
            double tSpeed = -400.0;
            double wX = 0.0;
            double tX = 200.0;
            LethalityOutcome triggered = default;

            for (int step = 0; step < 200; step++)
            {
                double nextWX = wX + wSpeed * dt;
                double nextTX = tX + tSpeed * dt;
                LethalityOutcome o = TerminalLethality.Evaluate(
                    in DefaultWarhead,
                    new Vec3d(wX, 0, 5000),
                    new Vec3d(nextWX, 0, 5000),
                    new Vec3d(1, 0, 0),
                    new Vec3d(tX, lateralOffsetM, 5000),
                    new Vec3d(nextTX, lateralOffsetM, 5000),
                    flightTimeStartS: 1.0 + step * dt,
                    dt: dt,
                    closingSpeedMps: 1600.0,
                    ref rng);

                if (o.Detonated)
                {
                    triggered = o;
                    break;
                }

                wX = nextWX;
                tX = nextTX;
            }

            Assert.True(triggered.Detonated, $"Expected detonation for offset={lateralOffsetM} m at dt={dt}.");
            misses[idx] = triggered.Cpa.MissDistanceM;
        }

        Assert.Equal(lateralOffsetM, misses[0], 6);
        Assert.Equal(misses[0], misses[1], 6);
        Assert.Equal(misses[0], misses[2], 6);
    }

    [Fact]
    public void RejectsFragConeHalfAngleAboveHalfPiAndAcceptsHalfPi()
    {
        WarheadParameters tooWide = DefaultWarhead with { FragConeHalfAngleRad = (Math.PI * 0.5) + 1e-4 };
        var rng = Xoroshiro128Plus.FromSeed(99);
        Assert.Throws<ArgumentOutOfRangeException>(() => TerminalLethality.Evaluate(
            in tooWide,
            new Vec3d(0, 0, 5000),
            new Vec3d(10, 0, 5000),
            new Vec3d(1, 0, 0),
            new Vec3d(5, 4, 5000),
            new Vec3d(5, 4, 5000),
            flightTimeStartS: 1.0,
            dt: 1.0 / 120.0,
            closingSpeedMps: 1000.0,
            ref rng));

        WarheadParameters fullSphere = DefaultWarhead with { FragConeHalfAngleRad = Math.PI * 0.5 };
        LethalityOutcome accepted = TerminalLethality.Evaluate(
            in fullSphere,
            new Vec3d(0, 0, 5000),
            new Vec3d(10, 0, 5000),
            new Vec3d(1, 0, 0),
            new Vec3d(5, 4, 5000),
            new Vec3d(5, 4, 5000),
            flightTimeStartS: 1.0,
            dt: 1.0 / 120.0,
            closingSpeedMps: 1000.0,
            ref rng);
        Assert.True(accepted.Detonated);
        Assert.True(double.IsFinite(accepted.DepositedEnergyJ) && accepted.DepositedEnergyJ > 0.0);
    }

    [Fact]
    public void TailChaseVfragEnergyIsLethalAndUsesCpaRelativeSpeed()
    {
        // Tail chase: weapon +400 m/s, target +100 m/s, so the relative speed is 300 m/s
        // while tick-start radial closure along the slanted LOS is only ~134 m/s.
        DtAndTrajectoriesTailChase(out Vec3d w0, out Vec3d w1, out Vec3d t0, out Vec3d t1, out double tickStartClosing);
        var rng = Xoroshiro128Plus.FromSeed(21);
        LethalityOutcome outcome = TerminalLethality.Evaluate(
            in DefaultWarhead, w0, w1, new Vec3d(1, 0, 0), t0, t1,
            flightTimeStartS: 2.0, dt: 1.0 / 120.0, closingSpeedMps: tickStartClosing, ref rng);

        Assert.True(outcome.Detonated);
        Assert.True(outcome.Kills.HasFlag(SubsystemKills.AirframeDestroyed));
        Assert.True(outcome.DepositedEnergyJ > DefaultWarhead.LethalEnergyThresholdJ);
        double targetArea = Math.PI * DefaultWarhead.TargetRadiusM * DefaultWarhead.TargetRadiusM;
        double expectedEnergy = 0.5 * outcome.FragDensityPerM2 * targetArea *
            (300.0 * 300.0 + TerminalLethality.DefaultFragEjectionVelocityMps * TerminalLethality.DefaultFragEjectionVelocityMps);
        Assert.True(Math.Abs((outcome.DepositedEnergyJ / expectedEnergy) - 1.0) < 1e-9,
            $"Expected CPA relative speed 300 m/s plus V_frag=1800 m/s; energy {outcome.DepositedEnergyJ:E6}, expected {expectedEnergy:E6}.");
    }

    [Fact]
    public void FragBeltTiltsForwardWithClosingSpeed()
    {
        // Target at 80 deg from weapon forward, just outside the 0.1 rad annular belt
        // when unswept (90 +/- 5.73 deg). Fast closure tilts the belt axis forward
        // enough to include it; slow closure does not.
        const double halfAngleRad = 0.1;
        const double dt = 1.0 / 120.0;
        const double missM = 2.5;
        double angleRad = 80.0 * Math.PI / 180.0;
        var targetPos = new Vec3d(missM * Math.Cos(angleRad), missM * Math.Sin(angleRad), 1000.0);
        var rngFast = Xoroshiro128Plus.FromSeed(31);
        LethalityOutcome fast = EvaluateSymmetricCrossing(DefaultWarhead with { FragConeHalfAngleRad = halfAngleRad },
            500.0, dt, targetPos, ref rngFast);
        var rngSlow = Xoroshiro128Plus.FromSeed(32);
        LethalityOutcome slow = EvaluateSymmetricCrossing(DefaultWarhead with { FragConeHalfAngleRad = halfAngleRad },
            100.0, dt, targetPos, ref rngSlow);

        Assert.True(fast.Armed);
        Assert.True(fast.Detonated, $"Expected fast detonation (armed={fast.Armed}, miss={fast.Cpa.MissDistanceM}, s={fast.Cpa.FractionS}, wcpa={fast.Cpa.WeaponCpaM.X},{fast.Cpa.WeaponCpaM.Y}, tcpa={fast.Cpa.TargetCpaM.X},{fast.Cpa.TargetCpaM.Y})");
        Assert.False(slow.Detonated, "Expected slow closure to leave the 80-degree target outside the narrow frag belt.");
        Assert.True(fast.Cpa.MissDistanceM > DefaultWarhead.TargetRadiusM,
            "Belt-tilt test must not qualify as a direct-hit bypass.");
    }

    private static void DtAndTrajectoriesTailChase(
        out Vec3d w0, out Vec3d w1, out Vec3d t0, out Vec3d t1, out double tickStartClosing)
    {
        const double dt = 1.0 / 120.0;
        w0 = new Vec3d(-1.6666666666666667, 0, 1000);
        w1 = new Vec3d(1.6666666666666667, 0, 1000);
        t0 = new Vec3d(-0.4166666666666667, 2.5, 1000);
        t1 = new Vec3d(0.4166666666666667, 2.5, 1000);
        double lx = t0.X - w0.X;
        double ly = t0.Y - w0.Y;
        tickStartClosing = ((lx * 300.0) + (ly * 0.0)) / Math.Sqrt((lx * lx) + (ly * ly));
        _ = dt;
    }

    private static LethalityOutcome EvaluateSymmetricCrossing(
        WarheadParameters warhead, double weaponSpeedMps, double dt, Vec3d targetPos, ref Xoroshiro128Plus rng)
    {
        double r = Math.Sqrt((targetPos.X * targetPos.X) + (targetPos.Y * targetPos.Y));
        var radial = new Vec3d(targetPos.X / r, targetPos.Y / r, 0.0);
        var velocityDir = new Vec3d(radial.Y, -radial.X, 0.0); // perpendicular to miss vector -> true interior CPA at origin
        double halfTravelM = 0.5 * weaponSpeedMps * dt;
        var w0 = new Vec3d(-velocityDir.X * halfTravelM, -velocityDir.Y * halfTravelM, 1000);
        var w1 = new Vec3d(velocityDir.X * halfTravelM, velocityDir.Y * halfTravelM, 1000);
        double startX = targetPos.X - w0.X;
        double startY = targetPos.Y - w0.Y;
        double tickStartClosing = ((startX * velocityDir.X) + (startY * velocityDir.Y)) * weaponSpeedMps /
            Math.Sqrt((startX * startX) + (startY * startY));
        return TerminalLethality.Evaluate(
            in warhead, w0, w1, new Vec3d(1, 0, 0), targetPos, targetPos,
            flightTimeStartS: 2.0, dt: dt, closingSpeedMps: tickStartClosing, ref rng);
    }

    [Fact]
    public void NearZeroMissUsesQuarterMeterSingularityFloorAndUnguidedRunShotWorks()
    {
        // F2: 0.0 m and 0.1 m direct hits both clamp to the 0.25 m range floor, yielding identical finite density/energy.
        var rngA = Xoroshiro128Plus.FromSeed(55);
        var rngB = Xoroshiro128Plus.FromSeed(55);
        LethalityOutcome zeroMiss = TerminalLethality.Evaluate(
            in DefaultWarhead, new Vec3d(0, 0, 5000), new Vec3d(10, 0, 5000), new Vec3d(1, 0, 0),
            new Vec3d(5, 0, 5000), new Vec3d(5, 0, 5000), 1.0, 1.0 / 120.0, 1000.0, ref rngA);
        LethalityOutcome subQuarterMiss = TerminalLethality.Evaluate(
            in DefaultWarhead, new Vec3d(0, 0, 5000), new Vec3d(10, 0, 5000), new Vec3d(1, 0, 0),
            new Vec3d(5, 0.1, 5000), new Vec3d(5, 0.1, 5000), 1.0, 1.0 / 120.0, 1000.0, ref rngB);
        Assert.True(zeroMiss.Detonated && subQuarterMiss.Detonated);
        Assert.Equal(zeroMiss.FragDensityPerM2, subQuarterMiss.FragDensityPerM2, 12);
        Assert.Equal(zeroMiss.DepositedEnergyJ, subQuarterMiss.DepositedEnergyJ, 9);

        // F7: TerminalLethality.RunShot must work on unguided ordnance without throwing.
        string tempDir = Path.Combine(Path.GetTempPath(), $"skydwell-unguided-{Guid.NewGuid():N}");
        Directory.CreateDirectory(tempDir);
        try
        {
            string airYaml = Path.Combine(AppContext.BaseDirectory, "FlightFixtures", "air.yaml");
            string unguidedOrdYaml = """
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
                    - [2.0, 0.25]
                """;
            File.WriteAllBytes(Path.Combine(tempDir, "air.simdef"), SimCli.ConfigBaker.Bake(File.ReadAllText(airYaml)));
            File.WriteAllBytes(Path.Combine(tempDir, "ord.simdef"), SimCli.ConfigBaker.Bake(unguidedOrdYaml));
            SimDefSet assets = SimDef.LoadDirectory(tempDir, ["air.simdef", "ord.simdef"]);

            var initial = new OrdnanceState(new Vec3d(0, 0, 5000), new Vec3d(600, 0, 0), new Quatd(0, 0, 0, 1), default, 1.0);
            SimWorld unguidedWorld = SimWorld.CreateOrdnance(1.0 / 120.0, 11, 4, 8, assets, "ord.simdef", "air.simdef", in initial);
            var rng = Xoroshiro128Plus.FromSeed(11);
            LethalityOutcome hit = TerminalLethality.RunShot(
                ref unguidedWorld, in DefaultWarhead, new Vec3d(5, 0, 5000), default, default, 5, ref rng);
            Assert.True(hit.Detonated);

            // F8: Nonfinite inputs on OrdnanceDefinition Evaluate* throw ArgumentOutOfRangeException.
            OrdnanceDefinition ordDef = assets.Ordnances["ord.simdef"];
            Assert.Throws<ArgumentOutOfRangeException>(() => ordDef.EvaluateCd(double.NaN));
            Assert.Throws<ArgumentOutOfRangeException>(() => ordDef.EvaluateMassKg(double.PositiveInfinity));
            Assert.Throws<ArgumentOutOfRangeException>(() => ordDef.EvaluateThrustN(double.NaN, 101325.0));
            Assert.Throws<ArgumentOutOfRangeException>(() => ordDef.EvaluateThrustN(0.0, double.NegativeInfinity));
        }
        finally
        {
            if (Directory.Exists(tempDir))
            {
                Directory.Delete(tempDir, true);
            }
        }
    }

    [Fact]
    public void LeadFuzedBeltInterceptsHeadOnWvrAndSupersonicBvrWithoutWideningCone()
    {
        var warhead = new WarheadParameters(0.2, 12.0, 0.7, 5.0, 100.0, 2.0);
        const double dt = 1.0 / 120.0;

        // 1. Head-on WVR (~1,530 m/s closure, 3.8 m CPA, non-zero nose-up AoA pitching nose away from belt).
        var rngWvr = Xoroshiro128Plus.FromSeed(101);
        double aoeRad = 0.08; // ~4.6 deg pitch/AoA (far beyond old 0.26 deg CPA margin)
        Vec3d pitchedFwd = new(Math.Cos(aoeRad), -Math.Sin(aoeRad), 0.0);
        LethalityOutcome wvr = TerminalLethality.Evaluate(
            in warhead,
            new Vec3d(0.0, 0.0, 5000.0),
            new Vec3d(1050.0 * dt, 0.0, 5000.0),
            pitchedFwd,
            new Vec3d(6.375, 3.8, 5000.0),
            new Vec3d(6.375 - (480.0 * dt), 3.8, 5000.0),
            flightTimeStartS: 2.0,
            dt: dt,
            closingSpeedMps: 1530.0,
            ref rngWvr);
        Assert.True(wvr.Armed);
        Assert.True(wvr.Detonated, "Head-on WVR pass inside 12 m with AoA must lead-fuze cleanly with 0.7 rad cone.");

        // 2. Supersonic BVR head-on (~2,200 m/s closure, 4.0 m CPA).
        var rngBvr = Xoroshiro128Plus.FromSeed(202);
        LethalityOutcome bvr = TerminalLethality.Evaluate(
            in warhead,
            new Vec3d(0.0, 0.0, 10000.0),
            new Vec3d(1400.0 * dt, 0.0, 10000.0),
            new Vec3d(1.0, 0.0, 0.0),
            new Vec3d(9.17, 4.0, 10000.0),
            new Vec3d(9.17 - (800.0 * dt), 4.0, 10000.0),
            flightTimeStartS: 5.0,
            dt: dt,
            closingSpeedMps: 2200.0,
            ref rngBvr);
        Assert.True(bvr.Armed);
        Assert.True(bvr.Detonated, "Supersonic BVR head-on pass inside 12 m must lead-fuze cleanly with 0.7 rad cone.");

        // 3. True proximity miss (13.0 m CPA > 12.0 m radius) must not fuze.
        var rngMiss = Xoroshiro128Plus.FromSeed(303);
        LethalityOutcome miss = TerminalLethality.Evaluate(
            in warhead,
            new Vec3d(0.0, 0.0, 5000.0),
            new Vec3d(1050.0 * dt, 0.0, 5000.0),
            new Vec3d(1.0, 0.0, 0.0),
            new Vec3d(6.375, 13.0, 5000.0),
            new Vec3d(6.375 - (480.0 * dt), 13.0, 5000.0),
            flightTimeStartS: 2.0,
            dt: dt,
            closingSpeedMps: 1530.0,
            ref rngMiss);
        Assert.True(miss.Armed);
        Assert.False(miss.Detonated);

        // 4. Tail-chase pass (~400 m/s closure, 4.0 m CPA) preserves fuzing and determinism.
        var rngTail1 = Xoroshiro128Plus.FromSeed(404);
        var rngTail2 = Xoroshiro128Plus.FromSeed(404);
        LethalityOutcome tail1 = TerminalLethality.Evaluate(
            in warhead,
            new Vec3d(0.0, 0.0, 5000.0),
            new Vec3d(900.0 * dt, 0.0, 5000.0),
            new Vec3d(1.0, 0.0, 0.0),
            new Vec3d(1.66, 4.0, 5000.0),
            new Vec3d(1.66 + (500.0 * dt), 4.0, 5000.0),
            flightTimeStartS: 2.0,
            dt: dt,
            closingSpeedMps: 400.0,
            ref rngTail1);
        LethalityOutcome tail2 = TerminalLethality.Evaluate(
            in warhead,
            new Vec3d(0.0, 0.0, 5000.0),
            new Vec3d(900.0 * dt, 0.0, 5000.0),
            new Vec3d(1.0, 0.0, 0.0),
            new Vec3d(1.66, 4.0, 5000.0),
            new Vec3d(1.66 + (500.0 * dt), 4.0, 5000.0),
            flightTimeStartS: 2.0,
            dt: dt,
            closingSpeedMps: 400.0,
            ref rngTail2);
        Assert.True(tail1.Detonated);
        Assert.Equal(tail1, tail2);

        // 5. Arming-boundary check: CPA is just past ArmingDelayS (2.0005 s > 2.0 s).
        //    With nose pitched ~14.3 deg away from the target, both CPA (angle = 104.3 deg) and the
        //    clamped arming instant tauMin = -0.0005 s (angle ~ 92.9 deg) lie aft of the 89.74 deg rear
        //    belt edge, whereas unconstrained pre-arming lead (tauDet < -0.002 s) would cross into the belt.
        //    Clamping tauMin to ArmingDelayS must therefore prevent premature detonation.
        var armingWarhead = new WarheadParameters(2.0, 12.0, 0.7, 5.0, 100.0, 2.0);
        var rngArm = Xoroshiro128Plus.FromSeed(505);
        Vec3d steeperFwd = new(Math.Cos(0.25), -Math.Sin(0.25), 0.0);
        LethalityOutcome earlyLead = TerminalLethality.Evaluate(
            in armingWarhead,
            new Vec3d(0.0, 0.0, 5000.0),
            new Vec3d(1050.0 * dt, 0.0, 5000.0),
            steeperFwd,
            new Vec3d(6.375, 3.8, 5000.0),
            new Vec3d(6.375 - (480.0 * dt), 3.8, 5000.0),
            flightTimeStartS: 2.0 - (0.5 * dt) + 0.0005,
            dt: dt,
            closingSpeedMps: 1530.0,
            ref rngArm);
        Assert.True(earlyLead.Armed);
        Assert.False(earlyLead.Detonated, "Lead-fuzing must not detonate at tauDet before ArmingDelayS.");
    }
}
