# Phase 1H — Fuel burn and mass properties

Add opt-in fuel to the approved fixed-step airframe, following the mass model in [SIMPLIFIED_FM.md](../design/SIMPLIFIED_FM.md#4-mass-center-of-gravity-and-inertia).

- Burn fuel in proportion to the running throttle and stop thrust when the tank is empty.
- Vary mass, principal inertia and the longitudinal CG with remaining fuel, and measure station arms from the moving CG.
- Extend airframe packs with the optional fuel definition and preserve the behavior and bytes of packs without it.
- Keep the burned fuel in flight snapshots, scratch copies and state hashes.
- Check numeric mass, inertia and arm effects, burn, flameout, initial state limits, replay, invalid packs and warmed allocation before independent review.

Constraint from the user: flight-model extensions (tail airflow lag, propulsion lag, fuel-dependent mass and inertia) stay on synthetic fixtures. Do not request reference aircraft data before the first reference airframe calibration starts, after the extended 5-station solver and its synthetic regression gates are frozen.

Thrust-specific fuel consumption with Mach and altitude, idle flow, stores and ammunition mass, and calibration are separate work.
