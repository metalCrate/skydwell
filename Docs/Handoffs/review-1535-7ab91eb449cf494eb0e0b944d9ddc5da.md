# Automated review

Commit: 8bb22157c141431ffa5ffa78e45283e64d8a69e1

Model: openrouter/deepseek/deepseek-v4.1-flash-1214 (high)

APPROVED
SCOPE: continue - The correction stays within the authorized Phase 4C files (`SimCore/CpuIirRasterizer.cs`, `SimTests/Phase4CIirTrackerFixTests.cs`, `Docs/CONTRACTS.md`, and the review handoff) and leaves the prohibited files untouched; the F1 correction is in scope, but the procedural closure commit recording final approval/verification and clearing the checkpoint warnings remains outstanding before c5 can close.

## Scope

The supplied incremental diff over `bb1142ffee02e6f3155bcc36f33db196f1bb9109` is limited to the authorized tracker hardening files plus the normalized round-one review handoff. The prohibited files (`dircm_glare`, `cloud_edge`, `SimWorld.Fusion.cs`, `TrackerAndFusion.cs`) are not modified. No scope redirect or escalation is required. Scope cannot close on this technical review alone because the checkpoint/closure record is still pending.

## Findings

No concrete defects were identified in the supplied correction.

The corrected boundary-ring logic in `SimCore/CpuIirRasterizer.cs` preserves the filtered primary lower-quartile/MAD test and no longer forces `bgCount == 0` directly to `ringingHalo`. When the primary test is empty or fails significance, the hot-ambient fallback re-samples the same Chebyshev 3 px outer-boundary ring, excludes the current negative blob and other non-positive labelled blobs, and admits positive `_mask` pixels and unlabelled positive-residual pixels. It computes `localBg` from the raw lower quartile, derives `localSigma` from MAD with `noiseSigma = max(global sigma, localSigma)`, and retains the same `4 * noiseSigma * sqrt(1/area + 1/nSamples)` significance test. This addresses the F1 failure mode where a genuine cold target's hot surround was excluded wholesale. The fallback still fails closed to `IsRingingHalo` when no samples survive or significance is not reached, and the lower-quartile statistic remains conservative for halo/step rings with cold-sky ring samples.

The updated contract text in `Docs/CONTRACTS.md` matches the implemented two-pass behavior.

`StrongColdTargetCenteredInLargeHotPatchIsNotClassifiedAsRingingHalo` in `SimTests/Phase4CIirTrackerFixTests.cs` exercises a cold opaque target in front of a large hot patch, and its final-frame assertion is target-specific: it requires a negative blob near the frame center with small area and asserts `IsRingingHalo == false`. The broad hot-patch rim halo is excluded from that target-specific check by the center/area filter. The first-frame non-ringing witness is broader, but the final specific assertion prevents the F1 regression coverage from being vacuous.

## Verification limits

I inspected only the supplied diff, the contract text included in it, and the review handoff. I did not execute `dotnet format`, Release/SimInvariants builds or test runners, `verify-configs`, zero-allocation/twin-hash checks, or the focused tests, and I did not independently reproduce the reported pass counts or configuration hash. The supplied diff is incremental over `bb1142`, so the earlier hardening changes were not re-audited from their original cumulative diff; this review focuses on the F1 correction and its contract/test coverage.

```findings
[]
```
