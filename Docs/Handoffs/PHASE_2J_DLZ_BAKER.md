# Phase 2J — Offline DLZ Baker Handoff

## 1. Summary

Implemented **Phase 2J** on top of the approved Phase 2G/2I cleanup baseline (`c5e3110`):

- **Schema & Loader (`Docs/ORDNANCE_SCHEMA.md`, `Docs/CONTRACTS.md`, `Docs/ROADMAP.md`, `SimCore/DlzTable.cs`, `SimCore/SimDef.cs`):**
  - Added production role `6` (`SimDefRole.Dlz`), section `1`, payload schema `1` encoding a 5D DLZ lookup table over `(launch_altitudes_m, launch_machs, target_altitudes_m, target_machs, target_aspects_rad)` with `(RMinM, RNeM, RMaxM)` brackets.
  - `DlzTable.Evaluate` performs edge-clamped 5D multilinear interpolation with zero managed allocations.
- **Offline DLZ Baker (`SimCli/DlzBaker.cs`, `SimCli/Program.cs`):**
  - Added `SimCli bake-dlz <pack-directory> <ordnance> <atmosphere> <grid-yaml> <output-simdef>` and `DlzBaker.Bake`.
  - Sweeps each grid cell via binary-search flyouts using `OrdnanceDynamics` + `TerminalLethality.RunShot` into pre-indexed slots (`Parallel.For`), guaranteeing bit-identical `.simdef` output across sequential and parallel runs.
- **Tests (`SimTests/DlzTests.cs`):**
  - 3 tests on a synthetic missile + coarse 32-cell grid covering sequential vs. parallel bit-identical baking, 5D multilinear interpolation & clamping + `0 B` / `0` Gen-0 allocation gate, and axis/bracket validation.

## Knowledge to record

- `SimCore` Phase 2J DLZ lookup tables use production role `6` (`SimDefRole.Dlz`), section `1`, payload schema `1`, baked deterministically offline by `SimCli bake-dlz` (`DlzBaker.Bake`) via pre-indexed parallel `OrdnanceDynamics` + `TerminalLethality.RunShot` binary-search flyouts and queried at runtime with zero-allocation 5D multilinear interpolation (`SimCore/DlzTable.cs`, `SimCli/DlzBaker.cs`).
