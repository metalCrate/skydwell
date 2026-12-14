---
title: "Sensor Processing"
status: design-note
last_verified: "2026-12-14"
sources:
  - "SENSOR_UNIFICATION.md"
  - "../research/SENSORS_01.md"
---

# Sensor Processing

Real onboard avionics burn billions of operations per second solving a blind inverse problem—extracting targets from raw gigahertz voltages or noisy sensor frames. A simulator already holds ground truth, so you bypass almost all of that compute by flipping the pipeline: push exact world state through analytical physics degradation, then run lightweight, resource-bounded algorithms on compact descriptors on separate physics and sensor clocks.

## Avionics Processing: Naive vs. Faithful Low-Cost Models

| Processing Subsystem | Naive Approximation | Faithful Low-Cost Simulation Model | Emergent Payoff (Without Heavy Compute) |
| --- | --- | --- | --- |
| **Radar Signal Processing** *(Pulse compression, FFT, CFAR)* | Instant detection if target is inside max range and scan cone. | Sum analytical target echo, local clutter, and jammer noise into one SNR scalar. Map SNR to detection probability ($P_d$) via a lookup curve, and corrupt true `(range, az, el, Doppler)` with Gaussian noise scaled inversely to $\sqrt{\text{SNR}}$ and cell resolution. | Natural scintillation, CFAR desensitization under jamming, and range/angle inaccuracy at low SNR—zero FFTs required. |
| **Multi-Target Tracking (TWS)** | Keep exact `(x, y, z, v)` pointers for every scanned target; drop after a fixed timeout. | Run an actual lightweight 6-state Kalman or $\alpha$-$\beta$ filter per track (tens of FLOPs on new measurement arrivals) fed by the noisy radar measurements above, paired with a simple nearest-neighbor or assignment gate. | Coasting through brief fades, track swaps when two jets cross in close formation, chaff capture, and realistic lock breaks during sharp maneuvers. |
| **AESA / PESA Resource Scheduler** | Radar simultaneously searches full sky, tracks unlimited jets, and jams at peak power. | Give each array a finite **time and energy budget** (e.g., 1,000 ms/sec of dwell time plus fixed T/R sub-array count). Volume search, high-rate STT/TWS updates, missile datalinks, and directional ECM each spend budget from that pool. | Overloading the radar slows revisit rates, widens Kalman track uncertainty, and forces real tactical trade-offs between scanning, guiding missiles, and jamming. |
| **Frequency Hopping & LPI Waveforms** | Boolean flags (`is_LPI = true` hides from RWR; `freq_agile = true` ignores ECM). | Pass compact waveform structs (`CenterFrequencyHz`, `BandwidthHz`, `HopSetSize`, `DwellS`, `TimeBandwidthProduct`). Compute processing gain analytically ($G_p = B \cdot \tau$) and test frequency/time overlap against enemy receiver windows. | Realistic burn-through, spot-jammer dilution into barrage noise, and LPI detection only when an enemy's receiver sensitivity and dwell overlap the beam. |
| **IIR / EO Image Processing** *(Segmentation & flare rejection)* | Flat "flare resistance %" dice roll, or rendering full HD thermal frames through computer vision. | Project aircraft components (tailpipe, plume, airframe) and flares into 2D seeker-FOV **thermal blobs** with angular size, band radiance (SWIR/MWIR), and velocity—or render a tiny 32×32 thermal buffer only for active terminal seekers and run a simple centroid/correlation check. | Spectral two-color rejection, kinematic flare gating, and realistic IIR vulnerability when hot flares physically overlap and saturate the target silhouette. |
| **RWR / ESM Deinterleaving & Threat ID** | Read the emitter's exact vehicle class and radar mode directly from the entity table. | Feed received `PulseDescriptorWord` structs (`freq`, `PRI`, `PW`, `scan_rate`) into a finite emitter-slot table matched against a static threat library with tolerances and a minimum observation delay (e.g., 0.2–1.5 s). | Misidentification of unfamiliar/agile modes, realistic warning latency, and receiver saturation when flooded by dense emitters or false-target generators. |
| **DRFM & Cognitive EW Loop** | Cooldown button granting temporary missile immunity. | Model a finite **channel count, power budget, and ESM reaction latency** (tens of ms). Once locked onto a victim's waveform struct, an active channel injects shifted ghost measurements ($\Delta r, \Delta v$, or distorted phase) into the victim's measurement stream. | Pull-offs (RGPO/VGPO) and anti-DRFM counters (leading-edge gating, range-Doppler consistency checks) resolve naturally inside the victim's own track filter. |
| **Multi-Sensor Fusion & Datalink** | Shared omniscient minimap showing exact positions of all spotted units. | Merge tracks using covariance weighting across radar (full 3D), IRST (bearing-only cone), RWR (coarse bearing wedge), and time-delayed datalink packets, carrying an explicit position-uncertainty ellipsoid per track. | Datalinked or passive tracks can cue a radar beam to the right patch of sky, while weapons still require local or high-grade cooperative track precision to launch. |
| **Missile Guidance & Autopilot** | Steer directly toward ground-truth target coordinates with a fixed max-G cap. | Feed the missile's *own noisy track estimate* into Proportional Navigation (PN/APN) at 20–30 Hz during boost and mid-course and 50–100 Hz in terminal flight with a first-order fin/actuator lag and G-saturation clamp. | Energy bleed from weaving targets, seeker glint misses, HOJ inefficiency (no range/closure input), and terminal overshoot emerge without scripted miss chances. |

---

## Three Rules That Keep Total CPU Cost Negligible

Almost all of the table above can run for dozens of modern aircraft simultaneously on a single CPU thread if you enforce three structural boundaries:

1. **Multi-rate ticking.** Use the [canonical simulation clocks](../CONTRACTS.md#simulation-clocks). Run rigid-body physics at a fixed 60–120 Hz. Run guidance and autopilot at 20–30 Hz during boost and mid-course and 50–100 Hz when estimated time to go is below 2 s. Process radar dwells, locks, and EW state at 5–10 Hz. Mechanical volume-search revisits occur at 0.1–1 Hz according to scan geometry. Fusion and threat classification are measurement-driven.
2. **Compact descriptors.** Domain buses carry `RfEmission`, `ThermalSource`, or `AcousticWave`. RWR/ESM derives receiver-local `PulseDescriptorWord` observations. Validated `DetectionMeasurement` records feed `TrackerAndFusion`. Allocate a small thermal buffer only when an active IIR detector requires it.
3. **Capacity limits over cycle counts:** You capture the behavioral signature of a 1970s analog computer versus a 2025 GaN/FPGA processor with four config parameters per system—**processing latency**, **simultaneous track/channel slots**, **dwell/power budget**, and **filter sophistication** (e.g., simple $\alpha$-$\beta$ vs. coupled range-Doppler Kalman gating)—rather than emulating clock speeds.
Tactics expressible by the modeled signal descriptors emerge from stage composition without scripted per-vehicle exceptions.
