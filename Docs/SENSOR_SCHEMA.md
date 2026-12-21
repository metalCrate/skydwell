# Sensor & EW YAML Schema

Standalone sensor, EW pod and DIRCM assets (`role: radar`, `role: rwr`, `role: ew_pod`, `role: dircm`) bake to `.simdef` packs via `SimCli` (`ConfigBaker`) and are mounted onto platforms (`airframe`, `ordnance`, `ballistic`) via `sensor_mounts`. Unknown keys, YAML anchors/tags, invalid enums, and out-of-range parameters are rejected at bake time.

Modular composition: radar `aperture`, `waveform`, `receiver`, `tracker`, `front_end`, and `ccm` (and the nested `waveform`, `receiver`, `front_end`, and `ccm` mappings inside each `mode_profiles` entry), RWR `receiver` and `front_end`, and EW-pod `receiver`, `waveform`, `jammer`, and `front_end` may be inline mappings or `ref:` references to standalone component YAMLs, optionally with `override:`. These remain first-class `role:` packs for `sensor_mounts`; referenced files are bake-time components and never become packs themselves. Nested `ordnance_seeker` components may also reference `receiver`, `front_end`, and `ccm`. See [modular YAML component composition](CONTRACTS.md#modular-yaml-component-composition) for format, frozen types, root-jailed paths, merge semantics, cycle/depth limits, and `BakeDirectory` validation.


## Sensor mount kinds (Phase 4B)

`SensorMountKind : byte` in `SimCore/RfDefinitions.cs` extends the existing `Radar = 1`, `Rwr = 2`, `EwPod = 3` with:

| Value | Enum | YAML `kind:` | 4B status |
| --- | --- | --- | --- |
| 1 | `Radar` | `radar` | existing |
| 2 | `Rwr` | `rwr` | existing |
| 3 | `EwPod` | `ew_pod` | existing |
| 4 | `Irst` | `irst` | **active in 4D-1** — resolves a `role: irst` asset to `IrstSpec` |
| 5 | `Maws` | `maws` | **active in 4D-1** — resolves a `role: maws` asset to `MawsSpec` |
| 6 | `Lwr` | `lwr` | **active in 4D-1** — resolves a `role: lwr` asset to `LwrSpec` |
| 7 | `Dircm` | `dircm` | **active in 4B** — resolves a `role: dircm` asset to `DircmSpec` |

- Mounts remain authored under `sensor_mounts:` on `role: airframe`, `role: ordnance`, or `role: ballistic` as before: `kind`, `asset` (pack path), `offset_body_m` (`[x, y, z]` metres in the platform body frame), optional `mount_to_body` (unit quaternion `[x, y, z, w]`, default identity). `SimDef` section 5 binary layout is unchanged; the new kinds are new values of the existing `u8 kind` field, so legacy packs remain byte-identical.
- **Parser (landed).** `ConfigBaker.ParseSensorMountKind` maps `radar`, `rwr`, `ew_pod`, `irst`, `maws`, `lwr`, `dircm` to the seven enum values; any other text throws `InvalidDataException("Unknown sensor mount kind '<text>'.")`.
- **`kind: dircm` resolution.** `SimDefSet.Dircms` (populated by `SimDef.Load` for `SimDefRole.Dircm`) is the asset table. `SimDef.VerifyMountList` requires `Dircms.ContainsKey(target)` for `SensorMountKind.Dircm`; an unresolvable pack fails with `InvalidDataException("Sensor mount does not resolve to a compatible asset.")`. `SimWorld.Rf.ResolveMounts` resolves the path to a `DircmSpec` and its `SensorMountSpec`; a duplicate DIRCM mount on one entity throws `ArgumentException("Duplicate DIRCM mount on single entity.")`, and a path that is not a loaded DIRCM asset throws `ArgumentException("Mounted DIRCM asset not found in SimDefSet.", nameof(assets))`. `ResolveMounts` runs on `AddAirframe`, `AddOrdnance` and `AddBallistic`; the resolved spec/mount are stored per slot and `InitializeDircmSlot` seeds the turret state with `DircmSeedForSlot(idx)`. The turret origin is `platformPosition + Rotate(BodyToWorld, offset_body_m)`; the mount-to-world quaternion is the platform `BodyToWorld` composed with `mount_to_body` (author rotations correctly when the turret FRD axes differ from the platform's), exactly as for radar/RWR/EW mounts (`ComputeSensorPose`). One DIRCM turret is supported per platform entity in 4B (one active threat per turret; multi-turret allocation is not modeled). An `analog_rate_loop` ordnance rejects any `sensor_mounts` (including `dircm`) through `OrdnanceDefinition.ValidateGncCompatibility`.
- **`kind: irst/maws/lwr` in 4B (historical).** In 4B these three kinds parsed and passed pack verification but were inert; **Phase 4D-1 activates them** as `role: irst`/`maws`/`lwr` assets resolved through `SimDefSet.Irsts/MawsSystems/Lwrs` (see the Phase 4D-1 authoring section at the end of this file and `Docs/CONTRACTS.md`).

## `role: radar`

Requires `aperture`, `waveform`, `receiver` (`role: two_way_radar`), and `tracker`:

```yaml
role: radar
aperture:
  steering: esa                 # msa | esa
  angle_tracker: monopulse      # conical_scan | monopulse
  antenna:
    mainlobe_gain_lin: 2500.0
    sidelobe_gain_lin: 0.5
    half_beamwidth_rad: 0.03
  azimuth_half_width_rad: 1.0471975511965976
  elevation_half_width_rad: 0.5235987755982988
  bar_count: 4
  mechanical_slew_rate_radps: 2.0
  dwell_budget_s_per_sec: 0.9
  total_tr_modules: 1000
  nominal_dwell_s: 0.01
  ram_dwell_s: 0.004
  search_rate_hz: 10.0
  track_rate_hz: 25.0
  terminal_stt_rate_hz: 50.0
waveform:
  band: x                       # vhf | uhf | l | s | c | x | ku | k | ka | w | all (or sequence)
  kind: pulse_doppler_mprf      # non_coherent_pulse | continuous_wave | pulse_doppler_lprf | pulse_doppler_mprf | pulse_doppler_hprf | lpi_agile | noise_jammer | drfm_repeater
  coherence: coherent_pulse_doppler # non_coherent | coherent_pulse_doppler
  prf_regime: mprf              # lprf | mprf | hprf | cw
  polarization: horizontal      # horizontal | vertical | circular
  eccm_flags: [slb, slc, leading_edge] # optional
  center_frequency_hz: 10000000000.0
  bandwidth_hz: 1000000.0
  prf_hz: 15000.0
  pulse_width_s: 0.000002
  hop_set_size: 8               # optional, default 1
  peak_power_w: 10000.0
  system_loss_lin: 2.0
receiver:
  role: two_way_radar           # must be two_way_radar for role: radar
  passband: x
  coherence: coherent_pulse_doppler
  angle_tracker: monopulse
  steering: esa
  polarization: horizontal
  eccm_flags: [slb, slc]        # optional; nctr_hrr / nctr_jem enable gated NCTR (R2-D-8)
  center_frequency_hz: 10000000000.0
  bandwidth_hz: 1000000.0
  noise_figure_lin: 2.5
  min_detectable_signal_w: 1e-13
  system_loss_lin: 2.0
  antenna:
    mainlobe_gain_lin: 2500.0
    sidelobe_gain_lin: 0.5
    half_beamwidth_rad: 0.03
tracker:
  kind: imm_kalman              # optional: imm_kalman (default) | alpha_beta | raw_blip; see "Tracker tiers" below
  init_m: 3
  init_n: 5
  coast_threshold_s: 2.0
  drop_threshold_s: 5.0
  gate_gamma: 16.0
  default_angle_range_m: 30000.0
  accel_decay_tau_s: 1.5
  max_tracks: 16                # optional integer [1, 256]; omit or 16 for the legacy 16-track pack
  imm:
    cv_process_noise_m2ps3: 2.0
    ca_process_noise_m2ps5: 25.0
    transition_cv_to_cv: 0.96
    transition_ca_to_ca: 0.92
    initial_vel_sigma_mps: 30.0
    initial_accel_sigma_mps2: 15.0
```

**Tracker tiers (audit #9, `tracker.kind`):** `role: radar` accepts an optional `kind` under `tracker:` with the strict values `imm_kalman`, `alpha_beta` or `raw_blip`; omitting it means `imm_kalman` and keeps the legacy pack byte-identical. The tier selects the per-radar tracking filter: `imm_kalman` is the unchanged 9-state CV/CA IMM; `alpha_beta` is a fixed-gain alpha-beta tracker; `raw_blip` models an analog-scope plot feed with no kinematic filtering, no velocity/acceleration estimate and no predictive extrapolation. All three tiers share M-of-N initiation (`init_m`/`init_n`), global GNN association with Mahalanobis gating (`gate_gamma`), the `max_tracks` capacity and the `coast_threshold_s`/`drop_threshold_s` lifecycle. The full per-tier state, math, query and invariant contract is in `Docs/CONTRACTS.md` (`Radar tracker tiers (audit #9)`).

```yaml
# alpha_beta tier: gains are optional and default to 0.45 / 0.15
tracker:
  kind: alpha_beta
  alpha_gain: 0.45              # alpha_beta only; finite in (0, 1]
  beta_gain: 0.15               # alpha_beta only; finite in (0, 1]
  init_m: 2
  init_n: 9
  coast_threshold_s: 4.0
  drop_threshold_s: 10.0
  gate_gamma: 25.0
  default_angle_range_m: 120000.0
  accel_decay_tau_s: 1.5        # inert for non-IMM tiers
  # imm: optional for alpha_beta/raw_blip; omitted = fixed schema-valid defaults
```

```yaml
# raw_blip tier: single-track WWII acquisition radar
tracker:
  kind: raw_blip
  max_tracks: 1
  init_m: 2
  init_n: 9
  coast_threshold_s: 4.0
  drop_threshold_s: 10.0
  gate_gamma: 500.0
  default_angle_range_m: 120000.0
  accel_decay_tau_s: 1.5
```

- `alpha_gain` and `beta_gain` are accepted only when `kind: alpha_beta`. Each is optional and defaults to `0.45` / `0.15`; an explicit value must be a finite number in `(0, 1]` (`0`, negative values, values above `1`, NaN and infinities are rejected at bake time). Authoring either key under `imm_kalman`, `raw_blip` or an omitted `kind` is rejected, even with the default value. Omitted keys bake as concrete resolved gains (`0.45` / `0.15`); the raw-`0.0` C# sentinel is never written to section `20`.
- `imm:` is required for `kind: imm_kalman`. It is optional for `alpha_beta` and `raw_blip`; when omitted, the baker writes the fixed schema-valid defaults `cv_process_noise_m2ps3: 2.0`, `ca_process_noise_m2ps5: 20.0`, `transition_cv_to_cv: 0.96`, `transition_ca_to_ca: 0.92`, `initial_vel_sigma_mps: 40.0`, `initial_accel_sigma_mps2: 20.0` into the unchanged 90-byte base tracker payload. An explicitly authored `imm:` mapping is written as authored and must satisfy the shared validation rules. `alpha_beta` reuses `cv_process_noise_m2ps3` as its process-noise `q` and `initial_vel_sigma_mps` as its initial per-axis velocity standard deviation; its other four `imm` values are inert. `raw_blip` ignores all six `imm` values, which exist only to keep the fixed base payload schema-valid. None of the non-IMM tiers uses `ca_process_noise_m2ps5`, the transition probabilities, `initial_accel_sigma_mps2` or `accel_decay_tau_s`.
- `alpha_beta` initializes velocity from the measured Doppler radial component when a Doppler bit is present (otherwise zero), then updates position and velocity from position residuals only: full Range+Az+El updates reset to a diagonal covariance and apply `p += alpha*r`, `v += (beta/dtMeas)*r`; angles-only updates project out the radial residual at the predicted range so the range state is not corrupted; partial non-angle masks are lifecycle/bookkeeping only with acceleration zeroed. Prediction advances `p += v*dt`, sets acceleration to zero, and inflates the position/velocity variance diagonals by `q*dt^3/3` and `q*dt`; `CaState` mirrors `CvState` and mode weights are exactly `(1, 0)`. GNN gating keeps the Doppler residual term using the velocity state seeded at initialization and the velocity covariance derived from position-residual updates; after initialization Doppler only refreshes `LastRangeRateMps` as a diagnostic on full position updates. Queries return `p + v*dt`, velocity `v` and zero acceleration until the track drops; there is no acceleration decay.
- `raw_blip` stores only the last plotted world position in `CvState.X[0..2]` with zero velocity/acceleration and a diagonal covariance; `CaState` mirrors `CvState` and mode weights are exactly `(1, 0)`. A full Range+Az+El detection overwrites the plotted position and covariance; an angles-only detection keeps the last plotted position, records the measured `LastAzRad`/`LastElRad`, sets `IsAngleOnly`, and keeps zero velocity/acceleration. Doppler is ignored everywhere in the tier: it never updates the state or `LastRangeRateMps`, is excluded from GNN gating, and a Doppler-only detection cannot associate. Queries return the last plotted position with zero velocity and zero acceleration for any `dt >= 0`; there is no extrapolation. The track still transitions `Firm -> Coasting` at `coast_threshold_s` and drops at `drop_threshold_s`; `init_m: 1` makes the first hit Firm immediately, while `init_m: 2` requires a second hit in the initiation window before the track is Firm/queryable.
- The tier and gains are encoded as optional role-local radar section id `20` (`flags=0`, `version=1`, payload exactly 17 bytes: one `u8` `RadarTrackerKind` byte, little-endian `f64` `AlphaGain`, little-endian `f64` `BetaGain`). Section `20` is emitted only when `kind` is not `imm_kalman`: `alpha_beta` writes its resolved gains (`0.45`/`0.15` when omitted), and `raw_blip` writes `0.0`/`0.0`. An absent section means `ImmKalman`/`0.0`/`0.0`. On load, section `20` is accepted only on role `radar`, with exact length, flags and version, and with kind byte `alpha_beta` or `raw_blip`; `imm_kalman` or undefined kind bytes, wrong lengths/flags/versions, and section `20` on a non-radar role are rejected. Encoded gains are concrete: a decoded `alpha_beta` section must carry raw `AlphaGain` and `BetaGain` each finite and strictly in `(0, 1]` — raw `0.0` is not a wire sentinel, so both-zero and partial-zero pairs are rejected — and a `raw_blip` section must carry `0.0` for both raw gains. The raw-`0.0` C# default sentinel applies only to in-memory `TrackerConfig` callers and YAML omission; the baker always writes resolved gains. The fixed 90-byte `TrackerConfig` definition payload is unchanged (two `u8`, five little-endian `f64` threshold/gate fields, six little-endian `f64` `ImmModelParams`), and the tracker-tier feature itself adds no snapshot or schema field changes; the current multi-body hash/snapshot schema is `18`, raised by the later radar mode profiles feature (`mode_profiles:`, section `21`, below), which adds the radar command PRF-override fields to the hash stream.
- Reference configs: `wwii/freya-1940.yaml` authors `kind: raw_blip`, `init_m: 1`, `init_n: 1` and omits `imm:` (default 16-slot capacity); `wwii/wuerzburg-riese-1943.yaml` authors `kind: raw_blip`, `max_tracks: 1`, keeps `init_m: 2`/`init_n: 9` and an inert `imm:` block. Cold War and Modern reference radars omit `kind` and remain `imm_kalman` with byte-identical packs. At tracker-tier closure the reference config-set hash was `0x78bf4a1c32afbbb1` (previously `0x4d45631092f45cc8`; the earlier Cold War stage-config change moved `0x06f3ab1fa295bd4f` to `0x4d45631092f45cc8`). That hash changed because Freya's fixed 90-byte base tracker payload changed (`init_m`/`init_n` `3`/`25` -> `1`/`1`, and its omitted `imm:` now bakes the six fixed non-IMM defaults `cv=2.0`, `ca=20.0`, `cv->cv=0.96`, `ca->ca=0.92`, `initial_vel_sigma=40.0`, `initial_accel_sigma=20.0` instead of the previously authored `cv=5.0`, `ca=25.0`, `cv->cv=0.97`, `ca->ca=0.93`, `initial_vel_sigma=40.0`, `initial_accel_sigma=10.0`), and because both radars add section `20`; Würzburg-Riese keeps its base payload unchanged (`init_m: 2`/`init_n: 9` and its authored `imm` values are retained, now inert) while adding sections `18` and `20`. Cold War and Modern radar packs are byte-identical. Radar mode profiles (below) left that hash and every existing pack unchanged when they landed. The modular AN/APG-66 reference asset then became the first shipped radar to author `mode_profiles` and `kind: alpha_beta`: `configs/radars/an-apg-66.yaml` authors `init_m: 1`/`init_n: 1` (single-hit Firm: the engine's tick-based initiation window cannot bridge a ~2.09 s RWS revisit for any M >= 2), `max_tracks: 1`, tuned `alpha_gain: 0.60`, `beta_gain: 0.30`, `coast_threshold_s: 2.5`, `drop_threshold_s: 5.0`, `gate_gamma: 25.0` (upper end of the realistic 16.27-25.0 band; 25.0 is needed for valid detections once the engine's Doppler residual is folded into the gate), and omits `imm:` so the engine writes the six fixed non-IMM defaults. Adding its single pack `radars/an-apg-66.simdef` moved the config-set hash to `0x14ca2c1a38d0f7b8` (SHA-256 `7CFA4918A96C2AFFDE0E34EC74698BAC8D20EC504409BD38BE7B1295DB795EE2`); all 14 pre-existing packs remained byte-identical. RadarFitter later calibrated the two `[MODEL]` waveform RF-loss leaves (`waveform-mprf.yaml` `system_loss_lin: 4.0`, `waveform-lprf.yaml` `system_loss_lin: 1.5966462219098325`; `calibration/f16a/apg66.fit.yaml`, seed `20261219`, loss `1.0735897361`), moving the current config-set hash to `0x0e611e8b752f5590` and the pack SHA-256 to `79FA11F0FAF0771E1D3FAAB9AC1638C6A01D5FFD9499BD769FFB1F960DDE1B5F`. The MPRF value is the declared 4.0 linear upper bound with a `parameter_hit_bound` warning after the look-down anchor was recentered on the published band midpoint 46 km; it is a censored optimum, not a calibrated estimate beyond the box. All 14 other packs remain byte-identical and the default `monte-carlo-pk` digest remains `0x6d20f4d89a5dd4c9`.

**Per-radar track capacity (`tracker.max_tracks`):** `role: radar` accepts an optional `max_tracks` key under
`tracker:` as a strict decimal integer in `[1, 256]`. Reject `0`, negative values, values above `256`, floats
such as `16.5`, nonnumeric values and unknown keys at bake time. Omitting the key means 16 and keeps the legacy
pack byte-identical; explicit `max_tracks: 16` resolves to 16, emits no section and is byte-identical to
omission. Every other valid value bakes to optional role-local radar section id `18` (`flags=0`, `version=1`,
payload exactly 4 bytes: one little-endian signed `int32` `max_tracks`), accepted only on role `radar`; on load
an absent section means 16, and a present section must be on `Radar` with exact length, flags and version and a
value in `[1, 256]`, while section `18` on a non-radar role is rejected. The resolved capacity sizes the
radar's `SimWorld` track slice and is exposed through `TrackerConfig.MaxTracks`/`ResolveMaxTracks()`; raw `0` is
only a C# legacy/default sentinel and is never a valid authored or encoded value. Cold War and Modern reference
radar assets omit `max_tracks`; `wwii/wuerzburg-riese-1943.yaml` authors `max_tracks: 1` under `kind: raw_blip`.
`max_tracks` is independent of the tracker tier (Freya keeps the default 16-slot capacity). The binary layout and
arena contract are in `Docs/CONTRACTS.md` (`Per-radar track capacity and pooled TrackSlot arena`).

**Gated NCTR (R2-D-8, audit #10):** add `nctr_hrr` and/or `nctr_jem` to `receiver.eccm_flags` and
classify the target. `nctr_hrr` reports `HighRangeResolution` only for a coherent pulse-Doppler
receiver with effective bandwidth >= 100 MHz against Jet or PistonPropeller targets; `nctr_jem`
reports `JetEngineModulation` only for a coherent receiver against a Jet target at nose/tail aspect.
Unknown/missile/chaff/None targets never receive JEM, and non-aircraft classes never receive HRR.
Airframes may optionally author `propulsion_kind: unknown|piston_propeller|jet|none` (alias
`piston`; encoded as optional role-local section id 11 for Airframe, flags=0 version=1 one byte);
absent means `Unknown` (no NCTR). Ordnance/ballistic/chaff world targets are classified
Missile/None/Chaff automatically. Shipped reference assets omit the NCTR flags and
`propulsion_kind`; see `Docs/design/R2D8_GATED_NCTR.md`.

**Per-radar front-end and CCM stage configs (R3-D/E, audit #14, Closed v1-complete):** `role: radar`
accepts optional root mappings `front_end:` and/or `ccm:` (each omitted -> canonical legacy
defaults, so legacy packs are byte-identical):

```yaml
front_end:
  false_alarm_probability_pfa: 1.0e-6
  cfar_reference_cells_half_n: 8
  non_coherent_integrations_n: 1
  mlc_notch_half_width_mps: 25.0
  blind_speed_half_width_mps: 5.0
  monopulse_slope_km: 1.6
  glint_factor: 0.25
  look_down_clutter_sigma0_lin: 0.001
  chaff_in_cell_rcs_m2: 0.0
  origin_altitude_m: 0.0
  bypass_coherent_filter: false
  bypass_cfar_threshold: false
ccm:
  slb_guard_ratio_lin: 4.0
  slc_null_depth_lin: 0.01
  leading_edge_range_gate_m: 75.0
  range_rate_consistency_tol_mps: 40.0
  conical_scan_am_sensitivity_rad: 0.1
  cross_eye_angle_scale_rad: 0.05
  cross_eye_phase_anomaly_tol_rad: 0.3
  bypass_ccm_gates: false
```

Fields omitted inside a present mapping inherit the shown legacy defaults; CFAR/integration counts
must be integers. Both configs are baked together as optional role-local section id 14 for
`Radar` (flags=0, version=1, 131 bytes, layout in `Docs/CONTRACTS.md`); `SimWorld` evaluates each
radar's dwell with its own `FrontEnd`/`Ccm`. Reference radar assets omit the mappings and remain
on legacy defaults. RWR, EW-pod and SARH seeker per-asset front-end configs exist (below and
`ORDNANCE_SCHEMA.md`); reference RWR/EW/SARH assets also omit those optional mappings and inherit
legacy defaults. Only era-tuned reference profiles remain open. See
`Docs/design/R3DE_PER_RADAR_STAGE_CONFIG.md`.

**Radar mode profiles (`mode_profiles:`):** `role: radar` accepts an optional root `mode_profiles:` sequence of per-mode profiles. Each profile supplies the waveform used when a scheduled dwell has its `radar_mode`, and may also override the receiver, front-end and CCM processing stages for that dwell. The required top-level keys (`aperture`, `waveform`, `receiver`, `tracker`) are unchanged: the root `waveform`, `receiver`, `front_end` and `ccm` remain the base configuration and fallback profile, the aperture is always the base aperture, and the tracker is always the base `tracker`. Omitting `mode_profiles` keeps the asset single-waveform and emits no profile bytes, so existing packs remain byte-identical.

```yaml
mode_profiles:
  # 1) RWS default: first authored RWS entry (MPRF). Inline waveform has the same schema as root waveform.
  - radar_mode: rws
    waveform:
      band: x
      kind: pulse_doppler_mprf
      coherence: coherent_pulse_doppler
      prf_regime: mprf
      polarization: horizontal
      eccm_flags: [slb, slc, leading_edge]
      center_frequency_hz: 10000000000.0
      bandwidth_hz: 1000000.0
      prf_hz: 15000.0
      pulse_width_s: 0.000002
      hop_set_size: 8
      peak_power_w: 10000.0
      system_loss_lin: 2.0
  # 2) RWS LPRF: same radar_mode, different prf_regime. Selected only when RadarCommand sets
  #    OverridePrfRegime=true and PrfRegime=lprf. Any of waveform/receiver/front_end/ccm may use
  #    inline mappings or a ref: (+ optional override:) to the matching rf_* component.
  - radar_mode: rws
    waveform:
      band: x
      kind: pulse_doppler_lprf
      coherence: coherent_pulse_doppler
      prf_regime: lprf
      polarization: horizontal
      eccm_flags: [slb, slc, leading_edge]
      center_frequency_hz: 10000000000.0
      bandwidth_hz: 1000000.0
      prf_hz: 2000.0
      pulse_width_s: 0.000010
      hop_set_size: 8
      peak_power_w: 10000.0
      system_loss_lin: 2.0
  # 3) STT MPRF with receiver, front-end and CCM overrides; nested component refs with overrides.
  - radar_mode: stt
    waveform:
      ref: components/rf/stt-mprf-waveform.yaml
      override:
        prf_hz: 60000.0
    receiver:
      ref: components/rf/stt-receiver.yaml
      override:
        antenna:
          half_beamwidth_rad: 0.035
    front_end:
      monopulse_slope_km: 1.8
      glint_factor: 0.15
    ccm:
      ref: components/rf/stt-ccm.yaml
      override:
        cross_eye_phase_anomaly_tol_rad: 0.25
```

- **Keys and values.** Each sequence entry is a mapping with required `radar_mode` and `waveform`, optional `receiver`, `front_end`, and `ccm`, and no other keys. `radar_mode` is one of the exact lowercase values `rws`, `vs`, `tws`, `sam`, `stt`, `acm`, or `ram` (mapping to `RfRadarMode`); any other value or casing is rejected. `waveform` is a required mapping with the same keys and validation as the root `waveform` (including non-reserved waveform kinds, band/ECCM bits, and the non-CW duty bound `pulse_width_s * prf_hz <= 1`). A present `receiver` is a complete receiver mapping with the same required keys as root `receiver` and must have `role: two_way_radar`. A present `front_end` or `ccm` mapping may be partial; omitted fields inside it inherit `FrontEndConfig.LegacyRadarDefault` or `CcmConfig.LegacyRadarDefault` (the same canonical legacy defaults as the root mappings), whereas omitting the whole `front_end`/`ccm` key inherits the base radar's effective stage configuration. The optional `eccm_flags` and `hop_set_size` waveform keys keep their root defaults (`eccm_flags` none, `hop_set_size` 1).
- **Rejection rules.** An explicit empty sequence (`mode_profiles: []`), more than 32 entries, an unknown key in an entry or nested mapping, an undefined or wrongly cased `radar_mode`, an invalid waveform/receiver/front_end/CCM mapping, and a duplicate `(radar_mode, waveform.prf_regime)` pair are rejected at bake time. Multiple entries for one mode are allowed only with distinct PRF regimes (for example `rws` with `mprf` and `rws` with `lprf`); the pair is what must be unique, even if waveforms differ. Because seven `radar_mode` values × four PRF regimes yield only 28 distinct pairs, at most 28 semantically valid profiles can exist; the 32-entry and 9985-byte limits are structural upper bounds, not achievable valid-pack sizes. The base root fields stay required and are validated as before.
- **Inline and `ref:` equivalence.** Each nested `waveform`, `receiver`, `front_end`, and `ccm` mapping accepts either its inline mapping or a reference mapping `{ ref: ..., override: ... }` to a standalone component with the frozen type `rf_waveform`, `rf_receiver`, `rf_front_end`, or `rf_ccm` respectively; `override:` follows the existing recursive merge rules. References resolve at bake time and produce the same flat bytes as the equivalent inline mapping. `radar_mode` and the profile entry itself cannot be references; only the four nested component fields are allowlisted inside `mode_profiles`.
- **Selection precedence.** PRF profile selection is explicit. For a scheduled dwell, the runtime calls `RadarDefinition.ResolveProfile(dwell.Mode, command.OverridePrfRegime, command.PrfRegime)`:
  1. With `RadarCommand.OverridePrfRegime == false` (the default), the first authored entry whose `radar_mode` equals the dwell mode is selected; if none matches, the base radar profile is used.
  2. With `OverridePrfRegime == true`, the first authored entry with an exact `(dwell mode, command.PrfRegime)` match is selected; if none matches, the base profile is used (there is no fallback to another PRF of that mode).
  3. A selected entry always emits its authored waveform; its receiver/front-end/CCM overrides apply only where authored, otherwise the base radar's effective receiver/front-end/CCM are inherited. The base profile has `ProfileIndex = -1`. Authored order is preserved in the pack. Automatic geometry/aspect-driven PRF switching or bar interleaving is not implemented; see [known issue 10](Tasks/KNOWN_ISSUES.md).
- **Optional binary section `21`.** Profiles are baked as optional role-local radar section id `21` (`flags=0`, `version=1`), emitted only when `mode_profiles` is authored. The payload starts with a `u8` count in `1..32` (structural cap `32`; unique-pair validation limits a valid pack to at most 28 entries, so even with every optional override present a valid payload is at most `1 + 28 * 312 = 8737` bytes, below the 9985-byte structural bound); each entry is a `u8` `RfRadarMode`, a `u8` override bitmask (`bit0` receiver, `bit1` front_end, `bit2` ccm; other bits rejected), the exact 102-byte `WaveformConfig` encoding, then for each set bit in that order the `RfReceiverSpec` (77 bytes), `FrontEndConfig` (74 bytes), and `CcmConfig` (57 bytes). All fixed-width fields are little-endian. The loader requires role `radar`, exact payload length with no trailing bytes, defined modes, and valid profile semantics; wrong flags/version/length, a non-radar role, duplicate or out-of-order section ids, empty or oversized counts, and invalid profiles are rejected (`InvalidDataException`). An absent section means no profiles, and legacy packs without the section are byte-identical. The normative layout is in `Docs/CONTRACTS.md` (`Radar mode profiles`).
- **Baselines.** When radar mode profiles landed they modified no asset under `configs/`: Cold War and Modern reference radars remained single-waveform, authored no `mode_profiles`, emitted no section `21`, and kept byte-identical packs; at that point the config-set hash remained `0x78bf4a1c32afbbb1` and the default `monte-carlo-pk` digest remained `0x6d20f4d89a5dd4c9`. The radar command hash stream gained the PRF-override fields, so multi-body schema is `18`. The later modular AN/APG-66 reference (`configs/radars/an-apg-66.yaml` plus `configs/components/radar/apg66/*.yaml`) is the first shipped radar to author section `21`: its seven profiles cover RWS/SAM/STT MPRF+LPRF and ACM LPRF, with RWS MPRF as the root default and explicit pilot override to RWS LPRF. Adding that one pack moved the config-set hash to `0x14ca2c1a38d0f7b8` while every one of the 14 pre-existing packs remained byte-identical; schema `18` and the `monte-carlo-pk` digest `0x6d20f4d89a5dd4c9` were unchanged. The later RadarFitter calibration of the APG-66 `[MODEL]` waveform RF losses changes only that one pack and moves the current config-set hash to `0x0e611e8b752f5590`; the fitted MPRF loss sits at its declared 4.0 upper bound with a `parameter_hit_bound` warning (censored optimum, disclosed in the calibration handoff), while the 14 other packs, schema `18` and the `monte-carlo-pk` digest remain unchanged.

## `role: rwr`

Requires `receiver` with `role: one_way_intercept`.

Optional `elevation_coverage` mapping (R2-D-5; omitted = legacy full-sphere, byte-identical pack):

```yaml
elevation_coverage:
  min_elevation_rad: -0.6981317007977318   # local elevation lower bound, -pi/2 <= min < max <= pi/2
  max_elevation_rad: 0.6981317007977318
  has_elevation_measurement: true           # false = 4-quadrant azimuth-only receiver (Mask=Azimuth only, ElRad=0; cone limits skipped)
```

When `has_elevation_measurement` is true (default), arrivals outside the local elevation cone are
not detected. Elevation is measured about the receiver mount's local +Z up axis (attitude/mount
aware in `SimWorld`), using the receiver-to-emitter line of sight (positive when the
emitter is above the local horizon). The optional binary section id 9 (flags=0, version 1, 17 bytes: `f64`
min, `f64` max, `u8` flag) is appended only when authored; see
`Docs/design/R2D5_RWR_ELEVATION_COVERAGE.md`.

Optional `measurement_quality` mapping for `role: rwr` and `role: ew_pod` (R2-D-6, audit #24;
omitted = legacy ideal IFM/PDW):

```yaml
measurement_quality:
  frequency_sigma_hz: 2000000.0        # Gaussian IFM frequency error sigma in Hz
  bandwidth_relative_sigma: 0.05       # relative bandwidth measurement error sigma
  pri_relative_sigma: 0.02             # relative PRI/PRF measurement error sigma
```

Non-ideal quality adds seeded Gaussian errors to detection `CenterFrequencyHz`, `BandwidthHz` and
`PrfHz`; ideal (all zero/absent) reports exact emission truth and consumes no extra RNG draws.
Optional binary section id 10 for roles `Rwr` and `EwPod` (flags=0, version 1, 24 bytes: three
`f64`) is appended only when authored. On an EW pod, the pod's own receiver uses this quality when
intercepting and latching threat measurements; RWR quality on a separate RWR asset affects only
RWR detections/events. See `Docs/design/R2D6_RWR_MEASUREMENT_QUALITY.md`.

Optional root `front_end:` mapping for `role: rwr` and `role: ew_pod` (R3-D/E, audit #14,
Closed v1-complete; retained B33 capability): same twelve keys as radar `front_end` (`false_alarm_probability_pfa`,
`cfar_reference_cells_half_n` integer, `non_coherent_integrations_n` integer,
`mlc_notch_half_width_mps`, `blind_speed_half_width_mps`, `monopulse_slope_km`, `glint_factor`,
`look_down_clutter_sigma0_lin`, `chaff_in_cell_rcs_m2`, `origin_altitude_m`,
`bypass_coherent_filter`, `bypass_cfar_threshold`). Omitted fields inherit
`FrontEndConfig.LegacyRadarDefault`; unknown keys/non-integer counts/invalid ranges fail bake.
When present the effective config bakes to optional role-local section id 15 for `Rwr`/`EwPod`
(flags=0, version=1, 74 bytes: eight LE `f64`, `int32` CFAR half-cells, `int32` non-coherent
integrations, `u8` bypass-coherent, `u8` bypass-CFAR strict 0/1); absent mapping leaves legacy
packs byte-identical. `SimWorld` passes the asset's `FrontEnd` to RWR/EW-pod reception. See
`Docs/design/R3DE_PER_RADAR_STAGE_CONFIG.md`.

## `role: ew_pod`

Requires `receiver` (`role: one_way_intercept`), `waveform` (with optional `deception`: `range_offset_m`, `doppler_offset_mps`, `am_mod_depth`, `cross_eye_gain_ratio`, `cross_eye_phase_rad`), and `jammer`:

```yaml
jammer:
  capture_time_s: 0.4
  range_walk_off_rate_mps: 80.0
  velocity_walk_off_rate_mps2: 20.0
  max_range_offset_m: 1500.0
  max_velocity_offset_mps: 250.0
  dump_duration_s: 0.5
```

Optional `pod_limits` mapping (R3-D/E, audit #15; omitted = legacy 360° FOR, simultaneous
receive/transmit, 0.5 s hold, Tx antenna = receiver antenna):

```yaml
pod_limits:
  field_of_view_half_angle_rad: 1.1          # receive FOR half-angle around pod boresight, (0, pi]
  receive_while_transmitting: false          # false = no receive during emitting phases Capture/WalkOff
  hold_timeout_s: 1.25                       # configurable intercept-hold timeout (legacy 0.5)
  tx_antenna:                                # separate transmit pattern; omitted inherits receiver antenna
    mainlobe_gain_lin: 50.0
    sidelobe_gain_lin: 1.5
    half_beamwidth_rad: 0.25
```

The optional binary section id 12 for `EwPod` (flags=0, version=1, 41 bytes: two `f64`, one
`u8` look-through flag, three `f64` Tx antenna values) is appended only when `pod_limits` is
authored; malformed values are rejected at bake. `SimWorld` passes the pod mount/attitude
boresight to `EwJammerKernel.Step` for FOR gating; the Pk synthetic harness uses legacy full-sphere
`PkEwPod` definitions. See `Docs/design/R3DE_EW_POD_LIMITS.md`.

## `role: dircm`

A podded or platform DIRCM turret asset (`role: dircm`) bakes to production role ID `10` (`SimDefRole.Dircm`), section `1`, payload schema `1`, and is referenced from a platform with a `kind: dircm` sensor mount. The physical kernel contract is `DircmKernel` in `SimCore/DircmKernel.cs` (see `Docs/CONTRACTS.md` §"DIRCM physical kill chain"). Fields are authored at the YAML root: `ConfigBaker.ReadDircm(fields)` reads them directly as the `role: dircm` mapping; there is no nested `dircm:` wrapper. After packing, `ConfigBaker` runs `SimDef.Load` on the produced `dircm.simdef` as part of its post-bake self-check (the same check as for airframe/ordnance/ballistic/radar/rwr/ew_pod), so a DIRCM pack that would fail to load fails at bake.

```yaml
role: dircm
kind: arc_lamp                  # arc_lamp (default) | laser
emission_bands: [swir, mwir_cont]  # default [swir, mwir_cont]; passive radiometric bands only
power_w: 1000.0                 # total emitted power (W), split equally across emission_bands; > 0
divergence_rad: 0.002           # full beam divergence theta_div (rad), ~1-3 mrad class; > 0
jitter_sigma_rad: 0.0004        # stationary per-axis sigma of AR(1) pointing jitter (rad); >= 0
jitter_correlation_time_s: 0.05 # AR(1) correlation time tau (s); > 0; phi = exp(-dt/tau)
max_slew_rate_radps: 3.0        # per-axis finite turret slew limit (rad/s); > 0
azimuth_min_rad: -1.0471975511965976   # body-frame FRD turret FOR, az positive right; default -pi/3
azimuth_max_rad: 1.0471975511965976    # default +pi/3; -pi <= min < max <= pi
elevation_min_rad: -0.5235987755982988 # default -pi/6; -pi/2 <= min < max <= pi/2
elevation_max_rad: 1.0471975511965976  # default +pi/3
modulation_frequency_hz: 275.0  # arc_lamp: finite > 0 (default 275 Hz); laser: must be exactly 0.0
modulation_phase_offset_rad: 3.141592653589793 # lamp delta_phi_jam (rad); default pi; finite
```

- **Unknown/omitted keys.** `kind` is optional and defaults to `arc_lamp`; every other key is optional with the defaults shown (landed `ConfigBaker.ReadDircm`). Unknown keys fail `src.Finish()`/`ValidateYamlStructure`; non-scalar values fail parsing. The spec is validated by `DircmSpec.Validate()` at bake and again by `SimDef.Load`; bake wraps validation failures as `InvalidDataException("Invalid dircm definition: ...")`.
- **`kind`.** `arc_lamp` = modulated broadband lamp (ALQ-144/157 class) for spin-scan/con-scan reticle seekers; `laser` = unmodulated in-band beam (AAQ-24/CIRCM class). Anything else is rejected.
- **`emission_bands`.** Sequence of spectral band names from `uvc`, `near_uv`, `swir`, `mwir_cont`, `mwir_plume`, `lwir`, `laser_1064`, `laser_1540`, `laser_10600`, `all_radiometric`; default `[swir, mwir_cont]`. The bands must be a nonzero subset of `AllRadiometric` (the six passive bands `Uvc..Lwir`); **laser-line names and undefined flags are rejected** — a laser DIRCM is authored in the passive radiometric channel it illuminates (typically `mwir_cont` for a 3.5–4.8 µm QCL/OPO). The authored mask is the emitter's physical band set: `DircmKernel.EvaluateReceiverLink` splits `power_w` across these bands and delivers each band's share through that band's path transmittance to any receiver. Only the cued-victim diagnostic in `DircmKernel.Evaluate` intersects the mask with `VictimPassband` (out-of-band energy is not delivered to that diagnostic, and non-overlapping shares are not redirected).
- **`power_w`.** Total emitted power in watts, finite `> 0`; split equally across the authored `emission_bands` (`P_b = power_w / count(emission_bands)`). For an arc lamp this is the in-band lamp power feeding the same beam/irradiance model; for a laser it is the in-band optical power. The split is always over the authored `emission_bands`; only the cued-victim diagnostic drops shares outside `VictimPassband`, while `EvaluateReceiverLink` delivers every authored band to a real receiver.
- **`divergence_rad`.** Full beam divergence `theta_div` in radians, finite `> 0` (`1.0–3.0 mrad` is the physical class; `0.002` default). It sets both the beam spot at range `R` (diameter `R * theta_div`, area `(pi/4) (R * theta_div)^2`) and the Gaussian pointing profile `exp(-2 * offAxis^2 / theta_div^2)` about the actual aim used by `EvaluateReceiverLink`.
- **`jitter_sigma_rad` and `jitter_correlation_time_s`.** Stationary per-axis standard deviation `sigma_jit` (rad, finite `>= 0`; `0` disables the stochastic term) and AR(1) correlation time `tau` (s, finite `> 0`). Each tick both axes advance as `x_t = phi x_{t-1} + sigma sqrt(1 - phi^2) z_t`, `phi = exp(-dt/tau)`, with two independent standard normals from a deterministic private xorshift128+ generator seeded via SplitMix64 (two 64-bit draws/tick, Box–Muller). Jitter advances even when disengaged; it is added to the slew/aim error in the tangent plane of the actual turret aim before the Gaussian pointing-loss factor. The RNG seed/state and jitter state are part of `DircmState` and hashed/copied; `DircmKernel.InitializeState(spec, seed)` seeds deterministically and `DircmKernel.DefaultJitterSeed` is the fallback for an uninitialized state.
- **`max_slew_rate_radps`.** Finite positive per-axis slew limit of the turret in the mount frame.
- **`azimuth_*_rad`, `elevation_*_rad`.** Body/mount-frame (FRD) turret field-of-regard bounds. Azimuth `atan2(Y, X)` is positive to the right; elevation `atan2(-Z, sqrt(X^2+Y^2))` is positive up. Azimuth bounds finite within `[-pi, pi]` with `min < max`; elevation bounds finite within `[-pi/2, pi/2]` with `min < max`. The FOR is the model of airframe/fuselage/wing masking (no mesh raycast). A raw stored cue outside the FOR yields `InFieldOfRegard=false` and a zero/invalid beam; turret aim is clamped into the FOR. Defaults `±pi/3` azimuth (`±60°` right/left) and `-pi/6..+pi/3` elevation (`-30°..+60°` above the mount plane); author narrower bounds for a ventral-only or tail-masked installation and use `mount_to_body` for mounting orientation. A finite prior turret angle outside the FOR (including the all-zero default prior for a ventral-only turret) is accepted by `DircmKernel.Evaluate` and parked at the nearest FOR boundary before the slew step; `ValidateState` remains the strict postcondition for produced states, and all other prior fields (RNG consistency, stored cue geometry and radiometric-only passband, cleared fields while disengaged) are validated on entry. A Valid cue whose `victim_passband` includes a laser-line bit is rejected as invalid at the kernel boundary (`CueRejectedInvalidFields`) as well as by `SetDircmCue`.
- **`modulation_frequency_hz`.** For `arc_lamp`: finite and strictly positive (default `275 Hz`), the reticle/chopper modulation frequency `f_r` (`omega_r = 2 pi f_r`) used to pull Gen 1–2 reticle seekers. For `laser`: must be exactly `0.0` (unmodulated in-band beam); authoring a positive value with `kind: laser` fails bake/load. (The default expression resolves to `0.0` for a laser when the key is omitted.)
- **`modulation_phase_offset_rad`.** `delta_phi_jam(t)` offset (rad) passed to `DircmBeam.ModulationPhaseOffsetRad` for lamp reticle pull; finite; default `pi`. For a laser it is carried through on the beam but `ModulatedAtReticle=false` and the value is inert.
- **Binary payload (`role: dircm`, `SimDefRole.Dircm = 10`, schema `1`).** Section 1 definition payload is 92 bytes, little-endian, no padding: `kind` (`u8`: `0=arc_lamp`, `1=laser`), `emission_bands` (`u16` bitmask, bits 0–5 only, nonzero), reserved (`u8`, must be 0), then eleven `f64` in this order: `power_w`, `divergence_rad`, `jitter_sigma_rad`, `jitter_correlation_time_s`, `max_slew_rate_radps`, `azimuth_min_rad`, `azimuth_max_rad`, `elevation_min_rad`, `elevation_max_rad`, `modulation_frequency_hz`, `modulation_phase_offset_rad`. `SimDef.Load` rejects wrong schema/length, unknown kind or reserved byte, and any spec that fails `DircmSpec.Validate()` as `InvalidDataException`. There is no separate role-local optional section in 4B; the payload layout is unchanged by the hardening pass, and the baked physical fields (`EmissionBands`, `PowerW`, `DivergenceRad`) are copied from the loaded spec onto every `DircmBeam`. `role: dircm` packs are distinct assets; no config under `configs/` needs to change for 4B, so the reference config-set hash stays `0x0e611e8b752f5590`.
- **No `sensor_mounts`, `rcs`, seeker or guidance keys.** `role: dircm` accepts only the fields above; unknown keys fail bake. The DIRCM is a platform effector, not a guidance sensor: it never supplies tracks to weapons.

## FOR, occlusion and 4D deferral notes

- **DIRCM FOR, world terrain and causal per-receiver links.** The turret FOR is authored as body-frame azimuth/elevation bounds in the `role: dircm` asset and applied in the mount frame after `mount_to_body`; it is a hard mask on the cued-victim kill chain (cue outside → `InFieldOfRegard=false`, diagnostic beam invalid/zero). There is no polygon/mesh occlusion model for the airframe in 4B: fuselage/wing masking must be expressed as narrower FOR bounds or mounting orientation. Terrain, geometric optical horizon, clear-air extinction and dense clouds are physical path extinction evaluated by `OpticalPathIntegrator` on the actual emitter-to-receiver path. A pod-mounted DIRCM receives the world-configured optical terrain (`SetMultiBodyTerrain` with an asset terrain or a custom `ITerrainService`, otherwise the default planar ground), the same terrain that occludes RF and airframe EO/IR links; changing it (or the cloud field or sun direction) refreshes the cached optical environments. The turret emits a physical beam (`DircmBeam.Emitting`, `Kind`, `OriginM`, actual-aim `DirectionWorld`, `EmissionBands`, `PowerW`, `DivergenceRad`) independent of the cued-victim diagnostic (`Valid`, `OnDomeIrradianceWm2`). Every real receiver evaluates its own causal link with `DircmKernel.EvaluateReceiverLink`: the beam contributes only where the receiver actually lies inside the aimed Gaussian cone, in its front dome hemisphere, on an unoccluded/unsaturated optical path, at the receiver's actual range. A full-power beam aimed at one missile (or away from both, or blocked by a receiver-side cloud) therefore cannot dazzle another missile that it does not physically illuminate. `DircmBeam.Valid` and `OnDomeIrradianceWm2` are never read as another receiver's irradiance and may be false/zero while the turret is still emitting; see `Docs/CONTRACTS.md` for the exact link budget and `DircmReceiverLink` fields.
- **Cued-victim diagnostic vs actual receiver geometry.** `DircmCue.DomeCosineAlpha` is `cos(alpha_obs)`, the cosine of the angle between the incoming beam and the victim seeker's dome axis, supplied with the external cue; `T_dome = max(0, cos alpha_obs)^1.5`. `DircmCue.VictimPassband` is the victim seeker's spectral passband mask (`None` = unknown/unrestricted); the cued-victim diagnostic in `DircmKernel.Evaluate` delivers only `EmissionBands ∩ VictimPassband` and uses `DircmCue.RangeM` for the spot area and the beam endpoint. `DircmCue.RangeM`, `DircmCue.DomeCosineAlpha` and `DircmCue.VictimPassband` do not enter `EvaluateReceiverLink`: the real seeker's position, body-to-world attitude (dome normal body `+X`), actual range and body `+X` dome transmission are used instead. The cue carries no missile handle; `CueToken` is an opaque nonzero engagement token used only to enforce one active threat per turret (while engaged with a nonzero token, a different nonzero token is ignored; release with `Valid=false` clears it). Anonymous token `0` is allowed for single-cue tests.
- **4D deferral (IRST, MAWS, LWR).** In 4B, `SensorMountKind.Irst=4`, `Maws=5`, `Lwr=6` are declared for forward compatibility only. No `role: irst`/`maws`/`lwr` asset, no `SimDefSet` table, no body-frame FOR/masking behavior, no bearing-only `DetectionMeasurement` output, no UV-C burnout blindness / IR MAWS confirmation latency, no LWR beam/wavelength/PRF logic and no MAWS cueing of DIRCM exists in 4B. DIRCM cueing in 4B is the explicit external cue above (tests/scenario/platform cue); automatic MAWS→DIRCM cueing is 4D. `Irst`/`Maws`/`Lwr` mounts parse and pass pack verification without an asset pack but are ignored at runtime (no detection, state or events) in 4B; see `Docs/design/PHASE_4_EOIR_ARCHITECTURE.md` slice 4D.
- **4D-1 standalone roles (active).** `SimDefRole.Irst = 11` (`role: irst`), `SimDefRole.Maws = 12` (`role: maws`), and `SimDefRole.Lwr = 13` (`role: lwr`) now bake and round-trip through `ConfigBaker` / `SimDef.Load` with strict unknown-key rejection and resolve in `SimDefSet.VerifyMountList` (`Irsts`, `MawsSystems`, `Lwrs`). `role: dircm` adds optional `has_fine_track_camera` (default `false`), `fine_track_fov_rad` (`0.035`), `fine_track_max_range_m` (`8000.0`), and `fine_track_min_irradiance_wm2` (`1e-10`), emitting schema `2` only when non-default (keeping schema `1` byte-identical). `configs/` remains untouched at `config-set-hash=0x0e611e8b752f5590`. See `Docs/CONTRACTS.md` (Phase 4D-1) for kernel physics and `SimWorld` wiring.

### Phase 4D-1 authoring (`role: irst`, `role: maws`, `role: lwr`)

All three are flat root mappings with strict unknown-key rejection; every key is optional and defaults are applied by `ConfigBaker.ReadIrst`/`ReadMaws`/`ReadLwr` and validated again by `*Spec.Validate()` at bake and load. Out-of-range values throw `InvalidDataException("Invalid IRST/MAWS/LWR definition values.", ...)`; `SimDef.Load` rejects malformed payloads as `InvalidDataException`.

- **`role: irst`** — `spectral_bands` (passive subset; default `[mwir_cont, mwir_plume, lwir]`, nonzero subset of `AllRadiometric`), `azimuth_min_rad`/`azimuth_max_rad` (`±π/3`), `elevation_min_rad`/`elevation_max_rad` (`-π/12..+π/3`), `solar_exclusion_half_angle_rad` (`4°`, validated `3°..5°`), `solar_exclusion_min_transmittance` (`0.01`), `search_frame_period_s` (`2.0`, validated `1.5..4.0`), `stt_rate_hz` (`20.0`, validated `10..30`), `stt_cue_gate_half_angle_rad` (`0.06`), `sensitivity_threshold_wm2` (`8.2e-8` calibrated default), `look_down_clutter_factor` (`0.45`, validated `0.3..0.6`), `search_angle_noise_rad` (`0.0005`, validated `0..0.001`), `stt_angle_noise_rad` (`0.0002`, validated `0..0.00025`), `has_lrf` (`false`), `lrf_band` (`laser_1540`; validated to `laser_1064|laser_1540|laser_10600` when `has_lrf`), `lrf_peak_power_w` (`100000`), `lrf_divergence_rad` (`0.001`), `lrf_pointing_jitter_rad` (`0.0002`), `lrf_cooldown_s` (`0.5`), `lrf_max_range_m` (`20000`), `lrf_min_return_irradiance_wm2` (`1e-9`), and `lrf_surface_albedo` (`0.25`, authored and persisted in the role-local payload).
- **`role: maws`** — `kind` (`uvc_solar_blind` default or `ir_staring`), `max_threat_slots` (`6`, validated `4..8`), `elevation_min_rad`/`elevation_max_rad` (`±π/4`), `azimuth_min_rad`/`azimuth_max_rad` (`-π`/`+π`; body-frame FRD azimuth `atan2(Y, X)`, positive right; finite and validated `-π <= azimuth_min_rad < azimuth_max_rad <= +π`; the default pair covers the full 360° azimuth circle and keeps legacy behavior, while tighter bounds model aperture or airframe blind sectors), `detection_threshold_wm2` (omitted or `0` selects the calibrated kind default: `1.8e-8` W/m² for UV-C, `3.5e-7` W/m² for IR), `look_down_clutter_factor` (`0.45`, validated `0.3..0.6`), `cbii_max_los_rate_radps` (`0.015`), `cbii_min_growth_rate_per_s` (`0.05`), `confirm_hits_k` (`3`), `confirm_window_n` (`5`), `frame_period_s` (`0.4`), `drop_timeout_s` (`0.65`), `association_gate_rad` (`0.08`), `solar_exclusion_half_angle_rad` (`3°`, validated `3°..5°`).
- **MAWS binary payload and schema `2`.** `role: maws` (`SimDefRole.Maws = 12`) section 1 payload begins with four bytes (`kind`, `max_threat_slots`, `confirm_hits_k`, `confirm_window_n`) followed by ten little-endian `f64` values in this order: `elevation_min_rad`, `elevation_max_rad`, `detection_threshold_wm2`, `look_down_clutter_factor`, `cbii_max_los_rate_radps`, `cbii_min_growth_rate_per_s`, `frame_period_s`, `drop_timeout_s`, `association_gate_rad`, `solar_exclusion_half_angle_rad`. `MawsPersistence.Write(BinaryWriter, MawsSpec)` returns the schema it wrote (`ushort`) and `ConfigBaker` stores that in the section header. When `AzimuthMinRad == -π` and `AzimuthMaxRad == +π` the pack is schema `1` with the legacy 84-byte payload, byte-identical to pre-hardening packs. Any non-default azimuth bound emits schema `2`, a 100-byte payload equal to the schema-1 layout followed by two little-endian `f64` values `azimuth_min_rad`, `azimuth_max_rad`. `SimDef.Load` accepts section schema `1` or `2` for `role: maws` (other versions fail envelope validation with `InvalidDataException("Incompatible definition section.")`). `MawsPersistence.Read` accepts schema `1` only at 84 bytes (applying the `-π`/`+π` defaults) and schema `2` only at 100 bytes, otherwise throwing `InvalidDataException("Incompatible MAWS definition payload.")`. Values failing `MawsSpec.Validate()` (including invalid azimuth bounds) throw `InvalidDataException("Invalid MAWS definition values.", ...)` at both bake and load.
- **`role: lwr`** — `spectral_bands` (default `[laser_1064, laser_1540]`, laser lines only), `quadrant_count` (`4` or `6`), `elevation_half_angle_rad` (`π/3`), `sensitivity_threshold_wm2` (`1e-6`), `mainlobe_angle_multiplier` (`1.5`), `aerosol_scatter_gain` (`0.05`).
- **Integer authoring fields.** `max_threat_slots` and `confirm_hits_k`/`confirm_window_n` (`role: maws`) and `quadrant_count` (`role: lwr`) are parsed with `Fields.OptionalInt32`: fractional values (e.g. `6.9`, `3.9`, `4.9`) and out-of-`int` finite values (e.g. `1e30`) are rejected at bake with `InvalidDataException("Expected an integer for '<field>'.")` instead of being truncated or raising `OverflowException`.
- **Fine-track DIRCM handoff vs. cloud.** When a mounted `Maws` + `Dircm` pair uses `has_fine_track_camera: true`, the post-handoff camera search rejects candidate paths with `path.Occluded` or `path.CloudOpticalDepth >= 6.9` (dense cloud, transmittance `< ~1e-3`) in addition to the FOV/range/min-irradiance gates; a cloud deck that becomes opaque after early handoff releases DIRCM engagement rather than holding through the cloud.
- Mounts use `kind: irst|maws|lwr` plus `asset: <pack.simdef>`; a missing asset fails `SimDef.VerifyMountList` with `InvalidDataException("Sensor mount does not resolve to a compatible asset.")`. All three are resolved at runtime through `SimWorld`'s mounted-sensor state and are included in `CopyMultiBodyTo`, clone/snapshot and state hashing (including `IrstCommand` mode/cue/`FireLrf`, `PositionCovM2`, `PrimaryDerived` and `LosRateRadpsWorld` for hybrid-GNC channel banks, and the new `LrfSurfaceAlbedo` field).

### Phase 4D-2 programmatic fusion and datalink notes

- Phase 4D-2 introduces no changes to `configs/` or `.simdef` wire schemas (`config-set-hash=0x0e611e8b752f5590`, multi-body snapshot schema remains `18`).
- `IrstSpec.SupportsOwnShipPassiveRanging` and `RwrDefinition.SupportsOwnShipPassiveRanging` default to `false` (opt-in for modern Gen 4 sensors only).
- Tactical datalinks are configured programmatically via `SimWorld.SetDatalink(handle, DatalinkKernel.ForKind(kind, role))` with `DatalinkKind` values `VoiceGciWw2`, `ColdWarGciLink4`, `Link16`, and `MadlIfdl` (no new `.simdef` role is baked in Phase 4D-2). See `Docs/CONTRACTS.md` §"Phase 4D-2 Cross-Domain Fusion" for exact propagation, quantization, latency, and ESM rules.
