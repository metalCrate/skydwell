# R3-D/E Per-Radar Front-End and CCM Configuration Note

Status: **Closed (v1-complete) for audit #14 / roadmap R3-D/E item 3** under the scoped decision in
[PHASE_3E_B1_B77_EVALUATION.md](../Reports/PHASE_3E_B1_B77_EVALUATION.md). Retained verified
work: review #745 approved `847a5d4` (findings none) for moving `FrontEndConfig` and `CcmConfig`
onto `RadarDefinition` with per-radar authored overrides, extended by B33 with RWR, EW-pod and
SARH-seeker per-asset front-end configs (review #756 approved `d6ff9e1`, findings none). All world
sensor kinds now have per-asset stage configuration surfaces, which satisfies the accepted v1
capability. Reference assets still omit stage overrides and therefore inherit the legacy modern
defaults (no era-specific profiles shipped), and the Pk synthetic harness retains its own
`frontEndBase`/`ccmConfig` calibration values. Those are deferred later calibration work rather
than a remaining kernel defect.

## Problem

Every world radar evaluated targets/CCM with the single static `SimWorld.DefaultFrontEndConfig` /
`DefaultCcmConfig`; `RadarDefinition` had no stage configuration and radar YAML could not express
per-era Pfa, CFAR shape, integration count, MLC/blind-speed widths, monopulse slope, glint,
look-down clutter σ0, in-cell chaff RCS, origin altitude, bypass flags or CCM thresholds. A WWII
or Cold War radar therefore behaved exactly like the modern reference radar in the receiver/CCM
stages.

## Model

- **Canonical legacy defaults:** `FrontEndConfig.LegacyRadarDefault` (Pfa 1e-6, CFAR half-cells 8,
  non-coherent integrations 1, MLC notch 25 m/s, blind-speed half-width 5 m/s, monopulse slope 1.6,
  glint 0.25, look-down σ0 1e-3, chaff-in-cell 0 m², origin altitude 0 m, both bypass flags false)
  and `CcmConfig.LegacyRadarDefault` (SLB guard ratio 4, SLC null depth 0.01, leading-edge range
  gate 75 m, range-rate tolerance 40 m/s, conical-scan AM sensitivity 0.1 rad, cross-eye scale
  0.05 rad, phase-anomaly tolerance 0.3 rad, bypass false) reproduce the previous world radar
  values exactly. `FrontEndConfig.ValidateConfig` (called from `FrontEndReceiver.ValidateCommon`)
  and `CounterCountermeasureGate.ValidateConfig` are the shared validators.
- **RadarDefinition:** constructor gains optional trailing `FrontEndConfig? frontEnd = null,
  CcmConfig? ccm = null`; effective values default to the canonical legacy configs and are
  validated. New immutable properties `FrontEnd` and `Ccm`; the existing four-argument constructor
  source-composes unchanged.
- **Optional authoring:** `role: radar` YAML may include root `front_end:` and/or `ccm:` mappings.
  `front_end` fields: `false_alarm_probability_pfa`, `cfar_reference_cells_half_n`,
  `non_coherent_integrations_n`, `mlc_notch_half_width_mps`, `blind_speed_half_width_mps`,
  `monopulse_slope_km`, `glint_factor`, `look_down_clutter_sigma0_lin`, `chaff_in_cell_rcs_m2`,
  `origin_altitude_m`, `bypass_coherent_filter`, `bypass_cfar_threshold`. `ccm` fields are the
  same eight as the SARH seeker mapping (`slb_guard_ratio_lin`, `slc_null_depth_lin`,
  `leading_edge_range_gate_m`, `range_rate_consistency_tol_mps`,
  `conical_scan_am_sensitivity_rad`, `cross_eye_angle_scale_rad`,
  `cross_eye_phase_anomaly_tol_rad`, `bypass_ccm_gates`). Any omitted field inherits the canonical
  legacy default; unknown keys, non-integer CFAR/integration counts and invalid ranges throw
  `InvalidDataException` at bake. Authoring only `front_end` leaves CCM legacy (and vice versa).
  Both configs are baked together as optional role-local **section 14** for `Radar` (flags=0,
  version=1, 131 bytes: eight LE `f64` Pfa, MLC half-width, blind-speed half-width, slope, glint,
  look-down σ0, chaff RCS, origin altitude; `int32` CFAR half-cells; `int32` non-coherent
  integrations; `u8` bypass-coherent, `u8` bypass-CFAR; seven LE `f64` CCM thresholds; `u8`
  bypass-CCM; every flag byte strict 0/1), written only when at least one mapping is present.
  Absent mappings leave legacy radar packs byte-identical and default to legacy configs.
- **World wiring:** `SimWorld.Rf` reads `radar.FrontEnd`/`radar.Ccm` into locals and passes them
  to `FrontEndReceiver.EvaluateRadarTargetsPrevalidated` and `CounterCountermeasureGate.Evaluate`
  for that radar's dwell instead of the static defaults. RWR/EW/SARH paths default to
  `FrontEndConfig.LegacyRadarDefault` unless the optional B33 sections 15/16 are authored
  (below). Pk synthetic calibration is unchanged. Reference radar assets omit both mappings, so
  config hash and Pk digest are unchanged.
- **Deferred later calibration (not implemented by this v1 closure):** actual era-appropriate
  reference profiles are not authored (all reference assets omit overrides and inherit legacy
  defaults); reference config tuning will change config hash/expected outputs when done as a
  separate reviewed batch.

## B33 extension: RWR, EW-pod and SARH-seeker front-end configs

- `RwrDefinition` primary constructor gains optional trailing `FrontEndConfig? frontEnd = null`
  and `FrontEnd` property defaulting/validating to `FrontEndConfig.LegacyRadarDefault`;
  `EwPodDefinition` primary constructor likewise gains optional trailing `FrontEndConfig? frontEnd
  = null` and `FrontEnd` property (its short constructors chain through the defaults). Both accept
  the same `front_end` mapping fields as radar. `SarhSeekerSpec` gains optional trailing
  `FrontEndConfig? frontEnd = null` after `floodIllumination`, property `FrontEnd` default legacy
  validated, preserved by `WithCcm` and a new internal `WithFrontEnd`.
- Authoring: root `front_end:` mapping for `role: rwr` and `role: ew_pod`, and nested
  `seeker.front_end:` for SARH ordnance (same twelve keys; omitted fields legacy; unknown/
  non-integer/invalid reject `InvalidDataException`). RWR/EW pods bake optional role-local
  **section 15** (flags=0, version=1, 74 bytes: eight LE `f64`, `int32` CFAR half-cells, `int32`
  non-coherent integrations, `u8` bypass-coherent, `u8` bypass-CFAR strict 0/1); only `Rwr`/`EwPod`
  roles accept id 15. SARH seeker front-end bakes optional role-local ordnance **section 16**
  (same 74-byte layout; only `Ordnance` accepts; requires a SARH seeker section 7). Absent mappings
  leave legacy packs byte-identical.
- `SimDef` applies id 15 to rebuild `RwrDefinition`/`EwPodDefinition` with their existing
  coverage/quality/limits fields, and id 16 after seeker CCM to rebuild the SARH spec with
  `WithFrontEnd`. `SimWorld.Rf` passes `rwrDef.FrontEnd` to `EvaluateRwrEsmPrevalidated` and
  `ewDef.FrontEnd` to the EW-pod receiver; `SimWorld.UpdateSarhOrdnance` passes `spec.FrontEnd` to
  `EvaluateSarhSeeker` instead of the static legacy defaults. Reference RWR/EW/SARH assets omit
  the mappings, so config hash and Pk digest are unchanged.
- Verification: `ReferenceConfigTests.RwrEwPodAndSeekerFrontEndSectionsBakeAndLoad` — modern
  `rwr-esm.yaml` legacy defaults; authored `front_end` PFA 1e-5/CFAR 6/non-coherent 2/origin 120/
  bypass-CFAR true loads those values with other defaults, receiver, coverage and quality intact;
  `drfm-pod.yaml` authored PFA 2e-5/glint 0.1/bypass-coherent true loads with limits/quality
  intact; cold-war `sarh-missile.yaml` `seeker.front_end` PFA 5e-6/slope 2.2/bypass-CFAR true loads
  with CCM/flood/handoff/receiver intact; invalid PFA/CFAR/glint reject. Round-trip/schema tests are
  direct; world consumption of the new properties is wired by code inspection plus existing world
  RWR/EW/SARH suites, with no new dedicated world test asserting distinct outcomes for two
  differently-tuned non-radar assets.
- B33 lead gate: format pass; Release 0w/0e; Reference 21/21; standard 512/508/0/4 (one warmed
  ChaffWorldTests allocation assertion reported 232 B on the first full run, then passed focused and
  two consecutive full runs; no Chaff/allocation code changed); SIM_INVARIANTS 514/510/0/4; config
  hash `0xf2e7be50c99d562e` unchanged; Pk digest `0xae489b757e6733c4` unchanged; analyzer fixtures
  pass; benchmark n=130 radars on mean 1.036 ms, p50 0.990, p99 1.332, max 8.049, alloc 15,144 B;
  off mean 0.132, p50 0.126, p99 0.215, alloc 4,640 B, gen0=0.

## Verification

- `ReferenceConfigTests.RadarStageConfigsOptionalSectionBakesAndLoadsLegacyAndAuthored`: legacy
  `modern/aesa-radar.yaml` loads legacy front-end/CCM defaults; appending `front_end`
  (`pfa=1e-4`, CFAR half-cells 4, non-coherent integrations 3, origin altitude 250 m,
  bypass-CFAR true) and `ccm` (SLB guard 6, range-rate tolerance 55, bypass true) bakes a
  different-length pack that loads those values with other defaults and receiver/waveform/
  aperture fields intact; front-end-only authoring (`glint=0.1`) leaves CCM legacy and other
  defaults; `pfa=0`, non-integer CFAR `1.5` and unknown CCM key throw `InvalidDataException`.
- Lead gate on B31 candidate: format pass; Release 0w/0e; Reference 20/20; full standard
  510/506/0/4; SIM_INVARIANTS 512/508/0/4; config hash `0xf2e7be50c99d562e` unchanged; Pk digest
  `0xae489b757e6733c4` unchanged, allocation/timing PASS 860.3 ms; analyzer fixtures pass;
  benchmark n=130 radars on mean 1.064 ms, p50 1.001, p99 1.810, max 7.986, alloc 15,144 B; off
  mean 0.133, p50 0.127, p99 0.199, alloc 4,640 B, gen0=0.
- Round-trip/schema tests are direct; world consumption of `radar.FrontEnd`/`radar.Ccm` is wired
  by code inspection plus the existing world radar suite; no new dedicated world test with two
  differently-tuned radar assets is added in this batch.
