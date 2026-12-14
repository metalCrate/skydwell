# Phase 2D handoff

`SimCore.AerodynamicTables` holds, checks, evaluates and serializes the tables; `ConfigBaker.ReadAerodynamics` reads the YAML block. The format is in [CONTRACTS.md](../CONTRACTS.md#table-format). Nothing flies on it yet: the airframe role, moment transfer, control laws, diagnostics and flags in the tick are slice C. Existing packs and replays are untouched.

## Verification

Windows x64, 2026-12-14, local only. `dotnet test -c Release` 190/190, fresh `SIM_INVARIANTS` build 191/191, format clean, `verify-configs` unchanged and eight analyzer fixtures as expected. `VerifyAssetFileHandling.ps1` needs PowerShell 7 and was not run. Hosted CI has not run.

## Independent review

Moldarium review #158 approved `471a46d0c9ada605a47f1f11c1fbe78423ed6a25` ([report](review-158-c153694e180d437eaadfa299ef9c8c23.md)). The reviewer ran the Release suite (190/190), not the invariant build or analyzer fixtures. Open test gaps, Low, owner Claude Code:

| ID | Gap |
| --- | --- |
| 2D-001 | Declared alpha and beta ranges are not tested apart from axis limits |
| 2D-002 | No aileron or rudder axis is tested |
| 2D-003 | Binary corruption tests do not reach per-term fields |
