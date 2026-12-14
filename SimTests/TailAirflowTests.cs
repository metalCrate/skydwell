using System;
using System.Buffers.Binary;
using System.Collections.Generic;
using System.IO;
using SimCli;
using SimCore;
using SimCore.Contracts;
using Xunit;

namespace SimTests;

public sealed class TailAirflowTests
{
    private const double Dt = 1.0 / 120;
    private static readonly Quatd Identity = new(0, 0, 0, 1);

    [Theory]
    [InlineData(false, 0.1)]
    [InlineData(true, 0.2)]
    public void TailLoadAndMomentFollowTheLaggedIncidenceAndLocalMach(bool vertical, double timeConstant)
    {
        AirframeDefinition aircraft = MakeDefinition(vertical ? 0 : timeConstant, vertical ? timeConstant : 0);
        FlightState straight = State(new Vec3d(60, 0, 0));
        TailFlowState filter = default;
        _ = FlightDynamics.Evaluate(aircraft, new TestAir(), straight, default, 0, Dt, ref filter);

        const double incidence = 0.16;
        double forward = 60 * Math.Cos(incidence);
        double lateral = 60 * Math.Sin(incidence);
        FlightState angled = State(vertical ? new Vec3d(forward, lateral, 0) : new Vec3d(forward, 0, lateral));
        FlightLoads first = FlightDynamics.Evaluate(aircraft, new TestAir(), angled, default, Dt, Dt, ref filter);
        // Local Mach 0.6 interpolates to a 0.75 lift-slope multiplier.
        double expectedAngle = incidence * (1 - Math.Exp(-Dt / timeConstant));
        double expectedForce = -0.5 * 1.2 * 60 * 60 * 2 * (3 * 0.75 * expectedAngle) * Math.Cos(incidence);
        Assert.Equal(expectedAngle, vertical ? filter.Vertical.IncidenceRad : filter.Horizontal.IncidenceRad, 12);
        Assert.Equal(expectedForce, vertical ? first.ForceBodyN.Y : first.ForceBodyN.Z, 8);
        Assert.Equal(vertical ? -4 * expectedForce : 4 * expectedForce,
            vertical ? first.MomentBodyNm.Z : first.MomentBodyNm.Y, 8);

        _ = FlightDynamics.Evaluate(aircraft, new TestAir(), angled, default, 2 * Dt, Dt, ref filter);
        Assert.Equal(incidence * (1 - Math.Exp(-2 * Dt / timeConstant)),
            vertical ? filter.Vertical.IncidenceRad : filter.Horizontal.IncidenceRad, 12);
    }

    [Fact]
    public void FirstFlowSeedsEachTailAndZeroFlowPreservesMemory()
    {
        AirframeDefinition aircraft = MakeDefinition(0.1, 0.2);
        TailFlowState filter = default;
        FlightState stopped = State(default);
        FlightLoads stoppedLoads = FlightDynamics.Evaluate(aircraft, new TestAir(), stopped, default, 0, Dt, ref filter);
        Assert.Equal(default, stoppedLoads);
        Assert.Equal(default, filter);

        FlightState moving = State(new Vec3d(60, 5, 6));
        _ = FlightDynamics.Evaluate(aircraft, new TestAir(), moving, default, Dt, Dt, ref filter);
        Assert.True(filter.Horizontal.Initialized);
        Assert.True(filter.Vertical.Initialized);
        Assert.Equal(Math.Atan2(6, 60), filter.Horizontal.IncidenceRad, 12);
        Assert.Equal(Math.Atan2(5, double.Hypot(60, 6)), filter.Vertical.IncidenceRad, 12);
        TailFlowState previous = filter;
        _ = FlightDynamics.Evaluate(aircraft, new TestAir(), stopped, default, 2 * Dt, Dt, ref filter);
        Assert.Equal(previous, filter);
    }

    [Fact]
    public void DirectControlDoesNotEnterAirflowMemory()
    {
        AirframeDefinition aircraft = MakeDefinition(0.1, 0.2);
        FlightState state = State(new Vec3d(60, 0, 0));
        TailFlowState filter = default;
        FlightLoads loads = FlightDynamics.Evaluate(aircraft, new TestAir(), state,
            new PlayerInput { PitchLin = 0.5, YawLin = 0.5 }, 0, Dt, ref filter);
        Assert.Equal(0, filter.Horizontal.IncidenceRad);
        Assert.Equal(0, filter.Vertical.IncidenceRad);
        Assert.True(loads.MomentBodyNm.Y > 0);
        Assert.True(loads.MomentBodyNm.Z > 0);
    }

    [Fact]
    public void LaggedFlightHashSnapshotAndScratchPreserveFilterMemory()
    {
        AirframeDefinition aircraft = MakeDefinition(0.12, 0.22);
        var setup = new FlightSetup(aircraft, new TestAir(), "airframe.simdef", "air.simdef");
        FlightState initial = State(new Vec3d(60, 5, 6));
        var world = new SimWorld(Dt, 7, 4, 4, 23, setup, initial);
        var scratch = new SimWorld(Dt, 7, 4, 4, 23, setup, initial);
        var legacy = new SimWorld(Dt, 7, 4, 4, 23, setup with { Definition = MakeDefinition(0, 0) }, initial);
        var input = new PlayerInput { ThrottleLin = 0.4 };
        SimWorld.AdvanceSteps(ref world, in input, 20, Dt);
        SimSnapshot capture = SimWorld.CaptureSnapshot(in world);
        Assert.Equal(3u, capture.Header.SchemaVersion);
        byte[] capturedDigest = Digest(world);
        Assert.False(SimWorld.TryRestoreSnapshot(in capture, ref legacy));
        Assert.Throws<ArgumentException>(() => SimWorld.CloneForScratch(in world, ref legacy));
        SimWorld.CloneForScratch(in world, ref scratch);
        Assert.Equal(capturedDigest, Digest(scratch));
        SimWorld.AdvanceSteps(ref scratch, in input, 20, Dt);
        Assert.Equal(capturedDigest, Digest(world));
        SimWorld.AdvanceSteps(ref world, in input, 20, Dt);
        Assert.Equal(Digest(world), Digest(scratch));
        Assert.True(SimWorld.TryRestoreSnapshot(in capture, ref scratch));
        Assert.Equal(capturedDigest, Digest(scratch));

        var memoryOnly = new SimWorld(Dt, 7, 4, 4, 23, setup, initial with
        {
            TailFlow = new TailFlowState(new TailFlowSample(true, 0.2), default)
        });
        var empty = new SimWorld(Dt, 7, 4, 4, 23, setup, initial);
        Assert.NotEqual(Digest(empty), Digest(memoryOnly));

        SimWorld.AdvanceSteps(ref world, in input, 2000, Dt);
        long before = GC.GetAllocatedBytesForCurrentThread();
        SimWorld.AdvanceSteps(ref world, in input, 1000, Dt);
        Assert.Equal(0, GC.GetAllocatedBytesForCurrentThread() - before);
    }

    [Fact]
    public void OptionalTimeConstantsBakeAsSchemaThreeAndInvalidValuesAreRejected()
    {
        string fixture = Path.Combine(AppContext.BaseDirectory, "TailFixtures", "lagged-airframe.yaml");
        string source = File.ReadAllText(fixture);
        byte[] pack = ConfigBaker.Bake(source);
        Assert.Equal(pack, ConfigBaker.Bake(source));
        Assert.Equal(3, BinaryPrimitives.ReadUInt16LittleEndian(pack.AsSpan(SimDef.HeaderSize + 4)));
        AirframeDefinition aircraft = Load(pack);
        Assert.Equal(0.12, aircraft.HorizontalTailLagS, 12);
        Assert.Equal(0.22, aircraft.VerticalTailLagS, 12);
        Assert.Throws<InvalidDataException>(() => Load(ConfigBaker.Bake(
            source.Replace("flow_lag_ms: 120", "flow_lag_ms: -120", StringComparison.Ordinal))));
        byte[] truncated = pack[..^1];
        BinaryPrimitives.WriteUInt32LittleEndian(truncated.AsSpan(16), (uint)(truncated.Length - SimDef.HeaderSize));
        BinaryPrimitives.WriteUInt32LittleEndian(truncated.AsSpan(SimDef.HeaderSize + 8),
            (uint)(truncated.Length - SimDef.HeaderSize - SimDef.SectionHeaderSize));
        Assert.Throws<InvalidDataException>(() => Load(truncated));
    }

    private static AirframeDefinition Load(byte[] pack) =>
        SimDef.Load(new Dictionary<string, ReadOnlyMemory<byte>> { ["airframe.simdef"] = pack }).Airframes["airframe.simdef"];

    private static FlightState State(Vec3d velocity) => new(new Vec3d(0, 0, 1000), velocity, Identity, default);

    private static byte[] Digest(SimWorld world)
    {
        var digest = new byte[32];
        SimWorld.ComputeStateHash(in world, digest);
        return digest;
    }

    private static AirframeDefinition MakeDefinition(double horizontalLag, double verticalLag)
    {
        var inert = new AeroStation(default, 1, 0, 0, 0, 0, 0, 0);
        var liftingTail = new AeroStation(new Vec3d(-4, 0, 0), 2, 0, 3, 0, 0, 0.3, 0.2)
        {
            Mach = new MachPolar([new(0.4, 1, 0), new(0.8, 0.5, 0)])
        };
        return new AirframeDefinition(1000, new Vec3d(1600, 2100, 3200), 0,
            inert with { OffsetM = new Vec3d(0, 2, 0) },
            horizontalLag > 0 ? liftingTail : inert, verticalLag > 0 ? liftingTail : inert, inert,
            horizontalLag, verticalLag);
    }

    private sealed class TestAir : IAtmosphereService
    {
        public AtmosphereSample Sample(Vec3d positionM, double simTimeS) => new()
        {
            TemperatureK = 288.15,
            DensityKgM3 = 1.2,
            SpeedOfSoundMps = 100
        };
    }
}
