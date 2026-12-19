# Sensor & EW YAML Schema

Standalone sensor and EW pod assets (`role: radar`, `role: rwr`, `role: ew_pod`) bake to `.simdef` packs via `SimCli` (`ConfigBaker`) and are mounted onto platforms (`airframe`, `ordnance`, `ballistic`) via `sensor_mounts`. Unknown keys, YAML anchors/tags, invalid enums, and out-of-range parameters are rejected at bake time.

Modular composition: radar `aperture`, `waveform`, `receiver`, `tracker`, `front_end`, and `ccm`; RWR `receiver` and `front_end`; and EW-pod `receiver`, `waveform`, `jammer`, and `front_end` may be inline mappings or `ref:` references to standalone component YAMLs, optionally with `override:`. These remain first-class `role:` packs for `sensor_mounts`; referenced files are bake-time components and never become packs themselves. Nested `ordnance_seeker` components may also reference `receiver`, `front_end`, and `ccm`. See [modular YAML component composition](CONTRACTS.md#modular-yaml-component-composition) for format, frozen types, root-jailed paths, merge semantics, cycle/depth limits, and `BakeDirectory` validation.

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

**Per-radar track capacity (`tracker.max_tracks`):** `role: radar` accepts an optional `max_tracks` key under
`tracker:` as a strict decimal integer in `[1, 256]`. Reject `0`, negative values, values above `256`, floats
such as `16.5`, nonnumeric values and unknown keys at bake time. Omitting the key means 16 and keeps the legacy
pack byte-identical; explicit `max_tracks: 16` resolves to 16, emits no section and is byte-identical to
omission. Every other valid value bakes to optional role-local radar section id `18` (`flags=0`, `version=1`,
payload exactly 4 bytes: one little-endian signed `int32` `max_tracks`), accepted only on role `radar`; on load
an absent section means 16, and a present section must be on `Radar` with exact length, flags and version and a
value in `[1, 256]`, while section `18` on a non-radar role is rejected. The resolved capacity sizes the
radar's `SimWorld` track slice and is exposed through `TrackerConfig.MaxTracks`/`ResolveMaxTracks()`; raw `0` is
only a C# legacy/default sentinel and is never a valid authored or encoded value. Reference radar assets omit
`max_tracks`, so packs are unchanged by that optional section. The reference Cold War config updates changed the config-set hash from `0x06f3ab1fa295bd4f` to `0x4d45631092f45cc8`. The binary layout and arena
contract are in `Docs/CONTRACTS.md` (`Per-radar track capacity and pooled TrackSlot arena`).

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
