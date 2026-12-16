# Automated review

Commit: a753512b866c80f724a92ee0ae9be3eb8fa8b35e

Model: openrouter/deepseek/deepseek-v4.1-flash-1214 (high)

CHANGES_REQUESTED

# Automated recheck — Slice 3E-3 (Recheck 3)

## Scope

Reviewed commit `a753512b866c80f724a92ee0ae9be3eb8fa8b35e` (base `183e04e8c27ecbb5839578f1aa1932d94d1f8d87`) against the supplied diff, `Docs/CONTRACTS.md` Slice 3E-2/3E-3, and the related RF/EW/terrain/test sources.

The six reported fixes from review #427 are present:

- Active onboard seeker updates now query the ordnance's own radar tracks when no launcher binding exists.
- `PlanarTerrainService` state is included in the multi-body hash.
- Ordnance and non-chaff ballistic `RcsProfile` targets are added to `BuildRadarTargetDescriptors`.
- `OverrideAzimuthHalfWidth` allows a commanded zero-width sector.
- Invalid designated tracks in terminal modes produce cued terminal requests rather than relabeled search dwells.
- `Docs/CONTRACTS.md` includes `TimeSinceInterceptS` and `OverrideAzimuthHalfWidth`.

Two concrete defects remain.

## Findings

### 1. Medium — Custom `ITerrainService` state still collides in `ComputeStateHash`

`WriteMultiBodyHash` writes only `rfTerrainIsDefault`, `rfTerrainPath`, the terrain CLR type name, and then `PlanarTerrainService`-specific fields (`SimCore/SimWorld.Soa.cs:733-740`). Any `ITerrainService` implementation other than `PlanarTerrainService` is represented only by its type name. Two instances of the same custom terrain class with different occlusion/height parameters therefore produce identical state hashes even though their RF behavior differs.

This is a residual of the earlier "same-type custom terrain instances" finding: the patch special-cased `PlanarTerrainService` but left the public `SetMultiBodyTerrain(ITerrainService)` path terrain-insensitive for other implementations. A probe with a custom terrain whose `RaycastLos` result differed between two instances returned `sameHash=True`.

### 2. Medium — RWR detections are silently dropped once `pendingEvents` fills

Barrier 3 stages every RWR detection into `pendingEvents`, but the loop stops adding events when `pendingEventCount == pendingEvents.Length` (`SimCore/SimWorld.Rf.cs:621-630`). `pendingEvents` is only sized to `entityCapacity * 6` (`SimCore/SimWorld.Soa.cs:86`), and the drop is silent: unlike `CausalEventRing.TryAppend`, it does not increment `DroppedEventCount`.

A 16-entity world where every platform mounts both a radar and an RWR produced an emission tick with 16 radars emitting at once. Each of the 16 RWRs should produce 15 detections (240 total), but the world emitted only 96 events per emission tick — exactly `16 * 6` — and dropped the rest, despite an event-ring capacity of 4096. Over 3 emission ticks the probe observed `288` events instead of `720`.

## Evidence and commands run

All `dotnet` commands below were run with standard Windows environment variables supplied (`PROGRAMFILES`, `PROGRAMFILES(X86)`, `PROGRAMDATA`, `ALLUSERSPROFILE`, `COMMONPROGRAMFILES`, `LOCALAPPDATA`, `APPDATA`, `USERPROFILE`, `TEMP`, `TMP`); without them NuGet restore fails with the known `path1` error.

- `dotnet restore SimTests/SimTests.csproj -m:1 -nodeReuse:false` — exit `0`; all four projects restored.
- `dotnet build -c Release -m:1 -nodeReuse:false --no-restore` — exit `0`; `0 Warning(s), 0 Error(s)`.
- `dotnet test -c Release --no-build -m:1 -nodeReuse:false` — exit `0`; `Passed: 363, Failed: 0, Skipped: 4, Total: 367`.
- `dotnet test -c Release -p:SimInvariants=true -m:1 -nodeReuse:false --no-restore` — exit `0`; `Passed: 365, Failed: 0, Skipped: 4, Total: 369`.
- `dotnet format --verify-no-changes --no-restore` — exit `0`; printed a workspace-load warning but made no changes.
- `dotnet run --project SimCli -c Release --no-build -- verify-configs configs/` — exit `0`; output `atmospheres=1 terrains=1 config-set-hash=0xff34a221fc8e9829 airframes=1`.

Temporary probes in `/tmp/probe` (outside the worktree):

- Custom terrain hash probe (`TunableTerrain(false)` vs `TunableTerrain(true)`): exit `0`; output `sameHash=True`.
- 16-platform radar+RWR event probe: exit `0`; output `totalRwrEvents=288 maxTickEvents=96 emissionTicks=3`, matching the `6 * entityCapacity` staging cap rather than the expected `16 * 15 = 240` detections per emission tick.

## Verification limits

The worktree export has no `.git` directory, so findings are against the checked-out files and supplied diff rather than `git diff`. All existing claimed builds/tests/format/config checks were independently reproduced successfully. The two findings above are not covered by the existing test suite and were demonstrated by the temporary probes.

```findings
[
  {
    "severity": "medium",
    "title": "Multi-body state hash still collides for same-type custom ITerrainService instances with different behavior",
    "location": "SimCore/SimWorld.Soa.cs:736"
  },
  {
    "severity": "medium",
    "title": "RWR detections are silently dropped when pendingEvents fills at 6 * entityCapacity",
    "location": "SimCore/SimWorld.Rf.cs:621"
  }
]
```
