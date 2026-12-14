# Phase 0B implementation handoff

Candidate 073fa59852f0fbc4e6333f1991944480f0eeb51e. Author Codex. Independent review pending. Phase 0A approval is recorded in Moldarium event 13.

## Verification

Windows x64, SDK 9.0.302, runtime .NET 8.0.25, default CPU feature configuration. The replay fixture compares digests within one process on the same runner.

| Command | Result |
| --- | --- |
| dotnet format --verify-no-changes | Passed with a workspace-loading warning. |
| dotnet build -c Release | Passed with zero warnings and errors. |
| dotnet test -c Release --no-build | 9 passed. |
| dotnet test -c Release -p:SimInvariants=true --artifacts-path artifacts/invariants-final | 10 passed with fresh local artifacts. Hosted CI has not run. |
| dotnet run --project SimCli -c Release | 120 ticks. SHA-256 61FDF05D1D20D9A578A8F9C799C339380A41F6002088B557BF443561EAC5EFED. |

Each analyzer case ran dotnet build SimTests/AnalyzerFixtures/<case>/<case>.csproj -c Release. Clean exited 0 without diagnostics. Linq, Random, Clock and ExplicitConcat exited 1 with RS0030. Interpolation exited 1 with SKY001. Add and AddAssign exited 1 with SKY002.

Both allocation runs measured 1,000 warmed steps at 0 bytes per step with 0 Gen 0 collections. The allocating control measured 152 bytes in each run.

No calibration assets changed. Domain phases are no-op scaffold hooks. The namespace ban alone did not catch the Where fixture, so the active ban list includes explicit Enumerable.Where entries. Vector, quaternion and handle accessors use read-only properties to satisfy CA1051 while preserving documented names and values.

## Author response to independent review #15

The reviewed implementation was `073fa59852f0fbc4e6333f1991944480f0eeb51e`. All five findings remain open pending independent recheck of this response.

| Finding | Author response and evidence |
| --- | --- |
| 0B-001 | The proposed solution parser failure did not reproduce on Windows x64 with SDK 9.0.302 and runtime 8.0.25. Explicit solution-level Release build and test commands succeeded before and after the changes. The solution file is unchanged. |
| 0B-002 | `dotnet msbuild SimCore.Analyzers/SimCore.Analyzers.csproj -target:ResolvePackageAssets -getItem:ResolvedAnalyzers` returned both the common and C# authoring analyzers from the transitive `Microsoft.CodeAnalysis.Analyzers/3.3.4` package. The project already sets `EnforceExtendedAnalyzerRules` and supplies both release files. The package references are unchanged. |
| 0B-003 | Added a PowerShell verifier and a GitHub Actions job that run each fixture as an isolated Release build. The clean control passed without analyzer diagnostics. Linq, Random, Clock and ExplicitConcat failed with RS0030, Interpolation failed with SKY001, and Add and AddAssign failed with SKY002. Hosted execution remains unverified. |
| 0B-004 | Slot retirement is explicit in the Phase 0B handle contract and prevents stale handles from becoming valid again. A new test forces generation exhaustion, checks stale handles, and verifies that allocation skips the retired slot. Pool behavior is unchanged. |
| 0B-005 | Contracts require finite inverse-trig inputs and keep invalid state visible to invariant checks. A new test covers roundoff clamping, zero-length normalization, the division fallback and non-finite normalization input. Math helper behavior is unchanged. |

`dotnet build Skydwell.sln -c Release --no-restore` succeeded with zero warnings and errors. `dotnet test Skydwell.sln -c Release --no-build --no-restore` passed 11 tests. `dotnet format Skydwell.sln --verify-no-changes --no-restore` exited zero with a workspace-loading warning. `pwsh -NoProfile -File SimTests/AnalyzerFixtures/Verify.ps1` passed all eight cases. `dotnet test Skydwell.sln -c Release -p:SimInvariants=true --artifacts-path artifacts/phase-0b-review-15-invariants -p:NuGetAudit=false` used fresh artifacts and passed 12 tests, including non-finite state rejection. Both test runs measured 0 bytes per step and 0 Gen 0 collections, with a 152-byte allocating control.

## Solution-header follow-up to recheck #17

Removed the blank first line so the UTF-8 BOM sits directly before the solution format header. The transcript below is from the normalized working tree. Absolute checkout paths were replaced with `<checkout>`. The analyzer fixture run was local.

```text
Phase 0B solution-header verification (2026-12-14T12:56:30+01:00)
Header bytes: EFBBBF4D6963726F736F6674
SDK: 9.0.302
dotnet build Skydwell.sln -c Release --no-restore -t:Rebuild
  SimCore.Analyzers -> <checkout>\SimCore.Analyzers\bin\Release\netstandard2.0\SimCore.Analyzers.dll
  SimCore -> <checkout>\SimCore\bin\Release\net8.0\SimCore.dll
  SimCli -> <checkout>\SimCli\bin\Release\net8.0\SimCli.dll
  SimTests -> <checkout>\SimTests\bin\Release\net8.0\SimTests.dll

Build succeeded.
    0 Warning(s)
    0 Error(s)

Time Elapsed 00:00:03.85

Workload updates are available. Run `dotnet workload list` for more information.
dotnet test Skydwell.sln -c Release --no-build --no-restore
Test run for <checkout>\SimTests\bin\Release\net8.0\SimTests.dll (.NETCoreApp,Version=v8.0)
VSTest version 17.14.1 (x64)

Starting test execution, please wait...
A total of 1 test files matched the specified pattern.

Passed!  - Failed:     0, Passed:    11, Skipped:     0, Total:    11, Duration: 190 ms - SimTests.dll (net8.0)

Workload updates are available. Run `dotnet workload list` for more information.
pwsh -NoProfile -File SimTests/AnalyzerFixtures/Verify.ps1
Clean passed without analyzer diagnostics.
Linq failed as expected with RS0030.
Random failed as expected with RS0030.
Clock failed as expected with RS0030.
ExplicitConcat failed as expected with RS0030.
Interpolation failed as expected with SKY001.
Add failed as expected with SKY002.
AddAssign failed as expected with SKY002.
```

## Hosted analyzer fixture verification

GitHub Actions ran the Analyzer fixtures workflow on Windows for commit `17b161eeb27b4358e7d1d3efb73e4971fafdcdfb` and returned **success**. The Verify isolated analyzer builds step also returned **success**. This hosted result supersedes the earlier local-only verification status above.

- [Workflow run 49282220512](https://github.com/metalCrate/skydwell/actions/runs/49282220512)
- [Job 151627704234](https://github.com/metalCrate/skydwell/actions/runs/49282220512/job/151627704234)

Selected lines from the hosted job log follow.

```text
2026-12-14T12:06:06.0203253Z dotnet-install: .NET Core SDK with version '8.0.428' is already installed.
2026-12-14T12:06:28.0567826Z Clean passed without analyzer diagnostics.
2026-12-14T12:06:29.3958125Z Linq failed as expected with RS0030.
2026-12-14T12:06:30.5126569Z Random failed as expected with RS0030.
2026-12-14T12:06:31.6493378Z Clock failed as expected with RS0030.
2026-12-14T12:06:32.7975382Z ExplicitConcat failed as expected with RS0030.
2026-12-14T12:06:33.8122621Z Interpolation failed as expected with SKY001.
2026-12-14T12:06:34.9003913Z Add failed as expected with SKY002.
2026-12-14T12:06:35.9904663Z AddAssign failed as expected with SKY002.
```

## Evidence for independent disposition of the remaining review #15 findings

Recheck #24 accepted the header normalization and the hosted fixture result. This section brings the unchanged contract and source evidence into the review diff for the findings that predate that narrower recheck.

- **0B-002.** The analyzer project sets EnforceExtendedAnalyzerRules and includes both release-tracking files. The MSBuild probe below shows both analyzer assemblies under the transitive Microsoft.CodeAnalysis.Analyzers package, version 3.3.4. The present enforcement claim does not depend on a direct package reference. Transitive dependency fragility can remain a separate maintenance observation.
- **0B-004 and 0B-007.** Docs/CONTRACTS.md, Phase 0B scaffold contract, Handles row explicitly requires the pool to “retire a slot on generation exhaustion.” SimCore/EntityPool.cs declares the backing storage as `internal uint[] Generations { get; }`. SimCore/SimCore.csproj exposes internals to SimTests through `<InternalsVisibleTo Include="SimTests" />`. The exhaustion regression test checks that allocation skips the retired slot and stale handles stay dead.
- **0B-005 and 0B-008.** Docs/CONTRACTS.md specifies finite inputs for SafeAcos and SafeAsin, zero-length handling for SafeNormalize, the explicit finite fallback for SafeDiv, and that “Invalid input state remains visible to the invariant sweep.” The Release regression test covers these boundaries, including non-finite normalization. The invariant build separately rejects non-finite simulation state.
- **0B-006 and 0B-009.** The hosted run is green on the Windows runner with the configured 8.0.x setup step. PowerShell's minimum-version wording remains a non-blocking maintenance observation from recheck #24.

MSBuild probe (assembly filenames from ResolvedAnalyzers; machine-specific paths omitted):

```text
dotnet msbuild SimCore.Analyzers/SimCore.Analyzers.csproj -target:ResolvePackageAssets -getItem:ResolvedAnalyzers
Microsoft.CodeAnalysis.Analyzers.dll
Microsoft.CodeAnalysis.CSharp.Analyzers.dll
```
