# Own-Ship Sensor Error Injection Hook Note

Status: implemented as a partial slice of audit #13 / R3-D/E (optional own-ship INS/attitude/
velocity error injection on sensor inputs) in Phase 3E batch B37. Audit #13 remains **Partial**:
the hook is a runtime API with explicit constant per-platform errors; authored INS error
profiles, time-varying drift/random walk, clock error, separate position/velocity/attitude
error budgets per sensor mount, and navigation-suite/datalink error models are not added.

## Problem

Every sensor ran with perfect own-ship position, velocity and attitude: radars, RWRs, EW pods
and passive SARH seekers all derived sensor pose directly from exact platform kinematics, with no
way to inject navigation or attitude errors to study their effect on detection, tracking or
seeking.

## Model

- `OwnShipSensorError(Vec3d PositionErrorM, Vec3d VelocityErrorMps, Vec3d AttitudeErrorRad)` is a
  public value record (`None`/default is exact). `Validate()` requires all nine components finite.
  `AttitudeErrorQuaternion(rotationVectorRad)` returns the identity quaternion for a zero vector,
  otherwise the axis-angle quaternion for the world-frame rotation vector (radians, XYZ).
  `Apply(in error, ref sensorPosM, ref sensorVelMps, ref sensorToWorld)` adds the position and
  velocity offsets and composes the world-frame attitude-error quaternion onto the
  sensor-to-world orientation.
- `SimWorld.SetOwnShipSensorError(EntityHandle owner, Vec3d positionErrorM, Vec3d velocityErrorMps,
  Vec3d attitudeErrorRad)` stores the three offsets per live entity slot; non-finite values throw
  `ArgumentOutOfRangeException`, a dead handle throws `ArgumentException`.
  `ClearOwnShipSensorError(owner)` resets them to zero. No production asset or reference config
  authors them; errors can only be installed through the runtime API.
- Application points (`SimWorld.Rf` / `SimWorld.Sarh`): the stored error is applied after
  `ComputeSensorPose` for each sensor:
  - radar barrier 4: corrected radar sensor position, platform velocity passed to target
    evaluation/tracker and corrected radar-to-world attitude feed culling, target evaluation,
    scan-angle computation, the CCM gate and `TrackerAndFusion.Step`;
  - RWR intercept branch and EW-pod receive branch: corrected pod/RWR position and attitude
    (boresight/up derived from corrected orientation); own velocity is not an input to those
    intercept kernels;
  - EW-pod emit branch (barrier 2): corrected jammer emission position and platform velocity;
  - passive SARH `UpdateSarhOrdnance`: corrected seeker position/velocity/orientation feed the
    bistatic chaff-pool build and `EvaluateSarhSeeker` (target pool, LOS, Doppler and track
    estimate construction).
  Default zero errors leave every calculation bit-identical to legacy.
- **State/snapshot schema 16:** three per-slot error vectors are allocated, cleared in
  `ClearSoaSlot`, copied in `CopyRfTo`, and written unconditionally in `WriteRfHash`.
  `MultiBodySchemaVersion` moved `15 -> 16`; the SARH snapshot assertion and the active-seeker
  world test snapshot assertion were updated `15 -> 16` (D2 layout change). Old snapshots are
  rejected by the schema check. Reference assets, config hash and Pk digest are unchanged.
- **Still open (#13 Partial):** authored/time-varying INS error profiles (bias drift, random walk,
  clock offset), per-mount error budgets, sensor-level latency/clock effects, and using the hook
  to model handoff/datalink cue errors across the navigation suite. The hook currently injects
  one constant world-frame error per platform shared by all its sensors.

## Verification

- `SensorErrorTests.OwnShipSensorErrorsValidateAndApplyToPositionVelocityAndAttitude`: None
  validates/IsZero; a combined error adds position `(10,-5,2.5)` and velocity `(3,4,-1)` and
  rotates the sensor forward from +X to +Y for a +π/2 rotation vector about Z; zero error leaves
  inputs identical; attitude-only error leaves position/velocity untouched but changes
  orientation; NaN position and non-finite rotation vector throw.
- `MultiBodyRfCombatTests.ActiveOnboardSeekerTracksTargetWithoutLauncherBinding` extended: sets a
  non-zero error on the missile, captures a schema-16 snapshot, restores into a cloned scratch
  world with identical state hash, clears the error, advances one tick and still has a valid
  ordnance track, and verifies a NaN position error throws `ArgumentOutOfRangeException`.
- Lead gate on B37 candidate: format pass; Release 0w/0e; SensorErrorTests 1/1 plus active-seeker
  and SARH snapshot tests pass; full standard 514/510/0/4; SIM_INVARIANTS 516/512/0/4; config
  hash `0xf2e7be50c99d562e` unchanged; Pk 19 rows digest `0xae489b757e6733c4` unchanged,
  allocation/timing PASS 916.6 ms; analyzer fixtures pass; benchmark n=130 radars on mean
  1.081 ms, p50 1.017, p99 1.798, max 8.094, allocation 15,144 B; off mean 0.135, p50 0.127,
  p99 0.197, allocation 4,640 B, gen0=0.
- Pure math/API/snapshot coverage is direct; world application at each sensor site is wired by
  code inspection plus existing world suites. No new dedicated world test asserts a changed
  detection/tracking outcome under a non-zero injected error (disclosed test-depth gap).
