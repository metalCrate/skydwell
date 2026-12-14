# Automated review

Commit: 9c712ca402e7218d78ac31748619f43758516475

Model: openrouter/deepseek/deepseek-v4.1-flash-1214 (high)

APPROVED

# Independent recheck — Phase 1M review #116

## Scope

Rechecked commit `9c712ca402e7218d78ac31748619f43758516475` against reviewed commit `077474aafc9132a0a065b031f53c667e15da2284`. Inspected `SimCli/PerformanceSolver.cs`, `SimTests/PerformanceSolverTests.cs`, `Docs/Handoffs/PHASE_1M_PERFORMANCE.md`, the new review report, and the supporting `SimCore/FlightDynamics.cs`, `SimCore/AirframeDefinition.cs` and `SimCore/StationPolar.cs` behavior needed to validate the fixes. No tracked files were changed.

## Findings

### Recheck of 1M-001 — resolved

`MinimumSpeed` now sweeps angle of attack up to `definition.RightWing.IncidenceLimitRad` (`SimCli/PerformanceSolver.cs:307-312`), replacing the hard-coded 45° cap. The Newton trial bound was widened from 1.2 rad to 1.58 rad (`SimCli/PerformanceSolver.cs:168`), which accommodates the schema maximum wing limit of π/2 (1.5708 rad). The search is bounded by the configured wing limit and returns the slowest trimmed point found.

### Recheck of 1M-002 — resolved

The saturation label is now derived from the actual required elevator deflection rather than comparing seed/best alpha (`SimCli/PerformanceSolver.cs:303-333`). The solver trims on a copy with `ControlLimitRad = π/2`, converts the solved fraction back to a physical deflection and compares it with the real `ControlLimitRad`; only an actual exceedance sets `ElevatorLimited`. I verified that `FlightDynamics.Evaluate` computes tail incidence as `incidence + control * ControlLimitRad` with `PitchLin` clamped to `[-1, 1]` (`SimCore/FlightDynamics.cs:47-55,197`), so the scaling is exact for deflections within real travel. The existing weak/strong elevator test also passes with the corrected flag.

### Recheck of 1M-003 — resolved

`Flyable` now uses `Math.Abs(p.AlphaRad) <= definition.RightWing.IncidenceLimitRad + 1e-9` (`SimCli/PerformanceSolver.cs:248-249`), enforcing both incidence signs, and the new theory covers `±1` and `±1.01` of the limit.

### Recheck of 1M-004 — resolved

The constructor accepts `fuel_kg = 0` even when a tank exists (`SimCli/PerformanceSolver.cs:21-28`). Verified in `SimCore/FlightDynamics.cs:29-34,125-131` that empty fuel yields the empty mass/inertia, zero remaining fuel and `HasFuel = false`, which zeroes throttle and therefore thrust; powered outputs are consequently omitted while power-off stall remains available. The new fuel test covers empty, full, over-capacity and no-tank rejection.

### Recheck of 1M-005 — partially resolved, low residual

Tests were added for empty/full/over-tank fuel loads, a configured wing incidence limit of 1.05 rad (~60°), a normal (non-elevator-limited) stall at that limit, and both incidence signs (`SimTests/PerformanceSolverTests.cs:78-115`). The disposition table accurately notes that CLI formatting and error paths remain untested; a dedicated post-stall-polar test and a direct test of the saturation-label edge case are also still absent. The existing weak/strong elevator test exercises the label after the fix. These are low-severity test gaps, not correctness blockers for the rechecked defects.

## Evidence

All commands were run from the disposable worktree.

- `git log -1 --oneline && git status --short && git diff --stat 077474aafc9132a0a065b031f53c667e15da2284 HEAD` — exit 0; HEAD `9c712ca Fix the stall search, incidence bounds and empty-tank handling`, clean tree, 4 files changed.
- `dotnet test -c Release --nologo` — exit 0; `Passed! - Failed: 0, Passed: 114, Skipped: 0, Total: 114`.
- `dotnet test -c Release -p:SimInvariants=true --nologo` — exit 0; `Passed! - Failed: 0, Passed: 115, Skipped: 0, Total: 115`.
- `dotnet format --verify-no-changes --no-restore` — exit 0; only the workspace-load warning was printed.
- `dotnet run --project SimCli -c Release --no-build -- bake-configs configs .review-packs` — exit 0; `atmospheres=1 terrains=1 config-set-hash=0xff34a221fc8e9829 airframes=1`.
- `dotnet run --project SimCli -c Release --no-build -- performance .review-packs synthetic-airframe.simdef 0 0 1000 5000@100 10000` — exit 0; emitted `mass-kg=1000 service-ceiling-m=none` and per-altitude `level`, `roll`, `climb`, `turn` and `stall` fields (`stall-eas-mps=27.1 stall-alpha-deg=14.1 stall-limit=elevator`).
- `rm -rf .review-packs; git status --short` — exit 0, empty status (temporary review packs removed).

## Verification limits

- Did not run `VerifyAssetFileHandling.ps1`, hosted CI, or the analyzer fixture scripts; the handoff reports these were run/not run as described, and I confirmed only the local test suites, format verification, config bake and one CLI performance run.
- Did not run an independent synthetic probe beyond the repository tests; my validation of the new solver logic was by source inspection of the force/evaluation path.
- Did not review unrelated historical modules or changes outside this diff.
