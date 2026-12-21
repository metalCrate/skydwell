# Offline calibration tools

`calibration/tools/` is the shared home for offline calibration and fitting utilities. A tool here fits uncertain values of a simulator asset to real-life (RL) performance anchors, runs the simulator's own deterministic kernels in process, and prints a report plus a YAML patch for a human to review and apply. Nothing in this directory is part of the simulator runtime or its test suite, and nothing here edits `configs/`.

`RadarFitter` fits `role: radar` YAML assets against real-life anchors. `AircraftTuner` is the aircraft control-tuning and handling-evaluation harness; it tunes bounded anchored FWBs and evaluates lexicographic handling gates without writing configs. For the architecture, the reasoning behind the hardware freeze, determinism guarantees and calibration limits, read [Offline calibration tools](../../Docs/CALIBRATION_TOOLS.md). This README is the practical guide.

## Layout

| Path | What it is |
| --- | --- |
| [RadarFitter/](RadarFitter/) | Standalone .NET 8 console app. It references [SimCore](../../SimCore/SimCore.csproj) and [SimCli](../../SimCli/SimCli.csproj) as libraries and uses YamlDotNet 16.3.0. |
| [RadarFitter/Samples/cold-war-mprf-sample.fit.yaml](RadarFitter/Samples/cold-war-mprf-sample.fit.yaml) | Sample fit specification for the illustrative [Cold War reference radar](../../configs/reference/cold-war/mprf-fighter-radar.yaml): three tuned parameters, five RL anchors. |
| [RadarFitter.Tests/](RadarFitter.Tests/) | Separate test project for `RadarFitter`: spec validation, hardware freeze, modular configs, optimizer, report writer, scenario/CLI behaviour, the sample spec and `ReviewFixTests` (review regressions for auto-created patch blocks, raw authored-asset and YAML/component validation, and output-path guards). |
| [AircraftTuner/](AircraftTuner/) | Standalone offline .NET 8 aircraft control-tuning/handling harness. Its [README](AircraftTuner/README.md), [samples](AircraftTuner/Samples/), synthetic [fixture](AircraftTuner/Fixtures/synthetic-trainer.yaml) and [evidence](AircraftTuner/Evidence/) cover the strict spec, generic-FBW adapter, scenarios, gates, search and reports. |
| [AircraftTuner.Tests/](AircraftTuner.Tests/) | Separate test project for `AircraftTuner`: architecture/zero-SimCore-edit checks, strict spec rejection, adapter field mapping and default/legacy shapes, known-bad gate rejection, train/corner/holdout semantics, deterministic search across worker counts, output guards and report contents. |
| [Calibration.Optimization/](Calibration.Optimization/) | Shared deterministic pattern-search/Nelder–Mead/hybrid optimizer library used by both `RadarFitter` and `AircraftTuner`; references no simulator project. Extracted behavior-preservingly from `RadarFitter` with golden before/after evidence. |

Other directories under `calibration/` (`f16a/`, `p51d/`) hold aircraft-specific calibration material (reference data, targets and helper scripts). They are not part of `calibration/tools/`.

Future fitters for EO/IR seekers, airframes and ordnance belong under `calibration/tools/` as sibling projects; see [Adding a new fitter](#adding-a-new-fitter).

## Quick start

Run these from the repository root with the .NET 8 SDK installed. The sample is a representative calibration exercise against an illustrative reference config; its result is not a historical calibration.

```text
# Build the tool.
dotnet build calibration/tools/RadarFitter/RadarFitter.csproj -c Release -m:1 -nodeReuse:false

# Build and run its tests (separate project, not part of SimTests).
dotnet build calibration/tools/RadarFitter.Tests/RadarFitter.Tests.csproj -c Release -m:1 -nodeReuse:false
dotnet test calibration/tools/RadarFitter.Tests/RadarFitter.Tests.csproj -c Release --no-build -m:1 -nodeReuse:false

# Validate the spec, evaluate the radar at its authored values projected into the bounds, then fit.
dotnet run --project calibration/tools/RadarFitter -c Release -- validate-spec calibration/tools/RadarFitter/Samples/cold-war-mprf-sample.fit.yaml
dotnet run --project calibration/tools/RadarFitter -c Release -- eval calibration/tools/RadarFitter/Samples/cold-war-mprf-sample.fit.yaml
dotnet run --project calibration/tools/RadarFitter -c Release -- fit calibration/tools/RadarFitter/Samples/cold-war-mprf-sample.fit.yaml
```

`-m:1 -nodeReuse:false` keeps the build single-node and leaves no reusable MSBuild nodes, so it does not contend with other builds in the same checkout. Once built, `dotnet run --no-build --project calibration/tools/RadarFitter -c Release -- ...` skips the build check when iterating on specs.

The sample fits three parameters — `receiver.min_detectable_signal_w` (log10, `[1e-18, 1e-12]` W), `aperture.search_rate_hz` (linear, `[5, 80]` Hz) and `tracker.imm.transition_ca_to_ca` (linear, `[0.90, 0.995]`) — against five anchors: `detection-40nm` (`detection_range`, RWS look-up, Pd 0.50 at 74,080 m), `beaming-notch` (`pd_at_range`, RWS look-down, Pd must stay `<= 0.05` at 37,040 m, weight 2), `firm-track-lookdown` and `firm-track-coalt` (`firm_track_range`, RWS, 80% Firm within 4 s at 46,000 m and 50,500 m) and `track-rms-5g` (`track_rms_error`, STT, 5 g turn for 6 s at 25 km, 170 m). Its header comments explain the physical role of each parameter and anchor. It deliberately does **not** tune `system_loss_lin` or `noise_figure_lin`: with this anchor set the minimal-loss basin for the sensitivity floor and search rate is narrow, and leaving loss and noise free as well let the hybrid search wander into a worse loss/noise/search-rate compromise. Those fields remain ordinary tunables for other specs.

The sample is not instant: in the recorded runs `validate-spec` took about 0.2 s, `eval` about 1 s and `fit` about 45 s (43–47 s observed on this machine; timings vary), for 160 evaluations with 20 trials per anchor. The fit takes the `hybrid` optimizer through all 160 evaluations and both restarts; the deterministic outcome was:

| Item | Recorded sample result |
| --- | --- |
| `validate-spec` | OK; 3 parameters (2 linear, 1 log10), 5 anchors (1 detection, 1 Pd, 2 firm-track, 1 track-RMS); no warnings |
| `eval` | Initial loss `129.04286`; simulated values: detection 106523.9 m, beaming Pd 0.0000, firm-track look-down 39129.639 m, firm-track co-alt 58330.688 m, track RMS 173.385 m |
| `fit` | Loss `129.04286 -> 0.029739848`; 160 / 160 evaluations, 2 of 2 restarts, 0 invalid candidates, no warnings, no bound hits |
| Fitted values | `min_detectable_signal_w = 5.8558843271845326E-15`; `search_rate_hz = 27.8697812812233`; `transition_ca_to_ca = 0.9827249999149122` |
| Fitted anchor results | detection 73778.534 m (residual `-0.10049`); beaming Pd 0.0000 (`0`); firm-track look-down 46138.916 m (`+0.046305`); firm-track co-alt 50896.606 m (`+0.1322`); track RMS 170.09 m (`+0.0045032`) |

The fitted values and residuals are deterministic for the same runtime and inputs; timings depend on the machine and load, so expect `fit` to take tens of seconds rather than a fixed number (43–47 s on this machine).

The `track-rms-5g` target is 170 m because the Cold War reference aperture has zero elevation field of regard: STT cue requests are rejected and the tracker coasts between raster passes, so the manoeuvre RMS is dominated by that raster/coast behaviour rather than by filter noise. On that radar in STT, `tracker.imm.ca_process_noise_m2ps5` is inert; `tracker.imm.transition_ca_to_ca` is the responsive IMM knob the sample tunes.

`fit` can also write a Markdown report and a JSON summary to paths you choose:

```text
dotnet run --project calibration/tools/RadarFitter -c Release -- fit calibration/tools/RadarFitter/Samples/cold-war-mprf-sample.fit.yaml --out-report artifacts/radar-fit-report.md --out-json artifacts/radar-fit-summary.json
```

Both output files are optional; stdout always carries the summary, tables, metadata, warnings and YAML patch. The tool writes only the report files it is given. It never writes under `config_root` or any `configs/` directory, and never overwrites the radar YAML or the fit spec: put reports outside the authoring tree, for example under `artifacts/` when `config_root` is `configs` (`artifacts/` works for the sample because its `config_root` is `configs`, not the repository root). If a spec sets `config_root: .`, the whole authoring root is protected and outputs must be outside it. Before comparing an output path with the radar YAML, the fit spec or the resolved `config_root`, the CLI resolves links, junctions and other reparse points in existing output-path components to their real target, and applies the `configs` segment rule to the resolved path too; an output that reaches `config_root`, any `configs` directory, the radar YAML or the fit spec through a symlink or junction is rejected exactly like the direct path. The guard runs before optimization or any file write, and rejects a forbidden path as a usage error (exit `2`, error and full usage on stderr), writing nothing. When reports are requested, both documents are rendered in memory, each requested output is staged to a temporary file in its destination directory, and the staged moves are then committed together; if staging or committing either output fails, the first output is rolled back (removed if newly created, restored from its backup if it pre-existed) and the run exits `1` with `error: ...` on stderr, stdout empty, and neither new nor partial report left in place (see [Reading the output and warnings](#reading-the-output-and-warnings)).

| Command | What it does |
| --- | --- |
| `validate-spec <spec.fit.yaml> [--allow-hardware-override]` | Checks the spec against the schema, the hardware freeze policy, parameter paths and the target radar YAML, bakes the **unmodified authored radar** and its referenced components with `ConfigBaker.Bake` (no patching, no auto-created blocks), and verifies that the projected initial point bakes and loads; prints a validation summary. Does not run anchors or optimize, and never repairs an invalid authored asset. Run this first. |
| `eval <spec.fit.yaml> [--allow-hardware-override]` | Evaluates every anchor once at the authored values projected into each parameter's `[min, max]` bounds (the same initial point `fit` starts from) and prints the parameter table, anchor table and initial loss. No search, no YAML patch. Use it to sanity-check the anchors before searching. |
| `fit <spec.fit.yaml> [--out-report <file>] [--out-json <file>] [--allow-hardware-override]` | Evaluates the projected initial point, runs the optimizer, rebuilds and re-evaluates the best candidate, and prints the parameter table, anchor fit table, run metadata, warnings and YAML patch. |

`--allow-hardware-override` is accepted by all three commands. `--out-report` and `--out-json` are accepted only by `fit`; passing them to another command is a usage error. Options may come before or after the spec path, and exactly one spec path is allowed. `-h` / `--help` prints usage and exits `0`. Exit codes: `0` success, `1` validation or runtime failure (`error: ...` on stderr; no patch, and no new or partial report — output-write failures roll back as described under [Reading the output and warnings](#reading-the-output-and-warnings)), `2` usage error. Every exit-2 usage error prints the error and the full usage text on stderr. Warnings go to stderr and do not change the exit code. For `fit`, either report path is also a usage error if, after resolving links, junctions and other reparse points in existing path components to the real target, it equals the radar YAML path or the fit spec path, lies inside the resolved `config_root`, contains a path segment named `configs` (case-insensitive), or names the same file as the other output option; a linked or junctioned path that reaches any of those protected locations is rejected like the direct path. The check runs before optimization and no file is written if any guard fails. `validate-spec` and `eval` write no files.

## Quick .fit.yaml reference

A fit specification is strict YAML: unknown or duplicate keys, non-finite numbers and out-of-range values are rejected. The full reference and an annotated example are in [Fit specification format](../../Docs/CALIBRATION_TOOLS.md#fit-specification-format). The [sample spec](RadarFitter/Samples/cold-war-mprf-sample.fit.yaml) is the best starting point.

Top level:

| Key | Required | Default / allowed values |
| --- | --- | --- |
| `radar_yaml` | yes | Path to the `role: radar` YAML to fit. |
| `config_root` | no | `configs`. Authoring root passed to the baker and the base for component `ref:` paths. |
| `seed` | no | `123456789`. Unsigned integer master seed. |
| `trials` | no | `80`. Integer in `[10, 2000]`; Monte Carlo trials per anchor, driven by per-trial seeds shared across candidates (see [Determinism and common random numbers](#determinism-and-common-random-numbers)). |
| `optimizer` | no | `method`: `pattern_search` \| `nelder_mead` \| `hybrid` (default `hybrid`); `max_evaluations`: `160`, integer `[10, 5000]`; `restarts`: `2`, integer `[0, 16]`; `tolerance`: `1.0e-4`, `> 0`. |
| `parameters` | yes | Non-empty list of tunables to fit. |
| `anchors` | yes | Non-empty list of RL anchors to score. |

Each `parameters` entry: `path` (dot-separated YAML path, for example `receiver.noise_figure_lin` or `mode_profiles[0].waveform.system_loss_lin`; only `mode_profiles` may carry `[i]`; no duplicates, including equivalent leading-zero index spellings such as `mode_profiles[00]` and `mode_profiles[0]`), `min` and `max` (finite, `min < max`, `min > 0` for log scale), optional `scale: linear | log10` (default `linear`).

Each anchor takes these common keys:

| Key | Required | Default / allowed values |
| --- | --- | --- |
| `id` | yes | Unique; `[A-Za-z0-9][A-Za-z0-9_.-]*`. |
| `kind` | yes | `detection_range`, `pd_at_range`, `firm_track_range` or `track_rms_error`. |
| `radar_mode` | yes | `rws`, `vs`, `tws`, `sam`, `stt`, `acm` or `ram`. |
| `prf_regime` | no | `lprf`, `mprf`, `hprf` or `cw`. Omitted means no PRF override (`OverridePrfRegime` is not set). |
| `geometry` | no | `look_up` (default) or `look_down`; `look_up` requires `target_alt_m >= radar_alt_m`, `look_down` requires `radar_alt_m > 0` and `target_alt_m <= radar_alt_m`. |
| `radar_alt_m`, `target_alt_m` | yes | Metres, `>= 0`. |
| `target_rcs_m2` | yes | Square metres, `> 0`. |
| `target_speed_mps` | yes | Metres per second, `> 0`. |
| `target_aspect_deg` | no | Any finite number of degrees; checked for finiteness only, not range-restricted. By convention `0` (default) is head-on, `90` beaming, `180` tail-chase. Initial heading for `track_rms_error`; target velocity direction otherwise. |
| `weight` | no | `1.0`; must be `> 0`. |

Kind-specific keys (no others are accepted for that kind):

| Kind | Additional keys |
| --- | --- |
| `detection_range` | `target_pd` in `(0, 1)`; `swerling_case` integer `0..4` (default `1`); `expected_range_m`; `range_min_m > 0`; `range_max_m > range_min_m`; `expected_range_m` must lie in `[range_min_m, range_max_m]`; `tolerance_m > 0`. |
| `pd_at_range` | `range_m > 0`; `swerling_case` integer `0..4` (default `1`); exactly one of `expected_pd`, `min_pd`, `max_pd`, each in `(0, 1)`; `tolerance_pd > 0`. |
| `firm_track_range` | `max_scan_time_s > 0`; `required_firm_fraction` in `(0, 1]`; `expected_range_m`; `range_min_m > 0`; `range_max_m > range_min_m`; `expected_range_m` in `[range_min_m, range_max_m]`; `tolerance_m > 0`. No `swerling_case` (SimWorld targets use Swerling 1). |
| `track_rms_error` | `range_m > 0`; `target_maneuver_g >= 0`; `duration_s > 1.5` (warm-up is `1.5 s`); exactly one of `expected_pos_rms_m`, `min_pos_rms_m`, `max_pos_rms_m`, each `>= 0`; `tolerance_m > 0`. |

`expected_*` keys produce an equality residual. `min_*` and `max_*` keys produce a one-sided residual that is zero on the allowed side of the target. `swerling_case` is accepted only on `detection_range` and `pd_at_range`; on `firm_track_range` and `track_rms_error` it is rejected as an unknown key.

`detection_range` infers a range by a 14-step bisection that assumes `Pd` falls monotonically with range. SimCore does not guarantee that: HPRF pulse eclipsing, LPRF blind-speed notches and MLC/clutter effects can make empirical `Pd(R)` non-monotone, and the bisection can then settle near a notch band while still reporting a zero bracket penalty. A zero-penalty `detection_range` result is a crossing found by the bisection rule, not proof of a clean or maximal detection range. Where eclipsing, blind-speed or HPRF-notch effects matter, use `pd_at_range` anchors at explicit ranges (and/or avoid those regimes) instead.

Relative `radar_yaml` and `config_root` paths are resolved against the current working directory, then the spec file's directory, then the nearest ancestor containing `Skydwell.sln` (of the spec directory, then of the working directory); the first candidate that exists wins. Because the working directory is tried first, a spec outside the repository that says `config_root: configs` picks up the repository's `configs/` when run from the repository root. A package with its own `configs/` therefore needs absolute paths (or must be run with its own directory as the working directory). Component `ref:` paths inside the radar YAML are relative to `config_root`, not to the radar file's directory; they must stay under `config_root`, may not pass through reparse points or links, and may nest at most four active component references.

**YAML and component validation.** The fitter applies the baker's structural rules when loading the radar and its components: YAML anchors, aliases, explicit tags and merge keys are rejected; mapping keys must be scalar and unique; nesting deeper than 16 levels and any source file over 1 MiB (1,048,576 characters) are rejected; the radar YAML may not be a reparse point or link. A radar or component package outside those rules is rejected rather than silently accepted. Before any parameter patching, the raw authored radar and its referenced components must bake with `ConfigBaker.Bake`; auto-created blocks exist only for candidates and the patch proposal, so a `tracker.imm.*` parameter cannot rescue an `imm_kalman` radar that omits its required `tracker.imm` block.

## Hardware freeze at a glance

`[SOURCE]` hardware is frozen by default; only `[DERIVE]`/`[MODEL]` tunables may be fitted. The rule is enforced by name before anything runs, then checked against the actual radar YAML. The authoritative lists and examples are in [Hardware freeze policy](../../Docs/CALIBRATION_TOOLS.md#hardware-freeze-policy).

**Frozen `[SOURCE]` keys** (any path segment equal to, or ending in `_<key>`, at the root or under `mode_profiles[i].`):

```text
peak_power_w  center_frequency_hz  bandwidth_hz  prf_hz  pulse_width_s  hop_set_size
mainlobe_gain_lin  half_beamwidth_rad  azimuth_half_width_rad  elevation_half_width_rad
bar_count  mechanical_slew_rate_radps  total_tr_modules  max_tracks  kind
```

**Tunable without override** (root or `mode_profiles[i].` as applicable):

- any leaf named `system_loss_lin`, `noise_figure_lin`, `min_detectable_signal_w`, `sidelobe_gain_lin`, `dwell_budget_s_per_sec`, `nominal_dwell_s`, `ram_dwell_s`, `search_rate_hz`, `track_rate_hz`, `terminal_stt_rate_hz` — for example `receiver.noise_figure_lin`, `receiver.system_loss_lin`, `receiver.antenna.sidelobe_gain_lin`, `aperture.dwell_budget_s_per_sec`, `mode_profiles[0].waveform.system_loss_lin`;
- `tracker.alpha_gain`, `tracker.beta_gain`, `tracker.gate_gamma`, `tracker.coast_threshold_s`, `tracker.drop_threshold_s`, `tracker.accel_decay_tau_s`, and any `tracker.imm.*` field;
- continuous numeric fields under `front_end.*` or `ccm.*`, at the root or inside a mode profile (for example `front_end.glint_factor`, `ccm.cross_eye_angle_scale_rad`, `mode_profiles[0].front_end.monopulse_slope_km`).

Notes:

- `tracker.alpha_gain` and `tracker.beta_gain` require `tracker.kind: alpha_beta`; `validate-spec` rejects them on `imm_kalman` (the default) and `raw_blip` radars. `tracker.accel_decay_tau_s` and most `tracker.imm.*` values are inert on non-IMM tiers, so fitting them does nothing.
- Integer and boolean fields (`front_end.cfar_reference_cells_half_n`, `front_end.non_coherent_integrations_n`, `front_end.bypass_*`, `ccm.bypass_ccm_gates`) and anything not listed are rejected. Unknown spec keys and unknown parameter names are rejected while the spec is parsed; an unknown `tracker.imm.*` field or a non-continuous `front_end.*`/`ccm.*` field is rejected when the parameter is bound to the radar asset (`validate-spec` reports these).
- For candidate bakes only, targeting a field under a missing `front_end:` or `ccm:` block auto-creates that block with sibling fields set to `FrontEndConfig.LegacyRadarDefault` or `CcmConfig.LegacyRadarDefault`; targeting `mode_profiles[i].front_end.*` or `mode_profiles[i].ccm.*` creates that profile's override block with the same legacy-default siblings. A `tracker.imm.*` parameter on an authored radar that validly omits `tracker.imm` (for example an `alpha_beta` or `raw_blip` radar) creates it for candidates with all six baker non-IMM defaults: `cv_process_noise_m2ps3: 2.0`, `ca_process_noise_m2ps5: 20.0`, `transition_cv_to_cv: 0.96`, `transition_ca_to_ca: 0.92`, `initial_vel_sigma_mps: 40.0`, `initial_accel_sigma_mps2: 20.0`. This never repairs an authored `imm_kalman` radar that lacks its required `tracker.imm`: the raw authored asset is baked unmodified before patching and is rejected even if the spec tunes `tracker.imm.*`.
- The fitter resolves modular `ref:`/`override:` components under the baker's structural rules and root jail before binding paths: referenced files must stay under `config_root`, may not pass through reparse points or links, and may nest at most four active references. A parameter path names the field in the resolved radar document, whether the block is inline or referenced.
- `--allow-hardware-override` is an escape hatch for deliberate hardware studies only. It lifts the freeze on the frozen keys listed in this section (other non-tunables stay rejected), still respects each parameter's `[min, max]`, and produces a `hardware override enabled` warning when at least one fitted parameter actually targets a frozen key. Do not commit such values as calibration without explicit provenance review.

## Determinism and common random numbers

`RadarFitter` is deterministic for fixed inputs. Each anchor/trial gets a seed derived from `(seed, anchorIndex, trialIndex)` by SplitMix64, and every candidate is evaluated with the same per-trial seeds. Whether candidates actually share identical realized draws depends on the anchor kind:

- **`pd_at_range` and `detection_range` (direct RF): true common random numbers.** Each range/trial evaluation starts a fresh RNG from the trial seed, so candidates consume identical draw sequences at each evaluated range and differences come from the parameters, not the draws.
- **`firm_track_range` and `track_rms_error` (closed-loop SimWorld): shared seeds, not guaranteed identical draws.** Each trial starts a fresh world from the same trial seed, but the world's RNG stream is state-dependent. Candidate-dependent early exits in the receiver (below minimum detectable signal, MLC notch, HPRF eclipsing, LPRF blind speed) can skip detection/noise draws, so different candidates may consume different numbers of draws and later dwell/tick noise can differ. Common seeds remove seed-selection noise between runs, but a candidate comparison on a tracking anchor is not strictly paired; part of an initial-to-fitted change there may be a different noise realization.

What is guaranteed: the same inputs, `seed`, `trials`, optimizer settings and runtime reproduce the same anchor values, loss, fitted parameters and reports (only `Elapsed ms` varies); the same candidate evaluated twice sees the same draws and values, so `eval`'s initial values match the `Initial` columns of `fit`; restart points are deterministic functions of `seed`. Determinism is scoped to the same runtime, machine and inputs, and changing the seed, anchor order or any input changes the realization. A fit is one realization, not an uncertainty estimate; repeat with another seed or more trials when anchors are trial-based. The full guarantees and limits are in [Common random numbers and determinism](../../Docs/CALIBRATION_TOOLS.md#common-random-numbers-and-determinism).

## Reading the output and warnings

`fit` prints the spec and radar paths, then these blocks in order:

1. **Parameters** — columns `Parameter Path`, `Scale`, `Bounds`, `Initial`, `Fitted`, `At Bound?`. On the console the columns are space-padded plain text separated by ` | `; the Markdown report renders the same columns as a single-spaced pipe table. `Initial` is the authored value after clamping into `[min, max]`. `At Bound?` reads `yes (min)`, `yes (max)` or `no`; it is `yes` when the fitted value lies within `1.0e-6` of that bound in normalised unit-cube coordinates.
2. **Anchor fit** — columns `Anchor ID`, `Kind`, `RL Target`, `Initial Sim`, `Fitted Sim`, `Residual`, `Weight` (space-padded on the console, single-spaced pipe table in Markdown). `RL Target` is e.g. `74080 m`, `170 m`, `<= 0.05 Pd` or `>= 0.8 Pd`. `Residual` is the normalised residual `e` (signed for equality anchors, non-negative for one-sided bounds), shown to five significant digits, e.g. `+0.123`; the out-of-bracket smoothing penalty and the weight are not included in that displayed number. `fit` shows the fitted residual; `eval` shows the initial residual. A `*` on a residual refers to an `* anchor notes:` line after the table (`<id>: <note>`) — for example `below bracket`, `above bracket` or `no track for M/N samples`.
3. **Run metadata** — `Seed`, `Method`, `Evaluations Used`, `Restarts Started`, `Trials per Anchor`, `Tolerance`, `Invalid Candidates`, `Initial Loss -> Fitted Loss`, `Elapsed ms`, and `Warnings: none` or a warning count followed by `- warning: ...` lines. Elapsed time is the only non-reproducible part.
4. **YAML patch** — after `--- YAML patch (proposal; not applied) ---`, a copy-paste fragment (not a full radar file) headed by `# [CALIBRATED] seed=... loss=...`, a target-radar comment and a reminder that it is a proposal. For every block that already exists in the authored radar (inline or via a component reference), it lists only the tuned leaves nested under their paths. Entries for `mode_profiles[i].*` appear as a sequence item with `# merge into existing mode_profiles[i]`: merge those values into that existing profile entry rather than replacing the list. When the patcher had to auto-create a block that the authored radar omitted, the proposal contains the complete auto-created block instead: all six `tracker.imm` fields (tuned leaves at fitted values, the others at the baker's non-IMM defaults: `cv_process_noise_m2ps3: 2.0`, `ca_process_noise_m2ps5: 20.0`, `transition_cv_to_cv: 0.96`, `transition_ca_to_ca: 0.92`, `initial_vel_sigma_mps: 40.0`, `initial_accel_sigma_mps2: 20.0`); the full `front_end` legacy block (all 12 fields, including the integer `cfar_reference_cells_half_n`, `non_coherent_integrations_n` and the booleans `bypass_coherent_filter`, `bypass_cfar_threshold`); or the full `ccm` legacy block (all 8 fields, including the boolean `bypass_ccm_gates`), for an auto-created `front_end:`/`ccm:` block. Non-continuous siblings are emitted verbatim at the candidate-patcher defaults, so the block bakes after pasting. Merging only the tuned leaf into a radar that omitted the block would leave a partial mapping that `ConfigBaker` rejects. For an existing block merge only its listed leaves; for an auto-created block paste the whole emitted block.

`eval` prints the same tables for the projected authored (initial) configuration with the fit-only columns shown as `-`, and the initial loss in the metadata; it does not run the optimizer and ends with `YAML patch: not produced by eval; run fit to generate calibrated values.` `validate-spec` prints the validation summary (`RadarFitter validate-spec: OK`, resolved paths, mode-profile count, settings and counts, `Initial point and base radar bake: OK` — the unmodified authored radar and its referenced components bake, and the projected initial point also bakes — and warnings). `--out-report` and `--out-json` write the optional Markdown report and JSON summary (see [Offline calibration tools](../../Docs/CALIBRATION_TOOLS.md#reading-fit-output-and-warnings) for the report sections and JSON keys); when written, stdout ends with `Markdown report written: <full path>` / `JSON summary written: <full path>`.

**Report writes are all-or-nothing on IO failure.** `fit` renders both requested documents in memory, stages each requested output to a temporary file in its own destination directory, and then commits the staged moves. If staging or committing either output fails — for example `--out-json` names an existing directory, or a permission or other IO error occurs — it rolls back: a newly created first output is removed, a pre-existing first output is restored from its backup, and temporary files are cleaned up. The run then exits `1` with `error: ...` on stderr, stdout stays empty (no report text and no `... written:` lines), and neither new nor partial report is left in place; a pre-existing target keeps its previous content. This rollback covers output-write failures reported by the run; it is not a crash-consistency guarantee if the process is killed between the two final moves. On success, stdout carries the report as usual and ends with `Markdown report written: <full path>` for `--out-report` and `JSON summary written: <full path>` for `--out-json`.

Warnings are written to stderr as `warning: <message>` lines and repeated in the stdout report (and in the Markdown/JSON outputs). The message prefixes and their JSON `code`s:

| Message begins | What it means | What to do |
| --- | --- | --- |
| `underdetermined:` (`underdetermined`) | More parameters than anchors. Non-fatal. | Many parameter combinations fit. Add anchors or fix/remove parameters; do not trust unique physical values. |
| `parameter hit bound:` (`parameter_hit_bound`) | A fitted value sits at its `min` or `max` (shown as `yes (min)` / `yes (max)`). | The bound may be too tight or the anchor may pull outside the physical box. The optimizer never violates bounds. Review the hardware/tunable range rather than blindly widening it; the bound value is not a calibrated estimate beyond the box. |
| `hardware override enabled:` (`hardware_override`) | `--allow-hardware-override` was passed and at least one fitted parameter targets frozen hardware. | Treat as a hardware study, not a calibration; require explicit provenance review before committing anything. |
| `initial value clamped:` (`initial_value_clamped`) | The authored radar value was outside the spec's `[min, max]`; the first start used the nearest bound. | Check the authored value and the bounds; `Initial` shows the value actually evaluated. |
| `invalid candidates:` (`invalid_candidates`) | One or more search candidates failed Bake/SimDef validation or simulation and scored `+inf` (counted in the metadata). | Read the last error; candidates that are invalid can never become the result, but many of them waste budget. |
| `anchor '<id>' out of bracket:` (`anchor_out_of_bracket`) | Fit-time warning emitted only for a range anchor (`detection_range` or `firm_track_range`) whose fitted note is non-empty: `below bracket` or `above bracket` means the crossing was not found inside `[range_min_m, range_max_m]`, the endpoint is reported with a smoothing penalty and the table marks the residual with `*`. | Inspect the bracket and the anchors. Widen the bracket only if RL evidence places the true range there; otherwise treat the anchor as not met. |

A `track_rms_error` note (`no track for <missing>/<total> samples`: those ticks had no Firm/Coasting estimate or an invalid one and scored `range_m^2`) is **not** a warning and never uses the out-of-bracket prefix or code. It appears only as ` *` on the residual and in the `* anchor notes:` lines. `eval` can show notes from the initial evaluation in the same way but never emits fit-time warnings.

Invalid candidates during the search score `+inf`, are counted in the metadata (`Invalid Candidates`), and never crash the optimizer; they cannot become the fitted result. The raw authored radar and its referenced component files are baked unmodified before any patching: an invalid authored asset fails `validate-spec`, `eval` and `fit`, and no parameter value or auto-created block can repair it (for example, an `imm_kalman` radar that omits `tracker.imm` is rejected even if the spec tunes `tracker.imm.*`). The projected initial point is evaluated separately and strictly: if it is invalid, or the initial evaluation is invalid or non-finite, `eval` and `fit` fail with `error: ...` and exit `1` without a report. `fit` also fails if the optimizer's best vector cannot be rebuilt and re-evaluated to a finite valid loss, so a successful fit never reports a `+inf` or `n/a` fitted result. If every `Fitted` value equals `Initial` and the two losses are equal, the search found no improving candidate (check the budget, the tolerance, invalid candidates, and whether the anchors already match the radar).

## Applying a fitted value

The tool never edits a config. After a fit:

1. Review the anchor residuals, bound hits and warnings; re-run with another seed or more trials when the anchors are trial-based and the fitted values look sensitive.
2. Merge the `[CALIBRATED]` values from the patch fragment into the radar YAML or the referenced component YAML by hand, keeping the seed/loss comments. For a block that already exists, merge only its listed fitted leaves; for `mode_profiles[i]` entries, merge into the existing profile item. For a block the proposal auto-created (one absent from the authored radar), paste the whole emitted block, including its default siblings, not just the tuned leaf, so the result bakes.
3. Run `validate-spec` (and the simulator's own config checks) on the edited config, then re-run `eval` with the same spec. The new `Initial Sim` values should match the previous `Fitted Sim` column and the loss should match the fitted loss.
4. Commit the config change with the anchor sources, the spec and the seed/loss marker so the value can be traced to the run that chose it.

## Adding a new fitter

`calibration/tools/` is intended to grow to EO/IR seekers, airframes and ordnance. Add a fitter as its own project under `calibration/tools/<Fitter>/`, with its own tests (`calibration/tools/<Fitter>.Tests/`) and samples. Follow the shared conventions in [Extending calibration tools to other assets](../../Docs/CALIBRATION_TOOLS.md#extending-calibration-tools-to-other-assets): standalone offline project that references SimCore/SimCli as libraries; strict spec with explicit bounds and frozen keys; per-asset freeze list with an explicit, reported override; deterministic per-trial seeds with an honestly documented common-random-number scope; candidates scored through the real baker, loader and SimCore kernels; reports plus a copy-paste patch; never write inside `config_root`, any `configs/` directory or over the asset YAML; never auto-commit.

## AircraftTuner quick start

`AircraftTuner` is a second, independent tool, not a RadarFitter mode. It reads a strict `schema_version: 1` tuning spec, maps a few bounded anchored shape parameters in memory through `ConfigBaker.Bake`/`SimDef.Load`, flies deterministic handling protocols in fresh `SimWorld`s and writes deterministic reports for review. See [AircraftTuner/README.md](AircraftTuner/README.md) for the full CLI/spec guide and [the design note](../../Docs/design/AIRCRAFT_TUNING_HARNESS.md) for architecture and limits.

```text
dotnet build calibration/tools/AircraftTuner/AircraftTuner.csproj -c Release -m:1 -nodeReuse:false
dotnet build calibration/tools/AircraftTuner.Tests/AircraftTuner.Tests.csproj -c Release -m:1 -nodeReuse:false
dotnet SimTests/bin/Release/net8.0/Skydwell.XunitRunner.dll calibration/tools/AircraftTuner.Tests/bin/Release/net8.0/AircraftTuner.Tests.dll

dotnet calibration/tools/AircraftTuner/bin/Release/net8.0/AircraftTuner.dll validate-spec calibration/tools/AircraftTuner/Samples/f16-generic-fbw.tune.yaml
dotnet calibration/tools/AircraftTuner/bin/Release/net8.0/AircraftTuner.dll eval calibration/tools/AircraftTuner/Samples/f16-generic-fbw.tune.yaml
dotnet calibration/tools/AircraftTuner/bin/Release/net8.0/AircraftTuner.dll tune calibration/tools/AircraftTuner/Samples/f16-generic-fbw.tune.yaml --workers 4
```

`tune` writes `report.md`, `summary.json`, `scenarios.csv`, `trials.csv` and `sensitivity.csv` to the spec's `output.directory` (or `--out-dir`). Train nominal and every configured plant-perturbation corner form hard feasibility; held-out cases are evaluated only after the winner is fixed and never pick it. No `SimCore` file changes, no config is written and no gain is promoted. Any promotion remains a separate approved objective with a reviewed config diff.

## Independent review

RadarFitter was reviewed independently through the project-bound Moldarium Pi review (`deepseek-v4.1-flash-1214`, high effort) across four rounds on `main`. Each report is preserved under `Docs/Handoffs/`; only the independent reviewer approved a revision, and every finding was fixed before the next round.

| Review | Reviewed commit | Verdict | Outcome | Resolution |
| --- | --- | --- | --- | --- |
| [1110](../../Docs/Handoffs/review-1110-7db91ceb5f3149699d00fe4a44892e16.md) | `4ea8be1` | Changes requested (3 medium, 6 low) | 1112 | Fixed in `267fc1e`: complete auto-created patch blocks, raw authored-asset bake, baker-parity YAML/component validation, canonical duplicate paths, usage on all exit-2 errors, output guards, and corrected CRN/monotonicity/patch/layout docs. |
| [1119](../../Docs/Handoffs/review-1119-84616adb13f54264ae35601381851dea.md) | `267fc1e` | Changes requested (2 low) | 1120 | Fixed in `890b2e6`: output guard resolves links/junctions and report writes stage with rollback. |
| [1122](../../Docs/Handoffs/review-1122-729c3290368d40379d9f5c0eab85ed36.md) | `890b2e6` | Changes requested (1 low) | 1123 | Fixed in `c6bd6c3`: commit-time rollback regressions for directory and locked-file second-output failures (46 test cases). |
| [1124](../../Docs/Handoffs/review-1124-eea31f8003f846f58a9d9a80aa8de2a7.md) | `c6bd6c3` | Approved, no findings | 1125 | Final technical approval; this record and the approval report are committed together. |

## Related documentation

- [Offline calibration tools](../../Docs/CALIBRATION_TOOLS.md) — architecture, freeze policy, CRN determinism, loss, optimizer limits, workflow and extension conventions.
- [Sensor & EW YAML schema](../../Docs/SENSOR_SCHEMA.md) — radar YAML fields, tracker tiers and mode profiles the fit spec addresses.
- [Reference configuration packages](../../configs/reference/README.md) — provenance status of the reference radars (illustrative and synthetic).
- [Airframe YAML schema](../../Docs/AIRFRAME_SCHEMA.md) and [Ordnance YAML schema](../../Docs/ORDNANCE_SCHEMA.md) — asset schemas for future fitters.
- [Writing project documents](../../Docs/WRITING-DOCS.md) — documentation rules for `Docs/`.
