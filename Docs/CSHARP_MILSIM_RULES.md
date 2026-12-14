---
title: "C# Engineering & Handoff Guide"
status: locked
last_verified: "2026-12-14"
supersedes: ["archive/MILSIM_CODE_PRACTICE.md", "archive/MILSIM_PROJ_HYGIENE.md"]
sources:
  - "INDEX.md"
  - "CONTRACTS.md"
---

# C# Engineering & Handoff Guide

**Scope:** Core simulation (`SimCore`), headless runner/tests (`SimCli`, `SimTests`), and thin engine client boundary.

**Language:** C# (Data-Oriented, Zero-Allocation Hot Paths)

**Primary Directive:** Build and verify all flight dynamics, ordnance, atmosphere, terrain queries, AI, and sensor/EW pipelines headlessly in pure C# with zero game-engine dependencies.

---

## 1. Repository Topology & Dependency Boundaries

Enforce strict one-way dependencies across projects. Never reference Godot, Unity, or GPU graphics libraries from `SimCore`, `SimCli`, or `SimTests`.

```text
/
├── SimCore/           # Pure C# class library: f64 physics, atmosphere, terrain/cloud queries, RF/EO/IR bus, AI
├── SimCore.Analyzers/ # Build-only Roslyn analyzer
├── SimCli/            # Headless CLI: EM-diagram sweeps, DLZ bakers, Monte Carlo EW, replay dumper
├── SimTests/          # xUnit/NUnit suite: invariants, zero-alloc gate, determinism hash, config regressions
│   └── AnalyzerFixtures/ # Isolated analyzer build cases
├── configs/           # Schema-validated .yaml assets (airframes, weapons, radars, surface materials)
├── Docs/              # Architecture specs (canonical names, stage enums, v1 vs. [post-v1] scope)
└── Client/            # Thin engine shell (Godot .NET / Unity): camera-relative f32 visuals, HUD, audio, input

```

### Engine Boundary Rules

* **Batch-only interface:** Expose the following batch operations to `Client`.

  - `AdvanceSteps(ref SimWorld world, in PlayerInput input, int steps, double dt)` — called **once per visual frame** by the client accumulator.
  - `BuildInterpolatedRenderSnapshot(in SimWorld world, Vec3d cameraWorldPos, double alpha, Span<EntityRenderState> dst)` — returns camera-relative `float` (`f32`) poses and remaps coordinates to the target engine's axis/handedness in one place.
  - `BuildSensorDiagnosticTap(in SimWorld world, EntityHandle sensor, ref DiagnosticBuffer dst)` — called **lazily** only when the user inspects a specific sensor.


* **Core owns canonical world data:** `SimCore` loads heightmaps, surface-material grids, and 3D cloud-density grids directly from disk (plus analytical flat/sloped mocks for tests). Never delegate `ITerrainService` raycasts to PhysX or Godot Physics.

---

Generate visual terrain and cloud assets from the shared simulation geometry. Capture lightweight diagnostic data during the tick and reconstruct inspector images only for the selected sensor outside the live tick.

## 2. Target Framework and Compiler Policy

Target `net8.0` and C# 12 across all projects. Put shared compiler and analyzer settings in root `Directory.Build.props` using the [build enforcement templates](BUILD_ENFORCEMENT.md). Keep `AllowUnsafeBlocks=false`. A future exception requires a numbered ADR.

`SimCli` owns the YAML parser and schema validation. Bake SI values into versioned `.simdef` packs plus a deterministic `ConfigSetHash`. `SimCore` consumes baked packs and has zero runtime NuGet dependencies.

## 3. Hot-Loop Performance & Zero-Allocation Rules

Everything reachable from `AdvanceSteps` is a **hot path**. Write data-oriented C# so the garbage collector never runs during simulation ticks.

### Banned in Hot Paths (`AdvanceSteps` and all called methods)

* **No LINQ:** Zero `.Where()`, `.Select()`, `.Any()`, `.OrderBy()`, `.ToList()`, or `.ToArray()`.
* **No heap allocations:** No `new` reference types, no `List<T>` resizing, no `Dictionary` insertions, no `string` interpolation/formatting, no `params` arrays.
* **No boxing or closures:** Do not pass structs as `interface` parameters without generic constraints (`where T : struct, IStage`), do not iterate interfaces via `IEnumerable<T>`, and do not use lambdas capturing local variables.

### Required Patterns in Hot Paths

* **Flat value-type storage:** Store entities, `RfEmission` buses, `ThermalSource` lists, `PulseDescriptorWord` buffers, and `DetectionMeasurement` queues in pre-allocated arrays of `struct`s (or Structure-of-Arrays) owned by `SimWorld`.
* **Pass by reference / slice:** Use `in`, `ref`, `out`, `Span<T>`, and `ReadOnlySpan<T>` to avoid copying large structs.
* **Fixed-capacity stack buffers:** Use small inline structs (e.g., `RfArrivalCluster` holding up to 4 `RfArrival` slots) rather than heap-allocated lists.
* **SIMD where justified:** Use SIMD for element-wise operations only. Run horizontal reductions in fixed scalar order.
* **Separate immutable defs from mutable state:** Never mutate `*Def` structs loaded from baked `.simdef`. Keep all per-tick values in blittable/serializable `*State` structs so keyframe snapshots, weapon resets, and asset reloads stay trivial.

---

## 4. Non-Negotiable Simulation Invariants

Agents implementing physics, sensors, or AI must preserve every invariant below:

1. **Units.** Require explicit unit suffixes for numeric physical quantities in YAML. Validate and convert to strict linear SI before baking. See [unit conventions](CONVENTIONS.md#units-and-field-names).
2. **`double` (`f64`) core math:** Use `double` for world coordinates, velocities, timestamps, swept CPA segments, and RF path-length differences (use cancellation-safe forms such as `4.0 * h1 * h2 / (d1 + d2)`). Downcast to `float` only for camera-relative render snapshots or compact 32×32/64×64 thermal pixel values.
3. **Single source of truth for environment:**
* One `IAtmosphereService.Sample(Vec3d pos, double time)` returning `(density_kg_m3, temperature_k, speed_of_sound_mps, wind_mps)` called identically by aircraft, missiles, bullets, and CCIP/CCRP calculators.
* Aircraft aerodynamics use air-mass-relative velocity. A station-based airframe uses `v_i = (v_cg - v_wind) + Cross(omega, r_i)` at each station; a table-based airframe uses `v_cg - v_wind` and its rate derivatives.
* Apply the $4/3$-Earth effective horizon drop (`R_eff = 8_495_000.0` m) inside `ITerrainService.RaycastLos` including internal elevation-angle calculations.


4. **Fixed timestep and multi-rate clocking.** Use the [canonical clock table](CONTRACTS.md#simulation-clocks).

5. **Random streams.** Use Xoroshiro128Plus with SplitMix64 seeding and exact [reference vector tests](CONVENTIONS.md#random-streams). Ban `System.Random`, including `Random.Shared`, because seeded sequences can change across .NET versions. Ban `Guid.NewGuid` in SimCore.
6. **Zero dual-solver paths (AI parity):** Human and AI pilots of an aircraft use the same configured [aerodynamic representation](CONTRACTS.md#aerodynamic-representations), rigid-body dynamics, actuator constraints and control laws. AI reads only its own `TrackerAndFusion` output. AI writes strictly to the human control boundary (`stick`, `throttle`, `radar_mode`, `ew_mode`, `weapon_release`).
7. **Strict information firewall:** Diagnostic tags (`DebugKind` and `DiagnosticBuffer.TrueEntityHandle`) exist solely for `VISUALIZATION` and causal logs. Stages `3`–`5`, missile seekers, and AI **must never** branch on ground-truth fields.
8. **Gain-scheduled, softly saturated controllers:** Scale FBW, Instructor, and TVC/autopilot gains inversely with dynamic pressure `q` (plus instantaneous thrust for TVC), wrap an inner rate-damping loop inside outer PN guidance, and replace hard binary AoA/G cutoffs with smooth saturation (`Math.Tanh`).
9. **CPU-only deterministic sensors:** Keep Gen-4 IIR behind `IIirRasterizer` running deterministically on CPU (2D thermal blobs or 32×32/64×64 integer/fixed-point CPU rasterizer) so CLI tests require zero GPU context.

---

## 5. Canonical Sensor Schema & v1 Forward Hooks

Do not invent alternative names for bus structs or pipeline stages. Use the names below. Phase 3 owns the field contracts for RfEmission and PulseDescriptorWord, Phase 4 owns ThermalSource, and the post-v1 acoustic work owns AcousticWave. Freeze their fields in CONTRACTS before implementing the respective producer or consumer. Design-note sketches are inputs to that decision.

* **Medium Buses:** `RfEmission` (RF), `ThermalSource` (EO/IR), `AcousticWave` (WWI acoustic).
* **Receiver Intercept:** `PulseDescriptorWord` (derived by RWR/ESM from `RfEmission`).
* Use the [canonical contracts](CONTRACTS.md) for `DetectionMeasurement`, measurement validity, and the five-stage enum.
* **Culling Funnel Order (Cheapest First):** `1. Band bitmask` -> `2. Free-space range / MDS` -> `3. Aperture / FOV dot product` -> `4. Terrain LOS raycast` -> `5. Clutter, EW, and signal processing`.

### Required v1 Interface Hooks

Use the [canonical contracts](CONTRACTS.md) for terrain, the managed four-slot RF buffer, RF helpers and rasterization. In v1 `RfArrivalCluster.Count` is always 1.

## 6. Verification

Follow the [implementation checklist](../AGENTS.md). Exercise every hot branch during allocation-test warmup, including lock break, flare rejection, CPA kill and causal-event publication. Measure each substep on the single simulation thread and assert zero allocated bytes and no Gen 0 collection during the measured window. If worker threads are introduced, use precise process-wide allocation measurements in an isolated non-parallel fixture.

Assert bit-exact SHA-256 state hashes and save/restore parity for the same binary on the same OS, ISA, pinned runtime and CPU feature settings. Compare physical outputs with documented tolerances across OS or ISA boundaries. Cover the finite-value integrity sweep in the dedicated `SIM_INVARIANTS` build and verify that a scratch inspector pass leaves `ComputeStateHash(liveWorld)` bit-identical.

Keep the physics/control regression gates, schema/config sweeps and replay artifacts tied to verified golden baselines. Changes to baselines or tolerances require explicit human approval. Use typed `CausalEvent` records in failure replays.

### Required test suites

**Allocation fixture.** Prepare the measured inputs and world before measurement. Exercise every hot branch in fixture warmup and ensure the measured run traverses the same representative branches. Check all allocation counters outside the tick, on its thread. The measurement loop has no assertions, logging, delegates or fixture construction.

```csharp
// world, input and dt come from the already-warmed fixture.
var maxAllocatedBytes = 0L;
var gen0Before = GC.CollectionCount(0);
for (var step = 0; step < 1000; step++)
{
    var before = GC.GetAllocatedBytesForCurrentThread();
    SimCore.AdvanceSteps(ref world, in input, steps: 1, dt: dt);
    var allocated = GC.GetAllocatedBytesForCurrentThread() - before;
    maxAllocatedBytes = Math.Max(maxAllocatedBytes, allocated);
}
var gen0After = GC.CollectionCount(0);
Assert.Equal(0L, maxAllocatedBytes);
Assert.Equal(gen0Before, gen0After);
```

**Math and control regression fixtures**
* Swept CPA intercepts a Mach 5 head-on pass within `1e-3 m` at `120 Hz` and `25 Hz`.
* Single-arrival `Monopulse_SumDiff` yields quadrature anomaly `Q_anom == 0.0`.
* Airframe step-response and TVC off-boresight shots stay within damping/oscillation limits without limit-cycle tail wobble.


**Schema and config sweep.** Validate every `.yaml` config against strict schema bounds (reject missing keys, invalid SI ranges, or unknown enum tokens) and run headless EM/DLZ sweeps whenever an airframe or weapon `.yaml` changes.
Emit compact failure replays with telemetry and typed causal events from the [canonical event contract](CONTRACTS.md).


When asset inputs change, generate EM curves, sustained turn limits, DLZ tables and controller step-response plots across the reference configuration grid. Run seeded scenario matrix checks for regressions and attach compact replay artifacts to integration failures.

## 7. Agent Execution Protocol

* **Start from tests, not visuals:** Implement and verify new physics/sensor stages in `SimCore` + `SimTests` before wiring anything into `Client`.
* **Never silence warnings or bypass gates:** Do not disable `TreatWarningsAsErrors`, relax the zero-allocation gate, or hardcode per-vehicle exceptions to make a test pass. Fix the underlying physical parameter, gain schedule, or stage math.
* **Respect the v1 scope contract:** Do not implement `[post-v1]` physics (multipath lobing, RF ducting, polarization mismatch, bistatic RCS, optical scintillation, PvP netcode) unless the task explicitly pulls that item into scope—only preserve the Section 5 interface hooks.
* **Check documentation parity:** Whenever adding a new stage enum value, `.yaml` field, or causal event code, update the canonical schema and `Docs/` in the same commit.
* **Report objectively on handoff:** Every completed task summary must include exact CLI commands run, pass/fail counts, allocated bytes from the hot-loop test, and any `.yaml` envelope deltas observed.

## 8. World lifecycle and tick order

Identify entities by the packed `EntityHandle`. Check bounds and compare the stored full handle before resolving a slot. Queue spawns and tombstones in preallocated storage and commit them during phase 6. Keep mutable state on `SimWorld`.

1. `IngestInputsAndAI` (human + AI control commands only)
2. `StepAtmosphereAndKinematics` (6-DOF airframes, missiles, 3-DOF bullets/chaff/flares)
3. `ResolveFuzesAndLethality` (swept CPA, frag cones, discrete subsystem kill flags)
4. `PublishSignalBuses` (write immutable tick snapshots of `RfEmission`, `ThermalSource`, `AcousticWave`)
5. `StepSensorsAndTrackers` (multi-rate culling, receiver stages `3a–3c`, ECCM Stage `4`, Kalman Stage `5`)
6. `FlushLifecycleAndLog` (commit tombstones/spawns, append causal events, advance tick counter)

Phase 6 publishes `CausalEvent` values to a preallocated world-owned ring. On overflow, increment `DroppedEventCount` and drop the incoming event. CI asserts zero dropped events. Format human-readable strings in `SimCli` or `Client` outside `AdvanceSteps`.

Iterate stable flat arrays for simulation order. Use enum-indexed arrays for dense tables and load-time sorted arrays with `ReadOnlySpan<T>` binary search for sparse lookups. Keep `Dictionary` and `HashSet` iteration out of order-sensitive logic. Use constrained generics over concrete readonly struct services on hot paths, for example `where TTerrain : struct, ITerrainService`. Keep reference-type interface dispatch at wiring boundaries.

Route trig, normalization and division through guarded `SimMath` helpers. Under `SIM_INVARIANTS` check finite state, positive mass, quaternion norm error below `1e-6` and positive-definite tracker covariance. Verify snapshot serialization covers every mutable `SimWorld` field. Use the [scratch and snapshot contracts](CONTRACTS.md#replay-and-scratch).

## 9. Asset provenance and governance

Require `meta.schema_version`, `meta.status` (`draft`, `calibrated` or `locked`), `meta.sources` and `meta.estimates`. Validate role-specific fields with `oneOf`, fail on unknown keys and require every field except those explicitly optional in the role. Check converted bounds and reject malformed values without fallback defaults.

Store golden EM, DLZ and replay baselines under `SimTests/Baselines/`. Record architecture changes in numbered ADRs. Keep design notes indexed with title, status, verification date and sources.
