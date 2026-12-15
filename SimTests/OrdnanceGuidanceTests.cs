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
    public void GuidedSchemaThreeRoundTripsAndSchemaTwoIsRejected()
    {
        string yaml = Fixture("OrdnanceFixtures/guided-ordnance.yaml");
        byte[] pack = ConfigBaker.Bake(yaml);
        Assert.Equal(pack, ConfigBaker.Bake(yaml));
        Assert.Equal((ushort)SimDefRole.Ordnance, BinaryPrimitives.ReadUInt16LittleEndian(pack.AsSpan(12)));
        Assert.Equal((ushort)3, BinaryPrimitives.ReadUInt16LittleEndian(pack.AsSpan(24)));
        Assert.Equal(338, pack.Length);

        OrdnanceDefinition guided = Load(pack);
        Assert.NotNull(guided.Guidance);
        Assert.NotNull(guided.Aerodynamics);
        Assert.NotNull(guided.Motor);
        Near(15, guided.Aerodynamics!.CnAlphaPerRad);
        Near(8, guided.Aerodynamics.CnMaxLin);
        Near(0.02, guided.Aerodynamics.InducedDragLin);
        Near(2.5, guided.Aerodynamics.CnDeltaPerRad);
        Near(15 * Math.PI / 180, guided.Aerodynamics.FinControlLimitRad, 1e-12);
        Near(1.5, guided.Aerodynamics.FinLeverM);
        Near(4, guided.Aerodynamics.FinSlewRateRadPerS);
        Near(4, guided.Guidance!.NavigationConstantLin);
        Near(150, guided.Guidance.MaximumAccelerationMps2);
        Near(25, guided.Guidance.MidcourseRateHz);
        Near(75, guided.Guidance.TerminalRateHz);
        Near(10, guided.Guidance.AttitudeGainPerS);
        Near(0.04, guided.Guidance.RateTimeConstantS);
        Near(10 * Math.PI / 180, guided.Guidance.TvcMaximumAngleRad, 1e-12);
        Near(4, guided.Guidance.TvcSlewRateRadPerS);
        Near(1.5, guided.Guidance.TvcLeverM);

        byte[] passive = ConfigBaker.Bake(Fixture("OrdnanceFixtures/synthetic-ordnance.yaml"));
        Assert.Equal(249, passive.Length);
        OrdnanceDefinition unguided = Load(passive);
        Assert.Null(unguided.Guidance);
        Assert.Null(unguided.Aerodynamics);

        byte[] superseded = (byte[])passive.Clone();
        BinaryPrimitives.WriteUInt16LittleEndian(superseded.AsSpan(24), 2);
        InvalidDataException error = Assert.Throws<InvalidDataException>(() => Load(superseded));
        Assert.Contains("Superseded", error.Message, StringComparison.Ordinal);

        byte[] future = (byte[])pack.Clone();
        BinaryPrimitives.WriteUInt16LittleEndian(future.AsSpan(24), 4);
        Assert.Throws<InvalidDataException>(() => Load(future));
    }

    [Fact]
    public void BothDocumentedOrdnanceExamplesBakeAndLoad()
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
        Assert.NotNull(guided.Aerodynamics);
        Near(10 * Math.PI / 180, guided.Guidance!.TvcMaximumAngleRad, 1e-12);
    }

    [Fact]
    public void PnApnSoftLimitAndAnchoredScheduleFollowTheContract()
    {
        TestAir air = AirAtPressure(SeaLevelPressure);
        OrdnanceGuidance pn = Guidance(maxAcceleration: 1000);
        OrdnanceDefinition definition = GuidedDefinition(pn, cxK: 0);
        var setup = new OrdnanceSetup(definition, air, "o", "a");
        var state = new OrdnanceState(V(0, 0, 1000), V(0, 200, 0), Identity, default);
        var track = new OrdnanceTargetTrack(V(0, 1000, 1000), V(100, 0, 0), default, true);
        OrdnanceState next = OrdnanceDynamics.Step(setup, state, 0, Dt, track);
        Vec3d pnRaw = V(80, 0, 0);
        Near(SoftLimit(pnRaw, 1000), next.CommandedAccelerationMps2);
        Near(0.04, next.NextGuidanceTimeS, 1e-12);
        Assert.True(next.TurnInLatched);
        Assert.True(next.TvcInitialized);
        Assert.True(next.FinInitialized);

        var apnTrack = new OrdnanceTargetTrack(V(0, 1000, 1000), V(100, 0, 0), V(50, 30, 0), true);
        OrdnanceState apnNext = OrdnanceDynamics.Step(
            new OrdnanceSetup(GuidedDefinition(Guidance(GuidanceMode.Apn, maxAcceleration: 1000), cxK: 0), air, "o", "a"),
            state, 0, Dt, apnTrack);
        Near(SoftLimit(V(180, 0, 0), 1000), apnNext.CommandedAccelerationMps2);

        OrdnanceDefinition saturated = GuidedDefinition(Guidance(maxAcceleration: 10), cxK: 0);
        OrdnanceState clipped = OrdnanceDynamics.Step(new OrdnanceSetup(saturated, air, "o", "a"), state, 0, Dt,
            track);
        Near(SoftLimit(pnRaw, 10), clipped.CommandedAccelerationMps2);

        var near = new OrdnanceTargetTrack(V(0, 100, 1000), default, default, true);
        OrdnanceState terminal = OrdnanceDynamics.Step(setup, state, 0, Dt, near);
        Near(1.0 / 75, terminal.NextGuidanceTimeS, 1e-12);

        OrdnanceState invalid = OrdnanceDynamics.Step(setup, state, 0, Dt, default);
        Near(default, invalid.CommandedAccelerationMps2);
        Near(0.04, invalid.NextGuidanceTimeS, 1e-12);
        Assert.False(invalid.TurnInLatched);

        var held = state with
        {
            NextGuidanceTimeS = 0.05,
            CommandedAccelerationMps2 = V(2, 3, 4),
            TurnInLatched = true,
        };
        OrdnanceState beforeDue = OrdnanceDynamics.Step(setup, held, 0, 0.01, track);
        Near(V(2, 3, 4), beforeDue.CommandedAccelerationMps2);
        Near(0.05, beforeDue.NextGuidanceTimeS, 1e-15);
    }

    [Fact]
    public void HobsTurnInGeometryFallbackLatchAndPostCpaRules()
    {
        TestAir air = AirAtPressure(SeaLevelPressure);
        OrdnanceDefinition definition = GuidedDefinition(Guidance(maxAcceleration: 50), cxK: 0);
        var setup = new OrdnanceSetup(definition, air, "o", "a");
        var state = new OrdnanceState(V(0, 0, 1000), V(250, 0, 0), Identity, default);

        double angle = 120 * Math.PI / 180;
        var target = new OrdnanceTargetTrack(V(1500 * Math.Cos(angle), 1500 * Math.Sin(angle), 1000),
            default, default, true);
        OrdnanceState turnedIn = OrdnanceDynamics.Step(setup, state, 0, Dt, target);
        Assert.False(turnedIn.TurnInLatched);
        Near(V(0, 50, 0), turnedIn.CommandedAccelerationMps2);
        Near(0.04, turnedIn.NextGuidanceTimeS, 1e-12);

        var behind = new OrdnanceTargetTrack(V(-1500, 0, 1000), default, default, true);
        OrdnanceState fallback = OrdnanceDynamics.Step(setup, state, 0, Dt, behind);
        Assert.False(fallback.TurnInLatched);
        Near(V(0, 0, 50), fallback.CommandedAccelerationMps2);

        var approaching = new OrdnanceTargetTrack(V(1000, 0, 1000), default, default, true);
        OrdnanceState latched = OrdnanceDynamics.Step(setup, state, 0, Dt, approaching);
        Assert.True(latched.TurnInLatched);

        var receding = new OrdnanceState(V(0, 0, 1000), V(-250, 0, 0), Identity, default)
        {
            TurnInLatched = true,
        };
        var away = new OrdnanceTargetTrack(V(1000, 0, 1000), V(500, 0, 0), default, true);
        OrdnanceState passed = OrdnanceDynamics.Step(setup, receding, 0, Dt, away);
        Assert.True(passed.TurnInLatched);
        Near(default, passed.CommandedAccelerationMps2);
        Near(0.04, passed.NextGuidanceTimeS, 1e-12);
    }

    [Fact]
    public void NormalForceInducedDragFinsAndHighAoSaturationMatchTheContract()
    {
        TestAir air = AirAtPressure(SeaLevelPressure);
        OrdnanceGuidance guidance = Guidance();
        OrdnanceAerodynamics aero = Aero();
        OrdnanceDefinition definition = GuidedDefinition(guidance, cxK: 0, aerodynamics: aero);
        double speed = 200;
        double flowAngle = 0.15;
        Vec3d bodyFlow = V(speed * Math.Cos(flowAngle), 0, speed * Math.Sin(flowAngle));
        var state = new OrdnanceState(V(0, 0, 1000), bodyFlow, Identity, default);
        OrdnanceLoads loads = Evaluate(definition, air, state, elapsed: 10);
        double pressure = 0.5 * air.Sample(default, 0).DensityKgM3 * speed * speed;
        double pressureArea = pressure * 0.08;
        double mach = speed / 340;
        double cnBody = 6 * Math.Tanh(12 * Math.Sin(flowAngle) / 6);
        double cd = 0.12 * cnBody * cnBody;
        Vec3d flowUnit = Scale(bodyFlow, 1 / speed);
        Vec3d dragForce = Scale(flowUnit, -pressureArea * cd);
        Vec3d normalForce = V(0, 0, -pressureArea * cnBody);
        Near(Add(dragForce, normalForce), loads.ForceBodyN);
        Near(Cross(V(-0.2, 0, 0), Add(dragForce, normalForce)), loads.MomentBodyNm);

        // Fin signs and lever arm.
        Vec3d forwardFlow = V(speed, 0, 0);
        var finState = new OrdnanceState(V(0, 0, 1000), forwardFlow, Identity, default)
        {
            FinYawRad = 0.1,
            FinPitchRad = 0.2,
        };
        OrdnanceLoads finLoads = Evaluate(definition, air, finState, elapsed: 10);
        double delta = double.Hypot(0.1, 0.2);
        double factor = 2.5 * Math.Sin(delta) / delta;
        Vec3d cnFin = V(0, 0.1 * factor, 0.2 * factor);
        Vec3d finForce = Scale(cnFin, pressureArea);
        double finCd = 0.12 * ((cnFin.Y * cnFin.Y) + (cnFin.Z * cnFin.Z));
        Vec3d finDrag = Scale(forwardFlow, -pressureArea * finCd / speed);
        Near(Add(finForce, finDrag), finLoads.ForceBodyN);
        Near(Cross(V(-1.5, 0, 0), finForce), finLoads.MomentBodyNm);

        // 120 degrees of incidence stay bounded by cn_max and the induced-drag bound.
        double wideAngle = 120 * Math.PI / 180;
        Vec3d wideFlow = V(speed * Math.Cos(wideAngle), 0, speed * Math.Sin(wideAngle));
        OrdnanceLoads wide = Evaluate(definition, air, new OrdnanceState(V(0, 0, 1000), wideFlow, Identity, default),
            elapsed: 10);
        double word = pressureArea * 6;
        double wideDragBound = pressureArea * (0.3 + (0.12 * 36));
        Assert.True(Length(wide.ForceBodyN) <= word + wideDragBound + 1e-6);
        Assert.True(double.IsFinite(wide.ForceBodyN.X) && double.IsFinite(wide.ForceBodyN.Z));
        Assert.True(Math.Abs(wide.MomentBodyNm.Y) <= pressureArea * ((6 + 0.5 + (0.12 * 36)) * 0.2) + 1e-6);
    }

    [Fact]
    public void AutopilotTvcAndFinSignsRotateTowardCommandedAcceleration()
    {
        TestAir air = AirAtPressure(SeaLevelPressure);
        OrdnanceDefinition definition = GuidedDefinition(Guidance(maxAcceleration: 100));
        var setup = new OrdnanceSetup(definition, air, "o", "a");
        double speed = 250;
        var baseState = new OrdnanceState(V(0, 0, 1000), V(speed, 0, 0), Identity, default)
        {
            NextGuidanceTimeS = 1e9,
            CommandedAccelerationMps2 = V(0, 30, 0),
        };
        OrdnanceState right = OrdnanceDynamics.Step(setup, baseState, 0, Dt);
        Assert.True(right.FinYawRad < 0);
        Assert.True(right.TvcYawRad < 0);
        Assert.True(right.BodyRatesRadps.Z > 0);

        var down = baseState with { CommandedAccelerationMps2 = V(0, 0, 30) };
        OrdnanceState pitchDown = OrdnanceDynamics.Step(setup, down, 0, Dt);
        Assert.True(pitchDown.FinPitchRad < 0);
        Assert.True(pitchDown.TvcPitchRad < 0);
        Assert.True(pitchDown.BodyRatesRadps.Y < 0);

        // Vector slew stays inside the fin disk.
        double limit = definition.Aerodynamics!.FinControlLimitRad;
        var edge = baseState with
        {
            FinInitialized = true,
            FinYawRad = 0.7 * limit,
            FinPitchRad = 0.7 * limit,
            TvcInitialized = true,
        };
        OrdnanceState slewed = OrdnanceDynamics.Step(setup, edge, 0, 0.029);
        Assert.True(double.Hypot(slewed.FinYawRad, slewed.FinPitchRad) <= limit + 1e-12);
        Assert.True(double.Hypot(slewed.TvcYawRad, slewed.TvcPitchRad) <=
            definition.Guidance!.TvcMaximumAngleRad + 1e-12);
    }

    [Fact]
    public void GuidanceStateValidationYamlAndBinaryRejection()
    {
        Assert.Throws<ArgumentOutOfRangeException>(() =>
            new OrdnanceAerodynamics(-1, 6, 0.1, 2, 0.2, 1.5, 4));
        Assert.Throws<ArgumentOutOfRangeException>(() =>
            new OrdnanceAerodynamics(12, 0, 0.1, 2, 0.2, 1.5, 4));
        Assert.Throws<ArgumentOutOfRangeException>(() =>
            new OrdnanceAerodynamics(12, 6, -0.1, 2, 0.2, 1.5, 4));
        Assert.Throws<ArgumentOutOfRangeException>(() =>
            new OrdnanceAerodynamics(12, 6, 0.1, -1, 0.2, 1.5, 4));
        Assert.Throws<ArgumentOutOfRangeException>(() =>
            new OrdnanceAerodynamics(12, 6, 0.1, 2, 0, 1.5, 4));
        Assert.Throws<ArgumentOutOfRangeException>(() =>
            new OrdnanceAerodynamics(12, 6, 0.1, 2, Math.PI / 2, 1.5, 4));
        Assert.Throws<ArgumentOutOfRangeException>(() =>
            new OrdnanceAerodynamics(12, 6, 0.1, 2, 0.2, 0, 4));
        Assert.Throws<ArgumentOutOfRangeException>(() =>
            new OrdnanceAerodynamics(12, 6, 0.1, 2, 0.2, 1.5, 0));

        Assert.Throws<ArgumentException>(() =>
            new OrdnanceGuidance((GuidanceMode)9, 4, 80, 25, 75, 5, 0.08, 0.2, 4, 1.5));
        Assert.Throws<ArgumentOutOfRangeException>(() =>
            new OrdnanceGuidance(GuidanceMode.Pn, 0, 80, 25, 75, 5, 0.08, 0.2, 4, 1.5));
        Assert.Throws<ArgumentOutOfRangeException>(() =>
            new OrdnanceGuidance(GuidanceMode.Pn, 4, 0, 25, 75, 5, 0.08, 0.2, 4, 1.5));
        Assert.Throws<ArgumentOutOfRangeException>(() =>
            new OrdnanceGuidance(GuidanceMode.Pn, 4, 80, 19, 75, 5, 0.08, 0.2, 4, 1.5));
        Assert.Throws<ArgumentOutOfRangeException>(() =>
            new OrdnanceGuidance(GuidanceMode.Pn, 4, 80, 25, 101, 5, 0.08, 0.2, 4, 1.5));
        Assert.Throws<ArgumentOutOfRangeException>(() =>
            new OrdnanceGuidance(GuidanceMode.Pn, 4, 80, 25, 75, 0, 0.08, 0.2, 4, 1.5));
        Assert.Throws<ArgumentOutOfRangeException>(() =>
            new OrdnanceGuidance(GuidanceMode.Pn, 4, 80, 25, 75, 5, 0, 0.2, 4, 1.5));
        Assert.Throws<ArgumentOutOfRangeException>(() =>
            new OrdnanceGuidance(GuidanceMode.Pn, 4, 80, 25, 75, 5, 0.08, 0, 4, 1.5));
        Assert.Throws<ArgumentOutOfRangeException>(() =>
            new OrdnanceGuidance(GuidanceMode.Pn, 4, 80, 25, 75, 5, 0.08, Math.PI / 2, 4, 1.5));
        Assert.Throws<ArgumentOutOfRangeException>(() =>
            new OrdnanceGuidance(GuidanceMode.Pn, 4, 80, 25, 75, 5, 0.08, 0.2, 0, 1.5));
        Assert.Throws<ArgumentOutOfRangeException>(() =>
            new OrdnanceGuidance(GuidanceMode.Pn, 4, 80, 25, 75, 5, 0.08, 0.2, 4, 0));

        Assert.Throws<ArgumentException>(() =>
            new OrdnanceDefinition(100, 1.5, 30, 0.08, 2, 1, Curve(), 0.2, default, Motor(), Guidance()));
        Assert.Throws<ArgumentException>(() =>
            new OrdnanceDefinition(100, 1.5, 30, 0.08, 2, 1, Curve(), 0.2, default, Motor(), null, Aero()));
        Assert.Throws<ArgumentException>(() =>
            new OrdnanceDefinition(100, 1.5, 30, 0.08, 2, 1, Curve(), 0.2, default, null, Guidance(), Aero()));

        OrdnanceDefinition guided = GuidedDefinition(Guidance());
        Assert.Throws<ArgumentOutOfRangeException>(() => OrdnanceDynamics.Prepare(guided,
            new OrdnanceState(default, default, Identity, default) { NextGuidanceTimeS = double.PositiveInfinity }));
        Assert.Throws<ArgumentOutOfRangeException>(() => OrdnanceDynamics.Prepare(guided,
            new OrdnanceState(default, default, Identity, default) { CommandedAccelerationMps2 = V(double.NaN, 0, 0) }));
        Assert.Throws<ArgumentOutOfRangeException>(() => OrdnanceDynamics.Prepare(guided,
            new OrdnanceState(default, default, Identity, default) { TvcPitchRad = 0.4 }));
        Assert.Throws<ArgumentOutOfRangeException>(() => OrdnanceDynamics.Prepare(guided,
            new OrdnanceState(default, default, Identity, default) { FinYawRad = 0.5 }));
        Assert.Throws<ArgumentOutOfRangeException>(() => OrdnanceDynamics.Prepare(guided,
            new OrdnanceState(default, default, Identity, default) { TvcPitchRad = double.NaN }));
        Assert.Throws<ArgumentOutOfRangeException>(() => OrdnanceDynamics.Prepare(guided,
            new OrdnanceState(default, default, Identity, default) { TvcYawRad = double.NaN }));
        Assert.Throws<ArgumentOutOfRangeException>(() => OrdnanceDynamics.Prepare(guided,
            new OrdnanceState(default, default, Identity, default) { FinPitchRad = double.NaN }));
        Assert.Throws<ArgumentOutOfRangeException>(() => OrdnanceDynamics.Prepare(guided,
            new OrdnanceState(default, default, Identity, default) { FinYawRad = double.NaN }));

        string valid = Fixture("OrdnanceFixtures/guided-ordnance.yaml").ReplaceLineEndings("\n");
        (string From, string To)[] cases =
        {
            ("mode: pn", "mode: bogus"),
            ("navigation_constant_lin: 4", "navigation_constant_lin: 0"),
            ("maximum_acceleration_mps2: 150", "maximum_acceleration_mps2: 0"),
            ("midcourse_rate_hz: 25", "midcourse_rate_hz: 10"),
            ("terminal_rate_hz: 75", "terminal_rate_hz: 200"),
            ("attitude_gain_per_s: 10", "attitude_gain_per_s: 0"),
            ("rate_time_constant_s: 0.04", "rate_time_constant_s: 0"),
            ("tvc:\n", "tvc:\n    extra: 1\n"),
            ("guidance:\n", "guidance:\n  extra: 1\n"),
            ("aerodynamics:\n", "aerodynamics:\n  extra: 1\n"),
            ("cn_alpha_per_rad: 15", "cn_alpha_per_rad: -1"),
            ("cn_max_lin: 8.0", "cn_max_lin: 0"),
            ("induced_drag_lin: 0.02", "induced_drag_lin: -0.1"),
            ("cn_delta_per_rad: 2.5", "cn_delta_per_rad: -1"),
            ("fin_control_limit_deg: 15", "fin_control_limit_deg: 90"),
            ("fin_lever_m: 1.5", "fin_lever_m: 0"),
            ("fin_slew_rate_rad_per_s: 4", "fin_slew_rate_rad_per_s: 0"),
            ("  mode: pn\n", ""),
            ("attitude_gain_per_s: 10", "attitude_gain_per_s: 10\n  rate_damping_s: 0.8")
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
        Assert.Throws<InvalidDataException>(() => Load([.. ConfigBaker.Bake(Fixture("OrdnanceFixtures/synthetic-ordnance.yaml")), 1]));
        byte[] badMode = (byte[])pack.Clone();
        badMode[^73] = 2;
        Assert.Throws<InvalidDataException>(() => Load(badMode));
        byte[] badAero = (byte[])pack.Clone();
        BinaryPrimitives.WriteDoubleLittleEndian(badAero.AsSpan(209), -1);
        Assert.Throws<InvalidDataException>(() => Load(badAero));
        byte[] badGuidance = (byte[])pack.Clone();
        BinaryPrimitives.WriteDoubleLittleEndian(badGuidance.AsSpan(266), 0);
        Assert.Throws<InvalidDataException>(() => Load(badGuidance));
        Assert.Throws<InvalidDataException>(() => Load(pack[..^129]));
    }

    [Fact]
    public void GuidedWorldSnapshotScratchTrackAndAllocationContracts()
    {
        (SimDefSet assets, string key) = GuidedAssets();
        var initial = new OrdnanceState(V(0, 0, 1000), V(200, 0, 0), Identity, default) { ElapsedS = 0 };
        var track = new OrdnanceTargetTrack(V(1500, 500, 1000), V(0, 100, 0), default, true);
        SimWorld first = SimWorld.CreateOrdnance(Dt, 7, 4, 4, assets, key, "air.simdef", initial, track);
        Assert.Equal(10u, SimWorld.CaptureSnapshot(in first).Header.SchemaVersion);
        Assert.Equal(track, first.TargetTrack);
        byte[] baseHash = Hash(first);
        first.SetOrdnanceTargetTrack(track with { Valid = false });
        Assert.NotEqual(baseHash, Hash(first));
        Assert.Throws<ArgumentOutOfRangeException>(() =>
            first.SetOrdnanceTargetTrack(track with { PositionM = V(double.NaN, 0, 0) }));
        first.SetOrdnanceTargetTrack(track);

        SimWorld unguided = SimWorld.CreateOrdnance(Dt, 7, 4, 4, assets, "unguided.simdef", "air.simdef", initial);
        Assert.Equal(8u, SimWorld.CaptureSnapshot(in unguided).Header.SchemaVersion);
        Assert.Throws<InvalidOperationException>(() => { _ = unguided.TargetTrack; });
        Assert.Throws<InvalidOperationException>(() => unguided.SetOrdnanceTargetTrack(track));

        SimWorld second = SimWorld.CreateOrdnance(Dt, 7, 4, 4, assets, key, "air.simdef", initial, track);
        SimWorld.AdvanceSteps(ref first, default, 60, Dt);
        SimWorld.AdvanceSteps(ref second, default, 60, Dt);
        Assert.Equal(Hash(first), Hash(second));
        OrdnanceState state = first.Ordnance;
        Assert.True(state.TvcInitialized && state.FinInitialized);
        Assert.True(Math.Abs(state.FinYawRad) > 0 || Math.Abs(state.FinPitchRad) > 0 ||
                    Math.Abs(state.TvcYawRad) > 0 || Math.Abs(state.TvcPitchRad) > 0);

        OrdnanceState savedState = state;
        OrdnanceTargetTrack savedTrack = first.TargetTrack;
        SimSnapshot snapshot = SimWorld.CaptureSnapshot(in first);
        Assert.Equal(10u, snapshot.Header.SchemaVersion);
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
    public void AtmosphereExposesPressureAndOrdnanceFloorsThrust()
    {
        var atmosphere = new AtmosphereService(0, []);
        AtmosphereSample sample = atmosphere.Sample(default, 0);
        Near(288.15, sample.TemperatureK, 1e-9);
        Near(101325, sample.PressurePa, 1e-6);
        Near(sample.PressurePa / (GasConstant * sample.TemperatureK), sample.DensityKgM3, 1e-12);

        var motor = new OrdnanceMotor(new[] { new OrdnanceMotorStage(0, 10, 30, 1000, 1200) });
        OrdnanceDefinition definition = Definition(motor, mass: 100, iAxial: 1.5, iTrans: 30);
        var state = new OrdnanceState(V(0, 0, 1000), default, Identity, default);
        TestAir dense = AirAtPressure(10 * SeaLevelPressure);
        Near(default, Evaluate(definition, dense, state, elapsed: 1).ForceBodyN);
        TestAir below = AirAtPressure(2 * SeaLevelPressure);
        Near(V(800, 0, 0), Evaluate(definition, below, state, elapsed: 1).ForceBodyN);
        TestAir vacuum = AirAtPressure(0);
        Near(V(1200, 0, 0), Evaluate(definition, vacuum, state, elapsed: 1).ForceBodyN);
    }

    private static OrdnanceDragCurve Curve() => new(new[]
    {
        new OrdnanceDragKnot(0, 0.3), new OrdnanceDragKnot(1, 0.4), new OrdnanceDragKnot(2, 0.5)
    });

    private static OrdnanceMotor Motor(double sea = 1000, double vacuum = 1000, double burn = 6,
        double propellant = 30) => new(new[] { new OrdnanceMotorStage(0, burn, propellant, sea, vacuum) });

    private static OrdnanceGuidance Guidance(GuidanceMode mode = GuidanceMode.Pn, double nav = 4,
        double maxAcceleration = 80, double midcourse = 25, double terminal = 75, double attitudeGain = 5,
        double rateTau = 0.08, double tvcMaxAngle = 10 * Math.PI / 180, double tvcSlew = 4,
        double tvcLever = 1.5) =>
        new(mode, nav, maxAcceleration, midcourse, terminal, attitudeGain, rateTau, tvcMaxAngle, tvcSlew, tvcLever);

    private static OrdnanceAerodynamics Aero(double cnAlpha = 12, double cnMax = 6, double induced = 0.12,
        double cnDelta = 2.5, double finLimit = 15 * Math.PI / 180, double finLever = 1.5, double finSlew = 4) =>
        new(cnAlpha, cnMax, induced, cnDelta, finLimit, finLever, finSlew);

    private static OrdnanceDefinition GuidedDefinition(OrdnanceGuidance? guidance = null,
        OrdnanceAerodynamics? aerodynamics = null, OrdnanceMotor? motor = null, double cxK = 1,
        double mass = 100, double iAxial = 1.5, double iTrans = 30, double area = 0.08, double length = 2,
        double dist = 0.2, Vec3d? wdk = null) =>
        new(mass, iAxial, iTrans, area, length, cxK, Curve(), dist, wdk ?? V(0.1, 2, 2),
            motor ?? Motor(), guidance ?? Guidance(), aerodynamics ?? Aero());

    private static OrdnanceDefinition Definition(OrdnanceMotor? motor = null, double mass = 100,
        double iAxial = 1.5, double iTrans = 12) =>
        new(mass, iAxial, iTrans, 0.02, 2, 1, Curve(), 0.5, default, motor);

    private static OrdnanceLoads Evaluate(OrdnanceDefinition definition, IAtmosphereService air,
        in OrdnanceState state, double timeS = 0, double elapsed = 0) =>
        OrdnanceDynamics.Evaluate(definition, air, state with { ElapsedS = elapsed }, timeS);

    private static (SimDefSet Assets, string Key) GuidedAssets()
    {
        var packs = new Dictionary<string, ReadOnlyMemory<byte>>
        {
            ["guided.simdef"] = ConfigBaker.Bake(Fixture("OrdnanceFixtures/guided-ordnance.yaml")),
            ["unguided.simdef"] = ConfigBaker.Bake(Fixture("OrdnanceFixtures/synthetic-ordnance.yaml")),
            ["air.simdef"] = ConfigBaker.Bake(Fixture("FlightFixtures/air.yaml"))
        };
        return (SimDef.Load(packs), "guided.simdef");
    }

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
        Vec3d? wind = null) => new(pressurePa / (GasConstant * temperature), temperature, sound, pressurePa,
        wind ?? default);

    private static Vec3d V(double x, double y, double z) => new(x, y, z);

    private static Vec3d Add(Vec3d a, Vec3d b) => new(a.X + b.X, a.Y + b.Y, a.Z + b.Z);

    private static Vec3d Scale(Vec3d a, double s) => new(a.X * s, a.Y * s, a.Z * s);

    private static Vec3d Cross(Vec3d a, Vec3d b) =>
        new(a.Y * b.Z - a.Z * b.Y, a.Z * b.X - a.X * b.Z, a.X * b.Y - a.Y * b.X);

    private static double Length(Vec3d a) => double.Hypot(double.Hypot(a.X, a.Y), a.Z);

    private static Vec3d SoftLimit(Vec3d value, double limit)
    {
        double magnitude = Length(value);
        return magnitude == 0 ? default : Scale(value, limit * Math.Tanh(magnitude / limit) / magnitude);
    }

    private static void Near(double expected, double actual, double tolerance = 1e-9) =>
        Assert.InRange(Math.Abs(actual - expected), 0, tolerance);

    private static void Near(Vec3d expected, Vec3d actual, double tolerance = 1e-9)
    {
        Near(expected.X, actual.X, tolerance);
        Near(expected.Y, actual.Y, tolerance);
        Near(expected.Z, actual.Z, tolerance);
    }

    private sealed class TestAir(double density, double temperature, double sound, double pressurePa, Vec3d wind)
        : IAtmosphereService
    {
        public AtmosphereSample Sample(Vec3d positionM, double timeS) => new()
        {
            DensityKgM3 = density,
            TemperatureK = temperature,
            PressurePa = pressurePa,
            SpeedOfSoundMps = sound,
            WindMps = wind
        };

        public double GeometricAltitudeM(Vec3d positionM) => positionM.Z;
    }
}
