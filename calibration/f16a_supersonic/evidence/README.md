# B2 tuning evidence — `f16a-supersonic` profile (Track B2 / task-6)

Test-side engineering exercise only. These artifacts are tuning **review evidence**, not a flight
clearance, MIL-STD handling-qualities claim, structural/G-LOC analysis or a promoted gain. The
generated supersonic airframe is an engineering estimate (`calibration/f16a_supersonic/SOURCES.md`).
No file under `configs/` or `SimCore/` was modified by this task, and no candidate was promoted.

## Identity and files

- Tuning spec: `calibration/f16a_supersonic/f16a-supersonic.tune.yaml` (strict schema version 1, profile `f16a-supersonic`).
- Frozen baseline id: `f16a-supersonic-derived-vI`.
- Airframe YAML: `calibration/f16a_supersonic/generated/f16a_supersonic.yaml`
  SHA-256 `2c8dbd2593c3ce38d554360dfb673274f3fc0698fa749c184a29d5f3d90c8333`.
- Baked airframe pack: `f16a_supersonic.simdef`
  SHA-256 `1a19fefeb96ebc52b184b1ae65115ba191612c50c8eb426b2b84993c2aeb2d91`.
- Atmosphere pack: `standard-atmosphere.simdef` from `configs/standard-atmosphere.yaml`
  SHA-256 `9a805b4b2ac760697a8f6f1d212c1020402dc23b4f91b05a42fac1d130837824`.
- Gross mass: 9300 kg (fueled airframe; `mass_scale` is not supported for this profile and is not used).
- Controller: `generic-fbw`, 7 bounded authored-anchor parameters (defaults equal authored values):
  `roll_damping_s` (`damping.roll_s` 0.35), `yaw_damping_s` (`damping.yaw_s` 1.20),
  `pitch_damping_s` (`damping.pitch_s` 2.40), `pitch_tail_exponent` (`gain_schedule.exponent` 1.0),
  `lateral_tail_exponent` (`lateral_gain_schedule.exponent` 0.0), `pitch_proportional`
  (`load_factor.proportional_lin` 0.07), `pitch_integral` (`load_factor.integral_per_s` 0.30).
  Bounds: roll 0.15–0.90 s, yaw 0.50–3.00 s, pitch damping 0.80–6.00 s, pitch tail 0.0–1.20,
  lateral tail 0.0–1.00, proportional 0.02–0.25, integral 0.05–1.50 /s.
- Scenario suite: 17 train + 12 held-out conditions, all unique (protocol, altitude, Mach, trim,
  throttle, settle, duration, target load factor and stick history); train seeds 1101–1117, holdout
  seeds 2101–2112.
- Evaluation: `dt_s: 0.008333333333333333`, `late_window_s: 1.0`, `settle_band_fraction: 0.05`,
  `reversal_settle_band_g: 0.5`.
- Gates: 36 declared hard rules plus built-in validity (`state_finite`, `aero_flags_none`, all
  metrics finite), lexicographic validity → envelope → handling → non_regression.
- Soft cost: 22 terms; search hybrid, budget 40, 2 restarts, tolerance 0.005, seed 20261222,
  `screen_candidates: 6`, spec `workers: 1`.
- Outputs: `tuning/report.md`, `tuning/summary.json`, `tuning/scenarios.csv`, `tuning/trials.csv`,
  `tuning/sensitivity.csv`; known-bad matrix `known_bad_gate_matrix.csv`, raw `eval --set` stdout
  under `known_bad/*.stdout.txt`, parsed summary `known_bad/known_bad_summary.json`.

## Commands

```text
dotnet calibration/tools/AircraftTuner/bin/Release/net8.0/AircraftTuner.dll validate-spec calibration/f16a_supersonic/f16a-supersonic.tune.yaml
dotnet calibration/tools/AircraftTuner/bin/Release/net8.0/AircraftTuner.dll eval calibration/f16a_supersonic/f16a-supersonic.tune.yaml
dotnet calibration/tools/AircraftTuner/bin/Release/net8.0/AircraftTuner.dll tune calibration/f16a_supersonic/f16a-supersonic.tune.yaml
# determinism repeat (four workers; reports are worker-independent):
dotnet calibration/tools/AircraftTuner/bin/Release/net8.0/AircraftTuner.dll tune calibration/f16a_supersonic/f16a-supersonic.tune.yaml --out-dir artifacts/b2-scratch/tune-repeat --workers 4
# known-bad matrix (runs eval --set per candidate; raw stdout saved under this directory):
python artifacts/b2-scratch/run_known_bad.py calibration/f16a_supersonic/evidence/known_bad
```

`validate-spec` returns 0: raw assets baked and loaded, frozen hashes matched, default candidate
equals authored control, baseline accepted by every train, corner and held-out rule.

## Tuning result

Wall-clock on this host (not recorded in the report files): final `tune` with the spec's default
`workers: 1` ≈ 13.3 s; repeat with `--workers 4` ≈ 12.8 s; known-bad runner (22 `eval` invocations)
≈ 51 s.

| Quantity | Frozen baseline | Tuned winner (candidate index 12) |
| --- | ---: | ---: |
| roll_damping_s | 0.35 | **0.5375** |
| yaw_damping_s | 1.20 | **1.95** |
| pitch_damping_s | 2.40 | 2.40 (anchored) |
| pitch_tail_exponent | 1.0 | 1.0 (anchored) |
| lateral_tail_exponent | 0.0 | 0.0 (anchored, bound hit min) |
| pitch_proportional | 0.07 | 0.07 (anchored) |
| pitch_integral | 0.30 | 0.30 (anchored) |
| performance cost P | 12.48888561637908 | **9.460892290849959** |
| regularization cost R | 0 | **0.30500000000000005** |
| total P+R | 12.48888561637908 | **9.765892290849958** |
| R/(P+R) share | 0% | **3.123%** (in the declared 1–5% calibration band) |

Status: `train_feasible_holdout_passed_no_promotion`; `evaluations used: 40 / 40`; winner index 12;
`recommended for separate review: True`; `no files under configs/ were written; no gain was promoted`.
The winner passes all 17 nominal train cases, all 6 configured corners on all 17 train cases
(17 × 7 = 119 train/corner conditions) and all 12 held-out cases; no winner row fails.

Regularization `R = Σ weight_i · (unit_i − default_unit_i)²` at the winner is roll
`2.0 × 0.25² = 0.125` plus yaw `2.0 × 0.30² = 0.18` = 0.305; other parameters are at their defaults.
Per-parameter weights are roll 2.0, yaw 2.0, pitch damping 2.0, pitch tail 4.0, lateral tail 4.0,
proportional 3.0, integral 3.0. The soft weights were sized so baseline P = 12.49 and winner
P = 9.46 (O(1–10)); calibration history: initial weights gave baseline P = 15.61, winner P = 11.83,
R = 0.305, share 2.51% (already in band); all soft weights were then scaled by 0.8 to make winner P
< 10, keeping the same winner and moving the share to 3.12%. No cost value is hand-edited: P, R and
total come directly from the tuner's report.

What the optimizer did: it raised roll and yaw damping from 0.35/1.20 s to 0.5375/1.95 s. That
removes baseline late-window roll/yaw/sideslip limit-cycle crossings (mostly 2 → 0/1), lowers
sideslip peaks and roll/yaw peak rates and shortens roll/sideslip settling. Pitch terms stayed
anchored because pitch changes either raised P or failed fixed gates (see sensitivity in
`tuning/sensitivity.csv`): decreasing pitch damping raised the lift-limited pull overshoot ratio
above 0.65; increasing it produced a 3rd elevator sign flip on reversal; decreasing proportional
gain failed reversal settling (2.108 s > 2.0 s); changing integral failed reversal count or
overshoot. `trials.csv` feasible candidates include the baseline and several roll/yaw- and
tail-shape variants; none beats index 12's total. The sensitivity rows and 40 evaluations are
deterministic.

### Baseline vs winner aggregate handling (max over all 131 evaluated conditions)

| Metric (worst observed) | Baseline | Winner | Hard limit |
| --- | ---: | ---: | ---: |
| alpha_deg_peak_abs (deg) | 21.673 | 21.672 | 27.0 |
| load_factor_max (g) | 9.285 | 9.285 | 10.30 |
| load_factor_min (g) | −3.319 | −3.318 | −4.00 |
| pitch_rate_dps_peak_abs | 26.169 | 26.170 | 45.0 |
| roll_rate_dps_peak_abs | 207.408 | **148.666** | 240.0 |
| yaw_rate_dps_peak_abs | 51.623 | **44.642** | 80.0 |
| sideslip_deg_peak_abs | 9.669 | **7.849** | 14.0 |
| load_factor_overshoot_ratio | 0.564 | 0.564 | 0.65 (pitch_pull) / 0.25 (reversal, loaded pull) |
| slew_saturation_fraction | 0.122 | 0.115 | 0.20 |
| surface_saturation_fraction | 0 | 0 | 0.02 |
| late load / pitch / roll / yaw / sideslip / alpha zero crossings (max) | 0/2/2/2/2/1 | 0/2/2/1/1/1 | 2 each |
| late pitch / load amplitude ratios (max) | 0.096 / 0.095 | 0.096 / 0.095 | 0.15 / 0.12 |

Representative roll/yaw changes (nominal train or held-out condition; `*` = held-out):

| Condition | roll peak dps (base → winner) | roll late ZC | yaw late ZC | sideslip peak deg | sideslip late amp |
| --- | --- | --- | --- | --- | --- |
| train_opposite_stick_11km_m200 | 195.8 → 142.5 | 2 → 1 | 1 → 0 | 1.84 → 1.22 | 0.0055 → 0.0005 |
| train_roll_pulse_11km_m090 | 62.0 → 46.9 | 0 → 0 | 1 → 0 | 1.80 → 1.71 | 0.0133 → 0.0050 |
| train_yaw_doublet_11km_m195 | 54.6 → 34.1 | 1 → 2 | 2 → 1 | 9.47 → 7.78 | 0.0033 → 0.0001 |
| train_yaw_doublet_4p6_m110 | 55.4 → 35.4 | 2 → 1 | 1 → 1 | 9.57 → 7.81 | 0.0044 → 0.0005 |
| train_loaded_rolling_pull_11km_m195 | 137.8 → 102.5 | 2 → 0 | 1 → 0 | 1.04 → 1.18 | 0.0003 → 0.0003 |
| holdout_opposite_stick_highq_4p6_m110* | 148.4 → 113.1 | 1 → 1 | 2 → 1 | 1.76 → 1.22 | 0.0060 → 0.0007 |
| holdout_roll_pulse_lowq_11km_m088* | 60.7 → 46.1 | 1 → 0 | 1 → 0 | 1.90 → 1.79 | 0.0140 → 0.0053 |
| holdout_yaw_doublet_11km_m202* | 45.4 → 28.9 | 1 → 0 | 2 → 1 | 8.69 → 7.10 | 0.0027 → 0.0001 |

## Full −1 → +1 pitch reversals (−3 g → +9 g shaped step)

The FBW load-factor law shapes stick pitch to a load-factor command. With `trim: untrimmed`,
`basePitch = 0` and controls start uninitialized, so stick −1.0 gives the exact shaped `before`
−2.976159 g and the recovery segment (+1.0) gives `target` +8.976159 g: a shaped step of
**11.952319 g** (8% = 0.9562 g, and the hard gate is the tighter 0.96 g). With `trim: trimmed`, the
authored trim stick (e.g. ~0.07–0.11 at these points) is added before clamping; the push shaped
command becomes only roughly −2.4 g to −2.7 g, the step shrinks, and the trim-positive surface
start also adds a small near-zero positive excursion during the push. Probe traces showed trimmed
reversals at 1 km M0.85 / 4.6 km M1.10 produced `pitch_elevator_reversal_count = 4` (trim
positive → transient negative → transient positive → negative push → positive recovery), while
untrimmed 1 km M0.85 produced 1. The final spec therefore pins the full reversal at untrimmed
low-altitude points where the response really reaches about −3.2 g (LFmin) and +8.8–9.3 g (LFmax),
and where the baseline clears the required gates under the ±20% elevator-power corners.

Baseline = winner for pitch-reversal metrics (pitch parameters are anchored). Onset is 1.0 s; the
measured step is `|8.976159 − (−2.976159)| = 11.952319 g`.

| Scenario (split) | Condition | LF min g | LF max g | Overshoot g | Overshoot % | Settle to ±0.5 g from onset s | Elevator sign flips |
| --- | --- | ---: | ---: | ---: | ---: | ---: | ---: |
| train_subsonic_reversal_1km_m082 (train) | nominal | −3.233 | 8.857 | 0.000 | 0.000 | 1.433 | 1 |
| train_subsonic_reversal_3km_m084 (train) | nominal | −3.224 | 9.128 | 0.152 | 1.269 | 1.358 | 1 |
| train_subsonic_reversal_1km_m082 (train) | kδe 0.80 | −3.133 | 8.760 | 0.000 | 0.000 | **1.758** | 1 |
| train_subsonic_reversal_1km_m082 (train) | kδe 1.20 | −3.316 | 8.960 | 0.000 | 0.000 | 1.267 | 1 |
| train_subsonic_reversal_3km_m084 (train) | kδe 0.80 | −3.099 | 8.933 | 0.000 | 0.000 | 1.625 | 1 |
| train_subsonic_reversal_3km_m084 (train) | kδe 1.20 | −3.319 | 9.285 | **0.309** | **2.583** | 1.233 | 1 |
| holdout_subsonic_reversal_1p5km_m085 (holdout) | nominal | −3.206 | 8.816 | 0.000 | 0.000 | 1.508 | 1 |
| holdout_subsonic_reversal_2km_m086 (holdout) | nominal | −3.197 | 8.828 | 0.000 | 0.000 | 1.492 | 1 |

All eight pass with margin below every fixed threshold: overshoot ≤ 0.309 g / 2.583% (limits 0.96 g /
8%), settle ≤ 1.758 s (limit 2.0 s), sign flips = 1 (limit 2). Aileron-power and slew corners leave
these reversal metrics essentially unchanged (see `tuning/scenarios.csv`); the worst corner in the
suite is kδe = 1.20 at 3 km M0.84 (0.309 g / 2.583%) and kδe = 0.80 at 1 km M0.82 (1.758 s).

Why the full-reversal pins are the **corner-robust high-q subsonic subset**, not every nominal
+9 g point: independent reviewer probes on the committed binary and an unmodified spec copy
showed that an untrimmed 4.6 km M0.90 reversal passes all four fixed gates at nominal
(`load_factor_max` 9.245 g, overshoot 0.269 g / 2.253%, settle 1.400 s, one sign flip) but its
kδe = 0.80 corner fails settling (`load_factor_max` 8.778 g, never within the ±0.5 g band, reports
duration − onset 4.6 s). Untrimmed 500 m M0.86 fails the elevator sign-flip gate (3, from a tiny
third positive surface excursion) and its kδe = 0.80 settling is 2.083 s; untrimmed 1 km M0.85
fails only kδe = 0.80 settling (2.017 s); untrimmed 4.6 km M0.95 has 3 sign flips. Untrimmed
4.6 km M0.95–1.15 probes reach about 8.53–9.00 g nominal (8.998 / 8.870 / 8.800 / 8.626 / 8.530 g
at M0.95 / 1.00 / 1.05 / 1.10 / 1.15); under kδe = 0.80 the M0.95 point peaks at 8.659 g and then
decays to 8.437 g (below 8.476 g), so settling reports duration − onset (5.3 s). Trimmed starts are
worse: reviewer probes at 4.6 km M0.95 / 1.00 / 1.10 give nominal `load_factor_max`
8.959 / 8.855 / 8.607 g, four elevator sign flips at nominal and all other checked corners, and
nominal settling 1.717 / 2.158 / 3.225 s; the exception is M1.10 at kδe = 0.80, which gives
2 flips but still fails settling at 4.6 s (duration − onset). Under kδe = 0.80 the three points
give 8.636 / 8.497 / 8.441 g. Trimmed 4.6 km M0.90 gives LFmin −2.5817 g, LFmax 9.1652 g,
overshoot 0.18907 g / 1.6289 %, nominal settle 1.4333 s and 4 flips (fails the sign-flip gate at
nominal; its kδe = 0.80 corner peaks 8.7493 g and settles at 4.6 s = duration − onset). Trimmed
1 km M0.85 gives 8.812 g, 1.683 s and four sign flips. At 11 km
M1.9–2.2 the baseline full-stick recovery reaches only about 8.32–8.50 g. Those transonic/supersonic/high-altitude
regimes are covered by full-stick step pulls, loaded rolling pulls, opposite-stick roll reversals
and yaw doublets; **no transonic or supersonic full-reversal overshoot/settling claim is made**.
This follows the task's allowance ("full −1→+1 only if +9 g attainable; otherwise ... pitch_pull").
No threshold was weakened and no simulator/tuner/metric code was changed.

## Coverage map

| Regime / requirement | Train (17) | Holdout (12) |
| --- | --- | --- |
| Subsonic high-q/low-alt full −1→+1 reversal | 1 km M0.82, 3 km M0.84 (untrimmed, onset 1.0 s) | 1.5 km M0.85, 2 km M0.86 |
| Transonic M0.90–1.15 (4.6 km) step pulls | M0.90, M1.00, M1.10, M1.15 (full stick) | M0.95, M1.05, M1.12 |
| Transonic at 10.5–11 km / low-q | 10.5 km M1.00 pull; 11 km M0.90 lift/AoA-limited pull | 10.5 km M1.05 pull; 13 km M0.92 lift/AoA-limited pull |
| Supersonic 11 km M1.90–2.05 | M1.90 and M2.05 step pulls; M1.95 loaded rolling pull (target 5.5 g); M2.00 opposite-stick roll reversal; M1.95 yaw doublet | M1.98 step pull; 2.02 loaded rolling pull (target 5.5 g); 2.02 yaw doublet |
| Mach 2.2 robustness at 11 km | M2.20 full-stick step pull | covered by robustness intent / train; no duplicate condition in holdout |
| Loaded rolling pulls (transonic) | 4.6 km M1.10, target 5.0 g, pitch+roll then pitch | (supersonic loaded pull above) |
| Roll reversals / opposite stick high q & low q | opposite stick 11 km M2.00 (q ≈ 63 kPa); roll pulse 11 km M0.90 (q ≈ 13 kPa) | opposite stick 4.6 km M1.10 (q ≈ 50 kPa); roll pulse 11 km M0.88 (q ≈ 12 kPa) |
| Yaw doublets | 11 km M1.95; 4.6 km M1.10 | 11 km M2.02 |

Envelope coverage: subsonic M0.80–0.88 across 1–3 km (plus reversal holdout at 1.5–2 km and
M0.85–0.86); transonic M0.90–1.15 at 4.6 km and 10.5 km plus 11 km M0.90–1.00; supersonic
M1.90–2.20 at 11 km. Altitudes 1–13 km. All six corners are evaluated on all 17 train cases:
`elevator_control_power_scale` 0.80 and 1.20, `aileron_control_power_scale` 0.80 and 1.20,
`actuator_slew_scale` 0.80 and 1.20 (±20%, true aerodynamic increment scaling on table airframes).

## Determinism

The same spec and inputs produce byte-identical reports across repeated runs and worker counts
(`workers: 1` default vs `--workers 4`). Final evidence `tuning/` was produced with default workers;
the repeat was written to `artifacts/b2-scratch/tune-repeat`.

| File | SHA-256 (evidence/tuning = tune-repeat, MATCH) |
| --- | --- |
| `report.md` | `52395a3a5d4158a994e8c4e341c828ef8863a433a18f887714db88f9baff8c2d` |
| `summary.json` | `0dbaca1233cc92619017edf118d1a1f7ffcfc27e1bcd6415e35f65078a580994` |
| `scenarios.csv` | `0a34e4b6134dfce86ee000f08cbb09a1d575d5c14e742aaeeaca97c624aa059c` |
| `trials.csv` | `c5ad84f9dc531e390c9ad7e98d5cc9c218f7b767695b058493b850a53f85d02d` |
| `sensitivity.csv` | `da02f42c1495a76b4c106b8b6c90a697fbbd8041598c4c36619af31bdc59c9ef` |

Reports contain no wall-clock timings or worker counts; timing above is only the operator's
observation. The tuning artifacts are tracked in Git; the repeat output and scratch probe specs
are under `artifacts/b2-scratch/` and are not part of the committed evidence.

## Known-bad gate matrix

`known_bad_gate_matrix.csv` has one row per candidate: overrides command (exact `eval --set`
invocation), train/holdout feasibility, costs, failing rule ids and counts overall and split into
nominal train / plant corners / holdout, per-corner failing rule counts, failing reversal
conditions, and worst observed metrics across all evaluated conditions. Each candidate's raw eval
stdout (including every `failure:` line and key metrics) is under `known_bad/<candidate>.stdout.txt`;
`known_bad/known_bad_summary.json` is a compact parsed summary. All overrides are within the declared
spec bounds and are physical values.

Summary: 22 candidates evaluated. Baseline and tuned winner pass every rule (0 failures, as
expected). 16 brittle candidates are rejected; 4 non-brittle boundary probes
(`flat_pitch_tail`, `over_steep_pitch_tail`, `high_roll_damping`, `winner_flat_tail`) pass all rules
but are not selected (see residual notes). Highlights:

| Candidate (overrides) | Result | Gate evidence (worst values across all conditions) |
| --- | --- | --- |
| `low_pitch_damping_high_gains` (pd 0.85, P 0.22, I 1.40) | rejected | 21 rules across validity/envelope/handling/non_regression; 14/17 nominal train cases fail, 84 corner conditions, 10/12 holdout; aero-table flags out of range (departure/out-of-envelope excursion), plus reversal/pull overshoot and limit-cycle gates. |
| `pio_extreme` (pd 0.80, P 0.25, I 1.50) | rejected | 23 rules (all four categories); same departure/validity, envelope, reversal and non-regression failures. |
| `high_proportional_only` (P 0.24) | rejected | 9 rules; validity aero flags; reversal settle 3.508 s and count 5, pitch-rate peak 46.7 dps > 45, load-factor overshoot ratio 0.858, late-oscillation and non-regression failures. |
| `low_proportional_only` (P 0.025) | rejected | 5 rules; reversal count 3, overshoot 9.13% / 1.09 g and settle 2.325 s at 3 km M0.84; also reversal count 3 and settle >2 s at the kδe corners; passes 14/17 nominal train cases. |
| `high_integral_only` (I 1.45) | rejected | 9 rules; reversal overshoot 16.4–18.8% / 1.96–2.25 g and step overshoot >8% at 1 km M0.82; load_factor_max 11.23 g > 10.30; load-factor non-regression. |
| `low_integral_only` (I 0.06) | rejected | 8 rules; loaded pull attainment ratio falls to 1.049 < 1.08; late load amplitude 0.281 > 0.12; reversal settle 4.6 s (band never held) and load-factor retention. |
| `low_pitch_damping_only` (pd 0.80) | rejected | 9 rules; aero flags out of range; alpha peak 26.22, load overshoot 1.12, pitch-rate peak 51.05 dps, pitch late amplitude 0.222 > 0.15. |
| `high_pitch_damping_low_gains` (pd 5.80, P 0.025, I 0.06) | rejected | 7 rules; all 17 nominal train cases fail; reversal settle 4.6 s, load late amplitude 0.169 > 0.12, loaded-pull non-regression; sluggish. |
| `sluggish_pitch_triple` (pd 5.90, P 0.02, I 0.05, tail 1.20) | rejected | 7 rules; load late amplitude 0.189 > 0.12, reversal settle/late settling, non-regression. |
| `pio_flat_tail` (tail 0.0, P 0.24, I 1.40) | rejected | 13 rules; validity aero flags, overshoot, reversal, oscillation and non-regression failures. |
| `low_roll_damping` (roll 0.16) | rejected | 4 rules; envelope_roll_rate_peak 305.5 dps > 240 and non-regression of roll rate; 4 nominal, 24 corner, 3 holdout conditions fail. |
| `low_yaw_damping` (yaw 0.52) | rejected | 4 rules; sideslip late amplitude 0.101 > 0.08 and yaw/sideslip oscillation/non-regression; tail decay degraded. |
| `high_yaw_damping` (yaw 2.95) | rejected | 1 rule; nonregression_sideslip_peak: loaded rolling pull sideslip peak 1.947 deg vs baseline 1.042 (+30% allowed 1.355). |
| `track_a_lateral_tail` (lateral 1.0) | rejected | 1 rule; nonregression_roll_rate_peak: high-q opposite-stick roll peak 224.3 dps vs baseline 195.8 (+10% allowed 215.4); 239.82 dps at kδa 1.20, under the 240 envelope limit but rejected by the 10% non-regression rule. |
| `lateral_underdamped_triple` (lateral 1.0, roll 0.15, yaw 0.50) | rejected | 9 rules; envelope_roll_rate_peak 353.7 dps > 240; roll/yaw/sideslip late amplitude and zero-crossing failures; 6 nominal, 36 corner, 4 holdout conditions fail. |
| `low_pitch_damping_high_gains` and `winner_pio_gains` | rejected | 21 / 20 rules; the tuned roll/yaw damping does not rescue brittle pitch gains; same validity/overshoot/oscillation failures. |
| `flat_pitch_tail` (tail 0.0 only) | **passes** (0 rules, holdout passed) | P 12.459, R 2.778, total 15.237; dominated by winner 9.766. Not rejected by any gate in this envelope. |
| `over_steep_pitch_tail` (tail 1.20 only) | **passes** | P 12.515, R 0.111, total 12.626; dominated. |
| `high_roll_damping` (roll 0.88 only) | **passes** | P 11.861, R 0.999, total 12.859; lowers roll peaks but leaves late yaw/sideslip crossings, so P stays above winner. |
| `winner_flat_tail` (winner + tail 0.0) | **passes** | P 9.427, R 3.083, total 12.510; dominated by the anchored-tail winner. |

## Residual issues, margins and findings

1. **Full-reversal gate location — corner-robust subset only.** No stop condition was triggered,
   but the fixed reversal gates are pinned only at the untrimmed low-altitude high-q subsonic
   points that pass all four gates under every ±20% corner. Reviewer probes showed this is not
   every nominal +9 g point: untrimmed 4.6 km M0.90 passes all four gates at nominal (LFmax
   9.245 g, overshoot 0.269 g / 2.253%, settle 1.400 s, one sign flip) but fails settling at
   kδe = 0.80 (LFmax 8.778 g, never within band, 4.6 s = duration − onset); 500 m M0.86 fails
   elevator reversals = 3 and kδe = 0.80 settling (2.083 s); 1 km M0.85 fails only kδe = 0.80
   settling (2.017 s); untrimmed 4.6 km M0.95 has 3 sign flips, and untrimmed 4.6 km M0.95–1.15
   nominal peaks are ~8.53–9.00 g, but the kδe = 0.80 M0.95 case decays below 8.476 g (5.3 s =
   duration − onset). Trimmed starts fail more broadly: 4.6 km M0.95 / 1.00 / 1.10 give nominal
   LFmax 8.959 / 8.855 / 8.607 g, four sign flips at nominal and all other checked corners, and
   nominal settling 1.717 / 2.158 / 3.225 s; the exception is M1.10 at kδe = 0.80 (2 flips, still
   4.6 s settling failure). The kδe = 0.80 corner gives LFmax 8.636 / 8.497 / 8.441 g; trimmed 4.6 km
   M0.90 has nominal LFmax 9.1652 g, settle 1.4333 s and 4 flips (sign-flip gate fails nominal;
   kδe = 0.80 fails settling at 4.6 s); trimmed 1 km M0.85 gives 8.812 g, 1.683 s and four sign
   flips. At 11 km M1.9–2.2 full-stick recovery peaks near 8.3–8.5 g. Those regimes
   are covered by step pulls, loaded rolling pulls, roll reversals and yaw doublets, not by a full
   reversal, and no transonic/supersonic full-reversal overshoot or settling claim is made. This is
   a constraint of the frozen baseline and fixed thresholds, recorded rather than worked around.
2. **Elevator sign-flip count.** Untrimmed reversal traces at 1 km M0.82 and 3 km M0.84 have exactly
   one sign flip (push negative → recovery positive) in every corner. A third tiny positive surface
   excursion (~0.010–0.013 normalized) appears during the push at lower q/higher Mach points (e.g.
   4.6 km M0.95–1.15, 11 km, 500 m M0.86), which is why those points were not chosen for full
   reversals even where the load factor reached the band. Trimmed starts are worse: 4 flips at
   nominal for 1 km M0.85 and 4.6 km M0.90 / M1.10; M1.10 at kδe = 0.80 gives 2 flips (still
   fails settling). Trimmed M0.90's nominal settle is 1.4333 s, not 3.225 s (the latter is M1.10
   nominal). No code or metric semantics were changed.
3. **Pitch-law boundary.** Within these bounds and planted envelope, flat/over-steep single-parameter
   pitch-tail changes and high roll damping alone remain feasible; the flat tail's high-q gain
   divergence is limited because the envelope's maximum dynamic pressure is about 77 kPa (11 km
   M2.2), only ~54% above the 50 kPa anchor. They are dominated in total cost by the selected
   roll/yaw tuning. The flat tail becomes brittle only in combination with aggressive pitch gains
   (`pio_flat_tail`, `winner_flat_tail` is dominated); Track A alone is rejected once roll-rate peak
   non-regression is capped at 10%.
4. **Tight margins.** Baseline corners sit exactly at the late zero-crossing limit of 2 on
   pitch/roll/yaw/sideslip (winner reduces yaw/sideslip to 1, roll remains up to 2); baseline worst
   full-reversal settle under kδe 0.80 is 1.758 s vs 2.0 s; baseline alpha peak is 21.67 deg vs 27;
   baseline 3 km M0.84 reversal overshoot is 2.58% / 0.309 g vs 8% / 0.96 g. Winner roll late
   zero-crossing on the 11 km yaw doublet is 2 (within limit; soft cost only bounds roll late
   crossings on roll-pulse/opposite-stick/loaded-pull protocols).
5. **No promotion.** Winner is `train_feasible_holdout_passed_no_promotion`, recommended for separate
   review only. Any promotion of `damping.roll_s=0.5375` and `damping.yaw_s=1.95` into `configs/`
   needs a separate approved objective, reviewed config diff, independent review and user
   verification; this task changed only the tuning spec, evidence and scratch artifacts.
