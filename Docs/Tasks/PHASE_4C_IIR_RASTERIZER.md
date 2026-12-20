---
title: "Phase 4C — Gen 4 Deterministic CPU 64x64 IIirRasterizer, Composable IIR Capabilities, & Live ImuIns Coast"
status: current
last_verified: "2026-12-20"
sources:
  - "Docs/design/PHASE_4_EOIR_ARCHITECTURE.md"
  - "Docs/Reports/EOIR_GUARDRAILS.md"
  - "Docs/Reports/EOIR_SPECIF_02.md"
  - "Docs/CONTRACTS.md"
  - "Docs/ORDNANCE_SCHEMA.md"
---

# Phase 4C — Gen 4 Deterministic CPU 64×64 `IIirRasterizer`, Composable IIR Capabilities, & Live `ImuIns` Coast

Status: current

## Objective and scope

Implement Slice 4C of Phase 4 on top of verified Phase 4B (`main@0a95954`): a blind, strictly portable deterministic, zero-allocation `64×64` CPU imaging infrared (IIR) rasterizer and tracker (`IrSeekerKind.Gen4Iir`), composable IIR processing flags (`IirCapabilityFlags`), live `ImuIns` terminal coast + active gimbal slaving under DIRCM saturation or correlation loss, and late-terminal optical expansion $\hat{t}_{\text{go}} \approx \theta / \dot{\theta}$ via `ClosingSpeedSource.InsOrOpticalExpansion`.

Defer Slice 4D (IRST, UV-C/IR MAWS, LWR, 4-state `BearingTrack`, Fast CI, OOSM, and tactical datalinks) to its own slice.

## Non-negotiable architectural invariants

1. **Strict blindness (zero identity leakage):** `IIirRasterizer` and the Gen 4 IIR tracker consume only Phase 4A/4B blind `RadiantPrimitive` spans, `OpticalEnvironment`, and causal `DircmBeam` spans via `DircmKernel.EvaluateReceiverLink`. Zero `EntityHandle`, `EntityKind`, `IsFlare`, `FlareKind`, `AfterburnerOn`, or `Faction` fields may enter the rasterizer or tracker.
2. **Portable determinism (no architecture-dependent SIMD drift):** Keep the `64×64` rasterizer and tracker in pure portable C# (no x64-only AVX2/FMA intrinsics that diverge across CPU architectures). Two twin runs must produce bit-identical `ComputeStateHash` and frame digests. Capture performance algorithmically (1 optical path query per in-FOV entity, coarse background grid, fast xorshift/CLT noise, stride-4 subsampled Quickselect MAD, `ulong[64]` bitmask CCL, NCC only at CCL blob centroids).
3. **Zero hot-path allocations:** `0 B` / `0 Gen-0` per warmed tick for both standalone `IIirRasterizer` / `IrSeekerKernel` evaluation and full multi-body `SimWorld` ticks. All `64×64` scratch buffers (`radBuf`, `zBuf`, `blurScratch`, `residualBuf`) must be caller-supplied or preallocated on `SimWorld` — never allocated per tick.
4. **Finite-only masked fields & frames:** Use `0.0` (never `NaN`/`Infinity`) for masked/unavailable outputs, World ENU / Body FRD coordinates, and `HorizonModel.OpticalGeometric` (`6,371,000 m`).
5. **Backward compatibility:** Preserve legacy Gen 1–3 `.simdef` byte identity and keep `configs/` `config-set-hash=0x0e611e8b752f5590` unchanged.

## Composable IIR capabilities (`IirCapabilityFlags`)

Do not assume every imaging IR seeker runs every Gen 4 technique. Extend `SimCore/IrSeeker.cs` with `IrSeekerKind.Gen4Iir = 4`, `IrSeekerMode.ImagingFpa = 6`, and an additive `[Flags] public enum IirCapabilityFlags : ushort`:

| Flag | Bit | Behavior when enabled | Behavior when disabled (simpler seekers / counterfactuals) |
| --- | --- | --- | --- |
| `None` | `0` | Bare staring FPA with global MAD, hard `E_sat` clip, centroid tracking, immediate `Lost` on break-lock | — |
| `LocalBackgroundFilter` | `1 << 0` | Separable `9×9` local box-mean subtraction (`residual = frame - boxMean9x9`) before MAD thresholding | Global `median + k_sig * MAD` on raw `radBuf` (vulnerable to horizon/cloud-edge steps) |
| `AgcIntegrationControl` | `1 << 1` | Frame-level AGC integration-time compression when peak flux exceeds `E_sat` (prevents full-frame clip while raising effective read noise relative to dim airframe) | Hard `E_sat` clamp only |
| `SilhouetteNcc` | `1 << 2` | Resolved-regime (`d >= 3.5 px`) `9×9` NCC evaluated at CCL centroids + clean-frame EMA template adaptation (`alpha = 0.20` strictly when `NCC > 0.80`, saturation `< 0.10`, and no brightness jump) | Centroid/area tracking only (early contrast seekers, e.g., AGM-65D class) |
| `MultiBlobPersistence` | `1 << 3` | Lightweight fixed 8-slot `IirBlobTrack` (`u, v, du, dv, area, flux, age`) for point-regime (`d < 3.5 px`) kinematic association and flare merge/split rejection | Single-target greedy gate association |
| `OpticalExpansionTgo` | `1 << 4` | Late-terminal apparent angular expansion $\hat{t}_{\text{go}} \approx \theta / \dot{\theta}$ when resolved (`d >= 4.0 px` and closing), publishing `ClosingSpeedSource.InsOrOpticalExpansion` | Publishes `ClosingSpeedSource.NominalConstant` |
| `InsTerminalCoast` | `1 << 5` | Live `ImuIns` inertial coast + active gimbal slaving on `> 60%` pixel saturation or `NCC < 0.65` (requires `DigitalHybridGnc` + active `NavSensorMask.ImuIns`) | Falls back to immediate `Lost` (or rate-memory if configured); rejected/inactive when `ImuIns` is absent or jammed |
| `DualBandSpectralGate` | `1 << 6` | Optional `MWIR/SWIR` (or `MWIR/LWIR`) spectral pre-gate on candidate blobs | Single-band MWIR FPA only |

Provide named static presets on `IirCapabilityFlags` (or `IrSeekerSpec`):
- **Early IIR contrast (AGM-65D class):** `LocalBackgroundFilter | AgcIntegrationControl`
- **Modern WVR IIR (AIM-9X / ASRAAM class, `Gen4Iir` default):** `LocalBackgroundFilter | AgcIntegrationControl | SilhouetteNcc | OpticalExpansionTgo | InsTerminalCoast`
- **Advanced multi-blob / dual-band IIR (Python-5 / IRIS-T class):** all flags enabled (`LocalBackgroundFilter | AgcIntegrationControl | SilhouetteNcc | MultiBlobPersistence | OpticalExpansionTgo | InsTerminalCoast | DualBandSpectralGate`)

Disabled flags must genuinely skip their processing stages so simpler seekers cost less CPU and counterfactual tests verify each mechanism.

## Six-stage `64×64` `IIirRasterizer` pipeline

Define `IIirRasterizer` and its default CPU implementation `CpuIirRasterizer` (64×64 `float` buffers, realistic default `3.5°` FOV = `0.0610865 rad` full / `0.030543 rad` half-angle, `IFOV = 0.954 mrad/px`).

1. **Stage 1 — Coarse background fill:** Sample `OpticalPathIntegrator` background radiance (`L_bg` + foreground `L_path`) on a coarse `4×4` or `8×8` angular grid (16–64 rays max, never 4,096 per-pixel raycasts) and bilinearly upsample across the `64×64` `radBuf`. Reset `zBuf` to `+float.MaxValue`.
2. **Stage 2 — Opaque solid projection (`r_px < 0.75` splat vs. scanline):** Perform **1 `OpticalPathIntegrator` query per in-FOV entity** (primitives belonging to the same physical cluster/range share $\tau_R$ within `< 0.1%`, or group by entity/cluster position in `BuildRadiantScene`). Sort opaque solids deterministically by `(rangeM, primitiveIndex)` front-to-back. Project each solid onto the `64×64` FPA:
   - Unresolved (`r_px < 0.75`): energy-conserving `2×2` bilinear splat (preserving 100% flux, zero sub-pixel popping).
   - Resolved (`r_px >= 0.75`): deterministic top-left-rule scanline disk/ellipsoid rasterization with `zBuf` occlusion and signed contrast against background.
3. **Stage 3 — Additive plumes & flares:** Rasterize non-opaque primitives (`!IsOpaqueSolid`, e.g., exhaust plumes and flares) additively without writing `zBuf` (tested against `zBuf` so plumes/flares behind an opaque airframe stay occluded).
4. **Stage 4 — Causal DIRCM & solar radial veiling glare:** Evaluate active `DircmBeam`s strictly via `DircmKernel.EvaluateReceiverLink` (never pre-baked `OnDomeIrradianceWm2`). For in-band laser DIRCM or unoccluded sun inside the dome cone, stamp a physical **CMOS ROIC radial veiling-glare halo** $\propto (1 + r^2 / r_0^2)^{-\alpha}$ around the source pixel coordinate (replacing CCD `0.65^k` vertical column bloom).
5. **Stage 5 — Optical PSF, BLIP/read noise, AGC & saturation:**
   - Apply separable `3×3` `[0.25, 0.5, 0.25]` diffraction PSF blur.
   - Add deterministic Gaussian BLIP + read noise ($\sigma = \sqrt{\text{NEI}_{\text{read}}^2 + c_{\text{blip}} E}$) using a fast deterministic PRNG (xoshiro/splitmix + 3-uniform CLT, never 4,096 scalar `Log`/`Sqrt`/`Cos`). Calibrate `NEI_read` and `MwirBlipNoiseCoefficientWm2` directly for the `64×64` $\Omega_{\text{IFOV}}$ so `Gen4Iir` acquires `DefaultAircraft` at **15–25 km AB tail** and **8–15 km MIL**.
   - If `AgcIntegrationControl` is set and peak flux exceeds `E_sat`, compute frame AGC attenuation factor (raising effective read noise relative to dim skin) before clamping at `E_sat`. Track `SaturatedPixelFraction`.
6. **Stage 6 — Background suppression, bitmask CCL, point/resolved tracking & `ImuIns` coast:**
   - If `LocalBackgroundFilter` is set, subtract a separable `9×9` local box mean (`residual = frame - boxMean9x9`); otherwise threshold raw `radBuf`.
   - Compute threshold via stride-4 subsampled Quickselect (`16×16 = 256` pixels) for `median + k_sig * MAD` (preserving signed positive/negative contrast).
   - Threshold into a `ulong[64]` bitmask (512 B) and run 16-blob connected-component labeling (CCL) scanning set bits via `BitOperations.TrailingZeroCount`, recording `(u, v, areaPx, diameterPx, peakFlux, totalFlux, compactness)` per blob.
   - **Point regime (`diameterPx < 3.5`):** Do **not** rely on shape NCC (two PSF dots score `NCC ~ 0.95`). Associate via kinematic gate (and 8-slot `IirBlobTrack` persistence when `MultiBlobPersistence` is set, rejecting sudden decelerating flare splits) + optional `DualBandSpectralGate`.
   - **Resolved regime (`diameterPx >= 3.5`):** When `SilhouetteNcc` is set, evaluate `9×9` NCC **only** at the 1–16 CCL blob centroids inside the kinematic gate (+ INS predicted center). Slowly adapt the `9×9` reference template via EMA (`alpha = 0.20`) strictly on clean frames (`NCC > 0.80`, `SaturatedPixelFraction < 0.10`, no brightness jump) so close-range scale growth (`1.5 km -> 0.3 km`) does not self-trigger false coasts.
   - **Live `ImuIns` coast & optical $\hat{t}_{\text{go}}$:** When `InsTerminalCoast` is enabled and `DigitalHybridGnc` + active `NavSensorMask.ImuIns` are present, `SaturatedPixelFraction > 0.60` (DIRCM) or `NCC < 0.65` (overlapping flares/cloud) triggers immediate inertial coast + active gimbal slaving toward the INS-predicted LOS, reacquiring automatically once clear. When `OpticalExpansionTgo` is enabled and `diameterPx >= 4.0` with positive expansion rate $\dot{\theta} > 0$, estimate $\hat{t}_{\text{go}} = \theta / \dot{\theta}$ (clamped to valid bounds) and emit `ClosingSpeedSource.InsOrOpticalExpansion`.

## `SimWorld` cadence, schema & persistence

- **Staggered update cadence:** Run `Gen4Iir` rasterization at configurable `30–60 Hz` (default `30 Hz` = every 4th `120 Hz` physics tick, staggered by `missileSlotIndex & 3`), holding/propagating the published `OrdnanceTrackEstimate` smoothly between FPA frames without re-rasterizing on skipped ticks.
- **Persistence (optional section 27):** Persist `Gen4Iir` parameters (`IirCapabilityFlags`, `FpaUpdateHz`, `SaturationIrradianceWm2`, `NccBreakThreshold`, `NccAdaptAlpha`, `VeilingGlareRadiusPx`, `VeilingGlareExponent`, `AgcHeadroomRatio`) in optional role-local binary section 27 on ordnance packs, emitted **only** when `Kind == IrSeekerKind.Gen4Iir` or non-default IIR fields are authored. Legacy Gen 1–3 packs remain byte-identical.
- **State, snapshot, hash & invariants:** Include all mutable Gen 4 IIR state (9×9 template, 8-slot blob tracks, saturation fraction, last NCC, INS coast state, optical $\hat{t}_{\text{go}}$ filter, frame cadence phase, PRNG state) in `CopyMultiBodyTo`, `CloneForScratch`, `CaptureSnapshot`/`TryRestoreSnapshot`, `ComputeStateHash`, and `#if SIM_INVARIANTS`.

## Exit gates and required tests

1. **Determinism & allocation:** Bit-identical frame SHA-256 and `ComputeStateHash` across twin runs; `0 B` / `0 Gen-0` over 1,000 warmed ticks in both standalone `CpuIirRasterizer` and multi-body `SimWorld` (with active DIRCM + flares).
2. **`64×64` BLIP range calibration:** `Gen4Iir` acquires `DefaultAircraft` at **15–25 km AB tail** and **8–15 km MIL**.
3. **Horizon & cloud-edge filter counterfactual:** Target near a high-contrast sky/ground horizon or sunlit cloud edge tracks cleanly with `LocalBackgroundFilter` enabled and degrades/fails cleanly when `LocalBackgroundFilter` is disabled.
4. **Flare rejection & overlap:**
   - Separated flare salvo (`> 5 px` separation) yields `<= 5%` capture rate.
   - 4 spectral flares overlapping a resolved silhouette during a `6 G` maneuver drive `NCC < 0.65`, trigger live `ImuIns` coast + gimbal slaving, and show nonzero break-lock when `InsTerminalCoast` is disabled.
   - Clean-frame EMA template adaptation tracks a closing target smoothly from `3 km -> 0.3 km` without self-tripping `NCC < 0.65`.
5. **DIRCM radial veiling glare, AGC & `ImuIns` coast:**
   - Causal in-band laser DIRCM (`EvaluateReceiverLink`) creates radial veiling glare (`> 60%` saturation), triggers live `ImuIns` coast + active gimbal slaving within `0.3 s`, and reacquires once the beam clears; off-axis/occluded laser has zero effect.
   - AGC counterfactual: bright off-axis flare/laser with `AgcIntegrationControl` enabled reduces effective SNR on a dim target without full-frame saturation clip.
   - `ImuIns` jammed/absent counterfactual: when `NavSensorMask.ImuIns` is jammed or missing, `InsTerminalCoast` cannot coast inertially and drops lock.
6. **Optical expansion $\hat{t}_{\text{go}}$:** Resolved closing target (`d >= 4 px`) publishes `ClosingSpeedSource.InsOrOpticalExpansion` with finite, accurate $\hat{t}_{\text{go}} \approx \theta / \dot{\theta}$; disabling `OpticalExpansionTgo` falls back to `NominalConstant`.
7. **Closed-loop `SimWorld` intercepts & persistence:** Headless Gen 4 IIR guided intercept vs. flaring target (`DispenseFlare`), `Clone`/`Snapshot`/`ComputeStateHash` parity mid-engagement, section-27 YAML/binary round-trip + malformed-input rejection, and legacy `configs/` `config-set-hash=0x0e611e8b752f5590` unchanged.
8. **Verification & independent review:** `Docs/CONTRACTS.md` and `Docs/ORDNANCE_SCHEMA.md` updated in the same commit as code; `dotnet format --verify-no-changes`, Release build (0 warnings/errors), Release + `SimInvariants=true` runners, `verify-configs configs/`, and independent Moldarium review approved with zero open findings.
