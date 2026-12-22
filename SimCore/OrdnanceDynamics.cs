using System;
using SimCore.Contracts;

namespace SimCore;

internal readonly record struct OrdnanceSetup(
    OrdnanceDefinition Definition,
    IAtmosphereService Atmosphere,
    string OrdnancePath,
    string AtmospherePath);

internal static class OrdnanceDynamics
{
    private const double GravityMps2 = 9.80665;
    private const double GasConstantAirJPerKgK = 287.05287;
    private const double AnalogLosRateLagTauS = 0.08;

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
        if (!definition.HasBatteryBudgetForStep(state.FlightTimeS, dt))
        {
            return state;
        }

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
            double cd = definition.EvaluateCdUnchecked(mach);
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

            // Optional unguided body lift/weathercock: linear Cn_alpha applied at the
            // same aerodynamic-center moment arm as drag. Legacy definitions keep
            // slope 0 and remain bit-for-bit drag-only.
            if (definition.UnguidedCnAlphaPerRad > 0.0)
            {
                double vPerp = Math.Sqrt((velRelBody.Y * velRelBody.Y) + (velRelBody.Z * velRelBody.Z));
                double sinAlpha = Math.Clamp(vPerp / speed, 0.0, 1.0);
                double cnBody = definition.UnguidedCnAlphaPerRad * sinAlpha;
                double cnBodyY = vPerp > 1e-12 ? -cnBody * (velRelBody.Y / vPerp) : 0.0;
                double cnBodyZ = vPerp > 1e-12 ? -cnBody * (velRelBody.Z / vPerp) : 0.0;
                Vec3d normalBody = Scale(new Vec3d(0.0, cnBodyY, cnBodyZ), qBar * definition.ReferenceAreaM2);
                forceBodyN = Add(forceBodyN, normalBody);
                momentBodyNm = Add(momentBodyNm, Cross(acOffset, normalBody));
            }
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

    internal static OrdnanceState StepGuided(
        OrdnanceSetup setup,
        in OrdnanceState state,
        in OrdnanceGuidanceState guidanceState,
        in OrdnanceTrackEstimate track,
        double simTimeS,
        double dt,
        out OrdnanceGuidanceState nextGuidance)
    {
        OrdnanceNavState navState = default;
        GuidanceChannelBank channelBank = default;
        return StepGuided(setup, in state, in guidanceState, in track, simTimeS, dt, ref navState, ref channelBank, out nextGuidance);
    }

    internal static OrdnanceState StepGuided(
        OrdnanceSetup setup,
        in OrdnanceState state,
        in OrdnanceGuidanceState guidanceState,
        in OrdnanceTrackEstimate track,
        double simTimeS,
        double dt,
        ref OrdnanceNavState navState,
        ref GuidanceChannelBank channelBank,
        out OrdnanceGuidanceState nextGuidance)
    {
        OrdnanceDefinition definition = setup.Definition;
        OrdnanceGuidanceDefinition guidance = definition.Guidance
            ?? throw new InvalidOperationException("Guided ordnance step requires a guidance definition.");
        if (!definition.HasBatteryBudgetForStep(state.FlightTimeS, dt))
        {
            nextGuidance = guidanceState;
            return state;
        }

        bool analogRateLoop = guidance.GuidanceComputerKind == GuidanceComputerKind.AnalogRateLoop;
        NavSensorMask activeNavSensors = guidance.InstalledNavSensors & ~(NavSensorMask)guidanceState.JammedMask;
        bool hasVerticalReference = (activeNavSensors & NavSensorMask.VerticalReference) != 0;

        // Phase 4D-1 own-ship navigation update: free-running ImuIns accumulates super-linear
        // drift under Gnss jamming, while Gnss-aided ImuIns stays bounded. Only the digital
        // hybrid computer consumes the 4-slot target-observable bank and INS drift model.
        HybridGncEstimate hybrid = default;
        Vec3d navOwnPos = state.PositionM;
        if (!analogRateLoop)
        {
            if (navState.InstalledMask == NavSensorMask.None && guidance.InstalledNavSensors != NavSensorMask.None)
            {
                navState = OrdnanceNavState.CreateDefault(guidance.InstalledNavSensors);
            }
            else
            {
                navState.InstalledMask = guidance.InstalledNavSensors;
                navState.JammedMask = (NavSensorMask)guidanceState.JammedMask;
            }

            HybridGncKernel.StepNavState(ref navState, dt);
            navOwnPos = Add(state.PositionM, navState.InsDriftPositionM);

            // Refresh slot [0] Primary Seeker from the current target track. Seeker measurements
            // are relative to the true missile position; mapping them to Earth frame through the
            // drifted own-ship navigation estimate adds InsDriftPositionM, which cancels against
            // navOwnPos for locked terminal homing while degrading Earth-fixed midcourse baskets.
            if (track.Valid)
            {
                Vec3d trueRel = Subtract(track.PositionM, state.PositionM);
                Vec3d seekerLosDir = track.Kind == OrdnanceTrackKind.AngleRateOnly && Length(track.LosDirWorld) > 1e-9
                    ? NormalizeVec(track.LosDirWorld)
                    : NormalizeVec(trueRel);
                double losRateMag = Length(track.LosRateRadpsWorld);
                if (track.Kind == OrdnanceTrackKind.Cartesian3D)
                {
                    double rangeM = Length(trueRel);
                    double rangeVarM2 = 25.0 + (1e-4 * rangeM * rangeM);
                    channelBank[(int)GuidanceChannelSlot.PrimarySeeker] = new GuidanceChannelSample
                    {
                        Valid = true,
                        HasRange = true,
                        TargetPositionEstM = Add(track.PositionM, navState.InsDriftPositionM),
                        PositionVarM2 = rangeVarM2,
                        PositionCovM2 = Mat3x3.Diagonal(rangeVarM2),
                        LosDirWorld = seekerLosDir,
                        LosRateRadps = losRateMag,
                        LosRateRadpsWorld = IsFinite(track.LosRateRadpsWorld) ? track.LosRateRadpsWorld : default,
                        AngleVarRad2 = 1e-5,
                        TimeToGoS = track.EstimatedTimeToGoS,
                        TimestampS = simTimeS,
                    };
                }
                else
                {
                    channelBank[(int)GuidanceChannelSlot.PrimarySeeker] = new GuidanceChannelSample
                    {
                        Valid = true,
                        HasRange = false,
                        LosDirWorld = seekerLosDir,
                        LosRateRadps = losRateMag,
                        LosRateRadpsWorld = IsFinite(track.LosRateRadpsWorld) ? track.LosRateRadpsWorld : default,
                        AngleVarRad2 = 1e-5,
                        TimeToGoS = track.EstimatedTimeToGoS,
                        TimestampS = simTimeS,
                    };
                }

                if (track.EstimatedTimeToGoS > 0.0)
                {
                    channelBank[(int)GuidanceChannelSlot.AuxiliaryOpticalExpansion] = new GuidanceChannelSample
                    {
                        Valid = true,
                        TimeToGoS = track.EstimatedTimeToGoS,
                        TimestampS = simTimeS,
                        PrimaryDerived = true,
                    };
                }
                else if (channelBank[(int)GuidanceChannelSlot.AuxiliaryOpticalExpansion].PrimaryDerived)
                {
                    // The primary track no longer supplies a t_go; clear its stale value but
                    // preserve any caller-owned optical-expansion t_go in slot [3].
                    channelBank[(int)GuidanceChannelSlot.AuxiliaryOpticalExpansion] = default;
                }
            }
            else
            {
                // Primary seeker broke lock: clear the stale primary observable (and any
                // primary-derived auxiliary t_go) so fusion seamlessly falls back to surviving
                // secondary seeker / datalink channels plus caller-owned auxiliary t_go.
                channelBank[(int)GuidanceChannelSlot.PrimarySeeker] = default;
                if (channelBank[(int)GuidanceChannelSlot.AuxiliaryOpticalExpansion].PrimaryDerived)
                {
                    channelBank[(int)GuidanceChannelSlot.AuxiliaryOpticalExpansion] = default;
                }
            }

            hybrid = HybridGncKernel.FuseChannels(in channelBank);
        }

        AtmosphereSample air = setup.Atmosphere.Sample(state.PositionM, simTimeS);
        double pressurePa = air.DensityKgM3 * GasConstantAirJPerKgK * air.TemperatureK;

        double massKg = definition.EvaluateMassKg(state.FlightTimeS);
        double massRatio = massKg / definition.LaunchMassKg;
        double ixx = definition.AxialInertiaKgM2 * massRatio;
        double iyy = definition.TransverseInertiaKgM2 * massRatio;

        double thrustN = definition.EvaluateThrustN(state.FlightTimeS, pressurePa);
        Vec3d velRelWorld = Subtract(state.VelocityMps, air.WindMps);
        Vec3d velRelBody = FrameRotation.Rotate(FrameRotation.Inverse(state.BodyToWorld), velRelWorld);
        double speed = Length(velRelBody);
        double qBar = 0.5 * air.DensityKgM3 * speed * speed;

        double cmdRatePitch = guidanceState.CmdRatePitchRadps;
        double cmdRateYaw = guidanceState.CmdRateYawRadps;
        bool hobsLatched = guidanceState.HobsLatched;
        double elapsed = guidanceState.GuidanceElapsedS + dt;

        if (track.Kind is not (OrdnanceTrackKind.Cartesian3D or OrdnanceTrackKind.AngleRateOnly))
        {
            throw new InvalidOperationException("Unknown ordnance track kind.");
        }

        bool angleRateOnly = track.Kind == OrdnanceTrackKind.AngleRateOnly;
        Vec3d filteredLosRate = guidanceState.AnalogFilteredLosRateWorld;
        bool filterInitialized = guidanceState.AnalogLosRateFilterInitialized;
        double tGo = double.PositiveInfinity;
        Vec3d los = default;
        double range = 0;
        Vec3d relVel = default;
        double closingSpeed = 0;
        Vec3d losDir = default;
        bool hasHybridTrack = !analogRateLoop && hybrid.Valid;
        bool useHybridCartesian = hasHybridTrack && hybrid.HasValidRangePrior;
        if (!analogRateLoop && !track.Valid && !hasHybridTrack)
        {
            filterInitialized = false;
            filteredLosRate = default;
        }
        else if (!analogRateLoop && hasHybridTrack)
        {
            if (useHybridCartesian)
            {
                angleRateOnly = false;
                if (track.Valid && track.Kind == OrdnanceTrackKind.Cartesian3D &&
                    channelBank[(int)GuidanceChannelSlot.SecondarySeeker].Valid == false &&
                    channelBank[(int)GuidanceChannelSlot.MidcourseDatalink].Valid == false)
                {
                    // Locked terminal homing on the onboard primary seeker: use the true relative
                    // measurement directly so absolute INS position drift cancels exactly.
                    los = Subtract(track.PositionM, state.PositionM);
                }
                else
                {
                    // Earth-frame fusion: own-ship navigation drift shifts navOwnPos, so an
                    // Earth-fixed midcourse/LOAL basket degrades relative LOS by -InsDriftPositionM.
                    los = Subtract(hybrid.FusedPositionM, navOwnPos);
                }

                range = Length(los);
                if (range > 1e-6)
                {
                    relVel = Subtract(track.VelocityMps, state.VelocityMps);
                    closingSpeed = -Dot(los, relVel) / range;
                    if (closingSpeed > 1.0)
                    {
                        tGo = range / closingSpeed;
                    }
                    else if (track.Valid && track.ClosingSpeedMps > 0.0)
                    {
                        closingSpeed = track.ClosingSpeedMps;
                        tGo = range / closingSpeed;
                    }
                }

                // Fused auxiliary optical-expansion t_go (slot [3]) is consumed whenever
                // valid: it drives terminal-vs-midcourse update cadence and is the fallback
                // when geometric/track closure is unavailable (e.g. secondary/datalink only).
                if (double.IsFinite(hybrid.TimeToGoS) && hybrid.TimeToGoS > 0.0)
                {
                    tGo = hybrid.TimeToGoS;
                }
            }
            else
            {
                // Bearing-only launch/fusion: HasValidRangePrior == false, so the computer stays
                // in angular LOS-rate estimation + ImuIns decoupling/coast and never fabricates
                // a 3D Cartesian range prior.
                angleRateOnly = true;
                losDir = Length(hybrid.LosDirWorld) > 1e-9 ? hybrid.LosDirWorld : track.LosDirWorld;
                closingSpeed = track.Valid ? track.ClosingSpeedMps : 0.0;
                if (double.IsFinite(hybrid.TimeToGoS) && hybrid.TimeToGoS > 0.0)
                {
                    tGo = hybrid.TimeToGoS;
                }
            }
        }
        else if (track.Valid)
        {
            if (angleRateOnly)
            {
                // Range-free guidance consumes only the seeker's angle/rate fields.
                // It must not reconstruct range, relative velocity, or t_go from own state.
                losDir = track.LosDirWorld;
                closingSpeed = track.ClosingSpeedMps;
                if (analogRateLoop && track.Valid && guidance.GuidanceLaw != OrdnanceGuidanceLaw.PurePursuit)
                {
                    // Single-channel analog rate loop: first-order lag on the demodulated LOS rate.
                    double alpha = dt / (AnalogLosRateLagTauS + dt);
                    if (!filterInitialized)
                    {
                        filteredLosRate = track.LosRateRadpsWorld;
                        filterInitialized = true;
                    }
                    else
                    {
                        filteredLosRate = Add(
                            Scale(filteredLosRate, 1.0 - alpha),
                            Scale(track.LosRateRadpsWorld, alpha));
                    }
                }
            }
            else
            {
                los = Subtract(track.PositionM, state.PositionM);
                range = Length(los);
                if (range > 1e-6)
                {
                    relVel = Subtract(track.VelocityMps, state.VelocityMps);
                    closingSpeed = -Dot(los, relVel) / range;
                    if (closingSpeed > 1.0)
                    {
                        tGo = range / closingSpeed;
                    }
                }
            }
        }
        else
        {
            // A dropped/temporarily invalid seeker track must re-seed the analog lag filter on
            // the next valid track sample instead of blending fresh LOS rate into stale memory.
            filterInitialized = false;
            filteredLosRate = default;
        }

        double activeHz = guidance.GuidanceLaw == OrdnanceGuidanceLaw.PurePursuit || angleRateOnly
            ? guidance.TerminalHz
            : tGo < 2.0 ? guidance.TerminalHz : guidance.MidcourseHz;
        bool continuousClock = activeHz == 0.0;
        double periodS = continuousClock ? 0.0 : 1.0 / activeHz;

        if (!guidanceState.GuidanceInitialized || continuousClock || elapsed + 1e-12 >= periodS)
        {
            if (continuousClock)
            {
                elapsed = 0.0;
            }
            else if (guidanceState.GuidanceInitialized)
            {
                double periods = Math.Floor((elapsed + 1e-12) / periodS);
                elapsed = Math.Max(0.0, elapsed - periods * periodS);
            }
            else
            {
                elapsed = 0.0;
            }

            if ((!track.Valid && !hasHybridTrack) || (!angleRateOnly && range <= 1e-6))
            {
                cmdRatePitch = 0;
                cmdRateYaw = 0;
            }
            else
            {
                if (!angleRateOnly)
                {
                    losDir = Scale(los, 1.0 / range);
                }

                Vec3d forwardWorld = FrameRotation.Rotate(state.BodyToWorld, new Vec3d(1, 0, 0));
                double cosObs = Math.Clamp(Dot(forwardWorld, losDir), -1.0, 1.0);
                double thetaObs = Math.Acos(cosObs);

                bool runGuidanceLaw = false;
                if (guidance.HandoffMode == OrdnanceHandoffMode.LoblFovOnly)
                {
                    if (thetaObs > guidance.HandoffConeRad)
                    {
                        cmdRatePitch = 0;
                        cmdRateYaw = 0;
                    }
                    else
                    {
                        runGuidanceLaw = true;
                    }
                }
                else
                {
                    double closingForHandoff = closingSpeed;
                    if (angleRateOnly)
                    {
                        closingForHandoff = EffectiveAngleRateClosingSpeed(in track, guidance);
                    }
                    else if (guidance.GuidanceLaw == OrdnanceGuidanceLaw.AngleOnlyPn && closingSpeed <= 0.0)
                    {
                        closingForHandoff = guidance.NominalClosingSpeedMps;
                    }

                    double handoffAngle = Math.Min(guidance.HandoffConeRad, guidance.MaxAoaRad);
                    double minClosureForHandoff = speed > 1.0 ? speed * Math.Cos(handoffAngle) : 0.0;
                    hobsLatched = hobsLatched ||
                        (thetaObs <= guidance.HandoffConeRad && closingForHandoff > minClosureForHandoff);

                    if (!hobsLatched)
                    {
                        Vec3d turnAxisWorld = Cross(forwardWorld, losDir);
                        double axisLen = Length(turnAxisWorld);
                        Vec3d turnAxisBody = axisLen > 1e-6
                            ? FrameRotation.Rotate(FrameRotation.Inverse(state.BodyToWorld), Scale(turnAxisWorld, 1.0 / axisLen))
                            : new Vec3d(0, 0, 1);

                        double turnRate = Math.Min(guidance.MaxRateRadps, guidance.AoaKp * thetaObs);
                        cmdRatePitch = Math.Clamp(turnAxisBody.Y * turnRate, -guidance.MaxRateRadps, guidance.MaxRateRadps);
                        cmdRateYaw = Math.Clamp(turnAxisBody.Z * turnRate, -guidance.MaxRateRadps, guidance.MaxRateRadps);
                    }
                    else
                    {
                        runGuidanceLaw = true;
                    }
                }

                if (runGuidanceLaw && guidance.GuidanceLaw == OrdnanceGuidanceLaw.PurePursuit)
                {
                    Vec3d turnAxisWorld = Cross(forwardWorld, losDir);
                    double axisLen = Length(turnAxisWorld);
                    Vec3d turnAxisBody = axisLen > 1e-6
                        ? FrameRotation.Rotate(FrameRotation.Inverse(state.BodyToWorld), Scale(turnAxisWorld, 1.0 / axisLen))
                        : new Vec3d(0, 0, 1);

                    double turnRate = Math.Min(guidance.MaxRateRadps, guidance.AoaKp * thetaObs);
                    cmdRatePitch = Math.Clamp(turnAxisBody.Y * turnRate, -guidance.MaxRateRadps, guidance.MaxRateRadps);
                    cmdRateYaw = Math.Clamp(turnAxisBody.Z * turnRate, -guidance.MaxRateRadps, guidance.MaxRateRadps);
                }
                else if (runGuidanceLaw)
                {
                    bool hasAccelerationCommand = true;
                    Vec3d accelCmdWorld;
                    if (guidance.GuidanceLaw == OrdnanceGuidanceLaw.PnApn && !angleRateOnly)
                    {
                        if (closingSpeed <= 0.0)
                        {
                            // Post-CPA: disable PN/APN and gravity compensation so missed ordnance coasts ballistically.
                            cmdRatePitch = 0;
                            cmdRateYaw = 0;
                            hasAccelerationCommand = false;
                            accelCmdWorld = default;
                        }
                        else
                        {
                            Vec3d omegaLos = Scale(Cross(los, relVel), 1.0 / (range * range));
                            Vec3d accelPn = Scale(Cross(omegaLos, losDir), guidance.PnGain * closingSpeed);
                            Vec3d targetAccelPerp = Subtract(
                                track.AccelerationMps2,
                                Scale(losDir, Dot(track.AccelerationMps2, losDir)));
                            accelCmdWorld = Add(accelPn, Scale(targetAccelPerp, guidance.ApnGain));
                            if (hasVerticalReference)
                            {
                                accelCmdWorld = Add(accelCmdWorld, new Vec3d(0, 0, GravityMps2));
                            }
                        }
                    }
                    else
                    {
                        double pnClosingSpeed = angleRateOnly
                            ? EffectiveAngleRateClosingSpeed(in track, guidance)
                            : (closingSpeed > 0.0 ? closingSpeed : guidance.NominalClosingSpeedMps);
                        if (pnClosingSpeed <= 0.0)
                        {
                            if (angleRateOnly && track.Valid)
                            {
                                throw new InvalidOperationException(
                                    "Angle-only PN guidance requires a positive measured or nominal closing speed.");
                            }

                            // Bearing-only fallback from a surviving channel ([1]/[2]) has no
                            // primary track closure and may have no nominal closure configured.
                            // Coast with zero command instead of throwing on the missing gain.
                            cmdRatePitch = 0;
                            cmdRateYaw = 0;
                            hasAccelerationCommand = false;
                            accelCmdWorld = default;
                        }
                        else
                        {
                            Vec3d omegaLos = angleRateOnly
                                ? (analogRateLoop && filterInitialized
                                    ? filteredLosRate
                                    : (hasHybridTrack ? hybrid.LosRateRadpsWorld : track.LosRateRadpsWorld))
                                : Scale(Cross(los, relVel), 1.0 / (range * range));
                            Vec3d accelPn = Scale(Cross(omegaLos, losDir), guidance.PnGain * pnClosingSpeed);
                            accelCmdWorld = !hasVerticalReference
                                ? accelPn
                                : Add(accelPn, new Vec3d(0, 0, GravityMps2));
                        }
                    }

                    if (hasAccelerationCommand)
                    {
                        Vec3d accelCmdBody = FrameRotation.Rotate(
                            FrameRotation.Inverse(state.BodyToWorld),
                            accelCmdWorld);
                        double latMag = Math.Sqrt((accelCmdBody.Y * accelCmdBody.Y) + (accelCmdBody.Z * accelCmdBody.Z));
                        double accelY = accelCmdBody.Y;
                        double accelZ = accelCmdBody.Z;
                        if (latMag > guidance.MaxAccelMps2)
                        {
                            double scale = guidance.MaxAccelMps2 / latMag;
                            accelY *= scale;
                            accelZ *= scale;
                        }

                        double accelPerRad = Math.Max(
                            ((qBar * definition.ReferenceAreaM2 * guidance.CnAlphaPerRad) + thrustN) / massKg,
                            1.0);
                        double alphaZCmd = Math.Clamp(-accelZ / accelPerRad, -guidance.MaxAoaRad, guidance.MaxAoaRad);
                        double alphaYCmd = Math.Clamp(-accelY / accelPerRad, -guidance.MaxAoaRad, guidance.MaxAoaRad);

                        double uRef = Math.Max(Math.Abs(velRelBody.X), 1.0);
                        double alphaZ = speed > 1e-3 ? Math.Atan2(velRelBody.Z, uRef) : 0.0;
                        double alphaY = speed > 1e-3 ? Math.Atan2(velRelBody.Y, uRef) : 0.0;

                        cmdRatePitch = Math.Clamp(
                            guidance.AoaKp * (alphaZCmd - alphaZ),
                            -guidance.MaxRateRadps,
                            guidance.MaxRateRadps);
                        cmdRateYaw = Math.Clamp(
                            -guidance.AoaKp * (alphaYCmd - alphaY),
                            -guidance.MaxRateRadps,
                            guidance.MaxRateRadps);
                    }
                }
            }
        }

        Vec3d normalBody = default;
        Vec3d normalMoment = default;
        Vec3d dragMoment = default;
        double cnBodyY = 0;
        double cnBodyZ = 0;
        double cd0 = 0;
        if (speed > 0)
        {
            double mach = speed / air.SpeedOfSoundMps;
            cd0 = definition.EvaluateCdUnchecked(mach);

            double vPerp = Math.Sqrt(velRelBody.Y * velRelBody.Y + velRelBody.Z * velRelBody.Z);
            double sinAlpha = Math.Clamp(vPerp / speed, 0.0, 1.0);
            double cnBody = guidance.CnMax * Math.Tanh(guidance.CnAlphaPerRad * sinAlpha / guidance.CnMax);
            cnBodyY = vPerp > 1e-12 ? -cnBody * (velRelBody.Y / vPerp) : 0.0;
            cnBodyZ = vPerp > 1e-12 ? -cnBody * (velRelBody.Z / vPerp) : 0.0;
            normalBody = Scale(new Vec3d(0, cnBodyY, cnBodyZ), qBar * definition.ReferenceAreaM2);
            normalMoment = Cross(new Vec3d(-definition.DistFromCmToStabM, 0, 0), normalBody);

            double baseDragMag = qBar * definition.ReferenceAreaM2 * definition.CxK * cd0;
            Vec3d baseDragBody = Scale(velRelBody, -baseDragMag / speed);
            dragMoment = Cross(new Vec3d(-definition.DistFromCmToStabM, 0, 0), baseDragBody);
        }

        double errQ = cmdRatePitch - state.BodyRatesRadps.Y;
        double errR = cmdRateYaw - state.BodyRatesRadps.Z;
        // Include aerodynamic trim feedforward so fins/TVC balance weathercock restoring torque at commanded AoA.
        double desiredMomentY = iyy * guidance.RateKp * errQ - (normalMoment.Y + dragMoment.Y);
        double desiredMomentZ = iyy * guidance.RateKp * errR - (normalMoment.Z + dragMoment.Z);

        // Only actuators that are actually enabled may contribute to the shared
        // authority denominator. A zero throw limit means that actuator is absent
        // even if its geometric arm (or inert fin coefficients) remain nonzero.
        // Optional hinge-moment derating (FinHingeQRefPa > 0) scales the available
        // fin deflection and deflection rate by 1 / (1 + qBar / qRef); qBar is the
        // local dynamic pressure from the wind-relative speed computed above.
        // qRef == 0 keeps the original arithmetic and trajectory bit-identical.
        bool finDerated = guidance.FinHingeQRefPa > 0.0;
        double finMaxRadEff = guidance.FinMaxRad;
        double finRateRadpsEff = guidance.FinRateRadps;
        if (finDerated)
        {
            double finHingeScale = 1.0 / (1.0 + (qBar / guidance.FinHingeQRefPa));
            finMaxRadEff = guidance.FinMaxRad * finHingeScale;
            finRateRadpsEff = guidance.FinRateRadps * finHingeScale;
        }

        double finAuth = finMaxRadEff > 0.0
            ? qBar * definition.ReferenceAreaM2 * guidance.FinCnPerRad * guidance.FinArmM
            : 0.0;
        double tvcAuth = guidance.TvcMaxRad > 0.0 && thrustN > 0.0 ? thrustN * guidance.TvcArmM : 0.0;
        double totalAuth = finAuth + tvcAuth;

        double finPitchTarget = 0;
        double finYawTarget = 0;
        double tvcPitchTarget = 0;
        double tvcYawTarget = 0;
        if (totalAuth > 1e-6)
        {
            if (finMaxRadEff > 0.0)
            {
                finPitchTarget = Math.Clamp(desiredMomentY / totalAuth, -finMaxRadEff, finMaxRadEff);
                finYawTarget = Math.Clamp(desiredMomentZ / totalAuth, -finMaxRadEff, finMaxRadEff);
            }

            if (thrustN > 0 && guidance.TvcMaxRad > 0)
            {
                tvcPitchTarget = Math.Clamp(desiredMomentY / totalAuth, -guidance.TvcMaxRad, guidance.TvcMaxRad);
                tvcYawTarget = Math.Clamp(desiredMomentZ / totalAuth, -guidance.TvcMaxRad, guidance.TvcMaxRad);
            }
        }

        double finPitch = Slew(guidanceState.FinPitchRad, finPitchTarget, finRateRadpsEff * dt, finMaxRadEff);
        double finYaw = Slew(guidanceState.FinYawRad, finYawTarget, finRateRadpsEff * dt, finMaxRadEff);
        if (finDerated)
        {
            // Four fins share one radial deflection budget: clamp the (pitch, yaw)
            // vector magnitude continuously to the derated maximum while preserving direction.
            double finAngle = Math.Sqrt(finPitch * finPitch + finYaw * finYaw);
            if (finAngle > finMaxRadEff && finAngle > 0.0)
            {
                double finScale = finMaxRadEff / finAngle;
                finPitch *= finScale;
                finYaw *= finScale;
            }
        }

        double tvcPitch = Slew(guidanceState.TvcPitchRad, tvcPitchTarget, guidance.TvcRateRadps * dt, guidance.TvcMaxRad);
        double tvcYaw = Slew(guidanceState.TvcYawRad, tvcYawTarget, guidance.TvcRateRadps * dt, guidance.TvcMaxRad);
        double tvcAngle = Math.Sqrt(tvcPitch * tvcPitch + tvcYaw * tvcYaw);
        if (tvcAngle > guidance.TvcMaxRad && tvcAngle > 0)
        {
            double tvcScale = guidance.TvcMaxRad / tvcAngle;
            tvcPitch *= tvcScale;
            tvcYaw *= tvcScale;
            tvcAngle = guidance.TvcMaxRad;
        }

        Vec3d forceBodyN = default;
        Vec3d momentBodyNm = default;

        if (thrustN > 0)
        {
            double sinFactor = tvcAngle > 1e-9 ? Math.Sin(tvcAngle) / tvcAngle : 1.0;

            var thrustBody = new Vec3d(
                thrustN * Math.Cos(tvcAngle),
                -thrustN * tvcYaw * sinFactor,
                thrustN * tvcPitch * sinFactor);
            forceBodyN = Add(forceBodyN, thrustBody);
            momentBodyNm = Add(momentBodyNm, Cross(new Vec3d(-guidance.TvcArmM, 0, 0), thrustBody));
        }

        if (speed > 0)
        {
            double cnFinY = -guidance.FinCnPerRad * finYaw;
            double cnFinZ = guidance.FinCnPerRad * finPitch;
            Vec3d finBody = Scale(new Vec3d(0, cnFinY, cnFinZ), qBar * definition.ReferenceAreaM2);
            Vec3d finMoment = Cross(new Vec3d(-guidance.FinArmM, 0, 0), finBody);

            double cnTotalY = cnBodyY + cnFinY;
            double cnTotalZ = cnBodyZ + cnFinZ;
            double cnTotalSq = cnTotalY * cnTotalY + cnTotalZ * cnTotalZ;
            double cdTotal = definition.CxK * cd0 + guidance.InducedDragK * cnTotalSq;
            double dragMag = qBar * definition.ReferenceAreaM2 * cdTotal;
            Vec3d dragBody = Scale(velRelBody, -dragMag / speed);
            Vec3d totalDragMoment = Cross(new Vec3d(-definition.DistFromCmToStabM, 0, 0), dragBody);

            double dampFactor = -0.5 * air.DensityKgM3 * speed *
                definition.ReferenceAreaM2 * definition.ReferenceLengthM * definition.ReferenceLengthM;
            var dampMoment = new Vec3d(
                dampFactor * definition.WdK.X * state.BodyRatesRadps.X,
                dampFactor * definition.WdK.Y * state.BodyRatesRadps.Y,
                dampFactor * definition.WdK.Z * state.BodyRatesRadps.Z);

            forceBodyN = Add(forceBodyN, Add(normalBody, Add(finBody, dragBody)));
            momentBodyNm = Add(momentBodyNm, Add(normalMoment, Add(finMoment, Add(totalDragMoment, dampMoment))));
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
        nextGuidance = new OrdnanceGuidanceState(
            finPitch, finYaw, tvcPitch, tvcYaw,
            elapsed, cmdRatePitch, cmdRateYaw,
            GuidanceInitialized: true,
            HobsLatched: hobsLatched,
            AnalogLosRateFilterInitialized: filterInitialized,
            AnalogFilteredLosRateWorld: filteredLosRate,
            ActiveNavSensors: activeNavSensors,
            JammedMask: guidanceState.JammedMask);

        if (!IsFinite(next) || !double.IsFinite(halfAngle) ||
            !double.IsFinite(finPitch) || !double.IsFinite(finYaw) ||
            !double.IsFinite(tvcPitch) || !double.IsFinite(tvcYaw) ||
            !double.IsFinite(elapsed) || !double.IsFinite(cmdRatePitch) || !double.IsFinite(cmdRateYaw) ||
            !IsFinite(filteredLosRate))
        {
            throw new InvalidOperationException("The guided ordnance tick produced a nonfinite state.");
        }

        return next;
    }

    internal static void ValidateTrackInput(
        in OrdnanceTrackEstimate track,
        OrdnanceGuidanceDefinition? guidance = null)
    {
        if (track.Kind is not (OrdnanceTrackKind.Cartesian3D or OrdnanceTrackKind.AngleRateOnly))
        {
            throw new ArgumentOutOfRangeException(nameof(track), "Unknown ordnance track kind.");
        }

        if (track.ClosingSpeedSource is not (ClosingSpeedSource.None or ClosingSpeedSource.MeasuredDoppler or
            ClosingSpeedSource.NominalConstant or ClosingSpeedSource.InsOrOpticalExpansion))
        {
            throw new ArgumentOutOfRangeException(nameof(track), "Unknown closing speed source.");
        }

        if (!track.Valid)
        {
            return;
        }

        if (track.Kind == OrdnanceTrackKind.Cartesian3D)
        {
            if (!IsFinite(track.PositionM) || !IsFinite(track.VelocityMps) || !IsFinite(track.AccelerationMps2))
            {
                throw new ArgumentOutOfRangeException(nameof(track), "Valid ordnance track estimates must be finite.");
            }

            return;
        }

        if (!IsFinite(track.LosDirWorld) || !IsFinite(track.LosRateRadpsWorld) ||
            !double.IsFinite(track.ClosingSpeedMps) || !double.IsFinite(track.EstimatedTimeToGoS) ||
            track.EstimatedTimeToGoS < 0.0)
        {
            throw new ArgumentOutOfRangeException(
                nameof(track),
                "Valid angle-rate ordnance track estimates must be finite.");
        }

        double normSq = (track.LosDirWorld.X * track.LosDirWorld.X) +
            (track.LosDirWorld.Y * track.LosDirWorld.Y) +
            (track.LosDirWorld.Z * track.LosDirWorld.Z);
        if (!double.IsFinite(normSq) || Math.Abs(normSq - 1.0) > 1e-6)
        {
            throw new ArgumentOutOfRangeException(
                nameof(track),
                "Valid angle-rate ordnance track LOS direction must be a unit vector.");
        }

        if (!AngleRateTrackHasUsablePnClosure(in track, guidance))
        {
            throw new ArgumentOutOfRangeException(
                nameof(track),
                "Angle-rate PN guidance requires a positive measured or nominal closing speed.");
        }
    }

    /// <summary>
    /// True when an angle-rate track can be consumed by its guidance law without
    /// violating the PN closure contract: non-PN laws (for example PurePursuit)
    /// need no closing speed, and PN-like laws need either positive measured
    /// closure from the track or a positive configured nominal fallback.
    /// </summary>
    internal static bool AngleRateTrackHasUsablePnClosure(
        in OrdnanceTrackEstimate track,
        OrdnanceGuidanceDefinition? guidance)
    {
        if (track.Kind != OrdnanceTrackKind.AngleRateOnly || guidance is null ||
            guidance.GuidanceLaw == OrdnanceGuidanceLaw.PurePursuit)
        {
            return true;
        }

        return EffectiveAngleRateClosingSpeed(in track, guidance) > 0.0;
    }

    /// <summary>
    /// Resolves the closing speed consumed by an angle-rate PN law from the track's declared
    /// provenance. <see cref="ClosingSpeedSource.NominalConstant"/> always uses the configured
    /// nominal speed (passive IR has no Doppler); measured/legacy sources use positive measured
    /// closure with the nominal value as fallback.
    /// </summary>
    internal static double EffectiveAngleRateClosingSpeed(
        in OrdnanceTrackEstimate track,
        OrdnanceGuidanceDefinition guidance)
    {
        if (track.ClosingSpeedSource == ClosingSpeedSource.NominalConstant)
        {
            return guidance.NominalClosingSpeedMps;
        }

        return track.ClosingSpeedMps > 0.0 ? track.ClosingSpeedMps : guidance.NominalClosingSpeedMps;
    }

    private static double Slew(double current, double target, double maxStep, double limit)
    {
        double clampedTarget = Math.Clamp(target, -limit, limit);
        double delta = clampedTarget - current;
        if (delta > maxStep)
        {
            return Math.Clamp(current + maxStep, -limit, limit);
        }

        if (delta < -maxStep)
        {
            return Math.Clamp(current - maxStep, -limit, limit);
        }

        return clampedTarget;
    }

    private static double Dot(Vec3d a, Vec3d b) => a.X * b.X + a.Y * b.Y + a.Z * b.Z;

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

    private static Vec3d NormalizeVec(Vec3d v)
    {
        double len = Length(v);
        return len > 1e-12 ? Scale(v, 1.0 / len) : default;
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
