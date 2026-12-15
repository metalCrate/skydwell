# Phase 1S private reference reproduction

On 2026-12-15 the project owner accepted [Phase 1S](PHASE_1S_SHARED_CHECKS.md) and [independent review 206](review-206-8e1e71e4c5824a60a6ed4a9ec3efe0e5.md). The reviewer verified the synthetic case and skip behavior. The private runs below are local evidence.

Aircraft acceptance stays deferred. Keep the P-51D frozen and the F-16A draft. Research stays suspended. Reopen aerodynamic calibration only if a subsequent test demonstrates a concrete shared solver deficiency. A checksum mismatch is a fixture issue.

## Prepare the inputs

Use the repository root in a fresh PowerShell session. The tested baseline is `0703653d99a1483f81600790f2a69a36ea88121d` on Windows with .NET SDK 9.0.302 and the .NET 8 runtime. The [test source](../../SimTests/SharedTableTests.cs) contains the authoritative byte hashes. Use a private directory outside version control or the existing untracked calibration/reference directory.

Extract only the following CSVs, preserving raw bytes. NASA_TP3355_with_source.zip already contains NASA_TP3355_digitized. For NASA_CR158922_selected.zip and F16_reference_additional_data.zip create one folder per archive named after its stem and put the corresponding CSVs directly inside. Do not double-nest directories. No PDFs or supplied scripts are required.

| File relative to SKYDWELL_REFERENCE_ROOT | Rows excluding header | SHA-256 |
|---|---:|---|
| NASA_TP3355_digitized/mach_summary.csv | 12 | `ACD06C78D53C0FBB3A028384DE6737A1A9498AE1C1A11B18B6B47037484D6007` |
| NASA_CR158922_selected/lateral_trace_samples_provisional.csv | 72 | `0FC08ADD8130823A2C68D937F62103DD4DBBFE88E53D3A2D74A3ECC0D0E1D4CE` |
| F16_reference_additional_data/damping_subsonic.csv | 12 | `14F837465F9F344E1A080235E85EC77715666A5F7AD88F320820068F35A3564D` |
| F16_reference_additional_data/longitudinal_control_subsonic.csv | 60 | `0E3DE72EAB0CC3CDAC09F89AF72D7D759D7241D68BD7B54B3CE45E18A473E4C6` |

## Run the checks

Replace calibration/reference with your private root if needed. Stop on any nonzero exit code. Check pass and skip counts even on exit code zero.

```powershell
$env:SKYDWELL_REFERENCE_ROOT = $null
dotnet format --verify-no-changes
dotnet build -c Release
dotnet test -c Release --no-build --filter FullyQualifiedName~SharedTableTests

$env:SKYDWELL_REFERENCE_ROOT = (Resolve-Path calibration/reference -ErrorAction Stop).Path
dotnet test -c Release --no-build --filter FullyQualifiedName~SharedTableTests
dotnet test -c Release --no-build
dotnet test -c Release -p:SimInvariants=true --artifacts-path (Join-Path $env:TEMP ([guid]::NewGuid()))
dotnet run --project SimCli -c Release -- verify-configs configs/
$env:SKYDWELL_REFERENCE_ROOT = $null
```

## Expected and observed on the baseline

| Check | Result |
|---|---|
| Format and Release build | Pass. Format emitted a workspace loading warning. Build had zero warnings and errors. |
| Focused suite without root | 1 synthetic pass, 4 skipped. This does not verify private data. |
| Focused suite with root | 5 passed, 0 skipped. Three separate Mach series, 24 provisional traces, one pitch damping curve and 12 fixed-angle elevator curves plus the synthetic case. |
| Full Release with root | 290 passed, 0 skipped |
| Fresh invariant build with root | 291 passed, 0 skipped |
| Config verification | 1 atmosphere, 1 terrain, 1 airframe, hash `0xff34a221fc8e9829` |

Each reference curve is checked at its knots and 37% into each interval using 12 decimal places for arithmetic comparison. No comparison across configurations or physical accuracy claim follows. Existing allocation, replay hash, RNG and scratch gates passed. No tick or calibration changes.

With a nonempty root, missing inputs fail. Appending one ASCII X to a temporary copy of mach_summary.csv and running only Tp3355OwnReferenceMachSeriesRemainSeparate produced one expected hash failure in Rows. The original files passed again. For a mismatch, use Get-FileHash -Algorithm SHA256 on the affected file and restore the original bytes, including line endings, before investigating numerical behavior.
