# Phase 1M performance curves handoff

`SimCli performance` solves steady flight from an airframe pack. Definitions are in [CONTRACTS.md](../CONTRACTS.md#performance-analysis), the solver in [PerformanceSolver.cs](../../SimCli/PerformanceSolver.cs) and tests in [PerformanceSolverTests.cs](../../SimTests/PerformanceSolverTests.cs). `SimCore` changes only visibility: `SimCli` can now call the internal force model. The [schema reference](../AIRFRAME_SCHEMA.md) now states the induced-drag form, which calibration data must follow. No real aircraft data is committed.

## Verification

Windows x64, 2026-12-14, local only. `dotnet test -c Release` passed 109/109 with the replay gates unchanged. A solved level flight and a solved turn each stay steady for one second in the simulation tick. A fresh `SIM_INVARIANTS` build passed 110/110. Format verification, `verify-configs` and the eight analyzer fixtures passed. `VerifyAssetFileHandling.ps1` needs PowerShell 7 and was not run. Hosted CI has not run.

## Independent review

Pending.
