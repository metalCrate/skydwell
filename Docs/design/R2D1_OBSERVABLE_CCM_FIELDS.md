# R2-D-1 Measured Deception Observables for CCM Note

Status: implemented as the first R2-D observable slice in Phase 3E batch B18. Audit #26 remains
**Partial**: per-detection SLB auxiliary-guard power and expected-track range-rate arrays (so one
sidelobe trip cannot blank mainlobe targets in the same dwell) and VGPO per-detection guard
plumbing remain open.

## Problem

`CounterCountermeasureGate` previously read the emitter's internal `RfDetection.Deception`
parameters directly (`RangeOffsetM`, `DopplerOffsetMps`, `AmModDepth`, `CrossEyeGainRatio`,
`CrossEyePhaseRad`). That is ground-truth deception configuration rather than what the radar can
measure, and it also required CCM validation to inspect emitter internals.

## Model

- `RfDetection` gains measured physical observables, all zero on a clean/un-deceived detection:
  - `LeadingEdgeOffsetM`: apparent pulse leading-edge walk-off (RGPO) measured in metres.
  - `VelocityGateOffsetMps`: apparent velocity-gate walk-off (VGPO) measured in m/s.
  - `ConicalScanAmDepth`: measured conical-scan amplitude-modulation depth (dimensionless).
  - `CrossEyeGainRatio`: measured cross-eye two-source amplitude ratio g.
  - `MonopulseQuadratureAnomalyRad`: measured quadrature phase anomaly
    `Q_anom = wrap(CrossEyePhaseRad - pi)` in `[-pi, pi]`; zero when no cross-eye gain is present.
- `FrontEndReceiver` extracts these observables from the physically associated deception waveform
  (RGPO/VGPO offsets stripped for noise jammers as before) and reports them on the detection. The
  legacy `Deception` field remains only as an emitter-truth diagnostic for telemetry/tests and is
  no longer read by `CounterCountermeasureGate`. Gates are keyed directly on measured observables
  (nonzero `LeadingEdgeOffsetM`/`VelocityGateOffsetMps`, or positive `ConicalScanAmDepth`/
  `CrossEyeGainRatio`) and do not consult the legacy `HasDeception` convenience flag either.
- CCM behaviour (unchanged in meaning): leading-edge rejection uses `|LeadingEdgeOffsetM| >
  LeadingEdgeRangeGateM` when the receiver has LeadingEdge ECCM; accepted RGPO shifts reported
  range by `LeadingEdgeOffsetM` only when Range is measured. Range-rate consistency uses
  `measuredRangeRate = -0.5*DopplerHz*wavelength + VelocityGateOffsetMps`; accepted VGPO shifts
  reported Doppler by `-2*VelocityGateOffsetMps/wavelength` only when Doppler is measured.
  Conical-scan AM bias uses measured `ConicalScanAmDepth * ConicalScanAmSensitivityRad` (monopulse
  is immune). Cross-eye computes the gain ratio `(1-g^2)/(1+g^2+2g cos(phi))` with
  `cos(phi) = -cos(Q_anom)`; PhaseAnomaly rejects when `|Q_anom| <= CrossEyePhaseAnomalyTolRad`
  and `g > 0.7`. Upfront validation now checks finite/non-negative measured observables rather
  than `Deception`.
- RWR/ESM detections and HOJ strobes emit zero observables (no deception measurement).
- **Still deferred (#26):** batch-scalar `auxGuardPowerRatioLin` and `expectedTrackRangeRateMps`
  in `CounterCountermeasureGate.Evaluate` remain per-dwell arguments; per-detection SLB guard
  ratios, VGPO expected-rate arrays and the corresponding world wiring are not yet implemented.
  #26 is therefore Partial, not Verified.

## Verification

- `FrontEndEccmTests.CcmGatesUseMeasuredObservablesNotEmitterDeceptionDiagnostic`: a detection with
  `Deception` set to huge RGPO/VGPO/AM/cross-eye truth but zero observables is accepted with no
  range/Doppler shift and zero angle bias under LeadingEdge+RangeDopplerConsistency+PhaseAnomaly
  and conical scan; conversely default `Deception` with measured LeadingEdgeOffsetM=500,
  VelocityGateOffsetMps=120, ConicalScanAmDepth=.8, CrossEyeGainRatio=.9, Q_anom=0 is rejected by
  LeadingEdge, RangeDopplerConsistency and PhaseAnomaly and biases conical scan by >0.1 rad but
  not monopulse.
- `FrontEndEccmTests` escort-DRFM/noise tests now also assert FE-extracted observable fields
  (500 m/100 m/s/.5 AM/.3 gain/Q_anom=1-pi for DRFM; noise strips range/Doppler and reports .4
  AM/.2 gain/Q_anom=.7-pi).
- Direct CCM test fixtures that previously set only `Deception` were updated to populate the
  measured observables (same expected outcomes; D2-logged test-only fixture update).
- Full standard 486/482/0/4; SIM_INVARIANTS 488/484/0/4; Pk digest baseline
  `0xae489b757e6733c4`, config hash `0xf2e7be50c99d562e` unchanged.
