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

    internal static OrdnanceState Prepare(OrdnanceDefinition definition, in OrdnanceState state)
    {
        ArgumentNullException.ThrowIfNull(definition);
        OrdnanceState prepared = Prepare(state);
        if (definition.Guidance is { } guidance &&
            (!double.IsFinite(prepared.NextGuidanceTimeS) || prepared.NextGuidanceTimeS < 0 ||
             !AtmosphereService.IsFinite(prepared.CommandedAccelerationMps2) ||
             !(double.Hypot(prepared.TvcPitchRad, prepared.TvcYawRad) <=
               guidance.TvcMaximumAngleRad + 1e-12)))
        {
            throw new ArgumentOutOfRangeException(nameof(state), "Guidance state lies outside its configured bounds.");
        }

        return prepared;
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
        Vec3d flow = FrameRotation.Rotate(FrameRotation.Inverse(state.BodyToWorld),
            Subtract(state.VelocityMps, air.WindMps));
        double speed = Length(flow);
        ComputeLoads(definition, air, state.BodyRatesRadps, flow, speed, thrust, state.TvcPitchRad,
            state.TvcYawRad, out Vec3d force, out Vec3d moment);
        return new OrdnanceLoads(force, moment, mass, inertia);
    }

    internal static OrdnanceState Step(OrdnanceSetup setup, in OrdnanceState state, double timeS, double dt) =>
        Step(setup, state, timeS, dt, default);

    internal static OrdnanceState Step(OrdnanceSetup setup, in OrdnanceState state, double timeS, double dt,
        in OrdnanceTargetTrack track)
    {
        if (!IsFinite(state) || !NonzeroQuaternion(state.BodyToWorld))
        {
            throw new InvalidOperationException("The ordnance tick requires a finite state.");
        }

        OrdnanceDefinition definition = setup.Definition;
        AtmosphereSample air = setup.Atmosphere.Sample(state.PositionM, timeS);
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
        Vec3d flow = FrameRotation.Rotate(FrameRotation.Inverse(state.BodyToWorld),
            Subtract(state.VelocityMps, air.WindMps));
        double speed = Length(flow);
        double dynamicPressure = 0.5 * air.DensityKgM3 * speed * speed;
        OrdnanceState controlled = state;
        if (definition.Guidance is { } guidance)
        {
            controlled = UpdateGuidance(guidance, state, track, mass, thrust, dynamicPressure, dt);
        }

        ComputeLoads(definition, air, state.BodyRatesRadps, flow, speed, thrust, controlled.TvcPitchRad,
            controlled.TvcYawRad, out Vec3d forceBody, out Vec3d momentBody);
        Vec3d acceleration = Add(Scale(FrameRotation.Rotate(state.BodyToWorld, forceBody), 1 / mass),
            new Vec3d(0, 0, -GravityMps2));
        Vec3d velocity = Add(state.VelocityMps, Scale(acceleration, dt));
        Vec3d rates = AdvanceRates(inertia, state.BodyRatesRadps, momentBody, dt);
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

        OrdnanceState next = controlled with
        {
            PositionM = Add(state.PositionM, Scale(velocity, dt)),
            VelocityMps = velocity,
            BodyToWorld = attitude,
            BodyRatesRadps = rates,
            ElapsedS = state.ElapsedS + dt,
        };
        if (!IsFinite(next))
        {
            throw new InvalidOperationException("The ordnance tick produced a nonfinite state.");
        }

        return next;
    }

    private static OrdnanceState UpdateGuidance(OrdnanceGuidance guidance, in OrdnanceState state,
        in OrdnanceTargetTrack track, double massKg, double thrustN, double dynamicPressurePa, double dt)
    {
        Vec3d commanded = state.CommandedAccelerationMps2;
        double nextTime = state.NextGuidanceTimeS;
        if (state.ElapsedS >= state.NextGuidanceTimeS)
        {
            if (track.Valid)
            {
                (commanded, bool terminal) = Guide(guidance, state, track);
                nextTime = state.ElapsedS +
                    (1 / (terminal ? guidance.TerminalRateHz : guidance.MidcourseRateHz));
            }
            else
            {
                commanded = default;
                nextTime = state.ElapsedS + (1 / guidance.MidcourseRateHz);
            }
        }

        double yawCommand = 0;
        double pitchCommand = 0;
        if (thrustN > 0)
        {
            Vec3d desiredBody = FrameRotation.Rotate(FrameRotation.Inverse(state.BodyToWorld), commanded);
            double schedule = (guidance.DynamicPressureReferencePa / (dynamicPressurePa + guidance.DynamicPressureReferencePa)) *
                (guidance.ThrustReferenceN / (thrustN + guidance.ThrustReferenceN));
            double gain = guidance.RateDampingGainS * schedule;
            double yawRaw = Math.Atan2(massKg * desiredBody.Y, thrustN) + (gain * state.BodyRatesRadps.Z);
            double pitchRaw = Math.Atan2(massKg * desiredBody.Z, thrustN) - (gain * state.BodyRatesRadps.Y);
            (yawCommand, pitchCommand) = SoftLimit(yawRaw, pitchRaw, guidance.TvcMaximumAngleRad);
        }

        double yaw = yawCommand;
        double pitch = pitchCommand;
        if (state.TvcInitialized)
        {
            (yaw, pitch) = Slew(state.TvcYawRad, state.TvcPitchRad, yawCommand, pitchCommand,
                guidance.TvcSlewRateRadPerS * dt);
        }

        return state with
        {
            CommandedAccelerationMps2 = commanded,
            NextGuidanceTimeS = nextTime,
            TvcInitialized = true,
            TvcPitchRad = pitch,
            TvcYawRad = yaw,
        };
    }

    // Vector slew keeps every intermediate deflection on the segment between two disk-bounded vectors.
    private static (double YawRad, double PitchRad) Slew(double yawRad, double pitchRad, double yawTargetRad,
        double pitchTargetRad, double maximumStepRad)
    {
        double deltaYaw = yawTargetRad - yawRad;
        double deltaPitch = pitchTargetRad - pitchRad;
        double distance = double.Hypot(deltaYaw, deltaPitch);
        if (distance <= maximumStepRad || distance == 0)
        {
            return (yawTargetRad, pitchTargetRad);
        }

        double scale = maximumStepRad / distance;
        return (yawRad + (deltaYaw * scale), pitchRad + (deltaPitch * scale));
    }

    private static (Vec3d Command, bool Terminal) Guide(OrdnanceGuidance guidance, in OrdnanceState state,
        in OrdnanceTargetTrack track)
    {
        Vec3d relativePosition = Subtract(track.PositionM, state.PositionM);
        double range = Length(relativePosition);
        if (range == 0)
        {
            return (default, false);
        }

        Vec3d relativeVelocity = Subtract(track.VelocityMps, state.VelocityMps);
        double closing = -Dot(relativePosition, relativeVelocity) / range;
        if (!(closing > 0))
        {
            return (default, false);
        }

        Vec3d losUnit = Scale(relativePosition, 1 / range);
        Vec3d losRate = Scale(Cross(relativePosition, relativeVelocity), 1 / (range * range));
        Vec3d raw = Scale(Cross(losRate, losUnit), guidance.NavigationConstantLin * closing);
        if (guidance.Mode == GuidanceMode.Apn)
        {
            Vec3d targetAcceleration = track.AccelerationMps2;
            Vec3d perpendicular = Subtract(targetAcceleration,
                Scale(losUnit, Dot(targetAcceleration, losUnit)));
            raw = Add(raw, Scale(perpendicular, guidance.NavigationConstantLin * 0.5));
        }

        Vec3d command = SoftLimit(raw, guidance.MaximumAccelerationMps2);
        bool terminal = range / closing < OrdnanceGuidance.TerminalSwitchTimeToGoS;
        return (command, terminal);
    }

    private static void ComputeLoads(OrdnanceDefinition definition, in AtmosphereSample air, Vec3d rates,
        Vec3d flow, double speed, double thrustN, double tvcPitchRad, double tvcYawRad, out Vec3d force,
        out Vec3d moment)
    {
        moment = default;
        if (definition.Guidance is not null)
        {
            if (thrustN > 0)
            {
                Vec3d direction = SimMath.SafeNormalize(
                    new Vec3d(1, Math.Tan(tvcYawRad), Math.Tan(tvcPitchRad)));
                Vec3d thrustForce = Scale(direction, thrustN);
                force = thrustForce;
                moment = Cross(new Vec3d(-definition.Guidance.TvcLeverM, 0, 0), thrustForce);
            }
            else
            {
                force = default;
            }
        }
        else
        {
            force = new Vec3d(thrustN, 0, 0);
        }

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
            Vec3d damping = new(definition.WdkLin.X * rates.X, definition.WdkLin.Y * rates.Y,
                definition.WdkLin.Z * rates.Z);
            Vec3d aeroMoment = Subtract(Cross(arm, dragForce), Scale(damping, dampingScale));
            moment = definition.Guidance is null ? aeroMoment : Add(moment, aeroMoment);
            force = Add(force, dragForce);
        }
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

    private static Vec3d SoftLimit(Vec3d value, double limit)
    {
        double magnitude = Length(value);
        if (magnitude == 0)
        {
            return default;
        }

        return Scale(value, limit * Math.Tanh(magnitude / limit) / magnitude);
    }

    private static (double YawRad, double PitchRad) SoftLimit(double yawRad, double pitchRad, double limit)
    {
        double magnitude = double.Hypot(yawRad, pitchRad);
        if (magnitude == 0)
        {
            return (0, 0);
        }

        double scale = limit * Math.Tanh(magnitude / limit) / magnitude;
        return (yawRad * scale, pitchRad * scale);
    }

    private static bool IsFinite(in OrdnanceState state) =>
        AtmosphereService.IsFinite(state.PositionM) && AtmosphereService.IsFinite(state.VelocityMps) &&
        AtmosphereService.IsFinite(state.BodyRatesRadps) && FiniteQuaternion(state.BodyToWorld) &&
        double.IsFinite(state.ElapsedS) && AtmosphereService.IsFinite(state.CommandedAccelerationMps2) &&
        double.IsFinite(state.NextGuidanceTimeS) && double.IsFinite(state.TvcPitchRad) &&
        double.IsFinite(state.TvcYawRad);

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

    private static double Dot(Vec3d a, Vec3d b) => a.X * b.X + a.Y * b.Y + a.Z * b.Z;

    private static double Length(Vec3d a) => double.Hypot(double.Hypot(a.X, a.Y), a.Z);

    private static Vec3d Add(Vec3d a, Vec3d b) => new(a.X + b.X, a.Y + b.Y, a.Z + b.Z);

    private static Vec3d Subtract(Vec3d a, Vec3d b) => new(a.X - b.X, a.Y - b.Y, a.Z - b.Z);

    private static Vec3d Scale(Vec3d a, double s) => new(a.X * s, a.Y * s, a.Z * s);

    private static Vec3d Cross(Vec3d a, Vec3d b) =>
        new(a.Y * b.Z - a.Z * b.Y, a.Z * b.X - a.X * b.Z, a.X * b.Y - a.Y * b.X);
}
