---
title: "Simplified Five-Station Flight Model"
status: design-note
last_verified: "2026-12-14"
sources:
  - "../research/WT_FM.md"
  - "COMMON_PROBLEMS.md"
  - "https://github.com/nilshell/WTRTI"
---

# Simplified Five-Station Flight Model

This is one supported representation, not a requirement for every aircraft ([ADR 0003](../adr/0003-aerodynamic-representations.md)).

Assuming an intact, non-deforming airframe reduces War Thunder's flight model to a **deterministic 6-DOF rigid-body solver** with time-invariant geometry. You can discard 3D mesh bindings, hitboxes, multi-panel wing segmentation, structural overload checks, and all damage-state degradation while targeting first-order intact flight behavior.

Five fixed aerodynamic stations on one rigid body provide a minimal geometric layout for first-order intact equivalence in roll damping, yaw–roll coupling, and asymmetric spin onset. A single force at the center of gravity requires supplemental stability derivatives to produce these effects.

## What Drops Out vs. What Remains

| War Thunder Subsystem | Status in Intact Model | Reason |
| --- | --- | --- |
| 3D mesh / hitbox mapping (`wing_l`, `fuse`, etc.) | **Omitted** | Geometry never breaks or detaches; physics decouples completely from rendering. |
| Multi-panel wing segmentation | **Collapsed** | Without partial wing loss or holes, each wing half reduces to one polar station. |
| `WingPlaneStrength`, `CriticalOverload`, `VNE` | **Omitted** | No wing rip, structural bending, or overspeed failure states. |
| Battle damage (leaks, fires, severed linkages) | **Omitted** | Control authority and engine output depend only on flight state and throttle. |
| Left / right wing polars | **Mirrored** | Both halves share one polar definition evaluated at symmetric offsets $\pm y$. |
| Parasitic drag adders (gear, radiator, airbrake) | **Consolidated** | Summed into a single scalar drag increment $\Delta C_{d_0}$ plus optional pitch-moment offsets. |
| Piecewise polars, Mach curves, control compression | **Kept verbatim** | Directly define turn rate, energy retention, stall onset, and high-speed stiffening. |
| Propulsion, mass/inertia, Instructor loop | **Kept (simplified)** | Govern acceleration, climb, transient handling, and Mouse Aim behavior. |

## 1. Rigid-Body Kinematics and Minimal Aerodynamic Layout

The airframe is integrated as a single rigid body with mass $m$, inertia tensor $\mathbf{I}$, linear velocity $\vec{v}_{\text{CG}}$, and angular velocity $\vec{\omega} = (p, q, r)$ in the body frame:

$$\sum \vec{F} = m \left( \frac{d\vec{v}_{\text{CG}}}{dt} + \vec{\omega} \times \vec{v}_{\text{CG}} \right), \qquad \sum \vec{\tau} = \mathbf{I}\frac{d\vec{\omega}}{dt} + \vec{\omega} \times (\mathbf{I}\vec{\omega})$$

Total aerodynamic force and torque are summed over **five fixed stations** bolted to that rigid body:

1. **Left Wing** at $\vec{r}_{WL} = (x_w, -y_w, z_w)$
2. **Right Wing** at $\vec{r}_{WR} = (x_w, +y_w, z_w)$ — *identical polar and area to Left Wing*
3. **Horizontal Stabilizer** at $\vec{r}_{H} = (x_h, 0, z_h)$
4. **Vertical Stabilizer** at $\vec{r}_{V} = (x_v, 0, z_v)$
5. **Fuselage** at $\vec{r}_{F} = (x_f, 0, z_f)$

Each station $i$ experiences its own local velocity through the air mass:

$$\vec{v}_i = (\vec{v}_{\text{CG}} - \vec{v}_{\text{wind}}(\vec{x}_i,t)) + \vec{\omega} \times \vec{r}_i$$

Here $\vec{v}_{\text{wind}}$ is the air-mass velocity sampled at the world position $\vec{x}_i$ of each station and rotated into the body frame. From $\vec{v}_i$, the solver extracts local dynamic pressure $q_i = \frac{1}{2}\rho \Vert{}\vec{v}_i\Vert{}^2$, local Mach number $M_i$, and local angle of attack $\alpha_i$ (or sideslip $\beta_i$ for the vertical stabilizer).

* **First-order intact behavior.** Because $\vec{\omega} \times \vec{r}_i$ shifts $\alpha_i$ and $\Vert{}\vec{v}_i\Vert{}$ oppositely on the left and right wings during roll ($p$) and yaw ($r$), this 5-point layout can reproduce roll damping, yaw–roll coupling, and asymmetric spin onset without adding separate damping derivative tables.
* **Tail airflow lag (`FlowInertia`):** Stabilizer stations pass their local incidence $\alpha_H, \beta_V$ through a first-order low-pass filter to preserve downwash delay and pitch-oscillation damping.
* **Optional further reduction (Single-Point Lumped Model):** If you do *not* need post-stall spin emergence or asymmetric wing drop, you can collapse all five stations into one whole-aircraft polar at the CG—provided you explicitly add linear rotational damping terms ($C_{l_p}, C_{m_q}, C_{n_r}$) and static stability slopes ($C_{m_\alpha}, C_{n_\beta}, C_{l_\beta}$). Behavior matches closely in normal flight but diverges near and beyond stall.

## 2. Analytical Polars and Compressibility

Each lifting station computes lift and drag analytically rather than via large CFD lookup tables:

* **Linear pre-stall lift ($\alpha_{\text{crit,low}} \le \alpha_i \le \alpha_{\text{crit,high}}$):**

$$C_l(\alpha_i) = C_{l_0} + k_{\text{line}} \alpha_i$$



For the main wings, $C_{l_0}$, $k_{\text{line}}$, and critical AoA interpolate linearly between clean (`FlapsPolar0`) and full-flap (`FlapsPolar1`) states based on flap deployment $\delta_f \in [0, 1]$.
* **Parabolic induced drag:**

$$C_d = C_{d_0} + \frac{(C_l - C_{l_0})^2}{\pi \, e_0 \, AR}$$



where $e_0$ is the tuned Oswald efficiency factor and $AR$ is wing aspect ratio.
* **Analytical post-stall curve ($\alpha_i \gt \alpha_{\text{crit,high}}$ or $\alpha_i \lt \alpha_{\text{crit,low}}$):**
Beyond critical AoA, $C_l$ follows a smooth parabolic drop (`AfterCritParabAngle`, `AfterCritDeclineCoeff`) down to a residual post-stall plateau (`ClAfterCritHigh` / `ClAfterCritLow`), while $C_d$ ramps up via `CxAfterCoeff`.
* **Mach compressibility multipliers:**
Transonic wave drag, Mach-dependent lift-slope changes, and high-speed induced-drag growth are applied as piecewise scalar multipliers $f_k(M)$ parameterized by `(MachCrit, MachMax, MultMachMax, MultLineCoeff, MultLimit)`—most critically wave drag and maneuvering induced drag (curve `5`) across the transonic and supersonic regimes.
* **Consolidated parasitic drag & trim shifts:**
Landing gear, airbrakes, radiators, and deflected control surfaces add scalar drag directly to base drag:

$$\Delta C_{d_0} = \delta_{\text{gear}} C_{d,\text{gear}} + \delta_{\text{brake}} C_{d,\text{brake}} + \delta_{\text{rad}} C_{d,\text{rad}} + \sum \vert{}\delta_{\text{ctrl}}\vert{} C_{d,\text{ctrl}}$$



Center-of-pressure travel from flaps, gear, and AoA (`FlapsShift`, `GearShift`, `AoaShift`) collapses into simple longitudinal shifts $\Delta x_{\text{cp}}$ on the wing moment arm $\vec{r}_W$.

For variable-sweep aircraft, all wing polar parameters, area, $AR$, and $\vec{r}_W$ simply interpolate smoothly across a single sweep state variable $\lambda \in [0, 1]$.

## 3. Control Surfaces and Compression

Without damaged linkages or missing surfaces, ailerons, elevators, and rudder act as **incidence offsets** (or incremental $\Delta C_l$) applied directly to the Left/Right Wing, Horizontal Stabilizer, and Vertical Stabilizer stations.

High-speed control stiffening reduces to a stateless attenuation function per axis:

$$\delta_{\text{eff}} = \delta_{\text{cmd}} \cdot S \cdot g(v_{\text{IAS}})$$

where $S$ is base `Sensitivity`, and $g(v_{\text{IAS}})$ equals $1.0$ below the axis threshold (`EffectiveSpeed`) and decays monotonically above it at a rate set by `PowerLoss`. This single multiplier per axis reproduces War Thunder's high-speed compression and roll-rate lockup identically.

## 4. Mass, Center of Gravity, and Inertia

Because structural mass never changes, mass properties become a clean 1D function of remaining fuel fraction $f \in [0, 1]$ (plus discrete subtractions if ordnance or ammunition expenditure is modeled):

$$m(f) = m_{\text{empty}} + f \cdot m_{\text{fuel,max}}$$

* **Inertia tensor:** Interpolated smoothly between empty and full states (or scaled from base `MomentOfInertia` plus point-mass fuel offsets), remaining diagonal in the intact symmetric airframe ($I_{xy} = I_{yz} = 0$).
* **Center of Gravity:** Shifts strictly along the longitudinal $x$-axis as fuel burns (moving $\vec{r}_i$ relative to the CG), eliminating lateral CoG imbalance unless asymmetric external stores are explicitly included.

## 5. Propulsion and Thermal Envelope

Propulsion reduces to a single force-and-torque generator attached at the thrust line:

* **Jet engines:** Effective steady-state thrust is a 3D table lookup multiplied by base static thrust $T_0$ and an afterburner scalar:

$$T_{\text{cmd}} = T_0 \cdot \eta(\text{throttle}, M, h) \cdot k_{\text{AB}}$$



Actual thrust $T(t)$ tracks $T_{\text{cmd}}$ through a first-order lag governed by `EngineInertiaMoment` and `StandbyFriction`. Thrust vectoring (if present) simply rotates the thrust vector $\vec{T}$ in pitch/yaw by the nozzle deflection angle.
* **Propeller engines:** Modeled either as a lightweight blade-element rotor (using the same piecewise airfoil polar plus blade inertia and RPM governor) to generate thrust, reactive roll torque, and P-factor—or simplified further into a power-curve thrust equation $T = \eta_p(J) P / v$ plus an explicit torque vector $\vec{\tau}_{\text{prop}} = (P/\Omega, 0, 0)$ if blade-stall transients aren't required.
* **Thermodynamics (optional):** Drops leak/damage states completely. If WEP/overheat duration limits are needed, represent heat as one scalar thermal state $H(t)$ integrating throttle heat input minus airspeed/radiator cooling; crossing the threshold scales down $T_{\text{cmd}}$.

## 6. Control Architecture (Full-Real vs. Virtual Instructor)

The rigid-body solver above is **identical across Realistic and Simulator modes**. Mode differences live entirely in an outer control layer wrapping the plant:

* **Simulator (Full-Real):** Player inputs map directly to $(\delta_e, \delta_a, \delta_r)$ with zero intervention (or optional angular-rate damping for SAS-equipped jets).
* **Realistic (Mouse Aim / Virtual Instructor):** A PID/cascaded attitude controller sits upstream of the rigid body, converting desired velocity vector into surface deflections while enforcing two hard clamps:
1. **AoA limit:** Caps commanded pitch so $\alpha \le k_{\text{inst}} \cdot \alpha_{\text{crit,high}}$ (typically $k_{\text{inst}} \approx 0.80\text{–}0.84$), preventing stall/spin unless an explicit AoA-limiter-off toggle bypasses it.
2. **Sideslip/spin suppression:** Feeds rudder and aileron counter-commands to zero $\beta$ and damp incipient spin rates.


* **Arcade:** Runs the exact same plant and Instructor loop, applying global scalar modifiers to thrust ($k_T \gt 1$), drag ($k_D \lt 1$), and effective rotational inertia ($k_I \lt 1$).

## Minimal Per-Tick Execution Loop

With damage eliminated, one physics step of the intact model executes in a single flat pass:

0. **Sample the shared atmosphere.** `Sample Atmosphere(x, t) -> (density_kg_m3, temperature_k, speed_of_sound_mps, wind_mps)` at the CG and station positions for this tick. Use local density, sound speed, and wind for station aerodynamics. Cockpit prediction and ordnance use the same atmosphere service.
1. **Update mass state:** Compute $m$, $\mathbf{I}$, and CG offset from fuel/ammo remaining.
2. **Compute control deflections:** Run Instructor (if active) $\rightarrow$ apply speed compression $g(v_{\text{IAS}})$ to $(\delta_e, \delta_a, \delta_r)$.
3. **Evaluate propulsion:** Update spool/RPM state $\rightarrow$ output $\vec{T}$ and reactive torque $\vec{\tau}_{\text{eng}}$.
4. **Evaluate 5 aero stations:** For each station, compute $\vec{v}_i = (\vec{v}_{\text{CG}} - \vec{v}_{\text{wind}}(\vec{x}_i,t)) + \vec{\omega} \times \vec{r}_i$ (with low-pass filter on tail stations) $\rightarrow$ evaluate piecewise polar + Mach multipliers $f_k(M)$ $\rightarrow$ accumulate $\vec{F}_i$ and $\vec{r}_i \times \vec{F}_i$.
5. **Add consolidated parasitic drag & gravity:** Sum base/gear/radiator/airbrake drag and $m\vec{g}$.
6. **Integrate 6-DOF state:** Advance $\vec{v}_{\text{CG}}, \vec{\omega}$, position, and orientation quaternion by $\Delta t$.
## Validation

At matched mass, stores, atmosphere, and control settings, compare the five-station model against WTRTI Full-Real traces for roll-rate decay, yaw–roll response, and asymmetric stall and spin onset. Use StatShark reference curves for sustained turn rate and energy retention across Mach and altitude. Record the game build, test conditions, and deviations. Repeat with crosswind and shear to check that local aerodynamic forces follow the shared atmosphere.
