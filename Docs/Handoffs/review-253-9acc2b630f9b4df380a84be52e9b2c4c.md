# Automated review

Commit: d67b19709618ccfe5a58b8f70bd1b59fd99fb065

Model: openrouter/deepseek/deepseek-v4.1-flash-1214 (high)

APPROVED

## Scope

Reviewed Phase 2H 3-DOF ballistic/decoy solver against the supplied diff and `Docs/CONTRACTS.md:581-585`:

- Ballistic schema, validation and baking: `SimCore/BallisticDefinition.cs`, `SimCli/ConfigBaker.cs`, `SimCore/SimDef.cs`.
- Dynamics, dispersion, drag, decoy bloom/burnout: `SimCore/BallisticDynamics.cs`.
- World integration, snapshots, hashing and cloning: `SimCore/SimWorld.cs`.
- Tests and documentation: `SimTests/BallisticTests.cs`, `Docs/ORDNANCE_SCHEMA.md`, `Docs/CONTRACTS.md`, `Docs/ROADMAP.md`, `Docs/Handoffs/PHASE_2H_BALLISTICS.md`.

The payload layout matches the documented role `5`/section `1`/schema `1` format. The drag and gravity equations, air-relative velocity handling, reference-area bloom, intensity/burnout logic, Gaussian dispersion, snapshot schema `10`, and state-hash coverage match the contract. Existing ordnance and airframe schemas remain unchanged. The findings below are low-severity documentation, API-default, and test-coverage issues; no blocking physics or regression defect was found.

## Findings

- **Low — The ballistic YAML example is invalid and contradicts its own validation rule.** `Docs/ORDNANCE_SCHEMA.md:108` labels the `decoy` block "Optional for projectile", and the example at `Docs/ORDNANCE_SCHEMA.md:99-109` combines `kind: projectile` with a `decoy` block. `BallisticDefinition` rejects any projectile carrying a decoy block, and the bullet at `Docs/ORDNANCE_SCHEMA.md:121` correctly says it is forbidden. The example and comment should be corrected.
- **Low — Launch dispersion is silently disabled by default despite a nonzero asset parameter.** `SimWorld.CreateBallistic` at `SimCore/SimWorld.cs:213` defaults `applyDispersion` to `false`, so `CreateBallistic(dt, seed, ..., assets, "ball.simdef", "air.simdef", initial)` ignores a nonzero `dispersion_rad` unless the caller supplies an additional opt-in argument not described in the contract or schema. The tests always pass `applyDispersion: true` at `SimTests/BallisticTests.cs:79`, so the default behavior is not pinned by tests.
- **Low — Ballistic binary/validation coverage remains narrow.** `SimTests/BallisticTests.cs:18` checks normal bake/load round-trips, two decoy/projectile validation cases and one invalid mass through the baker, but does not cover malformed/truncated ballistic payloads, unsupported section schema versions, non-monotonic/negative `cd_curve` entries, invalid decoy bounds, or a distinct flare bloom/burnout path. These branches are implemented and appear correct by inspection, but regressions in them would not be caught by the current suite.

## Evidence

The environment initially lacked the Windows `PROGRAMFILES` variable, causing NuGet/dotnet failures. Successful commands were run with `PROGRAMFILES`, `PROGRAMFILES(X86)`, `COMMONPROGRAMFILES`, `COMMONPROGRAMFILES(X86)`, `PROGRAMDATA`, `ALLUSERSPROFILE`, `PUBLIC`, and `MSBUILDDISABLENODEREUSE=1` set via `env`; commands below are shown as run.

| Command | Exit | Observed |
|---|---:|---|
| `git status --short && git rev-parse HEAD && ls` | 128 | `fatal: not a git repository`; export contains no `.git` metadata. |
| `dotnet format --verify-no-changes` | 1 | `Restore operation failed` (`path1` environment issue). |
| `dotnet build -c Release` | 1 | NuGet/MSBuild `Value cannot be null. (Parameter 'path1')` environment issue. |
| `export 'PROGRAMFILES=C:\Program Files' ...; dotnet build -c Release -m:1 -nodeReuse:false --nologo` | 0 | `Build succeeded. 0 Warning(s), 0 Error(s)`. |
| `env ... dotnet build -c Release --no-restore --nologo -m:1 -nodeReuse:false` | 0 | `Build succeeded. 0 Warning(s), 0 Error(s)`. |
| `env ... dotnet test -c Release --no-build --nologo -m:1 -nodeReuse:false` | 0 | `Passed! - Failed: 0, Passed: 307, Skipped: 4, Total: 311`. |
| `env ... dotnet test -c Release -p:SimInvariants=true --artifacts-path /tmp/moldarium-invariants --nologo -m:1 -nodeReuse:false` | 0 | `Passed! - Failed: 0, Passed: 308, Skipped: 4, Total: 312`. |
| `env ... dotnet run --project SimCli -c Release --no-build -- verify-configs configs/` | 0 | `atmospheres=1 terrains=1 config-set-hash=0xff34a221fc8e9829 airframes=1`. |
| `env ... dotnet format --verify-no-changes --no-restore` | 0 | Format check passed with a workspace-loading warning. |

## Verification Limits

- The disposable export has no `.git` metadata, so commit/parent verification relied on the supplied diff and working tree.
- The four `SharedTableTests` were skipped because their private reference inputs are unavailable.
- No temporary probes were added; the low findings are based on direct code/document inspection and the existing test suite.
- Hosted CI, PowerShell asset-handling scripts, and analyzer-fixture scripts were not run.

```findings
[
  {
    "severity": "low",
    "title": "Ballistic YAML example permits decoy for projectile despite validation forbidding it",
    "location": "Docs/ORDNANCE_SCHEMA.md:108"
  },
  {
    "severity": "low",
    "title": "CreateBallistic defaults applyDispersion to false and silently ignores asset dispersion_rad",
    "location": "SimCore/SimWorld.cs:213"
  },
  {
    "severity": "low",
    "title": "Ballistic binary and validation test coverage is narrower than the schema contract",
    "location": "SimTests/BallisticTests.cs:18"
  }
]
```
