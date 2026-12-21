# Aircraft control-tuning report

> Offline engineering experiment only. Candidates are built in memory; no file under `configs/` is written and no gain is promoted. Any promotion requires a separate approved objective, reviewed diff and independent review.

## Specification and frozen baseline

- Profile: `synthetic-fbw`
- Spec: `synthetic-generic-fbw.tune.yaml` (schema version 1)
- Airframe YAML: `calibration/tools/AircraftTuner/Fixtures/synthetic-trainer.yaml`
- Atmosphere YAML: `calibration/tools/AircraftTuner/Fixtures/standard-atmosphere.yaml`
- Frozen baseline id: `synthetic-trainer-authored`
- Airframe YAML SHA-256: `4dc05f60f661635fb4dccd2696e92dc9cec216929efe80407415780cc7790cea`
- Airframe pack SHA-256: `25f3eba4215b4aee9dc3ea0d1faf289eda29fe41e76d12c42ded4c68721142c7`
- Atmosphere pack SHA-256: `9a805b4b2ac760697a8f6f1d212c1020402dc23b4f91b05a42fac1d130837824`
- Controller adapter: `generic-fbw`
- Loaded rolling-pull target load factor(s): `1.7 g`; peak load factor is compared with the declared target through `load_factor_target_attainment_ratio = load_factor_max / target_load_factor`.

## Parameters

| Id | Target | Bounds | Default | Winner | Winner unit | At bound | Regularization weight |
| --- | --- | --- | --- | --- | --- | --- | --- |
| `roll_damping_s` | `damping.roll_s` | [0.25, 0.75] Linear | 0.4 | 0.525 | 0.55 | no | 0.5 |
| `yaw_damping_s` | `damping.yaw_s` | [0.4, 1.2] Linear | 0.6 | 0.64 | 0.3 | no | 0.5 |
| `pitch_tail_exponent` | `gain_schedule.exponent` | [0, 1.2] Linear | 1 | 1 | 0.8333333333333334 | no | 0.75 |
| `lateral_tail_exponent` | `lateral_gain_schedule.exponent` | [0, 1] Linear | 0 | 0 | 0 | lateral_tail_exponent:min | 0.75 |

## Search

- Method: `Hybrid`
- Seed: `20261222`
- Fixed evaluation budget: `24` candidate evaluations
- Evaluations used: `24` (`5` low-discrepancy screening + `19` shared-optimizer calls)
- Restarts run: `2`
- Tolerance: `0.005`
- Screening candidates are ordered baseline first, then deterministic Halton points. Parallel candidate evaluation assigns results by candidate index; ties keep the lower index.
- Infeasible candidates have objective `+inf`; regularization is `sum(weight * (unit - default_unit)^2)` and is added only to train nominal soft cost.

## Winner and validation

- Best train-feasible candidate index: `9` (optimizer)
- Train performance cost: `116.50285779159451`
- Regularization cost: `0.0325`
- Total objective: `116.5353577915945`
- Train + configured-corner feasibility: `pass`
- Held-out validation: `pass`
- Recommended for separate human review: `yes`
- Status: `train_feasible_holdout_passed_no_promotion`
- Held-out cases are evaluated only after the train winner is fixed; they never change ranking, cost or feasibility. A winner that fails held-out validation is reported as not validated.

## Soft cost terms

| Metric | Protocols | Target | Scale | Weight |
| --- | --- | --- | --- | --- |
| `load_factor_overshoot_ratio` | pitch_pull, pitch_reversal, loaded_rolling_pull | 0 | 0.15 | 1 |
| `pitch_rate_dps_settling_time_s` | pitch_pull, pitch_reversal, loaded_rolling_pull | 0 | 1 | 0.5 |
| `pitch_rate_dps_late_amplitude_ratio` | pitch_pull, pitch_reversal, loaded_rolling_pull | 0 | 0.02 | 1 |
| `load_factor_late_amplitude_ratio` | pitch_pull, pitch_reversal, loaded_rolling_pull | 0 | 0.02 | 0.5 |
| `roll_rate_dps_settling_time_s` | roll_pulse, opposite_stick_reversal, loaded_rolling_pull | 0 | 1 | 0.5 |
| `roll_rate_dps_late_amplitude_ratio` | roll_pulse, opposite_stick_reversal, loaded_rolling_pull | 0 | 0.02 | 1 |
| `sideslip_deg_peak_abs` | roll_pulse, loaded_rolling_pull | 0 | 4 | 0.3 |
| `yaw_rate_dps_peak_abs` | roll_pulse, opposite_stick_reversal | 0 | 10 | 0.2 |
| `sideslip_deg_settling_time_s` | yaw_doublet | 0 | 1 | 0.5 |
| `sideslip_deg_late_amplitude_ratio` | yaw_doublet | 0 | 0.03 | 1 |
| `yaw_rate_dps_late_amplitude_ratio` | yaw_doublet | 0 | 0.03 | 1 |
| `roll_rate_dps_peak_abs` | yaw_doublet | 0 | 15 | 0.3 |
| `alpha_deg_peak_abs` | loaded_rolling_pull | 0 | 10 | 0.2 |

## Declared hard gates

| Rule | Category | Metric | Protocols | Limits |
| --- | --- | --- | --- | --- |
| `envelope_alpha_peak` | envelope | `alpha_deg_peak_abs` | all | max 14 |
| `envelope_beta_peak` | envelope | `sideslip_deg_peak_abs` | all | max 30 |
| `envelope_load_factor_max` | envelope | `load_factor_max` | all | max 3.5 |
| `envelope_load_factor_min` | envelope | `load_factor_min` | all | min -1.3 |
| `envelope_pitch_rate_peak` | envelope | `pitch_rate_dps_peak_abs` | all | max 80 |
| `envelope_roll_rate_peak` | envelope | `roll_rate_dps_peak_abs` | all | max 260 |
| `envelope_yaw_rate_peak` | envelope | `yaw_rate_dps_peak_abs` | all | max 80 |
| `handling_pitch_load_overshoot` | handling | `load_factor_overshoot_ratio` | pitch_pull, pitch_reversal, loaded_rolling_pull | max 0.85 |
| `handling_pitch_rate_settling` | handling | `pitch_rate_dps_settling_time_s` | pitch_pull, pitch_reversal, loaded_rolling_pull | max 4 |
| `handling_pitch_load_late_oscillation` | handling | `load_factor_late_zero_crossings` | pitch_pull, pitch_reversal, loaded_rolling_pull | max 2 |
| `handling_pitch_rate_late_oscillation` | handling | `pitch_rate_dps_late_zero_crossings` | pitch_pull, pitch_reversal, loaded_rolling_pull | max 2 |
| `handling_pitch_load_late_amplitude` | handling | `load_factor_late_amplitude_ratio` | pitch_pull, pitch_reversal, loaded_rolling_pull | max 0.12 |
| `handling_pitch_rate_late_amplitude` | handling | `pitch_rate_dps_late_amplitude_ratio` | pitch_pull, pitch_reversal, loaded_rolling_pull | max 0.15 |
| `handling_roll_rate_settling` | handling | `roll_rate_dps_settling_time_s` | roll_pulse, opposite_stick_reversal, loaded_rolling_pull | max 2 |
| `handling_roll_rate_late_oscillation` | handling | `roll_rate_dps_late_zero_crossings` | roll_pulse, opposite_stick_reversal, loaded_rolling_pull | max 2 |
| `handling_roll_rate_late_amplitude` | handling | `roll_rate_dps_late_amplitude_ratio` | roll_pulse, opposite_stick_reversal, loaded_rolling_pull | max 0.01 |
| `handling_yaw_sideslip_settling` | handling | `sideslip_deg_settling_time_s` | yaw_doublet | max 4 |
| `handling_yaw_rate_late_oscillation` | handling | `yaw_rate_dps_late_zero_crossings` | roll_pulse, opposite_stick_reversal, yaw_doublet, loaded_rolling_pull | max 2 |
| `handling_sideslip_late_oscillation` | handling | `sideslip_deg_late_zero_crossings` | roll_pulse, opposite_stick_reversal, yaw_doublet, loaded_rolling_pull | max 2 |
| `handling_yaw_rate_late_amplitude` | handling | `yaw_rate_dps_late_amplitude_ratio` | roll_pulse, opposite_stick_reversal, yaw_doublet, loaded_rolling_pull | max 0.08 |
| `handling_sideslip_late_amplitude` | handling | `sideslip_deg_late_amplitude_ratio` | roll_pulse, opposite_stick_reversal, yaw_doublet, loaded_rolling_pull | max 0.12 |
| `handling_loaded_pull_attains_target` | handling | `load_factor_target_attainment_ratio` | loaded_rolling_pull | min 0.9411764705882353 |
| `handling_surface_saturation` | handling | `surface_saturation_fraction` | all | max 0.02 |
| `handling_slew_saturation` | handling | `slew_saturation_fraction` | all | max 0.2 |
| `nonregression_pitch_rate_peak` | nonregression | `pitch_rate_dps_peak_abs` | pitch_pull, pitch_reversal, loaded_rolling_pull | baseline max regression 0.3 |
| `nonregression_pitch_rate_settling` | nonregression | `pitch_rate_dps_settling_time_s` | pitch_pull, pitch_reversal, loaded_rolling_pull | baseline max regression 0.25 |
| `nonregression_roll_rate_peak` | nonregression | `roll_rate_dps_peak_abs` | roll_pulse, opposite_stick_reversal, yaw_doublet, loaded_rolling_pull | baseline max regression 0.25 |
| `nonregression_roll_rate_settling` | nonregression | `roll_rate_dps_settling_time_s` | roll_pulse, opposite_stick_reversal, yaw_doublet, loaded_rolling_pull | baseline max regression 0.25 |
| `nonregression_yaw_rate_peak` | nonregression | `yaw_rate_dps_peak_abs` | roll_pulse, opposite_stick_reversal, yaw_doublet, loaded_rolling_pull | baseline max regression 0.25 |
| `nonregression_sideslip_peak` | nonregression | `sideslip_deg_peak_abs` | roll_pulse, opposite_stick_reversal, yaw_doublet, loaded_rolling_pull | baseline max regression 0.3 |
| `nonregression_sideslip_settling` | nonregression | `sideslip_deg_settling_time_s` | roll_pulse, opposite_stick_reversal, yaw_doublet, loaded_rolling_pull | baseline max regression 0.25 |
| `nonregression_pitch_rate_peak_retention` | nonregression | `pitch_rate_dps_peak_abs` | pitch_pull, pitch_reversal | baseline min retention 0.15 |
| `nonregression_roll_rate_peak_retention` | nonregression | `roll_rate_dps_peak_abs` | roll_pulse, opposite_stick_reversal | baseline min retention 0.25 |
| `nonregression_yaw_rate_peak_retention` | nonregression | `yaw_rate_dps_peak_abs` | yaw_doublet | baseline min retention 0.2 |

Validity is checked before category rules in lexicographic order: finite/unflagged state, then envelope, handling and non-regression rules. Any failure makes the candidate infeasible; soft cost cannot compensate.

## Baseline versus winner by scenario

| Condition | Split | Scenario | Protocol | Baseline gates | Winner gates | Winner key metrics |
| --- | --- | --- | --- | --- | --- | --- |
| train | train | `train_pitch_pull_trimmed` | pitch_pull | pass | pass | load_factor_max=1.6896904075391488, load_factor_overshoot_ratio=0, pitch_rate_dps_peak_abs=3.260333266772706, pitch_rate_dps_settling_time_s=2.425, pitch_rate_dps_late_zero_crossings=0, load_factor_late_amplitude_ratio=0.031226682861522602 |
| train | train | `train_pitch_pull_untrimmed` | pitch_pull | pass | pass | load_factor_max=2.235870061257092, load_factor_overshoot_ratio=0.7557504498043103, pitch_rate_dps_peak_abs=11.688159730093135, pitch_rate_dps_settling_time_s=0.7083333333333334, pitch_rate_dps_late_zero_crossings=0, load_factor_late_amplitude_ratio=0.01995588211747156 |
| train | train | `train_pitch_reversal` | pitch_reversal | pass | pass | load_factor_max=1.828880461957133, load_factor_overshoot_ratio=0, pitch_rate_dps_peak_abs=3.8412168050260203, pitch_rate_dps_settling_time_s=2.5666666666666664, pitch_rate_dps_late_zero_crossings=0, load_factor_late_amplitude_ratio=0.005952306706706825 |
| train | train | `train_pitch_pull_high_q` | pitch_pull | pass | pass | load_factor_max=2.434996787351518, load_factor_overshoot_ratio=0.3795206014171451, pitch_rate_dps_peak_abs=10.498087409767873, pitch_rate_dps_settling_time_s=3.6416666666666666, pitch_rate_dps_late_zero_crossings=0, load_factor_late_amplitude_ratio=0.07671565196402409 |
| train | train | `train_roll_pulse` | roll_pulse | pass | pass | roll_rate_dps_peak_abs=61.848454883292376, roll_rate_dps_settling_time_s=0.85, roll_rate_dps_late_amplitude_ratio=6.708400884291427E-05, sideslip_deg_peak_abs=0.9778488934951945, yaw_rate_dps_peak_abs=5.5141388839023495 |
| train | train | `train_roll_pulse_high_q` | roll_pulse | pass | pass | roll_rate_dps_peak_abs=57.843364926451265, roll_rate_dps_settling_time_s=0.7333333333333333, roll_rate_dps_late_amplitude_ratio=7.782293023298503E-05, sideslip_deg_peak_abs=0.5649648880158721, yaw_rate_dps_peak_abs=4.191448831184644 |
| train | train | `train_yaw_doublet` | yaw_doublet | pass | pass | sideslip_deg_peak_abs=10.320050446628434, sideslip_deg_settling_time_s=3.3333333333333335, yaw_rate_dps_peak_abs=52.1037741254532, yaw_rate_dps_late_amplitude_ratio=0.026942505939895896, roll_rate_dps_peak_abs=2.1169158008039055 |
| train | train | `train_opposite_stick_reversal` | opposite_stick_reversal | pass | pass | roll_rate_dps_peak_abs=76.5293629576996, roll_rate_dps_settling_time_s=1.4583333333333333, roll_rate_dps_late_amplitude_ratio=0.00023305599727224902, sideslip_deg_peak_abs=0.923575317091735, yaw_rate_dps_peak_abs=8.286117118120112 |
| train | train | `train_loaded_rolling_pull` | loaded_rolling_pull | pass | pass | load_factor_max=1.7592765320602823, load_factor_target_attainment_ratio=1.0348685482707543, roll_rate_dps_peak_abs=41.69451121214485, alpha_deg_peak_abs=1.0785973225785233, sideslip_deg_peak_abs=0.887911911906002, pitch_rate_dps_settling_time_s=2.5833333333333335 |
| train@slew_reduced_20pct | train | `train_pitch_pull_trimmed` | pitch_pull | pass | pass | load_factor_max=1.6896904075391488, load_factor_overshoot_ratio=0, pitch_rate_dps_peak_abs=3.260333266772706, pitch_rate_dps_settling_time_s=2.425, pitch_rate_dps_late_zero_crossings=0, load_factor_late_amplitude_ratio=0.031226682861522602 |
| train@slew_reduced_20pct | train | `train_pitch_pull_untrimmed` | pitch_pull | pass | pass | load_factor_max=2.235870061257092, load_factor_overshoot_ratio=0.7557504498043103, pitch_rate_dps_peak_abs=11.688159730093135, pitch_rate_dps_settling_time_s=0.7083333333333334, pitch_rate_dps_late_zero_crossings=0, load_factor_late_amplitude_ratio=0.01995588211747156 |
| train@slew_reduced_20pct | train | `train_pitch_reversal` | pitch_reversal | pass | pass | load_factor_max=1.828880461957133, load_factor_overshoot_ratio=0, pitch_rate_dps_peak_abs=3.8412168050260203, pitch_rate_dps_settling_time_s=2.558333333333333, pitch_rate_dps_late_zero_crossings=0, load_factor_late_amplitude_ratio=0.005941878123957392 |
| train@slew_reduced_20pct | train | `train_pitch_pull_high_q` | pitch_pull | pass | pass | load_factor_max=2.435054945842282, load_factor_overshoot_ratio=0.3798215091493557, pitch_rate_dps_peak_abs=10.498049709805741, pitch_rate_dps_settling_time_s=3.6416666666666666, pitch_rate_dps_late_zero_crossings=0, load_factor_late_amplitude_ratio=0.07608764265852627 |
| train@slew_reduced_20pct | train | `train_roll_pulse` | roll_pulse | pass | pass | roll_rate_dps_peak_abs=61.84843083083434, roll_rate_dps_settling_time_s=0.8583333333333333, roll_rate_dps_late_amplitude_ratio=6.807274205855795E-05, sideslip_deg_peak_abs=0.9674641655067067, yaw_rate_dps_peak_abs=5.5141388839023495 |
| train@slew_reduced_20pct | train | `train_roll_pulse_high_q` | roll_pulse | pass | pass | roll_rate_dps_peak_abs=57.84535398119881, roll_rate_dps_settling_time_s=0.7333333333333333, roll_rate_dps_late_amplitude_ratio=7.79868605957895E-05, sideslip_deg_peak_abs=0.5647354458238837, yaw_rate_dps_peak_abs=4.190108133505254 |
| train@slew_reduced_20pct | train | `train_yaw_doublet` | yaw_doublet | pass | pass | sideslip_deg_peak_abs=9.993718732416069, sideslip_deg_settling_time_s=3.3666666666666667, yaw_rate_dps_peak_abs=51.15274178684396, yaw_rate_dps_late_amplitude_ratio=0.02620174184197204, roll_rate_dps_peak_abs=2.0806947066125017 |
| train@slew_reduced_20pct | train | `train_opposite_stick_reversal` | opposite_stick_reversal | pass | pass | roll_rate_dps_peak_abs=76.53015473324884, roll_rate_dps_settling_time_s=1.4583333333333333, roll_rate_dps_late_amplitude_ratio=0.00023509314002298468, sideslip_deg_peak_abs=0.9263660222796186, yaw_rate_dps_peak_abs=8.294672844346936 |
| train@slew_reduced_20pct | train | `train_loaded_rolling_pull` | loaded_rolling_pull | pass | pass | load_factor_max=1.7592765320602823, load_factor_target_attainment_ratio=1.0348685482707543, roll_rate_dps_peak_abs=41.694389783639465, alpha_deg_peak_abs=1.0779715145145137, sideslip_deg_peak_abs=0.8827777244652047, pitch_rate_dps_settling_time_s=2.5833333333333335 |
| train@slew_increased_20pct | train | `train_pitch_pull_trimmed` | pitch_pull | pass | pass | load_factor_max=1.6896904075391488, load_factor_overshoot_ratio=0, pitch_rate_dps_peak_abs=3.260333266772706, pitch_rate_dps_settling_time_s=2.425, pitch_rate_dps_late_zero_crossings=0, load_factor_late_amplitude_ratio=0.031226682861522602 |
| train@slew_increased_20pct | train | `train_pitch_pull_untrimmed` | pitch_pull | pass | pass | load_factor_max=2.235870061257092, load_factor_overshoot_ratio=0.7557504498043103, pitch_rate_dps_peak_abs=11.688159730093135, pitch_rate_dps_settling_time_s=0.7083333333333334, pitch_rate_dps_late_zero_crossings=0, load_factor_late_amplitude_ratio=0.01995588211747156 |
| train@slew_increased_20pct | train | `train_pitch_reversal` | pitch_reversal | pass | pass | load_factor_max=1.828880461957133, load_factor_overshoot_ratio=0, pitch_rate_dps_peak_abs=3.8412168050260203, pitch_rate_dps_settling_time_s=2.5666666666666664, pitch_rate_dps_late_zero_crossings=0, load_factor_late_amplitude_ratio=0.005962735426615527 |
| train@slew_increased_20pct | train | `train_pitch_pull_high_q` | pitch_pull | pass | pass | load_factor_max=2.434956933049931, load_factor_overshoot_ratio=0.37931438710548115, pitch_rate_dps_peak_abs=10.498113267929153, pitch_rate_dps_settling_time_s=3.6416666666666666, pitch_rate_dps_late_zero_crossings=0, load_factor_late_amplitude_ratio=0.0771521881662118 |
| train@slew_increased_20pct | train | `train_roll_pulse` | roll_pulse | pass | pass | roll_rate_dps_peak_abs=61.84853617573744, roll_rate_dps_settling_time_s=0.85, roll_rate_dps_late_amplitude_ratio=6.645598854720656E-05, sideslip_deg_peak_abs=0.9843517734675366, yaw_rate_dps_peak_abs=5.5141388839023495 |
| train@slew_increased_20pct | train | `train_roll_pulse_high_q` | roll_pulse | pass | pass | roll_rate_dps_peak_abs=57.846135643149225, roll_rate_dps_settling_time_s=0.7333333333333333, roll_rate_dps_late_amplitude_ratio=7.766611881491662E-05, sideslip_deg_peak_abs=0.5653165296610219, yaw_rate_dps_peak_abs=4.192345231461271 |
| train@slew_increased_20pct | train | `train_yaw_doublet` | yaw_doublet | pass | pass | sideslip_deg_peak_abs=10.527353867897068, sideslip_deg_settling_time_s=3.308333333333333, yaw_rate_dps_peak_abs=52.618336879238, yaw_rate_dps_late_amplitude_ratio=0.027411471983008737, roll_rate_dps_peak_abs=2.1380444563823704 |
| train@slew_increased_20pct | train | `train_opposite_stick_reversal` | opposite_stick_reversal | pass | pass | roll_rate_dps_peak_abs=76.5285085915605, roll_rate_dps_settling_time_s=1.45, roll_rate_dps_late_amplitude_ratio=0.0002314568604944567, sideslip_deg_peak_abs=0.9216058510524855, yaw_rate_dps_peak_abs=8.281175831796835 |
| train@slew_increased_20pct | train | `train_loaded_rolling_pull` | loaded_rolling_pull | pass | pass | load_factor_max=1.7592765320602823, load_factor_target_attainment_ratio=1.0348685482707543, roll_rate_dps_peak_abs=41.694627461415074, alpha_deg_peak_abs=1.078998365731421, sideslip_deg_peak_abs=0.890969328024195, pitch_rate_dps_settling_time_s=2.5833333333333335 |
| holdout | holdout | `holdout_pitch_pull_trimmed` | pitch_pull | pass | pass | load_factor_max=1.8377790020289786, load_factor_overshoot_ratio=0, pitch_rate_dps_peak_abs=3.35112346253894, pitch_rate_dps_settling_time_s=1.275, pitch_rate_dps_late_zero_crossings=0, load_factor_late_amplitude_ratio=0.020331117109549653 |
| holdout | holdout | `holdout_pitch_reversal` | pitch_reversal | pass | pass | load_factor_max=1.9118279918625727, load_factor_overshoot_ratio=0, pitch_rate_dps_peak_abs=3.935857071161067, pitch_rate_dps_settling_time_s=2.625, pitch_rate_dps_late_zero_crossings=0, load_factor_late_amplitude_ratio=0.006337691986866163 |
| holdout | holdout | `holdout_roll_pulse` | roll_pulse | pass | pass | roll_rate_dps_peak_abs=59.21782617479373, roll_rate_dps_settling_time_s=0.7916666666666666, roll_rate_dps_late_amplitude_ratio=6.0278917194094465E-05, sideslip_deg_peak_abs=0.6486441312763312, yaw_rate_dps_peak_abs=4.701093852568773 |
| holdout | holdout | `holdout_yaw_doublet` | yaw_doublet | pass | pass | sideslip_deg_peak_abs=10.109464641351122, sideslip_deg_settling_time_s=2.525, yaw_rate_dps_peak_abs=52.26430596352377, yaw_rate_dps_late_amplitude_ratio=0.0200445804640616, roll_rate_dps_peak_abs=1.6737862098039002 |
| holdout | holdout | `holdout_loaded_rolling_pull` | loaded_rolling_pull | pass | pass | load_factor_max=1.8150752319525254, load_factor_target_attainment_ratio=1.0676913129132504, roll_rate_dps_peak_abs=38.99219681264964, alpha_deg_peak_abs=1.1303377675074153, sideslip_deg_peak_abs=0.724256383957434, pitch_rate_dps_settling_time_s=2.675 |

Full per-scenario metrics, pass/fail and failures are in `scenarios.csv` and `summary.json`. Perturbed corners (`train@<id>`) use the profile-declared test-side plant multipliers; their metrics are gate evidence, not MIL or structural claims.

## Top train-feasible candidates

| Index | Source | Total | Performance | Regularization | Train feasible | Holdout passed | Bound hits | Parameter values |
| --- | --- | --- | --- | --- | --- | --- | --- | --- |
| 9 | optimizer | 116.5353577915945 | 116.50285779159451 | 0.0325 | yes | pass | lateral_tail_exponent:min | roll_damping_s=0.525, yaw_damping_s=0.64, pitch_tail_exponent=1, lateral_tail_exponent=0 |
| 8 | optimizer | 117.18372361426977 | 117.13872361426976 | 0.04500000000000001 | yes | pass | lateral_tail_exponent:min | roll_damping_s=0.55, yaw_damping_s=0.6, pitch_tail_exponent=1, lateral_tail_exponent=0 |
| 6 | optimizer | 117.65511192810995 | 117.62386192810995 | 0.03125 | yes | pass | lateral_tail_exponent:min | roll_damping_s=0.525, yaw_damping_s=0.6, pitch_tail_exponent=1, lateral_tail_exponent=0 |
| 7 | optimizer | 117.65511192810995 | 117.62386192810995 | 0.03125 | yes | pass | lateral_tail_exponent:min | roll_damping_s=0.525, yaw_damping_s=0.6, pitch_tail_exponent=1, lateral_tail_exponent=0 |
| 0 | screen | 121.55014042077792 | 121.55014042077792 | 0 | yes | pass | lateral_tail_exponent:min | roll_damping_s=0.4, yaw_damping_s=0.6, pitch_tail_exponent=1, lateral_tail_exponent=0 |

## Sensitivity (one-at-a-time around frozen baseline)

| Parameter | Direction | Physical value | Train feasible | Performance | Regularization | Total | Delta total | First failure |
| --- | --- | --- | --- | --- | --- | --- | --- | --- |
| `roll_damping_s` | decrease | 0.35000000000000003 | yes | 124.3134606411125 | 0.005000000000000001 | 124.3184606411125 | +2.76832 | none |
| `roll_damping_s` | increase | 0.45 | yes | 119.60192550228787 | 0.0049999999999999975 | 119.60692550228787 | -1.943215 | none |
| `yaw_damping_s` | decrease | 0.52 | yes | 124.7240059274066 | 0.005000000000000001 | 124.72900592740659 | +3.178866 | none |
| `yaw_damping_s` | increase | 0.6799999999999999 | yes | 119.12424838988746 | 0.005000000000000001 | 119.12924838988745 | -2.420892 | none |
| `pitch_tail_exponent` | decrease | 0.88 | no | 150.46672049883537 | 0.007499999999999996 | 150.47422049883536 | +28.92408 | handling_pitch_load_overshoot: load_factor_overshoot_ratio=1.1772292635819996 exceeds max 0.85 |
| `pitch_tail_exponent` | increase | 1.1199999999999999 | yes | 116.80924164080282 | 0.007499999999999996 | 116.81674164080282 | -4.733399 | none |
| `lateral_tail_exponent` | increase | 0.1 | yes | 125.36082028703768 | 0.0075000000000000015 | 125.36832028703768 | +3.81818 | none |

## Worst cases and hard-gate rejections

| Index | Source | Train feasible | Performance cost | First failure |
| --- | --- | --- | --- | --- |
| 3 | screen | no | 1153.6640444988973 | handling_pitch_load_overshoot: load_factor_overshoot_ratio=4.8913651423674 exceeds max 0.85 |
| 18 | optimizer | no | 217.41019034117625 | handling_yaw_rate_late_amplitude: yaw_rate_dps_late_amplitude_ratio=0.08070036448082092 exceeds max 0.08 |
| 21 | optimizer | no | 215.76787112481702 | handling_sideslip_late_amplitude: sideslip_deg_late_amplitude_ratio=0.12521333033733784 exceeds max 0.12 |
| 17 | optimizer | no | 215.40717489756582 | handling_sideslip_late_amplitude: sideslip_deg_late_amplitude_ratio=0.1270057068379192 exceeds max 0.12 |
| 20 | optimizer | no | 215.40717489756582 | handling_sideslip_late_amplitude: sideslip_deg_late_amplitude_ratio=0.1270057068379192 exceeds max 0.12 |

## Hard-gate failure counts across search and sensitivity evaluations

| Rule | Failures |
| --- | --- |
| `handling_loaded_pull_attains_target` | 27 |
| `handling_pitch_load_overshoot` | 33 |
| `handling_sideslip_late_amplitude` | 39 |
| `handling_yaw_rate_late_amplitude` | 42 |
| `nonregression_pitch_rate_peak` | 6 |
| `nonregression_roll_rate_peak` | 99 |
| `nonregression_sideslip_settling` | 34 |
| `nonregression_yaw_rate_peak` | 48 |

## Held-out validation detail

| Candidate | Scenario | Passed | Failures |
| --- | --- | --- | --- |
| 9 | `holdout_pitch_pull_trimmed` | pass | none |
| 9 | `holdout_pitch_reversal` | pass | none |
| 9 | `holdout_roll_pulse` | pass | none |
| 9 | `holdout_yaw_doublet` | pass | none |
| 9 | `holdout_loaded_rolling_pull` | pass | none |
| 8 | `holdout_pitch_pull_trimmed` | pass | none |
| 8 | `holdout_pitch_reversal` | pass | none |
| 8 | `holdout_roll_pulse` | pass | none |
| 8 | `holdout_yaw_doublet` | pass | none |
| 8 | `holdout_loaded_rolling_pull` | pass | none |
| 6 | `holdout_pitch_pull_trimmed` | pass | none |
| 6 | `holdout_pitch_reversal` | pass | none |
| 6 | `holdout_roll_pulse` | pass | none |
| 6 | `holdout_yaw_doublet` | pass | none |
| 6 | `holdout_loaded_rolling_pull` | pass | none |
| 7 | `holdout_pitch_pull_trimmed` | pass | none |
| 7 | `holdout_pitch_reversal` | pass | none |
| 7 | `holdout_roll_pulse` | pass | none |
| 7 | `holdout_yaw_doublet` | pass | none |
| 7 | `holdout_loaded_rolling_pull` | pass | none |
| 0 | `holdout_pitch_pull_trimmed` | pass | none |
| 0 | `holdout_pitch_reversal` | pass | none |
| 0 | `holdout_roll_pulse` | pass | none |
| 0 | `holdout_yaw_doublet` | pass | none |
| 0 | `holdout_loaded_rolling_pull` | pass | none |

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
