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
        Vec3d r0 = Subtract(weaponStartM, targetStartM);
        Vec3d dWeapon = Subtract(weaponEndM, weaponStartM);
        Vec3d dTarget = Subtract(targetEndM, targetStartM);
        Vec3d dRel = Subtract(dWeapon, dTarget);

        double denom = Dot(dRel, dRel);
        double s = denom > 1e-18 ? Math.Clamp(-Dot(r0, dRel) / denom, 0.0, 1.0) : 0.0;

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
            Vec3d fwd = Normalize(weaponForwardWorld);
            Vec3d dir = Scale(toTarget, 1.0 / cpa.MissDistanceM);
            double cosAngle = Math.Clamp(Dot(fwd, dir), -1.0, 1.0);
            double angle = Math.Acos(cosAngle);
            if (angle > warhead.FragConeHalfAngleRad)
            {
                return new LethalityOutcome(armed, false, cpa, 0.0, 0.0, SubsystemKills.None);
            }

            double normalized = angle / Math.Max(warhead.FragConeHalfAngleRad, 1e-6);
            coneFactor = Math.Cos(normalized * (Math.PI * 0.5));
        }

        double solidAngle = 2.0 * Math.PI * (1.0 - Math.Cos(warhead.FragConeHalfAngleRad));
        double areaAtRange = Math.Max(solidAngle * rEff * rEff, 1e-3);
        double fragDensity = (warhead.FragMassKg * coneFactor) / areaAtRange;

        double targetArea = Math.PI * warhead.TargetRadiusM * warhead.TargetRadiusM;
        double effectiveSpeed = Math.Max(closingSpeedMps, 300.0);
        double depositedEnergyJ = 0.5 * fragDensity * targetArea * effectiveSpeed * effectiveSpeed;

        SubsystemKills kills = SubsystemKills.None;
        double ratio = depositedEnergyJ / Math.Max(warhead.LethalEnergyThresholdJ, 1.0);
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

    public static void WriteFailureReplay(
        string path,
        ulong configSetHash,
        ulong tick,
        in LethalityOutcome outcome,
        in OrdnanceState weaponState,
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
        writer.Write(weaponState.FlightTimeS);
        writer.Write(reason ?? string.Empty);
    }

    private static double Dot(Vec3d a, Vec3d b) => a.X * b.X + a.Y * b.Y + a.Z * b.Z;
    private static double Length(Vec3d v) => Math.Sqrt(Dot(v, v));
    private static Vec3d Add(Vec3d a, Vec3d b) => new(a.X + b.X, a.Y + b.Y, a.Z + b.Z);
    private static Vec3d Subtract(Vec3d a, Vec3d b) => new(a.X - b.X, a.Y - b.Y, a.Z - b.Z);
    private static Vec3d Scale(Vec3d v, double s) => new(v.X * s, v.Y * s, v.Z * s);

    private static Vec3d Normalize(Vec3d v)
    {
        double len = Length(v);
        return len > 0 ? Scale(v, 1.0 / len) : new Vec3d(1, 0, 0);
    }
}
