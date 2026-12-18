# R2-D-1 Measured Deception Observables for CCM Note

Status: B18 observable decoupling verified (review #654 on `a2ad985`). B19 adds the remaining
per-detection SLB auxiliary-guard power and expected-track range-rate fields/overload plus world/Pk
wiring (candidate awaiting independent review). Audit #26 is complete once B19 is approved.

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
  `cos(phi) = -cos(Q_anom)` and the existing `Math.Max(0.05, denom)` denominator floor;
  PhaseAnomaly rejects when `|Q_anom| <= CrossEyePhaseAnomalyTolRad` and `g > 0.7`. CCM wraps
  `MonopulseQuadratureAnomalyRad` into `[-pi, pi]` defensively before the bias/phase test, so a
  direct caller supplying an equivalent unwrapped anomaly gets the same decision as the old
  gate, while `|Q_anom| = pi` is accepted as outside the tolerance. Upfront validation checks
  finite/non-negative measured observables rather than `Deception`.
- RWR/ESM detections and HOJ strobes emit zero observables (no deception measurement).
- **Per-detection guards (B19, R2-D-2):** `RfDetection` additionally carries
  `AuxGuardPowerRatioLin` (finite non-negative, default 0 = no auxiliary guard trip),
  `ExpectedTrackRangeRateMps` (finite) and `HasExpectedTrackRangeRate`. A new
  `CounterCountermeasureGate.Evaluate(detections, receiver, config, outcomes)` overload reads
  these per detection: SLB blanks only detections whose own `AuxGuardPowerRatioLin >
  SlbGuardRatioLin`; VGPO range-rate consistency rejects only detections with
  `HasExpectedTrackRangeRate=true` whose measured rate differs from their own
  `ExpectedTrackRangeRateMps` by more than tolerance; detections without an expected rate skip
  only that rejection while still receiving the VGPO Doppler shift and all other gates. Upfront
  validation covers the new fields atomically.
- **Legacy overload:** the previous
  `Evaluate(detections, receiver, config, expectedTrackRangeRateMps, auxGuardPowerRatioLin,
  outcomes)` overload is retained for backward compatibility and applies its batch scalars to
  every detection as before; existing tests/docs call it "legacy batch-scalar". Production
  `SimWorld.Rf` and `SimCli.PkEngagement` now call the per-detection overload.
- **World wiring:** `SimWorld.Rf` computes the expected range rate from the designated track and
  resolves the associated target handle: an explicit `RadarCommand.DesignatedTargetHint` wins;
  otherwise, when `DesignatedTrackId != 0`, the designated `TrackSlot.LastTargetHint` is used.
  `HasExpectedTrackRangeRate=true` with that rate is set on detections whose `Target` matches the
  resolved handle; other detections in the same dwell carry no expected rate and skip range-rate
  consistency. If a nonzero `DesignatedTrackId` has no resolvable handle, the legacy whole-dwell
  association is retained (all detections carry the expected rate) so a legal command never
  silently disables VGPO consistency. `AuxGuardPowerRatioLin` defaults to 0 because no auxiliary
  guard receiver is modeled in the world; SLB kernel behavior is exercised by tests. Pk sets the
  expected rate (and `HasExpectedTrackRangeRate=true`) on its detection scratch as before, with
  per-detection auxiliary guard default 0.

## Verification

- `FrontEndEccmTests.CcmGatesUseMeasuredObservablesNotEmitterDeceptionDiagnostic`: a detection with
  `Deception` set to huge RGPO/VGPO/AM/cross-eye truth but zero observables is accepted with no
  range/Doppler shift and zero angle bias under LeadingEdge+RangeDopplerConsistency+PhaseAnomaly
  and conical scan; conversely default `Deception` with measured observables triggers gates even
  when `HasDeception=false`: combined observed (LeadingEdgeOffsetM=500, VelocityGateOffsetMps=120,
  ConicalScanAmDepth=.8, CrossEyeGainRatio=.9, Q_anom=0) is rejected by LeadingEdge; a
  velocity-only variant is rejected by RangeDopplerConsistency; an AM-only variant biases
  conical scan by >0.1 rad and leaves monopulse unbiased; a cross-eye-only variant is rejected
  under PhaseAnomaly and biases monopulse >0.01 rad. Equivalent unwrapped `Q_anom=2*pi` still
  rejects under PhaseAnomaly, while boundary `Q_anom=pi` is accepted with positive bias.
- `FrontEndEccmTests` escort-DRFM/noise tests now also assert FE-extracted observable fields
  (500 m/100 m/s/.5 AM/.3 gain/Q_anom=1-pi for DRFM; noise strips range/Doppler and reports .4
  AM/.2 gain/Q_anom=.7-pi).
- Direct CCM test fixtures that previously set only `Deception` were updated to populate the
  measured observables (same expected outcomes; D2-logged test-only fixture update).
- Full standard 486/482/0/4; SIM_INVARIANTS 488/484/0/4; Pk digest baseline
  `0xae489b757e6733c4`, config hash `0xf2e7be50c99d562e` unchanged.
- B19 `FrontEndEccmTests.CcmPerDetectionGuardsDoNotBlankOrMisGateUnrelatedDetections`: in one
  dwell, guard ratio 2.0 trips SLB (rejected SpectralRatioMismatch) while guard ratio 0.2 is
  accepted; legacy batch overload with guard 2.0 blanks both. Identical measured range-rate
  (-180 m/s with +120 m/s VGPO walk-off) is rejected for a detection expecting -300 m/s, but
  accepted for another target whose own expected rate is -180 m/s (Doppler shifted by
  `-2*120/lambda`), and accepted for a detection with `HasExpectedTrackRangeRate=false` (shift
  still applied). Negative per-detection guard and NaN expected rate throw upfront before any
  outcome mutation. Full standard 487/483/0/4; SIM_INVARIANTS 489/485/0/4; Pk digest and config
  hash unchanged.
- B19 review regression `ReferenceConfigTests.DesignatedTrackIdWithoutHintResolvesTargetAndGatesItsVgpoDetection`:
  explicit hint wins, missing hint derives `TrackSlot.LastTargetHint`; an unresolved designated
  track keeps whole-dwell association; through the per-detection CCM overload the designated
  target's VGPO detection (measured -180 m/s vs expected -300 m/s) is rejected while an unrelated
  detection without an expectation is accepted and still Doppler-shifted.
