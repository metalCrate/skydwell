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
| `dotnet test -c Release --no-build` | 309 passed, 4 skipped, 0 failed |
| `dotnet test -c Release -p:SimInvariants=true --artifacts-path <fresh temp>` | 311 passed, 4 skipped, 0 failed |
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
- Autopilot feedforward, rate-damping signs, first-tick initialization, vector slew limit with a deflection-disk
  regression, inverse dynamic-pressure and thrust gain scheduling, and combined deflection disk validation.
- Guidance YAML value/range/unit/unknown-key rejection, guidance without a motor, guidance state bounds, corrupt or
  truncated schema 2 packs and unsupported schema 3.
- Guided world schema 9, track getter/setter validation and hashing, explicit guided-field and track snapshot
  capture/restore assertions with track replacement, scratch isolation, deterministic repeat runs and zero-allocation
  tick.
- High-off-boresight TVC launch sweep from 0 to 150 degrees in 15-degree steps over 4 s with full aero: bounded peak
  rate, bounded tail rate and bounded tick-to-tick rate change, no uncontrolled wiggle.

## Knowledge to record

- Guided ordnance payload schema 2 and snapshot schema 9 extend Phase 2F schema 1/8; unguided packs, schema 8 worlds
  and existing airframe/scaffold digests stay unchanged. (category: decision, files: SimCore/SimDef.cs,
  SimCore/SimWorld.cs, SimCli/ConfigBaker.cs)
- Guidance reads a world-owned track estimate rather than a ground-truth entity; midcourse and terminal clocks come
  from configured rates bounded to the canonical table, switching at estimated time to go below 2 s. (category:
  specification, files: SimCore/OrdnanceDynamics.cs, Docs/CONTRACTS.md)

## Review fixes

[Review #221](review-221-367d0cba920945318372c5cf70e3f88b.md) requested changes on `248377408068a4bb4433781d3af39195154c6299`:

| ID | Severity | Owner | Fix |
| --- | --- | --- | --- |
| 2G-001 | High | Pi | Snapshot capture/restore is an in-memory copy of the complete mutable `SimWorld` state through `CopyTo`; `CaptureSnapshot` passes the guided `OrdnanceState` and `CopyTo` copies all guided fields and `TargetTrack`. Added a comment and explicit assertions that a snapshot carries every guided state field and track and that restore returns both to the captured values. |
| 2G-002 | Medium | Pi | `Prepare(definition, state)` now explicitly rejects nonfinite `NextGuidanceTimeS` and `CommandedAccelerationMps2` in the guided bounds check, in addition to the finite-state `Prepare` check. Tests cover positive infinity, NaN and infinity. |
| 2G-003 | Medium | Pi | TVC slew now moves the deflection vector along the straight segment toward its command by at most `slewRate * dt`; since the previous vector and softly limited command are both inside the maximum-angle disk, every result stays inside it. Regression test uses the reported `(0.7M, 0.7M)` transition; contract and task wording updated. |

IDs and severities assigned by the author. Release tests 309 passed and 4 skipped, invariant build 311 passed and 4 skipped, format clean, `verify-configs` unchanged. [Recheck #223](review-223-b8dac7a1755b4080bd8ad6d695b36098.md) approved `4a030042946a176a593d258365b6df1227f87879` and closed 2G-001 through 2G-003 with no open findings.

## Independent review

[Review #221](review-221-367d0cba920945318372c5cf70e3f88b.md) requested changes; [Recheck #223](review-223-b8dac7a1755b4080bd8ad6d695b36098.md) approved `4a030042946a176a593d258365b6df1227f87879` with no open findings.
