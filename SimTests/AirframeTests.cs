using System;
using System.IO;
using SimCli;
using SimCore;
using SimCore.Contracts;
using Xunit;

namespace SimTests;

public sealed class AirframeTests
{
    private const double Dt = 1.0 / 120;

    [Fact]
    public void SymmetricFlowAndDirectControlsHaveExpectedSigns()
    {
        AirframeDefinition definition = Define();
        var state = Initial() with { VelocityMps = new Vec3d(0, 60, -3) };
        var air = new ConstantAir(default);
        FlightLoads trim = FlightDynamics.Evaluate(definition, air, state, default, 0);
        Assert.True(trim.ForceBodyN.X < 0);
        Assert.True(trim.ForceBodyN.Z < 0);
        Assert.Equal(0, trim.MomentBodyNm.X, 10);
        Assert.Equal(0, trim.MomentBodyNm.Z, 10);

        FlightLoads controls = FlightDynamics.Evaluate(definition, air, state,
            new PlayerInput { RollLin = 0.3, PitchLin = 0.3, YawLin = 0.3 }, 0);
        Assert.True(controls.MomentBodyNm.X > trim.MomentBodyNm.X);
        Assert.True(controls.MomentBodyNm.Y > trim.MomentBodyNm.Y);
        Assert.True(controls.MomentBodyNm.Z > trim.MomentBodyNm.Z);

        FlightLoads rollRate = FlightDynamics.Evaluate(definition, air,
            state with { BodyRatesRadps = new Vec3d(0.5, 0, 0) }, default, 0);
        Assert.True(rollRate.MomentBodyNm.X < 0);
    }

    [Theory]
    [InlineData(-12)]
    [InlineData(0)]
    [InlineData(5)]
    public void SteadyCrosswindZeroSideForceHeadingMatchesGeometricCrab(double eastWind)
    {
        AirframeDefinition definition = Define();
        FlightState northbound = Initial();
        var air = new ConstantAir(new Vec3d(eastWind, 0, 0));
        FlightLoads Loads(double heading) => FlightDynamics.Evaluate(definition, air,
            northbound with { BodyToWorld = FrameRotation.BodyToWorld(heading, 0, 0) }, default, 0);

        double low = -0.3;
        double high = 0.3;
        Assert.True(Loads(low).ForceBodyN.Y < 0);
        Assert.True(Loads(high).ForceBodyN.Y > 0);
        for (int i = 0; i < 50; i++)
        {
            double mid = (low + high) / 2;
            if (Loads(mid).ForceBodyN.Y > 0)
            {
                high = mid;
            }
            else
            {
                low = mid;
            }
        }

        double crab = (low + high) / 2;
        Assert.Equal(Math.Atan2(-eastWind, northbound.VelocityMps.Y), crab, 12);
        Assert.InRange(Math.Abs(Loads(crab).MomentBodyNm.Z), 0, 1e-8);
    }

    [Fact]
    public void CrosswindAndEquivalentGroundVelocityProduceSameLoads()
    {
        AirframeDefinition definition = Define();
        FlightState state = Initial();
        FlightLoads wind = FlightDynamics.Evaluate(definition, new ConstantAir(new Vec3d(5, 0, 0)), state, default, 0);
        FlightLoads still = FlightDynamics.Evaluate(definition, new ConstantAir(default),
            state with { VelocityMps = new Vec3d(-5, 60, 0) }, default, 0);
        Assert.Equal(still, wind);
        Assert.True(wind.ForceBodyN.Y > 0);
        Assert.True(wind.MomentBodyNm.Z < 0);
    }

    [Fact]
    public void FlightTickReplaysRestoresAndClonesWithoutAllocating()
    {
        var setup = new FlightSetup(Define(), new ConstantAir(default), "airframe.simdef", "air.simdef");
        var world = new SimWorld(Dt, 7, 4, 4, 23, setup, Initial());
        var replay = new SimWorld(Dt, 7, 4, 4, 23, setup, Initial());
        var scratch = new SimWorld(Dt, 7, 4, 4, 23, setup, Initial());
        var input = new PlayerInput { ThrottleLin = 0.4, PitchLin = 0.04, RollLin = 0.04 };
        SimWorld.AdvanceSteps(ref world, in input, 120, Dt);
        Assert.True(world.Position.Y > 0);
        Assert.NotEqual(Initial().BodyToWorld, world.AirframeState.BodyToWorld);
        Assert.Equal(1, QuaternionLengthSquared(world.AirframeState.BodyToWorld), 12);
        SimSnapshot snap = SimWorld.CaptureSnapshot(in world);
        SimWorld.AdvanceSteps(ref world, in input, 120, Dt);
        SimWorld.AdvanceSteps(ref replay, in input, 240, Dt);
        byte[] reference = Digest(world);
        Assert.Equal(reference, Digest(replay));
        Assert.True(SimWorld.TryRestoreSnapshot(in snap, ref replay));
        SimWorld.AdvanceSteps(ref replay, in input, 120, Dt);
        Assert.Equal(reference, Digest(replay));
        SimWorld.CloneForScratch(in world, ref scratch);
        SimWorld.AdvanceSteps(ref scratch, in input, 20, Dt);
        Assert.Equal(reference, Digest(world));
        Assert.NotEqual(reference, Digest(scratch));

        var other = new SimWorld(Dt, 7, 4, 4, 23, setup with { AirframePath = "other.simdef" }, Initial());
        Assert.False(SimWorld.TryRestoreSnapshot(in snap, ref other));

        SimWorld.AdvanceSteps(ref world, in input, 2000, Dt);
        long before = GC.GetAllocatedBytesForCurrentThread();
        SimWorld.AdvanceSteps(ref world, in input, 1000, Dt);
        long allocation = GC.GetAllocatedBytesForCurrentThread() - before;
        Assert.Equal(0, allocation);
    }

    [Fact]
    public void BakedFixtureLoadsThroughTheNormalAssetEntryPoint()
    {
        string configRoot = Path.Combine(AppContext.BaseDirectory, "FlightFixtures");
        SimDefSet assets = ConfigBaker.VerifyDirectory(configRoot);
        SimWorld world = SimWorld.CreateFlight(Dt, 7, 4, 4, assets, "synthetic-airframe.simdef",
            "air.simdef", Initial());
        SimWorld.AdvanceSteps(ref world, default, 10, Dt);
        Assert.True(world.Position.Y > 0);
        Assert.Equal(assets.ConfigSetHash, world.ConfigSetHash);

        string validYaml = File.ReadAllText(Path.Combine(configRoot, "synthetic-airframe.yaml"));
        string bad = validYaml.Replace("mass_kg: 1000", "mass_kg: -1", StringComparison.Ordinal);
        Assert.Throws<InvalidDataException>(() => ConfigBaker.Bake(bad));

        // Raw-binary SimDef.Load rejection tested separately by mutating zero_fuel_mass_kg in baked bytes.
        byte[] rawBytes = ConfigBaker.Bake(validYaml);
        BitConverter.TryWriteBytes(rawBytes.AsSpan(SimDef.HeaderSize + SimDef.SectionHeaderSize, sizeof(double)), -1.0);
        Assert.Throws<InvalidDataException>(() => SimDef.Load(new System.Collections.Generic.Dictionary<string, ReadOnlyMemory<byte>>
        {
            ["bad_raw.simdef"] = rawBytes
        }));
    }

    [Fact]
    public void ZeroIncidenceDragUsesTheBaselineCoefficient()
    {
        FlightLoads loads = FlightDynamics.Evaluate(Define(), new ConstantAir(default), Initial(), default, 0);
        const double pressurePa = 0.5 * 1.225 * 60 * 60;
        const double areaTimesBaselineDrag = 2 * 8 * 0.03 + 2 * 0.02 + 1.5 * 0.02 + 0.3;
        Assert.Equal(-pressurePa * areaTimesBaselineDrag, loads.ForceBodyN.X, 8);
        Assert.True(loads.ForceBodyN.Z < 0);
    }

    [Fact]
    public void FlightScratchRejectsMissingScaffoldAndDifferentlyConfiguredDestinations()
    {
        var setup = new FlightSetup(Define(), new ConstantAir(default), "airframe.simdef", "air.simdef");
        var world = new SimWorld(Dt, 7, 4, 4, 23, setup, Initial());
        var scaffold = new SimWorld(Dt, 7, 4, 4, 23);
        var other = new SimWorld(Dt, 7, 4, 4, 23, setup with { AirframePath = "other.simdef" }, Initial());
        SimWorld missing = null!;
        byte[] sourceDigest = Digest(world);
        byte[] scaffoldDigest = Digest(scaffold);
        byte[] otherDigest = Digest(other);
        Assert.Throws<ArgumentNullException>(() => SimWorld.CloneForScratch(in world, ref missing));
        Assert.Throws<ArgumentException>(() => SimWorld.CloneForScratch(in world, ref scaffold));
        Assert.Throws<ArgumentException>(() => SimWorld.CloneForScratch(in world, ref other));
        Assert.Null(missing);
        Assert.Equal(sourceDigest, Digest(world));
        Assert.Equal(scaffoldDigest, Digest(scaffold));
        Assert.Equal(otherDigest, Digest(other));
    }

    private static double QuaternionLengthSquared(Quatd q) => q.X * q.X + q.Y * q.Y + q.Z * q.Z + q.W * q.W;

    private static byte[] Digest(SimWorld world)
    {
        var bytes = new byte[32];
        SimWorld.ComputeStateHash(in world, bytes);
        return bytes;
    }

    private static FlightState Initial() => new(new Vec3d(0, 0, 1000), new Vec3d(0, 60, 0),
        FrameRotation.BodyToWorld(0, 0, 0), default);

    private static AirframeDefinition Define() => new(1000, new Vec3d(1600, 2100, 3200), 1800,
        new AeroStation(new Vec3d(0, 3, 0), 8, 0.25, 4.5, 0.03, 0.05, 0.25, 0.2),
        new AeroStation(new Vec3d(-4, 0, 0), 2, 0, 2.8, 0.02, 0.05, 0.25, 0.25),
        new AeroStation(new Vec3d(-4, 0, -0.5), 1.5, 0, 2.8, 0.02, 0.05, 0.25, 0.2),
        new AeroStation(default, 1, 0, 0, 0.3, 0, 0, 0));

    private sealed class ConstantAir(Vec3d wind) : IAtmosphereService
    {
        public AtmosphereSample Sample(Vec3d positionM, double simTimeS) => new()
        {
            TemperatureK = 288.15,
            DensityKgM3 = 1.225,
            SpeedOfSoundMps = 340,
            WindMps = wind
        };
    }
}
