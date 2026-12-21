# Calibration.Optimization

Shared, simulator-independent deterministic bounded optimizer for offline calibration tools. It contains the original `RadarFitter` `Optimizer.cs` moved here with only the namespace changed to `Calibration.Optimization`; the project references no SimCore, SimCli, other project or package.

Public API is unchanged: `OptimizerMethod` (`PatternSearch`, `NelderMead`, `Hybrid`), `OptimizerOptions`, `OptimizationResult` and `Optimizer.Fit(dimensions, options, seed, objective, initialUnit)`. Search operates on the unit cube `[0,1]^d`, uses deterministic SplitMix64 restarts, enforces a hard evaluation budget and returns the best point and evaluations used. `RadarFitter` and `AircraftTuner` both reference this library.

## Behavior-preserving extraction evidence (G10)

Extraction was recorded against base `8b0ca8712dfeb89bc1d70ebe1f08773121784893` and committed as `98f391c790e9693134823eca59a60fefb72b084e`. The moved source diff has one hunk and one changed line: `namespace RadarFitter;` → `namespace Calibration.Optimization;`. `RadarFitter` and `RadarFitter.Tests` changed only project references/using directives; no test logic or assertions changed. Both suites pass unchanged: `RadarFitter.Tests` 46/46.

Pre-extraction and post-extraction sample fits of `RadarFitter/Samples/cold-war-mprf-sample.fit.yaml` had identical inputs/settings. After replacing only the single elapsed-time value with `<ELAPSED_MS>`, stdout, Markdown and JSON were byte-identical:

| Normalized artifact | Before = after SHA-256 |
| --- | --- |
| stdout | `23df5f5c50dade620569561db121bc5f64f3d6da20bcb05f843df92351218989` |
| Markdown report | `0aff59d701a60d89bf4efd4fde9bc177bbb1f6d2ead7a87aabd6b95b8a1863eb` |
| JSON summary | `b646e426b618fe214c926c1f805248b0ff5664dd5509877899ae3f5d207c2f11` |
| stderr | `e3b0c44298fc1c149afbf4c8996fb92427ae41e4649b934ca495991b7852b855` (empty) |

A simulator-free golden exercised 15 analytic cases across PatternSearch/NelderMead/Hybrid (dimensions 1–8, budgets 5–1200, restarts 0–4 plus `int.MaxValue`, non-finite objectives/initial points, ties, plateaus, negative losses and tiny tolerances), recording result bits and an FNV-1a digest of every objective input/return. Raw before/after output was byte-identical, SHA-256 `7b7617e09f2d803dee6d57db64c168ecc9fadb33585a9fb89d7fd9d0bc1e4ba2`.

Committed evidence is preserved under [Evidence](Evidence/): full before/after captures, normalized captures, raw and normalized SHA-256 manifests, the optimizer source diff, the golden output and the golden program source. `Evidence/EVIDENCE.md` is the detailed extraction log. The golden program/project metadata is preserved as `OptimizerGolden.Program.cs` and `OptimizerGolden.csproj` for reproduction; outputs above are preserved because the evidence is the exported comparison.
