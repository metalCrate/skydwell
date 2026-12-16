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

**Now.** `SimTests/WorldBenchmark.cs` (run with `SKYDWELL_BENCH=1`) measures 130 airframes with radars on in RWS: mean 1.7 to 2.0 ms per tick, p50 0.14 ms, p99 about 34 ms, max about 51 to 54 ms, against an 8.33 ms budget. With radars off the same world costs 0.14 ms. At 60 platforms the maximum is about 2 ms.

**Ruled out.**
- *All radars dwelling on the same tick.* A deterministic per-slot offset of `SearchAccumS` at spawn (golden-ratio fraction of the search period) left p99 unchanged, so the stagger was reverted.
- *Cold first tick of each episode.* The first tick averages 0.7 ms. The spikes land on later ticks.

**Open.** The cost likely grows with detection and tracking work once radars see targets in beam, but this is not shown. Profile one spike tick by stage (`RfCulling`, `FrontEndReceiver`, `TrackerAndFusion`, GNN association). The earlier O(N³) guess is unverified.

**Benchmark caveats.** The synthetic airframe has no trim and diverges after about 30 ticks, so the harness runs 24 fresh 25-tick episodes. A trimmed or controlled fixture would measure a warmed steady state. The harness has no missiles, chaff, jammers or DRFM. Its allocation counter reports tens of kilobytes where the existing gates report zero. The likely cause is JIT and episode startup, not shown.

## Platform decoupled from Airframe

`SimEntityKind` is a closed enum (Airframe, Ordnance, Ballistic), and each kind has its own slot arrays. A SAM site, ship or ground radar needs either a new kind with new arrays or a platform concept that holds pose, velocity, RCS and IR signature, and sensor and weapon mounts apart from flight dynamics. Decide before Phase 4. This needs its own reviewed slice because it changes snapshot layout and replay hashes.

## Slot-array wiring

Every parallel array needs hand-written allocation, clone, hash, invariant and reset code. Review 395 found omissions in all of these. A single registry, or coarse per-subsystem structs, would remove the repetition.

## Thrust model limits

Thrust is one `maximum_thrust_n` and an optional altitude-Mach multiplier table. Asymmetric multi-engine thrust, engine-out and vectoring are not modeled.
