# IIR Viewer Ablation Discrepancy Diagnosis (`loo_and_single`)

Status: current

This report diagnoses the discrepancies raised in the 2026-12-24 review of the `loo_and_single` Gen 4 IIR ablation (`tools/iir-viewer/ablation_loo_single.csv`, 2,304 runs = 16 capability masks × 144 scenarios, summarized in `tools/iir-viewer/ABLATION_LOO_SINGLE_SUMMARY.md`). It attributes each finding to its owning layer (`iir-viewer` harness/assets/classifier, `SimCore` physics/IIR/lethality, or YAML config/calibration) with exact file paths, line numbers, and measured evidence. No simulation physics or config files were changed during this diagnosis.

## Summary of root causes by layer

| Review discrepancy | Primary owning layer | Root cause |
| --- | --- | --- |
| `DualBand` nets `-2` solo / `+0` LOO; `All` still flare-seduced 33/144 | `iir-viewer` fixture + `SimCore` rule + `SimCore` RNG coupling | Viewer synthetic flare MWIR/SWIR ratio (`~10.46`) sits far above the one-sided lower-bound gate (`R >= min(1.5, Rref/1.5)`), so `DualBand` cannot reject it by ratio. Dry-MIL `PlumeSwirMilWsr = 2777.0` vs AB `743.0` (MWIR/SWIR `~0.012` raw / `~0.264` blended) overlaps MTV flares. Extra `if (dualBand)` RNG draws shift `noise0/noise1` even on `flare_mode=none`, causing `Hit`/`Miss_G_Limited` flips. |
| `Ncc` and `MultiBlob` only `+2` LOO; `interval` flares seduce `55.3%` | `iir-viewer` schedule + `SimCore` resolved threshold | **Stale assumption in review:** `ablation_loo_single.csv` was generated **71 minutes after** the multi-segment F-16A skin/plume/wing update (`2026-12-24 16:22:05` vs `15:11:08`). Weak `Ncc` lift comes from `interval` flares firing every `0.5 s` from tick 0 while the target is unresolved (`rPx < 0.75`), before `Ncc` can engage, plus continuous template adaptation (`alpha = 0.20`). |
| `Agc` nets `-2` solo / `+1` LOO | `SimCore` rasterizer noise model | When peak flux exceeds `eSat = 1.0e-3 W/m²`, `Agc` scales **every** pixel in both bands by `clamp(0.80 * eSat / peak, 0.02, 1.0)` while read noise (`NEI`) stays fixed in the post-AGC domain, lowering skin SNR by `agcGain`. Inside `All`, `AB=on` drops `36 → 33` hits with `Agc` on, while `AB=off` gains `22 → 24` hits (`-3` flares). |
| `side` collapses to `19.0%` (`1,298 m` med CPA); `front` beats `rear` | `iir-viewer` DIRCM fixture + `iir-viewer` classifier | Truth-cued stationary DIRCM pod at `(1200, 30, 5000)` doubles `side` `LostTrack` (`109 → 224`) and multiplies `SeekerRate` **11×** (`3 → 33`), driving `dircm=on` median CPA from `315.8 m` to `1,712.0 m`. Separately, hardcoded `24 g / 20 g` classifier cutoffs misclassify `Miss_OnTarget` runs whose median CPA lateral load is `18.0 g` (max `19.7 g`) and peak lateral load is `22.1 g` (max `23.8 g`) at `540.6 m/s`, with `0/120` fin-saturated. |
| 30 `front + bursts` near-misses (`3.36–11.8 m`, `fuze_triggered = 0`) | `SimCore` swept fragment belt + late flare twitch | There are **32** near-misses `<= 12.0 m` with `fuze_triggered = 0` (`30 Miss_OnTarget` + `2 Miss_G_Limited`), **all** in `front + bursts` (`3.36–4.51 m`, median `3.76 m`), **all** on masks without `LocalBg` (`0, 2, 8, 16, 32, 64`). At `v_rel = 1,530.3 m/s` closure and `V_frag = 1,800 m/s`, the `0.7 rad` (`40.11°`) swept fragment belt spans `[9.52°, 89.74°]` — only **`0.26°` margin** to perpendicular CPA (`90°`). A `17.6 g` endgame pull (median `cpa_lat_g`, vs `9.3 g` for `front+bursts` hits) recovering from `600 m` flare bursts pushes the target past `89.74°`, causing `TerminalLethality` to return `fuzeTriggered = false`. |

## Dual-band spectral gate (`DualBand`)

`DualBandSpectralGate` yields `-2` solo (`43 → 41` hits) and `+0` LOO (`57 → 57` hits, `3` Hit→Miss and `3` Miss→Hit) because of three interacting mechanics across `iir-viewer` and `SimCore`:

1. **Viewer flare ratio cannot trigger the lower-bound gate.** `tools/iir-viewer/ViewerAssets.cs:57-59` defines the viewer-owned synthetic `SpectralFlareYaml` fixture with `swir_peak_wsr: 65.0`, `mwir_cont_peak_wsr: 80.0`, and `mwir_plume_peak_wsr: 600.0`. Its raw MWIR/SWIR ratio is `(80 + 600) / 65 = 10.46`. In `SimCore/CpuIirRasterizer.cs:1509-1510, 1531-1546`, `SpectralCompatible` implements the one-sided lower bound documented in [IIR_DUAL_BAND_SPECTRAL_GATE.md](../design/IIR_DUAL_BAND_SPECTRAL_GATE.md):
   `R >= min(TwoColorRatioThreshold, Rref / TemplateAdaptMaxBrightnessRatio)`, where `TwoColorRatioThreshold = 1.5` (`configs/ordnance/r74m2.yaml:108`) and `TemplateAdaptMaxBrightnessRatio = 1.5` (`SimCore/CpuIirRasterizer.cs:48`). Because there is no upper bound, a flare whose MWIR/SWIR ratio is `>= 1.5` passes the gate unconditionally.
2. **Dry-MIL SWIR inversion forces a low-ratio overlap.** `calibration/f16a_supersonic/generated/f16a_supersonic.yaml:508-524` does not override plume band intensities, so it inherits `default_aircraft` from `SimCore/ThermalSignatureModel.cs:211-216`: `PlumeMwirPlumeMilWsr = 28.6 W/sr`, `PlumeMwirContMilWsr = 5.7 W/sr`, `PlumeSwirMilWsr = 2777.0 W/sr` vs AB `6371.0`, `2857.0`, and `743.0 W/sr`. That drives dry-MIL targets down to `Rref ≈ 0.264` (overlapping the `0.45–0.65` MTV band), which is why the symmetric upper bound was previously removed.
3. **AB-split and RNG coupling explain the `3` Hit→Miss flips.** In `ablation_loo_single.csv`:
   - LOO `AB=off`: `All (127)` gets `Hit=24, Flare=24, Lost=20` vs `All - DualBand (63)` `Hit=21, Flare=28, Lost=16` (`+3` hits, `-4` flares, `+4` `LostTrack`).
   - LOO `AB=on`: `All (127)` gets `Hit=33, Flare=9, Lost=4` vs `All - DualBand (63)` `Hit=36, Flare=9, Lost=3` (`-3` hits, `0` flare change).
   - All three LOO `Hit → Miss` flips occur on `('side', 'on', 'none'|'bursts', 'turn_away')`: `All` ends `Miss_G_Limited` (`12.11–15.67 m`) while `All - DualBand` hits (`6.08–8.23 m`), including one run with **`flare_mode = none`**. In `SimCore/CpuIirRasterizer.cs:436-455`, enabling `dualBand` runs an extra `4,096`-pixel loop calling `NextStandardNormal(ref noise0, ref noise1)` on the shared RNG state `(noise0, noise1)`, perturbing the main-band noise realization on subsequent frames even when no flares exist.

## `Ncc`, `MultiBlob`, and target geometry

The review's hypothesis that `ablation_loo_single.csv` ran against the legacy single `r = 1.0 m` plume disk and `12 m²` skin disk is refuted by file timestamps and config inspection:

- `SimCore/ThermalSignatureModel.cs`: modified `2026-12-24 15:11:03` (implements multi-segment skin/plume and lateral wings at lines `595-627`, `710-766`).
- `calibration/f16a_supersonic/generated/f16a_supersonic.yaml:516-524`: modified `2026-12-24 15:11:08` (`skin_planform_area_m2: 43`, `skin_frontal_area_m2: 3.8`, `skin_side_area_m2: 17.5`, `skin_segment_count: 5`, `plume_segment_count: 5`, `plume_taper_ratio: 0.35`, `plume_falloff_exponent: 1.5`, `wing_span_m: 9.144`, `wing_area_m2: 27.87`).
- `tools/iir-viewer/ablation_loo_single.csv`: generated `2026-12-24 16:22:05` (**71 minutes later**).

The remaining weak lift (`+2` LOO each for `Ncc` and `MultiBlob`, `55.3%` flare seduction for `interval`) aligns with two code-level facts:

- **Pre-emptive `interval` flares act while the target is unresolved.** `tools/iir-viewer/IirWorldSim.cs:71, 738-741` launches `ConstantInterval` flares at tick 0 every `0.5 s` (up to `20` rounds, `30 m/s` V-ejection) regardless of range or lock state. `SimCore/CpuIirRasterizer.cs:2011` marks blobs unresolved when `rPx < 0.75`, so `Ncc` cannot discriminate geometry during midcourse seduction.
- **Continuous template adaptation.** Once resolved, `SimCore/CpuIirRasterizer.cs:881-899` updates the `9×9` NCC template with `alpha = 0.20` (`configs/ordnance/r74m2.yaml:118`) on any frame meeting `ncc > 0.80` (`TemplateAdaptMinNcc`, line `46`), `satFraction < 0.10` (`TemplateAdaptMaxSaturation`, line `47`), and `!BrightnessJump(select.Magnitude, state.LastFluxMagnitude)` (line `1619`).

## AGC gain attenuation (`Agc`)

`AgcIntegrationControl` nets `-2` solo (`43 → 41` hits) and `+1` when removed from `All` (`57 → 58` hits). In `SimCore/CpuIirRasterizer.cs:400-420`, whenever `peak > eSat` (`saturation_irradiance_wm2: 1.0e-3` at `configs/ordnance/r74m2.yaml:116`), the rasterizer computes:

```csharp
agcGain = Math.Clamp(eSat * spec.AgcHeadroomRatio / peak, AgcMinimumGainLin, 1.0);
```

with `agc_headroom_ratio: 0.80` (`configs/ordnance/r74m2.yaml:121`) and `AgcMinimumGainLin = 0.02` (`SimCore/CpuIirRasterizer.cs:49`). It multiplies both `_radBuf[i]` and `_spectralBuf[i]` by `agcGain` while leaving read noise (`NoiseEquivalentIrradianceWm2`) fixed in the post-AGC output domain (lines `417-420`, `440-443`). Bright plumes, flares, or DIRCM therefore depress airframe skin read-noise SNR by `agcGain`.

In `ablation_loo_single.csv`, the LOO split shows the exact tradeoff:
- `AB=on`: `All (127)` gets `Hit=33, Flare=9, Lost=4` vs `All - Agc (125)` `Hit=36, Flare=10, Lost=4` (`-3` hits with AGC on).
- `AB=off`: `All (127)` gets `Hit=24, Flare=24, Lost=20` vs `All - Agc (125)` `Hit=22, Flare=27, Lost=18` (`+2` hits, `-3` flares with AGC on).
- `dircm=off`: `All (127)` `Hit=28` vs `-Agc (125)` `Hit=29`; `dircm=on`: `All (127)` `Hit=29, Flare=15, Lost=12` vs `-Agc (125)` `Hit=29, Flare=19, Lost=9`.

## `side` aspect collapse and `Miss_OnTarget` classifier

Both `side` aspect collapse (`19.0%` Hit, `1,297.8 m` median CPA) and `Miss_OnTarget` (`120` rows) are dominated by `tools/iir-viewer/IirWorldSim.cs` harness choices:

1. **Synthetic truth-cued DIRCM pod heavily skews `side`.** `tools/iir-viewer/IirWorldSim.cs:448` places a stationary pod at `(1200, 30, 5000)`. Lines `964-976` cue it on the missile's own `seeker.Phase == IrSeekerPhase.Locked && diag.Tone` state and clear it only after 3 `diag.InertialCoasting` frames. Across `ablation_loo_single.csv`:

| Aspect | `dircm` | `N` | `Hit` | `Flare` | `LostTrack` | `G-Lim` | `OnTgt` | `SeekerRate` | Med CPA (m) |
| --- | --- | ---: | ---: | ---: | ---: | ---: | ---: | ---: | ---: |
| `rear` | `off` | 384 | 147 (38.3%) | 109 | 31 | 82 | 12 | 3 | 18.1 |
| `rear` | `on` | 384 | 152 (39.6%) | 104 | 36 | 88 | 2 | 2 | 16.1 |
| `front` | `off` | 384 | 180 (46.9%) | 122 | 18 | 50 | 12 | 2 | 15.1 |
| `front` | `on` | 384 | 172 (44.8%) | 118 | 20 | 56 | 18 | 0 | 14.8 |
| `side` | `off` | 384 | 96 (25.0%) | 103 | 109 | 18 | 55 | 3 | 315.8 |
| `side` | `on` | 384 | 50 (13.0%) | 46 | 224 | 10 | 21 | 33 | 1,712.0 |

   `rear` and `front` barely move under `dircm=on`, whereas `side` doubles `LostTrack` (`109 → 224`), multiplies `SeekerRate` **11×** (`3 → 33`), and pushes median CPA from `315.8 m` to `1,712.0 m`.

2. **Hardcoded `24 g / 20 g` classifier cutoffs mislabel aero-limited misses as `Miss_OnTarget`.** `tools/iir-viewer/IirWorldSim.cs:96-97` sets `MissileGLimitNearG = 24.0` and `MissileGLimitCpaG = 20.0`, and line `1263` flags `Miss_G_Limited` only when `_cpaPeakMissileLateralGLoad >= 24.0 || _cpaMissileLateralGLoad >= 20.0 || _cpaEverFinSaturated`. Across all `120` `Miss_OnTarget` rows in `ablation_loo_single.csv`:
   - `cpa_fin_saturated == 0` for `120 / 120`.
   - `cpa_missile_lateral_g_load`: min `4.8 g`, median `18.0 g`, max `19.7 g` (`87/120` are `>= 15 g`; `63/120` are `>= 18 g`).
   - `max_missile_lateral_g_load`: min `5.2 g`, median `22.1 g`, max `23.8 g` (`108/120` are `>= 15 g`; `98/120` are `>= 18 g`).
   - Median CPA missile speed is `540.6 m/s` (`539.4 m/s` on `side`).
   - Breakdown: `76` `side`, `30` `front`, `14` `rear`; `84` `turn_toward`, `21` `roll_pitch`, `15` `straight`.

   Also note `IirWorldSim.cs:1256-1292` now contains `Miss_DircmSaturation` and `Miss_LowEnergy` outcomes that are absent from `ablation_loo_single.csv`, indicating the harness classifier was edited after the CSV was captured or before re-running.

## Head-on `front + bursts` near-misses (`fuze_triggered = 0`)

Filtering `ablation_loo_single.csv` for `min_range_m <= 12.0` and `fuze_triggered == 0` yields **32** rows (`30 Miss_OnTarget` + `2 Miss_G_Limited`), not 30:

- **100% are `front + bursts`** (`16 straight`, `16 turn_toward`; `9 AB=off`, `23 AB=on`).
- **100% are on masks without `LocalBackgroundFilter`** (`0`: 5, `2`: 7, `8`: 4, `16`: 6, `32`: 4, `64`: 6). Zero occur on `All (127)` or any LOO mask.
- **Miss range:** `3.36–4.51 m` (median `3.76 m`), well inside `ProximityRadiusM = 12.0 m` (`tools/iir-viewer/IirWorldSim.cs:64`).
- **Closure and endgame dynamics:** median missile speed at CPA is `1,049.5 m/s` (`1,047.6–1,051.0 m/s`) plus target speed `~480.8 m/s` (`1.5 × 320.55 m/s`, `IirWorldSim.cs:61-62`) = **`1,530.3 m/s` closure**. Every row has `flare_lock_fraction` in `[0.035, 0.070]` and `terminal_target_track_fraction` in `[0.650, 0.672]`, showing brief late lock onto the `600 m` burst (`IirWorldSim.cs:68, 741`).
- **Comparison against `front + bursts` hits (`N = 160`):** hits have median `min_range_m = 8.63 m`, median `cpa_lat_g = 9.3 g`, median `gimbal = 2.5°`; near-misses have median `min_range_m = 3.76 m`, median **`cpa_lat_g = 17.6 g`**, median `gimbal = 2.4°`.

Both mechanisms in the review combine in `SimCore/TerminalLethality.cs:47, 159-166` with the warhead set in `tools/iir-viewer/IirWorldSim.cs:466` (`new WarheadParameters(0.2, 12.0, 0.7, 5.0, 100.0, 2.0)`):

- `DefaultFragEjectionVelocityMps = 1800.0 m/s` (`SimCore/TerminalLethality.cs:47`).
- At `v_rel_forward = 1,530.3 m/s`, the swept belt tilt is `atan2(1530.3, 1800.0) = 0.7046 rad (40.37°)`, placing `beltAxisAngle = 90° - 40.37° = 49.63°`.
- With `FragConeHalfAngleRad = 0.7 rad (40.11°)`, the accepted belt spans **`[9.52°, 89.74°]`** from `weaponForwardWorld`.
- Because an interior CPA vector is perpendicular to `relVel` (`~90°` from `fwd` in straight flight), it sits only **`0.26°` inside the rear belt edge**. When a late `600 m` flare burst induces a **`17.6 g`** recovery pull right at CPA, the missile's body nose angles away from `relVel`, pushing `angle > 89.74°` so `radialOffset > warhead.FragConeHalfAngleRad` and `TerminalLethality.cs:163-166` returns `fuzeTriggered = false` directly even at `3.36 m`.

## Recommended follow-up actions

1. **Decouple dual-band RNG state (`SimCore/CpuIirRasterizer.cs:436-455`).** Use an independent derived RNG stream for `_spectralBuf` so toggling `DualBandSpectralGate` cannot alter main-band noise draws on `flare_mode=none` counterfactuals.
2. **Audit viewer flare spectral ratio (`tools/iir-viewer/ViewerAssets.cs:57-59`).** Confirm whether a viewer fixture ratio of `10.46` (vs realistic MTV `~0.45–0.65`) is intentional; otherwise add a matched MTV fixture so `DualBandSpectralGate` is actually tested against its target threat class.
3. **Evaluate `r74m2.yaml` `agc_headroom_ratio` and `saturation_irradiance_wm2` (`configs/ordnance/r74m2.yaml:116, 121`).** Measure how often `agcGain < 1.0` activates during `AB=on` vs `AB=off` and whether skin-segment SNR collapses under `NEI` fixed in the post-AGC domain.
4. **Update the ablation classifier and re-run after current geometry/classifier changes (`tools/iir-viewer/IirWorldSim.cs:96-97, 1256-1292`).** Replace fixed `24 g / 20 g` G-limit thresholds with speed/altitude-aware aero-limit detection (or report `cpa_lat_g` vs actual `alpha_max`/`C_L` limit) and regenerate `ablation_loo_single.csv` so it reflects the current `Miss_DircmSaturation` and `Miss_LowEnergy` outcomes.
5. **Review `TerminalLethality` swept-belt geometry (`SimCore/TerminalLethality.cs:159-166`).** Verify whether `0.26°` rear margin to perpendicular CPA at `1,530 m/s` closure is physically intended for the `R-74M2` class (`DefaultFragEjectionVelocityMps = 1,800 m/s`, `FragConeHalfAngleRad = 0.7 rad`) or whether head-on proximity fuzing needs a wider/tilted belt or forward-lead trigger.
