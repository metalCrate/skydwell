---
title: "War Thunder Airframe Flight Model"
status: research-note
last_verified: "2026-12-14"
sources:
  - "https://github.com/gszabi99/War-Thunder-Datamine"
  - "https://warthunder.com/en/game/changelog/current/1863"
  - "https://warthunder.com/en/news/10111-development-flight-model-and-missile-autopilot-improvements-en"
  - "https://warthunder.com/en/game/changelog/current/1716"
  - "https://forum.warthunder.com/t/su-30sm-in-thrust-we-trust/217070"
  - "https://www.youtube.com/watch?v=EyCrRoTSV_M"
---

# War Thunder Airframe Flight Model

War Thunder's aircraft physics run on a component-based, parametric dynamic solver inside Gaijin's Dagor Engine rather than raw CFD lookup tables. Each aircraft's aerodynamic geometry, lift/drag polars, propulsion curves, structural limits, and control laws are defined in per-vehicle `.blk` files packed into encrypted vromfs archives (`aces.vromfs.bin`), which dataminers extract and mirror as readable `.blkx` JSON structures in repositories such as `gszabi99/War-Thunder-Datamine`.

## Airframe Geometry and Aerodynamic Polars

Official CDK documentation ties the 3D asset directly to the physics solver: the model's `(0, 0, 0)` world origin anchors the flight model's Center of Gravity (conventionally set at 25% of the MAC, with the symmetry plane on `Y = 0` and engine thrust line on `Z = 0`), while individually named sub-meshes (`wing_l`, `wing_r`, `fuse`, `tail`, `rudder`, `elevator`, `slat_l/r`, `airbrake_l/r`) map to discrete aerodynamic and damage elements.

Datamined `.blkx` files under `aces.vromfs.bin_u/gamedata/flightmodels/fm/` show that the solver decomposes the airframe into independent lifting and drag surfaces, each with its own moment arm (`Arm`), area, airflow lag (`FlowInertia`), and polar curves:

| `.blkx` Subsystem | Key Datamined Parameters | Role in the Physics Solver |
| --- | --- | --- |
| `Aerodynamics/WingPlane` | `FlapsPolar0`, `FlapsPolar1`, `Arm/Arm`, `FlapsShift`, `GearShift`, `AoaShift`, `Areas/Aileron` | Main wing lift/drag polars (interpolated between clean and full flaps) plus dynamic center-of-pressure shifts. |
| `Aerodynamics/FuselagePlane` | `Arm`, `Polar/CdMin`, `CxAfterCoeff`, `ClAfterCritHigh`, `ClAfterCritLow` | Parasitic fuselage drag and body-lift contributions across high angles of attack. |
| `Aerodynamics/HorStabPlane` & `VerStabPlane` | `Angle`, `FlowInertia`, `Polar/lineClCoeff`, `ClCritHigh`, `ClCritLow` | Pitch/yaw static stability, tail incidence, downwash/airflow lag, and independent tailplane stall. |
| Parasitic Drag Adders | `AileronCd`, `GearCd`, `GearCentralCd`, `RadiatorCd` | Incremental drag coefficients applied when control surfaces, landing gear, or radiators deploy. |
| `WingPlaneStrength` | `CriticalOverload` (N), `VNE` (IAS), `VNE` (Mach) | Absolute structural load limits and overspeed rip thresholds. |

Instead of interpolating large experimental airfoil tables, War Thunder computes lift and drag from piecewise analytical curves:

* **Pre-stall lift and induced drag:** Below critical AoA (`alphaCritHigh`), lift rises linearly via baseline lift $C_{l_0}$ and slope `lineClCoeff`. Induced drag follows a parabolic polar driven by `OswaldsEfficiencyNumber` ($e_0$), wing aspect ratio ($AR$), and minimum drag ($C_{d_0}$):

$$C_d = C_{d_0} + \frac{(C_l - C_{l_0})^2}{\pi \, e_0 \, AR}$$



Community analysts note that in-game `OswaldsEfficiencyNumber` values do not correspond 1:1 with textbook real-world Oswald factors; developers tune them alongside fuselage and flap polars to match target sustained turn-rate and energy-retention curves (for example, `0.47`–`0.54` on Flanker variants versus `0.75`–`0.80` on the F-15).
* **Post-stall behavior:** Beyond `ClCritHigh` / `ClCritLow`, lift drop-off and stall recovery are shaped analytically by `AfterCritParabAngle`, `AfterCritDeclineCoeff`, `AfterCritMaxDistanceAngle`, and residual lift coefficients `ClAfterCritHigh`/`Low`.
* **Transonic and supersonic Mach curves:** Compressibility is modeled via numbered multiplier curves (`MachCritN`, `MachMaxN`, `MultMachMaxN`, `MultLineCoeffN`, `MultLimitN`) rather than a single supersonic drag formula. Dataminers tracking jet FM patches have shown that curve `5` (`MachCrit5`–`MultLimit5`) governs how maneuvering induced drag scales across Mach regimes, while curves `1`, `2`, `3`, and `6` modulate transonic wave drag and Mach-dependent lift coefficients.
* **Variable-sweep geometry:** Introduced with the Su-17M2, swing-wing aircraft dynamically shift aerodynamic parameters across sweep states to balance low-speed lift against supersonic drag.

## Controls, Structural Loads, and Rigid-Body Dynamics

Control surfaces, inertia, and airframe strength are parameterized independently from raw wing lift so handling quirks can be tuned per speed regime:

* **Control compression (stiffening):** Each control axis defines a speed threshold where surface authority begins to degrade (`AileronEffectiveSpeed`, `ElevatorsEffectiveSpeed`, `RudderEffectiveSpeed`), an exponent/rate controlling how aggressively authority drops off above that threshold (`AileronPowerLoss`, `ElevatorPowerLoss`, `RudderPowerLoss`), and base `Sensitivity`.
* **Mass-dependent G-load limits:** Wing rip limits are stored in Newtons (`CriticalOverload`, e.g., `[-153260, 204347]` N on the A6M5/A6M6c) rather than fixed G-numbers. Dividing that structural force limit by instantaneous aircraft weight (total mass times standard gravity) yields the actual rip G-load, meaning burning fuel or dropping stores increases allowable positive and negative G—typically calibrated closer to real-world ultimate load factors (~1.5× operational limit) alongside visual wing bending and vibration.
* **Mass distribution and inertia:** Fuel burn, ammunition consumption, and asymmetric ordnance alter wing loading, center of gravity, and lateral balance (an uneven bomb load produces a continuous rolling moment). Rotational damping and pitch/roll/yaw sluggishness are governed explicitly by `MomentOfInertia` tensors.

## Propulsion, Thermodynamics, and Advanced Flight Systems

* **Jet engines:** Static base thrust (`thrustMax0`) is multiplied by multi-variable interpolation tables inside `ThrustMax` covering altitude, Mach/velocity coefficients, throttle settings, and afterburner boost multipliers (`AfterburnerBoost`), with intake/channel losses baked into effective thrust and spool lag driven by `EngineInertiaMoment` and `StandbyFriction`.
* **Propellers:** Propellers are modeled aerodynamically rather than as simple thrust curves; `PropellerType0/Polar` assigns full airfoil polars (`ClCritHigh`, `AfterCrit*`, `OswaldsEfficiencyNumber`, Mach multipliers), blade inertia (`InertiaMomentCoeff`), and RPM `Governor` limits to the blades, producing realistic torque, P-factor, and blade-stall behavior.
* **Thermodynamics:** Engine overheating uses temperature color bands linked to hidden cumulative timers (roughly 5–10 minutes in yellow down to ~60 seconds in flashing red). Exhausting a timer triggers progressive power loss and eventual engine seizure, which players can mitigate through Manual Engine Controls (radiators, prop pitch, and mixture).
* **Helicopters and Thrust Vectoring (TVC):** Helicopters reuse the fixed-wing aerodynamic solver for fuselage, stub wings, and tail surfaces while adding swashplate cyclic pitch (`CyclicPitchAxisDirectionPitch`), collective control, turboshaft transmissions, and airflow-driven autorotation on engine failure. In March 2025 ("Hornet's Sting"), Gaijin added multi-axis thrust vectoring on the Su-30SM integrated into the flight control system—plus official CDK instructions for TVC nozzle links—improving pitch, yaw, and differential roll authority (the paired nozzles are canted) at extreme AoA.
* **Missile flight model parity:** Gaijin continues extending atmospheric physics across ordnance FMs as well; Gaijin's June 2026 [Heavy Cavalry devblog](https://warthunder.com/en/news/10111-development-flight-model-and-missile-autopilot-improvements-en) describes ambient pressure effects on rocket motor thrust (starting with the AIM-54 family) and altitude/velocity-dependent thrust and fuel burn for air-breathing missile engines.

## Game Modes, the Virtual Instructor, and Verification Tooling

| Mode / Control Layer | Underlying FM | Control Law & Physics Modifiers |
| --- | --- | --- |
| **Arcade Battles (AB)** | Heavily modified | Greatly reduced drag and effective weight, boosted engine output, and forgiving stall/structural limits. |
| **Realistic Battles (RB) — Mouse Aim** | Full FM | Identical physics to Simulator Battles, mediated by the **Virtual Instructor**, which converts cursor aim into surface deflections, suppresses spins, caps elevator deflection, and enforces a critical AoA multiplier (e.g., `Instructor critical multiplier` tuned in `.blkx` files around `0.8`–`0.84`). |
| **RB / Modern Jets — AoA Limiter Off** | Full FM | Added in March 2025 for select supermaneuverable aircraft (such as the Su-30SM), allowing players to toggle off the Instructor's critical AoA limit mid-battle and command angular rates directly for post-stall maneuvers at the risk of wing-stalls and flat spins. |
| **Simulator Battles (SB) — Full-Real** | Full FM | Instructor disabled (optional SAS damping on modern jets), exposing full engine torque, adverse yaw, stall/spin departures, and raw airframe limits. |

Because the Instructor alters pitch authority and energy bleed in Mouse Aim, FM researchers and bug reporters validate flight performance in Full-Real Controls using three complementary tools:

1. **Static `.blkx` diffs:** Unpacking `aces.vromfs.bin` via `wt-tools` or tracking `gszabi99/War-Thunder-Datamine` commits to inspect exact polar, Mach curve, thrust, and overload changes between patches.
2. **Real-time telemetry (`localhost:8111` & WTRTI):** War Thunder exposes a local web telemetry interface on `localhost:8111` (including `/editor/fm_commands.html` and live flight state feeds) that **WTRTI** polls to log raw FM filenames, AoA, thrust, climb rate, and turn rate in flight.
3. **Analytical envelope solvers (`StatShark`):** Community tools like **StatShark** ingest the datamined `.blkx` parameters and replicate Gaijin's polar and thrust equations to generate comparative SEP, sustained turn-rate, and $C_l$-vs-Mach envelopes without manually flight-testing every altitude band.

To see how these underlying aerodynamic equations—specifically lift coefficients, aspect ratio, induced drag, and dihedral stability—translate into observable turning and handling behavior inside War Thunder, check out [Pilot Pug's War Thunder Aerodynamics Lesson](https://www.youtube.com/watch?v=EyCrRoTSV_M).
The changelogs establish the named releases and their headline flight-model changes. Detailed parameter behavior below the public descriptions is inferred from community datamining without a pinned revision.
