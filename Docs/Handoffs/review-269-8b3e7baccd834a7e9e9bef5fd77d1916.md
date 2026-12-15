# Automated review

Commit: 9b30e0a776f22c1f646fbf9d4b3b35a912591787

Model: openrouter/deepseek/deepseek-v4.1-flash-1214 (high)

CHANGES_REQUESTED

# Recheck Handoff — Phase 2I Terminal Lethality (`9b30e0a776f22c1f646fbf9d4b3b35a912591787`)

## Scope

Rechecked the supplied diff against the disposable worktree. The five findings from review 265 are addressed at the surface level: `SimWorld.ResolveFuzesAndLethality` is no longer an empty stub, automatic replay emission is wired through `ConfigureLethalityMonitor`, `rngStateHash` is populated, `weaponBefore`/`weaponAfter` and the full documented `SKYDWELL_REPLAY_V1` layout are written, `SimMath.SafeCos` replaces direct `Math.Cos`, the 300 m/s floor is removed, and tests cover deterministic dump bytes and successful-shot non-emission.

However the new implementation introduces snapshot/replay divergence and emits failure replays for the wrong segment, and it performs file I/O and heap allocations inside the `AdvanceSteps` hot path. It needs changes before approval.

## Findings

1. **High — Lethality monitor state is not included in snapshots, scratch copies, or the state hash.** `SimWorld.CopyTo` (`SimCore/SimWorld.cs:487`) omits `prevOrdnanceState`, `warheadConfig`, `failureReplayPath`, `lethalityResolved`, `prevClosingSpeedMps`, `hasPrevClosingSpeed`, and `LastLethalityOutcome`. `ComputeStateHash` (`SimCore/SimWorld.cs:520`) also omits them, and guided snapshot schema remains `9`. Capturing/restoring a monitored world (or `CloneForScratch`) silently disables future fuze resolution and invalidates `prevOrdnanceState`, so replay continuation can stop producing events and consuming `random[1]` while the before-restore state hash was considered valid. This breaks the replay/snapshot parity invariant for the new feature.

2. **Medium — Automatic failure replay is emitted one tick after the CPA and contains the post-pass segment, not the failing segment.** The trigger at `SimCore/SimWorld.cs:395` waits for the closing speed at the *start* of a later tick to become `<= 0`. The `outcome`, `weaponBefore`, `weaponAfter`, and `targetStart`/`targetEnd` written to the replay (`SimCore/SimWorld.cs:400-413`) therefore describe the next segxment after the actual CPA, not the segment in which the shot passed CPA. If stepping ends immediately after the passing tick, no dump is emitted at all. This partially defeats the purpose of the failing-shot replay and is not caught by the new test, which only asserts file existence.

3. **Medium — `WriteFailureReplay` performs heap allocation and blocking file I/O inside the simulation tick.** `ResolveFuzesAndLethality` is called from `AdvanceSteps` (`SimCore/SimWorld.cs:268`) and calls `WriteFailureReplay` (`SimCore/SimWorld.cs:400`), which invokes `Path.GetDirectoryName`, `Directory.CreateDirectory`, `new FileStream`, and `new BinaryWriter` (`SimCore/TerminalLethality.cs:239-246`). This violates the hot-path zero-allocation and no-I/O contract in `Docs/CSHARP_MILSIM_RULES.md`; an `IOException` would now abort advancing the world. The existing allocation gates do not cover a configured lethality monitor, so this branch is untested.

4. **Low — Detonation events still use fabricated, non-live entity handles.** `SimCore/SimWorld.cs:364-393` creates `CausalEvent` records with `new EntityHandle(1)` and `new EntityHandle(2)` (raw values with generation `0`), which are not allocated from `EntityPool` and can never satisfy `IsAlive` because pool generations start at `1`; they can also be out of range for worlds with `entityCapacity < 3`. Only one `SubsystemDisabled` event is emitted even when several subsystems are killed, and no entity/subsystem state is actually changed. This is a residual part of the prior fake-handle finding.

5. **Low — Failure replay exports events from `Entries[0..Count)` rather than the logical ring contents.** `SimCore/SimWorld.cs:412` passes `Events.Entries.AsSpan(0, Events.Count)` to `WriteFailureReplay`. `CausalEventRing` stores the head at `Events.Head`; after any `Drain`, `[0..Count)` contains stale/default entries and misses the real events. It also exports every world event rather than only events belonging to the failing shot, so unrelated events can appear in the dump.

6. **Low — `rngStateHash` has inconsistent, collision-prone semantics between callers.** `EvaluateShotAndDumpOnFailure` computes `rng.State0 ^ rng.State1` (`SimCore/TerminalLethality.cs:188`), whereas the world path writes the SHA-256-folded `ComputeRngStateHash()` (`SimCore/SimWorld.cs:347`). The same `rngStateHash` field therefore means different things depending on producer, and the XOR is not a faithful replay state digest.

7. **Low — New tests do not cover the replay payload or monitored snapshot parity.** `SimTests/TerminalLethalityTests.cs:132-197` verifies deterministic bytes and only the first few header fields; it does not parse `weaponBefore`/`weaponAfter`, outcome fields, event count or reason, and `SimTests/TerminalLethalityTests.cs:204-264` checks only that a file exists. Neither test would detect findings 1–6 (wrong-tick outcome, ring `Head`, hardcoded handles, snapshot loss, or hot-path allocation).

## Evidence

Commands run:

- `ls -la; git log --oneline -3; git status --short` — exit code `128`:
  - `fatal: not a git repository (or any of the parent directories): .git`
  - No `.git` metadata in the export, so the diff could not be checked against the stated base/commit via Git.
- `grep -rn "ResolveFuzesAndLethality\|ConfigureLethalityMonitor\|WriteFailureReplay\|ComputeRngStateHash\|EvaluateShotAndDumpOnFailure" --include=*.cs .` — exit code `0`; confirmed wiring points and the two new test call sites.
- `grep -rn "class CausalEventRing\|struct CausalEvent\|Entries" SimCore --include=*.cs` and `cat SimCore/CausalEventRing.cs` — verified ring uses `Head`/`Count` and `Drain` advances `Head`.
- `grep -rn "\.Drain(" --include=*.cs .` — only test drains; `SimWorld` events remain public-drainable, so the `Head` bug is reachable in consumers/tests.
- `dotnet --version; dotnet build Skydwell.sln -c Release --nologo` — exit code `1`:
  - `C:\Program Files\dotnet\sdk\9.0.302\NuGet.targets(789,5): error : Value cannot be null. (Parameter 'path1')` for all four projects.
  - `0 Warning(s)`, `4 Error(s)`.

Read `SimCore/SimWorld.cs`, `SimCore/TerminalLethality.cs`, `SimCore/SimMath.cs`, `SimCore/CausalEventRing.cs`, `SimCore/Contracts.cs`, `SimCore/EntityPool.cs`, `SimTests/TerminalLethalityTests.cs`, `Docs/CONTRACTS.md`, `Docs/ROADMAP.md`, `Docs/CSHARP_MILSIM_RULES.md`, and `BannedSymbols.txt`.

## Verification Limits

- `dotnet build` could not complete because NuGet restore fails in this export with `Value cannot be null. (Parameter 'path1')`. Consequently `dotnet test`, `SimInvariants`, `dotnet format`, and `verify-configs` were not run, and the supplied test counts could not be independently reproduced.
- No Git metadata exists in the export, so base/commit diff verification and replay-digest invariance could not be independently checked.
- Findings 1–6 were established by static inspection of the source.

```findings
[
  {
    "severity": "high",
    "title": "Lethality monitor config and per-shot state are omitted from CopyTo, CloneForScratch, ComputeStateHash, and snapshot compatibility, breaking replay continuation",
    "location": "SimCore/SimWorld.cs:487"
  },
  {
    "severity": "medium",
    "title": "Automatic failure replay is emitted one tick after CPA using the post-pass outcome and segment, and can be missed if stepping stops after the passing tick",
    "location": "SimCore/SimWorld.cs:395"
  },
  {
    "severity": "medium",
    "title": "WriteFailureReplay performs heap allocations and blocking file I/O inside AdvanceSteps, violating the hot-path zero-allocation contract",
    "location": "SimCore/TerminalLethality.cs:239"
  },
  {
    "severity": "low",
    "title": "Detonation CausalEvents use hardcoded non-live entity handles, emit at most one subsystem event, and do not update entity state",
    "location": "SimCore/SimWorld.cs:364"
  },
  {
    "severity": "low",
    "title": "Failure replay serializes Events.Entries[0..Count) ignoring CausalEventRing.Head and includes unrelated world events",
    "location": "SimCore/SimWorld.cs:412"
  },
  {
    "severity": "low",
    "title": "rngStateHash uses weak XOR in EvaluateShotAndDumpOnFailure versus SHA-256 ComputeRngStateHash in SimWorld",
    "location": "SimCore/TerminalLethality.cs:188"
  },
  {
    "severity": "low",
    "title": "Tests verify only header fields and file existence, not replay outcome/weapon payload, ring events, hardcoded handles, or monitored snapshot parity",
    "location": "SimTests/TerminalLethalityTests.cs:132"
  }
]
```
