---
title: "Additional MilSim Systems"
status: design-note
last_verified: "2026-12-14"
sources:
  - "../INDEX.md"
  - "../CONTRACTS.md"
---

# Additional MilSim Systems

This note defines world geometry, pilot interfaces, ground operations and supporting systems for the MilSim design.

## Missing Core Pillars Overview

| Missing Domain | Why It Is Crucial | Core Failure Mode If Ignored | Practical v1 Approach |
| --- | --- | --- | --- |
| **World Scale & Curvature** | BVR ranges span 100–400 km; RF horizon defines low-altitude tactics. | `f32` jitter past ~20 km; flat maps let radars see infinitely over water/plains. | `f64` physics coordinates + camera-relative `f32` rendering; $4/3$-Earth horizon drop in LOS/radar math. |
| **Warheads, Fuzes & Kill States** | Swept CPA detects a pass, not whether the weapon actually kills. | Missiles either insta-kill at 20 m or whiff inconsistently with no middle ground. | Directional frag-cone + arming delay + non-deforming state hits (alive / system-disabled / destroyed). |
| **Pilot Physiology & Spotting** | Air combat is bounded by human G-tolerance and visual detection. | Jets pull sustained 12G forever; players cannot find enemies visually inside WVR. | Blood-pressure G-LOC reservoir; Mk. 1 Eyeball angular-size/contrast/glint + contrails & motor smoke. |
| **Avionics, DLZ & Control Laws** | Pilots interact with FBW laws, HUDs, and stores—not raw surfaces. | Unflyable unstable jets; no HUD launch-zone cues ($R_{\text{max}}$, NEZ); instant weapon magic. | Explicit FBW modes (direct vs. G/AoA-command); offline-baked DLZ tables; seeker warm-up/LOAL states. |
| **Tactical AI & IADS C2** | Educational value depends on realistic opponents and SAM networks. | AI either flies into the ground or behaves like suicidal turrets. | Modular flight autopilot over the shared 5-station FM + IADS state machine (EMCON, pop-up ambushes, datalink). |
| **Ground Ops & Ground Effect** | Takeoff, landing, and low-level flight need surface physics. | Bouncing gear, unsteerable taxiing, missing flare cushion on touchdown. | Substepped spring-damper struts, Coulomb/slip tire friction, simple altitude-based ground-effect factor. |
| **Audio as a Tactical Sensor** | Real pilots read RWR tones, IR growl, and AoA buffet by ear. | Silent cockpit forces players to stare at UI text instead of flying. | Procedural PRF-synthesized RWR tones, SNR-modulated IR growl, dynamic buffet/airflow audio. |
| **Data Authoring & Pedagogy** | Realistic `.yaml` configs and structured learning loops don't write themselves. | Months lost hand-tuning polars; replay data overwhelms novices. | Headless EM/DLZ calibration scripts + causal event logs ("Why did the lock break?") + guided labs. |

---

## 1. World Scale, Precision, and Earth Curvature

This is the easiest architectural choice to get wrong on day one and the hardest to retrofit later.

* **Double-precision physics (`f64`), camera-relative rendering (`f32`):** A 32-bit float only holds ~7 significant digits. At 200 km from origin, positional quantization reaches ~1.6 cm—enough to jitter cockpits, corrupt numerical velocity derivatives, ruin swept-CPA fuzing, and break RF phase math ($\Delta d / \lambda$). Run all simulation kinematics and sensor coordinates in `f64` (meters) and subtract the camera's `f64` position before passing `f32` transforms to the renderer.
* **Curved-Earth Radar Horizon ($4/3$-Earth model):** On a flat map, a fighter at 10 km sees targets 400 km away at sea level unless a mountain blocks them—completely breaking BVR geometry, AWACS value, and sea-skimming defense. Even if your visual terrain tiles stay flat locally, apply an effective $4/3$-Earth curvature drop ($\Delta z = \frac{d^2}{2 R_{\text{eff}}}$, where $R_{\text{eff}} \approx 8{,}495\text{ km}$) inside `ITerrainService.RaycastLos` including internal elevation-angle calculations so the RF horizon ($d_{\text{km}} \approx 4.12(\sqrt{h_1} + \sqrt{h_2})$) emerges accurately.
* **Standard Atmosphere & Weather Layers:** `Atmosphere(x, t)` needs a defined vertical profile (ISA temperature lapse rate up to the 11 km tropopause, pressure/density integration, speed of sound $a = \sqrt{\gamma R T}$, altitude-banded winds aloft, and localized gust/turbulence fields) plus the shared CPU 3D cloud-density grid so EO/IR attenuation and visual obscurity always match.

---

## 2. Terminal Lethality, Warheads, and Non-Deforming Kill States

Keeping the airframe aerodynamically intact eliminates broken-wing physics, **not** damage modeling. You still need a clean bridge from swept CPA to combat outcomes:

* **Fuze kinematics:** Add minimum arming time/distance (`timeArm`, preventing self-detonation off the rail), directional proximity-fuze beam angles (typically a forward-tilted conical ring rather than a sphere), and impact-vs.-proximity differentiation (especially for bunker/ground targets or low-altitude ground-triggering of older proximity fuzes).
* **Fragmentation & blast model:** Instead of a flat splash radius, model a directional fragmentation spray cone shifted forward by missile velocity, evaluating fragment density ($\propto 1/r^2$) and blast overpressure at the CPA point against target cross-section.
* **Non-deforming subsystem kill states:** Without touching aerodynamic geometry, an aircraft can still carry a small discrete health/state table (`airframe_destroyed`, `engine_failed`, `radar_offline`, `ew_offline`, `pilot_incapacitated`). A proximity hit 12 m off the nose might kill the radar and engine (forcing an ejection or glide) without requiring multi-panel aero degradation.

---

## 3. Pilot Physiology, Visual Spotting, and Cockpit Avionics

* **G-LOC and Redout:** Real dogfights are often limited by the pilot's cardiovascular tolerance (roughly +9G sustained with a G-suit, less without; negative-G redout around −2 to −3G) rather than airframe strength. A simple leaky-integrator blood-pressure state (draining proportionally to excess G and onset rate, recovering below ~3G) drives vignette/tunnel-vision, audio dulling, and temporary loss of control—teaching players why energy management and G-onset matter.
* **Mk. 1 Eyeball & Visual Signatures:** Even in a BVR sim, WVR merges and missile defense rely heavily on spotting. Model angular subtense scaling (to compensate for monitor resolution limits without arcade wallhack markers), **contrail altitude/temperature bands**, **rocket motor smoke trails** (smokeless modern propellants vs. thick Cold War plumes), sunlight glint, and flare visual bloom.
* **FBW Control Laws (Beyond WT's Mouse Aim):** Modern jets do not map stick deflection directly to elevator angle. You need a small selectable `FlightControlLaw` layer between player/AI input and the 5-station plant:
* *Direct Mechanical:* Stick = surface deflection (WWII – 1960s).
* *Rate / SAS Damped:* Direct input + angular-rate dampers (1960s – 1970s jets).
* *FBW G-Command / AoA-Command:* Stick commands target normal load factor ($N_z$) at high speed and target AoA at low speed, with automatic 1G trim and structural/AoA limiters (F-16, F/A-18, Rafale).


* **Stores Management & Real-Time DLZ Computation:**
* *Weapon pre-launch states:* IR seeker nitrogen cooling timers, radar/seeker boresight vs. slave-to-radar/HMD uncaging, launch rail ejection impulse, LOAL (Lock-On After Launch) vs. LOBL handoffs, and missile mid-course datalink update interrupts (if the shooter cranks past gimbal limits, datalink drops).
* *HUD Dynamic Launch Zones ($R_{\text{aero}}$, $R_{\text{max}}$, $R_{\text{tr}}$/NEZ, $R_{\text{min}}$):* Real fire-control computers do not run dozens of 6-DOF simulations every frame to draw the HUD shoot cue. Generate **offline surrogate lookup tables or low-degree polynomials** by sweeping your own headless missile solver across `(ShooterAltitudeM, ShooterMach, TargetAltitudeM, TargetMach, AspectRad)`—giving players genuinely accurate, physically derived DLZ bars at near-zero runtime cost.



---

## 4. Tactical AI, IADS C2, and Audio as a Sensor

* **AI Flight Controller & Tactical Brain:** Enforcing "AI uses the same flight model and control laws as the human" means you must build a **non-cheating flight autopilot** (heading/altitude/airspeed hold, turn-rate/energy controller, and terrain-avoidance override) underneath a tactical planner (utility AI or behavior trees). Otherwise, AI flying real stall/spin physics will constantly depart flight or lawn-dart during defensive notches.
* **IADS Command & Control (C2):** Individual SAM launchers are only half of air defense. Model a lightweight C2 hierarchy: long-range VHF/UHF Early Warning (EW) radars pass coarse tracks over a latency-modeled datalink to a sector command post, which cues silent **EMCON (Emission Control)** Fire Control Radars to snap on only when targets enter the kill zone—plus basic SEAD reactions (turning emitters off when an anti-radiation missile is detected).
* **Procedural Audio as a Primary Sensor:** In real cockpits, pilots react to sound faster than HUD text. Three lightweight procedural audio generators deliver huge immersion and teaching value:
* *RWR Audio Synthesizer:* Generate the actual pulse-train buzz directly from the intercepted `PulseDescriptorWord.PRI` (so players literally hear slow search sweeps vs. rapid STT lock tones vs. high-pitched missile launch warnings).
* *IR Seeker Growl:* Modulate tone pitch and static-to-signal ratio directly from the seeker's live SNR and tracking error.
* *Aerodynamic & Structural Cues:* Map stall buffet rumble, high-AoA airflow hiss, and transonic Mach buffeting directly to local wing $\alpha_i / \alpha_{\text{crit}}$ and Mach number.



---

## 5. Ground Physics, Authoring Pipeline, and Educational Scaffolding

* **Ground Contact & Ground Effect:** Even an airborne-focused sim needs takeoffs, landings, or carrier ops eventually. This requires substepped oleo-pneumatic gear struts (60–120 Hz), tire longitudinal/lateral slip friction for braking and crosswind yaw resistance, and a simple **wing-in-ground-effect (WIGE)** multiplier reducing induced drag and slightly increasing lift slope when height AGL drops below one wingspan.
* **Asset Authoring & Calibration Pipeline:** Writing realistic `.yaml` configs for even 10 aircraft and 20 weapons by hand is brutal because changing one Oswald factor or Mach curve shifts the whole envelope. Build an **offline calibration & verification toolkit** right next to the sim core: feed it a vehicle `.yaml`, and have it automatically sweep and output an **Energy-Maneuverability ($P_s$) diagram**, **speed-vs.-altitude envelope**, **missile range/DLZ curves**, and **autopilot step-response plots**. That doubles as both your QA regression harness and an in-game educational encyclopedia.
* **Causal Debriefing & Interactive Labs (Fulfilling the Educational Goal):** Raw sensor heatmaps and 3D replay trails teach *advanced* users, but novices need structured bridges:
* **Causal Event Narrator.** Render `EventCode` and `ReasonCode` pairs from the [canonical contracts](../CONTRACTS.md) at the recorded tick. Examples include `LockBroken / DopplerZeroClutter`, `FlareRejected / SpectralRatioMismatch` and `FuzeTriggered / SweptCpa`.
* *Guided Sandbox Labs:* Pair free-play missions with bite-sized, deterministic interactive experiments (e.g., *"Defeat a 1965 Conical-Scan SAM vs. a 1985 Monopulse SAM using the same jammer"*, or *"Fly at 40 m over calm ocean vs. forest"*), letting players toggle stages or swap configs and immediately see the physics change.


* **Deterministic Engineering Hygiene:** If you want "rewind and take control" replays and headless regression tests to stay rock-solid, enforce a **strictly seeded PRNG per subsystem** (never share a global random stream between UI, audio, and radar $P_d$ rolls), isolate simulation state cleanly for fast snapshot serialization, and rebake any sandbox YAML edits through `SimCli` and start a fresh run from the new `.simdef` pack between scenarios. Snapshots from the old `ConfigSetHash` fail compatibility checks.
