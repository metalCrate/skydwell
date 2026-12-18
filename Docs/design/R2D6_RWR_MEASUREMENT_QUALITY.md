# R2-D-6 RWR/ESM IFM/PDW Measurement Quality Note

Status: implemented as a further RWR/ESM observable slice in Phase 3E batch B23. Audit #24
remains **Partial**: identity-free EW threat-cell latching (removing emitter `EntityHandle` from
EW state/latching and snapshot schema) and receiver-era calibration beyond Gaussian measurement
quality remain open. Audit #12's beam/coverage items were completed by B20–B22; PDW noise was the
remaining observable part tracked under #24.

## Problem

RWR/ESM detections copied `RfEmission` truth frequency, bandwidth and PRF exactly, and every
receiver had ideal IFM/PDW quality regardless of era. EW pods therefore latched perfectly accurate
RF parameters.

## Model

- `RwrMeasurementQuality(double FrequencySigmaHz, double BandwidthRelativeSigma, double PriRelativeSigma)`:
  Gaussian IFM/PDW error sigmas; all finite and non-negative. `Ideal`/`default` is all zeros and is
  the behavior for legacy RWR assets.
- **Optional authoring/back-compat:** RWR YAML may include
  `measurement_quality: { frequency_sigma_hz, bandwidth_relative_sigma, pri_relative_sigma }`.
  `ConfigBaker` bakes it as optional role-local binary **section 10** for role `Rwr` (flags=0,
  version=1, payload 24 bytes: three little-endian `f64`), emitted only when the mapping is
  authored; absent mapping leaves legacy RWR packs byte-identical. Invalid quality values are
  wrapped as `InvalidDataException` for `BakeDirectory` path context. `SimDef` parses section 10
  for `Rwr` (exact 24-byte payload) and maps both optional sections to `RwrDefinition.Quality` and
  `.Coverage`; missing coverage defaults `FullSphere`, missing quality defaults `Ideal`.
- **Kernel:** public `EvaluateRwrEsm` gains a full overload taking boresight, up, `in RwrCoverage`
  and `in RwrMeasurementQuality`; the B22 coverage overload delegates with `Ideal`, and internal
  `EvaluateRwrEsmPrevalidated` accepts optional `quality` (default ideal). For non-ideal quality,
  after detection noise and LPI dilution each detection reports:
  - `CenterFrequencyHz = e.CenterFrequencyHz + N(0, FrequencySigmaHz)` when sigma > 0;
  - `BandwidthHz = max(1, e.BandwidthHz * (1 + N(0, BandwidthRelativeSigma)))` when sigma > 0;
  - `PrfHz = max(1, e.PrfHz * (1 + N(0, PriRelativeSigma)))` when PRI sigma > 0 and emission PRF > 0
    (CW PRF remains 0).
  Draws use the supplied deterministic RNG in a fixed order (frequency, bandwidth, PRI) and occur
  only for non-zero configured sigmas. Ideal quality consumes **no** extra RNG draws and reports
  exact truth values, so all legacy/reference/Pk behavior and digests are unchanged. Detection
  `Band` remains the emission band; `Mode` remains derived from the emission PRF regime (not
  re-inferred from noisy PRF); `Source`/`Target` handle fields remain world event identity until
  identity-free EW latching is implemented under #24.
- **World:** `SimWorld.Rf` passes `rwrDef.Quality` to the RWR prevalidated kernel. EW pods consume
  RWR detections as before, so an authored non-ideal RWR causes its EW pod to latch and re-emit
  using the **measured** noisy centre frequency and bandwidth (e.g. offset DRFM jamming), which is
  the intended physical observable path. Reference RWR/EW assets omit `measurement_quality` and
  stay ideal/full-sphere.
- **Still open (#24 Partial):** EW jammer state still records `LatchedEmitter` identity and the
  snapshot writes it; latching by measured RF/bearing cell without emitter identity, plus removing
  identity from the EW state/snapshot contract, remains open. PDW struct population/receiver-era
  calibration beyond these Gaussian sigmas is not added.

## Verification

- `FrontEndEccmTests.RwrMeasurementQualityAddsSeededIfmErrorsWhileIdealMatchesTruth`: ideal full
  overload reports exact 10 GHz / 2 MHz / 15 kHz and with the same seed produces a detection
  identical to the legacy boresight-only overload (no extra RNG draws). Noisy quality
  `(2 MHz, 0.05, 0.02)` shifts centre frequency, bandwidth and PRF within 6-sigma bounds, is
  deterministic for the same seed and differs for another seed; invalid negative/NaN sigmas throw
  from `Validate()`.
- `ReferenceConfigTests.RwrMeasurementQualityOptionalSectionBakesAndLoadsLegacyIdeal`: legacy
  `modern/rwr-esm.yaml` loads `Quality.Ideal`; appending both `elevation_coverage` and
  `measurement_quality` bakes/loads coverage and quality values with receiver fields intact;
  negative frequency sigma is rejected as `InvalidDataException`.
- Lead gate: format pass; Release 0w/0e; FE 25/25; Reference 13/13; full standard 496/492/0/4;
  SIM_INVARIANTS 498/494/0/4; config hash `0xf2e7be50c99d562e` unchanged; Pk digest
  `0xae489b757e6733c4` unchanged, allocation/timing PASS 992.3 ms; analyzer fixtures pass;
  benchmark n=130 radars on mean 1.070 ms, p50 1.012, p99 1.785, max 11.687, alloc 15,144 B;
  off mean 0.146, p50 0.139, p99 0.223, alloc 4,640 B, gen0=0.
