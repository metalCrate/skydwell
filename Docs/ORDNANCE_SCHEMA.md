---
title: "Ordnance YAML Schema"
status: design-note
last_verified: "2026-12-15"
sources:
  - "CONTRACTS.md"
  - "research/WT_ORDNANCE_FM.md"
---

# Ordnance YAML Schema

An ordnance YAML asset (`role: ordnance`) defines a 6-DOF axisymmetric rigid body (missile, rocket, or unguided bomb) baked to production role ID `4`, section `1`, payload schema `1` (unguided) or payload schema `2` (when `guidance:` is present).

Modular composition: on `role: ordnance`, `aero`, `motor`, `guidance`, `seeker`, and `rcs` may each be inline or a `ref:` to a standalone component YAML with optional `override:`. A seeker component may in turn reference `receiver`, `front_end`, and `ccm` components. On `role: ballistic`, `rcs`, `decoy`, and `chaff_obscuration` accept the same syntax. See [modular YAML component composition](CONTRACTS.md#modular-yaml-component-composition) for the component format, frozen allowlist, root-jailed path rules, override merge, cycle/depth limits, and `BakeDirectory` validation. The assembled pack is byte-identical to the inline asset.

## Required fields

```yaml
role: ordnance
launch_mass_kg: 85.0
inertia_kgm2: [0.25, 42.0]   # [axial Ixx, transverse Iyy = Izz]
reference:
  area_m2: 0.0127
  length_m: 2.87
aero:
  cx_k_lin: 1.0
  dist_from_cm_to_stab_m: 0.25
  wdk_lin: [0.1, 0.1, 0.1]
  drag_curve:
    - [0.0, 0.25]
    - [0.8, 0.28]
    - [1.2, 0.65]
    - [3.0, 0.42]
```

- `launch_mass_kg`: positive finite launch mass in kilograms.
- `inertia_kgm2`: two positive finite values `[Ixx, Iyy_Izz]` in $\text{kg}\cdot\text{m}^2$.
- `reference`: positive finite `area_m2` and `length_m`.
- `aero.cx_k_lin`: nonnegative finite drag multiplier.
- `aero.dist_from_cm_to_stab_m`: finite signed distance in meters from center of mass to aerodynamic center (`-dist` along body X). Positive values place the aerodynamic center aft of the CG for restoring weathercock stability.
- `aero.wdk_lin`: three nonnegative finite rotational damping coefficients `[x, y, z]`.
- `aero.drag_curve`: at least two `[mach_lin, cd_lin]` pairs with strictly increasing nonnegative `mach_lin` and nonnegative `cd_lin`. Evaluated via piecewise-linear interpolation and clamped at endpoints.

### Optional unguided normal-force slope (`aero.cn_alpha_per_rad`, section 8)

Unguided ordnance (no `guidance:` block) may author `aero.cn_alpha_per_rad` (finite, `>= 0`; default absent = `0`, preserving legacy drag-only dynamics byte-for-byte). It bakes to optional role-local **section 8** (`flags = 0`, `version = 1`, exactly one little-endian `f64` = 8 bytes) appended after any other optional ordnance sections; older readers skip it by `flags = 0`. Guided ordnance must use `guidance.cn_alpha_per_rad` instead; specifying both `aero.cn_alpha_per_rad` and `guidance:` is rejected at bake time.

For an unguided body at air-relative speed `V` and angle of attack `alpha`, the added normal force is `0.5 * rho * V^2 * area * Cn` opposed to the body crossflow with `Cn = cn_alpha_per_rad * sin(alpha)` (linear slope, no guided `CnMax`/induced-drag terms). The force acts at the same aerodynamic center `(-dist_from_cm_to_stab_m, 0, 0)` as drag, adding its lift force and weathercock restoring moment. `OrdnanceDefinition.UnguidedCnAlphaPerRad` exposes the loaded value (default `0.0`).

## Optional motor block

```yaml
motor:
  stages:
    - delay_s: 0.0
      burn_time_s: 2.2
      propellant_mass_kg: 27.0
      sea_level_thrust_n: 12000.0
      vacuum_thrust_n: 13500.0
```

- `motor.stages`: non-empty sequence of burn stages.
- `delay_s`: nonnegative finite ignition delay from launch in seconds, non-decreasing across stages.
- `burn_time_s`: positive finite burn duration in seconds.
- `propellant_mass_kg`: positive finite propellant mass in kilograms; total propellant across all stages must leave a positive dry mass.
- `sea_level_thrust_n` and `vacuum_thrust_n`: finite Newtons with `0 <= sea_level_thrust_n <= vacuum_thrust_n` and `vacuum_thrust_n > 0`.

## Optional guidance block (payload schema 2)

Adding a `guidance:` mapping upgrades the baked `role: ordnance` pack from payload schema `1` to payload schema `2` (guided missile with bounded normal force, induced drag, fin steering, TVC, HOBS turn-in with anti-loop latch, and canonical PN/APN autopilot):

```yaml
guidance:
  midcourse_hz: 25.0
  terminal_hz: 80.0
  pn_gain: 4.0
  apn_gain: 0.5
  cn_alpha_per_rad: 12.0
  cn_max: 4.5
  induced_drag_k: 0.12
  fin_cn_per_rad: 2.5
  fin_arm_m: 1.1
  fin_max_rad: 0.35
  fin_rate_radps: 6.0
  tvc_max_rad: 0.20
  tvc_rate_radps: 8.0
  tvc_arm_m: 1.3
  max_accel_mps2: 350.0
  max_aoa_rad: 0.45
  max_rate_radps: 6.0
  handoff_cone_rad: 1.0471975511965976
  rate_kp: 0.35
  aoa_kp: 4.0
  # Optional modular guidance capabilities; omitted keys keep legacy defaults:
  # navigation_suite: ins_gnss       # none | vertical_gyro | ins | ins_gnss
  # guidance_law: pn_apn             # pn_apn | angle_only_pn | pure_pursuit
  # handoff_mode: omniscient_hobs    # omniscient_hobs | lobl_fov_only
  # nominal_closing_speed_mps: 0.0   # finite, >= 0; used only when measured closing is unavailable
  # fin_hinge_q_ref_pa: 0.0          # finite, >= 0; 0 disables hinge-moment derating (legacy bit-identical)
```

- `midcourse_hz` and `terminal_hz`: finite frequencies in `[0.0, 240.0]` Hz. `0.0` is a continuous analog seeker updated every physics substep; a positive rate retains the canonical accumulated-elapsed schedule. Cartesian PN/APN switches from `midcourse_hz` to `terminal_hz` when estimated $t_{\text{go}} < 2.0\text{ s}$; range-free tracks and pure pursuit use `terminal_hz` directly. Legacy assets retain their prior narrower rates.
- `pn_gain`: finite and positive for `pn_apn` and `angle_only_pn`; finite and `>= 0` for `pure_pursuit`.
- `cn_alpha_per_rad`, `cn_max`, `fin_rate_radps`, `tvc_rate_radps`, `max_accel_mps2`, `max_aoa_rad`, `max_rate_radps`, `rate_kp`, `aoa_kp`: positive finite values.
- `apn_gain`, `induced_drag_k`, `fin_cn_per_rad`, `fin_arm_m`, `fin_max_rad`, `tvc_max_rad`, `tvc_arm_m`: nonnegative finite values.
- `handoff_cone_rad`: finite angle in `(0, pi]`.
- `navigation_suite`: optional enum, default `ins_gnss`. `none` removes gravity compensation (physical `-g` still acts, so the missile droops); `vertical_gyro`, `ins`, and `ins_gnss` provide the same vertical-reference gravity compensation for PN-like laws. No navigation error dynamics are modeled here.
- `guidance_law`: optional enum, default `pn_apn`. `pn_apn` is the legacy PN/APN law for Cartesian tracks, reduced to angle-only PN with zero APN for angle-rate tracks. `angle_only_pn` is pure LOS-rate PN `N * Vc * (omega x u)` with zero APN, using measured positive closing speed or `nominal_closing_speed_mps`. `pure_pursuit` steers the nose directly at the LOS with `min(max_rate_radps, aoa_kp * theta_obs)` and needs no range, `t_go`, or closing speed.
- `handoff_mode`: optional enum, default `omniscient_hobs`. Legacy mode turns HOBS toward any target before the permanent anti-loop latch. `lobl_fov_only` commands zero pitch/yaw rate outside `handoff_cone_rad`, never latches `HobsLatched`, and guides immediately with the configured law once the target is inside the cone.
- `nominal_closing_speed_mps`: optional finite number `>= 0`, default `0.0`. Used by angle-only PN when measured closing speed is not positive. A valid angle-rate PN track with neither positive measured closing nor positive nominal closure is rejected; it is never reconstructed from own-ship state.
- `fin_hinge_q_ref_pa`: optional finite number `>= 0` in Pa, default `0.0`. Zero preserves the legacy fin law bit-for-bit. A positive value models aerodynamic fin hinge-moment saturation: with local wind-relative dynamic pressure `qBar = 0.5 * rho * speed^2` (the same `qBar` used for aerodynamic forces in the step), the available fin deflection and fin slew-rate limits are both multiplied by `k = 1 / (1 + qBar / fin_hinge_q_ref_pa)`: `finMaxEff = fin_max_rad * k`, `finRateEff = fin_rate_radps * k`. Both pitch/yaw fin targets clamp to `finMaxEff` and slew with `finRateEff * dt`; after slew the `(FinPitchRad, FinYawRad)` vector is radially clamped to magnitude `finMaxEff` preserving direction (four fins share one radial budget). TVC authority/limits are unchanged, and the aerodynamic fin moment coefficient is unchanged. Derating therefore naturally reduces fin authority at low altitude/high speed and leaves the near-vacuum high-altitude case close to the un-derated design. This is a per-missile optional capability and is deliberately not part of the section-17 capability flags: `HasNonDefaultCapabilities` stays false for a positive hinge reference alone, so section 17 is not emitted unless one of its four legacy-capability fields is non-default.

The four capability keys are optional and default to legacy behavior. When all four are default, baking emits no new section and legacy packs are byte-identical. When any is non-default, baking appends optional role-local **section 17** after the other ordnance sections: header `id = 17`, `flags = 0`, `version = 1`, `reserved = 0`, `length = 12` (little-endian header as for other ordnance sections), followed by `navigation_suite u8`, `guidance_law u8`, `handoff_mode u8`, `reserved u8` (must be zero), and `f64 nominal_closing_speed_mps` (little-endian). The base payload schema remains `2`. Load rejects wrong flags/version/length, unknown enum bytes, nonzero reserved byte, invalid nominal closure, and section 17 on unguided ordnance. See [the Slice 1 guidance contract](design/R3C_MISSILE_GUIDANCE_CONTRACT.md) for the track, clock, and hashing rules.

When `fin_hinge_q_ref_pa > 0`, baking appends optional role-local **section 19** after section 17 (if any) and before radar-only sections: header `id = 19`, `flags = 0`, `version = 1`, `reserved = 0`, `length = 8`, followed by one little-endian `f64` `fin_hinge_q_ref_pa` (Pa). Omitted when zero (including omitted key), so all legacy/current packs without the key remain byte-identical and the reference config-set hash is unchanged. Load rejects section 19 on non-ordnance roles, on unguided ordnance, any wrong flags/version/length, and non-finite or negative values. The base payload schema remains `2`; configs and tests can detect support by reading `OrdnanceGuidanceDefinition.FinHingeQRefPa` (0.0 default).

## Optional passive SARH seeker block (ordnance section 7)

Adding a `seeker:` mapping to a guided `role: ordnance` asset selects
`OrdnanceSeekerKind.SemiActiveRadar` and appends optional role-local **section 7**
(`flags = 1` required, `version = 1`) after the definition/RCS/mount sections. The
base payload schema stays `1` (unguided) or `2` (guided); a legacy pack without
section 7 is byte-identical and keeps its existing launcher-track
(`OrdnanceSeekerKind.LauncherTrackDatalink`) or `None` behavior. The ordnance
constructor signature is unchanged.

```yaml
seeker:
  receiver:                 # same receiver fields as radar/rwr/ew_pod assets
    role: one_way_intercept
    passband: x
    coherence: coherent_pulse_doppler
    angle_tracker: monopulse      # monopulse | conical_scan
    steering: msa
    polarization: horizontal
    eccm_flags: [slb]
    center_frequency_hz: 9500000000.0
    bandwidth_hz: 2000000.0
    noise_figure_lin: 3.0
    min_detectable_signal_w: 1.0e-16
    system_loss_lin: 2.0
    antenna:
      mainlobe_gain_lin: 80.0
      sidelobe_gain_lin: 0.3
      half_beamwidth_rad: 0.25
  gimbal_limit_rad: 1.0               # (0, pi/2], off-boresight from missile +X
  doppler_gate_half_width_mps: 90.0   # > 0, bistatic path-rate gate half-width
  min_closing_speed_mps: 50.0         # >= 0, minimum -path_rate
  coast_duration_s: 0.25              # > 0; lock lost after this gap
  drop_threshold_s: 1.0               # >= coast; latch/filter reset after this gap
  require_continuous_illumination: true
  require_rear_reference: false
  midcourse_datalink: false           # optional, default false; opt-in add-on only
  handoff_range_m: 1500.0             # optional, default 0 = no midcourse handoff
  flood_illumination: false           # optional, default false; true accepts any eligible in-passband channel (flood/HOJ bypass)
  front_end:                          # optional; per-seeker receiver stage config, omitted fields inherit legacy defaults
    false_alarm_probability_pfa: 1.0e-6
    glint_factor: 0.25
    bypass_cfar_threshold: false
  ccm:                                # optional; per-seeker CCM thresholds, omitted = kernel defaults
    conical_scan_am_sensitivity_rad: 0.1
    leading_edge_range_gate_m: 75.0
    bypass_ccm_gates: false
  # Required iff require_rear_reference: true (own rear-facing pattern):
  # rear_reference:
  #   antenna:
  #     mainlobe_gain_lin: 10.0
  #     sidelobe_gain_lin: 0.5
  #     half_beamwidth_rad: 1.2
```

Strict validation: `receiver` must be a valid `RfReceiverSpec` with
`role: one_way_intercept`; `gimbal_limit_rad` in `(0, pi/2]`;
`doppler_gate_half_width_mps > 0`; `min_closing_speed_mps >= 0`;
`coast_duration_s > 0`; `drop_threshold_s >= coast_duration_s`;
`handoff_range_m >= 0`; `require_rear_reference` requires a valid dedicated
`rear_reference.antenna`; unknown keys or missing fields fail `ConfigBaker.Bake`;
baked packs are round-tripped through `SimDef.Load`. A `seeker:` block is valid
only on guided ordnance: omitting `guidance:` is rejected at bake time, and raw
packs carrying a seeker section on an unguided schema are rejected on load.
`midcourse_datalink` is optional and defaults to `false`; it is an explicit
opt-in add-on valid only with `require_continuous_illumination: false` (setting
it true with continuous illumination is rejected). The baseline SARH seeker is
a plain passive receiver and assumes no midcourse datalink, no rear-reference
receiver, and no INS/GNSS add-on; `handoff_range_m` only has an effect when
midcourse datalink is enabled and a nonzero launcher track id is bound.
`receiver.angle_tracker` and `receiver.eccm_flags` are parsed and stored and now
run through the shared `CounterCountermeasureGate` on detected returns (R2-E):
`conical_scan` trackers accumulate conical-scan AM angle bias while `monopulse`
is AM-immune; `LeadingEdge`, `PhaseAnomaly` and other ECCM flags follow shared gate
behavior on the constructed seeker detection (noise-power Js fields are zero on
that gate input, so noise continues to act through physical SINR; seeker-side
HOJ/SLC fallback is not enabled). Angle accuracy still uses the same
monopulse-style CRLB/glint formula regardless of tracker. The optional `ccm:`
mapping overrides the seeker's CCM thresholds; omitted fields inherit
`SarhSeekerKernel.DefaultCcmConfig` (`slb_guard_ratio_lin=4`,
`slc_null_depth_lin=0.01`, `leading_edge_range_gate_m=75`,
`range_rate_consistency_tol_mps=40`, `conical_scan_am_sensitivity_rad=0.1`,
`cross_eye_angle_scale_rad=0.05`, `cross_eye_phase_anomaly_tol_rad=0.3`,
`bypass_ccm_gates=false`). Unknown keys or invalid thresholds fail bake. `seeker.front_end` (optional mapping, same twelve keys as radar `front_end`: false_alarm_probability_pfa, cfar_reference_cells_half_n integer, non_coherent_integrations_n integer, mlc_notch_half_width_mps, blind_speed_half_width_mps, monopulse_slope_km, glint_factor, look_down_clutter_sigma0_lin, chaff_in_cell_rcs_m2, origin_altitude_m, bypass_coherent_filter, bypass_cfar_threshold) inherits legacy defaults for omitted fields, rejects unknown keys/non-integer counts/invalid ranges, and bakes to optional role-local ordnance section id 16 (flags=0, version=1, 74 bytes: eight LE `f64` in the same order as radar front-end, `int32` CFAR half-cells, `int32` non-coherent integrations, two strict `u8` bypass flags); it is valid only alongside a SARH seeker section 7 and absent leaves legacy packs byte-identical. `SimWorld.UpdateSarhOrdnance` passes `SarhSeekerSpec.FrontEnd` to `EvaluateSarhSeeker`. Illuminator matching (R2-E channel coding) requires the seeker's tuned carrier to lie within one emission channel bandwidth of the radar centre (`|f_emission - f_seeker| <= max(1.0, emission.BandwidthHz)`) in addition to existing mode/waveform/passband eligibility; `flood_illumination: true` explicitly bypasses that tuned-channel check for flood/HOJ illumination modes. The flag is section-7 `flags` bit 3 (`0x08`); payload length stays 151 bytes.

**Binary layout, section 7** (little-endian, no padding): `seeker_kind` (`u8`,
must be `3`), `flags` (`u8`, bit 0 `RequireContinuousIllumination`, bit 1
`RequireRearReference`, bit 2 `MidcourseDatalinkEnabled`, bit 3 `FloodIllumination`, other bits rejected), `RfReceiverSpec` in the existing
`WriteReceiverSpec` order (`role` u8, `passband` u32, `coherence` u8,
`angle_tracker` u8, `steering` u8, `polarization` u8, `eccm_flags` u32, then
`center_frequency_hz`, `bandwidth_hz`, `noise_figure_lin`, `min_detectable_signal_w`,
`system_loss_lin`, and antenna `mainlobe_gain_lin`, `sidelobe_gain_lin`,
`half_beamwidth_rad` as `f64`), six `f64` (`gimbal_limit_rad`,
`doppler_gate_half_width_mps`, `min_closing_speed_mps`, `coast_duration_s`,
`drop_threshold_s`, `handoff_range_m`), and three `f64` rear-reference antenna
values (`mainlobe_gain_lin`, `sidelobe_gain_lin`, `half_beamwidth_rad`; zeros when
not required). Total payload is 151 bytes; wrong length, kind, flags, enum values
or invalid scalar ranges are rejected by `SimDef.Load`.

**Optional CCM layout, section 13** (`flags = 0` optional, `version = 1`, role
`Ordnance` only, valid only alongside a SARH seeker section 7): 57-byte payload =
seven little-endian `f64` (`slb_guard_ratio_lin`, `slc_null_depth_lin`,
`leading_edge_range_gate_m`, `range_rate_consistency_tol_mps`,
`conical_scan_am_sensitivity_rad`, `cross_eye_angle_scale_rad`,
`cross_eye_phase_anomaly_tol_rad`) followed by one `u8` `bypass_ccm_gates`
(strict 0/1). Written only when the YAML `seeker.ccm:` mapping is present, so
legacy ordnance packs omit it, remain byte-identical, and default to
`SarhSeekerKernel.DefaultCcmConfig`; the base seeker section 7 payload stays 151
bytes. Missing seeker with section 13, wrong length, invalid flag or invalid
thresholds are rejected on load/bake; thresholds are validated by
`CounterCountermeasureGate.ValidateConfig`.

# Ballistic YAML Schema (`role: ballistic`)

A ballistic YAML asset (`role: ballistic`) defines a 3-DOF point-mass gun projectile, chaff cloud, or flare baked to production role ID `5`, section `1`, payload schema `1`.

```yaml
role: ballistic
kind: projectile        # projectile | chaff | flare
mass_kg: 0.102
caliber_m: 0.020
dispersion_rad: 0.0015
cd_curve:
  - [0.0, 0.25]
  - [1.0, 0.45]
  - [3.0, 0.32]
```

For `kind: chaff` or `kind: flare`, add the required `decoy:` block:

```yaml
role: ballistic
kind: flare
mass_kg: 0.20
caliber_m: 0.050
dispersion_rad: 0.01
cd_curve:
  - [0.0, 1.2]
  - [2.0, 1.2]
decoy:
  bloom_time_s: 0.4
  bloom_area_multiplier: 12.0
  burn_time_s: 4.0
  peak_intensity: 1.0
```

- `kind`: `projectile`, `chaff`, or `flare`.
- `mass_kg`: positive finite mass in kilograms.
- `caliber_m`: positive finite diameter in meters (`area = pi * (caliber_m / 2)^2`).
- `dispersion_rad`: nonnegative finite **per-axis** 1-sigma Gaussian angular spread at launch in radians (for orthogonal pitch/yaw Gaussian samples, radial RMS angle is `sqrt(2) * dispersion_rad` and 50% CEP is approximately `1.1774 * dispersion_rad`).
- `cd_curve`: at least two `[mach, cd]` pairs with strictly increasing nonnegative `mach` and nonnegative `cd`.
- `decoy`: required for `chaff` and `flare` (forbidden for `projectile`): positive finite `bloom_time_s`, `burn_time_s`, `peak_intensity`, and finite `bloom_area_multiplier >= 1.0`.

## Optional Chaff Obscuration (`chaff_obscuration:`)

`role: ballistic` with `kind: chaff` (and only that kind) may add an optional `chaff_obscuration:` block that gives the cloud a physical bloomed volume, volumetric extinction and a resonant dipole band response. Without it chaff stays a pure resolved scatterer: radius and extinction are `0`, path loss is exactly `1.0`, and the baked pack bytes are unchanged (no section 7).

```yaml
role: ballistic
kind: chaff
mass_kg: 0.20
caliber_m: 0.050
dispersion_rad: 0.0
cd_curve:
  - [0.0, 1.2]
  - [2.0, 1.2]
decoy:
  bloom_time_s: 0.1
  bloom_area_multiplier: 15.0
  burn_time_s: 10.0
  peak_intensity: 1.0
peak_rcs_m2: 30.0
chaff_obscuration:
  initial_radius_m: 2.0
  max_cloud_radius_m: 20.0
  bloom_time_s: 0.5
  extinction_cross_section_m2_per_kg: 2500.0
  band_extinction_scale: 1.0          # optional, default 1.0
  resonance_frequency_hz: 10000000000.0
  resonance_half_width_hz: 2000000000.0
  doppler_spread_mps: 3.0
```

- `initial_radius_m`: positive finite cloud radius at release (m).
- `max_cloud_radius_m`: finite radius at full bloom, `>= initial_radius_m`. Radius blooms linearly `r(t) = initial + (max - initial) * clamp(t / bloom_time_s, 0, 1)`.
- `bloom_time_s`: positive finite radius-bloom time (s); independent of `decoy.bloom_time_s` (which drives drag area / intensity).
- `extinction_cross_section_m2_per_kg`: finite mass extinction coefficient `sigma_m >= 0` (m^2/kg). At the cloud centre the volumetric extinction is `alpha(t) = sigma_m * mass_kg * intensity * band_extinction_scale / ((4/3) * pi * r(t)^3)` [1/m].
- `band_extinction_scale`: optional finite `>= 0`, default `1.0`; folds into `alpha`.
- `resonance_frequency_hz`: positive finite half-wave dipole design frequency `f0` (Hz).
- `resonance_half_width_hz`: positive finite half-width at half maximum `df` (Hz). The band coupling is the Lorentzian `1 / (1 + ((f - f0) / df)^2)` (unity in band, `0.5` at detuning `+-df`, falling out of band).
- `doppler_spread_mps`: finite `>= 0` internal dipole radial-velocity spread (m/s); widens the same-cell Doppler gate by `2 * doppler_spread_mps / lambda`.
- Unknown keys, non-chaff kinds, missing keys and out-of-range/nonfinite values are rejected at bake time and again by `SimDef.Load`. The block bakes to optional binary section `id == 7` (`flags = 0`, `version = 1`, exactly 8 little-endian `f64` = 64 bytes in the key order above, `band_extinction_scale` always materialised). Older readers skip the optional section; existing packs without it load unchanged.

## Optional Physical Flare Model (`flare_thermal:`)

`role: ballistic` with `kind: flare` only may add an optional `flare_thermal:` block. Without it a flare keeps the legacy kinematics (constant-mass quadratic drag) and legacy `EvaluatedIntensity = peak_intensity * (0.2 + 0.8 * clamp(t / decoy.bloom_time_s, 0, 1))` curve, and the baked pack is byte-identical (no section 22). With it the flare uses the physical smooth rise/burnout envelope, mass-burn drag, optional thruster and per-band radiant intensities; `decoy.peak_intensity` is the scalar peak used by the legacy/ECS `BallisticState.Intensity`, while the `*_peak_wsr` values feed `EvaluateRadiantPrimitive`.

```yaml
role: ballistic
kind: flare
mass_kg: 0.25
caliber_m: 0.050
dispersion_rad: 0.01
cd_curve:
  - [0.0, 0.6]
  - [1.0, 0.7]
  - [3.0, 0.9]
decoy:
  bloom_time_s: 0.2
  bloom_area_multiplier: 4.0
  burn_time_s: 4.5
  peak_intensity: 1.0
flare_thermal:
  rise_time_s: 0.08
  burn_time_s: 4.5
  min_mass_fraction: 0.35
  thruster_force_n: 80.0
  thruster_burn_s: 0.8
  uvc_peak_wsr: 0.0
  near_uv_peak_wsr: 0.0
  swir_peak_wsr: 300.0
  mwir_cont_peak_wsr: 60.0
  mwir_plume_peak_wsr: 240.0
  lwir_peak_wsr: 100.0
```

- All 11 keys are required when the block is present; unknown or missing keys are rejected (`InvalidDataException`) at bake time, twice by `bake-directory`, and again by `SimDef.Load`. Values are linear SI doubles in the key order above.
- `rise_time_s`: finite `> 0` (s); ignition envelope `1 - exp(-t / rise_time_s)`.
- `burn_time_s`: finite `> 0` (s); thermal flame lifetime. Envelope is exactly zero at `t <= 0` and `t >= burn_time_s`; it is flat through `0.85 * burn_time_s` and then descends with the smoothstep `x^2(3 - 2x)`, `x = (t - burn) / (0.85*burn - burn)`, to zero at burnout. `Active` is `t < burn_time_s`. The ECS `Intensity` is `decoy.peak_intensity * envelope(t)`; `decoy.burn_time_s` is superseded by the thermal burn time when the block is present.
- `min_mass_fraction`: finite in `(0, 1]`; remaining mass `mu(t) = max(min_mass_fraction, 1 - (1 - min_mass_fraction) * t / burn_time_s)` fuel burn. Effective mass `mass_kg * mu(t)` drives drag acceleration `k = 0.5 * rho * area(t) * Cd(M) / (mass_kg * mu)` and thruster acceleration.
- `thruster_force_n`: finite `>= 0` newtons, active while `t < thruster_burn_s`; applied along the current wind-relative velocity direction. `thruster_burn_s`: finite `>= 0` seconds; must be `> 0` when force is positive (a zero-force flare may use `thruster_burn_s: 0`). Each tick integrates `ds/dt = a_T - k s^2` exactly in closed form (terminal speed `sqrt(a_T/k)`), then adds wind and gravity and advances position. Legacy flares (`FlareThermal == null`) keep the original constant-mass drag arithmetic bit-for-bit.
- `uvc_peak_wsr`, `near_uv_peak_wsr`, `swir_peak_wsr`, `mwir_cont_peak_wsr`, `mwir_plume_peak_wsr`, `lwir_peak_wsr`: finite nonnegative peak band intensities in W/sr in the flare frame; at least one must be positive. Laser bands are not emitted. Intensities at flight time `t` are `peak * envelope(t)` and are exposed blind through `BallisticDefinition.EvaluateRadiantPrimitive(in state)` (non-opaque; position/velocity from state; radius from `EvaluateAreaM2(t)`; default at envelope zero). Source peaks are before atmospheric propagation; use `OpticalPathIntegrator` to obtain sensor-reaching contrast and the two-colour ratio.
- The block bakes to optional binary section `id == 22` (`flags = 0`, `version = 1`, reserved `0`, length `88`, eleven little-endian `f64` in the order: rise, burn, min mass fraction, thruster force, thruster burn, UVC, NearUV, SWIR, MWIR_Cont, MWIR_Plume, LWIR). It is appended only for authored flares after existing optional ballistic sections; absent blocks leave legacy flare bytes and the baseline config-set hash unchanged. `SimDef.Load` rejects section 22 on any non-Ballistic role, wrong flags/version/length, trailing bytes, truncated packs and any payload that fails `FlareThermalParameters.Validate()` as `InvalidDataException`.
- The physical flare does not change snapshot schema 18: no new persistent fields are stored; flight time, position, velocity, active flag and scalar intensity already round-trip through `BallisticState`. Band intensities are derived deterministically from `FlightTimeS` and the baked parameters, so replay, state hash, snapshot restore and `CloneForScratch` remain identical for legacy and thermal flares.

# DLZ Grid YAML Schema (`SimCli bake-dlz`)

A DLZ grid YAML configures offline Dynamic Launch Zone baking from an ordnance `.simdef` and atmosphere `.simdef` into a `role: dlz` pack (production role ID `6`, section `1`, payload schema `1`):

```yaml
launch_altitudes_m: [1000.0, 5000.0]
launch_machs: [0.6, 1.2]
target_altitudes_m: [1000.0, 5000.0]
target_machs: [0.5, 1.0]
target_aspects_rad: [0.0, 1.5707963267948966, 3.141592653589793]
min_range_m: 300.0
max_range_m: 12000.0
search_steps: 12
max_flight_s: 20.0
dt: 0.016666666666666666
evasion_accel_g: 5.0
warhead:
  arming_delay_s: 0.5
  proximity_radius_m: 12.0
  frag_cone_half_angle_rad: 1.0471975511965976
  frag_mass_kg: 4.5
  lethal_energy_threshold_j: 50000.0
  target_radius_m: 2.0
```

- `launch_altitudes_m`, `launch_machs`, `target_altitudes_m`, `target_machs`, `target_aspects_rad`: strictly increasing finite axes with at least two breakpoints each (`launch_machs`/`target_machs >= 0`, `target_aspects_rad` in `[0, pi]`).
- `min_range_m`, `max_range_m`: finite search bounds with `0 <= min_range_m < max_range_m`.
- `search_steps`: binary-search iteration count in `[1, 32]`.
- `max_flight_s`, `dt`: positive finite flyout horizon and simulation timestep.
- `evasion_accel_g`: nonnegative finite lateral turn G-load for the $R_{\text{ne}}$ cold-turning target.
- `evasion_reaction_delay_s`: optional finite nonnegative reaction delay (s) before the $R_{\text{ne}}$ cold-turning target starts its lateral turn (default `0` = legacy immediate turn); during the delay the target continues straight at its nominal aspect velocity with zero turn and zero acceleration.
- `evasion_induced_drag_bleed_mps2_per_g2`: optional finite nonnegative effective excess induced-drag deceleration coefficient (default `0` = legacy constant-speed evader), in m/s^2 per squared lateral g. Only while the $R_{\text{ne}}$ evader turns: `a_lat = speed * abs(deltaH) / dt`, deceleration `a_bleed = coefficient * (a_lat / 9.80665)^2`, and explicit speed update `speed_next = max(0, speed - a_bleed * dt)`; with the current speed the turn rate is capped so lateral acceleration stays at `evasion_accel_g * 9.80665`. The helper clamps next speed at zero if the decrement reaches or crosses zero; otherwise, because the turn-rate guard is zero at speed `<= 1 m/s`, a step from above `1 m/s` that lands in `(0, 1]` leaves a residual speed with `deltaH == 0` on following ticks, so turning and further bleed stop and the evader coasts straight at that residual speed. Zero coefficient, zero heading change (reaction delay, straight flight, completed turn) or speed `<= 1 m/s` gives no bleed. Simplified 2D level-manoeuvre drag bleed only; no drag polar, thrust, stall, altitude loss, dive/3D evasion or energy recovery.
- `warhead`: `arming_delay_s >= 0`, `proximity_radius_m >= 0`, `0 < frag_cone_half_angle_rad <= pi/2`, `frag_mass_kg >= 0`, `lethal_energy_threshold_j > 0`, `target_radius_m > 0`. Optional root keys for audit #29 v1 constraints (core evader keys and retained B43–B46 controls; the 41 removed synthetic error keys are unknown/rejected): `max_battery_s` (finite > 0 or `+Infinity`, default +Infinity = legacy max_flight_s only; caps launch-to-detonation flight to `floor(max_battery_s/dt+1e-9)` steps, zero steps means no flyout/detonation) and `require_lethal_kill` (boolean, default false = legacy detonation-only; true requires `outcome.Detonated` and `AirframeDestroyed` kill for a DLZ hit). `datalink_latency_s` (finite >= 0 seconds, default 0 = legacy real-time truth track cue) injects a stale guidance track: in RunShot and the finite-lag evading loop it is back-propagated from target truth with `lag=min(latency, flightTime)` (pos - v*lag + 0.5*a*lag^2, v - a*lag); in the evading loop when `latency >= elapsed flight` the cue is held at launch-time evader position/velocity with zero cue acceleration (RunShot launch-state hold). `seeker_acquisition_range_m` (default +Infinity = legacy always-current track; finite >0 or +Infinity accepted) gates active-seeker current target track inside actual range in RunShot and evading DLZ loop; outside the range the datalink/INS latency cue applies (zero latency truth outside and truth inside => unchanged legacy). `seeker_lock_time_s` (default 0 = immediate lock on entering; finite >= 0 seconds) requires continuous in-basket dwell before the seeker track replaces the datalink cue; leaving the basket resets the dwell (`TerminalLethality.AdvanceSeekerLock`). `evasion_reaction_delay_s` (default `0` s = legacy immediate evader turn; finite >= 0) delays the `R_ne` evading target's cold (+X) lateral turn: during the first delay seconds of flyout elapsed time the target keeps its nominal aspect heading, velocity and speed constant (zero turn/acceleration), and the first tick whose start-of-tick elapsed time reaches the delay (within 1e-12 s) resumes the turn toward cold (+X) using `turnRateMax = evasion_accel_g*9.80665/speed` (zero when current speed <= 1 m/s, with speed equal to targetSpeed when the induced-drag bleed below is zero) clamped to the shortest wrapped heading error. `DlzBaker.ComputeEvaderHeadingDelta` implements that tick step. `evasion_induced_drag_bleed_mps2_per_g2` (default `0` m/s^2 per squared lateral g = legacy constant-speed evader; finite >= 0) adds optional manoeuvre-induced drag speed bleed only while that evader is turning: achieved lateral acceleration `a_lat = speed * abs(deltaH) / dt`, lateral load factor magnitude `a_lat / g0` (`g0 = 9.80665 m/s^2`), excess induced-drag deceleration `a_bleed = evasion_induced_drag_bleed_mps2_per_g2 * (a_lat/g0)^2`, and explicit speed update `speed_next = max(0, speed - a_bleed*dt)` via `DlzBaker.ComputeEvaderNextSpeedMps`, with current speed used for `vel`, the current-speed turn-rate cap and `nextVel = speed_next*(cos nextHeading, sin nextHeading)` in the midpoint propagation and cue acceleration. Zero coefficient leaves speed and all legacy arithmetic unchanged; there is no bleed with zero heading change (reaction delay, straight/cold flight, completed turn, or speed <= 1 m/s), at sustained full lateral command the deceleration is the coefficient times `evasion_accel_g^2`, turns stay capped at `evasion_accel_g` g as speed falls. The helper clamps next speed at zero when a decrement reaches or crosses zero; otherwise, because the turn-rate guard is zero at speed <= 1 m/s, a step from above 1 m/s that lands in (0, 1] leaves a residual speed with deltaH == 0 on following ticks, so turning and further bleed stop and the evader coasts straight at that residual speed. Non-evading RunShot, RMax/RMin, the existing guidance/lethality/EVA models, RNG draw order/counts, pack layout and all other fields are unchanged (changed evader kinematics still feed the existing cue/guidance/lethality inputs). This models a deterministic pre-turn delay and a deterministic 2D level-manoeuvre excess-drag slowdown only (no variable/random reaction-time distribution, drag polar/thrust/density/Mach dependence, stall, altitude loss, diving/3D evasion, energy recovery or additional turn-rate limits). Negative/non-finite values of either evader key fail `InvalidDataException`. Zero `datalink_latency_s` and zero `seeker_lock_time_s` are valid defaults; invalid values (nonpositive or NaN `max_battery_s`/`seeker_acquisition_range_m`, negative or non-finite `datalink_latency_s`/`seeker_lock_time_s`, malformed booleans) fail `InvalidDataException`; legacy grids omitting them are unchanged. See `Docs/design/R3C_DLZ_CONSTRAINTS.md`. Zero `proximity_radius_m` denotes a contact-fuzed warhead (direct hit only); zero `frag_mass_kg` denotes a kinetic hit-to-kill warhead (direct hit only, no fragment/blast charge); negative values are rejected. DLZ grids use `TerminalLethality` detonation outcomes, so contact/kinetic cells register direct-hit detonations only.

## Optional RF & Sensor Mount Sections

Both `role: ordnance` and `role: ballistic` accept optional `rcs` (`nose_m2`, `beam_m2`, `tail_m2`) and `sensor_mounts` (`kind`, `asset`, `offset_body_m`, optional `mount_to_body`). Additionally, `role: ballistic` with `kind: chaff` accepts an optional positive `peak_rcs_m2` bloom parameter and an optional `chaff_obscuration:` block (above); `kind: flare` accepts the optional `flare_thermal:` block (above).
