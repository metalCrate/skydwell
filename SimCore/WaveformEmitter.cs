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
    public RfDeceptionParams Deception { get; init; }
}

/// <summary>
/// Stage 2: Pure, zero-allocation RF waveform emitter producing validated <see cref="RfEmission"/> descriptors.
/// </summary>
public static class WaveformEmitter
{
    /// <summary>True when FrequencyAgility actually selects a hopped channel for this waveform/emission.</summary>
    public static bool IsFrequencyAgilityActive(in WaveformConfig waveform) =>
        (waveform.EccmFlags & RfEccmCapabilities.FrequencyAgility) != 0 &&
        waveform.HopSetSize > 1 && double.IsFinite(waveform.BandwidthHz) && waveform.BandwidthHz > 0.0;

    public static bool IsFrequencyAgilityActive(in RfEmission emission) =>
        (emission.EccmFlags & RfEccmCapabilities.FrequencyAgility) != 0 &&
        emission.HopSetSize > 1 && double.IsFinite(emission.BandwidthHz) && emission.BandwidthHz > 0.0;

    /// <summary>True when PriJitter actually staggers this waveform's non-CW positive PRF.</summary>
    public static bool IsPriJitterActive(in WaveformConfig waveform) =>
        (waveform.EccmFlags & RfEccmCapabilities.PriJitter) != 0 &&
        waveform.PrfRegime != RfPrfRegime.Cw && double.IsFinite(waveform.PrfHz) && waveform.PrfHz > 0.0;

    /// <summary>
    /// Computes coherent / pulse-compression processing gain G_p = max(1, B * tau_pulse) * N_pulses
    /// for pulsed waveforms, or B * dwell for coherent CW/LPI integration. Non-coherent waveforms get 1.
    /// </summary>
    public static double ComputeProcessingGainLin(in WaveformConfig waveform, double dwellS)
    {
        ValidateWaveform(in waveform);
        if (!double.IsFinite(dwellS) || dwellS <= 0.0)
        {
            throw new ArgumentOutOfRangeException(nameof(dwellS));
        }

        return ComputeProcessingGainLin(
            waveform.Coherence,
            waveform.WaveformKind,
            waveform.PrfRegime,
            waveform.BandwidthHz,
            waveform.PrfHz,
            waveform.PulseWidthS,
            dwellS);
    }

    internal static double ComputeProcessingGainLin(
        RfCoherenceMode coherence,
        RfWaveformKind waveformKind,
        RfPrfRegime prfRegime,
        double bandwidthHz,
        double prfHz,
        double pulseWidthS,
        double dwellS)
    {
        if (coherence == RfCoherenceMode.NonCoherent)
        {
            return 1.0;
        }

        // Coherent CW has no pulse train to count; its post-detection integration gain is
        // the time-bandwidth product over the dwell. LPI agile uses the same coherent dwell.
        if (waveformKind == RfWaveformKind.LpiAgile || prfRegime == RfPrfRegime.Cw)
        {
            return Math.Max(1.0, bandwidthHz * dwellS);
        }

        double pulseCompression = Math.Max(1.0, bandwidthHz * pulseWidthS);
        double pulses = Math.Max(1.0, prfHz * dwellS);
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
            !double.IsFinite(dwell.EffectiveGainLin) || dwell.EffectiveGainLin <= 0.0 ||
            !double.IsFinite(dwell.BeamwidthScale) || dwell.BeamwidthScale < 0.0 ||
            (dwell.BeamwidthScale > 0.0 && dwell.BeamwidthScale < 1.0))
        {
            throw new ArgumentOutOfRangeException(nameof(dwell));
        }

        ComputeEmittedCarrier(in waveform, dwell.ScheduleStep,
            out double centerFrequencyHz, out double emittedBandwidthHz, out double emittedPrfHz);

        double dutyCycle = waveform.PrfRegime == RfPrfRegime.Cw
            ? 1.0
            : Math.Clamp(emittedPrfHz * waveform.PulseWidthS, 0.0, 1.0);

        double sidelobeClamped = Math.Min(aperture.Antenna.SidelobeGainLin, dwell.EffectiveGainLin);
        double beamwidthScale = dwell.BeamwidthScale <= 0.0 ? 1.0 : dwell.BeamwidthScale;
        double emittedHalfBeamwidthRad = Math.Min(Math.PI, aperture.Antenna.HalfBeamwidthRad * beamwidthScale);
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
            CenterFrequencyHz = centerFrequencyHz,
            BandwidthHz = emittedBandwidthHz,
            PrfHz = waveform.PrfRegime == RfPrfRegime.Cw ? 0.0 : emittedPrfHz,
            PulseWidthS = waveform.PulseWidthS,
            DwellS = dwell.DwellS,
            DutyCycleLin = dutyCycle,
            HopSetSize = waveform.HopSetSize,
            PeakPowerW = waveform.PeakPowerW * dwell.AllocatedTrFraction,
            Antenna = new RfAntennaPattern
            {
                MainlobeGainLin = dwell.EffectiveGainLin,
                HalfBeamwidthRad = emittedHalfBeamwidthRad,
                SidelobeGainLin = sidelobeClamped,
            },
            BeamwidthScale = beamwidthScale,
            SystemLossLin = waveform.SystemLossLin,
            Deception = waveform.Deception,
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

    /// <summary>
    /// Processing gain of the waveform as actually emitted for a scheduled dwell, including
    /// FrequencyAgility channel bandwidth and PriJitter PRF stagger. The config-only
    /// <see cref="ComputeProcessingGainLin(in WaveformConfig, double)"/> overload remains the
    /// nominal waveform helper for callers that do not have a scheduled dwell.
    /// </summary>
    public static double ComputeEmittedProcessingGainLin(in WaveformConfig waveform, in ScheduledDwell dwell)
    {
        ValidateWaveform(in waveform);
        if (!double.IsFinite(dwell.DwellS) || dwell.DwellS <= 0.0)
        {
            throw new ArgumentOutOfRangeException(nameof(dwell));
        }

        ComputeEmittedCarrier(in waveform, dwell.ScheduleStep,
            out _, out double emittedBandwidthHz, out double emittedPrfHz);
        return ComputeProcessingGainLin(
            waveform.Coherence,
            waveform.WaveformKind,
            waveform.PrfRegime,
            emittedBandwidthHz,
            emittedPrfHz,
            waveform.PulseWidthS,
            dwell.DwellS);
    }

    private static void ComputeEmittedCarrier(
        in WaveformConfig waveform,
        uint scheduleStep,
        out double centerFrequencyHz,
        out double emittedBandwidthHz,
        out double emittedPrfHz)
    {
        centerFrequencyHz = waveform.CenterFrequencyHz;
        emittedBandwidthHz = waveform.BandwidthHz;
        emittedPrfHz = waveform.PrfHz;
        if ((waveform.EccmFlags & RfEccmCapabilities.FrequencyAgility) != 0 &&
            waveform.HopSetSize > 1 && waveform.BandwidthHz > 0.0)
        {
            // HopSetSize guard-spaced channels spanning waveform.BandwidthHz.
            int hops = waveform.HopSetSize;
            double spacing = waveform.BandwidthHz / hops;
            double hopIndex = scheduleStep % hops;
            centerFrequencyHz = waveform.CenterFrequencyHz + ((hopIndex - (0.5 * (hops - 1))) * spacing);
            emittedBandwidthHz = Math.Max(1.0, 0.8 * spacing);
        }

        if ((waveform.EccmFlags & RfEccmCapabilities.PriJitter) != 0 &&
            waveform.PrfRegime != RfPrfRegime.Cw && waveform.PrfHz > 0.0)
        {
            double jitter = (scheduleStep & 7u) switch
            {
                0u => -0.08,
                1u => 0.03,
                2u => -0.02,
                3u => 0.06,
                4u => -0.05,
                5u => 0.02,
                6u => -0.07,
                _ => 0.08,
            };
            emittedPrfHz = waveform.PrfHz * (1.0 + jitter);
        }
    }

    internal static void ValidateWaveform(in WaveformConfig w)
    {
        const RfBand ValidBandsMask =
            RfBand.Vhf | RfBand.Uhf | RfBand.L | RfBand.S | RfBand.C |
            RfBand.X | RfBand.Ku | RfBand.K | RfBand.Ka | RfBand.W;

        if (w.Band == RfBand.None || (w.Band & ~ValidBandsMask) != 0 ||
            (w.EccmFlags & ~RfDefinitionValidation.AllEccmFlags) != 0 ||
            !Enum.IsDefined(w.WaveformKind) ||
            w.WaveformKind is RfWaveformKind.ReservedSar or RfWaveformKind.ReservedGmti or RfWaveformKind.PassiveReturn ||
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
            (w.PrfRegime != RfPrfRegime.Cw && w.PrfHz > 0.0 && (w.PulseWidthS * w.PrfHz) > 1.0 + 1e-12) ||
            (IsPriJitterActive(in w) && (w.PulseWidthS * w.PrfHz * 1.08) > 1.0 + 1e-12) ||
            (IsFrequencyAgilityActive(in w) &&
             (w.CenterFrequencyHz - (0.5 * (w.HopSetSize - 1) * (w.BandwidthHz / w.HopSetSize))) <= 0.0) ||
            !double.IsFinite(w.PeakPowerW) || w.PeakPowerW < 0.0 ||
            !double.IsFinite(w.SystemLossLin) || w.SystemLossLin <= 0.0 ||
            !double.IsFinite(w.Deception.RangeOffsetM) ||
            !double.IsFinite(w.Deception.DopplerOffsetMps) ||
            !double.IsFinite(w.Deception.AmModDepth) ||
            !double.IsFinite(w.Deception.CrossEyeGainRatio) ||
            !double.IsFinite(w.Deception.CrossEyePhaseRad))
        {
            throw new ArgumentOutOfRangeException(nameof(w));
        }
    }
}
