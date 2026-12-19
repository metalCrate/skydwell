---
title: "Phase 4 EO/IR radiometry, atmospheric transmission, thermal signatures and countermeasures"
status: research-note
last_verified: "2026-12-19"
sources:
  - "EOIR_GUARDRAILS.md"
  - "../CONTRACTS.md"
  - "../CONVENTIONS.md"
---

# EOIR_SPECIF_01: Military Electro-Optical & Infrared Engineering Reference Brief

**Target Architecture:** Skydwell Combat Flight Simulator (C# .NET 8, Deterministic 60–120 Hz Fixed-Step, Zero-Allocation CPU Path; World ENU `+X` East / `+Y` North / `+Z` Up, Body FRD `+X` Forward / `+Y` Right / `+Z` Down, linear SI in `double` with `float` downcast only at render snapshots and compact $64 \times 64$ IIR FPA buffers)  
**Primary Sources:** R. D. Hudson (*Infrared System Engineering*), J. S. Accetta & D. L. Shumaker / ERIM (*The Infrared & Electro-Optical Systems Handbook*, Vols. 1–8), NAWCWD TP 8347 (*Electronic Warfare and Radar Systems Engineering Handbook*), MODTRAN/LOWTRAN Band-Averaged Transmission Models, Open IRCM/DIRCM Literature.

---

## 1. Spectral Bands & Optical Horizon Geometry

### 1.1 Standard Military EO/IR Spectral Bands

In Skydwell, radiometric calculations are discretized into fixed spectral bands represented by a compact `enum SpectralBand : byte` (`UVC`, `NearUV`, `SWIR`, `MWIR_Cont`, `MWIR_Plume`, `LWIR`) and parallel `double` arrays/structs (`InlineArray` in .NET 8; downcast to `float` only inside $64 \times 64$ FPA pixel buffers) to avoid per-wavelength spectral integration at runtime.

| Band Designation | Wavelength $\lambda$ ($\mu\text{m}$) | Primary Physical Drivers & Atmospheric Windows | Primary Military Applications |
| :--- | :---: | :--- | :--- |
| **`UVC` (Solar-Blind UV-C)** | $0.25 - 0.28$ | Stratospheric $\text{O}_3$ (Hartley band) absorbs $>99.9\%$ of solar irradiance; zero solar background clutter. | Missile Approach Warning Systems (MAWS), rocket motor plume detection (blind post-burnout). |
| **`NearUV` (UV-A/B)** | $0.30 - 0.38$ | Strong daytime Rayleigh sky scattering ($L_{\text{sky}} > 0$); aircraft blocks sky to yield **negative contrast** ($\Delta E < 0$) while $2100\text{ K}$ flares emit $\Delta E > 0$; vanishes at night. | Two-color IRCCM UV channel (Stinger POST daytime flare rejection). |
| **`SWIR`** | $1.0 - 3.0$ | High solar reflection; hot metal tailpipes ($T > 700\text{ K}$), afterburners, MTV flares; $\text{H}_2\text{O}$ absorption gaps at $1.4, 1.9, 2.7\ \mu\text{m}$. | Legacy uncooled PbS seekers (AIM-9B/E), laser spot trackers, two-color IRCCM ratio denominator. |
| **`MWIR_Cont` (Continuum)** | $3.0 - 5.0$ | Atmospheric window ($3.4 - 4.2\ \mu\text{m}$ and $4.5 - 5.0\ \mu\text{m}$); Beer–Lambert transmission for graybody tailpipes, heated skin, and MTV/pyrophoric flares. | All-aspect IR AAM seekers (InSb/HgCdTe), IRST, FLIR targeting pods, DIRCM. |
| **`MWIR_Plume` ($\text{CO}_2$ Selective)** | $4.15 - 4.55$ | Cold atmospheric $\text{CO}_2$ notch ($4.22 - 4.35\ \mu\text{m}$) strongly self-absorbs core at low altitude; pressure-broadened red/blue wings propagate via two-term $\tau_{\text{plume}}$. | Turbojet/turbofan exhaust plume detection, altitude-dependent IRST/AAM plume range. |
| **`LWIR`** | $8.0 - 12.0$ | Peak blackbody exitance for ambient $300\text{ K}$ bodies ($\lambda_{\text{peak}} \approx 9.66\ \mu\text{m}$); high transmission in haze/aerosols; $\text{O}_3$ absorption at $9.6\ \mu\text{m}$. | Long-range IRST (aerodynamic skin heating), thermal imaging FLIR, ground target acquisition. |
| **Nd:YAG Laser** | $1.064$ | High-power solid-state laser; atmospheric window; **not** eye-safe (retinal hazard). | Laser Designators (Paveway/Hellfire), legacy Laser Rangefinders (LRF) & LWR. |
| **Er:Glass / OPO Laser** | $1.54 - 1.57$ | Eye-safe (absorbed by cornea/aqueous humor before retina); low solar background. | Modern eye-safe LRF, covert rangefinding, LIDAR & LWR. |
| **$\text{CO}_2$ Laser** | $10.6$ | LWIR window; superior penetration in battlefield smoke/dust compared to $1.064\ \mu\text{m}$. | Legacy high-power rangefinders, heterodyne Doppler LIDAR & LWR. |

### 1.2 Geometric Optical Horizon vs. RF Horizon

Unlike RF waves (which experience downward bending via the vertical refractivity gradient $dN/dh$, modeled by the standard $4/3$-Earth effective radius $R_{e,\text{RF}} = 8{,}495{,}000\text{ m}$ under `HorizonModel.RfFourThirds`), optical/IR refractive index variations in the troposphere are negligible for tactical engagement ranges ($n - 1 \approx 2.7 \times 10^{-4}$ at sea level, yielding an optical refraction factor $k_{\text{opt}} \le 1.07$). Standard military EO/IR engagement modeling in Skydwell enforces a hard compile-time split (`HorizonModel.OpticalGeometric`, with $R_\oplus = 6{,}371{,}000\text{ m}$ and $k_{\text{opt}} \le 1.07$ — **never** the $4/3$-Earth `8,495,000 m` radius).

For a sensor at altitude $h_s$ (m) and target at altitude $h_t$ (m) above mean sea level (MSL), the maximum geometric line-of-sight (LOS) slant range $R_{\max}$ (m) is:

$$R_{\max} = \sqrt{h_s (2 R_\oplus + h_s)} + \sqrt{h_t (2 R_\oplus + h_t)} \approx \sqrt{2 R_\oplus} \left( \sqrt{h_s} + \sqrt{h_t} \right)$$

Using $R_\oplus = 6{,}371{,}000\text{ m}$ ($6.371 \times 10^6\text{ m}$), the coefficient $\sqrt{2 R_\oplus} \approx 3569.6\ \text{m}^{1/2}$ (or $3.57\text{ km}/\sqrt{\text{m}}$):

$$R_{\max,\text{EO}}\ [\text{km}] \approx 3.570 \left( \sqrt{h_s\ [\text{m}]} + \sqrt{h_t\ [\text{m}]} \right)$$

Compare against the standard $4/3$-Earth RF horizon (`HorizonModel.RfFourThirds`, $R_{e,\text{RF}} = 8{,}495{,}000\text{ m}$):

$$R_{\max,\text{RF}}\ [\text{km}] \approx 4.124 \left( \sqrt{h_s\ [\text{m}]} + \sqrt{h_t\ [\text{m}]} \right)$$

The optical horizon is **13.4% shorter** than the RF radar horizon at identical altitudes.

#### Shared `OpticalPathIntegrator` & Terrain LOS Masking (CPU Fast-Path)
In Skydwell, **all** optical links — target-to-sensor, flare-to-sensor, sun-to-sensor, DIRCM-to-seeker, two-way ($\tau^2$) LRF-to-target, and LWR illumination — must pass through one shared, zero-allocation `OpticalPathIntegrator.Evaluate(in Vec3d from, in Vec3d to, OpticalBandMask bands)` using `HorizonModel.OpticalGeometric` ($R_\oplus = 6{,}371{,}000\text{ m}$, $k_{\text{opt}} \le 1.07$). Before evaluating radiometric integrals, it executes a two-stage deterministic culling check:
1. **Horizon Cull:** Enforce `HorizonModel.OpticalGeometric`; if $R_{\text{slant}} > \sqrt{2 k_{\text{opt}} R_\oplus} (\sqrt{h_s} + \sqrt{h_t})$ (with $k_{\text{opt}} = 1.0$ geometric default, $\le 1.07$), return `OccludedByHorizon`.
2. **Heightfield Raymarch:** DDA or hierarchical quadtree (min/max elevation MIPs) raymarch over the terrain heightfield with Earth-curvature drop correction $\Delta z(d) = -d^2 / (2 k_{\text{opt}} R_\oplus)$ applied to the ray altitude at horizontal distance $d$ in World ENU (`+Z` Up).

> **Tactical / Simulation Consequence for Skydwell:** Low-altitude nap-of-the-earth (NOE) penetration masks targets from EO/IR sensors earlier than from airborne pulse-Doppler radars. An IRST at $h_s = 10{,}000\text{ m}$ sees a sea-skimming target ($h_t = 30\text{ m}$) at $R_{\max,\text{EO}} \approx 376.5\text{ km}$, whereas an X-band radar sees it at $435.0\text{ km}$. Terrain masking is absolute for EO/IR—there is zero knife-edge diffraction (unlike VHF/UHF radar).

---

## 2. Planck Radiometry & Target Thermal Signatures

### 2.1 Planck's Law & Band-Integrated Radiance

The spectral radiant exitance $M_\lambda(\lambda, T)$ ($\text{W}\cdot\text{m}^{-2}\cdot\mu\text{m}^{-1}$) of an ideal blackbody at absolute temperature $T$ (K) is:

$$M_\lambda(\lambda, T) = \frac{c_1}{\lambda^5 \left[ \exp\left( \frac{c_2}{\lambda T} \right) - 1 \right]}$$

Where the first and second radiation constants are:
* $c_1 = 2\pi h c^2 = 3.74177 \times 10^8\ \text{W}\cdot\mu\text{m}^4\cdot\text{m}^{-2}$
* $c_2 = \frac{hc}{k_B} = 1.43878 \times 10^4\ \mu\text{m}\cdot\text{K}$

Total bolometric exitance follows the Stefan–Boltzmann law: $M(T) = \sigma T^4$, where $\sigma = 5.67037 \times 10^{-8}\ \text{W}\cdot\text{m}^{-2}\cdot\text{K}^{-4}$. Peak wavelength follows Wien's Displacement Law: $\lambda_{\text{peak}} T = 2897.77\ \mu\text{m}\cdot\text{K}$.

For a Lambertian graybody surface of emissivity $\varepsilon \in [0, 1]$, projected area $A_{\text{proj}}(\theta, \phi)$ ($\text{m}^2$) toward the observer, the **in-band radiant intensity** $I(\lambda_1, \lambda_2)$ ($\text{W}\cdot\text{sr}^{-1}$) is:

$$I(\lambda_1, \lambda_2) = \frac{\varepsilon A_{\text{proj}}}{\pi} \int_{\lambda_1}^{\lambda_2} M_\lambda(\lambda, T)\,d\lambda = \frac{\varepsilon A_{\text{proj}} \sigma T^4}{\pi} \left[ F(0 \to \lambda_2 T) - F(0 \to \lambda_1 T) \right]$$

Where $F(0 \to \lambda T)$ is the dimensionless fractional blackbody exitance function.

#### Zero-Allocation CPU Implementation (Skydwell)
Never evaluate numerical quadrature of Planck's law per frame. Precompute a 1D lookup table (LUT) of $F(x)$ for $x = \lambda T \in [500, 50000]\ \mu\text{m}\cdot\text{K}$ (256 `double` entries, 2 KB in L1 cache) or use the fast Widger–Woodall series expansion (3 terms yield $<0.1\%$ error for $\lambda T < 10^4$):

$$F(x) \approx \frac{15}{\pi^4} \sum_{n=1}^{3} \frac{e^{-n u}}{n^4} \left[ ((nu + 3)nu + 6)nu + 6 \right], \quad u = \frac{c_2}{x}$$

### 2.2 Decomposed Aircraft `ThermalSource` Model & Blind `RadiantPrimitive` Output

Every emitting entity in Skydwell exposes a compact `readonly struct ThermalSource` decomposed into physically distinct radiative components. At scene-build time, `ThermalSource` emits **blind** `RadiantPrimitive` records into the single authoritative `EoIrSceneFrame` containing **only** World ENU position/velocity (for projection and aspect geometry), projected geometry/area, and band-integrated radiant intensities $I_b$ ($\text{W}\cdot\text{sr}^{-1}$) across `UVC`, `NearUV`, `SWIR`, `MWIR_Cont`, `MWIR_Plume`, and `LWIR` — with **zero** ground-truth identifiers (`EntityHandle`, `IsFlare`, `FlareKind`, `AfterburnerOn`, or `Faction` are strictly excluded).

Using Skydwell's Body FRD convention (`+X` Forward, `+Y` Right, `+Z` Down) rotated to World ENU (`+X` East, `+Y` North, `+Z` Up) by the entity's attitude quaternion, let $\theta \in [0, \pi]$ be the aspect angle between the target's Body FRD aft axis ($-\hat{x}_{\text{body}}$ rotated to world ENU) and the unit LOS vector $\hat{u}_{\text{tgt}\to\text{sensor}}$ ($\theta = 0$ is dead astern / tail-chase; $\theta = \pi$ is dead head-on, with nose-aspect angle $\theta_{\text{nose}} = \pi - \theta$). Do **not** define $\theta$ from the velocity vector $-\hat{v}_{\text{body}}$, which diverges from nozzle and intake orientation under non-zero AoA, sideslip, or low speed.

#### A. Tailpipe / Hot Metal Nozzle (Graybody Cavity)
The turbine exit, flameholder, and interior nozzle walls act as a high-emissivity cavity ($\varepsilon_{\text{noz}} \approx 0.85 - 0.95$), radiating into `MWIR_Cont`, `SWIR`, and `LWIR`.
* **Temperature vs. Throttle:** $T_{\text{noz}} \approx 650 - 950\text{ K}$ at military power (MIL); $1100 - 1500\text{ K}$ in full afterburner (AB). Low-observable (LO) 2D/serrated nozzles with cooling air liners reduce $T_{\text{noz}}$ by $150 - 250\text{ K}$ and $\varepsilon_{\text{noz}}$ to $\approx 0.6 - 0.7$.
* **Hard Cavity Cutoff & Airframe Occlusion:** Parameterize hot metal cavities with a hard geometric visibility cone $\theta_{\max}$ and body-frame elevation/azimuth airframe mask $M_{\text{body}}(\theta, \phi) \in [0, 1]$ (modeling tailplanes, ventral fins, and nozzle shrouds):

$$A_{\text{cav}}(\theta, \phi) = A_0 \cdot \max\!\left(0, \frac{\cos\theta - \cos\theta_{\max}}{1 - \cos\theta_{\max}}\right)^{\!p} \cdot M_{\text{body}}(\theta, \phi)$$

* **Protruding Cold War turbojet nozzle:** $\theta_{\max} \approx 88^\circ$, $p \approx 1.0$.
* **Recessed/shrouded modern LO nozzle (e.g., F-22/F-35/B-2):** $\theta_{\max} \approx 55^\circ\text{–}70^\circ$, $p \approx 1.5$, with strong ventral masking $M_{\text{body}} \to 0$ when viewed from below. Outside $\theta_{\max}$, $A_{\text{cav}} = 0$ identically (zero forward-fuselage nozzle bleed).

#### B. Exhaust Plume (Selective Molecular Gas Emission)
The exhaust plume is a non-gray gas dominated by vibrational-rotational emission bands of $\text{CO}_2$ (centered at $4.3\ \mu\text{m}$, spanning $4.15 - 4.55\ \mu\text{m}$) and $\text{H}_2\text{O}$ (centered at $2.7\ \mu\text{m}$ and $6.3\ \mu\text{m}$).
* **Atmospheric Self-Absorption & Red/Blue Spikes:** Cold atmospheric $\text{CO}_2$ strongly absorbs the exact center of the $4.3\ \mu\text{m}$ band ($4.22 - 4.35\ \mu\text{m}$). However, high-temperature plume $\text{CO}_2$ ($T_{\text{plume}} \approx 600 - 900\text{ K}$ MIL; $1600 - 2100\text{ K}$ AB) experiences thermal rotational broadening, emitting strongly in the **blue spike** ($4.15 - 4.22\ \mu\text{m}$) and **red spike** ($4.35 - 4.55\ \mu\text{m}$), which propagate through the atmosphere.
* **Mil-Power vs. Afterburner Jump:** Engaging AB increases plume temperature by $\approx 2\times$ and luminous plume volume by $5\times - 10\times$, causing a **$10\times$ to $50\times$ jump** in MWIR radiant intensity and a **$50\times$ to $200\times$ jump** in SWIR (due to incandescent soot/carbon particles).
* **Altitude Scaling (Pressure Broadening):** As static pressure $P(h)$ drops with altitude, collisional line broadening decreases, narrowing the $\text{CO}_2$ emission wings while simultaneously reducing atmospheric $\text{CO}_2$ absorption. Net effective plume radiant intensity scales empirically as:

$$I_{\text{plume}}(h, \theta) = I_{\text{plume},0} \cdot \left( \frac{P(h)}{P_0} \right)^{k_p} \cdot \left( c_{\text{base}} + (1 - c_{\text{base}}) \sin\theta \right)$$

Where $k_p \approx 0.25 - 0.40$ (pressure scaling) and $c_{\text{base}} \approx 0.15 - 0.30$. Crucially, because the plume extends $2 - 15\text{ m}$ behind the airframe, its projected area peaks at **beam aspect ($\theta = 90^\circ$)** and remains partially visible from **front-quarter aspects** ($\theta \approx 135^\circ - 165^\circ$) even when the hot metal nozzle is completely occluded.

#### C. Aerodynamic Skin Heating (Stagnation / Recovery Temperature)
Airframe skin is heated by adiabatic compression and boundary-layer friction. The equilibrium recovery temperature $T_{\text{skin}}$ (K) at Mach number $M$ and ambient static temperature $T_\infty(h)$ (K) is:

$$T_{\text{skin}} = T_\infty(h) \left( 1 + r \frac{\gamma - 1}{2} M^2 \right)$$

Where $\gamma = 1.4$ (ratio of specific heats for air, so $\frac{\gamma-1}{2} = 0.2$) and $r$ is the boundary-layer recovery factor:
* Laminar flow: $r = \text{Pr}^{1/2} \approx 0.84 - 0.85$
* Turbulent flow (typical fighter airframe): $r = \text{Pr}^{1/3} \approx 0.88 - 0.89$

**Numerical Examples (Tropopause, $h = 11\text{ km}$, $T_\infty = 216.65\text{ K}$, $r = 0.88$):**
* $M = 0.8$: $T_{\text{skin}} = 216.65(1 + 0.176 \times 0.64) = 241.1\text{ K}$ ($\Delta T = +24.4\text{ K}$)
* $M = 1.5$: $T_{\text{skin}} = 216.65(1 + 0.176 \times 2.25) = 302.4\text{ K}$ ($\Delta T = +85.8\text{ K}$)
* $M = 2.0$: $T_{\text{skin}} = 216.65(1 + 0.176 \times 4.00) = 369.2\text{ K}$ ($\Delta T = +152.5\text{ K}$)
* $M = 2.5$: $T_{\text{skin}} = 216.65(1 + 0.176 \times 6.25) = 455.0\text{ K}$ ($\Delta T = +238.3\text{ K}$)

Because $M(T) \propto T^4$ and the Wien peak shifts from $13.4\ \mu\text{m}$ into the LWIR/MWIR bands, a Mach 2.0 fighter presents a massive **front-aspect** LWIR and MWIR signature even at idle throttle.

#### D. Missile Rocket Motors (Boost / Sustain / Burnout)
Solid-propellant rocket motors burn at $T_{\text{motor}} \approx 2400 - 3200\text{ K}$ with aluminized ($\text{Al}_2\text{O}_3$) particulate exhaust ($\varepsilon \approx 0.6 - 0.9$):
* **`UVC` ($0.25 - 0.28\ \mu\text{m}$):** Intense chemiluminescence and thermal tail ($I_{\text{UVC}} \approx 5 - 50\ \text{W/sr}$) during boost/sustain.
* **Burnout Transition:** Within $0.1 - 0.3\text{ s}$ of motor burnout, $I_{\text{UVC}} \to 0$ (dropping $>40\text{ dB}$), making `UVC` MAWS blind to coasting missiles. The missile remains weakly detectable in `LWIR`/`MWIR_Cont` only via aerodynamic skin heating ($M = 2.5 - 4.0$, small projected area $A_{\text{proj}} \approx 0.03 - 0.15\ \text{m}^2$).

#### E. Intake Compressor Face (Front-Aspect Glint)
* **Straight-Duct Non-LO Intakes** (e.g., MiG-21, F-4, Su-27 without radar blockers): Expose the warm first-stage engine compressor face within the front-aspect cone $\theta_{\text{nose}} < 25^\circ$, emitting graybody `MWIR_Cont`/`LWIR` radiance at $T_{\text{comp}} \approx 350 - 450\text{ K}$ ($\varepsilon \approx 0.6$) scaled by the recessed intake visibility factor.
* **Serpentine S-Duct LO Intakes** (e.g., F-22, F-35, B-2): Line-of-sight to the compressor face is structurally blocked at all aspects ($A_{\text{comp}} = 0$).

### 2.3 Order-of-Magnitude Target Radiant Intensity Table

Values represent typical unobstructed zero-range radiant intensity $I$ ($\text{W}\cdot\text{sr}^{-1}$) for Skydwell's `ThermalSource` calibration:

| Target Class | Aspect | UV-C ($0.25-0.28\ \mu\text{m}$) | SWIR ($1-3\ \mu\text{m}$) | MWIR ($3-5\ \mu\text{m}$) | LWIR ($8-12\ \mu\text{m}$) |
| :--- | :--- | :---: | :---: | :---: | :---: |
| **WWII Piston Fighter** (Exhaust stacks) | Rear / Beam | $0$ | $2 - 10$ | $15 - 40$ | $30 - 80$ |
| **Cold War Turbojet** (e.g., MiG-21, MIL) | Rear ($\theta=0^\circ$) | $<0.01$ | $100 - 300$ | $400 - 1{,}000$ | $200 - 500$ |
| **Cold War Turbojet** (MIL, $M=0.9$) | Front ($\theta=180^\circ$) | $0$ | $1 - 5$ | $15 - 50$ | $100 - 250$ |
| **Cold War Turbojet** (Full AB) | Rear / Beam | $0.05 - 0.2$ | $3{,}000 - 8{,}000$ | $5{,}000 - 15{,}000$ | $1{,}000 - 2{,}500$ |
| **Modern LO Turbofan** (F-22/F-35, MIL) | Rear ($\theta=0^\circ$) | $0$ | $10 - 40$ | $80 - 250$ | $100 - 300$ |
| **Modern LO Turbofan** (MIL, $M=1.5$ Supercruise) | Front ($\theta=180^\circ$) | $0$ | $2 - 8$ | $40 - 120$ | $400 - 900$ |
| **Modern LO Turbofan** (Full AB) | Rear / Beam | $0.05$ | $1{,}500 - 4{,}000$ | $3{,}000 - 8{,}000$ | $800 - 1{,}500$ |
| **AAM Rocket Motor** (Boost, 2–5 s) | All-Aspect | $5 - 30$ | $1{,}000 - 5{,}000$ | $2{,}000 - 8{,}000$ | $300 - 1{,}000$ |
| **SAM Rocket Motor** (Large Boost) | All-Aspect | $20 - 150$ | $5{,}000 - 25{,}000$ | $10{,}000 - 50{,}000$ | $1{,}500 - 5{,}000$ |
| **Coasting AAM** (Post-burnout, $M=3.0$) | Front / Beam | $0$ | $<0.5$ | $2 - 10$ | $15 - 40$ |

> **Tactical / Simulation Consequence for Skydwell:** Modern LO aircraft dramatically suppress rear-aspect SWIR/MWIR at MIL power, forcing legacy SWIR seekers to close to near-visual range. However, supercruising ($M > 1.4$) creates a strong front-aspect LWIR/MWIR aerodynamic heating signature that modern dual-band IRSTs can track from $40 - 80\text{ km}$ head-on.

---

## 3. Atmospheric Transmission, Humidity, Clouds & Background Clutter

### 3.1 Beer–Lambert Continuum & Two-Term MWIR Plume Transmittance

Skydwell's `SimCore/AtmosphereService.cs` (`IAtmosphereService`) already models the standard atmospheric column up to `84,852 m` geopotential altitude ($\sim 86\text{ km}$ geometric altitude), providing air density $\rho(h)$, temperature $T_\infty(h)$, pressure $P(h)$, speed of sound, and wind vector $\mathbf{v}_{\text{wind}}$ in linear SI `double` precision.

Along a slant path $s \in [0, R]$ between sensor altitude $h_s$ and target altitude $h_t$, continuum-band atmospheric transmittance $\tau(\lambda, R)$ is governed by the Beer–Lambert law:

$$\tau(\lambda, R) = \exp\left( -\int_0^R \beta_{\text{ext}}(\lambda, h(s))\,ds \right)$$

Where the total extinction coefficient $\beta_{\text{ext}}$ ($\text{km}^{-1}$) is the sum of molecular absorption ($\text{H}_2\text{O}$ vapor, $\text{CO}_2$, $\text{O}_3$), aerosol scattering/absorption, and cloud hydrometeor extinction:

$$\beta_{\text{ext}}(\lambda, h) = \beta_{\text{mol}}(\lambda, h) + \beta_{\text{aer}}(\lambda, h) + \beta_{\text{cloud}}(\lambda, \vec{x})$$

#### Two-Component MWIR Split (`MWIR_Cont` vs. `MWIR_Plume`)
Applying a single band-averaged MWIR transmittance uniformly to graybody surfaces and $4.3\ \mu\text{m}$ $\text{CO}_2$ exhaust plumes dramatically overestimates low-altitude plume detection range. In `OpticalPathIntegrator`, MWIR transmission is split into two channels:

1. **Continuum Channel (`MWIR_Cont` — nozzle metal, heated skin, MTV/pyrophoric flares):** Standard Beer–Lambert exponential $\tau_{\text{cont}}(u) = \exp(-\beta_{\text{cont}} u)$.
2. **Plume $\text{CO}_2$ Channel (`MWIR_Plume` — selective $4.3\ \mu\text{m}$ exhaust gas emission):** Two-term exponential sum representing rapid `4.20–4.35 µm` core self-absorption plus slower pressure-broadened red/blue wing transmission:

$$\tau_{\text{plume}}(u_{\text{CO}_2}, u_{\text{H}_2\text{O}}) = \left[ w_{\text{core}} e^{-k_{\text{core}} u_{\text{CO}_2}} + (1 - w_{\text{core}}) e^{-k_{\text{wing}} u_{\text{CO}_2}} \right] e^{-k_{\text{H}_2\text{O}} u_{\text{H}_2\text{O}} - \tau_{\text{aer}}}$$

With representative sea-level equivalent constants $w_{\text{core}} \approx 0.65$, $k_{\text{core}} \approx 4.5\text{ km}^{-1}(\rho/\rho_0)$, and $k_{\text{wing}} \approx 0.12\text{ km}^{-1}(\rho/\rho_0)$. At $10\text{ km}$ altitude ($\rho/\rho_0 \approx 0.34$), core absorption weakens and plume detection range extends dramatically.

#### Compact CPU Altitude-Scaled Model (MODTRAN/LOWTRAN Fit)
To avoid line-by-line integration, Skydwell decomposes clear-air extinction into exponential scale heights:
* **Water Vapor ($\text{H}_2\text{O}$):** Scale height $H_{\text{H}_2\text{O}} \approx 2.0\text{ km}$. Scales linearly with absolute humidity $\rho_w$ ($\text{g}\cdot\text{m}^{-3}$, where sea-level standard is $7.5\text{ g}\cdot\text{m}^{-3}$, tropical is $20\text{ g}\cdot\text{m}^{-3}$, arctic is $1.5\text{ g}\cdot\text{m}^{-3}$).
* **Well-Mixed Gases ($\text{CO}_2, \text{N}_2\text{O}$):** Scale height $H_{\text{gas}} \approx 7.5\text{ km}$.
* **Tropospheric Aerosols:** Scale height $H_{\text{aer}} \approx 1.2\text{ km}$ (boundary layer) to $2.0\text{ km}$, inversely proportional to meteorological visibility $V_{\text{vis}}$ (km) via Koschmieder's relation ($\beta_{\text{vis}} = 3.912 / V_{\text{vis}}$).

For a linear slant path from $h_s$ to $h_t$ of length $R$, the integral of an exponentially decaying extinction coefficient $\beta_0 e^{-h/H}$ has an **exact closed-form solution** (zero raymarching required for clear air):

$$\int_0^R \beta_0 e^{-h(s)/H}\,ds = \beta_0 R \cdot \frac{H}{h_t - h_s} \left( e^{-h_s/H} - e^{-h_t/H} \right)$$

*(When $|h_t - h_s| < 10\text{ m}$, use the L'Hôpital limit: $\beta_0 R e^{-h_s/H}$.)*

**Typical Sea-Level Clear-Air Extinction Coefficients ($\beta_0$ in $\text{km}^{-1}$, $V_{\text{vis}} = 23\text{ km}$, $\rho_w = 7.5\text{ g/m}^3$):**

| Spectral Band | $\beta_{\text{H}_2\text{O},0}$ ($\text{km}^{-1}$) | $\beta_{\text{gas},0}$ ($\text{km}^{-1}$) | $\beta_{\text{aer},0}$ ($\text{km}^{-1}$) | Total $\beta_0$ (SL) | $\tau$ at $10\text{ km}$ (SL) | $\tau$ at $10\text{ km}$ ($10\text{ km}$ Alt) |
| :--- | :---: | :---: | :---: | :---: | :---: | :---: |
| **`UVC`** | $0.01$ | $0.45$ (Rayleigh + $\text{O}_3$) | $0.35$ | $0.81$ | $0.0003$ | $0.28$ |
| **`NearUV`** | $0.00$ | $0.08$ (Rayleigh) | $0.25$ | $0.33$ | $0.037$ | $0.76$ |
| **`SWIR`** | $0.08$ | $0.02$ | $0.09$ | $0.19$ | $0.15$ | $0.95$ |
| **`MWIR_Cont`** | $0.06$ | $0.05$ ($\text{CO}_2$ wings) | $0.04$ | $0.15$ | $0.22$ | $0.87$ |
| **`MWIR_Plume`** | $0.06$ | Two-term $k_{\text{core}}/k_{\text{wing}}$ | $0.04$ | Core-dominated | $\approx 0.11$ | $\approx 0.78$ |
| **`LWIR`** | $0.12$ ($\text{H}_2\text{O}$ continuum) | $0.01$ | $0.02$ | $0.15$ | $0.22$ | $0.96$ |

*Note on Humidity:* In humid tropical marine environments ($\rho_w = 20\text{ g/m}^3$), LWIR $\text{H}_2\text{O}$ continuum absorption scales nonlinearly ($\propto \rho_w^{1.5}$), causing LWIR sea-level extinction to jump to $\beta_0 \approx 0.45\text{ km}^{-1}$ (favoring MWIR over LWIR in tropical maritime littoral zones).

### 3.2 CPU 3D Cloud-Density & LWC Extinction Model

Cloud droplets have effective radii $r_{\text{eff}} \approx 5 - 15\ \mu\text{m}$, placing EO/IR wavelengths squarely in the **Mie scattering / geometric optics regime** ($2\pi r_{\text{eff}} / \lambda \ge 1$, extinction efficiency $Q_{\text{ext}} \approx 2$). By contrast, X-band radar ($\lambda = 3\text{ cm}$) is deep in the Rayleigh regime ($2\pi r_{\text{eff}} / \lambda \ll 1$, $\beta_{\text{X-band}} \approx 0.001 - 0.01\text{ km}^{-1}$ in clouds).

The cloud extinction coefficient $\beta_{\text{cloud}}$ ($\text{km}^{-1}$) as a function of Liquid Water Content $\text{LWC}$ ($\text{g}\cdot\text{m}^{-3}$) and effective droplet radius $r_{\text{eff}}$ ($\mu\text{m}$) is:

$$\beta_{\text{cloud}}(\lambda) = \frac{3}{4} \frac{Q_{\text{ext}}(\lambda, r_{\text{eff}})}{\rho_w r_{\text{eff}}} \cdot \text{LWC} \approx k_{\text{cloud}}(\lambda) \cdot \text{LWC}$$

Where $\rho_w = 10^6\ \text{g}\cdot\text{m}^{-3}$. Using standard Mie-averaged $k_{\text{cloud}}(\lambda)$ ($\text{km}^{-1} / (\text{g}\cdot\text{m}^{-3})$):

| Cloud Type | Typical $\text{LWC}$ ($\text{g/m}^3$) | $r_{\text{eff}}$ ($\mu\text{m}$) | $\beta_{\text{UV/SWIR}}$ ($\text{km}^{-1}$) | $\beta_{\text{MWIR}}$ ($\text{km}^{-1}$) | $\beta_{\text{LWIR}}$ ($\text{km}^{-1}$) | Distance for $\tau = 0.01$ (MWIR) |
| :--- | :---: | :---: | :---: | :---: | :---: | :---: |
| **Cirrus (Ice)** | $0.01 - 0.05$ | $25 - 40$ | $0.5 - 2.5$ | $0.5 - 2.0$ | $0.4 - 1.5$ | $2.3 - 9.2\text{ km}$ |
| **Stratus / Fog** | $0.15 - 0.30$ | $6 - 10$ | $25 - 60$ | $20 - 50$ | $15 - 35$ | $90 - 230\text{ m}$ |
| **Cumulus (Fair)** | $0.30 - 0.80$ | $8 - 12$ | $45 - 120$ | $40 - 110$ | $30 - 80$ | $40 - 115\text{ m}$ |
| **Cumulonimbus** | $1.00 - 3.00$ | $12 - 20$ | $100 - 300$ | $90 - 280$ | $80 - 240$ | $16 - 50\text{ m}$ |

#### Zero-Allocation Cloud Raymarch (Skydwell)
Represent clouds as analytical 3D metaballs/ellipsoids or a coarse 3D voxel grid of `byte` LWC values. March the LOS segment in fixed steps ($\Delta s = 100\text{ m}$) accumulating optical depth $\tau_{\text{opt}} = \sum \beta_{\text{cloud}}(\vec{x}_i)\Delta s$. **Early-exit** immediately when $\tau_{\text{opt}} > 6.9$ ($\tau < 10^{-3}$, opaque).

### 3.3 Two-Layer Background Radiance, Signed Contrast & Solar Glint

To capture both **negative contrast** (cold airframe silhouettes over warm terrain or bright daytime `NearUV` Rayleigh sky) and **BLIP shot-noise elevation** in humid sea-level haze, Skydwell enforces an exact two-layer radiative transfer split and true ray-termination background evaluation (strictly **no** `los.Z < 0` look-down heuristic, which falsely triggers terrain clutter when looking slightly below local horizontal at high altitude into clear sky above the Earth limb):

1. **True Ray-Termination Background ($L_{\text{bg@R}}$):** Query the ray behind the target through `OpticalPathIntegrator` / terrain raycast to determine whether the ray terminates on clear sky (zenith-angle profile), a sunlit cloud deck, or terrain surface $L_{\text{surface}}$, then evaluate background radiance at the target range plane $R$:

$$L_{\text{bg@R}} = \tau_{R \to R_{\text{bg}}} L_{\text{surface}} + (1 - \tau_{R \to R_{\text{bg}}}) L_{\text{bb}}(T_{\text{atm,far}})$$

2. **Foreground Path Radiance ($0 \to R$):** Atmospheric self-emission (plus solar scattering in `SWIR` and `NearUV`) between sensor and target:

$$L_{\text{path}}(0 \to R) = (1 - \tau_R) L_{\text{bb}}(T_{\text{atm,eff}}) + L_{\text{scatter}}(0 \to R)$$

3. **Signed Contrast Irradiance (Never Clamped at Zero):**

$$\Delta E = \frac{\tau_R \left( I_{\text{tgt}} - L_{\text{bg@R}} A_{\text{proj}} \right)}{R^2}$$

   Preserve the sign of $\Delta E$ into the detector/tracker pipeline so imaging IIR, IRST, and `NearUV` sensors track $|\Delta E|$ (including negative-contrast silhouettes $\Delta E < 0$), while polarity-sensitive point-source seekers respond according to their physical AC-coupling/demodulation.

4. **Total Pixel Background Irradiance (Governs BLIP Shot Noise & FPA Well Fill):**

$$E_{\text{bg,pixel}} = \left[ \tau_R L_{\text{bg@R}} + L_{\text{path}}(0 \to R) \right] \Omega_{\text{IFOV}}$$

#### Specular Solar Glint on Water & Cloud Tops
When a background ray terminates on water or a sunlit cloud deck at reflection half-angle $\gamma_{\text{spec}} = \arccos(\hat{\mathbf{h}} \cdot \hat{\mathbf{n}})$, add a Blinn-Phong specular solar glint radiance term to $L_{\text{surface}}$:

$$L_{\text{glint},b} = \rho_{\text{spec},b}\, E_{\odot,b}\, \tau_{\text{sun}}\, \frac{m + 2}{2\pi} \cos^m(\gamma_{\text{spec}})$$

With roughness exponent $m \approx 40\text{–}150$ for sea states and $m \approx 8\text{–}20$ for cloud tops, naturally generating low-altitude over-water and cloud-top clutter in `SWIR` and `MWIR_Cont` without raytracing.

| Background Type | SWIR $L_{\text{bg}}$ ($\text{W}\cdot\text{m}^{-2}\cdot\text{sr}^{-1}$) | MWIR $L_{\text{bg}}$ | LWIR $L_{\text{bg}}$ | Tactical Clutter Effect |
| :--- | :---: | :---: | :---: | :--- |
| **Clear Zenith Sky** | $0.05 - 0.2$ | $0.1 - 0.4$ | $5 - 12$ | Minimal clutter; maximum detection range (look-up); bright daytime `NearUV` ($0.30-0.38\ \mu\text{m}$) sky yields $\Delta E_{\text{NearUV}} < 0$ on aircraft silhouettes. |
| **Clear Horizon Sky** | $1.0 - 5.0$ | $0.8 - 2.0$ | $20 - 35$ | Moderate path radiance $L_{\text{path}}$; elevated BLIP floor and reduced contrast. |
| **Sunlit Cumulus Cloud** | $15 - 40$ (+ glint) | $2.5 - 6.0$ (+ glint) | $18 - 30$ | Severe SWIR/MWIR clutter + Blinn-Phong cloud-top glint ($m \approx 8\text{–}20$). |
| **Warm Terrain / Ocean (Look-Down)** | $5 - 20$ (+ water glint) | $1.5 - 4.0$ (+ water glint) | $30 - 45$ | Strong LWIR/MWIR background + sea-surface glint ($m \approx 40\text{–}150$); target skin exhibits **negative contrast** ($\Delta E < 0$) when $I_{\text{tgt}} < L_{\text{bg@R}} A_{\text{proj}}$. |
| **Direct Solar Disk** ($\pm 0.27^\circ$) | $1.5 \times 10^6$ | $2.5 \times 10^5$ | $2.0 \times 10^4$ | Instant saturation / seeker lock-on; sun-exclusion cone $\theta_{\text{sun}} \approx 5^\circ - 20^\circ$ (legacy) to $1^\circ - 3^\circ$ (modern IIR). |

> **Tactical / Simulation Consequence for Skydwell:** Diving into a cloud deck breaks EO/IR track within $50 - 200\text{ m}$ of penetration, whereas X-band radar maintains lock. Look-down engagements against warm terrain, sunlit clouds, or specular ocean glint drastically raise $E_{\text{bg,pixel}}$ and degrade SWIR/MWIR SNR, rewarding terrain-masking and sun-line evasion maneuvers.

---

## 4. Detector Sensitivity & Range Equations

### 4.1 Fundamental Radiometric Figures of Merit

* **Specific Detectivity $D^*$** ($\text{cm}\cdot\text{Hz}^{1/2}\cdot\text{W}^{-1}$, or $\text{Jones}$): Area- and bandwidth-normalized detector sensitivity. In SI units, convert $D^*_{\text{SI}} = 10^{-2} D^*_{\text{cm}}$.
* **Noise Equivalent Power ($\text{NEP}$)** ($\text{W}$):
$$\text{NEP} = \frac{\sqrt{A_d \Delta f}}{D^*}$$
Where $A_d$ ($\text{m}^2$) is detector element area and $\Delta f = \frac{1}{2 t_{\text{int}}}$ ($\text{Hz}$) is the noise-equivalent electrical bandwidth for integration time $t_{\text{int}}$ (s).
* **Noise Equivalent Irradiance ($\text{NEI}$)** ($\text{W}\cdot\text{m}^{-2}$): Minimum detectable irradiance at the entrance pupil of aperture diameter $D_o$ (m), area $A_o = \frac{\pi}{4} D_o^2$, optical transmittance $\tau_o \approx 0.7 - 0.85$:
$$\text{NEI} = \frac{\text{NEP}}{A_o \tau_o} = \frac{4 \sqrt{A_d \Delta f}}{\pi D_o^2 \tau_o D^*}$$
In terms of $f$-number ($F/\# = f / D_o$) and instantaneous field of view ($\text{IFOV} = \sqrt{A_d} / f$, rad):
$$\text{NEI} = \frac{4 (F/\#) \cdot \text{IFOV} \cdot \sqrt{\Delta f}}{\pi D_o \tau_o D^*}$$
* **Noise Equivalent Temperature Difference ($\text{NETD}$)** ($\text{K}$): Used for resolved thermal imaging (FLIR/IIR) against extended targets:
$$\text{NETD} = \frac{4 (F/\#)^2 \sqrt{\Delta f}}{\tau_o \sqrt{A_d} D^* \left( \frac{\partial M}{\partial T} \right)_{\Delta\lambda}}$$
Where $\left(\frac{\partial M}{\partial T}\right)_{\Delta\lambda} \approx 0.06\ \text{W}\cdot\text{m}^{-2}\cdot\text{K}^{-1}$ (MWIR at $300\text{ K}$) and $\approx 2.0\ \text{W}\cdot\text{m}^{-2}\cdot\text{K}^{-1}$ (LWIR at $300\text{ K}$).

### 4.2 Unresolved (Point-Source) vs. Resolved SNR Equations

Let $\Omega_{\text{IFOV}} = \text{IFOV}^2$ ($\text{sr}$) be the solid angle of one detector pixel, and $\Omega_{\text{tgt}} = A_{\text{tgt}} / R^2$ ($\text{sr}$) be the target solid angle.

1. **Point-Source / Unresolved Regime ($\Omega_{\text{tgt}} < \Omega_{\text{IFOV}}$):**  
   Typical for IRST and AAM seekers at long range. Signal is governed by signed contrast irradiance $\Delta E$ multiplied by a blur/encircled-energy factor $\eta_{\text{PVF}} \approx 0.5 - 0.8$:
   $$\text{SNR}_{\text{pt}} = \frac{\eta_{\text{PVF}} |\Delta E|}{\text{NEI}_{\text{eff}}} = \frac{\eta_{\text{PVF}} \left| I_{\text{tgt}} - L_{\text{bg@R}} A_{\text{proj}} \right| \tau(\lambda, R)}{R^2 \cdot \text{NEI}_{\text{eff}}}$$
   Where $\text{NEI}_{\text{eff}} = \sqrt{\text{NEI}_{\text{det}}^2 + \text{NEI}_{\text{BLIP}}(E_{\text{bg,pixel}})^2 + \text{NEI}_{\text{clutter}}^2}$ incorporates detector noise, background photon shot noise (BLIP) driven by $E_{\text{bg,pixel}}$, and spatial clutter variance.
   *Detection threshold:* Typically $\text{SNR} \ge 5.0 - 6.0$ ($P_d \approx 0.90, P_{fa} \approx 10^{-6}$).

2. **Resolved / Imaging Regime ($\Omega_{\text{tgt}} \ge \Omega_{\text{IFOV}}$):**  
   Target fills $N_{\text{pix}} = \Omega_{\text{tgt}} / \Omega_{\text{IFOV}}$ pixels. Per-pixel SNR is range-independent except for atmospheric transmittance $\tau(\lambda, R)$:
   $$\text{SNR}_{\text{pix}} = \frac{|\Delta T_{\text{tgt}}| \cdot \tau(\lambda, R)}{\text{NETD}}$$
   Target recognition/identification follows the **Johnson Criteria** (number of resolved line-pairs across the critical target dimension $D_{\text{crit}}$: Detection $\approx 1.0$, Orientation $\approx 1.4$, Recognition $\approx 4.0$, Identification $\approx 6.4$).

### 4.3 Representative Detector Performance Table

| Detector Era / Technology | Band | Operating Temp | Peak $D^*$ ($\text{cm}\cdot\text{Hz}^{1/2}\cdot\text{W}^{-1}$) | Typical $\text{NEI}$ ($\text{W}\cdot\text{m}^{-2}$) | Typical $\text{NETD}$ ($\text{mK}$) |
| :--- | :--- | :---: | :---: | :---: | :---: |
| **Uncooled PbS** (1950s, AIM-9B) | SWIR ($1-3\ \mu\text{m}$) | $295\text{ K}$ | $1 \times 10^{10} - 1 \times 10^{11}$ | $10^{-8} - 10^{-7}$ | N/A (Reticle) |
| **Cooled PbS / PbSe** (1960s, AIM-9D/G) | SWIR / MWIR | $195\text{ K}$ (TE/$\text{N}_2$) | $1 \times 10^{11}$ | $10^{-9} - 5 \times 10^{-9}$ | N/A (Reticle) |
| **Cooled InSb** (1970s–80s, AIM-9L/M, R-73) | MWIR ($3-5\ \mu\text{m}$) | $77\text{ K}$ ($\text{LN}_2$/Argon) | $1 \times 10^{11} - 3 \times 10^{11}$ | $5 \times 10^{-11} - 2 \times 10^{-10}$ | $50 - 100$ |
| **InSb / HgCdTe FPA** (1990s–Present, AIM-9X, IRST) | MWIR / LWIR | $77\text{ K}$ (Stirling) | $3 \times 10^{11} - 1 \times 10^{12}$ | $5 \times 10^{-12} - 3 \times 10^{-11}$ | $15 - 30$ |
| **QWIP / Type-II SLS FPA** (Modern Dual-Band) | MWIR + LWIR | $65 - 77\text{ K}$ | $1 \times 10^{11} - 5 \times 10^{11}$ | $1 \times 10^{-11} - 5 \times 10^{-11}$ | $20 - 40$ |
| **Solar-Blind UV Photocathode** (CsTe, MAWS) | UV-C ($0.25-0.28\ \mu\text{m}$) | $295\text{ K}$ | Photon-counting ($\text{QE} \approx 10 - 20\%$) | $10^{-12} - 10^{-11}$ | N/A |

> **Tactical / Simulation Consequence for Skydwell:** Replacing a single-element reticle seeker ($\text{NEI} \sim 10^{-9}\ \text{W/m}^2$) with a modern cooled FPA ($\text{NEI} \sim 10^{-11}\ \text{W/m}^2$) increases clear-air detection range by $\sim 10\times$ (vacuum) or $3\times - 5\times$ (atmosphere-limited), enabling all-aspect locks on non-afterburning fighters.

---

## 5. Optical & IR Countermeasures (Physics & Spectral/Kinematic Signatures)

All flares enter the single authoritative `EoIrSceneFrame` exactly once per tick as blind `RadiantPrimitive` records (no flare double-counting into ambient clutter/bias terms, and **no** friendly exemption—own-ship and wingman flares radiate neutrally into friendly IRSTs, MAWS, and seekers).

### 5.1 MTV (Magnesium–Teflon–Viton) Flares

MTV flares burn via the exothermic reaction $2\text{Mg} + (-\text{CF}_2-)_n \to 2\text{MgF}_2 + \text{C} + \text{heat}$, producing a bright graybody fireball ($\varepsilon \approx 0.85 - 0.95$) at $T_{\text{MTV}} \approx 2000 - 2200\text{ K}$ ($\approx 2100\text{ K}$ nominal).

* **Standardized Two-Color Spectral Ratio:** Because $T_{\text{MTV}} \gg T_{\text{plume}}$, Wien's law places the MTV peak in `SWIR` ($\lambda_{\text{peak}} \approx 1.35\ \mu\text{m}$), plus positive `NearUV` output ($\Delta E_{\text{NearUV}} > 0$). Using Skydwell's standardized two-color ratio $R = E_{\text{MWIR}} / \max(E_{\text{SWIR}}, \varepsilon_{\text{noise}})$:
  $$R_{\text{MTV}} = \frac{E_{\text{MWIR}}}{\max(E_{\text{SWIR}},\, \varepsilon_{\text{noise}})} \approx 0.40 - 0.75 \quad \text{vs.} \quad R_{\text{jet}} \approx 2.5 - 10.0$$
  This $\sim 4\times\text{–}15\times$ spectral separation (with typical gate threshold $R_{\text{thresh}} \approx 1.3 - 1.6$) is the primary discriminant exploited by **two-color IRCCM** seekers (e.g., AIM-9M, R-73), while Stinger POST exploits the daylight `NearUV` sign mismatch ($\Delta E_{\text{NearUV}} > 0$ on MTV vs. $\Delta E_{\text{NearUV}} < 0$ on aircraft).
* **Intensity Time-Profile (Zero-Allocation Curve):**
  $$I_b(t) = I_{b,\text{peak}} \cdot \left(1 - e^{-t / \tau_{\text{rise}}}\right) \cdot \operatorname{smoothstep}\!\left(t_{\text{burn}},\, 0.85\, t_{\text{burn}},\, t\right)$$
  Typical MTV constants: $\tau_{\text{rise}} \approx 0.06 - 0.12\text{ s}$, burn duration $t_{\text{burn}} \approx 3.0 - 5.0\text{ s}$, $T \approx 2100\text{ K}$, $T_{\text{thruster}} = 0$, $I_{\text{peak,MWIR}} \approx 2{,}000 - 6{,}000\ \text{W/sr}$ (standard $1\times 1\times 8\text{ in}$ M206/MJU-7 class).
* **3-DOF Wind-Relative Mass-Burn Ballistic ODE:**
  Initialize each flare with $\mathbf{v}_{\text{flare}}(0) = \mathbf{v}_{\text{ac}} + \mathbf{v}_{\text{eject}}$ (rotated by dispenser mounting angle), mass fraction $\mu(t) = \max(0.15,\, 1 - 0.85\, t / t_{\text{burn}})$ (accounting for unburned casing/ash mass), and integrate 3-DOF motion in World ENU using `IAtmosphereService` density $\rho(h)$ and wind-relative velocity $\mathbf{v}_{\text{rel}} = \mathbf{v}_{\text{flare}} - \mathbf{v}_{\text{wind}}(h)$:
  $$\mathbf{a}_{\text{flare}}(t) = \mathbf{g} - \frac{\rho(h) C_D A_{\text{flare}}}{2\, m_0\, \mu(t)} \|\mathbf{v}_{\text{rel}}\| \mathbf{v}_{\text{rel}} + \frac{\mathbf{T}_{\text{thruster}}(t)}{m_0\, \mu(t)}$$
  At low altitude ($v_0 = 250\text{ m/s}$, $B_0 = m_0 / (C_D A_{\text{flare}}) \approx 5 - 12\ \text{kg}\cdot\text{m}^{-2}$), initial deceleration reaches $30 - 60\ g$ and increases as $\mu(t)$ drops, separating the flare rapidly aft/downward for **kinematic / rate-bias IRCCM** rejection.

### 5.2 Pyrophoric / Spectral / Dual-Band Flares

Designed to defeat two-color (`MWIR`/`SWIR`) IRCCM under the standardized ratio $R = E_{\text{MWIR}} / \max(E_{\text{SWIR}}, \varepsilon_{\text{noise}})$:
* **Pyrophoric Flares (e.g., coated iron/cerium foil):** Oxidize spontaneously in air without flame at $T_{\text{eff}} \approx 1050 - 1250\text{ K}$ ($\lambda_{\text{peak}} \approx 2.3 - 2.8\ \mu\text{m}$), with slower rise time $\tau_{\text{rise}} \approx 0.15 - 0.35\text{ s}$ and $t_{\text{burn}} \approx 3.0 - 6.0\text{ s}$, yielding $R_{\text{spec}} \approx 2.0 - 5.0$—closely matching a turbofan plume. Lower peak intensity ($I_{\text{MWIR}} \approx 500 - 1{,}500\ \text{W/sr}$) requires salvo dispensing.
* **Spectral / Tailored-Fuel Flares:** Use potassium/boron/carbon-rich compositions producing selective $\text{CO}_2$ ($4.3\ \mu\text{m}$) emission with suppressed `SWIR` soot, achieving $R_{\text{spec}} \approx 2.0 - 5.0$ at higher `MWIR` output ($1{,}500 - 3{,}000\ \text{W/sr}$).

### 5.3 Kinematic / Thruster Flares

Designed to defeat kinematic/rate-bias and Imaging IR (IIR) track-gate rejection:
* Incorporates a small solid-propellant sustainer motor $\mathbf{T}_{\text{thruster}}(t)$ in the mass-burn ODE above, balancing $\sim 60 - 90\%$ of aerodynamic drag for $1.5 - 3.0\text{ s}$ and reducing effective deceleration to $|a| < 10 - 30\ \text{m/s}^2$.
* Keeps the decoy inside the seeker's angular track gate ($\text{IFOV}_{\text{gate}} \approx 1^\circ - 2^\circ$) long enough to induce centroid pull-off, especially when combined with a high-$g$ aircraft break turn and throttle chop (reducing $I_{\text{tgt}}$).

### 5.4 DIRCM (Directional IR Countermeasures)

#### A. Legacy Modulated Arc-Lamp Jammer (e.g., ALQ-144 / ALQ-157)
* **Mechanism:** Wide-angle ($360^\circ$ azimuth) mechanically chopped cesium/xenon arc lamp or heated SiC element emitting $50 - 300\ \text{W/sr}$ in `MWIR_Cont`, modulated at $10 - 100\text{ Hz}$ to beat against a reticle seeker's spin-scan frequency ($f_{\text{reticle}}$).
* **Effectiveness:** Effective only against 1st/2nd-gen spin-scan/con-scan reticle seekers when **Jam-to-Signal ratio** $J/S = I_{\text{jam}} / I_{\text{tgt}} \ge 2 - 5$. Completely ineffective against FPA imaging seekers (IIR) which do not use mechanical reticles.

#### B. Closed-Loop Laser DIRCM (e.g., AAQ-24 Nemesis, CIRCM)
* **Mechanism:** MAWS cues a fast-steering gimbaled turret ($\theta_{\text{div}} \approx 1.0 - 3.0\text{ mrad}$) using a Quantum Cascade Laser (QCL) or Optical Parametric Oscillator (OPO) in MWIR ($3.5 - 4.8\ \mu\text{m}$), outputting $P_{\text{laser}} \approx 2 - 20\text{ W}$.
* **Beam-on-Dome Link Budget & AR(1) Pointing Jitter:** Irradiance delivered to the seeker aperture in band $b$ passes through the shared `OpticalPathIntegrator` (so clouds and atmospheric extinction block DIRCM symmetrically) and includes Gaussian pointing-jitter loss and seeker dome off-boresight attenuation:
  $$E_{\text{jam},b} = \frac{P_{\text{laser},b}\, \tau_b(R, h)}{\frac{\pi}{4} (R\,\theta_{\text{div}})^2} \cdot \exp\!\left( -2 \frac{\delta\theta_{\text{jit}}^2}{\theta_{\text{div}}^2} \right) \cdot T_{\text{dome}}(\alpha_{\text{obs}}) \cdot \mathbb{1}_{\text{in-FOR}}$$
  Where $\delta\theta_{\text{jit}}$ is drawn from a deterministic correlated AR(1) pointing-jitter process ($\sigma_{\text{jit}} \approx 0.2 - 0.8\text{ mrad}$ depending on turret stabilization grade and own-ship $G$-load), $T_{\text{dome}}(\alpha_{\text{obs}}) = \cos^{1.5}(\alpha_{\text{obs}})$ drops off toward the seeker dome rim, and $\mathbb{1}_{\text{in-FOR}}$ enforces body-frame turret FOR masking.
  In the idealized on-axis clear-air limit ($\delta\theta_{\text{jit}} = 0$, $\alpha_{\text{obs}} = 0$, $\mathbb{1}_{\text{in-FOR}} = 1$) at $R = 2\text{ km}$, $P_{\text{laser}} = 5\text{ W}$, $\theta_{\text{div}} = 2\text{ mrad}$ ($\text{spot diameter} = 4\text{ m}$), $\tau = 0.7$:
  $$E_{\text{jam}} \approx 0.28\ \text{W}\cdot\text{m}^{-2} \implies \text{Exceeds } \text{NEI}\ (10^{-11}\ \text{W/m}^2)\text{ by } >10^{10}\ (+100\text{ dB})$$
* **Countermeasure Modes:**
  1. *False-Command Pulse Train:* Closed-loop retro-reflection measures the seeker's modulation/frame rate and injects synchronized jamming pulses to drive the seeker gimbal off-axis (optical break-lock).
  2. *In-Band Dazzle / Saturation:* Overwhelms FPA readout integrated circuit (ROIC) well capacity, blooming the track gate and blinding IIR centroid trackers.
* **Limitations (Skydwell Model):**
  * **Angular-Cone & Gimbal Limits:** Turret field-of-regard (FOR) masking by airframe fuselage/wings; finite slew rate ($\sim 100 - 300^\circ/\text{s}$) limits simultaneous multi-missile engagement (1 missile per turret at a time).
  * **MAWS Cueing Dependency:** Requires continuous track handoff; if a missile burns out before detection (UV-C MAWS), DIRCM cannot cue.

> **Tactical / Simulation Consequence for Skydwell:** Countermeasure effectiveness is strictly physics-driven—never a flat RNG roll. Defeating a modern two-color/kinematic seeker requires: (1) cutting afterburner to drop $I_{\text{tgt}}$, (2) dispensing spectral or thruster flares at the optimal aspect angle, and (3) executing a high-$g$ break turn perpendicular to the missile LOS to separate the aircraft from the flare's ballistic trajectory.