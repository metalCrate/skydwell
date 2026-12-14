# Phase 2A handoff

The P-51D draft is frozen: `P51dBaselineTests` holds its level speeds, climb rates, stall speeds, ceilings, lift-to-drag and roll rates. The limitations are in [TARGETS.md](../../calibration/p51d/TARGETS.md).

The F-16A reference holds the sourced NESC mass properties, a [source manifest](../../calibration/f16a/SOURCES.md), a [gap report](../../calibration/f16a/SOLVER_GAPS.md), [targets](../../calibration/f16a/TARGETS.md) and a small verification script. The draft does not bake, which a test checks. The script checks constants and derives the trim point's coefficients. **The shared solver has not been compared with the reference.**

No solver code changed.

## Verification

Windows x64, 2026-12-14, local only. `dotnet test -c Release` 152/152, fresh `SIM_INVARIANTS` build 153/153, format clean, `verify-configs` unchanged, eight analyzer fixtures as expected, `run-targets.py` and `verify-reference.py` ran. `VerifyAssetFileHandling.ps1` needs PowerShell 7 and was not run. Hosted CI has not run.

## Independent review

Moldarium review #139 approved `107bfb58dbeeb1fe875596d8cd182510e89eca4e` ([report](review-139-c8ef6376339846a09a7818d5b373b6ae.md)). The reviewer ran the Release suite (152/152), not the invariant build. Three non-blocking notes stay open, owner Claude Code:

| ID | Severity | Note |
| --- | --- | --- |
| 2A-001 | Low | `SOLVER_GAPS.md` calls the reference one set of whole-aircraft tables while `SOURCES.md` marks the NESC aerodynamics unconfirmed. Reconcile after reading the package. |
| 2A-002 | Low | This handoff says the suite checks constants only; it also derives the trim coefficients. |
| 2A-003 | Low | The P-51D baseline does not freeze peak roll rates. |

## Later dispositions

2A-001 and 2A-002 are reworded, pending verification with Phase 2B. 2A-003 is kept as a recorded coverage gap in [TARGETS.md](../../calibration/p51d/TARGETS.md).
