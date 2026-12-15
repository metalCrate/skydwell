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
    private const double StandardSeaLevelPressurePa = 101325;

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
        if (definition.Guidance is { } guidance && definition.Aerodynamics is { } aero &&
            (!double.IsFinite(prepared.NextGuidanceTimeS) || prepared.NextGuidanceTimeS < 0 ||
             !AtmosphereService.IsFinite(prepared.CommandedAccelerationMps2) ||
             !double.IsFinite(prepared.TvcPitchRad) || !double.IsFinite(prepared.TvcYawRad) ||
             !double.IsFinite(prepared.FinPitchRad) || !double.IsFinite(prepared.FinYawRad) ||
             !(double.Hypot(prepared.TvcPitchRad, prepared.TvcYawRad) <=
               guidance.TvcMaximumAngleRad + 1e-12) ||
             !(double.Hypot(prepared.FinPitchRad, prepared.FinYawRad) <=
               aero.FinControlLimitRad + 1e-12)))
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
            state.TvcYawRad, state.FinPitchRad, state.FinYawRad, out Vec3d force, out Vec3d moment);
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
        if (definition.Guidance is { } guidance && definition.Aerodynamics is { } aerodynamics)
        {
            controlled = UpdateGuidance(definition, guidance, aerodynamics, state, track, mass, thrust,
                inertia, air, speed, dynamicPressure, dt);
        }

        ComputeLoads(definition, air, state.BodyRatesRadps, flow, speed, thrust, controlled.TvcPitchRad,
            controlled.TvcYawRad, controlled.FinPitchRad, controlled.FinYawRad, out Vec3d forceBody,
            out Vec3d momentBody);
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

    private static OrdnanceState UpdateGuidance(OrdnanceDefinition definition, OrdnanceGuidance guidance,
        OrdnanceAerodynamics aero, in OrdnanceState state, in OrdnanceTargetTrack track, double massKg,
        double thrustN, Vec3d inertia, in AtmosphereSample air, double speed, double dynamicPressure, double dt)
    {
        Vec3d commanded = state.CommandedAccelerationMps2;
        double nextTime = state.NextGuidanceTimeS;
        bool latched = state.TurnInLatched;
        if (state.ElapsedS >= state.NextGuidanceTimeS)
        {
            double interval;
            if (track.Valid)
            {
                Vec3d relativePosition = Subtract(track.PositionM, state.PositionM);
                double range = Length(relativePosition);
                if (range > 0)
                {
                    Vec3d relativeVelocity = Subtract(track.VelocityMps, state.VelocityMps);
                    double closing = -Dot(relativePosition, relativeVelocity) / range;
                    Vec3d losUnit = Scale(relativePosition, 1 / range);
                    Vec3d bodyForward = SimMath.SafeNormalize(
                        FrameRotation.Rotate(state.BodyToWorld, new Vec3d(1, 0, 0)));
                    Vec3d velocityDirection = SimMath.SafeNormalize(state.VelocityMps);
                    if (Length(velocityDirection) == 0)
                    {
                        velocityDirection = bodyForward;
                    }

                    if (!latched && !(closing > 0 && Dot(velocityDirection, losUnit) >= 0.5))
                    {
                        Vec3d perpendicular = Subtract(losUnit, Scale(bodyForward, Dot(bodyForward, losUnit)));
                        double magnitude = Length(perpendicular);
                        Vec3d turnDirection = magnitude > 1e-9
                            ? Scale(perpendicular, 1 / magnitude)
                            : SimMath.SafeNormalize(FrameRotation.Rotate(state.BodyToWorld, new Vec3d(0, 0, 1)));
                        if (Length(turnDirection) == 0)
                        {
                            turnDirection = new Vec3d(0, 0, 1);
                        }

                        commanded = Scale(turnDirection, guidance.MaximumAccelerationMps2);
                        interval = 1 / guidance.MidcourseRateHz;
                    }
                    else if (closing > 0)
                    {
                        latched = true;
                        Vec3d losRate = Scale(Cross(relativePosition, relativeVelocity), 1 / (range * range));
                        Vec3d raw = Scale(Cross(losRate, losUnit), guidance.NavigationConstantLin * closing);
                        if (guidance.Mode == GuidanceMode.Apn)
                        {
                            Vec3d targetAcceleration = track.AccelerationMps2;
                            Vec3d perpendicular = Subtract(targetAcceleration,
                                Scale(losUnit, Dot(targetAcceleration, losUnit)));
                            raw = Add(raw, Scale(perpendicular, guidance.NavigationConstantLin * 0.5));
                        }

                        commanded = SoftLimit(raw, guidance.MaximumAccelerationMps2);
                        bool terminal = range / closing < OrdnanceGuidance.TerminalSwitchTimeToGoS;
                        interval = 1 / (terminal ? guidance.TerminalRateHz : guidance.MidcourseRateHz);
                    }
                    else
                    {
                        commanded = default;
                        interval = 1 / guidance.MidcourseRateHz;
                    }
                }
                else
                {
                    commanded = default;
                    interval = 1 / guidance.MidcourseRateHz;
                }
            }
            else
            {
                commanded = default;
                interval = 1 / guidance.MidcourseRateHz;
            }

            nextTime = AdvanceSchedule(state.NextGuidanceTimeS, state.ElapsedS, interval);
        }

        Vec3d bodyForwardWorld = SimMath.SafeNormalize(
            FrameRotation.Rotate(state.BodyToWorld, new Vec3d(1, 0, 0)));
        Vec3d airVelocityWorld = Subtract(state.VelocityMps, air.WindMps);
        Vec3d vHat = speed > 0 ? Scale(airVelocityWorld, 1 / speed) : bodyForwardWorld;
        Vec3d forceAcceleration = Add(commanded, new Vec3d(0, 0, GravityMps2));
        Vec3d aLateral = Subtract(forceAcceleration, Scale(vHat, Dot(vHat, forceAcceleration)));
        double aMagnitude = Length(aLateral);
        double sinAlphaDesired = 0;
        if (aMagnitude > 0 && dynamicPressure > 0 && aero.CnAlphaPerRad > 0)
        {
            double cnRequired = massKg * aMagnitude / (dynamicPressure * definition.ReferenceAreaM2);
            sinAlphaDesired = Math.Min(1,
                (aero.CnMaxLin / aero.CnAlphaPerRad) * Math.Tanh(cnRequired / aero.CnMaxLin));
        }

        Vec3d desiredForward = vHat;
        if (sinAlphaDesired > 0)
        {
            double cosAlpha = Math.Sqrt(Math.Max(0, 1 - (sinAlphaDesired * sinAlphaDesired)));
            desiredForward = Add(Scale(vHat, cosAlpha), Scale(Scale(aLateral, 1 / aMagnitude), sinAlphaDesired));
        }

        Vec3d errorWorld = Cross(bodyForwardWorld, desiredForward);
        Vec3d errorBody = FrameRotation.Rotate(FrameRotation.Inverse(state.BodyToWorld), errorWorld);
        double omegaDesiredY = guidance.AttitudeGainPerS * errorBody.Y;
        double omegaDesiredZ = guidance.AttitudeGainPerS * errorBody.Z;
        Vec3d rates = state.BodyRatesRadps;
        Vec3d gyro = Cross(rates, new Vec3d(inertia.X * rates.X, inertia.Y * rates.Y, inertia.Z * rates.Z));
        double momentDesiredY = (inertia.Y * (omegaDesiredY - rates.Y) / guidance.RateTimeConstantS) + gyro.Y;
        double momentDesiredZ = (inertia.Z * (omegaDesiredZ - rates.Z) / guidance.RateTimeConstantS) + gyro.Z;
        if (aMagnitude > 0 && dynamicPressure > 0 && aero.CnAlphaPerRad > 0)
        {
            double cnDesired = aero.CnMaxLin * Math.Tanh(aero.CnAlphaPerRad * sinAlphaDesired / aero.CnMaxLin);
            Vec3d normalDirectionBody = FrameRotation.Rotate(FrameRotation.Inverse(state.BodyToWorld),
                Scale(aLateral, 1 / aMagnitude));
            Vec3d desiredNormalForce = Scale(normalDirectionBody,
                dynamicPressure * definition.ReferenceAreaM2 * cnDesired);
            Vec3d trimMoment = Cross(new Vec3d(-definition.DistFromCmToStabM, 0, 0), desiredNormalForce);
            momentDesiredY -= trimMoment.Y;
            momentDesiredZ -= trimMoment.Z;
        }

        double finYawRaw = 0;
        double finPitchRaw = 0;
        double finAuthority = dynamicPressure * definition.ReferenceAreaM2 * aero.CnDeltaPerRad;
        if (finAuthority > 0)
        {
            double forceY = -momentDesiredZ / aero.FinLeverM;
            double forceZ = momentDesiredY / aero.FinLeverM;
            double forceMagnitude = double.Hypot(forceY, forceZ);
            if (forceMagnitude > 0)
            {
                double ratio = Math.Min(1, forceMagnitude / finAuthority);
                double rawAngle = Math.Asin(ratio);
                double angle = aero.FinControlLimitRad * Math.Tanh(rawAngle / aero.FinControlLimitRad);
                finYawRaw = angle * (forceY / forceMagnitude);
                finPitchRaw = angle * (forceZ / forceMagnitude);
            }
        }

        double finYaw;
        double finPitch;
        if (state.FinInitialized)
        {
            (finYaw, finPitch) = Slew(state.FinYawRad, state.FinPitchRad, finYawRaw, finPitchRaw,
                aero.FinSlewRateRadPerS * dt);
        }
        else
        {
            finYaw = finYawRaw;
            finPitch = finPitchRaw;
        }

        Vec3d finCoefficient = FinCoefficient(aero, finYaw, finPitch);
        Vec3d finForce = Scale(finCoefficient, dynamicPressure * definition.ReferenceAreaM2);
        Vec3d finMoment = Cross(new Vec3d(-aero.FinLeverM, 0, 0), finForce);
        double residualY = momentDesiredY - finMoment.Y;
        double residualZ = momentDesiredZ - finMoment.Z;

        double tvcYawRaw = 0;
        double tvcPitchRaw = 0;
        if (thrustN > 0)
        {
            double forceY = -residualZ / guidance.TvcLeverM;
            double forceZ = residualY / guidance.TvcLeverM;
            (tvcYawRaw, tvcPitchRaw) = SoftLimit(Math.Atan2(forceY, thrustN), Math.Atan2(forceZ, thrustN),
                guidance.TvcMaximumAngleRad);
        }

        double tvcYaw;
        double tvcPitch;
        if (state.TvcInitialized)
        {
            (tvcYaw, tvcPitch) = Slew(state.TvcYawRad, state.TvcPitchRad, tvcYawRaw, tvcPitchRaw,
                guidance.TvcSlewRateRadPerS * dt);
        }
        else
        {
            tvcYaw = tvcYawRaw;
            tvcPitch = tvcPitchRaw;
        }

        return state with
        {
            CommandedAccelerationMps2 = commanded,
            NextGuidanceTimeS = nextTime,
            TvcInitialized = true,
            TvcPitchRad = tvcPitch,
            TvcYawRad = tvcYaw,
            FinInitialized = true,
            FinPitchRad = finPitch,
            FinYawRad = finYaw,
            TurnInLatched = latched,
        };
    }

    private static double AdvanceSchedule(double scheduledTimeS, double elapsedS, double intervalS)
    {
        double next = scheduledTimeS + intervalS;
        if (next <= elapsedS)
        {
            double missed = Math.Floor((elapsedS - next) / intervalS) + 1;
            next += missed * intervalS;
        }

        return next;
    }

    private static Vec3d FinCoefficient(OrdnanceAerodynamics aero, double finYawRad, double finPitchRad)
    {
        double angle = double.Hypot(finYawRad, finPitchRad);
        if (angle == 0)
        {
            return default;
        }

        double factor = aero.CnDeltaPerRad * Math.Sin(angle) / angle;
        return new Vec3d(0, finYawRad * factor, finPitchRad * factor);
    }

    private static void ComputeLoads(OrdnanceDefinition definition, in AtmosphereSample air, Vec3d rates,
        Vec3d flow, double speed, double thrustN, double tvcPitchRad, double tvcYawRad, double finPitchRad,
        double finYawRad, out Vec3d force, out Vec3d moment)
    {
        if (definition.Aerodynamics is { } aero && definition.Guidance is { } guidance)
        {
            force = default;
            moment = default;
            if (thrustN > 0)
            {
                Vec3d direction = SimMath.SafeNormalize(
                    new Vec3d(1, Math.Tan(tvcYawRad), Math.Tan(tvcPitchRad)));
                Vec3d thrustForce = Scale(direction, thrustN);
                force = thrustForce;
                moment = Cross(new Vec3d(-guidance.TvcLeverM, 0, 0), thrustForce);
            }

            if (speed > 0)
            {
                double mach = speed / air.SpeedOfSoundMps;
                double pressure = 0.5 * air.DensityKgM3 * speed * speed;
                double pressureArea = pressure * definition.ReferenceAreaM2;
                Vec3d flowUnit = Scale(flow, 1 / speed);
                double lateralMagnitude = double.Hypot(flow.Y, flow.Z);
                double sinAlpha = Math.Min(1, lateralMagnitude / speed);
                Vec3d cnBody = default;
                if (lateralMagnitude > 0)
                {
                    double cnBodyMagnitude = aero.CnMaxLin *
                        Math.Tanh(aero.CnAlphaPerRad * sinAlpha / aero.CnMaxLin);
                    cnBody = new Vec3d(0, -flow.Y * cnBodyMagnitude / lateralMagnitude,
                        -flow.Z * cnBodyMagnitude / lateralMagnitude);
                }

                Vec3d cnFin = FinCoefficient(aero, finYawRad, finPitchRad);
                Vec3d cnTotal = Add(cnBody, cnFin);
                double inducedDrag = aero.InducedDragLin *
                    ((cnTotal.Y * cnTotal.Y) + (cnTotal.Z * cnTotal.Z));
                double axialDrag = definition.CxKLin * definition.DragCurve.Evaluate(mach);
                Vec3d dragForce = Scale(flowUnit, -pressureArea * (axialDrag + inducedDrag));
                Vec3d bodyNormalForce = Scale(cnBody, pressureArea);
                Vec3d finNormalForce = Scale(cnFin, pressureArea);
                var centerArm = new Vec3d(-definition.DistFromCmToStabM, 0, 0);
                var finArm = new Vec3d(-aero.FinLeverM, 0, 0);
                double dampingScale = 0.5 * air.DensityKgM3 * speed * definition.ReferenceAreaM2 *
                    definition.ReferenceLengthM * definition.ReferenceLengthM;
                Vec3d damping = new(definition.WdkLin.X * rates.X, definition.WdkLin.Y * rates.Y,
                    definition.WdkLin.Z * rates.Z);
                force = Add(force, Add(dragForce, Add(bodyNormalForce, finNormalForce)));
                moment = Add(moment, Add(Cross(centerArm, Add(dragForce, bodyNormalForce)),
                    Cross(finArm, finNormalForce)));
                moment = Subtract(moment, Scale(damping, dampingScale));
            }

            return;
        }

        force = new Vec3d(thrustN, 0, 0);
        moment = default;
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
            moment = Subtract(Cross(arm, dragForce), Scale(damping, dampingScale));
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
                double pressureRatio = air.PressurePa / StandardSeaLevelPressurePa;
                double rawThrust = stage.ThrustVacuumN -
                    ((stage.ThrustVacuumN - stage.ThrustSeaLevelN) * pressureRatio);
                thrustN = Math.Max(0, rawThrust);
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

    private static bool IsFinite(in OrdnanceState state) =>
        AtmosphereService.IsFinite(state.PositionM) && AtmosphereService.IsFinite(state.VelocityMps) &&
        AtmosphereService.IsFinite(state.BodyRatesRadps) && FiniteQuaternion(state.BodyToWorld) &&
        double.IsFinite(state.ElapsedS) && AtmosphereService.IsFinite(state.CommandedAccelerationMps2) &&
        double.IsFinite(state.NextGuidanceTimeS) && double.IsFinite(state.TvcPitchRad) &&
        double.IsFinite(state.TvcYawRad) && double.IsFinite(state.FinPitchRad) && double.IsFinite(state.FinYawRad);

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
