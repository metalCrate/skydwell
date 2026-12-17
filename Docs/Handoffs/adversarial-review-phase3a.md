# Adversarial inspection — Phase 3A

- **Inspected state:** `HEAD` `95a4b2b` (Phase 3A implementation in `97e1639`, recheck record in `95a4b2b`).
- **Scope:** `SimCore/RfContracts.cs`, `SimCore/RfMath.cs`, `SimCore/RfCulling.cs`, `SimTests/RfCullingTests.cs`, and the Phase 3A contract text in `Docs/CONTRACTS.md`.
- **Baselines checked against:** supplied implementation prompt, `RADAR_SPECIF_01.md`, `RADAR_SPECIF_02.md`, `Docs/CONTRACTS.md`, `Docs/CSHARP_MILSIM_RULES.md`, `Docs/ROADMAP.md`, and `Docs/design/SENSOR_UNIFICATION.md`.
- **Verification limit:** static inspection only. No build, format, or test command was executed because this inspection was constrained to adding only this report file. Prior review records `317` and `321` are acknowledged; neither could independently run the full .NET suite in its environment.

## Findings

### F1 — High — Input validation is order-dependent and incomplete

Locations:
- `SimCore/RfCulling.cs:58-73`
- `SimCore/RfCulling.cs:190-225`
- `SimCore/RfCulling.cs:286-311`
- `SimCore/RfCulling.cs:313-333`
- `SimCore/RfMath.cs:343-352`

Issues:
1. In `FilterEmissions`, the band/role cull runs **before** finite validation of `PositionM`, `CenterFrequencyHz`, and `ErpW`. A malformed emission is rejected if its band matches, but the same malformed emission is silently discarded as `CulledByBand` if its band does not match (or if it is a non-jammer under a `TwoWayRadar` receiver). Validation must not depend on whether a candidate happens to survive an earlier filter.
2. In `FilterTargets`, only `t.PositionM` is validated up front. `BodyToWorld` is never validated: a zero quaternion is treated as identity (`RotateWorldToBody`, line 320), and a non-unit quaternion is used without normalization, silently producing a wrong aspect angle. Invalid `Rcs` values are only rejected if the target survives the horizon check, so an invalid target beyond the horizon is silently accepted.
3. If `(radarTx.Band & radarRx.Passband) == 0`, `FilterTargets` returns before reading any target, so invalid target entries are never rejected.
4. `ValidateReceiver` accepts a zero boresight vector (`SafeNormalize` returns zero, after which the aperture dot product is zero), accepts undefined `Role` enum values, and does not validate receiver frequency/bandwidth/noise fields. `QueryRcsM2(in RcsProfile, ...)` accepts zero direction vectors and silently falls back to beam RCS.
5. The test named `RejectsNonfiniteAndInvalidRfInputs` only calls `FilterEmissions` with `ReadOnlySpan<RfEmission>.Empty` and never tests invalid emissions, targets, radar transmitters, quaternions, or RCS profiles. Therefore the "nonfinite/invalid input rejection" requirement is effectively unverified.

Impact: malformed bus descriptors can be silently culled or produce incorrect aspect-dependent results depending on data ordering. This violates the contract's finite-validated / invalid-input-rejection behavior.

### F2 — High — One-way and two-way link budgets use inconsistent, undocumented power/loss fields

Locations:
- `SimCore/RfContracts.cs:215-233` (`PeakPowerW`, `Antenna`, `SystemLossLin`, `ErpW`)
- `SimCore/RfCulling.cs:88-95` (one-way uses only `ErpW`)
- `SimCore/RfCulling.cs:168-174` and `227-234` (two-way uses `PeakPowerW * Antenna.MainlobeGainLin / SystemLossLin`)

Issues:
- `FilterEmissions` treats `ErpW` as the complete effective radiated power and ignores `PeakPowerW`, `Antenna`, and `SystemLossLin` entirely. `FilterTargets` ignores `ErpW` and derives transmit power from `PeakPowerW`, `Antenna.MainlobeGainLin`, and `SystemLossLin`.
- The contract freezes the fields but never states whether `ErpW` is authoritative, whether it is `PeakPowerW * MainlobeGainLin / SystemLossLin`, or whether producers must populate both. A producer that follows the reference description ("peak power ... antenna pattern parameters") and leaves `ErpW` at its default `0` will have every one-way emission culled at the sensitivity stage, because `ErpW = 0` is accepted by validation (`ErpW < 0` only rejects negative values).
- Conversely, a producer that populates `ErpW` but not `PeakPowerW` gets one-way filtering but zero two-way power in `FilterTargets` (`PeakPowerW < 0` is accepted for zero, so all targets are culled).

Impact: the Phase 3B `WaveformEmitter` producer cannot satisfy both consumers from the frozen contract without guessing a convention. This is a high-risk integration defect and a contract gap.

### F3 — Medium/High — `SidelobeFloorLin` semantics are ambiguous and the implementation treats it as a relative multiplier

Locations:
- `SimCore/RfCulling.cs:89-95`, `103-115`
- `SimCore/RfCulling.cs:227-234`, `242-254`
- `Docs/CONTRACTS.md:614`
- `RADAR_SPECIF_01.md:46`

Issue: The implementation computes received power with `MainlobeGainLin`, then checks an off-boresight source with `maxRxPowerW * SidelobeFloorLin`. That treats `SidelobeFloorLin` as a dimensionless ratio relative to the mainlobe. The reference brief describes the stand-off jammer as entering through the radar's **sidelobe gain** `G_r(theta_jam)` rather than mainlobe gain `G_r(0)`, and the struct fields are `MainlobeGainLin` / `SidelobeFloorLin` (both linear gains). If `SidelobeFloorLin` is intended as an absolute linear gain, the implementation is off by a factor of `MainlobeGainLin` (33 dB for the test receiver). If it is intended as a relative floor, the contract must say so and name it accordingly.

Additional consequence: step 2 checks mainlobe-gain received power against MDS before the aperture/sidelobe step. That is only a valid upper bound if `SidelobeFloorLin <= 1` (relative) or `SidelobeFloorLin <= MainlobeGainLin` (absolute); neither relation is validated or documented.

Impact: the critical "never cull off-boresight stand-off jammers" behavior depends on an undocumented dimension convention. The committed test uses values where both interpretations cull item `#3` and retain item `#4`, so it does not pin the semantics.

### F4 — Medium — Step 1 implements only a coarse band bitmask, not frequency/band overlap

Locations:
- `SimCore/RfCulling.cs:58-66`
- `SimCore/RfCulling.cs:190-199`
- `SimCore/RfContracts.cs:232-235`, `263-270`

Issue: `FilterEmissions` checks only `(e.Band & receiver.Passband) != 0`; `FilterTargets` checks only `(radarTx.Band & radarRx.Passband) != 0`. `CenterFrequencyHz` and `BandwidthHz` on the emission, target, and receiver are never compared. Two X-band emitters on non-overlapping channels, or an emitter far outside the receiver's narrow front-end bandwidth, pass step 1. The prompt and `CSHARP_MILSIM_RULES.md` call step 1 "Frequency/band overlap"; the implementation is band-only.

Impact: false-positive survivors (extra aperture/terrain/DSP work) and divergence from the stated funnel stage. It does not silently lose detections, but it does not perform the required frequency overlap check whenever the configuration uses multiple channels within one band.

### F5 — Medium — Role/waveform shortcut culls passive returns and mislabels them as band culls

Locations:
- `SimCore/RfCulling.cs:58-66`
- `SimCore/RfCulling.cs:220` (test asserts `CulledByBand` includes non-jammer `#2`)

Issue: For a `TwoWayRadar` receiver, every emission whose waveform is not `NoiseJammer` or `DrfmRepeater` is discarded at step 1 and counted as `CulledByBand`. That conflicts with `Docs/design/SENSOR_UNIFICATION.md` ("Passive chaff ... enters the RF bus as a passive return represented by `RfEmission`") and with the general signal-bus model in which emitters/returns may carry other waveform kinds. It also makes diagnostics wrong: the item was culled for role/waveform, not for frequency/band overlap.

Impact: future passive returns/chaff/decoy emissions authored as `RfEmission` will be dropped before any physics evaluation, and `RfCullStats` cannot distinguish the real reason.

### F6 — Medium — Atmospheric attenuation is implemented but never used by any production RF path

Locations:
- `SimCore/RfMath.cs:46-80`
- `SimCore/RfCulling.cs:89-95`, `227-234`

Issue: `ComputeSpecificAttenuationDbPerKm` and `ComputeAtmosphericLossLin` exist and are tested, but neither `FilterEmissions` nor `FilterTargets` calls them. The culling link budgets therefore use free-space power only, with no `L_atm`/`L_atm^2` term, even though the supplied reference equations include atmospheric attenuation and the prompt asks for tabulated attenuation as part of the Phase 3A baseline. Because culling is conservative this retains candidates rather than dropping valid ones, but the helper is dead code outside tests and the stated physics integration is incomplete.

Impact: at high frequencies (for example 60 GHz O2 absorption) and long ranges, physically impossible links survive the funnel and incur terrain raycasts/DSP work; future Stage 3 consumers must remember to apply the omitted term.

### F7 — Medium — World-backed `QueryRcsM2` returns fabricated hardcoded RCS and ignores world/entity state

Location:
- `SimCore/RfMath.cs:366-384`
- `Docs/CONTRACTS.md:264-270`

Issue: `QueryRcsM2(in SimWorld world, EntityHandle target, ...)` only checks `world.Entities.IsAlive(target)` and then evaluates a hardcoded profile (`1.5`, `12.0`, `4.0`). It does not read any entity/asset RCS data, and there is no null check for `world`. The values are not documented in `Docs/CONTRACTS.md` and are not tested. Additionally, the band multipliers in `BandResonanceMultiplier` (`1.35`, `1.10`, `0.85`, `1.0`) are arbitrary undocumented constants not present in the contract or reference formulas, and the tests only exercise X-band (`1.0`).

Impact: any consumer using the locked world-backed signature gets default physics unrelated to the target; the values are untested and unfrozen. Since Phase 3A is explicitly decoupled from single-body `SimWorld`, this overload should either be a documented stub/throw or be driven by a defined target data source.

### F8 — Medium — Test suite has faulty fixtures and major coverage gaps

Locations:
- `SimTests/RfCullingTests.cs:42-124` (math tests)
- `SimTests/RfCullingTests.cs:242-287` (target fixture)
- `SimTests/RfCullingTests.cs:289-306` (allocation gate)
- `SimTests/RfCullingTests.cs:309-333` (invalid input tests)

Issues:
1. **Wrong target aspect fixture.** Target `#1` is labelled "Nose-on stealthy target" (`NoseRcsM2 = 0.001`, `TailRcsM2 = 0.5`) at `+X` with `BodyToWorld = Quatd(0,0,0,1)`. With body `+X` pointing world `+X`, the radar at the origin lies behind the target, so `QueryRcsM2` actually selects `TailRcsM2 = 0.5`, not the nose RCS. Target `#3` is similarly tail-aspect. The test never exercises `BodyToWorld` rotation or nose-on RCS.
2. **Math tests do not independently pin several equations.** Bistatic is checked only with `tx == rx`, so `1/(R_tx^2 R_rx^2)` is indistinguishable from several wrong symmetric formulas. Self-screening J/S and burn-through are checked only for mutual consistency (`jsAtBt == 1`); an inverted bandwidth ratio in both formulas would still pass. Stand-off J/S is only checked for positive/finite, not against its analytical value. Path-gain absolute factor and `QueryRcsM2` aspect blending/band multipliers are not tested.
3. **Invalid-input coverage is largely absent.** `RejectsNonfiniteAndInvalidRfInputs` does not exercise invalid `RfEmission` entries, invalid target descriptors, invalid `radarTx`, zero/nonfinite boresight, zero/non-unit quaternion, invalid `RcsProfile`, or invalid emission frequency/ERP that would be masked by the band-first cull (F1).
4. **Allocation fixture does not warm/exercise every hot branch.** The warmup and measured loops call `FilterEmissions`/`FilterTargets` only with `clearTerrain` and `targetTerrain` (`occlude: false`), so the terrain-occluded branch is never run inside the measured window. `FilterTargets` band-mismatch, buffer-overflow, and invalid-input paths are also absent. `Docs/CSHARP_MILSIM_RULES.md` requires every hot branch to be exercised during warmup; the measured loop should include an occluded-terrain fixture as well.
5. The test asserts `CulledByBand == 2` including the non-jammer role cull (`#2`), which normalizes the misclassification in F5 rather than testing an actual band overlap failure.

Impact: the suite can pass despite F1, F3, F4, and the nose/tail aspect error; it provides weaker evidence than the handoff claims.

### F9 — Low — Contract, parameter-validation, and documentation gaps

Locations:
- `Docs/CONTRACTS.md:596-698`
- `SimCore/RfMath.cs:31-40`
- `SimCore/RfMath.cs:78`
- `SimCore/RfMath.cs:16`
- `SimCore/RfCulling.cs:7-19`

Issues:
- `RfCullStats` and the public `RfCulling.FilterEmissions`/`FilterTargets` signatures are only described in prose, not frozen in `Docs/CONTRACTS.md` alongside the RF structs. `ErpW`, `SidelobeFloorLin`, and the output stats meanings are not defined there.
- `ComputeRadioHorizonM` throws `ArgumentOutOfRangeException(nameof(height1M))` even when `height2M` is the invalid value, and silently clamps negative heights to zero instead of defining/rejecting them.
- `EffectiveEarthRadiusM = 8_495_000.0` matches `PlanarTerrainService` and the reference brief's approximate 8495 km, but differs from the implementation prompt's literal `4/3 * 6371 km = 8_494_666.67 m`. The contract should explicitly resolve this; the test asserts the rounded value and cannot detect the discrepancy.
- `ComputeAtmosphericLossLin` silently caps loss at 300 dB (`SimCore/RfMath.cs:78`), which is not documented in the contract.
- The supplied reference files are present twice (root `RADAR_SPECIF_01.md` / `RADAR_SPECIF_02.md` and `Docs/Reports/...`) as untracked files, so the normative baseline is not part of the committed repository history.

## Verdict

**Changes requested / not ready as-is for Phase 3B.** Despite the earlier approved recheck, Phase 3A still has validation-order defects, an unresolved link-budget field convention between one-way and two-way paths, ambiguous sidelobe-floor semantics, an incomplete frequency-overlap stage, dead atmospheric-loss integration, a fabricated world-backed RCS overload, and tests that miss or misstate the very aspect/filtering cases they claim to cover. F1, F2, F3, and F8 should be resolved and independently rechecked before starting Phase 3B.
