using System;
using System.Buffers.Binary;
using System.IO;
using System.Security.Cryptography;
using System.Text;
using SimCore.Contracts;

namespace SimCore;

[Flags]
public enum SubsystemKills : uint
{
    None = 0,
    AirframeDestroyed = 1 << 0,
    EngineFailed = 1 << 1,
    RadarOffline = 1 << 2,
    EwOffline = 1 << 3,
    PilotIncapacitated = 1 << 4
}

public readonly record struct WarheadParameters(
    double ArmingDelayS,
    double ProximityRadiusM,
    double FragConeHalfAngleRad,
    double FragMassKg,
    double LethalEnergyThresholdJ,
    double TargetRadiusM);

public readonly record struct SweptCpaResult(
    double FractionS,
    double FlightTimeS,
    double MissDistanceM,
    Vec3d WeaponCpaM,
    Vec3d TargetCpaM);

public readonly record struct LethalityOutcome(
    bool Armed,
    bool Detonated,
    SweptCpaResult Cpa,
    double FragDensityPerM2,
    double DepositedEnergyJ,
    SubsystemKills Kills);

public static class TerminalLethality
{
    /// <summary>Default explosive fragment ejection speed relative to the weapon body (m/s).</summary>
    public const double DefaultFragEjectionVelocityMps = 1800.0;

    public static SweptCpaResult ComputeSweptCpa(
        Vec3d weaponStartM,
        Vec3d weaponEndM,
        Vec3d targetStartM,
        Vec3d targetEndM,
        double flightTimeStartS,
        double dt)
    {
        RequireFinite(weaponStartM, nameof(weaponStartM));
        RequireFinite(weaponEndM, nameof(weaponEndM));
        RequireFinite(targetStartM, nameof(targetStartM));
        RequireFinite(targetEndM, nameof(targetEndM));
        if (!double.IsFinite(flightTimeStartS) || flightTimeStartS < 0)
        {
            throw new ArgumentOutOfRangeException(nameof(flightTimeStartS));
        }

        if (!double.IsFinite(dt) || dt <= 0)
        {
            throw new ArgumentOutOfRangeException(nameof(dt));
        }

        Vec3d r0 = Subtract(weaponStartM, targetStartM);
        Vec3d dWeapon = Subtract(weaponEndM, weaponStartM);
        Vec3d dTarget = Subtract(targetEndM, targetStartM);
        Vec3d dRel = Subtract(dWeapon, dTarget);

        double denom = Dot(dRel, dRel);
        double s = denom > 1e-18 ? Math.Clamp(SimMath.SafeDiv(-Dot(r0, dRel), denom, 0.0), 0.0, 1.0) : 0.0;

        Vec3d wCpa = Add(weaponStartM, Scale(dWeapon, s));
        Vec3d tCpa = Add(targetStartM, Scale(dTarget, s));
        double miss = Length(Subtract(tCpa, wCpa));

        return new SweptCpaResult(s, flightTimeStartS + s * dt, miss, wCpa, tCpa);
    }

    public static LethalityOutcome Evaluate(
        in WarheadParameters warhead,
        Vec3d weaponStartM,
        Vec3d weaponEndM,
        Vec3d weaponForwardWorld,
        Vec3d targetStartM,
        Vec3d targetEndM,
        double flightTimeStartS,
        double dt,
        double closingSpeedMps,
        ref Xoroshiro128Plus rng)
    {
        ValidateWarhead(in warhead);
        RequireFinite(weaponForwardWorld, nameof(weaponForwardWorld));
        if (Length(weaponForwardWorld) <= 0)
        {
            throw new ArgumentOutOfRangeException(nameof(weaponForwardWorld));
        }

        if (!double.IsFinite(closingSpeedMps) || closingSpeedMps < 0)
        {
            throw new ArgumentOutOfRangeException(nameof(closingSpeedMps));
        }

        SweptCpaResult cpa = ComputeSweptCpa(weaponStartM, weaponEndM, targetStartM, targetEndM, flightTimeStartS, dt);
        bool armed = cpa.FlightTimeS >= warhead.ArmingDelayS;
        bool directHit = cpa.MissDistanceM <= warhead.TargetRadiusM;
        // Contact fuzes (ProximityRadiusM == 0) and kinetic hit-to-kill warheads (FragMassKg == 0)
        // trigger only on a direct hit (miss <= TargetRadiusM). A positive proximity radius keeps
        // the legacy proximity trigger, which must wait for true CPA (s* < 1) rather than firing
        // prematurely on an approaching tick endpoint.
        bool kineticOnly = warhead.FragMassKg == 0.0;
        bool contactOnly = warhead.ProximityRadiusM == 0.0 || kineticOnly;
        bool fuzeTriggered = directHit || (!contactOnly && cpa.MissDistanceM <= warhead.ProximityRadiusM);
        if (!armed || !fuzeTriggered || (!directHit && cpa.FractionS >= 1.0 - 1e-12))
        {
            return new LethalityOutcome(armed, false, cpa, 0.0, 0.0, SubsystemKills.None);
        }

        // Linear-segment body/target velocities over this tick give the relative
        // velocity at CPA (for an interior CPA it is perpendicular to the miss
        // vector, so tick-start radial closure is not the impact speed). Fall back
        // to the caller-supplied closing speed only when both segment slopes are
        // degenerate, preserving legacy stationary-endpoint API calls.
        Vec3d weaponVelMps = Scale(Subtract(weaponEndM, weaponStartM), 1.0 / dt);
        Vec3d targetVelMps = Scale(Subtract(targetEndM, targetStartM), 1.0 / dt);
        Vec3d relVelMps = Subtract(weaponVelMps, targetVelMps);
        double relSpeedMps = Length(relVelMps);
        Vec3d fwd = SimMath.SafeNormalize(weaponForwardWorld);
        if (relSpeedMps <= 1e-9)
        {
            relVelMps = Scale(fwd, closingSpeedMps);
            relSpeedMps = closingSpeedMps;
        }

        Vec3d toTarget = Subtract(cpa.TargetCpaM, cpa.WeaponCpaM);
        double rEff = Math.Max(cpa.MissDistanceM, 0.25);

        // Pure kinetic hit-to-kill: no blast/fragment charge. A direct body impact
        // destroys the target airframe without consuming fragment-damage RNG.
        if (kineticOnly)
        {
            return new LethalityOutcome(armed, true, cpa, 0.0, 0.0, SubsystemKills.AirframeDestroyed);
        }

        double coneFactor = 1.0;
        if (!directHit && cpa.MissDistanceM > 1e-6)
        {
            // In the target frame the radial ejection belt is swept forward by the
            // weapon's relative velocity: a fragment velocity is v_rel + v_frag.
            // The belt axis tilts forward from abeam by atan2(v_rel_forward, V_frag).
            double vRelFwd = Dot(relVelMps, fwd);
            double tiltRad = Math.Atan2(vRelFwd, DefaultFragEjectionVelocityMps);
            double beltAxisAngle = (Math.PI * 0.5) - tiltRad;

            // Lead-fuzed belt intersection along the pre-CPA linear approach segment
            // tau in [tauEntry, 0] inside the proximity-fuze sphere. When a head-on
            // target reaches perpendicular CPA (angle ~90 deg) slightly aft of the
            // swept belt axis, earlier detonation within ProximityRadiusM aligns the
            // belt with the target without widening FragConeHalfAngleRad.
            double tauDet = 0.0;
            Vec3d detVector = toTarget;
            double detRange = cpa.MissDistanceM;
            double angleCpa = SimMath.SafeAcos(Dot(fwd, SimMath.SafeNormalize(toTarget)));
            double radialOffset = Math.Abs(angleCpa - beltAxisAngle);

            if (!contactOnly && cpa.FractionS > 1e-12 && vRelFwd > 1e-6 && relSpeedMps > 1e-9 &&
                cpa.MissDistanceM < warhead.ProximityRadiusM && angleCpa > beltAxisAngle)
            {
                double maxLeadSq = (warhead.ProximityRadiusM * warhead.ProximityRadiusM) -
                    (cpa.MissDistanceM * cpa.MissDistanceM);
                double tauEntry = maxLeadSq > 0.0 ? -Math.Sqrt(maxLeadSq) / relSpeedMps : 0.0;
                // Enforce arming at the actual detonation instant (cpa.FlightTimeS + tauDet >= ArmingDelayS and >= 0).
                // Intentionally do NOT clamp to flightTimeStartS so small-FractionS passes still find the pre-boundary crossing.
                double tauMin = Math.Max(tauEntry, Math.Max(0.0, warhead.ArmingDelayS) - cpa.FlightTimeS);
                if (tauMin < 0.0)
                {
                    Vec3d entryVec = Subtract(toTarget, Scale(relVelMps, tauMin));
                    double entryRange = Length(entryVec);
                    double angleEntry = entryRange > 1e-9
                        ? SimMath.SafeAcos(Dot(fwd, Scale(entryVec, 1.0 / entryRange)))
                        : angleCpa;

                    if (angleEntry <= beltAxisAngle)
                    {
                        // Bracket [lo=tauMin, hi=0] straddles beltAxisAngle; bisect to exact alignment.
                        double lo = tauMin;
                        double hi = 0.0;
                        for (int iter = 0; iter < 24; iter++)
                        {
                            double mid = 0.5 * (lo + hi);
                            Vec3d midVec = Subtract(toTarget, Scale(relVelMps, mid));
                            double midRange = Length(midVec);
                            double midAngle = midRange > 1e-9
                                ? SimMath.SafeAcos(Dot(fwd, Scale(midVec, 1.0 / midRange)))
                                : angleCpa;
                            if (midAngle <= beltAxisAngle)
                            {
                                lo = mid;
                            }
                            else
                            {
                                hi = mid;
                            }
                        }

                        tauDet = 0.5 * (lo + hi);
                        detVector = Subtract(toTarget, Scale(relVelMps, tauDet));
                        detRange = Length(detVector);
                        radialOffset = detRange > 1e-9
                            ? Math.Abs(SimMath.SafeAcos(Dot(fwd, Scale(detVector, 1.0 / detRange))) - beltAxisAngle)
                            : radialOffset;
                    }
                    else if (Math.Abs(angleEntry - beltAxisAngle) < radialOffset)
                    {
                        // Best available lead point is right at proximity-sphere entry / arming boundary.
                        tauDet = tauMin;
                        detVector = entryVec;
                        detRange = entryRange;
                        radialOffset = Math.Abs(angleEntry - beltAxisAngle);
                    }
                }
            }

            if (radialOffset > warhead.FragConeHalfAngleRad)
            {
                return new LethalityOutcome(armed, false, cpa, 0.0, 0.0, SubsystemKills.None);
            }

            if (detRange > rEff)
            {
                rEff = detRange;
            }

            double normalized = SimMath.SafeDiv(radialOffset, warhead.FragConeHalfAngleRad, 1.0);
            coneFactor = SimMath.SafeCos(normalized * (Math.PI * 0.5));
        }

        double solidAngle = 4.0 * Math.PI * Math.Sin(warhead.FragConeHalfAngleRad);
        double areaAtRange = Math.Max(solidAngle * rEff * rEff, 1e-3);
        double fragDensity = SimMath.SafeDiv(warhead.FragMassKg * coneFactor, areaAtRange, 0.0);

        double targetArea = Math.PI * warhead.TargetRadiusM * warhead.TargetRadiusM;
        // Mean-square fragment speed relative to the target over the symmetric
        // annular belt: <|v_rel + V_frag f|^2> = |v_rel|^2 + V_frag^2.
        double fragSpeedSquared = (relSpeedMps * relSpeedMps) +
            (DefaultFragEjectionVelocityMps * DefaultFragEjectionVelocityMps);
        double depositedEnergyJ = 0.5 * fragDensity * targetArea * fragSpeedSquared;

        SubsystemKills kills = SubsystemKills.None;
        double ratio = SimMath.SafeDiv(depositedEnergyJ, warhead.LethalEnergyThresholdJ, 0.0);
        if (ratio >= 1.0)
        {
            kills |= SubsystemKills.AirframeDestroyed;
        }

        if (ratio >= 0.4)
        {
            double roll = (rng.NextUInt64() >> 11) * (1.0 / (1UL << 53));
            if (roll < Math.Min(1.0, ratio * 0.7))
            {
                kills |= SubsystemKills.EngineFailed;
            }

            double radarRoll = (rng.NextUInt64() >> 11) * (1.0 / (1UL << 53));
            if (radarRoll < Math.Min(1.0, ratio * 0.6))
            {
                kills |= SubsystemKills.RadarOffline;
            }

            double ewRoll = (rng.NextUInt64() >> 11) * (1.0 / (1UL << 53));
            if (ewRoll < Math.Min(1.0, ratio * 0.5))
            {
                kills |= SubsystemKills.EwOffline;
            }

            double pilotRoll = (rng.NextUInt64() >> 11) * (1.0 / (1UL << 53));
            if (pilotRoll < Math.Min(1.0, ratio * 0.45))
            {
                kills |= SubsystemKills.PilotIncapacitated;
            }
        }

        return new LethalityOutcome(armed, true, cpa, fragDensity, depositedEnergyJ, kills);
    }

    /// <summary>
    /// Advances the active-seeker lock dwell while the target is inside the finite acquisition
    /// range. Leaving the basket resets the dwell. Returns true once the seeker has been inside
    /// the basket continuously for at least <paramref name="lockTimeS"/> seconds (immediately for
    /// zero lock time); otherwise the datalink/INS cue remains the guidance source.
    /// </summary>
    internal static bool AdvanceSeekerLock(
        double rangeM,
        double acquisitionRangeM,
        double lockTimeS,
        double dt,
        ref double lockElapsedS)
    {
        bool insideBasket = !double.IsPositiveInfinity(acquisitionRangeM) && rangeM <= acquisitionRangeM;
        if (!insideBasket)
        {
            lockElapsedS = 0.0;
            return false;
        }

        if (lockTimeS <= 0.0)
        {
            lockElapsedS = 0.0;
            return true;
        }

        lockElapsedS += dt;
        return lockElapsedS + 1e-12 >= lockTimeS;
    }

    public static LethalityOutcome RunShot(
        ref SimWorld world,
        in WarheadParameters warhead,
        Vec3d targetPos,
        Vec3d targetVel,
        Vec3d targetAccel,
        int maxSteps,
        ref Xoroshiro128Plus rng,
        Stream? failureReplayStream = null,
        double trackLatencyS = 0.0,
        double seekerAcquisitionRangeM = double.PositiveInfinity,
        double seekerLockTimeS = 0.0)
    {
        ArgumentNullException.ThrowIfNull(world);
        ArgumentOutOfRangeException.ThrowIfNegativeOrZero(maxSteps);
        ValidateWarhead(in warhead);
        if (!double.IsFinite(trackLatencyS) || trackLatencyS < 0.0)
        {
            throw new ArgumentOutOfRangeException(nameof(trackLatencyS), "Track cue latency must be finite and nonnegative.");
        }

        if (double.IsNaN(seekerAcquisitionRangeM) || seekerAcquisitionRangeM <= 0.0)
        {
            throw new ArgumentOutOfRangeException(nameof(seekerAcquisitionRangeM), "Seeker acquisition range must be positive or +Infinity.");
        }

        if (!double.IsFinite(seekerLockTimeS) || seekerLockTimeS < 0.0)
        {
            throw new ArgumentOutOfRangeException(nameof(seekerLockTimeS), "Seeker lock time must be finite and nonnegative.");
        }

        double dt = world.Dt;
        double seekerLockElapsedS = 0.0;
        LethalityOutcome bestOutcome = default;
        OrdnanceState bestBefore = default;
        OrdnanceState bestAfter = default;
        Vec3d bestTargetStart = default;
        Vec3d bestTargetEnd = default;
        ulong bestTick = 0;
        ulong bestRngHash = 0;
        double bestMiss = double.PositiveInfinity;
        bool evaluatedAnyStep = false;

        for (int i = 0; i < maxSteps; i++)
        {
            if (world.HasOrdnanceBatteryExpired)
            {
                break;
            }

            evaluatedAnyStep = true;
            ulong tickBefore = world.Tick;
            OrdnanceState weaponBefore = world.OrdnanceState;
            Vec3d targetStart = targetPos;
            Vec3d velBefore = targetVel;
            if (world.HasGuidedOrdnance)
            {
                double rangeToTargetM = Length(Subtract(targetStart, weaponBefore.PositionM));
                bool seekerTrack = AdvanceSeekerLock(
                    rangeToTargetM, seekerAcquisitionRangeM, seekerLockTimeS, dt, ref seekerLockElapsedS);
                if (seekerTrack)
                {
                    // Inside the acquisition basket the active seeker supplies a current target track.
                    world.SetOrdnanceTrack(new OrdnanceTrackEstimate(true, targetStart, velBefore, targetAccel));
                }
                else
                {
                    double lagS = Math.Min(trackLatencyS, Math.Max(0.0, weaponBefore.FlightTimeS));
                    Vec3d trackPos = lagS > 0.0
                        ? Add(Subtract(targetStart, Scale(velBefore, lagS)), Scale(targetAccel, 0.5 * lagS * lagS))
                        : targetStart;
                    Vec3d trackVel = lagS > 0.0 ? Subtract(velBefore, Scale(targetAccel, lagS)) : velBefore;
                    world.SetOrdnanceTrack(new OrdnanceTrackEstimate(true, trackPos, trackVel, targetAccel));
                }
            }
            SimWorld.AdvanceSteps(ref world, default, 1, dt);
            OrdnanceState weaponAfter = world.OrdnanceState;

            Vec3d targetEnd = Add(targetStart, Add(Scale(velBefore, dt), Scale(targetAccel, 0.5 * dt * dt)));
            targetVel = Add(velBefore, Scale(targetAccel, dt));
            targetPos = targetEnd;

            Vec3d los = Subtract(targetStart, weaponBefore.PositionM);
            double range = Length(los);
            Vec3d relVel = Subtract(velBefore, weaponBefore.VelocityMps);
            double closingSpeed = range > 1e-6 ? Math.Max(-Dot(los, relVel) / range, 0.0) : 0.0;

            Vec3d weaponForward = FrameRotation.Rotate(weaponAfter.BodyToWorld, new Vec3d(1, 0, 0));
            ulong rngHashBefore = ComputeRngHash(in rng);
            LethalityOutcome outcome = Evaluate(
                in warhead,
                weaponBefore.PositionM,
                weaponAfter.PositionM,
                weaponForward,
                targetStart,
                targetEnd,
                weaponBefore.FlightTimeS,
                dt,
                closingSpeed,
                ref rng);

            if (outcome.Detonated)
            {
                return outcome;
            }

            if (outcome.Cpa.MissDistanceM < bestMiss)
            {
                bestMiss = outcome.Cpa.MissDistanceM;
                bestOutcome = outcome;
                bestBefore = weaponBefore;
                bestAfter = weaponAfter;
                bestTargetStart = targetStart;
                bestTargetEnd = targetEnd;
                bestTick = tickBefore;
                bestRngHash = rngHashBefore;
            }
        }

        if (!evaluatedAnyStep)
        {
            bestTick = world.Tick;
            bestRngHash = ComputeRngHash(in rng);
            bestBefore = world.OrdnanceState;
            bestAfter = bestBefore;
            bestTargetStart = targetPos;
            bestTargetEnd = targetPos;
            double missDistanceM = Length(Subtract(targetPos, bestBefore.PositionM));
            bestOutcome = new LethalityOutcome(
                Armed: false,
                Detonated: false,
                new SweptCpaResult(0.0, bestBefore.FlightTimeS, missDistanceM, bestBefore.PositionM, targetPos),
                FragDensityPerM2: 0.0,
                DepositedEnergyJ: 0.0,
                Kills: SubsystemKills.None);
        }

        if (failureReplayStream is not null)
        {
            WriteFailureReplay(
                failureReplayStream,
                world.ConfigSetHash,
                bestTick,
                dt,
                bestRngHash,
                in warhead,
                in bestOutcome,
                in bestBefore,
                in bestAfter,
                bestTargetStart,
                bestTargetEnd,
                ReadOnlySpan<CausalEvent>.Empty,
                !evaluatedAnyStep
                    ? "Ordnance battery expired before step"
                    : bestOutcome.Armed ? "Shot missed without detonation" : "Fuze unarmed at closest approach");
        }

        return bestOutcome;
    }

    public static LethalityOutcome EvaluateShotAndDumpOnFailure(
        in WarheadParameters warhead,
        in OrdnanceState weaponBefore,
        in OrdnanceState weaponAfter,
        Vec3d targetStartM,
        Vec3d targetEndM,
        double dt,
        double closingSpeedMps,
        ulong configSetHash,
        ulong tick,
        ref Xoroshiro128Plus rng,
        Stream? failureReplayStream)
    {
        ulong rngHashBefore = ComputeRngHash(in rng);
        Vec3d weaponForward = FrameRotation.Rotate(weaponAfter.BodyToWorld, new Vec3d(1, 0, 0));
        LethalityOutcome outcome = Evaluate(
            in warhead,
            weaponBefore.PositionM,
            weaponAfter.PositionM,
            weaponForward,
            targetStartM,
            targetEndM,
            weaponBefore.FlightTimeS,
            dt,
            closingSpeedMps,
            ref rng);

        if (!outcome.Detonated && failureReplayStream is not null)
        {
            WriteFailureReplay(
                failureReplayStream,
                configSetHash,
                tick,
                dt,
                rngHashBefore,
                in warhead,
                in outcome,
                in weaponBefore,
                in weaponAfter,
                targetStartM,
                targetEndM,
                ReadOnlySpan<CausalEvent>.Empty,
                outcome.Armed ? "Miss distance or cone exceeded" : "Fuze unarmed at CPA");
        }

        return outcome;
    }

    public static void WriteFailureReplay(
        Stream destination,
        ulong configSetHash,
        ulong tick,
        double dt,
        ulong rngStateHash,
        in WarheadParameters warhead,
        in LethalityOutcome outcome,
        in OrdnanceState weaponBefore,
        in OrdnanceState weaponAfter,
        Vec3d targetStartM,
        Vec3d targetEndM,
        ReadOnlySpan<CausalEvent> events,
        string reason)
    {
        ArgumentNullException.ThrowIfNull(destination);
        ReadOnlySpan<byte> magic = "SKYDWELL_REPLAY_V1"u8;
        destination.Write(magic);

        // Fixed header: 4*8 + 6*8 + 2*1 + 3*8 + 4 + 2*(14*8) + 6*8 + 4 = 386 bytes.
        Span<byte> header = stackalloc byte[386];
        int offset = 0;
        WriteUInt64(header, ref offset, configSetHash);
        WriteUInt64(header, ref offset, tick);
        WriteDouble(header, ref offset, dt);
        WriteUInt64(header, ref offset, rngStateHash);
        WriteDouble(header, ref offset, warhead.ArmingDelayS);
        WriteDouble(header, ref offset, warhead.ProximityRadiusM);
        WriteDouble(header, ref offset, warhead.FragConeHalfAngleRad);
        WriteDouble(header, ref offset, warhead.FragMassKg);
        WriteDouble(header, ref offset, warhead.LethalEnergyThresholdJ);
        WriteDouble(header, ref offset, warhead.TargetRadiusM);
        header[offset++] = outcome.Armed ? (byte)1 : (byte)0;
        header[offset++] = outcome.Detonated ? (byte)1 : (byte)0;
        WriteDouble(header, ref offset, outcome.Cpa.MissDistanceM);
        WriteDouble(header, ref offset, outcome.Cpa.FlightTimeS);
        WriteDouble(header, ref offset, outcome.DepositedEnergyJ);
        WriteUInt32(header, ref offset, (uint)outcome.Kills);
        WriteOrdnanceState(header, ref offset, in weaponBefore);
        WriteOrdnanceState(header, ref offset, in weaponAfter);
        WriteDouble(header, ref offset, targetStartM.X);
        WriteDouble(header, ref offset, targetStartM.Y);
        WriteDouble(header, ref offset, targetStartM.Z);
        WriteDouble(header, ref offset, targetEndM.X);
        WriteDouble(header, ref offset, targetEndM.Y);
        WriteDouble(header, ref offset, targetEndM.Z);
        WriteUInt32(header, ref offset, (uint)events.Length);
        destination.Write(header[..offset]);

        Span<byte> eventBuf = stackalloc byte[28];
        foreach (CausalEvent entry in events)
        {
            int eOff = 0;
            WriteUInt64(eventBuf, ref eOff, entry.Tick);
            WriteUInt16(eventBuf, ref eOff, (ushort)entry.Code);
            WriteUInt16(eventBuf, ref eOff, (ushort)entry.Reason);
            WriteUInt64(eventBuf, ref eOff, entry.Subject.Raw);
            WriteUInt64(eventBuf, ref eOff, entry.Target.Raw);
            destination.Write(eventBuf);
        }

        string reasonText = reason ?? string.Empty;
        int byteCount = Encoding.UTF8.GetByteCount(reasonText);
        Span<byte> lenBuf = stackalloc byte[5];
        int lenBytes = 0;
        uint remainingLen = (uint)byteCount;
        while (remainingLen > 0x7Fu)
        {
            lenBuf[lenBytes++] = (byte)((remainingLen & 0x7Fu) | 0x80u);
            remainingLen >>= 7;
        }
        lenBuf[lenBytes++] = (byte)remainingLen;
        destination.Write(lenBuf[..lenBytes]);

        if (byteCount > 0)
        {
            Span<byte> strBuf = byteCount <= 256 ? stackalloc byte[256] : new byte[byteCount];
            int written = Encoding.UTF8.GetBytes(reasonText.AsSpan(), strBuf);
            destination.Write(strBuf[..written]);
        }
    }

    internal static ulong ComputeRngHash(in Xoroshiro128Plus rng)
    {
        Span<byte> bytes = stackalloc byte[16];
        Span<byte> digest = stackalloc byte[32];
        BinaryPrimitives.WriteUInt64LittleEndian(bytes, rng.State0);
        BinaryPrimitives.WriteUInt64LittleEndian(bytes[8..], rng.State1);
        SHA256.HashData(bytes, digest);
        return BinaryPrimitives.ReadUInt64BigEndian(digest);
    }

    private static void WriteOrdnanceState(Span<byte> buffer, ref int offset, in OrdnanceState state)
    {
        WriteDouble(buffer, ref offset, state.PositionM.X);
        WriteDouble(buffer, ref offset, state.PositionM.Y);
        WriteDouble(buffer, ref offset, state.PositionM.Z);
        WriteDouble(buffer, ref offset, state.VelocityMps.X);
        WriteDouble(buffer, ref offset, state.VelocityMps.Y);
        WriteDouble(buffer, ref offset, state.VelocityMps.Z);
        WriteDouble(buffer, ref offset, state.BodyToWorld.X);
        WriteDouble(buffer, ref offset, state.BodyToWorld.Y);
        WriteDouble(buffer, ref offset, state.BodyToWorld.Z);
        WriteDouble(buffer, ref offset, state.BodyToWorld.W);
        WriteDouble(buffer, ref offset, state.BodyRatesRadps.X);
        WriteDouble(buffer, ref offset, state.BodyRatesRadps.Y);
        WriteDouble(buffer, ref offset, state.BodyRatesRadps.Z);
        WriteDouble(buffer, ref offset, state.FlightTimeS);
    }

    private static void WriteUInt16(Span<byte> buffer, ref int offset, ushort value)
    {
        BinaryPrimitives.WriteUInt16LittleEndian(buffer[offset..], value);
        offset += 2;
    }

    private static void WriteUInt32(Span<byte> buffer, ref int offset, uint value)
    {
        BinaryPrimitives.WriteUInt32LittleEndian(buffer[offset..], value);
        offset += 4;
    }

    private static void WriteUInt64(Span<byte> buffer, ref int offset, ulong value)
    {
        BinaryPrimitives.WriteUInt64LittleEndian(buffer[offset..], value);
        offset += 8;
    }

    private static void WriteDouble(Span<byte> buffer, ref int offset, double value)
    {
        BinaryPrimitives.WriteDoubleLittleEndian(buffer[offset..], value);
        offset += 8;
    }

    private static void ValidateWarhead(in WarheadParameters warhead)
    {
        if (!double.IsFinite(warhead.ArmingDelayS) || warhead.ArmingDelayS < 0)
        {
            throw new ArgumentOutOfRangeException(nameof(warhead));
        }

        if (!double.IsFinite(warhead.ProximityRadiusM) || warhead.ProximityRadiusM < 0)
        {
            throw new ArgumentOutOfRangeException(nameof(warhead));
        }

        if (!double.IsFinite(warhead.FragConeHalfAngleRad) || warhead.FragConeHalfAngleRad <= 0 || warhead.FragConeHalfAngleRad > Math.PI * 0.5)
        {
            throw new ArgumentOutOfRangeException(nameof(warhead));
        }

        if (!double.IsFinite(warhead.FragMassKg) || warhead.FragMassKg < 0 ||
            !double.IsFinite(warhead.LethalEnergyThresholdJ) || warhead.LethalEnergyThresholdJ <= 0 ||
            !double.IsFinite(warhead.TargetRadiusM) || warhead.TargetRadiusM <= 0)
        {
            throw new ArgumentOutOfRangeException(nameof(warhead));
        }
    }

    private static void RequireFinite(Vec3d v, string name)
    {
        if (!double.IsFinite(v.X) || !double.IsFinite(v.Y) || !double.IsFinite(v.Z))
        {
            throw new ArgumentOutOfRangeException(name);
        }
    }

    private static double Dot(Vec3d a, Vec3d b) => a.X * b.X + a.Y * b.Y + a.Z * b.Z;
    private static double Length(Vec3d v) => Math.Sqrt(Dot(v, v));
    private static Vec3d Add(Vec3d a, Vec3d b) => new(a.X + b.X, a.Y + b.Y, a.Z + b.Z);
    private static Vec3d Subtract(Vec3d a, Vec3d b) => new(a.X - b.X, a.Y - b.Y, a.Z - b.Z);
    private static Vec3d Scale(Vec3d v, double s) => new(v.X * s, v.Y * s, v.Z * s);
}
