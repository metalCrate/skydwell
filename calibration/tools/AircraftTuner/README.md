# AircraftTuner

`AircraftTuner` is a standalone offline aircraft control-tuning and handling-evaluation harness under `calibration/tools/`. It builds candidate control assets in memory, flies deterministic handling protocols through `SimCore`, applies lexicographic hard gates, searches a small set of bounded anchored shape parameters, and writes reports for human review. It never edits `configs/`, never promotes a gain, and is not referenced by production projects or `SimTests`.

The first profile is the approximate F-16 subsonic research/test fixture. A minimal synthetic generic-FBW trainer profile uses the same engine, adapter, gates, search and reports. The `f16a-supersonic` profile points the same engine at the Track B2 derived generic-FBW 9g/-3g supersonic fighter airframe and adds true aerodynamic control-power corners plus direct pitch-authority and load-factor parameters. All thresholds are test-side engineering limits declared in the specs; they are not MIL-STD, structural, gain/phase-margin, store, CG or production F-16 claims, and the supersonic aerodynamic tables are engineering estimates rather than validated production data.

For the architecture and design rationale see [the aircraft tuning harness design](../../../Docs/design/AIRCRAFT_TUNING_HARNESS.md). The shared calibration conventions are in [Offline calibration tools](../../../Docs/CALIBRATION_TOOLS.md) and [calibration/tools/README.md](../README.md).

## Quick start

Run from the repository root with the .NET 8 SDK:

```text
dotnet build calibration/tools/AircraftTuner/AircraftTuner.csproj -c Release -m:1 -nodeReuse:false
dotnet build calibration/tools/AircraftTuner.Tests/AircraftTuner.Tests.csproj -c Release -m:1 -nodeReuse:false
dotnet SimTests/bin/Release/net8.0/Skydwell.XunitRunner.dll calibration/tools/AircraftTuner.Tests/bin/Release/net8.0/AircraftTuner.Tests.dll

dotnet calibration/tools/AircraftTuner/bin/Release/net8.0/AircraftTuner.dll validate-spec calibration/tools/AircraftTuner/Samples/f16-generic-fbw.tune.yaml
dotnet calibration/tools/AircraftTuner/bin/Release/net8.0/AircraftTuner.dll eval calibration/tools/AircraftTuner/Samples/f16-generic-fbw.tune.yaml
dotnet calibration/tools/AircraftTuner/bin/Release/net8.0/AircraftTuner.dll tune calibration/tools/AircraftTuner/Samples/f16-generic-fbw.tune.yaml --workers 4
dotnet calibration/tools/AircraftTuner/bin/Release/net8.0/AircraftTuner.dll tune calibration/tools/AircraftTuner/Samples/synthetic-generic-fbw.tune.yaml --workers 4
```

`dotnet test` may abort at VSTest host startup in the desktop sandbox (`Win32Exception (5)`); the repository's in-process `Skydwell.XunitRunner.dll` runs the same compiled test assembly as documented in `AGENTS.md`.

`tune` writes five files to the spec's `output.directory` (or `--out-dir`):

| File | Purpose |
| --- | --- |
| `report.md` | Human-readable baseline identity, parameters, search, winner, gate declarations, per-scenario baseline/winner summary, sensitivity, top and worst candidates, held-out detail and limits. |
| `summary.json` | Machine-readable baseline, search settings, winner, top candidates, sensitivity, worst cases, gate-failure counts and scenario results. |
| `scenarios.csv` | One row per baseline/winner condition and scenario with pass/fail, failures and all metrics. |
| `trials.csv` | Every search candidate in deterministic candidate-index order with costs, feasibility, first failure, bounds hits and parameter values. |
| `sensitivity.csv` | One-at-a-time parameter perturbations around the frozen baseline. |

Reports contain no wall-clock timings or worker counts. The same spec, runtime and inputs produce bit-identical report files across repeated runs and `--workers` counts.

## CLI commands

```text
AircraftTuner validate-spec <spec.tune.yaml>
AircraftTuner eval <spec.tune.yaml> [--set <parameter_id>=<physical_value>]...
AircraftTuner tune <spec.tune.yaml> [--out-dir <directory>] [--workers <1..32>]
AircraftTuner bake-identity <airframe_yaml> <atmosphere_yaml> <config_root>
```

- `validate-spec` strictly parses the spec, verifies frozen YAML/pack hashes and raw bakes, builds and evaluates the default candidate, and requires the baseline to pass every train, configured-corner and held-out gate except rule IDs explicitly listed in optional `baseline.gate_waivers`. With waivers it prints every recorded baseline failure and says that baseline acceptance is on non-waived gates only; validity failures can never be waived, and candidates/winner are still tested against every rule. It writes nothing.
- `eval` runs the frozen baseline, or physical parameter overrides, through the same candidate path and prints scenario pass/fail, first failures and selected telemetry. It writes nothing. `--set` is how known-bad configurations are reproduced for evidence (for example `--set pitch_tail_exponent=0.0` for the original flat pitch tail and `--set lateral_tail_exponent=1.0` for the Track A reciprocal lateral tail).
- `tune` runs the bounded search, then held-out validation for reporting only, then sensitivity diagnostics. It validates the output directory and every staged write before producing all five files. Exit codes: 0 success, 1 validation/runtime failure, 2 usage error.
- `bake-identity` prints the three SHA-256 identities required by `baseline` when authoring a new profile after a reviewed asset change.

## Strict spec overview

The schema is `schema_version: 1` and rejects unknown keys, duplicate keys, non-finite numbers, out-of-range values and missing assets. `aircraft` names `config_root`, `airframe_yaml`, `atmosphere_yaml`, `airframe_key`, `atmosphere_key` and `gross_mass_kg`. For a fixed-mass airframe (`fuel` absent), `gross_mass_kg` must equal the baked authored `mass_kg`; a mismatch is rejected instead of silently ignored. A fueled airframe uses the declared gross mass for trim. `baseline` freezes `id` and the raw airframe YAML, baked airframe pack and baked atmosphere pack hashes, and optionally declares `gate_waivers` (non-empty rule IDs declared in `gates.rules`, no duplicates). A waiver records a known frozen-baseline residual only: baseline evaluation still runs every rule, only listed rule IDs may fail for the baseline, and every candidate/winner remains gated by all rules. `controller` names an adapter and 3–8 bounded parameters. `scenarios.train` and `scenarios.holdout` are both required and non-empty; scenario ids and seeds are unique across both splits, and a holdout case may not duplicate a train condition (protocol, altitude, Mach, trim, throttle, settle, duration, target load factor and stick history) under another id. `perturbations` is optional (absent means none); configured corners are hard gates. `evaluation` sets `dt_s`, `late_window_s` and `settle_band_fraction`, and optionally `reversal_settle_band_g` (the absolute load-factor band in g around the shaped pitch-reversal target, default `0.5`, accepted in `(0, 5]`). `gates.rules`, `soft_cost.terms`, `search` and `output` are explicit.

See the two sample specs under [Samples](Samples/) for complete commented examples. `spec/` files are not a separate directory: specs live in `Samples/` and are ordinary user inputs; `output.directory` may be overridden with `--out-dir`.

### Generic-FBW anchored parameter mapping

The `generic-fbw` adapter validates that the baseline is an authored `control.mode: fbw` airframe and maps only onto existing fields:

| Target | Meaning | Anchor / default behaviour |
| --- | --- | --- |
| `damping.roll_s` | YAML `control.damping.roll_s` | Authored value. |
| `damping.yaw_s` | YAML `control.damping.yaw_s` | Authored value. |
| `damping.pitch_s` | YAML `control.damping.pitch_s` | Authored value; gives a direct pitch-damping/pitch-authority tuning dimension at low and mid dynamic pressure where the pitch-tail exponent has little or no authority. |
| `gain_schedule.exponent` | Recomputes pitch-tail knot gains above the second knot: `g1 * (q1 / q)^exponent`. | Default `1.0` reproduces the authored reciprocal tail; `0.0` rebuilds the legacy two-knot flat tail with only the two authored anchors. |
| `lateral_gain_schedule.exponent` | Rebuilds the lateral schedule from its first two anchors, then adds pitch-tail pressures above the second anchor with gain `g1 * (q1 / q)^exponent`. | Default `0.0` preserves the authored two-knot hold exactly; `1.0` makes roll/yaw damping inherit the reciprocal pitch tail (the Track A under-damped lateral shape). |
| `load_factor.proportional_lin` | YAML `control.load_factor.proportional_lin` | Authored value; proportional gain of the FBW load-factor command loop. |
| `load_factor.integral_per_s` | YAML `control.load_factor.integral_per_s` | Authored value; integral gain of the FBW load-factor command loop. |

The seven supported targets are `damping.roll_s`, `damping.yaw_s`, `damping.pitch_s`, `gain_schedule.exponent`, `lateral_gain_schedule.exponent`, `load_factor.proportional_lin` and `load_factor.integral_per_s`. The direct damping and load-factor targets (`damping.roll_s`, `damping.yaw_s`, `damping.pitch_s`, `load_factor.proportional_lin`, `load_factor.integral_per_s`) are authored-field mappings: each parameter default must equal the baked authored value, the adapter rejects a mismatch with `TuningSpecException`, and the baked candidate is verified against the requested physical value while every unmapped control-law field stays authored. A parameter targeting `damping.pitch_s`, `load_factor.proportional_lin` or `load_factor.integral_per_s` changes only `control.damping.pitch_s`, `control.load_factor.proportional_lin` or `control.load_factor.integral_per_s` respectively. The original `f16-test` and `synthetic-fbw` specs keep their four-parameter vectors unchanged.

The default parameter vector returns the authored YAML and baked pack byte-for-byte with zero regularization. Parameter bounds are inclusive finite numbers; linear or log10 scaling maps to/from the unit cube. Regularization is `sum(weight_i * (unit_i - default_unit_i)^2)`.

### Plant perturbation corners

Perturbations use existing airframe fields (or, for control-power kinds, rewrite existing `aerodynamics.terms` tables) and are schema-supported by the engine; only corners listed in a spec are evaluated and gated:

| Kind | Existing field(s) / rewrite | Honest interpretation |
| --- | --- | --- |
| `actuator_slew_scale` | `control.actuators.*_slew_rad_per_s` | Scales actuator-rate authority symmetrically. Aerodynamic tables and damping stay unchanged. The F-16 spec enables ±20% corners. |
| `elevator_control_power_scale` (k_deltae) | Each `aerodynamics.terms` term whose only control axis is `elevator`: `T(delta) = T0 + k_deltae * (T(delta) - T0)`, with `T0` the zero-elevator slice | True elevator aerodynamic control-power scaling on a table airframe. Zero-elevator coefficients stay invariant; non-target (aileron/rudder) increments, `control.actuators.*_slew_rad_per_s`, damping and mass stay unchanged. Supported by `f16a-supersonic`. |
| `aileron_control_power_scale` (k_deltaa) | Each `aerodynamics.terms` term whose only control axis is `aileron`: `T(delta) = T0 + k_deltaa * (T(delta) - T0)`, with `T0` the zero-aileron slice | True aileron aerodynamic control-power scaling. Zero-aileron coefficients stay invariant; non-target (elevator/rudder) increments, slew rates, damping and mass stay unchanged. Supported by `f16a-supersonic`. |
| `mass_scale` | `mass_kg` only, fixed-mass airframes | Ballast at the reference CG; inertia and CG stay unchanged. Fueled airframes reject it rather than fake a mass/CG model. Not enabled in the first fixed-budget F-16 spec and not supported by the fueled `f16a-supersonic` profile. |

For a control-power kind, `T0` is the authored zero-control slice when `0` is a control breakpoint, and those slice values are kept literally unchanged. A term whose zero-control slice is all zero is scaled in place. When zero is not a breakpoint and `T0` is nonzero, the term is replaced in place by two terms: a base term without the control axis holding `T0` (a constant term with one value when no other axes remain) followed by a pure increment term on the original axes with values `k_delta * (T - T0)`. Terms without the target control axis, constants and rate-only terms are untouched. A term with two or more control axes is rejected with an actionable `CandidateBuildException` because it cannot be attributed to a single control's power, and a baseline without an `aerodynamics` table (for example the station-based synthetic trainer) rejects the kind with a clear message rather than changing the control law. `actuator_slew_scale`, mass and control power are distinct: a slew corner leaves every aerodynamic coefficient at baseline, and a control-power corner leaves `SlewRadPerS` and damping at baseline. The adapter independently evaluates the baked baseline and candidate `AerodynamicTables` through the public API at representative alpha, beta and Mach with zero rates, at zero and deflected target controls up to the baseline surface limits: zero-control coefficients must agree within `1e-12` relative, target-control increments must equal `k_delta` times the baseline increment within `1e-11` relative, and non-target control increments must be unchanged within `1e-11` relative. `f16a-supersonic` declares `actuator_slew_scale`, `elevator_control_power_scale` and `aileron_control_power_scale`; `f16-test` and `synthetic-fbw` keep exactly `actuator_slew_scale` and `mass_scale`.

CG shift, stores, delay and other unexposed perturbations are not claimed or simulated. Every configured corner is evaluated on all train scenarios and any failure makes the candidate infeasible.

### Scenarios and metrics

Protocols: `pitch_pull` (trimmed and untrimmed), `pitch_reversal`, `roll_pulse`, `yaw_doublet`, `opposite_stick_reversal`, and `loaded_rolling_pull` with a declared `target_load_factor`. The target load factor is the declared achievable pull target for that case; `load_factor_target_attainment_ratio = load_factor_max / target_load_factor` feeds the loaded-pull attainment gate (`1.08 × target`, i.e. at least 2.70 g for the 2.5 g F-16 cases; 16/17 × target for the 1.7 g synthetic cases) and is reported per scenario. The target is a gate/report reference, not an auto-trim or auto-stick controller: the scenario's authored stick history produces the response. A case declares altitude, Mach, trim mode, throttle, settle time, duration, seed and non-overlapping stick-increment segments; stick history is applied relative to trimmed sticks (or zero sticks when untrimmed). Trimmed starts use the existing `PerformanceSolver` level-trim path and a pre-roll; untrimmed starts launch from the trim kinematics with uninitialized controls. Each scenario runs in a fresh `SimWorld` with its own baked candidate pack and immutable `SimDefSet`.

Channels are `load_factor`, `pitch_rate_dps`, `roll_rate_dps`, `yaw_rate_dps`, `sideslip_deg` and `alpha_deg`. Per-channel metrics cover initial/min/max/peak/final, amplitude, peak-to-peak, late-window peak-to-peak, late amplitude ratio, late quadratic residual ratio, settling time, overshoot ratio, onset/rise time and late zero crossings. Control metrics cover stick/surface saturation fractions, maximum slew usage, slew saturation fraction, target-load-factor attainment ratio and specific excess power (diagnostic only). `state_finite` and `aero_flags_none` are validity metrics. Stick saturation is a pilot-command diagnostic, not a saturation limit: a full-stick pitch pull legitimately sits at the stick stop. The hard authority gates apply to `surface_saturation_fraction` (fraction of samples with any surface at ≥99.5% of its limit) and `slew_saturation_fraction` (fraction of initialized intervals at ≥99.9% of any surface's per-tick slew limit); `max_slew_usage_fraction` is reported as a diagnostic peak and can slightly exceed 1 from numerics.

FBW `pitch_reversal` scenarios additionally report five pitch-reversal step metrics. `pitch_reversal_onset_s` is the start time of the first nonzero-pitch stick segment whose pitch sign differs from the preceding nonzero-pitch segment (the sign-change/recovery segment that begins the reversal); zero-pitch segments do not break the comparison. The shaped command used as the reference mirrors the SimCore FBW load-factor law: clamp pitch to `[-1, 1]`, form `raw = 1 + p * (maximum_lin - 1)` for `p >= 0` or `raw = 1 + p * (1 - minimum_lin)` for `p < 0`, then apply the tanh soft ceiling `v <= c - k ? v : c - k + k * tanh((v - (c - k)) / k)` and the corresponding soft floor with `knee_lin = k`. With `before` the shaped command of the last sample before onset and `target` the shaped command of the final sample, `load_factor_step_overshoot_g` is the measured load factor's peak beyond `target` in the commanded step direction (in g, clamped at zero) and `load_factor_step_overshoot_pct = 100 * overshoot_g / |target - before|` (sign-generic, so a negative/recovery reversal is measured in its own direction). `load_factor_settling_time_from_reversal_s` is the last post-onset sample time outside the absolute `±reversal_settle_band_g` band around `target` minus the onset time: 0 if no post-onset sample is outside the band, and the last sample time minus onset if the trace ends outside. `pitch_elevator_reversal_count` counts sign flips of the normalized pitch surface between consecutive initialized samples after ignoring samples with `|pitch surface| < 0.01` as chatter, so one slew crossing through zero counts once. Outside applicable FBW `pitch_reversal` cases, or when the stick has no pitch sign change, all five metrics are neutral 0. `reversal_settle_band_g` is optional in `evaluation` (default `0.5` g, accepted in `(0, 5]`).

### Lexicographic gates and soft cost

Validity is checked first and carries its own first-ranked category `validity`: the candidate must build, every flight state and metric must be finite, and aerodynamic table flags must be none. Validity failures are reported as `validity.*` with category `validity` and sort ahead of every declared rule. Then declared rules run in category order `envelope`, `handling`, `non_regression`; any failure is recorded with rule, condition and scenario, and makes the candidate infeasible regardless of soft cost. Rules support absolute `min`/`max` and baseline-relative `baseline_max_regression_fraction`/`baseline_min_retention_fraction`. Relative rules compare candidate and baseline under the same condition (nominal or the same corner). Both shipped specs declare `handling_surface_saturation` (max 0.02), `handling_slew_saturation` (max 0.20) and `handling_loaded_pull_attains_target` on the target-attainment ratio in addition to envelope, handling-oscillation/settling/overshoot and non-regression rules.

Soft cost is a sum of squared normalized deviations declared in `soft_cost.terms`, computed from nominal train scenarios only. `total_cost = performance_cost + regularization_cost`. An infeasible or invalid candidate has objective `+inf`; it can never be selected. Held-out scenarios are not part of cost, feasibility or ranking. They are evaluated only after the train winner is fixed; a winner that fails held-out gates is reported as `train_feasible_holdout_failed_no_promotion`, not accepted or recommended.

### Deterministic search and parallelism

`search` declares `method` (`pattern_search`, `nelder_mead`, `hybrid`), `max_evaluations`, `restarts`, `tolerance`, `seed`, `screen_candidates` and default `workers`, plus optional `seed_candidates` (a list of maps from parameter IDs to physical values; partial maps take defaults for omitted parameters). `screen_candidates` includes the frozen baseline at index 0, then declared seed candidates in listed order, then deterministic Halton points until the configured count is reached; if seeds exceed `screen_candidates - 1` the screening batch grows to `1 + seeds` and must still fit `max_evaluations`. Screening is evaluated as a candidate batch; `--workers N` runs candidates concurrently, each with isolated state, and stores results by candidate index. The remaining budget is passed to the shared deterministic optimizer (`Calibration.Optimization`), which starts from the best screening point and uses deterministic SplitMix64 restarts; at least one baseline, seed or Halton screening point must be feasible. Ties keep the lower candidate index. Sensitivity runs one-at-a-time ±0.10 unit steps around the baseline (skipping a clamped no-op) as diagnostics outside the search budget; holdout validation runs for the top five train-feasible candidates. Seed candidates and baseline waivers are opt-in and change nothing for specs that omit them.

## Profiles and fixtures

- `f16-test`: spec [Samples/f16-generic-fbw.tune.yaml](Samples/f16-generic-fbw.tune.yaml), targeting [configs/f16-test-airframe.yaml](../../../configs/f16-test-airframe.yaml) and [configs/standard-atmosphere.yaml](../../../configs/standard-atmosphere.yaml). Frozen baseline `f16-post-lateral-remediation-530a818`; 9 train cases, 8 held-out cases, ±20% actuator-slew corners, 34 hard rules, 17 soft cost terms, hybrid search budget 32 with 6 screening candidates and 2 restarts.
- `synthetic-fbw`: spec [Samples/synthetic-generic-fbw.tune.yaml](Samples/synthetic-generic-fbw.tune.yaml), targeting [Fixtures/synthetic-trainer.yaml](Fixtures/synthetic-trainer.yaml) and [Fixtures/standard-atmosphere.yaml](Fixtures/standard-atmosphere.yaml). Frozen baseline `synthetic-trainer-authored`; 9 train cases, 5 held-out cases, the same two kinds of corners, 34 hard rules, 13 soft cost terms, hybrid budget 24 with 5 screening candidates and 2 restarts.
- `f16a-supersonic`: profile for the Track B2 derived generic-FBW 9g/-3g supersonic fighter, a fueled airframe whose generated asset is [calibration/f16a_supersonic/generated/f16a_supersonic.yaml](../../../calibration/f16a_supersonic/generated/f16a_supersonic.yaml). It supports `actuator_slew_scale`, `elevator_control_power_scale` and `aileron_control_power_scale`, and deliberately not `mass_scale` because `mass_kg` is empty mass and fuel loading would be ambiguous. Its controller spec can use all seven generic-FBW targets, including `damping.pitch_s`, `load_factor.proportional_lin` and `load_factor.integral_per_s`; thresholds, bounds, the scenario suite and the output directory live in the tuning spec authored for the profile, and `bake-identity` freezes the generated asset's identity for that spec after any reviewed asset change. The generated asset is engineering-estimate data, not validated production aerodynamic or propulsion data.

The F-16 profile applies test-side PIO/oscillation, settling, overshoot, surface/slew saturation and response-retention limits. It rejects the original flat pitch tail through envelope, handling (including slew saturation) and non-regression categories, and rejects the Track A under-damped lateral shape through envelope/non-regression and held-out oscillation gates. Committed evidence is under [calibration/f16a/aircraft_tuning_evidence](../../f16a/aircraft_tuning_evidence/) and [Evidence](Evidence/).

## Zero SimCore edits and diagnostics

No file under `SimCore/` changes. Candidate building uses existing YAML/pack/`ControlSystem` fields only. `SimCli.csproj` grants `InternalsVisibleTo` to `AircraftTuner` only so the tool can reuse the existing `PerformanceSolver` trim path without duplicating trim physics or adding a runtime API. Telemetry that `SimCore` keeps internal (`FlightState.Control` surface positions and measured load factor) is read reflectively as a read-only diagnostic; it never feeds a command or changes simulator state. Tests assert zero `SimCore` diff against the approved base (`3e3afdc`, the post-B1 Track B2 base; B1's deliberate engine-out/intake changes are already in that base and B2 adds none), no production/`SimTests` project references to tooling, and only allowed YAML paths changed by the adapter.

## Output safety and promotion boundary

The tool never writes under `config_root`, any `configs/` directory, or over its inputs. Output paths are resolved through links/junctions, fixed report file targets are checked, and all five files are staged and committed with rollback on failure. Reports are review artifacts only; no candidate is applied to `configs/`. Any promotion needs a separate approved objective, reviewed config diff, independent review and user verification.
