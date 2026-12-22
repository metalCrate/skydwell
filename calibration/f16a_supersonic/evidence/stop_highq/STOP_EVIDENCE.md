# B2R_3 STOP-CONDITION-2 evidence — high-q SL Vmax lateral gates cannot be cleared by the seven legal tunables

Status: **mandatory stop condition 2 triggered** (tunable set cannot clear the high-q/SL gates without
low-q/holdout regression or control-law/SimCore edits). Nothing was promoted, no gate was weakened,
no SimCore/control-law file was edited, and the B2R_3 tuning spec/evidence were not modified (the
spec's temporary baseline-hash edit was reverted to HEAD). All work below is scratch under
`artifacts/b2r-tune/` (git-ignored).

## 1. What is infeasible and why

The B2R_1 F1 asset's baseline fails the **original, unmodified** late-amplitude gates at the
audit's trimmed full-stick sea-level top-speed pull. The approved requirement says the winner must
pass those original limits (roll late amplitude ≤ 0.04, yaw late amplitude ≤ 0.08, sideslip late
amplitude ≤ 0.08) on the SL Vmax conditions; thresholds must not be relaxed. A reasoned search over
the full legal 7-parameter box finds no candidate that even passes the three SL limits in all seven
conditions (nominal + six ±20 % corners) of one SL pull — let alone all four SL pulls.

The SL Vmax lateral residual is **not a damped limit cycle that damping can remove**: roll rate, yaw
rate and sideslip start at exactly 0 at t = 0 and drift monotonically to tiny non-zero values by
t = 5 s while the aircraft pulls (baseline at 0 km M1.1764: roll rate 0 → +0.0474 dps, yaw rate
0 → −0.0945 dps, sideslip 0 → −0.0092 deg; inputs roll/yaw are ±1e-16, roll surface ≈ −1e-4, yaw
surface ≈ +7e-4 normalised). The full peak-to-peak is therefore the drift itself, and the late-window
ratio is the fraction of that slow drift accumulated in the last second (baseline 0.235 / 0.231 /
0.101). The only lateral feedback in the generic FBW law is rate damping `−(lateral gain)·damping·rate`
with zero reference; raising roll damping or cutting yaw damping changes the drift magnitude but not
its slow build-up shape, and yaw late ratio stays ≈0.23 over most of the lateral box. Pitch knobs
change the pitch/load trajectory only weakly in the tested points. Details below.

## 2. SL diagnostic definition (5.0 s, trimmed, full stick — the audit probe convention)

Scratch spec `artifacts/b2r-tune/specs/sl_diag.tune.yaml`, derived from the real spec with all gate
numeric bounds opened only so the unmodified `TuningSession` can run the F1 baseline (the real
spec's baseline is rejected by its own gates). Scenarios are evaluated by the tuner's real
`FlightSimulator`/`MetricsCalculator`; the original limits are re-applied offline from raw metrics.

- Protocol `pitch_pull`, `trim: trimmed`, `throttle: 1.0`, `settle_s: 0.4`, `duration_s: 5.0`,
  stick `{from_s: 0.0, to_s: 5.0, pitch: 1.0}`, throttle 1 AB, 9300 kg, F1 asset pack
  `ea4b9f8b…` / atmosphere `9a805b4b…`.
- Four train pulls: `probe_sl_m116` (0 km, M1.16, seed 3401), `probe_sl_m1176` (0 km, M1.1764 =
  F1 SL Vmax, seed 3402), `probe_sl_m118` (0 km, M1.18, seed 3403), `probe_sl_m125` (0 km, M1.25,
  seed 3404). q at 0 km: M1.16 ≈ 95.4 kPa, M1.1764 ≈ 98.2 kPa, M1.18 ≈ 98.8 kPa, M1.25 ≈ 110.8 kPa.
  Each train pull is also evaluated at all six planted ±20 % corners (kδe 0.80/1.20, kδa 0.80/1.20,
  slew 0.80/1.20): **28 conditions per candidate**. A holdout filler pull (1 km M1.10, seed 3405)
  keeps the spec valid.
- For each candidate: `score = max over the 28 conditions × {roll/0.04, yaw/0.08, beta/0.08}`.
  `score ≤ 1` ⇔ all three original limits pass everywhere in the SL diagnostic. For reference,
  `score` of baseline = 6.16 (roll 0.2465/0.04 at SL M1.18 kδa = 0.80).

## 3. Search performed (all legal points inside spec bounds, deterministic seeds)

Bounds from the real spec: roll 0.15–0.90 s, yaw 0.50–3.00 s, pitch damping 0.80–6.00 s, pitch tail
0.0–1.20, lateral tail 0.0–1.00, pitch proportional 0.02–0.25, pitch integral 0.05–1.50 /s.

| Design | Count | Seed / definition | Pass all three SL limits in all 7 conds? | Best (min) score |
|---|---:|---|---:|---:|
| All 2^7 bound vertices (`corners_0000…0127`) | 128 | exhaustive min/max vertices | **0 / 128** | **2.2499** (`corners_0081`) |
| Latin hypercube full 7-D box (`lhs_full_0000…0799`) | 800 | Python `random.Random(7122026)`; per-dim stratified `(perm[i]+U)/n` | **0 / 800** | **2.4303** (`lhs_full_0781`) |
| 3-D lateral grid roll×yaw×latexp at default pitch (`sweep4`) | 120 | 5×5×5 minus defaults: roll {.25,.35,.5,.7,.9} × yaw {.5,.7,1.2,1.8,2.6} × lat {.2,.4,.6,.8,1.0} | **0 / 120** | none; SL Vmax corner-worst minima roll 0.0886, yaw 0.2346, beta 0.0504 (different candidates) |
| roll×yaw 2-D grid (`sweep2`) | 89 | 10 roll × 9 yaw at default other params | **0 / 89** | none |
| one-at-a-time lateral (`sweep1`) | 25 | full-range 1-D sweeps of roll, yaw, lateral tail | 0 / 25 | none |
| one-at-a-time pitch (`sweep3`) | 29 | full-range 1-D sweeps of pitch damping/tail/prop/integral | 0 / 29 | none |
| **Total sampled legal points in this package** | **1 191** | 128 + 800 + 263 sweep points | **0 pass** | **2.2499** |

- `lhs_focus` (512) and `pitch4d` (288 full-factorial pitch combinations at 3 best lateral points)
  were **not run** — sampling was capped on the lead's instruction after `lhs_full` completed.
- An independent lead SL-only 7-D sample (stopped early after roughly 80 evaluated points; 27
  lateral + pitch extremes/combinations) likewise found **no pass**, best normalized violation
  **2.18×** at
  `roll=0.90, yaw=0.50, lateral_tail=1.0, pitch_damping=0.8, pitch_tail=0.0, pp=0.07, pi=1.5`
  (roll 0.0809 / yaw 0.1741 / beta 0.0575) — consistent with `corners_0081` below.
- Complete per-candidate table: `sl_diag_samples.csv` (928 rows, sorted by score) and
  `stop_tables.out.txt` (batch summaries, top 12, per-scenario minima). Raw sampling logs:
  `corners_sampling.out.txt`, `lhs_full_sampling.out.txt`, `sweep4_grid.out.txt`.
- Minima reached anywhere in the samples: SL Vmax corner-worst **roll 0.0886** for `r0.90/y0.50/l1.0`
  and 0.0211–0.0244 at individual kδe = 1.20 corners (`corners_0013`), **yaw 0.1435** at a single
  kδa = 0.80 corner of SL Vmax (`corners_0114`) and **0.1416** at SL M1.16, **beta 0.0183–0.0212**
  at a single kδe = 1.20 corner (`corners_0028`). Those minima belong to different candidates and
  do not combine: `corners_0013` achieves roll 0.0211 only at SL M1.25 kδe = 0.80 (where yaw/beta are
  also below limits) but its yaw worst is 0.3766 at SL M1.18 kδe = 0.80; `corners_0114` (best yaw)
  has roll up to 0.6076. Across all 928 × 4 candidate/scenario pairs, only **8 pairs** have even a
  single one of their seven conditions passing all three limits (all are bound vertices at that one
  SL M1.25 kδe = 0.80 condition); **none passes all seven conditions of any SL scenario**, and none
  passes all three limits across the four SL pulls. Even the best single-corner candidates fail
  hundreds of other gates (`corners_0013`: 471 original-rule violations, including every reversal
  settling gate at 4.6 s, loaded-pull attainment, load-factor retention, roll/yaw late amplitude).

### Best sampled points

| Candidate | roll_damp | yaw_damp | pitch_damp | pitch_tail | lat_tail | prop | integral | Score | roll worst (ratio) | yaw worst (ratio) | beta worst (ratio) |
|---|---:|---:|---:|---:|---:|---:|---:|---:|---|---|---|
| `corners_0081` (best overall) | 0.90 | 0.50 | 0.80 | 0.00 | 1.00 | 0.02 | 1.50 | **2.2499** | 0.0822 (2.056×) @ SL M1.25 kδa 0.80 | 0.1800 (2.250×) @ SL M1.25 kδe 0.80 | 0.0601 (0.751×) |
| `corners_0117` | 0.90 | 0.50 | 6.00 | 0.00 | 1.00 | 0.25 | 1.50 | 2.3030 | 0.0817 (2.041×) | 0.1842 (2.303×) | 0.0593 (0.741×) |
| `lhs_full_0781` (best LHS) | 0.860498 | 0.583692 | 5.704219 | 0.848951 | 0.697404 | 0.246476 | 1.120107 | 2.4303 | 0.0964 (2.411×) @ SL M1.16 kδa 0.80 | 0.1944 (2.430×) @ SL M1.25 kδe 0.80 | 0.0632 (0.790×) |
| `lhs_full_0701` | 0.899495 | 0.614368 | 4.451678 | 0.659895 | 0.940025 | 0.061604 | 0.8814 | 2.4474 | 0.0951 (2.377×) | 0.1958 (2.447×) | 0.0652 (0.814×) |
| `r0.90/y0.50/l1.0` (moderate, no pitch change) | 0.90 | 0.50 | 2.40 | 1.00 | 1.00 | 0.07 | 0.30 | 3.0659 | 0.0911 (2.277×) @ SL M1.16 kδa 0.80 | 0.2453 (3.066×) @ SL M1.25 kδe 0.80 | 0.0532 (0.665×) |
| baseline (frozen F1) | 0.35 | 1.20 | 2.40 | 1.00 | 0.00 | 0.07 | 0.30 | 6.1617 | 0.2465 (6.161×) | 0.2469 (3.086×) | 0.1030 (1.288×) |

`r0.90/y0.50/l1.0` was evaluated on the full 187-condition suite (`dumps/highq_f1_lax__r0.90_y0.50_l1.00.json`), not in the 928-row SL-only sample, so its 3.0659 is computed from that dump with the same four-SL × seven-condition formula. Its SL roll alone is better than baseline but still 2.28× the limit, and its yaw is slightly worse than baseline.

## 4. (a) Baseline vs best candidates on the SL pulls — original limits apply to every cell

Values are late-amplitude ratios (late-window p2p / full p2p). `nom (worst)` = nominal and worst over
all seven conditions (nominal + 6 corners). Limits: roll **0.04**, yaw **0.08**, sideslip **0.08**
(original `handling_roll_rate_late_amplitude`, `handling_yaw_rate_late_amplitude`,
`handling_sideslip_late_amplitude`; unchanged).

| Candidate | SL pull | roll late amp nom (worst) | yaw late amp nom (worst) | sideslip late amp nom (worst) | vs original limits |
|---|---|---:|---:|---:|---|
| baseline | 0 km M1.16 | 0.2413 (0.2444) | 0.2288 (0.2404) | 0.1020 (0.1030) | FAIL roll 7/7, yaw 7/7, beta 7/7 |
| baseline | 0 km M1.1764 (SL Vmax) | 0.2352 (0.2461) | 0.2308 (0.2426) | 0.1015 (0.1024) | FAIL roll 7/7, yaw 7/7, beta 7/7 |
| baseline | 0 km M1.18 | 0.2339 (0.2465) | 0.2312 (0.2431) | 0.1014 (0.1023) | FAIL roll 7/7, yaw 7/7, beta 7/7 |
| baseline | 0 km M1.25 | 0.2103 (0.2341) | 0.2350 (0.2469) | 0.0979 (0.0987) | FAIL roll 7/7, yaw 7/7, beta 7/7 |
| old B2 winner (r0.5375/y1.95) | 0 km M1.1764 | 0.2595 (0.2622) | 0.2335 (0.2454) | 0.1481 (0.1498) | FAIL roll 7/7, yaw 7/7, beta 7/7 (worse than baseline) |
| old B2 winner (r0.5375/y1.95) | 0 km M1.25 | 0.2345 (0.2622) | 0.2379 (0.2499) | 0.1433 (0.1446) | FAIL roll 7/7, yaw 7/7, beta 7/7 |
| `r0.90/y0.50/l1.0` | 0 km M1.16 | 0.0788 (0.0911) | 0.2285 (0.2399) | 0.0530 (0.0532) | FAIL roll 7/7, yaw 7/7; beta passes |
| `r0.90/y0.50/l1.0` | 0 km M1.1764 | 0.0766 (0.0886) | 0.2302 (0.2418) | 0.0519 (0.0521) | FAIL roll 7/7, yaw 7/7; beta passes |
| `r0.90/y0.50/l1.0` | 0 km M1.18 | 0.0762 (0.0881) | 0.2306 (0.2422) | 0.0517 (0.0519) | FAIL roll 7/7, yaw 7/7; beta passes |
| `r0.90/y0.50/l1.0` | 0 km M1.25 | 0.0677 (0.0785) | 0.2335 (0.2453) | 0.0467 (0.0472) | FAIL roll 7/7, yaw 7/7; beta passes |
| `corners_0081` (best SL score) | 0 km M1.16 | 0.0665 (0.0783) | 0.1723 (0.1731) | 0.0598 (0.0601) | FAIL roll 7/7, yaw 7/7; beta passes |
| `corners_0081` (best SL score) | 0 km M1.1764 | 0.0691 (0.0809) | 0.1733 (0.1741) | 0.0572 (0.0575) | FAIL roll 7/7, yaw 7/7; beta passes |
| `corners_0081` (best SL score) | 0 km M1.18 | 0.0692 (0.0809) | 0.1734 (0.1742) | 0.0564 (0.0568) | FAIL roll 7/7, yaw 7/7; beta passes |
| `corners_0081` (best SL score) | 0 km M1.25 | 0.0708 (0.0822) | 0.1793 (0.1800) | 0.0491 (0.0494) | FAIL roll 7/7, yaw 7/7; beta passes |
| `lhs_full_0781` (best LHS) | 0 km M1.16 | 0.0830 (0.0964) | 0.1859 (0.1884) | 0.0629 (0.0632) | FAIL roll 7/7, yaw 7/7; beta passes |
| `lhs_full_0781` (best LHS) | 0 km M1.1764 | 0.0825 (0.0956) | 0.1874 (0.1901) | 0.0597 (0.0600) | FAIL roll 7/7, yaw 7/7; beta passes |
| `lhs_full_0781` (best LHS) | 0 km M1.18 | 0.0829 (0.0960) | 0.1880 (0.1907) | 0.0590 (0.0594) | FAIL roll 7/7, yaw 7/7; beta passes |
| `lhs_full_0781` (best LHS) | 0 km M1.25 | 0.0790 (0.0916) | 0.1919 (0.1944) | 0.0550 (0.0553) | FAIL roll 7/7, yaw 7/7; beta passes |

Old B2 winner at SL M1.16/M1.18/M1.25 is in `full_suite_violations_moderate.txt` (the full-suite dump
carries all four SL pulls). Baseline and old winner also fail the original 1 km M1.25/M1.32 lateral
gates differently: baseline passes all three at 1 km M1.25 and the three late amplitudes at 1 km
M1.32, but fails the original `handling_load_factor_late_oscillation` at 1 km M1.32 (load late zero
crossings = 3 > 2 in 5/7 conditions; F1-specific); old winner fails all three lateral late amplitudes
at 1 km M1.25 and M1.32 (e.g. nominal roll/yaw/beta 1 km M1.25: 0.04500 / 0.10028 / 0.08632 vs
baseline 0.01574 / 0.04733 / 0.02317; 1 km M1.32: 0.05131 / 0.13542 / 0.10294 vs baseline
0.01728 / 0.04994 / 0.02715). Those are the findings that motivated B2R_3.

## 5. (b) 9 s diagnostic — disclosed, not adopted, not a resolution

A scratch duration scan (`specs/highq_f1_lax_dur.tune.yaml`, same 0 km M1.1764 trimmed pull, duration
varied) shows the SL ratio is strongly window-dependent because the slow drift is still building at
4–5 s and has peaked/decayed later as speed bleeds. At **duration 9.0 s** the same candidates pass
the three original limits at all 7 conditions of SL M1.1764, but baseline still fails roll:

| Candidate | Duration | roll late amp nom (worst of 7) | yaw late amp nom (worst) | sideslip late amp nom (worst) | vs 0.04/0.08/0.08 |
|---|---|---:|---:|---:|---|
| baseline | 5.0 s | 0.2352 (0.2461) | 0.2308 (0.2426) | 0.1015 (0.1024) | FAIL roll 7/7, yaw 7/7, beta 7/7 |
| baseline | 9.0 s | 0.0535 (0.0659) | 0.0218 (0.0330) | 0.0075 (0.0136) | FAIL roll 7/7; yaw/beta pass |
| `r0.90/y0.50/l1.0` | 5.0 s | 0.0766 (0.0886) | 0.2302 (0.2418) | 0.0519 (0.0521) | FAIL roll 7/7, yaw 7/7 |
| `r0.90/y0.50/l1.0` | 9.0 s | 0.0108 (0.0168) | 0.0253 (0.0368) | 0.0216 (0.0272) | PASS at 9 s only |
| `r0.90/y0.60/l1.0` | 5.0 s | 0.0844 (0.0975) | 0.2302 (0.2418) | 0.0572 (0.0575) | FAIL roll 7/7, yaw 7/7 |
| `r0.90/y0.60/l1.0` | 9.0 s | 0.0179 (0.0251) | 0.0251 (0.0365) | 0.0255 (0.0317) | PASS at 9 s only |
| `r0.75/y0.50/l1.0` | 5.0 s | 0.0864 (0.0989) | 0.2299 (0.2416) | 0.0517 (0.0519) | FAIL roll 7/7, yaw 7/7 |
| `r0.75/y0.50/l1.0` | 9.0 s | 0.0128 (0.0197) | 0.0250 (0.0364) | 0.0212 (0.0268) | PASS at 9 s only |

Also from the same scan: at 8.0 s none of these three passes all corners (e.g. `r0.90/y0.50/l1.0`:
roll worst 0.04828 > 0.04, yaw worst 0.08577 > 0.08), and at 10.0 s baseline yields late ratios ≈ 1
on all three channels (a slower oscillation enters the window). Full scan: `dur_scan.out.txt` in
this directory; raw dumps are scratch under `artifacts/b2r-tune/dumps/highq_f1_lax_dur__*.json`.

**Why 9 s is not adopted:** the audit residual and the approved requirement refer to the trimmed
full-stick pull at 5.0 s; at 9 s the late window is 8–9 s, by which time q has bled far below the
high-q launch value — the apparent "pass" measures a different (post-bleed, decayed) regime and is
purely window-dependent. Switching duration to make a gate pass would be gaming the test, not
resolving the baseline residual. Baseline itself still fails roll at 8–9 s. And the 9 s-passing
candidates fail many low-q/holdout gates (next section).

## 6. (c) Other original-gate failures — the trade-off

Evaluated on the full extended 5 s suite `highq_f1_lax` (the real 17 train + 12 holdout + 6 corners
= 131 conditions, plus 8 trimmed full-stick high-q probes each at nominal + 6 corners = 187
conditions; all gate bounds opened in scratch so the run succeeds, then the original 36 rules are
re-applied offline against the baseline dump). Counts are failing `(condition, scenario)` gate
instances; a condition can fail several rules. Full lists with worst values/locations:
`full_suite_violations_moderate.txt`, `full_suite_violations_top_lhs.txt`.

| Candidate | Total violations | Rule IDs and counts | P / R / P+R |
|---|---:|---|---|
| baseline (F1) | 90 | `handling_load_factor_late_oscillation` 5 (1 km M1.32 load late ZC = 3 > 2); `handling_pitch_pull_load_overshoot` 1 (0.7206 > 0.65 at the existing `train@elevator_power_increased_20pct/train_lowq_aoa_pull_11km_m090`); `handling_roll_rate_late_amplitude` 28 (SL pulls); `handling_sideslip_late_amplitude` 28 (SL); `handling_yaw_rate_late_amplitude` 28 (SL) | 21.240 / 0 / 21.240 |
| old B2 winner | 133 | baseline's 5 rules plus more lateral/holdout: LF late osc 5, pitch overshoot 1, roll late amp 43, sideslip late amp 42, yaw late amp 42 | 17.906 / 0.305 / 18.211 |
| `r0.90/y0.50/l1.0` (9 s-passer) | 100 | LF late osc 5 (1 km M1.32 ZC = 3); pitch overshoot 1 (0.7205); **pitch-rate late osc 7** (worst 4 at `holdout_yaw_doublet_11km_m202`); **roll late amp 43** (worst 0.1046 at `train@aileron_power_reduced/train_yaw_doublet_11km_m195`, and SL pulls); **sideslip late amp 8** (worst 0.126 at `train@aileron_power_increased/train_roll_pulse_11km_m090`); **sideslip settling 8** (worst 4.108 s > 3.5 s at `train@slew_reduced/train_yaw_doublet_11km_m195`); yaw late amp 28 (SL) | 36.869 / 5.232 / 42.101 |
| `r0.90/y0.60/l1.0` (9 s-passer) | 84 | LF late osc 5; pitch overshoot 1 (0.7205); pitch-rate late osc 6 (worst 3); roll late amp 36 (worst 0.1003); sideslip late amp 8 (worst 0.09879); yaw late amp 28 | 31.214 / 5.191 / 36.405 |
| `r0.75/y0.50/l1.0` (9 s-passer) | 100 | LF late osc 5; pitch overshoot 1 (0.7206); pitch-rate late osc 7 (worst 4); roll late amp 43 (worst 0.1047); sideslip late amp 8 (worst 0.1227); sideslip settling 8 (worst 4.125 s); yaw late amp 28 | 37.783 / 4.726 / 42.509 |
| `corners_0081` (best SL score) | **905** across 23 rule IDs | `envelope_load_factor_max` 140 (worst 16.49 g); `envelope_load_factor_min` 16 (−8.247 g); `envelope_pitch_rate_peak` 55 (86.53 dps); `handling_alpha_late_amplitude` 55; `handling_alpha_late_oscillation` 8; `handling_load_factor_late_amplitude` 75; `handling_load_factor_late_oscillation` 17; `handling_pitch_pull_load_overshoot` 60 (1.389); `handling_pitch_rate_late_amplitude` 70; `handling_pitch_rate_late_oscillation` 14; `handling_pitch_reversal_loaded_overshoot` 31 (3.522); `handling_reversal_elevator_reversals` 16 (13); `handling_reversal_settling` 16 (4.6 s); `handling_reversal_step_overshoot_g` 16 (7.517 g); `handling_reversal_step_overshoot_pct` 16 (62.89 %); `handling_roll_rate_late_amplitude` 51; `handling_roll_rate_settling` 8 (4.15 s); `handling_sideslip_late_amplitude` 8 (0.1509); `handling_sideslip_settling` 8 (4.117 s); `handling_slew_saturation` 13 (0.732); `handling_yaw_rate_late_amplitude` 35 (0.18); `nonregression_pitch_rate_peak` 156; `nonregression_sideslip_peak` 21 | 1138.366 / 10.396 / 1148.762 |
| `lhs_full_0781` (best LHS SL) | **279** across 10 rule IDs | `handling_load_factor_late_amplitude` 1 (0.1219 > 0.12 at `train@elevator_power_increased/train_transonic_pull_10p5km_m100`); pitch overshoot 1 (0.7065); `handling_reversal_elevator_reversals` 16 (worst 3 > 2); `handling_reversal_settling` 16 (4.6 s); roll late amp 36 (0.0964); sideslip late amp 8 (0.1051); yaw late amp 28 (0.1944); `nonregression_load_factor_retention` 32; `nonregression_loaded_pull_attainment_retention` 1; `nonregression_pitch_rate_peak` 140 | 82.025 / 6.590 / 88.615 |
| `lhs_full_0701` | 222 across 9 rule IDs | `envelope_load_factor_min` 16 (−4.09 g); LF late amp 1 (0.1226); pitch-rate late amp 8 (0.215 at `holdout_roll_pulse_lowq_11km_m088`); reversal settling 15; roll late amp 36; sideslip late amp 7; yaw late amp 28; nonregression load-factor retention 41; nonregression pitch-rate peak 70 | 76.754 / 5.837 / 82.591 |
| `lhs_full_0556` | 435 across 22 rule IDs | includes envelope LF max 12.88 g / min −5.49 g, reversal gates, saturation etc. | 257.659 / 4.529 / 262.188 |

Interpretation: every candidate that comes closest on the SL lateral gates needs extreme pitch
settings (`pitch_damping` 5.7–6 s, `pitch_integral` 1.1–1.5 /s, `pitch_tail_exponent` 0–0.85,
`pitch_proportional` 0.25) or maximum roll damping with minimum yaw damping + maximum lateral
exponent. Those extremes wreck the subsonic pitch reversals (sign flips/settling/overshoot), load
retention, pitch-rate peak, alpha/load late-window and aero envelope; the moderate lateral-only point
that passes at 9 s still fails roll late amplitude on the low-q/holdout yaw-doublet and roll-pulse
pulls, sideslip late amplitude/settling on the low-q doublet/pulses, pitch-rate late oscillation, and
retains the baseline-level 1 km M1.32 load late-ZC and low-q pitch-pull overshoot failures. There is
**no trade-off point** that clears the 5 s SL gates; pushing toward the SL gates only moves failure
to low-q/transonic/supersonic/holdout rules. This is stop-condition-2 wording: clearing high-q would
require weakening gates or editing the control law/SimCore (e.g. a lateral reference/trim
compensation or roll-attitude hold in the FBW law that removes the zero-reference slow drift), neither
of which is allowed.

## 7. Trace evidence (601 samples, 0–5 s at 120 Hz = 8.333 ms steps)

Trace CSVs are in this directory (`time=t`, altitude, TAS, load factor, pitch/roll/yaw rates,
sideslip, alpha, pitch/roll/yaw surfaces, stick inputs). `cand_corners0081_sl_m1176_kda080.csv` is the
worst-roll corner; `baseline_sl_m116.csv`, `baseline_1km_m125.csv` etc. give additional points.

Summary at SL Vmax `probe_sl_m1176` nominal (roll/yaw rates are in the tuner's `*_dps` units):

| t (s) | baseline roll / yaw rate (dps) | baseline beta (deg) | baseline alpha (deg) | baseline LF (g) | baseline TAS (m/s) | r0.90/y0.50/l1.0 roll / yaw rate | r0.90/y0.50/l1.0 beta | corners_0081 roll / yaw rate | corners_0081 beta |
|---:|---|---:|---:|---:|---:|---|---:|---|---:|
| 0 | 0.0000 / 0.0000 | 0.00000 | −1.253 | 0.056 | 400.5 | 0.0000 / 0.0000 | 0.00000 | 0.0000 / 0.0000 | 0.00000 |
| 1 | 0.0049 / −0.0071 | −0.00097 | 2.162 | 6.204 | 399.0 | 0.0043 / −0.0094 | −0.00069 | 0.0062 / −0.0229 | −0.00118 |
| 2 | 0.0131 / −0.0266 | −0.00281 | 3.272 | 7.904 | 394.6 | 0.0062 / −0.0290 | −0.00129 | 0.0108 / −0.0513 | −0.00221 |
| 3 | 0.0241 / −0.0495 | −0.00499 | 3.814 | 8.451 | 387.6 | 0.0105 / −0.0533 | −0.00226 | 0.0147 / −0.0772 | −0.00326 |
| 4 | 0.0357 / −0.0727 | −0.00717 | 4.220 | 8.605 | 378.7 | 0.0144 / −0.0779 | −0.00327 | 0.0188 / −0.1016 | −0.00434 |
| 5 | **0.0474 / −0.0945** | **−0.00920** | 4.645 | 8.632 | 368.3 | **0.0182 / −0.1012** | **−0.00431** | **0.0222 / −0.1228** | **−0.00548** |

- Baseline: roll rate starts at exactly +0.0000 and rises monotonically to +0.0474 (no turning
  point); yaw rate and sideslip are monotone in the same way. Roll surface stays within
  [−0.00010, 0]; yaw surface stays within [0, +0.00069]; `input_roll` = 1.5e-16, `input_yaw` = 3.1e-18.
  Late-window p2p (4–5 s) = 0.0118 / 0.0218 / 0.0020 dps/deg, full p2p = 0.0474 / 0.0945 / 0.0092;
  ratios 0.2352 / 0.2308 / 0.1015. Roll late zero crossings = 0, yaw = 0, beta = 0.
- Old B2 winner (`old_b2_winner_sl_m1176.csv`): same zero start, drift to roll 0.0511 / yaw −0.0914 /
  beta −0.01317 deg at 5 s; ratios 0.2595 / 0.2335 / 0.1481 — worse than baseline on roll and beta.
- `r0.90/y0.50/l1.0` (`cand_r090_y050_l100_sl_m1176.csv`): roll drift to 0.0182 (lower), yaw drift to
  −0.1012 (slightly worse), beta −0.00431; ratios 0.0766 / 0.2302 / 0.0519. Roll ratio improves to
  ~2× limit but yaw ratio stays ~2.9× limit; 1 km M1.25/M1.32 traces are also supplied.
- `corners_0081` (`cand_corners0081_sl_m1176.csv`): roll drift to 0.0222, yaw to −0.1228, beta
  −0.00548 → ratios 0.0691 / 0.1733 / 0.0572 at nominal (0.0809 / 0.1741 / 0.0575 worst corner);
  the extreme pitch settings also make it depart instantly at t = 0 (LF already 2.708 g, pitch rate
  3.367 dps) and fly a different pitch trajectory — which is why it fails the pitch/reversal/envelope
  gates above.
- Same qualitative traces at SL M1.16, M1.18, M1.25 (metrics table above): zero lateral start and
  monotone drift. At 1 km M1.25/M1.32 (same q ≈ 98/110 kPa) a trimmed pre-roll creates an initial
  lateral transient (baseline initial roll rate −0.5802 / −0.4673 dps), so full p2p is large and the
  late ratio is small; that is why the old winner fails there while baseline passes the lateral
  amplitudes, and why fixing 1 km with low yaw damping does not touch the SL drift.

## 8. Reproduction

From repo root, with Python 3.13 + PyYAML and the scratch `dumpmetrics`/`trace` tools already built
under `artifacts/b2r-tune/` (they reference the current `calibration/tools/AircraftTuner/bin/Release/net8.0`):

```text
cd artifacts/b2r-tune
python sl_diag.py                       # writes specs/sl_diag.tune.yaml
python run_sl_sampling.py corners       # 128 vertices -> dumps_sl/corners_*.json
python run_sl_sampling.py lhs_full      # 800 LHS -> dumps_sl/lhs_full_*.json (seed 7122026)
python stop_tables.py                   # stop_tables.out.txt + stop-evidence/sl_diag_samples.csv
# full extended suite dumps (highq_f1_lax, 187 conditions) for chosen candidates, original limits offline:
python -c "import grid,json; m=json.load(open('sl_samples.json')); grid.run_candidates('highq_f1_lax', {c:m[c] for c in ['corners_0081','lhs_full_0781']}, workers=4)"
python -c "import analyze as a, grid; base=a.load_dump('dumps/highq_f1_lax__baseline.json'); print(len(a.check(a.load_dump('dumps/highq_f1_lax__corners_0081.json'), a.orig_rules(), base)))"
# SL Vmax trace for any candidate (example baseline on the lax full suite):
dotnet trace/bin/Release/net8.0/trace.dll specs/highq_f1_lax.tune.yaml --scenario probe_sl_m1176 --out ../b2r-tune/stop-evidence/<name>.csv
```

`analyze.py` holds the offline original-36-rule checker, `spec_tools.py` the scratch-spec builder,
`grid.py` parallel full-suite runs, `trace/` the reflection-based telemetry dumper (read-only use of
the tuner's own `FlightSimulator`; it never edits or feeds the simulator). `dumps_sl/` has the 928
SL-only dumps, `dumps/` the full-suite dumps, `specs/` the scratch specs (`highq_f1_lax`,
`highq_f1_lax_dur`, `highq_f1_lax_ut`, `sl_diag`), `traces/` the older working traces. Timing for
the record: 128 corners ≈ 43 s and 800 LHS ≈ 250 s with 10 parallel `dumpmetrics` processes on this
16-logical-core host; these are wall-clock observations only, not tuner outputs.

## 9. Recommended disposition and next-decision options

1. **Report B2R_3 blocked by mandatory STOP-CONDITION-2** (not met): no legal seven-parameter point
   clears the original SL Vmax late-amplitude gates at the 5.0 s audit probe; closest sampled point
   is still **2.25×** over the binding normalised limit (roll 0.0822 vs 0.04, yaw 0.1800 vs 0.08),
   and every SL-improving region degrades low-q/holdout/pitch/reversal gates. Keep B2/B2R_1 evidence
   as committed history; do not promote gains; do not weaken thresholds; do not edit SimCore under
   B2R_3. The generic opt-in tuner extension (`gate_waivers` + `seed_candidates`, commit 30cdd9a) is
   an independent tool improvement and was not used to claim a tuning success.
2. **If the user wants the SL Vmax residual actually removed:** open a separate approved
   control-law/SimCore objective. The diagnostic points to the generic FBW lateral channel having no
   trim/attitude reference (only zero-reference rate damping), so the slow drift under high-q pull
   cannot be rejected by rate-damping gains within the authorised bounds. A lateral trim/roll-hold
   term or cross-feed/flight-control-law change would need SimCore/tuner review, asset/generator
   changes and full retuning/re-verification of all low-q gates; that is outside the B2R_3 scope.
3. **Re-scope with user approval, explicitly documented** (not recommended as a pass): treat SL
   Vmax full-stick pull lateral late amplitude as an advisory/known-residual outside tuning coverage
   (keeping baseline/old-winner findings disclosed), or define new SL-specific limits by user
   decision. This would still not make baseline or any candidate pass the original gates.
4. **Do not adopt the 9 s window** to manufacture a pass. It changes the high-q late-window meaning,
   baseline still fails roll, and the candidates that pass it fail low-q/holdout and 1 km M1.32 load
   late-ZC gates as listed above.
5. Even independently of the SL lateral residual, F1 regressions on the original suite need their
   own pitch-law resolution: baseline fails `handling_pitch_pull_load_overshoot` at the existing
   low-q kδe = 1.20 corner (0.7206 > 0.65) and `handling_load_factor_late_oscillation` at 1 km M1.32
   (ZC = 3 > 2). Those are recorded here for any future F1 tuning objective; they are not weakened.
