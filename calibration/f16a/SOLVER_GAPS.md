# F-16A reference: solver capability gaps

`SimCore` builds forces from five stations: two wing halves, horizontal tail, vertical tail and a drag-only fuselage. The DAVE-ML example and the UMN model describe the whole aircraft as coefficient tables; the source of the NESC aerodynamics is not confirmed. [ADR 0003](../../Docs/adr/0003-aerodynamic-representations.md) adds a table-based representation, which is not yet implemented. The tables below describe the solver as it is.

## Cannot be uniquely inferred from whole-aircraft data

Per-station area, position, lift at zero incidence, lift slope, zero and induced drag, incidence limit and post-stall shape; the wing and tail shares of lift and pitching moment; fuselage drag. Many splits reproduce the same totals and differ in damping, control power and stall. The schema requires all of these, so the draft does not bake.

## Cannot be represented

| Reference behavior | Solver today |
| --- | --- |
| Tabulated coefficients in alpha, beta and elevator | Fixed lift slope and polar per station, optional post-stall and Mach curve |
| Rate damping as separate derivatives of alpha (Clp, Cmq, Cnr and others) | Damping follows only from station positions |
| Aileron and rudder power varying with alpha and beta, with cross effects | Constant incidence offset on a station |
| Side force and moments from the body in sideslip | Vertical tail only; the fuselage station has drag only |
| Aerodynamic reference CG (35% MAC) apart from the mass CG | Station offsets are from the CG |
| Ixz | Principal inertia only |
| Leading edge flap schedule (high fidelity only) | None |
| Actuators as first-order lags with rate limits | Rate limits only |
| Flight control law of the reference, not yet read | Own direct, SAS and FBW laws |

## Unknown until the package is read

Engine tables, throttle gearing, engine lag and engine angular momentum. The solver has one maximum-thrust table in altitude and Mach, a linear throttle and a single lag. Whether the reference's relaxed stability behaves under a station model is untested.
