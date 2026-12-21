using System;
using System.Globalization;
using SimCore;
using SimCore.Contracts;
using Xunit;

namespace SimTests;

/// <summary>
/// Focused pure-kernel tests for Phase 4D-2: scale-invariant Fast CI + Cholesky guard + cyclic
/// rumor filter, zero-rewind OOSM forward propagation, era-gated datalink specs/geometry/ESM,
/// quantization, and the deterministic <see cref="DatalinkPacketRing"/>.
/// </summary>
internal static class Phase4D2TestKit
{
    internal static readonly double[] Scale = { 100.0, 100.0, 100.0, 20.0, 20.0, 20.0, 5.0, 5.0, 5.0 };

    internal static CovMatrix9 DiagonalCovariance(double posVar, double velVar, double accVar)
    {
        CovMatrix9 p = default;
        for (int axis = 0; axis < 3; axis++)
        {
            p[(axis * 9) + axis] = posVar;
            p[((axis + 3) * 9) + (axis + 3)] = velVar;
            p[((axis + 6) * 9) + (axis + 6)] = accVar;
        }

        return p;
    }

    internal static CovMatrix9 Diagonal9(double p0, double p1, double p2, double p3, double p4, double p5, double p6, double p7, double p8)
    {
        CovMatrix9 p = default;
        double[] diag = { p0, p1, p2, p3, p4, p5, p6, p7, p8 };
        for (int i = 0; i < 9; i++)
        {
            p[(i * 9) + i] = diag[i];
        }

        return p;
    }

    internal static Track3D MakeTrack()
    {
        return new Track3D
        {
            TrackId = 1,
            Valid = true,
            State = TrackLifecycleState.Firm,
            Confidence = TrackConfidence.Nominal,
            SourceDomain = SensorDomain.Radar,
            MeasurementMask = MeasurementMask.Range | MeasurementMask.Azimuth | MeasurementMask.Elevation | MeasurementMask.Doppler,
            HasValidRange = true,
            HasAcceleration = true,
            PositionM = new Vec3d(10_000.0, 5_000.0, 8_000.0),
            VelocityMps = new Vec3d(100.0, -50.0, 10.0),
            AccelerationMps2 = new Vec3d(2.0, -1.0, 0.5),
            Covariance = DiagonalCovariance(400.0, 25.0, 4.0),
            ContributorMask = 0b001UL,
            LastFusedTick = 0,
            TimestampTick = 0,
            TimestampS = 0.0,
        };
    }

    internal static DatalinkTrackPacket MakePacket(DatalinkKind kind = DatalinkKind.Link16, DatalinkNodeRole role = DatalinkNodeRole.Fighter)
    {
        return new DatalinkTrackPacket
        {
            PacketId = 1,
            SenderId = 1,
            Kind = kind,
            SenderRole = role,
            TimestampTick = 0,
            TimestampS = 0.0,
            DeliveryTick = 0,
            PositionM = new Vec3d(1_000.0, 2_000.0, 5_000.0),
            VelocityMps = new Vec3d(100.0, -50.0, 10.0),
            AccelerationMps2 = new Vec3d(20.0, -8.0, 4.0),
            Covariance = DiagonalCovariance(100.0, 25.0, 4.0),
            ContributorMask = 0b001UL,
            LastFusedTick = 0,
            HasAcceleration = true,
            HasValidRange = true,
            Confidence = TrackConfidence.Nominal,
            TrackId = 42,
            QuantizationM = 30.0,
        };
    }

    internal static void AssertClose(double expected, double actual, double tolerance, string what)
    {
        double difference = Math.Abs(expected - actual);
        Assert.True(
            difference <= tolerance,
            string.Concat(
                what,
                ": expected ",
                expected.ToString("R", CultureInfo.InvariantCulture),
                ", actual ",
                actual.ToString("R", CultureInfo.InvariantCulture),
                ", |diff|=",
                difference.ToString("E3", CultureInfo.InvariantCulture),
                ", tol=",
                tolerance.ToString("E3", CultureInfo.InvariantCulture)));
    }

    internal static void AssertTrackEqual(in Track3D expected, in Track3D actual)
    {
        Assert.Equal(expected.TrackId, actual.TrackId);
        Assert.Equal(expected.Valid, actual.Valid);
        Assert.Equal(expected.State, actual.State);
        Assert.Equal(expected.Confidence, actual.Confidence);
        Assert.Equal(expected.SourceDomain, actual.SourceDomain);
        Assert.Equal(expected.MeasurementMask, actual.MeasurementMask);
        Assert.Equal(expected.HasValidRange, actual.HasValidRange);
        Assert.Equal(expected.HasAcceleration, actual.HasAcceleration);
        Assert.Equal(expected.PositionM.X, actual.PositionM.X);
        Assert.Equal(expected.PositionM.Y, actual.PositionM.Y);
        Assert.Equal(expected.PositionM.Z, actual.PositionM.Z);
        Assert.Equal(expected.VelocityMps.X, actual.VelocityMps.X);
        Assert.Equal(expected.VelocityMps.Y, actual.VelocityMps.Y);
        Assert.Equal(expected.VelocityMps.Z, actual.VelocityMps.Z);
        Assert.Equal(expected.AccelerationMps2.X, actual.AccelerationMps2.X);
        Assert.Equal(expected.AccelerationMps2.Y, actual.AccelerationMps2.Y);
        Assert.Equal(expected.AccelerationMps2.Z, actual.AccelerationMps2.Z);
        Assert.Equal(expected.ContributorMask, actual.ContributorMask);
        Assert.Equal(expected.LastFusedTick, actual.LastFusedTick);
        Assert.Equal(expected.TimestampTick, actual.TimestampTick);
        Assert.Equal(expected.TimestampS, actual.TimestampS);
        for (int i = 0; i < 81; i++)
        {
            Assert.Equal(expected.Covariance[i], actual.Covariance[i]);
        }
    }

    internal static void AssertPacketStateEqual(in DatalinkTrackPacket expected, in DatalinkTrackPacket actual)
    {
        Assert.Equal(expected.PacketId, actual.PacketId);
        Assert.Equal(expected.SenderId, actual.SenderId);
        Assert.Equal(expected.Kind, actual.Kind);
        Assert.Equal(expected.SenderRole, actual.SenderRole);
        Assert.Equal(expected.TimestampTick, actual.TimestampTick);
        Assert.Equal(expected.TimestampS, actual.TimestampS);
        Assert.Equal(expected.DeliveryTick, actual.DeliveryTick);
        Assert.Equal(expected.PositionM.X, actual.PositionM.X);
        Assert.Equal(expected.PositionM.Y, actual.PositionM.Y);
        Assert.Equal(expected.PositionM.Z, actual.PositionM.Z);
        Assert.Equal(expected.VelocityMps.X, actual.VelocityMps.X);
        Assert.Equal(expected.VelocityMps.Y, actual.VelocityMps.Y);
        Assert.Equal(expected.VelocityMps.Z, actual.VelocityMps.Z);
        Assert.Equal(expected.AccelerationMps2.X, actual.AccelerationMps2.X);
        Assert.Equal(expected.AccelerationMps2.Y, actual.AccelerationMps2.Y);
        Assert.Equal(expected.AccelerationMps2.Z, actual.AccelerationMps2.Z);
        Assert.Equal(expected.ContributorMask, actual.ContributorMask);
        Assert.Equal(expected.LastFusedTick, actual.LastFusedTick);
        Assert.Equal(expected.HasAcceleration, actual.HasAcceleration);
        Assert.Equal(expected.HasValidRange, actual.HasValidRange);
        Assert.Equal(expected.Confidence, actual.Confidence);
        Assert.Equal(expected.TrackId, actual.TrackId);
        Assert.Equal(expected.QuantizationM, actual.QuantizationM);
        for (int i = 0; i < 81; i++)
        {
            Assert.Equal(expected.Covariance[i], actual.Covariance[i]);
        }
    }

    internal static double ExpectedOmega(in CovMatrix9 p1, in CovMatrix9 p2, int dimension)
    {
        double trace1 = 0.0;
        double trace2 = 0.0;
        for (int i = 0; i < dimension; i++)
        {
            double inverseScaleSquared = 1.0 / (Scale[i] * Scale[i]);
            trace1 += p1[(i * 9) + i] * inverseScaleSquared;
            trace2 += p2[(i * 9) + i] * inverseScaleSquared;
        }

        return Math.Clamp(trace2 / (trace1 + trace2), FastCi.OmegaMin, FastCi.OmegaMax);
    }

    /// <summary>Independent closed-form CI for diagonal covariances including the S^2 jitter terms.</summary>
    internal static void ExpectedDiagonalFusion(
        in CovMatrix9 p1,
        double[] x1,
        in CovMatrix9 p2,
        double[] x2,
        double omega,
        int dimension,
        out double[] fusedState,
        out double[] fusedCovariance)
    {
        fusedState = new double[dimension];
        fusedCovariance = new double[81];
        for (int i = 0; i < dimension; i++)
        {
            double jitter = FastCi.RegularizationEpsilon * Scale[i] * Scale[i];
            double infoJitter = FastCi.RegularizationEpsilon / (Scale[i] * Scale[i]);
            double y1 = 1.0 / (p1[(i * 9) + i] + jitter);
            double y2 = 1.0 / (p2[(i * 9) + i] + jitter);
            double yf = (omega * y1) + ((1.0 - omega) * y2);
            double pf = 1.0 / (yf + infoJitter);
            fusedCovariance[(i * 9) + i] = pf;
            fusedState[i] = pf * ((omega * y1 * x1[i]) + ((1.0 - omega) * y2 * x2[i]));
        }
    }

    internal static double[] StateArray(in Track3D track, int dimension)
    {
        double[] state = new double[dimension];
        state[0] = track.PositionM.X;
        state[1] = track.PositionM.Y;
        state[2] = track.PositionM.Z;
        state[3] = track.VelocityMps.X;
        state[4] = track.VelocityMps.Y;
        state[5] = track.VelocityMps.Z;
        if (dimension > 6)
        {
            state[6] = track.AccelerationMps2.X;
            state[7] = track.AccelerationMps2.Y;
            state[8] = track.AccelerationMps2.Z;
        }

        return state;
    }

    internal static bool IsFiniteVec(in Vec3d v) => double.IsFinite(v.X) && double.IsFinite(v.Y) && double.IsFinite(v.Z);

    internal static bool IsFiniteCov(in CovMatrix9 p)
    {
        for (int i = 0; i < 81; i++)
        {
            if (!double.IsFinite(p[i]))
            {
                return false;
            }
        }

        return true;
    }

    internal static void AssertSpd(in CovMatrix9 p, string what)
    {
        double[] inverse = new double[81];
        Assert.True(FastCi.TryInvertSpd(in p, inverse), string.Concat(what, ": expected SPD covariance"));
        Assert.True(IsFiniteCov(in p), string.Concat(what, ": covariance not finite"));
    }

    /// <summary>Independent dense reference for the damped-acceleration OOSM state/covariance math.</summary>
    internal static void ReferencePropagation(
        in Vec3d p,
        in Vec3d v,
        in Vec3d a,
        in CovMatrix9 covariance,
        double dt,
        out double[] stateOut,
        out double[] covarianceOut)
    {
        const double tau = OosmPropagator.AccelerationDecayTauS;
        const double q = OosmPropagator.ManeuverProcessNoiseM2PerS5;
        double decay = Math.Exp(-dt / tau);
        double velocityGain = tau * (1.0 - decay);
        double positionGain = tau * (dt - velocityGain);
        stateOut = new double[9];
        stateOut[0] = p.X + (v.X * dt) + (a.X * positionGain);
        stateOut[1] = p.Y + (v.Y * dt) + (a.Y * positionGain);
        stateOut[2] = p.Z + (v.Z * dt) + (a.Z * positionGain);
        stateOut[3] = v.X + (a.X * velocityGain);
        stateOut[4] = v.Y + (a.Y * velocityGain);
        stateOut[5] = v.Z + (a.Z * velocityGain);
        stateOut[6] = a.X * decay;
        stateOut[7] = a.Y * decay;
        stateOut[8] = a.Z * decay;

        double[,] f = new double[9, 9];
        for (int axis = 0; axis < 3; axis++)
        {
            int pi = axis;
            int vi = 3 + axis;
            int ai = 6 + axis;
            f[pi, pi] = 1.0;
            f[pi, vi] = dt;
            f[pi, ai] = positionGain;
            f[vi, vi] = 1.0;
            f[vi, ai] = velocityGain;
            f[ai, ai] = decay;
        }

        double[,] fp = new double[9, 9];
        for (int r = 0; r < 9; r++)
        {
            for (int c = 0; c < 9; c++)
            {
                double sum = 0.0;
                for (int m = 0; m < 9; m++)
                {
                    sum += f[r, m] * covariance[(m * 9) + c];
                }

                fp[r, c] = sum;
            }
        }

        covarianceOut = new double[81];
        for (int r = 0; r < 9; r++)
        {
            for (int c = 0; c < 9; c++)
            {
                double sum = 0.0;
                for (int m = 0; m < 9; m++)
                {
                    sum += fp[r, m] * f[c, m];
                }

                covarianceOut[(r * 9) + c] = sum;
            }
        }

        double dt2 = dt * dt;
        double dt3 = dt2 * dt;
        double dt4 = dt2 * dt2;
        double[,] q1d =
        {
            { q * dt4 / 4.0, q * dt3 / 2.0, q * dt2 / 2.0 },
            { q * dt3 / 2.0, q * dt2, q * dt },
            { q * dt2 / 2.0, q * dt, q },
        };
        for (int axis = 0; axis < 3; axis++)
        {
            int[] index = { axis, 3 + axis, 6 + axis };
            for (int r = 0; r < 3; r++)
            {
                for (int c = 0; c < 3; c++)
                {
                    covarianceOut[(index[r] * 9) + index[c]] += q1d[r, c];
                }
            }
        }
    }
}

public sealed class Phase4D2FastCiTests
{
    private static double ReferenceDenseProduct(ReadOnlySpan<double> a, ReadOnlySpan<double> b, int row, int column, int dimension)
    {
        double sum = 0.0;
        for (int m = 0; m < dimension; m++)
        {
            sum += a[(row * 9) + m] * b[(m * 9) + column];
        }

        return sum;
    }

    [Fact]
    public void FastCiComputeOmegaIsScaleInvariantAndClamped()
    {
        CovMatrix9 unit = Phase4D2TestKit.DiagonalCovariance(100.0 * 100.0, 20.0 * 20.0, 5.0 * 5.0);
        CovMatrix9 twice = Phase4D2TestKit.DiagonalCovariance(2.0 * 100.0 * 100.0, 2.0 * 20.0 * 20.0, 2.0 * 5.0 * 5.0);
        Phase4D2TestKit.AssertClose(0.5, FastCi.ComputeOmega(in unit, in unit), 0.0, "equal covariances");
        Phase4D2TestKit.AssertClose(2.0 / 3.0, FastCi.ComputeOmega(in unit, in twice), 1e-15, "P2 = 2 P1 => omega 2/3");
        Phase4D2TestKit.AssertClose(1.0 / 3.0, FastCi.ComputeOmega(in twice, in unit), 1e-15, "P1 = 2 P2 => omega 1/3");

        // Raw trace weighting would be dominated by position units; S-normalized traces weight
        // position (0.03 vs 0.12), velocity (3.00 vs 3.00) and acceleration (3.00 vs 3.00) evenly.
        CovMatrix9 p1 = Phase4D2TestKit.DiagonalCovariance(100.0, 400.0, 25.0);
        CovMatrix9 p2 = Phase4D2TestKit.DiagonalCovariance(400.0, 400.0, 25.0);
        double normalizedOmega = FastCi.ComputeOmega(in p1, in p2);
        Phase4D2TestKit.AssertClose(6.12 / 12.15, normalizedOmega, 1e-15, "S-normalized traces");
        double rawOmega = (3.0 * (400.0 + 400.0 + 25.0)) / (3.0 * (100.0 + 400.0 + 25.0) + 3.0 * (400.0 + 400.0 + 25.0));
        Assert.True(Math.Abs(normalizedOmega - rawOmega) > 0.05, "scale-invariant omega must differ from raw trace weighting");
        Assert.True(normalizedOmega >= FastCi.OmegaMin && normalizedOmega <= FastCi.OmegaMax);

        // Acceleration plays no role in the 6x6 mode: huge acceleration variance is ignored.
        CovMatrix9 lowAcc = Phase4D2TestKit.DiagonalCovariance(100.0, 400.0, 25.0);
        CovMatrix9 hugeAcc = Phase4D2TestKit.DiagonalCovariance(400.0, 400.0, 1.0e12);
        Phase4D2TestKit.AssertClose(FastCi.OmegaMax, FastCi.ComputeOmega(in lowAcc, in hugeAcc, true), 0.0, "huge acc variance clamps omega high");
        Phase4D2TestKit.AssertClose(3.12 / 6.15, FastCi.ComputeOmega(in lowAcc, in hugeAcc, false), 1e-15, "6x6 mode ignores acceleration");

        // Clamping in both directions.
        CovMatrix9 tiny = Phase4D2TestKit.DiagonalCovariance(1.0e-6, 1.0e-6, 1.0e-6);
        CovMatrix9 large = Phase4D2TestKit.DiagonalCovariance(1.0e6, 1.0e6, 1.0e6);
        Phase4D2TestKit.AssertClose(FastCi.OmegaMax, FastCi.ComputeOmega(in tiny, in large), 0.0, "uncertain local => omega -> 0.95");
        Phase4D2TestKit.AssertClose(FastCi.OmegaMin, FastCi.ComputeOmega(in large, in tiny), 0.0, "precise local => omega -> 0.05");

        // Degenerate zero traces: deterministic equal split.
        CovMatrix9 zero = default;
        Phase4D2TestKit.AssertClose(0.5, FastCi.ComputeOmega(in zero, in zero), 0.0, "zero traces => 0.5");

        // Non-finite inputs throw.
        CovMatrix9 badDiagonal = unit;
        badDiagonal[0] = double.NaN;
        Assert.Throws<ArgumentOutOfRangeException>(() => FastCi.ComputeOmega(in badDiagonal, in unit));
        CovMatrix9 badOffDiagonal = unit;
        badOffDiagonal[5] = double.PositiveInfinity;
        Assert.Throws<ArgumentOutOfRangeException>(() => FastCi.ComputeOmega(in unit, in badOffDiagonal));
        CovMatrix9 badAcceleration = unit;
        badAcceleration[(6 * 9) + 6] = double.NaN;
        Assert.Throws<ArgumentOutOfRangeException>(() => FastCi.ComputeOmega(in unit, in badAcceleration, true));

        // The 6x6 mode only reads the pos/vel block, so acceleration-only non-finite values are ignored there.
        double omega6 = FastCi.ComputeOmega(in unit, in badAcceleration, false);
        Assert.True(double.IsFinite(omega6) && omega6 >= FastCi.OmegaMin && omega6 <= FastCi.OmegaMax);
    }

    [Fact]
    public void FastCiTryInvertSpdCholeskyInverseIsSymmetricAndAccurate()
    {
        const double eps = FastCi.RegularizationEpsilon;
        CovMatrix9 p = default;
        double[] diagonal = { 400.0, 400.0, 400.0, 25.0, 25.0, 25.0, 4.0, 4.0, 4.0 };
        for (int i = 0; i < 9; i++)
        {
            p[(i * 9) + i] = diagonal[i];
        }

        void SetSym(int r, int c, double value)
        {
            p[(r * 9) + c] = value;
            p[(c * 9) + r] = value;
        }

        SetSym(0, 3, 50.0);
        SetSym(0, 6, 8.0);
        SetSym(3, 6, 3.0);
        SetSym(1, 4, -20.0);
        SetSym(1, 7, -2.0);
        SetSym(4, 7, 1.5);
        SetSym(2, 5, 10.0);
        SetSym(2, 8, 1.0);
        SetSym(5, 8, 0.5);
        SetSym(0, 1, 30.0);
        SetSym(3, 4, -5.0);
        SetSym(6, 7, 0.4);

        double[] inverse = new double[81];
        Assert.True(FastCi.TryInvertSpd(in p, inverse));

        // Exact symmetry of the computed inverse.
        for (int r = 0; r < 9; r++)
        {
            for (int c = 0; c < 9; c++)
            {
                Assert.Equal(inverse[(r * 9) + c], inverse[(c * 9) + r]);
                Assert.True(double.IsFinite(inverse[(r * 9) + c]));
            }
        }

        // (symmetrized P + eps S^2) * inverse == I.
        double[] regularized = new double[81];
        for (int r = 0; r < 9; r++)
        {
            for (int c = 0; c < 9; c++)
            {
                regularized[(r * 9) + c] = 0.5 * (p[(r * 9) + c] + p[(c * 9) + r]);
            }

            regularized[(r * 9) + r] += eps * Phase4D2TestKit.Scale[r] * Phase4D2TestKit.Scale[r];
        }

        for (int r = 0; r < 9; r++)
        {
            for (int c = 0; c < 9; c++)
            {
                double expected = r == c ? 1.0 : 0.0;
                double product = ReferenceDenseProduct(regularized, inverse, r, c, 9);
                Phase4D2TestKit.AssertClose(expected, product, 1e-10, "A_reg * inverse identity");
            }
        }

        // Input asymmetry is handled by averaging P and P^T before factorization.
        double[] asymmetricInverse = new double[81];
        CovMatrix9 q = p;
        q[(0 * 9) + 3] = 10.0;
        q[(3 * 9) + 0] = 30.0;
        Assert.True(FastCi.TryInvertSpd(in q, asymmetricInverse));
        double[] qRegularized = new double[81];
        for (int r = 0; r < 9; r++)
        {
            for (int c = 0; c < 9; c++)
            {
                qRegularized[(r * 9) + c] = 0.5 * (q[(r * 9) + c] + q[(c * 9) + r]);
            }

            qRegularized[(r * 9) + r] += eps * Phase4D2TestKit.Scale[r] * Phase4D2TestKit.Scale[r];
        }

        for (int r = 0; r < 9; r++)
        {
            for (int c = 0; c < 9; c++)
            {
                double product = ReferenceDenseProduct(qRegularized, asymmetricInverse, r, c, 9);
                Phase4D2TestKit.AssertClose(r == c ? 1.0 : 0.0, product, 1e-10, "symmetrized A_reg * inverse identity");
            }
        }

        // 6x6 position/velocity subblock inversion: acceleration rows/cols are zero.
        double[] inverse6 = new double[81];
        for (int i = 0; i < 81; i++)
        {
            inverse6[i] = 12345.0;
        }

        Assert.True(FastCi.TryInvertSpd(in p, inverse6, false));
        for (int r = 0; r < 9; r++)
        {
            for (int c = 0; c < 9; c++)
            {
                if (r >= 6 || c >= 6)
                {
                    Assert.Equal(0.0, inverse6[(r * 9) + c]);
                }
            }
        }

        for (int r = 0; r < 6; r++)
        {
            for (int c = 0; c < 6; c++)
            {
                double product = ReferenceDenseProduct(regularized, inverse6, r, c, 6);
                Phase4D2TestKit.AssertClose(r == c ? 1.0 : 0.0, product, 1e-10, "A6_reg * inverse6 identity");
            }
        }

        // The subblock inverse is not the top-left of the full 9x9 inverse (cross terms exist).
        Assert.True(Math.Abs(inverse6[(0 * 9) + 0] - inverse[(0 * 9) + 0]) > 1e-9);

        // Zero covariance is rescued by the scaled diagonal jitter: diag(eps S^2) = (0.01, 4e-4, 2.5e-5).
        CovMatrix9 zero = default;
        double[] zeroInverse = new double[81];
        Assert.True(FastCi.TryInvertSpd(in zero, zeroInverse));
        double[] expectedZeroInverse = { 100.0, 100.0, 100.0, 2500.0, 2500.0, 2500.0, 40_000.0, 40_000.0, 40_000.0 };
        for (int r = 0; r < 9; r++)
        {
            for (int c = 0; c < 9; c++)
            {
                double expected = r == c ? expectedZeroInverse[r] : 0.0;
                Phase4D2TestKit.AssertClose(expected, zeroInverse[(r * 9) + c], Math.Abs(expected) * 1e-12 + 1e-12, "jitter-only inverse");
            }
        }

        // Non-finite inputs throw ArgumentOutOfRangeException; short destinations throw ArgumentException.
        CovMatrix9 bad = p;
        bad[(2 * 9) + 4] = double.NaN;
        Assert.Throws<ArgumentOutOfRangeException>(() => FastCi.TryInvertSpd(in bad, inverse));
        CovMatrix9 badAcc = zero;
        badAcc[(7 * 9) + 7] = double.PositiveInfinity;
        Assert.Throws<ArgumentOutOfRangeException>(() => FastCi.TryInvertSpd(in badAcc, inverse, true));
        Assert.True(FastCi.TryInvertSpd(in badAcc, inverse, false));
        Assert.Throws<ArgumentException>(() => FastCi.TryInvertSpd(in p, new double[80]));
        Assert.Throws<ArgumentException>(() => FastCi.TryInvertSpd(in p, new double[36], false));
    }

    [Fact]
    public void FastCiTryInvertSpdRejectsNonSpdAfterJitterGuard()
    {
        // First position variance is -1: even after +0.01 jitter the leading pivot is negative.
        CovMatrix9 indefinite = default;
        indefinite[0] = -1.0;
        indefinite[(1 * 9) + 1] = 1.0;
        double[] inverse = new double[81];
        for (int i = 0; i < 81; i++)
        {
            inverse[i] = 99.0;
        }

#if SIM_INVARIANTS
        Assert.Throws<InvalidOperationException>(() => FastCi.TryInvertSpd(in indefinite, inverse));
#else
        Assert.False(FastCi.TryInvertSpd(in indefinite, inverse));
        for (int i = 0; i < 81; i++)
        {
            Assert.Equal(0.0, inverse[i]);
        }
#endif
    }

    [Fact]
    public void FastCiShouldSkipFusionAppliesExactRumorRule()
    {
        const ulong a = 0b001UL;
        const ulong b = 0b010UL;
        const ulong c = 0b100UL;
        const ulong ab = a | b;
        const ulong abc = a | b | c;
        const ulong abcd = abc | 0b1000UL;

        // Subset contributor mask AND incoming tick <= local last-fused tick => skip.
        Assert.True(FastCi.ShouldSkipFusion(abc, 10U, ab, 10U));
        Assert.True(FastCi.ShouldSkipFusion(abc, 10U, ab, 9U));
        Assert.True(FastCi.ShouldSkipFusion(abc, 10U, abc, 5U));
        Assert.True(FastCi.ShouldSkipFusion(abc, 10U, 0UL, 0U));
        Assert.True(FastCi.ShouldSkipFusion(0UL, 0U, 0UL, 0U));
        Assert.True(FastCi.ShouldSkipFusion(0UL, 5U, 0UL, 5U));

        // Same contributors but a strictly newer source tick are not an echo.
        Assert.False(FastCi.ShouldSkipFusion(abc, 10U, ab, 11U));
        Assert.False(FastCi.ShouldSkipFusion(abc, 10U, abc, 11U));
        Assert.False(FastCi.ShouldSkipFusion(0UL, 5U, 0UL, 6U));

        // Any contributor bit absent locally is new information even from an older tick.
        Assert.False(FastCi.ShouldSkipFusion(abc, 10U, abcd, 10U));
        Assert.False(FastCi.ShouldSkipFusion(abc, 10U, abcd, 1U));
        Assert.False(FastCi.ShouldSkipFusion(0UL, 0U, a, 0U));
        Assert.False(FastCi.ShouldSkipFusion(ab, 50U, a | c, 100U));

        // High bit (participant 63) is treated as a full 64-bit mask.
        const ulong highBit = 0x8000_0000_0000_0000UL;
        Assert.True(FastCi.ShouldSkipFusion(highBit, 7U, highBit, 7U));
        Assert.False(FastCi.ShouldSkipFusion(0UL, 7U, highBit, 3U));
        Assert.False(FastCi.ShouldSkipFusion(highBit, 7U, highBit | 1UL, 3U));
        Assert.True(FastCi.ShouldSkipFusion(ulong.MaxValue, uint.MaxValue, highBit, uint.MaxValue));
    }

    [Fact]
    public void FastCiFuseMatchesScaleInvariantClosedFormAndMetadataRules()
    {
        Track3D local = Phase4D2TestKit.MakeTrack() with
        {
            TrackId = 5,
            PositionM = new Vec3d(10_000.0, 5_000.0, 8_000.0),
            VelocityMps = new Vec3d(100.0, -50.0, 10.0),
            AccelerationMps2 = new Vec3d(2.0, -1.0, 0.5),
            Covariance = Phase4D2TestKit.Diagonal9(300.0, 200.0, 150.0, 20.0, 15.0, 10.0, 2.0, 3.0, 4.0),
            ContributorMask = 0b001UL,
            LastFusedTick = 7U,
            TimestampTick = 100U,
            TimestampS = 100.0,
            Confidence = TrackConfidence.Nominal,
        };
        Track3D incoming = Phase4D2TestKit.MakeTrack() with
        {
            TrackId = 42,
            SourceDomain = SensorDomain.Datalink,
            PositionM = new Vec3d(9_000.0, 5_100.0, 7_900.0),
            VelocityMps = new Vec3d(120.0, -40.0, 8.0),
            AccelerationMps2 = new Vec3d(4.0, -2.0, 1.0),
            Covariance = Phase4D2TestKit.Diagonal9(500.0, 100.0, 800.0, 40.0, 8.0, 30.0, 6.0, 1.0, 9.0),
            MeasurementMask = MeasurementMask.Range | MeasurementMask.Azimuth | MeasurementMask.Elevation,
            ContributorMask = 0b010UL,
            LastFusedTick = 3U,
            TimestampTick = 90U,
            TimestampS = 95.0,
            Confidence = TrackConfidence.Nominal,
        };

        Track3D fused = FastCi.Fuse(in local, in incoming);

        double expectedOmega = Phase4D2TestKit.ExpectedOmega(in local.Covariance, in incoming.Covariance, 9);
        double[] expectedState;
        double[] expectedCovariance;
        Phase4D2TestKit.ExpectedDiagonalFusion(
            in local.Covariance,
            Phase4D2TestKit.StateArray(in local, 9),
            in incoming.Covariance,
            Phase4D2TestKit.StateArray(in incoming, 9),
            expectedOmega,
            9,
            out expectedState,
            out expectedCovariance);

        for (int i = 0; i < 9; i++)
        {
            switch (i)
            {
                case 0:
                    Phase4D2TestKit.AssertClose(expectedState[i], fused.PositionM.X, 1e-7, "fused pos x");
                    break;
                case 1:
                    Phase4D2TestKit.AssertClose(expectedState[i], fused.PositionM.Y, 1e-7, "fused pos y");
                    break;
                case 2:
                    Phase4D2TestKit.AssertClose(expectedState[i], fused.PositionM.Z, 1e-7, "fused pos z");
                    break;
                case 3:
                    Phase4D2TestKit.AssertClose(expectedState[i], fused.VelocityMps.X, 1e-8, "fused vel x");
                    break;
                case 4:
                    Phase4D2TestKit.AssertClose(expectedState[i], fused.VelocityMps.Y, 1e-8, "fused vel y");
                    break;
                case 5:
                    Phase4D2TestKit.AssertClose(expectedState[i], fused.VelocityMps.Z, 1e-8, "fused vel z");
                    break;
                case 6:
                    Phase4D2TestKit.AssertClose(expectedState[i], fused.AccelerationMps2.X, 1e-9, "fused acc x");
                    break;
                case 7:
                    Phase4D2TestKit.AssertClose(expectedState[i], fused.AccelerationMps2.Y, 1e-9, "fused acc y");
                    break;
                default:
                    Phase4D2TestKit.AssertClose(expectedState[i], fused.AccelerationMps2.Z, 1e-9, "fused acc z");
                    break;
            }
        }

        for (int r = 0; r < 9; r++)
        {
            for (int c = 0; c < 9; c++)
            {
                Phase4D2TestKit.AssertClose(expectedCovariance[(r * 9) + c], fused.Covariance[(r * 9) + c], 1e-8, "fused covariance entry");
            }
        }

        // Fresh onboard track has smaller normalized trace than offboard track => omega > 0.6.
        Assert.True(expectedOmega > 0.6 && expectedOmega <= FastCi.OmegaMax);
        Phase4D2TestKit.AssertSpd(in fused.Covariance, "fused full covariance");

        // Metadata contract.
        Assert.Equal(local.TrackId, fused.TrackId);
        Assert.True(fused.Valid);
        Assert.Equal(local.State, fused.State);
        Assert.Equal(TrackConfidence.Nominal, fused.Confidence);
        Assert.Equal(SensorDomain.Radar, fused.SourceDomain);
        Assert.Equal(MeasurementMask.Range | MeasurementMask.Azimuth | MeasurementMask.Elevation | MeasurementMask.Doppler, fused.MeasurementMask);
        Assert.True(fused.HasValidRange);
        Assert.True(fused.HasAcceleration);
        Assert.Equal(0b011UL, fused.ContributorMask);
        Assert.Equal(90U, fused.LastFusedTick);
        Assert.Equal(100U, fused.TimestampTick);
        Assert.Equal(100.0, fused.TimestampS);

        // TimestampS takes the newer of the two even when the local tick is preserved.
        Track3D newerIncoming = incoming with { TimestampS = 101.5, TimestampTick = 91U };
        Track3D fusedNewer = FastCi.Fuse(in local, in newerIncoming);
        Assert.Equal(101.5, fusedNewer.TimestampS);
        Assert.Equal(100U, fusedNewer.TimestampTick);
        Assert.Equal(91U, fusedNewer.LastFusedTick);

        // Confidence is Nominal only when both inputs are Nominal.
        Track3D ambiguousLocal = local with { Confidence = TrackConfidence.TentativeGhostAmbiguous };
        Assert.Equal(TrackConfidence.TentativeGhostAmbiguous, FastCi.Fuse(in ambiguousLocal, in incoming).Confidence);
        Assert.Equal(TrackConfidence.TentativeGhostAmbiguous, FastCi.Fuse(in local, in ambiguousLocal).Confidence);
        Assert.Equal(TrackConfidence.Nominal, FastCi.Fuse(in local, in incoming).Confidence);

        // MeasurementMask / HasValidRange / ContributorMask are unions; SourceDomain stays local.
        Track3D rangeMaskedIncoming = incoming with { MeasurementMask = MeasurementMask.Azimuth, HasValidRange = false };
        Track3D fusedMask = FastCi.Fuse(in local, in rangeMaskedIncoming);
        Assert.Equal(local.MeasurementMask | MeasurementMask.Azimuth, fusedMask.MeasurementMask);
        Assert.True(fusedMask.HasValidRange);
        Track3D rangeMaskedLocal = local with { MeasurementMask = MeasurementMask.Range, HasValidRange = false };
        Track3D fusedMask2 = FastCi.Fuse(in rangeMaskedLocal, in rangeMaskedIncoming);
        Assert.Equal(MeasurementMask.Range | MeasurementMask.Azimuth, fusedMask2.MeasurementMask);
        Assert.False(fusedMask2.HasValidRange);

        // FuseWithOmega(0.5) is identical to Fuse when both covariances match (ComputeOmega == 0.5).
        Track3D incomingSameCov = incoming with { Covariance = local.Covariance, TimestampTick = 101U };
        Track3D viaFuse = FastCi.Fuse(in local, in incomingSameCov);
        Track3D viaExplicit = FastCi.FuseWithOmega(in local, in incomingSameCov, 0.5);
        Phase4D2TestKit.AssertTrackEqual(in viaFuse, in viaExplicit);

        // Explicit omega endpoints follow the regularized formula: Yf = Y2 (omega 0) / Y1 (omega 1).
        foreach (double omega in new[] { 0.0, 0.25, 0.75, 1.0 })
        {
            Track3D endpoint = FastCi.FuseWithOmega(in local, in incoming, omega);
            double[] endpointState;
            double[] endpointCov;
            Phase4D2TestKit.ExpectedDiagonalFusion(
                in local.Covariance,
                Phase4D2TestKit.StateArray(in local, 9),
                in incoming.Covariance,
                Phase4D2TestKit.StateArray(in incoming, 9),
                omega,
                9,
                out endpointState,
                out endpointCov);
            Phase4D2TestKit.AssertClose(endpointState[0], endpoint.PositionM.X, 1e-7, "explicit omega fused pos x");
            Phase4D2TestKit.AssertClose(endpointState[6], endpoint.AccelerationMps2.X, 1e-9, "explicit omega fused acc x");
            Phase4D2TestKit.AssertClose(endpointCov[(0 * 9) + 0], endpoint.Covariance[0], 1e-8, "explicit omega fused pos var");
            Phase4D2TestKit.AssertClose(endpointCov[(6 * 9) + 6], endpoint.Covariance[(6 * 9) + 6], 1e-9, "explicit omega fused acc var");
            Phase4D2TestKit.AssertSpd(in endpoint.Covariance, "explicit omega fused covariance");
        }

        Assert.Throws<ArgumentOutOfRangeException>(() => FastCi.FuseWithOmega(in local, in incoming, -0.01));
        Assert.Throws<ArgumentOutOfRangeException>(() => FastCi.FuseWithOmega(in local, in incoming, 1.01));
        Assert.Throws<ArgumentOutOfRangeException>(() => FastCi.FuseWithOmega(in local, in incoming, double.NaN));
        Assert.Throws<ArgumentOutOfRangeException>(() => FastCi.FuseWithOmega(in local, in incoming, double.PositiveInfinity));
    }

    [Fact]
    public void FastCiFuseSkipsRumorEchoesAndAdoptsIncomingWhenLocalInvalid()
    {
        Track3D local = Phase4D2TestKit.MakeTrack() with
        {
            TrackId = 5,
            PositionM = new Vec3d(10_000.0, 5_000.0, 8_000.0),
            ContributorMask = 0b011UL,
            LastFusedTick = 50U,
            TimestampTick = 50U,
            TimestampS = 50.0,
        };
        Track3D incomingEcho = Phase4D2TestKit.MakeTrack() with
        {
            TrackId = 99,
            PositionM = new Vec3d(20_000.0, 9_000.0, 1_000.0),
            VelocityMps = new Vec3d(-300.0, 200.0, -40.0),
            AccelerationMps2 = new Vec3d(-9.0, 8.0, 7.0),
            Covariance = Phase4D2TestKit.DiagonalCovariance(10.0, 2.0, 1.0),
            ContributorMask = 0b001UL,
            LastFusedTick = 49U,
            TimestampTick = 50U,
            TimestampS = 200.0,
        };

        // Echo: subset contributors and source tick <= local LastFusedTick => bit-exact local.
        Track3D echoResult = FastCi.Fuse(in local, in incomingEcho);
        Track3D olderEcho = incomingEcho with { TimestampTick = 49U };
        Track3D olderEchoResult = FastCi.Fuse(in local, in olderEcho);
        Track3D subsetEcho = incomingEcho with { ContributorMask = 0b011UL, TimestampTick = 50U };
        Track3D subsetEchoResult = FastCi.Fuse(in local, in subsetEcho);
        Track3D omegaEchoResult = FastCi.FuseWithOmega(in local, in incomingEcho, 0.5);
        Phase4D2TestKit.AssertTrackEqual(in local, in echoResult);
        Phase4D2TestKit.AssertTrackEqual(in local, in olderEchoResult);
        Phase4D2TestKit.AssertTrackEqual(in local, in subsetEchoResult);
        Phase4D2TestKit.AssertTrackEqual(in local, in omegaEchoResult);

        // New contributor bit with an older source tick is NOT an echo and fuses.
        Track3D newContributor = incomingEcho with { ContributorMask = 0b111UL, TimestampTick = 40U, LastFusedTick = 3U };
        Track3D fusedNewContributor = FastCi.Fuse(in local, in newContributor);
        Assert.Equal(0b111UL, fusedNewContributor.ContributorMask);
        Assert.Equal(50U, fusedNewContributor.LastFusedTick);
        Assert.Equal(50U, fusedNewContributor.TimestampTick);
        Assert.True(fusedNewContributor.PositionM.X > local.PositionM.X && fusedNewContributor.PositionM.X < newContributor.PositionM.X);

        // Same contributors but a newer source tick is not an echo either and advances LastFusedTick.
        Track3D newerSameContributors = incomingEcho with { TimestampTick = 51U, LastFusedTick = 50U };
        Track3D fusedNewerTick = FastCi.Fuse(in local, in newerSameContributors);
        Assert.Equal(0b011UL, fusedNewerTick.ContributorMask);
        Assert.Equal(51U, fusedNewerTick.LastFusedTick);
        Assert.Equal(50U, fusedNewerTick.TimestampTick);

        // A valid local track ignores an invalid incoming track.
        Track3D invalidIncoming = incomingEcho with { Valid = false, ContributorMask = 0b100UL, TimestampTick = 999U };
        Track3D invalidIncomingResult = FastCi.Fuse(in local, in invalidIncoming);
        Phase4D2TestKit.AssertTrackEqual(in local, in invalidIncomingResult);

        // Local invalid: incoming is adopted. TrackId falls back to incoming's when local's is zero.
        Track3D invalidLocalZeroId = Phase4D2TestKit.MakeTrack() with
        {
            Valid = false,
            TrackId = 0U,
            ContributorMask = 0UL,
            LastFusedTick = 0U,
            TimestampTick = 0U,
            TimestampS = 0.0,
        };
        Track3D incoming = Phase4D2TestKit.MakeTrack() with
        {
            TrackId = 42,
            Valid = true,
            State = TrackLifecycleState.Tentative,
            Confidence = TrackConfidence.TentativeGhostAmbiguous,
            SourceDomain = SensorDomain.Datalink,
            MeasurementMask = MeasurementMask.Range | MeasurementMask.Azimuth | MeasurementMask.Elevation,
            HasAcceleration = true,
            PositionM = new Vec3d(21_000.0, -3_000.0, 4_000.0),
            VelocityMps = new Vec3d(-120.0, 80.0, -15.0),
            AccelerationMps2 = new Vec3d(-3.0, 2.5, 1.25),
            Covariance = Phase4D2TestKit.DiagonalCovariance(900.0, 64.0, 9.0),
            ContributorMask = 0b100UL,
            LastFusedTick = 3U,
            TimestampTick = 77U,
            TimestampS = 38.5,
        };
        Track3D adopted = FastCi.Fuse(in invalidLocalZeroId, in incoming);
        Track3D expectedAdopted = incoming with { LastFusedTick = 77U };
        Phase4D2TestKit.AssertTrackEqual(in expectedAdopted, in adopted);

        // Nonzero local TrackId is preserved, LastFusedTick is max(local, incoming.LastFusedTick, incoming.TimestampTick).
        Track3D invalidLocalWithId = invalidLocalZeroId with { TrackId = 9U, LastFusedTick = 100U, TimestampS = 200.0, PositionM = new Vec3d(1.0, 2.0, 3.0) };
        Track3D adoptedWithLocalId = FastCi.Fuse(in invalidLocalWithId, in incoming);
        Track3D expectedWithLocalId = incoming with { TrackId = 9U, LastFusedTick = 100U };
        Phase4D2TestKit.AssertTrackEqual(in expectedWithLocalId, in adoptedWithLocalId);
        Assert.Equal(38.5, adoptedWithLocalId.TimestampS);
        Assert.Equal(77U, adoptedWithLocalId.TimestampTick);

        // Local invalid and incoming invalid: still normalized adoption with Valid=false.
        Track3D invalidIncomingForAdoption = incoming with { Valid = false };
        Track3D adoptedInvalid = FastCi.Fuse(in invalidLocalZeroId, in invalidIncomingForAdoption);
        Assert.False(adoptedInvalid.Valid);
        Assert.Equal(42U, adoptedInvalid.TrackId);
        Assert.Equal(77U, adoptedInvalid.LastFusedTick);
        Assert.Equal(incoming.PositionM.X, adoptedInvalid.PositionM.X);

        // FuseWithOmega uses the same echo/adoption gates.
        Track3D adoptedWithLocalIdOmega = FastCi.FuseWithOmega(in invalidLocalWithId, in incoming, 0.25);
        Track3D adoptedZeroId = FastCi.FuseWithOmega(in invalidLocalZeroId, in incoming, 0.25);
        Phase4D2TestKit.AssertTrackEqual(in expectedWithLocalId, in adoptedWithLocalIdOmega);
        Phase4D2TestKit.AssertTrackEqual(in expectedAdopted, in adoptedZeroId);
    }

    [Fact]
    public void FastCiFuseValidatesInputsUpFront()
    {
        Track3D good = Phase4D2TestKit.MakeTrack();
        Track3D[] badTracks =
        {
            good with { PositionM = new Vec3d(double.NaN, 0.0, 0.0) },
            good with { VelocityMps = new Vec3d(0.0, double.PositiveInfinity, 0.0) },
            good with { AccelerationMps2 = new Vec3d(0.0, 0.0, double.NegativeInfinity) },
            good with { Covariance = Phase4D2TestKit.DiagonalCovariance(double.NaN, 25.0, 4.0) },
            good with { Covariance = Phase4D2TestKit.DiagonalCovariance(400.0, 25.0, double.PositiveInfinity) },
            good with { TimestampS = double.NaN },
            good with { TimestampS = double.PositiveInfinity },
            good with { TimestampS = -0.001 },
        };

        foreach (Track3D bad in badTracks)
        {
            Assert.Throws<ArgumentOutOfRangeException>(() => FastCi.Fuse(in bad, in good));
            Assert.Throws<ArgumentOutOfRangeException>(() => FastCi.Fuse(in good, in bad));
            Assert.Throws<ArgumentOutOfRangeException>(() => FastCi.FuseWithOmega(in bad, in good, 0.5));
            Track3D invalidLocal = good with { Valid = false };
            Assert.Throws<ArgumentOutOfRangeException>(() => FastCi.Fuse(in invalidLocal, in bad));
        }

        // Every off-diagonal covariance entry is validated too.
        Track3D badOffDiagonal = good;
        badOffDiagonal.Covariance[(8 * 9) + 0] = double.NaN;
        Assert.Throws<ArgumentOutOfRangeException>(() => FastCi.Fuse(in good, in badOffDiagonal));

        // Reasonable boundary values are accepted (zero timestamp, negative velocity/acceleration).
        Track3D boundary = good with
        {
            VelocityMps = new Vec3d(-1000.0, 0.0, -0.0),
            AccelerationMps2 = new Vec3d(-9.81, 0.0, 9.81),
            TimestampS = 0.0,
            LastFusedTick = 0U,
            ContributorMask = 0b010UL,
        };
        Track3D fused = FastCi.Fuse(in good, in boundary);
        Assert.True(Phase4D2TestKit.IsFiniteVec(in fused.PositionM));
        Assert.True(Phase4D2TestKit.IsFiniteCov(in fused.Covariance));
    }

    [Fact]
    public void FastCiFuseSixBySixModePreservesLocalAccelerationAndZeroesCrossCoupling()
    {
        CovMatrix9 localCovariance = Phase4D2TestKit.Diagonal9(300.0, 200.0, 150.0, 20.0, 15.0, 10.0, 2.0, 3.0, 4.0);
        localCovariance[(6 * 9) + 7] = 0.3;
        localCovariance[(7 * 9) + 6] = 0.3;
        localCovariance[(7 * 9) + 8] = -0.1;
        localCovariance[(8 * 9) + 7] = -0.1;
        localCovariance[(0 * 9) + 6] = 1.5;
        localCovariance[(6 * 9) + 0] = 1.5;
        localCovariance[(4 * 9) + 7] = -0.4;
        localCovariance[(7 * 9) + 4] = -0.4;

        CovMatrix9 incomingCovariance = Phase4D2TestKit.Diagonal9(500.0, 100.0, 800.0, 40.0, 8.0, 30.0, 100.0, 120.0, 140.0);
        incomingCovariance[(6 * 9) + 7] = 5.0;
        incomingCovariance[(7 * 9) + 6] = 5.0;

        Track3D local = Phase4D2TestKit.MakeTrack() with
        {
            HasAcceleration = true,
            AccelerationMps2 = new Vec3d(2.0, -1.0, 0.5),
            Covariance = localCovariance,
            ContributorMask = 0b001UL,
            LastFusedTick = 1U,
            TimestampTick = 10U,
            TimestampS = 1.0,
        };
        Track3D incoming = Phase4D2TestKit.MakeTrack() with
        {
            TrackId = 2,
            SourceDomain = SensorDomain.Datalink,
            HasAcceleration = false,
            PositionM = new Vec3d(10_500.0, 4_900.0, 8_050.0),
            VelocityMps = new Vec3d(90.0, -55.0, 12.0),
            AccelerationMps2 = new Vec3d(50.0, -60.0, 70.0),
            Covariance = incomingCovariance,
            ContributorMask = 0b010UL,
            LastFusedTick = 2U,
            TimestampTick = 11U,
            TimestampS = 1.1,
        };

        // Either side lacking acceleration => 6x6 fusion even with includeAcceleration=true.
        Track3D fused = FastCi.Fuse(in local, in incoming);
        Assert.True(fused.HasAcceleration);
        Assert.Equal(local.AccelerationMps2.X, fused.AccelerationMps2.X);
        Assert.Equal(local.AccelerationMps2.Y, fused.AccelerationMps2.Y);
        Assert.Equal(local.AccelerationMps2.Z, fused.AccelerationMps2.Z);

        double expectedOmega = Phase4D2TestKit.ExpectedOmega(in localCovariance, in incomingCovariance, 6);
        double[] expectedState;
        double[] expectedCovariance;
        Phase4D2TestKit.ExpectedDiagonalFusion(
            in localCovariance,
            Phase4D2TestKit.StateArray(in local, 9),
            in incomingCovariance,
            Phase4D2TestKit.StateArray(in incoming, 9),
            expectedOmega,
            6,
            out expectedState,
            out expectedCovariance);
        Phase4D2TestKit.AssertClose(expectedState[0], fused.PositionM.X, 1e-7, "6x6 fused pos x");
        Phase4D2TestKit.AssertClose(expectedState[1], fused.PositionM.Y, 1e-7, "6x6 fused pos y");
        Phase4D2TestKit.AssertClose(expectedState[2], fused.PositionM.Z, 1e-7, "6x6 fused pos z");
        Phase4D2TestKit.AssertClose(expectedState[3], fused.VelocityMps.X, 1e-8, "6x6 fused vel x");
        Phase4D2TestKit.AssertClose(expectedState[4], fused.VelocityMps.Y, 1e-8, "6x6 fused vel y");
        Phase4D2TestKit.AssertClose(expectedState[5], fused.VelocityMps.Z, 1e-8, "6x6 fused vel z");

        for (int r = 0; r < 9; r++)
        {
            for (int c = 0; c < 9; c++)
            {
                double expected;
                if (r < 6 && c < 6)
                {
                    expected = expectedCovariance[(r * 9) + c];
                }
                else if (r >= 6 && c >= 6)
                {
                    // Local acceleration covariance block is preserved (already symmetric here).
                    expected = localCovariance[(r * 9) + c];
                }
                else
                {
                    expected = 0.0;
                }

                Phase4D2TestKit.AssertClose(expected, fused.Covariance[(r * 9) + c], 1e-8, "6x6 output covariance layout");
            }
        }

        Phase4D2TestKit.AssertSpd(in fused.Covariance, "6x6 fused covariance with preserved local acceleration block");

        // includeAcceleration=false also forces 6x6 even when both tracks carry acceleration.
        Track3D incomingWithAcc = incoming with { HasAcceleration = true, Covariance = incomingCovariance };
        Track3D bothAccelerating = FastCi.Fuse(in local, in incomingWithAcc, false);
        Assert.True(bothAccelerating.HasAcceleration);
        Assert.Equal(local.AccelerationMps2.X, bothAccelerating.AccelerationMps2.X);
        Assert.Equal(0.0, bothAccelerating.Covariance[(0 * 9) + 6]);
        Assert.Equal(0.0, bothAccelerating.Covariance[(6 * 9) + 0]);
        Assert.Equal(0.0, bothAccelerating.Covariance[(4 * 9) + 7]);
        Assert.Equal(0.0, bothAccelerating.Covariance[(7 * 9) + 4]);
        Phase4D2TestKit.AssertClose(expectedState[0], bothAccelerating.PositionM.X, 1e-7, "includeAcceleration=false uses 6x6");
        Phase4D2TestKit.AssertSpd(in bothAccelerating.Covariance, "includeAcceleration=false covariance");

        // Local acceleration unmeasured: local acceleration block is preserved and the flag stays false,
        // even though the incoming track carries acceleration and a different acceleration covariance.
        CovMatrix9 localUnmeasuredAcc = Phase4D2TestKit.DiagonalCovariance(250.0, 16.0, 10.0);
        localUnmeasuredAcc[(6 * 9) + 7] = 0.5;
        localUnmeasuredAcc[(7 * 9) + 6] = 0.5;
        Track3D localNoAcc = local with
        {
            HasAcceleration = false,
            AccelerationMps2 = new Vec3d(0.0, 0.0, 0.0),
            Covariance = localUnmeasuredAcc,
        };
        Track3D fusedLocalNoAcc = FastCi.Fuse(in localNoAcc, in incomingWithAcc);
        Assert.False(fusedLocalNoAcc.HasAcceleration);
        Assert.Equal(0.0, fusedLocalNoAcc.AccelerationMps2.X);
        Assert.Equal(0.0, fusedLocalNoAcc.AccelerationMps2.Y);
        Assert.Equal(0.0, fusedLocalNoAcc.AccelerationMps2.Z);
        for (int r = 6; r < 9; r++)
        {
            for (int c = 6; c < 9; c++)
            {
                Assert.Equal(localUnmeasuredAcc[(r * 9) + c], fusedLocalNoAcc.Covariance[(r * 9) + c]);
            }
        }

        for (int r = 0; r < 6; r++)
        {
            for (int c = 6; c < 9; c++)
            {
                Assert.Equal(0.0, fusedLocalNoAcc.Covariance[(r * 9) + c]);
                Assert.Equal(0.0, fusedLocalNoAcc.Covariance[(c * 9) + r]);
            }
        }

        // The pos/vel output equals an explicit 6x6 fusion of the two pos/vel blocks.
        double[] expectedStateNoAcc;
        double[] expectedCovNoAcc;
        Phase4D2TestKit.ExpectedDiagonalFusion(
            in localUnmeasuredAcc,
            Phase4D2TestKit.StateArray(in localNoAcc, 9),
            in incomingCovariance,
            Phase4D2TestKit.StateArray(in incoming, 9),
            Phase4D2TestKit.ExpectedOmega(in localUnmeasuredAcc, in incomingCovariance, 6),
            6,
            out expectedStateNoAcc,
            out expectedCovNoAcc);
        Phase4D2TestKit.AssertClose(expectedStateNoAcc[0], fusedLocalNoAcc.PositionM.X, 1e-7, "local-unmeasured pos x");
        Phase4D2TestKit.AssertClose(expectedStateNoAcc[3], fusedLocalNoAcc.VelocityMps.X, 1e-8, "local-unmeasured vel x");
        Phase4D2TestKit.AssertClose(expectedCovNoAcc[(1 * 9) + 1], fusedLocalNoAcc.Covariance[(1 * 9) + 1], 1e-8, "local-unmeasured pos y variance");

        // Asymmetric local acceleration block is symmetrized on output.
        CovMatrix9 asymmetricLocal = localCovariance;
        asymmetricLocal[(6 * 9) + 7] = 0.2;
        asymmetricLocal[(7 * 9) + 6] = 0.8;
        asymmetricLocal[(0 * 9) + 6] = 9.0;
        asymmetricLocal[(6 * 9) + 0] = -9.0;
        Track3D asymmetricLocalTrack = local with { Covariance = asymmetricLocal };
        Track3D fusedAsymmetric = FastCi.Fuse(in asymmetricLocalTrack, in incoming);
        Phase4D2TestKit.AssertClose(0.5, fusedAsymmetric.Covariance[(6 * 9) + 7], 0.0, "acc off-diagonal averaged");
        Phase4D2TestKit.AssertClose(0.5, fusedAsymmetric.Covariance[(7 * 9) + 6], 0.0, "acc off-diagonal mirrored");
        Assert.Equal(0.0, fusedAsymmetric.Covariance[(0 * 9) + 6]);
        Assert.Equal(0.0, fusedAsymmetric.Covariance[(6 * 9) + 0]);
    }

    [Fact]
    public void FastCiCyclicThreeNodeMeshRumorFilterPreventsCovarianceCollapseVersusNaiveControl()
    {
        const int nodeCount = 3;
        const int ticks = 240;
        const double stepS = 0.05;
        double[] offsets = { -100.0, 0.0, 100.0 };

        // ---- Rumor-filtered 3-node mesh (world-like precheck on raw packet + OOSM + Fast CI) ----
        Track3D[] filtered = new Track3D[nodeCount];
        DatalinkTrackPacket[] filteredOutgoing = new DatalinkTrackPacket[nodeCount];
        for (int node = 0; node < nodeCount; node++)
        {
            filtered[node] = Phase4D2TestKit.MakeTrack() with
            {
                TrackId = (uint)(node + 1),
                PositionM = new Vec3d(10_000.0 + offsets[node], 5_000.0, 8_000.0),
                VelocityMps = new Vec3d(100.0, -50.0, 10.0),
                AccelerationMps2 = new Vec3d(2.0, -1.0, 0.5),
                Covariance = Phase4D2TestKit.DiagonalCovariance(400.0, 25.0, 4.0),
                ContributorMask = 1UL << node,
                LastFusedTick = 0U,
                TimestampTick = 0U,
                TimestampS = 0.0,
            };
            filteredOutgoing[node] = BuildOutgoingPacket(filtered[node], node, deliveryTick: 1U);
        }

        int[] fusedCount = new int[nodeCount];
        int[] skippedCount = new int[nodeCount];
        for (int tick = 1; tick <= ticks; tick++)
        {
            double currentTimeS = tick * stepS;
            Track3D[] nextOutgoing = new Track3D[nodeCount];
            for (int node = 0; node < nodeCount; node++)
            {
                Track3D local = filtered[node];
                for (int sender = 0; sender < nodeCount; sender++)
                {
                    if (sender == node)
                    {
                        continue;
                    }

                    DatalinkTrackPacket packet = filteredOutgoing[sender];
                    // World wiring performs the rumor check on the raw packet's source tick BEFORE OOSM.
                    if (FastCi.ShouldSkipFusion(local.ContributorMask, local.LastFusedTick, packet.ContributorMask, packet.TimestampTick))
                    {
                        skippedCount[node]++;
                        continue;
                    }

                    Assert.True(OosmPropagator.TryForwardPropagate(in packet, currentTimeS, (uint)tick, out Track3D propagated));
                    local = FastCi.Fuse(in local, in propagated);
                    fusedCount[node]++;
                }

                nextOutgoing[node] = local;
            }

            for (int node = 0; node < nodeCount; node++)
            {
                filtered[node] = nextOutgoing[node];
                filteredOutgoing[node] = BuildOutgoingPacket(filtered[node], node, deliveryTick: (uint)(tick + 1));
            }
        }

        for (int node = 0; node < nodeCount; node++)
        {
            Assert.Equal(0b111UL, filtered[node].ContributorMask);
            Assert.Equal(2, fusedCount[node]);
            Assert.Equal(2 * (ticks - 1), skippedCount[node]);
            Assert.True(filtered[node].Valid);
            Assert.True(Phase4D2TestKit.IsFiniteCov(in filtered[node].Covariance));
            Phase4D2TestKit.AssertSpd(in filtered[node].Covariance, "rumor-filtered mesh covariance");
            Assert.True(filtered[node].Covariance[0] > 300.0, "CI-fused position variance must not collapse");
            Assert.True(filtered[node].Covariance[(3 * 9) + 3] > 15.0, "CI-fused velocity variance must not collapse");
        }

        double filteredPositionVariance = (filtered[0].Covariance[0] + filtered[0].Covariance[(1 * 9) + 1] + filtered[0].Covariance[(2 * 9) + 2]) / 3.0;
        Assert.True(Math.Abs(filtered[1].PositionM.X - 10_000.0) < 100.0);

        // ---- Naive-fusion control: same topology, no rumor filter, P_f^-1 = P_1^-1 + P_2^-1 ----
        Track3D[] naive = new Track3D[nodeCount];
        DatalinkTrackPacket[] naiveOutgoing = new DatalinkTrackPacket[nodeCount];
        for (int node = 0; node < nodeCount; node++)
        {
            naive[node] = filtered[node] with
            {
                TrackId = (uint)(node + 1),
                PositionM = new Vec3d(10_000.0 + offsets[node], 5_000.0, 8_000.0),
                VelocityMps = new Vec3d(100.0, -50.0, 10.0),
                AccelerationMps2 = new Vec3d(2.0, -1.0, 0.5),
                Covariance = Phase4D2TestKit.DiagonalCovariance(400.0, 25.0, 4.0),
                ContributorMask = 1UL << node,
                LastFusedTick = 0U,
                TimestampTick = 0U,
                TimestampS = 0.0,
            };
            naiveOutgoing[node] = BuildOutgoingPacket(naive[node], node, deliveryTick: 1U);
        }

        for (int tick = 1; tick <= ticks; tick++)
        {
            double currentTimeS = tick * stepS;
            Track3D[] nextOutgoing = new Track3D[nodeCount];
            for (int node = 0; node < nodeCount; node++)
            {
                Track3D local = naive[node];
                for (int sender = 0; sender < nodeCount; sender++)
                {
                    if (sender == node)
                    {
                        continue;
                    }

                    Assert.True(OosmPropagator.TryForwardPropagate(in naiveOutgoing[sender], currentTimeS, (uint)tick, out Track3D propagated));
                    local = NaiveInformationFuse(in local, in propagated, (uint)tick);
                }

                nextOutgoing[node] = local;
            }

            for (int node = 0; node < nodeCount; node++)
            {
                naive[node] = nextOutgoing[node];
                naiveOutgoing[node] = BuildOutgoingPacket(naive[node], node, deliveryTick: (uint)(tick + 1));
            }
        }

        double naivePositionVariance = (naive[0].Covariance[0] + naive[0].Covariance[(1 * 9) + 1] + naive[0].Covariance[(2 * 9) + 2]) / 3.0;
        Assert.True(phaseFinite(in naive[0].Covariance), "naive control covariance must stay finite");
        Assert.True(naivePositionVariance < 1.0, "naive cyclic fusion is expected to collapse position covariance");
        Assert.True(filteredPositionVariance > 100.0 * naivePositionVariance, "rumor filter must prevent covariance collapse relative to naive control");

        static bool phaseFinite(in CovMatrix9 p)
        {
            for (int i = 0; i < 81; i++)
            {
                if (!double.IsFinite(p[i]))
                {
                    return false;
                }
            }

            return true;
        }
    }

    private static DatalinkTrackPacket BuildOutgoingPacket(in Track3D track, int node, uint deliveryTick)
    {
        return new DatalinkTrackPacket
        {
            PacketId = deliveryTick * 4U + (uint)node,
            SenderId = (uint)(node + 1),
            Kind = DatalinkKind.Link16,
            SenderRole = DatalinkNodeRole.Fighter,
            TimestampTick = track.TimestampTick,
            TimestampS = track.TimestampS,
            DeliveryTick = deliveryTick,
            PositionM = track.PositionM,
            VelocityMps = track.VelocityMps,
            AccelerationMps2 = track.AccelerationMps2,
            Covariance = track.Covariance,
            ContributorMask = track.ContributorMask,
            LastFusedTick = track.LastFusedTick,
            HasAcceleration = track.HasAcceleration,
            HasValidRange = track.HasValidRange,
            Confidence = track.Confidence,
            TrackId = track.TrackId,
            QuantizationM = 30.0,
        };
    }

    /// <summary>Naive zero-cross-covariance Kalman fusion: Yf = Y1 + Y2 (no contributor/tick gating).</summary>
    private static Track3D NaiveInformationFuse(in Track3D local, in Track3D incoming, uint arrivalTick)
    {
        Span<double> y1 = stackalloc double[81];
        Span<double> y2 = stackalloc double[81];
        Span<double> x1 = stackalloc double[9];
        Span<double> x2 = stackalloc double[9];
        Span<double> information = stackalloc double[9];
        Span<double> fused = stackalloc double[9];
        Assert.True(FastCi.TryInvertSpd(in local.Covariance, y1));
        Assert.True(FastCi.TryInvertSpd(in incoming.Covariance, y2));
        CovMatrix9 yf = default;
        for (int i = 0; i < 81; i++)
        {
            yf[i] = y1[i] + y2[i];
        }

        double[] localState = Phase4D2TestKit.StateArray(in local, 9);
        double[] incomingState = Phase4D2TestKit.StateArray(in incoming, 9);
        for (int i = 0; i < 9; i++)
        {
            x1[i] = localState[i];
            x2[i] = incomingState[i];
        }

        Span<double> pf = stackalloc double[81];
        Assert.True(FastCi.TryInvertSpdCore(in yf, pf, includeAcceleration: true, isInformationMatrix: true));
        for (int i = 0; i < 9; i++)
        {
            double info = 0.0;
            for (int j = 0; j < 9; j++)
            {
                info += (y1[(i * 9) + j] * x1[j]) + (y2[(i * 9) + j] * x2[j]);
            }

            information[i] = info;
        }

        for (int i = 0; i < 9; i++)
        {
            double value = 0.0;
            for (int j = 0; j < 9; j++)
            {
                value += pf[(i * 9) + j] * information[j];
            }

            fused[i] = value;
        }

        Track3D result = local;
        result.PositionM = new Vec3d(fused[0], fused[1], fused[2]);
        result.VelocityMps = new Vec3d(fused[3], fused[4], fused[5]);
        result.AccelerationMps2 = new Vec3d(fused[6], fused[7], fused[8]);
        CovMatrix9 outputCovariance = default;
        for (int i = 0; i < 81; i++)
        {
            outputCovariance[i] = pf[i];
        }

        result.Covariance = outputCovariance;
        result.ContributorMask = local.ContributorMask | incoming.ContributorMask;
        result.LastFusedTick = arrivalTick;
        result.TimestampTick = arrivalTick;
        result.TimestampS = Math.Max(local.TimestampS, incoming.TimestampS);
        result.HasAcceleration = true;
        return result;
    }
}

public sealed class Phase4D2OosmTests
{
    [Fact]
    public void OosmResolveStaleCutoffSUsesSenderRole()
    {
        DatalinkTrackPacket fighter = Phase4D2TestKit.MakePacket(DatalinkKind.Link16, DatalinkNodeRole.Fighter);
        DatalinkTrackPacket awacs = Phase4D2TestKit.MakePacket(DatalinkKind.Link16, DatalinkNodeRole.AwacsGci);
        Assert.Equal(6.0, OosmPropagator.ResolveStaleCutoffS(in fighter));
        Assert.Equal(15.0, OosmPropagator.ResolveStaleCutoffS(in awacs));
        Assert.Equal(OosmPropagator.FighterStaleCutoffS, OosmPropagator.ResolveStaleCutoffS(in fighter));
        Assert.Equal(OosmPropagator.AwacsStaleCutoffS, OosmPropagator.ResolveStaleCutoffS(in awacs));
        Assert.Equal(6.0, OosmPropagator.FighterStaleCutoffS);
        Assert.Equal(15.0, OosmPropagator.AwacsStaleCutoffS);
        Assert.Equal(2.0, OosmPropagator.AccelerationDecayTauS);
        Assert.Equal(625.0, OosmPropagator.ManeuverProcessNoiseM2PerS5);

        DatalinkTrackPacket invalidRole = Phase4D2TestKit.MakePacket() with { SenderRole = (DatalinkNodeRole)7 };
        Assert.Throws<ArgumentOutOfRangeException>(() => OosmPropagator.ResolveStaleCutoffS(in invalidRole));
    }

    [Fact]
    public void OosmTryForwardPropagateRejectsNonTacticalKindsInvalidRolesAndStalePackets()
    {
        DatalinkTrackPacket link16 = Phase4D2TestKit.MakePacket(DatalinkKind.Link16, DatalinkNodeRole.Fighter) with
        {
            TimestampS = 100.0,
            TimestampTick = 1000U,
        };

        // Non-3D eras never enter OOSM: Voice, Cold War, None and undefined kinds.
        DatalinkKind[] rejectedKinds = { DatalinkKind.None, DatalinkKind.VoiceGciWw2, DatalinkKind.ColdWarGciLink4, (DatalinkKind)99 };
        foreach (DatalinkKind kind in rejectedKinds)
        {
            DatalinkTrackPacket packet = link16 with { Kind = kind };
            Assert.False(OosmPropagator.TryForwardPropagate(in packet, 101.0, 1010U, out Track3D propagated));
            Assert.False(propagated.Valid);
            Assert.Equal(0U, propagated.TrackId);
            Assert.Equal(0U, propagated.TimestampTick);
            for (int i = 0; i < 81; i++)
            {
                Assert.Equal(0.0, propagated.Covariance[i]);
            }
        }

        // Undefined sender role is rejected by TryForwardPropagate.
        DatalinkTrackPacket badRole = link16 with { SenderRole = (DatalinkNodeRole)9 };
        Assert.False(OosmPropagator.TryForwardPropagate(in badRole, 101.0, 1010U, out Track3D badRoleResult));
        Assert.False(badRoleResult.Valid);

        // Future-dated packets (negative dt) are rejected, including a tiny negative dt.
        Assert.False(OosmPropagator.TryForwardPropagate(in link16, 99.999999, 999U, out Track3D future));
        Assert.False(future.Valid);
        Assert.False(OosmPropagator.TryForwardPropagate(in link16, 99.0, 990U, out _));

        // Non-finite/negative packet timestamps are rejected (not thrown) with default output.
        DatalinkTrackPacket negativeTimestamp = link16 with { TimestampS = -0.001 };
        DatalinkTrackPacket nanTimestamp = link16 with { TimestampS = double.NaN };
        DatalinkTrackPacket infTimestamp = link16 with { TimestampS = double.PositiveInfinity };
        Assert.False(OosmPropagator.TryForwardPropagate(in negativeTimestamp, 101.0, 1010U, out Track3D r1));
        Assert.False(OosmPropagator.TryForwardPropagate(in nanTimestamp, 101.0, 1010U, out Track3D r2));
        Assert.False(OosmPropagator.TryForwardPropagate(in infTimestamp, 101.0, 1010U, out Track3D r3));
        Assert.False(r1.Valid);
        Assert.False(r2.Valid);
        Assert.False(r3.Valid);

        // Fighter cutoffs: 6.0 s inclusive (plus 1e-9 tolerance), just beyond is stale.
        DatalinkTrackPacket link16Fighter = link16 with { SenderRole = DatalinkNodeRole.Fighter };
        Assert.True(OosmPropagator.TryForwardPropagate(in link16Fighter, 106.0, 1060U, out Track3D atCutoff));
        Assert.True(atCutoff.Valid);
        Assert.True(OosmPropagator.TryForwardPropagate(in link16Fighter, 106.0 + 5e-10, 1060U, out _));
        Assert.False(OosmPropagator.TryForwardPropagate(in link16Fighter, 106.0 + 1e-6, 1060U, out _));
        Assert.False(OosmPropagator.TryForwardPropagate(in link16Fighter, 106.5, 1065U, out _));

        // MADL/IFDL follows the same role cutoffs (6 s fighter, 15 s AWACS/GCI).
        DatalinkTrackPacket madlFighter = Phase4D2TestKit.MakePacket(DatalinkKind.MadlIfdl, DatalinkNodeRole.Fighter) with { TimestampS = 100.0 };
        DatalinkTrackPacket madlAwacs = madlFighter with { SenderRole = DatalinkNodeRole.AwacsGci };
        Assert.True(OosmPropagator.TryForwardPropagate(in madlFighter, 106.0, 1060U, out _));
        Assert.False(OosmPropagator.TryForwardPropagate(in madlFighter, 106.0001, 1060U, out _));
        Assert.True(OosmPropagator.TryForwardPropagate(in madlAwacs, 115.0, 1150U, out _));
        Assert.False(OosmPropagator.TryForwardPropagate(in madlAwacs, 115.0001, 1150U, out _));

        // AWACS/GCI Link16 gets the 15 s surveillance cutoff; fighter Link16 still rejects it.
        DatalinkTrackPacket link16Awacs = link16 with { SenderRole = DatalinkNodeRole.AwacsGci };
        Assert.True(OosmPropagator.TryForwardPropagate(in link16Awacs, 110.0, 1100U, out Track3D awacsPropagated));
        Assert.True(awacsPropagated.Valid);
        Assert.True(OosmPropagator.TryForwardPropagate(in link16Awacs, 115.0, 1150U, out _));
        Assert.True(OosmPropagator.TryForwardPropagate(in link16Awacs, 115.0 + 5e-10, 1150U, out _));
        Assert.False(OosmPropagator.TryForwardPropagate(in link16Awacs, 115.0 + 1e-6, 1150U, out _));
        Assert.False(OosmPropagator.TryForwardPropagate(in link16Awacs, 115.5, 1155U, out _));
        Assert.False(OosmPropagator.TryForwardPropagate(in link16Fighter, 110.0, 1100U, out _));

        // Invalid current time and non-finite packet kinematics/covariance throw.
        Assert.Throws<ArgumentOutOfRangeException>(() => OosmPropagator.TryForwardPropagate(in link16, double.NaN, 1000U, out _));
        Assert.Throws<ArgumentOutOfRangeException>(() => OosmPropagator.TryForwardPropagate(in link16, double.PositiveInfinity, 1000U, out _));
        Assert.Throws<ArgumentOutOfRangeException>(() => OosmPropagator.TryForwardPropagate(in link16, -0.1, 1000U, out _));
        DatalinkTrackPacket badState = link16 with { PositionM = new Vec3d(double.NaN, 0.0, 0.0) };
        DatalinkTrackPacket badVelocity = link16 with { VelocityMps = new Vec3d(0.0, double.PositiveInfinity, 0.0) };
        DatalinkTrackPacket badAcceleration = link16 with { AccelerationMps2 = new Vec3d(0.0, 0.0, double.NegativeInfinity) };
        DatalinkTrackPacket badCovariance = link16 with { Covariance = Phase4D2TestKit.DiagonalCovariance(100.0, double.NaN, 4.0) };
        DatalinkTrackPacket badQuantization = link16 with { QuantizationM = -1.0 };
        Assert.Throws<ArgumentOutOfRangeException>(() => OosmPropagator.TryForwardPropagate(in badState, 101.0, 1010U, out _));
        Assert.Throws<ArgumentOutOfRangeException>(() => OosmPropagator.TryForwardPropagate(in badVelocity, 101.0, 1010U, out _));
        Assert.Throws<ArgumentOutOfRangeException>(() => OosmPropagator.TryForwardPropagate(in badAcceleration, 101.0, 1010U, out _));
        Assert.Throws<ArgumentOutOfRangeException>(() => OosmPropagator.TryForwardPropagate(in badCovariance, 101.0, 1010U, out _));
        Assert.Throws<ArgumentOutOfRangeException>(() => OosmPropagator.TryForwardPropagate(in badQuantization, 101.0, 1010U, out _));
    }

    [Fact]
    public void OosmTryForwardPropagateDampsAccelerationInflatesCovarianceAndFillsTrackFields()
    {
        CovMatrix9 packetCovariance = Phase4D2TestKit.DiagonalCovariance(144.0, 36.0, 9.0);
        packetCovariance[(0 * 9) + 3] = 18.0;
        packetCovariance[(3 * 9) + 0] = 18.0;
        packetCovariance[(3 * 9) + 6] = 2.0;
        packetCovariance[(6 * 9) + 3] = 2.0;
        DatalinkTrackPacket packet = Phase4D2TestKit.MakePacket(DatalinkKind.Link16, DatalinkNodeRole.Fighter) with
        {
            PacketId = 77,
            SenderId = 5,
            TrackId = 314,
            TimestampS = 100.0,
            TimestampTick = 10_000U,
            DeliveryTick = 10_250U,
            PositionM = new Vec3d(1_000.0, 2_000.0, 5_000.0),
            VelocityMps = new Vec3d(100.0, -50.0, 10.0),
            AccelerationMps2 = new Vec3d(20.0, -8.0, 4.0),
            Covariance = packetCovariance,
            ContributorMask = 0x5A5A_0001UL,
            LastFusedTick = 9_990U,
            Confidence = TrackConfidence.TentativeGhostAmbiguous,
            HasAcceleration = true,
            HasValidRange = false,
        };
        const double currentTimeS = 102.5;
        const uint currentTick = 10_250U;

        Assert.True(OosmPropagator.TryForwardPropagate(in packet, currentTimeS, currentTick, out Track3D propagated));

        double[] expectedState;
        double[] expectedCovariance;
        Phase4D2TestKit.ReferencePropagation(
            in packet.PositionM,
            in packet.VelocityMps,
            in packet.AccelerationMps2,
            in packet.Covariance,
            2.5,
            out expectedState,
            out expectedCovariance);

        for (int i = 0; i < 9; i++)
        {
            double actual;
            switch (i)
            {
                case 0:
                    actual = propagated.PositionM.X;
                    break;
                case 1:
                    actual = propagated.PositionM.Y;
                    break;
                case 2:
                    actual = propagated.PositionM.Z;
                    break;
                case 3:
                    actual = propagated.VelocityMps.X;
                    break;
                case 4:
                    actual = propagated.VelocityMps.Y;
                    break;
                case 5:
                    actual = propagated.VelocityMps.Z;
                    break;
                case 6:
                    actual = propagated.AccelerationMps2.X;
                    break;
                case 7:
                    actual = propagated.AccelerationMps2.Y;
                    break;
                default:
                    actual = propagated.AccelerationMps2.Z;
                    break;
            }

            Phase4D2TestKit.AssertClose(expectedState[i], actual, 1e-8 * Math.Max(1.0, Math.Abs(expectedState[i])), "OOSM propagated state");
        }

        for (int i = 0; i < 81; i++)
        {
            Phase4D2TestKit.AssertClose(expectedCovariance[i], propagated.Covariance[i], 1e-8 * Math.Max(1.0, Math.Abs(expectedCovariance[i])), "OOSM propagated covariance");
        }

        // Cross-check the explicit damped-acceleration terms.
        double decay = Math.Exp(-2.5 / 2.0);
        double velocityGain = 2.0 * (1.0 - decay);
        double positionGain = 2.0 * (2.5 - velocityGain);
        Phase4D2TestKit.AssertClose(20.0 * decay, propagated.AccelerationMps2.X, 1e-12, "damped acc x");
        Phase4D2TestKit.AssertClose(-8.0 * decay, propagated.AccelerationMps2.Y, 1e-12, "damped acc y");
        Phase4D2TestKit.AssertClose(4.0 * decay, propagated.AccelerationMps2.Z, 1e-12, "damped acc z");
        Phase4D2TestKit.AssertClose(100.0 + (20.0 * velocityGain), propagated.VelocityMps.X, 1e-11, "damped vel x");
        Phase4D2TestKit.AssertClose(-50.0 + (-8.0 * velocityGain), propagated.VelocityMps.Y, 1e-11, "damped vel y");
        Phase4D2TestKit.AssertClose(10.0 + (4.0 * velocityGain), propagated.VelocityMps.Z, 1e-11, "damped vel z");
        Phase4D2TestKit.AssertClose(1_000.0 + (100.0 * 2.5) + (20.0 * positionGain), propagated.PositionM.X, 1e-10, "damped pos x");
        Phase4D2TestKit.AssertClose(2_000.0 + (-50.0 * 2.5) + (-8.0 * positionGain), propagated.PositionM.Y, 1e-10, "damped pos y");
        Phase4D2TestKit.AssertClose(5_000.0 + (10.0 * 2.5) + (4.0 * positionGain), propagated.PositionM.Z, 1e-10, "damped pos z");

        // Q_man inflation grows as dt^4 in position; 625 * 2.5^4 / 4 = 6103.515625 m^2 added to each position axis.
        double expectedQPosition = 625.0 * 2.5 * 2.5 * 2.5 * 2.5 / 4.0;
        Phase4D2TestKit.AssertClose(6103.515625, expectedQPosition, 1e-12, "Q pos,pos reference value");
        Assert.True(propagated.Covariance[(1 * 9) + 1] > expectedQPosition, "position variance must absorb Q_man");
        Assert.True(propagated.Covariance[(4 * 9) + 4] > 625.0 * 2.5 * 2.5, "velocity variance must absorb Q_man");
        Assert.True(propagated.Covariance[(7 * 9) + 7] > 625.0, "acceleration variance must absorb Q_man");
        for (int r = 0; r < 9; r++)
        {
            for (int c = 0; c < 9; c++)
            {
                Assert.Equal(propagated.Covariance[(r * 9) + c], propagated.Covariance[(c * 9) + r]);
            }
        }

        Phase4D2TestKit.AssertSpd(in propagated.Covariance, "OOSM propagated covariance");

        // Output metadata contract.
        Assert.Equal(packet.TrackId, propagated.TrackId);
        Assert.True(propagated.Valid);
        Assert.Equal(TrackLifecycleState.Firm, propagated.State);
        Assert.Equal(TrackConfidence.TentativeGhostAmbiguous, propagated.Confidence);
        Assert.Equal(SensorDomain.Datalink, propagated.SourceDomain);
        Assert.Equal(MeasurementMask.Range | MeasurementMask.Azimuth | MeasurementMask.Elevation, propagated.MeasurementMask);
        Assert.True(propagated.HasValidRange);
        Assert.True(propagated.HasAcceleration);
        Assert.Equal(packet.ContributorMask, propagated.ContributorMask);
        Assert.Equal(packet.LastFusedTick, propagated.LastFusedTick);
        Assert.Equal(currentTick, propagated.TimestampTick);
        Assert.Equal(currentTimeS, propagated.TimestampS);
        Assert.NotEqual(packet.PositionM.X, propagated.TimestampS);
    }

    [Fact]
    public void OosmUnmeasuredAccelerationAndZeroDelayFollowSpecifiedFlagsAndKernel()
    {
        CovMatrix9 baseCovariance = Phase4D2TestKit.DiagonalCovariance(100.0, 25.0, 0.0);
        DatalinkTrackPacket packet = Phase4D2TestKit.MakePacket(DatalinkKind.Link16, DatalinkNodeRole.Fighter) with
        {
            TimestampS = 10.0,
            PositionM = new Vec3d(100.0, -200.0, 300.0),
            VelocityMps = new Vec3d(50.0, 0.0, -25.0),
            AccelerationMps2 = new Vec3d(0.0, 0.0, 0.0),
            Covariance = baseCovariance,
            HasAcceleration = false,
        };

        // dt > 0 adds acceleration maneuver noise, so the propagated track reports HasAcceleration=true.
        Assert.True(OosmPropagator.TryForwardPropagate(in packet, 12.0, 120U, out Track3D delayed));
        Assert.True(delayed.HasAcceleration);
        Assert.Equal(0.0, delayed.AccelerationMps2.X);
        Assert.Equal(0.0, delayed.AccelerationMps2.Y);
        Assert.Equal(0.0, delayed.AccelerationMps2.Z);
        double[] expectedState;
        double[] expectedCovariance;
        Phase4D2TestKit.ReferencePropagation(
            in packet.PositionM,
            in packet.VelocityMps,
            in packet.AccelerationMps2,
            in packet.Covariance,
            2.0,
            out expectedState,
            out expectedCovariance);
        Phase4D2TestKit.AssertClose(expectedState[0], delayed.PositionM.X, 1e-10, "unmeasured-acc pos x");
        Phase4D2TestKit.AssertClose(expectedState[3], delayed.VelocityMps.X, 1e-12, "unmeasured-acc vel x");
        for (int i = 0; i < 81; i++)
        {
            Phase4D2TestKit.AssertClose(expectedCovariance[i], delayed.Covariance[i], 1e-8 * Math.Max(1.0, Math.Abs(expectedCovariance[i])), "unmeasured-acc covariance");
        }

        // A zero-delay packet is not delayed: HasAcceleration mirrors the packet flag.
        Assert.True(OosmPropagator.TryForwardPropagate(in packet, 10.0, 100U, out Track3D zeroDelay));
        Assert.False(zeroDelay.HasAcceleration);
        Assert.Equal(packet.PositionM.X, zeroDelay.PositionM.X);
        Assert.Equal(packet.VelocityMps.X, zeroDelay.VelocityMps.X);
        Phase4D2TestKit.ReferencePropagation(
            in packet.PositionM,
            in packet.VelocityMps,
            in packet.AccelerationMps2,
            in packet.Covariance,
            0.0,
            out _,
            out double[] zeroExpectedCovariance);
        for (int i = 0; i < 81; i++)
        {
            Phase4D2TestKit.AssertClose(zeroExpectedCovariance[i], zeroDelay.Covariance[i], 1e-8 * Math.Max(1.0, Math.Abs(zeroExpectedCovariance[i])), "zero-delay covariance equals F P F^T + Q_man(0)");
        }

        // Q_man(0) still contributes q_man on each acceleration diagonal per the specified Q1D matrix.
        Phase4D2TestKit.AssertClose(baseCovariance[0], zeroDelay.Covariance[0], 0.0, "zero-delay position variance unchanged");
        Phase4D2TestKit.AssertClose(baseCovariance[(3 * 9) + 3], zeroDelay.Covariance[(3 * 9) + 3], 0.0, "zero-delay velocity variance unchanged");
        Phase4D2TestKit.AssertClose(baseCovariance[(6 * 9) + 6] + 625.0, zeroDelay.Covariance[(6 * 9) + 6], 1e-12, "zero-delay acceleration variance gains q_man");
        Phase4D2TestKit.AssertClose(baseCovariance[(7 * 9) + 7] + 625.0, zeroDelay.Covariance[(7 * 9) + 7], 1e-12, "zero-delay acceleration variance gains q_man y");
        Phase4D2TestKit.AssertClose(baseCovariance[(8 * 9) + 8] + 625.0, zeroDelay.Covariance[(8 * 9) + 8], 1e-12, "zero-delay acceleration variance gains q_man z");

        // With packet.HasAcceleration=true a zero-delay packet keeps HasAcceleration=true.
        DatalinkTrackPacket measuredAcc = packet with { HasAcceleration = true, Covariance = Phase4D2TestKit.DiagonalCovariance(100.0, 25.0, 4.0) };
        Assert.True(OosmPropagator.TryForwardPropagate(in measuredAcc, 10.0, 100U, out Track3D zeroDelayMeasured));
        Assert.True(zeroDelayMeasured.HasAcceleration);
    }

    [Fact]
    public void OosmPropagateHelperMatchesPacketKernelAndValidates()
    {
        Track3D source = Phase4D2TestKit.MakeTrack() with
        {
            TrackId = 17,
            Valid = true,
            State = TrackLifecycleState.Coasting,
            Confidence = TrackConfidence.Nominal,
            SourceDomain = SensorDomain.Datalink,
            MeasurementMask = MeasurementMask.Range | MeasurementMask.Azimuth | MeasurementMask.Elevation,
            HasValidRange = true,
            HasAcceleration = true,
            PositionM = new Vec3d(-2_000.0, 3_000.0, 7_500.0),
            VelocityMps = new Vec3d(-80.0, 120.0, -15.0),
            AccelerationMps2 = new Vec3d(-6.0, 9.0, 2.0),
            Covariance = Phase4D2TestKit.DiagonalCovariance(64.0, 9.0, 1.5),
            ContributorMask = 0x0000_0000_0000_00F3UL,
            LastFusedTick = 123U,
            TimestampTick = 100U,
            TimestampS = 50.0,
        };
        Track3D propagated = OosmPropagator.Propagate(in source, 1.75, 210U);
        Assert.Equal(17U, propagated.TrackId);
        Assert.True(propagated.Valid);
        Assert.Equal(TrackLifecycleState.Coasting, propagated.State);
        Assert.Equal(TrackConfidence.Nominal, propagated.Confidence);
        Assert.Equal(SensorDomain.Datalink, propagated.SourceDomain);
        Assert.Equal(source.MeasurementMask, propagated.MeasurementMask);
        Assert.True(propagated.HasValidRange);
        Assert.True(propagated.HasAcceleration);
        Assert.Equal(source.ContributorMask, propagated.ContributorMask);
        Assert.Equal(source.LastFusedTick, propagated.LastFusedTick);
        Assert.Equal(210U, propagated.TimestampTick);
        Assert.Equal(51.75, propagated.TimestampS);

        double[] expectedState;
        double[] expectedCovariance;
        Phase4D2TestKit.ReferencePropagation(
            in source.PositionM,
            in source.VelocityMps,
            in source.AccelerationMps2,
            in source.Covariance,
            1.75,
            out expectedState,
            out expectedCovariance);
        Phase4D2TestKit.AssertClose(expectedState[0], propagated.PositionM.X, 1e-10, "helper pos x");
        Phase4D2TestKit.AssertClose(expectedState[4], propagated.VelocityMps.Y, 1e-11, "helper vel y");
        Phase4D2TestKit.AssertClose(expectedState[8], propagated.AccelerationMps2.Z, 1e-13, "helper acc z");
        for (int i = 0; i < 81; i++)
        {
            Phase4D2TestKit.AssertClose(expectedCovariance[i], propagated.Covariance[i], 1e-8 * Math.Max(1.0, Math.Abs(expectedCovariance[i])), "helper covariance");
        }

        // Equivalent packet through TryForwardPropagate yields identical kinematics/covariance/time.
        DatalinkTrackPacket packet = Phase4D2TestKit.MakePacket(DatalinkKind.MadlIfdl, DatalinkNodeRole.AwacsGci) with
        {
            TrackId = source.TrackId,
            TimestampTick = source.TimestampTick,
            TimestampS = source.TimestampS,
            PositionM = source.PositionM,
            VelocityMps = source.VelocityMps,
            AccelerationMps2 = source.AccelerationMps2,
            Covariance = source.Covariance,
            ContributorMask = source.ContributorMask,
            LastFusedTick = source.LastFusedTick,
            HasAcceleration = true,
            Confidence = TrackConfidence.Nominal,
        };
        Assert.True(OosmPropagator.TryForwardPropagate(in packet, 51.75, 210U, out Track3D viaPacket));
        for (int i = 0; i < 9; i++)
        {
            Phase4D2TestKit.AssertClose(expectedState[i], i switch
            {
                0 => viaPacket.PositionM.X,
                1 => viaPacket.PositionM.Y,
                2 => viaPacket.PositionM.Z,
                3 => viaPacket.VelocityMps.X,
                4 => viaPacket.VelocityMps.Y,
                5 => viaPacket.VelocityMps.Z,
                6 => viaPacket.AccelerationMps2.X,
                7 => viaPacket.AccelerationMps2.Y,
                _ => viaPacket.AccelerationMps2.Z,
            }, 1e-10, "packet/helper state parity");
        }

        for (int i = 0; i < 81; i++)
        {
            Assert.Equal(propagated.Covariance[i], viaPacket.Covariance[i]);
        }

        // Zero delta time preserves state; velocity/acceleration damping is identity and HasAcceleration reflects delta>0.
        Track3D unmeasured = source with { HasAcceleration = false, AccelerationMps2 = default, Covariance = Phase4D2TestKit.DiagonalCovariance(64.0, 9.0, 0.0) };
        Track3D unchanged = OosmPropagator.Propagate(in unmeasured, 0.0, 211U);
        Assert.False(unchanged.HasAcceleration);
        Assert.Equal(unmeasured.PositionM.X, unchanged.PositionM.X);
        Assert.Equal(unmeasured.VelocityMps.Y, unchanged.VelocityMps.Y);
        Assert.Equal(unmeasured.TimestampS, unchanged.TimestampS);
        Assert.Equal(211U, unchanged.TimestampTick);
        Assert.Equal(unmeasured.Covariance[(6 * 9) + 6] + 625.0, unchanged.Covariance[(6 * 9) + 6]);
        Track3D positiveDelta = OosmPropagator.Propagate(in unmeasured, 0.25, 212U);
        Assert.True(positiveDelta.HasAcceleration);

        // Validation: invalid delta/source throw ArgumentOutOfRangeException.
        Assert.Throws<ArgumentOutOfRangeException>(() => OosmPropagator.Propagate(in source, -0.001, 210U));
        Assert.Throws<ArgumentOutOfRangeException>(() => OosmPropagator.Propagate(in source, double.NaN, 210U));
        Assert.Throws<ArgumentOutOfRangeException>(() => OosmPropagator.Propagate(in source, double.PositiveInfinity, 210U));
        Track3D badPosition = source with { PositionM = new Vec3d(double.NaN, 0.0, 0.0) };
        Track3D badCovariance = source with { Covariance = Phase4D2TestKit.DiagonalCovariance(64.0, 9.0, double.PositiveInfinity) };
        Track3D badTime = source with { TimestampS = -1.0 };
        Assert.Throws<ArgumentOutOfRangeException>(() => OosmPropagator.Propagate(in badPosition, 1.0, 210U));
        Assert.Throws<ArgumentOutOfRangeException>(() => OosmPropagator.Propagate(in badCovariance, 1.0, 210U));
        Assert.Throws<ArgumentOutOfRangeException>(() => OosmPropagator.Propagate(in badTime, 1.0, 210U));
    }

    [Fact]
    public void OosmFastCiIntegrationDelayedLink16DoesNotDragFreshLocalTrackAndFillsDropout()
    {
        // Fresh onboard radar track at t = 102.5 s: tight covariance.
        Track3D local = Phase4D2TestKit.MakeTrack() with
        {
            TrackId = 7,
            SourceDomain = SensorDomain.Radar,
            PositionM = new Vec3d(10_000.0, 5_000.0, 8_000.0),
            VelocityMps = new Vec3d(100.0, -50.0, 10.0),
            AccelerationMps2 = new Vec3d(2.0, -1.0, 0.5),
            Covariance = Phase4D2TestKit.DiagonalCovariance(225.0, 9.0, 1.0),
            ContributorMask = 0b001UL,
            LastFusedTick = 10_250U,
            TimestampTick = 10_250U,
            TimestampS = 102.5,
        };

        // Stale offboard Link16 track from t = 100.0 s whose zero-velocity kinematics predict a
        // position 1 km away from the fresh local track.
        DatalinkTrackPacket packet = Phase4D2TestKit.MakePacket(DatalinkKind.Link16, DatalinkNodeRole.AwacsGci) with
        {
            TrackId = 42,
            SenderId = 3,
            TimestampS = 100.0,
            TimestampTick = 10_000U,
            PositionM = new Vec3d(10_000.0, 4_000.0, 8_000.0),
            VelocityMps = default,
            AccelerationMps2 = default,
            Covariance = Phase4D2TestKit.DiagonalCovariance(900.0, 16.0, 4.0),
            ContributorMask = 0b110UL,
            LastFusedTick = 10_000U,
            HasAcceleration = true,
        };

        // 6.5 s stale fighter packet is discarded outright.
        DatalinkTrackPacket staleFighter = packet with { SenderRole = DatalinkNodeRole.Fighter };
        Assert.False(OosmPropagator.TryForwardPropagate(in staleFighter, 106.5, 10_650U, out _));

        // AWACS/GCI role accepts the 2.5 s delay and forward-propagates (no rewind).
        Assert.True(OosmPropagator.TryForwardPropagate(in packet, 102.5, 10_250U, out Track3D propagated));
        Assert.Equal(10_000.0, propagated.PositionM.X);
        Phase4D2TestKit.AssertClose(4_000.0, propagated.PositionM.Y, 1e-9, "propagated stale position y");
        Phase4D2TestKit.AssertClose(8_000.0, propagated.PositionM.Z, 1e-9, "propagated stale position z");
        Assert.True(propagated.Covariance[0] > 6100.0, "Q_man(dt^4) must dominate stale position covariance");
        Assert.True(propagated.HasAcceleration, "positive delay adds acceleration maneuver noise");
        double staleOffsetM = Math.Abs(propagated.PositionM.Y - local.PositionM.Y);
        Assert.Equal(1000.0, staleOffsetM);

        // Scale-invariant omega saturates at 0.95: the stale 1 km-off prediction must not drag the fresh track.
        double omega = FastCi.ComputeOmega(in local.Covariance, in propagated.Covariance, true);
        Phase4D2TestKit.AssertClose(FastCi.OmegaMax, omega, 1e-12, "stale offboard track => omega clamps to 0.95");

        Track3D fused = FastCi.Fuse(in local, in propagated);
        double dragM = Math.Sqrt(
            Math.Pow(fused.PositionM.X - local.PositionM.X, 2.0) +
            Math.Pow(fused.PositionM.Y - local.PositionM.Y, 2.0) +
            Math.Pow(fused.PositionM.Z - local.PositionM.Z, 2.0));
        Assert.True(dragM < 20.0, "delayed 1 km-off Link16 packet must move the fresh track by well under 20 m");
        Assert.True(dragM < 0.05 * staleOffsetM, "fused track stays close to the fresh local estimate");
        Assert.Equal(7U, fused.TrackId);
        Assert.Equal(0b111UL, fused.ContributorMask);
        Assert.Equal(10_250U, fused.LastFusedTick);
        Phase4D2TestKit.AssertSpd(in fused.Covariance, "fused local + OOSM covariance");

        // Rumor echo from the same source tick is rejected by the raw-packet precheck and by Fuse.
        Assert.True(FastCi.ShouldSkipFusion(fused.ContributorMask, fused.LastFusedTick, packet.ContributorMask, packet.TimestampTick));
        Track3D roughEcho = propagated with { ContributorMask = fused.ContributorMask, TimestampTick = 10_250U, LastFusedTick = 10_250U };
        Track3D roughEchoResult = FastCi.Fuse(in fused, in roughEcho);
        Phase4D2TestKit.AssertTrackEqual(in fused, in roughEchoResult);

        // Blind-spot dropout: no local track => the delayed offboard track fills the gap seamlessly.
        Track3D noLocalTrack = default;
        Track3D filled = FastCi.Fuse(in noLocalTrack, in propagated);
        Assert.True(filled.Valid);
        Assert.Equal(42U, filled.TrackId);
        Assert.Equal(10_000.0, filled.PositionM.X);
        Assert.Equal(4_000.0, filled.PositionM.Y);
        Assert.Equal(8_000.0, filled.PositionM.Z);
        Assert.Equal(SensorDomain.Datalink, filled.SourceDomain);
        Assert.Equal(0b110UL, filled.ContributorMask);
        Assert.Equal(10_250U, filled.LastFusedTick);
        Assert.Equal(10_250U, filled.TimestampTick);
        Assert.Equal(102.5, filled.TimestampS);

        // A fresher packet against a local track of comparable uncertainty receives strictly less
        // local weight than the 2.5 s stale inflated packet.
        DatalinkTrackPacket smallerQ = packet with
        {
            TimestampS = 102.45,
            Covariance = Phase4D2TestKit.DiagonalCovariance(100.0, 4.0, 1.0),
        };
        Assert.True(OosmPropagator.TryForwardPropagate(in smallerQ, 102.5, 10_250U, out Track3D propagatedSmall));
        Track3D matchingLocal = local with { Covariance = Phase4D2TestKit.DiagonalCovariance(225.0, 9.0, 625.0) };
        double omegaSmall = FastCi.ComputeOmega(in matchingLocal.Covariance, in propagatedSmall.Covariance, true);
        Assert.True(omegaSmall >= FastCi.OmegaMin && omegaSmall <= FastCi.OmegaMax);
        Assert.True(omegaSmall < omega, "less inflated offboard covariance receives less weight than the 2.5 s stale inflated one");
    }
}

public sealed class Phase4D2DatalinkAndRingTests
{
    private sealed class RecordingTerrain(bool occludeOptical, bool occludeRf) : ITerrainService
    {
        public HorizonModel LastHorizon { get; private set; }

        public TerrainRayHit RaycastLos(Vec3d originM, Vec3d targetM) =>
            RaycastLos(originM, targetM, HorizonModel.RfFourThirds);

        public TerrainRayHit RaycastLos(Vec3d originM, Vec3d targetM, HorizonModel horizon)
        {
            LastHorizon = horizon;
            bool occluded = horizon == HorizonModel.OpticalGeometric ? occludeOptical : occludeRf;
            return new TerrainRayHit { Occluded = occluded };
        }

        public SurfaceSample SampleSurface(double xM, double yM) => default;
    }

    [Fact]
    public void DatalinkEraDefaultsAndValidationEnforceHardEraBoundaries()
    {
        DatalinkSpec voice = DatalinkKernel.ForKind(DatalinkKind.VoiceGciWw2, DatalinkNodeRole.AwacsGci);
        DatalinkSpec coldWar = DatalinkKernel.ForKind(DatalinkKind.ColdWarGciLink4, DatalinkNodeRole.AwacsGci);
        DatalinkSpec link16F = DatalinkKernel.ForKind(DatalinkKind.Link16, DatalinkNodeRole.Fighter);
        DatalinkSpec link16A = DatalinkKernel.ForKind(DatalinkKind.Link16, DatalinkNodeRole.AwacsGci);
        DatalinkSpec madl = DatalinkKernel.ForKind(DatalinkKind.MadlIfdl, DatalinkNodeRole.Fighter);

        DatalinkKernel.ValidateSpec(voice);
        DatalinkKernel.ValidateSpec(coldWar);
        DatalinkKernel.ValidateSpec(link16F);
        DatalinkKernel.ValidateSpec(link16A);
        DatalinkKernel.ValidateSpec(madl);

        Assert.False(voice.SupportsThreeDimensionalFusion);
        Assert.True(voice.QuantizedSaOnly);
        Assert.False(voice.SupportsPeerMesh);
        Assert.True(voice.OmniEsmDetectable);

        Assert.False(coldWar.SupportsThreeDimensionalFusion);
        Assert.True(coldWar.SteeringVectorOnly);
        Assert.False(coldWar.SupportsPeerMesh);
        Assert.False(coldWar.SupportsRelay);
        Assert.True(coldWar.OmniEsmDetectable);

        Assert.True(link16F.SupportsThreeDimensionalFusion);
        Assert.True(link16F.SupportsPeerMesh);
        Assert.True(link16F.SupportsRelay);
        Assert.False(link16F.Directional);
        Assert.True(link16F.OmniEsmDetectable);
        Assert.True(link16F.SharesBearingStrobes);
        Assert.Equal(6.0, link16F.MaxLatencyS);
        Assert.Equal(15.0, link16A.MaxLatencyS);

        Assert.True(madl.SupportsThreeDimensionalFusion);
        Assert.True(madl.SupportsPeerMesh);
        Assert.False(madl.SupportsRelay);
        Assert.True(madl.Directional);
        Assert.False(madl.OmniEsmDetectable);
        Assert.True(madl.SharesBearingStrobes);

        Assert.Throws<ArgumentOutOfRangeException>(() => DatalinkKernel.ForKind(DatalinkKind.None));
        Assert.Throws<ArgumentNullException>(() => DatalinkKernel.ValidateSpec(null!));
        Assert.Throws<ArgumentOutOfRangeException>(() => DatalinkKernel.ValidateSpec(voice with { SupportsThreeDimensionalFusion = true }));
        Assert.Throws<ArgumentOutOfRangeException>(() => DatalinkKernel.ValidateSpec(coldWar with { SupportsPeerMesh = true }));
        Assert.Throws<ArgumentOutOfRangeException>(() => DatalinkKernel.ValidateSpec(link16F with { Directional = true }));
        Assert.Throws<ArgumentOutOfRangeException>(() => DatalinkKernel.ValidateSpec(madl with { OmniEsmDetectable = true }));
    }

    [Fact]
    public void CanExchangeEnforcesHubAndSpokeForLegacyAndPeerMeshForModernLinks()
    {
        DatalinkSpec voiceHub = DatalinkKernel.ForKind(DatalinkKind.VoiceGciWw2, DatalinkNodeRole.AwacsGci);
        DatalinkSpec voiceFtr = DatalinkKernel.ForKind(DatalinkKind.VoiceGciWw2, DatalinkNodeRole.Fighter);
        Assert.True(DatalinkKernel.CanExchange(voiceHub, voiceFtr));
        Assert.False(DatalinkKernel.CanExchange(voiceFtr, voiceHub));
        Assert.False(DatalinkKernel.CanExchange(voiceFtr, voiceFtr));

        DatalinkSpec cwHub = DatalinkKernel.ForKind(DatalinkKind.ColdWarGciLink4, DatalinkNodeRole.AwacsGci);
        DatalinkSpec cwFtr = DatalinkKernel.ForKind(DatalinkKind.ColdWarGciLink4, DatalinkNodeRole.Fighter);
        Assert.True(DatalinkKernel.CanExchange(cwHub, cwFtr));
        Assert.False(DatalinkKernel.CanExchange(cwFtr, cwFtr));
        Assert.False(DatalinkKernel.CanExchange(cwFtr, cwHub));

        DatalinkSpec l16Ftr = DatalinkKernel.ForKind(DatalinkKind.Link16, DatalinkNodeRole.Fighter);
        DatalinkSpec l16Awacs = DatalinkKernel.ForKind(DatalinkKind.Link16, DatalinkNodeRole.AwacsGci);
        DatalinkSpec madlFtr = DatalinkKernel.ForKind(DatalinkKind.MadlIfdl, DatalinkNodeRole.Fighter);

        Assert.True(DatalinkKernel.CanExchange(l16Ftr, l16Ftr));
        Assert.True(DatalinkKernel.CanExchange(l16Ftr, l16Awacs));
        Assert.True(DatalinkKernel.CanExchange(l16Awacs, l16Ftr));
        Assert.True(DatalinkKernel.CanExchange(madlFtr, madlFtr));
        Assert.False(DatalinkKernel.CanExchange(l16Ftr, madlFtr));
        Assert.False(DatalinkKernel.CanExchange(cwHub, l16Ftr));
    }

    [Fact]
    public void RfPropagationUsesFourThirdsHorizonAndTerrainLos()
    {
        DatalinkSpec link16 = DatalinkKernel.ForKind(DatalinkKind.Link16);
        Quatd id = new(0.0, 0.0, 0.0, 1.0);
        double h = 1000.0;
        double optHorizon = OpticalMath.ComputeHorizonM(h, h, HorizonModel.OpticalGeometric);
        double rfHorizon = OpticalMath.ComputeHorizonM(h, h, HorizonModel.RfFourThirds);
        double between = 0.5 * (optHorizon + rfHorizon);

        var terrain = new RecordingTerrain(occludeOptical: true, occludeRf: false);
        Assert.True(DatalinkKernel.HasRfLineOfSight(new Vec3d(0.0, 0.0, h), new Vec3d(between, 0.0, h), terrain));
        Assert.Equal(HorizonModel.RfFourThirds, terrain.LastHorizon);
        Assert.True(DatalinkKernel.HasLink(link16, new Vec3d(0.0, 0.0, h), id, new Vec3d(between, 0.0, h), id, terrain));

        Assert.False(DatalinkKernel.HasRfLineOfSight(new Vec3d(0.0, 0.0, h), new Vec3d(rfHorizon + 500.0, 0.0, h), terrain));

        var blockedRf = new RecordingTerrain(occludeOptical: false, occludeRf: true);
        Assert.False(DatalinkKernel.HasLink(link16, new Vec3d(0.0, 0.0, h), id, new Vec3d(10_000.0, 0.0, h), id, blockedRf));
        Assert.Equal(HorizonModel.RfFourThirds, blockedRf.LastHorizon);
    }

    [Fact]
    public void MadlEnforcesStrictBodyFrameDirectionalForAndLpiEsmDetectability()
    {
        DatalinkSpec madl = DatalinkKernel.ForKind(DatalinkKind.MadlIfdl);
        DatalinkSpec link16 = DatalinkKernel.ForKind(DatalinkKind.Link16);
        var terrain = new RecordingTerrain(occludeOptical: false, occludeRf: false);

        Quatd faceEast = new(0.0, 0.0, 0.0, 1.0);
        Quatd faceWest = new(0.0, 0.0, 1.0, 0.0);
        Vec3d a = new(0.0, 0.0, 5000.0);
        Vec3d b = new(20_000.0, 0.0, 5000.0);
        Vec3d offAxis = new(0.0, 20_000.0, 5000.0);

        Assert.True(DatalinkKernel.HasLink(madl, a, faceEast, b, faceWest, terrain));
        Assert.False(DatalinkKernel.HasLink(madl, a, faceEast, b, faceEast, terrain));
        Assert.False(DatalinkKernel.HasLink(madl, a, faceEast, offAxis, faceWest, terrain));
        Assert.True(DatalinkKernel.HasLink(link16, a, faceEast, offAxis, faceEast, terrain));

        Assert.True(DatalinkKernel.IsEsmDetectable(link16, a, faceEast, offAxis));
        Assert.False(DatalinkKernel.IsEsmDetectable(madl, a, faceEast, offAxis));
        Assert.True(DatalinkKernel.IsEsmDetectable(madl, a, faceEast, b));

        Assert.False(DatalinkKernel.IsWithinDirectionalFor(madl, a, faceEast, offAxis, out double offRad));
        Assert.True(Math.Abs(offRad - (Math.PI * 0.5)) < 1e-9);
        Assert.True(DatalinkKernel.IsWithinDirectionalFor(link16, a, faceEast, offAxis, out double omniRad));
        Assert.Equal(0.0, omniRad);

        Quatd badQuat = new(0.0, 0.0, 0.0, 2.0);
        Assert.Throws<ArgumentOutOfRangeException>(() => DatalinkKernel.IsWithinDirectionalFor(madl, a, badQuat, b, out _));
    }

    [Fact]
    public void QuantizeRoundsToEraGridAndInflatesCovarianceDiagonally()
    {
        DatalinkTrackPacket raw = Phase4D2TestKit.MakePacket(DatalinkKind.Link16, DatalinkNodeRole.Fighter) with
        {
            TimestampS = 10.0,
            TimestampTick = 1000U,
            PositionM = new Vec3d(1016.0, -2014.0, 5015.0),
            VelocityMps = new Vec3d(251.7, -14.2, 3.8),
            AccelerationMps2 = new Vec3d(1.23, -0.44, 0.16),
            Covariance = Phase4D2TestKit.DiagonalCovariance(100.0, 10.0, 2.0),
            ContributorMask = 0b1UL,
            LastFusedTick = 0U,
        };

        DatalinkTrackPacket q = DatalinkKernel.Quantize(in raw, 30.0);
        Assert.Equal(1020.0, q.PositionM.X);
        Assert.Equal(-2010.0, q.PositionM.Y);
        Assert.Equal(5010.0, q.PositionM.Z);
        Assert.Equal(252.0, q.VelocityMps.X);
        Assert.Equal(-15.0, q.VelocityMps.Y);
        Assert.Equal(3.0, q.VelocityMps.Z);
        Phase4D2TestKit.AssertClose(100.0 + (900.0 / 12.0), q.Covariance[0], 1e-12, "quantized pos var");
        Phase4D2TestKit.AssertClose(10.0 + (9.0 / 12.0), q.Covariance[(3 * 9) + 3], 1e-12, "quantized vel var");
        Phase4D2TestKit.AssertClose(2.0 + (0.09 / 12.0), q.Covariance[(6 * 9) + 6], 1e-12, "quantized acc var");

        DatalinkTrackPacket exact = DatalinkKernel.Quantize(in raw, 0.0);
        Assert.Equal(raw.PositionM, exact.PositionM);
        Assert.Equal(raw.Covariance[0], exact.Covariance[0]);
        Assert.Throws<ArgumentOutOfRangeException>(() => DatalinkKernel.Quantize(in raw, -1.0));
    }

    [Fact]
    public void DatalinkPacketRingOrdersByDeliveryTickThenSenderIdAndPopsDeterministically()
    {
        var ring = new DatalinkPacketRing(4);
        CovMatrix9 cov = Phase4D2TestKit.DiagonalCovariance(100.0, 10.0, 2.0);
        DatalinkTrackPacket p1 = Phase4D2TestKit.MakePacket(DatalinkKind.Link16, DatalinkNodeRole.Fighter) with
        {
            TimestampS = 1.0,
            TimestampTick = 10U,
            PositionM = new Vec3d(1, 0, 0),
            VelocityMps = default,
            AccelerationMps2 = default,
            Covariance = cov,
            ContributorMask = 1UL,
            LastFusedTick = 0U,
            SenderId = 3,
            DeliveryTick = 25,
            PacketId = 1,
        };
        DatalinkTrackPacket p2 = p1 with { SenderId = 1, DeliveryTick = 20, PacketId = 2 };
        DatalinkTrackPacket p3 = p1 with { SenderId = 5, DeliveryTick = 10, PacketId = 3 };
        DatalinkTrackPacket p4 = p1 with { SenderId = 1, DeliveryTick = 20, PacketId = 4 };
        DatalinkTrackPacket p5 = p1 with { SenderId = 2, DeliveryTick = 30, PacketId = 5 };

        Assert.True(ring.TryEnqueue(in p1));
        Assert.True(ring.TryEnqueue(in p2));
        Assert.True(ring.TryEnqueue(in p3));
        Assert.True(ring.TryEnqueue(in p4));
        Assert.False(ring.TryEnqueue(in p5));
        Assert.Equal(4, ring.Count);

        ReadOnlySpan<DatalinkTrackPacket> sorted = ring.Packets;
        Assert.Equal(3U, sorted[0].PacketId);
        Assert.Equal(2U, sorted[1].PacketId);
        Assert.Equal(4U, sorted[2].PacketId);
        Assert.Equal(1U, sorted[3].PacketId);

        var copy = new DatalinkTrackPacket[4];
        Assert.Equal(4, ring.CopyTo(copy));
        var clone = new DatalinkPacketRing(4);
        clone.CopyFrom(copy);

        DatalinkTrackPacket[] dest = new DatalinkTrackPacket[4];
        Assert.Throws<ArgumentException>(() => ring.PopDue(20U, dest.AsSpan(0, 2)));
        Assert.Equal(4, ring.Count);

        int popped = ring.PopDue(20U, dest);
        Assert.Equal(3, popped);
        Assert.Equal(3U, dest[0].PacketId);
        Assert.Equal(2U, dest[1].PacketId);
        Assert.Equal(4U, dest[2].PacketId);
        Assert.Equal(1, ring.Count);
        Assert.Equal(1U, ring.Packets[0].PacketId);

        Assert.Equal(4, clone.Count);
        ring.Clear();
        Assert.Equal(0, ring.Count);
    }

    [Fact]
    public void DatalinkPacketRingWarmEnqueuePopHasZeroAllocations()
    {
        var ring = new DatalinkPacketRing(8);
        CovMatrix9 cov = Phase4D2TestKit.DiagonalCovariance(100.0, 10.0, 2.0);
        DatalinkTrackPacket packet = Phase4D2TestKit.MakePacket(DatalinkKind.Link16, DatalinkNodeRole.Fighter) with
        {
            TimestampS = 1.0,
            TimestampTick = 10U,
            PositionM = new Vec3d(1000, 0, 500),
            VelocityMps = default,
            AccelerationMps2 = default,
            Covariance = cov,
            ContributorMask = 1UL,
            LastFusedTick = 0U,
            SenderId = 2U,
            DeliveryTick = 12U,
        };
        DatalinkTrackPacket[] popped = new DatalinkTrackPacket[8];

        for (int i = 0; i < 64; i++)
        {
            ring.TryEnqueue(in packet);
            ring.PopDue(12U, popped);
        }

        long before = GC.GetAllocatedBytesForCurrentThread();
        for (int i = 0; i < 1000; i++)
        {
            ring.TryEnqueue(in packet);
            ring.PopDue(12U, popped);
        }

        long delta = GC.GetAllocatedBytesForCurrentThread() - before;
        Assert.Equal(0L, delta);
    }
}
