# Track B2 derived supersonic fighter asset (out-of-tree)

Status (B2 revision, 22 December 2026): **B2R_1** F1 propulsion recalibration and **B2R_2** 10-gate envelope acceptance are implemented and committed (`d0e509f`, `3f8fd91`, `14b02a4`); **B2R_3 high-q retuning is STOPPED at mandatory stop condition 2** because the existing seven generic-FBW tunables cannot clear the sea-level-Vmax lateral late-amplitude gates; **B2R_4/B2R_5 are not started**. The out-of-tree asset carries the F1 propulsion model with the authored generic-FBW defaults, not a tuned F1 winner. Tuning reports/known-bad matrix in `evidence/` remain the predecessor B2 vI evidence on the old asset and were not refreshed. See [B2R_3 high-q lateral stop report](../../Docs/Handoffs/B2R_HIGH_Q_LATERAL_STOP.md). This directory is a **derived engineering-estimate sibling** of `calibration/f16a/` for a generic 9 g/−3 g FBW F-16A Block 10-class fighter. It is not a production config, not a flight-test dataset and not promoted into `configs/`.

## Layout

| Path | Purpose |
| --- | --- |
| `SOURCES.md` | Pinned reference state, inherited provenance/licence notes and per-curve/scalar tag manifest. |
| `build_supersonic_airframe.py` | Stdlib-only deterministic generator; reads only committed `configs/f16-test-airframe.yaml`. |
| `generated/f16a_supersonic.yaml` | Generated continuous M 0.0–2.2 asset with B1 `mach_ac_shift`, `mach_wave_drag`, dual-regime propulsion and engine-backed thermal template. **Pass this directory to `bake-configs`; never the parent.** |
| `envelope-acceptance.yaml` / `ENVELOPE_ACCEPTANCE.md` | B2R_2 strict static acceptance bands and deterministic 10-gate report (F1 asset). |
| `f16a-supersonic.tune.yaml` | Predecessor B2 vI strict AircraftTuner spec (7 parameters, 17 train + 12 holdout, ±20% control-power/slew corners, 36 hard rules, calibrated regularization). It is frozen to the old vI hashes; B2R_3 stopped before re-anchoring/retuning it. |
| `evidence/README.md` + `evidence/tuning/` + `evidence/known_bad/` | Predecessor B2 vI deterministic tuning reports, hashes and known-bad matrix on the old asset; B2R_3 stopped before refreshing them for F1. `evidence/stop_highq/` holds the B2R_3 stop traces. |
| `Docs/Handoffs/TRACK_B2_SUPERSONIC_FIGHTER_PROFILE.md` | Full B2_1–B2_5 handoff, limits, review record and verification checklist. |

## Identity (F1 asset, B2R_1/B2R_2; FBW gains still authored defaults)

- Generated YAML: `be8fc572285e00ace5cdde97f635fbd487aa8aa8fa2f38dc152d9ad7b41dcd91` (74,803 bytes).
- Baked airframe pack `f16a_supersonic.simdef`: `ea4b9f8b272608b60bd01c60f61aff998e050f8597bd8e5030adf614138150dc`.
- Atmosphere pack `standard-atmosphere.simdef`: `9a805b4b2ac760697a8f6f1d212c1020402dc23b4f91b05a42fac1d130837824`.
- Out-of-tree two-pack (airframe + atmosphere) config-set hash: `0xabb752e25aeeb6b8` (the old vI two-pack hash was `0x117f1ecb0979ce3b`). Production `configs/` is untouched (`config-set-hash=0x9e3ec49cd3871533`, 17/17 legacy packs identical).

## Commands

```text
# regenerate asset deterministically (writes only generated/f16a_supersonic.yaml)
python calibration/f16a_supersonic/build_supersonic_airframe.py

# bake frozen packs to a new directory, then run static envelope acceptance
dotnet SimCli/bin/Release/net8.0/SimCli.dll bake-configs calibration/f16a_supersonic/generated artifacts/b2r-packs
# add the committed standard-atmosphere.simdef (hash 9a805b4b...) to that directory and list both packs in packs.txt
dotnet SimCli/bin/Release/net8.0/SimCli.dll envelope artifacts/b2r-packs f16a_supersonic.simdef 9300 calibration/f16a_supersonic/envelope-acceptance.yaml calibration/f16a_supersonic/ENVELOPE_ACCEPTANCE.md

# offline tuner validation / evaluation / tuning (report-only; no promotion)
dotnet calibration/tools/AircraftTuner/bin/Release/net8.0/AircraftTuner.dll validate-spec calibration/f16a_supersonic/f16a-supersonic.tune.yaml
dotnet calibration/tools/AircraftTuner/bin/Release/net8.0/AircraftTuner.dll eval calibration/f16a_supersonic/f16a-supersonic.tune.yaml
dotnet calibration/tools/AircraftTuner/bin/Release/net8.0/AircraftTuner.dll tune calibration/f16a_supersonic/f16a-supersonic.tune.yaml --out-dir artifacts/b2-tune-repeat --workers 4
```

## Summary of evidence (B2 revision through B2R_2)

- F1 propulsion (`d0e509f`/`3f8fd91`): AB and dry MIL density lapse `sigma_geom^0.80` with SimCore geometric-to-geopotential ISA alignment; rebalanced `RAM_FACTOR` (1.250 at M1.0, 2.160 at M2.0) and dry transonic `MIL_RAM_BOOST`; aero tables unchanged. 10 km M1.0 AB 52.43 kN vs provisional ICAS 52.21 / NESC 53.93; 11 km M1.0 47.43 kN vs ICAS 45.64 / NESC 46.87. High-Mach ram is an estimate constrained by the 11 km top-speed band; see `SOURCES.md` for the explicit accuracy label, cross-check tables and dry-MIL caveat.
- Envelope (`14b02a4`): all 10 B2R_2 gates pass on the F1 asset — SL top M1.1764 / q 98.16 kPa; 11 km top M1.9826 / TAS 585.19 m/s; transonic 31/31 positive `Ps`, min 78.56 m/s at M1.15, `dt` 33.17 s in [26,42] s; 10/10 trim knots dry (worst 1.53e-12); 4/4 trim probes; gap 6/6; SL G-capped turn 20.8766°/s (bank-g 7.0021, force Nz 6.5467); 4.6 km G-capped turn 13.4513°/s (bank-g 5.2438, force Nz 4.9520, TAS 208.935/M0.6485); dry MIL top at 11 km M1.37314 and six positive dry-Ps probes. Report is byte-identical on rerun (SHA-256 `e98275f2df8d1658e62a578e027cd62fce1eab208784c16219c567916f13b9e2`).
- B2R_3 high-q tuning: **STOPPED, not passed.** The F1 baseline itself fails the original pitch-pull overshoot corner at 10.5 km M0.90 (0.72063 > 0.65) and the original load late-zero-crossing gate at 1 km M1.32 (3 > 2), and fails roll/yaw/sideslip late-amplitude gates at the SL Vmax full-stick pull (worst 0.2461/0.2426/0.1024 vs limits 0.04/0.08/0.08). Across 7-parameter bound-vertex, Latin-hypercube, factorial and directed sweeps, **no legal tunable point passes all three SL Vmax lateral gates** at the audit's 5 s window (best still >2× limit on yaw; roll floors above limit); candidates that pass at a longer 9 s window fail multiple low-q/holdout handling gates. Full evidence and traces: `Docs/Handoffs/B2R_HIGH_Q_LATERAL_STOP.md` and `evidence/stop_highq/`.
- Predecessor B2 vI tuning evidence (old asset, superseded for F1): 40/40 evaluations, winner `roll_damping_s=0.5375`, `yaw_damping_s=1.95`, other five anchored; P 12.4889→9.4609, R 0→0.305, total 12.4889→9.7659. That winner fails the new high-q gates (1 km M1.25/M1.32 roll/yaw/sideslip late amplitude) and was not carried forward. The old 22-candidate known-bad matrix remains in `evidence/known_bad/` as historical evidence only.

## Scope and limits

Generic FBW, not measured FLCS/CAT I; aerodynamic/propulsion/thermal curves are tagged engineering estimates; no `SimCore/` or `configs/` change; no gain promotion. Static envelope gates are bare-airframe/ISA at pinned mass; tuning gates are test-side offline 6-DOF limits, not MIL-STD, structural, G-LOC or operational clearance. Predecessor B2 full-reversal +9 g gates were pinned only at the untrimmed high-q subsonic subset; trimmed M1.10 at kδe=0.80 gives 2 flips (still failing settling), trimmed M1.10 nominal settles in 3.225 s, trimmed M0.90 nominal settles in 1.4333 s with 4 flips, and trimmed M0.90 kδe=0.80 fails settling at 4.6 s — see `evidence/README.md` for the corrected F4 wording. B2R_3 did not produce a tuned F1 winner: the SL Vmax lateral residual is unresolved, long-window passes are window-dependent and fail low-q gates, and no gate was weakened, no tunable range was expanded and no control-law/SimCore change was made. Promotion/ConfigSetHash/EO-IR seed effects remain outside this work.
