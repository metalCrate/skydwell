---
title: "Sensor Unification"
status: design-note
last_verified: "2026-12-14"
sources:
  - "https://ndl.ethernet.edu.et/bitstream/123456789/75574/1/519.pdf#page=118"
  - "../research/SENSORS_01.md"
  - "COMMON_PROBLEMS.md"
---

# Sensor Unification

Shared descriptors let sensor and emitter modules compose without pair-specific interaction handlers. Runtime evaluation still checks surviving emitter–receiver pairs after spatial and spectral culling.

## 1. Strict Domain Separation at the Physics Layer

Do not force incompatible propagation physics into one generic sensor solver. Split the simulation into **2–3 lean physical mediums** that share only world geometry (terrain heightmap/BVH) and a standardized output measurement format:

| Physical Medium | What Lives Inside the Medium Solver | Shared Descriptor on the Bus |
| --- | --- | --- |
| **RF Medium** | $1/R^4$ echo vs. $1/R^2$ one-way link budgets, aspect/band RCS tables, Doppler/range clutter bins, chaff clouds, phase/waveform matching. | `RfEmission` (band, freq, BW, PRF, ERP, waveform ID, beam pattern, synthetic DRFM offsets) |
| **EO / IR Medium** | Multi-band thermal radiance (SWIR/MWIR/UV), atmospheric humidity/cloud transmission, sun/ground contrast, flares, DIRCM lasers. | `ThermalSource` (position, velocity, angular size, per-band radiance, modulation signature) |
| **Acoustic Medium** *(WWI)* | Finite speed-of-sound propagation delay, inverse-square + air attenuation, wind refraction, ambient noise floor. | `AcousticWave` (origin, timestamp, sound power level, spectrum) |

RWR/ESM receivers derive a **`PulseDescriptorWord`** from an intercepted `RfEmission` after applying band filtering, sensitivity limits, and angle-of-arrival noise. The observation can carry measured frequency, pulse width, PRI, arrival time, received power, and bearing. It stays on the receiver side.

All three media output the exact same standardized **`DetectionMeasurement`** struct (`range`, `az`, `el`, `doppler`, error covariance, confidence, source ID—with valid axes marked by `MeasurementMask`) into a single shared tracking and fusion layer. Unmeasured slots carry finite zero values and are excluded from the innovation. See the [canonical contracts](../CONTRACTS.md).

---

## 2. The Shared Signal Bus and Culling Funnel

Inside each medium, every emitter publishes its active descriptors for the tick, with one active `RfEmission` per radar, jammer, or decoy dwell onto a flat array (the signal bus). Every receiver evaluates candidates from that bus through a **strictly ordered culling funnel**—running nanosecond scalar checks first so expensive terrain raycasts and DSP math only touch surviving pairs:

1. **Frequency / Band Bitmask (1 CPU op):** Drop any emitter whose operating band has zero overlap with the receiver's front-end passband (e.g., X-band radar ignores UHF emitter; UV MAWS ignores cold skin radiance).
2. **Maximum Free-Space Range / Noise Floor (few FLOPs):** Compare emitter ERP (or target max RCS) against receiver Minimum Detectable Signal at distance $R$. If free-space power falls below the thermal noise floor, discard immediately.
3. **Angular / Aperture Gate (dot product):** Check whether the source falls inside the receiver's mainlobe, active sidelobe mask, or optical Field of Regard. Off-axis emitters outside meaningful sidelobe gain drop out here.
4. **Terrain Line-of-Sight Raycast (spatial query):** Only pairs that pass steps 1–3 trigger a terrain occlusion raycast (and optional background-ground range lookup for Doppler clutter).
5. **Signal Processing & EW Evaluation:** Surviving echoes, clutter returns, and active jammer/decoy descriptors enter the receiver's front-end discriminator and ECCM pipeline.

With this ordering, even a dense battle with 50 emitters and 50 receivers (2,500 theoretical pairs) typically collapses to a few dozen actual raycasts and DSP evaluations per tick.

---

## 3. Composable Processing Stages (Data-Driven Assembly)

Sensor configurations assemble the same five stage interfaces across domains.

1. **`ApertureScheduler`** owns pointing, scan volume, and dwell and power budgets, including AESA sub-array allocation.
2. **`WaveformEmitter`** publishes the domain payload (`RfEmission`, `ThermalSource`, or `AcousticWave`).
3. **`FrontEndReceiver`** evaluates received signals in three inspectable sub-passes.
   - **3a `RawSignalAccumulation`** combines echoes, clutter, noise, and jamming.
   - **3b `CoherentFilter`** applies a pass-through, MTI, or range–Doppler processing with bin folding.
   - **3c `ThresholdDetector`** extracts detections through envelope, CFAR, reticle, or IIR blob processing.
4. **`CounterCountermeasureGate`** validates detections with sidelobe blanking, leading-edge, range–Doppler consistency, phase anomaly, or spectral and kinematic flare gates.
5. **`TrackerAndFusion`** consumes validated `DetectionMeasurement` inputs. Implementations include `RawBlip`, `AlphaBeta`, `Kalman_TWS`, and `ThreatLibraryMatcher`. The threat matcher can also consume receiver-local `PulseDescriptorWord` observations.

Because every stage obeys the same input/output contracts, historical eras and multi-function modern systems are defined purely in configuration:

### Würzburg-Riese RF tracking example

The Würzburg-Riese used conical-scan tracking. This profile retains the dish and illustrates susceptibility to amplitude-modulation interference. [Historical radar survey](https://ndl.ethernet.edu.et/bitstream/123456789/75574/1/519.pdf#page=118)

```yaml
meta:
  schema_version: 1
  status: draft
  sources: ["Historical radar survey in sources"]
  estimates: ["aperture.beamwidth_deg", "modes[0].waveform.power_kw"]
aperture: { type: mechanical_dish, beamwidth_deg: 4.0 }
modes:
  - role: track
    waveform: { type: non_coherent_pulse, band: UHF, power_kw: 8 }
    receiver: { type: conical_scan_am, doppler_filter: none }
    eccm:     []
    tracker:  { type: conical_scan_servo }

```

### Modern multi-function radar example

```yaml
meta:
  schema_version: 1
  status: draft
  sources: ["Illustrative game configuration"]
  estimates: ["aperture", "modes"]
aperture: { type: aesa_pool, tr_modules: 1500, dwell_budget_ms: 1000 }
modes:
  - role: search_tws
    waveform: { type: lpi_agile, band: X, hop_set: 64 }
    receiver: { type: rd_cfar, monopulse: true }
    eccm:     [slb, leading_edge, rd_consistency]
    tracker:  { type: kalman_tws, max_tracks: 24 }
  - role: esm_passive
    receiver: { type: pdw_interferometer, bands: [C, X, Ku] }
    tracker:  { type: threat_library, reaction_ms: 80 }
  - role: ecm_attack
    waveform: { type: drfm_repeater, channels: 4, techniques: [rgpo, vgpo, ftg] }

```

### Dual-mode seeker example

```yaml
meta:
  schema_version: 1
  status: draft
  sources: ["Illustrative game configuration"]
  estimates: ["front_ends", "tracker"]
front_ends:
  - domain: rf
    aperture: { type: gimbal_dish, fov_deg: 60 }
    waveform: { type: pulse_doppler_mprf, band: Ka }
    receiver: { type: rd_cfar, monopulse: true }
    eccm:     [leading_edge, phase_anomaly]
  - domain: eo_ir
    aperture: { type: gimbal_optic, fov_deg: 4.0 }
    receiver: { type: iir_blob_correlator, bands: [MWIR] }
    eccm:     [kinematic_gate, spatial_centroid]
tracker: { type: fused_kalman_seeker, guidance_hz_cruise: 25, guidance_hz_terminal: 60 }

```

---

Each YAML example is a separate asset. Validate `modes[]` against a `oneOf` schema keyed by `role` and validate nested variants by their declared type or domain. Unknown keys always fail and missing keys fail unless explicitly optional in that variant. For example, `esm_passive` has no transmitter waveform. Require unit suffixes for authoring quantities and bake linear SI to `.simdef`. See the [unit conventions](../CONVENTIONS.md#units-and-field-names).

## 4. Unified Tracking, Fusion, and Emergent Behavior

Keeping tracking and sensor fusion completely downstream of the medium solvers unlocks three major payoffs without bespoke special cases:

* **Multi-function hardware works natively:** An AESA radar simultaneously running TWS search, missile datalinks, passive ESM listening, and directional DRFM jamming simply draws dwell time and T/R modules from one `aesa_pool` scheduler.
* **Cross-domain fusion is automatic:** A radar (full 3D measurement), an IRST (bearing-only cone), an RWR (coarse bearing wedge), and a time-delayed datalink packet all feed `DetectionMeasurement` structs into the same covariance-weighted tracker. Passive tracks naturally cue active beams without custom glue code.
* **Authentic historical weaknesses require zero nerf flags:** A 1950s radar falls for inverse-gain jamming *because* its receiver stage is `conical_scan_am`; a 1960s IR missile chases the sun *because* its front-end integrates total in-FOV radiance with an empty `eccm` list; a modern radar defeats RGPO *because* its `rd_consistency` gate flags a moving range return whose Doppler does not match.

## 5. Practical Rule for Extending the System

Write new code **only when introducing a genuinely new physical interaction or filtering algorithm** (for instance, adding a Cross-Eye wavefront phase-error calculation to `Monopulse_SumDiff`, or adding a 32×32 offscreen FPA buffer for Gen-4 IIR). Every specific radar, missile seeker, RWR, jammer pod, and decoy should be a deterministic data asset composed from those building blocks.

## Simulation clocks

See the [canonical simulation clock table](../CONTRACTS.md#simulation-clocks).

## Explicit Non-Goals and Deferred Scope

- **Propagation.** V1 omits multipath lobing, RF ducting and refraction, polarization mismatch, bistatic RCS, and optical atmospheric scintillation. RF keeps terrain LOS and rain attenuation. Acoustic propagation retains delay, wind and temperature effects, attenuation, and ambient noise.
- **Countermeasure motion.** The 3-DOF point-mass solver owns chaff and flare motion, including drag deceleration and bloom or burnout. Passive chaff contributes time-varying RCS to RF returns from existing illumination. It enters the RF bus as a passive return represented by `RfEmission`. Flares publish `ThermalSource`.
- **Projectile dispersion.** Launcher configuration owns Gaussian angular dispersion for the game. It samples the initial velocity direction before passing the projectile to the 3-DOF `bullet` solver.
- **AI.** AI reads only its own `TrackerAndFusion` output for perception. It operates upstream of the shared player control boundary through `stick`, `throttle`, `radar_mode`, `ew_mode`, and `weapon_release`.
- **Networking.** Multiplayer synchronization and PvP anti-cheat are outside v1 scope.

Tactics expressible by the modeled signal descriptors emerge from stage composition without scripted per-vehicle exceptions.
