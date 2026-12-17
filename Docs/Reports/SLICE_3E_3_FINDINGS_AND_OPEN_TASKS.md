# Slice 3E-3 findings and open tasks

Date: 2026-12-16
Branch: `main` (2 commits ahead of `origin/main` at start of session: `ab0f288`, `89a941c`)
Working tree status: uncommitted RF/benchmark changes listed below; no commits made for them

## 1. Session findings

### 1.1 Repository and bookkeeping state

- `main` was ahead of `origin/main` by 2 commits:
  - `ab0f288` — Record Slice 3E-3 review 494 (approved)
  - `89a941c` — Add future-work notes, draft ADR 0004 (proposed), opt-in tick-cost benchmark
- Untracked files present at session start:
  - `.agent-sync/`, `.agents/`, `.pi/`
  - `Docs/Handoffs/adversarial-review-phase0-1.md`
  - `Docs/Handoffs/adversarial-review-phase2.md`
  - `Docs/Handoffs/adversarial-review-phase3a.md`
  - `Docs/Reports/RADAR_SPECIF_01.md`, `Docs/Reports/RADAR_SPECIF_02.md`
  - root copies `RADAR_SPECIF_01.md`, `RADAR_SPECIF_02.md`
  - `calibration/reference/` (F-16 / NASA reference files)
- `Docs/adr/0004-hot-core-cold-shell.md` is **proposed**, not accepted. Only the user accepts it.
- Moldarium state at session start: revision 494, 163 sessions total (149 ended, 14 active).
- **Review discrepancy:** Moldarium lists review `494` (`Slice 3E-3 — Recheck 17 (IDeterministicTerrainDigest forward-fix)`, commit `a97abb3c5f11d7f4e0fa8e98ad2b841d0eb6c982`) as `awaiting_review` with `reviewer: null`. Event 494 is `review_requested`; no `review_outcome_recorded` / `review_resolved` event exists for it. However Git commit `ab0f288` records the approved report `Docs/Handoffs/review-494-1d9e8a4d2e1c48e1a572684b2ddd474e.md`. This needs reconciliation before closure.
- Moldarium knowledge created this session:
  - `skydwell.performance.radar-burst-stutter` (observed, event 496) — initial diagnosis of the radar burst spike.
  - `skydwell.performance.radar-stutter-followups` (proposed, event 499) — deferred optimization list.
- Current uncommitted RF/benchmark changes have **not** been independently reviewed and cannot be self-approved.

### 1.2 Radar tick-stutter diagnosis

Baseline `WorldBenchmark` for 130 platforms with radars on (`SKYDWELL_BENCH=1`, Release, 24 episodes × 25 ticks):

- mean 1.982 ms, p50 0.149 ms, p99 35.611 ms, max 51.657 ms, alloc 31,696 B, gen0 0.
- Ticks 7, 15, 23, 31, … emitted all 130 radars simultaneously and took 34–54 ms with 16,770 `RwrDetected` events.
- The following two ticks took 10–21 ms because up to ~2,000 tentative tracks were created on the burst tick and predicted with full IMM math; the 2-of-3 initiation window dropped them after two ticks.
- Root cause: `StepEsa` keyed search cadence off `Math.Floor(SttAccumS * searchHz)` and every radar started `SttAccumS` at 0, so all identical radars fired on the same tick (15 Hz / 120 Hz = every 8th tick). The earlier stagger attempt offset `SearchAccumS`, but `StepEsa` ignored `SearchAccumS` (only `StepMsa` used it), which is why that attempt appeared to have no effect.
- Measured burst breakdown (steady tick 23, ~38 ms):
  - Barrier 3 (RWR): ~14.0 ms total — `FilterEmissions` 6.6–6.7 ms, `EvaluateRwrEsm` 6.3–6.6 ms, event staging 0.35 ms steady (9.5 ms on first burst, likely JIT/lazy growth).
  - Barrier 4 (radars): ~23 ms total — `FilterTargets` 10.9–11.2 ms, `EvaluateRadarTargets` 6.2–6.4 ms, `FilterEmissions` 3.0 ms, `BuildRadarTargetDescriptors` 1.0–1.1 ms, tracker ~1.2 ms, CCM 0.25 ms.
  - Publish/ApertureScheduler: ~0.16 ms.
- A temporary reflection test that set each radar's `ApertureState.SttAccumS = (i/count) * (1/15)` spread emissions to 16–17 radars/tick and cut per-tick times to ~6–10 ms with profiling hooks. This proved the synchronization cause. Temporary instrumentation was reverted.

### 1.3 Realistic-scenario assessment

- Search stagger is clearly better for startup swarms, AI formations, and identical assets that would otherwise lockstep. It is neutral when radars are already naturally desynchronized, beyond shifting search phase.
- Role-filtered bus copy, prevalidation once per tick, propagation caching, and aperture-before-atmosphere culling help more in realistic mixed EW / mixed-band / long-range / altitude-separated scenarios.
- The loss=1 upper bound helps most for weak/long/attenuated pairs; in the close-range X-band ring benchmark all pairs survive, so it adds one cheap power evaluation per survivor, which is outweighed by removing duplicate atmosphere/Pow work in the front end.
- Mean/median can rise at small N (60 platforms) because work is spread across ticks instead of sitting mostly idle with occasional bursts; p99/max improve.
- Remaining realism caveats:
  - RWRs are still modeled as full-sphere (`HalfBeamwidthRad = π`). Real RWR coverage is azimuth 360° with limited body elevation: Cold War ~±30°, 4th-gen ~±40–45°, 5th-gen ~±80–90° with zenith/nadir cones. The current schema cannot represent this.
  - RWR barrier remains O(N²) per search cycle; stagger only spreads it.
  - Synthetic benchmark airframes have no trim and diverge after ~30 ticks; harness has no missiles, chaff, jammers, or DRFM.

## 2. Changes made in the working tree (uncommitted, unreviewed)

### 2.1 Accepted scope decisions

1. **#1 search stagger:** leave `SttAccumS` untouched; phase only search cadence via `SearchAccumS`; slot 0 phase stays 0.
2. **#2 prefiltering:** approved cheap prefiltering and propagation reuse; RWR elevation-coverage model explicitly kept as a separate future schema/sensor slice.
3. **#3 tracker:** do **not** touch tracker semantics or `PredictImm`.
4. **#4:** do not recompute propagation between culling and front end.

### 2.2 Implemented changes

- `SimCore/ApertureScheduler.cs`
  - ESA search cadence includes unitless `SearchAccumS` phase: `Math.Floor((tPrev * searchHz) + state.SearchAccumS + 1e-12) < ...`.
  - `SttAccumS` and explicit request cadence unchanged.
  - Validation: ESA phase in `[0, 1)`, MSA accumulator in `[-1e-12, 1/SearchRateHz + 1e-12]`, finite.
- `SimCore/SimWorld.Rf.cs` / `SimWorld.Soa.cs`
  - Spawn initializes `SearchAccumS` from deterministic golden-ratio slot phase `((slot * 0.6180339887498949) % 1.0)`: ESA stores unitless fraction, MSA stores seconds `fraction / SearchRateHz`; slot 0 remains 0.
  - `SetRadarCommand` / power transitions do not reset phase.
  - `SIM_INVARIANTS` checks the same bounds.
  - RF bus validated once per tick; role-filtered emission copy for radar receivers; prevalidated culling/front-end calls with per-tick cached target RCS/total-loss and RWR received-power arrays.
- `SimCore/RfCulling.cs`
  - Internal prevalidated `FilterEmissionsPrevalidated` / `FilterTargetsPrevalidated` and validation helpers; public API validation/stats preserved.
  - Loss=1 free-space upper bound before atmosphere/MDS cull; because `L_atm >= 1` and system losses are retained, it cannot cull a detectable pair.
  - `FilterTargetsPrevalidated` fast path checks aperture/sidelobe gain before atmospheric loss; public path keeps original ordering/stats.
  - Survivor power/RCS/total-loss caches populated for front-end reuse.
- `SimCore/FrontEndReceiver.cs`
  - Internal prevalidated `EvaluateRwrEsmPrevalidated` / `EvaluateRadarTargetsPrevalidated` consume cached propagation values; public methods and RNG behavior unchanged.
- `Docs/CONTRACTS.md`
  - Documents MSA-seconds vs ESA-unitless `SearchAccumS` semantics, slot-0 preservation, invariants, loss=1 bound, and prevalidated/cached world path.
- `Docs/FUTURE_WORK.md`
  - Updated radar-spike section with cause/fix/new benchmark caveats.
  - Added "Deferred RF and benchmark optimizations (Slice 3E-3 follow-up)" section.
- Tests:
  - `SimTests/ApertureWaveformTests.cs`: `EsaSearchPhaseStaggersSearchOnlyAndValidatesBounds`.
  - `SimTests/RfCullingTests.cs`: `FreeSpaceMdsBoundIsConservativeForAtmosphericCulling`, `PrevalidatedRwrPipelineMatchesPublicPipelineAndReusesPropagation`, `PrevalidatedRadarPipelineMatchesPublicPipeline`.
  - `SimTests/MultiBodyRfCombatTests.cs`: updated RWR tests for staggered emissions (16-platform test sums one search period and asserts spread; overflow test forces all phases to 0 to retain FIFO-overflow coverage because normal stagger prevents the 16k single-tick burst).

### 2.3 Verification run

- `dotnet format --verify-no-changes`: pass (workspace-load warning only)
- `dotnet build -c Release -m:1 -nodeReuse:false`: 0 warnings, 0 errors
- `dotnet test -c Release --no-build -m:1 -nodeReuse:false`: 377 passed, 4 skipped (381 total)
- `dotnet test -c Release -p:SimInvariants=true -m:1 -nodeReuse:false`: 379 passed, 4 skipped (383 total)
- `dotnet run --project SimCli -c Release --no-build -- verify-configs configs/`: pass; `atmospheres=1 terrains=1 config-set-hash=0xff34a221fc8e9829 airframes=1`
- No existing multi-radar golden-hash assertions failed. Multi-radar state hashes still change intentionally because `SearchAccumS` is serialized in `WriteRfHash`; slot-0 single-radar behavior is unchanged.

### 2.4 Benchmark results

#### 130 platforms, radars ON

| Metric | Before | After (official cold run) |
|---|---:|---:|
| firstTickMean | 0.710 ms | 2.136 ms |
| otherTicksMean | 2.035 ms | 1.856 ms |
| otherTicksMax | 51.657 ms | 15.888 ms |
| mean | 1.982 ms | 1.867 ms |
| p50 | 0.149 ms | 1.279 ms |
| p99 | **35.611 ms** | **9.458 ms** |
| max | **51.657 ms** | **23.959 ms** |
| alloc | 31,696 B | 33,640 B |
| gen0 | 0 | 0 |

Diagnostic per-episode breakdown (temporary harness, removed afterwards):

- ep0 median 9.815 ms, max 21.624 ms, 22 ticks > 8.333 ms
- ep1 median 8.002 ms, max 11.290 ms, 10 slow ticks
- ep2 median 7.237 ms, max 11.985 ms, 10 slow ticks
- ep3 median 2.495 ms, max 8.435 ms, 1 slow tick
- ep4 median 2.409 ms, max 3.162 ms, 0 slow ticks
- ep5 median 1.193 ms, max 1.490 ms, 0 slow ticks
- later episodes ~0.7–1.2 ms per tick, no ticks over the 8.333 ms budget

Interpretation: the periodic 35–54 ms burst is removed and steady-state ticks are ~1 ms. The remaining cold-run p99 (~9.5 ms) is dominated by tiered-JIT warm-up in the first 2–3 episodes, not by a periodic simulation spike. The official benchmark still mixes cold and warm ticks; a warm-up option would be needed for a clean steady-state p99.

#### 60 platforms, radars ON

Before (baseline full run):

- firstTickMean 0.069 ms; otherTicksMean 0.310 ms; otherTicksMax 2.158 ms
- mean 0.301 ms; p50 0.065 ms; p99 1.651 ms; max 2.158 ms; alloc 24,400 B; gen0 0

After (official full-suite run):

- firstTickMean 0.317 ms; otherTicksMean 0.512 ms; otherTicksMax 2.346 ms
- mean 0.504 ms; p50 0.458 ms; p99 0.940 ms; max 2.346 ms; alloc 20,560 B; gen0 0

After (isolated 60-ON row, cold JIT):

- firstTickMean 1.720 ms; otherTicksMean 0.972 ms; otherTicksMax 14.361 ms
- mean 1.002 ms; p50 0.543 ms; p99 8.801 ms; max 29.960 ms; alloc 58,296 B; gen0 0

Note: at 60 platforms the old synchronized burst only reached ~2.2 ms max. The change raises median/mean there because work is spread across ticks instead of mostly-idle ticks, while warmed p99/max improve. The isolated row's p99/max is tiered-JIT noise/warm-up.

## 3. Unfinished tasks

### 3.1 Immediate closure of current Slice 3E-3 changes

1. **Independent review required** of the uncommitted changes in:
   - `SimCore/ApertureScheduler.cs`
   - `SimCore/SimWorld.Rf.cs`
   - `SimCore/SimWorld.Soa.cs`
   - `SimCore/RfCulling.cs`
   - `SimCore/FrontEndReceiver.cs`
   - `SimTests/ApertureWaveformTests.cs`
   - `SimTests/MultiBodyRfCombatTests.cs`
   - `SimTests/RfCullingTests.cs`
   - `Docs/CONTRACTS.md`
   - `Docs/FUTURE_WORK.md`
   - `Docs/Reports/SLICE_3E_3_FINDINGS_AND_OPEN_TASKS.md` (this file)
   Record reviewer, reviewed Git commit, scope, evidence, verdict, and finding IDs in a report under `Docs/Handoffs/`, and publish the review/recheck in Moldarium with ticket, reviewer/session, full reviewed SHA, report path/commit, verdict and open finding IDs. The author cannot sign off.
2. **Commit** the accepted changes and decide whether to include this report in the same or a follow-up commit; push `main` when ready (still ahead of `origin/main`).
3. **Reconcile Moldarium review 494** (`awaiting_review` there, approved report in Git at `ab0f288` for commit `a97abb3`).
4. **Resolve untracked artifacts:** decide track/ignore for `.agent-sync/`, `.agents/`, `.pi/`, `Docs/Handoffs/adversarial-review-phase0-1/2/3a.md`, `Docs/Reports/RADAR_SPECIF_01/02.md`, root `RADAR_SPECIF_01/02.md`, and `calibration/reference/`.
5. **Check external replay/golden assets:** no in-repo test failed, but any out-of-tree multi-radar replay baselines should be reviewed/updated intentionally because `SearchAccumS` phase is serialized in state hash. Single-slot/single-radar baselines are unchanged.
6. **ADR 0004** remains proposed and awaits user acceptance; do not treat it as accepted.

### 3.2 Phase 3 remaining deliverables and exit gates

1. **Reference configs missing** (Roadmap Phase 3):
   - 1940 Freya / 1943 Würzburg-Riese (conical scan)
   - Cold War MPRF fighter + SARH missile
   - Modern AESA fighter + ARH missile + DRFM pod + RWR/ESM
   - Currently `configs/` only has `flat-grass.yaml`, `standard-atmosphere.yaml`, `synthetic-airframe.yaml`; sensor/EW YAML exists only inline in tests. `verify-configs` reports `airframes=1`.
2. **Monte Carlo Pk suite missing:** no Monte Carlo/Pk harness, no SimCli command, no Pk matrix tests. Roadmap exit gate requires Monte Carlo Pk showing beaming/chaff/RGPO/burn-through emerging from math, run in `< 30 s`, zero allocations per measured substep. Individual kernel tests are present, but the integrated gate is unmet.
3. **Chaff obscuration incomplete** (see `Docs/FUTURE_WORK.md`):
   - `SimWorld` hardcodes `FrontEndConfig.ChaffInCellRcsM2 = 0.0`; clouds never mask aircraft in shared range-Doppler cells.
   - No dispenser burst/corridor model; `ChaffDeployed` never emitted.
   - No cloud Doppler spread relative to parent.
   - Chaff exists as a 3-DOF bloom decoy and separate scatterer track, and `FrontEndReceiver` has direct chaff-power unit tests, but the exit gate "chaff defeats non-Doppler radars and requires beaming against MPRF" is only partially demonstrated.
4. **RWR elevation/coverage model separate slice:** `RfReceiverSpec.Antenna` has only circular `HalfBeamwidthRad`; full-sphere RWR fixture. Add azimuth 360° by era-specific elevation coverage and zenith/nadir cones; schema/contract/snapshot config hash impact; future slice.
5. **Roadmap/CONTRACTS drift to reconcile:**
   - Roadmap Stage 5 lists `RawBlip`, `AlphaBeta`, `Kalman_TWS`, `ThreatLibraryMatcher`; actual implementation is fixed-slot `TrackSlot` IMM CV/CA + GNN + `QueryOrdnanceTrackEstimate`; the named classes do not exist in code.
   - `RfArrivalCluster`, `DetectionMeasurement`, and `PulseDescriptorWord` are declared in `RfContracts.cs` but unused (definition-only occurrences).
   - Exit gate `Monopulse_SumDiff produces Q_anom == 0.0` has no literal `Q_anom`/`SumDiff` implementation or test; phase-anomaly rejection is via `CrossEyePhaseAnomalyTolRad`/`Deception`.
   - Decide whether to update roadmap/design docs to the accepted 3D contract or schedule the missing features.
6. **Phase 3 exit-gate status check:**
   - Covered/verified: conical-scan AM bias vs monopulse immunity (`FrontEndEccmTests`), RGPO/VGPO gates, MLC/notch/CFAR/burn-through kernel behavior, zero-alloc gates, `CausalEvent` ring/alloc tests, chaff-as-track behavior, terrain/custom-digest behavior.
   - Partial/unmet: Monte Carlo Pk suite, chaff obscuration/beaming, literal `Q_anom`/`Monopulse_SumDiff` gate, reference configs, RWR elevation coverage.
7. **Phase 3 bookkeeping closure:**
   - No `PHASE_3*.md` task or handoff exists under `Docs/Tasks/` or `Docs/Handoffs/`; Phase 3 is recorded only through review reports and untracked RADAR_SPECIF files.
   - `Docs/ROADMAP.md` has an implementation-status paragraph for Phase 2 but none for Phase 3.
   - `Docs/Handoffs/adversarial-review-phase3a.md` is untracked and based on old HEAD `95a4b2b`; findings appear largely superseded, but it is not in the committed review record and has not been re-adjudicated.
8. **Explicitly out of Phase 3 scope (do not count as leftovers unless scope changes):**
   - AGR/GMTI/SAR air-to-ground modes (deferred per `Docs/Reports/RADAR_SPECIF_02.md`).
   - Post-v1 two-ray multipath, full cross-eye wavefront, bistatic/PCL, acoustic medium, etc. (per roadmap post-v1 section).

### 3.3 Deferred optimization candidates (recorded in `Docs/FUTURE_WORK.md`)

- Elevation-aware RWR coverage model.
- Deterministic transient spatial/frequency index or role/band buckets for RWR O(N²) scaling.
- Internal unchecked `RfMath` propagation kernels to skip repeated validation on prevalidated paths.
- Public `FilterEmissions` loss=1 standalone overhead (no front-end cache reuse for direct public callers).
- Behavior-preserving `PredictImm` optimization if warmed-tick tracker cost becomes a priority; needs replay-hash review.
- Warm-up option/steady-state mode for `WorldBenchmark` to separate tiered-JIT warm-up from simulation cost.

## 4. Continuation status — 2026-12-17

This section supersedes the "uncommitted/unreviewed" status in §2 for the RF/tracker follow-up and records the next increment. Full detail, evidence and divergences are in `Docs/Handoffs/PHASE_3_CONTINUATION_HANDOFF.md`.

### 4.1 Slice 3E-3 closure completed

- Review `#494` was reconciled in Moldarium: saved approved run `1d9e8a4d…` for `a97abb3` recorded as outcome `501`, resolved `502`; pending list empty.
- The working-tree RF changes were committed as candidate `6e0498e` and independently reviewed by DeepSeek 1214 with tools:
  - `#503` on `6e0498e`: changes requested, 2 Medium + 4 Low (`Docs/Handoffs/review-503-8de17b7b0ef54182901f8d6e94920885.md`, report commit `465f761`), fixed in `04a2c10`.
  - `#506` on `04a2c10`: prior findings verified fixed; 2 Low remained (`review-506-1c59ced4a2ee4cbba7287ad4dd5cff41.md`, `4c64d55`), fixed in `ccdf42f`.
  - `#509` on `ccdf42f`: one Low remained because target 4 was still horizon-culled (`review-509-c3171d209efe4a2fabd12249aa6fa5ea.md`, `9433958`), fixed in `2300b97` with in-horizon geometry and explicit horizon/aperture/free-space/atmospheric assertions.
  - `#512` on `2300b97`: **approved**, empty findings (`review-512-721cbfc0f5e4406994c240db42b8dd99.md`, report commit `e6dd613`); Moldarium outcome `513`, resolved `514`. `e6dd613` is report-only and cites the reviewed `2300b97`.
- Final post-fix verification on the shared tree: format exit 0; Release build 0 warnings/0 errors; standard tests 400 total / 396 passed / 4 existing reference-data skips; `SIM_INVARIANTS=true` 402 total / 398 passed / 4 skipped; `verify-configs` hash `0xed8afce1c998f5e1` after adding reference configs. Full closure chain tests are green; no open findings.

### 4.2 Phase 3 increment delivered and under independent recheck

- **Reference configs** (`59aebe7`): illustrative `configs/reference/` packages, README, `ReferenceConfigTests`; 13 packs (5 radars, 1 RWR, 1 EW pod, 1 ordnance). Historical/calibration provenance is explicitly disclaimed. The Cold War package contains only the MPRF fighter platform/radar; **no SARH missile exists** because the engine lacks an onboard passive SARH receiver/illumination model (see divergence below).
- **Monte Carlo Pk suite** (`667836c`, fixes `51fe595`): `monte-carlo-pk [trials]`, 19-row fixed-seed dwell-level kernel matrix, 3,800 default trials, ~0.75 s, 0 B measured substeps with live allocating control; computed contrasts demonstrate beaming/MLC, chaff vs non-Doppler/MPRF, RGPO/VGPO gates and burn-through emerging from real kernels. It is **not** an integrated `SimWorld`/warhead Pk; `PK_SUITE.md` lists the uncovered cases. Review `#515` (`review-515-fa1a5350df4a41488569c1bcec9c34ce.md`, report `01d51ec`) requested 1 Medium (zero-width Wald boundary CI) + 3 Low (SOJ ERP, stray SARH config mention, update-period vs emitted-dwell wording); fixed in `51fe595` (Wilson intervals, corrected docs/report). Recheck `#518` (`review-518-c6c1d15380de42b789c1303e714c19af.md`, report commit `7f7cf41`): **approved**, empty findings; Moldarium outcome `519`, resolved `520`.

### 4.3 New divergence reported to the user

- **SARH:** `BindOrdnanceToLauncherTrack` is only a launcher-track handoff to guidance, not an onboard passive semi-active receiver; `SetOrdnanceActiveSeeker` requires an active onboard radar. The user directed that this be documented and addressed after current work. No SARH asset/label is shipped; a passive seeker/illumination model remains future work. `Docs/ROADMAP.md` Phase 3 status and `configs/reference/README.md` record this explicitly.
- Other open gaps (RWR full-sphere schema, `SimWorld` chaff obscuration hardcoded `0.0`/no corridor/`ChaffDeployed`, literal `Q_anom`/`Monopulse_SumDiff` drift, Pk scope limits, reference-config realism limits) are detailed in the continuation handoff and `Docs/PK_SUITE.md`; Phase 3 is **not** declared fully exited.

### 4.4 Artifact resolutions

- Track canonical `Docs/Reports/RADAR_SPECIF_01.md`/`_02.md`, `.agent-sync` non-runtime scaffold, this report, the final continuation handoff and the three historical static adversarial notes unchanged (not approved reviews).
- Ignore machine-local `.agents/`, `.pi/`, private `calibration/reference/`, and byte-identical root duplicates of the radar specs. Full table in the continuation handoff.
