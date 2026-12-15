# Phase 2F — 6-DOF Axisymmetric Ordnance Solver Handoff

## 1. History & Past Context

- **Prior rollback (`886ad58`):** Three DeepSeek-implemented phases (`2F`, `2G`, `2H`, spanning 12 commits `07e712c`..`bfecda0`) were reverted on `main` in commit `886ad58` (`Revert Phases 2F through 2H`), returning the repository to the Phase `1S` / `2E` state (`f4148ed`).
- **Roadmap position:**
  - **Phases 0A & 0B:** Complete.
  - **Phase 1 (`1A`–`1S`, plus `2A`–`2E`):** Complete on synthetic and shared-mechanism checks; aircraft calibration gates remain deferred (`p51d` frozen in `draft`, `f16a` in `draft`).
  - **Phase 2 (Ordnance, Ballistics & Terminal Lethality):** Restarted cleanly from `886ad58` with this Phase `2F` vertical slice.

## 2. Current Repository State

- **Branch & HEAD:** `main` at `886ad58` (`Revert Phases 2F through 2H`).
- **Working tree:** Phase `2F` is implemented and verified locally, **uncommitted** in the working tree (ready to commit before or during independent review), with AgentSync event `238` published (`implementation_changed`).
- **Modified & added files (12 implementation/test/doc files + this handoff):**
  - `Docs/ORDNANCE_SCHEMA.md` — YAML and binary schema specification for `role: ordnance` (role `4`, section `1`, payload schema `1`).
  - `Docs/INDEX.md`, `Docs/CONTRACTS.md`, `Docs/ROADMAP.md` — linked `ORDNANCE_SCHEMA.md`, added Phase `2F` contract and implementation status.
  - `SimCore/OrdnanceDefinition.cs` — immutable `OrdnanceDefinition`, `OrdnanceDragPoint`, `OrdnanceMotorStage`, `OrdnanceState`, piecewise-linear `EvaluateCd`, `EvaluateMassKg`, and pressure-scaled `EvaluateThrustN` (0 N floor).
  - `SimCore/OrdnanceDynamics.cs` — 6-DOF axisymmetric rigid-body solver: `IAtmosphereService` sampling (`P = rho * R * T`), air-relative velocity, `CxK * Cd(Mach)` drag at `-dist_from_cm_to_stab_m` along body X, 3-axis `WdK` angular damping, mass-ratio inertia scaling, Euler rate integration, exponential attitude update, and nonfinite state guard (`InvalidOperationException`).
  - `SimCore/SimDef.cs` — `SimDefRole.Ordnance = 4`, `SimDefSet.Ordnances`, and `ReadOrdnance`.
  - `SimCore/SimWorld.cs` — `SimWorld.CreateOrdnance`, `OrdnanceState`, snapshot schema `8` across `CaptureSnapshot` / `TryRestoreSnapshot` / `CloneForScratch` / `ComputeStateHash`, leaving scaffold (`1`) and airframe (`2`–`7`) schemas and replay digests untouched.
  - `SimCli/ConfigBaker.cs` — `role: ordnance` YAML validation and deterministic binary baking.
  - `SimTests/OrdnanceTests.cs`, `SimTests/OrdnanceFixtures/synthetic-ordnance.yaml`, `SimTests/SimTests.csproj` — 6 unit and gate tests.

## 3. Local Verification Results

All checks ran after the final code edit:
- `dotnet format --verify-no-changes`: **passed** (exit code 0).
- `dotnet build -c Release`: **passed** (0 warnings, 0 errors).
- `dotnet test -c Release --no-build`: **passed** (`292` passed, `0` failed, `4` skipped private NESC/reference tests).
  - Includes all 6 tests in `SimTests.OrdnanceTests`, including `0 B` allocated and `0` Gen-0 collections per substep after warmup.
- `dotnet test -c Release -p:SimInvariants=true`: **passed** (`293` passed, `0` failed, `4` skipped).
- `dotnet run --project SimCli -c Release --no-build -- verify-configs configs/`: **passed** (`atmospheres=1 terrains=1 config-set-hash=0xff34a221fc8e9829 airframes=1`).

## 4. Review Status & Blocker in Previous Session

- **Independent review (`review_agent`) has NOT been run yet.**
- The previous Antigravity session did not have the `moldarium` MCP `review_agent` tool bound (it was wired into Antigravity's MCP config by another session after the current session had already started).

## 5. Next Steps (In Order)

1. **Commit Phase 2F** on `main` (including this handoff) so there is a concrete Git SHA for independent review.
2. **Run independent `review_agent`** against the Phase `2F` commit, record the review report under `Docs/Handoffs/` and in Moldarium, and resolve any findings (without self-approval, per `AGENTS.md`).
3. **After Phase 2F is approved, proceed along Roadmap Phase 2 in vertical slices:**
   - **Phase 2G — Guided Ordnance (Aero Lift, Fin Steering, TVC & PN/APN Autopilot):**
     - Bounded normal force (`cn_max * tanh(cn_alpha * sin(alpha) / cn_max)`), induced drag, fin steering, attitude/rate autopilot with TVC augmentation, HOBS turn-in with anti-loop latch, drift-free canonical guidance clocks (20–30 Hz midcourse, 50–100 Hz terminal at $t_{\text{go}} < 2\text{ s}$), world-owned track estimate, new payload/snapshot schemas (keeping unguided schema `1` / snapshot `8` intact).
   - **Phase 2H — 3-DOF Ballistic Solver:**
     - Gun projectiles (Gaussian launch dispersion, `ballisticCaliber`, temperature/altitude density drop) + chaff clouds and flares (time-varying drag, bloom/burnout).
   - **Phase 2I — Terminal Lethality:**
     - Analytical swept CPA fuzing (`< 1e-3 m` at Mach 5 head-on at 120 Hz and 25 Hz), arming delay, directional proximity/frag-cone model, discrete subsystem kill flags, and automatic `.replay` dump on failing shots.
   - **Phase 2J — Offline DLZ Baker (`SimCli`):**
     - Sweep missile configs across altitude/Mach/aspect grids into compact lookup tables for HUD shoot cues.

## Knowledge to record

- `SimCore` Phase 2F unguided ordnance uses production role `4`, section `1`, payload schema `1`, and snapshot schema `8` (`SimCore/SimDef.cs`, `SimCore/SimWorld.cs`), computing ambient pressure as `DensityKgM3 * 287.05287 * TemperatureK` inside `OrdnanceDynamics` so `AtmosphereSample` and all Phase 1 tests/digests remain unchanged (`SimCore/OrdnanceDynamics.cs`).
