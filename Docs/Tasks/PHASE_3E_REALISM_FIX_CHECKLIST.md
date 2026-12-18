# Phase 3E Realism Fix — Execution Checklist

Status: **Batches B1–B49 verified; 19/35 main items fully verified** (`#41`, `#37`, `#30`, `#35`, `#22`, `#21`, `#27`, `#33`, `#40`, `#31`, `#25`, `#36`, `#38`, `#26`, `#12`, `#24`, `#10`, `#15`, `#34`). Partials: `#7`, `#8`, `#13`, `#14`, `#29`, `#32`, `#39`. **Active batch: B50 candidate awaiting independent review** (`#29` datalink bias drift); see Next action.
Execution baseline: `2c1eacf` (audit + roadmap; code identical to `d203060`). Last updated: 2026-12-18.
Pk outcome digest baseline: `0xae489b757e6733c4` (since B15); config-set hash: `0xf2e7be50c99d562e` (unchanged since B15). Latest gates: standard **518/514/0/4**, invariants **520/516/0/4**.

Requirements: [REALISM_AND_ASSUMPTIONS_AUDIT.md](../Reports/REALISM_AND_ASSUMPTIONS_AUDIT.md) (1–46) · [PHASE_3E_REALISM_FIX_ROADMAP.md](PHASE_3E_REALISM_FIX_ROADMAP.md). Audit IDs are requirements; where roadmap errata conflict, audit + this checklist govern.

**Append-only history:** [PHASE_3E_LOG.md](PHASE_3E_LOG.md) — batch history, full archived evidence, Slice log, Verification ledger, Performance log, D2 baseline approvals, deferred scope buckets. **Recovery rule:** read the table and Next action first; open the log only for a batch you are touching. Do not rely on memory.

## Rules

- **Scope (D1/D3):** current work is the 35 main audit items only. R4 extras and Future ROADMAP steps are deferred user-directed buckets (see [log scope appendices](PHASE_3E_LOG.md)); do not work them unless redirected.
- **Status values:** `Open`, `Ready`, `In progress`, `Implemented` (awaiting review), `Partial` (some sub-slices verified; remainder open), `Verified` (independent review approved), `Deferred`, `Blocked`. An audit row is `Verified` only when every part is verified; multi-slice rows stay `Partial`.
- **No self-approval:** only an independent reviewer may move work to `Verified`; record reviewer, reviewed full SHA, verdict, finding IDs and report path in the append-only Slice log and Moldarium.
- **One writer per file; small chunks:** one coherent model/fix per slice; disjoint write ownership or worktrees; contract-first for shared files (`RfContracts.cs`, `RfDefinitions.cs`, `SimWorld*.cs`, `SimDef.cs`, `ConfigBaker.cs`, `Docs/CONTRACTS.md`). Do not start a slice before its done test/contract is written down.
- **No debt laundering:** never close by loosening tolerance, deleting a gate, hardcoding a per-vehicle exception or claiming unverified behavior. New draws/state/schema need hashing, snapshot, warmup and docs.
- **Changed expectations (D2):** reasonable test/fixture changes following corrected behavior are authorized at Lead discretion; log old → new and justification in the append-only D2 section before committing. Never tune production/tests merely to preserve old results; independent review may challenge any change.
- **Review closure (D9):** up to 6 rechecks per slice; if a reviewer keeps raising only Low nitpicks or demands a large restructure, Lead may proceed without further checks but MUST record the action, outstanding findings and exact reviewed/unreviewed delta in Slice log + final report.
- **Performance (D9):** after each item run the opt-in radar/world benchmark; append Pk timing/allocation gate, n=130 radar on/off mean/p50/p99/max/allocation/gen0 and Pk digest/config hash to the Verification ledger and Performance log. Pk zero-allocation gate is authoritative; benchmark allocation counters vary between runs.
- **Slice bookkeeping:** every code slice updates its live audit row, the Verified archive line when approved, and Next action in the same commit (or report-only commit). Append its Slice log row, Verification ledger row, Performance row and any D2 approval to PHASE_3E_LOG.md; never delete/rewrite prior log evidence.
- **Recovery after compaction:** read the 35-item table, Next action and Decisions/rules here first; open PHASE_3E_LOG.md only for the batch you are touching. Then `git status --short --branch` and `git log -5 --oneline`.

## Current state

- **Progress:** 19/35 fully verified; batches B1–B49 verified (B43–B49 are partial slices of `#29`; earlier partials `#7`, `#8`, `#13`, `#14`, `#32`, `#39`).
- **Partials:** `#7` (B17 contact/kinetic core + B32 DLZ zero-warhead + B36 kinetic DLZ test verified; distance/G arming, canted fuze/delay, vulnerability profile, blast open); `#8` (B34 ARH basket + B35 hardening verified; dedicated lightweight tracker, authored/automatic INS cue/error, multi-target ambiguity open); `#13` (B37 runtime own-ship sensor error hook schema16 + B38–B42 causal differential verification verified; authored/time-varying INS drift, clock error, per-mount budgets, nav-suite/handoff cues open); `#14` (B31 per-radar + B33 RWR/EW/SARH per-asset front-end/CCM verified; era profiles, Pk synthetic calibration open); `#29` (B43 battery/lethal + B44 datalink cue latency + B45 seeker acquisition range + B46 seeker lock dwell + B47 white datalink noise + B48 white seeker noise + B49 constant datalink cue position bias verified; B50 linear datalink bias drift (`datalink_track_bias_rate_mps`) candidate awaiting review; true-target DLZ flyout, acquisition probability/track-quality/angle bias, higher-order/stochastic/colored drift/correlation/loss/dropout/velocity error models, INS propagation, battery-dependent guidance open); `#32` (R1-D1 verified; folding/aliasing R4 deferred); `#39` (R1-C3 V_frag verified; blast/aspect vulnerability open).
- **Active batch:** B50 candidate awaiting independent review — optional DLZ `datalink_track_bias_rate_mps` linear world-frame cue-bias drift on non-seeker ticks, a further partial slice for `#29`; full candidate details/evidence appended to [PHASE_3E_LOG.md](PHASE_3E_LOG.md). B49 verified/closed (review #877 on `bf5fa32`, findings none; report `ddf8a04`; outcome878/res879).

## Decisions

User answers were recorded on 2026-12-17. Further technical decisions are recorded as they are made in the slice's design note; do not silently assume them.

| ID | Question / proposed default | Status | Answer / owner |
| --- | --- | --- | --- |
| **D1** | **Scope and cadence.** User: split the checklist into main items, R4 extras, and items that belong to future steps of the main ROADMAP. Work main items only for now; do not batch-fix everything; fix a coherent small batch and run an independent review. The three buckets below implement this. | **Answered** | User, 2026-12-17 |
| **D2** | **Changed expectations (revised 2026-12-18).** User initially required explicit approval for every expectation change; on 2026-12-18 the user delegated standing authority: if a test change seems reasonable and is not like "fitting to pass", Lead may change it using its own judgement. Still required: no silent edits; record old → new and physical/technical justification in the Changed-expectations log before committing; never loosen tolerances or tune production/test merely to preserve an old result; flag genuine product/scope tradeoffs for the user, and independent review may reject any change. Historical specific approvals (R1-E1 W-band fixture; R1-D2 VHF expectation + SARH release timing; R2-X #21 fuze test) remain recorded. | **Answered — delegated** | User, 2026-12-17 / 2026-12-18 |
| **D3** | **Post-v1 scope.** User: the post-v1 items (R2-E bistatic chaff cell / channel coding and R3-D/E polarization mismatch) land in the post-v1/future section of the checklist to be delegated later; they are not part of current main work. No ADR/scope pull-in is needed now. Note 2026-12-18: R2-E bistatic chaff cell + tuned-channel illuminator matching/flood bypass were subsequently implemented in B29/B30 to complete audit #34/#14; R3-D/E polarization remains deferred per D3. | **Answered — deferred (R3-D/E polarization); R2-E items since implemented B29/B30** | User, 2026-12-17; lead note 2026-12-18 |
| **D4** | **R1-A ceiling.** Applied lead decision: full USSA-76 lapse-rate layers through 84.852 km geopotential (satisfies "at least 80 km" and uses the standard model's full conventional top), pressure integrated per layer, clamp at documented model top, wind knots allowed through 84.852 km geopotential and last knot held above. | Applied in R1-A1 | Lead; recorded in R1-A1 report and `Docs/CONTRACTS.md` |
| **D5** | **R1-D #31 field of regard.** Proposed: do not reuse `AzimuthHalfWidthRad` / `ElevationHalfWidthRad` (search scan volume; `ElevationHalfWidthRad == 0` on the reference cold-war/WWII MSA radars; Az is command-overridable). Either add dedicated gimbal/FOR config fields in a small X contract-first slice, or defer #31 to R3-D/E. | Proposed lead decision | Lead, after D1/D2 |
| **D6** | **R1-C #40 unguided lift.** Resolved in B11: added an authored optional `aero.cn_alpha_per_rad` field (ordnance section 8) for unguided ordnance; absent = 0 preserves legacy drag-only behavior. No hardcoded constant was introduced; guided ordnance keeps `guidance.cn_alpha_per_rad` and rejects the unguided field. | **Answered — implemented B11** | Lead, 2026-12-18 |
| **D7** | **R2-X midcourse datalink.** Proposed: write a short ADR/design note first choosing explicit `RfEmission` messages vs a dedicated datalink bus, capacity, cadence, link budget, receive cone, RWR visibility and snapshot/SoA representation. Do not start coding from "or dedicated bus packets". | Proposed lead decision | Lead, at R2-X design gate |
| **D8** | **R3 architecture.** Proposed: each R3 vertical slice carries its own additive schema/SoA/serializer/doc/test work and, where the change is architectural (tracker tiers, ARH seeker, datalink, gear topology, control laws, polarization), a short ADR. R3-C/B/D-E are split into vertical slices rather than three parallel epics. | Proposed lead decision | Lead, at R3 design gate |
| **D9** | **Review closure / performance records.** User, 2026-12-18: up to 6 rechecks are allowed per slice; if a reviewer keeps cherry-picking Low findings or pushing a huge restructure, Lead may proceed without further checks, but MUST note the action and unresolved findings/delta in this file and the final report. Also, after each item is done, record performance (world/radar benchmark + timing/allocation) in the Performance log. | **Answered — delegated** | User, 2026-12-18 |

## Verification gate for every slice

Run on the slice commit; record exact results in the append-only Verification ledger. If a command cannot run, stop and report why; never mark verified.
1. `dotnet format --verify-no-changes --no-restore`.
2. `dotnet build -c Release -m:1 -nodeReuse:false` — 0 warnings, 0 errors.
3. Standard: `dotnet SimTests/bin/Release/net8.0/Skydwell.XunitRunner.dll SimTests/bin/Release/net8.0/SimTests.dll` — record discovered/passed/failed/skipped; current count 518/514/0/4 (4 pre-existing SharedTable skips).
4. Invariants: `dotnet build -c Release -p:SimInvariants=true -m:1 -nodeReuse:false` then same runner (current 520/516/0/4); rebuild normal Release before standard runs.
5. `dotnet run --project SimCli -c Release --no-build -- verify-configs configs/` — hash/airframes unchanged unless declared.
6. `dotnet run --project SimCli -c Release --no-build -- monte-carlo-pk` — digest, allocation gate and timing PASS.
7. When analyzers/runtime gates/hot paths are touched: `pwsh -File SimTests/AnalyzerFixtures/Verify.ps1`; allocation/scratch/replay tests must report 0 B/0 Gen-0 and preserved live-world digest.
8. When YAML/public schemas/contracts/architecture change: run affected EM/DLZ sweeps and update `Docs/CONTRACTS.md`, `Docs/ORDNANCE_SCHEMA.md`, `Docs/SENSOR_SCHEMA.md`, `Docs/AIRFRAME_SCHEMAS.md`, `Docs/design/*` as applicable.
9. Run opt-in benchmark (`$env:SKYDWELL_BENCH='1'; dotnet .agent-sync/runtime/bench-harness/bin/Release/net8.0/BenchHarness.dll`) and append perf row.
10. Independent review before `Verified`: commit candidate, open/record review in Moldarium, fix findings in new commits, commit report under `Docs/Handoffs/`, record outcome/resolve with full reviewed SHA, report path/commit and explicit findings (or none). Report-only commits cite the reviewed SHA; only the reviewer approves.

### Main audit checklist (35 findings)

Status is per audit finding. A finding stays `Open`/`Partial` until every part is verified. Verified rows link to the one-line archive below; full evidence is in the append-only log.

| # | Sev | Finding | Roadmap task(s) | Sector | Status | Evidence / notes |
| --- | --- | --- | --- | --- | --- | --- |
| 1 | High | Missile assumes INS/GNSS and exact range/closing/t_go; passive seekers get 3D truth estimate | R3-C | C | Open | Requires explicit NavigationSuite/GuidanceLaw/handoff design |
| 2 | High | Every guided missile has vertical gyro / unconditional gravity compensation | R3-C | C | Open | Tie to navigation capability |
| 3 | High | 360° omniscient pre-handoff HOBS turn-in before seeker handoff | R3-C | C | Open | HandoffMode/LoblFovOnly, seeker-aware guidance |
| 4 | High | Wind-AoA probe + exact mass/thrust/moment cancellation in autopilot | R3-C | C | Open | Optional 3-loop autopilot, C+X schema |
| 5 | High | Rigid [20,30]/[50,100] Hz PN/APN-only clocks; no low-rate/analog/other laws | R3-C | C | Open | Additive schema; preserve legacy defaults |
| 7 | High | Mandatory proximity fuze; time-only arming; contact/kinetic impossible | R3-C | C | **Partial — B17 contact/kinetic core + B32 DLZ zero-warhead authoring + B36 kinetic DLZ detonation-cell verification verified** | Verified: B17 (`336fa23`, recheck #647), B32 (`b47ea36`, recheck #749), B36 (`670383a`/`2c242db`, recheck #771). Details in log archive and R3C notes. Open: distance/G-setback arming, forward-canted fuze beam/delay, per-target vulnerability profile/aspect masks, blast overpressure (#7/#39). |
| 8 | Medium | ARH is full 16-track IMM radar; binds first Firm slot instead of INS-cued basket | R3-X | X (+C/E?) | **Partial — B34 optional ARH acquisition basket + B35 eligibility/hardening verified** | Verified: B34 (`818deba`, review #760), B35 (`49cd6bd`, review #764). Details in log archive and R3X notes. Open: dedicated lightweight active-seeker tracker (still onboard radar TrackSlot/IMM), authored/automatic INS cue/error model, multi-target cue ambiguity beyond nearest-angle selection. |
| 9 | High | Every radar, incl. WWII Freya/Würzburg, runs digital 9-state IMM + 16-track GNN | R3-D/E | E (+X) | Open | TrackerKind tiers + raw/2D output contract |
| 10 | High | Universal NCTR (HRR/JEM) regardless of era, coherence or target propulsion | R2-D | D (+X) | **Verified** — see Verified archive below and [log](PHASE_3E_LOG.md) for full evidence. |
| 11 | High | Mandatory 2D Az+El monopulse and circular pencil beam; no fan/cosecant beams | R3-D/E | D/E (+X) | Open | Split beamwidths; additive taper/validity contract |
| 12 | High | Full-sphere RWR, no boresight/elevation blind cones, mainlobe-to-mainlobe intercept | R2-D | D (+X) | **Verified** — see Verified archive below and [log](PHASE_3E_LOG.md) for full evidence. |
| 13 | High | Perfect own-ship INS/attitude/velocity/clock on every sensor platform | R3-D/E | D/E/X | **Partial — B37 runtime hook + B38–B42 causal differential verification verified** | Verified: B37 runtime own-ship position/velocity/attitude error hook schema16 (`b8fb6f7`+fixes, recheck #784); B38 radar detection-refresh differential (`3c809e1`/`f7c57d5`, #794); B39 SARH lock differential (`93f6d94`/`7e903c8`, #801); B40 RWR/EW receive/latch differential (`8c12419`/`85fd58e`, #811); B41 EW emission-input propagation (`c0a673a`, #815); B42 late emitting EW pod RGPO-seduction outcome (`34366c7`/`6194b31`, #828). Details in `Docs/design/R3DE_SENSOR_ERROR_INJECTION.md` and log. Open: authored/time-varying INS bias drift/random walk, clock error, per-mount budgets, sensor latency, navigation-suite/handoff cue error models. |
| 14 | Medium | One global modern FrontEnd/Ccm config for all eras | R3-D/E | D/X | **Partial — B31 per-radar FrontEnd/Ccm + B33 RWR/EW-pod/SARH per-asset front-end configs verified** | Verified: B31 (`cefdac6`/`847a5d4`, #745), B33 (`54bf965`/`d6ff9e1`, #756). Details in log archive and schema docs. Open: era-tuned reference profiles and Pk synthetic calibration (legacy defaults remain). |
| 15 | Medium | EW pod 360° steering, simultaneous Tx/Rx, hardcoded 0.5 s drop timer | R3-D/E | D (+X) | **Verified** — see Verified archive below and [log](PHASE_3E_LOG.md) for full evidence. |
| 21 | High | Omniscient same-faction/owner IFF bypass in proximity fuzes | R2-X | X | **Verified** — see Verified archive below and [log](PHASE_3E_LOG.md) for full evidence. |
| 22 | High | SARH locks onto `EntityHandle`; cannot be seduced by chaff/decoy/wingman | R1-E | E | **Verified** — see Verified archive below and [log](PHASE_3E_LOG.md) for full evidence. |
| 23 | High | SARH closing speed leaks illuminator/missile truth velocity and un-noised LOS; fake 500 m world point | R2-E | E (+C/X) | Open | Cross-sector closing-rate/angle-only guidance design; PF-07 |
| 24 | High | RWR/ESM gets exact EntityHandle and noiseless frequency/bandwidth/PRF/mode; EW tunes instantly | R2-D | D (+X) | **Verified** — see Verified archive below and [log](PHASE_3E_LOG.md) for full evidence. |
| 25 | High | Radar associates DRFM/HOJ by `e.Emitter == t.Target`/strongest jammer identity; breaks escort | R2-D | D (+X?) | **Verified** — see Verified archive below and [log](PHASE_3E_LOG.md) for full evidence. |
| 26 | High | CCM gates read internal jammer `RfDeceptionParams`; batch scalar per-dwell guards | R2-D | D (+X) | **Verified** — see Verified archive below and [log](PHASE_3E_LOG.md) for full evidence. |
| 27 | High | HOJ strobes emit noiseless ground-truth bearing + exact jammer handle | R1-D | D | **Verified** — see Verified archive below and [log](PHASE_3E_LOG.md) for full evidence. |
| 28 | High | Proximity fuze omnisciently waits for exact geometric CPA; no forward-canted trigger/delay | R3-C | C | Open | Physical fuze beam entry + delay; tie to #7/#39 |
| 29 | High | DLZ baking uses target truth every tick and `Detonated`, ignoring seeker/datalink/battery/lethal kill | R3-C | C | **Partial — B43–B48 optional DLZ constraints/noise verified** | Verified: B43 battery/lethal-kill (`5dcd11d`+`ac83e06`, #835); B44 datalink cue latency (`aaecb8b`+`419c819`/`ea2fd51`, #845); B45 seeker acquisition range (`1dd3cf3`/`c00f174`, #852); B46 seeker lock dwell (`0254559`/`68e3e9b`, #859); B47 white datalink position noise (`6f76eb4`/`5d1f857`, #866); B48 white seeker position noise (`a9066cc`/`a0f6692`, #873); B49 constant world-frame datalink cue position bias (`datalink_track_bias_m`) verified `bf5fa32` (#877); B50 linear datalink cue bias drift (`datalink_track_bias_rate_mps`) candidate awaiting independent review. Details in `Docs/design/R3C_DLZ_CONSTRAINTS.md` and log. Open: DLZ lethality/EVA still true target; no acquisition probability/track-quality/angle-error/measurement bias; datalink higher-order/stochastic/colored drift, correlation/loss/dropout/velocity bias or noise/full cue accuracy; no INS error propagation or battery-dependent guidance. |
| 30 | High | SLC cancels mainlobe self-screening jamming; 20 dB inflation | R1-D | D (+X) | **Verified** — see Verified archive below and [log](PHASE_3E_LOG.md) for full evidence. |
| 31 | High | No FOR/gimbal limits on MSA STT/SAM and explicit ESA dwells; rearward steering | R1-D | D (+X) | **Verified** — see Verified archive below and [log](PHASE_3E_LOG.md) for full evidence. |
| 32 | High | LPRF blind speeds applied to non-coherent WWII radars; CW gain wrong; folding missing | R1-D + R4 | D | **Partial — R1-D1 verified; folding/aliasing R4 extras deferred** | Verified: R1-D1 (`60eec2c`, recheck #561 on `0d72ca3`) coherent-only blind-speed notch and shared CW gain. Folding/aliasing R4 extras deliberately deferred per D1/D3; details in log. |
| 33 | High | Noise jammers ignore jammer beam, real spectral overlap and chaff extinction | R1-D | D (+X) | **Verified** — see Verified archive below and [log](PHASE_3E_LOG.md) for full evidence. |
| 34 | High | SARH fixed nose +X gain; ignores DRFM; skips jammer LOS/chaff; rear-ref ignores jamming/noise | R1-E + R2-E | E (+D/X) | **Verified** — R1-E3 + B27–B30 (recheck #738 on `dc55eff`); optional HOJ/SLC fallback remains optional and not required by #34. See archive/log. |
| 35 | High | Chaff in-cell ignores dipole resonance; chord overcounts interior; gets full coherent gain | R1-D | D (+X) | **Verified** — see Verified archive below and [log](PHASE_3E_LOG.md) for full evidence. |
| 36 | High | Look-down clutter triggers on `losUnit.Z < -1e-4` without ground intersection | R1-D | D (+X) | **Verified** — see Verified archive below and [log](PHASE_3E_LOG.md) for full evidence. |
| 37 | Medium | Tracker Doppler ignores `sensorCenterFreqHz`; 5–24% radial-velocity bias | R1-E | E | **Verified** — see Verified archive below and [log](PHASE_3E_LOG.md) for full evidence. |
| 38 | Medium | FrequencyAgility/PriJitter dead; polarization unused; ESA sub-array beamwidth | R3-D/E | D/X | **Verified** — see Verified archive below and [log](PHASE_3E_LOG.md) for full evidence. |
| 39 | High | Warhead omits V_frag/blast; aspect-independent target sphere/subset assumptions | R1-C + R3-C | C | **Partial — R1-C3 V_frag verified; R3-C blast/vulnerability open** | Verified: R1-C3 fragment ejection velocity/belt tilt/energy/CPA closure (`cc69efa`, review #620). Details in `Docs/design/R1C3_FRAGMENT_MODEL.md` and log. Open: blast overpressure, aspect-dependent target vulnerability, per-subsystem capability masks (tie #7/#28). |
| 40 | High | Control allocation dilutes fins when TVC limit is zero; unguided lacks CnAlpha lift | R1-C | C | **Verified** — see Verified archive below and [log](PHASE_3E_LOG.md) for full evidence. |
| 41 | High | Atmosphere density/pressure/temperature freeze above 20 km | R1-A | A (+X docs) | **Verified** — see Verified archive below and [log](PHASE_3E_LOG.md) for full evidence. |

## Verified archive (19/35 — one line each)

- **#41** — Atmosphere density/pressure/temperature above 20 km — R1-A1, B1 (`fe4436e`; recheck #554 on `a0fdc86`).
- **#37** — Tracker Doppler uses measured detection/sensor centre frequency — R1-E1, B2 (`60eec2c`; recheck #561 on `0d72ca3`).
- **#30** — SLC nulls sidelobe jamming only; mainlobe self-screening preserved — R1-D4, B4 (`01a0a41`, review #569).
- **#35** — Chaff chord clipping, dipole resonance, coherent decorrelation and resolved consistency — R1-D2 B3 (`ca056b2`, #565) + R1-D3 B5 (`8141220`, recheck #579).
- **#22** — SARH physical capture/association without handle lock-in — R1-E2, B6 (`ec620a4`, review #583).
- **#21** — Physical proximity-fuze same-faction IFF bypass removed; live owner handle protected — B8 (`2e9f0e9`, recheck #594).
- **#27** — Noisy HOJ bearing with unresolved jammer identity — R1-D8, B9 (`5739df4`, review #598).
- **#33** — Directional jammer gain, true spectral overlap and chaff extinction — R1-D6, B10 (`67e3b11`, recheck #605).
- **#40** — Fin/TVC authority gating + unguided CnAlpha lift/weathercock — R1-C1 B1 + R1-C2 B11 (`3e99bab`, review #609; R1-C1 recheck #554).
- **#31** — Aperture steering field-of-regard limits for MSA/ESA; no rearward slew — R1-D5, B12 (`96336f8`, recheck #616).
- **#25** — Identity-free DRFM/HOJ angular collocation in the radar front end — B14 (`c2147a2`, review #624).
- **#36** — Ground-intersection/range-cell clutter geometry with flat-ground cone and MLC notch — R1-D7, B15 (`bf706e2`, recheck #633).
- **#38** — Frequency agility, PRI jitter and partitioned-ESA beamwidth — R3-D/E-1, B16 (`e5ec63f`, recheck #640); polarization deferred D3.
- **#26** — Measured deception observables and per-detection CCM guards — B18+B19 (`70fba42`, recheck #661).
- **#12** — RWR emitter/receiver patterns, boresight/attitude, elevation blind cones and azimuth-only capability — B20–B23 (`44065b8`, recheck #689).
- **#24** — RWR/EW-pod physical intercept observables, bounded IFM/PDW quality and identity-free EW latching — B20–B24 (`43171ab`, recheck #696).
- **#10** — Gated NCTR on explicit ECCM capability, coherent pulse-Doppler and target propulsion/class — B25 (`66c55a4`, recheck #703).
- **#15** — EW pod limits: receive FOR, look-through, configurable hold timeout and separate Tx antenna — B26 (`d1be5cf`, recheck #710).
- **#34** — SARH steered receive/jammer path constraints, identity-free DRFM/CCM, per-seeker CCM, bistatic chaff cell RCS/Doppler and tuned illuminator matching — R1-E3 + B27–B30 (`dc55eff`, recheck #738); optional HOJ/SLC gate fallback remains an optional extension not required by #34.

## Deferred buckets

- **R4 extras** (audit #46 and non-audit polish) and **Future ROADMAP steps** (`#6`, `#16`–`#20`, `#42`–`#45`, plus sub-items) are deferred by user D1/D3 and are not current work; full tables and deferred log are in the [append-only log scope appendices](PHASE_3E_LOG.md). `#32` folding/aliasing remains deferred with R4.

## Next action

1. **Active batch: B50 candidate** — optional DLZ `datalink_track_bias_rate_mps` linear world-frame cue-bias drift on non-seeker ticks, a further partial slice for `#29`; awaiting independent review. Candidate details/verification appended to [PHASE_3E_LOG.md](PHASE_3E_LOG.md). B49 is verified and closed (review #877 on `bf5fa32`, report `ddf8a04`, outcome878/res879).
2. **After B50 review: next B51** — `#29` remainder (time-varying/correlation/loss/dropout/velocity bias or noise, seeker angle/measurement bias, acquisition probability/track-quality, INS-error propagation into flyout, battery-dependent guidance/energy management) or other main items: `#7` distance/G arming/canted fuze/vulnerability/blast, `#39` blast/aspect, `#1`–`#5` navigation/guidance/autopilot/clock schema, `#9` tracker tiers/raw plot, `#11` asymmetric beams, `#23` SARH observable-only guidance, `#28` canted fuze, or remaining `#8`/`#13`/`#14`. Keep slices small and reviewed; no R4/Future work unless redirected.
3. **For every slice:** update the live table, Verified archive line on approval and this Next action; append to [PHASE_3E_LOG.md](PHASE_3E_LOG.md) Slice log, Verification ledger, Performance log and D2 approvals. Run the full verification gate, open independent review, record outcome/resolve, and only then mark `Verified`.
4. **Baselines to watch:** Pk digest `0xae489b757e6733c4`, config hash `0xf2e7be50c99d562e`, airframes=3; standard 518/514/0/4; invariants 520/516/0/4. Schema remains 18 sections/16 snapshot as applicable (see contracts for current schema).
