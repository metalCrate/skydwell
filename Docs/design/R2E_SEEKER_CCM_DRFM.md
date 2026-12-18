# R2-E Seeker CCM and Collocated DRFM Note

Status: verified partial slice of audit #34 / R2-E: B27 (review #717 approved `09c43d6`) added SARH
seeker collocated DRFM observable extraction and `CounterCountermeasureGate` processing; B28 adds
per-seeker `seeker.ccm:` authoring/section13 (review #724 approved `eda27a9`, findings none).
Audit #34 remains Partial pending
illuminator channel-code matching/flood-HOJ bypass (#14) and seeker-side HOJ/SLC gate fallback:
- the bistatic chaff resolution cell (`R1+R2` path range, receiver angle, bistatic path-rate
  Doppler) is implemented in `ChaffObscuration.PartitionInCellBistaticRcsM2` and wired through
  `SimWorld.UpdateSarhOrdnance` (B29; see `Docs/design/R2E_BISTATIC_CHAFF_CELL.md`); tuned
  frequency/channel-code illuminator matching with explicit flood/HOJ bypass is not yet added, and
- seeker-side HOJ/SLC gate fallback is not enabled (noise-power Js fields are zero on the seeker
  gate input; noise continues to act through the physical SINR denominator).
Rear/direct-reference noise handling is **not** an open item here: R1-E3 already constrains noise
jammers on the rear pattern by horizon/terrain/atmosphere/chaff and requires rear-reference
`SINR >= 1` against thermal noise plus that jamming (`EvaluateRearReference`). Seeker CCM
thresholds default to `SarhSeekerKernel.DefaultCcmConfig` and may be overridden per seeker via
`seeker.ccm:` (B28).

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
  `CounterCountermeasureGate.Evaluate(detections, receiver, spec.CcmConfig, outcomes)` per-detection
  overload; `spec.CcmConfig` defaults to `SarhSeekerKernel.DefaultCcmConfig` (`SlbGuardRatioLin=4`,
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
- **Per-seeker CCM authoring (B28):** `SarhSeekerSpec` gains `CcmConfig CcmConfig` (default
  `SarhSeekerKernel.DefaultCcmConfig`) and optional constructor argument; `CounterCountermeasureGate.
  ValidateConfig` is shared by the gate and spec validation. Optional `seeker.ccm:` YAML mapping
  accepts `slb_guard_ratio_lin`, `slc_null_depth_lin`, `leading_edge_range_gate_m`,
  `range_rate_consistency_tol_mps`, `conical_scan_am_sensitivity_rad`,
  `cross_eye_angle_scale_rad`, `cross_eye_phase_anomaly_tol_rad`, `bypass_ccm_gates`; any omitted
  field inherits the default, unknown keys/invalid thresholds fail bake. It bakes to optional
  role-local binary section id 13 for `Ordnance` (flags=0, version=1, 57 bytes: seven `f64` + one
  strict 0/1 `u8` bypass flag), valid only alongside SARH seeker section 7; absent mapping emits no
  section, keeping legacy packs byte-identical. `EvaluateTarget` passes `spec.CcmConfig` to the
  gate. A higher authored `conical_scan_am_sensitivity_rad` scales conical-scan AM bias; authored
  `bypass_ccm_gates: true` lets a `LeadingEdge` receiver accept RGPO.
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
- **Still open (#34 Partial):** tuned frequency/channel-code illuminator matching with an explicit
  flood/HOJ bypass (`#14`) remains open; the bistatic chaff resolution cell is implemented in B29
  (see `Docs/design/R2E_BISTATIC_CHAFF_CELL.md`). Noise-jammer SLC/HOJ gate behavior on the seeker
  path is not enabled; rear/direct-reference noise handling remains the R1-E3 pattern/SINR
  behavior (not reworked here).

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
  conversion. Per-seeker CCM: `ConicalScanAmSensitivityRad=0.2` doubles conical AM bias to 0.1 rad;
  `BypassCcmGates=true` lets a `LeadingEdge` receiver accept the 500 m RGPO return.
- `ReferenceConfigTests.SarhSeekerCcmOptionalSectionBakesAndLoadsLegacyAndAuthored`: legacy
  `cold-war/sarh-missile.yaml` loads default CCM thresholds; injecting `seeker.ccm:
  {conical_scan_am_sensitivity_rad: 0.22, leading_edge_range_gate_m: 120.0, bypass_ccm_gates: true}`
  bakes a different-length pack that loads those values with other thresholds/receiver/gimbal
  intact; invalid `slc_null_depth_lin: 2.0` and unknown `unknown_gate` throw `InvalidDataException`.
  `Docs/ORDNANCE_SCHEMA.md` documents `seeker.ccm` and section 13.
- Lead gate on B28 candidate: format pass; Release 0w/0e; SarhSeeker 21/21; Reference 18/18; full
  standard 506/502/0/4; SIM_INVARIANTS 508/504/0/4; config hash `0xf2e7be50c99d562e` unchanged; Pk
  digest `0xae489b757e6733c4` unchanged, allocation/timing PASS 959.0 ms; analyzer fixtures pass;
  benchmark n=130 radars on mean 1.086 ms, p50 1.047, p99 1.531, max 8.372, alloc 15,144 B; off
  mean 0.130, p50 0.126, p99 0.192, alloc 4,640 B, gen0=0.
