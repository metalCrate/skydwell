---
title: "Ordnance YAML Schema"
status: design-note
last_verified: "2026-12-22"
sources:
  - "CONTRACTS.md"
  - "research/WT_ORDNANCE_FM.md"
---

# Ordnance YAML Schema

An ordnance YAML asset (`role: ordnance`) defines a 6-DOF axisymmetric rigid body (missile, rocket, or unguided bomb) baked to production role ID `4`, section `1`, payload schema `1` (unguided) or payload schema `2` (when `guidance:` is present).

Modular composition: on `role: ordnance`, `aero`, `motor`, `guidance`, `seeker`, and `rcs` may each be inline or a `ref:` to a standalone component YAML with optional `override:`. A seeker component may in turn reference `receiver`, `front_end`, and `ccm` components. On `role: ballistic`, `rcs`, `decoy`, and `chaff_obscuration` accept the same syntax. See [modular YAML component composition](CONTRACTS.md#modular-yaml-component-composition) for the component format, frozen allowlist, root-jailed path rules, override merge, cycle/depth limits, and `BakeDirectory` validation. The assembled pack is byte-identical to the inline asset. Phase 4B adds a top-level `ir_seeker:` optional mapping (inline only; it is not a `ref:` component type) and an optional top-level `thermal_source:` mapping on `role: airframe` and `role: ordnance` (inline only). `SensorMountKind.Dircm = 7` adds `kind: dircm` to `sensor_mounts`, resolving a `role: dircm` asset documented in [SENSOR_SCHEMA.md](SENSOR_SCHEMA.md#role-dircm).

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

## Optional live battery lifetime (`max_battery_s`, section 31)

`role: ordnance` may author an optional root `max_battery_s`. Omission or an explicit `Infinity`/`+Infinity` literal means unlimited lifetime and emits no section, keeping legacy pack bytes identical. A finite value must be positive seconds; zero, negative, NaN, overflowing numeric literals (such as `1e400`), and nonnumeric values are rejected at bake time. Finite values bake as optional role-local **section 31** (`flags = 0`, `version = 1`, one little-endian `f64`, 8 bytes) appended after every other section and are exposed as `OrdnanceDefinition.MaxBatteryS`. Malformed section 31 payloads or the section on a non-ordnance role are rejected on load.

Live expiry is step-aligned. Another complete `Step`/`StepGuided` integration is allowed only when `flight_time_s + dt <= max_battery_s + BatteryStepToleranceS(max_battery_s, dt)` where `BatteryStepToleranceS(limit, dt) = 1e-9 * max(dt, limit)`; the endpoint at the deadline is inclusive, so a single step never crosses the cutoff. Once no complete step fits, the live solver performs no further guidance, thrust, drag, or attitude update. In a multi-body world the next tick marks the ordnance `pendingDespawn`, stages `EventCode.BatteryExpired` with reason `None`, skips its fuze and sensors for that tick, and despawns it at lifecycle flush (`ClearSoaSlot` / `ClearRfSlot` / EO/IR cleanup); a sub-timestep battery therefore emits only the expiry event and no integration. In a single-body world the state is left unchanged and `SimWorld.HasOrdnanceBatteryExpired` becomes true. `TerminalLethality.RunShot` (populating valid initial pre-step state and miss distance if expired at step 0) and the `DlzBaker` evading loop stop before attempting an expired step (`floor((effectiveBatteryS + BatteryStepToleranceS(effectiveBatteryS, dt)) / dt)` using the tighter of grid `max_battery_s` and asset `MaxBatteryS`), so a live asset battery bounds live gameplay and DLZ baking consistently without relying on a grid-level cap.

The battery is a simple cutoff, not an energy, thermal, or guidance-quality model. Expiry does not add a new snapshot field or change old pack bytes: it is derived from authored lifetime plus serialized flight time.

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

### Phase 4B composable GNC fields

Add these optional keys to the existing `guidance:` block (all omitted → legacy behavior and byte-identical pack):

```yaml
guidance:
  # ... existing keys unchanged (navigation_suite, guidance_law, handoff_mode,
  # nominal_closing_speed_mps, midcourse*, terminal_hz, handoff_cone_rad, ...) ...
  guidance_computer: analog_rate_loop       # optional: digital_hybrid_gnc (default) | analog_rate_loop
  closing_speed_source: nominal_constant    # optional: none (default) | measured_doppler | nominal_constant | ins_or_optical_expansion
  nav_sensors: [roll_rate_damper]           # optional sequence of sensor flag names; omit to derive from the computer/suite
```

- **`guidance.guidance_computer`** (parsed inline in `ConfigBaker.WriteOrdnance`, `SimCli/ConfigBaker.cs` ~line 1359): optional string, default `digital_hybrid_gnc`. Accepted: `analog_rate_loop`, `digital_hybrid_gnc`. Any other scalar throws `InvalidDataException("Unsupported guidance.guidance_computer; expected analog_rate_loop or digital_hybrid_gnc.")`. `analog_rate_loop` is the single-channel lag-filtered analog rate loop (Gen 1–2 IR and early analog SARH); `digital_hybrid_gnc` is the legacy digital default. Bakes as `byte` `0`/`1` in section 23 only when non-default.
- **`guidance.closing_speed_source`** (landed): optional string, default `none`. Accepted: `none` (`None=0`), `measured_doppler` (`1`), `nominal_constant` (`2`), `ins_or_optical_expansion` (`3`, reserved for 4C; accepted and stored, no new 4B behavior). Unknown text throws `InvalidDataException("Unsupported guidance.closing_speed_source; expected none, measured_doppler, nominal_constant, or ins_or_optical_expansion.")`. A Gen 1–3 passive IR asset should author `nominal_constant` with `nominal_closing_speed_mps` > 0 for angle-only PN (IR tracks are always stamped `NominalConstant` at runtime, so guidance picks the nominal speed regardless); SARH assets normally leave `none` (the kernel stamps `MeasuredDoppler`).
- **`guidance.nav_sensors`** (landed): optional YAML sequence (not a scalar, not a bitmask integer) of flag names, resolved bitwise-OR:
  `none` (`0`), `roll_rate_damper` (`1<<0`), `rate_gyro_3axis` (`1<<1`), `vertical_reference` (`1<<2`), `imu_ins` (`1<<3`), `gnss` (`1<<4`), `baro_altimeter` (`1<<5`), `radar_altimeter` (`1<<6`). Non-scalar entries throw `InvalidDataException("Each guidance.nav_sensors entry must be a scalar flag name.")`; unknown names throw `InvalidDataException("Unknown guidance.nav_sensors flag '<text>'.")`; `none` combined with any other flag throws `InvalidDataException("guidance.nav_sensors cannot combine 'none' with other flags.")`. An empty sequence `[]` or `[none]` resolves `NavSensorMask.None` (installed: no sensors; no implicit fallback). Omitting `nav_sensors` derives the installed mask: `analog_rate_loop` → `roll_rate_damper` only; `digital_hybrid_gnc` → legacy mapping of `navigation_suite` (`none` → `roll_rate_damper`; `vertical_gyro` → `vertical_reference`; `ins` → `imu_ins + vertical_reference`; `ins_gnss` → `imu_ins + vertical_reference + gnss`). When `nav_sensors` is authored it overrides that mapping; `navigation_suite` remains a legacy compatibility field and still drives section-17 emission through the unchanged `HasNonDefaultCapabilities` rule. `baro_altimeter`/`radar_altimeter` are reserved bits: accepted, stored and hashable, no sea-skimming or altitude behavior in 4B. Only `vertical_reference` changes guidance physics in 4B (it gates the `+(0,0,g)` gravity compensation in both Cartesian `PnApn` and angle-rate PN).
- **Validation and compatibility.** Undefined bits or unknown computer/source bytes fail construction (`ArgumentOutOfRangeException`) and therefore bake/load (`InvalidDataException`). `analog_rate_loop` additionally rejects: any `sensor_mounts` on the asset, `seeker.midcourse_datalink: true`, and any asset carrying both `seeker:` (SARH) and `ir_seeker:`; these throw `ArgumentException` from `OrdnanceDefinition.ValidateGncCompatibility` (surfaced as a bake error; `InvalidDataException` from the self-load check on pack load). `digital_hybrid_gnc` accepts all combinations. Unknown keys under `guidance:` are rejected by `guidanceFields.Finish()`.
- **Binary section 23 — GNC extension (landed; optional role-local ordnance section).** Emitted by `ConfigBaker` only when `GuidanceComputerKind != DigitalHybridGnc`, `ClosingSpeedSource != None`, or `InstalledNavSensors != FromLegacy(NavigationSuite)`. Header: `id=23` (`u16`), `flags=0` (`u16`), `version=1` (`u16`), reserved `0` (`u16`), `length=6` (`u32`); payload: `installed_nav_sensors` (`u16` LE), `guidance_computer` (`u8`: `0=analog_rate_loop`, `1=digital_hybrid_gnc`), `closing_speed_source` (`u8`: `0..3`), reserved (`u16` LE, must be zero). Emitted after section 19 and before 24/25. `SimDef.Load` rejects section 23 on a non-ordnance role (`InvalidDataException("Ordnance GNC extension section is only valid for ordnance packs.")`), wrong flags/version/length (`"Incompatible ordnance GNC extension section."`), section 23 on unguided ordnance (`"GNC extension section requires guided ordnance."`), and a payload length other than 6, nonzero reserved bytes, undefined nav bits or unknown computer/source enums (`"Invalid ordnance GNC extension section."`), all as `InvalidDataException`. Absent section 23 keeps the mapping above. Older readers skip it because `flags=0`. Base ordnance payload schema remains `2`.
- **Legacy defaults on the wire.** A legacy guided asset (no new keys, default `navigation_suite: ins_gnss`, digital computer, source `none`) resolves `InstalledNavSensors = LegacyDefault` and emits neither section 23 nor changed section-17 bytes, so its pack bytes and hash are unchanged. An asset that already authored a non-default `navigation_suite` emits section 17 as before and still emits no section 23 when computer/source are default and `InstalledNavSensors == FromLegacy(NavigationSuite)`.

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

## Optional IR seeker block (`ir_seeker:`) - ordnance sections 24, 26 and 27

Landed in `SimCore/IrSeeker.cs`, `SimCore/EoIrPersistence.cs` (`IrSeekerPersistence`, `IrSeekerDetectorPersistence`, `IirSeekerPersistence`), `ConfigBaker.ReadIrSeekerSpec`, `SimDef.ReadIrSeeker`. Allowed on `role: ordnance` only, requires a `guidance:` block, cannot be combined with the passive SARH `seeker:` block, and is fire-and-forget (external cue only; no LOAL/midcourse datalink). It defines the blind Gen 1-4 seeker; the guidance law, computer, nav sensors and nominal closing speed are still authored in `guidance:`. The YAML block has **34 numeric values**: the original 33 persisted knobs plus `ifov_rad` (instantaneous detector IFOV), which is separate from the legacy `field_of_view_rad` scan/tracking FOV and is persisted only by optional binary section 26 when it differs from the value section 24 alone reconstructs, `min(kind default IFOV, persisted scan FOV)` (every non-default `gen4_iir` FOV emits section 26 because its derived pixel IFOV differs from that reconstruction). Phase 4C adds seven Gen 4 numeric knobs (`fpa_update_hz`, `saturation_irradiance_wm2`, `ncc_break_threshold`, `ncc_adapt_alpha`, `veiling_glare_radius_px`, `veiling_glare_exponent`, `agc_headroom_ratio`) plus the capability selector (`capability_preset` or `iir_capabilities`); those eight additions are persisted in optional role-local section 27. In C# the immutable `IrSeekerSpec` carries one further numeric property, `IrccmBrightnessMinStepRatio` (default `0.15`), the EMA-excess-normalized brightness-trigger abruptness guard; it has **no YAML key** and is **not persisted**, so every baked or loaded asset uses `0.15`.

```yaml
ir_seeker:
  kind: gen1_reticle               # REQUIRED: gen1_reticle | gen2_rosette | gen3_two_color | gen4_iir
  preferred_mode: none             # optional: none (default) | reticle_am | rosette_fm | two_color_ratio | two_color_near_uv | imaging_fpa
                                   #   gen1 accepts only none|reticle_am; gen2 only none|rosette_fm;
                                   #   gen3 only none|two_color_ratio|two_color_near_uv; gen4 only none|imaging_fpa
  midcourse_datalink: false       # optional bool; only false accepted; true is rejected (no LOAL/midcourse datalink fusion)
  # All 34 legacy numeric values below are optional; omitted values take IrSeekerSpec.Default(kind, preferred_mode).
  # A gen4_iir asset additionally accepts capability_preset/iir_capabilities and the seven Gen 4 knobs (see Gen 4 IIR below).
  # Values shown are the Gen 1 defaults; Gen 2/3 differences are listed in the table.
  noise_equivalent_irradiance_wm2: 5.0e-8
  uncooled_noise_equivalent_irradiance_wm2: 5.0e-8
  coolant_duration_s: 0.0
  swir_blip_noise_coefficient_wm2: 8.0e-7
  mwir_blip_noise_coefficient_wm2: 8.0e-11
  near_uv_blip_noise_coefficient_wm2: 2.0e-13
  near_uv_noise_equivalent_irradiance_wm2: 5.0e-8
  field_of_view_rad: 0.05         # legacy name of the scan/tracking half-FOV; alias: scan_fov_rad
  ifov_rad: 0.05                  # instantaneous detector IFOV; defaults: Gen 1 0.05, Gen 2 0.007, Gen 3 0.035, Gen 4 2*FOV/64 (0.0009544769346844 at default FOV)
  gimbal_limit_rad: 0.45
  max_slew_rate_radps: 1.0471975511965976
  reticle_gain_radps_per_unit: 1.5
  acquisition_snr_threshold: 2.0
  track_snr_threshold: 1.4        # legacy name; alias: track_drop_snr_threshold
  max_los_rate_radps: 5.0
  reticle_spin_hz: 100.0
  dead_zone_radius: 0.15
  linear_zone_radius: 0.45
  irccm_brightness_jump_eta: 1.5
  irccm_brightness_baseline_tau_s: 0.5
  irccm_centroid_step_rad: 0.008726646259971648
  irccm_coast_min_s: 0.4
  irccm_coast_max_s: 1.2
  irccm_coast_duration_s: 0.8
  irccm_narrow_gate_rad: 0.01308996938995747
  irccm_coast_rate_decay_per_s: 0.25
  irccm_lamp_frequency_tolerance_hz: 2.0
  two_color_ratio_threshold: 1.5
  two_color_noise_floor_wm2: 1.0e-18
  near_uv_negative_threshold_wm2: 1.0e-8
  near_uv_daylight_threshold_wm2: 1.0e-5
  sun_exclusion_half_angle_rad: 0.2617993877991494
  sun_dazzle_threshold_wm2: 1.0e-3
  laser_dazzle_threshold_wm2: 1.0e-3
```

### `kind` and `preferred_mode`

- `kind` is required (`fields.Text("kind")`); `gen1_reticle` -> `IrSeekerKind.Gen1Reticle = 1` (uncooled PbS SWIR spin-scan AM reticle; AIM-9B/R-3S class), `gen2_rosette` -> `IrSeekerKind.Gen2Rosette = 2` (cooled 77 K InSb MWIR con-scan FM/rosette; AIM-9L/M/R-60M class), `gen3_two_color` -> `IrSeekerKind.Gen3TwoColor = 3` (cooled dual-band MWIR/SWIR ratio or MWIR/Near-UV silhouette with night rosette fallback), `gen4_iir` -> `IrSeekerKind.Gen4Iir = 4` (64x64 imaging FPA; see Gen 4 IIR below and `Docs/CONTRACTS.md`). Unknown text throws `InvalidDataException("Unknown ir_seeker.kind '<text>'; expected gen1_reticle, gen2_rosette, gen3_two_color, or gen4_iir.")`. Section 24 accepts kind bytes `1..4`; `OrdnanceSeekerKind.IrGen4Iir = 7` is live for `gen4_iir` assets (no longer an enum-only reservation).
- `preferred_mode` is optional, default `none`. Parser tokens: `none` -> `IrSeekerMode.None` (generation default), `reticle_am` -> `ReticleAm`, `rosette_fm` -> `RosetteFm`, `two_color_ratio` -> `TwoColorRatio`, `two_color_near_uv` -> `TwoColorNearUv`, `rosette_fallback` -> `RosetteFallback`, `imaging_fpa` -> `ImagingFpa` (Gen 4, value 6). Unknown text throws `InvalidDataException("Unknown ir_seeker.preferred_mode '<text>'.")`. `IrSeekerSpec.Validate` then enforces per-kind validity: Gen 1 accepts only `none`/`reticle_am`; Gen 2 only `none`/`rosette_fm`; Gen 3 only `none`/`two_color_ratio`/`two_color_near_uv`; Gen 4 only `none`/`imaging_fpa`, and `Default(Gen4Iir)` selects `ImagingFpa`. The token `rosette_fallback` parses but is not a valid `PreferredMode` for any kind, so it fails validation at bake (`Invalid ir_seeker definition: ...`); `RosetteFallback` is a runtime fallback state only (Gen 3 Near-UV at night). A bare `new IrSeekerSpec()` carries Gen 1 defaults; `IrSeekerSpec.Default(kind, preferredMode)` supplies the per-generation baseline used for omitted YAML knobs.
- `midcourse_datalink`: optional boolean. Omitted or `false` accepted and not persisted (not a spec field). `true` throws `InvalidDataException("ir_seeker.midcourse_datalink is not supported: Gen 1-3 IR seekers are fire-and-forget and accept an external cue only (no LOAL/midcourse datalink fusion).")`. This rejection is independent of the guidance computer; an analog SARH asset with `seeker.midcourse_datalink: true` is separately rejected by `OrdnanceDefinition.ValidateGncCompatibility`.
- Unknown keys under `ir_seeker:` are rejected by `fields.Finish()` ("Unknown field ..."). All numbers must be finite; `ReadIrSeekerSpec` catches `ArgumentException` from `spec.Validate()` and rethrows `InvalidDataException($"Invalid ir_seeker definition: {error.Message}", error)`.
- **Hardening YAML aliases (optional, same values).** `scan_fov_rad` is accepted as an alias of the legacy `field_of_view_rad` (the persisted `FieldOfViewRad`, exposed to C# as `ScanFovRad`); `track_drop_snr_threshold` is accepted as an alias of the legacy `track_snr_threshold` (the canonical `TrackSnrThreshold`, exposed as `TrackDropSnrThreshold`). `ifov_rad` is a new independent knob (`IfovRad`). Authoring both names of an alias pair throws `InvalidDataException("Specify only one of ir_seeker.field_of_view_rad (legacy alias) and ir_seeker.scan_fov_rad.")` or `InvalidDataException("Specify only one of ir_seeker.track_snr_threshold (legacy name) and ir_seeker.track_drop_snr_threshold.")`; unknown keys still fail `Finish()`. When `ifov_rad` is omitted it defaults to the generation's `IfovRad`, with two exceptions: for `gen4_iir` it is always `2*effective_FOV/64` (so `scan_fov_rad: 0.04` with omitted `ifov_rad` yields `IfovRad = 0.00125` and emits section 26), and for Gen 1-3 an authored `field_of_view_rad`/`scan_fov_rad` narrower than that generation default also becomes the effective IFOV (for example `gen3_two_color` with `field_of_view_rad: 0.033` loads with `IfovRad = 0.033`), so a legacy narrow-FOV spec never fails the `IfovRad <= FieldOfViewRad` validation and the effective IFOV never exceeds the scan FOV. A `gen4_iir` spec is valid only when `IfovRad` equals `2*FieldOfViewRad/64` within `1e-9*max(1, expected)`; an explicit mismatched `ifov_rad` is rejected at bake as `InvalidDataException("Invalid ir_seeker definition: ...")`. Existing configs author none of these keys, stay byte-identical and keep `config-set-hash=0x0e611e8b752f5590`.
- Structural bake errors: missing guidance → `InvalidDataException("An ordnance 'ir_seeker' block requires a 'guidance' block.")`; both `seeker:` and `ir_seeker:` → `InvalidDataException("An ordnance cannot declare both 'seeker' (SARH) and 'ir_seeker' blocks.")`; `ir_seeker:` on a non-ordnance role is an unknown field for that role's schema (rejected).

### Knob reference (all optional; units linear SI)

| YAML key | `IrSeekerSpec` property | Gen 1 | Gen 2 | Gen 3 | Validation (`IrSeekerSpec.Validate`) and meaning |
| --- | --- | --- | --- | --- | --- |
| `noise_equivalent_irradiance_wm2` | `NoiseEquivalentIrradianceWm2` | 5.0e-8 | 5.0e-8 | 1.0e-10 | finite `> 0`. Cooled/inherently-uncooled detector read-noise NEI, W/m². The Gen 2 read-noise floor is `5e-8`; with the `0.007` rad instantaneous FOV the sky-background BLIP term dominates total noise at clear-sky night (see `mwir_blip_noise_coefficient_wm2`). |
| `uncooled_noise_equivalent_irradiance_wm2` | `UncooledNoiseEquivalentIrradianceWm2` | 5.0e-8 | 2.0e-5 | 2.0e-5 | finite `> 0`, `>= NEI`. Degraded NEI after cryo-coolant exhaustion; Gen 1 unused (equal to NEI). |
| `coolant_duration_s` | `CoolantDurationS` | 0.0 | 60.0 | 60.0 | finite; `>= 0` for Gen 1, `> 0` for Gen 2/3. Cryo endurance; decremented by `dt` on every kernel `Evaluate` call for Gen 2/3 (the kernel has no separate powered/caged flag or clock gate). Gen 1 is inherently uncooled and keeps zero. |
| `swir_blip_noise_coefficient_wm2` | `SwirBlipNoiseCoefficientWm2` | 8.0e-7 | 8.0e-7 | 8.0e-7 | finite `>= 0`. Band BLIP shot-noise coefficient `c_b` in `N_eff² = NEI_eff² + c_b * E_bgPixel_b`, W/m². |
| `mwir_blip_noise_coefficient_wm2` | `MwirBlipNoiseCoefficientWm2` | 8.0e-11 | 4.2e-9 | 8.0e-11 | finite `>= 0`. MWIR (`MWIR_Cont + MWIR_Plume`) BLIP coefficient `c` in `N_eff² = NEI_eff² + c·E_bgPixel` (W/m²). The Gen 2 value `4.2e-9` is calibrated together with `ifov_rad: 0.007` and the `5e-8` read floor to make the night acquisition range sky-background limited: clear-sky in-band noise `5.295e-7 W/m²` at night and `8.681e-7 W/m²` by day. |
| `near_uv_blip_noise_coefficient_wm2` | `NearUvBlipNoiseCoefficientWm2` | 2.0e-13 | 2.0e-13 | 2.0e-13 | finite `>= 0`. Near-UV BLIP coefficient (Gen 3 Near-UV mode). |
| `near_uv_noise_equivalent_irradiance_wm2` | `NearUvNoiseEquivalentIrradianceWm2` | 5.0e-8 | 5.0e-8 | 5.0e-8 | finite `> 0`. Near-UV channel read-noise NEI, W/m². |
| `field_of_view_rad` | `FieldOfViewRad` | 0.05 | 0.035 | 0.035 | `(0, 0.5]` rad. Legacy YAML/persisted name of the half-angle **scan/tracking FOV**: acquisition dwell gate, Gen 1 reticle radius normalisation, gimbal and centroid tracking-loss bound, narrow-gate clamp and lamp-pull FOV test. Init alias `ScanFovRad` reads and writes the same property; YAML alias `scan_fov_rad` (specifying both throws). |
| `ifov_rad` | `IfovRad` | 0.05 | 0.007 | 0.035 | finite `> 0`, `<= FieldOfViewRad` (`ScanFovRad`). Half-angle radius of the **instantaneous detector FOV** (the single detector pixel/dwell solid angle): the optical path is evaluated with `OpticalPathRequest.IfovRad = spec.IfovRad`, which sets the foreground background-pixel irradiance and therefore the BLIP noise `N_eff`. It does not set the acquisition/tracking gate. Gen 1 and Gen 3 keep `IfovRad = ScanFovRad`, so their exit behavior is unchanged; Gen 2 separates a `0.035` rad scan FOV from a `0.007` rad instantaneous FOV. Optional binary section 26 persists a non-default value. |
| `scan_fov_rad` | `ScanFovRad` (alias of `FieldOfViewRad`) | 0.05 | 0.035 | 0.035 | Alias of `field_of_view_rad`; same value, range and meaning. Both keys together throw `InvalidDataException`. |
| `gimbal_limit_rad` | `GimbalLimitRad` | 0.45 | 0.90 | 1.0471975511965976 | `(0, 1.5]` rad. Mechanical deflection limit measured from body FRD `+X`. The Gen 4 rasterizer enforces this limit on both the pre-frame prediction slew and the accepted measurement recenter (returned gimbal always inside the cone; `GimbalAtLimit` flags a clamp). |
| `max_slew_rate_radps` | `MaxSlewRateRadps` | 1.0471975511965976 | 1.0471975511965976 | 1.3089969389957472 | `(0, 2π]` rad/s. Maximum gimbal slew rate. |
| `reticle_gain_radps_per_unit` | `ReticleGainRadpsPerUnit` | 1.5 | 1.4 | 1.6 | `(0, 100]`. Gimbal precession gain `K_g`: commanded gimbal rate (rad/s) per unit normalised centroid error. |
| `acquisition_snr_threshold` | `AcquisitionSnrThreshold` | 2.0 | 5.5 | 2.0 | finite `> 0`, `>= TrackSnrThreshold`. Minimum aggregate SNR to acquire (`Searching/Lost → Locked`). The Gen 2 default `5.5` applies the calibrated BLIP read/sky noise: at night it gives first-acquisition maxima (first fail in parentheses) of `6.50 km` (6.75) MIL head-on, `7.75 km` (8.00) MIL tail and `22.00 km` (22.25) afterburner tail; by day `5.25 / 6.00 / 18.50 km`. |
| `track_snr_threshold` | `TrackSnrThreshold` | 1.4 | 2.75 | 1.4 | finite `> 0`, `<= AcquisitionSnrThreshold`. Below this the lock is lost. Init alias `TrackDropSnrThreshold`; YAML alias `track_drop_snr_threshold` (both names together throw `InvalidDataException`). |
| `max_los_rate_radps` | `MaxLosRateRadps` | 5.0 | 5.0 | 5.0 | `(0, 50]` rad/s. Magnitude cap applied to the emitted LOS rate. |
| `reticle_spin_hz` | `ReticleSpinHz` | 100.0 | 275.0 | 275.0 | `(0, 10000]` Hz. Gen 1 AM reticle spin `ω_r = 2πf`; Gen 2/3 rosette/con-scan frequency; also the reticle frequency a modulated arc-lamp DIRCM must match. |
| `dead_zone_radius` | `DeadZoneRadius` | 0.15 | 0.0 | 0.0 | `>= 0`, `< LinearZoneRadius`. Normalised reticle radius of the central dead zone (Gen 1; Gen 2/3 zero). |
| `linear_zone_radius` | `LinearZoneRadius` | 0.45 | 1.0 | 1.0 | `> DeadZoneRadius`, `<= 1`. Normalised radius where the dead-zone window reaches unity (Gen 1). |
| `irccm_brightness_jump_eta` | `IrccmBrightnessJumpEta` | 1.5 | 1.2 | 1.5 | finite `> 0`. Brightness-trigger EMA gate: `sumTrack > eta * TrackIrradianceWm2` (the baseline is an EMA, not the previous raw sample). The trigger also requires the EMA-excess-normalized raw-step guard `IrccmBrightnessMinStepRatio` (below), so smooth closure growth with a lagging EMA alone cannot trigger. The Gen 2 default is `1.2` (fires on the earliest >20% energy rise, so the coast starts from clean pre-ignition rate memory against the calibrated lower-MWIR military target); Gen 1/Gen 3 keep `1.5`. |
| `irccm_brightness_baseline_tau_s` | `IrccmBrightnessBaselineTauS` | 0.5 | 0.10 | 0.5 | finite in `(0, 10]` s. Time constant of the tracked reference-energy baseline EMA: on each non-trigger locked tick `E_baseline ← E_baseline + (sumTrack − E_baseline) * (1 − exp(−dt/tau))`; reset to `sumTrack` on acquisition/reacquisition. Gen 2 uses `0.10 s`; a `0.5 s` baseline lags the smooth `1/R²` closure growth of a live afterburning target and falsely crosses `eta = 1.2` with no flare. A shorter tau alone cannot fix high-acceleration closure, so the same branch also enforces the excess-fraction guard below. Gen 1/Gen 3 keep `0.5 s`. |
| *(none — C# property only; no YAML key, not persisted)* | `IrccmBrightnessMinStepRatio` | 0.15 | 0.15 | 0.15 | finite dimensionless in `[0, 1]`; `0` disables the guard. EMA-excess-normalized abruptness guard for the brightness trigger, encoded in the same IRCCM branch (evaluated only for Gen 2 and Gen 3 `RosetteFallback`; Gen 1 never triggers IRCCM). With `baselineE = TrackIrradianceWm2` (EMA) and `previousRaw = TrackInstantIrradianceWm2` (raw previous-tick `sumTrack`), the trigger requires **both** `sumTrack > eta * baselineE` and `(sumTrack − previousRaw) * baselineE > ratio * (sumTrack − baselineE) * previousRaw`, i.e. the raw one-tick fractional excess `(sumTrack − previousRaw)/previousRaw` must be at least `ratio` times the EMA-lag fractional excess `(sumTrack − baselineE)/baselineE`; a non-positive stored previous raw value passes the guard. It is not stored in section 24 or 26, so every baked/loaded asset uses `0.15`. |
| `irccm_centroid_step_rad` | `IrccmCentroidStepRad` | 0.008726646259971648 | same | same | `(0, 0.5]` rad. Centroid-jump trigger `theta_step` (default 0.5°): while locked, the angle between the measured centroid LOS and the constant-rate prediction from prior `LosDirWorld`/`LosRateWorldRadps` over one `dt` exceeds this value (only evaluated once `LockTimeS >= 2*dt`). |
| `irccm_coast_min_s` | `IrccmCoastMinS` | 0.4 | 0.4 | 0.4 | `> 0`, `<= IrccmCoastMaxS`. Lower bound of gimbal rate-memory coast duration. |
| `irccm_coast_max_s` | `IrccmCoastMaxS` | 1.2 | 1.2 | 1.2 | `>= IrccmCoastMinS`, `<= 60` s. Upper bound of coast duration. |
| `irccm_coast_duration_s` | `IrccmCoastDurationS` | 0.8 | 0.8 | 0.8 | `(0, 60]` s. Nominal coast duration; effective duration is clamped to `[IrccmCoastMinS, IrccmCoastMaxS]`. |
| `irccm_narrow_gate_rad` | `IrccmNarrowGateRad` | 0.01308996938995747 | same | same | `(0, 0.5]` rad. Narrowed rosette dwell-gate radius used while coasting and during the post-coast settling hold (default 0.75°), clamped to the scan/tracking FOV `ScanFovRad` (`min(IrccmNarrowGateRad, ScanFovRad)`) by the kernel — not to the instantaneous IFOV. |
| `irccm_coast_rate_decay_per_s` | `IrccmCoastRateDecayPerS` | 0.25 | 0.25 | 0.25 | `[0, 100]` 1/s. Exponential decay rate of the held LOS-rate output during coast (the gimbal itself keeps the memorised rate). |
| `irccm_lamp_frequency_tolerance_hz` | `IrccmLampFrequencyToleranceHz` | 2.0 | 2.0 | 2.0 | finite `>= 0` Hz. Tolerance `|f_beam - ReticleSpinHz|` for a modulated arc-lamp to couple into the reticle. |
| `two_color_ratio_threshold` | `TwoColorRatioThreshold` | 1.5 | 1.5 | 1.5 | finite `> 0`. Gen 3 ratio gate: a dwell with `R_m = E_MWIR / max(E_SWIR, eps) < threshold` is rejected as a hot-blackbody decoy (design band 1.3–1.6). |
| `two_color_noise_floor_wm2` | `TwoColorNoiseFloorWm2` | 1.0e-18 | 1.0e-18 | 1.0e-18 | finite `> 0`. Ratio denominator noise floor `eps_noise`, W/m² (matches `OpticalPathIntegrator.TwoColorNoiseFloorWm2`). |
| `near_uv_negative_threshold_wm2` | `NearUvNegativeThresholdWm2` | 1.0e-8 | 1.0e-8 | 1.0e-8 | finite `>= 0`. Gen 3 Near-UV silhouette gate: a dwell is admissible only when its signed Near-UV contrast is below minus this value, W/m² (aircraft silhouette negative, MTV flare positive). |
| `near_uv_daylight_threshold_wm2` | `NearUvDaylightThresholdWm2` | 1.0e-5 | 1.0e-5 | 1.0e-5 | finite `>= 0`. Boresight near-UV background pixel irradiance above which the Near-UV variant uses daytime silhouette mode instead of night rosette fallback, W/m². |
| `sun_exclusion_half_angle_rad` | `SunExclusionHalfAngleRad` | 0.2617993877991494 | same | same | `[0, π]` rad. Half-angle of the solar exclusion/dazzle cone around the seeker boresight (default 15°). |
| `sun_dazzle_threshold_wm2` | `SunDazzleThresholdWm2` | 1.0e-3 | 1.0e-3 | 1.0e-3 | finite `> 0`. With the sun direction inside `SunExclusionHalfAngleRad` of the gate boresight, lock breaks/refuses acquisition when the environment's in-band solar irradiance (bands per generation/mode, each attenuated along the sensor-to-sun path through clear air, clouds and terrain; a cloud deck at the raymarcher's dense-deck early-exit depth of 6.9 or deeper is treated as opaque) reaches this value or a primitive inside the solar cone carries at least this positive in-band contrast along a path that is unoccluded and not at dense-deck opacity, W/m². |
| `laser_dazzle_threshold_wm2` | `LaserDazzleThresholdWm2` | 1.0e-3 | 1.0e-3 | 1.0e-3 | finite `> 0`. In-band `DircmKind.Laser` on-dome irradiance at which the detector is treated as saturated/dazzled and lock breaks; arc-lamp beams never satisfy this gate, W/m². The irradiance is the causal receiver-link value computed at this seeker's actual position, dome attitude and optical path by `DircmKernel.EvaluateReceiverLink` (never the beam's pre-baked cued-victim `OnDomeIrradianceWm2`). |

Notes: the "design bands" (1.3–1.6 for the ratio, sub-degree narrowed gate with landed default 0.75°, 70–125 Hz reticle, etc.) are the physical values expected for realistic assets; the landed `Validate()` enforces only the domain bounds in the table (it does not clamp `eta` or the ratio threshold). The landed defaults were tuned so the physical MTV ignition ramp triggers the brightness-jump EMA (`eta = 1.5`, `tau = 0.5 s`, `MinStepRatio = 0.15` Gen 1/Gen 3; `eta = 1.2`, `tau = 0.10 s`, `MinStepRatio = 0.15` Gen 2) and a separated flare is excluded by the 0.75° narrowed gate during coast and the post-coast settling hold. The Gen 2 brightness trigger was calibrated as follows. With the hardened lower-MWIR military target, `eta = 1.5` / `tau = 0.5 s` captured the flare too often; lowering `eta` to `1.2` with a `0.5 s` baseline falsely tripped on live afterburner closure ramps; shortening tau alone never fixed the closure problem. Fixed absolute/multiplicative raw-step floors were also rejected as fragile: a loose `1.08×` floor left afterburner sweeps captured `21/100` (failed), while a tighter `1.05×` floor brought afterburner capture to `14/100` but still produced closure false trips. The shipped guard is instead EMA-excess-normalized (`IrccmBrightnessMinStepRatio = 0.15`): for a smooth exponential closure ramp the raw excess is only about `dt/tau ≈ 0.083` of the EMA-lag excess (below `0.15`), whereas a physical MTV ignition raises the energy abruptly and its raw-step excess is at least about `40%` of the EMA-lag excess. **Final frozen-production evidence:** on the accelerating-closure replica starting at `R0 = 1000/1500/2000/2500/3000/4000 m`, every run had `firstBrightTick = -1`, zero coasts and ended `Locked`; the EMA ratio still peaked at `1.491–2.027` near `R ≈ 250 m`, but the raw-excess fraction stayed at or below about `0.10 < 0.15`. A constant-speed ramp from `2000 m` closing at `600 m/s` produced zero coasts. The final 100-run MIL sweep (`eta = 1.2`, `tau = 0.10 s`, `MinStepRatio = 0.15`, headings `150–179°`) captured on `2/100` releases, survived `98`, lost `0`, coasted on `100` (brightness branch `100`, centroid branch `29`), ended `Locked` on `90`; the IRCCM-off counterfactual captured `100/100`. At those MIL headings an afterburning target is viewed `30°+` off-axis with `1600–9300 W/sr` MWIR, so the `246 W/sr` MTV flare is negligible (IRCCM-on `10/100` captured, survived `90`, coasted `21`, brightness `13`, centroid `15`, final `Locked` `89`; IRCCM-off `12/100`, not a meaningful counterfactual). The meaningful afterburner counterfactual is the near-head-on range: with the same 100-run sweep restricted to headings `178–180°` (target MWIR `~406–672 W/sr`), IRCCM-on captured `4/100` (survived `96`, lost `0`, coasted `100`, brightness `100`, centroid `74`, final `Locked` `65`) versus `98/100` captured with IRCCM off. With `dt = 0.01 s`, MTV ignition at MIL headings `150/160/165/170°` fired on tick 1 with raw step ratios `2.02/1.38/1.25/1.20`, while MIL `179°` and AB `179°` fired on tick 2. Acquisition ranges, Gen 1 capture and Gen 3 outcomes are unchanged by the guard. Final gate logs and the independent review are recorded in the Phase 4B hardening handoff. The `ir_seeker` spec carries no target identity, `IsFlare`, faction or hit-probability knob.

### Gen 4 IIR (`ir_seeker.kind: gen4_iir`)

Phase 4C adds the composable Gen 4 imaging seeker. Schema/behaviour summary (full semantics and pipeline in `Docs/CONTRACTS.md`, `## Phase 4C Gen 4 IIR rasterizer, live ImuIns coast and optical t_go`): `IrSeekerKind.Gen4Iir = 4`, `IrSeekerMode.ImagingFpa = 6`; `gen4_iir` selects `ImagingFpa` by default and accepts only `preferred_mode: none|imaging_fpa`. `midcourse_datalink: true` is rejected for every IR seeker including Gen 4. `OrdnanceSeekerKind.IrGen4Iir = 7` is now produced by `OrdnanceDefinition.SeekerKind` for these packs.

```yaml
ir_seeker:
  kind: gen4_iir
  preferred_mode: imaging_fpa        # optional; default is ImagingFpa for gen4_iir
  capability_preset: modern_wvr_iir  # optional named preset; mutually exclusive with iir_capabilities
  # iir_capabilities: [local_background_filter, agc_integration_control, silhouette_ncc,
  #                    multi_blob_persistence, optical_expansion_tgo, ins_terminal_coast,
  #                    dual_band_spectral_gate]   # explicit flags; or [none]
  # seven Gen 4 numeric knobs (omitted -> Gen 4 defaults below)
  fpa_update_hz: 30.0
  saturation_irradiance_wm2: 1.0e-3
  ncc_break_threshold: 0.65
  ncc_adapt_alpha: 0.20
  veiling_glare_radius_px: 8.0
  veiling_glare_exponent: 0.75
  agc_headroom_ratio: 0.80
  # the legacy 34 numeric knobs remain accepted; Gen 4 defaults include:
  noise_equivalent_irradiance_wm2: 2.4e-8
  mwir_blip_noise_coefficient_wm2: 1.0e-9
  swir_blip_noise_coefficient_wm2: 1.0e-8
  field_of_view_rad: 0.0305432619099008   # 3.5 deg full FOV, half-angle
  # ifov_rad omitted -> 2*effective_field_of_view_rad/64 = 0.0009544769346844
  acquisition_snr_threshold: 6.0
  track_snr_threshold: 3.0
  gimbal_limit_rad: 1.5
  max_slew_rate_radps: 1.7453292519943295
  max_los_rate_radps: 8.0
```

**Capability selector.** `capability_preset` aliases: `early_contrast_agm65d`/`early_contrast` = `LocalBackgroundFilter|AgcIntegrationControl` (2); `modern_wvr_iir`/`modern_wvr` = flags `LocalBackgroundFilter|AgcIntegrationControl|SilhouetteNcc|OpticalExpansionTgo|InsTerminalCoast` (55, the Gen 4 default); `advanced_multi_blob_dual_band`/`advanced_multi_blob` = all seven bits (127). `iir_capabilities` tokens map as `local_background_filter=1`, `agc_integration_control=2`, `silhouette_ncc=4`, `multi_blob_persistence=8`, `optical_expansion_tgo=16`, `ins_terminal_coast=32`, `dual_band_spectral_gate=64`, `none=0`. Unknown preset/token throws `InvalidDataException`; specifying both `capability_preset` and `iir_capabilities` throws `InvalidDataException("Specify only one of ir_seeker.capability_preset and ir_seeker.iir_capabilities.")`; combining `none` with an enabled token throws "cannot combine 'none' with enabled capability flags". Gen 1-3 specs with any non-neutral IIR field (flags != None or any of the seven numeric knobs != 0) are rejected by `Validate()`; legacy Gen 1-3 defaults keep `IirCapabilityFlags=None` and zero on all seven fields, so their section-24-only packs stay byte-identical.

| Gen 4 YAML key | `IrSeekerSpec` property | Default | Validation and meaning |
| --- | --- | --- | --- |
| `capability_preset` / `iir_capabilities` | `IirCapabilityFlags` | `ModernWvrIir` (55) | Defined bits `0..6` only (`DefinedMask=127`); see selector above. |
| `fpa_update_hz` | `FpaUpdateHz` | `30.0` | finite in `[30,60]` Hz; for `dt > 0`, world frame cadence `period=max(1, round(1/(FpaUpdateHz*dt)))`, skipped ticks propagate prior LOS/gimbal/closure without rasterizing, and the next rendered frame's LOS-rate innovation divides by the actual elapsed `frameDt` (`period*dt`), not one tick; a zero-length tick (`dt == 0`) renders every call (`period = 1`) and advances no elapsed time. |
| `saturation_irradiance_wm2` | `SaturationIrradianceWm2` | `1.0e-3` | finite `>0`; FPA well capacity `E_sat`; clamp `[0,E_sat]`, saturation fraction counted at/above `E_sat`; `SaturationBreak` at fraction `>0.60`. |
| `ncc_break_threshold` | `NccBreakThreshold` | `0.65` | finite in `(0,1]`; resolved-regime 9x9 silhouette NCC below this triggers coast (if authorized) or break-lock. |
| `ncc_adapt_alpha` | `NccAdaptAlpha` | `0.20` | finite in `(0,1]`; clean-frame template EMA weight (`NCC>0.80`, saturation `<0.10`, brightness jump within 1.5x). |
| `veiling_glare_radius_px` | `VeilingGlareRadiusPx` | `8.0` | finite in `(0,64]` px; radial halo scale `r0` in `peak*(1+r^2/r0^2)^(-alpha)`. |
| `veiling_glare_exponent` | `VeilingGlareExponent` | `0.75` | finite in `(0,4]`; radial halo exponent `alpha`. |
| `agc_headroom_ratio` | `AgcHeadroomRatio` | `0.80` | finite in `(0,1]`; AGC gain `clamp(E_sat*headroom/peak, 0.02, 1.0)` when `AgcIntegrationControl` is set and pre-noise peak `>E_sat`. The gain scales the pixel signal in the output domain; read noise is then injected with fixed magnitude `NEI` (`sigma = sqrt(NEI^2 + c_blip*gain*signal)`, read noise **not** divided by `gain`), so a read-noise-limited dim target's SNR falls by `gain`, not `gain^2`, while the BLIP term uses the post-gain signal. |

**Gen 4 defaults and IFOV.** `Default(Gen4Iir)` uses `NoiseEquivalentIrradianceWm2=2.4e-8` (hardening recalibration; was `2.2e-8`), `MwirBlipNoiseCoefficientWm2=1.0e-9`, `SwirBlipNoiseCoefficientWm2=1.0e-8`, `AcquisitionSnrThreshold=6.0`, `TrackSnrThreshold=3.0`, `FieldOfViewRad=0.0305432619099008` (3.5 deg full FOV), `GimbalLimitRad=1.5`, `MaxSlewRateRadps=1.7453292519943295`, `MaxLosRateRadps=8.0`; the 33 legacy persisted knobs are still written in section 24 using these values. For `gen4_iir`, an omitted `ifov_rad` resolves to `2*effective_FOV/64` (square 64x64 pixels; `0.0009544769346844` at default FOV) and an authored FOV without `ifov_rad` recomputes that pixel IFOV; an explicit mismatched `ifov_rad` is rejected at bake by `ReadIrSeekerSpec` (`InvalidDataException("Invalid ir_seeker definition: ...")`) and at load by the combined post-overlay validation. A non-default Gen 4 FOV emits section 26 carrying `2*FOV/64` (for example `scan_fov_rad: 0.04` with omitted `ifov_rad` → section 24 `FieldOfViewRad = 0.04`, section 26 `IfovRad = 0.00125`, section 27 for the Gen 4 knobs). `IrSeekerPersistence.Read` returns the Gen 4 section-24 baseline provisionally without `Validate()`; section 26 supplies the IFOV, section 27 overlays the Gen 4 knobs, and `SimDef.Load` calls `WithIrSeeker(staged)` once at the end of the ordnance branch so the combined spec validates and bake→load→bake is byte-identical. A section-24-only `gen4_iir` pack with a non-default FOV fails that final validation; only the default FOV is valid without section 26. The post-hardening calibration (`NEI=2.4e-8`, `MwirBlip=1.0e-9`, 12-MAD threshold, 40 km coarse background probe) gives 30-frame `DefaultAircraft` (Mach 0.90, throttle 1.0) ceilings across `noiseSeed=0..4` of `8225-8450 m` for the dry/military tail and `24250-24750 m` for the afterburner-on tail, inside the 8-15 km / 15-25 km bands; early lock at the in-band probes 8.0 km MIL and 20.0 km AB occurs within 5 and 2 frames respectively for every seed (all <=6).

**Binary section 27 - Gen 4 IIR capability section.** Optional role-local **ordnance** section appended after sections 24/25/26 in strictly increasing id order, with header `id=27` (`u16`), `flags=0`, `version=1`, reserved `0`, `length=60` (`IirSeekerPersistence.PayloadBytes = 4 + 7*8`). Payload little-endian:

| Offset | Type | Field |
| --- | --- | --- |
| 0 | `u16` | `IirCapabilityFlags` bitmask (defined bits `0..6`; `0..127`) |
| 2 | `u16` | reserved, must be zero |
| 4 | `f64` | `FpaUpdateHz` |
| 12 | `f64` | `SaturationIrradianceWm2` |
| 20 | `f64` | `NccBreakThreshold` |
| 28 | `f64` | `NccAdaptAlpha` |
| 36 | `f64` | `VeilingGlareRadiusPx` |
| 44 | `f64` | `VeilingGlareExponent` |
| 52 | `f64` | `AgcHeadroomRatio` |

- **Emission.** `ConfigBaker` writes section 27 whenever `spec.Kind == IrSeekerKind.Gen4Iir || spec.HasNonDefaultIirFields`: for `Gen4Iir` always (Gen 4 defaults are non-neutral). Gen 1-3 kinds are validated first and any complete or partial non-neutral Gen 4 override (flags or numeric knobs, alone or via section 27 overlay) is rejected, so legacy assets emit no section 27. Every authored Gen 4 knob/preset is persisted explicitly; load overlays section 27 onto the staged section-24 baseline (with any section-26 IFOV already applied) and re-runs `Validate()`. Legacy Gen 1-3 packs authoring none of the Gen 4 fields emit no section 27 and remain byte-identical; all reference `configs/` assets are untouched and keep `config-set-hash=0x0e611e8b752f5590`.
- **Rejections (`SimDef.Load`/`IirSeekerPersistence.Read`).** Section 27 on a non-ordnance role -> `InvalidDataException("IIR seeker section is only valid for ordnance packs.")`; wrong flags/version/length !=60 -> `InvalidDataException("Incompatible IIR seeker section.")`; section 27 on an ordnance without an IR seeker definition -> `InvalidDataException("IIR seeker section requires an IR seeker definition.")`; nonzero reserved or flag bits outside `DefinedMask` -> `InvalidDataException("Invalid IIR seeker capability flags or reserved bytes.")`; non-finite/out-of-range knobs -> `InvalidDataException("Invalid IIR seeker section values.", inner)`; truncated payload (length != 60) -> `InvalidDataException("Incompatible IIR seeker section length.")` from `IirSeekerPersistence.Read`, or `InvalidDataException("Incompatible IIR seeker section.")` when the pack header length/version disagrees. Older readers skip section 27 because `flags=0`. YAML bake validates the same values and reports `InvalidDataException("Invalid ir_seeker definition: ...")`.
### Binary section 24 — IR seeker definition (landed)

Optional role-local ordnance section emitted by `ConfigBaker` only when `ir_seeker:` is authored, after section 23 and before section 25. Header `id=24` (`u16`), `flags=0`, `version=1`, reserved `0`, `length=268` (`IrSeekerPersistence.PayloadBytes = 4 + 33*8`; `ConfigBaker` writes `IrSeekerPersistence.PayloadBytes` and `IrSeekerPersistence.Write`, so the payload and header length are 268 bytes / 33 doubles). Payload little-endian:

| Offset | Type | Field |
| --- | --- | --- |
| 0 | `u8` | `kind`: `1=Gen1Reticle`, `2=Gen2Rosette`, `3=Gen3TwoColor`, `4=Gen4Iir` |
| 1 | `u8` | `preferred_mode`: `0=None`, `1=ReticleAm`, `2=RosetteFm`, `3=TwoColorRatio`, `4=TwoColorNearUv`, `5=RosetteFallback`, `6=ImagingFpa` (validated per kind) |
| 2 | `u16` | reserved, must be zero |
| 4 + 8*i | `f64` | knob `i` in the order of `IrSeekerPersistence.Write` (below) |

The 33 `f64` order: `noise_equivalent_irradiance_wm2`, `uncooled_noise_equivalent_irradiance_wm2`, `coolant_duration_s`, `swir_blip_noise_coefficient_wm2`, `mwir_blip_noise_coefficient_wm2`, `near_uv_blip_noise_coefficient_wm2`, `near_uv_noise_equivalent_irradiance_wm2`, `field_of_view_rad`, `gimbal_limit_rad`, `max_slew_rate_radps`, `reticle_gain_radps_per_unit`, `acquisition_snr_threshold`, `track_snr_threshold`, `max_los_rate_radps`, `reticle_spin_hz`, `dead_zone_radius`, `linear_zone_radius`, `irccm_brightness_jump_eta`, `irccm_brightness_baseline_tau_s`, `irccm_centroid_step_rad`, `irccm_coast_min_s`, `irccm_coast_max_s`, `irccm_coast_duration_s`, `irccm_narrow_gate_rad`, `irccm_coast_rate_decay_per_s`, `irccm_lamp_frequency_tolerance_hz`, `two_color_ratio_threshold`, `two_color_noise_floor_wm2`, `near_uv_negative_threshold_wm2`, `near_uv_daylight_threshold_wm2`, `sun_exclusion_half_angle_rad`, `sun_dazzle_threshold_wm2`, `laser_dazzle_threshold_wm2`. Every authored knob is persisted explicitly (overrides are not stored as deltas); on read, `IrSeekerPersistence.Read` starts from `IrSeekerSpec.Default(kind, preferredMode)`, overwrites all 33 doubles from the payload, applies the legacy IFOV fallback, and calls `Validate()` for Gen 1-3 kinds. For `Kind == Gen4Iir` it returns the section-24 baseline provisionally without `Validate()`, because the matching pixel IFOV is carried by section 26 and the Gen 4 knobs by section 27; the combined spec is validated once at the end of `SimDef.Load`'s ordnance branch (or earlier by `IirSeekerPersistence.Read` when section 27 is present). **Section 24 is unchanged by the Phase 4B and Phase 4C hardening passes:** it still carries the original 33 doubles at 268 bytes; `IfovRad` and the C#-only `IrccmBrightnessMinStepRatio` are deliberately not stored there, so every existing section-24 pack loads byte-identically and every baked/loaded asset uses `MinStepRatio = 0.15`.

Load rules (`SimDef.Load` / `IrSeekerPersistence.Read` / `OrdnanceDefinition.WithIrSeeker`): section 24 on a non-ordnance role → `InvalidDataException("IR seeker section is only valid for ordnance packs.")`; wrong flags/version or empty payload → `InvalidDataException("Incompatible IR seeker section.")`; payload length ≠ 268 → `InvalidDataException("Incompatible IR seeker section length.")` (verified in `IrSeekerPersistence.Read`); kind byte outside 1..4 or nonzero reserved bytes → `InvalidDataException("Invalid IR seeker kind or reserved bytes.")`; invalid mode or out-of-domain knob on a Gen 1-3 pack → `InvalidDataException("Invalid IR seeker section values.", inner)`; any `ArgumentException` from the persistence read → `InvalidDataException("Invalid IR seeker section.", inner)`. On a Gen 4 pack the section-24 baseline is provisional and invalid values are rejected by the combined validation: with section 27 present the overlay read throws `InvalidDataException("Invalid IIR seeker section values.", inner)`, otherwise the final `WithIrSeeker` call throws `ArgumentOutOfRangeException` which `SimDef.Load` wraps as `InvalidDataException("An asset definition has invalid values.", inner)`. Section 24 is staged by `SimDef.Load` and attached only at the end of the ordnance branch; on an unguided ordnance or alongside section 7 it fails through `WithIrSeeker` with `ArgumentException` ("An infrared seeker requires guidance." / "An ordnance cannot carry both a SARH and an IR seeker."), surfaced by `SimDef.Load` as `InvalidDataException("An asset definition has invalid values.", inner)`. An analog computer with any sensor mount fails `ValidateGncCompatibility` after attachment. Older readers skip section 24 because `flags=0`. Bake→load→bake is byte-identical, including `gen4_iir` assets with a non-default FOV (derived pixel IFOV in section 26); assets without `ir_seeker:` emit no section 24 and remain byte-identical.

**Legacy section-24-only detection.** `IrSeekerPersistence.Read` starts from `IrSeekerSpec.Default(kind, preferredMode)`, which carries per-generation `IfovRad` (`0.05` Gen 1, `0.007` Gen 2, `0.035` Gen 3, `2*FOV/64` Gen 4). For Gen 1-3, a pack that has only section 24 loads with that generation default IFOV unless its persisted legacy `field_of_view_rad` is narrower than the kind's default IFOV; in that case the loaded `IfovRad` falls back to the persisted scan value before `Validate()` (for example a legacy Gen 3 pack with `field_of_view_rad = 0.033` loads with `IfovRad = 0.033`, while a legacy Gen 2 pack with `0.033` keeps `IfovRad = 0.007`). For `Gen4Iir`, the fallback applies only to the provisional baseline and the final validation requires `IfovRad == 2*FieldOfViewRad/64`, so a section-24-only Gen 4 pack is valid only at the default FOV (`0.0305432619099008` rad); any other FOV needs section 26. `ConfigBaker` applies the same Gen 1-3 normalization when only `field_of_view_rad`/`scan_fov_rad` is authored, and the Gen 4 `2*FOV/64` rule for every `gen4_iir` asset. `IrSeekerKernel.ValidateState` and the centroid tracking-loss checks use `ScanFovRad`/`FieldOfViewRad`; `OpticalPathRequest.IfovRad` for target dwells and `EvaluateNearUvBackground` use `spec.IfovRad`.

### Binary section 26 — IR seeker detector IFOV override (optional hardening)

Optional role-local **ordnance** section emitted by `ConfigBaker` only when an `ir_seeker:` is authored and its effective `IfovRad` differs from the effective value that loading section 24 alone reconstructs, `min(IrSeekerSpec.Default(kind, preferredMode).IfovRad, FieldOfViewRad)`. It is appended after sections 24/25 so section IDs remain strictly increasing (the reader rejects `id <= previous`). Header `id=26` (`u16`), `flags=0`, `version=1`, reserved `0`, `length=8` (`IrSeekerDetectorPersistence.PayloadBytes`); payload is one little-endian `f64` `ifov_rad` in `(0, 0.5]`. Payload and header `length` are 8 bytes. For `Gen4Iir`, section 26 is required for any non-default effective FOV: the section-24 baseline carries only `FieldOfViewRad`, and the derived `2*FieldOfViewRad/64` always differs from the section-24 reconstruction `min(default IFOV, FieldOfViewRad)`.

- **Emission.** An unmodified reference config (Gen 1-3, or a Gen 4 asset at the default FOV with no explicit `ifov_rad`) has an effective IFOV equal to the section-24 reconstruction `min(kind default IFOV, FieldOfViewRad)`, so no section 26 is emitted and its pack stays byte-identical (all `configs/` assets are untouched; `config-set-hash=0x0e611e8b752f5590`). Section 26 is emitted whenever the effective `IfovRad` differs from that reconstruction: for Gen 1-3 that is a non-redundant explicit `ifov_rad` override (for example Gen 3 `scan_fov_rad: 0.04` with `ifov_rad: 0.012`), while an explicit `ifov_rad` equal to the reconstruction (e.g. `0.033` with scan `0.033`, or Gen 2 `0.007` with the default scan) is redundant and omitted because section 24 alone loads the same effective IFOV; for `Gen4Iir` the effective IFOV is always the derived pixel value `2*FieldOfViewRad/64`, which differs from the reconstruction for every non-default FOV, so any `gen4_iir` asset with a non-default effective FOV emits section 26 even when `ifov_rad` is omitted (for example `scan_fov_rad: 0.04` with omitted `ifov_rad` writes section 26 `0.00125`). An asset authoring only the legacy `field_of_view_rad` or `scan_fov_rad` key, including a narrow Gen 3 `field_of_view_rad: 0.033`, emits **no** section 26 and stays byte-identical to the legacy section-24 format; `IrSeekerPersistence.Read` reconstructs its Gen 1-3 IFOV as `0.033` from the persisted scan gate. Legacy narrow-FOV assets that predate the split therefore keep their exact old bytes while loading the same effective scan gate and detector IFOV.
- **Load order.** `SimDef.Load` parses section 26 only on `role: ordnance`; `IrSeekerPersistence.Read` produces the section-24 spec (provisional for Gen 4), the loader stages it without attaching it to the ordnance, applies section 26 as `stagedIrSeeker = stagedIrSeeker with { IfovRad = ifovRad }`, overlays section 27 onto that staged spec when present, and then calls `WithIrSeeker(stagedIrSeeker)` once at the end of the ordnance branch. `WithIrSeeker` runs the combined `spec.Validate()` (so `IfovRad <= ScanFovRad`, the Gen 4 `IfovRad == 2*FieldOfViewRad/64` relation, all knob bounds and `ValidateGncCompatibility` must hold). A Gen 4 custom-FOV pack therefore loads: section 24 carries `0.04`, section 26 supplies `0.00125`, and the combined validation passes. A pack with section 26 but no IR seeker definition fails as `InvalidDataException("IR seeker detector section requires an IR seeker definition.")`.
- **Rejections.** Section 26 on a non-ordnance role → `InvalidDataException("IR seeker detector section is only valid for ordnance packs.")`; wrong flags/version or payload length ≠ 8 → `InvalidDataException("Incompatible IR seeker detector section.")`; payload non-finite or outside `(0, 0.5]` → `InvalidDataException("Invalid IR seeker instantaneous IFOV.")`; an override that is in range but fails the combined validation (above the persisted scan FOV, or for Gen 4 any value other than `2*FieldOfViewRad/64` within tolerance) fails at load: if section 27 is present, `IirSeekerPersistence.Read` validates the overlay first and throws `InvalidDataException("Invalid IIR seeker section values.", inner)`; otherwise the final `WithIrSeeker` throws `ArgumentOutOfRangeException`, surfaced by `SimDef.Load` as `InvalidDataException("An asset definition has invalid values.", inner)`. At bake an invalid IFOV is rejected earlier as `InvalidDataException("Invalid ir_seeker definition: ...")`. Older readers skip section 26 because `flags=0`.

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

## Optional `thermal_source:` on airframe and ordnance (section 25)

Landed in `SimCli/ConfigBaker.ReadOptionalThermalSource` (called from `WriteAirframe`/`WriteOrdnance`), emission inline in `ConfigBaker` via `ThermalSourcePersistence.Write` (~line 1054), and `SimCore/EoIrPersistence.cs` (`ThermalSourcePersistence`). Authored as an optional mapping at the root of a `role: airframe` or `role: ordnance` asset. Bakes to optional role-local **section 25** (`flags=0`, `version=1`, payload `330` bytes: `u8 kind`, `u8 afterburner_on`, then 41 little-endian `f64`), emitted on both roles after sections 23/24 (after every other optional section, so IDs stay strictly increasing). Omitted for assets without `thermal_source:`; existing packs stay byte-identical. Airframes/ordnance without a template emit no IR radiator from this path.

```yaml
thermal_source:
  profile: default_aircraft    # optional; default default_aircraft on role: airframe, default_rocket_motor on role: ordnance
                               # options: default_aircraft | recessed_lo_aircraft | default_rocket_motor
  kind: aircraft               # optional: aircraft | rocket_motor; selects/overrides the template kind
  afterburner_on: false        # optional template flag (radiant projection uses this template flag, not a live afterburner state)
  # all 41 static template keys below are optional overrides on the selected preset.
  # The values shown are the default_aircraft preset (ThermalSignatureModel.DefaultAircraft);
  # the rocket-only keys at the bottom are 0/unused on aircraft and only set on rocket_motor templates.
  length_m: 15.0
  fuselage_radius_m: 1.5
  nozzle_exit_area_m2: 0.55
  nozzle_emissivity: 0.90
  nozzle_idle_temperature_k: 450.0
  nozzle_mil_temperature_k: 600.0
  nozzle_afterburner_temperature_k: 840.0
  nozzle_cavity_half_angle_rad: 1.53588974175501
  nozzle_cavity_exponent: 1.0
  nozzle_ventral_mask_start: 0.20
  nozzle_ventral_mask_end: 0.55
  nozzle_ventral_mask_strength: 0.0
  plume_mwir_plume_mil_wsr: 28.6
  plume_mwir_plume_afterburner_wsr: 6371.0
  plume_swir_mil_wsr: 2777.0
  plume_swir_afterburner_wsr: 743.0
  plume_mwir_cont_mil_wsr: 5.7
  plume_mwir_cont_afterburner_wsr: 2857.0
  plume_pressure_exponent: 0.32
  plume_aspect_base: 0.35
  plume_length_m: 6.0
  plume_radius_m: 1.0
  plume_occlusion_strength: 0.999
  skin_planform_area_m2: 12.0
  skin_frontal_area_m2: 3.0
  skin_emissivity: 0.85
  skin_recovery_factor: 0.88
  intake_compressor_area_m2: 0.35
  intake_compressor_temperature_k: 630.0
  intake_emissivity: 0.60
  intake_half_angle_rad: 0.4363323129985824
  intake_exponent: 1.0
  rocket_motor_thrust_n: 0.0
  rocket_motor_reference_thrust_n: 10000.0
  rocket_uvc_peak_wsr: 25.0
  rocket_swir_peak_wsr: 3000.0
  rocket_mwir_plume_peak_wsr: 5000.0
  rocket_mwir_cont_peak_wsr: 1200.0
  rocket_lwir_peak_wsr: 500.0
  rocket_plume_length_m: 6.0
  rocket_plume_radius_m: 1.5
```

- **Presets and defaults.** `profile` is optional; unknown text throws `InvalidDataException("Unknown thermal_source.profile '<text>'; expected default_aircraft, recessed_lo_aircraft, or default_rocket_motor.")`. It defaults to `default_aircraft` on `role: airframe` and `default_rocket_motor` on `role: ordnance`, so `thermal_source: {}` is valid and equivalent to the role's default preset. Every key is optional; unknown keys fail `src.Finish()`. The YAML values above are exactly `ThermalSignatureModel.DefaultAircraft`; the three presets in `SimCore/ThermalSignatureModel.cs` are:
  - **`default_aircraft`** = `DefaultAircraft`: aircraft kind, `afterburner_on: false`; length 15 m, fuselage radius 1.5 m, nozzle exit area 0.55 m², nozzle emissivity 0.90, nozzle idle/mil/afterburner temperatures 450/600/840 K, cavity half-angle 1.53588974175501 rad (88°), cavity exponent 1.0, ventral mask 0.20→0.55 with strength 0.0; plume **authored** band references MWIR-plume mil/AB 28.6/6371.0 W/sr, SWIR mil/AB 2777.0/743.0, MWIR-cont mil/AB 5.7/2857.0, pressure exponent 0.32, aspect base 0.35, length 6.0 m, radius 1.0 m, occlusion 0.999; skin planform 12.0 m², frontal 3.0 m², emissivity 0.85, recovery 0.88; intake compressor area 0.35 m², compressor temperature 630 K, emissivity 0.60, half-angle 0.4363323129985824 rad (25°), exponent 1.0; rocket-only fields at their profile defaults (zero). The tail-aspect plume scale is `AspectBase = 0.35` at `theta = 0` and rises to `1` at `theta = 90°`, so the authored references are larger than the clean tail-aspect products by design: at the tail aspect the plume contributes about SWIR 260, MWIR_Cont 1000 and MWIR_Plume 2230 W/sr in afterburner, and SWIR 862.7, MWIR_Cont 1.77 and MWIR_Plume 8.88 W/sr in military power. The higher 0.35 base raises an off-axis rear-quarter military plume only about 2.1× over its tail value instead of about 3.3×, and occlusion 0.999 hides the plume almost completely head-on.
  - **`recessed_lo_aircraft`** = `DefaultAircraft` overridden with: nozzle exit area 0.35 m², nozzle emissivity 0.65, nozzle idle/mil/AB temperatures 400/520/740 K, cavity half-angle 1.0471975511965976 rad (60°), cavity exponent 1.5, ventral mask 0.15→0.55 with strength 1.0; plume MWIR-plume mil/AB 12.0/1700.0, SWIR mil/AB 970.0/160.0, MWIR-cont mil/AB 2.0/1000.0, aspect base 0.20; skin emissivity 0.75; intake compressor area 0.0 m² (no straight-duct compressor face). All other fields (including occlusion 0.999) equal `default_aircraft`.
  - **`default_rocket_motor`** = `DefaultRocketMotor`: rocket-motor kind, `afterburner_on: false`, rocket motor thrust 10000 N, reference thrust 10000 N, UVC peak 25 W/sr, SWIR peak 3000, MWIR-plume peak 5000, MWIR-cont peak 1200, LWIR peak 500, plume length 6.0 m, plume radius 1.5 m; aircraft-specific fields remain at the profile defaults (unused by the rocket evaluator).
  When authoring a template, only write the keys you want to override.
- **`kind` and `afterburner_on`.** `kind: aircraft|rocket_motor` is optional; unknown text throws `InvalidDataException("Unknown thermal_source.kind '<text>'; expected aircraft or rocket_motor.")`. It sets the persisted kind byte (`0=aircraft`, `1=rocket_motor`). If it disagrees with the selected preset's kind, the template resets to that kind's default baseline before overrides (`rocket_motor` → `DefaultRocketMotor`; `aircraft` → `DefaultAircraft`), so e.g. `profile: default_rocket_motor, kind: aircraft` starts from `DefaultAircraft`; `profile: recessed_lo_aircraft, kind: aircraft` keeps the recessed preset. `afterburner_on` is an optional boolean persisted in byte 1 and used as the template's `AfterburnerOn` during projection.
- **Persisted fields (41 doubles, exact order).** `length_m`, `fuselage_radius_m`, `nozzle_exit_area_m2`, `nozzle_emissivity`, `nozzle_idle_temperature_k`, `nozzle_mil_temperature_k`, `nozzle_afterburner_temperature_k`, `nozzle_cavity_half_angle_rad`, `nozzle_cavity_exponent`, `nozzle_ventral_mask_start`, `nozzle_ventral_mask_end`, `nozzle_ventral_mask_strength`, `plume_mwir_plume_mil_wsr`, `plume_mwir_plume_afterburner_wsr`, `plume_swir_mil_wsr`, `plume_swir_afterburner_wsr`, `plume_mwir_cont_mil_wsr`, `plume_mwir_cont_afterburner_wsr`, `plume_pressure_exponent`, `plume_aspect_base`, `plume_length_m`, `plume_radius_m`, `plume_occlusion_strength`, `skin_planform_area_m2`, `skin_frontal_area_m2`, `skin_emissivity`, `skin_recovery_factor`, `intake_compressor_area_m2`, `intake_compressor_temperature_k`, `intake_emissivity`, `intake_half_angle_rad`, `intake_exponent`, `rocket_motor_thrust_n`, `rocket_motor_reference_thrust_n`, `rocket_uvc_peak_wsr`, `rocket_swir_peak_wsr`, `rocket_mwir_plume_peak_wsr`, `rocket_mwir_cont_peak_wsr`, `rocket_lwir_peak_wsr`, `rocket_plume_length_m`, `rocket_plume_radius_m`. Total section payload `2 + 41*8 = 330` bytes (`ThermalSourcePersistence.PayloadBytes`). Runtime fields (`PositionM`, `VelocityMps`, `BodyToWorld`, `AmbientTemperatureK`, `AmbientPressurePa`, `Mach`, `ThrottleLin`, live `RocketMotorThrustN` for thrusting ordnance) are filled from the live entity each projection tick and are not serialized; `AfterburnerOn` is the persisted template flag (`template.AfterburnerOn`, not a live state), and the template's `afterburner_on`/`rocket_motor_thrust_n` values are template inputs, not a second live state.
- **Validation.** `ThermalSignatureModel.ValidateProfile` (now public) runs at bake and load: `kind` must be `Aircraft` or `RocketMotor`; the numeric fields must be finite and nonnegative where physically required, unit-interval quantities within `[0, 1]`; zero-temperature nozzle/intake components are accepted as radiometrically dark (Phase 4A rule) and negative/non-finite temperatures fail. Bake failure: `InvalidDataException("Invalid thermal_source: <reason>")`. Load: section length ≠ 330 (v1) / 372 (v2) → `InvalidDataException("Incompatible thermal source section length.")`; kind byte > 1 or afterburner byte > 1 → `InvalidDataException("Invalid thermal source kind or afterburner flag.")`; profile validation failure propagates its validation exception; `SimDef.ReadThermalSource` wraps `ArgumentException` as `InvalidDataException("Invalid thermal source section.", inner)`; section 25 on a role other than airframe/ordnance → `InvalidDataException("Thermal source section is only valid for airframe or ordnance packs.")`; wrong flags/version/length → `InvalidDataException("Incompatible thermal source section.")`. `AirframeDefinition.ThermalSource` / `OrdnanceDefinition.ThermalSource` expose the nullable loaded template.
- **Section 25 version 2 geometry extensions (optional, backward-compatible).** When any of these seven keys is non-zero, `ConfigBaker` emits section 25 `version=2` (`372` bytes = v1 `330` bytes + `u8 skin_segment_count`, `u8 plume_segment_count`, `f64 skin_side_area_m2`, `f64 plume_taper_ratio`, `f64 plume_falloff_exponent`, `f64 wing_span_m`, `f64 wing_area_m2`). Assets omitting all seven continue to emit byte-identical `version=1` packs.
  - `skin_side_area_m2` (`>= 0`, default `0`): beam/side projected skin area (m²). When `> 0`, aspect blending runs from `skin_frontal_area_m2` (`sin θ = 0`) to `skin_side_area_m2` (`sin θ = 1`).
  - `skin_segment_count` (`0..5`, default `0` → legacy single CG disk): overlapping fuselage-spine disks from tail/nozzle to nose, conserving total projected area and graybody intensity.
  - `plume_segment_count` (`0..8`, default `0` → legacy single centered disk): flush-starting exhaust plume disks from `tail` aft over `plume_length_m`, conserving total `SWIR`/`MWIR_Cont`/`MWIR_Plume` intensity.
  - `plume_taper_ratio` (`0..1`, default `0` → `0.35`): tip-to-root radius ratio for multi-segment plumes (clamped so small plumes never widen aft).
  - `plume_falloff_exponent` (`>= 0`, default `0` → uniform): axial radiance concentration toward the nozzle exit.
  - `wing_span_m` (`>= 0`, default `0`): optional wingspan (m) paired with `wing_area_m2` to emit 2 lateral wing primitives along `body ±Y` scaled by `|dot(bodyUp, los)|` and subtracted from fuselage area to conserve total `skin_planform_area_m2` and graybody intensity.
  - `wing_area_m2` (`>= 0`, default `0`): optional wing planform area (m²) paired with `wing_span_m`.
- **Runtime use.** `SimWorld` projects the template through `ThermalSignatureModel` into the blind per-evaluation `RadiantPrimitive` scene used by IR seekers and DIRCM: an airframe template contributes nozzle/plume/skin/intake primitives according to aspect and throttle; an ordnance template contributes a rocket-motor plume primitive only while live thrust `> 0`. The template is platform configuration, never read by seeker kernels; only the blind primitive output crosses the boundary.

## Optional RF & Sensor Mount Sections

Both `role: ordnance` and `role: ballistic` accept optional `rcs` (`nose_m2`, `beam_m2`, `tail_m2`) and `sensor_mounts` (`kind`, `asset`, `offset_body_m`, optional `mount_to_body`). `role: airframe` accepts `sensor_mounts` too. `ConfigBaker.ParseSensorMountKind` now accepts all seven spellings `radar`, `rwr`, `ew_pod`, `irst`, `maws`, `lwr`, `dircm` (unknown → `InvalidDataException("Unknown sensor mount kind '<text>'.")`). For Phase 4B, `kind: dircm` resolves to a `role: dircm` asset in `SimDefSet.Dircms` (`SensorMountKind.Dircm = 7`); an unresolvable `dircm` mount fails pack verification with `InvalidDataException("Sensor mount does not resolve to a compatible asset.")` (or load `ArgumentException("Mounted DIRCM asset not found in SimDefSet.")`). `kind: irst/maws/lwr` are accepted as inert reserved mounts: `SimDef.VerifyMountList` returns `true` for them without requiring a corresponding asset pack, and `SimWorld.Rf.ResolveMounts` ignores them (no runtime behavior in 4B, deferred to 4D). At most one `kind: dircm` mount per entity; a duplicate throws `ArgumentException("Duplicate DIRCM mount on single entity.")`. An ordnance may carry a `kind: dircm` mount only if its guidance computer is `digital_hybrid_gnc`; `analog_rate_loop` rejects any sensor mount (`ValidateGncCompatibility`). `role: ballistic` with `kind: chaff` keeps its optional positive `peak_rcs_m2` and `chaff_obscuration:` block; `kind: flare` keeps `flare_thermal:`. `role: dircm` is a separate asset role documented in `SENSOR_SCHEMA.md`, not a `role: ballistic`/`ordnance` kind.

## Explicitly not changed in 4B

- Existing required fields, motor block, existing `guidance:` keys/defaults, `seeker:` (SARH), `chaff_obscuration:`, `flare_thermal:`, `rcs`, `sensor_mounts` layout (section 5) and payload schema `2` for guided ordnance are unchanged; `thermal_source:` and `ir_seeker:` are inline-only mappings (no new `ref:` component types).
- `configs/` is not changed for the 4B baseline; no reference IR/DIRCM/thermal asset is added under `configs/`, so `config-set-hash=0x0e611e8b752f5590` stays unchanged. Tests use in-memory/fixture YAML outside `configs/`.

## Phase 4D-1 additions (`DigitalHybridGnc` multi-input, dual-mode, coasting skin heating)

- **Dual-mode seekers.** `GuidanceComputerKind.DigitalHybridGnc` allows authoring both `seeker:` (SARH) and `ir_seeker:` on the same ordnance asset; `GuidanceComputerKind.AnalogRateLoop` continues to reject dual-mode seekers, `sensor_mounts`, and `seeker.midcourse_datalink: true`.
- **Own-ship nav vs. target observables.** `OrdnanceNavState` tracks own-ship `ImuIns` free-running bias drift under `NavSensorMask.Gnss` jamming (`SetOrdnanceNavJammedMask` is a Phase 4D-1 test harness hook pending causal RF GNSS jamming). `GuidanceChannelBank` holds 4 target-observable slots fused via 3×3 Joseph-form EKF covariance updates (`HasValidRangePrior` anti-hallucination guard; slot `[3]` carries auxiliary optical-expansion `t_go`). `OrdnanceDynamics.StepGuided(..., ref OrdnanceNavState, ref GuidanceChannelBank, out OrdnanceGuidanceState)` is the production consumer: on `DigitalHybridGnc` it steps `StepNavState`, populates slot `[0]` from the live primary track and (when the track supplies positive `EstimatedTimeToGoS`) slot `[3]` with `t_go` marked `PrimaryDerived=true`, clears that primary-derived slot when `t_go` stops being supplied or the primary track loses lock, preserves caller-owned (`PrimaryDerived=false`) auxiliary `t_go` in slot `[3]` across those transitions, clears stale slot `[0]` when the primary track is invalid, fuses via `HybridGncKernel.FuseChannels`, and guides the fused LOS relative to `PositionM + InsDriftPositionM`; `FuseChannels` ignores auxiliary `t_go` older than `MaxAuxiliaryTgoAgeS = 0.5 s` relative to the newest LOS timestamp and `WriteChannelBankHash` covers `PrimaryDerived`; locked terminal single-seeker homing cancels INS drift, bearing-only launches stay angle-only, and surviving secondary/datalink channels keep guiding after a primary lock break. Hybrid Cartesian guidance consumes fused `hybrid.TimeToGoS` for terminal-vs-midcourse update cadence and as fallback when closure is unavailable, recomputes `tGo = range / closingSpeed` after falling back to `track.ClosingSpeedMps`, and `FuseChannels` never treats a t_go-only/zero-direction auxiliary sample as a LOS candidate or `ActiveSourceSlot` winner. The world invokes this overload for every guided ordnance and steps `OrdnanceNavState` nowhere else. `HybridGncKernel.WriteChannelBankHash` hashes all 9 `PositionCovM2` components.

### Hardening: guidance-channel world LOS-rate vector and zero-closure fallback

- **World-frame LOS-rate vector on channels and the fused estimate.** `GuidanceChannelSample.LosRateRadpsWorld` (`Vec3d`, world frame, rad/s) carries the direction of the scalar `LosRateRadps` magnitude alongside it. `HybridGncEstimate.LosRateRadpsWorld` returns the vector of the winning `ActiveSourceSlot` channel — the same valid, real-LOS sample (nonzero `LosDirWorld`, finite `LosRateRadps`) with the smallest effective `AngleVarRad2` (authored positive value, otherwise `1e-4`) that supplies `LosDirWorld`/`LosRateRadps`; a non-finite sample vector becomes the zero vector. Bearing-only steering consumes this vector instead of reconstructing a world rate from the scalar and LOS direction.
- **Primary fill and hash coverage.** On `DigitalHybridGnc`, `OrdnanceDynamics.StepGuided` writes `LosRateRadpsWorld = track.LosRateRadpsWorld` (zero when the track vector is non-finite) into the slot `[0]` primary sample for both `Cartesian3D` and `AngleRateOnly` tracks. `HybridGncKernel.WriteChannelBankHash` writes each slot's three `LosRateRadpsWorld` components immediately after the scalar `LosRateRadps` (before `AngleVarRad2`), in addition to `PrimaryDerived` and all nine `PositionCovM2` components, so channel-bank hashes differ when only the world LOS-rate vector differs.
- **Bearing-only fallback without a primary track.** When `HasValidRangePrior == false` and the hybrid estimate is valid, `StepGuided` takes the angle-only PnApn path using `hybrid.LosRateRadpsWorld` as `omega_LOS`. A surviving secondary-seeker or midcourse-datalink channel (`[1]`/`[2]`) that carries `LosDirWorld` and `LosRateRadpsWorld` therefore keeps steering PN after the primary track becomes invalid, instead of consuming the invalid track's zero vector.
- **Zero closing speed on fallback.** `EffectiveAngleRateClosingSpeed` still resolves `NominalConstant` to `guidance.NominalClosingSpeedMps` and otherwise uses positive `track.ClosingSpeedMps` with the nominal value as fallback. If `pnClosingSpeed <= 0` with `track.Valid == false` (fallback driven only by surviving channels, for example a PnApn `DigitalHybridGnc` with `NominalClosingSpeedMps == 0`), the PnApn branch zeroes the pitch/yaw rate command and omits the acceleration and gravity-compensation command (`hasAccelerationCommand = false`), so the missile coasts cleanly instead of throwing `InvalidOperationException`. The `InvalidOperationException("Angle-only PN guidance requires a positive measured or nominal closing speed.")` remains for a valid (`track.Valid == true`) angle-only track that reaches the law without closure; `OrdnanceDynamics.ValidateTrackInput`, called by `SetOrdnanceTrack` for injected tracks, enforces the same closure rule up front.

- **Coasting ordnance skin heating.** When `RocketMotorThrustN <= 0` and `Mach > 0.5`, rocket-motor thermal profiles with authored body geometry (`SkinPlanformAreaM2 > 0` or `LengthM > 0 && FuselageRadiusM > 0`) emit aerodynamic stagnation skin heating (MWIR/SWIR/LWIR, strictly zero UV-C) so `IrStaring` MAWS and `DircmSpec.HasFineTrackCamera` can track coasting missiles post-burnout. The recovery factor falls with Mach (`clamp(0.80 - 0.22*(Mach-2.5), 0.35, 0.80)` when `SkinRecoveryFactor` is unset) and effective area is capped at `0.07 m²`, yielding ~`14.6/23.2/36.1 W/sr` MWIR at Mach `2.5/3.2/4.0` for the AAM profile (`46.7 W/sr` for the large Mach 4.2 SAM) while remaining zero UV-C. Legacy plume-only profiles without body geometry remain zero at zero thrust.
