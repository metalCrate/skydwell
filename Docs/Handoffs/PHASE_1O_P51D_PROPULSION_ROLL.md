# Phase 1O P-51D propulsion, ceiling and roll handoff

The P-51D draft's thrust table now has rows from the sourced climb horsepower. All ten climb targets pass, the service ceiling is 0.7% and the absolute ceiling 2.6% high, and level speeds are unchanged. The two efficiency values were fitted to the climb rates. Both roll targets still fail; the analysis is in [TARGETS.md](../../calibration/p51d/TARGETS.md).

`SimCli` adds the absolute ceiling, climb thrust and drag, a roll trace and a mass-only marker. It also fixes review #124's 1N-001 (roll with zero elevator travel) and 1N-002 (unsigned stall elevator percentage), pending verification. `SimCore` is unchanged.

The horsepower, climb, ceiling and roll figures were compared with the page text of the two transcriptions. Scanned tables and figures were not read.

## Verification

Windows x64, 2026-12-14, local only. `dotnet test -c Release` passed 124/124 and a fresh `SIM_INVARIANTS` build passed 125/125. Format verification, `verify-configs` (config set unchanged), the eight analyzer fixtures, `derive-thrust.py` and `run-targets.py` ran as reported. `VerifyAssetFileHandling.ps1` needs PowerShell 7 and was not run. Hosted CI has not run.

## Review round 1

Moldarium review #129 requested changes on `ced9e8817b2feae8cc7aa35fca1f845db6a65935` ([report](review-129-3daee04ebdac433fbed987bb15c7ec50.md)). It confirmed 1N-001 and 1N-002 fixed. The author's dispositions, pending recheck:

| ID | Severity | Finding | Disposition |
| --- | --- | --- | --- |
| 1O-001 | High | The 3 g roll did not start from a steady turn | The start state takes its rates from the level left turn; a test checks that the turn rate is vertical. The 3 g average moved from 66.4 to 66.1°/s. |
| 1O-002 | Low | `roll` below zero-fuel mass crashed with a stack trace | Reports the usual one-line error. |
| 1O-003 | Low | The stated 8.2° wing incidence was not in the trace | It came from a run at another mass. The trace shows 7.5°. |

## Independent approval

Moldarium review #133 approved `d7b6f906f0953c4721cd3ecf4ca8913f443db34c` ([report](review-133-8d4104a6c7b04f85b58c3945c7b5a39a.md)). 1O-001 to 1O-003, 1N-001 and 1N-002 are closed; no findings remain open for this phase. The recheck ran the Release tests (124/124) and both rolls, not the invariant build or analyzer fixtures.
