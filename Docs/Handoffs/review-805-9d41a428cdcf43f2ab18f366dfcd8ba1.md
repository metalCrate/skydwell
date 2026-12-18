# Automated review

Commit: 8c124191a93b466d8869311b61d630f20641020f

Model: openrouter/deepseek/deepseek-v4.1-flash-1214 (high)

CHANGES_REQUESTED

# Independent Review — Phase 3E Batch B40 (candidate `8c12419`, base `5dbfee1`)

## Scope
Reviewed the test/docs-only change adding RWR/EW-pod causal differential outcome verification for the B37 own-ship sensor-error hook:
- `SimTests/MultiBodyRfCombatTests.cs` (+60 lines, new `OwnShipSensorErrorSuppressesRwrInterceptAndEwPodCaptureVersusNoErrorControl`)
- `Docs/design/R3DE_SENSOR_ERROR_INJECTION.md`
- `Docs/Tasks/PHASE_3E_REALISM_FIX_CHECKLIST.md`

Confirmed `git diff --name-only HEAD~1 HEAD` contains only those three files; no production/schema/asset changes.

## Findings

### Low — Stale B39 "candidate pending review" status in the #13 audit matrix row, and B40 candidate status missing from that cell
- **Location:** `Docs/Tasks/PHASE_3E_REALISM_FIX_CHECKLIST.md:259` (row `| 13 | ... |` status cell).
- **Evidence:** The status cell still reads `...; B39 SARH seeker differential lock-outcome assertion candidate pending review; clock error, ... open**`. This is contradicted by:
  - `Docs/Tasks/PHASE_3E_REALISM_FIX_CHECKLIST.md:3` (`Batches B1–B39 verified`)
  - `Docs/Tasks/PHASE_3E_REALISM_FIX_CHECKLIST.md:76` (B39 closed, verified review #801)
  - `Docs/Tasks/PHASE_3E_REALISM_FIX_CHECKLIST.md:402` (B39 row marked `**Verified test-only behavioural verification**`)
  - `Docs/Tasks/PHASE_3E_REALISM_FIX_CHECKLIST.md:696` (B39 verified and closed)
  The B40 commit also edited this exact row (adding `B40 adds RWR/EW-pod differential outcome ... candidate pending review` to the detail column) but left the stale B39 status text untouched. The stale text pre-dates B40 (it was already present at base `5dbfee1`), but the B40 diff modifies this row and claims the matrix was updated.
- **Impact:** Audit #13's at-a-glance matrix status misstates the verification state of the immediately preceding verified slice (B39) and omits B40 candidate status from the status cell, contradicting the checklist's own status/ledger tables. This is the same class of Low docs-consistency issue previously raised in B39 review #798 (F2).
- **Suggested correction:** Update the #13 status cell to e.g. `B39 SARH seeker differential lock-outcome assertion verified `93f6d94`/`7e903c8` (#801); B40 RWR/EW-pod differential outcome candidate pending review;` while retaining the open clock/drift/budget/nav-suite items.

### Low — "All five sensor application families now have outcome verification" overstates EW-pod error-emission coverage
- **Location:** `Docs/design/R3DE_SENSOR_ERROR_INJECTION.md:101-103`.
- **Evidence:** The new test only exercises nonzero own-ship error on the target's RWR/EW **receive** paths; the EW pod never reaches the emit branch in the error world (its phase stays `Idle`), and the control world's EW emit uses the default zero error. The B40 section itself correctly limits the claim to "RWR receive and EW receive/emitter-latch outcomes" (`R3DE_SENSOR_ERROR_INJECTION.md:139-140`), but the earlier summary sentence asserts "All five sensor application families now have outcome verification". A regression that stopped applying the error in the EW emit branch (`SimCore/SimWorld.Rf.cs:741-742`) would not be caught by this test.
- **Impact:** Documentation claim is broader than the asserted behaviour; future readers may believe every nonzero-error application site has a causal differential check.
- **Suggested correction:** Qualify the sentence, e.g. "Radar (B38), SARH (B39), and RWR/EW-pod receive/latch (B40) outcomes now have causal differential verification; the EW emit error application site remains covered by code inspection/B37 tests, not an isolated nonzero-error outcome." (Or simply omit "All five sensor application families".)

## Verified evidence
- **Differential test design is sound:** `SimTests/MultiBodyRfCombatTests.cs:330-388` creates two identical `CreateMultiBody(Dt, 101UL, 8, 16, assets.ConfigSetHash)` worlds with identical spawns and TWS radar commands; only `errorWorld.SetOwnShipSensorError(errorTarget, (0, 1e9, 0), default, default)` differs. Control records `RwrDetected` (subject target/target shooter), EW `Capture`, and `WalkOff` with `RangeOffsetM > 0`; error world records none of those and finishes `Idle`. The positive control mirrors the existing `TargetRwrCausallyInterceptsRadarAndStaysIdleWhenSilentOrMasked` test (`SimTests/MultiBodyRfCombatTests.cs:259-326`). If the hook were neutralized, the error world would match the control and the `Assert.False` assertions would fail, so the test is non-vacuous.
- **Finite geometry:** `1e9 m` offset is squared/handled in double precision without overflow/NaN; the focused test passes. Only the shooter radar emits, so limiting the event scan to `(target, shooter)` is sufficient.
- **Test execution (exported checkout):**
  - Focused new test: `1/1 passed`.
  - `MultiBodyRfCombatTests`: `11/11 passed`.
  - Full standard suite: `Passed: 512, Failed: 0, Skipped: 4, Total: 516` — matches the claimed `516/512/0/4`.
- **Counts/deltas:** Standard count corroborated (`516/512/0/4`). Perf/Pk/invariant claims (`518/514/0/4`, config hash `0xf2e7be50c99d562e`, Pk digest `0xae489b757e6733c4`, benchmark numbers) were not independently reproduced; no production code changed, so regression risk there is minimal.
- **Historical disclosures:** Lines 76, 400, 402, 619 of the checklist still mention RWR/EW-pod outcome assertions absent, but these are time-scoped B38/B39 history rows and the B40 row at line 621 supersedes them; I did not treat these as stale current disclosures.

## Verification limits
- Initial `dotnet test` restore failed in this export due to a NuGet vulnerability-cache permission error (`NU1900` from `/v3-cache/.../vuln_index.dat-new`, treated as error by `TreatWarningsAsErrors`). I restored with `-p:NuGetAudit=false --ignore-failed-sources` and ran tests with `--no-restore`; this is an environment/export limitation, not a repository issue.
- I did not independently rerun SIM_INVARIANTS (`-p:DefineConstants=SIM_INVARIANTS`), the Pk digest allocation/timing gate, analyzers, or format checks; no production code changed.
- I did not modify source to perform a positive-control neutralization mutation test; the equivalence argument above is based on the identical construction of the two worlds and the passing focused test.

## Conclusion
The test itself is correct, deterministic, and meaningful, and all claimed scope constraints (test/docs only, no production/schema/asset change, #13 still Partial, full 19/35) hold. The batch needs a small docs cleanup before approval: fix the stale B39 status in the #13 matrix row and qualify the "all five sensor application families" claim regarding EW emit error coverage.
