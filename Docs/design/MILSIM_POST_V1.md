---
title: "Post-v1 Extension Hooks & RF Multipath Specification"
status: deferred-spec
last_verified: "2026-12-14"
schema_version: 1
sources:
  - "../CONTRACTS.md"
  - "VISUALIZATION.md"
---

# Post-v1 Extension Hooks & RF Multipath Specification

**Status:** Architectural Specification (v1 Interface Contract / Post-v1 Implementation)

**Scope:** RF Propagation, Terrain Interface, and Stage `3a`/`3c`/`4` Receiver Contracts

**Dependencies:** `SENSOR_UNIFICATION.md`, `SENSORS_01.md`, `COMMON_PROBLEMS.md`, `VISUALIZATION.md`

**Units:** Strict SI throughout (`m`, `m/s`, `rad`, `s`, `Hz`, `W`)

---

## 1. Purpose and v1 Boundary

This specification defines the minimal interface contracts to lock into **v1** so that **Two-Ray RF Multipath**, **Terrain Bounce ECM**, **Cross-Eye Monopulse Deception**, and (optionally) **Bistatic / PCL** can be dropped into the RF medium solver later without refactoring existing radar, seeker, or terrain APIs.

* **In v1:** Multipath reflection math is disabled. The terrain service returns surface metadata that RF receivers ignore, and `FrontEndReceiver` populates a single-element arrival buffer per target. Runtime overhead is negligible.
* **In post-v1:** Enabling multipath or Cross-Eye requires **zero changes** to `ApertureScheduler`, `WaveformEmitter`, `TrackerAndFusion`, or any vehicle `.yaml` radar config beyond enabling Stage 4 ECCM gates (`PhaseAnomalyCheck`, `LeadingEdgeGate`) where historically appropriate.

---

## 2. Architectural Hooks to Leave Open in v1

### 2.1 Hook A: Surface-Aware Terrain Query (`ITerrainService`)

Do not expose line-of-sight as a boolean (`bool HasLOS(a, b)`). Expose a structured query returning geometry and surface material identity from the single shared terrain source of truth.

The [canonical contracts](../CONTRACTS.md) define `ITerrainService`, `TerrainRayHit` and `SurfaceSample`. Store post-v1 material coefficients in the canonical `SurfaceProperties` record.

* In v1 RF culling uses `Occluded` for LOS and reads `HitDistanceM` and the material table's `ClutterSigma0Lin` for background Doppler clutter. The RF surface sample is reserved for post-v1.
* **Reference `SurfaceMaterialTable` defaults (indicative starting values):**

| `SurfaceMaterialId` | Grazing `|Gamma_0|` | Effective `sigma_h` (m) | Multipath Character (X-band, $\lambda \approx 0.03\text{ m}$) |
|---|---|---|---|
| `SeawaterCalm` | `0.95` | `0.05` | Strong specular mirror; pronounced lobing and severe monopulse pull-off |
| `SeawaterModerate` | `0.90` | `0.30` | Moderate lobing at very low grazing angles; degrades quickly as elevation rises |
| `SeawaterRough` | `0.85` | `1.00` | Diffuse scatter dominates except near 0° grazing |
| `SoilDryFlat` / `Grassland` | `0.55` | `0.25` | Weakened mirror; noticeable lobing only over very flat plains |
| `Forest` | `0.30` | `3.50` | $\rho_s \to 0$; specular multipath collapses cleanly |
| `Urban` / `RockMountain` | `0.35` | `5.00+` | $\rho_s \to 0$; diffuse clutter, negligible coherent two-ray reflection |

---

### 2.2 Hook B: Multi-Arrival Complex Signal Buffer (`FrontEndReceiver`, Stage `3a`/`3c`)

Do not pass a scalar `(power, az_offset, el_offset)` into `Monopulse_SumDiff` or `ThresholdDetector`. Pass a fixed-capacity, inline-array-backed value buffer of coherent complex arrivals inside the active resolution cell.

Use the [canonical contracts](../CONTRACTS.md) for `RfArrival`, `ComplexD` and the managed `RfArrivalCluster` buffer. Geometry, distances, delays and complex amplitudes use `double`.

* `DebugKind` is diagnostic metadata. Stages 3–5 use the arrival measurement fields exclusively.
* In v1 Stage 3a sets `Count = 1` and stores `new ComplexD(amplitude, 0.0)` for a direct monostatic echo. The single-arrival case reduces to the v1 scalar tracker.
* **Why this one hook unlocks three systems:** Two-Ray Multipath, Terrain Bounce ECM, and Cross-Eye Jamming all obey the exact same physics inside `Monopulse_SumDiff`—superposition of two coherent wavefronts arriving from slightly different angles inside the mainlobe.

---

### 2.3 Hook C (Optional, Zero-Cost): Decoupled TX/RX Geometry Signature

When writing the v1 RF link-budget and RCS lookup helpers, separate transmitter pose from receiver pose in the function signature rather than assuming one emitter/receiver transform:

The [RF helper signatures](../CONTRACTS.md#rf-method-signatures) live on `RfMath` and use `EntityHandle`.

* In v1 supply coincident transmitter and receiver positions and matching local directions. Lookup uses the monostatic `(az, el, band)` table.
* **Post-v1 payoff:** Adding Passive Coherent Location (PCL) or semi-active bistatic illuminators later requires only implementing the bisector/forward-scatter logic inside `QueryRcsM2` and using $1/(R_T^2 R_R^2)$ inside `ComputePathLoss`, without rewriting callers.

---

## 3. Post-v1 RF Multipath Specification (Two-Ray Specular + Roughness Model)

Instead of 3D ray-traced wave bounces, post-v1 multipath uses the standard radar-engineering **Two-Ray Specular + Rayleigh Roughness** model evaluated at the end of Stage `3a` (`RawSignalAccumulation`).

### 3.1 Culling Funnel Placement and Grazing-Angle Gate

Multipath runs **only** for emitter-target pairs that survive all four v1 culling steps (band bitmask, free-space range/MDS, aperture gate, and direct terrain LOS). Before computing reflection geometry, apply a fast **low-grazing-angle gate**:

1. Compute target elevation angle $\theta_{\text{el}}$ above the local horizontal plane relative to the receiver.
2. Compute vertical grazing angle $\psi$ to the ground/sea plane between receiver and target.
3. **Skip multipath immediately** if:
* Receiver-to-target mirror separation exceeds the antenna's angular sensitivity window: $\vert{}\theta_{\text{direct}} - \theta_{\text{mirror}}\vert{} \gt k \cdot \theta_{\text{3dB,el}}$ (typically $k = 1.5\text{–}2.0$), **and**
* Grazing angle $\psi \gt \psi_{\text{max}}$ (e.g., $15^\circ$ / $0.26\text{ rad}$, above which diffuse scatter dominates over most natural surfaces).



In typical air-to-air combat, this gate eliminates **80–95%** of airborne pairs before any reflection math executes.

### 3.2 Specular Mirror Geometry and Land Verification

Let $h_1$ be receiver height above the local reflection plane, $h_2$ be target height above the plane, and $D$ be horizontal ground distance between them:

* **Direct path length:**

$$d_1 = \sqrt{D^2 + (h_2 - h_1)^2}$$


* **Closed-form flat-surface mirror point** (distance along ground track from receiver):

$$x_r = D \frac{h_1}{h_1 + h_2}$$


* **Reflected path length and grazing angle:**

$$d_2 = \sqrt{D^2 + (h_2 + h_1)^2}, \qquad \psi = \arctan\!\left(\frac{h_1 + h_2}{D}\right)$$


* **Path-length difference:**

$$\Delta d = d_2 - d_1$$



*(Note: Use exact `sqrt` differences in double precision—or the cancellation-safe algebraic identity $\Delta d = \frac{4 h_1 h_2}{d_1 + d_2}$—to avoid catastrophic floating-point cancellation at long ranges where $d_1 \approx d_2$.)*

**Single-tap land verification:** Call `ITerrainService.SampleSurface(x_r, y_r)` once at the predicted mirror coordinates:

1. Re-evaluate local heights relative to `sample.HeightM` (if `sample.HeightM` sits above the direct LOS line or far outside the reflection plane, abort multipath).
2. Check specular normal alignment: compare `sample.normal` against the required bisecting normal $\hat{n}_{\text{req}}$. If the surface tilts away by more than a configurable slope tolerance (e.g., $10^\circ$), the specular reflection misses the target/receiver—abort multipath.
3. Fetch `GrazingReflectivityMag` and `LocalRoughnessSigmaHM` from `SurfaceMaterialTable` / `SurfaceSample`.

### 3.3 Coherent Range-Bin Check and Complex Propagation Factor ($F$)

First test whether the reflected path actually overlaps the direct echo in range:

* Let the radar's effective range resolution cell be $\Delta R = \frac{c}{2 B_{\text{eff}}}$ (or $\frac{c \tau}{2}$ for unmodulated pulses).
* **Case 1 ($\Delta d \ge \Delta R$):** The specular echo arrives in a *later* range bin. It does **not** interfere coherently with the direct return. If retained as a delayed arrival with `delay_s = d_2 / c`, wideband radars and Stage 4 `LeadingEdgeGate` cleanly reject it.
* **Case 2 ($\Delta d \lt \Delta R$):** Direct and specular paths overlap coherently inside the same range cell. Compute the one-way complex pattern propagation factor $F$:

$$F = 1 + \Gamma(\psi) \, \rho_s(\sigma_h, \psi, \lambda) \, \frac{G_{\text{ant}}(\theta_{\text{mirror}})}{G_{\text{ant}}(\theta_{\text{direct}})} \, e^{-j \frac{2\pi}{\lambda} \Delta d}$$

Where:

* **Surface reflection coefficient $\Gamma(\psi)$:** Modeled as $-\Gamma_0(\psi)$ (carrying the $\approx \pi$ phase reversal at low grazing angles). Magnitude transitions from `GrazingReflectivityMag` near $\psi \to 0$ downward as $\psi$ increases. *(Since polarization is deferred from v1, use an effective polarization-agnostic grazing curve until explicit H/V polarization channels are added.)*
* **Rayleigh roughness attenuation $\rho_s$:**

$$\rho_s = \exp\!\left(-2 \left(\frac{2\pi \, \sigma_h \sin\psi}{\lambda}\right)^2\right)$$


* Over calm water ($\sigma_h = 0.05\text{ m}$, X-band $\lambda = 0.03\text{ m}$, $\psi = 1^\circ$): $\rho_s \approx 0.99$ (strong coherent reflection).
* Over forest ($\sigma_h = 3.5\text{ m}$, same geometry): $\rho_s \approx 0$ (multipath vanishes naturally).


* **One-way vs. Two-way Power Scaling:**
* **One-way links** (RWR intercept, self-protection jammer, single bistatic leg): field scales by $F$; received power scales by $\vert{}F\vert{}^2$.
* **Two-way monostatic radar detection:** wave traverses Tx-to-Target ($F$) and Target-to-Rx ($F$), so total echo power in the search/CFAR equation scales by $\vert{}F\vert{}^4$ (producing alternating constructive detection peaks up to +12 dB and deep lobing nulls).



### 3.4 Monopulse Angle Distortion and Anti-Multipath ECCM

In Stage `3a`, populate `RfArrivalCluster` with two arrivals for the tracked target:

1. **Direct return** at $(\theta_{\text{az}}, \theta_{\text{el,direct}})$ with complex voltage $E_1 = E_0 \, F_{\text{tx}}$.
2. **Specular mirror return** at $(\theta_{\text{az}}, \theta_{\text{el,mirror}})$ with complex voltage:

$$E_2 = E_0 \, F_{\text{tx}} \cdot \Gamma(\psi) \, \rho_s \, e^{-j \frac{2\pi}{\lambda} \Delta d}$$



Stage `3c` (`Monopulse_SumDiff`) evaluates the simultaneous sum ($\Sigma$) and elevation/azimuth difference ($\Delta$) channels across all $K$ arrivals in `RfArrivalCluster`:

$$\Sigma = \sum_{k=1}^{K} E_k \, G_\Sigma(\theta_k), \qquad \Delta = \sum_{k=1}^{K} E_k \, G_\Delta(\theta_k)$$

From the complex ratio $\Delta / \Sigma$:

* **Indicated angle error (feeds Stage 5 tracker):**

$$\hat{\theta}_{\text{err}} = k_{\text{mono}} \, \operatorname{Re}\!\left(\frac{\Delta}{\Sigma}\right)$$



*(Notice that the common transmit factor $F_{\text{tx}}$ cancels out of $\Delta / \Sigma$ except inside deep transmit nulls where $\vert{}\Sigma\vert{}$ drops into thermal noise.)*
* **Quadrature phase-anomaly metric (feeds Stage 4 `PhaseAnomalyCheck`):**

$$Q_{\text{anom}} = \left\vert{}\operatorname{Im}\!\left(\frac{\Delta}{\Sigma}\right)\right\vert{}$$



For a single unperturbed target ($K = 1$), $\Delta$ and $\Sigma$ are strictly in phase, so $Q_{\text{anom}} = 0$. When two coherent arrivals interfere with a relative phase shift $\Delta\phi \neq 0, \pi$, $Q_{\text{anom}}$ spikes sharply.

**Emergent behavior:**

* Low-altitude targets over calm sea inside the mainlobe cause $\hat{\theta}_{\text{err}}$ to oscillate violently—pulling legacy missiles into the water or forcing track breaks—without any hardcoded "60 m AGL immunity" rule.
* The same target flying at 40 m AGL over forest or rough hills has $\rho_s \to 0$, so $E_2 \approx 0$ and the missile tracks cleanly.
* Modern seekers equipped with `PhaseAnomalyCheck` detect elevated $Q_{\text{anom}}$ and switch elevation tracking to high-angle bias / inertial coasting (mitigating low-altitude dive-ins while degrading vertical accuracy).

### 3.5 Unified Coupling: Terrain Bounce ECM & Cross-Eye Jamming

Because `Monopulse_SumDiff` consumes `RfArrivalCluster`, two major EW techniques fall out with zero changes to the receiver math:

* **Terrain Bounce ECM:** A defending aircraft directs a jammer beam at the mirror point $(x_r, y_r)$ ahead/below itself. Stage `3a` appends a high-amplitude specular arrival at $\theta_{\text{el,mirror}}$ weighted by $\Gamma(\psi)\rho_s$, pulling the victim seeker's $\operatorname{Re}(\Delta/\Sigma)$ downward even when the target's own skin echo is weak.
* **Cross-Eye Jamming:** A defending aircraft with two separated antennas (baseline $b$, e.g., wingtips) appends two coherent repeater arrivals at $\theta_{\text{target}} \pm \frac{b \cos\alpha_{\text{roll}}}{2 R}$ with amplitude ratio $a \approx 1$ and phase offset $\phi \approx \pi$. Passing both into the exact same $\Sigma / \Delta$ equation generates large angular pull-off in $\operatorname{Re}(\Delta/\Sigma)$ while triggering `PhaseAnomalyCheck` via $Q_{\text{anom}}$ when phase/amplitude tolerances drift.

---

## 4. Performance Budget

Multipath stays computationally inexpensive because it executes **only** at the narrow end of the culling funnel and at active-track rates:

| Pipeline Filter | Typical Pairs Retained | Cost per Surviving Pair |
| --- | --- | --- |
| Full emitter-target matrix | 100% | — |
| v1 culling (band + range + aperture + direct LOS) | ~5–15% | Existing v1 cost |
| Low-grazing-angle gate ($\theta_{\text{el}} \lt 1.5\,\theta_{\text{3dB}}$) | ~1–3% (low-alt pairs only) | 2–4 FLOPs |
| Closed-form mirror point + 1 `SampleSurface` tap | ~1–2% | 1 grid lookup + ~15 FLOPs |
| Roughness $\rho_s$ + complex phasor $F$ + 2-arrival $\Sigma/\Delta$ | ~0.5–1.5% | ~30–40 FLOPs |

Running at the **5–10 Hz** active-lock/seeker clock (and **20–60 Hz** only during terminal missile endgame), total CPU overhead for 64 entities remains well under **0.05 ms per frame** in compiled code.

---

## 5. On-Demand Visualization Taps (`VISUALIZATION.md` Alignment)

Because `RfArrivalCluster` and `DebugKind` are computed in Stage `3a`, the paused/live replay inspector can render multipath mechanics lazily only for the currently selected sensor:

* **Playfield 3D Overlay:** Draw the direct ray (`d_1`, solid) and specular bounce ray (`d_2`, dashed via `(x_r, y_r)`), tinted by $\rho_s$ opacity so players immediately see the reflection vanish over forests and glow over calm sea.
* **Stage `3a`–`3c` Inspector Tap:** Plot the vertical lobing factor $\vert{}F\vert{}^4$ vs. altitude/range, display the individual phasors $E_1, E_2$ in the complex plane, and draw the resulting $\operatorname{Re}(\Delta/\Sigma)$ steering bias alongside the `PhaseAnomalyCheck` threshold on $Q_{\text{anom}}$.
* **Stage bypass.** The paused inspector passes `ScratchOptions.DisableSpecularMultipath` to the scratch-world producer before it constructs arrivals. Diagnostic tags are available to visualization only.

---

## 6. Explicit Simplifications and Deferred Effects

To keep the post-v1 spec honest and avoid overclaiming, the Two-Ray model explicitly omits:

* **Earth-curvature divergence factor ($D_{\text{div}}$):** Flat-plane reflection suffices for short/medium tactical ranges; long-range naval/horizon-grazing engagements (greater than ~30–40 km over open sea) will require replacing flat $h_1, h_2$ with effective $4/3$-Earth heights $h'_1, h'_2$ and multiplying $\Gamma$ by the spherical divergence factor.
* **Polarization-dependent Brewster angle:** Omitted until explicit H/V polarization fields are added to `RfEmission` and consumed by `FrontEndReceiver`.
* **Diffuse Gleason/clutter-sheet multipath & knife-edge diffraction:** Rough terrain collapses $\rho_s \to 0$ rather than spawning a distributed multi-facet diffuse return sheet; terrain ridges act as sharp LOS occluders without Fresnel knife-edge diffraction bleed.

---

## 7. Automated Validation & Regression Harness

Before enabling post-v1 multipath in production configs, verify against four deterministic headless unit tests:

1. **v1 Bit-Parity Test:** With multipath disabled, assert that running `Monopulse_SumDiff` on `RfArrivalCluster { Count = 1 }` matches the scalar v1 angle discriminator within $10^{-6}\text{ rad}$ across all scan angles.
2. **Surface Roughness Contrast Test:** Place a target at 30 m AGL, 8 km range, X-band seeker (`3°` beamwidth). Assert strong lobing and elevation error oscillation over `SeawaterCalm` ($\rho_s \gt 0.9$), and clean tracking ($\rho_s \lt 0.05$, elevation bias less than $0.05^\circ$) over `Forest`.
3. **Range-Resolution / Leading-Edge Separation Test:** Increase target altitude until $\Delta d \gt \Delta R$ for a wideband waveform; assert that coherent interference terminates and `LeadingEdgeGate` rejects the delayed specular arrival.
4. **Quadrature Anomaly Parity Test:** Verify $Q_{\text{anom}} = 0$ for all single-arrival targets, and verify $Q_{\text{anom}} \gt 0$ triggers `PhaseAnomalyCheck` both for coherent two-ray multipath ($\Delta\phi = \pi/2$) and two-source Cross-Eye jamming.
