# Phase 1D — Headless five-station airframe

Run one synthetic airframe through the normal fixed-step tick using the approved atmosphere and baked asset pipeline. This slice establishes a deterministic rigid-body baseline for later calibration.

- Define and validate a role 3 YAML and binary payload for mass, diagonal inertia, thrust, stations and linear pre-stall polars.
- Evaluate mirrored wings, horizontal and vertical stabilizers, and fuselage drag from per-station air-relative flow. Integrate translation and rotation with gravity, direct control input and steady thrust.
- Verify force and moment signs, symmetry, crosswind response, snapshot and scratch behavior, replay determinism, and warmed allocations with Release tests.
- Run the baked fixture through the CLI and submit the revision for independent review.

Calibration, post-stall and Mach curves, propulsion lag, fuel burn, control laws, ground contact and client integration are later slices.
