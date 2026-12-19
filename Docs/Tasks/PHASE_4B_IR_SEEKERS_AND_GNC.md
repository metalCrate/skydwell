---
title: "Phase 4B task specification — Gen 1–3 IR seekers, IRCCM, DIRCM and composable missile GNC"
status: design-note
last_verified: "2026-12-19"
sources:
  - "../design/PHASE_4_EOIR_ARCHITECTURE.md"
  - "../Reports/EOIR_GUARDRAILS.md"
  - "../Reports/EOIR_SPECIF_01.md"
  - "../Reports/EOIR_SPECIF_02.md"
  - "../CONTRACTS.md"
---

# Phase 4B — Gen 1–3 IR Seekers, IRCCM, DIRCM & Composable Missile GNC Foundation

- **Moldarium Objective ID:** `phase-4b-ir-seekers-irccm-dircm-composable-gnc` (`event_id: 1191`)
- **Baseline:** Post-Phase 4A (`cc53c9d`; `846` Release / `852` `SIM_INVARIANTS` tests passing; `config-set-hash=0x0e611e8b752f5590`)
- **Out of Scope (Defer to 4C–4D):** Gen 4 `64×64` `IIirRasterizer` (`4C`), live `ImuIns` IIR terminal coast (`4C`), `IRST`/`MAWS`/`LWR` sensors (`4D`), `BearingTrack` pool & multi-sensor fusion (`4D`), and tactical datalinks (`4D`).

## Authoritative references

Read before editing code:

1. [PHASE_4_EOIR_ARCHITECTURE.md](../design/PHASE_4_EOIR_ARCHITECTURE.md) — composable GNC taxonomy & slice boundaries
2. [EOIR_GUARDRAILS.md](../Reports/EOIR_GUARDRAILS.md) — mandatory DO/DO-NOT rules (`R-01`–`R-06`, `S-01`–`S-06`, `C-01`–`C-04`)
3. [EOIR_SPECIF_01.md](../Reports/EOIR_SPECIF_01.md) & [EOIR_SPECIF_02.md](../Reports/EOIR_SPECIF_02.md) — exact Gen 1–3 reticle/two-color equations, DIRCM link budget, and exit-gate numbers
4. [CONTRACTS.md](../CONTRACTS.md) & [CONVENTIONS.md](../CONVENTIONS.md) — World ENU, Body FRD, linear SI `double`, finite-only `0.0` masked fields, zero-alloc determinism

## 1. Composable missile GNC foundation

Extend `SimCore/OrdnanceDefinition.cs` and `SimCore/OrdnanceDynamics.cs` additively while keeping all existing `.simdef` packs byte-identical (`config-set-hash=0x0e611e8b752f5590` unchanged):

- **`[Flags] public enum NavSensorFlags : ushort`:**
  - `None = 0`
  - `RollRateDamper = 1 << 0` (passive rollerons — `AIM-9B/L/M`, `R-60/M`: roll-rate damping only, **no** Earth vertical reference, **no** gravity compensation)
  - `RateGyro3Axis = 1 << 1` (active 3-axis body-rate gyros — `R-73`, early SAMs)
  - `VerticalReference = 1 << 2` (vertical/attitude gyro — `AIM-7E/F`, `R-23R/24R`: enables Earth-frame gravity compensation)
  - `ImuIns = 1 << 3` (6-DOF strapdown IMU/INS — `AIM-7M/P`, `R-27R/ER`, `AIM-120`, `AIM-9X`, `IRIS-T`, `Python-5`, `MICA-IR`)
  - `Gnss = 1 << 4` (stand-off/cruise weapons only, **not** AAMs)
  - `BaroAltimeter = 1 << 5`, `RadarAltimeter = 1 << 6` (reserved bits; validate defined mask, no sea-skimming behavior in 4B)
- **`public enum GuidanceComputerKind : byte`:**
  - `AnalogRateLoop = 0` — single active seeker channel, lag-filtered LOS-rate PN/Pursuit, no EKF, no multi-sensor/datalink fusion, gravity comp strictly gated on `(ActiveNavSensors & NavSensorFlags.VerticalReference) != 0`.
  - `DigitalHybridGnc = 1` — modern digital flight computer (legacy Cartesian/datalink/SARH-with-DL default compatibility; multi-input fusion wired in 4C/4D).
- **`public enum ClosingSpeedSource : byte` on `OrdnanceTrackEstimate`:**
  - `None = 0` (Cartesian3D or PurePursuit)
  - `MeasuredDoppler = 1` (SARH beat/front Doppler)
  - `NominalConstant = 2` (Gen 1–3 passive IR using `NominalClosingSpeedMps`)
  - `InsOrOpticalExpansion = 3` (reserved for Gen 4 IIR in 4C)
- **Legacy mapping & runtime degradation:**
  - Map legacy section-17 `OrdnanceNavigationSuite` at load time (`None` $\to$ `RollRateDamper`, `VerticalGyro` $\to$ `VerticalReference`, `Ins` $\to$ `ImuIns | VerticalReference`, `InsGnss` $\to$ `ImuIns | VerticalReference | Gnss`).
  - Track runtime `ActiveNavSensors = InstalledNavSensors & ~JammedMask` in `OrdnanceGuidanceState` / SoA state (included in `CopyTo`, `ComputeStateHash`, `SIM_INVARIANTS`).
  - Gate gravity compensation in `OrdnanceDynamics.StepGuided` strictly on `(activeNavSensors & NavSensorFlags.VerticalReference) != 0`.
  - Reject multi-sensor/datalink fusion or `midcourse_datalink: true` when `GuidanceComputerKind == AnalogRateLoop`.

## 2. Blind Gen 1–3 IR seeker kernels and IRCCM

Add `OrdnanceSeekerKind` variants (`IrGen1Reticle = 4`, `IrGen2Rosette = 5`, `IrGen3TwoColor = 6`, `IrGen4Iir = 7`) and `SensorMountKind` variants (`Irst = 4`, `Maws = 5`, `Lwr = 6`, `Dircm = 7`) in `SimCore/SarhSeeker.cs` and `SimCore/RfDefinitions.cs`.

Implement pure, stateless, zero-allocation span kernels (`SimCore/IrSeeker.cs`, `SimCore/IrSeekerKernel.cs`) consuming **only** blind `ReadOnlySpan<RadiantPrimitive>` (from Phase 4A `ThermalSignatureModel` + physical flares + solar disk), `OpticalPathIntegrator` (`HorizonModel.OpticalGeometric`, clouds, two-layer signed contrast $\Delta E$, foreground $L_{\text{path}}$ BLIP noise), and in-band DIRCM beams:

- **Strict blindness (R-01, S-01, C-04):** Seeker kernels must **never** read `EntityHandle`, `EntityKind`, `IsFlare`, `FlareKind`, `AfterburnerOn`, or `Faction`. Flares and sun act identically on friendly and hostile seekers.
- **Shared mechanical & environmental constraints (S-05):**
  - Mechanical gimbal limits (`±GimbalLimitRad` from Body FRD `+X`) and finite slew rate (`MaxSlewRateRadps`). Break lock whenever gimbal stop or slew saturation causes the tracked centroid to exit IFOV.
  - Sun exclusion cone / solar disk dazzle evaluated through `OpticalPathIntegrator` (sun is a bright broadband `RadiantPrimitive` attenuated by clouds/horizon).
  - Finite cryo-coolant duration (`CoolantDurationS` for Gen 2–3 cooled `77 K` InSb): decrement whenever seeker is powered/uncaged; on exhaustion, degrade `NEI` / $D^*$ sharply to uncooled sensitivity.
  - Output `OrdnanceTrackEstimate.FromAngleRate(losDirWorld, losRateWorld, closingSpeedMps: 0.0)` with `ClosingSpeedSource = NominalConstant` (zero range, zero `t_go`, zero Doppler closure).
- **Gen 1 (`IrGen1Reticle` — AIM-9B / R-3S):**
  - Uncooled PbS `SWIR` (`SpectralBand.Swir`, NEI `1e-8..1e-7 W/m^2`); tail-aspect only (emerges physically from SWIR sensitivity vs. hot nozzle); `AnalogRateLoop` + `RollRateDamper` (no gravity comp) + `LoblFovOnly` caged pre-launch.
  - Polar reticle centroid over all in-FOV primitives `(r_k, phi_k)` weighted by central dead-zone window $w_{\text{dead}}(r_k) = \operatorname{clamp}((r_k - r_{\text{dead}})/(r_{\text{lin}} - r_{\text{dead}}), 0, 1)$.
  - Modulated arc-lamp DIRCM at reticle spin $\omega_r$ injects rotating false vector $E_{j,\text{mod}} [\cos(\phi_j + \Delta\phi_{\text{jam}}(t)), \sin(\phi_j + \Delta\phi_{\text{jam}}(t))]^T$.
- **Gen 2 (`IrGen2Rosette` — AIM-9L/M, R-60M):**
  - Cooled `77 K` InSb `MWIR_Cont | MWIR_Plume` (NEI `5e-11..2e-10 W/m^2`); all-aspect; `AnalogRateLoop` + `RollRateDamper` (rollerons, **no** gravity comp) + `LoblFovOnly`.
  - Con-scan FM / rosette kinematic IRCCM: dual trigger `(E_gate(t) - E_track(t^-)) / E_track(t^-) > eta_jump` (`1.5–3.0`) **OR** centroid jump `Delta_theta > theta_step` $\to$ enters **gimbal rate-memory coast** (`0.4–1.2 s`) with narrowed rosette dwell gate `theta_narrow` (`1.0–1.5°`), rejecting decelerating flares outside the narrowed gate.
- **Gen 3 (`IrGen3TwoColor` — Stinger POST, R-73M):**
  - Cooled `77 K` dual-band:
    - **MWIR + SWIR mode:** computes per-dwell ratio $R_m = E_{m,\text{MWIR}} / \max(E_{m,\text{SWIR}}, \varepsilon_{\text{noise}})$ against `R_MTV ~ 1.3–1.6` (rejects `~2100 K` MTV flares `R ~ 0.40–0.75`; passes jet plumes `R ~ 2.5–10.0` and spectral flares `R ~ 2.0–5.0`).
    - **MWIR + NearUV mode (Stinger POST):** daytime negative-contrast Rayleigh sky silhouette ($\Delta E_{\text{NearUV}} < 0$) rejects positive-emission MTV ($\Delta E_{\text{NearUV}} > 0$) and falls back to MWIR + rosette kinematic gating at night.
  - Supports HMS/radar off-boresight cueing (`±45–60°` LOBL) and optional `RateGyro3Axis` / `VerticalReference` / `ImuIns`.

## 3. Physical DIRCM kernel (`SimCore/DircmKernel.cs`)

Implement a pure, zero-allocation DIRCM kernel enforcing the full physical kill chain (`EOIR_GUARDRAILS.md` C-03, `EOIR_SPECIF_01.md` §5.4):

1. **Cueing:** Accepts external angular cue (in 4B, explicit test/platform cue; wired to MAWS in 4D) — never auto-locks onto ground-truth missile `EntityHandle`.
2. **Turret FOR & slew:** Enforces body-frame turret azimuth/elevation FOR mask (airframe occlusion), finite turret slew rate, and 1 active threat per turret.
3. **Optical propagation & band match:** Routes beam through `OpticalPathIntegrator` (`HorizonModel.OpticalGeometric`, terrain, clouds) and requires spectral band overlap with victim seeker's passband.
4. **Beam-on-dome irradiance with AR(1) jitter:**
   $$E_{\text{jam},b} = \frac{P_{\text{laser},b}\,\tau_b(R, h)}{\frac{\pi}{4}(R\,\theta_{\text{div}})^2} \cdot \exp\!\left(-2\frac{\delta\theta_{\text{jit}}^2}{\theta_{\text{div}}^2}\right) \cdot T_{\text{dome}}(\alpha_{\text{obs}}) \cdot \mathbb{1}_{\text{in-FOR}}$$
   with deterministic AR(1) pointing jitter $\delta\theta_{\text{jit}}$ ($\sigma_{\text{jit}} \approx 0.2\text{–}0.8\text{ mrad}$), $\theta_{\text{div}} \approx 1.0\text{–}3.0\text{ mrad}$, and $T_{\text{dome}}(\alpha_{\text{obs}}) = \cos^{1.5}(\alpha_{\text{obs}})$.
5. **Physical effect:** Modulated lamp DIRCM injects into Gen 1–2 reticle demodulators; in-band laser DIRCM injects $E_{\text{jam},b}$ into seeker optical irradiance (dazzle/saturation).

## 4. Schema, `SimWorld` wiring & determinism

- Add optional `ir_seeker:` YAML on guided ordnance, optional `nav_sensors` / `guidance_computer` / `closing_speed_source` YAML under `guidance:`, and optional `role: dircm` / `thermal_source:` YAML in `SimCli/ConfigBaker.cs` & `SimCore/SimDef.cs` (strict `Fields` + `ValidateYamlStructure` + `SimDef.Load` round-trip; optional role-local binary sections so all existing `.simdef` packs remain **byte-identical** and `config-set-hash=0x0e611e8b752f5590` stays unchanged).
- Wire per-ordnance `IrSeekerState` and per-platform `DircmState` SoA arrays in `SimWorld` (scene `RadiantPrimitive` projection once per sensor tick, zero heap allocation, Barrier 5 IR seeker update, `CopyTo`, `ComputeStateHash`, `CloneForScratch`, `#if SIM_INVARIANTS`).

## 5. Required tests & exit gates (`SimTests/IrSeekerTests.cs`, `SimTests/DircmTests.cs`)

1. **`Radiometry_NoEntityIdentityLeak_Test` (R-01 / S-01):** Replace an aircraft's `ThermalSource` with an MTV flare's radiant intensity vector & trajectory while keeping `EntityKind = Aircraft`; assert Gen 1, Gen 2, and Gen 3 produce **bit-identical** lock/rejection decisions as when `EntityKind = Flare`.
2. **Composable GNC & rollerons:** Verify Gen 1–2 (`AnalogRateLoop` + `RollRateDamper`) exhibits gravity droop (no gravity comp), rejects `midcourse_datalink: true` / multi-sensor fusion, and `ClosingSpeedSource` separates SARH `MeasuredDoppler` from IR `NominalConstant`. Verify `ActiveNavSensors` bitmask degradation.
3. **Gen 1 exit gates:** `2.0 km` head-on vs. Mach `0.85` mil-power target $\to$ `Tone = False` (`SNR < 2.0`), caged pre-launch; tail-aspect (`0°`) acquisition `2.5–5.5 km`; 100-run single-MTV flare capture $\ge 90\%$; sun exclusion breaks/captures lock.
4. **Gen 2 exit gates:** All-aspect acquisition (`3.5–7.5 km` MIL front M0.9; `14–22 km` AB rear); 100-run single-MTV flare capture (AB, no turn) $\le 15\%$ via dual-trigger gimbal rate-memory coast; cryo-coolant exhaustion degrades NEI/range; gimbal-stop / slew-rate saturation breaks lock.
5. **Gen 3 exit gates:** Rejects MTV flare (`R_m < 1.5`), seduced by spectral-matched flare (`R_m > 1.5`); `NearUV` daytime silhouette rejects MTV and falls back to MWIR + rosette at night.
6. **DIRCM exit gates:** Lamp DIRCM breaks Gen 1–2 reticle lock at $\omega_r$; wrong-band laser, out-of-FOR turret angle, or dense cumulus cloud blocks DIRCM completely; AR(1) jitter + $\cos^{1.5}\alpha_{\text{obs}}$ dome attenuation verified.
7. **Closed-loop `SimWorld` + performance:** Headless closed-loop Gen 1–3 IR missile intercepts vs. `DispenseFlare` (MTV & spectral) with `CopyTo`/`ComputeStateHash` parity and `0 B` / `0 Gen-0` over 1,000 warmed ticks.
8. **Standard gates:** `dotnet format --verify-no-changes --no-restore`, `dotnet build -c Release -m:1 -nodeReuse:false` (0 warnings/errors), standard & `SimInvariants=true` suites (0 failures), `verify-configs configs/` (`0x0e611e8b752f5590` unchanged), `Docs/CONTRACTS.md` / `Docs/ORDNANCE_SCHEMA.md` / `Docs/SENSOR_SCHEMA.md` updated, and independent Moldarium review approved.
