using System;
using System.Buffers.Binary;
using System.Collections.Generic;
using System.IO;
using SimCli;
using SimCore;
using SimCore.Contracts;
using Xunit;

namespace SimTests;

public sealed class OrdnanceTests
{
    private const double Dt = 1.0 / 120.0;
    private static readonly string[] PackFiles = ["air.simdef", "ord.simdef"];

    [Fact]
    public void DefinitionValidatesInputsAndEvaluatesCurveAndStages()
    {
        var def = CreateSyntheticDefinition();

        Assert.Equal(55.0, def.DryMassKg, 6);
        Assert.Equal(0.25, def.EvaluateCd(0.0), 6);
        Assert.Equal(0.25, def.EvaluateCd(-0.5), 6);
        Assert.Equal(0.465, def.EvaluateCd(1.0), 6);
        Assert.Equal(0.42, def.EvaluateCd(5.0), 6);

        Assert.Equal(85.0, def.EvaluateMassKg(0.0), 6);
        Assert.Equal(75.0, def.EvaluateMassKg(1.0), 6);
        Assert.Equal(65.0, def.EvaluateMassKg(2.0), 6);
        Assert.Equal(60.0, def.EvaluateMassKg(3.5), 6);
        Assert.Equal(55.0, def.EvaluateMassKg(5.0), 6);
        Assert.Equal(55.0, def.EvaluateMassKg(10.0), 6);

        Assert.Equal(12000.0, def.EvaluateThrustN(0.5, OrdnanceDefinition.StandardSeaLevelPressurePa), 6);
        Assert.Equal(13500.0, def.EvaluateThrustN(0.5, 0.0), 6);
        Assert.Equal(3300.0, def.EvaluateThrustN(2.5, OrdnanceDefinition.StandardSeaLevelPressurePa * 0.5), 6);
        Assert.Equal(0.0, def.EvaluateThrustN(5.0, 0.0), 6);

        // Pressure above sea level floors thrust at zero rather than going negative.
        var lowSl = new OrdnanceDefinition(
            10.0, 0.1, 1.0, 0.01, 1.0, 1.0, 0.1, new Vec3d(0.1, 0.1, 0.1),
            new[] { new OrdnanceDragPoint(0.0, 0.2), new OrdnanceDragPoint(1.0, 0.2) },
            new[] { new OrdnanceMotorStage(0.0, 1.0, 1.0, 100.0, 1000.0) });
        Assert.Equal(0.0, lowSl.EvaluateThrustN(0.5, OrdnanceDefinition.StandardSeaLevelPressurePa * 2.0), 6);

        Assert.Throws<ArgumentException>(() => new OrdnanceDefinition(
            10.0, 0.1, 1.0, 0.01, 1.0, 1.0, 0.1, new Vec3d(0.1, 0.1, 0.1),
            new[] { new OrdnanceDragPoint(0.0, 0.2) },
            ReadOnlySpan<OrdnanceMotorStage>.Empty));

        Assert.Throws<ArgumentException>(() => new OrdnanceDefinition(
            10.0, 0.1, 1.0, 0.01, 1.0, 1.0, 0.1, new Vec3d(0.1, 0.1, 0.1),
            new[] { new OrdnanceDragPoint(0.0, 0.2), new OrdnanceDragPoint(1.0, 0.2) },
            new[] { new OrdnanceMotorStage(0.0, 1.0, 10.0, 100.0, 200.0) }));
    }

    [Fact]
    public void BakeAndLoadOrdnancePackRoundTripsDeterministically()
    {
        string tempDir = Path.Combine(Path.GetTempPath(), $"skydwell-ordnance-{Guid.NewGuid():N}");
        Directory.CreateDirectory(tempDir);
        try
        {
            string airYaml = Path.Combine(AppContext.BaseDirectory, "FlightFixtures", "air.yaml");
            string ordYaml = Path.Combine(AppContext.BaseDirectory, "OrdnanceFixtures", "synthetic-ordnance.yaml");
            string airPack = Path.Combine(tempDir, "air.simdef");
            string ordPack = Path.Combine(tempDir, "ord.simdef");

            byte[] airBytes = ConfigBaker.Bake(File.ReadAllText(airYaml));
            string ordText = File.ReadAllText(ordYaml);
            byte[] firstBytes = ConfigBaker.Bake(ordText);
            Assert.Equal(firstBytes, ConfigBaker.Bake(ordText));

            File.WriteAllBytes(airPack, airBytes);
            File.WriteAllBytes(ordPack, firstBytes);

            SimDefSet loaded = SimDef.LoadDirectory(tempDir, PackFiles);
            Assert.True(loaded.Ordnances.TryGetValue("ord.simdef", out OrdnanceDefinition? def));
            Assert.Equal(85.0, def.LaunchMassKg, 6);
            Assert.Equal(55.0, def.DryMassKg, 6);
            Assert.Equal(0.25, def.DistFromCmToStabM, 6);
            Assert.Equal(0.0, def.UnguidedCnAlphaPerRad, 12);
            Assert.Equal(4, def.DragCurve.Length);
            Assert.Equal(2, def.MotorStages.Length);

            // Reject truncated/corrupted binary payload.
            byte[] bad = (byte[])firstBytes.Clone();
            BinaryPrimitives.WriteUInt32LittleEndian(bad.AsSpan(bad.Length - 4), 0u);
            var badMap = new Dictionary<string, ReadOnlyMemory<byte>>
            {
                ["air.simdef"] = File.ReadAllBytes(airPack),
                ["ord.simdef"] = bad,
            };
            Assert.Throws<InvalidDataException>(() => SimDef.Load(badMap));
        }
        finally
        {
            Directory.Delete(tempDir, recursive: true);
        }
    }

    [Fact]
    public void TrackEstimateLegacyConstructorAndAngleRateFactoryEnforceContract()
    {
        var position = new Vec3d(3000, 400, 5000);
        var velocity = new Vec3d(0, 50, 0);
        var acceleration = new Vec3d(0, 2, 0);
        var legacy = new OrdnanceTrackEstimate(true, position, velocity, acceleration);
        Assert.True(legacy.Valid);
        Assert.Equal(position, legacy.PositionM);
        Assert.Equal(velocity, legacy.VelocityMps);
        Assert.Equal(acceleration, legacy.AccelerationMps2);
        Assert.Equal(OrdnanceTrackKind.Cartesian3D, legacy.Kind);
        Assert.Equal(default, legacy.LosDirWorld);
        Assert.Equal(default, legacy.LosRateRadpsWorld);
        Assert.Equal(0.0, legacy.ClosingSpeedMps);

        var losDir = new Vec3d(1, 0, 0);
        var losRate = new Vec3d(0, 0.025, -0.01);
        OrdnanceTrackEstimate angleOnly = OrdnanceTrackEstimate.FromAngleRate(losDir, losRate, 420.5);
        Assert.True(angleOnly.Valid);
        Assert.Equal(OrdnanceTrackKind.AngleRateOnly, angleOnly.Kind);
        Assert.Equal(default, angleOnly.PositionM);
        Assert.Equal(default, angleOnly.VelocityMps);
        Assert.Equal(default, angleOnly.AccelerationMps2);
        Assert.Equal(losDir, angleOnly.LosDirWorld);
        Assert.Equal(losRate, angleOnly.LosRateRadpsWorld);
        Assert.Equal(420.5, angleOnly.ClosingSpeedMps);

        OrdnanceTrackEstimate unmeasured = OrdnanceTrackEstimate.FromAngleRate(losDir, losRate);
        Assert.Equal(0.0, unmeasured.ClosingSpeedMps);
        OrdnanceTrackEstimate receding = OrdnanceTrackEstimate.FromAngleRate(losDir, losRate, -25.0);
        Assert.Equal(-25.0, receding.ClosingSpeedMps);

        Assert.Throws<ArgumentOutOfRangeException>(() =>
            OrdnanceTrackEstimate.FromAngleRate(new Vec3d(0, 0, 0), losRate));
        Assert.Throws<ArgumentOutOfRangeException>(() =>
            OrdnanceTrackEstimate.FromAngleRate(new Vec3d(2, 0, 0), losRate));
        Assert.Throws<ArgumentOutOfRangeException>(() =>
            OrdnanceTrackEstimate.FromAngleRate(new Vec3d(double.NaN, 0, 0), losRate));
        Assert.Throws<ArgumentOutOfRangeException>(() =>
            OrdnanceTrackEstimate.FromAngleRate(losDir, new Vec3d(0, double.PositiveInfinity, 0)));
        Assert.Throws<ArgumentOutOfRangeException>(() =>
            OrdnanceTrackEstimate.FromAngleRate(losDir, losRate, double.NaN));
    }

    [Fact]
    public void WeathercockStabilityRestoresNoseAndDampingReducesRate()
    {
        SimDefSet assets = LoadSyntheticAssets(distFromCmToStabM: 0.35, hasMotor: false);
        var pitchUp = QuatdFromAxisAngle(new Vec3d(0, 1, 0), -0.1);
        var initial = new OrdnanceState(
            new Vec3d(0, 0, 1000),
            new Vec3d(300, 0, 0),
            pitchUp,
            new Vec3d(0, 0, 0),
            0.0);

        SimWorld stableWorld = SimWorld.CreateOrdnance(Dt, 1, 4, 8, assets, "ord.simdef", "air.simdef", in initial);
        SimWorld.AdvanceSteps(ref stableWorld, default, 1, Dt);
        // Pitching nose-up (negative Y rotation) must generate positive Y torque (nose-down restoring rate).
        Assert.True(stableWorld.OrdnanceState.BodyRatesRadps.Y > 0);

        SimDefSet neutralAssets = LoadSyntheticAssets(distFromCmToStabM: 0.0, hasMotor: false);
        var spinning = new OrdnanceState(
            new Vec3d(0, 0, 1000),
            new Vec3d(300, 0, 0),
            new Quatd(0, 0, 0, 1),
            new Vec3d(0, 2.0, 0),
            0.0);
        SimWorld dampedWorld = SimWorld.CreateOrdnance(Dt, 1, 4, 8, neutralAssets, "ord.simdef", "air.simdef", in spinning);
        SimWorld.AdvanceSteps(ref dampedWorld, default, 120, Dt);
        Assert.InRange(dampedWorld.OrdnanceState.BodyRatesRadps.Y, 0.0, 1.95);
    }

    [Fact]
    public void UnguidedCnAlphaAuthoredFieldProducesLiftAndRestoringMoment()
    {
        SimDefSet neutralAssets = LoadSyntheticAssets(distFromCmToStabM: 0.35, hasMotor: false);
        SimDefSet liftedAssets = LoadSyntheticAssets(distFromCmToStabM: 0.35, hasMotor: false, cnAlphaPerRad: 20.0);
        Assert.True(neutralAssets.Ordnances.TryGetValue("ord.simdef", out OrdnanceDefinition? neutralDef));
        Assert.True(liftedAssets.Ordnances.TryGetValue("ord.simdef", out OrdnanceDefinition? liftedDef));
        Assert.Equal(0.0, neutralDef.UnguidedCnAlphaPerRad, 12);
        Assert.Equal(20.0, liftedDef.UnguidedCnAlphaPerRad, 12);
        Assert.Throws<InvalidDataException>(() =>
            LoadSyntheticAssets(distFromCmToStabM: 0.35, hasMotor: false, cnAlphaPerRad: -1.0));

        var pitchUp = QuatdFromAxisAngle(new Vec3d(0, 1, 0), -0.1);
        var initial = new OrdnanceState(
            new Vec3d(0, 0, 1000),
            new Vec3d(300, 0, 0),
            pitchUp,
            new Vec3d(0, 0, 0),
            0.0);
        SimWorld neutralWorld = SimWorld.CreateOrdnance(Dt, 1, 4, 8, neutralAssets, "ord.simdef", "air.simdef", in initial);
        SimWorld liftedWorld = SimWorld.CreateOrdnance(Dt, 1, 4, 8, liftedAssets, "ord.simdef", "air.simdef", in initial);
        SimWorld.AdvanceSteps(ref neutralWorld, default, 1, Dt);
        SimWorld.AdvanceSteps(ref liftedWorld, default, 1, Dt);

        // Positive Cn_alpha produces upward normal force (body lift) and a stronger restoring pitch rate.
        Assert.True(liftedWorld.OrdnanceState.VelocityMps.Z > neutralWorld.OrdnanceState.VelocityMps.Z,
            $"Expected Cn_alpha lift to increase upward velocity ({neutralWorld.OrdnanceState.VelocityMps.Z:E3} -> {liftedWorld.OrdnanceState.VelocityMps.Z:E3}).");
        Assert.True(liftedWorld.OrdnanceState.BodyRatesRadps.Y > neutralWorld.OrdnanceState.BodyRatesRadps.Y,
            "Expected Cn_alpha at the aft aero center to add nose-down restoring rate for a nose-up initial attitude.");

        // Early in flight the normal force/weathercock should align the body faster than drag-only.
        SimWorld.AdvanceSteps(ref neutralWorld, default, 11, Dt);
        SimWorld.AdvanceSteps(ref liftedWorld, default, 11, Dt);
        static double AngleToVelocity(in OrdnanceState state)
        {
            Vec3d forward = FrameRotation.Rotate(state.BodyToWorld, new Vec3d(1, 0, 0));
            double speed = Math.Sqrt((state.VelocityMps.X * state.VelocityMps.X) + (state.VelocityMps.Y * state.VelocityMps.Y) + (state.VelocityMps.Z * state.VelocityMps.Z));
            double dot = ((forward.X * state.VelocityMps.X) + (forward.Y * state.VelocityMps.Y) + (forward.Z * state.VelocityMps.Z)) / Math.Max(1e-12, speed);
            return Math.Acos(Math.Clamp(dot, -1.0, 1.0));
        }

        OrdnanceState liftedState = liftedWorld.OrdnanceState;
        OrdnanceState neutralState = neutralWorld.OrdnanceState;
        double liftedAngle = AngleToVelocity(in liftedState);
        double neutralAngle = AngleToVelocity(in neutralState);
        Assert.True(liftedAngle < neutralAngle,
            $"Expected Cn_alpha weathercock restoring moment to reduce body-to-velocity angle versus drag-only (lifted {liftedAngle:E4}, neutral {neutralAngle:E4}).");
    }

    [Fact]
    public void ZeroAirspeedHasZeroAerodynamicLoadsAndMotorAccelerates()
    {
        SimDefSet unpowered = LoadSyntheticAssets(distFromCmToStabM: 0.25, hasMotor: false);
        Vec3d windAtStart = unpowered.Atmospheres["air.simdef"].Sample(new Vec3d(0, 0, 1000), 0.0).WindMps;
        var atRestInAir = new OrdnanceState(
            new Vec3d(0, 0, 1000),
            windAtStart,
            new Quatd(0, 0, 0, 1),
            new Vec3d(0, 0, 0),
            0.0);

        SimWorld dropWorld = SimWorld.CreateOrdnance(Dt, 1, 4, 8, unpowered, "ord.simdef", "air.simdef", in atRestInAir);
        SimWorld.AdvanceSteps(ref dropWorld, default, 1, Dt);
        Assert.Equal(windAtStart.X, dropWorld.OrdnanceState.VelocityMps.X, 12);
        Assert.Equal(windAtStart.Y, dropWorld.OrdnanceState.VelocityMps.Y, 12);
        Assert.Equal(windAtStart.Z - 9.80665 * Dt, dropWorld.OrdnanceState.VelocityMps.Z, 10);
        Assert.Equal(0.0, dropWorld.OrdnanceState.BodyRatesRadps.Y, 12);

        SimDefSet powered = LoadSyntheticAssets(distFromCmToStabM: 0.25, hasMotor: true);
        var atRest = new OrdnanceState(
            new Vec3d(0, 0, 1000),
            new Vec3d(0, 0, 0),
            new Quatd(0, 0, 0, 1),
            new Vec3d(0, 0, 0),
            0.0);
        SimWorld rocketWorld = SimWorld.CreateOrdnance(Dt, 1, 4, 8, powered, "ord.simdef", "air.simdef", in atRest);
        SimWorld.AdvanceSteps(ref rocketWorld, default, 120, Dt);
        Assert.True(rocketWorld.OrdnanceState.VelocityMps.X > 150.0);
    }

    [Fact]
    public void SnapshotScratchDeterminismAndZeroAllocationHold()
    {
        SimDefSet assets = LoadSyntheticAssets(distFromCmToStabM: 0.25, hasMotor: true);
        var initial = new OrdnanceState(
            new Vec3d(0, 0, 2000),
            new Vec3d(250, 0, 0),
            new Quatd(0, 0, 0, 1),
            new Vec3d(0.1, -0.05, 0.02),
            0.0);

        SimWorld continuous = SimWorld.CreateOrdnance(Dt, 42, 4, 8, assets, "ord.simdef", "air.simdef", in initial);
        SimWorld.AdvanceSteps(ref continuous, default, 120, Dt);
        SimSnapshot snapshot = SimWorld.CaptureSnapshot(in continuous);
        Assert.Equal(8u, snapshot.Header.SchemaVersion);

        SimWorld.AdvanceSteps(ref continuous, default, 180, Dt);
        byte[] expectedDigest = new byte[32];
        SimWorld.ComputeStateHash(in continuous, expectedDigest);

        SimWorld restored = SimWorld.CreateOrdnance(Dt, 42, 4, 8, assets, "ord.simdef", "air.simdef", in initial);
        Assert.True(SimWorld.TryRestoreSnapshot(in snapshot, ref restored));
        SimWorld.AdvanceSteps(ref restored, default, 180, Dt);
        byte[] restoredDigest = new byte[32];
        SimWorld.ComputeStateHash(in restored, restoredDigest);
        Assert.Equal(expectedDigest, restoredDigest);

        SimWorld scratch = SimWorld.CreateOrdnance(Dt, 42, 4, 8, assets, "ord.simdef", "air.simdef", in initial);
        SimWorld.CloneForScratch(in restored, ref scratch);
        SimWorld.AdvanceSteps(ref scratch, default, 30, Dt);
        byte[] afterScratchDigest = new byte[32];
        SimWorld.ComputeStateHash(in restored, afterScratchDigest);
        Assert.Equal(expectedDigest, afterScratchDigest);

        // Allocation gate after warmup.
        SimWorld.AdvanceSteps(ref scratch, default, 10, Dt);
        int gen0Before = GC.CollectionCount(0);
        long bytesBefore = GC.GetAllocatedBytesForCurrentThread();
        SimWorld.AdvanceSteps(ref scratch, default, 60, Dt);
        long allocated = GC.GetAllocatedBytesForCurrentThread() - bytesBefore;
        int gen0After = GC.CollectionCount(0);
        Assert.Equal(0, allocated);
        Assert.Equal(gen0Before, gen0After);
    }

    [Fact]
    public void NonfiniteOverflowThrowsInvalidOperationException()
    {
        SimDefSet assets = LoadSyntheticAssets(distFromCmToStabM: 0.25, hasMotor: false);
        var extreme = new OrdnanceState(
            new Vec3d(0, 0, 1000),
            new Vec3d(1e155, 0, 0),
            new Quatd(0, 0, 0, 1),
            new Vec3d(0, 0, 0),
            0.0);

        SimWorld world = SimWorld.CreateOrdnance(Dt, 1, 4, 8, assets, "ord.simdef", "air.simdef", in extreme);
        Assert.Throws<InvalidOperationException>(() => SimWorld.AdvanceSteps(ref world, default, 1, Dt));
    }

    private static OrdnanceDefinition CreateSyntheticDefinition() =>
        new(
            85.0,
            0.25,
            42.0,
            0.0127,
            2.87,
            1.0,
            0.25,
            new Vec3d(0.1, 0.1, 0.1),
            new[]
            {
                new OrdnanceDragPoint(0.0, 0.25),
                new OrdnanceDragPoint(0.8, 0.28),
                new OrdnanceDragPoint(1.2, 0.65),
                new OrdnanceDragPoint(3.0, 0.42),
            },
            new[]
            {
                new OrdnanceMotorStage(0.0, 2.0, 20.0, 12000.0, 13500.0),
                new OrdnanceMotorStage(2.0, 3.0, 10.0, 3000.0, 3600.0),
            });

    private static SimDefSet LoadSyntheticAssets(double distFromCmToStabM, bool hasMotor, double? cnAlphaPerRad = null)
    {
        string tempDir = Path.Combine(Path.GetTempPath(), $"skydwell-ord-assets-{Guid.NewGuid():N}");
        Directory.CreateDirectory(tempDir);
        try
        {
            string airYaml = Path.Combine(AppContext.BaseDirectory, "FlightFixtures", "air.yaml");
            string ordYaml = Path.Combine(tempDir, "ord.yaml");
            string motorBlock = hasMotor
                ? """
                  motor:
                    stages:
                      - delay_s: 0.0
                        burn_time_s: 2.0
                        propellant_mass_kg: 20.0
                        sea_level_thrust_n: 12000.0
                        vacuum_thrust_n: 13500.0
                  """
                : string.Empty;
            string cnAlphaLine = cnAlphaPerRad is { } cnAlphaValue
                ? $"  cn_alpha_per_rad: {cnAlphaValue.ToString("R", System.Globalization.CultureInfo.InvariantCulture)}"
                : string.Empty;

            File.WriteAllText(ordYaml, $"""
                role: ordnance
                launch_mass_kg: 85.0
                inertia_kgm2: [0.25, 42.0]
                reference:
                  area_m2: 0.0127
                  length_m: 2.87
                aero:
                  cx_k_lin: 1.0
                  dist_from_cm_to_stab_m: {distFromCmToStabM.ToString(System.Globalization.CultureInfo.InvariantCulture)}
                {cnAlphaLine}
                  wdk_lin: [0.1, 0.1, 0.1]
                  drag_curve:
                    - [0.0, 0.25]
                    - [0.8, 0.28]
                    - [1.2, 0.65]
                    - [3.0, 0.42]
                {motorBlock}
                """);

            string airPack = Path.Combine(tempDir, "air.simdef");
            string ordPack = Path.Combine(tempDir, "ord.simdef");
            File.WriteAllBytes(airPack, ConfigBaker.Bake(File.ReadAllText(airYaml)));
            File.WriteAllBytes(ordPack, ConfigBaker.Bake(File.ReadAllText(ordYaml)));
            return SimDef.LoadDirectory(tempDir, PackFiles);
        }
        finally
        {
            Directory.Delete(tempDir, recursive: true);
        }
    }

    private static Quatd QuatdFromAxisAngle(Vec3d axis, double angleRad)
    {
        (double sin, double cos) = Math.SinCos(angleRad * 0.5);
        return new Quatd(axis.X * sin, axis.Y * sin, axis.Z * sin, cos);
    }
}
