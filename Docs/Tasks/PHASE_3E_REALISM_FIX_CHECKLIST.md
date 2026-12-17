# Phase 3E Realism Fix — Execution Checklist

Status: **Batches B1–B4 verified; batch B5 (R1-D3 coherent chaff decorrelation + resolved-chaff resonance consistency) implemented with full gate passed — awaiting independent review**
Execution baseline: `2c1eacf` (adds the audit and roadmap; code identical to `d203060`)
Last updated: 2026-12-17

Requirements source of truth: [REALISM_AND_ASSUMPTIONS_AUDIT.md](../Reports/REALISM_AND_ASSUMPTIONS_AUDIT.md) (findings 1–46)  
Work breakdown: [PHASE_3E_REALISM_FIX_ROADMAP.md](PHASE_3E_REALISM_FIX_ROADMAP.md)

This file is the live tracker for the realism-fix effort. The audit IDs are the requirements; the roadmap supplies intent and a suggested order, but its `Addresses` lists, ownership table, traceability matrix and R4 section contain verified errata (see [Preflight findings](#preflight-findings-verified-against-2c1eacf)). Where they conflict, this file and the audit govern until the roadmap is corrected.

The checklist is split into three non-overlapping buckets at the user's direction (2026-12-17):

1. **Main items** — current execution scope. Work proceeds in small, coherent batches (usually 1–2 related slices), each followed by an independent review before the next batch.
2. **R4 extras** — lower-priority polish, including audit #46 and the non-audit R4 list. Not current work.
3. **Future ROADMAP steps** — items whose natural home is a later main-ROADMAP phase (Phase 4/5/post-v1) or deferred flight-model calibration. Not current work; to be delegated later.

An audit ID appears once in its owning bucket. Where a single finding spans buckets (for example #32), the main row states what closes in the current scope and the other bucket names the deferred sub-item.

## How to maintain this file

- **Status values:** `Open` (not started), `Ready` (scope/decision complete, implementation may start), `In progress`, `Implemented` (code/tests committed, awaiting independent review), `Partial` (some sub-slices verified, remainder open), `Verified` (independent review approved and evidence recorded), `Deferred` (explicit user approval recorded under Decisions), `Blocked` (state the blocking decision/finding).
- **Only an independent reviewer may move a slice to `Verified`.** Record reviewer identity, reviewed commit, verdict, finding IDs and report path in the Slice log; never self-approve.
- **Every code slice** updates its Slice log row, affected audit rows, Decisions/approvals, Verification ledger, Changed-expectations log and Next action in the same commit (or in the report-only commit that records its review). Do not mark an audit row `Verified` while any of its sub-slices is open.
- **Small chunks:** one coherent bug/model per slice. Split a roadmap task when its bullets need different contracts, owners or models. Do not start a slice until its done test and contract shape are written down.
- **One writer per file.** For parallel work, use disjoint ownership or separate worktrees/branches and let the Lead integrate and re-run the full gate. Shared files (`RfContracts.cs`, `RfDefinitions.cs`, `SimWorld*.cs`, `SimDef.cs`, `ConfigBaker.cs`, `Docs/CONTRACTS.md`) move only in a declared contract-first slice or in integration.
- **No debt laundering:** a fix must not be closed by loosening a tolerance, deleting a gate, hardcoding a per-vehicle exception, or writing an unverified claim. New stochastic draws, mutable state and schema fields require the corresponding hashing, snapshot, warmup and documentation work.
- **Baseline/tolerance policy:** see D2. Existing expected values/digests/hashes/tolerances may change only after explicit user approval with old → new values and physical justification. Record the approval in the Changed-expectations log before committing the change.
- **Recovery after compaction:** read the current Goal, this file's **Next action**, **Decisions** and **Slice log**, then `git status --short --branch` and `git log -5 --oneline` before touching code. Do not rely on memory.

## Current state

- **Main progress:** **3 / 35 main audit items fully verified** (#41 atmosphere, #37 tracker frequency, #30 SLC mainlobe/sidelobe split); **#40 is Partial** (R1-C1 verified, R1-C2 unguided lift open); **#32 is Partial** (R1-D1 coherent blind-speed/CW gain verified, folding/aliasing is in R4 extras); **#35 is Partial** (R1-D2 chord/resonance verified, R1-D3 decorrelation/resolved consistency open). Batch B1 is closed: review #551 requested three Low text/tracker cleanups on `fe4436e`; fixed in `a0fdc86`; recheck #554 approved with no findings (`ce1e85b`, `f7085bf`; outcomes 552/555, resolutions 553/556).
- **Batch B2 is verified and closed:** R1-E1 (#37) + R1-D1 (#32 in-scope part) were implemented in `60eec2c`: detection `CenterFrequencyHz` → sensor center → band fallback with validation; coherent-only LPRF blind-speed notch; coherent CW/LPI dwell-time gain sharing `WaveformEmitter.ComputeProcessingGainLin` across FE/SARH; tests in `TrackerFusionTests` and `FrontEndEccmTests`; `Docs/CONTRACTS.md` updated. User approved D2 option (a) for the W-band fixture (detection center 94 GHz, expected −300 m/s kept). Review #558 on `60eec2c` requested only one Low contract wording fix (R558-F1) in `57d5aaf`; recheck #561 approved `0d72ca3` with no findings (`f50d69b`; outcomes 559/562, resolutions 560/563).
- **Batch B3 implemented (R1-D2, #35 in-scope part):** `ChaffObscuration.ComputeChaffPathAttenuationLin` now clips ray-sphere entry/exit parameters to `[0,1]` so interior endpoints shorten the chord (zero-length segment contributes no chord). `PartitionInCellRcsM2` now uses `ResonanceLin(c / WavelengthM, DesignFrequencyHz, ResonanceHalfWidthHz)` instead of aircraft-body `BandResonanceMultiplier`; legacy `DesignFrequencyHz==0` clouds are non-resonant (unity). Added interior-chord and dipole-resonance tests; updated `Docs/CONTRACTS.md`. Two D2 approvals recorded: (1) legacy VHF in-cell expectation 40.5 → 30.0 m²; (2) SARH target-dispensed chaff closed-loop fixture release step 48 → 30 (at 48 corrected chord clipping still loses lock at step78 with chaff losses 8.22x/7.78x, but target is destroyed at minMiss 14.1 m because the old overcount had made the screen artificially opaque; at step30 the same target-survival/lock-loss/chaff-loss assertions pass). Full standard 453/449/0/4; SIM_INVARIANTS 455/451/0/4; Pk digest unchanged; format/build/config/analyzers pass.
- **B3 review #565:** `openrouter/deepseek/deepseek-v4.1-flash-1214` (high) approved `ca056b2` with **findings none**; report committed at `6062ac5`; Moldarium outcome 566, resolution 567. #35 is now `Partial` (R1-D2 verified; R1-D3 coherent decorrelation/resolved consistency open).
- **Batch B4 implemented (R1-D4/R2, #30):** contract-first addition of `RfDetection.MainlobeJsRatioLin` and `SidelobeJsRatioLin`; `FrontEndReceiver` classifies each noise jammer against the receiver mainlobe and fills both ratios (plus HOJ strobe split); `CounterCountermeasureGate` SLC now nulls only `SidelobeJsRatioLin` by `SlcNullDepthLin`, leaves mainlobe SSJ untouched, recomputes `JsRatioLin`/`SinrLin`, and keeps historical all-sidelobe fallback for legacy detections with both split fields zero. Added direct CCM tests (main-only, side-only, mixed, legacy, invalid split) and end-to-end FE→CCM test. No existing expectations changed; Pk digest unchanged because Pk scenarios use no SLC. Full standard 455/451/0/4; SIM_INVARIANTS 457/453/0/4; format/build/config/Pk/analyzers pass.
- **B4 review #569:** `openrouter/deepseek/deepseek-v4.1-flash-1214` (high) approved `01a0a41` with **findings none**; report committed at `bfa1c1f`; Moldarium outcome 570, resolution 571. #30 is `Verified`.
- **Batch B5 implemented (R1-D3, #35 remaining part):** `ChaffCellSpec.CoherentIntegrationTimeS` added (validated finite nonnegative; zero disables decorrelation for legacy callers; ignored when `HasDoppler` false); `PartitionInCellRcsM2` now scales coherent in-cell chaff contribution by `min(1, 1/(1 + 2*DopplerSpreadMps*T/lambda))`. `SimWorld` supplies the dwell CPI in the cell; `PkEngagement` supplies `PkModel.RadarDwellS` (Pk clouds have zero spread, so Pk is unchanged). Resolved chaff now uses dipole resonance at the actual carrier: new `ResolvedChaffRcsM2` helper, and `SimWorld` pre-compensates the isotropic `RcsProfile` for `RfMath.QueryRcsM2`'s band multiplier so the resolved return evaluates to `EffectiveRcsM2 * resonance`; legacy design0 clouds stay unity. Added decorrelation tests (time/dwell, spread0, noncoherent, zero time, invalid time) and resolved-resonance helper tests; `Docs/CONTRACTS.md` updated. No existing expectations changed; Pk digest unchanged. Full standard 457/453/0/4; SIM_INVARIANTS 459/455/0/4; format/build/config/Pk/analyzers pass.
- **Deferred buckets:** R4 extras (audit #46 plus non-audit polish) and Future ROADMAP steps (10 audit items plus sub-items) are recorded but deliberately not being implemented now.
- **Active batch (B5):** R1-D3 implemented and full gate passed; commit candidate and run one independent review before marking #35 verified or starting B6.
- **Next action:** commit B5 candidate and request independent review; fix/recheck findings. After closure, if approved #35 becomes fully verified (4/35). Then choose B6 from remaining main items: R1-E2/E3 SARH capture policy/gimbal/jammer/rear-reference (needs capture-policy decision + likely D2), R1-D5+ contract/schema items, or R2-D/E observable contract work.
- **Why not the whole R1 wave:** preflight found that R1-A, R1-C, R1-D and R1-E each bundle ready fixes with items requiring a contract/schema decision or a physics-model decision. Starting them as four parallel epics would repeat the debt this small-batch cadence is meant to avoid.

## Decisions

User answers were recorded on 2026-12-17. Further technical decisions are recorded as they are made in the slice's design note; do not silently assume them.

| ID | Question / proposed default | Status | Answer / owner |
| --- | --- | --- | --- |
| **D1** | **Scope and cadence.** User: split the checklist into main items, R4 extras, and items that belong to future steps of the main ROADMAP. Work main items only for now; do not batch-fix everything; fix a coherent small batch and run an independent review. The three buckets below implement this. | **Answered** | User, 2026-12-17 |
| **D2** | **Changed expectations.** User: ask for explicit user approval with justification for every change to an existing expected value, digest, hash or tolerance. No existing expectation may be edited silently; record old → new and the physical reason in the Changed-expectations log before committing. New tests only may be added without approval. **Approval granted for R1-E1:** set the existing W-band fixture's detection `CenterFrequencyHz = 94 GHz` and keep expected −300 m/s (test-input correction, not tolerance relaxation); see Changed-expectations log. | **Answered** | User, 2026-12-17 |
| **D3** | **Post-v1 scope.** User: the post-v1 items (R2-E bistatic chaff cell / channel coding and R3-D/E polarization mismatch) land in the post-v1/future section of the checklist to be delegated later; they are not part of current main work. No ADR/scope pull-in is needed now. | **Answered — deferred** | User, 2026-12-17 |
| **D4** | **R1-A ceiling.** Applied lead decision: full USSA-76 lapse-rate layers through 84.852 km geopotential (satisfies "at least 80 km" and uses the standard model's full conventional top), pressure integrated per layer, clamp at documented model top, wind knots allowed through 84.852 km geopotential and last knot held above. | Applied in R1-A1 | Lead; recorded in R1-A1 report and `Docs/CONTRACTS.md` |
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
- **#45 is future-proofing, not a present defect:** every current `RaycastLos` caller is RF. Adding an abstract parameter/member to `ITerrainService` would break terrain test doubles in E/X tests; if implemented later, use an additive default-interface overload or equivalent and keep the existing two-argument call at 4/3 Earth. Optical geometric radius is 6,371 km. Per D1, #45/R1-A2 is in the Future ROADMAP bucket (Phase 4), not current work.
- The real A tests are in `WorldServiceTests.cs`, not the roadmap's `AtmosphereTests.cs`/`TerrainTests.cs`. R1-A1 (#41) is implemented in batch B1 with new reference rows at 25/40/60/80 km and the 84.852 km top, top/sea-level clamp tests, and wind-knot range tests through the model top; `Docs/CONTRACTS.md` now specifies the extended model.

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

## Main items — current execution scope

### Main R1 slice map

`R1-A/C/D/E` from the roadmap are epics, not slices. Suggested decomposition for main items only; adjust with a note in Decisions. Each slice gets its own gate row in the Verification ledger and is included in the next independent review batch.

| Slice | Audit | Scope | Readiness |
| --- | --- | --- | --- |
| **R1-A1** | #41 | USSA-76 layers/pressure integration through the model top; align wind bound; update contracts/tests | **Verified in B1 (`fe4436e` reviewed via recheck #554 on `a0fdc86`)** |
| **R1-C1** | #40 (part) | Gate fin/TVC authority on their own nonzero limits; regression for fin-only/TVC-only | **Verified in B1 (`eacf41b` reviewed via recheck #554 on `a0fdc86`)** |
| **R1-C2** | #40 (part) | Unguided `CnAlpha` lift/weathercock stability | Blocked on D6/schema or explicit default policy |
| **R1-C3** | #39 (part) | Fragment ejection velocity model, belt tilt, energy, CPA-state closure | Blocked on physical model note + D2 approval; #39 remains partial until R3-C |
| **R1-D1** | #32 (part) | Gate blind-speed cancellation on coherent PD; fix/unify CW gain with `WaveformEmitter`; tests for non-coherent beaming + coherent CW | **Verified in B2 (`60eec2c`; recheck #561 approved `0d72ca3`)**; folding is R4 extras |
| **R1-D2** | #35 (part) | Clip interior chord; dipole resonance in in-cell partition with legacy fallback | **Verified in B3 (`ca056b2`, review #565 approved, findings none)** |
| **R1-D3** | #35 (part) | Coherent-only in-cell decorrelation using dwell and `DopplerSpreadMps`; resolved-chaff resonance consistency | **Implemented in B5 candidate; independent review pending** |
| **R1-D4** | #30 | Separate main/side jammer power observables; SLC nulls sidelobe only; update Js/SINR | **Verified in B4 (`01a0a41`, review #569 approved, findings none)** |
| **R1-D5** | #31 | Dedicated gimbal/FOR for explicit MSA STT/SAM and ESA dwells; reject/hold semantics | Needs X schema/serialization contract or defer to R3-D/E (D5) |
| **R1-D6** | #33 | Jammer antenna gain, true spectral-overlap fraction, chaff-extinction wiring; zero-BW rule | Needs FE signature/X wiring; real pod Tx pattern belongs R3-D/E |
| **R1-D7** | #36 | Ground-intersection clutter geometry/patch range instead of `losUnit.Z < 0` | Needs terrain/geometry contract decision |
| **R1-D8** | #27 | Deterministic Gaussian HOJ bearing error with chosen sigma model | Needs sigma/RNG decision + D2 replay approval |
| **R1-E1** | #37 | Prefer measured detection/sensor center frequency; validation; W-band fixture D2 approval granted | **Verified in B2 (`60eec2c`; recheck #561 approved `0d72ca3`)** |
| **R1-E2** | #22 | Remove handle lock-in; deterministic mainlobe/Doppler-gated capture policy; seduction/chaff tests | Needs capture-policy decision + D2 expected changes |
| **R1-E3** | #34 (part) | Steer receive mainlobe along gimbal with search fallback; jammer horizon/terrain/chaff; rear-reference SINR criterion | Partly ready; rear-reference criterion open; DRFM stays R2-E |
| **R1-E4** | #34 (part) | Seeker DRFM/CCM observables | In R2-E after observable contract freeze |

### Main audit checklist (35 findings)

Status is per audit finding. A finding with work in more than one task stays `Open`/`Partial` until every part is verified. Evidence records the slice commit and the test/report that proves the claim.

| # | Sev | Finding | Roadmap task(s) | Sector | Status | Evidence / notes |
| --- | --- | --- | --- | --- | --- | --- |
| 1 | High | Missile assumes INS/GNSS and exact range/closing/t_go; passive seekers get 3D truth estimate | R3-C | C | Open | Requires explicit NavigationSuite/GuidanceLaw/handoff design |
| 2 | High | Every guided missile has vertical gyro / unconditional gravity compensation | R3-C | C | Open | Tie to navigation capability |
| 3 | High | 360° omniscient pre-handoff HOBS turn-in before seeker handoff | R3-C | C | Open | HandoffMode/LoblFovOnly, seeker-aware guidance |
| 4 | High | Wind-AoA probe + exact mass/thrust/moment cancellation in autopilot | R3-C | C | Open | Optional 3-loop autopilot, C+X schema |
| 5 | High | Rigid [20,30]/[50,100] Hz PN/APN-only clocks; no low-rate/analog/other laws | R3-C | C | Open | Additive schema; preserve legacy defaults |
| 7 | High | Mandatory proximity fuze; time-only arming; contact/kinetic impossible | R3-C | C | Open | Contact/kinetic + G/distance arming; X replay impacts |
| 8 | Medium | ARH is full 16-track IMM radar; binds first Firm slot instead of INS-cued basket | R3-X | X (+C/E?) | Open | Needs lightweight seeker/basket design; see PF-07 |
| 9 | High | Every radar, incl. WWII Freya/Würzburg, runs digital 9-state IMM + 16-track GNN | R3-D/E | E (+X) | Open | TrackerKind tiers + raw/2D output contract |
| 10 | High | Universal NCTR (HRR/JEM) regardless of era, coherence or target propulsion | R2-D | D (+X) | Open | Explicit capability + coherence + propulsion gating |
| 11 | High | Mandatory 2D Az+El monopulse and circular pencil beam; no fan/cosecant beams | R3-D/E | D/E (+X) | Open | Split beamwidths; additive taper/validity contract |
| 12 | High | Full-sphere RWR, no boresight/elevation blind cones, mainlobe-to-mainlobe intercept | R2-D | D (+X) | Open | RWR observable/capability contract first; telemetry identity marking is a separate R2-X enabler |
| 13 | High | Perfect own-ship INS/attitude/velocity/clock on every sensor platform | R3-D/E | D/E/X | Open | Hook + X wiring; assign concrete slice in R3 planning |
| 14 | Medium | One global modern FrontEnd/Ccm config for all eras | R3-D/E | D/X | Open | Per-radar configs; R2-E #14 claim is errata |
| 15 | Medium | EW pod 360° steering, simultaneous Tx/Rx, hardcoded 0.5 s drop timer | R3-D/E | D (+X) | Open | Pod FOR/look-through/Tx pattern/hold config |
| 21 | High | Omniscient same-faction/owner IFF bypass in proximity fuzes | R2-X | X | Open | Remove bypass, retain arm/owner safety only; independently sliceable |
| 22 | High | SARH locks onto `EntityHandle`; cannot be seduced by chaff/decoy/wingman | R1-E | E | Open | R1-E2; capture policy + RNG/test updates needed |
| 23 | High | SARH closing speed leaks illuminator/missile truth velocity and un-noised LOS; fake 500 m world point | R2-E | E (+C/X) | Open | Cross-sector closing-rate/angle-only guidance design; PF-07 |
| 24 | High | RWR/ESM gets exact EntityHandle and noiseless frequency/bandwidth/PRF/mode; EW tunes instantly | R2-D | D (+X) | Open | `PulseDescriptorWord`/IFM/PDW observable design; PF-07 |
| 25 | High | Radar associates DRFM/HOJ by `e.Emitter == t.Target`/strongest jammer identity; breaks escort | R2-D | D (+X?) | Open | Replace with angular/frequency collocation; X wiring if needed |
| 26 | High | CCM gates read internal jammer `RfDeceptionParams`; batch scalar per-dwell guards | R2-D | D (+X) | Open | Observable fields on `RfDetection`; per-detection arrays; contract first |
| 27 | High | HOJ strobes emit noiseless ground-truth bearing + exact jammer handle | R1-D | D | Open | R1-D8; sigma/RNG decision; handle removal tied R2-D |
| 28 | High | Proximity fuze omnisciently waits for exact geometric CPA; no forward-canted trigger/delay | R3-C | C | Open | Physical fuze beam entry + delay; tie to #7/#39 |
| 29 | High | DLZ baking uses target truth every tick and `Detonated`, ignoring seeker/datalink/battery/lethal kill | R3-C | C | Open | Seeker/datalink/battery-constrained DLZ + kinetic variants |
| 30 | High | SLC cancels mainlobe self-screening jamming; 20 dB inflation | R1-D | D (+X) | **Verified** — review #569 on `01a0a41` | R1-D4: `RfDetection.MainlobeJsRatioLin`/`SidelobeJsRatioLin` filled by FE; CCM SLC nulls side only, leaves mainlobe SSJ; legacy all-sidelobe fallback; direct + end-to-end tests; contract updated; approved with empty findings |
| 31 | High | No FOR/gimbal limits on MSA STT/SAM and explicit ESA dwells; rearward steering | R1-D | D (+X) | Open | R1-D5 / D5; dedicated gimbal/FOR fields; scan fields unsafe |
| 32 | High | LPRF blind speeds applied to non-coherent WWII radars; CW gain wrong; folding missing | R1-D + R4 | D | **Partial — R1-D1 verified; folding R4 extras** | R1-D1 (`60eec2c`, recheck #561 approved `0d72ca3`): blind-speed notch gated on `CoherentPulseDoppler`; coherent CW/LPI gain shared via `WaveformEmitter.ComputeProcessingGainLin` (`B*dwell`) across FE/SARH; tests for non-coherent beaming, coherent control, CW helper and FE SNR; folding/aliasing remains R4 extras |
| 33 | High | Noise jammers ignore jammer beam, real spectral overlap and chaff extinction | R1-D | D (+X) | Open | R1-D6; FE signature/SimWorld wiring; pod Tx pattern in R3-D/E |
| 34 | High | SARH fixed nose +X gain; ignores DRFM; skips jammer LOS/chaff; rear-ref ignores jamming/noise | R1-E + R2-E | E (+D/X) | Open | R1-E3 gimbal/jammer/rear-ref; R1-E4 DRFM/CCM after R2-D contract; bistatic cell is future |
| 35 | High | Chaff in-cell ignores dipole resonance; chord overcounts interior; gets full coherent gain | R1-D | D (+X) | Implemented — awaiting B5 review | R1-D2 (`ca056b2`): interior chords clipped; in-cell dipole resonance at `c/WavelengthM`; legacy unity; approved #565 findings none. R1-D3 (B5 candidate): coherent-only decorrelation by spread*CPI/lambda; resolved chaff dipole resonance with profile pre-compensation; legacy/zero-time/noncoherent unchanged; tests + contract updated |
| 36 | High | Look-down clutter triggers on `losUnit.Z < -1e-4` without ground intersection | R1-D | D (+X) | Open | R1-D7; needs terrain/geometry contract; PF-06 |
| 37 | Medium | Tracker Doppler ignores `sensorCenterFreqHz`; 5–24% radial-velocity bias | R1-E | E | **Verified** — recheck #561 on `0d72ca3` | R1-E1 (`60eec2c`): detection `CenterFrequencyHz` → sensor center → band fallback; negative/non-finite detection center rejected; W-band fixture D2-approved (`CenterFrequencyHz=94 GHz`, expected −300 kept); new precedence/fallback tests; approved with empty findings |
| 38 | Medium | FrequencyAgility/PriJitter dead; polarization unused; ESA sub-array beamwidth | R3-D/E | D/X | Open | Agility/jitter and ESA width in main scope; polarization sub-item moved to Future per D3 |
| 39 | High | Warhead omits V_frag/blast; aspect-independent target sphere/subset assumptions | R1-C + R3-C | C | Open | R1-C3 V_frag (model note needed); R3-C blast/vulnerability profile; D2 approval |
| 40 | High | Control allocation dilutes fins when TVC limit is zero; unguided lacks CnAlpha lift | R1-C | C | Partial — R1-C1 verified; R1-C2 open | R1-C1 gating verified by recheck #554 on `a0fdc86`: `GuidedOrdnanceTests.FinOnlyAuthorityDoesNotDependOnUnusedTvcArmMoment` and `TvcOnlyAuthorityDoesNotDependOnUnusedFinAerodynamics` (both fail on old code, pass on fix); R1-C2 unguided lift remains open (D6) |
| 41 | High | Atmosphere density/pressure/temperature freeze above 20 km | R1-A | A (+X docs) | **Verified** — recheck #554 on `a0fdc86` | R1-A1 (`fe4436e`): USSA-76 layers to 84.852 km top; analytical rows at 25/40/60/80/84.852 km; clamp + wind-bound tests; `Docs/CONTRACTS.md` updated; full B1 gate passed; R551-F2 duplicate sentence removed; approved with empty findings |

## R4 extras — deferred polish (not current work)

These are lower-priority refinements from roadmap R4 and audit #46. They do not block main items. `#46` is in this bucket per audit's R4 mapping and user direction to work main items only; it will need its own slice/acceptance test when picked up.

| Ref | Item | Source | Status | Notes |
| --- | --- | --- | --- | --- |
| **#46** | Chaff and flares forced into identical rectangular burn/bloom model | Audit #46 / roadmap R4 | Deferred | Separate chaff dispersion/diffusion vs flare mass-burn/IR output; no work now |
| #32-folding | MPRF range folding / LPRF–MPRF Doppler aliasing | Roadmap R4; remaining part of audit #32 | Deferred | Plan after R1-D1 coherent/CW fix |
| R4-01 | Hungarian/Munkres optimal GNN assignment | Roadmap R4 | Deferred | No audit ID or acceptance test yet |
| R4-02 | Mutual radar-to-radar interference | Roadmap R4 | Deferred | No audit ID or acceptance test yet |
| R4-03 | Multi-point aspect-dependent RCS tables | Roadmap R4 | Deferred | Audit's RCS profile is single-point; no audit ID |
| R4-04 | 3D gun projectile spin drift, cannon self-destruct timers, muzzle-velocity dispersion | Roadmap R4 | Deferred | No audit ID or acceptance test yet |
| R4-05 | Continuous Dryden/von Kármán turbulence | Roadmap R4 | Deferred | Gust field exists; continuous turbulence is polish |
| R4-06 | Non-ISA hot/cold-day offsets, rain/weather RF attenuation | Roadmap R4 | Deferred | Roadmap audit calls out ISA-only; lower priority |
| R4-07 | Heightfield terrain / out-of-bounds clamping | Roadmap R4 | Deferred | No audit ID |
| R4-08 | Higher-order (RK2/RK4) flight integrator | Roadmap R4 | Deferred | Only if stiff modes demand it |
| R4-09 | `RfMath.InterpolateLogClamped` / two-way culling cleanup | Preflight PF-06 | Deferred | Not an audit finding; needs independent justification + RfCulling test approval |

## Future ROADMAP steps — deferred to later phases (not current work)

Per D1/D3, these audit findings fit later main-ROADMAP phases or the deferred flight-model/calibration effort rather than the current main batch. They stay visible here; do not implement or close them in current slices. Each will be delegated later with its own acceptance criteria.

| # | Sev | Finding | Natural home on main ROADMAP | Related roadmap task | Status |
| --- | --- | --- | --- | --- | --- |
| 6 | High | Launcher-to-missile datalink is infinite-range, noiseless, unjammable, zero-latency | Phase 4 cross-domain fusion & latency-modeled datalinks / Phase 5 weapon flow | R2-X | Future — D7 design note before delegation |
| 16 | Medium | Unlimited chaff/flare and weapon stores; no magazine, cooldown, pylon mass/drag | Phase 5 pilot & weapon flow (stores/LOAL) | R3-X | Future |
| 17 | High | Infinite hydraulic hinge-moment authority; no blowback/stick-force limits | Phase 1 flight-model/calibration expansion | R3-B | Future |
| 18 | High | Tricycle gear only; no taildraggers, steering or differential braking | Phase 1 flight-model/calibration expansion (WWII ground ops) | R3-B | Future |
| 19 | Medium | Perfect ADC/AoA vane/rate gyro/accelerometer; gear reactions in FBW G-loop | Phase 1/5 avionics & pilot systems | R3-B | Future |
| 20 | Medium | Rigid binary SAS vs FBW; no CAS/stick-pusher/landing laws | Phase 1 flight-model/calibration expansion | R3-B | Future |
| 42 | High | No structural limits, gear-up terrain collision, rolling resistance or pilot G-LOC | Phase 1 structural/ground model + Phase 5 G-LOC/redout | R3-B | Future |
| 43 | High | Scalar +X thrust; throttle-linear fuel with no idle/TSFC/afterburner; prop effects absent | Phase 1 flight-model/calibration expansion (propulsion/fuel) | R3-B | Future |
| 44 | High | Station/table aero gaps: downwash, dihedral Cl_beta, fuselage moments, flaps/slats, table ground effect | Phase 1 flight-model/calibration expansion (station/table aero) | R3-B | Future |
| 45 | Medium | 4/3 RF Earth radius hardcoded for all `RaycastLos`; optical should use geometric radius | Phase 4 EO/IR optical LOS; no current optical caller | R1-A (R1-A2 deferred) | Future — forward hook only; default RF 4/3 unaffected |

Future sub-items without their own audit ID:

- **R2-E bistatic chaff resolution cell & illuminator channel coding** (roadmap R2-E item 3): post-v1/future per D3; do not implement during R2-E main observables work. Revisit when bistatic/PCL work is delegated.
- **R3-D/E polarization mismatch loss** (sub-item of audit #38): post-v1/future per D3; audit #38's main row covers only FrequencyAgility, PriJitter and ESA sub-array beamwidth.
- **R3-X multiple sensor mounts of the same kind** (roadmap pseudo-ID `#13-mounts`) and other non-audit R3-X extras: evaluate at R3-X design gate; not current.
- **R2-X telemetry/sensor identity separation** (`#12-track`): this is a small main enabler for #12/#24; schedule with R2-X after R2-D contract freeze.

## Slice log

| Slice | Audit | Status | Owner | Commit(s) | Tests / evidence | Independent review | Notes |
| --- | --- | --- | --- | --- | --- | --- | --- |
| S0 | — | Done (docs only) | Lead | this commit | `git status` clean; no code changed | n/a (tracker only) | Preflight checklist; roadmap errata logged in PF-01/PF-02 |
| R1-C1 | #40 (part) | **Verified** | Lead | `eacf41b` + cleanup `a0fdc86` | Added 2 regressions; both fail on old authority formula and pass on fix. Standard 448/444/0/4 and invariant 450/446/0/4 on final B1 candidate; focused GuidedOrdnance 13/13, TerminalLethality 11/11; format pass; Release 0 warnings/errors | Review #551 on `fe4436e`: CHANGES_REQUESTED, R551-F1..F3 Low only (`ce1e85b`); recheck #554 on `a0fdc86`: **APPROVED, findings none** (`f7085bf`) | R551-F1 duplicated comment removed; no existing expectations changed; Moldarium outcomes 552/555, resolutions 553/556 |
| R1-A1 | #41 | **Verified** | Lead | `fe4436e` + cleanup `a0fdc86` | Added 7 test cases (5 reference rows incl. 25/40/60/80/84.852 km, top/sea clamp, wind-bound range); standard 448/444/0/4; SIM_INVARIANTS 450/446/0/4; format/build/config/Pk/analyzers pass | Review #551 on `fe4436e`: CHANGES_REQUESTED, R551-F1..F3 Low only (`ce1e85b`); recheck #554 on `a0fdc86`: **APPROVED, findings none** (`f7085bf`) | USSA-76 layers/pressure through 84.852 km top; D4 applied; R551-F2 duplicate sentence removed; no existing expectations changed; Moldarium outcomes 552/555, resolutions 553/556 |
| R1-E1 | #37 | **Verified** | Lead | `60eec2c` + cleanup `0d72ca3` | Added 1 tracker test (detection center, sensor fallback, invalid center); W-band fixture D2-approved; focused TrackerFusion 8/8; full standard 451/447/0/4; invariants 453/449/0/4; format/build/config/Pk/analyzers pass | Review #558 on `60eec2c`: CHANGES_REQUESTED, R558-F1 Low only (`57d5aaf`); recheck #561 on `0d72ca3`: **APPROVED, findings none** (`f50d69b`) | Changed `SimCore/TrackerAndFusion.cs` frequency precedence/validation; test-input correction approved by user; outcomes 559/562, resolutions 560/563 |
| R1-D1 | #32 (part) | **Verified** | Lead | `60eec2c` + cleanup `0d72ca3` | Added 2 RF tests (non-coherent LPRF beaming survives, coherent control still blind; CW gain helper and FE SNR ratio); focused FrontEndEccm 8/8; full standard 451/447/0/4; invariants 453/449/0/4; format/build/config/Pk/analyzers pass | Review #558 on `60eec2c`: CHANGES_REQUESTED, R558-F1 Low only (`57d5aaf`); recheck #561 on `0d72ca3`: **APPROVED, findings none** (`f50d69b`) | Shared gain helper `WaveformEmitter` used by FE and SARH; blind-speed gate coherence; folding stays R4 extras; contract attribution corrected in `0d72ca3`; outcomes 559/562, resolutions 560/563 |
| R1-D2 | #35 (part) | **Verified** | Lead | `ca056b2` | Added interior-chord test (4 cases) and in-cell dipole-resonance test (X/12GHz/VHF/Ka/legacy); updated approved VHF legacy expectation and SARH fixture release timing; focused ChaffObscuration 15/15; full standard 453/449/0/4; invariants 455/451/0/4; format/build/config/Pk/analyzers pass | Review #565 on `ca056b2`: **APPROVED, findings none** (`Docs/Handoffs/review-565-269135cb8ff2445eac1904f289b12c5f.md`, report commit `6062ac5`) | `ComputeChaffPathAttenuationLin` clipped chord; `PartitionInCellRcsM2` resonance at c/WavelengthM; `Band` metadata only; D2 approvals recorded in log; outcomes 566, resolution 567 |
| R1-D4 | #30 | **Verified** | Lead | `01a0a41` | Added 2 tests (direct CCM main/side/mixed/legacy/invalid; FE→CCM split); focused FrontEndEccm 10/10; full standard 455/451/0/4; invariants 457/453/0/4; format/build/config/Pk/analyzers pass | Review #569 on `01a0a41`: **APPROVED, findings none** (`Docs/Handoffs/review-569-d5585723b9c4461c81133939f84f80ff.md`, report commit `bfa1c1f`) | Added `MainlobeJsRatioLin`/`SidelobeJsRatioLin` to RfDetection; FE fills split; CCM SLC side-only; legacy fallback; no existing expectations changed; outcomes 570, resolution 571 |
| R1-D3 | #35 (part) | Implemented — awaiting B5 review | Lead | this commit | Added 2 tests (coherent decorrelation + resolved resonance helper); focused ChaffObscuration 17/17; full standard 457/453/0/4; invariants 459/455/0/4; format/build/config/Pk/analyzers pass | B5 independent review pending | `ChaffCellSpec.CoherentIntegrationTimeS`; decorrelation in partition; resolved chaff resonance precompensation in SimWorld; Pk/SimWorld callers updated; no existing expectations changed |

## Verification ledger

Record the exact output summary for each slice. "Inherited" is not a substitute for running the gate on code slices.

| Slice | Commit | Format | Release build | Standard tests (D/P/F/S) | Invariant tests (D/P/F/S) | verify-configs | monte-carlo-pk | Other gates | Report |
| --- | --- | --- | --- | --- | --- | --- | --- | --- | --- |
| Baseline `d203060` (inherited) | `d203060` | pass | 0 warn / 0 err | 439 / 435 / 0 / 4 | 441 / 437 / 0 / 4 | pass (`airframes=3`, hash `0xf2e7be50c99d562e`) | 19 rows, 3800 trials, digest `0x296e6cabdf19cdee`, alloc/timing pass | analyzer fixtures previously pass; invariant binary rebuilt to normal after invariant run | `Docs/Reports/PHASE_3F_IMPLEMENTATION_REPORT.md` |
| R1-C1 | `eacf41b` | pass | 0 warn / 0 err | 441 / 437 / 0 / 4 at slice commit; 448 / 444 / 0 / 4 on B1 candidate | covered by B1 candidate run: 450 / 446 / 0 / 4 | pass (`airframes=3`, hash `0xf2e7be50c99d562e`) | 19 rows, 3800 trials, digest `0x296e6cabdf19cdee`, alloc/timing pass | focused GuidedOrdnance 13/13, TerminalLethality 11/11; old-code sensitivity confirmed (2 new tests fail) | Review #551 changes_requested; recheck #554 approved on `a0fdc86` (`review-554-af689f2e390e44a18f6aeadee2d067da.md`) |
| R1-A1 | `fe4436e` | pass | 0 warn / 0 err | 448 / 444 / 0 / 4 | 450 / 446 / 0 / 4 | pass (`airframes=3`, hash `0xf2e7be50c99d562e`) | 19 rows, 3800 trials / 76000 dwells, digest `0x296e6cabdf19cdee`, alloc 0 B/76000+ etc + timing 841 ms pass | analyzer fixtures via equivalent loop (pwsh 7 unavailable): Clean pass; RS0030 Linq/Random/Clock/ExplicitConcat; SKY001 Interpolation; SKY002 Add/AddAssign; normal Release rebuilt after invariant run | Review #551 changes_requested; recheck #554 approved on `a0fdc86` (`review-554-af689f2e390e44a18f6aeadee2d067da.md`) |
| B1 recheck candidate | `a0fdc86` | pass | 0 warn / 0 err | 448 / 444 / 0 / 4 | 450 / 446 / 0 / 4 | pass (`airframes=3`, hash `0xf2e7be50c99d562e`) | 19 rows, 3800 trials / 76000 dwells, digest `0x296e6cabdf19cdee`, alloc/timing pass (1004 ms) | Comment/contract cleanups only; standard suite and invariant suite rerun; normal Release restored | Recheck #554 APPROVED, findings none (`f7085bf`) |
| B2 candidate (R1-E1 + R1-D1) | `60eec2c` | pass | 0 warn / 0 err | 451 / 447 / 0 / 4 | 453 / 449 / 0 / 4 | pass (`airframes=3`, hash `0xf2e7be50c99d562e`) | 19 rows, 3800 trials / 76000 dwells, digest `0x296e6cabdf19cdee` unchanged; alloc/timing pass (982.5 ms) | analyzer fixtures: Clean pass; RS0030 Linq/Random/Clock/ExplicitConcat; SKY001 Interpolation; SKY002 Add/AddAssign; normal Release restored after invariants | Review #558 changes_requested (R558-F1 Low docs only); recheck #561 approved on `0d72ca3` (`review-561-0de45daefbdf4fdebe8ad424491df7a8.md`) |
| B2 recheck candidate | `0d72ca3` | n/a (docs only) | unchanged | unchanged from `60eec2c` | unchanged | unchanged | unchanged | Only `Docs/CONTRACTS.md` wording and tracker updated; no code/test changes | Recheck #561 APPROVED, findings none (`f50d69b`) |
| B3 candidate (R1-D2) | `ca056b2` | pass | 0 warn / 0 err | 453 / 449 / 0 / 4 | 455 / 451 / 0 / 4 | pass (`airframes=3`, hash `0xf2e7be50c99d562e`) | 19 rows, 3800 trials / 76000 dwells, digest `0x296e6cabdf19cdee` unchanged; alloc/timing pass (797.8 ms) | analyzer fixtures: Clean pass; RS0030 Linq/Random/Clock/ExplicitConcat; SKY001 Interpolation; SKY002 Add/AddAssign; normal Release restored after invariants | Review #565 APPROVED, findings none (`6062ac5`) |
| B4 candidate (R1-D4) | `01a0a41` | pass | 0 warn / 0 err | 455 / 451 / 0 / 4 | 457 / 453 / 0 / 4 | pass (`airframes=3`, hash `0xf2e7be50c99d562e`) | 19 rows, 3800 trials / 76000 dwells, digest `0x296e6cabdf19cdee` unchanged; alloc/timing pass (845.1 ms) | analyzer fixtures: Clean pass; RS0030 Linq/Random/Clock/ExplicitConcat; SKY001 Interpolation; SKY002 Add/AddAssign; normal Release restored after invariants | Review #569 APPROVED, findings none (`bfa1c1f`) |
| B5 candidate (R1-D3) | this commit | pass | 0 warn / 0 err | 457 / 453 / 0 / 4 | 459 / 455 / 0 / 4 | pass (`airframes=3`, hash `0xf2e7be50c99d562e`) | 19 rows, 3800 trials / 76000 dwells, digest `0x296e6cabdf19cdee` unchanged; alloc/timing pass (873.7 ms) | analyzer fixtures: Clean pass; RS0030 Linq/Random/Clock/ExplicitConcat; SKY001 Interpolation; SKY002 Add/AddAssign; normal Release restored after invariants | B5 independent review pending |

## Changed-expectations / baseline approvals (D2)

| Slice | Test / baseline | Old | New | Reason | Approval |
| --- | --- | --- | --- | --- | --- |
| R1-E1 | `SimTests/TrackerFusionTests.cs` W-band tracker fixture (`TrackerDoppler...` block) | Detection `Band=W`, `CenterFrequencyHz=0`, sensor center 10 GHz, Doppler derived from 94 GHz, expected `LastRangeRateMps=-300` via hardcoded W band center | Detection `Band=W`, `CenterFrequencyHz=94 GHz`, sensor center 10 GHz, same Doppler/expected `-300`; new tests cover detection-center precedence (9.5 GHz) and sensor-center fallback | The old fixture gave the tracker contradictory carrier data (94 GHz Doppler with a 10 GHz sensor and no measured detection center); populating the real measured W-band carrier keeps the expected −300 m/s without relaxing tolerance and lets the new precedence work correctly | User approved option (a) on 2026-12-17 in response to the D2 question with justification |
| R1-D2 (resonance) | `SimTests/ChaffObscurationTests.cs` legacy VHF in-cell expectation | Legacy non-resonant cloud (`DesignFrequencyHz=0`) at VHF received `30 m² × 1.35 = 40.5 m²` via aircraft-body `BandResonanceMultiplier` | `30.0 m²` at VHF (unity coupling for no authored dipole resonance); new resonance test asserts X=30, 12 GHz=15, VHF≈1.182, Ka≈0.1908 m² | Removes the aircraft-body band multiplier from in-cell partition; dipole resonance is evaluated at `c / WavelengthM`; legacy clouds with no design frequency have unity coupling. Pk clouds are legacy X-band so digest is unchanged | User approved 40.5 → 30.0 on 2026-12-17 with justification before edit |
| R1-D2 (SARH chaff fixture) | `SimTests/SarhSeekerTests.cs` `ClosedLoopSarhTargetDispensesChaffThroughWorldApiAndBreaksLock` chaff release threshold | `step >= 48` with full-diameter overcounted interior chords produced lock loss and target survival | `step >= 30` (still after lock at step 2); target survives, lock is lost after dispense, and first-lost diagnostics show chaff loss >1 on a leg. At step 48 with corrected chord clipping, lock is still lost at step 78 (chaff losses 8.223x/7.776x) but target is destroyed at minMiss 14.1 m | Correct chord clipping reduced target-dispensed cloud optical depth; releasing at step 30 preserves the original acceptance intent (chaff breaks guidance and target survives) without production tuning or relaxing assertions | User approved release step 48 → 30 on 2026-12-17 with justification before edit |

## Deferred / out-of-scope log

| Audit # / ref | What is deferred | Reason | Approved by / date | Revisit trigger |
| --- | --- | --- | --- | --- |
| #46 and R4 extras | Chaff/flare dispersion split, folding/aliasing, non-audit R4 polish | D1: main items only for now; R4 is a separate bucket | User, 2026-12-17 | After main items; pick R4 batches separately |
| #6, #16–#20, #42–#45 | Datalink, stores, flight-model/calibration items, G-LOC, optical LOS hook | D1: fit later main-ROADMAP phases or calibration; not current main work | User, 2026-12-17 | When the owning later phase is scheduled/delegated |
| R2-E bistatic chaff cell, R3-D/E polarization | Post-v1 items | D3: land in post-v1/future section to be delegated later | User, 2026-12-17 | When post-v1 work is delegated |

## Next action

1. D1–D3 are answered; D4 is applied; D5–D8 remain proposed lead decisions. D2 approvals for R1-E1 W-band fixture and for R1-D2 VHF expectation + SARH fixture release timing were granted by the user on 2026-12-17 and recorded in the Changed-expectations log.
2. **B1 is verified and closed:** R1-C1 (`eacf41b`, cleanup `a0fdc86`) and R1-A1 (`fe4436e`, cleanup `a0fdc86`) reviewed in #551 and rechecked/approved in #554 on `a0fdc86`. Reports at `ce1e85b` and `f7085bf`; Moldarium outcomes 552/555, resolutions 553/556. #41 is `Verified`; #40 is `Partial` (R1-C1 verified, R1-C2 open).
3. **B2 is verified and closed:** R1-E1 (`60eec2c`, cleanup `0d72ca3`) and R1-D1 (`60eec2c`, cleanup `0d72ca3`) reviewed in #558 (one Low docs finding only R558-F1) and rechecked/approved in #561 on `0d72ca3`. Reports at `57d5aaf` and `f50d69b`; Moldarium outcomes 559/562, resolutions 560/563. #37 is `Verified`; #32 is `Partial` (R1-D1 verified, folding/aliasing in R4 extras).
4. **B4 is verified and closed:** R1-D4/R2 (#30) candidate `01a0a41` was approved by review #569 with findings none (report `bfa1c1f`; Moldarium outcome 570, resolution 571). #30 is `Verified`. Main status: 3/35 fully verified (#41, #37, #30); #32, #35, #40 partial.
5. **B5 candidate ready for independent review:** R1-D3 (#35 remaining) at this commit, base `57c94fd`: `ChaffCellSpec.CoherentIntegrationTimeS` + coherent in-cell decorrelation in `PartitionInCellRcsM2`; `ResolvedChaffRcsM2` helper; SimWorld supplies CPI and pre-compensates resolved isotropic `RcsProfile` band multiplier for dipole resonance; PkEngagement supplies `PkModel.RadarDwellS`; tests in `ChaffObscurationTests.cs`; `Docs/CONTRACTS.md` updated. No existing expectation changed; Pk digest unchanged (`0x296e6cabdf19cdee`). Note: full standard suite showed one transient failure of `PkMonteCarloSuiteTests.PkReportPrintsTableDeterministicSummaryAndGateEvidence` (missing allocation-gate PASS) on the first run; the test passed alone immediately and the full rerun passed 457/453/0/4, CLI Pk gate passed. Record as possible environment/flakiness observation for reviewer.
6. Request independent review on B5, fix/recheck findings, then if approved mark #35 verified (4/35). Next candidate B6: R1-E2/E3 SARH capture policy/gimbal/jammer/rear-reference (needs capture-policy decision + likely D2), R1-D5+ contract/schema items, or R2-D/E observable contract work. Continue small batches; do not touch R4 extras or Future items unless redirected.
