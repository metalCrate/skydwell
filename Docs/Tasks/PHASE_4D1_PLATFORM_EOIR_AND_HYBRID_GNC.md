---
title: "Phase 4D-1 — Platform EO/IR Sensors (IRST + LRF, UV-C / IR MAWS, LWR) & Multi-Input DigitalHybridGnc"
status: current
last_verified: "2026-12-20"
sources:
  - "Docs/design/PHASE_4_EOIR_ARCHITECTURE.md"
  - "Docs/Reports/EOIR_GUARDRAILS.md"
  - "Docs/Reports/EOIR_SPECIF_02.md"
  - "Docs/Reports/EOIR_SPECIF_03.md"
  - "Docs/CONTRACTS.md"
  - "Docs/SENSOR_SCHEMA.md"
  - "Docs/ORDNANCE_SCHEMA.md"
---

# Phase 4D-1 — Platform EO/IR Sensors (`IRST` + LRF, `UV-C` / `IR MAWS`, `LWR`) & Multi-Input `DigitalHybridGnc`

Status: current

## Objective and scope

Implement the first half of Slice 4D on top of verified Phase 4C (`main@b8fb441`):
1. Standalone platform EO/IR search and warning sensor kernels, standalone `.simdef` roles (`Irst = 11`, `Maws = 12`, `Lwr = 13`), and causal `SimWorld` buses:
   - **IRST** (body-frame FOR-masked passive search & track with finite scan-sector revisit cadence, solar-disk exclusion, and optional co-aligned **Laser Rangefinder (LRF)**).
   - **UV-C MAWS** and **IR MAWS** (multi-slot body-frame FOR-masked missile approach warning systems using strictly blind radiometric/kinematic classifiers) wired causally to `SimWorld` DIRCM cueing (with optional DIRCM fine-track camera handoff).
   - **LWR** (quadrant laser warning receiver consuming physical `LaserEmission` beams from LRFs, designators, and laser DIRCM).
2. Complete **multi-input `DigitalHybridGnc`** target-observable channel fusion (`GuidanceChannelBank` strictly for target observables, separated from own-ship `OrdnanceNavState`) with `HasValidRangePrior` anti-hallucination guard, plus super-linear free-running **`ImuIns` drift** under `NavSensorMask.Gnss` jamming (while preserving `AnalogRateLoop` rejection of multi-channel/datalink fusion).

Defer Slice 4D-2 (isolated 4-state `BearingTrack` pool, 3-pass blind triangulation with `TentativeGhostAmbiguous`, scale-invariant Fast CI track-to-track fusion, zero-rewind OOSM, era-gated `DatalinkPacketRing`, and cued `DwellRequest` baskets) to its own slice.

## Non-negotiable architectural invariants

1. **Strict blindness & causality ("no spooky action at a distance"):**
   - `IrstKernel`, `MawsKernel`, and `LwrKernel` consume only Phase 4A/4B blind `RadiantPrimitive` spans, `OpticalEnvironment`, and physical `LaserEmission` / `DircmBeam` spans.
   - Zero `EntityHandle`, `EntityKind`, `IsFlare`, `FlareKind`, `AfterburnerOn`, `Faction`, `ThermalSourceKind`, or `LaserTargetHandle` fields may cross into any EO/IR sensor kernel.
   - `SimWorld` DIRCM cueing from MAWS passes strictly the confirmed MAWS bearing cue `(LosDirWorld, CueToken, Passband)` — never ground-truth missile position or identity.
   - An LWR triggers **only** on physical laser beam cone intersection or close near-miss aerosol scatter attenuated by `OpticalPathIntegrator` (`HorizonModel.OpticalGeometric`, clouds, terrain) and LWR quadrant FOR — never by checking whether a shooter aimed at that entity.
2. **Zero hot-path allocations & portable determinism:** `0 B` / `0 Gen-0` per warmed tick in both standalone sensor/GNC kernels and multi-body `SimWorld` ticks; bit-identical `ComputeStateHash` across twin runs; pure portable C#.
3. **Finite-only masked fields & coordinate frames:** Masked-out fields (such as `RangeM` on bearing-only IRST/MAWS/LWR detections) store finite `0.0` (never `NaN`/`Infinity`) paired with `MeasurementMask`. World ENU / Body FRD coordinates and `HorizonModel.OpticalGeometric` (`6,371,000 m`) throughout.
4. **Backward compatibility:** Preserve all existing `.simdef` layouts and keep `configs/` `config-set-hash=0x0e611e8b752f5590` unchanged.

## Platform EO/IR sensor kernels

### 1. IRST (`IrstSpec`, `IrstState`, `IrstKernel`, `SimDefRole.Irst = 11`)

- **Body-frame FOR, airframe masking & solar-disk exclusion:** Transform every candidate LOS vector into sensor mount body coordinates (`MountToBody` / `BodyToWorld`) and enforce explicit azimuth/elevation FOR bounds (e.g., nose IRST `[-60°, +60°]` Az, `[-15°, +60°]` El; ventral pod masked above wing plane) — never an unmasked `360° × 180°` sphere. Enforce a direct solar-disk exclusion cone (`3°–5°` configurable half-angle around unoccluded sun vector, attenuated by `ComputeSunTransmittance`).
- **Scan-volume revisit cadence (no impossible 120 Hz staring hemisphere):** Model an explicit search revisit period `SearchFramePeriodS` (`1.5–4.0 s` proportional to scan sector solid angle) in search mode, versus dedicated `10–30 Hz` revisit rate in cued Single-Target Track (`Stt`) mode.
- **Physical radiometry & aspect-qualified clutter:** Query `OpticalPathIntegrator` on `HorizonModel.OpticalGeometric` (`6,371 km`) with true ray-termination background radiance (`Sky`, `Cloud`, `Terrain`, `Water`, `EarthLimb`, Blinn–Phong solar glint), preserving signed contrast $\Delta E$.
  - Rear-aspect high-altitude look-up against cold zenith sky: `50–100+ km` vs. AB, `30–60 km` vs. MIL.
  - Head-on subsonic MIL (no visible nozzle, mostly skin + weak side plume): `15–35 km` for modern dual-band MWIR/LWIR IRSTs (`~15 km` for Cold War class).
  - Look-down against warm terrain or sunlit clouds reduces detection range by `40%–70%`.
- **Bearing-only output & zero RF emissions:** Emit bearing-only `EoIrDetection` / `DetectionMeasurement` with `MeasurementMask = Azimuth | Elevation`, angular noise $\sigma_{\psi,\theta} \in [0.2, 1.0]\text{ mrad}$ (`<= 0.25 mrad` in fine-track STT), and finite `RangeM = 0.0`. Passive IRST publishes **zero** RF emissions onto the RF bus (100% invisible to enemy RWR).
- **Optional co-aligned Laser Rangefinder (LRF):**
  - Fired via `IrstCommand.FireLrf` in fine-track STT (`σ_θ <= 0.25 mrad`) or with realistic fighter LRF divergence (`0.5–1.5 mrad`), emitting a physical `LaserEmission` (`Laser1064` or `Laser1540`, single-shot `PrfHz == 0` or `1–2 Hz` burst, finite cooldown/pulse budget) onto the shared optical laser bus.
  - Evaluates actual beam-on-target intersection against noisy pointing direction (misses if beam misses target projected radius) and two-way extinction $\tau^2(\lambda, R)$ through `OpticalPathIntegrator` (effective $R \le 10\text{–}20\text{ km}$).
  - **False short returns off dense clouds / terrain:** If the laser ray hits opaque terrain or a dense cloud (`τ_opt >= 6.9`) before reaching the target, return the cloud/terrain range (or no valid target return if beyond receiver sensitivity) — never return ground-truth target range through an occluder.
  - Adds `MeasurementMask.Range` on valid return while simultaneously illuminating any in-cone target `LWR`.

### 2. MAWS (`MawsSpec`, `MawsState`, `MawsKernel`, `SimDefRole.Maws = 12`)

Support two distinct physical MAWS classes (`MawsKind : byte { UvcSolarBlind = 1, IrStaring = 2 }`) backed by a fixed multi-slot threat table (`4–8` slots in `MawsState`) to exercise multi-threat tracking and 1-target-per-turret arbitration:

- **UV-C MAWS (`MawsKind.UvcSolarBlind` — AN/AAR-47 / AAR-57 class):**
  - Reads strictly `primitive.IntensitiesWsr[(int)SpectralBand.Uvc]` (`0.25–0.28 µm`) — zero peeking at `ThermalSourceKind`.
  - Explicit body-frame FOR (e.g., 4-sensor horizontal belt `[-45°, +45°]` El with **zenith and nadir blind cones** and airframe masking).
  - Near-zero solar/terrain clutter; high detection probability (`> 95%`) at **`3–8 km`** for small WVR AAMs/MANPADS at low altitude (sea-level UV-C ozone/Rayleigh/aerosol extinction $\beta_{\text{UVC}} \sim 0.5\text{–}1.2\text{ km}^{-1}$) and **`8–15 km`** at high altitude or against large SAM boosters.
  - **Post-burnout blindness:** Within `0.1–0.3 s` of motor burnout, UV-C intensity drops `> 40 dB` and `UvcSolarBlind` MAWS goes completely blind to coasting missiles.
- **IR MAWS (`MawsKind.IrStaring` — AN/AAQ-37 DAS / MIRAS class):**
  - Operates in `SpectralBand.MwirCont | SpectralBand.MwirPlume` (`3–5 µm`) across explicit multi-aperture body-frame FOR (with airframe masking, never an unmasked `4π sr` sphere).
  - Models solar glint, sunlit cloud-edge, and ground background clutter via `OpticalPathIntegrator`.
  - **Blind Constant-Bearing + Irradiance-Growth (CBII) $K$-of-$N$ threat classifier (`1.0–2.5 s` confirmation latency):** Confirms a threat slot strictly from blind observables — requiring **constant-bearing / low angular cross-rate** ($|\dot{\theta}| < \dot{\theta}_{\max}$) AND **sustained monotonic irradiance growth** ($\dot{E}/E > \gamma_{\min}$, the physical signature of a fast closing collision-course missile) over $K$-of-$N$ frames. Naturally rejects crossing aircraft, sunlit cloud glints, and decelerating/fading flares without peeking at entity identity.
  - **Realistic radiometric range scaling:**
    - Burning rocket motor: **`15–40+ km`** (clear sky).
    - Coasting Mach `2.5–4.0` AAM aerodynamic skin heating (`~14–37 W/sr` MWIR): **`3–8 km`** (up to `10–14 km` only for large Mach 4+ SAM bodies in cold high-altitude clear sky, and shorter in look-down clutter).
- **Causal MAWS → DIRCM cueing & fine-track handoff in `SimWorld`:**
  - When a platform mounts both a `Maws` and a `Dircm`, confirmed threats from the multi-slot `MawsState` automatically populate the platform's `DircmCue` (respecting `DircmSpec` 1-target-per-turret arbitration and body-frame FOR) without peeking at missile handles. Manual `SetDircmCue` remains supported for isolated tests when no MAWS is mounted.
  - **Pre-handoff vs. post-handoff burnout:** Add an optional `HasFineTrackCamera` (narrow-FOV MWIR pointer/tracker head, e.g., AN/AAQ-24 / ATIRCM) flag on `DircmSpec` (default `false` for backward compatibility). If a rocket motor burns out *before* UV-C MAWS cues and the turret acquires, DIRCM never engages; if burnout occurs *after* turret handoff and `HasFineTrackCamera == true`, the turret holds fine track on the coasting missile's MWIR skin signature inside fine-track range (or drops if `HasFineTrackCamera == false` or below fine-track SNR).

### 3. LWR (`LwrSpec`, `LwrState`, `LwrKernel`, `SimDefRole.Lwr = 13`)

- **Shared `LaserEmission` bus:** Fixed-capacity, zero-allocation optical laser bus on `SimWorld` carrying physical laser pulses/beams (`OriginM`, `DirectionWorld`, `Band` in `{Laser1064, Laser1540, Laser10600, MwirCont}`, `PeakPowerW`, `DivergenceRad` in `[0.2e-3, 2.0e-3]`, `PrfHz`, `PulseWidthS`, `Emitting`). Populated by active IRST LRFs, laser designators (extensible hook), and emitting `DircmKind.Laser` beams.
- **Realistic default passband:** Standard aircraft `LwrSpec.SpectralBandMask` defaults to `Laser1064 | Laser1540` (optional `Laser10600` on specialized pods) — **not** `MwirCont` (so standard LWRs do not falsely detect MWIR DIRCM lasers unless explicitly configured with an MWIR-capable receiver).
- **Physical geometry, occlusion & near-miss aerosol scatter:** Evaluates every emitting `LaserEmission` against receiver position, body-frame quadrant FOR (`4` or `6` quadrants, AoA quantized to quadrant center $\pm 15^\circ\text{–}45^\circ$), receiver spectral passband, and `OpticalPathIntegrator` (`HorizonModel.OpticalGeometric`, clouds, terrain).
  - Triggers on direct mainlobe intersection ($\theta_{\text{off}} \le k_{\text{main}} \theta_{\text{beam}}$) or close near-miss aerosol scatter spillover scaled by local aerosol extinction $\beta_{\text{aer}}$ from `OpticalPathIntegrator`, with the closest-point-on-ray parameter strictly clamped to `0 < t <= t_occluded` so a beam blocked by terrain or dense cloud never triggers scatter on the far side.
  - Emits classified `LwrWarning` (`Band`, `PrfHz`, `SignalClass` — single-shot `PrfHz == 0` or `1–2 Hz` classified as `Rangefinder`; `10–20 Hz` as `Designator`; high-PRF/CW as `BeamRiderOrDircm`; quantized `QuadrantIndex` / `AoAWorld`, `IrradianceWm2`, `IsNearMissScatter`).

## Multi-input `DigitalHybridGnc`, `OrdnanceNavState`, & `Gnss` jamming

Complete the missile guidance computer contract in `SimCore/OrdnanceDefinition.cs`, `SimCore/OrdnanceDynamics.cs`, and `SimCore/SimWorld`:

- **Clean separation of own-ship navigation vs. target observables:**
  - Keep own-ship navigation (`ImuIns`, `Gnss`, estimated own position/velocity/attitude, gravity vector, and INS bias drift state) strictly in `OrdnanceNavState` (driving the EKF prediction step, body-rate decoupling, gravity compensation, and inertial coast).
  - Define the 4-slot blittable `[InlineArray(4)]` **`GuidanceChannelBank`** on `DigitalHybridGnc` missiles strictly for **target observables**:
    - `[0]` Primary Seeker (ARH, SARH, or IR/IIR),
    - `[1]` Secondary Seeker (dual-mode missiles only; empty on standard single-mode AAMs),
    - `[2]` Midcourse Datalink Track,
    - `[3]` Auxiliary / Optical-Expansion $\hat{t}_{\text{go}}$ ($\theta / \dot{\theta}$).
- **`HasValidRangePrior` anti-hallucination guard (Guardrail F-01):** On `DigitalHybridGnc`, when launched strictly bearing-only (no 3D handoff, no datalink, no range-capable seeker), `HasValidRangePrior == false` and the computer stays in angular LOS-rate estimation + `ImuIns` decoupling/coast — never initializing a fake 3D Cartesian range prior or collapsing range covariance.
- **Sequential Joseph-form fusion & dual-mode fallback:** When `HasValidRangePrior == true` and multiple target channels are valid (e.g., seeker + midcourse datalink, or primary + secondary seeker), fuse measurements via sequential scalar Joseph-form EKF / scale-invariant Fast CI (preserving symmetric positive-definite covariance under `#if SIM_INVARIANTS`) rather than overwriting one channel with another. If the primary seeker breaks lock (e.g., DIRCM dazzle or RF jam), seamlessly fall back to the surviving secondary seeker or live `ImuIns` + datalink channel.
- **`AnalogRateLoop` strict guard:** Continue rejecting multi-sensor mounts, dual-mode fusion, and midcourse-datalink fusion on `GuidanceComputerKind.AnalogRateLoop` (`OrdnanceDefinition.ValidateGncCompatibility` and `ConfigBaker.Bake`).
- **Free-running `ImuIns` drift vs. `Gnss`-aided bounded error:**
  - Free-running `ImuIns` (no `Gnss` or `Gnss` jammed) accumulates **unbounded** deterministic super-linear drift from configured tactical-grade accelerometer bias $\mathbf{b}_a$ (`~0.01 m/s²`) and gyro bias $\mathbf{b}_g$ (`~2–5°/hr`):
    $$\Delta \mathbf{p}_{\text{INS}}(t) \approx \frac{1}{2}\,\mathbf{b}_a\,t^2 + \frac{1}{6}\,(\mathbf{b}_g \times \mathbf{g})\,t^3$$
    whereas `Gnss`-aided `ImuIns` holds bounded position/velocity error.
  - **Tactical effect:** INS position drift degrades Earth-frame midcourse/LOAL basket alignment and datalink-to-ownship relative vectors (negligible at `15 s` WVR, `~20 m` at `60 s` BVR, `~500–1,000 m` at `300 s` stand-off), whereas **locked terminal homing is unaffected by absolute position drift** because the seeker directly observes relative bearing/range.
  - Label `SetOrdnanceNavJammedMask` explicitly in contracts/docs as a **Phase 4D-1 test harness hook** (analogous to `SetDircmCue`), to be replaced by causal RF L-band GNSS jammer $J/S$ evaluation in a later slice.

## Schema, `SimDef`, & `SimWorld` wiring

- **Standalone roles (`SimDefRole` & `ConfigBaker`):**
  - Add `SimDefRole.Irst = 11`, `SimDefRole.Maws = 12`, `SimDefRole.Lwr = 13` with strict `Fields` unknown-key rejection, `ValidateYamlStructure`, and `SimDef.Load(...)` round-trip self-checks inside `ConfigBaker.Bake`.
  - Resolve `SensorMountKind.Irst`, `SensorMountKind.Maws`, and `SensorMountKind.Lwr` in `SimDefSet.VerifyMountList` (`SimCore/SimDef.cs:83-92`) against `SimDefSet.Irsts`, `SimDefSet.MawsSystems`, and `SimDefSet.Lwrs` (rejecting dangling mounts while keeping `configs/` unchanged at `0x0e611e8b752f5590`).
  - Persist optional `HasFineTrackCamera` (and fine-track range/FOV knobs) on `DircmSpec` backward-compatibly so legacy DIRCM `.simdef` packs remain valid.
- **World state, snapshots, hashing & invariants:**
  - Preallocate fixed-capacity `IrstState`, `MawsState`, `LwrState`, `LaserEmission` bus, `OrdnanceNavState`, and `GuidanceChannelBank` pools on `SimWorld` (`0 B` / `0 Gen-0` per warmed tick).
  - Wire all new mutable state into `CopyMultiBodyTo`, `CloneForScratch`, `CaptureSnapshot`/`TryRestoreSnapshot`, `WriteMultiBodyHash`, and `#if SIM_INVARIANTS`.

## Exit gates and required tests

1. **UV-C vs. IR MAWS burnout, blind CBII classifier & radiometric range gates:**
   - Burning rocket motor: `UvcSolarBlind` detects at `3–8 km` (low-alt small AAM, `P_d > 95%`) and `8–15 km` (high-alt/SAM); `IrStaring` detects at `15–40+ km` clear sky after `1.0–2.5 s` CBII confirmation.
   - Within `t_burnout + 0.3 s`, UV-C signal drops `> 40 dB` and `UvcSolarBlind` loses track completely; `IrStaring` retains track on a Mach 3 coasting AAM at **`3–8 km`** (and large Mach 4+ SAM at `10–14 km`) via aerodynamic skin heating.
   - Blind CBII counterfactual: crossing afterburning aircraft (high $|\dot{\theta}|$), sunlit cloud glints, and decelerating/fading flares ($\dot{E}/E \le 0$) are rejected by `IrStaring` MAWS without false threat confirmation.
   - Zenith/nadir blind cones and body-frame airframe masking block MAWS detection even at short range.
2. **Causal MAWS → DIRCM kill chain & pre/post-handoff burnout in `SimWorld`:**
   - Mounted `Maws` + `Dircm` (no manual `SetDircmCue`) confirms an incoming burning missile via multi-slot `MawsState`, arbitrates 1-target-per-turret, slews DIRCM within FOR, and breaks lock on the missile's IR seeker.
   - Pre-handoff motor burnout (before UV-C confirmation) prevents DIRCM engagement; post-handoff burnout keeps jamming when `HasFineTrackCamera == true` (inside fine-track range) and drops when `HasFineTrackCamera == false`.
3. **Passive IRST cadence, aspect gates, & LRF → LWR causal illumination:**
   - Passive IRST enforces `SearchFramePeriodS` (`1.5–4.0 s`) in search vs. `10–30 Hz` in STT, `3°–5°` solar-disk exclusion, `MeasurementMask = Azimuth | Elevation`, `RangeM == 0.0`, and **zero** RF bus emissions / zero enemy RWR warnings.
   - Range gates: rear-aspect high-altitude look-up `50–100+ km` (AB) / `30–60 km` (MIL), head-on subsonic MIL `15–35 km`, and `40%–70%` look-down reduction against warm terrain/sunlit clouds.
   - LRF firing tests beam-on-target intersection vs. jitter, returns false short range off dense clouds/terrain (never ground-truth range through an occluder), and triggers target `LWR` (`Rangefinder` including single-pulse `PrfHz == 0`, matching wavelength & quadrant AoA) **only** when unoccluded (`0 < t <= t_occluded`); default aircraft `LwrSpec` ignores `MwirCont` DIRCM lasers; near-miss aerosol scatter scales with `beta_aer` and is blocked past terrain/cloud occlusion.
4. **Multi-input `DigitalHybridGnc`, `HasValidRangePrior`, & `Gnss` jamming:**
   - Bearing-only launch on `DigitalHybridGnc` keeps `HasValidRangePrior == false` (no fake 3D range covariance initialization).
   - Simultaneous seeker + midcourse datalink fusion (`HasValidRangePrior == true`) improves covariance (PD under `#if SIM_INVARIANTS`) without overwriting; dual-mode fallback hands off seamlessly to surviving secondary seeker / live `ImuIns` + datalink when primary breaks lock; `AnalogRateLoop` rejects multi-channel/datalink configs.
   - `Gnss` jamming (`SetOrdnanceNavJammedMask(NavSensorMask.Gnss)`) switches `OrdnanceNavState` to unbounded super-linear INS drift ($\frac{1}{2} b_a t^2 + \frac{1}{6} (b_g \times g) t^3$), degrading long midcourse/LOAL basket alignment while leaving locked terminal homing unaffected.
5. **Persistence, blindness, determinism & zero allocations:**
   - YAML → `.simdef` → `SimDef.Load` round-trip and malformed/dangling-mount rejection for `role: irst`, `role: maws`, and `role: lwr`.
   - Reflection/parity blindness test proving zero entity/faction/flare/thermal-kind/target-handle leakage into `IrstKernel`, `MawsKernel`, and `LwrKernel`.
   - `0 B` / `0 Gen-0` over 1,000 warmed multi-body `SimWorld` ticks with active IRST/LRF, UV-C/IR MAWS, LWR, MAWS-cued DIRCM, and multi-channel `DigitalHybridGnc`, plus bit-identical twin `ComputeStateHash` and `Clone`/`Snapshot` parity.
6. **Docs, build & independent review:**
   - Update `Docs/CONTRACTS.md`, `Docs/SENSOR_SCHEMA.md`, and `Docs/ORDNANCE_SCHEMA.md` in the same commit as code.
   - Pass `dotnet format --verify-no-changes`, `dotnet build -c Release` (0 warnings/errors), Release runner, `SimInvariants=true` build + runner (then rebuild normal Release), `verify-configs configs/` (`config-set-hash=0x0e611e8b752f5590` unchanged), and independent Moldarium review approved with zero open findings.
