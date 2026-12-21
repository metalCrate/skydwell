# F-16 lateral damping remediation

Status: independently **APPROVED** by project-bound Moldarium Pi review of commit `530a8186af02601e55deebb1c88c0aa63013b12f` (request **1613**, run `e4950152da004009b343f3bb404f6ad5`, outcome **1614**, findings none); awaiting user verification. This is the Track A follow-up only, not Track B/C, a production F-16 gain design or a structural-load clearance. The author does not self-approve.

## Objective, scope and approval

Moldarium objective `f16-lateral-damping-remediation` was registered as event **1604** and approved by the user by CLI as event **1605**. Its six criteria are `L1_reproduce_lateral_regression`, `L2_minimal_compatible_design`, `L3_lateral_acceptance`, `L4_pitch_no_regression`, `L5_legacy_isolation` and `L6_verification_handoff_review`.

The Track A broad sweep at `913a7c8` found that the reciprocal high-q pitch tail also lowered roll/yaw damping, because one scheduled gain multiplied every axis. High-q full-roll peaks roughly doubled and yaw-doublet sideslip/coupled roll grew. This objective restores lateral damping without giving back the approved pitch stability or changing aero, thrust, actuator lag/slew, control modes, feedback timing or structural logic. It also excludes the proposed Track B/C handling-evaluator/search work.

Baselines and identities:

- Parent: `59f10da76306925b3dfd68d583e0ddfd2b73d0b0`.
- Track A promoted: `913a7c8f1020b4b2f6c62e93a629d456edb25533`.
- Candidate: this change on top of `913a7c8`.
- F-16 pack: promoted `25,866` bytes, SHA-256 `8E03117FA66B01BEC07D328AD2DF575909D1B0756E35BBFB9A60FA35973C2B07`; candidate `25,914` bytes, SHA-256 `EB814D46BB54B1F24D277AD42640EC7F285D1C44C253BDC45E4BD3B059B425AD`.
- Configuration-set hash: promoted `0xc70e8823db1bb9a4`; candidate `0x9e3ec49cd3871533`. The four-airframe inventory is unchanged.
- Legacy synthetic station airframe schema-6 pack: the pre-change golden identity is `594` bytes, SHA-256 `00E31680E51076923BD761496DF3EFF27B1A0A0A0DE398C3D8FD2D78CEA99C67`; it is still byte-identical after this change.

## Chosen design: independent lateral damping schedule

The single `ControlSystem` schedule is split by axis without splitting the control mode or adding runtime state:

- `gain_schedule` remains the pitch schedule and is unchanged for the F-16: the original `(1 kPa, 1.0) -> (50 kPa, 0.35)` anchors plus the reciprocal Track A tail at 75/100/150/200/250/300 kPa. It scales pitch damping and the fly-by-wire load-factor proportional/integral path.
- Optional `control.lateral_gain_schedule` is a new roll/yaw-damping-only multiplier schedule. When present, roll and yaw damping interpolate it independently; when omitted, they use the pitch multiplier exactly as before. It never scales pitch damping, pitch proportional/integral action, the angle-of-attack gain or pilot command.
- The F-16 opts into the original parent schedule `[(1,000 Pa, 1.0), (50,000 Pa, 0.35)]`. The generic table holds the last knot, so lateral damping is `0.35` above 50 kPa instead of following the reciprocal tail. Below 50 kPa both schedules are identical.

[ControlLaws.cs](../../SimCore/ControlLaws.cs) stores the immutable schedules, computes both multipliers from the same `q = 0.5 * rho * V^2`, and uses the lateral multiplier only in the two roll/yaw damping lines. Pitch arithmetic is otherwise untouched. `ControlState`, snapshots, hash layout and modes do not change.

### Wire format and YAML

Optional airframe section `28` carries the lateral knots. Its header is `id=28, flags=0, version=1, reserved=0`; its payload is a little-endian `u32` count (at least two) followed by little-endian `f64` pairs `(dynamic_pressure_pa, gain_multiplier_lin)`. Exact payload length is `4 + 16*count`, checked before allocation. Both fields are finite and nonnegative, pressure strictly rises and gain strictly falls. The airframe definition payload schema stays `10` for the table F-16 and `6` for a station airframe; only the pack gains one trailing section and its header count/length change.

`configs/f16-test-airframe.yaml` authors `control.lateral_gain_schedule`; [build_test_airframe.py](../../calibration/f16a/build_test_airframe.py) emits it and the generator reproduces the committed YAML byte-for-byte. The key is allowed for `sas` and `fbw` and rejected for `direct`. Omit it to inherit the pitch multiplier; an authored empty list or a single knot is rejected rather than treated as inheritance. Raw section-28 packs with count zero/one, malformed lengths/overflow, wrong role/flags/version/reserved, non-finite/negative values, non-rising pressure, non-falling gain, no control system, direct mode or a missing control block are rejected by the loader.

Omitted section 28 emits no bytes, so legacy packs without the key remain byte-identical. **Version-skew caveat:** a reader that predates section 28 treats it as an unknown optional section and falls back to the pitch multiplier. Such a reader loads the new F-16 pack but flies the under-damped Track A lateral response; the fix requires the updated reader. An older F-16 pack (no section 28) still loads in the new reader and deliberately keeps the old pitch-schedule fallback.

### Alternatives rejected

- **Scalar floor `max(pitch_gain, 0.35)`:** smaller, but it is a one-airframe-shaped rule, cannot express a different low-q lateral slope and silently ties axes whenever their schedules cross.
- **Rescale the existing reciprocal tail for roll/yaw:** any constant multiple still decays as `1/q`, so it cannot restore the parent damping above 50 kPa.
- **Increase `damping.roll_s`/`yaw_s`:** would slow roll/yaw everywhere, including the low-q region that already matched parent, and cannot follow dynamic pressure.
- **Split roll and yaw into two schedules immediately:** the broad sweep shows both regressed for the same shared-gain reason; one lateral schedule is the smallest fix. Separate roll/yaw shaping is deferred until evidence requires it.
- **Add anti-windup, filters, actuator changes or pitch-tail retuning:** out of scope and would change the approved pitch behavior or timing.

## Reproduction protocol and baseline record

The deterministic harness is [F16LateralDampingTests.cs](../../SimTests/F16LateralDampingTests.cs). All baselines use the same standard atmosphere, fixed mass/inertia and control protocol: 120 Hz, full throttle, level initial attitude, zero body rates, velocity `(0, M*a, 0)` north at each altitude, where `a` is the local standard speed of sound. Initial q quoted in the CSV is `0.5 * rho * (M*a)^2`; g is the previous-tick simulated load-factor measurement, excluding the uninitialised pre-first-update zero sample, and is not a structural-load or safety-margin measurement. The run is 8 s (960 ticks):

- **Roll pulse:** `RollLin=+1` for ticks 120-179 (0.5 s after 1 s), otherwise zero.
- **Yaw doublet:** `YawLin=+0.6` for ticks 120-179, then `-0.6` for ticks 180-239, otherwise zero.
- Sample grid: 0/3/9 km and Mach 0.6/0.8/1.0/1.2/1.4/1.6/1.8/2.0 = 24 cases per protocol. Fourteen cases per protocol start above 50 kPa; these are the primary lateral gates. The remaining ten are reported and the two near the 50 kPa onset can cross the corner during the manoeuvre.

Parent and promoted aircraft are reconstructed in memory from the candidate fixture by replacing only `ControlSystem`: parent uses the first two pitch knots with no lateral override; promoted uses the current eight-knot pitch schedule with no lateral override. The Track A promoted YAML with the lateral block removed bakes to the golden `25,866`-byte pack hash above, and candidate-vs-promoted section comparison confirms section 1 and every pre-existing section are byte-identical; only optional section 28 is added. The candidate is the actual loaded fixture with the opt-in. These are deterministic, committed tests, not commands depending on temporary artifacts.

Full 144-row evidence (24 roll and 24 yaw cases x parent/promoted/candidate) is committed as [f16_lateral_baselines.csv](../../calibration/f16a/f16_lateral_baselines.csv). Columns cover initial q, min/max g, peak/final roll rate, peak/final sideslip, peak/final yaw rate, bank/roll-angle diagnostics, release-decay metrics and flags. `roll_t5_s` is the time after roll release until `|p|` falls below 5% of its own peak and stays there, and `roll_residual_1s_fraction` is `|p|` one second after release divided by peak; `yaw_t5_s` and `beta_t5_s` are the corresponding post-doublet 5% exit times for `|r|` and `|beta|`. Roll-angle/bank columns use the existing F-16 test-frame convention and are diagnostics only: generic FBW has no bank hold or auto-level and parent/promoted also end at large bank.

## Roll-pulse results

High-q roll cases: peak roll rate and candidate final-state magnitudes. `t5 C/P` is candidate/parent release exit time; `final` is candidate `|p| / |r| / |beta|` at 8 s. All values in this and the yaw table come from the committed CSV; all 144 trajectories were finite with flags `None`.

| Alt m | Mach | q kPa | Peak roll dps parent / promoted / candidate | Cand % parent | Cand % promoted | Promoted % parent | t5 C/P s | Final candidate dps / dps / deg |
|---:|---:|---:|---|---:|---:|---:|---|---|
| 0 | 1.0 | 70.927 | 262.98 / 326.16 / 262.76 | 99.9% | 80.6% | 124.0% | 0.267 / 0.267 | 0.12 / 0.99 / 0.097 |
| 0 | 1.2 | 102.136 | 283.03 / 414.73 / 282.44 | 99.8% | 68.1% | 146.5% | 0.225 / 0.225 | 0.08 / 0.73 / 0.070 |
| 0 | 1.4 | 139.018 | 299.93 / 509.73 / 299.31 | 99.8% | 58.7% | 169.9% | 0.192 / 0.192 | 0.06 / 0.54 / 0.051 |
| 0 | 1.6 | 181.574 | 328.00 / 610.97 / 313.25 | 95.5% | 51.3% | 186.3% | 0.158 / 0.167 | 0.04 / 0.39 / 0.036 |
| 0 | 1.8 | 229.805 | 343.65 / 718.45 / 325.01 | 94.6% | 45.2% | 209.1% | 0.142 / 0.158 | 0.03 / 0.28 / 0.025 |
| 0 | 2.0 | 283.710 | 356.34 / 828.11 / 335.35 | 94.1% | 40.5% | 232.4% | 0.133 / 0.125 | 0.02 / 0.19 / 0.017 |
| 3000 | 1.2 | 70.682 | 278.91 / 344.45 / 278.65 | 99.9% | 80.9% | 123.5% | 0.283 / 0.283 | 0.10 / 0.80 / 0.077 |
| 3000 | 1.4 | 96.206 | 295.61 / 430.34 / 294.96 | 99.8% | 68.5% | 145.6% | 0.242 / 0.233 | 0.07 / 0.59 / 0.056 |
| 3000 | 1.6 | 125.657 | 310.31 / 511.38 / 309.62 | 99.8% | 60.5% | 164.8% | 0.200 / 0.200 | 0.05 / 0.43 / 0.040 |
| 3000 | 1.8 | 159.035 | 341.41 / 612.51 / 321.90 | 94.3% | 52.6% | 179.4% | 0.175 / 0.200 | 0.03 / 0.30 / 0.028 |
| 3000 | 2.0 | 196.339 | 356.28 / 714.52 / 332.67 | 93.4% | 46.6% | 200.6% | 0.150 / 0.150 | 0.02 / 0.21 / 0.019 |
| 9000 | 1.6 | 55.195 | 300.11 / 315.86 / 300.02 | 100.0% | 95.0% | 105.2% | 0.358 / 0.358 | 0.08 / 0.54 / 0.051 |
| 9000 | 1.8 | 69.856 | 314.18 / 383.09 / 313.86 | 99.9% | 81.9% | 121.9% | 0.308 / 0.308 | 0.05 / 0.39 / 0.037 |
| 9000 | 2.0 | 86.242 | 325.06 / 453.53 / 324.61 | 99.9% | 71.6% | 139.5% | 0.275 / 0.267 | 0.03 / 0.28 / 0.026 |

Candidate peak roll is `0.934-1.000x` parent across the 14 high-q cases and `5.0-59.5%` below promoted. For every case starting at or above 65 kPa it is at least 10% below promoted. Candidate roll is not sluggish: peaks stay above 0.85x parent (the smallest is 0.934x at 3 km Mach 2.0), and release exit times are within `+0.009 s` of parent (tolerance `+0.02 s`). The one-second residual fraction is within `+0.0001` of parent (tolerance `+0.0005`). Final roll rate is at most `0.12 dps` high-q; the residual yaw rate after a roll pulse is `0.19-0.99 dps`, equal to parent within `0.07 dps` (the generic FBW has no yaw trim/coordination law; this small inherited residual is reported, not claimed as zero). All-case final roll is at most `0.76 dps`, final yaw at most `1.79 dps`, final sideslip at most `0.39 deg`; all are dominated by the unchanged low-q region. The complete peak/final beta and yaw-rate values for every row are in the CSV.

## Yaw-doublet results

High-q yaw cases: peak `|beta|` and coupled peak `|p|` as parent / promoted / candidate, then candidate relative percentages, candidate/parent 5% exit times and candidate final `|p| / |r| / |beta|`. Peak/final yaw rate and all other rows are in the CSV.

| Alt m | Mach | q kPa | Peak sideslip deg P / Pr / C | Cand % P / Pr | Coupled roll dps P / Pr / C | Cand % P / Pr | yaw t5 C/P s | beta t5 C/P s | Final C dps / dps / deg |
|---:|---:|---:|---|---:|---|---:|---|---|---|
| 0 | 1.0 | 70.927 | 8.43 / 9.62 / 8.43 | 100.0% / 87.6% | 41.99 / 59.08 / 42.11 | 100.3% / 71.3% | 0.825 / 0.825 | 0.942 / 0.950 | 0.00 / 0.02 / 0.002 |
| 0 | 1.2 | 102.136 | 7.69 / 9.14 / 7.69 | 100.0% / 84.1% | 30.60 / 52.62 / 30.78 | 100.6% / 58.5% | 0.700 / 0.700 | 0.575 / 0.575 | 0.00 / 0.02 / 0.002 |
| 0 | 1.4 | 139.018 | 7.21 / 8.92 / 7.20 | 100.0% / 80.8% | 23.57 / 49.58 / 23.55 | 99.9% / 47.5% | 0.600 / 0.600 | 0.508 / 0.508 | 0.00 / 0.02 / 0.002 |
| 0 | 1.6 | 181.574 | 6.79 / 9.11 / 6.84 | 100.7% / 75.0% | 33.94 / 59.15 / 23.68 | 69.8% / 40.0% | 0.508 / 0.533 | 0.450 / 0.467 | 0.00 / 0.01 / 0.001 |
| 0 | 1.8 | 229.805 | 6.39 / 9.34 / 6.52 | 102.1% / 69.8% | 35.39 / 71.08 / 23.30 | 65.8% / 32.8% | 0.325 / 0.333 | 0.392 / 0.408 | 0.00 / 0.01 / 0.001 |
| 0 | 2.0 | 283.710 | 6.15 / 9.32 / 6.25 | 101.6% / 67.1% | 34.91 / 78.95 / 22.40 | 64.2% / 28.4% | 0.308 / 0.308 | 0.233 / 0.358 | 0.00 / 0.01 / 0.001 |
| 3000 | 1.2 | 70.682 | 8.77 / 9.95 / 8.76 | 100.0% / 88.1% | 47.32 / 65.92 / 47.43 | 100.2% / 72.0% | 1.117 / 1.117 | 1.008 / 1.008 | 0.00 / 0.02 / 0.002 |
| 3000 | 1.4 | 96.206 | 8.04 / 9.49 / 8.04 | 100.0% / 84.7% | 35.80 / 60.36 / 36.06 | 100.7% / 59.7% | 0.733 / 0.733 | 0.600 / 0.600 | 0.00 / 0.02 / 0.002 |
| 3000 | 1.6 | 125.657 | 7.55 / 9.07 / 7.54 | 100.0% / 83.2% | 26.76 / 56.00 / 26.92 | 100.6% / 48.1% | 0.642 / 0.642 | 0.533 / 0.533 | 0.00 / 0.02 / 0.002 |
| 3000 | 1.8 | 159.035 | 6.97 / 9.15 / 7.19 | 103.1% / 78.5% | 47.09 / 59.46 / 24.66 | 52.4% / 41.5% | 0.567 / 0.558 | 0.483 / 0.483 | 0.00 / 0.02 / 0.001 |
| 3000 | 2.0 | 196.339 | 6.89 / 9.42 / 6.89 | 100.0% / 73.1% | 40.38 / 71.35 / 24.79 | 61.4% / 34.7% | 0.500 / 0.517 | 0.442 / 0.442 | 0.00 / 0.01 / 0.001 |
| 9000 | 1.6 | 55.195 | 9.99 / 10.34 / 9.99 | 100.0% / 96.7% | 67.61 / 72.61 / 67.57 | 99.9% / 93.1% | 1.417 / 1.417 | 1.233 / 1.233 | 0.00 / 0.02 / 0.002 |
| 9000 | 1.8 | 69.856 | 9.39 / 10.48 / 9.39 | 100.0% / 89.6% | 58.75 / 77.67 / 58.84 | 100.2% / 75.8% | 1.225 / 1.225 | 1.075 / 1.075 | 0.00 / 0.02 / 0.002 |
| 9000 | 2.0 | 86.242 | 8.76 / 10.17 / 8.76 | 100.0% / 86.1% | 48.25 / 75.98 / 48.62 | 100.8% / 64.0% | 1.067 / 1.075 | 0.942 / 0.942 | 0.00 / 0.02 / 0.002 |

Candidate peak sideslip is at most `+3.1%` above parent and `3.3-32.9%` below promoted. Coupled peak roll is at most `+0.8%` above parent and `6.9-71.6%` below promoted. The low-q drop in candidate coupled roll at high q (for example 23.68 vs 33.94 dps at sea-level Mach 1.6) is because the restored pitch stability changes the coupled trajectory; it is not a claim that roll/yaw damping was raised above parent. For every high-q case both peak sideslip and coupled peak roll are below promoted, and for every case starting at or above 65 kPa both are at least 10% below promoted. Yaw-rate and sideslip exit times are within `+0.009 s` of parent (tolerance `+0.02 s`). High-q yaw-doublet final yaw rate is `0.01-0.02 dps`, sideslip `0.001-0.002 deg`, and final roll rate rounds to `0.00 dps`. All-case yaw-doublet finals are at most `0.02 dps` roll, `0.09 dps` yaw and `0.009 deg` sideslip.

## Coupled load-factor excursions (reported, not pass/fail)

The roll/yaw manoeuvres are not pure-axis responses in this model. The table gives previous-tick load-factor min/max in g for all 14 high-q cases of each protocol. The low-q rows in the CSV are also finite and unflagged.

| Protocol | Alt m | Mach | Parent min/max g | Promoted min/max g | Candidate min/max g |
|---|---:|---:|---|---|---|
| roll | 0 | 1.0 | 0.0016 / 2.1718 | -0.5988 / 2.7073 | -0.1123 / 2.1718 |
| roll | 0 | 1.2 | -0.0869 / 3.1212 | -1.5203 / 3.8140 | -0.3032 / 3.1212 |
| roll | 0 | 1.4 | -1.8820 / 4.2483 | -2.8323 / 5.1784 | -0.8971 / 4.2483 |
| roll | 0 | 1.6 | -13.2492 / 13.9589 | -4.6355 / 6.7661 | -1.7092 / 5.5488 |
| roll | 0 | 1.8 | -18.7920 / 19.6397 | -7.0085 / 8.5224 | -2.7257 / 7.0228 |
| roll | 0 | 2.0 | -22.5024 / 25.2878 | -10.0711 / 10.3726 | -4.0302 / 8.6701 |
| roll | 3000 | 1.2 | -0.0489 / 2.1737 | -0.6607 / 2.7371 | -0.1713 / 2.1737 |
| roll | 3000 | 1.4 | -0.1278 / 2.9400 | -1.5787 / 3.7880 | -0.3580 / 2.9400 |
| roll | 3000 | 1.6 | -1.3903 / 3.8400 | -2.7010 / 4.8699 | -0.7919 / 3.8400 |
| roll | 3000 | 1.8 | -14.9236 / 15.6390 | -4.5790 / 6.3134 | -1.5106 / 4.8600 |
| roll | 3000 | 2.0 | -20.3682 / 22.4897 | -6.8883 / 7.8263 | -2.3408 / 6.0000 |
| roll | 9000 | 1.6 | -0.0561 / 2.0641 | -0.1813 / 2.1876 | -0.0847 / 2.0811 |
| roll | 9000 | 1.8 | -0.1534 / 2.1942 | -0.7535 / 2.8072 | -0.2702 / 2.2719 |
| roll | 9000 | 2.0 | -0.2115 / 2.6608 | -1.5103 / 3.5651 | -0.4220 / 2.6608 |
| yaw | 0 | 1.0 | 0.4232 / 2.1718 | 0.2050 / 2.1718 | 0.2050 / 2.1718 |
| yaw | 0 | 1.2 | -0.0155 / 3.1212 | -0.2926 / 3.1212 | -0.2926 / 3.1212 |
| yaw | 0 | 1.4 | -1.8820 / 4.2483 | -0.8971 / 4.2483 | -0.8971 / 4.2483 |
| yaw | 0 | 1.6 | -13.5346 / 15.7066 | -1.7092 / 5.5488 | -1.7092 / 5.5488 |
| yaw | 0 | 1.8 | -18.7920 / 19.6358 | -2.7257 / 7.0228 | -2.7257 / 7.0228 |
| yaw | 0 | 2.0 | -22.2993 / 26.6637 | -4.0302 / 8.6701 | -4.0302 / 8.6701 |
| yaw | 3000 | 1.2 | 0.3832 / 2.1737 | 0.1530 / 2.1737 | 0.1531 / 2.1737 |
| yaw | 3000 | 1.4 | 0.1644 / 2.9400 | -0.2924 / 2.9400 | -0.2920 / 2.9400 |
| yaw | 3000 | 1.6 | -1.3903 / 3.8400 | -0.7925 / 3.8400 | -0.7919 / 3.8400 |
| yaw | 3000 | 1.8 | -18.0762 / 16.9935 | -1.5114 / 4.8600 | -1.5106 / 4.8600 |
| yaw | 3000 | 2.0 | -20.7892 / 22.3976 | -2.3420 / 6.0000 | -2.3408 / 6.0000 |
| yaw | 9000 | 1.6 | 0.3688 / 1.8902 | 0.3208 / 2.0078 | 0.3208 / 1.9143 |
| yaw | 9000 | 1.8 | 0.3017 / 2.1758 | 0.0525 / 2.2831 | 0.0526 / 2.1648 |
| yaw | 9000 | 2.0 | 0.2427 / 2.6608 | -0.2776 / 2.6608 | -0.2773 / 2.6608 |

The candidate is not uniformly less loaded than parent: for example roll at 9 km Mach 1.8 peaks at +2.27 g vs parent +2.19 g (`+3.5%`) and 9 km Mach 1.6 at +2.08 g vs +2.06 g, and negative excursions near zero g can be a few tenths of a g deeper because the large parent oscillation is gone. At sea-level Mach 2.0 the candidate reaches -4.03/+8.67 g; it is well below both the parent's -22.50/+25.29 g and promoted's -10.07/+10.37 g in this sampled roll pulse, but +8.67 g is still a large excursion. These are generic closed-loop load-factor outputs of an approximate Mach-independent draft, not structural limits. This change does not eliminate high-q roll-coupled loads, and no structural, store, CG or real-F-16 clearance is claimed.

## Pitch non-regression

- The eight pitch knots and dampers are unchanged; [F16TestAirframeTests.cs](../../SimTests/F16TestAirframeTests.cs) pins them and the new lateral schedule. The promoted definition section and every pre-existing F-16 section are byte-identical (only section 28 and the header count/length differ).
- `F16HighQScheduleTests` 24/24 passes on the actual candidate with lateral damping active. All eight trimmed/untrimmed high-q full-pull cases keep the approved bounds; the 16 sea-level authority/reversal cases keep their response, overshoot and settling bounds. No anti-windup or pitch-tail change was made.
- `ControlLawTests` proves that with exactly zero lateral rates the pitch command is identical between a law with and without a lateral schedule for both `sas` and `fbw`, while roll/yaw damping use distinct lateral gains when lateral rates are present.
- Four 20 s pure-pitch probes compare candidate and promoted with zero-sideslip initial state. The multibody integrator produces tiny nonzero lateral rates even with zero sideslip, so this is numerical equivalence rather than bit identity: maxima were `7.68e-4 rad/s` lateral-rate difference, `6.51e-7 rad/s` pitch-rate difference, `1.67e-4 m/s` vertical-velocity difference, `2.04e-4 m` altitude difference and `1.65e-7` pitch-command fraction difference. The pitch response is unchanged for practical purposes, and the exact-command unit test covers the zero-lateral-rate case.

## Legacy, schema and allocation evidence

- [ControlLawTests.cs](../../SimTests/ControlLawTests.cs) has 22 cases, including the existing schema-6 synthetic compatibility test. A synthetic FBW pack authored without the new key remains `594` bytes with the pre-change golden SHA-256 above and reports `HasLateralGainSchedule == false` with `LateralMultiplier(q) == Multiplier(q)` at all sampled q, including above the last pitch knot.
- `OptionalLateralScheduleRoundTripsAndControlsOnlyRollAndYawDamping` bakes and loads both `sas` and `fbw` station airframes with the new key. It checks knot round-trip, definition schema remains 6, pitch schedule/damping/laws unchanged, interpolation below/between/above knots, distinct pitch/lateral gain use in the first-tick control update, and that no new pitch term moved.
- `LateralScheduleConstructorRejectsMalformedKnotsAndDirectMode`, `BakerRejectsMalformedOrDirectLateralSchedules` and `MalformedLateralPackSectionsAreRejected` cover one-knot/empty lists, duplicate/decreasing pressure, non-falling/negative/NaN/Infinity gain, unknown keys, direct mode, no control system, non-airframe role, wrong section flags/version/reserved, too-short/extra/wrong-count/overflow payloads and field-domain errors. All loader failures are `InvalidDataException`; public constructor misuse is `ArgumentException`.
- `OptionalLateralScheduleSurvivesSnapshotAndScratchWithoutAllocating` exercises the opted-in branch with nonzero pitch/roll/yaw commands: snapshot stays schema 6, hash/clone/scratch/restore parity matches, and 1,000 warmed ticks allocate `0 B`. No `ControlState` fields were added; the lateral schedule is immutable read-only configuration copied at load time only.
- The table-airframe F-16 path is covered by the committed fixture and the section-by-section promoted-vs-candidate test. The station path is covered by the synthetic schema-6 tests. Section 28 is rejected on non-airframe roles, airframes without controls and direct controls. No other `configs/` YAML was edited; only F-16 emits section 28.

## Verification evidence

All commands ran on Windows, 2026-12-21, from the repository root. Normal Release is the final build state.

| Check | Result |
|---|---|
| `python calibration/f16a/build_test_airframe.py <temp path>` | Generated output matched committed `configs/f16-test-airframe.yaml` byte-for-byte (`46362` bytes, SHA-256 `A1A4D3E128B0F36E96EFC25F59A8C8F96F869A74917040281EA6A3A45C703071`). |
| `dotnet format --verify-no-changes --no-restore` | Exit 0 (workspace-load warning only). |
| `dotnet build -c Release --nologo` | Pass, 0 warnings, 0 errors. |
| `dotnet SimCli/bin/Release/net8.0/SimCli.dll verify-configs configs` | `atmospheres=1 terrains=1 config-set-hash=0x9e3ec49cd3871533 airframes=4`. |
| `F16LateralDampingTests` | 6 passed, 0 failed: two 24-case sweeps and four pure-pitch probes. |
| `ControlLawTests` | 22 passed, 0 failed. |
| `F16TestAirframeTests` | 26 passed, 0 failed. |
| `F16HighQScheduleTests` | 24 passed, 0 failed. |
| `ReferenceConfigTests`, `SensorConfigTests` | 23 and 4 passed, 0 failed. |
| Full standard suite, normal Release | 1126 total, 1122 passed, 0 failed, 4 existing local-CSV reference skips. |
| Build `-p:SimInvariants=true`, full suite | 1132 total, 1128 passed, 0 failed, same 4 skips; normal Release rebuilt afterward. |

The focused suites were run through `dotnet SimTests/bin/Release/net8.0/Skydwell.XunitRunner.dll SimTests/bin/Release/net8.0/SimTests.dll <class-or-no-filter>`, the documented VSTest-host workaround. The normal and invariant full suites used the same runner with no class filter.

## Residual limits and review

- The fixture remains the approximate subsonic DAVE-ML/NESC draft. High-q Mach 1.6-2.0 points and Mach-independent aero are outside the validated low-speed basis; zero aero flags mean only that declared table bounds were not crossed.
- The generic FBW still lacks coordinated turn/yaw trim, bank hold, auto-level, structural load limiting and real F-16 FLCS laws. The parent-like roll final yaw residual is retained as noted.
- High-q roll-coupled g excursions remain large (up to +8.67/-4.03 g in the sampled sea-level Mach 2.0 roll pulse). This change addresses lateral rate damping, not structural loads.
- Lateral damping above 300 kPa holds the final `0.35` knot; overspeed beyond the sampled region is not certified. The F-16 remains a Mach-independent draft; no Track B/C evaluator, optimizer, online tuning, fleet or supersonic model was added.
- Version skew: older readers skip section 28 and load the new F-16 pack with the under-damped pitch-schedule fallback; the updated reader is required for the fix.

## Independent review

The implementation commit `530a8186af02601e55deebb1c88c0aa63013b12f` was submitted through the project-bound Moldarium Pi review tools: `review_request` request **1613** with batch **1612**, `review_run` run `e4950152da004009b343f3bb404f6ad5` (`openrouter/deepseek/deepseek-v4.1-flash-1214`, high thinking, tools enabled), and `review_wait`. It completed in `253.1 s` with outcome **1614** and verdict **APPROVED**, findings none. The reviewer's scope decision is `continue`: the change stays within `f16-lateral-damping-remediation` with no scope violations or deferred implementation items; it expressly does not self-approve the objective or replace user verification.

The preserved report is [review-1613-e4950152da004009b343f3bb404f6ad5.md](review-1613-e4950152da004009b343f3bb404f6ad5.md), SHA-256 `b503455577b287a3e22249c42ce7f0b3660ccaf5db5cd0006ecc186f11763f07`. It records no concrete defects, order-dependent validation gaps, unwired helpers, contract divergences or misleading test assertions. The reviewer independently restored, built and ran in a disposable export: build 0 warnings/errors; config hash `0x9e3ec49cd3871533`; `ControlLawTests` 22/22; `F16LateralDampingTests` 6/6; `F16TestAirframeTests` plus `F16HighQScheduleTests` 50/50; full normal suite 1126 total / 1122 passed / 0 failed / 4 existing skips; `SIM_INVARIANTS` 1132 / 1128 / 0 / 4; and regenerated the baseline CSV, matching the committed file exactly after CRLF-to-LF normalization.

Reviewer verification limits, recorded but not findings: the tracked-files-only export did not include the generated `Skydwell.XunitRunner.dll`, so it used the documented equivalent `dotnet test --no-build` route; the export also omitted the external ignored F-16 reference CSVs, so the reviewer could not rerun the generator and instead checked the committed YAML hash. The author's local generator reproducibility run and direct-runner verification above cover those two items on the same candidate commit. No code or documentation changes were requested; this follow-up only records the outcome and disposition in the handoff. No open findings remain. User verification of batches 1607-1612 is still required to close L1-L6; the author does not self-approve.
