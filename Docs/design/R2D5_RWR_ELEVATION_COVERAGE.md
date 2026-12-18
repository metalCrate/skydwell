# R2-D-5 RWR/ESM Elevation Coverage and Azimuth-Only Capability Note

Status: **verified partial slice** as a further RWR/ESM physical-intercept slice in Phase 3E batch
B22 (review #682 approved `284bc89`, findings none). At B22 review, noisy IFM/PDW
frequency/bandwidth/PRI measurements and identity-free EW cell latching were still open; those
were completed by B23 (R2-D-6) and B24 (R2-D-7). B22 closes the explicit elevation blind-cone and
azimuth-only quadrant-flag requirements.

## Problem

RWR/ESM receivers had no authored elevation coverage limits or azimuth-only capability: a
four-quadrant or dorsal/ventral-masked warning receiver could not express blind cones, and all
detections always reported both azimuth and elevation.

## Model

- `RwrCoverage(double MinElevationRad, double MaxElevationRad, bool HasElevationMeasurement)`:
  receiver-local elevation limits in radians (`-pi/2 <= min < max <= pi/2`), validated by
  `Validate()` and in `RwrDefinition`/kernel entry. `RwrCoverage.FullSphere` is
  `(-pi/2, +pi/2, true)` and is the default for legacy RWR assets.
- `RwrDefinition` gains `Coverage`; the legacy one-argument constructor uses `FullSphere`.
  Optional binary section id `9` for role `Rwr` (flags=0 optional, version=1, payload 17 bytes:
  two little-endian `f64` min/max elevation + one `u8` has-elevation-measurement flag) is emitted by
  `ConfigBaker` only when the YAML has an `elevation_coverage` mapping:
  `min_elevation_rad`, `max_elevation_rad`, optional `has_elevation_measurement` (default true).
  Assets without the mapping produce byte-identical packs to before; `SimDef` ignores unknown
  optional sections for forward compatibility and parses id9 for Rwr into a `RwrCoverage`.
- **Kernel:** public `EvaluateRwrEsm` gains a full overload taking `rwrBoresightWorld`,
  `rwrUpWorld` and `in RwrCoverage`; the boresight-only overload uses full-sphere coverage and
  up `+Z`. Internal `EvaluateRwrEsmPrevalidated` accepts optional `RwrCoverage coverage` and
  `Vec3d rwrUpWorld` (default full-sphere/+Z). For every candidate emission the receiver-local
  elevation is `asin(dot(unit receiver->emitter, unit up))`; when
  `HasElevationMeasurement == true`, arrivals with `localEl < MinElevationRad` or
  `localEl > MaxElevationRad` are rejected before power detection/LPI processing (and before the
  precomputed cache is consumed), so dorsal/ventral blind cones and rolled receiver attitude
  (`up = -Z`) gate intercepts. When `HasElevationMeasurement == false` (4-quadrant azimuth-only
  receiver), elevation-cone limits are skipped and the detection reports `Mask = Azimuth` only
  with `ElRad = 0`; `AngleSigmaRad`, `SinrLin` and other fields are unchanged. The receiver beam
  pattern (B21) and emitter transmit pattern (B20) still apply.
- **World:** `SimWorld.Rf` computes `rwrUp = Rotate(rwrToWorld,(0,0,1))` and passes
  `rwrDef.Coverage`/`rwrUp` to the RWR kernel; EW pods (no authored coverage section) use
  `FullSphere` and `ewUp`. RWR events still emit `RwrDetected` with `Target = detection.Source`
  as world telemetry; EW intercept detections are masked to default before `EwJammerKernel.Step` (B24 identity-free latching).
- **Reference assets:** all shipped RWR/EW assets omit `elevation_coverage`, so config hash and Pk
  digest are unchanged. Authored assets may add the mapping to express blind cones/azimuth-only
  operation; `configs/reference/README.md`/schema docs note the optional section.
- **Completed later:** noisy IFM/PDW measurement quality in B23 (R2-D-6) and identity-free EW
  latching in B24 (R2-D-7). PDW struct population or named era-calibrated quality profiles remain
  optional modeling extensions.

## Verification

- `FrontEndEccmTests.RwrElevationCoverageRejectsBlindConeAndSupportsAzimuthOnlyReceiver`: emitter
  arriving at ~+0.09967 rad local elevation is rejected by a `[-0.05, +0.05]` rad cone (0
  detections), accepted by `[-0.2, +0.2]` with Elevation mask/nonzero ElRad; an asymmetric
  `[-0.2, +0.05]` cone rejects upright `up=+Z` but accepts rolled `up=-Z` (local elevation
  -0.09967 rad); azimuth-only `RwrCoverage(-0.05,0.05,false)` ignores the cone, detects, reports
  Mask=Azimuth only and ElRad=0; invalid coverage ranges throw from `Validate()`.
- `ReferenceConfigTests.RwrElevationCoverageOptionalSectionBakesAndLoadsLegacyDefaultFullSphere`:
  baking `configs/reference/modern/rwr-esm.yaml` without the mapping loads
  `Coverage == FullSphere`; appending `elevation_coverage` with min -0.6/max 0.5/has=false
  produces a different pack that loads those values with receiver fields intact.
- Lead gate: format pass; Release 0w/0e; FE 24/24; full standard 494/490/0/4; SIM_INVARIANTS
  496/492/0/4; config hash `0xf2e7be50c99d562e` unchanged; Pk digest `0xae489b757e6733c4`
  unchanged, allocation/timing PASS 1130.5 ms; analyzer fixtures pass; benchmark n=130 radars on
  mean 1.126 ms, p50 1.040, p99 1.869, max 8.197, alloc 15,144 B; off mean 0.137, p50 0.127,
  p99 0.198, alloc 4,640 B, gen0=0.
