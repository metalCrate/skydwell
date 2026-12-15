---
title: "Ordnance YAML Schema"
status: design-note
last_verified: "2026-12-15"
sources:
  - "CONTRACTS.md"
  - "research/WT_ORDNANCE_FM.md"
---

# Ordnance YAML Schema

An ordnance YAML asset (`role: ordnance`) defines a 6-DOF axisymmetric rigid body (missile, rocket, or unguided bomb) baked to production role ID `4`, section `1`, payload schema `1`.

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
