# Aircraft control-tuning harness v2 — handoff

Status: ready for user verification (independent review approved with no unresolved findings; user verification remains separate)

## Outcome and authorization

Objective `aircraft-control-tuning-harness-v2` was registered as event 1628 and approved by the user as event **1629** (2026-12-21). Session id: `aircraft-control-tuning-harness-v2`. The approved base is `8b0ca8712dfeb89bc1d70ebe1f08773121784893` (`Record independent approval of F-16 lateral damping remediation`).

This objective builds an offline, deterministic aircraft control-tuning and handling-evaluation harness under `calibration/tools/AircraftTuner`, demonstrates it on the F-16 fixture and a second synthetic profile, extracts the proven optimizer into a shared library, and stops before any gain promotion. No production config or `SimCore` file changed. No tuned value was applied to `configs/`.

Commits in scope:

| Commit | Role |
| --- | --- |
| `98f391c790e9693134823eca59a60fefb72b084e` | G10 only: `Extract shared deterministic calibration optimizer` (8 files, +15/−1; authored by teammate `optimizer-extractor`). Independently approved, outcome 1646. |
| `ee29d2492a0da2b3cf15dbad6ef77f57b8e5971d` | Initial harness project, tests, strict specs/fixtures, design/README docs, committed optimizer-extraction evidence. Reviewed in request 1642; changes requested. |
| `ad269184de5d311da8f587cf7009c58bbf066e88` | Initial committed deterministic report evidence. |
| `62ea18d79f59e13ea933498e449fda9cbd77db4b` | Review-1642 fixes: saturation/slew gates, target-load-factor metric/gate/report, `IControllerAdapter`/catalog decoupling, fixed-mass validation, Validity category, train/holdout contamination rejection, dead-helper cleanup, updated README/design, review report and regression tests. Reviewed in re-review request 1648. |
| `cd55c51a58f512db5626328fab4a6c1d918fde5e` | Refreshed deterministic F-16/synthetic reports, tables and known-bad matrix for the review-fix gates. Winner and costs unchanged. |
| `d9cdabd7a132d94f6e7cdfebd28f6dd81b9b033a` | Re-review-1648 residual fixes: all validity failures (nominal, corner, holdout) sort ahead of every declared rule in candidate-level ordering, with a cross-condition regression test; removed unused `MetricsCalculator.Degree`. Reviewed in request 1652. |
| Review-record commit (this handoff + review 1643/1652 reports; review 1642/1648 reports were committed with their fix commits `62ea18d`/`d9cdabd`) | Final documentation record only; no code or evidence changes. |

Earlier combined commit `625709c` and intermediate combined commit `24f1d2e` were split before review because generated JSON made their diffs exceed the 512 KB review payload limit. Requests 1640 and 1645 were cancelled with no run; no review was bypassed and no candidate was approved by an author.

## What was delivered

- **Standalone tool** `calibration/tools/AircraftTuner/` (.NET 8 exe) and `calibration/tools/AircraftTuner.Tests/` (46 facts). It references `SimCore`, `SimCli`, `Calibration.Optimization` and YamlDotNet only; no production project or `SimTests` references it.
- **Generic engine** (`Engine/**`, `Model/**`, `Spec/**`): strict versioned YAML spec, real in-memory `ConfigBaker.Bake`/`SimDef.Load` candidate construction, isolated `SimWorld` per scenario/corner, six handling protocols, metrics, lexicographic gate engine, deterministic bounded search, sensitivity, held-out validation, deterministic reports and output guard. It contains no aircraft names, aircraft constants, config paths or controller-law assumptions; `Profiles/ProfileCatalog.cs` is the only source naming the two profiles.
- **Reusable adapter layer**: `IControllerAdapter` in `Adapters/ControllerAdapter.cs`; `CandidateEvaluator` holds only the interface and resolves `controller.adapter` through `ControllerAdapterCatalog`. `GenericFbwAdapter` maps the four bounded anchored shape parameters (and two supported perturbation kinds) strictly onto existing YAML/`ControlSystem` fields. A future controller family adds an adapter class plus one catalog entry, with no `Engine/` change.
- **Two profiles on the same engine and adapter**: F-16 post-lateral baseline plus a minimal synthetic trainer fixture with its own authored values, spec, gates, costs and held-out set.
- **Shared optimizer** `calibration/tools/Calibration.Optimization/`, used by both `RadarFitter` and `AircraftTuner`, with behavior-preserving evidence.
- **Committed evidence** under `calibration/f16a/aircraft_tuning_evidence/` and `calibration/tools/AircraftTuner/Evidence/`, plus `calibration/tools/Calibration.Optimization/Evidence/`.
- **Docs**: tool guide in `calibration/tools/AircraftTuner/README.md`, design rationale in `Docs/design/AIRCRAFT_TUNING_HARNESS.md`, and concise updates to `Docs/CALIBRATION_TOOLS.md` and `calibration/tools/README.md`.

## F-16 profile and observed result

Spec: `calibration/tools/AircraftTuner/Samples/f16-generic-fbw.tune.yaml`. Authored assets: `configs/f16-test-airframe.yaml`, `configs/standard-atmosphere.yaml`. Frozen baseline `f16-post-lateral-remediation-530a818`; hashes baked and checked by the tool:

- airframe YAML `a1a4d3e128b0f36e96efc25f59a8c8f96f869a74917040281ea6a3a45c703071`
- airframe pack `eb814d46bb54b1f24d277ad42640ec7f285d1c44c253bdc45e4bd3b059b425ad`
- atmosphere pack `9a805b4b2ac760697a8f6f1d212c1020402dc23b4f91b05a42fac1d130837824`

Parameters: `roll_damping_s` [0.22, 0.75] default 0.35; `yaw_damping_s` [0.80, 2.40] default 1.20; `pitch_tail_exponent` [0.0, 1.20] default 1.0; `lateral_tail_exponent` [0.0, 1.00] default 0.0. Regularization weights 0.5, 0.5, 0.75, 0.75. Default vector returns the authored YAML and pack byte-for-byte and has zero regularization.

Scenarios: 9 train cases (pitch pull trimmed/untrimmed, pitch reversal, high-q pitch pull, roll pulse nominal/high-q, yaw doublet, opposite-stick reversal, loaded rolling pull with declared `target_load_factor: 2.5`) and 8 held-out cases with distinct conditions/seeds. Plant corners: `slew_reduced_20pct` (×0.80) and `slew_increased_20pct` (×1.20) on existing `control.actuators.*_slew_rad_per_s`. 34 hard rules (7 envelope, 17 handling, 10 non-regression including peak retention), 17 soft cost terms. Handling includes `handling_surface_saturation` (`surface_saturation_fraction` max 0.02), `handling_slew_saturation` (`slew_saturation_fraction` max 0.20) and `handling_loaded_pull_attains_target` on `load_factor_target_attainment_ratio = load_factor_max / target_load_factor` with min 1.08 (2.5 g target → at least 2.70 g peak). `aircraft.gross_mass_kg` (9300) is validated equal to the baked fixed-mass `mass_kg`. Search: deterministic hybrid, seed 20261221, budget 32 = 6 Halton screening candidates (baseline index 0) + 26 shared-optimizer calls, 2 restarts, tolerance 0.005.

Final F-16 run (workers 4; committed under `calibration/f16a/aircraft_tuning_evidence/f16-generic-fbw/`):

| Quantity | Baseline | Winner index 12 |
| --- | --- | --- |
| `roll_damping_s` | 0.35 | 0.4825 |
| `yaw_damping_s` | 1.20 | 1.60 |
| `pitch_tail_exponent` | 1.0 | 1.06 |
| `lateral_tail_exponent` | 0.0 | 0.0 (at lower bound; reported) |
| Performance cost | 958.9304281971127 | 948.1196304434665 |
| Regularization cost | 0.0 | 0.064375 |
| Total objective | 958.9304281971127 | 948.1840054434665 |
| Train + corners | pass | pass |
| Held-out validation | pass | pass |

Status `train_feasible_holdout_passed_no_promotion`; 32/32 budget used; recommended for separate human review only. Bounds hit on the winner: `lateral_tail_exponent:min`. Top train-feasible candidates and their held-out results are in the report. Baseline and winner both pass the new surface/slew gates (winner max slew-saturation fraction 0.117 ≤ 0.20; surface saturation 0). The slew gate rejects 6 search/sensitivity evaluations; in the final reports `handling_slew_saturation` appears in the hard-gate failure counts and flat-tail also fails it. Sensitivity around baseline: lowering `yaw_damping_s` by 0.10 unit is infeasible (`handling_yaw_rate_late_amplitude`); raising `pitch_tail_exponent` by 0.10 unit is infeasible (`nonregression_pitch_rate_settling`); the other feasible perturbations are reported with deltas. Worst gated candidates are training-infeasible with envelope failures such as load factor max above 4.3. Full per-scenario metrics (including `target_load_factor` and `load_factor_target_attainment_ratio`) are in `scenarios.csv`; failure counts, top-five table, sensitivity table and held-out detail are in `report.md` and `summary.json`.

## Known-bad and boundary evidence

`calibration/f16a/aircraft_tuning_evidence/known_bad_gate_matrix.csv` is generated from `AircraftTuner eval` on the final binary/spec (cd55c51). It shows the lexicographic behavior:

| Candidate | Nominal train | Corner | Train feasible | Holdout | Accepted | First decisive failures |
| --- | --- | --- | --- | --- | --- | --- |
| Frozen baseline | pass | pass | yes | pass | yes | none |
| `pitch_tail_exponent=0.0` (original flat-tail pitch) | fail | fail | no | fail | no | envelope `load_factor_max=21.26`, `envelope_load_factor_min`, `envelope_pitch_rate_peak`; handling late oscillation/settling and `handling_slew_saturation`; non-regression pitch peak/settling |
| `lateral_tail_exponent=1.0` (Track A under-damped lateral) | fail | fail | no | fail | no | train `envelope_roll_rate_peak=251.4 > 240`, `nonregression_roll_rate_peak`, `nonregression_sideslip_peak`, `nonregression_yaw_rate_peak`, `nonregression_sideslip_settling`; holdout `handling_sideslip_late_oscillation`, `handling_yaw_rate_late_oscillation` |
| `roll_damping_s=0.2657` | pass | **fail** | no | pass | no | train@`slew_increased_20pct` `nonregression_roll_rate_peak` |
| `pitch_tail_exponent=1.105` | pass | pass | **yes** | **fail** | no | holdout `nonregression_pitch_rate_settling`; reported not validated/accepted even though its performance cost is below baseline |

`known_bad_gate_matrix.csv` carries the complete sorted training-failure and held-out-failure rule lists per row. The corner-only and holdout-only rows prove that nominal soft cost cannot compensate a corner failure and that held-out failure blocks acceptance/recommendation. `eval` writes nothing; `tune` only writes guarded reports.

## Synthetic profile (transferability)

`calibration/tools/AircraftTuner/Samples/synthetic-generic-fbw.tune.yaml` targets `Fixtures/synthetic-trainer.yaml` + `Fixtures/standard-atmosphere.yaml`; baseline `synthetic-trainer-authored`; hashes airframe YAML `4dc05f60f661635fb4dccd2696e92dc9cec216929efe80407415780cc7790cea`, airframe pack `25f3eba4215b4aee9dc3ea0d1faf289eda29fe41e76d12c42ded4c68721142c7`, atmosphere `9a805b4b2ac760697a8f6f1d212c1020402dc23b4f91b05a42fac1d130837824`. It has its own bounds/defaults/target load factor 1.7, 9 train + 5 held-out cases, ±20% slew corners, 34 rules (including the same saturation/slew and target-attainment semantics, with `handling_loaded_pull_attains_target` min 16/17 on the ratio ⇒ at least 1.60 g peak) and 13 cost terms, budget 24 = 5 screening + 19 optimizer calls, seed 20261222.

Run (`calibration/tools/AircraftTuner/Evidence/synthetic-generic-fbw/`): 24/24 used; winner index 9: roll 0.525, yaw 0.64, pitch exponent 1.0, lateral exponent 0.0; performance 116.50285779159451 + regularization 0.0325 = total 116.5353577915945 versus baseline 121.55014042077792; train+corners pass, holdout passes; status `train_feasible_holdout_passed_no_promotion`; bound hit `lateral_tail_exponent:min`. No F-16 constant, name or concrete adapter enters the engine; only the F-16 spec/catalog entry and fixture differ.

## Criterion evidence matrix

| Criterion | Evidence |
| --- | --- |
| G1 generic offline architecture | `AircraftTuner.csproj`/tests standalone; `ArchitectureSpecTests` scan `Engine/` for aircraft names/paths/constants and concrete adapter names, scan production/`SimTests` projects for tooling references; `SearchReportTests.FullTune...` hashes `configs/` before/after and checks Git status; CLI runs both profiles. |
| G2 strict spec and adapters | `TuningSpecParser` + `StrictSpec` reject unknown/duplicate keys, nonfinite/out-of-range values, missing assets, hash mismatch, wrong schema/version, unknown adapter, unsupported adapter targets, wrong parameter counts, missing train/holdout, duplicate train/holdout seeds and cross-split duplicate conditions; `ArchitectureSpecTests.StrictSpecRejectsMalformedInputsWithActionableErrors` (15 mutations); `AdapterMappingTests` prove default authored bytes, mapped `ControlSystem` fields, legacy flat/Track A shapes, `actuator_slew_scale`, fixed-mass `mass_scale` and fueled rejection; `ReviewFixTests.ControllerAdapterIsResolvedThroughCatalog...` proves engine depends on `IControllerAdapter` and catalog; both specs validate. |
| G3 scenarios/metrics/reports | `FlightSimulator` protocols: `pitch_pull` trimmed/untrimmed, `pitch_reversal`, `roll_pulse`, `yaw_doublet`, `opposite_stick_reversal`, `loaded_rolling_pull` target; `MetricsCalculator`/`MetricCatalog` all channels and metrics including target attainment; `ReportWriter` produces deterministic `scenarios.csv`, `report.md`, `summary.json` plus trials/sensitivity; `SearchReportTests` assert CSV row/column coverage, held-out count 8 versus synthetic 5 and no holdout condition during search; `ReviewFixTests.TargetLoadFactor...` proves target drives metric/gate/report/CSV/JSON. |
| G4 regularized bounded search | Four bounds/anchors per profile; `GenericFbwAdapter` anchored exponent shapes; `TuningSearch` Halton screening + shared `Optimizer.Fit`; quadratic regularization formula asserted; bounds hits, top candidates, sensitivity and worst cases asserted/present; `SearchReportTests.TieBreaking...` and infeasible `+inf`; same `TuningSearch`/`TuningSession` used for both profiles. |
| G5 lexicographic gates and envelope | `GateEngine` validity (`GateCategory.Validity`, rank 0) then envelope/handling/non-regression; candidate-level `OrderFailures` puts validity failures ahead of every declared rule across all conditions, then nominal-train/corner/holdout condition order for declared rules; `ScenarioGateTests` reject flat-tail and Track A, accept post-remediation baseline; soft cost cannot compensate (objective `+inf`); 34 F-16 rules include oscillation, settling, overshoot, surface/slew saturation, target-attainment, non-regression incl. pitch and peak retention, cross-axis/load limits; `ReviewFixTests.SaturationGate...`, `ValidityFailures...` and `CandidateFailureOrdering...` cover enforcement/ordering; docs call thresholds test-side limits, not MIL/structural; out-of-scope perturbations rejected/documented; no CG/store/margin claims. |
| G6 evidence, transferability, no promotion | Committed F-16 and synthetic reports/CSVs/JSON (cd55c51); known-bad matrix; determinism/repeat/worker tests; strict invalid-spec tests; configs tree hash unchanged and Git clean; synthetic profile same engine/adapter; all winners remain in memory/report evidence only; status includes `no_promotion`; `OutputGuard` rejects config tree/inputs/links; docs state separate approval needed for promotion. |
| G7 zero SimCore edits | `git diff 8b0ca87..HEAD -- SimCore/` empty; only `SimCli/SimCli.csproj` adds `InternalsVisibleTo AircraftTuner` for existing `PerformanceSolver` trim reuse; adapter maps only existing YAML/pack/`ControlSystem` fields; read-only reflection of existing internal `FlightState.Control` telemetry; `ArchitectureSpecTests` assert zero `SimCore` diff against approved base and no tooling project references in production/`SimTests`; no runtime self-tuning/physics hooks. |
| G8 train/holdout and plant corners | Train and holdout are required non-empty spec fields; parser enforces unique seeds across splits and rejects cross-split duplicate conditions; `TuningSession`/`CandidateEvaluator`/`GateEngine` make train nominal + every configured corner hard feasibility; holdout evaluated only after training winner fixed (`Search.Best.HoldoutEvaluated == false`, `run.Winner.HoldoutEvaluated == true`); `ScenarioGateTests` prove corner-only and holdout-only rejection and cannot win; F-16 enables ±20% `actuator_slew_scale`; `mass_scale` uses `mass_kg` only, fixed-mass only, fueled rejected; fixed-mass `gross_mass_kg` must equal authored mass (tested); CG/delay unsupported and documented; profile catalog declares supported kinds. |
| G9 deterministic parallelism | Per-candidate in-memory YAML/pack/definitions and fresh `SimWorld` per condition; results assigned by candidate index; `SearchReportTests` compare direct sequential versus `Parallel.For` evaluator results, `RunSearch` workers 1 vs 4 trials/winner/costs, and full `RunTune` workers 1/4 plus repeat for all five reports (rendered and written bytes identical); timings/worker counts absent from outputs; tie-break asserted lower index; deterministic LF newlines. |
| G10 behavior-preserving optimizer extraction | `98f391c` diff: moved `Optimizer.cs` only namespace line; `RadarFitter`/tests only reference/using; shared library has no SimCore/package dependency; RadarFitter.Tests 46/46 before and after; normalized sample-fit stdout/MD/JSON byte-identical and raw golden identical; evidence committed under `Calibration.Optimization/Evidence/` + README hashes. Independently approved outcome 1646. |

## G10 before/after equivalence

Full extraction log: `calibration/tools/Calibration.Optimization/Evidence/EVIDENCE.md` (also `artifacts/optimizer-extraction/RESULT.md`). `optimizer-source.diff` shows one changed line. `RadarFitter.Tests` passed 46/46 both before and after with unchanged test code; final post-extraction run on the candidate tree is 46/46. Independent review 1643 (`Docs/Handoffs/review-1643-c0fa5a2706be4d7bb49111186f2431d0.md`) approved with no findings (outcome 1646); it noted the layout-table row for the new library was added later in `ee29d24`, which is present.

| Normalized sample-fit artifact | Before = after SHA-256 |
| --- | --- |
| stdout (only elapsed timing normalized) | `23df5f5c50dade620569561db121bc5f64f3d6da20bcb05f843df92351218989` |
| Markdown report | `0aff59d701a60d89bf4efd4fde9bc177bbb1f6d2ead7a87aabd6b95b8a1863eb` |
| JSON summary | `b646e426b618fe214c926c1f805248b0ff5664dd5509877899ae3f5d207c2f11` |
| stderr (empty) | `e3b0c44298fc1c149afbf4c8996fb92427ae41e4649b934ca495991b7852b855` |

Raw before/after golden output over 15 analytic cases (objective-input/return FNV-1a digest, result bits): SHA-256 `7b7617e09f2d803dee6d57db64c168ecc9fadb33585a9fb89d7fd9d0bc1e4ba2`. Raw stdout differed only in nondeterministic elapsed timing; normalized captures match byte-for-byte. No losses, fitted values, anchor tables, warnings, YAML patch or report content changed. The shared library has no project/package references; `RadarFitter` references `../Calibration.Optimization/Calibration.Optimization.csproj`.

## Independent review record

Review reports are kept under `Docs/Handoffs/`; author did not self-approve.

| Request / run | Reviewed commit | Verdict | Outcome | Disposition |
| --- | --- | --- | --- | --- |
| 1640 / none | `625709c` (superseded combined) | cancelled before run | event 1641 | Payload >512 KB from generated JSON; split into `ee29d24` + `ad26918`. |
| 1642 / `0ee22de8e1094d5d816376153bb5e57d` | `ee29d24` | changes_requested (3 medium, 5 low) | 1644 | [Report](review-1642-0ee22de8e1094d5d816376153bb5e57d.md). All 8 findings fixed in `62ea18d`; evidence refreshed in `cd55c51`; re-review requested. |
| 1643 / `c0fa5a2706be4d7bb49111186f2431d0` | `98f391c` (G10) | approved, no findings | 1646 | [Report](review-1643-c0fa5a2706be4d7bb49111186f2431d0.md). G10 batch 1630 completed as event 1649. |
| 1645 / none | `24f1d2e` (superseded combined fixes) | cancelled before run | event 1647 | Payload >512 KB from refreshed generated JSON; split into `62ea18d` + `cd55c51`. |
| 1648 / `800894ed50f84aaea79624d73a509ec3` | `62ea18d` (fixes; evidence `cd55c51`) | changes_requested (2 low residual) | 1651 | [Report](review-1648-800894ed50f84aaea79624d73a509ec3.md). Findings 1–4 and 6–7 confirmed resolved; residual validity cross-condition ordering and unused `Degree` fixed in `d9cdabd`; re-review requested. |
| 1652 / `bd73aec08abd4e6482cc64448c07973a` | `d9cdabd` (residual fixes) | approved, no findings | 1653 | [Report](review-1652-bd73aec08abd4e6482cc64448c07973a.md). Both residual low findings confirmed resolved; full G1–G9 review closes with approval. |

### Disposition of review 1642 findings (fixed in 62ea18d / cd55c51)

1. **Medium — missing surface/slew hard gates.** Added `handling_surface_saturation` (max 0.02) and `handling_slew_saturation` (max 0.20) to both specs; rule count now 34. Winner and baseline pass; slew gate rejects 6 search/sensitivity evaluations and flat-tail now fails it in train and holdout. Stick saturation is documented as pilot-command diagnostic; peak slew usage is diagnostic. Regression test covers direct gate failures.
2. **Medium — inert `target_load_factor`.** Added `load_factor_target_attainment_ratio = load_factor_max / target_load_factor`; loaded-pull attainment gate now uses that ratio (F-16 min 1.08 for 2.5 g; synthetic min 16/17 for 1.7 g). Report, CSV and JSON include declared target and ratio. Regression test proves metric formula, gate threshold, changed-target effect and report values. Target is documented as declared achievable attainment reference, not auto-trim/auto-stick.
3. **Medium — hardcoded concrete adapter in engine.** Added `IControllerAdapter`/`ControllerAdapterCatalog`; `CandidateEvaluator` stores only the interface and resolves from `controller.adapter`. Engine source has no concrete adapter token; tests assert reflection type and unknown-adapter error. New controller = adapter class + registry entry, no Engine change.
4. **Low — fixed-mass gross mass ignored.** `BaselineLoader.Load` requires `aircraft.gross_mass_kg` to equal baked authored `mass_kg` for fixed-mass airframes, with actionable error; fueled airframes still use declared gross mass. Tests cover mismatch (9400 vs 9300) and matching spec.
5. **Low — validity misclassified as Envelope.** Added `GateCategory.Validity` at rank 0 and assigned all `validity.*` failures to it, including build/corner/holdout-not-built; ordering/reporting now puts validity ahead of envelope. Regression test covers same-condition ordering and invalid-candidate categories.
6. **Low — train/holdout contamination accepted.** Parser now requires unique seeds across both splits and rejects any holdout condition signature matching a train condition under another id (full protocol/atmosphere/trim/throttle/timing/target/stick signature). Both mutation tests and shipped specs validated.
7. **Low — stale README count.** Corrected to 34 hard rules (7 envelope +17 handling +10 non-regression) for both specs; validate-spec reports 34; design doc updated.
8. **Low — dead helpers.** Removed `FlightSimulator.GravityMps2`, unused `Sample` `dt` argument, `MetricsCalculator.RadiansPerDegree`, `ProtocolNames.ToCategory`/`ToFileStem`, `TuningSpec.AllScenarios`; rebuilt 0 warnings/0 errors.

Review 1643 (G10) agreed the diff is confined to `calibration/tools/`, makes only namespace/using/project-reference moves and preserves behavior; its only note (layout table missing `Calibration.Optimization`) was already addressed in `ee29d24`.

### Disposition of review 1648 residual findings (fixed in d9cdabd)

1. **Low — validity failures could follow nominal declared failures across conditions.** `CandidateEvaluator.OrderFailures` now sorts validity failures ahead of every declared rule regardless of condition (nominal/corner/holdout), then keeps condition rank (nominal train, corners, holdout) for declared rules. `ReviewFixTests.CandidateFailureOrderingPutsCornerAndHoldoutValidityAheadOfNominalDeclaredRules` asserts exact ordering over nominal validity, corner validity, holdout validity, nominal envelope and nominal handling failures.
2. **Low — unused `MetricsCalculator.Degree`.** Removed; `MetricsCalculator` has no `Degree` reference and the build is clean.

Review 1648 confirmed findings 1–4 (surface/slew gates, target load factor, adapter decoupling, fixed-mass validation) and 6–7 (train/holdout independence, rule counts) resolved; finding 5 was completed by d9cdabd and finding 8 by both commits.

Review 1652 approved d9cdabd with no findings (outcome 1653). It confirmed the validity-first cross-condition ordering and the removed constant, inspected failure-order consumers and found feasibility/cost/winner selection unchanged, and verified the new cross-condition ordering test is non-vacuous (build + filtered ReviewFixTests 8/8 in its disposable export). Its stated limits were git-dependent checks and full-suite/evidence reproduction in that export; on the real workspace the full suites, format, verify-configs and byte-identical evidence regeneration were run as recorded above. No unresolved findings remain for G1–G10; G10 was approved in 1643 (outcome 1646) and G1–G9 in 1652 (outcome 1653).

## Verification actually run

Logs are under `artifacts/aircraft-tuning/logs/` (ignored). Commands from repository root unless noted:

```text
dotnet build -c Release -m:1 -nodeReuse:false
dotnet SimTests/bin/Release/net8.0/Skydwell.XunitRunner.dll SimTests/bin/Release/net8.0/SimTests.dll
dotnet build -c Release -p:SimInvariants=true -m:1 -nodeReuse:false
dotnet SimTests/bin/Release/net8.0/Skydwell.XunitRunner.dll SimTests/bin/Release/net8.0/SimTests.dll
dotnet SimTests/bin/Release/net8.0/Skydwell.XunitRunner.dll calibration/tools/RadarFitter.Tests/bin/Release/net8.0/RadarFitter.Tests.dll
dotnet SimTests/bin/Release/net8.0/Skydwell.XunitRunner.dll calibration/tools/AircraftTuner.Tests/bin/Release/net8.0/AircraftTuner.Tests.dll
dotnet run --project SimCli -c Release --no-build -- verify-configs configs/
dotnet format calibration/tools/AircraftTuner/AircraftTuner.csproj --verify-no-changes --no-restore
dotnet format calibration/tools/AircraftTuner.Tests/AircraftTuner.Tests.csproj --verify-no-changes --no-restore
```

Observed on the final tree (`d9cdabd`, which includes `62ea18d` + `cd55c51` evidence):

- Full Release build: 0 warnings, 0 errors (`full-build-d9cdabd.log`).
- Normal `SimTests`: 1126 discovered / 1122 passed / 0 failed / 4 skipped (same existing skips as pre-change baseline).
- `SimInvariants=true` job: build success; 1132 discovered / 1128 passed / 0 failed / 4 skipped. It was run before the review-1642 tooling-only edits, which changed no `SimCore/` or `SimTests/` source; normal Release was rebuilt/rerun afterward and passes. Logs: `simtests-invariants.log`, `full-build-final.log`, `simtests-normal-final.log`.
- `RadarFitter.Tests`: 46/46 passed (`radarfitter-tests-d9cdabd.log`).
- `AircraftTuner.Tests`: 46/46 passed (`aircrafttuner-tests-d9cdabd.log`; 34 original facts + 12 new review-regression cases: 2 theory rows for shipped saturation/target gates, saturation/soft-cost gate, same-condition validity ordering, cross-condition candidate ordering, target metric/gate/report, adapter catalog/reflection, fixed-mass validation, 4 new strict-spec mutation rows).
- `dotnet format --verify-no-changes`: exit 0 for tool and tests.
- `SimCli verify-configs configs/`: exit 0 (`atmospheres=1 terrains=1 config-set-hash=0x9e3ec49cd3871533 airframes=4`).
- `validate-spec` both profiles: exit 0, `gates: 34 hard rules`, baseline accepted by all declared gates (F-16 total 958.9304281971127; synthetic 121.55014042077792).
- `tune` F-16 and synthetic: exit 0; winner/costs/holdout as recorded above; outputs regenerated into committed evidence paths.
- `dotnet test` was not usable in this desktop sandbox (`Win32Exception (5)` VSTest host startup, as documented in `AGENTS.md`), so tests ran through the repository's in-process `Skydwell.XunitRunner.dll` exactly as the rules permit.

Zero `SimCore` diff against `8b0ca87`; only `SimCli.csproj` changed outside new tooling/docs (`InternalsVisibleTo AircraftTuner`); `configs/` tree unchanged and Git clean for `configs/`.

## Limits, deferred work and promotion boundary

- The harness tunes test-side control shape parameters for the approximate low-speed F-16 fixture; high-q cases are fixture robustness probes, not validated supersonic handling. The synthetic trainer is invented test data. Gate thresholds are declared engineering test limits, not MIL-STD, structural, margin, store, CG or operational claims.
- Only `actuator_slew_scale` and fixed-mass ballast `mass_scale` are supported plant perturbations; the F-16 spec enables only symmetric ±20% slew authority. Fueled-airframe mass scaling, CG shift, stores, delay, actuator dynamics and aerodynamic uncertainty are not simulated or implied. No universal claims are made.
- Search is deliberately small and bounded (32 F-16 evaluations), derivative-free and anchored; winners are “best found within this spec/budget”, not global optima. Held-out validation uses 8/5 cases and is reported, not used to select. Target load factor is a declared attainment reference, not an auto-trim or auto-stick controller.
- `SimCli.csproj` exposes internals to `AircraftTuner` only to reuse the existing trim solver; `FlightSimulator` reads existing internal surface/load-factor telemetry reflectively read-only. No `SimCore` edit or new runtime API was added.
- No tuned gain is promoted. Any future promotion requires a separate approved objective, a reviewed config diff and independent project-bound review; it is explicitly out of scope here.
- The F-16 winner keeps `lateral_tail_exponent` at its lower bound 0 (authored lateral hold), reported as a bounds hit, while moving roll/yaw damping upward and slightly increasing the pitch tail exponent; these are candidate review artifacts only.

## User verification checklist

Please verify separately as user (do not treat agent `batch_complete` as approval):

1. Final `AircraftTuner.Tests` 46/46, `RadarFitter.Tests` 46/46, normal `SimTests` 1122 passed/0 failed/4 skipped and invariants 1128 passed/0 failed/4 skipped hold on the candidate trees, with full build and format clean.
2. G1–G9 behavior against approved criteria, including the eight review-1642 fixes listed above and closure of the re-review.
3. G10: commit `98f391c` changes only namespace/using/project reference alongside the move; normalized pre/post outputs and raw golden match; RadarFitter tests unchanged and passing; independent review 1643 approved.
4. Independent review rows above have no unresolved findings, and `configs/` plus approved-base `SimCore/` remain unchanged with no promotion.

## Knowledge to record

Candidate proposed knowledge recorded via `knowledge_put` as revision 1, event **1650**, status `proposed` (agent-observed; only the user accepts knowledge records): “AircraftTuner keeps deterministic aircraft-control tuning reusable by separating a name-free engine from profile catalog/spec/adapter data via `IControllerAdapter`; candidates stay in memory through real bake/load/SimWorld paths; train nominal plus every configured plant corner is hard feasibility, held-out validation never ranks and must use distinct seeds/conditions; target load factor drives a normalized attainment metric/gate rather than a hardcoded load threshold; validity is its own first-ranked gate category; zero SimCore edits rely on existing fields plus read-only reflection/friend trim reuse; any promotion is a separate reviewed objective.” Files: `Docs/design/AIRCRAFT_TUNING_HARNESS.md`, `calibration/tools/AircraftTuner/README.md`, `calibration/tools/Calibration.Optimization/README.md`.
