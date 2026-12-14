---
title: "Reference airframe candidates: P-51D and F-16A"
status: research-note
last_verified: "2026-12-14"
sources:
  - "LLM-generated summary supplied by the user on 2026-12-14. No figure below has been checked against a primary source."
---

# Reference airframe candidates: P-51D and F-16A

Candidate pair for the Phase 1 [reference airframes](../ROADMAP.md): P-51D first (open loop), F-16A once fly-by-wire control laws exist.

**Every number here is unverified.** Do not copy a value into an asset until the calibration slice has traced it to a primary source and recorded it under `meta.sources` or `meta.estimates`.

## Why this pair

| Axis | P-51D | F-16A |
| --- | --- | --- |
| Speed range | Subsonic to about Mach 0.80 | Subsonic to about Mach 2.0 |
| Wing | Straight, aspect ratio about 5.9 | Cropped delta, aspect ratio about 3.0 |
| Stability and controls | Stable, reversible mechanical | Relaxed pitch stability, digital fly-by-wire |
| Propulsion | Piston with two-stage supercharger and propeller | Afterburning turbofan (F100-PW-200) |
| Ground operations | Tailwheel | Nosewheel |

Neither covers heavy low-thrust aircraft, tailless deltas or canards.

## P-51D

| Quantity | Claimed value |
| --- | --- |
| Wing area, span, aspect ratio | 233–235 ft² (21.83 m²), 37 ft (11.28 m), 5.83–5.9 |
| Horizontal tail area, span | 45.4 ft², 13.1 ft |
| Vertical tail area, span | 14.8 ft², 4.7 ft |
| Empty, combat, maximum takeoff weight | 7,635 lb, 9,200 lb, 12,100 lb |
| Clean zero-lift drag | 0.0163 |
| Airfoils | NAA/NACA 45-100 series at the root, NACA 66 series at the tip |
| Engine (V-1650-7) | 1,490 hp military, 1,720 hp war emergency |
| Top speed | 440 mph at 25,000 ft |
| Stall speed, climb rate, ceiling | 100 mph, 3,200 ft/min, 41,900 ft |

Expected estimates:

- Principal inertias: no clean published tensor. Estimate from radii of gyration (Raymer, Roskam) or compare with JSBSim.
- Thrust: derive from shaft power and propeller efficiency (`T = η P / V`, limited at low speed).
- Aft fuselage tank: static margin drops sharply when it is full. Calibrate at combat fuel with the aft tank empty.

## F-16A

| Quantity | Claimed value or source |
| --- | --- |
| Wing area | 300 ft² (27.87 m²) |
| Geometry, mass, inertia, high-angle behavior, control-law schedules | NASA TP-1538 (Nguyen et al., 1979) |
| Cross-product inertia `Ixz` | about 1,331 kg·m² |
| Angle-of-attack limit | 25.5° |
| Clean zero-lift drag | 0.017 at Mach 0.9, 0.039 at Mach 1.0 |
| Specific excess power, sea level, 1 g | 275 m/s at Mach 0.8, 183 m/s at Mach 1.0 |
| Thrust and energy-maneuverability charts | T.O. 1F-16A-1, T.O. 1F-16A-1-1, SAC sheets |
| Supersonic data | NASA TP-3355 and afterbody drag studies |

Cautions:

- Choose Block 10 or Block 15 before collecting numbers. Block 15 has a larger horizontal tail (claimed 25%).
- TP-1538 is low-speed data. Supersonic drag and lift slope need other sources.
- Strake vortex lift and body lift must be folded into effective wing and tail station curves.

## Doubts to resolve during sourcing

- The Block 15 tail enlargement is often quoted as about 30%, not 25%.
- The specific excess power and drag figures have no page or chart reference.
- It is not confirmed that TP-3355 holds the supersonic data attributed to it.
- AIM-120 capability came after the original F-16A.
- The T.O. manuals' public availability and redistribution status are unconfirmed.
- The summary implies `Ixz` drives the roll coupling. The gyroscopic term with unequal principal inertias already produces most inertial coupling.

## Solver gaps before calibration

The summary assumes features the solver does not have. Current behavior is specified in [CONTRACTS.md](../CONTRACTS.md).

| Needed | Current solver | Affects |
| --- | --- | --- |
| Thrust as a table over altitude and Mach | Constant maximum thrust times throttle, with optional lag | Both |
| Fuel flow varying with flight condition | Proportional to throttle only | Both |
| CG and inertia that follow the tank sequence | One tank, linear in remaining fuel | P-51D |
| `Ixz` in the inertia tensor | Diagonal only | F-16A |
| Actuators and control laws | Direct deflection | F-16A, and any stability augmentation |
| Supersonic aerodynamic-center shift | Fixed station positions | F-16A |

## Decisions (user, 2026-12-14)

The user gave these in chat when approving the control-law slice. The matching Moldarium record, `skydwell.flight.calibration-prerequisites`, awaits the user's acceptance.

- F-16A: Block 10, matching NASA TP-1538.
- Build on synthetic fixtures first: the altitude and Mach thrust table before P-51D calibration; `Ixz` and the Mach-dependent aerodynamic-center shift before F-16A calibration.
- Multi-tank CG is outside Phase 1. Interpolate on one fuel fraction and calibrate the P-51D at combat fuel.
- This note stays unverified. The user supplies verified, source-cited datasets (P-51D first) after the prerequisite slices are approved and the YAML schema is locked. Agents do not source or estimate real aircraft data.
- F-16A uses only the public NASA and open-literature dataset the user supplies, not the T.O. 1F-16A manuals. Secondary energy-maneuverability targets without a public primary source are marked in `meta.estimates`.

## Control-law parameters

Keep actuator slew rates, deflection limits, dynamic-pressure gain schedules, angle-of-attack and load-factor soft limits, and rate-loop gains in the airframe YAML and `.simdef` schema. Do not hardcode values for the synthetic airframe, so that real data can replace them without solver changes.
