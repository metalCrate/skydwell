# Phase 2D handoff

`SimCore.AerodynamicTables` holds, checks, evaluates and serializes the tables; `ConfigBaker.ReadAerodynamics` reads the YAML block. The format is in [CONTRACTS.md](../CONTRACTS.md#table-format). Nothing flies on it yet: the airframe role, moment transfer, control laws, diagnostics and flags in the tick are slice C. Existing packs and replays are untouched.

## Verification

Windows x64, 2026-12-14, local only. `dotnet test -c Release` 190/190, fresh `SIM_INVARIANTS` build 191/191, format clean, `verify-configs` unchanged and eight analyzer fixtures as expected. `VerifyAssetFileHandling.ps1` needs PowerShell 7 and was not run. Hosted CI has not run.

## Independent review

Pending.
