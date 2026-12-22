# B2R tuning and out-of-tree final asset handoff

Status: current

- Core B2R_3 winner commit: `c1c7aae49a48d4e9213751e7984dc8bea1c7c54d`.
- Core B2R_4 asset/evidence commit: `0c435c50dd8b2714ecc2f149a95f5bd475df1fb6`.
- Authorization-clarification docs commit: `f5f1bd1744f5e28c70cb02dcdb6b203ba787d8c9`.
- Known-bad/evidence correction commit: `0bcd69f88a950dfababbe5b4608cfaeee7418827`.
- Independent review report: [review-b2r-0c435c50.md](review-b2r-0c435c50.md) (fresh non-author reviewer `b2r-reviewer`; verdict **APPROVED** on `c1c7aae`/`0c435c50` as clarified/corrected by `f5f1bd1` and `0bcd69f8`; no blocking, High or Medium finding remains open).
- Reviewed final handoff/content delta after `0bcd69f8`: this handoff and the review report only; calibration README "this commit" wording corrected.

This closes the B2 revision and the approved B2R_1-B2R_5 progression for the derived out-of-tree
F-16A-class supersonic asset. No `SimCore/` or `configs/` file was edited and no gain was promoted.

## Outcome

- **B2R_1/B2R_2** (`d0e509f`, `3f8fd91`, `14b02a4`, `bdaaef0`): F1 propulsion recalibration and
  ten-gate static envelope acceptance; final envelope report on the tuned asset is 10/10 PASS.
- **B2R_3** (`c1c7aae`, report-only on the F1 propulsion asset): the original high-q stop was
  superseded by the user-approved absolute cross-axis ceiling amendment. Under the approved scope
  the deterministic 80-evaluation hybrid search returned a clean interior winner at index 22:
  `roll_damping_s=0.35` (authored), `yaw_damping_s=1.50`, `pitch_damping_s=2.49`,
  `pitch_tail_exponent=1.0` (authored reciprocal 50/300 kPa tail), `lateral_tail_exponent=0.0`
  (authored two-knot hold), `pitch_proportional=0.0635`, `pitch_integral=0.3155`. On the F1 asset
  it had P = 16.533898718703373, R = 0.03213794885489756, total = 16.566036667558272,
  R/(P+R) = 0.194%; all 217/217 conditions passed with `train_feasible_holdout_passed_no_promotion`.
  The F1 report-only evidence is preserved in Git at `c1c7aae`; the selection record, frontier,
  margins, brackets and retired-band disclosure are in `calibration/f16a_supersonic/evidence/tuning/winner_margins.md`.
- **B2R_4** (`0c435c50`): the reviewed B2R_3 winner gains were baked into the out-of-tree generator
  only: yaw damping 1.20 -> 1.50 s, pitch damping 2.40 -> 2.49 s, load-factor proportional
  0.07 -> 0.0635, integral 0.30 -> 0.3155 /s. Roll 0.35 s, pitch tail exponent 1.0 and lateral tail
  exponent 0.0 were already authored defaults; both gain schedules are unchanged. The asset,
  pack and envelope report were regenerated, the tune spec was re-anchored to the tuned asset as
  baseline `f16a-supersonic-b2r4-tuned` with **no gate waivers**, and tuning evidence/known-bad
  matrix/docs/tests were refreshed. `configs/` remains byte-identical
  (`config-set-hash=0x9e3ec49cd3871533`).
- **B2R_5**: full verification and independent review recorded below. The final `tune` on the
  re-anchored asset reports status `train_feasible_holdout_passed_no_promotion`; its report-only
  winner index 33 (roll 0.36875, yaw 2.125, same pitch gains) is a further refinement that is
  **not baked or promoted** - the baked asset contains only the reviewed B2R_3 winner.

## Approved scope and authorization record

- **Event 1744 scope amendment** (user-approved): on pure longitudinal `pitch_pull` scenarios only,
  the unexcited roll/yaw/sideslip late-amplitude ratios were replaced by strict absolute physical
  cross-coupling ceilings; the unmodified 0.04 roll / 0.08 yaw / 0.08 sideslip late-amplitude ratios
  remain on all excited lateral protocols (`roll_pulse`, `opposite_stick_reversal`, `yaw_doublet`,
  `loaded_rolling_pull`), all longitudinal gates remain except the event-1747 bound below, and no
  `SimCore/` edit or lateral attitude-hold loop is authorized.
- **Event 1753 clarification** (user-confirmed during B2R_5 review, interactive question
  `b2r_abs_ceiling_approval`): the implemented absolute pure-pull ceilings are **peak roll
  3.0 dps, yaw 2.5 dps, sideslip 0.60 deg; absolute late-window peak-to-peak <= 0.25 dps roll,
  <= 0.25 dps yaw, <= 0.10 deg sideslip** over the same 5 s data window. The original event-1744
  text printed tighter proposed peaks 1.0/1.0/0.25; those are superseded. A max roll/yaw damping
  probe (0.90/3.00 s at the tuned pitch law) still leaves pure-pull train peaks at roll 0.77 dps,
  yaw 1.403 dps and sideslip 0.565 deg (holdout 13 km pull: 0.942/1.310/0.601), with yaw and
  sideslip above the original 1.0/1.0/0.25; the user confirmed the approved implemented values are
  3.0/2.5/0.60 with late p2p 0.25/0.25/0.10. The stored event-1744 text was not edited; event 1753
  and the corrected spec/docs comments are the traceable clarification. No gate value changed.
- **Event 1747 targeted corner bound** (user-approved): `handling_pitch_pull_load_overshoot` is
  relaxed from max 0.65 to max **0.70 only** for
  `train_lowq_aoa_pull_11km_m090 @ elevator_power_increased_20pct`. Nominal runs, every other
  scenario/corner and all holdout conditions keep 0.65; every other rule is unchanged. The generic
  strict `corner_overrides` field models, validates and reports this exact match (no wildcard or
  fallback). The baked baseline target corner is 0.681491 <= 0.70 (it exceeds old 0.65 by
  0.031491 and passes only under the approved override); every non-target `pitch_pull` overshoot
  is <= 0.575505 <= 0.65. `target_corner_over_070` (0.702232 > 0.70) and
  `base_non_target_over_065` (0.7497 at the target, 0.6505 at the same scenario's slew-increased
  corner) show both limits are enforced.
- **Retired regularization band**: the B2-era "R/(P+R) in 1-5%" target was explicitly retired and
  is not a B2R_4/B2R_5 criterion. Actual shares are 0.194% for the B2R_3 winner on F1 and 0.820%
  for the final report-only refinement; both are disclosed in `winner_margins.md` and the spec.
  Regularization remains an anchoring tie-breaker.
- **No gain promotion**: all changed gains live only in the out-of-tree generator/generated asset.
  Any promotion into `configs/` needs a separate approved objective, reviewed diff, independent
  review and user verification.

## Final identities (B2R_4 asset)

| Item | Final value |
| --- | --- |
| Generated YAML | `calibration/f16a_supersonic/generated/f16a_supersonic.yaml`, 74,901 bytes, SHA-256 `82a6fb07af7eb41131b8e4f3b096663b229d65f4b55c77fff0714c8848424e4d` |
| Baked airframe pack | `ba060206657b120a60ddb7132a1e41d5824114012c472fe38a1dd36f10d37555` |
| Atmosphere pack | `9a805b4b2ac760697a8f6f1d212c1020402dc23b4f91b05a42fac1d130837824` |
| Out-of-tree two-pack config set | `0xc4d3d55151847384` |
| Envelope report | 10/10 gates PASS, byte-identical rerun, SHA-256 `1bbc5e41809bdea9349c7f0fe6179a7491e4b1062a40241dda554f3c399375fb` |
| Production `configs/` | untouched, `0x9e3ec49cd3871533`, `verify-configs` exit 0 |
| Tune baseline | `f16a-supersonic-b2r4-tuned`; 29 train + 14 holdout; 42 hard rules; 22 soft terms; no waivers |

Superseded identities for provenance: F1 asset YAML `be8fc572...` (74,803 bytes), pack
`ea4b9f8b...`, two-pack hash `0xabb752e25aeeb6b8`, report `e98275f2...`; old B2 vI YAML
`2c8dbd25...`, pack `1a19fefe...`, two-pack hash `0x117f1ecb0979ce3b`.

## Tuning and known-bad evidence

- `validate-spec` exits 0: raw assets baked and loaded, frozen hashes matched, default candidate
  equals authored control, baseline accepted by every declared train/corner/holdout rule. Baseline
  cost P = 16.533898718703373, R = 0, total = 16.533898718703373; baseline 217/217 conditions pass.
- Deterministic final `tune` (80/80 evaluations: baseline + 8 interior seeds + 3 Halton screening
  points, then 68 shared-optimizer calls) reports `train_feasible_holdout_passed_no_promotion`.
  Winner index 33 (optimizer): roll 0.36875, yaw 2.125, pitch damping 2.49, pitch tail 1.0,
  lateral tail 0, proportional 0.0635, integral 0.3155; P = 15.260257975295348, R = 0.12625,
  total = 15.386507975295348, R/(P+R) = 0.820%; all 217/217 conditions pass and holdout passes.
  This is report-only and not baked. Baked baseline and report-only winner worst values:
  target-corner overshoot 0.681491/0.681450 (limit 0.70), non-target `pitch_pull` overshoot
  0.575505/0.575468 (limit 0.65), train worst reversal settle 1.850/1.850 s (limit 2.0),
  holdout reversal count 1/1, worst envelope roll peak 206.03/196.58 dps (limit 240),
  worst load late amplitude 0.10529/0.10529 (limit 0.12), max roll/yaw late zero crossings
  2/2 and 1/1 (limit 2).
- Determinism: final tuning reports from `--workers 4`, `--workers 8` and `--workers 1` are
  byte-identical, and a repeat after the comment-only clarifications matches: `report.md`
  `d55b536d43edbba75c834ac87e25d90d332c130ba117ca51aaa69b1da40b3812`, `summary.json`
  `2cb2205d7bd05444e7453266acc395a53e53cd6ecb58848d8dec51cb43ee93b6`, `scenarios.csv`
  `e6aa17d78e0c8d0a6020b55f72d2d7190641a8cc81d6c2ebb9e7f01b72c5af44`, `trials.csv`
  `2698a02a440c57b958d02def39b82b4f5a33ecb89a5490e160d3af80628bde80`, `sensitivity.csv`
  `a308c66d1f136416025323c38bc165a1b06c9750614e7f7246783e1bc4b85a95`.
- Generator: two reruns produce the same 74,901-byte YAML / SHA-256; `bake-identity` reports the
  same YAML, pack and atmosphere hashes; a fresh out-of-tree bake gives pack `ba060206...`; fresh
  envelope run gives 10/10 PASS and byte-identical report `1bbc5e41...`.
- Known-bad matrix (`calibration/f16a_supersonic/evidence/known_bad_gate_matrix.csv`): 25
  candidates evaluated through the real `eval --set` path with raw stdout under `evidence/known_bad/`;
  **20 rejected, 5 pass every rule** (baked baseline plus four non-brittle alternatives, not
  promoted). The old B2 vI winner is rejected longitudinally on the F1 asset: target-corner
  overshoot 0.720512 > 0.70 and load late zero crossings 3 > 2 at 1 km M1.32 on the nominal case
  plus the four aileron/slew corners (6 conditions total); old B2 lateral gains alone pass on the
  new pitch law. The approved 0.70 bound and unchanged base 0.65 are probed as above. Brittle
  lateral/high-q candidates fail envelope roll peak, high-q peak/oscillation non-regression and
  absolute cross-axis ceilings, and the retained excited ratios still reject brittle candidates
  on excited protocols. Four `worst_*` matrix columns (alpha late zero crossings, alpha late
  amplitude ratio, surface saturation fraction, slew saturation fraction) are blank by design:
  `eval` key-metrics stdout does not emit them; raw `failure:` lines retain exact values when the
  rule fails, and baseline/winner values are in `tuning/scenarios.csv`. An earlier version
  defaulted those blanks to zero and was corrected during B2R_5 review (commit `0bcd69f8`).
- The `evidence/stop_highq/` traces and `B2R_HIGH_Q_LATERAL_STOP.md` remain as historical
  provenance, marked superseded; they do not describe the current state.

## B2R_5 verification checklist (lead + independent reviewer)

All commands ran from the repository root on 2026-12-22; logs are under `artifacts/b2r-verify/`
(gitignored scratch, not deliverables). The reviewer independently reproduced the core hashes,
tuning determinism, margins, raw known-bad parsing, test suites and format checks; its report is
`Docs/Handoffs/review-b2r-0c435c50.md`.

| Check | Result |
| --- | --- |
| `dotnet format --verify-no-changes --no-restore` (root), and format on AircraftTuner, AircraftTuner.Tests, RadarFitter.Tests projects | exit 0 on all four |
| `dotnet build -c Release` | exit 0, 0 warnings / 0 errors |
| Full `SimTests` normal Release (stable run) | 1416 total, 1412 passed, 0 failed, 4 skipped (skips are local reference-CSV tests requiring `SKYDWELL_REFERENCE_ROOT`) |
| B2FighterContractTests | 4/4 pass under normal and under `SimInvariants=true`: loads with dual-regime/thermal coupling; warmed ticks allocate 0 B / 0 Gen-0 in single-body and multi-body worlds; twin-world hash identity + CloneForScratch isolation; schema-19 single-body and schema-20 multi-body snapshot round-trips preserve state hash and dynamics |
| EnvelopeAcceptanceTests | 59/59 pass |
| AircraftTuner.Tests | 120/120 pass (including `B2RCornerOverrideTests`; ControlPowerPerturbationTests/F16aSupersonicTests refreshed to the tuned authored defaults) |
| RadarFitter.Tests | 46/46 pass |
| `SimInvariants=true` clean build (`-p:SimInvariants=true --no-incremental`) and full suite | build exit 0; first run after fresh build had 1 known allocation-gate flake (Phase4BEoIr 232 B; 1422 total, 1417 passed, 1 failed, 4 skipped); immediate reruns on the same binaries were **1422 total, 1418 passed, 0 failed, 4 skipped** (both reruns green); the six extra SIM_INVARIANTS-only tests all pass |
| Allocation-gate flakes (normal and invariants) | The reviewer's own clean `SimInvariants=true` first full run also failed the known Apg66 zero-warm-allocation test (9432 B). The lead's first full normal run after a fresh `--no-incremental` build failed the same Apg66 test (9432 B; 1416 total, 1411 pass, 1 fail, 4 skip); immediate rerun on same binaries was 1412 pass, 0 fail. The lead's first invariants run after a fresh invariants build failed a different zero-allocation test, Phase4BEoIr (232 B; 1422 total, 1417 pass, 1 fail, 4 skip); both immediate reruns without rebuild were 1422 / 1418 pass / 0 fail / 4 skip. Isolated Apg66 under invariants and normal: 8/8 each; Phase4BEoIr filtered normal: 19/19. This is the pre-existing documented intermittent zero-allocation flake (`Docs/Handoffs/ALLOCATION_GATE_FLAKE.md`); `SimCore/`, `Apg66ConfigTests.cs` and `Phase4BEoIrAssetTests.cs` are unchanged since `9d04c53` and zero B2R edits touch them. It is recorded as an environmental/pre-existing limitation, not claimed as a clean first-run result. |
| `dotnet run --project SimCli -c Release -- verify-configs configs/` | exit 0, `config-set-hash=0x9e3ec49cd3871533` unchanged |
| Generator / bake / envelope / tune determinism | byte-identical as listed above |
| Independent non-author review | report `Docs/Handoffs/review-b2r-0c435c50.md`; verdict **APPROVED**; findings B2R-01..B2R-08 resolved or dispositioned; no code/gate/asset defect found |

## Independent review findings and disposition

The reviewer's report uses IDs **B2R-01..B2R-08**. Mapping from the lead's interim labels used
during review: R-01 (target overshoot wording) -> **B2R-02**; R-02 (attainment precision) ->
**B2R-03**; R-03 (known-bad highlights) -> **B2R-04**; R-04 (matrix blank columns) -> **B2R-05**;
R-05 (`superseded_by` / final handoff) -> **B2R-08**. **B2R-01** (authorization discrepancy),
**B2R-06** (max-damping train/holdout wording) and **B2R-07** (pre-existing allocation flake) were
raised separately by the reviewer. Findings B2R-01..B2R-07 are resolved or dispositioned; B2R-08
is the administrative final commit and is closed by this commit.

- **B2R-01 — authorization discrepancy (resolved)**: reviewer found event-1744 text showed proposed peaks
  1.0/1.0/0.25 while the spec implemented 3.0/2.5/0.60. Lead escalated to the user with the
  discrepancy and max-damping probe data; the user explicitly confirmed 3.0/2.5/0.60 and late
  0.25/0.25/0.10 as approved scope. Recorded as event 1753; docs/spec comments corrected in
  `f5f1bd1`; reviewer rechecked and closed the finding. Caveat retained: the stored event-1744
  text still shows the initial tighter numbers; event 1753 is agent-authored and records the
  interactive user answer.
- **B2R-02 — target overshoot wording (resolved)**: evidence README now says 0.681491 exceeds old
  0.65 by +0.031491 and passes only under approved 0.70.
- **B2R-03 — loaded-pull attainment precision (resolved)**: value corrected to 1.142590 (5.795%
  slack unchanged).
- **B2R-04 — known-bad highlights (resolved)**: corrected against raw logs/matrix (old-winner
  condition breakdown, high-proportional/high-integral worst values at corners, high-pitch-low and
  sluggish load late amplitudes and first-failure conditions, overall vs nominal roll peaks,
  high-yaw only on loaded pulls, no false oscillation claims for pio_flat_tail/low_pitch_damping_only).
- **B2R-05 — matrix blank columns (resolved)**: four matrix columns that defaulted to 0.0 despite not being emitted by
  `eval` are now blank, with an evidence README note and exact failing values preserved in raw
  `failure:` lines; `0bcd69f8`.
- **B2R-06 — max-damping feasibility wording (resolved)**: docs now distinguish pure-pull train
  peaks (roll 0.77 dps / yaw 1.403 dps / sideslip 0.565 deg) from holdout 13 km pull peaks
  (0.942 / 1.310 / 0.601), and note that the max-damping probe's holdout sideslip 0.601 exceeds
  0.60 at that probe only; the baked baseline (0.50324) and report-only refinement (0.54307) pass
  with margin. The stored event-1753 text keeps the train/holdout combined wording; the
  conclusion (yaw and sideslip exceed the initial 1.0/1.0/0.25) is unchanged.
- **B2R-07 — intermittent allocation-gate flakes (dispositioned)**: documented in
  `Docs/Handoffs/ALLOCATION_GATE_FLAKE.md`; both the reviewer's and lead's fresh-build failures
  (Apg66 9432 B; Phase4BEoIr 232 B) plus the green immediate reruns (normal 1416/1412/0/4;
  invariants 1422/1418/0/4 twice) are recorded in the checklist above. `SimCore/` and both tests
  are unchanged since `9d04c53`; this is pre-existing and not claimed as a clean first run.
- **B2R-08 — final administrative commit (closed by this commit)**: adds this handoff and the
  reviewer report, corrects the `(this commit)` -> `(commit 0c435c50)` wording in the calibration
  README, and resolves `B2R_HIGH_Q_LATERAL_STOP.md`'s `superseded_by` target. No reviewed code,
  asset, gate, tuning report or known-bad evidence changes in this commit.

## Limits and residual findings

1. Generic 9 g/-3 g FBW only; not a measured F-16 FLCS/CAT I law. Aerodynamic, propulsion and
   thermal curves remain engineering estimates calibrated to the approved ranges (see
   `SOURCES.md`); static envelope gates are bare-airframe ISA at pinned mass and tuning gates are
   test-side offline 6-DOF limits, not MIL-STD, structural, G-LOC or operational clearance.
2. Pure `pitch_pull` lateral motion is gated by approved absolute ceilings, not dimensionless
   ratios; excited lateral protocols keep the unmodified 0.04/0.08/0.08 late-amplitude ratios at
   the 5 s window. No in-bounds candidate sampled in the B2R margin scan failed the new high-q
   excited ratio gates at SL Vmax (the full amplitude is large and roll/yaw decay fast); high-q
   brittle candidates are instead rejected by envelope/non-regression/oscillation/absolute
   cross-axis rules, while the retained excited protocols reject low-yaw/low-roll candidates on
   the ratios. This is disclosed coverage, not a waived gate.
3. The baked baseline sits in an interior but finite basin: holdout reversal count jumps 1 -> 3
   between I 0.30730/0.30735 and between D 2.530/2.535 at fixed other gains; winner I = 0.3155
   and D = 2.49 are 0.00815-0.00820 and 0.040-0.045 inside respectively. Train worst reversal
   settle is 1.850 s vs 2.000 s. Full-reversal +9 g gates cover only the untrimmed low-altitude
   high-q subsonic subset; no transonic/supersonic full-reversal overshoot/settling claim is made.
4. Regularization share is 0.194% (B2R_3 winner) / 0.820% (final report-only refinement), below the
   retired old 1-5% band; it is disclosed, not a criterion.
5. The final report-only refinement (roll 0.36875, yaw 2.125) passes all gates with lower P and
   better roll/yaw margins, but is not baked or promoted; baking it would require a new review.
6. Audit-harness caveats from higher-ups remain understood: 5 Halton bases for 7D screening, an
   `+inf` infeasible penalty, a shared fixed budget, duplicate baseline/candidate evaluation, and
   adapter reciprocal-tail baseline validation. B2R worked around seed/budget through the
   approved `seed_candidates` and 80-evaluation budget and the winner keeps authored
   `pitch_tail_exponent=1.0`, so adapter baseline validation needs no generalization; these are
   disclosed rather than silently treated as complete coverage.
7. The known-bad matrix is a reasoned 25-candidate probe set, not an exhaustive grid; three
   in-bounds single-parameter alternatives (`flat_pitch_tail`, `over_steep_pitch_tail`,
   `high_roll_damping`) pass all rules and are reported as dominated, not promoted.
8. Zero-allocation first-run-after-fresh-build flakes are pre-existing and documented in
   `Docs/Handoffs/ALLOCATION_GATE_FLAKE.md`; stable reruns are green as recorded above.
9. User verification of the objective and batch completion are separate from the independent
   reviewer sign-off; promotion, `ConfigSetHash` and EO/IR seed consequences remain outside this
   work.
