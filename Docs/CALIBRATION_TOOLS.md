# Offline calibration tools

Status: current

`calibration/tools/` is the shared home for offline calibration and fitting utilities. A fitter scores candidate asset parameters against real-life (RL) performance anchors by running the simulator's own deterministic kernels in process, searches only the parameters the author explicitly allows, and prints diagnostics plus a YAML patch for human review. `RadarFitter` is the first fitter; it calibrates `role: radar` assets. [calibration/tools/README.md](../calibration/tools/README.md) is the practical quickstart, layout and schema reference. This document explains the architecture, rules and limits behind the tool.

## Calibration tools stay offline and outside the simulator build

Keep calibration and fitting utilities under `calibration/tools/` and out of `SimCore/`, `SimCli/` and `SimTests/`. A fitter may reference `SimCore` and `SimCli` as libraries, but `SimCore`, `SimCli` and the simulator test project must not reference a fitter. `RadarFitter` is a standalone .NET 8 console app that references `SimCore/SimCore.csproj` and `SimCli/SimCli.csproj` and is built and run on its own.

A fit is an offline experiment. It reads a radar YAML and a fit specification from disk, evaluates candidates in process, and writes reports only to the report files the user names (at most two, outside the authoring tree). It does not run inside a simulator loop, require a network, or change any file under `configs/`.

Rationale:

- **A fit is not product behaviour.** Putting optimizer code and fitting budgets in `SimCore` or `SimTests` would make them a production or test dependency, and would tempt search-driven changes to simulator invariants or determinism. Keeping the solver offline lets it be slow and verbose (tables, Markdown, JSON) without changing the simulator's runtime contract.
- **Configs change by human review only.** The tool never edits `configs/`; it prints a patch that a person inspects, pastes, reviews and commits together with provenance. An overfitted or unprovenanced value cannot silently become the shipped asset.
- **No parallel-work conflicts.** A scored run writes only to the report paths the user names, and the CLI refuses paths inside `config_root`, any `configs/` directory, the radar YAML or the fit spec itself; fitting does not touch shared sources and cannot collide with simulator work in the same checkout.
- **Reproducible experiments.** A fit specification plus the radar and component YAML it points at fixes every input; the same seed and trial count reproduce the same scores.
- **Same kernels, no surrogate.** The fitter patches the radar YAML, bakes the candidate through `ConfigBaker.Bake`, loads it with `SimDef.Load`, and calls the same deterministic `SimCore` kernels the simulator uses. There is no fast approximation of radar performance that could drift from the simulator. A change to radar kernels or config semantics changes the scores; re-run the fit after such a change.
- **Shared home, separate fitters.** `calibration/tools/` hosts radar fitting now and future fitters for EO/IR seekers, airframes and ordnance beside it. Each fitter is its own project; the shared part is the conventions in [Extending calibration tools to other assets](#extending-calibration-tools-to-other-assets).

## RadarFitter commands, inputs and outputs

Run `RadarFitter` from a checkout with the .NET 8 SDK. The three commands are:

```text
dotnet run --project calibration/tools/RadarFitter -c Release -- validate-spec <spec.fit.yaml> [--allow-hardware-override]
dotnet run --project calibration/tools/RadarFitter -c Release -- eval <spec.fit.yaml> [--allow-hardware-override]
dotnet run --project calibration/tools/RadarFitter -c Release -- fit <spec.fit.yaml> [--out-report <report.md>] [--out-json <report.json>] [--allow-hardware-override]
```

- `validate-spec` checks a fit specification against the schema and hardware freeze policy, binds every parameter path against the resolved target radar YAML, validates the raw authored radar and its referenced components by baking them unmodified with `ConfigBaker.Bake`, and verifies that the projected initial parameter point bakes and loads as a candidate. It does not run any anchor and never repairs an invalid authored asset. It prints `RadarFitter validate-spec: OK` with the resolved paths, mode-profile count, seed/trials/optimizer settings, parameter counts by scale, anchor counts by kind, `Initial point and base radar bake: OK` (both the authored asset and the projected initial point bake), and any warnings. Run it before any scored run.
- `eval` evaluates every anchor once at the authored radar values projected into each parameter's `[min, max]` bounds (the same initial point `fit` starts from) and prints the parameter table, anchor table with the initial simulated values, and the initial loss in the run metadata. It does not optimize and does not produce a YAML patch. Run it to confirm the evaluators, units, mode/PRF selection and geometry give sane values before searching.
- `fit` evaluates the projected initial point, runs the optimizer, rebuilds and re-evaluates the best candidate, prints the parameter table, anchor fit table, run metadata, warnings and YAML patch, and optionally writes a Markdown report (`--out-report`) and a JSON summary (`--out-json`). It never writes a config.

**Option rules and exit codes.** `--allow-hardware-override` is accepted by all three commands. `--out-report <path>` and `--out-json <path>` are accepted only by `fit`; passing either to `validate-spec` or `eval` is a usage error. Options may appear before or after the spec path. Exactly one positional spec path is accepted. A missing or unknown command or option, a missing option argument, a second positional argument, a forbidden report path, or both report options naming the same file is a usage error: it prints the usage text on stderr and exits `2`. `-h` or `--help` prints the usage and exits `0`. A validation or runtime failure (missing or unreadable file, spec rejection, invalid candidate, YAML/IO failure, an initial configuration that is invalid or scores non-finitely, or a best vector that cannot be re-evaluated to a finite valid loss) prints `error: <message>` on stderr and exits `1` with no report or patch. A successful run exits `0`. Warnings never change the exit code: they are always echoed to stderr as `warning: <message>` and also appear in the stdout report and any written report files.

The shipped sample is [Samples/cold-war-mprf-sample.fit.yaml](../calibration/tools/RadarFitter/Samples/cold-war-mprf-sample.fit.yaml). It targets the illustrative Cold War reference radar [configs/reference/cold-war/mprf-fighter-radar.yaml](../configs/reference/cold-war/mprf-fighter-radar.yaml) with `seed: 123456789`, `trials: 20` and the default `hybrid` optimizer at `160` evaluations, `2` restarts and tolerance `1.0e-4`. It fits three parameters — `receiver.min_detectable_signal_w` (`log10`, `[1e-18, 1e-12]` W), `aperture.search_rate_hz` (`linear`, `[5, 80]` Hz) and `tracker.imm.transition_ca_to_ca` (`linear`, `[0.90, 0.995]`) — against five anchors: `detection-40nm` (`detection_range`, RWS look-up, Pd 0.50 at 74,080 m), `beaming-notch` (`pd_at_range`, RWS look-down, `max_pd: 0.05` at 37,040 m, weight 2), `firm-track-lookdown` and `firm-track-coalt` (`firm_track_range`, RWS, 80% Firm within 4 s at 46,000 m and 50,500 m) and `track-rms-5g` (`track_rms_error`, STT, 5 g turn for 6 s at 25 km, 170 m). The sample comments explain each anchor's physical role. The sample deliberately does not tune `system_loss_lin` or `noise_figure_lin`: in this anchor set the minimal-loss basin for the sensitivity floor and search rate is narrow, and freeing the loss and noise parameters as well let the hybrid search wander into a worse loss/noise/search-rate compromise. The sample is a representative exercise, not a claim about a real radar, and its recorded run is summarized in the README; a fit of this size takes tens of seconds (about 45 s: 43–47 s observed on this machine; timings vary), `eval` about a second.

Build and test the tool with single-node, non-reused MSBuild processes, so a build does not contend with other builds in the same checkout:

```text
dotnet build calibration/tools/RadarFitter/RadarFitter.csproj -c Release -m:1 -nodeReuse:false
dotnet build calibration/tools/RadarFitter.Tests/RadarFitter.Tests.csproj -c Release -m:1 -nodeReuse:false
dotnet test calibration/tools/RadarFitter.Tests/RadarFitter.Tests.csproj -c Release --no-build -m:1 -nodeReuse:false
```

**Relative path resolution.** The fitter resolves a relative `radar_yaml` or `config_root` by trying, in order: the current working directory; the directory containing the spec file; the nearest ancestor of the spec file's directory that contains `Skydwell.sln`; the nearest ancestor of the current working directory that contains `Skydwell.sln`. The first candidate that exists wins. Absolute paths are used as given and must exist (`radar_yaml` as a file, `config_root` as a directory). This lets the same spec run from the repository root or from its own directory. A relative `radar_yaml` is resolved independently of `config_root`. Because the working directory is tried first, a spec stored outside the repository that says `config_root: configs` picks up the repository's `configs/` when it is run from the repository root; a package that carries its own `configs/` therefore needs absolute `radar_yaml` and `config_root` paths, or must be run with its own directory as the working directory.

`config_root` is the authoring root passed to `ConfigBaker.Bake(patchedYaml, configRoot)`. Component `ref:` paths inside the radar YAML resolve relative to `config_root`, not to the radar file's folder. When fitting a radar that uses component references, point `config_root` at the same root the simulator uses (normally `configs`).

**Authored asset validation and modular components.** The fitter's loader applies the same structural validation as the simulator's config baker to the radar YAML and every referenced component: YAML anchors, aliases, explicit tags and merge keys are rejected; mapping keys must be scalar and unique; YAML nesting deeper than 16 levels is rejected; and each source file is limited to 1 MiB (1,048,576 characters). The radar YAML itself must not be a reparse point or link. Component `ref:` and `override:` files resolve relative to `config_root`, must stay under `config_root`, may not traverse reparse points or links, and at most 4 component references may be active at once. A radar or component package that breaks these rules is rejected, not silently inlined or accepted; the fitter does not accept YAML structure that the baker rejects.

**The authored asset must already bake.** Before any parameter is patched in, `validate-spec`, `eval` and `fit` validate the raw authored radar and its referenced component files by baking the unmodified source with `ConfigBaker.Bake(source, config_root)`. No parameter patching and no block auto-creation are applied for this check. The fitter cannot repair an invalid authored asset: for example, an `imm_kalman` radar that omits the required `tracker.imm` block is rejected even when the spec tunes `tracker.imm.*`, because that block has to exist in the authored asset. Auto-created `front_end`, `ccm` and `tracker.imm` blocks exist only in candidate configurations built by the patcher and in the emitted patch proposal. `Initial point and base radar bake: OK` therefore means both that the authored asset itself bakes and that the projected initial point (authored values clamped into bounds, patched onto that valid asset) bakes and loads.

**Report output paths.** `--out-report <path>` and `--out-json <path>` are fit-only options. Each path is resolved against the current working directory, and missing parent directories are created. The CLI writes only the report files it is given and guards its inputs: before any optimization or file write it rejects, as a usage error (`exit 2`, usage text on stderr), an output path that (a) equals the radar YAML path or the fit spec path, (b) lies inside the resolved `config_root`, (c) contains a path segment named `configs` (case-insensitive), or (d) names the same file as the other output option. Neither report is written when any guard fails, and a failed or aborted fit writes neither report. Put reports outside the authoring tree, for example under `artifacts/` when `config_root` is `configs`; that works for the sample because its `config_root` is `configs`, not the repository root. If a spec sets `config_root: .`, the whole authoring root is protected and outputs must be outside it. When both are written, the stdout report is followed by `Markdown report written: <full path>` and `JSON summary written: <full path>` lines. `validate-spec` and `eval` do not write any file.

## Fit specification format

A fit specification is a strict YAML file, conventionally named `*.fit.yaml`. Unknown keys at any level are rejected, duplicate keys are rejected, every number must be a finite YAML scalar, and every range and enum is checked strictly. A spec has one mapping with exactly these top-level keys:

| Key | Required | Meaning and constraints |
| --- | --- | --- |
| `radar_yaml` | yes | Non-empty path to the `role: radar` YAML to fit. |
| `config_root` | no | Authoring root for baking candidates and resolving component `ref:` paths. Default `configs`. |
| `seed` | no | Unsigned integer master seed, `0` to `ulong.MaxValue`. Default `123456789`. |
| `trials` | no | Integer number of common-random-number trials per anchor, `[10, 2000]`. Default `80`. |
| `optimizer` | no | Mapping of search settings; omitted keys take their defaults. |
| `parameters` | yes | Non-empty sequence of tunables to fit. |
| `anchors` | yes | Non-empty sequence of RL anchors to score. |

The optional `optimizer` mapping accepts only:

| Key | Meaning and constraints |
| --- | --- |
| `method` | `pattern_search`, `nelder_mead` or `hybrid`. Default `hybrid`. |
| `max_evaluations` | Integer `[10, 5000]`. Hard total budget of counted optimizer objective calls, shared by all starts. Default `160`. The separate evaluation of the initial configuration before the search is not counted. |
| `restarts` | Integer `[0, 16]`. Number of extra starts beyond the initial/authored start. Default `2`. At most `min(restarts, max_evaluations - 1)` extra starts can run, because every started start uses at least one evaluation. |
| `tolerance` | Finite number `> 0`. Search tolerance in normalised coordinates. Pattern search stops when its step falls below it, so a tolerance above `0.25` makes pure pattern search evaluate only the start point. Nelder-Mead stops when its best-to-worst loss spread is at most `tolerance * max(1, |best loss|)`. Default `1.0e-4`. |

Each entry of `parameters` accepts only `path`, `min`, `max` and optional `scale`:

- `path` is a dot-separated YAML path in lower snake case, for example `receiver.noise_figure_lin`, `tracker.imm.cv_process_noise_m2ps3` or `mode_profiles[0].waveform.system_loss_lin`. Only `mode_profiles` may carry an index. No path may appear twice; duplicates are detected after canonicalising the `mode_profiles` index, so `mode_profiles[00].waveform.system_loss_lin` and `mode_profiles[0].waveform.system_loss_lin` name the same parameter and are rejected as a duplicate. The path must pass the hardware freeze policy in [Hardware freeze policy](#hardware-freeze-policy) and must target a continuous numeric field that exists, or a known optional field the patcher can create for candidate bakes.
- `min` and `max` are finite numbers in the parameter's physical unit with `min < max`. `scale: log10` additionally requires `min > 0`.
- `scale` is `linear` (default) or `log10`. It changes how the optimizer's unit coordinate maps to the physical value: `x = min + u (max - min)` or `x = 10^(log10 min + u (log10 max - log10 min))`. Use `log10` for quantities that matter over orders of magnitude, such as `min_detectable_signal_w`.

Every anchor accepts these common keys:

| Key | Required | Meaning and constraints |
| --- | --- | --- |
| `id` | yes | Unique anchor identifier matching `[A-Za-z0-9][A-Za-z0-9_.-]*`. Used in tables and warnings. |
| `kind` | yes | `detection_range`, `pd_at_range`, `firm_track_range` or `track_rms_error`. |
| `radar_mode` | yes | `rws`, `vs`, `tws`, `sam`, `stt`, `acm` or `ram`. Selects the radar profile for the dwell; an unmatched mode falls back to the base radar profile. |
| `prf_regime` | no | `lprf`, `mprf`, `hprf` or `cw`. When present, the radar command sets `OverridePrfRegime` with this regime. When omitted, no PRF override is sent and the first profile authored for `radar_mode` (or the base profile) is used. |
| `geometry` | no | `look_up` (default) or `look_down`. `look_up` requires `target_alt_m >= radar_alt_m`; `look_down` requires `radar_alt_m > 0` and `target_alt_m <= radar_alt_m`. |
| `radar_alt_m` | yes | Radar platform altitude in metres, `>= 0`. |
| `target_alt_m` | yes | Target altitude in metres, `>= 0`. |
| `target_rcs_m2` | yes | Target radar cross-section in square metres, `> 0`. |
| `target_speed_mps` | yes | Target speed in metres per second, `> 0`. |
| `target_aspect_deg` | no | Target aspect in degrees. Any finite number is accepted; the value is checked for finiteness only and is not range-restricted. By convention `0` is head-on, `90` beaming and `180` tail-chase; other values are used in the same trigonometric sense. Default `0`. For `track_rms_error` it sets the initial target heading; for the other kinds it sets the target velocity direction. |
| `weight` | no | Finite weight `w_i > 0` in the loss. Default `1.0`. |

Each `kind` adds its own keys and accepts no others (so `swerling_case` is valid only on `detection_range` and `pd_at_range`):

| Kind | Additional keys and constraints |
| --- | --- |
| `detection_range` | `swerling_case` integer `0..4`, default `1`; `target_pd` in `(0, 1)`; `expected_range_m` RL range at which `Pd = target_pd`; `range_min_m > 0` and `range_max_m > range_min_m` bracket the range binary search and must contain `expected_range_m`; `tolerance_m > 0`. |
| `pd_at_range` | `range_m > 0`; `swerling_case` integer `0..4`, default `1`; exactly one of `expected_pd`, `min_pd` or `max_pd`, each in `(0, 1)`; `tolerance_pd > 0`. |
| `firm_track_range` | `max_scan_time_s > 0`; `required_firm_fraction` in `(0, 1]`; `expected_range_m`; `range_min_m > 0` and `range_max_m > range_min_m` bracketing the binary search and containing `expected_range_m`; `tolerance_m > 0`. No `swerling_case`: SimWorld airframe targets use Swerling 1 and an aspect-flat target RCS whose effective (band-compensated) value equals `target_rcs_m2`. |
| `track_rms_error` | `range_m > 0`; `target_maneuver_g >= 0`; `duration_s > 1.5` (seconds; the tracker warm-up is `1.5 s`); exactly one of `expected_pos_rms_m`, `min_pos_rms_m` or `max_pos_rms_m`, each `>= 0`; `tolerance_m > 0`. Uses the same Swerling 1, aspect-flat SimWorld target as `firm_track_range`. |

The equality forms (`expected_*`) score a signed residual; `min_*` and `max_*` forms score a one-sided residual that is zero anywhere on the allowed side of the target.

The example below is a trimmed, annotated excerpt of the shipped sample: its three parameters and three of its five anchors (`detection-40nm`, `firm-track-lookdown`, `track-rms-5g`). The full sample adds `beaming-notch` (one-sided `max_pd` under look-down clutter) and `firm-track-coalt`; read it before writing a spec from scratch, because its comments explain the physical role of each parameter and anchor. Every value here is the sample's, not a recommendation for another radar.

```yaml
# From calibration/tools/RadarFitter/Samples/cold-war-mprf-sample.fit.yaml (trimmed).
# RL anchors are targets for a 5 m^2 fighter-class target at 250 m/s; the exercise
# is representative and is not a claim about a real radar.
radar_yaml: configs/reference/cold-war/mprf-fighter-radar.yaml
config_root: configs
seed: 123456789
trials: 20

optimizer:
  method: hybrid            # pattern_search | nelder_mead | hybrid
  max_evaluations: 160      # hard budget of counted objective calls across all starts
  restarts: 2               # two extra starts beside the projected initial point
  tolerance: 1.0e-4

parameters:
  - path: receiver.min_detectable_signal_w   # [DERIVE]/[MODEL] tunable: allowed without override
    min: 1.0e-18
    max: 1.0e-12
    scale: log10                             # useful box spans six decades; min must be > 0
  - path: aperture.search_rate_hz            # raster dwells inside the beam per second
    min: 5.0
    max: 80.0
    scale: linear                            # default
  - path: tracker.imm.transition_ca_to_ca    # IMM probability of staying in the CA model
    min: 0.90
    max: 0.995
    scale: linear

anchors:
  # detection_range equality anchor: range where Pd falls to target_pd.
  - id: detection-40nm
    kind: detection_range
    radar_mode: rws                 # legacy single-waveform radar; optional prf_regime omitted
    geometry: look_up               # target above radar; clutter sigma0 zeroed
    radar_alt_m: 6000.0
    target_alt_m: 9000.0
    target_rcs_m2: 5.0
    target_speed_mps: 250.0
    target_aspect_deg: 0.0          # head-on (any finite angle is accepted)
    swerling_case: 1                # default 1; only detection_range/pd_at_range accept it
    target_pd: 0.50                 # RL claim: Pd = 0.50 at 40 nm (74,080 m)
    expected_range_m: 74080.0       # equality residual, normalised by tolerance_m
    range_min_m: 5000.0             # binary-search bracket; must contain expected_range_m
    range_max_m: 150000.0
    tolerance_m: 3000.0             # 3 km = one tolerance unit
    weight: 1.0                     # default 1.0

  # firm_track_range equality anchor: range where the firm fraction crosses 0.8.
  - id: firm-track-lookdown
    kind: firm_track_range
    radar_mode: rws
    geometry: look_down             # target 1000 m below radar; ground clutter on
    radar_alt_m: 6000.0
    target_alt_m: 5000.0
    target_rcs_m2: 5.0
    target_speed_mps: 250.0
    target_aspect_deg: 0.0
    max_scan_time_s: 4.0            # Firm track must be reached within 4 s
    required_firm_fraction: 0.8     # in at least 80% of the CRN trials
    expected_range_m: 46000.0       # RL target; the bracket below is search bounds, not the claim
    range_min_m: 30000.0
    range_max_m: 120000.0
    tolerance_m: 3000.0
    weight: 1.0

  # track_rms_error equality anchor: 3-D position RMS error after the 1.5 s warm-up.
  - id: track-rms-5g
    kind: track_rms_error
    radar_mode: stt
    geometry: look_up
    radar_alt_m: 6000.0
    target_alt_m: 6000.0
    range_m: 25000.0
    target_rcs_m2: 5.0
    target_speed_mps: 250.0
    target_aspect_deg: 0.0          # initial target heading
    target_maneuver_g: 5.0          # sustained 5 g turn
    duration_s: 6.0                 # > 1.5 s warm-up; samples from t >= 1.5 s are scored
    expected_pos_rms_m: 170.0       # equality residual; tolerance_m is the RMS tolerance
    tolerance_m: 20.0               # 20 m = one tolerance unit
    weight: 1.0
```

The schema errors reported by `validate-spec` name the offending key and anchor. For a one-sided example, see `beaming-notch` in the sample (`max_pd: 0.05`, `tolerance_pd: 0.05`, `weight: 2.0`), which has zero residual while `Pd <= 0.05`.

## Hardware freeze policy

`RadarFitter` refuses to optimize published `[SOURCE]` hardware values by default. Only explicitly listed `[DERIVE]`/`[MODEL]` tunables may appear in `parameters`; anything that is neither a permitted tunable nor an overridden frozen field is rejected before any simulation. `--allow-hardware-override` is an explicit escape hatch for deliberate hardware studies and is never the default.

**Frozen `[SOURCE]` keys.** The fitter refuses a parameter path when any of its dotted segments (with any `[i]` index stripped) equals one of these keys, at the radar root or under `mode_profiles[i].`, or ends with `_<key>`:

```text
peak_power_w, center_frequency_hz, bandwidth_hz, prf_hz, pulse_width_s, hop_set_size,
mainlobe_gain_lin, half_beamwidth_rad, azimuth_half_width_rad, elevation_half_width_rad,
bar_count, mechanical_slew_rate_radps, total_tr_modules, max_tracks, kind
```

For example `waveform.peak_power_w`, `mode_profiles[0].waveform.prf_hz`, `receiver.antenna.mainlobe_gain_lin`, `aperture.total_tr_modules` and `tracker.max_tracks` are refused, and `kind` blocks any path whose segment is `kind` or ends in `_kind`.

**Permitted tunables.** After stripping an optional leading `mode_profiles[i].`, a parameter path is permitted at the policy layer when it is one of:

- A path whose final key is one of these ten leaf names: `system_loss_lin`, `noise_figure_lin`, `min_detectable_signal_w`, `sidelobe_gain_lin`, `dwell_budget_s_per_sec`, `nominal_dwell_s`, `ram_dwell_s`, `search_rate_hz`, `track_rate_hz`, `terminal_stt_rate_hz`. This covers `waveform.system_loss_lin`, `receiver.noise_figure_lin`, `receiver.min_detectable_signal_w`, `receiver.system_loss_lin`, `receiver.antenna.sidelobe_gain_lin`, `aperture.antenna.sidelobe_gain_lin`, `aperture.dwell_budget_s_per_sec`, `aperture.nominal_dwell_s`, `aperture.ram_dwell_s`, `aperture.search_rate_hz`, `aperture.track_rate_hz`, `aperture.terminal_stt_rate_hz`, and the same fields under `mode_profiles[i].`, such as `mode_profiles[0].waveform.system_loss_lin` or `mode_profiles[1].receiver.system_loss_lin`.
- One of the tracker tunables `tracker.alpha_gain`, `tracker.beta_gain`, `tracker.gate_gamma`, `tracker.coast_threshold_s`, `tracker.drop_threshold_s`, `tracker.accel_decay_tau_s`, or any `tracker.imm.*` field such as `tracker.imm.cv_process_noise_m2ps3` or `tracker.imm.transition_cv_to_cv`.
- A numeric field under `front_end.*` or `ccm.*`, at the root or under `mode_profiles[i].`, for example `front_end.glint_factor`, `ccm.cross_eye_angle_scale_rad` or `mode_profiles[0].front_end.monopulse_slope_km`. Targeting `front_end.*` or `ccm.*` inside a mode profile creates an override block on that profile; it does not edit the base radar's block.

The policy layer is a name allowlist, not a type check. Unknown keys in the spec, and parameter names that are neither a listed tunable nor a frozen key, are rejected while the spec is parsed. Each remaining parameter is then bound to the resolved radar asset: it must address a continuous numeric field that exists there, or a known optional field the patcher can create. Unknown `tracker.imm.*` fields, and integer or boolean settings such as `front_end.cfar_reference_cells_half_n`, `front_end.non_coherent_integrations_n`, `front_end.bypass_coherent_filter` and `ccm.bypass_ccm_gates`, are rejected at that binding step as not continuously optimizable, as are unknown paths, out-of-range `mode_profiles[i]` indices, and fields that exist only in a different block. Anything not listed in this section is rejected even when `--allow-hardware-override` is passed; the flag only lifts the freeze on the frozen keys.

Tracker fields are tunable only at the radar's top level. `mode_profiles` entries carry no tracker overrides, so a `mode_profiles[i].tracker.*` path is rejected even though its trailing name would pass the policy check.

**Tracker tier constraints.** `tracker.alpha_gain` and `tracker.beta_gain` exist only for the `alpha_beta` tracker tier. `validate-spec` rejects them unless the radar's tracker resolves to `kind: alpha_beta`; for an `imm_kalman` radar (the default when `tracker.kind` is omitted) or a `raw_blip` radar, `ConfigBaker.Bake` rejects authored gains, so they cannot be fitted on those radars. The shared tracker thresholds (`gate_gamma`, `coast_threshold_s`, `drop_threshold_s`) are valid on every tier. `tracker.accel_decay_tau_s` and most `tracker.imm.*` values are inert on non-IMM tiers (see [Sensor & EW YAML schema](SENSOR_SCHEMA.md#role-radar)); fitting an inert value leaves the loss unchanged and wastes budget.

**Optional `front_end:`, `ccm:` and `tracker.imm:` blocks.** A radar YAML may omit `front_end:` and/or `ccm:`; when the authored radar bakes, it then uses the canonical legacy stage defaults. For candidate bakes only, when a tuned parameter targets a field under a missing root `front_end:` or `ccm:` block, the patcher creates the block with all sibling fields set to `FrontEndConfig.LegacyRadarDefault` or `CcmConfig.LegacyRadarDefault` respectively and then applies the tuned values, so the candidate bake sees a complete block rather than a partial one. The same applies to a missing `front_end:`/`ccm:` mapping on a targeted `mode_profiles[i]`: the override block is created on that profile with the legacy defaults as its siblings. When the block already exists, only the addressed leaf changes; other authored fields are preserved, and omitted fields keep their existing inheritance. A `tracker.imm.*` parameter on an authored radar that validly omits `tracker.imm` (for example an `alpha_beta` or `raw_blip` radar, which do not require it) creates the mapping for candidate bakes with the baker's non-IMM defaults: `cv_process_noise_m2ps3: 2.0`, `ca_process_noise_m2ps5: 20.0`, `transition_cv_to_cv: 0.96`, `transition_ca_to_ca: 0.92`, `initial_vel_sigma_mps: 40.0`, `initial_accel_sigma_mps2: 20.0`. This never rescues an authored `imm_kalman` radar that omits its required `tracker.imm` block: the raw authored asset is validated first and such a radar is rejected even when the spec tunes `tracker.imm.*`. The emitted proposal mirrors what the patcher did: when it auto-created a block, the patch contains the complete block so it bakes after merging; when the block already existed, the patch contains only the tuned leaves.

**Hardware override is for studies, not calibration.** Passing `--allow-hardware-override` lets the listed frozen keys appear in `parameters`, still constrained by their explicit `[min, max]` and still subject to structural numeric validation. When any fitted parameter actually targets a frozen key, the spec carries the warning `hardware override enabled: optimizing frozen [SOURCE] hardware field(s): ... Do not commit such values without explicit provenance review.` Treat such a run as a deliberate hardware sensitivity or feasibility study, not as a calibrated configuration. `[SOURCE]` hardware values need provenance review in `configs/`; changing them through a fit does not provide that provenance.

The freeze exists because RL anchors describe observable performance, not unique physical causes. If peak power, antenna gain, beamwidth, PRF, pulse width or T/R count were free, the optimizer could fit any anchor by inflating power or aperture or by trading waveform parameters, and the resulting numbers would have no physical meaning. Frozen keys are design inputs to be grounded in sources; the tunables are the uncertain derivation and modelling values (losses, noise figure, detection floor, dwell and tracker settings) that the fit is allowed to refine. If an anchor cannot be met with frozen hardware, the honest outcomes are a different hardware design (reviewed with provenance) or a corrected anchor, not a silently relaxed freeze.

## Common random numbers and determinism

`RadarFitter` is deterministic for fixed inputs, but its use of common random numbers (CRN) is exact only for the direct-RF anchors. For each anchor and each trial, it derives a `SimRng` seed from `(seed, anchorIndex, trialIndex)` using SplitMix64. `anchorIndex` is the zero-based position of the anchor in `anchors`; `trialIndex` runs over `trials`. Every candidate evaluated for that anchor gets the same per-trial seeds. What that means for realized draws depends on the evaluator:

- **Direct-RF anchors (`pd_at_range`, `detection_range`) use true CRN.** Each range/trial evaluation creates a fresh RNG seeded with that trial seed, so every candidate consumes the same sequence from the same starting state at each evaluated range. Candidates therefore see identical realized draws at each range, and differences between candidates come from the parameters, not from the draw realization.
- **Closed-loop anchors (`firm_track_range`, `track_rms_error`) share seeds, not guaranteed draws.** Each trial creates a fresh persistent `SimWorld` from the same trial seed, but the world's RNG stream is state-dependent: `FrontEndReceiver` takes candidate-dependent early exits (below minimum detectable signal, MLC notch, HPRF eclipsing, LPRF blind speed) before drawing detection and noise. Different candidates can therefore consume different numbers of draws, and subsequent dwell and tick noise can differ. For these anchors the common seed removes seed-selection noise between runs, but it does not guarantee that two candidates experience the same realized noise sequence; initial and fitted tracking-anchor values are deterministic for each candidate, but they are not strictly paired draws.

What the determinism guarantees:

- With the same fit specification, the same radar and component YAML, the same `seed` and `trials`, the same optimizer settings and the same runtime on the same machine, repeated `eval` and `fit` runs produce the same anchor values, the same loss, the same fitted parameters and the same tables and patch. Only the reported elapsed time varies.
- The same candidate evaluated twice sees the same draws and the same anchor values: each trial restarts from the same seed and the same candidate follows the same early-exit path. In particular, the initial point `eval` scores is the same candidate `fit` evaluates first.
- Direct-RF anchors have cross-candidate CRN: candidates are compared on identical draw sequences at each evaluated range. Tracking anchors have deterministic per-candidate results under shared per-trial seeds.
- Restart points are deterministic functions of `seed`; there is no ambient or wall-clock randomness in the search.

What it does not guarantee:

- Determinism is scoped to the same runtime, machine and inputs. A different .NET runtime, hardware or floating-point path can change results; this is not a cross-platform bit-identity promise.
- Any input edit changes the problem: a radar value, a referenced component, `config_root` content, a SimCore change, the optimizer settings or the anchor order. Because `anchorIndex` feeds the seed, inserting or reordering anchors changes the random realizations drawn for the affected anchors; keep the anchor order stable when comparing runs.
- Changing `seed` changes the Monte Carlo realization (and the restarts). A fit is one realization, not an uncertainty estimate. If fitted values move noticeably between seeds, the anchor set is under-sampled or the loss surface is shallow: raise `trials`, add anchors, or both. Do not search for a seed that gives preferred values.
- For `firm_track_range` and `track_rms_error`, the initial-to-fitted difference is not a pure parameter effect: a different candidate can take different early-exit paths and shift later noise, so part of a tracking-anchor change may be a different noise realization. The shared per-trial seeds still make runs reproducible and avoid comparing candidates on different random seeds, but only the direct-RF anchors offer strictly paired candidate comparisons.
- CRN, where it holds, removes noise from comparisons between candidates on a fixed anchor set; it does not remove Monte Carlo bias or sampling error from the anchor estimates themselves, nor does it make anchors more accurate. Where draws are not shared across candidates, Monte Carlo noise is not removed from the comparison at all.
- `trials` trades cost for precision. More trials reduce sampling noise in trial-based anchors at proportionally more simulation work; raising trials cannot fix a wrong anchor, a wrong bracket or an unmodelled effect.

## Radar anchor evaluators

Each anchor measures one simulated metric for the candidate radar. Every candidate is first built by baking the patched radar YAML with `ConfigBaker.Bake` and loading it with `SimDef.Load`; a candidate that fails either step scores `+inf` (see [Loss function](#loss-function)). Every anchor resolves its radar profile with `RadarDefinition.ResolveProfile(radar_mode, prf_regime is present, prf_regime)`, the same selection the simulator uses: with no `prf_regime`, the first authored profile for the mode, or the base radar; with `prf_regime`, the first authored profile with that exact `(mode, regime)` pair, or the base radar.

All anchors require `radar_alt_m`, `target_alt_m`, `target_rcs_m2`, `target_speed_mps`; `target_aspect_deg` defaults to `0`. The target starts at `(range, 0, target_alt_m)` relative to a radar at `(0, 0, radar_alt_m)` and flies at `target_speed_mps` with velocity `speed * (-cos(aspect), sin(aspect), 0)`: aspect `0` flies head-on toward the radar, `90` beams across it and `180` is tail-chase. In both runners the target RCS is aspect-flat (nose = beam = tail) and pre-divided by SimCore's band-resonance multiplier for the resolved waveform band, so the effective RCS the kernel sees is exactly `target_rcs_m2` at any aspect. The target is always a jet aircraft.

**`pd_at_range` and `detection_range`: direct RF.** These two kinds bypass the tracker and world scheduler. For a trial, the evaluator builds one nominal dwell from the resolved profile: the emission comes from `WaveformEmitter.Emit` using the base aperture (mainlobe gain, `aperture.nominal_dwell_s`, or `aperture.ram_dwell_s` when `radar_mode` is `ram`) and the profile's waveform, and detection comes from `FrontEndReceiver.EvaluateRadarTargets` with the profile's receiver and front-end configuration. `geometry: look_down` keeps the profile's `front_end` ground-clutter reflectivity; `look_up` sets that reflectivity to zero (no ground return can enter the geometry). A trial is a detection when the receiver returns at least one detection for the target. `Pd` at a range is therefore the fraction of the `trials` CRN trials that detected, a multiple of `1 / trials`.

- `pd_at_range` measures `Pd` once at `range_m` over all trials and reports that fraction as the simulated metric. Compare it with `expected_pd`, `min_pd` or `max_pd` using `tolerance_pd`.
- `detection_range` first measures `Pd` at both bracket ends with all trials. If `Pd(range_min_m) < target_pd`, the crossing lies below the bracket: the simulated range is `range_min_m`, the anchor gets the note `below bracket`, and it carries the shortfall penalty `((target_pd - Pd_min) / target_pd)^2`. If `Pd(range_max_m) >= target_pd`, the crossing lies above: the simulated range is `range_max_m`, with note `above bracket` and excess penalty `((Pd_max - target_pd) / (1 - target_pd))^2`. Otherwise the evaluator runs exactly 14 deterministic bisection steps over `[range_min_m, range_max_m]`, always keeping the low side that still meets `target_pd`, and reports the midpoint of the final bracket with zero bracket penalty. The bisection **assumes** that `Pd(R)` falls monotonically with range, and SimCore does not guarantee that: HPRF pulse eclipsing, LPRF blind-speed notches and MLC/clutter effects can make empirical `Pd(R)` non-monotone, with dips, notches or rises followed by falls. On such radars the bisection still returns a crossing found by its low-side rule, not a guaranteed true or maximum detection range, and it can settle near a notch band. A zero bracket penalty therefore does not validate a monotone crossing. Where those effects matter, measure `Pd` at explicit ranges with one or more `pd_at_range` anchors instead of relying on `detection_range`, and/or choose anchors and operating regimes that avoid eclipsing, blind-speed and HPRF-notch bands. Compare the simulated range with `expected_range_m` using `tolerance_m`.

**`firm_track_range` and `track_rms_error`: closed-loop SimWorld.** These kinds run a two-aircraft closed loop in `SimWorld` at `120 Hz` (`dt = 1/120 s`) using fixed, in-memory jet airframe and atmosphere fixtures built inside the evaluator (they do not load repository airframe configs or `SimTests` fixtures). A "carrier" airframe carries the candidate radar and flies at `target_speed_mps`; a "target" airframe starts at `(range, 0, target_alt_m)` with the aspect-derived velocity above and uses Swerling 1 with the aspect-flat effective RCS `target_rcs_m2`. Both hold one-g flight through a speed-hold throttle. Each trial creates a fresh world seeded with the anchor's per-trial seed. The initial radar command runs the anchor's `radar_mode`: raster modes (`rws`, `vs`, `tws`) keep the authored search raster, centred at zero azimuth and elevation; cue-only modes (`stt`, `sam`, `acm`, `ram`) start cued at the target's initial line of sight. A `prf_regime` sets `OverridePrfRegime` on the command.

- `firm_track_range` asks whether any active radar track reaches the `Firm` lifecycle state within `max_scan_time_s` (the run covers `ceil(max_scan_time_s / dt)` ticks, up to a tick-boundary epsilon), and a trial succeeds on the first tick at which one does. Acquisition comes only from the radar's own search and steering; no track designation is injected. The evaluator runs every trial at both bracket ends to get exact firm fractions. If the fraction at `range_min_m` is below `required_firm_fraction`, the simulated range is `range_min_m` with note `below bracket` and penalty `((required_firm_fraction - frac_min) / required_firm_fraction)^2`. If the fraction at `range_max_m` is at or above `required_firm_fraction`, the simulated range is `range_max_m` with note `above bracket` and penalty `(frac_max - required_firm_fraction)^2`. Otherwise 12 deterministic bisection steps keep the low side that meets the requirement (a range meets it when at least `ceil(required_firm_fraction * trials - 1e-9)` trials succeed); a mid-bracket probe may stop as soon as enough trials have succeeded or failed to decide the boolean, which gives the same answer as running every trial. The simulated range is the midpoint of the final bracket with zero penalty. Compare it with `expected_range_m` using `tolerance_m`.
- `track_rms_error` flies the same start state from `range_m` for `duration_s` seconds (`ceil(duration_s / dt)` ticks) while the radar runs closed loop. For `target_maneuver_g > 1`, the target rolls to bank `acos(1 / target_maneuver_g)` and pulls that load factor through the FBW load-factor law: a sustained horizontal turn whose lateral acceleration is about `sqrt(g^2 - 1) * g0` (roughly 4.9 g and 0.19 rad/s for `g = 5` at 250 m/s). Values at or below `1` fly straight and level. Before any track exists, a cue-only mode is cued at the initial line of sight and a raster mode keeps its authored raster. Once a Firm or Coasting track exists, the command designates the best active track (lowest `TrackId` among Firm tracks, otherwise lowest among Coasting) with the target as its hint, so a cue-only mode slews its own tracker estimate and the error includes the tracking loop rather than truth cueing; for raster modes the designation enables expected-range-rate gating and target hints. From the first tick with elapsed time `t >= 1.5 s` (earlier ticks are the fixed warm-up and are never scored), each tick compares the truth target position with `TryGetRadarTrackEstimate` for that track and accumulates the squared 3-D position error. A tick with no Firm/Coasting track or an invalid estimate is a missing sample and scores `range_m^2` instead. Each trial's RMS is `sqrt(mean squared error over its post-warm-up samples)`, and the anchor's simulated metric is the mean of the per-trial RMS values, not the RMS pooled across trials. If any sample was missing, the anchor carries the note `no track for <missing>/<total> samples`. Compare the RMS in metres with `expected_pos_rms_m`, `min_pos_rms_m` or `max_pos_rms_m` using `tolerance_m`.

Evaluator limits to keep in mind when interpreting a fit:

- Direct-RF anchors (`pd_at_range`, `detection_range`) exercise one nominal dwell of emission, propagation and receiver detection on a fixed geometry in a single world snapshot; they do not exercise the tracker, scan scheduling or closed-loop steering. Tracker tunables and scan/track rates cannot change their scores, while `nominal_dwell_s` and `ram_dwell_s` do, through the dwell length. Use `firm_track_range` and `track_rms_error` to constrain the tracking path.
- `pd_at_range` and the two range anchors measure empirical detection fractions over `trials` draws. With the default `trials: 80`, `Pd` moves in steps of `0.0125`, so a `tolerance_pd` much below that is finer than the measurement; the bracket resolution of the range anchors is `(range_max_m - range_min_m) / 2^14` for detection and `/ 2^12` for firm track before rounding. Raise `trials` when the anchors need finer probability resolution, and keep tolerances above the numerical resolution of the metric.
- `detection_range` bisection assumes a monotonically falling `Pd(R)`, which the SimCore kernels do not guarantee: HPRF pulse eclipsing, LPRF blind speeds and MLC notch or clutter can make the empirical curve non-monotone, and the bisection can then converge to a crossing near a notch band with a zero bracket penalty rather than to the true or maximum detection range. Treat a zero-penalty `detection_range` result as "the bisection rule found a crossing inside the bracket", not as proof of a clean monotone crossing. When eclipsing, blind-speed or HPRF-notch effects are in play, prefer `pd_at_range` anchors at explicit ranges (and/or avoid those regimes) and keep `detection_range` for radars whose `Pd(R)` is cleanly decreasing.
- SimWorld anchors use fixture airframes, a fixed scripted start state and a straight carrier; the only target manoeuvre is the sustained horizontal turn of `track_rms_error`. They are not a full engagement, an ECM scenario or a Monte Carlo of real flight, and the fixture airframes are not the reference aircraft in `configs/`.
- Tracking behaviour depends on the radar's aperture and mode as much as on the tracker. In the shipped sample the cold-war reference radar has zero elevation field of regard, so STT cue requests are rejected and the tracker coasts between raster passes; `track-rms-5g` measures that raster/coast behaviour (authored about 173 m, fitted about 170 m) rather than pure filter noise. On that radar in STT, `tracker.imm.ca_process_noise_m2ps5` is inert while `tracker.imm.transition_ca_to_ca` is the responsive IMM knob the sample tunes.
- `target_pd`, `required_firm_fraction`, `range_m`, `duration_s` and the bracket endpoints define what is measured. A metric measured at the wrong range, threshold or geometry scores a parameter set that is correct for a different question.

## Loss function

The optimizer searches the unit cube `u` in `[0, 1]^d`, where `d` is the number of parameters. Each coordinate maps to the physical value `x` by the parameter's `scale`:

```text
linear:  x = min + u (max - min)
log10:   x = 10^(log10(min) + u (log10(max) - log10(min)))
```

The map is clamped to `[min, max]`; the optimizer never proposes a value outside its box. Each anchor `i` produces a normalised residual `e_i` from its simulated metric `sim` and its RL target, scaled by its tolerance `tol_i`:

```text
equality (expected_*):  e = (sim - expected) / tol
upper bound (max_*):    e = max(0, sim - max) / tol
lower bound (min_*):    e = max(0, min - sim) / tol
```

For range anchors (`detection_range`, `firm_track_range`) `sim` is a range in metres and `tol` is `tolerance_m`; for `pd_at_range` `sim` is a detection probability and `tol` is `tolerance_pd`; for `track_rms_error` `sim` is a position RMS error in metres and `tol` is `tolerance_m`. The loss is the weighted sum of squared residuals:

```text
L(u) = sum_i  w_i * (e_i^2 + p_i)
```

where `w_i` is the anchor's `weight` and `p_i` is an evaluator smoothing penalty that is zero for anchors measured inside their bracket and for `pd_at_range` and `track_rms_error`.

**Out-of-bracket smoothing.** `detection_range` and `firm_track_range` can report a range only inside `[range_min_m, range_max_m]`. When the crossing lies outside, the simulated metric saturates at the endpoint and a dimensionless penalty keeps the loss informative. Here `required` is `required_firm_fraction`, `frac_min` and `frac_max` are the exact success fractions over all trials at the two bracket ends, and `Pd_min` and `Pd_max` are the detection fractions at those ends:

```text
detection_range, low side  (Pd(range_min) < target_pd):
    sim = range_min_m,  p = ((target_pd - Pd_min) / target_pd)^2
detection_range, high side (Pd(range_max) >= target_pd):
    sim = range_max_m,  p = ((Pd_max - target_pd) / (1 - target_pd))^2
firm_track_range, low side (fraction(range_min) < required_firm_fraction):
    sim = range_min_m,  p = ((required - frac_min) / required)^2
firm_track_range, high side (fraction(range_max) >= required_firm_fraction):
    sim = range_max_m,  p = (frac_max - required)^2
```

The penalty is added to the anchor's squared residual before weighting, `w_i * (e_i^2 + p_i)`, so it is on the same dimensionless scale as `e^2`. It is not a separate anchor and it does not replace the residual: the endpoint still contributes `((endpoint - expected_range_m)/tolerance_m)^2`. Every penalty lies in `[0, 1]`. The effect is that a candidate whose detection or firm-track range is beyond the bracket scores worse than one that sits at the bracket edge with residual zero, yet remains strictly comparable to other out-of-bracket candidates.

**Invalid candidates.** During the search, a candidate that fails `ConfigBaker.Bake` or `SimDef.Load` (for example a YAML value the baker rejects, a value that makes the receiver invalid, or a structural value the loader refuses) or whose evaluation throws or is invalid scores `+inf`. The optimizer treats `+inf` as worse than any finite loss, never crashes on it, and the fitter records the number of such objective calls as `Invalid Candidates` with an `invalid_candidates` warning naming the last error. A candidate that cannot be evaluated never becomes the fitted result.

The initial configuration is handled separately and strictly. Before any patching, all three commands bake the raw authored radar and its referenced component files unmodified with `ConfigBaker.Bake`; an invalid authored asset fails there and is not repaired by any parameter value or auto-created block. Both `eval` and `fit` then build and evaluate the projected initial point; if it does not bake or load, if the evaluation is invalid, or if its loss is not finite, the command fails with `error: ...` and exit code `1` instead of printing a report. `fit` likewise rebuilds and re-evaluates the optimizer's best vector and fails if that candidate is invalid or does not produce a finite valid loss. A successful `fit` therefore always reports finite initial and fitted losses and a valid YAML patch; `eval` always reports a finite initial loss.

Why this shape: normalising by tolerance puts every anchor on a comparable "tolerance units" scale, so one metre and one unit of Pd are weighted by how much each matters. Squaring makes large misses dominate and yields a smooth objective for the local search. `weight` expresses relative confidence or importance between anchors; changing weights changes the fitted compromise, so record them with the spec and do not tune them merely to make residuals look small.

## Optimization method and its limits

`RadarFitter` uses deterministic bounded local search. It does not use gradients, does not build a surrogate model and does not guarantee a global optimum.

- The authored radar values supply start 0. Each parameter's authored value is mapped to the unit cube and clamped into `[min, max]`; the `Initial` values in the tables are these projected values, and an `initial value clamped` warning is emitted for each authored value that lay outside its bounds. Both `eval` and `fit` start from this same projected point. Before the optimizer runs, `fit` builds and evaluates it once for the initial table columns; that pre-search evaluation is not counted in the optimizer budget. The optimizer then evaluates the same initial point again as its first counted call.
- `restarts` adds that many extra starts (default `2`, so up to three starts in all), each a deterministic point inside the unit cube derived from `seed`, the restart index and the parameter count via SplitMix64. At most `min(restarts, max_evaluations - 1)` extra starts can run, because every started start uses at least one evaluation. The best candidate found across all starts is reported; only a strictly lower loss replaces the best, so ties keep the earlier point.
- `max_evaluations` is a hard total budget of counted objective calls, shared by all starts. Each start receives a fair share of the budget still available, spread over the starts not yet begun (integer division, at least one evaluation), so the total never exceeds the budget and no start is begun after the budget is spent. The search stops when the budget is spent or the method's tolerance criterion is reached. `Evaluations Used` reports the counted objective calls and `Restarts Started` reports how many extra starts actually ran. A larger budget generally finds a better point on a hard surface but costs proportionally more simulation time.
- `method: pattern_search` runs an opportunistic compass search in unit-cube coordinates, starting from step size `0.25`. A sweep visits the axes in order. For each axis it probes the clamped `+step` neighbour first and, only if that does not improve, the clamped `-step` neighbour, skipping a position that collapses onto the current point. The first neighbour whose loss is strictly lower than the current loss is accepted immediately, and the sweep continues with the next axis from that new point; ties never move. If at least one move improved during the sweep, the step is kept and another sweep starts. If the whole sweep found no strictly improving move, the step is halved and the sweep repeats from the unchanged point. The search stops when the step falls below `tolerance` or the start's budget is exhausted. A tolerance above `0.25` therefore evaluates only the start point.
- `method: nelder_mead` runs the downhill simplex with reflection `alpha = 1`, expansion `gamma = 2`, contraction `rho = 0.5` and shrink `sigma = 0.5`. The initial simplex has `d + 1` vertices: the start plus one vertex per coordinate moved by `+0.05` (or `-0.05` when `+0.05` would leave the cube). Every reflected, expanded, contracted and shrunk trial point is projected into the unit cube, so bounds are never violated. The phase stops when its budget is exhausted, when the loss spread between the worst and best vertex is finite and at most `tolerance * max(1, |best loss|)`, or when the simplex diameter is at most `1.0e-12` (squared diameter `<= 1.0e-24`). If the budget runs out mid-iteration, the best point evaluated so far is returned.
- `method: hybrid` (the default) gives a coarse pattern-search phase the nearest integer to 40% of each start's slice of the budget (at least one evaluation), then runs Nelder-Mead from the coarse optimum with the rest of that start's budget, so the simplex begins from a point already improved by coordinate moves. Nelder-Mead's first vertex is that coarse optimum, so it is evaluated again as a counted call. The better of the two phases is returned for that start; on a tie the earlier coarse point is kept.
- If every counted evaluation is non-finite (for example because the radar rejects every candidate the search tries), `Optimizer.Fit` in isolation returns a best loss of `+inf` for diagnostics. The `fit` command does not report such a result: it rebuilds and re-evaluates the optimizer's best vector and fails with `error: ...` and exit code `1` if that candidate is invalid or does not produce a finite valid loss, writing no report or patch.

Limits that matter when reading a fit:

- **Local search on a non-convex surface.** Parameter effects in a radar are non-linear and coupled (for example noise figure, system loss, detection floor and dwell time all move Pd), so the loss can have flat valleys, ridges and local minima. Restarts and the hybrid method improve the odds of a good minimum; none of them proves global optimality. A converged loss is the best point found under the budget, not the best possible.
- **Underdetermined systems.** The spec warns `underdetermined` when there are more parameters than anchors. That is a count heuristic, not a rank test: even with as many anchors as parameters, correlated tunables can trade off (loss and noise figure are a classic pair; tracker gains trade against each other). A zero or tiny loss then means many parameter combinations fit the anchors, not that the fitted physical values are uniquely identified. Add independent anchors (different geometry, range, aspect, mode or kind) or remove/fix parameters. Do not read unique physical meaning into a fit that the anchor set cannot constrain.
- **Bounds shape the answer.** A fitted value at `min` or `max` often means the unconstrained optimum lies outside the box, or the anchor is inconsistent with the hardware. The optimizer never leaves the box, so the box is a modelling decision: choose it from physical plausibility, not to reach a desired residual, and review every hit bound.
- **Anchors are only as good as their provenance.** A fit reproduces the anchors it is given. If an RL anchor is an estimate, a different test condition or a misread source, the fit will bend the model toward that error. Record the source, conditions and tolerance of each anchor. The shipped reference configs are explicitly illustrative and synthetic (see [configs/reference/README.md](../configs/reference/README.md)); fitting one without real sourced anchors demonstrates the mechanics and proves nothing historical.
- **Monte Carlo and CRN limits.** See [Common random numbers and determinism](#common-random-numbers-and-determinism): a fit is one realization, not an uncertainty estimate, and there is no confidence interval or covariance output. Check sensitivity by repeating with another seed and/or more trials before treating a difference as meaningful.
- **Model and evaluator limits carry over.** A good loss means the model as evaluated matches the chosen anchors, not that the simulated radar matches reality in conditions the anchors do not cover. ECM, chaff, glint, multipath, terrain shape and operator tactics are represented only to the extent the kernels and these four anchor kinds represent them.

## Reading fit output and warnings

`fit` and `eval` print a plain-text report to stdout, beginning with `RadarFitter <command>`, the spec path, the radar YAML (as authored, then its resolved absolute path) and the config root (as authored, then resolved). `validate-spec` prints a validation summary instead of tables. `fit` prints the blocks below in order; `eval` prints the same parameter and anchor tables for the projected authored (initial) configuration with the fit-only columns shown as `-`, prints the initial loss in the metadata, and ends with `YAML patch: not produced by eval; run fit to generate calibrated values.`

**Parameter table.** One row per fitted parameter. On the console this is a plain-text table with space-padded columns separated by ` | `, under the column headers `Parameter Path`, `Scale`, `Bounds`, `Initial`, `Fitted`, `At Bound?`. The padded spacing is presentational; the Markdown report renders the same columns as a conventional pipe table with single spaces around the cell text. `Bounds` is the `[min, max]` box in physical units; `Initial` is the effective (clamped) authored value used as the first start; `Fitted` is the best value found. `At Bound?` reads `yes (min)` or `yes (max)` when the fitted value lies within `1.0e-6` of that bound in normalised unit-cube coordinates, and `no` otherwise.

**Anchor fit table.** One row per anchor. Console column headers are `Anchor ID`, `Kind`, `RL Target`, `Initial Sim`, `Fitted Sim`, `Residual`, `Weight` (space-padded plain text as in the parameter table; a single-spaced pipe table in Markdown). `RL Target` is formatted from the constraint: an equality target as a plain value with unit (`74080 m`, `170 m`, `<= 0.05 Pd`), an upper bound as `<= <value> <unit>`, a lower bound as `>= <value> <unit>`. `Initial Sim` and `Fitted Sim` are the simulated metrics at the initial and fitted parameter values; a non-finite value prints as `n/a`. `Residual` is the normalised residual `e` (signed for equality anchors, non-negative for one-sided bounds), printed to five significant digits with a leading `+` when positive, for example `+0.123` or `+0.0045032`; it does not include the out-of-bracket penalty or the effect of the weight. It is the fitted residual for `fit` and the initial residual for `eval`. A `*` after the residual marks an anchor with a note, and the notes are listed after the table under `* anchor notes:` as `<anchor id>: <note>`; these are where out-of-bracket and other evaluator remarks appear. `Weight` is `w_i`. Read the table by looking at the pattern, not one row: large residuals identify which anchors are not met; a fitted residual much smaller than the initial one shows where the search bought its improvement; an anchor still at a large residual while others are near zero means the model cannot satisfy all anchors at once (check weights, hardware freeze, and whether the anchor is physically consistent with the rest).

**Run metadata.** Printed under `Run metadata`: `Seed`, `Method`, `Evaluations Used: <n> / <max> budget`, `Restarts Started: <n> of <requested> requested (plus initial point)`, `Trials per Anchor`, `Tolerance`, `Invalid Candidates`, `Initial Loss -> Fitted Loss`, `Elapsed ms`, and `Warnings: none` or a warning count followed by `- warning: <message>` entries. `Evaluations Used` counts the optimizer's objective calls, not the separate pre-search evaluation of the initial point; `Restarts Started` counts extra starts actually begun. `Elapsed ms` is the only part of a run that is not reproducible; loss values, tables and fitted parameters are deterministic for the same inputs. A successful `fit` always reports finite initial and fitted losses: an initial configuration that is invalid or non-finite, or a best vector that does not rebuild and re-evaluate to a finite valid result, fails the command with exit code `1` and writes no patch. If `Fitted` equals `Initial` in every row and the fitted loss equals the initial loss, the search found no strictly improving candidate within the budget: check the budget, the tolerance (a value above `0.25` makes pure pattern search evaluate only the start), the invalid-candidate count, and whether the anchors already match the authored radar. Warnings are written to stderr as `warning: <message>` lines and repeated in the stdout report under `Warnings:` as `- warning: <message>` entries. For `eval`, `Evaluations Used` is `1 / <max>` (one candidate evaluation; no optimizer), `Restarts Started` is `0 of <requested>`, `Invalid Candidates` is `0`, the fitted loss is `-`, and method, restarts, tolerance and trials are echoed from the spec even though no search ran.

**YAML patch.** The block after `--- YAML patch (proposal; not applied) ---` is a copy-paste *fragment*, not a whole radar file. It starts with comments:

```yaml
# [CALIBRATED] seed=123456789 loss=0.123456789
# target radar asset: <radar_yaml as authored>
# Proposal only: RadarFitter never edits configs/. Review provenance and paste manually.
```

and then the tuned values, nested under their parameter paths and in first-appearance parameter order, for example `receiver:` / `noise_figure_lin: 3.42`; a block the patcher had to auto-create also carries default siblings, described next. Values are written in round-trip (`"R"`) form and the loss in the header uses ten significant digits. For a parameter under `mode_profiles[i].`, the fragment contains `mode_profiles:` with a `# merge into existing mode_profiles[i]` marker and a sequence item holding the tuned fields; merge those values into that existing profile entry, do not replace the whole `mode_profiles` list. `tracker.imm.*` appears under `tracker:` / `imm:`. The block is proposal text: RadarFitter does not apply it, and merging it into the radar YAML (or the referenced component YAML that owns the field) is a manual step. Keep the `[CALIBRATED]` comment with the values, and review how they sit with surrounding provenance comments.

**Existing blocks versus auto-created blocks.** For a block that already exists in the authored radar — written inline or pulled in from a component `ref:` — the proposal lists only the tuned leaves, and you merge only those listed leaves into the owning YAML; authored siblings stay untouched. When a tuned parameter targets a block that was absent from the authored radar and the candidate patcher had to auto-create it, the proposal emits the complete auto-created block instead of a single leaf, so that pasting it produces a valid block: all six `tracker.imm` fields, with tuned leaves set to fitted values and the other siblings set to the baker's non-IMM defaults (`cv_process_noise_m2ps3: 2.0`, `ca_process_noise_m2ps5: 20.0`, `transition_cv_to_cv: 0.96`, `transition_ca_to_ca: 0.92`, `initial_vel_sigma_mps: 40.0`, `initial_accel_sigma_mps2: 20.0`); or the complete legacy-default block for an auto-created root `front_end:`/`ccm:` block or `mode_profiles[i]` override, with tuned leaves replaced by fitted values. The complete block includes non-continuous siblings verbatim: `front_end` carries all 12 fields of `FrontEndConfig.LegacyRadarDefault`, including the integer `cfar_reference_cells_half_n`, `non_coherent_integrations_n` and the boolean `bypass_coherent_filter`, `bypass_cfar_threshold`; `ccm` carries all 8 fields of `CcmConfig.LegacyRadarDefault`, including the boolean `bypass_ccm_gates`; all other siblings keep the candidate-patcher defaults. This is necessary because merging only the tuned leaf into a radar that omitted the block would leave a partial mapping (for example an `imm` mapping without `ca_process_noise_m2ps5`) that `ConfigBaker` rejects. So for an existing block merge only its listed leaves; for a block the proposal auto-created, paste the whole emitted block. The shipped sample has no auto-created blocks: its proposal is three tuned leaves.

**Markdown report and JSON summary.** `--out-report <path>` writes a UTF-8 Markdown report for attaching to a handoff or review. It opens with `# RadarFitter calibration report` (or `evaluation report` for `eval`) and a line stating that the report is generated by `RadarFitter <command>` and is a proposal that changes no configuration files. When there are warnings, a `> **Warnings**` blockquote with `> - **<code>:** <message>` entries appears before the body, and a `## Warnings` list repeats them after the metadata. The body is `## Run inputs` (spec and resolved radar/config-root paths), `## Parameters` and `## Anchor fit` as single-spaced pipe tables with the same columns and `* anchor notes:` lines as the console, and `## Run metadata` as a `| Field | Value |` table with rows `Seed`, `Method`, `Evaluations Used`, `Restarts started`, `Trials per anchor`, `Invalid candidates`, `Initial Loss -> Fitted Loss` and `Elapsed ms`. A `fit` report ends with `## Copy-paste YAML patch`, an instruction to merge the values by hand, and a fenced `yaml` block; an `eval` report ends with `## YAML patch` stating that none is produced. The report has no `## Warnings` section when the run raised none.

`--out-json <path>` writes the structured summary (`schema_version: 1`) as UTF-8 JSON for scripts or comparisons. Its top-level keys are `tool` (`RadarFitter`), `schema_version` (`1`), `command` (`fit` or `eval`), `spec_path`, `radar_yaml`, `radar_yaml_path`, `config_root`, `config_root_path`, `metadata`, `is_underdetermined`, `hardware_override_used`, `warnings`, `parameters`, `anchors` and `yaml_patch`. The `metadata` keys are `seed`, `method` (`hybrid`, `pattern_search` or `nelder_mead`), `trials`, `max_evaluations`, `restarts`, `restarts_run`, `tolerance`, `evaluations_used`, `invalid_candidates`, `initial_loss`, `fitted_loss`, `elapsed_ms` and `is_fit`. Each `warnings` entry is `{code, message}`. Each `parameters` entry has `path`, `scale` (`linear` or `log10`), `min`, `max`, `initial`, `fitted`, `at_bound` and `bound_side` (`min`, `max` or null). Each `anchors` entry has `id`, `kind`, `radar_mode`, `prf_regime` (string or null), `geometry`, `weight`, `metric` (`range_m`, `pd` or `pos_rms_m`), `bound` (`equality`, `upper` or `lower`), `rl_target`, `rl_target_display`, `tolerance`, `initial_sim`, `initial_residual`, `initial_additional_loss`, `initial_note`, `fitted_sim`, `fitted_residual`, `fitted_additional_loss` and `fitted_note`. `yaml_patch` is the snippet string for `fit` and `""` for `eval`; in `eval`, `fitted_loss`, `fitted_sim`, `fitted_residual` and `fitted_additional_loss` are null, `fitted_note` is `""`, `is_fit` is false, `evaluations_used` is 1 and `restarts_run` is 0. `initial_additional_loss` and `fitted_additional_loss` are the unweighted out-of-bracket penalties `p_i`, separate from the displayed residual. `hardware_override_used` reflects whether `--allow-hardware-override` was passed, even if no frozen field was targeted. A report or JSON file is written only when its option is given and the fit succeeds, and only to the distinct output paths accepted by the [CLI guard](#radarfitter-commands-inputs-and-outputs); relative output paths resolve against the current working directory and missing parent directories are created.

**Warnings.** Warnings are advisory; the run still completes unless validation fails. Every warning appears on stderr as `warning: <message>`, in the stdout report under `Run metadata` (and in the `validate-spec` summary), and in the Markdown and JSON outputs. In the JSON summary each warning is `{code, message}`. `validate-spec` and `eval` report the spec-time warnings (`underdetermined`, `hardware_override`, `initial_value_clamped`); `fit` reports those and the fit-time warnings (`invalid_candidates`, `parameter_hit_bound`, `anchor_out_of_bracket`).

| Message begins | JSON `code` | Meaning | What to do |
| --- | --- | --- | --- |
| `underdetermined: <P> parameters > <A> anchors; ...` | `underdetermined` | More parameters than anchors: more unknowns than constraints. Non-fatal. | Do not trust unique physical values. Add RL anchors, or remove/fix parameters. Even without this warning, check for correlated tunables. |
| `parameter hit bound: '<path>' fitted value ... sits on its <min\|max> bound ...` | `parameter_hit_bound` | A fitted value sits on its `min` or `max` (within `1e-6` in unit-cube coordinates). Not an error. | Decide whether the bound is too tight or the anchor pulls outside the physically defensible box. The optimizer never violates bounds. The bound value is not a calibrated estimate beyond the box: review the hardware or tunable range against provenance rather than blindly widening it to reduce loss; if the bound is already physically justified, revisit the anchor or the model. |
| `hardware override enabled: optimizing frozen [SOURCE] hardware field(s): ...` | `hardware_override` | `--allow-hardware-override` was passed and at least one fitted parameter targets a frozen `[SOURCE]` key. | Treat as a hardware study, not a calibrated configuration. Do not commit such values without explicit provenance review; prefer a separate reviewed config change. The JSON field `hardware_override_used` is true whenever the flag was passed, even if no frozen field was targeted. |
| `initial value clamped: parameter '<path>' authored value ... lies outside declared bounds [...]; the initial point is projected to ...` | `initial_value_clamped` | The radar's authored value for a parameter lay outside the spec's `[min, max]`, so the first start used the nearest bound. | Check whether the authored value or the bounds are wrong; `Initial` shows the clamped value actually evaluated. |
| `invalid candidates: <N> candidate(s) failed Bake/SimDef validation or simulation during the search and were scored +inf (last error: ...)` | `invalid_candidates` | One or more optimizer candidates failed to bake, load or simulate, so they scored `+inf` and were counted. Fit-time only. | Inspect the last error and the parameter that triggers it. Invalid candidates can never become the fitted result; a large count means the search spent budget probing invalid regions. The initial configuration is checked separately and makes `eval`/`fit` fail rather than being counted. |
| `anchor '<id>' out of bracket: <note>` | `anchor_out_of_bracket` | Fit-time warning emitted only for a range anchor (`detection_range` or `firm_track_range`) whose fitted note is non-empty. The note is `below bracket` or `above bracket`: the crossing was not found inside `[range_min_m, range_max_m]`, the endpoint is reported with a smoothing penalty, and the table marks the residual with `*`. Nothing else uses this code. A `track_rms_error` note (`no track for <missing>/<total> samples`) is not a warning: it appears only as ` *` on the residual and in the `* anchor notes:` lines, both for the fitted result of `fit` and for the initial result of `eval`. `eval` never emits fit-time warnings. | Inspect the bracket and the anchors. Widen the bracket only if RL evidence places the true range there; otherwise treat the anchor as not met and check hardware or parameters. |

Invalid candidates during the search score `+inf`, are counted in the metadata (`Invalid Candidates`), and never abort the run; the initial configuration is evaluated before the search and an invalid or non-finite initial evaluation makes `eval` and `fit` fail with an error. A non-zero invalid-candidate count usually points to a parameter path or bound that lets the optimizer propose values the baker rejects; the count and the last error say whether the search was restricted by invalid regions.

## Human calibration workflow

Calibration is a reviewed experiment, not a command that edits the radar. Follow this sequence:

1. **Choose RL anchors with sourcing.** Select observable performance figures (detection range at a stated Pd and Swerling case, Pd at a range, firm-track range under a scan-time limit, track error under a stated manoeuvre) and record the source, the conditions it was measured or stated for, and an uncertainty that becomes the tolerance. Anchors should be independent where possible, and must be stated in the same terms the evaluator measures. Do not invent anchors to match the current model.
2. **Write the fit specification.** Decide which `[DERIVE]`/`[MODEL]` tunables are genuinely uncertain, with physically defensible `[min, max]` and a sensible `scale`; leave `[SOURCE]` hardware frozen. Set anchor weights only from confidence, and pick `seed`, `trials` and a budget you are willing to spend.
3. **Validate.** Run `validate-spec`. Fix spec schema, freeze-policy, tracker-tier and path errors, and any authored radar or component file that fails to bake on its own, before running anything. Auto-created blocks exist only for candidate bakes and patch proposals, so `validate-spec` cannot make an invalid authored asset pass.
4. **Evaluate the baseline.** Run `eval` and read the initial simulated values against the RL targets. Confirm units, geometry, mode and PRF selection, and that the authored radar is in the right ballpark. A baseline that is already invalid or wildly inconsistent is an anchor or evaluator problem, not a search problem.
5. **Fit.** Run `fit` with enough budget for the parameter count. Keep the report and JSON when the run is meant to inform a config change; the patch comment records the seed and loss.
6. **Inspect the diagnostics.** Read the anchor residuals, bound hits, underdetermined or override warnings, invalid-candidate count, and the initial-to-fitted change. A smaller loss is necessary but not sufficient: ask whether the fitted values are physically plausible and whether each anchor earned its weight. If parameters hit bounds or the warning is underdetermined, return to step 1 or 2 rather than accepting the numbers. Before committing, repeat with a different seed and/or more trials if the anchors are trial-based; a fit that only works for one seed is not yet a calibration. On closed-loop tracking anchors, candidate-dependent early exits can also change which noise draws are consumed, so part of a small initial-to-fitted change may be a different realization rather than the parameters.
7. **Review and apply the patch by hand.** Paste the `[CALIBRATED]` values into the radar YAML or the component YAML, with their comments, only after accepting them. For a block that already exists, merge only the listed fitted leaves; for a block the proposal auto-created, paste the whole emitted block (including its default siblings). Change one logical thing per commit where practical; do not let the fitter write to `configs/`.
8. **Re-validate and re-evaluate the edited config.** Run `validate-spec` / the simulator's config verification on the edited YAML, then run `eval` with the same spec. This confirms the merged config bakes on its own, without the fitter's auto-creation. The authored values are now the fitted ones, so the initial simulated values should match the previous `Fitted Sim` column and the loss should match the fitted loss (up to rounding in the pasted values; the patch itself uses round-trip values). An unexplained mismatch means the pasted snippet and the tested candidate were not the same config. The simulator's own tests and config checks remain the final gate.
9. **Commit the config change with provenance.** The commit records the anchor sources, the spec and seed/loss marker, and the review that accepted the values. The fitter is never part of the runtime; the committed YAML is.

## Extending calibration tools to other assets

`calibration/tools/` is meant to grow beyond radars. Future fitters for EO/IR seekers, airframes or ordnance live as sibling projects under `calibration/tools/<Fitter>/` with their own tests (for example `calibration/tools/<Fitter>.Tests/`), samples and docs. `RadarFitter` is the reference, not a framework to import: each fitter keeps its own spec schema and evaluator, while following these shared conventions.

- **Standalone and offline.** A fitter is its own .NET console project that references `SimCore` and `SimCli` as libraries. It is not referenced by production projects or the simulator test project, it does not run inside a simulator loop, and it writes only to the report paths the user names, guarded against writing inside the asset's authoring tree or over the asset YAML.
- **Strict, explicit specifications.** Use a versioned, strictly validated spec file (`*.fit.yaml` for radar; an analogous name for other domains). Reject unknown keys, duplicate keys, non-finite numbers and out-of-range values; make every bound, tolerance, weight, seed and trial count explicit or give a documented default. Fail validation with messages that name the offending key and asset.
- **Freeze lists per asset domain.** Each fitter classifies its asset's fields into frozen `[SOURCE]` hardware and tunable `[DERIVE]`/`[MODEL]` values, enforces the freeze by default, and offers an explicit, loud override only for deliberate hardware studies. The radar lists in [Hardware freeze policy](#hardware-freeze-policy) are RadarFitter's; an EO/IR seeker, airframe or ordnance fitter must define its own with the same intent: design inputs with provenance stay fixed while uncertain modelled values may be fitted.
- **Common random numbers and determinism.** Derive per-anchor, per-trial seeds deterministically from a master seed and indices, give every candidate the same per-trial seeds, seed restarts deterministically, and document the scope of both determinism (same runtime, machine and inputs) and CRN: state whether candidates actually consume identical draws. Closed-loop simulators with state-dependent RNG streams may share seeds without sharing realized draws; do not claim paired draws unless the evaluator guarantees them. Report the seed and trial count with every result.
- **Same kernels, never a surrogate.** Evaluate candidates by patching the asset YAML, baking through `ConfigBaker.Bake`, loading with `SimDef.Load` and calling the `SimCore` code paths the simulator uses. Invalid candidates score `+inf` and are counted; they never crash the search. There is no second performance model to drift from the simulator.
- **Reports for human review.** Print concise tables (parameters with initial, fitted and bound flags; anchors with target, initial and fitted simulated values, residual and weight), run metadata and warnings; emit a copy-paste YAML patch annotated with the calibration seed and loss; optionally write Markdown and JSON to user-named report paths. Never write inside `config_root`, any `configs/` directory or over the asset YAML, and never commit or apply a value.
- **Limits stated in the output.** Warn on an underdetermined parameter/anchor count, on values at a bound and on override use, and document the evaluator and search assumptions. Calibrated values are only as trustworthy as the anchors' provenance and the reviewer's acceptance; no fitter should present local-search output as uniquely physical.
