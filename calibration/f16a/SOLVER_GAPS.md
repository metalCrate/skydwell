# F-16A reference: solver capability gaps

This report was written for the rejected station-model research draft on 2026-12-14. The table-based representation requested by [ADR 0003](../../Docs/adr/0003-aerodynamic-representations.md) has since been implemented (Phases 2D/2E; see [CONTRACTS.md](../../Docs/CONTRACTS.md#aerodynamic-representations)), so the statement below that it is not implemented is historical. The station-split gaps apply only to the old station-based draft; the separate [approximate F-16 test fixture](TEST_AIRFRAME.md) uses the table representation and generic FBW, with its remaining model limits documented there.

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
| Leading edge flap schedule (high fidelity only) | None |
| Actuators as first-order lags with rate limits | Rate limits only |
| Flight control law of the reference, not yet read | Own direct, SAS and FBW laws |

## Unknown until the package is read

Engine tables, throttle gearing, engine lag and engine angular momentum. The solver has one maximum-thrust table in altitude and Mach, a linear throttle and a single lag. Whether the reference's relaxed stability behaves under a station model is untested.
