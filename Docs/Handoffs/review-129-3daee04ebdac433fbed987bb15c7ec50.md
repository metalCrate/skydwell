# Automated review

Commit: ced9e8817b2feae8cc7aa35fca1f845db6a65935

Model: openrouter/deepseek/deepseek-v4.1-flash-1214 (high)

CHANGES_REQUESTED

# Independent review handoff — Phase 1O

## Scope
Reviewed commit `ced9e8817b2feae8cc7aa35fca1f845db6a65935` against `1d2e090f03cbfcedd35303cd4b412a20a3fdb5be` in the disposable worktree. Scope covered the P-51D thrust-table derivation, ceiling/climb diagnostics, roll trace and starting conditions, the 1N-001 and 1N-002 fixes, documentation, generated CSV traces, and target-runner reproducibility. `SimCore` is unchanged.

## Findings

### Blocking

- **`SimCli/PerformanceSolver.cs:438-440` — the banked roll start does not use stabilized turn body rates.**
  `bank = -Math.Acos(1 / loadFactor)` is a left bank for a right-hand full-aileron roll, and `turn = g*tan(-bank)/speed` is the positive turn-rate magnitude. However, `rates = (0, turn*sin(-bank), turn*cos(-bank))` produces a **positive body yaw rate** (right yaw, because body Z is down) and omits the pitch/roll coupling that `State` applies. For the 220 kt / 3 g P-51D case, this gives a world angular velocity about 39° off vertical instead of the steady left-turn vertical rate:
  - computed with the same quaternion convention: `FlyRoll` rates `(0, 0.2012, 0.0711)` → world `(0.1341, -0.0063, 0.1658)` rad/s;
  - required steady left-turn body rates `(0.0081, 0.2010, -0.0711)` → world `(0, 0, +0.2134)` rad/s.
  Thus the 3 g roll starts uncoordinated rather than from a stabilized level 3 g turn, contrary to `Docs/CONTRACTS.md:416` and the claim in `calibration/p51d/TARGETS.md:47` that it starts from the pitch trim of a 3 g turn. The existing test `AFlownRollApproachesTheSteadyRollRate` only checks 1 g (where rates are zero) and only that 2 g returns a non-null result, so it does not catch this. The start state should be constructed with the turn rate consistent with the bank, e.g. via `State` with body rates derived from the correct left-turn rate.

### Minor

- **`SimCli/Program.cs:102`, `SimCli/PerformanceSolver.cs:435` — mass-only `roll` refusal produces an unhandled exception stack trace.** `FlyRoll` throws `InvalidOperationException` for `MassOnly`, but `Program.Main` catch filter (`Program.cs:45`) does not include `InvalidOperationException`. Running `SimCli roll` below the zero-fuel mass exits nonzero with a full unhandled exception trace instead of the clean error message used for other argument failures. `Docs/CONTRACTS.md:408` says `roll` is refused; it is technically refused, but not handled cleanly.
- **`calibration/p51d/TARGETS.md:50` — the stated local wing-incidence peak of 8.2° is not visible in the committed 0.1 s-sampled trace.** The committed `roll-220kt-3g.csv` has maximum `left-wing-deg` 7.47° and `right-wing-deg` 7.27°. This could be an unsampled transient between trace rows, but the trace and the claim should be made consistent or the measurement source stated.

## Confirmed fixes and results

- **1N-001 fixed:** `FlyRoll` now rejects a nonzero trim deflection when horizontal-tail travel is zero (`PerformanceSolver.cs:477-478`), and the regression test `WithElevator(..., 0).FlyRoll(..., 2, ...)` asserts `null` and passes.
- **1N-002 fixed:** `MinimumSpeed` now carries a signed `deflection / travel` fraction, including signed infinity for nonzero deflection with zero travel, and `ElevatorLimited` uses the magnitude (`PerformanceSolver.cs:376-385`, `:73-78`).
- **Thrust derivation reproducible:** `python calibration/p51d/derive-thrust.py` exit 0 and left no content diff (`git diff --numstat` empty; only LF/CRLF warnings).
- **Target runner reproducible:** `python calibration/p51d/run-targets.py` exit 0 reproduced the documented figures:
  - 9/9 level speeds within ±3% (+0.5% to +2.6%);
  - all ten climb targets to 10,668 m pass (-2.8% to +6.4%);
  - 12,192 m climb 1.7 m/s (best 1.8); 12,680 m climb 0.6 m/s (best 0.8);
  - service ceiling 12,769 m (+0.7%), absolute ceiling 13,257 m (+2.6%), max L/D 14.8, sustained turn 19.3°/s;
  - 200 kt / 1 g roll average 65.8°/s (peak 71.9°/s), 220 kt / 3 g roll average 66.4°/s (peak 73.2°/s), both still failing their target ranges as documented.
- **Level-speed preservation and no roll cap:** the YAML diff changes only `meta` and `thrust_table`; wing calibration, aileron `0.025 rad`, and control laws remain unchanged.

## Evidence

All commands were run from the disposable worktree.

- `git status --short && git log --oneline -3 && ls` — exit 0; worktree at `ced9e88`, no pre-existing changes.
- `dotnet test -c Release --nologo` — exit 0; `Passed! Failed: 0, Passed: 122, Skipped: 0, Total: 122`.
- `dotnet test -c Release -p:SimInvariants=true --nologo` — exit 0; `Passed! Failed: 0, Passed: 123, Skipped: 0, Total: 123`.
- `python calibration/p51d/derive-thrust.py` — exit 0; regenerated YAML with no content diff.
- `python calibration/p51d/run-targets.py` — exit 0; outputs match `TARGETS.md` as listed above; regenerated CSV traces had no content diff.
- `dotnet format --verify-no-changes --no-restore` — exit 0 (workspace-loading warning only).
- `dotnet run --project SimCli -c Release --no-build -- verify-configs configs/` — exit 0; `atmospheres=1 terrains=1 config-set-hash=0xff34a221fc8e9829 airframes=1`.
- Python quaternion/rotation check of `FlyRoll`'s 3 g starting rates — reproduced the off-vertical world rate and the mismatch with the steady left-turn body rates described in the blocking finding.
- `SimCli roll` below zero-fuel mass — nonzero exit and unhandled `System.InvalidOperationException` stack trace at `PerformanceSolver.cs:435`, confirming the minor finding.

## Verification limits

- Did not verify real-aircraft horsepower, climb, ceiling, or roll source figures; reviewed only code, derivation arithmetic, documentation consistency, and local reproducibility.
- Did not run the analyzer fixture scripts, `VerifyAssetFileHandling.ps1`, or hosted CI.
- After rerunning the Python scripts, `git status` listed the three regenerated files as modified due line-ending stat/normalization warnings, while `git diff --numstat` and `git diff --stat` showed no content differences.
