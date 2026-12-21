using System;
using SimCore.Contracts;

namespace SimCore;

/// <summary>
/// Isolated fixed-slot pool of four-state world-ENU bearing-only tracks
/// <c>x = [psi, theta, psi_dot, theta_dot]</c> with symmetric positive-definite 4x4
/// covariance updated via sequential scalar Joseph-form steps.
/// </summary>
/// <remarks>
/// <para>
/// Single-ship passive detections (IRST without LRF, RWR/ESM, MAWS) live exclusively here
/// with <c>HasValidRange == false</c>, <c>RangeM == 0.0</c>, and <c>MeasurementMask</c>
/// excluding <see cref="MeasurementMask.Range"/>. They never initialize a 3D Cartesian
/// <see cref="TrackSlot"/> directly; promotion occurs only through one of the four explicit
/// promotion methods (active radar/LRF range, validated multi-ship triangulation, angularly
/// gated 3D datalink track) or opt-in modern Gen 4 own-ship passive ranging with
/// <c>DeltaSPerpM &gt;= 1500 m</c>.
/// </para>
/// <para>
/// Pure, deterministic, zero heap allocations in hot paths, and completely free of
/// <see cref="EntityHandle"/>, entity-kind, or faction metadata.
/// </para>
/// </remarks>
public sealed class BearingTrackPool
{
    public const int DefaultCapacity = 64;
    public const int MinCapacity = 1;
    public const int MaxCapacity = 256;
    public const double AssociationGateChi2 = 16.0;
    public const double DatalinkAngularGateChi2 = 9.21;
    public const double OwnShipPassiveMinBaselineM = 1500.0;

    private const double ProcessNoiseAnglePsd2D = 1e-5;
    private const double ProcessNoiseAnglePsd1D = 1e-4;
    private const double InitialRateSigma2D = 0.05;
    private const double InitialRateSigma1D = 0.2;
    private const double UnobservedElevationSigmaRad = Math.PI / 3.0;
    private const double UnobservedElevationRateSigma = 0.5;
    private const double PromotedRadialVelSigmaMps = 25.0;
    private const double PromotedAccelSigmaMps2 = 25.0;
    private const double CovarianceDiagFloor = 1e-12;
    private const double HalfPi = Math.PI * 0.5;
    private const double TimeToleranceS = 1e-9;

    private readonly BearingTrack[] tracks;
    private uint nextTrackId = 1u;

    public BearingTrackPool(int capacity = DefaultCapacity)
    {
        if (capacity < MinCapacity || capacity > MaxCapacity)
        {
            throw new ArgumentOutOfRangeException(nameof(capacity), capacity, "Bearing track pool capacity must be in [1, 256].");
        }

        tracks = new BearingTrack[capacity];
    }

    public int Capacity => tracks.Length;

    public int Count => ActiveCount;

    public int ActiveCount
    {
        get
        {
            int active = 0;
            for (int i = 0; i < tracks.Length; i++)
            {
                if (tracks[i].State != TrackLifecycleState.Dropped)
                {
                    active++;
                }
            }

            return active;
        }
    }

    public uint NextTrackId
    {
        get => nextTrackId;
        set
        {
            if (value == 0u)
            {
                throw new ArgumentOutOfRangeException(nameof(value), "NextTrackId must be at least 1.");
            }

            nextTrackId = value;
        }
    }

    public void Clear()
    {
        Array.Clear(tracks, 0, tracks.Length);
        nextTrackId = 1u;
    }

    public ReadOnlySpan<BearingTrack> AsSpan() => tracks;

    public void CopyFrom(ReadOnlySpan<BearingTrack> source)
    {
        if (source.Length != tracks.Length)
        {
            throw new ArgumentException("Source span length must match bearing track pool capacity.", nameof(source));
        }

        source.CopyTo(tracks);
        uint maxId = 0u;
        for (int i = 0; i < tracks.Length; i++)
        {
            if (tracks[i].State != TrackLifecycleState.Dropped && tracks[i].TrackId > maxId)
            {
                maxId = tracks[i].TrackId;
            }
        }

        nextTrackId = maxId < uint.MaxValue ? maxId + 1u : uint.MaxValue;
        if (nextTrackId == 0u)
        {
            nextTrackId = 1u;
        }
    }

    /// <summary>
    /// Updates an existing unpromoted bearing track or allocates a new slot. Range bits in
    /// <paramref name="observation"/> are intentionally ignored by this pool so bearing-only
    /// updates never spawn a 3D track implicitly.
    /// </summary>
    /// <returns>The updated/allocated track index, or <c>-1</c> when the pool is full.</returns>
    /// <exception cref="ArgumentOutOfRangeException">
    /// <paramref name="observation"/> contains non-finite or physically invalid values.
    /// </exception>
    public int Update(in BearingStrobeObservation observation, uint tick)
    {
        _ = tick;
        if (!TriangulationKernel.IsValidStrobe(in observation))
        {
            throw new ArgumentOutOfRangeException(nameof(observation), "Bearing strobe observation must be finite and physically valid.");
        }

        bool obsHasEl = (observation.Mask & MeasurementMask.Elevation) != 0;
        MeasurementMask bearingMask = obsHasEl
            ? MeasurementMask.Azimuth | MeasurementMask.Elevation
            : MeasurementMask.Azimuth;

        int bestIdx = -1;
        double bestD2 = double.PositiveInfinity;
        double bestDt = 0.0;

        for (int i = 0; i < tracks.Length; i++)
        {
            ref readonly BearingTrack trk = ref tracks[i];
            if (trk.State == TrackLifecycleState.Dropped)
            {
                continue;
            }

            double dt = observation.TimestampS - trk.LastUpdateTimeS;
            if (dt < -TimeToleranceS)
            {
                continue;
            }

            if (dt < 0.0)
            {
                dt = 0.0;
            }

            if (!TriangulationKernel.IsSignatureCompatibleCore(
                    trk.Domain,
                    trk.BandMask,
                    trk.FrequencyHz,
                    trk.FrequencySigmaHz,
                    trk.PriS,
                    observation.Domain,
                    observation.BandMask,
                    observation.FrequencyHz,
                    observation.FrequencySigmaHz,
                    observation.PriS))
            {
                continue;
            }

            bool trkHasEl = (trk.MeasurementMask & MeasurementMask.Elevation) != 0;
            bool gateEl = trkHasEl && obsHasEl;
            double psiPred = TriangulationKernel.WrapAngle(trk.PsiRad + (trk.PsiDotRadps * dt));
            double thetaPred = gateEl ? Math.Clamp(trk.ThetaRad + (trk.ThetaDotRadps * dt), -HalfPi, HalfPi) : 0.0;

            CovMatrix4 pPred = trk.Covariance;
            if (dt > 0.0)
            {
                double q = trkHasEl ? ProcessNoiseAnglePsd2D : ProcessNoiseAnglePsd1D;
                PredictCovariance(ref pPred, dt, q);
            }

            double dAz = TriangulationKernel.WrapAngle(observation.AzRad - psiPred);
            double sAz = pPred[0] + (observation.AzSigmaRad * observation.AzSigmaRad);
            if (!(sAz > 0.0) || !double.IsFinite(sAz))
            {
                continue;
            }

            double d2 = (dAz * dAz) / sAz;
            if (gateEl)
            {
                double dEl = observation.ElRad - thetaPred;
                double sEl = pPred[5] + (observation.ElSigmaRad * observation.ElSigmaRad);
                if (!(sEl > 0.0) || !double.IsFinite(sEl))
                {
                    continue;
                }

                d2 += (dEl * dEl) / sEl;
            }

            if (d2 <= AssociationGateChi2 && d2 < bestD2)
            {
                bestD2 = d2;
                bestIdx = i;
                bestDt = dt;
            }
        }

        if (bestIdx >= 0)
        {
            UpdateExistingTrack(ref tracks[bestIdx], in observation, bearingMask, obsHasEl, bestDt);
            return bestIdx;
        }

        int freeIdx = -1;
        for (int i = 0; i < tracks.Length; i++)
        {
            if (tracks[i].State == TrackLifecycleState.Dropped)
            {
                freeIdx = i;
                break;
            }
        }

        if (freeIdx < 0)
        {
            return -1;
        }

        InitializeNewTrack(ref tracks[freeIdx], in observation, bearingMask, obsHasEl);
        return freeIdx;
    }

    /// <summary>
    /// Promotion gate 1 &amp; 2: promotes an active unpromoted bearing track using an own-ship
    /// active radar or non-occluded LRF range measurement.
    /// </summary>
    public bool TryPromoteWithActiveRange(
        int trackIndex,
        double rangeM,
        double rangeSigmaM,
        double timestampS,
        uint timestampTick,
        uint trackId,
        out Track3D track)
    {
        track = default;
        if (!double.IsFinite(rangeM) || !(rangeM > 0.0))
        {
            throw new ArgumentOutOfRangeException(nameof(rangeM), "Active range must be finite and positive.");
        }

        if (!double.IsFinite(rangeSigmaM) || rangeSigmaM < 0.0)
        {
            throw new ArgumentOutOfRangeException(nameof(rangeSigmaM), "Active range sigma must be finite and nonnegative.");
        }

        if (!double.IsFinite(timestampS) || timestampS < 0.0)
        {
            throw new ArgumentOutOfRangeException(nameof(timestampS), "Timestamp must be finite and nonnegative.");
        }

        if (trackIndex < 0 || trackIndex >= tracks.Length)
        {
            return false;
        }

        ref BearingTrack trk = ref tracks[trackIndex];
        if (trk.State == TrackLifecycleState.Dropped || trk.Promoted)
        {
            return false;
        }

        uint resolvedId = trackId != 0u ? trackId : trk.TrackId;
        if (resolvedId == 0u)
        {
            return false;
        }

        BuildPromotedTrackFromRange(in trk, rangeM, rangeSigmaM, timestampS, timestampTick, resolvedId, out track);
        trk.Promoted = true;
        trk.HasValidRange = true;
        trk.RangeM = rangeM;
        trk.RangeSigmaM = rangeSigmaM;
        trk.Confidence = TrackConfidence.Nominal;
        return true;
    }

    /// <summary>
    /// Rebuilds the 3D track view of an already-promoted bearing track for a radar-less
    /// platform that has no <c>TrackSlot</c> storage. The returned state is anchored at
    /// <see cref="BearingTrack.LastUpdateTimeS"/> (the last bearing/range measurement); callers
    /// must not relabel it as current state without propagating it.
    /// </summary>
    public bool TryGetPromotedTrack3D(int trackIndex, uint timestampTick, out Track3D track)
    {
        track = default;
        if (trackIndex < 0 || trackIndex >= tracks.Length)
        {
            return false;
        }

        ref readonly BearingTrack trk = ref tracks[trackIndex];
        if (trk.State == TrackLifecycleState.Dropped || !trk.Promoted || !trk.HasValidRange ||
            trk.TrackId == 0u || !double.IsFinite(trk.RangeM) || !(trk.RangeM > 0.0) ||
            !double.IsFinite(trk.RangeSigmaM) || trk.RangeSigmaM < 0.0 || !double.IsFinite(trk.LastUpdateTimeS))
        {
            return false;
        }

        BuildPromotedTrackFromRange(
            in trk,
            trk.RangeM,
            trk.RangeSigmaM,
            trk.LastUpdateTimeS,
            timestampTick,
            trk.TrackId,
            out track);
        track.Confidence = trk.Confidence;
        return true;
    }

    /// <summary>
    /// Opt-in single-ship passive ranging promotion (modern Gen 4 IRST/ESM only). Permitted
    /// strictly when <see cref="BearingTrack.SupportsOwnShipPassiveRanging"/> is true,
    /// <see cref="BearingTrack.DeltaSPerpM"/> is at least 1500 m, bearing progression is
    /// monotonic, and the baseline/current LOS rays yield a finite positive range.
    /// </summary>
    public bool TryPromoteOwnShipPassive(int trackIndex, uint timestampTick, uint trackId, out Track3D track)
    {
        track = default;
        if (trackIndex < 0 || trackIndex >= tracks.Length)
        {
            return false;
        }

        ref BearingTrack trk = ref tracks[trackIndex];
        if (trk.State == TrackLifecycleState.Dropped || trk.Promoted ||
            !trk.SupportsOwnShipPassiveRanging ||
            trk.DeltaSPerpM < OwnShipPassiveMinBaselineM ||
            !trk.CurvatureMonotonic)
        {
            return false;
        }

        bool hasEl = (trk.MeasurementMask & MeasurementMask.Elevation) != 0;
        Vec3d uBase = UnitLos(trk.BaselinePsiRad, hasEl ? trk.BaselineThetaRad : 0.0);
        Vec3d uCurr = UnitLos(trk.PsiRad, hasEl ? trk.ThetaRad : 0.0);
        if (!TrySolveTwoRayRange(
                in trk.BaselineObserverPosM,
                in uBase,
                in trk.ObserverPosM,
                in uCurr,
                out double rBase,
                out double rCurr,
                out double sinCross,
                out Vec3d midpoint))
        {
            return false;
        }

        if (!(rBase > 0.0) || !(rCurr > 0.0) || !TriangulationKernel.IsFiniteVector(in midpoint))
        {
            return false;
        }

        double relX = midpoint.X - trk.ObserverPosM.X;
        double relY = midpoint.Y - trk.ObserverPosM.Y;
        double relZ = midpoint.Z - trk.ObserverPosM.Z;
        double rangeM = Math.Sqrt((relX * relX) + (relY * relY) + (relZ * relZ));
        if (!(rangeM > 0.0) || !double.IsFinite(rangeM))
        {
            return false;
        }

        double sigmaAngle = Math.Sqrt(Math.Max(CovarianceDiagFloor, trk.Covariance[0]));
        double rawRangeSigma = Math.Sqrt((rBase * sigmaAngle * rBase * sigmaAngle) + (rCurr * sigmaAngle * rCurr * sigmaAngle)) /
                               Math.Max(0.05, sinCross);
        double rangeSigmaM = double.IsFinite(rawRangeSigma) && rawRangeSigma > 0.0 ? rawRangeSigma : rangeM * 0.25;

        uint resolvedId = trackId != 0u ? trackId : trk.TrackId;
        if (resolvedId == 0u)
        {
            return false;
        }

        BuildPromotedTrackFromRange(in trk, rangeM, rangeSigmaM, trk.LastUpdateTimeS, timestampTick, resolvedId, out track);
        trk.Promoted = true;
        trk.HasValidRange = true;
        trk.RangeM = rangeM;
        trk.RangeSigmaM = rangeSigmaM;
        trk.Confidence = TrackConfidence.Nominal;
        return true;
    }

    /// <summary>
    /// Promotion gate 4: promotes an active unpromoted bearing track when an incoming
    /// nominal 3D tactical datalink track (Link-16 or MADL/IFDL) falls within the angular
    /// Mahalanobis gate <c>d_ang^2 &lt;= 9.21</c>.
    /// </summary>
    public bool TryPromoteFromDatalink(int trackIndex, in DatalinkTrackPacket packet, uint trackId, out Track3D track)
    {
        track = default;
        DatalinkValidation.ValidatePacketKinematics(in packet, nameof(packet));
        if (!double.IsFinite(packet.TimestampS) || packet.TimestampS < 0.0)
        {
            throw new ArgumentOutOfRangeException(nameof(packet), "Packet timestamp must be finite and nonnegative.");
        }

        if (!Enum.IsDefined(packet.Kind) || !Enum.IsDefined(packet.SenderRole) || !Enum.IsDefined(packet.Confidence))
        {
            throw new ArgumentOutOfRangeException(nameof(packet), "Packet enum metadata must be defined.");
        }

        if (trackIndex < 0 || trackIndex >= tracks.Length)
        {
            return false;
        }

        ref BearingTrack trk = ref tracks[trackIndex];
        if (trk.State == TrackLifecycleState.Dropped || trk.Promoted)
        {
            return false;
        }

        if (packet.Kind is not (DatalinkKind.Link16 or DatalinkKind.MadlIfdl) ||
            packet.Confidence != TrackConfidence.Nominal ||
            !packet.HasValidRange)
        {
            return false;
        }

        double dt = packet.TimestampS - trk.LastUpdateTimeS;
        if (dt < -TimeToleranceS)
        {
            return false;
        }

        if (dt < 0.0)
        {
            dt = 0.0;
        }

        if (!IsSymPosBlockSpd(in packet.Covariance))
        {
            return false;
        }

        Vec3d obsPos = new(
            trk.ObserverPosM.X + (trk.ObserverVelMps.X * dt),
            trk.ObserverPosM.Y + (trk.ObserverVelMps.Y * dt),
            trk.ObserverPosM.Z + (trk.ObserverVelMps.Z * dt));
        Vec3d rel = new(
            packet.PositionM.X - obsPos.X,
            packet.PositionM.Y - obsPos.Y,
            packet.PositionM.Z - obsPos.Z);
        double rangeSq = (rel.X * rel.X) + (rel.Y * rel.Y) + (rel.Z * rel.Z);
        if (!(rangeSq > 1e-6) || !double.IsFinite(rangeSq))
        {
            return false;
        }

        double range = Math.Sqrt(rangeSq);
        double horizSq = (rel.X * rel.X) + (rel.Y * rel.Y);
        double horiz = Math.Sqrt(horizSq);
        double azDl = Math.Atan2(rel.Y, rel.X);
        double elDl = Math.Atan2(rel.Z, horiz);

        bool hasEl = (trk.MeasurementMask & MeasurementMask.Elevation) != 0;
        double psiPred = TriangulationKernel.WrapAngle(trk.PsiRad + (trk.PsiDotRadps * dt));
        double thetaPred = hasEl ? Math.Clamp(trk.ThetaRad + (trk.ThetaDotRadps * dt), -HalfPi, HalfPi) : 0.0;

        double cosEl = Math.Cos(elDl);
        double sinEl = Math.Sin(elDl);
        double cosAz = Math.Cos(azDl);
        double sinAz = Math.Sin(azDl);

        double rho = Math.Max(1e-3, range * Math.Abs(cosEl));
        Vec3d hPsi = new(-sinAz / rho, cosAz / rho, 0.0);
        double sAz = ProjectPosCov(in packet.Covariance, hPsi) + Math.Max(0.0, trk.Covariance[0]);
        if (!(sAz > 0.0) || !double.IsFinite(sAz))
        {
            return false;
        }

        double dAz = TriangulationKernel.WrapAngle(azDl - psiPred);
        double dAng2 = (dAz * dAz) / sAz;

        if (hasEl)
        {
            Vec3d hTheta = new((-sinEl * cosAz) / range, (-sinEl * sinAz) / range, cosEl / range);
            double sEl = ProjectPosCov(in packet.Covariance, hTheta) + Math.Max(0.0, trk.Covariance[5]);
            if (!(sEl > 0.0) || !double.IsFinite(sEl))
            {
                return false;
            }

            double dEl = elDl - thetaPred;
            dAng2 += (dEl * dEl) / sEl;
        }

        if (!double.IsFinite(dAng2) || dAng2 > DatalinkAngularGateChi2)
        {
            return false;
        }

        uint resolvedId = trackId != 0u ? trackId : trk.TrackId;
        if (resolvedId == 0u)
        {
            return false;
        }

        Vec3d u = new(rel.X / range, rel.Y / range, rel.Z / range);
        double rangeVar = Math.Max(0.0, ProjectPosCov(in packet.Covariance, u));
        double rangeSigma = Math.Sqrt(rangeVar);

        track = new Track3D
        {
            TrackId = resolvedId,
            Valid = true,
            State = TrackLifecycleState.Firm,
            Confidence = TrackConfidence.Nominal,
            SourceDomain = SensorDomain.Datalink,
            MeasurementMask = MeasurementMask.Range | MeasurementMask.Azimuth | MeasurementMask.Elevation,
            HasValidRange = true,
            HasAcceleration = packet.HasAcceleration,
            PositionM = packet.PositionM,
            VelocityMps = packet.VelocityMps,
            AccelerationMps2 = packet.AccelerationMps2,
            Covariance = packet.Covariance,
            ContributorMask = packet.ContributorMask,
            LastFusedTick = Math.Max(packet.LastFusedTick, packet.TimestampTick),
            TimestampTick = packet.TimestampTick,
            TimestampS = packet.TimestampS,
        };

        trk.Promoted = true;
        trk.HasValidRange = true;
        trk.RangeM = range;
        trk.RangeSigmaM = rangeSigma;
        trk.Confidence = TrackConfidence.Nominal;
        return true;
    }

    /// <summary>
    /// Promotion gate 3: promotes an active unpromoted bearing track from a validated
    /// multi-ship triangulation candidate. Ambiguous two-ship candidates keep
    /// <see cref="TrackConfidence.TentativeGhostAmbiguous"/> so fire control can block launch
    /// while active radar verification cueing remains allowed.
    /// </summary>
    public bool TryPromoteFromTriangulation(int trackIndex, in TriangulationCandidate candidate, uint trackId, out Track3D track)
    {
        track = default;
        if (trackIndex < 0 || trackIndex >= tracks.Length)
        {
            return false;
        }

        ref BearingTrack trk = ref tracks[trackIndex];
        if (trk.State == TrackLifecycleState.Dropped || trk.Promoted)
        {
            return false;
        }

        uint resolvedId = trackId != 0u ? trackId : trk.TrackId;
        if (resolvedId == 0u)
        {
            return false;
        }

        if (!TriangulationKernel.TryPromoteCandidate(in candidate, resolvedId, out track))
        {
            return false;
        }

        double relX = candidate.PositionM.X - trk.ObserverPosM.X;
        double relY = candidate.PositionM.Y - trk.ObserverPosM.Y;
        double relZ = candidate.PositionM.Z - trk.ObserverPosM.Z;
        double rangeSq = (relX * relX) + (relY * relY) + (relZ * relZ);
        double range = rangeSq > 1e-12 ? Math.Sqrt(rangeSq) : candidate.RangeAM;
        Vec3d u = rangeSq > 1e-12
            ? new Vec3d(relX / range, relY / range, relZ / range)
            : new Vec3d(1.0, 0.0, 0.0);
        double rangeSigma = Math.Sqrt(Math.Max(0.0, ProjectPosCov(in candidate.Covariance, u)));

        trk.Promoted = true;
        trk.HasValidRange = true;
        trk.RangeM = range;
        trk.RangeSigmaM = rangeSigma;
        trk.Confidence = candidate.Confidence;
        return true;
    }

    private void InitializeNewTrack(
        ref BearingTrack trk,
        in BearingStrobeObservation obs,
        MeasurementMask bearingMask,
        bool hasEl)
    {
        uint id = nextTrackId++;
        if (nextTrackId == 0u)
        {
            nextTrackId = 1u;
        }

        double psi = TriangulationKernel.WrapAngle(obs.AzRad);
        double theta = hasEl ? Math.Clamp(obs.ElRad, -HalfPi, HalfPi) : 0.0;
        double psiDot = obs.HasAngularRate ? obs.AzRateRadps : 0.0;
        double thetaDot = (obs.HasAngularRate && hasEl) ? obs.ElRateRadps : 0.0;

        CovMatrix4 cov = default;
        double azVar = Math.Max(CovarianceDiagFloor, obs.AzSigmaRad * obs.AzSigmaRad);
        double elVar = hasEl
            ? Math.Max(CovarianceDiagFloor, obs.ElSigmaRad * obs.ElSigmaRad)
            : UnobservedElevationSigmaRad * UnobservedElevationSigmaRad;
        double rateAzVar = hasEl ? InitialRateSigma2D * InitialRateSigma2D : InitialRateSigma1D * InitialRateSigma1D;
        double rateElVar = hasEl ? InitialRateSigma2D * InitialRateSigma2D : UnobservedElevationRateSigma * UnobservedElevationRateSigma;
        cov[0] = azVar;
        cov[5] = elVar;
        cov[10] = rateAzVar;
        cov[15] = rateElVar;

        trk = new BearingTrack
        {
            TrackId = id,
            ShipId = obs.ShipId,
            State = TrackLifecycleState.Firm,
            Domain = obs.Domain,
            BandMask = obs.BandMask,
            MeasurementMask = bearingMask,
            Confidence = TrackConfidence.Nominal,
            HasValidRange = false,
            Promoted = false,
            SupportsOwnShipPassiveRanging = obs.SupportsOwnShipPassiveRanging,
            PsiRad = psi,
            ThetaRad = theta,
            PsiDotRadps = psiDot,
            ThetaDotRadps = thetaDot,
            Covariance = cov,
            LastUpdateTimeS = obs.TimestampS,
            CreatedTimeS = obs.TimestampS,
            UpdateCount = 1u,
            RangeM = 0.0,
            RangeSigmaM = 0.0,
            FrequencyHz = obs.FrequencyHz,
            FrequencySigmaHz = obs.FrequencySigmaHz,
            PriS = obs.PriS,
            ObserverPosM = obs.ShipPosM,
            ObserverVelMps = obs.ShipVelMps,
            BaselineObserverPosM = obs.ShipPosM,
            BaselinePsiRad = psi,
            BaselineThetaRad = theta,
            DeltaSPerpM = 0.0,
            PreviousAzStepRad = 0.0,
            CurvatureSign = 0,
            CurvatureMonotonic = false,
        };
    }

    private static void UpdateExistingTrack(
        ref BearingTrack trk,
        in BearingStrobeObservation obs,
        MeasurementMask obsBearingMask,
        bool obsHasEl,
        double dt)
    {
        double oldPsi = trk.PsiRad;
        double oldTheta = (trk.MeasurementMask & MeasurementMask.Elevation) != 0 ? trk.ThetaRad : 0.0;
        Vec3d oldObserverPos = trk.ObserverPosM;

        if (dt > 0.0)
        {
            trk.PsiRad = TriangulationKernel.WrapAngle(trk.PsiRad + (trk.PsiDotRadps * dt));
            if ((trk.MeasurementMask & MeasurementMask.Elevation) != 0)
            {
                trk.ThetaRad = Math.Clamp(trk.ThetaRad + (trk.ThetaDotRadps * dt), -HalfPi, HalfPi);
            }

            double q = (trk.MeasurementMask & MeasurementMask.Elevation) != 0
                ? ProcessNoiseAnglePsd2D
                : ProcessNoiseAnglePsd1D;
            PredictCovariance(ref trk.Covariance, dt, q);
        }

        // Sequential scalar Joseph-form update for azimuth.
        double innovAz = TriangulationKernel.WrapAngle(obs.AzRad - trk.PsiRad);
        ScalarJosephUpdate4(ref trk, rowIndex: 0, innovAz, obs.AzSigmaRad * obs.AzSigmaRad);
        trk.PsiRad = TriangulationKernel.WrapAngle(trk.PsiRad);

        // Sequential scalar Joseph-form update for elevation when measured.
        if (obsHasEl)
        {
            double clampedEl = Math.Clamp(obs.ElRad, -HalfPi, HalfPi);
            if ((trk.MeasurementMask & MeasurementMask.Elevation) == 0)
            {
                // First elevation observation on a previously 1D track: initialize cleanly.
                trk.ThetaRad = clampedEl;
                trk.ThetaDotRadps = obs.HasAngularRate ? obs.ElRateRadps : 0.0;
                trk.Covariance[1] = 0.0;
                trk.Covariance[4] = 0.0;
                trk.Covariance[5] = Math.Max(CovarianceDiagFloor, obs.ElSigmaRad * obs.ElSigmaRad);
                trk.Covariance[6] = 0.0;
                trk.Covariance[9] = 0.0;
                trk.Covariance[13] = 0.0;
                trk.Covariance[7] = 0.0;
                trk.Covariance[11] = 0.0;
                trk.Covariance[14] = 0.0;
                trk.Covariance[15] = InitialRateSigma2D * InitialRateSigma2D;
                Symmetrize4(ref trk.Covariance);
            }
            else
            {
                double innovEl = clampedEl - trk.ThetaRad;
                ScalarJosephUpdate4(ref trk, rowIndex: 1, innovEl, obs.ElSigmaRad * obs.ElSigmaRad);
                trk.ThetaRad = Math.Clamp(trk.ThetaRad, -HalfPi, HalfPi);
            }
        }
        else if ((trk.MeasurementMask & MeasurementMask.Elevation) == 0)
        {
            trk.ThetaRad = 0.0;
        }

        // Own-ship cross-range baseline accumulation perpendicular to the previous LOS.
        Vec3d dPos = new(
            obs.ShipPosM.X - oldObserverPos.X,
            obs.ShipPosM.Y - oldObserverPos.Y,
            obs.ShipPosM.Z - oldObserverPos.Z);
        Vec3d uOld = UnitLos(oldPsi, oldTheta);
        double along = (dPos.X * uOld.X) + (dPos.Y * uOld.Y) + (dPos.Z * uOld.Z);
        double px = dPos.X - (uOld.X * along);
        double py = dPos.Y - (uOld.Y * along);
        double pz = dPos.Z - (uOld.Z * along);
        double perpDist = Math.Sqrt((px * px) + (py * py) + (pz * pz));
        if (double.IsFinite(perpDist) && perpDist > 0.0)
        {
            trk.DeltaSPerpM += perpDist;
        }

        double azStep = TriangulationKernel.WrapAngle(trk.PsiRad - oldPsi);
        if (Math.Abs(azStep) > 1e-9)
        {
            int sign = azStep > 0.0 ? 1 : -1;
            if (trk.CurvatureSign == 0)
            {
                trk.CurvatureSign = sign;
                trk.CurvatureMonotonic = false;
            }
            else if (trk.CurvatureSign == sign)
            {
                trk.CurvatureMonotonic = true;
            }
            else
            {
                trk.CurvatureSign = sign;
                trk.CurvatureMonotonic = false;
            }

            trk.PreviousAzStepRad = azStep;
        }

        trk.ShipId = obs.ShipId;
        trk.MeasurementMask = (trk.MeasurementMask | obsBearingMask) & (MeasurementMask.Azimuth | MeasurementMask.Elevation);
        trk.BandMask |= obs.BandMask;
        if (obs.FrequencyHz > 0.0)
        {
            trk.FrequencyHz = obs.FrequencyHz;
            trk.FrequencySigmaHz = obs.FrequencySigmaHz;
        }

        if (obs.PriS > 0.0)
        {
            trk.PriS = obs.PriS;
        }

        trk.SupportsOwnShipPassiveRanging = obs.SupportsOwnShipPassiveRanging;
        trk.ObserverPosM = obs.ShipPosM;
        trk.ObserverVelMps = obs.ShipVelMps;
        trk.LastUpdateTimeS = obs.TimestampS;
        trk.UpdateCount++;
        trk.State = TrackLifecycleState.Firm;
        // Preserve promotion/range state on already-promoted tracks so repeated passive
        // updates associate into the existing slot instead of exhausting the fixed pool.
        if (!trk.Promoted)
        {
            trk.HasValidRange = false;
            trk.RangeM = 0.0;
            trk.RangeSigmaM = 0.0;
        }
    }

    private static void PredictCovariance(ref CovMatrix4 p, double dt, double qPsd)
    {
        // F = [[1,0,dt,0],[0,1,0,dt],[0,0,1,0],[0,0,0,1]]
        Span<double> f = stackalloc double[16];
        f[0] = 1.0; f[2] = dt;
        f[5] = 1.0; f[7] = dt;
        f[10] = 1.0;
        f[15] = 1.0;

        Span<double> fp = stackalloc double[16];
        for (int r = 0; r < 4; r++)
        {
            for (int c = 0; c < 4; c++)
            {
                double sum = 0.0;
                for (int k = 0; k < 4; k++)
                {
                    sum += f[(r * 4) + k] * p[(k * 4) + c];
                }

                fp[(r * 4) + c] = sum;
            }
        }

        for (int r = 0; r < 4; r++)
        {
            for (int c = r; c < 4; c++)
            {
                double sum = 0.0;
                for (int k = 0; k < 4; k++)
                {
                    sum += fp[(r * 4) + k] * f[(c * 4) + k];
                }

                p[(r * 4) + c] = sum;
                p[(c * 4) + r] = sum;
            }
        }

        double dt2 = dt * dt;
        double dt3 = dt2 * dt;
        double qAA = qPsd * (dt3 / 3.0);
        double qAR = qPsd * (dt2 * 0.5);
        double qRR = qPsd * dt;

        // Azimuth [0, 2]
        p[0] += qAA;
        p[2] += qAR;
        p[8] += qAR;
        p[10] += qRR;

        // Elevation [1, 3]
        p[5] += qAA;
        p[7] += qAR;
        p[13] += qAR;
        p[15] += qRR;

        Symmetrize4(ref p);
    }

    private static void ScalarJosephUpdate4(ref BearingTrack trk, int rowIndex, double innovation, double rVar)
    {
        Span<double> pH = stackalloc double[4];
        for (int i = 0; i < 4; i++)
        {
            pH[i] = trk.Covariance[(i * 4) + rowIndex];
        }

        double sInnov = pH[rowIndex] + rVar;
        if (!(sInnov > 0.0) || !double.IsFinite(sInnov))
        {
            return;
        }

        Span<double> k = stackalloc double[4];
        for (int i = 0; i < 4; i++)
        {
            k[i] = pH[i] / sInnov;
        }

        trk.PsiRad += k[0] * innovation;
        trk.ThetaRad += k[1] * innovation;
        trk.PsiDotRadps += k[2] * innovation;
        trk.ThetaDotRadps += k[3] * innovation;

        // Explicit Joseph form: P+ = (I - K H) P (I - K H)^T + K R K^T.
        Span<double> a = stackalloc double[16];
        for (int r = 0; r < 4; r++)
        {
            for (int c = 0; c < 4; c++)
            {
                a[(r * 4) + c] = (r == c ? 1.0 : 0.0) - (c == rowIndex ? k[r] : 0.0);
            }
        }

        Span<double> ap = stackalloc double[16];
        for (int r = 0; r < 4; r++)
        {
            for (int c = 0; c < 4; c++)
            {
                double sum = 0.0;
                for (int m = 0; m < 4; m++)
                {
                    sum += a[(r * 4) + m] * trk.Covariance[(m * 4) + c];
                }

                ap[(r * 4) + c] = sum;
            }
        }

        for (int r = 0; r < 4; r++)
        {
            for (int c = r; c < 4; c++)
            {
                double sum = k[r] * rVar * k[c];
                for (int m = 0; m < 4; m++)
                {
                    sum += ap[(r * 4) + m] * a[(c * 4) + m];
                }

                trk.Covariance[(r * 4) + c] = sum;
                trk.Covariance[(c * 4) + r] = sum;
            }
        }

        Symmetrize4(ref trk.Covariance);
    }

    private static void Symmetrize4(ref CovMatrix4 p)
    {
        for (int r = 0; r < 4; r++)
        {
            if (p[(r * 4) + r] < CovarianceDiagFloor)
            {
                p[(r * 4) + r] = CovarianceDiagFloor;
            }

            for (int c = r + 1; c < 4; c++)
            {
                double avg = 0.5 * (p[(r * 4) + c] + p[(c * 4) + r]);
                p[(r * 4) + c] = avg;
                p[(c * 4) + r] = avg;
            }
        }
    }

    private static void BuildPromotedTrackFromRange(
        in BearingTrack trk,
        double rangeM,
        double rangeSigmaM,
        double timestampS,
        uint timestampTick,
        uint trackId,
        out Track3D track)
    {
        bool hasEl = (trk.MeasurementMask & MeasurementMask.Elevation) != 0;
        double psi = trk.PsiRad;
        double theta = hasEl ? trk.ThetaRad : 0.0;
        double psiDot = trk.PsiDotRadps;
        double thetaDot = hasEl ? trk.ThetaDotRadps : 0.0;

        double cosEl = Math.Cos(theta);
        double sinEl = Math.Sin(theta);
        double cosAz = Math.Cos(psi);
        double sinAz = Math.Sin(psi);

        // World ENU unit vectors.
        Vec3d u = new(cosEl * cosAz, cosEl * sinAz, sinEl);
        Vec3d uPsi = new(-cosEl * sinAz, cosEl * cosAz, 0.0);
        Vec3d uTheta = new(-sinEl * cosAz, -sinEl * sinAz, cosEl);
        Vec3d uPsiPsi = new(-cosEl * cosAz, -cosEl * sinAz, 0.0);
        Vec3d uPsiTheta = new(sinEl * sinAz, -sinEl * cosAz, 0.0);
        Vec3d uThetaTheta = new(-cosEl * cosAz, -cosEl * sinAz, -sinEl);

        Vec3d pRel = new(rangeM * u.X, rangeM * u.Y, rangeM * u.Z);
        Vec3d vRel = new(
            rangeM * ((uPsi.X * psiDot) + (uTheta.X * thetaDot)),
            rangeM * ((uPsi.Y * psiDot) + (uTheta.Y * thetaDot)),
            rangeM * ((uPsi.Z * psiDot) + (uTheta.Z * thetaDot)));

        // 6x4 Jacobian J = d[p, v] / d[psi, theta, psiDot, thetaDot].
        Span<double> j = stackalloc double[24];
        SetJacobianColumn(j, 0, uPsi, Scale(Add(Scale(uPsiPsi, psiDot), Scale(uPsiTheta, thetaDot)), 1.0), rangeM);
        SetJacobianColumn(j, 1, uTheta, Scale(Add(Scale(uPsiTheta, psiDot), Scale(uThetaTheta, thetaDot)), 1.0), rangeM);
        SetJacobianColumn(j, 2, default, uPsi, rangeM);
        SetJacobianColumn(j, 3, default, uTheta, rangeM);

        Span<double> jp = stackalloc double[24];
        for (int r = 0; r < 6; r++)
        {
            for (int c = 0; c < 4; c++)
            {
                double sum = 0.0;
                for (int k = 0; k < 4; k++)
                {
                    sum += j[(r * 4) + k] * trk.Covariance[(k * 4) + c];
                }

                jp[(r * 4) + c] = sum;
            }
        }

        CovMatrix9 cov = default;
        for (int r = 0; r < 6; r++)
        {
            for (int c = r; c < 6; c++)
            {
                double sum = 0.0;
                for (int k = 0; k < 4; k++)
                {
                    sum += jp[(r * 4) + k] * j[(c * 4) + k];
                }

                cov[(r * 9) + c] = sum;
                cov[(c * 9) + r] = sum;
            }
        }

        // Add radial range and radial velocity uncertainty along LOS u.
        double rVar = Math.Max(1e-6, rangeSigmaM * rangeSigmaM);
        double vrVar = PromotedRadialVelSigmaMps * PromotedRadialVelSigmaMps;
        double aVar = PromotedAccelSigmaMps2 * PromotedAccelSigmaMps2;
        Span<double> uArr = stackalloc double[3];
        uArr[0] = u.X;
        uArr[1] = u.Y;
        uArr[2] = u.Z;
        for (int r = 0; r < 3; r++)
        {
            for (int c = 0; c < 3; c++)
            {
                double uu = uArr[r] * uArr[c];
                cov[(r * 9) + c] += rVar * uu;
                cov[((3 + r) * 9) + (3 + c)] += vrVar * uu;
            }
        }

        cov[(6 * 9) + 6] = aVar;
        cov[(7 * 9) + 7] = aVar;
        cov[(8 * 9) + 8] = aVar;

        // Tiny diagonal jitter guarantees strict SPD even for degenerate angular states.
        for (int d = 0; d < 9; d++)
        {
            cov[(d * 9) + d] += 1e-6;
        }

        track = new Track3D
        {
            TrackId = trackId,
            Valid = true,
            State = TrackLifecycleState.Firm,
            Confidence = TrackConfidence.Nominal,
            SourceDomain = trk.Domain,
            MeasurementMask = hasEl
                ? MeasurementMask.Range | MeasurementMask.Azimuth | MeasurementMask.Elevation
                : MeasurementMask.Range | MeasurementMask.Azimuth,
            HasValidRange = true,
            HasAcceleration = true,
            PositionM = new Vec3d(trk.ObserverPosM.X + pRel.X, trk.ObserverPosM.Y + pRel.Y, trk.ObserverPosM.Z + pRel.Z),
            VelocityMps = new Vec3d(trk.ObserverVelMps.X + vRel.X, trk.ObserverVelMps.Y + vRel.Y, trk.ObserverVelMps.Z + vRel.Z),
            AccelerationMps2 = default,
            Covariance = cov,
            ContributorMask = 0UL,
            LastFusedTick = 0u,
            TimestampTick = timestampTick,
            TimestampS = timestampS,
        };
    }

    private static bool TrySolveTwoRayRange(
        in Vec3d pA,
        in Vec3d uA,
        in Vec3d pB,
        in Vec3d uB,
        out double rA,
        out double rB,
        out double sinCross,
        out Vec3d midpoint)
    {
        rA = 0.0;
        rB = 0.0;
        sinCross = 0.0;
        midpoint = default;

        double dx = pB.X - pA.X;
        double dy = pB.Y - pA.Y;
        double dz = pB.Z - pA.Z;
        double c = (uA.X * uB.X) + (uA.Y * uB.Y) + (uA.Z * uB.Z);
        double s2 = 1.0 - (c * c);
        if (!(s2 > 1e-12) || !double.IsFinite(s2))
        {
            return false;
        }

        double duA = (dx * uA.X) + (dy * uA.Y) + (dz * uA.Z);
        double duB = (dx * uB.X) + (dy * uB.Y) + (dz * uB.Z);
        rA = (duA - (c * duB)) / s2;
        rB = ((c * duA) - duB) / s2;
        if (!double.IsFinite(rA) || !double.IsFinite(rB) || !(rA > 0.0) || !(rB > 0.0))
        {
            return false;
        }

        sinCross = Math.Sqrt(s2);
        midpoint = new Vec3d(
            0.5 * ((pA.X + (rA * uA.X)) + (pB.X + (rB * uB.X))),
            0.5 * ((pA.Y + (rA * uA.Y)) + (pB.Y + (rB * uB.Y))),
            0.5 * ((pA.Z + (rA * uA.Z)) + (pB.Z + (rB * uB.Z))));
        return true;
    }

    private static bool IsSymPosBlockSpd(in CovMatrix9 p)
    {
        for (int r = 0; r < 3; r++)
        {
            for (int c = r + 1; c < 3; c++)
            {
                if (Math.Abs(p[(r * 9) + c] - p[(c * 9) + r]) > 1e-6 * (1.0 + Math.Abs(p[(r * 9) + c])))
                {
                    return false;
                }
            }
        }

        Span<double> l = stackalloc double[9];
        for (int i = 0; i < 3; i++)
        {
            for (int j = 0; j <= i; j++)
            {
                double sum = p[(i * 9) + j];
                for (int k = 0; k < j; k++)
                {
                    sum -= l[(i * 3) + k] * l[(j * 3) + k];
                }

                if (i == j)
                {
                    if (!(sum > 0.0) || !double.IsFinite(sum))
                    {
                        return false;
                    }

                    l[(i * 3) + i] = Math.Sqrt(sum);
                }
                else
                {
                    l[(i * 3) + j] = sum / l[(j * 3) + j];
                }
            }
        }

        return true;
    }

    private static double ProjectPosCov(in CovMatrix9 p, Vec3d v)
    {
        double sum = 0.0;
        for (int r = 0; r < 3; r++)
        {
            double vr = r == 0 ? v.X : (r == 1 ? v.Y : v.Z);
            for (int c = 0; c < 3; c++)
            {
                double vc = c == 0 ? v.X : (c == 1 ? v.Y : v.Z);
                sum += vr * p[(r * 9) + c] * vc;
            }
        }

        return sum;
    }

    private static void SetJacobianColumn(Span<double> j, int col, Vec3d dp, Vec3d dv, double rangeM)
    {
        j[(0 * 4) + col] = rangeM * dp.X;
        j[(1 * 4) + col] = rangeM * dp.Y;
        j[(2 * 4) + col] = rangeM * dp.Z;
        j[(3 * 4) + col] = rangeM * dv.X;
        j[(4 * 4) + col] = rangeM * dv.Y;
        j[(5 * 4) + col] = rangeM * dv.Z;
    }

    private static Vec3d UnitLos(double psiRad, double thetaRad)
    {
        double cosEl = Math.Cos(thetaRad);
        return new Vec3d(cosEl * Math.Cos(psiRad), cosEl * Math.Sin(psiRad), Math.Sin(thetaRad));
    }

    private static Vec3d Add(Vec3d a, Vec3d b) => new(a.X + b.X, a.Y + b.Y, a.Z + b.Z);

    private static Vec3d Scale(Vec3d v, double s) => new(v.X * s, v.Y * s, v.Z * s);
}
