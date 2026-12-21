# Phase 4C IIR tracker blind-signal fixes

Status: complete. Round-one independent review returned `changes_requested` on four findings; the three code/contract findings were corrected in `5227178c29e69e3ff459ec8ba1d8116a0476b11b` (which also commits the round-one report), all gates were rerun on that tree, and round-two independent review returned **`approved` with zero findings** (`outcome_id=1509`). The final closure commit is documentation-only and adds the round-two report plus this final status.

## Identity and scope

- Objective: `phase-4c-iir-tracker-fix` (Moldarium event `1492`, user approval `1493`; batches `1496` `c1_blind_highpass_polarity`, `1497` `c2_dualband_invalid_ratio_gate`, `1498` `c3_ncc_scale_decoupled_from_highpass`, `1499` `c4_coast_reacquisition_gate`, `1500` `c5_tests_and_gates`).
- Base: `main@c5857cb` (`Record Phase 4D-2 hardening approval and review reports`). This slice changes only `SimCore/CpuIirRasterizer.cs`, the new `SimTests/Phase4CIirTrackerFixTests.cs`, the existing dual-band expectation in `SimTests/Phase4CIirRasterizerTests.cs`, and `Docs/CONTRACTS.md` (plus this handoff and the eventual independent review report).
- Scope isolation: no entity IDs, primitive tags, flare flags, world truth, `configs/`, `tools/iir-viewer/Program.cs`, `SimCore/SimWorld.Fusion.cs`, `SimCore/TrackerAndFusion.cs`, `SimTests/Phase4D2*.cs`, `dircm_glare`, or `cloud_edge` behavior was changed. The provided ablation CSV was read only; diagnostic ablation reruns used a private temporary copy of the viewer outside the repository.

## Production fixes

| Criterion | Defect at base | Resolution | Regression evidence |
| --- | --- | --- | --- |
| `c1_blind_highpass_polarity` | `HighPass9x9` produced an opposite-sign negative ring around positive cores; `LabelBlobs` gave it `Magnitude=sumAbs` and `Searching/Lost` selected strictly by magnitude. A merged halo around two bright cores can outweigh either positive core. | `LabelBlobs` flags a negative blob with `LocalBackgroundFilter` as `IsRingingHalo` when it touches a positive thresholded pixel unless its raw mean is statistically darker than the local raw-background annulus outside the halo (`maxBlobRadius+1.5 px` to `+7.5 px`): `localAnnulusMean - blobRawMean > 4*sigma*sqrt(1/area + 1/nAnnulus)`. The local annulus and noise-scaled test replace the earlier noisy zero-mean/global-median check. Halo blobs remain in diagnostics but are excluded from `Searching/Lost` acquisition and from `IsGatedCandidate` (locked and coast selection). `RawMomentR2` uses polarity-signed raw contrast, so a genuine cold target on a hot background remains trackable with negative polarity. | `LocalBackgroundHighPassNegativeHaloIsNeverAcquiredAndColdTargetRemainsTrackable`: nominal BLIP/read noise, eight seeds, four frames each. With two bright cores the merged negative halo has `Magnitude≈1.207e-2` versus `≈6.034e-3` per positive core; the halo is flagged in every noisy frame and is never selected (any lock is positive and away from the halo centroid). A cold opaque target on a localized `4000 m²` hot patch (`< half` the frame, so it does not dominate `rawMedian`) acquires with `TrackFluxWm2 < 0` and `IsRingingHalo == false`. |
| `c2_dualband_invalid_ratio_gate` | `SpectralCompatible` returned true for `!blob.SpectralRatioValid`, `SpectralRatio <= 0`, or a non-positive reference, so invalid/negative-flux blobs bypassed `DualBandSpectralGate`. `Searching/Lost` did not apply spectral compatibility. | `SpectralCompatible` now fails closed when `DualBandSpectralGate` is enabled with `prior.HasSpectralReference && prior.SpectralReferenceRatio > 0`: invalid, non-positive or NaN blob ratios are rejected, and valid ratios must lie in `[reference/1.5, reference*1.5]`. `Searching/Lost` acquisition now applies the same check when an active reference exists. `BreakLock`/`ResetTrackState` clears `HasSpectralReference` and `SpectralReferenceRatio` (verified by regression). | `DualBandSpectralCompatibleRejectsInvalidOrNonPositiveRatiosWithActiveReference` covers invalid, zero, negative, NaN, compatible, incompatible, no-reference, zero-reference and dual-band-off cases. `DualBandSearchingAcquisitionRespectsActiveSpectralReferenceAndBreakClearsIt` rejects an SWIR-heavy blob during active-reference search, accepts a compatible target, and verifies clearing after three missing frames. The existing dual-band counterfactual now allows the strict invalid-ratio rejection to break/reacquire across three SWIR-bleed frames, while still requiring target-only tracking and rejecting the ungated flare capture. |
| `c3_ncc_scale_decoupled_from_highpass` | `LabelBlobs` derived `DiameterPx` from the collapsed high-pass area; NCC extraction/evaluation sampled raw `_radBuf` at `max(1, DiameterPx/8)`, so template scale stopped tracking the raw silhouette. | `LabelBlobs` computes a raw-frame silhouette diameter `RawDiameterPx=2*sqrt(2*RawMomentR2)` from polarity-signed raw contrast. `NccSamplingStepPx` uses `max(DiameterPx, RawDiameterPx)` when `LocalBackgroundFilter` is on and preserves the exact legacy `DiameterPx/8` path when LocalBg is off. All template extraction, NCC evaluation and clean-frame EMA adaptation use the helper; an internal `LastNccStepPx` diagnostic exposes the chosen step to tests. | `NccSamplingScaleUsesRawSilhouetteExtentUnderLocalBackground` verifies the raw extent grows with a collapsed high-pass blob, legacy off behavior is unchanged, and an under-LocalBg resolved closing target's `LastNccStepPx` grows by >1.5x over the terminal window. Existing resolved t_go/NCC and closed-loop tests remain green. |
| `c4_coast_reacquisition_gate` | `TrySelectTrackedCandidate` used a rigid 4 px gate while `wasCoasting`; a maneuvering resolved target outside it lost reacquisition, and the point fallback could select a nearby flare or ring lobe. | Coast search now uses `KinematicGatePx + min(0.5*MaxLosRateRadps*t^2, (3/16)*FieldOfViewRad)/IfovRad`, with `t=prior.CoastElapsedS+dt`. `FieldOfViewRad` is the scan half-angle (`IfovRad=2*FieldOfViewRad/64`), so the cap is 3/16 of the half-FOV: 6 px extra at default, maximum gate 10 px. With a valid resolved template, resolved candidates inside the rigid 4 px gate are evaluated first; the expanded gate is used only when none exist there, and coasting never falls back to a point blob or a low-NCC resolved candidate. Polarity memory and DualBand spectral compatibility remain enforced for all coast candidates. | `CoastReacquisitionWidensGateAndRejectsNearbyPointFlareForManeuveringTarget` asserts the 4 px non-coast gate and 10 px saturated coast gate, then drives a locked resolved target with an active spectral reference into coast and renders it 6 px off the stale inertial prediction with a SWIR-heavy flare 2 px from prediction. Reacquisition returns `Locked` on the target at `u≈37.5`, not the flare at `u≈29.4`. The existing MIL flare closed-loop test still records one NCC coast, zero breaks and an `8.41 m` swept CPA intercept; the no-coast counterfactual still misses (`18.23 m`). |

## Invariants and verification

- **Blind/causal only:** every new decision reads `_radBuf`/`_spectralBuf`, high-pass residual pixel masks, blob geometry and the seeker's prior `Gen4IirState`. No entity, primitive tag, flare flag or world truth is read.
- **Zero allocation / determinism:** all new per-frame state is value-type or existing preallocated scratch (`_mask`, `_queue`, arrays); no hot-path allocation was added. The existing warmed 1,000-tick direct and multi-body zero-allocation tests and twin-frame SHA-256/state-hash determinism tests pass unchanged.
- **Moldarium records:** `phase-4c-iir-tracker-fix` batches `1496`–`1500` started; independent review is required before closure. No knowledge record is accepted by this handoff.

### Gate evidence

All gates below were run on the final source tree with normal Release restored afterward:

- `dotnet format --verify-no-changes --no-restore`: exit `0` (only the pre-existing workspace-load warning on stderr).
- `dotnet build -c Release -m:1 -nodeReuse:false --nologo`: **Build succeeded, 0 warnings, 0 errors**.
- Full Release runner (`Skydwell.XunitRunner.dll SimTests.dll`): **discovered/selected `1057`, passed `1053`, failed `0`, skipped `4`**, `xunit_seconds=51.878`, `wall_seconds=51.947`. The four skips are the pre-existing `SharedTableTests` requiring `SKYDWELL_REFERENCE_ROOT`. (One intermediate full run hit a transient `3,272`-byte allocation assertion in the unrelated `MultiBodySoaTests.FailureReplayStreamReceivesNonLethalProximityDetonationWithoutCoreDiskIo`; that test passed alone and the subsequent full run above passed with zero failures.)
- Focused tests: `Phase4CIirRasterizerTests` **25/25 passed**; `Phase4CIirTrackerFixTests` **5/5 passed**.
- `dotnet build -c Release -p:SimInvariants=true -m:1 -nodeReuse:false --nologo`: **0 warnings, 0 errors**; full invariant runner **total `1063`, passed `1059`, failed `0`, skipped `4`**, `xunit_seconds=51.514`, `wall_seconds=51.609`.
- Normal Release rebuilt with `dotnet build -c Release -m:1 -nodeReuse:false --nologo`: **0 warnings, 0 errors**.
- `dotnet run --project SimCli -c Release --no-build -- verify-configs configs/`: **`atmospheres=1 terrains=1 config-set-hash=0x0e611e8b752f5590 airframes=3`** (unchanged).
- `git diff --check`: clean on tracked source/test/docs changes.

### Diagnostic ablation evidence (private temporary viewer copy, not committed)

The provided `tools/iir-viewer/ablation_640.csv` was compared with a private rerun of the unmodified scenario driver against this tree:

| Scenario | Provided baseline hits | Final tree hits |
| --- | ---: | ---: |
| `defensive_evade` | 72 / 128 | 96 / 128 |
| `closing_jet` | 128 / 128 | 128 / 128 |
| `flare_salvo` | 80 / 128 | 88 / 128 |
| `dircm_glare` | 0 / 128 | 0 / 128 |
| `cloud_edge` | 0 / 128 | 0 / 128 |
| **Total** | **280 / 640** | **312 / 640** |

`dircm_glare` and `cloud_edge` outcomes are unchanged. These runs are diagnostic evidence only; no viewer source or generated artifact is part of this commit.

## Independent review

### Round one

- Request `1506`, run `48b07abd341b42fc9c16d0de65ecc1a4`, reviewed candidate `09dd0d2c649fa706314fcf97f509330e4901b854`; outcome `1507`, verdict **`changes_requested`**. Report: [review-1506-48b07abd341b42fc9c16d0de65ecc1a4.md](review-1506-48b07abd341b42fc9c16d0de65ecc1a4.md).
- Finding 1 (high, noisy zero-mean halo test): replaced `rawSignedSum >= 0` with the local annulus mean contrast against `4*sigma*sqrt(1/area+1/nAnnulus)` and added nominal-noise multi-seed regression coverage.
- Finding 2 (medium, global `rawMedian` misclassifies cold targets on localized hot patches): classification now compares the blob raw mean to the local annulus outside the halo; regression uses a hot patch smaller than half the frame.
- Finding 3 (medium, coast cap semantics): `FieldOfViewRad` is the documented half-angle (`IfovRad=2*FieldOfViewRad/64` in `IrSeekerSpec.Validate` and the Gen 4 default comment); the public constant is renamed `CoastReacquisitionUncertaintyHalfFovFraction`, the code comment states the half-angle explicitly, and a regression asserts the default extra gate saturates at 6 px (maximum 10 px total). Contract wording now calls out the half-angle identity and the numeric example.
- Finding 4 (low, pending closure evidence): resolved by re-review and the closure commit after the corrected tree is approved.

### Round two

- Request `1508`, run `797341e744624eebab27c16239042097`, reviewed correction commit `5227178c29e69e3ff459ec8ba1d8116a0476b11b`; outcome `1509`, verdict **`approved`**, findings **none (empty list)**. Report: [review-1508-797341e744624eebab27c16239042097.md](review-1508-797341e744624eebab27c16239042097.md).
- The reviewer confirmed the noisy null-halo classification, localized hot-patch cold-target handling, half-FOV coast cap semantics and the handoff were consistent, with no concrete code, contract or test-fixture defect remaining. Only the procedural closure commit recording this approval and final status remained; this document and the round-two report are that documentation-only closure commit.
