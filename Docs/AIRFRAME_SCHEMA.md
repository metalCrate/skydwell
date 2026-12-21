---
title: "Airframe YAML schema"
status: design-note
last_verified: "2026-12-14"
sources:
  - "CONTRACTS.md"
---

# Airframe YAML schema

The keys `SimCli` accepts for `role: airframe`. [CONTRACTS.md](CONTRACTS.md) is authoritative for behavior and binary layout. A test bakes the example below, so it stays accepted by the baker. All values are synthetic.

## Rules

- Modular composition: `aerodynamics`, `thrust_table`, `control`, `landing_gear`, and `rcs` may each be an inline mapping or a `ref:` to a standalone component YAML, with optional per-variant `override:`. See [modular YAML component composition](CONTRACTS.md#modular-yaml-component-composition) for the format, frozen types, root-jailed paths, cycle/depth limits, and `BakeDirectory` validation.
- Unknown keys are rejected.
- `meta` is required ([asset rules](CSHARP_MILSIM_RULES.md#9-asset-provenance-and-governance)): `schema_version` (must be 1), `status` (`draft`, `calibrated` or `locked`), `sources` and `estimates` (lists of non-empty text; either may be `[]`, except that `calibrated` and `locked` need a source). Put citations in `sources`, and name each value without a primary source in `estimates`. `SimCli` checks the block and leaves it out of the pack, so editing it changes neither the config identity nor replays.
- The unit is part of the key. Alternatives: `_ms` for `_s`, `_deg` for `_rad`, `_nm` (nautical miles) for `_m`. Give one of each pair. `_kg`, `_kg_m2`, `_n`, `_m2`, `_pa`, `_rad_per_s`, `_per_s`, `_per_rad` and `_kg_per_s` have no alternative.
- Axes are body forward-right-down, with station offsets from the center of gravity (the empty CG when there is fuel).
- By default induced drag is `induced_drag_lin` × (C_L − `lift_zero_lin`)², so the lift at zero incidence costs no induced drag. For a coefficient taken from a C_D0 + k·C_L² polar, set `induced_drag_basis: total_lift`.

## Optional blocks

| Key | Effect when absent |
| --- | --- |
| `thrust_lag_s` | Thrust follows the throttle immediately |
| `horizontal_tail.flow_lag_s`, `vertical_tail.flow_lag_s` | No airflow lag |
| `<station>.post_stall` (not fuselage) | Lift holds at the incidence limit |
| `<station>.mach_curve` (at least two knots) | No Mach effect |
| `fuel` | Fixed mass; `mass_kg` and `inertia` are the whole aircraft |
| `thrust_table` (at least two altitudes and two Mach breakpoints) | Multiplier 1 |
| `induced_drag_basis` (`lift_increment` or `total_lift`) | `lift_increment` |
| `inertia.xz_kg_m2` | No inertia coupling. ∫xz dm in body axes; with `fuel`, give it in `full_inertia` too |
| `aerodynamics` | Station-based airframe. When present it replaces every station and tail-lag key; see [CONTRACTS](CONTRACTS.md#table-format) |
| `landing_gear` | Optional on station and table airframes. Body `nose` and `right_main` XYZ in m or nm, positive down Z, nose centered and forward of the positive-Y main. Positive `spring_n_per_m`, `mu_lin`, `slip_mps`, `area_m2`, nonnegative `damping_ns_per_m` and `delta_cd0_lin`. See [contract](CONTRACTS.md#phase-1r-landing-gear). |
| `ground_effect` | No ground effect. `span_m` (or `span_nm`) and `lift_gain_lin`, station airframes only; see [CONTRACTS](CONTRACTS.md#phase-1q-ground-effect) |
| `control` | Stick moves the surfaces directly, with no actuator limit |
| `propulsion_kind` | Target radar class `Unknown` (no NCTR); root-only scalar `unknown`, `piston_propeller` (alias `piston`), `jet`, or `none`. Encoded as optional section id 11 (flags=0, version=1, one byte); `missile`, `chaff`, and unknown strings are rejected at bake. See [gated NCTR](design/R2D8_GATED_NCTR.md) and [CONTRACTS](CONTRACTS.md). |

In `control`, `mode: direct` takes only `actuators`; `sas` adds `damping`, optional `gain_schedule` and optional `lateral_gain_schedule`; `fbw` also requires `load_factor` and `angle_of_attack`.

A nonempty `gain_schedule` needs at least two knots with strictly increasing `dynamic_pressure_pa` and strictly decreasing `gain_multiplier_lin`. Both values must be finite and nonnegative. The last gain holds above the last knot. The pitch schedule scales pitch damping and the fly-by-wire load-factor proportional and integral paths.

Optional `lateral_gain_schedule` uses the same knot shape and validation rules and is emitted as optional airframe [section 28](CONTRACTS.md#phase-1j-control-laws). It scales only roll and yaw damping; the pitch tail and pitch damping stay on `gain_schedule`. Omit it to inherit the pitch multiplier for roll and yaw damping. An authored empty list or single knot is rejected. `sas` and `fbw` accept the key; `direct` rejects it. The last lateral gain holds above its last knot and is not an envelope claim.

## Not expressible yet

Aerodynamic-center shift with Mach, more than one fuel tank, part-power thrust tables and fuel flow varying with flight condition.

## Example

```yaml
role: airframe
meta:
  schema_version: 1
  status: draft
  sources: []
  estimates:
    - "Every value is synthetic test data and describes no real aircraft."
mass_kg: 1000
inertia: { x_kg_m2: 1600, y_kg_m2: 2100, z_kg_m2: 3200 }
maximum_thrust_n: 1800
thrust_lag_s: 0.8
right_wing:                    # mirrored to make the left wing
  offset: { x_m: 0, y_m: 3, z_m: 0 }
  area_m2: 8
  lift_zero_lin: 0.25
  lift_slope_per_rad: 4.5
  drag_zero_lin: 0.03
  induced_drag_lin: 0.05
  incidence_limit_deg: 15
  control_limit_rad: 0.2       # roll deflection limit
  post_stall:
    plateau_incidence_deg: 40
    residual_lift_lin: 0.35
    drag_rise_lin: 0.45
  mach_curve:
    - { mach: 0.75, lift_multiplier_lin: 1.0, wave_drag_lin: 0 }
    - { mach: 1.05, lift_multiplier_lin: 0.8, wave_drag_lin: 0.12 }
horizontal_tail:
  flow_lag_s: 0.12
  offset: { x_m: -4, y_m: 0, z_m: 0 }
  area_m2: 2
  lift_zero_lin: 0
  lift_slope_per_rad: 2.8
  drag_zero_lin: 0.02
  induced_drag_lin: 0.05
  incidence_limit_rad: 0.25
  control_limit_rad: 0.25      # pitch deflection limit
vertical_tail:
  flow_lag_s: 0.22
  offset: { x_m: -4, y_m: 0, z_m: -0.5 }
  area_m2: 1.5
  lift_zero_lin: 0
  lift_slope_per_rad: 2.8
  drag_zero_lin: 0.02
  induced_drag_lin: 0.05
  incidence_limit_rad: 0.25
  control_limit_rad: 0.2       # yaw deflection limit
fuselage:                      # parasitic drag only
  offset: { x_m: 0, y_m: 0, z_m: 0 }
  area_m2: 1
  drag_zero_lin: 0.3
fuel:
  capacity_kg: 200
  maximum_flow_kg_per_s: 0.5   # at full throttle
  full_inertia: { x_kg_m2: 2000, y_kg_m2: 2500, z_kg_m2: 4000 }
  full_cg_shift_x_m: 0.1       # CG at full fuel, forward positive
thrust_table:                  # multipliers on maximum_thrust_n
  mach: [0, 0.5, 1]
  rows:
    - { altitude_m: 0, multiplier_lin: [1.0, 0.6, 0.3] }
    - { altitude_m: 10000, multiplier_lin: [0.8, 0.5, 0.2] }
control:
  mode: fbw
  actuators: { pitch_slew_rad_per_s: 1, roll_slew_rad_per_s: 2, yaw_slew_rad_per_s: 0.5 }
  damping: { pitch_s: 0.5, roll_s: 0.4, yaw_s: 0.6 }
  gain_schedule:
    - { dynamic_pressure_pa: 1000, gain_multiplier_lin: 1 }
    - { dynamic_pressure_pa: 5000, gain_multiplier_lin: 0.5 }
  load_factor: { maximum_lin: 4, minimum_lin: -1, knee_lin: 0.5, proportional_lin: 0.1, integral_per_s: 0.8 }
  angle_of_attack: { maximum_deg: 8, minimum_deg: -6, knee_lin: 0.2, gain_per_rad: 8 }
```

## Optional RF & Sensor Mount Sections

Airframe assets also support optional `rcs` and `sensor_mounts` blocks (omitted in legacy airframes without affecting `ConfigSetHash`):

```yaml
rcs:
  nose_m2: 1.5
  beam_m2: 12.0
  tail_m2: 4.0
sensor_mounts:
  - kind: radar          # radar | rwr | ew_pod
    asset: sensors/apg.simdef
    offset_body_m: [4.5, 0.0, 0.0]
    mount_to_body: [0.0, 0.0, 0.0, 1.0] # optional unit quaternion [x, y, z, w]
```

Optional root scalar `propulsion_kind` (`unknown|piston_propeller|jet|none`, alias `piston`) sets
the airframe's radar target class for gated NCTR (R2-D-8). It bakes to optional role-local section
id 11 (flags=0, version=1, one byte); absent means `unknown` and legacy airframe packs remain
byte-identical. `missile` and `chaff` are not valid airframe values (ordnance, ballistic and chaff
world targets are classified automatically) and are rejected at bake; see
`Docs/design/R2D8_GATED_NCTR.md`.
