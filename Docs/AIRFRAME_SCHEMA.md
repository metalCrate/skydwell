---
title: "Airframe YAML schema"
status: design-note
last_verified: "2026-12-21"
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
| `mach_ac_shift`, `mach_wave_drag` | No whole-aircraft Mach correction; per-term `AeroVariable.Mach` terms remain the only Mach dependence. Table airframes only. See [whole-aircraft Mach corrections](CONTRACTS.md#whole-aircraft-mach-corrections). |
| `allow_mach_term_stacking` | `false`. `mach_wave_drag` with any Cx term carrying a Mach axis, or `mach_ac_shift` with any Cm term carrying a Mach axis, is rejected unless this is explicitly `true`. The key without either correction block is rejected. |
| `dual_regime_propulsion` | Single-regime engine: `maximum_thrust_n` is required and `fuel.maximum_flow_kg_per_s` is the linear throttle flow. With it, the legacy thrust/lag/flow keys are forbidden and `fuel` with `capacity_kg > 0` is mandatory. See [dual-regime propulsion](CONTRACTS.md#dual-regime-propulsion). |

In `control`, `mode: direct` takes only `actuators`; `sas` adds `damping`, optional `gain_schedule` and optional `lateral_gain_schedule`; `fbw` also requires `load_factor` and `angle_of_attack`.

A nonempty `gain_schedule` needs at least two knots with strictly increasing `dynamic_pressure_pa` and strictly decreasing `gain_multiplier_lin`. Both values must be finite and nonnegative. The last gain holds above the last knot. The pitch schedule scales pitch damping and the fly-by-wire load-factor proportional and integral paths.

Optional `lateral_gain_schedule` uses the same knot shape and validation rules and is emitted as optional airframe [section 28](CONTRACTS.md#phase-1j-control-laws). It scales only roll and yaw damping; the pitch tail and pitch damping stay on `gain_schedule`. Omit it to inherit the pitch multiplier for roll and yaw damping. An authored empty list or single knot is rejected. `sas` and `fbw` accept the key; `direct` rejects it. The last lateral gain holds above its last knot and is not an envelope claim.

## Whole-aircraft Mach corrections

Only table airframes (`aerodynamics:` present) may add `mach_ac_shift` and/or `mach_wave_drag`. Keep per-term lift, control-power and damping Mach dependence in the existing `AeroVariable.Mach` table terms; these two root blocks are evaluated once after the base body coefficients are summed. They are **not** global multipliers.

```yaml-fragment
mach_ac_shift:                  # optional; at least one correction block is required if either is present
  mach: [0.80, 0.85, 0.90, 0.95, 1.00, 1.05, 1.10, 1.15, 1.20, 1.25]  # dense, see below
  delta_x_ac_mac: [0.02, ...]   # aft-positive AC shift in fractions of MAC, finite, one per mach knot
  delta_cm0: [0.0, ...]         # optional zero-lift moment increment, finite, one per mach knot; default zeros
mach_wave_drag:                 # optional, additive wave drag Delta CD_wave(M, C_L)
  cl: [-0.5, 0.0, 0.5, 1.0, 1.5]                 # >=2 finite strictly increasing lift-coefficient knots
  rows:
    - { mach: 0.80, delta_cd_wave: [0.0, 0.0, 0.08, 0.12, 0.18] }  # one row per Mach knot; values finite >=0
    # ... 0.85, 0.90, ..., 1.25
allow_mach_term_stacking: false # optional bool; explicit true permits per-term Mach Cx/Cm overlap
```

Both Mach axes are finite, nonnegative, strictly increasing, cover `[0.80, 1.25]`, contain every `0.05` step from `0.80` through `1.25`, and have no gap wider than `0.05` inside that range. Extra knots are allowed. C0 piecewise-linear interpolation in Mach and lift coefficient holds the edge value outside the grid; no PCHIP spline is implemented.

- `mach_ac_shift`: after summing base body coefficients, let `C_N = -Cz_total` (before wave drag) and
  `Delta Cm_ac = -C_N * Delta x_ac(M) + Delta Cm0(M) = +Cz_total * Delta x_ac(M) + Delta Cm0(M)`.
  Positive aft shift at positive lift is nose-down.
- `mach_wave_drag`: with base `C_L = -Cz_total*cos(alpha) + Cx_total*sin(alpha)`, add wave drag opposite the 3-D wind vector: `Delta Cx = -Delta CD_wave*cos(alpha)*cos(beta)`, `Delta Cy = -Delta CD_wave*sin(beta)`, `Delta Cz = -Delta CD_wave*sin(alpha)*cos(beta)`. The AC shift and `C_L` both use the base coefficients before either correction is added; forces act at the center of gravity through the existing moment-reference move.
- By default, `mach_wave_drag` is rejected when any `cx` term has a `mach` axis, and `mach_ac_shift` is rejected when any `cm` term has a `mach` axis. Set root `allow_mach_term_stacking: true` to allow either overlap. An omitted correction block executes no new arithmetic.

`mach_ac_shift` and `mach_wave_drag` bake to required airframe section `29`; the exact YAML/validation, binary layout and hash limits are in [whole-aircraft Mach corrections](CONTRACTS.md#whole-aircraft-mach-corrections).

## Dual-regime propulsion

`dual_regime_propulsion` replaces the legacy single-regime thrust model with separate dry and afterburner power fractions, flight-condition thrust and TSFC tables, and four independent first-order lag constants. With it present, root `maximum_thrust_n`, `thrust_lag_s`/`_ms`, `thrust_table` and nested `fuel.maximum_flow_kg_per_s` are **forbidden if authored**; `fuel` with `capacity_kg > 0` is mandatory. The baked legacy slots are finite `0.0` placeholders, ignored at runtime. A raw pack carrying those zero placeholders requires section `30`.

```yaml-fragment
dual_regime_propulsion:
  mil_throttle: 0.8               # u_mil in (0, 1]
  ab_min_fraction: 0.25           # default 0.0; [0, 1]; must be 0/omitted when mil_throttle == 1
  dry_lag_up_s: 0.5               # dry lags required; four independent finite constants >= 0
  dry_lag_down_s: 0.7
  ab_lag_up_s: 0.3                # AB lags required iff mil_throttle < 1; optional (default 0) when == 1
  ab_lag_down_s: 0.4
  dry_idle_thrust_table:          # newtons; T_idle at each (Mach, altitude) knot
    mach: [0.0, 1.0, 2.0]
    rows:
      - { altitude_m: 0, thrust_n: [1000, 1200, 1500] }
      - { altitude_m: 11000, thrust_n: [400, 500, 700] }
  dry_mil_thrust_table:           # newtons; T_mil, strictly > T_idle at every knot
    mach: [0.0, 1.0, 2.0]
    rows:
      - { altitude_m: 0, thrust_n: [1800, 2200, 2600] }
      - { altitude_m: 11000, thrust_n: [800, 900, 1000] }
  tsfc_dry_kg_per_n_s_table:      # kg/(N*s); > 0 at every knot
    mach: [0.0, 1.0, 2.0]
    rows:
      - { altitude_m: 0, tsfc_kg_per_n_s: [0.0001, 0.00012, 0.00015] }
      - { altitude_m: 11000, tsfc_kg_per_n_s: [0.00008, 0.00009, 0.0001] }
  ab_max_thrust_table:            # required iff mil_throttle < 1; TOTAL max AB thrust in N, strictly > T_mil
    mach: [0.0, 1.0, 2.0]
    rows:
      - { altitude_m: 0, thrust_n: [3000, 3600, 4200] }
      - { altitude_m: 11000, thrust_n: [1300, 1500, 1700] }
  tsfc_ab_total_kg_per_n_s_table: # required iff mil_throttle < 1; kg/(N*s), > 0 and >= TSFC_dry at every knot
    mach: [0.0, 1.0, 2.0]
    rows:
      - { altitude_m: 0, tsfc_kg_per_n_s: [0.0002, 0.00022, 0.00025] }
      - { altitude_m: 11000, tsfc_kg_per_n_s: [0.00015, 0.00017, 0.0002] }
```

Each table is indexed by altitude row then Mach column, at least two of each; all present tables must have byte-for-byte identical `mach` and `altitude_m` grids in the same order. TSFC is explicitly `kg/(N*s)`; convert `kg/(N*h)` by dividing by `3600` (`1 kg/(N*h) = 1/3600 kg/(N*s)`). At `mil_throttle == 1` both AB tables and a nonzero `ab_min_fraction` are rejected. Throttle mapping, lag behaviour, runtime thrust/fuel formulas, section `30` layout and snapshot/hash gating are specified in [dual-regime propulsion](CONTRACTS.md#dual-regime-propulsion); its exact EO/IR coupling is in [live dual-regime EO/IR coupling](CONTRACTS.md#live-dual-regime-eoir-coupling).

## Not expressible yet

More than one fuel tank, ignition hysteresis, global post-sum aero multipliers, unlimited fuel and per-airframe control-authority perturbations. Whole-aircraft Mach AC shift/wave drag, part-power dry/AB thrust and flight-condition TSFC fuel flow are now expressible through the blocks above.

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
