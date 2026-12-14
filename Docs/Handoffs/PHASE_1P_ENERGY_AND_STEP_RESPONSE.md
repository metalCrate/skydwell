# Phase 1P handoff

- `SimCli em` prints the curves; format in [CONTRACTS.md](../CONTRACTS.md). No existing command output changed.
- The solver's 600 m/s bound now applies only to a speed being solved for, so trims can be requested at Mach 2.
- `StepResponseTests` steps the synthetic airframe in direct, SAS and fly-by-wire modes from Mach 0.15 to 2.0 at 3000 m. Pitch passes when angle of attack over 4–8 s and 8–13 s each stays within 5% of a smooth parabola, relative to the change held as the window opens; a roll pulse passes when the roll rate falls below 5% of its peak.

## Finding

Fly-by-wire limit-cycles in pitch at Mach 1.2 with the two-knot gain schedule of the control-law fixture, which ends at 5 kPa: one load-factor feedback tick at about 70 kPa has a loop gain above one. SAS has the same weakness in roll: at Mach 1.2 to 2.0 the roll rate rings for several seconds after a pulse, until speed bleeds off. The step tests extend the schedule in proportion to 1/q, and keep one case of each failure on the unextended schedule to show the pass rules catch them. So the settling cases cover the extended test schedule only. A fly-by-wire airframe needs gains that keep falling to its highest dynamic pressure; nothing validates that at bake time.

## Limits

The synthetic airframe has no compressibility, so the Mach 2 cases check the control laws and tick only. The exit gate's check of calibrated aircraft is still open.

## Review fixes

[Review #175](review-175-a4d71d98905b47e1aeafab98224b3f7c.md) requested changes on `9ac1f1e`:

| ID | Severity | Fix |
| --- | --- | --- |
| 1P-001 | Medium | `ps-mps` was high by 1/cos of the heading offset in banked turns; now projected on the velocity, with a test |
| 1P-002 | Medium | SAS roll ringing recorded, with a negative test |
| 1P-003 | Low | Pitch rule uses the held change, not the transient maximum, and two windows |
| 1P-004 | Low | The 30 g search ceiling is documented |

IDs and severities assigned by the author.

## Verification

Windows x64, 2026-12-14, local only. `dotnet test -c Release` 256/256, fresh `SIM_INVARIANTS` build 257/257, format clean, `verify-configs` config set unchanged, eight analyzer fixtures as expected, P-51D target runner left calibration files unchanged. `em` ran on the synthetic airframe. `VerifyAssetFileHandling.ps1` needs PowerShell 7 and was not run. Hosted CI has not run.

## Independent review

Moldarium review #179 approved `c9e1c6bc95668f226686f89f0e30d73de44e2894` ([report](review-179-12e1d46b8b4149d8904b45d901675478.md)), closing 1P-001..004 after review #175. No open 1P findings. The recheck ran the Release suite only (256/256). The reviewer noted that the direct-mode roll case at Mach 0.15 passes with little margin (0.046 against 0.05).
