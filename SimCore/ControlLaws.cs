using System;
using SimCore.Contracts;

namespace SimCore;

public enum ControlMode : byte { Direct = 0, Sas = 1, Fbw = 2 }

public readonly record struct GainKnot(double DynamicPressurePa, double GainMultiplierLin);

// Load factor command and integral pitch loop of the fly-by-wire mode.
public readonly record struct LoadFactorLaw(double MaximumLin, double MinimumLin, double KneeLin,
    double ProportionalLin, double IntegralPerS);

// Soft angle-of-attack boundary on the fly-by-wire pitch command.
public readonly record struct AlphaLimit(double MaximumRad, double MinimumRad, double KneeLin, double GainPerRad);

// Every tuning value comes from the airframe pack. Surface deflection limits are the station control limits.
public sealed class ControlSystem
{
    private readonly GainKnot[] schedule;
    private readonly GainKnot[]? lateralSchedule;

    public ControlSystem(ControlMode mode, Vec3d slewRadPerS, Vec3d dampingS, ReadOnlySpan<GainKnot> gainSchedule,
        LoadFactorLaw? loadFactor = null, AlphaLimit? alpha = null, ReadOnlySpan<GainKnot> lateralGainSchedule = default)
    {
        if (mode > ControlMode.Fbw || !Positive(slewRadPerS.X) || !Positive(slewRadPerS.Y) || !Positive(slewRadPerS.Z))
        {
            throw new ArgumentException("A control system needs a known mode and positive slew rates.", nameof(mode));
        }

        if (!Nonnegative(dampingS.X) || !Nonnegative(dampingS.Y) || !Nonnegative(dampingS.Z) ||
            (mode == ControlMode.Direct && (dampingS.X + dampingS.Y + dampingS.Z > 0 || gainSchedule.Length != 0 ||
                lateralGainSchedule.Length != 0)))
        {
            throw new ArgumentException("Damping is nonnegative, and direct control has no feedback gains.", nameof(dampingS));
        }

        if (gainSchedule.Length == 1)
        {
            throw new ArgumentException("A gain schedule needs no knots or at least two.", nameof(gainSchedule));
        }

        for (int index = 0; index < gainSchedule.Length; index++)
        {
            GainKnot knot = gainSchedule[index];
            if (!Nonnegative(knot.DynamicPressurePa) || !Nonnegative(knot.GainMultiplierLin) ||
                (index > 0 && knot.DynamicPressurePa <= gainSchedule[index - 1].DynamicPressurePa))
            {
                throw new ArgumentException("Gain knots must be nonnegative and increase in dynamic pressure.", nameof(gainSchedule));
            }
        }

        if (lateralGainSchedule.Length == 1)
        {
            throw new ArgumentException("A lateral gain schedule needs no knots or at least two.", nameof(lateralGainSchedule));
        }

        for (int index = 0; index < lateralGainSchedule.Length; index++)
        {
            GainKnot knot = lateralGainSchedule[index];
            if (!Nonnegative(knot.DynamicPressurePa) || !Nonnegative(knot.GainMultiplierLin) ||
                (index > 0 && (knot.DynamicPressurePa <= lateralGainSchedule[index - 1].DynamicPressurePa ||
                    knot.GainMultiplierLin >= lateralGainSchedule[index - 1].GainMultiplierLin)))
            {
                throw new ArgumentException(
                    "Lateral gain knots must be finite and nonnegative, rise in dynamic pressure and strictly fall in gain.",
                    nameof(lateralGainSchedule));
            }
        }

        bool fbw = mode == ControlMode.Fbw;
        if (loadFactor.HasValue != fbw || alpha.HasValue != fbw)
        {
            throw new ArgumentException("Only fly-by-wire carries load factor and angle-of-attack laws.", nameof(loadFactor));
        }

        if (loadFactor is { } n && !(double.IsFinite(n.MaximumLin) && double.IsFinite(n.MinimumLin) && Positive(n.KneeLin) &&
            n.MaximumLin - 1 >= n.KneeLin && 1 - n.MinimumLin >= n.KneeLin &&
            Nonnegative(n.ProportionalLin) && Nonnegative(n.IntegralPerS)))
        {
            throw new ArgumentException("Load factor limits must leave a knee on each side of 1 g.", nameof(loadFactor));
        }

        if (alpha is { } a && !(a.MaximumRad > a.MinimumRad && a.MaximumRad <= Math.PI / 2 && a.MinimumRad >= -Math.PI / 2 &&
            Positive(a.KneeLin) && Positive(a.GainPerRad) &&
            2 * a.KneeLin <= a.GainPerRad * (a.MaximumRad - a.MinimumRad)))
        {
            throw new ArgumentException("Angle-of-attack limits are ordered and bounded, and their two knees must not overlap.", nameof(alpha));
        }

        Mode = mode;
        SlewRadPerS = slewRadPerS;
        DampingS = dampingS;
        schedule = gainSchedule.ToArray();
        lateralSchedule = lateralGainSchedule.Length == 0 ? null : lateralGainSchedule.ToArray();
        LoadFactor = loadFactor;
        Alpha = alpha;
    }

    public ControlMode Mode { get; }
    public Vec3d SlewRadPerS { get; }
    public Vec3d DampingS { get; }
    public LoadFactorLaw? LoadFactor { get; }
    public AlphaLimit? Alpha { get; }
    public ReadOnlySpan<GainKnot> GainSchedule => schedule;
    public bool HasLateralGainSchedule => lateralSchedule is not null;
    public ReadOnlySpan<GainKnot> LateralGainSchedule => lateralSchedule ?? Array.Empty<GainKnot>();

    internal double Multiplier(double dynamicPressurePa) => Interpolate(schedule, dynamicPressurePa);

    internal double LateralMultiplier(double dynamicPressurePa) =>
        lateralSchedule is null ? Multiplier(dynamicPressurePa) : Interpolate(lateralSchedule, dynamicPressurePa);

    private static double Interpolate(GainKnot[] knots, double dynamicPressurePa)
    {
        if (knots.Length == 0)
        {
            return 1;
        }

        for (int index = 0; index < knots.Length; index++)
        {
            GainKnot upper = knots[index];
            if (dynamicPressurePa <= upper.DynamicPressurePa)
            {
                if (index == 0)
                {
                    return upper.GainMultiplierLin;
                }

                GainKnot lower = knots[index - 1];
                return double.Lerp(lower.GainMultiplierLin, upper.GainMultiplierLin,
                    (dynamicPressurePa - lower.DynamicPressurePa) / (upper.DynamicPressurePa - lower.DynamicPressurePa));
            }
        }

        return knots[^1].GainMultiplierLin;
    }

    private static bool Positive(double value) => double.IsFinite(value) && value > 0;
    private static bool Nonnegative(double value) => double.IsFinite(value) && value >= 0;
}

// Surface positions are fractions of each station's control limit, in the sign sense of the pilot's stick.
internal readonly record struct ControlState(bool Initialized, double PitchLin, double RollLin, double YawLin,
    double PitchIntegralLin, double LoadFactorLin);

internal static class ControlLaws
{
    internal static ControlState Update(ControlSystem law, AirframeDefinition definition, IAtmosphereService atmosphere,
        in FlightState state, in PlayerInput input, double timeS, double dt)
    {
        ControlState previous = state.Control;
        AtmosphereSample air = atmosphere.Sample(state.PositionM, timeS);
        Vec3d relative = new(state.VelocityMps.X - air.WindMps.X, state.VelocityMps.Y - air.WindMps.Y,
            state.VelocityMps.Z - air.WindMps.Z);
        Vec3d flow = FrameRotation.Rotate(FrameRotation.Inverse(state.BodyToWorld), relative);
        double speedSquared = (flow.X * flow.X) + (flow.Y * flow.Y) + (flow.Z * flow.Z);
        double dynamicPressurePa = 0.5 * air.DensityKgM3 * speedSquared;
        double gain = law.Multiplier(dynamicPressurePa);
        double lateralGain = law.HasLateralGainSchedule ? law.LateralMultiplier(dynamicPressurePa) : gain;

        double pitch = Math.Clamp(input.PitchLin, -1, 1);
        double roll = Math.Clamp(input.RollLin, -1, 1);
        double yaw = Math.Clamp(input.YawLin, -1, 1);
        double integral = previous.PitchIntegralLin;
        Vec3d rates = state.BodyRatesRadps;
        if (law.Mode != ControlMode.Direct)
        {
            roll -= lateralGain * law.DampingS.Y * rates.X;
            yaw -= lateralGain * law.DampingS.Z * rates.Z;
        }

        if (law.Mode == ControlMode.Sas)
        {
            pitch -= gain * law.DampingS.X * rates.Y;
        }
        else if (law.Mode == ControlMode.Fbw)
        {
            LoadFactorLaw n = law.LoadFactor!.Value;
            AlphaLimit limit = law.Alpha!.Value;
            double command = pitch >= 0 ? 1 + (pitch * (n.MaximumLin - 1)) : 1 + (pitch * (1 - n.MinimumLin));
            command = SoftFloor(SoftCeiling(command, n.MaximumLin, n.KneeLin), n.MinimumLin, n.KneeLin);
            double error = command - (previous.Initialized ? previous.LoadFactorLin : command);
            double raw = (gain * n.ProportionalLin * error) + integral - (gain * law.DampingS.X * rates.Y);
            double alpha = speedSquared > 0 ? Math.Atan2(flow.Z, flow.X) : 0;
            double limited = SoftFloor(SoftCeiling(raw, limit.GainPerRad * (limit.MaximumRad - alpha), limit.KneeLin),
                limit.GainPerRad * (limit.MinimumRad - alpha), limit.KneeLin);
            // Anti-windup: integrate only toward a command that the limiter and the surface can still follow.
            bool blockedUp = limited < raw || limited >= 1;
            bool blockedDown = limited > raw || limited <= -1;
            if (!(error > 0 && blockedUp) && !(error < 0 && blockedDown))
            {
                integral = Math.Clamp(integral + (gain * n.IntegralPerS * error * dt), -1, 1);
            }

            pitch = limited;
        }

        SurfaceLimits limits = definition.ControlLimits;
        return new ControlState(true,
            Slew(previous, previous.PitchLin, pitch, law.SlewRadPerS.X, limits.PitchRad, dt),
            Slew(previous, previous.RollLin, roll, law.SlewRadPerS.Y, limits.RollRad, dt),
            Slew(previous, previous.YawLin, yaw, law.SlewRadPerS.Z, limits.YawRad, dt),
            integral, previous.LoadFactorLin);
    }

    // The first tick starts each actuator at its command, like the engine.
    private static double Slew(in ControlState previous, double position, double command, double slewRadPerS,
        double limitRad, double dt)
    {
        double target = Math.Clamp(command, -1, 1);
        if (!previous.Initialized || limitRad == 0)
        {
            return target;
        }

        double step = slewRadPerS * dt / limitRad;
        return position + Math.Clamp(target - position, -step, step);
    }

    // Identity below the knee, then a tanh approach to the ceiling.
    internal static double SoftCeiling(double value, double ceiling, double knee) =>
        value <= ceiling - knee ? value : ceiling - knee + (knee * Math.Tanh((value - (ceiling - knee)) / knee));

    internal static double SoftFloor(double value, double floor, double knee) => -SoftCeiling(-value, -floor, knee);
}
