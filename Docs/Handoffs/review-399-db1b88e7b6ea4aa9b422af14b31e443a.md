# Automated review

Commit: f929a37d586f831700567f5e4bd7f78e8e7d2074

Model: openrouter/deepseek/deepseek-v4.1-flash-1214 (high)

CHANGES_REQUESTED

# Recheck review — Slice 4A F1–F13 fixes

## Scope

Reviewed the supplied diff at commit `f929a37d586f831700567f5e4bd7f78e8e7d2074` (base `c90c5db3d9d793722802ea93834109f48e28ae9e`) against `Docs/CONTRACTS.md`, `Docs/CSHARP_MILSIM_RULES.md`, and the single-body `SimCore` implementations (`SimWorld.cs`, `TerminalLethality.cs`, flight/ordnance/ballistic dynamics).

Files primarily inspected: `SimCore/SimWorld.Soa.cs`, `SimCore/SimWorld.cs`, `SimCore/TerminalLethality.cs`, `SimCore/Contracts.cs`, `SimTests/MultiBodySoaTests.cs`.

All 13 prior findings (F1–F13) are substantively addressed: failed spawns prepare before slot allocation; the multi-body hash/copy paths include TailFlow, Control, full PlayerInput, `ordnancePrevStates`, guidance CmdRate/Initialized, and pending queues; LOS closing speed has the right sign/direction; warhead validation matches `ValidateWarhead`; the replay RNG hash is captured from `random[1]` before `Evaluate`; nonzero same-faction filtering, conditional terrain attachment, phase 6 queuing of events/despawns/replays, stackalloc replay writing, expanded invariant checks, and a measured detonation/replay zero-allocation test are present.

## Findings

1. **Low — Failed dispersed ballistic spawn mutates RNG state.** In `SpawnBallistic`, `BallisticDynamics.Prepare(..., ref random[0])` runs at `SimCore/SimWorld.Soa.cs:244` before `Entities.TryAllocate` at `:245`. When capacity is exhausted and `applyDispersion: true` with `DispersionRad > 0`, the spawn throws `InvalidOperationException` but `random[0]` has already advanced. My probe confirmed the world state hash changes after the failed spawn (`state hash unchanged after failed dispersed spawn = False`). Failed spawns should not alter hashed world state; copy the RNG into a local and commit it only after successful allocation.

2. **Low — Multi-body closing speed combines pre-step positions with post-step velocities.** In `ResolveMultiBodyFuzesAndLethality`, `los` uses `slotPrevPosM` (`SimCore/SimWorld.Soa.cs:430-433`) while `relVel` uses post-step `ordnanceStates[w].VelocityMps` and `airframeStates[t].VelocityMps` (`:435-438`). The canonical single-body path (`TerminalLethality.RunShot`, `SimCore/TerminalLethality.cs:216-221`) computes LOS closure from pre-step velocities (`weaponBefore.VelocityMps`, `velBefore`). Because deposited energy scales with `closingSpeed^2`, the multi-body path systematically differs from the single-body path for accelerating bodies. Relatedly, `:404` derives the segment start time as `ordnanceStates[w].FlightTimeS - Dt` rather than using the already-stored exact `ordnancePrevStates[w].FlightTimeS`, which can introduce floating-point boundary drift against `ArmingDelayS`.

3. **Low — `MultiBodyHashTracksExtendedInputFields` verifies only `GearDown`, while the evidence claims it verifies all F2/F11 fields.** `SimTests/MultiBodySoaTests.cs:339-357` constructs worlds differing only in `PlayerInput.GearDown`. It does not exercise `TailFlow`, `Control`, `CmdRate*`, `GuidanceInitialized`, `ordnancePrevStates`, or pending queues. The implementation does hash those fields (verified by source inspection), but this test would still pass if any of them were dropped from `WriteMultiBodyHash`. Similarly, `InvalidWarheadRejectedAtSpawn` (`SimTests/MultiBodySoaTests.cs:294-309`) tests only 3 of the 6 warhead validation conditions (proximity radius, lethal energy, target radius), not arming delay, frag mass, or cone angle bounds.

4. **Low — The failure-replay test cannot detect the prior F5 RNG-hash regression.** `SimTests/MultiBodySoaTests.cs:265-266` asserts only that the replay `rngStateHash` is nonzero. The old implementation passed `ComputeRngStateHash()` (hash of both 32-byte streams after `Evaluate`) and would still satisfy this assertion. Moreover, the test's detonation has `ratio < 0.4`, so `Evaluate` does not consume `random[1]`; pre- and post-Evaluate hashes of stream 1 are identical, and the both-streams hash is also nonzero. The test should pin the replay hash to `TerminalLethality.ComputeRngHash` of the pre-Evaluate `random[1]` state.

5. **Info — Measured zero-allocation windows still omit the kill/`EntityDestroyed`/`SubsystemDisabled` event branch.** In `MultiBodySoaTests`, the measured loop at `SimTests/MultiBodySoaTests.cs:139-153` ends before interception, and the second measured loop at `:242-246` reaches only the `Kills == None` detonation path (`FuzeTriggered` + replay + despawn). The `SubsystemDisabled`/`EntityDestroyed` queue path at `SimCore/SimWorld.Soa.cs:490-509` is never inside a measured zero-allocation window; only the post-measurement loop in the first test traverses it.

6. **Info — Faction-0 same-faction semantics are undocumented and bypass the F6 filter.** `SimCore/SimWorld.Soa.cs:419` skips targets only when `slotFaction[w] != 0 && slotFaction[t] == slotFaction[w]`. Because every `Spawn*` API defaults `faction = 0`, two entities with the default faction can still damage each other, and an ordnance spawned with owner but default faction does not inherit the owner's faction. The fixed test (`SameFactionAirframesAreImmuneToFriendlyWarhead`) only covers `faction: 1`. If `0` is intentionally a neutral/wildcard faction this should be documented; otherwise the default API still permits friendly fire among same-faction entities.

## Evidence and commands run

- `dotnet test -c Release -m:1 -nodeReuse:false --filter FullyQualifiedName~MultiBodySoaTests` — exit `1`; restore failed with `NuGet.targets(789,5): error : Value cannot be null. (Parameter 'path1')` for all four projects. Same environment limitation as the prior review.
- `dotnet test` could not be used, so I compiled `SimCore/*.cs`, `SimCli/ConfigBaker.cs`, `SimTests/MultiBodySoaTests.cs`, and a small direct-invocation runner with Roslyn `csc.dll` (net8.0 ref assemblies, cached `xunit.assert`/`xunit.core`/`YamlDotNet`) into a temporary directory outside the worktree; compile exit `0` (only CS1701 assembly-version warnings).
- `cd <temp> && dotnet Harness.dll` — exit `0`; observed:
  - `PASS MultiBodyPoolsStepLethalitySnapshotScratchAndZeroAllocate`
  - `PASS FailureReplayStreamReceivesNonLethalProximityDetonationWithoutCoreDiskIo`
  - `PASS FailedSpawnDoesNotLeakEntitySlot`
  - `PASS InvalidWarheadRejectedAtSpawn`
  - `PASS SameFactionAirframesAreImmuneToFriendlyWarhead`
  - `PASS MultiBodyHashTracksExtendedInputFields`
- Compiled and ran `SimTests/TerminalLethalityTests.cs` via a second direct-invocation runner (to check the rewritten `WriteFailureReplay` binary layout) — compile exit `0`, `dotnet Harness2.dll` exit `0`; all 10 Fact/Theory cases passed (`SweptCpa120`, `SweptCpa25`, `Arming`, `FragCone`, `Subsystem`, `FailingShot`, `RunShot`, `Invariance1`, `Invariance2`, `FragLimit`).
- Compiled and ran a targeted probe for the failed-spawn RNG issue — compile exit `0`, `dotnet Probe.dll` exit `0`; observed:
  - `probe: failed spawn threw InvalidOperationException`
  - `probe: state hash unchanged after failed dispersed spawn = False`

## Verification limits

The normal `dotnet restore`/`dotnet test` path remains unavailable in this environment due to the NuGet `path1` failure, so the claimed full 354/356-test and `verify-configs` runs were not independently reproduced. The direct Roslyn harness reproduced the six multi-body tests and ten terminal-lethality tests, but not the full repository suite, `dotnet format`, Release build warnings, or `SIM_INVARIANTS` build.

```findings
[
  {
    "severity": "low",
    "title": "Failed dispersed SpawnBallistic mutates random[0] before capacity check",
    "location": "SimCore/SimWorld.Soa.cs:244"
  },
  {
    "severity": "low",
    "title": "Multi-body closing speed uses post-step velocities with pre-step positions, diverging from TerminalLethality.RunShot",
    "location": "SimCore/SimWorld.Soa.cs:435"
  },
  {
    "severity": "low",
    "title": "Hash test only varies GearDown despite evidence claiming full F2/F11 field coverage",
    "location": "SimTests/MultiBodySoaTests.cs:339"
  },
  {
    "severity": "low",
    "title": "Failure replay test only checks nonzero RNG hash and cannot detect the old both-streams/post-Evaluate hash regression",
    "location": "SimTests/MultiBodySoaTests.cs:266"
  },
  {
    "severity": "info",
    "title": "Measured zero-allocation windows omit the SubsystemDisabled/EntityDestroyed event branch",
    "location": "SimTests/MultiBodySoaTests.cs:242"
  },
  {
    "severity": "info",
    "title": "Default faction 0 bypasses same-faction immunity and faction-0 semantics are undocumented",
    "location": "SimCore/SimWorld.Soa.cs:419"
  }
]
```
