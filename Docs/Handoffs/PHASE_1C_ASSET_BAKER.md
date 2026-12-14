# Phase 1C asset baker handoff

The authoring directory contains one YAML document per `.yaml` or `.yml` file. The examples below are exercised by the checked-in synthetic configs. Asset configs are startup inputs. They contain no runtime references to other assets in these two schemas. Airframe role 3 remains reserved until its feature ticket defines a payload.

## YAML schema 1

Use exact snake-case keys. Alternate units spell the same field with a different suffix and are mutually exclusive. Lengths accept `_m` or `_nm`; times accept `_s` or `_ms`; slope angles accept `_rad` or `_deg`. Velocity vectors have `x_mps`, `y_mps`, `z_mps` components. Positions are ENU vectors with `x_m`, `y_m`, `z_m` or their length alternatives. Unknown keys, duplicate keys, aliases, anchors and explicit tags are rejected.

| Role | Required fields | Optional fields |
| --- | --- | --- |
| `atmosphere` | `role`, `origin_altitude_m` | unsigned `seed` (defaults to zero); `wind` sequence of `altitude_m` and `velocity`; `gust` mapping with `min`, `max`, `start_s`, `end_s`, `amplitude` |
| `terrain` | `role`, `min_x_m`, `min_y_m`, `max_x_m`, `max_y_m`, `origin_height_m`, `slope_x_rad`, `slope_y_rad`, `roughness_m`, `material` | none |

Terrain slope angles are converted to rise/run by tangent. Material names exactly match `SurfaceMaterialId`. The loader checks numerical ranges, strictly increasing wind altitudes, and finite terrain and atmosphere parameters.

## Binary role payloads

Both roles use required section 1, schema 1, inside the approved envelope. Every scalar below is little-endian and there is no padding.

- Atmosphere (role 1) starts with f64 origin altitude, u64 seed, u32 gust-present flag (0 or 1), and u32 wind count. Each knot contains four f64 values in altitude, east, north, up order. If present, the gust block contains 11 f64 values in min XYZ, max XYZ, start time, end time, and amplitude XYZ order.
- Terrain (role 2) contains eight f64 values in min X, min Y, max X, max Y, origin height, X rise/run, Y rise/run, and roughness order, followed by one u8 material ID.

The runtime enforces a 16 MiB per-pack limit. File-backed loading on Windows and Linux rejects path traversal, links in listed paths, and distinct names for the same opened file. In-memory loading snapshots caller-owned inputs before validation and hashing. Definitions are returned only after the full set passes validation.

## Commands and review

```text
dotnet run --project SimCli -c Release -- verify-configs configs/
dotnet run --project SimCli -c Release -- bake-configs configs/ artifacts/phase-1-packs
```

The verify command rebuilds twice and checks the packed set. Bake validates before writing, reads the staged output back through the runtime loader, then moves the staged directory into a new destination. `packs.txt` lists the complete set in ordinal path order for the caller to supply to `SimDef.LoadDirectory`. The CLI's no-argument replay entry point is preserved.

Independent review is pending.

## Verification

The Release build completed with zero warnings or errors. Release tests passed 28/28 and a fresh invariant artifact build passed 29/29. The suite recomputed the approved config digests and folds, round-tripped both role payloads, and rejected unsupported versions, malformed packs and invalid YAML. Format verification exited successfully with a workspace-loading warning. The eight isolated analyzer fixtures passed.

Both documented CLI commands printed one atmosphere, one terrain, and config identity 0x1bae951b230c7454 on Windows. The runtime loader rejected two different paths hard-linked to the same baked file. Linux and macOS file-identity implementations were not exercised in this checkout.

## Response to independent review #40

- 1C-001. Normalize a trailing separator before the destination existence check and staging directory calculation. The publish/readback fixture now supplies a trailing separator.
- 1C-002. Validate regular-file type, identity and final path on the opened handle before reading a pack. The Unix open stays relative to the opened root with no-follow flags across each component and uses nonblocking open for the final file. The Windows open rejects a reparse point on the file handle and compares the handle's normalized location with the path under the opened root. The fixture checks the handle gate separately from the earlier path screening.
- 1C-003. The Windows file-handling fixture passed, including regular-file load, hard-link alias rejection, linked path rejection and the direct opened-handle check. The Asset pipeline workflow runs asset tests, config verification and file-handling fixtures on Windows and Ubuntu. The hosted results are recorded below.
- 1C-004. Reject linked YAML inputs and linked authoring directories explicitly. The fixture checks the CLI's exit code and diagnostic for a linked directory.

Windows verification passed 28 Release tests, 29 tests in a fresh invariant build, and the file-handling fixture. Format verification passed with the existing workspace-loading warning. Hosted verification and independent recheck remain pending.

Platform reference points: [Windows final-path API](https://learn.microsoft.com/en-us/windows/win32/api/fileapi/nf-fileapi-getfinalpathnamebyhandlea), [Linux open flags](https://man7.org/linux/man-pages/man2/open.2.html), and [Darwin open flags](https://github.com/apple/darwin-xnu/blob/main/bsd/sys/fcntl.h).

## First hosted run

GitHub Actions run 49320430754 passed all 11 Ubuntu asset tests, config verification and the file-handling assertions, including the FIFO check. The PowerShell job step then inherited the expected native exit code 1 from the final rejection assertion. GitHub cancelled the other matrix jobs on that failure. The harness now explicitly returns success after all assertions and cleanup. The matrix keeps each platform running even when one platform fails. The analyzer fixture workflow passed separately. Hosted matrix rerun remains pending.

## Supported file-backed platforms

GitHub Actions run 49321109989 passed the Windows and Ubuntu asset jobs. Each ran all 11 asset tests, produced config identity 0x1bae951b230c7454, and passed the linked input and regular-file checks. The macOS job remained at the test step without downloadable logs. The project owner scoped file-backed loading and CI to Windows and Linux, so the unverified macOS native path was removed. The in-memory pack reader and hash routines are platform-independent and have no native file-identity dependency. The revised commit still needs hosted verification on the two retained platforms.

### macOS approach retained for future work

The prototype is preserved in Git at `da84439fedbdbf672465aa8d42fe5b37952e4250`. To inspect it locally, run `git show da84439fedbdbf672465aa8d42fe5b37952e4250:SimCore/PackFileIdentity.cs`. The same revision contains the macOS runner and `SimTests/VerifyAssetFileHandling.ps1`.

The prototype held the opened asset root and walked each relative path component with `openat`, using Darwin no-follow flags and nonblocking open for the final component. It checked the opened handle for regular-file mode and used device/inode identity to catch hard-linked aliases. It selected `fstat$INODE64` on x64 and `fstat` on arm64, then used `fcntl(F_GETPATH)` to compare the actual handle path with the expected path before reading.

The [macOS job](https://github.com/metalCrate/skydwell/actions/runs/49321109989/job/151764347755) passed checkout and .NET setup but remained at the asset test step without a downloadable log when macOS was dropped from Phase 1C. There is no confirmed failure cause. In particular, the Darwin native entry points, struct layout and the variadic `fcntl` calling convention remain unverified on Apple Silicon.

For a future restoration, first run a narrowly scoped native smoke test on Apple Silicon, and on Intel if it is in scope. Log architecture and the result of each native operation. Verify a normal file under the root, linked directories, hard-linked aliases, and FIFO rejection with a short timeout. Then run the existing asset test suite, verify the expected config hash, and restore the macOS CI job once those checks pass. Preserve the opened-handle checks used by Windows and Linux.

Darwin flag definitions are documented in the [XNU fcntl header](https://github.com/apple/darwin-xnu/blob/main/bsd/sys/fcntl.h).

## Hosted verification of the revised platform scope

GitHub Actions tested `b1513766383c46740f3dbc9928c498b903c49f0e` and returned **success** for the [Asset pipeline workflow](https://github.com/metalCrate/skydwell/actions/runs/49323906735) and [Analyzer fixtures workflow](https://github.com/metalCrate/skydwell/actions/runs/49323906300). Both supported-platform jobs passed the asset test suite, config verification and the file-handling fixture. This supersedes the pending hosted verification above. The evidence below is from the completed workflow job logs.

[Windows job 151774370461](https://github.com/metalCrate/skydwell/actions/runs/49323906735/job/151774370461)

```text
2026-12-14T15:37:41.6903664Z Passed!  - Failed:     0, Passed:    11, Skipped:     0, Total:    11, Duration: 157 ms - SimTests.dll (net8.0)
2026-12-14T15:37:45.9524064Z atmospheres=1 terrains=1 config-set-hash=0x1bae951b230c7454
2026-12-14T15:37:48.0766116Z atmospheres=1 terrains=1 config-set-hash=0x1bae951b230c7454
2026-12-14T15:37:49.9846459Z Verified trailing slash publication, linked source rejection, and regular pack file policy.
```

[Ubuntu job 151774370923](https://github.com/metalCrate/skydwell/actions/runs/49323906735/job/151774370923)

```text
2026-12-14T15:37:10.6844227Z Passed!  - Failed:     0, Passed:    11, Skipped:     0, Total:    11, Duration: 130 ms - SimTests.dll (net8.0)
2026-12-14T15:37:14.2458913Z atmospheres=1 terrains=1 config-set-hash=0x1bae951b230c7454
2026-12-14T15:37:19.1990503Z atmospheres=1 terrains=1 config-set-hash=0x1bae951b230c7454
2026-12-14T15:37:21.7362463Z Verified trailing slash publication, linked source rejection, and regular pack file policy.
```

The same fixture verifies rejection of hard-link aliases, linked paths and authoring entries, and pack escape at the opened-handle check. On Ubuntu it also verifies FIFO rejection. The recheck candidate adds this evidence only.

## Response to independent recheck #47

- 1C-005. The opened root prefix, including its trailing separator, is compared ordinally on both platforms. This rejects a case-distinct sibling root and avoids treating a partial directory prefix as a match. The relative portion of a Windows file lookup permits case variants. Linux remains ordinal throughout. Manifest keys and the ConfigSetHash canonical ordering remain case-sensitive, and duplicate real files still fail the handle-identity check. The Windows regression test opens a nested pack through alternate directory and extension casing and checks rejection when exact and alternate spellings are listed together.
- 1C-006. Corrected the stale workflow platform sentence in the response to review #40.

Local Windows verification passed 29 Release tests, the file-handling fixture including the direct opened-handle check, and format verification with the existing workspace-loading warning. The earlier hosted Windows and Ubuntu pass is for `b1513766383c46740f3dbc9928c498b903c49f0e`; this follow-up has not been published or run in hosted CI.

## Independent approval

Moldarium recheck #50 approved `fb79b443c7da0d9a79b2617a7123190a794861ba`. The [independent report](review-50-e4a86ecb838545aa8709d87c6f461221.md) accepted the Windows case-compatibility and opened-root checks and the corrected platform documentation. Legacy Windows 8.3 short-name aliases remain a non-blocking compatibility observation. The reviewer used static inspection. The revised Windows case tests and file checks passed locally, while the hosted evidence above applies to the preceding public revision.

Phase 1D subsequently enabled role 3 with a [synthetic airframe schema](../CONTRACTS.md#phase-1d-headless-airframe). The original Phase 1C approval scope remains atmosphere and terrain.
