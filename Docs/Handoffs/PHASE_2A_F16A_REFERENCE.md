# Phase 2A handoff

The P-51D draft is frozen: `P51dBaselineTests` holds its level speeds, climb rates, stall speeds, ceilings, lift-to-drag and roll rates. The limitations are in [TARGETS.md](../../calibration/p51d/TARGETS.md).

The F-16A reference holds the sourced NESC mass properties, a [source manifest](../../calibration/f16a/SOURCES.md), a [gap report](../../calibration/f16a/SOLVER_GAPS.md), [targets](../../calibration/f16a/TARGETS.md) and a small verification script. The draft does not bake. **The shared solver has not been compared with the reference**, and the suite checks constants only.

No solver code changed.

## Verification

Windows x64, 2026-12-14, local only. `dotnet test -c Release` 152/152, fresh `SIM_INVARIANTS` build 153/153, format clean, `verify-configs` unchanged, eight analyzer fixtures as expected, `run-targets.py` and `verify-reference.py` ran. `VerifyAssetFileHandling.ps1` needs PowerShell 7 and was not run. Hosted CI has not run.

## Independent review

Pending.
