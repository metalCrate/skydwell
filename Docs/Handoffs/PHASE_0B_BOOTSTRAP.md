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
