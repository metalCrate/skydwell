# R2-D-6 RWR/ESM IFM/PDW Measurement Quality Note

Status: **verified partial slice** as a further RWR/ESM observable slice in Phase 3E batch B23
(review #689 approved `44065b8`, findings none). With this slice, audit #12's beam/boresight/
elevation/azimuth-only items are verified complete (B20–B23). Identity-free EW threat-cell latching
and `LatchedEmitter` removal from EW state/snapshot schema are implemented in B24 (see
`Docs/design/R2D7_IDENTITY_FREE_EW_LATCHING.md`, snapshot schema 14 at B24 / 15 at B34 / current 16 since B37). Named receiver-era
calibration profiles beyond authored Gaussian sigmas remain a modeling extension, not required for
the EW observable path.

## Problem

RWR/ESM detections copied `RfEmission` truth frequency, bandwidth and PRF exactly, and every
receiver had ideal IFM/PDW quality regardless of era. EW pods therefore latched perfectly accurate
RF parameters.

## Model

- `RwrMeasurementQuality(double FrequencySigmaHz, double BandwidthRelativeSigma, double PriRelativeSigma)`:
  Gaussian IFM/PDW error sigmas; all finite and non-negative, with `FrequencySigmaHz <= 1e12`
  (1 THz) and relative sigmas `< 1`. `Ideal`/`default` is all zeros and is the behavior for legacy
  RWR/EW-pod assets.
- **Optional authoring/back-compat:** RWR YAML may include
  `measurement_quality: { frequency_sigma_hz, bandwidth_relative_sigma, pri_relative_sigma }`.
  `ConfigBaker` bakes it as optional role-local binary **section 10** for role `Rwr` (flags=0,
  version=1, payload 24 bytes: three little-endian `f64`), emitted only when the mapping is
  authored; absent mapping leaves legacy packs byte-identical. The same optional mapping/section 10
  is accepted for `role: ew_pod` (which has no coverage section), mapping to
  `EwPodDefinition.Quality` (legacy default `Ideal`). Invalid quality values are wrapped as
  `InvalidDataException` for `BakeDirectory` path context. `SimDef` parses section 10 for `Rwr`
  and `EwPod` (exact 24-byte payload); for `Rwr`, optional sections map to
  `RwrDefinition.Quality` and `.Coverage` (missing coverage defaults `FullSphere`, missing quality
  defaults `Ideal`).
- **Kernel:** public `EvaluateRwrEsm` gains a full overload taking boresight, up, `in RwrCoverage`
  and `in RwrMeasurementQuality`; the B22 coverage overload delegates with `Ideal`, and internal
  `EvaluateRwrEsmPrevalidated` accepts optional `quality` (default ideal). For non-ideal quality,
  after detection noise and LPI dilution each detection reports:
  - `CenterFrequencyHz = e.CenterFrequencyHz + N(0, FrequencySigmaHz)` when sigma > 0;
  - `BandwidthHz = max(1, e.BandwidthHz * (1 + N(0, BandwidthRelativeSigma)))` when sigma > 0;
  - `PrfHz = max(1, e.PrfHz * (1 + N(0, PriRelativeSigma)))` when PRI sigma > 0 and emission PRF > 0
    (CW PRF remains 0).
  Measured frequency is clamped to `>= 1 Hz`; non-finite measured values fall back to the emission
  truth so public detections/Ew state remain finite and positive. With the validated sigma bounds
  these guards are defensive.
  Draws use the supplied deterministic RNG in a fixed order (frequency, bandwidth, PRI) and occur
  only for non-zero configured sigmas. Ideal quality consumes **no** extra RNG draws and reports
  exact truth values, so all legacy/reference/Pk behavior and digests are unchanged. Detection
  `Band` remains the emission band; `Mode` remains derived from the emission PRF regime (not
  re-inferred from noisy PRF); `Source`/`Target` handle fields remain world telemetry identity only; EW
  intercept detections are masked to default before latching in B24.
- **World:** RWR and EW pod are independent one-way receivers. `SimWorld.Rf` passes
  `rwrDef.Quality` to the RWR prevalidated kernel (producing noisy RWR detections and
  `RwrDetected` events) and passes `ewDef.Quality` to the EW pod's own prevalidated intercept
  kernel; `EwJammerKernel.Step` consumes those EW-pod detections and latches their measured
  centre frequency/bandwidth, and `TryBuildEmission` re-emits using the latched measured values.
  Authoring `measurement_quality` on the EW pod asset therefore makes its DRFM/noise emission
  centre/bandwidth differ from radar truth; authoring it only on the RWR asset affects RWR
  detections/events but not the separate EW pod receiver. Reference RWR/EW assets omit
  `measurement_quality` and stay ideal/full-sphere.
- **Completed in B24:** identity-free EW latching and `LatchedEmitter` removal from EW
  state/snapshot schema are implemented in B24/R2-D-7 (schema 14). Remaining optional extension:
  PDW struct population or named receiver-era calibration profiles beyond authored Gaussian
  sigmas (not required for the EW observable path).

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
- `FrontEndEccmTests.RwrMeasurementQualityFlowsIntoEwJammerLatchAndReEmission`: noisy EW-pod
  intercept measurement feeds `EwJammerKernel.Step`; `LatchedCenterFreqHz`/`LatchedBandwidthHz`
  equal measured noisy values (not 10 GHz/2 MHz truth), and `TryBuildEmission` re-emits those
  latched measured centre/bandwidth. Invalid sigma bounds (relative >=1, frequency >1 THz) throw.
- `ReferenceConfigTests.EwPodMeasurementQualityOptionalSectionBakesAndLoadsLegacyIdeal`:
  `modern/drfm-pod.yaml` without mapping loads `Quality.Ideal`; appended quality values load on
  `EwPodDefinition.Quality` with receiver/waveform intact.
- Lead gate: format pass; Release 0w/0e; full standard and invariants rerun after review fixes (see
  checklist ledger); config hash `0xf2e7be50c99d562e` unchanged; Pk digest
  `0xae489b757e6733c4` unchanged; analyzer fixtures pass; performance row in checklist.
