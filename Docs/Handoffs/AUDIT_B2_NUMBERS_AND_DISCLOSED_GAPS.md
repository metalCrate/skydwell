# Audit of Track B2 numbers and disclosed gaps

Status: current (independent audit report, 22 December 2026)

This report audits the four rows of the user's "Audit of Numbers & Disclosed Gaps" table against
the committed Track B2 work at HEAD `5b1c24df91716ed29b1207c279da7a851d6f6d1a` (reviewed
code/spec/evidence candidate `1fea07b1afef4c8c98cb504b14af6d083b2c4ce5`). It was performed by the
lead with three independent subagents: `envelope-auditor` (row 1), `propulsion-auditor` (row 2)
and `tuning-auditor` (rows 3–4). Each wrote only to a git-ignored scratch area; the lead rechecked
the reported values from the raw outputs and with separate Python recomputations.

No B2 source, asset, tune spec, config, evidence result or committed report was changed. New
measurements below are explicitly labelled **new exploratory scratch probes**; they are not part
of B2 acceptance and do not change any committed pass/fail status. Reproducible extracts, scripts
and the two scratch tune specs are committed under
[`calibration/f16a_supersonic/audit/`](../../calibration/f16a_supersonic/audit/README.md).

## Bottom line

| Row | What the audit confirms | What must be corrected or qualified |
| --- | --- | --- |
| 1. SL and 11 km Vmax, 4.6 km turn | All three reported figures reproduce. The envelope report is byte-identical on rerun (SHA-256 `ded41264…b686`, exit 0). | The claimed "unquoted 7th gate" is **false**: the seventh gate is `light_off_gap`. No sea-level turn appears in the report or spec. A real SL G-capped best turn exists when probed: **20.928°/s** at 7.034 bank-g, which would sit inside the user's 19–21.5 advisory band, but it was never implemented or reported. The YAML comment claiming otherwise is a documentation defect. 4.6 km Mach is **0.7541**, not ~0.77; "6.661 g" is bank-derived, not force Nz (6.33 g). "Spot-on F-16A Block 10" is unsupported as validation; only class-anchor plausibility is defensible. |
| 2. 10 km transonic acceleration | The numbers reproduce exactly: min `Ps` 166.9181 m/s at M1.15; `dt` 16.7766 s; mean `Ps` 171.779 m/s. The "unrealistically hot" assessment is **confirmed** against both repo-held reference sets. | The user's arithmetic is partly wrong: min `Ps` is at M1.15 and costs **44.19 kN** excess thrust; at M1.0 excess is **53.74 kN**. There **is** a large transonic drag rise: total CD rises 57.6% and wave drag from ~3.6 to ~20.2 kN; "almost no drag pinch" is wrong. The cause is the **AB altitude lapse** (model 78.07 kN at 10 km M1.0 versus ICAS-central 52.21 kN, +49.5%; NESC 53.93 kN, +44.8%), not a too-gentle wave table. `dt` is **not gated**, and the `[20,65]` s band is not in committed B2; this is a fidelity gap, not a broken gate. |
| 3. Max-q tuning ceiling and flat tail | Coverage gap **confirmed**: max tuning q is **76.907 kPa** at 11 km M2.20, only 78.5% of the SL top-speed q; no SL, ~98 kPa or 105–115 kPa tuner condition exists. `flat_pitch_tail` and `winner_flat_tail` pass all 36 rules and holdout on the original 131 conditions. | "That is why the flat-tail residual wasn't caught" is **not supported** as the causal story. New high-q probes (q ≈ 76–111 kPa) show flat tail passing every original gate wherever baseline passes, with only modestly larger load/pitch peaks and no instability. The probes expose a **different** high-q residual: the **baseline** fails original lateral late-amplitude gates at SL top-speed q (~98 kPa), and the **tuned winner** fails them at q ≈ 98–110 kPa where baseline passes. These are exploratory, not committed failures. |
| 4. Full −3 g → +9 g reversals | Four pins are untrimmed subsonic low-altitude points; no transonic/supersonic full reversal exists; this is disclosed. Only roll and yaw damping moved; all four pitch-specific parameters (and the lateral-tail exponent) stayed anchored. Actual trimmed 4.6 km M0.90: **4 flips**, nominal settle **1.4333 s**, and kδe=0.80 fails settling (4.6 s). | The claim "4 flips / **3.225 s**" conflates two conditions: **3.225 s belongs to trimmed M1.10**, not M0.90. M0.90 nominal passes overshoot (1.63%) and settling, failing only the sign-flip gate (4 > 2). It is **not a full 12 g reversal**: shaped push is −2.631 g, commanded step 11.607 g, measured swing 11.747 g. "Rings" overstates four mostly tiny surface sign changes. `mach_ac_shift` starts at **M0.85**, not M0.90. "Five pitch parameters" is imprecise: four pitch-specific plus the lateral-tail exponent were anchored. |

The most important substantive finding is row 2: the model passes its own gates, but its 10 km
transonic acceleration is materially optimistic and should not be quoted as a realistic F-16A
Block 10 number without that caveat. The most important new row 3 finding is that extending the
tuning q ceiling exposes lateral late-window residuals, not the flat pitch tail.

## 1. Envelope, top speed, 4.6 km turn, and the claimed seventh gate

### Reported numbers reproduce

A fresh run of the committed Release binary against `artifacts/b2-packs-final` (airframe pack
`1a19fefe…b2d91`, config-set hash `0x117f1ecb0979ce3b`) exited 0 with empty stderr. The written
report was byte-identical to `calibration/f16a_supersonic/ENVELOPE_ACCEPTANCE.md`
(11,295 bytes, SHA-256 `ded4126414841528f5aa7ea23c3152bf4c70d3e802c39ed209d5512263adb686`).

| Quantity | Committed report | Audit check | Verdict |
| --- | --- | --- | --- |
| SL level top speed | TAS 399.909 m/s, Mach 1.1752, q 97.9552 kPa, Ps −0.0000 | TAS 399.909, Mach 1.17519, q 97.955–97.958 kPa (ISA-replica rounding), Ps ≈ 0 | Confirmed |
| 11 km level top speed | TAS 597.9745 m/s, Mach 2.0260, q 65.2217 kPa, Ps −0.0000 | Mach 2.02598, q 65.2217 kPa | Confirmed |
| 4.6 km G-capped sustained turn | 14.8507°/s, bank load 6.661 g, Ps +0.0003 | 14.850710°/s, bank-derived 1/cos(bank) 6.661072 g, bank 81.3658°, Ps +0.000278, TAS 242.935 m/s, Mach **0.754063**, q **22.688 kPa** | Confirmed; correct M from user's "~0.77" to 0.7541 |

Two semantic corrections on the turn row:

- The printed 6.661 g is `1/cos(bank)` (the solver's `EnergyPoint.LoadFactor`). The force-based body
  normal load at that trim point is `−Fz/(mg)` = **6.3298 g** (−5.0%). The report's two load-factor
  lines are the same bank-derived quantity, not independent checks. The 9 g cap is non-binding at
  the 4.6 km optimum. This is not an arithmetic error, but "14.85°/s at 6.661 g" should not be read
  as a measured 6.66 g felt load.
- "Spot-on F-16A Block 10" is unsupported as validation. The values are static bare-airframe
  outputs of a calibrated engineering estimate, fitted into approved bands; the low-Mach ram factor
  was lowered specifically to land the 4.6 km turn near 14.85°/s, and the asset explicitly
  disclaims real F-16 turn rates and production claims. Public secondary F-16 anchors put SL max
  speed near Mach 1.2 / 800 kn (the model's 777 kn is ~2–3% low), 11 km top speed near Mach 2.05
  (model 2.026), and ~15k ft sustained turn in this class range. That is **class-anchor
  plausibility**, not "spot-on" validation; there is no Block 10 EM/flight-test data in the repo.

### The seven gates and the unquoted sea-level turn

The seven gates, in report order, are:

1. `top_speed_sea_level`
2. `top_speed_high`
3. `transonic_energy`
4. `transonic_trim_knots`
5. `sustained_turn` (the only turn gate: 4.6 km, band 14–17°/s)
6. `trim_probes`
7. **`light_off_gap`** — 10 km M1.00 afterburner light-off-gap classification (`ENVELOPE_ACCEPTANCE.md:144–163`; code `SimCli/EnvelopeAcceptance.cs:711–730`), not a turn gate.

`ENVELOPE_ACCEPTANCE.md` contains no sea-level sustained-turn value. The string `19–21.5` does not
appear in tracked files or in the Moldarium objective/approval/batch events searched
(1704/1705/1710/1712); the original user "online-check note" is not committed. The only advisory
band recorded in the repo is **12.5–15.0°/s**, and `CONTRACTS.md:2114` plus the handoff (`:34`)
attach it to the **4.6 km** turn, where 14.85 passes. In direct contradiction,
`calibration/f16a_supersonic/envelope-acceptance.yaml:4–5` calls it an "extra **sea-level** turn
band" and says it "is reported separately in the run summary, not gated here."

That YAML statement is false about the shipped runner: there is no `advisory` path and no SL turn
output in `SimCli`; the "run summary" is only the seven-gate table and `acceptance: PASS`. The
extra SL diagnostic was never implemented in `cbf8f39` or since. This is a real **Low
documentation defect**: either fix the comment or implement/report the diagnostic, and reconcile
which altitude the recorded 12.5–15.0 band belongs to.

For completeness, the omitted number was measured with a scratch probe calling internal
`PerformanceSolver` (no binary/source change):

- `BestSustainedTurnResult(0 m, 9.0 g)` = **20.928048°/s**, bank-derived load 7.034302 g (cap
  non-binding), force Nz 6.5767 g, Ps +0.001056 m/s, TAS 180.815 m/s, Mach 0.53135, bank 81.827°,
  alpha 14.995°, elevator 45.96%, flyable, out-of-range None. Uncapped = 20.92529°/s at 7.0900
  bank-g. The 9 g cap first binds between 240 and 245 m/s, where turn rate is ~20.2°/s.
- So the actual SL value **would fall inside the user's 19–21.5 band** (and would fail the recorded
  12.5–15.0 band if that were meant for SL). Omitting it did not conceal a failure against the
  user's band, but it is not a gate, not quoted, and not the seventh gate.

**Row 1 verdict:** reported numbers confirmed (with Mach 0.7541 and bank-vs-force load-factor
qualification); "SL G-capped sustained turn 19–21.5 is the unquoted 7th gate" is **false as
stated, partial in substance**; "spot-on" is **not supportable as validation**.

## 2. 10 km transonic acceleration (M0.90 → M1.20)

### Reported numbers reproduce exactly

The committed report has 31 samples, all strictly positive. Independent recomputation from the 31
`Ps` values and an exact-solver probe agree with the report:

- minimum `Ps` = **166.9181 m/s at M1.150** (V = 344.462 m/s), not at M1.0;
- maximum `Ps` = 177.1213 m/s at M0.970; the dip from that peak to the minimum is 5.76%;
- energy height change Δh_e = **2881.876 m** (g = 9.80665 m/s²);
- energy-height trapezoid `dt` = **16.7766 s**; exact probe 16.776638 s, Python from the rounded
  table 16.77684 s;
- energy-consistent mean `Ps` = Δh_e/`dt` = **171.779 m/s**; arithmetic mean of the 31 samples is
  172.114 m/s. The user's "~172 m/s" is right.

The approval-gated B2_2 requirement was that `Ps` be strictly positive with `dt` reported; `dt` is
explicitly a quasi-steady diagnostic, not a gated band (`CONTRACTS.md:2107,2116`). The user's
`[20,65]` s band is not found in the committed spec, README or handoff. B2 therefore passes its
own gates; the question is whether the number is physically credible.

### Corrected force and drag budget

The user's "50.8 kN right at Mach 1.0" is a mixed calculation: `W·166.9181/300 = 50.744 kN` pairs
the M1.15 minimum `Ps` with the M1.0 speed. The actual along-path budget `T·cos α − D = W·Ps/V` is:

| Mach | TAS m/s | Ps m/s | T_ab kN | T cos α kN | Excess T cos α − D kN | Drag D kN | q kPa | CD total | CD wave | Wave share |
| ---: | ---: | ---: | ---: | ---: | ---: | ---: | ---: | ---: | ---: | ---: |
| 0.90 | 269.58 | 173.834 | 73.715 | 73.661 | 58.810 | 14.851 | 15.026 | 0.03546 | 0.00854 | 24.1% |
| 1.00 | 299.53 | 176.497 | 78.068 | 78.037 | **53.740** | 24.297 | 18.549 | 0.04700 | 0.02075 | 44.2% |
| 1.15 | 344.46 | 166.918 | 82.422 | 82.409 | **44.194** | 38.215 | 24.532 | 0.05589 | 0.02960 | 53.0% |
| 1.20 | 359.44 | 168.218 | 83.873 | 83.864 | 42.683 | 41.181 | 26.711 | 0.05532 | 0.02905 | 52.5% |

Time-weighted mean excess thrust is about 49.8 kN. The user's qualitative "~50 kN" is therefore a
reasonable order of magnitude, but the exact figures and location need the corrections above.

**"Almost no transonic drag pinch" is not correct.** From M0.90 to M1.15:

- total drag rises **14.85 → 38.21 kN** (+157%);
- total CD rises **0.03546 → 0.05589** (+57.6%);
- the authored wave-drag increment ΔCD_wave rises **0.00854 → 0.02960**, and wave drag from about
  **3.6 → 20.2 kN**; wave share of drag rises 24% → 53%, peaking near M1.15, not M1.0;
- the subsonic/base CD stays essentially flat at 0.0262–0.0269; the rise is the transonic wave
  increment.

Removing the wave table entirely (fixed drag otherwise) gives `dt` ≈ 13.03 s; the wave drag that is
present costs about **+3.75 s** and reduces `Ps` by roughly 35 m/s at M1.0 and 76 m/s at M1.15.
`Ps` is flat only because thrust is very high and rises 11.8% from M0.90 to M1.15, masking the drag
rise in excess power. It is not because wave drag is weak.

### Cause: the AB altitude lapse is too flat; wave drag is not the demonstrated culprit

The generated AB table is `T_ab = 100,000 N · σ^0.50 · RAM_FACTOR(M)`, with `AB_LAPSE_EXPONENT =
0.50` versus dry MIL lapse 0.80 (`build_supersonic_airframe.py:108–118,219–232`). At 10 km M1.0 the
table gives **78.068 kN** installed thrust. The repo-held external research archive contains two
independent F100-class cross-checks (git-ignored; neither was read by the B2 generator):

- **ICAS 2008 Fig. 4** (available installed thrust, coarse visual estimates, ±1,000 lbf reading
  allowance, Belgian F-16A/B MLU F100, subsonic validated only): 30,000 ft M1.0 ≈ 13,000 lbf
  (57.83 kN), 40,000 ft ≈ 8,500 lbf (37.81 kN), 20,000 ft ≈ 18,000 lbf (80.07 kN). Interpolated
  to 10 km (~32,808 ft) at M1.0: **52.21 kN** (allowance 47.76–56.65 kN).
- **NASA NESC reference deck** (legacy research table, uninstalled-class 20,000 lbf static,
  Mach ≤ 1.0): at 10 km M1.0 it gives **53.93 kN**.

At M1.0 across altitudes:

| Altitude | Model T_ab | ICAS Fig. 4 | Model / ICAS |
| ---: | ---: | ---: | ---: |
| SL | 134.50 kN | 126.77 kN | 1.061 |
| 10,000 ft | 115.59 kN | 104.53 kN | 1.106 |
| 20,000 ft | 98.19 kN | 80.07 kN | 1.226 |
| 30,000 ft | 82.28 kN | 57.83 kN | 1.423 |
| 40,000 ft | 66.80 kN | 37.81 kN | 1.767 |

At 10 km M1.0 the model is **+49.5%** above ICAS central and still **+37.8%** above ICAS's upper
reading allowance; +44.8% above NESC. At 11 km M1.0 it is 73.31 kN versus ICAS 45.64 kN (+60.6%) /
NESC 46.87 kN (+56.5%). At SL M1.0 it is only +6.1% above ICAS, so the discrepancy is specifically
an **altitude-lapse/Mach-shape** error, not the SLS anchor. T(10 km)/T(SL) at M1.0 is 0.580 in the
model versus 0.412 (ICAS) / 0.420 (NESC); the references imply an effective lapse exponent near
0.80–0.82 versus the model's 0.50 (or the 10 km row would need scaling by about 0.67–0.69).

**Reference caveat:** ICAS values are coarse visual estimates from a screenshot, for a Belgian MLU
engine whose subvariant equivalence to an early PW-200 is not established; NESC is a research deck
from a 20,000 lbf static model. They are not flight-test truth and the exact real F-16A Block 10
number is uncertain. Their agreement with each other to ~1.5 kN at 10 km M1.0, and the size of the
gap to the model, are still enough to confirm the direction and rough magnitude of the error.

Holding model drag fixed, the exact solver gives:

| Installed AB thrust assumption at 10 km | Resulting `dt` (M0.90→M1.20) |
| --- | ---: |
| Model baseline (78.07 kN at M1.0) | 16.78 s |
| Uniform 10 km thrust row scaled to 55 kN | 32.72 s |
| Uniform row scaled to 50 kN | 41.74 s |
| Uniform row scaled to 45 kN | 58.98 s |
| ICAS curve at 10 km (central) | **33.84 s** |
| ICAS curve, −1,000 lbf allowance | 41.59 s |
| ICAS curve, +1,000 lbf allowance | 28.56 s |

The user's "45–55 kN → 25–35 s" is therefore directionally right but only holds near 55 kN
uniform or at the ICAS central-to-upper curve; uniform 45–50 kN gives ~42–59 s. Conversely, with
model thrust, reaching 25/30/35 s would require the wave-drag table to be multiplied by
**1.995/2.281/2.464** (roughly doubling wave drag). `dt` is much more elastic to thrust than to
drag. The **flat AB altitude lapse is confirmed as the primary cause**; "wave drag too gentle" is
**not supported** as the explanation, and no repo transonic drag reference is available to say
the wave table is too low.

**Row 2 verdict:** reported values confirmed; user's "unrealistically hot" confirmed relative to
both repo-held references; arithmetic partly corrected; drag-pinch claim corrected; primary cause
is the AB altitude lapse. This is a material fidelity/disclosure gap for a headline number, not a
failure of a gated B2_2 band. Do not quote 16.78 s as realistic F-16A Block 10 transonic
acceleration. A credible fix would reshape AB altitude lapse/Mach ram recovery (for example a
steeper lapse with stronger Mach ram rise so high-Mach top speed is retained), then re-run envelope
and tuning; that is a separate objective and would move top speeds, trim and turn, so it was not
attempted inside this audit.

## 3. Tuning max-q ceiling and the flat-tail residual

### Coverage gap confirmed; minor q corrections

Dynamic pressure was recomputed for all 29 committed train/holdout initial conditions with an ISA
replica matching `AtmosphereService` (11 km: a 295.1536 m/s, ρ 0.364801; 4.6 km: a 322.1687 m/s,
ρ 0.768782). Top of the ranking:

| Rank | q kPa | Alt / Mach | Scenario |
| ---: | ---: | --- | --- |
| 1 | **76.9074** | 11 km / M2.20 | `train_supersonic_pull_11km_m220` (train) |
| 2 | 66.7775 | 11 km / M2.05 | `train_supersonic_pull_11km_m205` |
| 3= | 64.8374 | 11 km / M2.02 | holdout rolling pull / yaw doublet |
| 5 | 63.5598 | 11 km / M2.00 | `train_opposite_stick_11km_m200` |
| 10 | 52.7637 | 4.6 km / M1.15 | `train_transonic_pull_4p6_m115` |
| 17–19 | 42.77, 42.30, 41.16 | 1.5–2 km / M0.82–0.86 | the four reversal pins (3 km M0.84 = 34.63) |
| 23 | 32.3165 | 4.6 km / M0.90 | `train_transonic_pull_4p6_m090` |

- Max q = **76.9074 kPa** in the training split (`11 km M2.20`); holdout max is 64.8374 kPa. The
  known-bad candidates use the same spec/scenarios and controller `--set` only, so the ceiling is
  identical for all 22 candidates.
- 11 km M2.2 is **76.907 kPa**, not 76.7 (minor); 4.6 km M0.90 is **32.3165 kPa**, so the user's
  32.5 is a fine approximation.
- The SL top-speed q is about 97.96 kPa (static envelope only). The tuner's maximum is **78.5%**
  of that. There is no tuner scenario at SL, above 76.91 kPa, or at 105–115 kPa. The reversal pins
  are "high-q" only relative to the low-q points; at 34.6–42.8 kPa they are below the 50 kPa gain
  anchor and below the 4.6/11 km pull points.

### What the committed suite already says about flat tail

`flat_pitch_tail` and `winner_flat_tail` pass 0 of 36 hard rules and validity on all 131 committed
conditions (17 nominal train + 102 train corners + 12 holdout) and pass holdout. Costs are
dominated by the winner:

| Candidate | Performance P | Regularization R | Total P+R |
| --- | ---: | ---: | ---: |
| baseline | 12.4889 | 0 | 12.4889 |
| tuned winner | 9.4609 | 0.3050 | **9.7659** |
| `flat_pitch_tail` (tail 0.0 only) | 12.4588 | 2.7778 | 15.2365 |
| `winner_flat_tail` | 9.4268 | 3.0828 | 12.5096 |

`exponent = 0` holds the gain at 0.35 above 50 kPa, whereas the anchored law is `0.35·50/q`; the
flat/anchored gain ratio is q/50: 1.54 at 76.9 kPa, 1.96 at 98 kPa, 2.19 at 110.6 kPa. The residual
is already visible at the original max-q point without failing: at 11 km M2.2, flat versus anchored
raises LFmax 8.466 → 8.673 g (+0.207 g), pitch-rate peak 10.578 → 12.300 dps (+16.3%), overshoot
ratio 0.0140 → 0.0262 and alpha 6.76 → 7.11°, all inside gates. The README already calls high-q
flat-tail sensitivity above ~77 kPa outside B2 (`calibration/f16a_supersonic/README.md:48`).

### New high-q probes (exploratory, not committed coverage)

Six trimmed full-stick pulls were added at q ≈ 76–111 kPa, each nominal and at all six original
±20% corners, to scratch copies of the frozen spec (`audit/probes/probe_highq_pull.tune.yaml`):

| Added pull | Alt / Mach | q kPa | Baseline | Flat tail | Tuned winner | Winner + flat tail |
| --- | --- | ---: | --- | --- | --- | --- |
| 1 km M1.10 | 1 km / 1.10 | 76.13 | pass; LFmax 8.6548 | pass; 8.8276 (+0.173), pitch peak +4.0% | pass (roll late amp 0.03390 vs 0.04) | pass (roll 0.03415) |
| 1 km M1.175 | 1 km / 1.175 | 86.86 | pass; 8.6251 | pass; 8.7984 (+0.173), load late ZC 2 (limit 2) | pass narrowly (roll 0.03815; yaw 0.07166; beta 0.07135) | nominal pass; roll 0.04066 > 0.04 at kδa=1.20 |
| 1 km M1.25 | 1 km / 1.25 | 98.30 | pass; 8.5439 (roll 0.01562, yaw 0.04728, beta 0.02314) | pass; 8.7660 (+0.222), pitch peak +5.1% | **fails roll 0.04467, yaw 0.10020, beta 0.08625 in all 7 conditions** | **fails roll 0.04524, yaw 0.09884 all 7; beta 0.08188 in 6/7** |
| 1 km M1.32 | 1 km / 1.32 | 109.62 | pass; 8.4768 (roll 0.01727, yaw 0.04996, beta 0.02715) | pass; 8.7610 (+0.284), pitch peak +5.7% | **fails roll 0.05125, yaw 0.13542, beta 0.10291 in all 7** | **fails roll 0.05265, yaw 0.12720, beta 0.09725 in all 7** |
| SL M1.1752 | SL / 1.1752 | 97.96 | **fails roll 0.23361, yaw 0.23051, beta 0.10137 in all 7** | **fails slightly lower 0.22451 / 0.20577 / 0.09796**; load late ZC 2 | **fails 0.25790 / 0.23317 / 0.14799** | **fails 0.23547 / 0.20814 / 0.14311** |
| SL M1.25 | SL / 1.25 | 110.82 | **fails 0.21105 / 0.23511 / 0.09808 in all 7** | **fails 0.22003 / 0.20792 / 0.09566** | **fails 0.23532 / 0.23797 / 0.14353** | **fails 0.23962 / 0.21046 / 0.14005** |

Original late-amplitude limits are roll ≤ 0.04, yaw ≤ 0.08, sideslip ≤ 0.08; load late zero
crossings limit 2. Because the frozen baseline itself fails the three lateral gates at the added SL
points, the scratch spec widened only those three limits so `eval` could run; the original bounds
were re-applied from the raw metrics. All other 33 absolute rules and all 5 relative
non-regression rules stayed original. Thus the SL rows are "original-limit violations under an
extended suite", not failures of the committed evidence.

What this shows:

1. **Flat tail is not the high-q hazard in these probes.** At 1 km M1.10–M1.32 it passes every
   original gate where baseline passes; its residual is a larger high-q pitch response: LFmax
   +0.173/+0.173/+0.222/+0.284 g, pitch-rate peak +4.0/+5.1/+5.1/+5.7%, with load late zero
   crossings reaching the allowed limit 2 at 1 km M1.175 and SL M1.1752. All remain far from
   overshoot gates; there are no non-finite states, aero flags or saturation-gate breaches. At
   SL M1.1752 it fails the same three lateral gates as baseline and is slightly *better* on all
   three; at SL M1.25 it is slightly better on yaw and sideslip and slightly worse on roll. So
   "the flat-tail residual wasn't caught because q stopped at 77 kPa" is **unsupported**: raising q
   does not make flat tail fail in these pulls; it remains a mild pitch-authority/stiffness growth
   that the existing gate set does not reject.
2. **The frozen baseline itself is not gate-clean at SL top-speed q.** A full-stick pull at SL
   M1.1752 (97.96 kPa) produces large late-window lateral residuals and fails three original
   handling gates in every condition. The same happens at SL M1.25. Those added conditions are at
   or beyond the demonstrated level top-speed envelope (SL M1.25 is beyond it), so treat them as
   edge/shallow-dive probes; still, the tuner never tested them.
3. **New finding — the tuned winner fails original lateral late-amplitude gates at higher q where
   the baseline passes.** At 1 km M1.25 (98.30 kPa) and M1.32 (109.62 kPa), `tuned_winner` exceeds
   roll, yaw and sideslip limits in all seven conditions while baseline passes with wide margin.
   It is already close at 1 km M1.10 (roll 0.03390 vs 0.04; 15% margin) and M1.175 (0.03815; 4.6%
   margin). This is consistent with raising roll/yaw damping: peak rates fall, but normalized
   late-window amplitudes in this high-q pull can rise. `winner_flat_tail` behaves similarly.
   This is a scratch-probe residual not disclosed in committed evidence; it does not change any
   committed pass/fail status, and it is not a production claim. It is a direct consequence of the
   q coverage gap the user identified — but it is the **winner's lateral tuning**, not the flat
   pitch tail, that the extension puts at risk.

**Row 3 verdict:** max-q ceiling and coverage gap **confirmed** (with 76.907 kPa and 78.5% of SL
top q); flat-tail pass status **confirmed**; "that is why flat-tail wasn't caught" **corrected /
unsupported**; new exploratory evidence shows high-q lateral residuals in baseline at SL and in
the tuned winner at q ≈ 98–110 kPa. The committed suite's status is unchanged.

## 4. Full −3 g → +9 g pitch reversals

### Pins and parameters

The four committed `pitch_reversal` pins are all **untrimmed** subsonic low-altitude points: train
1 km M0.82 (q 42.30 kPa), 3 km M0.84 (34.63 kPa); holdout 1.5 km M0.85 (42.77 kPa), 2 km M0.86
(41.16 kPa); onset 1.0 s, stick −1.0 → +1.0. There is no transonic or supersonic full-reversal
condition; this is explicitly disclosed in `evidence/README.md:129–182,261–282` and the handoff.
"High-q subset" is relative only: 34.6–42.8 kPa is below the 50 kPa anchor.

Winner parameters (`evidence/tuning/summary.json`) versus baseline:

| Parameter | Target | Baseline | Winner | Status |
| --- | --- | ---: | ---: | --- |
| `roll_damping_s` | `damping.roll_s` | 0.35 | **0.5375** | moved |
| `yaw_damping_s` | `damping.yaw_s` | 1.20 | **1.95** | moved |
| `pitch_damping_s` | `damping.pitch_s` | 2.40 | 2.40 | anchored |
| `pitch_tail_exponent` | `gain_schedule.exponent` | 1.0 | 1.0 | anchored |
| `lateral_tail_exponent` | `lateral_gain_schedule.exponent` | 0.0 | 0.0 | anchored (bound min) |
| `pitch_proportional` | `load_factor.proportional_lin` | 0.07 | 0.07 | anchored |
| `pitch_integral` | `load_factor.integral_per_s` | 0.30 | 0.30 | anchored |

Only roll and yaw damping moved. Five stayed anchored: four pitch-specific parameters plus the
lateral-tail exponent. "All 5 pitch parameters" is imprecise; "five parameters anchored, including
all four pitch-specific controls" is accurate. For the 16 committed reversal conditions,
settling and sign-flip count differ in 0/131 conditions and overshoot differs only at 3 km M0.84
by ≤3.76e-5 g; reversal LFmax differs by ≤2.5e-5 g. "Baseline = winner for pitch-reversal metrics"
is substantively right, though not bit-identical across every lateral-coupled observable.

### Actual trimmed 4.6 km M0.90 reversal (new scratch reproduction)

The committed evidence documents trimmed probes at M0.95/M1.00/M1.10, not M0.90. A scratch probe
reproduced those and added trimmed 4.6 km M0.90 (plus an untrimmed control) using the tuner's
trimmed pre-roll convention (settle 0.4 s; stick −1.0 for 0–1 s, +1.0 for 1–5.6 s). Original gate
outcomes are:

| 4.6 km reversal case | LFmin g | LFmax g | Overshoot | Settle to ±0.5 g | Elevator sign flips | Original-gate outcome |
| --- | ---: | ---: | --- | ---: | ---: | --- |
| **Trimmed M0.90 nominal** | −2.5817 | 9.1652 | 0.18907 g / 1.6289% | **1.4333 s** | **4** | fails sign-flip gate (4 > 2); overshoot and settling pass |
| Trimmed M0.90 kδe = 0.80 | −2.3370 | 8.7493 | 0 | **4.60 s** (never in band; final 8.3486 g below 8.4762 floor) | 4 | fails settling and sign-flip gate |
| Trimmed M0.90 kδe = 1.20 | −2.7673 | 9.3269 | 0.35079 g / 3.0062% | 1.2917 s | 4 | fails sign-flip gate only |
| Untrimmed M0.90 nominal (control) | −3.2025 | 9.2455 | 0.26932 g / 2.2533% | 1.4000 s | 1 | passes all four fixed gates |
| Untrimmed M0.90 kδe = 0.80 | −3.0638 | 8.7775 | 0 | 4.60 s | 1 | fails settling only |
| Trimmed M1.10 nominal (attribution check) | −2.1622 | 8.6070 | 0 | **3.2250 s** | 4 | fails settling and sign-flip gate |

Trimmed M0.95/M1.00 nominal settle 1.7167/2.1583 s at LFmax 8.9587/8.8545 g with 4 flips each;
kδe=0.80 gives LFmax 8.6356/8.4966/8.4413 g and 4.60 s for M0.95/M1.00/M1.10, matching the
committed README's trimmed-start figures (8.636/8.497/8.441 g, 4.6 s). The user's "failed
kδe=0.80" is **true** for trimmed M0.90. Their "4 sign flips" is **true** at nominal. Their
"**3.225 s**" is **not** the M0.90 settling time: 3.225 s is reproduced for trimmed **M1.10**;
M0.90 nominal settles in 1.4333 s and passes the 2.0 s gate. The nominal defect at M0.90 is the
sign-flip count, not slow settling or overshoot.

### "Full 12 g reversal" and "rings" are overstated

A trimmed start does not execute the full 11.952 g shaped step. At 4.6 km M0.90 the trim stick is
+0.0922; the push stick is `clamp(base − 1)` = **−0.9078**, so the shaped push command is
**−2.6312 g**, the target remains +8.976159 g, and the commanded step is **11.6074 g** (not
11.9523 g). The trace goes −2.5817 → +9.1652 g, a measured span of **11.7469 g**. The untrimmed
control has exactly −1 stick, shaped −2.9762 g, actual −3.2025 → +9.2455 g and span 12.4480 g.

At nominal the load-factor response overshoots target by only 0.189 g (1.63%), settles in 1.433 s
and has one large push–pull load response; it does not "ring" in load factor. The four surface sign
flips (ignoring |surface| < 0.01) occur at t = 0.050 s (−0.0307), 0.150 s (+0.0103), 0.458 s
(−0.0105) and 1.033 s (+0.0237): three small early trim/pre-roll excursions during the push, then
the main negative-to-positive recovery. "Fails the elevator sign-flip gate with four surface sign
flips at nominal and at kδe=0.80" is precise; "a full 12 g reversal rings across four flips" is
not.

`mach_ac_shift` is zero at M ≤ 0.80, **+0.01 MAC at M0.85**, +0.025 at M0.90, +0.045 at M0.95 and
+0.07 at M1.0; wave drag is also first nonzero at M0.85. The onset knot is **M0.85**, not M0.90;
M0.90 is already the second nonzero knot (2.5× the M0.85 shift). The substance that M0.90 is in
the transonic correction region at moderate q (32.32 kPa) is right.

Supplementary new high-q reversal probes confirm why no clean transonic/high-q pin exists:
untrimmed 1 km M1.175 (q 86.86 kPa) gives baseline nominal LFmax 8.650 g, settle 3.133 s, 3 flips;
untrimmed SL M1.1752 (q 97.96 kPa) gives 8.646 g, 3.175 s, 3 flips plus lateral gate failures. Flat
tail gives a faster nominal settle (1.933/1.800 s) but still 3 flips and kδe=0.80 settle
2.31/2.13 s, so it is not a clean substitute. The pinned-subset disclosure is accurate.

Minor README nit: "four elevator sign flips in every corner" for trimmed M0.95–1.10 is slightly
overbroad — trimmed M1.10 at kδe=0.80 reproduces **2** flips (it still fails settling at 4.6 s).
All other trimmed cases reproduced here give 4 flips at nominal and every corner.

**Row 4 verdict:** the pin scope and honest disclosure are confirmed, as is reduced-power failure
for trimmed M0.90. Correct 3.225 s to M1.10; add M0.90's actual 1.4333 s nominal settle; treat 4
flips as a surface-only sign-flip gate failure, not a full 12 g ringing load oscillation; fix AC
onset to M0.85 and the parameter count wording.

## Findings and recommended follow-ups

| ID | Priority | Finding | Recommended follow-up |
| --- | --- | --- | --- |
| **F1** | **High for fidelity; not a B2_2 gate failure** | 10 km transonic `dt` 16.78 s is roughly twice as fast as repo-held ICAS/NESC references imply. Primary cause is the 0.50 AB altitude lapse: 78.07 kN at 10 km M1.0 versus ICAS-central 52.21 kN (+49.5%) and NESC 53.93 kN (+44.8%). Drag rise is substantial and is not the main error. | Do not present 16.78 s as a realistic Block 10 acceleration. If fidelity matters, open a separate revision objective to reshape AB lapse/Mach ram recovery, regenerate the asset, retune controller, re-run envelope/tuning and re-review. Expect top speed/turn/trim to move. If no revision is made, add a prominent caveat to the README/handoff. |
| **F2** | **Medium (exploratory)** | The tuning q ceiling is 76.91 kPa (78.5% of SL top q). New high-q pulls show baseline failing three lateral late-amplitude gates at SL top-speed q and the tuned winner failing them at q ≈ 98–110 kPa where baseline passes; flat tail is not the hazard. | Treat the high-q pull points as candidates for a separately approved tuning extension (with gate/threshold review because baseline itself fails at SL). Do not promote the winner for high-q use on current evidence. |
| **F3** | **Low (docs)** | `envelope-acceptance.yaml:4–5` claims an advisory sea-level turn band is reported in the run summary; the runner has no advisory output. `CONTRACTS.md:2114`/handoff:34 attach the recorded 12.5–15.0 band to 4.6 km, while the YAML calls it sea-level. 19–21.5 is uncommitted. | Fix the comment/spec and docs wording; state that the actual SL turn (20.93°/s, 7.034 bank-g) was measured only in audit scratch, or implement the diagnostic explicitly; clarify which advisory band and altitude apply. |
| **F4** | **Low (docs)** | `evidence/README.md:175` says trimmed M0.95–1.10 give "four elevator sign flips in every corner"; trimmed M1.10 kδe=0.80 reproduces 2 flips (still fails settling). | Change to "four flips at nominal and all other checked corners; M1.10 kδe=0.80 gives 2 and still fails settling." |
| **F5** | **Informational** | User-table attribution slips: M0.77 vs 0.7541; 50.8 kN "at M1.0" vs 44.19 kN at M1.15 / 53.74 kN at M1.0; "no drag pinch"; "3.225 s at M0.90"; "full 12 g"; "AC shift starts at M0.90"; "five pitch parameters". | Use the corrected values in the audit table above; these are not defects in the committed evidence except where noted in F3/F4. |

No stop condition was triggered. No promotion, config change, asset revision or B2 code change was
made by this audit. Committed B2 acceptance remains as recorded at `5b1c24d`; this report adds
independent numbers, corrections and exploratory high-q evidence for the user's verification and
for scoping any follow-up.

## Evidence index

- [audit README](../../calibration/f16a_supersonic/audit/README.md) — full file index,
  reproduction commands, original-versus-new labels and limits.
- [envelope_probe.txt](../../calibration/f16a_supersonic/audit/results/envelope_probe.txt) — SL and
  4.6 km probes, bank versus force load factor, gate/report checks.
- [transonic_budget_exact.txt](../../calibration/f16a_supersonic/audit/results/transonic_budget_exact.txt)
  and the three root scripts/outputs — exact profile and ICAS/NESC comparison, sensitivity.
- [q_coverage.txt](../../calibration/f16a_supersonic/audit/results/q_coverage.txt),
  [trimmed_reversal_analysis.txt](../../calibration/f16a_supersonic/audit/results/trimmed_reversal_analysis.txt),
  [highq_pull_analysis.txt](../../calibration/f16a_supersonic/audit/results/highq_pull_analysis.txt) —
  coverage table and raw scratch-probe metrics.
- [probe_rev_m090.tune.yaml](../../calibration/f16a_supersonic/audit/probes/probe_rev_m090.tune.yaml),
  [probe_highq_pull.tune.yaml](../../calibration/f16a_supersonic/audit/probes/probe_highq_pull.tune.yaml)
  — scratch tune specs (widened gates are labelled exploratory; original bounds reapplied in the
  analysis).
- [ENVELOPE_ACCEPTANCE.md](../../calibration/f16a_supersonic/ENVELOPE_ACCEPTANCE.md),
  [evidence/README.md](../../calibration/f16a_supersonic/evidence/README.md),
  [SOURCES.md](../../calibration/f16a_supersonic/SOURCES.md) — committed evidence audited here.
