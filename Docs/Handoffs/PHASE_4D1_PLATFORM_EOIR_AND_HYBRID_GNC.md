# Phase 4D-1 — Platform EO/IR Sensors (`IRST` + LRF, UV-C / IR MAWS, LWR) and Multi-Input `DigitalHybridGnc`

Status: current

## Scope and review history

- Implementation commit: `caebe3eae0310185aa4c191eaa2e7ee56ebb46f3` (on top of Phase 4C). It delivered `IrstKernel` + optional LRF, `MawsKernel` (UV-C solar-blind and IR staring CBII), `LwrKernel`, the shared physical `LaserEmission` bus, standalone roles 11–13, DIRCM fine-track camera schema 2, coasting ordnance skin heating, config persistence, docs and `Phase4D1PlatformEoIrAndHybridGncTests`.
- Independent review `review-1356-54e0c81daef14025b4b2a3bd769134b8`, run `54e0c81daef14025b4b2a3bd769134b8`, outcome `1357`: **`changes_requested`**, 10 findings (1 High, 4 Medium, 5 Low). Report: [review-1356](../Handoffs/review-1356-54e0c81daef14025b4b2a3bd769134b8.md).
- Fix commit `e340c2c2533bf30116f5eee911513f2366ce2dfa`: resolved all 10 findings and added calibrated range/latency/look-down/burnout gate tests and world evidence prints.
- Round-2 independent review `review-1360-ff3ad42ba9974efd8de6c0b6f4da84a1`, run `ff3ad42ba9974efd8de6c0b6f4da84a1`, outcome `1361`: **`changes_requested`**, 5 findings (3 Medium, 2 Low). Report: [review-1360](../Handoffs/review-1360-ff3ad42ba9974efd8de6c0b6f4da84a1.md).
- Round-2 fix commit `d3725708054fda3676ef4d296d4ec727233209c0`: resolved all 5 round-2 findings and extended tests.
- Round-3 independent review `review-1364-c26257cb90e94236aa9132f58ad3d3e1`, run `c26257cb90e94236aa9132f58ad3d3e1`, outcome `1365`: **`changes_requested`**, 5 findings (3 Medium, 2 Low). Report: [review-1364](../Handoffs/review-1364-c26257cb90e94236aa9132f58ad3d3e1.md).
- Round-3 fix commit (this commit, child of `d372570`): resolves all 5 round-3 findings and extends tests. No push.

## Response to review run `54e0c81d`

| # | Severity | Finding | Resolution |
| --- | --- | --- | --- |
| 1 | High | `DigitalHybridGnc` bank and `OrdnanceNavState` drift were standalone, not consumed by guidance | `OrdnanceDynamics.StepGuided` now has an overload taking `ref OrdnanceNavState, ref GuidanceChannelBank`; on `DigitalHybridGnc` it steps `StepNavState` once, writes primary track into slot `[0]` and `t_go` into slot `[3]`, clears stale slots on invalid primary track, fuses channels via `FuseChannels`, and guides on the fused 3D LOS relative to `PositionM + InsDriftPositionM`. Locked terminal single-seeker homing cancels INS drift; bearing-only stays range-free; surviving secondary/datalink channels keep guiding after primary break. World `SimWorld.Soa.cs` passes both states for every guided ordnance; the duplicate nav stepping loop in `UpdateDircmAndIrSeekers` was removed. Tested by `OrdnanceDynamicsConsumesHybridGncBankAndInsDrift` and the rich world test. |
| 2 | Medium | `HybridGncKernel.WriteChannelBankHash` omitted `PositionCovM2` | All 9 `PositionCovM2` components are written by `WriteChannelBankHash`; covered by the hash/parity test. |
| 3 | Medium | `MawsKernel` allocated duplicate threat slots for multiple primitives near one target | Association now keeps the fixed `AssociationGateRad` in `slotGate` and tracks only the best candidate angle in `slotBestAngle`; unmatched primitives are also clustered against pending same-frame detections with the same gate (keeping the strongest return). `IrMawsCbiiConfirmsClosingThreatRejectsFlaresCrossingTargetsAndSameFrameCollisions` asserts a single active slot and `NextCueToken == 2` both for a seeded slot and for a fresh first frame with two close primitives. |
| 4 | Medium | Zero-alloc/hash world test never exercised 4D-1 state | `SimWorldZeroAllocAndDeterministicHashParity` now runs a warmed 2-aircraft + DigitalHybridGnc missile world with active IRST + LRF on the laser bus, IR MAWS on A (confirmed, cueing DIRCM), UV-C MAWS and LWR on B (near-miss scatter warning from A's LRF), DIRCM emission, GNSS-jammed hybrid GNC with secondary/datalink channels, `0 B` / `0 Gen-0` over 1,000 ticks, state hash parity, clone and snapshot restore parity. |
| 5 | Medium | Cued blind LRF shot ignored body FOR | Cued blind branch now requires `IsInBodyFor(spec, worldToBody, cueUnitWorld)`; tested by `CuedBlindLrfRespectsBodyFieldOfRegard`. |
| 6 | Medium | Validators accepted values outside documented bounds; LRF allowed non-laser bands | `IrstSpec.Validate` enforces search `[1.5, 4.0]` s, STT `[10, 30]` Hz, solar `[3°, 5°]`, look-down `[0.3, 0.6]`, noise bounds, nonzero passive spectral mask, and LRF band only in `Laser1064|Laser1540|Laser10600`. `MawsSpec.Validate` enforces `MaxThreatSlots` `[4, 8]`. Tested by `ValidatorsEnforceOperatingBoundsAndLrfBand` and config rejection cases. |
| 7 | Low | `IrstSpec.LrfSurfaceAlbedo` was neither authored nor persisted | `ConfigBaker.ReadIrst` parses `lrf_surface_albedo` (default `0.25`); `IrstPersistence` payload count 20 includes/round-trips it; config round-trip test uses `0.42`. |
| 8 | Low | IRST solar exclusion always used MWIR | `IrstKernel` selects the strongest authored passive band via `SelectSolarBand(spec.SpectralBandMask)` before `ComputeSunTransmittance`. |
| 9 | Low | Blindness test reflected only data structures | Test now also checks every static method parameter/return type of `IrstKernel`, `MawsKernel`, `LwrKernel` (`AssertTypeBlind`) plus behavioral blind parity. |
| 10 | Low | LWR on aircraft included its own laser emissions | `SimWorld.EoIr.cs` tracks `laserBusOwnerSlot` for every `LaserEmission` and filters self-owned lasers out of `lwrVisibleLasers`; rich world asserts A's co-mounted LWR never warns while wingman B's does. |

Additional world fix found while exercising the rich test: `BuildRadiantScene` now skips `t == receiverSlot` for all receivers, so an airframe's own nozzle/plume/skin is never evaluated as a threat by its own IRST/MAWS (previously only ordnance receivers skipped self). `ThermalSignatureModel` coasting-skin recovery factor now falls with Mach (`clamp(0.80 - 0.22*(Mach-2.5), 0.35, 0.80)`) with effective area capped at `0.07 m²`.

### Round-2 review fixes (run `ff3ad42b`, outcome `1361`)

| # | Severity | Finding | Resolution |
| --- | --- | --- | --- |
| 1 | Medium | MAWS still allocated duplicate slots for same-frame multi-primitive detections of a new target | Unmatched primitives now cluster against pending same-frame detections within `AssociationGateRad` (strongest return kept) before a free slot is allocated. Test extended with a fresh-state first frame containing two close primitives: 1 active slot, `NextCueToken == 2`, `WindowCount == 1`, strongest irradiance kept. Rich-world warmup MAWS active slots dropped from `4` to `2` with the fix. |
| 2 | Medium | Hybrid guidance did not consume fused auxiliary `t_go`, and `tGo` stayed unrecomputed after track closing-speed fallback | `StepGuided` hybrid Cartesian branch now recomputes `tGo = range / closingSpeed` when falling back to `track.ClosingSpeedMps`, then consumes fused `hybrid.TimeToGoS` whenever valid (also mirrored in the bearing-only branch). Slot `[3]` is only overwritten when the track supplies positive `EstimatedTimeToGoS`; it is never cleared on invalid/zero-`t_go` tracks, so caller-owned optical-expansion `t_go` survives primary lock loss and secondary/datalink fallback. |
| 3 | Medium | `FuseChannels` treated a t_go-only auxiliary slot as a LOS candidate that could win `ActiveSourceSlot` with a zero direction | `FuseChannels` captures auxiliary `TimeToGoS` from valid slot `[3]` samples, then excludes zero/negligible `LosDirWorld` from LOS selection for every slot. A t_go-only bank returns an invalid estimate (`ActiveSourceSlot != 3`); with a real secondary LOS plus auxiliary t_go, the real LOS slot wins and `TimeToGoS` is still fused. |
| 4 | Low | `MawsSpec.Validate` accepted look-down clutter and solar-exclusion values outside documented bounds | Enforced `LookDownClutterFactor` `[0.3, 0.6]` and `SolarExclusionHalfAngleRad` `[3°, 5°]`; validator tests reject `0.2`, `0.7`, `2°`, `6°` and accept boundaries; config test rejects `look_down_clutter_factor: 0.9`. |
| 5 | Low | `LwrSpec.Validate` accepted radiometric bands despite laser-lines-only schema | Enforced nonzero subset of `SpectralBandMask.AllLasers` (`Laser1064|Laser1540|Laser10600`); validator tests reject `MwirCont`, `MwirCont|Laser1064`, `Uvc`, `None`; config test rejects `spectral_bands: [mwir_cont]`. |

### Round-3 review fixes (run `c26257cb`, outcome `1365`)

| # | Severity | Finding | Resolution |
| --- | --- | --- | --- |
| 1 | Medium | Primary-track auxiliary `t_go` persisted stale after lock loss and overrode recomputed `tGo` | Added `GuidanceChannelSample.PrimaryDerived`. `StepGuided` writes slot `[3]` with `PrimaryDerived=true` and `TimestampS=simTimeS` only when `track.EstimatedTimeToGoS>0`; when the track stops supplying `t_go` or loses lock, only that primary-derived slot is cleared, preserving caller-owned slot `[3]`. `FuseChannels` accepts auxiliary `t_go` only with a finite nonnegative `TimestampS` no older than `MaxAuxiliaryTgoAgeS=0.5 s` relative to the newest LOS timestamp; `WriteChannelBankHash` includes `PrimaryDerived`. Test asserts primary-derived slot is cleared on lock loss (fused `TimeToGoS=0`), caller-owned slot survives a valid track without `t_go`, stale aux (`5.0` LOS vs `4.0` aux) is ignored, and `4.7` aux is accepted. |
| 2 | Medium | LWR near-miss scatter rejected occluded paths instead of clamping to `t_occluded` | `LwrKernel` now clamps the scatter point to the actual occluder distance: terrain via `TerrainRaycastLos.HitDistanceM`, horizon via `HorizonLimitM`, dense cloud via `TryFindFirstCloudEntry` (reject only if no entry distance recoverable). Scatter is evaluated at the clamped point with its clear-segment transmittance, receiver distance/miss, local `beta_aer` and receiver LOS check. Test now expects a positive near-miss warning for a wall at 500 m (`5.524e-8 W/m²`) versus `5.524e-4 W/m²` unclamped. |
| 3 | Medium | IRST command state copied/snapshotted but omitted from multi-body hash | `WriteEoIr4D1StateHash` now writes `IrstCommand.Mode`, `CueDirectionWorld` XYZ and `FireLrf` alongside `IrstState`. Rich-world test mutates `FireLrf` alone and `CueDirectionWorld` alone on restored clones and asserts both change the state hash. |
| 4 | Low | Fine-track DIRCM handoff checked geometric occlusion but not dense cloud optical depth | `UpdateDircmCueFromMaws` fine-track camera now rejects `path.Occluded || path.CloudOpticalDepth >= 6.9`. Causal test adds a dense-cloud case installed after early handoff: engagement still starts at tick 30, then releases (`lateEngaged=false`, `lateEmitting=false`) once the cloud is opaque. |
| 5 | Low | `ConfigBaker` truncated fractional MAWS/LWR integer fields | Added `Fields.OptionalInt32`, which rejects fractional or out-of-`int` finite values with `InvalidDataException`; used for `max_threat_slots`, `confirm_hits_k`, `confirm_window_n` and `quadrant_count`. Config test rejects `6.9`, `3.9`, `5.5`, `1e30` (MAWS) and `4.9`, `1e30` (LWR). |

Calibrated defaults (also applied by `ConfigBaker` when keys are omitted): `IrstSpec.SensitivityThresholdWm2 = 8.2e-8`; `MawsSpec.DetectionThresholdWm2 = 0` selects `1.8e-8` (UV-C) or `3.5e-7` (IR); `MawsSpec.FramePeriodS = 0.4` s with `3-of-5` CBII.

## Gate evidence (Release runner, 2026-12-20)

All values below are printed by `Phase4D1PlatformEoIrAndHybridGncTests` (`PHASE4D1_GATES` lines) and asserted in `ModeledRangeLatencyLookDownAndBurnoutGates`, `OrdnanceDynamicsConsumesHybridGncBankAndInsDrift`, `SimWorldCausalMawsToDircmCueingAndPrePostHandoffBurnout`, and `SimWorldZeroAllocAndDeterministicHashParity`:

- **IRST calibrated ranges/threshold (`8.2e-8` W/m²):** AB rear-aspect look-up `98.5 km`; MIL rear-aspect look-up `60.0 km`; head-on subsonic MIL at 3 km altitude `29.0 km`; look-down against warm terrain `32.0 km`, a `46.7%` range reduction (within `40–70%`).
- **UV-C MAWS (`1.8e-8` W/m²):** low-alt small AAM `5.5 km` (`3–8 km` gate); high-alt/SAM `15.0 km` (`8–15 km` gate). Burnout signature: UVC `25.00 → 0.0000 W/sr` (`>134 dB` using the `1e-12` floor, effectively infinite); MWIR `6200.0 → 23.2 W/sr` coasting skin retained.
- **IR staring MAWS (`3.5e-7` W/m², `0.4 s` frame, `3-of-5`):** burning motor `38.25 km` (`15–40+ km`), confirmation latency `2.4 s` at long range (`1.2 s` at closer ranges; both in `1.0–2.5 s`); coasting Mach 3.2 AAM `7.75 km` (`3–8 km`); coasting Mach 4.2 large SAM `10.5 km` (`10–14 km`).
- **Coasting skin signature (MWIR):** AAM Mach `2.5/3.2/4.0` = `14.6 / 23.2 / 36.1 W/sr` (`~14–37 W/sr`); large SAM Mach `4.2` = `46.7 W/sr`; UV-C = `0` for all coasting profiles.
- **Orthogonal INS drift (free-running `ImuIns`, GNSS jammed):** `15 s = 1.13 m (1.12, 0.08)`; `60 s = 18.72 m (18.00, 5.13)`; `300 s = 783.88 m (450.00, 641.84)`.
- **Hybrid midcourse guidance with drift:** jammed yaw command `0.12725 rad/s` vs GNSS-aided twin `0.90893 rad/s` (`cmdDiff = 0.78168`); terminal single-seeker command parity exact (`pitch/yaw` equal to 9 decimals).
- **Hybrid dual-mode fallback:** after primary lock break, slots `[1]`/`[2]` survive, fused channels `2`, active slot `2`, command magnitude `1.10564` (continues guiding).
- **Hybrid fused auxiliary `t_go` consumption:** secondary/datalink fallback with caller-owned slot `[3]` `t_go=1.0 s` (TerminalHz 80) yields `yaw=0.56677 rad/s` at elapsed `0.00000 s`; same bank with `t_go=10.0 s` (MidcourseHz 25) skips the 0.025 s update (`yaw=0.00000`, elapsed `0.02500 s`). Closing-speed fallback (`track.ClosingSpeedMps=500`, geometric closing <=0, range ~502 m) recomputes `tGo≈1.0 s` and yields `yaw=2.15001 rad/s`, elapsed `0.00000 s`. `FuseChannels` on a t_go-only bank returns `Valid=false`; with a real secondary LOS plus auxiliary t_go it reports `ActiveSourceSlot=1` and fused `TimeToGoS=1.0 s`. Ownership/age test: `primaryDerivedClearedOnLockLoss=true callerOwnedPreserved=true staleAuxIgnored=true`.
- **Causal MAWS → DIRCM:** with fine-track camera and clear sky, first engaged at tick `30` (`0.30 s`, first UV-C MAWS frame) and still engaged/emitting after motor burnout (`t > 3 s`); with fine-track camera and a dense cloud deck installed after early handoff, first engaged at tick `30`, then `lateEngaged=false`/`lateEmitting=false`; without fine-track camera, engaged at tick `30` but disengaged/not emitting after burnout timeout; pre-handoff burnout at `0.1 s` before first MAWS frame at `0.3 s` never confirms or engages.
- **LWR near-miss clamp:** wall at 500 m before closest point yields positive near-miss scatter warning `5.524e-8 W/m²`, versus unoccluded closest-point scatter `5.524e-4 W/m²` (ratio `1e-4`).
- **IRST command hash coverage:** restoring the same snapshot then changing only `FireLrf` or only `CueDirectionWorld` produces a different multi-body state hash (`fireLrfDivergence=true cueDivergence=true`).
- **Rich multi-body world warmup:** first laser bus tick `5`, first wingman LWR warning tick `5`, first IR-MAWS confirmation tick `60` (`0.60 s`, `0.2 s` frame, `2-of-3`), first DIRCM emission tick `60` (same tick as confirmation), MAWS active slots `2` at end of warmup (was `4` before same-frame pending clustering); co-mounted LWR on the laser platform stayed silent.
- **Rich world hybrid state after 1,000 measured ticks:** free-running `11.20 s`, INS drift `0.63 m`, fused channels `2`, active slot `1`; `0 B` / `0 Gen-0` over the measured window; twin state hashes equal; clone and snapshot restore hashes equal.
- **Legacy regression output unchanged:** `SARH_CLEAR_SWEPT_CPA_M=4.740330340835578`.

## Verification status

- `dotnet format --verify-no-changes` — passed (only the workspace-loading warning notice; no formatting diffs).
- `dotnet build -c Release --no-incremental` — succeeded, `0 Warning(s)`, `0 Error(s)`.
- Release runner (`Skydwell.XunitRunner.dll SimTests.dll`) — `total=983 passed=979 failed=0 skipped=4` (the four skips are shared-table CSV tests requiring `SKYDWELL_REFERENCE_ROOT`).
- `dotnet build -c Release -p:SimInvariants=true --no-incremental` + runner — `0 Warning(s)`, `0 Error(s)`; `total=989 passed=985 failed=0 skipped=4`.
- Normal Release rebuild after invariant run — succeeded, `0 Warning(s)`, `0 Error(s)`.
- `dotnet run --project SimCli -c Release --no-build -- verify-configs configs/` — `atmospheres=1 terrains=1 config-set-hash=0x0e611e8b752f5590 airframes=3`; `configs/` is untouched.

## Deliberate limits

- `SimWorld.SetOrdnanceNavJammedMask` remains a documented Phase 4D-1 test harness hook pending causal RF L-band GNSS jammer `J/S` modeling.
- IRST look-down uses the single-factor clutter model and warm-terrain range reduction measured above; it is not a full cloud/terrain radiometric transfer model.
- `configs/` reference assets are unchanged; all Phase 4D-1 assets are test/fixture YAML or in-memory definitions.
