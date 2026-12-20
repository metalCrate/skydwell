# Automated review

Commit: 1b92dedda9c4431f20388b8e0f91880ded9eb410

Model: openrouter/deepseek/deepseek-v4.1-flash-1214 (high)

APPROVED
SCOPE: continue - The commit is a narrowly scoped correction of the two open A2 findings within the authorised Phase 4B hardening objective. Approval of this review A3 does not close the objective: independent review B on the test/handoff side, committed approved report(s), and final criterion/closure evidence remain outstanding.

# Review A3 handoff

## Scope and cumulative assessment

Commit `1b92ded` addresses review A2 (`1241` / `eaef75a8184849508b49e4c4e2669e78` / outcome `1242`) against the Phase 4B hardening objective. It changes:

- `SimCore/OpticalPathIntegrator.cs` — restores the below-horizon zero return precedence in `ComputeSunTransmittance` and requires an atmosphere only once an above-horizon direct-solar ray exists.
- `Docs/CONTRACTS.md` — updates the solar-path helper contract to match the restored precedence and exception behaviour.
- `Docs/Handoffs/PHASE_4B_HARDENING_AND_CALIBRATION.md` — corrects the stale legacy `.033` section-26 statement and records the A2 fixes and round history.
- `SimTests/Phase4BHardeningWorldTests.cs` — adds assertions for below-horizon no-atmosphere transmittance and endpoint rejection.
- `Docs/Handoffs/review-1241-eaef75a8184849508b49e4c4e2669e78.md` — records the prior A2 report.

This is within scope. The hot-file and checkpoint warnings are explained by the size and duration of the hardening objective and do not identify unauthorised changes in this diff. There are no deferred proposals introduced here. Remaining blockers are process/closure related rather than a scope defect: review B, final approved reports, and c6 completion.

## Findings

No concrete technical findings.

## Evidence checked

1. **A2 finding 1 — transmittance below-horizon/no-atmosphere precedence.**
   `ComputeSunTransmittance` now:
   - rejects a null `environment`;
   - validates the band and finite observer position;
   - normalizes the sun direction and returns `0.0` when `sunDir.Z <= 0`;
   - only then rejects a null `Atmosphere` and calls `ValidateEnvironment`.

   This matches the updated `Docs/CONTRACTS.md` statement that the below-horizon zero return precedes the atmospheric requirement, while an above-horizon ray with no atmosphere throws `ArgumentException`. The contract also now correctly scopes validation of the remaining environment fields to the above-horizon ray path. The added test covers an above-horizon no-atmosphere throw, an explicit below-horizon no-atmosphere `0.0`, and endpoint rejection for the same no-atmosphere below-horizon environment.

2. **A2 finding 2 — stale handoff evidence for legacy `.033`.**
   The handoff no longer claims that the legacy `.033` asset emits a section-26 payload. It now states that the legacy asset emits no section 26, loads its IFOV via the section-24 fallback, and that non-default section-26 emission is covered separately. This is consistent with the reviewed test change described in the supplied diff.

3. **Contract and code consistency.**
   The contract’s exception and precedence statements for `ComputeSunTransmittance` agree with the modified control flow. The `ComputeSolarRayEndpoint` contract still requires an atmosphere and the new test asserts rejection even for a below-horizon no-atmosphere environment, consistent with that contract.

## Verification limits

I inspected only the supplied diff and embedded contract/handoff/test text. I did not run builds, formatting, tests, invariant runs, or `verify-configs`, and I cannot independently confirm the reported gate counts, call-site inventory, or prior-tree test implementation. The call-site statement in `Docs/CONTRACTS.md` (`IrSeekerKernel` and world callers) is not present in this diff and was therefore accepted only as documentation context, not independently verified here.

```findings
[]
```
