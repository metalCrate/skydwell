# DLZ Battery-Lifetime and Lethal-Kill Constraints Note

Status: **verified partial slice** of audit #29 / R3-C (realistic DLZ constraints) in Phase 3E.
B43 (`5dcd11d` + fix `ac83e06`, review #835 approved, findings none) added the optional
battery-lifetime and lethal-kill constraints. B44 adds the optional datalink/track cue latency
(`datalink_latency_s`, code `aaecb8b` + fixes `419c819`/`ea2fd51`; review #845 approved
`ea2fd51`, findings none). B45 adds the optional active-seeker acquisition range
(`seeker_acquisition_range_m`, code `1dd3cf3` + docs `c00f174`; review #852 approved
`c00f174`, findings none). B46 adds the optional active-seeker lock-time dwell
(`seeker_lock_time_s`, code `0254559` + docs `68e3e9b`; review #859 approved `68e3e9b`,
findings none). B47 adds optional datalink track position noise (`datalink_track_noise_m`,
code `6f76eb4` + docs `5d1f857`; review #866 approved `5d1f857`, findings none). B48 adds
optional active-seeker track position noise (`seeker_track_noise_m`, code `a9066cc` + docs
`a0f6692`; review #873 approved `a0f6692`, findings none). B49 adds optional constant world-frame
datalink cue position bias (`datalink_track_bias_m`, code/docs `bf5fa32`; review #877 approved
`bf5fa32`, findings none). B50 adds optional linear world-frame datalink bias drift
(`datalink_track_bias_rate_mps`, code/docs `451ef9b`; review #881 approved `451ef9b`, findings
none). B51 adds optional constant world-frame active-seeker track position bias
(`seeker_track_bias_m`, code/docs `8bbfbde`; review #885 approved `8bbfbde`, findings none).
B52 adds optional constant world-frame datalink cue velocity bias
(`datalink_track_velocity_bias_mps`, code/docs `52e5d36`; review #889 approved `52e5d36`, findings
none). B53 adds optional constant world-frame active-seeker track velocity bias
(`seeker_track_velocity_bias_mps`, code/docs `7997f4a`; review #893 approved `7997f4a`, findings none).
B54 adds optional white per-tick datalink cue velocity noise (`datalink_track_velocity_noise_mps`,
code/docs `3192e1f`; review #897 approved `3192e1f`, findings none).
B55 adds optional white per-tick active-seeker track velocity noise
(`seeker_track_velocity_noise_mps`, code/docs `b98daf2`; review #901 approved `b98daf2`, findings none).
B56 adds optional constant datalink cue velocity scale-factor error
(`datalink_track_velocity_scale_error`, code/docs `8780bc5`; review #905 approved `8780bc5`, findings none).
B57 adds optional constant active-seeker track velocity scale-factor error
(`seeker_track_velocity_scale_error`, code/docs `31ef7ce`; review #908 approved `31ef7ce`, findings none).
B58 adds optional linear time-varying growth of the datalink cue velocity scale error
(`datalink_track_velocity_scale_error_rate_per_s`, code/docs `165768c`; review #911 approved `165768c`, findings none).
B59 adds optional linear time-varying growth of the active-seeker track velocity scale error
(`seeker_track_velocity_scale_error_rate_per_s`, code/docs `1b71bc0`; review #914 approved `1b71bc0`, findings none).
B60 adds optional quadratic-in-time growth of the datalink cue velocity scale error
(`datalink_track_velocity_scale_error_quadratic_per_s2`, code/docs `51122dc`; review #917 approved `51122dc`, findings none).
B61 adds optional quadratic-in-time growth of the active-seeker track velocity scale error
(`seeker_track_velocity_scale_error_quadratic_per_s2`, code/docs `ef7aad8`; review #920 approved `ef7aad8`, findings none).
B62 adds optional perfectly correlated (constant per shot/flyout) random datalink cue position
bias (`datalink_track_correlated_bias_sigma_m`, code/docs `47d905e`; review #923 approved `47d905e`, findings none).
B63 adds optional colored (variance-stationary first-order autoregressive) datalink cue position
noise (`datalink_track_colored_noise_sigma_m` and `datalink_track_colored_noise_tau_s`,
code/docs `dad3a28`; review #926 approved `dad3a28`, findings none).
B64 adds optional colored (variance-stationary first-order autoregressive) active-seeker track
position noise (`seeker_track_colored_noise_sigma_m` and `seeker_track_colored_noise_tau_s`,
code/docs `241a6c8`; review #929 approved `241a6c8`, findings none).
B65 adds optional perfectly correlated (constant per shot/flyout) random active-seeker track
position bias (`seeker_track_correlated_bias_sigma_m`, code/docs `db8c7b7`; review #936 approved
`db8c7b7`, findings none).
B66 adds an optional configurable evading-target reaction delay before the cold turn in `R_ne`
flyouts (`evasion_reaction_delay_s`, code/docs `76e432f`; review #939 approved `76e432f`,
findings none).
B67 adds an optional manoeuvre-induced drag speed bleed for the `R_ne` evading target
(`evasion_induced_drag_bleed_mps2_per_g2`, functional code/tests `2c9bb1c`, docs-only review-fix
`99052ed`; review #946 approved `99052ed` over functional candidate `2c9bb1c`, findings none;
first-pass #943 requested docs-only changes B67-F1/B67-F2, both resolved `99052ed`).
B68 adds optional perfectly correlated (constant per shot/flyout) random datalink cue velocity
bias (`datalink_track_velocity_correlated_bias_sigma_mps`, code/tests/docs `7de5647`; review #957
approved `7de5647`, findings none; reviewer report `13ae41e`, outcome958/res959).
B69 adds optional perfectly correlated (constant per shot/flyout) random active-seeker track
velocity bias (`seeker_track_velocity_correlated_bias_sigma_mps`, code/tests/docs `5f0354c`;
review #960 approved `5f0354c`, findings none; reviewer report `93508ac`, outcome961/res962).
B70 adds optional variance-stationary first-order autoregressive colored datalink/INS cue
velocity noise (`datalink_track_velocity_colored_noise_sigma_mps` and
`datalink_track_velocity_colored_noise_tau_s`, code/tests/docs `c206d0e`; review #963 approved
`c206d0e`, findings none; reviewer report `1d2d6a9`, outcome964/res965).
B71 adds optional variance-stationary first-order autoregressive colored active-seeker track
velocity noise (`seeker_track_velocity_colored_noise_sigma_mps` and
`seeker_track_velocity_colored_noise_tau_s`, functional code/tests/docs `8f9f1d9`, docs-only
review-fix `a1e8f11`; review #969 approved `a1e8f11` over functional candidate `8f9f1d9`,
findings none; first-pass #966 requested docs-only changes B71-F1/B71-F2, both resolved
`a1e8f11`; reviewer reports `761526d`/`6d9aa25`, outcome967/review-resolved968 and
outcome970/res971).
B72 adds optional cubic-in-time growing datalink/active-seeker velocity scale-error coefficients
(`datalink_track_velocity_scale_error_cubic_per_s3`, `seeker_track_velocity_scale_error_cubic_per_s3`,
functional code/tests/docs `d44fbe3`, docs-only review-fix `223ce50`; review #975 approved
`223ce50` over functional candidate `d44fbe3`, findings none; first-pass #972 requested
docs-only changes B72-F1/F2/F3, all resolved `223ce50`; reviewer reports `53b937a`/`aafb284`,
outcome973/resolved974 and outcome976/res977).
B73 adds optional quartic-in-time growing datalink/active-seeker velocity scale-error coefficients
(`datalink_track_velocity_scale_error_quartic_per_s4`, `seeker_track_velocity_scale_error_quartic_per_s4`,
functional code/tests/docs `41ca7e0`, docs-only review-fix `2fadf36`; review #981 approved
`2fadf36` over functional candidate `41ca7e0`, findings none; first-pass #978 requested the
docs-only B73-F1 correction, resolved `2fadf36`; reviewer reports `2fadf36`/closure commit,
outcome979/resolved980 and outcome982/res983).
B74 adds optional exponential decay rates for the deterministic additive datalink/active-seeker
track velocity biases (`datalink_track_velocity_bias_decay_per_s`,
`seeker_track_velocity_bias_decay_per_s`, functional code/tests/docs `96252ab`; independent
review #984 approved `96252ab` on first pass, findings none; report included closure commit,
outcome985/resolved986).
B75 adds optional sinusoidal angular frequencies for those deterministic additive
datalink/active-seeker velocity biases (`datalink_track_velocity_bias_oscillation_rad_per_s`,
`seeker_track_velocity_bias_oscillation_rad_per_s`, functional code/tests/docs `89793dd`;
independent review #987 approved `89793dd` on first pass, findings none; report included
closure commit, outcome988/resolved989).
B76 adds optional phase offsets to that scalar deterministic additive-bias cosine modulation
(`datalink_track_velocity_bias_oscillation_phase_rad`,
`seeker_track_velocity_bias_oscillation_phase_rad`, functional code/tests/docs `a62e523`;
independent review #990 approved `a62e523` on first pass, findings none; report included
closure commit, outcome991/resolved992).
B77 adds optional bounded deterministic oscillatory multiplicative velocity scale error for both
tracks (`datalink_track_velocity_scale_error_oscillation_amplitude`/`_rad_per_s`,
`seeker_track_velocity_scale_error_oscillation_amplitude`/`_rad_per_s`, code/tests/docs this
commit; independent review #993 on `541fc0d` requested two Low fixes, both fixed in `7a49e55`,
and independent re-review #996 approved `7a49e55` with findings none; reports included fix/
closure commits, outcome994/resolved995 and outcome997/resolved998).
Audit #29 remains **Partial**: DLZ
baking's seeker lock time is a deterministic continuous in-basket dwell gate only (no acquisition
probability/track-quality/angle-error model); white per-tick datalink position noise is modeled
through `datalink_track_noise_m` and white per-tick active-seeker position noise is modeled
through `seeker_track_noise_m` (verified review #873); B49 adds a constant world-frame datalink
cue position bias through `datalink_track_bias_m` (verified review #877), and B50 adds a linear
bias drift rate through `datalink_track_bias_rate_mps` (verified review #881), and B51 adds a
constant active-seeker track position bias through `seeker_track_bias_m` (verified review
#885), and B52 adds a constant world-frame datalink cue velocity bias through
`datalink_track_velocity_bias_mps` (verified review #889), and B53 adds a constant world-frame
active-seeker track velocity bias through `seeker_track_velocity_bias_mps` (verified review #893)
and B54 adds white per-tick datalink cue velocity noise through `datalink_track_velocity_noise_mps`
(verified review #897), and B55 adds white per-tick active-seeker track velocity noise through
`seeker_track_velocity_noise_mps` (verified review #901) — beyond B62's constant-per-shot random
datalink bias, B63/B64 first-order autoregressive colored datalink/seeker position noise, and
B65's constant-per-shot random active-seeker track position bias, and B66 adds a configurable
  evader reaction delay for `R_ne` cold-turn flyouts, and B67 adds manoeuvre-induced drag
  speed bleed during that turn (effective excess drag proportional to squared lateral load factor,
  explicit per-tick update clamped at zero, with a low-speed turn guard that can freeze a residual
  speed in `(0, 1]`), and B68 adds a shot-to-shot perfectly time-correlated random datalink cue
  velocity bias drawn once per shot/flyout, and B69 adds the corresponding lazy shot-to-shot
  perfectly time-correlated random active-seeker track velocity bias, and B70 adds first-order
  autoregressive colored datalink cue velocity noise (stationary variance `sigma^2`, exponential
  correlation time `tau`), and B71 adds first-order autoregressive colored active-seeker track
  velocity noise (same stationary first-two-moment process, active-seeker ticks only, reset on
  non-seeker ticks), B72 extends deterministic velocity scale-error polynomials to a cubic
  term `cubic_per_s3 * elapsed^3`, and B73 adds a quartic term
  `quartic_per_s4 * elapsed^4` for datalink and active-seeker tracks, no further
  stochastic/colored temporal drift, loss/dropout, quintic/higher-order velocity scale-error
  terms beyond the B73 quartic extension, rotating/vector-oscillatory velocity errors,
  scale-error oscillation, or decay/oscillation of correlated/stochastic error components,
  while B74/B75 add deterministic additive-bias exponential decay and zero-phase cosine
  modulation and B76 adds an optional phase offset to that scalar deterministic modulation,
  while B77 candidate adds bounded deterministic sinusoidal multiplicative velocity scale-error
  modulation (not colored/stochastic/geometry-dependent scaling),
  direction-dependent seeker angle/measurement bias
or full cue-accuracy model; diving or 3D evasion, speed-dependent drag polar/thrust, stall,
altitude loss or energy recovery are not modeled; and there is no INS error propagation. Battery/lethal/latency/acquisition-range/lock-time/track-
noise are optional authored scalar switches rather than a full seeker/datalink/battery
simulation. Lethality/EVA still evaluate the true target. B44 models cue
age only; datalink cue latency is no longer an unmodeled item.

## Model

`DlzGridConfig` gains forty-eight optional fields parsed from new optional root YAML keys (legacy grids
omit them and are byte/output identical):

- `max_battery_s` (default `+Infinity` = legacy `max_flight_s` horizon only): finite positive
  propulsion/battery lifetime measured from launch (`+Infinity` is accepted and equals the default unlimited battery).
  `TryHit` limits both the non-evading `TerminalLethality.RunShot(..., maxSteps, ...)` and the
  evading tick loop to `min(maxSteps, max(0, floor(max_battery_s / dt + 1e-9)))` steps; if this is
  zero (battery shorter than one timestep) the shot is an immediate miss with no flyout or
  detonation. A detonation after battery exhaustion is therefore impossible, narrowing or zeroing
  `R_min/R_ne/R_max` cells when the battery cannot cover the flyout. Invalid zero/negative/NaN
  values are rejected as `InvalidDataException`.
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

- `datalink_track_noise_m` (default `0` = legacy noiseless cue): finite nonnegative per-axis
  position-noise sigma in metres applied to the datalink cue track, not to the seeker track.
  `TerminalLethality.ApplyDatalinkTrackNoise(ref trackPosM, sigmaM, ref rng)` is a deterministic
  exact no-op at zero sigma (does not advance the RNG; legacy grids/callers byte-identical). For
  positive sigma it adds independent per-axis `uniform(-sqrt(3)*sigma, +sqrt(3)*sigma)` offsets
  (zero mean, variance `sigma^2` per axis), consuming three `NextUInt64` draws from the shot/cell
  RNG. In `RunShot` the noise is applied only on non-seeker (datalink/INS) guided ticks after the
  latency/launch-hold cue is computed; once the seeker track is active (inside acquisition range
  and lock dwell elapsed) the true seeker track is used without datalink noise. In the evading DLZ
  loop the same helper is applied only when `seekerTrack` is false, after `ComputeEvaderCue`.
  `RunShot` gains trailing optional `double datalinkTrackNoiseM = 0.0` (validates finite
  nonnegative; existing callers unchanged). Grid key `datalink_track_noise_m` finite >= 0;
  negative/non-finite fails `InvalidDataException`. Noise is deterministic for a fixed grid/shot
  seed and bake is reproducible byte-for-byte; this is white per-tick datalink position noise only
  (no bias, correlation/colored drift, dropout, spoofing, velocity noise or cue accuracy model).
  `datalink_track_noise_m` never perturbs an active seeker track; seeker-tick noise is controlled
  separately by `seeker_track_noise_m` below.

- `seeker_track_noise_m` (default `0` = legacy noiseless seeker track): finite nonnegative
  per-axis position-noise sigma in metres applied only to active-seeker track ticks (inside the
  finite acquisition basket after the lock dwell). `TerminalLethality.ApplySeekerTrackNoise` uses
  the same deterministic white kernel as `ApplyDatalinkTrackNoise` (zero sigma exact no-op with no
  RNG draws; positive sigma adds independent per-axis `uniform(-sqrt(3)*sigma, +sqrt(3)*sigma)`
  offsets with zero mean and variance `sigma^2` per axis, three RNG draws). In `RunShot`, the
  seeker branch perturbs the current target position with `seekerTrackNoiseM`; the datalink/INS
  branch applies only `datalinkTrackNoiseM`. `RunShot` gains trailing optional
  `double seekerTrackNoiseM = 0.0` after `datalinkTrackNoiseM` (validates finite nonnegative;
  existing callers unchanged). Grid key `seeker_track_noise_m` finite >= 0; negative/non-finite
  fails `InvalidDataException`. In the evading DLZ loop, `seekerTrack == true` ticks apply
  `ApplySeekerTrackNoise` with `SeekerTrackNoiseM`, while non-seeker ticks apply only
  `DatalinkTrackNoiseM`. Without a finite acquisition range the seeker never activates, so
  nonzero `seeker_track_noise_m` alone leaves the legacy envelope exactly unchanged. Noise remains
  white per-tick position noise only; no seeker angle/measurement bias, correlation, dropout,
  track-quality probability or acquisition probability model.

- `datalink_track_bias_m` (default `[0, 0, 0]` = legacy unbiased cue): optional three-component
  finite world-frame position bias vector in metres, applied as a constant offset to the
  datalink/INS cue track on non-seeker ticks only. `TerminalLethality.ApplyDatalinkTrackBias(ref
  trackPosM, biasM)` is an exact no-op for the zero vector and adds `(bx, by, bz)` otherwise; it
  consumes no RNG. In `RunShot` the bias is applied only in the non-seeker latency/launch-hold
  branch after the cue is computed and before any datalink noise; active-seeker track ticks are
  unaffected. In the evading DLZ loop the bias is applied only when `seekerTrack` is false, after
  `ComputeEvaderCue` and before datalink noise; seeker-locked ticks are unaffected. `RunShot` gains
  trailing optional `Vec3d datalinkTrackBiasM = default` after `seekerTrackNoiseM` (validates all
  components finite; existing callers unchanged). Grid key `datalink_track_bias_m` must be a
  three-number sequence `[x, y, z]`; wrong length, non-numeric components or non-finite values
  fail `InvalidDataException` at parse/validation. Bias is separate from noise: zero vector is
  exact legacy, nonzero changes only datalink-cue guidance (lateral/range offset in the n-frame is
  a caller choice expressed in world axes), and no RNG stream is consumed. This models a constant
  datalink position bias only (no time-varying/colored drift, scale-factor/velocity bias,
  correlation, loss/dropout, spoofing, or seeker angle/measurement bias).

- `datalink_track_bias_rate_mps` (default `[0, 0, 0]` m/s = legacy constant/no bias): optional
  three-component finite world-frame bias drift-rate vector. `TerminalLethality.
  ApplyDatalinkTrackBiasDrift(ref trackPosM, driftMps, elapsedS)` adds `driftMps * elapsedS` to
  a non-seeker datalink/INS cue position, is an exact no-op for zero drift or `elapsedS <= 0`, and
  consumes no RNG. In `RunShot` and the evading DLZ loop, non-seeker ticks apply the constant bias
  (`datalink_track_bias_m`), then `datalink_track_bias_rate_mps * elapsedFlightTime`
  (`weaponBefore.FlightTimeS` in RunShot, `flightTimeBefore` in the evading loop), then datalink
  noise. Active-seeker track ticks are unaffected by bias or drift. `RunShot` gains trailing
  optional `Vec3d datalinkTrackBiasRateMps = default` after `datalinkTrackBiasM` (validates all
  components finite; existing callers unchanged). Grid key `datalink_track_bias_rate_mps` must be
  a three-number sequence `[x, y, z]`; wrong length, non-numeric components or non-finite values
  fail `InvalidDataException` at parse/validation. This models a deterministic linear cue bias
  ramp only (no stochastic random walk, higher-order/colored drift, scale/velocity bias,
  correlation/loss/dropout or seeker angle bias).

- `seeker_track_bias_m` (default `[0, 0, 0]` = legacy unbiased seeker track): optional
  three-component finite world-frame position bias vector in metres applied as a constant offset
  to the active-seeker track only. `TerminalLethality.ApplySeekerTrackBias(ref trackPosM, biasM)`
  is an exact no-op for zero vector and adds `(bx, by, bz)` otherwise; it consumes no RNG. In
  `RunShot`, the seeker branch applies the bias to the current true target position before
  `seekerTrackNoiseM`; the datalink/INS branch is unaffected (uses only datalink bias/drift/noise).
  In the evading DLZ loop the bias is applied only when `seekerTrack` is true, before seeker
  noise; non-seeker ticks are unaffected. `RunShot` gains trailing optional
  `Vec3d seekerTrackBiasM = default` after `datalinkTrackBiasRateMps` (validates all components
  finite; existing callers unchanged). Grid key `seeker_track_bias_m` must be a three-number
  sequence `[x, y, z]`; wrong length, non-numeric or non-finite components fail
  `InvalidDataException`. Without a finite acquisition range the seeker never activates, so
  nonzero seeker bias alone leaves the legacy envelope exactly unchanged. This models a constant
  world-frame seeker position bias only (no direction-dependent/angle bias, range or velocity
  scale error, time-varying drift, correlation/dropout or track-quality model).

- `datalink_track_velocity_bias_mps` (default `[0, 0, 0]` m/s = legacy unbiased cue velocity):
  optional three-component finite world-frame velocity bias vector applied as a constant offset
  to the datalink/INS cue track velocity on non-seeker ticks only.
  `TerminalLethality.ApplyDatalinkTrackVelocityBias(ref trackVelMps, biasMps)` is an exact no-op
  for zero vector and adds `(bx, by, bz)` otherwise; it consumes no RNG and does not alter the
  cue position. In `RunShot` the velocity bias is applied in the non-seeker latency/launch-hold
  branch after the cue velocity is formed and alongside cue position bias/drift/noise; the
  seeker branch is unaffected (seeker track velocity remains the current true target velocity).
  In the evading DLZ loop the velocity bias is applied only when `seekerTrack` is false, to the
  cue track velocity; seeker-locked ticks are unaffected. `RunShot` gains trailing optional
  `Vec3d datalinkTrackVelocityBiasMps = default` after `seekerTrackBiasM` (validates all
  components finite; existing callers unchanged). Grid key `datalink_track_velocity_bias_mps`
  must be a three-number sequence `[x, y, z]`; wrong length, non-numeric or non-finite components
  fail `InvalidDataException`. This models a constant world-frame datalink cue velocity bias
  only (no velocity noise, scale-factor/position-dependent velocity error, time-varying drift,
  correlation/loss/dropout, or seeker velocity/angle bias).

- `seeker_track_velocity_bias_mps` (default `[0, 0, 0]` m/s = legacy unbiased seeker track
  velocity): optional three-component finite world-frame velocity bias vector applied as a
  constant offset to the active-seeker track velocity only.
  `TerminalLethality.ApplySeekerTrackVelocityBias(ref trackVelMps, biasMps)` is an exact no-op
  for zero vector and adds `(bx, by, bz)` otherwise; it consumes no RNG and does not alter the
  seeker track position or acceleration. In `RunShot`, the seeker branch applies the bias to the
  current true target velocity after seeker position bias/noise; the datalink/INS branch is
  unaffected (uses only datalink velocity bias). In the evading DLZ loop the bias is applied
  only when `seekerTrack` is true, to the current seeker track velocity after seeker position
  bias/noise; non-seeker ticks are unaffected. `RunShot` gains trailing optional
  `Vec3d seekerTrackVelocityBiasMps = default` after `datalinkTrackVelocityBiasMps` (validates
  all components finite; existing callers unchanged). Grid key
  `seeker_track_velocity_bias_mps` must be a three-number sequence `[x, y, z]`; wrong length,
  non-numeric or non-finite components fail `InvalidDataException`. Without a finite acquisition
  range the seeker never activates, so nonzero seeker velocity bias alone leaves the legacy
  envelope exactly unchanged. This models a constant world-frame seeker track velocity bias only
  (no velocity noise, time-varying/scale velocity error, direction-dependent/angle bias,
  correlation/loss/dropout or track-quality model).

- `datalink_track_velocity_noise_mps` (default `0` = legacy noiseless cue velocity): finite
  nonnegative per-axis velocity-noise sigma in metres per second applied only to the datalink/INS
  cue track velocity on non-seeker ticks. `TerminalLethality.ApplyDatalinkTrackVelocityNoise(ref
  trackVelMps, sigmaMps, ref rng)` shares the deterministic white kernel
  (`AddWhiteTrackNoise`) with the position-noise helpers: zero sigma is an exact no-op that does
  not advance the RNG; positive sigma adds independent per-axis
  `uniform(-sqrt(3)*sigma, +sqrt(3)*sigma)` offsets (zero mean, variance `sigma^2` per axis),
  consuming three `NextUInt64` draws from the shot/cell RNG. In `RunShot` the velocity noise is
  applied in the non-seeker latency/launch-hold branch after cue position bias/drift/noise and
  after `datalink_track_velocity_bias_mps`, before `SetOrdnanceTrack`; active-seeker ticks are
  unaffected (seeker track velocity remains current truth plus `seeker_track_velocity_bias_mps`
  only). In the evading DLZ loop the same helper is applied only when `seekerTrack` is false,
  after cue position bias/drift/noise and cue velocity bias; seeker-locked ticks are unaffected.
  When datalink position and velocity noise are both nonzero, the position noise draws its three
  RNG outputs first and the velocity noise draws next, per tick. `RunShot` gains trailing optional
  `double datalinkTrackVelocityNoiseMps = 0.0` after `seekerTrackVelocityBiasMps` (validates
  finite nonnegative; existing callers unchanged). Grid key `datalink_track_velocity_noise_mps`
  finite >= 0; negative/non-finite fails `InvalidDataException`. This is white per-tick datalink
  cue velocity noise only (no time-varying/scale velocity error, colored/correlated velocity
  drift, position-dependent velocity error, dropout/loss or seeker velocity noise).

- `seeker_track_velocity_noise_mps` (default `0` = legacy noiseless seeker track velocity): finite
  nonnegative per-axis velocity-noise sigma in metres per second applied only to active-seeker
  track velocity on seeker-locked ticks. `TerminalLethality.ApplySeekerTrackVelocityNoise(ref
  trackVelMps, sigmaMps, ref rng)` forwards to `ApplyDatalinkTrackVelocityNoise` and therefore
  shares the deterministic `AddWhiteTrackNoise` kernel: zero sigma is an exact no-op that does
  not advance the RNG; positive sigma adds independent per-axis
  `uniform(-sqrt(3)*sigma, +sqrt(3)*sigma)` offsets (zero mean, variance `sigma^2` per axis),
  consuming three `NextUInt64` draws from the shot/cell RNG. In `RunShot` the seeker branch
  applies the velocity noise to the current true target velocity after `seeker_track_bias_m`/
  `seeker_track_noise_m` position perturbations and after `seeker_track_velocity_bias_mps`;
  track position and acceleration are not altered by this velocity noise, and the datalink/INS
  branch is unaffected (uses only datalink velocity noise). In the evading DLZ loop the noise
  is applied only when `seekerTrack` is true, to the current seeker track velocity after seeker
  position bias/noise and seeker velocity bias; non-seeker ticks are unaffected. When active-seeker
  position and velocity noise are both nonzero, position noise draws its three RNG outputs first
  and velocity noise draws next, per tick. `RunShot` gains trailing optional
  `double seekerTrackVelocityNoiseMps = 0.0` after `datalinkTrackVelocityNoiseMps` (validates
  finite nonnegative; existing callers unchanged). Grid key `seeker_track_velocity_noise_mps`
  finite >= 0; negative/non-finite fails `InvalidDataException`. Without a finite acquisition
  range the seeker never activates, so nonzero seeker velocity noise alone leaves the legacy
  envelope exactly unchanged. This is white per-tick active-seeker track velocity noise only (no
  time-varying/scale velocity error, colored/correlated velocity drift, direction-dependent
  angle bias, dropout/loss or track-quality model).

- `datalink_track_velocity_scale_error` (default `0.0` = legacy exact scale factor `1`): finite
  dimensionless constant scale-factor error on the datalink/INS cue track velocity, requiring
  `error > -1.0` so the factor `(1 + error)` is positive. `TerminalLethality.
  ApplyDatalinkTrackVelocityScaleError(ref trackVelMps, scaleError)` is an exact no-op for zero
  error and otherwise multiplies each velocity component by `(1 + scaleError)`; it consumes no
  RNG and does not alter cue position or acceleration. In `RunShot` the scale error is applied
  in the non-seeker latency/launch-hold branch to the cue velocity as formed, before the
  additive `datalink_track_velocity_bias_mps` and `datalink_track_velocity_noise_mps`; the
  seeker branch is unaffected (seeker track velocity remains current truth plus optional
  `seeker_track_velocity_bias_mps`/`seeker_track_velocity_noise_mps` only). In the evading DLZ
  loop it is applied only when `seekerTrack` is false, to the cue velocity from
  `ComputeEvaderCue` before cue velocity bias/noise; seeker-locked ticks are unaffected. Position
  bias/drift/noise and velocity draw ordering are unchanged because the scale error consumes no
  RNG. `RunShot` gains trailing optional `double datalinkTrackVelocityScaleError = 0.0` after
  `seekerTrackVelocityNoiseMps` (validates finite and `> -1.0`; existing callers unchanged).
  Grid key `datalink_track_velocity_scale_error` must be finite and `> -1.0`; non-finite or
  `<= -1.0` fails `InvalidDataException`. This models a constant multiplicative scale-factor
  velocity error on the datalink cue only (no time-varying/rate scale drift, seeker velocity
  scale error, range/geometry-dependent scale error, colored velocity drift or dropout/loss).

- `seeker_track_velocity_scale_error` (default `0.0` = legacy exact scale factor `1`): finite
  dimensionless constant scale-factor error on the active-seeker track velocity, requiring
  `error > -1.0` so the factor `(1 + error)` is positive. `TerminalLethality.
  ApplySeekerTrackVelocityScaleError(ref trackVelMps, scaleError)` forwards to
  `ApplyDatalinkTrackVelocityScaleError`: zero error is an exact no-op; otherwise each velocity
  component is multiplied by `(1 + scaleError)`. It consumes no RNG and does not alter track
  position or acceleration. In `RunShot` the scale error is applied in the seeker branch to the
  current true target velocity before the additive `seeker_track_velocity_bias_mps` and
  `seeker_track_velocity_noise_mps`; the datalink/INS branch is unaffected (uses only
  `datalink_track_velocity_scale_error`). In the evading DLZ loop it is applied only when
  `seekerTrack` is true, after seeker position bias/noise, to the current seeker track velocity
  before seeker velocity bias/noise; non-seeker ticks are unaffected. Because the scale error
  consumes no RNG, existing seeker position/velocity noise draw ordering is unchanged when
  combined. `RunShot` gains trailing optional `double seekerTrackVelocityScaleError = 0.0` after
  `datalinkTrackVelocityScaleError` (validates finite and `> -1.0`; existing callers unchanged).
  Grid key `seeker_track_velocity_scale_error` must be finite and `> -1.0`; non-finite or
  `<= -1.0` fails `InvalidDataException`. Without a finite acquisition range the seeker never
  activates, so nonzero seeker velocity scale error alone leaves the legacy envelope exactly
  unchanged. This models a constant multiplicative scale-factor velocity error on the active
  seeker track only (no time-varying/rate scale drift, direction-dependent/angle bias,
  range/geometry-dependent scale error, colored velocity drift or dropout/loss).

- `datalink_track_velocity_scale_error_rate_per_s` (default `0.0` = legacy constant scale error
  only): finite nonnegative linear growth rate in `1/s` of the datalink/INS cue velocity scale
  error with elapsed flight time. The active factor is
  `(1 + datalink_track_velocity_scale_error) + rate * max(0, elapsedS)`; because the constant
  error must be `> -1.0` and the rate is `>= 0`, the factor stays positive for all elapsed times
  `>= 0`. `TerminalLethality.ApplyDatalinkTrackVelocityScaleError(ref trackVelMps, scaleError,
  ratePerS = 0.0, elapsedS = 0.0)` extends the B56 helper: negative elapsed is treated as `0`,
  `rateTerm = ratePerS * elapsed`, and the helper is an exact no-op when both `scaleError == 0`
  and `rateTerm == 0` (so two-argument callers and zero rate remain exact legacy); otherwise it
  multiplies each cue velocity component by the factor. It consumes no RNG and does not alter
  cue position or acceleration. In `RunShot` the non-seeker latency/launch-hold branch uses
  `elapsed = max(0, weaponBefore.FlightTimeS)` and applies the factor before additive cue
  velocity bias/noise and before position bias/drift/noise; the seeker branch is unaffected
  (active-seeker velocity uses only `seeker_track_velocity_scale_error`, with no seeker rate
  term). In the evading DLZ loop the `!seekerTrack` branch uses `elapsed = flightTimeBefore` and
  applies the same factor before cue velocity bias/noise; seeker-locked ticks are unaffected.
  Existing position/velocity noise draw ordering is unchanged because no RNG is consumed.
  `RunShot` gains trailing optional `double datalinkTrackVelocityScaleErrorRatePerS = 0.0`
  after `seekerTrackVelocityScaleError` (validates finite nonnegative; existing callers
  unchanged). Grid key `datalink_track_velocity_scale_error_rate_per_s` finite `>= 0`;
  negative/non-finite fails `InvalidDataException`. This models linear-in-time growing datalink
  cue velocity scale error only (rate `>= 0` only; no shrinking-rate/oscillatory/colored velocity
  drift or geometry-dependent scale error, and no time-varying seeker scale error).

- `seeker_track_velocity_scale_error_rate_per_s` (default `0.0` = legacy constant seeker scale
  error only): finite nonnegative linear growth rate in `1/s` of the active-seeker track velocity
  scale error with elapsed flight time. The active factor is
  `(1 + seeker_track_velocity_scale_error) + rate * max(0, elapsedS)`; because the constant error
  must be `> -1.0` and the rate is `>= 0`, the factor stays positive for all elapsed times
  `>= 0`. `TerminalLethality.ApplySeekerTrackVelocityScaleError(ref trackVelMps, scaleError,
  ratePerS = 0.0, elapsedS = 0.0)` extends the B57 helper and forwards to the B58 datalink scale
  helper: negative elapsed is treated as `0`, `rateTerm = ratePerS * elapsed`, and the helper is
  an exact no-op when both `scaleError == 0` and `rateTerm == 0` (two-argument callers and zero
  rate remain exact legacy); otherwise each seeker velocity component is multiplied by the
  factor. It consumes no RNG and does not alter seeker track position or acceleration. In
  `RunShot` the seeker branch uses `elapsed = max(0, weaponBefore.FlightTimeS)` and applies the
  factor to the current true target velocity before additive `seeker_track_velocity_bias_mps`
  and `seeker_track_velocity_noise_mps`; the datalink/INS branch is unaffected (uses only
  `datalink_track_velocity_scale_error_rate_per_s`). In the evading DLZ loop the `seekerTrack ==
  true` branch uses `elapsed = flightTimeBefore` and applies the same factor after seeker
  position bias/noise and before additive seeker velocity bias/noise; non-seeker ticks are
  unaffected. Existing seeker position/velocity noise draw ordering is unchanged because no RNG
  is consumed. `RunShot` gains trailing optional
  `double seekerTrackVelocityScaleErrorRatePerS = 0.0` after
  `datalinkTrackVelocityScaleErrorRatePerS` (validates finite nonnegative; existing callers
  unchanged). Grid key `seeker_track_velocity_scale_error_rate_per_s` finite `>= 0`;
  negative/non-finite fails `InvalidDataException`. Without a finite acquisition range the
  seeker never activates, so nonzero seeker scale-error growth alone leaves the legacy envelope
  exactly unchanged. This models linear-in-time growing active-seeker track velocity scale error
  only (rate `>= 0` only; no shrinking-rate/oscillatory/colored velocity drift,
  direction-dependent/angle bias or geometry-dependent scale error).

- `datalink_track_velocity_scale_error_quadratic_per_s2` (default `0.0` = legacy linear-only
  datalink scale error): finite nonnegative quadratic growth coefficient in `1/s^2` of the
  datalink/INS cue velocity scale error with elapsed flight time. The active factor is
  `(1 + datalink_track_velocity_scale_error) + rate * max(0, elapsedS) + quadratic * max(0, elapsedS)^2`;
  because the constant error must be `> -1.0` and rate/quadratic coefficients are `>= 0`, the
  factor stays positive for all elapsed times `>= 0`. `TerminalLethality.
  ApplyDatalinkTrackVelocityScaleError(ref trackVelMps, scaleError, ratePerS = 0.0, elapsedS =
  0.0, quadraticPerS2 = 0.0)` extends the B58 helper: negative elapsed is treated as `0`,
  `rateTerm = ratePerS * elapsed`, `quadraticTerm = quadraticPerS2 * elapsed * elapsed`, and the
  helper is an exact no-op when `scaleError == 0` and both time-varying terms are zero (so
  existing callers and zero quadratic remain exact legacy); otherwise each cue velocity
  component is multiplied by the factor. It consumes no RNG and does not alter cue position or
  acceleration. In `RunShot` the non-seeker latency/launch-hold branch uses
  `elapsed = max(0, weaponBefore.FlightTimeS)` and applies the factor before additive cue
  velocity bias/noise; the seeker branch is unaffected (active-seeker velocity uses only the
  constant/linear `seeker_track_velocity_scale_error[_rate_per_s]` terms, with no quadratic
  term). In the evading DLZ loop the `!seekerTrack` branch uses `elapsed = flightTimeBefore` and
  applies the same factor before cue velocity bias/noise; seeker-locked ticks are unaffected.
  Existing position/velocity noise draw ordering is unchanged because no RNG is consumed.
  `RunShot` gains trailing optional
  `double datalinkTrackVelocityScaleErrorQuadraticPerS2 = 0.0` after
  `seekerTrackVelocityScaleErrorRatePerS` (validates finite nonnegative; existing callers
  unchanged). Grid key `datalink_track_velocity_scale_error_quadratic_per_s2` finite `>= 0`;
  negative/non-finite fails `InvalidDataException`. This models a quadratic-in-time growing
  datalink cue velocity scale error only (coefficient `>= 0` only; no cubic/higher-order terms,
  shrinking/oscillatory/colored velocity drift, geometry-dependent scale error, or seeker
  quadratic scale error).

- `seeker_track_velocity_scale_error_quadratic_per_s2` (default `0.0` = legacy linear-only
  seeker scale error): finite nonnegative quadratic growth coefficient in `1/s^2` of the
  active-seeker track velocity scale error with elapsed flight time. The active factor is
  `(1 + seeker_track_velocity_scale_error) + rate * max(0, elapsedS) + quadratic * max(0, elapsedS)^2`;
  because the constant error must be `> -1.0` and rate/quadratic coefficients are `>= 0`, the
  factor stays positive for all elapsed times `>= 0`. `TerminalLethality.
  ApplySeekerTrackVelocityScaleError(ref trackVelMps, scaleError, ratePerS = 0.0, elapsedS =
  0.0, quadraticPerS2 = 0.0)` extends the B59 helper and forwards to the shared datalink scale
  helper: negative elapsed is treated as `0`, `rateTerm = ratePerS * elapsed`,
  `quadraticTerm = quadraticPerS2 * elapsed * elapsed`, and the helper is an exact no-op when
  `scaleError == 0` and both time-varying terms are zero (existing callers and zero quadratic
  remain exact legacy); otherwise each seeker velocity component is multiplied by the factor.
  It consumes no RNG and does not alter seeker track position or acceleration. In `RunShot` the
  seeker branch uses `elapsed = max(0, weaponBefore.FlightTimeS)` and applies the factor to the
  current true target velocity before additive `seeker_track_velocity_bias_mps` and
  `seeker_track_velocity_noise_mps`; the datalink/INS branch is unaffected (uses only
  `datalink_track_velocity_scale_error_quadratic_per_s2`). In the evading DLZ loop the
  `seekerTrack == true` branch uses `elapsed = flightTimeBefore` and applies the same factor
  after seeker position bias/noise and before additive seeker velocity bias/noise; non-seeker
  ticks are unaffected. Existing seeker position/velocity noise draw ordering is unchanged
  because no RNG is consumed. `RunShot` gains trailing optional
  `double seekerTrackVelocityScaleErrorQuadraticPerS2 = 0.0` after
  `datalinkTrackVelocityScaleErrorQuadraticPerS2` (validates finite nonnegative; existing
  callers unchanged). Grid key `seeker_track_velocity_scale_error_quadratic_per_s2` finite
  `>= 0`; negative/non-finite fails `InvalidDataException`. Without a finite acquisition range
  the seeker never activates, so nonzero seeker quadratic scale error alone leaves the legacy
  envelope exactly unchanged. This models quadratic-in-time growing active-seeker track velocity
  scale error only (coefficient `>= 0` only; no cubic/higher-order terms,
  shrinking/oscillatory/colored velocity drift, direction-dependent/angle bias or
  geometry-dependent scale error).

- `datalink_track_correlated_bias_sigma_m` (default `0` = legacy no shot-correlated random bias):
  finite nonnegative per-axis sigma in metres of a perfectly correlated random world-frame
  datalink/INS cue position bias that is drawn once per shot/flyout and held constant on every
  non-seeker tick. `TerminalLethality.DrawDatalinkTrackCorrelatedBias(sigmaM, ref rng)` returns
  the zero vector without advancing the RNG at zero sigma; for positive sigma it draws one
  zero-mean per-axis `uniform(-sqrt(3)*sigma, +sqrt(3)*sigma)` offset vector (variance
  `sigma^2` per axis) using the same three-`NextUInt64` white kernel as
  `ApplyDatalinkTrackNoise`, then that same vector is added to each non-seeker cue position. In
  `RunShot` the vector is drawn once immediately after input validation, before the flyout loop,
  and is applied in the non-seeker latency/launch-hold branch after the deterministic constant
  bias and linear drift and before white per-tick position noise; active-seeker track ticks do
  not apply it (though a positive sigma still consumes its three launch-time RNG draws, so the
  shot RNG stream is shifted for any later random effects). In the evading DLZ loop the vector
  is drawn once per `TryHit` before the tick loop and applied only on `!seekerTrack` ticks at the
  same point in the ordering; seeker-locked ticks do not apply it. `RunShot` gains trailing
  optional `double datalinkTrackCorrelatedBiasSigmaM = 0.0` after
  `seekerTrackVelocityScaleErrorQuadraticPerS2` (validates finite nonnegative; existing callers
  unchanged). Grid key `datalink_track_correlated_bias_sigma_m` finite `>= 0`;
  negative/non-finite fails `InvalidDataException`. Because the bias is constant within a shot,
  it models shot-to-shot (perfectly time-correlated) datalink cue position error only — not a
  finite-correlation-time/colored stochastic process, per-tick correlated noise, loss/dropout,
  or seeker-side correlated random bias; the mean across shots is zero and each shot's offset is
  bounded by `sqrt(3)*sigma` per axis.

- `datalink_track_colored_noise_sigma_m` (default `0` = legacy no colored noise) and
  `datalink_track_colored_noise_tau_s` (default `1.0 s`; finite positive; only relevant when
  sigma is positive): optional zero-mean colored datalink/INS cue position noise with stationary
  per-axis variance `sigma^2` and correlation time `tau`. The process is a first-order
  autoregressive (AR(1)) sequence with decay `a = exp(-dt/tau)` and gain
  `sqrt(1 - a^2)`:
  `X_t = a * X_{t-1} + gain * w_t`, where each component of `w_t` is drawn independently from
  `uniform(-sqrt(3)*sigma, +sqrt(3)*sigma)` (variance `sigma^2` per axis) using the same
  three-`NextUInt64` kernel as the white noise. The first tick initializes `X_0` from the same
  uniform kernel with variance `sigma^2`; subsequent ticks call `TerminalLethality.
  AdvanceDatalinkTrackColoredNoise(previous, sigmaM, tauS, dtS, ref rng)`, which returns the zero
  vector without advancing the RNG at zero sigma and otherwise consumes three draws for its
  innovation. This makes the mean zero and the per-axis variance and lag-m autocovariance
  stationary (`Cov(X_t, X_{t+m}) = sigma^2 * exp(-m*dt/tau)`); because the innovations are
  bounded uniforms, the invariant marginal distribution is an infinite convolution rather than
  a strictly bounded or Gaussian one, so only the first two moments are claimed as stationary.
  The colored process is advanced at the start of **every** flyout tick in both `RunShot` and the
  evading `TryHit` loop, regardless of whether that tick guides on seeker or datalink and while
  the weapon remains in the loop. Its per-tick three-draw innovation (or first-tick
  initialization draw) therefore occurs after any shot-start constant-correlated-bias draw and
  before that tick's non-seeker white position-noise draws; a positive sigma consumes three RNG
  outputs per tick even on seeker-locked ticks. The current colored vector `X_t` is added to
  non-seeker cue position after deterministic bias/drift and the constant correlated bias, and
  before white per-tick position noise; seeker-locked ticks do not apply the colored vector.
  Position bias/drift, velocity terms and cue acceleration are unchanged by this noise. `RunShot`
  gains trailing optional `double datalinkTrackColoredNoiseSigmaM = 0.0` and
  `double datalinkTrackColoredNoiseTauS = 1.0` after `datalinkTrackCorrelatedBiasSigmaM`
  (validates sigma finite nonnegative and tau finite positive; existing callers unchanged).
  Grid keys `datalink_track_colored_noise_sigma_m` (finite `>= 0`) and
  `datalink_track_colored_noise_tau_s` (finite `> 0`) reject invalid values as
  `InvalidDataException`. With zero sigma no colored state/draws exist and legacy is exact; even
  with a finite color time, the mean over shots is zero. This models colored datalink cue
  position noise only (no higher-order/non-exponential correlation, seeker-side colored nor
  velocity-colored noise, loss/dropout or full cue-accuracy model).

- `seeker_track_colored_noise_sigma_m` (default `0` = legacy no seeker colored noise) and
  `seeker_track_colored_noise_tau_s` (default `1.0 s`; finite positive; only relevant when sigma
  is positive): optional zero-mean colored active-seeker track position noise with stationary
  per-axis variance `sigma^2` and correlation time `tau`. `TerminalLethality.
  AdvanceSeekerTrackColoredNoise(previous, sigmaM, tauS, dtS, ref rng)` forwards to the same
  variance-stationary AR(1) kernel as B63: decay `a = exp(-dt/tau)`, gain `sqrt(1 - a^2)`, and
  per-axis `uniform(-sqrt(3)*sigma, +sqrt(3)*sigma)` innovations (variance `sigma^2`) consuming
  three RNG draws, with zero sigma returning the zero vector without advancing the RNG. The
  first active-seeker tick initializes `X_0` from the same uniform kernel with variance
  `sigma^2`; subsequent active-seeker ticks advance `X_t = a * X_{t-1} + gain * w_t`. As for
  B63 this gives stationary mean zero, per-axis variance `sigma^2` and lag-m covariance
  `sigma^2 * exp(-m*dt/tau)` (first-two-moment stationarity only; the invariant marginal is not
  strictly bounded or Gaussian). Unlike the datalink colored process, the seeker colored process
  exists **only on active-seeker ticks** in `RunShot` and the evading `TryHit` loop: while
  `seekerTrack` is false the state is reset (`first = true`, vector zero) and no RNG draws occur,
  so a nonzero seeker colored sigma with no finite acquisition gate consumes no RNG and leaves
  legacy exactly unchanged. On each seeker-locked tick, after the deterministic seeker position
  bias, the process is initialized (first active tick) or advanced, and its current vector is
  added to `seekerPos` before the white `seeker_track_noise_m` draws. Each active-seeker tick
  therefore consumes three RNG outputs for positive seeker colored sigma, after any datalink
  colored-process draws at the tick top and before that tick's white seeker position-noise
  draws. On non-seeker ticks only the datalink colored vector is applied as in B63. Seeker
  position bias/drift, velocity terms and track acceleration are unchanged by this noise.
  `RunShot` gains trailing optional `double seekerTrackColoredNoiseSigmaM = 0.0` and
  `double seekerTrackColoredNoiseTauS = 1.0` after `datalinkTrackColoredNoiseTauS` (validates
  sigma finite nonnegative and tau finite positive; existing callers unchanged). Grid keys
  `seeker_track_colored_noise_sigma_m` (finite `>= 0`) and `seeker_track_colored_noise_tau_s`
  (finite `> 0`) reject invalid values as `InvalidDataException`. If the seeker loses lock and
  later reacquires, the colored process restarts from a fresh stationary initialization; this
  models colored active-seeker track position noise only (no higher-order/non-exponential
  correlation, velocity-colored noise, loss/dropout or full cue-accuracy model).

- `seeker_track_correlated_bias_sigma_m` (default `0` = legacy no shot-correlated random active-seeker
  track bias): finite nonnegative per-axis sigma in metres of a perfectly correlated random
  world-frame active-seeker track position bias. `TerminalLethality.DrawSeekerTrackCorrelatedBias(
  sigmaM, ref rng)` forwards to the same one-shot uniform kernel as B62: zero sigma returns the
  zero vector without advancing the RNG; for positive sigma it draws one zero-mean per-axis
  `uniform(-sqrt(3)*sigma, +sqrt(3)*sigma)` offset vector (variance `sigma^2` per axis) using
  exactly three `NextUInt64` draws. Unlike B62's datalink bias, the seeker bias is drawn lazily
  in `RunShot` and the evading `TryHit` loop on the first active-seeker tick (`seekerTrack`
  true), after the deterministic seeker position bias and before any seeker colored-noise
  initialization/advance and white seeker position-noise draws; it is then held constant for
  the rest of the shot/flyout, including across seeker lock loss and reacquisition. On
  non-seeker ticks no seeker correlated draw or application occurs, and the held vector is not
  reset. Therefore a nonzero seeker correlated sigma with no finite acquisition gate never
  activates the seeker, consumes no RNG, and leaves legacy exactly unchanged; a shot whose
  seeker acquires late draws the bias only on that first active tick. The vector is added to
  active-seeker `seekerPos`/`trackPos` after deterministic seeker position bias and before
  seeker colored noise and white seeker position noise; datalink cue ticks do not apply it.
  When a positive seeker correlated sigma and other random terms coexist, the first active tick
  consumes its three correlated-bias draws after any datalink colored-process draws at that
  tick top and after deterministic seeker position bias, before seeker colored-noise
  initialization/advance and white seeker position-noise draws; later active ticks reuse the
  held vector without drawing it again. `RunShot` gains trailing optional
  `double seekerTrackCorrelatedBiasSigmaM = 0.0` after `seekerTrackColoredNoiseTauS`
  (validates finite nonnegative; existing callers unchanged). Grid key
  `seeker_track_correlated_bias_sigma_m` finite `>= 0`; negative/non-finite fails
  `InvalidDataException`. This models shot-to-shot (perfectly time-correlated) active-seeker
  track position error only — not a finite-correlation-time/colored stochastic process,
  per-tick correlated noise, velocity bias/drift, loss/dropout, or any change to the B62
  datalink-cue correlated bias; the mean across shots is zero and each shot's offset is
  bounded by `sqrt(3)*sigma` per axis.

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

- `datalink_track_velocity_correlated_bias_sigma_mps` (default `0` = legacy no shot-correlated
  random velocity bias): finite nonnegative per-axis sigma in metres per second of a perfectly
  correlated random world-frame datalink/INS cue velocity bias drawn once per shot/flyout and
  held constant on every non-seeker tick. `TerminalLethality.
  DrawDatalinkTrackVelocityCorrelatedBias(sigmaMps, ref rng)` returns the zero vector without
  advancing the RNG at zero sigma; for positive sigma it draws one zero-mean per-axis
  `uniform(-sqrt(3)*sigmaMps, +sqrt(3)*sigmaMps)` offset vector (variance `sigmaMps^2` per axis)
  using the same three-`NextUInt64` white kernel as `ApplyDatalinkTrackVelocityNoise`, then that
  same vector is added to each non-seeker cue velocity. In `RunShot` the vector is drawn once
  immediately after the shot-start datalink position correlated-bias draw (if that draw is also
  present) and before the flyout loop, and is applied in the non-seeker latency/launch-hold
  branch after the velocity scale factor and deterministic constant velocity bias and before
  white per-tick velocity noise; active-seeker track ticks do not apply it (though a positive
  sigma still consumes its three launch-time RNG draws, so the shot RNG stream is shifted for
  any later random effects). In the evading DLZ loop the vector is drawn once per `TryHit` before
  the tick loop immediately after the datalink position correlated-bias draw and applied only
  on `!seekerTrack` ticks at the same point in the ordering; seeker-locked ticks do not apply
  it. `RunShot` gains trailing optional
  `double datalinkTrackVelocityCorrelatedBiasSigmaMps = 0.0` after
  `seekerTrackCorrelatedBiasSigmaM` (validates finite nonnegative; existing callers unchanged).
  Grid key `datalink_track_velocity_correlated_bias_sigma_mps` finite `>= 0`; negative/non-finite
  fails `InvalidDataException`. Because the bias is constant within a shot, it models
  shot-to-shot (perfectly time-correlated) datalink cue velocity error only — not a
  finite-correlation-time/colored stochastic process, per-tick correlated velocity noise,
  decaying/oscillatory velocity error, loss/dropout, or seeker-side correlated random velocity
  bias; the mean across shots is zero and each shot's offset is bounded by `sqrt(3)*sigma` per
  axis.

- `seeker_track_velocity_correlated_bias_sigma_mps` (default `0` = legacy no shot-correlated
  random active-seeker velocity bias): finite nonnegative per-axis sigma in metres per second of
  a perfectly correlated random world-frame active-seeker track velocity bias.
  `TerminalLethality.DrawSeekerTrackVelocityCorrelatedBias(sigmaMps, ref rng)` forwards to the
  same one-shot uniform kernel as B68: zero sigma returns the zero vector without advancing the
  RNG; for positive sigma it draws one zero-mean per-axis
  `uniform(-sqrt(3)*sigmaMps, +sqrt(3)*sigmaMps)` offset vector (variance `sigmaMps^2` per axis)
  using exactly three `NextUInt64` draws. Unlike B68's datalink bias, the seeker velocity bias is
  drawn lazily in `RunShot` and the evading `TryHit` loop on the first active-seeker tick
  (`seekerTrack` true) after deterministic seeker velocity scale/bias and before that tick's
  white seeker velocity-noise draws; it is then held constant for the rest of the shot/flyout,
  including across seeker lock loss and reacquisition. On non-seeker ticks no seeker
  velocity-correlated draw or application occurs, and the held vector is not reset. Therefore a
  nonzero seeker velocity-correlated sigma with no finite acquisition gate never activates the
  seeker, consumes no RNG, and leaves legacy exactly unchanged; a shot whose seeker acquires late
  draws the bias only on that first active tick. The vector is added to active-seeker `trackVel`
  after the multiplicative seeker velocity scale error and deterministic seeker velocity bias
  and before white seeker velocity noise; datalink cue ticks do not apply it. When this bias
  coexists with other random terms, the first active tick consumes its three draws after the
  tick-top datalink colored-position draws and all active-seeker position draws (correlated
  position bias, colored position initialization/advance, white position noise), after seeker
  velocity scaling and deterministic bias, and before white seeker velocity-noise draws; later
  active ticks reuse the held vector without drawing it again. `RunShot` gains trailing optional
  `double seekerTrackVelocityCorrelatedBiasSigmaMps = 0.0` after
  `datalinkTrackVelocityCorrelatedBiasSigmaMps` (validates finite nonnegative; existing callers
  unchanged). Grid key `seeker_track_velocity_correlated_bias_sigma_mps` finite `>= 0`;
  negative/non-finite fails `InvalidDataException`. This models shot-to-shot (perfectly
  time-correlated) active-seeker track velocity error only — not a finite-correlation-time/
  colored velocity process, per-tick correlated noise, decaying/oscillatory velocity error,
  loss/dropout, or any change to the B68 datalink-cue velocity correlated bias; the mean across
  shots is zero and each shot's offset is bounded by `sqrt(3)*sigma` per axis once drawn.

- `datalink_track_velocity_colored_noise_sigma_mps` (default `0` = legacy no colored velocity
  noise) and `datalink_track_velocity_colored_noise_tau_s` (default `1.0 s`; finite positive;
  only relevant when sigma is positive): optional zero-mean colored datalink/INS cue velocity
  noise with stationary per-axis variance `sigma^2` (units `(m/s)^2`) and correlation time `tau`.
  The process is a first-order autoregressive sequence with decay `a = exp(-dt/tau)` and gain
  `sqrt(1 - a^2)`: `V_t = a * V_{t-1} + gain * w_t`, where each component of `w_t` is drawn
  independently from `uniform(-sqrt(3)*sigma, +sqrt(3)*sigma)` (variance `sigma^2` per axis)
  using the same three-`NextUInt64` kernel as the white velocity noise. The first tick initializes
  `V_0` from the same uniform kernel with variance `sigma^2` via
  `DrawDatalinkTrackVelocityCorrelatedBias`; subsequent ticks call
  `TerminalLethality.AdvanceDatalinkTrackVelocityColoredNoise(previous, sigmaMps, tauS, dtS,
  ref rng)`, which forwards to the same variance-stationary AR(1) kernel as B63 and returns the
  zero vector without advancing the RNG at zero sigma (otherwise consuming three draws for its
  innovation). This gives mean zero, per-axis variance `sigma^2` and lag-m autocovariance
  `Cov(V_t, V_{t+m}) = sigma^2 * exp(-m*dt/tau)` per axis; because the innovations are bounded
  uniforms, the invariant marginal is an infinite convolution rather than a strictly bounded or
  Gaussian one, so only the first two moments are claimed as stationary. The colored velocity
  process is advanced at the start of **every** flyout tick in both `RunShot` and the evading
  `TryHit` loop immediately after any tick-top datalink colored position-noise advance, regardless
  of whether that tick guides on seeker or datalink and while the weapon remains in the loop. Its
  per-tick three-draw innovation (or first-tick initialization draw) therefore occurs after any
  shot-start correlated-bias draws and position colored draws at the tick top, and before that
  tick's branch-local seeker-position, seeker-velocity, position-cue and white-noise draws; a
  positive sigma consumes three RNG outputs per tick even on seeker-locked ticks. The current
  velocity-noise vector `V_t` is added to non-seeker cue velocity after the multiplicative velocity
  scale error, deterministic constant velocity bias and shot-start correlated velocity bias, and
  before white per-tick velocity noise; seeker-locked ticks do not apply it. Cue position,
  acceleration and deterministic/white velocity terms are unchanged by this noise. `RunShot` gains
  trailing optional `double datalinkTrackVelocityColoredNoiseSigmaMps = 0.0` and
  `double datalinkTrackVelocityColoredNoiseTauS = 1.0` after
  `seekerTrackVelocityCorrelatedBiasSigmaMps` (validates sigma finite nonnegative and tau finite
  positive; existing callers unchanged). Grid keys
  `datalink_track_velocity_colored_noise_sigma_mps` (finite `>= 0`) and
  `datalink_track_velocity_colored_noise_tau_s` (finite `> 0`) reject invalid values as
  `InvalidDataException`. With zero sigma no colored velocity state/draws exist and legacy is
  exact; even with a finite color time the mean over shots is zero. This models colored datalink
  cue velocity noise only (no higher-order/non-exponential correlation, seeker-side velocity
  colored noise, velocity random walk, decaying/oscillatory velocity error, loss/dropout or full
  cue-accuracy model).

- `seeker_track_velocity_colored_noise_sigma_mps` (default `0` = legacy no colored seeker
  velocity noise) and `seeker_track_velocity_colored_noise_tau_s` (default `1.0 s`; finite
  positive; only relevant when sigma is positive): optional zero-mean colored active-seeker track
  velocity noise with stationary per-axis variance `sigma^2` (units `(m/s)^2`) and correlation
  time `tau`. The process uses the same variance-stationary AR(1) kernel as B70 with decay
  `a = exp(-dt/tau)` and gain `sqrt(1 - a^2)`: `V_t = a * V_{t-1} + gain * w_t`, with per-axis
  innovations `w_t ~ uniform(-sqrt(3)*sigma, +sqrt(3)*sigma)` (variance `sigma^2`) via the same
  three-`NextUInt64` kernel. `TerminalLethality.AdvanceSeekerTrackVelocityColoredNoise(previous,
  sigmaMps, tauS, dtS, ref rng)` forwards to the datalink velocity colored kernel; zero sigma
  returns the zero vector without advancing the RNG, positive sigma consumes three draws for the
  innovation. Stationary first two moments per axis are mean zero, variance `sigma^2` and
  lag-m autocovariance `sigma^2 * exp(-m*dt/tau)`; the invariant marginal is an infinite
  convolution of bounded uniforms, not strictly bounded or Gaussian, so stationarity is claimed
  only for the first two moments. Unlike B70's datalink process, this process is advanced only
  on active-seeker ticks (`seekerTrack` true) in `RunShot` and the evading `TryHit` loop: on the
  first active tick of a seeker lock episode `V_0` is initialized from the same uniform kernel
  with variance `sigma^2` via `DrawSeekerTrackVelocityCorrelatedBias`; on subsequent active ticks
  it advances through the helper above; each active tick then adds the current `V_t` to seeker
  `trackVel` after the multiplicative seeker velocity scale error, deterministic seeker velocity
  bias and lazy B69 seeker velocity correlated bias, and before white seeker velocity noise.
  Leaving the active-seeker branch (a non-seeker/datalink cue tick) resets the colored state
  (`previous = 0`, `first = true`) in both `RunShot` and the evading `TryHit` loop, so a later
  lock reacquisition starts a fresh stationary initialization rather than continuing the old
  episode; datalink-only ticks neither advance nor apply this seeker velocity process. Therefore
  positive sigma without a finite acquisition gate never activates the seeker, consumes no RNG
  and reproduces legacy exactly. With coexisting random terms, each active-seeker tick consumes
  its three colored-velocity draws after tick-top datalink position/velocity colored draws, all
  active-seeker position draws (correlated position bias, colored position init/advance, white
  position noise), deterministic seeker velocity scale/bias, and any lazy first-tick B69
  correlated-velocity draw, and before white seeker velocity-noise draws. `RunShot` gains trailing
  optional `double seekerTrackVelocityColoredNoiseSigmaMps = 0.0` and
  `double seekerTrackVelocityColoredNoiseTauS = 1.0` after
  `datalinkTrackVelocityColoredNoiseTauS` (validates sigma finite nonnegative and tau finite
  positive; existing callers unchanged). Grid keys
  `seeker_track_velocity_colored_noise_sigma_mps` (finite `>= 0`) and
  `seeker_track_velocity_colored_noise_tau_s` (finite `> 0`) reject invalid values as
  `InvalidDataException`. This models first-order autoregressive exponentially correlated colored
  active-seeker track velocity noise only (no higher-order/non-exponential correlation, datalink
  velocity changes, B69 correlated-bias changes, velocity random walk, decaying/oscillatory
  velocity error, loss/dropout or full cue-accuracy model).

- `datalink_track_velocity_scale_error_cubic_per_s3` and
  `seeker_track_velocity_scale_error_cubic_per_s3` (default `0.0`, finite `>= 0`, units `1/s^3`):
  optional cubic-in-elapsed-flight-time coefficients added to the existing deterministic
  multiplicative velocity scale-error polynomial. For both tracks the factor is
  `(1 + scaleError + ratePerS * t + quadraticPerS2 * t^2 + cubicPerS3 * t^3)` with
  `t = max(0, elapsed flight time)`; the cubic velocity term is `cubicPerS3 * t^3`. The existing
  helpers `ApplyDatalinkTrackVelocityScaleError` and `ApplySeekerTrackVelocityScaleError` gain a
  trailing optional `double cubicPerS3 = 0.0` (existing callers unchanged) and apply the factor
  before additive velocity bias/noise, with no RNG use; zero coefficients preserve legacy exact.
  `RunShot` gains trailing optional `double datalinkTrackVelocityScaleErrorCubicPerS3 = 0.0`
  and `double seekerTrackVelocityScaleErrorCubicPerS3 = 0.0` after
  `seekerTrackVelocityColoredNoiseTauS`, validates finite nonnegative
  (`ArgumentOutOfRangeException`), and passes each to the corresponding branch and evading
  `TryHit` path. Datalink cubic applies only to non-seeker cue velocity; seeker cubic applies
  only on active-seeker ticks (positive seeker cubic without a finite acquisition gate never
  affects a tick, reproducing legacy). Grid validation rejects negative/non-finite coefficients
  as `InvalidDataException`. This adds only a deterministic nonnegative cubic growth term; it
  does not model shrinking/oscillatory/decaying/colored velocity-scale dynamics, quartic or
  higher-order powers, or geometry/range-dependent scaling.

- `datalink_track_velocity_scale_error_quartic_per_s4` and
  `seeker_track_velocity_scale_error_quartic_per_s4` (default `0.0`, finite `>= 0`, units `1/s^4`):
  optional quartic-in-elapsed-flight-time coefficients added to the deterministic multiplicative
  velocity scale-error polynomial. For both tracks the factor is
  `(1 + scaleError + ratePerS * t + quadraticPerS2 * t^2 + cubicPerS3 * t^3 + quarticPerS4 * t^4)`
  with `t = max(0, elapsed flight time)`, adding velocity term `quarticPerS4 * t^4`.
  `ApplyDatalinkTrackVelocityScaleError` and `ApplySeekerTrackVelocityScaleError` gain trailing
  optional `double quarticPerS4 = 0.0` after `cubicPerS3` (existing callers unchanged), applied
  before additive velocity bias/noise with no RNG use; zero coefficients preserve legacy exact.
  `RunShot` gains trailing optional `double datalinkTrackVelocityScaleErrorQuarticPerS4 = 0.0`
  and `double seekerTrackVelocityScaleErrorQuarticPerS4 = 0.0` after the cubic pair, validating
  finite nonnegative (`ArgumentOutOfRangeException`), and passes each to its branch in RunShot
  and evading TryHit. Datalink quartic applies only to non-seeker cue velocity; seeker quartic
  only on active-seeker ticks (without a finite acquisition gate the seeker never activates,
  so positive seeker quartic leaves legacy exact). Grid validation rejects negative/non-finite
  coefficients as `InvalidDataException`. This adds only deterministic nonnegative quartic
  growth; it does not model shrinking/oscillatory/decaying/colored scaling, quintic or
  higher-order powers, or geometry/range-dependent scaling.

- `datalink_track_velocity_bias_decay_per_s` and `seeker_track_velocity_bias_decay_per_s`
  (default `0.0`, finite `>= 0`, units `1/s`): optional exponential decay rates for the existing
  deterministic constant world-frame additive velocity biases `datalink_track_velocity_bias_mps`
  and `seeker_track_velocity_bias_mps`. The deterministic bias contribution becomes
  `biasMps * exp(-decayPerS * t)` with `t = max(0, elapsed flight time)`; it does not scale or
  rotate the underlying track velocity and does not affect the separately added correlated or
  colored velocity biases/noise. `ApplyDatalinkTrackVelocityBiasWithDecay` and
  `ApplySeekerTrackVelocityBiasWithDecay` (no RNG) delegate zero decay exactly to the existing
  constant-bias helpers and otherwise add the exponentially attenuated vector (underflow to
  zero leaves track velocity unchanged; zero bias remains exact no-op). `RunShot` gains trailing
  optional `double datalinkTrackVelocityBiasDecayPerS = 0.0` and
  `double seekerTrackVelocityBiasDecayPerS = 0.0` after the quartic pair, validates finite
  nonnegative (`ArgumentOutOfRangeException`), and replaces only the deterministic additive
  bias call in each RunShot branch with its decaying helper at elapsed weapon flight time;
  correlated and colored velocity terms remain on the constant-bias helper. Evading `TryHit`
  likewise applies decay only to the deterministic grid velocity bias in each branch. Grid
  validation rejects negative/non-finite decay rates as `InvalidDataException`. Datalink decay
  affects only non-seeker cue ticks; seeker decay only active-seeker ticks (positive seeker
  decay/bias without a finite acquisition gate never affects ticks and preserves legacy).
  This models only monotone exponential decay of deterministic additive velocity biases; it does
  not model oscillation, growth, decay/gating of correlated or colored stochastic error
  components, position biases, or scale-error terms.

- `datalink_track_velocity_bias_oscillation_rad_per_s` and
  `seeker_track_velocity_bias_oscillation_rad_per_s` (default `0.0`, finite `>= 0`, units
  `rad/s`): optional angular frequency of sinusoidal modulation for the same deterministic
  world-frame additive velocity bias vectors as B74. The deterministic contribution becomes
  `biasMps * exp(-decayPerS * t) * cos(oscillationRadPerS * t)` with
  `t = max(0, elapsed flight time)` (the cosine factor is `1` at `t=0` and decay `0` leaves no
  damping). This alternates sign/magnitude along the fixed authored world-frame bias vector;
  it does not rotate the vector, scale/rotate underlying track velocity, or modulate
  correlated/colored stochastic terms. B74's `ApplyDatalinkTrackVelocityBiasWithDecay` and
  `ApplySeekerTrackVelocityBiasWithDecay` gain trailing optional
  `double oscillationRadPerS = 0.0`; zero decay and zero angular frequency delegate exactly to
  the existing constant-bias helper (B74 callers unchanged), underflow or zero cosine leaves
  velocity unchanged, zero bias remains exact no-op, and no RNG is used. `RunShot` gains
  trailing optional `double datalinkTrackVelocityBiasOscillationRadPerS = 0.0` and
  `double seekerTrackVelocityBiasOscillationRadPerS = 0.0` after the decay pair, validates
  finite nonnegative (`ArgumentOutOfRangeException`), and passes each to the corresponding
  branch's decaying/modulating deterministic bias helper at elapsed weapon flight time.
  Evading `TryHit` mirrors both branches for deterministic grid biases. Grid validation rejects
  negative/non-finite angular frequencies as `InvalidDataException`. Datalink oscillation
  affects only non-seeker cue ticks; seeker oscillation only active-seeker ticks (positive
  seeker oscillation/bias without a finite acquisition gate never affects ticks and preserves
  legacy). This models only scalar cosinusoidal (optionally exponentially damped) modulation
  of deterministic additive velocity biases along a fixed world vector; it does not model
  vector rotation/precession, scale-error or multiplicative oscillation, nonlinear
  chirp/frequency modulation, or decay/oscillation of correlated/colored stochastic error.

- `datalink_track_velocity_bias_oscillation_phase_rad` and
  `seeker_track_velocity_bias_oscillation_phase_rad` (default `0.0`, finite radians, any sign):
  optional phase offsets in the B75 scalar deterministic additive world-frame velocity bias
  modulation. The deterministic contribution becomes
  `biasMps * exp(-decayPerS * t) * cos(oscillationRadPerS * t + phaseRad)` with
  `t = max(0, elapsed flight time)`. Phase shifts the cycle (for example `pi/2` gives a
  sine-like start and `pi` reverses the initial bias); at zero angular frequency a nonzero phase
  is simply the constant cosine of that phase applied to the bias, while the default zero phase
  preserves B75 exactly. It still modulates only the fixed authored world-frame additive bias
  vector: underlying track velocity is not scaled or rotated, the vector is not rotated or
  precessed, and correlated/colored/stochastic terms and scale-error coefficients are
  unaffected. B74's `ApplyDatalinkTrackVelocityBiasWithDecay` and
  `ApplySeekerTrackVelocityBiasWithDecay` gain trailing optional `double phaseRad = 0.0` after
  `oscillationRadPerS`; decay zero, angular frequency zero and phase zero delegate exactly to
  the constant-bias helper (existing callers unchanged), zero bias remains exact no-op, and no
  RNG is used. `RunShot` gains trailing optional
  `double datalinkTrackVelocityBiasOscillationPhaseRad = 0.0` and
  `double seekerTrackVelocityBiasOscillationPhaseRad = 0.0` after the angular-frequency pair,
  validates finite (negative phases are valid; NaN/Infinity throw `ArgumentOutOfRangeException`),
  and forwards each branch's phase to its deterministic bias helper at elapsed weapon flight
  time. Evading `TryHit` mirrors the phase in both branches. Grid validation rejects non-finite
  phases as `InvalidDataException`; negative finite phases are accepted. Datalink phase affects
  only non-seeker cue ticks; seeker phase only active-seeker ticks (positive seeker phase/bias
  without a finite acquisition gate never affects ticks and preserves legacy). This models
  only a constant phase offset in scalar cosinusoidal (optionally exponentially damped)
  deterministic additive-bias modulation along a fixed world vector; it does not model
  time-varying phase, chirp/nonlinear frequency modulation, vector rotation/precession,
  multiplicative/scale-error or stochastic oscillation, or further decay/oscillation terms.

- B77 `datalink_track_velocity_scale_error_oscillation_amplitude`,
  `datalink_track_velocity_scale_error_oscillation_rad_per_s`,
  `seeker_track_velocity_scale_error_oscillation_amplitude` and
  `seeker_track_velocity_scale_error_oscillation_rad_per_s` (defaults `0.0`; amplitude
  dimensionless finite in `[0,1]`, angular frequency finite `>=0 rad/s`): optional bounded
  deterministic oscillatory multiplicative velocity scale error for each track's deterministic
  track-velocity vector. The existing B56–B73 polynomial factor is multiplied by the
  nonnegative oscillatory factor `1 + amplitude * sin(oscillationRadPerS * t)` with
  `t=max(0, elapsed flight time)`. Total deterministic velocity scale factor becomes
  `((1 + scaleError) + rate*t + quadratic*t^2 + cubic*t^3 + quartic*t^4) * (1 + amplitude*sin(omega*t))`.
  Amplitude `0` or angular frequency `0` (with `t>=0`, `sin(0)=0`) leaves the track velocity
  exactly unchanged; `t=0` always has unit oscillatory factor. Amplitude in `[0,1]` bounds the
  oscillatory factor `(1 + amplitude*sin(omega*t))` to `[0,2]`, which never reverses the
  velocity vector, and unit amplitude at `sin=-1` can zero it. The polynomial factor keeps its
  existing behavior and is not bounded above when its coefficients are large positive; the
  total multiplicative factor is their product and can therefore exceed 2 in magnitude. The
  oscillatory factor scales the track velocity along its current direction like the existing
  polynomial scale factor (a multiplicative error), unlike B74–B76 which add a bias vector.
  Existing `ApplyDatalinkTrackVelocityScaleError`/`ApplySeekerTrackVelocityScaleError` gain
  trailing optional `double oscillationAmplitude=0.0, double oscillationRadPerS=0.0` after the
  quartic coefficient, multiply the polynomial factor by this oscillatory factor, and return
  early when both oscillatory term and polynomial terms are zero; no RNG is used. A zero
  amplitude or zero frequency is unconditionally inert. For nonzero amplitude and frequency,
  the dimensionless phase product `oscillationRadPerS * elapsed` is computed; if that finite-
  input product overflows to infinity, the oscillation term is defined as zero (oscillatory
  factor one) rather than propagating `sin(infinity)=NaN`, leaving any polynomial factor
  intact and the oscillatory factor within `[0,2]`. Existing polynomial callers retain
  default zeros. `RunShot` gains trailing optional
  `double datalinkTrackVelocityScaleErrorOscillationAmplitude=0.0`,
  `double seekerTrackVelocityScaleErrorOscillationAmplitude=0.0`,
  `double datalinkTrackVelocityScaleErrorOscillationRadPerS=0.0`,
  `double seekerTrackVelocityScaleErrorOscillationRadPerS=0.0` after the bias-phase pair;
  amplitudes must be finite in `[0,1]` and frequencies finite `>=0`, else
  `ArgumentOutOfRangeException`. Deterministic polynomial/oscillatory scaling is applied to
  the track velocity before the existing deterministic additive bias/decay/phase and colored
  noise terms in RunShot and evading TryHit; correlated/colored/white stochastic terms are not
  oscillated and unrelated tracks/legacy grids unchanged. Config parsing validates the same
  ranges, wraps failures as `InvalidDataException`, and evading TryHit passes the same per-track
  amplitude/frequency. Models only deterministic sine multiplicative scaling of the whole
  polynomial scale factor at a single constant frequency/constant amplitude, not shrinking/
  negative factor (bounded nonnegative), amplitude modulation, time-varying phase/chirp, vector
  rotation, geometry/direction/range-dependent scaling, per-component scale errors,
  colored/stochastic/AR scaling or stochastic decay/oscillation. A zero frequency is inert even
  with nonzero amplitude; use the existing polynomial terms for nonoscillatory scale offset.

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

- B47 datalink track noise verification: legacy `DatalinkTrackNoiseM == 0`; direct
  `ApplyDatalinkTrackNoise` assertions: zero sigma leaves cue exactly unchanged and a same-seed
  RNG still yields the same next draw as an untouched reference (no RNG advance); sigma `50 m`
  from identical seeds yields identical noisy cues, differs from the clean cue, and each axis
  offset is bounded by `sqrt(3)*50 m`; baked `datalink_track_noise_m: 50.0` produces
  byte-identical packs on two bakes and changes the head-on DLZ bracket versus the noiseless cue;
  invalid `datalink_track_noise_m: -1.0` is rejected. Lead gate: format pass; Release 0w/0e;
  focused test pass; full standard 518/514/0/4; SIM_INVARIANTS 520/516/0/4; config hash
  `0xf2e7be50c99d562e` unchanged; Pk digest `0xae489b757e6733c4` unchanged alloc/timing PASS
  1010.1 ms; benchmark on mean 1.228 ms, p50 1.112, p99 2.135, max 12.175, alloc 15,144 B; off
  0.157/0.173/0.196, alloc 4,640 B, gen0=0.

- B48 active-seeker track noise verification: legacy `SeekerTrackNoiseM == 0`; a grid with
  `seeker_track_noise_m: 50.0` but no finite acquisition range produces head-on `RMaxM`/`RNeM`
  exactly equal to legacy (seeker never activates, noise unused); `seeker_acquisition_range_m:
  1500.0` plus `seeker_track_noise_m: 50.0` changes the head-on DLZ bracket versus legacy
  (active-seeker ticks perturbed inside the basket); invalid `seeker_track_noise_m: -0.5` is
  rejected. Lead gate: format pass; Release 0w/0e; focused test pass; full standard 518/514/0/4;
  SIM_INVARIANTS 520/516/0/4; config hash `0xf2e7be50c99d562e` unchanged; Pk digest
  `0xae489b757e6733c4` unchanged alloc/timing PASS 838.9 ms; benchmark on mean 1.114 ms, p50
  1.050, p99 1.824, max 8.315, alloc 15,144 B; off 0.133/0.127/0.200, alloc 4,640 B, gen0=0.

- B49 datalink track bias verification: legacy `DatalinkTrackBiasM == default`; direct
  `ApplyDatalinkTrackBias` adds `(80,-15,4)` to cue `(1000,2000,5000)` giving `(1080,1985,5004)`
  and zero vector is an exact no-op; baked `datalink_track_bias_m: [0,0,0]` reproduces legacy
  head-on `RMaxM`/`RNeM` exactly; `[80,-15,4]` changes the head-on DLZ bracket versus legacy;
  malformed `[1.0,2.0]` and non-finite `[1.0,NaN,0.0]` are rejected as `InvalidDataException`.
  Lead gate: format pass; Release 0w/0e; focused test pass; full standard 518/514/0/4;
  SIM_INVARIANTS 520/516/0/4; config hash `0xf2e7be50c99d562e` unchanged; Pk digest
  `0xae489b757e6733c4` unchanged alloc/timing PASS 871.0 ms; benchmark on mean 1.127 ms, p50
  1.040, p99 1.845, max 8.965, alloc 15,144 B; off 0.138/0.127/0.217, alloc 4,640 B, gen0=0.

- B50 datalink track bias drift verification: legacy `DatalinkTrackBiasRateMps == default`;
  direct `ApplyDatalinkTrackBiasDrift((1000,2000,5000),(20,-10,2),2.5) == (1050,1975,5005)`; zero
  drift and zero elapsed time are exact no-ops; baked `datalink_track_bias_rate_mps: [0,0,0]`
  reproduces legacy head-on `RMaxM`/`RNeM` exactly; `[20,-5,2]` changes the head-on DLZ bracket
  versus legacy; malformed `[1.0,2.0]` and `[1.0,Infinity,0.0]` are rejected as
  `InvalidDataException`. Lead gate: format pass; Release 0w/0e; focused test pass; full standard
  518/514/0/4; SIM_INVARIANTS 520/516/0/4; config hash `0xf2e7be50c99d562e` unchanged; Pk digest
  `0xae489b757e6733c4` unchanged alloc/timing PASS 826.8 ms; benchmark on mean 1.095 ms, p50
  1.023, p99 1.860, max 8.966, alloc 15,144 B; off 0.143/0.129/0.198, alloc 4,640 B, gen0=0.

- B51 active-seeker track bias verification: legacy `SeekerTrackBiasM == default`; direct
  `ApplySeekerTrackBias((1000,2000,5000),(60,-20,5)) == (1060,1980,5005)` and zero vector is an
  exact no-op; baked `seeker_track_bias_m: [60,-20,5]` without a finite acquisition gate reproduces
  legacy head-on `RMaxM`/`RNeM` exactly (seeker never activates); `seeker_acquisition_range_m:
  1500.0` plus `seeker_track_bias_m: [60,-20,5]` changes the head-on DLZ bracket versus legacy;
  malformed `[1.0,2.0]` and `[NaN,0.0,0.0]` are rejected as `InvalidDataException`. Lead gate:
  format pass; Release 0w/0e; focused test pass; full standard 518/514/0/4; SIM_INVARIANTS
  520/516/0/4; config hash `0xf2e7be50c99d562e` unchanged; Pk digest `0xae489b757e6733c4`
  unchanged alloc/timing PASS 815.2 ms; benchmark on mean 1.246 ms, p50 1.154, p99 1.860, max
  10.143, alloc 15,144 B; off 0.165/0.175/0.228, alloc 4,640 B, gen0=0.

- B52 datalink velocity bias verification: legacy `DatalinkTrackVelocityBiasMps == default`;
  direct `ApplyDatalinkTrackVelocityBias((210,0,0),(30,-10,5)) == (240,-10,5)` and zero vector is
  an exact no-op; baked `datalink_track_velocity_bias_mps: [0,0,0]` reproduces legacy head-on
  `RMaxM`/`RNeM` exactly; `[30,-10,5]` changes the head-on DLZ bracket versus legacy; malformed
  `[1.0,2.0]` and `[Infinity,0.0,0.0]` are rejected as `InvalidDataException`. Lead gate: format
  pass; Release 0w/0e; focused test pass; full standard 518/514/0/4; SIM_INVARIANTS 520/516/0/4;
  config hash `0xf2e7be50c99d562e` unchanged; Pk digest `0xae489b757e6733c4` unchanged
  alloc/timing PASS 954.6 ms; benchmark on mean 1.038 ms, p50 0.992, p99 1.311, max 8.181, alloc
  15,144 B; off 0.132/0.126/0.196, alloc 4,640 B, gen0=0.

- B53 active-seeker velocity bias verification: legacy `SeekerTrackVelocityBiasMps == default`;
  direct `ApplySeekerTrackVelocityBias((30,40,0),(20,-8,2)) == (50,32,2)` and zero vector is an
  exact no-op; baked `seeker_track_velocity_bias_mps: [20,-8,2]` without a finite acquisition gate
  reproduces legacy head-on `RMaxM`/`RNeM` exactly (seeker never activates);
  `seeker_acquisition_range_m: 1500.0` plus `seeker_track_velocity_bias_mps: [20,-8,2]` changes
  the head-on DLZ bracket versus legacy; malformed `[1.0,2.0]` and non-finite
  `[0.0,Infinity,0.0]` are rejected as `InvalidDataException`. Lead gate: format pass; Release
  0w/0e; focused test pass; full standard 518/514/0/4; SIM_INVARIANTS 520/516/0/4; config hash
  `0xf2e7be50c99d562e` unchanged; Pk digest `0xae489b757e6733c4` unchanged alloc/timing PASS
  841.5 ms; benchmark on mean 1.092 ms, p50 1.023, p99 1.796, max 8.295, alloc 15,144 B; off
  0.134/0.128/0.204, alloc 4,640 B, gen0=0. Review #893 APPROVED, findings none (report `7e73c31`,
  outcome894/res895); B53 closed as verified partial slice for #29.

- B54 datalink velocity noise verification: legacy `DatalinkTrackVelocityNoiseMps == 0`; direct
  `ApplyDatalinkTrackVelocityNoise` zero sigma leaves cue velocity exactly unchanged and a
  same-seed RNG still yields the same next draw as an untouched reference (no RNG advance); sigma
  `25 m/s` from identical seeds yields identical noisy cue velocities, differs from the clean
  cue velocity, each axis offset is bounded by `sqrt(3)*25 m/s`, and the RNG state after the
  helper matches a reference advanced exactly three draws; baked
  `datalink_track_velocity_noise_mps: 0.0` reproduces legacy head-on `RMaxM`/`RNeM` exactly;
  baked `datalink_track_velocity_noise_mps: 25.0` produces byte-identical packs on two bakes and
  changes the head-on DLZ bracket versus the noiseless cue velocity; invalid `-1.0` and
  `Infinity` are rejected as `InvalidDataException`. Lead gate: format pass; Release 0w/0e;
  focused test pass; full standard 518/514/0/4; SIM_INVARIANTS 520/516/0/4; config hash
  `0xf2e7be50c99d562e` unchanged; Pk digest `0xae489b757e6733c4` unchanged alloc/timing PASS
  933.4 ms; benchmark on mean 1.068 ms, p50 1.030, p99 1.486, max 8.054, alloc 15,144 B; off
  0.132/0.127/0.197, max 0.238, alloc 4,640 B, gen0=0. Review #897 APPROVED, findings none (report
  `b361e72`, outcome898/res899); B54 closed as verified partial slice for #29.

- B55 active-seeker velocity noise verification: legacy `SeekerTrackVelocityNoiseMps == 0`;
  direct `ApplySeekerTrackVelocityNoise` zero sigma leaves seeker velocity `(30,40,0)` exactly
  unchanged and a same-seed RNG still yields the same next draw as an untouched reference (no
  RNG advance); sigma `25 m/s` from identical seeds yields identical noisy seeker velocities,
  differs from the clean velocity, each axis offset is bounded by `sqrt(3)*25 m/s`, and the RNG
  state after the helper matches a reference advanced exactly three draws; baked
  `seeker_track_velocity_noise_mps: 25.0` without a finite acquisition gate reproduces legacy
  head-on `RMaxM`/`RNeM` exactly (seeker never activates); `seeker_acquisition_range_m: 1500.0`
  plus `seeker_track_velocity_noise_mps: 25.0` produces byte-identical packs on two bakes and
  changes the head-on DLZ bracket versus legacy; invalid `-1.0` and `Infinity` are rejected as
  `InvalidDataException`. Lead gate: format pass; Release 0w/0e; focused test pass; full standard
  518/514/0/4; SIM_INVARIANTS 520/516/0/4; config hash `0xf2e7be50c99d562e` unchanged; Pk
  digest `0xae489b757e6733c4` unchanged alloc/timing PASS 829.8 ms; benchmark on mean 1.041 ms,
  p50 0.998, p99 1.365, max 8.603, alloc 15,144 B; off 0.135/0.128/0.214, max 0.691, alloc
  4,640 B, gen0=0. Review #901 APPROVED, findings none (report `1d9c87b`, outcome902/res903);
  B55 closed as verified partial slice for #29.

- B56 datalink cue velocity scale-error verification: legacy `DatalinkTrackVelocityScaleError
  == 0`; direct `ApplyDatalinkTrackVelocityScaleError((210,40,0), 0.2) == (252,48,0)`, zero error
  is an exact no-op, negative error `-0.5` yields `(105,20,0)`, and scaling then adding velocity
  bias `(30,-10,5)` yields `(282,38,5)` confirming the bias is applied after the multiplicative
  factor; baked `datalink_track_velocity_scale_error: 0.0` reproduces legacy head-on
  `RMaxM`/`RNeM` exactly; baked `datalink_track_velocity_scale_error: 0.25` (factor `1.25`)
  changes the head-on DLZ bracket versus legacy; invalid `-1.0` and `Infinity` are rejected as
  `InvalidDataException`. Lead gate: format pass; Release 0w/0e; focused test pass; full standard
  518/514/0/4; SIM_INVARIANTS 520/516/0/4; config hash `0xf2e7be50c99d562e` unchanged; Pk
  digest `0xae489b757e6733c4` unchanged alloc/timing PASS 853.3 ms; benchmark on mean 1.087 ms,
  p50 1.032, p99 1.822, max 8.448, alloc 17,008 B; off 0.133/0.127/0.207, max 0.479, alloc
  3,712 B, gen0=0. Review #905 APPROVED, findings none (report `57f2933`, outcome906/res907);
  B56 closed as verified partial slice for #29.

- B57 active-seeker velocity scale-error verification: legacy `SeekerTrackVelocityScaleError
  == 0`; direct `ApplySeekerTrackVelocityScaleError((30,40,0), 0.2) == (36,48,0)`, zero error
  is an exact no-op, negative error `-0.5` yields `(15,20,0)`, and scaling then adding seeker
  velocity bias `(20,-8,2)` yields `(56,40,2)` confirming the bias is applied after the
  multiplicative factor; baked `seeker_track_velocity_scale_error: 0.25` without a finite
  acquisition gate reproduces legacy head-on `RMaxM`/`RNeM` exactly (seeker never activates);
  `seeker_acquisition_range_m: 1500.0` plus `seeker_track_velocity_scale_error: 0.25` changes
  the head-on DLZ bracket versus legacy; invalid `-1.0` and `Infinity` are rejected as
  `InvalidDataException`. Lead gate: format pass; Release 0w/0e; focused test pass; full standard
  518/514/0/4; SIM_INVARIANTS 520/516/0/4; config hash `0xf2e7be50c99d562e` unchanged; Pk
  digest `0xae489b757e6733c4` unchanged alloc/timing PASS 838.2 ms; benchmark on mean 1.083 ms,
  p50 1.030, p99 1.769, max 7.864, alloc 17,736 B; off 0.132/0.127/0.195, max 0.580, alloc
  4,640 B, gen0=0. Review #908 APPROVED, findings none (report `952870f`, outcome909/res910);
  B57 closed as verified partial slice for #29.

- B58 datalink cue velocity scale-error growth-rate verification: legacy
  `DatalinkTrackVelocityScaleErrorRatePerS == 0`; direct rate-only
  `ApplyDatalinkTrackVelocityScaleError((210,40,0), 0.0, 0.05, 10.0) == (315,60,0)` (factor
  `1.5`); combined constant error `0.2` + rate `0.04/s` at `5 s` gives factor `1.4` and
  `(294,56,0)`; zero elapsed and negative elapsed are exact no-ops for the rate term; rate-based
  scaling then adding cue velocity bias `(30,-10,5)` yields `(324,46,5)` confirming bias is
  applied after the multiplicative factor; baked `datalink_track_velocity_scale_error_rate_per_s:
  0.0` reproduces legacy head-on `RMaxM`/`RNeM` exactly; baked rate `0.1/s` (constant error
  default `0`) changes the head-on DLZ bracket versus legacy; invalid `-0.01` and `Infinity` are
  rejected as `InvalidDataException`. Lead gate: format pass; Release 0w/0e; focused test pass;
  full standard 518/514/0/4; SIM_INVARIANTS 520/516/0/4; config hash `0xf2e7be50c99d562e`
  unchanged; Pk digest `0xae489b757e6733c4` unchanged alloc/timing PASS 989.4 ms; benchmark on
  mean 1.378 ms, p50 1.317, p99 2.236, max 10.237, alloc 15,144 B; off 0.169/0.174/0.221, max
  0.462, alloc 4,640 B, gen0=0. Review #911 APPROVED, findings none (report `15088e6`, outcome912/res913);
  B58 closed as verified partial slice for #29.

- B59 active-seeker velocity scale-error growth-rate verification: legacy
  `SeekerTrackVelocityScaleErrorRatePerS == 0`; direct rate-only
  `ApplySeekerTrackVelocityScaleError((30,40,0), 0.0, 0.05, 10.0) == (45,60,0)` (factor `1.5`);
  combined constant error `0.2` + rate `0.04/s` at `5 s` gives factor `1.4` and `(42,56,0)`;
  zero elapsed and negative elapsed are exact no-ops for the rate term; rate-based scaling then
  adding seeker velocity bias `(20,-8,2)` yields `(62,48,2)` confirming bias is applied after
  the multiplicative factor; baked `seeker_track_velocity_scale_error_rate_per_s: 0.1` without a
  finite acquisition gate reproduces legacy head-on `RMaxM`/`RNeM` exactly (seeker never
  activates); `seeker_acquisition_range_m: 1500.0` plus
  `seeker_track_velocity_scale_error_rate_per_s: 0.1` changes the head-on DLZ bracket versus
  legacy; invalid `-0.01` and `Infinity` are rejected as `InvalidDataException`. Lead gate:
  format pass; Release 0w/0e; focused test pass; full standard 518/514/0/4; SIM_INVARIANTS
  520/516/0/4; config hash `0xf2e7be50c99d562e` unchanged; Pk digest `0xae489b757e6733c4`
  unchanged alloc/timing PASS 842.2 ms; benchmark on mean 1.098 ms, p50 1.020, p99 1.817, max
  8.178, alloc 22,600 B; off 0.137/0.127/0.200, max 0.249, alloc 10,208 B, gen0=0. Review #914
  APPROVED, findings none (report `504f923`, outcome915/res916); B59 closed as verified partial
  slice for #29.

- B60 datalink cue velocity quadratic scale-error verification: legacy
  `DatalinkTrackVelocityScaleErrorQuadraticPerS2 == 0`; direct quadratic-only
  `ApplyDatalinkTrackVelocityScaleError((210,40,0), 0.0, 0.0, 8.0, 0.03125) == (630,120,0)`
  (factor `3.0`); combined constant error `0.25` + rate `0.125/s` + quadratic `0.03125/s^2` at
  `4 s` gives factor `2.25` and `(472.5,90,0)`; zero elapsed and negative elapsed are exact
  no-ops for both time-varying terms; quadratic-based scaling then adding cue velocity bias
  `(30,-10,5)` yields `(502.5,80,5)` confirming bias is applied after the multiplicative
  factor; baked `datalink_track_velocity_scale_error_quadratic_per_s2: 0.0` reproduces legacy
  head-on `RMaxM`/`RNeM` exactly; baked quadratic `0.03125/s^2` (constant error and rate default
  `0`) changes the head-on DLZ bracket versus legacy; invalid `-0.01` and `Infinity` are
  rejected as `InvalidDataException`. Lead gate: format pass; Release 0w/0e; focused test pass;
  full standard 518/514/0/4; SIM_INVARIANTS 520/516/0/4; config hash `0xf2e7be50c99d562e`
  unchanged; Pk digest `0xae489b757e6733c4` unchanged alloc/timing PASS 820.4 ms; benchmark on
  mean 1.049 ms, p50 1.011, p99 1.469, max 8.196, alloc 15,144 B; off 0.129/0.126/0.189, max
  0.313, alloc 4,640 B, gen0=0. Review #917 APPROVED, findings none (report `9c14b43`,
  outcome918/res919); B60 closed as verified partial slice for #29.

- B61 active-seeker velocity quadratic scale-error verification: legacy
  `SeekerTrackVelocityScaleErrorQuadraticPerS2 == 0`; direct quadratic-only
  `ApplySeekerTrackVelocityScaleError((30,40,0), 0.0, 0.0, 8.0, 0.03125) == (90,120,0)`
  (factor `3.0`); combined constant error `0.25` + rate `0.125/s` + quadratic `0.03125/s^2` at
  `4 s` gives factor `2.25` and `(67.5,90,0)`; zero elapsed and negative elapsed are exact
  no-ops for both time-varying terms; quadratic-based scaling then adding seeker velocity bias
  `(20,-8,2)` yields `(87.5,82,2)` confirming bias is applied after the multiplicative factor;
  baked `seeker_track_velocity_scale_error_quadratic_per_s2: 0.03125` without a finite
  acquisition gate reproduces legacy head-on `RMaxM`/`RNeM` exactly (seeker never activates);
  `seeker_acquisition_range_m: 1500.0` plus quadratic `0.03125/s^2` changes the head-on DLZ
  bracket versus legacy; invalid `-0.01` and `Infinity` are rejected as `InvalidDataException`.
  Lead gate: format pass; Release 0w/0e; focused test pass; full standard 518/514/0/4;
  SIM_INVARIANTS 520/516/0/4; config hash `0xf2e7be50c99d562e` unchanged; Pk digest
  `0xae489b757e6733c4` unchanged alloc/timing PASS 861.6 ms; benchmark on mean 1.116 ms, p50
  1.042, p99 1.882, max 8.273, alloc 15,144 B; off 0.135/0.129/0.198, max 0.584, alloc 4,640 B,
  gen0=0. Review #920 APPROVED, findings none (report `b3d6407`, outcome921/res922); B61 closed
  as verified partial slice for #29.

- B62 shot-correlated datalink position-bias verification: legacy
  `DatalinkTrackCorrelatedBiasSigmaM == 0`; direct `DrawDatalinkTrackCorrelatedBias` returns the
  zero vector at sigma `0` and leaves a same-seed RNG reference's next draw unchanged;
  sigma `50 m` from identical seeds yields identical bias vectors, a nonzero vector, each axis
  offset bounded by `sqrt(3)*50 m`, and an RNG state matching a reference advanced exactly three
  draws; baked `datalink_track_correlated_bias_sigma_m: 0.0` reproduces legacy head-on
  `RMaxM`/`RNeM` exactly; baked correlated sigma `50.0` produces byte-identical packs on two
  bakes and changes the head-on DLZ bracket versus legacy; invalid `-1.0` and `Infinity` are
  rejected as `InvalidDataException`. Lead gate: format pass; Release 0w/0e; focused test pass;
  full standard 518/514/0/4; SIM_INVARIANTS 520/516/0/4; config hash `0xf2e7be50c99d562e`
  unchanged; Pk digest `0xae489b757e6733c4` unchanged alloc/timing PASS 840.7 ms; benchmark on
  mean 1.099 ms, p50 1.033, p99 1.845, max 8.114, alloc 15,144 B; off 0.133/0.126/0.204, max
  0.210, alloc 4,640 B, gen0=0. Review #923 APPROVED, findings none (report `36536f0`, outcome924/res925);
  B62 closed as verified partial slice for #29.

- B63 colored datalink position-noise verification: legacy
  `DatalinkTrackColoredNoiseSigmaM == 0` and `DatalinkTrackColoredNoiseTauS == 1.0`; direct
  zero-sigma `AdvanceDatalinkTrackColoredNoise` returns the zero vector and leaves a same-seed
  RNG reference's next draw unchanged; one positive-sigma advance from `(10,20,30)` differs from
  its predecessor, stays within `sqrt(3)*25 m` per axis for sigma `25 m`, and its RNG state
  matches a reference advanced exactly three draws; huge `tau = 1e9 s` preserves `(10,0,0)`
  within `1e-3 m`, while tiny `tau = 1e-9 s` discards a previous `(1000,-1000,1000)` state and
  stays within `sqrt(3)*25 m` (a fresh innovation); two same-seed sigma `50 m`, `tau = 0.5 s`,
  `dt = 1/120 s` trajectories from the same uniform initialization are bit-identical over `4096`
  ticks, change over time, and their mean-square per axis lies within `[0.5, 1.6] * 50^2 m^2`
  (stationary variance calibration); baked `datalink_track_colored_noise_sigma_m: 0.0`
  reproduces legacy head-on `RMaxM`/`RNeM` exactly; baked colored sigma `50.0`, tau `0.5`
  produces byte-identical packs on two bakes and changes the head-on DLZ bracket versus legacy;
  invalid sigma `-1.0`/`Infinity` and tau `0.0`/`-0.1`/`Infinity` are rejected as
  `InvalidDataException`. Lead gate: format pass; Release 0w/0e; focused test pass; full standard
  518/514/0/4; SIM_INVARIANTS 520/516/0/4; config hash `0xf2e7be50c99d562e` unchanged; Pk digest
  `0xae489b757e6733c4` unchanged alloc/timing PASS 839.1 ms; benchmark on mean 1.107 ms, p50
  1.045, p99 1.806, max 8.142, alloc 17,008 B; off 0.131/0.127/0.198, max 0.236, alloc 3,712 B,
  gen0=0. Review #926 APPROVED, findings none (report `8a1bc5c`, outcome927/res928); B63 closed
  as verified partial slice for #29.

- B64 active-seeker colored position-noise verification: legacy
  `SeekerTrackColoredNoiseSigmaM == 0` and `SeekerTrackColoredNoiseTauS == 1.0`; direct
  zero-sigma `AdvanceSeekerTrackColoredNoise` returns the zero vector and leaves a same-seed RNG
  reference's next draw unchanged; one positive-sigma advance from `(10,20,30)` differs from its
  predecessor, stays within `sqrt(3)*25 m` per axis for sigma `25 m`, and its RNG state matches a
  reference advanced exactly three draws; two same-seed sigma `50 m`, `tau = 0.5 s`,
  `dt = 1/120 s` trajectories from the same uniform initialization are bit-identical over `64`
  advances and change over time; baked `seeker_track_colored_noise_sigma_m: 50.0`, tau `0.5`
  **without** a finite acquisition gate reproduces legacy head-on `RMaxM`/`RNeM` exactly
  (seeker never activates, so the colored process is never initialized/drawn and consumes no
  RNG); `seeker_acquisition_range_m: 1500.0` plus seeker colored sigma `50.0`, tau `0.5`
  produces byte-identical packs on two bakes and changes the head-on DLZ bracket versus legacy;
  invalid sigma `-1.0`/`Infinity` and tau `0.0`/`-0.1`/`Infinity` are rejected as
  `InvalidDataException`. Lead gate: format pass; Release 0w/0e; focused test pass; full standard
  518/514/0/4; SIM_INVARIANTS 520/516/0/4; config hash `0xf2e7be50c99d562e` unchanged; Pk digest
  `0xae489b757e6733c4` unchanged alloc/timing PASS 836.7 ms; benchmark on mean 1.121 ms, p50
  1.071, p99 1.741, max 8.340, alloc 16,632 B; off 0.135/0.128/0.211, max 0.329, alloc 4,640 B,
  gen0=0. Review #929 APPROVED, findings none (report `67d5f45`, outcome933/res934); B64 closed
  as verified partial slice for #29.

- B65 shot-correlated active-seeker position-bias verification: legacy
  `SeekerTrackCorrelatedBiasSigmaM == 0`; direct zero-sigma `DrawSeekerTrackCorrelatedBias`
  returns the zero vector and leaves a same-seed RNG reference's next draw unchanged; same-seed
  positive-sigma sigma `50 m` draws are equal, nonzero and each axis is bounded by
  `sqrt(3)*50 m`, and the RNG state matches a reference advanced exactly three draws; baked
  `seeker_track_correlated_bias_sigma_m: 50.0` **without** a finite acquisition gate reproduces
  legacy head-on `RMaxM`/`RNeM` exactly (seeker never activates, so no bias is drawn and no RNG
  is consumed); `seeker_acquisition_range_m: 1500.0` plus seeker correlated sigma `50.0`
  produces byte-identical packs on two bakes and changes the head-on DLZ bracket versus legacy;
  invalid sigma `-1.0`/`Infinity` is rejected as `InvalidDataException`. Lead gate: format
  pass; Release 0w/0e; focused test pass (1/1, 43.719 s); full standard 518/514/0/4;
  SIM_INVARIANTS 520/516/0/4; config hash `0xf2e7be50c99d562e` unchanged; Pk digest
  `0xae489b757e6733c4` unchanged alloc/timing PASS 871.2 ms; benchmark on mean 1.108 ms, p50
  1.052, p99 1.750, max 8.108, alloc 15,144 B; off 0.133/0.127/0.196, max 0.452, alloc 4,640 B,
  gen0=0. Review #936 APPROVED, findings none (report `fee7521`, outcome937/res938); reviewer
  independently reproduced format exit0, focused test 1/1 (43 s), DlzTests 7/7 and
  TerminalLethalityTests 15/15, and inspected the lazy first-active-tick draw, hold across lock
  loss/reacquisition, ordering and no-gate no-RNG behavior; B65 closed as verified partial slice
  for #29.

- B77 bounded oscillatory multiplicative velocity scale-error verification: legacy four
  oscillatory fields default `0.0`; base track velocity `(100,20,5)`. Datalink amplitude `0.5`,
  angular frequency `pi/2 rad/s`, `t=1 s` gives `sin(pi/2)=+1`, oscillatory factor `1.5`,
  velocity `(150,30,7.5)`; amplitude `0.25`, angular frequency `3*pi/2`, `t=1 s` gives
  `sin(3*pi/2)=-1`, factor `0.75`, velocity `(75,15,3.75)`; unit amplitude with `sin=-1`
  yields exact zero vector (nonnegative no reversal). Zero angular frequency with amplitude
  `0.5` at `t=1 s`, zero elapsed with positive amplitude/frequency, and negative elapsed
  `-1 s` clamped to `t=0` all leave `(100,20,5)` unchanged. Combined scale error `0.25`
  with amplitude `0.5`, angular frequency `pi/2`, `t=1 s` multiplies polynomial `1.25` by
  oscillatory `1.5` giving `1.875` and velocity `(187.5,37.5,9.375)` (multiplicative, not
  additive). Seeker helpers mirror peak `(150,30,7.5)`, trough `(75,15,3.75)` and inert zero
  frequency. Baked zero datalink amplitude with positive frequency and zero datalink frequency
  with positive amplitude each reproduce `legacyPack` full bytes exactly; positive datalink
  amplitude/frequency changes head-on bracket versus `legacyHeadOn`. Positive seeker amplitude/
  frequency with amplitude `0.5` and frequency `pi/2`, no acquisition gate, reproduces
  `legacyPack` bytes exactly (never active); inside acquisition gate `1500 m` changes head-on
  bracket versus `legacyHeadOn`. Config parsing accepts boundary amplitude `1.0` on both tracks
  and reads authored values. Extreme authored frequency `1e308 rad/s` with zero amplitude at
  `t=2 s` is exactly inert (no NaN from overflowed product); positive amplitude `0.5` with
  that frequency and elapsed time also leaves `(100,20,5)` unchanged because the overflowed
  phase product is treated as absent oscillation, and combined polynomial scale error `0.25`
  still yields `(125,25,6.25)` (1.25 polynomial factor times oscillatory factor1); seeker
  helper mirror with positive amplitude/overflowed phase unchanged. Only the oscillatory
  factor is bounded `[0,2]`; the existing polynomial factor can grow unbounded above.
  Invalid amplitude `-0.01`, `1.01`, `Infinity` and frequency `-1`,
  `Infinity` rejected as `InvalidDataException` on both tracks. Lead candidate gate: Release
  0 warn/0 err; format pass; focused 1/1 in 91.700 s; standard 518/514/0/4 in 102.820 s;
  invariants 520/516/0/4 in 105.949 s; config hash `0xf2e7be50c99d562e` unchanged
  (`airframes=3`); Pk digest `0xae489b757e6733c4` unchanged, alloc/timing PASS 874.7 ms; all
  eight analyzer fixtures expected; benchmark n=130 on mean 1.168 ms, p50 1.090, p99 2.004,
  max 9.817, alloc 15,144 B; off mean 0.139, p50 0.129, p99 0.205, max 0.273, alloc 4,640 B,
  gen0=0. Initial independent review #993 on `541fc0d` requested changes for two low findings
  (docs overstated bound of total factor rather than oscillatory factor; zero amplitude or
  overflowed finite omega*elapsed product could produce NaN). Fix commit tightens wording
  and makes zero amplitude/frequency inert with overflowed phase defined zero oscillation
  term (polynomial preserved). Lead rerun on the fixed working candidate: format pass, Release
  0 warn/0 err, focused 1/1 (148.474 s xunit), standard 518/514/0/4 (153.201 s),
  invariants 520/516/0/4 (143.454 s), config hash `0xf2e7be50c99d562e` and Pk digest
  `0xae489b757e6733c4` unchanged, alloc/timing PASS 975.2 ms, all eight analyzer fixtures
  expected, benchmark n=130 on mean 1.151 ms p50 1.087 p99 1.914 max 10.440 alloc 15,144 B;
  off mean 0.136 p50 0.129 p99 0.197 max 0.207 alloc 4,640 B gen0=0. Independent re-review
  pending. Clean re-review #996 on `7a49e55` (run `7089ed063300466da894f1203da3116a`,
  22.0 s): APPROVED findings none, no regressions. Reviewer confirmed B77-R1 Low resolved:
  CONTRACTS/design/schema/checklist/log now say only oscillatory factor bounded `[0,2]`,
  polynomial retains existing unbounded-above behavior for large positive coefficients so
  total product can exceed2. B77-R2 Low resolved: helper initializes oscillationTerm0 and
  only computes phase/Sin when amplitude!=0 && frequency!=0 and only uses finite phase;
  zero amplitude/frequency inert, overflowed phase gives term0/factor1 polynomial intact no
  NaN; early return still covers polynomial+osc term so legacy callers return before multiply
  and polynomial-only with zero osc term multiplies by1 exactly; seeker forwards args in
  correct order; validation/parse/wiring still intact; tests real overflow/zero amp/polynomial/
  seeker mirror assertions. Report
  `Docs/Handoffs/review-996-7089ed063300466da894f1203da3116a.md` @ closure commit, sha256
  `1e222e0a2d335b2f2b54dbca44148875175c46496f0d07605353e4ba2ed0bab2`; outcome997 (prior994)/
  resolved998. Static-only export restore limitation; lead fixed-candidate gate is execution
  basis. B77 closed as verified partial slice for #29.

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

- B68 shot-correlated datalink velocity-bias verification: legacy
  `DatalinkTrackVelocityCorrelatedBiasSigmaMps == 0`; direct
  `DrawDatalinkTrackVelocityCorrelatedBias` returns the zero vector at sigma `0` and leaves a
  same-seed RNG reference's next draw unchanged; sigma `25 m/s` from identical seeds yields
  identical bias vectors, a nonzero vector, each axis offset bounded by `sqrt(3)*25 m/s`, and an
  RNG state matching a reference advanced exactly three draws; adding that drawn vector with
  `ApplyDatalinkTrackVelocityBias` to a `(210,40,0)` cue velocity gives the component-wise sum;
  parsed `datalink_track_velocity_correlated_bias_sigma_mps: 0.0` reproduces legacy DLZ pack
  bytes and head-on `RMaxM`/`RNeM` exactly; parsed sigma `25.0` produces byte-identical packs on
  two bakes and changes the head-on DLZ bracket versus legacy; invalid `-1.0` and `Infinity` are
  rejected as `InvalidDataException`. Lead gate on B68 candidate: format pass; Release build
  0 warn / 0 err; focused test pass (1/1, 54.796 s); full standard 518/514/0/4; invariants
  520/516/0/4; config hash `0xf2e7be50c99d562e` unchanged (`airframes=3`); Pk digest
  `0xae489b757e6733c4` unchanged, alloc/timing PASS 848.5 ms; analyzer fixtures pass (PS7-only
  `#Requires` copy ran under Windows PowerShell 5.1 because pwsh 7 is absent); benchmark n=130
  on mean 1.042 ms, p50 0.988, p99 1.748, max 8.367, alloc 15,144 B; off mean 0.150, p50 0.141,
  p99 0.231, max 0.358, alloc 4,640 B, gen0=0. Review #957 on `7de5647`: APPROVED, findings none
  (outcome958/res959; report `13ae41e` ->
  `Docs/Handoffs/review-957-125075dfedb8405ea8b9a2894458fbf9.md`, sha256
  `732d47e4222ae9e4705dac467e0e5e85d627e9de07a8fdb0379f28fcea15f887`). The tool-enabled
  reviewer inspected the candidate statically and disclosed that its export could not execute
  `dotnet build`/tests (missing `project.assets.json`; NuGet restore path error); the complete
  lead gate above on the exact reviewed candidate is therefore the verification basis for builds,
  tests, config/Pk gates, analyzers and benchmark. B68 closed as a verified partial slice for #29.

- B69 shot-correlated active-seeker velocity-bias verification: legacy
  `SeekerTrackVelocityCorrelatedBiasSigmaMps == 0`; direct
  `DrawSeekerTrackVelocityCorrelatedBias` returns the zero vector at sigma `0` and leaves a
  same-seed RNG reference's next draw unchanged; sigma `25 m/s` from identical seeds yields
  identical bias vectors, a nonzero vector, each axis offset bounded by `sqrt(3)*25 m/s`, and an
  RNG state matching a reference advanced exactly three draws; adding that drawn vector with
  `ApplySeekerTrackVelocityBias` to a `(210,40,0)` track velocity gives the component-wise sum;
  parsed positive sigma `25.0` **without** a finite acquisition gate reproduces legacy DLZ pack
  bytes and head-on `RMaxM`/`RNeM` exactly (the seeker never activates, so no bias draw and no
  RNG consumption); parsed `seeker_acquisition_range_m: 1500.0` plus sigma `0.0` reproduces
  legacy head-on values; the same gate plus sigma `25.0` produces byte-identical packs on two
  bakes and changes the head-on DLZ bracket versus legacy; invalid `-1.0` and `Infinity` are
  rejected as `InvalidDataException`. Lead gate on B69 candidate: format pass; Release build
  0 warn / 0 err; focused test pass (1/1, 60.467 s); full standard 518/514/0/4; invariants
  520/516/0/4; config hash `0xf2e7be50c99d562e` unchanged (`airframes=3`); Pk digest
  `0xae489b757e6733c4` unchanged, alloc/timing PASS 839.6 ms; analyzer fixtures pass (PS7-only
  `#Requires` copy ran under Windows PowerShell 5.1 because pwsh 7 is absent); benchmark n=130
  on mean 1.106 ms, p50 1.041, p99 1.826, max 10.674, alloc 15,144 B; off mean 0.135, p50 0.129,
  p99 0.205, max 0.344, alloc 4,640 B, gen0=0. Review #960 on `5f0354c`: APPROVED, findings none
  (outcome961/res962; report `93508ac` ->
  `Docs/Handoffs/review-960-3c9387833102411c9ec59d11d3bbb9a0.md`, sha256
  `cfa9b63a9e47714764fcc09daad61569306f951f820f9dc65aba38b49104de6a`). The tool-enabled
  reviewer inspected the candidate statically and disclosed that its export could not execute
  builds/tests (NuGet restore/path error, missing `project.assets.json`); the complete lead gate
  above on the exact reviewed candidate is therefore the verification basis for builds, tests,
  config/Pk gates, analyzers and benchmark. B69 closed as a verified partial slice for #29.

- B70 colored datalink velocity-noise verification: legacy
  `DatalinkTrackVelocityColoredNoiseSigmaMps == 0` and
  `DatalinkTrackVelocityColoredNoiseTauS == 1.0`; direct zero-sigma
  `AdvanceDatalinkTrackVelocityColoredNoise` returns the zero vector and leaves a same-seed RNG
  reference's next draw unchanged; one positive-sigma advance from `(10,20,30)` differs from its
  predecessor, stays within `sqrt(3)*25 m/s` per axis for sigma `25 m/s`, and its RNG state
  matches a reference advanced exactly three draws; huge `tau = 1e9 s` preserves `(10,0,0)`
  within `1e-3 m/s`, while tiny `tau = 1e-9 s` discards a previous `(1000,-1000,1000)` state and
  stays within `sqrt(3)*25 m/s` (a fresh innovation); two same-seed sigma `50 m/s`,
  `tau = 0.5 s`, `dt = 1/120 s` trajectories from the same uniform initialization are
  bit-identical over `4096` ticks, change over time, and their mean-square per axis lies within
  `[0.5, 1.6] * 50^2 (m/s)^2` (stationary variance calibration); baked
  `datalink_track_velocity_colored_noise_sigma_mps: 0.0` reproduces legacy DLZ pack bytes and
  head-on `RMaxM`/`RNeM` exactly and leaves tau at default `1.0`; baked sigma `25.0`, tau `0.5`
  produces byte-identical packs on two bakes and changes the head-on DLZ bracket versus legacy;
  invalid sigma `-1.0`/`Infinity` and tau `0.0`/`-0.1`/`Infinity` are rejected as
  `InvalidDataException`. Lead gate on B70 candidate: format pass; Release build 0 warn / 0 err;
  focused test pass (1/1, 61.917 s); full standard 518/514/0/4; invariants 520/516/0/4; config
  hash `0xf2e7be50c99d562e` unchanged (`airframes=3`); Pk digest `0xae489b757e6733c4` unchanged,
  alloc/timing PASS 860.1 ms; analyzer fixtures pass (PS7-only `#Requires` copy ran under Windows
  PowerShell 5.1 because pwsh 7 is absent); benchmark n=130 on mean 1.101 ms, p50 1.038, p99
  1.791, max 11.917, alloc 15,144 B; off mean 0.136, p50 0.128, p99 0.227, max 0.614, alloc
  4,640 B, gen0=0. Review #963 on `c206d0e`: APPROVED, findings none (outcome964/res965; report
  `1d2d6a9` -> `Docs/Handoffs/review-963-be71469479934114ba9645ae8fd94ebe.md`, sha256
  `03dfb4f4a707870779589c31a5f7cfd11560d3fe2cfbaf6a1a9dbe5bea3d9bda`). Static tool-enabled
  reviewer inspection confirmed AR(1) math/zero guard, tick-top advancement and RNG ordering in
  RunShot/evading TryHit, non-seeker application ordering, validation/units, tests/docs; the
  reviewer disclosed its export lacked git metadata/restored assets so it did not run builds or
  tests, and the complete lead gate above on the exact reviewed candidate is the execution basis.
  B70 closed as a verified partial slice for #29.

- B71 colored active-seeker velocity-noise verification: legacy
  `SeekerTrackVelocityColoredNoiseSigmaMps == 0` and
  `SeekerTrackVelocityColoredNoiseTauS == 1.0`; direct zero-sigma
  `AdvanceSeekerTrackVelocityColoredNoise` returns the zero vector from a nonzero previous
  state and leaves a same-seed RNG reference's next draw unchanged; one positive-sigma advance
  from `(10,20,30)` with sigma `25 m/s`, tau `0.5 s`, `dt=1/120 s` differs from its predecessor,
  stays within `sqrt(3)*25 m/s` per axis, and its RNG state matches a reference advanced exactly
  three draws; two same-seed sigma `50 m/s`, tau `0.5 s` trajectories initialized from the same
  uniform draw remain bit-identical over `64` advances and change over time. Baked positive
  `seeker_track_velocity_colored_noise_sigma_mps: 50.0`/tau `0.5` **without** a finite
  acquisition gate reproduces legacy DLZ pack bytes and head-on `RMaxM`/`RNeM` exactly (seeker
  never activates, so no state/draw); baked gate `1500 m` with sigma `0.0` and tau `0.5`
  reproduces legacy pack bytes/head-on exactly (tau inactive at zero sigma); gate `1500 m` plus
  sigma `50.0`, tau `0.5` produces byte-identical packs on two bakes and changes the head-on DLZ
  bracket versus legacy; invalid sigma `-1.0`/`Infinity` and tau `0.0`/`-0.1`/`Infinity` are
  rejected as `InvalidDataException`. Lead gate on B71 candidate: format pass; Release build
  0 warn / 0 err; focused test pass (1/1, 64.854 s); full standard 518/514/0/4; invariants
  520/516/0/4; config hash `0xf2e7be50c99d562e` unchanged (`airframes=3`); Pk digest
  `0xae489b757e6733c4` unchanged, alloc/timing PASS 1129.1 ms; analyzer fixtures pass (PS7-only
  `#Requires` copy ran under Windows PowerShell 5.1 because pwsh 7 is absent); benchmark n=130
  on mean 1.165 ms, p50 1.119, p99 1.901, max 11.164, alloc 15,144 B; off mean 0.135, p50 0.127,
  p99 0.207, max 0.809, alloc 4,640 B, gen0=0. First-pass independent review #966 on
  `8f9f1d9` (run `78a315d5679b46cbbfd2053b9972308b`, 80.9 s): CHANGES_REQUESTED with code no
  defects and two Low docs-only findings — B71-F1 `Docs/CONTRACTS.md` open-scope wording still
  listed velocity-colored noise as open; B71-F2 checklist lines still listed velocity-colored
  temporal stochastic drift as remaining `#29` work. First-pass report
  `Docs/Handoffs/review-966-78a315d5679b46cbbfd2053b9972308b.md` @ `761526d`, sha256
  `02f513b075beb9463765e170cd5e55d13c4a94afa2feaa2fb2c2520abddd3993`; outcome967,
  resolved968. Docs-only fix `a1e8f11` replaced stale open wording in CONTRACTS and all three
  checklist occurrences to state that B63/B64/B70/B71 first-order autoregressive colored
  position/velocity noise is verified, leaving only other higher-order/non-exponential
  colored/temporal processes open; no code/tests changed. Independent recheck #969 on
  `a1e8f11` over `8f9f1d9` (run `ff9a5360050c4acfa788e4e81d7c9b3f`, 22.1 s): APPROVED,
  findings none; B71-F1/F2 resolved; report
  `Docs/Handoffs/review-969-ff9a5360050c4acfa788e4e81d7c9b3f.md` @ `6d9aa25`, sha256
  `193638c7a69e6cdbad135e5e38a74b718d8ed69abfd2430b7d9a297202f62f5d`; outcome970/res971.
  Both tool-enabled reviewer runs were static because their export lacked git metadata and
  restored assets (missing project.assets.json/NuGet path error); the complete lead gate above
  on the exact functional candidate is the execution basis. B71 closed as a verified partial
  slice for #29; residual per-batch limitation sentences in the historical/explanatory B63/B64
  paragraphs were confirmed accurate for their scope.

- B72 cubic velocity scale-error verification: legacy cubic fields default `0.0`; direct
  datalink helper with base `(210,40,0)`, coefficient-only cubic
  `0.001953125 /s^3` at `t=8 s` yields factor `2` and velocity `(420,80,0)`; combined
  `(0.25,0.125,4.0,0.03125,0.001953125)` yields factor `2.375` and `(498.75,95,0)`; zero or
  negative elapsed (`t` floored to zero) returns the input unchanged; deterministic bias after
  scaling yields `(528.75,85,5)`; active-seeker helper mirrors with base `(30,40,0)`:
  cubic-only `(60,80,0)`, combined `(71.25,95,0)`, zero/negative elapsed unchanged, bias after
  scaling `(91.25,87,2)`. Zero datalink cubic parsed default and baked pack bytes equal legacy
  exactly; positive datalink cubic `0.0009765625 /s^3` parsed and changes the head-on bracket.
  Positive seeker cubic `0.0009765625 /s^3` without finite acquisition gate reproduces legacy
  full pack bytes exactly; with gate `1500 m` changes the head-on bracket. Negative and
  `Infinity` cubic coefficients rejected as `InvalidDataException` for both tracks. Lead gate
  on B72 candidate: format pass; Release 0 warn/0 err; focused 1/1 (67.867 s); standard
  518/514/0/4; invariants 520/516/0/4; config hash `0xf2e7be50c99d562e` unchanged
  (`airframes=3`); Pk digest `0xae489b757e6733c4` unchanged, alloc/timing PASS 846.1 ms;
  analyzer fixtures all eight expected (PS5.1 wrapper); benchmark n=130 on mean 1.139 ms,
  p50 1.070, p99 1.920, max 9.475, alloc 15,144 B; off mean 0.135, p50 0.127, p99 0.192,
  max 0.216, alloc 4,640 B, gen0=0. First-pass independent review #972 on `d44fbe3` (run
  `7fbf4331cbd04c7ea7183bd9539f9ec5`, 117.3 s): CHANGES_REQUESTED with static code checks all
  passing (wiring/validation/helper backward compatibility/seeker-datalink ordering/evading
  parity/36-field count) and three Low docs-only findings — B72-F1 CONTRACTS open scope still
  listed cubic/higher-order terms unmodeled; B72-F2 design current-scope summary likewise;
  B72-F3 schema invalid-values enumeration omitted both new cubic keys. First-pass report
  `Docs/Handoffs/review-972-7fbf4331cbd04c7ea7183bd9539f9ec5.md` @ `53b937a`, sha256
  `0fcdb2587b966c1d4e54a194c79ccbe48b90934cf1fe3da68a81425286a3f2b4`; outcome973/resolved974.
  Docs-only fix `223ce50` rewrote CONTRACTS/design/checklist open scope to quartic/higher-order
  beyond B72 verified cubic terms and added both cubic key names to the schema invalid
  enumeration; no code/tests changed. Independent recheck #975 on `223ce50` over `d44fbe3`
  (run `c6151675b14f4edebdb9cf3f379f74e4`, 41.5 s): APPROVED findings none, B72-F1/F2/F3
  resolved; report `Docs/Handoffs/review-975-c6151675b14f4edebdb9cf3f379f74e4.md` @ `aafb284`,
  sha256 `5e4cff0febc3226012acad1ccf9ffb5755a0072cef2be35e3519624a416bb7d9`;
  outcome976/res977. Static tool-enabled inspections because export lacked git metadata/restored
  assets; complete lead gate on exact functional candidate is execution basis. B72 closed as
  verified partial slice for #29.

- B73 quartic velocity scale-error verification: legacy quartic fields default `0.0`; direct
  datalink helper with base `(210,40,0)`, coefficient-only quartic `0.000244140625 /s^4` at
  `t=8 s` yields factor `2` and velocity `(420,80,0)`; combined
  `(0.25,0.125,4.0,0.03125,0.001953125,0.000244140625)` yields factor `2.4375` and
  `(511.875,97.5,0)`; zero/negative elapsed returns input unchanged; bias after scaling yields
  `(541.875,87.5,5)`. Active-seeker helper mirrors with base `(30,40,0)`: cubic+quartic combined
  factor `2.4375` yields `(73.125,97.5,0)`; quartic-only at `t=8` yields `(60,80,0)`; zero or
  negative elapsed unchanged, bias after scaling `(93.125,89.5,2)`. Zero datalink quartic parsed
  and baked reproduces legacy full pack bytes exactly; positive datalink quartic
  `0.0001220703125 /s^4` parsed and changes the head-on bracket. Positive seeker quartic
  `0.0001220703125 /s^4` without finite acquisition gate reproduces legacy full pack bytes
  exactly; gate `1500 m` plus quartic changes the head-on bracket. Negative and `Infinity`
  quartic coefficients rejected as `InvalidDataException` for both tracks. Lead gate on B73
  candidate: format pass; Release 0 warn/0 err; focused 1/1 (76.639 s); standard 518/514/0/4;
  invariants 520/516/0/4; config hash `0xf2e7be50c99d562e` unchanged (`airframes=3`); Pk digest
  `0xae489b757e6733c4` unchanged, alloc/timing PASS 985.0 ms; analyzer fixtures all eight
  expected (PS5.1 wrapper); benchmark n=130 on mean 1.095 ms, p50 1.050, p99 1.792, max 2.251,
  alloc 17,008 B; off mean 0.141, p50 0.131, p99 0.257, max 0.653, alloc 3,712 B, gen0=0.
  First-pass independent review #978 on `41ca7e0` (run
  `4fb83f427b4b4ecea77049bd851f8f3e`, 62.6 s): CHANGES_REQUESTED with static code inspection
  finding no functional defects (quartic factor/math/units/elapsed clamp/early no-op, trailing
  RunShot validation/order/branching, config/RootKeys/parse/defaults/validation/forwarding,
  12 required+38 optional=50 unique RootKeys, tests expectations) and sole Low docs finding
  B73-F1: checklist partials summary line27 still stated quartic/higher beyond B72 candidate
  cubic instead of quintic/higher beyond B73 quartic. Report
  `Docs/Handoffs/review-978-4fb83f427b4b4ecea77049bd851f8f3e.md` @ `2fadf36`, sha256
  `ab830ca00511322800041bc93f00694327c0d583cd0a13b4346144b3ecd5bd6d`; outcome979/resolved980.
  Docs fix `2fadf36` corrected checklist line27 to quintic/higher beyond B72 verified cubic/B73
  quartic candidate and recorded the first-pass report unchanged, with no code/test delta.
  Independent recheck #981 on `2fadf36` over `41ca7e0` (run
  `6a22bd5e1161417ea43c776897a11711`, 25.9 s): APPROVED findings none, B73-F1 resolved, no new
  issues; report `Docs/Handoffs/review-981-6a22bd5e1161417ea43c776897a11711.md` @ closure
  commit, sha256 `f40bad16752984960addd3c6b3915a8da3da33c6f46b1f2604cf84d2b3f704d3`;
  outcome982/res983. Both tool-enabled reviews were static because exports lacked git metadata/
  restored assets; lead full gate on identical functional candidate is execution basis. B73
  closed as verified partial slice for #29.

- B74 exponentially decaying deterministic velocity bias verification: legacy decay fields
  default `0.0`; for base velocity `(100,20,5)`, bias `(30,-10,5)`, decay `ln2 /s`: zero decay
  at `t=2` and zero/negative elapsed with `ln2` add full bias giving `(130,10,10)`; positive
  decay gives `(115,15,7.5)` at `t=1 s` and `(107.5,17.5,6.25)` at `t=2 s` (underlying
  velocity unscaled/unrotated); extreme decay `1000 /s` at `t=1 s` underflows attenuation to
  zero leaving `(100,20,5)`; zero bias remains `(100,20,5)`. Seeker decaying helper equals
  datalink helper for positive and zero decay. Parsed/baked zero datalink decay with bias
  `[30,-10,5]` reproduces equal-amplitude constant-bias pack bytes exactly (`velBiasPack`);
  positive decay `0.6931471805599453 /s` parsed and changes head-on bracket versus equal-amplitude
  constant bias. Zero seeker decay with gate `1500 m` and bias `[20,-8,2]` reproduces
  equal-amplitude constant-bias seeker pack bytes exactly (`seekerVelBiasPack`); positive seeker
  decay with bias but no gate reproduces legacy pack bytes exactly; gate `1500 m` plus positive
  decay changes head-on bracket versus equal-amplitude constant seeker bias. Negative and
  `Infinity` decay rates rejected as `InvalidDataException` for both tracks. Lead gate on B74
  candidate: format pass; Release 0 warn/0 err; focused 1/1 (78.070 s); standard 518/514/0/4;
  invariants 520/516/0/4; config hash `0xf2e7be50c99d562e` unchanged (`airframes=3`); Pk digest
  `0xae489b757e6733c4` unchanged, alloc/timing PASS 864.3 ms; analyzer fixtures all eight
  expected (PS5.1 wrapper); benchmark n=130 on mean 1.097 ms, p50 1.053, p99 1.816, max 2.295,
  alloc 15,144 B; off mean 0.128, p50 0.120, p99 0.194, max 0.250, alloc 4,640 B, gen0=0.
  Independent first-pass review #984 on `96252ab` (run
  `b7528612c7c44d399ef5e992cb8b6977`, 53.3 s): APPROVED findings none, no concrete functional,
  validation, parity, or documentation defects. Reviewer verified decay math
  `exp(-decay*max(0,elapsed))` affects only deterministic world-frame bias with underlying
  velocity unscaled/unrotated; zero decay delegates exactly to constant helper, zero
  bias/underflow unchanged, no RNG; RunShot trailing optional decay validation/ordering and
  branch application; evading TryHit parity with correlated/colored terms retaining constant
  handling; config/RootKeys 52 total=12 required+40 optional, defaults/validation/forwarding
  and count accurate; tests cover helper examples, zero-decay exact packs, positive-decay
  envelope changes, no-gate seeker legacy and invalid rejection; docs/schema/contracts/
  checklist/open scope consistently scoped to deterministic additive velocity-bias exponential
  decay with oscillatory/stochastic decay/gating open. Report
  `Docs/Handoffs/review-984-b7528612c7c44d399ef5e992cb8b6977.md` @ closure commit, sha256
  `e691f93b3c0b3c327fe3dfb0160eced77e7b05abc238ba654cc02e2b2dce5ca5`; outcome985/resolved986.
  Tool-enabled review was static because disposable export could not restore packages; lead
  full gate on exact functional candidate `96252ab` is execution basis. B74 closed as verified
  partial slice for #29.

- B75 sinusoidal deterministic velocity-bias modulation verification: legacy oscillation fields
  default `0.0`; for base velocity `(100,20,5)`, bias `(30,-10,5)`, zero decay and angular
  frequency `pi rad/s`: at `t=1 s` cosine `-1` adds negated bias yielding `(70,30,0)`; at
  `t=2 s` full period adds full bias yielding `(130,10,10)`; `2*pi rad/s` at `t=1 s` likewise
  `(130,10,10)`; decay `ln2 /s` plus `pi rad/s` at `t=1 s` has factor `-0.5` yielding
  `(85,25,2.5)`; zero/negative elapsed clamp to `t=0` cosine `1` giving `(130,10,10)`; zero
  bias with oscillation leaves `(100,20,5)`. Seeker decaying/modulating helper mirrors reverse
  sign `(70,30,0)` at `pi rad/s` and damped reverse `(85,25,2.5)`. Parsed/baked zero datalink
  oscillation with bias `[30,-10,5]` reproduces equal-amplitude constant-bias pack bytes
  exactly (`velBiasPack`); positive oscillation `pi rad/s` parsed and changes head-on bracket
  versus equal-amplitude constant bias. Zero seeker oscillation with gate `1500 m` and bias
  `[20,-8,2]` reproduces equal-amplitude constant-bias seeker pack bytes exactly
  (`seekerVelBiasPack`); positive seeker oscillation with bias but no gate reproduces legacy
  pack bytes exactly; gate `1500 m` plus positive oscillation changes head-on bracket versus
  equal-amplitude constant seeker bias. Negative and `Infinity` angular frequencies rejected
  as `InvalidDataException` for both tracks; B74 decay-only examples remain passing through
  the defaulted trailing parameter. Lead gate on B75 candidate: format pass; Release 0 warn/
  0 err; focused 1/1 (83.604 s); standard 518/514/0/4; invariants first full run exposed one
  transient allocation-counter failure in unrelated `PkSuiteMeasuresZeroAllocatedBytesPerSubstepWithLiveAllocatingControl`
  (`RadarDwellAllocBytes=2328` vs 0), isolated rerun passed 1/1 in 0.438 s and full
  SIM_INVARIANTS rerun passed 520/516/0/4 in 92.082 s; config hash `0xf2e7be50c99d562e`
  unchanged (`airframes=3`); Pk digest `0xae489b757e6733c4` unchanged, alloc/timing PASS
  894.9 ms; analyzer fixtures all eight expected (PS5.1 wrapper); benchmark n=130 on mean
  1.115 ms, p50 1.050, p99 1.802, max 9.563, alloc 15,888 B; off mean 0.139, p50 0.127, p99
  0.221, max 0.645, alloc 4,640 B, gen0=0. Independent first-pass review #987 on `89793dd`
  (run `de0c999ab77446c4bdf0b240006ec8cc`, 40.0 s): APPROVED findings none, no concrete bug,
  ordering/validation gap, parity divergence, dead helper or misleading test fixture. Reviewer
  verified sign/scale attenuation `exp(-decay*max(0,elapsed))*cos(omega*max(0,elapsed))`
  applied only as fixed world-frame additive bias vector with no rotation/position/
  acceleration/underlying-velocity change; zero decay+zero omega delegates exactly to
  constant helper and defaulted B74 decay-only calls preserve arithmetic (`cos(0)=1`); zero/
  negative elapsed full bias; zero bias early no-op, underflow unchanged, no RNG; only
  deterministic additive biases in RunShot seeker/datalink and evading TryHit seeker/datalink
  use helpers while correlated/colored remain constant handling; RunShot trailing validation/
  ordering correct; RootKeys 54 unique=12 required+42 optional, config 54 properties, parse/
  defaults/validation/forwarding and docs count accurate; tests cover sign flip/full period/
  damped modulation/elapsed clamp/zero bias/seeker mirror/exact zero-decay-and-omega packs/
  positive bracket changes/no-gate legacy/invalid rejection; docs/open scope consistently
  describe scalar cosinusoidal optionally damped deterministic additive-bias modulation with
  vector rotation/precession, scale-error/multiplicative/stochastic oscillation, chirp and
  stochastic decay/oscillation open. Report
  `Docs/Handoffs/review-987-de0c999ab77446c4bdf0b240006ec8cc.md` @ closure commit, sha256
  `4ea967fe1825559bcfb09628f2de5e8d9dd54603fe94de41379f1622f1f104c4`; outcome988/resolved989.
  Review static only because export lacked git and NuGet restore failed; lead full gate on
  exact functional candidate `89793dd` is execution basis. B75 closed as verified partial slice
  for #29.

- B76 phase-offset deterministic velocity-bias modulation verification: legacy phase fields
  default `0.0`; for base velocity `(100,20,5)`, bias `(30,-10,5)` with angular frequency
  `pi rad/s` and phase `pi rad`: at `t=0` cosine `cos(pi)=-1` yields `(70,30,0)`; at `t=1 s`
  cosine `cos(2*pi)=1` adds full bias yielding `(130,10,10)`; at `t=2 s` cosine `cos(3*pi)=-1`
  yields `(70,30,0)`; decay `ln2 /s` at `t=1 s` gives factor `+0.5` yielding
  `(115,15,7.5)`; negative elapsed `-1 s` clamps to `t=0` so phase still reverses yielding
  `(70,30,0)`; zero angular frequency with negative phase `-pi` at `t=3 s` likewise constant
  reversed bias `(70,30,0)` (negative finite phases accepted); zero bias with phase/omega
  remains `(100,20,5)`. Seeker decaying/modulating helpers mirror `(70,30,0)` at `t=0` and
  damped forward `(115,15,7.5)` at `t=1 s`; B75 zero-phase examples still pass via defaulted
  trailing phase. Parsed/baked zero datalink phase with angular frequency `pi` and bias
  `[30,-10,5]` reproduces `velBiasOscPack` bytes exactly; parsed positive phase `pi` with zero
  angular frequency applies reversed steady bias and changes head-on bracket versus
  `velBiasHeadOn`; parsed negative phase `-pi` accepted exactly. Zero seeker phase with gate
  `1500 m`, omega `pi`, bias `[20,-8,2]` reproduces `seekerVelBiasOscPack` bytes exactly;
  parsed positive phase `pi` with bias but no gate reproduces legacy full pack bytes exactly;
  gate `1500 m` plus positive phase `pi` reverses steady seeker bias and changes head-on
  bracket versus `seekerVelBiasHeadOn`; negative seeker phase `-pi` accepted. `Infinity` phase
  rejected as `InvalidDataException` for both tracks. Lead gate on B76 candidate: format pass;
  Release 0 warn/0 err; focused 1/1 (83.340 s); standard 518/514/0/4 in 95.215 s xunit;
  invariants 520/516/0/4 in 102.047 s xunit (no allocation-counter recurrence); config hash
  `0xf2e7be50c99d562e` unchanged (`airframes=3`); Pk digest `0xae489b757e6733c4` unchanged,
  alloc/timing PASS 991.3 ms; analyzer fixtures all eight expected (PS5.1 wrapper); benchmark
  n=130 on mean 1.151 ms, p50 1.072, p99 1.887, max 9.538, alloc 15,144 B; off mean 0.135,
  p50 0.127, p99 0.202, max 0.520, alloc 4,640 B, gen0=0. Independent review pending.
  First-pass independent review #990 on `a62e523` (run
  `2fb0d789e27f4b9e8dd39ec084453fb0`, 57.7 s): APPROVED findings none. Reviewer verified
  `cos(omega*t+phase)` arithmetic with clamped elapsed and optional B74 damping; zero angular
  frequency with nonzero phase is constant `cos(phase)` scaling/reversal; zero decay+omega+
  phase preserves constant-helper compatibility and defaulted zero phase preserves B75
  arithmetic; phase affects only deterministic additive velocity bias in appropriate RunShot/
  evading TryHit branches with correlated/colored/stochastic and scale terms untouched;
  negative finite phases accepted in both RunShot and grid parse/validation while NaN/Infinity
  rejected (`ArgumentOutOfRangeException`/`InvalidDataException`); validation precedes RNG
  draws with no side effects; tests use real arithmetic/elapsed clamp/zero bias/negative phase/
  seeker mirror/zero-phase exact pack bytes/no-gate legacy/invalid Infinity assertions;
  docs consistently state 44 optional fields and constant-phase-only scope, historical B75
  forty-two references its verified candidate; RootKeys 56 unique=12 required+44 optional,
  public config properties 56. Report `Docs/Handoffs/review-990-2fb0d789e27f4b9e8dd39ec084453fb0.md`
  @ closure commit, sha256 `9ccd4a32aae1578b6fda084980f9961ec268a47f8f7166e1a73ec63ac024494e`;
  outcome991/resolved992. Tool-enabled review static because export lacked restored assets/
  NuGet path1; lead full gate on exact functional candidate `a62e523` is execution basis. B76
  closed as verified partial slice for #29.

## Still open (#29 Partial)

- B44's `datalink_latency_s` models cue age only, B45's `seeker_acquisition_range_m` models a
  geometric acquisition-range gate only, B46's `seeker_lock_time_s` models a deterministic
  continuous in-basket lock dwell only, B47's `datalink_track_noise_m` models white per-tick
  datalink position noise and B48's `seeker_track_noise_m` models white per-tick active-seeker
  position noise (zero-mean uniform per-axis) only; B49's `datalink_track_bias_m` models a
  constant world-frame datalink cue position bias only, B50's `datalink_track_bias_rate_mps`
  models a deterministic linear bias ramp only, and B51's `seeker_track_bias_m` models a constant
  world-frame active-seeker track position bias only, and B52's
  `datalink_track_velocity_bias_mps` models a constant world-frame datalink cue velocity bias
  only, and B53's `seeker_track_velocity_bias_mps` models a constant world-frame active-seeker
  track velocity bias only, and B54's `datalink_track_velocity_noise_mps` models white per-tick
  datalink cue velocity noise only, and B55's `seeker_track_velocity_noise_mps` models white
  per-tick active-seeker track velocity noise only, and B56's
  `datalink_track_velocity_scale_error` models a constant datalink cue velocity scale-factor
  error only, and B57's `seeker_track_velocity_scale_error` models a constant active-seeker
  track velocity scale-factor error only, and B58's
  `datalink_track_velocity_scale_error_rate_per_s` models linear-in-time growing datalink cue
  velocity scale error only, and B59's `seeker_track_velocity_scale_error_rate_per_s` models
  linear-in-time growing active-seeker track velocity scale error only, and B60's
  `datalink_track_velocity_scale_error_quadratic_per_s2` models quadratic-in-time growing
  datalink cue velocity scale error only, and B61's
  `seeker_track_velocity_scale_error_quadratic_per_s2` models quadratic-in-time growing
  active-seeker track velocity scale error only, and B62's `datalink_track_correlated_bias_sigma_m`
  models a perfectly correlated constant-per-shot random datalink cue position bias only,
  and B63's `datalink_track_colored_noise_sigma_m`/`_tau_s` model first-order autoregressive
  colored datalink position noise only, and B64's `seeker_track_colored_noise_sigma_m`/`_tau_s`
  model first-order autoregressive colored active-seeker track position noise only, and B65's
  `seeker_track_correlated_bias_sigma_m` models a perfectly correlated constant-per-shot random
  active-seeker track position bias only, and B66's `evasion_reaction_delay_s` models a
  deterministic pre-turn reaction delay only before the lateral cold turn resumes, and B67's
  `evasion_induced_drag_bleed_mps2_per_g2` models only a deterministic
  manoeuvre-induced excess-drag speed bleed of the 2D level evader while it turns (proportional
  to squared achieved lateral load factor, explicit speed update with helper floor at zero and
  a `<= 1 m/s` turn guard that can leave a residual coasting speed, no drag
  polar/thrust/stall/altitude loss/energy recovery), and B68's
  `datalink_track_velocity_correlated_bias_sigma_mps` models only a perfectly correlated
  constant-per-shot random datalink cue velocity bias (not a finite-correlation-time/colored
  velocity process or velocity random walk/drift), and B69's
  `seeker_track_velocity_correlated_bias_sigma_mps` models only a lazy shot-to-shot perfectly
  correlated constant-per-shot random active-seeker track velocity bias (not a
  finite-correlation-time/colored velocity process, velocity random walk/drift or
  decaying/oscillatory error), and B70's
  `datalink_track_velocity_colored_noise_sigma_mps`/`_tau_s` model only first-order
  autoregressive exponentially correlated colored datalink cue velocity noise (stationary first
  two moments only; not higher-order/non-exponential correlation, seeker-side colored velocity
  noise or velocity random walk), and B71's
  `seeker_track_velocity_colored_noise_sigma_mps`/`_tau_s` model only first-order autoregressive
  exponentially correlated colored active-seeker track velocity noise on active-seeker lock
  episodes (same stationary first-two-moment process, reset on non-seeker ticks; not
  higher-order/non-exponential correlation, datalink velocity changes, velocity random walk or
  decaying/oscillatory error), and B72's datalink/seeker cubic velocity scale-error coefficients
  model only nonnegative cubic-in-time growth added to the deterministic multiplicative factor
  (not quartic/higher-order powers, shrinking/oscillatory/decaying/colored scaling or
  geometry-dependent scale error), B73's datalink/seeker quartic velocity scale-error
  coefficients model only nonnegative quartic-in-time growth added to that factor (not
  quintic/higher-order powers, shrinking/oscillatory/decaying/colored scaling or
  geometry-dependent scale error), and B74's
  `datalink_track_velocity_bias_decay_per_s`/`seeker_track_velocity_bias_decay_per_s` model
  only monotone exponential decay `exp(-lambda*t)` of the deterministic additive world-frame
  velocity biases in active ticks of their own track (not growing error, decay or gating of
  correlated/colored stochastic velocity components, position biases, or velocity scale-error
  terms), and B75's
  `datalink_track_velocity_bias_oscillation_rad_per_s`/`seeker_track_velocity_bias_oscillation_rad_per_s`
  model only scalar cosinusoidal modulation (optionally exponentially damped by B74 decay)
  of those deterministic additive velocity biases along a fixed world-frame vector (not
  vector rotation/precession, scale-error or multiplicative oscillation, chirp/nonlinear
  frequency modulation, or oscillation/decay of correlated/colored stochastic errors), and
  B76 extends B75 with a constant optional phase offset `cos(omega*t + phase)` (including
  constant reversed/scaled bias at zero frequency; not time-varying phase, chirp, vector
  rotation/precession, multiplicative/scale-error or stochastic oscillation, or further
  decay/oscillation terms), and B77 adds optional bounded deterministic sinusoidal
  multiplicative modulation `(polynomial factor)*(1 + amplitude*sin(omega*t))` of each track's
  deterministic velocity scale factor (amplitude in `[0,1]`, nonnegative factor up to 2x,
  zero amplitude or zero frequency inert; not shrinking/negative factors, amplitude modulation,
  chirp/time-varying phase, vector rotation, geometry-dependent or colored/stochastic scaling,
  or further decay/oscillation).
  Seeker acquisition probability/track-quality and
  direction-dependent angle/measurement-bias models, other colored/temporal stochastic processes
  (higher-order or non-exponential correlation beyond first-order autoregression),
  loss/dropout, quintic or higher-order scale terms beyond B73's quartic, deterministic
  oscillatory multiplicative scale beyond B77's bounded constant-amplitude constant-frequency
  sine (e.g. chirp, higher harmonics, geometry-dependent/stochastic/colored scaling),
  vector/rotating,
  multiplicative or stochastic velocity-error oscillation, decay/oscillation beyond B74/B75/B76
  deterministic additive velocity biases and their constant phase offset, evader diving or 3D
  evasion, speed-dependent drag polar/thrust, stall,
  altitude loss or energy recovery, INS error propagation into the
  flyout, and battery-dependent guidance quality are not modeled in DLZ baking. Lethality/EVA
  still use true target/EVA; the finite-lag evading back-extrapolation is approximate for long
  turning arcs as noted above.
- Battery lifetime is a single scalar cutoff (no energy management/thrust tail-off); lethal-kill
  uses the existing fragment-energy/AirframeDestroyed outcome rather than a per-target
  vulnerability profile (#7/#39).
