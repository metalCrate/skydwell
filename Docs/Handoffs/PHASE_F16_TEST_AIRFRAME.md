# Approximate F-16 subsonic test airframe handoff

Status: historical for implementation candidate `168a8755fe995983ad0c606658c297113d67bed0` and docs baseline `01fb795c068ea3b1d6ae814c14452aa9fa7fbbc0`. The original tuned two-knot FBW schedule described below was extended above 50 kPa by [F16_HIGH_Q_SCHEDULE_REMEDIATION.md](F16_HIGH_Q_SCHEDULE_REMEDIATION.md); the original aero, propulsion and low-q knots remain unchanged.

## Objective and scope

Implemented the user-approved Moldarium objective `f16-test-airframe` (registered event #1553, approval #1554; session `f16-test-airframe`). Work was tracked in batches #1556 scope/provenance, #1557 mass/inertia/geometry, #1558 aerodynamics, #1559 propulsion, #1560 control and #1561 validation/limits.

Implementation candidate: `168a8755fe995983ad0c606658c297113d67bed0` (`Add approximate F-16 subsonic test airframe`). A following docs-only commit contains this handoff and records the final measured flight numbers in [TEST_AIRFRAME.md](../../calibration/f16a/TEST_AIRFRAME.md). No commit was pushed.

The deliverable is a **draft approximate subsonic test fixture**, not a calibrated F-16A and not a production flight model. The rejected mass/inertia-only draft under [calibration/f16a](../../calibration/f16a/f16a_nasa_reference.yaml) is unchanged. No `SimCore/` or `SimCli/` source, binary schema, replay kernel, radar asset or unrelated airframe changed. The synthetic airframe remains the only production-style airframe under `configs/`; the new test fixture is a fourth airframe asset.

## What changed

- [configs/f16-test-airframe.yaml](../../configs/f16-test-airframe.yaml): generated draft table airframe with explicit approximate/test warnings, sourced NESC draft mass and inertias, published area/span/MAC, a 35%-MAC moment reference against the 25%-MAC CG, 22 table-aero terms, the NESC maximum-power deck, and tuned generic FBW.
- [calibration/f16a/build_test_airframe.py](../../calibration/f16a/build_test_airframe.py): deterministic generator from the supplemental DAVE-ML/NESC CSVs. It requires the git-ignored `calibration/reference/F16_reference_additional_data/` inputs; the generated YAML is committed and self-contained.
- [calibration/f16a/TEST_AIRFRAME.md](../../calibration/f16a/TEST_AIRFRAME.md): sources, every approximation/guess, declared ranges, sampled validation results and diagnostics that are not F-16 performance claims.
- [calibration/f16a/SOURCES.md](../../calibration/f16a/SOURCES.md), [TARGETS.md](../../calibration/f16a/TARGETS.md), [SOLVER_GAPS.md](../../calibration/f16a/SOLVER_GAPS.md): dated notes separating the new test fixture from the historical rejected draft and correcting the stale statement that table aero was unimplemented.
- [SimTests/F16TestAirframeTests.cs](../../SimTests/F16TestAirframeTests.cs): 26 focused acceptance cases.
- [SimTests/ReferenceConfigTests.cs](../../SimTests/ReferenceConfigTests.cs) and [SimTests/SensorConfigTests.cs](../../SimTests/SensorConfigTests.cs): expected config-set hash and airframe inventory updated for the new asset.

## Data and approximations

The supplemental directory is external research material ignored by Git; licence/distribution status is still unresolved. During this slice the official [DAVE-ML Mod K source](https://www.daveml.org/examples/F16_aero.dml) (206,643 bytes) and [NASA NESC package](https://nescacademy.nasa.gov/workshop/FlightSim/2015/models/F16_package.zip) (1,473,876 bytes) were fetched to a temporary directory solely to check provenance. All 18 transcribed DAVE-ML arrays matched the downloaded source exactly before conversion. No archives were committed. The F-16C TP-3355 wind-tunnel digitizations and provisional NASA CR-158922 F-16A traces were not used.

- **Mass/inertia/geometry:** NESC 9,300 kg; Ixx/Iyy/Izz/Ixz 12,874.8 / 75,673.6 / 85,552.1 / 1,331.4 kg m2; area 27.870912 m2, span 9.144 m, chord 3.450336 m. Actual CG 25% MAC, aerodynamic MRC 35% MAC, offset `x_m=-0.3450336` m. Mass, inertia and CG are fixed; there is no fuel, gear or store model.
- **Aero:** all 18 DAVE-ML subsonic tables are converted to CX/CY/CZ/Cl/Cm/Cn terms with solver stick-sign inversion for elevator, aileron and rudder. Static Cl0/Cn0 use their source signed-beta knots with odd extension. Damping terms use nondimensional solver rates. Raw moments stay at the 35%-MAC MRC and SimCore performs the CG transfer once. The only functional approximation is CZ's `CZ0(alpha)*(1-beta_rad^2)` factor, sampled on a half-degree beta grid and interpolated multilinearly.
- **Propulsion:** NESC `T_MAX` only, six Mach knots 0-1 and six altitude knots 0-50,000 ft; maximum static thrust 20,000 lbf = 89,964.4323 N; multipliers normalized to that exact pound-force value. First-order lag 0.5 s is guessed. Linear throttle, no idle/military/intermediate power, no detailed fuel flow or Mach > 1.
- **Generic FBW guesses, finally tuned:** damping pitch 2.4 s, roll 0.35 s, yaw 1.2 s; dynamic-pressure schedule (1,000 Pa, 1.0) to (50,000 Pa, 0.35); load-factor law max 4, min -1, knee 0.5, proportional 0.18, integral 0.8/s; AoA limiter max 25 deg, min -8 deg, knee 0.2, gain 8/rad. Actuator slew rates 1.0472/1.3963/2.0944 rad/s pitch/roll/yaw are rounded from the UMN low-fidelity research model; first-order actuator lag is omitted. Surface travel roll 20, pitch 24, yaw 30 deg is the DAVE-ML table/normalization limit. These are not F-16 FLCS laws, structural limits or production gains.

## Verification evidence

All commands were run from the repository root on Windows, 2026-12-21, with temporary files directed below the ignored `artifacts/` directory. The VSTest host abort path was avoided by using the project's custom runner as AGENTS.md permits.

| Check | Result |
| --- | --- |
| `dotnet format --verify-no-changes --no-restore` | Exit 0. |
| `dotnet build -c Release --no-restore` | Exit 0; 0 warnings, 0 errors. |
| `dotnet SimTests/bin/Release/net8.0/Skydwell.XunitRunner.dll SimTests/bin/Release/net8.0/SimTests.dll F16TestAirframeTests` | Exit 0; selected 26, passed 26, failed 0, skipped 0. |
| Full standard suite via the same runner without filter | Exit 0; total 1086, passed 1082, failed 0, skipped 4. The four skips are the existing local-CSV reference tests requiring `SKYDWELL_REFERENCE_ROOT`; no new test is skipped. |
| `dotnet build SimTests/SimTests.csproj -c Release -p:SimInvariants=true --no-restore` then full runner | Exit 0; 0 warnings/errors; total 1092, passed 1088, failed 0, skipped 4. |
| Normal Release rebuild afterward | Exit 0; 0 warnings/errors. |
| `SimCli verify-configs configs` / `bake-configs configs artifacts/f16-test-packs` | Exit 0; `atmospheres=1 terrains=1 config-set-hash=0x8e492f2670a6bc3c airframes=4`. |

No SimCore/SimCli code changed, so the existing allocation, replay-hash, RNG-vector and scratch-isolation gates in the full suites are the applicable regression evidence. This slice adds no claim that its new generic-FBW flight is allocation-free beyond the already tested SimCore kernel.

### Focused acceptance coverage

- Metadata/provenance and estimated-value labels; fixed NESC mass/inertia/geometry; declared alpha/beta/surface limits; no fuel.
- All 36 NESC maximum-power knots against the source lbf deck, static-thrust consistency and a mid-cell bilinear interpolation check.
- All generic FBW values and schedule pinned.
- 14 in-limit DAVE-ML static shots: nominal, both sideslip signs, roll/pitch/yaw rate signs, elevator signs, rudder signs and skewed multi-axis rates/controls. Outputs are checked at the fixture's 25%-MAC CG, including the single MRC-to-CG transfer. Tolerance is 2e-5 for general coefficients and 3e-5 for CZ because of the documented half-degree sampling. The two published +/-24.1 deg aileron check shots lie outside the fixture's declared 20 deg aileron travel and are intentionally excluded; a separate +/-20 deg right/left roll-authority check is included.
- Direct closed-loop SimCore flights with no aerodynamic out-of-range flags and finite states: four hands-off starts at 1,000/3,000/8,000 m and 130-200 m/s settling near 1 g; full pull and push; full roll pulse; yaw doublet.
- Final measured responses: full pull peaked at 3.747 g, 17.4 deg/s pitch rate and 7.19 deg alpha; full push briefly reached -0.029 g and -0.57 deg alpha; both ended at 1.004 g. Full roll peaked at 129.2 deg/s and 65.9 deg bank, ending with 0.39 deg/s residual rate at 63.7 deg bank because generic FBW does not auto-level. The yaw doublet reached 6.35 deg sideslip, 24.9 deg/s yaw rate and 8.8 deg bank, damping to 1.27 deg sideslip, 0.04 deg/s yaw rate and 1.005 g at 8 s.
- `PerformanceSolver` found 16 sampled climb/trim points and three banked turns inside declared alpha/beta and with no lookup flags.

### CLI diagnostics that are not acceptance evidence

The broad `SimCli performance` and `roll` tools exercise the generic FBW or solver beyond the fixture's claimed low-speed basis. Final diagnostic output included an optimistic `best-climb-mps` around 297 m/s, very high level speed and diagnostic ceiling around 2,710 m, `roll` average 175.6 deg/s and peak 267.2 deg/s at 3,000 m / 180 m/s TAS / 1.5 g, and some `out-of-range=Alpha` points where the search left the declared range. The `em` sweep at 3,000 m had no range flag in its sampled rows, but many rows exceed the intended low-speed Mach/alpha box. These are documented as limitations in TEST_AIRFRAME.md and must not be presented as F-16 performance.

## Residual limitations and independent review

The fixture is suitable for software/integration flight tests of a table airframe with a generic controller, not for F-16 handling-qualities, performance, operational-envelope or safety claims. Its largest modelling limitations are the guessed spool lag and FBW gains, fixed mass/CG, maximum-power-only linear engine, no actuator lag, Mach-independent low-speed aero, CZ sampling approximation, and generic bank-hold behavior. The underlying external data's redistribution rights are not resolved.

This handoff reports the author's implementation and checks only. It is not independent sign-off. No review request has yet been opened for these batches; only an independent reviewer may approve or verify them. The user verifies each `batch_complete` result separately.
