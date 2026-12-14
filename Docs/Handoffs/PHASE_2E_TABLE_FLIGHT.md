# Phase 2E handoff

Table airframes bake (payload schema 10), load and fly; see [CONTRACTS.md](../CONTRACTS.md#table-format). Station airframes take the same code path as before.

- The performance solver's level-speed search gained a fallback for table airframes only: the synthetic test drag makes the direct Newton solve near-singular from its fixed incidence guess.
- Roll traces report no wing incidence for a table airframe.
- The solver searches for a stall only where the elevator data allows a trim, and says not found otherwise.
- The synthetic aircraft in `TableFlightTests` also flies with nonzero I_xz in the allocation test (2C-002) and drives aileron and rudder tables and a declared alpha range narrower than its table (2D-001, 2D-002). 2C-001 and 2D-003 remain open.

## Review fixes

[Review #162](review-162-35cd117f7dd7499ab6c1adcc3f22dbb6.md) requested changes on `5482ba0`:

| ID | Severity | Fix |
| --- | --- | --- |
| 2E-001 | Medium | `out-of-range=` now covers the header, steady roll, the not-found stall line and the final roll sample |
| 2E-002 | Medium | Trim and flyability enforce the lower end of the table alpha range |
| 2E-003 | Low | Tests for both, and the flagged-world test now compares state |

IDs and severities assigned by the author.

[Recheck #166](review-166-6337d482bcac430986cbd2782201eec6.md) closed 2E-002 on `7d602e9`. 2E-001 and 2E-003 stayed open for the minimum-trim speed and roll trace rows; both now carry flags, with header, not-found and trace tests.

[Recheck #169](review-169-0dd675823d1641f3882ab6eb739a1f03.md) closed 2E-001 on `155e8d7`. 2E-003 stayed open because no test printed the minimum-trim line; one was added and fails without that flag. 2C-001 and 2D-003 remain open.

## Verification

Windows x64, 2026-12-14, local only. `dotnet test -c Release` 205/205, fresh `SIM_INVARIANTS` build 206/206, format clean, `verify-configs` config set unchanged, eight analyzer fixtures as expected, P-51D target runner left calibration files unchanged. `bake-configs`, `performance`, `roll` and `run-airframe` ran on a synthetic table airframe. `VerifyAssetFileHandling.ps1` needs PowerShell 7 and was not run. Hosted CI has not run.

## Independent review

Moldarium review #172 approved `ea8608d058a0e5afa08f67c06cb444571960cfd8` ([report](review-172-794e31dd1d5a4b328c2c149b90800d9b.md)), closing 2E-003 after reviews #162, #166 and #169. No open 2E findings. The last recheck also ran the invariant build (206/206) and format check.

Open from earlier slices, Low, owner Claude Code: 2C-001 (no malformed binary schema 9 test) and 2D-003 (binary corruption tests do not reach per-term fields).
