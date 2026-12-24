# Track B2 derived F-16A Block 10 class profile — sources, pinned state and tag manifest

Status: current (B2 revision B2R_1 provenance manifest; engineering estimates only, not flight-test data)

This manifest governs the Track B2 derived sibling
[generated/f16a_supersonic.yaml](generated/f16a_supersonic.yaml) produced by
[build_supersonic_airframe.py](build_supersonic_airframe.py). The profile is an
out-of-tree calibration asset: it is not promoted into `configs/`, and no claim
of measured F-16A, F100-PW-200 or FLCS behaviour is made.

## Origin and reproducibility

- The generator reads only the committed base draft
  [configs/f16-test-airframe.yaml](../../configs/f16-test-airframe.yaml)
  (SHA-256 `a1a4d3e128b0f36e96efc25f59a8c8f96f869a74917040281ea6a3a45c703071`,
  46,362 bytes). It extracts the `aerodynamics:` block verbatim and asserts the
  pinned SHA-256 before emitting anything.
- The generator does **not** read `calibration/reference/` (the git-ignored
  external research archives) or the legacy generator at run time. Those
  archives remain external research material with unresolved redistribution
  status; no source archive or source PDF is committed by B2.
- Run: `python calibration/f16a_supersonic/build_supersonic_airframe.py`.
  Output is UTF-8 with LF newlines; repeated runs are byte-identical. The
  generated file is committed at
  `generated/f16a_supersonic.yaml`; B2_1 bake evidence is in the handoff.
- The legacy fixture, its generator controls and the existing provenance tests
  are untouched. `configs/` is untouched and `config-set-hash` stays
  `0x9e3ec49cd3871533`.

## Tags

Every table, curve and scalar carries exactly one of the three approved tags:

| Tag | Meaning |
| --- | --- |
| `sourced_in_repo_daveml_base` | Inherited from the committed in-repo approximate F-16 draft (NESC/DAVE-ML-derived values or base fixture settings). Not re-sourced from the original archives by B2. |
| `user_supplied_public_spec` | Supplied by the user as a public class anchor, range or configuration definition. Not a measurement of this model. |
| `engineering_estimate_calibrated` | Authored engineering estimate, calibrated to the approved B2 revision acceptance bands with provisional repo-held ICAS/NESC cross-checks only. These are estimates, never measured flight-test data. |

## Pinned reference configuration

All envelope acceptance runs use this single pinned clean air-to-air
configuration at ISA 1976 still air, full afterburner unless the check is a
required-throttle trim check.

| Quantity | Pinned value | Tag | Origin / note |
| --- | --- | --- | --- |
| Target class | F-16A Block 10 class, clean air-to-air, F100-PW-200 thrust/TSFC class, generic 9.0 g / -3.0 g FBW | `user_supplied_public_spec` | Class label only; never claimed as measured FLCS CAT I or measured F-16/F100 flight test. |
| Dry operating mass (`mass_kg`) | 7,300 kg | `engineering_estimate_calibrated` | 9,300 kg combat gross minus 2,000 kg combat fuel. Includes pilot/gun/oil/gas class allowance; not an empty-airframe weigh-out. |
| Internal fuel capacity (`fuel.capacity_kg`) | 3,162 kg | `user_supplied_public_spec` | F-16A Block 10 class internal fuel capacity supplied in the user's online-check note; maximum single tank. |
| Combat fuel loading | 2,000 kg = 63.2511% of tank | `engineering_estimate_calibrated` | Pinned combat state for envelope/tuning. Envelope solvers initialize burned fuel to `3162 - 2000 = 1162 kg`; `AircraftTuner` seeds the same state from `gross_mass_kg: 9300`. |
| Reference combat gross mass | 9,300 kg | `sourced_in_repo_daveml_base` | Matches the inherited NESC reference mass in `calibration/f16a/reference.json` and the base draft. |
| Full-tank gross mass | 10,462 kg | `engineering_estimate_calibrated` | Dry operating mass + full internal fuel; used only to define the fuel-full end of the inertia interpolation. |
| Geometry | S = 27.870912 m² (300 ft²), b = 9.144 m (30.0 ft), c̄ = 3.450336 m (11.32 ft) | `sourced_in_repo_daveml_base` | Verbatim inherited `aerodynamics.reference`. |
| Aerodynamic moment reference | x = -0.3450336 m from CG, y = 0, z = 0 | `sourced_in_repo_daveml_base` | Base tables are about 35% MAC; the CG is at 25% MAC; SimCore applies the moment move once. |
| CG | 25% MAC, no lateral or vertical offset; `fuel.full_cg_shift_x_m = 0.0` | `sourced_in_repo_daveml_base` (25% datum) / `engineering_estimate_calibrated` (zero fuel shift) | No fuel-dependent CG travel is modelled. |
| Combat inertia | Ixx 12,874.8, Iyy 75,673.6, Izz 85,552.1, Ixz 1,331.4 kg·m² | `sourced_in_repo_daveml_base` | Inherited NESC reference inertia at 9,300 kg. |
| Empty inertia (`inertia`) | Ixx 10,106.0258065, Iyy 59,399.7075269, Izz 67,153.7989247, Ixz 1,045.07741935 kg·m² | `engineering_estimate_calibrated` | Linear mass scaling of the inherited combat inertia by 7300/9300. |
| Full-fuel inertia (`fuel.full_inertia`) | Ixx 14,483.4578065, Iyy 85,128.7315269, Izz 96,241.5129247, Ixz 1,497.75341935 kg·m² | `engineering_estimate_calibrated` | Linear mass scaling by 10462/9300. SimCore's fuel-fraction interpolation at 2000/3162 returns the inherited combat inertia exactly (to emitted precision). |
| Clean drag index | 0: clean air-to-air, no pylons, tanks, stores, flaps, gear or external carriage | `user_supplied_public_spec` | Configuration definition. Base subsonic drag is inherited; only additive B1 `mach_wave_drag` extends it. |
| Inherited alpha / beta range | alpha -10° to 30° declared (tables sampled to 45°); beta -30° to 30° | `sourced_in_repo_daveml_base` | Base table axes; FBW separately shapes alpha to a soft +25° / -8° boundary. |
| Surface travel limits | roll 20°, pitch 24°, yaw 30° | `sourced_in_repo_daveml_base` | Inherited base normalization/table limits, not a production Block 10 travel claim. |
| ISA reference altitudes | 0 m (sea-level top speed and sea-level G-capped sustained turn); 4.6 km (G-capped sustained turn); 10.0 km (transonic acceleration, trim continuity and installed-thrust cross-check); 11.0 km (high-altitude top speed, M2.05 tuning and M2.2 robustness, installed-thrust and dry-MIL sanity checks); 6.0, 7.5 and 9.0 km (dry-MIL Ps sanity probes). Engine tables span 0-18 km; aero Mach axis spans 0.0-2.2. | `user_supplied_public_spec` (acceptance altitudes) / `engineering_estimate_calibrated` (table grid) | ISA 1976, still air, no wind. Geometric altitude to geopotential conversion matches `SimCore.AtmosphereService`. |

## Tag audit by generated block

Line numbers below refer to the generator constants and emitters; the generated
YAML inherits the same tags through its comments and `meta.estimates`.

### Inherited subsonic aerodynamics

- `aerodynamics` block: extracted byte-for-byte from the pinned base draft
  `configs/f16-test-airframe.yaml` lines 37-384 (22 `cx, cy, cz, cl, cm, cn`
  terms, reference geometry, moment reference, surface limits, alpha/beta
  ranges): `sourced_in_repo_daveml_base`. This includes the DAVE-ML
  `CZ0*(1-beta_rad^2)` half-degree beta sampling and all sign conversions
  documented in `calibration/f16a/TEST_AIRFRAME.md`.
- No per-term `AeroVariable.Mach` axis is added to any base term (the 22 terms
  are unchanged). `allow_mach_term_stacking` is therefore omitted; there is no
  Cx/Cm Mach-term overlap.

### Mass, fuel and inertia

- `mass_kg: 7300`, empty/full inertia scaling, `fuel.full_cg_shift_x_m: 0.0`,
  `propulsion_kind: jet` (target class label): `engineering_estimate_calibrated`
  except that `propulsion_kind: jet` describes the user-supplied target class
  and is inherited from the base draft.
- `fuel.capacity_kg: 3162`: `user_supplied_public_spec`.
- Combat 9,300 kg and 12,874.8/75,673.6/85,552.1/1,331.4 kg·m² basis:
  `sourced_in_repo_daveml_base`.

### `mach_ac_shift` and `mach_wave_drag`

- `mach_ac_shift.mach`: 22-knot axis `AERO_MACH` (0.0-2.2, includes every 0.05
  step from 0.80 to 1.25): `engineering_estimate_calibrated`.
- `mach_ac_shift.delta_x_ac_mac`: zero at M <= 0.80, rising aft through
  M 0.85-1.25 to 0.155-0.18 MAC at supersonic knots and easing to 0.155 at
  M 2.2 (`AC_KNOTS_M` / `AC_SHIFT_MAC`): `engineering_estimate_calibrated`.
- `mach_ac_shift.delta_cm0`: omitted (all zeros; no zero-lift moment trim
  compensation): inherited zero datum, no estimated nonzero values.
- `mach_wave_drag.cl`: [-0.5, -0.25, 0.0, 0.25, 0.5, 0.75, 1.0, 1.25, 1.5]:
  `engineering_estimate_calibrated`.
- `mach_wave_drag.rows[].mach`: same 22-knot `AERO_MACH`: `engineering_estimate_calibrated`.
- `mach_wave_drag.rows[].delta_cd_wave`: computed for every Mach x C_L knot as
  `WAVE_ZERO_LIFT(M) + WAVE_LIFT_DEPENDENT(M) * C_L^2`; zero at M <= 0.80; zero-lift
  peak 0.029 near M 1.15; supersonic taper includes a small +0.0010 plateau bump
  (`0.0235 -> 0.0240 -> 0.0245 -> 0.0235` across M 1.35..1.80) retained from the frozen
  B2R_1/B2R_4 calibration to preserve high-altitude supersonic drag balance; lift-dependent
  term peaks 0.018 near M 1.05-1.25 and tapers supersonically (`WAVE_KNOTS_M`, `WAVE_ZERO_LIFT`,
  `WAVE_LIFT_DEPENDENT`): `engineering_estimate_calibrated`. All increments are
  nonnegative. C0 piecewise-linear/bilinear evaluation only.

### `dual_regime_propulsion`

- `mil_throttle: 0.80`, `ab_min_fraction: 0.18`, lags
  `dry_lag_up_s: 0.8`, `dry_lag_down_s: 0.5`, `ab_lag_up_s: 0.4`,
  `ab_lag_down_s: 0.25`: `engineering_estimate_calibrated`.
- All five tables share `ENGINE_MACH` (17 knots, 0.0-2.2) and `ENGINE_ALT_M`
  (14 rows, 0-18 km) exactly: `engineering_estimate_calibrated`.
- Static sea-level class anchors (uninstalled): MIL ~65.3 kN, max AB ~106.0 kN,
  dry TSFC ~2.0-2.15e-5 kg/(N·s), full-AB TSFC ~6.0-7.0e-5 kg/(N·s):
  `user_supplied_public_spec`.
- Installed SLS net thrust: `dry_mil_thrust_table(M=0,h=0) = 61,000 N` and
  `ab_max_thrust_table(M=0,h=0) = 100,000 N` (about 6.6% and 5.7% installation
  loss): `engineering_estimate_calibrated`.
- `dry_idle_thrust_table`: `0.055 * 61000 * sigma_geom(z)^0.80 * RAM_FACTOR(M)` N:
  `engineering_estimate_calibrated`. Idle uses the shared density lapse and ram
  curve without the dry-only `MIL_RAM_BOOST`; the idle/MIL ratio is therefore
  0.055 wherever `MIL_RAM_BOOST` is 1.000 and slightly lower inside the
  transonic boost band (for example 0.0466 at 10 km M1.2). This was already the
  generator's behavior before B2R_1; the formula is stated explicitly here.
- `dry_mil_thrust_table`: `61000 * sigma_geom(z)^0.80 * RAM_FACTOR(M) *
  MIL_RAM_BOOST(M)` N: `engineering_estimate_calibrated`; SLS anchor from the
  user-supplied class. `MIL_RAM_BOOST` is a dry-only transonic ram-recovery
  factor on `ENGINE_MACH` (1.000 through M 1.0, 1.070 at M 1.1, peaking 1.180
  at M 1.2, 1.170 at M 1.35, 1.090 at M 1.5, 1.030 at M 1.65, 1.000 from
  M 1.8). It is calibrated with the revised shared ram curve so 10 km level
  trim at M 1.15-1.25 stays on a smooth dry branch above the light-off gap. It
  does not affect the AB decks, top speed, sustained turn or full-throttle
  transonic Ps.
- `ab_max_thrust_table` (TOTAL max AB thrust): `100000 * sigma_geom(z)^0.80 *
  RAM_FACTOR(M)` N: `engineering_estimate_calibrated`; SLS anchor from the
  user-supplied class.
- `RAM_FACTOR`: 1.000 at M 0, 1.020 at M 0.2, 1.055 at M 0.4, 1.090 at M 0.6,
  1.160 at M 0.8, 1.190 at M 0.9, 1.250 at M 1.0, 1.460 at M 1.2, 1.580 at
  M 1.4, 1.780 at M 1.6, 1.980 at M 1.8, 2.080 at M 1.9, 2.160 at M 2.0,
  2.150 at M 2.1 and 2.050 at M 2.2 (`RAM_MACH` / `RAM_FACTOR`):
  `engineering_estimate_calibrated`, recalibrated in B2R_1 against the revised
  envelope bands and provisional ICAS/NESC cross-checks (see below).
- `tsfc_dry_kg_per_n_s_table`: `2.08e-5 * (1 + 0.06 M) * (1 + 0.03 (1 -
  sigma_geom(z)))` kg/(N·s): `engineering_estimate_calibrated`; SLS static
  value 2.08e-5 is inside the user-supplied dry class range, and the
  `1 + 0.03 (1 - sigma_geom(z))` factor applies a +0..+2.7% higher-altitude
  (low-density) penalty preserved from B2R_4.
- `tsfc_ab_total_kg_per_n_s_table`: `6.15e-5 * (1 - 0.05 M) * (1 + 0.03 (1 -
  sigma_geom(z)))` kg/(N·s), applied to TOTAL max AB thrust:
  `engineering_estimate_calibrated`; SLS static value 6.15e-5 is inside the
  user-supplied full-AB class range and exceeds dry TSFC at every knot, with
  the same +0..+2.7% high-altitude/low-density density term. Both
  TSFC tables now use the same geometric-altitude ISA density as the thrust
  tables; the formula forms and SLS anchors are unchanged from B2_1.

#### B2R_1 F1 propulsion recalibration — equations, cross-checks and accuracy label

The B2_2 model used `T_ab = 100000 * sigma(h)^0.50 * RAM_FACTOR(M)` and a
Geometric-altitude table evaluated with the generator's ISA helper treating
the row altitude directly as geopotential. The audit showed that the flat
`sigma^0.50` AB lapse is the primary cause of the optimistic 10 km transonic
acceleration: at 10 km M1.0 it produced 78.07 kN, +49.5% over the repo-held
ICAS 2008 Fig. 4 central estimate 52.21 kN and +44.8% over the NESC reference
53.93 kN; at 11 km M1.0 it produced 73.31 kN versus ICAS 45.64 kN (+60.6%).
The old low-Mach ram curve had also been flattened to hold the 4.6 km turn
inside an earlier band. B2R_1 replaces that calibration as follows.

**Aligned atmosphere helper.** For a table row at geometric altitude `z`
(guarded in `isa()` to finite `z >= 0` and geopotential `h <= 20,000 m`, covering
all `ENGINE_ALT_M <= 18,000 m` rows):
`h = R_E*z/(R_E + z)` with `R_E = 6356766 m`; `T = 288.15 - 0.0065*h` and
`p = 101325*(T/288.15)^(9.80665/(0.0065*287.05287))` for `h <= 11000 m`;
above 11 km the isothermal layer is `T = 216.65 K` and
`p = p(11 km)*exp(-9.80665*(h-11000)/(287.05287*216.65))`; then
`rho = p/(287.05287*T)` and `sigma_geom(z) = rho(z)/rho(0)`. This matches
`SimCore.AtmosphereService`'s geometric-to-geopotential conversion for the
same still-air ISA, removing the small table-lookup altitude mismatch: the
old helper's density was low by about 0.19% at 10 km, 0.24% at 11 km and
0.58% at 15.24 km. The B1 table grid and SI units are preserved.

**Revised equations (all `engineering_estimate_calibrated`; SLS anchors remain
`user_supplied_public_spec`).**

- AB max: `T_ab(z,M) = 100000 * sigma_geom(z)^0.80 * RAM_FACTOR(M)` N.
- Dry MIL: `T_mil(z,M) = 61000 * sigma_geom(z)^0.80 * RAM_FACTOR(M) *
  MIL_RAM_BOOST(M)` N.
- Dry idle: `T_idle(z,M) = 0.055 * 61000 * sigma_geom(z)^0.80 * RAM_FACTOR(M)`
  N (without `MIL_RAM_BOOST`; see above).
- TSFC forms unchanged (above), evaluated with `sigma_geom(z)`.
- Effective density-lapse exponent is 0.80 for both regimes: the
  SL-to-10 km thrust ratio is 0.4195 (ICAS 0.4119, NESC 0.4198) and the
  SL-to-11 km ratio is 0.3794 (ICAS 0.3600, NESC 0.3648). The flat
  `sigma^0.50` AB behavior is gone.
- `RAM_FACTOR` and `MIL_RAM_BOOST` are the 15/17-knot lists above. The
  subsonic/transonic part of `RAM_FACTOR` approximates the ICAS/NESC M1.0
  altitude trend; the supersonic rise is rebalanced so the approved 11 km
  top-speed band is retained under the steeper lapse. `MIL_RAM_BOOST` is a
  dry-only transonic boost that keeps 10 km level trim on the dry branch; it
  is not an AB thrust or top-speed adjustment. `mach_ac_shift` and
  `mach_wave_drag` are unchanged from B2_2.
- The high-Mach trade-off is explicit: on the unchanged drag polar, keeping
  the 11 km full-AB top speed inside M1.90-2.05 requires
  `RAM_FACTOR(M1.8-2.0)` of roughly 1.98-2.16, about 7-13% above the
  RAM values implied by the provisional ICAS 30,000-40,000 ft points
  (about 1.84-1.91). Using those ICAS-implied high-Mach values would give an
  11 km top speed of about Mach 1.80, outside the approved band. The chosen
  high-Mach ram curve is therefore an authored estimate constrained by the
  top-speed band, not an ICAS/NESC fit.

**M1.0 installed AB thrust cross-check (kN; model from the committed generated
table, references from the git-ignored repo-held archive).** ICAS values are
coarse visual estimates from ICAS 2008 Fig. 4 with a subjective ±1,000 lbf
(4.45 kN) reading allowance; NESC values are its reference-deck maximum
thrust converted from lbf.

| Altitude ft | Altitude m | Model T_ab(M1.0) | ICAS central | Model - ICAS (ratio) | NESC reference | Model - NESC (ratio) |
| ---: | ---: | ---: | ---: | ---: | ---: | ---: |
| 0 | 0 | 125.00 | 126.77 | -1.77 (0.986) | 128.49 | -3.49 (0.973) |
| 10,000 | 3,048 | 98.11 | 104.53 | -6.42 (0.939) | 103.73 | -5.62 (0.946) |
| 20,000 | 6,096 | 75.61 | 80.07 | -4.46 (0.944) | 81.40 | -5.79 (0.929) |
| 30,000 | 9,144 | 57.02 | 57.83 | -0.81 (0.986) | 59.98 | -2.96 (0.951) |
| 40,000 | 12,192 | 40.95 | 37.81 | +3.14 (1.083) | 38.44 | +2.51 (1.065) |
| 10,000 (32,808 ft) | 10,000 | **52.43** | **52.21** | +0.22 (1.004) | **53.93** | -1.50 (0.972) |
| 11,000 (36,089 ft) | 11,000 | **47.43** | **45.64** | +1.79 (1.039) | **46.87** | +0.56 (1.012) |

At M1.0 every listed model value lies within the ICAS ±1,000 lbf reading
allowance; the 10 km gate value 52.43 kN is inside [46.0, 58.0] kN and within
0.4% of the ICAS central value and -2.8% of NESC. At 11 km the model is +3.9%
above ICAS and +1.2% above NESC (no +60% runaway).

**Other ICAS Fig. 4 points (kN; provisional and not all gated).** Full table
for transparency:

| Altitude m | Mach | Model | ICAS | Model - ICAS (ratio) |
| ---: | ---: | ---: | ---: | ---: |
| 0 | 0.6 | 109.00 | 108.98 | +0.02 (1.000) |
| 0 | 1.2 | 146.00 | 142.34 | +3.66 (1.026) |
| 3,048 | 0.6 | 85.55 | 84.52 | +1.03 (1.012) |
| 3,048 | 1.4 | 125.06 | 129.00 | -3.94 (0.969) |
| 6,096 | 0.6 | 65.93 | 62.28 | +3.65 (1.059) |
| 6,096 | 1.4 | 96.37 | 100.08 | -3.71 (0.963) |
| 6,096 | 1.6 | 107.67 | 106.76 | +0.91 (1.008) |
| 9,144 | 0.6 | 49.72 | 40.03 | +9.69 (1.242) |
| 9,144 | 1.4 | 72.69 | 75.62 | -2.93 (0.961) |
| 9,144 | 1.8 | 90.33 | 84.52 | +5.81 (1.069) |
| 12,192 | 0.6 | 35.71 | 24.47 | +11.24 (1.459) |
| 12,192 | 1.4 | 52.20 | 53.38 | -1.18 (0.978) |
| 12,192 | 1.8 | 64.87 | 60.05 | +4.82 (1.080) |
| 12,192 | 2.0 | 70.77 | 62.28 | +8.49 (1.136) |
| 15,240 | 0.6 | 24.47 | 13.34 | +11.13 (1.835) |
| 15,240 | 1.4 | 35.78 | 28.91 | +6.87 (1.238) |
| 15,240 | 1.8 | 44.46 | 33.36 | +11.10 (1.333) |
| 15,240 | 2.0 | 48.50 | 35.59 | +12.91 (1.363) |

The model is fitted to the M1.0 altitude trend and the approved envelope
bands, not to a full ICAS deck. The remaining excursions are concentrated at
low Mach/high altitude (where ICAS figures are smallest and the visual reading
allowance is proportionally largest) and at high Mach above M1.8 (where ICAS
Fig. 4 is provisional and the top-speed band constrains the calibration). For
example, at 30,000 ft/M1.8 the model is +6.9% over ICAS, at 40,000 ft/M1.8
+8.0%, and at 40,000 ft/M2.0 +13.6%. These are disclosed limitations, not
validated supersonic thrust predictions.

**Resulting static envelope values (B2R_1 solver probe; the B2R_2 runner
reports the same gates).** Sea-level top speed M1.1764 / q 98.16 kPa; 11 km
top speed M1.9826 / TAS 585.19 m/s; 10 km M0.90→1.20 full-AB min Ps 78.56 m/s
at M1.15 and elapsed time 33.17 s; sea-level G-capped ≤9 g sustained turn
20.8766 deg/s (bank-g 7.0021, force Nz 6.5467); 4.6 km G-capped ≤9 g
sustained turn 13.4513 deg/s (bank-g 5.2438, force Nz 4.9520, TAS 208.935 m/s,
Mach 0.6485); 10 km trim knots 0.80-1.25 all dry Trimmed (worst residual
1.53e-12 at M0.80); light-off gap classification 6/6 at 10 km M1.0
(T_mil 31.983 kN, T_min_ab 35.664 kN, T_ab_max 52.431 kN). Dry-MIL sanity
probe: 11 km dry level top speed ~M1.37 and positive dry Ps at 6/7.5/9 km at
M0.90 and M1.0 (e.g. 62.9/17.2, 57.6/23.0 and 50.8/25.1 m/s). The slowest
AB trim probe (4.6 km M0.8 at 7.0 g, requiring 94.565 kN) is no longer
physically attainable with the recalibrated 79.9 kN AB thrust at that point;
B2R_2 moves the AB trim probe to an attainable load factor while keeping the
1e-8 residual limit and both dry/AB branches.

Dry MIL thrust is not fitted to the NESC military deck: the shared AB/dry
`RAM_FACTOR` at M1.0 and the dry-only `MIL_RAM_BOOST` make the model's dry MIL
thrust at M1.0 about 27-47% above the NESC military reference across
0-40,000 ft (for example 76.25 vs 51.96 kN at sea level and 34.4 vs 27.1 kN
at 30,000 ft). The dry deck is sized to keep the 10 km transonic trim knots on
the smooth dry branch (its tightest margins are at M1.15-1.25) and is
sanity-checked only for finite top speed and positive mid-altitude Ps; it is
not a validated dry-thrust deck.

**Accuracy label (explicit, controls all downstream claims).** This is a
calibrated engineering estimate for simulator verification and handling
tuning, **not flight-test validation**. ICAS 2008 Fig. 4 and the NESC
reference deck are **provisional repo-held cross-check references only**:
ICAS is a coarse visual extraction for a Belgian F-16A/B MLU F100 study whose
subvariant equivalence to an early PW-200 is unestablished, its figure is
subsonic-validated only in the paper, and the ±1,000 lbf reading allowance is
subjective rather than an uncertainty interval; NESC is a 20,000 lbf static
research deck limited to Mach ≤1.0. Agreement with them at M1.0 is
corroboration, not proof of a real F-16A value. The revised model does not
establish ±20% accuracy across the flight envelope, is not "spot-on F-16A
Block 10", and is not an F-16 FLCS CAT I model. High-Mach ram recovery is an
engineering estimate calibrated to the approved 11 km top-speed band; no
flight-test or validated supersonic thrust claim is made.

### `thermal_source`

- Template entirely `engineering_estimate_calibrated`: the SimCore generic
  `default_aircraft` preset (nozzle exit area, emissivity, cavity, plume,
  skin, intake and rocket-only fields) plus authored overrides
  `nozzle_exit_area_m2: 0.65`, `nozzle_idle_temperature_k: 480.0`,
  `nozzle_mil_temperature_k: 700.0`, `nozzle_afterburner_temperature_k: 1050.0`.
  `profile: default_aircraft`, `kind: aircraft`, `afterburner_on: false`
  (ignored at runtime because B1 drives dual-regime airframes from post-lag
  engine fractions). Not a measured F-16/F100 IR signature.

### `control` (generic 9 g / -3 g FBW, B2R_4 tuned)

- `actuators` pitch 1.0472 rad/s (60°/s), roll 1.3963 rad/s (80°/s), yaw
  2.0944 rad/s (120°/s); `angle_of_attack` maximum +25°, minimum -8°, knee 0.2,
  gain 8/rad: `sourced_in_repo_daveml_base` (same values and shape as the base
  draft's generic test law). These base values were themselves guessed/tuned
  test settings, not F-16 FLCS laws.
- B2R_4 (2026-12-22, reviewed B2R_3 winner at commit `c1c7aae`) bakes the
  generic-FBW gains selected on the F1 propulsion asset: `damping` pitch
  **2.49 s**, roll **0.35 s**, yaw **1.50 s**; `load_factor` `maximum_lin: 9.0`,
  `minimum_lin: -3.0`, `knee_lin: 0.10`, `proportional_lin: 0.0635`,
  `integral_per_s: 0.3155`: `engineering_estimate_calibrated` (the pitch
  damping, yaw damping and load-factor P/I values are tuned; roll damping and
  the actuator/alpha limits are unchanged from the inherited generic test law).
- The pitch gain shape is unchanged from B2: `gain_schedule` (1000 Pa, 1.0),
  (50000 Pa, 0.35) and the reciprocal exponent-1.0 tail at
  75/100/150/200/250/300 kPa; `lateral_gain_schedule` remains the two-knot
  (1000 Pa, 1.0), (50000 Pa, 0.35) hold at exponent 0.0. B2R_3 confirmed the
  reviewed winner keeps both tail exponents at these authored values.
- Full-stick shaped command targets are approximately +8.976 / -2.976 g
  because the tanh knee keeps a 0.10 g soft margin inside the nominal limits.
- The whole law is explicitly generic FBW, not measured FLCS CAT I. B2R_4
  bakes the reviewed winning estimates into the out-of-tree asset only; it does
  not promote them into `configs/` or claim flight-test validation.

## Inherited provenance record (verbatim, unchanged)

The following two files are reproduced verbatim from the B2 base commit
`3e3afdcbba69178a5bd48d83d9f111f05d90a921` to record the exact origin and
licensing/caveat notes the user required B2_1 to carry forward. Their statements
remain controlling: the base draft is approximate research/test material, not a
calibrated F-16A; no source archive is committed; redistribution/licence status
is unresolved; NASA TP-1538 and NASA TM-2003-212145 were not read.

### `calibration/f16a/SOURCES.md` (verbatim)

~~~~markdown
# F-16A reference: source manifest and provenance

Read 2026-12-14. No data file is committed. All values come from research simulation models, not flight test.

## Manifest

| Source | State | Licence seen |
| --- | --- | --- |
| [NESC bodies page](https://nescacademy.nasa.gov/flightsim/2015/bodies) | Read through a page-fetch tool | None |
| [NESC check-case page](https://nescacademy.nasa.gov/flightsim/2015) | Read through a page-fetch tool. Lists F-16 cases 11, 12, 13.1–13.4, 15 and 16 | None |
| [F16_package.zip](https://nescacademy.nasa.gov/workshop/FlightSim/2015/models/F16_package.zip) (1,473,876 bytes) | **Not downloaded** | Not seen |
| NESC case datasets, such as [Atmos_11](https://nescacademy.nasa.gov/src/flightsim/Datasets/Atmos_11_TrimCheckSubsonicF16.zip) (1,073,945 bytes) | **Not downloaded** | Not seen |
| [DAVE-ML F-16 aerodynamics page](https://www.daveml.org/examples/F16_aero.html) | Read: table structure and ranges, no values | None |
| [NASA SimuPy Flight](https://github.com/nasa/simupy-flight) | Repository front page read | NASA Open Source Agreement 1.3 |
| [Russell, Non-linear F-16 Simulation, 1.0, 2003](https://dept.aem.umn.edu/~./faculty/balas/darpa_sec/software/F16Manual.pdf), University of Minnesota | Read pages rendered as images. Aero table files are not in it | None seen |
| [NASA TP-1538](https://ntrs.nasa.gov/citations/19800005879), 1979 | **Not read**: fetch timed out | — |
| [NASA TM-2003-212145](https://ntrs.nasa.gov/citations/20030013626) | **Not read**: fetch timed out, download refused (403) | — |

## Configurations, not to be mixed

| Configuration | Aerodynamics | Mass, CG | Notes |
| --- | --- | --- | --- |
| **NESC** (this reference) | Not confirmed. The DAVE-ML example is Morelli's adaptation of Stevens and Lewis, alpha -10° to 45°, no Mach | 637.26 slug, 25% MAC | Aero reference CG 35% MAC in the DAVE-ML example |
| UMN low fidelity | Stevens and Lewis, alpha -10° to 45° | 636.94 slug, 30% MAC in the code | Source of the one trim point |
| UMN high fidelity | NASA TP-1538 Table III with leading edge flap, alpha -20° to 90° | as above | Not used |

## Parameter provenance

| Quantity | Value | Source | In the draft |
| --- | --- | --- | --- |
| Mass | 637.26 slug = 9,300 kg | NESC | yes |
| Ixx, Iyy, Izz | 9,496 / 55,814 / 63,100 slug·ft² = 12,874.8 / 75,673.6 / 85,552.1 kg·m² | NESC; UMN code agrees | yes |
| Izx | 982 slug·ft² = 1,331 kg·m² | NESC; UMN code agrees | yes |
| Area, span, MAC | 300 ft², 30 ft, 11.32 ft = 27.87 m², 9.14 m, 3.45 m | NESC (the page prints the span unit as ft²) | no whole-aircraft key |
| CG | 25% MAC | NESC | no MAC datum in the schema |
| Surface limits | elevator ±25°, aileron ±21.5°, rudder ±30° | UMN. DAVE-ML elevator table spans ±24° | no: other configuration, needs stations |
| Actuators | lag 0.0495 s; 60 / 80 / 120 °/s elevator, aileron, rudder | UMN | no: other configuration |
| Thrust | input limited to 1,000–19,000 lbf, 10,000 lbf/s | UMN. This is a saturation limit, not an engine model | no |
| Engine tables | unknown | NESC package, not downloaded | no |
| Aerodynamic tables | unknown values | NESC package, not downloaded | no |

## Update for the approximate test fixture — 2026-12-21

The manifest above records the rejected mass/inertia-only NASA reference draft. It remains unchanged. The separate [approximate F-16 subsonic test fixture](TEST_AIRFRAME.md) now uses supplemental public research data under the git-ignored `calibration/reference/` directory.

On 2026-12-21 the official DAVE-ML [F-16 aero source](https://www.daveml.org/examples/F16_aero.dml) and the [NESC F-16 package](https://nescacademy.nasa.gov/workshop/FlightSim/2015/models/F16_package.zip) were fetched to a temporary directory for verification. Their claims to be licence-reviewed or committed are still false; the archives remain external. The test fixture's sources, guesses and limits are itemized in [TEST_AIRFRAME.md](TEST_AIRFRAME.md), not in the draft's table above.
~~~~

### `calibration/f16a/TEST_AIRFRAME.md` (verbatim)

~~~~markdown
# Approximate F-16 subsonic test airframe

Status: current

[f16-test-airframe.yaml](../../configs/f16-test-airframe.yaml) is a **draft, approximate research/test fixture**, not a calibrated F-16A and not a production flight model. It is separate from the rejected mass/inertia-only [NASA reference draft](f16a_nasa_reference.yaml), which remains unchanged. The synthetic airframe is still the only airframe with a production-style role elsewhere in the repository.

## What the fixture contains

| Block | Content | Provenance |
| --- | --- | --- |
| Mass and inertia | 9,300 kg; Ixx 12,874.8, Iyy 75,673.6, Izz 85,552.1, Ixz 1,331.4 kg m2 | NESC F-16 reference values already recorded in [reference.json](reference.json). Fixed mass/inertia; no fuel, stores or gear model. |
| Reference geometry and CG | Area 27.870912 m2, span 9.144 m, MAC 3.450336 m; actual CG 25% MAC | NESC 300 ft2, 30 ft and 11.32 ft converted to SI. |
| Moments | Tables about the DAVE-ML 35%-MAC aerodynamic reference; `moment_reference.x_m=-0.3450336` m from the 25%-MAC CG | SimCore moves the MRC moments to the CG once. Table Cm/Cn values contain no CG correction. |
| Subsonic aerodynamics | 22 terms over all six coefficients CX, CY, CZ, Cl, Cm, Cn: static tables, damping, elevator, aileron and rudder effects | All 18 DAVE-ML Mod K tables from Bruce Jackson's *F-16 Subsonic Aerodynamics Model (a la Garza)*, transcribed in the supplemental CSVs. |
| Propulsion | NESC maximum-power deck, six Mach knots 0-1 and six altitude knots 0-50,000 ft; static maximum 20,000 lbf = 89,964.4323 N; 0.5 s spool lag | Thrust deck from NESC `F16_prop.py` / `propulsion_nesc_reference.csv`. Spool lag is guessed. One maximum-power table with linear throttle only. |
| Control | Generic SimCore FBW; DAVE travel limits roll 20, pitch 24, yaw 30 deg | Gains, damping and limiter values are tuned guesses, not F-16 FLCS laws or production gain schedules. |

The generator is [build_test_airframe.py](build_test_airframe.py). It reads the ignored supplemental CSVs under `calibration/reference/F16_reference_additional_data/`; those files are external research material and are not committed. Running `python calibration/f16a/build_test_airframe.py` rewrites the committed YAML deterministically.

During this slice the public [DAVE-ML source](https://www.daveml.org/examples/F16_aero.dml) (206,643 bytes) and [NESC F-16 package](https://nescacademy.nasa.gov/workshop/FlightSim/2015/models/F16_package.zip) (1,473,876 bytes) were fetched to a temporary directory for checking. All 18 transcribed arrays matched the DAVE-ML tables exactly before conversion. Neither source archive is committed; redistribution/licence status is unresolved. The F-16C TP-3355 wind-tunnel digitizations and provisional NASA CR-158922 F-16A traces are not inputs.

## Explicit approximations and estimates

- **CZ normal-force incidence factor:** DAVE-ML evaluates `CZ0(alpha) * (1 - (beta_rad)^2)`, which is not a multilinear table. The fixture samples it every 0.5 deg of beta from -30 to 30 deg and interpolates linearly. All other table values use source breakpoints. The 14 in-limit DAVE-ML static check shots agree within 3e-5 in CZ and 2e-5 in the other coefficients; most of that tolerance is the CZ sampling error.
- **Engine lag:** `thrust_lag_s: 0.5` is guessed. Idle and military/intermediate power, fuel flow, afterburner light-up, inlet effects and Mach above 1 are not modelled. Only the maximum column is used.
- **Actuators:** slew rates 1.0472 pitch, 1.3963 roll and 2.0944 yaw rad/s are rounded from the UMN low-fidelity research model, not the DAVE-ML data. First-order actuator lag is omitted. Surface travel is the DAVE-ML normalization/table limit, not a claim about a production Block 10 aircraft.
- **Generic FBW:** damping pitch 2.4 s, roll 0.35 s, yaw 1.2 s; load-factor maximum 4, minimum -1, knee 0.5, proportional 0.18, integral 0.8 per second; angle-of-attack maximum 25 deg, minimum -8 deg, knee 0.2, gain 8 per rad. These were tuned in direct closed-loop SimCore flights for this fixture only. The original low-dynamic-pressure schedule knots (1,000 Pa, 1.0) and (50,000 Pa, 0.35) remain anchored. Track A's pitch gain schedule adds knots at 75, 100, 150, 200, 250 and 300 kPa following `multiplier = 0.35 * 50000 / q`; the generic table holds the last value above 300 kPa. Because that single gain also scaled roll/yaw damping, the reciprocal tail reduced lateral damping above 50 kPa. The fixture now opts into optional `lateral_gain_schedule` `[(1,000 Pa, 1.0), (50,000 Pa, 0.35)]`, so roll and yaw damping hold the original 0.35 above 50 kPa while pitch damping and load-factor proportional/integral action use the reciprocal tail. This is a tuned generic test-law separation, not an F-16 FLCS schedule or supersonic-airframe validation; engine code, flight-control modes, actuators and aero data are unchanged.
- **Mass model:** fixed at the NESC reference values. No fuel burn, fuel-dependent inertia/CG, stores, leading/trailing-edge flaps, landing gear or ground effect.
- **Mach dependence:** the DAVE-ML aero model is low-speed and Mach-independent. The NESC thrust table extends to Mach 1, but that does not make the aerodynamic or control model valid there. This is not a transonic/supersonic, high-alpha departure or utility/performance validation.

## Declared ranges and what was exercised

The aerodynamic declaration is alpha -10 to 30 deg, beta -30 to 30 deg, with roll/pitch/yaw travel 20/24/30 deg. The FBW separately shapes commands with its 4/-1 g nominal load-factor law and 25/-8 deg incidence limiter. Those limits shape commands; they are not structural or departure guarantees.

The focused tests exercise sampled points, not every state in a flight envelope:

- Hands-off FBW from 1,000 m at 150 m/s and 130 m/s, 3,000 m at 180 m/s, and 8,000 m at 200 m/s settled near 1 g with no aerodynamic flag. These are slow initial points from which positive throttle accelerates the aircraft.
- At 3,000 m and 200 m/s, a 0.5 s full nose-up input reached 3.747 g, a 17.4 deg/s peak pitch rate and alpha 0.00 to 7.19 deg; a 0.25 s full nose-down input reached a minimum of -0.029 g with alpha -0.57 to 1.46 deg. Both runs ended at 1.004 g with pitch rate magnitude below 0.1 deg/s.
- At 3,000 m and 200 m/s, a 0.5 s full roll input reached a 129.2 deg/s roll-rate peak and 65.9 deg bank; releasing the stick left 0.39 deg/s residual roll rate and the generic FBW held 63.7 deg bank rather than auto-levelling. At 3,000 m and 180 m/s, a 0.6 stick-unit yaw doublet reached 6.35 deg sideslip, 24.9 deg/s yaw rate and 8.8 deg bank through coupling; it damped to 1.27 deg sideslip, 0.04 deg/s yaw rate and 1.005 g by the end of the 8 s run.
- `PerformanceSolver.Climb` at 1,000/3,000/6,000/8,000 m and 150/180/200/230 m/s, and banked turns at 3,000 m/180 m/s at 1.5 and 2 g and 6,000 m/200 m/s at 1.5 g, returned finite trimmed states with no aerodynamic lookup flags and alpha inside the declared range.
- [F16HighQScheduleTests.cs](../../SimTests/F16HighQScheduleTests.cs) adds 24 cases. Eight forced high-q runs hold full nose-up stick and full throttle for 20 s at sea-level Mach 1.6, 1.8 and 2.0 (initial q 181.6, 229.8 and 283.7 kPa) and 3 km Mach 2.0 (196.3 kPa), each from an untrimmed level start and from a `PerformanceSolver.Turning` trim seed. All were finite with no aero-range flag. Trimmed starts peaked at or below the 3.88 g shaped command; untrimmed starts had only the initial alpha=0 launch load (5.55-8.67 g) before the corrective response. During 10-20 s all eight stayed within 3.83-3.87 g with pitch-rate magnitude at most about 4.1 deg/s; the final 5 s span was at most 0.016 g, the last excursion outside the commanded band ended before 1.0 s, and elevator sign reversals were zero (trimmed) or one (untrimmed). These q values and the Mach-independent aero are outside the fixture's validated low-speed basis; the test is software robustness only.
- Sixteen sea-level step/reversal cases check that the extension does not make the ordinary low-altitude stick response sluggish. The band is Mach 0.9-1.2 at initial q 57.5-102.1 kPa; its upper end crosses Mach 1 numerically but remains on this fixture's Mach-independent aero and is not a supersonic validation. From 3.88 g commanded, trimmed full-up pulls peaked at 3.89-4.01 g, crossed 3.5 g in 0.25-0.34 s and overshot by at most 3.33%. Full-up from untrimmed level crossed 3.5 g in 0.53-0.66 s. Full nose-down stick for 0.5 or 1.0 s followed by full nose-up peaked at 3.89-4.12 g (overshoot 0.37-6.30%) with one elevator sign reversal; the unscheduled version reached 4.67-4.77 g (20-23% overshoot) at Mach 1.2. All sixteen cases remained finite, unflagged and settled within the +/-0.25 g band before 1.5 s. These are bounded regression checks, not MIL-STD handling-qualities certification.
- [F16LateralDampingTests.cs](../../SimTests/F16LateralDampingTests.cs) adds six cases: 24 full-throttle roll pulses (stick +1 for 0.5 s after 1 s) and 24 yaw doublets (+/-0.6 for 0.5 s each after 1 s), each sampled at 0, 3 and 9 km and Mach 0.6-2.0 in 0.2 steps, compared against reconstructed parent `59f10da` and promoted `913a7c8` control laws. Fourteen roll and fourteen yaw cases start above 50 kPa. Candidate roll peaks were 0.934-0.999 times parent and 5.0-59.5% below promoted (at least 10% below for every case starting at or above 65 kPa). Candidate yaw peak sideslip was within +3.1% of parent and 3.3-32.9% below promoted; coupled peak roll was within +0.8% of parent and 6.9-71.6% below promoted. Roll release to 5% of peak and the one-second roll residual were at least as good as parent within a 0.02 s / 0.0005 tolerance; yaw-rate and sideslip 5% exit times were within 0.02 s of parent. Final high-q roll rates were at most 0.12 deg/s, and yaw-doublet finals at most 0.02 deg/s yaw, 0.002 deg sideslip and 0.02 deg/s coupled roll. Candidate high-q coupled g reached -4.03 g to +8.67 g at sea-level Mach 2.0; this is still large and is a roll-coupled measurement of the draft model, not a structural-load clearance. Parent and promoted were compared on the same runs, and all 144 trajectories were finite with no aerodynamic flag. Four pure-pitch probes were also bounded tightly against promoted; lateral damping can perturb roundoff-level lateral rates (at most 0.00077 rad/s) but not the pitch law. These are bounded software-robustness comparisons, not handling-qualities or envelope certification.

## Diagnostic limits

The broad SimCli `performance` sweep is not an acceptance target. At full throttle the NESC maximum deck and the low-speed DAVE drag model are not a matched production propulsion/airframe pair: the CLI reports very optimistic climb and level-speed values, a low diagnostic ceiling, and some points with `out-of-range=Alpha` when it searches outside the declared aero range. Those values must not be quoted as F-16 performance. The `roll` CLI value (about 176 deg/s average, 267 deg/s peak at 3,000 m and 180 m/s TAS in the final check) is likewise a generic-FBW test response, not a production F-16 roll-rate claim. The `em` sweep happened to remain inside the declared alpha range for its sampled rows through 300 m/s, but rows above the intended low-speed test box are outside the model's aerodynamic basis and are not validation evidence.

## Checks

- `dotnet run --project SimCli -c Release -- verify-configs configs` baked the fixture: `atmospheres=1 terrains=1 config-set-hash=0x9e3ec49cd3871533 airframes=4`. Track A's pre-change hash was `0x8e492f2670a6bc3c` and its promoted hash was `0xc70e8823db1bb9a4`; the current change is F-16's optional section 28 lateral schedule. The other three airframe packs and all non-F-16 config bytes are unchanged.
- [F16TestAirframeTests.cs](../../SimTests/F16TestAirframeTests.cs) contains 26 focused cases: provenance/mass/geometry/control block assertions, the NESC deck values, 14 DAVE-ML in-limit static check shots (including the single CG transfer), a right-roll aileron-authority check, four hands-off flights, pull/push, full roll, yaw doublet and performance trim/turn diagnostics. All 26 passed in the final focused run, as did the 24 new high-q/authority cases.
- [PHASE_F16_TEST_AIRFRAME.md](../../Docs/Handoffs/PHASE_F16_TEST_AIRFRAME.md) records the candidate, gate results and residual limitations.
- [F16_HIGH_Q_SCHEDULE_REMEDIATION.md](../../Docs/Handoffs/F16_HIGH_Q_SCHEDULE_REMEDIATION.md) records the approved Track A scope, before/after measurements, failed alternatives and residual limits of the gain-schedule extension.
- [F16_LATERAL_DAMPING_REMEDIATION.md](../../Docs/Handoffs/F16_LATERAL_DAMPING_REMEDIATION.md) records the lateral-damping regression evidence, axis-specific schedule design, full baseline metrics, rejected alternatives and residual limits.
~~~~

### Supplemental archive note (inherited)

The git-ignored `calibration/reference/F16_reference_additional_data/README.md`
(not committed) records that public accessibility does not establish
redistribution permission; the DAVE-ML document records copyright on the
underlying Morelli MATLAB work; NASA SimuPy Flight's NASA Open Source Agreement
1.3 does not automatically resolve independently sourced tables; and the archive
should remain external research material until licensing is verified. B2 does
not copy, redistribute or newly rely on that archive: the generator reads only
the already-committed base YAML. The F-16C TP-3355 digitizations and provisional
NASA CR-158922 F-16A traces remain unused. This is consistent with, not an
exception to, the unresolved redistribution/licence status recorded in
`TEST_AIRFRAME.md`; it raises no undocumented licensing constraint beyond the
inherited caveats.

## Limits of this profile

- This is a calibrated engineering estimate for simulator verification and
  handling tuning, not a source-cited F-16A aerodynamic/propulsion dataset and
  not flight-test validation. The only inherited primary-derived data are the
  approximate subsonic DAVE-ML tables and NESC research mass/geometry values;
  all supersonic/transonic and off-design additions are estimates.
- The B2R_1 propulsion recalibration is an authored estimate shaped to the
  approved envelope bands and the provisional ICAS/NESC M1.0 altitude trend;
  it is not a validated F100-PW-200 deck. High-Mach thrust/RAM behavior above
  M1.2 is constrained mainly by the 11 km top-speed band, not by a complete
  flight-test or ICAS supersonic dataset. No ±20% flight-test validation,
  "spot-on Block 10" or "F-16 FLCS CAT I" claim is made.
- No claim is made for measured FLCS CAT I, real F-16 turn rates, real F100
  thrust/TSFC, measured IR signatures, structural limits, stores, departure
  recovery, spin, inlet instability, aeroelasticity or fatigue.
- Single internal tank only; fixed 25% MAC CG; no multi-tank transfer, stores or
  landing gear. The pinned C_L^2 wave-drag and C0 Mach tables are calibration
  approximations, not wind-tunnel fits.
- Promotion into `configs/` and any `ConfigSetHash`/EO/IR RNG seed consequences
  are deferred to a separate objective after B2 verification.
