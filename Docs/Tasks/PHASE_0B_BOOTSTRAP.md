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
- Implement the [core contracts](../CONTRACTS.md), guarded math, the generational handle pool, deterministic random streams, the fixed-capacity causal-event ring, and state hashing and snapshot compatibility checks.
- Add the six-phase `AdvanceSteps` shell, invariants build and synthetic fixtures for replay, scratch isolation and allocation measurement.

## Scope boundary

Defer flight-model and radar physics, atmosphere and terrain physics, production asset baking, and client work. Use synthetic data and test doubles to exercise the scaffold.

## Exit gate

Pass the [Phase 0B acceptance checks](../../AGENTS.md#phase-0b-acceptance-checks) and record the results before parallel Phase 1 feature work begins.
