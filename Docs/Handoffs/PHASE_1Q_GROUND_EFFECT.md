# Phase 1Q handoff

Model and format in [CONTRACTS.md](../CONTRACTS.md#phase-1q-ground-effect). `run-airframe` now passes its terrain to the world, which changes nothing for an airframe without `ground_effect`.

Choices made by the author, open to revision: McCormick's induced-drag factor; the lift gain as airframe data rather than a fixed value; no cut-off at one span, since the factor is 0.996 there; station airframes only.

## Verification

Windows x64, 2026-12-14, local only. `dotnet test -c Release` 266/266, fresh `SIM_INVARIANTS` build 267/267, format clean, `verify-configs` config set unchanged, eight analyzer fixtures as expected, P-51D target runner left calibration files unchanged. `VerifyAssetFileHandling.ps1` needs PowerShell 7 and was not run. Hosted CI has not run.

## Independent review

Pending.
