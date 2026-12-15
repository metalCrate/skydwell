using System;
using System.Buffers.Binary;
using System.Collections.Generic;
using System.IO;
using SimCli;
using SimCore;
using SimCore.Contracts;
using Xunit;

namespace SimTests;

public sealed class OrdnanceGuidanceTests
{
    private const double Dt = 1.0 / 120;
    private const double GasConstant = 287.05287;
    private const double SeaLevelPressure = 101325;
    private static readonly Quatd Identity = new(0, 0, 0, 1);

    [Fact]
    public void BakedGuidanceUsesSchemaTwoAndRoundTrips()
    {
        string yaml = Fixture("OrdnanceFixtures/guided-ordnance.yaml");
        byte[] pack = ConfigBaker.Bake(yaml);
        Assert.Equal(pack, ConfigBaker.Bake(yaml));
        Assert.Equal((ushort)SimDefRole.Ordnance, BinaryPrimitives.ReadUInt16LittleEndian(pack.AsSpan(12)));
        Assert.Equal((ushort)2, BinaryPrimitives.ReadUInt16LittleEndian(pack.AsSpan(24)));
        Assert.Equal(290, pack.Length);

        OrdnanceDefinition guided = Load(pack);
        Assert.NotNull(guided.Motor);
        Assert.NotNull(guided.Guidance);
        Assert.Null(Load(ConfigBaker.Bake(Fixture("OrdnanceFixtures/synthetic-ordnance.yaml"))).Guidance);
        OrdnanceGuidance g = guided.Guidance!;
        Assert.Equal(GuidanceMode.Pn, g.Mode);
        Near(4, g.NavigationConstantLin);
        Near(1.5, g.MaximumAccelerationMps2);
        Near(25, g.MidcourseRateHz);
        Near(75, g.TerminalRateHz);
        Near(10 * Math.PI / 180, g.TvcMaximumAngleRad, 1e-12);
        Near(2, g.TvcSlewRateRadPerS);
        Near(1.5, g.TvcLeverM);
        Near(0.8, g.RateDampingGainS);
        Near(5000, g.DynamicPressureReferencePa);
        Near(1500, g.ThrustReferenceN);
    }

    [Fact]
    public void TheDocumentedGuidedSchemaExampleBakesAndLoads()
    {
        string document = Fixture("ORDNANCE_SCHEMA.md").ReplaceLineEndings("\n");
        var blocks = new List<string>();
        int index = 0;
        while ((index = document.IndexOf("```yaml\n", index, StringComparison.Ordinal)) >= 0)
        {
            index += "```yaml\n".Length;
            int end = document.IndexOf("\n```", index, StringComparison.Ordinal);
            blocks.Add(document[index..end]);
            index = end + 4;
        }

        Assert.Equal(2, blocks.Count);
        Assert.Null(Load(ConfigBaker.Bake(blocks[0])).Guidance);
        OrdnanceDefinition guided = Load(ConfigBaker.Bake(blocks[1]));
        Assert.NotNull(guided.Guidance);
        Assert.Equal(GuidanceMode.Pn, guided.Guidance!.Mode);
        Near(1.5, guided.Guidance.MaximumAccelerationMps2);
        Near(10 * Math.PI / 180, guided.Guidance.TvcMaximumAngleRad, 1e-12);
    }

    [Fact]
    public void PnApnClockAndSoftLimitFollowTheContract()
    {
        TestAir air = AirAtPressure(SeaLevelPressure);
        var pn = new OrdnanceGuidance(GuidanceMode.Pn, 4, 1000, 25, 75, 0.2, 2, 1.5, 0.8, 5000, 1500);
        var wide = GuidedDefinition(pn);
        var setup = new OrdnanceSetup(wide, air, "o", "a");
        var state = new OrdnanceState(V(0, 0, 1000), V(0, 200, 0), Identity, default);
        var track = new OrdnanceTargetTrack(V(0, 1000, 1000), V(100, 0, 0), default, true);
        OrdnanceState next = OrdnanceDynamics.Step(setup, state, 0, Dt, track);
        Vec3d pnRaw = V(80, 0, 0);
        Near(SoftLimit(pnRaw, 1000), next.CommandedAccelerationMps2);
        Near(1.0 / 25, next.NextGuidanceTimeS, 1e-12);
        Assert.True(next.TvcInitialized);

        var apn = new OrdnanceGuidance(GuidanceMode.Apn, 4, 1000, 25, 75, 0.2, 2, 1.5, 0.8, 5000, 1500);
        var apnTrack = new OrdnanceTargetTrack(V(0, 1000, 1000), V(100, 0, 0), V(50, 30, 0), true);
        OrdnanceState apnNext = OrdnanceDynamics.Step(new OrdnanceSetup(GuidedDefinition(apn), air, "o", "a"),
            state, 0, Dt, apnTrack);
        Near(SoftLimit(V(180, 0, 0), 1000), apnNext.CommandedAccelerationMps2);

        var saturated = new OrdnanceGuidance(GuidanceMode.Pn, 4, 10, 25, 75, 0.2, 2, 1.5, 0.8, 5000, 1500);
        OrdnanceState clipped = OrdnanceDynamics.Step(new OrdnanceSetup(GuidedDefinition(saturated), air, "o", "a"),
            state, 0, Dt, track);
        Near(SoftLimit(pnRaw, 10), clipped.CommandedAccelerationMps2);
        Near(10, Length(clipped.CommandedAccelerationMps2), 1e-5);

        var near = new OrdnanceTargetTrack(V(0, 100, 1000), default, default, true);
        OrdnanceState terminal = OrdnanceDynamics.Step(setup, state, 0, Dt, near);
        Near(1.0 / 75, terminal.NextGuidanceTimeS, 1e-12);
        Near(default, terminal.CommandedAccelerationMps2);

        OrdnanceState invalid = OrdnanceDynamics.Step(setup, state, 0, Dt, default);
        Near(default, invalid.CommandedAccelerationMps2);
        Near(1.0 / 25, invalid.NextGuidanceTimeS, 1e-12);

        var receding = new OrdnanceTargetTrack(V(0, 1000, 1000), V(0, 500, 0), default, true);
        OrdnanceState away = OrdnanceDynamics.Step(setup, state, 0, Dt, receding);
        Near(default, away.CommandedAccelerationMps2);

        var zeroRange = new OrdnanceTargetTrack(V(0, 0, 1000), default, default, true);
        OrdnanceState same = OrdnanceDynamics.Step(setup, state, 0, Dt, zeroRange);
        Near(default, same.CommandedAccelerationMps2);

        var held = state with
        {
            NextGuidanceTimeS = 0.05,
            CommandedAccelerationMps2 = V(2, 3, 4),
        };
        OrdnanceState beforeDue = OrdnanceDynamics.Step(setup, held, 0, 0.01, track);
        Near(V(2, 3, 4), beforeDue.CommandedAccelerationMps2);
        Near(0.05, beforeDue.NextGuidanceTimeS, 1e-15);
    }

    [Fact]
    public void TvcDeflectsThrustAndMakesMomentAboutItsLeverArm()
    {
        TestAir air = AirAtPressure(SeaLevelPressure);
        var guidance = new OrdnanceGuidance(GuidanceMode.Pn, 4, 1.5, 25, 75, 0.2, 2, 1.5, 0.8, 5000, 1500);
        OrdnanceDefinition guided = GuidedDefinition(guidance, twist: false);
        var state = new OrdnanceState(V(0, 0, 1000), default, Identity, default)
        {
            NextGuidanceTimeS = 1e9,
            TvcInitialized = true,
            TvcYawRad = 0.05,
            TvcPitchRad = -0.1,
        };
        OrdnanceLoads loads = Loads(guided, air, state);
        Vec3d direction = Normalize(V(1, Math.Tan(0.05), Math.Tan(-0.1)));
        Vec3d thrustForce = Scale(direction, 1000);
        Near(thrustForce, loads.ForceBodyN);
        Near(Cross(V(-1.5, 0, 0), thrustForce), loads.MomentBodyNm);
        Assert.True(loads.MomentBodyNm.Y < 0);
        Assert.True(loads.MomentBodyNm.Z < 0);

        var positive = state with { TvcYawRad = -0.05, TvcPitchRad = 0.1 };
        OrdnanceLoads reversed = Loads(guided, air, positive);
        Assert.True(reversed.MomentBodyNm.Y > 0);
        Assert.True(reversed.MomentBodyNm.Z > 0);

        var burnout = state with { ElapsedS = 10 };
        OrdnanceLoads spent = Loads(guided, air, burnout);
        Near(default, spent.ForceBodyN);
        Near(default, spent.MomentBodyNm);
        OrdnanceState coasted = OrdnanceDynamics.Step(new OrdnanceSetup(guided, air, "o", "a"), burnout, 0, 0.01);
        double coastDistance = double.Hypot(0.05, 0.1);
        double coastScale = 1 - (0.02 / coastDistance);
        Near(0.05 * coastScale, coasted.TvcYawRad, 1e-12);
        Near(-0.1 * coastScale, coasted.TvcPitchRad, 1e-12);

        OrdnanceDefinition passive = Definition(airMotor: Motor(1000, 1000, 20, 30));
        OrdnanceLoads ignored = Loads(passive, air, state);
        Near(V(1000, 0, 0), ignored.ForceBodyN);
        Near(default, ignored.MomentBodyNm);
    }

    [Fact]
    public void AutopilotFeedforwardDampingScheduleAndSlewFollowTheContract()
    {
        TestAir air = AirAtPressure(SeaLevelPressure);
        const double density = 101325 / (287.05287 * 288.15);
        double speed = 150;
        double q = 0.5 * density * speed * speed;
        var guidance = new OrdnanceGuidance(GuidanceMode.Pn, 4, 1.5, 25, 75, 0.2, 2, 1.5, 0.8, 5000, 1500);
        OrdnanceDefinition def = GuidedDefinition(guidance, twist: false);
        var state = new OrdnanceState(V(0, 0, 1000), V(0, speed, 0), Identity, V(0, 0.2, -0.1))
        {
            NextGuidanceTimeS = 1e9,
            CommandedAccelerationMps2 = V(0, 0.5, 0.3),
        };
        var setup = new OrdnanceSetup(def, air, "o", "a");
        OrdnanceState next = OrdnanceDynamics.Step(setup, state, 0, Dt);
        (double yaw, double pitch) = ExpectedTvc(guidance, 100, 1000, q, V(0, 0.5, 0.3), state.BodyRatesRadps);
        Near(yaw, next.TvcYawRad, 1e-12);
        Near(pitch, next.TvcPitchRad, 1e-12);
        Assert.True(next.TvcInitialized);

        var ramping = state with { TvcInitialized = true };
        OrdnanceState slewed = OrdnanceDynamics.Step(setup, ramping, 0, 0.001);
        double distance = double.Hypot(yaw, pitch);
        double slewScale = distance <= 0.002 ? 1 : 0.002 / distance;
        Near(yaw * slewScale, slewed.TvcYawRad, 1e-12);
        Near(pitch * slewScale, slewed.TvcPitchRad, 1e-12);

        var dampingOnly = new OrdnanceGuidance(GuidanceMode.Pn, 4, 1.5, 25, 75, 0.5, 2, 1.5, 2.0, 5000, 1500);
        var fast = new OrdnanceState(V(0, 0, 1000), V(0, 50, 0), Identity, V(0, 1, 1))
        {
            NextGuidanceTimeS = 1e9,
            TvcInitialized = false,
        };
        var slow = new OrdnanceState(V(0, 0, 1000), V(0, 200, 0), Identity, V(0, 1, 1))
        {
            NextGuidanceTimeS = 1e9,
            TvcInitialized = false,
        };
        (double fastYaw, double fastPitch) = ExpectedTvc(dampingOnly, 100, 1000, 0.5 * density * 50 * 50, default,
            V(0, 1, 1));
        (double slowYaw, double slowPitch) = ExpectedTvc(dampingOnly, 100, 1000, 0.5 * density * 200 * 200, default,
            V(0, 1, 1));
        OrdnanceState fastNext = OrdnanceDynamics.Step(new OrdnanceSetup(GuidedDefinition(dampingOnly, twist: false),
            air, "o", "a"), fast, 0, 0.01);
        OrdnanceState slowNext = OrdnanceDynamics.Step(new OrdnanceSetup(GuidedDefinition(dampingOnly, twist: false),
            air, "o", "a"), slow, 0, 0.01);
        Near(fastYaw, fastNext.TvcYawRad, 1e-12);
        Near(fastPitch, fastNext.TvcPitchRad, 1e-12);
        Near(slowYaw, slowNext.TvcYawRad, 1e-12);
        Near(slowPitch, slowNext.TvcPitchRad, 1e-12);
        Assert.True(Math.Abs(slowPitch) < Math.Abs(fastPitch));
        Assert.True(fastNext.TvcPitchRad < 0);
        Assert.True(fastNext.TvcYawRad > 0);

        var highThrust = new OrdnanceGuidance(GuidanceMode.Pn, 4, 1.5, 25, 75, 0.5, 2, 1.5, 2.0, 5000, 1500);
        OrdnanceDefinition strong = GuidedDefinition(highThrust, twist: false,
            motor: Motor(2000, 2000, 20, 30));
        OrdnanceState strongNext = OrdnanceDynamics.Step(new OrdnanceSetup(strong, air, "o", "a"), fast, 0, 0.01);
        (double strongYaw, double strongPitch) = ExpectedTvc(highThrust, 100, 2000, 0.5 * density * 50 * 50, default,
            V(0, 1, 1));
        Near(strongYaw, strongNext.TvcYawRad, 1e-12);
        Near(strongPitch, strongNext.TvcPitchRad, 1e-12);
        Assert.True(Math.Abs(strongPitch) < Math.Abs(fastPitch));
    }

    [Fact]
    public void TvcVectorSlewStaysInsideTheDeflectionDisk()
    {
        TestAir air = AirAtPressure(SeaLevelPressure);
        const double maximum = 0.2;
        var guidance = new OrdnanceGuidance(GuidanceMode.Pn, 4, 1000, 25, 75, maximum, 2, 1.5, 0.8, 5000, 1500);
        OrdnanceDefinition definition = GuidedDefinition(guidance, twist: false);
        var setup = new OrdnanceSetup(definition, air, "o", "a");
        double lateralAcceleration = 10 * Math.Tan(0.53);
        var state = new OrdnanceState(V(0, 0, 1000), default, Identity, default)
        {
            NextGuidanceTimeS = 1e9,
            CommandedAccelerationMps2 = V(0, lateralAcceleration, 0),
            TvcInitialized = true,
            TvcYawRad = 0.7 * maximum,
            TvcPitchRad = 0.7 * maximum,
        };
        Assert.True(double.Hypot(state.TvcYawRad, state.TvcPitchRad) < maximum);
        OrdnanceState next = OrdnanceDynamics.Step(setup, state, 0, 0.029);
        Assert.True(double.Hypot(next.TvcYawRad, next.TvcPitchRad) <= maximum + 1e-12);

        var zero = state with { TvcYawRad = 0, TvcPitchRad = 0, TvcInitialized = false };
        OrdnanceState commandOnly = OrdnanceDynamics.Step(setup, zero, 0, 0.029);
        double deltaYaw = commandOnly.TvcYawRad - state.TvcYawRad;
        double deltaPitch = commandOnly.TvcPitchRad - state.TvcPitchRad;
        double deltaDistance = double.Hypot(deltaYaw, deltaPitch);
        double scale = 0.058 / deltaDistance;
        Near(state.TvcYawRad + (deltaYaw * scale), next.TvcYawRad, 1e-12);
        Near(state.TvcPitchRad + (deltaPitch * scale), next.TvcPitchRad, 1e-12);
    }

    [Fact]
    public void GuidanceStateAndYamlValidationRejectsBadInputs()
    {
        Assert.Throws<ArgumentException>(() => new OrdnanceGuidance((GuidanceMode)9, 4, 1, 25, 75, 0.2, 2, 1.5, 0.8,
            5000, 1500));
        Assert.Throws<ArgumentOutOfRangeException>(() => new OrdnanceGuidance(GuidanceMode.Pn, 0, 1, 25, 75, 0.2, 2,
            1.5, 0.8, 5000, 1500));
        Assert.Throws<ArgumentOutOfRangeException>(() => new OrdnanceGuidance(GuidanceMode.Pn, 4, 0, 25, 75, 0.2, 2,
            1.5, 0.8, 5000, 1500));
        Assert.Throws<ArgumentOutOfRangeException>(() => new OrdnanceGuidance(GuidanceMode.Pn, 4, 1, 19, 75, 0.2, 2,
            1.5, 0.8, 5000, 1500));
        Assert.Throws<ArgumentOutOfRangeException>(() => new OrdnanceGuidance(GuidanceMode.Pn, 4, 1, 31, 75, 0.2, 2,
            1.5, 0.8, 5000, 1500));
        Assert.Throws<ArgumentOutOfRangeException>(() => new OrdnanceGuidance(GuidanceMode.Pn, 4, 1, 25, 49, 0.2, 2,
            1.5, 0.8, 5000, 1500));
        Assert.Throws<ArgumentOutOfRangeException>(() => new OrdnanceGuidance(GuidanceMode.Pn, 4, 1, 25, 101, 0.2, 2,
            1.5, 0.8, 5000, 1500));
        Assert.Throws<ArgumentOutOfRangeException>(() => new OrdnanceGuidance(GuidanceMode.Pn, 4, 1, 25, 75, 0, 2,
            1.5, 0.8, 5000, 1500));
        Assert.Throws<ArgumentOutOfRangeException>(() => new OrdnanceGuidance(GuidanceMode.Pn, 4, 1, 25, 75,
            Math.PI / 2, 2, 1.5, 0.8, 5000, 1500));
        Assert.Throws<ArgumentOutOfRangeException>(() => new OrdnanceGuidance(GuidanceMode.Pn, 4, 1, 25, 75, 0.2, 0,
            1.5, 0.8, 5000, 1500));
        Assert.Throws<ArgumentOutOfRangeException>(() => new OrdnanceGuidance(GuidanceMode.Pn, 4, 1, 25, 75, 0.2, 2,
            0, 0.8, 5000, 1500));
        Assert.Throws<ArgumentOutOfRangeException>(() => new OrdnanceGuidance(GuidanceMode.Pn, 4, 1, 25, 75, 0.2, 2,
            1.5, -0.1, 5000, 1500));
        Assert.Throws<ArgumentOutOfRangeException>(() => new OrdnanceGuidance(GuidanceMode.Pn, 4, 1, 25, 75, 0.2, 2,
            1.5, 0.8, 0, 1500));
        Assert.Throws<ArgumentOutOfRangeException>(() => new OrdnanceGuidance(GuidanceMode.Pn, 4, 1, 25, 75, 0.2, 2,
            1.5, 0.8, 5000, 0));
        Assert.Throws<ArgumentException>(() => new OrdnanceDefinition(100, 1, 1, 0.02, 2, 1, Curve(), 0.5, default,
            null, new OrdnanceGuidance(GuidanceMode.Pn, 4, 1, 25, 75, 0.2, 2, 1.5, 0.8, 5000, 1500)));

        string valid = Fixture("OrdnanceFixtures/guided-ordnance.yaml").ReplaceLineEndings("\n");
        (string From, string To)[] cases =
        {
            ("mode: pn", "mode: bogus"),
            ("navigation_constant_lin: 4", "navigation_constant_lin: 0"),
            ("maximum_acceleration_mps2: 1.5", "maximum_acceleration_mps2: 0"),
            ("midcourse_rate_hz: 25", "midcourse_rate_hz: 10"),
            ("terminal_rate_hz: 75", "terminal_rate_hz: 200"),
            ("maximum_angle_deg: 10", "maximum_angle_deg: 90"),
            ("slew_rate_rad_per_s: 2", "slew_rate_rad_per_s: 0"),
            ("lever_m: 1.5", "lever_m: 0"),
            ("rate_damping_s: 0.8", "rate_damping_s: -1"),
            ("dynamic_pressure_reference_pa: 5000", "dynamic_pressure_reference_pa: 0"),
            ("thrust_reference_n: 1500", "thrust_reference_n: 0"),
            ("guidance:\n", "guidance:\n  extra: 1\n"),
            ("  tvc:\n", "  tvc:\n    extra: 1\n"),
            ("  mode: pn\n", ""),
            ("    maximum_angle_deg: 10\n", "    maximum_angle_deg: 10\n    maximum_angle_rad: 0.1\n")
        };
        foreach ((string from, string to) in cases)
        {
            Assert.Contains(from, valid, StringComparison.Ordinal);
            string changed = valid.Replace(from, to, StringComparison.Ordinal);
            Assert.NotEqual(valid, changed);
            Assert.Throws<InvalidDataException>(() => ConfigBaker.Bake(changed));
        }

        byte[] pack = ConfigBaker.Bake(valid);
        Assert.Throws<InvalidDataException>(() => Load(pack[..^1]));
        Assert.Throws<InvalidDataException>(() => Load(pack[..^81]));
        byte[] badMode = (byte[])pack.Clone();
        badMode[^81] = 2;
        Assert.Throws<InvalidDataException>(() => Load(badMode));
        byte[] badValue = (byte[])pack.Clone();
        BinaryPrimitives.WriteDoubleLittleEndian(badValue.AsSpan(badValue.Length - 80), 0);
        Assert.Throws<InvalidDataException>(() => Load(badValue));
        byte[] future = (byte[])pack.Clone();
        BinaryPrimitives.WriteUInt16LittleEndian(future.AsSpan(24), 3);
        Assert.Throws<InvalidDataException>(() => Load(future));

        byte[] passive = ConfigBaker.Bake(Fixture("OrdnanceFixtures/synthetic-ordnance.yaml"));
        Assert.Throws<InvalidDataException>(() => Load([.. passive, 1]));

        var guidedDef = GuidedDefinition(new OrdnanceGuidance(GuidanceMode.Pn, 4, 1.5, 25, 75, 0.2, 2, 1.5, 0.8,
            5000, 1500));
        Assert.Throws<ArgumentOutOfRangeException>(() => OrdnanceDynamics.Prepare(guidedDef,
            new OrdnanceState(default, default, Identity, default) { NextGuidanceTimeS = -1 }));
        Assert.Throws<ArgumentOutOfRangeException>(() => OrdnanceDynamics.Prepare(guidedDef,
            new OrdnanceState(default, default, Identity, default) { TvcPitchRad = 0.3 }));
        Assert.Throws<ArgumentOutOfRangeException>(() => OrdnanceDynamics.Prepare(guidedDef,
            new OrdnanceState(default, default, Identity, default) { TvcYawRad = -0.3 }));
        Assert.Throws<ArgumentOutOfRangeException>(() => OrdnanceDynamics.Prepare(guidedDef,
            new OrdnanceState(default, default, Identity, default) { TvcPitchRad = 0.15, TvcYawRad = 0.15 }));
        Assert.Throws<ArgumentOutOfRangeException>(() => OrdnanceDynamics.Prepare(guidedDef,
            new OrdnanceState(default, default, Identity, default) { NextGuidanceTimeS = double.PositiveInfinity }));
        Assert.Throws<ArgumentOutOfRangeException>(() => OrdnanceDynamics.Prepare(guidedDef,
            new OrdnanceState(default, default, Identity, default) { CommandedAccelerationMps2 = V(double.NaN, 0, 0) }));
        Assert.Throws<ArgumentOutOfRangeException>(() => OrdnanceDynamics.Prepare(guidedDef,
            new OrdnanceState(default, default, Identity, default)
            {
                CommandedAccelerationMps2 = V(double.PositiveInfinity, 0, 0),
            }));
    }

    [Fact]
    public void GuidedWorldSnapshotScratchTrackAndAllocationContracts()
    {
        (SimDefSet assets, string key) = GuidedAssets();
        var initial = new OrdnanceState(V(0, 0, 1000), V(0, 150, 0), Identity, default) { ElapsedS = 0 };
        var track = new OrdnanceTargetTrack(V(0, 1000, 1000), V(50, 0, 0), default, true);
        SimWorld first = SimWorld.CreateOrdnance(Dt, 7, 4, 4, assets, key, "air.simdef", initial, track);
        Assert.Equal(9u, SimWorld.CaptureSnapshot(in first).Header.SchemaVersion);
        Assert.Equal(track, first.TargetTrack);
        byte[] baseHash = Hash(first);
        first.SetOrdnanceTargetTrack(track with { Valid = false });
        Assert.NotEqual(baseHash, Hash(first));
        Assert.Throws<ArgumentOutOfRangeException>(() =>
            first.SetOrdnanceTargetTrack(track with { PositionM = V(double.NaN, 0, 0) }));
        first.SetOrdnanceTargetTrack(track);

        SimWorld unguided = SimWorld.CreateOrdnance(Dt, 7, 4, 4, assets, "ordnance.simdef", "air.simdef", initial);
        Assert.Equal(8u, SimWorld.CaptureSnapshot(in unguided).Header.SchemaVersion);
        Assert.Throws<InvalidOperationException>(() => { _ = unguided.TargetTrack; });
        Assert.Throws<InvalidOperationException>(() => unguided.SetOrdnanceTargetTrack(track));
        SimWorld otherTrack = SimWorld.CreateOrdnance(Dt, 7, 4, 4, assets, key, "air.simdef", initial,
            track with { Valid = false });
        Assert.NotEqual(baseHash, Hash(otherTrack));

        SimWorld second = SimWorld.CreateOrdnance(Dt, 7, 4, 4, assets, key, "air.simdef", initial, track);
        SimWorld.AdvanceSteps(ref first, default, 60, Dt);
        SimWorld.AdvanceSteps(ref second, default, 60, Dt);
        Assert.Equal(Hash(first), Hash(second));
        Assert.True(Length(first.Ordnance.CommandedAccelerationMps2) > 0);
        Assert.True(first.Ordnance.TvcInitialized);
        Assert.True(Math.Abs(first.Ordnance.TvcYawRad) > 0 || Math.Abs(first.Ordnance.TvcPitchRad) > 0);

        OrdnanceState savedState = first.Ordnance;
        OrdnanceTargetTrack savedTrack = first.TargetTrack;
        SimSnapshot snapshot = SimWorld.CaptureSnapshot(in first);
        Assert.Equal(9u, snapshot.Header.SchemaVersion);
        Assert.Equal(savedState, snapshot.State.Ordnance);
        Assert.Equal(savedTrack, snapshot.State.TargetTrack);
        SimWorld.AdvanceSteps(ref first, default, 30, Dt);
        byte[] later = Hash(first);
        SimWorld restored = SimWorld.CreateOrdnance(Dt, 7, 4, 4, assets, key, "air.simdef", initial,
            track with { Valid = false });
        Assert.True(SimWorld.TryRestoreSnapshot(in snapshot, ref restored));
        Assert.Equal(savedState, restored.Ordnance);
        Assert.Equal(savedTrack, restored.TargetTrack);
        SimWorld.AdvanceSteps(ref restored, default, 30, Dt);
        Assert.Equal(later, Hash(restored));

        SimWorld scratch = SimWorld.CreateOrdnance(Dt, 7, 4, 4, assets, key, "air.simdef", initial, track);
        SimWorld.CloneForScratch(in first, ref scratch);
        Assert.Equal(later, Hash(scratch));
        SimWorld.AdvanceSteps(ref scratch, default, 1, Dt);
        Assert.Equal(later, Hash(first));

        SimWorld allocation = SimWorld.CreateOrdnance(Dt, 9, 4, 4, assets, key, "air.simdef", initial, track);
        PlayerInput input = default;
        SimWorld.AdvanceSteps(ref allocation, in input, 30, Dt);
        long max = 0;
        int gen0 = GC.CollectionCount(0);
        for (int step = 0; step < 1_000; step++)
        {
            long before = GC.GetAllocatedBytesForCurrentThread();
            SimWorld.AdvanceSteps(ref allocation, in input, 1, Dt);
            long allocated = GC.GetAllocatedBytesForCurrentThread() - before;
            max = Math.Max(max, allocated);
        }

        int collected = GC.CollectionCount(0) - gen0;
        Assert.Equal(0, max);
        Assert.Equal(0, collected);
        Assert.True(allocation.Ordnance.ElapsedS > 2.5);
    }

    [Fact]
    public void HighOffBoresightTvcSweepStaysWithinDampingBounds()
    {
        TestAir air = AirAtPressure(SeaLevelPressure);
        var guidance = new OrdnanceGuidance(GuidanceMode.Pn, 4, 1.5, 25, 75, 0.2, 2, 1.5, 0.8, 5000, 1500);
        OrdnanceDefinition definition = GuidedDefinition(guidance, twist: true);
        var setup = new OrdnanceSetup(definition, air, "o", "a");

        for (int degrees = 0; degrees <= 150; degrees += 15)
        {
            double angle = degrees * Math.PI / 180;
            var targetOffset = new Vec3d(1500 * Math.Cos(angle), 1500 * Math.Sin(angle), 0);
            Vec3d targetPosition = Add(new Vec3d(0, 0, 1000), targetOffset);
            Vec3d targetVelocity = Scale(targetOffset, -500.0 / 1500.0);
            var track = new OrdnanceTargetTrack(targetPosition, targetVelocity, default, true);
            var state = new OrdnanceState(new Vec3d(0, 0, 1000), new Vec3d(200, 0, 0), Identity, default);
            double maxRate = 0;
            double tailMax = 0;
            double tailChange = 0;
            Vec3d previousRate = default;
            for (int step = 0; step < 480; step++)
            {
                state = OrdnanceDynamics.Step(setup, state, step * Dt, Dt, track);
                double rate = Length(state.BodyRatesRadps);
                maxRate = Math.Max(maxRate, rate);
                if (step >= 240)
                {
                    tailMax = Math.Max(tailMax, rate);
                    tailChange = Math.Max(tailChange, Length(Subtract(state.BodyRatesRadps, previousRate)));
                }

                previousRate = state.BodyRatesRadps;
                Assert.True(rate < 20, $"off-boresight {degrees} rate {rate}");
                Assert.True(Math.Abs(state.TvcPitchRad) <= guidance.TvcMaximumAngleRad + 1e-12);
                Assert.True(Math.Abs(state.TvcYawRad) <= guidance.TvcMaximumAngleRad + 1e-12);
            }

            Assert.True(maxRate < 5, $"off-boresight {degrees} peak rate {maxRate}");
            Assert.True(tailMax < 0.5, $"off-boresight {degrees} tail rate {tailMax}");
            Assert.True(tailChange < 0.01, $"off-boresight {degrees} rate step {tailChange}");
            Assert.True(Length(state.BodyRatesRadps) < 0.5, $"off-boresight {degrees} late rate");
        }
    }

    private static (SimDefSet Assets, string Key) GuidedAssets()
    {
        var packs = new Dictionary<string, ReadOnlyMemory<byte>>
        {
            ["guided.simdef"] = ConfigBaker.Bake(Fixture("OrdnanceFixtures/guided-ordnance.yaml")),
            ["ordnance.simdef"] = ConfigBaker.Bake(Fixture("OrdnanceFixtures/synthetic-ordnance.yaml")),
            ["air.simdef"] = ConfigBaker.Bake(Fixture("FlightFixtures/air.yaml"))
        };
        return (SimDef.Load(packs), "guided.simdef");
    }

    private static OrdnanceDragCurve Curve() => new(new[]
    {
        new OrdnanceDragKnot(0, 0.3), new OrdnanceDragKnot(1, 0.4), new OrdnanceDragKnot(2, 0.5)
    });

    private static OrdnanceMotor Motor(double sea = 1000, double vacuum = 1000, double burn = 6,
        double propellant = 30) => new(new[] { new OrdnanceMotorStage(0, burn, propellant, sea, vacuum) });

    private static OrdnanceDefinition GuidedDefinition(OrdnanceGuidance guidance, bool twist = false,
        OrdnanceMotor? motor = null)
    {
        double dist = twist ? 0.5 : 0;
        return new OrdnanceDefinition(100, 1.5, 12, 0.02, 2, twist ? 1 : 0, Curve(), dist, default,
            motor ?? Motor(), guidance);
    }

    private static OrdnanceDefinition Definition(OrdnanceMotor? airMotor) =>
        new(100, 1.5, 12, 0.02, 2, 0, Curve(), 0, default, airMotor);

    private static (double Yaw, double Pitch) ExpectedTvc(OrdnanceGuidance guidance, double mass, double thrust,
        double dynamicPressure, Vec3d desiredBody, Vec3d rates)
    {
        double schedule = (guidance.DynamicPressureReferencePa /
            (dynamicPressure + guidance.DynamicPressureReferencePa)) *
            (guidance.ThrustReferenceN / (thrust + guidance.ThrustReferenceN));
        double gain = guidance.RateDampingGainS * schedule;
        double yawRaw = Math.Atan2(mass * desiredBody.Y, thrust) + (gain * rates.Z);
        double pitchRaw = Math.Atan2(mass * desiredBody.Z, thrust) - (gain * rates.Y);
        double magnitude = double.Hypot(yawRaw, pitchRaw);
        if (magnitude == 0)
        {
            return (0, 0);
        }

        double scale = guidance.TvcMaximumAngleRad * Math.Tanh(magnitude / guidance.TvcMaximumAngleRad) / magnitude;
        return (yawRaw * scale, pitchRaw * scale);
    }

    private static Vec3d SoftLimit(Vec3d value, double limit)
    {
        double magnitude = Length(value);
        return magnitude == 0 ? default : Scale(value, limit * Math.Tanh(magnitude / limit) / magnitude);
    }

    private static OrdnanceLoads Loads(OrdnanceDefinition definition, IAtmosphereService air, in OrdnanceState state,
        double timeS = 0) => OrdnanceDynamics.Evaluate(definition, air, state, timeS);

    private static OrdnanceDefinition Load(byte[] pack) =>
        SimDef.Load(new Dictionary<string, ReadOnlyMemory<byte>> { ["ordnance.simdef"] = pack })
            .Ordnances["ordnance.simdef"];

    private static string Fixture(string relative) =>
        File.ReadAllText(Path.Combine(AppContext.BaseDirectory, relative));

    private static byte[] Hash(SimWorld world)
    {
        var digest = new byte[32];
        SimWorld.ComputeStateHash(in world, digest);
        return digest;
    }

    private static TestAir AirAtPressure(double pressurePa, double temperature = 288.15, double sound = 340,
        Vec3d? wind = null) => new(pressurePa / (GasConstant * temperature), temperature, sound, wind ?? default);

    private static Vec3d V(double x, double y, double z) => new(x, y, z);

    private static Vec3d Add(Vec3d a, Vec3d b) => new(a.X + b.X, a.Y + b.Y, a.Z + b.Z);

    private static Vec3d Subtract(Vec3d a, Vec3d b) => new(a.X - b.X, a.Y - b.Y, a.Z - b.Z);

    private static Vec3d Scale(Vec3d a, double s) => new(a.X * s, a.Y * s, a.Z * s);

    private static Vec3d Cross(Vec3d a, Vec3d b) =>
        new(a.Y * b.Z - a.Z * b.Y, a.Z * b.X - a.X * b.Z, a.X * b.Y - a.Y * b.X);

    private static Vec3d Normalize(Vec3d value)
    {
        double length = Length(value);
        return Scale(value, 1 / length);
    }

    private static double Length(Vec3d a) => double.Hypot(double.Hypot(a.X, a.Y), a.Z);

    private static void Near(double expected, double actual, double tolerance = 1e-9) =>
        Assert.InRange(Math.Abs(actual - expected), 0, tolerance);

    private static void Near(Vec3d expected, Vec3d actual, double tolerance = 1e-9)
    {
        Near(expected.X, actual.X, tolerance);
        Near(expected.Y, actual.Y, tolerance);
        Near(expected.Z, actual.Z, tolerance);
    }

    private sealed class TestAir(double density, double temperature, double sound, Vec3d wind) : IAtmosphereService
    {
        public AtmosphereSample Sample(Vec3d positionM, double timeS) => new()
        {
            DensityKgM3 = density,
            TemperatureK = temperature,
            SpeedOfSoundMps = sound,
            WindMps = wind
        };

        public double GeometricAltitudeM(Vec3d positionM) => positionM.Z;
    }
}
