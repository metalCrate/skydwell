# Automated review

Commit: 04a2c10ee9970a3f94efa1c987266d6e6497367f

Model: openrouter/deepseek/deepseek-v4.1-flash-1214 (high)

CHANGES_REQUESTED

# Adversarial recheck — 04a2c10ee9970a3f94efa1c987266d6e6497367f

## Scope
Rechecked review #503 findings F1–F6 against `ab0f288..6e0498e`'s fix commit `04a2c10`, inspecting `SimCore/RfCulling.cs`, `SimCore/ApertureScheduler.cs`, `SimCore/SimWorld.Rf.cs`, `Docs/CONTRACTS.md`, `SimTests/RfCullingTests.cs`, `SimTests/ApertureWaveformTests.cs`, and `SimTests/MultiBodyRfCombatTests.cs`. Built and ran the clean exported commit, plus a temporary probe against `SimCore.dll` to inspect per-target cull attribution and power values.

## Finding-by-finding recheck

- **F1 — fixed.** `FreeSpaceMdsBoundIsConservativeForAtmosphericCulling` now places both ends at 100 m, asserts `ComputeRadioHorizonM(100,100) > 15_000`, asserts free-space power ≥ MDS and atmospheric power < MDS, and runs `FilterEmissions` with `CulledByRangeHorizonMds=1`, `CulledByAperture=0`, `Survived=0`, `RaycastCalls=0`. The horizon check no longer preempts the MDS check.
- **F2 — mostly fixed, but one fixture claim is false.** The radar test now exercises multiple survivors `[0,1,5,7]`, mainlobe and sidelobe branches, off-boresight free-space and aperture culls, cache alignment against single-target prevalidated calls, and cache poisoning. However, target 4's comment (`SimTests/RfCullingTests.cs:642`) says it is an in-aperture atmospheric-MDS cull; its mainlobe free-space power is actually `2.796e-14 W`, already below `MinDetectableSignalW = 1e-13 W`, so it is culled by the free-space check before atmospheric loss is evaluated. No target in the fixture exercises an in-aperture atmospheric-only cull, and the fastCull atmospheric exact-check rejection path is therefore still uncovered.
- **F3 — fixed.** The RWR fixture now has survivors at original indices `[1,2]`, checks compacted cache values, asserts positive public detections, and poisons the compacted cache to prove `EvaluateRwrEsmPrevalidated` consumes cached propagation.
- **F4 — fixed.** `FilterTargetsPrevalidated` fastCull attribution now mirrors the public mainlobe-first funnel. I verified per-target attribution against the public path with a probe: all 8 fixture targets, plus additional in-aperture/off-boresight probes, produced identical survival indices, `CulledByRangeHorizonMds`, and `CulledByAperture` counts. No survival or stats divergence found.
- **F5 — fixed for the rate floor, minor upper-tolerance discrepancy remains.** `Docs/CONTRACTS.md:793` now documents the lower `-1e-12` tolerance and the `Math.Max(0.1, SearchRateHz)` floor, and the MSA 0.05 Hz boundary test passes. The documented upper bound remains `<= 1 / Math.Max(0.1, SearchRateHz)`, while `ApertureScheduler.Step` (`SimCore/ApertureScheduler.cs:58`) and `CheckRfInvariants` (`SimCore/SimWorld.Rf.cs:1200`) accept up to `maxSearchAccum + 1e-12`.
- **F6 — fixed.** Added non-trivial assertions for ESA phase persistence, `SttAccumS` advancement, explicit-request cadence invariance, background-only phase shift, MSA `TrackAccumS` advancement, MSA 0.1 Hz search-rate floor/clamped boundary, and world-level slot phase initialization/persistence across power and mode transitions. The trivial ESA `TrackAccumS` assertion was removed.

## Findings

1. **SimTests/RfCullingTests.cs:642 (low)** — Misleading fixture comment and missing atmospheric-cull coverage. Target 4 is documented as "in-aperture, free-space bound passes but atmospheric two-way MDS check fails", but its free-space two-way power is `2.796e-14 W` vs MDS `1e-13 W` (RCS 3.0, range 60 km, 10 GHz). `FilterTargets`/`FilterTargetsPrevalidated` report `CulledByRangeHorizonMds=1` from the free-space check, so the in-aperture atmospheric exact-check cull branch is not exercised. A regression that dropped the atmospheric check in the fastCull in-aperture branch would not be caught by this test.
2. **Docs/CONTRACTS.md:793 (low)** — Documented upper bound for MSA `SearchAccumS` omits the `+1e-12` tolerance accepted by both the scheduler validation (`SimCore/ApertureScheduler.cs:57-58`) and `SIM_INVARIANTS` (`SimCore/SimWorld.Rf.cs:1199-1200`). The contract states `<= 1 / Math.Max(0.1, SearchRateHz)`, while the implementation accepts values up to `1 / Math.Max(0.1, SearchRateHz) + 1e-12`.

## Verification evidence
- `dotnet restore Skydwell.sln -m:1 -nodeReuse:false` — initial run exit 1 with `Value cannot be null (Parameter 'path1')` because Windows env vars were unset; after setting `ProgramFiles` and `ProgramData`, exit 0, restored all 4 projects.
- `dotnet build -c Release -m:1 -nodeReuse:false --no-restore` — exit 0, 0 warnings, 0 errors.
- `dotnet test -c Release --no-build -m:1 -nodeReuse:false --filter "FullyQualifiedName~RfCullingTests|FullyQualifiedName~ApertureWaveformTests|FullyQualifiedName~MultiBodyRfCombatTests"` — exit 0, `Passed: 23, Skipped: 0, Total: 23`.
- `dotnet test -c Release --no-build -m:1 -nodeReuse:false` — exit 0, `Passed: 380, Skipped: 4, Total: 384`.
- `dotnet format --verify-no-changes --no-restore` — exit 0 (workspace-load warning only).
- Temporary probe (assembly name `SimTests`, referencing built `SimCore.dll`, deleted afterward) — confirmed per-target public/prevalidated stats equality across the 8 fixture targets: target 4 `pub(n=0,range=1,ap=0)` / `fast(n=0,range=1,ap=0)`; target 2 `range=1`; targets 3 and 6 `ap=1`; survivors `[0,1,5,7]`. Computed target 4 free-space `2.796e-14 W`, atmospheric loss `1.471`, exact `1.900e-14 W`, MDS `1e-13 W`.

## Verification limits
Did not run the `SIM_INVARIANTS=true` build/test pass, `SKYDWELL_BENCH` benchmark, `VerifyAssetFileHandling.ps1`, or skipped reference/NESC tests. Formatting/workspace warnings were not inspected at diagnostic verbosity. No source files in the worktree were modified.

```findings
[
  {
    "severity": "low",
    "title": "Radar fixture comment claims an in-aperture atmospheric-MDS cull, but target 4 is already culled by free-space MDS, leaving the atmospheric cull branch uncovered",
    "location": "SimTests/RfCullingTests.cs:642"
  },
  {
    "severity": "low",
    "title": "CONTRACTS MSA SearchAccumS upper bound omits the +1e-12 tolerance accepted by scheduler and SIM_INVARIANTS",
    "location": "Docs/CONTRACTS.md:793"
  }
]
```
