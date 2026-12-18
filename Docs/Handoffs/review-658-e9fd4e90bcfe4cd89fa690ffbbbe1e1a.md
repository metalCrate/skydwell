# Automated review

Commit: 568ca0ddc4c82421939d515e9732424ba9262bce

Model: openrouter/deepseek/deepseek-v4.1-flash-1214 (high)

CHANGES_REQUESTED

## Scope and verdict

Independent adversarial review of Phase 3E batch B19 (R2-D-2 per-detection SLB/VGPO guards and world/Pk CCM wiring, completion candidate for audit #26) at `568ca0ddc4c82421939d515e9732424ba9262bce` over base `fc34b31a31304c6bbc00ecd1d822aea828ca6a10`.

The per-detection kernel work is correct and well tested, and the Pk migration preserves behavior/digest. One behavioral regression remains in `SimWorld.Rf` association: a designated track command that supplies `DesignatedTrackId` without `DesignatedTargetHint` silently loses the expected range-rate association and disables the `RangeDopplerConsistency` VGPO rejection in the world. Audit #26 should not be marked fully verified until this is fixed or explicitly handled.

## Findings

### F1 — Medium: `DesignatedTrackId` without `DesignatedTargetHint` silently disables world VGPO range-rate consistency

- **Location:** `SimCore/SimWorld.Rf.cs:821-832`; association inputs at `SimCore/RfContracts.cs:531-532` and command validation at `SimCore/SimWorld.Rf.cs:197-214`.
- **Evidence:** The world computes `expectedRangeRate = ResolveExpectedTrackRangeRate(... DesignatedTrackId ...)`, then sets `hasExpected = designatedHint != default && rawDet.Target == designatedHint`. `SetRadarCommand` validates only numeric/range fields and does not require `DesignatedTargetHint` when `DesignatedTrackId != 0`. On the base commit, the world passed `expectedRangeRate` directly to the batch CCM call using only `DesignatedTrackId`; no hint was required.
- **Impact:** For a legal radar command with a nonzero `DesignatedTrackId` and default `DesignatedTargetHint`, the expected rate is computed but discarded for every detection. Under `RangeDopplerConsistency`, the gate now skips rejection (`hasExpectedRangeRate == false`) and still applies the VGPO Doppler shift, so a VGPO-deceived detection is accepted and steers the track instead of being rejected. This is a silent ECCM regression relative to the prior world behavior; the new test in `SimTests/FrontEndEccmTests.cs:1458-1531` only exercises the kernel directly, so no world integration test catches this path.
- **Correction:** When `DesignatedTargetHint` is default but `DesignatedTrackId != 0`, derive the expected target handle from the designated track (`TrackSlot.LastTargetHint`) and match detections against that handle, or otherwise explicitly reject/document the command combination. Add a world-level test with a designated track (and/or missing hint) plus a VGPO/`RangeDopplerConsistency` case proving the expected rate is associated and the walk-off detection is rejected.

## Verified aspects

- **Kernel semantics (`SimCore/CounterCountermeasureGate.cs:58-210`):** legacy overload still applies batch scalars to every detection; per-detection overload uses each detection's own `AuxGuardPowerRatioLin`, `ExpectedTrackRangeRateMps`, and `HasExpectedTrackRangeRate`. SLB uses only the detection's own guard; VGPO consistency rejects only flagged detections, uses their own expected rate, skips only the consistency rejection when absent, and still applies the Doppler shift and other gates.
- **Validation/atomicity:** new fields are validated finite/non-negative before outcome mutation; negative guard and NaN expected rate throw upfront; legacy fallback validation preserved. Existing manual detections default zero and pass.
- **No serialization/hash impact:** `RfDetection` is transient/scratch only; Pk and world digest/config results are unchanged.
- **Pk wiring (`SimCli/PkEngagement.cs:405-418`):** per-detection overload used; expected rate and flag set on each detection scratch, equivalent to prior batch behavior; Pk digest matches `0xae489b757e6733c4`.
- **Docs:** `Docs/CONTRACTS.md` snippet/narrative, `Docs/design/R2D1_OBSERVABLE_CCM_FIELDS.md`, and checklist candidate rows are consistent with code; #26 remains pending review and is not prematurely marked fully verified. No documented model limitation is challenged: zero world auxiliary guard with no guard receiver model is disclosed and was not a new regression.
- **No production caller of legacy overload:** grep shows only tests and docs reference the six-argument overload; `SimWorld.Rf` and `PkEngagement` use the per-detection overload.

## Independent verification run

- `dotnet test SimTests/SimTests.csproj -c Release --filter "FullyQualifiedName~FrontEndEccmTests"` (with `-p:NuGetAudit=false` due environment cache permissions): **21 passed, 0 failed**.
- Full release standard tests: **487 total, 483 passed, 4 skipped, 0 failed**.
- `SIM_INVARIANTS=true` build/test: **489 total, 485 passed, 4 skipped, 0 failed**.
- `verify-configs configs/`: `airframes=3`, config-set hash `0xf2e7be50c99d562e` (matches).
- `monte-carlo-pk`: 19 scenarios, 3800 trials, 76000 dwells, outcome digest `0xae489b757e6733c4` (matches), allocation gate PASS, timing gate PASS (835.4 ms).
- `dotnet format --no-restore --verify-no-changes`: no changes reported (normal restore-inclusive format failed on the environment's read-only NuGet vulnerability cache, not repository content).

## Verification limits

- The exported checkout is read-only for source; no code changes were made.
- Environment blocked NuGet vulnerability-data cache writes, so builds were run with `-p:NuGetAudit=false`.
- No world-level VGPO integration test exists in the candidate, which is why the F1 association regression is established by static review rather than a failing test.
