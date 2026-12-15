using System;
using System.IO;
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
        if (!armed || cpa.MissDistanceM > warhead.ProximityRadiusM)
        {
            return new LethalityOutcome(armed, false, cpa, 0.0, 0.0, SubsystemKills.None);
        }

        Vec3d toTarget = Subtract(cpa.TargetCpaM, cpa.WeaponCpaM);
        double rEff = Math.Max(cpa.MissDistanceM, 0.25);

        double coneFactor = 1.0;
        if (cpa.MissDistanceM > 1e-6)
        {
            Vec3d fwd = SimMath.SafeNormalize(weaponForwardWorld);
            Vec3d dir = SimMath.SafeNormalize(toTarget);
            double cosAngle = Dot(fwd, dir);
            double angle = SimMath.SafeAcos(cosAngle);
            if (angle > warhead.FragConeHalfAngleRad)
            {
                return new LethalityOutcome(armed, false, cpa, 0.0, 0.0, SubsystemKills.None);
            }

            double normalized = SimMath.SafeDiv(angle, warhead.FragConeHalfAngleRad, 1.0);
            coneFactor = Math.Cos(normalized * (Math.PI * 0.5));
        }

        double solidAngle = 2.0 * Math.PI * (1.0 - Math.Cos(warhead.FragConeHalfAngleRad));
        double areaAtRange = Math.Max(solidAngle * rEff * rEff, 1e-3);
        double fragDensity = SimMath.SafeDiv(warhead.FragMassKg * coneFactor, areaAtRange, 0.0);

        double targetArea = Math.PI * warhead.TargetRadiusM * warhead.TargetRadiusM;
        double effectiveSpeed = Math.Max(closingSpeedMps, 300.0);
        double depositedEnergyJ = 0.5 * fragDensity * targetArea * effectiveSpeed * effectiveSpeed;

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
        string? failureReplayPath)
    {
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

        if (!outcome.Detonated && !string.IsNullOrEmpty(failureReplayPath))
        {
            Span<CausalEvent> events = stackalloc CausalEvent[1];
            events[0] = new CausalEvent
            {
                Tick = tick,
                Code = EventCode.FuzeTriggered,
                Reason = ReasonCode.SweptCpa,
                Subject = new EntityHandle(1),
                Target = new EntityHandle(2)
            };
            WriteFailureReplay(
                failureReplayPath,
                configSetHash,
                tick,
                dt,
                0UL,
                in warhead,
                in outcome,
                in weaponAfter,
                targetStartM,
                targetEndM,
                events,
                outcome.Armed ? "Miss distance or cone exceeded" : "Fuze unarmed at CPA");
        }

        return outcome;
    }

    public static void WriteFailureReplay(
        string path,
        ulong configSetHash,
        ulong tick,
        double dt,
        ulong rngStateHash,
        in WarheadParameters warhead,
        in LethalityOutcome outcome,
        in OrdnanceState weaponState,
        Vec3d targetStartM,
        Vec3d targetEndM,
        ReadOnlySpan<CausalEvent> events,
        string reason)
    {
        ArgumentException.ThrowIfNullOrEmpty(path);
        string? directory = Path.GetDirectoryName(path);
        if (!string.IsNullOrEmpty(directory))
        {
            Directory.CreateDirectory(directory);
        }

        using var stream = new FileStream(path, FileMode.Create, FileAccess.Write, FileShare.None);
        using var writer = new BinaryWriter(stream, Encoding.UTF8, leaveOpen: false);
        writer.Write("SKYDWELL_REPLAY_V1"u8);
        writer.Write(configSetHash);
        writer.Write(tick);
        writer.Write(dt);
        writer.Write(rngStateHash);
        writer.Write(warhead.ArmingDelayS);
        writer.Write(warhead.ProximityRadiusM);
        writer.Write(warhead.FragConeHalfAngleRad);
        writer.Write(warhead.FragMassKg);
        writer.Write(warhead.LethalEnergyThresholdJ);
        writer.Write(warhead.TargetRadiusM);
        writer.Write(outcome.Armed);
        writer.Write(outcome.Detonated);
        writer.Write(outcome.Cpa.MissDistanceM);
        writer.Write(outcome.Cpa.FlightTimeS);
        writer.Write(outcome.DepositedEnergyJ);
        writer.Write((uint)outcome.Kills);
        writer.Write(weaponState.PositionM.X);
        writer.Write(weaponState.PositionM.Y);
        writer.Write(weaponState.PositionM.Z);
        writer.Write(weaponState.VelocityMps.X);
        writer.Write(weaponState.VelocityMps.Y);
        writer.Write(weaponState.VelocityMps.Z);
        writer.Write(weaponState.BodyToWorld.X);
        writer.Write(weaponState.BodyToWorld.Y);
        writer.Write(weaponState.BodyToWorld.Z);
        writer.Write(weaponState.BodyToWorld.W);
        writer.Write(weaponState.BodyRatesRadps.X);
        writer.Write(weaponState.BodyRatesRadps.Y);
        writer.Write(weaponState.BodyRatesRadps.Z);
        writer.Write(weaponState.FlightTimeS);
        writer.Write(targetStartM.X);
        writer.Write(targetStartM.Y);
        writer.Write(targetStartM.Z);
        writer.Write(targetEndM.X);
        writer.Write(targetEndM.Y);
        writer.Write(targetEndM.Z);
        writer.Write((uint)events.Length);
        foreach (CausalEvent entry in events)
        {
            writer.Write(entry.Tick);
            writer.Write((ushort)entry.Code);
            writer.Write((ushort)entry.Reason);
            writer.Write(entry.Subject.Raw);
            writer.Write(entry.Target.Raw);
        }

        writer.Write(reason ?? string.Empty);
    }

    private static void ValidateWarhead(in WarheadParameters warhead)
    {
        if (!double.IsFinite(warhead.ArmingDelayS) || warhead.ArmingDelayS < 0)
        {
            throw new ArgumentOutOfRangeException(nameof(warhead));
        }

        if (!double.IsFinite(warhead.ProximityRadiusM) || warhead.ProximityRadiusM <= 0)
        {
            throw new ArgumentOutOfRangeException(nameof(warhead));
        }

        if (!double.IsFinite(warhead.FragConeHalfAngleRad) || warhead.FragConeHalfAngleRad <= 0 || warhead.FragConeHalfAngleRad > Math.PI)
        {
            throw new ArgumentOutOfRangeException(nameof(warhead));
        }

        if (!double.IsFinite(warhead.FragMassKg) || warhead.FragMassKg <= 0 ||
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
