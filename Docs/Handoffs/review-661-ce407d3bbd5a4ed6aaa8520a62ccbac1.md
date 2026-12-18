# Automated review

Commit: 70fba425ac4e2284c5f0ee60eab76a1f99e22e93

Model: openrouter/deepseek/deepseek-v4.1-flash-1214 (high)

APPROVED

# Independent recheck — Phase 3E batch B19 F1 (review #658)

## Scope
Recheck of commit `70fba425ac4e2284c5f0ee60eab76a1f99e22e93` over previously reviewed `568ca0ddc4c82421939d515e9732424ba9262bce` (batch base `fc34b31a31304c6bbc00ecd1d822aea828ca6a10`), covering the single Medium finding F1 from review #658: designated-track expected-range-rate association in `SimWorld.Rf` silently disabled world VGPO range-rate consistency when `DesignatedTrackId != 0` and `DesignatedTargetHint == default`.

## Findings
None. F1 is resolved and no regression was found.

## Verified aspects
- **Association fix (`SimCore/SimWorld.Rf.cs:821-833, 1192-1226`):**
  - `ResolveDesignatedTargetHint` gives explicit `DesignatedTargetHint` precedence, returns `default` for `TrackId == 0`, otherwise scans the slot's tracks for the matching `TrackId` with a non-default `LastTargetHint`.
  - `DetectionHasExpectedTrackRangeRate` associates the expected rate to matching detections, and falls back to whole-dwell legacy association when a nonzero `DesignatedTrackId` yields no resolvable handle. A legal command can no longer silently drop VGPO consistency for every detection.
  - `SimWorld.Rf` passes the slot's `tracks` span (line 740) into both `ResolveExpectedTrackRangeRate` and the new resolver, then sets `ExpectedTrackRangeRateMps` and `HasExpectedTrackRangeRate` per detection before calling the per-detection `CounterCountermeasureGate.Evaluate` overload.
  - `PkEngagement` per-detection wiring is unchanged and still sets expected rate/flag on its detection scratch.
- **Regression test (`SimTests/ReferenceConfigTests.cs:544-611`):** `DesignatedTrackIdWithoutHintResolvesTargetAndGatesItsVgpoDetection` covers explicit-hint precedence, missing-hint derivation from `TrackSlot.LastTargetHint`, `TrackId 0` behavior, unresolved whole-dwell fallback, and matched/unmatched detection association, then runs both detections through the per-detection CCM overload: designated target VGPO detection is rejected with `KinematicGateMismatch`, while the unrelated no-expectation detection is accepted and Doppler-shifted.
- **Docs/checklist consistency:** `Docs/CONTRACTS.md` narrative, `Docs/design/R2D1_OBSERVABLE_CCM_FIELDS.md`, and `Docs/Tasks/PHASE_3E_REALISM_FIX_CHECKLIST.md` describe the explicit-hint-then-`LastTargetHint` fallback and the unresolved whole-dwell behavior consistently. #26 is not prematurely marked fully verified; checklist remains awaiting recheck.
- **No unintended source changes:** diff over `568ca0d` is limited to `SimCore/SimWorld.Rf.cs`, `SimTests/ReferenceConfigTests.cs`, docs/design note, checklist, and the review #658 handoff report. No public contract/schema/serialization/hash changes.

## Independent verification run
- Focused tests `ReferenceConfigTests|FrontEndEccmTests`: **32 passed, 0 failed** (11 Reference + 21 FE).
- Full Release standard suite (normal build): **488 total, 484 passed, 4 skipped, 0 failed**.
- Full Release with `-p:SimInvariants=true` (clean rebuild): **490 total, 486 passed, 4 skipped, 0 failed**.
- `dotnet build ... -c Release` clean rebuild: **0 warnings / 0 errors**.
- `verify-configs configs/`: `atmospheres=1 terrains=1 config-set-hash=0xf2e7be50c99d562e airframes=3` (matches).
- `monte-carlo-pk`: 19 scenarios / 3800 trials / 76000 dwells, outcome digest `0xae489b757e6733c4` (matches), allocation gate PASS (0 B measured substeps), timing gate PASS (~934.8 ms).
- `dotnet format --no-restore --verify-no-changes`: pass (no changes reported).
- Normal Release build restored after the invariants build; `git status --short` clean.

## Verification limits
- The exported checkout is read-only; no source files were modified.
- The new regression test exercises the internal association helpers and the per-detection CCM overload rather than a full `SimWorld` tick; the `SimWorld.Rf` call site wiring was verified by code inspection (it correctly passes the slot track span and uses both helpers). No functional gap was found in that wiring.
- No benchmark rerun was performed in this recheck; the change only adds a bounded track scan on commands without an explicit hint and the reported perf remains within prior recorded bounds.
