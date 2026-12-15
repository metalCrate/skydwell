using System;
using SimCore.Contracts;

namespace SimCore;

internal sealed record OrdnanceSetup(
    OrdnanceDefinition Definition,
    IAtmosphereService Atmosphere,
    string OrdnancePath,
    string AtmospherePath);

internal static class OrdnanceDynamics
{
    private const double GravityMps2 = 9.80665;
    private const double GasConstantAirJPerKgK = 287.05287;

    internal static OrdnanceState Prepare(in OrdnanceState initial)
    {
        if (!IsFinite(initial.PositionM) || !IsFinite(initial.VelocityMps) ||
            !IsFinite(initial.BodyRatesRadps) || !double.IsFinite(initial.FlightTimeS) ||
            initial.FlightTimeS < 0)
        {
            throw new ArgumentOutOfRangeException(nameof(initial), "Ordnance state must be finite with nonnegative flight time.");
        }

        Quatd attitude = Normalize(initial.BodyToWorld);
        if (!IsFinite(attitude))
        {
            throw new ArgumentOutOfRangeException(nameof(initial), "Ordnance orientation must be finite and nonzero.");
        }

        return initial with { BodyToWorld = attitude };
    }

    internal static OrdnanceState Step(OrdnanceSetup setup, in OrdnanceState state, double simTimeS, double dt)
    {
        OrdnanceDefinition definition = setup.Definition;
        AtmosphereSample air = setup.Atmosphere.Sample(state.PositionM, simTimeS);
        double pressurePa = air.DensityKgM3 * GasConstantAirJPerKgK * air.TemperatureK;

        double massKg = definition.EvaluateMassKg(state.FlightTimeS);
        double massRatio = massKg / definition.LaunchMassKg;
        double ixx = definition.AxialInertiaKgM2 * massRatio;
        double iyy = definition.TransverseInertiaKgM2 * massRatio;

        double thrustN = definition.EvaluateThrustN(state.FlightTimeS, pressurePa);
        var forceBodyN = new Vec3d(thrustN, 0, 0);
        Vec3d momentBodyNm = default;

        Vec3d velRelWorld = Subtract(state.VelocityMps, air.WindMps);
        Vec3d velRelBody = FrameRotation.Rotate(FrameRotation.Inverse(state.BodyToWorld), velRelWorld);
        double speed = Length(velRelBody);
        if (speed > 0)
        {
            double mach = speed / air.SpeedOfSoundMps;
            double cd = definition.EvaluateCd(mach);
            double qBar = 0.5 * air.DensityKgM3 * speed * speed;
            double dragMag = qBar * definition.ReferenceAreaM2 * definition.CxK * cd;
            Vec3d dragBody = Scale(velRelBody, -dragMag / speed);
            forceBodyN = Add(forceBodyN, dragBody);

            // Aerodynamic center at (-distFromCmToStab, 0, 0): positive distance is restoring.
            var acOffset = new Vec3d(-definition.DistFromCmToStabM, 0, 0);
            Vec3d stabMoment = Cross(acOffset, dragBody);

            double dampFactor = -0.5 * air.DensityKgM3 * speed *
                definition.ReferenceAreaM2 * definition.ReferenceLengthM * definition.ReferenceLengthM;
            var dampMoment = new Vec3d(
                dampFactor * definition.WdK.X * state.BodyRatesRadps.X,
                dampFactor * definition.WdK.Y * state.BodyRatesRadps.Y,
                dampFactor * definition.WdK.Z * state.BodyRatesRadps.Z);
            momentBodyNm = Add(stabMoment, dampMoment);
        }

        Vec3d accelWorld = Add(
            Scale(FrameRotation.Rotate(state.BodyToWorld, forceBodyN), 1.0 / massKg),
            new Vec3d(0, 0, -GravityMps2));
        Vec3d velocity = Add(state.VelocityMps, Scale(accelWorld, dt));
        Vec3d position = Add(state.PositionM, Scale(velocity, dt));

        Vec3d rates = AdvanceRates(ixx, iyy, state.BodyRatesRadps, momentBodyNm, dt);
        double rate = Length(rates);
        double halfAngle = rate * (dt * 0.5);
        Quatd attitude = state.BodyToWorld;
        if (rate > 0)
        {
            (double sine, double cosine) = Math.SinCos(halfAngle);
            var delta = new Quatd(sine * (rates.X / rate), sine * (rates.Y / rate), sine * (rates.Z / rate), cosine);
            attitude = Normalize(FrameRotation.Multiply(attitude, delta));
        }

        var next = new OrdnanceState(position, velocity, attitude, rates, state.FlightTimeS + dt);
        if (!IsFinite(next) || !double.IsFinite(halfAngle))
        {
            throw new InvalidOperationException("The ordnance tick produced a nonfinite state.");
        }

        return next;
    }

    private static Vec3d AdvanceRates(double ixx, double iyy, Vec3d rates, Vec3d momentNm, double dt)
    {
        var momentum = new Vec3d(ixx * rates.X, iyy * rates.Y, iyy * rates.Z);
        Vec3d gyroscopic = Cross(rates, momentum);
        Vec3d net = Subtract(momentNm, gyroscopic);
        return new Vec3d(
            rates.X + (net.X / ixx) * dt,
            rates.Y + (net.Y / iyy) * dt,
            rates.Z + (net.Z / iyy) * dt);
    }

    private static bool IsFinite(in OrdnanceState state) =>
        IsFinite(state.PositionM) && IsFinite(state.VelocityMps) &&
        IsFinite(state.BodyToWorld) && IsFinite(state.BodyRatesRadps) &&
        double.IsFinite(state.FlightTimeS);

    private static bool IsFinite(Vec3d v) =>
        double.IsFinite(v.X) && double.IsFinite(v.Y) && double.IsFinite(v.Z);

    private static bool IsFinite(Quatd q) =>
        double.IsFinite(q.X) && double.IsFinite(q.Y) && double.IsFinite(q.Z) && double.IsFinite(q.W);

    private static Quatd Normalize(Quatd q)
    {
        double length = Math.Sqrt(q.X * q.X + q.Y * q.Y + q.Z * q.Z + q.W * q.W);
        return length > 0 ? new Quatd(q.X / length, q.Y / length, q.Z / length, q.W / length) : new Quatd(double.NaN, double.NaN, double.NaN, double.NaN);
    }

    private static double Length(Vec3d v) => Math.Sqrt(v.X * v.X + v.Y * v.Y + v.Z * v.Z);
    private static Vec3d Add(Vec3d a, Vec3d b) => new(a.X + b.X, a.Y + b.Y, a.Z + b.Z);
    private static Vec3d Subtract(Vec3d a, Vec3d b) => new(a.X - b.X, a.Y - b.Y, a.Z - b.Z);
    private static Vec3d Scale(Vec3d v, double s) => new(v.X * s, v.Y * s, v.Z * s);

    private static Vec3d Cross(Vec3d a, Vec3d b) => new(
        a.Y * b.Z - a.Z * b.Y,
        a.Z * b.X - a.X * b.Z,
        a.X * b.Y - a.Y * b.X);
}
