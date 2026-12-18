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
```

- `midcourse_hz`: finite frequency in `[20.0, 30.0]` Hz.
- `terminal_hz`: finite frequency in `[50.0, 100.0]` Hz (active when estimated $t_{\text{go}} < 2.0\text{ s}$).
- `pn_gain`, `cn_alpha_per_rad`, `cn_max`, `fin_rate_radps`, `tvc_rate_radps`, `max_accel_mps2`, `max_aoa_rad`, `max_rate_radps`, `rate_kp`, `aoa_kp`: positive finite values.
- `apn_gain`, `induced_drag_k`, `fin_cn_per_rad`, `fin_arm_m`, `fin_max_rad`, `tvc_max_rad`, `tvc_arm_m`: nonnegative finite values.
- `handoff_cone_rad`: finite angle in `(0, pi]`.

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
- `warhead`: `arming_delay_s >= 0`, `proximity_radius_m >= 0`, `0 < frag_cone_half_angle_rad <= pi/2`, `frag_mass_kg >= 0`, `lethal_energy_threshold_j > 0`, `target_radius_m > 0`. Optional root keys for audit #29 battery/lethal/latency/seeker constraints: `max_battery_s` (finite > 0 or `+Infinity`, default +Infinity = legacy max_flight_s only; caps launch-to-detonation flight to `floor(max_battery_s/dt+1e-9)` steps, zero steps means no flyout/detonation) and `require_lethal_kill` (boolean, default false = legacy detonation-only; true requires `outcome.Detonated` and `AirframeDestroyed` kill for a DLZ hit). `datalink_latency_s` (finite >= 0 seconds, default 0 = legacy real-time truth track cue) injects a stale guidance track: in RunShot and the finite-lag evading loop it is back-propagated from target truth with `lag=min(latency, flightTime)` (pos - v*lag + 0.5*a*lag^2, v - a*lag); in the evading loop when `latency >= elapsed flight` the cue is held at launch-time evader position/velocity with zero cue acceleration (RunShot launch-state hold). `seeker_acquisition_range_m` (default +Infinity = legacy always-current track; finite >0 or +Infinity accepted) gates active-seeker current target track inside actual range in RunShot and evading DLZ loop; outside the range the datalink/INS latency cue applies (zero latency truth outside and truth inside => unchanged legacy). `seeker_lock_time_s` (default 0 = immediate lock on entering; finite >= 0 seconds) requires continuous in-basket dwell before the seeker track replaces the datalink cue; leaving the basket resets the dwell (`TerminalLethality.AdvanceSeekerLock`). `datalink_track_noise_m` (default 0 = noiseless cue; finite >= 0 metres) adds deterministic zero-mean per-axis uniform(-sqrt(3)*sigma,+sqrt(3)*sigma) position noise to non-seeker datalink cue ticks only (three RNG draws per noisy tick; zero sigma exact no-op with no RNG draws). `seeker_track_noise_m` (default 0 = noiseless seeker track; finite >= 0 metres) applies the same white per-axis kernel to active-seeker track ticks only (inside finite acquisition range after lock dwell; three RNG draws per noisy seeker tick; zero sigma exact no-op). Datalink and seeker noise are separate: `datalink_track_noise_m` never perturbs seeker ticks and `seeker_track_noise_m` never perturbs datalink cue ticks; without a finite acquisition gate the seeker never activates so seeker noise alone leaves the envelope unchanged. `datalink_track_bias_m` (default `[0, 0, 0]`; three finite world-frame metres `[x, y, z]`) adds a constant position bias to non-seeker datalink cue ticks only in RunShot and the evading TryHit loop (after cue computation, before datalink noise; no RNG draws; zero vector exact no-op; active-seeker ticks unaffected; wrong length/non-numeric/non-finite components fail `InvalidDataException`). `datalink_track_bias_rate_mps` (default `[0, 0, 0]` m/s; three finite world-frame drift-rate components `[x, y, z]`) adds a deterministic linear cue-position drift `rate * elapsedFlightTime` on non-seeker datalink cue ticks only in RunShot and the evading TryHit loop, after the constant bias and before datalink noise (no RNG; zero drift exact no-op; active-seeker ticks unaffected; wrong length/non-numeric/non-finite components fail `InvalidDataException`). `seeker_track_bias_m` (default `[0, 0, 0]`; three finite world-frame metres) adds a constant position bias to active-seeker track ticks only in RunShot and the evading TryHit loop, before seeker noise (no RNG; zero vector exact no-op; datalink/INS cue ticks unaffected; wrong length/non-numeric/non-finite fail `InvalidDataException`; without a finite acquisition gate the seeker never activates so bias alone leaves legacy unchanged). `datalink_track_velocity_bias_mps` (default `[0, 0, 0]` m/s; three finite world-frame metres/second) adds a constant velocity offset to non-seeker datalink/INS cue track velocity only in RunShot and the evading TryHit loop (no RNG; zero vector exact no-op; cue position unchanged; active-seeker ticks unaffected; wrong length/non-numeric/non-finite components fail `InvalidDataException`). `seeker_track_velocity_bias_mps` (default `[0, 0, 0]` m/s; three finite world-frame metres/second) adds a constant velocity offset to active-seeker track velocity only in RunShot and the evading TryHit loop after seeker position bias/noise (no RNG; zero vector exact no-op; this key does not alter track position or acceleration; datalink/INS cue ticks unaffected; wrong length/non-numeric/non-finite components fail `InvalidDataException`; without a finite acquisition gate the seeker never activates so bias alone leaves legacy unchanged). `datalink_track_velocity_noise_mps` (default `0` m/s; finite >= 0 metres/second) adds deterministic zero-mean per-axis uniform(-sqrt(3)*sigma,+sqrt(3)*sigma) velocity noise to non-seeker datalink/INS cue track velocity only in RunShot and the evading TryHit loop, after cue position bias/drift/noise and cue velocity bias (three RNG draws per noisy tick after any position-noise draws; zero sigma exact no-op and no RNG draws; this key does not alter cue position or acceleration; active-seeker ticks unaffected; negative/non-finite fails `InvalidDataException`). `seeker_track_velocity_noise_mps` (default `0` m/s; finite >= 0 metres/second) applies the same deterministic zero-mean per-axis uniform(-sqrt(3)*sigma,+sqrt(3)*sigma) velocity-noise kernel to active-seeker track velocity only in RunShot and the evading TryHit loop, after seeker position bias/noise and seeker velocity bias (three RNG draws per noisy tick after any seeker position-noise draws; zero sigma exact no-op and no RNG draws; track position/acceleration unchanged; datalink/INS cue ticks unaffected; without a finite acquisition gate the seeker never activates so noise alone leaves legacy unchanged; negative/non-finite fails `InvalidDataException`). `datalink_track_velocity_scale_error` (default `0.0` = exact scale factor 1; finite dimensionless and `> -1.0`) multiplies non-seeker datalink/INS cue track velocity by `(1 + error)` in RunShot and the evading TryHit loop before additive cue velocity bias/noise (no RNG; zero error exact no-op; cue position/acceleration unchanged; active-seeker ticks unaffected; non-finite or `<= -1.0` fails `InvalidDataException`). `seeker_track_velocity_scale_error` (default `0.0` = exact scale factor 1; finite dimensionless and `> -1.0`) multiplies active-seeker track velocity by `(1 + error)` in RunShot and the evading TryHit loop before additive seeker velocity bias/noise (no RNG; zero error exact no-op; track position/acceleration unchanged; datalink/INS cue ticks unaffected; without a finite acquisition gate the seeker never activates so nonzero error alone leaves legacy unchanged; non-finite or `<= -1.0` fails `InvalidDataException`). `datalink_track_velocity_scale_error_rate_per_s` (default `0.0` = constant scale error; finite `>= 0` per second) linearly grows the non-seeker datalink/INS cue velocity scale factor as `(1 + datalink_track_velocity_scale_error) + rate * max(0, elapsedFlightTime)` (positive for all elapsed times `>= 0`), applied in RunShot and the evading TryHit loop before additive cue velocity bias/noise (no RNG; zero rate exact legacy; cue position/acceleration unchanged; active-seeker ticks unaffected; negative/non-finite fails `InvalidDataException`). `seeker_track_velocity_scale_error_rate_per_s` (default `0.0` = constant seeker scale error; finite `>= 0` per second) linearly grows the active-seeker track velocity scale factor as `(1 + seeker_track_velocity_scale_error) + rate * max(0, elapsedFlightTime)` (positive for all elapsed times `>= 0`), applied in RunShot seeker ticks and evading seekerTrack-true ticks before additive seeker velocity bias/noise (no RNG; zero rate exact legacy; track position/acceleration unchanged; datalink/INS cue ticks unaffected; without a finite acquisition gate the seeker never activates so nonzero rate alone leaves legacy unchanged; negative/non-finite fails `InvalidDataException`). `datalink_track_velocity_scale_error_quadratic_per_s2` (default `0.0` = linear-only scale error; finite `>= 0` per second squared) adds a quadratic term to the non-seeker datalink/INS cue velocity scale factor as `(1 + datalink_track_velocity_scale_error) + rate * max(0, elapsedFlightTime) + quadratic * max(0, elapsedFlightTime)^2` (positive for all elapsed times `>= 0`), applied in RunShot and the evading TryHit loop before additive cue velocity bias/noise (no RNG; zero quadratic exact legacy; cue position/acceleration unchanged; active-seeker ticks unaffected; negative/non-finite fails `InvalidDataException`). `seeker_track_velocity_scale_error_quadratic_per_s2` (default `0.0` = linear-only seeker scale error; finite `>= 0` per second squared) adds a quadratic term to the active-seeker track velocity scale factor as `(1 + seeker_track_velocity_scale_error) + rate * max(0, elapsedFlightTime) + quadratic * max(0, elapsedFlightTime)^2` (positive for all elapsed times `>= 0`), applied in RunShot seeker ticks and evading seekerTrack-true ticks before additive seeker velocity bias/noise (no RNG; zero quadratic exact legacy; track position/acceleration unchanged; datalink/INS cue ticks unaffected; without a finite acquisition gate the seeker never activates so nonzero quadratic alone leaves legacy unchanged; negative/non-finite fails `InvalidDataException`). `datalink_track_correlated_bias_sigma_m` (default `0` m; finite >= 0 metres) draws one perfectly correlated constant-per-shot random world-frame position bias vector (per-axis uniform(-sqrt(3)*sigma,+sqrt(3)*sigma), three RNG draws once at launch for positive sigma; zero sigma exact no-op/no RNG) and adds it to every non-seeker datalink/INS cue position after deterministic bias/drift and before white per-tick position noise in RunShot and the evading TryHit loop; this models shot-to-shot correlated bias only (not finite-correlation-time colored processes, loss/dropout, or seeker correlated bias). In RunShot a positive sigma consumes its draws before the flyout even if the seeker later supplies all track ticks; in the evading loop it is drawn once per cell before the tick loop. Active-seeker track ticks do not apply the bias. Negative/non-finite fails `InvalidDataException`. `datalink_track_colored_noise_sigma_m` (default `0` m = legacy no colored noise; finite >= 0 metres) and `datalink_track_colored_noise_tau_s` (default `1.0` s; finite > 0; relevant only when sigma is positive) add a zero-mean variance-stationary first-order autoregressive colored datalink/INS cue position noise: `X_t = a*X_{t-1} + sqrt(1-a^2)*w_t` with `a = exp(-dt/tau)`, `w_t` per-axis uniform(-sqrt(3)*sigma,+sqrt(3)*sigma) via the same three-draw kernel, initialized on the first tick from the same kernel at variance sigma^2. This gives stationary mean zero and `Cov(X_t,X_{t+m}) = sigma^2*exp(-m*dt/tau)` per axis; the invariant marginal is an infinite convolution of bounded uniforms, not strictly bounded or Gaussian. The process is advanced at the start of every flyout tick in RunShot and the evading TryHit loop regardless of seeker/datalink source (three RNG draws per tick for positive sigma, after any shot-start correlated-bias draw and before that tick's white position-noise draws), and its current vector is added to non-seeker cue position after deterministic bias/drift and constant correlated bias and before white per-tick position noise; seeker ticks do not apply it. Zero sigma consumes no RNG and is exact legacy. Negative/non-finite sigma or non-positive/non-finite tau fail `InvalidDataException`. `seeker_track_colored_noise_sigma_m` (default `0` m = legacy no seeker colored noise; finite >= 0 metres) and `seeker_track_colored_noise_tau_s` (default `1.0` s; finite > 0; relevant only when sigma is positive) add the same zero-mean variance-stationary first-order autoregressive colored noise to active-seeker track position only, with stationary per-axis variance sigma^2 and `Cov(X_t,X_{t+m}) = sigma^2*exp(-m*dt/tau)` (first-two-moment stationarity only; invariant marginal not strictly bounded or Gaussian). The process exists only on active-seeker ticks in RunShot and the evading TryHit loop: while `seekerTrack` is false the state is reset and no RNG draws occur, so nonzero seeker colored sigma without a finite acquisition gate consumes no RNG and is exact legacy. On each seeker-locked tick, after deterministic seeker position bias, the first active tick initializes from uniform(-sqrt(3)*sigma,+sqrt(3)*sigma) and subsequent active ticks advance via `AdvanceSeekerTrackColoredNoise` (decay `exp(-dt/tau)`, gain `sqrt(1-decay^2)`, uniform innovation variance sigma^2, three RNG draws); that tick's draws occur after any datalink colored-process draws at tick top and before the tick's white seeker position-noise draws, and the current vector is added to seeker track position before white seeker noise. Non-seeker ticks do not apply it and only advance the datalink colored process. Zero sigma consumes no RNG and is exact legacy. Negative/non-finite sigma or non-positive/non-finite tau fail `InvalidDataException`. `seeker_track_correlated_bias_sigma_m` (default `0` m = legacy no shot-correlated active-seeker bias; finite >= 0 metres) adds a perfectly correlated constant-per-shot random world-frame position bias to active-seeker track position only. `TerminalLethality.DrawSeekerTrackCorrelatedBias` forwards to the same one-shot uniform kernel as the datalink correlated bias: zero sigma returns the zero vector without advancing the RNG, and positive sigma draws one zero-mean per-axis `uniform(-sqrt(3)*sigma,+sqrt(3)*sigma)` vector (variance sigma^2 per axis) consuming exactly three RNG draws. In RunShot and the evading TryHit loop the bias is drawn lazily on the first active-seeker tick after deterministic seeker position bias and before seeker colored-noise initialization/advance and white seeker position-noise draws, added to active-seeker track position only, and held constant for the rest of the shot/flyout including across seeker lock loss and reacquisition; non-seeker ticks neither draw nor reset it. Positive sigma without a finite acquisition gate therefore consumes no RNG and is exact legacy. The mean across shots is zero and each shot's offset is bounded by `sqrt(3)*sigma` per axis; this models shot-correlated constant active-seeker position bias only (not colored/finite-correlation-time noise, per-tick correlated noise, velocity drift, loss/dropout or datalink-cue correlated bias changes). B65 appends trailing optional `RunShot(..., double seekerTrackCorrelatedBiasSigmaM = 0.0)` after `seekerTrackColoredNoiseTauS`; negative/non-finite sigma fails `InvalidDataException`. `evasion_reaction_delay_s` (default `0` s = legacy immediate evader turn; finite >= 0) delays the `R_ne` evading target's cold (+X) lateral turn: during the first delay seconds of flyout elapsed time the target keeps its nominal aspect heading, velocity and speed constant (zero turn/acceleration), and the first tick whose start-of-tick elapsed time reaches the delay (within 1e-12 s) resumes the turn toward cold (+X) using `turnRateMax = evasion_accel_g*9.80665/speed` (zero when current speed <= 1 m/s, with speed equal to targetSpeed when the induced-drag bleed below is zero) clamped to the shortest wrapped heading error. `DlzBaker.ComputeEvaderHeadingDelta` implements that tick step. `evasion_induced_drag_bleed_mps2_per_g2` (default `0` m/s^2 per squared lateral g = legacy constant-speed evader; finite >= 0) adds optional manoeuvre-induced drag speed bleed only while that evader is turning: achieved lateral acceleration `a_lat = speed * abs(deltaH) / dt`, lateral load factor magnitude `a_lat / g0` (`g0 = 9.80665 m/s^2`), excess induced-drag deceleration `a_bleed = evasion_induced_drag_bleed_mps2_per_g2 * (a_lat/g0)^2`, and explicit speed update `speed_next = max(0, speed - a_bleed*dt)` via `DlzBaker.ComputeEvaderNextSpeedMps`, with current speed used for `vel`, the current-speed turn-rate cap and `nextVel = speed_next*(cos nextHeading, sin nextHeading)` in the midpoint propagation and cue acceleration. Zero coefficient leaves speed and all legacy arithmetic unchanged; there is no bleed with zero heading change (reaction delay, straight/cold flight, completed turn, or speed <= 1 m/s), at sustained full lateral command the deceleration is the coefficient times `evasion_accel_g^2`, turns stay capped at `evasion_accel_g` g as speed falls. The helper clamps next speed at zero when a decrement reaches or crosses zero; otherwise, because the turn-rate guard is zero at speed <= 1 m/s, a step from above 1 m/s that lands in (0, 1] leaves a residual speed with deltaH == 0 on following ticks, so turning and further bleed stop and the evader coasts straight at that residual speed. Non-evading RunShot, RMax/RMin, the existing guidance/lethality/EVA models, RNG draw order/counts, pack layout and all other fields are unchanged (changed evader kinematics still feed the existing cue/guidance/lethality inputs). This models a deterministic pre-turn delay and a deterministic 2D level-manoeuvre excess-drag slowdown only (no variable/random reaction-time distribution, drag polar/thrust/density/Mach dependence, stall, altitude loss, diving/3D evasion, energy recovery or additional turn-rate limits). Negative/non-finite values of either evader key fail `InvalidDataException`. `datalink_track_velocity_correlated_bias_sigma_mps` (default `0` m/s = legacy no shot-correlated random velocity bias; finite >= 0 metres per second) draws one perfectly correlated constant-per-shot random world-frame datalink/INS cue velocity bias vector at launch/cell start (per-axis uniform(-sqrt(3)*sigma,+sqrt(3)*sigma), variance sigma^2 and bound sqrt(3)*sigma, exactly three RNG draws for positive sigma; zero sigma exact no-op/no RNG) and adds it to every non-seeker datalink/INS cue velocity after the velocity scale factor and deterministic constant velocity bias and before white per-tick velocity noise in RunShot and the evading TryHit loop. In RunShot the vector is drawn immediately after the shot-start datalink position correlated-bias draw, before the flyout; in the evading loop once per cell before the tick loop. Active-seeker track ticks do not apply it, though positive sigma still consumes its launch/cell-start draws. This models shot-to-shot perfectly correlated constant datalink cue velocity bias only (not finite-correlation-time/colored velocity noise, decaying/oscillatory velocity error, loss/dropout, or seeker-side random correlated velocity bias). Negative/non-finite fails `InvalidDataException`. `seeker_track_velocity_correlated_bias_sigma_mps` (default `0` m/s = legacy no shot-correlated random active-seeker velocity bias; finite >= 0 metres per second) draws one perfectly correlated constant-per-shot random world-frame active-seeker track velocity bias vector lazily on the first active-seeker tick and holds it for the rest of the shot/flyout including across lock loss/reacquisition (per-axis uniform(-sqrt(3)*sigma,+sqrt(3)*sigma), variance sigma^2 and bound sqrt(3)*sigma, exactly three RNG draws for positive sigma; zero sigma exact no-op/no RNG). Positive sigma without a finite acquisition gate never activates the seeker, consumes no RNG and leaves legacy exact. It is added only to active-seeker track velocity after the multiplicative velocity scale error and deterministic seeker velocity bias and before white seeker velocity noise; on coexisting draws the first active tick consumes its three draws after tick-top datalink colored-position draws and active-seeker position draws and before white seeker velocity-noise draws, later active ticks reuse the held vector. Datalink cue ticks do not apply or reset it. This models lazy shot-to-shot perfectly correlated constant active-seeker track velocity bias only (not finite-correlation-time/colored velocity noise, decaying/oscillatory velocity error, loss/dropout, or change to the B68 datalink velocity bias). Negative/non-finite fails `InvalidDataException`. `datalink_track_velocity_colored_noise_sigma_mps` (default `0` m/s = legacy no colored velocity noise; finite >= 0 metres per second) and `datalink_track_velocity_colored_noise_tau_s` (default `1.0` s; finite > 0; relevant only when sigma is positive) add zero-mean first-order autoregressive colored datalink/INS cue velocity noise with stationary per-axis variance sigma^2 (units (m/s)^2) and correlation time tau: `V_t = a*V_{t-1} + sqrt(1-a^2)*w_t` where `a=exp(-dt/tau)` and `w_t` is per-axis uniform(-sqrt(3)*sigma,+sqrt(3)*sigma) via the same three-draw kernel. First tick initializes `V_0` from the same uniform kernel via DrawDatalinkTrackVelocityCorrelatedBias; subsequent ticks call AdvanceDatalinkTrackVelocityColoredNoise (forwards to the B63 variance-stationary AR(1) kernel; zero sigma exact no-op/no RNG). Stationary mean zero, per-axis variance sigma^2 and lag-m autocovariance sigma^2*exp(-m*dt/tau) (first two moments only; invariant marginal not strictly bounded/Gaussian). The process advances at the start of every flyout tick in RunShot and the evading TryHit loop immediately after any tick-top datalink colored-position advance regardless of guidance source (three draws per tick for positive sigma); `V_t` is added only to non-seeker cue velocity after multiplicative velocity scale error, deterministic constant velocity bias and shot-start correlated velocity bias and before white per-tick velocity noise. Seeker-locked ticks do not apply it though the process still advances/consumes draws. This models exponentially correlated colored datalink cue velocity noise only (not higher-order/non-exponential correlation, seeker-side velocity-colored noise, velocity random walk, decaying/oscillatory velocity error, loss/dropout, or changes to position terms). Negative/non-finite sigma or nonpositive/non-finite tau fails `InvalidDataException`. `seeker_track_velocity_colored_noise_sigma_mps` (default `0` m/s = legacy no colored seeker velocity noise; finite >= 0 metres per second) and `seeker_track_velocity_colored_noise_tau_s` (default `1.0` s; finite > 0; relevant only when sigma is positive) add zero-mean first-order autoregressive colored active-seeker track velocity noise with stationary per-axis variance sigma^2 (units (m/s)^2) and correlation time tau: same AR(1) kernel `V_t = a*V_{t-1} + sqrt(1-a^2)*w_t` with `a=exp(-dt/tau)` and per-axis uniform(-sqrt(3)*sigma,+sqrt(3)*sigma) innovations via the same three-draw kernel; first active-seeker tick initializes V0 via DrawSeekerTrackVelocityCorrelatedBias, subsequent active-seeker ticks call AdvanceSeekerTrackVelocityColoredNoise (forwards to the B70 velocity kernel; zero sigma exact no-op/no RNG). Stationary mean zero, per-axis variance sigma^2 and lag-m autocovariance sigma^2*exp(-m*dt/tau) (first two moments only; invariant marginal not strictly bounded/Gaussian). The process advances only on active-seeker ticks in RunShot and evading TryHit; leaving the seeker branch resets previous=0/first=true so reacquisition starts a fresh stationary initialization; datalink-only ticks neither advance nor apply it, and positive sigma without a finite acquisition gate never activates the seeker, consumes no RNG and preserves legacy exact. Current V_t is added to seeker track velocity after velocity scale error, deterministic seeker velocity bias and lazy B69 seeker velocity correlated bias and before white seeker velocity noise. Coexisting active-seeker tick order: tick-top datalink colored position/velocity draws, active-seeker position draws, deterministic seeker velocity scale/bias, lazy first-tick B69 correlated velocity draw, this tick's three colored velocity draws, then white seeker velocity noise. This models AR(1) colored active-seeker track velocity noise only (not higher-order/non-exponential correlation, datalink changes, B69 bias changes, random walk, decaying/oscillatory error or loss/dropout). Negative/non-finite sigma or nonpositive/non-finite tau fails `InvalidDataException`. `datalink_track_velocity_scale_error_cubic_per_s3` and `seeker_track_velocity_scale_error_cubic_per_s3` (default `0.0`, finite >= 0, units 1/s^3) add optional cubic-in-elapsed-flight-time coefficients to the existing deterministic multiplicative velocity scale-error polynomial: factor `(1 + scale_error + rate_per_s*t + quadratic_per_s2*t^2 + cubic_per_s3*t^3)` with `t=max(0, elapsed flight time)`, applied before additive bias/noise, no RNG; datalink cubic only on non-seeker cue velocity, seeker cubic only on active-seeker ticks. Zero coefficients legacy exact; seeker positive cubic without finite acquisition gate never affects ticks and preserves legacy. Negative/non-finite coefficients fail `InvalidDataException`. This is deterministic nonnegative cubic growth only (not shrinking/oscillatory/decaying/colored scaling, quartic/higher powers or geometry-dependent scale error). `datalink_track_velocity_scale_error_quartic_per_s4` and `seeker_track_velocity_scale_error_quartic_per_s4` (default `0.0`, finite >= 0, units 1/s^4) add optional quartic-in-elapsed-flight-time coefficients to the same deterministic multiplicative factor `(1+scale_error+rate_per_s*t+quadratic_per_s2*t^2+cubic_per_s3*t^3+quartic_per_s4*t^4)`, `t=max(0, elapsed flight time)`, before additive velocity bias/noise, no RNG; datalink quartic applies only to non-seeker cue velocity, seeker quartic only on active-seeker ticks. Zero coefficients legacy exact; seeker positive quartic without finite acquisition gate never affects ticks and preserves legacy. Negative/non-finite coefficients fail `InvalidDataException`. Models deterministic nonnegative quartic growth only (not shrinking/oscillatory/decaying/colored scaling, quintic/higher-order powers or geometry-dependent scale error). `datalink_track_velocity_bias_decay_per_s` and `seeker_track_velocity_bias_decay_per_s` (default `0.0` = legacy constant additive velocity bias, finite >= 0, units 1/s) exponentially attenuate only the deterministic world-frame additive velocity biases `datalink_track_velocity_bias_mps`/`seeker_track_velocity_bias_mps` to `bias * exp(-decay_per_s * t)`, `t=max(0, elapsed flight time)`, before other additive collision terms; underlying velocity is unscaled/unrotated and correlated/colored velocity biases/noise remain constant-bias handling. Datalink decay applies only non-seeker cue ticks; seeker decay only active-seeker ticks in RunShot and evading TryHit. Zero decay delegates exactly to prior constant-bias behavior; seeker positive decay/bias without finite acquisition gate never affects ticks and preserves legacy. No RNG use. Negative/non-finite decay rates fail `InvalidDataException`. Models monotone exponential decay of deterministic additive velocity biases only, not oscillation/growth, decay/gating of correlated/colored stochastic error components, position biases or scale-error decay. `datalink_track_velocity_bias_oscillation_rad_per_s` and `seeker_track_velocity_bias_oscillation_rad_per_s` (default `0.0` rad/s, finite >= 0) multiply the same deterministic additive world-frame velocity biases by the scalar cosine `cos(angular_frequency * t)` in addition to optional B74 exponential decay, `t=max(0, elapsed flight time)`, giving `bias * exp(-decay*t) * cos(omega*t)` before subsequent additive collision terms. This alternates sign/magnitude along the fixed authored world-frame bias vector but does not rotate the vector or underlying velocity, and does not modulate correlated/colored/stochastic velocity terms or scale-error coefficients. Datalink applies only non-seeker cue ticks; seeker only active-seeker ticks in RunShot and evading TryHit. Zero decay and zero frequency delegate exactly to the prior constant-bias behavior; seeker positive frequency/bias without finite acquisition gate never affects ticks and preserves legacy. No RNG use. Negative/non-finite angular frequencies fail `InvalidDataException`. Models scalar cosinusoidal optionally exponentially damped modulation of deterministic additive velocity biases only, not vector rotation/precession, scale-error/multiplicative oscillation, chirp or oscillation/decay of correlated/colored stochastic errors. `datalink_track_velocity_bias_oscillation_phase_rad` and `seeker_track_velocity_bias_oscillation_phase_rad` (default `0.0` rad, finite any sign) add a constant phase offset to the same deterministic additive velocity-bias modulation, giving `bias * exp(-decay_per_s*t) * cos(angular_frequency*t + phase)`, `t=max(0, elapsed flight time)`. Phase shifts the cycle (e.g. pi reverses initial bias; at zero angular frequency a nonzero phase is constant cos(phase) scaling/reversal); default zero phase preserves B75. Applies only non-seeker cue ticks for datalink and active-seeker ticks for seeker in RunShot and evading TryHit, with optional B74 exponential damping, zero decay/frequency/phase exact prior constant behavior, zero bias no-op and no RNG. Underlying/fixed world bias vector is not rotated and correlated/colored/stochastic/scale-error terms are unchanged. Negative finite phases are valid; non-finite phases fail `InvalidDataException`. Models only constant phase offset in scalar cosinusoidal optionally damped deterministic additive-bias modulation, not time-varying phase, chirp/nonlinear frequency modulation, vector rotation/precession, multiplicative/scale-error or stochastic oscillation, or further decay/oscillation. `datalink_track_velocity_scale_error_oscillation_amplitude`/`seeker_track_velocity_scale_error_oscillation_amplitude` (dimensionless default `0.0`, finite in `[0,1]`) and `datalink_track_velocity_scale_error_oscillation_rad_per_s`/`seeker_track_velocity_scale_error_oscillation_rad_per_s` (default `0.0`, finite `>=0 rad/s`) add bounded deterministic oscillatory multiplicative velocity scale error. Each track's deterministic velocity scale factor is polynomial `(1+scaleError+rate*t+quadratic*t^2+cubic*t^3+quartic*t^4)` times nonnegative `(1+amplitude*sin(omega*t))`, `t=max(0,elapsed)`. Amplitude in `[0,1]` bounds only the oscillatory factor `[0,2]`, never reverses direction, and can zero velocity at amplitude1/sin=-1; the polynomial factor keeps its existing behavior and is not bounded above for large positive coefficients, so the total product can exceed 2. Zero amplitude or zero frequency is unconditionally inert; for nonzero finite amplitude/frequency if dimensionless product `omega*t` overflows to infinity, oscillatory term is defined zero (factor one, polynomial intact) rather than NaN. Applied per track before deterministic additive bias/decay/phase terms; correlated/colored/white stochastic and bias terms unaffected, no RNG. Bad amplitude/frequency fails `InvalidDataException`. This models only deterministic bounded constant-amplitude constant-frequency sine scaling of each track's polynomial velocity scale factor, not negative/oscillatory signs beyond nonnegative factor, chirp/time-varying phase/amplitude modulation, per-component/vector rotation, geometry-dependent or stochastic/colored scaling. Zero `datalink_latency_s`, `seeker_lock_time_s`, `datalink_track_noise_m`, `seeker_track_noise_m`, `datalink_track_bias_m`, `datalink_track_bias_rate_mps`, `seeker_track_bias_m`, `datalink_track_velocity_bias_mps`, `seeker_track_velocity_bias_mps`, `datalink_track_velocity_bias_decay_per_s`, `seeker_track_velocity_bias_decay_per_s`, `datalink_track_velocity_bias_oscillation_rad_per_s`, `seeker_track_velocity_bias_oscillation_rad_per_s`, `datalink_track_velocity_bias_oscillation_phase_rad`, `seeker_track_velocity_bias_oscillation_phase_rad`, `datalink_track_velocity_scale_error_oscillation_amplitude`, `seeker_track_velocity_scale_error_oscillation_amplitude`, `datalink_track_velocity_scale_error_oscillation_rad_per_s`, `seeker_track_velocity_scale_error_oscillation_rad_per_s`, `datalink_track_velocity_noise_mps`, `seeker_track_velocity_noise_mps`, `datalink_track_velocity_scale_error`, `seeker_track_velocity_scale_error` and `datalink_track_velocity_scale_error_rate_per_s`, `seeker_track_velocity_scale_error_rate_per_s` and `datalink_track_velocity_scale_error_quadratic_per_s2`, `seeker_track_velocity_scale_error_quadratic_per_s2`, `datalink_track_correlated_bias_sigma_m`, `datalink_track_colored_noise_sigma_m`, `seeker_track_colored_noise_sigma_m`, `seeker_track_correlated_bias_sigma_m`, `datalink_track_velocity_correlated_bias_sigma_mps`, `seeker_track_velocity_correlated_bias_sigma_mps`, `datalink_track_velocity_colored_noise_sigma_mps`, `seeker_track_velocity_colored_noise_sigma_mps`, `datalink_track_velocity_scale_error_cubic_per_s3`, `seeker_track_velocity_scale_error_cubic_per_s3`, `datalink_track_velocity_scale_error_quartic_per_s4`, `seeker_track_velocity_scale_error_quartic_per_s4`, `evasion_reaction_delay_s` and `evasion_induced_drag_bleed_mps2_per_g2` are valid defaults (`datalink_track_colored_noise_tau_s`, `seeker_track_colored_noise_tau_s`, `datalink_track_velocity_colored_noise_tau_s` and `seeker_track_velocity_colored_noise_tau_s` default to `1.0` s and must be finite positive); invalid values (nonpositive or NaN `max_battery_s`/`seeker_acquisition_range_m`, negative or non-finite `datalink_latency_s`/`seeker_lock_time_s`/`datalink_track_noise_m`/`seeker_track_noise_m`/`datalink_track_velocity_noise_mps`/`seeker_track_velocity_noise_mps`/`datalink_track_velocity_scale_error_rate_per_s`/`seeker_track_velocity_scale_error_rate_per_s`/`datalink_track_velocity_scale_error_quadratic_per_s2`/`seeker_track_velocity_scale_error_quadratic_per_s2`/`datalink_track_velocity_scale_error_cubic_per_s3`/`seeker_track_velocity_scale_error_cubic_per_s3`/`datalink_track_velocity_scale_error_quartic_per_s4`/`seeker_track_velocity_scale_error_quartic_per_s4`/`datalink_track_velocity_bias_decay_per_s`/`seeker_track_velocity_bias_decay_per_s`/`datalink_track_velocity_bias_oscillation_rad_per_s`/`seeker_track_velocity_bias_oscillation_rad_per_s`/`datalink_track_correlated_bias_sigma_m`/`datalink_track_colored_noise_sigma_m`/`seeker_track_colored_noise_sigma_m`/`seeker_track_correlated_bias_sigma_m`/`datalink_track_velocity_correlated_bias_sigma_mps`/`seeker_track_velocity_correlated_bias_sigma_mps`/`datalink_track_velocity_colored_noise_sigma_mps`/`seeker_track_velocity_colored_noise_sigma_mps`/`evasion_reaction_delay_s`/`evasion_induced_drag_bleed_mps2_per_g2`, non-finite or `<= -1.0` (and non-positive/non-finite `datalink_track_colored_noise_tau_s`/`seeker_track_colored_noise_tau_s`/`datalink_track_velocity_colored_noise_tau_s`/`seeker_track_velocity_colored_noise_tau_s`) `datalink_track_velocity_scale_error`/`seeker_track_velocity_scale_error`, non-finite or wrong-length vector keys `datalink_track_bias_m`/`datalink_track_bias_rate_mps`/`seeker_track_bias_m`/`datalink_track_velocity_bias_mps`/`seeker_track_velocity_bias_mps`, non-finite oscillation phase keys `datalink_track_velocity_bias_oscillation_phase_rad`/`seeker_track_velocity_bias_oscillation_phase_rad`, finite `[0,1]` oscillation amplitude keys `datalink_track_velocity_scale_error_oscillation_amplitude`/`seeker_track_velocity_scale_error_oscillation_amplitude`, negative/non-finite oscillation frequency keys `datalink_track_velocity_scale_error_oscillation_rad_per_s`/`seeker_track_velocity_scale_error_oscillation_rad_per_s`, malformed booleans) fail `InvalidDataException`; legacy grids omitting them are unchanged. See `Docs/design/R3C_DLZ_CONSTRAINTS.md`. Zero `proximity_radius_m` denotes a contact-fuzed warhead (direct hit only); zero `frag_mass_kg` denotes a kinetic hit-to-kill warhead (direct hit only, no fragment/blast charge); negative values are rejected. DLZ grids use `TerminalLethality` detonation outcomes, so contact/kinetic cells register direct-hit detonations only.

## Optional RF & Sensor Mount Sections

Both `role: ordnance` and `role: ballistic` accept optional `rcs` (`nose_m2`, `beam_m2`, `tail_m2`) and `sensor_mounts` (`kind`, `asset`, `offset_body_m`, optional `mount_to_body`). Additionally, `role: ballistic` with `kind: chaff` accepts an optional positive `peak_rcs_m2` bloom parameter and an optional `chaff_obscuration:` block (above).
