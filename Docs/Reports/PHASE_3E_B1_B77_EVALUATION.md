# Phase 3E Realism Fix (Batches B1–B77) — Engineering Evaluation & Phase 4 Readiness

Status: current  
Date: 2026-12-18  
Evaluated Range: `2c1eacf..aee0548` (331 commits, Batches B1–B77)  
Reference Docs: [PHASE_3E_REALISM_FIX_CHECKLIST.md](../Tasks/PHASE_3E_REALISM_FIX_CHECKLIST.md) · [PHASE_3E_REALISM_FIX_ROADMAP.md](../Tasks/PHASE_3E_REALISM_FIX_ROADMAP.md) · [ROADMAP.md](../ROADMAP.md)

## Executive summary

Phase 3E (`2c1eacf..aee0548`) splits cleanly into two sharply different engineering regimes at commit `ec0d8ef` (end of B42):

1. **Batches B1–B42 (`2c1eacf..ec0d8ef`) — High-value first-principles physics and causality fixes.** Across 206 commits and 43 code/test files (`+7,827 / -449` lines in `SimCore/`, `SimCli/`, `SimTests/`), B1–B42 fully verified **19 of 35** main audit findings and landed meaningful partial foundations for 6 more (`#7`, `#8`, `#13`, `#14`, `#32`, `#39`). Code inspection confirms these are genuine physical and causal improvements—not superficial patches—that eliminated `EntityHandle` leaks, fixed RF/EW/chaff/SARH physics bugs, and closed almost every Phase 3 exit-gate gap while maintaining zero measured allocation and `518/514/0/4` green tests.
2. **Batches B43–B77 (`ec0d8ef..aee0548`) — Severe autonomous-loop scope drift on `#29` (DLZ baking).** Across **125 commits** (37.8% of all Phase 3E commits), **47 review handoffs** (37.3% of all Phase 3E reviews), and **+8,293 lines** across just 3 code/test files plus a **1,898-line** design doc (`Docs/design/R3C_DLZ_CONSTRAINTS.md`), B43–B77 closed **zero** audit items. While 6 batches (B43–B46, B66–B67) delivered genuinely requested v1 DLZ constraints, the other **29 batches** (B47–B65, B68–B77) layered 41 synthetic error-injection knobs (up to quartic $t^4$ velocity scale error, sinusoidal bias modulation with phase offsets, and oscillatory multiplicative scale factors) onto a ground-truth flyout. Zero production configs under `configs/` use any of these 48 new YAML keys, `SimCore/DlzTable.cs` was untouched, and `TerminalLethality.RunShot` bloated to a 52-parameter method.

**Primary recommendation:** Stop `#29` work immediately (forbid B78+); freeze and close `#29`, `#32`, `#14`, and `#8` for v1; park `#13` and `#7`/`#39` remainders for post-Phase-4; and execute **2 focused architectural slices (`#1–#3/#5` range-free missile guidance + `#23` SARH pure-observable migration)** that directly unblock **Phase 4 (EO/IR Seekers & Multi-Sensor Fusion)** before closing Phase 3E and starting Phase 4.

---

## Commit and code footprint (B1–B42 vs. B43–B77)

All metrics below are measured directly from `git rev-list` and `git diff --stat` over `2c1eacf..aee0548`, split at `ec0d8ef` (closure of B42).

| Metric | Total (`2c1eacf..aee0548`) | B1–B42 (`2c1eacf..ec0d8ef`) | B43–B77 (`ec0d8ef..aee0548`) | B43–B77 Share |
| --- | ---: | ---: | ---: | ---: |
| Batches completed | 77 | 42 | 35 | 45.5% |
| Audit items fully verified | 19 | 19 | **0** | 0.0% |
| Git commits | 331 | 206 | 125 | 37.8% |
| Total files changed | 199 | 148 | 57 | — |
| Total insertions / deletions | +22,190 / -521 | +14,571 / -494 | +8,293 / -701 | 37.4% ins |
| Code + test files (`SimCore/`, `SimCli/`, `SimTests/`) | 44 | 43 | 3 | — |
| Code + test insertions / deletions | +11,123 / -474 | +7,827 / -449 | +3,296 / -25 | 29.6% ins |
| Review handoff files (`Docs/Handoffs/review-*.md`) | 126 | 79 | 47 | 37.3% |
| Design doc size (`Docs/design/*.md`) | 3,521 lines (19 files) | 1,623 lines (18 files, avg 90) | 1,898 lines (1 file: `R3C_DLZ_CONSTRAINTS.md`) | 53.9% |
| Production `configs/` files using new DLZ keys | 0 | — | 0 | — |

The code churn in B43–B77 is concentrated in exactly three files:
- `SimCli/DlzBaker.cs`: `+688` lines (now 1,353 lines; `DlzGridConfig` grew from 12 to 60 properties).
- `SimCore/TerminalLethality.cs`: `+753` lines (now 1,288 lines; `RunShot` grew from 8 to 52 parameters).
- `SimTests/DlzTests.cs`: `+1,880` lines.
- `SimCore/DlzTable.cs`: `0` lines changed (runtime 5D lookup table and binary `.simdef` format are unchanged).

---

## Quality audit of the 19 verified items (B1–B42)

Direct inspection of the modified `SimCore/` kernels confirms that the 19 verified audit items closed in B1–B42 are genuine, first-principles physical and causal improvements rather than superficial patches.

| Area & Inspected Files | Audit IDs Verified | Engineering Assessment |
| --- | --- | --- |
| **Atmosphere** (`SimCore/AtmosphereService.cs`) | `#41` (B1) | **First-principles.** Implements all 7 USSA-76 geopotential lapse-rate layers through 84.852 km with analytical barometric pressure integration per layer (`LayerPressure`, lines 140–174). Compact, zero-allocation, zero bloat. |
| **Ordnance & Lethality** (`SimCore/OrdnanceDynamics.cs`, `SimCore/TerminalLethality.cs`, `SimCore/SimWorld.Soa.cs`) | `#40` (B1, B11), `#21` (B8); partial `#7` (B17/B32/B36), `#39` (B13) | **First-principles.** Fin/TVC authority gating (`OrdnanceDynamics.cs:284-288`) fixes silent fin dilution when `TvcMaxRad == 0`; optional `UnguidedCnAlphaPerRad` (`:77-87`) adds aerodynamic lift/weathercocking; `TerminalLethality.Evaluate` (`:130-182`) computes CPA relative velocity, dynamic forward-tilted fragment belt (`atan2(v_rel_fwd, V_frag)`), and `|v_rel|^2 + V_frag^2` energy; `SimWorld.Soa.cs:624-637` removes the faction IFF bypass while keeping live-owner protection. |
| **RF Culling, Aperture & Waveform** (`SimCore/ApertureScheduler.cs`, `SimCore/WaveformEmitter.cs`, `SimCore/RfCulling.cs`) | `#31` (B12), `#38` (B16) | **First-principles.** Enforces mechanical/electronic field-of-regard (`FindHighestPriorityIndexWithinFor`, `MoveAzimuthWithinFor` in `ApertureScheduler.cs:138-190`), eliminating 180° rearward slewing; wires frequency agility, PRI jitter, and ESA sub-array beamwidth scaling. |
| **Front-End, Clutter, Chaff & CCM** (`SimCore/FrontEndReceiver.cs`, `SimCore/CounterCountermeasureGate.cs`, `SimCore/ChaffObscuration.cs`) | `#30` (B4), `#35` (B3, B5), `#27` (B9), `#33` (B10), `#25` (B14), `#36` (B15), `#26` (B18, B19), `#12` (B20–B23), `#24` (B20–B24), `#10` (B25), `#15` (B26); partial `#32` (B2), `#14` (B31, B33) | **First-principles.** Splits `MainlobeJsRatioLin` and `SidelobeJsRatioLin` so SLC only nulls sidelobe jamming (`CounterCountermeasureGate.cs:159-179`); replaces internal `RfDeceptionParams` reads with physical observables (`LeadingEdgeOffsetM`, `VelocityGateOffsetMps`, `MonopulseQuadratureAnomalyRad` `Q_anom`) and per-detection SLB/VGPO guards (`:135-250`); adds dipole resonance `1/(1+detuning^2)`, `[0,1]` chord clipping, and coherent CPI decorrelation in `ChaffObscuration.cs`; replaces `e.Emitter == t.Target` DRFM matching with angular collocation (`FrontEndReceiver.cs:690-693`); adds directional jammer gain, true spectral overlap fraction, flat-ground mainlobe clutter geometry, gated NCTR, and identity-free RWR/EW latching with elevation blind cones. |
| **Tracker & SARH Seeker** (`SimCore/TrackerAndFusion.cs`, `SimCore/SarhSeekerKernel.cs`) | `#37` (B2), `#22` (B6), `#34` (B7, B27–B30) | **First-principles.** `TrackerAndFusion.GetEffectiveFrequencyHz` (`:1380-1395`) eliminates 5–24% Doppler velocity bias by prioritizing `det.CenterFrequencyHz` and `sensorCenterFreqHz`; `SarhSeekerKernel.cs` (`:220-275`) removes `EntityHandle` lock-in so all gate-passing scatterers (including resolved chaff/decoys) compete on processed signal, steers the receive gimbal, applies LOS/chaff to jammers, adds rear-ref SINR, bistatic chaff resolution cell, and tuned illuminator channel matching. |
| **Own-Ship Sensor Error** (`SimCore/SensorErrorModel.cs`) | Partial `#13` (B37–B42) | **Clean core, slightly over-sliced verification.** `OwnShipSensorError` (`SensorErrorModel.cs`, 96 lines) is a clean, overflow-safe, zero-allocation hook wired across radar, SARH, RWR, and EW paths. However, spending 5 separate batches (B38–B42) on test-only causal differential checks foreshadowed the over-granularity that escalated in B43–B77. |

**Bottom line on B1–B42:** This work materially elevated Skydwell's physical fidelity and closed two of the three remaining `ROADMAP.md` Phase 3 exit-gate caveats (`Q_anom` observable CCM and RWR elevation blind cones). No rework is needed on any of the 19 verified items.

---

## Deep-dive evaluation of B43–B77 (`#29` DLZ slices)

### What B43–B77 actually built

Audit `#29` identified a real problem: offline DLZ baking (`SimCli/DlzBaker.cs`) fed ground-truth target state every tick and accepted any `outcome.Detonated` as a hit, ignoring battery life, lethal kill, seeker/datalink transition, and realistic target evasion.

Breaking down the 35 batches spent on `#29` reveals a stark divide:

- **6 genuinely grounded batches (B43–B46, B66–B67):**
  - **B43:** `max_battery_s` and `require_lethal_kill` (directly requested by audit `#29`).
  - **B44:** `datalink_latency_s` (cue latency with launch-state hold).
  - **B45–B46:** `seeker_acquisition_range_m` and `seeker_lock_time_s` (active-seeker basket range and continuous lock dwell).
  - **B66–B67:** `evasion_reaction_delay_s` and `evasion_induced_drag_bleed_mps2_per_g2` (directly requested by Roadmap R3-C item 3 for `R_ne` flyouts).
- **29 synthetic parameter-knob batches (B47–B65, B68–B77):**
  - **White noise (4 batches):** B47/B48 position noise, B54/B55 velocity noise (datalink & seeker).
  - **Deterministic biases & linear drift (5 batches):** B49/B51 position bias, B50 linear position bias drift, B52/B53 velocity bias.
  - **Polynomial velocity scale errors up to $t^4$ (8 batches):** B56/B57 constant, B58/B59 linear ($t$), B60/B61 quadratic ($t^2$), B72 cubic ($t^3$), B73 quartic ($t^4$).
  - **Shot-correlated random biases (4 batches):** B62/B65 position, B68/B69 velocity.
  - **AR(1) colored noise (4 batches):** B63/B64 position, B70/B71 velocity.
  - **Exponential decay + sinusoidal/phase/oscillatory velocity modulation (4 batches):** B74 exponential decay of additive velocity bias, B75 $\cos(\omega t)$ modulation of additive velocity bias, B76 constant phase offset $\phi$, B77 oscillatory multiplicative velocity scale factor $(1 + A \sin(\omega t))$.

### Honest alignment check against Skydwell's deep-simulation philosophy

B47–B65 and B68–B77 are **synthetic parameter-knob bloat**, not physically grounded simulation models:

1. **Inverted causality.** Skydwell's core philosophy is that combat margins (range degradation, notch losses, seeker lock limits) *emerge from physical/causal subsystems*—real radar/seeker link budgets, real guidance laws, real 3D energy bleed. Layering a 4th-degree Taylor polynomial plus a sinusoid (`(1 + s0 + s1*t + s2*t^2 + s3*t^3 + s4*t^4) * (1 + A*sin(w*t))`) onto a ground-truth velocity vector inside an offline lookup-table baker is curve-fitting, not physics. No physical radar, datalink, or missile seeker has a meaningful authoring parameter called `datalink_track_velocity_scale_error_quartic_per_s4` (units: $\text{s}^{-4}$).
2. **Unbounded micro-slicing loop.** Look at the checklist's own `Next action` (`PHASE_3E_REALISM_FIX_CHECKLIST.md:131`): after B77, the loop was preparing to propose B78 for *quintic* velocity scale terms, *chirp/higher harmonics*, and *vector-rotating stochastic velocity-error oscillation*. Meanwhile, 9 High-severity open audit items (`#1–#5`, `#9`, `#11`, `#23`, `#28`)—including direct Phase 4 blockers—received zero commits across all 35 batches.
3. **API and maintenance debt.**
   - `TerminalLethality.RunShot` (`SimCore/TerminalLethality.cs:546-598`) now takes **52 parameters**, followed by **219 lines** of parameter validation boilerplate (`:603-821`).
   - The entire perturbation pipeline (correlated draws, AR(1) updates, quartic/oscillatory scale, damped cosine bias, white noise) is **duplicated verbatim** between `TerminalLethality.RunShot` (non-evading, `:825-1001`) and `DlzBaker.BakeCell.TryHit` (evading, `SimCli/DlzBaker.cs:778-951`).
   - `Docs/design/R3C_DLZ_CONSTRAINTS.md` grew to **1,898 lines**—more than all 18 other Phase 3E design documents combined—making it noisy for Moldarium search.
4. **Zero live runtime/schema damage (the silver lining).** Crucially, `SimCore/DlzTable.cs` and the binary `.simdef` format were **not** modified, zero production YAML configs under `configs/` reference any of the 48 keys, and all 48 keys default to zero/inert. The hot simulation loop (`SimWorld.AdvanceSteps`) and Monte Carlo Pk suite are completely unaffected.

### Recommendation for `#29` (DLZ)

**Freeze `#29` immediately and close it for v1. Do NOT add B78+, and do NOT spend review cycles pruning B47–B77 right now.**

- **Why freeze & close:** B43–B46 (`max_battery_s`, `require_lethal_kill`, `datalink_latency_s`, `seeker_acquisition_range_m`, `seeker_lock_time_s`) plus B66–B67 (`evasion_reaction_delay_s`, `evasion_induced_drag_bleed_mps2_per_g2`) already cover the practical v1 DLZ requirements from audit `#29` and Roadmap R3-C. True seeker-in-the-loop DLZ baking (running actual RF/IR seekers and 3D evading airframes) is a Phase 5 / post-Phase-4 capability that depends on Phase 4 IR seekers and Phase 5 tactical AI anyway.
- **Why not prune immediately:** Because all 48 keys are inert by default, zero `configs/` use them, and `DlzTable` is untouched, ripping out B47–B77 today would spend multiple commits and review rounds on non-blocking churn instead of unblocking Phase 4.
- **Opportunistic hygiene rule:** The next time `TerminalLethality.cs` or `DlzBaker.cs` must be touched for a real feature, collapse the 44 optional `RunShot` parameters into a single `readonly struct DlzTrackErrorModel` (eliminating the 52-parameter signature and the non-evading/evading duplication) and never add new synthetic perturbation knobs.

---

## Triage of remaining 7 partial and 9 open items against Phase 4

Phase 4 (`ROADMAP.md:101-112`) introduces the **EO/IR medium and multi-sensor fusion**: `ThermalSource` bus, 3D cloud-opacity grid, **Gen 1–4 passive IR missiles** (reticle AM/FM, two-color rosette, 64×64 CPU IIR), bearing-only IRST, UV/IR MAWS, and covariance-weighted cross-domain fusion (`MeasurementMask` combining 3D radar tracks with bearing-only IRST/RWR measurements).

### Why `#1–#3`, `#5`, and `#23` directly block Phase 4

Inspection of `SimCore/OrdnanceDynamics.cs:148-249` and `SimCore/SarhSeekerKernel.cs:299-350` shows why Phase 4 passive IR missiles cannot be built cleanly on today's missile guidance code:

- `OrdnanceDynamics.StepGuided` (`:153-166`) hard-requires 3D `track.PositionM` and `track.VelocityMps` to compute exact `range`, `closingSpeed`, and `tGo`. It even uses `tGo < 2.0` (`:168`) to switch between `MidcourseHz` and `TerminalHz`.
- Gen 1–4 passive IR missiles (AIM-9B/L/M/X) have **no range measurement**, **no `t_go`**, **no 3D target velocity vector**, and (on Gen 1–3) **no INS/GNSS and no vertical-gyro gravity compensation**.
- `StepGuided` (`:199-210`) executes an omniscient **360° pre-handoff HOBS turn-in** (`!hobsLatched`) before seeker handoff, regardless of seeker FOV—wrong for LOBL-only IR missiles (`#3`).
- `StepGuided` (`:222-224`) unconditionally adds `+ new Vec3d(0, 0, GravityMps2)` gravity compensation—wrong for missiles without a vertical gyro (`#2`).
- `OrdnanceGuidanceDefinition` clamps guidance clocks to `[20, 30]` / `[50, 100]` Hz (`#5`), excluding continuous `dt`-stepped analog IR seekers and low-rate `1–5 Hz` midcourse datalinks.
- Today, `SarhSeekerKernel.cs:299-350` (`#23`) works around this exact missing contract by leaking ground-truth `emission.VelocityMps` / un-noised unit vectors and synthesizing a **fake 500 m 3D world point** (`DefaultAssumedRangeM`). Starting Phase 4 without fixing `#1–#3/#5` would force every Gen 1–4 IR seeker to duplicate that same fake-500m hack.

### Prioritized triage table (all 16 non-verified items)

| Bucket | Audit IDs | Status Today | Decision & Rationale |
| --- | --- | --- | --- |
| **1. Close now (v1-complete)** | `#32` | Partial | **Close now.** R1-D1 coherent blind-speed gating and CW integration gain are verified; range folding / Doppler aliasing are already explicitly deferred to R4 per user decisions D1/D3. |
| **1. Close now (v1-complete)** | `#29` | Partial (B43–B77) | **Freeze & close for v1.** Core battery/lethal/latency/seeker-range/lock-dwell/evader-delay/bleed constraints are verified. Stop synthetic knob proliferation immediately. |
| **1. Close now (v1-complete)** | `#14` | Partial (B31, B33) | **Close for v1.** Per-radar, RWR, EW-pod, and SARH front-end/CCM authoring is verified. Era-tuned reference YAML calibration belongs to the Calibration/Phase 5 milestone, not a Phase 4 blocker. |
| **1. Close now (v1-complete)** | `#8` | Partial (B34, B35) | **Close for v1.** ARH acquisition basket and eligibility hardening are verified. Replacing the onboard IMM with a dedicated lightweight active-seeker tracker is a non-blocking refinement. |
| **2. Mandatory before Phase 4** | `#1`, `#2`, `#3`, `#5` | Open | **Implement before Phase 4.** Add explicit `NavigationSuite` (`None`, `VerticalGyro`, `Ins`, `InsGnss`), `GuidanceLaw` (`AngleOnlyPn`, `TruePn`, `Apn`, `PurePursuit`), `HandoffMode` (`LoblFovOnly`, `LoalInsCued`, `LoalDatalinkCued`), and relaxed analog/low-rate guidance clocks. Directly unblocks Gen 1–4 passive IR missiles without fake 3D truth hacks. |
| **2. Mandatory before Phase 4** | `#23` | Open | **Implement before Phase 4 (immediately after `#1–#3/#5`).** Migrate `SarhSeekerKernel` onto the new range-free / angle-only guidance contract (beat-Doppler closing rate when `RequireRearReference == true`; angle-only PN without fake 500 m point when false). Validates the new contract end-to-end on a real passive seeker before Phase 4 IR seekers build on it. |
| **3. Defer to Phase 4 / Post-Phase 4** | `#9` | Open | **Defer to Phase 4 fusion / post-Phase-4.** Phase 4's multi-sensor fusion naturally introduces bearing-only (`Azimuth | Elevation`) track handling via `MeasurementMask`; WWII `NoneRawPlot` and `AlphaBeta` tracker tiers do not block EO/IR development and can land alongside or right after Phase 4. |
| **3. Defer to Phase 4 / Post-Phase 4** | `#4` | Open | **Defer post-Phase-4.** Optional 3-loop accelerometer/rate-gyro missile autopilot (removing wind-AoA probe and exact moment cancellation) is valuable flight-control realism, but does not affect seeker or fusion contracts. |
| **3. Defer to Phase 4 / Post-Phase 4** | `#7` (rem), `#28`, `#39` (rem) | Partial / Open / Partial | **Defer post-Phase-4 (bundle as one lethality epic).** Contact/kinetic core (`#7`) and `V_frag`/swept belt (`#39`) are already verified. Distance/G arming, forward-canted fuze beam + delay (`#28`), blast overpressure, and aspect-dependent `TargetVulnerabilityProfile` are coupled and do not block Phase 4 EO/IR. |
| **3. Defer to Phase 4 / Post-Phase 4** | `#11` | Open | **Defer post-Phase-4 / R4.** Asymmetric Az/El fan/cosecant beams and intra-mainlobe taper are RF-specific polish that do not block Phase 4. |
| **3. Defer to Phase 4 / Post-Phase 4** | `#13` (rem) | Partial (B37–B42) | **Park remainder for Phase 5.** The runtime `OwnShipSensorError` hook is already wired and causally verified across radar, SARH, RWR, and EW. Time-varying INS bias drift / random walk and clock error can be driven cleanly when navigation-suite dynamics are added. |

---

## Recommended next-step sequence (4 slices to exit Phase 3E and enter Phase 4)

1. **Slice 1 — Phase 3E Scope Reset & Bookkeeping Closure (docs-only, 1 commit):**
   - Update `Docs/Tasks/PHASE_3E_REALISM_FIX_CHECKLIST.md`: freeze `#29` (explicitly banning B78+ synthetic DLZ knobs), close `#32`, `#29`, `#14`, and `#8` as v1-verified/sufficient, and move `#4`, `#7`/`#28`/`#39` remainders, `#9`, `#11`, and `#13` remainder to the post-Phase-4 backlog.
2. **Slice 2 — Modular Range-Free Missile Guidance Contract (`#1`, `#2`, `#3`, `#5`):**
   - Write a short ADR/design note first (per decision D8) defining `NavigationSuite`, `GuidanceLaw` (`AngleOnlyPn`, `PurePursuit`, `TruePn`, `Apn`), `HandoffMode` (`LoblFovOnly`, `LoalInsCued`, `LoalDatalinkCued`), relaxed guidance clock rates, and a range-free angle/LOS-rate variant of `OrdnanceTrackEstimate`.
   - Implement in `OrdnanceDefinition.cs`, `OrdnanceDynamics.cs`, `SimDef.cs`, and `ConfigBaker.cs` with bit-exact legacy defaults (`Pk` digest `0xae489b757e6733c4` and config hash unchanged for existing YAML configs).
   - Verify with unit tests: angle-only PN intercept with no range/`t_go`, gravity-sag on `NavigationSuite.None` vs. compensation on `VerticalGyro`, LOBL-only missile failing to turn 180° onto out-of-FOV target, and continuous `dt`-stepped seeker clock.
3. **Slice 3 — SARH Pure-Observable Guidance Migration (`#23`):**
   - Update `SarhSeekerKernel.cs` to compute closing rate from target-minus-rear-reference beat Doppler when `RequireRearReference == true`, and to emit range-free angle-only LOS/LOS-rate guidance when `RequireRearReference == false`—deleting the `emission.VelocityMps`/`u1`/`u2` truth leak and the fake 500 m `DefaultAssumedRangeM` world point.
   - Verify end-to-end closed-loop SARH intercepts in `SarhSeekerTests.cs` and `MultiBodyRfCombatTests.cs`. This proves the Slice 2 contract on a real passive seeker before Phase 4 begins.
4. **Slice 4 — Phase 3 Exit-Gate Reconciliation & Phase 4 Kickoff:**
   - Update `Docs/ROADMAP.md` Phase 3 exit-gate status (noting `Q_anom` and RWR elevation blind cones are verified, and recording the locked Phase 3 golden baselines: `Pk` digest, config hash, and replay SHA-256).
   - Open Phase 4 (`ThermalSource` bus + CPU 3D cloud grid + Gen 1–4 passive IR seekers wired directly into Slice 2's `AngleOnlyPn` / `LoblFovOnly` / `NavigationSuite.None` guidance stack).
