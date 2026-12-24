# IIR Viewer Ablation Summary (`loo_and_single`)

- **Source CSV:** `tools/iir-viewer/ablation_loo_single.csv`
- **Validation:** PASS — 2304 unique combinations, 43 columns, 16 capability masks × 144 engagement scenarios.
- **Engagement grid:** 3 aspects (`rear`, `front`, `side`) × 2 AB (`off`, `on`) × 3 flares (`none`, `bursts`, `interval`) × 4 behaviors (`straight`, `turn_away`, `turn_toward`, `roll_pitch`) × 2 DIRCM (`off`, `on`) = 144 scenarios/mask.
- **Caveat:** `dircm=on` uses a viewer-owned synthetic stationary pod at `(1200, 30, 5000)` that is truth-cued on the missile's own `Locked && Tone` state and cleared after 3 `InertialCoasting` frames. Treat `dircm=on` as a synthetic saturation-halo stress test, not a closed-loop MAWS→DIRCM engagement.

## Capability Ablation: `All` vs `All - 1` (Leave-One-Out)

| Mask | N | Hit | ΔHit vs All | Flare | LostTrack | G-Lim | OnTgt | SeekerRate | Avg TgtTrk | Avg FlareLk |
| --- | ---: | ---: | ---: | ---: | ---: | ---: | ---: | ---: | ---: | ---: |
| All (127) | 144 | 61 (42.4%) | ref | 35 | 19 | 24 | 1 | 4 | 63.4% | 19.3% |
| All - LocalBg (126) | 144 | 54 (37.5%) | -7 | 44 | 18 | 23 | 0 | 5 | 63.6% | 21.6% |
| All - Agc (125) | 144 | 60 (41.7%) | -1 | 33 | 23 | 26 | 0 | 2 | 63.8% | 19.7% |
| All - Ncc (123) | 144 | 58 (40.3%) | -3 | 35 | 21 | 21 | 3 | 6 | 64.1% | 19.6% |
| All - MultiBlob (119) | 144 | 55 (38.2%) | -6 | 31 | 23 | 27 | 3 | 5 | 65.9% | 18.6% |
| All - OptTgo (111) | 144 | 58 (40.3%) | -3 | 32 | 19 | 28 | 2 | 5 | 65.0% | 18.8% |
| All - InsCoast (95) | 144 | 50 (34.7%) | -11 | 30 | 42 | 21 | 1 | 0 | 55.1% | 15.5% |
| All - DualBand (63) | 144 | 57 (39.6%) | -4 | 37 | 18 | 27 | 1 | 4 | 67.5% | 20.9% |

## Capability Ablation: `None` vs `Only 1` (Single Capability)

| Mask | N | Hit | ΔHit vs None | Flare | LostTrack | G-Lim | OnTgt | SeekerRate | Avg TgtTrk | Avg FlareLk |
| --- | ---: | ---: | ---: | ---: | ---: | ---: | ---: | ---: | ---: | ---: |
| None (0) | 144 | 48 (33.3%) | ref | 39 | 30 | 26 | 1 | 0 | 58.5% | 17.7% |
| Only LocalBg (1) | 144 | 55 (38.2%) | +7 | 26 | 39 | 23 | 0 | 1 | 60.9% | 14.8% |
| Only Agc (2) | 144 | 48 (33.3%) | +0 | 39 | 31 | 26 | 0 | 0 | 58.1% | 17.8% |
| Only Ncc (4) | 144 | 48 (33.3%) | +0 | 39 | 31 | 18 | 7 | 1 | 57.3% | 15.9% |
| Only MultiBlob (8) | 144 | 48 (33.3%) | +0 | 40 | 30 | 24 | 2 | 0 | 57.5% | 18.7% |
| Only OptTgo (16) | 144 | 46 (31.9%) | -2 | 41 | 30 | 24 | 1 | 2 | 57.6% | 18.0% |
| Only InsCoast (32) | 144 | 57 (39.6%) | +9 | 45 | 9 | 28 | 2 | 3 | 67.8% | 23.5% |
| Only DualBand (64) | 144 | 51 (35.4%) | +3 | 39 | 37 | 12 | 3 | 2 | 54.9% | 17.3% |

## Overall Outcome Distribution

| Outcome | Count | Share |
| --- | ---: | ---: |
| `Hit` | 854 | 37.1% |
| `Miss_FlareSeduced` | 585 | 25.4% |
| `Miss_LostTrack` | 420 | 18.2% |
| `Miss_G_Limited` | 378 | 16.4% |
| `Miss_OnTarget` | 27 | 1.2% |
| `Miss_SeekerRate` | 40 | 1.7% |

## Breakdown by Aspect

| Group | N | Hit | Flare | LostTrack | G-Lim | OnTgt | SeekerRate | Avg TgtTrk | Avg TermTrk | Avg FlareLk | Med CPA m |
| --- | ---: | ---: | ---: | ---: | ---: | ---: | ---: | ---: | ---: | ---: | ---: |
| rear | 768 | 321 (41.8%) | 208 (27.1%) | 47 (6.1%) | 178 | 11 | 3 | 82.9% | 55.5% | 9.7% | 15.9 |
| front | 768 | 386 (50.3%) | 228 (29.7%) | 35 (4.6%) | 115 | 0 | 4 | 63.3% | 52.7% | 23.5% | 14.6 |
| side | 768 | 147 (19.1%) | 149 (19.4%) | 338 (44.0%) | 85 | 16 | 33 | 37.7% | 24.1% | 22.7% | 1296.7 |

## Breakdown by Afterburner

| Group | N | Hit | Flare | LostTrack | G-Lim | OnTgt | SeekerRate | Avg TgtTrk | Avg TermTrk | Avg FlareLk | Med CPA m |
| --- | ---: | ---: | ---: | ---: | ---: | ---: | ---: | ---: | ---: | ---: | ---: |
| off | 1152 | 339 (29.4%) | 451 (39.1%) | 257 (22.3%) | 86 | 6 | 13 | 48.3% | 31.4% | 26.4% | 124.6 |
| on | 1152 | 515 (44.7%) | 134 (11.6%) | 163 (14.1%) | 292 | 21 | 27 | 74.4% | 56.9% | 10.8% | 15.4 |

## Breakdown by Flare Mode

| Group | N | Hit | Flare | LostTrack | G-Lim | OnTgt | SeekerRate | Avg TgtTrk | Avg TermTrk | Avg FlareLk | Med CPA m |
| --- | ---: | ---: | ---: | ---: | ---: | ---: | ---: | ---: | ---: | ---: | ---: |
| none | 768 | 405 (52.7%) | 0 (0.0%) | 155 (20.2%) | 179 | 12 | 17 | 78.4% | 65.9% | 0.0% | 11.5 |
| bursts | 768 | 340 (44.3%) | 164 (21.4%) | 142 (18.5%) | 100 | 10 | 12 | 69.6% | 45.3% | 7.7% | 16.0 |
| interval | 768 | 109 (14.2%) | 421 (54.8%) | 123 (16.0%) | 99 | 5 | 11 | 35.9% | 21.1% | 48.1% | 135.1 |

## Breakdown by Target Behavior

| Group | N | Hit | Flare | LostTrack | G-Lim | OnTgt | SeekerRate | Avg TgtTrk | Avg TermTrk | Avg FlareLk | Med CPA m |
| --- | ---: | ---: | ---: | ---: | ---: | ---: | ---: | ---: | ---: | ---: | ---: |
| straight | 576 | 337 (58.5%) | 130 (22.6%) | 109 (18.9%) | 0 | 0 | 0 | 58.5% | 44.4% | 17.4% | 8.6 |
| turn_away | 576 | 213 (37.0%) | 121 (21.0%) | 100 (17.4%) | 138 | 0 | 4 | 63.9% | 47.5% | 17.0% | 124.6 |
| turn_toward | 576 | 128 (22.2%) | 192 (33.3%) | 95 (16.5%) | 149 | 10 | 2 | 60.3% | 41.2% | 20.2% | 143.0 |
| roll_pitch | 576 | 176 (30.6%) | 142 (24.7%) | 116 (20.1%) | 91 | 17 | 34 | 62.6% | 43.4% | 19.8% | 16.7 |

## Breakdown by DIRCM Pod (synthetic)

| Group | N | Hit | Flare | LostTrack | G-Lim | OnTgt | SeekerRate | Avg TgtTrk | Avg TermTrk | Avg FlareLk | Med CPA m |
| --- | ---: | ---: | ---: | ---: | ---: | ---: | ---: | ---: | ---: | ---: | ---: |
| off | 1152 | 450 (39.1%) | 325 (28.2%) | 147 (12.8%) | 202 | 21 | 7 | 66.2% | 47.1% | 21.6% | 19.5 |
| on | 1152 | 404 (35.1%) | 260 (22.6%) | 273 (23.7%) | 176 | 6 | 33 | 56.5% | 41.2% | 15.6% | 33.5 |

## Leave-One-Out Flip Counts (`All - 1` vs `All`)

| Removed Capability | Hit→Miss | Miss→Hit | Net ΔHit | Flare flips (non-flare→Flare / Flare→non-flare) |
| --- | ---: | ---: | ---: | --- |
| `LocalBg` | 10 | 3 | -7 | +12 / -3 |
| `Agc` | 3 | 2 | -1 | +4 / -6 |
| `Ncc` | 4 | 1 | -3 | +3 / -3 |
| `MultiBlob` | 6 | 0 | -6 | +3 / -7 |
| `OptTgo` | 4 | 1 | -3 | +4 / -7 |
| `InsCoast` | 13 | 2 | -11 | +4 / -9 |
| `DualBand` | 6 | 2 | -4 | +8 / -6 |
