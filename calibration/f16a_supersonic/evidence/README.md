# B2R final tuning evidence - `f16a-supersonic` profile

Test-side engineering exercise only. These artifacts are tuning **review evidence**, not a flight
clearance, MIL-STD handling-qualities claim, structural/G-LOC analysis or a promoted gain. The
generated supersonic airframe is an engineering estimate (`calibration/f16a_supersonic/SOURCES.md`).
No file under `configs/` or `SimCore/` was modified by this task, and no candidate was promoted.
The final asset is out-of-tree and carries the reviewed B2R_3 winner baked into its generic FBW;
the asset, pack and evidence live only under `calibration/f16a_supersonic/` (or gitignored
`artifacts/` scratch).

## Identity and files

- Tuning spec: `calibration/f16a_supersonic/f16a-supersonic.tune.yaml` (strict schema version 1,
  profile `f16a-supersonic`).
- Frozen baseline id: `f16a-supersonic-b2r4-tuned`.
- Airframe YAML: `calibration/f16a_supersonic/generated/f16a_supersonic.yaml`
  SHA-256 `82a6fb07af7eb41131b8e4f3b096663b229d65f4b55c77fff0714c8848424e4d`.
- Baked airframe pack: `f16a_supersonic.simdef`
  SHA-256 `ba060206657b120a60ddb7132a1e41d5824114012c472fe38a1dd36f10d37555`.
- Atmosphere pack: `standard-atmosphere.simdef` from `configs/standard-atmosphere.yaml`
  SHA-256 `9a805b4b2ac760697a8f6f1d212c1020402dc23b4f91b05a42fac1d130837824`.
- Out-of-tree two-pack config-set hash: `0xc4d3d55151847384` (envelope report); production
  `configs/` remains at `0x9e3ec49cd3871533` with 17/17 legacy packs identical.
- Gross mass: 9300 kg (fueled airframe; `mass_scale` is not supported for this profile and is not used).
- Controller: `generic-fbw`, 7 bounded authored-anchor parameters. Defaults equal the baked
  authored values exactly: `roll_damping_s` (`damping.roll_s` 0.35), `yaw_damping_s`
  (`damping.yaw_s` 1.50), `pitch_damping_s` (`damping.pitch_s` 2.49), `pitch_tail_exponent`
  (`gain_schedule.exponent` 1.0, reciprocal 50/300 kPa tail), `lateral_tail_exponent`
  (`lateral_gain_schedule.exponent` 0.0, two-knot lateral hold), `pitch_proportional`
  (`load_factor.proportional_lin` 0.0635), `pitch_integral` (`load_factor.integral_per_s` 0.3155).
  Bounds: roll 0.15-0.90 s, yaw 0.50-3.00 s, pitch damping 0.80-6.00 s, pitch tail 0.0-1.20,
  lateral tail 0.0-1.00, proportional 0.02-0.25, integral 0.05-1.50 /s.
- Scenario suite: 29 train + 14 held-out nominal cases, all unique (protocol, altitude, Mach, trim,
  throttle, settle, duration, target load factor and stick history); all six plant corners
  (`elevator_control_power_scale` 0.80/1.20, `aileron_control_power_scale` 0.80/1.20,
  `actuator_slew_scale` 0.80/1.20) are evaluated on the 29 train cases, for 217 evaluated
  conditions (29 nominal + 174 corner + 14 holdout).
- Evaluation: `dt_s: 0.008333333333333333`, `late_window_s: 1.0`, `settle_band_fraction: 0.05`,
  `reversal_settle_band_g: 0.5`.
- Gates: 42 declared hard rules plus built-in validity (`state_finite`, `aero_flags_none`, all
  metrics finite), lexicographic validity -> envelope -> handling -> non_regression. No baseline
  `gate_waivers` remain in the final spec: the baked baseline is accepted by every declared rule.
- Soft cost: 22 terms; search hybrid, budget 80, 2 restarts, tolerance 0.005, seed 20261222,
  `screen_candidates: 12`, 8 declared interior seeds, spec `workers: 4`. Regularization is an
  anchoring tie-breaker; the B2-era "R/(P+R) in 1-5%" band is **retired** and is not a B2R_4
  criterion.
- Outputs: `tuning/report.md`, `tuning/summary.json`, `tuning/scenarios.csv`, `tuning/trials.csv`,
  `tuning/sensitivity.csv`; B2R_3 selection record `tuning/winner_margins.md`; known-bad matrix
  `known_bad_gate_matrix.csv`, raw `eval --set` stdout under `known_bad/*.stdout.txt`, parsed
  summary `known_bad/known_bad_summary.json`.

## Commands

```text
dotnet calibration/tools/AircraftTuner/bin/Release/net8.0/AircraftTuner.dll validate-spec calibration/f16a_supersonic/f16a-supersonic.tune.yaml
dotnet calibration/tools/AircraftTuner/bin/Release/net8.0/AircraftTuner.dll tune calibration/f16a_supersonic/f16a-supersonic.tune.yaml
# determinism: --out-dir <scratch> --workers 1|4|8; five report files are byte-identical
python artifacts/b2r-tune/known_bad/run_known_bad.py calibration/f16a_supersonic/evidence/known_bad
# envelope acceptance (out-of-tree two-pack directory):
dotnet SimCli/bin/Release/net8.0/SimCli.dll envelope artifacts/b2r-r4-packs f16a_supersonic.simdef 9300 calibration/f16a_supersonic/envelope-acceptance.yaml calibration/f16a_supersonic/ENVELOPE_ACCEPTANCE.md
```

The known-bad runner is gitignored scratch; it invokes the released tuner DLL with `eval --set`
and writes the tracked raw stdout and matrix. `validate-spec` returns 0: raw assets baked and
loaded, frozen hashes matched, default candidate equals authored control, baseline accepted by
all declared gates (train, corner and holdout).

## Tuning result

**Baked baseline = reviewed B2R_3 winner.** The final asset bakes the winner selected on the F1
propulsion asset at commit `c1c7aae`: yaw damping 1.50 s, pitch damping 2.49 s, proportional
0.0635, integral 0.3155 /s; roll damping 0.35 s, pitch tail exponent 1.0 and lateral tail exponent
0.0 were already authored defaults. `validate-spec` accepts this baseline on all 42 rules with no
waiver: P = 16.533898718703373, R = 0, total = 16.533898718703373. Its full margins are in
`tuning/winner_margins.md`, and its 217/217 passing condition rows are the `baseline` rows of
`tuning/scenarios.csv`.

**Final report-only tune on the re-anchored asset.** With the baseline now feasible, the same
hybrid search (80/80 evaluations: 12 screening = baseline + 8 interior seeds + 3 Halton points,
then 68 shared-optimizer calls) returned a further refinement at winner index **33** (optimizer).
Report-only winning parameters: `roll_damping_s=0.36875`, `yaw_damping_s=2.125`, with the pitch
law and both tail exponents unchanged (`2.49`, `1.0`, `0.0`, `0.0635`, `0.3155`). Costs:
P = 15.260257975295348, R = 0.12625, total = 15.386507975295348, R/(P+R) = **0.820%** (below the
retired old band, which is disclosed rather than targeted). Status:
`train_feasible_holdout_passed_no_promotion`; all 217 evaluated winner conditions pass. This
refinement is **not baked and not promoted**: the generator and asset bake only the reviewed
B2R_3 winner, and any further gain change needs separate review. The final tune's status,
winner, per-condition rows and margins are in `tuning/`.

| Parameter | Baked baseline (reviewed B2R_3 winner) | Final tune report-only winner |
| --- | ---: | ---: |
| `roll_damping_s` | 0.35 | 0.36875 |
| `yaw_damping_s` | 1.50 | 2.125 |
| `pitch_damping_s` | 2.49 | 2.49 |
| `pitch_tail_exponent` | 1.0 | 1.0 |
| `lateral_tail_exponent` | 0.0 | 0.0 |
| `pitch_proportional` | 0.0635 | 0.0635 |
| `pitch_integral` | 0.3155 | 0.3155 |
| P / R / total | 16.533899 / 0 / 16.533899 | 15.260258 / 0.12625 / 15.386508 |

The report-only refinement improves roll-rate peak (206.03 -> 196.58 dps) and reduces late
roll/yaw zero crossings on the excited probe (2 -> 1) while keeping the pitch margins essentially
unchanged; both candidates pass every gate. The B2R_3 F1-asset report-only evidence for the
original winner selection (roll 0.35, yaw 1.50) is preserved in Git at commit `c1c7aae`; the
current `tuning/` files are the final re-anchored run.

### Baseline vs final report-only winner: selected aggregate margins

| Metric | Baked baseline | Final report-only winner | Limit |
| --- | ---: | ---: | ---: |
| Approved corner low-q k-delta-e+ pitch-pull overshoot ratio | 0.681491 | 0.681450 | <= 0.70 at that one corner |
| Every non-target `pitch_pull` overshoot ratio | 0.575505 | 0.575468 | <= 0.65 |
| Worst reversal settling from onset (s) | 1.850 | 1.850 | <= 2.0 |
| Worst reversal step overshoot (g / %) | 0.505 / 4.228 | 0.505 / 4.228 | <= 0.96 / 8 |
| Worst envelope roll-rate peak (dps) | 206.03 | 196.58 | <= 240 |
| Worst envelope load factor max (g) | 9.481 | 9.482 | <= 10.30 |
| Worst load-factor late amplitude ratio | 0.10529 | 0.10529 | <= 0.12 |
| Max roll / yaw late zero crossings | 2 / 2 | 1 / 1 | <= 2 |

All 217 conditions pass for both. Tightest other margins on the baked winner are the loaded-pull
attainment ratio 5.80% above its minimum, envelope load-factor maximum 7.95% below its ceiling,
and the holdout reversal-count cliff documented in `tuning/winner_margins.md`.

## Full -1 -> +1 pitch reversals (-3 g -> +9 g shaped step)

The FBW load-factor law shapes stick pitch to a load-factor command. With `trim: untrimmed`,
`basePitch = 0` and controls start uninitialized, so stick -1.0 gives the exact shaped `before`
-2.976159 g and the recovery segment (+1.0) gives `target` +8.976159 g: a shaped step of
**11.952319 g** (8% = 0.9562 g, and the hard gate is the tighter 0.96 g). The final spec pins
full reversals at the corner-robust untrimmed low-altitude high-q subsonic points. No transonic
or supersonic full-reversal overshoot/settling claim is made; those regimes are covered by step
pulls, loaded rolling pulls, opposite-stick roll reversals and yaw doublets.

Baked baseline and final report-only winner differ negligibly on reversal metrics (pitch gains
and damping are the same); values below are the baked baseline unless noted.

| Scenario (split) | Condition | LF min g | LF max g | Overshoot g | Overshoot % | Settle to +/-0.5 g from onset s | Elevator sign flips |
| --- | --- | ---: | ---: | ---: | ---: | ---: | ---: |
| train_subsonic_reversal_1km_m082 (train) | nominal | -3.277 | 8.932 | 0.000 | 0.000 | 1.317 | 1 |
| train_subsonic_reversal_3km_m084 (train) | nominal | -3.285 | 9.314 | 0.338 | 2.830 | 1.275 | 1 |
| train_subsonic_reversal_1km_m082 (train) | k-delta-e 0.80 | -3.176 | 8.797 | 0.000 | 0.000 | 1.567 | 1 |
| train_subsonic_reversal_3km_m084 (train) | k-delta-e 0.80 | -3.163 | 9.079 | 0.103 | 0.865 | 1.467 | 1 |
| train_subsonic_reversal_1km_m082 (train) | k-delta-e 1.20 | -3.362 | 9.066 | 0.089 | 0.748 | 1.183 | 1 |
| train_subsonic_reversal_3km_m084 (train) | k-delta-e 1.20 | -3.379 | 9.481 | **0.505** | **4.228** | **1.850** | 1 |
| holdout_subsonic_reversal_1p5km_m085 (holdout) | nominal | -3.251 | 8.879 | 0.000 | 0.000 | 1.367 | 1 |
| holdout_subsonic_reversal_2km_m086 (holdout) | nominal | -3.240 | 8.897 | 0.000 | 0.000 | 1.350 | 1 |

All 32 reversal conditions pass: overshoot <= 0.505 g / 4.228% (limits 0.96 g / 8%), settle <=
1.850 s (limit 2.0 s), sign flips = 1 everywhere (limit 2). The final report-only winner gives
the same worst overshoot 0.505 g / 4.228% and settle 1.850 s (LF max 9.482 g), with all 32
reversal conditions passing. Aileron-power and slew corners leave these metrics nearly unchanged.

## Coverage map

| Regime / requirement | Train (29 nominal) | Holdout (14) |
| --- | --- | --- |
| Subsonic high-q/low-alt full -1 -> +1 reversal | 1 km M0.82, 3 km M0.84 (untrimmed, onset 1.0 s) | 1.5 km M0.85, 2 km M0.86 |
| Transonic M0.90-1.15 (4.6 km) step pulls | M0.90, M1.00, M1.10, M1.15 (full stick) | M0.95, M1.05, M1.12 |
| Transonic at 10.5-11 km / low-q | 10.5 km M1.00 pull; 11 km M0.90 lift/AoA-limited pull | 10.5 km M1.05 pull; 13 km M0.92 lift/AoA-limited pull |
| Supersonic 11 km M1.90-2.05 | M1.90 and M2.05 step pulls; M1.95 loaded rolling pull (target 5.5 g); M2.00 opposite-stick roll reversal; M1.95 yaw doublet | M1.98 step pull; 2.02 loaded rolling pull (target 5.5 g); 2.02 yaw doublet |
| Mach 2.2 robustness at 11 km | M2.20 full-stick step pull | covered by train robustness; no duplicate condition in holdout |
| Loaded rolling pulls (transonic) | 4.6 km M1.10, target 5.0 g, pitch+roll then pitch | supersonic loaded pull above |
| Roll reversals / opposite stick high q and low q | opposite stick 11 km M2.00 (q ~63 kPa); roll pulse 11 km M0.90 (q ~13 kPa) | opposite stick 4.6 km M1.10 (q ~50 kPa); roll pulse 11 km M0.88 (q ~12 kPa) |
| Yaw doublets | 11 km M1.95; 4.6 km M1.10 | 11 km M2.02 |
| High-q pitch probes near SL Vmax | SL M1.16, M1.1764, M1.18, M1.25 step pulls; 1 km M1.10, M1.175, M1.25, M1.32 overspeed pulls | none (train-only stress probes) |
| High-q excited lateral probes near SL Vmax | SL M1.1764 roll pulse, yaw doublet, loaded rolling pull (7 g) and opposite stick; each also under all six corners | SL M1.16 roll pulse and yaw doublet (near-Vmax holdout) |

Envelope coverage: subsonic M0.80-0.88 across 1-3 km; transonic M0.90-1.15 at 4.6 km and 10.5 km
plus 11 km M0.90-1.00; supersonic M1.90-2.20 at 11 km; high-q SL probes at M1.16-1.25 and 1 km
M1.10-1.32. Altitudes 0-13 km (0 m only for the declared high-q probes). The high-q excited
lateral probes retain the unmodified `0.04` roll-rate, `0.08` yaw-rate and `0.08` sideslip
late-amplitude ratios; pure pitch-pull lateral gates use the user-approved absolute physical
ceilings (roll 3.0 dps, yaw 2.5 dps, sideslip 0.60 deg peaks; late peak-to-peak 0.25 / 0.25 /
0.10) because unexcited cross-axis motion makes a ratio meaningless. The numeric pure-pull
ceilings were confirmed by the user during B2R_5 review and recorded as Moldarium clarification
event 1753: event 1744's initial text proposed tighter peaks 1.0/1.0/0.25, but a max-damping probe
at roll 0.90/yaw 3.00 s still leaves pure-pull train peaks at roll 0.77 dps, yaw 1.403 dps and
sideslip 0.565 deg (holdout 13 km pull: 0.942/1.310/0.601; yaw and sideslip above 1.0/1.0/0.25);
the approved implemented scope is 3.0/2.5/0.60 with
late p2p 0.25/0.25/0.10, and no excited-axis ratio or longitudinal gate changed with that
clarification. All six corners are
evaluated on all 29 train cases.

## Determinism

The same spec and inputs produce byte-identical reports across repeated runs and worker counts
(`--workers 1`, `4` and `8`). Final tracked `tuning/` was produced with the spec's `workers: 4`;
the three scratch runs at `artifacts/b2r-tune/corner/b2r4-tune-w{1,4,8}` match the tracked files.

| File | SHA-256 (tracked = workers 1 = 4 = 8, MATCH) |
| --- | --- |
| `report.md` | `d55b536d43edbba75c834ac87e25d90d332c130ba117ca51aaa69b1da40b3812` |
| `summary.json` | `2cb2205d7bd05444e7453266acc395a53e53cd6ecb58848d8dec51cb43ee93b6` |
| `scenarios.csv` | `e6aa17d78e0c8d0a6020b55f72d2d7190641a8cc81d6c2ebb9e7f01b72c5af44` |
| `trials.csv` | `2698a02a440c57b958d02def39b82b4f5a33ecb89a5490e160d3af80628bde80` |
| `sensitivity.csv` | `a308c66d1f136416025323c38bc165a1b06c9750614e7f7246783e1bc4b85a95` |

Reports contain no wall-clock timings or worker counts. The generator is deterministic too: two
runs of `build_supersonic_airframe.py` produce the same 74901-byte YAML and SHA-256. The envelope
report is byte-identical across two runs (SHA-256 `1bbc5e41809bdea9349c7f0fe6179a7491e4b1062a40241dda554f3c399375fb`).

## Known-bad gate matrix (`known_bad_gate_matrix.csv`, 25 candidates)

Each candidate's raw `eval --set` stdout (every `failure:` line and key metrics) is under
`known_bad/<candidate>.stdout.txt`; `known_bad/known_bad_summary.json` is the compact parsed
summary. All overrides are physical values inside the declared spec bounds. **20 candidates are
rejected; 5 pass every rule** (the baked baseline plus four non-brittle alternatives, none
promoted). Highlights:

| Candidate (overrides) | Result | Gate evidence |
| --- | --- | --- |
| `old_b2_winner` (roll .5375, yaw 1.95, pitch 2.40/.07/.30) | rejected | 2 handling rules, 6 conditions: target-corner low-q k-delta-e+ overshoot 0.720512 > 0.70 (one condition) and load-factor late zero crossings 3 > 2 at 1 km M1.32 on the nominal case plus the four aileron-power/slew corners; the elevator-increased corner fails only the overshoot; holdout passes. Old B2 winner is rejected longitudinally, not by lateral ratios. |
| `old_b2_lateral_gains_only` (roll .5375, yaw 1.95 only) | passes | 0 rules, holdout passed, P 15.697, R 0.190; old lateral gains alone are not what fails; the old longitudinal defaults are. |
| `f1_authored_defaults` (roll .35, yaw 1.20, pitch 2.40/.07/.30) | rejected | Same 2 handling rules and 6 conditions as old B2 winner; overshoot 0.720630 > 0.70, load late ZC 3 > 2. Confirms the final asset needed the tuned gains. |
| `target_corner_over_070` (pitch damping 2.40 only) | rejected | 1 condition: only the approved low-q k-delta-e+ corner exceeds its 0.70 ceiling, 0.702232 > 0.70; all other conditions pass. Proves the relaxed bound is active. |
| `base_non_target_over_065` (damping 2.5807, P .08929, I .3292) | rejected | Target corner 0.749711 > 0.70 **and** the same scenario's slew-increased corner 0.650519 > unchanged base 0.65; 2 conditions. Shows the base .65 limit still applies outside the single override. |
| `track_a_lateral_tail` (lateral exponent 1.0) | rejected | 4 rules, 32 conditions; worst roll-rate peak 265.94 dps (nominal first failure 240.11 > 240 on SL opposite stick); high-q roll/sideslip peak non-regression; yaw late oscillation. |
| `low_roll_damping` (roll 0.16 s) | rejected | 5 rules, 55 conditions; worst roll-rate peak 333.15 dps (nominal first failure 247.04 > 240); high-q roll/sideslip peak and pitch-rate non-regression; absolute pitch-pull roll-rate peak. |
| `low_yaw_damping` (yaw 0.52 s) | rejected | 8 rules, 72 conditions; unmodified excited lateral late-amplitude ratios fail (roll 0.04 on 15 conditions, sideslip 0.08 on 8), plus absolute pitch-pull yaw/roll peaks, high-q sideslip-peak non-regression and late oscillation/settling. |
| `high_yaw_damping` (yaw 2.95 s) | rejected | 1 rule, 15 conditions; sideslip-peak non-regression on loaded rolling pulls only (11 km M1.95, 4.6 km M1.10, holdout 11 km M2.02 and their corners); no `probe_sl_*` row fails. |
| `lateral_underdamped_triple` (lateral 1.0, roll 0.15, yaw 0.50) | rejected | 14 rules, 145 conditions; worst roll-rate peak 393.05 dps (nominal first failure 324.92 > 240); all three excited lateral ratios and absolute cross-axis gates fail; high-q peak non-regression. |
| `low_roll_low_yaw` (roll 0.15, yaw 0.50, lateral 0) | rejected | 13 rules, 122 conditions; fails all three unmodified excited lateral ratios (roll, yaw, sideslip late amplitude), worst roll-rate peak 356.17 dps (nominal first failure 260.69 > 240), absolute cross-axis ceilings, high-q peak non-regression and late oscillation. |
| `high_proportional_only` (P .24) | rejected | 9 rules, 161 conditions; worst overshoot ratio 1.064 at the k-delta-e+ corner (nominal max 1.036); validity aero flags, envelope pitch-rate peak, reversal count/settle, surface/slew saturation, and load-factor-retention/pitch-rate non-regression. |
| `low_proportional_only` (P .025) | rejected | 5 rules, 25 conditions; reversal elevator count 3 > 2, reversal settle/overshoot and non-regression. |
| `high_integral_only` (I 1.45) | rejected | 11 rules, 161 conditions; worst envelope load max 11.161 g > 10.30 at the k-delta-e+ corner (nominal 10.811), envelope load min/pitch-rate, overshoot, load late amplitude, reversal settling/step overshoot and non-regression; no validity or zero-crossing rule fails. |
| `low_integral_only` (I .06) | rejected | 8 rules, 214 conditions; loaded-pull attainment 0.7397 < 1.08, load late amplitude, reversal settle and retention. |
| `low_pitch_damping_only` (damping 0.80 s) | rejected | 11 rules, 106 conditions; validity aero flags, envelope pitch-rate peak, load late amplitude, overshoot, pitch-rate late amplitude, reversal step overshoot, surface/slew saturation and pitch-rate/sideslip non-regression. |
| `low_pitch_damping_high_gains` (damping 0.85, P .22, I 1.40) | rejected | 19 rules, 171 conditions; validity aero flags/departure-like excursion, overshoot, reversal, oscillation and non-regression. |
| `high_pitch_damping_low_gains` (damping 5.80, P .025, I .06) | rejected | 7 rules, all 217 conditions fail; load late amplitude up to 0.4568 > 0.12 (nominal max 0.4355; first failure `probe_sl_loaded_rolling_pull_m1176`), alpha late amplitude, reversal settle, loaded-pull attainment/retention and sideslip-peak non-regression. |
| `pio_extreme` (damping 0.80, P .25, I 1.50) | rejected | 23 rules, 171 conditions; validity aero flags, envelope, reversal, overshoot, slew saturation and non-regression. |
| `pio_flat_tail` (tail 0.0, P .24, I 1.40) | rejected | 14 rules, 171 conditions; validity aero flags, envelope load-factor/pitch-rate peaks, pitch-pull and reversal overshoots, reversal elevator count/settling/step overshoot, surface/slew saturation, and pitch-rate/sideslip non-regression. |
| `sluggish_pitch_triple` (damping 5.90, P .02, I .05, tail 1.20) | rejected | 7 rules, all 217 conditions fail; load late amplitude up to 0.5029 > 0.12 (nominal max 0.4785; first failure `probe_overspeed_1km_pull_m110` at 0.1349), alpha late amplitude, loaded-pull attainment/retention, reversal settle and sideslip-peak non-regression. |
| `flat_pitch_tail` (tail 0.0 only) | passes, not selected | 0 rules, holdout passed; P 19.680, R 2.778, total 22.457 (dominated by baseline 16.534). |
| `over_steep_pitch_tail` (tail 1.20 only) | passes, not selected | 0 rules, holdout passed; P 17.317, R 0.111, total 17.428 (dominated). |
| `high_roll_damping` (roll 0.88 only) | passes, not selected | 0 rules, holdout passed; P 17.199, R 0.999, total 18.197 (dominated). |

Notes: (a) no in-bounds candidate sampled in the B2R margin scan failed the new high-q excited
late-amplitude ratios at SL Vmax because the excited full peak-to-peak amplitude is large and
roll/yaw decay is fast even at minimum damping; those probes are instead shown to reject brittle
candidates through envelope roll peak, non-regression peaks/oscillation and absolute pitch-pull
cross-axis ceilings, while the unmodified late-amplitude ratios still reject brittle candidates
on the retained excited protocols. This is a coverage observation, not a waived gate.
(b) The three passing single-parameter alternatives are gate-feasible but dominated in total cost
and not promoted; flat/steep pitch-tail changes alone remain feasible within the planted envelope.
(c) Four matrix columns are blank by design: `worst_alpha_late_zero_crossings`,
`worst_alpha_late_amplitude_ratio`, `worst_surface_saturation_fraction` and
`worst_slew_saturation_fraction`. `eval` key-metrics stdout does not emit those metrics, so an
earlier version of the runner defaulted them to zero, which was wrong; blank now means "not
captured", not zero. Their exact values are printed in raw `failure:` lines when the corresponding
rule fails (for example `pio_extreme`: alpha late amplitude 0.62830, slew saturation 0.98957;
`pio_flat_tail`: surface saturation 0.09817, slew saturation 0.21610) and baseline/winner values
are in `tuning/scenarios.csv`. Outcomes and all other columns are parsed from raw logs.

## Residual issues, margins and findings

1. **Baked asset vs report-only refinement.** The out-of-tree asset bakes the reviewed B2R_3
   winner only (commit `c1c7aae`). The final tune found a lower-P, all-gates-passing refinement
   (roll 0.36875, yaw 2.125) in the same interior basin; it is report-only and not baked. Promoting
   either the baked winner or that refinement into `configs/` needs a separate approved objective,
   reviewed diff, independent review and user verification. `configs/` was not touched.
2. **Corner bound scope.** The only relaxed overshoot ceiling is the single train scenario
   `train_lowq_aoa_pull_11km_m090` under `elevator_power_increased_20pct`: max 0.70 instead of
   0.65 (user-approved event 1747). Baked baseline target overshoot is 0.681491 (margin 0.018509
   to 0.70; it exceeds the old 0.65 ceiling by +0.031491 and passes only under the approved 0.70
   override), every non-target `pitch_pull` overshoot is at most
   0.575505 (margin 0.074495 to 0.65), and all other corners/scenarios/holdout keep 0.65.
   `target_corner_over_070` (0.702232) and `base_non_target_over_065` (0.750/0.6505) show both
   limits are enforced.
3. **Corner-basin boundaries.** At fixed other gains, the holdout reversal-count boundary is
   abrupt: I = 0.30730 -> count 3, I = 0.30735 -> count 1; winner I = 0.3155 is 0.00815-0.00820
   above. At fixed I/P, damping D = 2.530 -> count 1, D = 2.535 -> count 3; winner D = 2.49 is
   0.040-0.045 below. Train worst reversal settle is 1.850 s (margin 0.150 s; 2.000 s is the
   cliff), location `train_subsonic_reversal_3km_m084 @ elevator_power_increased_20pct`.
   Full directional brackets and margins are in `tuning/winner_margins.md`.
4. **Discrete late zero crossings.** Baked baseline has max roll late zero crossings 2 in 2
   conditions and yaw late zero crossings 2 in 3 conditions; both are within limit 2 and the
   report-only refinement reduces them to 1. The soft cost only encourages zero crossings; hard
   gates cap at 2.
5. **Pitch-tail degeneracy.** Within these bounds flat/steep pitch-tail exponent changes alone
   remain gate-feasible; the envelope's maximum dynamic pressure is modest relative to the
   300 kPa tail anchor, and the tuned pitch damping/gains keep the loop stable. They are
   dominated in cost; flat tail becomes brittle only when combined with aggressive pitch gains.
6. **Regularization band retired.** B2R_3 winner had R/(P+R) = 0.194% on the F1 asset and the
   final report-only refinement has 0.820%; both are below the old B2-era 1-5% band, which was
   retired for this work (event 1747). Regularization remains an anchoring tie-breaker, not a
   calibration share target.
7. **Known-bad matrix limits.** The 25 candidates are a reasoned gate-probe set, not a complete
   grid; three in-bounds alternatives pass all rules and are reported as such. The old B2 vI
   winner is rejected by longitudinal gates on the F1 propulsion asset. Raw logs are the source
   of truth for each failure line; summary counts are parsed from them.
