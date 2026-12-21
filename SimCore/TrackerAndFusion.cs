using System;
using System.Numerics;
using SimCore.Contracts;

namespace SimCore;

/// <summary>
/// Stage 4: Pure, deterministic, zero-allocation multi-target tracker and fusion kernel
/// (M-of-N initiation, Mahalanobis gating + GNN, 2-model CV/CA IMM filter with Joseph-form PD updates,
/// angle-only / VS handling, coast-to-drop, and continuous kinematic extrapolation).
/// </summary>
public static class TrackerAndFusion
{
    /// <summary>
    /// Maximum number of track slots accepted in one <c>tracks</c> span. This caps track
    /// storage only; accepted outcome counts are bounded by the caller's buffer.
    /// </summary>
    public const int MaxTracks = 256;
    private const int AssignedOutcomeTableSize = 512;
    private const int AssignedOutcomeTableMask = AssignedOutcomeTableSize - 1;
    private const int ExactComponentMaxTracks = 32;
    private const int ExactComponentMaxDetections = 32;
    private const int TrackVisitedWordCount = MaxTracks / 64;
    private const double NonImmCovarianceFloor = 1e-6;

    /// <summary>
    /// Advances all tracks in <paramref name="tracks"/> to <paramref name="currentTimeS"/>,
    /// performs Mahalanobis gating and deterministic GNN association against accepted <paramref name="outcomes"/>,
    /// updates 2-model CV/CA IMM filters, and manages M-of-N initiation and coast-to-drop lifecycle.
    /// <paramref name="tracks"/> is capped at <see cref="MaxTracks"/>; <paramref name="outcomes"/> has
    /// no kernel cap (the caller bounds it) and kernel scratch stays bounded by the track count,
    /// independent of the outcome count.
    /// </summary>
    public static void Step(
        Span<TrackSlot> tracks,
        ReadOnlySpan<CcmOutcome> outcomes,
        double currentTimeS,
        Vec3d sensorPosM,
        Vec3d sensorVelMps,
        double sensorCenterFreqHz,
        in TrackerConfig config,
        ref uint nextTrackId)
    {
        ValidateStepInputs(tracks, outcomes, currentTimeS, sensorPosM, sensorVelMps, sensorCenterFreqHz, in config, nextTrackId);

        int nTracks = tracks.Length;
        int nOutcomes = outcomes.Length;

        // 1. Predict all active tracks to currentTimeS and apply coast/drop expiry.
        for (int i = 0; i < nTracks; i++)
        {
            ref TrackSlot trk = ref tracks[i];
            if (trk.State == TrackLifecycleState.Dropped)
            {
                continue;
            }

            double dt = currentTimeS - trk.LastUpdateTimeS;
            if (dt < 0.0)
            {
                throw new ArgumentOutOfRangeException(nameof(currentTimeS), "Track LastUpdateTimeS exceeds currentTimeS.");
            }

            if (dt > 0.0)
            {
                if (config.Kind == RadarTrackerKind.AlphaBeta)
                {
                    PredictAlphaBeta(ref trk, dt, in config);
                }
                else if (config.Kind == RadarTrackerKind.RawBlip)
                {
                    PredictRawBlip(ref trk);
                }
                else
                {
                    ImmModelParams imm = config.Imm;
                    PredictImm(ref trk, dt, in imm);
                }

                trk.LastUpdateTimeS = currentTimeS;
            }

            double timeSinceDet = currentTimeS - trk.LastDetectionTimeS;
            if (timeSinceDet >= config.DropThresholdS)
            {
                trk = default;
            }
            else if (trk.State == TrackLifecycleState.Firm && timeSinceDet >= config.CoastThresholdS)
            {
                trk.State = TrackLifecycleState.Coasting;
            }
        }

        // 2. Deterministic global GNN association over accepted outcomes. Tracks and
        // outcomes are matched by minimum total Mahalanobis cost with maximum cardinality;
        // scratch is bounded by MaxTracks and a fixed exact-component size, independent of
        // nOutcomes (the caller-bounded outcome span has no arbitrary cap). Heap allocation
        // is zero; the total kernel stack is at most 14,337 bytes (see AssignGnn).
        Span<int> trackToOutcome = stackalloc int[nTracks];
        trackToOutcome.Fill(-1);
        Span<int> assignedOutcomes = stackalloc int[AssignedOutcomeTableSize];
        assignedOutcomes.Fill(-1);

        if (nTracks > 0 && nOutcomes > 0)
        {
            AssignGnn(
                tracks,
                outcomes,
                sensorPosM,
                sensorVelMps,
                sensorCenterFreqHz,
                in config,
                trackToOutcome,
                assignedOutcomes);
        }

        // 3. Update associated tracks and miss-window for unassociated tentative tracks.
        for (int i = 0; i < nTracks; i++)
        {
            ref TrackSlot trk = ref tracks[i];
            if (trk.State == TrackLifecycleState.Dropped)
            {
                continue;
            }

            int outcomeIndex = trackToOutcome[i];
            if (outcomeIndex >= 0)
            {
                RfDetection det = outcomes[outcomeIndex].Detection;
                UpdateTrackWithDetection(ref trk, in det, currentTimeS, sensorPosM, sensorVelMps, sensorCenterFreqHz, in config);
            }
            else if (trk.State == TrackLifecycleState.Tentative)
            {
                AdvanceInitiationWindow(ref trk, hit: false, in config);
            }
        }

        // 4. Initiate new tentative tracks from unassociated accepted detections.
        for (int j = 0; j < nOutcomes; j++)
        {
            if (!outcomes[j].Accepted || IsAssignedOutcome(assignedOutcomes, j))
            {
                continue;
            }

            int freeSlot = -1;
            for (int i = 0; i < nTracks; i++)
            {
                if (tracks[i].State == TrackLifecycleState.Dropped)
                {
                    freeSlot = i;
                    break;
                }
            }

            if (freeSlot < 0)
            {
                break; // Fixed-capacity buffer full
            }

            RfDetection det = outcomes[j].Detection;
            if ((det.Mask & (MeasurementMask.Azimuth | MeasurementMask.Elevation)) != (MeasurementMask.Azimuth | MeasurementMask.Elevation))
            {
                continue;
            }

            InitializeTrack(ref tracks[freeSlot], in det, currentTimeS, sensorPosM, sensorVelMps, sensorCenterFreqHz, in config, ref nextTrackId);
        }

#if SIM_INVARIANTS
        for (int i = 0; i < nTracks; i++)
        {
            if (tracks[i].State != TrackLifecycleState.Dropped)
            {
                AssertTrackInvariants(in tracks[i], config.Kind);
            }
        }
#endif
    }

    /// <summary>
    /// Queries a continuous extrapolated kinematic estimate for <paramref name="trackId"/> at <paramref name="queryTimeS"/>
    /// between discrete radar dwells (with bounded exponential acceleration decay on extended coasts).
    /// </summary>
    public static OrdnanceTrackEstimate QueryOrdnanceTrackEstimate(
        ReadOnlySpan<TrackSlot> tracks,
        uint trackId,
        double queryTimeS,
        in TrackerConfig config)
    {
        if (tracks.Length > MaxTracks)
        {
            throw new ArgumentOutOfRangeException(nameof(tracks));
        }

        if (!double.IsFinite(queryTimeS))
        {
            throw new ArgumentOutOfRangeException(nameof(queryTimeS));
        }

        ValidateConfig(in config);

        if (trackId == 0)
        {
            return default;
        }

        for (int i = 0; i < tracks.Length; i++)
        {
            ref readonly TrackSlot trk = ref tracks[i];
            if (trk.TrackId != trackId || (trk.State != TrackLifecycleState.Firm && trk.State != TrackLifecycleState.Coasting) ||
                trk.Confidence == TrackConfidence.TentativeGhostAmbiguous)
            {
                continue;
            }

            if (!double.IsFinite(trk.LastUpdateTimeS) || !double.IsFinite(trk.LastDetectionTimeS) ||
                trk.LastDetectionTimeS > trk.LastUpdateTimeS ||
                !AreModeProbsValid(in trk, config.Kind) ||
                !IsTrackStateFinite(in trk))
            {
                throw new ArgumentOutOfRangeException(nameof(tracks), "Track state, mode probabilities, or timestamps are invalid.");
            }

            double dt = queryTimeS - trk.LastUpdateTimeS;
            if (dt < 0.0)
            {
                throw new ArgumentOutOfRangeException(nameof(queryTimeS), "Query time precedes track LastUpdateTimeS.");
            }

            if (queryTimeS - trk.LastDetectionTimeS >= config.DropThresholdS)
            {
                return default;
            }

            if (config.Kind == RadarTrackerKind.AlphaBeta)
            {
                Vec3d pAb = new(trk.CvState.X[0], trk.CvState.X[1], trk.CvState.X[2]);
                Vec3d vAb = new(trk.CvState.X[3], trk.CvState.X[4], trk.CvState.X[5]);
                if (dt == 0.0)
                {
                    return new OrdnanceTrackEstimate(true, pAb, vAb, default);
                }

                return new OrdnanceTrackEstimate(true, VecAdd(pAb, VecScale(vAb, dt)), vAb, default);
            }

            if (config.Kind == RadarTrackerKind.RawBlip)
            {
                // Analog scope blip: last plotted position only, with no extrapolation or rate estimate.
                return new OrdnanceTrackEstimate(
                    true,
                    new Vec3d(trk.CvState.X[0], trk.CvState.X[1], trk.CvState.X[2]),
                    default,
                    default);
            }

            GetCombinedState(in trk, out Vec3d p, out Vec3d v, out Vec3d a);
            if (dt == 0.0)
            {
                return new OrdnanceTrackEstimate(true, p, v, a);
            }

            double tau = config.AccelDecayTauS;
            double expDecay = Math.Exp(-dt / tau);
            double oneMinusExp = 1.0 - expDecay;

            Vec3d aExtrapolated = VecScale(a, expDecay);
            Vec3d vExtrapolated = VecAdd(v, VecScale(a, tau * oneMinusExp));
            Vec3d pExtrapolated = VecAdd(p, VecAdd(VecScale(v, dt), VecScale(a, tau * (dt - (tau * oneMinusExp)))));

            return new OrdnanceTrackEstimate(true, pExtrapolated, vExtrapolated, aExtrapolated);
        }

        return default;
    }

    /// <summary>
    /// Selects the active-seeker acquisition track inside an optional INS/datalink-cued basket
    /// (R3-X / audit #8 partial): the Firm or Coasting track with the smallest angular error
    /// from the sensor-to-propagated-cue line of sight among tracks within MaxRangeM and
    /// MaxAngleRad. Coasting tracks use the same bounded-decay extrapolation/drop checks as
    /// weapon queries; Tentative/Dropped tracks are excluded. Returns zero when no track
    /// qualifies; lowest index wins exact angle ties.
    /// </summary>
    public static uint SelectBasketTrack(
        ReadOnlySpan<TrackSlot> tracks,
        double queryTimeS,
        Vec3d sensorPosM,
        in SeekerAcquisitionBasket basket,
        in TrackerConfig config)
    {
        if (tracks.Length > MaxTracks)
        {
            throw new ArgumentOutOfRangeException(nameof(tracks));
        }

        if (!double.IsFinite(queryTimeS) ||
            !double.IsFinite(sensorPosM.X) || !double.IsFinite(sensorPosM.Y) || !double.IsFinite(sensorPosM.Z))
        {
            throw new ArgumentOutOfRangeException(nameof(queryTimeS), "Basket query time and sensor position must be finite.");
        }

        if (!double.IsFinite(basket.CuePositionM.X) || !double.IsFinite(basket.CuePositionM.Y) || !double.IsFinite(basket.CuePositionM.Z) ||
            !double.IsFinite(basket.CueVelocityMps.X) || !double.IsFinite(basket.CueVelocityMps.Y) || !double.IsFinite(basket.CueVelocityMps.Z) ||
            !double.IsFinite(basket.MaxRangeM) || basket.MaxRangeM <= 0.0 ||
            !double.IsFinite(basket.MaxAngleRad) || basket.MaxAngleRad <= 0.0 || basket.MaxAngleRad > Math.PI + 1e-12 ||
            !double.IsFinite(basket.CueTimeS))
        {
            throw new ArgumentOutOfRangeException(nameof(basket), "Seeker acquisition basket has invalid geometry or bounds.");
        }

        double ageS = queryTimeS - basket.CueTimeS;
        if (ageS < 0.0)
        {
            throw new ArgumentOutOfRangeException(nameof(queryTimeS), "Basket query time precedes the cue time.");
        }

        Vec3d cueNow = VecAdd(basket.CuePositionM, VecScale(basket.CueVelocityMps, ageS));
        Vec3d cueLos = VecSub(cueNow, sensorPosM);
        double cueLenSq = VecLengthSq(cueLos);
        if (!(cueLenSq > 1e-18))
        {
            return 0;
        }

        double cueLen = Math.Sqrt(cueLenSq);
        uint bestTrackId = 0;
        double bestAngle = double.PositiveInfinity;
        for (int i = 0; i < tracks.Length; i++)
        {
            ref readonly TrackSlot trk = ref tracks[i];
            if ((trk.State != TrackLifecycleState.Firm && trk.State != TrackLifecycleState.Coasting) || trk.TrackId == 0)
            {
                continue;
            }

            OrdnanceTrackEstimate estimate = QueryOrdnanceTrackEstimate(tracks, trk.TrackId, queryTimeS, in config);
            if (!estimate.Valid)
            {
                continue;
            }

            Vec3d offset = VecSub(estimate.PositionM, sensorPosM);
            double rangeSq = VecLengthSq(offset);
            if (!(rangeSq > 0.0) || rangeSq > basket.MaxRangeM * basket.MaxRangeM)
            {
                continue;
            }

            double cosAngle = Math.Clamp(VecDot(offset, cueLos) / (Math.Sqrt(rangeSq) * cueLen), -1.0, 1.0);
            double angle = Math.Acos(cosAngle);
            if (angle <= basket.MaxAngleRad + 1e-12 && angle < bestAngle)
            {
                bestAngle = angle;
                bestTrackId = trk.TrackId;
            }
        }

        return bestTrackId;
    }

    /// <summary>
    /// Builds the public Phase 4D-2 <see cref="Track3D"/> snapshot from a live
    /// <see cref="TrackSlot"/> without mutating the slot. The combined IMM covariance
    /// includes both mode covariances and the spread of the mode means.
    /// </summary>
    public static Track3D QueryTrack3D(in TrackSlot trk, in TrackerConfig config, double timestampS, uint timestampTick)
    {
        ValidateConfig(in config);
        if (!double.IsFinite(timestampS) || timestampS < 0.0)
        {
            throw new ArgumentOutOfRangeException(nameof(timestampS));
        }

        Track3D result = default;
        if (trk.TrackId == 0 || trk.State == TrackLifecycleState.Dropped)
        {
            return result;
        }

        if (!double.IsFinite(trk.LastUpdateTimeS) || !double.IsFinite(trk.LastDetectionTimeS) ||
            trk.LastDetectionTimeS > trk.LastUpdateTimeS || !IsTrackStateFinite(in trk) || !AreModeProbsValid(in trk, config.Kind))
        {
            throw new ArgumentOutOfRangeException(nameof(trk), "Track state, mode probabilities, or timestamps are invalid.");
        }

        GetCombinedState(in trk, out Vec3d p, out Vec3d v, out Vec3d a);
        double w0 = trk.ModeProbCv;
        double w1 = trk.ModeProbCa;
        Span<double> mean = stackalloc double[9];
        mean[0] = p.X;
        mean[1] = p.Y;
        mean[2] = p.Z;
        mean[3] = v.X;
        mean[4] = v.Y;
        mean[5] = v.Z;
        mean[6] = a.X;
        mean[7] = a.Y;
        mean[8] = a.Z;
        CovMatrix9 combined = default;
        for (int r = 0; r < 9; r++)
        {
            double cvR = trk.CvState.X[r] - mean[r];
            double caR = trk.CaState.X[r] - mean[r];
            for (int c = 0; c < 9; c++)
            {
                double cvC = trk.CvState.X[c] - mean[c];
                double caC = trk.CaState.X[c] - mean[c];
                double value = (w0 * (trk.CvState.P[(r * 9) + c] + (cvR * cvC))) +
                               (w1 * (trk.CaState.P[(r * 9) + c] + (caR * caC)));
                combined[(r * 9) + c] = value;
            }
        }

        Symmetrize9(ref combined);
        bool hasRange = trk.HasValidRange || !trk.IsAngleOnly;
        result.TrackId = trk.TrackId;
        result.Valid = true;
        result.State = trk.State;
        result.Confidence = trk.Confidence;
        result.SourceDomain = SensorDomain.Radar;
        result.MeasurementMask = hasRange
            ? MeasurementMask.Range | MeasurementMask.Azimuth | MeasurementMask.Elevation
            : MeasurementMask.Azimuth | MeasurementMask.Elevation;
        result.HasValidRange = hasRange;
        result.HasAcceleration = config.Kind == RadarTrackerKind.ImmKalman;
        result.PositionM = p;
        result.VelocityMps = v;
        result.AccelerationMps2 = a;
        result.Covariance = combined;
        result.ContributorMask = trk.ContributorMask;
        result.LastFusedTick = trk.LastFusedTick;
        result.TimestampTick = timestampTick;
        result.TimestampS = timestampS;
        return result;
    }

    /// <summary>
    /// Overwrites a <see cref="TrackSlot"/> with a promoted/fused Phase 4D-2 estimate.
    /// Used only by explicit promotion, datalink fusion and blind-triangulation import;
    /// passive detections never call this directly.
    /// </summary>
    /// <param name="trk">Destination track slot.</param>
    /// <param name="track">State to import. <see cref="Track3D.TimestampS"/> is the true
    /// measurement/source timestamp, not the time this slot is queried or fused.</param>
    /// <param name="config">Tracker tier configuration.</param>
    /// <param name="timestampTick">Reserved source tick metadata.</param>
    /// <param name="stateTimeS">
    /// Optional time at which the imported kinematic state is valid. When supplied, the slot's
    /// <see cref="TrackSlot.LastUpdateTimeS"/> (state time used for the next prediction) becomes
    /// this value while <see cref="TrackSlot.LastDetectionTimeS"/> remains
    /// <see cref="Track3D.TimestampS"/> (the true source timestamp used for outgoing datalink
    /// packets and coast-to-drop expiry). When omitted, the state time defaults to
    /// <see cref="Track3D.TimestampS"/> for legacy explicit-promotion callers.
    /// </param>
    public static void WriteTrack3D(
        ref TrackSlot trk,
        in Track3D track,
        in TrackerConfig config,
        uint timestampTick,
        double stateTimeS = double.NaN)
    {
        ValidateConfig(in config);
        _ = timestampTick;
        if (!track.Valid || track.TrackId == 0)
        {
            throw new ArgumentOutOfRangeException(nameof(track), "Track3D must be valid with a nonzero track id.");
        }

        if (!double.IsFinite(track.TimestampS) || track.TimestampS < 0.0 ||
            !IsFiniteVec(track.PositionM) || !IsFiniteVec(track.VelocityMps) || !IsFiniteVec(track.AccelerationMps2))
        {
            throw new ArgumentOutOfRangeException(nameof(track), "Track3D state and timestamp must be finite.");
        }

        double resolvedStateTimeS = double.IsNaN(stateTimeS) ? track.TimestampS : stateTimeS;
        if (!double.IsFinite(resolvedStateTimeS) || resolvedStateTimeS < 0.0 ||
            track.TimestampS > resolvedStateTimeS + 1e-9)
        {
            throw new ArgumentOutOfRangeException(nameof(stateTimeS), "State time must be finite and no earlier than the track's source timestamp.");
        }

        for (int k = 0; k < 81; k++)
        {
            if (!double.IsFinite(track.Covariance[k]))
            {
                throw new ArgumentOutOfRangeException(nameof(track), "Track3D covariance must be finite.");
            }
        }

#if SIM_INVARIANTS
        AssertCovariancePd(track.Covariance);
#endif
        uint previousHitHistory = trk.HitHistoryMask;
        byte previousHitCount = trk.HitCount;
        byte previousWindowCount = trk.WindowCount;
        EntityHandle previousHint = trk.LastTargetHint;
        double previousAz = trk.LastAzRad;
        double previousEl = trk.LastElRad;
        NctrKind previousNctr = trk.Nctr;
        trk = default;
        trk.TrackId = track.TrackId;
        trk.State = track.State == TrackLifecycleState.Dropped ? TrackLifecycleState.Firm : track.State;
        trk.LastTargetHint = previousHint;
        trk.LastUpdateTimeS = resolvedStateTimeS;
        trk.LastDetectionTimeS = track.TimestampS;
        trk.HitHistoryMask = previousHitHistory == 0u ? 1u : previousHitHistory;
        trk.HitCount = previousHitCount == 0 ? (byte)1 : previousHitCount;
        trk.WindowCount = previousWindowCount == 0 ? (byte)1 : previousWindowCount;
        trk.IsAngleOnly = !track.HasValidRange;
        trk.HasValidRange = track.HasValidRange;
        trk.Confidence = track.Confidence;
        trk.ContributorMask = track.ContributorMask;
        trk.LastFusedTick = track.LastFusedTick;
        trk.Nctr = previousNctr;
        trk.LastAzRad = previousAz;
        trk.LastElRad = previousEl;
        trk.LastRangeRateMps = 0.0;
        trk.ModeProbCv = config.Kind == RadarTrackerKind.ImmKalman ? 0.5 : 1.0;
        trk.ModeProbCa = config.Kind == RadarTrackerKind.ImmKalman ? 0.5 : 0.0;
        Span<double> x = stackalloc double[9];
        x[0] = track.PositionM.X;
        x[1] = track.PositionM.Y;
        x[2] = track.PositionM.Z;
        x[3] = track.VelocityMps.X;
        x[4] = track.VelocityMps.Y;
        x[5] = track.VelocityMps.Z;
        x[6] = track.AccelerationMps2.X;
        x[7] = track.AccelerationMps2.Y;
        x[8] = track.AccelerationMps2.Z;
        if (config.Kind == RadarTrackerKind.AlphaBeta)
        {
            // AlphaBeta is a constant-velocity tier: acceleration is not part of its state and
            // AssertTrackInvariants requires the non-applicable axes to be exactly zero.
            x[6] = 0.0;
            x[7] = 0.0;
            x[8] = 0.0;
        }
        else if (config.Kind == RadarTrackerKind.RawBlip)
        {
            // RawBlip stores position only; both velocity and acceleration are non-applicable.
            x[3] = 0.0;
            x[4] = 0.0;
            x[5] = 0.0;
            x[6] = 0.0;
            x[7] = 0.0;
            x[8] = 0.0;
        }

        for (int k = 0; k < 9; k++)
        {
            trk.CvState.X[k] = x[k];
            trk.CaState.X[k] = x[k];
        }

        for (int k = 0; k < 81; k++)
        {
            trk.CvState.P[k] = track.Covariance[k];
            trk.CaState.P[k] = track.Covariance[k];
        }
    }

    /// <summary>
    /// Sequential scalar Joseph-form bearing-only update on an already-promoted 3D IMM
    /// track. Angular Jacobians H_psi and H_theta are orthogonal to the radial LOS, so the
    /// radial range variance u^T P u is explicitly preserved while cross-range variance
    /// contracts. Bearing-only detections never initialize a 3D track through this path.
    /// </summary>
    public static bool ApplyBearingOnlyUpdate(
        ref TrackSlot trk,
        Vec3d sensorPosM,
        double azRad,
        double elRad,
        bool hasElevation,
        double azSigmaRad,
        double elSigmaRad,
        double timeS,
        in TrackerConfig config)
    {
        ValidateConfig(in config);
        if (!IsFiniteVec(sensorPosM) || !double.IsFinite(azRad) || !double.IsFinite(elRad) ||
            !double.IsFinite(timeS) || timeS < 0.0 ||
            !double.IsFinite(azSigmaRad) || azSigmaRad <= 0.0 ||
            (hasElevation && (!double.IsFinite(elSigmaRad) || elSigmaRad <= 0.0)))
        {
            throw new ArgumentOutOfRangeException(nameof(sensorPosM), "Bearing update inputs must be finite with nonnegative time and positive angular sigmas.");
        }

        if (trk.TrackId == 0 || trk.State == TrackLifecycleState.Dropped ||
            !(trk.HasValidRange || !trk.IsAngleOnly) || config.Kind != RadarTrackerKind.ImmKalman)
        {
            return false;
        }

        if (!double.IsFinite(trk.LastUpdateTimeS) || !double.IsFinite(trk.LastDetectionTimeS) || !IsTrackStateFinite(in trk) ||
            timeS < trk.LastUpdateTimeS - 1e-12)
        {
            throw new ArgumentOutOfRangeException(nameof(timeS), "Bearing update time is inconsistent with the promoted track state.");
        }

        double dt = Math.Max(0.0, timeS - trk.LastUpdateTimeS);
        if (dt > 0.0)
        {
            PredictCv(ref trk.CvState, dt, config.Imm.CvProcessNoiseM2ps3);
            PredictCa(ref trk.CaState, dt, config.Imm.CaProcessNoiseM2ps5);
        }

        ApplyAngularScalarUpdate(ref trk.CvState, sensorPosM, azRad, elRad, hasElevation, azSigmaRad, elSigmaRad);
        ApplyAngularScalarUpdate(ref trk.CaState, sensorPosM, azRad, elRad, hasElevation, azSigmaRad, elSigmaRad);
        trk.LastUpdateTimeS = timeS;
        trk.LastDetectionTimeS = timeS;
        trk.LastAzRad = azRad;
        trk.LastElRad = hasElevation ? elRad : trk.LastElRad;
        trk.HasValidRange = true;
        trk.IsAngleOnly = false;
        if (trk.State == TrackLifecycleState.Coasting)
        {
            trk.State = TrackLifecycleState.Firm;
        }

        return true;
    }

    private static void ApplyAngularScalarUpdate(
        ref ImmFilterState s,
        Vec3d sensorPosM,
        double azRad,
        double elRad,
        bool hasElevation,
        double azSigmaRad,
        double elSigmaRad)
    {
        Vec3d rel = new(s.X[0] - sensorPosM.X, s.X[1] - sensorPosM.Y, s.X[2] - sensorPosM.Z);
        double rSq = VecLengthSq(rel);
        if (!(rSq > 1e-9))
        {
            return;
        }

        double r = Math.Sqrt(rSq);
        Vec3d losUnit = VecScale(rel, 1.0 / r);
        double oldRadialVar = ProjectRadialVariance(in s.P, losUnit);
        double horizSq = (rel.X * rel.X) + (rel.Y * rel.Y);
        double horiz = Math.Sqrt(horizSq);
        double predAz = Math.Atan2(rel.Y, rel.X);

        // H_psi = [-dy/rho^2, dx/rho^2, 0, 0, ...]
        if (horizSq > 1e-12)
        {
            Span<double> hAz = stackalloc double[9];
            hAz[0] = -rel.Y / horizSq;
            hAz[1] = rel.X / horizSq;
            double innovAz = WrapAnglePi(azRad - predAz);
            ScalarJosephUpdate(ref s, hAz, innovAz, azSigmaRad * azSigmaRad);
        }

        if (hasElevation)
        {
            // The azimuth update above moves the cross-range position, so re-linearize the
            // elevation measurement around the post-azimuth state rather than the stale
            // pre-update relative vector.
            rel = new Vec3d(s.X[0] - sensorPosM.X, s.X[1] - sensorPosM.Y, s.X[2] - sensorPosM.Z);
            double rSqEl = VecLengthSq(rel);
            if (rSqEl > 1e-9)
            {
                double horizSqEl = (rel.X * rel.X) + (rel.Y * rel.Y);
                double horizEl = Math.Sqrt(horizSqEl);
                double predEl = Math.Atan2(rel.Z, horizEl);
                Span<double> hEl = stackalloc double[9];
                double denom = rSqEl * Math.Max(horizEl, 1e-6);
                hEl[0] = -(rel.X * rel.Z) / denom;
                hEl[1] = -(rel.Y * rel.Z) / denom;
                hEl[2] = horizEl / rSqEl;
                double innovEl = elRad - predEl;
                ScalarJosephUpdate(ref s, hEl, innovEl, elSigmaRad * elSigmaRad);
            }
        }

        // Restore the exact radial variance along the LOS: angular updates alone must not
        // manufacture or destroy range information on an already-promoted track.
        double newRadialVar = ProjectRadialVariance(in s.P, losUnit);
        double delta = oldRadialVar - newRadialVar;
        if (delta > 0.0)
        {
            for (int row = 0; row < 3; row++)
            {
                double ur = row == 0 ? losUnit.X : (row == 1 ? losUnit.Y : losUnit.Z);
                for (int col = 0; col < 3; col++)
                {
                    double uc = col == 0 ? losUnit.X : (col == 1 ? losUnit.Y : losUnit.Z);
                    s.P[(row * 9) + col] += delta * ur * uc;
                }
            }

            Symmetrize9(ref s.P);
        }
    }

    private static double ProjectRadialVariance(in CovMatrix9 p, Vec3d u)
    {
        Span<double> uarr = stackalloc double[3];
        uarr[0] = u.X;
        uarr[1] = u.Y;
        uarr[2] = u.Z;
        double sum = 0.0;
        for (int r = 0; r < 3; r++)
        {
            for (int c = 0; c < 3; c++)
            {
                sum += uarr[r] * p[(r * 9) + c] * uarr[c];
            }
        }

        return sum;
    }

    private static void ScalarJosephUpdate(ref ImmFilterState s, ReadOnlySpan<double> h, double innovation, double rVariance)
    {
        Span<double> pH = stackalloc double[9];
        double sInnov = rVariance;
        for (int i = 0; i < 9; i++)
        {
            double sum = 0.0;
            for (int j = 0; j < 9; j++)
            {
                sum += s.P[(i * 9) + j] * h[j];
            }

            pH[i] = sum;
            sInnov += h[i] * sum;
        }

        if (!double.IsFinite(sInnov) || sInnov <= 1e-18)
        {
            return;
        }

        Span<double> k = stackalloc double[9];
        for (int i = 0; i < 9; i++)
        {
            k[i] = pH[i] / sInnov;
            s.X[i] += k[i] * innovation;
        }

        // Equivalent closed form of (I-KH)P(I-KH)^T + K R K^T for diagonal R and scalar H.
        for (int i = 0; i < 9; i++)
        {
            for (int j = 0; j < 9; j++)
            {
                double value = s.P[(i * 9) + j] - (k[i] * pH[j]) - (pH[i] * k[j]) + (k[i] * sInnov * k[j]);
                s.P[(i * 9) + j] = value;
            }
        }

        Symmetrize9(ref s.P);
    }

    private static void InitializeTrack(
        ref TrackSlot trk,
        in RfDetection det,
        double currentTimeS,
        Vec3d sensorPosM,
        Vec3d sensorVelMps,
        double sensorCenterFreqHz,
        in TrackerConfig config,
        ref uint nextTrackId)
    {
        double range = (det.Mask & MeasurementMask.Range) != 0 ? Math.Max(1.0, det.RangeM) : config.DefaultAngleRangeM;
        double rangeSigma = (det.Mask & MeasurementMask.Range) != 0 ? Math.Max(0.5, det.RangeSigmaM) : config.DefaultAngleRangeM * 0.5;
        double angleSigma = Math.Max(1e-4, det.AngleSigmaRad);

        SphericalToCartesian(sensorPosM, range, det.AzRad, det.ElRad, out Vec3d posCart, out Vec3d losUnit);
        BuildSphericalCovariance(range, det.AzRad, det.ElRad, rangeSigma, angleSigma, out Span9Cov rCart);

        trk = default;
        if (config.Kind == RadarTrackerKind.AlphaBeta)
        {
            InitializeAlphaBetaTrack(ref trk, in det, posCart, losUnit, sensorVelMps, sensorCenterFreqHz, in rCart, in config);
        }
        else if (config.Kind == RadarTrackerKind.RawBlip)
        {
            InitializeRawBlipTrack(ref trk, posCart, in rCart);
        }
        else if ((det.Mask & MeasurementMask.Doppler) != 0)
        {
            double lambda = RfMath.SpeedOfLightMps / GetEffectiveFrequencyHz(in det, sensorCenterFreqHz);
            double vRadialWorld = (-0.5 * det.DopplerHz * lambda) + VecDot(losUnit, sensorVelMps);
            Vec3d velInit = VecScale(losUnit, vRadialWorld);
            trk.LastRangeRateMps = -0.5 * det.DopplerHz * lambda;
            InitModeState(ref trk.CvState, posCart, velInit, in rCart, config.Imm.InitialVelSigmaMps, config.Imm.InitialAccelSigmaMps2);
            InitModeState(ref trk.CaState, posCart, velInit, in rCart, config.Imm.InitialVelSigmaMps, config.Imm.InitialAccelSigmaMps2);
        }
        else
        {
            trk.LastRangeRateMps = 0.0;
            InitModeState(ref trk.CvState, posCart, default, in rCart, config.Imm.InitialVelSigmaMps, config.Imm.InitialAccelSigmaMps2);
            InitModeState(ref trk.CaState, posCart, default, in rCart, config.Imm.InitialVelSigmaMps, config.Imm.InitialAccelSigmaMps2);
        }

        trk.TrackId = nextTrackId++;
        trk.State = config.InitM <= 1 ? TrackLifecycleState.Firm : TrackLifecycleState.Tentative;
        trk.LastTargetHint = det.Target;
        trk.LastUpdateTimeS = currentTimeS;
        trk.LastDetectionTimeS = currentTimeS;
        trk.HitHistoryMask = 1u;
        trk.HitCount = 1;
        trk.WindowCount = 1;
        trk.IsAngleOnly = (det.Mask & MeasurementMask.Range) == 0;
        trk.HasValidRange = (det.Mask & MeasurementMask.Range) != 0;
        trk.Confidence = TrackConfidence.Nominal;
        trk.ContributorMask = 0UL;
        trk.LastFusedTick = 0u;
        trk.Nctr = det.Nctr;
        trk.LastAzRad = det.AzRad;
        trk.LastElRad = det.ElRad;
        if (config.Kind == RadarTrackerKind.ImmKalman)
        {
            trk.ModeProbCv = 0.5;
            trk.ModeProbCa = 0.5;
        }
        else
        {
            trk.ModeProbCv = 1.0;
            trk.ModeProbCa = 0.0;
        }
    }

    private static void UpdateTrackWithDetection(
        ref TrackSlot trk,
        in RfDetection det,
        double currentTimeS,
        Vec3d sensorPosM,
        Vec3d sensorVelMps,
        double sensorCenterFreqHz,
        in TrackerConfig config)
    {
        double previousDetectionTimeS = trk.LastDetectionTimeS;
        trk.LastDetectionTimeS = currentTimeS;
        trk.LastTargetHint = det.Target;
        if (trk.State == TrackLifecycleState.Coasting)
        {
            trk.State = TrackLifecycleState.Firm;
        }
        else if (trk.State == TrackLifecycleState.Tentative)
        {
            AdvanceInitiationWindow(ref trk, hit: true, in config);
            if (trk.State == TrackLifecycleState.Dropped)
            {
                return;
            }
        }

        bool hasAz = (det.Mask & MeasurementMask.Azimuth) != 0;
        bool hasEl = (det.Mask & MeasurementMask.Elevation) != 0;
        bool hasAngles = hasAz && hasEl;
        bool hasRange = (det.Mask & MeasurementMask.Range) != 0;
        bool hasDoppler = (det.Mask & MeasurementMask.Doppler) != 0;
        double angleSigma = Math.Max(1e-4, det.AngleSigmaRad);

        if (hasAz)
        {
            trk.LastAzRad = det.AzRad;
        }

        if (hasEl)
        {
            trk.LastElRad = det.ElRad;
        }

        if (det.Nctr != NctrKind.None)
        {
            trk.Nctr = det.Nctr;
        }

        if (config.Kind == RadarTrackerKind.AlphaBeta)
        {
            UpdateAlphaBetaTrack(
                ref trk,
                in det,
                previousDetectionTimeS,
                currentTimeS,
                sensorPosM,
                sensorVelMps,
                sensorCenterFreqHz,
                in config);
            return;
        }

        if (config.Kind == RadarTrackerKind.RawBlip)
        {
            UpdateRawBlipTrack(ref trk, in det, sensorPosM);
            return;
        }

        if (hasRange && hasAngles)
        {
            trk.IsAngleOnly = false;
            trk.HasValidRange = true;
            double range = Math.Max(1.0, det.RangeM);
            double rangeSigma = Math.Max(0.5, det.RangeSigmaM);
            SphericalToCartesian(sensorPosM, range, det.AzRad, det.ElRad, out Vec3d zCart, out _);
            BuildSphericalCovariance(range, det.AzRad, det.ElRad, rangeSigma, angleSigma, out Span9Cov rCart);

            double logLikCv = UpdatePositionJoseph(ref trk.CvState, zCart, in rCart);
            double logLikCa = UpdatePositionJoseph(ref trk.CaState, zCart, in rCart);
            ImmModelParams imm = config.Imm;
            UpdateModeProbabilities(ref trk, logLikCv, logLikCa, in imm);
        }
        else if (hasAngles)
        {
            // AngleOnlyStrobe / VelocityAngleOnly: update transverse LOS at current predicted range with huge radial sigma
            // so 3D range state is never corrupted.
            GetCombinedState(in trk, out Vec3d predPos, out _, out _);
            double dx = predPos.X - sensorPosM.X;
            double dy = predPos.Y - sensorPosM.Y;
            double dz = predPos.Z - sensorPosM.Z;
            double predRange = Math.Max(1.0, Math.Sqrt((dx * dx) + (dy * dy) + (dz * dz)));
            SphericalToCartesian(sensorPosM, predRange, det.AzRad, det.ElRad, out Vec3d zTrans, out _);
            BuildSphericalCovariance(predRange, det.AzRad, det.ElRad, 1e6, angleSigma, out Span9Cov rTrans);

            UpdatePositionJoseph(ref trk.CvState, zTrans, in rTrans);
            UpdatePositionJoseph(ref trk.CaState, zTrans, in rTrans);
        }
        else
        {
            if (hasRange)
            {
                trk.IsAngleOnly = false;
                trk.HasValidRange = true;
                GetCombinedState(in trk, out Vec3d predPos, out _, out _);
                Vec3d losUnit = SimMath.SafeNormalize(VecSub(predPos, sensorPosM));
                if (VecLengthSq(losUnit) > 0.5)
                {
                    double range = Math.Max(1.0, det.RangeM);
                    double rangeSigma = Math.Max(0.5, det.RangeSigmaM);
                    double zRangeWorld = range + VecDot(losUnit, sensorPosM);
                    double logLikCv = UpdateScalarPositionJoseph(ref trk.CvState, losUnit, zRangeWorld, rangeSigma * rangeSigma);
                    double logLikCa = UpdateScalarPositionJoseph(ref trk.CaState, losUnit, zRangeWorld, rangeSigma * rangeSigma);
                    ImmModelParams imm = config.Imm;
                    UpdateModeProbabilities(ref trk, logLikCv, logLikCa, in imm);
                }
            }

            if (hasAz)
            {
                GetCombinedState(in trk, out Vec3d predPos, out _, out _);
                Vec3d rel = VecSub(predPos, sensorPosM);
                double horizSq = (rel.X * rel.X) + (rel.Y * rel.Y);
                double rPred = Math.Max(1.0, Math.Sqrt(horizSq + (rel.Z * rel.Z)));
                double horiz = Math.Sqrt(horizSq);
                double predAz = Math.Atan2(rel.Y, rel.X);
                double predEl = Math.Atan2(rel.Z, horiz);
                double rCosEl = Math.Max(1.0, rPred * Math.Abs(Math.Cos(predEl)));
                double dAz = WrapAnglePi(det.AzRad - predAz);
                var eAz = new Vec3d(-Math.Sin(predAz), Math.Cos(predAz), 0.0);
                double zAzWorld = VecDot(eAz, predPos) + (rCosEl * dAz);
                double sigAzM = rCosEl * angleSigma;
                UpdateScalarPositionJoseph(ref trk.CvState, eAz, zAzWorld, sigAzM * sigAzM);
                UpdateScalarPositionJoseph(ref trk.CaState, eAz, zAzWorld, sigAzM * sigAzM);
            }

            if (hasEl)
            {
                GetCombinedState(in trk, out Vec3d predPos, out _, out _);
                Vec3d rel = VecSub(predPos, sensorPosM);
                double horizSq = (rel.X * rel.X) + (rel.Y * rel.Y);
                double rPred = Math.Max(1.0, Math.Sqrt(horizSq + (rel.Z * rel.Z)));
                double horiz = Math.Sqrt(horizSq);
                double predAz = Math.Atan2(rel.Y, rel.X);
                double predEl = Math.Atan2(rel.Z, horiz);
                double dEl = det.ElRad - predEl;
                var eEl = new Vec3d(-Math.Sin(predEl) * Math.Cos(predAz), -Math.Sin(predEl) * Math.Sin(predAz), Math.Cos(predEl));
                double zElWorld = VecDot(eEl, predPos) + (rPred * dEl);
                double sigElM = rPred * angleSigma;
                UpdateScalarPositionJoseph(ref trk.CvState, eEl, zElWorld, sigElM * sigElM);
                UpdateScalarPositionJoseph(ref trk.CaState, eEl, zElWorld, sigElM * sigElM);
            }
        }

        if (hasDoppler)
        {
            double lambda = RfMath.SpeedOfLightMps / GetEffectiveFrequencyHz(in det, sensorCenterFreqHz);
            double vrMeas = -0.5 * det.DopplerHz * lambda;
            double vrSigma = Math.Max(0.25, 0.5 * det.DopplerSigmaHz * lambda);
            trk.LastRangeRateMps = vrMeas;

            GetCombinedState(in trk, out Vec3d predPos, out _, out _);
            Vec3d losUnit = SimMath.SafeNormalize(VecSub(predPos, sensorPosM));
            if (VecLengthSq(losUnit) > 0.5)
            {
                double zDopWorld = vrMeas + VecDot(losUnit, sensorVelMps);
                UpdateDopplerJoseph(ref trk.CvState, losUnit, zDopWorld, vrSigma * vrSigma);
                UpdateDopplerJoseph(ref trk.CaState, losUnit, zDopWorld, vrSigma * vrSigma);
            }
        }
    }

    private static void SetDiagonalCovariance(
        ref ImmFilterState state,
        double p0,
        double p1,
        double p2,
        double v0,
        double v1,
        double v2,
        double a0,
        double a1,
        double a2)
    {
        for (int i = 0; i < 81; i++)
        {
            state.P[i] = 0.0;
        }

        state.P[0] = p0;
        state.P[10] = p1;
        state.P[20] = p2;
        state.P[30] = v0;
        state.P[40] = v1;
        state.P[50] = v2;
        state.P[60] = a0;
        state.P[70] = a1;
        state.P[80] = a2;
    }

    private static double DiagonalComponent(in Span9Cov covariance, int axis) =>
        covariance.M[(axis * 3) + axis];

    private static void InitializeAlphaBetaTrack(
        ref TrackSlot trk,
        in RfDetection det,
        Vec3d posCart,
        Vec3d losUnit,
        Vec3d sensorVelMps,
        double sensorCenterFreqHz,
        in Span9Cov rCart,
        in TrackerConfig config)
    {
        double vx = 0.0;
        double vy = 0.0;
        double vz = 0.0;
        if ((det.Mask & MeasurementMask.Doppler) != 0)
        {
            double lambda = RfMath.SpeedOfLightMps / GetEffectiveFrequencyHz(in det, sensorCenterFreqHz);
            double vrMeas = -0.5 * det.DopplerHz * lambda;
            trk.LastRangeRateMps = vrMeas;
            double vRadialWorld = vrMeas + VecDot(losUnit, sensorVelMps);
            vx = losUnit.X * vRadialWorld;
            vy = losUnit.Y * vRadialWorld;
            vz = losUnit.Z * vRadialWorld;
        }

        trk.CvState.X[0] = posCart.X;
        trk.CvState.X[1] = posCart.Y;
        trk.CvState.X[2] = posCart.Z;
        trk.CvState.X[3] = vx;
        trk.CvState.X[4] = vy;
        trk.CvState.X[5] = vz;
        trk.CvState.X[6] = 0.0;
        trk.CvState.X[7] = 0.0;
        trk.CvState.X[8] = 0.0;
        double velVar = config.Imm.InitialVelSigmaMps * config.Imm.InitialVelSigmaMps;
        velVar = Math.Max(NonImmCovarianceFloor, velVar);
        SetDiagonalCovariance(
            ref trk.CvState,
            Math.Max(NonImmCovarianceFloor, DiagonalComponent(in rCart, 0)),
            Math.Max(NonImmCovarianceFloor, DiagonalComponent(in rCart, 1)),
            Math.Max(NonImmCovarianceFloor, DiagonalComponent(in rCart, 2)),
            velVar,
            velVar,
            velVar,
            NonImmCovarianceFloor,
            NonImmCovarianceFloor,
            NonImmCovarianceFloor);
        trk.ModeProbCv = 1.0;
        trk.ModeProbCa = 0.0;
        trk.CaState = trk.CvState;
    }

    private static void InitializeRawBlipTrack(ref TrackSlot trk, Vec3d posCart, in Span9Cov rCart)
    {
        trk.CvState.X[0] = posCart.X;
        trk.CvState.X[1] = posCart.Y;
        trk.CvState.X[2] = posCart.Z;
        trk.CvState.X[3] = 0.0;
        trk.CvState.X[4] = 0.0;
        trk.CvState.X[5] = 0.0;
        trk.CvState.X[6] = 0.0;
        trk.CvState.X[7] = 0.0;
        trk.CvState.X[8] = 0.0;
        SetDiagonalCovariance(
            ref trk.CvState,
            Math.Max(NonImmCovarianceFloor, DiagonalComponent(in rCart, 0)),
            Math.Max(NonImmCovarianceFloor, DiagonalComponent(in rCart, 1)),
            Math.Max(NonImmCovarianceFloor, DiagonalComponent(in rCart, 2)),
            NonImmCovarianceFloor,
            NonImmCovarianceFloor,
            NonImmCovarianceFloor,
            NonImmCovarianceFloor,
            NonImmCovarianceFloor,
            NonImmCovarianceFloor);
        trk.ModeProbCv = 1.0;
        trk.ModeProbCa = 0.0;
        trk.CaState = trk.CvState;
    }

    private static void PredictAlphaBeta(ref TrackSlot trk, double dt, in TrackerConfig config)
    {
        double q = config.Imm.CvProcessNoiseM2ps3;
        double dt2 = dt * dt;
        double dt3 = dt2 * dt;
        double posInflation = (dt3 / 3.0) * q;
        double velInflation = dt * q;
        for (int axis = 0; axis < 3; axis++)
        {
            trk.CvState.X[axis] += trk.CvState.X[3 + axis] * dt;
            trk.CvState.X[6 + axis] = 0.0;
            trk.CvState.P[(axis * 9) + axis] += posInflation;
            trk.CvState.P[((3 + axis) * 9) + (3 + axis)] += velInflation;
        }

        trk.ModeProbCv = 1.0;
        trk.ModeProbCa = 0.0;
        trk.CaState = trk.CvState;
    }

    private static void PredictRawBlip(ref TrackSlot trk)
    {
        // No predictive coasting: the last plotted coordinates remain where the scope drew them.
        for (int i = 3; i < 9; i++)
        {
            trk.CvState.X[i] = 0.0;
        }

        trk.ModeProbCv = 1.0;
        trk.ModeProbCa = 0.0;
        trk.CaState = trk.CvState;
    }

    private static void ApplyAlphaBetaAxisUpdate(
        ref TrackSlot trk,
        int axis,
        double residual,
        double alpha,
        double velGain)
    {
        trk.CvState.X[axis] += alpha * residual;
        trk.CvState.X[3 + axis] += velGain * residual;
        trk.CvState.X[6 + axis] = 0.0;
    }

    private static void UpdateAlphaBetaTrack(
        ref TrackSlot trk,
        in RfDetection det,
        double previousDetectionTimeS,
        double currentTimeS,
        Vec3d sensorPosM,
        Vec3d sensorVelMps,
        double sensorCenterFreqHz,
        in TrackerConfig config)
    {
        bool hasAz = (det.Mask & MeasurementMask.Azimuth) != 0;
        bool hasEl = (det.Mask & MeasurementMask.Elevation) != 0;
        bool hasAngles = hasAz && hasEl;
        bool hasRange = (det.Mask & MeasurementMask.Range) != 0;
        bool hasDoppler = (det.Mask & MeasurementMask.Doppler) != 0;
        double angleSigma = Math.Max(1e-4, det.AngleSigmaRad);
        double dtMeas = Math.Max(currentTimeS - previousDetectionTimeS, 1e-3);
        double alpha = config.ResolveAlphaGain();
        double beta = config.ResolveBetaGain();
        double velGain = beta / dtMeas;

        if (hasRange && hasAngles)
        {
            trk.IsAngleOnly = false;
            double range = Math.Max(1.0, det.RangeM);
            double rangeSigma = Math.Max(0.5, det.RangeSigmaM);
            SphericalToCartesian(sensorPosM, range, det.AzRad, det.ElRad, out Vec3d zCart, out _);
            BuildSphericalCovariance(range, det.AzRad, det.ElRad, rangeSigma, angleSigma, out Span9Cov rCart);

            double r0 = zCart.X - trk.CvState.X[0];
            double r1 = zCart.Y - trk.CvState.X[1];
            double r2 = zCart.Z - trk.CvState.X[2];
            ApplyAlphaBetaAxisUpdate(ref trk, 0, r0, alpha, velGain);
            ApplyAlphaBetaAxisUpdate(ref trk, 1, r1, alpha, velGain);
            ApplyAlphaBetaAxisUpdate(ref trk, 2, r2, alpha, velGain);

            double p0 = Math.Max(NonImmCovarianceFloor, DiagonalComponent(in rCart, 0));
            double p1 = Math.Max(NonImmCovarianceFloor, DiagonalComponent(in rCart, 1));
            double p2 = Math.Max(NonImmCovarianceFloor, DiagonalComponent(in rCart, 2));
            double velGainSq = velGain * velGain;
            SetDiagonalCovariance(
                ref trk.CvState,
                p0,
                p1,
                p2,
                Math.Max(NonImmCovarianceFloor, velGainSq * p0),
                Math.Max(NonImmCovarianceFloor, velGainSq * p1),
                Math.Max(NonImmCovarianceFloor, velGainSq * p2),
                NonImmCovarianceFloor,
                NonImmCovarianceFloor,
                NonImmCovarianceFloor);

            if (hasDoppler)
            {
                // Diagnostic raw range-rate only; AlphaBeta state is driven by position residuals.
                double lambda = RfMath.SpeedOfLightMps / GetEffectiveFrequencyHz(in det, sensorCenterFreqHz);
                trk.LastRangeRateMps = -0.5 * det.DopplerHz * lambda;
            }
        }
        else if (hasAngles)
        {
            // Angle-only / VS strobe: correct the transverse position/velocity at the predicted
            // range only. Projecting out the radial residual keeps the 3D range state intact.
            trk.IsAngleOnly = true;
            double predX = trk.CvState.X[0];
            double predY = trk.CvState.X[1];
            double predZ = trk.CvState.X[2];
            double dx = predX - sensorPosM.X;
            double dy = predY - sensorPosM.Y;
            double dz = predZ - sensorPosM.Z;
            double predRange = Math.Max(1.0, Math.Sqrt((dx * dx) + (dy * dy) + (dz * dz)));
            SphericalToCartesian(sensorPosM, predRange, det.AzRad, det.ElRad, out Vec3d zTrans, out _);
            double invRange = 1.0 / predRange;
            double ux = dx * invRange;
            double uy = dy * invRange;
            double uz = dz * invRange;
            double rx = zTrans.X - predX;
            double ry = zTrans.Y - predY;
            double rz = zTrans.Z - predZ;
            double radial = (rx * ux) + (ry * uy) + (rz * uz);
            rx -= radial * ux;
            ry -= radial * uy;
            rz -= radial * uz;
            ApplyAlphaBetaAxisUpdate(ref trk, 0, rx, alpha, velGain);
            ApplyAlphaBetaAxisUpdate(ref trk, 1, ry, alpha, velGain);
            ApplyAlphaBetaAxisUpdate(ref trk, 2, rz, alpha, velGain);
        }
        else
        {
            if (hasRange)
            {
                trk.IsAngleOnly = false;
            }

            for (int axis = 0; axis < 3; axis++)
            {
                trk.CvState.X[6 + axis] = 0.0;
            }
        }

        trk.ModeProbCv = 1.0;
        trk.ModeProbCa = 0.0;
        trk.CaState = trk.CvState;
    }

    private static void UpdateRawBlipTrack(ref TrackSlot trk, in RfDetection det, Vec3d sensorPosM)
    {
        bool hasAz = (det.Mask & MeasurementMask.Azimuth) != 0;
        bool hasEl = (det.Mask & MeasurementMask.Elevation) != 0;
        bool hasAngles = hasAz && hasEl;
        bool hasRange = (det.Mask & MeasurementMask.Range) != 0;
        double angleSigma = Math.Max(1e-4, det.AngleSigmaRad);

        if (hasRange && hasAngles)
        {
            trk.IsAngleOnly = false;
            double range = Math.Max(1.0, det.RangeM);
            double rangeSigma = Math.Max(0.5, det.RangeSigmaM);
            SphericalToCartesian(sensorPosM, range, det.AzRad, det.ElRad, out Vec3d zCart, out _);
            BuildSphericalCovariance(range, det.AzRad, det.ElRad, rangeSigma, angleSigma, out Span9Cov rCart);
            trk.CvState.X[0] = zCart.X;
            trk.CvState.X[1] = zCart.Y;
            trk.CvState.X[2] = zCart.Z;
            for (int i = 3; i < 9; i++)
            {
                trk.CvState.X[i] = 0.0;
            }

            SetDiagonalCovariance(
                ref trk.CvState,
                Math.Max(NonImmCovarianceFloor, DiagonalComponent(in rCart, 0)),
                Math.Max(NonImmCovarianceFloor, DiagonalComponent(in rCart, 1)),
                Math.Max(NonImmCovarianceFloor, DiagonalComponent(in rCart, 2)),
                NonImmCovarianceFloor,
                NonImmCovarianceFloor,
                NonImmCovarianceFloor,
                NonImmCovarianceFloor,
                NonImmCovarianceFloor,
                NonImmCovarianceFloor);
        }
        else
        {
            if (hasAngles)
            {
                // Angle-only contact: retain the last plotted range/position, record the angles
                // (already stored by the common update path), and keep a zero-rate state.
                trk.IsAngleOnly = true;
            }
            else if (hasRange)
            {
                trk.IsAngleOnly = false;
            }

            for (int i = 3; i < 9; i++)
            {
                trk.CvState.X[i] = 0.0;
            }
        }

        trk.ModeProbCv = 1.0;
        trk.ModeProbCa = 0.0;
        trk.CaState = trk.CvState;
    }

    private static void AdvanceInitiationWindow(ref TrackSlot trk, bool hit, in TrackerConfig config)
    {
        uint maskBits = (1u << config.InitN) - 1u;
        trk.HitHistoryMask = ((trk.HitHistoryMask << 1) | (hit ? 1u : 0u)) & maskBits;
        trk.WindowCount = (byte)Math.Min(config.InitN, trk.WindowCount + 1);
        trk.HitCount = (byte)BitOperations.PopCount(trk.HitHistoryMask);

        if (trk.HitCount >= config.InitM)
        {
            trk.State = TrackLifecycleState.Firm;
        }
        else if (trk.WindowCount >= config.InitN)
        {
            trk = default;
        }
    }

    private static void PredictImm(ref TrackSlot trk, double dt, in ImmModelParams imm)
    {
        double p00 = imm.TransitionCvToCv;
        double p11 = imm.TransitionCaToCa;
        double p01 = 1.0 - p00;
        double p10 = 1.0 - p11;

        double mu0 = trk.ModeProbCv;
        double mu1 = trk.ModeProbCa;
        double cBar0 = Math.Max(1e-12, (p00 * mu0) + (p10 * mu1));
        double cBar1 = Math.Max(1e-12, (p01 * mu0) + (p11 * mu1));

        double mu0Given0 = (p00 * mu0) / cBar0;
        double mu1Given0 = (p10 * mu1) / cBar0;
        double mu0Given1 = (p01 * mu0) / cBar1;
        double mu1Given1 = (p11 * mu1) / cBar1;

        ImmFilterState mixed0 = default;
        ImmFilterState mixed1 = default;
        MixStates(in trk.CvState, in trk.CaState, mu0Given0, mu1Given0, ref mixed0);
        MixStates(in trk.CvState, in trk.CaState, mu0Given1, mu1Given1, ref mixed1);

        PredictCv(ref mixed0, dt, imm.CvProcessNoiseM2ps3);
        PredictCa(ref mixed1, dt, imm.CaProcessNoiseM2ps5);

        trk.CvState = mixed0;
        trk.CaState = mixed1;
        trk.ModeProbCv = cBar0;
        trk.ModeProbCa = cBar1;
    }

    private static void MixStates(
        in ImmFilterState s0,
        in ImmFilterState s1,
        double w0,
        double w1,
        ref ImmFilterState dst)
    {
        for (int r = 0; r < 9; r++)
        {
            dst.X[r] = (w0 * s0.X[r]) + (w1 * s1.X[r]);
        }

        for (int r = 0; r < 9; r++)
        {
            double d0r = s0.X[r] - dst.X[r];
            double d1r = s1.X[r] - dst.X[r];
            for (int c = r; c < 9; c++)
            {
                double d0c = s0.X[c] - dst.X[c];
                double d1c = s1.X[c] - dst.X[c];
                double val = (w0 * (s0.P[(r * 9) + c] + (d0r * d0c))) +
                             (w1 * (s1.P[(r * 9) + c] + (d1r * d1c)));
                dst.P[(r * 9) + c] = val;
                dst.P[(c * 9) + r] = val;
            }
        }
    }

    private static void PredictCv(ref ImmFilterState s, double dt, double qCv)
    {
        // x_p += v * dt; x_v unchanged; x_a = 0
        for (int axis = 0; axis < 3; axis++)
        {
            s.X[axis] += s.X[3 + axis] * dt;
            s.X[6 + axis] = 0.0;
        }

        // F * P * F^T + Q_cv
        Span<double> f = stackalloc double[81];
        f.Clear();
        for (int i = 0; i < 6; i++)
        {
            f[(i * 9) + i] = 1.0;
        }

        for (int axis = 0; axis < 3; axis++)
        {
            f[(axis * 9) + (3 + axis)] = dt;
        }

        TransformCovarianceFpfT(ref s.P, f);

        double dt2 = dt * dt;
        double dt3 = dt2 * dt;
        double q00 = (dt3 / 3.0) * qCv;
        double q01 = (dt2 / 2.0) * qCv;
        double q11 = dt * qCv;
        const double epsAccel = 1e-3;

        for (int axis = 0; axis < 3; axis++)
        {
            int ip = axis;
            int iv = 3 + axis;
            int ia = 6 + axis;
            s.P[(ip * 9) + ip] += q00 + 1e-9;
            s.P[(ip * 9) + iv] += q01;
            s.P[(iv * 9) + ip] += q01;
            s.P[(iv * 9) + iv] += q11 + 1e-9;
            s.P[(ia * 9) + ia] += epsAccel;
        }

        Symmetrize9(ref s.P);
    }

    private static void PredictCa(ref ImmFilterState s, double dt, double qCa)
    {
        double halfDt2 = 0.5 * dt * dt;
        for (int axis = 0; axis < 3; axis++)
        {
            s.X[axis] += (s.X[3 + axis] * dt) + (s.X[6 + axis] * halfDt2);
            s.X[3 + axis] += s.X[6 + axis] * dt;
        }

        Span<double> f = stackalloc double[81];
        f.Clear();
        for (int i = 0; i < 9; i++)
        {
            f[(i * 9) + i] = 1.0;
        }

        for (int axis = 0; axis < 3; axis++)
        {
            f[(axis * 9) + (3 + axis)] = dt;
            f[(axis * 9) + (6 + axis)] = halfDt2;
            f[((3 + axis) * 9) + (6 + axis)] = dt;
        }

        TransformCovarianceFpfT(ref s.P, f);

        double dt2 = dt * dt;
        double dt3 = dt2 * dt;
        double dt4 = dt2 * dt2;
        double dt5 = dt4 * dt;

        double qpp = (dt5 / 20.0) * qCa;
        double qpv = (dt4 / 8.0) * qCa;
        double qpa = (dt3 / 6.0) * qCa;
        double qvv = (dt3 / 3.0) * qCa;
        double qva = (dt2 / 2.0) * qCa;
        double qaa = dt * qCa;

        for (int axis = 0; axis < 3; axis++)
        {
            int ip = axis;
            int iv = 3 + axis;
            int ia = 6 + axis;
            s.P[(ip * 9) + ip] += qpp + 1e-9;
            s.P[(ip * 9) + iv] += qpv;
            s.P[(iv * 9) + ip] += qpv;
            s.P[(ip * 9) + ia] += qpa;
            s.P[(ia * 9) + ip] += qpa;
            s.P[(iv * 9) + iv] += qvv + 1e-9;
            s.P[(iv * 9) + ia] += qva;
            s.P[(ia * 9) + iv] += qva;
            s.P[(ia * 9) + ia] += qaa + 1e-9;
        }

        Symmetrize9(ref s.P);
    }

    private static double UpdatePositionJoseph(ref ImmFilterState s, Vec3d zCart, in Span9Cov rCart)
    {
        // H = [I_3, 0, 0]
        Span<double> nu = [zCart.X - s.X[0], zCart.Y - s.X[1], zCart.Z - s.X[2]];
        Span<double> sMat = stackalloc double[9];
        for (int r = 0; r < 3; r++)
        {
            for (int c = 0; c < 3; c++)
            {
                sMat[(r * 3) + c] = s.P[(r * 9) + c] + rCart.M[(r * 3) + c];
            }
        }

        Span<double> sInv = stackalloc double[9];
        if (!InvertSym3x3(sMat, sInv, out double logDetS))
        {
            return -1e6;
        }

        // Mahalanobis d^2 = nu^T * S^-1 * nu
        double d2 = 0.0;
        for (int r = 0; r < 3; r++)
        {
            double rowSum = 0.0;
            for (int c = 0; c < 3; c++)
            {
                rowSum += sInv[(r * 3) + c] * nu[c];
            }

            d2 += nu[r] * rowSum;
        }

        double logLik = -0.5 * ((3.0 * Math.Log(2.0 * Math.PI)) + logDetS + Math.Max(0.0, d2));

        // K = P * H^T * S^-1 (9 x 3)
        Span<double> kGain = stackalloc double[27];
        for (int r = 0; r < 9; r++)
        {
            for (int c = 0; c < 3; c++)
            {
                double sum = 0.0;
                for (int m = 0; m < 3; m++)
                {
                    sum += s.P[(r * 9) + m] * sInv[(m * 3) + c];
                }

                kGain[(r * 3) + c] = sum;
            }
        }

        // x += K * nu
        for (int r = 0; r < 9; r++)
        {
            s.X[r] += (kGain[(r * 3) + 0] * nu[0]) +
                      (kGain[(r * 3) + 1] * nu[1]) +
                      (kGain[(r * 3) + 2] * nu[2]);
        }

        // Joseph form: P = (I - K H) P (I - K H)^T + K R K^T
        Span<double> iKh = stackalloc double[81];
        iKh.Clear();
        for (int i = 0; i < 9; i++)
        {
            iKh[(i * 9) + i] = 1.0;
        }

        for (int r = 0; r < 9; r++)
        {
            for (int c = 0; c < 3; c++)
            {
                iKh[(r * 9) + c] -= kGain[(r * 3) + c];
            }
        }

        TransformCovarianceFpfT(ref s.P, iKh);

        // Add K * R * K^T
        Span<double> kr = stackalloc double[27];
        for (int r = 0; r < 9; r++)
        {
            for (int c = 0; c < 3; c++)
            {
                double sum = 0.0;
                for (int m = 0; m < 3; m++)
                {
                    sum += kGain[(r * 3) + m] * rCart.M[(m * 3) + c];
                }

                kr[(r * 3) + c] = sum;
            }
        }

        for (int r = 0; r < 9; r++)
        {
            for (int c = r; c < 9; c++)
            {
                double sum = 0.0;
                for (int m = 0; m < 3; m++)
                {
                    sum += kr[(r * 3) + m] * kGain[(c * 3) + m];
                }

                double val = s.P[(r * 9) + c] + sum;
                s.P[(r * 9) + c] = val;
                s.P[(c * 9) + r] = val;
            }
        }

        Symmetrize9(ref s.P);
        return logLik;
    }

    private static double UpdateScalarPositionJoseph(ref ImmFilterState s, Vec3d losUnit, double zProjWorld, double rScalar)
    {
        Span<double> h = [losUnit.X, losUnit.Y, losUnit.Z, 0, 0, 0, 0, 0, 0];
        double predProj = (losUnit.X * s.X[0]) + (losUnit.Y * s.X[1]) + (losUnit.Z * s.X[2]);
        double nu = zProjWorld - predProj;

        Span<double> phT = stackalloc double[9];
        double sScalar = rScalar;
        for (int r = 0; r < 9; r++)
        {
            double sum = (s.P[(r * 9) + 0] * losUnit.X) +
                         (s.P[(r * 9) + 1] * losUnit.Y) +
                         (s.P[(r * 9) + 2] * losUnit.Z);
            phT[r] = sum;
            sScalar += h[r] * sum;
        }

        if (sScalar <= 1e-12)
        {
            return -1e6;
        }

        Span<double> kGain = stackalloc double[9];
        double invS = 1.0 / sScalar;
        for (int r = 0; r < 9; r++)
        {
            kGain[r] = phT[r] * invS;
            s.X[r] += kGain[r] * nu;
        }

        Span<double> iKh = stackalloc double[81];
        for (int r = 0; r < 9; r++)
        {
            for (int c = 0; c < 9; c++)
            {
                iKh[(r * 9) + c] = (r == c ? 1.0 : 0.0) - (kGain[r] * h[c]);
            }
        }

        TransformCovarianceFpfT(ref s.P, iKh);
        for (int r = 0; r < 9; r++)
        {
            for (int c = r; c < 9; c++)
            {
                double val = s.P[(r * 9) + c] + (kGain[r] * rScalar * kGain[c]);
                s.P[(r * 9) + c] = val;
                s.P[(c * 9) + r] = val;
            }
        }

        Symmetrize9(ref s.P);
        return -0.5 * (Math.Log(2.0 * Math.PI * sScalar) + ((nu * nu) * invS));
    }

    private static void UpdateDopplerJoseph(ref ImmFilterState s, Vec3d losUnit, double zDopWorld, double rScalar)
    {
        // H = [0,0,0, u_x, u_y, u_z, 0,0,0]
        Span<double> h = [0, 0, 0, losUnit.X, losUnit.Y, losUnit.Z, 0, 0, 0];
        double predDop = (losUnit.X * s.X[3]) + (losUnit.Y * s.X[4]) + (losUnit.Z * s.X[5]);
        double nu = zDopWorld - predDop;

        Span<double> phT = stackalloc double[9];
        double sScalar = rScalar;
        for (int r = 0; r < 9; r++)
        {
            double sum = (s.P[(r * 9) + 3] * losUnit.X) +
                         (s.P[(r * 9) + 4] * losUnit.Y) +
                         (s.P[(r * 9) + 5] * losUnit.Z);
            phT[r] = sum;
            sScalar += h[r] * sum;
        }

        if (sScalar <= 1e-12)
        {
            return;
        }

        Span<double> kGain = stackalloc double[9];
        double invS = 1.0 / sScalar;
        for (int r = 0; r < 9; r++)
        {
            kGain[r] = phT[r] * invS;
            s.X[r] += kGain[r] * nu;
        }

        Span<double> iKh = stackalloc double[81];
        for (int r = 0; r < 9; r++)
        {
            for (int c = 0; c < 9; c++)
            {
                iKh[(r * 9) + c] = (r == c ? 1.0 : 0.0) - (kGain[r] * h[c]);
            }
        }

        TransformCovarianceFpfT(ref s.P, iKh);
        for (int r = 0; r < 9; r++)
        {
            for (int c = r; c < 9; c++)
            {
                double val = s.P[(r * 9) + c] + (kGain[r] * rScalar * kGain[c]);
                s.P[(r * 9) + c] = val;
                s.P[(c * 9) + r] = val;
            }
        }

        Symmetrize9(ref s.P);
    }

    private static void UpdateModeProbabilities(ref TrackSlot trk, double logLikCv, double logLikCa, in ImmModelParams imm)
    {
        double c0 = Math.Max(1e-12, trk.ModeProbCv);
        double c1 = Math.Max(1e-12, trk.ModeProbCa);
        double lp0 = Math.Log(c0) + logLikCv;
        double lp1 = Math.Log(c1) + logLikCa;
        double maxLp = Math.Max(lp0, lp1);

        double w0 = Math.Exp(lp0 - maxLp);
        double w1 = Math.Exp(lp1 - maxLp);
        double sum = w0 + w1;
        double mu0 = sum > 0.0 ? Math.Clamp(w0 / sum, 0.01, 0.99) : 0.5;
        trk.ModeProbCv = mu0;
        trk.ModeProbCa = 1.0 - mu0;
    }

    private static double ComputeMahalanobisDistanceSq(
        in TrackSlot trk,
        in RfDetection det,
        Vec3d sensorPosM,
        Vec3d sensorVelMps,
        double sensorCenterFreqHz,
        in TrackerConfig config)
    {
        bool hasAz = (det.Mask & MeasurementMask.Azimuth) != 0;
        bool hasEl = (det.Mask & MeasurementMask.Elevation) != 0;
        bool hasAngles = hasAz && hasEl;
        bool hasRange = (det.Mask & MeasurementMask.Range) != 0;
        bool hasDoppler = (det.Mask & MeasurementMask.Doppler) != 0;

        if (!hasAz && !hasEl && !hasRange &&
            (!hasDoppler || config.Kind == RadarTrackerKind.RawBlip))
        {
            // RawBlip has no velocity state, so a Doppler-only return carries no plotted position
            // and cannot be associated. Doppler is likewise excluded from RawBlip gating below.
            return double.PositiveInfinity;
        }

        GetCombinedState(in trk, out Vec3d predPos, out Vec3d predVel, out _);
        double d2Total = 0.0;

        if (hasRange && hasAngles)
        {
            double range = Math.Max(1.0, det.RangeM);
            double rangeSigma = Math.Max(0.5, det.RangeSigmaM);
            double angleSigma = Math.Max(1e-4, det.AngleSigmaRad);
            SphericalToCartesian(sensorPosM, range, det.AzRad, det.ElRad, out Vec3d zCart, out _);
            BuildSphericalCovariance(range, det.AzRad, det.ElRad, rangeSigma, angleSigma, out Span9Cov rCart);

            Span<double> nu = [zCart.X - predPos.X, zCart.Y - predPos.Y, zCart.Z - predPos.Z];
            Span<double> sMat = stackalloc double[9];
            FillCombinedPosCov3x3(in trk, predPos, sMat);
            for (int i = 0; i < 9; i++)
            {
                sMat[i] += rCart.M[i];
            }

            Span<double> sInv = stackalloc double[9];
            if (!InvertSym3x3(sMat, sInv, out _))
            {
                return double.PositiveInfinity;
            }

            double d2 = 0.0;
            for (int r = 0; r < 3; r++)
            {
                double rowSum = 0.0;
                for (int c = 0; c < 3; c++)
                {
                    rowSum += sInv[(r * 3) + c] * nu[c];
                }

                d2 += nu[r] * rowSum;
            }

            d2Total += Math.Max(0.0, d2);
        }
        else if (hasAngles)
        {
            // Angle-only Mahalanobis distance in (az, el) over full 2x2 P_ang + R_ang (including cos(el) and mode spread)
            Vec3d rel = VecSub(predPos, sensorPosM);
            double horizSq = (rel.X * rel.X) + (rel.Y * rel.Y);
            double rPred = Math.Max(1.0, Math.Sqrt(horizSq + (rel.Z * rel.Z)));
            double horiz = Math.Sqrt(horizSq);
            double predAz = Math.Atan2(rel.Y, rel.X);
            double predEl = Math.Atan2(rel.Z, horiz);
            double dAz = WrapAnglePi(det.AzRad - predAz);
            double dEl = det.ElRad - predEl;

            double cosAz = Math.Cos(predAz);
            double sinAz = Math.Sin(predAz);
            double cosEl = Math.Cos(predEl);
            double sinEl = Math.Sin(predEl);
            double invR = 1.0 / rPred;
            double invRCosEl = 1.0 / Math.Max(1.0, rPred * Math.Abs(cosEl));

            Span<double> hAz = [-sinAz * invRCosEl, cosAz * invRCosEl, 0.0];
            Span<double> hEl = [-sinEl * cosAz * invR, -sinEl * sinAz * invR, cosEl * invR];

            Span<double> pPos = stackalloc double[9];
            FillCombinedPosCov3x3(in trk, predPos, pPos);

            double measVar = Math.Max(1e-4, det.AngleSigmaRad);
            measVar *= measVar;
            double s00 = measVar;
            double s01 = 0.0;
            double s11 = measVar;
            for (int r = 0; r < 3; r++)
            {
                double pAz = 0.0;
                double pEl = 0.0;
                for (int c = 0; c < 3; c++)
                {
                    double p = pPos[(r * 3) + c];
                    pAz += p * hAz[c];
                    pEl += p * hEl[c];
                }

                s00 += hAz[r] * pAz;
                s01 += hAz[r] * pEl;
                s11 += hEl[r] * pEl;
            }

            double det2 = (s00 * s11) - (s01 * s01);
            if (!double.IsFinite(det2) || det2 <= 1e-24)
            {
                return double.PositiveInfinity;
            }

            double invDet2 = 1.0 / det2;
            double d2 = (((s11 * dAz) - (s01 * dEl)) * dAz + ((-s01 * dAz) + (s00 * dEl)) * dEl) * invDet2;
            d2Total += Math.Max(0.0, d2);
        }
        else
        {
            Span<double> pPos = stackalloc double[9];
            FillCombinedPosCov3x3(in trk, predPos, pPos);
            Vec3d rel = VecSub(predPos, sensorPosM);
            double horizSq = (rel.X * rel.X) + (rel.Y * rel.Y);
            double rPred = Math.Max(1.0, Math.Sqrt(horizSq + (rel.Z * rel.Z)));
            double horiz = Math.Sqrt(horizSq);
            double predAz = Math.Atan2(rel.Y, rel.X);
            double predEl = Math.Atan2(rel.Z, horiz);

            if (hasRange)
            {
                Vec3d losUnit = SimMath.SafeNormalize(rel);
                Span<double> u = [losUnit.X, losUnit.Y, losUnit.Z];
                double pProj = ProjectQuad3x3(pPos, u);
                double rSigma = Math.Max(0.5, det.RangeSigmaM);
                double dr = Math.Max(1.0, det.RangeM) - Math.Sqrt(VecLengthSq(rel));
                d2Total += (dr * dr) / Math.Max(1e-12, pProj + (rSigma * rSigma));
            }

            if (hasAz)
            {
                double invRCosEl = 1.0 / Math.Max(1.0, rPred * Math.Abs(Math.Cos(predEl)));
                Span<double> hAz = [-Math.Sin(predAz) * invRCosEl, Math.Cos(predAz) * invRCosEl, 0.0];
                double pAz = ProjectQuad3x3(pPos, hAz);
                double angSigma = Math.Max(1e-4, det.AngleSigmaRad);
                double dAz = WrapAnglePi(det.AzRad - predAz);
                d2Total += (dAz * dAz) / Math.Max(1e-24, pAz + (angSigma * angSigma));
            }

            if (hasEl)
            {
                double invR = 1.0 / rPred;
                double sinEl = Math.Sin(predEl);
                double cosEl = Math.Cos(predEl);
                Span<double> hEl = [-sinEl * Math.Cos(predAz) * invR, -sinEl * Math.Sin(predAz) * invR, cosEl * invR];
                double pEl = ProjectQuad3x3(pPos, hEl);
                double angSigma = Math.Max(1e-4, det.AngleSigmaRad);
                double dEl = det.ElRad - predEl;
                d2Total += (dEl * dEl) / Math.Max(1e-24, pEl + (angSigma * angSigma));
            }
        }

        if (hasDoppler && config.Kind != RadarTrackerKind.RawBlip)
        {
            Vec3d losUnit = SimMath.SafeNormalize(VecSub(predPos, sensorPosM));
            double lambda = RfMath.SpeedOfLightMps / GetEffectiveFrequencyHz(in det, sensorCenterFreqHz);
            double vrMeas = -0.5 * det.DopplerHz * lambda;
            double vrPred = VecDot(VecSub(predVel, sensorVelMps), losUnit);
            double vrSigma = Math.Max(0.25, 0.5 * det.DopplerSigmaHz * lambda);
            Span<double> pVel = stackalloc double[9];
            FillCombinedVelCov3x3(in trk, predVel, pVel);
            Span<double> u = [losUnit.X, losUnit.Y, losUnit.Z];
            double pVelProj = ProjectQuad3x3(pVel, u);

            double dvr = vrMeas - vrPred;
            d2Total += (dvr * dvr) / Math.Max(1e-12, pVelProj + (vrSigma * vrSigma));
        }

        return d2Total;
    }

    private static double ProjectQuad3x3(ReadOnlySpan<double> mat3x3, ReadOnlySpan<double> v)
    {
        double sum = 0.0;
        for (int r = 0; r < 3; r++)
        {
            double row = 0.0;
            for (int c = 0; c < 3; c++)
            {
                row += mat3x3[(r * 3) + c] * v[c];
            }

            sum += v[r] * row;
        }

        return sum;
    }

    private static void FillCombinedVelCov3x3(in TrackSlot trk, Vec3d predVel, Span<double> dst3x3)
    {
        for (int r = 0; r < 3; r++)
        {
            double predR = r == 0 ? predVel.X : (r == 1 ? predVel.Y : predVel.Z);
            double dr0 = trk.CvState.X[3 + r] - predR;
            double dr1 = trk.CaState.X[3 + r] - predR;
            for (int c = 0; c < 3; c++)
            {
                double predC = c == 0 ? predVel.X : (c == 1 ? predVel.Y : predVel.Z);
                double dc0 = trk.CvState.X[3 + c] - predC;
                double dc1 = trk.CaState.X[3 + c] - predC;
                dst3x3[(r * 3) + c] = (trk.ModeProbCv * (trk.CvState.P[((3 + r) * 9) + (3 + c)] + (dr0 * dc0))) +
                                      (trk.ModeProbCa * (trk.CaState.P[((3 + r) * 9) + (3 + c)] + (dr1 * dc1)));
            }
        }
    }

    private static void FillCombinedPosCov3x3(in TrackSlot trk, Vec3d predPos, Span<double> dst3x3)
    {
        for (int r = 0; r < 3; r++)
        {
            double predR = r == 0 ? predPos.X : (r == 1 ? predPos.Y : predPos.Z);
            double dr0 = trk.CvState.X[r] - predR;
            double dr1 = trk.CaState.X[r] - predR;
            for (int c = 0; c < 3; c++)
            {
                double predC = c == 0 ? predPos.X : (c == 1 ? predPos.Y : predPos.Z);
                double dc0 = trk.CvState.X[c] - predC;
                double dc1 = trk.CaState.X[c] - predC;
                dst3x3[(r * 3) + c] = (trk.ModeProbCv * (trk.CvState.P[(r * 9) + c] + (dr0 * dc0))) +
                                      (trk.ModeProbCa * (trk.CaState.P[(r * 9) + c] + (dr1 * dc1)));
            }
        }
    }

    private static void InitModeState(
        ref ImmFilterState s,
        Vec3d posCart,
        Vec3d velInit,
        in Span9Cov rPos,
        double velSigma,
        double accelSigma)
    {
        s = default;
        s.X[0] = posCart.X;
        s.X[1] = posCart.Y;
        s.X[2] = posCart.Z;
        s.X[3] = velInit.X;
        s.X[4] = velInit.Y;
        s.X[5] = velInit.Z;

        for (int r = 0; r < 3; r++)
        {
            for (int c = 0; c < 3; c++)
            {
                s.P[(r * 9) + c] = rPos.M[(r * 3) + c];
            }
        }

        double vVar = velSigma * velSigma;
        double aVar = accelSigma * accelSigma;
        s.P[(3 * 9) + 3] = vVar;
        s.P[(4 * 9) + 4] = vVar;
        s.P[(5 * 9) + 5] = vVar;
        s.P[(6 * 9) + 6] = aVar;
        s.P[(7 * 9) + 7] = aVar;
        s.P[(8 * 9) + 8] = aVar;
    }

    private static void GetCombinedState(in TrackSlot trk, out Vec3d p, out Vec3d v, out Vec3d a)
    {
        double w0 = trk.ModeProbCv;
        double w1 = trk.ModeProbCa;
        p = new Vec3d(
            (w0 * trk.CvState.X[0]) + (w1 * trk.CaState.X[0]),
            (w0 * trk.CvState.X[1]) + (w1 * trk.CaState.X[1]),
            (w0 * trk.CvState.X[2]) + (w1 * trk.CaState.X[2]));
        v = new Vec3d(
            (w0 * trk.CvState.X[3]) + (w1 * trk.CaState.X[3]),
            (w0 * trk.CvState.X[4]) + (w1 * trk.CaState.X[4]),
            (w0 * trk.CvState.X[5]) + (w1 * trk.CaState.X[5]));
        a = new Vec3d(
            (w0 * trk.CvState.X[6]) + (w1 * trk.CaState.X[6]),
            (w0 * trk.CvState.X[7]) + (w1 * trk.CaState.X[7]),
            (w0 * trk.CvState.X[8]) + (w1 * trk.CaState.X[8]));
    }

    private static void SphericalToCartesian(Vec3d sensorPosM, double rangeM, double azRad, double elRad, out Vec3d posCart, out Vec3d losUnit)
    {
        double cosEl = Math.Cos(elRad);
        double sinEl = Math.Sin(elRad);
        double cosAz = Math.Cos(azRad);
        double sinAz = Math.Sin(azRad);
        losUnit = new Vec3d(cosEl * cosAz, cosEl * sinAz, sinEl);
        posCart = VecAdd(sensorPosM, VecScale(losUnit, rangeM));
    }

    private static void BuildSphericalCovariance(double r, double az, double el, double sigmaR, double sigmaTheta, out Span9Cov rCart)
    {
        double cosEl = Math.Cos(el);
        double sinEl = Math.Sin(el);
        double cosAz = Math.Cos(az);
        double sinAz = Math.Sin(az);

        // J = d(x,y,z)/d(r, az, el)
        Span<double> j =
        [
            cosEl * cosAz, -r * cosEl * sinAz, -r * sinEl * cosAz,
            cosEl * sinAz,  r * cosEl * cosAz, -r * sinEl * sinAz,
            sinEl,          0.0,                r * cosEl,
        ];

        double varR = sigmaR * sigmaR;
        double varAz = sigmaTheta * sigmaTheta;
        double varEl = sigmaTheta * sigmaTheta;

        rCart = default;
        for (int row = 0; row < 3; row++)
        {
            for (int col = row; col < 3; col++)
            {
                double val = (j[(row * 3) + 0] * varR * j[(col * 3) + 0]) +
                             (j[(row * 3) + 1] * varAz * j[(col * 3) + 1]) +
                             (j[(row * 3) + 2] * varEl * j[(col * 3) + 2]);
                if (row == col)
                {
                    val += 1e-6;
                }

                rCart.M[(row * 3) + col] = val;
                rCart.M[(col * 3) + row] = val;
            }
        }
    }

    private static void TransformCovarianceFpfT(ref CovMatrix9 p, ReadOnlySpan<double> f)
    {
        Span<double> fp = stackalloc double[81];
        for (int r = 0; r < 9; r++)
        {
            for (int c = 0; c < 9; c++)
            {
                double sum = 0.0;
                for (int m = 0; m < 9; m++)
                {
                    sum += f[(r * 9) + m] * p[(m * 9) + c];
                }

                fp[(r * 9) + c] = sum;
            }
        }

        for (int r = 0; r < 9; r++)
        {
            for (int c = r; c < 9; c++)
            {
                double sum = 0.0;
                for (int m = 0; m < 9; m++)
                {
                    sum += fp[(r * 9) + m] * f[(c * 9) + m];
                }

                p[(r * 9) + c] = sum;
                p[(c * 9) + r] = sum;
            }
        }
    }

    private static void Symmetrize9(ref CovMatrix9 p)
    {
        for (int r = 0; r < 9; r++)
        {
            for (int c = r + 1; c < 9; c++)
            {
                double avg = 0.5 * (p[(r * 9) + c] + p[(c * 9) + r]);
                p[(r * 9) + c] = avg;
                p[(c * 9) + r] = avg;
            }
        }
    }

    private static bool InvertSym3x3(ReadOnlySpan<double> a, Span<double> inv, out double logDet)
    {
        double a00 = a[0], a01 = a[1], a02 = a[2];
        double a11 = a[4], a12 = a[5];
        double a22 = a[8];

        double c00 = (a11 * a22) - (a12 * a12);
        double c01 = (a12 * a02) - (a01 * a22);
        double c02 = (a01 * a12) - (a11 * a02);
        double det = (a00 * c00) + (a01 * c01) + (a02 * c02);
        if (!double.IsFinite(det) || det <= 1e-18)
        {
            inv.Clear();
            logDet = 0.0;
            return false;
        }

        double invDet = 1.0 / det;
        double c11 = (a00 * a22) - (a02 * a02);
        double c12 = (a01 * a02) - (a00 * a12);
        double c22 = (a00 * a11) - (a01 * a01);

        inv[0] = c00 * invDet;
        inv[1] = c01 * invDet;
        inv[2] = c02 * invDet;
        inv[3] = c01 * invDet;
        inv[4] = c11 * invDet;
        inv[5] = c12 * invDet;
        inv[6] = c02 * invDet;
        inv[7] = c12 * invDet;
        inv[8] = c22 * invDet;
        logDet = Math.Log(det);
        return true;
    }

    private static double GetEffectiveFrequencyHz(in RfDetection det, double sensorCenterFreqHz)
    {
        // Use the carrier actually measured by the receiver first (e.g. 9.5 GHz MPRF,
        // 125 MHz Freya, 560 MHz Wuerzburg), then the sensor's tuned center. Band-center
        // constants are only a last-resort fallback for legacy detections with neither.
        if (det.CenterFrequencyHz > 0.0)
        {
            return det.CenterFrequencyHz;
        }

        if (sensorCenterFreqHz > 0.0)
        {
            return sensorCenterFreqHz;
        }

        return det.Band switch
        {
            RfBand.Vhf => 150e6,
            RfBand.Uhf => 450e6,
            RfBand.L => 1.3e9,
            RfBand.S => 3.0e9,
            RfBand.C => 5.5e9,
            RfBand.X => 10.0e9,
            RfBand.Ku => 15.0e9,
            RfBand.K => 22.0e9,
            RfBand.Ka => 35.0e9,
            RfBand.W => 94.0e9,
            _ => 10.0e9,
        };
    }

    private static double VecDot(Vec3d a, Vec3d b) => (a.X * b.X) + (a.Y * b.Y) + (a.Z * b.Z);
    private static Vec3d VecAdd(Vec3d a, Vec3d b) => new(a.X + b.X, a.Y + b.Y, a.Z + b.Z);
    private static Vec3d VecSub(Vec3d a, Vec3d b) => new(a.X - b.X, a.Y - b.Y, a.Z - b.Z);
    private static Vec3d VecScale(Vec3d a, double s) => new(a.X * s, a.Y * s, a.Z * s);
    private static double VecLengthSq(Vec3d a) => (a.X * a.X) + (a.Y * a.Y) + (a.Z * a.Z);

    /// <summary>
    /// Global gated nearest-neighbour assignment: minimum total Mahalanobis cost among
    /// maximum-cardinality matchings of the gated bipartite graph. The graph is decomposed
    /// into connected components so the exact solver only touches local matrices. Components
    /// with at most 32 tracks and 32 detections use a rectangular Hungarian solver
    /// (real detections + one miss column per track, miss cost GateGamma + 1); larger
    /// components fall back to the deterministic legacy greedy pass restricted to that
    /// component. No heap allocation and no recursion.
    /// </summary>
    private static void AssignGnn(
        ReadOnlySpan<TrackSlot> tracks,
        ReadOnlySpan<CcmOutcome> outcomes,
        Vec3d sensorPosM,
        Vec3d sensorVelMps,
        double sensorCenterFreqHz,
        in TrackerConfig config,
        Span<int> trackToOutcome,
        Span<int> assignedOutcomes)
    {
        int nTracks = tracks.Length;
        int nOutcomes = outcomes.Length;

        // Live component traversal scratch: 32 + 1024 + 128 = 1,184 bytes.
        Span<ulong> visitedTracks = stackalloc ulong[TrackVisitedWordCount];
        visitedTracks.Clear();
        Span<int> componentTracks = stackalloc int[MaxTracks];
        Span<int> componentDetections = stackalloc int[ExactComponentMaxDetections];

        for (int start = 0; start < nTracks; start++)
        {
            if (tracks[start].State == TrackLifecycleState.Dropped || IsTrackVisited(visitedTracks, start))
            {
                continue;
            }

            int componentTrackCount = 1;
            int componentDetectionCount = 0;
            bool oversized = false;
            componentTracks[0] = start;
            MarkTrackVisited(visitedTracks, start);

            // Breadth-first discovery of the component's live tracks and currently
            // unassigned accepted detections connected by at least one gated edge.
            for (int head = 0; head < componentTrackCount; head++)
            {
                int trackIndex = componentTracks[head];
                for (int outcomeIndex = 0; outcomeIndex < nOutcomes; outcomeIndex++)
                {
                    if (!outcomes[outcomeIndex].Accepted || IsAssignedOutcome(assignedOutcomes, outcomeIndex))
                    {
                        continue;
                    }

                    RfDetection detection = outcomes[outcomeIndex].Detection;
                    double d2 = ComputeMahalanobisDistanceSq(
                        in tracks[trackIndex],
                        in detection,
                        sensorPosM,
                        sensorVelMps,
                        sensorCenterFreqHz,
                        in config);
                    if (!(d2 <= config.GateGamma))
                    {
                        continue;
                    }

                    if (!oversized)
                    {
                        bool alreadyListed = false;
                        for (int d = 0; d < componentDetectionCount; d++)
                        {
                            if (componentDetections[d] == outcomeIndex)
                            {
                                alreadyListed = true;
                                break;
                            }
                        }

                        if (!alreadyListed)
                        {
                            if (componentDetectionCount < ExactComponentMaxDetections)
                            {
                                componentDetections[componentDetectionCount++] = outcomeIndex;
                            }
                            else
                            {
                                // More than 32 connected detections: the exact matrix is
                                // no longer used. The first 32 entries are not needed by
                                // the greedy fallback, which rescans accepted outcomes.
                                oversized = true;
                            }
                        }
                    }

                    for (int neighbour = 0; neighbour < nTracks; neighbour++)
                    {
                        if (tracks[neighbour].State == TrackLifecycleState.Dropped ||
                            IsTrackVisited(visitedTracks, neighbour))
                        {
                            continue;
                        }

                        double neighbourD2 = ComputeMahalanobisDistanceSq(
                            in tracks[neighbour],
                            in detection,
                            sensorPosM,
                            sensorVelMps,
                            sensorCenterFreqHz,
                            in config);
                        if (neighbourD2 <= config.GateGamma)
                        {
                            MarkTrackVisited(visitedTracks, neighbour);
                            componentTracks[componentTrackCount++] = neighbour;
                        }
                    }
                }
            }

            if (componentDetectionCount == 0)
            {
                continue;
            }

            SortSmallAscending(componentTracks[..componentTrackCount]);
            if (oversized || componentTrackCount > ExactComponentMaxTracks)
            {
                AssignComponentGreedy(
                    tracks,
                    outcomes,
                    componentTracks[..componentTrackCount],
                    sensorPosM,
                    sensorVelMps,
                    sensorCenterFreqHz,
                    in config,
                    trackToOutcome,
                    assignedOutcomes);
                continue;
            }

            SortSmallAscending(componentDetections[..componentDetectionCount]);
            SolveExactComponent(
                tracks,
                outcomes,
                componentTracks[..componentTrackCount],
                componentDetections[..componentDetectionCount],
                sensorPosM,
                sensorVelMps,
                sensorCenterFreqHz,
                in config,
                trackToOutcome,
                assignedOutcomes);
        }
    }

    private static void AssignComponentGreedy(
        ReadOnlySpan<TrackSlot> tracks,
        ReadOnlySpan<CcmOutcome> outcomes,
        ReadOnlySpan<int> componentTracks,
        Vec3d sensorPosM,
        Vec3d sensorVelMps,
        double sensorCenterFreqHz,
        in TrackerConfig config,
        Span<int> trackToOutcome,
        Span<int> assignedOutcomes)
    {
        // Deterministic fallback for connected components above the exact-solver bound:
        // the pre-existing iterative GNN (lowest gated cost; strict comparison ties by
        // lowest track index, then lowest outcome index), restricted to this component.
        while (true)
        {
            double bestCost = double.PositiveInfinity;
            int bestTrack = -1;
            int bestOutcome = -1;
            for (int t = 0; t < componentTracks.Length; t++)
            {
                int trackIndex = componentTracks[t];
                if (trackToOutcome[trackIndex] >= 0)
                {
                    continue;
                }

                for (int outcomeIndex = 0; outcomeIndex < outcomes.Length; outcomeIndex++)
                {
                    if (!outcomes[outcomeIndex].Accepted || IsAssignedOutcome(assignedOutcomes, outcomeIndex))
                    {
                        continue;
                    }

                    RfDetection detection = outcomes[outcomeIndex].Detection;
                    double d2 = ComputeMahalanobisDistanceSq(
                        in tracks[trackIndex],
                        in detection,
                        sensorPosM,
                        sensorVelMps,
                        sensorCenterFreqHz,
                        in config);
                    if (d2 <= config.GateGamma && d2 < bestCost)
                    {
                        bestCost = d2;
                        bestTrack = trackIndex;
                        bestOutcome = outcomeIndex;
                    }
                }
            }

            if (bestTrack < 0)
            {
                return;
            }

            trackToOutcome[bestTrack] = bestOutcome;
            MarkAssignedOutcome(assignedOutcomes, bestOutcome);
        }
    }

    private static void SolveExactComponent(
        ReadOnlySpan<TrackSlot> tracks,
        ReadOnlySpan<CcmOutcome> outcomes,
        ReadOnlySpan<int> componentTracks,
        ReadOnlySpan<int> componentDetections,
        Vec3d sensorPosM,
        Vec3d sensorVelMps,
        double sensorCenterFreqHz,
        in TrackerConfig config,
        Span<int> trackToOutcome,
        Span<int> assignedOutcomes)
    {
        // Rectangular assignment: rows = connected tracks (<=32); columns = real
        // connected detections (<=32) followed by one miss column per row. Every row is
        // assigned one column. Missing a gated detection costs exactly GateGamma + 1,
        // strictly more than any feasible edge cost in [0, GateGamma], so minimizing total
        // cost first maximizes matched cardinality and then minimizes the sum of d^2.
        int rowCount = componentTracks.Length;
        int detectionCount = componentDetections.Length;
        int columnCount = detectionCount + rowCount;
        const double ForbiddenCost = double.PositiveInfinity;
        double missCost = config.GateGamma + 1.0;

        // Exact-solver stack: cost 8192 + u 264 + v 520 + p 260 + way 260 + minv 520 + used 65
        // = 10,081 bytes at the maximum 32 x 64 problem. With Step's 3,072 bytes and the
        // 1,184-byte traversal frame the peak is 14,337 bytes, below 16 KiB.
        Span<double> cost = stackalloc double[ExactComponentMaxTracks * ExactComponentMaxDetections];
        for (int r = 0; r < rowCount; r++)
        {
            int trackIndex = componentTracks[r];
            for (int c = 0; c < detectionCount; c++)
            {
                RfDetection detection = outcomes[componentDetections[c]].Detection;
                double d2 = ComputeMahalanobisDistanceSq(
                    in tracks[trackIndex],
                    in detection,
                    sensorPosM,
                    sensorVelMps,
                    sensorCenterFreqHz,
                    in config);
                cost[(r * detectionCount) + c] = d2 <= config.GateGamma ? d2 : ForbiddenCost;
            }
        }

        Span<double> u = stackalloc double[rowCount + 1];
        Span<double> v = stackalloc double[columnCount + 1];
        Span<int> p = stackalloc int[columnCount + 1];
        Span<int> way = stackalloc int[columnCount + 1];
        Span<double> minv = stackalloc double[columnCount + 1];
        Span<byte> used = stackalloc byte[columnCount + 1];
        u.Clear();
        v.Clear();
        p.Clear();
        way.Clear();

        // Hungarian / Kuhn-Munkres with dual potentials. Rows and real columns are in
        // ascending original index order; strict < comparisons make tie handling deterministic.
        for (int row = 1; row <= rowCount; row++)
        {
            p[0] = row;
            int j0 = 0;
            minv.Fill(double.PositiveInfinity);
            used.Clear();
            do
            {
                used[j0] = 1;
                int i0 = p[j0];
                double delta = double.PositiveInfinity;
                int j1 = 0;
                for (int j = 1; j <= columnCount; j++)
                {
                    if (used[j] != 0)
                    {
                        continue;
                    }

                    double edgeCost = j <= detectionCount
                        ? cost[((i0 - 1) * detectionCount) + (j - 1)]
                        : missCost;
                    double cur = edgeCost - u[i0] - v[j];
                    if (cur < minv[j])
                    {
                        minv[j] = cur;
                        way[j] = j0;
                    }

                    if (minv[j] < delta)
                    {
                        delta = minv[j];
                        j1 = j;
                    }
                }

                for (int j = 0; j <= columnCount; j++)
                {
                    if (used[j] != 0)
                    {
                        u[p[j]] += delta;
                        v[j] -= delta;
                    }
                    else if (j > 0)
                    {
                        minv[j] -= delta;
                    }
                }

                j0 = j1;
            }
            while (p[j0] != 0);

            do
            {
                int j1 = way[j0];
                p[j0] = p[j1];
                j0 = j1;
            }
            while (j0 != 0);
        }

        for (int j = 1; j <= detectionCount; j++)
        {
            int matchedRow = p[j] - 1;
            if (matchedRow < 0 || matchedRow >= rowCount)
            {
                continue;
            }

            if (!(cost[(matchedRow * detectionCount) + (j - 1)] < ForbiddenCost))
            {
                continue;
            }

            int trackIndex = componentTracks[matchedRow];
            int outcomeIndex = componentDetections[j - 1];
            trackToOutcome[trackIndex] = outcomeIndex;
            MarkAssignedOutcome(assignedOutcomes, outcomeIndex);
        }
    }

    private static bool IsTrackVisited(ReadOnlySpan<ulong> visited, int trackIndex) =>
        (visited[trackIndex >> 6] & (1UL << (trackIndex & 63))) != 0UL;

    private static void MarkTrackVisited(Span<ulong> visited, int trackIndex) =>
        visited[trackIndex >> 6] |= 1UL << (trackIndex & 63);

    private static void SortSmallAscending(Span<int> values)
    {
        for (int i = 1; i < values.Length; i++)
        {
            int value = values[i];
            int j = i - 1;
            while (j >= 0 && values[j] > value)
            {
                values[j + 1] = values[j];
                j--;
            }

            values[j + 1] = value;
        }
    }

    private static int AssignedOutcomeTableSlot(int outcomeIndex) =>
        (int)(((uint)outcomeIndex * 2654435761u) & (uint)AssignedOutcomeTableMask);

    private static bool IsAssignedOutcome(ReadOnlySpan<int> table, int outcomeIndex)
    {
        for (int slot = AssignedOutcomeTableSlot(outcomeIndex); ; slot = (slot + 1) & AssignedOutcomeTableMask)
        {
            int existing = table[slot];
            if (existing < 0)
            {
                return false;
            }

            if (existing == outcomeIndex)
            {
                return true;
            }
        }
    }

    private static void MarkAssignedOutcome(Span<int> table, int outcomeIndex)
    {
        for (int slot = AssignedOutcomeTableSlot(outcomeIndex); ; slot = (slot + 1) & AssignedOutcomeTableMask)
        {
            if (table[slot] < 0)
            {
                table[slot] = outcomeIndex;
                return;
            }
        }
    }

    private static double WrapAnglePi(double rad)
    {
        double wrapped = (rad + Math.PI) % (2.0 * Math.PI);
        if (wrapped < 0.0)
        {
            wrapped += 2.0 * Math.PI;
        }

        return wrapped - Math.PI;
    }

    private static void ValidateStepInputs(
        ReadOnlySpan<TrackSlot> tracks,
        ReadOnlySpan<CcmOutcome> outcomes,
        double currentTimeS,
        Vec3d sensorPosM,
        Vec3d sensorVelMps,
        double sensorCenterFreqHz,
        in TrackerConfig config,
        uint nextTrackId)
    {
        ArgumentOutOfRangeException.ThrowIfZero(nextTrackId);

        if (tracks.Length > MaxTracks)
        {
            throw new ArgumentOutOfRangeException(nameof(tracks));
        }

        if (!double.IsFinite(currentTimeS) ||
            !IsFiniteVec(sensorPosM) ||
            !IsFiniteVec(sensorVelMps) ||
            !double.IsFinite(sensorCenterFreqHz) || sensorCenterFreqHz <= 0.0)
        {
            throw new ArgumentOutOfRangeException(nameof(currentTimeS));
        }

        ValidateConfig(in config);

        for (int i = 0; i < tracks.Length; i++)
        {
            ref readonly TrackSlot trk = ref tracks[i];
            if (trk.State == TrackLifecycleState.Dropped)
            {
                continue;
            }

            if (!double.IsFinite(trk.LastUpdateTimeS) || !double.IsFinite(trk.LastDetectionTimeS) ||
                trk.LastUpdateTimeS > currentTimeS || trk.LastDetectionTimeS > trk.LastUpdateTimeS ||
                !AreModeProbsValid(in trk, config.Kind) ||
                !IsTrackStateFinite(in trk))
            {
                throw new ArgumentOutOfRangeException(nameof(tracks), "Active track contains invalid state, mode probabilities, or timestamps.");
            }
        }

        for (int j = 0; j < outcomes.Length; j++)
        {
            if (!outcomes[j].Accepted)
            {
                continue;
            }

            RfDetection d = outcomes[j].Detection;
            if (!Enum.IsDefined(d.Kind) ||
                !double.IsFinite(d.RangeM) || d.RangeM < 0.0 ||
                !double.IsFinite(d.AzRad) ||
                !double.IsFinite(d.ElRad) ||
                !double.IsFinite(d.CenterFrequencyHz) || d.CenterFrequencyHz < 0.0 ||
                !double.IsFinite(d.DopplerHz) ||
                !double.IsFinite(d.RangeSigmaM) || d.RangeSigmaM < 0.0 ||
                !double.IsFinite(d.AngleSigmaRad) || d.AngleSigmaRad < 0.0 ||
                !double.IsFinite(d.DopplerSigmaHz) || d.DopplerSigmaHz < 0.0)
            {
                throw new ArgumentOutOfRangeException(nameof(outcomes));
            }
        }
    }

    internal static void ValidateConfig(in TrackerConfig config)
    {
        if (!Enum.IsDefined(config.Kind) ||
            config.MaxTracks < 0 || config.MaxTracks > MaxTracks ||
            config.InitM < 1 || config.InitN < config.InitM || config.InitN > 31 ||
            !double.IsFinite(config.CoastThresholdS) || config.CoastThresholdS < 0.0 ||
            !double.IsFinite(config.DropThresholdS) || config.DropThresholdS <= config.CoastThresholdS ||
            !double.IsFinite(config.GateGamma) || config.GateGamma <= 0.0 ||
            !double.IsFinite(config.DefaultAngleRangeM) || config.DefaultAngleRangeM <= 0.0 ||
            !double.IsFinite(config.AccelDecayTauS) || config.AccelDecayTauS <= 0.0 ||
            !double.IsFinite(config.Imm.CvProcessNoiseM2ps3) || config.Imm.CvProcessNoiseM2ps3 <= 0.0 ||
            !double.IsFinite(config.Imm.CaProcessNoiseM2ps5) || config.Imm.CaProcessNoiseM2ps5 <= 0.0 ||
            !double.IsFinite(config.Imm.TransitionCvToCv) || config.Imm.TransitionCvToCv <= 0.0 || config.Imm.TransitionCvToCv >= 1.0 ||
            !double.IsFinite(config.Imm.TransitionCaToCa) || config.Imm.TransitionCaToCa <= 0.0 || config.Imm.TransitionCaToCa >= 1.0 ||
            !double.IsFinite(config.Imm.InitialVelSigmaMps) || config.Imm.InitialVelSigmaMps <= 0.0 ||
            !double.IsFinite(config.Imm.InitialAccelSigmaMps2) || config.Imm.InitialAccelSigmaMps2 <= 0.0)
        {
            throw new ArgumentOutOfRangeException(nameof(config));
        }

        if (config.Kind == RadarTrackerKind.AlphaBeta)
        {
            double alpha = config.ResolveAlphaGain();
            double beta = config.ResolveBetaGain();
            if (!double.IsFinite(alpha) || alpha <= 0.0 || alpha > 1.0 ||
                !double.IsFinite(beta) || beta <= 0.0 || beta > 1.0)
            {
                throw new ArgumentOutOfRangeException(nameof(config));
            }
        }
        else if (config.AlphaGain != 0.0 || config.BetaGain != 0.0)
        {
            // Gains are valid only for the AlphaBeta tier; NaN also satisfies this non-zero check.
            throw new ArgumentOutOfRangeException(nameof(config));
        }
    }

    private static bool IsFiniteVec(Vec3d v) => double.IsFinite(v.X) && double.IsFinite(v.Y) && double.IsFinite(v.Z);

    private static bool AreModeProbsValid(in TrackSlot trk, RadarTrackerKind kind)
    {
        if (!double.IsFinite(trk.ModeProbCv) || !double.IsFinite(trk.ModeProbCa))
        {
            return false;
        }

        if (kind == RadarTrackerKind.ImmKalman)
        {
            return trk.ModeProbCv > 0.0 &&
                trk.ModeProbCa > 0.0 &&
                Math.Abs((trk.ModeProbCv + trk.ModeProbCa) - 1.0) <= 1e-9;
        }

        // Non-IMM tiers keep the single CV-shaped state at weight one and the CA weight at zero.
        return trk.ModeProbCv == 1.0 && trk.ModeProbCa == 0.0;
    }

    private static bool IsTrackStateFinite(in TrackSlot trk)
    {
        for (int i = 0; i < 9; i++)
        {
            if (!double.IsFinite(trk.CvState.X[i]) || !double.IsFinite(trk.CaState.X[i]))
            {
                return false;
            }
        }

        for (int i = 0; i < 81; i++)
        {
            if (!double.IsFinite(trk.CvState.P[i]) || !double.IsFinite(trk.CaState.P[i]))
            {
                return false;
            }
        }

        return true;
    }

#if SIM_INVARIANTS
    internal static void AssertTrackInvariants(in TrackSlot trk, RadarTrackerKind kind)
    {
        bool validModes = kind == RadarTrackerKind.ImmKalman
            ? double.IsFinite(trk.ModeProbCv) && double.IsFinite(trk.ModeProbCa) &&
              trk.ModeProbCv > 0.0 && trk.ModeProbCa > 0.0 &&
              Math.Abs((trk.ModeProbCv + trk.ModeProbCa) - 1.0) <= 1e-9
            : double.IsFinite(trk.ModeProbCv) && double.IsFinite(trk.ModeProbCa) &&
              trk.ModeProbCv == 1.0 && trk.ModeProbCa == 0.0;
        if (!validModes)
        {
            throw new InvalidOperationException("Track mode probabilities violated the tier invariant.");
        }

        if (kind != RadarTrackerKind.ImmKalman)
        {
            for (int axis = 0; axis < 3; axis++)
            {
                if (trk.CvState.X[6 + axis] != 0.0 || trk.CaState.X[6 + axis] != 0.0)
                {
                    throw new InvalidOperationException("Non-IMM tracker acceleration state must be exactly zero.");
                }

                if (kind == RadarTrackerKind.RawBlip &&
                    (trk.CvState.X[3 + axis] != 0.0 || trk.CaState.X[3 + axis] != 0.0))
                {
                    throw new InvalidOperationException("RawBlip tracker velocity state must be exactly zero.");
                }
            }

            for (int i = 0; i < 9; i++)
            {
                if (trk.CaState.X[i] != trk.CvState.X[i])
                {
                    throw new InvalidOperationException("Non-IMM CA state must mirror CV state.");
                }
            }

            for (int i = 0; i < 81; i++)
            {
                if (trk.CaState.P[i] != trk.CvState.P[i])
                {
                    throw new InvalidOperationException("Non-IMM CA covariance must mirror CV covariance.");
                }
            }
        }

        AssertCovariancePd(in trk.CvState.P);
        AssertCovariancePd(in trk.CaState.P);
    }

    private static void AssertCovariancePd(in CovMatrix9 p)
    {
        Span<double> l = stackalloc double[81];
        l.Clear();
        for (int r = 0; r < 9; r++)
        {
            for (int c = 0; c <= r; c++)
            {
                double prc = p[(r * 9) + c];
                double pcr = p[(c * 9) + r];
                if (!double.IsFinite(prc) || !double.IsFinite(pcr) ||
                    Math.Abs(prc - pcr) > 1e-6 * Math.Max(1.0, Math.Abs(prc)))
                {
                    throw new InvalidOperationException("Track covariance matrix is non-finite or asymmetric.");
                }

                double sum = prc;
                for (int k = 0; k < c; k++)
                {
                    sum -= l[(r * 9) + k] * l[(c * 9) + k];
                }

                if (r == c)
                {
                    if (sum <= 0.0)
                    {
                        throw new InvalidOperationException("Track covariance matrix is not positive definite.");
                    }

                    l[(r * 9) + c] = Math.Sqrt(sum);
                }
                else
                {
                    l[(r * 9) + c] = sum / l[(c * 9) + c];
                }
            }
        }
    }
#endif

    [System.Runtime.CompilerServices.InlineArray(9)]
    private struct Double9
    {
        private double _e0;
    }

    private struct Span9Cov
    {
        public Double9 M;
    }
}
