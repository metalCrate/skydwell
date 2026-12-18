using System;
using SimCore.Contracts;

namespace SimCore;

/// <summary>
/// Configuration for Stage 3B <see cref="CounterCountermeasureGate"/>.
/// </summary>
public readonly struct CcmConfig
{
    public double SlbGuardRatioLin { get; init; }
    public double SlcNullDepthLin { get; init; }
    public double LeadingEdgeRangeGateM { get; init; }
    public double RangeRateConsistencyTolMps { get; init; }
    public double ConicalScanAmSensitivityRad { get; init; }
    public double CrossEyeAngleScaleRad { get; init; }
    public double CrossEyePhaseAnomalyTolRad { get; init; }
    public bool BypassCcmGates { get; init; }

    /// <summary>Legacy world-radar CCM defaults (pre-per-radar authoring); preserved for assets that omit overrides.</summary>
    public static CcmConfig LegacyRadarDefault => new()
    {
        SlbGuardRatioLin = 4.0,
        SlcNullDepthLin = 0.01,
        LeadingEdgeRangeGateM = 75.0,
        RangeRateConsistencyTolMps = 40.0,
        ConicalScanAmSensitivityRad = 0.1,
        CrossEyeAngleScaleRad = 0.05,
        CrossEyePhaseAnomalyTolRad = 0.3,
    };
}

/// <summary>
/// Stage 3B: Pure, stateless, zero-allocation ECM/ECCM arbitration kernel
/// (SLB/SLC, RGPO leading-edge, VGPO consistency, ConicalScan AM vs Monopulse + CrossEye, and HOJ strobe fallback).
/// </summary>
public static class CounterCountermeasureGate
{
    /// <summary>
    /// Evaluates <paramref name="detections"/> through ECCM gates for <paramref name="receiver"/>,
    /// writing <see cref="CcmOutcome"/> entries to <paramref name="outcomes"/>.
    /// </summary>
    public static int Evaluate(
        ReadOnlySpan<RfDetection> detections,
        in RfReceiverSpec receiver,
        in CcmConfig config,
        double expectedTrackRangeRateMps,
        double auxGuardPowerRatioLin,
        Span<CcmOutcome> outcomes)
    {
        // Legacy batch-scalar overload: applies the supplied expected track range-rate and
        // auxiliary guard ratio to every detection, preserving existing callers. New code
        // should use the per-detection overload below so one sidelobe trip or one track's
        // expected rate cannot affect unrelated detections in the same dwell.
        return EvaluateCore(detections, in receiver, in config, useBatchFallback: true,
            expectedTrackRangeRateMps, auxGuardPowerRatioLin, outcomes);
    }

    /// <summary>
    /// Per-detection CCM evaluation (R2-D-1/#26): each detection supplies its own
    /// <see cref="RfDetection.AuxGuardPowerRatioLin"/> and, when
    /// <see cref="RfDetection.HasExpectedTrackRangeRate"/> is set,
    /// <see cref="RfDetection.ExpectedTrackRangeRateMps"/>. Detections without an expected
    /// track rate skip only the range-rate consistency rejection while still receiving the
    /// VGPO Doppler shift and all other gates.
    /// </summary>
    public static int Evaluate(
        ReadOnlySpan<RfDetection> detections,
        in RfReceiverSpec receiver,
        in CcmConfig config,
        Span<CcmOutcome> outcomes)
    {
        return EvaluateCore(detections, in receiver, in config, useBatchFallback: false,
            0.0, 0.0, outcomes);
    }

    private static int EvaluateCore(
        ReadOnlySpan<RfDetection> detections,
        in RfReceiverSpec receiver,
        in CcmConfig config,
        bool useBatchFallback,
        double expectedTrackRangeRateMps,
        double auxGuardPowerRatioLin,
        Span<CcmOutcome> outcomes)
    {
        if (!Enum.IsDefined(receiver.AngleTracker) ||
            !double.IsFinite(receiver.CenterFrequencyHz) || receiver.CenterFrequencyHz <= 0.0 ||
            (useBatchFallback &&
             (!double.IsFinite(expectedTrackRangeRateMps) ||
              !double.IsFinite(auxGuardPowerRatioLin) || auxGuardPowerRatioLin < 0.0)))
        {
            throw new ArgumentOutOfRangeException(nameof(receiver));
        }

        ValidateConfig(in config);

        if (outcomes.Length < detections.Length)
        {
            throw new ArgumentException("Outcomes buffer is too small.", nameof(outcomes));
        }

        for (int i = 0; i < detections.Length; i++)
        {
            RfDetection chk = detections[i];
            if (!Enum.IsDefined(chk.Kind) ||
                !double.IsFinite(chk.RangeM) || chk.RangeM < 0.0 ||
                !double.IsFinite(chk.AzRad) ||
                !double.IsFinite(chk.ElRad) ||
                !double.IsFinite(chk.DopplerHz) ||
                !double.IsFinite(chk.RangeSigmaM) || chk.RangeSigmaM < 0.0 ||
                !double.IsFinite(chk.AngleSigmaRad) || chk.AngleSigmaRad < 0.0 ||
                !double.IsFinite(chk.DopplerSigmaHz) || chk.DopplerSigmaHz < 0.0 ||
                !double.IsFinite(chk.SinrLin) || !double.IsFinite(chk.SnrLin) || !double.IsFinite(chk.JsRatioLin) ||
                !double.IsFinite(chk.MainlobeJsRatioLin) || chk.MainlobeJsRatioLin < 0.0 ||
                !double.IsFinite(chk.SidelobeJsRatioLin) || chk.SidelobeJsRatioLin < 0.0 ||
                !double.IsFinite(chk.LeadingEdgeOffsetM) ||
                !double.IsFinite(chk.VelocityGateOffsetMps) ||
                !double.IsFinite(chk.ConicalScanAmDepth) || chk.ConicalScanAmDepth < 0.0 ||
                !double.IsFinite(chk.CrossEyeGainRatio) || chk.CrossEyeGainRatio < 0.0 ||
                !double.IsFinite(chk.MonopulseQuadratureAnomalyRad) ||
                !double.IsFinite(chk.AuxGuardPowerRatioLin) || chk.AuxGuardPowerRatioLin < 0.0 ||
                !double.IsFinite(chk.ExpectedTrackRangeRateMps))
            {
                throw new ArgumentOutOfRangeException(nameof(detections));
            }
        }

        double wavelengthM = RfMath.SpeedOfLightMps / receiver.CenterFrequencyHz;

        for (int i = 0; i < detections.Length; i++)
        {
            RfDetection d = detections[i];
            // Q_anom is documented in [-pi, pi]; wrap defensively so direct callers supplying
            // an equivalent unwrapped phase see the same PhaseAnomaly decision as the old gate.
            double qAnom = WrapAnglePi(d.MonopulseQuadratureAnomalyRad);

            RfEccmCapabilities eccm = receiver.EccmFlags | d.EccmFlags;
            bool bypass = config.BypassCcmGates;
            double auxGuard = useBatchFallback ? auxGuardPowerRatioLin : d.AuxGuardPowerRatioLin;
            double expectedRangeRate = useBatchFallback ? expectedTrackRangeRateMps : d.ExpectedTrackRangeRateMps;
            bool hasExpectedRangeRate = useBatchFallback || d.HasExpectedTrackRangeRate;

            // 1. SLB (Sidelobe Blanking): blank pulsed detections when auxiliary guard channel exceeds mainlobe.
            if (!bypass && (eccm & RfEccmCapabilities.SidelobeBlanking) != 0 && auxGuard > config.SlbGuardRatioLin)
            {
                outcomes[i] = new CcmOutcome
                {
                    Detection = d,
                    Accepted = false,
                    RejectionReason = ReasonCode.SpectralRatioMismatch,
                };
                continue;
            }

            // 2. SLC (Sidelobe Cancellation): attenuate only the sidelobe noise-jammer component.
            // Mainlobe self-screening jamming remains in both JsRatioLin and the SINR denominator.
            // Legacy/manual detections that do not carry the main/side split keep the historical
            // interpretation of their total JsRatioLin as sidelobe jamming.
            if (!bypass && (eccm & RfEccmCapabilities.SidelobeCancellation) != 0 &&
                (d.JsRatioLin > 0.0 || d.MainlobeJsRatioLin > 0.0 || d.SidelobeJsRatioLin > 0.0))
            {
                double mainlobeJs = d.MainlobeJsRatioLin;
                double sidelobeJs = d.SidelobeJsRatioLin;
                if (mainlobeJs == 0.0 && sidelobeJs == 0.0)
                {
                    sidelobeJs = d.JsRatioLin;
                }

                double improvedSidelobeJs = sidelobeJs * config.SlcNullDepthLin;
                double improvedJs = mainlobeJs + improvedSidelobeJs;
                double boost = (1.0 + d.JsRatioLin) / Math.Max(1e-12, 1.0 + improvedJs);
                d = d with
                {
                    JsRatioLin = improvedJs,
                    MainlobeJsRatioLin = mainlobeJs,
                    SidelobeJsRatioLin = improvedSidelobeJs,
                    SinrLin = d.SinrLin * boost,
                };
            }

            // 3. RGPO walk-off vs Leading-Edge rejection.
            if ((d.Mask & MeasurementMask.Range) != 0 && Math.Abs(d.LeadingEdgeOffsetM) > 0.0)
            {
                if (!bypass && (eccm & RfEccmCapabilities.LeadingEdge) != 0 && Math.Abs(d.LeadingEdgeOffsetM) > config.LeadingEdgeRangeGateM)
                {
                    outcomes[i] = new CcmOutcome
                    {
                        Detection = d,
                        Accepted = false,
                        RejectionReason = ReasonCode.KinematicGateMismatch,
                    };
                    continue;
                }

                d = d with { RangeM = Math.Max(1.0, d.RangeM + d.LeadingEdgeOffsetM) };
            }

            // 4. VGPO walk-off vs Range-Rate / Doppler consistency check.
            if (Math.Abs(d.VelocityGateOffsetMps) > 0.0 && (d.Mask & MeasurementMask.Doppler) != 0)
            {
                double measuredRangeRate = (-0.5 * d.DopplerHz * wavelengthM) + d.VelocityGateOffsetMps;
                if (!bypass && (eccm & RfEccmCapabilities.RangeDopplerConsistency) != 0 &&
                    hasExpectedRangeRate &&
                    Math.Abs(measuredRangeRate - expectedRangeRate) > config.RangeRateConsistencyTolMps)
                {
                    outcomes[i] = new CcmOutcome
                    {
                        Detection = d,
                        Accepted = false,
                        RejectionReason = ReasonCode.KinematicGateMismatch,
                    };
                    continue;
                }

                double dopplerShiftHz = (-2.0 * d.VelocityGateOffsetMps) / wavelengthM;
                d = d with { DopplerHz = d.DopplerHz + dopplerShiftHz };
            }

            // 5. Angle tracker vulnerability: Conical-Scan AM vs Monopulse immunity + Cross-Eye.
            double angleBiasRad = 0.0;
            if (d.ConicalScanAmDepth > 0.0 || d.CrossEyeGainRatio > 0.0)
            {
                if (receiver.AngleTracker == RfAngleTrackerKind.ConicalScan && d.ConicalScanAmDepth > 0.0)
                {
                    angleBiasRad += d.ConicalScanAmDepth * config.ConicalScanAmSensitivityRad;
                }

                if (d.CrossEyeGainRatio > 0.0)
                {
                    double g = d.CrossEyeGainRatio;
                    // cos(phi) = cos(pi + anomaly) = -cos(anomaly)
                    double cosPhi = -Math.Cos(qAnom);
                    double denom = 1.0 + (g * g) + (2.0 * g * cosPhi);
                    double crossEyeFactor = SimMath.SafeDiv(1.0 - (g * g), Math.Max(0.05, denom), 0.0);

                    if (!bypass && (eccm & RfEccmCapabilities.PhaseAnomaly) != 0 &&
                        Math.Abs(qAnom) <= config.CrossEyePhaseAnomalyTolRad &&
                        g > 0.7)
                    {
                        outcomes[i] = new CcmOutcome
                        {
                            Detection = d,
                            Accepted = false,
                            RejectionReason = ReasonCode.SpectralRatioMismatch,
                        };
                        continue;
                    }

                    angleBiasRad += config.CrossEyeAngleScaleRad * crossEyeFactor;
                }
            }

            if (angleBiasRad != 0.0)
            {
                d = d with { AzRad = d.AzRad + angleBiasRad };
            }

            // 6. HOJ fallback when mainlobe noise denies range/Doppler detection.
            bool hojFallback = false;
            if (d.Kind == RfMeasurementKind.AngleOnlyStrobe)
            {
                hojFallback = (eccm & RfEccmCapabilities.HomeOnJam) != 0 && d.JsRatioLin > 1.0;
            }
            else if (d.JsRatioLin > 1.0 && d.SinrLin < 1.0)
            {
                if (!bypass && (eccm & RfEccmCapabilities.HomeOnJam) == 0)
                {
                    outcomes[i] = new CcmOutcome
                    {
                        Detection = d,
                        Accepted = false,
                        RejectionReason = ReasonCode.BurnThroughSnr,
                    };
                    continue;
                }

                if ((eccm & RfEccmCapabilities.HomeOnJam) != 0)
                {
                    hojFallback = true;
                    d = d with
                    {
                        Kind = RfMeasurementKind.AngleOnlyStrobe,
                        Mask = MeasurementMask.Azimuth | MeasurementMask.Elevation,
                        RangeM = 0.0,
                        DopplerHz = 0.0,
                        RangeSigmaM = 0.0,
                        DopplerSigmaHz = 0.0,
                    };
                }
            }

            outcomes[i] = new CcmOutcome
            {
                Detection = d,
                Accepted = true,
                RejectionReason = ReasonCode.None,
                HojFallback = hojFallback,
                InducedAngleBiasRad = angleBiasRad,
            };
        }

        return detections.Length;
    }

    /// <summary>Validates CCM gate thresholds/shape shared by kernel callers and authored seeker configs.</summary>
    public static void ValidateConfig(in CcmConfig config)
    {
        if (!double.IsFinite(config.SlbGuardRatioLin) || config.SlbGuardRatioLin <= 0.0 ||
            !double.IsFinite(config.SlcNullDepthLin) || config.SlcNullDepthLin <= 0.0 || config.SlcNullDepthLin > 1.0 ||
            !double.IsFinite(config.LeadingEdgeRangeGateM) || config.LeadingEdgeRangeGateM <= 0.0 ||
            !double.IsFinite(config.RangeRateConsistencyTolMps) || config.RangeRateConsistencyTolMps <= 0.0 ||
            !double.IsFinite(config.ConicalScanAmSensitivityRad) || config.ConicalScanAmSensitivityRad < 0.0 ||
            !double.IsFinite(config.CrossEyeAngleScaleRad) || config.CrossEyeAngleScaleRad < 0.0 ||
            !double.IsFinite(config.CrossEyePhaseAnomalyTolRad) || config.CrossEyePhaseAnomalyTolRad < 0.0)
        {
            throw new ArgumentOutOfRangeException(nameof(config));
        }
    }

    private static double WrapAnglePi(double angle)
    {
        double a = angle % (2.0 * Math.PI);
        if (a > Math.PI)
        {
            a -= 2.0 * Math.PI;
        }
        else if (a < -Math.PI)
        {
            a += 2.0 * Math.PI;
        }

        return a;
    }
}
