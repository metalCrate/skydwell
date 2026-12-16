# Automated review

Commit: de8e0237f7b35190f6ae6a253f5fc7b7642e93a4

Model: openrouter/deepseek/deepseek-v4.1-flash-1214 (high)

APPROVED

# Review #329 Recheck — Commit `de8e023`

## Scope

Rechecked findings F1–F3 from review #329 against the supplied diff and current worktree (`de8e0237f7b35190f6ae6a253f5fc7b7642e93a4`):

- **F1** — `RfCulling.FilterEmissions` TwoWayRadar role discrimination
- **F2** — `DlzBaker.FindFirstAndLastHit` stale `nextUpperMiss`
- **F3** — Restored `originAltitudeM` horizon-lift assertion

All three prior findings are resolved.

## Findings

No new findings.

### F1 — Resolved

`SimCore/RfCulling.cs:78-86` adds a role discriminator: `TwoWayRadar` admits only `NoiseJammer`, `DrfmRepeater`, and `PassiveReturn`, counting others under `CulledByRole`. `RfWaveformKind.PassiveReturn = 10` is added to `SimCore/RfContracts.cs:191` and mirrored in `Docs/CONTRACTS.md:612`. `RfCullStats.CulledByRole` is added at `SimCore/RfCulling.cs:13` and populated at `SimCore/RfCulling.cs:171`; `FilterTargets` leaves it at default zero. `Docs/CONTRACTS.md:737` documents the new behavior. `SimTests/RfCullingTests.cs:215-228` exercises PassiveReturn survival, active-waveform culling with `CulledByRole == 1`, and OneWayIntercept acceptance of active waveforms.

### F2 — Resolved

`SimCli/DlzBaker.cs:461` resets `nextUpperMiss = highBound` on every successful hit. This discards any earlier stale miss after hit-miss-hit re-entry, while subsequent misses still update `nextUpperMiss` at `SimCli/DlzBaker.cs:466`. Binary-search callers at `SimCli/DlzBaker.cs:481` and `SimCli/DlzBaker.cs:516` therefore receive a valid upper bracket (or `highBound` when hits continue to the upper endpoint). No dedicated new regression test was added, but the logic is sound and existing DLZ tests pass.

### F3 — Resolved

`SimTests/RfCullingTests.cs:250-255` restores the `originAltitudeM` horizon-lift check: emission #2 at 60 km is culled at zero origin altitude and survives with `originAltitudeM: 2000.0`. This matches the 4/3-Earth horizon calculation (approximately 26 km at 10 m MSL vs. approximately 369 km at 2010 m MSL).

## Evidence

The export has no `.git` metadata, so `git` history/diff commands were unavailable. NuGet restore initially failed due to missing Windows environment variables (`Value cannot be null. (Parameter 'path1')`); supplying standard Windows variables resolved it.

| Command | Exit | Observed result |
|---|---:|---|
| `git log --oneline -3` | 128 | `fatal: not a git repository (or any of the parent directories): .git` |
| `dotnet build -c Release -m:1 -nodeReuse:false --no-restore` (before restore) | 1 | `NETSDK1004` missing `project.assets.json` for all 4 projects |
| `dotnet restore Skydwell.sln -m:1 -nodeReuse:false -v minimal` | 1 | `Value cannot be null. (Parameter 'path1')` due to missing Windows env vars |
| `dotnet restore Skydwell.sln -m:1 -nodeReuse:false -v minimal` (with `ProgramFiles`, `ProgramFiles(x86)`, `ProgramData`, `CommonProgramFiles`, `CommonProgramFiles(x86)`, `PUBLIC`, `ALLUSERSPROFILE`) | 0 | Restored all 4 projects |
| `dotnet build -c Release -m:1 -nodeReuse:false --no-restore` (same env) | 0 | Build succeeded, 0 Warning(s), 0 Error(s) |
| `dotnet test -c Release --no-build -nodeReuse:false` | 0 | Passed: 331, Skipped: 4, Total: 335 (7 s) |
| `dotnet test -c Release -p:SimInvariants=true -m:1 -nodeReuse:false` | 0 | Passed: 333, Skipped: 4, Total: 337 (5 s) |
| `dotnet format --verify-no-changes --no-restore` | 0 | Passed (workspace-loading warning only) |
| `dotnet run --project SimCli -c Release --no-build -- verify-configs configs/` | 0 | `atmospheres=1 terrains=1 config-set-hash=0xff34a221fc8e9829 airframes=1` |

## Verification limits

- No `.git` metadata in the export, so base/diff inspection relies on the supplied diff and current tree contents.
- `SimTests` skips 4 `SharedTableTests`, matching prior review and supplied evidence.
- No live replay or baseline comparison was performed beyond the passing test suite and `verify-configs` hash.

```findings
[]
```
