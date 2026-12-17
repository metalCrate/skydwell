---
title: "Future work and known gaps"
status: design-note
last_verified: "2026-12-16"
sources:
  - "ROADMAP.md"
  - "CONTRACTS.md"
---

# Future work and known gaps

Unscheduled items found during development. Each entry says what is true now, why it matters and where to look. Move an entry into [ROADMAP.md](ROADMAP.md) or a ticket when it is scheduled, and delete it when closed. Entries are observations, not accepted decisions.

## Chaff is a decoy target, not an obscurant

**Now.** A chaff cloud is a 3-DOF ballistic body. `BallisticDynamics.Step` applies gravity, wind and quadratic drag. The drag area blooms to `bloom_area_multiplier` over `bloom_time_s`. Intensity ramps from 0.2 to 1.0 times `peak_intensity` over the bloom and is 0 after `burn_time_s`. `BuildRadarTargetDescriptors` in `SimCore/SimWorld.Rf.cs` turns an active cloud into a Swerling 1 target with `peak_rcs_m2 × intensity` at every aspect. The radar tracks it as its own, separate track.

**Gap.** `FrontEndReceiver` already adds chaff power to the interference term through `ChaffInCellRcsM2`, with processing gain. `SimWorld` sets that field to `0.0` (`SimWorld.Rf.cs`, line 22), so a cloud never masks an aircraft that shares its range-Doppler cell. Chaff produces false targets only.

**Missing.**
- Feed `ChaffInCellRcsM2` from clouds that share the target's range and Doppler cell.
- A dispenser model. Today one `SpawnBallistic` makes one body, with no bursts or corridors. `ChaffDeployed` exists as an event code. Check whether anything emits it.
- Doppler spread that follows the cloud's deceleration relative to its parent.

## Radar spikes at 130 scanning platforms

**Now.** `SimTests/WorldBenchmark.cs` (run with `SKYDWELL_BENCH=1`) measures 130 airframes with radars on in RWS. The original run had all 130 radars emitting on the same tick every 8 ticks (mean 1.98 ms/tick, p50 0.15 ms, p99 35.6 ms, max 51.7 ms) and a two-tick tracker-predict tail. The cause was `StepEsa` keying search cadence off `SttAccumS`, which starts at 0 for every radar; offsetting `SearchAccumS` before that fix had no effect because `StepEsa` ignored it.

After the search-phase stagger (slot golden-ratio phase in `SearchAccumS`, MSA seconds / ESA unitless) and RF prefilter/reuse changes, emissions spread to 15-18 radars per tick and steady-state ticks cost about 1 ms (warmed p50 ~1.1 ms, warmed max under the 8.33 ms budget from episode 4 onward). The cold-run `WorldBenchmark` p99 is still about 9.5 ms because the first 2-3 episodes pay tiered-JIT warm-up (episode 0 median ~9.8 ms, episode 1 ~8.0 ms, episode 2 ~7.2 ms); this is a benchmark warm-up artifact, not a periodic tick spike. A warmed benchmark run would be needed to measure steady-state p99 cleanly.

**Ruled out.** *All radars dwelling on the same tick* was the original cause and is now spread deterministically. *Cold first tick of each episode* is not the steady-state spike: cold first ticks average ~2 ms, while the remaining cold p99 comes from tier-0 code across early episodes.

**Remaining caveat.** The benchmark still creates 24 fresh 25-tick episodes per case, so its cold p99 mixes JIT warm-up with steady-state timing, and the synthetic airframe has no trim and diverges after about 30 ticks. The harness has no missiles, chaff, jammers or DRFM. Its allocation counter reports tens of kilobytes where the existing gates report zero, likely JIT and episode startup.

## Deferred RF and benchmark optimizations (Slice 3E-3 follow-up)

The search-phase stagger, role-filtered bus copy, prevalidated culling, propagation caching, and loss=1 bound are taken as-is. Further optimization is deliberately deferred:

- **RWR elevation coverage model:** `RfReceiverSpec.Antenna` still has one circular `HalfBeamwidthRad`, and the benchmark uses full-sphere RWRs. Add 360° azimuth by elevation coverage (Cold War ~±30°, 4th-gen ~±40–45°, 5th-gen ~±80–90° with zenith/nadir cones) as a separate reviewed schema/sensor slice before using the benchmark for realistic RWR workload estimates.
- **RWR O(N²) scaling:** the RWR barrier still evaluates every receiver against every bus emission; stagger spreads the load over the search period but does not reduce total pairs. A deterministic transient spatial/frequency index or role/band buckets can be added later if platform counts grow and realistic culling does not already shrink survivors.
- **Unchecked propagation kernels:** prevalidated paths still call validated `RfMath.ComputeOneWay/TwoWayReceivedPowerW` and `ComputeAtmosphericLossLin` helpers. Internal unchecked variants could remove repeated argument checks while preserving public validation behavior.
- **Public `FilterEmissions` loss=1 cost:** standalone public callers pay the extra free-space upper-bound power evaluation without the `SimWorld` front-end cache reuse. Keep or narrow this if public culling throughput becomes important.
- **Tracker predict cost:** `PredictImm` is the dominant remaining warmed-tick cost when tracks are live. It was intentionally left unchanged in this slice; revisit only for a behavior-preserving prediction optimization with replay-hash review.
- **Warm benchmark mode:** `WorldBenchmark` mixes tiered-JIT warm-up into its cold p99. Add an explicit warm-up episode option or a warmed steady-state mode so p99 measurements separate JIT from simulation cost.

## Platform decoupled from Airframe

`SimEntityKind` is a closed enum (Airframe, Ordnance, Ballistic), and each kind has its own slot arrays. A SAM site, ship or ground radar needs either a new kind with new arrays or a platform concept that holds pose, velocity, RCS and IR signature, and sensor and weapon mounts apart from flight dynamics. Decide before Phase 4. This needs its own reviewed slice because it changes snapshot layout and replay hashes.

## Slot-array wiring

Every parallel array needs hand-written allocation, clone, hash, invariant and reset code. Review 395 found omissions in all of these. A single registry, or coarse per-subsystem structs, would remove the repetition.

## Thrust model limits

Thrust is one `maximum_thrust_n` and an optional altitude-Mach multiplier table. Asymmetric multi-engine thrust, engine-out and vectoring are not modeled.
