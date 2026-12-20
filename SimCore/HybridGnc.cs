using System;
using System.IO;
using System.Runtime.CompilerServices;
using SimCore.Contracts;

namespace SimCore;

public enum GuidanceChannelSlot : byte
{
    PrimarySeeker = 0,
    SecondarySeeker = 1,
    MidcourseDatalink = 2,
    AuxiliaryOpticalExpansion = 3,
}

/// <summary>
/// Blittable 3x3 matrix for symmetric positive-definite covariance matrices in Joseph-form EKF updates.
/// Stored in row-major order (M00..M22).
/// </summary>
public readonly record struct Mat3x3(
    double M00, double M01, double M02,
    double M10, double M11, double M12,
    double M20, double M21, double M22)
{
    public static Mat3x3 Zero => default;
    public static Mat3x3 Identity => new(1, 0, 0, 0, 1, 0, 0, 0, 1);
    public static Mat3x3 Diagonal(double d) => new(d, 0, 0, 0, d, 0, 0, 0, d);

    public bool IsZero => M00 == 0 && M01 == 0 && M02 == 0 &&
                          M10 == 0 && M11 == 0 && M12 == 0 &&
                          M20 == 0 && M21 == 0 && M22 == 0;

    public bool IsFinite =>
        double.IsFinite(M00) && double.IsFinite(M01) && double.IsFinite(M02) &&
        double.IsFinite(M10) && double.IsFinite(M11) && double.IsFinite(M12) &&
        double.IsFinite(M20) && double.IsFinite(M21) && double.IsFinite(M22);

    public double Trace => M00 + M11 + M22;

    public Mat3x3 Symmetrized() => new(
        M00, 0.5 * (M01 + M10), 0.5 * (M02 + M20),
        0.5 * (M01 + M10), M11, 0.5 * (M12 + M21),
        0.5 * (M02 + M20), 0.5 * (M12 + M21), M22);

    public bool IsSymmetricPositiveDefinite(double tol = 1e-12)
    {
        if (!IsFinite)
        {
            return false;
        }

        if (Math.Abs(M01 - M10) > tol || Math.Abs(M02 - M20) > tol || Math.Abs(M12 - M21) > tol)
        {
            return false;
        }

        // Sylvester's criterion: all leading principal minors strictly positive.
        double d1 = M00;
        double d2 = (M00 * M11) - (M01 * M10);
        double d3 = (M00 * ((M11 * M22) - (M12 * M21))) -
                    (M01 * ((M10 * M22) - (M12 * M20))) +
                    (M02 * ((M10 * M21) - (M11 * M20)));
        return d1 > 0.0 && d2 > 0.0 && d3 > 0.0;
    }

    public static Mat3x3 Add(in Mat3x3 a, in Mat3x3 b) => new(
        a.M00 + b.M00, a.M01 + b.M01, a.M02 + b.M02,
        a.M10 + b.M10, a.M11 + b.M11, a.M12 + b.M12,
        a.M20 + b.M20, a.M21 + b.M21, a.M22 + b.M22);

    public static Mat3x3 Sub(in Mat3x3 a, in Mat3x3 b) => new(
        a.M00 - b.M00, a.M01 - b.M01, a.M02 - b.M02,
        a.M10 - b.M10, a.M11 - b.M11, a.M12 - b.M12,
        a.M20 - b.M20, a.M21 - b.M21, a.M22 - b.M22);

    public static Mat3x3 Mul(in Mat3x3 a, in Mat3x3 b) => new(
        (a.M00 * b.M00) + (a.M01 * b.M10) + (a.M02 * b.M20),
        (a.M00 * b.M01) + (a.M01 * b.M11) + (a.M02 * b.M21),
        (a.M00 * b.M02) + (a.M01 * b.M12) + (a.M02 * b.M22),
        (a.M10 * b.M00) + (a.M11 * b.M10) + (a.M12 * b.M20),
        (a.M10 * b.M01) + (a.M11 * b.M11) + (a.M12 * b.M21),
        (a.M10 * b.M02) + (a.M11 * b.M12) + (a.M12 * b.M22),
        (a.M20 * b.M00) + (a.M21 * b.M10) + (a.M22 * b.M20),
        (a.M20 * b.M01) + (a.M21 * b.M11) + (a.M22 * b.M21),
        (a.M20 * b.M02) + (a.M21 * b.M12) + (a.M22 * b.M22));

    public static Mat3x3 Transpose(in Mat3x3 a) => new(
        a.M00, a.M10, a.M20,
        a.M01, a.M11, a.M21,
        a.M02, a.M12, a.M22);

    public static Vec3d MulVec(in Mat3x3 a, Vec3d v) => new(
        (a.M00 * v.X) + (a.M01 * v.Y) + (a.M02 * v.Z),
        (a.M10 * v.X) + (a.M11 * v.Y) + (a.M12 * v.Z),
        (a.M20 * v.X) + (a.M21 * v.Y) + (a.M22 * v.Z));

    public bool TryInvert(out Mat3x3 inv)
    {
        double c00 = (M11 * M22) - (M12 * M21);
        double c01 = (M12 * M20) - (M10 * M22);
        double c02 = (M10 * M21) - (M11 * M20);
        double det = (M00 * c00) + (M01 * c01) + (M02 * c02);
        if (!double.IsFinite(det) || Math.Abs(det) < 1e-18)
        {
            inv = default;
            return false;
        }

        double invDet = 1.0 / det;
        inv = new Mat3x3(
            c00 * invDet, ((M02 * M21) - (M01 * M22)) * invDet, ((M01 * M12) - (M02 * M11)) * invDet,
            c01 * invDet, ((M00 * M22) - (M02 * M20)) * invDet, ((M02 * M10) - (M00 * M12)) * invDet,
            c02 * invDet, ((M01 * M20) - (M00 * M21)) * invDet, ((M00 * M11) - (M01 * M10)) * invDet);
        return inv.IsFinite;
    }
}

/// <summary>
/// One target-observable channel sample in the 4-slot <see cref="GuidanceChannelBank"/>.
/// Strictly separated from own-ship navigation (<see cref="OrdnanceNavState"/>).
/// </summary>
public readonly record struct GuidanceChannelSample
{
    public bool Valid { get; init; }
    public bool HasRange { get; init; }
    public Vec3d TargetPositionEstM { get; init; }
    public double PositionVarM2 { get; init; }
    public Mat3x3 PositionCovM2 { get; init; }
    public Vec3d LosDirWorld { get; init; }
    public double LosRateRadps { get; init; }

    /// <summary>
    /// World-frame LOS-rate vector for angle-only steering. Carried alongside the scalar
    /// magnitude so a surviving bearing-only channel ([1]/[2]) can steer PN without the
    /// primary track's <see cref="OrdnanceTrackEstimate.LosRateRadpsWorld"/>.
    /// </summary>
    public Vec3d LosRateRadpsWorld { get; init; }

    public double AngleVarRad2 { get; init; }
    public double TimeToGoS { get; init; }
    public double TimestampS { get; init; }

    /// <summary>
    /// True when slot [3] was populated by StepGuided from the live primary track's
    /// EstimatedTimeToGoS. Such samples are cleared when the primary track stops supplying a
    /// positive t_go or loses lock; caller-owned auxiliary samples (false, e.g. optical
    /// expansion supplied via SetGuidanceChannelSample) are preserved across primary loss.
    /// </summary>
    public bool PrimaryDerived { get; init; }
}

/// <summary>
/// Fixed 4-slot blittable target-observable bank for <see cref="GuidanceComputerKind.DigitalHybridGnc"/>:
/// [0] Primary Seeker, [1] Secondary Seeker, [2] Midcourse Datalink, [3] Auxiliary / Optical-Expansion t_go.
/// </summary>
[InlineArray(4)]
public struct GuidanceChannelBank
{
    private GuidanceChannelSample _element0;
}

/// <summary>
/// Own-ship missile navigation state (strictly separated from target observables).
/// Tracks free-running ImuIns drift when Gnss is absent or jammed:
///   delta_p_INS(t) = 0.5 * b_a * t^2 + (1/6) * (b_g x g) * t^3
/// Orthogonal default biases ensure realistic non-cancelling drift (~1.1 m @ 15 s,
/// ~19 m @ 60 s, ~784 m @ 300 s).
/// </summary>
public struct OrdnanceNavState
{
    public NavSensorMask InstalledMask { get; set; }
    public NavSensorMask JammedMask { get; set; }
    public bool GnssAided { get; set; }
    public double FreeRunningTimeS { get; set; }
    public Vec3d AccelBiasMps2 { get; set; }
    public Vec3d GyroBiasRadps { get; set; }
    public Vec3d InsDriftPositionM { get; set; }
    public Vec3d InsDriftVelocityMps { get; set; }

    public static OrdnanceNavState CreateDefault(NavSensorMask installed)
    {
        return new OrdnanceNavState
        {
            InstalledMask = installed,
            JammedMask = NavSensorMask.None,
            GnssAided = (installed & NavSensorMask.Gnss) != 0,
            // Orthogonal tactical-grade biases (~0.01 m/s^2 accel along X, ~3 deg/hr gyro along X
            // producing b_g x g along +Y so terms never cancel):
            //   15 s: ~1.13 m | 60 s: ~18.7 m | 300 s: ~783.8 m.
            AccelBiasMps2 = new Vec3d(0.01, 0.0, 0.0),
            GyroBiasRadps = new Vec3d(3.0 * Math.PI / (180.0 * 3600.0), 0.0, 0.0),
        };
    }
}

/// <summary>
/// Fused output of the multi-input <see cref="DigitalHybridGnc"/> update.
/// </summary>
public readonly record struct HybridGncEstimate
{
    public bool Valid { get; init; }
    public bool HasValidRangePrior { get; init; }
    public Vec3d FusedPositionM { get; init; }
    public double FusedPositionVarM2 { get; init; }
    public Mat3x3 FusedPositionCovM2 { get; init; }
    public Vec3d LosDirWorld { get; init; }
    public double LosRateRadps { get; init; }
    /// <summary>World-frame LOS-rate vector of the winning <see cref="ActiveSourceSlot"/> channel.</summary>
    public Vec3d LosRateRadpsWorld { get; init; }
    public double TimeToGoS { get; init; }
    public int ActiveSourceSlot { get; init; }
    public int FusedChannelCount { get; init; }
}

/// <summary>
/// Phase 4D-1 multi-input DigitalHybridGnc and own-ship ImuIns drift kernel.
/// Zero allocations, deterministic, strict separation of nav vs. target observables.
/// </summary>
public static class HybridGncKernel
{
    private const double GravityMps2 = 9.80665;

    /// <summary>Maximum age (s) of an auxiliary t_go sample relative to the newest LOS channel timestamp.</summary>
    public const double MaxAuxiliaryTgoAgeS = 0.5;

    public static void StepNavState(ref OrdnanceNavState nav, double dt)
    {
        if (!double.IsFinite(dt) || !(dt > 0.0))
        {
            return;
        }

        if (!IsFiniteVec3(nav.AccelBiasMps2) || !IsFiniteVec3(nav.GyroBiasRadps) ||
            !double.IsFinite(nav.FreeRunningTimeS) || nav.FreeRunningTimeS < 0.0)
        {
            throw new ArgumentOutOfRangeException(nameof(nav), "INS bias and time fields must be finite and non-negative.");
        }

        NavSensorMask effective = nav.InstalledMask & ~nav.JammedMask;
        bool hasGnss = (effective & NavSensorMask.Gnss) != 0;
        bool hasIns = (effective & NavSensorMask.ImuIns) != 0;
        nav.GnssAided = hasGnss;

        if (!hasIns)
        {
            return;
        }

        if (hasGnss)
        {
            // GNSS-aided INS bounds position/velocity error.
            nav.FreeRunningTimeS = 0.0;
            nav.InsDriftPositionM = new Vec3d(
                Math.Clamp(nav.AccelBiasMps2.X * 10.0, -2.0, 2.0),
                Math.Clamp(nav.AccelBiasMps2.Y * 10.0, -2.0, 2.0),
                Math.Clamp(nav.AccelBiasMps2.Z * 10.0, -2.0, 2.0));
            nav.InsDriftVelocityMps = default;
            return;
        }

        // Free-running INS drift: 0.5 * b_a * t^2 + (1/6) * (b_g x g) * t^3
        // where g = (0, 0, -9.80665) in ENU.
        double t = nav.FreeRunningTimeS + dt;
        nav.FreeRunningTimeS = t;

        Vec3d bg = nav.GyroBiasRadps;
        Vec3d g = new(0.0, 0.0, -GravityMps2);
        Vec3d bgCrossG = new(
            (bg.Y * g.Z) - (bg.Z * g.Y),
            (bg.Z * g.X) - (bg.X * g.Z),
            (bg.X * g.Y) - (bg.Y * g.X));

        double t2 = t * t;
        double t3 = t2 * t;
        nav.InsDriftPositionM = new Vec3d(
            (0.5 * nav.AccelBiasMps2.X * t2) + ((1.0 / 6.0) * bgCrossG.X * t3),
            (0.5 * nav.AccelBiasMps2.Y * t2) + ((1.0 / 6.0) * bgCrossG.Y * t3),
            (0.5 * nav.AccelBiasMps2.Z * t2) + ((1.0 / 6.0) * bgCrossG.Z * t3));
        nav.InsDriftVelocityMps = new Vec3d(
            (nav.AccelBiasMps2.X * t) + (0.5 * bgCrossG.X * t2),
            (nav.AccelBiasMps2.Y * t) + (0.5 * bgCrossG.Y * t2),
            (nav.AccelBiasMps2.Z * t) + (0.5 * bgCrossG.Z * t2));
    }

    /// <summary>
    /// Evaluates the 4-slot <see cref="GuidanceChannelBank"/> using sequential 3x3 Joseph-form EKF
    /// covariance updates when <c>HasValidRangePrior</c> is true, and bearing-only LOS-rate coast
    /// otherwise. Never hallucinates a 3D Cartesian range prior from bearing-only inputs.
    /// </summary>
    public static HybridGncEstimate FuseChannels(in GuidanceChannelBank bank)
    {
        bool hasAnyValid = false;
        bool hasRangePrior = false;
        int bestAngleSlot = -1;
        Vec3d bestLos = default;
        double bestLosRate = 0.0;
        Vec3d bestLosRateWorld = default;
        double bestAngleVar = double.PositiveInfinity;
        double tGoS = 0.0;
        double auxTgoCandidate = 0.0;
        double auxTimestampS = 0.0;
        bool hasAuxTgoCandidate = false;
        double newestLosTimestampS = double.NegativeInfinity;

        Vec3d fusedPos = default;
        Mat3x3 fusedCov = Mat3x3.Zero;
        int fusedCount = 0;

        for (int i = 0; i < 4; i++)
        {
            GuidanceChannelSample ch = bank[i];
            if (!ch.Valid)
            {
                continue;
            }

            if (i == (int)GuidanceChannelSlot.AuxiliaryOpticalExpansion &&
                double.IsFinite(ch.TimeToGoS) && ch.TimeToGoS > 0.0)
            {
                auxTgoCandidate = ch.TimeToGoS;
                auxTimestampS = ch.TimestampS;
                hasAuxTgoCandidate = true;
            }

            // A t_go-only auxiliary sample has a valid TimeToGoS but a zero/negligible
            // LosDirWorld. Never let it enter LOS selection or win ActiveSourceSlot; only
            // samples carrying a real LOS direction are LOS candidates.
            if (!IsFiniteVec3(ch.LosDirWorld) || !double.IsFinite(ch.LosRateRadps))
            {
                continue;
            }

            double losNormSq = (ch.LosDirWorld.X * ch.LosDirWorld.X) +
                (ch.LosDirWorld.Y * ch.LosDirWorld.Y) +
                (ch.LosDirWorld.Z * ch.LosDirWorld.Z);
            if (!(losNormSq > 1e-12))
            {
                continue;
            }

            hasAnyValid = true;
            if (double.IsFinite(ch.TimestampS) && ch.TimestampS >= 0.0)
            {
                newestLosTimestampS = Math.Max(newestLosTimestampS, ch.TimestampS);
            }
            double angVar = double.IsFinite(ch.AngleVarRad2) && ch.AngleVarRad2 > 0.0 ? ch.AngleVarRad2 : 1e-4;
            if (angVar < bestAngleVar)
            {
                bestAngleVar = angVar;
                bestAngleSlot = i;
                bestLos = ch.LosDirWorld;
                bestLosRate = ch.LosRateRadps;
                bestLosRateWorld = IsFiniteVec3(ch.LosRateRadpsWorld) ? ch.LosRateRadpsWorld : default;
            }

            if (!ch.HasRange || !IsFiniteVec3(ch.TargetPositionEstM))
            {
                continue;
            }

            Mat3x3 r = !ch.PositionCovM2.IsZero
                ? ch.PositionCovM2.Symmetrized()
                : (double.IsFinite(ch.PositionVarM2) && ch.PositionVarM2 > 0.0
                    ? Mat3x3.Diagonal(ch.PositionVarM2)
                    : Mat3x3.Zero);

            if (r.IsZero || !r.IsSymmetricPositiveDefinite())
            {
                continue;
            }

            hasRangePrior = true;
            if (fusedCount == 0)
            {
                fusedPos = ch.TargetPositionEstM;
                fusedCov = r;
                fusedCount = 1;
            }
            else
            {
                // Full 3x3 Joseph-form EKF update:
                //   K = P (P + R)^-1
                //   x = x + K (z - x)
                //   P = (I - K) P (I - K)^T + K R K^T  (guaranteed symmetric positive-definite)
                Mat3x3 s = Mat3x3.Add(in fusedCov, in r);
                if (!s.TryInvert(out Mat3x3 sInv))
                {
                    continue;
                }

                Mat3x3 k = Mat3x3.Mul(in fusedCov, in sInv);
                Vec3d innov = new(
                    ch.TargetPositionEstM.X - fusedPos.X,
                    ch.TargetPositionEstM.Y - fusedPos.Y,
                    ch.TargetPositionEstM.Z - fusedPos.Z);
                Vec3d delta = Mat3x3.MulVec(in k, innov);
                fusedPos = new Vec3d(fusedPos.X + delta.X, fusedPos.Y + delta.Y, fusedPos.Z + delta.Z);

                Mat3x3 iMinusK = Mat3x3.Sub(Mat3x3.Identity, in k);
                Mat3x3 term1 = Mat3x3.Mul(Mat3x3.Mul(in iMinusK, in fusedCov), Mat3x3.Transpose(in iMinusK));
                Mat3x3 term2 = Mat3x3.Mul(Mat3x3.Mul(in k, in r), Mat3x3.Transpose(in k));
                fusedCov = Mat3x3.Add(in term1, in term2).Symmetrized();
                fusedCount++;

#if SIM_INVARIANTS
                if (!fusedCov.IsSymmetricPositiveDefinite())
                {
                    throw new InvalidOperationException("Joseph-form 3x3 EKF covariance lost positive definiteness.");
                }
#endif
            }
        }

        if (!hasAnyValid)
        {
            return default;
        }

        // Auxiliary t_go is accepted only with a finite nonnegative timestamp that is not
        // stale relative to the newest LOS channel sample (caller-owned or primary-derived).
        if (hasAuxTgoCandidate && double.IsFinite(auxTimestampS) && auxTimestampS >= 0.0 &&
            (!double.IsFinite(newestLosTimestampS) || auxTimestampS >= newestLosTimestampS - MaxAuxiliaryTgoAgeS))
        {
            tGoS = auxTgoCandidate;
        }

        return new HybridGncEstimate
        {
            Valid = true,
            HasValidRangePrior = hasRangePrior,
            FusedPositionM = hasRangePrior ? fusedPos : default,
            FusedPositionVarM2 = hasRangePrior ? fusedCov.Trace / 3.0 : 0.0,
            FusedPositionCovM2 = hasRangePrior ? fusedCov : Mat3x3.Zero,
            LosDirWorld = bestLos,
            LosRateRadps = bestLosRate,
            LosRateRadpsWorld = bestLosRateWorld,
            TimeToGoS = tGoS,
            ActiveSourceSlot = bestAngleSlot,
            FusedChannelCount = fusedCount,
        };
    }

    public static void WriteNavStateHash(in OrdnanceNavState nav, BinaryWriter writer)
    {
        writer.Write((ushort)nav.InstalledMask);
        writer.Write((ushort)nav.JammedMask);
        writer.Write(nav.GnssAided);
        writer.Write(nav.FreeRunningTimeS);
        writer.Write(nav.AccelBiasMps2.X);
        writer.Write(nav.AccelBiasMps2.Y);
        writer.Write(nav.AccelBiasMps2.Z);
        writer.Write(nav.GyroBiasRadps.X);
        writer.Write(nav.GyroBiasRadps.Y);
        writer.Write(nav.GyroBiasRadps.Z);
        writer.Write(nav.InsDriftPositionM.X);
        writer.Write(nav.InsDriftPositionM.Y);
        writer.Write(nav.InsDriftPositionM.Z);
        writer.Write(nav.InsDriftVelocityMps.X);
        writer.Write(nav.InsDriftVelocityMps.Y);
        writer.Write(nav.InsDriftVelocityMps.Z);
    }

    public static void WriteChannelBankHash(in GuidanceChannelBank bank, BinaryWriter writer)
    {
        for (int i = 0; i < 4; i++)
        {
            GuidanceChannelSample ch = bank[i];
            writer.Write(ch.Valid);
            writer.Write(ch.HasRange);
            writer.Write(ch.TargetPositionEstM.X);
            writer.Write(ch.TargetPositionEstM.Y);
            writer.Write(ch.TargetPositionEstM.Z);
            writer.Write(ch.PositionVarM2);
            writer.Write(ch.PositionCovM2.M00);
            writer.Write(ch.PositionCovM2.M01);
            writer.Write(ch.PositionCovM2.M02);
            writer.Write(ch.PositionCovM2.M10);
            writer.Write(ch.PositionCovM2.M11);
            writer.Write(ch.PositionCovM2.M12);
            writer.Write(ch.PositionCovM2.M20);
            writer.Write(ch.PositionCovM2.M21);
            writer.Write(ch.PositionCovM2.M22);
            writer.Write(ch.LosDirWorld.X);
            writer.Write(ch.LosDirWorld.Y);
            writer.Write(ch.LosDirWorld.Z);
            writer.Write(ch.LosRateRadps);
            writer.Write(ch.LosRateRadpsWorld.X);
            writer.Write(ch.LosRateRadpsWorld.Y);
            writer.Write(ch.LosRateRadpsWorld.Z);
            writer.Write(ch.AngleVarRad2);
            writer.Write(ch.TimeToGoS);
            writer.Write(ch.TimestampS);
            writer.Write(ch.PrimaryDerived);
        }
    }

    private static bool IsFiniteVec3(Vec3d v) =>
        double.IsFinite(v.X) && double.IsFinite(v.Y) && double.IsFinite(v.Z);
}
