# Automated review

Commit: 5482ba0843916b18f2d8c681985f5e8a2963fb32

Model: openrouter/deepseek/deepseek-v4.1-flash-1214 (high)

CHANGES_REQUESTED

## Scope

Reviewed Phase 2E table-aerodynamic flight integration at commit `5482ba0843916b18f2d8c681985f5e8a2963fb32` against `Docs/Tasks/PHASE_2E_TABLE_FLIGHT.md`, `Docs/CONTRACTS.md`, and the supplied diff. No commits made.

The core items checked out: moment transfer `M_ref + (r_ref - r_cg) × F` and its sign, fuel CG shift, air-relative flow, rate nondimensionalization (`pb/2V`, `qc/2V`, `rb/2V`), surface-stick sign mapping, exclusion of station loads, payload schema 10 field order, station/legacy behavior, determinism, snapshot restoration, and zero tick allocation.

## Findings

### 1. `SimCli performance` / `roll` omit `out-of-range=` for several reported table results

`Docs/CONTRACTS.md` requires that `performance` and `roll` add `out-of-range=` when a reported point held a table edge, and that such output validates nothing. The new tracking is incomplete:

- `SimCli/Program.cs:125-131`: the header’s `max-lift-to-drag` / `max-lift-to-drag-alpha-deg` comes from `MinimumSpeed(0)` but is never passed through `OutOfRange`.
- `SimCli/Program.cs:148-151`: `steady-roll-deg-per-s` comes from `PerformanceSolver.RollRate`, which evaluates full aileron and varying body rates against the tables, but `RollRate` has no out-of-range result and its flags are not added to the line’s `outside` mask.
- `SimCli/Program.cs:176-180`: the `stall=not-found-within-alpha-range` branch skips the `OutOfRange` evaluation even though the limiting stall point may have held an axis/range edge.
- `SimCli/PerformanceSolver.cs`: `RollSample.OutOfRange` is populated from the final sample evaluation (`Sample`), but `FlyRoll` only ORs the ranges returned by `Step`; the final sample’s flags are not included in `Roll.OutOfRange`. Trace rows also do not expose any flag.

These are direct gaps in the out-of-range contract, and no test currently exercises them.

### 2. Performance diagnostics ignore the declared table alpha minimum

`SimCore/AirframeDefinition.cs:156` exposes only `MaximumAlphaRad` from the table’s `Alpha.MaximumRad`. `SimCli/PerformanceSolver.cs:305-307` (`Flyable`) and `SimCli/PerformanceSolver.cs:497` (`RollStart`) check `Math.Abs(alpha) <= MaximumAlphaRad`, treating the usable range as symmetric about zero.

For a table whose declared range is asymmetric, e.g. `alpha_range: minimum -10, maximum 30` (as used by the synthetic test aircraft), points with alpha down to `-30°` are accepted as flyable/trimmable even though the declared usable range stops at `-10°`. A range such as `0..30` would accept negative-alpha trims as valid. This conflicts with the representation-independent diagnostics requirement that diagnostics read angle limits from the representation. The station model’s symmetric `IncidenceLimitRad` behavior should remain unchanged; the table path should enforce both `Alpha.MinimumRad` and `Alpha.MaximumRad`.

### 3. Test gaps that would not catch the above

- `SimTests/TableFlightTests.cs`: `TheWorldReportsEdgeHoldingWithoutChangingState` never compares state or hash before/after the tick despite its name; it only checks `LastAerodynamicRanges`.
- No test checks `SimCli performance` or `roll` output for `out-of-range=`, including the header, `steady-roll`, `stall=not-found-within-alpha-range`, or trace samples.
- No test covers a table with an asymmetric alpha range to verify the lower bound is enforced.
- The handoff acknowledges `2C-001` (no malformed schema 9 binary payload test) and `2D-003` (binary corruption not reaching per-term fields); schema 10 malformed/truncated coverage is still limited. I did verify by probe that trailing bytes after a schema 10 payload with a control block are rejected.

## Evidence

Commands run:

1. `git status --short && git rev-parse HEAD && ls`
   - Exit `0`. HEAD `5482ba0843916b18f2d8c681985f5e8a2963fb32`; worktree clean before builds.

2. `dotnet test SimTests/SimTests.csproj -c Release --filter FullyQualifiedName~TableFlightTests --no-restore`
   - Exit `1`. `NETSDK1004` assets file missing (expected before restore).

3. `dotnet test SimTests/SimTests.csproj -c Release --filter FullyQualifiedName~TableFlightTests`
   - Exit `0`. Restore/build succeeded; `Passed! - Failed: 0, Passed: 11, Skipped: 0, Total: 11`.

4. `dotnet test SimTests/SimTests.csproj -c Release --no-restore`
   - Exit `0`. Full Release suite: `Passed! - Failed: 0, Passed: 201, Skipped: 0, Total: 201`.

5. Temporary probe test (created inside `SimTests/ReviewProbeTests.cs`, then deleted): appended four trailing bytes to a baked schema 10 table airframe with an FBW control block, patched pack/section lengths, and called `SimDef.Load`.
   - Exit `1`: test failed with `System.IO.InvalidDataException : Invalid airframe control data length.` from `SimDef.ReadControl`. This confirms trailing bytes are rejected even when `control` is non-null: `ReadControl` checks exact remaining length.
   - A prior probe attempt had a compile error (`System.Linq` missing); the temporary file was removed in both cases.

Inspection commands included reads/greps of `SimCore/FlightDynamics.cs`, `SimCore/AerodynamicTables.cs`, `SimCore/SimDef.cs`, `SimCore/AirframeDefinition.cs`, `SimCore/SimWorld.cs`, `SimCli/ConfigBaker.cs`, `SimCli/PerformanceSolver.cs`, `SimCli/Program.cs`, `SimTests/TableFlightTests.cs`, `Docs/CONTRACTS.md`, and `Docs/adr/0003-aerodynamic-representations.md`.

## Verification limits

- Did not run the `SIM_INVARIANTS` build, format check, `verify-configs`, analyzer fixtures, PowerShell asset-handling script, or hosted CI.
- Only local Release tests and a temporary malformed-payload probe were run.
- No network access beyond NuGet restore.
