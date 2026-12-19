using System;
using SimCore.Contracts;

namespace SimCore;

internal readonly record struct BallisticSetup(
    BallisticDefinition Definition,
    IAtmosphereService Atmosphere,
    string BallisticPath,
    string AtmospherePath);

internal static class BallisticDynamics
{
    private const double GravityMps2 = 9.80665;

    internal static BallisticState Prepare(
        BallisticDefinition definition,
        in BallisticState initial,
        bool applyDispersion,
        ref Xoroshiro128Plus rng)
    {
        if (!IsFinite(initial.PositionM) || !IsFinite(initial.VelocityMps) ||
            !double.IsFinite(initial.FlightTimeS) || initial.FlightTimeS < 0 ||
            !double.IsFinite(initial.Intensity) || initial.Intensity < 0)
        {
            throw new ArgumentOutOfRangeException(nameof(initial), "Ballistic state must be finite with nonnegative flight time and intensity.");
        }

        Vec3d velocity = initial.VelocityMps;
        if (applyDispersion && definition.DispersionRad > 0)
        {
            double speed = Length(velocity);
            if (speed > 0)
            {
                velocity = ApplyGaussianDispersion(velocity, speed, definition.DispersionRad, ref rng);
            }
        }

        bool active = definition.EvaluateActive(initial.FlightTimeS);
        double intensity = definition.Decoy is not null
            ? definition.EvaluateIntensity(initial.FlightTimeS)
            : initial.Intensity;

        return new BallisticState(initial.PositionM, velocity, initial.FlightTimeS, active, intensity);
    }

    internal static BallisticState Step(BallisticSetup setup, in BallisticState state, double simTimeS, double dt)
    {
        BallisticDefinition definition = setup.Definition;
        AtmosphereSample air = setup.Atmosphere.Sample(state.PositionM, simTimeS);

        Vec3d velRel = Subtract(state.VelocityMps, air.WindMps);
        double speed = Length(velRel);
        Vec3d velRelAfterDrag = velRel;
        if (speed > 0)
        {
            double mach = speed / air.SpeedOfSoundMps;
            double cd = definition.EvaluateCd(mach);
            double area = definition.EvaluateAreaM2(state.FlightTimeS);
            double k = 0.5 * air.DensityKgM3 * area * cd / definition.MassKg;
            // Analytical quadratic-drag step prevents overshoot or sign-flip under stiff supersonic chaff bloom.
            velRelAfterDrag = Scale(velRel, 1.0 / (1.0 + k * speed * dt));
        }

        Vec3d nextVel = Add(Add(air.WindMps, velRelAfterDrag), new Vec3d(0, 0, -GravityMps2 * dt));
        Vec3d nextPos = Add(state.PositionM, Scale(nextVel, dt));
        double nextTime = state.FlightTimeS + dt;
        bool nextActive = definition.EvaluateActive(nextTime);
        double nextIntensity = definition.EvaluateIntensity(nextTime);

        var next = new BallisticState(nextPos, nextVel, nextTime, nextActive, nextIntensity);
        if (!IsFinite(next.PositionM) || !IsFinite(next.VelocityMps) ||
            !double.IsFinite(next.FlightTimeS) || !double.IsFinite(next.Intensity))
        {
            throw new InvalidOperationException("The ballistic tick produced a nonfinite state.");
        }

        return next;
    }

    private static Vec3d ApplyGaussianDispersion(Vec3d velocity, double speed, double sigmaRad, ref Xoroshiro128Plus rng)
    {
        // Box-Muller using two uniform (0, 1] samples from Xoroshiro128Plus.
        double u1 = ((rng.NextUInt64() >> 11) + 1.0) * (1.0 / (1UL << 53));
        double u2 = (rng.NextUInt64() >> 11) * (1.0 / (1UL << 53));
        double mag = Math.Sqrt(-2.0 * Math.Log(u1));
        (double sinTheta, double cosTheta) = Math.SinCos(2.0 * Math.PI * u2);
        double d1 = mag * cosTheta * sigmaRad;
        double d2 = mag * sinTheta * sigmaRad;

        Vec3d dir = Scale(velocity, 1.0 / speed);
        Vec3d refAxis = Math.Abs(dir.Z) < 0.9 ? new Vec3d(0, 0, 1) : new Vec3d(1, 0, 0);
        Vec3d basis1 = Normalize(Cross(refAxis, dir));
        Vec3d basis2 = Cross(dir, basis1);

        Vec3d perturbed = Add(dir, Add(Scale(basis1, d1), Scale(basis2, d2)));
        return Scale(Normalize(perturbed), speed);
    }

    private static bool IsFinite(Vec3d v) =>
        double.IsFinite(v.X) && double.IsFinite(v.Y) && double.IsFinite(v.Z);

    private static double Length(Vec3d v) => Math.Sqrt(v.X * v.X + v.Y * v.Y + v.Z * v.Z);
    private static Vec3d Add(Vec3d a, Vec3d b) => new(a.X + b.X, a.Y + b.Y, a.Z + b.Z);
    private static Vec3d Subtract(Vec3d a, Vec3d b) => new(a.X - b.X, a.Y - b.Y, a.Z - b.Z);
    private static Vec3d Scale(Vec3d v, double s) => new(v.X * s, v.Y * s, v.Z * s);

    private static Vec3d Normalize(Vec3d v)
    {
        double len = Length(v);
        return len > 0 ? Scale(v, 1.0 / len) : default;
    }

    private static Vec3d Cross(Vec3d a, Vec3d b) => new(
        a.Y * b.Z - a.Z * b.Y,
        a.Z * b.X - a.X * b.Z,
        a.X * b.Y - a.Y * b.X);
}
