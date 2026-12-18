# R2-D-7 Identity-Free EW Threat-Cell Latching Note

Status: **verified** in Phase 3E batch B24 (review #696 approved `43171ab`, findings none),
completing the remaining EW-side requirement of audit #24/R2-D item1; **audit #24 is fully
verified (16/35).** RWR detection/event `Source`/`Target` handles remain world telemetry fields;
per-entity telemetry identity separation (`#12-track`) is a separate R2-X enabler, not part of EW
jamming decisions.

## Problem

`EwJammerKernel` stored `LatchedEmitter = det.Source` in `EwJammerState`, the world snapshot hash
wrote that handle, and the world/Pk EW intercept paths passed RWR detections carrying the
transmitting radar's ground-truth `EntityHandle`. A reference world test asserted that the final
walk-off state's `LatchedEmitter` equalled the shooter. Although threat selection already used
measured RF/bearing observables, the EW latch still recorded emitter identity.

## Model

- **State layout:** `LatchedEmitter` is removed from `EwJammerState`; the struct now contains only
  phase/timing, measured RF latch (`LatchedBand`, `LatchedCenterFreqHz`, `LatchedBandwidthHz`),
  measured bearing direction (`LatchedThreatDirWorld`) and active deception. `MultiBodySchemaVersion`
  is bumped `13 -> 14` because the serialized/hashed EW state layout changed. The world hash no
  longer writes an emitter handle for EW state; snapshot restore/SARH schema test updated to 14 at B24 (current schema 16 since B37 sensor error state; schema 15 at B34 ARH basket state)
  under D2. Handles in RWR detections/events are not part of EW state.
- **Kernel:** `EwJammerKernel.LatchThreat` / `UpdateThreatDirection` never read `det.Source` or
  `det.Target`; they latch measured `Band`, `CenterFrequencyHz`, `BandwidthHz`, `AzRad`/`ElRad`
  direction and use the pod's own quality-measured detections (B23). Threat selection is by
  highest-SINR detection whose measured band/frequency overlaps the pod's receiver passband (there
  is no persistent bearing-cell comparison or tolerance, so another emitter in the beam can replace
  the latched threat); measured `AzRad`/`ElRad` is stored as the threat direction. No identity
  comparison or handle storage occurs. `TryBuildEmission` aims at the measured latched bearing and emits the latched
  measured centre/bandwidth (B23).
- **World:** the EW-pod branch of `SimWorld.Rf` builds its own prevalidated intercepts (with
  `ewDef.Quality`), then masks `Source = default, Target = default` on every detection before
  calling `EwJammerKernel.Step`. The RWR branch still emits `RwrDetected` causal events with the
  physically detected emitter handle for world telemetry; those events never feed the EW latch.
  `PkEngagement` performs the same masking before its EW step, so both production EW paths feed
  identity-free measured detections.
- **Still deferred / out of scope:** per-entity telemetry/sensor identity separation (`#12-track`)
  and public `RfDetection.Source` identity marking remain R2-X enablers; era-calibrated named
  quality profiles beyond authored `RwrMeasurementQuality` sigmas are not added (reference assets
  remain ideal/full-sphere). RWR/EW-pod assets remain independent sensors.

## Verification

- `FrontEndEccmTests.EwJammerLatchingIgnoresDetectionIdentityAndUsesMeasuredRfBearing`: identical
  measured RF/bearing detections with different `Source`/`Target` handles (e.g. handle41 generation3
  vs handle99 generation7) produce byte-for-byte equal `EwJammerState` (Capture, latched centre
  10.05 GHz, bandwidth 3 MHz, measured direction); `TryBuildEmission` re-emits those measured
  centre/bandwidth and aims along the measured Az/El direction. Compile-time removal of
  `LatchedEmitter` guarantees identity cannot be stored.
- `ReferenceConfigTests.ModernRwrEsmInterceptsAesaWhileDrfmPodCapturesAndWalksOff` (D2 update):
  removed the `LatchedEmitter == shooter` assertion; causal RWR intercept/capture/walk-off and
  latched measured hop-grid centre/bandwidth assertions remain. World EW path masks handles
  before `EwJammerKernel.Step`.
- `SarhSeekerTests` multibody snapshot schema assertion updated `13 -> 14` (D2 schema-layout change).
- Lead gate: format pass; Release 0w/0e; FE 27/27; full standard 499/495/0/4; SIM_INVARIANTS
  501/497/0/4; config hash `0xf2e7be50c99d562e` unchanged; Pk digest `0xae489b757e6733c4`
  unchanged, allocation/timing PASS 825.8 ms; analyzer fixtures pass; benchmark n=130 radars on
  mean 1.032 ms, p50 0.989, p99 1.290, max 7.904, alloc 15,144 B; off mean 0.130, p50 0.125,
  p99 0.188, alloc 4,640 B, gen0=0.
