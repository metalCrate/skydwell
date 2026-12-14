# Phase 1B — World services

Implement the [approved Phase 1A world service contracts](../CONTRACTS.md#phase-1a-world-service-contracts) for the initial headless world. Review the services independently from the baker.

- Implement the 0–20 km atmosphere, altitude-interpolated winds and a seeded, bounded gust field.
- Implement finite, bounded planar terrain. The same service represents a flat surface or a slope. Apply the specified curvature correction in line-of-sight queries.
- Cover the reference samples, bounds, air and terrain query repeatability, endpoint behavior and warmed allocations with Release tests.

[Implementation handoff](../Handoffs/PHASE_1B_WORLD_SERVICES.md)
