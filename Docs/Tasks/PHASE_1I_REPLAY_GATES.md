# Phase 1I — Flight-model replay gates

Freeze the synthetic flight-model extensions as regression gates.

- Pin state digests for a scripted 240-tick maneuver on the Phase 1D baseline, station polars, tail lag, engine lag, fuel, and all of tail lag, engine lag and fuel together.
- Leave solver code, assets and default configs unchanged.
- Request independent review.

Constraint from the user: all remaining Phase 1 flight-model extensions (tail airflow lag, propulsion lag, and fuel-dependent mass and inertia) stay on synthetic fixtures until they are implemented, independently approved, and frozen as regression gates. Request real reference aircraft data only when starting the first reference airframe calibration slice.

Calibration, control laws, ground contact and the other remaining Phase 1 deliverables are separate work.
