# B2R_3 amended-spec winner — interior margins and regularization disclosure

Status: B2R_3 report-only evidence (`train_feasible_holdout_passed_no_promotion`). No gain is promoted
here; no `SimCore/` or `configs/` file was edited. This note accompanies the five files written by
`AircraftTuner tune calibration/f16a_supersonic/f16a-supersonic.tune.yaml` in this directory.

## Approved amendment implemented

Moldarium `backlog_defer` event **1747** (user-approved, 2026-12-22) permits one targeted,
physically grounded bound: `handling_pitch_pull_load_overshoot` may be relaxed from `max: 0.65` to
`max: 0.70` **only** for the perturbed `elevator_power_increased_20pct` (+20% elevator control power)
corner of `train_lowq_aoa_pull_11km_m090`. The base rule keeps `max: 0.65`; the nominal run of that
scenario, all other pitch-pull scenarios, all other perturbations and all holdout conditions keep
0.65. Every other gate is unchanged, including reversal settling <= 2.0 s, reversal count <= 2 on
train and holdout, step overshoot <= 8% / 0.96 g, the excited high-q lateral ratios, the absolute
unexcited cross-axis ceilings on pure pitch_pull, and 1 km M1.32 load late zero crossings <= 2.
No SimCore/control-law/lateral attitude-hold change is involved.

The strict spec could not express a per-condition bound before, so `AircraftTuner` gained a generic,
exact-match `corner_overrides` rule field (model, strict parser/validation, `GateEngine`, report table);
see the changed source/test/doc files listed at the end.

## Final `AircraftTuner tune` result (F1 asset, amended spec)

- Command: `dotnet calibration/tools/AircraftTuner/bin/Release/net8.0/AircraftTuner.dll tune calibration/f16a_supersonic/f16a-supersonic.tune.yaml`
- Status: `train_feasible_holdout_passed_no_promotion`; `winner_validated=True`; winner recommended for
  separate review; **217/217 evaluated winner conditions pass, 0 failures** (29 train nominal +
  29 x 6 corners + 14 holdout = 217 conditions).
- Search: hybrid, budget 80/80 (12 screening = baseline + 8 declared interior seeds + 3 Halton points,
  then 68 shared-optimizer calls), restarts 2, tolerance 0.005, seed 20261222, spec `workers: 4`.
  Winner is candidate index 22 (optimizer), after starting from the best screening seed.
- Costs: **P = 16.533898718703373**, **R = 0.03213794885489756**, **P+R = 16.566036667558272**.
- **R/(P+R) = 0.0019399902040440485 = 0.194%** (0.19%).

### Winner parameters (physical values)

| Parameter | Frozen F1 authored/default | Winner | Change |
| --- | ---: | ---: | --- |
| `roll_damping_s` | 0.35 | **0.35** | unchanged (authored default) |
| `yaw_damping_s` | 1.20 | **1.50** | +0.30 |
| `pitch_damping_s` | 2.40 | **2.49** | +0.09 |
| `pitch_tail_exponent` | 1.0 | **1.0** | unchanged (authored reciprocal high-q tail) |
| `lateral_tail_exponent` | 0.0 | **0.0** | unchanged (authored default, bound min) |
| `pitch_proportional` | 0.07 | **0.0635** | -0.0065 |
| `pitch_integral` | 0.30 | **0.3155** | +0.0155 |

Because `pitch_tail_exponent` stays 1.0 and `lateral_tail_exponent` stays 0.0, the authored pitch and
lateral high-q schedules are unchanged; `GenericFbwAdapter.ValidatePitchScheduleShape` needs no
generalization for B2R_4. The reviewed gains to bake into the out-of-tree generator are the four
changed values above: `damping.yaw_s=1.50`, `damping.pitch_s=2.49`,
`load_factor.proportional_lin=0.0635`, `load_factor.integral_per_s=0.3155`.

## Regularization share disclosure (B2-era 1–5% band retired)

The B2-era tune-spec comment claimed the regularization weights placed the winner's `R/(P+R)` in a
"declared 1–5% band". On the F1 asset with the amended spec the actual winner share is **0.194%**,
below that old band (the weights would have to be ~5.15x larger to reach 1%). The 1–5% band belonged
to the old vI asset/default calibration and is **not** a B2R_3 criterion under user-approved amendment
event 1747; the B2R objective text requires report-only retuning on F1 and does not carry it. Rather
than inflate regularization weights post hoc to hit a retired band (which would change the objective
and require re-validating the search), the tune-spec comment is corrected and this note states the
actual share transparently. Regularization remains the quadratic anchoring tie-breaker described in
the harness design; B2R_4 re-anchors the authored defaults to the reviewed winner, at which point the
baseline vector has R = 0.

## Headline margins (full 217-condition amended-suite evaluation)

All values below are measured on the winner; tightest normalized slacks are from the full evaluator.

| Quantity | Winner value | Limit / comparison | Margin |
| --- | ---: | ---: | --- |
| **Low-q 11 km M0.90 `k_deltae+` pull overshoot** (`handling_pitch_pull_load_overshoot`, approved corner) | **0.6814911163** | max **0.70** | **0.0185088837** below (2.644% of the 0.70 limit) |
| **Non-target pitch_pull overshoot max** (all other train pulls/corners) | **0.5755047591** at `train@slew_increased_20pct/train_lowq_aoa_pull_11km_m090` | max **0.65** (unchanged) | **0.0744952409** below |
| Target scenario nominal pull overshoot | 0.5735809537 | max 0.65 | 0.076419 below |
| Target scenario `k_deltae-` pull overshoot | 0.4399299862 | max 0.65 | 0.210070 below |
| Target scenario other aileron/slew corners | max 0.5755047591 | max 0.65 | 0.074495 below |
| Holdout max pitch_pull overshoot | 0.4999945859 (`holdout_lowq_aoa_pull_13km_m092`) | max 0.65 | 0.150005 below |
| **Train reversal settling max** | **1.8500 s** at `train@elevator_power_increased_20pct/train_subsonic_reversal_3km_m084` | max **2.0 s** | **0.1500 s** below (7.50% of limit) |
| Train reversal settling (nominal 3 km) | 1.2750 s | max 2.0 s | 0.725 s below |
| Train reversal settling (`k_deltae-` 3 km) | 1.4667 s | max 2.0 s | 0.5333 s below |
| Train reversal settling (`k_deltae+` 1 km) | 1.1833 s | max 2.0 s | 0.8167 s below |
| Train reversal count max | 1 | max 2 | at most 1 of 2 allowed |
| Reversal step overshoot max | 4.2279% / 0.50533 g at `train@elevator_power_increased_20pct/train_subsonic_reversal_3km_m084` | max 8% / 0.96 g | 3.7721% / 0.45467 g below (47.2% / 47.4% of limit) |
| Reversal overshoot ratio max | 0.1234645 | max 0.25 | 0.126535 below |
| **Holdout reversal count max** | **1** on both `holdout_subsonic_reversal_1p5km_m085` and `holdout_subsonic_reversal_2km_m086` | max 2 | count 1 vs fail at 3 |
| **Holdout reversal settling max** | **1.366667 s** (`holdout_subsonic_reversal_1p5km_m085`); 2 km M0.86 = 1.35 s | max 2.0 s | 0.633333 s below |

### Interior position away from the cliffs

- **Train settling cliff (2.000 s):** the winner's worst train reversal settling is 1.85 s
  (`k_deltae+` 3 km corner), 0.15 s below the 2.0 s gate. It is on the rising branch, not at the
  boundary; nearby I variation changes it smoothly (e.g. at D2.49/P.0635: I=0.3155 -> 1.850 s;
  I=0.3170 -> 1.8917 s; I=0.3200 -> 1.925 s). The prior cliff-hugging F1 candidate sat at exactly
  2.000 s and is not the winner.
- **Holdout reversal `count 1 -> 3` flip:** holding D=2.49, P=0.0635, R=0.35, Y=1.5, T=1.0, the
  holdout maximum reversal count is **3 at I=0.30730** and **1 at I=0.30735**; the flip threshold
  lies in **(0.30730, 0.30735]**. The winner I=0.31550 is **0.00815–0.00820 above** the threshold
  (about 2.6% of I). In the other direction, holding P=0.0635 and I=0.3155, count stays 1 through
  D=2.530 and is 3 at D=2.535, so the winner D=2.49 is **0.040–0.045 below** the D flip. At fixed
  D/I, lowering P keeps count=1 down to P=0.058 (train settling fails below P≈0.0585 before any
  holdout count flip). Tail exponent is inert below 50 kPa; roll/yaw/lateral changes do not move the
  holdout reversal count into a flip (lead's 400-combination lateral test; our 702-point sweep).
- **Low-q `k_deltae+` overshoot vs 0.70:** winner 0.68149, 0.01851 below. Note this is not a
  zero-margin cliff: the approved ceiling was opened from 0.65 to 0.70; the winner sits 0.03149 above
  the old 0.65 value, which is precisely the approved target-corner relief, while every non-target
  pull remains below 0.57551.

### Other continuous gate margins (tightest first, full suite)

| Gate | Worst winner value | Limit | Relative slack |
| --- | ---: | ---: | ---: |
| `handling_pitch_pull_load_overshoot` (target corner) | 0.681491 | max 0.70 | 2.644% |
| `handling_loaded_pull_attains_target` | 1.142590 | min 1.08 | 5.795% |
| `handling_reversal_settling` | 1.8500 s | max 2.0 | 7.500% |
| `envelope_load_factor_max` | 9.48149 g | max 10.30 | 7.947% |
| `handling_load_factor_late_amplitude` | 0.10529 | max 0.12 | 12.26% |
| `envelope_roll_rate_peak` | 206.03 dps | max 240 | 14.15% |
| `envelope_load_factor_min` | -3.37882 g | min -4.00 | 15.53% |
| `handling_pitch_pull_sideslip_peak` | 0.50324 deg | max 0.60 | 16.13% |
| `handling_pitch_pull_roll_rate_peak` | 2.4794 dps | max 3.0 | 17.35% |
| `handling_pitch_rate_settling` | 4.8917 s | max 6.0 | 18.47% |
| `envelope_alpha_peak` | 21.796 deg | max 27.0 | 19.27% |
| `handling_pitch_pull_yaw_rate_peak` | 1.9664 dps | max 2.5 | 21.34% |
| `handling_roll_rate_settling` | 2.2083 s | max 3.0 | 26.39% |
| `handling_sideslip_settling` | 2.425 s | max 3.5 | 30.71% |
| `handling_slew_saturation` | 0.11667 | max 0.20 | 41.67% |

All 42 hard rules pass on all 217 winner conditions. `handling_load_factor_late_oscillation` at
1 km M1.32 is 0 late zero crossings for the winner (baseline had 3 in five conditions → waived
baseline residual only). Discrete integer zero-crossing gates: the winner's worst roll-rate late
zero-crossing count is 2 (in two opposite-stick corners; limit 2) and worst yaw-rate late
zero-crossing count is 2 (in yaw-doublet conditions; limit 2); all other late-ZC maxima are <=1.
These are integer equality passes at the authored `<=2` gate, not continuous cliffs, and are
reported here so the margin statement is explicit.

## Determinism and verification performed

- Final `tune` wrote the five files in this directory with spec default `workers: 4`.
- Independent `--workers 8` (`artifacts/b2r-tune/corner/tune_exp1/`) and `--workers 1`
  (`artifacts/b2r-tune/corner/tune_w1/`) runs both produced **byte-identical** `report.md`,
  `summary.json`, `scenarios.csv`, `trials.csv`, `sensitivity.csv` relative to the final workers=4
  output (all five SHA-256 match in both comparisons; e.g. report SHA-256 prefix `63B34257D58930FC`,
  summary `EE36710DF4F77CB4`).
- `AircraftTuner.Tests`: 120/120 passed (`B2RCornerOverrideTests` adds 9 tests for the new field).
- `dotnet format --verify-no-changes --no-restore` exit 0 for both `AircraftTuner.csproj` and
  `AircraftTuner.Tests.csproj`.
- No `SimCore/` or `configs/` edits; no generator/asset/pack edits in B2R_3 (B2R_4 is the lead's
  integration step).
- Independent margin scans: `artifacts/b2r-tune/revsearch/{gridF,gridG_full,gridH_full,gridI_full,
  winner_margins}.out.json` and `artifacts/b2r-tune/revsearch/FINDINGS.md` (pre-amendment stop
  frontier). `gridI_full` = 620 points (D 2.48–2.51 x P .063–.065 x I .306–.321, 0.0005 I step);
  `gridH_full` = 540 points (D 2.48–2.52 x P .062–.065 x I .304–.326, tail 1.0); `winner_margins`
  = 78 points for the I/P/D directional flip brackets above. `revscan` uses the real
  `TuningSession.EvaluatePhysical(includeHoldout:true)` and the same amended spec.

## Files changed in this slice

- `calibration/tools/AircraftTuner/Model/TuningSpec.cs` — optional `CornerOverrides` on gate rules
  plus `GateCornerOverride` record.
- `calibration/tools/AircraftTuner/Spec/TuningSpecParser.cs` — strict `corner_overrides` parsing and
  cross-reference validation (train scenario, declared perturbation, protocol membership, duplicate
  pairs, empty lists, replacement limits).
- `calibration/tools/AircraftTuner/Engine/GateEngine.cs` — exact `(scenario.Id, perturbationId)`
  match replaces base limits for that condition only; no wildcard/fallback.
- `calibration/tools/AircraftTuner/Engine/ReportWriter.cs` — declared-gates table prints base limits and
  each `corner override ...` exception.
- `calibration/tools/AircraftTuner/README.md`, `Docs/design/AIRCRAFT_TUNING_HARNESS.md`,
  `Docs/CALIBRATION_TOOLS.md` — schema/behavior documentation.
- `calibration/tools/AircraftTuner.Tests/B2RCornerOverrideTests.cs` — new tests (parser validation,
  exact scope vs nominal/other corners/other scenarios/holdout, report rendering, tracked spec only
  declares the approved override).
- `calibration/f16a_supersonic/f16a-supersonic.tune.yaml` — approved override on
  `handling_pitch_pull_load_overshoot`; regularization-band comment corrected; interior tail=1.0
  seeds and search budget 80/screen 12/workers 4.
- `calibration/f16a_supersonic/evidence/tuning/{report.md,summary.json,scenarios.csv,trials.csv,
  sensitivity.csv}` — regenerated by final tune.
- `calibration/f16a_supersonic/evidence/tuning/winner_margins.md` — this note.

## B2R_4 addendum (final asset)

The B2R_3 selection above is the historical F1-asset evidence for the gain vector that B2R_4 baked
into the out-of-tree generator (commit `c1c7aae`). On the final asset the baseline is that reviewed
winner (`f16a-supersonic-b2r4-tuned`: roll 0.35, yaw 1.50, pitch damping 2.49, tail 1.0, lateral
tail 0.0, proportional 0.0635, integral 0.3155), and `validate-spec` accepts it on every declared
rule with no waiver (P 16.533899, R 0, 217/217 conditions; target corner overshoot 0.681491 <= 0.70,
non-target max 0.575505 <= 0.65, train worst reversal settle 1.850 s <= 2.0 s, holdout reversal
count 1). The five `tuning/` report files and the known-bad matrix in this directory are now the
final-asset B2R_4 run: a subsequent report-only tune on the re-anchored asset returned winner index
33 (roll 0.36875, yaw 2.125, same pitch law) at P 15.260258, R 0.12625, total 15.386508,
R/(P+R) 0.820%, all 217/217 conditions passing and holdout passed. That refinement is report-only
and **not baked or promoted**; the asset bakes only the reviewed B2R_3 winner above. The margin
statements in this note for that baked winner remain as recorded on the F1 asset and were
reconfirmed by `validate-spec` and the baseline rows of the final run. The old B2 vI narrative and
known-bad matrix were replaced in B2R_4; `evidence/README.md` is the current final-asset record.

Authorization clarification (B2R_5 review, 2026-12-22): the pure-`pitch_pull` absolute ceilings
implemented for B2R_3 are peaks roll 3.0 dps / yaw 2.5 dps / sideslip 0.60 deg and late p2p
0.25/0.25/0.10. The user confirmed these values during independent review and they are recorded
as Moldarium clarification event **1753**. Event 1744's initial text listed tighter peaks
1.0/1.0/0.25, but a max-damping probe (roll 0.90/yaw 3.00 s) still leaves pure-pull train peaks
at roll 0.77 dps, yaw 1.403 dps and sideslip 0.565 deg (holdout 13 km pull: 0.942/1.310/0.601),
with yaw and sideslip above 1.0/1.0/0.25; the
user-confirmed 3.0/2.5/0.60 values are the approved scope and no excited-axis ratio or
longitudinal gate changed with that clarification. The excited-protocol 0.04/0.08/0.08 ratios and
all longitudinal gates in this note are unchanged.
