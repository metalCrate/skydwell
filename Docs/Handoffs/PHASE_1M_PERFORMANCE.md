# Phase 1M performance curves handoff

`SimCli performance` solves steady flight from an airframe pack. Definitions are in [CONTRACTS.md](../CONTRACTS.md#performance-analysis), the solver in [PerformanceSolver.cs](../../SimCli/PerformanceSolver.cs) and tests in [PerformanceSolverTests.cs](../../SimTests/PerformanceSolverTests.cs). `SimCore` changes only visibility: `SimCli` can now call the internal force model. The [schema reference](../AIRFRAME_SCHEMA.md) now states the induced-drag form, which calibration data must follow. No real aircraft data is committed.

## Verification

Windows x64, 2026-12-14, local only. `dotnet test -c Release` passed 114/114 with the replay gates unchanged. A solved level flight and a solved turn each stay steady for one second in the simulation tick. A fresh `SIM_INVARIANTS` build passed 115/115. Format verification, `verify-configs` and the eight analyzer fixtures passed. `VerifyAssetFileHandling.ps1` needs PowerShell 7 and was not run. Hosted CI has not run.

## Review round 1

Moldarium review #116 requested changes on `077474aafc9132a0a065b031f53c667e15da2284` ([report](review-116-c53235904bd442d59a27faa249536f7f.md)). The author's dispositions, pending recheck:

| ID | Finding | Disposition |
| --- | --- | --- |
| 1M-001 | Stall search stopped at 45°, not the wing limit | Sweeps to the configured wing incidence limit. |
| 1M-002 | Elevator-limit label could be wrong | Set only when the trim needs more than full elevator travel, solved on a copy with more elevator. |
| 1M-003 | Negative incidence limit not enforced | Both signs are checked. |
| 1M-004 | Empty tank rejected | `fuel_kg` 0 is accepted; powered outputs are omitted. |
| 1M-005 | Missing tests | Added fuel loads, a 60° wing limit and both incidence signs. CLI formatting and error paths remain untested. |

## Independent approval

Moldarium review #120 approved `9c712ca402e7218d78ac31748619f43758516475` ([report](review-120-abd13b58dfa34081adc0af33d26f3fac.md)). 1M-001 to 1M-004 are resolved. 1M-005 [Low] is partly open, owner Claude Code: CLI formatting and error paths, a post-stall polar and a saturation edge case are untested.
