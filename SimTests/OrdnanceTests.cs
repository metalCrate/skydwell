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
    private const double Dt = 1.0 / 120;
    private const double GasConstant = 287.05287;
    private const double SeaLevelPressure = 101325;
    private const double Gravity = 9.80665;
    private static readonly Quatd Identity = new(0, 0, 0, 1);

    [Fact]
    public void DragCurveInterpolatesClampsAndRejectsInvalidKnots()
    {
        OrdnanceDragCurve curve = Curve();
        Assert.Equal(0.3, curve.Evaluate(-1), 12);
        Assert.Equal(0.3, curve.Evaluate(0), 12);
        Assert.Equal(0.35, curve.Evaluate(0.5), 12);
        Assert.Equal(0.4, curve.Evaluate(1), 12);
        Assert.Equal(0.45, curve.Evaluate(1.5), 12);
        Assert.Equal(0.5, curve.Evaluate(2), 12);
        Assert.Equal(0.5, curve.Evaluate(3), 12);

        Assert.Throws<ArgumentException>(() => new OrdnanceDragCurve(Array.Empty<OrdnanceDragKnot>()));
        Assert.Throws<ArgumentException>(() =>
            new OrdnanceDragCurve(new[] { new OrdnanceDragKnot(0, 0.3) }));
        Assert.Throws<ArgumentException>(() => new OrdnanceDragCurve(new[]
        {
            new OrdnanceDragKnot(0, 0.3), new OrdnanceDragKnot(0, 0.4)
        }));
        Assert.Throws<ArgumentException>(() => new OrdnanceDragCurve(new[]
        {
            new OrdnanceDragKnot(1, 0.3), new OrdnanceDragKnot(0.5, 0.4)
        }));
        Assert.Throws<ArgumentException>(() => new OrdnanceDragCurve(new[]
        {
            new OrdnanceDragKnot(-1, 0.3), new OrdnanceDragKnot(1, 0.4)
        }));
        Assert.Throws<ArgumentException>(() => new OrdnanceDragCurve(new[]
        {
            new OrdnanceDragKnot(0, -0.1), new OrdnanceDragKnot(1, 0.4)
        }));
        Assert.Throws<ArgumentException>(() => new OrdnanceDragCurve(new[]
        {
            new OrdnanceDragKnot(0, double.NaN), new OrdnanceDragKnot(1, 0.4)
        }));
        var tooMany = new OrdnanceDragKnot[OrdnanceDragCurve.MaximumKnots + 1];
        for (int index = 0; index < tooMany.Length; index++)
        {
            tooMany[index] = new OrdnanceDragKnot(index, 0.3);
        }

        Assert.Throws<ArgumentException>(() => new OrdnanceDragCurve(tooMany));
    }

    [Fact]
    public void DragScalesWithCxKAndMachAgainstAirRelativeVelocity()
    {
        Vec3d wind = V(10, 0, 0);
        TestAir air = Air(density: 1.2, sound: 340, wind: wind);
        var state = StateAt(WorldVelocity(Identity, V(90, 0, 0), wind));
        OrdnanceLoads loads = Loads(Definition(cxK: 1.5, dist: 0), air, state);

        const double speed = 90;
        double expected = 0.5 * 1.2 * speed * speed * 0.02 * 1.5 * Curve().Evaluate(speed / 340);
        Near(V(-expected, 0, 0), loads.ForceBodyN);
        Near(default, loads.MomentBodyNm);

        OrdnanceLoads doubled = Loads(Definition(cxK: 3.0, dist: 0), air, state);
        Near(V(-2 * expected, 0, 0), doubled.ForceBodyN);

        // Body axes are FRD: world +Y is body +Y under the identity quaternion.
        OrdnanceLoads side = Loads(Definition(cxK: 1, dist: 0), Air(density: 1.2, sound: 340), StateAt(V(0, 100, 0)));
        double sideDrag = 0.5 * 1.2 * 100 * 100 * 0.02 * Curve().Evaluate(100.0 / 340);
        Near(V(0, -sideDrag, 0), side.ForceBodyN);
        Near(default, side.MomentBodyNm);

        Quatd attitude = FrameRotation.BodyToWorld(0.3, 0.4, 0.2);
        Vec3d bodyFlow = V(100, 20, -5);
        var rotatedState = new OrdnanceState(V(0, 0, 1000), WorldVelocity(attitude, bodyFlow, default), attitude,
            default);
        double rotatedSpeed = Length(bodyFlow);
        double rotatedDrag = 0.5 * 1.2 * rotatedSpeed * rotatedSpeed * 0.02 * Curve().Evaluate(rotatedSpeed / 340);
        OrdnanceLoads rotated = Loads(Definition(cxK: 1, dist: 0), Air(density: 1.2, sound: 340), rotatedState);
        Near(Scale(bodyFlow, -rotatedDrag / rotatedSpeed), rotated.ForceBodyN);
        Near(default, rotated.MomentBodyNm);

        OrdnanceLoads still = Loads(Definition(cxK: 1, dist: 0.5), air, StateAt(wind));
        Near(default, still.ForceBodyN);
        Near(default, still.MomentBodyNm);
    }

    [Fact]
    public void StabilityMomentActsThroughTheSignedAerodynamicCenter()
    {
        TestAir air = Air(density: 1.2, sound: 340);
        Vec3d bodyFlow = V(100, 0, 20);
        OrdnanceState state = StateAt(WorldVelocity(Identity, bodyFlow, default));
        OrdnanceLoads loads = Loads(Definition(cxK: 1, dist: 0.5), air, state);

        double speed = Length(bodyFlow);
        double drag = 0.5 * 1.2 * speed * speed * 0.02 * Curve().Evaluate(speed / 340);
        Vec3d dragForce = Scale(bodyFlow, -drag / speed);
        Vec3d expected = Cross(V(-0.5, 0, 0), dragForce);
        Near(expected, loads.MomentBodyNm);
        Assert.True(loads.MomentBodyNm.Y < 0);

        OrdnanceLoads reversed = Loads(Definition(cxK: 1, dist: -0.5), air, state);
        Near(V(-expected.X, -expected.Y, -expected.Z), reversed.MomentBodyNm);
        Assert.True(reversed.MomentBodyNm.Y > 0);

        OrdnanceLoads neutral = Loads(Definition(cxK: 1, dist: 0), air, state);
        Near(default, neutral.MomentBodyNm);

        Vec3d sideFlow = V(100, 10, 0);
        var side = new OrdnanceState(V(0, 0, 1000), WorldVelocity(Identity, sideFlow, default), Identity, default);
        OrdnanceLoads sideLoads = Loads(Definition(cxK: 1, dist: 0.5), air, side);
        Assert.True(sideLoads.MomentBodyNm.Z > 0);
        double sideSpeed = Length(sideFlow);
        double sideDrag = 0.5 * 1.2 * sideSpeed * sideSpeed * 0.02 * Curve().Evaluate(sideSpeed / 340);
        Near(Cross(V(-0.5, 0, 0), Scale(sideFlow, -sideDrag / sideSpeed)), sideLoads.MomentBodyNm);

        // With zero initial rates, one step sets the pitch rate from the restoring moment.
        OrdnanceState turned = Step(Definition(cxK: 1, dist: 0.5), air, state, 0, 0.01);
        Assert.True(turned.BodyRatesRadps.Y < 0);
        Near(0, turned.BodyRatesRadps.X, 1e-15);
        Near(0, turned.BodyRatesRadps.Z, 1e-15);
        Near(loads.MomentBodyNm.Y * 0.01 / 12, turned.BodyRatesRadps.Y, 1e-12);
    }

    [Fact]
    public void DampingIsIndependentPerAxisAndScalesWithFlowAndWdK()
    {
        const double density = 1.2;
        const double speed = 100;
        TestAir air = Air(density: density, sound: 340);
        OrdnanceState state = StateAt(WorldVelocity(Identity, V(speed, 0, 0), default), rates: V(0.5, 0.75, 1.25));
        OrdnanceLoads loads = Loads(Definition(cxK: 1, dist: 0, wdk: V(0.1, 0.2, 0.3)), air, state);
        double scale = 0.5 * density * speed * 0.02 * 2 * 2;
        Near(V(-scale * 0.1 * 0.5, -scale * 0.2 * 0.75, -scale * 0.3 * 1.25), loads.MomentBodyNm);
        Near(V(-0.5 * density * speed * speed * 0.02 * Curve().Evaluate(speed / 340), 0, 0), loads.ForceBodyN);

        OrdnanceLoads still = Loads(Definition(cxK: 1, dist: 0, wdk: V(0.1, 0.2, 0.3)), air,
            StateAt(default, rates: V(0.5, 0.75, 1.25)));
        Near(default, still.ForceBodyN);
        Near(default, still.MomentBodyNm);

        OrdnanceLoads axis = Loads(Definition(cxK: 1, dist: 0, wdk: V(0, 0, 1)), air, state);
        Near(V(0, 0, -scale * 1.25), axis.MomentBodyNm);
    }

    [Fact]
    public void SingleMotorBurnsPropellantAndScalesThrustWithAmbientPressure()
    {
        var motor = new OrdnanceMotor(new[] { new OrdnanceMotorStage(0, 2.0, 20, 1000, 1200) });
        OrdnanceDefinition definition = Definition(motor: motor, mass: 100, iAxial: 1.5, iTrans: 12);
        TestAir sea = AirAtPressure(SeaLevelPressure);
        TestAir half = AirAtPressure(0.5 * SeaLevelPressure);
        TestAir vacuum = AirAtPressure(0);
        TestAir dense = AirAtPressure(2 * SeaLevelPressure);

        OrdnanceLoads start = Loads(definition, sea, StateAt(default));
        Near(V(1000, 0, 0), start.ForceBodyN);
        Near(default, start.MomentBodyNm);
        Near(100, start.MassKg);
        Near(V(1.5, 12, 12), start.InertiaKgM2);

        OrdnanceLoads burning = Loads(definition, sea, StateAt(default, elapsed: 0.5));
        Near(V(1000, 0, 0), burning.ForceBodyN);
        Near(95, burning.MassKg);
        Near(V(1.425, 11.4, 11.4), burning.InertiaKgM2);

        OrdnanceLoads halfPressure = Loads(definition, half, StateAt(default, elapsed: 0.5));
        Near(V(1100, 0, 0), halfPressure.ForceBodyN);
        OrdnanceLoads vacuumPressure = Loads(definition, vacuum, StateAt(default, elapsed: 0.5));
        Near(V(1200, 0, 0), vacuumPressure.ForceBodyN);
        OrdnanceLoads densePressure = Loads(definition, dense, StateAt(default, elapsed: 0.5));
        Near(V(800, 0, 0), densePressure.ForceBodyN);
        OrdnanceLoads flooredPressure = Loads(definition, AirAtPressure(10 * SeaLevelPressure),
            StateAt(default, elapsed: 0.5));
        Near(default, flooredPressure.ForceBodyN);

        OrdnanceLoads burnout = Loads(definition, sea, StateAt(default, elapsed: 2.0));
        Near(default, burnout.ForceBodyN);
        Near(80, burnout.MassKg);
        Near(V(1.2, 9.6, 9.6), burnout.InertiaKgM2);
        OrdnanceLoads coast = Loads(definition, sea, StateAt(default, elapsed: 10));
        Near(default, coast.ForceBodyN);
        Near(80, coast.MassKg);
    }

    [Fact]
    public void MultiStageMotorFollowsDelaysGapsAndBurnout()
    {
        var motor = new OrdnanceMotor(new[]
        {
            new OrdnanceMotorStage(0, 1.0, 10, 1000, 1200),
            new OrdnanceMotorStage(0.5, 2.0, 30, 500, 700)
        });
        OrdnanceDefinition definition = Definition(motor: motor, mass: 100);
        TestAir sea = AirAtPressure(SeaLevelPressure);

        (double Mass, double Thrust) Sample(double elapsed)
        {
            OrdnanceLoads loads = Loads(definition, sea, StateAt(default, elapsed: elapsed));
            return (loads.MassKg, loads.ForceBodyN.X);
        }

        (double mass, double thrust) first = Sample(0.5);
        Near(95, first.mass);
        Near(1000, first.thrust);
        (double mass, double thrust) gap = Sample(1.25);
        Near(90, gap.mass);
        Near(0, gap.thrust);
        (double mass, double thrust) secondStart = Sample(1.5);
        Near(90, secondStart.mass);
        Near(500, secondStart.thrust);
        (double mass, double thrust) secondBurn = Sample(2.5);
        Near(75, secondBurn.mass);
        Near(500, secondBurn.thrust);
        (double mass, double thrust) done = Sample(3.5);
        Near(60, done.mass);
        Near(0, done.thrust);
        (double mass, double thrust) later = Sample(100);
        Near(60, later.mass);
        Near(0, later.thrust);

        OrdnanceLoads vacuum = Loads(definition, AirAtPressure(0), StateAt(default, elapsed: 2.5));
        Near(700, vacuum.ForceBodyN.X);
    }

    [Fact]
    public void StepIntegratesGravityFreeFallRatesAndAttitude()
    {
        TestAir air = Air();
        OrdnanceDefinition passive = Definition(cxK: 0, dist: 0, wdk: default, iAxial: 1, iTrans: 12);
        OrdnanceState falling = StateAt(V(10, 0, 0), elapsed: 3);
        OrdnanceState fallen = Step(passive, air, falling, 0, 0.25);
        Near(V(10, 0, -Gravity * 0.25), fallen.VelocityMps);
        Near(V(2.5, 0, 1000 - Gravity * 0.25 * 0.25), fallen.PositionM);
        Near(default, fallen.BodyRatesRadps);
        Assert.Equal(Identity, fallen.BodyToWorld);
        Near(3.25, fallen.ElapsedS);

        // No torque with zero flow, so the gyroscopic term alone changes pitch and yaw rates.
        OrdnanceState spinning = StateAt(default, rates: V(2, 1, 0));
        OrdnanceState gyro = Step(passive, air, spinning, 0, 0.25);
        Near(V(2, 1, -22 * 0.25 / 12), gyro.BodyRatesRadps, 1e-12);

        OrdnanceState rolling = StateAt(default, rates: V(2, 0, 0));
        OrdnanceState roll = Step(passive, air, rolling, 0, 0.01);
        Near(Math.Sin(0.01), roll.BodyToWorld.X, 1e-12);
        Near(0, roll.BodyToWorld.Y, 1e-12);
        Near(0, roll.BodyToWorld.Z, 1e-12);
        Near(Math.Cos(0.01), roll.BodyToWorld.W, 1e-12);
        Near(V(2, 0, 0), roll.BodyRatesRadps, 1e-12);

        var motor = new OrdnanceMotor(new[] { new OrdnanceMotorStage(0, 2, 20, 1000, 1200) });
        OrdnanceDefinition powered = Definition(motor: motor, mass: 100, cxK: 0, dist: 0, wdk: default);
        OrdnanceState launched = Step(powered, AirAtPressure(SeaLevelPressure), StateAt(default), 0, 0.5);
        Near(V(10 * 0.5, 0, -Gravity * 0.5), launched.VelocityMps, 1e-9);
        Near(V(5 * 0.5, 0, 1000 - Gravity * 0.5 * 0.5), launched.PositionM, 1e-9);
        Assert.Equal(Identity, launched.BodyToWorld);
        Near(default, launched.BodyRatesRadps);
        Near(0.5, launched.ElapsedS);

        // Finite inputs whose rate overflow would previously fail in Normalize with the wrong exception type.
        var overflowSetup = new OrdnanceSetup(passive, air, "o.simdef", "a.simdef");
        var hugeRates = new OrdnanceState(V(0, 0, 1000), default, Identity, V(double.MaxValue, 0, 0));
        Assert.Throws<InvalidOperationException>(() => OrdnanceDynamics.Step(overflowSetup, hugeRates, 0, 4.0));
        var zeroAttitude = new OrdnanceState(V(0, 0, 1000), default, new Quatd(0, 0, 0, 0), default);
        Assert.Throws<InvalidOperationException>(() => OrdnanceDynamics.Step(overflowSetup, zeroAttitude, 0, 0.01));
    }

    [Fact]
    public void InvalidDefinitionsAndStatesAreRejected()
    {
        Assert.Throws<ArgumentNullException>(() =>
            new OrdnanceDefinition(100, 1, 1, 0.02, 2, 1, null!, 0.5, default, null));
        Assert.Throws<ArgumentOutOfRangeException>(() =>
            new OrdnanceDefinition(0, 1, 1, 0.02, 2, 1, Curve(), 0.5, default, null));
        Assert.Throws<ArgumentOutOfRangeException>(() =>
            new OrdnanceDefinition(100, 0, 1, 0.02, 2, 1, Curve(), 0.5, default, null));
        Assert.Throws<ArgumentOutOfRangeException>(() =>
            new OrdnanceDefinition(100, 1, -1, 0.02, 2, 1, Curve(), 0.5, default, null));
        Assert.Throws<ArgumentOutOfRangeException>(() =>
            new OrdnanceDefinition(100, 1, 1, 0, 2, 1, Curve(), 0.5, default, null));
        Assert.Throws<ArgumentOutOfRangeException>(() =>
            new OrdnanceDefinition(100, 1, 1, 0.02, 0, 1, Curve(), 0.5, default, null));
        Assert.Throws<ArgumentOutOfRangeException>(() =>
            new OrdnanceDefinition(100, 1, 1, 0.02, 2, -1, Curve(), 0.5, default, null));
        Assert.Throws<ArgumentOutOfRangeException>(() =>
            new OrdnanceDefinition(100, 1, 1, 0.02, 2, 1, Curve(), double.NaN, default, null));
        Assert.Throws<ArgumentOutOfRangeException>(() =>
            new OrdnanceDefinition(100, 1, 1, 0.02, 2, 1, Curve(), 0.5, V(-0.1, 0, 0), null));
        Assert.Throws<ArgumentOutOfRangeException>(() =>
            new OrdnanceDefinition(100, 1, 1, 0.02, 2, 1, Curve(), 0.5, V(0, double.NaN, 0), null));

        Assert.Throws<ArgumentException>(() => new OrdnanceMotor(Array.Empty<OrdnanceMotorStage>()));
        Assert.Throws<ArgumentException>(() =>
            new OrdnanceMotor(new[] { new OrdnanceMotorStage(-1, 1, 1, 1, 2) }));
        Assert.Throws<ArgumentException>(() =>
            new OrdnanceMotor(new[] { new OrdnanceMotorStage(0, 0, 1, 1, 2) }));
        Assert.Throws<ArgumentException>(() =>
            new OrdnanceMotor(new[] { new OrdnanceMotorStage(0, 1, 0, 1, 2) }));
        Assert.Throws<ArgumentException>(() =>
            new OrdnanceMotor(new[] { new OrdnanceMotorStage(0, 1, 1, -1, 2) }));
        Assert.Throws<ArgumentException>(() =>
            new OrdnanceMotor(new[] { new OrdnanceMotorStage(0, 1, 1, 2, 1) }));
        Assert.Throws<ArgumentException>(() =>
            new OrdnanceMotor(new[] { new OrdnanceMotorStage(0, 1, 1, 0, 0) }));
        Assert.Throws<ArgumentException>(() =>
            new OrdnanceMotor(new[] { new OrdnanceMotorStage(double.NaN, 1, 1, 1, 2) }));
        var tooMany = new OrdnanceMotorStage[OrdnanceMotor.MaximumStages + 1];
        for (int index = 0; index < tooMany.Length; index++)
        {
            tooMany[index] = new OrdnanceMotorStage(0, 1, 1, 1, 2);
        }

        Assert.Throws<ArgumentException>(() => new OrdnanceMotor(tooMany));
        Assert.Throws<ArgumentException>(() =>
            new OrdnanceDefinition(100, 1, 1, 0.02, 2, 1, Curve(), 0.5, default,
                new OrdnanceMotor(new[] { new OrdnanceMotorStage(0, 1, 100, 1, 2) })));

        Assert.Throws<ArgumentOutOfRangeException>(() => OrdnanceDynamics.Prepare(
            new OrdnanceState(V(double.NaN, 0, 0), default, Identity, default)));
        Assert.Throws<ArgumentOutOfRangeException>(() => OrdnanceDynamics.Prepare(
            new OrdnanceState(default, default, new Quatd(0, 0, 0, 0), default)));
        Assert.Throws<ArgumentOutOfRangeException>(() => OrdnanceDynamics.Prepare(
            new OrdnanceState(default, default, Identity, default) { ElapsedS = -1 }));

        var setup = new OrdnanceSetup(Definition(cxK: 0, dist: 0), Air(), "o.simdef", "a.simdef");
        var badVelocity = new OrdnanceState(V(0, 0, 1000), V(double.NaN, 0, 0), Identity, default);
        Assert.Throws<InvalidOperationException>(() => OrdnanceDynamics.Step(setup, badVelocity, 0, 0.01));
        var badPosition = new OrdnanceState(V(double.NaN, 0, 0), default, Identity, default);
        Assert.Throws<InvalidOperationException>(() => OrdnanceDynamics.Step(setup, badPosition, 0, 0.01));
    }

    [Fact]
    public void BakedOrdnanceRoundTripsAndMatchesFixture()
    {
        string yaml = Fixture("OrdnanceFixtures/synthetic-ordnance.yaml");
        byte[] pack = ConfigBaker.Bake(yaml);
        Assert.Equal(pack, ConfigBaker.Bake(yaml));
        Assert.Equal((ushort)SimDefRole.Ordnance, BinaryPrimitives.ReadUInt16LittleEndian(pack.AsSpan(12)));
        Assert.Equal((ushort)1, BinaryPrimitives.ReadUInt16LittleEndian(pack.AsSpan(24)));
        Assert.Equal(249, pack.Length);

        OrdnanceDefinition definition = Load(pack);
        Near(100, definition.MassKg);
        Near(1.5, definition.InertiaAxialKgM2);
        Near(12, definition.InertiaTransverseKgM2);
        Near(0.02, definition.ReferenceAreaM2);
        Near(2.0, definition.ReferenceLengthM);
        Near(1.0, definition.CxKLin);
        Near(0.5, definition.DistFromCmToStabM);
        Near(V(0.1, 0.2, 0.3), definition.WdkLin);
        Assert.Equal(3, definition.DragCurve.Knots.Length);
        Assert.Equal(0.4, definition.DragCurve.Evaluate(1), 12);
        Assert.NotNull(definition.Motor);
        Assert.Equal(2, definition.Motor!.Stages.Length);
        Near(30, definition.Motor.TotalPropellantKg);
        Near(0, definition.Motor.Stages[0].DelayS);
        Near(1.0, definition.Motor.Stages[0].BurnTimeS);
        Near(20, definition.Motor.Stages[0].PropellantKg);
        Near(1000, definition.Motor.Stages[0].ThrustSeaLevelN);
        Near(1200, definition.Motor.Stages[0].ThrustVacuumN);
        Near(0.5, definition.Motor.Stages[1].DelayS);
        Near(0.5, definition.Motor.Stages[1].BurnTimeS);
        Near(10, definition.Motor.Stages[1].PropellantKg);
        Near(500, definition.Motor.Stages[1].ThrustSeaLevelN);
        Near(700, definition.Motor.Stages[1].ThrustVacuumN);

        var set = SimDef.Load(new Dictionary<string, ReadOnlyMemory<byte>>
        {
            ["ordnance.simdef"] = pack,
            ["air.simdef"] = ConfigBaker.Bake(Fixture("FlightFixtures/air.yaml"))
        });
        Assert.Single(set.Ordnances);
        Assert.Equal(definition.MassKg, set.Ordnances["ordnance.simdef"].MassKg);
    }

    [Fact]
    public void TheDocumentedSchemaExampleBakesAndLoads()
    {
        string document = Fixture("ORDNANCE_SCHEMA.md").ReplaceLineEndings("\n");
        int start = document.IndexOf("```yaml\n", StringComparison.Ordinal) + "```yaml\n".Length;
        int end = document.IndexOf("\n```", start, StringComparison.Ordinal);
        OrdnanceDefinition definition = Load(ConfigBaker.Bake(document[start..end]));
        Assert.NotNull(definition.Motor);
        Assert.Equal(2, definition.Motor!.Stages.Length);
        Near(0.5, definition.DistFromCmToStabM);
    }

    [Fact]
    public void BakerRejectsInvalidOrdnanceYaml()
    {
        string valid = Fixture("OrdnanceFixtures/synthetic-ordnance.yaml").ReplaceLineEndings("\n");
        (string From, string To)[] cases =
        {
            ("mass_kg: 100", "mass_kg: 0"),
            ("mass_kg: 100", "mass_kg: 100\nextra: 1"),
            ("inertia: { axial_kg_m2: 1.5, transverse_kg_m2: 12 }",
                "inertia: { axial_kg_m2: 0, transverse_kg_m2: 12 }"),
            ("reference_area_m2: 0.02", "reference_area_m2: 0"),
            ("reference_length_m: 2.0", "reference_length_m: 2.0\nreference_length_nm: 2"),
            ("cx_k_lin: 1.0", "cx_k_lin: -1"),
            ("cx_k_lin: 1.0", "cx_k_lin: .nan"),
            ("drag_curve:\n  - { mach: 0, cd_lin: 0.3 }\n  - { mach: 1, cd_lin: 0.4 }\n  - { mach: 2, cd_lin: 0.5 }",
                "drag_curve:\n  - { mach: 0, cd_lin: 0.3 }"),
            ("  - { mach: 1, cd_lin: 0.4 }", "  - { mach: 0, cd_lin: 0.4 }"),
            ("  - { mach: 1, cd_lin: 0.4 }", "  - { mach: -1, cd_lin: 0.4 }"),
            ("cd_lin: 0.4", "cd_lin: -0.1"),
            ("dist_from_cm_to_stab_m: 0.5", "dist_from_cm_to_stab_m: .nan"),
            ("wdk: { x_lin: 0.1, y_lin: 0.2, z_lin: 0.3 }", "wdk: { x_lin: -0.1, y_lin: 0.2, z_lin: 0.3 }"),
            ("wdk: { x_lin: 0.1, y_lin: 0.2, z_lin: 0.3 }", "wdk: { x_lin: 0.1, y_lin: 0.2 }"),
            ("  schema_version: 1\n", ""),
            ("status: draft", "status: calibrated"),
            ("status: draft", "status: bogus"),
            ("  schema_version: 1\n", "  schema_version: 1\n  extra: 1\n"),
            ("motor:\n  stages:", "motor:\n  extra: 1\n  stages:"),
            ("    - { delay_s: 0,", "    - { delay_s: 0, bogus: 1,"),
            ("delay_s: 0, burn_time_s: 1.0", "delay_s: 0, delay_ms: 0, burn_time_s: 1.0"),
            ("delay_s: 0,", "delay_s: -1,"),
            ("burn_time_s: 1.0", "burn_time_s: 0"),
            ("propellant_kg: 20", "propellant_kg: 0"),
            ("propellant_kg: 20", "propellant_kg: 95"),
            ("thrust_sea_level_n: 1000", "thrust_sea_level_n: -1"),
            ("thrust_vacuum_n: 1200", "thrust_vacuum_n: 900"),
            ("thrust_vacuum_n: 1200", "thrust_vacuum_n: 0"),
            ("motor:\n  stages:\n    - { delay_s: 0, burn_time_s: 1.0, propellant_kg: 20, thrust_sea_level_n: 1000, thrust_vacuum_n: 1200 }\n    - { delay_s: 0.5, burn_time_s: 0.5, propellant_kg: 10, thrust_sea_level_n: 500, thrust_vacuum_n: 700 }",
                "motor:\n  stages: []")
        };

        foreach ((string from, string to) in cases)
        {
            Assert.Contains(from, valid, StringComparison.Ordinal);
            string changed = valid.Replace(from, to, StringComparison.Ordinal);
            Assert.NotEqual(valid, changed);
            Assert.Throws<InvalidDataException>(() => ConfigBaker.Bake(changed));
        }

        // Negative stability distance is valid and denotes a destabilizing aerodynamic center.
        string negative = valid.Replace("dist_from_cm_to_stab_m: 0.5", "dist_from_cm_to_stab_m: -0.5",
            StringComparison.Ordinal);
        Assert.Equal(-0.5, Load(ConfigBaker.Bake(negative)).DistFromCmToStabM, 12);
    }

    [Fact]
    public void LoaderRejectsCorruptedOrdnancePacks()
    {
        byte[] pack = ConfigBaker.Bake(Fixture("OrdnanceFixtures/synthetic-ordnance.yaml"));
        Assert.Throws<InvalidDataException>(() => Load(pack[..^1]));
        Assert.Throws<InvalidDataException>(() => Load([.. pack, 0]));

        void Corrupt(Action<byte[]> edit)
        {
            byte[] copy = (byte[])pack.Clone();
            edit(copy);
            Assert.Throws<InvalidDataException>(() => Load(copy));
        }

        Corrupt(bytes => bytes[0] = 0);
        Corrupt(bytes => BinaryPrimitives.WriteUInt16LittleEndian(bytes.AsSpan(12), 99));
        Corrupt(bytes => BinaryPrimitives.WriteUInt16LittleEndian(bytes.AsSpan(12), ushort.MaxValue));
        Corrupt(bytes => BinaryPrimitives.WriteUInt16LittleEndian(bytes.AsSpan(24), 2));
        Corrupt(bytes => BinaryPrimitives.WriteUInt16LittleEndian(bytes.AsSpan(22), 0));
        Corrupt(bytes => BinaryPrimitives.WriteUInt16LittleEndian(bytes.AsSpan(22), 2));
        Corrupt(bytes => BinaryPrimitives.WriteUInt32LittleEndian(bytes.AsSpan(16), uint.MaxValue));
        Corrupt(bytes => BinaryPrimitives.WriteDoubleLittleEndian(bytes.AsSpan(32), -1));
        Corrupt(bytes => BinaryPrimitives.WriteDoubleLittleEndian(bytes.AsSpan(32), double.NaN));
        Corrupt(bytes => BinaryPrimitives.WriteDoubleLittleEndian(bytes.AsSpan(40), 0));
        Corrupt(bytes => BinaryPrimitives.WriteDoubleLittleEndian(bytes.AsSpan(64), double.NaN));
        Corrupt(bytes => BinaryPrimitives.WriteUInt32LittleEndian(bytes.AsSpan(112), 1));
        Corrupt(bytes => BinaryPrimitives.WriteUInt32LittleEndian(bytes.AsSpan(112), OrdnanceDragCurve.MaximumKnots + 1));
        Corrupt(bytes => bytes[164] = 2);
        Corrupt(bytes => bytes[164] = 0);
        Corrupt(bytes => BinaryPrimitives.WriteUInt32LittleEndian(bytes.AsSpan(165), 0));
        Corrupt(bytes => BinaryPrimitives.WriteUInt32LittleEndian(bytes.AsSpan(165), OrdnanceMotor.MaximumStages + 1));
        Corrupt(bytes => BinaryPrimitives.WriteDoubleLittleEndian(bytes.AsSpan(201), 0));
    }

    [Fact]
    public void WorldReplaySatisfiesSnapshotScratchAndConfigContracts()
    {
        (SimDefSet assets, string key) = OrdnanceAssets();
        var initial = new OrdnanceState(V(0, 0, 1000), V(0, 150, 20), Identity, V(0.2, 0.3, 0.4)) { ElapsedS = 0 };
        SimWorld first = Create(assets, key, initial);
        Assert.Equal(8u, SimWorld.CaptureSnapshot(in first).Header.SchemaVersion);
        Assert.Equal(initial.PositionM, first.Position);
        var moved = new Vec3d(1, 2, 3);
        first.Position = moved;
        Assert.Equal(moved, first.Ordnance.PositionM);
        Assert.Throws<InvalidOperationException>(() => { _ = first.AirframeState; });
        first.Position = initial.PositionM;

        SimWorld second = Create(assets, key, initial);
        SimWorld.AdvanceSteps(ref first, default, 120, Dt);
        SimWorld.AdvanceSteps(ref second, default, 120, Dt);
        Assert.Equal(120UL, first.Tick);
        Assert.Equal(Hash(first), Hash(second));
        Near(1.0, first.Ordnance.ElapsedS, 1e-12);
        Assert.True(Math.Abs(first.Ordnance.BodyRatesRadps.X - initial.BodyRatesRadps.X) > 0);
        Assert.NotEqual(initial.VelocityMps, first.Ordnance.VelocityMps);

        SimSnapshot snapshot = SimWorld.CaptureSnapshot(in first);
        Assert.Equal(8u, snapshot.Header.SchemaVersion);
        Assert.Equal(120UL, snapshot.Header.Tick);
        SimWorld.AdvanceSteps(ref first, default, 60, Dt);
        byte[] later = Hash(first);
        SimWorld restored = Create(assets, key, initial);
        Assert.True(SimWorld.TryRestoreSnapshot(in snapshot, ref restored));
        SimWorld.AdvanceSteps(ref restored, default, 60, Dt);
        Assert.Equal(later, Hash(restored));

        SimWorld scratch = Create(assets, key, initial);
        SimWorld.CloneForScratch(in first, ref scratch);
        Assert.Equal(later, Hash(scratch));
        SimWorld.AdvanceSteps(ref scratch, default, 1, Dt);
        Assert.Equal(later, Hash(first));

        (SimDefSet otherAssets, string otherKey) = OrdnanceAssets("ordnance-other.simdef");
        SimWorld incompatible = Create(otherAssets, otherKey, initial);
        byte[] before = Hash(incompatible);
        Assert.False(SimWorld.TryRestoreSnapshot(in snapshot, ref incompatible));
        Assert.Equal(before, Hash(incompatible));
        Assert.Throws<ArgumentException>(() => SimWorld.CloneForScratch(in first, ref incompatible));

        Assert.Throws<ArgumentException>(() => SimWorld.CreateOrdnance(Dt, 1, 2, 2, assets, "missing.simdef",
            "air.simdef", initial));
        Assert.Throws<ArgumentException>(() => SimWorld.CreateOrdnance(Dt, 1, 2, 2, assets, key,
            "missing.simdef", initial));
    }

    [Fact]
    public void WarmedOrdnanceTickAllocatesNothingAcrossBurnAndCoast()
    {
        (SimDefSet assets, string key) = OrdnanceAssets();
        var initial = new OrdnanceState(V(0, 0, 1000), V(0, 120, 10), Identity, V(0.1, 0.2, 0.3)) { ElapsedS = 0 };
        SimWorld world = Create(assets, key, initial);
        PlayerInput input = default;
        SimWorld.AdvanceSteps(ref world, in input, 30, Dt);
        long max = 0;
        int gen0 = GC.CollectionCount(0);
        for (int step = 0; step < 1_000; step++)
        {
            long before = GC.GetAllocatedBytesForCurrentThread();
            SimWorld.AdvanceSteps(ref world, in input, 1, Dt);
            long allocated = GC.GetAllocatedBytesForCurrentThread() - before;
            max = Math.Max(max, allocated);
        }

        int collected = GC.CollectionCount(0) - gen0;
        Assert.Equal(0, max);
        Assert.Equal(0, collected);
        Assert.True(world.Ordnance.ElapsedS > 2.5);
        Assert.True(world.Ordnance.PositionM.Z != 1000);
    }

#if SIM_INVARIANTS
    [Fact]
    public void InvariantBuildRejectsNonfiniteOrdnanceState()
    {
        var setup = new OrdnanceSetup(Definition(cxK: 0, dist: 0), Air(), "o.simdef", "a.simdef");
        OrdnanceState finite = OrdnanceDynamics.Step(setup, StateAt(default), 0, 0.01);
        Assert.True(double.IsFinite(finite.ElapsedS));
        var bad = new OrdnanceState(V(double.NaN, 0, 0), default, Identity, default);
        Assert.Throws<ArgumentOutOfRangeException>(() => OrdnanceDynamics.Prepare(bad));
        var badStep = new OrdnanceState(V(0, 0, 1000), V(double.NaN, 0, 0), Identity, default);
        Assert.Throws<InvalidOperationException>(() => OrdnanceDynamics.Step(setup, badStep, 0, 0.01));
    }
#endif

    private static OrdnanceDragCurve Curve() => new(new[]
    {
        new OrdnanceDragKnot(0, 0.3), new OrdnanceDragKnot(1, 0.4), new OrdnanceDragKnot(2, 0.5)
    });

    private static OrdnanceDefinition Definition(OrdnanceMotor? motor = null, double mass = 100, double iAxial = 1.5,
        double iTrans = 12, double area = 0.02, double length = 2, double cxK = 1, double dist = 0.5,
        Vec3d? wdk = null) =>
        new(mass, iAxial, iTrans, area, length, cxK, Curve(), dist, wdk ?? default, motor);

    private static OrdnanceLoads Loads(OrdnanceDefinition definition, IAtmosphereService air, in OrdnanceState state,
        double timeS = 0) => OrdnanceDynamics.Evaluate(definition, air, state, timeS);

    private static OrdnanceState Step(OrdnanceDefinition definition, IAtmosphereService air, in OrdnanceState state,
        double timeS, double dt) =>
        OrdnanceDynamics.Step(new OrdnanceSetup(definition, air, "o.simdef", "a.simdef"), state, timeS, dt);

    private static OrdnanceState StateAt(Vec3d worldVelocity, Vec3d? position = null, Vec3d? rates = null,
        double elapsed = 0) =>
        new(position ?? new Vec3d(0, 0, 1000), worldVelocity, Identity, rates ?? default) { ElapsedS = elapsed };

    private static Vec3d WorldVelocity(Quatd attitude, Vec3d bodyFlow, Vec3d wind) =>
        Add(FrameRotation.Rotate(attitude, bodyFlow), wind);

    private static TestAir Air(double density = 1.2, double temperature = 288.15, double sound = 340,
        Vec3d? wind = null) => new(density, temperature, sound, density * GasConstant * temperature, wind ?? default);

    private static TestAir AirAtPressure(double pressurePa, double temperature = 288.15, double sound = 340,
        Vec3d? wind = null) => new(pressurePa / (GasConstant * temperature), temperature, sound, pressurePa,
        wind ?? default);

    private static (SimDefSet Assets, string Key) OrdnanceAssets(string key = "ordnance.simdef")
    {
        var packs = new Dictionary<string, ReadOnlyMemory<byte>>
        {
            [key] = ConfigBaker.Bake(Fixture("OrdnanceFixtures/synthetic-ordnance.yaml")),
            ["air.simdef"] = ConfigBaker.Bake(Fixture("FlightFixtures/air.yaml"))
        };
        return (SimDef.Load(packs), key);
    }

    private static SimWorld Create(SimDefSet assets, string key, in OrdnanceState initial) =>
        SimWorld.CreateOrdnance(Dt, 7, 4, 4, assets, key, "air.simdef", initial);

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

    private static Vec3d V(double x, double y, double z) => new(x, y, z);

    private static Vec3d Add(Vec3d a, Vec3d b) => new(a.X + b.X, a.Y + b.Y, a.Z + b.Z);

    private static Vec3d Scale(Vec3d a, double s) => new(a.X * s, a.Y * s, a.Z * s);

    private static Vec3d Cross(Vec3d a, Vec3d b) =>
        new(a.Y * b.Z - a.Z * b.Y, a.Z * b.X - a.X * b.Z, a.X * b.Y - a.Y * b.X);

    private static double Length(Vec3d a) => double.Hypot(double.Hypot(a.X, a.Y), a.Z);

    private static void Near(double expected, double actual, double tolerance = 1e-9) =>
        Assert.InRange(Math.Abs(actual - expected), 0, tolerance);

    private static void Near(Vec3d expected, Vec3d actual, double tolerance = 1e-9)
    {
        Near(expected.X, actual.X, tolerance);
        Near(expected.Y, actual.Y, tolerance);
        Near(expected.Z, actual.Z, tolerance);
    }

    private sealed class TestAir(double density, double temperature, double sound, double pressurePa, Vec3d wind) : IAtmosphereService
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
