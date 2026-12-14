# Phase 1Q handoff

Model and format in [CONTRACTS.md](../CONTRACTS.md#phase-1q-ground-effect). `run-airframe` now passes its terrain to the world, which changes nothing for an airframe without `ground_effect`.

Choices made by the author, open to revision: McCormick's induced-drag factor; the lift gain as airframe data rather than a fixed value; no cut-off at one span, since the factor is 0.996 there; station airframes only.

## Review fixes

[Review #182](review-182-42674cf5129643b8a164912d61861668.md) requested changes on `3841315`; no product code changed:

| ID | Severity | Fix |
| --- | --- | --- |
| 1Q-001 | High | Tests for wing-only effect, height under each wing and the terrain domain; the first two fail when the code is mutated |
| 1Q-002 | Medium | Tests for table airframes, binary values, wrong role and the terrain in the state hash |
| 1Q-003 | Medium | Documentation says `span_m` or `span_nm` |

IDs and severities assigned by the author.

## Verification

Windows x64, 2026-12-14, local only. `dotnet test -c Release` 271/271, fresh `SIM_INVARIANTS` build 272/272, format clean, `verify-configs` config set unchanged, eight analyzer fixtures as expected, P-51D target runner left calibration files unchanged. `VerifyAssetFileHandling.ps1` needs PowerShell 7 and was not run. Hosted CI has not run.

## Independent review

Pending.
