# R-74M2 live ordnance battery expiry — implementation handoff

Status: approved by independent review #1775 on `e85de3a0d32c01076b1a7d5ac38a4e5381946d85`; findings none.

## Scope and objective

Moldarium objective `r74m2-live-battery-expiry` was registered as event `1762` and approved by the user as event `1763`. Its five criteria are authorized; the four implementation criteria completed as events `1770`–`1773`, and verification batch `1774` records the final gates and review trail. The approved slice implements live guided-ordnance battery expiry and explicitly excludes IR LOAL/midcourse datalink fusion and pre-launch IR gimbal cueing.

Two proposal-only follow-ons were queued under session `r74m2-follow-ons`:

- **`r74m2-ir-gimbal-cueing`** (event `1764`): opt-in pre-launch seeker cueing/gimbal slew and initial slave state for 60–70° off-axis acquisition, preserving the caged default and addressing Gen 4's current fixed body-+X caged start with no search scan or cue API.
- **`r74m2-ir-loal`** (event `1765`): opt-in IR midcourse INS/datalink guidance followed by terminal IR handoff, without implicit LOAL or weakening the existing `midcourse_datalink: true` rejection.

Neither follow-on is implemented by this slice. They remain proposed objectives awaiting user approval and separate implementation slices.

## Delivered contract

- **Authoring and binary compatibility.** `role: ordnance` accepts optional root `max_battery_s` in seconds. Omission or explicit `Infinity`/`+Infinity` means unlimited and emits no new section, so legacy packs remain byte-identical. A finite value must be positive; zero, negatives, NaN and nonnumeric input are rejected as `InvalidDataException`. Finite values are appended as optional role-local binary section `31` (`flags=0`, `version=1`, payload length `8`, little-endian `f64`), loaded into `OrdnanceDefinition.MaxBatteryS`, and rejected on malformed payload, wrong role/header fields or duplicate/invalid placement.
- **Deadline semantics.** `OrdnanceDynamics.Step` and `StepGuided` allow another complete fixed step only when `flight_time_s + dt <= max_battery_s + 1e-9 * max(dt, max_battery_s)`. The deadline endpoint is inclusive and a step never crosses it. Once no complete step fits, the solver returns the state unchanged (and guidance state unchanged for guided rounds); no further guidance, thrust, drag or attitude update occurs. A battery shorter than one timestep therefore never integrates.
- **Single-body live play.** `SimWorld.HasOrdnanceBatteryExpired` exposes the derived expiry condition. `SimWorld` skips stepping an expired round, and `TerminalLethality.RunShot` breaks before the first step that would not complete, preserving its previous hit/no-hit behavior up to the deadline.
- **Multi-body live play.** At the start of a tick with no complete step remaining, `StepMultiBodyKinematics` sets `pendingDespawn`, stages one `EventCode.BatteryExpired` event (reason `None`, subject set to the ordnance handle), and skips integration. `ResolveMultiBodyFuzesAndLethality` skips that pending entity, so it cannot detonate or emit `FuzeTriggered` on the expiry tick; the existing lifecycle flush emits the staged event and despawns the entity. No new state fields or snapshot schema version were added.
- **DLZ interaction.** `DlzBaker`'s evading `TryHit` loop also breaks on the live expiry condition. The asset's `max_battery_s` therefore constrains DLZ shots even when the grid omits its independent root `max_battery_s`; when both exist, the earlier cutoff applies. The grid key remains an evaluator-only cap.
- **Model limit.** The battery is a scalar flight-time cutoff, not an energy, voltage, cooling or guidance-quality model. There is no partial-step integration.

Candidate commit `e85de3a0d32c01076b1a7d5ac38a4e5381946d85` contains the implementation, tests and active documentation updates:

- Core/baker: `SimCore/OrdnanceDefinition.cs`, `SimCore/OrdnanceDynamics.cs`, `SimCore/SimDef.cs`, `SimCore/Contracts.cs`, `SimCore/SimWorld.cs`, `SimCore/SimWorld.Soa.cs`, `SimCore/TerminalLethality.cs`, `SimCli/ConfigBaker.cs`, `SimCli/DlzBaker.cs`.
- Tests: new `SimTests/LiveBatteryTests.cs` (18 cases) and an update to `SimTests/B1ContractTests.cs` so its forward-compatibility probes use still-unknown section `32` after section `31` became the battery section.
- Contracts: `Docs/ORDNANCE_SCHEMA.md`, `Docs/CONTRACTS.md`, `Docs/design/R3C_DLZ_CONSTRAINTS.md`.

## Validation evidence

All gates below were run by the lead on the reviewed candidate `e85de3a0d32c01076b1a7d5ac38a4e5381946d85`; the independent reviewer had no command/write tools and performed static review only.

| Gate | Result |
| --- | --- |
| `dotnet format --verify-no-changes --no-restore` | exit 0; only the known workspace-load warning was printed |
| `dotnet build -c Release --no-restore -m:1 -nodeReuse:false --nologo` | succeeded, 0 warnings, 0 errors |
| Focused `LiveBatteryTests` via `Skydwell.XunitRunner` | 18 passed, 0 failed |
| Focused `B1ContractTests` via `Skydwell.XunitRunner` | 13 passed, 0 failed |
| Full Release suite via `Skydwell.XunitRunner` | **1434 total, 1430 passed, 0 failed, 4 skipped** (xunit 77.153 s, wall 77.264 s) |
| Release build with `-p:SimInvariants=true`; full suite | **1440 total, 1436 passed, 0 failed, 4 skipped** (xunit 74.811 s, wall 74.985 s); normal Release rebuilt afterward, 0 warnings/0 errors |
| `dotnet run --project SimCli -c Release --no-build -- verify-configs configs/` | exit 0: `atmospheres=1 terrains=1 config-set-hash=0x9e3ec49cd3871533 airframes=4` |
| `LegacyGuidancePackAndStateHashRemainByteIdentical` | passed; legacy pack/state hash unaffected |
| `DlzOptionalBatteryAndLethalKillConstraintsNarrowEngagementEnvelope` | passed |

The four skips are the pre-existing shared-table cases that require `SKYDWELL_REFERENCE_ROOT`; they are unrelated to this slice. No `configs/` file changed, no optional benchmark was added, and no push was performed. The focused suite covers omitted/Infinity byte identity, finite round-trip, invalid YAML/direct constructor/section payloads, wrong role/header/length, inclusive deadline matching an unlimited baseline, frozen post-expiry state and guidance, sub-timestep no-integration, single-body `RunShot` non-detonation versus unlimited detonation, live multi-body non-detonation through a proximity-fuse counterfactual, deterministic `BatteryExpired`/despawn and clone/restored-snapshot hash equality.

## Independent review

- **Request:** `#1775`, linked to objective `r74m2-live-battery-expiry` and verification batch `1774`.
- **Run / outcome:** `5ee23dfc7a74450982d7aa2cfd8f5aac` / outcome `#1776`, verdict **`approved`**, findings **`[]`**, decision `continue`, duration 72.9 s. The first `review_wait` returned a transport `REQUEST_TIMEOUT` because it exceeded the client timeout while the run was still active; `review_status` reported `running`, and a second wait completed normally with `outcome_id` `1776`.
- **Report:** [review-1775-5ee23dfc7a74450982d7aa2cfd8f5aac.md](review-1775-5ee23dfc7a74450982d7aa2cfd8f5aac.md), SHA-256 `5773d3c09aab7ad8b3e8def8e0613a0d757ab60a492ef49adc6fae2056cf49e0`.
- **Reviewer result.** The independent Pi reviewer (model `openrouter/deepseek/deepseek-v4.1-flash-1214`, high) found the candidate within the approved battery-expiry slice, confirmed the deferred follow-ons were proposal-only, and reported no technical findings. It noted that its static review did not run commands or tests; all gate evidence above is lead-run. The report's scope sentence accidentally says the baker "rejects missing" `max_battery_s`; the implemented and tested contract is that **omission is accepted as unlimited** and only nonpositive/nonfinite/nonnumeric explicit values are rejected. This is a wording issue in the automated report, not a technical finding.
- **Review decision.** The reviewer kept verification open only until this verdict is committed under `Docs/Handoffs/` and objective bookkeeping is updated. This handoff, the committed review report and the task-log/checklist entries are the docs-only closure for that requirement; the final closure commit is a child of approved `e85de3a0d32c01076b1a7d5ac38a4e5381946d85` and changes no reviewed source, test or config.

## Repository hygiene

The pre-existing ` M AGENTS.md` and untracked `tools/radar-viewer/` were not modified, staged or committed by this slice. Only the candidate implementation/tests/docs were committed in `e85de3a0d32c01076b1a7d5ac38a4e5381946d85`; the closure commit adds this handoff, the review report and task bookkeeping only.
