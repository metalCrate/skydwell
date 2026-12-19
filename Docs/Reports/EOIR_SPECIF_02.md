---
title: "Phase 4 EO/IR seeker generations, CPU IIR processing, passive sensors and era matrix"
status: research-note
last_verified: "2026-12-19"
sources:
  - "EOIR_GUARDRAILS.md"
  - "../design/R3C_MISSILE_GUIDANCE_CONTRACT.md"
  - "../CONTRACTS.md"
---

# EOIR_SPECIF_02: Military EO/IR Seeker Generations, Passive Sensors & Historical Capability Boundaries

**Target Architecture:** Skydwell Combat Flight Simulator (C# .NET 8, Deterministic 60–120 Hz Fixed-Step, Zero-Allocation CPU Path)  
**Primary Sources:** J. S. Accetta & D. L. Shumaker / ERIM (*The Infrared & Electro-Optical Systems Handbook*, Vols. 7–8), NAWCWD TP 8347 (*Electronic Warfare and Radar Systems Engineering Handbook*), Open Missile & Avionics Literature (AIM-9B/D/L/M/X, R-3S/R-60/R-73, Stinger POST, IRIS-T, OLS-27/35, PIRATE, AN/AAR-47/54/57, AN/AAQ-37 DAS).

**Core Anti-Anachronism & Blind-Observable Rule:** Physical radiometry (`EOIR_SPECIF_01.md`) is universal across all eras; **signal processing, detector cooling, kinematics, and guidance avionics are strictly era-gated**. A 1958 AIM-9B/R-3S must never inherit modern FPA centroid rejection, INS gravity compensation, or LOAL datalink cueing. Furthermore, all seekers, IRCCM gates, `IIirRasterizer`, and passive sensors operate strictly on a single `EoIrSceneFrame` of blind physical observables (`RadiantPrimitive` intensities, geometry, and `OpticalPathIntegrator` attenuation with $R_\oplus = 6371\text{ km}$ geometric horizon)—never inspecting `EntityHandle`, `EntityKind`, `IsFlare`, `FlareKind`, or `Faction`.

---

## 1. IR Seeker Generations & Signal Processing (Deterministic CPU Models)

### 1.1 Gen 1 (1950s–1960s — Uncooled PbS SWIR, Spin-Scan AM Reticle)
*Representative Systems:* AIM-9B, R-3S (AA-2 Atoll), Firestreak.

* **Detector & Band:** Uncooled Lead Sulfide ($\text{PbS}$), SWIR ($1.8 - 2.8\ \mu\text{m}$), $\text{NEI} \approx 10^{-8} - 10^{-7}\ \text{W}\cdot\text{m}^{-2}$.
* **Why Tail-Aspect Only:** At $2.0 - 2.8\ \mu\text{m}$, ambient airframe skin ($300\text{ K}$) and cool exhaust plumes emit negligible power. Only hot metal turbine/nozzle cavities ($T > 700\text{ K}$) or afterburners exceed $\text{NEI}$, restricting engagement to the aft cone ($\theta < 30^\circ - 45^\circ$).
* **Spin-Scan AM Reticle Mechanics (Wagon-Wheel / Rising-Sun):** A rotating optical chopper wheel ($f_r \approx 70 - 125\text{ Hz}$, spin angular rate $\omega_r = 2\pi f_r$) with $N_s$ alternating opaque/transmissive spokes over half the disk and a $50\%$ gray neutral-density sector over the other half modulates a point-source target at normalized radius $r_k \in [0, 1]$ and azimuth $\phi_k$ inside the IFOV ($\approx 2.5^\circ - 4.0^\circ$).
* **Blind Deterministic CPU Model (Polar Reticle Summation):** Given all visible primitives $k$ within $\theta_k \le \text{FOV}/2$ (zero `EntityHandle` or `IsFlare` inspection), with polar boresight coordinates $(r_k, \phi_k)$ normalized to reticle radius:
  $$
  \mathbf{e}_{\text{AM}} = \frac{\sum_k E_k\, w_{\text{dead}}(r_k)\, r_k \begin{bmatrix} \cos\phi_k \\ \sin\phi_k \end{bmatrix}}{\max\!\left(\sum_k E_k\, w_{\text{dead}}(r_k),\; E_{\text{noise}}\right)}, \qquad w_{\text{dead}}(r_k) = \operatorname{clamp}\!\left(\frac{r_k - r_{\text{dead}}}{r_{\text{lin}} - r_{\text{dead}}},\; 0,\; 1\right)
  $$
  where $w_{\text{dead}}(r_k)$ models the central dead-zone and linear modulation zone. Gimbal precession command is $\dot{\boldsymbol{\theta}}_{\text{cmd}} = \operatorname{clamp}(K_g \mathbf{e}_{\text{AM}},\; \dot{\theta}_{\max})$.
  * *Modulated Arc-Lamp DIRCM Pull:* If an in-band modulated arc-lamp DIRCM source $j$ transmits carrier modulation at reticle spin frequency $\omega_r$ with phase offset $\Delta\phi_{\text{jam}}(t)$, it adds a rotating false vector $E_{j,\text{mod}} [\cos(\phi_j + \Delta\phi_{\text{jam}}(t)),\ \sin(\phi_j + \Delta\phi_{\text{jam}}(t))]^T$ to the numerator, pulling the demodulated centroid off the aircraft even when physically colocated with the fuselage.
* **Vulnerability & Hard Limits:**
  * **Zero IRCCM:** A single MTV flare ($E_{\text{flare}} \gg E_{\text{tgt}}$ in SWIR) or the solar disk within $15^\circ - 20^\circ$ immediately captures $\mathbf{e}_{\text{AM}}$.
  * **Gimbal & Slew:** Max gimbal $\theta_{\text{gimbal}} \approx 25^\circ - 28^\circ$; slow gyro-precession track rate $\dot{\theta}_{\max} \approx 10^\circ - 15^\circ/\text{s}$ (high-$g$ crossing targets exceed $\dot{\theta}_{\max}$ or hit mechanical gimbal stops and break lock cleanly).
  * **Guidance & Avionics (What It Did NOT Have):** No vertical gyro, **no gravity bias/compensation** (exhibits physical $-g$ sag), no range ($R$) or time-to-go ($t_{\text{go}}$), no INS, and LOBL-only caged boresight pre-launch. Uses `OrdnanceTrackKind.AngleRateOnly` with `OrdnanceNavigationSuite.None`, `OrdnanceHandoffMode.LoblFovOnly`, `0.0 Hz` continuous analog seeker clock, and either `OrdnanceGuidanceLaw.PurePursuit` or `OrdnanceGuidanceLaw.AngleOnlyPn` ($a_c = N' V_{\text{nom}} \dot{\lambda}$ requiring `NominalClosingSpeedMps > 0`).

### 1.2 Gen 2 (1970s–1980s — Cooled InSb MWIR, Con-Scan FM & Rosette Scan)
*Representative Systems:* AIM-9L/M, R-60M, R-73 (early), Magic 2.

* **Detector & Band:** Cryogenically cooled Indium Antimonide ($\text{InSb}$, $77\text{ K}$), MWIR ($3.5 - 4.8\ \mu\text{m}$), $\text{NEI} \approx 5 \times 10^{-11} - 2 \times 10^{-10}\ \text{W}\cdot\text{m}^{-2}$.
* **All-Aspect Capability:** Sensitive to the $4.3\ \mu\text{m}$ $\text{CO}_2$ exhaust plume (split into core self-absorbed `MWIR_Plume` and continuum `MWIR_Cont` channels across beam/front-quarter) and supersonic aerodynamic skin heating ($M > 0.9$).
* **Con-Scan FM Reticle & Rosette Scan:**
  * *Con-Scan FM (AIM-9L/M):* Stationary spoked reticle with a nutating mirror sweeping the target in a circle. Off-axis targets produce Frequency Modulation (FM) rather than AM, eliminating the central dead-zone and rejecting uniform extended clouds.
  * *Pseudo-Imaging Rosette Scan (R-73, Stinger):* Two counter-rotating prisms trace a multi-petal rosette pattern with a small instantaneous IFOV ($\approx 0.2^\circ - 0.5^\circ$) inside a wider total FOV ($\approx 2.5^\circ - 4.0^\circ$), spatially resolving separated objects into distinct temporal pulses.
* **Kinematic IRCCM (Blind CPU State-Machine Model):**
  1. **Dual-Trigger Brightness-Jump & Centroid-Jump Gate:** Evaluate total in-gate irradiance $E_{\text{gate}}(t) = \sum_{k \in \text{gate}} E_k$ and instantaneous centroid jump $\Delta\theta = \|\mathbf{e}(t) - \mathbf{e}(t - \Delta t)\|$. Trigger **Coast-and-Memory** if:
     $$
     \frac{E_{\text{gate}}(t) - E_{\text{track}}(t^-)}{E_{\text{track}}(t^-)} > \eta_{\text{jump}} \quad (\text{typically } 1.5 - 3.0) \qquad \text{OR} \qquad \Delta\theta > \theta_{\text{step}}
     $$
  2. **Track-Rate Memory (Coast & Narrowed Rosette Gate):** Upon trigger, freeze $\dot{\boldsymbol{\theta}}_{\text{gimbal}} = \dot{\boldsymbol{\theta}}_{\text{mem}}$ for $t_{\text{coast}} \in [0.4,\ 1.2]\text{ s}$ and shrink the electronic rosette dwell gate to $\theta_{\text{narrow}}$ (from $\sim 3.5^\circ$ acquisition down to $1.0^\circ - 1.5^\circ$) while aerodynamic drag decelerates the flare out of the gate; reacquire the first post-coast peak closest to the extrapolated trajectory.
* **Countermeasure Mechanics:**
  * A single MTV flare fails when dispensed outside the angular/kinematic gate or without a throttle chop + orthogonal break turn.
  * **Lamp-Based DIRCM (e.g., ALQ-144):** Exploits the reticle's mechanical nutation/spin frequency $\omega_r = 2\pi f_r$. Subject to the full DIRCM physical kill chain (Section 2.4), if in-band lamp energy modulated near $\omega_r$ with phase offset $\Delta\phi_{\text{jam}}(t)$ reaches the seeker above $J/S$ threshold, it injects the rotating false vector $E_{j,\text{mod}} [\cos(\phi_j + \Delta\phi_{\text{jam}}(t)),\ \sin(\phi_j + \Delta\phi_{\text{jam}}(t))]^T$ that drives the gimbal off-target.

### 1.3 Gen 3 (1980s–1990s — Two-Color / Dual-Band & Crossed-Array)
*Representative Systems:* Stinger POST (MWIR/Near-UV), Igla-S (MWIR/SWIR), Mistral, late R-73M / R-27T.

* **Dual-Band Spectral Discrimination:** Simultaneously measures target irradiance in two channels per resolved rosette petal or crossed-array dwell $m$:
  * **MWIR + SWIR (e.g., Igla-S, late R-73M):** MWIR ($3.5 - 5.0\ \mu\text{m}$) paired with SWIR ($1.8 - 2.8\ \mu\text{m}$).
  * **MWIR + Near-UV (`0.30–0.38 µm`, e.g., Stinger POST):** MWIR ($4.1 - 4.4\ \mu\text{m}$) paired with **Near-UV (`0.30–0.38 µm`, UV-A/B)**—**NOT** solar-blind UV-C (`0.25–0.28 µm`) used by MAWS. Because daytime Rayleigh scattering makes the clear sky bright in Near-UV, an aircraft silhouette blocks sky radiance and produces a **negative-contrast UV shadow** ($\Delta E_{\text{NearUV}} < 0$), whereas a $\sim 2100\text{ K}$ MTV flare emits positive UV-A/B ($\Delta E_{\text{NearUV}} > 0$). At **night**, ambient sky Near-UV vanishes, so the UV discriminant drops out and Stinger POST falls back to MWIR + rosette kinematic gating.
* **Exact Per-Dwell Spectral Ratio Math:** For each resolved dwell $m$ in the gate, compute:
  $$
  R_m = \frac{E_{m,\text{MWIR}}}{\max(E_{m,\text{SWIR}},\; \epsilon_{\text{noise}})}
  $$
  * **Turbofan / Jet Plume ($T \approx 600 - 900\text{ K}$ MIL):** $R_m \approx 2.5 - 8.0$ (MWIR-dominant).
  * **MTV Flare ($T \approx 2100\text{ K}$):** $R_m \approx 0.45 - 0.70$ (SWIR-dominant).
  * **Rejection Rule:** Reject dwell $m$ as a hot-blackbody decoy if $R_m < R_{\text{MTV}}$ (typical threshold $R_{\text{MTV}} \approx 1.3 - 1.6$).
* **Cueing, Avionics & Vulnerability:** Late Gen 3 seekers support HMS/radar off-boresight cueing ($\pm 45^\circ - 60^\circ$) and optional basic inertial reference / lead-bias while remaining **LOBL-only** (no mid-course datalink LOAL). They defeat standard MTV flares by spectrum, but remain vulnerable to **pyrophoric / spectral-matched flares** ($T \approx 1050 - 1250\text{ K}$, $R_m \approx 2.0 - 4.5$) combined with kinematic maneuvers, and—for Near-UV seekers—to night engagements where Near-UV sky contrast is absent.

### 1.4 Gen 4 (2000s–Present — Imaging Infrared / IIR FPA)
*Representative Systems:* AIM-9X, IRIS-T, ASRAAM, Python-5, MICA-IR.

* **Detector:** Physical Gen 4 seekers use cooled $128 \times 128$ or $256 \times 256$ $\text{InSb}$ / $\text{HgCdTe}$ Focal Plane Arrays (FPA), $\text{NETD} \approx 20\text{ mK}$, $\text{NEI} \approx 10^{-11}\ \text{W}\cdot\text{m}^{-2}$, with no mechanical reticle (100% immune to lamp-based reticle jammers).
* **Deterministic Zero-Alloc $64 \times 64$ CPU `IIirRasterizer`:** Skydwell models physical $128 \times 128$–$256 \times 256$ FPA seekers via a deterministic **$64 \times 64$ `float` / `Vector256<float>` CPU software rasterizer** (`N = 64`, 4,096 pixels, `IFOV_px = FOV_total / 64`) running at realistic seeker frame rate ($30 - 60\text{ Hz}$, i.e., every 2nd–4th tick of a $120\text{ Hz}$ physics step) using pre-allocated `SeekerScratch` / `stackalloc` buffers (**0 B** GC allocation, $\sim 20 - 35\ \mu\text{s}$ per frame):
  1. **Stage 1 — Analytical Background Fill ($O(N^2)$, SIMD `Vector256<float>`):** For each pixel $(x, y)$, compute ray elevation $\text{el}(x, y)$ and sun angle $\psi(x, y)$; set `radBuf[i] = L_bg_sensor(el, psi) * Omega_IFOV` and `zBuf[i] = float.PositiveInfinity`.
  2. **Stage 2 — Opaque Solid Primitives (Fuselage capsules, wings, nozzle cavity, opaque cloud blobs):** Sort primitives deterministically by `(range_m, primitiveSlotIndex)` and project to pixel space `(u, v, r_px)`.
     * If `r_px < 0.75` (unresolved sub-pixel): compute exact fractional weights `w00, w10, w01, w11` ($\sum = 1.0$) over the $2 \times 2$ quad and replace proportional pixel area (`Omega_prim / Omega_IFOV`) using a Z-test against `zBuf`.
     * Else (resolved): run an integer bounding-box scanline loop with strict top-left fill rule; where `z < zBuf[i]`, update `zBuf[i] = z` and `radBuf[i] = (tau_R * L_prim + L_path) * Omega_IFOV`.
  3. **Stage 3 — Optically Thin Emissive Primitives (Exhaust plumes, flare fireballs):** Do **not** write `zBuf`. If `r_px < 0.75`, perform an energy-conserving $2 \times 2$ bilinear splat into `radBuf` where `z < zBuf[i]`; else scanline-additive blend `(tau_R * L_emissive * Omega_IFOV)` where `z < zBuf[i]`.
  4. **Stage 4 — In-Band DIRCM Injection (if missile illuminated):** Add `E_jam * PSF_dircm(u_src, v_src)` into `radBuf` around the DIRCM turret angular coordinates (gated by turret FOR, `OpticalPathIntegrator`, band match, jitter, and dome attenuation).
  5. **Stage 5 — Separable $3 \times 3$ Optical PSF + Deterministic Noise + Saturation/Blooming:** Convolve `radBuf` with the fixed separable $3 \times 3$ kernel `[0.25, 0.5, 0.25]` (horizontal then vertical). Add deterministic seeded PRNG Gaussian noise scaled by `sqrt(NEI_read^2 + k_blip * radBuf[i])`. Clamp well capacity at `E_sat`: if `radBuf[i] > E_sat`, set `excess = radBuf[i] - E_sat`, `radBuf[i] = E_sat`, and spill `excess` symmetrically along the column $\pm k$ pixels with `0.65^k` decay until depleted.
  6. **Stage 6 — Blind Tracker Frontend (Zero `EntityHandle` / Entity IDs):** Compute local adaptive threshold $T = \operatorname{median}(\text{radBuf}) + k_{\text{sig}} \cdot \operatorname{MAD}(\text{radBuf})$. Run fixed-stack connected-component labeling (max 16 blobs) on `|radBuf[i] - bg_est| > T` (preserving negative contrast). Associate blobs to the previous frame's reference template via $9 \times 9$ Normalized Cross-Correlation (NCC) + predicted kinematic gate. If **$> 60\%$** of pixels hit `E_sat` (DIRCM dazzle), enter INS coast.
* **Emergent Failure Modes (Zero Hardcoded RNG):**
  * *Spatially Separated Flares:* Segmented into separate CCL blobs with incompatible area/shape/kinematics $\implies$ ignored without consulting `IsFlare`.
  * *Overlapping Flares (Bloom/Occlusion):* When a dense flare salvo physically overlaps the aircraft's pixel footprint in the $64 \times 64$ frame, CCL merges them into one blob, dropping $9 \times 9$ NCC correlation (`NCC < 0.65`) and inducing nonzero break-lock probability.
  * *In-Band Laser DIRCM:* In-band beam irradiance exceeds `E_sat`, triggering `0.65^k` vertical column bloom across the $64 \times 64$ grid; once $> 60\%$ of pixels saturate, NCC collapses and the tracker enters INS coast.
  * *Dense Cloud / Low $\Delta T$:* Contrast drops below $T$, losing all segmented blobs.

### 1.5 Cryogenic Cooling, Gimbal Break-Lock, Launch Modes & `SimCore` Alignment
* **Coolant Supply (Era-Gated):**
  * *Finite Gas Bottle (Gen 2 / Early Gen 3 — AIM-9D/L/M, R-60):* Joule–Thomson open-cycle $\text{N}_2$ or Argon bottle mounted in the launch rail (LAU-7) or missile body ($t_{\text{cool}} \approx 45 - 120\text{ min}$ on rail; $30 - 60\text{ s}$ post-launch). Decrements whenever powered/uncaged; upon depletion, the detector warms to $295\text{ K}$ and $\text{NEI}$ degrades to uncooled levels (collapsing detection range by $> 75\%$).
  * *Closed-Cycle Stirling Cooler (Gen 4 — AIM-9X, IRIS-T):* Electrically powered by aircraft bus; unlimited captive-carry endurance.
* **Physical Gimbal Limits & Break-Lock:** Every seeker clamps gimbal deflection to $\theta_{\text{gimbal,max}}$ and angular rate to $\dot{\theta}_{\max}$ per tick; if slew saturation or a mechanical gimbal stop causes the tracked centroid to exit the IFOV, lock breaks cleanly.
* **Uncaging & Lock Modes:**
  * *LOBL (Lock-On Before Launch — Gen 1–3):* Seeker must achieve $\text{SNR} \ge \text{SNR}_{\text{lock}}$ on the rail before launch; Gen 1 is caged boresight pre-launch, while Gen 2–3 support radar/HMS uncaged slaving up to $\theta_{\text{gimbal,max}}$.
  * *LOAL (Lock-On After Launch — Gen 4 Only):* Missile launches using onboard 3-axis IMU/INS + mid-course datalink (Link-16 / dedicated RF uplink) toward a predicted basket, uncaging and acquiring via IIR once within range/FOV.
* **Skydwell `SimCore` Guidance Alignment:** `SimCore` already implements the range-free guidance primitives needed for era-faithful IR ordnance (`Docs/design/R3C_MISSILE_GUIDANCE_CONTRACT.md`): `OrdnanceTrackKind.AngleRateOnly`, `OrdnanceNavigationSuite` (`None`, `VerticalGyro`, `Ins`, `InsGnss`), `OrdnanceGuidanceLaw` (`PnApn`, `AngleOnlyPn`, `PurePursuit`), `OrdnanceHandoffMode.LoblFovOnly`, `0.0 Hz` continuous analog seeker clock (valid over `[0.0, 240.0] Hz`), and `NominalClosingSpeedMps`. Under PN-like laws (`PnApn` or `AngleOnlyPn`), passive IR `AngleRateOnly` tracks require usable positive closure (`ClosingSpeedMps > 0` or `NominalClosingSpeedMps > 0`) per `OrdnanceDynamics.AngleRateTrackHasUsablePnClosure` (otherwise the guidance track is withheld and steering commands stay zero; `PurePursuit` requires no closing speed).

---

## 2. Airborne & Ground Passive EO/IR Warning, Search & DIRCM Systems

### 2.1 IRST (Infrared Search & Track)
*Representative Systems:* OLS-27/35 (Su-27/35), PIRATE (Typhoon), OSF (Rafale), EOTS (F-35).

* **Body-Frame FOR & Airframe Masking:** Every candidate LOS vector is transformed into sensor mounting body coordinates and tested against explicit azimuth/elevation FOR bounds plus airframe occlusion (e.g., nose-mounted IRST $\pm 60^\circ\text{ Az}$, $+60^\circ / -15^\circ\text{ El}$, blind aft of the nose cone; ventral pod masked above the wing plane)—never $360^\circ \times 180^\circ$ spherical coverage.
* **Optical Horizon & True Background Termination:** Queries `OpticalPathIntegrator` using geometric spherical Earth radius $R_\oplus = 6371\text{ km}$ (never the 4/3-Earth RF horizon) and true ray-termination background radiance $L_{\text{bg@R}}$ (clear sky vs. cloud deck vs. terrain intersection, never a `los.Z < 0` heuristic), preserving signed contrast $\Delta E$.
* **Bearing-Only Measurements & Skydwell `RangeM` Contract:** Outputs strictly **Azimuth and Elevation** $(\psi, \theta)$ with angular noise $\sigma_\theta \approx 0.2 - 1.0\text{ mrad}$ ($0.01^\circ - 0.06^\circ$). In Skydwell's `DetectionMeasurement` contract (`SimCore/RfContracts.cs`), `MeasurementMask` excludes `Range` and masked-out `RangeM` carries **`0.0`** (never `NaN` or `Infinity`) and is omitted from Kalman innovation $H/R$. Range is obtained **only** via:
  1. Co-aligned **Laser Rangefinder (LRF)** (effective $R \le 10 - 20\text{ km}$, two-way $\tau^2$ extinction, simultaneously illuminating any target LWR within optical path and LWR FOR).
  2. **Passive Kinematic Ranging** (modern Gen 4 ownship maneuver triangulation exceeding cross-range observability threshold) or **Multi-Ship Datalink Triangulation** (exchanging bearing-only tracks via Link-16/MADL).
* **Clutter & Stealth:** Look-up against cold zenith sky yields maximum range ($50 - 100+\text{ km}$ vs. AB, $30 - 60\text{ km}$ vs. MIL/supercruise). Look-down against warm terrain/sunlit clouds reduces range by $40\% - 70\%$. **Zero RF emissions**—100% invisible to enemy RWR.

### 2.2 MAWS (Missile Approach Warning System)

| MAWS Type | Representative Systems | Band, Body-Frame FOR & Physics | Clutter & Confirmation Latency | Post-Burnout (Coasting Missile) |
| :--- | :--- | :--- | :--- | :--- |
| **UV-C MAWS** | AN/AAR-47, AAR-54, AAR-57 (CMWS) | Solar-blind **UV-C (`0.25–0.28 µm`)** photocathode. Typically 4-sensor horizontal belt ($\pm 45^\circ\text{ El}$) with **zenith/nadir blind cones** and airframe masking. | Near-zero solar/terrain clutter; high $P_d$ ($>95\%$) at $5 - 15\text{ km}$ during boost. | **Completely Blind.** $I_{\text{UVC}} \to 0$ within $0.1 - 0.2\text{ s}$ of motor burnout. Cannot warn of long-range coasting AAMs/SAMs. |
| **IR / Imaging MAWS** | AN/AAQ-37 DAS (F-35), MIRAS | MWIR (`3–5 µm`) wide-FOV staring FPAs. Multi-aperture distributed array (e.g., 6-aperture DAS for spherical coverage), evaluated in **body-frame FOR with airframe masking**—not an unmasked $4\pi\text{ sr}$ sphere. | High solar glint, sunlit broken cloud-edge, and ground clutter; requires $K$-of-$N$ kinematic confirmation (**$1.0 - 2.5\text{ s}$ latency** from ignition). | **Retains Track.** Detects aerodynamic skin heating ($M = 2.5 - 4.0$) of coasting missiles at $5 - 20\text{ km}$ depending on aspect/clutter. |

### 2.3 LWR (Laser Warning Receiver)
*Representative Systems:* AN/AVR-2A/B, L-140 Otklik.

* **Detection Scope:** Detects Nd:YAG ($1.064\ \mu\text{m}$), Er:Glass ($1.54\ \mu\text{m}$), and $\text{CO}_2$ ($10.6\ \mu\text{m}$) laser rangefinders, target designators, beam-riders (e.g., Vikhr, Starstreak), and MWIR DIRCM beams—subject to explicit receiver wavelength band match and body-frame quadrant FOR.
* **Signal Classification:** Measures wavelength band, **Pulse Repetition Frequency (PRF)** (e.g., $1 - 2\text{ Hz}$ LRF single-shot vs. $10 - 20\text{ Hz}$ STANAG 3733 coded designator vs. kHz beam-rider/DIRCM), and Angle-of-Arrival (AoA) across $4 - 6$ quadrants (typical accuracy $\pm 15^\circ - 45^\circ$).
* **Geometry & Attenuation:** Triggers **only** on physical mainlobe beam intersection ($\theta_{\text{beam}} \approx 0.2 - 2.0\text{ mrad}$) or close near-miss aerosol scatter spillover—never by inspecting `LaserTargetHandle`. Subject to `OpticalPathIntegrator` geometric horizon and Beer–Lambert / cloud extinction $\tau(\lambda, R)$.

### 2.4 DIRCM Physical Kill Chain (No Instantaneous 360° Bubble)
DIRCM never acts as a spherical probability modifier. Every engagement traverses the full physical chain:
1. **MAWS Cueing:** Platform MAWS must detect and confirm the missile track (subject to body-frame FOR/blind cones, UV-C burnout blindness, or IR MAWS $1.0 - 2.5\text{ s}$ confirmation latency).
2. **Turret Geometry & Capacity:** Missile bearing must lie inside an available DIRCM turret's body-frame FOR (masked by fuselage/wings); the turret must slew at finite rate $\dot{\theta}_{\text{turret}}$ to point within tracking jitter, engaging **one** missile per turret at a time.
3. **Path & Band Match:** Beam propagates through `OpticalPathIntegrator` (clouds and geometric horizon block DIRCM symmetrically with target signals) and affects only seekers whose spectral passband overlaps the DIRCM laser/lamp wavelength.
4. **Jitter, Dome Attenuation & Seeker Injection:** Irradiance $E_{\text{jam},b}$ undergoes correlated AR(1) pointing jitter $\exp(-2\delta\theta_{\text{jit}}^2 / \theta_{\text{div}}^2)$ and seeker dome attenuation $T_{\text{dome}}(\alpha_{\text{obs}}) = \cos^{1.5}(\alpha_{\text{obs}})$, then feeds directly into the Gen 1–2 reticle demodulator (lamp modulation) or Gen 4 `IIirRasterizer` Stage 4–6 saturation/bloom pipeline.

---

## 3. Historical Era Capability Matrix (What Each Era Did / Did NOT Have)

| Capability / Attribute | Gen 1 (1950s–1960s)<br>*AIM-9B, R-3S* | Gen 2 (1970s–1980s)<br>*AIM-9L/M, R-60M, R-73* | Gen 3 (1980s–1990s)<br>*Stinger POST, Igla-S, R-73M* | Gen 4 / 4+ (2000s–2020s)<br>*AIM-9X, IRIS-T, Python-5* |
| :--- | :--- | :--- | :--- | :--- |
| **Detector & Cooling** | Uncooled $\text{PbS}$ ($295\text{ K}$) | Cooled $\text{InSb}$ ($77\text{ K}$, finite $\text{N}_2$/Ar bottle) | Cooled Dual-Band $\text{InSb}$/$\text{PbS}$ or MWIR/Near-UV ($77\text{ K}$) | Cooled $\text{InSb}$/$\text{HgCdTe}$ FPA ($77\text{ K}$, Stirling) |
| **Spectral Band** | SWIR ($1.8 - 2.8\ \mu\text{m}$) | MWIR ($3.5 - 4.8\ \mu\text{m}$) | Dual-Band: MWIR + SWIR or **MWIR + Near-UV (`0.30–0.38 µm`)** *(vs. MAWS UV-C `0.25–0.28 µm`)* | MWIR ($3 - 5\ \mu\text{m}$) or Dual-Band IIR |
| **Engagement Aspect** | **Tail-Only** ($\theta < 35^\circ$) | **All-Aspect** (plume + skin) | **All-Aspect** | **All-Aspect** (including low-$\Delta T$ targets) |
| **Signal Processing** | Spin-Scan AM Reticle | Con-Scan FM / Rosette Scan | Dual-Band Ratio + Rosette/Crossed-Array | Physical $128^2$–$256^2$ FPA (`IIirRasterizer` $64 \times 64$ `Vector256<float>` CPU) |
| **IRCCM** | **NONE** | Dual-Trigger Kinematic (rise/jump gate, $0.4\text{–}1.2\text{ s}$ coast, $\theta_{\text{narrow}}$) | Spectral Ratio ($R_m = E_{m,\text{MWIR}}/\max(E_{m,\text{SWIR}}, \epsilon_{\text{noise}})$ or Near-UV day negative contrast) + Kinematic | Spatial Silhouette (16-blob CCL + $9 \times 9$ NCC) + Kinematic + Spectral |
| **Gimbal / Track Rate** | $\pm 25^\circ\text{–}28^\circ$ / $10^\circ - 15^\circ/\text{s}$ | $\pm 40^\circ$ / $20^\circ - 35^\circ/\text{s}$ | $\pm 45^\circ - 60^\circ$ / $35^\circ - 50^\circ/\text{s}$ | $\pm 75^\circ - 90^\circ$ (HOBS) / $60^\circ - 100^\circ/\text{s}$ |
| **INS / Gravity Comp** | **NONE** (No vertical gyro, no $t_{\text{go}}$) | Analog/Digital PN; basic lead bias | Digital PN; optional basic inertial reference / lead-bias (late Gen 3) | Full 3-Axis IMU/INS, Gravity Comp, Optimal PN |
| **Launch Modes** | LOBL Only (Caged Boresight) | LOBL Only (Radar/HMD slave) | LOBL Only (HMS/radar off-boresight cueing $45^\circ\text{–}60^\circ$) | **LOBL + LOAL** (Datalink mid-course cueing) |
| **`SimCore` Mapping** | `AngleRateOnly`, `None`, `AngleOnlyPn`/`PurePursuit`, `LoblFovOnly`, `0.0 Hz` | `AngleRateOnly`, `None`/`VerticalGyro`, `AngleOnlyPn`, `LoblFovOnly`, `0.0 Hz` | `AngleRateOnly`, `VerticalGyro`/`Ins` (late), `AngleOnlyPn`, `LoblFovOnly` | `AngleRateOnly` (terminal) / `Cartesian3D` (LOAL), `Ins`/`InsGnss`, `PnApn` |
| **Primary Vulnerability** | Single MTV flare, sun ($20^\circ$), clouds, high-$g$ turn | Lamp DIRCM (reticle $\omega_r$), flare salvo + chop + turn | Spectral/pyrophoric flares + kinematic maneuver; night loss of Near-UV contrast | Laser DIRCM ($> 60\%$ `E_sat` bloom $\to$ coast), overlapping flare salvo, dense clouds |

---

## 4. Phase 4 Exit-Gate Validation Criteria (Automated Unit & Closed-Loop Tests)

Skydwell's automated CI test suite (`SimTests`) must pass the following quantitative positive and negative-assertion gates before Phase 4 sign-off:

1. **Detection Range Sanity (Clear Air, $h = 5\text{ km}$, Look-Up Zenith Sky, $\text{SNR} \ge 6.0$):**
   * *Gen 1 (AIM-9B) vs. Cold War Turbojet (MIL, Rear $\theta = 0^\circ$):* $R_{\text{lock}} \in [2.5,\ 5.5]\text{ km}$.
   * *Gen 1 (AIM-9B) vs. Cold War Turbojet (MIL, Front $\theta = 180^\circ$):* $R_{\text{lock}} = 0\text{ km}$ (strictly no front-aspect lock).
   * *Gen 2 (AIM-9L) vs. Fighter (MIL, Front $\theta = 180^\circ$, $M = 0.9$):* $R_{\text{lock}} \in [3.5,\ 7.5]\text{ km}$.
   * *Gen 2 (AIM-9L) vs. Fighter (Full AB, Rear $\theta = 0^\circ$):* $R_{\text{lock}} \in [14.0,\ 22.0]\text{ km}$.
   * *Modern IRST (OLS-35/PIRATE) vs. Fighter (MIL, Front, $M = 1.5$ Supercruise):* $R_{\text{det}} \in [35.0,\ 65.0]\text{ km}$.
   * *Modern IRST vs. Fighter (Full AB, Rear):* $R_{\text{det}} \in [75.0,\ 120.0]\text{ km}$.

2. **Flare-to-Aircraft Intensity & Spectral Ratio Gates:**
   * *MTV Flare vs. MIL Turbofan (MWIR):* $I_{\text{MTV}} / I_{\text{jet,MIL}} \in [5.0,\ 25.0]$ at peak burn ($t = 0.5\text{ s}$).
   * *Two-Color Spectral Ratio ($R_m = E_{m,\text{MWIR}} / \max(E_{m,\text{SWIR}}, \epsilon_{\text{noise}})$):*
     * MTV Flare ($2100\text{ K}$): $R_m \in [0.45,\ 0.70] < R_{\text{MTV}}\ (1.3\text{–}1.6) \implies$ **Rejected by Gen 3**.
     * Pyrophoric/Spectral Flare ($1100\text{ K}$): $R_m \in [2.0,\ 4.5] > R_{\text{MTV}}\ (1.3\text{–}1.6) \implies$ **Passes Gen 3 spectral gate**.

3. **Closed-Loop IRCCM & Countermeasure Gates (100-Run Deterministic Seed Sweep):**
   * *Gen 1 vs. Single MTV Flare (in-FOV):* Decoy capture rate $\ge 90\%$.
   * *Gen 2 (Kinematic IRCCM) vs. Single MTV Flare (target remains in AB, no turn):* Decoy capture rate $\le 15\%$.
   * *Gen 4 (`IIirRasterizer`) vs. Spatially Separated Flare Salvo ($> 5\text{ pixels}$ separation):* Decoy capture rate $\le 5\%$.
   * *Gen 4 (`IIirRasterizer`) vs. In-Band Laser DIRCM ($E_{\text{DIRCM}} > 10^{-2}\ \text{W/m}^2$):* Pixel saturation **$> 60\%$** of $64 \times 64$ grid (`E_sat` clamp + `0.65^k` column bloom); tracker enters INS coast within $0.3\text{ s}$ (aligned with Stage 6).

4. **Mandatory Negative-Assertion Gates:**
   * *Gen 1 Caged-Boresight / Tail-Only Gate:* AIM-9B / R-3S at $2.0\text{ km}$ head-on against a Mach 0.85 MIL-power target must return `Tone = False` (SWIR contrast $\text{SNR} < 2.0$) and cannot uncage prior to launch.
   * *Gen 4 Silhouette-Overlap Seduction Gate:* Gen 4 IIR seeker tracking a target that dumps 4 spectral flares while pulling a $6\text{ G}$ turn such that flares physically overlap the aircraft's pixel footprint in the $64 \times 64$ frame must exhibit measurable correlation drop (`NCC < 0.65`) and nonzero break-lock probability.
   * *IR MAWS Clutter & Confirmation Latency Gate:* An IR MAWS (DAS class) must exhibit $1.0 - 2.5\text{ s}$ track-confirmation latency from missile ignition and an elevated detection threshold over sunlit broken clouds compared to clear-sky look-up.

5. **Cloud Extinction & Burnout Gates:**
   * *Dense Cumulus ($\text{LWC} = 0.5\text{ g/m}^3$, $\beta_{\text{MWIR}} \approx 65\text{ km}^{-1}$):* Path length $L = 120\text{ m}$ yields optical depth $\tau_{\text{opt}} \ge 7.0$ ($\tau < 10^{-3}$) $\implies$ **Absolute EO/IR track loss** (for targets, flares, DIRCM, and LWR symmetrically) while X-band radar retains $\tau_{\text{RF}} > 0.99$.
   * *UV-C MAWS Post-Burnout:* At $t = t_{\text{burnout}} + 0.3\text{ s}$, UV-C irradiance drops $> 40\text{ dB}$; UV-C MAWS drops track while IR MAWS (DAS) retains track on the $M = 3.0$ coasting missile.

6. **Performance & Zero-Allocation Gate (C# .NET 8):**
   * `GC.GetAllocatedBytesForCurrentThread()` delta across 1,000 ticks of 16 active seekers (including 4 `IIirRasterizer` $64 \times 64$ instances) + 2 IRSTs + 4 MAWS = **$0\text{ bytes}$**.
   * Bit-exact determinism across two independent runs with identical RNG seed.
