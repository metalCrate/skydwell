# Adversarial inspection — Phase 2 (Ordnance, Ballistics & Terminal Lethality)

- **Inspected state:** `HEAD` `6435889` (Phase 2 implementation through `b70c74d`; Phase 2 code is unchanged by the later Phase 3A commits).
- **Scope:** Phase 2A–2J against `Docs/ROADMAP.md`, `Docs/CONTRACTS.md`, `Docs/ORDNANCE_SCHEMA.md`, `Docs/AIRFRAME_SCHEMA.md`, `Docs/CSHARP_MILSIM_RULES.md`, the Phase 2 task notes/handoffs, and the implementation in `SimCore`, `SimCli`, and `SimTests`.
- **Baselines checked:** 2A–2E table/station aerodynamics and inertia; 2F–2G 6-DOF unguided/guided ordnance; 2H 3-DOF ballistic/decoys; 2I terminal lethality; 2J offline DLZ baking and lookup.
- **Verification limit:** static inspection only. No build/test/format command was run; this report is the only file written. Prior review findings and handoff status notes were read but not treated as proof of correctness.

## Findings

### F1 — Medium/High (roadmap compliance) — Automatic failure `.replay` emission is still not wired into the simulation

Locations:
- `SimCore/SimWorld.cs:241-249` (`AdvanceSteps` calls `ResolveFuzesAndLethality`)
- `SimCore/SimWorld.cs:294` (`ResolveFuzesAndLethality` is an empty stub)
- `SimCore/TerminalLethality.cs:180-320` (`RunShot` / `EvaluateShotAndDumpOnFailure` only write when a caller supplies a `Stream`)
- `Docs/ROADMAP.md:74` (exit gate: "failing shots automatically emit a `.replay` dump")
- `Docs/ROADMAP.md:72` (implementation status claims `Stream`-based failure dumps)

Issue: `SimWorld.ResolveFuzesAndLethality()` does nothing during `AdvanceSteps`. There is no production caller that invokes `TerminalLethality.RunShot` or `EvaluateShotAndDumpOnFailure` with a failure stream; the only production caller of `RunShot` is `SimCli/DlzBaker.cs:302`, which passes no stream. A shot failing during a normal `AdvanceSteps` run emits no replay at all. The contract was rewritten to require a caller-supplied `Stream`, which is a reasonable decoupling choice, but the roadmap exit gate still says the dump is automatic and the implementation-status line does not reconcile that gate.

Impact: the Phase 2 exit gate is not satisfied as written; a user running the simulation gets no failure artifact unless external tooling explicitly wraps every shot in `RunShot` with a stream.

### F2 — Medium — `TerminalLethality` contains undocumented range/area floors that change the stated inverse-square model

Locations:
- `SimCore/TerminalLethality.cs:117` (`double rEff = Math.Max(cpa.MissDistanceM, 0.25);`)
- `SimCore/TerminalLethality.cs:136-138` (`areaAtRange = Math.Max(solidAngle * rEff * rEff, 1e-3);`)
- `Docs/CONTRACTS.md:589` (documents inverse-square range and explicitly says "no artificial speed floor", but says nothing about a range or area floor)

Issue: Miss distances below `0.25 m` are clamped to `0.25 m`, and fragment area is independently clamped to `1e-3 m²`. A direct hit at zero miss distance therefore receives the same fragment density as a `0.25 m` miss, and the `1e-3` floor can dominate for very small accepted half-angles or very close detonations. Neither floor is frozen in `Docs/CONTRACTS.md` or `Docs/ORDNANCE_SCHEMA.md`.

Impact: near-direct-hit lethality is not following the documented `1/r²` density law; numerical results depend on an undocumented constant. Tests only cover `2.5 m` and `8 m` belt offsets, so neither floor is exercised.

### F3 — Medium — DLZ bracket probing can miss entire valid firing windows and silently bake `0/0/0`

Locations:
- `SimCli/DlzBaker.cs:370-389` (`FindFirstAndLastHit`, `BracketSamples = 16`)
- `SimCli/DlzBaker.cs:391-421` (R_max search)
- `SimCli/DlzBaker.cs:423-455` (R_ne search)
- `SimCli/DlzBaker.cs:457-480` (R_min search)
- `SimCli/DlzBaker.cs:483` (returns `rMin`, `rNe`, `rMax`, with no sentinel distinct from a valid zero bracket)
- `SimCore/DlzTable.cs:44-58` (accepts all-zero brackets)

Issue: `FindFirstAndLastHit` always probes only 17 evenly spaced points between `MinRangeM` and `MaxRangeM`. If the valid intercept interval is narrower than one probe spacing and does not contain a probe point, no probe hits and `rMax`/`rNe`/`rMin` remain zero. For example, a grid with `min_range_m = 0`, `max_range_m = 100 km` and a missile whose lethal interval is roughly `2–5 km` has probes at `0`, `6.25`, `12.5`, ... km; the valid `2–5 km` interval lies entirely between probes `0` and `6.25 km` and is reported as no shot. The same coarse probing can miss a narrow `R_min` or evading `R_ne` window. All-zero brackets also remain indistinguishable from a legitimate zero-range result after 5D interpolation.

Impact: baked DLZ data can report no-shot or understate ranges for realistic configurations with large search bounds or narrow energy/arming windows. The current tests use moderate `0.5–15 km` grids whose ranges are wide relative to probe spacing and do not test this failure mode.

### F4 — Medium — DLZ grid YAML validation is not strict and `search_steps` / flight-horizon parsing can silently alter input

Locations:
- `SimCli/DlzBaker.cs:40-71` (`ParseGrid` reads fields directly)
- `SimCli/DlzBaker.cs:54` (`(int)Math.Round(ReadNumber(..., "search_steps"))`)
- `SimCli/DlzBaker.cs:144` (`(int)Math.Ceiling(grid.MaxFlightS / grid.Dt)`)
- `SimCli/ConfigBaker.cs:318-322` (`Fields.Finish` strict unknown-key pattern used by other authoring paths)

Issue:
1. `ParseGrid` never rejects unknown keys at the root or inside `warhead`; a typo such as `max_flight_s` misspelling or extra key is silently ignored, unlike the `Fields`-based baker used for all other YAML assets.
2. `ParseGrid` does not run `ValidateYamlStructure`, so anchors/aliases/explicit tags and excessive nesting accepted by the YAML loader are not rejected consistently with other assets.
3. `search_steps` is parsed as a floating-point number and rounded (`1.5` becomes `2`) even though the schema calls it an iteration count; `NaN`/`Infinity` parsing paths depend on integer-cast behavior before validation.
4. `maxSteps = (int)Math.Ceiling(MaxFlightS / Dt)` is not bounded or overflow-checked. Both fields are only validated as finite positive, so a very large `MaxFlightS` or tiny `Dt` can overflow the `int` conversion, silently producing an unusable/huge `maxSteps` instead of a validation error.

Impact: malformed grid YAML can pass validation, non-integer iteration counts are silently changed, and extreme but finite parameters can produce undefined `maxSteps`.

### F5 — Medium — DLZ loader does not enforce the baker's `MaxDlzCells` safety bound

Locations:
- `SimCli/DlzBaker.cs:209-212` (`MaxDlzCells = 500_000` enforced only in `DlzBaker.ValidateGrid`)
- `SimCore/SimDef.cs:463-516` (`ReadDlz` checks only that cell count fits `int` and payload length)

Issue: A crafted or hand-written `dlz.simdef` pack can contain up to `MaxPackBytes / 24` cells (roughly 699,000 cells for a 16 MB pack with minimal axes), exceeding the baker's 500,000-cell cap. `ReadDlz` accepts and allocates it (`new DlzRangeBracket[totalCells]` and copies), so runtime loading is not bounded by the same documented production guard.

Impact: inconsistent acceptance between `SimCli bake-dlz` and `SimDef` loading; large malformed packs can allocate more memory than intended. Existing overflow tests only exercise `uint` axis-count overflow, not the 500,000-cell cap.

### F6 — Low/Medium — Stored TVC deflection state can violate the `tvc_max_rad` cone

Locations:
- `SimCore/OrdnanceDynamics.cs:289-292` (`Slew` clamps each TVC axis independently)
- `SimCore/OrdnanceDynamics.cs:299-308` (force path computes vector magnitude and clamps it)
- `SimCore/OrdnanceDynamics.cs:357-361` (stores the pre-vector-clamp `tvcPitch`/`tvcYaw`)
- `Docs/CONTRACTS.md:579` ("Fin steering and TVC gimbal deflections are rate-limited and clamped")

Issue: `tvcPitch` and `tvcYaw` are each separately clamped to `±TvcMaxRad` by `Slew`, so when both are nonzero the stored gimbal magnitude can reach `sqrt(2) * TvcMaxRad`. The force calculation silently clamps the magnitude to `TvcMaxRad` for the current tick, but `OrdnanceGuidanceState` retains the larger axis values and feeds them into the next tick's slew/state. Snapshot/serialization therefore expose a gimbal deflection outside the documented clamp even though the applied force is clipped.

Impact: state invariants/diagnostics and any future consumer of `OrdnanceGuidanceState.TvcPitchRad/TvcYawRad` can see an out-of-envelope deflection; a proper radial clamp should be applied before storing and slewing.

### F7 — Low — `TerminalLethality.RunShot` requires a guided world, narrowing the documented decoupled API

Locations:
- `SimCore/TerminalLethality.cs:210` (`world.SetOrdnanceTrack(...)`)
- `SimCore/SimWorld.cs:138-143` (`SetOrdnanceTrack` throws unless `ordnance.Definition.Guidance is not null`)
- `Docs/CONTRACTS.md:589` (describes `TerminalLethality` as a decoupled evaluation module)

Issue: `RunShot` always calls `SetOrdnanceTrack`, even when called for a non-guided ordnance asset, which throws `InvalidOperationException`. The contract describes terminal lethality as decoupled from guided ordnance and the 2I tests only exercise guided assets. If a caller uses a plain unguided bomb/rocket world with `RunShot`, the call fails before any flyout occurs.

Impact: the API is narrower than the contract wording; a simple guard or an unguided branch is needed if decoupled lethality is intended to apply to all ordnance.

### F8 — Low — Public evaluation helpers do not validate nonfinite flight time/Mach inputs

Locations:
- `SimCore/OrdnanceDefinition.cs:326-370` (`EvaluateCd`, `EvaluateMassKg`, `EvaluateThrustN`)
- `SimCore/BallisticDefinition.cs:139-178` (`EvaluateCd`, `EvaluateAreaM2`, `EvaluateActive`, `EvaluateIntensity`)

Issue: These public methods accept `double.NaN`/infinity without throwing. For example, `EvaluateCd(double.NaN)` falls through to the last drag-curve Cd; `EvaluateMassKg(double.NaN)` behaves as zero burned time; `EvaluateThrustN(double.NaN, ...)` returns `0`; `EvaluateAreaM2(double.NaN)` returns NaN through `Math.Clamp`. Internal callers generally pass finite state, but these are public surfaces on the frozen definitions and do not follow the project's finite-validation pattern used elsewhere.

Impact: invalid queries can silently return edge values rather than being rejected; tests do not cover nonfinite inputs on these APIs.

### F9 — Low — Gaussian dispersion magnitude semantics are ambiguous and the test does not pin them

Locations:
- `SimCore/BallisticDynamics.cs:81-97` (two independent Box-Muller components `d1`, `d2` scaled by `sigmaRad`)
- `Docs/ORDNANCE_SCHEMA.md:131` (`dispersion_rad`: "nonnegative finite 1-sigma Gaussian angular spread")
- `SimTests/BallisticTests.cs:112-133` (checks radial RMS only within `0.003..0.010` for `sigma = 0.005`)

Issue: Applying two independent Gaussian components with per-axis sigma `sigmaRad` makes the radial angular RMS `sqrt(2) * sigmaRad` (about `0.00707` for `0.005`), not `sigmaRad`. The schema phrase "1-sigma Gaussian angular spread" can reasonably mean either per-axis or radial sigma; the test's broad `0.003..0.010` range accepts both and therefore does not lock the intended convention.

Impact: dispersion is a documented physical parameter whose statistical magnitude is under-specified and under-tested; different downstream implementations could disagree by ~41% in RMS angle.

### F10 — Low (documentation drift) — Phase 2E handoff still reports fixed coverage gaps as open

Locations:
- `Docs/Handoffs/PHASE_2E_TABLE_FLIGHT.md` (says 2C-001 and 2D-003 remain open)
- `SimTests/InertiaCouplingTests.cs:114-151` (`MalformedSchemaNineIsRejectedInsideTheDefinition`)
- `SimTests/AerodynamicTablesTests.cs:142-180` (`BinaryTermMetadataBreakpointsAndValuesAreValidated`)

Issue: The current tests now cover malformed schema 9 payload rejection and binary term metadata/breakpoint/value corruption, but the Phase 2E handoff still states those two gaps remain open. This is stale process documentation rather than a code defect.

Impact: reviewers and handoff readers can misjudge remaining Phase 2 coverage from the handoff alone.

## Phase 2A–2E notes

The station/table aero representations, AeroTables multilinear interpolation, moment-reference transfer, product-of-inertia paths, control-law integration, and ground/gear interactions inspected in 2A–2E match the frozen contract descriptions in the main code paths. The synthetic table tests cover uneven axes, rate terms, alpha/beta flags, moment transfer, fuel CG movement, surface deflections, snapshot/scratch hashing, and zero-allocation flight. No additional blocking code defect was found in 2A–2E beyond the stale handoff status in F10.

## Verdict

**Phase 2 weapons stack is substantially implemented and passes the documented behavior in its covered cases, but it is not fully aligned with the roadmap/schema yet.** The largest gaps are F1 (automatic replay exit gate not wired), F2 (undocumented lethality floors), F3/F4/F5 (DLZ bake validity, strict parsing and loader bounds), and F6 (stored TVC state violating its clamp). F1–F4 should be addressed and covered by tests before treating the Phase 2 exit gates as met.
