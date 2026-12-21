---
title: "Phase 4 EO/IR seekers, CPU IIR and multi-sensor fusion architecture"
status: design-note
last_verified: "2026-12-19"
sources:
  - "../ROADMAP.md"
  - "../CONTRACTS.md"
  - "../CONVENTIONS.md"
  - "../Reports/EOIR_GUARDRAILS.md"
  - "../Reports/EOIR_SPECIF_01.md"
  - "../Reports/EOIR_SPECIF_02.md"
  - "../Reports/EOIR_SPECIF_03.md"
---

# Phase 4 — EO/IR Seekers, CPU IIR & Multi-Sensor Fusion Architecture

This document is the compact implementation synthesis for Phase 4 of [ROADMAP.md](../ROADMAP.md). It reconciles all four deep reference briefs against Skydwell's live `SimCore` contracts, coordinate frames, and zero-allocation determinism rules.

## Reference briefs

Read the detailed physics, equations, era tables, and adversarial acceptance tests in the four reconciled source briefs:

- **Guardrails & DO/DO-NOT rules:** [EOIR_GUARDRAILS.md](../Reports/EOIR_GUARDRAILS.md)
- **Radiometry, atmosphere, clouds, signatures & countermeasures:** [EOIR_SPECIF_01.md](../Reports/EOIR_SPECIF_01.md)
- **Gen 1–4 seekers, CPU 64×64 `IIirRasterizer`, IRST/MAWS/LWR & era matrix:** [EOIR_SPECIF_02.md](../Reports/EOIR_SPECIF_02.md)
- **Cross-domain fusion, bearing-only tracking, triangulation & datalinks:** [EOIR_SPECIF_03.md](../Reports/EOIR_SPECIF_03.md)

## Skydwell alignment and non-negotiable constraints

Phase 4 implementations must obey these local repository conventions (all reconciled across the four reference briefs):

- **Coordinate frames & units (`Docs/CONVENTIONS.md`):** World is **ENU** (`+X` East, `+Y` North, `+Z` Up); body is **FRD** (`+X` Forward, `+Y` Right, `+Z` Down). Nozzle/plume aspect angles measure from the rotated body aft axis ($-\hat{x}_{\text{body}}$), not velocity. Azimuth uses Skydwell's **CCW-from-+X** convention (`atan2(dy, dx)`, Jacobian $\mathbf{H}_\psi = [-\Delta y/\rho^2, \Delta x/\rho^2, 0]$ matching `SimCore/TrackerAndFusion.cs`). All physics and baked `.simdef` values use linear SI in `double` (only the `64×64` FPA scratch uses `float` / `Vector256<float>` and `Span<ushort>` inspector output).
- **Finite-only masked fields (`SimCore/RfContracts.cs`):** Masked-out measurement fields carry `0.0` (never `NaN` or `Infinity`) paired with `MeasurementMask` and explicit `HasValidRange` booleans.
- **Zero ground-truth identity leaks (`EOIR_GUARDRAILS.md` R-01, S-01, C-04):** Every radiant emitter (airframe nozzle/plume/skin/intake, rocket plume, flare, solar disk) projects into a single blind `Span<RadiantPrimitive>` per tick containing position, velocity, projected geometry, and discrete band intensities $I_b$ ($\text{W/sr}$) — never `EntityHandle`, `EntityKind`, `IsFlare`, `FlareKind`, `AfterburnerOn`, or `Faction`. Proximity/optical fuzes and flares act neutrally across factions.
- **Reusing already-implemented Phase 3E guidance & tracker primitives:**
  - Range-free missile guidance is already live in `SimCore/OrdnanceDefinition.cs` and `SimCore/OrdnanceDynamics.cs`: `OrdnanceTrackKind.AngleRateOnly`, `OrdnanceNavigationSuite` (`None`/`VerticalGyro`/`Ins`/`InsGnss`), `OrdnanceGuidanceLaw` (`PnApn`/`AngleOnlyPn`/`PurePursuit`), `OrdnanceHandoffMode.LoblFovOnly`, `0.0 Hz` continuous analog clock, and `NominalClosingSpeedMps`. Because passive IR seekers measure no Doppler closure (`ClosingSpeedMps == 0`), Gen 1–2 `AngleOnlyPn` IR missiles **must** configure `NominalClosingSpeedMps > 0` (per `AngleRateTrackHasUsablePnClosure`) or use `PurePursuit`.
  - Era tracker tiers (`ImmKalman`, `AlphaBeta`, `RawBlip`) are already live in `SimCore/TrackerAndFusion.cs`.
- **Zero-allocation determinism:** All Phase 4 kernels use pre-allocated SoA buffers or `stackalloc` (`0 B` / `0 Gen-0` per warmed tick), deterministic `SimRng`, and full `CopyTo` / `ComputeStateHash` / `#if SIM_INVARIANTS` coverage. Namespaces stay `SimCore`, `SimCore.Contracts`, and `SimTests`.

## Composable missile GNC and historical navigation taxonomy

Do **not** lock missile navigation to a mutually-exclusive linear enum or allow 1950s–1970s analog missiles to silently run a digital Kalman filter. Extend `OrdnanceGuidanceDefinition` additively (preserving backward-compatible mapping from legacy `OrdnanceNavigationSuite` packs) with three explicit descriptors:

- **`NavSensorFlags : ushort` (`[Flags]`):** Composable hardware mask supporting runtime degradation (`ActiveNavSensors = InstalledNavSensors & ~JammedMask`):
  - `RollRateDamper` (`1 << 0`): passive rollerons (`AIM-9B/L/M`, `R-60/M`) — damps roll rate only, **no** Earth vertical reference, **no** gravity compensation.
  - `RateGyro3Axis` (`1 << 1`): active 3-axis body-rate gyros (`R-73`, early SAMs) — airframe damping & radome/body-rate decoupling without 3D INS.
  - `VerticalReference` (`1 << 2`): attitude/vertical gyro (`AIM-7E/F`, `R-23R/24R`) — enables Earth-frame gravity compensation.
  - `ImuIns` (`1 << 3`): 6-DOF strapdown IMU/INS (`AIM-7M/P`, `R-27R/ER`, `AIM-120`, `AIM-9X`, `IRIS-T`, `Python-5`, `MICA-IR`) — own-ship 3D state, gravity comp, body-rate decoupling, and live inertial coasting. Stays **active** throughout terminal IIR/SARH homing so DIRCM bloom (`> 60%` saturated pixels) or cloud/flare overlap (`NCC < 0.65`) immediately transitions to inertial coast + active gimbal slaving.
  - `Gnss` (`1 << 4`): reserved strictly for long-endurance stand-off/cruise/glide weapons (`JASSM`, `Storm Shadow`, `SDB II`), **not** air-to-air missiles.
  - `BaroAltimeter` (`1 << 5`) and `RadarAltimeter` (`1 << 6`): reserved bits for future stand-off/sea-skimming weapons (unimplemented in Phase 4).
- **`GuidanceComputerKind : byte`:**
  - `AnalogRateLoop`: single active seeker channel, lag-filtered LOS-rate PN/Pursuit, no multi-sensor fusion, no 3D target vector, gravity comp only if `VerticalReference` is set (`AIM-9B/D/L/M`, `R-3S`, `R-60`, `AIM-7E/F`, `R-23R/24R`).
  - `DigitalHybridGnc`: unified multi-input sequential Joseph-form EKF / Fast CI accepting up to 4 simultaneous channels (primary seeker, secondary seeker for dual-mode weapons, midcourse datalink, optical expansion $\hat{t}_{\text{go}} \approx \theta/\dot{\theta}$) + live `ImuIns` (`AIM-7M/P`, `R-27R/ER`, `AIM-120`, `AIM-9X`, `IRIS-T`, `Python-5`, `MICA-IR`, `RIM-116`, `SM-2/6`).
- **`ClosingSpeedSource : byte` on `AngleRateOnly`:** Explicitly separates `MeasuredDoppler` (CW/PD SARH beat Doppler) vs. `NominalConstant` (Gen 1–2 passive IR) vs. `InsOrOpticalExpansion` (Gen 4 IIR) so SARH retains Doppler scaling and passive IR never inherits Doppler closure.

| Weapon Class | Examples | `GuidanceComputerKind` | `NavSensorFlags` | `midcourse_datalink` | Terminal Observable | Gravity Comp |
| --- | --- | --- | --- | --- | --- | --- |
| **Gen 1 IR** | `AIM-9B`, `R-3S` | `AnalogRateLoop` | `RollRateDamper` | `false` | Bearing-only (`NominalConstant`) | No |
| **Gen 2 IR** | `AIM-9L/M`, `R-60M` | `AnalogRateLoop` | `RollRateDamper` | `false` | Bearing-only (`NominalConstant`) + gimbal rate-memory | No |
| **Legacy SARH** | `AIM-7E/F`, `R-23R/24R` | `AnalogRateLoop` | `VerticalReference` | `false` | Bearing + `MeasuredDoppler` $V_c$ | Yes |
| **Mid-Era SARH** | `AIM-7M` | `DigitalHybridGnc` | `ImuIns \| VerticalReference` | `false` | Bearing + `MeasuredDoppler` $V_c$ | Yes |
| **DL SARH** | `AIM-7P Blk II`, `R-27R/ER`, `SM-2` | `DigitalHybridGnc` | `ImuIns \| VerticalReference` | `true` | Midcourse 3D $\to$ Bearing + `MeasuredDoppler` $V_c$ | Yes |
| **Gen 4 IIR AAM** | `AIM-9X`, `IRIS-T`, `Python-5`, `MICA-IR` | `DigitalHybridGnc` | `ImuIns \| VerticalReference` | `false` (`true` on Blk II / MICA) | Midcourse 3D $\to$ `64×64` IIR + live `ImuIns` coast | Yes |
| **Stand-off EO/IIR** | `JASSM`, `Storm Shadow` | `DigitalHybridGnc` | `ImuIns \| VerticalReference \| Gnss` | `false` / `true` | Long-range INS/GNSS $\to$ terminal IIR ATR | Yes |

## Frozen optical bands and propagation contracts

All EO/IR links (target-to-seeker, flare-to-seeker, sun-to-seeker, DIRCM-to-seeker, LRF two-way $\tau^2$, and LWR) must route through one shared zero-allocation `OpticalPathIntegrator`:

- **Discrete `SpectralBand` channels:**
  - `UVC` (`0.25–0.28 µm`): solar-blind ozone band (UV-C MAWS positive plume contrast; collapses within `~0.1–0.3 s` of motor burnout).
  - `NearUV` (`0.30–0.38 µm`): bright daytime Rayleigh sky (negative-contrast aircraft silhouette vs. positive MTV flare for Stinger POST; falls back to MWIR at night).
  - `SWIR` (`1.0–3.0 µm`): Gen 1 uncooled PbS seekers, MTV flare peak, two-color denominator.
  - `MWIR_Cont` (`3.0–5.0 µm`): graybody continuum (nozzle, skin, MTV flares; standard Beer–Lambert).
  - `MWIR_Plume` (`4.15–4.55 µm`): selective $\text{CO}_2$ exhaust plume (two-term core/wing transmittance $\tau_{\text{plume}}$).
  - `LWIR` (`8.0–12.0 µm`): aerodynamic skin heating, FLIR/IRST ($\text{H}_2\text{O}$ continuum).
  - Active laser lines: `1.064 µm`, `1.54 µm`, `10.6 µm`.
- **Standardized two-color ratio:** $R = E_{\text{MWIR}} / \max(E_{\text{SWIR}}, \varepsilon_{\text{noise}})$ (MTV `~0.40–0.75` rejected below `R_MTV ~ 1.3–1.6`; jet mil `~2.5–10.0` and spectral flare `~2.0–5.0` pass).
- **Optical geometric horizon (`HorizonModel.OpticalGeometric`):** Use $R_\oplus = 6{,}371{,}000\text{ m}$ ($k_{\text{opt}} \le 1.07$) via a new overload on `ITerrainService` / `PlanarTerrainService` — never 4/3-Earth RF radius (`8,495,000 m`).
- **Two-layer signed contrast & clouds:** Evaluate target-plane $L_{\text{bg@R}}$ (from true ray termination — sky, sunlit cloud deck, terrain, or Blinn–Phong water/cloud solar glint; never `los.Z < 0`) and foreground path radiance $L_{\text{path}}(0 \to R)$ for BLIP shot noise. Keep $\Delta E = \tau_R (I_{\text{tgt}} - L_{\text{bg@R}} A_{\text{proj}}) / R^2$ **signed**. Raymarch the CPU 3D cloud LWC grid ($\Delta s = 100\text{ m}$, early-exit $\tau_{\text{opt}} > 6.9$).

## Vertical implementation slices (4A–4D)

Each slice is independently contract-locked in `Docs/CONTRACTS.md`, verified with `dotnet format`, Release build/tests, `SimInvariants=true`, `verify-configs`, and independent Moldarium review before starting the next slice.

### Slice 4A — EO/IR Environment, `ThermalSource`, `OpticalPathIntegrator`, & Physical Flares
- **Scope:**
  - Add `HorizonModel.OpticalGeometric` (`6,371 km`) to `ITerrainService` / `PlanarTerrainService`.
  - Add CPU 3D cloud-density / LWC & humidity grid (`IOpacityGrid` / `CloudVolumeField`) and shared `OpticalPathIntegrator` (`MWIR_Cont` Beer–Lambert + `MWIR_Plume` two-term $\text{CO}_2$ + cloud raymarch + two-layer $L_{\text{bg@R}}$/$L_{\text{path}}$ + Blinn–Phong solar glint).
  - Add blind `RadiantPrimitive` / `ThermalSource` descriptors (recessed nozzle cavity cutoff + body mask, plume pressure/aspect scaling, stagnation skin heating $T_\infty(1 + r\frac{\gamma-1}{2}M^2)$, straight-duct intake compressor face, rocket motor UV-C/MWIR plume).
  - Upgrade `BallisticKind.Flare` with mass-burn ODE $\mu(t) = \max(0.15, 1 - 0.85 t/t_{\text{burn}})$, smooth burnout curve, thruster term (kinematic flares), multi-band spectral intensity (`MTV` vs. spectral flares), and `SimWorld.DispenseFlare`.
- **Exit gates:** Optical vs. 4/3-RF horizon separation; dense cumulus ($\text{LWC} = 0.5\text{ g/m}^3$, $120\text{ m}$) yields $\tau_{\text{opt}} \ge 7.0$ ($\tau < 10^{-3}$) while X-band stays $> 0.99$; signed negative contrast verified; flare `MTV` vs. spectral $R = E_{\text{MWIR}}/E_{\text{SWIR}}$ matches bounds; `0 B` / `0 Gen-0` warmed ticks.

### Slice 4B — Gen 1–3 IR Seekers, IRCCM, DIRCM & Composable Missile GNC Foundation
- **Scope:**
  - Add additive `[Flags] NavSensorFlags`, `GuidanceComputerKind` (`AnalogRateLoop` vs. `DigitalHybridGnc`), and `ClosingSpeedSource` (`MeasuredDoppler`, `NominalConstant`, `InsOrOpticalExpansion`) to `OrdnanceGuidanceDefinition` / `OrdnanceTrackEstimate`, with backward-compatible load-time mapping from legacy section-17 `OrdnanceNavigationSuite` packs (`configs/` hash unchanged).
  - Enforce `AnalogRateLoop` single-channel lag-filtered LOS-rate PN/Pursuit (no EKF, no multi-sensor fusion; gravity comp enabled strictly by `NavSensorFlags.VerticalReference`, keeping rolleron Gen 1–2 IR gravity-uncompensated) and runtime `ActiveNavSensors = InstalledNavSensors & ~JammedMask` degradation.
  - Add `OrdnanceSeekerKind` variants (`IrGen1Reticle`, `IrGen2Rosette`, `IrGen3TwoColor`, `IrGen4Iir`) and `SensorMountKind` variants (`Irst`, `Maws`, `Lwr`, `Dircm`).
  - Implement pure span-based Gen 1 (polar AM reticle + `w_dead(r_k)` + lamp DIRCM phase pull), Gen 2 (con-scan FM / rosette + dual brightness/centroid-jump kinematic IRCCM + `0.4–1.2 s` gimbal rate-memory coast + finite cryo-coolant), and Gen 3 (two-color `MWIR/SWIR` and `NearUV` negative-contrast daylight silhouette) seeker kernels feeding `OrdnanceTrackEstimate.FromAngleRate(...)` with `ClosingSpeedSource.NominalConstant`.
  - Enforce finite gimbal stops, slew-rate break-lock, sun exclusion, and full DIRCM kill chain (MAWS cue $\to$ turret FOR + finite slew $\to$ `OpticalPathIntegrator` $\to$ band match $\to$ AR(1) jitter + $\cos^{1.5}\alpha_{\text{obs}}$ dome attenuation).
- **Exit gates:** `Radiometry_NoEntityIdentityLeak_Test` bit-identical between `Aircraft` and `Flare`; Gen 1 tail-only (`2.0 km` head-on M0.85 MIL $\to$ `Tone = False`), rolleron no-gravity-comp droop verified on Gen 1–2, and $\ge 90\%$ single-MTV capture on Gen 1; Gen 2 $\le 15\%$ single-MTV capture (AB, no turn); Gen 3 rejects MTV (`R < 1.5`) and is seduced by spectral-matched flare (`R > 1.5`); `AnalogRateLoop` rejects multi-sensor/datalink fusion.

### Slice 4C — Gen 4 Deterministic CPU 64×64 `IIirRasterizer`, Composable IIR Capabilities & Live `ImuIns` Terminal Coast
- **Scope:**
  - Add `IrSeekerKind.Gen4Iir = 4`, `IrSeekerMode.ImagingFpa = 6`, and composable `[Flags] IirCapabilityFlags : ushort` (`LocalBackgroundFilter`, `AgcIntegrationControl`, `SilhouetteNcc`, `MultiBlobPersistence`, `OpticalExpansionTgo`, `InsTerminalCoast`, `DualBandSpectralGate`) with era presets (early AGM-65D contrast, AIM-9X/ASRAAM WVR IIR, Python-5/IRIS-T multi-blob/dual-band) so simpler IIR seekers genuinely skip unused stages.
  - Implement the 6-stage, zero-allocation, strictly portable deterministic `64×64` CPU `IIirRasterizer` (`30–60 Hz` staggered cadence via `missileSlotIndex & 3`): coarse $4\times 4$/$8\times 8$ background fill with bilinear upsample $\to$ 1 `OpticalPathIntegrator` query per in-FOV entity, `(range, slotIdx)`-sorted opaque solids (`r_px < 0.75` energy-conserving `2×2` bilinear splat vs. top-left scanline) $\to$ non-Z-writing additive plumes/flares $\to$ causal DIRCM/sun radial veiling-glare halo (`DircmKernel.EvaluateReceiverLink`) $\to$ separable `3×3` `[0.25, 0.5, 0.25]` PSF + fast deterministic BLIP/read Gaussian noise (calibrated for `64×64` $\Omega_{\text{IFOV}}$) + optional frame AGC integration-time clamp + `E_sat` clamp $\to$ optional separable `9×9` local high-pass residual before stride-4 subsampled MAD threshold, `ulong[64]` bitmask 16-blob CCL, point-regime (`d < 3.5 px`) kinematic/multi-blob tracking vs. resolved-regime (`d >= 3.5 px`) `9×9` NCC evaluated at CCL centroids with clean-frame EMA template adaptation (`NCC > 0.80`, low saturation, no brightness jump).
  - Wire `DigitalHybridGnc` + live `ImuIns` throughout terminal IIR homing (gated on `IirCapabilityFlags.InsTerminalCoast` and active `NavSensorMask.ImuIns`): immediate inertial coast + active gimbal slaving when `> 60%` pixels saturate (DIRCM) or `NCC < 0.65` (cloud/overlapping flares), plus late-terminal optical expansion $\hat{t}_{\text{go}} \approx \theta/\dot{\theta}$ via `ClosingSpeedSource.InsOrOpticalExpansion` (gated on `OpticalExpansionTgo`).
- **Exit gates:** Bit-identical SHA-256 across runs; `0 B` / `0 Gen-0` over 1,000 ticks; `64×64` BLIP calibrated to `15–25 km` AB tail and `8–15 km` MIL acquisition; horizon/cloud-edge step-gradient tracking passes with `LocalBackgroundFilter` and fails/degrades cleanly without it; separated flare salvo (`> 5 px`) $\le 5\%$ capture; 4 spectral flares overlapping silhouette at `6 G` $\to$ `NCC < 0.65` and nonzero break-lock; in-band DIRCM radial veiling glare / saturation triggers live `ImuIns` coast + gimbal slaving within `0.3 s` and reacquires once clear; capability-flag counterfactuals verified; `configs/` hash `0x0e611e8b752f5590` unchanged.

### Slice 4D — IRST, UV-C/IR MAWS, LWR, Cross-Domain Fusion, Multi-Input Missile GNC & Tactical Datalinks
- **Scope:**
  - Implement body-frame FOR-masked `IRST` (bearing-only + optional LRF two-way $\tau^2$ tripping target LWR), `UV-C MAWS` (blind at motor burnout $+0.3\text{ s}$), `IR MAWS` ($1.0\text{–}2.5\text{ s}$ $K$-of-$N$ confirmation + cloud clutter), and `LWR` (wavelength + `0.2–2.0 mrad` beam cone + near-miss aerosol scatter).
  - Complete multi-input `DigitalHybridGnc` simultaneous channel fusion (up to 4 slots: primary + secondary dual-mode seekers + low-rate midcourse datalink via sequential Joseph EKF / Fast CI) and verify `Gnss` jamming cleanly degrades `ActiveNavSensors` to free-running `ImuIns`.
  - Add isolated 4-state `BearingTrack` pool (`[\psi, \theta, \dot{\psi}, \dot{\theta}]^T`, `HasValidRange == false`) supporting 1D `Az` and 2D `Az|El` strobes with the 4 promotion gates (Radar range, LRF range, 3-pass blind triangulation with $\chi^2_\perp \le 6.63$, $\sigma_{\text{pos}} \le 0.25\min(R_A,R_B)$, `TentativeGhostAmbiguous` on 2-ship ambiguity, or $d_{\text{ang}}^2 \le 9.21$ datalink track; plus opt-in `SupportsOwnShipPassiveRanging && \Delta s_\perp \ge 1500\text{ m}$).
  - Add scale-invariant Fast CI ($\mathbf{S} = \operatorname{diag}(100,100,100, 20,20,20, 5,5,5)$, $\omega \in [0.05, 0.95]$, Cholesky jitter guard, `ulong ContributorMask` + `uint LastFusedTick` rumor filter), zero-rewind OOSM (stale cutoff `6 s`/`15 s`, $\tau_a = 2\text{ s}$ accel damping, $q_{\text{man}} = 625\text{ m}^2/\text{s}^5$), era-gated `DatalinkPacketRing` (WWII Voice GCI excluded from 3D IMM; `MADL/IFDL` FOR-checked), and cued `DwellRequest` baskets (`FullInstrumentedRange` when `!HasValidRange`).
- **Exit gates:** UV-C MAWS drops $> 40\text{ dB}$ by `t_burnout + 0.3 s` while IR MAWS tracks Mach 3 coaster; passive IRST emits zero RF/LWR alerts until LRF fires; simultaneous passive seeker + datalink fusion and dual-mode fallback verified on `DigitalHybridGnc`; 2-ship ambiguous triangulation preserves `TentativeGhostAmbiguous` (blocks weapon launch, allows radar cueing); cyclic 3-node datalink mesh never collapses covariance; `0 B` / `0 Gen-0` warmed ticks.

### Slice 4D-2 implementation status

- Implemented on top of `main@581a8ac` in `SimCore/FusionContracts.cs`, `SimCore/BearingTrackPool.cs`, `SimCore/TriangulationKernel.cs`, `SimCore/DatalinkAndFastCi.cs`, `SimCore/CrossDomainCueing.cs`, and `SimCore/SimWorld.Fusion.cs`, with world/tracker/aperture integration in `SimCore/RfContracts.cs`, `SimCore/TrackerAndFusion.cs`, `SimCore/ApertureScheduler.cs`, `SimCore/IrstKernel.cs`, `SimCore/RfDefinitions.cs`, `SimCore/SimWorld.Rf.cs`, and `SimCore/SimWorld.Soa.cs`.
- Note: `FastCi` uses `eps * S_i^2` regularization when inverting input covariances `P_1, P_2` and the dimensionally consistent inverse scaling `eps / S_i^2` when inverting the fused information matrix `Y_f = omega * P_1^-1 + (1-omega) * P_2^-1`.
- `TriangulationKernel` enforces the `1200 m/s` implied-velocity ceiling on both unique and ambiguous 2-ship pairings, and deduplicates 3-ship consensus solutions within `max(50 m, 4 * max(sigmaPosA, sigmaPosB))`.
- Authoritative API and persistence contract lives in `Docs/CONTRACTS.md` §"Phase 4D-2 Cross-Domain Fusion"; `configs/` remains untouched (`config-set-hash=0x0e611e8b752f5590`).
