# Automated review

Commit: e9009194a68435823eb2a5059f28e711397aea87

Model: openrouter/deepseek/deepseek-v4.1-flash-1214 (high)

APPROVED

# Review Handoff — Phase 3F recheck 1 (candidate `e9009194a68435823eb2a5059f28e711397aea87`, base `5700e328bf2a4ad6d734028a238c0339f5f47ad8`)

## Scope

Static re-review of the fix commit for R532-F1..F6 and of any regression introduced by its auxiliary changes (`DispenseChaff` prevalidation, `ChaffObscuration` validation ordering, descriptor-capacity exception, docs). Test files omitted from the inline diff were inspected directly in the exported checkout. No files were modified.

## Findings

None. All prior findings R532-F1..F6 are resolved, and no new blocking issue or regression was found.

### Per-finding verification

- **R532-F1 (latched illuminator deadlock) — resolved.** `SimCore/SarhSeekerKernel.cs` (`SelectIllumination`) now falls through from an unavailable latched emitter to the preferred hint (skipping duplicate `preferred == latched`) and then the first eligible bus emission; it only returns `-1` when nothing is eligible. `SimTests/SarhSeekerTests.cs::KernelLatchedIlluminatorFallsBackWhenUnavailableAndClearsSearchingDeadlock` latches A while `Searching`, removes A, supplies B and a target, and asserts B is selected and lock is acquired on B.
- **R532-F2 (chaff acceptance coverage) — resolved.** Three tests added in `SimTests/SarhSeekerTests.cs`:
  - `ClosedLoopSarhOffAxisResolvedChaffDoesNotBreakLockOrPreventIntercept` spawns non-obscuring chaff 800 m abeam the target after lock and asserts ever-locked, never-lost, target destroyed. (Mis-partitioning as in-cell masking would collapse SINR and fail this test.)
  - `KernelResolvedChaffCompetesThenDopplerGateRejectsItsDeceleratingReturn` acquires a resolved chaff scatterer with unity path loss (own-cloud attenuation excluded), then shifts its velocity so the bistatic path rate moves ~200 m/s inside unchanged geometry and asserts `CulledDopplerGate` + `Coasting`.
  - `ClosedLoopSarhTargetDispensesChaffThroughWorldApiAndBreaksLock` uses production `SimWorld.DispenseChaff` after lock (2 clouds, `releaseSpanS: 0.04`, body-frame ejection, target parent), asserts two `ChaffDeployed` events with `Subject=target`/`Target=cloud`, verifies cloud motion (`FlightTimeS > 0`), asserts seeker reaches `Lost` after dispense with a leg chaff loss `> 1`, and target not destroyed.
  - Existing Leg-1/Leg-2 closed-loop tests remain and now assert the leg-specific first-loss extinction (`Leg1ChaffLossLin > 1`, `Leg2ChaffLossLin == 1` and vice versa).
- **R532-F3 + add-on correction — resolved.** `SarhSeekerSpec` adds `MidcourseDatalinkEnabled` (constructor rejects it with `RequireContinuousIllumination=true`), `FlagsByte` bit 2, `ConfigBaker` parses optional `midcourse_datalink` (default false), `SimDef` accepts bit 2 while rejecting other bits and keeping the 151-byte payload. `SimWorld.Sarh.cs` reads `ordnanceTrackIds`/launcher `slotTracks` only inside `spec.MidcourseDatalinkEnabled && !spec.RequireContinuousIllumination && preferred live && !disabled && trackId != 0`. The legacy barrier-5 `QueryOrdnanceTrackEstimate` path in `SimWorld.Rf.cs` is bypassed for SARH (`continue` on `SarhSeeker`). No other SARH path reads launcher tracker state. Schema/runtime contains no INS/GNSS requirement; `Docs/CONTRACTS.md` and `Docs/ORDNANCE_SCHEMA.md` explicitly state the baseline is a plain passive receiver with flight-state velocity as simulation idealization. `MidcourseDatalinkIsOptInAndOnlyActiveWhenExplicitlyConfigured` checks datalink-off guidance equals kernel `BuildEstimate` at `(Tick-1)*Dt` (consistent with `FlushLifecycleAndLog` incrementing `Tick` after sensors) and datalink-on uses the launcher estimate outside 1500 m then own estimate inside 1500 m.
- **R532-F4 (AngleTracker/EccmFlags ignored) — resolved as documented limitation.** No behavior change; `Docs/CONTRACTS.md` and `Docs/ORDNANCE_SCHEMA.md` now explicitly describe monopulse-style CRLB/glint for all trackers and absence of seeker conical-scan AM / DRFM CCM gating, instructing authors to use `monopulse` with informational flags. Kernel still only reads `MonopulseSlopeKm`, matching the disclosed limitation.
- **R532-F5 (seeker without guidance) — resolved.** `OrdnanceDefinition.SeekerKind` checks `Guidance is null` first; `WithSarhSeeker` throws `ArgumentException` when `Guidance is null`; `ConfigBaker.WriteOrdnance` rejects a `seeker:` block when `guidance` is null; `SimDef.Load` wraps the `WithSarhSeeker` `ArgumentException` into `InvalidDataException` (via the loader's `catch (ArgumentException)`), so a raw tampered unguided pack with a seeker section is rejected. Schema test covers both baker rejection (`includeGuidance:false`) and raw tamper load rejection.
- **R532-F6 (snapshot continuation / rear YAML) — resolved.** `SarhWorldSnapshotScratchHashInvariantsAndZeroAllocation` saves the 25-tick resumed hash, restores the snapshot into the scratch world, asserts restored seeker state equals the live snapshot state, advances 25 ticks again, and compares the resumed hash bit-exactly. Schema test adds positive `require_rear_reference: true` + `rear_reference.antenna` (10.0/0.5/1.2), asserting loaded values and `FlagsByte == 3`.

### Auxiliary changes reviewed for regression

- `SimCore/SimWorld.Soa.cs` `DispenseChaff` precomputes and validates every per-cloud release position/velocity (including rotated ejection and squared speed) before the first mutation, preserving atomicity for extreme finite spans/velocities; mount resolution failure would occur on cloud 0 before any mutation since the same definition is used for all clouds.
- `SimCore/ChaffObscuration.cs` validates all cloud descriptors before the optical-depth cap early return; matches updated contract and tests.
- `SimCore/SimWorld.Rf.cs` now throws on descriptor capacity overflow; reachable capacity is `Entities.Generations.Length`, and non-chaff descriptors plus resolved chaff descriptors cannot exceed it under current invariants (no double-count between in-cell and resolved).
- `Docs/FUTURE_WORK.md` and chaff/boresight contract text were updated consistently with code; no code behavior other than the above changed.

## Verification Limits

The shell tool is unusable in this environment: every `bash` invocation fails before execution with `NtCreateDirectoryObject(...): 0xC0000022` (exit code 3221225794). Therefore I could not independently run `dotnet format`, build, xUnit/invariant tests, `verify-configs`, or `monte-carlo-pk`, and the Lead-reported counts/hashes/digests remain unconfirmed. The verdict is based on direct static inspection of the exported checkout, tests, docs, and the supplied diff; no blocking contradictions or regressions were found.
