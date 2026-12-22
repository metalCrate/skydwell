# Track B2 derived supersonic fighter asset (out-of-tree)

Status (B2 revision, 22 December 2026): **B2R_1** F1 propulsion recalibration, **B2R_2** 10-gate
envelope acceptance, **B2R_3** high-q retuning and **B2R_4** out-of-tree asset finalization are
implemented. The original B2R_3 stop at the sea-level-Vmax lateral late-amplitude gates was
superseded by the user-approved scope amendment (event 1744): pure `pitch_pull` cross-axis gates
use strict absolute physical ceilings while the unmodified 0.04/0.08/0.08 ratios stay on excited
lateral protocols. Under that approved scope the F1 retune found a clean interior winner
(`c1c7aae`), and B2R_4 bakes those reviewed gains into the generator. **B2R_5** is full
independent verification and is recorded in the B2R handoff. This directory is a **derived
engineering-estimate sibling** of `calibration/f16a/` for a generic 9 g/-3 g FBW F-16A Block 10-class
fighter. It is not a production config, not a flight-test dataset and not promoted into `configs/`.

## Layout

| Path | Purpose |
| --- | --- |
| `SOURCES.md` | Pinned reference state, inherited provenance/licence notes and per-curve/scalar tag manifest, including the B2R_4 tuned generic-FBW values. |
| `build_supersonic_airframe.py` | Stdlib-only deterministic generator; reads only committed `configs/f16-test-airframe.yaml`; emits F1 propulsion plus the tuned generic FBW. |
| `generated/f16a_supersonic.yaml` | Generated continuous M 0.0-2.2 asset with B1 `mach_ac_shift`, `mach_wave_drag`, dual-regime propulsion, engine-backed thermal template and tuned FBW. **Pass this directory to `bake-configs`; never the parent.** |
| `envelope-acceptance.yaml` / `ENVELOPE_ACCEPTANCE.md` | B2R_2 strict static acceptance bands and deterministic 10-gate report regenerated on the final pack. |
| `f16a-supersonic.tune.yaml` | Final strict AircraftTuner spec, re-anchored to the baked tuned asset as baseline `f16a-supersonic-b2r4-tuned` (7 parameters, 29 train + 14 holdout, 42 hard rules, 22 soft terms, no baseline waivers, 80-evaluation hybrid search with 8 interior seeds). |
| `evidence/README.md` + `evidence/tuning/` + `evidence/known_bad/` | Final deterministic tuning reports/hashes, B2R_3 selection record `winner_margins.md`, refreshed 25-candidate known-bad matrix and raw `eval --set` logs. |
| `evidence/stop_highq/` | Historical B2R_3 stop traces (superseded by the user-approved absolute-ceiling amendment; kept for provenance). |
| `Docs/Handoffs/` | B2 and B2R handoffs with limits, review record and verification checklists. |

## Identity (final baked asset, B2R_4)

- Generated YAML: `82a6fb07af7eb41131b8e4f3b096663b229d65f4b55c77fff0714c8848424e4d` (74,901 bytes).
- Baked airframe pack `f16a_supersonic.simdef`: `ba060206657b120a60ddb7132a1e41d5824114012c472fe38a1dd36f10d37555`.
- Atmosphere pack `standard-atmosphere.simdef`: `9a805b4b2ac760697a8f6f1d212c1020402dc23b4f91b05a42fac1d130837824`.
- Out-of-tree two-pack (airframe + atmosphere) config-set hash: `0xc4d3d55151847384`; envelope
  report SHA-256 `1bbc5e41809bdea9349c7f0fe6179a7491e4b1062a40241dda554f3c399375fb` (10/10 gates
  PASS, byte-identical on rerun). Production `configs/` is untouched
  (`config-set-hash=0x9e3ec49cd3871533`, 17/17 legacy packs identical).
- Superseded F1 asset identity for history: YAML `be8fc572...` (74,803 bytes), pack
  `ea4b9f8b...`, two-pack hash `0xabb752e25aeeb6b8`. The old B2 vI identity was YAML
  `2c8dbd25...`, pack `1a19fefe...`, two-pack hash `0x117f1ecb0979ce3b`.

## Commands

```text
# regenerate asset deterministically (writes only generated/f16a_supersonic.yaml)
python calibration/f16a_supersonic/build_supersonic_airframe.py

# bake frozen packs to a new out-of-tree directory, then run static envelope acceptance
dotnet SimCli/bin/Release/net8.0/SimCli.dll bake-configs calibration/f16a_supersonic/generated artifacts/b2r-r4-packs
# add the committed standard-atmosphere.simdef (hash 9a805b4b...) to that directory and list both packs in packs.txt
dotnet SimCli/bin/Release/net8.0/SimCli.dll envelope artifacts/b2r-r4-packs f16a_supersonic.simdef 9300 calibration/f16a_supersonic/envelope-acceptance.yaml calibration/f16a_supersonic/ENVELOPE_ACCEPTANCE.md

# offline tuner validation / deterministic tuning (report-only; no promotion)
dotnet calibration/tools/AircraftTuner/bin/Release/net8.0/AircraftTuner.dll validate-spec calibration/f16a_supersonic/f16a-supersonic.tune.yaml
dotnet calibration/tools/AircraftTuner/bin/Release/net8.0/AircraftTuner.dll tune calibration/f16a_supersonic/f16a-supersonic.tune.yaml --out-dir artifacts/b2r-tune/corner/b2r4-tune-w4 --workers 4
```

## Summary of evidence

- **F1 propulsion** (`d0e509f`/`3f8fd91`, unchanged by B2R_4): AB and dry MIL density lapse
  `sigma_geom^0.80` with SimCore geometric-to-geopotential ISA alignment; rebalanced `RAM_FACTOR`
  (1.250 at M1.0, 2.160 at M2.0) and dry transonic `MIL_RAM_BOOST`; aero tables unchanged. 10 km
  M1.0 AB 52.43 kN vs provisional ICAS 52.21 / NESC 53.93; 11 km M1.0 47.43 kN vs ICAS 45.64 /
  NESC 46.87. High-Mach ram is an estimate constrained by the 11 km top-speed band; see
  `SOURCES.md` for the accuracy label, cross-check tables and dry-MIL caveat.
- **Envelope** (`14b02a4`, regenerated on the final pack): all 10 B2R_2 gates pass - SL top
  M1.1764 / q 98.16 kPa; 11 km top M1.9826 / TAS 585.19 m/s; transonic 31/31 positive `Ps`, min
  78.56 m/s at M1.15, `dt` 33.17 s in [26,42] s; 10/10 trim knots dry (worst 1.53e-12); 4/4 trim
  probes; gap 6/6; SL G-capped turn 20.8766 deg/s (bank-g 7.0021, force Nz 6.5467); 4.6 km
  G-capped turn 13.4513 deg/s (bank-g 5.2438, force Nz 4.9520, TAS 208.935/M0.6485); dry MIL top
  at 11 km M1.37314 and six positive dry-Ps probes. Only the identity header changed from the F1
  report; rerun is byte-identical.
- **B2R_3 retune** (`c1c7aae`, report-only on the F1 asset): the first stop was superseded by the
  user-approved event-1744 scope amendment (absolute physical ceilings for pure `pitch_pull`
  lateral gates; unmodified 0.04/0.08/0.08 ratios on excited lateral protocols; audit's 5 s
  window unchanged). The numeric pure-pull ceilings were confirmed by the user during B2R_5
  review and recorded as clarification event 1753: peaks roll 3.0 dps / yaw 2.5 dps / sideslip
  0.60 deg and late peak-to-peak 0.25/0.25/0.10; event 1744's initial 1.0/1.0/0.25 peaks are
  superseded (a max-damping probe still leaves pure-pull train peaks at roll 0.77 dps, yaw 1.403
  dps and sideslip 0.565 deg; holdout 13 km pull 0.942/1.310/0.601). Under that scope the
  80-evaluation hybrid
  search returned winner index 22:
  `roll_damping_s=0.35` (authored), `yaw_damping_s=1.50`, `pitch_damping_s=2.49`,
  `pitch_tail_exponent=1.0` (authored reciprocal tail), `lateral_tail_exponent=0.0` (authored),
  `pitch_proportional=0.0635`, `pitch_integral=0.3155`. P 16.533899, R 0.032138, total
  16.566037; R/(P+R) 0.194% (old 1-5% band retired and disclosed, not targeted). All 217/217
  conditions passed including holdout. `evidence/tuning/winner_margins.md` records the full
  frontier, directional boundaries, retired-band disclosure and margins. F1 baseline before the
  tune failed the target-corner overshoot (0.72063 > 0.70) and 1 km M1.32 load late zero
  crossings (3 > 2).
- **B2R_4 asset finalization** (commit `0c435c50`): the generator bakes only the reviewed B2R_3 winner
  gains - yaw damping 1.20 -> 1.50 s, pitch damping 2.40 -> 2.49 s, load-factor proportional
  0.07 -> 0.0635, integral 0.30 -> 0.3155 /s; roll damping 0.35 s, pitch-tail exponent 1.0 and
  lateral-tail exponent 0.0 were already the authored defaults and are unchanged, so both gain
  schedules are untouched. Regenerated YAML/pack identities are above; envelope is 10/10 PASS.
  The tune spec is re-anchored to this asset as baseline `f16a-supersonic-b2r4-tuned` with **no
  gate waivers**; `validate-spec` accepts the baseline on every declared rule (P 16.533899, R=0).
  The deterministic final `tune` (workers 1/4/8 byte-identical) reports status
  `train_feasible_holdout_passed_no_promotion`; its report-only winner index 33 refines the
  baseline to roll 0.36875, yaw 2.125 with the same pitch gains (P 15.260258, R 0.12625, total
  15.386508, R/(P+R) 0.820%), 217/217 conditions pass. That further refinement is **not baked or
  promoted**; only the reviewed B2R_3 winner is baked.
- **Known-bad matrix** refreshed on the final asset: 25 candidates, 20 rejected and 5 passing
  (baked baseline plus four non-brittle alternatives). The old B2 vI winner is rejected
  longitudinally on the F1 propulsion asset: low-q k-delta-e+ overshoot 0.720512 > 0.70 and load
  late zero crossings 3 > 2 at 1 km M1.32; old lateral gains alone pass. A single-corner probe
  at 0.702232 proves the relaxed 0.70 bound is active; a second probe (0.7497 target, 0.6505 at
  the slew-increased corner) shows the base 0.65 ceiling still applies elsewhere. Brittle
  lateral/high-q candidates fail envelope roll peak, non-regression/oscillation, absolute
  cross-axis ceilings and the retained excited late-amplitude ratios. Details and raw logs:
  `evidence/README.md`, `evidence/known_bad_gate_matrix.csv`, `evidence/known_bad/*.stdout.txt`.

## Scope and limits

Generic FBW, not measured FLCS/CAT I; aerodynamic/propulsion/thermal curves are tagged engineering
estimates; no `SimCore/` or `configs/` change; no gain promotion. Static envelope gates are bare
airframe/ISA at pinned mass; tuning gates are test-side offline 6-DOF limits, not MIL-STD,
structural, G-LOC or operational clearance. The single relaxed overshoot ceiling applies only to
`train_lowq_aoa_pull_11km_m090 @ elevator_power_increased_20pct` (0.70 vs base 0.65, approved
event 1747); every other scenario/corner/holdout keeps 0.65. Full-reversal +9 g gates are pinned
only at the untrimmed high-q subsonic subset; no transonic/supersonic full-reversal overshoot or
settling claim is made. Pure pitch-pull lateral gates use the approved absolute ceilings; excited
lateral protocols keep the unmodified ratios. The B2R_3 winner sits in an interior corner basin
(holdout reversal count boundary 1->3 at I ~0.3073 and D ~2.53), with train worst reversal settle
1.850 s vs the 2.000 s gate; full brackets are in `evidence/tuning/winner_margins.md`. The old
B2-era "R/(P+R) 1-5%" regularization-share band is retired and disclosed, not targeted.
Promotion/ConfigSetHash/EO-IR seed effects remain outside this work.
