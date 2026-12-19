# Moldarium procedure for RadarFitter calibration

Status: current

This procedure defines the end-to-end Moldarium and `RadarFitter` workflow for calibrating a `role: radar` asset against real-life (RL) performance anchors. For `RadarFitter` schemas, optimizer internals, and output-guard contracts, see [CALIBRATION_TOOLS.md](CALIBRATION_TOOLS.md) and [calibration/tools/README.md](../calibration/tools/README.md).

## Register and approve a Moldarium calibration objective

Register a Moldarium objective on the project-bound `moldarium-skydwell` server before running a calibration slice that will modify `configs/` or `SimTests/`.

1. Call `objective_register` with explicit, concrete criteria covering:
   - the target `.fit.yaml` path and output report paths under `calibration/<platform>/`;
   - the target radar YAML and component paths to be updated with `[CALIBRATED]` tags;
   - strict hardware-freeze compliance (no `--allow-hardware-override`, no edits to `SimCore/`, `SimCli/`, `calibration/tools/`, or unrelated packs under `configs/`);
   - required verification gates (`dotnet format`, Release + `SIM_INVARIANTS` test suites, `verify-configs`, unchanged `monte-carlo-pk` digest, and independent review).
2. Stop and ask the user to approve the registration event in their terminal before submitting for review:

```powershell
moldarium objective approve --as-user <event_id>
```

Never run `--as-user` as an agent. If scope changes mid-task, submit a proposal and wait for the user to run `moldarium objective promote --as-user <proposal_event_id>`.

## Author a radar fit specification

Place each calibration specification under `calibration/<platform>/<radar>.fit.yaml` (for example, `calibration/f16a/apg66.fit.yaml`).

- **Freeze `[SOURCE]` hardware:** Tune only `[DERIVE]` and `[MODEL]` parameters permitted by `RadarFitter`'s hardware-freeze policy. Never pass `--allow-hardware-override` in a production calibration run.
- **Keep the fit identifiable:** Author at least as many independent RL anchors as tunable parameters (`parameters.Count <= anchors.Count`). Do not release collinear parameters together (for example, `receiver.noise_figure_lin` and `waveform.system_loss_lin` form an unidentifiable product ridge on SNR-only anchors).
- **Center range bands accurately:** When a published source states a range band `[R_min, R_max]`, set `expected_range_m` to the midpoint `0.5 * (R_min + R_max)` and `tolerance_m` to the half-width `0.5 * (R_max - R_min)` so `expected ± tolerance` matches the cited band exactly.
- **Choose the right anchor kind:** Use `detection_range` only where `Pd(R)` is monotone across `[range_min_m, range_max_m]`. Use `pd_at_range` for beaming/MLC notches, LPRF blind-speed regions, or HPRF eclipsing zones where `Pd(R)` is non-monotone.
- **Record provenance:** Cite every public source, unit conversion, and profile index mapping (`mode_profiles[i]`) in comments at the top of the `.fit.yaml` file.

## Run RadarFitter validation, baseline evaluation, and fitting

Build `RadarFitter` in Release mode once, then run `validate-spec`, `eval`, and `fit` from the repository root with report outputs written under `calibration/<platform>/` (never under `configs/`):

```powershell
dotnet build calibration/tools/RadarFitter/RadarFitter.csproj -c Release -m:1 -nodeReuse:false

dotnet run --project calibration/tools/RadarFitter -c Release --no-build -- `
  validate-spec calibration/f16a/apg66.fit.yaml

dotnet run --project calibration/tools/RadarFitter -c Release --no-build -- `
  eval calibration/f16a/apg66.fit.yaml

dotnet run --project calibration/tools/RadarFitter -c Release --no-build -- `
  fit calibration/f16a/apg66.fit.yaml `
  --out-report calibration/f16a/apg66-calibration-report.md `
  --out-json calibration/f16a/apg66-calibration-report.json
```

`RadarFitter` never modifies `configs/` directly; it emits a console summary, Markdown and JSON reports, and a proposal-only YAML patch block for manual review.

## Handle bound hits and physics limits honestly

Treat a `parameter_hit_bound` warning as a diagnostic signal about the simulation model, not a prompt to loosen bounds.

- **Do not widen physical bounds to force a lower loss.** If a parameter reaches its physical ceiling or floor, keep the declared box and disclose the value as a censored optimum in the `.fit.yaml` comments, calibrated YAML provenance, calibration report, and handoff.
- **Record durable physics findings in Moldarium:** When a bound hit exposes a modeling limit (for example, head-on look-down detection being noise-limited because diffuse sidelobe clutter is not modeled yet), record it as an `observed` knowledge item via `moldarium knowledge put` citing the fit spec, calibration report, and relevant `SimCore` file. Only the user accepts knowledge records.

## Apply calibrated values and verify repository gates

After inspecting the fitted report, manually apply only the vetted `[DERIVE]`/`[MODEL]` leaves to the target radar YAML or its modular component files under `configs/components/radar/<name>/`.

1. Tag every updated field `# [CALIBRATED]` with the fit spec path, seed, final loss, and any bound-hit disclosure.
2. Re-run `RadarFitter eval <spec.fit.yaml>` against the updated YAML and verify that the evaluated loss and anchor values reproduce the fitted report.
3. Update pack SHA-256 and `config-set-hash` assertions only for the calibrated radar, and verify that all other baked packs remain byte-identical.
4. Run the full repository verification gates before requesting review:
   - `dotnet format --verify-no-changes --no-restore`
   - `dotnet build -c Release -m:1 -nodeReuse:false` (0 warnings, 0 errors)
   - Full standard suite (`Release`) and `SIM_INVARIANTS` suite (`-p:SimInvariants=true`) via `SimTests/bin/Release/net8.0/Skydwell.XunitRunner.dll` (rebuild normal Release afterward)
   - `dotnet run --project SimCli -c Release --no-build -- verify-configs configs/`
   - `dotnet run --project SimCli -c Release --no-build -- monte-carlo-pk` (confirm digest, allocation PASS, and timing PASS)

## Complete independent Moldarium review and closure

Commit the fit spec, generated reports, calibrated YAML, updated tests, and handoff on `main`, then complete independent Moldarium review before closing the objective:

1. Call `review_request` on `moldarium-skydwell` with the full commit SHA and linked objective/batch metadata, then `review_run` and `review_wait`.
2. Preserve every review report under `Docs/Handoffs/`. If `changes_requested` is returned, fix all findings in a new commit (including the round-1 report) and re-run independent review.
3. After `approved` with no open findings, commit the approval report and closure bookkeeping, and mark the objective criteria `met` for user verification.
