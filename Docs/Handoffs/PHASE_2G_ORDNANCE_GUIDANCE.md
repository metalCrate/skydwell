# Phase 2G ordnance guidance handoff

Second roadmap Phase 2 slice on synthetic fixtures only: optional outer PN/APN guidance, canonical midcourse and
terminal guidance clocks, a gain-scheduled inner rate-damping autopilot, smoothly limited thrust vectoring authority
with slew, a world-owned target track estimate, ordnance payload schema 2 and snapshot schema 9. The contract is in
[CONTRACTS.md](../CONTRACTS.md#phase-2g-ordnance-guidance-and-thrust-vectoring) and the schema in
[ORDNANCE_SCHEMA.md](../ORDNANCE_SCHEMA.md).

Author choices open to revision: PN uses `a_raw = N * Vc * (losRate x losUnit)` and APN adds `(N / 2)` times the
track acceleration perpendicular to the line of sight; the 2 s terminal switch is fixed and the configured midcourse
and terminal rates are bounded to the canonical 20–30 Hz and 50–100 Hz clocks; the track is a caller-owned snapshot
estimate that does not advance by itself; TVC feedforward uses `atan2(mass * a_lateral, thrust)` and the damping gain
schedule is `q_ref / (q + q_ref) * T_ref / (T + T_ref)`; guidance requires a motor; guided worlds use schema 9 while
schema 1 packs, schema 8 worlds and all existing airframe/scaffold digests keep their bytes. No seekers, sensor-driven
tracking, aerodynamic lift, fins or surfaces, 3-DOF projectiles, decoys, lethality or DLZ in this slice. No aircraft
calibration, `configs/` or `calibration/` files changed.

## Local verification

Windows x64, 2026-12-15, local only.

| Command | Result |
| --- | --- |
| `dotnet format --verify-no-changes` | Pass with workspace loading warning |
| `dotnet build -c Release` | Pass, 0 warnings, 0 errors |
| `dotnet test -c Release --no-build` | 308 passed, 4 skipped, 0 failed |
| `dotnet test -c Release -p:SimInvariants=true --artifacts-path <fresh temp>` | 310 passed, 4 skipped, 0 failed |
| `dotnet run --project SimCli -c Release -- verify-configs configs/` | `atmospheres=1 terrains=1 config-set-hash=0xff34a221fc8e9829 airframes=1 ordnances=0` (hash unchanged) |
| Analyzer fixtures | `Verify.ps1` needs PowerShell 7, which is not installed; each fixture was built separately with the expected results as in Phase 2F |

`OrdnanceGuidanceTests.GuidedWorldSnapshotScratchTrackAndAllocationContracts` measured 0 allocated bytes per substep
and 0 Gen 0 collections over 1,000 warmed ticks after 30 warm-up ticks on a guided world with active motor thrust,
aero loads, guidance updates and TVC. Existing replay gate digests, allocation gates, RNG vectors and scratch/snapshot
tests stayed green. Hosted CI and `VerifyAssetFileHandling.ps1` (needs PowerShell 7) were not run.

## Coverage added

- Guided schema 2 pack round trip and the documented guided YAML example; schema 1 packs unchanged.
- PN/APN commands, soft acceleration limit, terminal below 2 s, midcourse otherwise, clock hold, invalid track, zero
  range and receding cases.
- TVC thrust direction and lever moment, reversed signs, zero thrust and unguided deflection ignored, slew to zero
  after burnout.
- Autopilot feedforward, rate-damping signs, first-tick initialization, slew limit, inverse dynamic-pressure and
  thrust gain scheduling, and combined deflection disk validation.
- Guidance YAML value/range/unit/unknown-key rejection, guidance without a motor, guidance state bounds, corrupt or
  truncated schema 2 packs and unsupported schema 3.
- Guided world schema 9, track getter/setter validation and hashing, snapshot/restore with track replacement, scratch
  isolation, deterministic repeat runs and zero-allocation tick.
- High-off-boresight TVC launch sweep from 0 to 150 degrees in 15-degree steps over 4 s with full aero: bounded peak
  rate, bounded tail rate and bounded tick-to-tick rate change, no uncontrolled wiggle.

## Knowledge to record

- Guided ordnance payload schema 2 and snapshot schema 9 extend Phase 2F schema 1/8; unguided packs, schema 8 worlds
  and existing airframe/scaffold digests stay unchanged. (category: decision, files: SimCore/SimDef.cs,
  SimCore/SimWorld.cs, SimCli/ConfigBaker.cs)
- Guidance reads a world-owned track estimate rather than a ground-truth entity; midcourse and terminal clocks come
  from configured rates bounded to the canonical table, switching at estimated time to go below 2 s. (category:
  specification, files: SimCore/OrdnanceDynamics.cs, Docs/CONTRACTS.md)

## Independent review

Pending.
