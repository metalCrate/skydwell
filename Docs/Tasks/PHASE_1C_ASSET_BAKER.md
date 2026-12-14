# Phase 1C — Asset baker and loader

Implement the [approved Phase 1A baked asset format](../CONTRACTS.md#phase-1a-baked-asset-format), with production schema 1 payloads for the initial atmosphere and planar terrain services. Keep authoring dependencies in SimCli and runtime pack loading in SimCore.

- Validate YAML by role, convert quantities to SI, and bake deterministic `.simdef` files.
- Load only explicitly listed packs. Validate the full set before returning immutable services and the replay config identity.
- Implement `verify-configs` and `bake-configs`. Verify golden digests, malformed packs, role and version compatibility, and publication/readback.

[Implementation handoff and schema](../Handoffs/PHASE_1C_ASSET_BAKER.md)
