# Own-Ship Sensor Error Injection Hook Note

Status: **verified partial slice** of audit #13 / R3-D/E (optional own-ship INS/attitude/
velocity error injection on sensor inputs) in Phase 3E batch B37 (review #784 approved `10b926e`,
findings none; code `b8fb6f7` with fixes `72889e3`/`5c05177`, coverage fix `44bf891`), extended
by B38 with a causal differential radar-detection world assertion (test/docs only; review #794
approved `f7c57d5`, findings none after differential test `3c809e1` and docs/perf-row fixes). Audit #13 remains **Partial**:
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
  public value record (`None`/default is exact). `Validate()`/`ValidateComponents(positionErrorM,
  velocityErrorMps, attitudeErrorRad)` require all nine components finite and report the offending
  lower-camel parameter name (`positionErrorM`/`velocityErrorMps`/`attitudeErrorRad`).
  `AttitudeErrorQuaternion(rotationVectorRad)` returns the identity quaternion for a zero vector,
  otherwise the axis-angle quaternion for the world-frame rotation vector (radians, XYZ). The
  magnitude is computed overflow-safely (normalised by the largest component); a non-finite
  magnitude or one above `1e6` rad is rejected with `ArgumentOutOfRangeException`, so extreme
  finite vectors such as `(1e200,0,0)` never produce NaN quaternions.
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
  - radar barrier 1 (transmit): corrected radar sensor position, platform velocity and
    radar-to-world attitude feed `ApertureScheduler`/`WaveformEmitter` and the emitted `RfEmission`
    position/velocity/beam direction;
  - radar barrier 4: corrected radar sensor position, platform velocity passed to target
    evaluation/tracker and corrected radar-to-world attitude feed culling, target evaluation,
    scan-angle computation, the CCM gate and `TrackerAndFusion.Step`;
  - RWR intercept branch and EW-pod receive branch: corrected pod/RWR position and attitude
    (boresight/up derived from corrected orientation); own velocity is not an input to those
    intercept kernels;
  - EW-pod emit branch (barrier 2): corrected jammer emission position and platform velocity;
  - passive SARH `UpdateSarhOrdnance`: corrected seeker position/velocity/orientation feed the
    bistatic chaff-pool build (`ChaffBistaticCellSpec.ReceiverPosM/ReceiverVelMps` use the corrected
    seeker position/velocity, so range-sum, receiver-referenced angle and bistatic path-rate
    Doppler all see the injected error) and `EvaluateSarhSeeker` (target pool, LOS, Doppler and
    track estimate construction);
  - active ARH acquisition-basket selection in barrier 5: the onboard radar sensor pose used for
    `SelectBasketTrack` is corrected by the seeking missile's stored error.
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
  orientation; invalid position/velocity/attitude components report `positionErrorM`,
  `velocityErrorMps`, `attitudeErrorRad`; non-finite and `(1e200,0,0)` rotation vectors throw,
  while a large usable `(1000,0,0)` vector stays finite.
- `MultiBodyRfCombatTests.ActiveOnboardSeekerTracksTargetWithoutLauncherBinding` extended: sets a
  non-zero error on the missile, captures a schema-16 snapshot, restores into a cloned scratch
  world with identical state hash, installs an acquisition basket around the predicted target
  cue, advances one tick with the non-zero error installed (exercising corrected radar
  transmit/receive geometry and the corrected barrier-5 ARH basket-selection branch) and asserts
  the resulting ordnance track is valid, clears the error, advances one tick and still has a valid
  ordnance track; non-finite position/velocity and the extreme `(1e200,0,0)` attitude error report
  `positionErrorM`/`velocityErrorMps`/`attitudeErrorRad`.
- Lead gate on the post-review-fix candidate: format pass; Release 0w/0e; SensorErrorTests 1/1
  plus active-seeker and SARH snapshot tests pass; full standard 514/510/0/4; SIM_INVARIANTS
  516/512/0/4; config hash `0xf2e7be50c99d562e` unchanged; Pk 19 rows digest
  `0xae489b757e6733c4` unchanged, allocation/timing PASS 832.9 ms; analyzer fixtures pass;
  benchmark n=130 radars on mean 1.037 ms, p50 0.989, p99 1.415, max 7.801, allocation
  15,144 B; off mean 0.131, p50 0.126, p99 0.194, allocation 4,640 B, gen0=0. (Initial
  candidate b8fb6f7 gate: 514/510, 516/512, Pk 916.6 ms, on 1.081/1.017/1.798 max 8.094, off
  0.135/0.127/0.197.)
- B38 behavioural differential verification: `MultiBodyRfCombatTests.ActiveOnboardSeekerTracksTargetWithoutLauncherBinding`
  clears the acquisition basket, records the baseline Firm radar track id/`LastDetectionTimeS`,
  clones an identical no-error control world, installs a 500 km own-ship position error on the
  missile and advances both worlds 10 ticks (`Dt = 1/120 s`). The no-error control's Firm track
  keeps refreshing (`LastDetectionTimeS > baseline`), while in the error world the displaced
  onboard radar produces **no fresh detections** for that track (`errorRefreshed == false`, even
  if the stale track is still present/coasting). This is a causal differential assertion: if
  `SetOwnShipSensorError` were neutralized both branches would refresh and the test would fail.
  It demonstrates the hook changes a real radar detection outcome, not only stored state/snapshot
  hashes. Radar (B38), SARH (B39), and RWR/EW-pod receive/latch (B40 below: RWR intercept
  events, EW pod Capture and RGPO WalkOff) outcomes now have causal differential verification;
  the EW-pod *emit* error application site remains covered by code inspection and the B37 API/
  snapshot tests rather than an isolated non-zero-error outcome assertion.
- B38 lead gate: format pass; Release 0w/0e; focused active-seeker world test pass; full standard
  514/510/0/4; SIM_INVARIANTS 516/512/0/4; config hash `0xf2e7be50c99d562e` unchanged; Pk
  digest `0xae489b757e6733c4` unchanged, allocation/timing PASS 991.5 ms; analyzer fixtures pass;
  benchmark n=130 radars on mean 1.088 ms, p50 1.024, p99 1.776, max 8.092, allocation
  15,144 B; off mean 0.144, p50 0.128, p99 0.235, allocation 4,640 B, gen0=0. No production
  code changed in B38.

## B39 SARH seeker differential outcome verification (test/docs only; verified review #801)

- `SarhSeekerTests.OwnShipSensorErrorSuppressesSarhSeekerLockVersusNoErrorControl`: two identical
  deterministic SARH worlds (`CreateSarhWorld(606UL)`); the error world installs a 500 km own-ship
  position error on the missile, both advance 90 ticks, then the no-error control seeker state is
  `Locked` or `Coasting` while the error-world seeker is neither Locked nor Coasting. This is a
  causal differential outcome check for the passive SARH application branch (corrected seeker pose
  drives the target pool, bistatic chaff cell receiver pose and `EvaluateSarhSeeker`), so a
  neutralized hook/pose correction fails the error-world assertion while the control proves the
  fixture otherwise locks. No production/schema/asset change. (RWR/EW-pod outcome verification is
  added by B40 below.)
- B39 lead gate: format pass; Release 0w/0e; focused SARH differential test pass; full standard
  515/511/0/4 (one new test); SIM_INVARIANTS 517/513/0/4; config hash `0xf2e7be50c99d562e`
  unchanged; Pk digest `0xae489b757e6733c4` unchanged alloc/timing PASS 828.6 ms; analyzer
  fixtures pass; benchmark n=130 radars on mean 1.082 ms, p50 1.024, p99 1.762, max 8.271,
  allocation 17,008 B; off mean 0.146, p50 0.141, p99 0.218, allocation 3,712 B, gen0=0
  (allocation counters vary between runs as previously noted; Pk zero-allocation gate authoritative).

## B42 Late own-ship error on the emitting EW pod removes RGPO seduction (test/docs only; review #819 fixes pending recheck)

- `MultiBodyRfCombatTests.LateOwnShipSensorErrorOnEmittingEwPodRemovesRgpoSeductionVersusNoErrorControl`:
  two identical non-ECCM worlds (`seed 202`, same shooter/target/chaff spawns, shooter radar Stt on)
  use a frozen-during-emission EW pod fixture (`max_range_offset_m: 900`, `pod_limits:
  receive_while_transmitting: false`, `hold_timeout_s: 10.0`). **Receive/look-through is disabled
  and the hold timeout is extended so the pod cannot refresh or time out during WalkOff**; it
  advances tick by tick until the error-world EW pod reaches RGPO `WalkOff` with positive range
  offset using zero own-ship error, then installs a `1e9 m` own-ship position error on the
  target/emitting pod only. Because `ReceiveWhileTransmitting=false`, the late error cannot change
  the pod's receive/latch state during WalkOff (canReceive false); its only remaining effect is
  the world barrier-2 **emit** error application on the emitted `RfEmission` position/velocity.
  At tick 180 the test asserts the error-world EW pod is **still `WalkOff` with `RangeOffsetM > 0`**
  (actively emitting) and both control and error-world radars retain at least one target track
  (`MaxTargetTrackError` returns `(MaxErrorM, TargetTracks)` and counts are asserted `>= 1`).
  The no-error control non-ECCM radar track is seduced by RGPO (`> 120 m`), whereas the displaced
  late-emitter world stays `< 100 m` and `< control`: neutralizing the barrier-2 emit error
  application would make the error world emit from the true pod position like the control and fail
  the test. (Earlier candidate `f0b91eb` did not disable look-through/extend hold, so its error pod
  timed out to Idle and the outcome was caused by receive loss rather than the emit branch;
  review #819 Medium F1 corrected that isolation as described here.) No production/schema/asset change.
- B42 lead gate (post-review-fix candidate): format pass; Release 0w/0e; focused new test pass;
  full standard 517/513/0/4; SIM_INVARIANTS 519/515/0/4; config hash `0xf2e7be50c99d562e`
  unchanged; Pk digest `0xae489b757e6733c4` unchanged alloc/timing PASS 984.9 ms; benchmark
  n=130 radars on mean 1.059 ms, p50 0.994, p99 1.808, max 12.173, allocation 17,736 B; off
  mean 0.132 ms, p50 0.130, p99 0.178, allocation 4,640 B, gen0=0 (counters vary between runs;
  Pk zero-allocation gate authoritative).

## B41 EW-pod emission-input error propagation verification (test/docs only; verified review #815)

- `FrontEndEccmTests` EW pod limits test now applies `OwnShipSensorError((125,-30,8),(12,0,0),default)`
  to emission inputs `(2000,1000,5000)` / `(210,0,0)` via `OwnShipSensorError.Apply` and passes the
  corrected values to `EwJammerKernel.TryBuildEmission`, asserting the resulting `RfEmission`
  carries `(2125,970,5008)` and velocity `(222,0,0)`. This verifies the EW-emit error effect at the
  kernel input/output boundary (the world barrier-2 emit branch passes the error-corrected
  position/velocity produced by the same `Apply` call). It does not add a nonzero-error world
  emit-branch scenario in B41 itself (receive/latch outcome verified in B40; B42 above adds a
  nonzero-error world emit-branch outcome). No production/schema/asset change.
- B41 lead gate: format pass; Release 0w/0e; existing EW pod test passes; full standard
  516/512/0/4 (no new test); SIM_INVARIANTS 518/514/0/4; config hash unchanged; Pk digest
  `0xae489b757e6733c4` unchanged alloc/timing PASS 800.5 ms; benchmark run A on mean 1.054 ms
  (max 8.193, alloc 15,144 B), run B on mean 1.138 ms / p50 1.068 / p99 2.091 / max 8.319; off
  mean 0.132 ms / p50 0.126 / p99 0.197 / alloc 4,640 B, gen0=0.

## B40 RWR and EW-pod differential outcome verification (test/docs only; verified review #811)

- `MultiBodyRfCombatTests.OwnShipSensorErrorSuppressesRwrInterceptAndEwPodCaptureVersusNoErrorControl`:
  two identical deterministic worlds (`seed 101`, same shooter/target spawns, shooter radar TWS on).
  The error world installs a `1e9 m` own-ship position error on the target only (the target carries
  the RWR and EW pod); both worlds advance 60 ticks while draining causal events and reading the
  target EW jammer state each tick. The no-error control records `RwrDetected` (subject target,
  target shooter), EW pod `Capture`, and RGPO `WalkOff` with positive range offset, while the error
  world records none of the three and its EW pod finishes `Idle`. A 500 km error was tried first
  and was insufficient to suppress the sensitive RWR link, which is why the differential uses
  1e9 m; the assertion would fail if the own-ship error were neutralized (both worlds would match
  the control). This covers the RWR receive and EW receive/emitter-latch outcomes; no production,
  schema or asset change.
- B40 lead gate: format pass; Release 0w/0e; focused RWR/EW differential test pass; full standard
  516/512/0/4 (one new test); SIM_INVARIANTS 518/514/0/4; config hash `0xf2e7be50c99d562e`
  unchanged; Pk digest `0xae489b757e6733c4` unchanged alloc/timing PASS 847.8 ms; analyzer
  fixtures pass; benchmark n=130 radars on mean 1.054 ms, p50 0.997, p99 1.752, max 7.835,
  allocation 15,144 B; off mean 0.131, p50 0.125, p99 0.195, allocation 4,640 B, gen0=0.
