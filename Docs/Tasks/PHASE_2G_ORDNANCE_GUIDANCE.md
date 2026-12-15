# Phase 2G — Ordnance guidance, autopilot and thrust vectoring

Expected handoff: Docs/Handoffs/PHASE_2G_ORDNANCE_GUIDANCE.md

## Objective

Implement the guidance/autopilot slice of roadmap Phase 2 on synthetic fixtures: optional outer PN/APN guidance
ticking on the canonical midcourse and terminal clocks, a gain-scheduled inner rate-damping autopilot, thrust
vectoring authority with slew and smooth saturation, a track-estimate input owned by the world, ordnance payload
schema 2 and snapshot schema 9. Stop before seekers, sensor-driven tracking, aerodynamic lift, fins or surfaces,
3-DOF projectiles, decoys, terminal lethality and DLZ. No aircraft calibration, configuration or research changes.

## Allowed modifications

- `SimCore/OrdnanceDefinition.cs`, `SimCore/OrdnanceDynamics.cs`, `SimCore/SimDef.cs`, `SimCore/SimWorld.cs`
- `SimCli/ConfigBaker.cs`
- `SimTests/OrdnanceGuidanceTests.cs`, `SimTests/OrdnanceFixtures/guided-ordnance.yaml`,
  `SimTests/SimTests.csproj`, `SimTests/OrdnanceTests.cs`
- `Docs/CONTRACTS.md`, `Docs/ORDNANCE_SCHEMA.md`, `Docs/ROADMAP.md`
- `Docs/Tasks/PHASE_2G_ORDNANCE_GUIDANCE.md`, `Docs/Handoffs/PHASE_2G_ORDNANCE_GUIDANCE.md`

## Acceptance criteria

1. An optional `guidance` block validates mode (`pn` or `apn`), positive navigation constant and maximum
   acceleration, midcourse rate in [20, 30] Hz, terminal rate in [50, 100] Hz, TVC maximum angle below a right
   angle, positive slew and lever, nonnegative rate damping, and positive dynamic-pressure and thrust references.
   Guidance requires a motor. Guided packs bake deterministic schema 2 payloads; schema 1 packs keep their bytes.
2. Outer guidance computes PN from the track estimate and adds the APN perpendicular target-acceleration term.
   Commands are softly limited with `tanh`; invalid tracks, zero range and non-positive closing give zero. Terminal
   rate applies when estimated time to go is below 2 s; updates run on their scheduled flight-elapsed times and
   hold between updates.
3. The autopilot converts the held command into body axes, applies feedforward and rate damping with gains scheduled
   inversely in dynamic pressure and instantaneous thrust, softly limits the vector deflection to the maximum angle,
   initializes the actuator on the first tick and slews the deflection vector along the straight segment toward its command, staying inside the maximum-angle disk, thereafter. Thrust tilts by `(1, tan(yaw), tan(pitch))`
   normalized times thrust with moment about the aft lever; zero thrust yields zero TVC force and moment.
4. A world holds a target track estimate with finite position, velocity and acceleration plus a valid flag, settable
   only on guided worlds, copied by snapshots and scratch clones and included in the guided state hash. Guided worlds
   use snapshot schema 9; unguided schema 8 and existing airframe/scaffold schemas and digests stay unchanged.
5. Tests cover guidance formulas, soft limits, clocks and holding, autopilot signs, scheduling, slew, TVC force and
   moment, schema 1/2 bake and load, invalid YAML and binary rejection, guided world snapshot/scratch/hash/track
   behavior, a warmed zero-allocation guided tick, invariant rejection, and a high-off-boresight TVC sweep with no
   uncontrolled wiggle.
6. Record the contract in `Docs/CONTRACTS.md`, schema in `Docs/ORDNANCE_SCHEMA.md`, status in `Docs/ROADMAP.md`, and
   request independent review; do not self-approve.

## Knowledge to record

- Guided ordnance payload schema 2 and snapshot schema 9 extend Phase 2F schema 1/8; unguided packs and existing
  digests stay unchanged. (category: decision, files: SimCore/SimDef.cs, SimCore/SimWorld.cs, SimCli/ConfigBaker.cs)
- Guidance reads a world-owned track estimate rather than a ground-truth entity; midcourse and terminal clocks come
  from configured rates bounded to the canonical table. (category: specification, files: SimCore/OrdnanceDynamics.cs,
  Docs/CONTRACTS.md)
