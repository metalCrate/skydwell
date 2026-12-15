using System;
using SimCore.Contracts;

namespace SimCore;

internal sealed record OrdnanceSetup(OrdnanceDefinition Definition, IAtmosphereService Atmosphere,
    string OrdnancePath, string AtmospherePath);

internal readonly record struct OrdnanceLoads(Vec3d ForceBodyN, Vec3d MomentBodyNm, double MassKg,
    Vec3d InertiaKgM2);

internal static class OrdnanceDynamics
{
    private const double GravityMps2 = 9.80665;
    private const double GasConstant = 287.05287;
    private const double SeaLevelPressurePa = 101325;

    internal static OrdnanceState Prepare(in OrdnanceState state)
    {
        if (!IsFinite(state) || state.ElapsedS < 0)
        {
            throw new ArgumentOutOfRangeException(nameof(state));
        }

        return state with { BodyToWorld = Normalize(state.BodyToWorld) };
    }

    internal static OrdnanceLoads Evaluate(OrdnanceDefinition definition, IAtmosphereService atmosphere,
        in OrdnanceState state, double timeS)
    {
        AtmosphereSample air = atmosphere.Sample(state.PositionM, timeS);
        double burned = 0;
        double thrust = 0;
        if (definition.Motor is { } motor)
        {
            burned = Burn(motor, state.ElapsedS, air, out thrust);
        }

        double mass = definition.MassKg - burned;
        double fraction = mass / definition.MassKg;
        Vec3d inertia = new(definition.InertiaAxialKgM2 * fraction,
            definition.InertiaTransverseKgM2 * fraction, definition.InertiaTransverseKgM2 * fraction);
        var force = new Vec3d(thrust, 0, 0);
        Vec3d moment = default;
        Vec3d flow = FrameRotation.Rotate(FrameRotation.Inverse(state.BodyToWorld),
            Subtract(state.VelocityMps, air.WindMps));
        double speed = Length(flow);
        if (speed > 0)
        {
            double mach = speed / air.SpeedOfSoundMps;
            double pressure = 0.5 * air.DensityKgM3 * speed * speed;
            double drag = pressure * definition.ReferenceAreaM2 * definition.CxKLin *
                definition.DragCurve.Evaluate(mach);
            Vec3d dragForce = Scale(flow, -drag / speed);
            var arm = new Vec3d(-definition.DistFromCmToStabM, 0, 0);
            double dampingScale = 0.5 * air.DensityKgM3 * speed * definition.ReferenceAreaM2 *
                definition.ReferenceLengthM * definition.ReferenceLengthM;
            Vec3d damping = new(definition.WdkLin.X * state.BodyRatesRadps.X,
                definition.WdkLin.Y * state.BodyRatesRadps.Y,
                definition.WdkLin.Z * state.BodyRatesRadps.Z);
            moment = Subtract(Cross(arm, dragForce), Scale(damping, dampingScale));
            force = Add(force, dragForce);
        }

        return new OrdnanceLoads(force, moment, mass, inertia);
    }

    internal static OrdnanceState Step(OrdnanceSetup setup, in OrdnanceState state, double timeS, double dt)
    {
        if (!IsFinite(state) || !NonzeroQuaternion(state.BodyToWorld))
        {
            throw new InvalidOperationException("The ordnance tick requires a finite state.");
        }

        OrdnanceLoads loads = Evaluate(setup.Definition, setup.Atmosphere, state, timeS);
        Vec3d acceleration = Add(Scale(FrameRotation.Rotate(state.BodyToWorld, loads.ForceBodyN), 1 / loads.MassKg),
            new Vec3d(0, 0, -GravityMps2));
        Vec3d velocity = Add(state.VelocityMps, Scale(acceleration, dt));
        Vec3d rates = AdvanceRates(loads.InertiaKgM2, state.BodyRatesRadps, loads.MomentBodyNm, dt);
        double rate = Length(rates);
        if (!double.IsFinite(rate))
        {
            throw new InvalidOperationException("The ordnance tick produced a nonfinite state.");
        }

        double halfAngle = 0;
        Quatd attitude = state.BodyToWorld;
        if (rate > 0)
        {
            halfAngle = rate * (dt * 0.5);
            if (!double.IsFinite(halfAngle))
            {
                throw new InvalidOperationException("The ordnance tick produced a nonfinite state.");
            }

            (double sine, double cosine) = Math.SinCos(halfAngle);
            var delta = new Quatd(sine * (rates.X / rate), sine * (rates.Y / rate), sine * (rates.Z / rate), cosine);
            Quatd combined = FrameRotation.Multiply(attitude, delta);
            if (!FiniteQuaternion(combined) || !NonzeroQuaternion(combined))
            {
                throw new InvalidOperationException("The ordnance tick produced a nonfinite state.");
            }

            attitude = Normalize(combined);
        }

        var next = new OrdnanceState(Add(state.PositionM, Scale(velocity, dt)), velocity, attitude, rates)
        {
            ElapsedS = state.ElapsedS + dt,
        };
        if (!IsFinite(next))
        {
            throw new InvalidOperationException("The ordnance tick produced a nonfinite state.");
        }

        return next;
    }

    // Burns the active stage by elapsed time. Mass flow is constant within each stage and stages run in order.
    private static double Burn(OrdnanceMotor motor, double elapsedS, in AtmosphereSample air, out double thrustN)
    {
        thrustN = 0;
        ReadOnlySpan<OrdnanceMotorStage> stages = motor.Stages;
        double burned = 0;
        double end = 0;
        for (int index = 0; index < stages.Length; index++)
        {
            OrdnanceMotorStage stage = stages[index];
            double start = end + stage.DelayS;
            double stop = start + stage.BurnTimeS;
            if (elapsedS >= stop)
            {
                burned += stage.PropellantKg;
                end = stop;
                continue;
            }

            if (elapsedS >= start)
            {
                double progress = (elapsedS - start) / stage.BurnTimeS;
                burned += stage.PropellantKg * progress;
                double pressurePa = air.DensityKgM3 * GasConstant * air.TemperatureK;
                double pressureFraction = Math.Clamp(pressurePa / SeaLevelPressurePa, 0, 1);
                thrustN = double.Lerp(stage.ThrustSeaLevelN, stage.ThrustVacuumN, 1 - pressureFraction);
            }

            return burned;
        }

        return burned;
    }

    // One explicit step of Euler's equations with axisymmetric diagonal inertia, matching the airframe method.
    private static Vec3d AdvanceRates(Vec3d inertia, Vec3d rates, Vec3d momentNm, double dt)
    {
        var momentum = new Vec3d(inertia.X * rates.X, inertia.Y * rates.Y, inertia.Z * rates.Z);
        Vec3d torque = Subtract(momentNm, Cross(rates, momentum));
        return Add(rates, new Vec3d(dt * (torque.X / inertia.X), dt * (torque.Y / inertia.Y),
            dt * (torque.Z / inertia.Z)));
    }

    private static bool IsFinite(in OrdnanceState state) =>
        AtmosphereService.IsFinite(state.PositionM) && AtmosphereService.IsFinite(state.VelocityMps) &&
        AtmosphereService.IsFinite(state.BodyRatesRadps) && FiniteQuaternion(state.BodyToWorld) &&
        double.IsFinite(state.ElapsedS);

    private static bool FiniteQuaternion(Quatd q) =>
        double.IsFinite(q.X) && double.IsFinite(q.Y) && double.IsFinite(q.Z) && double.IsFinite(q.W);

    private static bool NonzeroQuaternion(Quatd q) => q.X != 0 || q.Y != 0 || q.Z != 0 || q.W != 0;

    private static Quatd Normalize(Quatd q)
    {
        double scale = Math.Max(Math.Max(Math.Abs(q.X), Math.Abs(q.Y)), Math.Max(Math.Abs(q.Z), Math.Abs(q.W)));
        if (scale == 0 || !double.IsFinite(scale))
        {
            throw new ArgumentOutOfRangeException(nameof(q), "The attitude must be finite and nonzero.");
        }

        double x = q.X / scale;
        double y = q.Y / scale;
        double z = q.Z / scale;
        double w = q.W / scale;
        double length = Math.Sqrt(x * x + y * y + z * z + w * w);
        return new Quatd(x / length, y / length, z / length, w / length);
    }

    private static double Length(Vec3d a) => double.Hypot(double.Hypot(a.X, a.Y), a.Z);

    private static Vec3d Add(Vec3d a, Vec3d b) => new(a.X + b.X, a.Y + b.Y, a.Z + b.Z);

    private static Vec3d Subtract(Vec3d a, Vec3d b) => new(a.X - b.X, a.Y - b.Y, a.Z - b.Z);

    private static Vec3d Scale(Vec3d a, double s) => new(a.X * s, a.Y * s, a.Z * s);

    private static Vec3d Cross(Vec3d a, Vec3d b) =>
        new(a.Y * b.Z - a.Z * b.Y, a.Z * b.X - a.X * b.Z, a.X * b.Y - a.Y * b.X);
}
