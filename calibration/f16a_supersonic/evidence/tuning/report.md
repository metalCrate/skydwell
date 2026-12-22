# Aircraft control-tuning report

> Offline engineering experiment only. Candidates are built in memory; no file under `configs/` is written and no gain is promoted. Any promotion requires a separate approved objective, reviewed diff and independent review.

## Specification and frozen baseline

- Profile: `f16a-supersonic`
- Spec: `f16a-supersonic.tune.yaml` (schema version 1)
- Airframe YAML: `calibration/f16a_supersonic/generated/f16a_supersonic.yaml`
- Atmosphere YAML: `configs/standard-atmosphere.yaml`
- Frozen baseline id: `f16a-supersonic-derived-vI`
- Airframe YAML SHA-256: `2c8dbd2593c3ce38d554360dfb673274f3fc0698fa749c184a29d5f3d90c8333`
- Airframe pack SHA-256: `1a19fefeb96ebc52b184b1ae65115ba191612c50c8eb426b2b84993c2aeb2d91`
- Atmosphere pack SHA-256: `9a805b4b2ac760697a8f6f1d212c1020402dc23b4f91b05a42fac1d130837824`
- Controller adapter: `generic-fbw`
- Evaluation: `dt_s=0.008333333333333333`, `late_window_s=1`, `settle_band_fraction=0.05`, `reversal_settle_band_g=0.5`
- Loaded rolling-pull target load factor(s): `5 g`, `5.5 g`; peak load factor is compared with the declared target through `load_factor_target_attainment_ratio = load_factor_max / target_load_factor`.

## Parameters

| Id | Target | Bounds | Default | Winner | Winner unit | At bound | Regularization weight |
| --- | --- | --- | --- | --- | --- | --- | --- |
| `roll_damping_s` | `damping.roll_s` | [0.15, 0.9] Linear | 0.35 | 0.5375 | 0.5166666666666666 | no | 2 |
| `yaw_damping_s` | `damping.yaw_s` | [0.5, 3] Linear | 1.2 | 1.9500000000000002 | 0.5800000000000001 | no | 2 |
| `pitch_damping_s` | `damping.pitch_s` | [0.8, 6] Linear | 2.4 | 2.4 | 0.30769230769230765 | no | 2 |
| `pitch_tail_exponent` | `gain_schedule.exponent` | [0, 1.2] Linear | 1 | 1 | 0.8333333333333334 | no | 4 |
| `lateral_tail_exponent` | `lateral_gain_schedule.exponent` | [0, 1] Linear | 0 | 0 | 0 | lateral_tail_exponent:min | 4 |
| `pitch_proportional` | `load_factor.proportional_lin` | [0.02, 0.25] Linear | 0.07 | 0.07 | 0.21739130434782608 | no | 3 |
| `pitch_integral` | `load_factor.integral_per_s` | [0.05, 1.5] Linear | 0.3 | 0.3 | 0.1724137931034483 | no | 3 |

## Search

- Method: `Hybrid`
- Seed: `20261222`
- Fixed evaluation budget: `40` candidate evaluations
- Evaluations used: `40` (`6` low-discrepancy screening + `34` shared-optimizer calls)
- Restarts run: `2`
- Tolerance: `0.005`
- Screening candidates are ordered baseline first, then deterministic Halton points. Parallel candidate evaluation assigns results by candidate index; ties keep the lower index.
- Infeasible candidates have objective `+inf`; regularization is `sum(weight * (unit - default_unit)^2)` and is added only to train nominal soft cost.

## Winner and validation

- Best train-feasible candidate index: `12` (optimizer)
- Train performance cost: `9.460892290849959`
- Regularization cost: `0.30500000000000005`
- Total objective: `9.765892290849958`
- Train + configured-corner feasibility: `pass`
- Held-out validation: `pass`
- Recommended for separate human review: `yes`
- Status: `train_feasible_holdout_passed_no_promotion`
- Held-out cases are evaluated only after the train winner is fixed; they never change ranking, cost or feasibility. A winner that fails held-out validation is reported as not validated.

## Soft cost terms

| Metric | Protocols | Target | Scale | Weight |
| --- | --- | --- | --- | --- |
| `load_factor_step_overshoot_pct` | pitch_reversal | 0 | 2 | 0.48 |
| `load_factor_step_overshoot_g` | pitch_reversal | 0 | 0.25 | 0.24 |
| `load_factor_settling_time_from_reversal_s` | pitch_reversal | 0.8 | 0.5 | 0.4 |
| `pitch_elevator_reversal_count` | pitch_reversal | 1 | 1 | 0.64 |
| `load_factor_overshoot_ratio` | pitch_pull, pitch_reversal, loaded_rolling_pull | 0 | 0.25 | 0.24 |
| `load_factor_late_zero_crossings` | pitch_pull, pitch_reversal, loaded_rolling_pull | 0 | 1 | 0.4 |
| `pitch_rate_dps_late_zero_crossings` | pitch_pull, pitch_reversal, loaded_rolling_pull | 0 | 1 | 0.24 |
| `load_factor_late_amplitude_ratio` | pitch_pull, pitch_reversal, loaded_rolling_pull | 0 | 0.08 | 0.24 |
| `pitch_rate_dps_late_amplitude_ratio` | pitch_pull, pitch_reversal, loaded_rolling_pull | 0 | 0.1 | 0.2 |
| `pitch_rate_dps_peak_abs` | pitch_pull, pitch_reversal, loaded_rolling_pull | 16 | 6 | 0.08 |
| `pitch_rate_dps_settling_time_s` | pitch_pull, pitch_reversal, loaded_rolling_pull | 0 | 4 | 0.12 |
| `roll_rate_dps_settling_time_s` | roll_pulse, opposite_stick_reversal, loaded_rolling_pull | 0 | 2 | 0.2 |
| `roll_rate_dps_late_zero_crossings` | roll_pulse, opposite_stick_reversal, loaded_rolling_pull | 0 | 1 | 0.12 |
| `roll_rate_dps_late_amplitude_ratio` | roll_pulse, opposite_stick_reversal, loaded_rolling_pull | 0 | 0.01 | 0.16 |
| `yaw_rate_dps_late_zero_crossings` | roll_pulse, opposite_stick_reversal, yaw_doublet, loaded_rolling_pull | 0 | 1 | 0.12 |
| `sideslip_deg_late_zero_crossings` | roll_pulse, opposite_stick_reversal, yaw_doublet, loaded_rolling_pull | 0 | 1 | 0.12 |
| `yaw_rate_dps_late_amplitude_ratio` | roll_pulse, opposite_stick_reversal, yaw_doublet, loaded_rolling_pull | 0 | 0.03 | 0.2 |
| `sideslip_deg_late_amplitude_ratio` | roll_pulse, opposite_stick_reversal, yaw_doublet, loaded_rolling_pull | 0 | 0.02 | 0.2 |
| `sideslip_deg_settling_time_s` | yaw_doublet | 0 | 2 | 0.16 |
| `sideslip_deg_peak_abs` | roll_pulse, opposite_stick_reversal, yaw_doublet, loaded_rolling_pull | 0 | 5 | 0.08 |
| `alpha_deg_late_amplitude_ratio` | pitch_pull, pitch_reversal, loaded_rolling_pull | 0 | 0.08 | 0.08 |
| `load_factor_max` | pitch_pull | 8 | 1.5 | 0.16 |

## Declared hard gates

| Rule | Category | Metric | Protocols | Limits |
| --- | --- | --- | --- | --- |
| `envelope_alpha_peak` | envelope | `alpha_deg_peak_abs` | all | max 27 |
| `envelope_beta_peak` | envelope | `sideslip_deg_peak_abs` | all | max 14 |
| `envelope_load_factor_max` | envelope | `load_factor_max` | all | max 10.3 |
| `envelope_load_factor_min` | envelope | `load_factor_min` | all | min -4 |
| `envelope_pitch_rate_peak` | envelope | `pitch_rate_dps_peak_abs` | all | max 45 |
| `envelope_roll_rate_peak` | envelope | `roll_rate_dps_peak_abs` | all | max 240 |
| `envelope_yaw_rate_peak` | envelope | `yaw_rate_dps_peak_abs` | all | max 80 |
| `handling_reversal_step_overshoot_pct` | handling | `load_factor_step_overshoot_pct` | pitch_reversal | max 8 |
| `handling_reversal_step_overshoot_g` | handling | `load_factor_step_overshoot_g` | pitch_reversal | max 0.96 |
| `handling_reversal_settling` | handling | `load_factor_settling_time_from_reversal_s` | pitch_reversal | max 2 |
| `handling_reversal_elevator_reversals` | handling | `pitch_elevator_reversal_count` | pitch_reversal | max 2 |
| `handling_pitch_pull_load_overshoot` | handling | `load_factor_overshoot_ratio` | pitch_pull | max 0.65 |
| `handling_pitch_reversal_loaded_overshoot` | handling | `load_factor_overshoot_ratio` | pitch_reversal, loaded_rolling_pull | max 0.25 |
| `handling_pitch_rate_settling` | handling | `pitch_rate_dps_settling_time_s` | pitch_pull, pitch_reversal, loaded_rolling_pull | max 6 |
| `handling_loaded_pull_attains_target` | handling | `load_factor_target_attainment_ratio` | loaded_rolling_pull | min 1.08 |
| `handling_roll_rate_settling` | handling | `roll_rate_dps_settling_time_s` | roll_pulse, opposite_stick_reversal, loaded_rolling_pull | max 3 |
| `handling_sideslip_settling` | handling | `sideslip_deg_settling_time_s` | yaw_doublet | max 3.5 |
| `handling_load_factor_late_oscillation` | handling | `load_factor_late_zero_crossings` | all | max 2 |
| `handling_pitch_rate_late_oscillation` | handling | `pitch_rate_dps_late_zero_crossings` | all | max 2 |
| `handling_roll_rate_late_oscillation` | handling | `roll_rate_dps_late_zero_crossings` | all | max 2 |
| `handling_yaw_rate_late_oscillation` | handling | `yaw_rate_dps_late_zero_crossings` | all | max 2 |
| `handling_sideslip_late_oscillation` | handling | `sideslip_deg_late_zero_crossings` | all | max 2 |
| `handling_alpha_late_oscillation` | handling | `alpha_deg_late_zero_crossings` | all | max 2 |
| `handling_load_factor_late_amplitude` | handling | `load_factor_late_amplitude_ratio` | all | max 0.12 |
| `handling_pitch_rate_late_amplitude` | handling | `pitch_rate_dps_late_amplitude_ratio` | all | max 0.15 |
| `handling_roll_rate_late_amplitude` | handling | `roll_rate_dps_late_amplitude_ratio` | all | max 0.04 |
| `handling_yaw_rate_late_amplitude` | handling | `yaw_rate_dps_late_amplitude_ratio` | all | max 0.08 |
| `handling_sideslip_late_amplitude` | handling | `sideslip_deg_late_amplitude_ratio` | all | max 0.08 |
| `handling_alpha_late_amplitude` | handling | `alpha_deg_late_amplitude_ratio` | all | max 0.2 |
| `handling_surface_saturation` | handling | `surface_saturation_fraction` | all | max 0.02 |
| `handling_slew_saturation` | handling | `slew_saturation_fraction` | all | max 0.2 |
| `nonregression_pitch_rate_peak` | nonregression | `pitch_rate_dps_peak_abs` | pitch_pull, pitch_reversal, loaded_rolling_pull | baseline max regression 0.25 |
| `nonregression_load_factor_retention` | nonregression | `load_factor_max` | pitch_pull, pitch_reversal, loaded_rolling_pull | baseline min retention 0.05 |
| `nonregression_loaded_pull_attainment_retention` | nonregression | `load_factor_target_attainment_ratio` | loaded_rolling_pull | baseline min retention 0.1 |
| `nonregression_roll_rate_peak` | nonregression | `roll_rate_dps_peak_abs` | roll_pulse, opposite_stick_reversal, loaded_rolling_pull | baseline max regression 0.1 |
| `nonregression_sideslip_peak` | nonregression | `sideslip_deg_peak_abs` | roll_pulse, opposite_stick_reversal, yaw_doublet, loaded_rolling_pull | baseline max regression 0.3 |

Validity is checked before category rules in lexicographic order: finite/unflagged state, then envelope, handling and non-regression rules. Any failure makes the candidate infeasible; soft cost cannot compensate.
Pitch-reversal evaluation: `pitch_reversal_onset_s` is the `from_s` of the first nonzero-pitch stick segment whose pitch sign differs from the preceding nonzero-pitch segment. The shaped target uses the FBW load-factor soft ceiling/floor; `load_factor_step_overshoot_g` and `load_factor_step_overshoot_pct` compare the post-onset load-factor peak in the commanded direction with that target relative to the shaped step from the last pre-onset sample. `load_factor_settling_time_from_reversal_s` is measured from onset into an absolute `+/-0.5 g` band around the final shaped target (a trace that ends outside gives duration - onset), and `pitch_elevator_reversal_count` counts whole-trace normalized pitch-surface sign changes outside a 0.01 deadband. These metrics are neutral `0` outside applicable FBW `pitch_reversal` cases, including scripts whose nonzero pitch never changes sign.

## Baseline versus winner by scenario

| Condition | Split | Scenario | Protocol | Baseline gates | Winner gates | Winner key metrics |
| --- | --- | --- | --- | --- | --- | --- |
| train | train | `train_subsonic_reversal_1km_m082` | pitch_reversal | pass | pass | load_factor_max=8.856957717820725, pitch_reversal_onset_s=1, load_factor_step_overshoot_g=0, load_factor_step_overshoot_pct=0, load_factor_settling_time_from_reversal_s=1.4333333333333331, pitch_elevator_reversal_count=1, pitch_rate_dps_peak_abs=18.581433260468682, pitch_rate_dps_settling_time_s=4.208333333333333, pitch_rate_dps_late_zero_crossings=0, load_factor_late_amplitude_ratio=0.010855619366232992 |
| train | train | `train_subsonic_reversal_3km_m084` | pitch_reversal | pass | pass | load_factor_max=9.12784287051733, pitch_reversal_onset_s=1, load_factor_step_overshoot_g=0.15168345492175384, load_factor_step_overshoot_pct=1.2690713581528283, load_factor_settling_time_from_reversal_s=1.3583333333333334, pitch_elevator_reversal_count=1, pitch_rate_dps_peak_abs=21.661581217416078, pitch_rate_dps_settling_time_s=4.8, pitch_rate_dps_late_zero_crossings=0, load_factor_late_amplitude_ratio=0.009522137579331789 |
| train | train | `train_transonic_pull_4p6_m090` | pitch_pull | pass | pass | load_factor_max=9.187437777369663, load_factor_overshoot_ratio=0.14189284747164022, pitch_rate_dps_peak_abs=19.428408627511025, pitch_rate_dps_settling_time_s=3.5083333333333333, pitch_rate_dps_late_zero_crossings=1, load_factor_late_amplitude_ratio=0.05215962237604716 |
| train | train | `train_transonic_pull_4p6_m100` | pitch_pull | pass | pass | load_factor_max=8.88083215236539, load_factor_overshoot_ratio=0.017366729726997352, pitch_rate_dps_peak_abs=17.95027625829286, pitch_rate_dps_settling_time_s=4.441666666666666, pitch_rate_dps_late_zero_crossings=0, load_factor_late_amplitude_ratio=0.011166616477354717 |
| train | train | `train_transonic_pull_4p6_m110` | pitch_pull | pass | pass | load_factor_max=8.751734795188398, load_factor_overshoot_ratio=0, pitch_rate_dps_peak_abs=15.674463533132936, pitch_rate_dps_settling_time_s=4.333333333333333, pitch_rate_dps_late_zero_crossings=0, load_factor_late_amplitude_ratio=0.014164926907904085 |
| train | train | `train_transonic_pull_4p6_m115` | pitch_pull | pass | pass | load_factor_max=8.577302896627657, load_factor_overshoot_ratio=0, pitch_rate_dps_peak_abs=14.567201403677263, pitch_rate_dps_settling_time_s=4.5, pitch_rate_dps_late_zero_crossings=0, load_factor_late_amplitude_ratio=0.009947676682799372 |
| train | train | `train_transonic_pull_10p5km_m100` | pitch_pull | pass | pass | load_factor_max=5.9774393405174155, load_factor_overshoot_ratio=0.2684278986592723, pitch_rate_dps_peak_abs=22.74392003604032, pitch_rate_dps_settling_time_s=2.4, pitch_rate_dps_late_zero_crossings=0, load_factor_late_amplitude_ratio=0.09088955134136813 |
| train | train | `train_lowq_aoa_pull_11km_m090` | pitch_pull | pass | pass | load_factor_max=5.331137232149304, load_factor_overshoot_ratio=0.4639764610449027, pitch_rate_dps_peak_abs=24.73753407655842, pitch_rate_dps_settling_time_s=3.525, pitch_rate_dps_late_zero_crossings=0, load_factor_late_amplitude_ratio=0.07903837297913208 |
| train | train | `train_supersonic_pull_11km_m190` | pitch_pull | pass | pass | load_factor_max=8.31256106288445, load_factor_overshoot_ratio=0.01263727568632309, pitch_rate_dps_peak_abs=11.9421721446238, pitch_rate_dps_settling_time_s=3.2, pitch_rate_dps_late_zero_crossings=0, load_factor_late_amplitude_ratio=0.010217301802050098 |
| train | train | `train_supersonic_pull_11km_m205` | pitch_pull | pass | pass | load_factor_max=8.36354559939974, load_factor_overshoot_ratio=0.008919904657854544, pitch_rate_dps_peak_abs=11.295159309509584, pitch_rate_dps_settling_time_s=2.825, pitch_rate_dps_late_zero_crossings=0, load_factor_late_amplitude_ratio=0.007745800218237725 |
| train | train | `train_supersonic_pull_11km_m220` | pitch_pull | pass | pass | load_factor_max=8.466365403661202, load_factor_overshoot_ratio=0.014036475772775897, pitch_rate_dps_peak_abs=10.58005061483529, pitch_rate_dps_settling_time_s=0.375, pitch_rate_dps_late_zero_crossings=0, load_factor_late_amplitude_ratio=0.01316531370455391 |
| train | train | `train_loaded_rolling_pull_11km_m195` | loaded_rolling_pull | pass | pass | load_factor_max=8.168965546535299, load_factor_target_attainment_ratio=1.485266463006418, roll_rate_dps_peak_abs=102.50668833140355, alpha_deg_peak_abs=7.032386611953168, sideslip_deg_peak_abs=1.1846818836166015, pitch_rate_dps_settling_time_s=1.5083333333333333 |
| train | train | `train_loaded_rolling_pull_4p6_m110` | loaded_rolling_pull | pass | pass | load_factor_max=7.783395770654803, load_factor_target_attainment_ratio=1.5566791541309606, roll_rate_dps_peak_abs=76.99962207044926, alpha_deg_peak_abs=8.051737487368978, sideslip_deg_peak_abs=1.2111237599518527, pitch_rate_dps_settling_time_s=0.9 |
| train | train | `train_opposite_stick_11km_m200` | opposite_stick_reversal | pass | pass | roll_rate_dps_peak_abs=142.49774294877992, roll_rate_dps_settling_time_s=1.8083333333333333, roll_rate_dps_late_amplitude_ratio=2.9034475163723533E-05, sideslip_deg_peak_abs=1.2210800679524065, yaw_rate_dps_peak_abs=7.015548682271246 |
| train | train | `train_roll_pulse_11km_m090` | roll_pulse | pass | pass | roll_rate_dps_peak_abs=46.875592531917334, roll_rate_dps_settling_time_s=1.2916666666666667, roll_rate_dps_late_amplitude_ratio=0.0015221330375184642, sideslip_deg_peak_abs=1.7136150330817745, yaw_rate_dps_peak_abs=3.7455217306942927 |
| train | train | `train_yaw_doublet_11km_m195` | yaw_doublet | pass | pass | sideslip_deg_peak_abs=7.778652037149217, sideslip_deg_settling_time_s=1.95, yaw_rate_dps_peak_abs=43.59292111168724, yaw_rate_dps_late_amplitude_ratio=0.0003046225249692865, roll_rate_dps_peak_abs=34.11185552342748 |
| train | train | `train_yaw_doublet_4p6_m110` | yaw_doublet | pass | pass | sideslip_deg_peak_abs=7.805284415583691, sideslip_deg_settling_time_s=2.025, yaw_rate_dps_peak_abs=41.12273407751889, yaw_rate_dps_late_amplitude_ratio=0.0003862746874626802, roll_rate_dps_peak_abs=35.350099124373315 |
| train@elevator_power_reduced_20pct | train | `train_subsonic_reversal_1km_m082` | pitch_reversal | pass | pass | load_factor_max=8.7596339414819, pitch_reversal_onset_s=1, load_factor_step_overshoot_g=0, load_factor_step_overshoot_pct=0, load_factor_settling_time_from_reversal_s=1.7583333333333333, pitch_elevator_reversal_count=1, pitch_rate_dps_peak_abs=17.647780752736193, pitch_rate_dps_settling_time_s=4.2, pitch_rate_dps_late_zero_crossings=0, load_factor_late_amplitude_ratio=0.009381125521242708 |
| train@elevator_power_reduced_20pct | train | `train_subsonic_reversal_3km_m084` | pitch_reversal | pass | pass | load_factor_max=8.933116195298277, pitch_reversal_onset_s=1, load_factor_step_overshoot_g=0, load_factor_step_overshoot_pct=0, load_factor_settling_time_from_reversal_s=1.625, pitch_elevator_reversal_count=1, pitch_rate_dps_peak_abs=20.769089838077647, pitch_rate_dps_settling_time_s=4.691666666666666, pitch_rate_dps_late_zero_crossings=0, load_factor_late_amplitude_ratio=0.011975799045522545 |
| train@elevator_power_reduced_20pct | train | `train_transonic_pull_4p6_m090` | pitch_pull | pass | pass | load_factor_max=8.697914430759683, load_factor_overshoot_ratio=0.12094121145849135, pitch_rate_dps_peak_abs=18.42203232466255, pitch_rate_dps_settling_time_s=3.025, pitch_rate_dps_late_zero_crossings=2, load_factor_late_amplitude_ratio=0.059240708761500345 |
| train@elevator_power_reduced_20pct | train | `train_transonic_pull_4p6_m100` | pitch_pull | pass | pass | load_factor_max=8.488564597488772, load_factor_overshoot_ratio=0.03993915035150467, pitch_rate_dps_peak_abs=16.00518956973788, pitch_rate_dps_settling_time_s=3.9499999999999997, pitch_rate_dps_late_zero_crossings=0, load_factor_late_amplitude_ratio=0.025231746463424822 |
| train@elevator_power_reduced_20pct | train | `train_transonic_pull_4p6_m110` | pitch_pull | pass | pass | load_factor_max=8.387781797761688, load_factor_overshoot_ratio=0.047704642723703984, pitch_rate_dps_peak_abs=13.69433298953969, pitch_rate_dps_settling_time_s=3.725, pitch_rate_dps_late_zero_crossings=0, load_factor_late_amplitude_ratio=0.027513970181241847 |
| train@elevator_power_reduced_20pct | train | `train_transonic_pull_4p6_m115` | pitch_pull | pass | pass | load_factor_max=8.36686784948244, load_factor_overshoot_ratio=0.04098702850008074, pitch_rate_dps_peak_abs=12.889555641378234, pitch_rate_dps_settling_time_s=2.7583333333333333, pitch_rate_dps_late_zero_crossings=0, load_factor_late_amplitude_ratio=0.03630087896650242 |
| train@elevator_power_reduced_20pct | train | `train_transonic_pull_10p5km_m100` | pitch_pull | pass | pass | load_factor_max=5.39278607291074, load_factor_overshoot_ratio=0.09717605854655258, pitch_rate_dps_peak_abs=20.830459500183355, pitch_rate_dps_settling_time_s=1.55, pitch_rate_dps_late_zero_crossings=0, load_factor_late_amplitude_ratio=0.06113652008717679 |
| train@elevator_power_reduced_20pct | train | `train_lowq_aoa_pull_11km_m090` | pitch_pull | pass | pass | load_factor_max=5.008279923784383, load_factor_overshoot_ratio=0.3430048857526269, pitch_rate_dps_peak_abs=22.463105250047974, pitch_rate_dps_settling_time_s=2.7, pitch_rate_dps_late_zero_crossings=2, load_factor_late_amplitude_ratio=0.08198130959635379 |
| train@elevator_power_reduced_20pct | train | `train_supersonic_pull_11km_m190` | pitch_pull | pass | pass | load_factor_max=8.138684391430408, load_factor_overshoot_ratio=0.08002516947438201, pitch_rate_dps_peak_abs=10.988831136523842, pitch_rate_dps_settling_time_s=4.125, pitch_rate_dps_late_zero_crossings=0, load_factor_late_amplitude_ratio=0.07263706109014897 |
| train@elevator_power_reduced_20pct | train | `train_supersonic_pull_11km_m205` | pitch_pull | pass | pass | load_factor_max=8.17982361683688, load_factor_overshoot_ratio=0.002101735589954284, pitch_rate_dps_peak_abs=10.335000881773565, pitch_rate_dps_settling_time_s=3.15, pitch_rate_dps_late_zero_crossings=0, load_factor_late_amplitude_ratio=0.002063219128526582 |
| train@elevator_power_reduced_20pct | train | `train_supersonic_pull_11km_m220` | pitch_pull | pass | pass | load_factor_max=8.20323597590391, load_factor_overshoot_ratio=0.002545197433488182, pitch_rate_dps_peak_abs=9.599017717766255, pitch_rate_dps_settling_time_s=2.925, pitch_rate_dps_late_zero_crossings=0, load_factor_late_amplitude_ratio=0.0024962236432934572 |
| train@elevator_power_reduced_20pct | train | `train_loaded_rolling_pull_11km_m195` | loaded_rolling_pull | pass | pass | load_factor_max=8.248577993259103, load_factor_target_attainment_ratio=1.4997414533198368, roll_rate_dps_peak_abs=102.77203831606701, alpha_deg_peak_abs=7.270994194498075, sideslip_deg_peak_abs=1.10073276245363, pitch_rate_dps_settling_time_s=1.7583333333333333 |
| train@elevator_power_reduced_20pct | train | `train_loaded_rolling_pull_4p6_m110` | loaded_rolling_pull | pass | pass | load_factor_max=7.949942178279455, load_factor_target_attainment_ratio=1.589988435655891, roll_rate_dps_peak_abs=77.24270865742685, alpha_deg_peak_abs=8.400536998315697, sideslip_deg_peak_abs=1.1435933092433708, pitch_rate_dps_settling_time_s=2.716666666666667 |
| train@elevator_power_reduced_20pct | train | `train_opposite_stick_11km_m200` | opposite_stick_reversal | pass | pass | roll_rate_dps_peak_abs=142.45758349670805, roll_rate_dps_settling_time_s=1.8083333333333333, roll_rate_dps_late_amplitude_ratio=2.8148144815898462E-05, sideslip_deg_peak_abs=1.203689823559933, yaw_rate_dps_peak_abs=7.050091048597127 |
| train@elevator_power_reduced_20pct | train | `train_roll_pulse_11km_m090` | roll_pulse | pass | pass | roll_rate_dps_peak_abs=46.80349011927095, roll_rate_dps_settling_time_s=1.2833333333333332, roll_rate_dps_late_amplitude_ratio=0.0011144310803118506, sideslip_deg_peak_abs=1.8422496863308397, yaw_rate_dps_peak_abs=4.006588863789497 |
| train@elevator_power_reduced_20pct | train | `train_yaw_doublet_11km_m195` | yaw_doublet | pass | pass | sideslip_deg_peak_abs=7.775991989118514, sideslip_deg_settling_time_s=1.95, yaw_rate_dps_peak_abs=43.59930911355756, yaw_rate_dps_late_amplitude_ratio=0.000298728829436871, roll_rate_dps_peak_abs=34.301789315925305 |
| train@elevator_power_reduced_20pct | train | `train_yaw_doublet_4p6_m110` | yaw_doublet | pass | pass | sideslip_deg_peak_abs=7.801236582732037, sideslip_deg_settling_time_s=2.025, yaw_rate_dps_peak_abs=41.127355255955216, yaw_rate_dps_late_amplitude_ratio=0.0003829254452950587, roll_rate_dps_peak_abs=35.60625919544355 |
| train@elevator_power_increased_20pct | train | `train_subsonic_reversal_1km_m082` | pitch_reversal | pass | pass | load_factor_max=8.96041546937605, pitch_reversal_onset_s=1, load_factor_step_overshoot_g=0, load_factor_step_overshoot_pct=0, load_factor_settling_time_from_reversal_s=1.2666666666666666, pitch_elevator_reversal_count=1, pitch_rate_dps_peak_abs=19.28583664223009, pitch_rate_dps_settling_time_s=4.275, pitch_rate_dps_late_zero_crossings=0, load_factor_late_amplitude_ratio=0.010939036698468243 |
| train@elevator_power_increased_20pct | train | `train_subsonic_reversal_3km_m084` | pitch_reversal | pass | pass | load_factor_max=9.284941608358087, pitch_reversal_onset_s=1, load_factor_step_overshoot_g=0.30878219276251073, load_factor_step_overshoot_pct=2.5834500997137297, load_factor_settling_time_from_reversal_s=1.2333333333333334, pitch_elevator_reversal_count=1, pitch_rate_dps_peak_abs=22.32786357197911, pitch_rate_dps_settling_time_s=4.825, pitch_rate_dps_late_zero_crossings=0, load_factor_late_amplitude_ratio=0.007495020181218816 |
| train@elevator_power_increased_20pct | train | `train_transonic_pull_4p6_m090` | pitch_pull | pass | pass | load_factor_max=9.284092508617064, load_factor_overshoot_ratio=0.13786931050646548, pitch_rate_dps_peak_abs=20.57874381868955, pitch_rate_dps_settling_time_s=4.458333333333333, pitch_rate_dps_late_zero_crossings=0, load_factor_late_amplitude_ratio=0.03338562395274257 |
| train@elevator_power_increased_20pct | train | `train_transonic_pull_4p6_m100` | pitch_pull | pass | pass | load_factor_max=8.91010944397064, load_factor_overshoot_ratio=0.027690970469603872, pitch_rate_dps_peak_abs=17.9645346106777, pitch_rate_dps_settling_time_s=4.458333333333333, pitch_rate_dps_late_zero_crossings=0, load_factor_late_amplitude_ratio=0.009372412194743256 |
| train@elevator_power_increased_20pct | train | `train_transonic_pull_4p6_m110` | pitch_pull | pass | pass | load_factor_max=8.734085032611802, load_factor_overshoot_ratio=3.7235622855924497E-06, pitch_rate_dps_peak_abs=15.632265611779397, pitch_rate_dps_settling_time_s=4.291666666666667, pitch_rate_dps_late_zero_crossings=0, load_factor_late_amplitude_ratio=0.007573671584654959 |
| train@elevator_power_increased_20pct | train | `train_transonic_pull_4p6_m115` | pitch_pull | pass | pass | load_factor_max=8.590871824324497, load_factor_overshoot_ratio=0, pitch_rate_dps_peak_abs=14.60602197930781, pitch_rate_dps_settling_time_s=4.491666666666666, pitch_rate_dps_late_zero_crossings=0, load_factor_late_amplitude_ratio=0.005967673161069389 |
| train@elevator_power_increased_20pct | train | `train_transonic_pull_10p5km_m100` | pitch_pull | pass | pass | load_factor_max=6.374938664429907, load_factor_overshoot_ratio=0.38875322493877545, pitch_rate_dps_peak_abs=24.15422475656999, pitch_rate_dps_settling_time_s=2.6, pitch_rate_dps_late_zero_crossings=0, load_factor_late_amplitude_ratio=0.09485005890267638 |
| train@elevator_power_increased_20pct | train | `train_lowq_aoa_pull_11km_m090` | pitch_pull | pass | pass | load_factor_max=5.550242439458559, load_factor_overshoot_ratio=0.5643655510281994, pitch_rate_dps_peak_abs=26.16976520183558, pitch_rate_dps_settling_time_s=3.308333333333333, pitch_rate_dps_late_zero_crossings=1, load_factor_late_amplitude_ratio=0.08654975901131247 |
| train@elevator_power_increased_20pct | train | `train_supersonic_pull_11km_m190` | pitch_pull | pass | pass | load_factor_max=8.449371952700945, load_factor_overshoot_ratio=0.020856873080790487, pitch_rate_dps_peak_abs=12.629822635821029, pitch_rate_dps_settling_time_s=3.2, pitch_rate_dps_late_zero_crossings=0, load_factor_late_amplitude_ratio=0.013268897308758078 |
| train@elevator_power_increased_20pct | train | `train_supersonic_pull_11km_m205` | pitch_pull | pass | pass | load_factor_max=8.5405361504989, load_factor_overshoot_ratio=0.018130094813064785, pitch_rate_dps_peak_abs=11.985830453021, pitch_rate_dps_settling_time_s=0.6083333333333333, pitch_rate_dps_late_zero_crossings=0, load_factor_late_amplitude_ratio=0.014502164139581643 |
| train@elevator_power_increased_20pct | train | `train_supersonic_pull_11km_m220` | pitch_pull | pass | pass | load_factor_max=8.54805163646957, load_factor_overshoot_ratio=0.009536153991421792, pitch_rate_dps_peak_abs=11.29860674007714, pitch_rate_dps_settling_time_s=0.475, pitch_rate_dps_late_zero_crossings=0, load_factor_late_amplitude_ratio=0.007240578115183152 |
| train@elevator_power_increased_20pct | train | `train_loaded_rolling_pull_11km_m195` | loaded_rolling_pull | pass | pass | load_factor_max=8.099731915274502, load_factor_target_attainment_ratio=1.4726785300499095, roll_rate_dps_peak_abs=102.2970694329824, alpha_deg_peak_abs=6.890060522941838, sideslip_deg_peak_abs=1.2456129938627014, pitch_rate_dps_settling_time_s=1.6 |
| train@elevator_power_increased_20pct | train | `train_loaded_rolling_pull_4p6_m110` | loaded_rolling_pull | pass | pass | load_factor_max=7.665218186700965, load_factor_target_attainment_ratio=1.533043637340193, roll_rate_dps_peak_abs=76.81037929479747, alpha_deg_peak_abs=7.868203520532041, sideslip_deg_peak_abs=1.2553831238579773, pitch_rate_dps_settling_time_s=1.3083333333333333 |
| train@elevator_power_increased_20pct | train | `train_opposite_stick_11km_m200` | opposite_stick_reversal | pass | pass | roll_rate_dps_peak_abs=142.5453077831336, roll_rate_dps_settling_time_s=1.8083333333333333, roll_rate_dps_late_amplitude_ratio=2.9655711428147875E-05, sideslip_deg_peak_abs=1.2371733100640547, yaw_rate_dps_peak_abs=7.001488380212211 |
| train@elevator_power_increased_20pct | train | `train_roll_pulse_11km_m090` | roll_pulse | pass | pass | roll_rate_dps_peak_abs=46.93978747271397, roll_rate_dps_settling_time_s=1.3, roll_rate_dps_late_amplitude_ratio=0.0017172334576232818, sideslip_deg_peak_abs=1.6143562034979353, yaw_rate_dps_peak_abs=3.5463000319303477 |
| train@elevator_power_increased_20pct | train | `train_yaw_doublet_11km_m195` | yaw_doublet | pass | pass | sideslip_deg_peak_abs=7.78122421031132, sideslip_deg_settling_time_s=1.95, yaw_rate_dps_peak_abs=43.58892419186826, yaw_rate_dps_late_amplitude_ratio=0.00030904642122241437, roll_rate_dps_peak_abs=33.948608835979734 |
| train@elevator_power_increased_20pct | train | `train_yaw_doublet_4p6_m110` | yaw_doublet | pass | pass | sideslip_deg_peak_abs=7.808919348147326, sideslip_deg_settling_time_s=2.033333333333333, yaw_rate_dps_peak_abs=41.11969478434877, yaw_rate_dps_late_amplitude_ratio=0.00038905731313000624, roll_rate_dps_peak_abs=35.13911822763021 |
| train@aileron_power_reduced_20pct | train | `train_subsonic_reversal_1km_m082` | pitch_reversal | pass | pass | load_factor_max=8.85695824658877, pitch_reversal_onset_s=1, load_factor_step_overshoot_g=0, load_factor_step_overshoot_pct=0, load_factor_settling_time_from_reversal_s=1.4333333333333331, pitch_elevator_reversal_count=1, pitch_rate_dps_peak_abs=18.5814283136097, pitch_rate_dps_settling_time_s=4.208333333333333, pitch_rate_dps_late_zero_crossings=0, load_factor_late_amplitude_ratio=0.010855764515780247 |
| train@aileron_power_reduced_20pct | train | `train_subsonic_reversal_3km_m084` | pitch_reversal | pass | pass | load_factor_max=9.127840055293847, pitch_reversal_onset_s=1, load_factor_step_overshoot_g=0.15168063969827017, load_factor_step_overshoot_pct=1.269047804367798, load_factor_settling_time_from_reversal_s=1.3583333333333334, pitch_elevator_reversal_count=1, pitch_rate_dps_peak_abs=21.661524300976478, pitch_rate_dps_settling_time_s=4.8, pitch_rate_dps_late_zero_crossings=0, load_factor_late_amplitude_ratio=0.009522106345749667 |
| train@aileron_power_reduced_20pct | train | `train_transonic_pull_4p6_m090` | pitch_pull | pass | pass | load_factor_max=9.187422221187472, load_factor_overshoot_ratio=0.14189236765425758, pitch_rate_dps_peak_abs=19.428034445415285, pitch_rate_dps_settling_time_s=3.5083333333333333, pitch_rate_dps_late_zero_crossings=1, load_factor_late_amplitude_ratio=0.052159987478606014 |
| train@aileron_power_reduced_20pct | train | `train_transonic_pull_4p6_m100` | pitch_pull | pass | pass | load_factor_max=8.880831525422765, load_factor_overshoot_ratio=0.017366797978666672, pitch_rate_dps_peak_abs=17.950268866816685, pitch_rate_dps_settling_time_s=4.441666666666666, pitch_rate_dps_late_zero_crossings=0, load_factor_late_amplitude_ratio=0.011166777176789685 |
| train@aileron_power_reduced_20pct | train | `train_transonic_pull_4p6_m110` | pitch_pull | pass | pass | load_factor_max=8.751734683898906, load_factor_overshoot_ratio=0, pitch_rate_dps_peak_abs=15.674462049458617, pitch_rate_dps_settling_time_s=4.333333333333333, pitch_rate_dps_late_zero_crossings=0, load_factor_late_amplitude_ratio=0.01416509166805975 |
| train@aileron_power_reduced_20pct | train | `train_transonic_pull_4p6_m115` | pitch_pull | pass | pass | load_factor_max=8.577302475023599, load_factor_overshoot_ratio=0, pitch_rate_dps_peak_abs=14.567199966774723, pitch_rate_dps_settling_time_s=4.5, pitch_rate_dps_late_zero_crossings=0, load_factor_late_amplitude_ratio=0.009947761391776597 |
| train@aileron_power_reduced_20pct | train | `train_transonic_pull_10p5km_m100` | pitch_pull | pass | pass | load_factor_max=5.9774379226398136, load_factor_overshoot_ratio=0.2684374727219726, pitch_rate_dps_peak_abs=22.743402800184615, pitch_rate_dps_settling_time_s=2.4, pitch_rate_dps_late_zero_crossings=0, load_factor_late_amplitude_ratio=0.09089157453755156 |
| train@aileron_power_reduced_20pct | train | `train_lowq_aoa_pull_11km_m090` | pitch_pull | pass | pass | load_factor_max=5.331135946039113, load_factor_overshoot_ratio=0.4639996329860637, pitch_rate_dps_peak_abs=24.736923800728025, pitch_rate_dps_settling_time_s=3.525, pitch_rate_dps_late_zero_crossings=0, load_factor_late_amplitude_ratio=0.0790403756032761 |
| train@aileron_power_reduced_20pct | train | `train_supersonic_pull_11km_m190` | pitch_pull | pass | pass | load_factor_max=8.31256051099457, load_factor_overshoot_ratio=0.012637217420070438, pitch_rate_dps_peak_abs=11.941986688917687, pitch_rate_dps_settling_time_s=3.2, pitch_rate_dps_late_zero_crossings=0, load_factor_late_amplitude_ratio=0.01021725993091124 |
| train@aileron_power_reduced_20pct | train | `train_supersonic_pull_11km_m205` | pitch_pull | pass | pass | load_factor_max=8.363545190700941, load_factor_overshoot_ratio=0.008919857695116268, pitch_rate_dps_peak_abs=11.295014607882456, pitch_rate_dps_settling_time_s=2.825, pitch_rate_dps_late_zero_crossings=0, load_factor_late_amplitude_ratio=0.007745773772882864 |
| train@aileron_power_reduced_20pct | train | `train_supersonic_pull_11km_m220` | pitch_pull | pass | pass | load_factor_max=8.466365181657775, load_factor_overshoot_ratio=0.014036441748759945, pitch_rate_dps_peak_abs=10.579948995258537, pitch_rate_dps_settling_time_s=0.375, pitch_rate_dps_late_zero_crossings=0, load_factor_late_amplitude_ratio=0.013165293120610612 |
| train@aileron_power_reduced_20pct | train | `train_loaded_rolling_pull_11km_m195` | loaded_rolling_pull | pass | pass | load_factor_max=8.124417152430503, load_factor_target_attainment_ratio=1.4771667549873642, roll_rate_dps_peak_abs=95.84965870347563, alpha_deg_peak_abs=7.121346805481378, sideslip_deg_peak_abs=1.1203268386269447, pitch_rate_dps_settling_time_s=1.4916666666666667 |
| train@aileron_power_reduced_20pct | train | `train_loaded_rolling_pull_4p6_m110` | loaded_rolling_pull | pass | pass | load_factor_max=7.743869915423808, load_factor_target_attainment_ratio=1.5487739830847616, roll_rate_dps_peak_abs=70.56280856180562, alpha_deg_peak_abs=8.185487562334549, sideslip_deg_peak_abs=1.1234393760736994, pitch_rate_dps_settling_time_s=0.9583333333333334 |
| train@aileron_power_reduced_20pct | train | `train_opposite_stick_11km_m200` | opposite_stick_reversal | pass | pass | roll_rate_dps_peak_abs=134.11137885394479, roll_rate_dps_settling_time_s=1.8416666666666666, roll_rate_dps_late_amplitude_ratio=3.697233646281571E-05, sideslip_deg_peak_abs=1.1335197054206307, yaw_rate_dps_peak_abs=5.940730783346598 |
| train@aileron_power_reduced_20pct | train | `train_roll_pulse_11km_m090` | roll_pulse | pass | pass | roll_rate_dps_peak_abs=43.63437285323293, roll_rate_dps_settling_time_s=1.325, roll_rate_dps_late_amplitude_ratio=0.0018282446726334792, sideslip_deg_peak_abs=1.6158377559536226, yaw_rate_dps_peak_abs=3.5475051186597844 |
| train@aileron_power_reduced_20pct | train | `train_yaw_doublet_11km_m195` | yaw_doublet | pass | pass | sideslip_deg_peak_abs=7.805601002930721, sideslip_deg_settling_time_s=1.9583333333333333, yaw_rate_dps_peak_abs=43.556582957643684, yaw_rate_dps_late_amplitude_ratio=0.00032877304520512743, roll_rate_dps_peak_abs=39.71159406466799 |
| train@aileron_power_reduced_20pct | train | `train_yaw_doublet_4p6_m110` | yaw_doublet | pass | pass | sideslip_deg_peak_abs=7.827033242030919, sideslip_deg_settling_time_s=2.033333333333333, yaw_rate_dps_peak_abs=41.063666215269116, yaw_rate_dps_late_amplitude_ratio=0.0004014080135919332, roll_rate_dps_peak_abs=40.006985963940274 |
| train@aileron_power_increased_20pct | train | `train_subsonic_reversal_1km_m082` | pitch_reversal | pass | pass | load_factor_max=8.856957293523772, pitch_reversal_onset_s=1, load_factor_step_overshoot_g=0, load_factor_step_overshoot_pct=0, load_factor_settling_time_from_reversal_s=1.4333333333333331, pitch_elevator_reversal_count=1, pitch_rate_dps_peak_abs=18.58143657055066, pitch_rate_dps_settling_time_s=4.208333333333333, pitch_rate_dps_late_zero_crossings=0, load_factor_late_amplitude_ratio=0.010855509034793183 |
| train@aileron_power_increased_20pct | train | `train_subsonic_reversal_3km_m084` | pitch_reversal | pass | pass | load_factor_max=9.127844896060862, pitch_reversal_onset_s=1, load_factor_step_overshoot_g=0.15168548046528585, load_factor_step_overshoot_pct=1.2690883050194626, load_factor_settling_time_from_reversal_s=1.3583333333333334, pitch_elevator_reversal_count=1, pitch_rate_dps_peak_abs=21.661623395908933, pitch_rate_dps_settling_time_s=4.8, pitch_rate_dps_late_zero_crossings=0, load_factor_late_amplitude_ratio=0.009522166529199535 |
| train@aileron_power_increased_20pct | train | `train_transonic_pull_4p6_m090` | pitch_pull | pass | pass | load_factor_max=9.18745013922803, load_factor_overshoot_ratio=0.14189320242039297, pitch_rate_dps_peak_abs=19.428703686359988, pitch_rate_dps_settling_time_s=3.5083333333333333, pitch_rate_dps_late_zero_crossings=1, load_factor_late_amplitude_ratio=0.05215932128550138 |
| train@aileron_power_increased_20pct | train | `train_transonic_pull_4p6_m100` | pitch_pull | pass | pass | load_factor_max=8.880832680272102, load_factor_overshoot_ratio=0.01736667585848557, pitch_rate_dps_peak_abs=17.950282072435684, pitch_rate_dps_settling_time_s=4.441666666666666, pitch_rate_dps_late_zero_crossings=0, load_factor_late_amplitude_ratio=0.011166486223613832 |
| train@aileron_power_increased_20pct | train | `train_transonic_pull_4p6_m110` | pitch_pull | pass | pass | load_factor_max=8.751734915882688, load_factor_overshoot_ratio=0, pitch_rate_dps_peak_abs=15.67446483977433, pitch_rate_dps_settling_time_s=4.333333333333333, pitch_rate_dps_late_zero_crossings=0, load_factor_late_amplitude_ratio=0.014164782383533846 |
| train@aileron_power_increased_20pct | train | `train_transonic_pull_4p6_m115` | pitch_pull | pass | pass | load_factor_max=8.577303282933393, load_factor_overshoot_ratio=0, pitch_rate_dps_peak_abs=14.567202715735904, pitch_rate_dps_settling_time_s=4.5, pitch_rate_dps_late_zero_crossings=0, load_factor_late_amplitude_ratio=0.009947601742651633 |
| train@aileron_power_increased_20pct | train | `train_transonic_pull_10p5km_m100` | pitch_pull | pass | pass | load_factor_max=5.977440606711195, load_factor_overshoot_ratio=0.2684197945180915, pitch_rate_dps_peak_abs=22.744340482095456, pitch_rate_dps_settling_time_s=2.4, pitch_rate_dps_late_zero_crossings=0, load_factor_late_amplitude_ratio=0.09088786926039591 |
| train@aileron_power_increased_20pct | train | `train_lowq_aoa_pull_11km_m090` | pitch_pull | pass | pass | load_factor_max=5.331138776633671, load_factor_overshoot_ratio=0.4639560402844266, pitch_rate_dps_peak_abs=24.738025741934592, pitch_rate_dps_settling_time_s=3.525, pitch_rate_dps_late_zero_crossings=0, load_factor_late_amplitude_ratio=0.0790366203634567 |
| train@aileron_power_increased_20pct | train | `train_supersonic_pull_11km_m190` | pitch_pull | pass | pass | load_factor_max=8.312561528056401, load_factor_overshoot_ratio=0.01263731985313497, pitch_rate_dps_peak_abs=11.942330949643328, pitch_rate_dps_settling_time_s=3.2, pitch_rate_dps_late_zero_crossings=0, load_factor_late_amplitude_ratio=0.01021733185688436 |
| train@aileron_power_increased_20pct | train | `train_supersonic_pull_11km_m205` | pitch_pull | pass | pass | load_factor_max=8.363545935529093, load_factor_overshoot_ratio=0.008919940532201161, pitch_rate_dps_peak_abs=11.29527729583528, pitch_rate_dps_settling_time_s=2.825, pitch_rate_dps_late_zero_crossings=0, load_factor_late_amplitude_ratio=0.007745819734857762 |
| train@aileron_power_increased_20pct | train | `train_supersonic_pull_11km_m220` | pitch_pull | pass | pass | load_factor_max=8.466365584131408, load_factor_overshoot_ratio=0.01403650108570068, pitch_rate_dps_peak_abs=10.580129460675026, pitch_rate_dps_settling_time_s=0.375, pitch_rate_dps_late_zero_crossings=0, load_factor_late_amplitude_ratio=0.013165329104633383 |
| train@aileron_power_increased_20pct | train | `train_loaded_rolling_pull_11km_m195` | loaded_rolling_pull | pass | pass | load_factor_max=8.201011143126061, load_factor_target_attainment_ratio=1.4910929351138293, roll_rate_dps_peak_abs=107.39347173615036, alpha_deg_peak_abs=6.969511541012605, sideslip_deg_peak_abs=1.230825675472004, pitch_rate_dps_settling_time_s=1.5166666666666666 |
| train@aileron_power_increased_20pct | train | `train_loaded_rolling_pull_4p6_m110` | loaded_rolling_pull | pass | pass | load_factor_max=7.815760343288793, load_factor_target_attainment_ratio=1.5631520686577587, roll_rate_dps_peak_abs=81.91951064650966, alpha_deg_peak_abs=7.949672070104119, sideslip_deg_peak_abs=1.2757965901348505, pitch_rate_dps_settling_time_s=0.8583333333333333 |
| train@aileron_power_increased_20pct | train | `train_opposite_stick_11km_m200` | opposite_stick_reversal | pass | pass | roll_rate_dps_peak_abs=148.66629975274742, roll_rate_dps_settling_time_s=1.7916666666666667, roll_rate_dps_late_amplitude_ratio=2.3119541430976865E-05, sideslip_deg_peak_abs=1.2852011973046693, yaw_rate_dps_peak_abs=7.890266377061075 |
| train@aileron_power_increased_20pct | train | `train_roll_pulse_11km_m090` | roll_pulse | pass | pass | roll_rate_dps_peak_abs=49.26329518643154, roll_rate_dps_settling_time_s=1.2666666666666666, roll_rate_dps_late_amplitude_ratio=0.0013123224664576985, sideslip_deg_peak_abs=1.7834183556965157, yaw_rate_dps_peak_abs=3.8887270743138576 |
| train@aileron_power_increased_20pct | train | `train_yaw_doublet_11km_m195` | yaw_doublet | pass | pass | sideslip_deg_peak_abs=7.75642172016698, sideslip_deg_settling_time_s=1.95, yaw_rate_dps_peak_abs=43.61241748664154, yaw_rate_dps_late_amplitude_ratio=0.00028694829971922457, roll_rate_dps_peak_abs=29.861198070456922 |
| train@aileron_power_increased_20pct | train | `train_yaw_doublet_4p6_m110` | yaw_doublet | pass | pass | sideslip_deg_peak_abs=7.786416217225918, sideslip_deg_settling_time_s=2.025, yaw_rate_dps_peak_abs=41.15870944776394, yaw_rate_dps_late_amplitude_ratio=0.00037307494645080275, roll_rate_dps_peak_abs=31.665564957442808 |
| train@slew_reduced_20pct | train | `train_subsonic_reversal_1km_m082` | pitch_reversal | pass | pass | load_factor_max=8.864823609765855, pitch_reversal_onset_s=1, load_factor_step_overshoot_g=0, load_factor_step_overshoot_pct=0, load_factor_settling_time_from_reversal_s=1.4083333333333332, pitch_elevator_reversal_count=1, pitch_rate_dps_peak_abs=18.992899724016105, pitch_rate_dps_settling_time_s=4.166666666666667, pitch_rate_dps_late_zero_crossings=0, load_factor_late_amplitude_ratio=0.010955252023664758 |
| train@slew_reduced_20pct | train | `train_subsonic_reversal_3km_m084` | pitch_reversal | pass | pass | load_factor_max=9.149669739715874, pitch_reversal_onset_s=1, load_factor_step_overshoot_g=0.1735103241202971, load_factor_step_overshoot_pct=1.4516875475869921, load_factor_settling_time_from_reversal_s=1.3333333333333335, pitch_elevator_reversal_count=1, pitch_rate_dps_peak_abs=22.17679768355927, pitch_rate_dps_settling_time_s=4.783333333333333, pitch_rate_dps_late_zero_crossings=0, load_factor_late_amplitude_ratio=0.009332376854438811 |
| train@slew_reduced_20pct | train | `train_transonic_pull_4p6_m090` | pitch_pull | pass | pass | load_factor_max=9.19442908519186, load_factor_overshoot_ratio=0.1430209912240214, pitch_rate_dps_peak_abs=19.60088672821565, pitch_rate_dps_settling_time_s=3.5, pitch_rate_dps_late_zero_crossings=1, load_factor_late_amplitude_ratio=0.052338962797413645 |
| train@slew_reduced_20pct | train | `train_transonic_pull_4p6_m100` | pitch_pull | pass | pass | load_factor_max=8.881154596142071, load_factor_overshoot_ratio=0.01742102161504998, pitch_rate_dps_peak_abs=17.951969435335865, pitch_rate_dps_settling_time_s=4.441666666666666, pitch_rate_dps_late_zero_crossings=0, load_factor_late_amplitude_ratio=0.011189208298033165 |
| train@slew_reduced_20pct | train | `train_transonic_pull_4p6_m110` | pitch_pull | pass | pass | load_factor_max=8.751843005344384, load_factor_overshoot_ratio=0, pitch_rate_dps_peak_abs=15.675161169568428, pitch_rate_dps_settling_time_s=4.333333333333333, pitch_rate_dps_late_zero_crossings=0, load_factor_late_amplitude_ratio=0.014185003912514024 |
| train@slew_reduced_20pct | train | `train_transonic_pull_4p6_m115` | pitch_pull | pass | pass | load_factor_max=8.577555098272493, load_factor_overshoot_ratio=0, pitch_rate_dps_peak_abs=14.568082557009296, pitch_rate_dps_settling_time_s=4.5, pitch_rate_dps_late_zero_crossings=0, load_factor_late_amplitude_ratio=0.009980898587154445 |
| train@slew_reduced_20pct | train | `train_transonic_pull_10p5km_m100` | pitch_pull | pass | pass | load_factor_max=5.977913147040113, load_factor_overshoot_ratio=0.2667726758628237, pitch_rate_dps_peak_abs=23.055933644216914, pitch_rate_dps_settling_time_s=2.4, pitch_rate_dps_late_zero_crossings=0, load_factor_late_amplitude_ratio=0.0911263046190839 |
| train@slew_reduced_20pct | train | `train_lowq_aoa_pull_11km_m090` | pitch_pull | pass | pass | load_factor_max=5.332179929743608, load_factor_overshoot_ratio=0.4608307166554186, pitch_rate_dps_peak_abs=24.960049521305844, pitch_rate_dps_settling_time_s=3.525, pitch_rate_dps_late_zero_crossings=0, load_factor_late_amplitude_ratio=0.0794141105562918 |
| train@slew_reduced_20pct | train | `train_supersonic_pull_11km_m190` | pitch_pull | pass | pass | load_factor_max=8.31292429604312, load_factor_overshoot_ratio=0.012673686914686587, pitch_rate_dps_peak_abs=12.147136259785494, pitch_rate_dps_settling_time_s=3.158333333333333, pitch_rate_dps_late_zero_crossings=0, load_factor_late_amplitude_ratio=0.010298181055055438 |
| train@slew_reduced_20pct | train | `train_supersonic_pull_11km_m205` | pitch_pull | pass | pass | load_factor_max=8.363844305321606, load_factor_overshoot_ratio=0.008948969208311973, pitch_rate_dps_peak_abs=11.469180914146156, pitch_rate_dps_settling_time_s=2.783333333333333, pitch_rate_dps_late_zero_crossings=0, load_factor_late_amplitude_ratio=0.0078117063724520205 |
| train@slew_reduced_20pct | train | `train_supersonic_pull_11km_m220` | pitch_pull | pass | pass | load_factor_max=8.466555600940056, load_factor_overshoot_ratio=0.014055235554014084, pitch_rate_dps_peak_abs=10.722691588980302, pitch_rate_dps_settling_time_s=0.3833333333333333, pitch_rate_dps_late_zero_crossings=0, load_factor_late_amplitude_ratio=0.013267932944074344 |
| train@slew_reduced_20pct | train | `train_loaded_rolling_pull_11km_m195` | loaded_rolling_pull | pass | pass | load_factor_max=8.167897023731733, load_factor_target_attainment_ratio=1.4850721861330423, roll_rate_dps_peak_abs=102.42393329487936, alpha_deg_peak_abs=7.036332886302399, sideslip_deg_peak_abs=1.187419191518615, pitch_rate_dps_settling_time_s=1.5083333333333333 |
| train@slew_reduced_20pct | train | `train_loaded_rolling_pull_4p6_m110` | loaded_rolling_pull | pass | pass | load_factor_max=7.782909656411441, load_factor_target_attainment_ratio=1.5565819312822882, roll_rate_dps_peak_abs=76.977755702353, alpha_deg_peak_abs=8.055378318400713, sideslip_deg_peak_abs=1.213456038380718, pitch_rate_dps_settling_time_s=0.9 |
| train@slew_reduced_20pct | train | `train_opposite_stick_11km_m200` | opposite_stick_reversal | pass | pass | roll_rate_dps_peak_abs=142.43380143094566, roll_rate_dps_settling_time_s=1.825, roll_rate_dps_late_amplitude_ratio=3.0053188341370808E-05, sideslip_deg_peak_abs=1.210018938746571, yaw_rate_dps_peak_abs=6.645548147123081 |
| train@slew_reduced_20pct | train | `train_roll_pulse_11km_m090` | roll_pulse | pass | pass | roll_rate_dps_peak_abs=46.847676194770195, roll_rate_dps_settling_time_s=1.3083333333333333, roll_rate_dps_late_amplitude_ratio=0.0015676297093937732, sideslip_deg_peak_abs=1.7212139178689065, yaw_rate_dps_peak_abs=3.7643174614338237 |
| train@slew_reduced_20pct | train | `train_yaw_doublet_11km_m195` | yaw_doublet | pass | pass | sideslip_deg_peak_abs=7.699746342655316, sideslip_deg_settling_time_s=1.9666666666666666, yaw_rate_dps_peak_abs=41.835021564032296, yaw_rate_dps_late_amplitude_ratio=0.0003210508835017996, roll_rate_dps_peak_abs=35.08321967405808 |
| train@slew_reduced_20pct | train | `train_yaw_doublet_4p6_m110` | yaw_doublet | pass | pass | sideslip_deg_peak_abs=7.717124188075739, sideslip_deg_settling_time_s=2.0416666666666665, yaw_rate_dps_peak_abs=39.9113768270274, yaw_rate_dps_late_amplitude_ratio=0.00039076715579041814, roll_rate_dps_peak_abs=35.70604082099443 |
| train@slew_increased_20pct | train | `train_subsonic_reversal_1km_m082` | pitch_reversal | pass | pass | load_factor_max=8.852248694769443, pitch_reversal_onset_s=1, load_factor_step_overshoot_g=0, load_factor_step_overshoot_pct=0, load_factor_settling_time_from_reversal_s=1.4500000000000002, pitch_elevator_reversal_count=1, pitch_rate_dps_peak_abs=18.339153165690263, pitch_rate_dps_settling_time_s=4.233333333333333, pitch_rate_dps_late_zero_crossings=0, load_factor_late_amplitude_ratio=0.010778151559611315 |
| train@slew_increased_20pct | train | `train_subsonic_reversal_3km_m084` | pitch_reversal | pass | pass | load_factor_max=9.114612547643516, pitch_reversal_onset_s=1, load_factor_step_overshoot_g=0.13845313204793896, load_factor_step_overshoot_pct=1.1583788384779967, load_factor_settling_time_from_reversal_s=1.375, pitch_elevator_reversal_count=1, pitch_rate_dps_peak_abs=21.346499313437924, pitch_rate_dps_settling_time_s=4.808333333333334, pitch_rate_dps_late_zero_crossings=0, load_factor_late_amplitude_ratio=0.009632295349562931 |
| train@slew_increased_20pct | train | `train_transonic_pull_4p6_m090` | pitch_pull | pass | pass | load_factor_max=9.183116753177769, load_factor_overshoot_ratio=0.14118752790104241, pitch_rate_dps_peak_abs=19.39521962075645, pitch_rate_dps_settling_time_s=3.5083333333333333, pitch_rate_dps_late_zero_crossings=1, load_factor_late_amplitude_ratio=0.051969784858489056 |
| train@slew_increased_20pct | train | `train_transonic_pull_4p6_m100` | pitch_pull | pass | pass | load_factor_max=8.880631178332843, load_factor_overshoot_ratio=0.017332375839265852, pitch_rate_dps_peak_abs=17.949188439212293, pitch_rate_dps_settling_time_s=4.441666666666666, pitch_rate_dps_late_zero_crossings=0, load_factor_late_amplitude_ratio=0.011134699744058563 |
| train@slew_increased_20pct | train | `train_transonic_pull_4p6_m110` | pitch_pull | pass | pass | load_factor_max=8.751664977047284, load_factor_overshoot_ratio=0, pitch_rate_dps_peak_abs=15.67401239698986, pitch_rate_dps_settling_time_s=4.333333333333333, pitch_rate_dps_late_zero_crossings=0, load_factor_late_amplitude_ratio=0.014129097481466369 |
| train@slew_increased_20pct | train | `train_transonic_pull_4p6_m115` | pitch_pull | pass | pass | load_factor_max=8.577138823305122, load_factor_overshoot_ratio=0, pitch_rate_dps_peak_abs=14.566628297519427, pitch_rate_dps_settling_time_s=4.5, pitch_rate_dps_late_zero_crossings=0, load_factor_late_amplitude_ratio=0.009909314403064215 |
| train@slew_increased_20pct | train | `train_transonic_pull_10p5km_m100` | pitch_pull | pass | pass | load_factor_max=5.977144349266622, load_factor_overshoot_ratio=0.26934037388563237, pitch_rate_dps_peak_abs=22.554851361848236, pitch_rate_dps_settling_time_s=2.408333333333333, pitch_rate_dps_late_zero_crossings=0, load_factor_late_amplitude_ratio=0.09054463096608 |
| train@slew_increased_20pct | train | `train_lowq_aoa_pull_11km_m090` | pitch_pull | pass | pass | load_factor_max=5.330528240685048, load_factor_overshoot_ratio=0.4657839957034355, pitch_rate_dps_peak_abs=24.584134454765206, pitch_rate_dps_settling_time_s=3.525, pitch_rate_dps_late_zero_crossings=0, load_factor_late_amplitude_ratio=0.07865269537374543 |
| train@slew_increased_20pct | train | `train_supersonic_pull_11km_m190` | pitch_pull | pass | pass | load_factor_max=8.312333523416932, load_factor_overshoot_ratio=0.012614575611879482, pitch_rate_dps_peak_abs=11.809125084080957, pitch_rate_dps_settling_time_s=3.225, pitch_rate_dps_late_zero_crossings=0, load_factor_late_amplitude_ratio=0.010145325551662296 |
| train@slew_increased_20pct | train | `train_supersonic_pull_11km_m205` | pitch_pull | pass | pass | load_factor_max=8.363355868416006, load_factor_overshoot_ratio=0.008901617137259047, pitch_rate_dps_peak_abs=11.179031756441974, pitch_rate_dps_settling_time_s=2.8583333333333334, pitch_rate_dps_late_zero_crossings=0, load_factor_late_amplitude_ratio=0.007686785038437361 |
| train@slew_increased_20pct | train | `train_supersonic_pull_11km_m220` | pitch_pull | pass | pass | load_factor_max=8.466240733780346, load_factor_overshoot_ratio=0.014024227911434225, pitch_rate_dps_peak_abs=10.481584131329557, pitch_rate_dps_settling_time_s=0.36666666666666664, pitch_rate_dps_late_zero_crossings=0, load_factor_late_amplitude_ratio=0.01308466450857455 |
| train@slew_increased_20pct | train | `train_loaded_rolling_pull_11km_m195` | loaded_rolling_pull | pass | pass | load_factor_max=8.169718085320312, load_factor_target_attainment_ratio=1.4854032882400567, roll_rate_dps_peak_abs=102.56411015907727, alpha_deg_peak_abs=7.029636059614838, sideslip_deg_peak_abs=1.1825422087450161, pitch_rate_dps_settling_time_s=1.5 |
| train@slew_increased_20pct | train | `train_loaded_rolling_pull_4p6_m110` | loaded_rolling_pull | pass | pass | load_factor_max=7.783755939086878, load_factor_target_attainment_ratio=1.5567511878173756, roll_rate_dps_peak_abs=77.01595043709156, alpha_deg_peak_abs=8.049145360076578, sideslip_deg_peak_abs=1.2096715016346486, pitch_rate_dps_settling_time_s=0.8916666666666666 |
| train@slew_increased_20pct | train | `train_opposite_stick_11km_m200` | opposite_stick_reversal | pass | pass | roll_rate_dps_peak_abs=142.4611604763564, roll_rate_dps_settling_time_s=1.8, roll_rate_dps_late_amplitude_ratio=2.8287078226014193E-05, sideslip_deg_peak_abs=1.224414385119115, yaw_rate_dps_peak_abs=7.115989420187659 |
| train@slew_increased_20pct | train | `train_roll_pulse_11km_m090` | roll_pulse | pass | pass | roll_rate_dps_peak_abs=46.89405834697283, roll_rate_dps_settling_time_s=1.2833333333333332, roll_rate_dps_late_amplitude_ratio=0.0014912910966246, sideslip_deg_peak_abs=1.7083594937168125, yaw_rate_dps_peak_abs=3.732401081358322 |
| train@slew_increased_20pct | train | `train_yaw_doublet_11km_m195` | yaw_doublet | pass | pass | sideslip_deg_peak_abs=7.8245964107014006, sideslip_deg_settling_time_s=1.9416666666666667, yaw_rate_dps_peak_abs=44.64168606118801, yaw_rate_dps_late_amplitude_ratio=0.00029303823931967364, roll_rate_dps_peak_abs=33.496347267362104 |
| train@slew_increased_20pct | train | `train_yaw_doublet_4p6_m110` | yaw_doublet | pass | pass | sideslip_deg_peak_abs=7.848807835262376, sideslip_deg_settling_time_s=2.0166666666666666, yaw_rate_dps_peak_abs=41.86608266583659, yaw_rate_dps_late_amplitude_ratio=0.00038331217771295857, roll_rate_dps_peak_abs=35.10132276823626 |
| holdout | holdout | `holdout_subsonic_reversal_1p5km_m085` | pitch_reversal | pass | pass | load_factor_max=8.815648889620814, pitch_reversal_onset_s=1, load_factor_step_overshoot_g=0, load_factor_step_overshoot_pct=0, load_factor_settling_time_from_reversal_s=1.5083333333333333, pitch_elevator_reversal_count=1, pitch_rate_dps_peak_abs=18.220693761065764, pitch_rate_dps_settling_time_s=4.391666666666667, pitch_rate_dps_late_zero_crossings=0, load_factor_late_amplitude_ratio=0.009102370285413733 |
| holdout | holdout | `holdout_subsonic_reversal_2km_m086` | pitch_reversal | pass | pass | load_factor_max=8.828473758123286, pitch_reversal_onset_s=1, load_factor_step_overshoot_g=0, load_factor_step_overshoot_pct=0, load_factor_settling_time_from_reversal_s=1.4916666666666667, pitch_elevator_reversal_count=1, pitch_rate_dps_peak_abs=18.802333632885453, pitch_rate_dps_settling_time_s=4.541666666666667, pitch_rate_dps_late_zero_crossings=0, load_factor_late_amplitude_ratio=0.009011642298193753 |
| holdout | holdout | `holdout_transonic_pull_4p6_m095` | pitch_pull | pass | pass | load_factor_max=9.002452370028271, load_factor_overshoot_ratio=0.051775744000510014, pitch_rate_dps_peak_abs=19.073703583284747, pitch_rate_dps_settling_time_s=4.383333333333333, pitch_rate_dps_late_zero_crossings=0, load_factor_late_amplitude_ratio=0.018135898952769926 |
| holdout | holdout | `holdout_transonic_pull_4p6_m105` | pitch_pull | pass | pass | load_factor_max=8.810143898620137, load_factor_overshoot_ratio=0.0010444165232621028, pitch_rate_dps_peak_abs=16.837800952616632, pitch_rate_dps_settling_time_s=4.391666666666667, pitch_rate_dps_late_zero_crossings=0, load_factor_late_amplitude_ratio=0.001024272395227979 |
| holdout | holdout | `holdout_transonic_pull_4p6_m112` | pitch_pull | pass | pass | load_factor_max=8.699394592335393, load_factor_overshoot_ratio=0, pitch_rate_dps_peak_abs=15.246969519133929, pitch_rate_dps_settling_time_s=4.408333333333333, pitch_rate_dps_late_zero_crossings=0, load_factor_late_amplitude_ratio=0.017353762063770147 |
| holdout | holdout | `holdout_transonic_pull_10p5km_m105` | pitch_pull | pass | pass | load_factor_max=6.020428461089429, load_factor_overshoot_ratio=0.16260669622284737, pitch_rate_dps_peak_abs=21.460518629496004, pitch_rate_dps_settling_time_s=1.65, pitch_rate_dps_late_zero_crossings=0, load_factor_late_amplitude_ratio=0.08194140294951434 |
| holdout | holdout | `holdout_supersonic_pull_11km_m198` | pitch_pull | pass | pass | load_factor_max=8.339179102590174, load_factor_overshoot_ratio=0.009701618407618611, pitch_rate_dps_peak_abs=11.612591625000217, pitch_rate_dps_settling_time_s=2.5666666666666664, pitch_rate_dps_late_zero_crossings=0, load_factor_late_amplitude_ratio=0.008882184766798964 |
| holdout | holdout | `holdout_loaded_rolling_pull_11km_m202` | loaded_rolling_pull | pass | pass | load_factor_max=8.167216635197567, load_factor_target_attainment_ratio=1.4849484791268304, roll_rate_dps_peak_abs=103.7052137510211, alpha_deg_peak_abs=6.360410441193821, sideslip_deg_peak_abs=1.0691235010291147, pitch_rate_dps_settling_time_s=1.4833333333333334 |
| holdout | holdout | `holdout_opposite_stick_highq_4p6_m110` | opposite_stick_reversal | pass | pass | roll_rate_dps_peak_abs=113.07909373170676, roll_rate_dps_settling_time_s=1.825, roll_rate_dps_late_amplitude_ratio=4.548529609345892E-05, sideslip_deg_peak_abs=1.2234487674907382, yaw_rate_dps_peak_abs=5.198738454257601 |
| holdout | holdout | `holdout_roll_pulse_lowq_11km_m088` | roll_pulse | pass | pass | roll_rate_dps_peak_abs=46.10450717646992, roll_rate_dps_settling_time_s=1.3, roll_rate_dps_late_amplitude_ratio=0.0018153130655261403, sideslip_deg_peak_abs=1.7896157435878064, yaw_rate_dps_peak_abs=3.858178885732905 |
| holdout | holdout | `holdout_yaw_doublet_11km_m202` | yaw_doublet | pass | pass | sideslip_deg_peak_abs=7.096277018280715, sideslip_deg_settling_time_s=1.925, yaw_rate_dps_peak_abs=41.29844904118336, yaw_rate_dps_late_amplitude_ratio=0.00017354538953713155, roll_rate_dps_peak_abs=28.921869851973337 |
| holdout | holdout | `holdout_lowq_aoa_pull_13km_m092` | pitch_pull | pass | pass | load_factor_max=4.2382220645782525, load_factor_overshoot_ratio=0.4130181311984586, pitch_rate_dps_peak_abs=23.563213923970565, pitch_rate_dps_settling_time_s=4.725, pitch_rate_dps_late_zero_crossings=1, load_factor_late_amplitude_ratio=0.04379506581151475 |

Full per-scenario metrics, pass/fail and failures are in `scenarios.csv` and `summary.json`. Perturbed corners (`train@<id>`) use the profile-declared test-side plant multipliers; their metrics are gate evidence, not MIL or structural claims.

## Top train-feasible candidates

| Index | Source | Total | Performance | Regularization | Train feasible | Holdout passed | Bound hits | Parameter values |
| --- | --- | --- | --- | --- | --- | --- | --- | --- |
| 12 | optimizer | 9.765892290849958 | 9.460892290849959 | 0.30500000000000005 | yes | pass | lateral_tail_exponent:min | roll_damping_s=0.5375, yaw_damping_s=1.9500000000000002, pitch_damping_s=2.4, pitch_tail_exponent=1, lateral_tail_exponent=0, pitch_proportional=0.07, pitch_integral=0.3 |
| 11 | optimizer | 9.796999271933887 | 9.491999271933887 | 0.30500000000000005 | yes | pass | lateral_tail_exponent:min | roll_damping_s=0.575, yaw_damping_s=1.8250000000000002, pitch_damping_s=2.4, pitch_tail_exponent=1, lateral_tail_exponent=0, pitch_proportional=0.07, pitch_integral=0.3 |
| 8 | optimizer | 9.860570536272267 | 9.610570536272267 | 0.25 | yes | pass | lateral_tail_exponent:min | roll_damping_s=0.5375, yaw_damping_s=1.8250000000000002, pitch_damping_s=2.4, pitch_tail_exponent=1, lateral_tail_exponent=0, pitch_proportional=0.07, pitch_integral=0.3 |
| 10 | optimizer | 9.860570536272267 | 9.610570536272267 | 0.25 | yes | pass | lateral_tail_exponent:min | roll_damping_s=0.5375, yaw_damping_s=1.8250000000000002, pitch_damping_s=2.4, pitch_tail_exponent=1, lateral_tail_exponent=0, pitch_proportional=0.07, pitch_integral=0.3 |
| 15 | optimizer | 9.872332927613533 | 9.612332927613533 | 0.26 | yes | pass |  | roll_damping_s=0.5375, yaw_damping_s=1.8250000000000002, pitch_damping_s=2.4, pitch_tail_exponent=1, lateral_tail_exponent=0.05, pitch_proportional=0.07, pitch_integral=0.3 |

## Sensitivity (one-at-a-time around frozen baseline)

| Parameter | Direction | Physical value | Train feasible | Performance | Regularization | Total | Delta total | First failure |
| --- | --- | --- | --- | --- | --- | --- | --- | --- |
| `roll_damping_s` | decrease | 0.275 | no | 12.811316257978252 | 0.020000000000000004 | 12.831316257978251 | +0.342431 | nonregression_roll_rate_peak: roll_rate_dps_peak_abs=158.84451442977206 regresses beyond baseline 137.79308916875524 + 0.1 relative allowance (151.57239808563077) |
| `roll_damping_s` | increase | 0.42500000000000004 | yes | 12.80269174722039 | 0.020000000000000014 | 12.82269174722039 | +0.333806 | none |
| `yaw_damping_s` | decrease | 0.95 | yes | 14.11902749696727 | 0.020000000000000004 | 14.13902749696727 | +1.650142 | none |
| `yaw_damping_s` | increase | 1.45 | yes | 11.360762077302729 | 0.020000000000000014 | 11.380762077302728 | -1.108124 | none |
| `pitch_damping_s` | decrease | 1.88 | no | 13.430916108252168 | 0.020000000000000004 | 13.450916108252168 | +0.96203 | handling_pitch_pull_load_overshoot: load_factor_overshoot_ratio=0.6697852910229033 exceeds max 0.65 |
| `pitch_damping_s` | increase | 2.92 | no | 19.184775163779996 | 0.020000000000000014 | 19.204775163779995 | +6.71589 | handling_reversal_elevator_reversals: pitch_elevator_reversal_count=3 exceeds max 2 |
| `pitch_tail_exponent` | decrease | 0.88 | yes | 12.48214056740436 | 0.03999999999999998 | 12.522140567404358 | +0.033255 | none |
| `pitch_tail_exponent` | increase | 1.1199999999999999 | yes | 12.497530043291041 | 0.03999999999999998 | 12.53753004329104 | +0.048644 | none |
| `lateral_tail_exponent` | increase | 0.1 | yes | 12.499920799374667 | 0.04000000000000001 | 12.539920799374666 | +0.051035 | none |
| `pitch_proportional` | decrease | 0.047 | no | 14.966529037910545 | 0.030000000000000006 | 14.996529037910545 | +2.507643 | handling_reversal_settling: load_factor_settling_time_from_reversal_s=2.1083333333333334 exceeds max 2 |
| `pitch_proportional` | increase | 0.09300000000000001 | yes | 13.180247528404866 | 0.030000000000000006 | 13.210247528404865 | +0.721362 | none |
| `pitch_integral` | decrease | 0.15500000000000003 | no | 62.14229224577169 | 0.030000000000000006 | 62.17229224577169 | +49.683407 | handling_reversal_elevator_reversals: pitch_elevator_reversal_count=3 exceeds max 2 |
| `pitch_integral` | increase | 0.44499999999999995 | no | 35.623743883376044 | 0.029999999999999985 | 35.653743883376045 | +23.164858 | handling_reversal_step_overshoot_g: load_factor_step_overshoot_g=1.1742264623914842 exceeds max 0.96 |

## Worst cases and hard-gate rejections

| Index | Source | Train feasible | Performance cost | First failure |
| --- | --- | --- | --- | --- |
| 5 | screen | no | 915.3108157771281 | validity.aero_flags: aerodynamic tables reported out-of-range flags |
| 3 | screen | no | 81.18019433115197 | handling_reversal_elevator_reversals: pitch_elevator_reversal_count=5 exceeds max 2 |
| 32 | optimizer | no | 64.53029536865793 | handling_reversal_elevator_reversals: pitch_elevator_reversal_count=3 exceeds max 2 |
| 30 | optimizer | no | 63.81741591354782 | envelope_roll_rate_peak: roll_rate_dps_peak_abs=320.19771705062954 exceeds max 240 |
| 4 | screen | no | 63.5324131000649 | envelope_roll_rate_peak: roll_rate_dps_peak_abs=252.97213528149584 exceeds max 240 |

## Hard-gate failure counts across search and sensitivity evaluations

| Rule | Failures |
| --- | --- |
| `envelope_alpha_peak` | 2 |
| `envelope_load_factor_max` | 68 |
| `envelope_load_factor_min` | 181 |
| `envelope_pitch_rate_peak` | 81 |
| `envelope_roll_rate_peak` | 14 |
| `handling_alpha_late_amplitude` | 6 |
| `handling_load_factor_late_amplitude` | 11 |
| `handling_pitch_pull_load_overshoot` | 22 |
| `handling_pitch_rate_late_amplitude` | 71 |
| `handling_pitch_reversal_loaded_overshoot` | 16 |
| `handling_reversal_elevator_reversals` | 261 |
| `handling_reversal_settling` | 376 |
| `handling_reversal_step_overshoot_g` | 34 |
| `handling_reversal_step_overshoot_pct` | 34 |
| `handling_slew_saturation` | 12 |
| `handling_surface_saturation` | 15 |
| `nonregression_load_factor_retention` | 960 |
| `nonregression_loaded_pull_attainment_retention` | 23 |
| `nonregression_pitch_rate_peak` | 1973 |
| `nonregression_roll_rate_peak` | 147 |
| `nonregression_sideslip_peak` | 425 |
| `validity.aero_flags` | 16 |

## Held-out validation detail

| Candidate | Scenario | Passed | Failures |
| --- | --- | --- | --- |
| 12 | `holdout_subsonic_reversal_1p5km_m085` | pass | none |
| 12 | `holdout_subsonic_reversal_2km_m086` | pass | none |
| 12 | `holdout_transonic_pull_4p6_m095` | pass | none |
| 12 | `holdout_transonic_pull_4p6_m105` | pass | none |
| 12 | `holdout_transonic_pull_4p6_m112` | pass | none |
| 12 | `holdout_transonic_pull_10p5km_m105` | pass | none |
| 12 | `holdout_supersonic_pull_11km_m198` | pass | none |
| 12 | `holdout_loaded_rolling_pull_11km_m202` | pass | none |
| 12 | `holdout_opposite_stick_highq_4p6_m110` | pass | none |
| 12 | `holdout_roll_pulse_lowq_11km_m088` | pass | none |
| 12 | `holdout_yaw_doublet_11km_m202` | pass | none |
| 12 | `holdout_lowq_aoa_pull_13km_m092` | pass | none |
| 11 | `holdout_subsonic_reversal_1p5km_m085` | pass | none |
| 11 | `holdout_subsonic_reversal_2km_m086` | pass | none |
| 11 | `holdout_transonic_pull_4p6_m095` | pass | none |
| 11 | `holdout_transonic_pull_4p6_m105` | pass | none |
| 11 | `holdout_transonic_pull_4p6_m112` | pass | none |
| 11 | `holdout_transonic_pull_10p5km_m105` | pass | none |
| 11 | `holdout_supersonic_pull_11km_m198` | pass | none |
| 11 | `holdout_loaded_rolling_pull_11km_m202` | pass | none |
| 11 | `holdout_opposite_stick_highq_4p6_m110` | pass | none |
| 11 | `holdout_roll_pulse_lowq_11km_m088` | pass | none |
| 11 | `holdout_yaw_doublet_11km_m202` | pass | none |
| 11 | `holdout_lowq_aoa_pull_13km_m092` | pass | none |
| 8 | `holdout_subsonic_reversal_1p5km_m085` | pass | none |
| 8 | `holdout_subsonic_reversal_2km_m086` | pass | none |
| 8 | `holdout_transonic_pull_4p6_m095` | pass | none |
| 8 | `holdout_transonic_pull_4p6_m105` | pass | none |
| 8 | `holdout_transonic_pull_4p6_m112` | pass | none |
| 8 | `holdout_transonic_pull_10p5km_m105` | pass | none |
| 8 | `holdout_supersonic_pull_11km_m198` | pass | none |
| 8 | `holdout_loaded_rolling_pull_11km_m202` | pass | none |
| 8 | `holdout_opposite_stick_highq_4p6_m110` | pass | none |
| 8 | `holdout_roll_pulse_lowq_11km_m088` | pass | none |
| 8 | `holdout_yaw_doublet_11km_m202` | pass | none |
| 8 | `holdout_lowq_aoa_pull_13km_m092` | pass | none |
| 10 | `holdout_subsonic_reversal_1p5km_m085` | pass | none |
| 10 | `holdout_subsonic_reversal_2km_m086` | pass | none |
| 10 | `holdout_transonic_pull_4p6_m095` | pass | none |
| 10 | `holdout_transonic_pull_4p6_m105` | pass | none |
| 10 | `holdout_transonic_pull_4p6_m112` | pass | none |
| 10 | `holdout_transonic_pull_10p5km_m105` | pass | none |
| 10 | `holdout_supersonic_pull_11km_m198` | pass | none |
| 10 | `holdout_loaded_rolling_pull_11km_m202` | pass | none |
| 10 | `holdout_opposite_stick_highq_4p6_m110` | pass | none |
| 10 | `holdout_roll_pulse_lowq_11km_m088` | pass | none |
| 10 | `holdout_yaw_doublet_11km_m202` | pass | none |
| 10 | `holdout_lowq_aoa_pull_13km_m092` | pass | none |
| 15 | `holdout_subsonic_reversal_1p5km_m085` | pass | none |
| 15 | `holdout_subsonic_reversal_2km_m086` | pass | none |
| 15 | `holdout_transonic_pull_4p6_m095` | pass | none |
| 15 | `holdout_transonic_pull_4p6_m105` | pass | none |
| 15 | `holdout_transonic_pull_4p6_m112` | pass | none |
| 15 | `holdout_transonic_pull_10p5km_m105` | pass | none |
| 15 | `holdout_supersonic_pull_11km_m198` | pass | none |
| 15 | `holdout_loaded_rolling_pull_11km_m202` | pass | none |
| 15 | `holdout_opposite_stick_highq_4p6_m110` | pass | none |
| 15 | `holdout_roll_pulse_lowq_11km_m088` | pass | none |
| 15 | `holdout_yaw_doublet_11km_m202` | pass | none |
| 15 | `holdout_lowq_aoa_pull_13km_m092` | pass | none |

## Scope, limits and promotion boundary

- Thresholds are test-side engineering limits declared by the strict spec; they are not universal MIL-STD, structural-clearance, gain/phase-margin, store or CG claims.
- Supported perturbations are first-class schema inputs and are evaluated as hard gates only when configured. `actuator_slew_scale` perturbs the three existing actuator slew fields; `mass_scale` perturbs `mass_kg` alone as ballast at the reference CG. CG shift, store changes, delay and other unsupported perturbations are not claimed or simulated.
- Energy / specific excess power metrics are diagnostics only and never enter gates or soft cost.
- No candidate is written into `configs/`; no self-tuning, runtime feedback or SimCore change is introduced. Promotion requires a separate approved objective, reviewed config diff and independent project-bound review.
- Only deterministic report content is written. Wall-clock timings and worker counts are never written, so repeated runs and different worker counts produce bit-identical files.

## Files

- `report.md`
- `summary.json`
- `scenarios.csv`
- `trials.csv`
- `sensitivity.csv`
