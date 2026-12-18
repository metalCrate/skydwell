# Automated review

Commit: 7997f4a2df18af23131784ecbc6b26945fb92e04

Model: openrouter/deepseek/deepseek-v4.1-flash-1214 (high)

APPROVED

## Scope

Independent adversarial review of Phase 3E batch B53: optional DLZ constant world-frame active-seeker track velocity bias (`seeker_track_velocity_bias_mps`), candidate `7997f4a2df18af23131784ecbc6b26945fb92e04` over base `b92b5f7500c40aaacf1f2402a40dcf2b0bc6d91b`. Read-only inspection of `SimCore/TerminalLethality.cs`, `SimCli/DlzBaker.cs`, `SimTests/DlzTests.cs`, and the documentation/checklist/log changes; focused test executed in the exported checkout.

## Findings

**None.** Explicit empty findings.

## Verification evidence

1. **Velocity-bias semantics and math**
   - `SimCore/TerminalLethality.cs:324-332`: `ApplySeekerTrackVelocityBias` returns immediately for the exact zero vector and otherwise adds `(bx,by,bz)` to the track velocity; no RNG, no mutation of position or acceleration.
   - `SimCore/TerminalLethality.cs:433-438`: in `RunShot` the active-seeker branch applies seeker position bias/noise to `seekerPos`, then applies the velocity bias to `seekerVel = velBefore` and calls `SetOrdnanceTrack(true, seekerPos, seekerVel, targetAccel)`. Track acceleration remains the true `targetAccel`; the datalink/INS branch (`446-451`) only applies `datalinkTrackVelocityBiasMps`.
   - `SimCli/DlzBaker.cs:505-508`: evading loop applies `ApplySeekerTrackVelocityBias` only inside `if (seekerTrack)`, after seeker position bias/noise; non-seeker ticks are unchanged. Non-evading call forwards `grid.SeekerTrackVelocityBiasMps` (`SimCli/DlzBaker.cs:454`).
   - Guidance is causally affected: `SimCore/OrdnanceDynamics.cs` uses `track.VelocityMps` to compute `relVel`, `closingSpeed`, and PN/APN `omegaLos`/`accelPn`. The field is not dead state.
   - Validation: `RunShot` rejects nonfinite components (`TerminalLethality.cs:402-405`); `DlzGridConfig.SeekerTrackVelocityBiasMps` defaults to zero; YAML key registered in `RootKeys`, parsed via `ReadOptionalVector3` (exactly 3 numeric values, `DlzBaker.cs:840-862`), and finite-validated in `ValidateGrid` (`DlzBaker.cs:337`). Wrong length/nonfinite reject as `InvalidDataException`.
   - Tests in `SimTests/DlzTests.cs:603-628` cover legacy default, direct addition `(30,40,0)+(20,-8,2)==(50,32,2)`, zero-vector no-op, baked bias without gate reproducing legacy head-on exactly, baked finite acquisition range (`1500.0`) plus bias changing head-on bracket, and malformed/nonfinite rejection (`DlzTests.cs:677-678`). Note: acquisition range alone is behavior-preserving at zero latency, so the bracket difference is attributable to the bias.
   - Focused test run: `dotnet test SimTests/SimTests.csproj -c Release -p:NuGetAudit=false --filter "FullyQualifiedName~DlzOptionalBatteryAndLethalKillConstraintsNarrowEngagementEnvelope"` → **Passed 1/1 (20s)**.

2. **Documentation/checklist/log**
   - `Docs/design/R3C_DLZ_CONSTRAINTS.md`: B53 pending status, twelve optional fields, model bullet, verification bullet, and open-scope bullet all updated and accurate; explicitly limits the feature to a constant world-frame active-seeker velocity bias and retains velocity noise/time-varying-scale error etc. in the open list.
   - `Docs/ORDNANCE_SCHEMA.md`: lists `seeker_track_velocity_bias_mps` semantics, zero valid default, and wrong-length/nonfinite rejection; also includes it in the invalid-vector key list.
   - `Docs/CONTRACTS.md`: B53 paragraph added accurately; #29 open parenthetical updated and still Partial.
   - `Docs/Tasks/PHASE_3E_REALISM_FIX_CHECKLIST.md`: remains 133 lines; #29 row retains B43–B52 verified and adds B53 candidate; Current state/Next action updated; open scope includes velocity noise/time-varying/scale velocity error.
   - `Docs/Tasks/PHASE_3E_LOG.md`: remains 685 lines; only 3 appended rows (Slice/Verification/Performance) with no prior-row deletions. No schema/pack/replay layout changes. `git diff --check` clean.

3. **Closure**
   - B53 is approved as a **verified partial slice for #29**.
   - #29 remains **Partial**; full items remain **19/35**.

## Verification limits

- Only the focused `DlzTests` case was executed here. Full standard/invariants suites, Pk digest/benchmark/analyzer gates, and Release rebuild claims were not re-run in this review, though no schema, pack, or unaffected-code paths changed.
- NuGet restore required `-p:NuGetAudit=false` due to a local read-only vulnerability-cache warning treated as an error; this affected only the review environment, not repository code.
