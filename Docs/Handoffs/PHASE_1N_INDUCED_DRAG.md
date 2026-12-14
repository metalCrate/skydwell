# Phase 1N induced drag basis handoff

An airframe can opt into induced drag on total lift with `induced_drag_basis: total_lift` (pack schema 8). `SimCli performance` now takes gross mass and calibrated airspeed and reports stall and elevator limits separately; `SimCli roll` flies a roll. Behavior is in [CONTRACTS.md](../CONTRACTS.md#induced-drag-basis) and [its performance section](../CONTRACTS.md#performance-analysis).

The P-51D draft, its targets and the runner are under [calibration/p51d](../../calibration/p51d/TARGETS.md), outside `configs/`. None of the data is verified. Roll targets fail and one climb point is 10.4% low; the causes are recorded there, and no aircraft value was tuned to hide them.

The eight earlier replay digests are unchanged and one gate was added for schema 8.

## Verification

Windows x64, 2026-12-14, local only. `dotnet test -c Release` passed 121/121 and a fresh `SIM_INVARIANTS` build passed 122/122. Format verification, `verify-configs` (config set `0xff34a221fc8e9829`, unchanged), the eight analyzer fixtures and the target runner passed or reported as above. `VerifyAssetFileHandling.ps1` needs PowerShell 7 and was not run. Hosted CI has not run.

## Independent review

Pending.
