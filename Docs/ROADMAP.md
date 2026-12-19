---
title: "MilSim Implementation Roadmap"
status: design-note
last_verified: "2026-12-17"
sources:
  - "INDEX.md"
  - "CONTRACTS.md"
  - "adr/0001-world-coordinate-frame.md"
---

# MilSim Implementation Roadmap

Build the simulator **headless-first across seven verifiable phases**: lock the specification and core math harness first (Phase 0), validate flight dynamics, weapons, sensors, EW, and AI entirely via `SimCli` and `SimTests` (Phases 1–5), and attach the thin 3D engine shell and educational inspectors only once the simulation core is deterministic and proven (Phase 6).

Phase 0 begins with an independent documentation review, followed by a runnable headless scaffold. Phases 1–6 each produce a runnable vertical slice gated by automated checks.

## Phase Overview

| Phase | Core Deliverable | Engine Required? | Mandatory Exit Gate |
| --- | --- | --- | --- |
| **0A. Documentation review** | Independent review of the current MilSim specification | No | No reproducible P0 or P1 contradiction remains open. |
| **0B. Headless bootstrap** | C# scaffold, core primitives, tick shell and verification harness | No (CLI) | All Phase 0B checks in the implementation checklist pass. |
| **1. World & Flight Model (Synthetic FM Complete)** | YAML→`.simdef` baker, `Atmosphere` + `ITerrainService` ($4/3$-Earth), intact 6-DOF airframe, SAS/FBW, basic gear/WIGE. | No (CLI) | Synthetic FM stack & shared mechanisms verified; real-aircraft calibration (P-51D / F-16A) & control compression deferred to Calibration milestone; Virtual Instructor deferred to Phase 6 client. |
| **2. Ordnance & Lethality** | 6-DOF missiles, 3-DOF bullets/chaff/flares, gain-scheduled TVC + PN/APN, swept CPA fuzing, frag-cone kills, DLZ baker. | No (CLI) | Mach 5 head-on CPA error `< 1e-3 m`; TVC sweep oscillation-free; baked DLZ tables generated headlessly. |
| **3. RF & EW Pipeline (v1)** | `RfEmission` bus, 5-step culling funnel, 5-stage pipeline (Gen 1–6 radars), RWR/ESM, chaff, noise & DRFM jamming, Kalman TWS. | No (CLI) | Monte Carlo $P_k$ matrices show beaming/chaff/RGPO/burn-through emerging from math; `MeasurementMask` & `CausalEvent` ring pass `0L` alloc. |
| **4. EO/IR & Sensor Fusion** | `ThermalSource` bus, CPU 3D cloud grid, Gen 1–3 IR seekers, deterministic 64×64 CPU `IIirRasterizer`, IRST/MAWS, flares, DIRCM, multi-sensor fusion. | No (CLI) | Spectral & kinematic flare rejection passes; cloud opacity attenuates EO/IR identically to config; passive tracks cue active radar. |
| **5. Tactical AI, IADS & Replays** | Non-cheating AI autopilot & BVR/WVR brain, IADS EW→C2→EMCON SAM network, G-LOC, stores/LOAL, hybrid telemetry + keyframe replay engine. | No (CLI) | AI flies zero-CFIT defensive notches on the flight model the human flies; rewind-and-resume hash matches continuous run; `CloneForScratch` preserves live hash. |
| **6. Thin Client & Edu Labs** | Godot 4.7/4.8 `.NET` shell, camera-relative `f32` snapshot loop, procedural RWR/IR/buffet audio, 3D overlays, lazy sensor scopes, stage-bypass UI, guided labs. | **Yes (Godot)** | Fixed `120 Hz` accumulator stable across 30–240 FPS; HUD/CCIP aligned to `SimCore`; paused stage toggles update live scopes cleanly. |
| **Post-v1 Extensions** | Activate locked hooks: Two-Ray RF Multipath & Terrain Bounce, Cross-Eye jamming, Bistatic/PCL, WWI Acoustics, optional GPU compute IIR. | Core first, then Client | All v1 bit-parity tests hold when post-v1 flags are off; multipath contrast (`SeawaterCalm` vs. `Forest`) passes automated tests. |

---

## Core Headless Phases (Phases 0–5)

### Phase 0A — Documentation review

Assign one reviewer to [Ticket 0A](Tasks/PHASE_0A_DOC_REVIEW.md). Review the live MilSim Markdown and record any reproducible P0 or P1 finding with its affected passages. Close the ticket once the independent review finds no open P0 or P1 contradiction.

### Phase 0B — Headless bootstrap

After 0A closes, assign [Ticket 0B](Tasks/PHASE_0B_BOOTSTRAP.md) to one implementation agent. Keep the scope to the scaffold, core primitives, tick shell and synthetic verification fixtures. Complete the [Phase 0B acceptance checks](../AGENTS.md#phase-0b-acceptance-checks) before opening Phase 1 feature work.

### Phase 1: World Foundation, Asset Baking & Flight Model (Synthetic FM Complete)

Deliver a deterministic, zero-allocation aircraft physics engine with strict single-atmosphere parity on synthetic fixtures; historical aircraft calibration (`p51d`, `f16a`) and control compression (`g(v_IAS)`) are deferred to a dedicated Calibration milestone, and the Virtual Instructor (Mouse-Aim / spin suppression) is deferred to the Phase 6 playable client layer.

Start Phase 1 only after both Phase 0 tickets have passed. First approve the atmosphere and terrain service contracts and the versioned `.simdef` format, including compatibility checks and hash rules. Then parallelize the service and baker implementations. Airframe work may proceed against test doubles that implement those approved interfaces.

* **Deliverables:**
* **Asset pipeline (`SimCli`):** Role-discriminated YAML schema validator + authoring-unit-to-SI converter baking versioned binary `*.simdef` packs and `ConfigSetHash` (keeping `SimCore` zero-NuGet).
* **World services:** `IAtmosphereService` (ISA lapse rate, density, speed of sound, winds aloft, gust model) and `ITerrainService` (`TerrainRayHit` + `SampleSurface` with analytical flat/sloped mocks and $4/3$-Earth horizon drop).
* **Intact 6-DOF airframe:** One [aerodynamic representation](CONTRACTS.md#aerodynamic-representations) per aircraft, station-based or table-based. The station-based one has left/right mirrored wing stations, H-stab, V-stab, fuselage; air-mass-relative station velocity $\vec{v}_i = (\vec{v}_{\text{CG}} - \vec{v}_{\text{wind}}) + \vec{\omega} \times \vec{r}_i$; piecewise polars, Mach curves `1`–`6`, tail `FlowInertia`, fuel-burn CG/inertia scaling, and jet/propulsion lag.
* **Control laws & ground ops:** Direct mechanical, SAS rate-damped, FBW G/AoA-command; substepped landing gear struts and simple WIGE ground-effect factor. *(Control compression and Virtual Instructor deferred to Calibration and Phase 6 client milestones respectively.)*
* **Calibration assets (Deferred):** Two calibrated reference airframes (P-51D prop fighter + F-16A supersonic jet) with `meta:` provenance blocks remain frozen/draft in the dedicated Calibration milestone.


* **Exit Gates:** Steady crosswind produces exact geometric crab angle; pitch/roll step-response tests show zero limit-cycle wobble across Mach 0.25–2.0 on the scheduled synthetic jet fixture (and re-run per production airframe when calibrated airframes are added); `0L` allocation and bit-exact determinism hold. Real-aircraft EM ($P_s$) and turn-rate closure gates apply to the Calibration milestone.

**Shared mechanism verification.** [Phase 1S](Handoffs/PHASE_1S_SHARED_CHECKS.md) checks synthetic and isolated experimental series separately. Aircraft acceptance remains deferred. Keep the P-51D frozen and the F-16A in draft with further research suspended.

### Phase 2: Ordnance, Ballistics & Terminal Lethality

Add weapons physics and automated endgame verification before introducing radar or IR seekers.

* **Deliverables:**
* **6-DOF axisymmetric ordnance solver:** `CxK` Mach-drag scaling, `distFromCmToStab` stability, `WdK` damping, multi-stage/dual-pulse motors, mass burn, and pressure-scaled thrust.
* **Guidance & autopilot:** Gain-scheduled inner rate-damping loop + TVC authority + outer PN/APN guidance ticking on the [canonical guidance clocks](CONTRACTS.md#simulation-clocks).
* **3-DOF ballistic solver:** Gun projectiles (Gaussian launch dispersion, `ballisticCaliber`, temperature-sensitive density drop) plus chaff clouds and flares (time-varying drag deceleration, bloom/burnout curves).
* **Terminal lethality:** Analytical swept CPA fuzing, arming delay, annular blast-frag belt density model, and discrete non-deforming subsystem kill flags (`airframe_destroyed`, `engine_failed`, `radar_offline`, `ew_offline`, `pilot_incapacitated`).
* **Offline DLZ baker (`SimCli`):** Sweeps missile configs across altitude/Mach/aspect grids into compact lookup tables for HUD shoot cues.

**Implementation status.** [Ordnance schema](ORDNANCE_SCHEMA.md) and Phases 2F–2J implement the complete Phase 2 weapons stack: 6-DOF unguided/guided ordnance (role `4`, payload schemas `1`–`2`, snapshot schemas `8`–`9`), 3-DOF ballistic/decoy solver (role `5`, payload schema `1`, snapshot schema `10`), decoupled terminal lethality (`TerminalLethality`: linear-segment swept CPA, arming delay, annular blast-frag belt density, discrete `SubsystemKills`, and `Stream`-based `SKYDWELL_REPLAY_V1` failure dumps), and offline DLZ baking (`SimCli bake-dlz` -> role `6`, `DlzTable` zero-allocation 5D lookup).

* **Exit Gates:** Swept CPA hits Mach 5 head-on target within `1e-3 m` at both `120 Hz` and `25 Hz`; TVC high-off-boresight launch sweep shows zero uncontrolled wiggle; cold vs. hot air bullet drop matches ballistic reference; `Stream`-based failure `.replay` emission is satisfied via `TerminalLethality.RunShot` / `EvaluateShotAndDumpOnFailure` (automatic world-level triggering in `SimWorld.ResolveFuzesAndLethality` is gated on multi-body SoA `SimWorld`).

### Phase 3: Composable RF & EW Pipeline (v1 Core)

Implement the signal bus and five-stage RF stack covering WWII dishes through modern AESA suites.

* **Deliverables:**
* **Bus & culling funnel:** `RfEmission` flat array, 5-step cheapest-first culling funnel (`Band` $\rightarrow$ `Range/MDS` $\rightarrow$ `Aperture` $\rightarrow$ `Terrain LOS` $\rightarrow$ `DSP`), decoupled `RfMath.QueryRcsM2` / `ComputePathLossLin` (`tx == rx` in v1), and `RfArrivalCluster` (`Count == 1` in v1).
* **Stages 1–5:**
1. `ApertureScheduler` (Mechanical dish, PESA, AESA shared dwell/T-R module budget).
2. `WaveformEmitter` (Non-coherent pulse, CW, L/M/HPRF Pulse-Doppler, LPI agile, Noise jammer, DRFM repeater).
3. `FrontEndReceiver` (`3a` accumulation, `3b` MTI/Range-Doppler folding, `3c` Envelope / Conical-Scan AM / Monopulse $\Sigma\Delta$ / CFAR).
4. `CounterCountermeasureGate` (SLB, Leading-Edge, Range-Doppler Consistency, Phase Anomaly stub).
5. `TrackerAndFusion` (fixed-slot `TrackSlot`; per-radar `RadarTrackerKind` tiers `ImmKalman` (default 2-model CV/CA IMM with Joseph-form updates), `AlphaBeta` (fixed-gain alpha-beta) and `RawBlip` (analog-scope plots with no kinematic filtering or extrapolation); deterministic GNN association, M-of-N initiation, pooled track capacity and `QueryOrdnanceTrackEstimate`. `Kalman_TWS` and `ThreatLibraryMatcher` are not separate v1 implementations, and `RfArrivalCluster`/`DetectionMeasurement`/`PulseDescriptorWord` are declared-but-unwired placeholders).


* **Reference configs:** 1940 Freya / 1943 Würzburg-Riese (`conical_scan_am`), Cold War MPRF fighter + SARH missile, Modern AESA fighter + ARH missile + DRFM pod + RWR/ESM.


* **Exit Gates:** `Monopulse_SumDiff` produces `Q_anom == 0.0` for all single-arrival returns; inverse-gain AM jamming defeats conical scan but fails against monopulse; chaff defeats non-Doppler radars and requires beaming against MPRF; RGPO/VGPO walks off legacy trackers and is caught by `LeadingEdge` / `RangeDopplerConsistency`; Monte Carlo $P_k$ suite runs in `< 30 s`, with zero allocations per measured simulation substep.

**Implementation status (updated 2026-12-19).** The v1 bus, five-stage pipeline, RWR/ESM, noise/DRFM jamming, chaff-as-scatterer and bloom decoy, fixed-slot `TrackSlot` tracker, and guided-ordnance track handoff are implemented and covered by kernel and world tests. Tracker tiers (audit #9) are implemented: `RadarTrackerKind` selects, per radar, the legacy `ImmKalman` tier (the unchanged default 9-state CV/CA IMM), fixed-gain `AlphaBeta`, or analog-style `RawBlip` with plotted positions only and no velocity, acceleration or predictive coasting. Tier selection is authored with `tracker.kind` and encoded in optional role-local radar section `20`; it does not change the 90-byte `TrackerConfig` definition payload or, for that feature, the snapshot schema (the current multi-body schema is `18`, raised by radar mode profiles below). Status: implemented and independently approved (review #1062, approved on 0e90d66, findings none; candidate 63d9de5). Naming drift that remains: `Kalman_TWS`, `ThreatLibraryMatcher`, `Monopulse_SumDiff` and `Q_anom` do not exist as named v1 types/tests; `RawBlip` and `AlphaBeta` now exist as `RadarTrackerKind` tiers inside `TrackerAndFusion` rather than as separate classes. The live contracts are `RfEmission`, `RfDetection`, `TrackSlot`, `RadarTrackerKind`, `TrackerAndFusion.QueryOrdnanceTrackEstimate`, `RfAngleTrackerKind.Monopulse`, and phase-anomaly rejection via `CrossEyePhaseAnomalyTolRad`/deception. `RfArrivalCluster`, `DetectionMeasurement` and `PulseDescriptorWord` are declared in `RfContracts.cs` but unused by v1. The literal `Monopulse_SumDiff`/`Q_anom == 0.0` gate wording therefore has no one-to-one implementation and needs reconciliation against the accepted 3D contract.

**Radar mode profiles status.** Authored per-mode radar profiles (`mode_profiles`, optional role-local radar section `21`) are implemented and independently approved: re-review #1082 approved `2efa69fe2116eea8b5221397b642753be7a9769b` (outcome #1083, findings none), a fix child of candidate `56c47721beb8128774d1316f4e10ce052a05d103`; round-1 review #1078 on the candidate returned `changes_requested` with a Medium tracker center-frequency finding and a Low malformed-fixture finding, both resolved in the `2efa69f` fix. Each dwell resolves a profile from its mode and, when set, an explicit `RadarCommand.OverridePrfRegime`/`PrfRegime` override, emitting the profile's waveform and applying its optional receiver/front-end/CCM overrides, with the base radar profile as strict fallback; the emitting-dwell tracker uses the resolved profile's effective receiver center frequency, and only an empty-outcome non-emitting coast step uses the base receiver center frequency, while the base tracker remains `radar.Tracker`. This raises the multi-body hash/snapshot schema to `18`; `configs/` and every reference pack are untouched (the Cold War and Modern radars remain single-waveform), at that approval the config-set hash remained `0x78bf4a1c32afbbb1` (the later AN/APG-66 reference addition moved it to `0x14ca2c1a38d0f7b8`, and the AN/APG-66 RadarFitter calibration moved the current hash to `0x0e611e8b752f5590`), and the `monte-carlo-pk` digest remained `0x6d20f4d89a5dd4c9`. Automatic geometry/aspect-driven PRF switching and HPRF/MPRF/LPRF bar interleaving are not implemented ([known issue 10](Tasks/KNOWN_ISSUES.md)). Status: implemented and independently approved (review #1082, approved on `2efa69f`, findings none; outcome #1083; candidate `56c4772`; round-1 #1078 `changes_requested` resolved by the `2efa69f` fix).

**Reference configs status.** Illustrative packages under `configs/reference/` cover WWII Freya/Würzburg-Riese-style MSA non-coherent LPRF radars with conical-scan angle tracking, a Cold War MPRF fighter radar/platform plus a passive semi-active radar homing (SARH) missile (`cold-war/sarh-missile.yaml`, inline passive `seeker:` block), and a modern AESA/LPI fighter with wideband RWR/ESM, DRFM pod and an active-radar-homing missile. Separately, `configs/radars/an-apg-66.yaml` with modular components under `configs/components/radar/apg66/` is a provenance-tagged early F-16A AN/APG-66 air-to-air reference (RWS/SAM/STT/ACM; RWS MPRF default and explicit RWS LPRF pilot override; single-track `kind: alpha_beta` with modeled single co-altitude raster bar, single-hit Firm initiation and `25.0` association gate; only `frequency_agility` enabled; see [the APG-66 handoff](Handoffs/APG66_REFERENCE_RADAR_IMPLEMENTATION.md)). The APG-66 slice is independently approved by re-review #1111 on `9470055e84395659672b882ac384d995055bee08`, findings none, outcome #1113 (candidate `66d18ce`; round-1 #1108 `changes_requested` resolved by `9470055`). Both WWII radars author `tracker.kind: raw_blip` and bake optional radar section `20`: Freya uses `init_m: 1`/`init_n: 1` (first plot is Firm, default 16-slot capacity) and omits `imm:`; Würzburg-Riese keeps `init_m: 2`/`init_n: 9`, adds `max_tracks: 1` (section `18`) and keeps an inert `imm:` block. Cold War and Modern radars omit `kind`, stay on the default `imm_kalman` tier, emit no section `20` and keep their packs byte-identical. All values in `configs/reference/` are synthetic/illustrative, not calibrated history. The SARH seeker is an independent passive receiver modelled through a two-leg bistatic link budget (actual illuminator boresight/antenna, terrain, horizon, atmosphere, chaff path extinction, Doppler gate, rear-reference option); it does not read the launcher's `TrackSlot`, while `BindOrdnanceToLauncherTrack` remains the legacy launcher-track guidance path and `SetOrdnanceActiveSeeker` remains active-radar homing. Verified by `verify-configs configs/` (`config-set-hash=0x0e611e8b752f5590` after the AN/APG-66 RadarFitter calibration; the superseded round-1 calibration was `0x28b84904b0e65c85`, before calibration it was `0x14ca2c1a38d0f7b8`, before the APG-66 reference addition `0x78bf4a1c32afbbb1`, and before the tracker-tier change `0x4d45631092f45cc8`) and `ReferenceConfigTests`/`Apg66ConfigTests`. The AN/APG-66 `[MODEL]` waveform RF losses were calibrated with RadarFitter against sourced RL anchors (`calibration/f16a/apg66.fit.yaml`, seed `20261219`, loss `1.5591275 -> 1.0735897` after review-1142 recentered the look-down anchor on the published 37-55 km band midpoint 46 km; fitted `waveform-mprf.yaml` `system_loss_lin: 4.0` and `waveform-lprf.yaml` `system_loss_lin: 1.5966462219098325`; report `calibration/f16a/apg66-calibration-report.md`, handoff `Handoffs/APG66_RADAR_CALIBRATION.md`). The fitted MPRF value sits on its declared 4.0 linear (6.02 dB) max bound and RadarFitter emitted `parameter_hit_bound`: the noise-limited kernel's anchors pull outside the physical box, so 4.0 is a censored optimum, not a calibrated estimate beyond the box, and the bound was not widened. The calibrated `radars/an-apg-66.simdef` pack SHA-256 is `79FA11F0FAF0771E1D3FAAB9AC1638C6A01D5FFD9499BD769FFB1F960DDE1B5F`, all 14 other packs remain byte-identical and the `monte-carlo-pk` digest remains `0x6d20f4d89a5dd4c9`. The plain SARH asset sets an illustrative `nominal_closing_speed_mps: 950.0` for pure angle-only guidance without a Doppler speed estimator; the front-dish-only Doppler approximation remains the default when the key is absent or zero. It explicitly opts out of modern aids with `navigation_suite: vertical_gyro`, `handoff_mode: lobl_fov_only`, `guidance_law: angle_only_pn`, and `tvc_max_rad: 0.0` (fin-only airframe; `tvc_rate_radps`/`tvc_arm_m` remain schema-valid but inert). The Cold War MPRF radar uses the strict 3D chi-square gate `gate_gamma: 25.0`.

**AN/APG-66 calibration status.** RadarFitter calibration of the modular early F-16A Block 10 AN/APG-66 `[MODEL]` waveform RF losses is independently approved by re-review #1145 on `1f39820689c87a646097cf4aa81cc5ef1a3e1bee` (run `9c2e7ae24879443f80615eafddd5d76d`, outcome #1147, findings none). The fix child of round-1 candidate `11f7c42c27cefc690f39893bd5dd295636ec73bb` resolved all three findings from review #1142 (outcome #1143, `changes_requested`): the look-down anchor was recentered on the [FI] 37-55 km midpoint 46,000 m +/- 9,000 m, the profile-inheritance comment was corrected to MPRF `[0],[2],[4]` and LPRF `[1],[3],[5],[6]`, and the append-only log entry was included. Final fitted values: MPRF `system_loss_lin: 4.0` linear (6.02 dB), **at its declared max bound [1, 4]** with a `parameter_hit_bound` warning disclosed as a censored optimum of the noise-limited clutter kernel (bound not widened), and LPRF `system_loss_lin: 1.5966462219098325` linear (2.03 dB), interior and essentially confirming the authored 1.6. Loss `1.5591275 -> 1.0735897361` from the round-1 applied point, and `5.7908402 -> 1.0735897361` from the original authored 1.6/1.6 point under the corrected anchors. Final `radars/an-apg-66.simdef` SHA-256 `79FA11F0FAF0771E1D3FAAB9AC1638C6A01D5FFD9499BD769FFB1F960DDE1B5F`; config-set hash `0x0e611e8b752f5590`; all 14 other packs byte-identical; `monte-carlo-pk` digest `0x6d20f4d89a5dd4c9` unchanged. Gates on `1f39820`: format exit 0; Release 0w/0e; standard 821/817/0/4; SIM_INVARIANTS 827/823/0/4; focused `Apg66` 8/8; `verify-configs` exit 0 with the new hash; `monte-carlo-pk` allocation/timing PASS. Details in [the calibration handoff](Handoffs/APG66_RADAR_CALIBRATION.md) and [the append-only log](Tasks/PHASE_3E_LOG.md#anapg-66-radarfitter-calibration-2026-12-19); this feature slice is not an audit item, so the accepted count remains 29/35 = 25 Verified + 4 Closed (v1-complete).

**Exit-gate status (2026-12-17).** Demonstrated: inverse-gain AM cone-scan bias versus monopulse immunity; RGPO/VGPO walk-off versus `LeadingEdge`/`RangeDopplerConsistency`; beaming/MLC, chaff versus non-Doppler and MPRF, and burn-through emerging from the math in `monte-carlo-pk` (19 rows, 3,800 default trials, ~1 s, zero measured allocation; see `PK_SUITE.md`); unified 3F-1 chaff obscuration, in-cell partitioning and `DispenseChaff`/`ChaffDeployed`; passive SARH seeker schema/kernel, a closed-loop intercept, and independent Leg-1-only and Leg-2-only unified-chaff lock loss and misses (the Leg-2 case also confirms the launcher keeps a firm monostatic target track) in synthetic fixtures (3F-2/3F-3). Open: full `SimWorld.AdvanceSteps` Pk integration and warhead lethality; RWR elevation coverage stays full-sphere (schema limitation); literal `Q_anom` naming. Do not mark the Phase 3 exit gate fully closed until these are resolved or explicitly scoped out.

### Phase 4: EO/IR Seekers, CPU IIR & Multi-Sensor Fusion

Bring the EO/IR medium online with zero GPU dependencies and unify cross-domain tracking.

* **Deliverables:**
* **EO/IR bus & environment:** `ThermalSource` descriptors (nozzle, plume, aerodynamic skin heating, MTV/spectral/kinematic flares, DIRCM lasers) + shared CPU 3D cloud-density/humidity grid for band-dependent optical attenuation.
* **Seekers & passive sensors:** Gen 1–2 reticle AM/FM seekers, Gen 3 two-color rosette seeker, Gen 4 `IIirRasterizer` (deterministic 64×64 CPU integer/fixed-point primitive rasterizer + centroid/spatial correlation), bearing-only IRST, UV/IR MAWS, and LWR.
* **Cross-domain fusion & datalinks:** Covariance-weighted fusion merging radar 3D tracks, IRST/RWR bearing-only measurements (`MeasurementMask`), and latency-modeled datalink packets into unified tracks capable of cuing active radar beams.


* **Exit Gates:** Gen 1 reticle loses lock to a single MTV flare or sun; Gen 3 rejects MTV flares via spectral ratio while remaining vulnerable to matched spectral flares; Gen 4 IIR tracks through distant flares and degrades when flares physically overlap the airframe silhouette; clouds degrade EO/IR proportionally to grid density; UV MAWS goes blind at motor burnout.

### Phase 5: Tactical AI, IADS C2, Pilot Systems & Replay Core

Turn the tested solvers into an autonomous combat environment with full diagnostic recording.

* **Deliverables:**
* **Non-cheating AI:** Flight autopilot (heading/alt/speed/energy hold, terrain avoidance) over the same flight model and control laws as the human pilot + utility/behavior-tree tactical brain (cranking, notching, chaff/flare programs, weapon employment using DLZ tables, reading only `TrackerAndFusion`).
* **IADS C2:** Long-range VHF/UHF Early Warning radars feeding delayed tracks to a sector C2 node that cues silent EMCON Fire-Control radars and executes SEAD shutdowns.
* **Pilot & weapon flow:** G-LOC/redout cardiovascular integrator, seeker cool-down/uncaging, LOAL vs. LOBL handoffs, and shooter-gimbal datalink drop rules.
* **Hybrid replay & scratch engine:** Continuous delta-encoded telemetry + `CausalEvent` stream, periodic full `SimWorld` keyframe snapshots (`SimSnapshotHeader` with `ConfigSetHash` and `RngStateHash`), and `SimWorld.CloneForScratch` + `ScratchOptions` for isolated single-tick stage-bypass evaluation.


* **Exit Gates:** 8v8 BVR + IADS scenario runs 5 simulated minutes headlessly with zero AI CFIT crashes and zero `SIM_INVARIANTS` violations; restoring a mid-fight keyframe and resuming produces bit-identical final SHA-256 hash; running `CloneForScratch` with every `ScratchOptions` toggle leaves the live `SimWorld` state hash unchanged.

---

## Thin Client, Educational Layer & Post-v1

### Phase 6: Godot 4.7/4.8 Client, Procedural Audio & Educational Labs

Attach the thin visual, audio, and UI layer without leaking engine logic back into `SimCore`.

* **Deliverables:**
* **Core bridge:** Visual-frame fixed-timestep accumulator calling `AdvanceSteps` once per frame + `BuildInterpolatedRenderSnapshot` (camera-relative `f32` transforms and coordinate-frame adapter) + terrain/cloud mesh generation directly from `SimCore`'s binary grids.
* **Cockpit, HUD & procedural audio:** Basic 3D jets/terrain/contrails/plumes, HUD pitch ladder + baked DLZ bars + CCIP/CCRP pipper, and `AudioStreamGenerator` synthesizing live RWR PRF buzz, SNR-driven IR growl, and AoA stall buffet.
* **Playfield & Replay UI:** Scrubber timeline stamped with `CausalEvent` markers, "Rewind & Take Control" drill button, toggleable 3D Truth vs. Perceived Kalman covariance ellipsoids, mainlobe/sidelobe cones, burn-through spheres, and energy ribbons.
* **Lazy On-Demand Sensor Inspectors:** Rendered via `DrawableTexture2D` only for the selected sensor—A-Scope + CFAR line, 128×64 Range-Doppler heatmap, zoomed anti-DRFM tracking gate, Gen 1–3 reticle/spectral plots, 64×64 CPU IIR thermal buffer, RWR frequency-time waterfall, and clickable Stage `3a`/`3b`/`3c`/`4` bypass toggles backed by `CloneForScratch`.
* **Guided Sandbox Labs (4–6 starter scenarios):** e.g., *Conical Scan vs. Monopulse against Inverse-Gain*, *Beaming & Chaff on an MPRF Range-Doppler Map*, *Two-Color vs. IIR Flare Rejection*, and *IADS EMCON Ambush*.


* **Exit Gates:** `120 Hz` simulation remains smooth on 60 Hz and 144 Hz displays; HUD CCIP/DLZ matches headless `SimCore` predictions; visual terrain/cloud boundaries align with `ITerrainService`/EO attenuation; each scratch inspector pass preserves the live-world hash. Allocate or grow inspector-owned storage outside the live tick and reuse it across passes.

### Post-v1 Roadmap (Activating Locked v1 Hooks)

Once v1 ships cleanly, unlock deferred physics incrementally behind feature flags without refactoring existing contracts:

1. **Two-Ray RF Multipath & Terrain Bounce ECM:** Implement the specular mirror point, `SampleSurface` roughness $\rho_s$, complex propagation factor $F$, and 2-arrival `RfArrivalCluster` inside Stage `3a`, plus `PhaseAnomalyCheck` on $Q_{\text{anom}}$ in Stage `4`.
2. **Cross-Eye Monopulse Deception:** Feed wingtip-baseline dual repeater arrivals into the exact same `RfArrivalCluster` $\rightarrow$ `Monopulse_SumDiff` path.
3. **Bistatic / Passive Coherent Location (PCL):** Populate static broadcast illuminators and implement Crispin–Siegel bisector + forward-scatter RCS inside `RfMath.QueryRcsM2` and $1/(R_T^2 R_R^2)$ inside `ComputePathLossLin`.
4. **WWI Acoustic Medium & High-Res GPU IIR:** Wire `AcousticWave` propagation for pre-radar scenarios, and optionally add a standalone Vulkan/WebGPU compute backend behind `IIirRasterizer` if 256×256+ FLIR pods are added.

---

## Agent Execution Cadence

To keep multi-agent implementation reliable across Phases 0–6, enforce three operational rules on every ticket:

* **One vertical slice per agent session:** Never assign an entire phase in one prompt. Break each phase into 3–6 self-contained PRs (e.g., *"Phase 1.2: Implement `IAtmosphereService` + ISA profile + wind gusts + unit tests"*), each merging green against `AGENTS.md`.
* **Build tests before assets:** Write the invariant/physics test and schema check *first*, then add the `.yaml` config—never let an agent hand-tune a `.yaml` or alter a golden baseline in `SimTests/Baselines/` to silence a failing control-loop test.
* **Lock baselines at every phase boundary:** At the end of each phase, freeze golden EM curves, DLZ packs, and replay SHA-256 hashes in git before starting the next phase, so regressions introduced three phases later are caught immediately on the offending commit.
