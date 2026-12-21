# Aircraft control-tuning report

> Offline engineering experiment only. Candidates are built in memory; no file under `configs/` is written and no gain is promoted. Any promotion requires a separate approved objective, reviewed diff and independent review.

## Specification and frozen baseline

- Profile: `f16-test`
- Spec: `f16-generic-fbw.tune.yaml` (schema version 1)
- Airframe YAML: `configs/f16-test-airframe.yaml`
- Atmosphere YAML: `configs/standard-atmosphere.yaml`
- Frozen baseline id: `f16-post-lateral-remediation-530a818`
- Airframe YAML SHA-256: `a1a4d3e128b0f36e96efc25f59a8c8f96f869a74917040281ea6a3a45c703071`
- Airframe pack SHA-256: `eb814d46bb54b1f24d277ad42640ec7f285d1c44c253bdc45e4bd3b059b425ad`
- Atmosphere pack SHA-256: `9a805b4b2ac760697a8f6f1d212c1020402dc23b4f91b05a42fac1d130837824`
- Controller adapter: `generic-fbw`
- Loaded rolling-pull target load factor(s): `2.5 g`; peak load factor is compared with the declared target through `load_factor_target_attainment_ratio = load_factor_max / target_load_factor`.

## Parameters

| Id | Target | Bounds | Default | Winner | Winner unit | At bound | Regularization weight |
| --- | --- | --- | --- | --- | --- | --- | --- |
| `roll_damping_s` | `damping.roll_s` | [0.22, 0.75] Linear | 0.35 | 0.48250000000000004 | 0.4952830188679245 | no | 0.5 |
| `yaw_damping_s` | `damping.yaw_s` | [0.8, 2.4] Linear | 1.2 | 1.6 | 0.5 | no | 0.5 |
| `pitch_tail_exponent` | `gain_schedule.exponent` | [0, 1.2] Linear | 1 | 1.06 | 0.8833333333333334 | no | 0.75 |
| `lateral_tail_exponent` | `lateral_gain_schedule.exponent` | [0, 1] Linear | 0 | 0 | 0 | lateral_tail_exponent:min | 0.75 |

## Search

- Method: `Hybrid`
- Seed: `20261221`
- Fixed evaluation budget: `32` candidate evaluations
- Evaluations used: `32` (`6` low-discrepancy screening + `26` shared-optimizer calls)
- Restarts run: `2`
- Tolerance: `0.005`
- Screening candidates are ordered baseline first, then deterministic Halton points. Parallel candidate evaluation assigns results by candidate index; ties keep the lower index.
- Infeasible candidates have objective `+inf`; regularization is `sum(weight * (unit - default_unit)^2)` and is added only to train nominal soft cost.

## Winner and validation

- Best train-feasible candidate index: `12` (optimizer)
- Train performance cost: `948.1196304434665`
- Regularization cost: `0.064375`
- Total objective: `948.1840054434665`
- Train + configured-corner feasibility: `pass`
- Held-out validation: `pass`
- Recommended for separate human review: `yes`
- Status: `train_feasible_holdout_passed_no_promotion`
- Held-out cases are evaluated only after the train winner is fixed; they never change ranking, cost or feasibility. A winner that fails held-out validation is reported as not validated.

## Soft cost terms

| Metric | Protocols | Target | Scale | Weight |
| --- | --- | --- | --- | --- |
| `load_factor_overshoot_ratio` | pitch_pull, pitch_reversal, loaded_rolling_pull | 0 | 0.15 | 1 |
| `pitch_rate_dps_overshoot_ratio` | pitch_pull, pitch_reversal | 0 | 0.2 | 0.5 |
| `pitch_rate_dps_settling_time_s` | pitch_pull, pitch_reversal, loaded_rolling_pull | 0 | 1 | 0.5 |
| `pitch_rate_dps_late_amplitude_ratio` | pitch_pull, pitch_reversal, loaded_rolling_pull | 0 | 0.02 | 1 |
| `pitch_rate_dps_late_zero_crossings` | pitch_pull, pitch_reversal | 0 | 2 | 0.5 |
| `load_factor_late_amplitude_ratio` | pitch_pull, pitch_reversal, loaded_rolling_pull | 0 | 0.02 | 0.5 |
| `roll_rate_dps_settling_time_s` | roll_pulse, opposite_stick_reversal, loaded_rolling_pull | 0 | 1 | 0.5 |
| `roll_rate_dps_late_amplitude_ratio` | roll_pulse, opposite_stick_reversal, loaded_rolling_pull | 0 | 0.02 | 1 |
| `roll_rate_dps_late_zero_crossings` | roll_pulse, opposite_stick_reversal | 0 | 2 | 0.5 |
| `sideslip_deg_peak_abs` | roll_pulse, loaded_rolling_pull | 0 | 4 | 0.3 |
| `yaw_rate_dps_peak_abs` | roll_pulse, opposite_stick_reversal | 0 | 10 | 0.2 |
| `sideslip_deg_settling_time_s` | yaw_doublet | 0 | 1 | 0.5 |
| `sideslip_deg_late_amplitude_ratio` | yaw_doublet | 0 | 0.03 | 1 |
| `yaw_rate_dps_late_amplitude_ratio` | yaw_doublet | 0 | 0.03 | 1 |
| `roll_rate_dps_peak_abs` | yaw_doublet | 0 | 15 | 0.3 |
| `alpha_deg_peak_abs` | loaded_rolling_pull | 0 | 10 | 0.2 |
| `pitch_rate_dps_late_zero_crossings` | loaded_rolling_pull | 0 | 2 | 0.5 |

## Declared hard gates

| Rule | Category | Metric | Protocols | Limits |
| --- | --- | --- | --- | --- |
| `envelope_alpha_peak` | envelope | `alpha_deg_peak_abs` | all | max 24 |
| `envelope_beta_peak` | envelope | `sideslip_deg_peak_abs` | all | max 25 |
| `envelope_load_factor_max` | envelope | `load_factor_max` | all | max 4.3 |
| `envelope_load_factor_min` | envelope | `load_factor_min` | all | min -1.2 |
| `envelope_pitch_rate_peak` | envelope | `pitch_rate_dps_peak_abs` | all | max 45 |
| `envelope_roll_rate_peak` | envelope | `roll_rate_dps_peak_abs` | all | max 240 |
| `envelope_yaw_rate_peak` | envelope | `yaw_rate_dps_peak_abs` | all | max 80 |
| `handling_pitch_load_overshoot` | handling | `load_factor_overshoot_ratio` | pitch_pull, pitch_reversal, loaded_rolling_pull | max 0.35 |
| `handling_pitch_rate_settling` | handling | `pitch_rate_dps_settling_time_s` | pitch_pull, pitch_reversal, loaded_rolling_pull | max 3 |
| `handling_pitch_load_late_oscillation` | handling | `load_factor_late_zero_crossings` | pitch_pull, pitch_reversal, loaded_rolling_pull | max 2 |
| `handling_pitch_rate_late_oscillation` | handling | `pitch_rate_dps_late_zero_crossings` | pitch_pull, pitch_reversal, loaded_rolling_pull | max 2 |
| `handling_pitch_load_late_amplitude` | handling | `load_factor_late_amplitude_ratio` | pitch_pull, pitch_reversal, loaded_rolling_pull | max 0.03 |
| `handling_pitch_rate_late_amplitude` | handling | `pitch_rate_dps_late_amplitude_ratio` | pitch_pull, pitch_reversal, loaded_rolling_pull | max 0.05 |
| `handling_roll_rate_settling` | handling | `roll_rate_dps_settling_time_s` | roll_pulse, opposite_stick_reversal, loaded_rolling_pull | max 2.2 |
| `handling_roll_rate_late_oscillation` | handling | `roll_rate_dps_late_zero_crossings` | roll_pulse, opposite_stick_reversal, loaded_rolling_pull | max 2 |
| `handling_roll_rate_late_amplitude` | handling | `roll_rate_dps_late_amplitude_ratio` | roll_pulse, opposite_stick_reversal, loaded_rolling_pull | max 0.02 |
| `handling_yaw_sideslip_settling` | handling | `sideslip_deg_settling_time_s` | yaw_doublet | max 3.2 |
| `handling_yaw_rate_late_oscillation` | handling | `yaw_rate_dps_late_zero_crossings` | roll_pulse, opposite_stick_reversal, yaw_doublet, loaded_rolling_pull | max 2 |
| `handling_sideslip_late_oscillation` | handling | `sideslip_deg_late_zero_crossings` | roll_pulse, opposite_stick_reversal, yaw_doublet, loaded_rolling_pull | max 2 |
| `handling_yaw_rate_late_amplitude` | handling | `yaw_rate_dps_late_amplitude_ratio` | roll_pulse, opposite_stick_reversal, yaw_doublet, loaded_rolling_pull | max 0.04 |
| `handling_sideslip_late_amplitude` | handling | `sideslip_deg_late_amplitude_ratio` | roll_pulse, opposite_stick_reversal, yaw_doublet, loaded_rolling_pull | max 0.08 |
| `handling_loaded_pull_attains_target` | handling | `load_factor_target_attainment_ratio` | loaded_rolling_pull | min 1.08 |
| `handling_surface_saturation` | handling | `surface_saturation_fraction` | all | max 0.02 |
| `handling_slew_saturation` | handling | `slew_saturation_fraction` | all | max 0.2 |
| `nonregression_pitch_rate_peak` | nonregression | `pitch_rate_dps_peak_abs` | pitch_pull, pitch_reversal, loaded_rolling_pull | baseline max regression 0.25 |
| `nonregression_pitch_rate_settling` | nonregression | `pitch_rate_dps_settling_time_s` | pitch_pull, pitch_reversal, loaded_rolling_pull | baseline max regression 0.25 |
| `nonregression_roll_rate_peak` | nonregression | `roll_rate_dps_peak_abs` | roll_pulse, opposite_stick_reversal, yaw_doublet, loaded_rolling_pull | baseline max regression 0.2 |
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
| train | train | `train_pitch_pull_trimmed` | pitch_pull | pass | pass | load_factor_max=2.5567311298787017, load_factor_overshoot_ratio=0.13310411909350078, pitch_rate_dps_peak_abs=7.154747329288478, pitch_rate_dps_settling_time_s=1.2833333333333332, pitch_rate_dps_late_zero_crossings=0, load_factor_late_amplitude_ratio=0.00421879325153583 |
| train | train | `train_pitch_pull_untrimmed` | pitch_pull | pass | pass | load_factor_max=2.3626672958066592, load_factor_overshoot_ratio=0.12421795282523242, pitch_rate_dps_peak_abs=5.9729672563343845, pitch_rate_dps_settling_time_s=1.4333333333333333, pitch_rate_dps_late_zero_crossings=1, load_factor_late_amplitude_ratio=0.005056004849907441 |
| train | train | `train_pitch_reversal` | pitch_reversal | pass | pass | load_factor_max=2.8977875210792425, load_factor_overshoot_ratio=0, pitch_rate_dps_peak_abs=6.777220346543335, pitch_rate_dps_settling_time_s=2.4416666666666664, pitch_rate_dps_late_zero_crossings=0, load_factor_late_amplitude_ratio=0.00060643408104632 |
| train | train | `train_pitch_pull_high_q` | pitch_pull | pass | pass | load_factor_max=3.873701425349977, load_factor_overshoot_ratio=0.0009746020110875753, pitch_rate_dps_peak_abs=5.2906496793295155, pitch_rate_dps_settling_time_s=0.3333333333333333, pitch_rate_dps_late_zero_crossings=0, load_factor_late_amplitude_ratio=0.00038133766266802385 |
| train | train | `train_roll_pulse` | roll_pulse | pass | pass | roll_rate_dps_peak_abs=50.345164336736964, roll_rate_dps_settling_time_s=1.1666666666666667, roll_rate_dps_late_amplitude_ratio=0.0008426734103294869, sideslip_deg_peak_abs=0.5188704307504658, yaw_rate_dps_peak_abs=2.5070907573703245 |
| train | train | `train_roll_pulse_high_q` | roll_pulse | pass | pass | roll_rate_dps_peak_abs=90.54536366406565, roll_rate_dps_settling_time_s=0.7666666666666666, roll_rate_dps_late_amplitude_ratio=1.6084284004535923E-06, sideslip_deg_peak_abs=0.5226213696872201, yaw_rate_dps_peak_abs=3.7834085542192804 |
| train | train | `train_yaw_doublet` | yaw_doublet | pass | pass | sideslip_deg_peak_abs=6.343460506229507, sideslip_deg_settling_time_s=2.375, yaw_rate_dps_peak_abs=28.920049839187875, yaw_rate_dps_late_amplitude_ratio=0.001564865531560557, roll_rate_dps_peak_abs=26.296241894017893 |
| train | train | `train_opposite_stick_reversal` | opposite_stick_reversal | pass | pass | roll_rate_dps_peak_abs=69.30769445042515, roll_rate_dps_settling_time_s=1.8583333333333334, roll_rate_dps_late_amplitude_ratio=0.0006108948360286156, sideslip_deg_peak_abs=0.7820796007849156, yaw_rate_dps_peak_abs=2.3569627654747167 |
| train | train | `train_loaded_rolling_pull` | loaded_rolling_pull | pass | pass | load_factor_max=3.0937449694409915, load_factor_target_attainment_ratio=1.2374979877763965, roll_rate_dps_peak_abs=43.64857162892551, alpha_deg_peak_abs=3.9588010334293138, sideslip_deg_peak_abs=0.8427232890028326, pitch_rate_dps_settling_time_s=1.3 |
| train@slew_reduced_20pct | train | `train_pitch_pull_trimmed` | pitch_pull | pass | pass | load_factor_max=2.559861690101686, load_factor_overshoot_ratio=0.13528860300987094, pitch_rate_dps_peak_abs=7.218306163034054, pitch_rate_dps_settling_time_s=1.2833333333333332, pitch_rate_dps_late_zero_crossings=0, load_factor_late_amplitude_ratio=0.00431963461640883 |
| train@slew_reduced_20pct | train | `train_pitch_pull_untrimmed` | pitch_pull | pass | pass | load_factor_max=2.37023478166027, load_factor_overshoot_ratio=0.13042092007590858, pitch_rate_dps_peak_abs=6.131831759886545, pitch_rate_dps_settling_time_s=1.425, pitch_rate_dps_late_zero_crossings=1, load_factor_late_amplitude_ratio=0.00544140326651032 |
| train@slew_reduced_20pct | train | `train_pitch_reversal` | pitch_reversal | pass | pass | load_factor_max=2.8689650028263953, load_factor_overshoot_ratio=0, pitch_rate_dps_peak_abs=6.866738240062312, pitch_rate_dps_settling_time_s=2.433333333333333, pitch_rate_dps_late_zero_crossings=0, load_factor_late_amplitude_ratio=0.0006290903929633641 |
| train@slew_reduced_20pct | train | `train_pitch_pull_high_q` | pitch_pull | pass | pass | load_factor_max=3.873705798227708, load_factor_overshoot_ratio=0.0009757636428833383, pitch_rate_dps_peak_abs=5.3241780117408, pitch_rate_dps_settling_time_s=0.3333333333333333, pitch_rate_dps_late_zero_crossings=0, load_factor_late_amplitude_ratio=0.0003841383849031013 |
| train@slew_reduced_20pct | train | `train_roll_pulse` | roll_pulse | pass | pass | roll_rate_dps_peak_abs=50.359250028259034, roll_rate_dps_settling_time_s=1.175, roll_rate_dps_late_amplitude_ratio=0.0008469526378990014, sideslip_deg_peak_abs=0.5178939418407906, yaw_rate_dps_peak_abs=2.507144819387781 |
| train@slew_reduced_20pct | train | `train_roll_pulse_high_q` | roll_pulse | pass | pass | roll_rate_dps_peak_abs=90.58120035954963, roll_rate_dps_settling_time_s=0.7666666666666666, roll_rate_dps_late_amplitude_ratio=1.6084704753163114E-06, sideslip_deg_peak_abs=0.5222714498267794, yaw_rate_dps_peak_abs=3.7193043341791805 |
| train@slew_reduced_20pct | train | `train_yaw_doublet` | yaw_doublet | pass | pass | sideslip_deg_peak_abs=6.223185704656256, sideslip_deg_settling_time_s=2.3916666666666666, yaw_rate_dps_peak_abs=28.661874654661638, yaw_rate_dps_late_amplitude_ratio=0.0017116214182367766, roll_rate_dps_peak_abs=25.4413569747112 |
| train@slew_reduced_20pct | train | `train_opposite_stick_reversal` | opposite_stick_reversal | pass | pass | roll_rate_dps_peak_abs=69.34383968733421, roll_rate_dps_settling_time_s=1.8666666666666667, roll_rate_dps_late_amplitude_ratio=0.0006425676340007008, sideslip_deg_peak_abs=0.7823636083204422, yaw_rate_dps_peak_abs=2.357010364014701 |
| train@slew_reduced_20pct | train | `train_loaded_rolling_pull` | loaded_rolling_pull | pass | pass | load_factor_max=3.1018505647796553, load_factor_target_attainment_ratio=1.240740225911862, roll_rate_dps_peak_abs=43.65164938113694, alpha_deg_peak_abs=3.973726939322551, sideslip_deg_peak_abs=0.8449756113196502, pitch_rate_dps_settling_time_s=1.2833333333333332 |
| train@slew_increased_20pct | train | `train_pitch_pull_trimmed` | pitch_pull | pass | pass | load_factor_max=2.554773064506554, load_factor_overshoot_ratio=0.1317322375733687, pitch_rate_dps_peak_abs=7.114690538139195, pitch_rate_dps_settling_time_s=1.2916666666666667, pitch_rate_dps_late_zero_crossings=0, load_factor_late_amplitude_ratio=0.004151098225513029 |
| train@slew_increased_20pct | train | `train_pitch_pull_untrimmed` | pitch_pull | pass | pass | load_factor_max=2.3585451458542495, load_factor_overshoot_ratio=0.12084252977089999, pitch_rate_dps_peak_abs=5.886085782193311, pitch_rate_dps_settling_time_s=1.4416666666666667, pitch_rate_dps_late_zero_crossings=1, load_factor_late_amplitude_ratio=0.0048488773492287324 |
| train@slew_increased_20pct | train | `train_pitch_reversal` | pitch_reversal | pass | pass | load_factor_max=2.9284990862715157, load_factor_overshoot_ratio=0, pitch_rate_dps_peak_abs=6.717076719395885, pitch_rate_dps_settling_time_s=2.4416666666666664, pitch_rate_dps_late_zero_crossings=0, load_factor_late_amplitude_ratio=0.0005915949835163229 |
| train@slew_increased_20pct | train | `train_pitch_pull_high_q` | pitch_pull | pass | pass | load_factor_max=3.8736991762821757, load_factor_overshoot_ratio=0.0009740046770696152, pitch_rate_dps_peak_abs=5.2674229689965815, pitch_rate_dps_settling_time_s=0.3333333333333333, pitch_rate_dps_late_zero_crossings=0, load_factor_late_amplitude_ratio=0.0003829893965407194 |
| train@slew_increased_20pct | train | `train_roll_pulse` | roll_pulse | pass | pass | roll_rate_dps_peak_abs=50.33525088601585, roll_rate_dps_settling_time_s=1.1583333333333332, roll_rate_dps_late_amplitude_ratio=0.0008393983165538594, sideslip_deg_peak_abs=0.5195257781091769, yaw_rate_dps_peak_abs=2.5070645229406394 |
| train@slew_increased_20pct | train | `train_roll_pulse_high_q` | roll_pulse | pass | pass | roll_rate_dps_peak_abs=90.52660355254235, roll_rate_dps_settling_time_s=0.7666666666666666, roll_rate_dps_late_amplitude_ratio=1.6083370656754332E-06, sideslip_deg_peak_abs=0.5227904408952573, yaw_rate_dps_peak_abs=3.7471988342176505 |
| train@slew_increased_20pct | train | `train_yaw_doublet` | yaw_doublet | pass | pass | sideslip_deg_peak_abs=6.4232687392488, sideslip_deg_settling_time_s=2.3666666666666667, yaw_rate_dps_peak_abs=29.07340184342408, yaw_rate_dps_late_amplitude_ratio=0.001463187563716325, roll_rate_dps_peak_abs=27.006913244283915 |
| train@slew_increased_20pct | train | `train_opposite_stick_reversal` | opposite_stick_reversal | pass | pass | roll_rate_dps_peak_abs=69.28164480425104, roll_rate_dps_settling_time_s=1.8499999999999999, roll_rate_dps_late_amplitude_ratio=0.0005887625518198588, sideslip_deg_peak_abs=0.7816500029380201, yaw_rate_dps_peak_abs=2.3569435433043258 |
| train@slew_increased_20pct | train | `train_loaded_rolling_pull` | loaded_rolling_pull | pass | pass | load_factor_max=3.0885394236293178, load_factor_target_attainment_ratio=1.2354157694517272, roll_rate_dps_peak_abs=43.646942413921984, alpha_deg_peak_abs=3.9490550989140623, sideslip_deg_peak_abs=0.8413777074688024, pitch_rate_dps_settling_time_s=1.3083333333333333 |
| holdout | holdout | `holdout_pitch_pull_trimmed` | pitch_pull | pass | pass | load_factor_max=2.4771741086138497, load_factor_overshoot_ratio=0.15634659958643898, pitch_rate_dps_peak_abs=6.77539768432436, pitch_rate_dps_settling_time_s=2.025, pitch_rate_dps_late_zero_crossings=0, load_factor_late_amplitude_ratio=0.002944117581072981 |
| holdout | holdout | `holdout_pitch_pull_untrimmed` | pitch_pull | pass | pass | load_factor_max=2.2401449737546066, load_factor_overshoot_ratio=0.07072439513104901, pitch_rate_dps_peak_abs=4.405320881458797, pitch_rate_dps_settling_time_s=1.3083333333333333, pitch_rate_dps_late_zero_crossings=0, load_factor_late_amplitude_ratio=0.000834643001777826 |
| holdout | holdout | `holdout_pitch_reversal` | pitch_reversal | pass | pass | load_factor_max=2.6832638048081323, load_factor_overshoot_ratio=0, pitch_rate_dps_peak_abs=5.513713346133222, pitch_rate_dps_settling_time_s=2.0666666666666664, pitch_rate_dps_late_zero_crossings=0, load_factor_late_amplitude_ratio=0.0001799772639055581 |
| holdout | holdout | `holdout_pitch_pull_high_q` | pitch_pull | pass | pass | load_factor_max=3.876095678268977, load_factor_overshoot_ratio=0.0015417004588715018, pitch_rate_dps_peak_abs=5.586639002783035, pitch_rate_dps_settling_time_s=0.19166666666666665, pitch_rate_dps_late_zero_crossings=0, load_factor_late_amplitude_ratio=0.0005467448525902836 |
| holdout | holdout | `holdout_roll_pulse` | roll_pulse | pass | pass | roll_rate_dps_peak_abs=49.625317420381826, roll_rate_dps_settling_time_s=1.0583333333333333, roll_rate_dps_late_amplitude_ratio=0.0003305689739629074, sideslip_deg_peak_abs=0.406040403986409, yaw_rate_dps_peak_abs=2.068045048538971 |
| holdout | holdout | `holdout_yaw_doublet_high_q` | yaw_doublet | pass | pass | sideslip_deg_peak_abs=5.072384655665358, sideslip_deg_settling_time_s=1.375, yaw_rate_dps_peak_abs=49.78352872623129, yaw_rate_dps_late_amplitude_ratio=1.1392077427151476E-07, roll_rate_dps_peak_abs=20.014231985565544 |
| holdout | holdout | `holdout_opposite_stick_reversal` | opposite_stick_reversal | pass | pass | roll_rate_dps_peak_abs=105.62512285702934, roll_rate_dps_settling_time_s=1.7166666666666666, roll_rate_dps_late_amplitude_ratio=0.00016993694878073375, sideslip_deg_peak_abs=1.5085396679895586, yaw_rate_dps_peak_abs=6.014359946912606 |
| holdout | holdout | `holdout_loaded_rolling_pull` | loaded_rolling_pull | pass | pass | load_factor_max=3.037440143545507, load_factor_target_attainment_ratio=1.214976057418203, roll_rate_dps_peak_abs=44.99805803806862, alpha_deg_peak_abs=2.75821819041253, sideslip_deg_peak_abs=0.4390159726083332, pitch_rate_dps_settling_time_s=1.0416666666666667 |

Full per-scenario metrics, pass/fail and failures are in `scenarios.csv` and `summary.json`. Perturbed corners (`train@<id>`) use the profile-declared test-side plant multipliers; their metrics are gate evidence, not MIL or structural claims.

## Top train-feasible candidates

| Index | Source | Total | Performance | Regularization | Train feasible | Holdout passed | Bound hits | Parameter values |
| --- | --- | --- | --- | --- | --- | --- | --- | --- |
| 12 | optimizer | 948.1840054434665 | 948.1196304434665 | 0.064375 | yes | pass | lateral_tail_exponent:min | roll_damping_s=0.48250000000000004, yaw_damping_s=1.6, pitch_tail_exponent=1.06, lateral_tail_exponent=0 |
| 10 | optimizer | 949.7181835261398 | 949.6419335261398 | 0.07625000000000001 | yes | pass | lateral_tail_exponent:min | roll_damping_s=0.509, yaw_damping_s=1.6, pitch_tail_exponent=1, lateral_tail_exponent=0 |
| 11 | optimizer | 950.6211859062664 | 950.5449359062665 | 0.07625000000000001 | yes | pass | lateral_tail_exponent:min | roll_damping_s=0.48250000000000004, yaw_damping_s=1.6800000000000002, pitch_tail_exponent=1, lateral_tail_exponent=0 |
| 8 | optimizer | 950.8044017115811 | 950.7419017115811 | 0.0625 | yes | pass | lateral_tail_exponent:min | roll_damping_s=0.48250000000000004, yaw_damping_s=1.6, pitch_tail_exponent=1, lateral_tail_exponent=0 |
| 9 | optimizer | 950.8044017115811 | 950.7419017115811 | 0.0625 | yes | pass | lateral_tail_exponent:min | roll_damping_s=0.48250000000000004, yaw_damping_s=1.6, pitch_tail_exponent=1, lateral_tail_exponent=0 |

## Sensitivity (one-at-a-time around frozen baseline)

| Parameter | Direction | Physical value | Train feasible | Performance | Regularization | Total | Delta total | First failure |
| --- | --- | --- | --- | --- | --- | --- | --- | --- |
| `roll_damping_s` | decrease | 0.297 | yes | 962.5916401157219 | 0.005000000000000001 | 962.5966401157219 | +3.666212 | none |
| `roll_damping_s` | increase | 0.40299999999999997 | yes | 955.8318767959942 | 0.0049999999999999975 | 955.8368767959942 | -3.093551 | none |
| `yaw_damping_s` | decrease | 1.04 | no | 961.091240802719 | 0.005000000000000001 | 961.096240802719 | +2.165813 | handling_yaw_rate_late_amplitude: yaw_rate_dps_late_amplitude_ratio=0.047379825630757835 exceeds max 0.04 |
| `yaw_damping_s` | increase | 1.3599999999999999 | yes | 958.3023410733883 | 0.005000000000000001 | 958.3073410733883 | -0.623087 | none |
| `pitch_tail_exponent` | decrease | 0.88 | yes | 965.4027348953049 | 0.007499999999999996 | 965.4102348953049 | +6.479807 | none |
| `pitch_tail_exponent` | increase | 1.1199999999999999 | no | 954.1486752478444 | 0.007499999999999996 | 954.1561752478444 | -4.774253 | nonregression_pitch_rate_settling: pitch_rate_dps_settling_time_s=0.375 regresses beyond baseline 0.2916666666666667 + 0.25 relative allowance (0.36458333333333337) |
| `lateral_tail_exponent` | increase | 0.1 | yes | 958.9533416734578 | 0.0075000000000000015 | 958.9608416734578 | +0.030413 | none |

## Worst cases and hard-gate rejections

| Index | Source | Train feasible | Performance cost | First failure |
| --- | --- | --- | --- | --- |
| 5 | screen | no | 4284.945131448987 | envelope_load_factor_max: load_factor_max=20.62510253271837 exceeds max 4.3 |
| 1 | screen | no | 1093.6495487798604 | envelope_load_factor_max: load_factor_max=5.3062981806765706 exceeds max 4.3 |
| 25 | optimizer | no | 1056.105510241241 | envelope_load_factor_max: load_factor_max=4.573950011764617 exceeds max 4.3 |
| 23 | optimizer | no | 1048.0938805770165 | envelope_load_factor_max: load_factor_max=4.573950011764893 exceeds max 4.3 |
| 27 | optimizer | no | 1048.0938805770165 | envelope_load_factor_max: load_factor_max=4.573950011764893 exceeds max 4.3 |

## Hard-gate failure counts across search and sensitivity evaluations

| Rule | Failures |
| --- | --- |
| `envelope_load_factor_max` | 34 |
| `envelope_load_factor_min` | 6 |
| `envelope_pitch_rate_peak` | 6 |
| `envelope_roll_rate_peak` | 3 |
| `handling_pitch_load_late_amplitude` | 3 |
| `handling_pitch_load_late_oscillation` | 2 |
| `handling_pitch_load_overshoot` | 3 |
| `handling_pitch_rate_late_amplitude` | 3 |
| `handling_pitch_rate_late_oscillation` | 3 |
| `handling_pitch_rate_settling` | 3 |
| `handling_roll_rate_late_oscillation` | 2 |
| `handling_slew_saturation` | 6 |
| `handling_yaw_rate_late_amplitude` | 6 |
| `handling_yaw_rate_late_oscillation` | 2 |
| `nonregression_pitch_rate_peak` | 39 |
| `nonregression_pitch_rate_settling` | 10 |
| `nonregression_roll_rate_peak` | 60 |
| `nonregression_roll_rate_peak_retention` | 72 |
| `nonregression_sideslip_peak` | 58 |
| `nonregression_sideslip_settling` | 9 |
| `nonregression_yaw_rate_peak` | 62 |
| `nonregression_yaw_rate_peak_retention` | 60 |

## Held-out validation detail

| Candidate | Scenario | Passed | Failures |
| --- | --- | --- | --- |
| 12 | `holdout_pitch_pull_trimmed` | pass | none |
| 12 | `holdout_pitch_pull_untrimmed` | pass | none |
| 12 | `holdout_pitch_reversal` | pass | none |
| 12 | `holdout_pitch_pull_high_q` | pass | none |
| 12 | `holdout_roll_pulse` | pass | none |
| 12 | `holdout_yaw_doublet_high_q` | pass | none |
| 12 | `holdout_opposite_stick_reversal` | pass | none |
| 12 | `holdout_loaded_rolling_pull` | pass | none |
| 10 | `holdout_pitch_pull_trimmed` | pass | none |
| 10 | `holdout_pitch_pull_untrimmed` | pass | none |
| 10 | `holdout_pitch_reversal` | pass | none |
| 10 | `holdout_pitch_pull_high_q` | pass | none |
| 10 | `holdout_roll_pulse` | pass | none |
| 10 | `holdout_yaw_doublet_high_q` | pass | none |
| 10 | `holdout_opposite_stick_reversal` | pass | none |
| 10 | `holdout_loaded_rolling_pull` | pass | none |
| 11 | `holdout_pitch_pull_trimmed` | pass | none |
| 11 | `holdout_pitch_pull_untrimmed` | pass | none |
| 11 | `holdout_pitch_reversal` | pass | none |
| 11 | `holdout_pitch_pull_high_q` | pass | none |
| 11 | `holdout_roll_pulse` | pass | none |
| 11 | `holdout_yaw_doublet_high_q` | pass | none |
| 11 | `holdout_opposite_stick_reversal` | pass | none |
| 11 | `holdout_loaded_rolling_pull` | pass | none |
| 8 | `holdout_pitch_pull_trimmed` | pass | none |
| 8 | `holdout_pitch_pull_untrimmed` | pass | none |
| 8 | `holdout_pitch_reversal` | pass | none |
| 8 | `holdout_pitch_pull_high_q` | pass | none |
| 8 | `holdout_roll_pulse` | pass | none |
| 8 | `holdout_yaw_doublet_high_q` | pass | none |
| 8 | `holdout_opposite_stick_reversal` | pass | none |
| 8 | `holdout_loaded_rolling_pull` | pass | none |
| 9 | `holdout_pitch_pull_trimmed` | pass | none |
| 9 | `holdout_pitch_pull_untrimmed` | pass | none |
| 9 | `holdout_pitch_reversal` | pass | none |
| 9 | `holdout_pitch_pull_high_q` | pass | none |
| 9 | `holdout_roll_pulse` | pass | none |
| 9 | `holdout_yaw_doublet_high_q` | pass | none |
| 9 | `holdout_opposite_stick_reversal` | pass | none |
| 9 | `holdout_loaded_rolling_pull` | pass | none |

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
