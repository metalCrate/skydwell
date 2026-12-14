# Phase 1P handoff

- `SimCli em` prints the curves; format in [CONTRACTS.md](../CONTRACTS.md). No existing command output changed.
- The solver's 600 m/s bound now applies only to a speed being solved for, so trims can be requested at Mach 2.
- `StepResponseTests` steps the synthetic airframe in direct, SAS and fly-by-wire modes from Mach 0.15 to 2.0 at 3000 m. Pitch passes when angle of attack after 3 s stays within 5% of the step of a smooth parabola; a roll pulse passes when the roll rate falls below 5% of its peak.

## Finding

Fly-by-wire limit-cycles at Mach 1.2 with the two-knot gain schedule of the control-law fixture, which ends at 5 kPa: one load-factor feedback tick at about 70 kPa has a loop gain above one. The step tests extend the schedule in proportion to 1/q. A fly-by-wire airframe needs gains that keep falling to its highest dynamic pressure; nothing validates that at bake time.

## Limits

The synthetic airframe has no compressibility, so the Mach 2 cases check the control laws and tick only. The exit gate's check of calibrated aircraft is still open.

## Verification

Windows x64, 2026-12-14, local only. `dotnet test -c Release` 253/253, fresh `SIM_INVARIANTS` build 254/254, format clean, `verify-configs` config set unchanged, eight analyzer fixtures as expected, P-51D target runner left calibration files unchanged. `em` ran on the synthetic airframe. `VerifyAssetFileHandling.ps1` needs PowerShell 7 and was not run. Hosted CI has not run.

## Independent review

Pending.
