# Automated review

Commit: b070278b1c8eff80c8f01034cea40ce5e2117f74

Model: openrouter/deepseek/deepseek-v4.1-flash-1214 (high)

APPROVED

# Review handoff — Phase 3B–3D hardening recheck 2 (`b070278b1c8eff80c8f01034cea40ce5e2117f74`)

## Scope

Reviewed the supplied diff and surrounding implementations/contracts for all three findings from review #386:

- `SimCore/ApertureScheduler.cs` (`Step`, `StepMsa`, `StepEsa`, `ValidateConfig`)
- `SimCore/RfCulling.cs` (`ValidateReceiver`, `ValidateEmission`, `ValidateTarget`, `ValidateAntenna`)
- `SimCore/FrontEndReceiver.cs` (`ValidateCommon`, `ValidateEmissionBasic`, `ValidateTargetBasic`, deception geometry)
- `SimCore/RfContracts.cs`
- `SimTests/ApertureWaveformTests.cs`
- `SimTests/FrontEndEccmTests.cs`
- `SimTests/RfCullingTests.cs`
- `Docs/CONTRACTS.md`
- `Docs/Handoffs/review-386-9f971d5630f44af89160a9265b200806.md`

## Findings

No concrete issues found. The three prior findings are addressed correctly:

- **F1 (MSA output buffer over-restriction):** `SimCore/ApertureScheduler.cs:70` now computes `requiredOut = config.Steering == RfSteeringKind.Msa ? 1 : Math.Max(1, requests.Length)`. Every `EmitDwell` path in `StepMsa` (`SimCore/ApertureScheduler.cs:138`, `:168`, `:242`) writes slot 0 and returns `1`, so a one-slot buffer is sufficient regardless of `requests.Length`. Net zero-length buffers remain rejected. The added test at `SimTests/ApertureWaveformTests.cs:375-378` exercises MSA with two requests and a one-slot buffer, and would have thrown under the previous `Math.Max(1, requests.Length)` check.
- **F2 (validation parity with Stage 3):** `RfCulling.ValidateReceiver` (`SimCore/RfCulling.cs:360-363`) now rejects undefined `Coherence`/`AngleTracker`/`Steering`. `ValidateEmission` (`SimCore/RfCulling.cs:382-399`) now checks `WaveformKind`/`Coherence`/`PrfRegime`, finiteness/non-negativity of `PrfHz`, `PulseWidthS`, `DwellS`, and all `Deception` fields, matching `FrontEndReceiver.ValidateEmissionBasic` (`SimCore/FrontEndReceiver.cs:733-758`) field-for-field. `ValidateTarget` (`SimCore/RfCulling.cs:424-425`) now rejects `SwerlingCase > 4`, matching `FrontEndReceiver.ValidateTargetBasic` (`SimCore/FrontEndReceiver.cs:760-771`). The quaternion tolerance (`UnitQuatTolerance = 1e-6` in both files) and antenna/RCS/length rules match as well. The only extra RfCulling checks in `ValidateEmission` (finite `VelocityMps`/`BeamDirection`) are pre-existing and stricter, not divergent acceptance.
- **F3 (off-boresight deception regression test):** The test at `SimTests/FrontEndEccmTests.cs:571-577` places the target/emitter at `(0, 10_000, 5000)` with receiver boresight `(1, 0, 0)` and Rx half-beamwidth `0.05 rad`, so `eDotLos == 1` (collocated emitter/target) while `eDotBore == 0 < cos(0.05)`. `MakeTarget` always uses `EntityHandle.Create(2, 1)` (`SimTests/FrontEndEccmTests.cs:68-78`) and `oobDrfm` carries the matching emitter handle, so the deception lookup is reached. The sensitive receiver (`MinDetectableSignalW = 1e-20`) and bypassed CFAR allow the sidelobe skin detection to be emitted, and the assertion `HasDeception == false` would fail under the old `eDotLos` condition (which would accept the collocated off-boresight repeater). This genuinely pins the `eDotBore` behavior at `SimCore/FrontEndReceiver.cs:355-359`.

## Evidence

Commands executed (read-only inspections and build attempts):

- `ls -la && git status --short 2>/dev/null | head -20; git log --oneline -3` → exit 0; no `.git` directory (`fatal: not a git repository`), so ancestry/diff base could not be independently verified beyond supplied evidence.
- `dotnet --version` → `9.0.302`, exit 0.
- `dotnet build -c Release -m:1 -nodeReuse:false` → exit 1; NuGet restore fails before compilation with `NuGet.targets(789,5): error : Value cannot be null. (Parameter 'path1')` for all four projects (`SimCore.Analyzers`, `SimCore`, `SimCli`, `SimTests`). Same environment failure observed with `dotnet nuget locals all --list` (exit 1, same error).
- `read`/`grep`/`sed` inspections of the files listed under Scope (ApertureScheduler, RfCulling, FrontEndReceiver, RfContracts, test files, CONTRACTS) confirmed the behavior above.

## Verification limits

- No build or test execution could be completed in this export because local NuGet restore fails with a platform/environment `Value cannot be null (Parameter 'path1')` error before any compilation. Therefore the author-reported build/format/test results were not independently reproduced; verification here is static.
- The repository export contains no `.git` metadata, so the exact diff against `6d81dc853a8bc59c4c9d46e483e685def48d8f16` and commit ancestry could not be independently checked; the supplied diff was treated as authoritative.
- No runtime reproduction of the MSA one-slot call, the off-boresight deception geometry, or the culling validation errors was possible.

```findings
[]
```
