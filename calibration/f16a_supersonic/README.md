# Track B2 derived supersonic fighter asset (out-of-tree)

Status: implemented, tested and independently reviewed; user verification remains separate. This directory is a **derived engineering-estimate sibling** of `calibration/f16a/` for a generic 9 g/−3 g FBW F-16A Block 10-class fighter. It is not a production config, not a flight-test dataset and not promoted into `configs/`.

## Layout

| Path | Purpose |
| --- | --- |
| `SOURCES.md` | Pinned reference state, inherited provenance/licence notes and per-curve/scalar tag manifest. |
| `build_supersonic_airframe.py` | Stdlib-only deterministic generator; reads only committed `configs/f16-test-airframe.yaml`. |
| `generated/f16a_supersonic.yaml` | Generated continuous M 0.0–2.2 asset with B1 `mach_ac_shift`, `mach_wave_drag`, dual-regime propulsion and engine-backed thermal template. **Pass this directory to `bake-configs`; never the parent.** |
| `envelope-acceptance.yaml` / `ENVELOPE_ACCEPTANCE.md` | Strict static acceptance bands and deterministic 7-gate report. |
| `f16a-supersonic.tune.yaml` | Strict AircraftTuner spec (7 parameters, 17 train + 12 holdout, ±20% control-power/slew corners, 36 hard rules, calibrated regularization). |
| `evidence/README.md` + `evidence/tuning/` + `evidence/known_bad/` | Deterministic tuning reports, byte-reproducibility hashes, 22-candidate known-bad gate matrix and raw `eval --set` logs. |
| `Docs/Handoffs/TRACK_B2_SUPERSONIC_FIGHTER_PROFILE.md` | Full B2_1–B2_5 handoff, limits, review record and verification checklist. |

## Identity (final vI)

- Generated YAML: `2c8dbd2593c3ce38d554360dfb673274f3fc0698fa749c184a29d5f3d90c8333` (73,754 bytes).
- Baked airframe pack `f16a_supersonic.simdef`: `1a19fefeb96ebc52b184b1ae65115ba191612c50c8eb426b2b84993c2aeb2d91`.
- Atmosphere pack `standard-atmosphere.simdef`: `9a805b4b2ac760697a8f6f1d212c1020402dc23b4f91b05a42fac1d130837824`.
- Out-of-tree one-airframe bake config hash: `0x117f1ecb0979ce3b`. Production `configs/` is untouched (`config-set-hash=0x9e3ec49cd3871533`).

## Commands

```text
# regenerate asset deterministically (writes only generated/f16a_supersonic.yaml)
python calibration/f16a_supersonic/build_supersonic_airframe.py

# bake frozen packs to a new directory, then run static envelope acceptance
dotnet SimCli/bin/Release/net8.0/SimCli.dll bake-configs calibration/f16a_supersonic/generated artifacts/b2-packs-final
dotnet SimCli/bin/Release/net8.0/SimCli.dll envelope artifacts/b2-packs-final f16a_supersonic.simdef 9300 calibration/f16a_supersonic/envelope-acceptance.yaml calibration/f16a_supersonic/ENVELOPE_ACCEPTANCE.md

# offline tuner validation / evaluation / tuning (report-only; no promotion)
dotnet calibration/tools/AircraftTuner/bin/Release/net8.0/AircraftTuner.dll validate-spec calibration/f16a_supersonic/f16a-supersonic.tune.yaml
dotnet calibration/tools/AircraftTuner/bin/Release/net8.0/AircraftTuner.dll eval calibration/f16a_supersonic/f16a-supersonic.tune.yaml
dotnet calibration/tools/AircraftTuner/bin/Release/net8.0/AircraftTuner.dll tune calibration/f16a_supersonic/f16a-supersonic.tune.yaml --out-dir artifacts/b2-tune-repeat --workers 4
```

## Summary of evidence

- Envelope: all 7 gates pass — SL top Mach 1.1752 / q 97.96 kPa; 11 km top Mach 2.0260 / TAS 597.97 m/s; transonic M0.90→1.20 31/31 positive `Ps` (min 166.92 m/s, diagnostic `dt` 16.78 s); 10/10 trim knots dry at 10 km (worst residual 1.5e-12); 4/4 dry+AB trim probes; gap classification 6/6; 4.6 km G-capped sustained turn 14.8507°/s at 6.661 g, Ps +0.0003. Report reruns are byte-identical.
- Tuning: status `train_feasible_holdout_passed_no_promotion`, 40/40 evaluations, winner `roll_damping_s=0.5375`, `yaw_damping_s=1.95`, other five parameters anchored. P `12.4889→9.4609`, R `0→0.305`, total `12.4889→9.7659`, `R/(P+R)=3.123%` (1–5% band). 119 train/corner + 12 holdout conditions pass. Full −1→+1 reversal pins: worst overshoot 0.3088 g / 2.583%, worst settling 1.758 s, one elevator sign reversal. Tuning reports are worker-independent and byte-identical on repeat.
- Known-bad: 22 candidates; 16 rejected, including brittle low-damping/high-gain pitch candidates failing reversal overshoot/reversal-count/settling gates and `track_a_lateral_tail` failing the roll-peak non-regression gate. Four trade-off probes pass all rules on this envelope (max q≈77 kPa) and are dominated; the flat-tail residual is disclosed in `evidence/README.md`.

## Scope and limits

Generic FBW, not measured FLCS/CAT I; aerodynamic/propulsion/thermal curves are tagged engineering estimates; no `SimCore/` or `configs/` change; no gain promotion. Static envelope gates are bare-airframe/ISA at pinned mass; tuning gates are test-side offline 6-DOF limits, not MIL-STD, structural, G-LOC or operational clearance. Full-reversal +9 g gates are pinned only at the untrimmed high-q subsonic subset that is corner-robust across all ±20% corners; nominal untrimmed 4.6 km M0.90 passes the four reversal gates but its kδe=0.80 corner fails settling, and trimmed starts are worse: 4.6 km M0.95/1.00/1.10 nominal give four elevator sign flips in every corner and settling 1.717/2.158/3.225 s, kδe=0.80 gives 4.6 s, and 11 km full-stick recovery reaches only ~8.3–8.5 g. Transonic/supersonic/high-alt regimes use step pulls, loaded rolling pulls, roll/yaw reversals and low-q AoA-limited pulls; no transonic or supersonic full-reversal overshoot/settling claim is made. High-q flat-tail sensitivity above ~77 kPa and promotion/ConfigSetHash/EO-IR seed effects are outside B2.
