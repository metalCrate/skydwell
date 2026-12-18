# Automated review

Commit: 5a2afd64e5ab41fb040dcd62a5a89ea80df8ff31

Model: openrouter/deepseek/deepseek-v4.1-flash-1214 (high)

CHANGES_REQUESTED

# Independent Review — Phase 3E Batch B18 (R2-D-1, #26 partial)

## Scope
Reviewed commit `5a2afd6` over base `22f94da` in the exported checkout. The batch adds measured deception observable fields to `RfDetection`, populates them in `FrontEndReceiver`, and switches `CounterCountermeasureGate` to consume only those fields (leaving `Deception`/`HasDeception` as diagnostics). Per-detection SLB/expected-range-rate/VGPO guard arrays remain explicitly deferred, so #26 remains Partial.

## Findings

### F1 — Low — `Docs/CONTRACTS.md` public `RfDetection` contract block is stale
- **Location:** `Docs/CONTRACTS.md:848-875` (struct block) vs `Docs/CONTRACTS.md:957` (new narrative paragraph) and `SimCore/RfContracts.cs:423-434`.
- **Impact:** The normative contract code block still lists `RfDetection` ending at `HasDeception`/`Deception`, omitting `LeadingEdgeOffsetM`, `VelocityGateOffsetMps`, `ConicalScanAmDepth`, `CrossEyeGainRatio`, and `MonopulseQuadratureAnomalyRad`. The document is internally inconsistent and under-specifies the new public API fields added by this batch.
- **Suggested correction:** Add the five observable properties (and the diagnostic-only annotation on `Deception`) to the `RfDetection` struct block in `Docs/CONTRACTS.md`, matching `SimCore/RfContracts.cs`.

### F2 — Low — CCM does not enforce or normalize the documented `Q_anom ∈ [-π, π]` range
- **Location:** `SimCore/CounterCountermeasureGate.cs:74-82` (validation) and `SimCore/CounterCountermeasureGate.cs:184-190` (phase gate); compare `SimCore/FrontEndReceiver.cs:714-726` and `SimCore/RfContracts.cs:432`.
- **Impact:** `FrontEndReceiver` always wraps `Q_anom = wrap(CrossEyePhaseRad - π)` into `[-π, π]`, so the FE path is equivalent to the old `|WrapAnglePi(phi - π)| <= tol` gate. However, `CounterCountermeasureGate.Evaluate` accepts any finite `MonopulseQuadratureAnomalyRad` and applies `Math.Abs(Q_anom) <= tol` without wrapping or range validation. A direct/manual caller supplying an equivalent unwrapped value (e.g. `Q_anom = 2π`, old `phi = 3π`) now bypasses the `PhaseAnomaly` rejection that the old gate produced after internal wrapping, even though the field contract documents `Q_anom` as wrapped.
- **Suggested correction:** Either reject out-of-range `MonopulseQuadratureAnomalyRad` in the upfront validation (e.g. require `Math.Abs(...) <= Math.PI` within tolerance) or wrap it in the gate before the phase test, and add a boundary test (`Q_anom = ±π`, out-of-range value).

## Non-blocking observations
- `SimTests/FrontEndEccmTests.cs:390` (`jamDet = baseDet with { HasDeception = false, ... }`) now leaves nonzero measured observables from `baseDet`; with `HasDeception` no longer consulted, range/Doppler shifts and angle bias still run before HOJ fallback. The assertions still pass because they only check acceptance/HOJ fallback/kind, but the fixture no longer isolates a clean HOJ-only detection. Clearing the observable fields would make the test intent clearer.
- `SimTests/FrontEndEccmTests.cs:1105` comment still says “outcomes[1] has infinite Deception” while the assertion now uses `LeadingEdgeOffsetM = double.PositiveInfinity`.
- `Docs/design/R2D1_OBSERVABLE_CCM_FIELDS.md:38-41` describes the combined `observed` rejection as covering LeadingEdge, RangeDopplerConsistency and PhaseAnomaly; the test actually exercises those through separate variants (`observed`, `velocityOnly`, `crossEyeOnly`). The design note also omits the pre-existing `Math.Max(0.05, denom)` floor in the cross-eye factor.
- No end-to-end FE→CCM assertion (e.g. escort DRFM FE detection fed into CCM conical-scan/monopulse) exists; extraction and CCM consumption are covered separately. This is a test-improvement opportunity, not a blocker, because FE simply assigns the measured fields.

## Verified behavior / evidence
- **Math equivalence (FE path):** `FrontEndReceiver` wrap logic matches the removed `WrapAnglePi` for all phases; `cosPhi = -cos(Q_anom)` equals old `cos(phi)` because `Q_anom = wrap(phi - π)`; `g` gating (`> 0`, `> 0.7`) and denominator clamp are unchanged. Leading-edge, range-rate, Doppler-shift, and angle-bias expressions preserve old semantics. Clean, NoiseJammer (with RGPO/VGPO stripped), HOJ strobe, and RWR/ESM detections emit zero observables; DRFM escort tests assert extracted values.
- **CCM isolation:** `CounterCountermeasureGate` no longer reads `Deception` or `HasDeception`; new test proves large emitter-truth `Deception` with zero observables is accepted/unbiased, while observables trigger rejection/bias even with `HasDeception=false`.
- **Validation/atomicity:** Upfront validation still validates all detections before mutating outcomes; the existing pair-infinite test now throws on infinite `LeadingEdgeOffsetM` and leaves `outcomes[0]` default.
- **Independently run gates:**
  - Release build: `0 Warning(s), 0 Error(s)` (used `-p:NuGetAudit=false` because the read-only NuGet cache denied vulnerability-index writes).
  - Focused `FrontEndEccmTests` + `ReferenceConfigTests`: `30 passed, 0 failed`.
  - Full standard tests: `486 passed, 482?` — exact output `Failed: 0, Passed: 482, Skipped: 4, Total: 486` (D/P/F/S 486/482/0/4).
  - `SIM_INVARIANTS=true` tests: `Failed: 0, Passed: 484, Skipped: 4, Total: 488` (488/484/0/4).
  - `verify-configs configs/`: `atmospheres=1 terrains=1 config-set-hash=0xf2e7be50c99d562e airframes=3`.
  - `monte-carlo-pk`: `scenarios=19 trials=3800 simulated-dwells=76000 outcome-digest=0xae489b757e6733c4`; allocation gate PASS, timing gate PASS (observed 924.1 ms).
- **Verification limits:** Did not independently rerun `dotnet format --verify-no-changes`, analyzer fixtures, or the n=130 performance benchmark; relied on the candidate’s recorded results for those. Build/test/config/Pk results above are independent.

## Partial-status disposition
This is an acceptable verified partial slice of #26 in substance: the first observable-decoupling paragraph is implemented and proven, while per-detection SLB auxiliary-guard power, expected-track range-rate arrays, and VGPO guard plumbing correctly remain open and are documented as Partial. The requested changes are limited to the two Low findings above.
