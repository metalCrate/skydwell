This reference brief consolidates publicly available military radar engineering theory—anchored to **NAWCWD TP 8347** (*Electronic Warfare and Radar Systems Engineering Handbook*), **Stimson** (*Introduction to Airborne Radar*), **Richards** (*Fundamentals of Radar Signal Processing*), **ITU-R P.676 / P.834**, and public fire-control radar manuals (e.g., AN/APG-66/68)—mapped directly onto Skydwell's Phase 3 composable RF/EW pipeline.

---

## 1. Propagation, Geometry & Core RF Equations (`RfMath` & Culling)

### Effective Horizon & Path Geometry

* **4/3-Earth RF Horizon (ITU-R P.834):** Standard tropospheric refraction bends RF rays downward, modeled by an effective Earth radius $R_e = k \cdot R_{\oplus} = \frac{4}{3} \times 6371\text{ km} \approx 8495\text{ km}$. Radio line-of-sight distance between heights $h_1, h_2$ is:

$$R_{\text{LOS}} \approx \sqrt{2 R_e h_1} + \sqrt{2 R_e h_2}$$


* **Atmospheric Attenuation (ITU-R P.676):** Two-way path loss $L_{\text{atm}}(R, f, h) = 10^{0.2 \int \gamma(f, h)\,ds}$ (oxygen absorption band near 60 GHz, water-vapor peak at 22 GHz, plus rain fade above X-band). For v1, a lightweight tabulated specific-attenuation curve $\gamma(f, h)$ in dB/km integrated over altitude keeps Phase 3 zero-alloc and physically grounded.

### One-Way & Two-Way Radar Equations (NAWCWD TP 8347)

* **One-Way Received Power (RWR / ESM / Jammer-to-Radar):**

$$P_r = \frac{P_t G_t(\theta_t, \phi_t) G_r(\theta_r, \phi_r) \lambda^2}{(4\pi R)^2 L_t L_r L_{\text{atm}} L_{\text{pol}}}$$


* **Two-Way Monostatic Skin Return:**

$$P_r = \frac{P_t G_t G_r \lambda^2 \sigma}{(4\pi)^3 R^4 L_{\text{sys}} L_{\text{atm}}^2}$$



*(Bistatic / semi-active missiles replace $R^4$ with $R_{\text{Tx}}^2 R_{\text{Rx}}^2$ and use bistatic RCS $\sigma_b$.)*
* **Receiver Thermal Noise Floor & SNR:**

$$N_0 = k_B T_0 F_n B_n, \qquad \text{SNR}_{\text{coh}} = \frac{P_r \cdot G_p}{N_0}$$



where $k_B = 1.380649 \times 10^{-23}\text{ J/K}$, $T_0 = 290\text{ K}$, $F_n$ is receiver noise figure, $B_n$ is receiver bandwidth, and $G_p$ is coherent pulse-compression + Doppler-FFT processing gain ($\approx N_{\text{pulses}} \cdot \text{PCR}$).
* **Self-Screening Jamming-to-Signal Ratio ($J/S$) & Burn-Through Range ($R_{\text{BT}}$):**

$$\frac{J}{S} = \frac{P_j G_{ja} (4\pi) R^2}{P_t G_t \sigma} \cdot \frac{B_r}{B_j} \cdot \frac{1}{L_{\text{pol}}}$$


$$R_{\text{BT}} = \sqrt{\frac{P_t G_t \sigma (B_j / B_r)}{4\pi P_j G_{ja} (J/S)_{\min}}}$$



Notice that $\lambda$ cancels out in monostatic self-screening $J/S$, and jamming scales as $R^{-2}$ while skin return scales as $R^{-4}$—giving jammers an inherent range advantage until burn-through. For **stand-off jamming (SOJ)**, the radar receives the jammer through its **sidelobe gain** $G_r(\theta_{\text{jam}})$ rather than mainlobe $G_r(0)$, which is why `RfCulling` must **never** cull off-boresight jammers or RWR intercepts using mainlobe beamwidth alone.

---

## 2. Pulse-Doppler Waveforms & Clutter Physics (`WaveformEmitter`)

Modern airborne and SAM pulse-Doppler radars transmit coherent bursts (**Coherent Processing Intervals — CPIs**) of pulses and run a 2D Range-Doppler FFT ("datacube": fast-time = range, slow-time = Doppler). The **Pulse Repetition Frequency ($f_r = \text{PRF}$)** governs two fundamental limits:

$$R_{\text{unamb}} = \frac{c}{2 \cdot \text{PRF}}, \qquad v_{\text{unamb}} = \frac{\lambda \cdot \text{PRF}}{2}$$

Because $R_{\text{unamb}} \cdot v_{\text{unamb}} = \frac{c\lambda}{4}$ is fixed by wavelength, radars trade range ambiguity against velocity ambiguity across three regimes:

| Regime | Typical X-Band PRF | Ambiguity | Clutter & Blind Behavior | Primary Tactical Role |
| --- | --- | --- | --- | --- |
| **LPRF** | `0.5 – 3 kHz` | Range unambiguous; heavy velocity folding | Multiple **blind speeds** at integer multiples of $v_{\text{blind}} = \frac{\lambda \cdot \text{PRF}}{2}$. Poor look-down rejection. | Look-up air search, ground mapping, unambiguous ranging. |
| **MPRF** | `8 – 25 kHz` | Ambiguous in **both** range and velocity | Balanced look-down all-aspect coverage; resolves ambiguities by transmitting **multiple staggered PRFs** (e.g., 3-of-8 schedule) and solving via Chinese Remainder Theorem. | All-aspect RWS/TWS search, tail-aspect look-down (standard on AN/APG-66/68/73). |
| **HPRF** | `100 – 300 kHz` | Velocity unambiguous; severe range folding | Huge average power (high duty cycle); wide clear **Doppler clutter-free zone** for high-closing head-on targets, but suffers **range eclipsing** (returns arriving while transmitter is active are blanked) and blind to tail-aspect targets buried in sidelobe clutter. | Long-range head-on Velocity Search (VS), BVR detection, FM-ranging. |

### Clutter Anatomy & The Doppler Notch

When an airborne radar looks down at speed $v_p$ and beam depression/off-nose angle $\psi$:

1. **Mainlobe Clutter (MLC):** Ground directly inside the main beam returns at Doppler shift $f_{\text{MLC}} = \frac{2 v_p \cos\psi}{\lambda}$ with spectral width $\Delta f_{\text{MLC}} \approx \frac{2 v_p \theta_{3\text{dB}} \sin\psi}{\lambda}$. The processor applies a **MLC notch filter** centered at ownship ground velocity along the beam.
2. **Notching / Beaming:** A target flying perpendicular to the radar LOS (zero radial velocity relative to the ground patch, $v_{\text{target}} \cdot \hat{u}_{\text{LOS}} \approx 0$) falls directly into the **MLC Doppler notch** and vanishes from Doppler detections. *(In look-up geometries above the horizon, there is no ground in the main beam, so beaming does not hide a target.)*
3. **Sidelobe Clutter (SLC) & Altitude Line:** Ground directly beneath the aircraft returns at zero Doppler and altitude range $h$; sidelobes spread clutter across $[-2 v_p/\lambda,\; +2 v_p/\lambda]$, raising the noise floor for tail-chase (low-closing) targets.

---

## 3. Detection Statistics, CFAR & Measurement Accuracy (`FrontEndReceiver`)

### Fluctuating Targets (Swerling Models) & $P_d$

Real aircraft RCS fluctuates with tiny aspect changes. Radar detection theory groups targets into five Swerling cases (square-law detector):

* **Swerling 0:** Non-fluctuating constant RCS (calibration sphere, simple decoy).
* **Swerling 1 / 2:** Many equal scatterers (typical aircraft — exponential RCS PDF). **Case 1** fluctuates scan-to-scan (constant across a CPI); **Case 2** fluctuates pulse-to-pulse (frequency-agile radar).
* **Swerling 3 / 4:** One dominant scatterer plus many small ones (missiles, nose-on cones — chi-squared 4-DOF PDF). Scan-to-scan (**Case 3**) or pulse-to-pulse (**Case 4**).

For a **single CPI coherent integration** (Swerling 1, $N_{\text{noncoh}} = 1$), exact detection probability is closed-form and zero-alloc:


$$P_d = P_{\text{fa}}^{\frac{1}{1 + \text{SNR}}}$$


For noncoherent integration of $N$ dwells across Swerling 0–4, use **Shnidman's equation** (or **Albersheim's equation** for Swerling 0, accurate within `0.2 dB` across $P_{\text{fa}} \in [10^{-7}, 10^{-3}]$).

### CFAR (Constant False Alarm Rate)

Real receivers do not use a fixed voltage threshold because clutter and jamming raise the floor dynamically. **CA-CFAR** estimates local interference power $\hat{Z}$ from $2N$ training cells flanking the Cell Under Test (skipping guard cells) and sets threshold $T = \alpha \hat{Z}$ with $\alpha = 2N (P_{\text{fa}}^{-1/(2N)} - 1)$.

* **Tactical consequence for Skydwell:** Noise jamming, sidelobe clutter, or a dense chaff cloud entering the training cells raises $\hat{Z}$—causing **CFAR desensitization (masking)** where real targets drop below threshold rather than flooding the scope with false plots.

### Measurement Noise (Cramér-Rao / Monopulse Bounds)

A real tracking radar does **not** return ground-truth `(x, y, z)`. Each detection carries SNR-dependent measurement variances:

* **Monopulse Angle Error:** Compares sum ($\Sigma$) and difference ($\Delta$) antenna channels on a single pulse (immune to amplitude modulation / conical-scan jamming):

$$\sigma_{\theta,\text{thermal}} = \frac{\theta_{3\text{dB}}}{k_m \sqrt{2 \cdot \text{SNR}}}$$



(typical monopulse slope $k_m \approx 1.4\text{–}1.6$). Total angle error adds **target glint** (wandering phase center, $\sigma_{\text{glint}} \approx \frac{0.15\text{–}0.30\,L_{\text{target}}}{R}$ rad, dominating at close range) plus servo/array bias floor.
* **Range & Doppler Errors:**

$$\sigma_R = \frac{c}{2 B_{\text{eff}} \sqrt{2 \cdot \text{SNR}}}, \qquad \sigma_{v_r} = \frac{\lambda}{2 T_{\text{CPI}} \sqrt{2 \cdot \text{SNR}}}$$



---

## 4. Real Military Radar Modes: Hardware + Processing (`ApertureScheduler` & `TrackerAndFusion`)

Where War Thunder and DCS simplify radar modes into magic lock states, real radars differ cleanly across **two independent layers**: (A) **how the antenna schedules dwells in time/space** (`ApertureScheduler`), and (B) **how the computer filters plots into tracks** (`TrackerAndFusion`).

### Mechanically Scanned (MSA: AN/APG-66/68/73) vs. Phased Array (PESA / AESA)

* **MSA:** A gimbaled planar array sweeps raster **bars** (e.g., 1, 2, 4, or 6 elevation bars across $\pm 10^\circ / \pm 30^\circ / \pm 60^\circ$ azimuth at `~65–85 deg/s`, beamwidth `~3.3° × 4.5°` on APG-68). Changing revisit rate requires shrinking the scan volume (fewer bars / narrower azimuth) or breaking search to stare at one target.
* **AESA / PESA:** Electronic beam steering repositions the beam in microseconds with zero mechanical inertia. There is no rigid split between "search" and "track"—an **adaptive resource scheduler** interleaves search dwells, confirmation dwells, priority track updates (1–20+ Hz per target based on threat/maneuver covariance), and missile datalink beams inside one unified time/energy budget.

### Radar Modes Matrix (What Actually Happens in Hardware & Processing)

| Mode | Antenna / Dwell Behavior (`ApertureScheduler`) | Signal & Track Processing (`TrackerAndFusion`) | RWR Signature on Target |
| --- | --- | --- | --- |
| **RWS** (Range While Search) | Full bar raster scan (e.g., 4-bar × ±60°, ~4–8 s frame time); interleaved MPRF/HPRF. | Plot-only detection display (`age-out` memory), **no kinematic Kalman track files**. | Periodic low-rate search sweep spikes (1 hit every 4–8 s). |
| **VS** (Velocity Search) | Wide raster scan using pure HPRF. | Measures Doppler velocity + angle only (no range); maximum head-on detection range. | Periodic HPRF search sweep spikes. |
| **SAM / TAS** (Situational Awareness / Track-And-Scan) | Continues reduced search raster while physically slewing (MSA) or electronically interleaving (AESA) dedicated track dwells onto 1–N designated **bugged** targets. | Dedicated Kalman/IMM filter on bugged target(s) at higher update rate (`~1–5 Hz`); raw plots elsewhere. | Periodic search sweeps + higher-rate revisit pings on the bugged target. |
| **TWS** (Track While Scan) | Narrowed raster scan (e.g., 2–3 bars × ±25°–30° on MSA, or adaptive volume on AESA) so frame revisit stays ~1.5–2.5 s. | Runs **multi-target tracking** (`M-of-N` initiation, gating, **GNN/JPDA** data association, **Kalman/IMM** filtering). Supports multi-target ARH (AMRAAM) midcourse datalink, but lower update rate makes tracks easier to break under high-G maneuvers or ECM. | Looks **identical to search** (steady scan cadence; no continuous lock spike). |
| **STT** (Single Target Track / Lock) | Stops searching; locks beam continuously onto one target (`20–100+ Hz` monopulse dwell loop; optional CW illuminator for SARH missiles). | Tight range gate (early/late split-gate), velocity gate, and monopulse angle loop. Highest accuracy, best ECM burn-through, mandatory for SARH illumination. | **Continuous high-PRF / CW illumination spike** → triggers RWR lock / launch warning immediately. |
| **ACM** (Air Combat Maneuvering) | Fast high-rate narrow patterns (boresight, 10°×40° vertical scan at ~85 deg/s, HUD slew) gated to short range (`< 10 nm`). | Auto-locks first valid return inside range gate straight into STT. | Sudden jump straight into STT lock warning. |
| **SAM Network (EW → Acquisition → FCR)** | **Early Warning / Search** (VHF/UHF/L/S-band, 360° rotating, 5–12 s revisit) cues **Fire-Control / Engagement Radar** (X/C-band pencil beam or PESA/AESA) to narrow sector. | FCR tracks target + missile (command guidance / TVM) or provides CW/HPRF illumination (SARH). | Distinct RWR progression: long-range search band → acquisition sector scan → FCR STT / missile guidance link. |

### Inside `TrackerAndFusion` (Track Lifecycle)

1. **Track Initiation (`M-of-N` logic):** A single CFAR plot does not spawn a track (prevents false alarms from clutter/noise). A tentative track promotes to **firm** after `M` correlated detections in `N` scans (e.g., `3-of-5`), and coasts/drops after `K` consecutive misses (`coast-to-drop`).
2. **Gating & Data Association:** Each track predicts its state $\hat{\mathbf{x}}_{k\vert{}k-1}$ and innovation covariance $\mathbf{S}_k$ at dwell time $t_k$, opening a Mahalanobis validation gate $d^2 = (\mathbf{z}_k - \mathbf{H}\hat{\mathbf{x}})^T \mathbf{S}_k^{-1} (\mathbf{z}_k - \mathbf{H}\hat{\mathbf{x}}) \le \gamma$. Multiple plots (formation fighters, chaff bursts, false targets) are resolved via **Global Nearest Neighbor (GNN)** or **JPDA** (Joint Probabilistic Data Association).
3. **State Estimation (IMM — Interacting Multiple Model):** A single constant-velocity Kalman filter lags badly when a fighter pulls 7–9 G; an **IMM filter** blends two lightweight models—**Constant Velocity (CV)** and **Constant Acceleration / Coordinated Turn (CA/CT)**—giving tight straight-line smoothing *and* fast maneuver response.
4. **Kinematic Extrapolation Between Dwells:** When Phase 2G guidance polls `OrdnanceTrackEstimate` at `20–100 Hz` between `5–10 Hz` radar dwells, `TrackerAndFusion` propagates $(\hat{\mathbf{p}}, \hat{\mathbf{v}}, \hat{\mathbf{a}})$ smoothly forward to the query timestamp instead of returning stair-stepped ZOH positions.

---

## 5. EW, ECM & ECCM Mechanics (`CounterCountermeasureGate`)

| Threat / Technique | Physical Mechanism | Radar Effect | ECCM Counter (`CounterCountermeasureGate`) |
| --- | --- | --- | --- |
| **Barrage / Spot Noise Jamming** | Broad or narrowband Gaussian noise raising receiver $N_0 + J_0$. | Raises CFAR floor, masks range/Doppler until $R_{\text{BT}}$. | **Frequency agility**, narrowband pulse compression, **Home-on-Jam (HOJ)** (angle-only monopulse track on jammer strobe), burn-through in STT. |
| **Stand-Off Sidelobe Jamming** | High-ERP jammer outside mainbeam entering via sidelobes. | Raises noise floor across wide azimuths. | **Sidelobe Blanking (SLB)** (auxiliary omni guard channel blanks pulses where $P_{\text{aux}} > P_{\text{main}}$, beats pulsed deception) & **Sidelobe Cancellation (SLC)** (adaptive auxiliary nulling, beats continuous noise). |
| **RGPO / VGPO (DRFM Deception)** | Repeater captures target skin echo, re-transmits stronger coherent copy, then walks delay (range) or Doppler (velocity) off the real aircraft and shuts off ("dump"). | Pulls radar's early/late range gate or Doppler gate onto empty sky, breaking lock. | **Leading-edge range tracking** (a repeater cannot re-transmit *earlier* than the skin echo), **kinematic range-rate vs. Doppler consistency check** ($\dot{R} \neq -v_{\text{Doppler}}$ flags VGPO), **PRI jitter/stagger** (defeats predictive repeaters). |
| **Chaff** | High-RCS metallic dipole cloud blooming rapidly and decelerating to wind speed. | Competes inside range/Doppler/angle gate; breaks lock if aircraft enters MLC notch while blooming chaff. | **Doppler velocity gating** (chaff drops quickly toward ambient wind velocity), **leading-edge tracking**, **range-Doppler resolution**. |
| **Cross-Eye Jamming** | Two coherent antennas on wingtips transmit nearly equal amplitude, $180^\circ$-out-of-phase signals—creating artificial glint that corrupts the monopulse $\Delta/\Sigma$ ratio. | Induces massive angular pointing errors even against monopulse trackers, provided high $J/S$ and tight phase/amplitude balance. | Frequency/polarization diversity, phase-front / quadrature-channel $(\text{Im}(\Delta/\Sigma))$ anomaly detection, multi-platform triangulation. |

---

## 6. Direct Mapping to Skydwell Phase 3 Architecture

To keep `SimCore` deterministic, zero-allocation, and faithful to the physics above without bloating into full I/Q waveform DSP:

1. **Phase 3A (`RfContracts`, `RfMath`, `RfCulling`):**
* `RfEmission` flat value-type struct carrying transmitter pose, frequency, bandwidth, peak power, duty/CPI duration, PRF regime (`LPRF`/`MPRF`/`HPRF`), waveform/ECCM flags, polarization, and antenna pattern parameters.
* **5-Step Culling Funnel** must **preserve** off-boresight jammers (sidelobe ingress) and RWR/ESM receivers (1-way $R^{-2}$ budget), while culling only what is physically impossible: (1) frequency/band overlap, (2) 4/3-Earth RF horizon, (3) max physical sensitivity range (1-way for RWR/jammer, 2-way for radar), (4) antenna-pattern + sidelobe floor check, and (5) `ITerrainService` terrain occlusion.


2. **Phase 3B (`ApertureScheduler` & `WaveformEmitter`):**
* Unify MSA raster bars and AESA priority queues behind one dwell scheduler producing timestamped `RfEmission` beams (RWS, VS, TWS, SAM/TAS, STT, ACM) with exact beamwidth, dwell duration, and PRF schedule.


3. **Phase 3C (`FrontEndReceiver` & `CounterCountermeasureGate`):**
* Compute 2-way skin + 1-way jamming + clutter (MLC notch + SLC floor) + thermal noise $\rightarrow$ CA-CFAR desensitized SINR $\rightarrow$ Swerling $P_d$ draw (deterministic RNG) $\rightarrow$ Cramér-Rao monopulse/range/Doppler measurement noise + glint.
* Apply explicit ECCM gates: SLB/SLC attenuation, leading-edge vs. RGPO, range-rate vs. Doppler consistency vs. VGPO, HOJ strobe fallback, and cross-eye $\Delta/\Sigma$ bias.


4. **Phase 3D (`TrackerAndFusion`):**
* `M-of-N` initiation, Mahalanobis gating + GNN association, lightweight 2-model IMM (CV + CA) filter per fixed-capacity track slot, coast-to-drop logic, and continuous kinematic extrapolation to feed `OrdnanceTrackEstimate` smoothly between `5–10 Hz` dwells.



---

### Authoritative Public References to Cite in `meta.sources`

* **NAWCWD TP 8347 (4th Ed., 2013):** *Electronic Warfare and Radar Systems Engineering Handbook* (Distribution Statement A — public US Navy engineering equations for radar range, $J/S$, burn-through, horizon, receiver noise).
* **G. W. Stimson:** *Introduction to Airborne Radar* (pulse-Doppler LPRF/MPRF/HPRF, mainlobe/sidelobe clutter, eclipsing, fighter radar modes).
* **M. A. Richards:** *Fundamentals of Radar Signal Processing* (CPI datacube, Doppler filter banks, Swerling 0–4 / Albersheim / Shnidman detection, CA-CFAR).
* **ITU-R P.676 & P.834:** Atmospheric gas attenuation and $k = 4/3$ tropospheric refraction.
* **Public Fighter FCR Documentation:** AN/APG-66/68 operating specs (beamwidth, bar scans, azimuth gates, RWS/TWS/SAM/STT/ACM workflows).