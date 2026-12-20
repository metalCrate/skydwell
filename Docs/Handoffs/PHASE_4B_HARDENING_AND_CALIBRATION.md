# Phase 4B hardening and calibration handoff

Status: **implementation and final local gates complete; independent review in progress** (review verdict, findings and final reviewed SHAs are appended before closure).
Baseline: `faa3585` on `main`. Work is uncommitted during execution; the reviewed SHA, gate results and review IDs are recorded in the final sections below before closure. Nothing is pushed.

Moldarium objective: `phase-4b-hardening-and-calibration` (registered event 1229, user-approved 1230). Criteria: `c1_dircm_beam_causality`, `c2_world_env_and_sun`, `c3_ab_and_gen2_calibration`, `c4_minor_cleanups`, `c5_missing_exit_gate_tests`, `c6_gates_and_review`.

## What changed and why

### c1 - DIRCM beam causality and receiver link

The previous DIRCM record pre-baked a single cued-victim irradiance into `DircmBeam.OnDomeIrradianceWm2`; every IR seeker then trusted that value. A full-power laser aimed at one missile (or aimed away, or blocked on the cued path) could therefore dazzle an unrelated seeker. The beam record now separates the physical emitter from the cued-victim diagnostic:

- `DircmBeam` gains `Emitting`, `EmissionBands`, `PowerW`, `DivergenceRad`. `Emitting` is true iff the turret is engaged and emitting, independently of the cued-victim `Valid`. `Valid`/`OnDomeIrradianceWm2` remain unchanged as cued-victim diagnostics (passband-intersected, stored cue range/dome cosine). Disengaged/released/default beams have `Emitting=false`.
- New `DircmKernel.EvaluateReceiverLink(in DircmBeam, receiverPositionM, receiverBodyToWorld, in OpticalEnvironment, out DircmReceiverLink)` evaluates the real link without reading `OnDomeIrradianceWm2`, `Valid` or `RangeM`: front dome normal is body +X rotated by the receiver attitude, transmission `max(0, cos alpha)^1.5`; Gaussian pointing `exp(-2 (offAxis / divergence)^2)` with exact zero outside `4*divergence`; actual receiver range with spot area `(pi/4)(R*divergence)^2`; equal split of `PowerW` over the authored emission bands (never narrowed to the cue victim's passband); `OpticalPathIntegrator` from beam origin to the receiver over the authored bands at the emitter divergence, including terrain/cloud/horizon and the dense-path gate `MinUsefulTransmittanceLin=1e-3`. The returned link exposes the intermediate diagnostics. It is allocation-free.
- `IrSeekerKernel` iterates every beam, skips non-emitting beams and sums only the link result evaluated at that seeker's actual position and attitude. `DircmTests` zero-power and dense-cloud controls assert that pre-baked cued-victim irradiance is ignored.
- `DircmKernel.Evaluate`/state hashing keep their prior behavior apart from the additive physical fields written to the beam hash and checked under `SIM_INVARIANTS`.

### c2 - World EO/IR environment, terrain and full-path solar primitive

- `SimWorld.BuildOpticalEnvironment` now uses the world-configured `rfTerrain` for every entity kind (airframes, guided IR ordnance, pod-mounted DIRCM), not only airframes. Both `SetMultiBodyTerrain` overloads call `RefreshEoIrEnvironments()`, as do the sun/cloud setters, so cached environments cannot retain stale terrain.
- The solar `RadiantPrimitive` is no longer placed at a fixed 5 km stand-off. New public `OpticalPathIntegrator.ComputeSolarRayEndpoint(observerPositionM, in environment, out pathM)` returns the real ray endpoint with the same geometry as `ComputeSunTransmittance`: top at 30 km, `pathM = clamp((30000 - hObserver) / sunDir.Z, 1000, 600000)`, zero for sun at/below the horizon or an observer at/above 30 km. The world primitive uses that endpoint/distance (radius `distance*0.00465`, projected area `pi*0.00465^2*distance^2`, band intensities `Sun*Irradiance*distance^2`). A dense overcast deck above 5 km now blocks/excludes the sun exactly as the transmittance helper already did; the old fixed 5 km primitive bypassed it.
- `WriteMultiBodyHash` now covers `eoIrSunDirectionWorld`, the presence of a cloud field and its `ComputeStateDigest()`, immediately after the terrain hash. The snapshot/schema version stays `MultiBody18`; multi-body state hash values change because EO/IR configuration is now part of the hashed state. Single-body legacy guided hashes are unchanged. `CopyTo`/clone carry the sun and cloud field and preserve the hash.

### c3 - Calibrated thermal signatures, Gen 2 SNR/IFOV/BLIP and MTV band

See the measurement tables below. In short: the conventional aircraft signature now produces a physically split afterburner tail (nozzle plus MWIR-rich CO2 plume), a SWIR-rich military plume that Gen 3 rejects per primitive while tracking the hot nozzle, Gen 2 ranges in the requested windows, and Gen 1's head-on blindness/tail/capture gates preserved. Gen 2's scan/tracking FOV is separated from its instantaneous detector IFOV; the detector IFOV now drives the optical background/BLIP noise and target-plane pixel irradiance. `IfovRad` is persisted in optional section 26 (below).

### c4 - Minor cleanups

- `OrdnanceDynamics.StepGuided` clears the analog LOS-rate filter state when the track becomes invalid, so reacquisition re-seeds from clean measurements instead of stale pre-loss rate memory.
- `ConfigBaker` includes role `dircm` in its post-bake load self-check.
- `AssertNoLabel` uses `OrdinalIgnoreCase`.

### c5 - New and strengthened exit-gate tests

See "Test inventory" for the final facts. New hardening world tests: full-power multi-missile causal DIRCM (aimed at B, aimed at A, aimed away, cloud-blocked on one leg), world ridge occlusion for both an IR seeker and a pod DIRCM with add/restore terrain refresh, overcast-above-5-km solar exclusion, multi-body hash coverage of sun/cloud (twins equal, values differ, clone parity), and section 26 IFOV persistence/legacy defaults/validation. GNC tests now prove gravity-comp recovery against never/still-jammed twins, PN delta for `NominalConstant` versus `MeasuredDoppler`, and an aircraft-versus-physical-flare `BuildRadiantScene` radiometric/kernel parity test. IR tests add real physical-beam zero-allocation loss/reacquire, real laser/mount geometry, a 100-run MIL and near-head-on AB IRCCM-on/off counterfactual, and gimbal-limit/kinematic slew-saturation break-lock coverage. Closed-loop world flights add intercept/CPA versus live MTV/spectral flares, `LoblFovOnly` handoff and active-flight copy/hash parity. Details and measured values are in the hardening test section.

## c3 calibration - exact production values

`ThermalSignatureModel.DefaultAircraft` changed fields (all others unchanged):

| Field | Value |
|---|---:|
| `NozzleIdleTemperatureK` / `NozzleMilTemperatureK` / `NozzleAfterburnerTemperatureK` | 450 / 600 / 840 K |
| `IntakeCompressorTemperatureK` | 630 K |
| `PlumeMwirPlumeMilWsr` / `PlumeMwirPlumeAfterburnerWsr` | 28.6 / 6371.0 |
| `PlumeSwirMilWsr` / `PlumeSwirAfterburnerWsr` | 2777.0 / 743.0 |
| `PlumeMwirContMilWsr` / `PlumeMwirContAfterburnerWsr` | 5.7 / 2857.0 |
| `PlumeAspectBase` | 0.35 (was 0.20) |
| `PlumeOcclusionStrength` | 0.999 (was 0.85) |

The plume references are scaled by `0.20/0.35` so tail-aspect products are unchanged; the higher aspect base raises the rear-quarter military plume only about 2.1x instead of 3.3x, which is what preserves the Gen 1 single-flare capture gate. Occlusion 0.999 hides the plume core head-on. `RecessedLoAircraft` is recalibrated to stay the lower-observable variant: nozzle 400/520/740 K; plume MIL SWIR 970, MWc 2, MWp 12; plume AB SWIR 160, MWc 1000, MWp 1700; aspect base 0.20; it inherits occlusion 0.999. `DefaultRocketMotor` is unchanged.

`IrSeekerSpec.Default(Gen2Rosette)` changed fields: `AcquisitionSnrThreshold=5.5`, `TrackSnrThreshold=2.75`, `NoiseEquivalentIrradianceWm2=5.0e-8`, `MwirBlipNoiseCoefficientWm2=4.2e-9`, `IfovRad=0.007`, `FieldOfViewRad/ScanFovRad=0.035`, `IrccmBrightnessJumpEta=1.2`. Gen 1 and Gen 3 defaults are unchanged: read NEI 5e-8 / 1e-10, BLIP 8e-11, acquisition 2.0, track drop 1.4, scan 0.05/0.035, IFOV 0.05/0.035, eta 1.5. Gen 2 remains cooled (`UncooledNoiseEquivalentIrradianceWm2=2e-5` when coolant is exhausted).

The `5e-8` figure is the read-noise floor reported by `EffectiveNei`; with the detector IFOV the BLIP term dominates: total effective noise is **5.295e-7 W/m2 at night** and **8.681e-7 W/m2 in daylight** for the Gen 2 defaults.

### Source intensities at the 5 km template (clean-window W/sr)

| Aspect | Nozzle | Plume | Skin/intake | Total SWIR | Total MWIR | R = MWIR/SWIR |
|---|---:|---:|---:|---:|---:|---:|
| AB tail M0.90 | SWIR 736.74, MWc 1558.36 (R 2.115) | SWIR 260.05, MWc 999.95, MWp 2229.85 (R 12.42) | SWIR 0.15, MWc 12.58 | **996.94** | **4800.74** | **4.815** |
| MIL tail M0.85 | SWIR 31.63, MWc 214.54 (R 6.783) | SWIR 862.61, MWc 1.77, MWp 8.88 (R 0.012) | SWIR 0, MWc 10.97 | **894.36** | **236.17** | **0.264** |
| MIL front M0.90 | - | SWIR 0.86, MWc 0.00, MWp 0.01 | SWIR 0.15, MWc 165.57 | 1.01 | **165.58** | - |
| AB front M0.90 | - | SWIR 0.41, MWc 166.57, MWp 2.23 | - | 0.41 | 168.80 | - |

AB tail split: MWIR_Cont 2570.89 = **53.55%**, MWIR_Plume 2229.85 = **46.45%**. AB nozzle alone remains above the 1.5 gate through 20 km (observed diag R 1.664 minimum over 1-20 km); the 840 K nozzle was chosen over 880 K because 880 K fell below 1.5 at 17-18 km.

### Gen 2 acquisition ranges (0.25 km sweep, night unless noted)

| Target/aspect | Pass max | First fail | SNR at max / first fail |
|---|---:|---:|---|
| MIL front M0.90 night | **6.50 km** | 6.75 km | 5.927 / 5.452 |
| MIL tail M0.85 night | **7.75 km** | 8.00 km | 5.558 / 5.174 |
| AB tail M0.90 night | **22.00 km** | 22.25 km | 5.642 / 5.466 |
| MIL front day | 5.25 km | 5.50 km | 5.593 / 5.055 |
| MIL tail day | 6.00 km | 6.25 km | 5.813 / 5.313 |
| AB tail day | 18.50 km | 18.75 km | 5.520 / 5.325 |

Requested bands: MIL front max 3.5-7.5 km, MIL tail 6-10 km, AB tail 14-22 km with pass at 22 and fail above. All met; no overshoot past 22.25 km. Deterministic boundary rows are in `artifacts/probe/final.txt` (ignored probe artifact).

### Gen 3 two-colour outcomes (defaults unchanged)

- MIL tail 3/6/9/12 km: Tone/Locked, SNR **62.10 / 14.07 / 5.68 / 2.90** (all at or above acquisition threshold 2.0), diag ratio **6.545 / 6.314 / 6.091 / 5.876**, `SpectralRejectedPrimitives=1` because the SWIR-rich MIL plume primitive is rejected while the nozzle and skin dwells are admitted. Max tracked range about 13.75 km (14 km SNR about 2.00 fails).
- AB tail 1-20 km: Tone/Locked, `rej=0` at every range; diag ratio 7.236 at 1 km, 5.403 at 9 km, 1.876 at 10 km, **1.664 at 20 km** (minimum over 1-20), 1.625 at 22 km, 1.549 at 26 km. SNR 9417 at 1 km, 62.25 at 10 km, 10.69 at 20 km, 8.21 at 22 km. The minimum 1.664 is 2.74x the maximum MTV ratio 0.608 and 0.164 above the 1.5 gate.
- Near-UV/fallback: day MIL tone at 2-8 km (8 km SNR 2.9-3.1), false at 10+ km (1.6-1.8); night MIL tail 6 km `RosetteFallback` SNR 14.3 versus day 6.1; night AB tail tracked 2-20+ km.

### Gen 1 outcomes (defaults unchanged except the aircraft signature)

- Head-on night M0.85/M0.90 with occlusion 0.999: 1 km SNR **0.048**, 2 km **0.012**, 2.5 km 0.007, 3 km 0.005: all below 0.1, Tone false, Searching. Blind.
- MIL tail night 2.0/2.5/3.0/3.5/4.0/4.5/5.0 km SNR **14.010 / 8.858 / 6.082 / 4.419 / 3.347 / 2.617 / 2.098**, all Locked; 5.25 km SNR 1.893 fails. Passes 2.0-5.0 km, first fail 5.25 km. Day 2.5 km SNR 2.101 true; 3.0 km 1.443 false.
- Single-MTV 100-run varied-release sweep (seed 12345): **93/100 captured** (>= 90 required), 7 survived, 0 lost, 100 ever locked with the calibrated fixture. The legacy MTV fixture (300/60/240) gives 87/100, which is why the fixture is calibrated alongside the ratio band below.

### Calibrated physical MTV fixture and ratio band

`FlareYaml` defaults for the `"mtv"` test asset are now selective continuum-dominated peaks `swir=400, mwir_cont=246, mwir_plume=0, lwir=100` W/sr (raw MWIR/SWIR = **0.615**). Gen 3 observed `diag.Ratio` is **0.608, 0.600, 0.593, 0.579, 0.559, 0.546, 0.533, 0.520, 0.508, 0.496, 0.484, 0.473** at 1, 2, 3, 5, 8, 10, 12, 14, 16, 18, 20, 22 km: inside 0.45-0.65 across the whole band and rejected (`rej=1`, Tone false) at every range. Gen 2 on it: SNR 450 at 1 km, 108.9 at 2, 46.9 at 3, 25.5 at 4, 15.8 at 5, 10.6 at 6, 5.6 at 8, 3.4 at 10 km. Gen 1 sees it at 1.5-3.25 km (SNR 11.14 down to 2.29), fails at 3.5 km (1.96), inside reticle range but outside far-band gates.

Honest caveat: a pure 2100 K greybody has raw MWIR/SWIR 0.271, below the requested 0.45-0.65 band; a CO2-core-heavy fixture (legacy 300/60/240) starts at raw 1.0 but atmospheric CO2 differential attenuation drags the observed ratio to 0.265 by 20 km. The continuum-dominated selective MTV spectrum is the physically appropriate blackbody-plus-CO2 flare model that keeps both source and observed ratios in band. The unchanged `"default"` fixture (120/60/300, raw 3.0) has observed ratio 1.492 at 1 km to 0.689 at 22 km and is rejected at all ranges; the `"spectral"` fixture (65/80/600, raw 10.462) is admitted 1-12 km (diag ratio 4.899 to 2.884).

### Gen 2 IRCCM recalibration (eta, EMA baseline tau and abruptness guard)

Two IRCCM defaults for **Gen 2 only** changed and one abruptness guard was added to the brightness trigger:

- `IrccmBrightnessJumpEta`: Gen 2 **1.5 -> 1.2** (Gen 1/Gen 3 remain 1.5).
- `IrccmBrightnessBaselineTauS`: Gen 2 **0.5 -> 0.10 s** (Gen 1/Gen 3 remain 0.5 s).
- New `IrccmBrightnessMinStepRatio` = **0.15** for every generation (dimensionless, validated in `[0, 1]`, `0` disables the guard). It is evaluated only where IRCCM is active: Gen 2 and Gen 3 `RosetteFallback`.

All other IRCCM parameters are unchanged (centroid step 0.5 deg, coast min/default/max 0.4/0.8/1.2 s, narrow gate 0.75 deg, post-coast hold 0.4 s).

Eta reason: against the calibrated lower-MWIR military target, eta 1.5 trips the brightness coast about 20 ms after flare ignition, after the flare has already contaminated the centroid and LOS-rate memory; the coast then propagates the contaminated rate toward the flare. eta 1.2 triggers on the earliest >20% energy rise while the rate memory is still the clean pre-ignition aircraft rate. Baseline tau reason: with the original 0.5 s EMA baseline, closed-loop live-afterburner closure raised the raw tracked energy faster than the baseline could follow and `sumTrack / baseline` reached 1.20 with **no flare present**, causing a false IRCCM coast (Gen 2 missed at CPA 17.58 m at a 1500 m launch).

Closure-ramp guard: tau alone cannot fix the false trigger. The EMA ratio for steady exponential growth is approximately `1 + tau * dlnE/dt`; as the missile accelerates, the growth rate rises until even a 50 ms baseline lags by more than 20%. In an accelerating-closure replica (AB tail, `R(t) = R0 - 0.5*a*t^2`, a about 256-260 m/s^2, dt = 1/120 s), every tau from 0.15 down to 0.05 still tripped at ratio 1.201-1.203 (for example tau 0.10 tripped at R = 514/671/803/925/1028/1212 m for R0 = 1000..4000 m). A fixed absolute raw-step floor was also not robust: closure raw one-tick steps are only 1.017-1.018 at the would-be trigger points but grow near endgame, and a 1.08 floor let the AB sweep capture 21/100 (fails) while 1.04-1.05 floors still allowed closure false trips. The shipped guard instead compares the raw-step excess with the EMA-lag excess. Alongside `sumTrack > eta * TrackIrradianceWm2` the trigger requires

`(sumTrack / E_raw_prev - 1) > IrccmBrightnessMinStepRatio * (sumTrack / TrackIrradianceWm2 - 1)`

where `E_raw_prev` is the new hashed/validated state field `TrackInstantIrradianceWm2`, the unsmoothed tracked in-gate energy of the previous tracked tick (set alongside `TrackIrradianceWm2` on acquisition/reacquisition/lock updates, zeroed with the track, finite/non-negative, zero without a track and positive when Locked). Smooth closure gives raw-excess/EMA-excess of about `dt/tau` (0.08-0.10 for Gen 2), below 0.15 at any closure rate; flare ignition gives at least 0.42 on the trigger tick. The IR state block grows from 255 to **263 bytes** by the added `f64`; no format tag is added. All three generations populate and validate the field because the state layout is shared, but only Gen 2 and Gen 3 fallback evaluate the guard.

Measured deterministic 100-run MIL sweep (seed 12345, one MTV flare, heading 150-179 deg, calibrated fixture): at eta 1.5 / tau 0.5 **65 captured**, 34 survived, 1 lost, 100 coasted, 100 brightness jumps, 31 centroid jumps, 85 locked finally; at final eta 1.2 / tau 0.10 / guard 0.15 **2 captured, 98 survived, 0 lost, 100 coasted, 100 brightness jumps, 29 centroid jumps, 90 locked finally**. Counterfactual IRCCM-off (eta 1e8, centroid step 0.5 deg): **100 captured**, 0 survived, 0 coasted. At the same final defaults the AB-heading 150-179 sweep has 10 captured / 90 survived / 0 lost / 21 coasted / 13 brightness jumps / 15 centroid jumps / 89 locked finally; other flare peaks (SWIR 400 with MWc 310/370/450) give AB on-capture 9/9/6. The separate near-head-on AB on/off sweep in the test section demonstrates that an un-IRCCM-protected Gen 2 is seduced by the flare while the protected seeker is not.

Guard validation on the frozen build: accelerating-closure replicas for R0 = 1000/1500/2000/2500/3000/4000 m all report zero brightness triggers, zero coasts and final Locked (EMA ratio still peaks 1.491-2.027 near R about 250 m, but the raw-excess fraction stays at or below about 0.10 < 0.15); constant-speed ramp 2000 m closing 600 m/s also yields zero coasts. Ignition trace at dt = 0.01 s with a co-located flare: MIL headings 150/160/165/170 trigger brightness on tick 1 (raw-to-total steps 2.02/1.38/1.25/1.20), MIL 179 and AB 179 on tick 2 (raw steps 1.133/1.101, EMA ratios 1.313/1.227); the centroid branch is intact.

## API / persistence summary

- `IrSeekerSpec.IfovRad` (defaults 0.05 Gen 1/bare, 0.007 Gen 2, 0.035 Gen 3), `ScanFovRad` init alias of persisted `FieldOfViewRad`, `TrackDropSnrThreshold` init alias of `TrackSnrThreshold`. `Validate` requires finite `IfovRad > 0` and `<= ScanFovRad`.
- `IrccmBrightnessMinStepRatio` (default 0.15, validated `[0,1]`, `0` disables) and `IrccmBrightnessBaselineTauS` are C# `IrSeekerSpec` knobs only: they are not YAML keys and are not persisted in section 24/26. Every baked or loaded asset uses the per-generation code defaults (Gen 2 tau 0.10, eta 1.2, guard 0.15; Gen 1/Gen 3 tau 0.5, eta 1.5, guard 0.15). `EoIrPersistence` still carries exactly 33 `f64` values / 268 bytes in section 24; `IfovRad` is the only new optional persisted detector value (section 26).
- Kernel gates (scan window, narrow coast gate clamp, reticle radius normalization, gimbal/centroid loss bounds, lamp-pull FOV test, state validation) use `ScanFovRad`; target-plane and near-UV background optical requests use `IfovRad`.
- Section 24 stays 268 bytes / 33 doubles. Optional role-local **section 26** header `id=26 (u16), flags=0, version=1, reserved=0, length=8` carries one little-endian `f64 ifov_rad` in `(0, 0.5]`, written after section 24/25 only when the effective IFOV differs from the generation default. Loading requires an ordnance with an existing IR seeker; a legacy section-24-only pack loads with the generation default, except a persisted legacy `field_of_view_rad` narrower than that default falls back Ifov to the persisted scan value. YAML accepts `ifov_rad`, `scan_fov_rad` (alias of legacy `field_of_view_rad`) and `track_drop_snr_threshold` (alias of legacy `track_snr_threshold`); authoring both names of a pair throws `InvalidDataException`. Existing configs are untouched and the config-set hash is unchanged.

## Test inventory and measured new-test evidence

Baseline `faa3585`: 924 total, 920 passed, 0 failed, 4 skipped. Current tree: **941 total, 937 passed, 0 failed, 4 skipped** (+17 facts/cases; the 4 skips are pre-existing CSV-driven facts). Final gate logs are appended below after all writers stopped.

### DIRCM and world hardening (`DircmTests.cs`, `Phase4BHardeningWorldTests.cs`)

- `DircmTests` 23/23: lamp/laser/cue/slew/jitter/attenuation behaviour, cued-victim diagnostics, zero allocation, and the hardening assertions that a `PowerW=0` emitting beam keeps `Valid=true`/`Emitting=true` with zero delivered energy despite strong pre-baked irradiance, and that the dense-cloud clear control's receiver link delivers the real front-dome/MWIR value (>5 W/m2) while the pre-baked cued-victim value is larger (stored cue cosine 1 versus actual oblique dome); receiver-band output equals the kernel diagnostics within 1e-12.
- `FullPowerDircmLaserDazzlesOnlyTheSeekerItActuallyIlluminates`: 1000 W MWIR laser on a yaw-pi DIRCM pod against two Gen 2 missiles 50 m apart on a common target. Warm-up idle: both Locked. Cue on B: B `Lost`/`Dazzled=true` with jam >=1e-3 W/m2 and no tone, A `Locked`/`Dazzled=false`/jam exactly 0. Release/re-cue on A: A dazzled/Lost, B stays Locked with zero jam. Update same token to aim 15.6 deg above -X (still Valid/Emitting with pre-baked MWIR >1 W/m2): neither is dazzled or jammed. Add dense receiver-side cloud on pod-to-B leg: `BlockedByClouds && BlockedByAttenuation`, beam `Emitting=true`, cued `Valid=false`; B remains Locked/unjammed (its target LOS passes below the cloud), A undazzled.
- `WorldTerrainOccludesOrdnanceIrSeekerAndPodDircmAndSetTerrainRefreshes`: planar world, afterburning target, Gen 2 missile and yaw-pi DIRCM pod warm to Locked/Valid/PathEvaluated/no obstruction. `SetMultiBodyTerrain(mid-ridge at x=2000..2100 below 6 km)`: next tick missile `Lost`, no tone, PrimitivesInField=0; pod beam `Valid=false`, `Emitting=true`, PathEvaluated with `BlockedByObstruction`, `Obstruction=Terrain`. Restoring `PlanarTerrainService`: missile Locked/tone and pod Valid/Emitting again.
- `OvercastDeckAboveFiveKilometresBlocksWorldSolarPrimitiveExclusion`: clear world with low-elevation sun near +X boresight gives `SunExcluded=true`, Searching, no tone/dazzle. Installing a dense cloud deck entirely above 5 km (x 11-16 km, z 6-10 km) across the true solar ray gives `SunExcluded=false`, Searching, no tone/dazzle, SNR 0. The old fixed 5 km stand-off would have bypassed this deck.
- `MultiBodyHashCoversSunDirectionAndCloudFieldDigest`: twin worlds equal; changed sun direction differs from baseline and from another sun; identical cloud fields equal; changed LWC digest differs; no-cloud versus cloud differs; `CloneForScratch` hash equals source.
- `IrSeekerIfovSection26RoundTripsAndLegacySection24UsesGenerationDefault`: legacy Gen 2 bake has no section 26 and loads Ifov .007/Scan .035/acq 5.5/track-drop 2.75; custom `ifov_rad .0065`, `scan_fov_rad .035`, `track_drop_snr_threshold 2.8` emits deterministic 268-byte section 24 plus section 26 (flags 0, version 1, length 8, little-endian .0065) and round-trips; IFOV above scan, IFOV 0, and duplicate `field_of_view_rad` + `scan_fov_rad` throw `InvalidDataException`.

### GNC / kernel (`Phase4BGncTests.cs`, `Phase4BIrKernelTests.cs`)

- Unjam/gravity-comp recovery: added `neverJammed` and `stillJammed` replayed controls. On the jam tick the jammed missile's velocity offset versus its twin is +0.006819854 m/s, pitch command offset +0.15223 rad/s, fin offset +0.010214 rad, per-tick dz deviation +0.006820 m/s. On release the command returns to within 0.000776 rad/s and fin within 0.000947 rad of the twin, per-tick dz deviation shrinks 6.8x to 0.000997 m/s; over four further ticks the velocity offset shrinks monotonically 0.004654 -> 0.003340 -> 0.001907 -> 0.000380 m/s (<0.0005 and <jam/10), while the still-jammed twin grows to +0.022921 m/s. Absolute z is not asserted to return above its pre-jam value because the PN turn keeps accelerating it downward; recovery is proven against the twins. Active sensors restored; invalid masks still throw.
- `ClosingSpeedSource` cold start with identical track/rate/measured 350 m/s: `NominalConstant` uses authored 500 -> `HobsLatched=true`, command +0.593464 rad/s, dvz -0.055064; `MeasuredDoppler` uses 350 -> fails PN closure handoff, `HobsLatched=false`, pre-handoff acquisition turn -1.418971 rad/s (= -5 acos(0.96)), dvz -0.126656. Attribution controls: NominalConstant(measured 350) equals MeasuredDoppler(350) exactly; NominalConstant(measured 0) equals NominalConstant(measured 350); MeasuredDoppler(measured 0) reproduces nominal 500. Latched PN-versus-PN: commands +0.591625 versus +0.413563 rad/s (difference 0.17806, ratio 1.43), fins +0.035841 versus +0.023971 rad, two-tick vz differs by 0.008 m/s.
- `AssertNoLabel` uses `OrdinalIgnoreCase` for member and type names.
- `BuildRadiantSceneAircraftAndPhysicalFlareRadiometricParity`: real plume-only default-aircraft thermal source at 1500 m abeam and real physical flare ballistic at t=1.0 s with equal peaks/area/radius spawned together; independent `ThermalSignatureModel.EvaluatePrimitives` and `BallisticDefinition.EvaluateRadiantPrimitive` oracles match the private scene scratch exactly across position/velocity/area/radius/opacity/all bands; scene has exactly two primitives and aircraft versus flare `RadiantPrimitive`s are bit-identical in every physical field despite different entity kinds/factions/owners. Gen1/Gen2/Gen3 kernel runs on each primitive alone give identical state hash bytes, estimate, tone and diagnostics. This test reflects on the private `BuildRadiantScene`/`eoIrPrimitiveScratch` names and current `[flare, aircraft]` scene order.

### IR seeker exit tests (`IrSeekerTests.cs`, 29/29)

- Defaults/validation updated for Gen2 Acq 5.5/Track-drop 2.75/NEI 5e-8/BLIP 4.2e-9/Ifov .007/Scan .035, eta 1.2, baseline tau 0.10, min-step ratio 0.15; Gen1/Gen3 unchanged eta 1.5/tau 0.5 and all expose min-step 0.15. Ifov `.05/.007/.035`; invalid IFOV 0/negative/NaN/Inf/above scan and invalid min-step -0.01/NaN/>1 throw. State hash test asserts **263 bytes** and varies `TrackInstantIrradianceWm2`; reset/finite validation covered. Gen1 and Gen3 defaults/knobs remain as documented.
- Calibrated MTV fixture and ranges measured above: Gen1 varied-release capture **93/100** (7 survived, 0 lost); head-on M0.85 1/2 km SNR 0.048/0.012; night tail 4.0/5.0 km SNR 3.347/2.097 true, 5.5 km 1.716 false; day 2.5 km 2.101 true, 4.0 km 0.794 false. Gen2 AB tail SNR at 14/18/22/22.25/22.5/23/26/30/40 km: 18.736/9.761/5.642/5.466/5.297/4.978/3.496/2.277/0.903. Coolant exhaustion NEI jumps 5e-8 -> 2e-5 (400x), SNR 16.980 -> 0.449, Locked -> Lost, irradiance unchanged. Gen3 MIL and AB values in the tables above.
- Gen2 IRCCM MIL sweep (100 runs, seed 12345): on captured **2**, survived **98**, lost **0**, coasted **100**, brightness jumps **100**, centroid jumps **29**, locked finally **90**; off captured **100**, survived 0, lost 0, coasted 0. Counterfactual AB sweep uses headings 178-180 deg where the target is genuinely afterburning (2.5 km heading 178 deg: AB MWIR about 406 W/sr versus MIL about 165) and the flare can compete: on captured **4**, survived **96**, lost **0**, coasted **100**, bright **100**, cent **74**, locked final **65**; off captured **98**, survived **2**, lost 0, coasted 0, locked final 100. Deterministic h165/R0 2500/release 0.6 s: on = one coast/79 coast ticks/one brightness trigger, ends Locked on aircraft (error aircraft 0.021 deg, flare 4.606 deg, max aircraft error 0.123 deg); off = zero triggers, captured on flare (aircraft error 4.585 deg, flare 0.003 deg). Pure-centroid test rewritten to an offset emitter vanishing (energy falls, raw step 0.5, EMA gate and abruptness guard both silent; centroid snaps about 0.95 deg and only centroid-jump triggers).
- Gimbal stop (`GimbalStopBreaksLockOnGen2AndGen3WithoutDircmBeams`, zero beams): Gen2 `GimbalAtLimit=true` on Locked ticks 1259-1351 (93 ticks), gimbal pinned 51.57 deg; Lost at tick 1352 as target LOS reaches 53.51 deg and residual sliver SNR 1.85 falls below track 2.75. Gen3 flag true on ticks 1730-1881 (152), pinned 60.00 deg; Lost at 1882 at target LOS 62.02 deg (2.02 deg outside gate), SNR 0. Control with `GimbalLimitRad=1.4` stays Locked all 2300 ticks with gimbal past the default stop.
- Slew saturation (`SlewSaturationOnFastCrossingBreaksLockOnGen2AndGen3WithoutDircmBeams`, zero beams): Gen2 `SlewSaturated=true` on Locked ticks 3-4 (SNR about 423), gimbal reached only 2.10 deg of 51.57 deg; Lost at tick 5 at target LOS 4.29 deg (offset 2.19 deg > 2.006 deg FOV). Gen3 flag true on Locked ticks 4-6 (SNR about 602), gimbal 3.98 deg of 60 deg; Lost at tick 7 at LOS 5.99 deg (offset 2.01 deg > FOV). Both never hit `GimbalAtLimit`, with zero IRCCM triggers/coast. Note the per-tick flags are true on the last Locked ticks and clear on the first Lost tick because track validity fails before slew is commanded; the tests assert flags on the preceding Locked ticks and Lost on/after them.
- Zero allocation gate: `SteadyStateEvaluationIsZeroAllocation` now drives real active full-power physical DIRCM beams through the receiver link, real loss/reacquire cycles and mid-run unmount check (`GimbalLimitRad=0` after warm-up) with a real laser mount attitude; asserts 0 B / unchanged Gen0 and nonzero lost ticks/reacquired edges. `EoIrEnvironmentTests` 19/19 passes with head-on occlusion range `[0.5, 1.0]` (measured 0.999) and recalibrated LO variant assertions.

### Closed-loop world flights (`Phase4BEoIrAssetTests.cs`, 19 cases: 13 facts + 2 theories x 3)

Geometry: synthetic airframe target, 5 km altitude, 220 m/s, throttle 0.85; motorized 85 kg IR missile (+4 s boost), analog rate loop, nominal closing 800 m/s, 12 m proximity warhead, 2 m target radius, 1500 m stern launch, seed 1234.

| Case | Result | Swept CPA |
|---|---|---:|
| Gen1 AB baseline, armed | destroyed tick 441, fuze + destroyed events | 8.10 m |
| Gen1 no-warhead flyby | target alive | 7.33 m (min range 7.94 m) |
| Gen2 AB baseline, armed | destroyed tick 441 | 8.76 m |
| Gen2 no-warhead flyby | target alive | 8.11 m (min range 8.74 m) |
| Gen3 AB baseline, armed | destroyed tick 441 | 8.76 m |
| Gen3 no-warhead flyby | target alive | 8.11 m (min range 8.74 m) |

- MTV salvo (calibrated fixture, four flares, trigger 1100 m, +Y ejection 15 m/s, release span 0.24 s): Gen1 AB baseline killed at 8.10 m but seduced salvo run is not destroyed, no fuze, both alive at tick 900, swept CPA **87.43 m**, first loss tick 427, final Lost/no tone, zero IRCCM coast. Gen3 AB rejects the same salvo: destroyed tick 441 with identical **8.76 m** CPA, max primitives in field >=7 (three target + four flares), max spectral rejected >=4, zero coasts, continuous tone/lock.
- Gen2 MTV counterfactual against non-afterburning target (four flares, trigger 900 m, +Y ejection 45 m/s, release span 0.08 s): MIL baseline destroyed at **7.13 m**, zero coasts; IRCCM-on destroyed tick 441 at **7.00 m** with one brightness-triggered coast at tick 268; IRCCM-off (`irccm_brightness_jump_eta=1e9`, `irccm_centroid_step_rad=0.5`) captured, both alive at tick 900, swept CPA **78.78 m**, zero coasts ever.
- Gen3 spectral seduction against non-afterburning MIL target: baseline destroyed tick 441 at **6.92 m**; MTV salvo destroyed at **6.92 m**, all four MTV rejected, zero coasts; spectral salvo (SWIR 65/MWc 80/MWp 600/LWIR 80) seduces: not destroyed, both alive at 900, swept CPA **108.70 m** (min range 108.73 m), first loss tick 429, final Lost/no tone, all four spectral flares admitted (max spectral rejected <=1 from the target's own MIL plume), LOS pulled >1 deg off target. Against the brighter AB target the same spectral salvo still killed at 8.60 m (slightly perturbed from 8.76 m), so capture is honestly demonstrated against the dimmer MIL target.
- LoblFovOnly (Gen3 AB): nominal on-boresight with wide default cone (pi/3 rad) destroyed tick 441 at **8.76 m**, identical to omniscient baseline, clean fuze/destroy events and nonzero steering commands. Off-boresight target 1.5 deg off body +X (y = 1500 tan 1.5 deg = 39.27 m, inside Gen3 2.0 deg scan FOV) with authored `handoff_cone_rad=0.017` (0.974 deg): `lobl_fov_only` Locked/tone on tick 1 at **1.501 deg**, commanded rates exactly **0** for the whole flight, never latched, max |Vy| <1e-3 m/s, kept toning out to **42.33 deg** at tick 385 before losing at 387, target alive/both alive at 900, swept CPA **322.95 m**. Positive control `omniscient_hobs` with the same 0.017 rad cone turns in (yaw about 0.13 rad/s), reaches 0.93 deg by tick 19, latches at **tick 25**, kills at tick 441 with swept CPA **9.33 m**.
- `CloneSnapshotAndStateHashKeepActiveGuidedEoIrStateInLockstep`: live Gen2 MIL-target flight with four MTV flares released at 900 m; snapshot 12 ticks into the salvo with four burning flares, actively toning/coasting seeker and non-default EO/IR environment (below-horizon sun `(0,0,-1)`, remote cloud volume). `CloneForScratch` and snapshot-restored worlds reproduce the source's byte-identical 32-byte hash at clone time and after **90 lockstep ticks**: seeker state/diagnostics, published `OrdnanceTrackEstimate`, ordnance/guidance state, airframe state/kills and every flare ballistic state (position, velocity, flight time, intensity, active). All three hashes remain identical and differ from the snapshot hash; flare clocks advance about 0.1 -> 0.86 s and all four remain burning.
- Section-26 persistence: explicit Gen3 `scan_fov_rad .04`/`ifov_rad .012` keeps section 24 268 bytes/33 doubles with `.04` in the legacy scan slot and adds an 8-byte section 26 `.012`; round-trip gives Scan .04/Ifov .012 and deterministic bake. Unmodified Gen2/Gen3 packs emit section 24 only and load with defaults .007/.035; explicit IFOV equal to default emits no section 26. A simulated legacy section-24-only `.033` Gen3 pack (section 26 stripped, header repaired) loads with scan gate .033 and IFOV clamped to .033; legacy Gen2 keeps .007. Malformed authoring (IFOV above scan, zero IFOV, duplicate scan keys, `ifov > scan_fov`) is rejected.
- Closed-loop live-AB no-flare baseline robustness after the final guard (separate probe, seed 1234): launch ranges 1000/1200/1500/2000/2500/3000/4000 m all destroy the target with swept CPA **8.22 / 8.40 / 8.76 / 10.13 / 12.18 / 11.84 / 10.11 m** and **zero brightness triggers**. Residual single coasts at 1000/1200/2500/4000 m are centroid-jump coasts in the last 1-3 ticks before impact; 1500/2000/3000 m are completely clean. Target speed variants at 1500 m (120/160/220 m/s) all kill at 8.06/8.95/8.76 m. This is the evidence that closed the false-coast defect introduced by the first eta-only calibration.
- Existing world gates updated honestly: `WorldIrSeekerAcquiresAuthoredThermalTargetAndEmitsNominalConstantTrack` now uses the stable synthetic airframe with calibrated AB tail and motorized missile; Gen2/Gen3 lock tick 1; Gen1 is asserted as Searching on tick 1 at 3 km (SNR **1.53** < 2.0) and first locks only as closure raises SNR (tick about 102 in probe; asserted within tick 1..180). After one guidance tick the published track is angle-rate/nominal-constant with zero position/velocity, SWIR/MWIR masking per generation and Gen3 AB ratio >=1.5 with zero rejected primitives. `IrSeekerYamlSection24RoundTripsAllKnobsAndRejectsInvalidOptions` still requires 268 bytes/33 doubles, and now also asserts the normalized `.033` legacy scan produces Ifov `.033` and a section-26 `.033` payload while the kind default remains `.035`.
- `WarmedWorldIrSeekerAndDircmTicksAreZeroAllocationAndDeterministic` showed a one-off 3064-byte allocation while a production rebuild overlapped its run; it passed on every subsequent full-suite run including the final frozen-tree run. The final gate is run at least twice on the frozen tree to confirm.

## Gates

All writers stopped before these runs. Commands were run from the repository root on the frozen working tree; logs are under the ignored `artifacts/logs/` directory.

| Gate | Command | Result |
|---|---|---|
| Formatting | `dotnet format --verify-no-changes --no-restore` | exit 0 (the usual benign workspace-load warning only). Earlier the full formatter had flagged one comment-inside-argument-list layout in `IrSeekerTests.cs`; that comment was moved above the helper and the file normalized to LF so the check passes without mixed line endings. `git diff --check` exit 0. |
| Release build | `dotnet build -c Release -m:1` | Build succeeded, **0 Warning(s), 0 Error(s)**. |
| Release tests (normal) | `dotnet SimTests/bin/Release/net8.0/Skydwell.XunitRunner.dll SimTests/bin/Release/net8.0/SimTests.dll` | final runs after the last edit: **total=941 passed=937 failed=0 skipped=4** (30.5 s and 32.2 s wall). Four more consecutive full runs on the same source before the comment-only formatting move also passed 937/0/4 (runs 2-5). |
| SIM_INVARIANTS build | `dotnet build -c Release -p:SimInvariants=true -m:1` | Build succeeded, **0 Warning(s), 0 Error(s)**. |
| SIM_INVARIANTS tests | same runner with invariant-enabled assemblies | **total=947 passed=943 failed=0 skipped=4** (37.5 s / 34.0 s wall; six added invariant facts compile in, four CSV skips remain pre-existing). |
| Restore normal artifacts | `dotnet build -c Release -m:1` | Build succeeded, 0 warnings / 0 errors; leaves normal Release binaries in place. |
| Config verification | `dotnet run --project SimCli -c Release --no-build -- verify-configs configs/` | exit 0, `atmospheres=1 terrains=1 config-set-hash=0x0e611e8b752f5590 airframes=3`; `configs/` has zero changes. |

Pre-existing flaky gate disclosure: the first full normal run immediately after formatting reported `Apg66ConfigTests.MountedApg66RwsMprfAndLprfSwitchCleanlyWithZeroWarmAllocations` failed with a transient 3600-byte allocation on the measuring thread (unrelated RF APG-66 test, no production RF code changed by this pass). It passed in 20/20 isolated fresh-process repetitions and in every subsequent full-suite run (runs 2-7, including both final normal runs and the invariant run). `WarmedWorldIrSeekerAndDircmTicksAreZeroAllocationAndDeterministic` showed a one-off 3064-byte allocation while a production rebuild overlapped a teammate's run and passed in every frozen-tree run. Both are recorded as observed intermittent allocation-counter noise, not suppressed or retried inside the tests.

Artifacts/log evidence: `hardening-final-format2.log`, `hardening-final-build.log`, `hardening-final-run6.log`, `hardening-final-run7.log`, `hardening-final-invariants-build.log`, `hardening-final-invariants-run.log`, `hardening-final-build-normal.log`, `hardening-final-verify-configs.log` (ignored, not committed). The production-definition probe evidence is `artifacts/probe/final.txt` (ignored).

## Independent review and closure

(To be completed: review request ID, run ID, outcome ID, reviewed SHA, findings and fixes, final approved report commit, Moldarium batch/closure IDs.)
