using System;
using System.Buffers.Binary;
using System.Collections.Generic;
using System.IO;
using SimCli;
using SimCore;
using SimCore.Contracts;
using Xunit;

namespace SimTests;

public sealed class StationPolarTests
{
    private static AeroStation Baseline => new(default, 1, 0.2, 4, 0.025, 0.05, 0.2, 0.1);

    [Fact]
    public void StallJoinsTheLinearPolarAndClampsAtResidualLift()
    {
        AeroStation station = Baseline with { Stall = new StallPolar(0.6, 0.25, 0.4) };
        PolarCoefficients critical = StationPolar.Evaluate(station, 0.2, 0);
        PolarCoefficients midpoint = StationPolar.Evaluate(station, 0.4, 0);
        PolarCoefficients plateau = StationPolar.Evaluate(station, 0.6, 0);
        Assert.Equal(1, critical.Lift, 12);
        Assert.Equal(0.057, critical.Drag, 12);
        Assert.Equal(0.625, midpoint.Lift, 12);
        Assert.Equal(0.025 + 0.05 * 0.425 * 0.425 + 0.1, midpoint.Drag, 12);
        Assert.Equal(0.25, plateau.Lift, 12);
        Assert.Equal(plateau, StationPolar.Evaluate(station, Math.PI, 0));
        Assert.Equal(-0.15, StationPolar.Evaluate(station, -0.6, 0).Lift, 12);
        PolarCoefficients inside = StationPolar.Evaluate(station, Math.BitDecrement(0.2), 0);
        PolarCoefficients outside = StationPolar.Evaluate(station, Math.BitIncrement(0.2), 0);
        Assert.Equal(inside.Lift, outside.Lift, 12);
        Assert.Equal(inside.Drag, outside.Drag, 12);
    }

    [Fact]
    public void MachInterpolatesLiftIncrementAndWaveDragWithEndpointHolding()
    {
        AeroStation station = Baseline with { Mach = MakeMachCurve() };
        PolarCoefficients low = StationPolar.Evaluate(station, 0.1, 0.25);
        PolarCoefficients high = StationPolar.Evaluate(station, 0.1, 2.0);
        PolarCoefficients midpoint = StationPolar.Evaluate(station, 0.1, 1.0);
        Assert.Equal(0.6, low.Lift, 12);
        Assert.Equal(0.4, high.Lift, 12);
        Assert.Equal(0.5, midpoint.Lift, 12);
        Assert.Equal(0.025 + 0.05 * 0.3 * 0.3 + 0.1, midpoint.Drag, 12);
        Assert.Equal(low, StationPolar.Evaluate(station, 0.1, 0.8));
        Assert.Equal(high, StationPolar.Evaluate(station, 0.1, 1.2));
    }

    [Fact]
    public void InvalidExtensionsAreRejected()
    {
        Assert.Throws<ArgumentException>(() => new MachPolar([new(0.8, 1, 0), new(0.8, 0.5, 0.2)]));
        Assert.Throws<ArgumentException>(() => new MachPolar([new(0.8, 1, 0), new(1.2, 0.5, -0.2)]));
        Assert.Throws<ArgumentException>(() => new MachPolar([new(0.8, double.NaN, 0), new(1.2, 0.5, 0.2)]));
        Assert.Throws<ArgumentException>(() => Define(Baseline with { Stall = new StallPolar(0.2, 0.25, 0.4) }));
    }

    [Fact]
    public void MachEffectsUseSampledSoundSpeedAndIncludeFuselageWaveDrag()
    {
        var inert = new AeroStation(default, 1, 0, 0, 0, 0, 0, 0);
        var wing = inert with { OffsetM = new Vec3d(0, 2, 0) };
        var plane = new AirframeDefinition(1000, new Vec3d(1600, 2100, 3200), 0, wing, inert, inert,
            inert with { Mach = MakeMachCurve() });
        var state = new FlightState(default, new Vec3d(0, 120, 0), FrameRotation.BodyToWorld(0, 0, 0), default);
        FlightLoads below = FlightDynamics.Evaluate(plane, new SoundSpeed(340), state, default, 0);
        FlightLoads above = FlightDynamics.Evaluate(plane, new SoundSpeed(100), state, default, 0);
        Assert.Equal(0, below.ForceBodyN.X, 10);
        Assert.Equal(-0.5 * 1.2 * 120 * 120 * 0.2, above.ForceBodyN.X, 8);
        Assert.Equal(0, above.ForceBodyN.Z, 10);
    }

    [Fact]
    public void ExtendedAssetHasVersionTwoAndValidatesItsPayload()
    {
        string path = Path.Combine(AppContext.BaseDirectory, "PolarFixtures", "extended-airframe.yaml");
        string source = File.ReadAllText(path);
        byte[] pack = ConfigBaker.Bake(source);
        Assert.Equal(pack, ConfigBaker.Bake(source));
        Assert.Equal(2, BinaryPrimitives.ReadUInt16LittleEndian(pack.AsSpan(SimDef.HeaderSize + 4)));
        SimDefSet assets = SimDef.Load(SinglePack(pack));
        AirframeDefinition frame = assets.Airframes["airframe.simdef"];
        Assert.Equal(frame.RightWing.Stall, frame.LeftWing.Stall);
        Assert.Same(frame.RightWing.Mach, frame.LeftWing.Mach);
        Assert.NotNull(frame.Fuselage.Mach);
        Assert.Throws<InvalidDataException>(() => SimDef.Load(SinglePack(pack[..^1])));
        byte[] unknownVersion = (byte[])pack.Clone();
        BinaryPrimitives.WriteUInt16LittleEndian(unknownVersion.AsSpan(SimDef.HeaderSize + 4), 3);
        Assert.Throws<InvalidDataException>(() => SimDef.Load(SinglePack(unknownVersion)));
        byte[] invalidFlags = (byte[])pack.Clone();
        invalidFlags[SimDef.HeaderSize + SimDef.SectionHeaderSize + 360] = 2;
        Assert.Throws<InvalidDataException>(() => SimDef.Load(SinglePack(invalidFlags)));
    }

    [Fact]
    public void ExtendedFlightReplaysAndWarmedTicksAllocateNothing()
    {
        string path = Path.Combine(AppContext.BaseDirectory, "PolarFixtures", "extended-airframe.yaml");
        SimDefSet assets = SimDef.Load(SinglePack(ConfigBaker.Bake(File.ReadAllText(path))));
        var setup = new FlightSetup(assets.Airframes["airframe.simdef"], new SoundSpeed(70), "airframe.simdef", "air.simdef");
        const double dt = 1.0 / 120;
        var state = new FlightState(new Vec3d(0, 0, 1000), new Vec3d(0, 60, 0), FrameRotation.BodyToWorld(0, 0, 0), default);
        var world = new SimWorld(dt, 1, 4, 4, assets.ConfigSetHash, setup, state);
        var repeat = new SimWorld(dt, 1, 4, 4, assets.ConfigSetHash, setup, state);
        var input = new PlayerInput { ThrottleLin = 0.4, PitchLin = 0.04 };
        SimWorld.AdvanceSteps(ref world, in input, 2000, dt);
        SimWorld.AdvanceSteps(ref repeat, in input, 2000, dt);
        Span<byte> expected = stackalloc byte[32];
        Span<byte> actual = stackalloc byte[32];
        SimWorld.ComputeStateHash(in world, expected);
        SimWorld.ComputeStateHash(in repeat, actual);
        Assert.True(actual.SequenceEqual(expected));
        long before = GC.GetAllocatedBytesForCurrentThread();
        SimWorld.AdvanceSteps(ref world, in input, 1000, dt);
        long allocated = GC.GetAllocatedBytesForCurrentThread() - before;
        Assert.Equal(0, allocated);
    }

    private static AirframeDefinition Define(AeroStation wing)
    {
        var center = new AeroStation(default, 1, 0, 0, 0, 0, 0, 0);
        return new AirframeDefinition(1000, new Vec3d(1600, 2100, 3200), 0,
            wing with { OffsetM = new Vec3d(0, 2, 0) }, center, center, center);
    }

    private static MachPolar MakeMachCurve() => new([new(0.8, 1, 0), new(1.2, 0.5, 0.2)]);

    private static Dictionary<string, ReadOnlyMemory<byte>> SinglePack(byte[] bytes) => new() { ["airframe.simdef"] = bytes };

    private sealed class SoundSpeed(double speedMps) : IAtmosphereService
    {
        public AtmosphereSample Sample(Vec3d positionM, double simTimeS) => new()
        {
            TemperatureK = 288.15,
            DensityKgM3 = 1.2,
            SpeedOfSoundMps = speedMps
        };
    }
}
