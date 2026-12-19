---
title: "MilSim specification index"
status: locked
last_verified: "2026-12-14"
sources:
  - "CSHARP_MILSIM_RULES.md"
  - "CONTRACTS.md"
  - "CONVENTIONS.md"
---

# MilSim specification index

## Authority

This index takes precedence over [CONTRACTS.md](CONTRACTS.md), followed by the [C# MilSim rules](CSHARP_MILSIM_RULES.md), domain design notes and research notes. [Conventions](CONVENTIONS.md) and accepted ADRs for the [world frame](adr/0001-world-coordinate-frame.md) [.NET 8, inline storage and asset baking](adr/0002-dotnet8-inlinearray-and-asset-baking.md) and [aerodynamic representations](adr/0003-aerodynamic-representations.md) resolve unit, coordinate, tooling and flight-model choices within that hierarchy.

## Simulator repository

Use C# 12 and `net8.0`. The build-only analyzer lives in `SimCore.Analyzers/` and isolated analyzer fixtures live under `SimTests/AnalyzerFixtures/`. The simulator repository contains `SimCore/`, `SimCli/`, `SimTests/`, `configs/`, `Docs/` and `Client/`. `SimCli` validates YAML, converts units, and bakes versioned `.simdef` packs. `SimCore` consumes the baked packs with zero runtime NuGet dependencies. The [simulator checklist](../AGENTS.md) defines completion.

## Roadmap

Follow the [headless-first implementation roadmap](ROADMAP.md) for phase ordering and exit gates.

## Document status vocabulary

| Status | Meaning |
| --- | --- |
| `locked` | Normative specification within its authority level |
| `accepted` | Adopted architecture decision |
| `design-note` | Active design or planning guidance subordinate to locked contracts |
| `research-note` | Historical, technical or empirical reference |
| `deferred-spec` | Specification for a feature outside current v1 implementation scope |
| `superseded` | Historical pointer. Follow `superseded_by` for active guidance. |

Asset calibration statuses are separate from document statuses.

## Phase 0 tickets

- [Documentation review](Tasks/PHASE_0A_DOC_REVIEW.md)
- [Headless bootstrap](Tasks/PHASE_0B_BOOTSTRAP.md)

## Asset authoring

- [Airframe YAML schema](AIRFRAME_SCHEMA.md)
- [Ordnance YAML schema](ORDNANCE_SCHEMA.md)
- [Sensor & EW YAML schema](SENSOR_SCHEMA.md)

## Domain and research notes

- **Phase 4 (EO/IR Seekers, CPU IIR & Multi-Sensor Fusion):** [Phase 4 architecture synthesis](design/PHASE_4_EOIR_ARCHITECTURE.md), [adversarial guardrails](Reports/EOIR_GUARDRAILS.md), [radiometry & countermeasures](Reports/EOIR_SPECIF_01.md), [seekers, CPU IIR & passive sensors](Reports/EOIR_SPECIF_02.md), and [cross-domain fusion & datalinks](Reports/EOIR_SPECIF_03.md)
- [Sensor unification and v1 scope](design/SENSOR_UNIFICATION.md)
- [Sensor taxonomy](research/SENSORS_01.md) and [sensor processing](design/SENSORS_PROCESSING.md)
- [Five-station flight model](design/SIMPLIFIED_FM.md) and [common simulation problems](design/COMMON_PROBLEMS.md)
- [Visualization](design/VISUALIZATION.md), [GPU usage](design/MILSIM_GPU_USAGE.md) and [other simulator pillars](design/MILSIM_R_OTHER.md)
- [Post-v1 extension notes](design/MILSIM_POST_V1.md). Implement only the v1 hooks. Features tagged `[post-v1]` are deferred.
- [War Thunder airframe research](research/WT_FM.md) and [ordnance research](research/WT_ORDNANCE_FM.md)
- [Reference airframe candidates, unverified](research/REFERENCE_AIRFRAMES.md)

## Archive

- [Superseded code practice](archive/MILSIM_CODE_PRACTICE.md)
- [Superseded project hygiene](archive/MILSIM_PROJ_HYGIENE.md)
