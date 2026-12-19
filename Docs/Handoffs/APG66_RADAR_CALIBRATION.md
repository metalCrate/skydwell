# AN/APG-66 RadarFitter calibration handoff

Status: current

## Objective and scope

Moldarium objective `apg66-radar-calibration` (registered event `1129`, approved
event `1134`), base HEAD `0abef5b` on `main`. Calibration of the early F-16A
Block 10 AN/APG-66 asset (`configs/radars/an-apg-66.yaml` and its modular
components under `configs/components/radar/apg66/`) with
`calibration/tools/RadarFitter`. No `SimCore/`, `SimCli/`, `calibration/tools/`
or other pack under `configs/` was changed. No `--allow-hardware-override` was
used and no frozen `[SOURCE]` hardware value was altered. The pre-existing
uncommitted `Docs/Tasks/KNOWN_ISSUES.md` edit was left untouched and unstaged.
The reviewer section below is filled in by the independent review closure.

## Fit specification and RL anchors

`calibration/f16a/apg66.fit.yaml` targets `configs/radars/an-apg-66.yaml` with
`config_root: configs`, `seed: 20261219`, `trials: 40`, optimizer `hybrid`
(`max_evaluations: 160`, `restarts: 2`, `tolerance: 1.0e-4`). It has four
anchors and two bounded `[DERIVE]`/`[MODEL]` parameters
(`parameters.Count <= anchors.Count`), and `validate-spec` reports no warnings.

| Anchor | Kind and geometry | Sourced RL target and conversion | Caveat |
| --- | --- | --- | --- |
| `look-up-lprf-pd50` | `detection_range`, RWS LPRF, look-up, radar/target 6000 m co-altitude, 5 m^2, 250 m/s head-on, Swerling 1 | 60,000 m at Pd 0.50, tolerance 15,000 m, weight 1. [FI] APG-66(V)1 look-up band 45-75 km (midpoint 60 km). | [FI] is a family band, not a Block-10 datasheet, and gives no RCS/Pd; the anchor adopts the conventional 5 m^2 / Pd 0.50 convention and the tolerance spans the band. Co-altitude avoids the LPRF blind-speed notch: at 2 kHz unambiguous velocity is lambda*PRF/2 = 30.591 m/s, and 250 m/s is only 0.27 m/s outside the eighth blind speed with the legacy 5 m/s notch half-width. |
| `look-down-mprf-pd50` | `detection_range`, RWS MPRF, look-down, radar 6000 m / target 4000 m, same target | 55,000 m at Pd 0.50, tolerance 9,000 m, weight 1. [FI] look-down band 37-55 km (top 55 km); [GS] prints 34.5 nmi (55.6 km). | [GS]'s printed conversion is inconsistent: 34.5 nmi * 1852 m/nmi = 63,894 m, not 55,600 m. The 55 km anchor follows [FI]'s top band and [GS]'s printed kilometres; tolerance spans 37-55 km. The 2,000 m depression keeps the boresight ground intercept inside the modeled radio horizon across the 5-90 km bracket. |
| `look-down-beaming-notch` | `pd_at_range`, RWS MPRF, look-down, radar 6000 m / target 4000 m, 37,040 m = 20 nmi, aspect 90 deg, 5 m^2, 250 m/s, Swerling 1 | Pd must stay <= 0.05 (`max_pd: 0.05`, `tolerance_pd: 0.05`, weight 2), one-sided upper-bound residual. [IEEE] Ringel, Mooney and Long, "F-16 Pulse Doppler Radar (AN/APG-66) Performance", IEEE TAES AES-19(1), 1983, pp. 147-158, doi:10.1109/TAES.1983.309429, describes MPRF downlook range as a function of radial velocity and the main-beam clutter notch; [W]/[GS] describe MPRF look-down operation in heavy clutter. | A beaming target has zero ground-referenced radial velocity and is hard-rejected by the coherent MLC notch when the ground-clutter patch exists. The paper's curves were not transcribed; this is a qualitative notch guard. |
| `look-down-firm-track` | `firm_track_range`, RWS MPRF, look-down, radar 6000 m / target 5000 m, max scan 4.0 s, required Firm fraction 0.8, 5 m^2, 250 m/s head-on | Expected 46,000 m, tolerance 9,000 m, bracket 35-100 km, weight 0.5. Derived tracking expectation from the [FI]/[GS] 37-55 km look-down envelope and the modeled ~2.09 s single-bar RWS revisit: a detected look-down target should be held as a Firm track within about two revisits. | This is a derived expectation, not a published APG-66 firm-track range, hence down-weighted. The 1,000 m depression keeps the target inside the horizontal 0 deg raster bar's 1.783 deg half-beam while still looking down; the lower bracket bound 35 km is where that beam begins to cover the target. |

Other consulted public context, not used as anchors: [W] Wikipedia "AN/APG-66"
(X-band coherent pulse-Doppler, MSA planar array, uplook LPRF, downlook MPRF,
80 nmi = 148,160 m instrumented range, not a detection range); [RT]
Radartutorial.eu (80 NM ~ 150 km instrumented range; (V)2 upgrade later
increased heavy-clutter/jamming detection from 65 to 83 km, a later-variant
figure); [GD] a General Dynamics figure relayed on the Key Aero forum
(2011-12-08) of "about 40 nautical miles versus a closing, Phantom sized
target" = 40 * 1852 = 74,080 m (Phantom-sized is larger than 5 m^2 and the
closure geometry is unstated, so corroborating context only).

Source URLs (accessed 2026-12-19):
- [FI] Forecast International AN/APG-66 data table (archived 2008-01-06) as
  reproduced at https://de.wikipedia.org/wiki/AN/APG-66#Technische_Daten
  (the archive.org copy returned HTTP 429 on access; the Wikipedia table was
  read directly).
- [GS] https://www.globalsecurity.org/military/systems/aircraft/systems/an-apg-66.htm
- [W] https://en.wikipedia.org/wiki/AN/APG-66
- [RT] https://www.radartutorial.eu/19.kartei/08.airborne/en/karte015.en.html
- [GD] https://www.key.aero/forum/modern-military-aviation/116388-look-up-detection-range-of-the-an-apg-66-68-radar-family
- [IEEE] https://doi.org/10.1109/TAES.1983.309429

## Tuned parameters and model finding

Only the two profile waveform `system_loss_lin` leaves were released, both
authored `1.6` linear (2.04 dB `[MODEL]`) and bounded `[1.0, 4.0]` linear
(0-6.02 dB transmit/antenna/processing RF loss):

| Parameter | Authored | Fitted | Linear | dB | At bound? |
| --- | --- | --- | --- | --- | --- |
| `mode_profiles[0].waveform.system_loss_lin` (MPRF) | 1.6 | 3.238933885632245 | 3.238933885632245 | 5.10 | no |
| `mode_profiles[1].waveform.system_loss_lin` (LPRF) | 1.6 | 1.5966462219098325 | 1.5966462219098325 | 2.03 | no |

The LPRF link was already at the RL range (59,963.5 m initial vs 60,000 m), so
the fit confirms it essentially unchanged. The MPRF loss carries the look-down
degradation required to bring the noise-limited head-on look-down range down
towards the sourced band. This is a documented model limitation, not a claim
about APG-66 hardware losses: in the current `SimCore` front-end kernel,
mainlobe ground clutter only adds power to a target when the target range lies
in the same range cell as the boresight ground intercept, and the MLC notch is
a hard rejection of targets with `|ground radial velocity| <= 25 m/s`; it does
not add diffuse mainbeam clutter power to a head-on look-down target at
arbitrary slant range. Consequently `front_end.look_down_clutter_sigma0_lin`
and `front_end.mlc_notch_half_width_mps` leave the head-on anchors flat and
only move the already-zero beaming guard, so they were not released and the
asset still omits `front_end`/`ccm` and uses legacy defaults. Receiver noise
figure was also left at authored 3.16 because absolute SNR-only anchors only
constrain the product `noise_figure * system_loss`; releasing both would be an
unidentifiable ridge. The fitted MPRF value (5.10 dB MPRF link loss) is inside
the physically plausible 0-6 dB box and did not slam into a bound; it remains a
calibrated `[MODEL]` parameter, not an APG-66 specification.

## Fit results

Command (tool built at base `0abef5b`; `dotnet run --project
calibration/tools/RadarFitter -c Release --no-build -- ...` is equivalent):

```text
dotnet calibration/tools/RadarFitter/bin/Release/net8.0/RadarFitter.dll fit calibration/f16a/apg66.fit.yaml \
  --out-report calibration/f16a/apg66-calibration-report.md \
  --out-json calibration/f16a/apg66-calibration-report.json
```

Results (160/160 evaluations, 2 restarts plus initial point, 0 invalid
candidates, warnings none, elapsed 59,474.8 ms):

| Anchor | RL target | Initial sim | Fitted sim | Fitted residual | Weight |
| --- | --- | --- | --- | --- | --- |
| `look-up-lprf-pd50` | 60,000 m | 59,963.531 m | 59,998.932 m | -7.1208E-05 | 1 |
| `look-down-mprf-pd50` | 55,000 m | 67,377.777 m | 56,856.537 m | +0.20628 | 1 |
| `look-down-beaming-notch` | <= 0.05 Pd | 0.0000 | 0.0000 | 0 | 2 |
| `look-down-firm-track` | 46,000 m | 50,908.813 m | 41,895.142 m | -0.4561 | 0.5 |

Initial loss `2.0402231` -> fitted loss `0.14656371` (a 92.8% drop), no
warnings, no bound hit. The remaining loss is the weighted compromise between
the look-down detection anchor (56.86 km, 1.86 km above the 55 km source top,
0.21 tolerance units) and the derived firm-track anchor (41.90 km, 4.10 km
below its 46 km expected centre, 0.46 tolerance units), with the look-up anchor
matched to within 1.1 m and the beaming notch at Pd 0. The optimizer stopped at
an interior point: the public look-down band and the derived firm-track
expectation pull the single MPRF loss in opposite directions, and the fit does
not hide that trade-off by widening bounds or weights. Reports:
`calibration/f16a/apg66-calibration-report.md` and
`calibration/f16a/apg66-calibration-report.json`.

## Applied YAML and re-evaluation

Both fitted values were applied at full precision to the shared components so
all profiles using each waveform inherit the same physical loss:

- `configs/components/radar/apg66/waveform-mprf.yaml`: `system_loss_lin:
  3.238933885632245`, block tagged `# [CALIBRATED]` with seed `20261219`, loss
  `0.1465637133`, anchors `look-down-mprf-pd50`, `look-down-firm-track`,
  `look-down-beaming-notch`, and `[MODEL]` explanation.
- `configs/components/radar/apg66/waveform-lprf.yaml`: `system_loss_lin:
  1.5966462219098325`, block tagged `# [CALIBRATED]` with seed `20261219`,
  loss `0.1465637133`, anchor `look-up-lprf-pd50`, and `[MODEL]` explanation.
- `configs/radars/an-apg-66.yaml`: provenance header now defines
  `[CALIBRATED]` and points to the fit spec, seed, loss and report; no numeric
  radar field changed. No other APG-66 component, no `[SOURCE]` hardware
  field and no other pack was edited.

`validate-spec` OK (4 anchors, 2 parameters, no warnings). Re-running `eval
calibration/f16a/apg66.fit.yaml` on the updated committed YAML reports the
fitted values as the initial point and reproduces the fitted simulation values
exactly: look-up 59,998.932 m; look-down 56,856.537 m; notch 0.0000 Pd; firm
track 41,895.142 m; loss 0.14656371; warnings none. This confirms the committed
config matches the fitted report.

## Test, hash and baseline updates

- `SimTests/Apg66ConfigTests.cs`: `ExpectedApg66PackSha256` updated to
  `D81A95003CBD560D042EFA24270FD05E5727B97128ED527E315F1CC598F640FF`;
  new constants pin the calibrated MPRF/LPRF loss; the root waveform and
  per-profile loop and `AssertWaveform` assert the calibrated loss by PRF
  regime rather than the old `1.6`.
- `SimTests/ReferenceConfigTests.cs` and `SimTests/SensorConfigTests.cs`:
  pinned config-set hash updated to `0x28b84904b0e65c85UL`.
- Pack comparison against a HEAD (`0abef5b`) archive baked with the same
  `SimCli bake-configs`: only `radars/an-apg-66.simdef` differs
  (`7CFA4918...` -> `D81A9500...`); all 14 other packs (flat-grass, three
  standard/airframe/atmosphere root packs, cold-war 3, modern 6, WWII 2) have
  identical SHA-256 bytes. `configs/reference/README.md` prose was updated for
  the current hash, pack SHA and `[CALIBRATED]` tag; its reference YAML assets
  were not modified.
- Documentation current-baseline mentions updated in `configs/reference/README.md`,
  `Docs/CONTRACTS.md`, `Docs/SENSOR_SCHEMA.md`, `Docs/ROADMAP.md`, this
  handoff, the checklist baselines and the append-only log. Historical rows and
  old log entries that record earlier revisions' hashes are preserved.

## Verification gates

Run on the working tree after the last code/config/docs edit; commands use the
repository's in-process xUnit runner because VSTest is blocked by the local
sandbox (`Win32Exception (5)` before tests execute).

| Gate | Result |
| --- | --- |
| `dotnet format --verify-no-changes --no-restore` | exit 0; workspace-load warning only. |
| `dotnet build -c Release -m:1 -nodeReuse:false` | exit 0; **0 warnings / 0 errors**. |
| Standard suite (`Skydwell.XunitRunner.dll SimTests.dll`) | **821 total / 817 passed / 0 failed / 4 skipped** (xunit 27.142 s, wall 27.209 s); the four skips are the pre-existing `SharedTableTests` needing `SKYDWELL_REFERENCE_ROOT`. |
| Focused `Apg66` before the full run | **8/8 passed** (xunit 0.429 s, wall 0.519 s); inventory and sensor hash tests passed. |
| `dotnet build -c Release -p:SimInvariants=true -m:1 -nodeReuse:false` | exit 0; **0 warnings / 0 errors**. |
| Invariant suite (`SIM_INVARIANTS`) | **827 total / 823 passed / 0 failed / 4 skipped** (xunit 29.221 s, wall 29.304 s). |
| Normal Release rebuilt after invariant run | exit 0; **0 warnings / 0 errors**. |
| `dotnet run --project SimCli -c Release --no-build -- verify-configs configs/` | exit 0; `atmospheres=1 terrains=1 config-set-hash=0x28b84904b0e65c85 airframes=3`. |
| `dotnet run --project SimCli -c Release --no-build -- monte-carlo-pk` | exit 0; 19 scenarios / 3800 trials / 76000 dwells; outcome digest **`0x6d20f4d89a5dd4c9` unchanged**; allocation PASS (radar-dwell 0 B/76000, ewr-ew 0 B/16000, chaff 0 B/12000, whole pass 0 B, control 360448 B/4096); timing PASS 905.8 ms vs 30000 ms budget. |
| RadarFitter `validate-spec`, `eval`, `fit` | validate OK no warnings; authored eval initial loss 2.0402231; fit loss 0.14656371, 160/160, 0 invalid, 0 warnings; post-apply eval reproduces fitted values and loss 0.14656371. |
| Pack byte comparison vs HEAD archive | 14 other packs identical; only `radars/an-apg-66.simdef` changed to `D81A95003CBD560D042EFA24270FD05E5727B97128ED527E315F1CC598F640FF`. |
| `git diff --check` | clean. |

## Independent review

Pending on the implementation commit. The review is requested through the
project-bound Moldarium server against an approved batch of objective
`apg66-radar-calibration`; the outcome, reviewer verdict, findings and report
path are recorded here and in the append-only log by the closure commit.
