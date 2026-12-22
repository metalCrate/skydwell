# Independent review — B1 follow-up: cool nozzle and suppress plume when dual-regime fuel is exhausted

**Commit reviewed:** `e1f348188822d3e809a492cb8cae6c6bf6ea5fa4` ("Cool nozzle and suppress plume when dual-regime fuel is exhausted")
**Parent / closed-B1 head:** `dada4129c6f5c1f225c55e84cb8cd831b4da5445` (B1 baseline remains `40dc7560db366da917297e710ef3e07e5b9beaaf`)
**Reviewer:** `independent-reviewer`, a fresh read-only subagent; not an author of this follow-up or of B1. Model `deepseek/deepseek-v4.1-flash-1214`. This is a manual independent delta review, not a Moldarium Pi `review_run` outcome.
**Moldarium ticket:** request `1693` (`outside_objectives=true`; post-B1 user-requested realism fix, not part of the original B1_3/B1_6 contract).
**Verdict:** **APPROVED** — no blocking or major findings; the requested behaviour is implemented correctly with no runtime, legacy, persistence or state/hash regression. Two Low, non-blocking findings are recorded: `F1` (the new `EngineNoFuel` validation sits after the `RocketMotor` early return, so the contract's absolute "rejects `EngineNoFuel` unless `EnginePowerDriven` is true" does not hold for synthetic rocket-kind profiles; no runtime or persistence path can reach that state) and `F2` (the disclosed intake-compressor caveat is verified by code inspection and my ahead-observer probe but is not directly asserted by the committed engine-out tests).

## Scope assessment

`git diff --name-only dada4129 e1f3481` is exactly the four scoped files, +147/-18:

- `SimCore/ThermalSignatureModel.cs` — new runtime-only `ThermalSourceProfile.EngineNoFuel` (`:43-49`), engine-out nozzle selection (`:459-472`), engine-out plume suppression (`:512-531`), new `ValidateProfile` clause (`:929-932`).
- `SimCore/SimWorld.EoIr.cs` — per-airframe `hasFuel` from `FlightDynamics.Mass(setup.Definition, fs.FuelBurnedKg).HasFuel` and `EngineNoFuel = !hasFuel` on the dual-regime branch (`:793-808`).
- `SimTests/EoIrLiveCouplingTests.cs` — two new facts (`EngineOutCoolsNozzleAndRemovesPlumeWhileSkinHeatingRemains` at `:214-253`; `FuelStarvedWorldDropsPlumeAndCoolsNozzleWhileFractionsStillRespond` at `:557-607`) and the test-side oracle helper `LiveProfile` mirroring `EngineNoFuel` (`:860-867`). No existing test or assertion was changed.
- `Docs/CONTRACTS.md` — B1_6 "Live dual-regime EO/IR coupling" updated (`:2070-2077`) and the verification sentence extended (`:2083`).

`configs/` has zero diff; no simulator state, snapshot, hash, schema, persistence, baker, performance, legacy-flight or B2 code changed. `git diff --check dada4129 e1f3481` exits 0. The working tree contains only the pre-existing unrelated `M AGENTS.md` and `?? tools/radar-viewer/`, plus this new report; nothing was staged or committed by me and no source, test or doc file was modified.

## Findings

| ID | Severity | Owner | Summary |
|----|----------|-------|---------|
| F1 | Low (validation / documentation boundary; no runtime exposure) | EO/IR model owner + docs | `ThermalSignatureModel.ValidateProfile` returns for `Kind == RocketMotor` at `SimCore/ThermalSignatureModel.cs:913-927` before the new `EngineNoFuel && !EnginePowerDriven` check at `:929-932` (and before the pre-existing engine-fraction check at `:934-937`). Probe: `ValidateProfile(DefaultRocketMotor with { EngineNoFuel = true })` is **accepted**, and `EvaluatePrimitives` routes rocket-kind profiles to `EvaluateRocketPrimitive`, ignoring the engine fields. This contradicts the absolute wording at `Docs/CONTRACTS.md:2070` and the property doc "Only valid with `EnginePowerDriven`" (`ThermalSignatureModel.cs:46-47`). No normal path reaches it: `SimWorld.EoIr` only sets the flags for dual-regime airframes and persistence never reads/writes them; rocket-kind templates are ordnance profiles. |
| F2 | Low (test-coverage gap; behaviour verified by probe) | EO/IR test owner | The new engine-out tests evaluate only the astern observer (`Astern`), where the intake compressor face is not visible. The disclosed caveat that "the straight-duct intake compressor-face term remains at its authored steady template temperature" (`Docs/CONTRACTS.md:2077`) and "intake ... unchanged" (`:2073`) is therefore verified only by code inspection plus my ahead-observer probe below, not by a committed engine-out assertion. |

No blocking, major, Medium or High finding. No behavioural defect was found in engine-out nozzle/plume/skin behaviour, the remaining-fuel boundary, pure fraction semantics, persistence, legacy identity or state/hash layout.

### F1 detail — rocket-kind profiles bypass the new validation

Probe output (`artifacts/review-b1-engineout-probe.log`, section B):

```
EngineNoFuel=true, EnginePowerDriven=false (aircraft): ArgumentOutOfRangeException: Engine fuel exhaustion is only valid when engine power drives the profile. (Parameter 'p')
EngineNoFuel=true, EnginePowerDriven=true, ab=1.5: ArgumentOutOfRangeException: Engine-driven dry and afterburner power fractions must be finite and within [0, 1]. (Parameter 'p')
EngineNoFuel=true, EnginePowerDriven=true, dry=NaN: ArgumentOutOfRangeException: Engine-driven dry and afterburner power fractions must be finite and within [0, 1]. (Parameter 'p')
EngineNoFuel=true, EnginePowerDriven=true (valid): ACCEPTED
EngineNoFuel=false, EnginePowerDriven=false (legacy valid): ACCEPTED
EngineNoFuel=true, EnginePowerDriven=false, Kind=RocketMotor: ACCEPTED
EngineNoFuel=true, EnginePowerDriven=true, Kind=RocketMotor: ACCEPTED
Evaluate legacy aircraft with EngineNoFuel=true: ArgumentOutOfRangeException: Engine fuel exhaustion is only valid when engine power drives the profile. (Parameter 'p')
Evaluate rocket with EngineNoFuel=true, EnginePowerDriven=false: ACCEPTED
```

For non-rocket (aircraft) profiles the validation works as documented, including the error ordering (NoFuel eligibility before the fraction unit-interval check) and through `EvaluatePrimitives` as well as direct `ValidateProfile`. For `RocketMotor` kind the early return is pre-existing and deliberate for rocket geometry/peaks; the fraction check was already skipped there, so the new clause inherits that boundary. The property is documented as a runtime-only state for an engine-driven *airframe*, and no production config or runtime path sets `EngineNoFuel` on a rocket-kind profile, so this is not a runtime bug. Recommended low-cost cleanup: either move the `EngineNoFuel` eligibility check (and optionally the fraction check) above the `RocketMotor` early return, or scope the contract sentence to non-rocket profiles and add "rocket-kind profiles ignore the engine-driven fields". If an airframe were ever authored with `thermal_source.kind: rocket_motor` plus `dual_regime_propulsion`, `SimWorld.EoIr` would set the flags but `EvaluatePrimitives` would dispatch to the rocket evaluator and ignore them; no config does this and it is outside the aircraft-template model.

### F2 detail — intake caveat not directly asserted by the engine-out tests

The direct engine-out test deliberately comments that "the intake face is not visible from astern" (`SimTests/EoIrLiveCouplingTests.cs:221-222`) and asserts the two astern primitives, and the world test also uses `Astern` (`:579`). My probe evaluated the same profiles at an ahead observer `(200, 0, 5000)` (nose direction, identity attitude) and with an intake-only profile:

```
hot  ahead:  count=3 | plume(x=-10.5,swir=0.438025,mwir=0.750461,mwirp=1.67489,lwir=0) | skin(x=0.0,...) | intake(x=7.5,swir=0,mwir=152.99,mwirp=0,lwir=118.389)
cold ahead:  count=2 | skin(x=0.0,...) | intake(x=7.5,swir=0,mwir=152.99,mwirp=0,lwir=118.389)
intake-only hot:  count=2 | plume(...) | intake(x=7.5,mwir=152.99,lwir=118.389)
intake-only cold: count=1 | intake(x=7.5,mwir=152.99,lwir=118.389)
```

The intake primitive is identical (same position, area, MWIR 152.99 W/sr and LWIR 118.389 W/sr) between hot, cold and intake-only, and only the nozzle/plume differ; the ahead hot/cold skin is also identical. The implementation and docs are correct; adding one ahead-observer or intake-only assertion to `EngineOutCoolsNozzleAndRemovesPlumeWhileSkinHeatingRemains` would lock the disclosed caveat. Non-blocking.

## What the reviewer checked

**1. Requested behaviour and exact remaining-fuel rule.** `SimWorld.EoIr` computes `hasFuel = FlightDynamics.Mass(setup.Definition, fs.FuelBurnedKg).HasFuel` (`SimCore/SimWorld.EoIr.cs:801`). `FlightDynamics.Mass` (`SimCore/FlightDynamics.cs:299-314`) returns `HasFuel = remainingKg > 0` with `remainingKg = Math.Max(tank.CapacityKg - burnedKg, 0)` for a tank; dual airframes always carry a positive-capacity tank (`AirframeDefinition.ValidateFeatures`), so this is exactly the runtime `AdvanceDualRegime` rule (`SimCore/FlightDynamics.cs:368`: `Math.Max(fuel.CapacityKg - state.FuelBurnedKg, 0) > 0`). My probe compared `Mass.HasFuel`, `AdvanceDualRegime(...).HasFuel` and the EoIr formula across six burned values for the 400 kg test tank (`artifacts/review-b1-engineout-probe.log`, section D):

| `FuelBurnedKg` | remaining kg | `Mass.HasFuel` | `Advance.HasFuel` | runtime thrust N / mass flow kg/s | `EngineNoFuel` |
|---|---|---|---|---|---|
| `0` | 400 | True | True | 20618.492 / 6.63552 | False |
| `399.99999999999994` (1 ULP below capacity) | `5.684341886080802E-14` | True | True | 20618.492 / 6.63552 | False |
| `399.999999999` | `9.999894245993346E-10` | True | True | 20618.492 / 6.63552 | False |
| `400` | 0 | False | False | 0 / 0 | True |
| `400.000000001` | 0 | False | False | 0 / 0 | True |
| `800` | 0 | False | False | 0 / 0 | True |

There is no off-by-one and no epsilon in the threshold: any positive remaining fuel (even one ULP) keeps the powered mapping; exact capacity or more is engine-out, and the EoIr flag agrees with both the runtime tick and the mass helper at every probe point.

**2. Pure fraction semantics and live-world boundary.** `EngineNoFuel` is evaluated independently of stored `DryPowerFrac`/`AbPowerFrac`; fractions keep following the command. Committed world test: after 30 ticks at `ThrottleLin = 1.0` from `FuelBurnedKg == capacity`, `FuelBurnedKg == capacity`, `DryPowerFrac > 0.99`, `AbPowerFrac > 0.5`, scene has no non-opaque primitive, and the nozzle matches the ambient greybody. My probe additionally confirmed:
- At spawn with `FuelBurnedKg = BitDecrement(capacity)` (one ULP positive) and stored fractions `(1.0, 1.0)`, the live scene has **3** primitives — hot nozzle (MWIR 1558.36 W/sr), plume (SWIR 212.676, MWIR_Plume 1823.63), skin. After one full-throttle tick, `FuelBurnedKg == 400`, fractions `(1.0, 1.0)`, scene has **2** primitives — tail nozzle at MWIR 0.142701 (ambient) and skin; no plume.
- With `remaining = 0.05 kg` and `ThrottleLin = 0.5`, scenes stay hot (3 primitives incl. plume) for ticks 1–8 while remaining is `0.0443 → 0.00460 kg`; from tick 9, `FuelBurnedKg == 400` exactly and the scene is 2 primitives with no plume through tick 12. This is the correct strict `> 0` transition; no hysteresis between fractions and fuel.
- Tick-boundary note (not a finding): because EO/IR renders from post-tick `FuelBurnedKg`, the tick that consumes the last measurable fuel already renders engine-out even though that tick's thrust was computed while the tank still had fuel at its start; the next tick produces zero thrust. This is consistent with the post-tick state semantics already used for fractions and with "remaining fuel <= 0" at scene evaluation, and the model explicitly has no cool-down transient. The state before that tick (one ULP positive) is still powered, as above.

**3. Nozzle, plume, skin and intake behaviour.** `ThermalSignatureModel.cs:459-472`: with `engineDriven && engineNoFuel`, nozzle temperature is `AmbientTemperatureK`; otherwise the existing powered blend or legacy authored branch. The nozzle is still emitted through the unchanged greybody/area/emissivity/cavity/mask path when positive (`:487-505`); it is a cold ambient greybody, not omitted. Probe direct values for the default-aircraft template at ambient 250 K, astern: hot (`f_dry=1, f_ab=0.75`) emits 3 primitives (nozzle MWIR 1105.91, plume SWIR 438.025 / MWIR_Plume 1674.89, skin MWIR 22.2683); engine-out emits 2 (nozzle MWIR 0.10743026302248301, skin MWIR 22.2683). Cold nozzle SWIR/MWIR_Cont/LWIR equal the independently computed `GraybodyBandIntensityWsr(emissivity, cavityArea, band, ambientTemperature)` bit-for-bit in the probe and within `1e-9` relative in `AssertBand`; hot/cold skin SWIR, MWIR_Cont and LWIR are equal to 12 decimal places and positive. `PlumeOnly(cold)` emits zero primitives; `IntakeOnly` and flank/ahead checks show intake unchanged. Plume path `:512-531`: `plumeValues` stays default zero when `engineNoFuel`, and `BandSum(...) > 0` at `:545` therefore suppresses the primitive; plume-only fuel fractions/throttle cannot revive it. Powered plume formula, weights, non-negativity and `AbPowerFrac == 0` behaviour are textually unchanged; existing EO/IR tests for idle/MIL/AB/transient/negative-SWIR/zero-AB all still pass. Skin (`:562-583`) and intake (`:585-604`) code is untouched and do not read `EngineNoFuel`.

**4. Legacy and fueled identity.** For `engineDriven == false`, `engineNoFuel = engineDriven && profile.EngineNoFuel` is false; the nozzle branch is the original `else`; the plume `if (engineDriven)` is false and goes to the original legacy `else`; validation only adds a check when `EngineNoFuel` is true. Legacy persisted/authored profiles never set `EngineNoFuel` (persistence untouched, `SimWorld.EoIr` sets it only under `HasDualRegimePropulsion`). For `engineDriven == true && EngineNoFuel == false`, the new `if (engineDriven && engineNoFuel)` is skipped and execution, arithmetic and primitive ordering are exactly the B1 code; world profiles for a fueled dual airframe get `EngineNoFuel = false`. All existing EoIr, EO/IR asset, legacy golden and B1 tests pass unchanged. Fueled behaviour is also directly contrasted in the new tests (`heated`/`fueledScene` with `EngineNoFuel = false` has plume and hot nozzle while skin equals the cold case).

**5. Validation placement and public surface.** `ValidateProfile` is called by `EvaluatePrimitives` before dispatch (`ThermalSignatureModel.cs:292`) and by the geometry/occlusion helpers; the new clause rejects aircraft profiles with `EngineNoFuel = true, EnginePowerDriven = false` with `ArgumentOutOfRangeException`, still enforces finite `[0,1]` fractions when `EnginePowerDriven` even if `EngineNoFuel` is true, accepts valid cold engine-driven profiles and leaves legacy profiles valid. The only gap is the pre-existing `RocketMotor` early return (F1). `EngineNoFuel` is a public init-only property, default `false`, added in the record body; no persisted/positional field or constructor changed.

**6. Persistence, state, hashes and snapshots.** `SimCore/EoIrPersistence.cs`, `SimCore/SimWorld.cs`, `SimCore/SimWorld.Soa.cs` and all pack/schema files are untouched by the commit. `ThermalSourcePersistence` still has `DoubleCount = 41`, `PayloadBytes = 330`; writing a profile with `EnginePowerDriven = true, EngineNoFuel = true` produces exactly 330 bytes and reads back `EnginePowerDriven = False, EngineNoFuel = False, AfterburnerOn = True, Kind = Aircraft` (probe section C), i.e. runtime flags are never persisted. State hashing/snapshot code is unchanged; `FuelBurnedKg` (which determines `EngineNoFuel`) and the two fractions were already hashed for dual schemas 19/20, and `EngineNoFuel` is derived, not stored. No new state or allocation path is introduced; full warmed-tick allocation tests pass in both suites.

**7. Test quality / vacuity.** The direct test uses the real `ThermalSignatureModel.EvaluatePrimitives`, asserts hot vs cold primitive counts, presence/absence of the non-opaque plume, ambient greybody for SWIR/MWIR_Cont/LWIR at independently computed cavity area, hot>cold nozzle, identical and positive skin bands, zero primitives for a plume-only engine-out profile, and legacy `EngineNoFuel` rejection. The world test spawns the real dual airframe with an exhausted tank, runs the real tick loop, asserts fuel state and rising fractions, captures the private `BuildRadiantScene` output through the same reflection helper as existing world tests, asserts no plume, compares the entire scene to an independent `ThermalSignatureModel` evaluation within `1e-9`, checks the ambient nozzle greybody, positive skin, and a fueled same-fractions counterpart with plume and hotter nozzle. The `LiveProfile` oracle duplicates the `hasFuel` formula rather than calling the production setter, but independent scene assertions prevent a false pass if `EngineNoFuel` were not set; the committed boundary coverage is only exact-empty, which my probe extended to one-ULP positive, cap-1e-9, over-capacity and gradual exhaustion. Tests are non-vacuous; the only gaps are F2 and the world-level near-boundary cases that the probe covered.

**8. Documentation accuracy.** `Docs/CONTRACTS.md:2070-2077,2083` matches the code: four runtime-only properties; `hasFuel` rule and dual tank note; fractions post-lag and authored `afterburner_on` ignored; not persisted and loaded flags false (probe); fractions/`EngineNoFuel` validation (except rocket-kind, F1); nozzle ambient greybody; plume zero and no primitive; powered formula and negative SWIR handling unchanged; engine-out follow-up scope, no cool-down transient, intake face remaining at authored steady temperature (probe confirmed); no state/snapshot/hash/schema/persistence change and legacy path untouched. The sentence "At `AbPowerFrac == 0`, ... nozzle (idle/MIL temperature) ... remain as computed" (`:2073`) sits inside the "While fuel remains" clause after the explicit engine-out override and is acceptable. The limit "no engine-out cool-down/soak transient" accurately describes the direct ambient jump.

## Evidence: commands actually run and observed results

All commands ran from the workspace root at `e1f3481`; logs are under ignored `artifacts/`.

| Gate / probe | Command (abridged) | Observed |
|---|---|---|
| Scope | `git show --stat e1f3481`; `git diff --name-only dada4129 e1f3481`; `git diff dada4129 e1f3481 -- configs`; `git diff --check dada4129 e1f3481` | four scoped files, +147/-18; configs diff 0 lines; diff check exit 0 |
| Release build | `dotnet build -c Release --no-incremental --nologo -v:minimal` | Build succeeded, **0 Warning(s), 0 Error(s)**; exit 0 (`artifacts/review-b1-engineout-build.log`); rebuilt again cleanly after the invariants run (`artifacts/review-b1-engineout-build-restored.log`) |
| Format | `dotnet format --verify-no-changes` | exit 0 (`artifacts/review-b1-engineout-format.log`; workspace-load warnings on stderr only) |
| Focused EO/IR tests | runner filtered to `EoIrLiveCouplingTests` | **total=18 passed=18 failed=0 skipped=0**, exit 0 (`artifacts/review-b1-engineout-eoir-tests.log`) |
| Normal full suite | direct runner | **total=1306 passed=1302 failed=0 skipped=4**, `xunit_seconds=58.276`, exit 0 (`artifacts/review-b1-engineout-tests.log`). Matches the lead-reported count; no flake observed in this run. |
| Legacy goldens | runner filtered to `B1LegacyGoldenTests` on restored normal build | **total=14 passed=14 failed=0**, exit 0 |
| `SIM_INVARIANTS=true` build + suite | `dotnet build -c Release --no-incremental -p:SimInvariants=true ...`; direct runner | build succeeded, 0 warnings / 0 errors; run 1 `total=1312 passed=1307 failed=1 skipped=4` — pre-existing `PkMonteCarloSuiteTests.PkReportPrintsTableDeterministicSummaryAndGateEvidence` failed because its report lacked `"allocation-gate: PASS"` (`SimTests/PkMonteCarloSuiteTests.cs:251`); filtered rerun of that test alone passed; full rerun **total=1312 passed=1308 failed=0 skipped=4**, `xunit_seconds=53.928`, exit 0 (`artifacts/review-b1-engineout-invariants-tests*.log`). Matches the lead-reported count on the green rerun. |
| Config gate | `verify-configs configs/` | `config-set-hash=0x9e3ec49cd3871533 airframes=4`, exit 0 before and after restoring the normal build (`artifacts/review-b1-engineout-verify.log`) |
| Probe | scratch probe under `artifacts/review-b1-engineout-probe/` (references candidate `SimCore.dll`/`SimCli.dll`; assembly name `SimTests` for internal access; no tracked files changed) | full output in `artifacts/review-b1-engineout-probe.log`; sections A–E summarised above and in the findings |

Probe highlights (all from `artifacts/review-b1-engineout-probe.log`):

- Direct astern: hot `count=3` (nozzle MWIR 1105.91, plume SWIR 438.025, skin MWIR 22.2683); cold `count=2` (nozzle MWIR 0.10743 at ambient, skin MWIR 22.2683 identical).
- Cold nozzle ambient greybody exact for SWIR `0.00020759894713475688`, MWIR_Cont `0.10743026302248301`, LWIR `7.206825235585418`; `plume-only cold: count=0`.
- Ahead: hot `count=3` (plume far lower, skin, intake MWIR 152.99/LWIR 118.389); cold `count=2` (skin, same intake); intake-only hot/cold both carry the identical intake.
- Validation: all aircraft cases as documented; RocketMotor cases accepted (F1).
- Persistence: written 330 bytes == `PayloadBytes`; read-back `EnginePowerDriven=False EngineNoFuel=False AfterburnerOn=True Kind=Aircraft`.
- Fuel boundary table (section D) and live scenes E1/E2/E3 exactly as described in sections 1–2.

## Verification limits

- **Manual delta review only.** No Moldarium Pi `review_run`/`review_record_outcome` was called and nothing was staged or committed by me. Ticket `1693` and the manual outcome remain for the lead to record/close with this report.
- **Transient allocation flake observed once.** My first `SIM_INVARIANTS` full run failed the existing `PkMonteCarloSuiteTests` allocation-gate assertion; the filtered test and the next full run passed, and the lead separately reported one `ChaffWorldTests` Gen-0 flake on an intermediate normal run (not reproduced in my normal run). This is the same environment-sensitive current-thread allocation class seen in B1 review rounds, not caused by this delta (which adds no runtime allocation path; `FlightDynamics.Mass` returns a struct). The green rerun evidence is 1312/1308/0/4; final handoff should report the rerun rather than a bare pass.
- **No baseline re-extraction.** The delta does not touch the legacy flight/hash paths or solver; the Round 1 baseline extraction proved the frozen goldens, and the current full suite still passes all 14 legacy goldens plus the B1 suites. I did not rebuild `40dc756` again.
- **Probe scope.** The probe covers one synthetic dual fixture (400 kg tank, default-aircraft thermal template), six burned-fuel values, exact/one-ULP/gradual exhaustion, ahead/astern direct views and the RocketMotor validation boundary. It is not an exhaustive sweep of every template/band/ambient/geometry combination; the committed direct and world tests cover the principal bands, geometry formulas and hot/cold contrasts. The F2 intake check is from one ahead observer plus an intake-only profile.
- **In-scope only.** Unrelated `AGENTS.md` and `tools/radar-viewer/` were untouched and not reviewed; no B2, tuning, calibration, baker/schema, ordnance engine-out or legacy aircraft fuel-starved behaviour was changed or reviewed (the fix deliberately applies only to dual-regime engine-driven airframes; legacy airframes keep the authored `afterburner_on`/throttle path even when their tank is empty, as documented and pre-existing).

---

## Round-2 addendum — recheck of F1/F2 fixes in `338b34abeb1bfba6ea3759c4552cc8d7ddcc5555`

**Reviewed commit:** `338b34abeb1bfba6ea3759c4552cc8d7ddcc5555` ("Tighten engine-out validation and lock intake behavior in tests"), parent `e1f348188822d3e809a492cb8cae6c6bf6ea5fa4` (the Round-1 reviewed commit).
**Reviewer:** same `independent-reviewer` (fresh non-author); manual recheck, not a Pi run. Ticket `1693` remains for the lead to resolve; nothing staged or committed by me.
**Round-2 verdict:** **APPROVED**. **F1 — resolved. F2 — resolved. No new findings.** Round 1 above is preserved intact; its verdict and evidence remain as recorded for `e1f3481`.

### Delta and scope

`git diff --name-only e1f3481 338b34a` is exactly two files, `SimCore/ThermalSignatureModel.cs` and `SimTests/EoIrLiveCouplingTests.cs`, with 21 insertions and 5 deletions. `SimCore/ThermalSignatureModel.cs` only moves the existing `EngineNoFuel && !EnginePowerDriven` throw block ahead of the `RocketMotor` early return; no runtime evaluation, geometry, persistence, world, config or docs file changed. `SimTests/EoIrLiveCouplingTests.cs` only adds assertions inside the existing `EngineOutCoolsNozzleAndRemovesPlumeWhileSkinHeatingRemains` test. `configs/` diff between the two commits is 0 lines; `git diff --check e1f3481 338b34a` exits 0. Working tree: pre-existing unrelated `M AGENTS.md` and `?? tools/radar-viewer/` untouched, plus this report only. The only file I modified in Round 2 is this report (appending this addendum); Round 1 text above was not edited.

### F1 — resolved

The `EngineNoFuel && !EnginePowerDriven` check now sits at [ThermalSignatureModel.cs:913–916](C:\Users\PC\Desktop\VsCodePrograms\Z_CCode\skydwell\SimCore\ThermalSignatureModel.cs#L913-L916), before the `RocketMotor` branch at `:918`; the old later copy after `:931` is removed. The new direct assertion at [EoIrLiveCouplingTests.cs:253–255](C:\Users\PC\Desktop\VsCodePrograms\Z_CCode\skydwell\SimTests\EoIrLiveCouplingTests.cs#L253-L255) calls `ThermalSignatureModel.ValidateProfile(DefaultRocketMotor with { EngineNoFuel = true })` and expects `ArgumentOutOfRangeException`. Rebuilt probe at HEAD (`artifacts/review-b1-engineout-r2-probe.log`, section B) confirms:

- `EngineNoFuel=true, EnginePowerDriven=false, Kind=RocketMotor` → **`ArgumentOutOfRangeException: Engine fuel exhaustion is only valid when engine power drives the profile. (Parameter 'p')`** (was ACCEPTED in Round 1).
- `Evaluate(DefaultRocketMotor with { EngineNoFuel = true }, Astern)` → same `ArgumentOutOfRangeException`, because `EvaluatePrimitives` validates before dispatch.
- Aircraft behavior is unchanged: `EngineNoFuel=true, EnginePowerDriven=false` rejects; `EngineNoFuel=true, EnginePowerDriven=true` with `ab=1.5` or `dry=NaN` rejects on fractions; valid engine-driven cold and legacy profiles are accepted; legacy aircraft `EngineNoFuel=true` still rejects.
- `EngineNoFuel=true, EnginePowerDriven=true, Kind=RocketMotor` still passes validation, as it must under the stated rule ("rejects `EngineNoFuel` unless `EnginePowerDriven` is true"); rocket-kind evaluation ignores both engine fields, persistence never writes them, and no runtime path sets them on a rocket profile. Fraction validation for rocket-kind profiles remains skipped by the pre-existing early return, unchanged by this delta. Neither is a new or blocking issue; the Round-1 contradiction for an `EngineNoFuel=true / EnginePowerDriven=false` rocket profile is gone.

Default rocket templates (`EngineNoFuel=false`) take the same path as before: the moved check is false and the rocket branch returns exactly as previously. F1 closed.

### F2 — resolved

The direct engine-out test now also evaluates `hot` and `cold` from `ahead = (200, 0, 5000)` and locates the nose intake at `AircraftPos.X + LengthM * 0.5` (= 7.5 m for the test template) via `FindOpaque`, which requires a single opaque primitive at that exact X ([EoIrLiveCouplingTests.cs:257–267](C:\Users\PC\Desktop\VsCodePrograms\Z_CCode\skydwell\SimTests\EoIrLiveCouplingTests.cs#L257-L267)). It asserts hot-vs-cold equality to 12 decimal places for all four bands — SWIR, MWIR_Cont, MWIR_Plume and LWIR — and positive MWIR_Cont and LWIR for the cold intake. The presence check prevents a vacuous pass from both sides omitting the intake; the positivity checks prevent both sides being zero. My rebuilt probe's ahead section (`artifacts/review-b1-engineout-r2-probe.log`, section A) matches: hot ahead `count=3` (plume, skin, intake) and cold ahead `count=2` (skin, intake), with the intake identical in both (`x=7.5`, SWIR 0, MWIR_Cont 152.99, MWIR_Plume 0, LWIR 118.389 W/sr); the plume is present only hot. The disclosed intake caveat is now locked in by committed tests. F2 closed.

### Round-2 gates and probe results (all at HEAD `338b34a`)

| Gate / probe | Observed |
|---|---|
| Release build | `dotnet build -c Release --no-incremental --nologo -v:minimal`: **0 Warning(s), 0 Error(s)**, exit 0 (`artifacts/review-b1-engineout-r2-build.log`); restored normal build again 0/0 after the invariants run (`artifacts/review-b1-engineout-r2-build-restored.log`) |
| Format | `dotnet format --verify-no-changes`: exit 0 (`artifacts/review-b1-engineout-r2-format.log`; workspace-load warnings on stderr only) |
| Focused EO/IR | `EoIrLiveCouplingTests`: **total=18 passed=18 failed=0 skipped=0**, exit 0 (`artifacts/review-b1-engineout-r2-eoir-tests.log`) |
| Normal full suite | **total=1306 passed=1302 failed=0 skipped=4**, `xunit_seconds=67.073`, exit 0 (`artifacts/review-b1-engineout-r2-tests.log`); green first run, no flake |
| Legacy goldens | filtered `B1LegacyGoldenTests` on restored normal build: **total=14 passed=14 failed=0**, exit 0 |
| `SIM_INVARIANTS=true` | build succeeded 0 warnings / 0 errors (`artifacts/review-b1-engineout-r2-invariants-build.log`); full suite **total=1312 passed=1308 failed=0 skipped=4**, `xunit_seconds=71.93`, exit 0 (`artifacts/review-b1-engineout-r2-invariants-tests.log`); green first run, no allocation flake this round |
| Config gate | `verify-configs configs/`: `config-set-hash=0x9e3ec49cd3871533 airframes=4`, exit 0 before and after restoring normal build (`artifacts/review-b1-engineout-r2-verify*.log`); `configs/` diff e1f3481..338b34a empty |
| Probe | rebuilt probe against the Round-2 `SimCore.dll`; full output `artifacts/review-b1-engineout-r2-probe.log`. Engine-out sections A, D and E are unchanged from Round 1: cold nozzle ambient greybody exact, plume absent when empty, hot through `remaining=0.004600 kg` at tick 8 and cold at `remaining=0` tick 9, one-ULP remaining hot at spawn and cold after the exhausting tick, persistence still 330 bytes and runtime flags read back false. |

### Round-2 limits / residual notes

- Manual recheck only; no Pi `review_run` and no Moldarium outcome recorded by me. The report is uncommitted in the working tree for the lead to commit with the next change per the review rule.
- Round-2 validation is scoped to the two-file delta and its interaction with the engine-out behavior already probed in Round 1; the probe is a scratch artifact under ignored `artifacts/` and is not part of the deliverable. No new production runtime code path was added beyond the validation-order move. No new findings, and no open Round-1 finding remains.
