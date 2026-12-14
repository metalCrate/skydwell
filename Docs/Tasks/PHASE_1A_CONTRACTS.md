---
title: "MilSim Ticket 1A — World service and asset pack contracts"
status: design-note
last_verified: "2026-12-14"
sources:
  - "../ROADMAP.md"
  - "../CONTRACTS.md"
  - "../CONVENTIONS.md"
  - "../adr/0002-dotnet8-inlinearray-and-asset-baking.md"
---

# MilSim Ticket 1A — World service and asset pack contracts

Expected handoff: `Docs/Handoffs/PHASE_1A_CONTRACTS.md`.

## Objective

Specify the atmosphere and terrain interfaces and versioned `.simdef` format that Phase 1 implementations will share. Phase 0B has independent approval in Moldarium review #26. Submit the contract revision for independent review before implementing the services, baker, or airframe.

## Allowed modifications

- [Contracts](../CONTRACTS.md) for runtime interfaces, the pack format and compatibility rules.
- [Conventions](../CONVENTIONS.md) and [build enforcement](../BUILD_ENFORCEMENT.md) for directly affected unit or verification guidance.
- The Phase 1A handoff for design decisions, worked examples and independent review evidence.

## Acceptance criteria

1. **Atmosphere.** Specify the exact `IAtmosphereService` signature and sample type. Define world-position and simulation-time inputs, altitude reference, temperature in kelvin, density in kg/m³, sound speed and wind in m/s, and wind vector direction in the canonical world frame. Specify how ISA, wind and gust sampling behave at layer boundaries and for invalid or out-of-domain input. Define repeatability for the same configuration, seed, position and simulation time. Give a deterministic test-double example and describe how the airframe and other consumers share the interface.
2. **Terrain.** Retain the canonical `ITerrainService`, `RaycastLos`, `SampleSurface`, `TerrainRayHit` and `SurfaceSample` shapes unless an approved contract change is recorded. Specify world axes and units, surface normals and materials, first-hit ordering, hit distance, miss values and endpoint behavior. Specify the effective 4/3-Earth horizon model and where it applies relative to local surface sampling. Give flat and sloped test-double examples, with expected LOS hit and miss results.
3. **Asset format.** Define the versioned binary `.simdef` header and payload rules, including byte order, field sizes, role/section identification, lengths, and reader compatibility. Specify when the loader rejects an unsupported version, unknown required section, malformed length, or truncated pack before exposing data. Give a minimal byte-level pack example and a compatibility matrix. Keep role-discriminated YAML validation and authoring-unit-to-SI conversion in `SimCli` and keep `SimCore` free of runtime NuGet dependencies.
4. **Config identity.** Preserve the existing `ConfigSetHash` contract for ordinal normalized paths, count and length framing, complete pack bytes, SHA-256, and the 64-bit fold. Record one single-pack and one multi-pack golden vector with input bytes, order, digest and folded value. Specify how the loader finds the complete pack set and rejects duplicate normalized paths. Describe the planned `verify-configs` checks for the baker implementation ticket.
5. **Handoff and review.** Record the candidate SHA, decisions, worked examples, and any open questions. Obtain independent approval in Moldarium and preserve the reviewer report in Git. Once approved, the world-service and baker tickets can proceed in parallel, and airframe work can use test doubles implementing the approved interfaces.

## Knowledge to record

- Record the approved service signatures and deterministic sampling inputs with references to the contract sections.
- Record the approved pack version and compatibility policy, and point to the `ConfigSetHash` golden vectors.
- Record any unresolved cross-ticket dependency with its owner and the decision needed to unblock it.
