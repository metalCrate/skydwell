Yes—modern multi-mode radars carry a wide set of specialized air-to-air, air-to-ground, identification, and EW modes beyond RWS/TWS/STT. The underlying RF propagation physics (radar range equation, thermal noise, horizon, atmospheric loss) applies to **every era from 1936 onward**, while **angle tracking, clutter rejection, scheduling, and waveforms** split cleanly by historical decade.

---

## 1. Additional Radar Modes & Types You Should Know

### Specialized Air-to-Air & Target-ID Modes

* **RAM (Raid Assessment Mode):** Expands a narrow Doppler/range window centered on one tracked target or formation to resolve closely spaced aircraft flying inside a single standard beamwidth/range cell (e.g., separating a 2-ship or 4-ship raid before launch). In hardware/processing, it uses longer CPI dwells (finer Doppler resolution) and narrower range bins rather than a wide search scan.
* **NCTR (Non-Cooperative Target Recognition):** Classifies aircraft type without IFF interrogation by matching radar signatures against an onboard library:
* **JEM (Jet Engine Modulation):** Extracts micro-Doppler sidebands modulated onto the return by spinning compressor/turbine blades. Works mostly near nose-on/tail-on aspects where the beam sees into the intake or exhaust.
* **HRR (High-Range-Resolution Profiling) & ISAR (Inverse Synthetic Aperture Radar):** Uses wideband waveforms to measure the 1D scatterer length profile or 2D radar image of the airframe across aspects where JEM cannot see the engine face.


* **Gun Director / Short-Range Precision Track:** High-rate, pulse-to-pulse frequency-agile STT optimized for minimal glint and angular scintillation at gun ranges.
* **Passive / ESM / HOJ (Home-on-Jam) Modes:** Receive-only modes using the radar aperture or dedicated interferometers to detect, classify, and triangulate hostile emitters or lock onto a jammer strobe without transmitting.
* **LPI / LPE (Low Probability of Intercept / Exploitation):** Spreads low peak power across wide bandwidth using coded/chirped waveforms, low sidelobes, frequency agility, and adaptive power control so the target's RWR fails to trigger even while being tracked.

### Air-to-Ground, Maritime & Navigation Modes

* **AGR (Air-to-Ground Ranging):** Single-beam slant-range measurement along the HUD pipper/LOS for visual gunnery and CCIP/CCRP bombing.
* **RBM (Real-Beam Ground Mapping) & DBS (Doppler Beam Sharpening):** RBM paints raw terrain reflectivity at physical beamwidth resolution; DBS splits the mainbeam into fine cross-range Doppler bins to sharpen ground maps without full SAR processing.
* **SAR (Synthetic Aperture Radar):** Uses ownship forward motion to synthesize a large virtual aperture for meter-class ground imaging.
* **GMTI (Ground Moving Target Indication):** Filters stationary ground clutter via Doppler to highlight moving vehicle columns and convoys.
* **SEA (Maritime Surface Search):** Tuned with pulse-to-pulse frequency agility and sea-clutter CFAR to decorrelate wave returns and pull ship hulls out of sea clutter.
* **TF / TA (Terrain Following / Terrain Avoidance):** Forward-looking elevation profile scanning for low-altitude night/weather penetration.

### Non-Monostatic & Special Radar Architectures

* **Bistatic / Multistatic Radars:** Physically separate transmitter and receiver (including semi-active missiles and passive coherent radar using third-party illuminators), reducing target RCS stealth effectiveness and RWR warning.
* **Over-the-Horizon (OTH) / Low-Band Counter-Stealth (VHF/UHF):** Ground-based long-wavelength radars exploiting Rayleigh/resonance scattering against tactical stealth shaping and ionospheric/surface-wave propagation beyond the 4/3-Earth horizon.

---

## 2. What Applies Across All Eras vs. What Changed by Timeframe

### Universal Across Every Era (1936–Present)

* One-way ($R^{-2}$) and two-way ($R^{-4}$) radar range equations, thermal noise ($k_B T_0 F_n B_n$), 4/3-Earth RF horizon, atmospheric gas/rain attenuation, terrain masking, and Swerling target fluctuation.
* Basic pulse timing (range from round-trip delay) and antenna pointing (azimuth/elevation).

### Historical Timeline of Radar Capabilities

| Era | Hardware & Antenna | Signal Processing & Modes | What They **Did / Did Not** Have |
| --- | --- | --- | --- |
| **WWII (1936–1945)** | Cavity magnetron (1939), non-coherent pulsed oscillators, lobe-switching or rotating dishes. | Raw A-scope / PPI phosphor display; basic ground mapping and early night-fighter AI. | **No** coherent Doppler, **no** look-down clutter rejection, **no** automated tracking; vulnerable to simple chaff and barrage noise. |
| **Early Cold War (1950s–1960s)** | Parabolic dish with **conical scan** (offset spinning feed); early klystron/TWT transmitters; first **monopulse** trackers. | Non-coherent pulse search + analog range-gated STT; early analog MTI on ground radars; separate CW illuminators for SARH. | Conical-scan trackers were **vulnerable to inverse-gain amplitude jamming**; fighter radars were largely **look-up only** (ground clutter blinded look-down shots). |
| **Pulse-Doppler & Digital FCR (Late 1960s–1970s)** | Planar slotted-array MSA; coherent TWT transmitters; digital fire-control computers (e.g., AN/APG-59 on F-4J, AN/AWG-9 flight-tested 1966 / operational 1970s on F-14A, AN/APG-63 on F-15). | True **look-down / shoot-down** via HPRF/MPRF Doppler filtering; first operational airborne **TWS** (AWG-9 tracked up to 24 targets and guided 6 AIM-54s simultaneously in 1973 tests); ACM auto-acquisition. | Introduced the **MLC Doppler notch** (beaming tactic) and **PRF scalloping / eclipsing**; still mechanically scanned (except early ground phased arrays). |
| **Multifunction & First Airborne PESA (1980s–1990s)** | Programmable digital signal processors (AN/APG-65/68/73); first operational fighter **PESA** — Soviet **Zaslon** on MiG-31 (entered service 1981, tracking 10 / engaging 4). | **RAM (Raid Assessment)**, early **NCTR (JEM)** (NATO RSG.12 JEM phase 1988–1992, imaging 1992–1999), DBS/SAR ground mapping (APG-63/70 F-15E 1984), GMTI, SEA, pulse-to-pulse frequency agility, early LPI waveforms (1980s–1990s). | MSA fighters still faced mechanical slew limits between search and track; first widespread DRFM deception (RGPO/VGPO) vs. digital ECCM. |
| **AESA & LPI Era (2000s–2010s)** | Solid-state **AESA** T/R modules (Mitsubishi F-2 J/APG-1 in 2000; USAF F-15C AN/APG-63(V)2 deployed around 1999–2000; F-22 APG-77, F-15SG APG-63(V)3). | Interleaved simultaneous A2A + A2G/SAR + EW beams; adaptive priority resource scheduling; agile wideband **LPI/LPE** waveforms; multi-target AMRAAM datalink across wide angles; HRR/ISAR NCTR. | Eliminated mechanical gimbal latency and single-tube failure; blurred the boundary between RWS, TWS, and STT into dynamic dwell scheduling. |
| **Digital / Cognitive & MIMO (2010s–Present)** | Fully digital subarray / element-level AESA; GaN T/R modules; multi-function RF (radar + ESM + EA + comms on one aperture). | **Cognitive adaptive power/waveform control** reacting to EW in real time, **MIMO** waveform diversity, polarimetric ISAR NCTR, and networked cooperative engagement / multistatic tracking. | Shift from fixed mode tables to software-defined, closed-loop adaptive RF resource management. |

---

## 3. Architectural Takeaway for Skydwell Phase 3

Because your Phase 3 pipeline is **composable** (`ApertureScheduler` $\rightarrow$ `WaveformEmitter` $\rightarrow$ `FrontEndReceiver` $\rightarrow$ `CounterCountermeasureGate` $\rightarrow$ `TrackerAndFusion`), you do **not** need separate simulation engines per era or per named mode. Nearly every radar from 1944 to 2026 is just a **configuration profile** over the same parameters:

* **Era capability flags on the radar `.simdef`:**
* `coherence`: Non-coherent pulse (WWII–1960s: no Doppler notch, ground clutter swamps look-down) vs. Coherent Pulse-Doppler (1970s+: LPRF/MPRF/HPRF, MLC notch, eclipsing).
* `angle_tracker`: Lobe-switch / Conical-scan (vulnerable to amplitude/inverse-gain ECM) vs. Monopulse (immune to amplitude modulation, vulnerable only to glint/cross-eye).
* `steering`: Mechanical gimbal (`slew_rate_rad_per_s`, raster bars) vs. Electronically scanned (microsecond jump, interleaved priority dwells).
* `waveform_agility` & `lpi_processing_gain`: Controls frequency-agility ECCM, Swerling Case 1 vs. 2 fluctuation, and RWR detection penalty against LPI waveforms.


* **Modes like RAM and NCTR become cheap dwell presets, not new physics:**
* **RAM** is simply a dwell preset with higher CPI duration / finer range-Doppler resolution cell splitting targets that normally merge into one detection.
* **NCTR** is an aspect-gated classification check on a firm track (`JEM` requires intake/exhaust aspect visibility + minimum SNR; `HRR` requires wideband mode + minimum SNR).
* **Air-to-ground modes (AGR/GMTI/SAR)** can stay cleanly deferred to a later slice while keeping `WaveformKind` extensible so Phase 3A–3D contracts never need breaking rewrites.