# Phase 1O P-51D propulsion, ceiling and roll handoff

The P-51D draft's thrust table now has rows from the sourced climb horsepower. All ten climb targets pass, the service ceiling is 0.7% and the absolute ceiling 2.6% high, and level speeds are unchanged. The two efficiency values were fitted to the climb rates. Both roll targets still fail; the analysis is in [TARGETS.md](../../calibration/p51d/TARGETS.md).

`SimCli` adds the absolute ceiling, climb thrust and drag, a roll trace and a mass-only marker. It also fixes review #124's 1N-001 (roll with zero elevator travel) and 1N-002 (unsigned stall elevator percentage), pending verification. `SimCore` is unchanged.

The horsepower, climb, ceiling and roll figures were compared with the page text of the two transcriptions. Scanned tables and figures were not read.

## Verification

Windows x64, 2026-12-14, local only. `dotnet test -c Release` passed 122/122 and a fresh `SIM_INVARIANTS` build passed 123/123. Format verification, `verify-configs` (config set unchanged), the eight analyzer fixtures, `derive-thrust.py` and `run-targets.py` ran as reported. `VerifyAssetFileHandling.ps1` needs PowerShell 7 and was not run. Hosted CI has not run.

## Independent review

Pending.
