---
title: "MilSim Ticket 0B — Headless Bootstrap"
status: design-note
last_verified: "2026-12-14"
sources:
  - "../ROADMAP.md"
  - "PHASE_0A_DOC_REVIEW.md"
  - "../../AGENTS.md"
  - "../CONTRACTS.md"
  - "../BUILD_ENFORCEMENT.md"
---

# MilSim Ticket 0B — Headless Bootstrap

Assign one implementation agent after [Ticket 0A](PHASE_0A_DOC_REVIEW.md) closes. Use the actual simulator checkout and keep this ticket headless.

## Deliverables

- Scaffold `SimCore`, `SimCli` and `SimTests` on C# 12 and `net8.0`. Install the shared build settings, analyzer rules and style configuration from the [build enforcement templates](../BUILD_ENFORCEMENT.md).
- Implement the [0B scaffold contract](../CONTRACTS.md#phase-0b-scaffold-contract).
- Add the six-phase tick shell and the invariant-enabled build.
- In `SimTests`, cover the coordinate fixtures in Conventions, published RNG vectors, identical seeded runs, save/restore continuation, incompatible snapshot headers, scratch isolation, and warmed per-step allocation with an allocating control. In the invariant build, advance a finite synthetic world successfully, then inject NaN into one stored position component of an otherwise identical world and assert that the sweep rejects it.
- Run the isolated analyzer fixtures in [Build Enforcement](../BUILD_ENFORCEMENT.md#syntax-level-enforcement). Record build/test/format commands, per-fixture diagnostics and allocation counters as required by AGENTS.
- Leave `verify-configs` and its fixtures to Phase 1, when the YAML schema and baker are available.

## Scope boundary

Defer flight-model and radar physics, atmosphere and terrain physics, production asset baking, and client work. Use synthetic data and test doubles to exercise the scaffold.

## Exit gate

Pass the [Phase 0B acceptance checks](../../AGENTS.md#phase-0b-acceptance-checks) and record the results before parallel Phase 1 feature work begins.
