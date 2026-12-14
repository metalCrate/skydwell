---
title: "War Thunder Ordnance Flight Models"
status: research-note
last_verified: "2026-12-14"
sources:
  - "https://github.com/gszabi99/War-Thunder-Datamine"
  - "https://warthunder.com/en/game/changelog/current/1863"
  - "https://warthunder.com/en/news/10111-development-flight-model-and-missile-autopilot-improvements-en"
  - "https://www.youtube.com/watch?v=l1r5USq486Y"
---

# War Thunder Ordnance Flight Models

No—armaments do **not** run on the aircraft multi-surface flight-model solver. Official devblogs, CDK documentation, and `gszabi99/War-Thunder-Datamine` `.blkx` dumps show that War Thunder splits airborne physics across **three distinct solvers**, with heavy code reuse inside the ordnance tier:

| Solver Tier | Weapons Covered | Degrees of Freedom | Primary `.blkx` Location / Block | Core Physics Parameters |
| --- | --- | --- | --- | --- |
| **1. Aircraft FM Solver** | Fixed-wing planes, helicopters | 6-DOF multi-surface rigid body | `gamedata/flightmodels/fm/` | Separate `WingPlane`, `HorStabPlane`, `VerStabPlane`, `FuselagePlane` polars; Mach curves 1–6 |
| **2. Ordnance Solver** | Missiles, guided bombs, unguided rockets, unguided bombs | 6-DOF axisymmetric rigid body | `gamedata/weapons/rocketguns/` & `bombguns/` (`rocket` / `bomb` blocks) | `CxK`, `wingAreaMult`, `WdK`, `distFromCmToStab`, `caliber`, `length`, `mass`/`massEnd`, `finsAoaHor`/`Ver`, `force` |
| **3. Ballistic Solver** | MGs, autocannons, tank & naval shells | 3-DOF point-mass trajectory | `gamedata/weapons/` (`bullet` blocks) | `mass`, `caliber`, `ballisticCaliber`, `speed`, `Cx`, `maxDistance` |

In short: **missiles, rockets, guided bombs, and dumb bombs share one parameterized ordnance solver**, while **aircraft** use a more complex multi-panel aerodynamic solver and **gun projectiles** use a lightweight 3-DOF ballistic integrator.

---

## 1. The Shared Ordnance Solver (Missiles, Rockets, and Bombs)

Datamined files confirm that Gaijin treats powered missiles, glide/guided bombs, unguided rockets, and even dumb bombs as configurations of the same axisymmetric rigid-body physics model. Notably, powered guided bombs like the `uk_pgm_2000` are literally instantiated under a `"rocket"` block in the game files, while unguided incendiary and HE bombs (`BLU-1/B`, `BLU-27/B`, `ZAB-500`, `FAB-250sv`) share the exact same aerodynamic keys (`CxK`, `wingAreaMult`, `WdK`, `distFromCmToStab`) as air-to-air missiles.

### Aerodynamics, Drag, and Stability

Rather than splitting the body into left/right wings and tailplanes, the ordnance solver models an axially symmetric body with a single aerodynamic center offset from the center of mass:

* **In-flight drag (`CxK`) vs. pylon drag (`dragCx`):** `dragCx` (commonly `0.018` on AAMs) is only the parasitic drag added to the *carrier aircraft* while mounted. Once launched, in-flight aerodynamic drag scales with cross-sectional area (`caliber`) and `CxK`. Community reverse-engineering indicates `CxK` is not a flat constant drag coefficient, but a multiplier applied to an underlying Mach-dependent ballistic drag curve (reportedly G7-like), plus induced drag from angle of attack (`CxAoA` / `Use CXI Mach`).
* **Weathercock stability & rotational damping:** Static pitching/yawing stability is governed by `distFromCmToStab` (distance from the center of mass to the stabilizer/aerodynamic center), while angular oscillation is damped by a 3-axis vector `WdK` (for example, `[0.1, 0.1, 0.1]` on AIM-9G/PL-5B/R-27T and `[0.125, 0.125, 0.125]` on tuned napalm bombs). Flipping the sign or magnitude of `distFromCmToStab` directly controls whether a bomb stabilizes cleanly into the airstream or tumbles upon release.
* **Lifting body and fin authority:** Guided missiles and guided bombs add `wingAreaMult` (effective lifting area scale), symmetric fin deflection limits `finsAoaHor` and `finsAoaVer` (expressed as a fraction of 90°), and maximum lateral acceleration caps (`finsLatAccel` and `reqAccelMax`).
* **Mach-dependent lift (2026 rework):** Gaijin's June 2026 [Heavy Cavalry devblog](https://warthunder.com/en/news/10111-development-flight-model-and-missile-autopilot-improvements-en) describes Mach-varying lift coefficients for missiles—rising at subsonic speeds, dropping sharply across the transonic regime, and decaying gradually at supersonic speeds—for the AIM-54 overhaul. At publication, the devblog described AIM-7 and R-27 changes as planned after Heavy Cavalry.

### Propulsion, Thrust Vectoring, and Mass Burn

The ordnance solver switches propulsion on or off via parameter blocks:

* **Rocket motors:** Defined by launch weight (`mass`), burnout weight (`massEnd`, plus `massEnd1` for dual-stage or dual-pulse motors), burn duration (`timeFire`), and thrust (`force` in Newtons), making missiles accelerate harder and pull tighter as fuel burns off. Historically, rocket thrust stayed constant at an average ~1,000 m altitude value; the June 2026 update added atmospheric-pressure dependence so rocket thrust increases at higher altitudes (beginning with the AIM-54 family).
* **Air-breathing & multi-stage ignition:** Gaijin's devblog describes a ramjet for the `Kh-31` and turbojet models for the `AGM-84` and `Kh-59M`, with speed- and altitude-dependent thrust and fuel burn. The game files also expose dual-pulse ignition (`I-DERBY ER`, `ALARM`) and delayed mid-flight booster ignition for rocket-assisted guided bombs (`PGM-500`, `PGM-2000`, `AGM-130A-12`).
* **Thrust vectoring:** Controlled via `thrustVectoringAngle`, which deflects engine thrust for low-speed maneuverability on high-off-boresight AAMs and engine-steered ATGMs/SAMs (such as the SS.11, MILAN, HOT, and Roland).

### Guidance and Autopilot Layer

Guided weapons attach a seeker and autopilot loop on top of the 6-DOF ordnance plant:

* **Dynamic vs. legacy guidance:** Prior to the May 2023 *La Royale* "Missile Science" rework, many line-of-sight ATGMs and SAMs flew simplified kinematic trajectories; Gaijin migrated most SACLOS ATGMs and SAMs onto the dynamic aerodynamic solver, introducing real fin-lag, G-limit saturation, and carrier-velocity launch drift.
* **Autopilot tuning:** Control loops use proportional gain and acceleration clamps (`accelControlProp`, `reqAccelMax`), initial unguided fly-out delays (`timeOut`), and specialized flight profiles such as the altitude-hold cruise mode added in June 2026 for standoff missiles and guided bombs (`AGM-130A-12`, `PGM-500/2000`, `LMUR`, `SPIKE-ER`).

### How Unguided Rockets and Bombs Simplify Inside This Solver

* **Unguided rockets:** Omit the seeker, autopilot, and fin deflection blocks (`finsAoa*`), keeping `mass`/`massEnd`, `timeFire`, `force`, `CxK`, and `distFromCmToStab` for powered boost followed by stabilized ballistic coasting.
* **Unguided bombs:** Omit propulsion (`force = 0`) and active steering altogether, integrating gravity, `CxK` drag, `WdK` damping, and `distFromCmToStab` weathercock stability (plus `Aerodynamic Axis Angles` for tumbling/retarded behavior).

---

## 2. Gun Projectiles and Shells (`bullet` Ballistic Solver)

Machine-gun rounds, aircraft cannons, tank shells, and naval shells do **not** use the 6-DOF ordnance solver. Because hundreds of rounds can be in flight simultaneously, they run on a lightweight 3-DOF point-mass ballistic integrator defined in `bullet` blocks:

* **Flight parameters:** Defined purely by `mass`, initial muzzle `speed`, `Cx` (drag coefficient), `maxDistance` (despawn cutoff), and `caliber`—with sub-caliber APDS/APFSDS rounds separating `ballisticCaliber` (used for aerodynamic drag cross-section) from `damageCaliber`.
* **Trajectory integration:** Deceleration depends on the ratio of drag to inertia (`Cx`, cross-section from `ballisticCaliber`/`caliber`, and `mass`) in the local atmospheric density—which responds to map temperature and altitude, causing noticeably steeper drop on cold winter maps than hot desert maps.
* **No rotational 6-DOF aerodynamics:** Shells do not simulate pitch/yaw inertia, Magnus drift, or lifting AoA; their visual and impact nose vector tracks the velocity tangent along the ballistic arc. Post-ricochet instability is handled as a simple scalar flag (`stabilityReductionAfterRicochet`) triggering shell breakup or self-detonation rather than rigid-body tumbling.

For a clear breakdown of how these datamined missile variables (`CxK`, `mass`/`massEnd`, `finsAoa`, `reqAccelMax`, and seeker limits) translate into actual kinematic performance in flight, watch [The Missile Mechanics of War Thunder](https://www.youtube.com/watch?v=l1r5USq486Y), which walks through the exact CDK parameters referenced by the official wiki.
Patch descriptions above refer to Gaijin’s changelog and devblog. Parameter interpretations are based on community datamining. The G7-like interpretation remains a hypothesis, and this note cites no specific datamine revision.
