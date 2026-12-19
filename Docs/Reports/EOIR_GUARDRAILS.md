---
title: "Phase 4 EO/IR and multi-sensor fusion adversarial guardrails"
status: design-note
last_verified: "2026-12-19"
sources:
  - "EOIR_SPECIF_01.md"
  - "EOIR_SPECIF_02.md"
  - "EOIR_SPECIF_03.md"
  - "../CONTRACTS.md"
---

# EOIR_GUARDRAILS.md — Phase 4 Adversarial Realism Audit & Implementation Guardrails

This audit stress-tests `EOIR_SPECIF_01.md`, `EOIR_SPECIF_02.md`, and `EOIR_SPECIF_03.md` against the six Phase 3 failure classes before Phase 4 contracts are frozen for **Skydwell** (deterministic, zero-allocation CPU C# .NET 8, 60–120 Hz).

| Phase 3 Failure Class | Direct Phase 4 EO/IR & Fusion Analogue | Primary Enforcement Layer |
| --- | --- | --- |
| **1. Implicit modern-avionics assumptions** | Giving Gen 1–2 IR missiles range/`t_go`/gravity-comp/LOAL/HOBS; universal 360°×180° IRST/MAWS/DIRCM; WWII voice GCI injecting 9-state IMM tracks | Era-capability descriptors + compile-time/init validation gates |
| **2. Ground-truth & `EntityHandle` leaks** | Seekers/IRCCM/`IIirRasterizer` inspecting `EntityHandle`, `IsFlare`, `FlareKind`, `AfterburnerOn`, or internal DIRCM params; cross-ship triangulation matching by `EntityHandle` | Blind physical-observable structs (`OpticalSample`, `BearingStrobe`) stripping all entity IDs |
| **3. Missing geometry / masks / link terms** | Optical LOS inheriting 4/3-Earth RF radius; IRST/DIRCM seeing through fuselage; `los.Z < 0` look-down heuristic; skipping clouds on flares/DIRCM/LWR | Shared `OpticalPathIntegrator` ($R_\oplus = 6371\text{ km}$) + mandatory body-frame FOR masks |
| **4. Countermeasure / signal-processing bugs** | Instant zero-velocity flares; wrong-band DIRCM jamming LWIR/SWIR seekers; UV-C MAWS seeing coasting missiles; double-counting flares in point + IIR paths | Band-matched radiometry, ballistic flare ODE, explicit UV-C vs. near-UV vs. IR separation |
| **5. Fake 3D reconstruction & naive fusion** | Injecting nominal 500 m / 20 km range for bearing-only IRST/MAWS into 3D IMM; naive Kalman track-to-track fusion collapsing covariance; stale datalink pulls | Separate 4-state `BearingOnlyTrack`, Fast CI with contributor bitmask, forward-propagated OOSM |
| **6. Synthetic knob bloat** | Replacing reticle/two-color/IIR physics with `FlareRejectProbability` or `DircmSuccessRate` RNG rolls on ground truth | Zero-knob physical observables; failure modes emerge from irradiance, geometry, and bandwidth |

---

## Part 1 — Phase 4 Precautions, DOs, and DO-NOTs (Implementer & Reviewer Checklist)

### 1.1 Radiometry, Signatures & Environment (`SimCore.EoIr.Radiometry`)

#### R-01: Zero Ground-Truth Signature Leakage

* **DO-NOT (Failure Class 2):** Pass `EntityHandle`, `EntityKind`, `IsFlare`, `FlareKind`, `AfterburnerOn`, `Faction`, or `TargetVelocityTruth` into any radiometric evaluator, seeker, IRCCM classifier, or `IIirRasterizer` input buffer.
* **DO:** Emit every radiant object (airframe components, exhaust plumes, rocket plumes, flares, ground fires, solar disk) into a flat, pre-allocated `Span<RadiantPrimitive>` containing **only** world position/velocity (for projection and aspect geometry), projected geometry, and band-integrated radiant intensities $I_b$ ($\text{W/sr}$) across fixed discrete bands (`UVC`, `NearUV`, `SWIR`, `MWIR_Cont`, `MWIR_Plume`, `LWIR`).
* **Adversarial Acceptance Test (`Radiometry_NoEntityIdentityLeak_Test`):** Replace a fighter's `ThermalSource` descriptor with an MTV flare's radiant intensity vector and ballistic trajectory (keeping its `EntityKind = Aircraft`). Assert that Gen 1, Gen 2, Gen 3, and Gen 4 seekers produce **bit-identical** tracking/rejection decisions as when the same radiant signature has `EntityKind = Flare`.

#### R-02: Symmetric Path Extinction Across Every Optical Link

* **DO-NOT (Failure Class 3 & 4):** Apply atmospheric transmittance $\tau(\lambda, R, h)$ and 3D cloud LWC extinction $\beta_{\text{cloud}}$ only to target-to-seeker paths while omitting them on flare-to-seeker, sun-to-seeker, DIRCM-to-seeker, LRF-to-target (two-way $\tau^2$), or LWR links.
* **DO:** Route **all** EO/IR/laser propagation queries through a single deterministic, zero-allocation `OpticalPathIntegrator.Evaluate(in Vec3d from, in Vec3d to, OpticalBandMask bands)` that enforces geometric horizon, terrain LOS, altitude-stratified Beer–Lambert molecular/aerosol extinction, and 3D cloud LWC ray marching identically for targets, decoys, background, sun, and lasers.
* **Adversarial Acceptance Test (`Optics_SymmetricCloudOcclusion_Test`):** Place a cumulus cloud wall ($\text{LWC} = 1.0\text{ g/m}^3$, thickness $500\text{ m}$, $\tau_{\text{MWIR}} \lt 10^{-6}$) between a target+DIRCM platform and a seeker, and separately between a flare and a seeker. Assert that target signal, flare signal, DIRCM jamming irradiance, and LWR detection all drop below noise floor (`SNR < 1.0`) simultaneously.

#### R-03: Geometric Earth Horizon vs. 4/3-Earth RF Refraction

* **DO-NOT (Failure Class 3):** Reuse the Phase 3 radar `LineOfSight.HasRfHorizon(...)` helper ($R_e = \frac{4}{3} R_\oplus \approx 8495\text{ km}$) for IRST, optical seekers, MAWS, LWR, or visual/laser links.
* **DO:** Enforce geometric spherical Earth radius $R_\oplus = 6371.0\text{ km}$ (or at most standard optical refraction factor $k_{\text{opt}} \le 1.07$, explicitly documented and never $1.333$) in `OpticalPathIntegrator`. Maintain a hard API split: `HorizonModel.RfFourThirds` vs. `HorizonModel.OpticalGeometric`.
* **Adversarial Acceptance Test (`Horizon_OpticalVsRfSeparation_Test`):** Place an emitter at $h_1 = 100\text{ m}$ and receiver at $h_2 = 1000\text{ m}$ at ground range $R = 160\text{ km}$ (geometric horizon $d_{\text{opt}} \approx 148.5\text{ km}$; 4/3-RF horizon $d_{\text{RF}} \approx 171.5\text{ km}$). Assert X-band radar/RWR has unobstructed horizon LOS while IRST/MAWS/LWR returns `OccludedByHorizon`.

#### R-04: Background Contrast Sign & True Ray-Ground Intersection

* **DO-NOT (Failure Class 3 & 4):** Trigger look-down clutter whenever `los.Z < 0` (which falsely fires when looking slightly below local horizontal at high altitude into clear sky above the horizon), or clamp contrast irradiance with `Math.Max(0, I_tgt - L_bg * A_tgt)` (which destroys negative-contrast dark-silhouette tracking against warm desert/sunlit clouds).
* **DO:** Compute the actual ray termination behind the target (clear sky zenith-angle profile vs. sunlit cloud deck vs. terrain intersection point) to obtain background radiance at the target plane $L_{\text{bg@R}}$. Preserve **signed** contrast irradiance $\Delta E = \tau_R (I_{\text{tgt}} - L_{\text{bg@R}} A_{\text{proj}}) / R^2$, allowing imaging/IRST/near-UV sensors to detect $|\Delta E|$ while point-source positive-contrast legacy seekers respond according to their polarity/AC-coupling physics.
* **Adversarial Acceptance Test (`Background_LookDownGeometryAndNegativeContrast_Test`):** (a) Aircraft A at $12\text{ km}$ observes Aircraft B at $10\text{ km}$ ($R = 60\text{ km}$, slight negative pitch, ray clears Earth limb by $4\text{ km}$): assert sky background, **not** terrain clutter. (b) Cold gliding airframe ($T_{\text{skin}} = 260\text{ K}$) over hot sunlit terrain ($T_{\text{gnd}} = 325\text{ K}$) in LWIR: assert $\Delta E \lt 0$ and Gen 4 IIR / LWIR IRST retains track on negative contrast.

#### R-05: Airframe Self-Occlusion & Nozzle vs. Plume Aspect Split

* **DO-NOT (Failure Class 3):** Model aircraft IR signature as an isotropic point source or a pure $\cos\theta$ sphere where the hot metal nozzle leaks through the forward fuselage at beam/head-on aspects, or conversely hide the exhaust plume completely outside the rear hemisphere.
* **DO:** Decompose every aircraft into distinct aspect-masked emitters: (1) recessed hot tailpipe/nozzle with hard cavity cutoff angle $\theta_{\max}$ plus fuselage/tail masking, (2) spatially extended exhaust plume visible across beam and forward-quarter aspects (partially occluded only when the fuselage body intersects the LOS to the plume core), (3) aerodynamic skin heating $T_{\text{skin}}(M, h)$, and (4) non-LO compressor face glint in narrow head-on intake cones.
* **Adversarial Acceptance Test (`Signature_AspectMaskingAndMachHeating_Test`):** Sweep aspect angle $0^\circ$ (tail) to $180^\circ$ (nose) for a subsonic mil-power turbofan: assert nozzle contribution drops to exact `0.0 W/sr` beyond $\theta_{\max}$, leaving only plume + skin. Increase speed to Mach 2.2 at idle throttle head-on: assert LWIR/MWIR skin signature rises by $\gt 10\times$ and exceeds mil-power subsonic head-on signature.

#### R-06: Single-Source Scene Consistency (No Flare Double-Counting)

* **DO-NOT (Failure Class 4):** Evaluate flares as standalone point-source attractors in one code path while *also* baking flare energy into an ambient clutter/background term or injecting a separate "flare bias angle" into the IIR tracker.
* **DO:** Maintain one authoritative `EoIrSceneFrame` per sensor evaluation tick. Every flare entity exists exactly once as a `RadiantPrimitive`. Gen 1–3 seekers integrate over all primitives in their reticle FOV; Gen 4 IIR seekers rasterize that exact same primitive list into their $64 \times 64$ focal plane.
* **Adversarial Acceptance Test (`Scene_NoFlareDoubleCount_Test`):** Verify energy conservation: total in-band irradiance summed across the unclipped $64 \times 64$ IIR rasterizer equals the point-source sum $\sum_k E_k$ within $1\%$ for a scene containing 1 aircraft + 4 flares.

---

### 1.2 Gen 1–4 IR Seekers, IRCCM & Cryo/Gimbal Mechanics (`SimCore.EoIr.Seekers`)

#### S-01: Blind Radiometric Seeker Contract

* **DO-NOT (Failure Class 2):** Allow seeker tracking or IRCCM logic to store a locked `EntityHandle` and query its position every tick, or check `if (primitive.IsFlare && seeker.HasIrccm)` to discard decoys.
* **DO:** A locked seeker stores **only** internal state: gimbal orientation $(\psi_g, \theta_g)$, gimbal angular rate $(\dot{\psi}_g, \dot{\theta}_g)$, tracked signal envelope $E_{\text{track}}$, dual-band reference ratio (Gen 3), or $64 \times 64$ correlation template (Gen 4). Every tick, the seeker queries the scene strictly within its instantaneous FOV cone around $(\psi_g, \theta_g)$ and computes tracking error solely from received band irradiance / pixel intensities.
* **Adversarial Acceptance Test (`Seeker_BlindToEntityHandle_Test`):** Mid-flight, swap the `EntityHandle` IDs of the target aircraft and an identical-signature wingman passing through the seeker's FOV, or spawn an untagged `RadiantPrimitive` matching an MTV flare. Assert the seeker tracks purely by radiometric/kinematic continuity and never snaps back to the original `EntityHandle` after breaking lock onto a stronger in-FOV source.

#### S-02: Strict Era-Capability Gating (No Retroactive Modern Avionics)

* **DO-NOT (Failure Class 1):** Provide `RangeToTarget`, `TimeToGo`, vertical-gyro gravity compensation, INS midcourse guidance, LOAL uncaging, or HOBS ($> 40^\circ$) cueing to Gen 1 or early Gen 2 IR missiles (e.g., AIM-9B, R-3S, AIM-9D).
* **DO:** Gate missile guidance and seeker sub-features strictly via an explicit `IrMissileEraProfile` bitmask verified at scenario load:
* **Gen 1:** Uncooled PbS SWIR only, LOBL-only (caged boresight pre-launch for AIM-9B/R-3S), gimbal limit $\le 28^\circ$, slew rate $\le 15^\circ/\text{s}$, pure pursuit or analog angle-rate PN (`a_cmd = N * V_nom * lambda_dot` with fixed nominal closing speed, zero range, zero `t_go`, zero gravity bias, zero INS).
* **Gen 2:** Cooled InSb MWIR, LOBL-only (SEAM/radar-slaved uncage up to $\sim 30^\circ\text{–}40^\circ$), gimbal $\le 40^\circ$, kinematic IRCCM only, no datalink/LOAL.
* **Gen 3:** Dual-band spectral IRCCM, HMS/radar off-boresight cueing ($\sim 45^\circ\text{–}60^\circ$), optional simple INS/lead-bias on late Gen 3.
* **Gen 4:** $64 \times 64$ IIR FPA, HOBS ($75^\circ\text{–}90^\circ$), INS + optional 1-way/2-way datalink LOAL.


* **Adversarial Acceptance Test (`Seeker_EraBoundaryEnforcement_Test`):** Launch an AIM-9B (Gen 1) against: (a) a head-on subsonic mil-power fighter at $2.5\text{ km}$ — assert no LOBL tone/lock; (b) a tail-aspect target at $2\text{ km}$ that pops 1 MTV flare — assert seeker seduction rate $\ge 90\%$ when flare enters IFOV; (c) a climbing target — assert missile exhibits gravity sag (zero vertical-gyro compensation). Attempt LOAL launch of Gen 1–2 missile — assert guidance fails to acquire after launch unless target accidentally crosses boresight.

#### S-03: Physical Signal Processing Over Synthetic Decoy Roll Knobs

* **DO-NOT (Failure Class 6):** Implement IRCCM or DIRCM as `if (rng.NextDouble() < missile.IrccmRejectChance)` or `if (target.HasDircm) seeker.AddRandomNoise(5.0 deg)`.
* **DO:** Derive every countermeasure outcome from measurable signal-domain triggers:
* **Gen 1:** Reticle AM irradiance centroid pull.
* **Gen 2:** Brightness-step threshold ($\Delta E / E_{\text{track}} \gt \eta_{\text{jump}}$) + angular-jump gate triggering timed coast-and-memory, vulnerable to reticle-frequency lamp modulation.
* **Gen 3:** Spectral ratio gate $R = E_{\text{MWIR}} / E_{\text{SWIR}}$ (or near-UV negative-contrast gate for Stinger POST).
* **Gen 4:** Spatial connected-component / SAD-NCC correlation on the $64 \times 64$ FPA frame + saturation blooming under in-band laser DIRCM.


* **Adversarial Acceptance Test (`Irccm_PhysicalGeometrySensitivity_Test`):** Fire a Gen 2 missile at a non-maneuvering target that drops a single MTV flare along the LOS vector (zero angular separation, slow pyrophoric rise): assert higher seduction than when the target executes a $5\text{ G}$ orthogonal break turn while dropping a fast-rising MTV flare—proving kinematics and radiometry, not a flat probability knob, drive rejection.

#### S-04: Deterministic Zero-Allocation CPU `IIirRasterizer` Contract

* **DO-NOT (Failure Class 4 & 6):** Rely on GPU shaders, non-deterministic parallel float reductions, `new float[4096]` per tick, or point-sampled pixel centers that make sub-pixel targets pop in and out of existence.
* **DO:** Implement `IIirRasterizer` strictly on CPU using pre-allocated scratch buffers (or `stackalloc`), deterministic primitive sort order (sorted by range $z$ with deterministic tie-breaker), energy-conserving $2 \times 2$ bilinear splatting for sub-pixel objects, deterministic top-left scanline rasterization with Z-buffer for resolved solid primitives, additive Z-tested blending for plumes/flares, fixed separable $3 \times 3$ PSF blur, deterministic seeded PRNG sensor noise, and well-capacity saturation + row/column blooming.
* **Adversarial Acceptance Test (`IirRasterizer_DeterminismAndZeroAlloc_Test`):** Run two 10-second closed-loop Gen 4 IIR engagements with identical seed on `GC.GetAllocatedBytesForCurrentThread()` instrumentation: assert **0 bytes allocated** during the tick loop and **bit-identical** final missile position, FPA frame checksum, and track centroid across both runs. Sweep a sub-pixel target across pixel boundaries at $0.1\text{ px}$ steps and assert integrated frame energy varies by less than $0.5\%$.

#### S-05: Physical Gimbal FOR, Slew-Rate Limits & Cryo-Coolant Lifecycle

* **DO-NOT (Failure Class 1 & 3):** Allow infinite gimbal slew rates (instantaneous tracking through a $90^\circ/\text{s}$ crossing pass), tracking past mechanical gimbal stops, or infinite pre-launch uncaged cooling on finite-bottle Cold War seekers.
* **DO:** Clamp gimbal angle to $\theta_{\text{gimbal,max}}$ and angular velocity to $\dot{\theta}_{\max}$ per tick; break lock if the tracked centroid exits the seeker IFOV due to slew saturation or gimbal stop hit. Decrement finite rail/onboard cryo-coolant timers whenever a Gen 2–3 seeker is powered/uncaged, degrading $D^*$ to uncooled levels upon depletion.
* **Adversarial Acceptance Test (`Seeker_GimbalSlewAndCoolantBreakLock_Test`):** Fly a target past a Gen 1 seeker ($\dot{\theta}_{\max} = 12^\circ/\text{s}$) at $150\text{ m}$ lateral offset and $300\text{ m/s}$ (peak LOS rate $\approx 115^\circ/\text{s}$): assert gimbal lags behind LOS and breaks lock cleanly. Exhaust a finite argon coolant bottle on a Gen 2 rail seeker and assert detection range collapses by $\gt 75\%$.

#### S-06: Neutral Proximity / Optical Fuze (No Omniscient IFF)

* **DO-NOT (Failure Class 2):** Skip friendly aircraft, wingmen, or solid decoys inside proximity/optical laser fuze detonation logic (`if (entity.Faction == missile.Faction) continue;`).
* **DO:** Evaluate laser/optical/RF proximity fuzes purely on physical range/geometry/optical-return threshold after arming delay $t_{\text{arm}}$. Friendly aircraft crossing the fuze cone trigger detonation identically to hostiles.
* **Adversarial Acceptance Test (`Fuze_NoFriendlyIffBypass_Test`):** Fly a friendly aircraft directly through the active optical proximity fuze cone of a launched IR missile after $t_{\text{arm}}$: assert the missile detonates.

---

### 1.3 Flares & DIRCM Countermeasures (`SimCore.EoIr.Countermeasures`)

#### C-01: Ballistic Independence & Mass-Burn Deceleration of Flares

* **DO-NOT (Failure Class 4):** Spawn flares with zero initial velocity, keep them glued to a fixed offset behind the aircraft, or give them constant deceleration independent of altitude air density $\rho(h)$ and burning mass $m(t)$.
* **DO:** Initialize each flare with $\mathbf{v}_{\text{flare}}(0) = \mathbf{v}_{\text{ac}} + \mathbf{v}_{\text{eject}}$ (rotated by dispenser mounting angle), then integrate 3-DOF ballistic motion under gravity and wind-relative quadratic drag $\mathbf{a}_D = -\frac{\rho(h) C_D A}{2 m(t)} \|\mathbf{v}_{\text{rel}}\| \mathbf{v}_{\text{rel}}$ (plus thrust term $\mathbf{T}(t)/m(t)$ strictly for kinematic/thruster flares).
* **Adversarial Acceptance Test (`Flare_BallisticSeparationVsAltitude_Test`):** Dispense identical MTV flares at Mach 0.9 at $500\text{ m}$ MSL vs. $11{,}000\text{ m}$ MSL: assert sea-level flare decelerates $\sim 3.5\times$ faster than high-altitude flare and separates rapidly aft/downward relative to the aircraft.

#### C-02: Spectral & Burn-Curve Physics Distinguish Flare Classes

* **DO-NOT (Failure Class 2 & 6):** Give `FlareKind.Spectral` a hardcoded boolean `DefeatsGen3 = true`.
* **DO:** Parameterize every flare solely by its physical burn profile: ignition rise time $\tau_{\text{rise}}$, burn duration $t_{\text{burn}}$, blackbody/graybody temperature $T_{\text{flare}}(t)$ or per-band spectral emissivity multipliers $\varepsilon_b$, and thrust profile $T(t)$. MTV (~2100 K) naturally yields low $E_{\text{MWIR}}/E_{\text{SWIR}} \approx 0.4\text{–}0.7$ and bright near-UV; pyrophoric/spectral (~1000–1250 K) naturally yields plume-like $E_{\text{MWIR}}/E_{\text{SWIR}} \approx 2.5\text{–}5.0$ with lower total intensity and slower rise time.
* **Adversarial Acceptance Test (`Flare_SpectralRatioEmergence_Test`):** Fire a Gen 3 dual-band seeker at a target dispensing (a) MTV flares and (b) spectral flares at identical ejection trajectories: assert MTV flares are rejected via $R \lt R_{\text{thresh}}$ while spectral flares pass the ratio gate and pull the track when spatially overlapping the target.

#### C-03: Full Closed-Loop DIRCM Physical Chain

* **DO-NOT (Failure Class 1, 3, & 6):** Model DIRCM as an instantaneous 360° sphere that automatically degrades all incoming IR missiles once launched.
* **DO:** Require the complete physical kill-chain for DIRCM engagement:
1. **Cueing:** Platform MAWS must first detect and confirm the missile track (subject to UV-C burnout blindness or IR confirmation delay).
2. **Turret Geometry & Capacity:** Missile bearing must lie inside an available DIRCM turret's body-frame FOR (masked by fuselage/wings), turret must slew at finite rate $\dot{\theta}_{\text{turret}}$ to point within tracking jitter $\sigma_{\text{track}}$, and each turret can engage only **one** missile at a time (or time-slice with degraded duty cycle).
3. **Path & Band Match:** Beam undergoes `OpticalPathIntegrator` extinction (clouds block DIRCM!). Jamming energy only affects seekers whose spectral passband overlaps the DIRCM laser/lamp wavelength.
4. **Dome & Seeker Response:** Apply seeker dome off-boresight attenuation and feed physical $E_{\text{jam}}(t)$ into the seeker's actual reticle demodulator (lamp modulation) or $64 \times 64$ FPA saturation/bloom pipeline (laser DIRCM).


* **Adversarial Acceptance Test (`Dircm_FullKillChainAndBandMismatch_Test`):** Verify four separate failure modes: (a) missile approaches from turret blind zone (e.g., directly above a ventral-only turret) → zero jamming; (b) 2 missiles arrive simultaneously from opposite hemispheres against 1 turret → second missile unjammed; (c) MWIR-only laser DIRCM fires at a Gen 1 SWIR or LWIR-only seeker → zero in-band jamming; (d) UV-C-cued DIRCM loses cue after missile motor burnout → turret drops track unless equipped with an onboard IR fine-track camera that already achieved handoff prior to burnout.

#### C-04: Countermeasure Self-Clutter & Friendly Interference

* **DO-NOT (Failure Class 2):** Exempt own-ship or wingman optical sensors from seeing friendly flares.
* **DO:** Flares enter the global `EoIrSceneFrame` neutrally. Heavy flare salvos inside a friendly IRST or IR MAWS FOV generate real bright transients/clutter; launching a friendly IR missile through a flare cloud exposes it to seduction identically to a hostile missile.
* **Adversarial Acceptance Test (`Flare_FriendlySeekerAndMawsClutter_Test`):** Launch a Gen 1–2 missile immediately behind a wingman dispensing MTV flares inside the seeker IFOV: assert the friendly missile can be seduced by the friendly flares.

---

### 1.4 Passive Warning & Search Sensors: IRST, MAWS & LWR (`SimCore.EoIr.Sensors`)

#### P-01: Body-Frame Field-of-Regard & Airframe Masking

* **DO-NOT (Failure Class 1 & 3):** Give nose-mounted IRST, podded FLIR/IRST, or partial-array MAWS/LWR full $360^\circ \times 180^\circ$ spherical coverage.
* **DO:** Transform every candidate LOS vector into sensor mounting body coordinates and test against explicit azimuth/elevation FOR bounds plus airframe occlusion zones (e.g., nose IRST $\pm 60^\circ\text{ Az}$, $+60^\circ / -15^\circ\text{ El}$; ventral targeting pod masked above the wing plane; 4-sensor MAWS blind cones at zenith/nadir unless 6-aperture spherical DAS).
* **Adversarial Acceptance Test (`Sensors_AirframeForMasking_Test`):** Place a burning rocket motor directly behind an aircraft with only a nose-mounted IRST (no aft MAWS): assert zero IRST detection. Place a missile directly overhead of a 4-aperture horizontal-belt MAWS ($\pm 45^\circ\text{ El}$): assert blind-cone miss.

#### P-02: UV-C MAWS Burnout Blindness vs. IR MAWS Confirmation Delay

* **DO-NOT (Failure Class 1 & 4):** Let a UV-C MAWS (AN/AAR-47/54/57 class) continue tracking a coasting missile after rocket motor burnout, or give an IR/Imaging MAWS (AN/AAQ-37 DAS class) zero false-alarm/confirmation latency.
* **DO:**
* **UV-C MAWS:** Queries strictly the `UVC` (`0.25–0.28 µm`) band. When rocket motor thrust drops to zero (burnout), `UVC` plume emission collapses to $\approx 0\text{ W/sr}$ within $\sim 0.1\text{ s}$; UV-C MAWS loses detection immediately.
* **IR MAWS:** Queries `MWIR`/`LWIR` (seeing aerodynamic skin heating of coasting missiles), but enforces a $K$-of-$N$ kinematic confirmation window ($1.0\text{–}2.5\text{ s}$) and elevated background noise floor over sunlit terrain/clouds.


* **Adversarial Acceptance Test (`Maws_UvcBurnoutBlindnessVsIrMaws_Test`):** Launch a medium-range AAM ($t_{\text{burn}} = 6\text{ s}$, total flight $18\text{ s}$) at a target equipped with (a) UV-C MAWS and (b) IR MAWS. Assert UV-C MAWS detects during $t \in [0.5, 6.0]\text{ s}$ and drops to `NoDetection` by $t = 6.3\text{ s}$, while IR MAWS declares track after confirmation delay and retains track through coasting ($t = 7\text{–}17\text{ s}$) provided Mach skin heating exceeds background clutter threshold.

#### P-03: Strictly Bearing-Only Passive Measurements & Active LRF Coupling

* **DO-NOT (Failure Class 2 & 5):** Populate `RangeMeters` on an IRST, MAWS, or LWR measurement using ground-truth distance (even with noise added!) unless an active Laser Rangefinder (LRF) was explicitly fired.
* **DO:** Set `MeasurementMask = Azimuth | Elevation` (or `Azimuth` only for 1D sensors) on all passive EO/IR measurements, setting `RangeM = 0.0` (never `NaN` or `Infinity`, per Skydwell's locked finite-only `DetectionMeasurement` contract in `SimCore/RfContracts.cs` and `Docs/CONTRACTS.md`) and `HasValidRange = false`. Range from an IRST+LRF pod requires firing an explicit laser pulse (bounded by max LRF range, atmospheric/cloud two-way extinction $\tau^2$, and PRF), which simultaneously illuminates any LWR on the target!
* **Adversarial Acceptance Test (`Irst_BearingOnlyAndLrfEmissionCoupling_Test`):** Track a target with IRST in passive-only mode: assert `MeasurementMask` excludes `Range` and target's LWR receives zero alerts. Enable IRST LRF ranging within optical range: assert range measurement populates **and** target's LWR registers a laser illumination alert on the exact same tick (subject to LWR FOR and clouds).

#### P-04: LWR Physical Beam Geometry & Wavelength/PRF Filtering

* **DO-NOT (Failure Class 2 & 3):** Trigger LWR alerts simply because a hostile unit set `LaserTargetHandle == myHandle`.
* **DO:** Test physical beam geometry: direct mainlobe hit occurs when target aperture falls within beam divergence cone $\theta_{\text{beam}}$ (typically $0.2\text{–}2.0\text{ mrad}$), and weak aerosol-scatter spillover occurs only at close angular miss distance weighted by local aerosol scattering $\beta_{\text{aer}}$ and receiver sensitivity. Require wavelength match (e.g., $1.064\,\mu\text{m}$ vs. $1.54\,\mu\text{m}$ vs. $10.6\,\mu\text{m}$ CO2) and unobstructed `OpticalPathIntegrator` path.
* **Adversarial Acceptance Test (`Lwr_BeamGeometryAndWavelengthMismatch_Test`):** Point a $10.6\,\mu\text{m}$ laser directly at an aircraft whose LWR covers only $0.8\text{–}1.6\,\mu\text{m}$: assert zero alert. Point a $1.064\,\mu\text{m}$ designator $5^\circ$ off-axis from a target in clear air at $10\text{ km}$: assert zero direct or spillover alert.

---

### 1.5 Multi-Sensor Fusion, Triangulation & Datalinks (`SimCore.Tracking` & `SimCore.Datalink`)

#### F-01: Strict Bearing-Only Track Separation (No Fake 3D Range Injection)

* **DO-NOT (Failure Class 5):** Initialize a 9-state 3D Cartesian IMM track from a single bearing-only IRST/MAWS/RWR strobe by plugging in an arbitrary nominal range (e.g., `500 m` or `20 km`) with large $\sigma_R$. Nonlinear EKF Jacobian linearization around a wrong range point causes rapid covariance collapse and false range convergence.
* **DO:** Maintain bearing-only tracks in a dedicated, fixed-slot `BearingOnlyTrack` pool (4-state angular filter $[\text{az}, \text{el}, \dot{\text{az}}, \dot{\text{el}}]^T$ with $4 \times 4$ Joseph-form covariance). Promote to the 9-state 3D IMM **only** when a genuine range observable arrives (radar return, LRF return, valid multi-ship triangulation, or datalink 3D track).
* **Adversarial Acceptance Test (`Tracker_NoFakeRangeFromBearingOnly_Test`):** Feed 60 seconds of clean IRST bearing-only measurements of a crossing fighter at $35\text{ km}$ into `TrackerAndFusion` (no radar, no LRF, no wingman): assert track remains in `BearingOnly` state with `HasValidRange == false` and never produces a hallucinated 3D range estimate.

#### F-02: Zero Correlated-Noise Double-Counting & Rumor-Loop Prevention

* **DO-NOT (Failure Class 5):** Fuse two tracks (e.g., own-ship track + Link-16 surveillance track) via naive standard Kalman/information fusion $\mathbf{P}_f^{-1} = \mathbf{P}_1^{-1} + \mathbf{P}_2^{-1}$, or allow a ship to re-fuse its own broadcast track echoed back from a neighbor.
* **DO:** Use **Fast Covariance Intersection (CI)** ($\mathbf{P}_f^{-1} = \omega \mathbf{P}_1^{-1} + (1 - \omega)\mathbf{P}_2^{-1}$) for all track-to-track and datalink fusions. Attach a deterministic 64-bit `ContributorMask` (bit per network participant) to every fused track: refuse naive/CI fusion if the incoming datalink track's `ContributorMask` is already a subset of the local track's contributors from the same timestamp window.
* **Adversarial Acceptance Test (`Fusion_CiNoCovarianceCollapseAndNoEchoLoop_Test`):** Feed identical correlated datalink updates of a target every $1.0\text{ s}$ from two AWACS/wingmen sharing the same source track for 30 seconds: assert fused position variance $\operatorname{tr}(\mathbf{P}_{pp})$ never drops below the minimum single-source variance $\min(\operatorname{tr}(\mathbf{P}_{1,pp}), \operatorname{tr}(\mathbf{P}_{2,pp}))$ (proving zero double-counting collapse).

#### F-03: Blind Multi-Ship Triangulation & Ghost-Target Discipline

* **DO-NOT (Failure Class 2 & 5):** Match Ship A's IRST/RWR strobe to Ship B's strobe using `strobeA.TruthEntityHandle == strobeB.TruthEntityHandle`, or ignore $N^2$ ghost intersections when 2 ships observe 2 targets.
* **DO:** Associate strobes across ships strictly via physical compatibility: normalized 3D skew-line miss distance $d_\perp / \sigma_\perp$, crossing angle $\psi \in [5^\circ, 175^\circ]$, $\text{GDOP} \le \text{GDOP}_{\max}$, and observable metadata (RF carrier frequency/PRI for RWR, angular-rate consistency for IRST). When 2 coplanar ships observe 2 identical IRST targets, preserve ambiguity (emit low-confidence unconfirmed hypotheses or await 3rd sensor / radar cue) rather than magically picking the 2 true intersections.
* **Adversarial Acceptance Test (`Triangulation_CoplanarGhostAmbiguity_Test`):** Place 2 IRST-equipped fighters at $(0, -15\text{ km}, 8\text{ km})$ and $(0, +15\text{ km}, 8\text{ km})$ observing 2 identical fighters at $(40\text{ km}, \pm 5\text{ km}, 8\text{ km})$ (coplanar, identical signatures). Assert the triangulator identifies **4** geometrically valid intersections (2 real + 2 ghosts) and does **not** discard the 2 ghosts until either a 3rd non-collinear sensor observes them, altitude separation breaks epipolar degeneracy, or an active radar sweeps the candidates.

#### F-04: Zero-Spooky-Action Cross-Domain Cueing

* **DO-NOT (Failure Class 2):** When cueing a radar (`ApertureScheduler`) from a bearing-only IRST/RWR track, center the radar range gate on the target's truth distance or collapse the search volume tighter than the track's actual angular uncertainty.
* **DO:** Compute radar cue azimuth/elevation scan volume strictly from the fused track's $\pm 3\sigma_{\text{az}}$ and $\pm 3\sigma_{\text{el}}$ (clamped to radar beamwidth minimum). When `HasValidRange == false`, command a **full instrumented range sweep** (medium/high PRF search across the angular basket) rather than a narrow range-gated STT lock.
* **Adversarial Acceptance Test (`Cueing_UnknownRangeFullSweep_Test`):** Cue an active radar from a bearing-only IRST track with $\sigma_{\text{az}} = 0.2^\circ$ and unknown range: assert `ApertureScheduler` requests a narrow angular basket ($\sim \pm 0.6^\circ\text{–}1.5^\circ$) with `RangeGateMode = FullInstrumentedRange`, and fails to acquire if the target is beyond the radar's detection range for that search PRF.

#### F-05: Era-Gated Physical Datalinks & Zero-Rewind OOSM Latency

* **DO-NOT (Failure Class 1, 3, & 5):** Grant WWII/Cold War platforms Link-16 fighter meshes; bypass 4/3-Earth RF horizon, terrain LOS, or jamming on datalinks; fuse delayed datalink tracks at current tick without forward-propagation and maneuver covariance inflation; or rewind `SimWorld` to handle out-of-sequence packets.
* **DO:** Model every tactical link via a fixed-slot `DatalinkPacketRing` enforcing:
1. Era profile (WWII Voice GCI = quantized plot only, no fire-control fusion; Cold War Lazur-M/Link-4A = hub-and-spoke GCI/CIC command vectoring only; Link-16 = omni UHF TDMA; MADL/IFDL = directional Ku/X-band LPI within antenna FOR).
2. Physical RF link check at $t_{\text{tx}}$ (4/3-Earth horizon, terrain LOS, directional antenna gain, jamming $J/S$, and RWR/ESM intercept check for omni/in-lobe transmitters).
3. Zero-rewind OOSM fusion via forward state propagation $\mathbf{F}(\Delta t)$ + maneuver covariance inflation $\mathbf{Q}_{\text{man}}(\Delta t)$ before Fast CI.


* **Adversarial Acceptance Test (`Datalink_OosmManeuverInflationAndHorizonCutoff_Test`):** (a) Delay a Link-16 track by $\Delta t = 2.0\text{ s}$ while the target executes a $7\text{ G}$ turn and own-ship radar holds STT: assert forward-propagated OOSM covariance inflates properly so own-ship radar retains dominant weight ($\omega_{\text{own}} \gt 0.85$) and fused track does not pull backward. (b) Drop transmitter behind a mountain ridge: assert datalink packets cease immediately. (c) Verify a WWII fighter cannot establish a peer-to-peer tactical track mesh.

---

## Part 2 — Specific Corrections & Gaps in `EOIR_SPECIF_01.md`, `EOIR_SPECIF_02.md`, and `EOIR_SPECIF_03.md`

### 2.1 Corrections & Tightened Equations for `EOIR_SPECIF_01.md`

#### Patch 1.1 — Two-Component MWIR Atmospheric Transmittance (The $\text{CO}_2$ Red/Blue-Spike Trap)

**Gap in `EOIR_SPECIF_01.md`:** Applying a single band-averaged MWIR transmittance $\tau_{\text{MWIR}}(R, h)$ uniformly to both graybody sources (nozzle, skin, MTV flare) and selective $\text{CO}_2$ jet plumes (`4.3 µm`) dramatically overestimates low-altitude plume detection range. Hot exhaust $\text{CO}_2$ emits strongly in the `4.20–4.35 µm` core where cold atmospheric $\text{CO}_2$ has optical depth $\gg 1$ within the first $500\text{ m}$ at sea level; only the pressure-broadened "red spike" (`4.35–4.50 µm`) and "blue spike" (`4.15–4.20 µm`) survive to tactical ranges.

**Required Patch:** Split `MWIR` into two precomputed atmospheric transmission channels in `OpticalPathIntegrator`:

* **Continuum channel** (`MWIR_Cont` — nozzle metal, aerodynamic skin, MTV flares): standard Beer–Lambert exponential $\tau_{\text{cont}}(u) = \exp(-\beta_{\text{cont}} u)$.
* **Plume $\text{CO}_2$ channel** (`MWIR_Plume` — selective exhaust gas emission): two-term exponential sum representing rapid core self-absorption plus slower wing transmission:

$$\tau_{\text{plume}}(u_{\text{CO}_2}, u_{\text{H}_2\text{O}}) = \left[ w_{\text{core}} e^{-k_{\text{core}} u_{\text{CO}_2}} + (1 - w_{\text{core}}) e^{-k_{\text{wing}} u_{\text{CO}_2}} \right] \cdot e^{-k_{\text{H}_2\text{O}} u_{\text{H}_2\text{O}} - \tau_{\text{aer}}}$$



with representative sea-level equivalent constants $w_{\text{core}} \approx 0.65$, $k_{\text{core}} \approx 4.5\text{ km}^{-1}\cdot(\rho/\rho_0)$, $k_{\text{wing}} \approx 0.12\text{ km}^{-1}\cdot(\rho/\rho_0)$. At $10\text{ km}$ altitude ($\rho/\rho_0 \approx 0.34$), core absorption weakens and plume range extends dramatically—matching real-world high-altitude IRST performance.

#### Patch 1.2 — Exact Two-Layer Path Radiance vs. Contrast Radiance Separation

**Gap in `EOIR_SPECIF_01.md`:** Simply writing $\Delta E = (I_{\text{tgt}} - L_{\text{bg}} A_{\text{tgt}})\tau / R^2$ omits two critical effects: (1) which range plane $L_{\text{bg}}$ is evaluated at, and (2) how foreground atmospheric path radiance $L_{\text{path}}(0 \to R)$ raises the detector's shot-noise floor (BLIP) and saturation level in humid sea-level haze even though it cancels out of the *mean* contrast signal.

**Required Patch:** Enforce the exact two-layer radiative transfer split:

* Foreground path radiance from sensor to target ($0 \to R$): $L_{\text{path}}(0 \to R) = (1 - \tau_R) L_{\text{bb}}(T_{\text{atm,eff}})$ (plus solar scattering term in SWIR/near-UV).
* Background radiance evaluated at the target range plane $R$:

$$L_{\text{bg@R}} = \tau_{R \to R_{\text{bg}}} L_{\text{surface}} + (1 - \tau_{R \to R_{\text{bg}}}) L_{\text{bb}}(T_{\text{atm,far}})$$


* **Signed Contrast Irradiance (mean signal):**

$$\Delta E = \frac{\tau_R \left( I_{\text{tgt}} - L_{\text{bg@R}} A_{\text{proj}} \right)}{R^2}$$


* **Total Background Irradiance on Pixel (governs BLIP noise floor & FPA well fill):**

$$E_{\text{bg,pixel}} = \left[ \tau_R L_{\text{bg@R}} + L_{\text{path}}(0 \to R) \right] \Omega_{\text{IFOV}}$$



This guarantees humid tropical sea-level haze raises $E_{\text{bg,pixel}}$ (increasing $\text{NEI}_{\text{eff}}$) while keeping contrast physically accurate and signed.

#### Patch 1.3 — Recessed Nozzle Cavity Cutoff & Intake Compressor Face

**Gap in `EOIR_SPECIF_01.md`:** A plain $\cos^n\theta$ visibility function for the hot tailpipe leaks nonzero nozzle metal radiance out to $\theta = 89^\circ$ and omits the hot front compressor face on non-stealthy straight-duct jets (e.g., MiG-21, F-4, Su-27 without radar blockers).

**Required Patch:** Parameterize hot metal cavities with a hard geometric visibility cone $\theta_{\max}$ and body-frame elevation mask $M_{\text{body}}(\theta, \phi) \in [0, 1]$ (modeling tailplanes/ventral fins):


$$A_{\text{cav}}(\theta, \phi) = A_0 \cdot \max\!\left(0, \frac{\cos\theta - \cos\theta_{\max}}{1 - \cos\theta_{\max}}\right)^{\!p} \cdot M_{\text{body}}(\theta, \phi)$$

* Protruding Cold War turbojet nozzle: $\theta_{\max} \approx 88^\circ$, $p \approx 1.0$.
* Recessed/shrouded modern LO nozzle (e.g., F-22/F-35/B-2): $\theta_{\max} \approx 55^\circ\text{–}70^\circ$, $p \approx 1.5$, with strong ventral masking $M_{\text{body}} \to 0$ when viewed from below.
* Straight-duct compressor face (front aspect, $\theta_{\text{nose}} \lt 25^\circ$): $T_{\text{comp}} \approx 350\text{–}450\text{ K}$ ($\varepsilon \approx 0.6$); serpentine S-duct LO intake: `A_comp = 0`.

#### Patch 1.4 — Flare Mass-Burn ODE & Ignition Rise-Time Curve

**Gap in `EOIR_SPECIF_01.md`:** Treating flare deceleration as constant drag or intensity as a step function breaks Gen 2 rise-rate IRCCM and high-altitude vs. sea-level flare effectiveness.

**Required Patch:** Define every flare with a closed-form time-varying mass fraction $\mu(t) = \max(0.15, 1 - 0.85\, t / t_{\text{burn}})$ (accounting for unburned casing/ash mass) and smooth ignition/burnout envelope:


$$I_b(t) = I_{b,\text{peak}} \cdot \left(1 - e^{-t / \tau_{\text{rise}}}\right) \cdot \operatorname{smoothstep}\!\left(t_{\text{burn}},\, 0.85\, t_{\text{burn}},\, t\right)$$

$$\mathbf{a}_{\text{flare}}(t) = \mathbf{g} - \frac{\rho(h) C_D A_{\text{flare}}}{2\, m_0\, \mu(t)} \|\mathbf{v}_{\text{rel}}\| \mathbf{v}_{\text{rel}} + \frac{\mathbf{T}_{\text{thruster}}(t)}{m_0\, \mu(t)}$$

* **MTV:** $\tau_{\text{rise}} \approx 0.06\text{–}0.12\text{ s}$, $t_{\text{burn}} \approx 3.0\text{–}5.0\text{ s}$, $T \approx 2100\text{ K}$, $T_{\text{thruster}} = 0$.
* **Pyrophoric / Spectral:** $\tau_{\text{rise}} \approx 0.15\text{–}0.35\text{ s}$, $t_{\text{burn}} \approx 3.0\text{–}6.0\text{ s}$, $T_{\text{eff}} \approx 1050\text{–}1250\text{ K}$.
* **Kinematic / Thruster:** Sustains forward thrust $T_{\text{thruster}}$ balancing $\sim 60\text{–}90\%$ of aerodynamic drag for $1.5\text{–}3.0\text{ s}$ so it stays inside Gen 2 kinematic gates.

#### Patch 1.5 — DIRCM Beam-on-Dome Link Budget & Tracking Jitter Dropout

**Gap in `EOIR_SPECIF_01.md`:** Missing explicit Gaussian beam-pointing jitter loss and seeker dome off-boresight attenuation, without which laser DIRCM acts as a binary on/off switch at any range.

**Required Patch:** Compute DIRCM irradiance at the missile seeker aperture in band $b$:


$$E_{\text{jam},b} = \frac{P_{\text{laser},b}\, \tau_b(R, h)}{\frac{\pi}{4} (R\,\theta_{\text{div}})^2} \cdot \exp\!\left( -2 \frac{\delta\theta_{\text{jit}}^2}{\theta_{\text{div}}^2} \right) \cdot T_{\text{dome}}(\alpha_{\text{obs}}) \cdot \mathbb{1}_{\text{in-FOR}}$$


where $\delta\theta_{\text{jit}}$ is drawn from a deterministic correlated AR(1) pointing-jitter process ($\sigma_{\text{jit}} \approx 0.2\text{–}0.8\text{ mrad}$ depending on turret stabilization grade and own-ship G-load), $\theta_{\text{div}} \approx 1.0\text{–}3.0\text{ mrad}$, and $T_{\text{dome}}(\alpha_{\text{obs}}) = \cos^{1.5}(\alpha_{\text{obs}})$ drops off toward the seeker's dome rim.

#### Patch 1.6 — Specular Solar Glint on Water & Cloud Tops

**Gap in `EOIR_SPECIF_01.md`:** Direct solar disk exclusion was covered, but low-angle specular solar glint off ocean surfaces and flat stratus tops in SWIR/MWIR was omitted.

**Required Patch:** When a background ray hits water or a sunlit cloud deck at reflection half-angle $\gamma_{\text{spec}} = \arccos(\hat{\mathbf{h}} \cdot \hat{\mathbf{n}})$, add a compact Blinn-Phong glint radiance term:


$$L_{\text{glint},b} = \rho_{\text{spec},b}\, E_{\odot,b}\, \tau_{\text{sun}}\, \frac{m + 2}{2\pi} \cos^m(\gamma_{\text{spec}})$$


with roughness exponent $m \approx 40\text{–}150$ for sea states and $m \approx 8\text{–}20$ for cloud tops. This naturally creates low-altitude over-water clutter and false alarms for Gen 1–2 seekers and IR MAWS without raytracing.

---

### 2.2 Corrections & Tightened Equations for `EOIR_SPECIF_02.md`

#### Patch 2.1 — Critical Physics Fix: Stinger POST Dual-Band Channel is Near-UV (`0.30–0.38 µm`) Negative Contrast, NOT Solar-Blind UV-C

**Error / Ambiguity in `EOIR_SPECIF_02.md`:** Grouping Stinger POST's UV channel together with MAWS solar-blind UV-C (`0.25–0.28 µm`) is physically wrong and breaks flare-rejection logic:

* **UV-C MAWS (AN/AAR-47/54/57):** Operates in **solar-blind UV-C (`0.25–0.28 µm`)**. Ozone blocks sunlight, so the sky is black and rocket plumes produce **positive contrast**; an aircraft has near-zero UV-C emission.
* **Stinger POST (Gen 3 MANPADS):** Operates in **MWIR (`4.1–4.4 µm`) + Near-UV (`0.30–0.38 µm`, UV-A/B)**. Rayleigh scattering makes the daytime sky bright in near-UV. An aircraft blocks the sky, producing a **dark negative-contrast UV silhouette** ($\Delta E_{\text{NearUV}} \lt 0$), whereas a $\sim 2100\text{ K}$ MTV flare emits positive UV-A/B ($\Delta E_{\text{NearUV}} \gt 0$).
* **Consequence:** Adding a distinct `NearUV` channel lets Stinger POST reject MTV flares in daylight via $\Delta E_{\text{NearUV}} \gt 0$ while losing its UV discriminant at **night** (when sky near-UV vanishes and it falls back to MWIR + rosette kinematic gating)—an authentic real-world tactical limitation.

#### Patch 2.2 — Exact Deterministic Zero-Allocation 64×64 `IIirRasterizer` Pipeline

**Gap in `EOIR_SPECIF_02.md`:** Needed explicit fixed-order projection, sub-pixel energy conservation, Z-buffer occlusion, PSF blur, and FPA blooming rules so two runs are bit-identical with 0 heap allocations.

**Required Patch — Exact 6-Stage CPU Pipeline (zero heap allocations via pre-allocated `SeekerScratch` / `stackalloc`):**

```text
Constants: N = 64 (4096 px), IFOV_px = FOV_total / 64

Stage 1 — Analytical Background Fill (O(N^2), SIMD Vector256<float>):
  For each pixel (x, y): compute ray elevation el(x, y) & sun angle psi(x, y);
  radBuf[i] = L_bg_sensor(el, psi) * Omega_IFOV;
  zBuf[i]   = float.PositiveInfinity;

Stage 2 — Opaque Solid Primitives (Fuselage capsules, wings, nozzle cavity, opaque cloud blobs):
  Sort primitives deterministically by (range_m, primitiveSlotIndex).
  Project to pixel space (u, v, r_px).
  If r_px < 0.75 (unresolved sub-pixel):
    Compute exact fractional weights w00, w10, w01, w11 (sum = 1.0) over 2x2 quad;
    Replace proportional pixel area (Omega_prim / Omega_IFOV) using Z-test against zBuf.
  Else (resolved):
    Integer bounding-box scanline loop with strict top-left fill rule;
    If z < zBuf[i]: zBuf[i] = z; radBuf[i] = (tau_R * L_prim + L_path) * Omega_IFOV;

Stage 3 — Optically Thin Emissive Primitives (Exhaust plumes, flare fireballs):
  Do NOT write zBuf.
  If r_px < 0.75: energy-conserving 2x2 bilinear splat into radBuf where z < zBuf[i].
  Else: scanline additive blend of (tau_R * L_emissive * Omega_IFOV) where z < zBuf[i].

Stage 4 — In-Band DIRCM Injection (if missile illuminated):
  Add E_jam * PSF_dircm(u_src, v_src) into radBuf around DIRCM turret angular coordinates.

Stage 5 — Separable 3x3 Optical PSF + Deterministic Noise + Saturation/Blooming:
  Convolve radBuf with fixed 3x3 kernel [0.25, 0.5, 0.25] (horizontal then vertical).
  Add deterministic PRNG Gaussian noise scaled by sqrt(NEI_read^2 + k_blip * radBuf[i]).
  Well-capacity clamp & vertical column bloom:
    If radBuf[i] > E_sat: excess = radBuf[i] - E_sat; radBuf[i] = E_sat;
    Spill excess symmetrically along column +/-k pixels (decay 0.65^k) until depleted.

Stage 6 — Blind Tracker Frontend (Zero Entity IDs):
  Compute local adaptive threshold T = median(radBuf) + k_sig * MAD(radBuf).
  Run fixed-stack connected-component labeling (max 16 blobs) on |radBuf[i] - bg_est| > T.
  Associate blobs to previous frame template via 9x9 Normalized Cross-Correlation (NCC)
  + predicted kinematic gate. If > 60% of pixels hit E_sat (DIRCM dazzle), enter INS coast!

```

* **Skydwell CPU Budget Check:** Run `IIirRasterizer` at realistic seeker frame rate ($30\text{–}60\text{ Hz}$, i.e., every 2nd–4th tick of a $120\text{ Hz}$ physics step). With `Vector256<float>` on .NET 8, one $64 \times 64$ frame takes $\sim 20\text{–}35\,\mu\text{s}$ and **0 B** GC allocation.

#### Patch 2.3 — Exact Blind Signal Equations for Gen 1–3 Reticles

**Gap in `EOIR_SPECIF_02.md`:** Reticle modulation and lamp DIRCM vulnerability were described qualitatively; without explicit blind summation equations, implementers default to computing angle-to-target and adding a fudge factor.

**Required Patch:**

* **Gen 1 (Spin-Scan AM Reticle):** Given all visible primitives $k$ within $\theta_k \le \text{FOV}/2$, with polar boresight coordinates $(r_k, \phi_k)$ ($r_k \in [0, 1]$ normalized to reticle radius):

$$\mathbf{e}_{\text{AM}} = \frac{\sum_k E_k\, w_{\text{dead}}(r_k)\, r_k \begin{bmatrix} \cos\phi_k \\ \sin\phi_k \end{bmatrix}}{\max\!\left(\sum_k E_k\, w_{\text{dead}}(r_k),\; E_{\text{noise}}\right)}$$



where $w_{\text{dead}}(r_k) = \operatorname{clamp}((r_k - r_{\text{dead}})/(r_{\text{lin}} - r_{\text{dead}}), 0, 1)$ models the central dead zone and linear modulation zone. If a modulated arc-lamp DIRCM source $j$ transmits carrier modulation at reticle spin frequency $\omega_r$ with phase offset $\Delta\phi_{\text{jam}}(t)$, it contributes a rotating false vector $E_{j,\text{mod}} [\cos(\phi_j + \Delta\phi_{\text{jam}}), \sin(\phi_j + \Delta\phi_{\text{jam}})]^T$ that pulls the centroid off the aircraft even when the lamp is physically colocated with the fuselage!
* **Gen 2 (Con-Scan FM / Rosette + Kinematic Gate):** Evaluate total in-gate irradiance $E_{\text{gate}}(t) = \sum_{k \in \text{gate}} E_k$ and instantaneous centroid jump $\Delta\theta = \|\mathbf{e}(t) - \mathbf{e}(t - \Delta t)\|$. Trigger **Coast-and-Memory** for $t_{\text{coast}} \in [0.4, 1.2]\text{ s}$ if:

$$\frac{E_{\text{gate}}(t) - E_{\text{track}}(t^-)}{E_{\text{track}}(t^-)} \gt \eta_{\text{jump}} \quad (\text{typically } 1.5\text{–}3.0) \qquad \text{OR} \qquad \Delta\theta \gt \theta_{\text{step}}$$



During coast, hold $\dot{\boldsymbol{\theta}}_{\text{gimbal}} = \dot{\boldsymbol{\theta}}_{\text{mem}}$ and shrink the electronic rosette dwell gate to $\theta_{\text{narrow}}$; reacquire the first post-coast peak closest to the extrapolated trajectory.
* **Gen 3 (Two-Color Ratio Gate):** For each resolved rosette petal/crossed-array dwell $m$, compute:

$$R_m = \frac{E_{m,\text{MWIR}}}{\max(E_{m,\text{SWIR}},\, \epsilon_{\text{noise}})}$$



Reject dwell $m$ as hot-blackbody decoy if $R_m \lt R_{\text{MTV}}$ (typical threshold $R_{\text{MTV}} \approx 1.3\text{–}1.6$, cleanly rejecting $\sim 2100\text{ K}$ MTV at $R \approx 0.45\text{–}0.70$ while accepting jet plumes at $R \approx 2.5\text{–}8.0$ and remaining vulnerable to $\sim 1100\text{ K}$ spectral flares at $R \approx 2.0\text{–}4.5$).

#### Patch 2.4 — Era-Capability Boundary Clarifications & Negative Exit Gates

Add three mandatory **negative-assertion** Phase 4 exit-gate tests to `EOIR_SPECIF_02.md`:

1. **Gen 1 Caged-Boresight / Tail-Only Gate:** AIM-9B/R-3S at $2.0\text{ km}$ head-on against Mach 0.85 mil-power target must return `Tone = False` (SWIR contrast $\text{SNR} \lt 2.0$); cannot uncage prior to launch.
2. **Gen 4 Silhouette-Overlap Seduction Gate:** Gen 4 IIR seeker tracking a target that dumps 4 spectral flares while pulling a $6\text{ G}$ turn *such that flares physically overlap the aircraft's pixel footprint in the $64 \times 64$ frame* must exhibit measurable correlation drop (`NCC < 0.65`) and nonzero break-lock probability (preventing an invincible Gen 4 seeker).
3. **IR MAWS Clutter & Latency Gate:** An IR MAWS (DAS class) must exhibit $1.0\text{–}2.5\text{ s}$ track-confirmation latency from missile ignition and elevated detection threshold over sunlit broken clouds compared to clear-sky look-up.

---

### 2.3 Corrections & Tightened Equations for `EOIR_SPECIF_03.md`

#### Patch 3.1 — Scale-Invariant Closed-Form Fast Covariance Intersection (CI) & Numerical Stability

**Gap in `EOIR_SPECIF_03.md`:** Using raw $\omega = \operatorname{tr}(\mathbf{P}_2) / (\operatorname{tr}(\mathbf{P}_1) + \operatorname{tr}(\mathbf{P}_2))$ on a 9-state IMM (`[pos, vel, acc]`) is unit-dependent: position variances ($\sim 10^4\text{ m}^2$) swamp velocity ($\sim 10^2\text{ m}^2/\text{s}^2$) and acceleration ($\sim 10^0\text{ m}^2/\text{s}^4$) by orders of magnitude. Furthermore, unguarded $9 \times 9$ matrix inversion can fail on ill-conditioned covariances.

**Required Patch:**

1. **Dimensionless Normalization Matrix:** Predefine constant diagonal scaling $\mathbf{S} = \operatorname{diag}(L_0, L_0, L_0, V_0, V_0, V_0, A_0, A_0, A_0)$ with $L_0 = 100\text{ m}$, $V_0 = 20\text{ m/s}$, $A_0 = 5\text{ m/s}^2$. Compute closed-form Fast CI weight:

$$\omega = \operatorname{clamp}\!\left(\frac{\operatorname{tr}(\mathbf{S}^{-1}\mathbf{P}_2\mathbf{S}^{-1})}{\operatorname{tr}(\mathbf{S}^{-1}\mathbf{P}_1\mathbf{S}^{-1}) + \operatorname{tr}(\mathbf{S}^{-1}\mathbf{P}_2\mathbf{S}^{-1})},\; 0.05,\; 0.95\right)$$


2. **Symmetry & Cholesky Guard:** Before inverting $\mathbf{P}_1, \mathbf{P}_2$ and $\mathbf{Y}_f = \omega \mathbf{P}_1^{-1} + (1 - \omega)\mathbf{P}_2^{-1}$, enforce $\mathbf{P} \leftarrow \frac{1}{2}(\mathbf{P} + \mathbf{P}^T) + \epsilon \mathbf{I}$ ($\epsilon = 10^{-6}$ scaled by $\mathbf{S}^2$) and use deterministic lower-triangular Cholesky (`LL^T`) inversion in fixed stack arrays (`stackalloc double[81]`).
3. **Cyclic Rumor Prevention:** Carry a `ulong ContributorMask` (64 participant bits) and `uint LatestSourceTick` per track. Skip fusion if `(incoming.ContributorMask & ~local.ContributorMask) == 0` and `incoming.TimestampTick <= local.LastFusedTick`.

#### Patch 3.2 — Explicit `BearingOnlyTrack` State Machine & Promotion Gates

**Gap in `EOIR_SPECIF_03.md`:** Needed exact mathematical criteria separating angle-only tracking from 9-state 3D IMM promotion so implementers cannot sneak in a fake range guess.

**Required Patch:**

* **Pool Separation:** `TrackerAndFusion` maintains two fixed-slot pools: `Track3D[MaxTracks]` (9-state CV/CA IMM) and `BearingTrack[MaxBearingTracks]` (4-state spherical angular filter $\mathbf{x}_{\text{bo}} = [\psi, \theta, \dot{\psi}, \dot{\theta}]^T$ in world-ENU tangent frame, decoupled from own-ship body roll/pitch).
* **Mandatory Promotion Conditions (at least one required to spawn/upgrade to `Track3D`):**
1. Own-ship active radar return (`MeasurementMask` includes `Range`).
2. Own-ship LRF return (`MeasurementMask` includes `Range`).
3. Multi-ship passive triangulation satisfying **all three** guards:
* Crossing angle $5^\circ \le \psi_{\text{cross}} \le 175^\circ$,
* Position GDOP $\sigma_{\text{pos}} = \frac{\sqrt{(R_A \sigma_{\theta,A})^2 + (R_B \sigma_{\theta,B})^2}}{\sin\psi_{\text{cross}}} \le 0.25 \cdot \min(R_A, R_B)$,
* Normalized skew-line miss distance $d_\perp^2 / \sigma_\perp^2 \le 6.63$ ($\chi^2_{1, 0.99}$).


4. Received 3D datalink track gated angularly within Mahalanobis distance $d_{\text{ang}}^2 \le \chi^2_{2, 0.99} = 9.21$ of the bearing track.


* **Optional Single-Ship Passive Ranging (Modern Gen 4 IRST/ESM Only):** Allowed **only** if `SensorProfile.SupportsOwnShipPassiveRanging == true` AND integrated own-ship cross-range displacement perpendicular to the LOS exceeds observability threshold $\Delta s_\perp \ge 1500\text{ m}$ over a coherent window with monotonic bearing curvature—explicitly disabled for Cold War IRSTs and RWRs.

#### Patch 3.3 — Multi-Ship Triangulation Ghost-Target Solver (No Ground-Truth Matching)

**Gap in `EOIR_SPECIF_03.md`:** Ghost rejection listed general mechanisms but lacked a concrete, zero-alloc CPU algorithm for $N \ge 2$ simultaneous targets.

**Required Patch — Deterministic 3-Pass Blind Triangulator:**

1. **Pairwise Candidate Generation:** For all strobe pairs $(i \in \text{Ship } A,\; j \in \text{Ship } B)$ with compatible domain/signature (RWR: $|f_i - f_j| \le 3\sigma_f$ and PRI match; IRST: same band class), compute skew-line closest points $\mathbf{p}_{ij}$, range $(R_A, R_B)$, crossing angle $\psi_{ij}$, and epipolar $\chi^2_{\perp,ij} = d_{\perp,ij}^2 / \sigma_{\perp,ij}^2$. Discard if $R_A \le 0$, $R_B \le 0$, $\psi_{ij} \notin [5^\circ, 175^\circ]$, or $\chi^2_{\perp,ij} \gt 6.63$.
2. **Multi-Sensor Consensus Scoring:** For each surviving candidate $\mathbf{p}_{ij}$, check whether a 3rd ship $C$ has a strobe passing within angular Mahalanobis gate $\chi^2_2 \le 9.21$ of $\mathbf{p}_{ij}$ (adds $+1$ sensor support and cuts ghost probability to near zero).
3. **2-Ship Ambiguity Preservation (Anti-Cheat Rule):** If only 2 ships participate and a single strobe $i$ on Ship A participates in $\ge 2$ valid candidates with $\chi^2_\perp \le 6.63$ (classic coplanar $N \times N$ ghost grid):
* Compute 1-to-1 assignment cost only if angular-rate consistency ($\dot{\mathbf{u}}_A, \dot{\mathbf{u}}_B$ consistent with plausible target speed $|\mathbf{v}| \le 1200\text{ m/s}$) uniquely eliminates ghosts.
* Otherwise, mark all ambiguous candidates as `TrackConfidence = TentativeGhostAmbiguous` (prohibited from weapons launch; eligible only for active radar verification cueing).



#### Patch 3.4 — Exact Zero-Rewind OOSM Forward-Propagation with Maneuver Covariance Inflation

**Gap in `EOIR_SPECIF_03.md`:** Needed explicit closed-form OOSM matrix equations guaranteeing zero history-buffer rewinding and preventing stale datalink tracks from dragging maneuvering own-ship tracks.

**Required Patch:** When a datalink packet with state $\mathbf{x}_{\text{DL}}(t_m)$ and covariance $\mathbf{P}_{\text{DL}}(t_m)$ arrives at tick $t_k$ with latency $\Delta t = t_k - t_m \gt 0$:

1. **Stale Cutoff:** Discard if $\Delta t \gt \Delta t_{\max}$ (e.g., $6.0\text{ s}$ for fighter tactical links, $15.0\text{ s}$ for AWACS surveillance).
2. **Deterministic Forward Propagation (Zero Rewind):**

$$\hat{\mathbf{x}}_{\text{DL}}(t_k \mid t_m) = \mathbf{F}_{\text{CV}}(\Delta t)\,\mathbf{x}_{\text{DL}}(t_m)$$


$$\mathbf{P}_{\text{DL}}(t_k \mid t_m) = \mathbf{F}_{\text{CV}}(\Delta t)\,\mathbf{P}_{\text{DL}}(t_m)\,\mathbf{F}_{\text{CV}}(\Delta t)^T + \mathbf{Q}_{\text{man}}(\Delta t;\, q_{\text{man}})$$



where $\mathbf{F}_{\text{CV}}(\Delta t)$ propagates position using constant velocity (damping stale acceleration $\mathbf{a} \cdot e^{-\Delta t / \tau_a}$ with $\tau_a \approx 2.0\text{ s}$ so a 3-second-old $7\text{ G}$ pull doesn't extrapolate into space!), and $\mathbf{Q}_{\text{man}}(\Delta t)$ injects white-noise jerk/acceleration uncertainty with $q_{\text{man}} = (25\text{ m/s}^2)^2 / \text{s}$:

$$\mathbf{Q}_{\text{1D}}(\Delta t) = q_{\text{man}} \begin{bmatrix} \frac{\Delta t^4}{4} & \frac{\Delta t^3}{2} & \frac{\Delta t^2}{2} \\ \frac{\Delta t^3}{2} & \Delta t^2 & \Delta t \\ \frac{\Delta t^2}{2} & \Delta t & 1 \end{bmatrix} \quad (\text{position/velocity blocks scaled by } \Delta t)$$


3. **Fusion:** Fuse $(\hat{\mathbf{x}}_{\text{DL}}(t_k \mid t_m), \mathbf{P}_{\text{DL}}(t_k \mid t_m))$ with the local IMM track using **Patch 3.1 Fast CI**. Because $\mathbf{Q}_{\text{man}}$ grows as $\Delta t^4$ in position, a $2.5\text{ s}$ delayed track automatically yields authority to fresh own-ship radar/IRST tracks while still seamlessly filling blind-spot dropouts when own-ship has no track.

#### Patch 3.5 — Hard Era-Boundary Locks on Tactical Datalinks

Add the following non-negotiable enforcement table to `EOIR_SPECIF_03.md` Section 4:

| Era / Link | Network Topology | Fire-Control Fusion Allowed? | Horizon & LOS | RWR / ESM Detectability | Jamming Vulnerability |
| --- | --- | --- | --- | --- | --- |
| **WWII Voice GCI** | Ground/Ship $\to$ Fighter voice (15–30 s cadence, 10–25 s delay) | **NO** (quantized SA plot & manual cue only; never enters 3D IMM) | VHF/HF; terrain-masked for VHF | High (unencrypted omni voice) | High (narrowband voice barrage) |
| **Cold War Lazur-M / Link-4A** | Hub-and-spoke GCI/CIC $\to$ Fighter (1–4 s cadence, 0.5–1.5 s delay) | Steering/cueing vector only (no peer-to-peer fighter mesh) | 4/3-Earth RF + terrain LOS to GCI/CIC | High (omni UHF/VHF telemetry) | Medium–High (fixed/limited-channel jamming) |
| **Link-16 (JTIDS/MIDS)** | Omni UHF TDMA mesh (`960–1215 MHz`, 0.5–12 s slot cadence, 0.2–2.0 s delay) | **YES** (via OOSM + Fast CI; LOAL midcourse cueing) | 4/3-Earth RF + terrain LOS (relay requires live relay node) | Moderate (detectable by modern wideband ESM/ELINT) | Low–Moderate (FHSS/DSSS processing gain; degradable by high-ERP wideband barrage) |
| **MADL / IFDL (5th Gen)** | Directional phased-array Ku/X-band mesh (0.1–0.5 s cadence, 0.05–0.2 s delay) | **YES** (high-rate OOSM + Fast CI + cooperative passive triangulation) | 4/3-Earth RF + terrain LOS + **strict antenna FOR check** | Very Low / LPI (undetectable off-axis; interceptable only inside narrow mainlobe) | Very Low (narrow beam spatial rejection + waveform spread) |

---

### Pre-Freeze Verification Sign-Off Checklist

Before writing Phase 4 production code in `SimCore`, confirm all six contract invariants are enforced in unit tests and `SimCore.Analyzers`:

1. **No `EntityHandle` in Sensor/Seeker/Fusion Math:** Roslyn analyzer (`SimCore.Analyzers`) flags any reference to `EntityHandle`, `EntityKind`, `Faction`, or `IsFlare` inside `SimCore.EoIr.Seekers`, `SimCore.EoIr.Irccm`, `SimCore.EoIr.Rasterizer`, and `SimCore.Tracking.Triangulation`.
2. **Zero Allocations in Tick Loop:** Benchmark test (`SKYDWELL_BENCH`) running 16 airframes + 16 active IR missiles (mix of Gen 1–4) + 64 flares + 4 DIRCM turrets + Link-16 fusion at 120 Hz confirms `0 B/tick` managed heap allocations.
3. **Bit-Identical Determinism:** Two independent runs with the same PRNG seed produce identical SHA-256 state hashes at tick `1200` (10 seconds), including full $64 \times 64$ `IIirRasterizer` outputs.
4. **Hard Horizon Split:** Compile-time enum separates `HorizonModel.OpticalGeometric` ($6371\text{ km}$) from `HorizonModel.RfFourThirds` ($8495\text{ km}$).
5. **Zero Synthetic Probability Knobs:** Audit `IrSeekerParams`, `IrccmParams`, and `DircmParams` structs to verify zero `RejectProbability` or `JamSuccessChance` fields exist.
6. **Negative-Capability Tests Pass:** All era-regression negative tests (Gen 1 head-on fail, UV-C burnout blindness, coplanar 2-ship ghost ambiguity, non-IFF proximity fuze, DIRCM band/FOR mismatch) run in CI alongside positive detection tests.