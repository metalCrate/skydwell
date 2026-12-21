# G10 — Optimizer extraction evidence (optimizer-extractor)

- Objective: `aircraft-control-tuning-harness-v2`, criterion **G10** (`batch_start` event 1630), shared task `task-1`.
- Agent: `optimizer-extractor`.
- Base commit: `8b0ca8712dfeb89bc1d70ebe1f08773121784893`.
- Candidate commit: **`98f391c790e9693134823eca59a60fefb72b084e`** — `Extract shared deterministic calibration optimizer`.
- Worktree after commit: all files in this agent's scope are clean against `HEAD`; concurrent changes by other teammates (`AGENTS.md`, `SimCli/SimCli.csproj`, `tools/radar-viewer/`, `calibration/tools/AircraftTuner/`) were left untouched and are **not** part of this commit. `AircraftTuner` is another teammate's new tool and already references `../Calibration.Optimization/Calibration.Optimization.csproj`; it is not in this commit.

## What changed

Committed (8 files, +15/-1):

| File | Change |
| --- | --- |
| `calibration/tools/Calibration.Optimization/Calibration.Optimization.csproj` | **new** .NET 8 class library; `AssemblyName`/`RootNamespace` = `Calibration.Optimization`; no `ProjectReference`, no `PackageReference` |
| `calibration/tools/Calibration.Optimization/Optimizer.cs` | **moved** from `calibration/tools/RadarFitter/Optimizer.cs`; only line 3 changed (`namespace RadarFitter;` → `namespace Calibration.Optimization;`) |
| `calibration/tools/RadarFitter/Optimizer.cs` | deleted (shown by Git as rename, similarity 99%) |
| `calibration/tools/RadarFitter/RadarFitter.csproj` | added `<ProjectReference Include="../Calibration.Optimization/Calibration.Optimization.csproj" />` only |
| `calibration/tools/RadarFitter/FitSpec.cs` | added `using Calibration.Optimization;` only |
| `calibration/tools/RadarFitter/Program.cs` | added `using Calibration.Optimization;` only |
| `calibration/tools/RadarFitter/ReportWriter.cs` | added `using Calibration.Optimization;` only |
| `calibration/tools/RadarFitter.Tests/OptimizerTests.cs` | added `using Calibration.Optimization;` only |
| `calibration/tools/RadarFitter.Tests/ScenarioCliTests.cs` | added `using Calibration.Optimization;` only |

No optimizer arithmetic, constants, seeds, restart allocation, budget logic, tie-break, iteration or other code changed. No test logic or assertion changed. No new public API was added and the existing public types (`OptimizerMethod`, `OptimizerOptions`, `OptimizationResult`, `Optimizer`) are unchanged in name and shape.

Dependency direction: `RadarFitter` → `Calibration.Optimization`; `Calibration.Optimization` → nothing. A repository text search for `Calibration.Optimization` (excluding `bin/`, `obj/`, `artifacts/`, `.git/`, `tools/radar-viewer/`) found hits only in `calibration/tools/Calibration.Optimization/`, `calibration/tools/RadarFitter/`, `calibration/tools/RadarFitter.Tests/`, and the other teammate's `calibration/tools/AircraftTuner/` — **no hits under `SimCore/`, `SimCli/`, `SimTests/` or `SimCore.Analyzers/`**. The new library's generated `Calibration.Optimization.deps.json` lists only `Calibration.Optimization/1.0.0` itself (no SimCore).

## Commands

All commands were run from the repository root. Builds used `-m:1 -nodeReuse:false` as required.

```text
# Pre-extraction builds (base 8b0ca87, before any source edit)
dotnet build calibration/tools/RadarFitter/RadarFitter.csproj -c Release -m:1 -nodeReuse:false
dotnet build calibration/tools/RadarFitter.Tests/RadarFitter.Tests.csproj -c Release -m:1 -nodeReuse:false

# Pre-extraction tests (see VSTest caveat below)
dotnet test calibration/tools/RadarFitter.Tests/RadarFitter.Tests.csproj -c Release --no-build -m:1 -nodeReuse:false
dotnet SimTests/bin/Release/net8.0/Skydwell.XunitRunner.dll calibration/tools/RadarFitter.Tests/bin/Release/net8.0/RadarFitter.Tests.dll
```

```text
# Sample fit, identical command before and after extraction (canonical output arguments; see caveat 3)
dotnet run --project calibration/tools/RadarFitter -c Release --no-build -- fit calibration/tools/RadarFitter/Samples/cold-war-mprf-sample.fit.yaml --out-report artifacts/optimizer-extraction/sample-report.md --out-json artifacts/optimizer-extraction/sample-summary.json
```

```text
# Post-extraction: own bin/obj of RadarFitter and RadarFitter.Tests were removed for a clean rebuild
dotnet build calibration/tools/RadarFitter/RadarFitter.csproj -c Release -m:1 -nodeReuse:false
dotnet build calibration/tools/RadarFitter.Tests/RadarFitter.Tests.csproj -c Release -m:1 -nodeReuse:false
dotnet test calibration/tools/RadarFitter.Tests/RadarFitter.Tests.csproj -c Release --no-build -m:1 -nodeReuse:false
dotnet SimTests/bin/Release/net8.0/Skydwell.XunitRunner.dll calibration/tools/RadarFitter.Tests/bin/Release/net8.0/RadarFitter.Tests.dll

# Sample fit: same command as pre-extraction, outputs moved to after/ afterwards
dotnet run --project calibration/tools/RadarFitter -c Release --no-build -- fit calibration/tools/RadarFitter/Samples/cold-war-mprf-sample.fit.yaml --out-report artifacts/optimizer-extraction/sample-report.md --out-json artifacts/optimizer-extraction/sample-summary.json

# Deterministic optimizer golden (15 analytic cases; same runner source against both assemblies)
dotnet build artifacts/optimizer-extraction/golden/OptimizerGolden/OptimizerGolden.csproj -c Release -m:1 -nodeReuse:false
dotnet artifacts/optimizer-extraction/golden/OptimizerGolden/bin/Release/net8.0/OptimizerGolden.dll

# Formatting verification (no edits; exit 0 for all three projects)
dotnet format calibration/tools/RadarFitter/RadarFitter.csproj --verify-no-changes --no-restore --verbosity minimal
dotnet format calibration/tools/RadarFitter.Tests/RadarFitter.Tests.csproj --verify-no-changes --no-restore --verbosity minimal
dotnet format calibration/tools/Calibration.Optimization/Calibration.Optimization.csproj --verify-no-changes --no-restore --verbosity minimal
```

The before/after fit runs wrote raw stdout/stderr/exit code into `before/` and `after/`. Build logs are in `logs/`.

## Build and test results

| Step | Pre-extraction (base) | Post-extraction (`98f391c` + evidence generated on that tree) |
| --- | --- | --- |
| `dotnet build` RadarFitter | exit 0, 0 warnings, 0 errors | exit 0, 0 warnings, 0 errors (clean rebuild) |
| `dotnet build` RadarFitter.Tests | exit 0, 0 warnings, 0 errors | exit 0, 0 warnings, 0 errors (clean rebuild) |
| `dotnet test … --no-build` | aborted at VSTest host startup, `Win32Exception (5): Access is denied`, no tests run (`logs/before-test-vstest.log`) | aborted identically (`logs/after-test-vstest.log`) |
| In-process `Skydwell.XunitRunner.dll` | exit 0 — **46 discovered / 46 selected / 46 passed / 0 failed / 0 skipped**; `xunit_seconds=2.852 wall_seconds=2.907` (`before/tests-runner.log`) | exit 0 — **46 discovered / 46 selected / 46 passed / 0 failed / 0 skipped**; `xunit_seconds=3.177 wall_seconds=3.239` (`after/tests-runner.log`) |
| `dotnet format --verify-no-changes --no-restore` | n/a | exit 0 for all three projects (workspace-load warnings on stderr only) |

The `dotnet test` VSTest host abort is the documented desktop-sandbox limitation in `AGENTS.md`; both runs used the same compiled test assembly through the repository's `Skydwell.XunitRunner.dll` workaround. Test counts and pass/fail/skip totals are identical pre and post.

## Sample fit results

Exit code `0` for both runs (`before/exit-code.txt`, `after/exit-code.txt`). Same input hashes were observed before and after (`before/input-hashes.txt`, `after/input-hashes.txt`): spec `EA8E02B3…F785AB`, radar YAML `791E573C…030FD4`.

| Quantity | Pre-extraction (`before/`) | Post-extraction (`after/`) |
| --- | --- | --- |
| Wall clock (harness, not report) | 58.69 s | 62.47 s |
| `Elapsed ms` in stdout/report | `57681.1` | `61433.1` |
| `elapsed_ms` in JSON | `57681.0652` | `61433.0676` |
| Initial loss | `129.04285509219827` | `129.04285509219827` |
| Fitted loss | `0.029739847626118535` | `0.029739847626118535` |
| Evaluations / restarts | `160 / 160`, `2` restarts | `160 / 160`, `2` restarts |
| Fitted `min_detectable_signal_w` | `5.8558843271845326E-15` | `5.8558843271845326E-15` |
| Fitted `search_rate_hz` | `27.8697812812233` | `27.8697812812233` |
| Fitted `transition_ca_to_ca` | `0.9827249999149122` | `0.9827249999149122` |
| YAML patch | identical | identical |
| stderr | empty (SHA-256 of empty) | empty |

Raw before/after differences are exactly the elapsed timing values:

- `stdout.txt` (decoded UTF-16LE; only differing lines): `-  Elapsed ms: 57681.1` / `+  Elapsed ms: 61433.1`
- `sample-report.md`: only line 41 `| Elapsed ms | 57681.1 |` → `| Elapsed ms | 61433.1 |`
- `sample-summary.json`: only `"elapsed_ms": 57681.0652,` → `"elapsed_ms": 61433.0676,`
- No other line differs; raw hashes differ only because of these values (and the raw test-runner logs differ only in `xunit_seconds`/`wall_seconds`).

### Normalization and exact comparison

`normalize.ps1` (in this directory) reads the raw before/after captures, requires **exactly one** timing value per document, and replaces only the numeric timing value with the literal placeholder `<ELAPSED_MS>`; line endings and every other character are preserved. Outputs are written as UTF-8 without BOM under `normalized/before/` and `normalized/after/`.

| Document | Rule applied | Normalized before SHA-256 | Normalized after SHA-256 | `git diff --no-index --quiet` |
| --- | --- | --- | --- | --- |
| `stdout.txt` | `(?m)^(  Elapsed ms: )[0-9]+(?:\.[0-9]+)?(\r?)$` → `${1}<ELAPSED_MS>${2}` | `23df5f5c50dade620569561db121bc5f64f3d6da20bcb05f843df92351218989` | `23df5f5c50dade620569561db121bc5f64f3d6da20bcb05f843df92351218989` | **0 (byte-identical)** |
| `sample-report.md` | `(?m)^(\| Elapsed ms \| )[0-9]+(?:\.[0-9]+)?( \|\r?)$` → `${1}<ELAPSED_MS>${2}` | `0aff59d701a60d89bf4efd4fde9bc177bbb1f6d2ead7a87aabd6b95b8a1863eb` | `0aff59d701a60d89bf4efd4fde9bc177bbb1f6d2ead7a87aabd6b95b8a1863eb` | **0 (byte-identical)** |
| `sample-summary.json` | `(?m)^(    "elapsed_ms": )[0-9]+(?:\.[0-9]+)?(,?\r?)$` → `${1}<ELAPSED_MS>${2}` | `b646e426b618fe214c926c1f805248b0ff5664dd5509877899ae3f5d207c2f11` | `b646e426b618fe214c926c1f805248b0ff5664dd5509877899ae3f5d207c2f11` | **0 (byte-identical)** |
| `stderr.txt` | copied through (empty) | `e3b0c44298fc1c149afbf4c8996fb92427ae41e4649b934ca495991b7852b855` | `e3b0c44298fc1c149afbf4c8996fb92427ae41e4649b934ca495991b7852b855` | **0 (byte-identical)** |

Raw evidence SHA-256 (raw bytes as captured):

| File | Pre-extraction (`before/`) | Post-extraction (`after/`) |
| --- | --- | --- |
| `stdout.txt` | `591f0ae2c16f641010b66cf2b928f1de911e33659e9a7c5e44f6b68b97a59abb` | `a8498c4d78d0b95c10cd25a30b6fdd3be1315c5d9f71db41f64df46a45300d2f` |
| `sample-report.md` | `847d9281231188d92690d235042842b8e9a3ab17d93aaba3fd0b940e02a780d7` | `99d02789b1eb1a7a6f499ba2704443014c3fd54567974e0626cb9a3b9901eac4` |
| `sample-summary.json` | `a5a9f3aa98d0d1490242f19ba76c2062e58027690c94089130fdee6e0590d5cf` | `7613d7119db071ea6bfbf07574a9393b0680ab60651041f8e807592ae013bae4` |
| `stderr.txt` | `e3b0c44298fc1c149afbf4c8996fb92427ae41e4649b934ca495991b7852b855` | `e3b0c44298fc1c149afbf4c8996fb92427ae41e4649b934ca495991b7852b855` |
| `golden.txt` | `7b7617e09f2d803dee6d57db64c168ecc9fadb33585a9fb89d7fd9d0bc1e4ba2` | `7b7617e09f2d803dee6d57db64c168ecc9fadb33585a9fb89d7fd9d0bc1e4ba2` |
| `tests-runner.log` | `56cd6f93c867b061239e2d802e09158a65ac88c4137f1c6a13e5b13f2a606d8e` | `16ad7a4d16a5d786b4cb23bb410aa37650c421f16009aa6c9fcb6aa3e7c589c6` |
| `exit-code.txt` | `5feceb66ffc86f38d952786c6d696c79c2dbc239dd4e91b46729d73a27fb57e9` (`0`) | `5feceb66ffc86f38d952786c6d696c79c2dbc239dd4e91b46729d73a27fb57e9` (`0`) |
| `Optimizer.cs` source | `56eaea3504e9c6d302ce551a99abace8ef626a9c62afa996de95e1418124b90e` (`before/Optimizer.cs.orig`) | `2f8ef651224206d93084b2b939537ced0b486fddb30b79b64270e29a516a2d99` (`calibration/tools/Calibration.Optimization/Optimizer.cs`) |

Machine-readable manifests: `raw-sha256.txt`, `normalized-sha256.txt`.

## Optimizer source diff proof

`optimizer-source.diff` is the complete diff between `before/Optimizer.cs.orig` (saved before any edit; SHA-256 `56eaea35…4b90e`) and the moved file (SHA-256 `2f8ef651…6a2d99`). It contains one hunk and one changed line:

```diff
@@ -1,6 +1,6 @@
 using System;

-namespace RadarFitter;
+namespace Calibration.Optimization;
```

Git's own rename view in the commit (`git diff --cached -M -- calibration/tools/RadarFitter/Optimizer.cs calibration/tools/Calibration.Optimization/Optimizer.cs`) reports `similarity index 99%`, `rename from calibration/tools/RadarFitter/Optimizer.cs`, `rename to calibration/tools/Calibration.Optimization/Optimizer.cs`, and the same single namespace-line hunk. File size changes 35,523 → 35,536 bytes (+13 = the longer namespace name). No other byte differs.

## Deterministic optimizer golden

Because a 3-parameter sample fit is a strong end-to-end check but a coarse one for optimizer internals, `golden/OptimizerGolden/` holds a small simulator-free runner that calls `Optimizer.Fit` on 15 analytic cases and prints, for each: method, seed, evaluations used, restarts run, best-loss bits, every best-unit bit, objective-call count, and an FNV-1a digest of every objective input and raw return value. Cases cover PatternSearch, NelderMead and Hybrid; dimensions 1–5 and 8; budgets 5–1200; restarts 0–4 plus `int.MaxValue` capped by a budget of 5; NaN / ±Infinity objective regions; NaN / ±Infinity / out-of-range initial coordinates; constant objectives (all ties); quantized plateaus; negative losses; tiny tolerances forcing budget exhaustion.

- Before variant (`golden/variant-before/`): project references `RadarFitter.csproj`, source has `using RadarFitter;` — output `before/golden.txt` (9,810 bytes, exit 0).
- After variant (`golden/variant-after/`): project references `Calibration.Optimization.csproj`, source has `using Calibration.Optimization;` — output `after/golden.txt` (9,810 bytes, exit 0). Among project/optimizer assemblies, its build output directory contained only `Calibration.Optimization.dll` and `OptimizerGolden.dll` (no RadarFitter/SimCore/SimCli assemblies).
- The two variants differ only in that using directive and project reference.
- **Raw golden output is byte-identical: `git diff --no-index --quiet` exit 0, SHA-256 `7b7617e09f2d803dee6d57db64c168ecc9fadb33585a9fb89d7fd9d0bc1e4ba2` for both.** No normalization was applied to the golden.

## Caveats

1. **Timing only.** The sample fit is wall-clock timed (`Stopwatch`), so raw hashes differ between runs. After replacing only the elapsed values, stdout, Markdown report, JSON summary and stderr are byte-identical. No arithmetic, ordering, parameter value, residual, evaluation count, restart count, loss, patch or warning differs.
2. **VSTest host.** Plain `dotnet test --no-build` aborts before discovery in this desktop sandbox with `Win32Exception (5): Access is denied` (documented in `AGENTS.md`). Pre- and post-extraction tests were therefore run with the repository's in-process `Skydwell.XunitRunner.dll` on the same freshly built `RadarFitter.Tests.dll`; both exit 0 with 46/46 passed. The aborted `dotnet test` logs are retained under `logs/`; `before/test-results/` and `after/test-results/` contain the aborted TRX files only.
3. **Canonical output paths.** `fit` echoes the full paths it wrote to stdout (`Markdown report written: …`, `JSON summary written: …`). To keep stdout byte-comparable without normalizing paths, both runs used the same canonical output arguments (`artifacts/optimizer-extraction/sample-report.md` and `…/sample-summary.json`). After the pre-extraction run those two files were moved to `before/`; after the post-extraction run they were moved to `after/`. Raw stdout in each folder reflects those canonical paths; the report and JSON content is unaffected.
4. **Capture encoding.** PowerShell 5.1 redirection (`1>`/`2>`) writes native stdout/stderr, `golden.txt`, and `tests-runner.log` as UTF-16LE with BOM; `sample-report.md` and `sample-summary.json` are written by RadarFitter as UTF-8 (no BOM from the app). The normalizer decodes raw captures by BOM and writes normalized copies as UTF-8 without BOM. `raw-sha256.txt` hashes the raw bytes; `normalized-sha256.txt` hashes the normalized UTF-8 files.
5. **Concurrent work.** Other teammates were editing `AGENTS.md`, `SimCli/SimCli.csproj` (adds `InternalsVisibleTo` for `AircraftTuner` only) and creating `calibration/tools/AircraftTuner/` and `tools/radar-viewer/` during this task. None of those files were staged or committed here. No `SimCore`/`SimCli` source changed during the before/after runs; input hashes and simulator status were captured around the runs.
6. **No self-approval.** This evidence is for the lead's `batch_complete` / independent review. No Moldarium `batch_complete` or `review_*` call was made by this agent, and `Docs/Handoffs/` was not modified.
