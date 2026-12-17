# Adversarial inspection — Phase 0 and Phase 1

- **Inspected state:** `HEAD` `6435889` (later Phase 2/3 commits add pack roles and roles `4`–`6`; this report reviews the Phase 0 scaffold and Phase 1 world/asset/flight portions at this tree).
- **Scope:** Phase 0A documentation review and Phase 0B headless bootstrap; Phase 1A–1S world services, YAML→`.simdef` baking/loading, station and table airframes, tail/engine lag, fuel, control laws, thrust table, induced-drag basis, ground effect, landing gear, performance/EM tools, replay gates, and shared reference checks.
- **Baselines checked:** `Docs/ROADMAP.md`, `Docs/CONTRACTS.md`, `Docs/AIRFRAME_SCHEMA.md`, `Docs/CONVENTIONS.md`, `Docs/CSHARP_MILSIM_RULES.md`, `Docs/BUILD_ENFORCEMENT.md`, `Docs/design/SIMPLIFIED_FM.md`, `Docs/design/MILSIM_R_OTHER.md`, the Phase 0/1 task and handoff files, and the repository implementation/tests.
- **Verification limit:** static inspection only. No build, test, format, analyzer-fixture or replay command was run. Local verification results quoted from handoffs are not treated as proof of the current tree. This report is the only file written.

## Findings

### P0-1 — Medium (build-enforcement gap) — Only `.Where()` is explicitly banned/tested; the rest of the LINQ ban is unenforced

Locations:
- `BannedSymbols.txt:1,27-28` (bans `System.Linq` namespace plus explicit `Enumerable.Where` overloads)
- `SimCore.Analyzers/HotPathStringAnalyzer.cs:22-38` (only string interpolation/concat syntax diagnostics)
- `SimTests/AnalyzerFixtures/Verify.ps1:6-15` (only a `Linq`/`.Where()` fixture)
- `Docs/CSHARP_MILSIM_RULES.md:63-67` (hot-path ban includes `.Where()`, `.Select()`, `.Any()`, `.OrderBy()`, `.ToList()`, `.ToArray()`)
- `Docs/Handoffs/PHASE_0B_BOOTSTRAP.md` (notes that the namespace ban alone did not catch `Where`, so explicit entries were added)

Issue: the explicit `Enumerable.Where` entries were added only for the two `Where` overloads exercised by the fixture. `.Select()`, `.Any()`, `.OrderBy()`, `.ToList()`, `.ToArray()` and other LINQ methods are not in `BannedSymbols.txt`, and the custom analyzer does not inspect them. The Phase 0B handoff states that the `N:System.Linq` namespace entry did not catch `Where`; therefore the equivalent entries for the remaining LINQ surface cannot be assumed to catch those calls either. The fixture suite only proves `Where` fails.

Impact: hot-path code in `SimCore` can compile with LINQ allocations after Phase 0B has passed, contradicting the C# hot-path rules and the Phase 0B enforcement evidence. The fixture matrix also does not cover the full list in the rule.

### P0-2 — Low/Medium (invariant gate gap) — The invariant sweep checks only `Position`, not the rest of mutable simulation state

Locations:
- `SimCore/SimWorld.cs:298-306` (`FlushLifecycleAndLog` checks only `Position.X/Y/Z` under `SIM_INVARIANTS`)
- `Docs/CSHARP_MILSIM_RULES.md:177` (requires finite state, positive mass, quaternion norm error below `1e-6`, and positive-definite tracker covariance under `SIM_INVARIANTS`)
- `SimTests/ScaffoldTests.cs:162-171` (negative fixture injects NaN into `Position` only)
- `SimCore/FlightDynamics.cs:299-307` (`FlightDynamics.Prepare` validates finite flight state)

Issue: `SimWorld.FlushLifecycleAndLog` performs a position-only finite check. It does not sweep velocity, quaternion, body rates, fuel, thrust/control state, RNG/event data, or ordnance/ballistic state; nor does it assert positive mass, quaternion norm error, or positive-definite tracker covariance. `FlightDynamics.Integrate` independently throws if its next state contains nonfinite values, but that is not a general invariant sweep and does not cover all state surfaces (scaffold input, snapshot-injected ordnance/ballistic state, future trackers). The only invariant fixture injects NaN into `Position`, so the missing checks are not detected.

Impact: the Phase 0B/Phase 1 invariant gate is narrower than the documented rule; malformed non-position state can evade the dedicated invariant sweep outside paths with local guards. The fixture should inject nonfinite values into velocity/quaternion/rates and assert mass/quaternion checks as those subsystems exist.

### P0-3 — Low (input validation inconsistency) — Scaffold and non-flight worlds do not validate `PlayerInput`

Locations:
- `SimCore/SimWorld.cs:229-249` (`AdvanceSteps` validates `input` only when `world.flight is not null`)
- `SimCore/SimWorld.cs:290-291` (scaffold consumes `input.ThrottleLin` directly without clamping)
- `Docs/CONTRACTS.md:285` (player stick axes are normalized to `[-1,1]` and throttle to `[0,1]`)

Issue: a scaffold world accepts `ThrottleLin = NaN` or an out-of-range value and propagates it directly into `Position`; the flight path clamps stick/throttle in `FlightDynamics`/`ControlLaws`, but the scaffold path does not. `AdvanceSteps` rejects nonfinite input only for flight worlds and never clamps or rejects scaffold input. The invariant build catches only the resulting nonfinite position after mutation, while Release silently stores it.

Impact: input-domain validation is inconsistent across world modes and the scaffold can enter an invalid state in Release. Either validate/clamp at the batch boundary for every mode or document that scaffold callers own validation and add a test.

### P0-4 — Low (tooling) — `Verify.ps1` declares PowerShell 7.0 while using a 7.3 feature

Locations:
- `SimTests/AnalyzerFixtures/Verify.ps1:1` (`#Requires -Version 7.0`)
- `SimTests/AnalyzerFixtures/Verify.ps1:4` (`$PSNativeCommandUseErrorActionPreference`, a PowerShell 7.3+ feature)

Issue: this was noted as non-blocking in review #26; the file still declares a 7.0 floor while relying on a variable whose behavior is defined only from 7.3 onward. On 7.0–7.2 the assignment is inert, and the `$LASTEXITCODE`/output checks may behave differently around native failures.

Impact: the analyzer fixture procedure is not guaranteed to behave as documented on its declared minimum PowerShell version. Raise the requirement to 7.3 or remove the dependency.

### P1-1 — High (roadmap acceptance) — Phase 1 is not closed against its exit gates; the calibrated reference-aircraft acceptance remains unmet

Locations:
- `Docs/ROADMAP.md:23,43-59` (Phase 1 deliverable: two calibrated reference airframes; exit gates: headless EM/turn curves within targets, wind crab, zero wobble across Mach 0.25–2.0, `0L` determinism)
- `Docs/Handoffs/PHASE_1_READINESS.md:3-12` (Phase 1 remains open; target agreement unverified)
- `calibration/p51d/TARGETS.md` (P-51D frozen `draft`; both roll targets fail; climb fit is calibration, not independent validation)
- `calibration/f16a/TARGETS.md` (F-16A draft incomplete; dataset missing; `SimCli` rejects it)
- `Docs/Handoffs/PHASE_1S_SHARED_CHECKS.md:3-39` (aircraft acceptance deferred, research suspended)

Issue: the roadmap still lists two calibrated reference airframes and calibrated EM/turn target agreement as Phase 1 deliverables/exit gates, while the actual tree contains only synthetic production fixtures, a frozen P-51D draft with failed roll/ceiling targets, and an incomplete F-16A research draft that the loader rejects. The Phase 1S handoff documents a deliberate deferral, but the roadmap has not been reconciled with that decision: it states both the original gate and the deferred acceptance in the same section. Step-response tests are synthetic only and explicitly say they say nothing about a real aircraft at high Mach.

Impact: Phase 1's mandatory exit gate is not satisfied as written. Treating the shared checks as sufficient requires an explicit roadmap/gate amendment; otherwise Phase 1 remains open and cannot honestly be reported as complete.

### P1-2 — High/Medium (roadmap/deliverable gap) — Virtual Instructor and control compression are absent from the implementation

Locations:
- `Docs/ROADMAP.md:52-53` (deliverables include control compression and smoothly saturated Virtual Instructor with `tanh` barrier)
- `Docs/design/SIMPLIFIED_FM.md:89-97,122-129` (high-speed control stiffening `g(v_IAS)` and the Realistic Mouse Aim/Virtual Instructor controller with AoA and sideslip/spin suppression)
- `SimCore/ControlLaws.cs:6` (modes are only `Direct`, `Sas`, `Fbw`)
- `Docs/Handoffs/PHASE_1J_CONTROL_LAWS.md:5` (explicitly defers Virtual Instructor, runtime mode switching, and control compression)

Issue: no aim/attitude-command Virtual Instructor layer exists, no sideslip/spin-suppression instructor path exists, and no speed-dependent control-compression multiplier or schema field exists. The FBW soft AoA/load-factor limits in `ControlLaws` are only the fly-by-wire command shaping, not the Virtual Instructor deliverable described by the roadmap and design note. `AirframeDefinition`/YAML have no sensitivity, effective-speed or power-loss parameters for control compression.

Impact: the Phase 1 flight-model/control deliverable is incomplete for two roadmap items, and the F-16A/Mouse-Aim behavior the research note expects cannot be represented by the current asset schema.

### P1-3 — Medium (exit-gate/test validity) — Step-response acceptance passes only with a test-only extended gain schedule; the production fixture/config can still limit-cycle

Locations:
- `Docs/ROADMAP.md:57` (exit gate: pitch/roll step-response tests show zero limit-cycle wobble across Mach 0.25–2.0)
- `Docs/Handoffs/PHASE_1P_ENERGY_AND_STEP_RESPONSE.md:5-17` (records FBW pitch limit-cycle at Mach 1.2 and SAS roll ringing at Mach 1.2–2.0 with the control-law fixture; tests extend the schedule and keep the failure as a negative case)
- `SimTests/StepResponseTests.cs:44-50,134-140,176-181` (`ScheduledControl` adds test-only knots up to 300 kPa; `GainsThatDoNotFall...` and `RollDampingThatDoesNotFall...` assert the default fixture fails)
- `SimCore/ControlLaws.cs:86-109`, `SimCli/ConfigBaker.cs:1004-1028` (schedule interpolation/validation; only strict decrease at supplied knots is checked)

Issue: the passing step-response cases do not test the production/default control schedule; they replace it with knots invented in the test file. `ControlSystem` and the baker accept a schedule that is stable only at low dynamic pressure, and nothing validates stability above the last knot (the contract explicitly says the last knot is not an operating envelope). The known failure cases prove the test catches the failure, but leave the roadmap exit gate unproven for the actual fixture and for any calibrated aircraft. The synthetic fixture also lacks compressibility, as the handoff notes.

Impact: the Phase 1 exit gate is satisfied only for an artificial extended schedule; a production airframe can pass baking and fail the actual Mach 0.25–2.0 oscillation requirement. The schema needs an envelope/max-q rule or a validated schedule and a test against the production fixture, or the roadmap gate must be re-scoped.

### P1-4 — Medium (validation boundary) — `ConfigBaker.Bake`/`BakeDirectory` can return invalid airframe and thrust-table packs; validation is deferred to the runtime loader

Locations:
- `SimCli/ConfigBaker.cs:20-54` (`BakeDirectory` returns baked dictionaries without loading/validating them)
- `SimCli/ConfigBaker.cs:56-121` (`Bake` writes header/body; only `gear` triggers `SimDef.Load` at `174-177`)
- `SimCli/ConfigBaker.cs:644-791` (`WriteAirframe` writes station values without constructing `AirframeDefinition`; `WriteThrustTable` writes rows/counts without ordinate checks)
- `SimCli/ConfigBaker.cs:953-982` (`WriteThrustTable` writes whatever counts/multipliers YAML supplied)
- `SimTests/AirframeTests.cs:130-135` (test expectation demonstrates `ConfigBaker.Bake` succeeds and `SimDef.Load` is what rejects `mass_kg: -1`)
- `Docs/CONTRACTS.md:364-365` (baker must bake finite physical values and validate role schemas)

Issue: the baker validates YAML syntax and many field shapes but for station airframes does not run `AirframeDefinition` validation, and for thrust tables does not validate knot counts/ordering/finiteness before writing. `ConfigBaker.Bake` returns bytes for invalid mass/inertia/thrust-table data; only `VerifyDirectory`/`PublishDirectory` or a later `SimDef.Load` rejects them. A caller using the documented `Bake`/`BakeDirectory` programmatic API can therefore publish or feed invalid packs that fail only at runtime loading.

Impact: validation is not at the promised authoring boundary; error reporting and deterministic-bake guarantees depend on which entry point is used. Constructing the definition (or invoking the same validation) before returning from `Bake`/`BakeDirectory` would make both APIs consistent. (`verify-configs` and `bake-configs` do eventually load, so the CLI happy path is safer than the public baking API.)

### P1-5 — Low/Medium (terrain contract edge) — Exact tangency can be returned as clear because the occlusion test is strict

Locations:
- `SimCore/PlanarTerrainService.cs:89-126` (`RaycastLos` returns `default` when `Clearance(start,end,curvature,high) > 0`; bisection only starts when that value is `<= 0`)
- `Docs/CONTRACTS.md:356` (earliest parameter with clearance at or below zero, including tangency, is occluded)
- `SimTests/WorldServiceTests.cs:46-69` (tests vertical hit, clear level chord, curved chord, zero-length endpoint, endpoint hit, miss; no exact-tangency case)

Issue: for a segment whose clearance just touches zero at its interior minimum, rounding in `Clearance(..., high)` can produce a tiny positive value and return the clear default before any bisection. The contract explicitly includes tangency as occluded, and the existing tests do not exercise the tangent boundary.

Impact: a geometrically tangent LOS can be classified clear at the boundary, affecting RF/terrain LOS edge behavior. A tolerance or an explicit tangent check with a test is needed; this is a narrow numerical edge, not a general raycast failure.

### P1-6 — Low (test/CI coverage) — Shared reference checks are opt-in skips and are not exercised by normal CI

Locations:
- `SimTests/SharedTableTests.cs:48-56` (`ReferenceFactAttribute` sets `Skip` unless `SKYDWELL_REFERENCE_ROOT` is set)
- `Docs/Handoffs/PHASE_1S_REPRODUCTION.md` (instructions require a private/untracked reference root; hosted CI is not used for these references)
- `.github/workflows/asset-pipeline.yml` and `.github/workflows/analyzer-fixtures.yml` (no reference-root workflow)

Issue: the four reference series checks (Mach series, provisional lateral traces, subsonic pitch damping, elevator curves) are skipped in the ordinary test run and require locally supplied, untracked CSVs. Hosted verification covers the synthetic table/asset checks but never the reference checks.

Impact: Phase 1S reference verification is not a repeatable CI gate and can silently evaporate if the private directory is missing or changed; the handoff/skip behavior is documented, but the repository has no failing check to distinguish "not run" from "passed".

## Phase 0/1 positive observations

- The ISA atmosphere implementation matches the contract's clamped 0–20,000 m geopotential profile, reference rows, wind interpolation/endpoint holding, deterministic gust taper and zero-allocation query requirements on the paths inspected.
- The planar terrain service implements the effective-radius chord correction, first-hit ordering, endpoint/zero-length behavior and bounded domain checks as specified; terrain query allocation is covered by tests.
- The Phase 0B RNG vectors, frame fixtures, stale-handle retirement, ring FIFO/drop counter, snapshot header rejection, scratch copy, and warmed allocation tests exercise the reviewed contract surfaces. The asset loader's envelope checks, section ordering, optional-section skipping, path normalization and config-hash framing match the approved Phase 1A contract in the inspected code.
- The Phase 1 station/table airframe, lag, fuel, thrust-table, induced-drag, ground-effect and gear implementations match the documented payload layouts and state/hash conventions on the inspected paths. The frozen replay gates cover the synthetic extensions and the P-51D draft baseline tests preserve the explicitly frozen draft results.

## Verdict

**Phase 0B passes its core scaffold behavior on the covered paths, but its enforcement evidence is incomplete (P0-1 through P0-4). Phase 1 is implemented as a deterministic synthetic flight-model stack, but it is not closed against the roadmap: the calibrated reference-aircraft acceptance and control-compression/Virtual-Instructor deliverables are missing, and the step-response gate is proven only with a test-only gain schedule (P1-1 through P1-3). Before claiming Phase 1 complete, reconcile the roadmap gate with the accepted Phase 1S deferral and decide whether Virtual Instructor/control compression are required for Phase 1 or a later slice.**
