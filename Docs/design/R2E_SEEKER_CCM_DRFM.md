# R2-E Seeker CCM and Collocated DRFM Note

Status: **verified partial slice** of audit #34 / R2-E in Phase 3E batch B27 (review #717 approved
`09c43d6`, findings none; SARH seeker collocated DRFM observable extraction and
`CounterCountermeasureGate` processing).
Audit #34 remains **Partial**:
- rear/direct reference reception still ignores noise jamming (and its own noise power),
- bistatic chaff resolution cell/channel coding (`R2-E` item 3 / #14) is not implemented in this
  batch, and
- seeker gate thresholds use fixed `SarhSeekerKernel.DefaultCcmConfig`; per-seeker authored CCM
  configuration is not added here.

## Problem

`SarhSeekerKernel.EvaluateTarget` already counted in-band wideband noise jamming in its physical
SINR denominator (R1-E3), but never consumed `DrfmRepeater` emissions or any deception observables.
A collocated DRFM pod therefore had no effect on the SARH seeker's angle/range/Doppler
measurements, and monopulse/conical-scan tracker vulnerability was not applied on the seeker path.

## Model

- **Identity-free association:** after a candidate target return is detected, `EvaluateTarget`
  scans the tick's `busEmissions` for `DrfmRepeater` or `NoiseJammer` emissions that (a) frequency
  overlap `spec.Receiver`, (b) arrive inside the seeker receive mainlobe
  (`dot(jammerDir, receiveBoresightWorld) >= cos(rxHalfBeam)`), and (c) are angularly collocated
  with the target return inside that beam (`dot(jammerDir, u2) >= cos(rxHalfBeam)`). No emitter
  identity/`EntityHandle` equality is consulted. `NoiseJammer` contributes only AM/cross-eye
  observables (RGPO/VGPO offsets stripped, as in `FrontEndReceiver`); `DrfmRepeater` contributes
  range, Doppler, AM and cross-eye terms.
- **Measured observables:** the seeker constructs an `RfDetection` from its own measured values
  (measured Az/El/Doppler after Gaussian measurement noise; bistatic range `r1+r2` when range is
  valid; `Mask` includes Azimuth/Elevation plus Range when PRF regime is LPRF/MPRF and Doppler when
  the seeker receiver is `CoherentPulseDoppler`; `SinrLin`/`SnrLin`/sigmas from the physical
  budget). Deception enters only as the observed terms `LeadingEdgeOffsetM = RangeOffsetM`,
  `VelocityGateOffsetMps = 0.5 * DopplerOffsetMps * f_emission / f_receiver` (see VGPO conversion
  below), `ConicalScanAmDepth = AmModDepth`,
  `CrossEyeGainRatio = CrossEyeGainRatio`, and wrapped quadrature anomaly
  `Q_anom = wrap(CrossEyePhaseRad - pi)` when gain > 0. Noise-power `JsRatioLin`,
  `MainlobeJsRatioLin`, `SidelobeJsRatioLin`, `AuxGuardPowerRatioLin` are zero on this gate input:
  wideband noise power continues to act through the physical SINR denominator; seeker SLC/HOJ
  fallback is not added in this slice. `HasExpectedTrackRangeRate=false` (no range-rate consistency
  rejection yet), so RGPO/VGPO decisions here use the capability gates and measured Doppler shift
  only. `RfDetection.Deception` is left default; the gate reads only measured fields.
- **CCM gate:** the constructed detection is passed through the shared
  `CounterCountermeasureGate.Evaluate(detections, receiver, DefaultCcmConfig, outcomes)` per-detection
  overload with a fixed `SarhSeekerKernel.DefaultCcmConfig` (`SlbGuardRatioLin=4`,
  `SlcNullDepthLin=0.01`, `LeadingEdgeRangeGateM=75`, `RangeRateConsistencyTolMps=40`,
  `ConicalScanAmSensitivityRad=0.1`, `CrossEyeAngleScaleRad=0.05`, `CrossEyePhaseAnomalyTolRad=0.3`,
  `BypassCcmGates=false`). No heaps: detection/outcome buffers are `stackalloc` length 1.
  - Rejected detections return `Detected=false`, `CcmRejected=true` and
    `CcmRejectionReason` (`KinematicGateMismatch` for RGPO leading-edge over gate when receiver has
    `LeadingEdge`; `SpectralRatioMismatch` for high-gain near-anti-phase cross-eye when receiver
    has `PhaseAnomaly`); the kernel does not lock on that return and returns no target estimate.
  - Accepted detections use the gate's returned `AzRad`/`ElRad`/`DopplerHz`. A conical-scan
    receiver accumulates `AmDepth * ConicalScanAmSensitivityRad` angle bias; a monopulse receiver
    is immune to the AM term (`InducedAngleBiasRad=0` for pure AM). Cross-eye applies the shared
    gain/phase-dependent angle bias to an unprotected receiver. The biased measured LOS/Doppler
    then feeds the existing LOS filtering and PN/closing-speed estimate, so the seeker can be
    steered by the deception exactly as a physical angle/Doppler error would. **VGPO conversion:**
    the authored bistatic path-rate offset `V = DopplerOffsetMps` is passed to the shared gate as
    the monostatic-equivalent `Vg = 0.5 * V * f_emission / f_receiver`; the gate's Doppler shift
    `-2*Vg/lambda_receiver` equals `-V/lambda_emission`, so the seeker's measured path rate
    (`-lambda_emission * Doppler`) shifts by exactly `+V` (Doppler by `-V/lambda_emission`),
    including when `receiver.CenterFrequencyHz` differs from `emission.CenterFrequencyHz`.
- **Diagnostics:** `SarhSeekerDiagnostics` adds trailing fields `CcmInducedAngleBiasRad`,
  `CcmRejected`, `CcmRejectionReason`, `CcmDeceptionObserved` (not hashed world state). Existing
  `Detected`, `SinrLin`, `SnrLin`, `AngleSigmaRad`, `DopplerSigmaHz`, `RangeValid`,
  `BistaticRangeM` remain.
- **Unchanged:** illuminator selection/culling, target return budget, noise-jammer power in SINR,
  gimbal/Doppler gates, chaff partition/extinction, LOS/blending, closing-speed estimation,
  guidance estimate construction and world state layout. Legacy runs with no collocated
  DRFM/AM/cross-eye emissions produce identical detections/state/RNG as before; RNG draw order is
  unchanged (the gate uses no RNG and is called after the existing three measurement draws).
  Reference and Pk assets/digests are unchanged.
- **Still open (#34 Partial):** rear/direct reference noise/jamming handling remains as before;
  bistatic chaff/channel coding (#14) and per-seeker authored CCM config are not part of this
  batch; noise-jammer SLC/HOJ gate behavior on the seeker path is not enabled.

## Verification

- New `SarhSeekerTests.SeekerCcmConsumesCollocatedDrfmObservablesAndAppliesAngleTrackerGates`:
  bistatic geometry with clear terrain and bypassed detection threshold. A collocated in-band
  `DrfmRepeater` with `AmModDepth=0.5` leaves a monopulse seeker's measured LOS bit-identical to
  its no-jammer baseline (`CcmInducedAngleBiasRad=0`, `CcmDeceptionObserved=true`); the same
  emission biases a conical-scan seeker by `0.5*0.1 = 0.05 rad` and changes its measured LOS
  (`dot(baseline, biased) < cos(0.02)`). A non-collocated DRFM is not observed and leaves state
  identical. `RangeOffsetM=500` with a `LeadingEdge`-capable receiver is rejected
  (`KinematicGateMismatch`, no detection) while the unprotected monopulse seeker still detects.
  Cross-eye `(gain 0.9, phase pi+0.05)` biases an unprotected monopulse seeker
  (`CcmInducedAngleBiasRad != 0`) and is rejected by a `PhaseAnomaly`-capable receiver
  (`SpectralRatioMismatch`, no detection). VGPO `DopplerOffsetMps = 25` shifts measured path rate
  by `+25 m/s` and measured Doppler by `-25/lambda_emission`; a receiver center offset
  (`10.001 GHz` receiver center, 10 MHz bandwidth vs 10 GHz emission) still yields `+25 m/s` path-rate shift via the frequency-ratio
  conversion.
- Lead gate on `a4bda40`: format pass; Release 0w/0e; SarhSeeker 21/21; full standard 505/501/0/4;
  SIM_INVARIANTS 507/503/0/4; config hash `0xf2e7be50c99d562e` unchanged; Pk digest
  `0xae489b757e6733c4` unchanged, allocation/timing PASS 985.5 ms; analyzer fixtures pass;
  post-fix benchmark n=130 radars on mean 1.179 ms, p50 1.130, p99 1.819, max 11.019, alloc
  15,144 B; off mean 0.128, p50 0.126, p99 0.190, alloc 4,640 B, gen0=0.
