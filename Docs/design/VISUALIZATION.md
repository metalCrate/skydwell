---
title: "MilSim Visualization and Replay"
status: design-note
last_verified: "2026-12-14"
sources:
  - "SENSOR_UNIFICATION.md"
  - "https://www.youtube.com/watch?v=yRxKvqWbug8"
---

# MilSim Visualization and Replay

Because your simulation already runs on deterministic fixed-timestep physics and compact signal descriptors (`RfEmission`, `ThermalSource`, `DetectionMeasurement`), you can achieve something far more educational than War Thunder's Sensor View or DCS's default tracks without paying a heavy runtime cost: **separate continuous world logging from lazy, on-demand sensor reconstruction**.

Nothing draws scopes, heatmaps, or thermal buffers during normal gameplay unless the player actively opens an inspector on one specific radar, missile, or RWR—either live in a sandbox/PiP overlay or paused inside a replay.

---

## 1. Visualizing the Playfield: Runtime vs. Replay Architecture

A strong educational sim benefits from combining two complementary replay paradigms—**delta-encoded telemetry** (for instant timeline scrubbing and external debriefing) and **deterministic snapshots** (for interactive "what-if" experiments).

### Recording & Playback Architecture

| Approach | How It Works | Strengths for Education | Trade-Offs |
| --- | --- | --- | --- |
| **Telemetry Stream** *(Tacview ACMI model)* | Logs delta-encoded transforms (`pos`, `rot`, `vel`) plus typed causal events (`TrackAcquired`, `ChaffDeployed`, `NotchEntered`, `TrackSwapped`) at 5–20 Hz. | Instant backward/forward scrubbing, tiny compressed files, easy export to native ACMI formats, and rock-solid stability across game patches. | Read-only playback; cannot alter inputs mid-replay to test alternative tactics. |
| **Deterministic Replay + Keyframes** | Records only player/AI control inputs and PRNG seeds, saving full world-state keyframes every 5–10 seconds for fast seeking. | Enables **"Take Control / What-If" mode**: pause 3 seconds before missile impact, turn on DRFM or change dive angle, and watch the exact physics diverge. | Use the snapshot compatibility checks and same-platform hash boundary defined by the [replay contract](../CONTRACTS.md#replay-and-scratch). |
| **Hybrid (Recommended)** | Run the telemetry ring-buffer continuously for live overlays and fast scrubbing, while keeping periodic deterministic keyframes in memory for recent engagements. | Gives instant kill-cam / debrief scrubbing *and* live "rewind and retry that notch" training drills. | Modest RAM footprint for the rolling keyframe buffer (a few megabytes for recent minutes). |

### Playfield Layers (Runtime Sandbox vs. Replay Debrief)

Mirroring War Thunder's customizable Sensor View filters and Tacview's tactical 3D map, render playfield diagnostics as toggleable vector/shader overlays sharing the same renderer in both live training missions and replays:

* **Truth vs. Perceived World (Highest Educational Value):** Render every real aircraft solidly, then draw a translucent **Kalman covariance ellipsoid** and velocity arrow showing where an inspected enemy radar *thinks* it is. Watching the ghost ellipsoid drift away during an RGPO pull-off, swell into a huge sphere while coasting through a notch, or snap onto a chaff cloud teaches EW mechanics faster than any manual.
* **RF & EW Volumetric Geometry:** Draw mainlobe cones and faint sidelobe toroids scaled to instantaneous ERP, translucent **burn-through spheres** around jammers (where $1/R^4$ echo overtakes $1/R^2$ noise), and directional ECM cones fading with off-axis gain.
* **Kinematics & Energy Ribbons:** Extrude aircraft and missile flight trails color-coded by selectable telemetry channels (Mach, AoA, G-load, or specific excess power $P_s$), paired with dynamic missile No-Escape Zones (NEZ) and swept Closest-Point-of-Approach (CPA) lines at endgame.
* **Event-Annotated Scrubber.** Plot typed `CausalEvent` records on the replay timeline. Examples from the [canonical contracts](../CONTRACTS.md) include `RwrDetected / None`, `TrackAcquired / None`, `BurnThrough / BurnThroughSnr`, `FlareRejected / SpectralRatioMismatch` and `FuzeTriggered / SweptCpa`.

---

## 2. Lazy Reconstruction of Inner Sensor "Pictures"

You never need to simulate raw ADC buffers or processor memory. Because your Composable Pipeline stores the exact surviving emitters, clutter parameters, SNR values, and gate states for every tick, an **On-Demand Diagnostic Tap** can synthesize convincing, physically faithful intermediate sensor displays at 30–60 Hz *only for the single sensor currently selected by the user*.

| Sensor / Subsystem | Real-World "Inner Picture" | On-Demand Synthesis (From Compact Descriptors) | What the Player Learns |
| --- | --- | --- | --- |
| **Non-Coherent / Pulse Radar** | **A-Scope** (1D Amplitude vs. Range) & Raw PPI | Generate a 1D array of 256–512 range bins: fill with Rayleigh noise scaled by $N_0 + J_0$, stamp Gaussian/sinc spikes at target, clutter, chaff, and DRFM-ghost ranges, and draw the horizontal **CFAR threshold** line across the bins. | Visually demonstrates noise-floor rise under barrage jamming, burn-through when the target spike pierces the CFAR threshold, and why non-Doppler radars get blinded by ground clutter. |
| **Pulse-Doppler Radar** *(LPRF / MPRF / HPRF)* | **2D Range-Doppler Matrix** (Heatmap) | Render a 128×64 2D texture from the receiver's descriptor list: paint a bright clutter ridge along zero-Doppler ground speed, stamp target Gaussians at folded coordinates $(R \bmod R_u, \; v_r \bmod v_{\text{PRF}})$, plot chaff decelerating into the clutter ridge, and overlay the CFAR mask. | Makes "notching", MTI blind speeds, HPRF tail-aspect blindness, and range/velocity ambiguity folding immediately intuitive instead of feeling like arbitrary game rules. |
| **Tracking Gate & Anti-DRFM** | **Zoomed Gate Inspector** (`Early/Late`, `Leading-Edge`, Phase Vector) | Zoom into the active range and velocity gates around the tracked return. Render the real skin echo and synthetic DRFM echo as two distinct overlapping waveforms inside the gate brackets; for Cross-Eye, draw the skewed wavefront phase normal versus true geometric bearing. | Shows RGPO/VGPO physically walking the tracking bracket off the aircraft—and shows how `LeadingEdge` or `RangeDopplerConsistency` catches the deception and holds the real target. |
| **IR Seekers (Gen 1–3)** | **Reticle AM/FM Waveform** & **2D Spectral Scatterplot** | *Gen 1–2:* Draw the circular FOV with the spinning spoked reticle mask over projected thermal blobs, plus a scrolling 1D detector voltage trace below.<br>

<br>*Gen 3:* Overlay the rosette petal scan path alongside a **SWIR vs. MWIR radiance plot** with the rejection threshold line drawn between exhaust and flares. | Explains why a single 1960s flare ruins reticle phase modulation, while a two-color seeker cleanly separates a 2,000 K MTV flare from cooler turbine exhaust on the spectral chart. |
| **IIR Seeker (Gen 4)** | **Low-Res Thermal FPA + Segmentation Overlay** | For the inspected sensor, reconstruct the 64×64 thermal view through the CPU `IIirRasterizer` into inspector-owned scratch pixels, then draw the tracker's **centroid crosshair**, bounding box, and kinematic rejection boxes on top. | Shows why Gen-4 IIR ignores distant flares—and why dumping flares right across the airframe silhouette while cutting throttle can still break spatial correlation. |
| **RWR / ESM Receiver** | **Frequency-vs-Time Waterfall** & PDW Table | Plot each intercepted `RfEmission` descriptor as glowing pulse ticks across a frequency-vs-time waterfall canvas (horizontal axis = RF band, vertical = scrolling time), paired with a live table of deinterleaved `PulseDescriptorWord` slots (`Freq`, `PRI`, `PW`, `Match %`). | Reveals fixed-PRI Cold War radars as clean vertical combs, LPI frequency-hoppers scattering across the band, and false-target saturation overflowing finite ESM track slots. |
| **Sensor Fusion & TWS** | **Association & Covariance Map** | Plot raw noisy detections (scattered dots), Kalman predicted acceptance gates (ellipses), bearing-only cones from IRST/RWR, and stale datalink ghosts feeding into final fused track icons. | Clarifies track swaps when two jets cross inside each other's gates, why passive bearings need triangulation or radar cuing for range, and why overloaded AESA dwell budgets widen track uncertainty. |

---

## 3. Making the Signal Pipeline Interactive ("Stage Stepping")

Drawing inspiration from dedicated radar training tools like SkyRadar's FreeScopes—which let students step through raw signal, MTI Doppler filtering, CFAR, and heatmap outputs on prerecorded data—your Composable Pipeline unlocks a killer educational feature for almost zero extra code: **live stage-bypass toggles on a paused frame**.

Use the [canonical five-stage pipeline](SENSOR_UNIFICATION.md#3-composable-processing-stages-data-driven-assembly) as the inspector hierarchy.

| Stage | Inspector controls |
| --- | --- |
| 1 `ApertureScheduler` | Pointing, scan volume, and allocation |
| 2 `WaveformEmitter` | Published domain descriptors |
| 3 `FrontEndReceiver` | 3a `RawSignalAccumulation` (raw echoes, clutter, and jamming), 3b `CoherentFilter` (e.g. MTI), 3c `ThresholdDetector` (e.g. CFAR) |
| 4 `CounterCountermeasureGate` | Gate decisions |
| 5 `TrackerAndFusion` | Validated measurements, track updates, and covariance |

On a paused frame, restore the recorded descriptors and required pre-tick stage state, including tracker priors. Show each stage output and allow supported bypasses in a scratch evaluation of that tick. Scheduler and emitter views show recorded context. Use `SimWorld.CloneForScratch(in SimWorld src, ref SimWorld dst)` and `ScratchOptions` from the [scratch contract](../CONTRACTS.md#replay-and-scratch). Reuse the UI-owned destination and verify in a unit test that the live state hash remains bit-identical after a scratch pass.

For a real-world look at how live Range-Doppler heatmaps, MTI clutter suppression, multipath reflections, and CFAR detection thresholds can be visualized step-by-step for educational purposes, watch [Range-Doppler and CFAR Detection on Real Radar](https://www.youtube.com/watch?v=yRxKvqWbug8).
