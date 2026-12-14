using System;
using SimCore.Contracts;

namespace SimCore;

internal sealed record FlightSetup(AirframeDefinition Definition, IAtmosphereService Atmosphere,
    string AirframePath, string AtmospherePath);

internal readonly record struct FlightLoads(Vec3d ForceBodyN, Vec3d MomentBodyNm);

internal static class FlightDynamics
{
    internal static FlightLoads Evaluate(AirframeDefinition definition, IAtmosphereService atmosphere,
        in FlightState state, in PlayerInput input, double timeS)
    {
        var force = new Vec3d(definition.MaximumThrustN * Math.Clamp(input.ThrottleLin, 0, 1), 0, 0);
        Vec3d moment = default;
        double roll = Math.Clamp(input.RollLin, -1, 1);
        double pitch = Math.Clamp(input.PitchLin, -1, 1);
        double yaw = Math.Clamp(input.YawLin, -1, 1);

        AddStation(definition.LeftWing, roll, false, atmosphere, state, timeS, ref force, ref moment);
        AddStation(definition.RightWing, -roll, false, atmosphere, state, timeS, ref force, ref moment);
        AddStation(definition.HorizontalTail, -pitch, false, atmosphere, state, timeS, ref force, ref moment);
        AddStation(definition.VerticalTail, yaw, true, atmosphere, state, timeS, ref force, ref moment);
        AddStation(definition.Fuselage, 0, false, atmosphere, state, timeS, ref force, ref moment);
        return new FlightLoads(force, moment);
    }

    internal static FlightState Step(FlightSetup setup, in FlightState state, in PlayerInput input, double timeS, double dt)
    {
        const double gravityMps2 = 9.80665;
        AirframeDefinition definition = setup.Definition;
        FlightLoads loads = Evaluate(definition, setup.Atmosphere, state, input, timeS);
        Vec3d accelerationMps2 = Add(Scale(FrameRotation.Rotate(state.BodyToWorld, loads.ForceBodyN), 1 / definition.MassKg),
            new Vec3d(0, 0, -gravityMps2));
        Vec3d velocity = Add(state.VelocityMps, Scale(accelerationMps2, dt));

        Vec3d inertia = definition.InertiaKgM2;
        Vec3d rates = state.BodyRatesRadps;
        var momentum = new Vec3d(inertia.X * rates.X, inertia.Y * rates.Y, inertia.Z * rates.Z);
        Vec3d torque = Subtract(loads.MomentBodyNm, Cross(rates, momentum));
        rates = Add(rates, new Vec3d(dt * (torque.X / inertia.X), dt * (torque.Y / inertia.Y), dt * (torque.Z / inertia.Z)));
        double rate = Length(rates);
        double halfAngle = rate * (dt * 0.5);
        var attitude = state.BodyToWorld;
        if (rate > 0)
        {
            (double sine, double cosine) = Math.SinCos(halfAngle);
            var delta = new Quatd(sine * (rates.X / rate), sine * (rates.Y / rate), sine * (rates.Z / rate), cosine);
            attitude = Normalize(FrameRotation.Multiply(attitude, delta));
        }

        var next = new FlightState(Add(state.PositionM, Scale(velocity, dt)), velocity, attitude, rates);
        if (!IsFinite(next) || !double.IsFinite(halfAngle))
        {
            throw new InvalidOperationException("The airframe tick produced a nonfinite state.");
        }

        return next;
    }

    internal static FlightState Prepare(in FlightState state)
    {
        if (!IsFinite(state))
        {
            throw new ArgumentOutOfRangeException(nameof(state));
        }

        return state with { BodyToWorld = Normalize(state.BodyToWorld) };
    }

    private static void AddStation(AeroStation station, double control, bool vertical,
        IAtmosphereService atmosphere, in FlightState state, double timeS, ref Vec3d force, ref Vec3d moment)
    {
        Vec3d arm = station.OffsetM;
        Vec3d samplePosition = Add(state.PositionM, FrameRotation.Rotate(state.BodyToWorld, arm));
        AtmosphereSample air = atmosphere.Sample(samplePosition, timeS);
        Vec3d flow = Add(FrameRotation.Rotate(FrameRotation.Inverse(state.BodyToWorld),
            Subtract(state.VelocityMps, air.WindMps)), Cross(state.BodyRatesRadps, arm));
        double speed = Length(flow);
        if (speed == 0)
        {
            return;
        }

        double incidence = vertical ? Math.Atan2(flow.Y, double.Hypot(flow.X, flow.Z)) : Math.Atan2(flow.Z, flow.X);
        double angle = Math.Clamp(incidence + control * station.ControlLimitRad, -station.IncidenceLimitRad, station.IncidenceLimitRad);
        double liftIncrement = station.LiftSlopePerRad * angle;
        double lift = station.LiftZeroLin + liftIncrement;
        double drag = station.DragZeroLin + station.InducedDragLin * liftIncrement * liftIncrement;
        double pressureArea = 0.5 * air.DensityKgM3 * speed * speed * station.AreaM2;
        var flowUnit = new Vec3d(flow.X / speed, flow.Y / speed, flow.Z / speed);
        Vec3d liftDirection = vertical ? new Vec3d(flowUnit.Y, -flowUnit.X, 0) : new Vec3d(flowUnit.Z, 0, -flowUnit.X);
        Vec3d load = Add(Scale(flowUnit, -pressureArea * drag), Scale(SimMath.SafeNormalize(liftDirection), pressureArea * lift));
        force = Add(force, load);
        moment = Add(moment, Cross(arm, load));
    }

    private static bool IsFinite(in FlightState state) =>
        AtmosphereService.IsFinite(state.PositionM) && AtmosphereService.IsFinite(state.VelocityMps) &&
        AtmosphereService.IsFinite(state.BodyRatesRadps) && double.IsFinite(state.BodyToWorld.X) &&
        double.IsFinite(state.BodyToWorld.Y) && double.IsFinite(state.BodyToWorld.Z) && double.IsFinite(state.BodyToWorld.W);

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
