using System;
using System.Buffers.Binary;
using System.Collections.Generic;
using System.IO;
using SimCli;
using SimCore;
using SimCore.Contracts;
using Xunit;

namespace SimTests;

public sealed class ControlLawTests
{
    private const double Dt = 1.0 / 120;

    [Fact]
    public void ActuatorsStartAtTheFirstCommandAndThenSlewAtTheConfiguredRate()
    {
        var setup = Setup(Control("direct"));
        FlightState state = FlightDynamics.Step(setup, Level(60), default, 0, Dt);
        Assert.Equal(0, state.Control.PitchLin);
        var full = new PlayerInput { PitchLin = 1, RollLin = -1, YawLin = 1 };
        state = FlightDynamics.Step(setup, state, full, Dt, Dt);
        // Slew rates over the station control limits: pitch 0.25, roll 0.2, yaw 0.2 rad.
        Assert.Equal(1.0 * Dt / 0.25, state.Control.PitchLin, 12);
        Assert.Equal(-2.0 * Dt / 0.2, state.Control.RollLin, 12);
        Assert.Equal(0.5 * Dt / 0.2, state.Control.YawLin, 12);
    }

    [Fact]
    public void StabilityAugmentationOpposesBodyRatesWithScheduledGain()
    {
        var setup = Setup(Control("sas"));
        FlightState spinning = Level(60) with { BodyRatesRadps = new Vec3d(0.4, 0.3, 0.2) };
        ControlState control = FlightDynamics.Step(setup, spinning, default, 0, Dt).Control;
        // q = 0.5 * rho * 60^2 lies between the knots, where the multiplier falls from 1 to 0.5.
        AtmosphereSample air = setup.Atmosphere.Sample(spinning.PositionM, 0);
        double east = -air.WindMps.X;
        double north = 60 - air.WindMps.Y;
        double pressure = 0.5 * air.DensityKgM3 * ((east * east) + (north * north) + (air.WindMps.Z * air.WindMps.Z));
        double gain = 1 - (0.5 * ((pressure - 1000) / 4000));
        Assert.Equal(-gain * 0.5 * 0.3, control.PitchLin, 12);
        Assert.Equal(-gain * 0.4 * 0.4, control.RollLin, 12);
        Assert.Equal(-gain * 0.6 * 0.2, control.YawLin, 12);

        SimWorld damped = World(Control("sas"), spinning);
        SimWorld direct = World(Control("direct"), spinning);
        Run(ref damped, default, 1);
        Run(ref direct, default, 1);
        Assert.True(Math.Abs(damped.AirframeState.BodyRatesRadps.X) < Math.Abs(direct.AirframeState.BodyRatesRadps.X));
        Assert.True(Math.Abs(damped.AirframeState.BodyRatesRadps.Y) < Math.Abs(direct.AirframeState.BodyRatesRadps.Y));
    }

    [Theory]
    [InlineData(100)]
    [InlineData(10)]
    [InlineData(-5)]
    public void SoftLimitIsIdentityBelowTheKneeAndNeverPassesTheCeiling(double value)
    {
        double limited = ControlLaws.SoftCeiling(value, 4, 1);
        Assert.True(limited <= 4);
        if (value <= 3)
        {
            Assert.Equal(value, limited);
        }

        Assert.Equal(-limited, ControlLaws.SoftFloor(-value, -4, 1));
    }

    [Fact]
    public void FlyByWireHoldsTheCommandedLoadFactorWithoutResidualOscillation()
    {
        SimWorld world = World(Control("fbw"), Level(80));
        var pull = new PlayerInput { PitchLin = 0.2, ThrottleLin = 1 };
        Run(ref world, pull, 3);
        double command = 1 + (0.2 * 3);
        double low = double.MaxValue;
        double high = double.MinValue;
        for (int tick = 0; tick < 120; tick++)
        {
            SimWorld.AdvanceSteps(ref world, in pull, 1, Dt);
            low = Math.Min(low, world.AirframeState.Control.LoadFactorLin);
            high = Math.Max(high, world.AirframeState.Control.LoadFactorLin);
        }

        Assert.InRange(low, command - 0.1, command + 0.1);
        Assert.InRange(high, command - 0.1, command + 0.1);
    }

    [Fact]
    public void FlyByWireKeepsAngleOfAttackInsideItsBoundary()
    {
        SimWorld world = World(Control("fbw"), Level(45));
        var full = new PlayerInput { PitchLin = 1 };
        double peak = 0;
        for (int tick = 0; tick < 480; tick++)
        {
            SimWorld.AdvanceSteps(ref world, in full, 1, Dt);
            peak = Math.Max(peak, Alpha(world.AirframeState));
        }

        // The configured boundary is 8 degrees. It is soft, so allow a small transient.
        Assert.InRange(peak, 5 * Math.PI / 180, 9.5 * Math.PI / 180);
    }

    [Fact]
    public void ControlStateSurvivesHashSnapshotAndScratchWithoutAllocating()
    {
        SimWorld world = World(Control("fbw"), Level(70));
        SimWorld scratch = World(Control("fbw"), Level(70));
        var input = new PlayerInput { PitchLin = 0.3, RollLin = 0.1, ThrottleLin = 1 };
        SimWorld.AdvanceSteps(ref world, in input, 20, Dt);
        SimSnapshot capture = SimWorld.CaptureSnapshot(in world);
        Assert.Equal(6u, capture.Header.SchemaVersion);
        byte[] captured = Digest(world);
        SimWorld.CloneForScratch(in world, ref scratch);
        SimWorld.AdvanceSteps(ref scratch, in input, 20, Dt);
        Assert.Equal(captured, Digest(world));
        SimWorld.AdvanceSteps(ref world, in input, 20, Dt);
        Assert.Equal(Digest(world), Digest(scratch));
        Assert.True(SimWorld.TryRestoreSnapshot(in capture, ref scratch));
        Assert.Equal(captured, Digest(scratch));

        SimWorld.AdvanceSteps(ref world, in input, 600, Dt);
        long before = GC.GetAllocatedBytesForCurrentThread();
        SimWorld.AdvanceSteps(ref world, in input, 1000, Dt);
        Assert.Equal(0, GC.GetAllocatedBytesForCurrentThread() - before);
    }

    [Fact]
    public void ControlBlockBakesAsSchemaSixAndInvalidValuesAreRejected()
    {
        foreach (string mode in new[] { "direct", "sas", "fbw" })
        {
            byte[] pack = ConfigBaker.Bake(Source(Control(mode)));
            Assert.Equal(6, BinaryPrimitives.ReadUInt16LittleEndian(pack.AsSpan(SimDef.HeaderSize + 4)));
            Assert.Equal(mode, Load(pack).Control!.Mode.ToString().ToLowerInvariant());
        }

        foreach ((string from, string to) in new[]
        {
            ("pitch_slew_rad_per_s: 1", "pitch_slew_rad_per_s: 0"),
            ("mode: fbw", "mode: autopilot"),
            ("knee_lin: 0.5", "knee_lin: 9"),
            ("knee_lin: 0.2, gain_per_rad", "knee_lin: 1, gain_per_rad"),
            ("maximum_deg: 8", "maximum_deg: -20"),
            ("dynamic_pressure_pa: 5000", "dynamic_pressure_pa: 500"),
            ("  angle_of_attack:", "  unknown_key:")
        })
        {
            string source = Source(Control("fbw"));
            Assert.Contains(from, source, StringComparison.Ordinal);
            Assert.Throws<InvalidDataException>(() => Load(ConfigBaker.Bake(source.Replace(from, to, StringComparison.Ordinal))));
        }
    }

    [Theory]
    [InlineData("sas", "0.5")]
    [InlineData("fbw", "0.6")]
    [InlineData("sas", "-0.1")]
    public void BakerRejectsInvalidThirdGain(string mode, string gain)
    {
        const string end = "gain_multiplier_lin: 0.5 }";
        string control = Control(mode);
        Assert.Contains(end, control, StringComparison.Ordinal);
        string yaml = Source(control.Replace(end, end +
            "\n    - { dynamic_pressure_pa: 8000, gain_multiplier_lin: " + gain + " }", StringComparison.Ordinal));
        var error = Assert.Throws<InvalidDataException>(() => ConfigBaker.Bake(yaml));
        Assert.Contains("strictly falling gain", error.Message, StringComparison.Ordinal);
    }

    internal static string Control(string mode)
    {
        string text = "\ncontrol:\n  mode: " + mode + "\n" +
            "  actuators: { pitch_slew_rad_per_s: 1, roll_slew_rad_per_s: 2, yaw_slew_rad_per_s: 0.5 }\n";
        if (mode != "direct")
        {
            text += "  damping: { pitch_s: 0.5, roll_s: 0.4, yaw_s: 0.6 }\n" +
                "  gain_schedule:\n    - { dynamic_pressure_pa: 1000, gain_multiplier_lin: 1 }\n" +
                "    - { dynamic_pressure_pa: 5000, gain_multiplier_lin: 0.5 }\n";
        }

        if (mode == "fbw")
        {
            text += "  load_factor: { maximum_lin: 4, minimum_lin: -1, knee_lin: 0.5, proportional_lin: 0.1, integral_per_s: 0.8 }\n" +
                "  angle_of_attack: { maximum_deg: 8, minimum_deg: -6, knee_lin: 0.2, gain_per_rad: 8 }\n";
        }

        return text;
    }

    private static string Source(string control) =>
        File.ReadAllText(Path.Combine(AppContext.BaseDirectory, "FlightFixtures", "synthetic-airframe.yaml")) + control;

    private static AirframeDefinition Load(byte[] pack) =>
        SimDef.Load(new Dictionary<string, ReadOnlyMemory<byte>> { ["airframe.simdef"] = pack }).Airframes["airframe.simdef"];

    private static FlightSetup Setup(string control) => new(Load(ConfigBaker.Bake(Source(control))),
        SimDef.Load(new Dictionary<string, ReadOnlyMemory<byte>>
        {
            ["air.simdef"] = ConfigBaker.Bake(File.ReadAllText(Path.Combine(AppContext.BaseDirectory, "FlightFixtures", "air.yaml")))
        }).Atmospheres["air.simdef"], "airframe.simdef", "air.simdef");

    private static SimWorld World(string control, FlightState initial) => new(Dt, 7, 4, 4, 23, Setup(control), initial);

    private static void Run(ref SimWorld world, PlayerInput input, int seconds) =>
        SimWorld.AdvanceSteps(ref world, in input, seconds * 120, Dt);

    private static FlightState Level(double speed) => new(new Vec3d(0, 0, 1000), new Vec3d(0, speed, 0),
        FrameRotation.BodyToWorld(0, 0, 0), default);

    private static double Alpha(in FlightState state)
    {
        Vec3d flow = FrameRotation.Rotate(FrameRotation.Inverse(state.BodyToWorld), state.VelocityMps);
        return Math.Atan2(flow.Z, flow.X);
    }

    private static byte[] Digest(SimWorld world)
    {
        var digest = new byte[32];
        SimWorld.ComputeStateHash(in world, digest);
        return digest;
    }
}
