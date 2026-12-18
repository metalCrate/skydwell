# Independent Review Handoff — Phase 3E Batch B67 (first pass)

**Ticket:** review request #943 — Phase 3E batch B67 independent review: optional DLZ evader induced-drag speed bleed during the `R_ne` lateral turn.

**Reviewer:** `qwen-token-plan/deepseek-v4.1-flash-1214` (reasoning high), independent DSH subagent `reviewer-b67`. The configured local-Pi OpenRouter reviewer (`openrouter/deepseek/deepseek-v4.1-flash-1214`, run `1e4538c2bfc9495f8b177088a88af693`) failed before reviewing because credentials were missing or rejected; it produced no report. It was replaced by the independent `qwen-token-plan` reviewer named here, which did not write the work under review.

**Reviewed commit:** `2c9bb1c62dc4b9300a942e66c3b8c7f6c5555151` over base/parent `4e1d309d8dff1c5e57cad6e68d76855e26e3b047`.

**Report commit:** the report-only commit that adds this file; it cites the reviewed candidate SHA above. It contains no functional changes.

**Verdict:** **CHANGES_REQUESTED** — one Low, required, docs-only finding (`B67-F1`); one Low non-blocking documentation-precision finding (`B67-F2`). No functional code defect found.

**Outstanding finding IDs:** `B67-F1` (Low, required, docs-only, owner: Lead); `B67-F2` (Low, non-blocking docs-only wording precision, owner: Lead).

## Verdict

The implementation, validation, state update, legacy-parity reasoning and added tests are correct and non-vacuous. Approval is withheld solely because the candidate corrupts item 2 of the live checklist's `Next action` section. After a docs-only fix of `B67-F1`, the functional scope should be readily recheckable. `B67-F2` is a wording/model-edge clarification and does not require a code change. `#29` remains **Partial** and the full verified count remains **19/35**; B67 is not verified at this revision.

## Findings

### B67-F1 — Low (required, docs-only): Malformed live checklist "Next action" item 2

- **Location:** `Docs/Tasks/PHASE_3E_REALISM_FIX_CHECKLIST.md:131` (`## Next action`, item 2).
- **Observed text:** The line began literally `+—+ \`#29\` remainder— \`#29\` remainder (other higher-order/non-exponential or velocity-colored temporal stochastic drift, ...` instead of a valid numbered item such as `2. **Next candidate B68** — ...`. The ordered list therefore breaks after item 1 and the text contains a duplicated fragment and stray corruption marker.
- **Evidence:** `git diff --unified=2 4e1d309d... 2c9bb1c6... -- Docs/Tasks/PHASE_3E_REALISM_FIX_CHECKLIST.md` shows the old valid item 2 was replaced with this line. `git grep -n -E '^\+|—\+|\+—'` over the changed docs finds this corruption at this line only.
- **Impact:** The live recovery/index document's `Next action` is malformed and misleading. No code, status count or verification claim is affected; lines 3, 26-28, 88 and 130 correctly identify B67 as a candidate pending review, `#29` as Partial and 19/35 as fully verified.
- **Required fix:** Restore a properly numbered item 2 with the `#29` remainder/candidate cursor text, removing the `+—+ ... remainder— ` corruption and duplicate fragment.

### B67-F2 — Low (non-blocking documentation precision / model-edge disclosure): "Speed floors at zero" vs. the `speed <= 1` guard freezing residual speed

- **Locations:** `Docs/design/R3C_DLZ_CONSTRAINTS.md:642-643` ("The speed floors at zero (the next tick's guard then gives no turn and no further bleed)"); related summary wording at `Docs/ORDNANCE_SCHEMA.md:324` and `Docs/CONTRACTS.md:622`.
- **Actual code behavior:** `SimCli/DlzBaker.cs:176-184` correctly returns `max(0, speed - a_bleed*dt)` and `SimCli/DlzBaker.cs:657-662` sets `turnRateMax = 0` when `speed <= 1.0`. If a bleed step from `speed > 1` lands in `(0, 1]`, the next tick yields `deltaH == 0`, so the helper's `headingDeltaRad == 0` guard stops both turning and bleeding while speed remains permanently nonzero. This matches the intended "no bleed at `speed <= 1` guard" requirement and is **not** a code defect.
- **Illustrative evidence:** Numerically replicating the exact loop update with `g0 = 9.80665`, `evasion_accel_g = 5`, `dt = 1/60 s`, initial speed `272 m/s`, initial heading error `pi rad`, `k = 3.5 m/s^2/g^2` reaches `speed ≈ 0.75 m/s` with heading still `≈ 0.238 rad` and then freezes; `k = 4.0` similarly leaves `speed ≈ 0.333 m/s`, heading `≈ 0.50 rad`. This is a generic parameter check, not a specific baked fixture cell.
- **Recommendation (non-blocking):** Qualify the design-doc sentence to say the helper clamps at zero if the decrement reaches/crosses zero, while the `speed <= 1 m/s` guard can otherwise leave a residual speed in `(0, 1]` with turn and bleed disabled. No code change is requested.

## Scope and independence

Independent adversarial review of B67 as a further partial slice of audit `#29` / Phase 3E R3-C. This reviewer did not author or change the work under review. Review was read-only: no tracked repository files were modified, no commits were created, no task logs were updated, and no Moldarium records were written. Working tree remained clean before and after; only ordinary build/test `bin/obj` outputs were generated.

Inspected all 7 files changed by the candidate (`git diff --name-status 4e1d309d... 2c9bb1c6...`): `SimCli/DlzBaker.cs`, `SimTests/DlzTests.cs`, `Docs/design/R3C_DLZ_CONSTRAINTS.md`, `Docs/ORDNANCE_SCHEMA.md`, `Docs/CONTRACTS.md`, `Docs/Tasks/PHASE_3E_REALISM_FIX_CHECKLIST.md`, `Docs/Tasks/PHASE_3E_LOG.md` (205 insertions, 36 deletions). Verified parent is `4e1d309d8dff1c5e57cad6e68d76855e26e3b047` and `HEAD` is the candidate SHA. Diff is code+test+docs only; no schema/pack-layout or unrelated production files changed.

## Verified correctness/evidence

- **Config/parsing/default wiring** (`SimCli/DlzBaker.cs:83-84`, `:200-201`, `:262-263`, `:321-322`, `:482-483`): `EvasionInducedDragBleedMps2PerG2` defaults to `0`; `RootKeys` accepts `evasion_induced_drag_bleed_mps2_per_g2`; `ParseGrid` reads `ReadOptionalNumber(...) ?? 0.0` and assigns it; `ValidateGrid` rejects non-finite and negative values. `ParseGrid` wraps the resulting `ArgumentOutOfRangeException` as `InvalidDataException`; direct `Bake` calls the same validation. No other parser/schema path needs the key (no config/fixture references found).
- **Helper math/gates** (`SimCli/DlzBaker.cs:162-185`): uses `GravityMps2 = 9.80665`; returns `speedMps` unchanged when coefficient `<= 0`, `headingDeltaRad == 0` (including `-0.0`), `speedMps <= 0`, or `dtS <= 0`; otherwise computes `a_lat = speed*|deltaH|/dt`, `lateralG = a_lat/9.80665`, subtracts `k*lateralG*lateralG*dt`, and floors with `nextSpeedMps > 0 ? nextSpeedMps : 0.0`. Sign symmetry, quadratic scaling, explicit-Euler subtraction and zero clamp are correct. Validated grid inputs keep the installed path finite/nonnegative.
- **Evading-loop ordering/wiring** (`SimCli/DlzBaker.cs:587-615`, `:618-666`, `:740-746`): non-evading `TryHit` still calls `TerminalLethality.RunShot` exactly as before; `RMax`/`RMin` use `evading:false`, so the bleed cannot leak into them. The evading loop initializes `speed = targetSpeed`, computes `vel` from current `speed`/`headingRad`, computes `turnRateMax = speed > 1.0 ? maxTurnAccel / speed : 0.0`, gets `deltaH = ComputeEvaderHeadingDelta(headingRad, turnRateMax, dt, step*dt, EvasionReactionDelayS)`, gets `nextSpeed = ComputeEvaderNextSpeedMps(speed, deltaH, dt, coefficient)`, sets `nextHeading = headingRad + deltaH`, `nextVel = nextSpeed*(cos nextHeading, sin nextHeading)`, `accel = (nextVel - vel)/dt`, feeds `vel`/`accel` into the existing cue and seeker track inputs, updates `tEnd` with the midpoint `tStart + 0.5*(vel + nextVel)*dt`, and advances both `headingRad` and `speed`. This matches the intended model exactly.
- **Zero-coefficient legacy parity:** When `k == 0`, the helper returns the identical `speed` bit pattern every tick, so `speed` remains `targetSpeed`; `turnRateMax`, `vel`, `nextHeading`, `nextVel`, `accel`, midpoint propagation and cue values use the same expressions and operand order as the parent commit. Diff inspection confirms no other arithmetic in the evading path changed. The test's explicit-zero pack byte comparison against the omitted-key bake (`SimTests/DlzTests.cs:1255-1264`) is non-vacuous for parse/default wiring; parent-vs-candidate arithmetic parity is established by the diff inspection above (the test's `legacyPack` baseline is generated in the same candidate build, not from the parent binary).
- **Reaction-delay / no-turn gating:** During reaction delay the unchanged `ComputeEvaderHeadingDelta` returns `0.0`; `deltaH == 0` makes the helper return `speed` unchanged, so `nextVel == vel`, `accel == 0`, and the target continues straight at its nominal speed. Completed turn reaches heading exactly `0` and yields `deltaH == ±0.0` on the next tick, so no bleed continues. `speed <= 1` sets `turnRateMax = 0`, hence `deltaH == ±0.0` and no bleed; speed `0` stays `0`.
- **Cues/guidance/lethality isolation:** `ComputeEvaderCue` receives the current evader `vel` and forward `accel` as before; its finite-latency back-extrapolation remains the disclosed approximate model for turning arcs, and launch-state hold (`latency >= elapsed`) is untouched. No changes to `TerminalLethality`, guidance laws, `Eva`, `RunShot`, schema or serialization. No RNG calls were added, removed or reordered in the code path; existing downstream RNG-consuming branches can of course execute differently when positive bleed changes evader kinematics/detonation timing, which is the expected downstream effect of changed kinematics rather than a new RNG defect.
- **Docs/log consistency:** `Docs/design/R3C_DLZ_CONSTRAINTS.md` correctly updates the optional-field count to twenty-eight, documents the exact model/gates/zero-coef parity/open limits, and marks B67 as a candidate pending review. `Docs/ORDNANCE_SCHEMA.md:323-325` and `Docs/CONTRACTS.md:622` add the key and invalid-value rules consistently. `Docs/Tasks/PHASE_3E_LOG.md` diff contains only three added rows at lines 298 (Slice log candidate row), 410 (Verification ledger candidate row) and 511 (Performance log candidate row); no prior evidence row was modified or deleted. Checklist/design/log consistently keep B67 "candidate pending independent review", `#29` Partial and full count 19/35. Only `B67-F1` corrupts a changed live line; `B67-F2` is the noted wording precision issue.

## Tests run and results

All commands were run from the candidate checkout with `HEAD = 2c9bb1c62dc4b9300a942e66c3b8c7f6c5555151`.

| Check | Command | Result |
|---|---|---|
| Whitespace/diff check | `git diff --check 4e1d309d8dff1c5e57cad6e68d76855e26e3b047 2c9bb1c62dc4b9300a942e66c3b8c7f6c5555151` | exit `0`, no output |
| Release build | `dotnet build -c Release -m:1 -nodeReuse:false --no-restore` | Build succeeded, **0 warnings / 0 errors** |
| Clean Release rebuild | same with `-t:Rebuild` | Build succeeded, **0 warnings / 0 errors** (4.45 s elapsed) |
| Focused test | `dotnet SimTests/bin/Release/net8.0/Skydwell.XunitRunner.dll SimTests/bin/Release/net8.0/SimTests.dll DlzOptionalBatteryAndLethalKillConstraintsNarrowEngagementEnvelope` | **1/1 passed**, 0 failed, 0 skipped; xunit 55.066 s / wall 55.139 s |
| Full DLZ suite | same runner with filter `DlzTests` | **7/7 passed**, 0 failed, 0 skipped; xunit 62.116 s (re-run after clean rebuild: **7/7 passed**, xunit 65.66 s) |
| Format verification | `dotnet format --verify-no-changes --no-restore` | exit `0` (workspace-load warnings were emitted to stderr but no formatting changes required) |
| Config verification | `dotnet run --project SimCli -c Release --no-build -- verify-configs configs/` | exit `0`; `atmospheres=1 terrains=1 config-set-hash=0xf2e7be50c99d562e airframes=3` |

**Not independently reproduced (rely on lead gate disclosed in the log/design doc):** full standard 518/514/0/4, invariants 520/516/0/4, monte-carlo Pk digest/timing, analyzer fixtures, and n=130 benchmark/performance numbers. The candidate's recorded gate values are consistent with what was reproduced (build 0w/0e, runner discovering 518 tests, DLZ 7/7, config hash/airframes unchanged), but those remaining figures remain lead-reported evidence, not independently regenerated here. VSTest was not run.

## Model/scope limits

- Deterministic 2D level-manoeuvre excess-drag bleed only: proportional to squared achieved lateral load factor, explicit per-tick Euler speed update, zero speed floor. No drag polar, thrust/throttle, density/Mach dependence, stall, altitude loss, diving/3D evasion, energy recovery, or random/variable reaction-time distribution.
- Only the `R_ne` evading `TryHit` loop is affected. Non-evading `RunShot`, `RMax`/`RMin`, guidance/lethality/EVA models, RNG call structure, schema and pack layout are unchanged.
- The existing finite-latency cue back-extrapolation remains approximate over long turning arcs; changed evader kinematics legitimately feed existing cue/guidance/lethality inputs as usual.
- The `speed <= 1 m/s` guard disables turning and bleeding; as noted in `B67-F2`, a strong bleed can leave a residual speed in `(0, 1]` that coasts without further turn/bleed rather than reaching zero. Code matches the intended guard; only the design-doc wording needs qualification.
- With positive bleed, downstream geometry changes (seeker lock timing, detonation timing) can change which existing RNG-consuming branches execute; there are no new RNG calls from this feature.
- Test coverage is meaningful but not exhaustive at integration level: no direct in-loop assertion for a positive coefficient at a completed turn or in the `(0, 1]` residual-speed freeze, and the zero-coefficient pack comparison uses the candidate build's omitted-key baseline; both are covered by helper-branch tests and code inspection, so these are non-blocking observations rather than findings.
- `#29` remains **Partial**; full verified count remains **19/35**; B67 remains a candidate pending approval.

## Closure statement

B67 is **not approved as-is** solely due to `B67-F1` (Low, required, docs-only corruption of the live checklist's `Next action` item 2). No blocking or high-severity code, test, math or state-update defect was found; `B67-F2` is a non-blocking wording/model-edge clarification. Fixing line 131 of the checklist (and optionally qualifying the speed-floor wording) is a docs-only change that should allow approval on recheck without re-reviewing the functional code. B67 is not closed as verified at this revision; `#29` remains Partial and the full verified count remains 19/35.
