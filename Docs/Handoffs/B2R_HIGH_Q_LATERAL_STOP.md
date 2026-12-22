# B2 revision — B2R_3 high-q lateral stop report

Status: superseded
superseded_by: "Docs/Handoffs/B2R_TUNING_AND_ASSET_FINALIZATION.md"

Superseded by the user-approved scope amendment (Moldarium event 1744: strict absolute physical
ceilings for pure `pitch_pull` lateral gates, unmodified ratios on excited lateral protocols) and
the completed B2R_3 retune (`c1c7aae`) / B2R_4 out-of-tree asset finalization. This report is kept
for provenance of the original mandatory stop condition 2 and its traces; the statements below
describe the state before that amendment, when B2R_3 was blocked and B2R_4/B2R_5 had not started.

## Outcome

B2R_1 (F1 propulsion recalibration) and B2R_2 (10-gate envelope acceptance) are implemented, tested and committed. **B2R_3 high-q retuning did not produce a feasible winner and is blocked, not met.** With the existing seven generic-FBW tunables, no legal parameter point sampled clears the original roll/yaw/sideslip late-amplitude gates at the audit's trimmed full-stick sea-level top-speed pull (5.0 s window). Every candidate that comes closest on those gates fails many other original gates (subsonic reversals, low-q/holdout late-window handling, envelope, non-regression). Clearing high-q would require a control-law/SimCore change (for example a lateral trim/roll-hold or cross-feed term) or weakening/redefining the gates; both are outside the approved objective. No gate was weakened, no tunable bound was expanded, no control-law or SimCore edit was made, no gain was promoted, and the F1 asset keeps its authored generic-FBW defaults. Full tables, methods and trace interpretation: [STOP_EVIDENCE.md](../../calibration/f16a_supersonic/evidence/stop_highq/STOP_EVIDENCE.md).

## Committed work and current disposition

| Commit | Scope | Status |
|---|---|---|
| `d0e509f` | B2R_1 F1 propulsion recalibration, regenerated asset, SOURCES update. | Complete; 10/10 envelope gates pass. |
| `3f8fd91` | SOURCES caveat/accuracy corrections after F1 analyst review. | Complete. |
| `14b02a4` | B2R_2 10-gate envelope runner/tests/spec/report and F3 cleanup. | Complete; 59/59 EnvelopeAcceptanceTests, 10/10 gates. |
| `30cdd9a` | Generic opt-in `baseline.gate_waivers` and `search.seed_candidates` support in AircraftTuner, with tests/docs. | Committed support tooling only; 111/111 AircraftTuner.Tests. It was not used to claim a retune success and does not weaken candidate gating. |
| this stop commit | B2R_3 stop report, durable stop traces/evidence, honest README/evidence status and F4 wording correction. | B2R_3 blocked; B2R_4/B2R_5 not started. |

The tuning spec `f16a-supersonic.tune.yaml` and its `evidence/tuning/` reports remain the predecessor B2 vI evidence on the old asset; the temporary B2R_3 baseline re-anchor was reverted. The F1 asset has no tuned winner.

## F1 baseline residual on the high-q suite

The high-q suite extends the real 131-condition spec with eight trimmed full-stick pulls: 1 km M1.25 and M1.32 (overspeed robustness probes, q ≈ 98 and 110 kPa) and 0 km M1.16, M1.1764, M1.18 and M1.25 (SL Vmax family, q ≈ 95–111 kPa), each nominal and at all six ±20% corners. Gate bounds were opened only in scratch so the evaluator could run the F1 baseline; the original 36 rule limits were re-applied offline.

| Condition (5.0 s trimmed full-stick pull) | F1 baseline nominal | Worst over 7 conditions | Original limits | Result |
|---|---:|---:|---|---|
| SL M1.1764 roll late amplitude | 0.2352 | 0.2461 | ≤ 0.04 | FAIL 7/7 |
| SL M1.1764 yaw late amplitude | 0.2308 | 0.2426 | ≤ 0.08 | FAIL 7/7 |
| SL M1.1764 sideslip late amplitude | 0.1015 | 0.1024 | ≤ 0.08 | FAIL 7/7 |
| 1 km M1.25 roll/yaw/sideslip | 0.0157 / 0.0473 / 0.0232 | — | 0.04 / 0.08 / 0.08 | PASS (all 7) |
| 1 km M1.32 roll/yaw/sideslip | 0.0173 / 0.0500 / 0.0272 | — | 0.04 / 0.08 / 0.08 | PASS (all 7) |
| 1 km M1.32 load late zero crossings | 3 | 3 | ≤ 2 | FAIL in 5/7 conditions |
| `train@elevator_power_increased_20pct/train_lowq_aoa_pull_11km_m090` load overshoot ratio | 0.7206 | — | ≤ 0.65 | FAIL (existing original suite) |

Baseline also fails roll/yaw/sideslip late amplitude at SL M1.16, M1.18 and M1.25 in all seven conditions. The predecessor B2 winner (`roll_damping_s=0.5375`, `yaw_damping_s=1.95`) is worse on SL Vmax (0.2595 / 0.2335 / 0.1481) and fails all three lateral late-amplitude gates at 1 km M1.25 and M1.32 where the F1 baseline passes; it was not carried forward.

## No legal tunable point clears the sea-level gates

The SL diagnostic used the audit probe convention: `pitch_pull`, trimmed, full stick pitch +1.0, throttle 1.0, settle 0.4 s, **duration 5.0 s**, 9300 kg, F1 pack `ea4b9f8b…` / atmosphere `9a805b4b…`. It covers four SL pulls (0 km M1.16, M1.1764 = F1 SL Vmax, M1.18, M1.25) × seven conditions each, with `score = max` over the 28 conditions of `{roll/0.04, yaw/0.08, beta/0.08}`; pass requires `score ≤ 1`.

| Search design (all inside the real spec bounds, deterministic seeds) | Legal points | Pass all three SL limits in all seven conditions | Best min score |
|---|---:|---:|---:|
| Exhaustive 2^7 bound vertices | 128 | 0 / 128 | 2.2499 (`corners_0081`) |
| Latin hypercube over the full 7-D box, seed 7122026 | 800 | 0 / 800 | 2.4303 (`lhs_full_0781`) |
| Directed sweeps: one-at-a-time lateral (25), roll×yaw grid (89), one-at-a-time pitch (29), 3-D roll×yaw×lateral grid (120) | 263 | 0 / 263 | no SL pass; SL Vmax minima roll 0.0886, yaw 0.2346, beta 0.0504 occur at different candidates |
| **Total sampled legal points** | **1,191** | **0** | **2.2499** |

Bounds: roll damping 0.15–0.90 s, yaw damping 0.50–3.00 s, pitch damping 0.80–6.00 s, pitch tail 0–1.20, lateral tail 0–1.00, pitch proportional 0.02–0.25, pitch integral 0.05–1.50 /s. `lhs_focus` (512) and a 2,592-point pitch factorial were planned but not run; sampling was capped after the 800-point LHS. The lead's independent SL-only sample was also stopped early after roughly 80 points and is not counted in the 1,191; it found the same floor (best normalized violation about 2.18× near the `corners_0081` corner).

- **Best overall `corners_0081`**: roll_damping 0.90, yaw_damping 0.50, pitch_damping 0.80, pitch_tail 0.0, lateral_tail 1.0, pitch_proportional 0.02, pitch_integral 1.50 → score **2.2499**. Worst roll 0.0822 (2.056× limit, SL M1.25 kδa 0.80); worst yaw 0.1800 (2.250× limit, SL M1.25 kδe 0.80); worst beta 0.0601 (0.751×, passes). On SL Vmax M1.1764 alone: roll 0.0691 nominal / 0.0809 worst (2.023×), yaw 0.1733 / 0.1741 (2.176×), beta 0.0572 / 0.0575.
- **Best LHS `lhs_full_0781`**: score **2.4303**, roll worst 0.0964, yaw worst 0.1944, beta worst 0.0632; fails roll and yaw in all seven conditions of all four SL pulls.
- **Moderate `r0.90/y0.50/l1.0`** (pitch defaults): score 3.066; SL Vmax roll 0.0766 nominal / 0.0886 worst, yaw 0.2302 / 0.2418, beta 0.0519 / 0.0521 — roll and yaw still fail 7/7.
- Across all 928 SL-diagnostic points, only 8 candidate/scenario pairs pass all three limits at a single one of their seven conditions (all at one SL M1.25 kδe=0.80 corner); **none passes all seven conditions of any SL scenario**, and none passes all four SL pulls. Roll and yaw are anti-correlated: the best-roll vertices have yaw up to 0.38, the best-yaw vertices have roll up to 0.61.

## Why the existing tunables cannot remove the residual

The SL Vmax lateral response is a slow monotone drift, not a damped limit cycle. At SL Vmax nominal the F1 baseline starts at exactly zero roll/yaw/beta and drifts by 5 s to roll rate +0.0474 dps, yaw rate −0.0945 dps and sideslip −0.0092 deg, while roll/yaw stick inputs stay at ~1e-16 and the roll/yaw surfaces move only ~1e-4/+7e-4 normalized. Because the full peak-to-peak is the drift itself, the late-window ratio measures how much of that slow build-up falls in 4–5 s (baseline 0.2352 / 0.2308 / 0.1015). The generic FBW lateral law has only zero-reference rate damping `−(lateral gain)·damping·rate`; damping and tail exponents change drift magnitude or shape only weakly. Raising roll damping and lowering yaw damping reduces roll ratio to about 2× limit but leaves yaw at ~0.23 (2.9×); driving pitch parameters to the extreme reduces yaw to ~0.18 (2.25×) and roll to ~0.08 (2.0×) but still misses both, while moving the pitch trajectory onto unsafe pitch/reversal response. The full-box LHS and the directed sweeps all sit on the same infeasible frontier.

## Trade-off: closest SL points fail many other original gates

Full-suite counts re-apply the original 36 rules to 187 conditions (131 real suite plus eight high-q probes × nominal + six corners). Counts are failing `(condition, scenario)` gate instances.

| Candidate | Violations | Main failures beyond the SL gates |
|---|---:|---|
| F1 baseline | 90 | pitch-pull overshoot 1; 1 km M1.32 load ZC 5; SL roll/beta/yaw late amp 28 each |
| old B2 winner | 133 | same pitch/load 6; roll late amp 43; beta late amp 42; yaw late amp 42 |
| `r0.90/y0.50/l1.0` (9 s-window passer) | 100 | LF late osc 5; pitch overshoot 1; pitch-rate late osc 7 (worst 4); roll late amp 43 (worst 0.1046); beta late amp 8 (0.126); beta settling 8 (4.108 s > 3.5 s); yaw late amp 28 |
| `r0.90/y0.60/l1.0` (9 s-window passer) | 84 | LF late osc 5; pitch overshoot 1; pitch-rate late osc 6; roll late amp 36; beta late amp 8; yaw late amp 28 |
| `r0.75/y0.50/l1.0` (9 s-window passer) | 100 | LF late osc 5; pitch overshoot 1; pitch-rate late osc 7; roll late amp 43; beta late amp 8; beta settling 8; yaw late amp 28 |
| `corners_0081` (best SL score) | 905 | 23 rule IDs: envelope LF max 16.49 g / min −8.247 g, pitch-rate peak 86.53 dps, reversal overshoot/flips/settling, alpha/load/pitch late-window, slew saturation 0.732, non-regression pitch-rate peak, etc. |
| `lhs_full_0781` (best LHS SL) | 279 | 10 rule IDs: load late amp 1; pitch overshoot 1; reversal flips 16 (worst 3 > 2); reversal settling 16 (4.6 s); roll late amp 36; beta late amp 8; yaw late amp 28; LF retention 32; loaded-pull attainment retention 1; non-regression pitch-rate peak 140 |

There is no trade-off point that clears the 5 s SL gates. Pushing toward them moves failure into subsonic reversals, envelope, load retention and low-q/holdout late-window rules.

## Longer-window diagnostic (disclosed, not adopted)

At a **9.0 s** duration on the same 0 km M1.1764 pull, the slow drift has peaked/decayed as speed bleeds: baseline roll 0.0535 nominal / 0.0659 worst still fails >0.04 (yaw/beta pass), while `r0.90/y0.50/l1.0` (roll 0.0108/0.0168, yaw 0.0253/0.0368, beta 0.0216/0.0272), `r0.90/y0.60/l1.0` and `r0.75/y0.50/l1.0` pass all three limits at 9 s. At 8.0 s none of these three passes all corners (e.g. `r0.90/y0.50/l1.0`: roll worst 0.04828 > 0.04, yaw worst 0.08577 > 0.08); at 10.0 s baseline ratios return to ≈1. These same 9 s passers still fail roll and yaw at the audit's 5 s window and have the 84–100 other-gate violations in the table above. The 9 s window is therefore a window-dependent diagnostic, not a resolution; switching duration to manufacture a pass was not adopted.

## Boundaries and what was not changed

- No threshold, metric, gate-category or rule was weakened; the original roll ≤ 0.04, yaw ≤ 0.08, sideslip ≤ 0.08 limits and all other 33 absolute / 5 relative rules remain as committed.
- No change to `SimCore/`, `configs/`, `calibration/f16a/`, the generic-FBW control law or the seven parameter bounds. Production config-set hash remains `0x9e3ec49cd3871533` (17/17 legacy packs identical).
- No asset regeneration or gain promotion: F1 asset YAML `be8fc572…`, pack `ea4b9f8b…`, atmosphere `9a805b4b…`, out-of-tree two-pack hash `0xabb752e25aeeb6b8`; the generated asset's FBW gains are still the authored defaults.
- F4 trimmed-reversal wording in `evidence/README.md` was corrected from the independent audit values (M1.10 kδe=0.80 gives 2 flips but still fails settling; M0.90 nominal settles in 1.4333 s and fails the sign-flip gate; 3.225 s belongs to M1.10). No historical tuning/evidence result bytes were changed.
- B2R_4 (apply winning gains/regenerate/re-bake/re-run envelope/review) and B2R_5 (full verification/independent review/handoff) are **not started** because there is no winning gain set to apply.

## Decision required

1. **Control-law/SimCore route (likely real fix):** authorize a separate objective to add a lateral zero-reference trim/roll-hold or cross-feed term to the generic FBW lateral channel, then retune against the unchanged gates and re-verify all low-q/holdout gates. This is the route that can remove the slow drift rather than hide it; it needs explicit approval for the control-law/SimCore edit and fresh review.
2. **Scope-change route:** explicitly accept that the SL Vmax full-stick pull lateral residual remains open (advisory/known residual), or decide new SL-specific limits/observation windows by review. This is a renegotiation of acceptance, not a B2R_3 pass; even with a 9 s window the 9 s-passing candidates currently fail low-q gates and would need further work.
3. **Stop at B2R_1/B2R_2:** accept the recalibrated F1 asset with authored defaults and 10/10 envelope gates; do not claim a tuned F1 winner; leave B2R_4/B2R_5 unstarted and the old B2 vI tuning evidence clearly historical.

B2R_3 Moldarium batch `1740` is recorded as blocked/not met; no criterion is claimed as verified. No promotion and no production change is requested by this report.

## Evidence index

- [STOP_EVIDENCE.md](../../calibration/f16a_supersonic/evidence/stop_highq/STOP_EVIDENCE.md) — full methods, grid definitions, per-SL tables, trade-off tables and trace interpretation.
- [sl_diag_samples.csv](../../calibration/f16a_supersonic/evidence/stop_highq/sl_diag_samples.csv) — all 928 SL-diagnostic candidates sorted by score; [stop_tables.out.txt](../../calibration/f16a_supersonic/evidence/stop_highq/stop_tables.out.txt) — batch/top summaries; [lhs_full_sampling.out.txt](../../calibration/f16a_supersonic/evidence/stop_highq/lhs_full_sampling.out.txt), [corners_sampling.out.txt](../../calibration/f16a_supersonic/evidence/stop_highq/corners_sampling.out.txt), [sweep4_grid.out.txt](../../calibration/f16a_supersonic/evidence/stop_highq/sweep4_grid.out.txt) — raw sampling logs.
- [full_suite_violations_moderate.txt](../../calibration/f16a_supersonic/evidence/stop_highq/full_suite_violations_moderate.txt), [full_suite_violations_top_lhs.txt](../../calibration/f16a_supersonic/evidence/stop_highq/full_suite_violations_top_lhs.txt) — per-rule full-suite failure lists.
- [dur_scan.out.txt](../../calibration/f16a_supersonic/evidence/stop_highq/dur_scan.out.txt) — 5–10 s window diagnostic.
- Traces (601 samples, 0–5 s at 120 Hz = 8.333 ms steps): `baseline_sl_m1176.csv`, `baseline_sl_m116.csv`, `baseline_1km_m125.csv`, `old_b2_winner_sl_m1176.csv`, `cand_r090_y050_l100_{sl_m1176,1km_m125,1km_m132}.csv`, `cand_corners0081_{sl_m1176,sl_m1176_kda080,1km_m125,1km_m132}.csv` — all under `calibration/f16a_supersonic/evidence/stop_highq/`.
- Scratch tools/specs/raw dumps remain under `artifacts/b2r-tune/` (git-ignored): `specs/sl_diag.tune.yaml`, `specs/highq_f1_lax.tune.yaml`, `sl_diag.py`, `run_sl_sampling.py`, `stop_tables.py`, `analyze.py`, `spec_tools.py`, `grid.py`, `dumps_sl/`, `dumps/`.
