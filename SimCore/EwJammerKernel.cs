using System;
using SimCore.Contracts;

namespace SimCore;

/// <summary>
/// Pure, stateless, zero-allocation reactive DRFM / jammer state machine driven strictly by local RWR/ESM intercepts.
/// </summary>
public static class EwJammerKernel
{
    public static void Step(
        in EwPodDefinition ewPod,
        ReadOnlySpan<RfDetection> intercepts,
        Vec3d platformPosM,
        double dt,
        ref EwJammerState state)
    {
        ArgumentNullException.ThrowIfNull(ewPod);
        if (!double.IsFinite(dt) || dt <= 0.0)
        {
            throw new ArgumentOutOfRangeException(nameof(dt));
        }

        if (!double.IsFinite(platformPosM.X) || !double.IsFinite(platformPosM.Y) || !double.IsFinite(platformPosM.Z))
        {
            throw new ArgumentOutOfRangeException(nameof(platformPosM));
        }

        // Find highest-SINR in-band intercept (if any).
        int bestIdx = -1;
        double bestSinr = double.NegativeInfinity;

        for (int i = 0; i < intercepts.Length; i++)
        {
            ref readonly RfDetection det = ref intercepts[i];
            if ((det.Band & ewPod.Waveform.Band) == RfBand.None)
            {
                continue;
            }

            if (det.SinrLin > bestSinr)
            {
                bestSinr = det.SinrLin;
                bestIdx = i;
            }
        }

        EwJammerParams p = ewPod.Jammer;
        RfDeceptionParams baseDec = ewPod.Waveform.Deception;

        switch (state.Phase)
        {
            case EwJammerPhase.Idle:
            case EwJammerPhase.Cooldown:
                if (bestIdx >= 0)
                {
                    LatchThreat(in intercepts[bestIdx], in baseDec, ref state);
                }
                else
                {
                    state = default;
                }

                break;

            case EwJammerPhase.Capture:
                if (bestIdx >= 0)
                {
                    state.TimeSinceInterceptS = 0.0;
                    UpdateThreatDirection(in intercepts[bestIdx], ref state);
                }
                else
                {
                    state.TimeSinceInterceptS += dt;
                    if (state.TimeSinceInterceptS > 0.5)
                    {
                        state = default;
                        break;
                    }
                }

                state.PhaseElapsedS += dt;
                if (state.PhaseElapsedS >= p.CaptureTimeS)
                {
                    state.Phase = EwJammerPhase.WalkOff;
                    state.PhaseElapsedS = 0.0;
                }

                break;

            case EwJammerPhase.WalkOff:
                if (bestIdx >= 0)
                {
                    state.TimeSinceInterceptS = 0.0;
                    UpdateThreatDirection(in intercepts[bestIdx], ref state);
                }
                else
                {
                    state.TimeSinceInterceptS += dt;
                    if (state.TimeSinceInterceptS > 0.5)
                    {
                        state = default;
                        break;
                    }
                }

                state.PhaseElapsedS += dt;
                double rangeOff = p.MaxRangeOffsetM > 0.0
                    ? Math.Min(p.MaxRangeOffsetM, p.RangeWalkOffRateMps * state.PhaseElapsedS)
                    : 0.0;
                double velOff = p.MaxVelocityOffsetMps > 0.0
                    ? Math.Min(p.MaxVelocityOffsetMps, p.VelocityWalkOffRateMps2 * state.PhaseElapsedS)
                    : 0.0;

                state.ActiveDeception = new RfDeceptionParams
                {
                    RangeOffsetM = rangeOff > 0.0 ? rangeOff : baseDec.RangeOffsetM,
                    DopplerOffsetMps = velOff > 0.0 ? velOff : baseDec.DopplerOffsetMps,
                    AmModDepth = baseDec.AmModDepth,
                    CrossEyeGainRatio = baseDec.CrossEyeGainRatio,
                    CrossEyePhaseRad = baseDec.CrossEyePhaseRad,
                };

                bool rangeDone = p.MaxRangeOffsetM <= 0.0 || rangeOff >= p.MaxRangeOffsetM - 1e-9;
                bool velDone = p.MaxVelocityOffsetMps <= 0.0 || velOff >= p.MaxVelocityOffsetMps - 1e-9;
                if (rangeDone && velDone && p.DumpDurationS > 0.0)
                {
                    state.Phase = EwJammerPhase.Dump;
                    state.PhaseElapsedS = 0.0;
                    state.ActiveDeception = new RfDeceptionParams
                    {
                        RangeOffsetM = 0.0,
                        DopplerOffsetMps = 0.0,
                        AmModDepth = baseDec.AmModDepth,
                        CrossEyeGainRatio = baseDec.CrossEyeGainRatio,
                        CrossEyePhaseRad = baseDec.CrossEyePhaseRad,
                    };
                }

                break;

            case EwJammerPhase.Dump:
                state.PhaseElapsedS += dt;
                if (state.PhaseElapsedS >= p.DumpDurationS)
                {
                    state.Phase = EwJammerPhase.Cooldown;
                    state.PhaseElapsedS = 0.0;
                    if (bestIdx >= 0)
                    {
                        LatchThreat(in intercepts[bestIdx], in baseDec, ref state);
                    }
                    else
                    {
                        state = default;
                    }
                }

                break;

            default:
                throw new InvalidOperationException("Invalid EwJammerPhase.");
        }
    }

    public static bool TryBuildEmission(
        in EwPodDefinition ewPod,
        in EwJammerState state,
        EntityHandle emitter,
        Vec3d platformPosM,
        Vec3d platformVelMps,
        double dt,
        out RfEmission emission)
    {
        if (state.Phase is not (EwJammerPhase.Capture or EwJammerPhase.WalkOff))
        {
            emission = default;
            return false;
        }

        Vec3d dir = SimMath.SafeNormalize(state.LatchedThreatDirWorld);
        if ((dir.X * dir.X) + (dir.Y * dir.Y) + (dir.Z * dir.Z) <= 0.0)
        {
            dir = new Vec3d(1.0, 0.0, 0.0);
        }

        double centerFreq = state.LatchedCenterFreqHz > 0.0 ? state.LatchedCenterFreqHz : ewPod.Waveform.CenterFrequencyHz;
        RfBand band = state.LatchedBand != RfBand.None ? state.LatchedBand : ewPod.Waveform.Band;

        WaveformConfig wf = ewPod.Waveform;
        emission = new RfEmission
        {
            Emitter = emitter,
            PositionM = platformPosM,
            VelocityMps = platformVelMps,
            BeamDirection = dir,
            Band = band,
            WaveformKind = wf.WaveformKind,
            Coherence = wf.Coherence,
            PrfRegime = wf.PrfRegime,
            Polarization = wf.Polarization,
            EccmFlags = wf.EccmFlags,
            CenterFrequencyHz = centerFreq,
            BandwidthHz = wf.BandwidthHz,
            PrfHz = wf.PrfHz,
            PulseWidthS = wf.PulseWidthS,
            DwellS = dt,
            HopSetSize = wf.HopSetSize,
            PeakPowerW = wf.PeakPowerW,
            SystemLossLin = wf.SystemLossLin,
            Antenna = ewPod.Receiver.Antenna,
            Deception = state.ActiveDeception,
        };
        return true;
    }

    private static void LatchThreat(in RfDetection det, in RfDeceptionParams baseDec, ref EwJammerState state)
    {
        Vec3d dir = DirectionFromAzEl(det.AzRad, det.ElRad);
        state = new EwJammerState
        {
            Phase = EwJammerPhase.Capture,
            PhaseElapsedS = 0.0,
            LatchedBand = det.Band,
            LatchedCenterFreqHz = 0.0,
            LatchedBandwidthHz = 0.0,
            LatchedEmitter = det.Source,
            LatchedThreatDirWorld = dir,
            ActiveDeception = new RfDeceptionParams
            {
                RangeOffsetM = 0.0,
                DopplerOffsetMps = 0.0,
                AmModDepth = baseDec.AmModDepth,
                CrossEyeGainRatio = baseDec.CrossEyeGainRatio,
                CrossEyePhaseRad = baseDec.CrossEyePhaseRad,
            },
        };
    }

    private static void UpdateThreatDirection(in RfDetection det, ref EwJammerState state)
    {
        state.LatchedThreatDirWorld = DirectionFromAzEl(det.AzRad, det.ElRad);
        state.LatchedBand = det.Band;
        state.LatchedEmitter = det.Source;
    }

    private static Vec3d DirectionFromAzEl(double azRad, double elRad)
    {
        double cosEl = Math.Cos(elRad);
        return new Vec3d(cosEl * Math.Cos(azRad), cosEl * Math.Sin(azRad), Math.Sin(elRad));
    }
}
