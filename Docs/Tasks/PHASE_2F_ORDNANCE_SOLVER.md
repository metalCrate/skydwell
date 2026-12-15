# Phase 2F — 6-DOF axisymmetric ordnance solver

Expected handoff: Docs/Handoffs/PHASE_2F_ORDNANCE_SOLVER.md

## Objective

Implement the first roadmap Phase 2 slice on synthetic fixtures: the 6-DOF axisymmetric ordnance rigid body with
`CxK` Mach-drag scaling, `distFromCmToStab` static stability, `WdK` angular damping, motor burn with a staged
schedule and pressure-scaled thrust, an ordnance asset role and pack schema, and a deterministic, allocation-free
ordnance tick in `SimWorld`.

This slice stops before guidance and autopilot, thrust vectoring, fins and control surfaces, 3-DOF gun projectiles,
chaff and flares, terminal lethality, DLZ baking, entity spawning beyond one ordnance body in a world, and any
aircraft calibration or research. The P-51D stays frozen and the F-16A stays in draft.

## Allowed modifications

- `SimCore/OrdnanceDefinition.cs`, `SimCore/OrdnanceDynamics.cs`, `SimCore/SimDef.cs`, `SimCore/SimWorld.cs`
- `SimCli/ConfigBaker.cs`, `SimCli/Program.cs`
- `SimTests/OrdnanceTests.cs`, `SimTests/OrdnanceFixtures/`, `SimTests/SimTests.csproj`
- `Docs/CONTRACTS.md`, `Docs/ORDNANCE_SCHEMA.md`, `Docs/INDEX.md`, `Docs/ROADMAP.md`
- `Docs/Tasks/PHASE_2F_ORDNANCE_SOLVER.md`, `Docs/Handoffs/PHASE_2F_ORDNANCE_SOLVER.md`

## Acceptance criteria

1. An immutable `OrdnanceDefinition` validates launch mass, axisymmetric axial and transverse inertia, reference
   area and length, nonnegative `cx_k_lin`, a piecewise-linear drag-versus-Mach curve with at least two strictly
   ordered nonnegative knots and nonnegative drag values, signed `dist_from_cm_to_stab_m`, nonnegative three-axis
   `wdk`, and an optional motor whose stages have ordered delays, positive burn times and propellant, and
   sea-level/vacuum thrust with `0 <= sea_level <= vacuum` and positive vacuum thrust. Total propellant leaves a
   positive dry mass.
2. The solver samples the shared atmosphere and uses the air-relative velocity in body axes. Drag is
   `0.5 * rho * V^2 * area * cx_k * Cd(Mach)` opposing the flow, with the Mach curve clamped at its ends. The drag
   force acts at the aerodynamic center at body X `-dist_from_cm_to_stab_m`, so positive distance is stable. Angular
   damping is `-0.5 * rho * V * area * length^2 * (wdk .* body_rate)`. At zero airspeed aerodynamic force and moment
   are zero.
3. Motor thrust is along body +X with no moment. A stage burns linearly over its burn time after its delay and
   leaves its propellant burned afterwards. Ambient pressure is derived from sampled density and temperature, and
   thrust interpolates linearly from sea-level thrust at standard sea-level pressure to vacuum thrust at zero
   pressure, clamped to that pressure range. Mass decreases by burned propellant. Inertia about both axes scales
   linearly with the remaining mass fraction.
4. The tick adds gravity `9.80665 m/s^2` downward, integrates velocity and position with the existing explicit
   scheme, integrates body rates with axisymmetric diagonal inertia including the gyroscopic term, and advances
   the quaternion by the same half-angle method as the airframe. Nonfinite state is rejected. Repeated ticks,
   snapshot capture/restore continuation and scratch cloning match the existing replay contract, with snapshot
   schema 8 for an ordnance world and unchanged serialization and digests for worlds without one.
5. `role: ordnance` YAML validates required provenance metadata, rejects unknown keys, invalid units and values,
   and bakes deterministic version 1 packs with production role ID 4 and payload schema 1. Existing pack bytes,
   `configs/` and the config-set hash stay unchanged. A world factory accepts an ordnance path and an atmosphere
   path from the loaded set.
6. Tests cover every rule on synthetic fixtures: drag scaling and Mach interpolation/clamping, wind and body
   rotation, stability sign and reversal, independent three-axis damping and zero-speed behavior, single-stage and
   multi-stage/dual-pulse thrust and mass burn, pressure scaling, gravity and free fall, rotational coupling,
   baker/loader round trip and corruption rejection, snapshot/scratch parity, invariant rejection and a warmed
   zero-allocation ordnance tick.
7. Record the contract in `Docs/CONTRACTS.md`, the schema in `Docs/ORDNANCE_SCHEMA.md`, and update the index and
   roadmap. Request independent review; do not self-approve.

## Knowledge to record

- The ordnance role is ID 4 with section 1 schema 1; ordnance worlds use snapshot schema 8 while existing
  airframe and scaffold digests stay unchanged. (category: decision, files: SimCore/SimDef.cs, SimCore/SimWorld.cs)
- Axisymmetric ordnance stability comes from drag at the aerodynamic center, null, or forward of the center of
  mass through the signed `dist_from_cm_to_stab_m` convention. (category: constraint, files: SimCore/OrdnanceDynamics.cs, Docs/CONTRACTS.md)
