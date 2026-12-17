# Automated review

Commit: ccdf42f976acfec6c152cbf9c1791051204867a0

Model: openrouter/deepseek/deepseek-v4.1-flash-1214 (high)

CHANGES_REQUESTED

# Recheck 2 — review chain #503/#506 against `ccdf42f976acfec6c152cbf9c1791051204867a0`

## Scope
Verified the two open Low findings from review #506 (`Docs/Handoffs/review-506-1c59ced4a2ee4cbba7287ad4dd5cff41.md`) against the fix commit `ccdf42f` (base `4c64d55`), inspecting `SimTests/RfCullingTests.cs`, `SimCore/RfCulling.cs`, `SimCore/RfMath.cs`, `SimCore/FrameRotation.cs`, `SimCore/ApertureScheduler.cs`, `SimCore/SimWorld.Rf.cs`, and `Docs/CONTRACTS.md`. Also checked for new defects introduced by the two-file change.

## Finding-by-finding result

### R506-F2 — fixed
`Docs/CONTRACTS.md:793` now states `-1e-12 <= SearchAccumS <= 1 / Math.Max(0.1, SearchRateHz) + 1e-12` for MSA. Both validation sites implement exactly this:
- `SimCore/ApertureScheduler.cs:43` rejects `SearchAccumS < -1e-12`; `:58` rejects `> maxSearchAccum + 1e-12` with `maxSearchAccum = 1.0 / Math.Max(0.1, config.SearchRateHz)`.
- `SimCore/SimWorld.Rf.cs:1200` rejects `< -1e-12 || > maxSearchAccum + 1e-12` for non-ESA steering.

No discrepancy remains.

### R506-F1 — NOT fixed; the fixture still does not exercise the atmospheric cull branch
Target 4 was moved to `(42_000, 0, 10)` (`SimTests/RfCullingTests.cs:643`). The new precondition block (`SimTests/RfCullingTests.cs:661-683`) correctly reproduces the pipeline's RCS, free-space power, atmospheric loss and exact power arithmetic (direction convention `FrameRotation.Rotate(FrameRotation.Inverse(BodyToWorld), targetToRadar)` is equivalent to `RfCulling.RotateWorldToBody`; band, losses and mid-altitude match), and the numbers it computes are true in isolation:

- `atmRangeM = 42000.0`, `horizon = ComputeRadioHorizonM(10, 10) = 26069.1 m` → **`range > horizon`**.
- free-space two-way power `1.1644e-13 W` ≥ MDS `1e-13 W`; atmospheric loss `1.3103`; exact power `8.8862e-14 W` < MDS.

However, `SimCore/RfCulling.cs:388-392` performs the 4/3-earth RF horizon check **before** any RCS/power/atmospheric evaluation, and `42000 > 26069.1`, so target 4 is rejected by the horizon check and never reaches the free-space, atmospheric-exact, or aperture code. The test still passes because horizon culls are counted in the same `CulledByRangeHorizonMds` counter (`SimCore/RfCulling.cs:390` versus MDS culls at `:421/:444/:463/:497/:525/:563/:579`), so `Assert.Equal(1, atmosphericOnlyPublic.CulledByRangeHorizonMds)` (`SimTests/RfCullingTests.cs:687`) does not discriminate between horizon and atmospheric rejection, and the new assertions at `SimTests/RfCullingTests.cs:682-683` only validate formulas computed in the test body, not that the culling pipeline evaluates them.

Empirically confirmed: a probe against the built `SimCore.dll` gave `target4 (42000,0,10): range=42000.0 horizon=26069.1 inHorizon=False`, and an in-horizon variant of the same geometry at the same range (`(42000, 0, 1000)`, horizon `143380.3 m`) is what actually reaches and is rejected by the atmospheric exact check (`rangeH=1 aperture=0`, exact `9.1e-14 < MDS`). By contrast, the sibling one-way test at `SimTests/RfCullingTests.cs:500-502` explicitly asserts `ComputeRadioHorizonM(...) > range` to avoid exactly this preemption. So the comment at `SimTests/RfCullingTests.cs:642` ("in-aperture, free-space bound passes but atmospheric two-way MDS check fails") is still inaccurate about which check fires, and the in-aperture atmospheric-exact rejection path in both `FilterTargets` and `FilterTargetsPrevalidated` remains uncovered by this fixture.

### Other checks — no new defect
- Other targets and expectations are unchanged: survivors `[0,1,5,7]`, `Survived=4`, `CulledByRangeHorizonMds=2`, `CulledByAperture=2` (targets 2 and 4 range/horizon, targets 3 and 6 aperture); target 2 is genuinely inside its horizon (`horizon≈304.6 km`, range≈300 km) and culled by free-space MDS; targets 3 and 6 evaluate the sidelobe/aperture branches consistently (verified by probe and by the per-target public/prevalidated equality loop at `SimTests/RfCullingTests.cs:689-696`).
- The `CONTRACTS.md` edit is text-only and matches implementation; no cross-file inconsistency introduced.
- Build, format and test runs below produced no warnings or failures.

## Evidence (commands and results)
All run from the exported worktree of `ccdf42f`, with `ProgramFiles` and `ProgramData` set because the Windows env otherwise breaks NuGet path resolution:

- `git diff --stat 4c64d55 HEAD` — only `Docs/CONTRACTS.md` (2 ±) and `SimTests/RfCullingTests.cs` (31 +/1 -).
- `dotnet build -c Release -m:1 -nodeReuse:false` (env vars set) — exit 0, 0 warnings, 0 errors.
- `dotnet test -c Release --no-build -m:1 -nodeReuse:false --filter "FullyQualifiedName~RfCullingTests"` — exit 0, `Passed: 6, Skipped: 0, Total: 6`.
- `dotnet test -c Release --no-build -m:1 -nodeReuse:false --filter "FullyQualifiedName~ApertureWaveformTests|FullyQualifiedName~MultiBodyRfCombatTests"` — exit 0, `Passed: 17, Skipped: 0, Total: 17`.
- `dotnet test -c Release --no-build -m:1 -nodeReuse:false` — exit 0, `Passed: 380, Skipped: 4, Total: 384`.
- `dotnet format --verify-no-changes --no-restore` — exit 0 (workspace-load warning only).
- Temporary console probe at `C:\temp\rfprobe` referencing the built `SimCore.dll` (deleted afterward; no worktree files modified) — output:
  - `target4 (42000,0,10): range=42000.0 horizon=26069.1 inHorizon=False rcs=3.0000 fs=1.1644E-013 atmLoss=1.3103 exact=8.8862E-014 MDS=1.00E-013`; `public: n=0 rangeH=1 aperture=0 terrain=0 survived=0`
  - `same range, alt 1000 (42000,0,1000): range=42011.7 horizon=143380.3 inHorizon=True ... exact=9.1048E-014`; `public: n=0 rangeH=1 aperture=0` (the branch actually exercised only when inside the horizon)
  - `in-horizon probe (26000,0,10): range=26000.0 horizon=26069.1 inHorizon=True fs=7.9288E-013 exact=6.7072E-013`; `public: n=1` (survives, confirming 10 GHz atmospheric loss alone cannot cull at 26 km with these parameters).

## Verification limits
Did not run the `SIM_INVARIANTS=true` configuration, `SKYDWELL_BENCH`, PowerShell asset checks, or the skipped reference/NESC tests. The probe lived outside the worktree and was removed; `git diff HEAD` on the two changed files is empty. Formatting workspace-load warnings were not inspected at diagnostic verbosity.

```findings
[
  {
    "severity": "low",
    "title": "R506-F1 unresolved: target 4 at (42000,0,10) is still culled by the 4/3-earth RF horizon (26069 m < 42000 m) before the atmospheric two-way MDS check, so the fixture comment remains false and the in-aperture atmospheric-cull branch is still unexercised",
    "location": "SimTests/RfCullingTests.cs:642"
  }
]
```
