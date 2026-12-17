# Phase 3 continuation handoff — Slice 3E-3 closure, reference configs, and Pk suite

Date: 2026-12-17
Branch: `main` (based on `ab0f288` at the start of this continuation; all work below is local ahead of `origin/main`, not pushed)

This handoff continues `Docs/Reports/SLICE_3E_3_FINDINGS_AND_OPEN_TASKS.md`. It records the completed Slice 3E-3 review closure, the Phase 3 reference-config and Monte Carlo Pk increments, every known divergence/limitation, and the remaining work. Review reports remain the authority for formal review outcomes.

## 1. Slice 3E-3 closure (completed)

The uncommitted RF/benchmark work left by the previous worker was frozen as candidate `6e0498ef8e4107ebf484f8092b90b7a828510a1e` ("Stagger ESA search cadence and reuse RF propagation results", parent `ab0f288`). Reviewer: `openrouter/deepseek/deepseek-v4.1-flash-1214` (high), run through Moldarium `review_runner` with tool-enabled disposable worktree. Round history:

| Review | Reviewed commit | Report (committed) | Run ID | Verdict | Disposition |
| --- | --- | --- | --- | --- | --- |
| `#503` | `6e0498e` | `Docs/Handoffs/review-503-8de17b7b0ef54182901f8d6e94920885.md` (`465f761`) | `8de17b7b0ef54182901f8d6e94920885` | changes_requested | 2 Medium + 4 Low; fixed in `04a2c10` |
| `#506` | `04a2c10` | `Docs/Handoffs/review-506-1c59ced4a2ee4cbba7287ad4dd5cff41.md` (`4c64d55`) | `1c59ced4a2ee4cbba7287ad4dd5cff41` | changes_requested | F1–F6 verified fixed; 2 Low (atmospheric-cull coverage, MSA tolerance docs); fixed in `ccdf42f` |
| `#509` | `ccdf42f` | `Docs/Handoffs/review-509-c3171d209efe4a2fabd12249aa6fa5ea.md` (`9433958`) | `c3171d209efe4a2fabd12249aa6fa5ea` | changes_requested | R506-F2 fixed; R506-F1 still horizon-culled; fixed in `2300b97` |
| `#512` | `2300b97` | `Docs/Handoffs/review-512-721cbfc0f5e4406994c240db42b8dd99.md` (`e6dd613`) | `721cbfc0f5e4406994c240db42b8dd99` | **approved** | All findings resolved, none open; Moldarium outcome event `513`, resolved event `514` |

Review `#494` (earlier terrain-digest work) was also reconciled: saved run `1d9e8a4d2e1c48e1a572684b2ddd474e` (approved, commit `a97abb3`, report `Docs/Handoffs/review-494-1d9e8a4d2e1c48e1a572684b2ddd474e.md`, digest `215f7422…`) was recorded as outcome event `501` and resolved as event `502`.

Fixes in `04a2c10`, `ccdf42f`, `2300b97`:

- `FilterTargetsPrevalidated` fast path now reports the same `RfCullStats` attribution as public `FilterTargets` for off-boresight range/aperture culls while retaining the cheap sidelobe upper-bound check for survivors.
- Free-space MDS test now runs above the radio horizon; RWR test compacts a culled leading emission, validates cached powers and poisons the cache to prove reuse; radar test covers mainlobe/sidelobe survivors, range/horizon/aperture culls, an in-aperture atmospheric-only MDS cull at `(42_000, 0, 1_000)`, cache alignment, poisoning and per-target public/prevalidated parity.
- Aperture tests now cover phase persistence, explicit-request cadence invariance, background-only phase shifts, non-trivial MSA `TrackAccumS`, the 0.1 Hz MSA period floor/boundary, and world-level slot phase initialization/preservation across power and mode transitions.
- `CONTRACTS.md` MSA `SearchAccumS` bound now documents the exact `-1e-12 … 1/Math.Max(0.1, SearchRateHz) + 1e-12` implementation.

Lead verification at closure: format pass; Release build 0 warnings/0 errors; the clean export was independently built/tested by reviewers (`#506` full standard: 380 passed/4 skipped/384 total). Perf behavior did not change after candidate `6e0498e` (only tests/docs changed). Reviewer `#503` measured 130-radar benchmark mean 1.578 ms, p50 0.992 ms, p99 9.070 ms, max 22.866 ms, alloc 31,536 B, consistent with the pre-fix p99 35.611 ms / max 51.657 ms improvement recorded in the original findings report.

## 2. Phase 3 increment (reference configs and Pk suite)

### 2.1 Reference config packages — commit `59aebe7fbe8c29c9050c61267b1251bf7e3571a9`

Added illustrative configs under `configs/reference/` (10 YAML assets + README), `SimTests/ReferenceConfigTests.cs`, and updated the expected `ConfigSetHash` in `SimTests/SensorConfigTests.cs` (`0xff34a221fc8e9829` → `0xed8afce1c998f5e1`, assertion intact). No schema/baker changes were needed.

- Inventory: 13 baked packs — 1 atmosphere, 1 terrain, 3 airframes, 1 ordnance, 5 radars, 1 RWR, 1 EW pod.
- WWII: Freya-1940 (VHF MSA non-coherent LPRF, `conical_scan`) and Würzburg-Riese-1943 (UHF equivalent).
- Cold War: MPRF fighter synthetic platform + MSA coherent MPRF X-band radar with monopulse and limited ECCM. **No SARH missile asset exists.**
- Modern: synthetic low-observable fighter mounting AESA/LPI radar, wideband RWR/ESM, coherent DRFM pod, and a guided ARH missile with an onboard active radar seeker mount.
- Every parameter is synthetic/illustrative; README and `meta.estimates` explicitly disclaim historical calibration or provenance. RWR remains full-sphere (existing schema limit); WWII sets use a single zero-elevation bar; airframes are placeholders.
- Verified: `verify-configs configs/` → `atmospheres=1 terrains=1 config-set-hash=0xed8afce1c998f5e1 airframes=3`; `ReferenceConfigTests` 10 cases pass; reviewer `#515` inspected YAML/tests and found no SARH misrepresentation (only the Pk docs gap later corrected).

### 2.2 Monte Carlo Pk suite — commit `667836ce3c9303a672795a14a37b510889288ff5`, fixes `51fe595141f5fc97547d33e147e060a3cdc2e574`

Added `monte-carlo-pk [trials]` to `SimCli`, `SimCli/Pk*.cs` (4 files), `SimTests/PkMonteCarloSuiteTests.cs`, and `Docs/PK_SUITE.md`.

- **What Pk means here:** terminal fire-control track accuracy after a 2 s engagement of 20 STT updates at 100 ms cadence (each emitting a **5 ms** dwell): designated aircraft track Firm/Coasting via `TrackerAndFusion.QueryOrdnanceTrackEstimate` within ≤100 m position and ≤60 m/s velocity error. It is a dwell-level composition of real kernels, **not** `SimWorld.AdvanceSteps`, missile flight, fuzing or warhead lethality.
- **Matrix:** 19 rows / 200 trials each / 8 warm-up per row; fixed seeds; computed contrasts, no stored expected outcome or scenario-name branch in the engagement loop.
- **Kernels used:** `WaveformEmitter.Emit`, `RfCulling.FilterTargets`/`FilterEmissions`, `FrontEndReceiver.EvaluateRadarTargets`/`EvaluateRwrEsm`, `CounterCountermeasureGate.Evaluate`, `TrackerAndFusion.Step`, `EwJammerKernel.Step`/`TryBuildEmission`, `BallisticDynamics.Step`, real `FrontEndConfig.ChaffInCellRcsM2` input derived from corridor clouds.
- **Default evidence:** outcome digest `0x296e6cabdf19cdee`; 3,800 trials / 76,000 radar dwell substeps / 16,000 EW substeps / 12,000 chaff substeps; ~0.76 s harness time vs 30 s budget; 0 B in all measured buckets and whole pass; live allocating control 360,448 B / 4,096 substeps.
- **Emergent contrasts (computed):** beaming/MLC +1.000; chaff vs non-Doppler +0.960; chaff on MPRF non-beaming vs beaming +1.000; beaming target masked by chaff vs no chaff +1.000; RGPO LeadingEdge vs legacy +1.000; VGPO RDC vs legacy +0.970; burn-through inside vs outside +0.955; no-jammer control vs jammed far +0.990.
- **Review history:** `#515` (commit `667836c`, report `Docs/Handoffs/review-515-fa1a5350df4a41488569c1bcec9c34ce.md`, report commit `01d51ec`) returned changes requested: 1 Medium (zero-width Wald CI at Pk 0/1) + 3 Low (SOJ ERP docs, non-existent Cold War SARH reference in Pk gaps, update period vs emitted dwell wording). `51fe595` switches to Wilson score intervals (`[0.981, 1.000]` for 200/200, `[0.000, 0.019]` for 0/200, explicit bounds in table), corrects ERP to ≈83.3 kW, removes the SARH config claim, distinguishes 100 ms update period from 5 ms emitted dwell, and adds boundary-CI/report assertions. Recheck `#518` (run `c6c1d15380de42b789c1303e714c19af`, report `Docs/Handoffs/review-518-c6c1d15380de42b789c1303e714c19af.md`, report commit `7f7cf41`) was **approved with no findings** (Moldarium outcome event `519`, resolved event `520`). The reviewer independently rebuilt/tested the export (400 total/396 passed/4 skipped; Pk tests 6/6), ran the CLI, confirmed the documented table matches CLI output with zero diffs, and verified all four findings resolved.

## 3. Divergences and gaps reported to the user

Per the user's direction, deviations from real-world behaviour/expectations are reported here and in the final response; they are not silently treated as implemented.

1. **SARH passive seeker is not modelled (new, explicitly deferred).** A real SARH missile has a passive onboard radar receiver/seeker homing on launcher-illuminated reflected energy. Current code offers only (a) `BindOrdnanceToLauncherTrack`, which hands the launcher radar's track estimate to guidance like a datalink/track handoff, and (b) `SetOrdnanceActiveSeeker`, which requires an onboard transmitting radar and models active homing. Neither implements passive semi-active homing. The Cold War reference package therefore supplies only the MPRF fighter platform/radar; **no SARH asset, label, or claim is shipped**. Implementing a passive seeker/illumination model and schema remains a future slice.
2. **RWR elevation coverage:** receiver antenna is circular `HalfBeamwidthRad` only; reference RWR/ESM and benchmark RWRs are full-sphere. Era-specific azimuth×elevation coverage with zenith/nadir cones is not implementable in the current schema and remains future work.
3. **Chaff obscuration incomplete in the world:** `SimWorld` still hardcodes `FrontEndConfig.ChaffInCellRcsM2 = 0.0`; clouds exist as separate scatterer tracks and 3-DOF bloom decoys. No dispenser corridor model or `ChaffDeployed` emission exists. The Pk suite proves the in-cell math only inside its own harness; do not read it as world integration.
4. **Pk scope limits:** dwell-level kernel harness only; no 6-DOF flight, autopilot, guided missile flyout, fuze/warhead kill, world path, self-screening noise/HOJ rows, spot/frequency-agile jammers, or world chaff obscuration. Velocity tolerance (60 m/s) is a modelling choice declared in `PK_SUITE.md`; clean non-coherent/low-SNR rows are near the boundary. Reference configs are not consumed by the Pk rows.
5. **Roadmap/CONTRACTS naming drift:** `RawBlip`, `AlphaBeta`, 6-state `Kalman_TWS`, `ThreatLibraryMatcher`, `Monopulse_SumDiff` and `Q_anom` do not exist as named v1 implementations/tests. Actual tracker is fixed-slot `TrackSlot` IMM CV/CA + GNN + M-of-N + `QueryOrdnanceTrackEstimate`; `RfArrivalCluster`, `DetectionMeasurement`, `PulseDescriptorWord` are declared-but-unused placeholders; phase-anomaly rejection uses `CrossEyePhaseAnomalyTolRad`/deception. `Docs/ROADMAP.md` now carries an explicit implementation/status note rather than claiming these names exist.
6. **Reference config realism:** illustrative round numbers only; no historical calibration or primary-source provenance; synthetic airframes are placeholders; tracker `init_n` is tuned to dwell cadence; WWII sets are azimuth-plane single-bar models; the ARH seeker uses the existing active-radar path, not a detailed missile-seeker model.
7. **Deferred optimizations remain deferred:** elevation-aware RWR, O(N²) RWR indexing, unchecked propagation kernels, public `FilterEmissions` loss=1 overhead, `PredictImm` optimization, warmed benchmark mode (`Docs/FUTURE_WORK.md`). ADR 0004 remains proposed only; only the user accepts it.

## 4. Untracked/local artifact decisions

| Artifact | Decision | Reason |
| --- | --- | --- |
| `.agent-sync/.gitignore`, `config.json`, `knowledge/*` | Track | Small project bookkeeping/Moldarium scaffold; `runtime/` already ignored by nested ignore. Runtime review runs/helpers remain local. |
| `.agents/hooks.json`, `.pi/mcp.json` | Ignore | Machine-specific absolute paths and local provider/MCP setup; same policy as already-ignored `.codex/config.toml`. |
| `calibration/reference/**` | Ignore | Private NASA/reference material intentionally outside version control per `PHASE_1S` handoffs; optional `SKYDWELL_REFERENCE_ROOT`. |
| `Docs/Reports/RADAR_SPECIF_01.md`, `RADAR_SPECIF_02.md` | Track canonical copies | Referenced by tracked handoffs/reviews as project specifications. |
| root `RADAR_SPECIF_01.md`, `RADAR_SPECIF_02.md` | Ignore | Byte-identical stray duplicates of the canonical tracked copies; left in place, not deleted. |
| `Docs/Handoffs/adversarial-review-phase0-1.md`, `-phase2.md`, `-phase3a.md` | Track unchanged as historical notes | Static-only adversarial inspection notes at old HEADs (`6435889`, `95a4b2b`); **not** formal Moldarium-reviewed approvals and not adjudicated here. Preserve for traceability; findings may be stale/superseded. |
| `Docs/Reports/SLICE_3E_3_FINDINGS_AND_OPEN_TASKS.md` | Track, append continuation status | Durable handoff/report from previous worker; continuation section added. |

## 5. Remaining work / recommended next slices

1. **Passive SARH seeker/illumination slice** (user-owned follow-up after current work): explicit passive radar seeker asset/schema, onboard receiver state, launcher illumination/reflection coupling, ECM/gate effects and Cold War SARH missile config.
2. **World-integrated Pk + chaff obscuration:** move same-cell chaff aggregation/corridor into `SimWorld`, emit `ChaffDeployed`, include world-level guidance/fuzing/warhead lethality; keep allocation/timing gates.
3. **RWR elevation coverage schema** and remaining RF backlog in `FUTURE_WORK.md` as prioritized.
4. **Reconcile literal exit-gate wording** (`Monopulse_SumDiff`/`Q_anom`) with accepted 3D contract; either rename gate to actual phase-anomaly behavior or schedule implementation. Decide whether declared-but-unused Rf contracts are v2 hooks or should be removed.
5. **Warm benchmark mode** to separate JIT warm-up from steady-state p99; external multi-radar replay baselines must be intentionally regenerated because `SearchAccumS` is hashed (no in-repo golden failed).

## 6. Verification summary (final working tree after `51fe595`)

| Check | Result |
| --- | --- |
| `dotnet format --verify-no-changes --no-restore` | Exit 0; standard workspace-load warning only |
| `dotnet build -c Release -m:1 -nodeReuse:false --no-restore` | Build succeeded, 0 warnings, 0 errors |
| Standard Release tests (in-process xUnit runner; DSH testhost parent-handle restriction) | 400 total: 396 passed, 4 skipped, 0 failed (skips are existing `SharedTableTests` requiring `SKYDWELL_REFERENCE_ROOT`) |
| `-p:SimInvariants=true` build + tests | Build 0/0; 402 total: 398 passed, 4 skipped, 0 failed |
| `verify-configs configs/` | Exit 0; `atmospheres=1 terrains=1 config-set-hash=0xed8afce1c998f5e1 airframes=3` |
| `monte-carlo-pk` (default) | Exit 0; compatible digest `0x296e6cabdf19cdee`; timing 762.8/745.4 ms; allocation and timing gates PASS; two runs identical excluding timing line |
| Independent reviews | Slice 3E-3 approved `#512`; Phase 3 increment `#515` findings fixed in `51fe595`, recheck `#518`: **approved, empty findings** |

Testhost note: DSH child-process sandbox denies `testhost` opening its parent process handle, so the compiled assembly was executed in-process through `xunit.runner.utility`; reviewer runs used ordinary `dotnet test` in their fresh export and independently confirmed the same suite results (e.g. `#515`: 395 passed/4 skipped/399 total before the added CI test).

## 7. Durable knowledge

Recorded through Moldarium on 2026-12-17 under session `skydwell-slice3e3-closeout-20261217` (all `observed`; only the user accepts knowledge records):

- `skydwell.phase3.sarh-passive-seeker-gap` (event `521`) — SARH passive seeker is absent; launcher-track handoff is not semi-active homing; no SARH asset shipped.
- `skydwell.performance.radar-phase-stagger-verified` (event `522`) — Slice 3E-3 follow-up approved at `2300b97`, benchmark outcome and deferred work.
- `skydwell.phase3.pk-suite-scope` (event `523`) — dwell-level Pk scope, Wilson CIs, allocation/timing evidence and uncovered world-integration gaps.
- `skydwell.phase3.reference-configs-illustrative` (event `524`) — reference package inventory, synthetic-only provenance disclaimer, no SARH asset, hash `0xed8afce1c998f5e1`.
