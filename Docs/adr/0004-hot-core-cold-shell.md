---
title: "ADR 0004 — Hot core and cold shell"
status: design-note
last_verified: "2026-12-16"
sources:
  - "../CSHARP_MILSIM_RULES.md"
  - "../CONTRACTS.md"
  - "../FUTURE_WORK.md"
---

# ADR 0004 — Hot core and cold shell

Proposed. Not accepted. Only the user accepts it.

## Context

The zero-allocation rule applies to everything reachable from `AdvanceSteps`. Slice 3E-3 needed 16 rechecks (reviews 423 to 483). Rechecks 4 to 16 chased one problem: hashing an arbitrary `ITerrainService` by reflection. That loop ended with the `IDeterministicTerrainDigest` forward-fix (`a97abb3`).

`SimTests/WorldBenchmark.cs` (`SKYDWELL_BENCH=1`, Release build) measured a multi-body world at 120 Hz. With radars off, 130 platforms cost 0.14 ms per tick, about 2% of the 8.33 ms budget, with no Gen-0 collections. The cost that exceeds the budget is RF work with 130 scanning radars, not orchestration. See [FUTURE_WORK.md](../FUTURE_WORK.md) for the measurement caveats.

## Proposal

1. **Hot core.** Strict zero allocation, `Span<T>`, pure deterministic kernels, and the allocation gates stay for flight, ordnance, ballistics, RF and EW (`RfCulling`, `ApertureScheduler`, `WaveformEmitter`, `FrontEndReceiver`, `CounterCountermeasureGate`, `TrackerAndFusion`), and later EO/IR kernels.
2. **Cold shell.** `SimWorld` orchestration, event queues, spawning, terrain digests, scenario setup, asset loading and reporting use ordinary deterministic C#. Fixed iteration order, explicit RNG streams and explicit state hashing remain mandatory. Preallocated buffers may stay. No reflection-based state walkers, and no allocation gates on these paths unless a profile shows GC pauses.
3. **Boundary rule.** The hot core receives only baked, hashable, blittable data. References and identities are resolved to indices before the tick. World state holds no objects whose hash cannot be defined by the object itself.
4. **Platform.** Decide whether pose, velocity, signatures and mounts move into a platform concept separate from `Airframe`. See FUTURE_WORK. This is its own reviewed slice with a snapshot schema change.
5. **Config format.** Keep binary `.simdef` packs. Changing the format changes `ConfigSetHash`, pack schemas and every replay digest. Revisit only if the small-role codecs keep costing review time.

## Consequences

- Review effort concentrates on kernels and replay gates, not on orchestration allocation.
- Relaxing the rule on the shell does not change the determinism requirements.
- Items 4 and 5 need their own decisions and recheck budget. This ADR does not authorize them.

## Not settled

- Whether any shell path needs a measured allocation budget.
- Whether the RF cost at 100+ scanning radars needs a design change. Profile first.
