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

        // Closer CPA inside 60-deg forward cone yields higher frag density than farther CPA.
        LethalityOutcome closeHit = TerminalLethality.Evaluate(
            in DefaultWarhead,
            new Vec3d(0, 0, 1000), new Vec3d(10, 0, 1000), new Vec3d(1, 0, 0),
            new Vec3d(12, 1.5, 1000), new Vec3d(12, 1.5, 1000),
            flightTimeStartS: 2.0, dt: 1.0 / 120.0, closingSpeedMps: 800.0, ref rng);

        LethalityOutcome farHit = TerminalLethality.Evaluate(
            in DefaultWarhead,
            new Vec3d(0, 0, 1000), new Vec3d(10, 0, 1000), new Vec3d(1, 0, 0),
            new Vec3d(15, 4.0, 1000), new Vec3d(15, 4.0, 1000),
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

        // Target at (12, 2.0, 1000) is 45 deg ahead-right of weapon end (10, 0, 1000), inside 60-deg cone.
        LethalityOutcome outA = TerminalLethality.Evaluate(
            in DefaultWarhead,
            new Vec3d(0, 0, 1000), new Vec3d(10, 0, 1000), new Vec3d(1, 0, 0),
            new Vec3d(12, 2.0, 1000), new Vec3d(12, 2.0, 1000),
            flightTimeStartS: 2.0, dt: 1.0 / 120.0, closingSpeedMps: 600.0, ref rngA);
        LethalityOutcome outB = TerminalLethality.Evaluate(
            in DefaultWarhead,
            new Vec3d(0, 0, 1000), new Vec3d(10, 0, 1000), new Vec3d(1, 0, 0),
            new Vec3d(12, 2.0, 1000), new Vec3d(12, 2.0, 1000),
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
                new Vec3d(12, 2.0, 1000), new Vec3d(12, 2.0, 1000),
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

        string tempFile = Path.Combine(Path.GetTempPath(), $"skydwell-fail-{Guid.NewGuid():N}.replay");
        try
        {
            var wBefore = new OrdnanceState(new Vec3d(0, 0, 1000), new Vec3d(1200, 0, 0), new Quatd(0, 0, 0, 1), default, 2.0);
            var wAfter = new OrdnanceState(new Vec3d(10, 0, 1000), new Vec3d(1200, 0, 0), new Quatd(0, 0, 0, 1), default, 2.0 + 1.0 / 120.0);
            LethalityOutcome miss = TerminalLethality.EvaluateShotAndDumpOnFailure(
                in DefaultWarhead, in wBefore, in wAfter,
                new Vec3d(5, 50, 1000), new Vec3d(5, 50, 1000),
                1.0 / 120.0, 500.0, 0x123456789abcdef0UL, 240, ref rng, tempFile);

            Assert.False(miss.Detonated);
            Assert.True(File.Exists(tempFile));
            byte[] bytes = File.ReadAllBytes(tempFile);
            Assert.True(bytes.Length > 128);
            Assert.Equal("SKYDWELL_REPLAY_V1", Encoding.ASCII.GetString(bytes, 0, 18));
        }
        finally
        {
            if (File.Exists(tempFile))
            {
                File.Delete(tempFile);
            }
        }
    }
}
