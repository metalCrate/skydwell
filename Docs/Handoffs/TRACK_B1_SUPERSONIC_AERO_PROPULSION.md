# Track B1 — supersonic aero-propulsion semantics handoff

Status: ready for user verification (independent review verdict recorded below; user verification remains separate)

## Outcome and authorization

Objective `track-b1-supersonic-aero-propulsion-semantics` was registered as event 1673 and approved by the user as event **1674** (2026-12-21). Session id: `track-b1-supersonic-aero-propulsion-semantics`. Approved base: `40dc7560db366da917297e710ef3e07e5b9beaaf` (`Record AircraftTuner handoff and independent review approvals`).

The objective adds optional, synthetic-fixture-only capabilities to the simulator:

1. whole-aircraft Mach aerodynamic-center shift and wave drag;
2. dual-regime dry/afterburner propulsion with flight-condition TSFC, fuel burn and independent engine lags;
3. required-throttle equilibrium trim with explicit saturation/light-off-gap statuses;
4. schema 19/20 snapshots, hashes, restore and clone gating for the dual engine state;
5. live engine-driven EO/IR nozzle and plume emission for dual-regime airframes;
6. tests, legacy goldens, allocation gates and documentation for the above.

No production asset or config changed: `configs/` has zero diff and the four-airframe config-set hash remains `0x9e3ec49cd3871533`. No Track B2 sourcing, fighter profile, tuning, promotion or viewer work is included. `AGENTS.md` and `tools/radar-viewer/` were pre-existing unrelated working-tree changes and are not part of this objective or its commits.

## Commits in scope

| Commit | Role |
| --- | --- |
| `dd5c811b68afdc18de92f1bcc26b9f5808741d45` | Implement Track B1 supersonic aero-propulsion semantics (20 files, +8043/−86): source, tests and docs in one commit. Independent round-1 review under ticket 1682: APPROVED with non-blocking findings F1–F7 (report `Docs/Handoffs/review-b1-dd5c811.md`, Round 1). |
| `2282ff9e59b984ead8f7eb82793723ef17232247` | Address review findings F1–F7: disclosure of existing-performance-report impact from the approved `Solve` guard/guess extension; `PathForces`, trim-coverage and schema-19 wording corrections; directional sticky-flag restore/clone enforcement; regression tests for omitted dry-only AB lags, `_ms` lag alternatives and dual-history rejection; CR cleanup in the EOIR test file; records the Round-1 report. Independent round-2 review of the delta is recorded in the updated report. |
| Closeout commit (this handoff + updated `Docs/Handoffs/review-b1-dd5c811.md`) | Final documentation record only; no code, test, config or asset changes. |

## What was delivered

### Whole-aircraft Mach corrections (`B1_2`)

`SimCore/MachAeroCorrections.cs` plus evaluation inside `SimCore/AerodynamicTables.cs`. Optional `mach_ac_shift` (`delta_x_ac_mac` with optional `delta_cm0`) and `mach_wave_drag` (`delta_cd_wave` rows over Mach and `cl`). AC shift is evaluated after the base coefficient sum using `C_N = -Cz_total` before wave drag: `ΔCm = -C_N·Δx_ac + ΔCm0`. Wave drag uses `C_L = -Cz_total cos α + Cx_total sin α` and projects opposite the wind vector in FRD: `ΔCx = -ΔCD cos α cos β`, `ΔCy = -ΔCD sin β`, `ΔCz = -ΔCD sin α cos β`. C0 piecewise-linear/bilinear evaluation is retained; no PCHIP was needed because trim converged at the transonic knots with C0. Dense Mach knots (`ΔM = 0.05` across at least `[0.80, 1.25]`) are validated. Stacking wave drag with any Cx Mach term, or AC shift with any Cm Mach term, is rejected unless `allow_mach_term_stacking: true`. `HasMachCorrections` gates all new arithmetic; legacy paths are bit-identical.

### Dual-regime propulsion and TSFC (`B1_3`)

`SimCore/DualRegimePropulsion.cs`, YAML/binary section 30, and runtime in `SimCore/FlightDynamics.cs`. Throttle split: `u <= u_mil` gives `f_dry=u/u_mil, f_ab=0`; above `u_mil`, `f_dry=1, f_ab=ab_min+(1-ab_min)(u-u_mil)/(1-u_mil)`. Dry-only engines (`u_mil == 1`) omit AB tables and may omit AB lag keys (stored as zero, unused). Four independent first-order lags; first tick equals the command; `dt = 0` holds the stored fractions. One shared bilinear sample over all five tables at geometric altitude and wind-relative Mach: `T_dry=T_idle+f_dry(T_mil-T_idle)`, `T_ab=f_ab(T_ab_max-T_mil)`, `mdot=TSFC_dry·T_dry+f_ab(TSFC_ab_total·T_ab_max-TSFC_dry·T_mil)` with TSFC in `kg/(N·s)`. Fuel burn uses the actual mass flow, capped by remaining tank; an empty tank gives zero thrust/flow while fractions still respond. Legacy `maximum_thrust_n`, `thrust_table`, `thrust_lag_s` and `fuel.maximum_flow_kg_per_s` must be absent when the dual block is present; zero legacy slots are accepted only beside the required dual section; fuel capacity must be positive. Knot inequalities, grid identity and legacy-field/tankless mixing are strictly validated.

### Required-throttle trim and light-off gap (`B1_4`)

`SimCli/PerformanceSolver.cs` gains `TrimLevelEquilibrium`, `TrimTurnEquilibrium`, `MapRequiredThrust`, `ThrustAtThrottle`, plus `TrimEquilibrium`/`TrimThrottle`/`TrimStatus`. `Turning`/`MaximumLevelSpeed` remain max-power performance APIs, and legacy pack bytes/trajectories/snapshots/hashes are unchanged. However, the approved `Solve` guard raise (600 → 900 m/s) and extended `MaximumLevelSpeed` guesses apply to every table airframe, so existing production-config performance/em reports change wherever a branch above 600 m/s becomes reachable; the measured baseline-vs-candidate figures and non-calibration caveat are documented in `Docs/CONTRACTS.md`. Level trim solves `(alpha, elevator, T_req)` on rows `[1,2,4]` with symmetry rows `[0,3,5]` checked separately; turn trim solves all six coupled rows with bank `acos(1/n)` and turn rate walked from level flight. The free total `T_req` is a continuous Newton unknown; throttle is inverted analytically from the converged thrust requirement and is never differentiated across the detent. `Trimmed` requires a smooth-branch point that actually reproduces the solved rows at its projected command (`<= 1e-8` in the test metric; Newton target `1e-10`). Saturation/gap points keep the physical point for the virtual requirement but report the projected command (`0`, `1` or `u_mil`) and nonzero residuals; they are never `Trimmed`. Exact rules: `T_req==T_idle` → trimmed at `u=0`; below idle → low; `T_req==T_mil` → trimmed at `u_mil`; `0<ab_min<1` → gap `(T_mil,T_min_ab]` incl. `T_min_ab`, then AB `(T_min_ab,T_ab_max]`; `ab_min==1` → gap `(T_mil,T_ab_max)` open right and exact `T_ab_max` pins `u=1` analytically (zero plateau slope); `ab_min==0` → branches meet at `T_mil`; above `T_ab_max` → high at `u=1`; legacy is linear on `[0,T_available]`; empty tank delivers zero and positive requirement is high. One-sided delivered-thrust slopes are checked at `0+`, `u_mil−`, `u_mil+`, `1−`. The hard solve guard is `900 m/s` and `MaximumLevelSpeed` guesses extend to `660 m/s`, reaching about `637.297 m/s` (M 2.159) at 11 km for the synthetic fixture. `PathForces` uses full-throttle power for dual airframes (`T_ab_max` with afterburner tables, `T_mil` for dry-only, zero when empty; legacy expression unchanged).

### Binary, snapshots and hashes (`B1_5`)

Sections 29 (`MachAeroCorrections`) and 30 (`DualRegimePropulsion`) are airframe role-local required sections (`flags=1`) after section 28; old readers fail loud. Single-body dual flight uses schema 19 (legacy payload plus the two f64 actual fractions); multi-body worlds use schema 20 once any dual airframe has spawned, sticky through despawn, hashing, clone and restore. Only `DryPowerFrac` and `AbPowerFrac` are written/hashed, and only for dual airframe entities in a multi-body world; the initialization sentinel is copied in-process but not serialized/hashed. Legacy single-body schemas 2–7 and multi-body schema 18 are byte-for-byte unchanged; Mach-only worlds stay on legacy schemas. `IsCompatible` keeps the flag directional: a schema-18 legacy source is rejected by a destination that has already spawned a dual airframe, even after despawn and while empty, so restoring a schema-18 snapshot into or cloning legacy state over a despawned dual history fails/throws and leaves schema 20 intact. A fresh empty schema-18 destination accepts a schema 18 or 20 snapshot when header and state schema agree and adopts its flag; a schema 20 snapshot into a nonempty legacy world is rejected. Raw-pack load validates section flags/version/role/order/duplicates/truncation/trailing bytes/masks/counts/knots/grids and the zero-legacy-slot gate.

### Live EO/IR coupling (`B1_6`)

`SimCore/SimWorld.EoIr.cs` fills runtime-only `EnginePowerDriven`, `EngineDryPowerFrac`, `EngineAbPowerFrac` from the post-lag `fs.Engine` only for dual airframes; authored `thermal_source.afterburner_on` is ignored on that path. `SimCore/ThermalSignatureModel.cs` keeps the legacy branch bit-identical. Nozzle temperature is `T_idle+f_dry(T_mil-T_idle)+f_ab(T_ab-T_mil)`. The three plume bands use `[(1-f_ab)(0.25+0.75 f_dry)I_mil_ref + f_ab I_ab_ref]·scale`, with the existing pressure/aspect/occlusion `scale`. Endpoints reproduce idle/MIL/full-AB references; idle keeps the 25% floor; the negative default SWIR MIL→AB delta (2777→743 W/sr) stays nonnegative; `AbPowerFrac==0` contributes zero AB plume. Skin heating, intake, geometry and primitive ordering are unchanged. Persisted thermal profiles and `ThermalSourcePersistence` bytes are unchanged.

### Docs

`Docs/AIRFRAME_SCHEMA.md` documents every new YAML key/unit/alternative, the optional blocks and limits. `Docs/CONTRACTS.md` appends the six B1 contract sections with exact formulas, precedence, schemas, field order, status semantics, evidence and limits. Both were committed with the code in `dd5c811`.

## Files and ownership

| Area | Files | Owner |
| --- | --- | --- |
| Core types, YAML/binary loader, gating, hashes/snapshots, Mach aero | `SimCore/MachAeroCorrections.cs`, `DualRegimePropulsion.cs`, `AerodynamicTables.cs`, `AirframeDefinition.cs`, `SimDef.cs`, `SimWorld*.cs` (gating), `SimCli/ConfigBaker.cs`, `SimCore/SimWorld.EoIr.cs`/`ThermalSignatureModel.cs` (coupling) | lead + dual-eoir-owner |
| Dual engine runtime and EO/IR | `SimCore/FlightDynamics.cs`, `ThermalSignatureModel.cs`, `SimWorld.EoIr.cs` | dual-eoir-owner |
| Trim and performance | `SimCli/PerformanceSolver.cs` | trim-owner |
| Independent contract/golden gates | `SimTests/B1LegacyGoldenTests.cs`, `B1ContractTests.cs` | verification-owner (no source edits) |
| Feature tests | `SimTests/B1CoreTests.cs`, `B1ContractTests.cs`, `B1LegacyGoldenTests.cs`, `DualRegimePropulsionTests.cs`, `EoIrLiveCouplingTests.cs`, `TrimEquilibriumTests.cs` | lead/trim-owner/dual-eoir-owner/verification-owner |
| Docs | `Docs/AIRFRAME_SCHEMA.md`, `Docs/CONTRACTS.md` | lead |

## Criterion evidence matrix

| Criterion | Batch | Implementation / evidence |
| --- | --- | --- |
| `B1_1_LegacyIdentityAndScope` | 1675 | `B1LegacyGoldenTests` 14/14: 16 config pack hashes/lengths, `packs.txt`, config-set hash, scaffold replay digest, configs-baked F-16/synthetic trajectories, legacy schemas 2–7 and 18 snapshot/header/hash/restore/clone goldens. `B1CoreTests` and `B1ContractTests` assert omission/no-new-arithmetic and legacy bit-identity. `configs/` diff empty; final bake byte-identical (17/17 files). |
| `B1_2_MachCorrections` | 1676 | `B1CoreTests` analytic sign/base-order/projection/interpolation/dense/overlap tests; `B1ContractTests` YAML/raw section 29 matrix incl. station rejection and stacking guard; `TrimEquilibriumTests` transonic Mach sweep; `B1LegacyGoldenTests` legacy identity. |
| `B1_3_DualRegimePropulsionAndTSFC` | 1677 | `DualRegimePropulsionTests` (35) command split/lags/first tick/up-down/AB detent, table grid/rules, thrust/fuel identities at knots and mid-knot, cap/empty tank, legacy path, omitted dry-only AB lags and `_ms` alternatives; `B1ContractTests` strict YAML/raw section 30/zero-slot gate; `B1CoreTests` YAML round-trip. |
| `B1_4_TrimEquilibriumAndLightOffGap` | 1678 | `TrimEquilibriumTests` (93): M 0.2–2.2 incl. transonic knots/detent, level/turn residual `<=1e-8`, steady ticks, exact `MapRequiredThrust` boundaries (`ab_min` 0/0.5/1, dry-only, empty tank, legacy), one-sided slopes, wave-drag sensitivity, `MaximumLevelSpeed` M2.159 at 11 km, `PathForces`. Existing `PerformanceSolverTests` 18/18, `TableFlightTests` 16/16, `EnergyTests` 6/6, `StepResponseTests` 44/44, F-16/P-51 tests re-run green. The approved guard/guess extension changes existing table-airframe performance/em reports as disclosed in `Docs/CONTRACTS.md`; legacy packs/trajectories/snapshots/hashes remain unchanged. |
| `B1_5_BinarySnapshotsAndHashes` | 1679 | `B1ContractTests` raw-pack rejection matrix for sections 29/30 and schema 19/20 isolation/restore/clone/sticky despawn/fraction-only hashing, including directional rejection of schema-18 restore/clone into an empty despawned-dual world; `DualRegimePropulsionTests` single/multi snapshot/restore/clone parity and Mach-only no-state; `B1LegacyGoldenTests` legacy schema bytes/digests. |
| `B1_6_EOIRLiveCoupling` | 1680 | `EoIrLiveCouplingTests` 16/16: nozzle/plume endpoints idle/MIL/full AB, partial fractions, 25% idle floor, negative SWIR delta nonnegative, zero-AB contribution, transient post-lag vs command targets, authored `afterburner_on` ignored on dual path, world scene oracle, legacy airframe path and legacy goldens green. |
| `B1_7_VerificationAllocationAndDocs` | 1681 | Release build 0 warnings/0 errors; format exit 0; normal suite and `SIM_INVARIANTS=true` suite green; config hash unchanged; zero `configs/` diff; 17/17 pack bytes identical; warmed-tick 0 B/0 Gen-0 for legacy/Mach/dual/both × single/multi; docs committed with code; independent review ticket 1682. |

## Verification actually run

Run from the repository root with final normal Release binaries after the frozen tree was formatted:

- `dotnet build -c Release --no-incremental --nologo -v:minimal` → **Build succeeded. 0 Warning(s), 0 Error(s)**.
- `dotnet format --verify-no-changes` → **exit 0** (no formatting changes; workspace-load warning on stderr only).
- Direct full suite (`dotnet SimTests/bin/Release/net8.0/Skydwell.XunitRunner.dll SimTests/bin/Release/net8.0/SimTests.dll`) → **total=1304 passed=1300 failed=0 skipped=4**, exit 0 on the final normal binary. Local log: `artifacts/b1-fix-normal-final.log`. The four skips are the pre-existing `SharedTableTests` local-CSV tests requiring `SKYDWELL_REFERENCE_ROOT`. (An intermediate normal run on the fixed tree hit two pre-existing process-wide allocation flakes, `FlareBallisticTests` 4512 B and `Apg66ConfigTests` 9432 B Gen-0; the immediate rerun and the final post-invariants rerun were green, and these classes pass in isolation.)
- `dotnet build -c Release -p:SimInvariants=true --no-incremental` → **0 warnings, 0 errors**; direct full suite → **total=1310 passed=1306 failed=0 skipped=4**, exit 0 first run. Local log: `artifacts/b1-fix-invariants1.log`. Normal Release was rebuilt afterward and the 1304-test run above is on that rebuilt binary.
- `dotnet SimCli/bin/Release/net8.0/SimCli.dll verify-configs configs/` → `atmospheres=1 terrains=1 config-set-hash=0x9e3ec49cd3871533 airframes=4`.
- Fresh `bake-configs configs/` into an empty destination → **17 files, 0 SHA-256 differences** from `artifacts/b1-baseline-pack-hashes.txt`; `git diff -- configs` empty.
- `B1LegacyGoldenTests` 14/14, `B1ContractTests` 13/13, `B1CoreTests` 7/7, `TrimEquilibriumTests` 93/93, `DualRegimePropulsionTests` 35/35, `EoIrLiveCouplingTests` 16/16 (all included in the final full run). New tests total 178; baseline discovered 1126 → 1304 normal; invariants baseline 1132 → 1310. The round-1 review verified the 14 legacy goldens against an extracted baseline `40dc756` build (14/14), confirming the frozen values predate B1.
- Trim-owner legacy regression reruns on the B1 tree: `PerformanceSolverTests` 18/18, `TableFlightTests` 16/16, `EnergyTests` 6/6, `StepResponseTests` 44/44, `F16TestAirframeTests` 26/26, `F16HighQScheduleTests` 24/24, `F16LateralDampingTests` 6/6, `F16aDraftTests` 1/1, `P51dBaselineTests` 27/27.
- Allocation: `B1ContractTests` warmed-tick gates report **0 bytes / 0 Gen-0** for legacy omission, Mach-only, dual-only and both × single/multi; `DualRegimePropulsionTests.WarmedDualTicksDoNotAllocateInSingleOrMultiBodyWorlds` also asserts 0 B/0 Gen-0.
- Legacy goldens were captured at base `40dc756` using the baseline binaries snapshot under ignored `artifacts/b1-verify-baseline-bin` before B1 code existed, from configs-derived packs (`artifacts/b1-baseline-packs`, not the stale `artifacts/f16-test-packs`), and frozen in `SimTests/B1LegacyGoldenTests.cs`.

These logs are ignored local scratch under `artifacts/`; the reproducible evidence is in the committed tests and the commands above.

## Independent review record

Ticket **1682** was opened for candidate `dd5c811b68afdc18de92f1bcc26b9f5808741d45` with reviewer **`independent-reviewer`**, a fresh subagent that authored no B1 code, tests or docs and recorded its verdict under its own Moldarium session `track-b1-independent-reviewer`. This was a manual independent review (no Moldarium Pi `review_run`). Report: `Docs/Handoffs/review-b1-dd5c811.md`.

- **Round 1** (reviewed `dd5c811b68afdc18de92f1bcc26b9f5808741d45`; ticket 1682, approved outcome event **1683**): **APPROVED** with no blocking, major or High-severity correctness defects and seven non-blocking findings: **F1 Medium** existing-production report impact disclosure for the approved `Solve` guard/guess extension (lead/docs + trim-owner); **F2 Low** `PathForces` dry-only thrust wording (docs); **F3 Low** trim coverage wording (docs); **F4 Low** schema-20 sticky-flag restore/clone edge and missing test (core/snapshot owner); **F5 Low** schema-19 compatible-features wording (docs); **F6 Low** committed-test gap for omitted dry-only AB lags and `_ms` lag alternatives (tests owner); **F7 Low** seven stray CR bytes in the EOIR test file (EOIR tests owner). The reviewer independently extracted baseline `40dc756`, ran the 14 frozen legacy goldens against baseline binaries (**14/14**), reproduced normal (1303/1299/0/4) and invariants (1309/1305/0/4) suites, measured the existing-report impact, and probed YAML and snapshot edges.
- **Round 2** (reviewed `2282ff9e59b984ead8f7eb82793723ef17232247`, delta base `dd5c811`; ticket 1684, approved outcome event **1685**): **APPROVED**; **F1–F7 all RESOLVED**, **no new findings**, no open IDs. The six-file delta is `Docs/CONTRACTS.md`, `SimCore/SimWorld.cs`, `SimTests/B1ContractTests.cs`, `SimTests/DualRegimePropulsionTests.cs`, `SimTests/EoIrLiveCouplingTests.cs` and the Round-1 report. The reviewer rechecked every F1 number against saved baseline/candidate outputs, verified the F2/F3/F5 wording against code/tests, ran normal (**1304/1300/0/4**) and invariants (**1310/1306/0/4**) full suites, format (exit 0) and `verify-configs` (hash unchanged), and independently probed the F4 matrix: schema-18 snapshot into an empty despawned-dual world rejected with schema and digest intact; legacy clone over a dual-history destination throws with schema/digest intact; fresh legacy destinations accept schema 18 or 20 snapshots and adopt the source flag; dual→dual restore/clone accepted; nonempty legacy + schema-20 restore still rejected.
- **Open findings: none. Outstanding review IDs: none.** Round 1 is preserved unchanged in the report; its report was committed with the fix delta in `2282ff9`, and the Round-2 addendum is committed with this handoff in the closeout docs commit. No code, test, config or asset changed after `2282ff9`.

## Limits and residual risks

- Synthetic unit fixtures only. No production F-16 asset, supersonic fighter profile, tuning, promotion, viewer or Track B2 work is included.
- Mach tables remain C0 piecewise-linear/bilinear. No PCHIP or smooth interpolation was added; trim converged at the tested transonic knots with C0. No claim is made beyond the documented envelope and fixture.
- Existing-report impact from the approved solver-bound change: raising the legacy `Solve` guard and extending `MaximumLevelSpeed` guesses lets existing table airframes reach branches above 600 m/s that were previously rejected. `configs/` and legacy pack/hash/trajectory identity are unchanged, but `performance`/`em` reports for `f16-test-airframe`, `mprf-fighter` and `aesa-fighter` change; e.g. service ceiling `2734 -> 20312 m`, `9961 -> 15332 m`, `7227 -> 13257 m`, and 11 km level speed becomes `632.0`, `639.8`, `752.7 m/s` respectively (baseline `40dc756` vs candidate). Those draft fixtures have no Mach-dependent table axis and are not supersonic-calibrated; this is a direct consequence of the approved B1_4 speed-guard requirement, disclosed in `Docs/CONTRACTS.md`, not a legacy identity regression. `synthetic-airframe` output is unchanged apart from an immaterial signed-zero turn-rate rendering.
- Dual trim and flight solve the bare airframe with direct surfaces; there is no structural g-load, control-law/actuator, stall-departure or aeroelastic trim. Level/turn trims are required-throttle equilibrium (`Ps=0`); existing `Turning`/`MaximumLevelSpeed` stay max-power APIs.
- Because the converged free thrust requirement carries roughly `1e-6 N` numerical noise, a physical trim solve within that distance of a detent endpoint can classify on either side. `MapRequiredThrust` is the exact endpoint/boundary oracle and is tested at `±eps/ULP`.
- The empty tank delivers zero thrust; powered dual trim tests use positive remaining fuel. `MapRequiredThrust` reports positive requirements as high with zero delivered.
- EO/IR coupling is a steady radiometric mapping of actual post-lag fractions using the existing calibrated template; it adds no exhaust-temperature model, afterburner flicker, additional plume transport lag or extra thermal time constant, and runtime fractions are not persisted.
- Required-throttle trim is an internal `SimCli.PerformanceSolver` API; no new CLI front end is added.
- Allocation Gen-0 counts are process-wide; the contract gate drains unrelated warm-up garbage with a blocking full GC before measuring. Contract allocation gates and the final full normal/invariants suites passed; isolated full-run allocation flakes in pre-existing classes (`Apg66ConfigTests`, `FlareBallisticTests`, and the reviewer's one `MultiBodySoaTests` run) were transient and green on rerun, consistent with the baseline flakiness noted before B1.
- Independent review covers the candidate commit; user verification of each criterion remains separate and is not implied by agent bookkeeping.

## User verification checklist

1. Review the `dd5c811` + `2282ff9` diff and the B1 contract sections in `Docs/CONTRACTS.md` / `Docs/AIRFRAME_SCHEMA.md` against the approved objective.
2. Re-run at `2282ff9`: Release build (0 warnings/errors), format, normal full suite (1300 passed/0 failed/4 skipped of 1304), `SimInvariants=true` suite (1306 passed/0 failed/4 skipped of 1310), `verify-configs configs/` hash, and confirm `configs/` has zero diff.
3. Spot-check the legacy goldens, schema 19/20 restore/clone/hash behavior, allocation gates, dual-regime fuel/TSFC identities, trim gap/boundary statuses, and EO/IR idle/MIL/AB/transient endpoints in the test names cited above.
4. Confirm the independent review has no unresolved findings and that no out-of-scope Track B2 or unrelated working-tree change (`AGENTS.md`, `tools/radar-viewer/`) is included.
5. Acknowledge the documented existing-report impact of the B1_4 speed-guard/guess extension for `f16-test-airframe`, `mprf-fighter` and `aesa-fighter` (see Limits); this is expected under the approved criterion and does not change `configs/` or legacy identity.

## Knowledge to record

No separate Moldarium knowledge record is proposed: the durable semantics, units, precedence and limits are normative in `Docs/CONTRACTS.md` and `Docs/AIRFRAME_SCHEMA.md`, committed with the code. The reversible design choices (C0 retained because trim converged; analytic throttle inversion to avoid differentiating the detent; runtime-only EO/IR fields) are recorded there with their rationale.
