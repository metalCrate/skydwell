# Phase 2F ordnance solver handoff

First roadmap Phase 2 slice on synthetic fixtures only: 6-DOF axisymmetric rigid body with CxK Mach-drag scaling, signed
`distFromCmToStab` static stability, three-axis `WdK` damping, staged motor burn with pressure-scaled thrust, an
ordnance asset role (production role ID 4, schema 1), and an ordnance world path (snapshot schema 8). Model, pack and
YAML contract are in [CONTRACTS.md](../CONTRACTS.md#phase-2f-ordnance-solver) and
[ORDNANCE_SCHEMA.md](../ORDNANCE_SCHEMA.md).

Author choices open to revision: drag curve supplied as data rather than an assumed universal G7-like curve; positive
distance puts the aerodynamic center aft of the CG at body `(-value, 0, 0)`; inertia scales linearly with remaining
mass fraction; ambient pressure derived as density × 287.05287 × temperature and clamped to `[0, 101325]` Pa; motor
stages use sequential delays; a world holds one airframe or one ordnance body, not both. No guidance, autopilot, thrust
vectoring, fins, aerodynamic lift, 3-DOF projectiles, decoys, lethality or DLZ in this slice. No aircraft calibration,
fixtures or `configs/` changed.

## Local verification

Windows x64, 2026-12-15, local only.

| Command | Result |
| --- | --- |
| `dotnet format --verify-no-changes` | Pass with workspace loading warning |
| `dotnet build -c Release` | Pass, 0 warnings, 0 errors |
| `dotnet test -c Release --no-build` | 300 passed, 4 skipped, 0 failed (private reference checks skipped without root) |
| `dotnet test -c Release -p:SimInvariants=true --artifacts-path <fresh temp>` | 302 passed, 4 skipped, 0 failed |
| `dotnet run --project SimCli -c Release -- verify-configs configs/` | `atmospheres=1 terrains=1 config-set-hash=0xff34a221fc8e9829 airframes=1 ordnances=0` (hash unchanged) |
| Analyzer fixtures | `Verify.ps1` needs PowerShell 7, which is not installed; each fixture was built separately: `Clean` succeeded without RS/SKY diagnostics; `Linq`, `Random`, `Clock`, `ExplicitConcat` failed with `RS0030`; `Interpolation` with `SKY001`; `Add` and `AddAssign` with `SKY002` |
| `git diff --check` | Pass (one line-ending notice for `SimTests/SimTests.csproj`) |

`OrdnanceTests.WarmedOrdnanceTickAllocatesNothingAcrossBurnAndCoast` measured 0 allocated bytes per substep and 0 Gen 0
collections over 1,000 warmed ticks after 30 warm-up ticks, covering both motor stages, the inter-stage gap, coasting,
drag, stability moment and damping. Existing flight replay digest gates, allocation gates, RNG vectors, scratch and
snapshot tests stayed green. Hosted CI and `VerifyAssetFileHandling.ps1` (needs PowerShell 7) were not run.

## Coverage added

- Drag curve interpolation, edge clamp, `cx_k_lin` scaling, Mach, wind and rotated body flow.
- Stability moment sign, zero distance, reversed sign and sideslip direction, plus restoring pitch-rate sign.
- Independent three-axis `wdk` damping, linear scaling, and zero-speed zero-moment case.
- Single-stage mass burn, inertia scaling, sea-level/vacuum/clamped pressure thrust, and multi-stage delays, gap,
  first/second burnout and coast.
- Explicit Euler gravity/free-fall, gyroscopic cross-coupling, quaternion half-angle roll advance and body-to-world
  thrust direction.
- Definition/motor/state validation, nonfinite rejection, invariant-build rejection test.
- YAML bake/load round trip, documented schema example, deterministic bytes, 29 invalid YAML cases and 19 corrupted or
  rejected pack cases.
- World determinism, snapshot schema 8 capture/restore continuation, scratch isolation, incompatible config/path
  rejection, missing-pack rejection, `Position` routing and zero-allocation tick.

## Knowledge to record

- The ordnance role is ID 4 with section 1 schema 1; ordnance worlds use snapshot schema 8 while existing airframe and
  scaffold digests stay unchanged. (category: decision, files: SimCore/SimDef.cs, SimCore/SimWorld.cs)
- Axisymmetric ordnance stability comes from drag at the aerodynamic center: positive `dist_from_cm_to_stab_m` places
  it behind the CG, zero is neutral and negative is destabilizing. (category: constraint, files:
  SimCore/OrdnanceDynamics.cs, Docs/CONTRACTS.md)

## Independent review

[Review #212](review-212-92a486ccaca64c83a9c483345b184f56.md) approved `07e712c5fd12b2b502a0d7284686d01b0010844c` with one open low finding:

| ID | Severity | Owner | Finding |
| --- | --- | --- | --- |
| 2F-001 | Low | Pi | Nonfinite overflow in body rates could reach `Normalize` and throw `ArgumentOutOfRangeException` instead of the contracted `InvalidOperationException`. |

Fix: `OrdnanceDynamics.Step` now rejects nonfinite or zero-attitude input, checks the rate magnitude and half angle before trigonometry, and checks the combined quaternion before normalization. Regression assertions for overflow and zero attitude were added to `StepIntegratesGravityFreeFallRatesAndAttitude`. Release tests 300 passed and 4 skipped, invariant build 302 passed and 4 skipped, format clean, `verify-configs` unchanged. [Recheck #214](review-214-e554395482a04224849e0ceedba95cd4.md) approved `fd98c59a7f552cd9d1e0949ca40358e2e9586bdf` and closed 2F-001 with no open findings.
