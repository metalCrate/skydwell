using System;
using SimCore.Contracts;

namespace SimCore;

/// <summary>
/// Waveform configuration for Stage 2 <see cref="WaveformEmitter"/>.
/// </summary>
public readonly struct WaveformConfig
{
    public RfBand Band { get; init; }
    public RfWaveformKind WaveformKind { get; init; }
    public RfCoherenceMode Coherence { get; init; }
    public RfPrfRegime PrfRegime { get; init; }
    public RfPolarization Polarization { get; init; }
    public RfEccmCapabilities EccmFlags { get; init; }
    public double CenterFrequencyHz { get; init; }
    public double BandwidthHz { get; init; }
    public double PrfHz { get; init; }
    public double PulseWidthS { get; init; }
    public ushort HopSetSize { get; init; }
    public double PeakPowerW { get; init; }
    public double SystemLossLin { get; init; }
    public double DrfmDeltaRangeM { get; init; }
    public double DrfmDeltaVelocityMps { get; init; }
    public double DrfmPhaseOffsetRad { get; init; }
    public RfDeceptionParams Deception { get; init; }
}

/// <summary>
/// Stage 2: Pure, zero-allocation RF waveform emitter producing validated <see cref="RfEmission"/> descriptors.
/// </summary>
public static class WaveformEmitter
{
    /// <summary>
    /// Computes coherent / pulse-compression processing gain G_p = max(1, B * tau_pulse) * N_pulses (or B * dwell for LPI).
    /// </summary>
    public static double ComputeProcessingGainLin(in WaveformConfig waveform, double dwellS)
    {
        ValidateWaveform(in waveform);
        if (!double.IsFinite(dwellS) || dwellS <= 0.0)
        {
            throw new ArgumentOutOfRangeException(nameof(dwellS));
        }

        if (waveform.Coherence == RfCoherenceMode.NonCoherent)
        {
            return 1.0;
        }

        if (waveform.WaveformKind == RfWaveformKind.LpiAgile)
        {
            return Math.Max(1.0, waveform.BandwidthHz * dwellS);
        }

        double pulseCompression = Math.Max(1.0, waveform.BandwidthHz * waveform.PulseWidthS);
        double pulses = waveform.PrfRegime == RfPrfRegime.Cw
            ? 1.0
            : Math.Max(1.0, waveform.PrfHz * dwellS);
        return pulseCompression * pulses;
    }

    /// <summary>
    /// Emits a single <see cref="RfEmission"/> from <paramref name="dwell"/> and <paramref name="waveform"/>.
    /// </summary>
    public static void Emit(
        in ApertureConfig aperture,
        in WaveformConfig waveform,
        in ScheduledDwell dwell,
        EntityHandle emitter,
        Vec3d platformPosM,
        Vec3d platformVelMps,
        out RfEmission emission)
    {
        ValidateAperture(in aperture);
        ValidateWaveform(in waveform);
        if (!double.IsFinite(platformPosM.X) || !double.IsFinite(platformPosM.Y) || !double.IsFinite(platformPosM.Z) ||
            !double.IsFinite(platformVelMps.X) || !double.IsFinite(platformVelMps.Y) || !double.IsFinite(platformVelMps.Z))
        {
            throw new ArgumentOutOfRangeException(nameof(platformPosM));
        }

        if (!Enum.IsDefined(dwell.Mode) ||
            !double.IsFinite(dwell.BeamDirectionWorld.X) || !double.IsFinite(dwell.BeamDirectionWorld.Y) || !double.IsFinite(dwell.BeamDirectionWorld.Z) ||
            ((dwell.BeamDirectionWorld.X * dwell.BeamDirectionWorld.X) + (dwell.BeamDirectionWorld.Y * dwell.BeamDirectionWorld.Y) + (dwell.BeamDirectionWorld.Z * dwell.BeamDirectionWorld.Z)) <= 0.0 ||
            !double.IsFinite(dwell.DwellS) || dwell.DwellS <= 0.0 ||
            !double.IsFinite(dwell.AllocatedTrFraction) || dwell.AllocatedTrFraction <= 0.0 || dwell.AllocatedTrFraction > 1.0 ||
            !double.IsFinite(dwell.EffectiveGainLin) || dwell.EffectiveGainLin <= 0.0)
        {
            throw new ArgumentOutOfRangeException(nameof(dwell));
        }

        double dutyCycle = waveform.PrfRegime == RfPrfRegime.Cw
            ? 1.0
            : Math.Clamp(waveform.PrfHz * waveform.PulseWidthS, 0.0, 1.0);

        double sidelobeClamped = Math.Min(aperture.Antenna.SidelobeGainLin, dwell.EffectiveGainLin);
        emission = new RfEmission
        {
            Emitter = emitter,
            Band = waveform.Band,
            WaveformKind = waveform.WaveformKind,
            Coherence = waveform.Coherence,
            PrfRegime = waveform.PrfRegime,
            AngleTracker = aperture.AngleTracker,
            Steering = aperture.Steering,
            Polarization = waveform.Polarization,
            EccmFlags = waveform.EccmFlags,
            PositionM = platformPosM,
            VelocityMps = platformVelMps,
            BeamDirection = dwell.BeamDirectionWorld,
            CenterFrequencyHz = waveform.CenterFrequencyHz,
            BandwidthHz = waveform.BandwidthHz,
            PrfHz = waveform.PrfRegime == RfPrfRegime.Cw ? 0.0 : waveform.PrfHz,
            PulseWidthS = waveform.PulseWidthS,
            DwellS = dwell.DwellS,
            DutyCycleLin = dutyCycle,
            HopSetSize = waveform.HopSetSize,
            PeakPowerW = waveform.PeakPowerW,
            Antenna = new RfAntennaPattern
            {
                MainlobeGainLin = dwell.EffectiveGainLin,
                HalfBeamwidthRad = aperture.Antenna.HalfBeamwidthRad,
                SidelobeGainLin = sidelobeClamped,
            },
            SystemLossLin = waveform.SystemLossLin,
            DrfmDeltaRangeM = waveform.DrfmDeltaRangeM,
            DrfmDeltaVelocityMps = waveform.DrfmDeltaVelocityMps,
            DrfmPhaseOffsetRad = waveform.DrfmPhaseOffsetRad,
            Deception = new RfDeceptionParams
            {
                RangeOffsetM = waveform.Deception.RangeOffsetM != 0.0 ? waveform.Deception.RangeOffsetM : waveform.DrfmDeltaRangeM,
                DopplerOffsetMps = waveform.Deception.DopplerOffsetMps != 0.0 ? waveform.Deception.DopplerOffsetMps : waveform.DrfmDeltaVelocityMps,
                AmModDepth = waveform.Deception.AmModDepth,
                CrossEyeGainRatio = waveform.Deception.CrossEyeGainRatio,
                CrossEyePhaseRad = waveform.Deception.CrossEyePhaseRad,
            },
        };
    }

    /// <summary>
    /// Emits a batch of <see cref="RfEmission"/> descriptors for all <paramref name="dwells"/> with zero allocations.
    /// </summary>
    public static int EmitBatch(
        in ApertureConfig aperture,
        in WaveformConfig waveform,
        ReadOnlySpan<ScheduledDwell> dwells,
        EntityHandle emitter,
        Vec3d platformPosM,
        Vec3d platformVelMps,
        Span<RfEmission> emissions)
    {
        if (emissions.Length < dwells.Length)
        {
            throw new ArgumentException("Output emissions buffer is too small.", nameof(emissions));
        }

        for (int i = 0; i < dwells.Length; i++)
        {
            Emit(in aperture, in waveform, in dwells[i], emitter, platformPosM, platformVelMps, out emissions[i]);
        }

        return dwells.Length;
    }

    private static void ValidateAperture(in ApertureConfig a)
    {
        if (!Enum.IsDefined(a.Steering) ||
            !Enum.IsDefined(a.AngleTracker) ||
            !double.IsFinite(a.Antenna.MainlobeGainLin) || a.Antenna.MainlobeGainLin <= 0.0 ||
            !double.IsFinite(a.Antenna.HalfBeamwidthRad) || a.Antenna.HalfBeamwidthRad <= 0.0 || a.Antenna.HalfBeamwidthRad > Math.PI ||
            !double.IsFinite(a.Antenna.SidelobeGainLin) || a.Antenna.SidelobeGainLin < 0.0 || a.Antenna.SidelobeGainLin > a.Antenna.MainlobeGainLin)
        {
            throw new ArgumentOutOfRangeException(nameof(a));
        }
    }

    private static void ValidateWaveform(in WaveformConfig w)
    {
        if (w.Band == RfBand.None ||
            !Enum.IsDefined(w.WaveformKind) ||
            !Enum.IsDefined(w.Coherence) ||
            !Enum.IsDefined(w.PrfRegime) ||
            !Enum.IsDefined(w.Polarization) ||
            (w.PrfRegime == RfPrfRegime.Cw &&
             w.WaveformKind is RfWaveformKind.NonCoherentPulse or RfWaveformKind.PulseDopplerLprf or RfWaveformKind.PulseDopplerMprf or RfWaveformKind.PulseDopplerHprf) ||
            (w.WaveformKind is RfWaveformKind.PulseDopplerLprf or RfWaveformKind.PulseDopplerMprf or RfWaveformKind.PulseDopplerHprf &&
             (!double.IsFinite(w.PrfHz) || w.PrfHz <= 0.0)) ||
            !double.IsFinite(w.CenterFrequencyHz) || w.CenterFrequencyHz <= 0.0 ||
            !double.IsFinite(w.BandwidthHz) || w.BandwidthHz < 0.0 ||
            !double.IsFinite(w.PrfHz) || w.PrfHz < 0.0 ||
            !double.IsFinite(w.PulseWidthS) || w.PulseWidthS < 0.0 ||
            !double.IsFinite(w.PeakPowerW) || w.PeakPowerW < 0.0 ||
            !double.IsFinite(w.SystemLossLin) || w.SystemLossLin <= 0.0 ||
            !double.IsFinite(w.DrfmDeltaRangeM) ||
            !double.IsFinite(w.DrfmDeltaVelocityMps) ||
            !double.IsFinite(w.DrfmPhaseOffsetRad))
        {
            throw new ArgumentOutOfRangeException(nameof(w));
        }
    }
}
