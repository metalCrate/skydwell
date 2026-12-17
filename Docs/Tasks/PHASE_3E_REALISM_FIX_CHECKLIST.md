# Phase 3E Realism Fix — Execution Checklist

Status: **Preflight complete; awaiting scope/policy decisions before the first code slice**  
Execution baseline: `2c1eacf` (adds the audit and roadmap; code identical to `d203060`)  
Last updated: 2026-12-17

Requirements source of truth: [REALISM_AND_ASSUMPTIONS_AUDIT.md](../Reports/REALISM_AND_ASSUMPTIONS_AUDIT.md) (findings 1–46)  
Work breakdown: [PHASE_3E_REALISM_FIX_ROADMAP.md](PHASE_3E_REALISM_FIX_ROADMAP.md)

This file is the live tracker for the realism-fix effort. The audit IDs are the requirements; the roadmap supplies intent and a suggested order, but its `Addresses` lists, ownership table, traceability matrix and R4 section contain verified errata (see [Preflight findings](#preflight-findings-verified-against-2c1eacf)). Where they conflict, this file and the audit govern until the roadmap is corrected.

## How to maintain this file

- **Status values:** `Open` (not started), `Ready` (scope/decision complete, implementation may start), `In progress`, `Implemented` (code/tests committed, awaiting independent review), `Partial` (some sub-slices verified, remainder open), `Verified` (independent review approved and evidence recorded), `Deferred` (explicit user approval recorded under Decisions), `Blocked` (state the blocking decision/finding).
- **Only an independent reviewer may move a slice to `Verified`.** Record reviewer identity, reviewed commit, verdict, finding IDs and report path in the Slice log; never self-approve.
- **Every code slice** updates its Slice log row, affected audit rows, Decisions/approvals, Verification ledger, Changed-expectations log and Next action in the same commit (or in the report-only commit that records its review). Do not mark an audit row `Verified` while any of its sub-slices is open.
- **Small chunks:** one coherent bug/model per slice. Split a roadmap task when its bullets need different contracts, owners or models. Do not start a slice until its done test and contract shape are written down.
- **One writer per file.** For parallel work, use disjoint ownership or separate worktrees/branches and let the Lead integrate and re-run the full gate. Shared files (`RfContracts.cs`, `RfDefinitions.cs`, `SimWorld*.cs`, `SimDef.cs`, `ConfigBaker.cs`, `Docs/CONTRACTS.md`) move only in a declared contract-first slice or in integration.
- **No debt laundering:** a fix must not be closed by loosening a tolerance, deleting a gate, hardcoding a per-vehicle exception, or writing an unverified claim. New stochastic draws, mutable state and schema fields require the corresponding hashing, snapshot, warmup and documentation work.
- **Baseline/tolerance policy:** see D2. Record every intentional expected-value/digest/hash change in the Changed-expectations log with old/new values and why.
- **Recovery after compaction:** read the current Goal, this file's **Next action**, **Decisions** and **Slice log**, then `git status --short --branch` and `git log -5 --oneline` before touching code. Do not rely on memory.

## Current state

- **Audit progress:** 0 / 46 verified. No code slice has started; tree is clean at `2c1eacf`.
- **Active slice:** none.
- **Next action:** obtain D1–D3 answers (below), then start the first approved small slice. Recommended pilot: **R1-C1** (gate zero-limit fin/TVC authority, part of #40), followed by **R1-A1** (#41 USSA-76 extension). Both are self-contained; R1-C1 is the smallest complete bug fix and R1-A1 is the smallest model-only environment fix.
- **Why not the whole R1 wave yet:** preflight found that R1-A, R1-C, R1-D and R1-E each bundle ready fixes with items requiring a contract/schema decision or a physics-model decision. Starting them as four parallel epics would repeat the debt the small-slice approach is meant to avoid.

## Decisions

These are the only calls that need an explicit answer before execution. Further technical decisions are recorded as they are made in the slice's design note; do not silently assume them.

| ID | Question / proposed default | Status | Answer / owner |
| --- | --- | --- | --- |
| **D1** | **Completion scope.** Proposed: all 46 audit findings are required, including #46; R1–R3 are the main path. R4 extra items that are not audit findings (Hungarian assignment, mutual interference, gun dispersion/drift, weather/turbulence, etc.) go to a separate optional backlog and do not block Phase 3E completion. | Open | User |
| **D2** | **Changed expectations.** Existing tests/baselines/tolerances may not be changed without explicit human approval (CSHARP rules). Proposed policy: when a fix intentionally changes old behavior, update only the affected expected values/digests/config hash in the same independently reviewed slice, and record old → new and the physical reason in the Changed-expectations log. No tolerance loosening, no silent hash churn, no baseline edits before the physical test is written. | Open | User |
| **D3** | **Post-v1 scope pull-in.** R2-E (bistatic chaff range/Doppler cell) and R3-D/E (polarization mismatch loss) are currently listed as post-v1/inactive in `Docs/ROADMAP.md` and `Docs/CSHARP_MILSIM_RULES.md`. Proposed: the user's adoption of this roadmap explicitly pulls those two items into Phase 3E scope; record the decision in an ADR and update the conflicting docs in that slice. All other post-v1 hooks stay excluded. | Open | User |
| **D4** | **R1-A ceiling.** Proposed implementation: full USSA-76 lapse-rate layers through 84.852 km geopotential (satisfies "at least 80 km" and uses the standard model's full conventional top), integrate pressure per layer, clamp at the documented model top, and extend the wind-knot upper bound consistently (or explicitly document winds above 20 km as last-knot hold). | Proposed lead decision | Lead, note in R1-A1 report |
| **D5** | **R1-D #31 field of regard.** Proposed: do not reuse `AzimuthHalfWidthRad` / `ElevationHalfWidthRad` (search scan volume; `ElevationHalfWidthRad == 0` on the reference cold-war/WWII MSA radars; Az is command-overridable). Either add dedicated gimbal/FOR config fields in a small X contract-first slice, or defer #31 to R3-D/E. | Proposed lead decision | Lead, after D1/D2 |
| **D6** | **R1-C #40 unguided lift.** Proposed: implement fin/TVC gating now; hold `CnAlpha` until there is an authored field or an explicit constant policy. A silent hardcoded `CnAlpha` is debt, not a fix. | Proposed lead decision | Lead, note in R1-C2 report |
| **D7** | **R2-X midcourse datalink.** Proposed: write a short ADR/design note first choosing explicit `RfEmission` messages vs a dedicated datalink bus, capacity, cadence, link budget, receive cone, RWR visibility and snapshot/SoA representation. Do not start coding from "or dedicated bus packets". | Proposed lead decision | Lead, at R2-X design gate |
| **D8** | **R3 architecture.** Proposed: each R3 vertical slice carries its own additive schema/SoA/serializer/doc/test work and, where the change is architectural (tracker tiers, ARH seeker, datalink, gear topology, control laws, polarization), a short ADR. R3-C/B/D-E are split into vertical slices rather than three parallel epics. | Proposed lead decision | Lead, at R3 design gate |

## Preflight findings (verified against `2c1eacf`)

Read-only static verification; no code or tests were changed for preflight. Runtime regression counts are inherited from the last verified Phase 3F commit `d203060` and are not re-measured here.

### PF-01 — Traceability errata in the roadmap

- **R3-C** lists `#15`, `#17`, `#18` and `#9 (roll)`, which belong to EW/aircraft/hinge-moment items, and omits `#39` although the matrix splits `#39` R1-C/R3-C. Its body does not cover `#39` blast overpressure or the target-vulnerability profile.
- **R2-D** lists `#19 (SLB/VGPO per-detection)`; audit `#19` is the ADC/gyro/gear-bump FBW issue (R3-B).
- **R3-D/E** lists `#8`, but the matrix assigns `#8` to R3-X and the body only covers ARH basket under R3-X.
- **#14** is claimed by R2-E but mapped only to R3-D/E in the matrix; **#12** is claimed by R2-X under `#12-track` but mapped only to R2-D; **#13** is claimed by R3-X as `#13-mounts` but is the own-ship navigation-error item, whose wiring lives in X-owned `SimWorld.Rf.cs` and is not assigned to a concrete slice.
- Pseudo-IDs (`#21-minor`, `#9 (roll)`, `#12-track`, `#13-mounts`, `#16-configs`, all R4 labels such as `#32-folding`, `#15-low`, `#11-low`, `#12-low`, `#11-flight`, `#12-env`, `#13-terrain`) are not audit findings. R4's `#20` collides with audit `#20` (FBW law rigidity).
- **Action:** the audit-row mapping in this checklist is authoritative. Correct the roadmap's `Addresses`/matrix and give R4 real task IDs/acceptance criteria when D1 is answered. Do not drop a finding because a task's `Addresses` line omits it.

### PF-02 — Ownership table and wave barriers are not conflict-free

- The table says every file is assigned exactly once, but `SimCore/EwJammerKernel.cs` has no owner; `SimCli/PkEngagement.cs`, `PkScenarios.cs`, `PkMonteCarlo.cs`, `PerformanceSolver.cs`, `Program.cs` and several support files are unassigned. `PkEngagement` calls the RF/chaff/lethality kernels directly and will need changes.
- Listed test files `AtmosphereTests.cs`, `TerrainTests.cs` and `FlightDynamicsTests.cs` do not exist. The real coverage lives in unassigned tests such as `WorldServiceTests.cs`, `FuelMassTests.cs`, `EngineResponseTests.cs`, `GroundEffectTests.cs`, `StationPolarTests.cs`, `P51dBaselineTests.cs`, `SensorConfigTests.cs`, `PkMonteCarloSuiteTests.cs`, `EnergyTests.cs`, `TableFlightTests.cs`, `TailAirflowTests.cs` and others.
- **R2-D/R2-E** require new observable fields on `RfDetection`/`RfReceiverSpec` (`SimCore/RfContracts.cs`, X-owned) and a changed `CounterCountermeasureGate` shape, yet Wave 2A runs before X. **R3-D/E** explicitly edits `RfContracts.cs` and `RfDefinitions.cs` (X-owned) while Wave 3A excludes X; **R3-C/B** add definitions that X must serialize. The "no shared files edited" claim is false for those waves.
- **Action:** treat contract/ABI changes as declared X contract-first slices (with their serializer/docs/test changes), then run D/E implementation slices against the frozen contract. Update ownership to cover `EwJammerKernel.cs`, Pk files, contract docs and all affected tests. Do not run R2-D and R2-E concurrently until their shared observable contract is frozen.

### PF-03 — R1-A (Environment)

- **#41 verified:** `AtmosphereService` clamps at 20 km geopotential and uses a single isothermal layer above 11 km. USSA-76 layers and per-layer pressure integration are required. The wind-knot validation is also capped at the old 20 km `CeilingM` and must be aligned with the new model top. No binary `.simdef` layout change is needed, but `Docs/CONTRACTS.md` currently locks the 20 km clamp and must be updated with the slice.
- **#45 is future-proofing, not a present defect:** every current `RaycastLos` caller is RF. Adding an abstract parameter/member to `ITerrainService` would break terrain test doubles in E/X tests; use an additive default-interface overload or equivalent. Keep the existing two-argument call at 4/3 Earth for backward compatibility. Optical geometric radius is 6,371 km.
- The real A tests are in `WorldServiceTests.cs`, not the roadmap's `AtmosphereTests.cs`/`TerrainTests.cs`. R1-A1 (#41) is ready after a ceiling choice; R1-A2 (#45) is a small additive API slice.

### PF-04 — R1-C (Ordnance and lethality)

- **Ready now:** gate `tvcAuth` on `guidance.TvcMaxRad > 0` and `finAuth` on `guidance.FinMaxRad > 0` in `OrdnanceDynamics.cs:266-286`. This fixes both a fin-only missile diluted by an unused `TvcArmM` and a TVC-only missile diluted by unused fin authority. No schema impact. Split as **R1-C1**.
- **#40 unguided lift is not zero-churn as authored:** `OrdnanceDefinition` and payload schema 1 have no base `CnAlpha`/`CnMax`; an authored value needs C+X schema/baker/docs work, while a hardcoded default is an arbitrary tuning constant. Hold as **R1-C2** pending D6/schema decision.
- **#39 is underspecified:** swept CPA is perpendicular to relative velocity, so radial closing speed at CPA is exactly zero. The roadmap's `v_weapon + v_frag - v_target` does not define fragment ejection direction, radial-belt geometry/tilt, energy averaging or how blast overpressure is represented. Existing tick-start radial closure is at `TerminalLethality.cs:140-141,221-224`, with equivalent calculations in `SimWorld.Soa.cs:643-667` and `SimCli/DlzBaker.cs:379-389`.
- Adding a `V_frag` field to `WarheadParameters` breaks its six-field replay/hash layout (`TerminalLethality.cs:343-386`, `SimWorld.Soa.cs:1046-1055`) and is not zero-churn. Prefer an explicit evaluation parameter/overload or the R3-C capability schema. A defaulted 1800 m/s also changes existing kill outcomes and needs D2 approval. **R1-C3** needs a short physical model note before code; #39's blast-overpressure and aspect-dependent vulnerability parts remain in R3-C and must not be lost.

### PF-05 — R1-E (Tracker and SARH)

- **#37 ready:** `GetEffectiveFrequencyHz` in `TrackerAndFusion.cs:1295-1311` ignores both `det.CenterFrequencyHz` and `sensorCenterFreqHz`; actual transmitter frequency is already populated by `FrontEndReceiver`. Prefer detection center frequency, then sensor center, then band constants; add finite/positive validation. Existing `TrackerFusionTests.cs:398-402` sets `Band=W` with no detection frequency and a 10 GHz sensor center while expecting 94 GHz, so it must be updated with old/new evidence. Bias confirmed: ~5.3% MPRF, 20% Freya, 24.4% Würzburg (audit's "5–20%" understates Würzburg).
- **#22 needs one deterministic capture policy:** removing `if (target.Target != trackedTarget) continue;` is necessary but not sufficient. The real seeker has no descriptor truth for "nearest"; selection should be defined from physical measurements/gates (e.g. highest processed signal among candidates passing gimbal/antenna and Doppler speedgate, with explicit handling of sidelobe returns and the pre-lock/search case). Extra candidate evaluations consume RNG draws and can flip existing world/SARH tests from `Lost`/miss to capture; define the scope and record expected changes under D2. Also decide whether the seeker re-acquires/stays on the old target when a stronger scatterer appears, and keep the anti-emitter self-return check.
- **#34 partly ready:** gimbal receive gain should steer along the tracked gimbal direction with a nose `+X` fallback during search so existing sidelobe tests remain meaningful. Jammer horizon/terrain/chaff omissions are real; atmosphere loss is already applied. Rear-reference currently checks only power vs MDS, with no thermal/jamming SINR, threshold, RNG argument or rear-antenna jammer-gain rule — define that criterion first. Seeker DRFM/CCM belongs to R2-E after the observable contract freeze.

### PF-06 — R1-D RF/EW/chaff contract dependencies

- **#31 FOR cannot use the existing scan fields:** `ElevationHalfWidthRad` is `0.0` on the reference cold-war and WWII MSA radars, `AzimuthHalfWidthRad` is command-overridable/search volume, and ESA background search is already bounded (audit wording "ESA dwells" is overbroad; explicit ESA requests are unbounded). Dedicated gimbal/FOR fields serialize into `.simdef` (`ConfigBaker.cs`, `SimDef.cs`), i.e. X/schema work. Define reject/hold behavior and move the ESA check before module/budget accounting. See D5.
- **#30 SLC:** `RfDetection` carries only total `JsRatioLin`; `SlcNullDepthLin = 0.01` gives 20 dB inflation on SSJ, not necessarily 30 dB. Splitting mainlobe vs sidelobe jamming power requires new observable fields (`RfContracts.cs`, X), a changed FE/CCM signature (`SimWorld.Rf.cs` wiring) and a defined update of both `JsRatioLin` and `SinrLin` for legacy/manual detections. A bool alone is insufficient.
- **#33:** FE has no `chaffClouds` parameter (culling already applies one-way chaff loss; SimWorld passes clouds to culling but not FE). Jammer pattern uses `e.Antenna` from the EW receiver; shipped pods have `half_beamwidth_rad: π`, so there is no world effect until R3-D/E gives the EW pod a real transmit pattern. Define zero-bandwidth jammer overlap behavior. `SimWorld.Rf.cs` and/or FE signature changes are X-coordinated.
- **#35:** chord clipping in `ChaffObscuration.cs` and in-cell dipole resonance are real; legacy `DesignFrequencyHz == 0` returns unity and existing tests pin a band-resonance result, so a fallback is needed. In-cell decorrelation needs dwell and per-cloud `DopplerSpreadMps` at partition time (`ChaffCellSpec` lacks them), and the X-owned callers (`SimWorld.Rf.cs`; also `PkEngagement.cs`) must supply them; non-coherent chaff (`processingGain == 1`) must not be scaled. Resolved chaff still goes through `BandResonanceMultiplier` in `RfMath`; world descriptors carry no dipole data — fix or explicitly document this split. Split chord/resonance from decorrelation.
- **#36:** FE has no terrain, radar AGL or boresight-cone geometry; only `OriginAltitudeM`. `SimWorld` owns `rfTerrain` but does not pass it to FE. Define ray (boresight vs cone), curvature, and whether clutter is gated to the target range cell; simply moving the patch range while adding full clutter at target range is inconsistent. Needs an X/A terrain-geometry contract or an explicitly documented flat-ground approximation.
- **#32:** LPRF blind-speed cancellation on `NonCoherent` radars is real. The "CW processing gain = 1" claim is inaccurate as written: non-coherent CW returns 1, but coherent CW gets `max(1, B·PW)` from pulse compression. Decide `B·dwell` vs `dwell/rxBw`, mirror `WaveformEmitter.ComputeProcessingGainLin`, and keep non-coherent at 1. Folding/aliasing remains R4, so #32 stays partial after R1.
- **#27:** the noiseless HOJ bearing is real. Decide whether `σ = AngleSigmaRad = HalfBeamwidthRad` is the intended model or a monopulse-like function of J/N; report the same sigma in the detection. Using the passed `ref rng` adds draws to the shared stream and changes replay hashes — requires D2 handling.
- **Not audit findings / defer:** `RfMath.InterpolateLogClamped` is only evaluated at nodes and has no physical reference; geometric dB/km interpolation is not justified by the audit. Item 8's two-way side×side culling is a tightening that breaks `RfCullingTests.cs:707-712` expectations (survivors `[1,5]` lose power below MDS) and is incomplete for mismatched Tx/Rx beamwidths. Track as a separate cleanup if justified, not as `#21-minor`. Do not edit `RfCulling` under an audit ID.

### PF-07 — R2/R3 architectural decisions not yet specified

- **R2-D/E shared observable schema:** units, sign, derivation and legacy fallbacks for leading-edge offset, monopulse quadrature anomaly, per-detection SLB/VGPO, plus RWR capability/noise/boresight/elevation fields must be frozen before implementation. Which truth fields remain and who may read them needs an explicit contract.
- **R2-E closing rate:** "target-minus-rear-reference beat Doppler" is not what the current rear-reference direct-path detection measures; nominal closing speed needs a config source; angle-only PN must reconcile with `OrdnanceTrackEstimate`/`StepGuided` (C-owned). This is a cross-sector C/E design, not a kernel-only edit. "Channel code" has no existing field; define matching from frequency/bandwidth/hop fields or add schema.
- **R2-X datalink:** unresolved bus representation and lifecycle (see D7). Fuze IFF bypass and telemetry/sensor identity marking are more separable than the datalink and should not wait for it; `LastTargetHint` is written by E-owned `TrackerAndFusion` and read by unassigned Pk code.
- **R3-C:** split navigation/guidance-law/autopilot, warhead/fuze/vulnerability, and DLZ into vertical slices. R3-X's ARH acquisition basket and "dedicated lightweight seeker tracker" are not defined; reuse/extend the passive seeker model or add a new contract only after design. R3-B tailwheel topology, steering/differential braking, G-LOC, TSFC/afterburner, downwash/dihedral/fuselage coefficients have no authored parameters/model forms yet. Do not start them as three monolithic parallel tasks.

### PF-08 — Scope, baselines and verification gate

- **Post-v1 conflict:** polarization mismatch and bistatic RCS are explicitly excluded in the v1 rules/ROADMAP; R2-E bistatic chaff geometry and R3-D/E polarization loss require the scope decision in D3 and an ADR/docs update. Without it an independent reviewer should reject those changes.
- **Pinned values:** `ReferenceConfigTests.cs:20` and `SensorConfigTests.cs:264-265` hard-code `0xf2e7be50c99d562e`; `ROADMAP.md` references it in prose. Any reference YAML change in R3-X breaks them and needs an approved expectation update. No `SimTests/Baselines/` numeric blob exists beyond `FlightReplayGateTests.cs`, but replay/RNG/hash assertions across tests are still baselines.
- **Config gate command:** `dotnet run --project SimCli -c Release --no-build -- verify-configs configs/` succeeds and includes the recursive `configs/reference/` assets (`airframes=3`). `verify-configs configs/reference` alone currently fails with "Sensor mount does not resolve to a compatible asset"; do not add that as a gate unless the baker is intentionally changed.
- **Roadmap gate omissions:** replay-hash/RNG-vector/scratch-isolation gates, analyzer fixtures, new SoA/snapshot coverage under `SIM_INVARIANTS`, allocation gates beyond `monte-carlo-pk`, and docs parity are not listed. Use the fuller gate in this file.
- **In environment:** normal `dotnet test` testhost cannot `OpenProcess` its parent under DSH; previous phases used the in-process xUnit runner (see Verification gate). Treat that as an environment workaround, not a reason to skip tests. Invariant build must be followed by a normal Release rebuild before shipping standard binaries.

## Verification gate for every slice

Run from the repository root on the slice commit. Record exact counts/outputs in the Verification ledger. If a command cannot run, stop and report why; do not mark the slice verified.

1. `dotnet format --verify-no-changes --no-restore`
2. `dotnet build -c Release -m:1 -nodeReuse:false` — 0 warnings, 0 errors
3. Standard tests (in-process runner while the testhost limitation holds):
   `dotnet SimTests/bin/Release/net8.0/Skydwell.XunitRunner.dll SimTests/bin/Release/net8.0/SimTests.dll`
   Expect 0 failed; record discovered/passed/skipped (baseline `d203060`: 439 / 435 / 0 failed / 4 pre-existing `SharedTableTests` skips).
4. Invariant build + tests (separate clean build):
   `dotnet build -c Release -p:SimInvariants=true -m:1 -nodeReuse:false`
   `dotnet SimTests/bin/Release/net8.0/Skydwell.XunitRunner.dll SimTests/bin/Release/net8.0/SimTests.dll`
   Then rebuild normal Release before any standard run: `dotnet build -c Release -m:1 -nodeReuse:false`
5. `dotnet run --project SimCli -c Release --no-build -- verify-configs configs/`
6. `dotnet run --project SimCli -c Release --no-build -- monte-carlo-pk`
7. When analyzers/runtime gates/hot paths are touched: `pwsh -File SimTests/AnalyzerFixtures/Verify.ps1`; allocation/scratch/replay tests in the suite must report 0 B / 0 Gen-0 and preserved live-world hashes.
8. When YAML, public schemas, contract docs or architecture change: run the affected EM/DLZ sweeps, update `Docs/CONTRACTS.md`, `Docs/ORDNANCE_SCHEMA.md`, `Docs/SENSOR_SCHEMA.md`, `Docs/AIRFRAME_SCHEMA.md`, `Docs/ROADMAP.md`, `configs/reference/README.md` as applicable, and record baseline approvals.
9. Independent review before `Verified`: commit the reviewed code, open/record the review, then commit the report under `Docs/Handoffs/` and update Moldarium. The Lead runs the gates; the reviewer must be independent of the author and may approve the exact reviewed SHA only.

## Proposed R1 slice map

`R1-A/C/D/E` from the roadmap are epics, not slices. Suggested decomposition; adjust only with a note in Decisions. Each slice gets its own gate/review row in the Slice log.

| Slice | Audit | Scope | Readiness |
| --- | --- | --- | --- |
| **R1-A1** | #41 | USSA-76 layers/pressure integration through the model top; align wind bound; update contracts/tests | Ready after D4 |
| **R1-A2** | #45 | Additive LOS medium (RF 4/3 default, optical geometric radius) with horizon tests | Ready; additive-interface option only |
| **R1-C1** | #40 (part) | Gate fin/TVC authority on their own nonzero limits; regression for fin-only/TVC-only | **Ready now** — recommended first slice |
| **R1-C2** | #40 (part) | Unguided `CnAlpha` lift/weathercock stability | Blocked on D6/schema or explicit default policy |
| **R1-C3** | #39 (part) | Fragment ejection velocity model, belt tilt, energy, CPA-state closure | Blocked on physical model note + D2 baseline approval; #39 remains partial until R3-C |
| **R1-D1** | #32 (part) | Gate blind-speed cancellation on coherent PD; fix/unify CW gain with `WaveformEmitter`; tests for non-coherent beaming + coherent CW | Ready after CW formula choice; folding stays R4 |
| **R1-D2** | #35 (part) | Clip interior chord; dipole resonance in in-cell partition with legacy fallback | Ready after fallback decision + D2 expected-value updates |
| **R1-D3** | #35 (part) | Coherent-only in-cell decorrelation using dwell and `DopplerSpreadMps`; resolved-chaff resonance consistency | Needs `ChaffCellSpec`/X caller wiring; split from D2 |
| **R1-D4** | #30 | Separate main/side jammer power observables; SLC nulls sidelobe only; update Js/SINR | Needs X `RfContracts`/SimWorld + FE/CCM signature contract |
| **R1-D5** | #31 | Dedicated gimbal/FOR for explicit MSA STT/SAM and ESA dwells; reject/hold semantics | Needs X schema/serialization contract or defer to R3-D/E (D5) |
| **R1-D6** | #33 | Jammer antenna gain, true spectral-overlap fraction, chaff-extinction wiring; zero-BW rule | Needs FE signature/X wiring; real pod Tx pattern belongs R3-D/E |
| **R1-D7** | #36 | Ground-intersection clutter geometry/patch range instead of `losUnit.Z < 0` | Needs terrain/geometry contract decision |
| **R1-D8** | #27 | Deterministic Gaussian HOJ bearing error with chosen sigma model | Needs sigma/RNG decision + D2 replay handling |
| **R1-D9** | — | `RfMath` interpolation/two-way culling cleanup | Not an audit finding; defer unless independently justified |
| **R1-E1** | #37 | Prefer measured detection/sensor center frequency; validation; update existing W-band test | Ready; recommended early small slice |
| **R1-E2** | #22 | Remove handle lock-in; deterministic mainlobe/Doppler-gated capture policy; seduction/chaff tests | Needs capture-policy decision + D2 expected changes |
| **R1-E3** | #34 (part) | Steer receive mainlobe along gimbal with search fallback; jammer horizon/terrain/chaff; rear-reference SINR criterion | Partly ready; rear-reference criterion open; DRFM stays R2-E |
| **R1-E4** | #34 (part) | Seeker DRFM/CCM observables | In R2-E after observable contract freeze |

## Audit item checklist (authoritative)

Status is per audit finding. A finding with work in more than one task stays `Open`/`Partial` until every part is verified. Evidence records the slice commit and the test/report that proves the claim.

| # | Sev | Finding | Roadmap task(s) | Sector | Status | Evidence / notes |
| --- | --- | --- | --- | --- | --- | --- |
| 1 | High | Missile assumes INS/GNSS and exact range/closing/t_go; passive seekers get 3D truth estimate | R3-C | C | Open | Requires explicit NavigationSuite/GuidanceLaw/handoff design |
| 2 | High | Every guided missile has vertical gyro / unconditional gravity compensation | R3-C | C | Open | Tie to navigation capability |
| 3 | High | 360° omniscient pre-handoff HOBS turn-in before seeker handoff | R3-C | C | Open | HandoffMode/LoblFovOnly, seeker-aware guidance |
| 4 | High | Wind-AoA probe + exact mass/thrust/moment cancellation in autopilot | R3-C | C | Open | Optional 3-loop autopilot, C+X schema |
| 5 | High | Rigid [20,30]/[50,100] Hz PN/APN-only clocks; no low-rate/analog/other laws | R3-C | C | Open | Additive schema; preserve legacy defaults |
| 6 | High | Launcher-to-missile datalink is infinite-range, noiseless, unjammable, zero-latency | R2-X | X (+C/E) | Open | D7 design note first; see PF-02/PF-07 |
| 7 | High | Mandatory proximity fuze; time-only arming; contact/kinetic impossible | R3-C | C | Open | Contact/kinetic + G/distance arming; X replay impacts |
| 8 | Medium | ARH is full 16-track IMM radar; binds first Firm slot instead of INS-cued basket | R3-X | X (+C/E?) | Open | Needs lightweight seeker/basket design; see PF-07 |
| 9 | High | Every radar, incl. WWII Freya/Würzburg, runs digital 9-state IMM + 16-track GNN | R3-D/E | E (+X) | Open | TrackerKind tiers + raw/2D output contract |
| 10 | High | Universal NCTR (HRR/JEM) regardless of era, coherence or target propulsion | R2-D | D (+X) | Open | Explicit capability + coherence + propulsion gating |
| 11 | High | Mandatory 2D Az+El monopulse and circular pencil beam; no fan/cosecant beams | R3-D/E | D/E (+X) | Open | Split beamwidths; additive taper/validity contract |
| 12 | High | Full-sphere RWR, no boresight/elevation blind cones, mainlobe-to-mainlobe intercept | R2-D | D (+X) | Open | RWR observable/capability contract first; #12-track is separate telemetry item |
| 13 | High | Perfect own-ship INS/attitude/velocity/clock on every sensor platform | R3-D/E | D/E/X | Open | Hook + X wiring; not assigned concretely yet (PF-01) |
| 14 | Medium | One global modern FrontEnd/Ccm config for all eras | R3-D/E | D/X | Open | Per-radar configs; R2-E #14 claim is errata |
| 15 | Medium | EW pod 360° steering, simultaneous Tx/Rx, hardcoded 0.5 s drop timer | R3-D/E | D (+X) | Open | Pod FOR/look-through/Tx pattern/hold config |
| 16 | Medium | Unlimited chaff/flare and weapon stores; no magazine, cooldown, pylon mass/drag | R3-X | X (+B/C) | Open | New SoA/snapshot fields; split stores work |
| 17 | High | Infinite hydraulic hinge-moment authority; no blowback/stick-force limits | R3-B | B | Open | Authored hinge-moment model; frozen P-51 baseline approval |
| 18 | High | Tricycle gear only; no taildraggers, steering or differential braking | R3-B | B | Open | Gear topology schema/design required |
| 19 | Medium | Perfect ADC/AoA vane/rate gyro/accelerometer; gear reactions in FBW G-loop | R3-B | B | Open | Sensor lag/noise hooks; separate gear from aero load feedback |
| 20 | Medium | Rigid binary SAS vs FBW; no CAS/stick-pusher/landing laws | R3-B | B | Open | Decouple load-factor/AoA limits from control mode |
| 21 | High | Omniscient same-faction/owner IFF bypass in proximity fuzes | R2-X | X | Open | Remove bypass, retain arm/owner safety only; independently sliceable |
| 22 | High | SARH locks onto `EntityHandle`; cannot be seduced by chaff/decoy/wingman | R1-E | E | Open | R1-E2; capture policy + RNG/test updates needed |
| 23 | High | SARH closing speed leaks illuminator/missile truth velocity and un-noised LOS; fake 500 m world point | R2-E | E (+C/X) | Open | Cross-sector closing-rate/angle-only guidance design; PF-07 |
| 24 | High | RWR/ESM gets exact EntityHandle and noiseless frequency/bandwidth/PRF/mode; EW tunes instantly | R2-D | D (+X) | Open | `PulseDescriptorWord`/IFM/PDW observable design; PF-07 |
| 25 | High | Radar associates DRFM/HOJ by `e.Emitter == t.Target`/strongest jammer identity; breaks escort | R2-D | D (+X?) | Open | Replace with angular/frequency collocation; X wiring if needed |
| 26 | High | CCM gates read internal jammer `RfDeceptionParams`; batch scalar per-dwell guards | R2-D | D (+X) | Open | Observable fields on `RfDetection`; per-detection arrays; contract first |
| 27 | High | HOJ strobes emit noiseless ground-truth bearing + exact jammer handle | R1-D | D | Open | R1-D8; sigma/RNG decision; handle removal tied R2-D |
| 28 | High | Proximity fuze omnisciently waits for exact geometric CPA; no forward-canted trigger/delay | R3-C | C | Open | Physical fuze beam entry + delay; tie to #7/#39 |
| 29 | High | DLZ baking uses target truth every tick and `Detonated`, ignoring seeker/datalink/battery/lethal kill | R3-C | C | Open | Seeker/datalink/battery-constrained DLZ + kinetic variants |
| 30 | High | SLC cancels mainlobe self-screening jamming; 20 dB inflation | R1-D | D (+X) | Open | R1-D4; needs main/side power observables + gate signature |
| 31 | High | No FOR/gimbal limits on MSA STT/SAM and explicit ESA dwells; rearward steering | R1-D | D (+X) | Open | R1-D5 / D5; dedicated gimbal/FOR fields; scan fields unsafe |
| 32 | High | LPRF blind speeds applied to non-coherent WWII radars; CW gain wrong; folding missing | R1-D + R4 | D | Open | R1-D1 for coherence/CW; range/Doppler folding remains R4; CW claim corrected |
| 33 | High | Noise jammers ignore jammer beam, real spectral overlap and chaff extinction | R1-D | D (+X) | Open | R1-D6; FE signature/SimWorld wiring; pod Tx pattern in R3-D/E |
| 34 | High | SARH fixed nose +X gain; ignores DRFM; skips jammer LOS/chaff; rear-ref ignores jamming/noise | R1-E + R2-E | E (+D/X) | Open | R1-E3 gimbal/jammer/rear-ref; R1-E4 DRFM/CCM after R2-D contract |
| 35 | High | Chaff in-cell ignores dipole resonance; chord overcounts interior; gets full coherent gain | R1-D | D (+X) | Open | R1-D2 chord/resonance; R1-D3 decorrelation + caller wiring; legacy fallback |
| 36 | High | Look-down clutter triggers on `losUnit.Z < -1e-4` without ground intersection | R1-D | D (+X) | Open | R1-D7; needs terrain/geometry contract; PF-06 |
| 37 | Medium | Tracker Doppler ignores `sensorCenterFreqHz`; 5–24% radial-velocity bias | R1-E | E | Open | R1-E1 ready; update `TrackerFusionTests` expectation |
| 38 | Medium | FrequencyAgility/PriJitter dead; polarization unused; ESA sub-array beamwidth | R3-D/E | D/X | Open | Agility/jitter and ESA width additive; polarization needs D3 |
| 39 | High | Warhead omits V_frag/blast; aspect-independent target sphere/subset assumptions | R1-C + R3-C | C | Open | R1-C3 V_frag (model note needed); R3-C blast/vulnerability profile; D2 |
| 40 | High | Control allocation dilutes fins when TVC limit is zero; unguided lacks CnAlpha lift | R1-C | C | Open | R1-C1 gating ready now; R1-C2 needs schema/D6 |
| 41 | High | Atmosphere density/pressure/temperature freeze above 20 km | R1-A | A (+X docs) | Open | R1-A1; USSA-76 layers; contracts and `WorldServiceTests` |
| 42 | High | No structural limits, gear-up terrain collision, rolling resistance or pilot G-LOC | R3-B | B (+X) | Open | Split limits/ground/propulsion; G-LOC model undefined |
| 43 | High | Scalar +X thrust; throttle-linear fuel with no idle/TSFC/afterburner; prop effects absent | R3-B | B | Open | Propulsion/fuel slice; B+X state serialization |
| 44 | High | Station/table aero gaps: downwash, dihedral Cl_beta, fuselage moments, flaps/slats, table ground effect | R3-B | B | Open | Split aero derivative work; frozen P-51/F-16 baselines need approval |
| 45 | Medium | 4/3 RF Earth radius hardcoded for all `RaycastLos`; optical should use geometric radius | R1-A | A | Open | R1-A2; additive interface; default RF 4/3 must stay |
| 46 | Medium | Chaff and flares forced into identical rectangular burn/bloom model | R4 | C | Open | Required per D1 proposal; give real slice/acceptance criteria, not optional label |

### R4 optional backlog (not audit findings; scope D1)

These appear only in roadmap R4 and have no audit ID, owner or acceptance test yet. If D1 keeps them optional, move them to a separate backlog rather than tracking them as Phase 3E completion criteria.

- MPRF range folding / LPRF–MPRF Doppler aliasing (part of audit #32; plan alongside R1-D1/R4).
- Hungarian/Munkres optimal GNN assignment; mutual radar-to-radar interference; multi-point aspect-dependent RCS tables.
- Decoupled chaff dispersion/diffusion vs flare mass-burn/IR output (#46 is the audit item); 3D gun spin drift, cannon self-destruct timers, muzzle-velocity dispersion.
- Continuous Dryden/von Kármán turbulence, non-ISA hot/cold-day offsets, rain/weather RF attenuation, heightfield terrain/out-of-bounds clamping, higher-order flight integrator.

## Slice log

| Slice | Audit | Status | Owner | Commit(s) | Tests / evidence | Independent review | Notes |
| --- | --- | --- | --- | --- | --- | --- | --- |
| S0 | — | Done (docs only) | Lead | this commit | `git status` clean; no code changed | n/a (tracker only) | Preflight checklist; roadmap errata logged in PF-01/PF-02 |

## Verification ledger

Record the exact output summary for each slice. "Inherited" is not a substitute for running the gate on code slices.

| Slice | Commit | Format | Release build | Standard tests (D/P/F/S) | Invariant tests (D/P/F/S) | verify-configs | monte-carlo-pk | Other gates | Report |
| --- | --- | --- | --- | --- | --- | --- | --- | --- | --- |
| Baseline `d203060` (inherited) | `d203060` | pass | 0 warn / 0 err | 439 / 435 / 0 / 4 | 441 / 437 / 0 / 4 | pass (`airframes=3`, hash `0xf2e7be50c99d562e`) | 19 rows, 3800 trials, digest `0x296e6cabdf19cdee`, alloc/timing pass | analyzer fixtures previously pass; invariant binary rebuilt to normal after invariant run | `Docs/Reports/PHASE_3F_IMPLEMENTATION_REPORT.md` |
| | | | | | | | | | |

## Changed-expectations / baseline approvals (D2)

No changes yet. For each entry: slice, test/baseline or pinned hash, old value → new value, physical reason, reviewer/report, user approval reference.

| Slice | Test / baseline | Old | New | Reason | Approval |
| --- | --- | --- | --- | --- | --- |
| | | | | | |

## Deferred / out-of-scope log (explicit user approval only)

| Audit # | What is deferred | Reason | Approved by / date | Revisit trigger |
| --- | --- | --- | --- | --- |
| | | | | |

## Next action

1. User answers D1 (scope), D2 (baseline/expectation policy) and D3 (post-v1 pull-in). D4–D8 are proposed lead decisions; user may override.
2. After D2/D3, Lead corrects roadmap traceability/ownership errata (or adds a short "Errata superseded by checklist" note) in a docs-only commit; no code yet.
3. Start **R1-C1** (recommended): add fin/TVC-zero regression tests, gate the two authority terms on their own limits, run full gate, commit, request independent review.
4. Then **R1-A1** (#41): write analytical USSA-76 tests for 25/40/60/top km first, implement layers/pressure/wind-bound/contract update, run full gate, review.
5. Continue down the R1 slice map, updating this file after every slice. Do not start a contract-dependent slice (R1-D3–D8, R2-D/E, R3) until its contract decision is recorded.
