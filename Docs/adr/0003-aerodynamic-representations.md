---
title: "ADR 0003 — Aerodynamic representations"
status: accepted
last_verified: "2026-12-14"
sources:
  - "../INDEX.md"
---

# ADR 0003 — Aerodynamic representations

Accepted by the user on 2026-12-14.

## Context

The specifications required every aircraft to be the five-station model. Research reference data such as the F-16 model describes the whole aircraft as coefficient tables. Splitting those totals over five stations is not unique, so it would invent data.

## Decision

- Human and AI pilots of an aircraft use the same configured aerodynamic representation, rigid-body dynamics, actuator constraints and control laws. This replaces the five-station requirement.
- The five-station model stays a supported representation. A table-based whole-aircraft representation is added beside it.
- An airframe has exactly one representation. A hybrid needs its own documented decision.
- Atmosphere, mass properties, propulsion, control laws and integration are shared.
- Control limits and performance diagnostics no longer depend on station properties.

[CONTRACTS.md](../CONTRACTS.md#aerodynamic-representations) holds the required behavior.

## Consequences

- Aggregate coefficients cannot express localized damage. An aircraft using them is intact only.
- The table representation is not implemented. Its payload schema is fixed when it is, and existing packs and replay digests stay unchanged.
- It can be built and tested on synthetic tables. Real aircraft datasets are supplied by the user.
- Agreement with a reference model is model verification, not validation against the physical aircraft.
- World gravity and Earth shape are unchanged. A flat-Earth adaptation of a reference case that uses a rotating ellipsoid is internal verification and never a pass of that case.
- The Mach 2 validation milestone stays open. The F-16 research aerodynamics cannot satisfy it.
