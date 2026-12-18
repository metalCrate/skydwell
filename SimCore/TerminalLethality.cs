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
            Vec3d dir = SimMath.SafeNormalize(toTarget);
            double cosAngle = Dot(fwd, dir);
            double angle = SimMath.SafeAcos(cosAngle);
            // In the target frame the radial ejection belt is swept forward by the
            // weapon's relative velocity: a fragment velocity is v_rel + v_frag.
            // The belt axis tilts forward from abeam by atan2(v_rel_forward, V_frag).
            double tiltRad = Math.Atan2(Dot(relVelMps, fwd), DefaultFragEjectionVelocityMps);
            double beltAxisAngle = (Math.PI * 0.5) - tiltRad;
            double radialOffset = Math.Abs(angle - beltAxisAngle);
            if (radialOffset > warhead.FragConeHalfAngleRad)
            {
                return new LethalityOutcome(armed, false, cpa, 0.0, 0.0, SubsystemKills.None);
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

    /// <summary>
    /// Adds deterministic zero-mean, per-axis uniform(-sqrt(3)*sigma, +sqrt(3)*sigma) position
    /// noise to a datalink guidance track (variance sigma^2 per axis), consuming three RNG draws.
    /// Zero sigma is an exact no-op and does not advance the RNG.
    /// </summary>
    internal static void ApplyDatalinkTrackNoise(ref Vec3d trackPosM, double sigmaM, ref Xoroshiro128Plus rng)
    {
        AddWhiteTrackNoise(ref trackPosM, sigmaM, ref rng);
    }

    /// <summary>Same zero-mean per-axis white position-noise kernel applied to an active-seeker track.</summary>
    internal static void ApplySeekerTrackNoise(ref Vec3d trackPosM, double sigmaM, ref Xoroshiro128Plus rng)
    {
        ApplyDatalinkTrackNoise(ref trackPosM, sigmaM, ref rng);
    }

    /// <summary>
    /// Adds the same deterministic zero-mean, per-axis uniform(-sqrt(3)*sigma, +sqrt(3)*sigma) white
    /// kernel to a datalink/INS cue track velocity (variance sigma^2 per axis), consuming three RNG draws.
    /// Zero sigma is an exact no-op and does not advance the RNG.
    /// </summary>
    internal static void ApplyDatalinkTrackVelocityNoise(ref Vec3d trackVelMps, double sigmaMps, ref Xoroshiro128Plus rng)
    {
        AddWhiteTrackNoise(ref trackVelMps, sigmaMps, ref rng);
    }

    /// <summary>Same zero-mean per-axis white velocity-noise kernel applied to an active-seeker track.</summary>
    internal static void ApplySeekerTrackVelocityNoise(ref Vec3d trackVelMps, double sigmaMps, ref Xoroshiro128Plus rng)
    {
        ApplyDatalinkTrackVelocityNoise(ref trackVelMps, sigmaMps, ref rng);
    }

    /// <summary>Multiplies a datalink/INS cue track velocity by the deterministic polynomial factor (1 + scaleError + ratePerS * elapsed + quadraticPerS2 * elapsed^2 + cubicPerS3 * elapsed^3 + quarticPerS4 * elapsed^4) and optional nonnegative oscillatory multiplier (1 + oscillationAmplitude * sin(oscillationRadPerS * elapsed)) (no RNG use).</summary>
    internal static void ApplyDatalinkTrackVelocityScaleError(
        ref Vec3d trackVelMps,
        double scaleError,
        double ratePerS = 0.0,
        double elapsedS = 0.0,
        double quadraticPerS2 = 0.0,
        double cubicPerS3 = 0.0,
        double quarticPerS4 = 0.0,
        double oscillationAmplitude = 0.0,
        double oscillationRadPerS = 0.0)
    {
        double elapsed = elapsedS > 0.0 ? elapsedS : 0.0;
        double rateTerm = ratePerS * elapsed;
        double quadraticTerm = quadraticPerS2 * elapsed * elapsed;
        double cubicTerm = cubicPerS3 * elapsed * elapsed * elapsed;
        double quarticTerm = quarticPerS4 * elapsed * elapsed * elapsed * elapsed;
        // A zero amplitude or frequency is exactly inert even for extreme authored frequencies.
        // If the otherwise finite dimensionless phase product overflows to infinity, treat the
        // oscillation as absent rather than propagating sin(Infinity)=NaN into legacy velocity.
        double oscillationTerm = 0.0;
        if (oscillationAmplitude != 0.0 && oscillationRadPerS != 0.0)
        {
            double oscillationPhase = oscillationRadPerS * elapsed;
            if (double.IsFinite(oscillationPhase))
            {
                oscillationTerm = oscillationAmplitude * Math.Sin(oscillationPhase);
            }
        }
        if (scaleError == 0.0 && rateTerm == 0.0 && quadraticTerm == 0.0 && cubicTerm == 0.0 && quarticTerm == 0.0 && oscillationTerm == 0.0)
        {
            return;
        }

        double factor = ((1.0 + scaleError) + rateTerm + quadraticTerm + cubicTerm + quarticTerm) * (1.0 + oscillationTerm);
        trackVelMps = new Vec3d(trackVelMps.X * factor, trackVelMps.Y * factor, trackVelMps.Z * factor);
    }

    /// <summary>Multiplies an active-seeker track velocity by the deterministic polynomial factor (1 + scaleError + ratePerS * elapsed + quadraticPerS2 * elapsed^2 + cubicPerS3 * elapsed^3 + quarticPerS4 * elapsed^4) and optional nonnegative oscillatory multiplier (1 + oscillationAmplitude * sin(oscillationRadPerS * elapsed)) (no RNG use).</summary>
    internal static void ApplySeekerTrackVelocityScaleError(
        ref Vec3d trackVelMps,
        double scaleError,
        double ratePerS = 0.0,
        double elapsedS = 0.0,
        double quadraticPerS2 = 0.0,
        double cubicPerS3 = 0.0,
        double quarticPerS4 = 0.0,
        double oscillationAmplitude = 0.0,
        double oscillationRadPerS = 0.0)
    {
        ApplyDatalinkTrackVelocityScaleError(ref trackVelMps, scaleError, ratePerS, elapsedS, quadraticPerS2, cubicPerS3, quarticPerS4, oscillationAmplitude, oscillationRadPerS);
    }

    private static void AddWhiteTrackNoise(ref Vec3d value, double sigma, ref Xoroshiro128Plus rng)
    {
        if (sigma <= 0.0)
        {
            return;
        }

        const double unit = 1.0 / 9007199254740992.0;
        double scale = Math.Sqrt(3.0) * sigma;
        double nx = ((2.0 * ((rng.NextUInt64() >> 11) * unit)) - 1.0) * scale;
        double ny = ((2.0 * ((rng.NextUInt64() >> 11) * unit)) - 1.0) * scale;
        double nz = ((2.0 * ((rng.NextUInt64() >> 11) * unit)) - 1.0) * scale;
        value = new Vec3d(value.X + nx, value.Y + ny, value.Z + nz);
    }

    /// <summary>
    /// Draws one deterministic zero-mean per-axis uniform(-sqrt(3)*sigma, +sqrt(3)*sigma) world-frame
    /// position bias vector for a whole shot/flyout (perfectly correlated constant bias), consuming
    /// three RNG draws for positive sigma. Zero sigma returns the zero vector without advancing the RNG.
    /// </summary>
    internal static Vec3d DrawDatalinkTrackCorrelatedBias(double sigmaM, ref Xoroshiro128Plus rng)
    {
        Vec3d bias = default;
        ApplyDatalinkTrackNoise(ref bias, sigmaM, ref rng);
        return bias;
    }

    /// <summary>
    /// Draws the same one-shot zero-mean per-axis uniform(-sqrt(3)*sigma, +sqrt(3)*sigma) world-frame
    /// position bias vector for a perfectly correlated constant-per-shot active-seeker track bias,
    /// consuming three RNG draws for positive sigma. Zero sigma returns the zero vector without
    /// advancing the RNG.
    /// </summary>
    internal static Vec3d DrawSeekerTrackCorrelatedBias(double sigmaM, ref Xoroshiro128Plus rng)
    {
        return DrawDatalinkTrackCorrelatedBias(sigmaM, ref rng);
    }

    /// <summary>
    /// Draws one deterministic zero-mean per-axis uniform(-sqrt(3)*sigma, +sqrt(3)*sigma) world-frame
    /// velocity bias vector for a whole shot/flyout (perfectly correlated constant bias), consuming
    /// three RNG draws for positive sigma. Zero sigma returns the zero vector without advancing the RNG.
    /// </summary>
    internal static Vec3d DrawDatalinkTrackVelocityCorrelatedBias(double sigmaMps, ref Xoroshiro128Plus rng)
    {
        Vec3d bias = default;
        ApplyDatalinkTrackVelocityNoise(ref bias, sigmaMps, ref rng);
        return bias;
    }

    /// <summary>
    /// Draws the same one-shot zero-mean per-axis uniform(-sqrt(3)*sigma, +sqrt(3)*sigma) world-frame
    /// velocity bias vector for a perfectly correlated constant-per-shot active-seeker track velocity
    /// bias, consuming three RNG draws for positive sigma. Zero sigma returns the zero vector without
    /// advancing the RNG.
    /// </summary>
    internal static Vec3d DrawSeekerTrackVelocityCorrelatedBias(double sigmaMps, ref Xoroshiro128Plus rng)
    {
        return DrawDatalinkTrackVelocityCorrelatedBias(sigmaMps, ref rng);
    }

    /// <summary>
    /// Advances a stationary first-order autoregressive (colored) datalink track position noise
    /// process: previous*exp(-dt/tau) + sqrt(1-exp(-2*dt/tau))*innovation, where innovation is
    /// drawn with the same zero-mean uniform(-sqrt(3)*sigma,+sqrt(3)*sigma) kernel (variance
    /// sigma^2 per axis), consuming three RNG draws. Zero sigma returns the zero vector without
    /// advancing the RNG. The stationary per-axis variance is sigma^2 and the lag-m correlation
    /// factor is exp(-m*dt/tau).
    /// </summary>
    internal static Vec3d AdvanceDatalinkTrackColoredNoise(
        Vec3d previous,
        double sigmaM,
        double tauS,
        double dtS,
        ref Xoroshiro128Plus rng)
    {
        if (sigmaM <= 0.0)
        {
            return default;
        }

        Vec3d innovation = DrawDatalinkTrackCorrelatedBias(sigmaM, ref rng);
        double decay = Math.Exp(-dtS / tauS);
        double gain = Math.Sqrt(Math.Max(0.0, 1.0 - (decay * decay)));
        return new Vec3d(
            (decay * previous.X) + (gain * innovation.X),
            (decay * previous.Y) + (gain * innovation.Y),
            (decay * previous.Z) + (gain * innovation.Z));
    }

    /// <summary>Advances the same variance-stationary AR(1) colored-noise kernel for an active-seeker track position.</summary>
    internal static Vec3d AdvanceSeekerTrackColoredNoise(
        Vec3d previous,
        double sigmaM,
        double tauS,
        double dtS,
        ref Xoroshiro128Plus rng)
    {
        return AdvanceDatalinkTrackColoredNoise(previous, sigmaM, tauS, dtS, ref rng);
    }

    /// <summary>
    /// Advances the same variance-stationary AR(1) colored-noise kernel for a datalink/INS cue
    /// velocity: previous*exp(-dt/tau) + sqrt(1-exp(-2*dt/tau))*innovation with per-axis uniform
    /// innovation of variance sigma^2, consuming three RNG draws. Zero sigma returns zero without
    /// advancing the RNG; stationary per-axis variance is sigma^2 and lag-m factor exp(-m*dt/tau).
    /// </summary>
    internal static Vec3d AdvanceDatalinkTrackVelocityColoredNoise(
        Vec3d previous,
        double sigmaMps,
        double tauS,
        double dtS,
        ref Xoroshiro128Plus rng)
    {
        return AdvanceDatalinkTrackColoredNoise(previous, sigmaMps, tauS, dtS, ref rng);
    }

    /// <summary>Advances the same variance-stationary AR(1) kernel for active-seeker track velocity noise.</summary>
    internal static Vec3d AdvanceSeekerTrackVelocityColoredNoise(
        Vec3d previous,
        double sigmaMps,
        double tauS,
        double dtS,
        ref Xoroshiro128Plus rng)
    {
        return AdvanceDatalinkTrackVelocityColoredNoise(previous, sigmaMps, tauS, dtS, ref rng);
    }

    /// <summary>Adds a constant world-frame position bias vector to a datalink/INS cue track (no RNG use).</summary>
    internal static void ApplyDatalinkTrackBias(ref Vec3d trackPosM, Vec3d biasM)
    {
        if (biasM.X == 0.0 && biasM.Y == 0.0 && biasM.Z == 0.0)
        {
            return;
        }

        trackPosM = new Vec3d(trackPosM.X + biasM.X, trackPosM.Y + biasM.Y, trackPosM.Z + biasM.Z);
    }

    /// <summary>Adds a constant world-frame drift rate times elapsed flight time to a datalink/INS cue position (no RNG use).</summary>
    internal static void ApplyDatalinkTrackBiasDrift(ref Vec3d trackPosM, Vec3d driftMps, double elapsedS)
    {
        if (elapsedS <= 0.0 || (driftMps.X == 0.0 && driftMps.Y == 0.0 && driftMps.Z == 0.0))
        {
            return;
        }

        trackPosM = new Vec3d(
            trackPosM.X + (driftMps.X * elapsedS),
            trackPosM.Y + (driftMps.Y * elapsedS),
            trackPosM.Z + (driftMps.Z * elapsedS));
    }

    /// <summary>Adds a constant world-frame position bias vector to an active-seeker track (no RNG use).</summary>
    internal static void ApplySeekerTrackBias(ref Vec3d trackPosM, Vec3d biasM)
    {
        if (biasM.X == 0.0 && biasM.Y == 0.0 && biasM.Z == 0.0)
        {
            return;
        }

        trackPosM = new Vec3d(trackPosM.X + biasM.X, trackPosM.Y + biasM.Y, trackPosM.Z + biasM.Z);
    }

    /// <summary>Adds a constant world-frame velocity bias vector to a datalink/INS cue track velocity (no RNG use).</summary>
    internal static void ApplyDatalinkTrackVelocityBias(ref Vec3d trackVelMps, Vec3d biasMps)
    {
        if (biasMps.X == 0.0 && biasMps.Y == 0.0 && biasMps.Z == 0.0)
        {
            return;
        }

        trackVelMps = new Vec3d(trackVelMps.X + biasMps.X, trackVelMps.Y + biasMps.Y, trackVelMps.Z + biasMps.Z);
    }

    /// <summary>Adds a constant world-frame velocity bias vector to an active-seeker track velocity (no RNG use).</summary>
    internal static void ApplySeekerTrackVelocityBias(ref Vec3d trackVelMps, Vec3d biasMps)
    {
        if (biasMps.X == 0.0 && biasMps.Y == 0.0 && biasMps.Z == 0.0)
        {
            return;
        }

        trackVelMps = new Vec3d(trackVelMps.X + biasMps.X, trackVelMps.Y + biasMps.Y, trackVelMps.Z + biasMps.Z);
    }

    /// <summary>Adds a world-frame velocity bias vector modulated by exp(-decayPerS * max(0, elapsedS)) * cos(oscillationRadPerS * max(0, elapsedS) + phaseRad) to a datalink/INS cue track velocity (no RNG use; zero decay, zero angular frequency and zero phase delegate exactly to the constant-bias helper).</summary>
    internal static void ApplyDatalinkTrackVelocityBiasWithDecay(ref Vec3d trackVelMps, Vec3d biasMps, double decayPerS, double elapsedS, double oscillationRadPerS = 0.0, double phaseRad = 0.0)
    {
        if (decayPerS == 0.0 && oscillationRadPerS == 0.0 && phaseRad == 0.0)
        {
            ApplyDatalinkTrackVelocityBias(ref trackVelMps, biasMps);
            return;
        }

        if (biasMps.X == 0.0 && biasMps.Y == 0.0 && biasMps.Z == 0.0)
        {
            return;
        }

        double elapsed = elapsedS > 0.0 ? elapsedS : 0.0;
        double attenuation = Math.Exp(-decayPerS * elapsed) * Math.Cos((oscillationRadPerS * elapsed) + phaseRad);
        ApplyDatalinkTrackVelocityBias(ref trackVelMps, new Vec3d(biasMps.X * attenuation, biasMps.Y * attenuation, biasMps.Z * attenuation));
    }

    /// <summary>Adds a world-frame velocity bias vector modulated by exp(-decayPerS * max(0, elapsedS)) * cos(oscillationRadPerS * max(0, elapsedS) + phaseRad) to an active-seeker track velocity (no RNG use; zero decay, zero angular frequency and zero phase delegate exactly to the constant-bias helper).</summary>
    internal static void ApplySeekerTrackVelocityBiasWithDecay(ref Vec3d trackVelMps, Vec3d biasMps, double decayPerS, double elapsedS, double oscillationRadPerS = 0.0, double phaseRad = 0.0)
    {
        ApplyDatalinkTrackVelocityBiasWithDecay(ref trackVelMps, biasMps, decayPerS, elapsedS, oscillationRadPerS, phaseRad);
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
        double seekerLockTimeS = 0.0,
        double datalinkTrackNoiseM = 0.0,
        double seekerTrackNoiseM = 0.0,
        Vec3d datalinkTrackBiasM = default,
        Vec3d datalinkTrackBiasRateMps = default,
        Vec3d seekerTrackBiasM = default,
        Vec3d datalinkTrackVelocityBiasMps = default,
        Vec3d seekerTrackVelocityBiasMps = default,
        double datalinkTrackVelocityNoiseMps = 0.0,
        double seekerTrackVelocityNoiseMps = 0.0,
        double datalinkTrackVelocityScaleError = 0.0,
        double seekerTrackVelocityScaleError = 0.0,
        double datalinkTrackVelocityScaleErrorRatePerS = 0.0,
        double seekerTrackVelocityScaleErrorRatePerS = 0.0,
        double datalinkTrackVelocityScaleErrorQuadraticPerS2 = 0.0,
        double seekerTrackVelocityScaleErrorQuadraticPerS2 = 0.0,
        double datalinkTrackCorrelatedBiasSigmaM = 0.0,
        double datalinkTrackColoredNoiseSigmaM = 0.0,
        double datalinkTrackColoredNoiseTauS = 1.0,
        double seekerTrackColoredNoiseSigmaM = 0.0,
        double seekerTrackColoredNoiseTauS = 1.0,
        double seekerTrackCorrelatedBiasSigmaM = 0.0,
        double datalinkTrackVelocityCorrelatedBiasSigmaMps = 0.0,
        double seekerTrackVelocityCorrelatedBiasSigmaMps = 0.0,
        double datalinkTrackVelocityColoredNoiseSigmaMps = 0.0,
        double datalinkTrackVelocityColoredNoiseTauS = 1.0,
        double seekerTrackVelocityColoredNoiseSigmaMps = 0.0,
        double seekerTrackVelocityColoredNoiseTauS = 1.0,
        double datalinkTrackVelocityScaleErrorCubicPerS3 = 0.0,
        double seekerTrackVelocityScaleErrorCubicPerS3 = 0.0,
        double datalinkTrackVelocityScaleErrorQuarticPerS4 = 0.0,
        double seekerTrackVelocityScaleErrorQuarticPerS4 = 0.0,
        double datalinkTrackVelocityBiasDecayPerS = 0.0,
        double seekerTrackVelocityBiasDecayPerS = 0.0,
        double datalinkTrackVelocityBiasOscillationRadPerS = 0.0,
        double seekerTrackVelocityBiasOscillationRadPerS = 0.0,
        double datalinkTrackVelocityBiasOscillationPhaseRad = 0.0,
        double seekerTrackVelocityBiasOscillationPhaseRad = 0.0,
        double datalinkTrackVelocityScaleErrorOscillationAmplitude = 0.0,
        double seekerTrackVelocityScaleErrorOscillationAmplitude = 0.0,
        double datalinkTrackVelocityScaleErrorOscillationRadPerS = 0.0,
        double seekerTrackVelocityScaleErrorOscillationRadPerS = 0.0)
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

        if (!double.IsFinite(datalinkTrackNoiseM) || datalinkTrackNoiseM < 0.0)
        {
            throw new ArgumentOutOfRangeException(nameof(datalinkTrackNoiseM), "Datalink track noise must be finite and nonnegative.");
        }

        if (!double.IsFinite(seekerTrackNoiseM) || seekerTrackNoiseM < 0.0)
        {
            throw new ArgumentOutOfRangeException(nameof(seekerTrackNoiseM), "Seeker track noise must be finite and nonnegative.");
        }

        if (!double.IsFinite(datalinkTrackBiasM.X) || !double.IsFinite(datalinkTrackBiasM.Y) || !double.IsFinite(datalinkTrackBiasM.Z))
        {
            throw new ArgumentOutOfRangeException(nameof(datalinkTrackBiasM), "Datalink track bias components must be finite.");
        }

        if (!double.IsFinite(datalinkTrackBiasRateMps.X) || !double.IsFinite(datalinkTrackBiasRateMps.Y) || !double.IsFinite(datalinkTrackBiasRateMps.Z))
        {
            throw new ArgumentOutOfRangeException(nameof(datalinkTrackBiasRateMps), "Datalink track bias drift components must be finite.");
        }

        if (!double.IsFinite(seekerTrackBiasM.X) || !double.IsFinite(seekerTrackBiasM.Y) || !double.IsFinite(seekerTrackBiasM.Z))
        {
            throw new ArgumentOutOfRangeException(nameof(seekerTrackBiasM), "Seeker track bias components must be finite.");
        }

        if (!double.IsFinite(datalinkTrackVelocityBiasMps.X) || !double.IsFinite(datalinkTrackVelocityBiasMps.Y) || !double.IsFinite(datalinkTrackVelocityBiasMps.Z))
        {
            throw new ArgumentOutOfRangeException(nameof(datalinkTrackVelocityBiasMps), "Datalink track velocity bias components must be finite.");
        }

        if (!double.IsFinite(seekerTrackVelocityBiasMps.X) || !double.IsFinite(seekerTrackVelocityBiasMps.Y) || !double.IsFinite(seekerTrackVelocityBiasMps.Z))
        {
            throw new ArgumentOutOfRangeException(nameof(seekerTrackVelocityBiasMps), "Seeker track velocity bias components must be finite.");
        }

        if (!double.IsFinite(datalinkTrackVelocityNoiseMps) || datalinkTrackVelocityNoiseMps < 0.0)
        {
            throw new ArgumentOutOfRangeException(nameof(datalinkTrackVelocityNoiseMps), "Datalink track velocity noise sigma must be finite and nonnegative.");
        }

        if (!double.IsFinite(seekerTrackVelocityNoiseMps) || seekerTrackVelocityNoiseMps < 0.0)
        {
            throw new ArgumentOutOfRangeException(nameof(seekerTrackVelocityNoiseMps), "Seeker track velocity noise sigma must be finite and nonnegative.");
        }

        if (!double.IsFinite(datalinkTrackVelocityScaleError) || datalinkTrackVelocityScaleError <= -1.0)
        {
            throw new ArgumentOutOfRangeException(nameof(datalinkTrackVelocityScaleError), "Datalink track velocity scale error must be finite and greater than -1.");
        }

        if (!double.IsFinite(seekerTrackVelocityScaleError) || seekerTrackVelocityScaleError <= -1.0)
        {
            throw new ArgumentOutOfRangeException(nameof(seekerTrackVelocityScaleError), "Seeker track velocity scale error must be finite and greater than -1.");
        }

        if (!double.IsFinite(datalinkTrackVelocityScaleErrorRatePerS) || datalinkTrackVelocityScaleErrorRatePerS < 0.0)
        {
            throw new ArgumentOutOfRangeException(nameof(datalinkTrackVelocityScaleErrorRatePerS), "Datalink track velocity scale error rate must be finite and nonnegative.");
        }

        if (!double.IsFinite(seekerTrackVelocityScaleErrorRatePerS) || seekerTrackVelocityScaleErrorRatePerS < 0.0)
        {
            throw new ArgumentOutOfRangeException(nameof(seekerTrackVelocityScaleErrorRatePerS), "Seeker track velocity scale error rate must be finite and nonnegative.");
        }

        if (!double.IsFinite(datalinkTrackVelocityScaleErrorQuadraticPerS2) || datalinkTrackVelocityScaleErrorQuadraticPerS2 < 0.0)
        {
            throw new ArgumentOutOfRangeException(nameof(datalinkTrackVelocityScaleErrorQuadraticPerS2), "Datalink track velocity scale error quadratic coefficient must be finite and nonnegative.");
        }

        if (!double.IsFinite(seekerTrackVelocityScaleErrorQuadraticPerS2) || seekerTrackVelocityScaleErrorQuadraticPerS2 < 0.0)
        {
            throw new ArgumentOutOfRangeException(nameof(seekerTrackVelocityScaleErrorQuadraticPerS2), "Seeker track velocity scale error quadratic coefficient must be finite and nonnegative.");
        }

        if (!double.IsFinite(datalinkTrackCorrelatedBiasSigmaM) || datalinkTrackCorrelatedBiasSigmaM < 0.0)
        {
            throw new ArgumentOutOfRangeException(nameof(datalinkTrackCorrelatedBiasSigmaM), "Datalink track correlated bias sigma must be finite and nonnegative.");
        }

        if (!double.IsFinite(datalinkTrackColoredNoiseSigmaM) || datalinkTrackColoredNoiseSigmaM < 0.0)
        {
            throw new ArgumentOutOfRangeException(nameof(datalinkTrackColoredNoiseSigmaM), "Datalink track colored noise sigma must be finite and nonnegative.");
        }

        if (!double.IsFinite(datalinkTrackColoredNoiseTauS) || datalinkTrackColoredNoiseTauS <= 0.0)
        {
            throw new ArgumentOutOfRangeException(nameof(datalinkTrackColoredNoiseTauS), "Datalink track colored noise correlation time must be finite and positive.");
        }

        if (!double.IsFinite(seekerTrackColoredNoiseSigmaM) || seekerTrackColoredNoiseSigmaM < 0.0)
        {
            throw new ArgumentOutOfRangeException(nameof(seekerTrackColoredNoiseSigmaM), "Seeker track colored noise sigma must be finite and nonnegative.");
        }

        if (!double.IsFinite(seekerTrackColoredNoiseTauS) || seekerTrackColoredNoiseTauS <= 0.0)
        {
            throw new ArgumentOutOfRangeException(nameof(seekerTrackColoredNoiseTauS), "Seeker track colored noise correlation time must be finite and positive.");
        }

        if (!double.IsFinite(seekerTrackCorrelatedBiasSigmaM) || seekerTrackCorrelatedBiasSigmaM < 0.0)
        {
            throw new ArgumentOutOfRangeException(nameof(seekerTrackCorrelatedBiasSigmaM), "Seeker track correlated bias sigma must be finite and nonnegative.");
        }

        if (!double.IsFinite(datalinkTrackVelocityCorrelatedBiasSigmaMps) || datalinkTrackVelocityCorrelatedBiasSigmaMps < 0.0)
        {
            throw new ArgumentOutOfRangeException(nameof(datalinkTrackVelocityCorrelatedBiasSigmaMps), "Datalink track velocity correlated bias sigma must be finite and nonnegative.");
        }

        if (!double.IsFinite(seekerTrackVelocityCorrelatedBiasSigmaMps) || seekerTrackVelocityCorrelatedBiasSigmaMps < 0.0)
        {
            throw new ArgumentOutOfRangeException(nameof(seekerTrackVelocityCorrelatedBiasSigmaMps), "Seeker track velocity correlated bias sigma must be finite and nonnegative.");
        }

        if (!double.IsFinite(datalinkTrackVelocityColoredNoiseSigmaMps) || datalinkTrackVelocityColoredNoiseSigmaMps < 0.0)
        {
            throw new ArgumentOutOfRangeException(nameof(datalinkTrackVelocityColoredNoiseSigmaMps), "Datalink track velocity colored noise sigma must be finite and nonnegative.");
        }

        if (!double.IsFinite(datalinkTrackVelocityColoredNoiseTauS) || datalinkTrackVelocityColoredNoiseTauS <= 0.0)
        {
            throw new ArgumentOutOfRangeException(nameof(datalinkTrackVelocityColoredNoiseTauS), "Datalink track velocity colored noise correlation time must be finite and positive.");
        }

        if (!double.IsFinite(seekerTrackVelocityColoredNoiseSigmaMps) || seekerTrackVelocityColoredNoiseSigmaMps < 0.0)
        {
            throw new ArgumentOutOfRangeException(nameof(seekerTrackVelocityColoredNoiseSigmaMps), "Seeker track velocity colored noise sigma must be finite and nonnegative.");
        }

        if (!double.IsFinite(seekerTrackVelocityColoredNoiseTauS) || seekerTrackVelocityColoredNoiseTauS <= 0.0)
        {
            throw new ArgumentOutOfRangeException(nameof(seekerTrackVelocityColoredNoiseTauS), "Seeker track velocity colored noise correlation time must be finite and positive.");
        }

        if (!double.IsFinite(datalinkTrackVelocityScaleErrorCubicPerS3) || datalinkTrackVelocityScaleErrorCubicPerS3 < 0.0)
        {
            throw new ArgumentOutOfRangeException(nameof(datalinkTrackVelocityScaleErrorCubicPerS3), "Datalink track velocity scale error cubic coefficient must be finite and nonnegative.");
        }

        if (!double.IsFinite(seekerTrackVelocityScaleErrorCubicPerS3) || seekerTrackVelocityScaleErrorCubicPerS3 < 0.0)
        {
            throw new ArgumentOutOfRangeException(nameof(seekerTrackVelocityScaleErrorCubicPerS3), "Seeker track velocity scale error cubic coefficient must be finite and nonnegative.");
        }

        if (!double.IsFinite(datalinkTrackVelocityScaleErrorQuarticPerS4) || datalinkTrackVelocityScaleErrorQuarticPerS4 < 0.0)
        {
            throw new ArgumentOutOfRangeException(nameof(datalinkTrackVelocityScaleErrorQuarticPerS4), "Datalink track velocity scale error quartic coefficient must be finite and nonnegative.");
        }

        if (!double.IsFinite(seekerTrackVelocityScaleErrorQuarticPerS4) || seekerTrackVelocityScaleErrorQuarticPerS4 < 0.0)
        {
            throw new ArgumentOutOfRangeException(nameof(seekerTrackVelocityScaleErrorQuarticPerS4), "Seeker track velocity scale error quartic coefficient must be finite and nonnegative.");
        }

        if (!double.IsFinite(datalinkTrackVelocityBiasDecayPerS) || datalinkTrackVelocityBiasDecayPerS < 0.0)
        {
            throw new ArgumentOutOfRangeException(nameof(datalinkTrackVelocityBiasDecayPerS), "Datalink track velocity bias decay rate must be finite and nonnegative.");
        }

        if (!double.IsFinite(seekerTrackVelocityBiasDecayPerS) || seekerTrackVelocityBiasDecayPerS < 0.0)
        {
            throw new ArgumentOutOfRangeException(nameof(seekerTrackVelocityBiasDecayPerS), "Seeker track velocity bias decay rate must be finite and nonnegative.");
        }

        if (!double.IsFinite(datalinkTrackVelocityBiasOscillationRadPerS) || datalinkTrackVelocityBiasOscillationRadPerS < 0.0)
        {
            throw new ArgumentOutOfRangeException(nameof(datalinkTrackVelocityBiasOscillationRadPerS), "Datalink track velocity bias oscillation angular frequency must be finite and nonnegative.");
        }

        if (!double.IsFinite(seekerTrackVelocityBiasOscillationRadPerS) || seekerTrackVelocityBiasOscillationRadPerS < 0.0)
        {
            throw new ArgumentOutOfRangeException(nameof(seekerTrackVelocityBiasOscillationRadPerS), "Seeker track velocity bias oscillation angular frequency must be finite and nonnegative.");
        }

        if (!double.IsFinite(datalinkTrackVelocityBiasOscillationPhaseRad))
        {
            throw new ArgumentOutOfRangeException(nameof(datalinkTrackVelocityBiasOscillationPhaseRad), "Datalink track velocity bias oscillation phase must be finite.");
        }

        if (!double.IsFinite(seekerTrackVelocityBiasOscillationPhaseRad))
        {
            throw new ArgumentOutOfRangeException(nameof(seekerTrackVelocityBiasOscillationPhaseRad), "Seeker track velocity bias oscillation phase must be finite.");
        }

        if (!double.IsFinite(datalinkTrackVelocityScaleErrorOscillationAmplitude) || datalinkTrackVelocityScaleErrorOscillationAmplitude < 0.0 || datalinkTrackVelocityScaleErrorOscillationAmplitude > 1.0)
        {
            throw new ArgumentOutOfRangeException(nameof(datalinkTrackVelocityScaleErrorOscillationAmplitude), "Datalink track velocity scale error oscillation amplitude must be finite and in [0, 1].");
        }

        if (!double.IsFinite(seekerTrackVelocityScaleErrorOscillationAmplitude) || seekerTrackVelocityScaleErrorOscillationAmplitude < 0.0 || seekerTrackVelocityScaleErrorOscillationAmplitude > 1.0)
        {
            throw new ArgumentOutOfRangeException(nameof(seekerTrackVelocityScaleErrorOscillationAmplitude), "Seeker track velocity scale error oscillation amplitude must be finite and in [0, 1].");
        }

        if (!double.IsFinite(datalinkTrackVelocityScaleErrorOscillationRadPerS) || datalinkTrackVelocityScaleErrorOscillationRadPerS < 0.0)
        {
            throw new ArgumentOutOfRangeException(nameof(datalinkTrackVelocityScaleErrorOscillationRadPerS), "Datalink track velocity scale error oscillation angular frequency must be finite and nonnegative.");
        }

        if (!double.IsFinite(seekerTrackVelocityScaleErrorOscillationRadPerS) || seekerTrackVelocityScaleErrorOscillationRadPerS < 0.0)
        {
            throw new ArgumentOutOfRangeException(nameof(seekerTrackVelocityScaleErrorOscillationRadPerS), "Seeker track velocity scale error oscillation angular frequency must be finite and nonnegative.");
        }

        // Perfectly correlated (constant per shot) random datalink cue position bias drawn once
        // before the flyout; zero sigma consumes no RNG and yields the exact legacy zero vector.
        Vec3d datalinkCorrelatedBiasM = DrawDatalinkTrackCorrelatedBias(datalinkTrackCorrelatedBiasSigmaM, ref rng);
        // Perfectly correlated (constant per shot) random datalink cue velocity bias, drawn once
        // immediately after the position bias; zero sigma consumes no RNG and yields the zero vector.
        Vec3d datalinkCorrelatedVelocityBiasMps = DrawDatalinkTrackVelocityCorrelatedBias(
            datalinkTrackVelocityCorrelatedBiasSigmaMps, ref rng);
        Vec3d datalinkColoredNoiseM = default;
        bool datalinkColoredFirst = true;
        Vec3d datalinkVelocityColoredNoiseMps = default;
        bool datalinkVelocityColoredFirst = true;
        Vec3d seekerColoredNoiseM = default;
        bool seekerColoredFirst = true;
        Vec3d seekerVelocityColoredNoiseMps = default;
        bool seekerVelocityColoredFirst = true;
        // Perfectly correlated (constant per shot) random active-seeker position bias is drawn
        // lazily on the first active-seeker tick and then held for the rest of the shot, including
        // across lock loss and reacquisition; a shot with no active-seeker tick never draws it.
        Vec3d seekerCorrelatedBiasM = default;
        bool seekerCorrelatedDrawn = false;
        // Perfectly correlated (constant per shot) random active-seeker velocity bias is also drawn
        // lazily on the first active-seeker tick and then held, including across lock loss and reacquisition.
        Vec3d seekerCorrelatedVelocityBiasMps = default;
        bool seekerCorrelatedVelocityDrawn = false;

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

        for (int i = 0; i < maxSteps; i++)
        {
            if (datalinkTrackColoredNoiseSigmaM > 0.0)
            {
                datalinkColoredNoiseM = datalinkColoredFirst
                    ? DrawDatalinkTrackCorrelatedBias(datalinkTrackColoredNoiseSigmaM, ref rng)
                    : AdvanceDatalinkTrackColoredNoise(
                        datalinkColoredNoiseM,
                        datalinkTrackColoredNoiseSigmaM,
                        datalinkTrackColoredNoiseTauS,
                        dt,
                        ref rng);
                datalinkColoredFirst = false;
            }

            if (datalinkTrackVelocityColoredNoiseSigmaMps > 0.0)
            {
                datalinkVelocityColoredNoiseMps = datalinkVelocityColoredFirst
                    ? DrawDatalinkTrackVelocityCorrelatedBias(datalinkTrackVelocityColoredNoiseSigmaMps, ref rng)
                    : AdvanceDatalinkTrackVelocityColoredNoise(
                        datalinkVelocityColoredNoiseMps,
                        datalinkTrackVelocityColoredNoiseSigmaMps,
                        datalinkTrackVelocityColoredNoiseTauS,
                        dt,
                        ref rng);
                datalinkVelocityColoredFirst = false;
            }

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
                    // Inside the acquisition basket and after lock dwell the active seeker supplies
                    // a current target track; its own white position noise is independent of the cue.
                    Vec3d seekerPos = targetStart;
                    ApplySeekerTrackBias(ref seekerPos, seekerTrackBiasM);
                    if (seekerTrackCorrelatedBiasSigmaM > 0.0)
                    {
                        if (!seekerCorrelatedDrawn)
                        {
                            seekerCorrelatedBiasM = DrawSeekerTrackCorrelatedBias(seekerTrackCorrelatedBiasSigmaM, ref rng);
                            seekerCorrelatedDrawn = true;
                        }

                        ApplySeekerTrackBias(ref seekerPos, seekerCorrelatedBiasM);
                    }

                    if (seekerTrackColoredNoiseSigmaM > 0.0)
                    {
                        seekerColoredNoiseM = seekerColoredFirst
                            ? DrawDatalinkTrackCorrelatedBias(seekerTrackColoredNoiseSigmaM, ref rng)
                            : AdvanceSeekerTrackColoredNoise(
                                seekerColoredNoiseM,
                                seekerTrackColoredNoiseSigmaM,
                                seekerTrackColoredNoiseTauS,
                                dt,
                                ref rng);
                        seekerColoredFirst = false;
                        ApplySeekerTrackBias(ref seekerPos, seekerColoredNoiseM);
                    }
                    ApplySeekerTrackNoise(ref seekerPos, seekerTrackNoiseM, ref rng);
                    Vec3d seekerVel = velBefore;
                    ApplySeekerTrackVelocityScaleError(
                        ref seekerVel,
                        seekerTrackVelocityScaleError,
                        seekerTrackVelocityScaleErrorRatePerS,
                        Math.Max(0.0, weaponBefore.FlightTimeS),
                        seekerTrackVelocityScaleErrorQuadraticPerS2,
                        seekerTrackVelocityScaleErrorCubicPerS3,
                        seekerTrackVelocityScaleErrorQuarticPerS4,
                        seekerTrackVelocityScaleErrorOscillationAmplitude,
                        seekerTrackVelocityScaleErrorOscillationRadPerS);
                    ApplySeekerTrackVelocityBiasWithDecay(
                        ref seekerVel, seekerTrackVelocityBiasMps, seekerTrackVelocityBiasDecayPerS, Math.Max(0.0, weaponBefore.FlightTimeS), seekerTrackVelocityBiasOscillationRadPerS, seekerTrackVelocityBiasOscillationPhaseRad);
                    if (seekerTrackVelocityCorrelatedBiasSigmaMps > 0.0)
                    {
                        if (!seekerCorrelatedVelocityDrawn)
                        {
                            seekerCorrelatedVelocityBiasMps = DrawSeekerTrackVelocityCorrelatedBias(
                                seekerTrackVelocityCorrelatedBiasSigmaMps, ref rng);
                            seekerCorrelatedVelocityDrawn = true;
                        }

                        ApplySeekerTrackVelocityBias(ref seekerVel, seekerCorrelatedVelocityBiasMps);
                    }

                    if (seekerTrackVelocityColoredNoiseSigmaMps > 0.0)
                    {
                        seekerVelocityColoredNoiseMps = seekerVelocityColoredFirst
                            ? DrawSeekerTrackVelocityCorrelatedBias(seekerTrackVelocityColoredNoiseSigmaMps, ref rng)
                            : AdvanceSeekerTrackVelocityColoredNoise(
                                seekerVelocityColoredNoiseMps,
                                seekerTrackVelocityColoredNoiseSigmaMps,
                                seekerTrackVelocityColoredNoiseTauS,
                                dt,
                                ref rng);
                        seekerVelocityColoredFirst = false;
                        ApplySeekerTrackVelocityBias(ref seekerVel, seekerVelocityColoredNoiseMps);
                    }

                    ApplySeekerTrackVelocityNoise(ref seekerVel, seekerTrackVelocityNoiseMps, ref rng);
                    world.SetOrdnanceTrack(new OrdnanceTrackEstimate(true, seekerPos, seekerVel, targetAccel));
                }
                else
                {
                    seekerColoredFirst = true;
                    seekerColoredNoiseM = default;
                    seekerVelocityColoredFirst = true;
                    seekerVelocityColoredNoiseMps = default;
                    double lagS = Math.Min(trackLatencyS, Math.Max(0.0, weaponBefore.FlightTimeS));
                    Vec3d trackPos = lagS > 0.0
                        ? Add(Subtract(targetStart, Scale(velBefore, lagS)), Scale(targetAccel, 0.5 * lagS * lagS))
                        : targetStart;
                    Vec3d trackVel = lagS > 0.0 ? Subtract(velBefore, Scale(targetAccel, lagS)) : velBefore;
                    ApplyDatalinkTrackVelocityScaleError(
                        ref trackVel,
                        datalinkTrackVelocityScaleError,
                        datalinkTrackVelocityScaleErrorRatePerS,
                        Math.Max(0.0, weaponBefore.FlightTimeS),
                        datalinkTrackVelocityScaleErrorQuadraticPerS2,
                        datalinkTrackVelocityScaleErrorCubicPerS3,
                        datalinkTrackVelocityScaleErrorQuarticPerS4,
                        datalinkTrackVelocityScaleErrorOscillationAmplitude,
                        datalinkTrackVelocityScaleErrorOscillationRadPerS);
                    ApplyDatalinkTrackBias(ref trackPos, datalinkTrackBiasM);
                    ApplyDatalinkTrackBiasDrift(ref trackPos, datalinkTrackBiasRateMps, Math.Max(0.0, weaponBefore.FlightTimeS));
                    ApplyDatalinkTrackBias(ref trackPos, datalinkCorrelatedBiasM);
                    ApplyDatalinkTrackBias(ref trackPos, datalinkColoredNoiseM);
                    ApplyDatalinkTrackNoise(ref trackPos, datalinkTrackNoiseM, ref rng);
                    ApplyDatalinkTrackVelocityBiasWithDecay(
                        ref trackVel, datalinkTrackVelocityBiasMps, datalinkTrackVelocityBiasDecayPerS, Math.Max(0.0, weaponBefore.FlightTimeS), datalinkTrackVelocityBiasOscillationRadPerS, datalinkTrackVelocityBiasOscillationPhaseRad);
                    ApplyDatalinkTrackVelocityBias(ref trackVel, datalinkCorrelatedVelocityBiasMps);
                    ApplyDatalinkTrackVelocityBias(ref trackVel, datalinkVelocityColoredNoiseMps);
                    ApplyDatalinkTrackVelocityNoise(ref trackVel, datalinkTrackVelocityNoiseMps, ref rng);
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
                bestOutcome.Armed ? "Shot missed without detonation" : "Fuze unarmed at closest approach");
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
