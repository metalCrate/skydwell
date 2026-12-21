using System;
using SimCore.Contracts;

namespace SimCore;

/// <summary>
/// Mutable value-type state for <see cref="ApertureScheduler"/>.
/// </summary>
public struct ApertureState
{
    public double AzimuthLocalRad { get; set; }
    public double ElevationLocalRad { get; set; }
    public byte CurrentBar { get; set; }
    public sbyte AzScanDir { get; set; }
    public double SearchAccumS { get; set; }
    public double TrackAccumS { get; set; }
    public double SttAccumS { get; set; }
    public double BudgetWindowS { get; set; }
    public double UsedDwellSInWindow { get; set; }
    public uint PrfScheduleStep { get; set; }
}

/// <summary>
/// Stage 1: Pure, zero-allocation MSA raster & ESA priority dwell scheduler.
/// </summary>
public static class ApertureScheduler
{
    /// <summary>
    /// Advances the aperture by <paramref name="dt"/> seconds and writes scheduled dwells to <paramref name="outputDwells"/>.
    /// Supports 5-10 Hz search/TWS/SAM updates and 20-50+ Hz STT / active terminal seeker dwells within finite time/T-R budgets.
    /// </summary>
    public static int Step(
        in ApertureConfig config,
        ref ApertureState state,
        ReadOnlySpan<DwellRequest> requests,
        Vec3d platformPosM,
        Quatd platformBodyToWorld,
        double dt,
        Span<ScheduledDwell> outputDwells)
    {
        ValidateConfig(in config);
        ValidateQuaternion(platformBodyToWorld, nameof(platformBodyToWorld));
        if (!double.IsFinite(state.SearchAccumS) || state.SearchAccumS < -1e-12)
        {
            throw new ArgumentOutOfRangeException(nameof(state));
        }

        if (config.Steering == RfSteeringKind.Esa)
        {
            if (state.SearchAccumS < 0.0 || state.SearchAccumS >= 1.0)
            {
                throw new ArgumentOutOfRangeException(nameof(state), "ESA search phase must be in [0, 1).");
            }
        }
        else
        {
            double maxSearchAccum = 1.0 / Math.Max(0.1, config.SearchRateHz);
            if (state.SearchAccumS > maxSearchAccum + 1e-12)
            {
                throw new ArgumentOutOfRangeException(nameof(state), "MSA search accumulator exceeds one search period.");
            }
        }
        if (!double.IsFinite(platformPosM.X) || !double.IsFinite(platformPosM.Y) || !double.IsFinite(platformPosM.Z))
        {
            throw new ArgumentOutOfRangeException(nameof(platformPosM));
        }

        if (!double.IsFinite(dt) || dt <= 0.0)
        {
            throw new ArgumentOutOfRangeException(nameof(dt));
        }

        const int maxRequests = 1024;
        if (requests.Length > maxRequests)
        {
            throw new ArgumentOutOfRangeException(nameof(requests), "Request count exceeds maximum supported dwell queue capacity.");
        }

        for (int i = 0; i < requests.Length; i++)
        {
            ref readonly DwellRequest r = ref requests[i];
            if (!double.IsFinite(r.TargetPosM.X) || !double.IsFinite(r.TargetPosM.Y) || !double.IsFinite(r.TargetPosM.Z) ||
                !double.IsFinite(r.DesiredRateHz) || r.DesiredRateHz < 0.0 ||
                !Enum.IsDefined(r.RequestedMode) ||
                !double.IsFinite(r.AzimuthHalfWidthRad) || r.AzimuthHalfWidthRad < 0.0 || r.AzimuthHalfWidthRad > Math.PI ||
                !double.IsFinite(r.ElevationHalfWidthRad) || r.ElevationHalfWidthRad < 0.0 || r.ElevationHalfWidthRad > Math.PI * 0.5 ||
                !double.IsFinite(r.MinRangeM) || r.MinRangeM < 0.0 ||
                !double.IsFinite(r.MaxRangeM) || r.MaxRangeM < 0.0 ||
                (r.MinRangeM > 0.0 && r.MaxRangeM == 0.0) ||
                (r.MaxRangeM > 0.0 && r.MinRangeM > r.MaxRangeM) ||
                (r.FullInstrumentedRange && r.MaxRangeM <= 0.0) ||
                !double.IsFinite(r.RangeGate.MinRangeM) || r.RangeGate.MinRangeM < 0.0 ||
                !double.IsFinite(r.RangeGate.MaxRangeM) || r.RangeGate.MaxRangeM < 0.0 ||
                !double.IsFinite(r.RangeGate.CenterRangeM) || r.RangeGate.CenterRangeM < 0.0 ||
                !double.IsFinite(r.RangeGate.HalfWidthM) || r.RangeGate.HalfWidthM < 0.0 ||
                (r.RangeGate.MinRangeM > 0.0 && r.RangeGate.MaxRangeM == 0.0) ||
                (r.RangeGate.MaxRangeM > 0.0 && r.RangeGate.MinRangeM > r.RangeGate.MaxRangeM) ||
                (r.RangeGate.FullInstrumentedRange && r.RangeGate.MaxRangeM <= 0.0))
            {
                throw new ArgumentOutOfRangeException(nameof(requests));
            }
        }

        int requiredOut = config.Steering == RfSteeringKind.Msa ? 1 : Math.Max(1, requests.Length);
        if (outputDwells.Length < requiredOut)
        {
            throw new ArgumentException("Output dwell buffer is too small.", nameof(outputDwells));
        }

        if (state.AzScanDir == 0)
        {
            state.AzScanDir = 1;
        }

        // Reset 1-second rolling dwell-time budget window deterministically.
        state.BudgetWindowS += dt;
        if (state.BudgetWindowS >= 1.0)
        {
            state.BudgetWindowS -= Math.Floor(state.BudgetWindowS);
            state.UsedDwellSInWindow = 0.0;
        }

        int count = 0;
        if (config.Steering == RfSteeringKind.Msa)
        {
            count = StepMsa(in config, ref state, requests, platformPosM, platformBodyToWorld, dt, outputDwells);
        }
        else
        {
            count = StepEsa(in config, ref state, requests, platformPosM, platformBodyToWorld, dt, outputDwells);
        }

        if (count > 0)
        {
            // Dwell-emission sequence: consecutive emitted dwells receive consecutive
            // indices, independent of how many scheduler ticks elapsed between them.
            state.PrfScheduleStep += (uint)count;
        }
        return count;
    }

    private static int StepMsa(
        in ApertureConfig config,
        ref ApertureState state,
        ReadOnlySpan<DwellRequest> requests,
        Vec3d platformPosM,
        Quatd platformBodyToWorld,
        double dt,
        Span<ScheduledDwell> outputDwells)
    {
        // 1. Highest-priority STT / ACM / RAM request: MSA stops rastering to lock onto one target.
        int bestSttIdx = FindHighestPriorityIndexWithinFor(in config, requests, platformPosM, platformBodyToWorld,
            sttOrAcmOnly: true, out double sttTargetAz, out double sttTargetEl);
        if (bestSttIdx >= 0)
        {
            ref readonly DwellRequest stt = ref requests[bestSttIdx];

            double maxSlew = config.MechanicalSlewRateRadps * dt;
            state.AzimuthLocalRad = MoveAzimuthWithinFor(in config, state.AzimuthLocalRad, sttTargetAz, maxSlew);
            state.ElevationLocalRad = MoveToward(state.ElevationLocalRad, sttTargetEl, maxSlew);

            double dAz = WrapAnglePi(state.AzimuthLocalRad - sttTargetAz);
            double dEl = state.ElevationLocalRad - sttTargetEl;
            double angErr = Math.Sqrt((dAz * dAz) + (dEl * dEl));
            double allowedAz = Math.Max(config.Antenna.HalfBeamwidthRad, stt.AzimuthHalfWidthRad > 0.0 ? Math.Min(stt.AzimuthHalfWidthRad, config.AzimuthHalfWidthRad > 0.0 ? config.AzimuthHalfWidthRad : Math.PI) : 0.0);
            double allowedEl = Math.Max(config.Antenna.HalfBeamwidthRad, stt.ElevationHalfWidthRad > 0.0 ? Math.Min(stt.ElevationHalfWidthRad, config.ElevationHalfWidthRad > 0.0 ? config.ElevationHalfWidthRad : Math.PI * 0.5) : 0.0);
            bool withinCueBasket = Math.Abs(dAz) <= allowedAz + 1e-12 && Math.Abs(dEl) <= allowedEl + 1e-12;
            bool withinTrackBeam = stt.HasCueBasket ? withinCueBasket : angErr <= config.Antenna.HalfBeamwidthRad;
            Vec3d trackBeamWorld = FrameRotation.Rotate(platformBodyToWorld, LocalAnglesToUnitVec(state.AzimuthLocalRad, state.ElevationLocalRad));
            double rateHz = stt.DesiredRateHz > 0.0 ? stt.DesiredRateHz : config.TerminalSttRateHz;
            double periodS = 1.0 / Math.Max(1.0, rateHz);
            state.SttAccumS = Math.Min(state.SttAccumS + dt, periodS);
            if (withinTrackBeam && state.SttAccumS >= periodS - 1e-12)
            {
                state.SttAccumS -= periodS;
                double dwellS = stt.RequestedMode == RfRadarMode.Ram ? config.RamDwellS : config.NominalDwellS;
                if (!TryConsumeBudget(ref state, config.DwellBudgetSPerSec, dwellS))
                {
                    return 0;
                }

                EmitDwell(outputDwells, 0, stt.Target, stt.RequestedMode, trackBeamWorld,
                    state.AzimuthLocalRad, state.ElevationLocalRad, dwellS, 1.0, config.Antenna.MainlobeGainLin,
                    state.PrfScheduleStep, 1.0,
                    stt.AzimuthHalfWidthRad, stt.ElevationHalfWidthRad, stt.MinRangeM, stt.MaxRangeM,
                    stt.FullInstrumentedRange, stt.RangeGate);
                return 1;
            }

            return 0;
        }

        // 2. SAM (Situational Awareness / Track-And-Scan): slew to designated SAM target when due.
        int bestSamIdx = FindHighestPrioritySamIndexWithinFor(in config, requests, platformPosM, platformBodyToWorld,
            out double samTargetAz, out double samTargetEl);
        if (bestSamIdx >= 0)
        {
            ref readonly DwellRequest sam = ref requests[bestSamIdx];
            double samRateHz = sam.DesiredRateHz > 0.0 ? sam.DesiredRateHz : config.TrackRateHz;
            double samPeriodS = 1.0 / Math.Max(0.5, samRateHz);
            state.TrackAccumS = Math.Min(state.TrackAccumS + dt, samPeriodS);
            if (state.TrackAccumS >= samPeriodS - 1e-12)
            {
                double targetAz = samTargetAz;
                double targetEl = samTargetEl;
                double maxSlew = config.MechanicalSlewRateRadps * dt;
                state.AzimuthLocalRad = MoveAzimuthWithinFor(in config, state.AzimuthLocalRad, targetAz, maxSlew);
                state.ElevationLocalRad = MoveToward(state.ElevationLocalRad, targetEl, maxSlew);

                double dAz = WrapAnglePi(state.AzimuthLocalRad - targetAz);
                double dEl = state.ElevationLocalRad - targetEl;
                double angErr = Math.Sqrt((dAz * dAz) + (dEl * dEl));
                Vec3d trackBeamWorld = FrameRotation.Rotate(platformBodyToWorld, LocalAnglesToUnitVec(state.AzimuthLocalRad, state.ElevationLocalRad));
                if (angErr <= config.Antenna.HalfBeamwidthRad &&
                    TryConsumeBudget(ref state, config.DwellBudgetSPerSec, config.NominalDwellS))
                {
                    state.TrackAccumS -= samPeriodS;
                    EmitDwell(outputDwells, 0, sam.Target, RfRadarMode.Sam, trackBeamWorld,
                        state.AzimuthLocalRad, state.ElevationLocalRad, config.NominalDwellS, 1.0, config.Antenna.MainlobeGainLin,
                        state.PrfScheduleStep, 1.0,
                        sam.AzimuthHalfWidthRad, sam.ElevationHalfWidthRad, sam.MinRangeM, sam.MaxRangeM,
                        sam.FullInstrumentedRange, sam.RangeGate);
                    return 1;
                }

                return 0;
            }
        }

        // 3. Mechanical bar raster (RWS, VS, or TWS).
        double nextAz = 0.0;
        if (config.AzimuthHalfWidthRad > 0.0)
        {
            double azStep = config.MechanicalSlewRateRadps * dt * state.AzScanDir;
            nextAz = state.AzimuthLocalRad + azStep;
            if (nextAz > config.AzimuthHalfWidthRad)
            {
                nextAz = config.AzimuthHalfWidthRad;
                state.AzScanDir = -1;
                AdvanceBar(in config, ref state);
            }
            else if (nextAz < -config.AzimuthHalfWidthRad)
            {
                nextAz = -config.AzimuthHalfWidthRad;
                state.AzScanDir = 1;
                AdvanceBar(in config, ref state);
            }
        }

        state.AzimuthLocalRad = nextAz;
        state.ElevationLocalRad = BarElevation(in config, state.CurrentBar);

        double searchPeriod = 1.0 / Math.Max(0.1, config.SearchRateHz);
        state.SearchAccumS = Math.Min(state.SearchAccumS + dt, searchPeriod);
        if (state.SearchAccumS < searchPeriod - 1e-12)
        {
            return 0;
        }

        state.SearchAccumS -= searchPeriod;
        if (!TryConsumeBudget(ref state, config.DwellBudgetSPerSec, config.NominalDwellS))
        {
            return 0;
        }

        Vec3d beamLocal = LocalAnglesToUnitVec(state.AzimuthLocalRad, state.ElevationLocalRad);
        Vec3d beamWorld = FrameRotation.Rotate(platformBodyToWorld, beamLocal);
        RfRadarMode rasterMode = SelectRasterMode(requests);

        EntityHandle illuminatedTarget = default;
        if (rasterMode == RfRadarMode.Tws || HasMode(requests, RfRadarMode.Tws))
        {
            double cosHalfBeam = Math.Cos(config.Antenna.HalfBeamwidthRad);
            for (int i = 0; i < requests.Length; i++)
            {
                if (requests[i].RequestedMode != RfRadarMode.Tws)
                {
                    continue;
                }

                Vec3d dirToTarget = SimMath.SafeNormalize(new Vec3d(
                    requests[i].TargetPosM.X - platformPosM.X,
                    requests[i].TargetPosM.Y - platformPosM.Y,
                    requests[i].TargetPosM.Z - platformPosM.Z));
                double dot = (dirToTarget.X * beamWorld.X) + (dirToTarget.Y * beamWorld.Y) + (dirToTarget.Z * beamWorld.Z);
                if (dot >= cosHalfBeam)
                {
                    illuminatedTarget = requests[i].Target;
                    rasterMode = RfRadarMode.Tws;
                    break;
                }
            }
        }

        EmitDwell(outputDwells, 0, illuminatedTarget, rasterMode, beamWorld,
            state.AzimuthLocalRad, state.ElevationLocalRad, config.NominalDwellS, 1.0, config.Antenna.MainlobeGainLin,
            state.PrfScheduleStep, 1.0);
        return 1;
    }

    private static int StepEsa(
        in ApertureConfig config,
        ref ApertureState state,
        ReadOnlySpan<DwellRequest> requests,
        Vec3d platformPosM,
        Quatd platformBodyToWorld,
        double dt,
        Span<ScheduledDwell> outputDwells)
    {
        int count = 0;
        double tPrev = state.SttAccumS;
        double tNext = tPrev + dt;
        state.SttAccumS = tNext;

        int remainingTrModules = config.TotalTrModules;
        Span<ulong> consumedBits = stackalloc ulong[16]; // 1024 bits, zero heap allocation

        // Count due high-priority and non-high-priority requests to partition T/R modules without exceeding TotalTrModules.
        int dueHighCount = 0;
        int dueNonHighCount = 0;
        for (int i = 0; i < requests.Length; i++)
        {
            ref readonly DwellRequest r = ref requests[i];
            bool isHigh = r.IsActiveTerminalSeeker || r.RequestedMode is RfRadarMode.Stt or RfRadarMode.Acm or RfRadarMode.Ram;
            bool isTrack = !isHigh && r.RequestedMode is RfRadarMode.Tws or RfRadarMode.Sam;
            double defaultHz = isHigh ? config.TerminalSttRateHz : (isTrack ? config.TrackRateHz : config.SearchRateHz);
            double rateHz = Math.Max(0.1, r.DesiredRateHz > 0.0 ? r.DesiredRateHz : defaultHz);
            if (Math.Floor(tPrev * rateHz + 1e-12) < Math.Floor(tNext * rateHz + 1e-12))
            {
                ComputeLocalAngles(platformPosM, platformBodyToWorld, r.TargetPosM, out double dueAz, out double dueEl, out _);
                if (!IsWithinFieldOfRegard(in config, dueAz, dueEl))
                {
                    continue;
                }

                if (isHigh)
                {
                    dueHighCount++;
                }
                else
                {
                    dueNonHighCount++;
                }
            }
        }

        // Priority-ordered ESA scheduling: pick highest-scoring due request first, bounded by DwellBudgetSPerSec and TotalTrModules.
        while (remainingTrModules > 0)
        {
            int bestIdx = -1;
            int bestScore = -1;
            bool bestIsHigh = false;

            for (int i = 0; i < requests.Length; i++)
            {
                if ((consumedBits[i >> 6] & (1UL << (i & 63))) != 0)
                {
                    continue;
                }

                ref readonly DwellRequest r = ref requests[i];
                bool isHigh = r.IsActiveTerminalSeeker || r.RequestedMode is RfRadarMode.Stt or RfRadarMode.Acm or RfRadarMode.Ram;
                bool isTrack = !isHigh && r.RequestedMode is RfRadarMode.Tws or RfRadarMode.Sam;
                double defaultHz = isHigh ? config.TerminalSttRateHz : (isTrack ? config.TrackRateHz : config.SearchRateHz);
                double rateHz = Math.Max(0.1, r.DesiredRateHz > 0.0 ? r.DesiredRateHz : defaultHz);

                if (Math.Floor(tPrev * rateHz + 1e-12) >= Math.Floor(tNext * rateHz + 1e-12))
                {
                    continue;
                }

                ComputeLocalAngles(platformPosM, platformBodyToWorld, r.TargetPosM, out double candAz, out double candEl, out _);
                if (!IsWithinFieldOfRegard(in config, candAz, candEl))
                {
                    continue;
                }

                int tier = isHigh ? 2000 : (isTrack ? 1000 : 0);
                int score = tier + (r.IsActiveTerminalSeeker ? 500 : 0) + r.Priority;
                if (score > bestScore)
                {
                    bestScore = score;
                    bestIdx = i;
                    bestIsHigh = isHigh;
                }
            }

            if (bestIdx < 0)
            {
                break;
            }

            consumedBits[bestIdx >> 6] |= 1UL << (bestIdx & 63);
            ref readonly DwellRequest req = ref requests[bestIdx];
            double dwellS = req.RequestedMode == RfRadarMode.Ram ? config.RamDwellS : config.NominalDwellS;
            if (!TryConsumeBudget(ref state, config.DwellBudgetSPerSec, dwellS))
            {
                continue;
            }

            int allocTr = bestIsHigh
                ? Math.Min(remainingTrModules, Math.Max(1, config.TotalTrModules / Math.Max(1, dueHighCount)))
                : Math.Min(remainingTrModules, Math.Max(1, config.TotalTrModules / Math.Max(1, dueNonHighCount)));
            remainingTrModules -= allocTr;

            ComputeLocalAngles(platformPosM, platformBodyToWorld, req.TargetPosM, out double az, out double el, out Vec3d worldDir);
            state.AzimuthLocalRad = az;
            state.ElevationLocalRad = el;

            double trFraction = (double)allocTr / config.TotalTrModules;
            double gainLin = config.Antenna.MainlobeGainLin * trFraction;
            uint dwellSequence = state.PrfScheduleStep + (uint)count;
            EmitDwell(outputDwells, count++, req.Target, req.RequestedMode, worldDir, az, el, dwellS, trFraction, gainLin,
                dwellSequence, 1.0 / Math.Sqrt(trFraction),
                req.AzimuthHalfWidthRad, req.ElevationHalfWidthRad, req.MinRangeM, req.MaxRangeM,
                req.FullInstrumentedRange, req.RangeGate);
        }

        // Emit background ESA search beam on search cadence if no explicit search request was scheduled and budget allows.
        double searchHz = Math.Max(0.1, config.SearchRateHz);
        if (Math.Floor((tPrev * searchHz) + state.SearchAccumS + 1e-12) < Math.Floor((tNext * searchHz) + state.SearchAccumS + 1e-12) &&
            count == 0 &&
            TryConsumeBudget(ref state, config.DwellBudgetSPerSec, config.NominalDwellS))
        {
            double nextAz = 0.0;
            if (config.AzimuthHalfWidthRad > 0.0)
            {
                nextAz = state.AzimuthLocalRad + (config.Antenna.HalfBeamwidthRad * 2.0 * state.AzScanDir);
                if (Math.Abs(nextAz) > config.AzimuthHalfWidthRad)
                {
                    state.AzScanDir = (sbyte)-state.AzScanDir;
                    nextAz = Math.Clamp(nextAz, -config.AzimuthHalfWidthRad, config.AzimuthHalfWidthRad);
                    AdvanceBar(in config, ref state);
                }
            }

            state.AzimuthLocalRad = nextAz;
            state.ElevationLocalRad = BarElevation(in config, state.CurrentBar);
            Vec3d beamWorld = FrameRotation.Rotate(platformBodyToWorld, LocalAnglesToUnitVec(state.AzimuthLocalRad, state.ElevationLocalRad));
            EmitDwell(outputDwells, count++, default, RfRadarMode.Rws, beamWorld,
                state.AzimuthLocalRad, state.ElevationLocalRad, config.NominalDwellS, 1.0, config.Antenna.MainlobeGainLin,
                state.PrfScheduleStep, 1.0);
        }

        return count;
    }

    private static bool IsWithinFieldOfRegard(in ApertureConfig config, double azRad, double elRad) =>
        Math.Abs(azRad) <= config.AzimuthHalfWidthRad + 1e-12 &&
        Math.Abs(elRad) <= config.ElevationHalfWidthRad + 1e-12;

    private static double MoveAzimuthWithinFor(in ApertureConfig config, double currentAzRad, double targetAzRad, double maxSlewRad)
    {
        // For sectors narrower than a full sphere, both endpoints lie in the same
        // unwrapped [-width, +width] interval: take the direct path so the dish
        // never exits the sector or crosses the rear seam. Full-sphere steering
        // may use the wrapped shortest path across the +/-pi seam.
        double delta = config.AzimuthHalfWidthRad >= Math.PI - 1e-12
            ? WrapAnglePi(targetAzRad - currentAzRad)
            : targetAzRad - currentAzRad;
        double next = currentAzRad + Math.Clamp(delta, -maxSlewRad, maxSlewRad);
        return Math.Clamp(next, -config.AzimuthHalfWidthRad, config.AzimuthHalfWidthRad);
    }

    private static int FindHighestPriorityIndexWithinFor(
        in ApertureConfig config,
        ReadOnlySpan<DwellRequest> requests,
        Vec3d platformPosM,
        Quatd platformBodyToWorld,
        bool sttOrAcmOnly,
        out double targetAz,
        out double targetEl)
    {
        int bestIdx = -1;
        int bestScore = -1;
        targetAz = 0.0;
        targetEl = 0.0;
        for (int i = 0; i < requests.Length; i++)
        {
            ref readonly DwellRequest r = ref requests[i];
            if (sttOrAcmOnly && !r.IsActiveTerminalSeeker &&
                r.RequestedMode is not (RfRadarMode.Stt or RfRadarMode.Acm or RfRadarMode.Ram))
            {
                continue;
            }

            ComputeLocalAngles(platformPosM, platformBodyToWorld, r.TargetPosM, out double azRad, out double elRad, out _);
            if (!IsWithinFieldOfRegard(in config, azRad, elRad))
            {
                continue;
            }

            int score = (r.IsActiveTerminalSeeker ? 1000 : 0) + r.Priority;
            if (score > bestScore)
            {
                bestScore = score;
                bestIdx = i;
                targetAz = azRad;
                targetEl = elRad;
            }
        }

        return bestIdx;
    }

    private static int FindHighestPrioritySamIndexWithinFor(
        in ApertureConfig config,
        ReadOnlySpan<DwellRequest> requests,
        Vec3d platformPosM,
        Quatd platformBodyToWorld,
        out double targetAz,
        out double targetEl)
    {
        int bestIdx = -1;
        int bestScore = -1;
        targetAz = 0.0;
        targetEl = 0.0;
        for (int i = 0; i < requests.Length; i++)
        {
            if (requests[i].RequestedMode != RfRadarMode.Sam)
            {
                continue;
            }

            ComputeLocalAngles(platformPosM, platformBodyToWorld, requests[i].TargetPosM, out double azRad, out double elRad, out _);
            if (!IsWithinFieldOfRegard(in config, azRad, elRad))
            {
                continue;
            }

            if (requests[i].Priority > bestScore)
            {
                bestScore = requests[i].Priority;
                bestIdx = i;
                targetAz = azRad;
                targetEl = elRad;
            }
        }

        return bestIdx;
    }

    private static RfRadarMode SelectRasterMode(ReadOnlySpan<DwellRequest> requests)
    {
        RfRadarMode bestMode = RfRadarMode.Rws;
        int bestPrio = -1;
        for (int i = 0; i < requests.Length; i++)
        {
            RfRadarMode m = requests[i].RequestedMode;
            if (m is not (RfRadarMode.Rws or RfRadarMode.Vs or RfRadarMode.Tws))
            {
                continue;
            }

            if (requests[i].Priority > bestPrio)
            {
                bestPrio = requests[i].Priority;
                bestMode = m;
            }
        }

        return bestMode;
    }

    private static bool HasMode(ReadOnlySpan<DwellRequest> requests, RfRadarMode mode)
    {
        for (int i = 0; i < requests.Length; i++)
        {
            if (requests[i].RequestedMode == mode)
            {
                return true;
            }
        }

        return false;
    }

    private static bool TryConsumeBudget(ref ApertureState state, double budgetSPerSec, double dwellS)
    {
        if (state.UsedDwellSInWindow + dwellS > budgetSPerSec + 1e-12)
        {
            return false;
        }

        state.UsedDwellSInWindow += dwellS;
        return true;
    }

    private static void AdvanceBar(in ApertureConfig config, ref ApertureState state)
    {
        if (config.BarCount <= 1)
        {
            state.CurrentBar = 0;
            return;
        }

        state.CurrentBar = (byte)((state.CurrentBar + 1) % config.BarCount);
    }

    private static double BarElevation(in ApertureConfig config, byte bar)
    {
        if (config.BarCount <= 1 || config.ElevationHalfWidthRad <= 0.0)
        {
            return 0.0;
        }

        double frac = (bar / (double)(config.BarCount - 1)) * 2.0 - 1.0;
        return frac * config.ElevationHalfWidthRad;
    }

    private static void ComputeLocalAngles(
        Vec3d platformPosM,
        Quatd bodyToWorld,
        Vec3d targetPosM,
        out double azRad,
        out double elRad,
        out Vec3d worldDir)
    {
        Vec3d deltaWorld = new Vec3d(
            targetPosM.X - platformPosM.X,
            targetPosM.Y - platformPosM.Y,
            targetPosM.Z - platformPosM.Z);
        worldDir = SimMath.SafeNormalize(deltaWorld);
        if ((worldDir.X * worldDir.X) + (worldDir.Y * worldDir.Y) + (worldDir.Z * worldDir.Z) <= 0.0)
        {
            worldDir = new Vec3d(1, 0, 0);
        }

        Vec3d local = FrameRotation.Rotate(FrameRotation.Inverse(bodyToWorld), worldDir);
        double horiz = Math.Sqrt((local.X * local.X) + (local.Y * local.Y));
        azRad = Math.Atan2(local.Y, local.X);
        elRad = Math.Atan2(local.Z, horiz);
    }

    private static Vec3d LocalAnglesToUnitVec(double azRad, double elRad)
    {
        (double sinAz, double cosAz) = Math.SinCos(azRad);
        (double sinEl, double cosEl) = Math.SinCos(elRad);
        return new Vec3d(cosEl * cosAz, cosEl * sinAz, sinEl);
    }

    private static double MoveToward(double current, double target, double maxDelta)
    {
        double diff = WrapAnglePi(target - current);
        if (Math.Abs(diff) <= maxDelta)
        {
            return WrapAnglePi(target);
        }

        return WrapAnglePi(current + Math.CopySign(maxDelta, diff));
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

    private static void EmitDwell(
        Span<ScheduledDwell> output,
        int index,
        EntityHandle target,
        RfRadarMode mode,
        Vec3d beamWorld,
        double azRad,
        double elRad,
        double dwellS,
        double trFraction,
        double gainLin,
        uint scheduleStep,
        double beamwidthScale,
        double azimuthHalfWidthRad = 0.0,
        double elevationHalfWidthRad = 0.0,
        double minRangeM = 0.0,
        double maxRangeM = 0.0,
        bool fullInstrumentedRange = false,
        CueRangeGateM rangeGate = default)
    {
        if (index >= output.Length)
        {
            throw new ArgumentException("Output dwell buffer is too small.", nameof(output));
        }

        output[index] = new ScheduledDwell
        {
            Target = target,
            Mode = mode,
            BeamDirectionWorld = beamWorld,
            AzimuthLocalRad = azRad,
            ElevationLocalRad = elRad,
            DwellS = dwellS,
            AllocatedTrFraction = trFraction,
            EffectiveGainLin = gainLin,
            ScheduleStep = scheduleStep,
            BeamwidthScale = beamwidthScale,
            AzimuthHalfWidthRad = azimuthHalfWidthRad,
            ElevationHalfWidthRad = elevationHalfWidthRad,
            MinRangeM = minRangeM,
            MaxRangeM = maxRangeM,
            FullInstrumentedRange = fullInstrumentedRange,
            RangeGate = rangeGate,
        };
    }

    internal static void ValidateConfig(in ApertureConfig config)
    {
        if (!Enum.IsDefined(config.Steering) ||
            !Enum.IsDefined(config.AngleTracker) ||
            !double.IsFinite(config.Antenna.MainlobeGainLin) || config.Antenna.MainlobeGainLin <= 0.0 ||
            !double.IsFinite(config.Antenna.HalfBeamwidthRad) || config.Antenna.HalfBeamwidthRad <= 0.0 || config.Antenna.HalfBeamwidthRad > Math.PI ||
            !double.IsFinite(config.Antenna.SidelobeGainLin) || config.Antenna.SidelobeGainLin < 0.0 || config.Antenna.SidelobeGainLin > config.Antenna.MainlobeGainLin ||
            !double.IsFinite(config.AzimuthHalfWidthRad) || config.AzimuthHalfWidthRad < 0.0 || config.AzimuthHalfWidthRad > Math.PI ||
            !double.IsFinite(config.ElevationHalfWidthRad) || config.ElevationHalfWidthRad < 0.0 || config.ElevationHalfWidthRad > Math.PI * 0.5 ||
            config.BarCount == 0 ||
            !double.IsFinite(config.MechanicalSlewRateRadps) || config.MechanicalSlewRateRadps < 0.0 ||
            !double.IsFinite(config.DwellBudgetSPerSec) || config.DwellBudgetSPerSec <= 0.0 ||
            config.TotalTrModules == 0 ||
            !double.IsFinite(config.NominalDwellS) || config.NominalDwellS <= 0.0 ||
            !double.IsFinite(config.RamDwellS) || config.RamDwellS <= 0.0 ||
            !double.IsFinite(config.SearchRateHz) || config.SearchRateHz <= 0.0 ||
            !double.IsFinite(config.TrackRateHz) || config.TrackRateHz <= 0.0 ||
            !double.IsFinite(config.TerminalSttRateHz) || config.TerminalSttRateHz <= 0.0)
        {
            throw new ArgumentOutOfRangeException(nameof(config));
        }
    }

    private static void ValidateQuaternion(Quatd q, string name)
    {
        if (!double.IsFinite(q.X) || !double.IsFinite(q.Y) || !double.IsFinite(q.Z) || !double.IsFinite(q.W))
        {
            throw new ArgumentOutOfRangeException(name);
        }

        double normSq = (q.X * q.X) + (q.Y * q.Y) + (q.Z * q.Z) + (q.W * q.W);
        if (Math.Abs(normSq - 1.0) > 1e-6)
        {
            throw new ArgumentOutOfRangeException(name);
        }
    }
}
