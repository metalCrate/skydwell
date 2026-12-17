# Automated review

Commit: 5700e328bf2a4ad6d734028a238c0339f5f47ad8

Model: openrouter/deepseek/deepseek-v4.1-flash-1214 (high)

CHANGES_REQUESTED

## Scope

Reviewed candidate `5700e328bf2a4ad6d734028a238c0339f5f47ad8` against base `2f975eaed8b3d374b944e80264ef0481b33e5e92` for Phase 3F Slices 3F-2/3F-3: SARH schema/spec/kernel, `SimWorld`/SoA integration, unified 3F-1 chaff wiring, reference config/docs, and tests. Because the supplied diff omitted `SimTests/*`, I inspected those files directly, including `SimTests/SarhSeekerTests.cs`, `SimTests/ReferenceConfigTests.cs`, and existing 3F-1 chaff tests. No files were modified.

## Findings

### 1. Medium — Latched illuminator selection does not fall back and can permanently deadlock `Searching`

**Locations**
- `SimCore/SarhSeekerKernel.cs:346-390` (`SelectIllumination`)
- `SimCore/SarhSeekerKernel.cs:117-121`, `239` (miss paths use `prior`/`latched`)
- `SimCore/SarhSeekerKernel.cs:393-417` (`AdvanceMiss`)

**Evidence**
- `SelectIllumination` returns `-1` immediately when `latched != default` and no matching eligible emission exists, without trying `preferred` or the first eligible bus emission. Its XML documentation and `Docs/CONTRACTS.md:592` both describe “latched emitter if still eligible, else preferred launcher hint, else first eligible bus emission.”
- `EvaluateSarhSeeker` sets `latched.Illuminator = emission.Emitter` even when no target is detected.
- `AdvanceMiss` for `Searching` returns `prior with { Phase = Searching }`, preserving `Illuminator`; `clearLatch` is never passed as `true` anywhere in the kernel. A seeker that has seen any valid illumination dwell without acquiring a target therefore never clears its latch in `Searching`.

**Impact**
- A temporary emitter shutdown, mode change to ineligible, or replacement by another eligible/preferred illuminator leaves the seeker unable to evaluate targets until it first locks and later reaches `DropThresholdS`.
- Single-radar closed-loop tests pass because the original latched emitter remains continuously eligible, so they do not expose this state-machine failure.

### 2. Medium — Required chaff acceptance coverage is missing or indirect

**Locations**
- `SimTests/SarhSeekerTests.cs` (kernel and closed-loop chaff tests, especially `KernelUsesUnifiedChaffExtinction...` and `ClosedLoopSarhLeg1...`/`Leg2...`)
- `SimTests/SarhSeekerTests.cs:1037-1050` (`SpawnChaffCloud`)
- `SimTests/SarhSeekerTests.cs` (`RunSarhScenario`)

**Evidence**
- No SARH test exercises the Section 6 gate requiring a clear LOS with non-obscuring off-axis chaff to succeed, nor a Doppler-gated/resolved chaff rejection scenario where the target is still detected.
- Closed-loop chaff tests create clouds by directly calling `SpawnBallistic` with zero velocity, bypassing `DispenseChaff`; they do not exercise dispenser validation, ejection velocity, or moving-cloud `ChaffDeployed` wiring through the SARH path.
- Closed-loop assertions check only `Leg1ChaffLossLin > 1.0` / `Leg2ChaffLossLin > 1.0` and the other leg equals `1.0`; they do not assert `CulledPower`, detection outcome after chaff clears, or that a resolved cloud appears as a competing descriptor to the seeker.

**Impact**
- The strongest physical claims for 3F-2/3F-3 tandem chaff behavior rest on unit tests of the kernel/helper geometry rather than an end-to-end dispenser-to-seeker test. A regression in target-pool partitioning or resolved-cloud competition could pass the current closed-loop tests.

### 3. Low — Non-continuous SARH `trackId` behavior contradicts the documented contract and is untested

**Locations**
- `SimCore/SimWorld.Sarh.cs:88-112` (midcourse datalink branch)
- `SimCore/TrackerAndFusion.cs:220` (`trackId == 0` returns invalid)
- `Docs/CONTRACTS.md:588,596`
- `SimCli/ConfigBaker.cs` / `SimTests/SarhSeekerTests.cs`

**Evidence**
- `Docs/CONTRACTS.md:588` states that for SARH, `BindOrdnanceToLauncherTrack` records only a preferred-illuminator hint and “`trackId` is ignored and may be zero.”
- `SimWorld.Sarh.cs` stores the supplied `trackId` and, when `RequireContinuousIllumination=false`, passes it to `TrackerAndFusion.QueryOrdnanceTrackEstimate`. That method returns default for `trackId == 0`, so a non-continuous SARH bound with the documented-allowed zero track obtains no midcourse datalink.
- No test sets `requireContinuousIllumination: false`, exercises `HandoffRangeM` handoff, or verifies the datalink branch.

**Impact**
- Non-continuous SARH users following the documented zero-track binding can silently lose midcourse guidance; the midcourse branch is otherwise unverified.

### 4. Low — Seeker receiver `AngleTracker` and `EccmFlags` are parsed and stored but ignored by the SARH kernel

**Locations**
- `SimCore/SarhSeekerKernel.cs` (`EvaluateTarget`, CRLB/pd section around lines 690-760)
- `SimCore/SarhSeekerSpec.cs` / `SimDef` / `ConfigBaker`

**Evidence**
- The kernel always uses `frontEndConfig.MonopulseSlopeKm` for angle variance and never reads `spec.Receiver.AngleTracker` or `spec.Receiver.EccmFlags`.
- There is no seeker CCM gate for conical-scan AM or DRFM interactions; conical-scan and monopulse SARH specs therefore produce identical angle measurement behavior.
- This is not stated as a limitation in `Docs/CONTRACTS.md` or `Docs/ORDNANCE_SCHEMA.md`.

**Impact**
- A YAML asset declaring `angle_tracker: conical_scan` or ECCM capabilities gets no corresponding seeker effect. This is a modeling/documentation gap rather than a parser failure, but should either be implemented at the required level or explicitly declared out of scope.

### 5. Low — Schema accepts an inline `seeker:` block without `guidance:` and reports it as SARH

**Locations**
- `SimCli/ConfigBaker.cs:524-600` (`WriteOrdnance` guidance/seeker parsing)
- `SimCore/OrdnanceDefinition.cs:174-198` (`SeekerKind`)
- `Docs/ORDNANCE_SCHEMA.md` (`seeker:` on an ordnance role)

**Evidence**
- `guidance` is read via `fields.OptionalMapping("guidance")`; the `seeker` block is parsed independently and no check requires `guidance != null`.
- `OrdnanceDefinition.SeekerKind` checks `SarhSeeker is not null` before checking `Guidance is null`, so an unguided ordnance with a baked seeker section reports `SemiActiveRadar`.
- Runtime SARH updates are only reached for guided ordnance, leaving such an asset misclassified and inert.

**Impact**
- Malformed or accidental seeker sections can bake/load successfully instead of failing closed, undermining schema strictness. `ConfigBaker` should reject a seeker block unless guidance is present (or document and consistently handle the combination).

### 6. Low — Snapshot continuation assertion and rear-reference YAML round-trip coverage are incomplete

**Location**
- `SimTests/SarhSeekerTests.cs` (`SarhWorldSnapshotScratchHashInvariantsAndZeroAllocation`, snapshot restore section)
- `SimTests/SarhSeekerTests.cs` schema test

**Evidence**
- The snapshot test comment says “Restore snapshot and compare a resumed continuation bit-exactly,” but after `TryRestoreSnapshot` it only asserts the restored seeker state equals `liveState`; it does not advance the restored world or compare the resumed continuation hash.
- The schema test covers valid YAML without `rear_reference`, and rejecting `require_rear_reference: true` without an antenna, but does not round-trip a valid populated `rear_reference.antenna` block.

**Impact**
- Restore equality is partially rather than end-to-end demonstrated, and the optional rear-reference YAML encoding is not directly validated.

## Areas Checked Without Additional Findings

- Bistatic received-power budget, endpoint-local bistatic RCS query, Leg-1/Leg-2 LOS/chaff/atmosphere/terrain handling, and Doppler `-pathRate/lambda` sign convention appear consistent with the documented formulas.
- Pure `RequireContinuousIllumination=true` path does not consult launcher `TrackSlot`; it uses the RF emission bus and physical descriptors.
- Unified chaff cloud scratch is built once per sensor tick and forwarded to the SARH kernel; in-cell chaff RCS is added to SINR and resolved clouds can be appended as competing descriptors with own-cloud exclusion.
- `SarhSeekerSpec` validation, optional ordnance section `7` (`flags=1`, version `1`, 151-byte payload), schema bump to `13`, SoA state copy/hash/clear paths, and reference-config value assertions are present and statically consistent.
- `ReferenceConfigTests` asserts the loaded SARH receiver/spec values, not only presence or hash.

## Verification Limits

Independent build, formatting, test, invariant, config-hash, Monte Carlo, and closed-loop execution could not be performed in this environment: every `bash` invocation failed before command execution with an MSYS/Git fatal error (`NtCreateDirectoryObject(...): 0xC0000022`, exit code `3221225794`). Therefore the lead-reported format/build/test counts, hashes, Monte Carlo digest, and closed-loop engagement results remain unverified; this review is based on direct static inspection of the checkout and tests only.
