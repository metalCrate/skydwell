# Post-B1 follow-up — fuel-exhausted dual-regime EO/IR gating

Status: implemented and tested; independent delta review recorded below; user verification remains separate

## Scope and trigger

This is a small post-closure realism follow-up to Track B1, requested directly by the user after the B1 handoff. It does not reopen the B1 objective or change any B1 semantics for powered, legacy, snapshot, hash or persistence paths.

Observed edge: under B1_3 an empty tank zeros thrust and fuel flow while the stored dry/AB fractions still follow the throttle command. Under B1_6, `SimWorld.EoIr` drove the nozzle and plume only from those post-lag fractions, so a fuel-starved dual-regime aircraft with the throttle forward could still show a full afterburner plume while producing no thrust.

Requested behavior: when remaining fuel is zero, emit no plume and a cold nozzle, retaining Mach skin heating; leave fueled and legacy behavior unchanged.

Base: `dada4129c6f5c1f225c55e84cb8cd831b4da5445` (Track B1 closeout).

## Commit

| Commit | Role |
| --- | --- |
| `e1f348188822d3e809a492cb8cae6c6bf6ea5fa4` | Cool nozzle and suppress plume when dual-regime fuel is exhausted (4 files, +147/−18): runtime/thermal code, tests and B1_6 contract update. Independently reviewed in Round 1 under ticket 1693: APPROVED with two Low non-blocking findings F1/F2. |
| `338b34abeb1bfba6ea3759c4552cc8d7ddcc5555` | Address F1/F2 (2 files, +21/−5): move `EngineNoFuel` validation ahead of the rocket-motor early return and add ahead-observer intake assertions; records the Round-1 report. Round-2 independent recheck is recorded in the updated report. |
| Closeout docs commit (this handoff + updated `Docs/Handoffs/review-b1-engine-out-e1f3481.md`) | Review record only; no code/test/config change. |

## Implementation

- `ThermalSourceProfile.EngineNoFuel` is a runtime-only init property (never persisted; default `false`, so legacy/persisted profiles are unchanged). It is documented as valid only with `EnginePowerDriven`; `ValidateProfile` rejects `EngineNoFuel && !EnginePowerDriven` for every profile kind, including rocket-motor profiles (checked before their early validation return).
- `SimWorld.EoIr` sets `EngineNoFuel = !hasFuel` for dual-regime airframes, using `FlightDynamics.Mass(setup.Definition, fs.FuelBurnedKg).HasFuel` — the same strictly-positive remaining-fuel rule as runtime thrust/fuel (`Fuel.CapacityKg - FuelBurnedKg > 0`). Stored fractions continue to come from post-lag `fs.Engine`; no fuel state is added to snapshots/hashes.
- `ThermalSignatureModel` engine-driven evaluation:
  - if `EngineNoFuel`: nozzle temperature is `AmbientTemperatureK` (a cold greybody at ambient, still area/mask/emissivity-shaped) instead of the idle/MIL/AB endpoint blend, and all plume bands remain zero so no plume primitive is emitted;
  - otherwise the existing endpoint-anchored nozzle and nested plume formulas are unchanged;
  - Mach skin heating is untouched and remains present in both cases; the straight-duct intake compressor-face term also remains at its authored steady template temperature (no soak/cool-down model).
- Legacy (`EnginePowerDriven == false`) evaluation is untouched; `EngineNoFuel` cannot be set on that path.
- `Docs/CONTRACTS.md` B1_6 section now documents `EngineNoFuel`, the remaining-fuel rule, ambient nozzle / zero plume behavior, validation, the intake/no-soak limits and the extra tests.

## Tests added (2 facts; `EoIrLiveCouplingTests` 16 → 18)

1. `EngineOutCoolsNozzleAndRemovesPlumeWhileSkinHeatingRemains` — direct profile: fueled scene has nozzle + plume + skin (3 primitives); engine-out scene has nozzle + skin only (2), no non-opaque primitive; cold nozzle matches ambient-temperature greybody in SWIR/MWIR/LWIR and is cooler than the hot nozzle in MWIR/SWIR; skin bands are identical to the fueled scene and positive; plume-only engine-out profile emits nothing; `EngineNoFuel` without `EnginePowerDriven` throws `ArgumentOutOfRangeException` on both an aircraft profile and `DefaultRocketMotor`; from ahead, the nose intake primitive is identical in SWIR/MWIR_Cont/MWIR_Plume/LWIR and positive in MWIR/LWIR between hot and engine-out profiles.
2. `FuelStarvedWorldDropsPlumeAndCoolsNozzleWhileFractionsStillRespond` — live world: dual airframe spawned with `FuelBurnedKg == capacity`, throttle `1.0`, 30 ticks. Fuel stays at capacity; `DryPowerFrac > 0.99` and `AbPowerFrac > 0.5` (fractions still respond). Captured scene has no plume primitive; live profile is engine-driven and `EngineNoFuel`; nozzle equals ambient greybody; Mach skin is positive and identical in all bands to the same fractions with fuel; the fueled counterpart emits a plume and a hotter nozzle. Scene matches the reconstructed oracle.

## Verification actually run

On `e1f348188822d3e809a492cb8cae6c6bf6ea5fa4`:

- `dotnet build -c Release --nologo -v:minimal` → 0 warnings, 0 errors (final state `338b34a`).
- `dotnet format --verify-no-changes` → exit 0 (no formatting changes; workspace-load warning on stderr only); `git diff --check` clean.
- `EoIrLiveCouplingTests` → 18/18 pass.
- `B1LegacyGoldenTests` → 14/14 pass (also independently run by the reviewer at Round 2); all legacy pack/trajectory/schema goldens remain unchanged.
- Normal direct full suite → **total=1306 passed=1302 failed=0 skipped=4**, exit 0 on the final normal binary (`artifacts/b1-followup2-normal-final.log`). The first full normal run on `e1f3481` had one pre-existing process-wide Gen-0 allocation flake in `ChaffWorldTests` (expected 0, actual 232); immediate rerun and both final reruns were green, and this follow-up adds no runtime allocation path. The 4 skips are the pre-existing `SharedTableTests` local-CSV skips.
- `SIM_INVARIANTS=true` build (0 warnings/0 errors) + full suite → **total=1312 passed=1308 failed=0 skipped=4**, exit 0 (`artifacts/b1-followup2-invariants1.log`). Normal Release rebuilt afterward; the 1306-test run above is on that rebuilt binary. (The reviewer separately saw one pre-existing environment-sensitive allocation flake in `PkMonteCarloSuiteTests` on a first invariants run; its full rerun was green.)
- `SimCli verify-configs configs/` → `config-set-hash=0x9e3ec49cd3871533 airframes=4`; `configs/` diff empty.
- No schema, snapshot, hash, persistence, legacy-golden or `configs/` change: the runtime-only flag is not persisted; legacy EO/IR and all prior golden tests remain green in the full suite. Independent review confirmed `PayloadBytes` stays 330 and `EngineNoFuel=true` reads back as `false`/`EnginePowerDriven=false`.

## Independent review

Tickets **1693** (Round 1) and **1695** (Round 2) were handled by the same fresh non-author **`independent-reviewer`** as the B1 reviews, in its Moldarium session `track-b1-independent-reviewer`; both are manual independent delta reviews (no Pi `review_run`).

- **Round 1** — reviewed `e1f348188822d3e809a492cb8cae6c6bf6ea5fa4`; ticket 1693, approved outcome event **1694**. **APPROVED**, no blocking/Major/Medium/High findings, two Low non-blocking findings: **F1 Low** `EngineNoFuel` validation sat after the pre-existing `RocketMotor` early return, so a rocket profile with `EngineNoFuel=true` was accepted despite the absolute docs wording (owner EO/IR model owner + docs); **F2 Low** engine-out tests asserted only from astern, so the disclosed intake caveat was not directly locked in (owner EO/IR test owner). The report is `Docs/Handoffs/review-b1-engine-out-e1f3481.md`.
- **Round 2** — reviewed `338b34abeb1bfba6ea3759c4552cc8d7ddcc5555`, delta base `e1f3481`; ticket 1695, approved outcome event **1696**. **APPROVED**; **F1 and F2 both RESOLVED**, **no new findings**, no open IDs. Reviewer verified the two-file delta: validation moved before the rocket branch and a rocket rejection assertion added (probe confirms it now throws); ahead-observer hot/cold intake equality/positivity assertions added and probe-confirmed non-vacuous (MWIR 152.99, LWIR 118.389 W/sr; hot ahead count 3 vs cold 2). Round-2 gates independently run: Release build 0/0, format exit 0, `EoIrLiveCouplingTests` 18/18, normal full **1306/1302/0/4**, invariants **1312/1308/0/4**, `B1LegacyGoldenTests` 14/14, `verify-configs` hash unchanged; probe also confirmed `Mass.HasFuel`/`AdvanceDualRegime`/EO/IR fuel rule agree at `0`, one ULP below capacity, `capacity-1e-9`, `capacity`, above capacity and 2×capacity, with gradual exhaustion staying hot through `0.00460 kg` remaining and flipping cold at exactly `400 kg` burned; persistence `PayloadBytes=330` and `EngineNoFuel=true` reads back `false`.
- **Open findings: none. Outstanding review IDs: none.** Round 1 is preserved unchanged in the report; its report was committed with the fix delta in `338b34a`, and the Round-2 addendum is committed with this handoff in the closeout docs commit. No code, test, config or asset changes after `338b34a`.

Residual non-findings recorded by the reviewer, no action required: a rocket profile with both `EngineNoFuel=true` and `EnginePowerDriven=true` still passes validation because the documented invariant is only `EngineNoFuel => EnginePowerDriven`; rocket evaluation ignores engine fields and no runtime/persistence path sets them. On the tick that burns the final fuel, the EO/IR scene is already engine-out because it uses post-tick `FuelBurnedKg`, while that tick's thrust used start-of-tick fuel; the next tick has zero thrust. This matches post-tick evaluation and the documented absence of a cool-down transient.

## Limits

- No engine-out cool-down/soak transient: the nozzle is set directly to ambient temperature and the plume is switched off at zero usable fuel.
- "Cold nozzle" is an ambient-temperature greybody at the nozzle location, not an omitted nozzle; residual LWIR from the ambient cavity remains.
- The straight-duct intake compressor-face term remains at its authored steady template temperature during engine-out; it is not cooled or suppressed. (It is not visible from directly astern in the default template.)
- Fuel starvation is binary on remaining fuel `> 0`; there is no flameout/relight hysteresis or fuel-slosh/unporting model, and no new engine state is stored.
- All EO/IR values remain a steady radiometric mapping of the sampled fractions/fuel state; no additional time constants were introduced.

## User verification checklist

1. Inspect `e1f3481` (four files) against the requested behavior: zero plume, ambient-temperature nozzle, Mach skin heating retained, fueled and legacy paths unchanged.
2. Re-run `EoIrLiveCouplingTests` (18/18), normal full suite (1302 passed / 0 failed / 4 skipped of 1306), and invariants suite (1308 passed / 0 failed / 4 skipped of 1312); confirm format, build and config hash.
3. Confirm the independent review has no open findings and that `AGENTS.md` / `tools/radar-viewer/` remain unrelated and uncommitted.

## Knowledge to record

No separate knowledge record: the engine-out semantics, ambient-nozzle choice, remaining-fuel rule and intake/no-soak limits are documented normatively in `Docs/CONTRACTS.md` (B1_6).
