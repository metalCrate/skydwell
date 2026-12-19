# AN/APG-66 RadarFitter calibration handoff

Status: current — independently approved on `1f39820689c87a646097cf4aa81cc5ef1a3e1bee` (re-review `#1145`, outcome `#1147`, findings none)

## Objective and scope

Moldarium objective `apg66-radar-calibration` (registered event `1129`, approved
event `1134`), base HEAD `0abef5b` on `main`. Calibration of the early F-16A
Block 10 AN/APG-66 asset (`configs/radars/an-apg-66.yaml` and its modular
components under `configs/components/radar/apg66/`) with
`calibration/tools/RadarFitter`. No `SimCore/`, `SimCli/`, `calibration/tools/`
or other pack under `configs/` was changed. No `--allow-hardware-override` was
used and no frozen `[SOURCE]` hardware value was altered. The pre-existing
uncommitted `Docs/Tasks/KNOWN_ISSUES.md` edit was left untouched and unstaged.

Round 1 was committed as `11f7c42c27cefc690f39893bd5dd295636ec73bb` and reviewed
as request `#1142`; the reviewer requested changes (outcome `#1143`). This
handoff describes the corrected fix revision on top of `11f7c42`, which
supersedes the round-1 fitted MPRF value and round-1 look-down anchor. The
round-1 report is committed with this fix; round 2 is recorded under
[Independent review](#independent-review).

## Fit specification and RL anchors

`calibration/f16a/apg66.fit.yaml` targets `configs/radars/an-apg-66.yaml` with
`config_root: configs`, `seed: 20261219`, `trials: 40`, optimizer `hybrid`
(`max_evaluations: 160`, `restarts: 2`, `tolerance: 1.0e-4`). It has four
anchors and two bounded `[DERIVE]`/`[MODEL]` parameters
(`parameters.Count <= anchors.Count`), and `validate-spec` reports no warnings.

Both published detection bands are centered on their arithmetic midpoint with
one tolerance equal to the band half-width, so the equality range
`expected +/- tolerance` is exactly the cited band:

| Anchor | Kind and geometry | Sourced RL target and conversion | Caveat |
| --- | --- | --- | --- |
| `look-up-lprf-pd50` | `detection_range`, RWS LPRF, look-up, radar/target 6000 m co-altitude, 5 m^2, 250 m/s head-on, Swerling 1 | 60,000 m at Pd 0.50, tolerance 15,000 m, weight 1. [FI] APG-66(V)1 look-up band 45-75 km; midpoint 60 km; equality band 60,000 +/- 15,000 = [45,000, 75,000] m. | [FI] is a family band, not a Block-10 datasheet, and gives no RCS/Pd; the anchor adopts the conventional 5 m^2 / Pd 0.50 convention. Co-altitude avoids the LPRF blind-speed notch: at 2 kHz unambiguous velocity is lambda*PRF/2 = 30.591 m/s, and 250 m/s is only 0.27 m/s outside the eighth blind speed with the legacy 5 m/s notch half-width. |
| `look-down-mprf-pd50` | `detection_range`, RWS MPRF, look-down, radar 6000 m / target 4000 m, same target | 46,000 m at Pd 0.50, tolerance 9,000 m, weight 1. [FI] look-down band 37-55 km; midpoint 46 km; equality band 46,000 +/- 9,000 = [37,000, 55,000] m. | **Corrected after review-1142.** Round 1 used expected 55,000 m +/- 9,000 m, whose actual equality band was [46,000, 64,000] m and did not span 37-55 km; that anchor is withdrawn. The midpoint is a band convention, not a measured Pd 0.50 point. [GS] prints 34.5 nmi (55.6 km); 34.5 nmi * 1852 m/nmi = 63,894 m, an inconsistent conversion. Its printed 55.6 km lies near the top of [FI]'s band and is recorded as context, not used to bias the anchor to the top. The 2,000 m depression keeps the boresight ground intercept inside the modeled radio horizon across the 5-90 km bracket. |
| `look-down-beaming-notch` | `pd_at_range`, RWS MPRF, look-down, radar 6000 m / target 4000 m, 37,040 m = 20 nmi, aspect 90 deg, 5 m^2, 250 m/s, Swerling 1 | Pd must stay <= 0.05 (`max_pd: 0.05`, `tolerance_pd: 0.05`, weight 2), one-sided upper-bound residual. [IEEE] Ringel, Mooney and Long, "F-16 Pulse Doppler Radar (AN/APG-66) Performance", IEEE TAES AES-19(1), 1983, pp. 147-158, doi:10.1109/TAES.1983.309429, describes MPRF downlook range as a function of radial velocity and the main-beam clutter notch; [W]/[GS] describe MPRF look-down operation in heavy clutter. | A beaming target has zero ground-referenced radial velocity and is hard-rejected by the coherent MLC notch when the ground-clutter patch exists. The paper's curves were not transcribed; this is a qualitative notch guard, not a measured notch depth. |
| `look-down-firm-track` | `firm_track_range`, RWS MPRF, look-down, radar 6000 m / target 5000 m, max scan 4.0 s, required Firm fraction 0.8, 5 m^2, 250 m/s head-on | Expected 46,000 m, tolerance 9,000 m, bracket 35-100 km, weight 0.5. Derived tracking expectation from the [FI]/[GS] 37-55 km look-down envelope midpoint and the modeled ~2.09 s single-bar RWS revisit: a detected look-down target should be held as a Firm track within about two revisits. | This is a derived expectation, not an independently published APG-66 firm-track measurement, hence down-weighted to 0.5. The reviewer noted it remains a limitation against the strictest reading of "sourced tracking anchor"; it is disclosed and kept down-weighted. The 1,000 m depression keeps the target inside the horizontal 0 deg raster bar's 1.783 deg half-beam while still looking down; 35 km is where that beam begins to cover the target. |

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

## Tuned parameters, refit after review-1142, and bound conflict

Only the two profile waveform `system_loss_lin` leaves were released, both
authored `1.6` linear (2.04 dB `[MODEL]`) and bounded `[1.0, 4.0]` linear
(0-6.02 dB transmit/antenna/processing RF loss). The fitted profile losses live
in the shared waveform components, so the three MPRF profiles `[0]` RWS, `[2]`
SAM, `[4]` STT and the four LPRF profiles `[1]` RWS, `[3]` SAM, `[5]` STT, `[6]`
ACM inherit the same physical `[MODEL]` loss per waveform. This index mapping
was corrected after review-1142; round 1's comment had wrongly listed `[6]` as
MPRF and omitted `[3]`.

| Parameter | Authored | Round 1 (superseded) | Final refit | Linear | dB | At bound? |
| --- | --- | --- | --- | --- | --- | --- |
| `mode_profiles[0].waveform.system_loss_lin` (MPRF) | 1.6 | 3.238933885632245 | **4.0** | 4.0 | 6.02 | **yes, max bound of [1, 4]** |
| `mode_profiles[1].waveform.system_loss_lin` (LPRF) | 1.6 | 1.5966462219098325 | **1.5966462219098325** | 1.5966462219098325 | 2.03 | no, interior |

The LPRF look-up link was already at the RL range (59,963.5 m authored vs
60,000 m) and its anchor did not change when the look-down anchor was
recentered, so the refit reproduces its round-1 value to full precision. That
2.03 dB value essentially confirms the authored 2.04 dB LPRF loss.

**Bound conflict, reported honestly and not hacked away.** With the corrected
46 km look-down midpoint, the refit consumed 119/160 evaluations and converged
to the declared upper bound `4.0` linear (6.02 dB) for the MPRF loss, with
`RadarFitter` warning `parameter_hit_bound`: "fitted value 4 sits on its max
bound [1, 4]. The anchors pull outside the declared box; review the physical
bound or add anchors. The bound value is not a calibrated estimate beyond the
box." The fitted MPRF value `4.0` is therefore a **censored optimum**, not a
point estimate of APG-66 hardware loss. The declared box [1.0, 4.0] linear was
kept unchanged; it was not widened after seeing the result. At 4.0 the modeled
head-on look-down range is 54,029.083 m (still inside the published 37-55 km
band, but 8.03 km above its 46 km midpoint), while the derived firm-track range
is 39,292.603 m (6.71 km below its 46 km expectation). Reaching the 46 km
midpoint through noise-limited link loss alone would require an effective MPRF
loss above 6.02 dB, outside the declared physical box; the remaining loss is
this explicit bound/anchor conflict.

This is a documented model limitation, not a claim about APG-66 hardware. In
the current `SimCore` front-end kernel, mainlobe ground clutter only adds power
to a target when the target range lies in the same range cell as the boresight
ground intercept, and the MLC notch is a hard rejection of targets with
`|ground radial velocity| <= 25 m/s`; it does not add diffuse mainbeam clutter
power to a head-on look-down target at arbitrary slant range. Consequently
`front_end.look_down_clutter_sigma0_lin` and
`front_end.mlc_notch_half_width_mps` leave the head-on anchors flat and only
move the already-zero beaming guard, so they were not released and the asset
still omits `front_end`/`ccm` and uses legacy defaults. Receiver noise figure
was also left at authored 3.16: absolute SNR anchors only constrain the product
`noise_figure * system_loss`, so releasing it as well would be an
unidentifiable ridge and would not lift the MPRF bound ceiling (lowering LPRF
loss to compensate reaches its own lower bound first). The MPRF loss carries
the modeled look-down processing/clutter degradation that the kernel does not
otherwise add to a head-on target return; it remains a calibrated `[MODEL]`
parameter, not an APG-66 specification or measurement.

## Fit results

Command (tool built at base `0abef5b`; `dotnet run --project
calibration/tools/RadarFitter -c Release --no-build -- ...` is equivalent):

```text
dotnet calibration/tools/RadarFitter/bin/Release/net8.0/RadarFitter.dll fit calibration/f16a/apg66.fit.yaml \
  --out-report calibration/f16a/apg66-calibration-report.md \
  --out-json calibration/f16a/apg66-calibration-report.json
```

Final fit on the corrected anchors: 119/160 evaluations, 2 restarts plus the
initial point, 0 invalid candidates, elapsed 43,039.3 ms, **1 warning
(`parameter_hit_bound`, MPRF at max)**. The fit started from the round-1
applied config (`3.2389339`, `1.5966462`), because the spec was recentered
after round 1 had already written those values; on the corrected anchors that
starting point has loss `1.5591275`. The original authored baseline (`1.6`,
`1.6` from base `0abef5b`) was separately evaluated under the corrected anchors
in a temporary copy and has loss `5.7908402` (look-up residual -0.0024312,
look-down residual +2.3753, notch 0, firm-track residual +0.54542). Final fit:

| Anchor | RL target | Initial sim (round-1 config) | Fitted sim | Fitted residual | Weight |
| --- | --- | --- | --- | --- | --- |
| `look-up-lprf-pd50` | 60,000 m | 59,998.932 m | 59,998.932 m | -7.1208E-05 | 1 |
| `look-down-mprf-pd50` | 46,000 m | 56,856.537 m | 54,029.083 m | +0.89212 | 1 |
| `look-down-beaming-notch` | <= 0.05 Pd | 0.0000 | 0.0000 | 0 | 2 |
| `look-down-firm-track` | 46,000 m | 41,895.142 m | 39,292.603 m | -0.74527 | 0.5 |

Initial loss `1.5591275` -> fitted loss `1.0735897361358375` (31.1% below the
round-1 starting point; 81.5% below the original authored baseline
`5.7908402`) with one bound warning. The look-up anchor is matched to 1.1 m,
the beaming notch stays at Pd 0, the look-down detection range moved down from
56.86 km to 54.03 km into the published band, and the derived firm-track range
moved from 41.90 km to 39.29 km. The look-down anchor residual remains +0.892
tolerance units and the firm-track residual -0.745 units; the optimizer cannot
reduce both further inside the declared physical box. No result is hidden or
reported as a clean bound-free fit: the final report itself carries the
`parameter_hit_bound` warning and the censored optimum is stated in the YAML
provenance and handoff. Reports:
`calibration/f16a/apg66-calibration-report.md` and
`calibration/f16a/apg66-calibration-report.json` (tool output, JSON line
endings normalized from CRLF to LF for `git diff --check`; no content change).

## Applied YAML and re-evaluation

Both fitted values were applied at full precision to the shared components so
all profiles using each waveform inherit the same physical loss:

- `configs/components/radar/apg66/waveform-mprf.yaml`: `system_loss_lin: 4.0`,
  block tagged `# [CALIBRATED]` with seed `20261219`, loss `1.0735897361`,
  anchors `look-down-mprf-pd50`, `look-down-firm-track`,
  `look-down-beaming-notch`, and `[MODEL]` explanation. Comments explicitly
  state the value sits exactly on the declared max bound `[1, 4]`, that
  `RadarFitter` emitted `parameter_hit_bound`, that the bound value is not a
  calibrated estimate beyond the box, and that the bound was not widened.
- `configs/components/radar/apg66/waveform-lprf.yaml`: `system_loss_lin:
  1.5966462219098325` (unchanged by the refit), block tagged `# [CALIBRATED]`
  with seed `20261219`, loss `1.0735897361`, anchor `look-up-lprf-pd50`, and
  `[MODEL]` explanation that it sits interior to `[1, 4]`.
- `configs/radars/an-apg-66.yaml`: provenance header updated for loss
  `1.0735897361` and explicitly notes the fitted MPRF loss sits on its declared
  max bound with a `parameter_hit_bound` warning and is not a calibrated
  estimate beyond the box; no numeric radar field changed. No other APG-66
  component, no `[SOURCE]` hardware field and no other pack YAML was edited.

Re-running `eval calibration/f16a/apg66.fit.yaml` on the updated YAML reports
initial values `4.0` and `1.5966462219098325` and reproduces the fitted
simulation values exactly: look-up 59,998.932 m; look-down 54,029.083 m; notch
0.0000 Pd; firm track 39,292.603 m; loss 1.0735897; warnings none. (The fit
report's warning belongs to the optimization that produced the bound value;
the evaluation of the already-applied values has no optimization warning.)
This confirms the working-tree config matches the fitted report. Round-1
report files and round-1 fitted values are preserved in Git history at
`11f7c42` and in the committed review-1142 report; they are superseded by this
fix.

## Test, hash and baseline updates

- `SimTests/Apg66ConfigTests.cs`:
  `ExpectedApg66PackSha256` updated to
  `79FA11F0FAF0771E1D3FAAB9AC1638C6A01D5FFD9499BD769FFB1F960DDE1B5F`;
  `ExpectedMprfSystemLossLin` is `4.0` with a comment naming the bound
  warning; `ExpectedLprfSystemLossLin` remains `1.5966462219098325`. The root
  waveform, per-profile loop and `AssertWaveform` assert the fitted loss by PRF
  regime rather than the old authored `1.6`.
- `SimTests/ReferenceConfigTests.cs` and `SimTests/SensorConfigTests.cs`:
  pinned config-set hash updated to `0x0e611e8b752f5590UL`.
- Pack comparison against a base `0abef5b` archive baked with the same
  `SimCli bake-configs`: only `radars/an-apg-66.simdef` differs
  (`7CFA4918...` -> `79FA11F0...`); all 14 other packs (flat-grass, three
  root packs, cold-war 3, modern 6, WWII 2) have identical SHA-256 bytes.
  `configs/reference/README.md` prose was updated for the current hash, pack
  SHA, new fitted values and `[CALIBRATED]`/bound-hit disclosure; its reference
  YAML assets were not modified.
- Current-baseline documentation updated in `configs/reference/README.md`,
  `Docs/CONTRACTS.md`, `Docs/SENSOR_SCHEMA.md`, `Docs/ROADMAP.md`, this
  handoff, the active checklist baselines, and the append-only
  `Docs/Tasks/PHASE_3E_LOG.md` entry for this fix. Historical rows and old log
  entries that record earlier revisions' hashes or the superseded round-1
  calibration are preserved as history; the checklist explicitly marks
  `0x28b84904b0e65c85` as the superseded round-1 hash.
- `Docs/Tasks/KNOWN_ISSUES.md` remains the user's pre-existing uncommitted edit,
  neither modified nor staged by this work.

## Verification gates on the fix

Run on the working tree after the last code/config/report edit; commands use
the repository's in-process xUnit runner because VSTest is blocked by the local
sandbox (`Win32Exception (5)` before tests execute).

| Gate | Result |
| --- | --- |
| `dotnet format --verify-no-changes --no-restore` | exit 0; workspace-load warning only. |
| `dotnet build -c Release -m:1 -nodeReuse:false` | exit 0; **0 warnings / 0 errors**. |
| Focused `Apg66` before the full run | **8/8 passed** (xunit 0.437 s, wall 0.526 s). |
| Focused inventory and sensor hash tests | `ReferenceConfigInventory...` **1/1**; `LegacyAssetsWithoutRcs...` **1/1**. |
| Standard suite (`Skydwell.XunitRunner.dll SimTests.dll`) | **821 total / 817 passed / 0 failed / 4 skipped** (xunit 27.136 s, wall 27.204 s); the four skips are the pre-existing `SharedTableTests` needing `SKYDWELL_REFERENCE_ROOT`. |
| `dotnet build -c Release -p:SimInvariants=true -m:1 -nodeReuse:false` | exit 0; **0 warnings / 0 errors**. |
| Invariant suite (`SIM_INVARIANTS`) | **827 total / 823 passed / 0 failed / 4 skipped** (xunit 30.803 s, wall 30.883 s). |
| Normal Release rebuilt after invariant run | exit 0; **0 warnings / 0 errors**. |
| `dotnet run --project SimCli -c Release --no-build -- verify-configs configs/` | exit 0; `atmospheres=1 terrains=1 config-set-hash=0x0e611e8b752f5590 airframes=3`. |
| `dotnet run --project SimCli -c Release --no-build -- monte-carlo-pk` | exit 0; 19 scenarios / 3800 trials / 76000 dwells; outcome digest **`0x6d20f4d89a5dd4c9` unchanged**; allocation PASS (radar-dwell 0 B/76000, ewr-ew 0 B/16000, chaff 0 B/12000, whole pass 0 B, control 360448 B/4096); timing PASS 984.0 ms vs 30000 ms budget. |
| RadarFitter `validate-spec`, `eval`, `fit` | validate OK no warnings; authored baseline under corrected anchors (temp base copy) loss 5.7908402; final fit 119/160 evals, 2 restarts, 0 invalid, loss 1.5591275 -> 1.0735897361358375, **1 warning `parameter_hit_bound` (MPRF 4.0 at max)**; post-apply eval reproduces fitted values, loss 1.0735897, warnings none. |
| Pack byte comparison vs base `0abef5b` archive | 14 other packs identical; only `radars/an-apg-66.simdef` changed to `79FA11F0FAF0771E1D3FAAB9AC1638C6A01D5FFD9499BD769FFB1F960DDE1B5F`. |
| `git diff --check` | clean after normalizing the tool-generated JSON report's CRLF line endings to LF. |

## Independent review

**Round 1 — request `#1142` on candidate `11f7c42c27cefc690f39893bd5dd295636ec73bb`.**
Run `17577c2d4f5c425f8da7b302777dc74b`, outcome **`#1143`**, verdict
**`changes_requested`**. Report:
[Docs/Handoffs/review-1142-17577c2d4f5c425f8da7b302777dc74b.md](review-1142-17577c2d4f5c425f8da7b302777dc74b.md),
SHA-256 `e8949220ae6a6faa2732cc0cd7f2b88dd9226bc7e33265e81ec64208be7e60d5`.
Findings and resolution in this fix revision:

- **M1 Medium — look-down anchor tolerance centered on 55 km did not span the
  cited 37-55 km band.** Resolved: the anchor was recentered to the band
  midpoint 46,000 m with tolerance 9,000 m, so its equality band is exactly
  [37,000, 55,000] m; the spec header, anchor comments and this handoff now
  state the arithmetic explicitly. The fit was re-run; it now hits the
  physical MPRF upper bound and emits `parameter_hit_bound`, which is applied
  and disclosed as a censored optimum rather than hiding the conflict or
  widening bounds.
- **L1 Low — fit-spec profile inheritance comment listed wrong MPRF/LPRF
  indices.** Resolved: comment now maps MPRF profiles `[0]` RWS, `[2]` SAM,
  `[4]` STT and LPRF profiles `[1]` RWS, `[3]` SAM, `[5]` STT, `[6]` ACM.
- **L2 Low — handoff claimed an append-only log update absent from the
  commit.** Resolved: the claim now refers to the
  `Docs/Tasks/PHASE_3E_LOG.md` entry actually included in this fix commit;
  active docs and checklist baselines are updated in the same commit.

The reviewer also noted as a scope concern (not a separate finding) that the
firm-track anchor is a disclosed, down-weighted derived expectation rather than
an independently published firm-track measurement; that status is unchanged
and stated above. The reviewer did static review only and did not independently
rerun the gates; the gate evidence remains lead-run.

**Round 2 — re-review request `#1145` on fix revision
`1f39820689c87a646097cf4aa81cc5ef1a3e1bee`.** Run
`9c2e7ae24879443f80615eafddd5d76d`, outcome **`#1147`**, verdict
**`approved`**, findings **none** (`[]`), completed in 71.9 s, linked to
objective `apg66-radar-calibration`, batch `1141`. Report:
[Docs/Handoffs/review-1145-9c2e7ae24879443f80615eafddd5d76d.md](review-1145-9c2e7ae24879443f80615eafddd5d76d.md),
SHA-256 `fb3fd799817f2866488d47b5ea9d96a73b7b1208f7dd97d3873dd8f4bd068d7d`.
The reviewer confirmed **M1 resolved** (expected 46,000 m +/- 9,000 m with
equality band [37,000, 55,000] m, arithmetic shown in header/comments, report
records target 46,000 m, fitted 54,029.083 m, residual +0.89212), **L1
resolved** (MPRF `[0],[2],[4]`; LPRF `[1],[3],[5],[6]`), and **L2 resolved**
(the log entry is in the fix commit and the handoff refers to that actual
update). It checked the reported residuals and loss arithmetic as consistent,
found applied values match the report, noted the `parameter_hit_bound` warning
and that the bound was not widened, and judged applying 4.0 as the best in-box
fit defensible under the stated modeling limits with the censored optimum
disclosed in spec, YAML, reports and handoff. LPRF remains interior; hash/pack
expectations are consistent; no `[SOURCE]` hardware value or other pack YAML
changed. The reviewer restated as a scope note that the firm-track anchor
remains a disclosed, down-weighted derived expectation and found it creates no
new technical inconsistency. The review was static over the supplied diff,
reports, comments and cross-document claims; the reviewer did not rerun gates
or independently recompute hashes/test counts, so those remain lead-run
evidence. Final approved source/test/config revision is
`1f39820689c87a646097cf4aa81cc5ef1a3e1bee`; the docs-only closure commit adds
this approved review report and handoff/log/checklist/ROADMAP bookkeeping. No
source, test, config or report changed after `1f39820`.
