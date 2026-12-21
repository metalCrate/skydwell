using System;
using SimCore.Contracts;

namespace SimCore;

/// <summary>
/// Shared input/output validation for the Phase 4D-2 datalink and track-fusion kernels.
/// Every public kernel validates finite inputs up front and throws
/// <see cref="ArgumentOutOfRangeException"/> on non-finite or structurally invalid values.
/// </summary>
internal static class DatalinkValidation
{
    internal static void ValidateVec3(in Vec3d value, string paramName)
    {
        if (!double.IsFinite(value.X) || !double.IsFinite(value.Y) || !double.IsFinite(value.Z))
        {
            throw new ArgumentOutOfRangeException(paramName, "Vector components must be finite.");
        }
    }

    internal static void ValidateUnitQuaternion(in Quatd value, string paramName)
    {
        if (!double.IsFinite(value.X) || !double.IsFinite(value.Y) || !double.IsFinite(value.Z) || !double.IsFinite(value.W))
        {
            throw new ArgumentOutOfRangeException(paramName, "Quaternion components must be finite.");
        }

        double normSquared = (value.X * value.X) + (value.Y * value.Y) + (value.Z * value.Z) + (value.W * value.W);
        if (!(Math.Abs(normSquared - 1.0) <= 1e-6))
        {
            throw new ArgumentOutOfRangeException(paramName, "Quaternion must be a unit quaternion (squared norm within 1e-6 of 1).");
        }
    }

    internal static void ValidateCovariance(in CovMatrix9 covariance, string paramName)
    {
        for (int i = 0; i < 81; i++)
        {
            if (!double.IsFinite(covariance[i]))
            {
                throw new ArgumentOutOfRangeException(paramName, "Covariance matrix entries must be finite.");
            }
        }
    }

    internal static void ValidateBlockCovariance(in CovMatrix9 covariance, string paramName, int dimension)
    {
        for (int r = 0; r < dimension; r++)
        {
            int rowBase = r * 9;
            for (int c = 0; c < dimension; c++)
            {
                if (!double.IsFinite(covariance[rowBase + c]))
                {
                    throw new ArgumentOutOfRangeException(paramName, "Covariance matrix entries must be finite.");
                }
            }
        }
    }

    internal static bool IsFiniteVec3(in Vec3d value) =>
        double.IsFinite(value.X) && double.IsFinite(value.Y) && double.IsFinite(value.Z);

    internal static bool IsFiniteCovariance(in CovMatrix9 covariance)
    {
        for (int i = 0; i < 81; i++)
        {
            if (!double.IsFinite(covariance[i]))
            {
                return false;
            }
        }

        return true;
    }

    /// <summary>Validates the public <see cref="Track3D"/> contract: finite state/covariance and finite nonnegative time.</summary>
    internal static void ValidateTrack3D(in Track3D track, string paramName)
    {
        if (!IsFiniteVec3(in track.PositionM) || !IsFiniteVec3(in track.VelocityMps) || !IsFiniteVec3(in track.AccelerationMps2))
        {
            throw new ArgumentOutOfRangeException(paramName, "Track position, velocity and acceleration must be finite.");
        }

        if (!double.IsFinite(track.TimestampS) || track.TimestampS < 0.0)
        {
            throw new ArgumentOutOfRangeException(paramName, "Track timestamp must be finite and nonnegative.");
        }

        ValidateCovariance(in track.Covariance, paramName);
    }

    /// <summary>Guards arithmetic results; non-finite results indicate overflow from extreme (but finite) inputs.</summary>
    internal static void ValidateTrack3DResult(in Track3D track, string operation)
    {
        if (!IsFiniteVec3(in track.PositionM) || !IsFiniteVec3(in track.VelocityMps) || !IsFiniteVec3(in track.AccelerationMps2) ||
            !IsFiniteCovariance(in track.Covariance) || !double.IsFinite(track.TimestampS))
        {
            throw new InvalidOperationException(operation);
        }
    }

    /// <summary>
    /// Validates the finite kinematic/covariance payload of a datalink packet. Kind, role and
    /// timestamp ordering are policy checks performed by the individual kernels.
    /// </summary>
    internal static void ValidatePacketKinematics(in DatalinkTrackPacket packet, string paramName)
    {
        if (!IsFiniteVec3(in packet.PositionM) || !IsFiniteVec3(in packet.VelocityMps) || !IsFiniteVec3(in packet.AccelerationMps2))
        {
            throw new ArgumentOutOfRangeException(paramName, "Packet position, velocity and acceleration must be finite.");
        }

        ValidateCovariance(in packet.Covariance, paramName);
        if (!double.IsFinite(packet.QuantizationM) || packet.QuantizationM < 0.0)
        {
            throw new ArgumentOutOfRangeException(paramName, "Packet quantization metadata must be finite and nonnegative.");
        }
    }

    internal static void ValidatePacketResult(in DatalinkTrackPacket packet, string operation)
    {
        if (!IsFiniteVec3(in packet.PositionM) || !IsFiniteVec3(in packet.VelocityMps) || !IsFiniteVec3(in packet.AccelerationMps2) ||
            !IsFiniteCovariance(in packet.Covariance))
        {
            throw new InvalidOperationException(operation);
        }
    }
}

/// <summary>
/// Scale-invariant Fast Covariance Intersection (CI) over the 9-state [position, velocity,
/// acceleration] track covariance, with a symmetry + diagonal-jitter Cholesky guard and the
/// cyclic-rumor filter mandated by Phase 4D-2 section 3.
/// </summary>
/// <remarks>
/// <para>
/// All kernels use <c>double</c> precision, fixed-size <c>stackalloc</c> scratch only and never
/// allocate on the heap. Covariances are row-major 9x9 (<c>p[row * 9 + col]</c>).
/// </para>
/// <para>
/// The scaling matrix is S = diag(100, 100, 100, 20, 20, 20, 5, 5, 5) in SI units
/// (m, m/s, m/s^2). Regularization adds eps * S_i^2 to diagonal entry i with eps = 1e-6, so
/// the jitter is unit-consistent (0.01 m^2 for position, 4e-4 m^2/s^2 for velocity,
/// 2.5e-5 m^2/s^4 for acceleration) when inverting input covariances P1 and P2 (slightly
/// weakening confidence before inversion). When inverting the fused information matrix
/// Yf = omega * P1^-1 + (1 - omega) * P2^-1, the guard uses the dimensionally consistent inverse
/// scaling eps / S_i^2 (1e-10 m^-2 for position, 2.5e-9 s^2/m^2 for velocity, 4e-8 s^4/m^2 for
/// acceleration) purely for Cholesky conditioning; adding positive jitter to an information
/// matrix slightly increases the information diagonal rather than weakening confidence.
/// </para>
/// </remarks>
public static class FastCi
{
    /// <summary>Minimum weight placed on the local covariance inverse.</summary>
    public const double OmegaMin = 0.05;

    /// <summary>Maximum weight placed on the local covariance inverse.</summary>
    public const double OmegaMax = 0.95;

    /// <summary>Relative diagonal regularization added before every Cholesky inversion, scaled by S_i^2.</summary>
    public const double RegularizationEpsilon = 1e-6;

    private const int ElementCount = 81;
    private const int ReducedDimension = 6;
    private const int FullDimension = 9;

    private static double ScaleFor(int stateIndex)
    {
        if (stateIndex < 3)
        {
            return 100.0;
        }

        if (stateIndex < 6)
        {
            return 20.0;
        }

        return 5.0;
    }

    /// <summary>
    /// Scale-invariant CI weight for the local covariance P1:
    /// <c>omega = clamp(tr(S^-1 P2 S^-1) / (tr(S^-1 P1 S^-1) + tr(S^-1 P2 S^-1)), 0.05, 0.95)</c>.
    /// Because S is diagonal, <c>tr(S^-1 P S^-1) = sum_i P_ii / S_i^2</c>. Only diagonal entries of
    /// the included states are read. When <paramref name="includeAcceleration"/> is false only
    /// the 6x6 position/velocity subblock contributes. If the combined trace is non-positive or
    /// non-finite, equal weights (0.5) are returned.
    /// </summary>
    /// <exception cref="ArgumentOutOfRangeException">An included covariance entry is non-finite.</exception>
    public static double ComputeOmega(in CovMatrix9 p1, in CovMatrix9 p2, bool includeAcceleration = true)
    {
        int dimension = includeAcceleration ? FullDimension : ReducedDimension;
        DatalinkValidation.ValidateBlockCovariance(in p1, nameof(p1), dimension);
        DatalinkValidation.ValidateBlockCovariance(in p2, nameof(p2), dimension);

        double trace1 = 0.0;
        double trace2 = 0.0;
        for (int i = 0; i < dimension; i++)
        {
            double scale = ScaleFor(i);
            double inverseScaleSquared = 1.0 / (scale * scale);
            int diagonal = (i * 9) + i;
            trace1 += p1[diagonal] * inverseScaleSquared;
            trace2 += p2[diagonal] * inverseScaleSquared;
        }

        double denominator = trace1 + trace2;
        if (!(denominator > 0.0) || !double.IsFinite(denominator))
        {
            return 0.5;
        }

        double omega = trace2 / denominator;
        if (!double.IsFinite(omega))
        {
            return 0.5;
        }

        return Math.Clamp(omega, OmegaMin, OmegaMax);
    }

    /// <summary>
    /// Inverts a covariance matrix through a deterministic lower-triangular Cholesky
    /// factorization (<c>A = L L^T</c>) after enforcing symmetry and diagonal jitter:
    /// <c>A_reg = 0.5 (P + P^T) + eps S^2</c>.
    /// </summary>
    /// <param name="p">Row-major 9x9 covariance.</param>
    /// <param name="inverse">
    /// Destination span of at least 81 doubles, row-major 9x9. It receives the inverse of the
    /// regularized matrix. With <paramref name="includeAcceleration"/> false only the leading
    /// 6x6 position/velocity block is inverted; acceleration rows/columns are written as finite
    /// zero. Only the first 81 entries are written.
    /// </param>
    /// <param name="includeAcceleration">False to restrict the inversion to the 6x6 position/velocity subblock.</param>
    /// <returns>
    /// True when the inversion succeeded. In non-invariant builds the method returns false (and
    /// zeroes the destination) only when a Cholesky pivot is not strictly positive/finite, i.e.
    /// the regularized matrix is not SPD after the jitter guard. Non-finite input throws
    /// <see cref="ArgumentOutOfRangeException"/> and a destination shorter than 81 elements
    /// throws <see cref="ArgumentException"/>. Under <c>SIM_INVARIANTS</c> a non-SPD matrix after
    /// the guard throws <see cref="InvalidOperationException"/> (SPD is verified by the Cholesky
    /// pivots).
    /// </returns>
    public static bool TryInvertSpd(in CovMatrix9 p, Span<double> inverse, bool includeAcceleration = true)
        => TryInvertSpdCore(in p, inverse, includeAcceleration, isInformationMatrix: false);

    internal static bool TryInvertSpdCore(in CovMatrix9 p, Span<double> inverse, bool includeAcceleration, bool isInformationMatrix)
    {
        if (inverse.Length < ElementCount)
        {
            throw new ArgumentException("Inverse destination span must contain at least 81 elements (row-major 9x9).", nameof(inverse));
        }

        int dimension = includeAcceleration ? FullDimension : ReducedDimension;
        DatalinkValidation.ValidateBlockCovariance(in p, nameof(p), dimension);

        Span<double> normalized = inverse.Slice(0, ElementCount);
        normalized.Clear();

        Span<double> lower = stackalloc double[ElementCount];
        lower.Clear();
        for (int r = 0; r < dimension; r++)
        {
            int rowBase = r * 9;
            for (int c = 0; c <= r; c++)
            {
                double sum = 0.5 * (p[rowBase + c] + p[(c * 9) + r]);
                if (r == c)
                {
                    double scale = ScaleFor(r);
                    double scaleSq = scale * scale;
                    sum += isInformationMatrix ? (RegularizationEpsilon / scaleSq) : (RegularizationEpsilon * scaleSq);
                }

                for (int k = 0; k < c; k++)
                {
                    sum -= lower[rowBase + k] * lower[(c * 9) + k];
                }

                if (r == c)
                {
                    if (!(sum > 0.0) || !double.IsFinite(sum))
                    {
                        return InversionFailed(normalized);
                    }

                    lower[rowBase + c] = Math.Sqrt(sum);
                }
                else
                {
                    double pivot = lower[(c * 9) + c];
                    double value = sum / pivot;
                    if (!double.IsFinite(value))
                    {
                        return InversionFailed(normalized);
                    }

                    lower[rowBase + c] = value;
                }
            }
        }

        // Invert the lower-triangular factor L by forward substitution (L * Linv = I).
        Span<double> lowerInverse = stackalloc double[ElementCount];
        lowerInverse.Clear();
        for (int column = 0; column < dimension; column++)
        {
            double inverseDiagonal = 1.0 / lower[(column * 9) + column];
            if (!double.IsFinite(inverseDiagonal))
            {
                return InversionFailed(normalized);
            }

            lowerInverse[(column * 9) + column] = inverseDiagonal;
            for (int r = column + 1; r < dimension; r++)
            {
                double sum = 0.0;
                for (int k = column; k < r; k++)
                {
                    sum += lower[(r * 9) + k] * lowerInverse[(k * 9) + column];
                }

                double value = -sum / lower[(r * 9) + r];
                if (!double.IsFinite(value))
                {
                    return InversionFailed(normalized);
                }

                lowerInverse[(r * 9) + column] = value;
            }
        }

        // A^-1 = L^-T L^-1. Compute the upper triangle and mirror it for exact symmetry.
        for (int r = 0; r < dimension; r++)
        {
            for (int c = r; c < dimension; c++)
            {
                double sum = 0.0;
                for (int k = c; k < dimension; k++)
                {
                    sum += lowerInverse[(k * 9) + r] * lowerInverse[(k * 9) + c];
                }

                if (!double.IsFinite(sum))
                {
                    return InversionFailed(normalized);
                }

                normalized[(r * 9) + c] = sum;
                normalized[(c * 9) + r] = sum;
            }
        }

        return true;
    }

    /// <summary>
    /// Cyclic rumor-loop gate: returns true when the incoming track contributes no network
    /// participant absent from the local contributor mask and its source tick is not newer than
    /// the local last-fused tick. Such an echo must be skipped to prevent double-counting shared
    /// information around a mesh cycle.
    /// </summary>
    public static bool ShouldSkipFusion(ulong localContributorMask, uint localLastFusedTick, ulong incomingContributorMask, uint incomingTimestampTick) =>
        (incomingContributorMask & ~localContributorMask) == 0UL && incomingTimestampTick <= localLastFusedTick;

    /// <summary>
    /// Fuses a local 3D track with an incoming (typically OOSM-propagated datalink) track using
    /// scale-invariant Fast CI. Heap-allocation free.
    /// </summary>
    /// <remarks>
    /// Semantics:
    /// <list type="bullet">
    /// <item>Both tracks are validated first; non-finite state, covariance or non-finite/negative
    /// timestamp throws <see cref="ArgumentOutOfRangeException"/>.</item>
    /// <item>When the local track is valid: an incoming track that is itself invalid is ignored
    /// (local is returned unchanged), and a rumor echo (see <see cref="ShouldSkipFusion"/>) is
    /// skipped by returning local unchanged.</item>
    /// <item>When the local track is invalid the incoming track is adopted: state, covariance and
    /// metadata come from incoming, except <c>TrackId</c> keeps the local slot id when nonzero
    /// (otherwise incoming's id) and <c>LastFusedTick</c> becomes
    /// <c>max(local.LastFusedTick, incoming.LastFusedTick, incoming.TimestampTick)</c>.</item>
    /// <item>The 9x9 acceleration-inclusive fusion is used only when
    /// <paramref name="includeAcceleration"/> is true and both tracks have
    /// <c>HasAcceleration</c>. Otherwise only the 6x6 position/velocity block is fused; local
    /// acceleration and its 3x3 covariance block are preserved (symmetrized), all
    /// position/velocity-acceleration cross blocks are zero, and the output
    /// <c>HasAcceleration</c> equals <c>local.HasAcceleration</c>.</item>
    /// <item>Fused output: TrackId local, Valid = local.Valid || incoming.Valid, State =
    /// local.State, Confidence = Nominal only when both are Nominal else
    /// TentativeGhostAmbiguous, SourceDomain = local.SourceDomain, MeasurementMask = union,
    /// HasValidRange = OR, ContributorMask = OR, LastFusedTick =
    /// max(local.LastFusedTick, incoming.LastFusedTick, incoming.TimestampTick), TimestampTick =
    /// local.TimestampTick, TimestampS = max(local.TimestampS, incoming.TimestampS).</item>
    /// </list>
    /// </remarks>
    /// <exception cref="ArgumentOutOfRangeException">An input track contains non-finite or invalid state, covariance or time.</exception>
    /// <exception cref="InvalidOperationException">
    /// A covariance could not be inverted after regularization (non-SPD in non-invariant builds)
    /// or the fused arithmetic overflowed to a non-finite value.
    /// </exception>
    public static Track3D Fuse(in Track3D local, in Track3D incoming, bool includeAcceleration = true)
    {
        DatalinkValidation.ValidateTrack3D(in local, nameof(local));
        DatalinkValidation.ValidateTrack3D(in incoming, nameof(incoming));

        if (!local.Valid)
        {
            return AdoptIncomingTrack(in local, in incoming);
        }

        if (!incoming.Valid)
        {
            return local;
        }

        if (ShouldSkipFusion(local.ContributorMask, local.LastFusedTick, incoming.ContributorMask, incoming.TimestampTick))
        {
            return local;
        }

        bool useAcceleration = includeAcceleration && local.HasAcceleration && incoming.HasAcceleration;
        double omega = ComputeOmega(in local.Covariance, in incoming.Covariance, useAcceleration);
        return FuseCore(in local, in incoming, omega, useAcceleration);
    }

    /// <summary>
    /// Test/control hook: identical to <see cref="Fuse(in Track3D, in Track3D, bool)"/> but with
    /// an explicit CI weight <paramref name="omega"/> instead of the scale-invariant closed form.
    /// The value must be finite and within [0, 1] (it is not clamped, so tests can drive the
    /// endpoints); <see cref="Fuse(in Track3D, in Track3D, bool)"/> always supplies a weight
    /// clamped to [<see cref="OmegaMin"/>, <see cref="OmegaMax"/>].
    /// </summary>
    public static Track3D FuseWithOmega(in Track3D local, in Track3D incoming, double omega, bool includeAcceleration = true)
    {
        if (!double.IsFinite(omega) || omega < 0.0 || omega > 1.0)
        {
            throw new ArgumentOutOfRangeException(nameof(omega), "Omega must be finite and within [0, 1].");
        }

        DatalinkValidation.ValidateTrack3D(in local, nameof(local));
        DatalinkValidation.ValidateTrack3D(in incoming, nameof(incoming));

        if (!local.Valid)
        {
            return AdoptIncomingTrack(in local, in incoming);
        }

        if (!incoming.Valid)
        {
            return local;
        }

        if (ShouldSkipFusion(local.ContributorMask, local.LastFusedTick, incoming.ContributorMask, incoming.TimestampTick))
        {
            return local;
        }

        bool useAcceleration = includeAcceleration && local.HasAcceleration && incoming.HasAcceleration;
        return FuseCore(in local, in incoming, omega, useAcceleration);
    }

    private static Track3D AdoptIncomingTrack(in Track3D local, in Track3D incoming)
    {
        Track3D result = incoming;
        result.TrackId = local.TrackId != 0U ? local.TrackId : incoming.TrackId;
        result.LastFusedTick = MaxLastFusedTick(local.LastFusedTick, incoming.LastFusedTick, incoming.TimestampTick);
        return result;
    }

    private static Track3D FuseCore(in Track3D local, in Track3D incoming, double omega, bool useAcceleration)
    {
        int dimension = useAcceleration ? FullDimension : ReducedDimension;
        double complement = 1.0 - omega;

        Span<double> y1 = stackalloc double[ElementCount];
        Span<double> y2 = stackalloc double[ElementCount];
        Span<double> yf = stackalloc double[ElementCount];
        Span<double> pf = stackalloc double[ElementCount];
        Span<double> x1 = stackalloc double[FullDimension];
        Span<double> x2 = stackalloc double[FullDimension];
        Span<double> informationVector = stackalloc double[FullDimension];
        Span<double> fusedState = stackalloc double[FullDimension];

        if (!TryInvertSpd(in local.Covariance, y1, useAcceleration) || !TryInvertSpd(in incoming.Covariance, y2, useAcceleration))
        {
            throw new InvalidOperationException("Fast CI input covariance is not positive definite after regularization.");
        }

        CovMatrix9 yfCovariance = default;
        for (int r = 0; r < dimension; r++)
        {
            int rowBase = r * 9;
            for (int c = 0; c < dimension; c++)
            {
                int index = rowBase + c;
                double value = (omega * y1[index]) + (complement * y2[index]);
                yf[index] = value;
                yfCovariance[index] = value;
            }
        }

        if (!TryInvertSpdCore(in yfCovariance, pf, useAcceleration, isInformationMatrix: true))
        {
            throw new InvalidOperationException("Fast CI fused information matrix is not positive definite after regularization.");
        }

        for (int i = 0; i < dimension; i++)
        {
            x1[i] = StateComponent(in local, i);
            x2[i] = StateComponent(in incoming, i);
        }

        for (int i = 0; i < dimension; i++)
        {
            int rowBase = i * 9;
            double localInformation = 0.0;
            double incomingInformation = 0.0;
            for (int j = 0; j < dimension; j++)
            {
                localInformation += y1[rowBase + j] * x1[j];
                incomingInformation += y2[rowBase + j] * x2[j];
            }

            informationVector[i] = (omega * localInformation) + (complement * incomingInformation);
        }

        for (int i = 0; i < dimension; i++)
        {
            int rowBase = i * 9;
            double value = 0.0;
            for (int j = 0; j < dimension; j++)
            {
                value += pf[rowBase + j] * informationVector[j];
            }

            fusedState[i] = value;
        }

        Track3D result = local;
        result.Valid = local.Valid || incoming.Valid;
        result.Confidence = local.Confidence == TrackConfidence.Nominal && incoming.Confidence == TrackConfidence.Nominal
            ? TrackConfidence.Nominal
            : TrackConfidence.TentativeGhostAmbiguous;
        result.SourceDomain = local.SourceDomain;
        result.MeasurementMask = local.MeasurementMask | incoming.MeasurementMask;
        result.HasValidRange = local.HasValidRange || incoming.HasValidRange;
        result.ContributorMask = local.ContributorMask | incoming.ContributorMask;
        result.LastFusedTick = MaxLastFusedTick(local.LastFusedTick, incoming.LastFusedTick, incoming.TimestampTick);
        result.TimestampTick = local.TimestampTick;
        result.TimestampS = Math.Max(local.TimestampS, incoming.TimestampS);
        result.PositionM = new Vec3d(fusedState[0], fusedState[1], fusedState[2]);
        result.VelocityMps = new Vec3d(fusedState[3], fusedState[4], fusedState[5]);

        CovMatrix9 outputCovariance = default;
        if (useAcceleration)
        {
            result.AccelerationMps2 = new Vec3d(fusedState[6], fusedState[7], fusedState[8]);
            result.HasAcceleration = true;
            for (int i = 0; i < ElementCount; i++)
            {
                outputCovariance[i] = pf[i];
            }
        }
        else
        {
            // Acceleration is unmeasured on at least one side (or excluded by the caller):
            // fuse only position/velocity and preserve the local acceleration estimate and its
            // own covariance block, with zero cross-coupling to the fused pos/vel block.
            result.AccelerationMps2 = local.AccelerationMps2;
            result.HasAcceleration = local.HasAcceleration;
            for (int r = 0; r < ReducedDimension; r++)
            {
                int rowBase = r * 9;
                for (int c = 0; c < ReducedDimension; c++)
                {
                    outputCovariance[rowBase + c] = pf[rowBase + c];
                }
            }

            for (int r = 0; r < 3; r++)
            {
                int row = 6 + r;
                for (int c = 0; c < 3; c++)
                {
                    int column = 6 + c;
                    double symmetric = 0.5 * (local.Covariance[(row * 9) + column] + local.Covariance[(column * 9) + row]);
                    outputCovariance[(row * 9) + column] = symmetric;
                    outputCovariance[(column * 9) + row] = symmetric;
                }
            }
        }

        result.Covariance = outputCovariance;
        DatalinkValidation.ValidateTrack3DResult(in result, "Fast CI fusion produced a non-finite track state or covariance.");
        return result;
    }

    private static double StateComponent(in Track3D track, int index)
    {
        switch (index)
        {
            case 0:
                return track.PositionM.X;
            case 1:
                return track.PositionM.Y;
            case 2:
                return track.PositionM.Z;
            case 3:
                return track.VelocityMps.X;
            case 4:
                return track.VelocityMps.Y;
            case 5:
                return track.VelocityMps.Z;
            case 6:
                return track.AccelerationMps2.X;
            case 7:
                return track.AccelerationMps2.Y;
            default:
                return track.AccelerationMps2.Z;
        }
    }

    private static uint MaxLastFusedTick(uint localLastFusedTick, uint incomingLastFusedTick, uint incomingTimestampTick)
    {
        uint result = localLastFusedTick > incomingLastFusedTick ? localLastFusedTick : incomingLastFusedTick;
        return result > incomingTimestampTick ? result : incomingTimestampTick;
    }

    private static bool InversionFailed(Span<double> normalized)
    {
#if SIM_INVARIANTS
        throw new InvalidOperationException("Fast CI covariance is not positive definite after symmetry and diagonal-jitter regularization.");
#else
        normalized.Clear();
        return false;
#endif
    }
}

/// <summary>
/// Zero-rewind Out-of-Sequence Measurement (OOSM) forward propagation for tactical datalink
/// track packets. A stale measurement at t_m is propagated forward to current time t_k with
/// exponentially damped acceleration (tau = 2 s) and a per-axis maneuver process-noise
/// covariance Q_man(dt), never by rewinding the filter history.
/// </summary>
/// <remarks>
/// <para>
/// Only 3D fire-control links (<see cref="DatalinkKind.Link16"/> and
/// <see cref="DatalinkKind.MadlIfdl"/>) and defined node roles are propagated. Voice GCI and
/// Cold War Link-4A packets are rejected (no automated OOSM / 3D IMM fusion for those eras).
/// </para>
/// <para>
/// State propagation per ENU axis (tau = <see cref="AccelerationDecayTauS"/>,
/// e = exp(-dt/tau)): a' = a e, v' = v + a tau (1 - e),
/// p' = p + v dt + a tau (dt - tau (1 - e)).
/// Covariance: P' = F P F^T + Q_man(dt) with the standard [pos, vel, acc] transition blocks and
/// Q1D = q [[dt^4/4, dt^3/2, dt^2/2], [dt^3/2, dt^2, dt], [dt^2/2, dt, 1]]. As specified, the
/// bottom-right entry is q independent of dt, so Q_man(0) still adds q to each acceleration
/// diagonal while leaving position/velocity state and covariance unchanged.
/// </para>
/// <para>
/// Zero heap allocations: only <c>stackalloc</c> scratch is used.
/// </para>
/// </remarks>
public static class OosmPropagator
{
    /// <summary>Stale discard cutoff for fighter tactical links, in seconds.</summary>
    public const double FighterStaleCutoffS = 6.0;

    /// <summary>Stale discard cutoff for AWACS/GCI surveillance links, in seconds.</summary>
    public const double AwacsStaleCutoffS = 15.0;

    /// <summary>Exponential acceleration damping time constant, in seconds.</summary>
    public const double AccelerationDecayTauS = 2.0;

    /// <summary>Maneuver process-noise intensity q_man = (25 m/s^2)^2 / s, in m^2/s^5.</summary>
    public const double ManeuverProcessNoiseM2PerS5 = 625.0;

    private const double StaleToleranceS = 1e-9;
    private const int ElementCount = 81;

    /// <summary>
    /// Resolves the stale-packet discard cutoff from the sender role: 15 s for
    /// <see cref="DatalinkNodeRole.AwacsGci"/>, 6 s for <see cref="DatalinkNodeRole.Fighter"/>.
    /// Independent of link kind; Voice/Cold War packets are still rejected by
    /// <see cref="TryForwardPropagate"/>.
    /// </summary>
    /// <exception cref="ArgumentOutOfRangeException"><c>packet.SenderRole</c> is not a defined role.</exception>
    public static double ResolveStaleCutoffS(in DatalinkTrackPacket packet)
    {
        switch (packet.SenderRole)
        {
            case DatalinkNodeRole.Fighter:
                return FighterStaleCutoffS;
            case DatalinkNodeRole.AwacsGci:
                return AwacsStaleCutoffS;
            default:
                throw new ArgumentOutOfRangeException(nameof(packet), "Packet sender role is not a defined datalink node role.");
        }
    }

    /// <summary>
    /// Attempts to forward-propagate a datalink packet to the current simulation time.
    /// </summary>
    /// <param name="packet">Received packet; kinematic state, covariance and quantization metadata must be finite and nonnegative.</param>
    /// <param name="currentTimeS">Current simulation time; must be finite and nonnegative.</param>
    /// <param name="currentTick">Current simulation tick, recorded as the propagated track's timestamp tick.</param>
    /// <param name="propagated">The propagated 3D track when accepted; default when rejected.</param>
    /// <returns>
    /// False (with <paramref name="propagated"/> set to default) when the packet is not a
    /// Link16/MADL-IFDL packet, its sender role is undefined, its source or state timestamp is
    /// non-finite/negative or inconsistent, it is future-dated relative to current time (age
    /// dt &lt; 0), or its source measurement is stale (age dt &gt; role cutoff + 1e-9). Otherwise true.
    /// </returns>
    /// <remarks>
    /// The propagated track has: TrackId from the packet, Valid = true, State = Firm,
    /// Confidence/SourceDomain/ContributorMask from the packet/domain, MeasurementMask =
    /// Range | Azimuth | Elevation, HasValidRange = true, HasAcceleration =
    /// packet.HasAcceleration || stateDt &gt; 0 (any positive state delay adds acceleration
    /// maneuver noise, making acceleration measured), LastFusedTick = packet.LastFusedTick,
    /// TimestampTick = currentTick, TimestampS = currentTimeS and SourceDomain = Datalink.
    /// Staleness ages from <see cref="DatalinkTrackPacket.TimestampS"/> (the source measurement
    /// time); kinematic propagation advances from <see cref="DatalinkTrackPacket.StateTimestampS"/>
    /// when it is positive, or from <see cref="DatalinkTrackPacket.TimestampS"/> when it is the
    /// legacy zero sentinel. Negative or non-finite state timestamps are rejected. This keeps a
    /// coasted world packet whose state is already at the send time from being propagated a
    /// second time from its older source timestamp.
    /// </remarks>
    /// <exception cref="ArgumentOutOfRangeException">
    /// <paramref name="currentTimeS"/> is non-finite or negative, or the packet kinematic state,
    /// covariance or quantization metadata is non-finite (or metadata negative).
    /// </exception>
    /// <exception cref="InvalidOperationException">Arithmetic overflow produced a non-finite propagated state or covariance.</exception>
    public static bool TryForwardPropagate(in DatalinkTrackPacket packet, double currentTimeS, uint currentTick, out Track3D propagated)
    {
        if (!double.IsFinite(currentTimeS) || currentTimeS < 0.0)
        {
            throw new ArgumentOutOfRangeException(nameof(currentTimeS), "Current simulation time must be finite and nonnegative.");
        }

        DatalinkValidation.ValidatePacketKinematics(in packet, nameof(packet));

        if (packet.Kind != DatalinkKind.Link16 && packet.Kind != DatalinkKind.MadlIfdl)
        {
            propagated = default;
            return false;
        }

        if (packet.SenderRole != DatalinkNodeRole.Fighter && packet.SenderRole != DatalinkNodeRole.AwacsGci)
        {
            propagated = default;
            return false;
        }

        if (!double.IsFinite(packet.TimestampS) || packet.TimestampS < 0.0)
        {
            propagated = default;
            return false;
        }

        double ageDt = currentTimeS - packet.TimestampS;
        if (ageDt < 0.0)
        {
            propagated = default;
            return false;
        }

        double cutoffS = ResolveStaleCutoffS(in packet);
        if (ageDt > cutoffS + StaleToleranceS)
        {
            propagated = default;
            return false;
        }

        double stateTimeS = packet.StateTimestampS;
        if (!double.IsFinite(stateTimeS) || stateTimeS < 0.0)
        {
            propagated = default;
            return false;
        }

        if (stateTimeS == 0.0)
        {
            stateTimeS = packet.TimestampS;
        }

        // Revalidate the resolved value as well as the raw StateTimestampS: the legacy-zero
        // fallback must never let a non-finite or negative source timestamp into propagation.
        if (!double.IsFinite(stateTimeS) || stateTimeS < 0.0)
        {
            propagated = default;
            return false;
        }

        if (stateTimeS < packet.TimestampS - StaleToleranceS)
        {
            propagated = default;
            return false;
        }

        double dt = currentTimeS - stateTimeS;
        if (dt < 0.0)
        {
            propagated = default;
            return false;
        }

        PropagateCore(
            in packet.PositionM,
            in packet.VelocityMps,
            in packet.AccelerationMps2,
            in packet.Covariance,
            dt,
            out Vec3d positionM,
            out Vec3d velocityMps,
            out Vec3d accelerationMps2,
            out CovMatrix9 covariance);

        Track3D result = new()
        {
            TrackId = packet.TrackId,
            Valid = true,
            State = TrackLifecycleState.Firm,
            Confidence = packet.Confidence,
            SourceDomain = SensorDomain.Datalink,
            MeasurementMask = MeasurementMask.Range | MeasurementMask.Azimuth | MeasurementMask.Elevation,
            HasValidRange = true,
            HasAcceleration = packet.HasAcceleration || dt > 0.0,
            PositionM = positionM,
            VelocityMps = velocityMps,
            AccelerationMps2 = accelerationMps2,
            Covariance = covariance,
            ContributorMask = packet.ContributorMask,
            LastFusedTick = packet.LastFusedTick,
            TimestampTick = currentTick,
            TimestampS = currentTimeS,
        };

        DatalinkValidation.ValidateTrack3DResult(in result, "OOSM propagation produced a non-finite track state or covariance.");
        propagated = result;
        return true;
    }

    /// <summary>
    /// Pure forward-propagation helper for tests/control: applies the same damped-acceleration
    /// state transition and maneuver covariance inflation as <see cref="TryForwardPropagate"/>
    /// to an existing <see cref="Track3D"/> over <paramref name="deltaTimeS"/> seconds.
    /// </summary>
    /// <remarks>
    /// TrackId, Valid, State, Confidence, SourceDomain, MeasurementMask, HasValidRange and
    /// ContributorMask are preserved; LastFusedTick is preserved; TimestampTick becomes
    /// <paramref name="targetTick"/> and TimestampS becomes source.TimestampS + deltaTimeS.
    /// HasAcceleration becomes source.HasAcceleration || deltaTimeS &gt; 0.
    /// </remarks>
    /// <exception cref="ArgumentOutOfRangeException">
    /// The source track has non-finite state/covariance or non-finite/negative timestamp, or
    /// <paramref name="deltaTimeS"/> is non-finite or negative.
    /// </exception>
    /// <exception cref="InvalidOperationException">Arithmetic overflow produced a non-finite state or covariance.</exception>
    public static Track3D Propagate(in Track3D source, double deltaTimeS, uint targetTick)
    {
        if (!double.IsFinite(deltaTimeS) || deltaTimeS < 0.0)
        {
            throw new ArgumentOutOfRangeException(nameof(deltaTimeS), "Propagation interval must be finite and nonnegative.");
        }

        DatalinkValidation.ValidateTrack3D(in source, nameof(source));
        double targetTimeS = source.TimestampS + deltaTimeS;
        if (!double.IsFinite(targetTimeS))
        {
            throw new ArgumentOutOfRangeException(nameof(deltaTimeS), "Propagated timestamp must be finite.");
        }

        PropagateCore(
            in source.PositionM,
            in source.VelocityMps,
            in source.AccelerationMps2,
            in source.Covariance,
            deltaTimeS,
            out Vec3d positionM,
            out Vec3d velocityMps,
            out Vec3d accelerationMps2,
            out CovMatrix9 covariance);

        Track3D result = source;
        result.PositionM = positionM;
        result.VelocityMps = velocityMps;
        result.AccelerationMps2 = accelerationMps2;
        result.Covariance = covariance;
        result.HasAcceleration = source.HasAcceleration || deltaTimeS > 0.0;
        result.TimestampTick = targetTick;
        result.TimestampS = targetTimeS;
        DatalinkValidation.ValidateTrack3DResult(in result, "OOSM propagation produced a non-finite track state or covariance.");
        return result;
    }

    private static void PropagateCore(
        in Vec3d positionM,
        in Vec3d velocityMps,
        in Vec3d accelerationMps2,
        in CovMatrix9 covariance,
        double dt,
        out Vec3d positionOutM,
        out Vec3d velocityOutMps,
        out Vec3d accelerationOutMps2,
        out CovMatrix9 covarianceOut)
    {
        double decay;
        double velocityGain;
        double positionGain;
        if (dt == 0.0)
        {
            decay = 1.0;
            velocityGain = 0.0;
            positionGain = 0.0;
        }
        else
        {
            decay = Math.Exp(-dt / AccelerationDecayTauS);
            velocityGain = AccelerationDecayTauS * (1.0 - decay);
            positionGain = AccelerationDecayTauS * (dt - velocityGain);
        }

        positionOutM = new Vec3d(
            positionM.X + (velocityMps.X * dt) + (accelerationMps2.X * positionGain),
            positionM.Y + (velocityMps.Y * dt) + (accelerationMps2.Y * positionGain),
            positionM.Z + (velocityMps.Z * dt) + (accelerationMps2.Z * positionGain));
        velocityOutMps = new Vec3d(
            velocityMps.X + (accelerationMps2.X * velocityGain),
            velocityMps.Y + (accelerationMps2.Y * velocityGain),
            velocityMps.Z + (accelerationMps2.Z * velocityGain));
        accelerationOutMps2 = new Vec3d(
            accelerationMps2.X * decay,
            accelerationMps2.Y * decay,
            accelerationMps2.Z * decay);

        // F maps [pos, vel, acc] (states grouped by axis, i.e. x y z vx vy vz ax ay az).
        Span<double> transition = stackalloc double[ElementCount];
        transition.Clear();
        for (int axis = 0; axis < 3; axis++)
        {
            int positionIndex = axis;
            int velocityIndex = 3 + axis;
            int accelerationIndex = 6 + axis;
            transition[(positionIndex * 9) + positionIndex] = 1.0;
            transition[(positionIndex * 9) + velocityIndex] = dt;
            transition[(positionIndex * 9) + accelerationIndex] = positionGain;
            transition[(velocityIndex * 9) + velocityIndex] = 1.0;
            transition[(velocityIndex * 9) + accelerationIndex] = velocityGain;
            transition[(accelerationIndex * 9) + accelerationIndex] = decay;
        }

        // F * P, then (F * P) * F^T.
        Span<double> fp = stackalloc double[ElementCount];
        for (int r = 0; r < 9; r++)
        {
            int rowBase = r * 9;
            for (int c = 0; c < 9; c++)
            {
                double sum = 0.0;
                for (int m = 0; m < 9; m++)
                {
                    sum += transition[rowBase + m] * covariance[(m * 9) + c];
                }

                fp[rowBase + c] = sum;
            }
        }

        CovMatrix9 propagated = default;
        for (int r = 0; r < 9; r++)
        {
            int rowBase = r * 9;
            for (int c = r; c < 9; c++)
            {
                double sum = 0.0;
                for (int m = 0; m < 9; m++)
                {
                    sum += fp[rowBase + m] * transition[(c * 9) + m];
                }

                propagated[rowBase + c] = sum;
                propagated[(c * 9) + r] = sum;
            }
        }

        // Q_man(dt; q) per ENU axis for states [pos, vel, acc].
        double dtSquared = dt * dt;
        double dtCubed = dtSquared * dt;
        double dtFourth = dtSquared * dtSquared;
        double q = ManeuverProcessNoiseM2PerS5;
        double qPosPos = q * dtFourth * 0.25;
        double qPosVel = q * dtCubed * 0.5;
        double qPosAcc = q * dtSquared * 0.5;
        double qVelVel = q * dtSquared;
        double qVelAcc = q * dt;
        double qAccAcc = q;
        for (int axis = 0; axis < 3; axis++)
        {
            int positionIndex = axis;
            int velocityIndex = 3 + axis;
            int accelerationIndex = 6 + axis;
            int posRow = positionIndex * 9;
            int velRow = velocityIndex * 9;
            int accRow = accelerationIndex * 9;

            propagated[posRow + positionIndex] += qPosPos;
            propagated[posRow + velocityIndex] += qPosVel;
            propagated[velRow + positionIndex] += qPosVel;
            propagated[posRow + accelerationIndex] += qPosAcc;
            propagated[accRow + positionIndex] += qPosAcc;
            propagated[velRow + velocityIndex] += qVelVel;
            propagated[velRow + accelerationIndex] += qVelAcc;
            propagated[accRow + velocityIndex] += qVelAcc;
            propagated[accRow + accelerationIndex] += qAccAcc;
        }

        covarianceOut = propagated;
    }
}

/// <summary>
/// Era-gated tactical datalink capability defaults, validation, physical propagation gates
/// (4/3-Earth RF horizon + terrain LOS + antenna FOR), ESM detectability and track quantization
/// for Phase 4D-2 section 5.
/// </summary>
/// <remarks>
/// All geometry is world ENU with body FRD (+X forward, +Y right, +Z down). Datalink RF
/// propagation always uses <see cref="HorizonModel.RfFourThirds"/> (8,495,000 m effective
/// radius); EO/IR sensors continue to use the optical geometric horizon.
/// </remarks>
public static class DatalinkKernel
{
    private const double DefaultMainlobeHalfAngleRad = 3.0 * Math.PI / 180.0;
    private const double ForToleranceRad = 1e-12;
    private const double HorizonToleranceM = 1e-9;
    private const double HalfPiRad = Math.PI * 0.5;

    /// <summary>
    /// Resolves the validated era default <see cref="DatalinkSpec"/> for a link kind.
    /// </summary>
    /// <remarks>
    /// Defaults (cadence s / latency s / quantization m / max stale latency s / centre frequency Hz):
    /// VoiceGciWw2 20 / 15 / 1000 / 30 / 1.2e8 (omni quantized SA only, no 3D fusion, no OOSM);
    /// ColdWarGciLink4 2 / 1 / 200 / 15 / 3.0e8 (omni steering vector only, hub-and-spoke, no
    /// peer mesh, no 3D fusion); Link16 1 / 0.5 / 30 / (15 AWACS-GCI, else 6) / 1.0e9 (omni
    /// peer mesh with relay and bearing-strobe sharing, 3D fusion); MadlIfdl 0.25 / 0.1 / 2 /
    /// (15 AWACS-GCI, else 6) / 15e9 (directional 3 deg mainlobe LPI peer mesh, no relay, 3D
    /// fusion, not omni-ESM-detectable). Omni specs carry the 3 deg half-angle as an unused
    /// placeholder.
    /// </remarks>
    /// <exception cref="ArgumentOutOfRangeException"><paramref name="kind"/> is None/undefined or <paramref name="role"/> is undefined.</exception>
    public static DatalinkSpec ForKind(DatalinkKind kind, DatalinkNodeRole role = DatalinkNodeRole.Fighter)
    {
        if (role != DatalinkNodeRole.Fighter && role != DatalinkNodeRole.AwacsGci)
        {
            throw new ArgumentOutOfRangeException(nameof(role), "Datalink node role is not defined.");
        }

        DatalinkSpec spec;
        switch (kind)
        {
            case DatalinkKind.VoiceGciWw2:
                spec = new DatalinkSpec
                {
                    Kind = kind,
                    Role = role,
                    CadenceS = 20.0,
                    LatencyS = 15.0,
                    QuantizationM = 1000.0,
                    MaxLatencyS = 30.0,
                    SupportsThreeDimensionalFusion = false,
                    SupportsPeerMesh = false,
                    SupportsRelay = false,
                    Directional = false,
                    MainlobeHalfAngleRad = DefaultMainlobeHalfAngleRad,
                    OmniEsmDetectable = true,
                    SharesBearingStrobes = false,
                    CenterFrequencyHz = 1.2e8,
                    SteeringVectorOnly = false,
                    QuantizedSaOnly = true,
                };
                break;
            case DatalinkKind.ColdWarGciLink4:
                spec = new DatalinkSpec
                {
                    Kind = kind,
                    Role = role,
                    CadenceS = 2.0,
                    LatencyS = 1.0,
                    QuantizationM = 200.0,
                    MaxLatencyS = 15.0,
                    SupportsThreeDimensionalFusion = false,
                    SupportsPeerMesh = false,
                    SupportsRelay = false,
                    Directional = false,
                    MainlobeHalfAngleRad = DefaultMainlobeHalfAngleRad,
                    OmniEsmDetectable = true,
                    SharesBearingStrobes = false,
                    CenterFrequencyHz = 3.0e8,
                    SteeringVectorOnly = true,
                    QuantizedSaOnly = false,
                };
                break;
            case DatalinkKind.Link16:
                spec = new DatalinkSpec
                {
                    Kind = kind,
                    Role = role,
                    CadenceS = 1.0,
                    LatencyS = 0.5,
                    QuantizationM = 30.0,
                    MaxLatencyS = role == DatalinkNodeRole.AwacsGci ? OosmPropagator.AwacsStaleCutoffS : OosmPropagator.FighterStaleCutoffS,
                    SupportsThreeDimensionalFusion = true,
                    SupportsPeerMesh = true,
                    SupportsRelay = true,
                    Directional = false,
                    MainlobeHalfAngleRad = DefaultMainlobeHalfAngleRad,
                    OmniEsmDetectable = true,
                    SharesBearingStrobes = true,
                    CenterFrequencyHz = 1.0e9,
                    SteeringVectorOnly = false,
                    QuantizedSaOnly = false,
                };
                break;
            case DatalinkKind.MadlIfdl:
                spec = new DatalinkSpec
                {
                    Kind = kind,
                    Role = role,
                    CadenceS = 0.25,
                    LatencyS = 0.1,
                    QuantizationM = 2.0,
                    MaxLatencyS = role == DatalinkNodeRole.AwacsGci ? OosmPropagator.AwacsStaleCutoffS : OosmPropagator.FighterStaleCutoffS,
                    SupportsThreeDimensionalFusion = true,
                    SupportsPeerMesh = true,
                    SupportsRelay = false,
                    Directional = true,
                    MainlobeHalfAngleRad = DefaultMainlobeHalfAngleRad,
                    OmniEsmDetectable = false,
                    SharesBearingStrobes = true,
                    CenterFrequencyHz = 15.0e9,
                    SteeringVectorOnly = false,
                    QuantizedSaOnly = false,
                };
                break;
            default:
                throw new ArgumentOutOfRangeException(nameof(kind), "Datalink kind is not a defined non-None datalink kind.");
        }

        ValidateSpec(spec);
        return spec;
    }

    /// <summary>
    /// Validates a <see cref="DatalinkSpec"/> against the numeric contract and the era hard
    /// gates. Throws <see cref="ArgumentNullException"/> for null and
    /// <see cref="ArgumentOutOfRangeException"/> for any violation.
    /// </summary>
    /// <remarks>
    /// Numeric gates: defined non-None kind, defined role, finite cadence &gt; 0, latency &gt;= 0,
    /// quantization &gt;= 0, max latency &gt; 0, centre frequency &gt; 0; half-angle finite, within
    /// [0, pi/2] for omni links and strictly within (0, pi/2] for directional links.
    /// Era hard gates:
    /// <list type="bullet">
    /// <item>VoiceGciWw2: QuantizedSaOnly, omni-ESM-detectable, no 3D fusion, no peer mesh, no
    /// relay, not directional, no bearing-strobe sharing, not a steering vector.</item>
    /// <item>ColdWarGciLink4: SteeringVectorOnly, omni-ESM-detectable, no 3D fusion, no peer
    /// mesh, no relay, not directional, no bearing-strobe sharing, not a quantized SA plot.</item>
    /// <item>Link16: 3D fusion, peer mesh and bearing-strobe sharing enabled; omni and
    /// ESM-detectable (non-directional links may not claim directional LPI); relay capability
    /// is allowed only here (may be enabled or disabled); MaxLatencyS may not exceed the role
    /// cutoff (6 s fighter, 15 s AWACS/GCI).</item>
    /// <item>MadlIfdl: 3D fusion, peer mesh, bearing-strobe sharing and Directional enabled;
    /// LPI (OmniEsmDetectable false); no relay; no steering-vector/quantized-SA mode;
    /// MaxLatencyS may not exceed the role cutoff (6 s fighter, 15 s AWACS/GCI).</item>
    /// </list>
    /// </remarks>
    public static void ValidateSpec(DatalinkSpec spec)
    {
        ArgumentNullException.ThrowIfNull(spec);

        switch (spec.Kind)
        {
            case DatalinkKind.VoiceGciWw2:
            case DatalinkKind.ColdWarGciLink4:
            case DatalinkKind.Link16:
            case DatalinkKind.MadlIfdl:
                break;
            default:
                throw new ArgumentOutOfRangeException(nameof(spec), "DatalinkSpec.Kind must be a defined non-None datalink kind.");
        }

        if (spec.Role != DatalinkNodeRole.Fighter && spec.Role != DatalinkNodeRole.AwacsGci)
        {
            throw new ArgumentOutOfRangeException(nameof(spec), "DatalinkSpec.Role must be a defined datalink node role.");
        }

        if (!double.IsFinite(spec.CadenceS) || spec.CadenceS <= 0.0)
        {
            throw new ArgumentOutOfRangeException(nameof(spec), "Datalink cadence must be finite and positive.");
        }

        if (!double.IsFinite(spec.LatencyS) || spec.LatencyS < 0.0)
        {
            throw new ArgumentOutOfRangeException(nameof(spec), "Datalink latency must be finite and nonnegative.");
        }

        if (!double.IsFinite(spec.QuantizationM) || spec.QuantizationM < 0.0)
        {
            throw new ArgumentOutOfRangeException(nameof(spec), "Datalink quantization grid must be finite and nonnegative.");
        }

        if (!double.IsFinite(spec.MaxLatencyS) || spec.MaxLatencyS <= 0.0)
        {
            throw new ArgumentOutOfRangeException(nameof(spec), "Datalink maximum latency must be finite and positive.");
        }

        if (!double.IsFinite(spec.CenterFrequencyHz) || spec.CenterFrequencyHz <= 0.0)
        {
            throw new ArgumentOutOfRangeException(nameof(spec), "Datalink centre frequency must be finite and positive.");
        }

        if (!double.IsFinite(spec.MainlobeHalfAngleRad) || spec.MainlobeHalfAngleRad < 0.0 || spec.MainlobeHalfAngleRad > HalfPiRad)
        {
            throw new ArgumentOutOfRangeException(nameof(spec), "Datalink mainlobe half-angle must be finite and within [0, pi/2].");
        }

        if (spec.Directional && spec.MainlobeHalfAngleRad <= 0.0)
        {
            throw new ArgumentOutOfRangeException(nameof(spec), "A directional datalink requires a mainlobe half-angle in (0, pi/2].");
        }

        switch (spec.Kind)
        {
            case DatalinkKind.VoiceGciWw2:
                if (spec.SupportsThreeDimensionalFusion || spec.SupportsPeerMesh || spec.SupportsRelay || spec.Directional ||
                    spec.SharesBearingStrobes || spec.SteeringVectorOnly)
                {
                    throw new ArgumentOutOfRangeException(nameof(spec), "VoiceGciWw2 is a manual quantized omni SA plot: no 3D fusion, peer mesh, relay, directional antenna, bearing-strobe sharing or steering-vector mode.");
                }

                if (!spec.QuantizedSaOnly || !spec.OmniEsmDetectable)
                {
                    throw new ArgumentOutOfRangeException(nameof(spec), "VoiceGciWw2 must be a quantized-SA-only, omni-ESM-detectable emission.");
                }

                break;
            case DatalinkKind.ColdWarGciLink4:
                if (spec.SupportsThreeDimensionalFusion || spec.SupportsPeerMesh || spec.SupportsRelay || spec.Directional ||
                    spec.SharesBearingStrobes || spec.QuantizedSaOnly)
                {
                    throw new ArgumentOutOfRangeException(nameof(spec), "ColdWarGciLink4 is a hub-and-spoke steering-vector link: no 3D fusion, peer mesh, relay, directional antenna, bearing-strobe sharing or quantized-SA mode.");
                }

                if (!spec.SteeringVectorOnly || !spec.OmniEsmDetectable)
                {
                    throw new ArgumentOutOfRangeException(nameof(spec), "ColdWarGciLink4 must be a steering-vector-only, omni-ESM-detectable emission.");
                }

                break;
            case DatalinkKind.Link16:
                if (!spec.SupportsThreeDimensionalFusion || !spec.SupportsPeerMesh || !spec.SharesBearingStrobes ||
                    spec.Directional || !spec.OmniEsmDetectable)
                {
                    throw new ArgumentOutOfRangeException(nameof(spec), "Link16 must be an omni, ESM-detectable peer mesh with 3D fusion and bearing-strobe sharing (an omni link cannot claim directional LPI).");
                }

                if (spec.SteeringVectorOnly || spec.QuantizedSaOnly)
                {
                    throw new ArgumentOutOfRangeException(nameof(spec), "Link16 is a full 3D track link, not a steering-vector or quantized-SA link.");
                }

                ValidateRoleLatencyCutoff(spec);
                break;
            case DatalinkKind.MadlIfdl:
                if (!spec.SupportsThreeDimensionalFusion || !spec.SupportsPeerMesh || !spec.SharesBearingStrobes ||
                    !spec.Directional || spec.OmniEsmDetectable)
                {
                    throw new ArgumentOutOfRangeException(nameof(spec), "MadlIfdl must be a directional LPI peer mesh with 3D fusion and bearing-strobe sharing (directional LPI links are not omni-ESM-detectable).");
                }

                if (spec.SupportsRelay || spec.SteeringVectorOnly || spec.QuantizedSaOnly)
                {
                    throw new ArgumentOutOfRangeException(nameof(spec), "MadlIfdl does not support relay, steering-vector mode or quantized-SA mode.");
                }

                ValidateRoleLatencyCutoff(spec);
                break;
            default:
                throw new ArgumentOutOfRangeException(nameof(spec), "DatalinkSpec.Kind must be a defined non-None datalink kind.");
        }
    }

    /// <summary>
    /// RF line of sight between two world-ENU positions: 4/3-Earth RF horizon
    /// (8,495,000 m effective radius, heights clamped to &gt;= 0) plus the terrain service's
    /// <see cref="HorizonModel.RfFourThirds"/> raycast, which must not be occluded. EO/IR
    /// optical horizon rules are deliberately not used here.
    /// </summary>
    /// <exception cref="ArgumentNullException"><paramref name="terrain"/> is null.</exception>
    /// <exception cref="ArgumentOutOfRangeException">A position is non-finite.</exception>
    public static bool HasRfLineOfSight(Vec3d fromM, Vec3d toM, ITerrainService terrain)
    {
        ArgumentNullException.ThrowIfNull(terrain);
        DatalinkValidation.ValidateVec3(in fromM, nameof(fromM));
        DatalinkValidation.ValidateVec3(in toM, nameof(toM));

        double fromHeightM = Math.Max(0.0, fromM.Z);
        double toHeightM = Math.Max(0.0, toM.Z);
        double horizonM = OpticalMath.ComputeHorizonM(fromHeightM, toHeightM, HorizonModel.RfFourThirds);
        double dx = toM.X - fromM.X;
        double dy = toM.Y - fromM.Y;
        double horizontalRangeM = Math.Sqrt((dx * dx) + (dy * dy));
        if (!(horizontalRangeM <= horizonM + HorizonToleranceM))
        {
            return false;
        }

        TerrainRayHit hit = terrain.RaycastLos(fromM, toM, HorizonModel.RfFourThirds);
        return !hit.Occluded;
    }

    /// <summary>
    /// Strict body-FRD antenna field-of-regard check. The sender boresight is body +X rotated
    /// into world ENU by <paramref name="senderBodyToWorld"/>; the off-boresight angle is the
    /// angle between that forward axis and the sender-to-receiver line of sight. The receiver is
    /// inside the mainlobe when <c>offBoresightRad &lt;= MainlobeHalfAngleRad + 1e-12</c>.
    /// </summary>
    /// <param name="offBoresightRad">
    /// Off-boresight angle in radians [0, pi]. For omni links (no directional gate) and for
    /// zero sender-receiver separation this is 0.0 and the result is true.
    /// </param>
    /// <remarks>
    /// Spec and all geometry (both positions, sender unit quaternion) are validated even for
    /// omni specs. A zero-length line of sight is treated as on-boresight (true, 0 rad); a
    /// non-finite squared distance from extreme finite coordinates returns false.
    /// </remarks>
    /// <exception cref="ArgumentNullException"><paramref name="spec"/> is null.</exception>
    /// <exception cref="ArgumentOutOfRangeException">
    /// The spec is invalid, a position is non-finite, or the sender quaternion is non-finite or
    /// not unit length (squared norm not within 1e-6 of 1).
    /// </exception>
    public static bool IsWithinDirectionalFor(in DatalinkSpec spec, Vec3d senderPosM, Quatd senderBodyToWorld, Vec3d receiverPosM, out double offBoresightRad)
    {
        ArgumentNullException.ThrowIfNull(spec);
        ValidateSpec(spec);
        DatalinkValidation.ValidateVec3(in senderPosM, nameof(senderPosM));
        DatalinkValidation.ValidateVec3(in receiverPosM, nameof(receiverPosM));
        DatalinkValidation.ValidateUnitQuaternion(in senderBodyToWorld, nameof(senderBodyToWorld));
        offBoresightRad = 0.0;
        if (!spec.Directional)
        {
            return true;
        }

        double dx = receiverPosM.X - senderPosM.X;
        double dy = receiverPosM.Y - senderPosM.Y;
        double dz = receiverPosM.Z - senderPosM.Z;
        double distanceSquared = (dx * dx) + (dy * dy) + (dz * dz);
        if (distanceSquared == 0.0)
        {
            return true;
        }

        if (!(distanceSquared > 0.0) || !double.IsFinite(distanceSquared))
        {
            return false;
        }

        double inverseDistance = 1.0 / Math.Sqrt(distanceSquared);
        double unitX = dx * inverseDistance;
        double unitY = dy * inverseDistance;
        double unitZ = dz * inverseDistance;

        Vec3d forward = FrameRotation.Rotate(senderBodyToWorld, new Vec3d(1.0, 0.0, 0.0));
        double dot = (forward.X * unitX) + (forward.Y * unitY) + (forward.Z * unitZ);
        if (dot > 1.0)
        {
            dot = 1.0;
        }
        else if (dot < -1.0)
        {
            dot = -1.0;
        }

        double angle = Math.Acos(dot);
        if (!double.IsFinite(angle))
        {
            return false;
        }

        offBoresightRad = angle;
        return angle <= spec.MainlobeHalfAngleRad + ForToleranceRad;
    }

    /// <summary>
    /// Full physical datalink connectivity gate for <paramref name="spec"/>: argument/spec
    /// validation, unit-quaternion validation for both endpoints, RF 4/3-Earth horizon plus
    /// terrain LOS for both directions, and -- only for directional (MADL/IFDL) links -- strict
    /// body-FRD mainlobe FOR checks from sender to receiver and receiver to sender. Omni links
    /// ignore the quaternions geometrically but still require them to be finite unit
    /// quaternions.
    /// </summary>
    /// <exception cref="ArgumentNullException"><paramref name="spec"/> or <paramref name="terrain"/> is null.</exception>
    /// <exception cref="ArgumentOutOfRangeException">
    /// The spec is invalid, a position is non-finite, or either body-to-world quaternion is
    /// non-finite or not unit length.
    /// </exception>
    public static bool HasLink(
        in DatalinkSpec spec,
        Vec3d senderPosM,
        Quatd senderBodyToWorld,
        Vec3d receiverPosM,
        Quatd receiverBodyToWorld,
        ITerrainService terrain)
    {
        ArgumentNullException.ThrowIfNull(spec);
        ValidateSpec(spec);
        ArgumentNullException.ThrowIfNull(terrain);
        DatalinkValidation.ValidateVec3(in senderPosM, nameof(senderPosM));
        DatalinkValidation.ValidateVec3(in receiverPosM, nameof(receiverPosM));
        DatalinkValidation.ValidateUnitQuaternion(in senderBodyToWorld, nameof(senderBodyToWorld));
        DatalinkValidation.ValidateUnitQuaternion(in receiverBodyToWorld, nameof(receiverBodyToWorld));

        if (!HasRfLineOfSight(senderPosM, receiverPosM, terrain))
        {
            return false;
        }

        if (!spec.Directional)
        {
            return true;
        }

        if (!IsWithinDirectionalFor(in spec, senderPosM, senderBodyToWorld, receiverPosM, out _))
        {
            return false;
        }

        return IsWithinDirectionalFor(in spec, receiverPosM, receiverBodyToWorld, senderPosM, out _);
    }

    /// <summary>
    /// Directional network exchange admissibility for two validated specs of the same kind.
    /// Voice GCI and Cold War Link-4A are hub-and-spoke only: AWACS/GCI may send to a fighter,
    /// and no fighter-originated or peer-direction exchange is allowed. Link16 and MADL/IFDL are
    /// peer meshes: every defined role pair exchanges in both directions (including AWACS/GCI
    /// peers). Different kinds (or either None) never exchange.
    /// </summary>
    /// <exception cref="ArgumentNullException">Either spec is null.</exception>
    /// <exception cref="ArgumentOutOfRangeException">Either spec fails <see cref="ValidateSpec"/>.</exception>
    public static bool CanExchange(in DatalinkSpec sender, in DatalinkSpec receiver)
    {
        ArgumentNullException.ThrowIfNull(sender);
        ArgumentNullException.ThrowIfNull(receiver);
        ValidateSpec(sender);
        ValidateSpec(receiver);

        if (sender.Kind != receiver.Kind)
        {
            return false;
        }

        switch (sender.Kind)
        {
            case DatalinkKind.VoiceGciWw2:
            case DatalinkKind.ColdWarGciLink4:
                return sender.Role == DatalinkNodeRole.AwacsGci && receiver.Role == DatalinkNodeRole.Fighter;
            case DatalinkKind.Link16:
            case DatalinkKind.MadlIfdl:
                return sender.SupportsPeerMesh && receiver.SupportsPeerMesh;
            default:
                return false;
        }
    }

    /// <summary>
    /// Enemy ESM/RWR detectability of an emitter using <paramref name="spec"/>.
    /// </summary>
    /// <remarks>
    /// Args and spec are always validated (including the emitter unit quaternion). When
    /// <paramref name="terrain"/> is null no horizon/terrain test is applied, which keeps
    /// unit tests deterministic: omni links return true (ESM-detectable at any range) and
    /// directional LPI links return true only when the ESM receiver lies inside the emitter's
    /// strict mainlobe FOR. When <paramref name="terrain"/> is supplied the emitter-to-receiver
    /// RF 4/3-Earth horizon + terrain LOS gate must pass first; omni links then return true and
    /// directional links additionally require the mainlobe FOR check. Off-axis MADL/IFDL is
    /// never detectable.
    /// </remarks>
    /// <exception cref="ArgumentNullException"><paramref name="spec"/> is null.</exception>
    /// <exception cref="ArgumentOutOfRangeException">The spec is invalid, a position is non-finite, or the emitter quaternion is non-finite/not unit length.</exception>
    public static bool IsEsmDetectable(in DatalinkSpec spec, Vec3d emitterPosM, Quatd emitterBodyToWorld, Vec3d esmReceiverPosM, ITerrainService? terrain = null)
    {
        ArgumentNullException.ThrowIfNull(spec);
        ValidateSpec(spec);
        DatalinkValidation.ValidateVec3(in emitterPosM, nameof(emitterPosM));
        DatalinkValidation.ValidateVec3(in esmReceiverPosM, nameof(esmReceiverPosM));
        DatalinkValidation.ValidateUnitQuaternion(in emitterBodyToWorld, nameof(emitterBodyToWorld));

        if (terrain is not null && !HasRfLineOfSight(emitterPosM, esmReceiverPosM, terrain))
        {
            return false;
        }

        if (spec.OmniEsmDetectable)
        {
            return true;
        }

        return IsWithinDirectionalFor(in spec, emitterPosM, emitterBodyToWorld, esmReceiverPosM, out _);
    }

    /// <summary>
    /// Quantizes a datalink track packet to an era grid and inflates its covariance by the
    /// uniform-quantization variance. Positions are rounded to the nearest <paramref name="gridM"/>
    /// (ties to even), velocities to <paramref name="gridM"/> / 10 and accelerations to
    /// <paramref name="gridM"/> / 100. Diagonal covariance entries are inflated by
    /// <c>(grid/12)</c> variance terms: pos <c>grid^2/12</c>, vel <c>(grid/10)^2/12</c>, acc
    /// <c>(grid/100)^2/12</c> for each ENU axis. A zero grid copies the packet unchanged (no
    /// rounding, finite zero inflation added). Every other packet field -- including
    /// <c>QuantizationM</c> metadata, flags, masks and timestamps -- is copied verbatim.
    /// </summary>
    /// <exception cref="ArgumentOutOfRangeException">
    /// <paramref name="gridM"/> is non-finite or negative, a packet kinematic/covariance/
    /// quantization field is non-finite, or <c>packet.TimestampS</c> is non-finite or negative.
    /// </exception>
    /// <exception cref="InvalidOperationException">Quantization arithmetic overflowed to a non-finite value.</exception>
    public static DatalinkTrackPacket Quantize(in DatalinkTrackPacket packet, double gridM)
    {
        DatalinkValidation.ValidatePacketKinematics(in packet, nameof(packet));
        if (!double.IsFinite(packet.TimestampS) || packet.TimestampS < 0.0)
        {
            throw new ArgumentOutOfRangeException(nameof(packet), "Packet timestamp must be finite and nonnegative.");
        }

        if (!double.IsFinite(gridM) || gridM < 0.0)
        {
            throw new ArgumentOutOfRangeException(nameof(gridM), "Quantization grid must be finite and nonnegative.");
        }

        DatalinkTrackPacket result = packet;
        if (gridM == 0.0)
        {
            return result;
        }

        double velocityGridM = gridM * 0.1;
        double accelerationGridM = gridM * 0.01;
        result.PositionM = new Vec3d(
            QuantizeComponent(packet.PositionM.X, gridM),
            QuantizeComponent(packet.PositionM.Y, gridM),
            QuantizeComponent(packet.PositionM.Z, gridM));
        result.VelocityMps = new Vec3d(
            QuantizeComponent(packet.VelocityMps.X, velocityGridM),
            QuantizeComponent(packet.VelocityMps.Y, velocityGridM),
            QuantizeComponent(packet.VelocityMps.Z, velocityGridM));
        result.AccelerationMps2 = new Vec3d(
            QuantizeComponent(packet.AccelerationMps2.X, accelerationGridM),
            QuantizeComponent(packet.AccelerationMps2.Y, accelerationGridM),
            QuantizeComponent(packet.AccelerationMps2.Z, accelerationGridM));

        CovMatrix9 covariance = packet.Covariance;
        double positionVarianceM2 = (gridM * gridM) / 12.0;
        double velocityVarianceM2ps2 = (velocityGridM * velocityGridM) / 12.0;
        double accelerationVarianceM2ps4 = (accelerationGridM * accelerationGridM) / 12.0;
        for (int axis = 0; axis < 3; axis++)
        {
            int positionIndex = axis;
            int velocityIndex = 3 + axis;
            int accelerationIndex = 6 + axis;
            covariance[(positionIndex * 9) + positionIndex] += positionVarianceM2;
            covariance[(velocityIndex * 9) + velocityIndex] += velocityVarianceM2ps2;
            covariance[(accelerationIndex * 9) + accelerationIndex] += accelerationVarianceM2ps4;
        }

        result.Covariance = covariance;
        DatalinkValidation.ValidatePacketResult(in result, "Datalink quantization produced a non-finite state or covariance.");
        return result;
    }

    private static void ValidateRoleLatencyCutoff(DatalinkSpec spec)
    {
        double cutoffS = spec.Role == DatalinkNodeRole.AwacsGci ? OosmPropagator.AwacsStaleCutoffS : OosmPropagator.FighterStaleCutoffS;
        if (spec.MaxLatencyS > cutoffS + 1e-9)
        {
            throw new ArgumentOutOfRangeException(nameof(spec), "MaxLatencyS exceeds the stale cutoff for the datalink role (6 s fighter, 15 s AWACS/GCI).");
        }
    }

    private static double QuantizeComponent(double value, double gridM)
    {
        double quantized = Math.Round(value / gridM, MidpointRounding.ToEven) * gridM;
        // Canonicalize negative zero so quantized packets hash identically to +0.0.
        return quantized == 0.0 ? 0.0 : quantized;
    }
}

/// <summary>
/// Fixed-capacity, zero-allocation datalink packet ring. Incoming packets are kept sorted by
/// <c>(DeliveryTick, SenderId)</c>; ties preserve enqueue order (stable insertion after equal
/// keys). <see cref="PopDue"/> drains the due prefix in that deterministic order.
/// </summary>
/// <remarks>
/// The backing array is allocated once in the constructor; enqueue, pop, clear, copy and hash
/// access through <see cref="Packets"/> never allocate. The ring stores raw packets: callers
/// construct and validate era/capability policy (see <see cref="DatalinkKernel"/> and
/// <see cref="OosmPropagator"/>) before enqueueing.
/// </remarks>
public sealed class DatalinkPacketRing
{
    private readonly DatalinkTrackPacket[] items;
    private int count;

    /// <summary>Creates a ring holding at most <paramref name="capacity"/> packets.</summary>
    /// <exception cref="ArgumentOutOfRangeException"><paramref name="capacity"/> is not positive.</exception>
    public DatalinkPacketRing(int capacity)
    {
        if (capacity <= 0)
        {
            throw new ArgumentOutOfRangeException(nameof(capacity), "Datalink packet ring capacity must be positive.");
        }

        items = new DatalinkTrackPacket[capacity];
        count = 0;
    }

    /// <summary>Maximum number of packets held by the ring.</summary>
    public int Capacity => items.Length;

    /// <summary>Number of packets currently queued.</summary>
    public int Count => count;

    /// <summary>
    /// Live view of the queued packets in deterministic <c>(DeliveryTick, SenderId)</c> order,
    /// stable for equal keys, for world hashing and snapshot serialization.
    /// </summary>
    public ReadOnlySpan<DatalinkTrackPacket> Packets => new(items, 0, count);

    /// <summary>
    /// Deterministic packet ordering: ascending <c>DeliveryTick</c>, then ascending
    /// <c>SenderId</c>. Returns negative, zero or positive like <see cref="IComparable"/>; zero
    /// means equal sort keys (insertion stability keeps the earlier-enqueued packet first).
    /// </summary>
    public static int Compare(in DatalinkTrackPacket a, in DatalinkTrackPacket b)
    {
        int byDeliveryTick = a.DeliveryTick.CompareTo(b.DeliveryTick);
        if (byDeliveryTick != 0)
        {
            return byDeliveryTick;
        }

        return a.SenderId.CompareTo(b.SenderId);
    }

    /// <summary>
    /// Validates and inserts a packet in sorted position, after any packets with equal
    /// <c>(DeliveryTick, SenderId)</c> keys.
    /// </summary>
    /// <returns>False when the ring is full (the packet is not stored); otherwise true.</returns>
    /// <exception cref="ArgumentOutOfRangeException">
    /// Packet position/velocity/acceleration/covariance/quantization metadata is non-finite
    /// (or quantization metadata negative), <c>TimestampS</c> is non-finite or negative, or
    /// <c>DeliveryTick &lt; TimestampTick</c> (a packet cannot arrive before its source tick).
    /// </exception>
    public bool TryEnqueue(in DatalinkTrackPacket packet)
    {
        DatalinkValidation.ValidatePacketKinematics(in packet, nameof(packet));
        if (!double.IsFinite(packet.TimestampS) || packet.TimestampS < 0.0)
        {
            throw new ArgumentOutOfRangeException(nameof(packet), "Packet timestamp must be finite and nonnegative.");
        }

        if (packet.DeliveryTick < packet.TimestampTick)
        {
            throw new ArgumentOutOfRangeException(nameof(packet), "Packet delivery tick cannot precede its timestamp tick.");
        }

        if (count == items.Length)
        {
            return false;
        }

        int insertIndex = count;
        while (insertIndex > 0 && Compare(in items[insertIndex - 1], in packet) > 0)
        {
            insertIndex--;
        }

        for (int index = count; index > insertIndex; index--)
        {
            items[index] = items[index - 1];
        }

        items[insertIndex] = packet;
        count++;
        return true;
    }

    /// <summary>
    /// Removes and copies every packet with <c>DeliveryTick &lt;= currentTick</c>. Because the
    /// ring is sorted these form a prefix; they are written to <paramref name="destination"/> in
    /// sorted order and the remainder is shifted to the front. Nothing is removed when the
    /// destination cannot hold all due packets.
    /// </summary>
    /// <returns>Number of due packets popped.</returns>
    /// <exception cref="ArgumentException">
    /// <paramref name="destination"/> is shorter than the number of due packets. The ring is
    /// left unchanged in that case (no partial pop).
    /// </exception>
    public int PopDue(uint currentTick, Span<DatalinkTrackPacket> destination)
    {
        int due = 0;
        while (due < count && items[due].DeliveryTick <= currentTick)
        {
            due++;
        }

        if (due == 0)
        {
            return 0;
        }

        if (destination.Length < due)
        {
            throw new ArgumentException("Destination span is too small for all due datalink packets.", nameof(destination));
        }

        for (int index = 0; index < due; index++)
        {
            destination[index] = items[index];
        }

        int remaining = count - due;
        for (int index = 0; index < remaining; index++)
        {
            items[index] = items[index + due];
        }

        for (int index = remaining; index < count; index++)
        {
            items[index] = default;
        }

        count = remaining;
        return due;
    }

    /// <summary>Removes all queued packets and clears the backing slots.</summary>
    public void Clear()
    {
        for (int index = 0; index < count; index++)
        {
            items[index] = default;
        }

        count = 0;
    }

    /// <summary>
    /// Copies the queued packets (in sorted order) into <paramref name="destination"/> without
    /// removing them.
    /// </summary>
    /// <returns>The number of packets copied (<see cref="Count"/>).</returns>
    /// <exception cref="ArgumentException"><paramref name="destination"/> is shorter than <see cref="Count"/>.</exception>
    public int CopyTo(Span<DatalinkTrackPacket> destination)
    {
        if (destination.Length < count)
        {
            throw new ArgumentException("Destination span is too small for all queued datalink packets.", nameof(destination));
        }

        for (int index = 0; index < count; index++)
        {
            destination[index] = items[index];
        }

        return count;
    }

    /// <summary>
    /// Resets the ring and replaces its contents with exactly <paramref name="source"/> (used
    /// for world clone / snapshot restore). Packets are copied bit-for-bit in the order given;
    /// the caller is responsible for supplying already validated, sorted packets.
    /// </summary>
    /// <exception cref="ArgumentException"><paramref name="source"/> holds more than <see cref="Capacity"/> packets.</exception>
    public void CopyFrom(ReadOnlySpan<DatalinkTrackPacket> source)
    {
        if (source.Length > items.Length)
        {
            throw new ArgumentException("Source holds more datalink packets than the ring capacity.", nameof(source));
        }

        for (int index = 0; index < items.Length; index++)
        {
            items[index] = index < source.Length ? source[index] : default;
        }

        count = source.Length;
    }
}
