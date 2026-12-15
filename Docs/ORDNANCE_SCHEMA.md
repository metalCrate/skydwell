---
title: "Ordnance YAML schema"
status: design-note
last_verified: "2026-12-15"
sources:
  - "CONTRACTS.md"
---

# Ordnance YAML schema

The keys `SimCli` accepts for `role: ordnance`. [CONTRACTS.md](CONTRACTS.md) is authoritative for behavior and binary layout. A test bakes the example below, so it stays accepted by the baker. All values are synthetic.

## Rules

- Unknown keys are rejected.
- `meta` is required ([asset rules](CSHARP_MILSIM_RULES.md#9-asset-provenance-and-governance)): `schema_version` (must be 1), `status` (`draft`, `calibrated` or `locked`), `sources` and `estimates` (lists of non-empty text; either may be `[]`, except that `calibrated` and `locked` need a source). Put citations in `sources`, and name each value without a primary source in `estimates`. `SimCli` checks the block and leaves it out of the pack, so editing it changes neither the config identity nor replays.
- The unit is part of the key. Alternatives: `_ms` for `_s` and `_nm` (nautical miles) for `_m`. Give one of each pair. `_kg`, `_kg_m2`, `_m2`, `_n` and `_lin` have no alternative.
- Body axes are forward-right-down. `mass_kg` and `inertia` are launch values. `inertia.axial_kg_m2` is about body X and `inertia.transverse_kg_m2` is the equal value about Y and Z.
- `cx_k_lin` is the nonnegative `CxK` multiplier on `drag_curve`. `drag_curve` has at least two knots with `mach` (dimensionless, nonnegative, strictly increasing) and `cd_lin` (nonnegative). Lookup is linear between knots and held at both ends.
- `dist_from_cm_to_stab_m` is signed. Positive puts the aerodynamic center behind the center of mass at body X `-value`, which is statically stable; zero is neutral and negative is destabilizing.
- `wdk` holds the nonnegative dimensionless three-axis angular damping multipliers (`x_lin`, `y_lin`, `z_lin`).
- `motor` is optional. When absent mass is constant and there is no thrust. When present it has `stages`, a nonempty sequence in firing order. Each stage has optional `delay` (default 0; from launch for the first stage and from the previous burnout afterwards), positive `burn_time`, positive `propellant_kg`, nonnegative `thrust_sea_level_n` and `thrust_vacuum_n` with `thrust_vacuum_n >= thrust_sea_level_n` and positive vacuum thrust. The total propellant must leave a positive dry mass.
- `guidance` is optional and requires a `motor`. It enables outer PN/APN guidance, an inner rate-damping autopilot and thrust vectoring. Keys: `mode` (`pn` or `apn`), positive `navigation_constant_lin`, positive `maximum_acceleration_mps2`, `midcourse_rate_hz` in [20, 30], `terminal_rate_hz` in [50, 100], and a `tvc` mapping. `tvc` holds `maximum_angle` (`_rad` or `_deg`, positive and below a right angle), positive `slew_rate_rad_per_s`, positive `lever` (`_m` or `_nm`), nonnegative `rate_damping` (`_s` or `_ms`), positive `dynamic_pressure_reference_pa` and positive `thrust_reference_n`. See [the guidance contract](CONTRACTS.md#phase-2g-ordnance-guidance-and-thrust-vectoring).

Both examples below bake and load. The first is unguided (pack schema 1), and the second is guided (pack schema 2).

## Not expressible yet

Seekers, a sensor-driven tracker, fins and control surfaces, aerodynamic lift or normal force, air-breathing motors, and more than one body per world.

## Example

```yaml
role: ordnance
meta:
  schema_version: 1
  status: draft
  sources: []
  estimates:
    - "Every value is synthetic test data and describes no real weapon."
mass_kg: 100
inertia: { axial_kg_m2: 1.5, transverse_kg_m2: 12 }
reference_area_m2: 0.02
reference_length_m: 2.0
cx_k_lin: 1.0
drag_curve:
  - { mach: 0, cd_lin: 0.3 }
  - { mach: 1, cd_lin: 0.4 }
  - { mach: 2, cd_lin: 0.5 }
dist_from_cm_to_stab_m: 0.5
wdk: { x_lin: 0.1, y_lin: 0.2, z_lin: 0.3 }
motor:
  stages:
    - { delay_s: 0, burn_time_s: 1.0, propellant_kg: 20, thrust_sea_level_n: 1000, thrust_vacuum_n: 1200 }
    - { delay_s: 0.5, burn_time_s: 0.5, propellant_kg: 10, thrust_sea_level_n: 500, thrust_vacuum_n: 700 }
```

## Guided example

```yaml
role: ordnance
meta:
  schema_version: 1
  status: draft
  sources: []
  estimates:
    - "Every value is synthetic test data and describes no real weapon."
mass_kg: 100
inertia: { axial_kg_m2: 1.5, transverse_kg_m2: 12 }
reference_area_m2: 0.02
reference_length_m: 2.0
cx_k_lin: 1.0
drag_curve:
  - { mach: 0, cd_lin: 0.3 }
  - { mach: 1, cd_lin: 0.4 }
  - { mach: 2, cd_lin: 0.5 }
dist_from_cm_to_stab_m: 0.5
wdk: { x_lin: 0.1, y_lin: 0.2, z_lin: 0.3 }
motor:
  stages:
    - { delay_s: 0, burn_time_s: 6.0, propellant_kg: 30, thrust_sea_level_n: 1000, thrust_vacuum_n: 1200 }
guidance:
  mode: pn
  navigation_constant_lin: 4
  maximum_acceleration_mps2: 1.5
  midcourse_rate_hz: 25
  terminal_rate_hz: 75
  tvc:
    maximum_angle_deg: 10
    slew_rate_rad_per_s: 2
    lever_m: 1.5
    rate_damping_s: 0.8
    dynamic_pressure_reference_pa: 5000
    thrust_reference_n: 1500
```
