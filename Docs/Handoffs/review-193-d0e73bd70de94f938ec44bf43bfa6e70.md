# Automated review

Commit: b839c3900b8196921eed5e2d1e4467c362797a32

Model: openrouter/deepseek/deepseek-v4.1-flash-1214 (high)

APPROVED

# Independent review: intermittent allocation gate failures

## Scope and files reviewed

Commit `b839c3900b8196921eed5e2d1e4467c362797a32` relative to `06322add05bf051add852189dc84a2e76e2a93fd`.

- `SimTests/Parallelization.cs` — the only code change: assembly-level `Xunit.CollectionBehavior(DisableTestParallelization = true)`.
- `Docs/Handoffs/ALLOCATION_GATE_FLAKE.md` — problem statement and evidence.
- Allocation gates in `SimTests/ScaffoldTests.cs`, `WorldServiceTests.cs`, `ThrustTableTests.cs`, `TailAirflowTests.cs`, `TableFlightTests.cs`, `AerodynamicTablesTests.cs`, `ControlLawTests.cs`, `StationPolarTests.cs`, `AirframeTests.cs`, `EngineResponseTests.cs`, `GroundEffectTests.cs`, and `FuelMassTests.cs`.
- `Directory.Build.props` (`SimInvariants=true` enables `SIM_INVARIANTS`) and `SimTests.csproj`.

The diff changes no assertion, measurement window, or product code.

## Findings

1. **The fix is appropriate and proportionate.** `ScaffoldTests.WarmedTickAllocatesNothing` reads process-wide `GC.CollectionCount(0)`, so any concurrently running test that triggers a Gen 0 collection can violate it. Per-test or per-class serialization would not isolate a process-wide counter from other test collections; disabling parallelization for the assembly does. With a roughly one-second suite, the cost is negligible.

2. **Serial execution does not weaken the gates.** Every zero-allocation gate still compares the same before/after counter windows with `Assert.Equal(0, ...)`, and `ScaffoldTests` still asserts its allocating control (`controlBytes > 0`). A genuine allocation in the measured code would still appear in the measured thread's allocation delta regardless of test scheduling. I found no tests that depend on concurrent execution (`Task`, `Thread`, `Parallel`, or `Concurrent` did not appear in `SimTests` except in the new attribute comment), so no concurrency coverage is lost.

3. **The evidence supports the empirical cause, with the stated limit.** Parallel test interference is strongly supported for the process-wide Gen 0 failures and by the observed parallel-vs-serial failure rates. The per-thread byte-counter mechanism remains inferred rather than proven, because the observed byte deltas were small (at most 8,168 bytes, near an 8 KB allocation quantum) and the handoff expressly notes that a small reproducer failed. The handoff is appropriately candid about this; the slightly categorical wording in the `Parallelization.cs` comment is a minor documentation nuance, not a functional defect.

4. **A narrower fix is not clearly sounder.** Isolating only allocation-gate classes would still leave their process-wide Gen 0 assertion exposed to all other concurrently running tests. Replacing the process-wide counter or running those tests in a separate process would be more invasive than assembly-level serialization for this small suite.

## Evidence run

All commands ran inside the disposable worktree. NuGet restore was used; nothing was committed or pushed.

- `dotnet --version && dotnet test Skydwell.sln -c Release -p:SimInvariants=true --no-restore --nologo`
  - Dotnet SDK reported `9.0.302`.
  - Test command exited `1`: `NETSDK1004` because package assets had not yet been restored.

- `dotnet restore Skydwell.sln --nologo && dotnet test Skydwell.sln -c Release -p:SimInvariants=true --no-restore --nologo`
  - Restored all four projects; exit code `0`.
  - Observed: `Passed! - Failed: 0, Passed: 272, Skipped: 0, Total: 272, Duration: 1 s - SimTests.dll (net8.0)`.

- Serial repeat loop, 30 runs:
  `dotnet test SimTests/SimTests.csproj -c Release -p:SimInvariants=true --no-build --no-restore --nologo -v q`
  - Observed: `serial_repeats=30 failures=0`.

- Parallel control, temporarily moving `SimTests/Parallelization.cs` aside, rebuilding, running 30 times, then restoring it and rebuilding:
  - Build succeeded, exit code `0`.
  - Run 21 failed with `rc=1`; observed summary: `Failed! - Failed: 1, Passed: 271, Skipped: 0, Total: 272`. The failure detail/name was not retained by this capture.
  - Observed: `parallel_repeats=30 failures=1`.
  - Restored build exited `0`; `git status --short` was clean.

- Parallel control repeated, 40 more runs with the same temporary removal and restoration:
  - Observed: `parallel_repeats=40 failures=0`.
  - Restored build exited `0`; worktree clean.

- Final confirmation after restoring the file:
  `git status --short && ls SimTests/*Parallelization* && dotnet test SimTests/SimTests.csproj -c Release -p:SimInvariants=true --no-build --no-restore --nologo -v q`
  - Worktree clean; only `SimTests/Parallelization.cs` present.
  - Observed: `Passed! - Failed: 0, Passed: 272, Skipped: 0, Total: 272, Duration: 1 s - SimTests.dll (net8.0)`.

## Verification limits

- I did not rerun historical commits `1dc0d68` or `1a99f95`, the instrumented copy of `06322ad`, or the full reported 100/200-run counts.
- My independent parallel control reproduced one failure in 30 runs and none in the next 40 (1/70 overall), consistent in direction with the reported parallel flake rate but lower than the reported 12/100. The single failure's test name was not captured.
- Exact runtime patch version (`8.0.25` in the handoff) was not independently checked; only the `net8.0` test target and SDK `9.0.302` were observed.
- I did not inject a synthetic allocation into product code; the conclusion that a real allocation still fails rests on the unchanged gate code and assertions.
