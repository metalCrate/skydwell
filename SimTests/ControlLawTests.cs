using System;
using System.Buffers.Binary;
using System.Collections.Generic;
using System.IO;
using System.Security.Cryptography;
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

    private const string LateralSchedule =
        "  lateral_gain_schedule:\n" +
        "    - { dynamic_pressure_pa: 1000, gain_multiplier_lin: 1 }\n" +
        "    - { dynamic_pressure_pa: 6000, gain_multiplier_lin: 0.25 }\n";

    private static readonly GainKnot[] ExpectedLateral =
    [
        new(1000, 1.0),
        new(6000, 0.25),
    ];

    // Golden hash captured from the committed schema-6 synthetic fixture before
    // optional lateral schedules existed. A pack that does not author the new
    // key must stay byte-identical, not merely load with equivalent fields.
    private const string LegacySyntheticSchema6Sha256 =
        "00E31680E51076923BD761496DF3EFF27B1A0A0A0DE398C3D8FD2D78CEA99C67";

    [Fact]
    public void LegacyPackWithoutLateralScheduleIsByteIdenticalAndUsesPitchGainFallback()
    {
        byte[] pack = ConfigBaker.Bake(Source(Control("fbw")));
        Assert.Equal(594, pack.Length);
        Assert.Equal(LegacySyntheticSchema6Sha256, Convert.ToHexString(SHA256.HashData(pack)));
        Assert.Equal(6, BinaryPrimitives.ReadUInt16LittleEndian(pack.AsSpan(SimDef.HeaderSize + 4)));
        ControlSystem control = Load(pack).Control!;
        Assert.False(control.HasLateralGainSchedule);
        Assert.Empty(control.LateralGainSchedule.ToArray());
        foreach (double q in new[] { 0.0, 500.0, 1000.0, 2500.0, 5000.0, 25000.0 })
        {
            Assert.Equal(control.Multiplier(q), control.LateralMultiplier(q));
        }
    }

    [Theory]
    [InlineData("sas")]
    [InlineData("fbw")]
    public void OptionalLateralScheduleRoundTripsAndControlsOnlyRollAndYawDamping(string mode)
    {
        byte[] legacy = ConfigBaker.Bake(Source(Control(mode)));
        byte[] pack = ConfigBaker.Bake(Source(Control(mode) + LateralSchedule));
        Assert.Equal(6, BinaryPrimitives.ReadUInt16LittleEndian(pack.AsSpan(SimDef.HeaderSize + 4)));
        Assert.True(pack.Length > legacy.Length);

        ControlSystem plain = Load(legacy).Control!;
        ControlSystem opted = Load(pack).Control!;
        Assert.False(plain.HasLateralGainSchedule);
        Assert.True(opted.HasLateralGainSchedule);
        Assert.Equal(plain.GainSchedule.ToArray(), opted.GainSchedule.ToArray());
        Assert.Equal(ExpectedLateral, opted.LateralGainSchedule.ToArray());
        Assert.Equal(plain.SlewRadPerS, opted.SlewRadPerS);
        Assert.Equal(plain.DampingS, opted.DampingS);
        Assert.Equal(plain.LoadFactor, opted.LoadFactor);
        Assert.Equal(plain.Alpha, opted.Alpha);

        (double Pressure, double PitchGain, double LateralGain)[] points =
        [
            (0.0, 1.0, 1.0),
            (1000.0, 1.0, 1.0),
            (2500.0, 0.8125, 0.775),
            (5000.0, 0.5, 0.4),
            (6000.0, 0.5, 0.25),
            (12000.0, 0.5, 0.25),
        ];
        foreach ((double q, double pitchGain, double expectedLateralGain) in points)
        {
            Assert.Equal(pitchGain, opted.Multiplier(q), 12);
            Assert.Equal(expectedLateralGain, opted.LateralMultiplier(q), 12);
            Assert.Equal(pitchGain, plain.LateralMultiplier(q), 12);
        }

        // First tick initializes each surface directly at its command. With only body
        // rates, the FBW load-factor error and integral are zero, so the pitch command
        // isolates pitch damping while roll and yaw isolate lateral damping.
        FlightSetup setup = Setup(Control(mode) + LateralSchedule);
        ControlSystem law = setup.Definition.Control!;
        FlightState spinning = Level(60) with { BodyRatesRadps = new Vec3d(0.4, 0.3, 0.2) };
        ControlState state = FlightDynamics.Step(setup, spinning, default, 0, Dt).Control;
        AtmosphereSample air = setup.Atmosphere.Sample(spinning.PositionM, 0);
        double east = -air.WindMps.X;
        double north = 60 - air.WindMps.Y;
        double qPa = 0.5 * air.DensityKgM3 * ((east * east) + (north * north) + (air.WindMps.Z * air.WindMps.Z));
        double mainGain = law.Multiplier(qPa);
        double lateralGain = law.LateralMultiplier(qPa);
        Assert.NotEqual(mainGain, lateralGain);
        Assert.Equal(-mainGain * law.DampingS.X * 0.3, state.PitchLin, 12);
        Assert.Equal(-lateralGain * law.DampingS.Y * 0.4, state.RollLin, 12);
        Assert.Equal(-lateralGain * law.DampingS.Z * 0.2, state.YawLin, 12);
    }

    [Fact]
    public void LateralScheduleConstructorRejectsMalformedKnotsAndDirectMode()
    {
        var slew = new Vec3d(1, 2, 0.5);
        var damping = new Vec3d(0.5, 0.4, 0.6);
        GainKnot[] main = [new(1000, 1), new(5000, 0.5)];
        GainKnot[][] malformed =
        [
            [new(1000, 1)],
            [new(1000, 1), new(1000, 0.5)],
            [new(2000, 1), new(1000, 0.5)],
            [new(1000, 1), new(2000, 1)],
            [new(1000, 1), new(2000, 1.2)],
            [new(1000, -1), new(2000, 0.5)],
            [new(double.NaN, 1), new(2000, 0.5)],
            [new(1000, 1), new(2000, double.PositiveInfinity)],
        ];
        foreach (GainKnot[] lateral in malformed)
        {
            Assert.Throws<ArgumentException>(() => new ControlSystem(ControlMode.Sas, slew, damping, main,
                lateralGainSchedule: lateral));
        }

        var valid = new ControlSystem(ControlMode.Sas, slew, damping, main, lateralGainSchedule: ExpectedLateral);
        Assert.True(valid.HasLateralGainSchedule);
        Assert.Equal(ExpectedLateral, valid.LateralGainSchedule.ToArray());
        Assert.Throws<ArgumentException>(() => new ControlSystem(ControlMode.Direct, slew, default,
            Array.Empty<GainKnot>(), lateralGainSchedule: ExpectedLateral));
    }

    [Theory]
    [InlineData("sas")]
    [InlineData("fbw")]
    public void LateralScheduleLeavesPitchCommandIdenticalWhenLateralRatesAreZero(string mode)
    {
        FlightSetup plain = Setup(Control(mode));
        FlightSetup opted = Setup(Control(mode) + LateralSchedule);
        FlightState spinning = Level(60) with { BodyRatesRadps = new Vec3d(0, 0.3, 0) };
        ControlState plainState = FlightDynamics.Step(plain, spinning, default, 0, Dt).Control;
        ControlState optedState = FlightDynamics.Step(opted, spinning, default, 0, Dt).Control;
        Assert.Equal(plainState.PitchLin, optedState.PitchLin);
        Assert.Equal(0.0, optedState.RollLin);
        Assert.Equal(0.0, optedState.YawLin);
    }

    [Fact]
    public void OptionalLateralScheduleSurvivesSnapshotAndScratchWithoutAllocating()
    {
        string control = Control("fbw") + LateralSchedule;
        SimWorld world = World(control, Level(70));
        SimWorld scratch = World(control, Level(70));
        var input = new PlayerInput { PitchLin = 0.3, RollLin = 0.1, YawLin = 0.05, ThrottleLin = 1 };
        Assert.True(world.AirframeState.Control.Initialized == false);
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
    public void BakerRejectsMalformedOrDirectLateralSchedules()
    {
        (string Mode, string Extra)[] invalid =
        [
            ("fbw", "  lateral_gain_schedule: []\n"),
            ("sas", "  lateral_gain_schedule:\n    - { dynamic_pressure_pa: 1000, gain_multiplier_lin: 1 }\n"),
            ("fbw", "  lateral_gain_schedule:\n    - { dynamic_pressure_pa: 1000, gain_multiplier_lin: 1 }\n" +
                "    - { dynamic_pressure_pa: 6000, gain_multiplier_lin: 1 }\n"),
            ("fbw", "  lateral_gain_schedule:\n    - { dynamic_pressure_pa: 1000, gain_multiplier_lin: 1 }\n" +
                "    - { dynamic_pressure_pa: 6000, gain_multiplier_lin: 1.2 }\n"),
            ("fbw", "  lateral_gain_schedule:\n    - { dynamic_pressure_pa: 1000, gain_multiplier_lin: 1 }\n" +
                "    - { dynamic_pressure_pa: 500, gain_multiplier_lin: 0.5 }\n"),
            ("sas", "  lateral_gain_schedule:\n    - { dynamic_pressure_pa: -1, gain_multiplier_lin: 1 }\n" +
                "    - { dynamic_pressure_pa: 6000, gain_multiplier_lin: 0.25 }\n"),
            ("fbw", "  lateral_gain_schedule:\n    - { dynamic_pressure_pa: 1000, gain_multiplier_lin: 1 }\n" +
                "    - { dynamic_pressure_pa: 6000, gain_multiplier_lin: -0.25 }\n"),
            ("fbw", "  lateral_gain_schedule:\n    - { dynamic_pressure_pa: 1000, gain_multiplier_lin: 1 }\n" +
                "    - { dynamic_pressure_pa: 6000, gain_multiplier_lin: .nan }\n"),
            ("fbw", "  lateral_gain_schedule:\n    - { dynamic_pressure_pa: 1000, gain_multiplier_lin: 1 }\n" +
                "    - { dynamic_pressure_pa: 6000, gain_multiplier_lin: .inf }\n"),
            ("fbw", "  lateral_gain_schedule:\n    - { dynamic_pressure_pa: 1000, gain_multiplier_lin: 1, extra: 1 }\n" +
                "    - { dynamic_pressure_pa: 6000, gain_multiplier_lin: 0.25 }\n"),
            ("direct", LateralSchedule),
        ];
        foreach ((string mode, string extra) in invalid)
        {
            Assert.Throws<InvalidDataException>(() => ConfigBaker.Bake(Source(Control(mode) + extra)));
        }
    }

    [Fact]
    public void MalformedLateralPackSectionsAreRejected()
    {
        byte[] legacy = ConfigBaker.Bake(Source(Control("fbw")));
        byte[] validPayload = LateralPayload((1000, 1), (6000, 0.25));
        byte[] appended = AppendSection(legacy, 28, 0, 1, 0, validPayload);
        ControlSystem loaded = Load(appended).Control!;
        Assert.True(loaded.HasLateralGainSchedule);
        Assert.Equal(ExpectedLateral, loaded.LateralGainSchedule.ToArray());

        foreach ((ushort flags, ushort version, ushort reserved) in new[]
                 {
                     ((ushort)1, (ushort)1, (ushort)0), ((ushort)0, (ushort)2, (ushort)0),
                     ((ushort)0, (ushort)1, (ushort)7),
                 })
        {
            Assert.Throws<InvalidDataException>(() => Load(AppendSection(legacy, 28, flags, version, reserved, validPayload)));
        }

        // Header-level length/count malformations.
        byte[] tooShort = AppendSection(legacy, 28, 0, 1, 0, [0, 0]);
        byte[] countZero = LateralPayload();
        byte[] countOne = LateralPayload((1000, 1));
        byte[] trailing = new byte[validPayload.Length + 4];
        validPayload.CopyTo(trailing, 0);
        byte[] countOverflow = new byte[4 + 2 * 16];
        BinaryPrimitives.WriteUInt32LittleEndian(countOverflow, uint.MaxValue);
        validPayload.AsSpan(4).CopyTo(countOverflow.AsSpan(4));
        byte[] countTooHigh = new byte[4 + 2 * 16];
        BinaryPrimitives.WriteUInt32LittleEndian(countTooHigh, 3);
        validPayload.AsSpan(4).CopyTo(countTooHigh.AsSpan(4));
        foreach (byte[] payload in new[] { tooShort, countZero, countOne, trailing, countOverflow, countTooHigh })
        {
            Assert.Throws<InvalidDataException>(() => Load(AppendSection(legacy, 28, 0, 1, 0, payload)));
        }

        // Field-domain malformations inside an otherwise well-framed section.
        byte[] wellFramed = AppendSection(legacy, 28, 0, 1, 0, validPayload);
        int payloadOffset = SectionPayloadOffset(wellFramed, 28);
        (int Index, int Field, double Value)[] badFields =
        [
            (0, 0, -1), (0, 0, double.NaN), (0, 1, double.NaN), (0, 1, double.NegativeInfinity),
            (1, 0, 1000), (1, 0, 500), (1, 1, 1.0), (1, 1, 1.2),
        ];
        foreach ((int index, int field, double value) in badFields)
        {
            byte[] mutated = (byte[])wellFramed.Clone();
            BinaryPrimitives.WriteDoubleLittleEndian(mutated.AsSpan(payloadOffset + 4 + (index * 16) + (field * 8)), value);
            Assert.Throws<InvalidDataException>(() => Load(mutated));
        }

        // The section is airframe-only and needs an opted-in non-direct control law.
        byte[] direct = ConfigBaker.Bake(Source(Control("direct")));
        Assert.Throws<InvalidDataException>(() => Load(AppendSection(direct, 28, 0, 1, 0, validPayload)));
        byte[] noControl = ConfigBaker.Bake(File.ReadAllText(
            Path.Combine(AppContext.BaseDirectory, "FlightFixtures", "synthetic-airframe.yaml")));
        Assert.Throws<InvalidDataException>(() => Load(AppendSection(noControl, 28, 0, 1, 0, validPayload)));
        byte[] atmosphere = ConfigBaker.Bake(File.ReadAllText(
            Path.Combine(AppContext.BaseDirectory, "FlightFixtures", "air.yaml")));
        Assert.Throws<InvalidDataException>(() => Load(AppendSection(atmosphere, 28, 0, 1, 0, validPayload)));
    }

    [Fact]
    public void F16LateralOptInAddsOnlySection28AndLeavesPromotedBytesIntact()
    {
        const string lateralBlock =
            "  lateral_gain_schedule:\n" +
            "      - { dynamic_pressure_pa: 1000, gain_multiplier_lin: 1 }\n" +
            "      - { dynamic_pressure_pa: 50000, gain_multiplier_lin: 0.35 }\n";
        string yaml = File.ReadAllText(Path.Combine(RepoConfigRoot(), "f16-test-airframe.yaml"));
        Assert.Contains(lateralBlock, yaml, StringComparison.Ordinal);
        byte[] promoted = ConfigBaker.Bake(yaml.Replace(lateralBlock, string.Empty, StringComparison.Ordinal));
        byte[] candidate = ConfigBaker.Bake(yaml);

        // Golden identity of the Track A fixture before lateral opt-in (913a7c8).
        Assert.Equal(25866, promoted.Length);
        Assert.Equal("8E03117FA66B01BEC07D328AD2DF575909D1B0756E35BBFB9A60FA35973C2B07",
            Convert.ToHexString(SHA256.HashData(promoted)));
        // The F-16 is a table airframe (payload schema 10); adding section 28 does
        // not change its definition schema or any earlier section's bytes.
        Assert.Equal(10, BinaryPrimitives.ReadUInt16LittleEndian(promoted.AsSpan(SimDef.HeaderSize + 4)));

        List<(ushort Id, byte[] Bytes)> promotedSections = Sections(promoted);
        List<(ushort Id, byte[] Bytes)> candidateSections = Sections(candidate);
        Assert.Equal(promotedSections.Count + 1, candidateSections.Count);
        for (int index = 0; index < promotedSections.Count; index++)
        {
            Assert.Equal(promotedSections[index].Id, candidateSections[index].Id);
            Assert.Equal(promotedSections[index].Bytes, candidateSections[index].Bytes);
        }

        (ushort id, byte[] bytes) = candidateSections[^1];
        Assert.Equal((ushort)28, id);
        Assert.Equal(SimDef.SectionHeaderSize + 4 + (2 * 2 * sizeof(double)), bytes.Length);
        Assert.Equal(2u, BinaryPrimitives.ReadUInt32LittleEndian(bytes.AsSpan(SimDef.SectionHeaderSize)));
        ControlSystem control = Load(candidate).Control!;
        Assert.True(control.HasLateralGainSchedule);
        Assert.Equal(0.35, control.LateralMultiplier(100000.0), 12);
        Assert.Equal(0.175, control.Multiplier(100000.0), 12);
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

    private static string RepoConfigRoot()
    {
        foreach (string start in new[] { AppContext.BaseDirectory, Directory.GetCurrentDirectory() })
        {
            for (DirectoryInfo? directory = new(start); directory is not null; directory = directory.Parent)
            {
                string candidate = Path.Combine(directory.FullName, "configs");
                if (File.Exists(Path.Combine(candidate, "radars", "an-apg-66.yaml")) &&
                    File.Exists(Path.Combine(candidate, "reference", "README.md")))
                {
                    return candidate;
                }
            }
        }

        throw new InvalidOperationException("Could not locate repository configs directory.");
    }

    private static List<(ushort Id, byte[] Bytes)> Sections(byte[] pack)
    {
        var sections = new List<(ushort, byte[])>();
        int count = BinaryPrimitives.ReadUInt16LittleEndian(pack.AsSpan(14));
        int offset = SimDef.HeaderSize;
        for (int index = 0; index < count; index++)
        {
            ushort id = BinaryPrimitives.ReadUInt16LittleEndian(pack.AsSpan(offset));
            uint length = BinaryPrimitives.ReadUInt32LittleEndian(pack.AsSpan(offset + 8));
            var bytes = new byte[SimDef.SectionHeaderSize + (int)length];
            Array.Copy(pack, offset, bytes, 0, bytes.Length);
            sections.Add((id, bytes));
            offset += bytes.Length;
        }

        Assert.Equal(pack.Length, offset);
        return sections;
    }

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

    private static byte[] LateralPayload(params (double Pressure, double Gain)[] knots)
    {
        var payload = new byte[sizeof(uint) + (knots.Length * 2 * sizeof(double))];
        BinaryPrimitives.WriteUInt32LittleEndian(payload, (uint)knots.Length);
        for (int index = 0; index < knots.Length; index++)
        {
            BinaryPrimitives.WriteDoubleLittleEndian(payload.AsSpan(sizeof(uint) + (index * 16)), knots[index].Pressure);
            BinaryPrimitives.WriteDoubleLittleEndian(payload.AsSpan(sizeof(uint) + (index * 16) + 8), knots[index].Gain);
        }

        return payload;
    }

    private static byte[] AppendSection(byte[] pack, ushort id, ushort flags, ushort version, ushort reserved,
        ReadOnlySpan<byte> payload)
    {
        var result = new byte[pack.Length + SimDef.SectionHeaderSize + payload.Length];
        pack.CopyTo(result, 0);
        int offset = pack.Length;
        BinaryPrimitives.WriteUInt16LittleEndian(result.AsSpan(offset), id);
        BinaryPrimitives.WriteUInt16LittleEndian(result.AsSpan(offset + 2), flags);
        BinaryPrimitives.WriteUInt16LittleEndian(result.AsSpan(offset + 4), version);
        BinaryPrimitives.WriteUInt16LittleEndian(result.AsSpan(offset + 6), reserved);
        BinaryPrimitives.WriteUInt32LittleEndian(result.AsSpan(offset + 8), (uint)payload.Length);
        payload.CopyTo(result.AsSpan(offset + SimDef.SectionHeaderSize));
        ushort count = BinaryPrimitives.ReadUInt16LittleEndian(result.AsSpan(14));
        BinaryPrimitives.WriteUInt16LittleEndian(result.AsSpan(14), checked((ushort)(count + 1)));
        BinaryPrimitives.WriteUInt32LittleEndian(result.AsSpan(16), checked((uint)(result.Length - SimDef.HeaderSize)));
        return result;
    }

    private static int SectionPayloadOffset(byte[] pack, ushort wanted)
    {
        int offset = SimDef.HeaderSize;
        int count = BinaryPrimitives.ReadUInt16LittleEndian(pack.AsSpan(14));
        for (int index = 0; index < count; index++)
        {
            ushort id = BinaryPrimitives.ReadUInt16LittleEndian(pack.AsSpan(offset));
            uint length = BinaryPrimitives.ReadUInt32LittleEndian(pack.AsSpan(offset + 8));
            if (id == wanted)
            {
                return offset + SimDef.SectionHeaderSize;
            }

            offset += SimDef.SectionHeaderSize + (int)length;
        }

        throw new InvalidOperationException($"Section {wanted} was not present.");
    }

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
