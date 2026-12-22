# DLZ Battery-Lifetime and Lethal-Kill Constraints Note

Status: **Closed (v1-complete)** for audit #29 / R3-C (realistic DLZ constraints) in Phase 3E, under the scoped closure decision in [PHASE_3E_B1_B77_EVALUATION.md](../Reports/PHASE_3E_B1_B77_EVALUATION.md). The retained v1 models are the physically grounded B43–B46 DLZ constraints and the B66–B67 evader terms: B43 (`5dcd11d` + fix `ac83e06`, review #835 approved, findings none) added battery-lifetime and lethal-kill gating; B44 adds optional datalink/track cue latency (`datalink_latency_s`, code `aaecb8b` + fixes `419c819`/`ea2fd51`; review #845 approved `ea2fd51`, findings none); B45 adds optional active-seeker acquisition range (`seeker_acquisition_range_m`, code `1dd3cf3` + docs `c00f174`; review #852 approved `c00f174`, findings none); B46 adds optional active-seeker lock-time dwell (`seeker_lock_time_s`, code `0254559` + docs `68e3e9b`; review #859 approved `68e3e9b`, findings none); B66 adds configurable evader reaction delay (`evasion_reaction_delay_s`, code/docs `76e432f`; review #939 approved `76e432f`, findings none); B67 adds optional manoeuvre-induced induced-drag bleed (`evasion_induced_drag_bleed_mps2_per_g2`, functional code/tests `2c9bb1c`, docs-only review-fix `99052ed`; review #946 approved `99052ed` over `2c9bb1c`, findings none). A subsequent forward cleanup removed all 41 synthetic error-injection knobs layered on during B47–B65 and B68–B77 from `SimCore/TerminalLethality.cs`, `SimCli/DlzBaker.cs`, their tests and active documentation. The retained scope remains deliberately partial as a physical model: it is closed as **v1-complete** because the accepted controls are implemented and verified and the remaining causal-flyout/navigation fidelity work is post-v1 scope recorded below, not because DLZ baking became a full missile simulation.

## Model

`DlzGridConfig` exposes its twelve core fields plus seven optional fields parsed from optional root YAML keys (legacy grids omit them and are byte/output identical):

- `max_battery_s` (default `+Infinity` = legacy `max_flight_s` horizon only): finite positive
  propulsion/battery lifetime measured from launch (`+Infinity` is accepted and equals the default unlimited battery).
  `TryHit` limits both the non-evading `TerminalLethality.RunShot(..., maxSteps, ...)` and the
  evading tick loop to `min(maxSteps, max(0, floor(max_battery_s / dt + 1e-9)))` steps; if this is
  zero (battery shorter than one timestep) the shot is an immediate miss with no flyout or
  detonation. A detonation after battery exhaustion is therefore impossible, narrowing or zeroing
  `R_min/R_ne/R_max` cells when the battery cannot cover the flyout. Invalid zero/negative/NaN
  values are rejected as `InvalidDataException`.

  The grid-root key above remains a DLZ-evaluation cap. A live ordnance asset can now carry its own optional section-31 `max_battery_s`; `RunShot`, the evading `TryHit` loop, and live `StepGuided` enforce that asset deadline too. When both are authored, the shot ends at whichever cutoff is reached first. The evaluator still treats the lifetime as a scalar step cutoff; it does not model battery energy, voltage, cooling or guidance-quality degradation.

- `require_lethal_kill` (default false = legacy detonation-only): when true, a DLZ cell counts a
  shot as a hit only when `outcome.Detonated` **and** `outcome.Kills` contains
  `SubsystemKills.AirframeDestroyed`. A proximity detonation that only damages subsystems or fails
  to reach the lethal fragment-energy threshold is no longer counted as a successful DLZ cell.
  Invalid non-boolean values are rejected as `InvalidDataException`.
- `TryHit` uses a shared `CountsAsHit(outcome)` predicate (`Detonated && (!RequireLethalKill ||
  AirframeDestroyed)`). In the evading-target `TerminalLethality.Evaluate` loop **any**
  `outcome.Detonated` terminates the shot immediately and returns `CountsAsHit(outcome)`; a
  non-lethal detonation is a miss and the weapon never continues past detonation. Legacy
  `require_lethal_kill: false` returns `outcome.Detonated` exactly as before; DLZ pack
  format/digest for legacy grids is unchanged.

- `datalink_latency_s` (default 0 = legacy perfect real-time truth cue): finite nonnegative
  seconds of track cue latency. The flyout still uses the true target for lethality/EVA, but the
  guidance track injected into the weapon is stale by up to the latency. In `RunShot` each tick's
  track position/velocity is back-propagated from target truth by `lag = min(latency,
  weapon flight time)` using the known target acceleration (`pos - v*lag + 0.5*a*lag^2`,
  `v - a*lag`); before flight time reaches the latency the track is held at the initial target
  state. In the evading DLZ loop, if the latency covers the whole elapsed flight
  (`latency >= flightTime`) the cue is held at the launch-time evader position/velocity with zero
  cue acceleration (matching `RunShot`'s launch-state hold); once `flightTime > latency`, the
  cue uses the turning target's instantaneous velocity/acceleration over the finite lag. That
  finite-lag evading approximation is constant-acceleration over the lag (O(turn-rate·a·lag³)
  error for long turning arcs) and is disclosed below. `RunShot` gains optional trailing
  `double trackLatencyS = 0.0` (validated finite nonnegative), so existing callers are unchanged.
  Invalid negative/non-finite latency fails `InvalidDataException` at grid parse. This models cue
  age/latency, not seeker lock, datalink noise/loss/accuracy or INS error.

- `seeker_acquisition_range_m` (default `+Infinity` = legacy always-current track): finite
  positive range or `+Infinity` at which the active seeker supplies the current target track. In `RunShot` and the evading
  DLZ loop, when finite and actual target range `<= seeker_acquisition_range_m`, the track uses the
  true current target position/velocity/acceleration (seeker lock). Outside the basket the
  datalink/INS cue applies: `RunShot` uses the `datalink_latency_s` stale-track rule (perfect
  current truth at zero latency, launch-state hold when latency covers elapsed flight), and the
  evading loop calls `ComputeEvaderCue`. Thus `seeker_acquisition_range_m` only changes behaviour
  when paired with a nonzero/large datalink cue latency (or an evader cue that is not current
  truth); with zero latency both inside and outside the basket use true current track and the
  envelope equals legacy exactly. Invalid zero/negative/NaN values fail `InvalidDataException`; `+Infinity` is accepted and equals the default.
  The range gate uses actual range from the weapon position at the start of the tick; it models
  geometric acquisition only (no lock time, acquisition probability, seeker field-of-view/angle
  error, track quality, or datalink noise/loss/accuracy).

- `seeker_lock_time_s` (default `0` = lock immediately on entering the active-seeker basket): finite
  nonnegative continuous dwell required inside the finite `seeker_acquisition_range_m` basket
  before the seeker supplies the current true target track. `TerminalLethality.AdvanceSeekerLock`
  implements the shared timer: outside the basket or with an infinite acquisition range the dwell
  resets to zero and the seeker is not active; inside with zero lock time the seeker is active
  immediately; otherwise the dwell accumulates `dt` and the seeker becomes active once accumulated
  dwell reaches the lock time (tolerance `1e-12`). While not yet locked, guidance uses the
  datalink/INS cue (RunShot latency stale/launch-state-hold rule; evading `ComputeEvaderCue`).
  `RunShot` gains trailing optional `double seekerLockTimeS = 0.0` (validates finite nonnegative;
  existing callers unchanged). Grid key `seeker_lock_time_s` finite >= 0; negative/non-finite fails
  `InvalidDataException`. With zero datalink latency, datalink and seeker tracks are both current
  truth, so adding range/lock settings leaves the envelope identical to legacy; with latency 100 s
  + range 1500 m, adding lock time 0.5 s changes the head-on bracket versus immediate lock. This
  models deterministic lock dwell only (no acquisition probability, track quality/angle error or
  re-acquisition behavior during a lock dwell).

- `evasion_reaction_delay_s` (default `0` = legacy immediate turn): optional finite nonnegative
  reaction delay in seconds for the evading target used by the `R_ne` flyout in `TryHit`. The
  evader starts at its nominal aspect velocity and, once reacting, turns toward cold (`+X`,
  heading `0 rad`) by clamping the wrapped shortest signed heading error to `+/- (evasion_accel_g
  * 9.80665 / speed) * dt` per tick, where `speed` is the current evader speed (equal to
  `targetSpeed` throughout when the induced-drag bleed below is zero, so the legacy turn law is
  then unchanged for zero delay and the evader remains constant-speed). With positive delay,
  during the first `evasion_reaction_delay_s` seconds of flyout elapsed time the evader keeps
  its heading, velocity and speed constant (zero turn and zero target acceleration), continuing
  straight along its nominal aspect. The first tick whose start-of-tick elapsed time reaches the delay (within
  `1e-12 s` tolerance) resumes the legacy turn. `DlzBaker.ComputeEvaderHeadingDelta(headingRad,
  maxTurnRateRadPerS, dtS, elapsedS, reactionDelayS)` returns `0` while
  `elapsedS + 1e-12 < reactionDelayS` and otherwise the wrapped clamped heading delta toward
  cold; the evading loop calls it with `elapsedS = step * dt` and `turnRateMax = maxTurnAccel /
  speed` (zero when current speed is `<= 1 m/s`). This changes only evading-target
  kinematics used for `R_ne` (and the true target geometry for cues/lethality/EVA in the evading
  loop); non-evading `RunShot`, guidance laws and all other DLZ fields are unchanged. Root key
  `evasion_reaction_delay_s` finite `>= 0`; negative/non-finite fails `InvalidDataException`.
  This key models a deterministic pre-turn reaction delay only (no random/variable reaction-time
  distribution, diving or 3D evasion, or turn-rate/accel limits beyond the lateral turn law);
  the optional manoeuvre-induced drag speed loss is a separate key
  (`evasion_induced_drag_bleed_mps2_per_g2`) described next.

- `evasion_induced_drag_bleed_mps2_per_g2` (default `0` = legacy constant-speed evader; finite
  `>= 0`): optional effective excess induced-drag deceleration coefficient for the `R_ne` evader,
  in metres per second squared per squared lateral g. On each evading flyout tick the evader's
  current speed is `speed` (initialized to the nominal `targetSpeed`), and the achieved heading
  change `deltaH` is obtained from `ComputeEvaderHeadingDelta` with the current-speed turn-rate
  limit `turnRateMax = speed > 1 ? evasion_accel_g * 9.80665 / speed : 0` (so the commanded
  lateral acceleration remains capped at `evasion_accel_g * g0`, `g0 = 9.80665 m/s^2`). The
  achieved lateral acceleration magnitude is `a_lat = speed * |deltaH| / dt`; for a level turn
  the lateral load-factor magnitude is `a_lat / g0`, and the excess induced drag relative to
  straight-and-level flight scales with the square of that lateral load factor. The coefficient
  `k = evasion_induced_drag_bleed_mps2_per_g2` is the effective deceleration at one lateral g:
  `a_bleed = k * (a_lat / g0)^2`, integrated explicitly over the tick as
  `speed_next = max(0, speed - a_bleed * dt)`. `DlzBaker.ComputeEvaderNextSpeedMps(speedMps,
  headingDeltaRad, dtS, inducedDragBleedMps2PerG2)` implements the tick step: it returns
  `speedMps` unchanged when the coefficient is `<= 0`, `headingDeltaRad == 0`, `speedMps <= 0`
  or `dtS <= 0`, otherwise it subtracts `a_bleed * dtS` and floors the result at `0`. In the
  evading `TryHit` loop `vel = speed * (cos heading, sin heading)`, the midpoint propagation is
  `tEnd = tStart + 0.5 * (vel + nextVel) * dt` with `nextVel = speed_next * (cos nextHeading,
  sin nextHeading)`, the cue acceleration is `(nextVel - vel) / dt`, and both `headingRad` and
  `speed` advance to `nextHeading` and `speed_next`. With the default coefficient `0` the speed
  never changes, so every arithmetic path and RNG-independent flyout result is bit-identical
  to the legacy constant-speed evader. With a positive coefficient there is no bleed while
  `deltaH == 0` (reaction delay, straight/cold flight, completed turn or the speed `<= 1 m/s`
  guard); at sustained full lateral command `a_lat = evasion_accel_g * g0` the deceleration is
  `k * evasion_accel_g^2`. As speed falls, `turnRateMax` rises to keep the lateral acceleration
  capped at the authored `evasion_accel_g`; the heading clamp and `1e-12 s` reaction-delay
  tolerance are unchanged. The helper clamps at zero when a bleed decrement reaches or crosses
  zero. Otherwise, because `turnRateMax` is zero at `speed <= 1 m/s`, a bleed step from above
  `1 m/s` that lands in `(0, 1]` leaves a residual speed: on the next tick `deltaH == 0`, so
  turning and further bleed stop and the evader coasts straight at that residual speed (it need
  not reach zero). At exact zero it remains zero. No stall, altitude loss, dive or energy
  recovery is modeled.
  Non-evading `RunShot`, `RMax`/`RMin`, the guidance/lethality/EVA models, RNG draw order and
  counts, pack layout and all other DLZ fields are unchanged (the evader's changed kinematics
  still feed the existing cue/guidance/lethality inputs as usual). Root key
  `evasion_induced_drag_bleed_mps2_per_g2` finite
  `>= 0`; negative/non-finite fails `InvalidDataException`. This models a deterministic
  manoeuvre-induced drag slowdown of the 2D level evader only: no drag polar, thrust/throttle,
  density/Mach dependence, speed-dependent minimum/stall, diving or 3D evasion, or energy
  recovery is modeled.

## Verification

- `DlzTests.DlzOptionalBatteryAndLethalKillConstraintsNarrowEngagementEnvelope`: legacy grid has
  `MaxBatteryS = +Infinity`, `RequireLethalKill = false`, head-on M1.2/5000 m `RMaxM > 2000 m`;
  `max_battery_s: 0.15` makes every cell `RMaxM == 0`; `datalink_latency_s: 0.8` changes the
  head-on DLZ bracket versus zero-latency legacy while zero latency is identical; `datalink_latency_s: 100.0` holds the launch-time cue and retains positive head-on `RMax` and evading `RNe` (exercising the launch-state hold branch); invalid `datalink_latency_s: -0.1` is rejected; a sub-timestep `max_battery_s: 0.001`
  also yields all-zero cells; an intermediate `max_battery_s: 1.2` keeps a positive head-on
  `RMaxM` strictly below the legacy envelope and exercises the evading branch; a huge finite battery `1.0e300`
  (step quotient overflowing `int`) keeps the legacy head-on `RMaxM > 2000 m` because the step
  limit falls back to `maxSteps` when non-finite or >= `maxSteps`; a non-lethal warhead
  (`lethal_energy_threshold_j: 1e15`) still yields `RMaxM > 2000 m` under legacy detonation-only
  DLZ, but adding `require_lethal_kill: true` suppresses every cell to `RMaxM == 0`; a normal lethal
  warhead with `require_lethal_kill: true` preserves head-on `RMaxM > 2000 m` and a positive
  evading `RNeM`; invalid
  `max_battery_s: 0.0`, `-1.0` and `require_lethal_kill: maybe` throw `InvalidDataException`.
- Lead gate on B43 candidate: format pass; Release 0w/0e; DlzTests 7/7 incl new test; full standard
  518/514/0/4; SIM_INVARIANTS 520/516/0/4; config hash `0xf2e7be50c99d562e` unchanged; Pk digest
  `0xae489b757e6733c4` unchanged alloc/timing PASS 821.0 ms; analyzer fixtures unchanged; benchmark
  n=130 on mean 1.084 ms, p50 1.019, p99 1.806, max 8.071, alloc 15,888 B; off mean 0.132, p50
  0.126, p99 0.211, alloc 4,640 B, gen0=0.

- B44 compute-evader-cue verification: `DlzBaker.ComputeEvaderCue` is an internal helper used by
  the evading DLZ loop; the test calls it directly with a turning target (`pos=(100,20,5000)`,
  `vel=(30,40,0)`, `accel=(0,-50,0)`, launch `pos=(500,0,5000)`, `vel=(-250,0,0)`):
  latency `100 s` with flight time `1 s` returns exactly the launch-time position/velocity and
  zero cue acceleration (hold semantics, not turning-target extrapolation); finite latency `0.4 s`
  at flight time `2 s` returns back-propagated `pos=(88,0,5000)`, `vel=(30,60,0)` with current
  acceleration; zero latency returns the exact current target state/acceleration. The baked
  `datalink_latency_s: 100.0` grid retains positive head-on `RMax` and evading `RNe` (exercising
  the hold branch through the full flyout); `datalink_latency_s: 0.8` changes the DLZ bracket
  versus zero latency; invalid negative latency is rejected. Lead gate: format pass; Release
  0w/0e; focused test pass; full standard 518/514/0/4; SIM_INVARIANTS 520/516/0/4; config hash
  `0xf2e7be50c99d562e` unchanged; Pk digest `0xae489b757e6733c4` unchanged alloc/timing PASS
  966.8 ms; benchmark on mean 1.112 ms, p50 1.030, p99 1.797, max 8.013, alloc 15,144 B; off
  0.133/0.127/0.198, alloc 4,640 B, gen0=0.

- B45 seeker acquisition range verification: legacy `SeekerAcquisitionRangeM = +Infinity`;
  `seeker_acquisition_range_m: 1500.0` with zero latency bakes head-on `RMaxM` and `RNeM` exactly
  equal to legacy (truth track inside and outside); pairing `datalink_latency_s: 100.0` with
  `seeker_acquisition_range_m: 1500.0` changes the head-on bracket versus latency-100 launch-state
  hold without a seeker gate (inside 1500 m the seeker supplies current truth); invalid `0.0` and
  `-500.0` are rejected as `InvalidDataException`. Lead gate: format pass; Release 0w/0e; focused
  test pass; full standard 518/514/0/4; SIM_INVARIANTS 520/516/0/4; config hash
  `0xf2e7be50c99d562e` unchanged; Pk digest `0xae489b757e6733c4` unchanged alloc/timing PASS
  903.2 ms; benchmark on mean 1.106 ms, p50 1.028, p99 1.865, max 12.208, alloc 17,736 B; off
  0.131/0.127/0.207, alloc 4,640 B, gen0=0.

- B46 seeker lock-time dwell verification: legacy `SeekerLockTimeS == 0`; direct
  `TerminalLethality.AdvanceSeekerLock` assertions: outside 1500 m basket resets dwell to 0 and
  returns false; inside advances 0.2→0.4 s returning false; at 0.6 s returns true and remains true
  while inside; leaving (1501 m) resets to 0 and returns false; zero lock time inside returns true
  immediately; infinite acquisition range is never inside. Baked `datalink_latency_s: 100.0` +
  `seeker_acquisition_range_m: 1500.0` + `seeker_lock_time_s: 0.5` changes the head-on bracket
  versus the same grid with immediate lock; the same range/lock with zero latency reproduces
  legacy `RMaxM`/`RNeM` exactly; invalid `seeker_lock_time_s: -0.1` is rejected. Lead gate: format
  pass; Release 0w/0e; focused test pass; full standard 518/514/0/4; SIM_INVARIANTS 520/516/0/4;
  config hash `0xf2e7be50c99d562e` unchanged; Pk digest `0xae489b757e6733c4` unchanged
  alloc/timing PASS 831.0 ms; benchmark on mean 1.113 ms, p50 1.044, p99 1.865, max 8.374, alloc
  15,144 B; off 0.133/0.127/0.198, alloc 4,640 B, gen0=0.

- B66 evader reaction-delay verification: legacy `EvasionReactionDelayS == 0`; direct
  `DlzBaker.ComputeEvaderHeadingDelta` with turn rate `2 rad/s` and `dt = 0.1 s` returns `0` at
  elapsed `0`/`0.499 s` for a `0.5 s` delay, `-0.2 rad` at elapsed `0.5 s` and for immediate
  turn (`delay 0`) at elapsed `1.0 s`, returns the small unclamped wrapped errors `-0.05`/`+0.05`
  for headings `+0.05`/`-0.05` (and `+0.05` for `-0.05 + 2*pi`), and clamps heading `1.0 rad`
  to the maximum per-tick turn; baked `evasion_reaction_delay_s: 0.0` reproduces legacy head-on
  `RMaxM`/`RNeM` exactly; baked `evasion_reaction_delay_s: 0.5` produces byte-identical packs
  on two bakes, leaves head-on `RMaxM` equal to legacy and strictly increases `RNeM` versus
  legacy (still `<= RMaxM`); baked `evasion_reaction_delay_s: 1000.0` (no turn within the
  flyout) yields `RNeM` at least the `0.5 s` value and `<= RMaxM`; invalid `-0.5`/`Infinity`
  are rejected as `InvalidDataException`. Lead gate: format pass; Release 0w/0e; focused test
  pass (1/1, 47.952 s); full standard 518/514/0/4; SIM_INVARIANTS 520/516/0/4; config hash
  `0xf2e7be50c99d562e` unchanged; Pk digest `0xae489b757e6733c4` unchanged alloc/timing PASS
  915.0 ms; benchmark on mean 1.116 ms, p50 1.034, p99 1.866, max 8.214, alloc 15,144 B; off
  0.135/0.127/0.201, max 0.569, alloc 4,640 B, gen0=0. Review #939 APPROVED, findings none
  (report `72eb30e`, outcome940/res941); reviewer independently reproduced Release build 0w/0e,
  focused test 1/1 (~47 s) and DlzTests 7/7 (~54 s), inspected helper boundary/tolerance/wrap/
  clamp, zero-delay legacy equality, 0.5 s deterministic RNe increase/RMax unchanged and
  docs/log; non-blocking note: the 1000 s bake asserts RNe(1000) >= RNe(0.5) and <= RMax without
  directly asserting the target never turns, covered by helper branch tests and code inspection;
  B66 closed as verified partial slice for #29.

- B67 compute-next-speed verification: direct helper assertions in
  `DlzOptionalBatteryAndLethalKillConstraintsNarrowEngagementEnvelope` cover
  `ComputeEvaderNextSpeedMps(200.0, -0.01, 0.02, 0.25)` giving
  `200 - 0.25*(100/9.80665)^2*0.02` (and the same for `+0.01`), doubled heading change
  quadrupling deceleration, and no-op behavior for zero coefficient, zero heading change,
  nonpositive speed and zero timestep, plus high-coefficient flooring at zero. Parsed zero
  coefficient reproduces legacy pack bytes and head-on `RMaxM`/`RNeM` exactly; parsed `0.5`
  produces byte-identical packs on two bakes, leaves head-on `RMaxM` equal to legacy and gives
  strictly smaller positive head-on `RNeM` within `[0, RMaxM]`; combined
  `evasion_reaction_delay_s: 1000.0` plus bleed `0.5` reproduces the no-turn baseline
  `RMaxM`/`RNeM` exactly; invalid `-0.01`/`NaN`/`Infinity` throw `InvalidDataException`.
  Lead gate on B67: format pass; Release build 0 warn / 0 err; focused test pass
  (1/1, 51.859 s); full standard 518/514/0/4; invariants 520/516/0/4; config hash
  `0xf2e7be50c99d562e` unchanged (`airframes=3`); Pk digest `0xae489b757e6733c4` unchanged,
  alloc/timing PASS 811.2 ms; analyzer fixtures pass; benchmark n=130 on mean 1.187 ms,
  p50 1.121, p99 2.246, max 8.347, alloc 15,144 B; off mean 0.134, p50 0.128, p99 0.196,
  max 0.489, alloc 4,640 B, gen0=0. First-pass review #943 on `2c9bb1c` requested changes only for
  `B67-F1` (Low, required, docs-only: corrupted live checklist `Next action` item 2) and noted
  `B67-F2` (Low, non-blocking docs-only: speed-floor wording versus the `<= 1 m/s` residual
  speed freeze); both docs-only corrections were committed in `99052ed`. Recheck #946 on
  `99052ed` (over report-only `dbbaeb5` over functional candidate `2c9bb1c`) APPROVED, findings
  none, `B67-F1` and `B67-F2` both resolved (outcome947/res948; report `182d8b8` ->
  `Docs/Handoffs/review-946-b67-recheck-99052ed.md`). The reviewer independently reproduced
  Release build 0w/0e (including clean rebuild), focused test 1/1 (~55 s), `DlzTests` 7/7
  (~62 s, re-run 7/7 ~66 s after clean rebuild), format exit 0, and config verification exit 0
  (`airframes=3`, hash `0xf2e7be50c99d562e`); it confirmed code/tests/configs/schema are
  byte-identical between `2c9bb1c` and `99052ed` (only report plus four docs changed) and did
  not rerun builds/tests for the docs-only recheck. Full standard/invariants/Pk/analyzers/
  benchmark rely on the disclosed lead gate. B67 closed as a verified partial slice for #29.

## v1 scope boundaries (not modeled)

- The flyout still uses the true target/EVA for lethality/EVA. `datalink_latency_s` models cue age only; `seeker_acquisition_range_m` models a geometric acquisition-range gate and `seeker_lock_time_s` a deterministic continuous in-basket dwell. There is no acquisition probability, track-quality state, direction-dependent seeker angle or measurement-bias model, or realistic track loss/dropout/reacquisition process. The finite-lag evading cue back-extrapolation is approximate for long turning arcs.
- There is no propagated INS/navigation-suite error state, sensor latency or navigation-handoff cue model in DLZ baking, and no battery-dependent guidance quality. Battery lifetime is a single scalar propulsion cutoff, not energy management or thrust tail-off.
- `require_lethal_kill` uses the existing fragment-energy/`AirframeDestroyed` outcome; per-target vulnerability profiles and blast overpressure remain under `#7`/`#39`.
- The B66–B67 evader has a deterministic pre-turn reaction delay and deterministic excess-drag speed bleed during a 2D level turn only. It has no reaction-time distribution, drag polar, Mach/thrust/density dependence, stall, altitude loss, diving/3D evasion, energy recovery or extra turn-rate limits.
- The 41 error-injection controls from B47–B65 and B68–B77 are intentionally absent from v1. `DlzGridConfig` has 19 properties total (12 core + 7 optional: `max_battery_s`, `require_lethal_kill`, `datalink_latency_s`, `seeker_acquisition_range_m`, `seeker_lock_time_s`, `evasion_reaction_delay_s`, `evasion_induced_drag_bleed_mps2_per_g2`); removed YAML keys are rejected as unknown by strict parsing. `TerminalLethality.RunShot` has only its original arguments plus `failureReplayStream` and the three optional kept constraints `trackLatencyS`, `seekerAcquisitionRangeM` and `seekerLockTimeS`.

## Forward cleanup verification (v1 closure)

- `dotnet format --verify-no-changes --no-restore`: exit 0.
- `dotnet build -c Release -m:1 -nodeReuse:false`: Build succeeded, 0 Warning(s), 0 Error(s).
- `dotnet test -c Release --no-build` and `dotnet test -c Release -p:SimInvariants=true -m:1 -nodeReuse:false`: both VSTest invocations aborted before running tests with `Win32Exception (5): Access is denied` from the DSH child-process sandbox's VSTest host. The same compiled `SimTests.dll` was run with the repository's in-process `Skydwell.XunitRunner.dll`: Release `RESULT total=519 passed=515 failed=0 skipped=4` (xunit 27.320 s, wall 27.390 s); invariants `RESULT total=521 passed=517 failed=0 skipped=4` (xunit 27.516 s, wall 27.582 s). The four skips in each run are the pre-existing local-CSV `SharedTableTests` requiring `SKYDWELL_REFERENCE_ROOT`. Focused `DlzTests`: `RESULT total=8 passed=8 failed=0 skipped=0`. The single added test asserts that each of the 41 removed YAML keys is rejected as an unknown root key with a valid-shaped value, so rejection is not caused by value validation.
- Allocation gates in the cleaned Release suite passed, including `DlzMultilinearInterpolationClampingAndZeroAllocation` (0 B and no Gen-0 collections over 1000 warmed `Evaluate` calls) and `PkSuiteMeasuresZeroAllocatedBytesPerSubstepWithLiveAllocatingControl` (1/1 PASS). The explicit `dotnet run --project SimCli -c Release --no-build -- monte-carlo-pk` gate passed: radar-dwell 0 B / 76000 substeps, EWR-EW 0 B / 16000 substeps, chaff 0 B / 12000 substeps, whole measured pass 0 B, allocating control 360448 B / 4096 substeps; timing 872.2 ms against 30000.0 ms budget; 19 scenarios, 3800 trials, outcome digest unchanged `0xae489b757e6733c4`.
- `dotnet run --project SimCli -c Release --no-build -- verify-configs configs/`: exit 0, `atmospheres=1 terrains=1 config-set-hash=0xf2e7be50c99d562e airframes=3`. Per `configs/reference/README.md`, this root invocation is the supported verification of the reference assets because their pack keys and sensor-mount paths are relative to `configs/`; invoking `verify-configs configs/reference/` directly fails resolving those root-relative mounts and is not a valid standalone pack root. No file under `configs/` changed.

- Independent Moldarium review #1000 (tool-enabled Pi `openrouter/deepseek/deepseek-v4.1-flash-1214`, high; run `9b1b4202a4b34b64b80654e57458d2d0`, outcome #1001 on `1b1fafb17ebe1f3ec544586add447d68d15ab725`) found no functional cleanup defects and independently reproduced format, Release/invariant builds and suites, kept DLZ tests, config verification and Pk/allocation gates. It requested two Low active-doc consistency fixes because `#8` and `#14` still said `Partial` in `Docs/CONTRACTS.md` and retained design notes. The fix updates `Docs/CONTRACTS.md`, `Docs/SENSOR_SCHEMA.md`, `Docs/design/R3X_ARH_ACQUISITION_BASKET.md` and `Docs/design/R3DE_PER_RADAR_STAGE_CONFIG.md` to the scoped `Closed (v1-complete)` wording with deferred refinements explicit; the original reviewer report is committed alongside the fix and independent re-review is pending. No code, tests, configs or behavior changed after the reviewed commit.
- Re-review #1002 (run `6bd8d5585ce041bf89066da7bcb7db94`, outcome #1003 on `c855673e7084826f6755048c522e1e185ce4b029`) confirmed the contracts/schema/header closure wording fixed and found no code issue, but identified two residual Low active-doc labels in the same retained notes: `Still open (#8 Partial)` at `R3X_ARH_ACQUISITION_BASKET.md:65` and `Still open (#14 Partial)` at `R3DE_PER_RADAR_STAGE_CONFIG.md:60`. The deferred-work bullets are now labelled `Deferred post-v1 refinements (not implemented by this v1 closure)` and `Deferred later calibration (not implemented by this v1 closure)`. No code, tests, configs or behavior changed. Final independent re-review pending.
- Final independent re-review #1004 (tool-enabled Pi `openrouter/deepseek/deepseek-v4.1-flash-1214`, high; run `e34a61fbfb384513ac2b03c3bd3ebfcc`, outcome #1005 automatically recorded on `1f5f9e2030a130b7d9a6c6e3c98349ae8ca60f60`) approved with findings none (approved ticket resolution event #1006). Reviewer verified both residual deferred-work bullets are fixed and do not claim deferred work implemented, confirmed the `Closed (v1-complete)` headers/contracts/schema, and found no active-doc stale `Partial`/`Still open` status for `#8/#14/#29/#32`; remaining matches are genuine other partials, historical per-batch notes or immutable review history. No code, tests, configs or behavior changed after reviewed `1b1fafb`.
