# Skydwell Realism & Implicit-Assumptions Fix Roadmap

Date: 2026-12-17  
Source Audit: [REALISM_AND_ASSUMPTIONS_AUDIT.md](../Reports/REALISM_AND_ASSUMPTIONS_AUDIT.md) (46 findings)  
Repository Baseline: `d203060` (post-Phase 3F: `ChaffObscuration`, `SarhSeekerKernel`, and Area C MSA boresight landed; 435 passing tests).

> [!NOTE]
> Phase 3F (`d203060`) already introduced opt-in `midcourse_datalink: false` on SARH seekers and slewed MSA STT/SAM boresight (`Area C`). All 46 findings in `realism_audit_report.md` were audited against the post-3F tree and remain open unless explicitly noted below.

---

## 1. Parallel Agent File-Ownership Sectors (Conflict-Free Execution)

To enable **parallel agent deployment** without merge conflicts, every file in `SimCore/` and `SimCli/` is assigned to exactly one sector. Agents working in Sectors **A–E** may run **concurrently within the same wave**. **Sector X (Integration & Schemas)** runs sequentially between waves to wire shared contracts, `SimWorld` SoA arrays, binary `.simdef` serializers, and `Docs/CONTRACTS.md`.

| Sector | Exclusive File Ownership | Test Files Owned |
| --- | --- | --- |
| **A — Environment** | `SimCore/AtmosphereService.cs`, `SimCore/PlanarTerrainService.cs`, `SimCore/WorldServiceContracts.cs` | `SimTests/AtmosphereTests.cs`, `SimTests/TerrainTests.cs` |
| **B — Flight & Airframe** | `SimCore/FlightDynamics.cs`, `SimCore/ControlLaws.cs`, `SimCore/AirframeDefinition.cs`, `SimCore/AerodynamicTables.cs`, `SimCore/ThrustTable.cs`, `SimCore/StationPolar.cs` | `SimTests/AirframeTests.cs`, `SimTests/ControlLawTests.cs`, `SimTests/FlightDynamicsTests.cs` |
| **C — Ordnance, Ballistics, Lethality & DLZ** | `SimCore/OrdnanceDefinition.cs`, `SimCore/OrdnanceDynamics.cs`, `SimCore/BallisticDefinition.cs`, `SimCore/BallisticDynamics.cs`, `SimCore/TerminalLethality.cs`, `SimCore/DlzTable.cs`, `SimCli/DlzBaker.cs` | `SimTests/OrdnanceTests.cs`, `SimTests/GuidedOrdnanceTests.cs`, `SimTests/BallisticTests.cs`, `SimTests/TerminalLethalityTests.cs`, `SimTests/DlzTests.cs` |
| **D — RF, Radar, EW & Chaff Kernels** | `SimCore/RfMath.cs`, `SimCore/RfCulling.cs`, `SimCore/ApertureScheduler.cs`, `SimCore/WaveformEmitter.cs`, `SimCore/FrontEndReceiver.cs`, `SimCore/CounterCountermeasureGate.cs`, `SimCore/EwJammerKernel.cs`, `SimCore/ChaffObscuration.cs` | `SimTests/RfCullingTests.cs`, `SimTests/ApertureWaveformTests.cs`, `SimTests/FrontEndEccmTests.cs`, `SimTests/ChaffObscurationTests.cs` |
| **E — Tracker & SARH Kernel** | `SimCore/TrackerAndFusion.cs`, `SimCore/SarhSeeker.cs`, `SimCore/SarhSeekerKernel.cs` | `SimTests/TrackerFusionTests.cs`, `SimTests/SarhSeekerTests.cs` |
| **X — Integration, Contracts & Schemas** *(barrier)* | `SimCore/RfContracts.cs`, `SimCore/RfDefinitions.cs`, `SimCore/Contracts.cs`, `SimCore/SimDef.cs`, `SimCore/SimWorld*.cs`, `SimCli/ConfigBaker.cs`, `Docs/CONTRACTS.md`, `Docs/ORDNANCE_SCHEMA.md`, `configs/reference/**` | `SimTests/MultiBodySoaTests.cs`, `SimTests/MultiBodyRfCombatTests.cs`, `SimTests/ChaffWorldTests.cs`, `SimTests/ReferenceConfigTests.cs` |

```mermaid
flowchart LR
    W1A["R1-A: Env Bugs"] --> B1["Wave 1 Verify & Review"]
    W1C["R1-C: Ord/Lethality Bugs"] --> B1
    W1D["R1-D: RF/EW/Chaff Bugs"] --> B1
    W1E["R1-E: Tracker/SARH Bugs"] --> B1
    B1 --> W2D["R2-D: RF/CCM Observables"]
    B1 --> W2E["R2-E: SARH Observables"]
    W2D --> W2X["R2-X: SimWorld Fuzes & Causal Datalink"]
    W2E --> W2X
    W2X --> W3B["R3-B: Aircraft Systems & Aero"]
    W2X --> W3C["R3-C: Missile/Warhead Capabilities"]
    W2X --> W3DE["R3-D/E: Era Radars, Trackers & EW"]
    W3B --> W3X["R3-X: Schema/SimWorld/Configs Integration"]
    W3C --> W3X
    W3DE --> W3X
    W3X --> R4["Phase R4: Polish & Deferred Realism"]
```

---

## 2. Phase R1 — Immediate Correctness & Physics Bugfixes (Zero Schema Churn)

**Goal:** Fix concrete math/physics bugs that actively distort simulation behavior today, without changing `.simdef` binary schemas or breaking backward compatibility.  
**Parallelism:** **4 parallel agents** (`R1-A`, `R1-C`, `R1-D`, `R1-E`). No shared files edited.

### Task R1-A — Environment Ceiling & Optical vs. RF Horizon (Sector A)
- **Addresses:** `#41`, `#45`
- **Implementation Requirements:**
  1. **`SimCore/AtmosphereService.cs` (`#41`):** Extend the 1976 US Standard Atmosphere lapse-rate layers from 20 km up to at least 80 km (stratosphere 20–32 km `+1.0 K/km`, 32–47 km `+2.8 K/km`, stratopause 47–51 km `0 K/km`, mesosphere 51–71 km `-2.8 K/km`, 71–80 km `-2.0 K/km`) so high-altitude SAMs, lofted BVR missiles, and interceptors see physically decaying density above 20 km instead of a frozen ceiling.
  2. **`SimCore/PlanarTerrainService.cs` & `WorldServiceContracts.cs` (`#45`):** Keep `RaycastLos` default at 4/3 RF Earth radius (`8,495,000 m`) for backward compatibility, and add an overload/parameter `double effectiveEarthRadiusM` (or `LosMedium { RfFourThirdsEarth, OpticalGeometric }`) using geometric Earth radius `6,371,000 m` for optical/IR LOS ahead of Phase 4.
- **Verification:** Analytical USSA-76 density/pressure/temperature tests at 25, 40, 60 km; optical vs. RF horizon distance test.

### Task R1-C — Ordnance Control Allocation, Unguided Lift, & Warhead `V_frag` (Sector C)
- **Addresses:** `#39`, `#40`
- **Implementation Requirements:**
  1. **`SimCore/OrdnanceDynamics.cs:266-286` (`#40`):** Gate `tvcAuth` on `guidance.TvcMaxRad > 0.0` (`double tvcAuth = guidance.TvcMaxRad > 0.0 ? thrustN * guidance.TvcArmM : 0.0;`) and `finAuth` on `guidance.FinMaxRad > 0.0` so fin-only missiles with non-zero `TvcArmM` do not have their fin commands diluted.
  2. **`SimCore/OrdnanceDynamics.cs:50-73` (`#40`):** Add optional `CnAlpha` normal force (applied at `-DistFromCmToStabM`) to unguided `OrdnanceDynamics.Step` so finned rockets/bombs exhibit realistic aerodynamic lift and weathercock stability rather than drag-only restoring torque.
  3. **`SimCore/TerminalLethality.cs:116-142` (`#39`):** Incorporate explosive fragment ejection velocity $V_{\text{frag}}$ (e.g., default `1800.0 m/s` or explicit field on `WarheadParameters` with backward-compatible default) into fragment kinetic energy and dynamic fragment-spray vector $\vec{v}_{\text{rel,frag}} = \vec{v}_{\text{weapon}} + \vec{v}_{\text{frag}} - \vec{v}_{\text{target}}$ so tail-chase detonations are physically lethal and the annular belt tilts forward dynamically with closing speed. Sample `closingSpeedMps` at CPA rather than tick start (`:221-224`).
- **Verification:** Tail-chase vs. head-on warhead energy regression tests; `TvcMaxRad == 0` fin-authority invariance test; unguided rocket weathercock stability test.

### Task R1-D — RF, Radar, EW, & Chaff Physics Bugs (Sector D)
- **Addresses:** `#30`, `#31`, `#32`, `#33`, `#35`, `#36`, `#27`, `#21-minor (RfMath/RfCulling)`
- **Implementation Requirements:**
  1. **`SimCore/CounterCountermeasureGate.cs:107-117` (`#30`):** Restrict `SidelobeCancellation` (`SlcNullDepthLin`) to **sidelobe jamming only** (do not cancel mainlobe SSJ!). Carry a `bool MainlobeJammed` or separate `SidelobeJamPowerW` vs. `MainlobeJamPowerW` from `FrontEndReceiver` so SLC nulls only sidelobe jammer power.
  2. **`SimCore/ApertureScheduler.cs:137-145, 177-184, 362-368` (`#31`):** Enforce mechanical and electronic field-of-regard limits (`|targetAz| <= config.AzimuthHalfWidthRad` and `|targetEl| <= config.ElevationHalfWidthRad`, or dedicated gimbal limit) in `StepMsa` (STT/SAM) and `StepEsa`. Reject/hold out-of-FOR targets instead of slewing 180° through the airframe.
  3. **`SimCore/FrontEndReceiver.cs:398-406, 750-766` (`#32`):**
     - Gate LPRF blind-speed cancellation on `radarRx.Coherence == RfCoherenceMode.CoherentPulseDoppler` (never cancel beaming targets on `NonCoherent` WWII radars).
     - Fix CW processing gain: compute coherent dwell integration gain `Math.Max(1.0, radarTx.BandwidthHz * dwellS)` (or `dwellS / filterTime`) instead of `pulses = 1.0 -> gain = 1.0`.
  4. **`SimCore/FrontEndReceiver.cs:259-293, 803-815` (`#33`):**
     - Evaluate jammer antenna pattern along `e.BeamDirection` toward the victim radar (`MainlobeGainLin` vs. `SidelobeGainLin`) instead of assuming isotropic peak `e.ErpW`.
     - Replace binary `HasFrequencyOverlap` + `rxBw / e.BandwidthHz` with actual spectral overlap ratio `overlapHz / e.BandwidthHz`.
     - Pass `chaffClouds` extinction loss into noise-jammer power calculation.
  5. **`SimCore/FrontEndReceiver.cs:561-590` (`#27`):** Add deterministic Gaussian angle noise (`SimRng`, scaled by `AngleSigmaRad`) to HOJ strobe `jAz`/`jEl` instead of emitting noiseless ground-truth `strongestJammerDir`.
  6. **`SimCore/FrontEndReceiver.cs:346-383` (`#36`):** Replace `losUnit.Z < -1e-4` with actual ground-intercept geometry (check whether the mainlobe cone intersects terrain within range/horizon, computing clutter patch range at the ground-intercept slant range rather than target slant range).
  7. **`SimCore/ChaffObscuration.cs:245-266, 339, 352` (`#35`):**
     - Apply dipole resonance `ResonanceLin(freqHz, cloud.DesignFrequencyHz, cloud.ResonanceHalfWidthHz)` in `PartitionInCellRcsM2` (replacing aircraft-body `BandResonanceMultiplier`).
     - Clip ray-sphere intersection parameters `[t0, t1]` to `[0, 1]` before computing `chordM = (t1 - t0) * segLen` so endpoints inside a cloud do not overcount the full sphere chord.
     - Scale coherent processing gain on in-cell chaff by decorrelation factor $\min(1, 1 / (1 + 2 \cdot \text{DopplerSpreadMps} \cdot T_{\text{dwell}} / \lambda))$.
  8. **`SimCore/RfMath.cs:372-395` & `SimCore/RfCulling.cs:524-531, 573-580, 654-661`:** Fix `InterpolateLogClamped` to perform true log-linear interpolation (`exp(lerp(ln(y0), ln(y1), t))`); use two-way sidelobe gain (`SidelobeGainLin` on both Tx and Rx) in off-boresight two-way target culling to match `FrontEndReceiver`.
- **Verification:** SSJ vs. SOJ SLC burn-through test; rear-hemisphere radar FOR rejection test; non-coherent WWII beaming target survival test; X-band chaff VHF vs. X-band in-cell RCS test; interior-endpoint chaff chord test; noisy HOJ sigma test.

### Task R1-E — Tracker Frequency & SARH Kernel Bugs (Sector E)
- **Addresses:** `#37`, `#34`, `#22`
- **Implementation Requirements:**
  1. **`SimCore/TrackerAndFusion.cs:1295-1311` (`#37`):** In `GetEffectiveFrequencyHz`, prefer `det.CenterFrequencyHz > 0.0`, then `sensorCenterFreqHz > 0.0`, and fall back to hardcoded band-center constants only when both are zero.
  2. **`SimCore/SarhSeekerKernel.cs:178-201` (`#22`):** Remove `EntityHandle` lock-in (`if (target.Target != trackedTarget) continue;`). While `Locked`/`Coasting`, associate against *all* candidates that pass the seeker's gimbal/mainlobe angular gate and Doppler speedgate (picking highest-SINR or nearest gated scatterer), so resolved chaff, decoys, or wingmen inside the beam + Doppler gate can physically seduce SARH lock.
  3. **`SimCore/SarhSeekerKernel.cs:492-505, 654-690, 793-879` (`#34`):**
     - Steer seeker receive mainlobe along the tracked gimbal direction (`prior.LosDirWorld`, clamped to `GimbalLimitRad` from nose `+X`) instead of fixed nose `+X` for both target reception and jammer reception.
     - Apply 4/3-Earth horizon, `terrain.RaycastLos`, atmospheric loss, and chaff extinction to SARH noise jammers (lines `654-690`).
     - Include thermal noise + in-band jamming SINR in `EvaluateRearReference` (`793-879`).
- **Verification:** 9.5 GHz / 125 MHz / 560 MHz Doppler-to-velocity accuracy tests; SARH off-nose (`0.5 rad`) gimbal mainlobe gain test; SARH terrain-masked jammer test; SARH chaff-seduction inside beam + Doppler gate test.

---

## 3. Phase R2 — Eliminate Ground-Truth Leaks & Enforce Causal Observables

**Goal:** Remove every remaining ground-truth / `EntityHandle` leak across RWR, CCM, SARH, proximity fuzes, and launcher-to-missile datalinks so every subsystem acts strictly on physical observables.  
**Parallelism:** **Wave 2A** runs `R2-D` and `R2-E` in parallel; **Wave 2B** runs `R2-X` once `R2-D`/`R2-E` stabilize.

### Task R2-D — RWR/ESM PDW Observables, Collocated DRFM, Observable CCM, & Gated NCTR (Sector D)
- **Addresses:** `#10`, `#12`, `#24`, `#25`, `#26`, `#19 (SLB/VGPO per-detection)`
- **Implementation Requirements:**
  1. **RWR/ESM Physical Intercept (`FrontEndReceiver.cs:599-744`, `RfCulling.cs:173-249`, `EwJammerKernel.cs` — `#12`, `#24`):**
     - Evaluate emitter `e.BeamDirection` against `e.Antenna` (`MainlobeGainLin` vs. `SidelobeGainLin`) on 1-way intercepts so RWRs see realistic 20–40 dB sidelobe attenuation outside a radar's mainlobe.
     - Accept receiver boresight + attitude (`Quatd`) and elevation coverage limits (`MinElevationRad`, `MaxElevationRad`, e.g., `±40°` dorsal/ventral blind cones; optional `HasElevationMeasurement` flag for 4-quadrant azimuth-only RWRs).
     - Populate `PulseDescriptorWord` / noisy IFM frequency/bandwidth/PRI measurements (parameterized by receiver era/quality) instead of copying noiseless `RfEmission` truth; stop feeding `e.Emitter` ground-truth identity into `EwJammerKernel` (latch by measured RF/bearing cell instead).
  2. **Escort/Stand-Off DRFM Association (`FrontEndReceiver.cs:431-476` — `#25`):**
     - Replace `e.Emitter == t.Target` and `t.Target == strongestJammer` with physical angular-beam + frequency-overlap collocation (`angle(dirToTarget, dirToEmitter) <= rxHalfBeam`) so escort jammers and towed decoys can deceive radars protecting another airframe.
  3. **Observable CCM Gates (`CounterCountermeasureGate.cs:31-37, 95-183` — `#26`, `#19`):**
     - Replace direct inspection of `d.Deception.RangeOffsetM` / `CrossEyePhaseRad` with physical observable fields on `RfDetection` computed in `FrontEndReceiver` (`LeadingEdgeOffsetM`, `MonopulseQuadratureAnomaly` `Q_anom` — closing the Phase 3 `ROADMAP.md` `Q_anom == 0.0` gate cleanly!).
     - Replace single batch-scalar `auxGuardPowerRatioLin` and `expectedTrackRangeRateMps` with per-detection arrays/fields so one sidelobe trip does not blank mainlobe targets in the same dwell.
  4. **Gated NCTR (`FrontEndReceiver.cs:513-525` — `#10`):**
     - Gate `HighRangeResolution` and `JetEngineModulation` on explicit receiver capability (`RfEccmCapabilities` / `NctrCapabilities` flag) + `CoherentPulseDoppler` + target propulsion kind (no JEM on piston props, missiles, or chaff).

### Task R2-E — SARH Pure-Observable Guidance, Seeker CCM, & Bistatic Chaff Cell (Sector E)
- **Addresses:** `#23`, `#34 (DRFM)`, `#14 (SARH illuminator/chaff)`
- **Implementation Requirements:**
  1. **No Ground-Truth Illuminator/Own Velocity Leak (`SarhSeekerKernel.cs:274-338` — `#23`):**
     - When `RequireRearReference == true`, compute closing rate from the measurable **target-minus-rear-reference beat Doppler**: the direct-path reference carrier Doppler is the deterministic physical observable `f_d,ref = -(v_msl - v_tx) . u_tx->msl / lambda` (flight-state velocities only for this reference leg, not target-truth projections or un-noised target LOS); the beat `measuredPathRate - rearRefPathRateMps` drives closing speed and cancels illuminator common motion.
     - When `RequireRearReference == false` (plain receiver without INS/rear-ref): with configured `nominal_closing_speed_mps > 0`, emit zero measured closure and guide with `AngleRateOnly` plus the nominal closing speed; with nominal zero/absent, derive a forward-engagement approximation from front-dish Doppler only (`max(0, -0.5 * measuredPathRate)`); never synthesize a fake 500 m 3D world coordinate or read un-noised target LOS/truth velocities for guidance.
  2. **Seeker CCM & DRFM (`SarhSeekerKernel.cs` — `#34`):**
     - Process collocated `DrfmRepeater` emissions on the SARH seeker and pass seeker detections through `CounterCountermeasureGate` (activating `Receiver.AngleTracker` conical-scan AM vulnerability vs. monopulse immunity).
  3. **Bistatic Chaff Resolution Cell & Channel Coding (`SarhSeekerKernel.cs:346-389` — `#14`):**
     - Partition in-cell chaff using **bistatic** range ($R_1 + R_2$) and **bistatic** Doppler rather than monostatic missile-centered range/Doppler.
     - Match illuminators by tuned frequency/channel code (preventing accidental lock onto a hostile radar on an unrelated channel unless explicitly flood/HOJ-configured).

### Task R2-X — Causal Proximity Fuzes & Physical RF Datalink (Sector X)
- **Addresses:** `#21`, `#6`, `#12-track (EntityHandle hygiene)`
- **Implementation Requirements:**
  1. **Physical Proximity Fuze (`SimCore/SimWorld.Soa.cs:632-641` — `#21`):**
     - Remove the `slotFaction[t] == slotFaction[w]` IFF bypass in `ResolveMultiBodyFuzesAndLethality`. Proximity fuzes detonate on any airframe entering the proximity envelope after `ArmingDelayS` (retain only the existing live owning-aircraft `owner` handle skip; time/distance-limited arming/separation gating remains #7/R3-C).
  2. **Physical Midcourse Datalink (`SimCore/SimWorld.Rf.cs:864-911`, `SimCore/SimWorld.Sarh.cs:98-136` — `#6`):**
     - Publish midcourse datalink updates as explicit `RfEmission` messages (or dedicated datalink bus packets) with launcher transmit cone, missile rear-datalink receive cone, range/4/3-Earth horizon/terrain LOS/chaff/jamming link check, finite update cadence (e.g., 1–5 Hz), and 1-tick causal latency.
  3. **Telemetry vs. Sensor Identity Separation (`#12`):**
     - Mark `TrackSlot.LastTargetHint` and `EventCode.RwrDetected.Target` explicitly as diagnostic/telemetry metadata; forbid AI, EW, and seeker logic from reading them.

---

## 4. Phase R3 — Explicit Era & Avionics Capability Architecture

**Goal:** Replace every remaining "everyone has modern avionics" default with explicit opt-in capability models spanning WWII, Cold War, and Modern eras.  
**Parallelism:** **Wave 3A** runs `R3-B`, `R3-C`, and `R3-D/E` in parallel; **Wave 3B** (`R3-X`) integrates new schemas, SoA arrays, `ConfigBaker`/`SimDef` serialization, and `configs/reference/`.

### Task R3-C — Modular Missile Navigation, Guidance Laws, Warheads, & Realistic DLZ (Sector C)
- **Addresses:** `#1`, `#2`, `#3`, `#4`, `#5`, `#7`, `#9 (roll)`, `#15`, `#17`, `#18`, `#28`, `#29`
- **Implementation Requirements:**
  1. **Explicit Ordnance Capabilities (`OrdnanceDefinition.cs`, `OrdnanceDynamics.cs` — `#1`, `#2`, `#3`, `#4`, `#5`, `#9`):**
     - Add explicit opt-in flags/enums on `OrdnanceGuidanceDefinition`:
       - `NavigationSuite`: `None` (gyros only), `VerticalGyro` (enables gravity compensation), `Ins` (drifting 3D state), `InsGnss`.
       - `GuidanceLaw`: `AngleOnlyPn`, `TruePn`, `Apn`, `PurePursuit`, `BeamRider`, `Clos`.
       - `HandoffMode`: `LoblFovOnly` (no 360° HOBS turn-in), `LoalInsCued`, `LoalDatalinkCued`.
       - `RollMode`: `FreeRoll` (rollerons/passive damping), `RollStabilized` (active roll rate/angle loop).
     - Relax `[20, 30]` / `[50, 100]` Hz clamps to allow analog continuous-rate seekers (`dt`-stepped) and low-rate midcourse datalinks (`1–5 Hz`).
     - Replace omniscient wind-AoA/exact-moment-cancellation autopilot with an optional **3-loop accelerometer + rate-gyro autopilot** (no wind probe, scheduled gains, actuator lag).
     - Add optional linear CG shift (`DistFromCmToStabM` vs. burn fraction) and proportional inertia burn (`#3`).
  2. **Physical Fuze & Target Vulnerability (`TerminalLethality.cs` — `#7`, `#15`, `#28`):**
     - Allow `ProximityRadiusM == 0` / `FragMassKg == 0` for pure contact-fuzed and kinetic hit-to-kill warheads; add distance/G-setback arming options.
     - Add optional forward-canted RF/optical fuze beam trigger (triggering on physical beam entry + fuze delay rather than waiting for omniscient geometric CPA).
     - Move `TargetRadiusM` and aspect-dependent projected area / subsystem vulnerability out of `WarheadParameters` onto a `TargetVulnerabilityProfile` (so drones, fighters, bombers, and missiles have distinct areas and subsystems).
  3. **Realistic DLZ Baking (`DlzBaker.cs`, `DlzTable.cs` — `#17`, `#18`, `#29`):**
     - Support seeker/datalink/battery-constrained DLZ baking (checking lethal kill, not just `outcome.Detonated`) alongside pure-kinematic baking.
     - Add configurable target reaction delay, induced-drag energy bleed, and optional diving evasion to `R_ne` flyouts.

### Task R3-D/E — Era-Appropriate Radars, Trackers, EW, & Antennas (Sectors D & E)
- **Addresses:** `#8`, `#9 (WWII IMM)`, `#11`, `#13`, `#14`, `#15 (EW)`, `#38`
- **Implementation Requirements:**
  1. **Opt-In Tracker Tiers (`TrackerAndFusion.cs` — `#9`):**
     - Add `TrackerKind { NoneRawPlot, AlphaBeta, ImmCvCa }`: WWII radars (`freya-1940`, `wuerzburg-riese-1943`) use `NoneRawPlot` (no digital IMM/16-track TWS); early Cold War uses `AlphaBeta`; modern uses `ImmCvCa`.
     - Allow 2D (`Range | Azimuth`) track initiation without requiring `Elevation`.
  2. **Asymmetric Antenna Patterns, Taper, & Active ECCM (`RfContracts.cs`, `ApertureScheduler.cs`, `WaveformEmitter.cs`, `FrontEndReceiver.cs` — `#11`, `#38`):**
     - Split `HalfBeamwidthRad` into `AzHalfBeamwidthRad` and `ElHalfBeamwidthRad` (supporting fan/cosecant-squared search beams) plus smooth Gaussian/sinc intra-mainlobe taper.
     - Scale ESA sub-array beamwidth inversely with $\sqrt{\text{trFraction}}$ when partitioning T/R modules.
     - Implement `FrequencyAgility` (pulse/dwell frequency hopping breaking reactive jammer latch) and `PriJitter` (staggering PRI to defeat blind speeds & RGPO predictability).
     - Apply `RfPolarization` mismatch loss (`polLossLin`) in 1-way, 2-way, jammer, and chaff links.
  3. **Per-Radar Configs & EW Pod Limits (`RfDefinitions.cs`, `EwJammerKernel.cs` — `#14`, `#15`):**
     - Move `FrontEndConfig` and `CcmConfig` onto `RadarDefinition` (with era-appropriate defaults instead of one global modern `DefaultFrontEndConfig`/`DefaultCcmConfig`).
     - Add EW pod angular FOR, look-through duty cycle (cannot receive while transmitting), separate Tx antenna gain, and configurable intercept-hold timeout (replacing hardcoded `0.5 s`).
     - Add optional own-ship INS/attitude/velocity error injection hook on sensor inputs (`#13`).

### Task R3-B — Aircraft Systems, Taildraggers, Propulsion, Fuel, & Structural Limits (Sector B)
- **Addresses:** `#17`, `#18`, `#19`, `#20`, `#42`, `#43`, `#44`
- **Implementation Requirements:**
  1. **Control Systems & Hinge Moments (`ControlLaws.cs`, `FlightDynamics.cs` — `#17`, `#19`, `#20`):**
     - Add optional dynamic-pressure hinge-moment blowback / stick-force stiffening curve `g(qBar)` for unboosted mechanical controls (WWII props / early jets).
     - Decouple `LoadFactorLaw` and `AlphaLimit` from `ControlMode.Fbw` so Cold War CAS, standalone AoA stick-pushers, ARI, and landing-mode pitch laws can be authored independently.
     - Exclude landing-gear ground reactions from the FBW aerodynamic load-factor feedback (`FlightDynamics.cs:195`), and add optional ADC/gyro lag/noise.
  2. **Landing Gear & Ground Contact (`AirframeDefinition.cs`, `FlightDynamics.cs` — `#18`, `#42`):**
     - Relax `Nose.X > Main.X` in `WithGear` to support taildraggers (`Tailwheel.X < Main.X`), nose/tailwheel steering angle, differential left/right braking, non-zero rolling resistance (`mu_roll`), gear extension/retraction transit time, and gear-up terrain collision (CFIT / belly contact).
     - Add airframe structural limits (`MaxPosG`, `MaxNegG`, `MaxDynamicPressurePa`) and optional pilot G-LOC model.
  3. **Propulsion, Fuel, & Aerodynamics (`FlightDynamics.cs`, `ThrustTable.cs`, `StationPolar.cs`, `AerodynamicTables.cs` — `#43`, `#44`):**
     - Tie fuel burn to thrust/TSFC + idle flow + afterburner multiplier (replacing `MaximumFlowKgPerS * throttle`); decay thrust with air density above top `ThrustTable` altitude row.
     - Add optional propeller torque roll, P-factor, gyroscopic precession, and asymmetric spool-up/down rates.
     - Add wing downwash (`dε/dα`) on `HorizontalTail`, dihedral/sweep `Cl_beta`, fuselage lift/moment derivatives, flaps/slats/speedbrakes, and allow ground effect + `alpha_dot`/`beta_dot` on table-based airframes.

### Task R3-X — Schema, `SimWorld` Stores, Multi-Mount, & Reference Configs Integration (Sector X)
- **Addresses:** `#13-mounts`, `#16 (stores)`, `#8 (ARH basket)`, `#16-configs`
- **Implementation Requirements:**
  - Allow multiple sensor mounts of the same `SensorMountKind` per entity (`RfDefinitions.cs:172-186`).
  - Add finite onboard chaff/flare magazine count, dispenser cooldown, and pylon store inventory (with mass/drag) to airframe SoA state (`SimWorld.Soa.cs`).
  - Give ARH missiles an INS-cued acquisition basket (instead of picking slot 0) and a dedicated lightweight seeker tracker option.
  - Update `configs/reference/wwii/*.yaml`, `cold-war/*.yaml`, and `modern/*.yaml` to use the new era-appropriate capabilities (`NoneRawPlot` on Freya/Würzburg, `require_rear_reference: true` where appropriate, clean up stale comments).
  - Bump snapshot/payload schema versions cleanly, update `Docs/CONTRACTS.md` and `Docs/ORDNANCE_SCHEMA.md`, and keep legacy `configs/` backward-compatible.

---

## 5. Phase R4 — Lower-Priority Refinements & Opportunistic Polish

These items are real physical refinements that do **not** block Phase 4 (EO/IR) and can be scheduled opportunistically:
- **RF/Tracker (`#32-folding`, `#15-low`):** MPRF range folding (`c/(2*PRF)`) & LPRF/MPRF Doppler aliasing (`±PRF/2`); Hungarian/Munkres optimal GNN assignment; mutual radar-to-radar RF interference; multi-point aspect-dependent RCS tables (`#20`).
- **Ballistics & Decoys (`#46`, `#11-low`, `#12-low`):** Decouple chaff dispersion/diffusion decay from flare mass-burning/IR-output curves; add 3D gun projectile spin-drift, cannon self-destruct timers, and muzzle-velocity dispersion.
- **Environment (`#11-flight`, `#12-env`, `#13-terrain`):** Continuous Dryden/von Kármán turbulence, non-ISA hot/cold-day offsets, rain/weather RF attenuation, heightfield terrain / out-of-bounds clamping, and higher-order (RK2/RK4) flight integrator if stiff modes demand it.

---

## 6. Full 46-Item Traceability Matrix

| Audit # | Summary | Severity | Phase / Task | Sector |
| --- | --- | --- | --- | --- |
| 1 | Missile implicit INS/GNSS + exact `range`/`closingSpeed`/`t_go` | High | `R3-C` | C |
| 2 | Missile unconditional vertical-gyro gravity compensation | High | `R3-C` | C |
| 3 | Missile 360° omniscient pre-handoff HOBS turn-in | High | `R3-C` | C |
| 4 | Missile wind-AoA probe & exact aero-moment cancellation | High | `R3-C` | C |
| 5 | Rigid `[20,30]`/`[50,100]` Hz PN/APN-only schema | High | `R3-C` | C |
| 6 | Infinite-range, unjammable, zero-latency launcher datalink | High | `R2-X` | X |
| 7 | Mandatory proximity fuze & time-only arming | High | `R3-C` | C |
| 8 | ARH missile modeled as full 16-track fighter IMM + slot-0 grab | Medium | `R3-X` | X |
| 9 | Every radar (incl. 1940 WWII) runs 9-state IMM + 16-track GNN | High | `R3-D/E` | E |
| 10 | Universal NCTR (`HRR`/`JEM`) on all radars/targets | High | `R2-D` | D |
| 11 | Mandatory 2D Az+El monopulse & circular pencil beam on all radars | High | `R3-D/E` | D, E |
| 12 | Full-sphere RWR ignoring emitter beam & receiver blind cones | High | `R2-D` | D |
| 13 | Perfect own-ship INS/attitude/velocity/clock on all platforms | High | `R3-D/E` | D, E, X |
| 14 | Global modern `DefaultFrontEndConfig` / `DefaultCcmConfig` | Medium | `R3-D/E` | D, X |
| 15 | EW pod 360° steering, no look-through, hardcoded 0.5 s drop | Medium | `R3-D/E` | D |
| 16 | Unlimited chaff & weapon stores (no magazine/pylon state) | Medium | `R3-X` | X |
| 17 | Infinite hydraulic hinge-moment authority on all aircraft | High | `R3-B` | B |
| 18 | Hardcoded tricycle gear only (no taildraggers/steering/diff-brake) | High | `R3-B` | B |
| 19 | Perfect ADC/gyro/accelerometer & gear bumps in FBW G-loop | Medium | `R3-B` | B |
| 20 | Rigid binary SAS vs. full FBW (no CAS/stick-pusher/landing laws) | Medium | `R3-B` | B |
| 21 | Omniscient faction/owner IFF in proximity fuzes | High | `R2-X` | X |
| 22 | SARH `EntityHandle` lock-in (immune to chaff/decoy seduction) | High | `R1-E` | E |
| 23 | SARH closing-speed leaks illuminator/missile truth velocity & `u1`/`u2` | High | `R2-E` | E |
| 24 | RWR/ESM receives exact `EntityHandle` & noiseless RF/PRF/mode | High | `R2-D` | D |
| 25 | Radar matches DRFM/HOJ via `e.Emitter == t.Target` (breaks escort) | High | `R2-D` | D |
| 26 | CCM gates inspect internal jammer `RfDeceptionParams` directly | High | `R2-D` | D |
| 27 | HOJ strobes emit noiseless ground-truth bearing | High | `R1-D` | D |
| 28 | Omniscient CPA-waiting proximity fuze | High | `R3-C` | C |
| 29 | Omniscient ground-truth DLZ baking (no seeker/datalink/battery) | High | `R3-C` | C |
| 30 | SLC cancels mainlobe self-screening jamming (20–30 dB error) | High | `R1-D` | D |
| 31 | No FOR/gimbal limits on MSA STT/SAM or ESA dwells (180° rearward) | High | `R1-D` | D |
| 32 | LPRF blind speeds on `NonCoherent` radars; CW gain = 1; folding | High | `R1-D` / `R4` | D |
| 33 | Noise jammer ignores beam direction, overlap ratio, & chaff loss | High | `R1-D` | D |
| 34 | SARH fixed nose `+X` gain, ignores DRFM, skips jammer LOS/chaff | High | `R1-E` / `R2-E` | E |
| 35 | Chaff in-cell ignores dipole resonance, interior chords, CPI spread | High | `R1-D` | D |
| 36 | Look-down clutter triggers on `losUnit.Z < -1e-4` without ground hit | High | `R1-D` | D |
| 37 | Tracker Doppler ignores `sensorCenterFreqHz` (5–20% velocity bias) | Medium | `R1-E` | E |
| 38 | Dead `FrequencyAgility`/`PriJitter`; unused polarization; ESA beamwidth | Medium | `R3-D/E` | D |
| 39 | Warhead omits `V_frag` & blast; aspect-independent sphere target | High | `R1-C` / `R3-C` | C |
| 40 | Control allocation dilutes fins when `TvcMaxRad == 0`; unguided lift | High | `R1-C` | C |
| 41 | Atmosphere density/pressure/temp freeze constant above 20 km | High | `R1-A` | A |
| 42 | No structural limits, gear-up terrain collision, rolling friction, G-LOC | High | `R3-B` | B |
| 43 | Scalar `+X` thrust; throttle-linear fuel (no TSFC/AB/idle/prop torque) | High | `R3-B` | B |
| 44 | Station/table aero gaps (downwash, dihedral, flaps, table ground effect) | High | `R3-B` | B |
| 45 | 4/3 RF Earth radius hardcoded for all `PlanarTerrainService.RaycastLos` | Medium | `R1-A` | A |
| 46 | Chaff & flares forced into identical rectangular burn/bloom model | Medium | `R4` | C |

---

## 7. Standard Verification Gate (Every Wave / Slice)

Every completed slice or parallel wave merge must pass before Moldarium independent review:
1. `dotnet format --verify-no-changes --no-restore`
2. `dotnet build -c Release -m:1 -nodeReuse:false` (0 warnings / 0 errors)
3. `dotnet test -c Release --no-build` (all tests pass; `0 B` / `0 Gen-0` warmed allocation gates intact)
4. `dotnet test -c Release -p:SimInvariants=true -m:1 -nodeReuse:false`
5. `dotnet run --project SimCli -c Release --no-build -- verify-configs configs/` (and `configs/reference/`)
