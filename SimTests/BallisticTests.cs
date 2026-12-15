using System;
using System.Collections.Generic;
using System.Globalization;
using System.IO;
using SimCli;
using SimCore;
using SimCore.Contracts;
using Xunit;

namespace SimTests;

public sealed class BallisticTests
{
    private const double Dt = 1.0 / 120.0;
    private static readonly string[] PackFiles = ["air.simdef", "ball.simdef"];

    [Fact]
    public void BallisticBakeAndLoadRoundTripsAndValidatesKinds()
    {
        string tempDir = Path.Combine(Path.GetTempPath(), $"skydwell-ballistic-{Guid.NewGuid():N}");
        Directory.CreateDirectory(tempDir);
        try
        {
            string airYaml = Path.Combine(AppContext.BaseDirectory, "FlightFixtures", "air.yaml");
            string airPack = Path.Combine(tempDir, "air.simdef");
            File.WriteAllBytes(airPack, ConfigBaker.Bake(File.ReadAllText(airYaml)));

            string projText = BuildProjectileYaml();
            byte[] projBytes = ConfigBaker.Bake(projText);
            Assert.Equal(projBytes, ConfigBaker.Bake(projText));
            File.WriteAllBytes(Path.Combine(tempDir, "ball.simdef"), projBytes);

            SimDefSet loaded = SimDef.LoadDirectory(tempDir, PackFiles);
            Assert.True(loaded.Ballistics.TryGetValue("ball.simdef", out BallisticDefinition? proj));
            Assert.Equal(BallisticKind.Projectile, proj.Kind);
            Assert.Equal(0.102, proj.MassKg, 6);
            Assert.Equal(0.020, proj.CaliberM, 6);
            Assert.Null(proj.Decoy);

            File.WriteAllBytes(Path.Combine(tempDir, "ball.simdef"), ConfigBaker.Bake(BuildDecoyYaml("flare")));
            SimDefSet flareSet = SimDef.LoadDirectory(tempDir, PackFiles);
            Assert.True(flareSet.Ballistics.TryGetValue("ball.simdef", out BallisticDefinition? flare));
            Assert.Equal(BallisticKind.Flare, flare.Kind);
            Assert.NotNull(flare.Decoy);
            Assert.Equal(4.0, flare.Decoy.Value.BurnTimeS, 6);

            // Chaff/flare without decoy block and projectile with decoy block are rejected.
            Assert.Throws<ArgumentException>(() => new BallisticDefinition(
                BallisticKind.Chaff, 0.1, 0.05, 0.0,
                new[] { new OrdnanceDragPoint(0, 0.5), new OrdnanceDragPoint(2, 0.5) }));
            Assert.Throws<ArgumentException>(() => new BallisticDefinition(
                BallisticKind.Projectile, 0.1, 0.02, 0.0,
                new[] { new OrdnanceDragPoint(0, 0.3), new OrdnanceDragPoint(2, 0.3) },
                new BallisticDecoyParameters(0.4, 10.0, 3.0, 1.0)));

            string badDir = Path.Combine(tempDir, "bad");
            Directory.CreateDirectory(badDir);
            File.WriteAllText(Path.Combine(badDir, "bad-shell.yaml"), BuildProjectileYaml(massKg: -1.0));
            var ex = Assert.Throws<InvalidDataException>(() => ConfigBaker.BakeDirectory(badDir));
            Assert.Contains("bad-shell.yaml", ex.Message, StringComparison.Ordinal);

            // Reject malformed/truncated binary ballistic payloads and unsupported schema version.
            byte[] airBytes = File.ReadAllBytes(airPack);
            byte[] truncated = projBytes[..(projBytes.Length - 8)];
            Assert.Throws<InvalidDataException>(() => SimDef.Load(new Dictionary<string, ReadOnlyMemory<byte>>
            {
                ["air.simdef"] = airBytes,
                ["ball.simdef"] = truncated,
            }));

            byte[] badSchema = (byte[])projBytes.Clone();
            System.Buffers.Binary.BinaryPrimitives.WriteUInt16LittleEndian(badSchema.AsSpan(SimDef.HeaderSize + 4), 2);
            Assert.Throws<InvalidDataException>(() => SimDef.Load(new Dictionary<string, ReadOnlyMemory<byte>>
            {
                ["air.simdef"] = airBytes,
                ["ball.simdef"] = badSchema,
            }));

            // Reject invalid cd_curve and invalid decoy bounds.
            Assert.Throws<ArgumentException>(() => new BallisticDefinition(
                BallisticKind.Projectile, 0.1, 0.02, 0.0,
                new[] { new OrdnanceDragPoint(1.0, 0.2), new OrdnanceDragPoint(1.0, 0.3) }));
            Assert.Throws<ArgumentOutOfRangeException>(() => new BallisticDefinition(
                BallisticKind.Flare, 0.1, 0.05, 0.0,
                new[] { new OrdnanceDragPoint(0.0, 0.5), new OrdnanceDragPoint(2.0, 0.5) },
                new BallisticDecoyParameters(0.4, 0.5, 3.0, 1.0)));
        }
        finally
        {
            Directory.Delete(tempDir, recursive: true);
        }
    }

    [Fact]
    public void GaussianLaunchDispersionPreservesSpeedAndVariesDeterministically()
    {
        SimDefSet assets = LoadBallisticAssets(BuildProjectileYaml(dispersionRad: 0.005));
        var initial = new BallisticState(new Vec3d(0, 0, 1000), new Vec3d(1000, 0, 0), 0.0, true, 0.0);

        SimWorld exact = SimWorld.CreateBallistic(Dt, 1, 4, 8, assets, "ball.simdef", "air.simdef", in initial, applyDispersion: false);
        Assert.Equal(1000.0, exact.BallisticState.VelocityMps.X, 12);
        Assert.Equal(0.0, exact.BallisticState.VelocityMps.Y, 12);
        Assert.Equal(0.0, exact.BallisticState.VelocityMps.Z, 12);

        SimWorld shotA = SimWorld.CreateBallistic(Dt, 123, 4, 8, assets, "ball.simdef", "air.simdef", in initial, applyDispersion: true);
        SimWorld shotARepeat = SimWorld.CreateBallistic(Dt, 123, 4, 8, assets, "ball.simdef", "air.simdef", in initial, applyDispersion: true);
        Assert.Equal(shotA.BallisticState.VelocityMps, shotARepeat.BallisticState.VelocityMps);

        double speed = Length(shotA.BallisticState.VelocityMps);
        Assert.Equal(1000.0, speed, 9);

        double sumSqAngle = 0.0;
        const int shots = 128;
        for (ulong seed = 1; seed <= shots; seed++)
        {
            SimWorld w = SimWorld.CreateBallistic(Dt, seed, 4, 8, assets, "ball.simdef", "air.simdef", in initial, applyDispersion: true);
            Vec3d v = w.BallisticState.VelocityMps;
            Assert.Equal(1000.0, Length(v), 8);
            double lateral = Math.Sqrt(v.Y * v.Y + v.Z * v.Z) / 1000.0;
            sumSqAngle += lateral * lateral;
        }

        double rmsAngle = Math.Sqrt(sumSqAngle / shots);
        // Per-axis 1-sigma = 0.005 -> radial RMS = sqrt(2) * 0.005 ~= 0.00707 rad.
        Assert.InRange(rmsAngle, 0.0055, 0.0088);
    }

    [Fact]
    public void ColdAirProducesGreaterDragAndBulletDropThanHotAir()
    {
        var def = new BallisticDefinition(
            BallisticKind.Projectile, 0.102, 0.020, 0.0,
            new[]
            {
                new OrdnanceDragPoint(0.0, 0.25),
                new OrdnanceDragPoint(1.0, 0.45),
                new OrdnanceDragPoint(3.0, 0.32),
            });

        // Fixed sea-level pressure 101325 Pa: cold air (233.15 K) is denser than hot air (313.15 K).
        var coldAtmo = new FixedTemperatureAtmosphere(233.15);
        var hotAtmo = new FixedTemperatureAtmosphere(313.15);

        var coldSetup = new BallisticSetup(def, coldAtmo, "ball.simdef", "cold");
        var hotSetup = new BallisticSetup(def, hotAtmo, "ball.simdef", "hot");

        var coldState = new BallisticState(new Vec3d(0, 0, 1000), new Vec3d(900, 0, 0), 0.0, true, 0.0);
        var hotState = coldState;

        for (int i = 0; i < 180; i++) // 1.5 s
        {
            coldState = BallisticDynamics.Step(coldSetup, in coldState, i * Dt, Dt);
            hotState = BallisticDynamics.Step(hotSetup, in hotState, i * Dt, Dt);
        }

        // Cold air slows the projectile more and travels shorter range in 1.5 s.
        Assert.True(coldState.VelocityMps.X < hotState.VelocityMps.X - 20.0,
            $"Expected cold air to decelerate projectile more (cold Vx={coldState.VelocityMps.X:F2}, hot Vx={hotState.VelocityMps.X:F2}).");
        Assert.True(coldState.PositionM.X < hotState.PositionM.X - 15.0);

        // At equal downrange distance (~900 m), cold air takes longer and drops further.
        BallisticState coldAtRange = StepToRange(coldSetup, new BallisticState(new Vec3d(0, 0, 1000), new Vec3d(900, 0, 0), 0.0, true, 0.0), 900.0);
        BallisticState hotAtRange = StepToRange(hotSetup, new BallisticState(new Vec3d(0, 0, 1000), new Vec3d(900, 0, 0), 0.0, true, 0.0), 900.0);
        Assert.True(coldAtRange.PositionM.Z < hotAtRange.PositionM.Z - 0.5,
            $"Expected greater bullet drop at 900 m in cold air (cold Z={coldAtRange.PositionM.Z:F3}, hot Z={hotAtRange.PositionM.Z:F3}).");
    }

    [Fact]
    public void ChaffAndFlareDecoysBloomDecelerateAndBurnOut()
    {
        SimDefSet assets = LoadBallisticAssets(BuildDecoyYaml("chaff"));
        var initial = new BallisticState(new Vec3d(0, 0, 3000), new Vec3d(250, 0, 0), 0.0, true, 0.0);

        SimWorld world = SimWorld.CreateBallistic(Dt, 1, 4, 8, assets, "ball.simdef", "air.simdef", in initial);
        Assert.True(world.BallisticState.Active);
        Assert.Equal(0.2, world.BallisticState.Intensity, 6);

        // Step 0.5 s (past bloom_time_s = 0.4 s): intensity reaches peak 1.0 and speed drops sharply.
        SimWorld.AdvanceSteps(ref world, default, 60, Dt);
        Assert.True(world.BallisticState.Active);
        Assert.Equal(1.0, world.BallisticState.Intensity, 6);
        Assert.True(world.BallisticState.VelocityMps.X < 180.0,
            $"Expected bloomed chaff to decelerate sharply, got Vx={world.BallisticState.VelocityMps.X:F2} m/s.");

        // Step past burn_time_s = 4.0 s: Active becomes false and Intensity drops to 0.
        SimWorld.AdvanceSteps(ref world, default, 450, Dt);
        Assert.False(world.BallisticState.Active);
        Assert.Equal(0.0, world.BallisticState.Intensity, 9);
    }

    [Fact]
    public void WindDriftAndMach15ChaffBloomDoNotOvershootOrFlipSign()
    {
        var chaffDef = new BallisticDefinition(
            BallisticKind.Chaff, 0.05, 0.060, 0.0,
            new[] { new OrdnanceDragPoint(0.0, 1.4), new OrdnanceDragPoint(2.0, 1.4) },
            new BallisticDecoyParameters(0.1, 20.0, 4.0, 1.0));
        var windAtmo = new FixedTemperatureAtmosphere(288.15, new Vec3d(0, 25.0, 0));
        var setup = new BallisticSetup(chaffDef, windAtmo, "ball.simdef", "wind");

        // Eject at Mach 1.5 (~510 m/s) along +X in a +25 m/s +Y crosswind, tested at both 120 Hz and coarse 25 Hz.
        foreach (double stepDt in new[] { 1.0 / 120.0, 1.0 / 25.0 })
        {
            var state = new BallisticState(new Vec3d(0, 0, 1000), new Vec3d(510.0, 0.0, 0.0), 0.0, true, 0.2);
            double prevVx = state.VelocityMps.X;
            int steps = (int)Math.Round(1.0 / stepDt);
            for (int i = 0; i < steps; i++)
            {
                state = BallisticDynamics.Step(setup, in state, i * stepDt, stepDt);
                Assert.True(state.VelocityMps.X > 0.0, $"Velocity flipped sign or reached zero at step {i} (dt={stepDt}): Vx={state.VelocityMps.X}");
                Assert.True(state.VelocityMps.X <= prevVx, $"Velocity overshot or increased at step {i} (dt={stepDt}): Vx={state.VelocityMps.X}");
                prevVx = state.VelocityMps.X;
            }

            // Steady +Y wind must drift chaff in +Y toward the ambient wind speed.
            Assert.InRange(state.VelocityMps.Y, 15.0, 25.0);
            Assert.True(state.PositionM.Y > 5.0);
        }
    }

    [Fact]
    public void BallisticSnapshotSchema10AndZeroAllocationGate()
    {
        SimDefSet assets = LoadBallisticAssets(BuildDecoyYaml("flare"));
        var initial = new BallisticState(new Vec3d(0, 0, 3000), new Vec3d(250, 0, 0), 0.0, true, 0.0);

        SimWorld world = SimWorld.CreateBallistic(Dt, 77, 4, 8, assets, "ball.simdef", "air.simdef", in initial, applyDispersion: true);
        SimWorld.AdvanceSteps(ref world, default, 30, Dt);

        SimSnapshot snapshot = SimWorld.CaptureSnapshot(in world);
        Assert.Equal(10u, snapshot.Header.SchemaVersion);

        SimWorld scratch = SimWorld.CreateBallistic(Dt, 77, 4, 8, assets, "ball.simdef", "air.simdef", in initial);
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

        SimWorld.AdvanceSteps(ref world, default, 20, Dt);
        int gen0Before = GC.CollectionCount(0);
        long allocBefore = GC.GetAllocatedBytesForCurrentThread();
        SimWorld.AdvanceSteps(ref world, default, 120, Dt);
        long allocAfter = GC.GetAllocatedBytesForCurrentThread();
        int gen0After = GC.CollectionCount(0);

        Assert.Equal(0L, allocAfter - allocBefore);
        Assert.Equal(gen0Before, gen0After);
    }

    private static BallisticState StepToRange(BallisticSetup setup, BallisticState state, double targetRangeX)
    {
        for (int i = 0; i < 1200 && state.PositionM.X < targetRangeX; i++)
        {
            state = BallisticDynamics.Step(setup, in state, i * Dt, Dt);
        }

        return state;
    }

    private static double Length(Vec3d v) => Math.Sqrt(v.X * v.X + v.Y * v.Y + v.Z * v.Z);

    private static SimDefSet LoadBallisticAssets(string yamlText)
    {
        string tempDir = Path.Combine(Path.GetTempPath(), $"skydwell-ball-assets-{Guid.NewGuid():N}");
        Directory.CreateDirectory(tempDir);
        try
        {
            string airYaml = Path.Combine(AppContext.BaseDirectory, "FlightFixtures", "air.yaml");
            File.WriteAllBytes(Path.Combine(tempDir, "air.simdef"), ConfigBaker.Bake(File.ReadAllText(airYaml)));
            File.WriteAllBytes(Path.Combine(tempDir, "ball.simdef"), ConfigBaker.Bake(yamlText));
            return SimDef.LoadDirectory(tempDir, PackFiles);
        }
        finally
        {
            Directory.Delete(tempDir, recursive: true);
        }
    }

    private static string BuildProjectileYaml(double massKg = 0.102, double dispersionRad = 0.0015) => $"""
        role: ballistic
        kind: projectile
        mass_kg: {massKg.ToString(CultureInfo.InvariantCulture)}
        caliber_m: 0.020
        dispersion_rad: {dispersionRad.ToString(CultureInfo.InvariantCulture)}
        cd_curve:
          - [0.0, 0.25]
          - [1.0, 0.45]
          - [3.0, 0.32]
        """;

    private static string BuildDecoyYaml(string kind) => $"""
        role: ballistic
        kind: {kind}
        mass_kg: 0.20
        caliber_m: 0.050
        dispersion_rad: 0.01
        cd_curve:
          - [0.0, 1.2]
          - [2.0, 1.2]
        decoy:
          bloom_time_s: 0.4
          bloom_area_multiplier: 15.0
          burn_time_s: 4.0
          peak_intensity: 1.0
        """;

    private sealed class FixedTemperatureAtmosphere : IAtmosphereService
    {
        private const double PressurePa = 101325.0;
        private const double GasConstantAir = 287.05287;
        private const double Gamma = 1.4;
        private readonly double temperatureK;
        private readonly Vec3d windMps;

        public FixedTemperatureAtmosphere(double temperatureK, Vec3d windMps = default)
        {
            this.temperatureK = temperatureK;
            this.windMps = windMps;
        }

        public AtmosphereSample Sample(Vec3d positionM, double simTimeS)
        {
            double density = PressurePa / (GasConstantAir * temperatureK);
            double speedOfSound = Math.Sqrt(Gamma * GasConstantAir * temperatureK);
            return new AtmosphereSample
            {
                DensityKgM3 = density,
                TemperatureK = temperatureK,
                SpeedOfSoundMps = speedOfSound,
                WindMps = windMps
            };
        }
    }

    [Fact]
    public void BallisticDefinitionEvaluateMethodsRejectNonfiniteInputs()
    {
        var def = new BallisticDefinition(
            BallisticKind.Chaff, 0.25, 0.05, 0.0,
            [new OrdnanceDragPoint(0.0, 1.0), new OrdnanceDragPoint(2.0, 1.5)],
            new BallisticDecoyParameters(1.0, 5.0, 4.0, 10.0));
        Assert.Throws<ArgumentOutOfRangeException>(() => def.EvaluateCd(double.NaN));
        Assert.Throws<ArgumentOutOfRangeException>(() => def.EvaluateAreaM2(double.PositiveInfinity));
        Assert.Throws<ArgumentOutOfRangeException>(() => def.EvaluateActive(double.NegativeInfinity));
        Assert.Throws<ArgumentOutOfRangeException>(() => def.EvaluateIntensity(double.NaN));
    }
}
