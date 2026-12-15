# Phase 2H — Ordnance aerodynamic control and guidance corrections

Expected handoff: Docs/Handoffs/PHASE_2H_ORDNANCE_AERO_CONTROL.md

## Objective

Correct the Phase 2F/2G ordnance plant and control loop before further Phase 2 work. Add bounded aerodynamic normal
force, induced drag and aerodynamic fin steering; replace the inverted/direct-force TVC autopilot with an
attitude/rate-damped autopilot driving fins and TVC toward the commanded acceleration; add HOBS turn-in with a
one-way latch; expose ambient pressure without clamping and floor pressure-scaled thrust at zero; remove cumulative
guidance-clock quantization drift; carry all new state through snapshots and hashing. Supersede the broken guided
payload schema 2 with schema 3 and snapshot schema 10. Keep unguided schema 1 and snapshot schema 8 unchanged.
Synthetic fixtures only; no aircraft calibration, `configs/` or real weapon data.

Locked decisions:

1. **Schema 2 is not preserved.** Unguided schema 1 is untouched. Guided ordnance bakes and loads as payload schema
   3 with required normal-force, fin and guidance blocks; schema 2 is rejected. Guided worlds use snapshot schema 10.
2. **High-AoA saturation.** Body normal force uses smooth saturation
   `CN_body = cn_max * tanh(cn_alpha * sin(alpha) / cn_max)` and fin coefficient is bounded by fin deflection and
   `cn_delta`; induced drag is `induced_drag_lin * |CN_total|^2`, so CN and induced drag remain bounded through a
   120-degree turn-in.
3. **HOBS turn-in and anti-looping.** Before positive closure is achieved, guidance commands acceleration
   perpendicular to body forward in the LOS plane, with body +Z as the deterministic fallback when the perpendicular
   projection is degenerate. The first positive-closure update latches `TurnInLatched`; after latching, non-positive
   closure outputs zero command so a passed CPA never U-turns into an infinite chase.
4. **State parity, floors and clocks.** Slew-limited fin deflections and their initialization flag plus the turn-in
   latch are in `OrdnanceState`, snapshots and the guided state hash. `AtmosphereSample` exposes `PressurePa`; thrust
   is `T_vac - (T_vac - T_sl) * (PressurePa / 101325)` with no pressure clamp and a floor of 0 N. `NextGuidanceTimeS`
   advances on its scheduled grid (`previous scheduled time + interval`, skipping missed grid times) rather than
   resetting from actual elapsed time, so 25/75 Hz on a 120 Hz tick has no cumulative quantization drift.

## Allowed modifications

- `SimCore/Contracts.cs`, `SimCore/WorldServiceContracts.cs`, `SimCore/AtmosphereService.cs`,
  `SimCore/OrdnanceDefinition.cs`, `SimCore/OrdnanceDynamics.cs`, `SimCore/SimDef.cs`, `SimCore/SimWorld.cs`
- `SimCli/ConfigBaker.cs`
- `SimTests/OrdnanceTests.cs`, `SimTests/OrdnanceGuidanceTests.cs`, `SimTests/OrdnanceClosedLoopTests.cs`,
  `SimTests/OrdnanceFixtures/`, `SimTests/SimTests.csproj` and other tests updated only for the pressure field
- `Docs/CONTRACTS.md`, `Docs/ORDNANCE_SCHEMA.md`, `Docs/ROADMAP.md`
- `Docs/Tasks/PHASE_2H_ORDNANCE_AERO_CONTROL.md`, `Docs/Handoffs/PHASE_2H_ORDNANCE_AERO_CONTROL.md`

## Acceptance criteria

1. Schema 1 unguided packs, schema 8 unguided worlds and all airframe/scaffold digests keep their bytes and behavior.
   Schema 2 packs are rejected with a clear invalid-data error. Guided YAML requires an `aerodynamics` block and a
   guidance block, bakes deterministic schema 3 packs and loads snapshot schema 10.
2. Normal force, induced drag and fins match the contract including signs, saturation, lever arms and bounded values
   at 120 degrees. Fin forces steer and bleed energy during boost and coast; zero thrust leaves fins and normal-force
   stability active.
3. TVC and fin deflection signs produce torque rotating the nose toward the commanded acceleration direction.
   Autopilot tracks desired lateral acceleration through desired body attitude and a rate-damped torque command with
   fins first and TVC as boost augmentation, respecting slew limits and deflection disks. Closed-loop tests pass for
   stationary, crossing and maneuvering targets in boost and post-burnout coast with small CPA miss and energy bleed
   during high-G turns.
4. HOBS turn-in uses perpendicular-to-body-forward LOS-plane geometry with deterministic body +Z fallback, latches
   on positive closure, and does not U-turn after CPA; tests cover negative initial Vc, 120-degree turn-in and the
   post-CPA case.
5. Pressure comes from `AtmosphereSample.PressurePa`; high-pressure and low-pressure tests show no clamp at 101325
   Pa and a 0 N thrust floor. Guidance cadence tests show anchored non-divisor 25 Hz and 75 Hz schedules over 120 Hz
   ticks without cumulative drift.
6. Fin state and turn-in latch are included in `OrdnanceState`, snapshot schema 10 copy/restore, compatibility/hash,
   invariant checks and zero-allocation guided tick coverage. Request independent review; do not self-approve.

## Knowledge to record

- Guided ordnance schema 3 replaces rejected schema 2 and uses snapshot schema 10; schema 1/8 remain unchanged for
  unguided ordnance. (category: decision, files: SimCore/SimDef.cs, SimCore/SimWorld.cs, SimCli/ConfigBaker.cs)
- Ordnance aerodynamic normal force is bounded by `cn_max * tanh(...)` with induced drag from total CN and fin
  steering; HOBS turn-in latches after positive closure to prevent post-CPA loops. (category: specification, files:
  SimCore/OrdnanceDynamics.cs, Docs/CONTRACTS.md)
