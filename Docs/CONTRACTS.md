---
title: "MilSim C# contracts"
status: locked
last_verified: "2026-12-14"
sources:
  - "CSHARP_MILSIM_RULES.md"
  - "design/SENSOR_UNIFICATION.md"
---

# MilSim C# contracts

## Sensor and simulation types

```csharp
using System;
using System.Runtime.CompilerServices;

namespace SimCore.Contracts;

public readonly struct Vec3d(double x, double y, double z)
{
    public readonly double X = x;
    public readonly double Y = y;
    public readonly double Z = z;
}

// Scalar-last quaternion. The identity is (0, 0, 0, 1).
public readonly struct Quatd(double x, double y, double z, double w)
{
    public readonly double X = x;
    public readonly double Y = y;
    public readonly double Z = z;
    public readonly double W = w;
}

public readonly struct PlayerInput
{
    public double PitchLin { get; init; }
    public double RollLin { get; init; }
    public double YawLin { get; init; }
    public double ThrottleLin { get; init; }
    public double BrakeLin { get; init; }
    public bool GearDown { get; init; }
    public ushort RadarMode { get; init; }
    public ushort EwMode { get; init; }
    public bool WeaponRelease { get; init; }
}

public readonly struct EntityRenderState
{
    public EntityHandle Handle { get; init; }
    public float XM { get; init; }
    public float YM { get; init; }
    public float ZM { get; init; }
    public float RotationX { get; init; }
    public float RotationY { get; init; }
    public float RotationZ { get; init; }
    public float RotationW { get; init; }
}

// The inspector owns the storage behind the span. Consumed on the caller's stack.
public ref struct DiagnosticBuffer
{
    public Span<ushort> InspectorPixels;
    public EntityHandle? TrueEntityHandle;
}

public readonly struct ComplexD(double re, double im)
{
    public readonly double Re = re;
    public readonly double Im = im;
}

// Single 64-bit packed handle: one ulong comparison validates index + generation
public readonly struct EntityHandle(ulong raw) : IEquatable<EntityHandle>
{
    public readonly ulong Raw = raw;
    public uint Index => (uint)(Raw & 0xFFFF_FFFFUL);
    public uint Generation => (uint)(Raw >> 32);

    public static EntityHandle Create(uint index, uint generation) =>
        new(((ulong)generation << 32) | index);

    public bool Equals(EntityHandle other) => Raw == other.Raw;
    public override bool Equals(object? obj) => obj is EntityHandle other && Equals(other);
    public override int GetHashCode() => Raw.GetHashCode();
    public static bool operator ==(EntityHandle left, EntityHandle right) => left.Raw == right.Raw;
    public static bool operator !=(EntityHandle left, EntityHandle right) => left.Raw != right.Raw;
}

public enum SurfaceMaterialId : byte
{
    SeawaterCalm, SeawaterModerate, SeawaterRough, IceFlat,
    SoilDryFlat, SoilWetFlat, Grassland, Forest, Urban, RockMountain
}

public readonly struct TerrainRayHit
{
    public bool Occluded { get; init; }
    public Vec3d HitPosM { get; init; }
    public Vec3d HitNormal { get; init; }
    public double HitDistanceM { get; init; }
    public SurfaceMaterialId MaterialId { get; init; }
}

public readonly struct SurfaceSample
{
    public double HeightM { get; init; }
    public Vec3d Normal { get; init; }
    public SurfaceMaterialId MaterialId { get; init; }
    public double LocalRoughnessSigmaHM { get; init; }
}

public interface ITerrainService
{
    TerrainRayHit RaycastLos(Vec3d originM, Vec3d targetM);
    SurfaceSample SampleSurface(double xM, double yM);
}

public interface IDeterministicTerrainDigest
{
    ulong ComputeStateDigest();
}

public enum ArrivalKind : byte
{
    DirectSkinEcho, SpecularMultipath, CrossEyeRepeater, TerrainBounceJam, ChaffOrDecoy
}

public readonly struct RfArrival
{
    public double AzOffsetRad { get; init; }
    public double ElOffsetRad { get; init; }
    public ComplexD FieldAmplitude { get; init; }
    public double DelayS { get; init; }
    public double DopplerHz { get; init; }
    public ArrivalKind DebugKind { get; init; } // DIAGNOSTIC ONLY: forbidden in Stages 3-5
}

[InlineArray(4)]
public struct RfArrivalBuffer
{
    private RfArrival _element0;
}

// Strictly Count == 1 in v1; Count 2..4 enabled in post-v1 (Multipath / Terrain Bounce / Cross-Eye)
public struct RfArrivalCluster
{
    public byte Count;
    public RfArrivalBuffer Items;
}

[Flags]
public enum MeasurementMask : byte
{
    None      = 0,
    Range     = 1 << 0,
    Azimuth   = 1 << 1,
    Elevation = 1 << 2,
    Doppler   = 1 << 3,
}

// Masked-out fields carry 0.0 (never Infinity/NaN) and are omitted from Kalman innovation H/R
public readonly struct DetectionMeasurement
{
    public MeasurementMask Mask { get; init; }
    public double RangeM { get; init; }
    public double AzRad { get; init; }
    public double ElRad { get; init; }
    public double DopplerHz { get; init; }
    public double RangeVarM2 { get; init; }
    public double AzVarRad2 { get; init; }
    public double ElVarRad2 { get; init; }
    public double DopplerVarHz2 { get; init; }
    public double SnrLin { get; init; }
}

public interface IIirRasterizer
{
    // Pass Span<ushort>.Empty when inspector texture output is not requested
    void Rasterize(
        in ThermalPrimitiveList primitives,
        Span<ushort> inspectorPixelScratch,
        out SeekerTrackResult result);
}

public enum EventCode : ushort
{
    None = 0,
    RwrDetected,
    TrackAcquired,
    TrackSwapped,
    LockBroken,
    BurnThrough,
    ChaffDeployed,
    FlareDeployed,
    FlareRejected,
    NotchEntered,
    FuzeTriggered,
    SubsystemDisabled,
    EntityDestroyed,
}

public enum ReasonCode : ushort
{
    None = 0,
    DopplerZeroClutter,
    TerrainOcclusion,
    OutOfGimbal,
    BurnThroughSnr,
    SpectralRatioMismatch,
    KinematicGateMismatch,
    SweptCpa,
    TargetExceededKinematicG,
    DirectImpact,
}

public readonly struct CausalEvent
{
    public ulong Tick { get; init; }
    public EventCode Code { get; init; }
    public ReasonCode Reason { get; init; }
    public EntityHandle Subject { get; init; }
    public EntityHandle Target { get; init; }
}

public readonly struct SimSnapshotHeader
{
    public uint SchemaVersion { get; init; }
    public uint BuildId { get; init; }
    public ulong Tick { get; init; }
    public ulong ConfigSetHash { get; init; } // SHA-256 folded hash of the complete versioned config set
    public ulong RngStateHash { get; init; }
}

// Explicit scratch-only toggles for paused UI inspection; never mutates live SimWorld
public readonly struct ScratchOptions
{
    public bool BypassCoherentFilter { get; init; }
    public bool BypassCfarThreshold { get; init; }
    public bool BypassCcmGates { get; init; }
    public bool DisableSpecularMultipath { get; init; } // Post-v1 teaching toggle
}


public enum SensorStage : byte
{
    ApertureScheduler = 1,
    WaveformEmitter = 2,
    FrontEndReceiver = 3,
    CounterCountermeasureGate = 4,
    TrackerAndFusion = 5,
}

public readonly struct SurfaceProperties
{
    public double GrazingReflectivityMag { get; init; }
    public double RoughnessSigmaHM { get; init; }
    public double ClutterSigma0Lin { get; init; }
}
```

The owning subsystems supply `ThermalPrimitiveList` and `SeekerTrackResult`. The caller owns the rasterizer scratch span. Stages 3–5 never read `DebugKind`. Stage 3 exposes the ordered diagnostic passes `3a RawSignalAccumulation`, `3b CoherentFilter` and `3c ThresholdDetector`. The [signal-bus inventory](design/SENSOR_UNIFICATION.md#1-strict-domain-separation-at-the-physics-layer) defines the payloads and receiver-local observations.

Each set bit in `MeasurementMask` includes its value and variance in the innovation. Omit unset axes from H and R and store finite zero in their slots. A zero value on a measured axis is a valid observation.

## RF method signatures

The RF subsystem implements static methods on `RfMath` in `SimCore`. Phase 3A is decoupled from single-body `SimWorld`; `QueryRcsM2` evaluates `RcsProfile` directly until multi-body SoA entity RCS storage is wired.

```text
double RfMath.QueryRcsM2(in RcsProfile profile, Vec3d txDirLocal, Vec3d rxDirLocal, RfBand band)
double RfMath.ComputePathLossLin(Vec3d txPosM, Vec3d targetPosM, Vec3d rxPosM, double wavelengthM)
```

## Phase 0B scaffold contract

Implement only these core surfaces in 0B. Keep storage world-owned and preallocated. Use synthetic state and no-op domain phases. The domain-specific types elsewhere on this page enter with their roadmap phases.

| Surface | Required API and behavior |
| --- | --- |
| Handles | Reuse the canonical packed `EntityHandle`. Provide `TryAllocate(out EntityHandle handle)`, `IsAlive(EntityHandle handle)` and `TryRelease(EntityHandle handle)` on a fixed-capacity pool. Set capacity at construction. Return false on exhaustion or invalid release. Allocate in a deterministic order, increment the generation on release and retire a slot on generation exhaustion. |
| RNG | A value-type stream exposes `FromSeed(ulong seed)` and mutating `NextUInt64()` using the Conventions vectors. Store a fixed ordered set of streams in the world. Seed them before ticking and preserve both state words per stream in snapshots. |
| Events | Store canonical `CausalEvent` values in a ring with positive capacity set at world construction. Expose `TryAppend(in CausalEvent entry)` and an out-of-tick FIFO drain. On full storage return false and increment the world-owned drop counter. Preserve FIFO order and all future-behavior state in snapshots. |
| Tick | Provide `AdvanceSteps(ref SimWorld world, in PlayerInput input, int steps, double dt)` with the six phases in the C# rules, a fixed positive finite timestep per world, and a synthetic position to exercise state and invariants. Require nonnegative steps and reject a mismatched timestep before mutation. |
| Math, snapshot and scratch | Implement the guarded helpers and the hashing and cloning signatures below. Provide `SimSnapshot CaptureSnapshot(in SimWorld world)` and `bool TryRestoreSnapshot(in SimSnapshot snapshot, ref SimWorld world)`. Capture owns its data. Reject incompatible headers or incompatible capacities before mutation. Use a single synthetic config identity in tests. No production pack reader is required. |

## Batch and math boundaries

Use `EntityHandle` for sensor queries and validate that the resolved entity is a sensor. `DiagnosticBuffer.TrueEntityHandle` is an optional diagnostic-only reference. It is an `EntityHandle` field, not a separate identity type. Prepare diagnostic storage outside the tick. Player stick axes are normalized to [-1, 1] and throttle to [0, 1]. Mode IDs resolve against the active asset. Render poses use camera-relative meters and a normalized XYZW quaternion in the client frame.

`SimMath` is a static core helper. Its `SafeAcos(double)` and `SafeAsin(double)` accept finite inputs and clamp roundoff to [-1, 1]. `SafeNormalize(Vec3d)` returns a zero vector for zero length. `SafeDiv(double numerator, double denominator, double fallback)` returns the caller's explicit finite fallback if the quotient would be nonfinite. Invalid input state remains visible to the invariant sweep.

`SurfaceProperties.ClutterSigma0Lin` stores the nonnegative normalized backscatter coefficient as a linear power ratio. v1 may use material-level lookup for background clutter. Local surface sampling for RF reflections remains post-v1.

## Replay and scratch

`SimWorld.ComputeStateHash(in SimWorld world, Span<byte> destination)` writes the full 32-byte SHA-256 digest of canonical serialized state. Require a destination of at least 32 bytes. Include all mutable simulation state, including RNG and the event ring, in fixed order without native padding. Exclude inspector buffers. Run the hash outside the live tick.

Reject a snapshot before replacing world state if `SchemaVersion`, `BuildId` or `ConfigSetHash` differs from the active run, or if `RngStateHash` differs from the hash recomputed from its stored RNG state. Compute `ConfigSetHash` by XOR-folding the four big-endian words of the SHA-256 digest of the complete versioned config set. For multiple packs, feed one hash with the pack count (unsigned 32-bit big-endian), then each pack length (unsigned 64-bit big-endian) and complete file bytes. Order packs by ordinal comparison of unique, case-sensitive, slash-normalized relative paths. Apply the same framing to a single pack. Pin the runtime and CPU feature configuration alongside the binary, OS and ISA for bit-exact replay verification.

`SimWorld.CloneForScratch(in SimWorld src, ref SimWorld dst)` deep-copies mutable value arrays into a reusable, UI-owned world prepared outside `AdvanceSteps`. It may share immutable definitions. Restore the selected frame's pre-tick state into scratch and pass `ScratchOptions` to the scratch evaluator. Post-v1 multipath suppression prevents the producer from adding that path. The receiver continues to ignore diagnostic tags.

## Simulation clocks

| Runtime subsystem | Rate | Scheduling rule |
| --- | --- | --- |
| Aircraft and missile rigid-body kinematics | 60–120 Hz | Fixed physics substep. Mach 4 closure covers about 11–23 m per substep at a reference sound speed of 340 m/s. |
| Missile guidance and autopilot | 20–30 Hz boost and mid-course; 50–100 Hz terminal | Switch to the terminal rate when estimated time to go is below 2 s. |
| Radar dwell processing, lock updates, and EW state | 5–10 Hz (search/TWS); 20–50+ Hz (STT / active terminal seeker) | `ApertureScheduler` schedules 5–10 Hz for search/TWS and midcourse datalink updates, and 20–50+ Hz dedicated dwells for STT locks and active terminal seekers (`t_go < 2 s`). |
| Mechanical volume-search revisit | 0.1–1 Hz | Per-sector revisit determined by `ApertureScheduler` scan geometry. |
| Sensor fusion and threat classification | Measurement-driven + continuous extrapolation | Update filter state when new observations arrive; `TrackerAndFusion` extrapolates kinematic state with bounded exponential acceleration decay ($a_0 e^{-\Delta t / \tau_a}$) when queried between dwells (never raw zero-order-hold into 50–100 Hz guidance). |

## Phase 1A world service contracts

These interfaces use the [canonical ENU frame and SI units](CONVENTIONS.md#world-body-and-control-signs). Each world owns immutable service configuration. The same service instance serves live physics and read-only prediction. Prepare lookup data before stepping. Valid queries allocate no memory, mutate no state, and give the same result for the same inputs and configuration on the pinned replay platform.

### Atmosphere

```csharp
public readonly struct AtmosphereSample
{
    public double TemperatureK { get; init; }
    public double DensityKgM3 { get; init; }
    public double SpeedOfSoundMps { get; init; }
    public Vec3d WindMps { get; init; }
}

public interface IAtmosphereService
{
    AtmosphereSample Sample(Vec3d positionM, double simTimeS);
    double GeometricAltitudeM(Vec3d positionM) => positionM.Z;
}
```

Position is in world meters. World configuration supplies the geometric mean-sea-level altitude of the ENU origin in meters, so geometric altitude is that offset plus world Z. Time is elapsed simulation seconds from world creation, including the simulation epoch restored by replay. Wind is the air velocity **toward** the returned ENU vector, including the gust contribution. Consumers subtract that vector from their ground-relative velocity. Throw `ArgumentOutOfRangeException` for non-finite position or time or negative time.

Use the dry U.S. Standard Atmosphere 1976 profile from 0 through 84,852 geopotential meters. Let `r = 6_356_766 m`. Clamp geometric mean-sea-level altitude to `[0, z_top]`, where `z_top = r*H_top/(r-H_top)` and `H_top = 84_852 m`, before converting with `h = r*z/(r+z)`; clamp `h` at `H_top` as well to absorb round-off. Require a finite origin altitude. Use `g = 9.80665 m/s²`, `R = 287.05287 J/(kg·K)` and `gamma = 1.4`. Start at `T0 = 288.15 K` and `p0 = 101325 Pa`.

The layer bases are:

| Base geopotential `h_b` (m) | Base temperature `T_b` (K) | Lapse rate `L_b` (K/m) |
| --- | --- | --- |
| 0 | 288.15 | -0.0065 |
| 11,000 | 216.65 | 0.0 |
| 20,000 | 216.65 | +0.0010 |
| 32,000 | 228.65 | +0.0028 |
| 47,000 | 270.65 | 0.0 |
| 51,000 | 270.65 | -0.0028 |
| 71,000 | 214.65 | -0.0020 |

The base pressure `p_b` at each layer base is obtained by integrating upward from `p0`: for a layer with base `(T_b, p_b)`, thickness `Δh = h - h_b`, and lapse `L_b`, `T = T_b + L_b*Δh`; if `L_b == 0`, `p = p_b*exp(-g*Δh/(R*T_b))`, otherwise `p = p_b*(T/T_b)^(-g/(R*L_b))`. The 71,000 m layer reaches 186.946 K at `H_top = 84,852 m`. Return `p/(R*T)` for density and `sqrt(gamma*R*T)` for sound speed.

Winds aloft are an ordered set of strictly increasing geopotential-altitude knots in `[0, 84,852] m`, each with a finite ENU velocity. Interpolate velocity component-wise, return the knot value at an exact knot, and hold the nearest endpoint beyond the configured knots (including above the model top). An empty profile gives zero background wind. Add the configured deterministic gust field sampled at the original world position and simulation time. A disabled gust field returns zero. An enabled field defines its spatial and time domain in world units, returns zero outside that domain, and tapers to zero at its boundary. Gust generation may use a world seed and immutable precomputed data. Sampling consumes no mutable RNG state and remains independent of call order. Reject invalid model configuration before the world starts, including values whose configured wind and gust bounds cannot be added finitely.

The layer values follow the [U.S. Standard Atmosphere reference](https://www.ngdc.noaa.gov/stp/space-weather/online-publications/miscellaneous/us-standard-atmosphere-1976/us-standard-atmosphere_st76-1562_noaa.pdf#page=20). The supported altitude range and clamping are simulator policy.

### Terrain

Use the existing `ITerrainService`, `TerrainRayHit` and `SurfaceSample` signatures. Custom `ITerrainService` implementations passed to `SimWorld.SetMultiBodyTerrain(ITerrainService)` must also implement `IDeterministicTerrainDigest` (`ulong ComputeStateDigest()`, zero-allocation) unless they are `PlanarTerrainService`; unhashable custom terrains are rejected with `ArgumentException` before mutating world state. The configured surface is a continuous height field across its horizontal domain. `SampleSurface(xM, yM)` returns world Z in meters, a unit ENU surface normal with positive Z, the material, and finite nonnegative height roughness in meters. Samples at cell or material boundaries use a deterministic choice defined by the terrain asset. Require finite inputs and throw `ArgumentOutOfRangeException` for a query outside the configured domain. A world must cover its intended queries, including the full horizontal projection of a LOS segment.

`RaycastLos(originM, targetM)` checks the closed segment in origin-to-target order. Let `u` range from 0 to 1, `D` be the horizontal endpoint separation and `R_eff = 8_495_000 m`. Evaluate the line at its interpolated XY with vertical clearance

```text
interpolated Z - SampleSurface(interpolated X, interpolated Y).HeightM
               - D²*u*(1-u)/(2*R_eff)
```

The correction is zero at both endpoints. It is the chord form of the effective-Earth correction and applies inside LOS and its internal elevation calculations only. Local surface samples retain their uncorrected heights and normals. Require finite endpoints and finite segment length and curvature terms.

The earliest parameter with clearance at or below zero is occluded, including tangency, endpoints, and an origin already at or below the surface. Report the local surface point at that XY, its normal and material, and distance `u * |targetM - originM|` along the original segment. Consequently, the reported surface point may differ from the original segment point in Z. A zero-length query reports a hit at distance zero if its point is at or below the surface. A clear segment returns `default(TerrainRayHit)`. Hit-only fields have meaning when `Occluded` is true.

## Phase 1A baked asset format

`SimCli` validates role-discriminated YAML and converts physical values to linear SI before baking. The pack role identifies the top-level asset kind. YAML variants inside an asset are validated against that kind's schema. Each role schema owns its payload field order, types, unit names and allowed values. Version 1 assigns production role IDs 1 to atmosphere, 2 to terrain and 3 to airframe. A loader enables a role only when its required payload schema is implemented. Role 65535 is a fixture role and is rejected by production loaders.

### Version 1 envelope

Integers are unsigned and little-endian. Payload schemas encode signed integers as two's complement and floating-point fields as IEEE 754 little-endian, with field widths and order defined by the role schema. Store no implicit padding. Bake only finite physical values. Each file begins with the following 20-byte header.

| Offset | Width | Field |
| --- | --- | --- |
| 0 | 8 | Magic bytes `53 4B 59 44 45 46 0D 0A` |
| 8 | 2 | Major version, 1 |
| 10 | 2 | Minor version, 0 |
| 12 | 2 | Role ID |
| 14 | 2 | Section count, at least 1 |
| 16 | 4 | Body length in bytes, excluding this header |

Each section begins with a 12-byte header immediately followed by its payload.

| Offset | Width | Field |
| --- | --- | --- |
| 0 | 2 | Section ID, positive and strictly increasing within a pack |
| 2 | 2 | Flags. Bit 0 marks a required section. All other bits are zero. |
| 4 | 2 | Payload schema version, positive |
| 6 | 2 | Reserved, zero |
| 8 | 4 | Payload byte count |

Section 1 is required and contains the role definition. A fixture reader supports fixture role 65535, section 1, schema 1 with one four-byte unsigned integer payload. Production role schemas are specified alongside their feature contracts. Additional section IDs are role-local. An optional section must be safe to skip without changing required simulation semantics.

### Compatibility and startup

| Input | Reader behavior |
| --- | --- |
| Major 1, minor 0, supported role and required schemas | Validate every section boundary and supported payload, then load. |
| Major 1, future minor | Allow additive changes under the same envelope. Read supported payload schemas and skip unknown optional IDs or optional schema versions by validated length. Reject unknown required IDs or schema versions. |
| Unsupported major or role, or missing required section | Reject the pack. |
| Bad magic, flags, reserved field, section order, count, lengths, truncated data, trailing bytes, or invalid known payload | Reject the pack. |

Compare declared lengths against remaining bytes using checked or widened arithmetic before slicing or allocating. Require the exact body length, the exact section count and complete consumption of the file. The loader validates all packs and cross-references into temporary startup data, then publishes immutable definitions as a set. A failure leaves active definitions and config identity unchanged. `SimCore` consumes baked bytes with no runtime NuGet dependencies.

The run configuration provides the complete, nonempty list of relative pack paths under a declared asset root. Resolve the list before loading. Replace backslashes with slashes, reject rooted paths, empty components, dot components and paths that escape the root, and reject duplicate normalized paths by ordinal comparison. Reject different entries that resolve to the same file on the active filesystem. Read each listed pack once for validation and hashing. Do not discover extra packs by directory enumeration. Use the existing [replay framing and XOR fold](#replay-and-scratch), including the exact file bytes of skipped optional sections. Sort normalized relative paths using ordinal, case-sensitive comparison before hashing, regardless of run-configuration list order. Use the paths only to determine sequence. Hash the framed pack bytes without path bytes. The pack envelope is little-endian; the replay hash's count and length prefixes remain big-endian.

The baker ticket implements `SimCli verify-configs` over the authoring set. It must report schema and unit errors, reject unsupported role/schema combinations and invalid cross-references, and verify deterministic pack bytes and config identity after baking and reading back the complete set.

## Modular YAML component composition

`ConfigBaker` resolves reusable YAML components at bake time and writes the same flat, self-contained `.simdef` bytes as the equivalent inline asset. The binary format and `SimCore` runtime do not know about component files: a compiled pack has no component paths, and composing an asset changes neither its schema nor its byte layout. Existing packs under `configs/` remain inline. Sensors and EW pods that runtime scenarios swap through `sensor_mounts` remain standalone `role: radar`, `role: rwr`, and `role: ew_pod` packs; a component is a section body embedded into one of those packs, not a pack role.

A standalone component YAML has exactly two root keys, `component` and `spec`, and no `role`. `component` is one of the frozen types below and `spec` is the non-null mapping normally written inline under the owner's field key. A root with both `role` and `component`, with neither, or with any other component root key is rejected with `InvalidDataException`. Component files are validated as strict YAML (one document; no anchors, aliases, merge keys, explicit tags, or duplicate keys).

```yaml
component: ordnance_motor
spec:
  stages:
    - delay_s: 0.0
      burn_time_s: 4.0
      propellant_mass_kg: 38.0
      sea_level_thrust_n: 11000.0
      vacuum_thrust_n: 12500.0
```

An allowlisted field accepts either its normal inline mapping or a reference mapping. The only permitted sibling of `ref` is optional `override`, whose value must be a non-null YAML mapping. Any other sibling, including another section key, is rejected.

```yaml
guidance:
  ref: components/guidance/cold-war-sarh-guidance.yaml
  override:
    pn_gain: 4.5
```

The frozen `(ownerKind, fieldKey) -> expectedComponentType` allowlist is closed. A `ref` on an unmapped field or nested key is rejected, as is a component whose `component` header does not equal the expected type. The owner kinds are the asset role for root fields and `component: ordnance_seeker` for the three nested sensor fields.

| Owner | Field key | Expected `component:` |
| --- | --- | --- |
| `role: airframe` | `aerodynamics` | `airframe_aero` |
| `role: airframe` | `thrust_table` | `engine_thrust_table` |
| `role: airframe` | `control` | `control_system` |
| `role: airframe` | `landing_gear` | `landing_gear` |
| `role: airframe` | `rcs` | `rcs_profile` |
| `role: ordnance` | `aero` | `ordnance_aero` |
| `role: ordnance` | `motor` | `ordnance_motor` |
| `role: ordnance` | `guidance` | `ordnance_guidance` |
| `role: ordnance` | `seeker` | `ordnance_seeker` |
| `role: ordnance` | `rcs` | `rcs_profile` |
| `role: ballistic` | `rcs` | `rcs_profile` |
| `role: ballistic` | `decoy` | `ballistic_decoy` |
| `role: ballistic` | `chaff_obscuration` | `chaff_obscuration` |
| `role: radar` | `aperture` | `radar_aperture` |
| `role: radar` | `waveform` | `rf_waveform` |
| `role: radar` | `receiver` | `rf_receiver` |
| `role: radar` | `tracker` | `radar_tracker` |
| `role: radar` | `front_end` | `rf_front_end` |
| `role: radar` | `ccm` | `rf_ccm` |
| `role: rwr` | `receiver` | `rf_receiver` |
| `role: rwr` | `front_end` | `rf_front_end` |
| `role: ew_pod` | `receiver` | `rf_receiver` |
| `role: ew_pod` | `waveform` | `rf_waveform` |
| `role: ew_pod` | `jammer` | `ew_jammer` |
| `role: ew_pod` | `front_end` | `rf_front_end` |
| `component: ordnance_seeker` (nested) | `receiver` | `rf_receiver` |
| `component: ordnance_seeker` (nested) | `front_end` | `rf_front_end` |
| `component: ordnance_seeker` (nested) | `ccm` | `rf_ccm` |

Inside a radar `mode_profiles` sequence entry, the four nested fields `waveform`, `receiver`, `front_end` and `ccm` accept the same `role: radar` component types `rf_waveform`, `rf_receiver`, `rf_front_end` and `rf_ccm` respectively; a `ref` with optional `override` is resolved there exactly as for the root fields. `radar_mode`, the profile entry itself and unknown keys are not allowlisted fields and cannot be references.

`ref` must be a non-empty string ending in `.yaml` or `.yml`. Normalize it with `SimDef.NormalizePackPath`, which rejects absolute paths, drive letters, `..`, dot components, leading or trailing dots and spaces, and invalid or control characters. `ConfigBaker.Bake(source, sourceRoot)` creates a root-jailed file resolver: it combines the normalized relative path with `sourceRoot`, verifies that the full candidate remains inside the root, rejects every reparse point (symlink or junction) in the path including the `sourceRoot` directory itself, and rejects a missing or non-regular file with `InvalidDataException`. The resolver enforces `MaxYamlCharacters` (1,048,576 characters) and strict YAML structure on every component file. `ConfigBaker.Bake(source, componentResolver)` receives the same validated normalized relative path and returns component source text without touching disk; this overload is for in-memory tests and embedding tools. The single-argument inline `Bake(source)` has no resolver: encountering `ref` throws `InvalidDataException` with "Component references require a source root or component resolver."

Resolve each reference by cloning the cached component `spec` AST, never mutating the cached tree, then recursively merging any `override` onto the clone. Mapping plus mapping merges keys recursively. A scalar or sequence override replaces a non-mapping base value for that key; replacing a mapping with a non-mapping value, or a non-mapping with a mapping, throws `InvalidDataException`. Nested unresolved references remain in the clone and are resolved after merging, so an override can compose with or add an allowlisted nested reference. The merged mapping is then consumed by the normal `Fields`, `Fields.Finish()`, and `SimDef.Load(...)` validation, so unknown keys and invalid values in either the component or the override fail exactly as inline YAML does. Different assets or variants referencing one component path never share mutable nodes.

Track active normalized component paths in a stack. Re-encountering an active path throws `InvalidDataException` for a circular reference (`A -> B -> A` or self-reference). Nesting more than four component references deep (the root asset is depth zero, its direct reference depth one) also throws `InvalidDataException`. Cycles and depth are checked before loading the referenced body, so a cycle cannot be hidden by a type mismatch.

`ConfigBaker.BakeDirectory(sourceRoot)` passes the root-jailed resolver when baking every `role:` asset. For every YAML file whose root has `component:` and no `role:`, it validates strict YAML structure, that `component` is a frozen allowlist type, that `spec` is a mapping, and that all allowed nested references resolve with valid headers and structure. It does not emit a `.simdef` pack for a component file. An unreferenced malformed or dangling component therefore still makes `BakeDirectory`, `VerifyDirectory`, `PublishDirectory`, and `verify-configs` fail immediately with `InvalidDataException`.

## Airframe provenance

An airframe YAML asset requires a `meta` mapping with exactly `schema_version` (1), `status` (`draft`, `calibrated` or `locked`), `sources` and `estimates`. The last two are sequences of non-blank strings; `calibrated` and `locked` require at least one source. The baker validates the block and does not encode it. Packs, `ConfigSetHash`, replay state and `SimCore` carry no provenance. Atmosphere and terrain assets do not take `meta` yet.

## Performance analysis

`SimCli performance <pack-directory> <airframe> <gross_mass_kg> <altitude_m[@climb_cas_mps]>...` solves steady flight with the same force model as the simulation tick, in still standard air. Surfaces are solved directly, so control laws, load limiting and actuator slew are not applied. `SimCli roll <pack-directory> <airframe> <gross_mass_kg> <altitude_m> <cas_mps> <load_factor> <angle_deg> [trace]` flies a full-aileron roll in the tick.

`SimCli em <pack-directory> <airframe> <gross_mass_kg> <altitude_m>` prints energy-maneuverability data as CSV at full throttle. Each row is a level turn trimmed in every axis except along the flight path, and `ps-mps` is airspeed times the along-path acceleration over g. `grid` rows cover whole load factors at speeds in 10 m/s steps up to the level top speed. `instantaneous` is the largest load factor, searched up to 30, that trims within surface travel and the alpha range; no structural or control-law limit is applied. `sustained` is where `ps-mps` reaches zero, or the instantaneous limit when power is left over, and is absent when level flight already loses energy.

Gross mass is filled with fuel first, up to the tank. Mass outside that range is ballast added to or removed from the empty airframe, with unchanged inertia and center of gravity. Below the empty mass the output says `configuration=mass-only` and `roll` is refused. Speeds are true (`tas`) or calibrated (`cas`) airspeed; indicated airspeed is not modeled.

| Output | Definition |
| --- | --- |
| `service-ceiling-m`, `absolute-ceiling-m` | Altitude where the best rate of climb falls to 0.508 m/s, and to 0. `none` if it is not reached between sea level and 25 km. |
| `max-lift-to-drag` | Best whole-aircraft glide ratio at sea level within elevator travel, with its angle of attack. |
| `level-*` | Fastest trimmed level flight, with angle of attack and elevator used. |
| `steady-roll-deg-per-s` | Rate that balances full aileron about the roll axis alone, at the level speed. |
| `best-climb-*`, `climb-*` | Steady climb with engine acceleration neglected, with pitch attitude and elevator used. At a given speed also true airspeed, thrust, drag along the flight path and angle of attack. Shaft power is not in the model. |
| `turn-*` | Fastest level turn found with zero sideslip and all six axes trimmed, with surface use. |
| `stall-*` | Aerodynamic stall: slowest power-off glide up to the wing incidence limit with unrestricted elevator. `stall-elevator-pct` is the travel it needs. |
| `min-trim-cas-mps`, `elevator-limited` | Slowest glide the real elevator can trim, and whether that stops short of the aerodynamic stall. |
| `average-roll-deg-per-s`, `peak-roll-deg-per-s`, `time-s` | Roll from stick input until the angle is reached: wings level at 1 g, otherwise from the pitch trim of a level turn at the load factor, banked away from the roll. Throttle holds speed, or is full where it cannot. Pitch and yaw are held, the direct-mode actuator applies and feedback laws do not. |

`trace` prints CSV rows every 0.1 s: angle, rate, acceleration, angle of attack, sideslip, local wing incidence, body aerodynamic moments, surface positions and load factor.

Percentages of surface travel are signed. An output is omitted, or `none`, when no trim is found.

## Induced drag basis

By default a station's induced drag is `induced_drag_lin` × (C_L − C_L0)². With the optional airframe key `induced_drag_basis: total_lift` it is `induced_drag_lin` × C_L², including the lift at zero incidence and after post-stall attenuation. `lift_increment` states the default and bakes as before. The basis applies to every lifting station.

`total_lift` bakes as payload schema 8: the schema 7 layout with a u8 thrust table flag (0 or 1) before the optional table. It adds no replay state, and packs of schemas 1 to 7 keep their behavior.

## Phase 1D headless airframe

The airframe role is enabled with required section 1, payload schema 1. The initial implementation is an intact synthetic reference fixture in the forward, pre-stall envelope. It uses fixed mass and geometry, diagonal principal inertia at the center of gravity, steady thrust along body +X, and direct control deflection. Calibration, post-stall behavior, Mach curves, actuator or propulsion lag, fuel changes, ground contact and client integration are separate slices.

The payload is exactly 360 bytes. All fields are little-endian f64 with no padding. Its first five values are mass in kg, principal inertia about body X/Y/Z in kg·m², and maximum thrust in N. Four station records follow in right wing, horizontal stabilizer, vertical stabilizer and fuselage order. Each record contains ten values:

| Field order | Unit and meaning |
| --- | --- |
| Offset X, Y, Z | FRD meters from the center of gravity. The right-wing Y is positive. Other station Y values are zero. Derive the left wing by negating right-wing Y. |
| Area | Positive square meters. |
| Lift zero, lift slope | Dimensionless zero-incidence coefficient and nonnegative slope per radian. |
| Drag zero, induced drag | Nonnegative dimensionless drag coefficients. |
| Incidence limit, control limit | Radians, inclusive range from zero to π/2. |

Mass and principal inertias are positive. Maximum thrust is nonnegative. Values are finite. The fuselage uses only area, offset and zero-incidence drag; its lift, induced drag and limits are zero in the pack. The YAML role is `airframe`, with `mass_kg`, `inertia` (keys `x_kg_m2`, `y_kg_m2`, `z_kg_m2`), `maximum_thrust_n`, and mappings `right_wing`, `horizontal_tail`, `vertical_tail` and `fuselage`. Each mapping supplies an `offset` vector, `area_m2` and `drag_zero_lin`. Lifting stations also require `lift_zero_lin`, `lift_slope_per_rad`, `induced_drag_lin`, and `incidence_limit_rad` and `control_limit_rad` or their degree alternatives.

A configured `SimWorld` stores CG position and velocity in ENU, attitude as a normalized scalar-last FRD-to-ENU quaternion, and body rates as FRD radians per second. During the normal atmosphere and kinematics phase, sample the shared atmosphere at each world-transformed station at time `Tick * Dt`. Use the CG velocity minus local wind, rotated into FRD, plus body rate crossed with the station offset. Drag opposes that velocity. At positive incidence the wing and horizontal tail lift perpendicular to the local flow toward body up, and the vertical tail side force acts toward body left at positive sideslip. The synthetic polar uses C_L = C_L0 + ΔC_L, where ΔC_L = lift slope × clamped effective incidence. Use C_D = C_D0 + k × (ΔC_L)². C_D0 is the baseline drag coefficient at zero effective incidence, including any drag associated with baseline lift C_L0. This increment-based convention follows the [existing flight-model design](design/SIMPLIFIED_FM.md#2-analytical-polars-and-compressibility). Multiply by local dynamic pressure and station area. Sum forces and offset-cross-force moments in fixed station order. Positive roll increases left-wing incidence and reduces right-wing incidence; positive pitch reduces horizontal-tail incidence; positive yaw increases the vertical-tail input. Zero flow contributes zero aerodynamic load.

Integrate world acceleration using body force rotated into ENU plus gravity, `g = 9.80665 m/s²` downward. Integrate body rates using diagonal inertia and the gyroscopic term `ω × (Iω)`. Advance position and attitude using the updated velocity and rates. A zero angular rate preserves attitude. The airframe mode uses snapshot schema 2; retain all previous snapshot checks and include selected pack paths, velocity, quaternion and rates in its state hash. The existing synthetic scaffold keeps snapshot schema 1 and its previous serialization. Maintain identical snapshot and scratch compatibility checks for repeated runs of the same selected packs. Scratch copying requires caller-provisioned storage with compatible capacities, timestep, config hash and selected pack paths. Create that world through the flight factory before copying. A missing, scaffold-mode or otherwise incompatible scratch destination is rejected before mutation.

## Phase 1E station polar extensions

Existing airframe schema 1 packs retain their 360-byte payload and the bounded linear Phase 1D polar. An airframe with any extended station uses required section 1, payload schema 2. Schema 2 starts with the identical 360-byte payload, followed by one extension record per serialized station in the same order. The derived left wing shares the right-wing extension. No extension changes replay state layout.

Each extension starts with a u8 stall-present flag (0 or 1) and a little-endian u32 Mach knot count (zero or at least two). If the stall flag is set, three little-endian f64 values follow: plateau incidence in radians, residual lift fraction and drag rise. Then the Mach knots follow as little-endian f64 triples: Mach, lift-increment multiplier and additive wave drag. The reader rejects unknown schema versions, invalid flags or counts, incomplete extensions and trailing data. Mach knots must be finite, nonnegative and strictly increasing in Mach, with finite nonnegative multipliers and drag values.

Use local station Mach equal to air-relative speed divided by the sampled speed of sound. Interpolate the Mach multiplier and wave drag independently and linearly, holding the first and last values outside their knot range. An absent Mach curve supplies multiplier 1 and wave drag 0. Scale the signed lift increment from the Phase 1D polar by the Mach multiplier. The baseline C_L0 stays fixed.

A post-stall extension requires plateau angle strictly above the station's critical incidence limit and at most π/2, a residual lift fraction in [0, 1], and finite nonnegative drag rise. Beyond the critical angle, define progress t as the distance from that angle divided by the distance to the plateau angle, clamped to [0, 1] using absolute effective incidence. Attenuate total lift at the signed critical angle by linear interpolation from 1 to the residual fraction, and add stall drag equal to drag rise × t². After attenuation, induced drag uses the resulting lift minus C_L0. Wave drag is additive and independent of incidence. The fuselage can specify Mach wave drag and continues to generate zero lift. It has no post-stall extension.

For YAML, lifting stations may add a `post_stall` mapping with `plateau_incidence_rad` (or `_deg`), `residual_lift_lin`, and `drag_rise_lin`. Each station may add `mach_curve`, a sequence of mappings with `mach`, `lift_multiplier_lin`, and `wave_drag_lin`. Omit both keys to keep Phase 1D station behavior. The baker emits schema 1 when no station opts in.

## Phase 1F tail airflow lag

Payload schema 3 is the schema 2 layout followed by two little-endian f64 values: the horizontal and vertical tail time constants in seconds. Both are finite and nonnegative, and at least one is positive. Each lagged tail filters its local incidence with weight `1 - exp(-dt / tau)` before adding the direct control offset. The first nonzero flow seeds the filter and zero flow preserves it. In YAML the tail mappings take `flow_lag_s` or `flow_lag_ms`. A lagged airframe uses snapshot schema 3, which adds each tail's initialized flag and filtered incidence to the state hash.

## Phase 1G engine response lag

Payload schema 4 is the schema 2 layout followed by three little-endian f64 values in seconds: horizontal tail, vertical tail and thrust time constants. The thrust constant is finite and positive. The tail constants are finite and nonnegative and may both be zero. The engine holds a throttle state in [0, 1] that follows the clamped commanded throttle with weight `1 - exp(-dt / tau)`; thrust is maximum thrust times that state. The first tick seeds the state from the command. The same time constant applies to spool-up and spool-down. In YAML the airframe takes `thrust_lag_s` or `thrust_lag_ms`. Such an airframe uses snapshot schema 4, which adds both tail filter records and the throttle state's initialized flag and value to the state hash. The baker emits schema 4 only when the thrust constant is positive; otherwise it emits schema 3, 2 or 1 as before.

## Phase 1H fuel burn and mass properties

Payload schema 5 is the schema 2 layout followed by nine little-endian f64 values: horizontal tail, vertical tail and thrust time constants in seconds (each finite and nonnegative, all may be zero), then fuel capacity in kg (positive), fuel flow at full throttle in kg/s (nonnegative), principal inertia at full fuel about body X/Y/Z in kg·m² (positive) and the CG position at full fuel along body +X from the empty CG in meters. All are finite. In such an airframe `mass_kg` and `inertia` are the empty values and station offsets are measured from the empty CG. In YAML the airframe takes a `fuel` mapping with `capacity_kg`, `maximum_flow_kg_per_s`, `full_inertia` (`x_kg_m2`, `y_kg_m2`, `z_kg_m2`) and `full_cg_shift_x_m` or `_nm`.

With remaining fuel fraction `f`, mass is empty mass plus `f` times capacity, each principal inertia interpolates linearly from empty to full, the CG is at `f` times the full shift, and every station arm is its offset minus the CG position. Each tick uses the mass properties at its start, then burns full-throttle flow times the throttle the engine is running at (after the Phase 1G lag, if any) times `dt`, limited to the fuel left. With no fuel left, thrust is zero. The model is quasi-static: it omits the inertia rate term, the momentum of expelled fuel and the small motion of the CG point through the body.

`FlightState.FuelBurnedKg` is the fuel used since full tanks. It defaults to zero, must not exceed capacity and must be zero for an airframe without fuel. The position is the CG position. A fuelled airframe uses snapshot schema 5, which adds both tail filter records, the throttle state and the burned fuel to the state hash.

## Phase 1J control laws

Payload schema 6 is the schema 2 layout followed by the three lag constants of schema 4 (all may be zero), a u8 fuel flag (0 or 1), the six fuel values of schema 5 if the flag is set, and the control block. The block holds a u8 mode (0 direct, 1 stability augmentation, 2 fly-by-wire); f64 pitch, roll and yaw actuator slew rates in rad/s (positive); f64 pitch, roll and yaw rate damping gains in seconds (nonnegative); a u32 gain knot count (zero or at least two); and the knots as f64 pairs of dynamic pressure in Pa and gain multiplier, both nonnegative, strictly increasing in pressure. Fly-by-wire adds f64 maximum, minimum and knee load factor, proportional gain and integral gain per second, then maximum and minimum angle of attack in radians, a knee on the pitch command and a command gain per radian. Direct mode has zero damping and no knots. Load factor limits leave at least one knee on each side of 1 g. Twice the angle-of-attack command knee is at most `gain_per_rad` times the angle between the two limits, so the two soft regions do not overlap. Surface deflection limits come from the airframe's [aerodynamic representation](#aerodynamic-representations); a station-based airframe uses its station control limits.

In YAML the airframe takes a `control` mapping: `mode` (`direct`, `sas` or `fbw`), `actuators` (`pitch_slew_rad_per_s`, `roll_slew_rad_per_s`, `yaw_slew_rad_per_s`), `damping` (`pitch_s`, `roll_s`, `yaw_s`; not in direct mode), optional `gain_schedule` knots (`dynamic_pressure_pa`, `gain_multiplier_lin`), and for fly-by-wire `load_factor` (`maximum_lin`, `minimum_lin`, `knee_lin`, `proportional_lin`, `integral_per_s`) and `angle_of_attack` (`maximum_rad`, `minimum_rad` or `_deg`, `knee_lin`, `gain_per_rad`).

For new YAML bakes, a nonempty schedule must have at least two knots. Pressure must strictly increase and the multiplier must strictly decrease at every step. Both are finite and nonnegative. Existing binary packs retain their original load rules. The last pressure knot does not establish an operating envelope. Verify stability separately above that knot, where the multiplier holds constant.

Each tick computes surface positions, as fractions of the control limit, from the stick and the state at the start of the tick. Dynamic pressure and angle of attack use the air-relative velocity at the CG. The gain multiplier interpolates the schedule, holds its end values, and scales the damping, proportional and integral gains, not the angle-of-attack gain. Stability augmentation subtracts gain times body rate from each stick axis. Fly-by-wire does the same in roll and yaw. In pitch, the stick commands load factor linearly from 1 g to either limit, softened by `tanh` inside the knee. The command is proportional plus integral action on the load factor error, minus pitch damping, then softly held between `gain_per_rad * (limit - alpha)` for both angle-of-attack limits. The load factor is the previous tick's aerodynamic force along body -Z over weight. The integrator stops while the limiter or surface blocks further motion. Actuators move toward the clamped command at their slew rate and start at the first command.

The angle-of-attack and load factor limits shape the command; they do not guarantee the aircraft stays inside them. The control mode is fixed by the asset. A controlled airframe uses snapshot schema 6, which adds the schema 5 records and the actuator positions, integrator and load factor to the state hash.

## Phase 1K thrust table

Payload schema 7 is the schema 2 layout followed by the three lag constants of schema 4, the u8 fuel flag and optional fuel values of schema 6, the thrust table, a u8 control flag (0 or 1) and, if set, the schema 6 control block. The table is a u32 altitude count and u32 Mach count (each at least two), the f64 Mach breakpoints, then for each altitude an f64 altitude in meters and one f64 multiplier per Mach breakpoint. Altitudes and Mach breakpoints are finite and strictly increasing, Mach is nonnegative, and multipliers are finite, nonnegative and may exceed 1. In YAML the airframe takes `thrust_table` with `mach`, a sequence of numbers, and `rows`, each with `altitude_m` or `_nm` and `multiplier_lin`, a sequence.

Thrust is maximum thrust times the bilinearly interpolated multiplier times the running throttle (after any engine lag). Both axes hold their edge values outside the grid. Altitude is the geometric mean-sea-level altitude of the CG from `IAtmosphereService.GeometricAltitudeM`, and Mach is the CG air-relative speed over the local speed of sound. There is one table, for maximum power. Fuel flow follows the running throttle and not the multiplier. An airframe without a table has a multiplier of 1 and bakes as before. The table adds no replay state, so the snapshot schema is that of the airframe's other features.

## Phase 2C product of inertia and surface limits

An airframe may carry `inertia.xz_kg_m2`, I_xz = ∫xz dm in body axes, so the tensor element is −I_xz. With fuel, `fuel.full_inertia.xz_kg_m2` is also required and the value follows the fuel fraction. Each state needs I_x I_z > I_xz². Zero or absent keeps the principal-inertia arithmetic and the earlier payload schemas.

A nonzero value bakes payload schema 9: the schema 2 layout, three lag constants, fuel flag and optional fuel values, a u8 total-lift induced drag flag, a u8 thrust table flag and optional table, a u8 control flag and optional block, then two f64 values, I_xz empty and full (the latter zero without fuel).

Control laws and performance analysis read surface travel and the maximum angle of attack from the airframe definition rather than from stations.

## Phase 1Q ground effect

A station airframe may declare `ground_effect` with `span_m` or `span_nm` and `lift_gain_lin` (0 to 1). It is baked as airframe section 2, required, version 1: two f64. The definition section and its schema are unchanged. Table airframes reject the key; their ground effect would need a height dependence in the tables.

With a terrain in the world (`CreateFlight(..., terrainPath)`), each wing half takes its height h above the surface at its own position. Induced drag is multiplied by φ = r²/(1 + r²) with r = 16h/span (McCormick), and lift by 1 + gain·(1 − φ). A height below zero counts as zero. Tail and fuselage are unaffected, as are performance tools, which have no terrain. The wing must stay within the terrain domain; a query outside it throws. A world without a terrain, or an airframe without the section, flies as before and keeps its replay state; otherwise the terrain path is part of snapshot compatibility and the state hash. The model is generic and is not calibrated against any aircraft.

## Aerodynamic representations

[ADR 0003](adr/0003-aerodynamic-representations.md). The station-based representation is described in the airframe sections above and is unchanged. The table-based representation is implemented (Phases 2D and 2E); no production airframe uses it.

An airframe selects exactly one representation. Pack validation rejects both, neither, or an incomplete or malformed dataset. No station force, moment or damping is added to aggregate coefficients.

A table-based airframe supplies:

| Item | Requirement |
| --- | --- |
| Reference geometry | Area, span and mean aerodynamic chord |
| Coefficients | Body-axis force C_X, C_Y, C_Z and moment C_l, C_m, C_n, with FRD signs |
| Dependence | Angle of attack, sideslip and control-surface deflections, interpolated multilinearly. A Mach axis is optional |
| Damping | Derivatives in the nondimensional rates pb/2V, qc̄/2V and rb/2V |
| Moment reference | A point relative to the center of gravity |
| Limits | Surface travel per axis and the usable angle-of-attack and sideslip ranges |

The solver moves moments to the center of gravity exactly once: M_cg = M_ref + (r_ref − r_cg) × F. Tables give moments about the declared reference and contain no center-of-gravity correction.

A lookup outside a table's domain holds the edge value and raises a diagnostic flag. Flags are derived from each evaluation; they are not simulation state, are not serialized or hashed, and no physics, controller or AI branches on them. A result with a raised flag does not count as successful aerodynamic validation.

Inertia may carry one product of inertia, I_xz = ∫xz dm. The tensor element is −I_xz; I_xy and I_yz stay zero. An airframe with I_xz = 0 uses the existing principal-inertia calculation, so legacy digests do not change.

Control laws and performance diagnostics read surface travel and angle limits from the representation. A station-based airframe derives them from its station values, as before.

Evaluation is deterministic and allocation-free. `SimCli` converts and bakes the tables; `SimCore` adds no dependency.

### Table format

The `aerodynamics` block of an airframe.

A table airframe (payload schema 10) declares `mass_kg`, `inertia`, `maximum_thrust_n` and `aerodynamics`, and may declare `thrust_lag`, `fuel`, `thrust_table` and `control` as a station airframe does. It takes no station or tail-lag keys. Its payload is mass, three inertias, thrust, thrust lag and the two I_xz values (eight f64), a fuel flag and fuel block, a thrust-table flag and table, the aerodynamic block, then a control flag and block.

In the tick the coefficients are evaluated once per substep from the air-relative velocity, the surface deflections (stick fraction times travel) and the body rates made nondimensional with airspeed. The force acts at the center of gravity and the moment is M_ref + (r_ref − r_cg) × F, where r_ref is measured from the empty center of gravity and r_cg is the fuel shift. At zero airspeed the tables contribute nothing. `SimWorld.LastAerodynamicRanges` reports the variables held at an edge in the last tick; it is not state and is not serialized or hashed.

`SimCli performance` and `roll` add `out-of-range=` when a reported value, including the header's ceilings and glide ratio, held a table edge; such a line validates nothing. `roll ... trace` adds an `out-of-range` column for table airframes, with names separated by `|`. Trim and flyability checks enforce both ends of the declared alpha range. The minimum-speed search stays inside the declared alpha range and reports `stall=not-found-within-alpha-range` when the slowest glide is at the last angle it could trim, whether the alpha range or the elevator data ended it.

Each coefficient (`cx`, `cy`, `cz`, `cl`, `cm`, `cn`) is the sum of its terms, and each needs at least one term. A term is a table over up to six distinct axes (`alpha`, `beta`, `elevator`, `aileron`, `rudder`, `mach`), interpolated multilinearly, optionally multiplied by one rate (`roll` pb/2V, `pitch` qc̄/2V, `yaw` rb/2V). A term without axes is a constant. Axes have at least two strictly increasing, unevenly spaced breakpoints. Values run with the last axis fastest. At most 256 terms and 2²⁰ values.

Angles are radians after baking. A surface deflection is positive in the direction positive stick commands it: elevator nose up, aileron roll right, rudder as the yaw input. A source with another convention is converted before baking.

A lookup outside an axis, or an angle of attack or sideslip outside the declared usable range, holds the edge value on each axis and sets that variable's flag.

The YAML block has `reference` (`area_m2`, `span_m`, `chord_m`), `moment_reference` (FRD from the center of gravity), `surface_limits` (`roll`, `pitch`, `yaw` angles), `alpha_range` and `beta_range` (`minimum`, `maximum`), and `terms`, each with `coefficient`, optional `rate`, optional `axes` of `variable` with `breakpoints_deg`, `breakpoints_rad` or, for Mach, `breakpoints_lin`, and `values`.

The binary block is little-endian: area, span, chord, moment reference X, Y, Z, roll, pitch and yaw travel, alpha minimum and maximum, beta minimum and maximum (thirteen f64), u32 term count; per term u8 coefficient, u8 rate and u8 axis count; per axis u8 variable, u32 breakpoint count and the f64 breakpoints; then the f64 values.

## Phase 1R landing gear

Optional airframe mapping `landing_gear` adds required section 3 version 1. Its twelve little-endian finite f64 values are the XYZ coordinates of `nose` and `right_main` (body axes, uncompressed contact points relative to the zero-fuel CG, usual length keys converted to meters), then `spring_n_per_m`, `damping_ns_per_m`, `mu_lin`, `slip_mps`, `area_m2`, `delta_cd0_lin`. Nose Y is zero, main Y positive, nose X ahead of main X and both Z positive. Mirror the main across Y=0. Damping and drag increment are nonnegative, other scalar parameters positive. All three wheels share the same strut and tire coefficients.

Gear-equipped worlds use snapshot schema 7 with BrakeLin (f64) and GearDown (bool) immediately after throttle in the hash input. Default gear is up. Down adds one drag increment at the CG using the specified reference area even without terrain. With terrain, split the coupled tick into ceil(120 dt) equal steps (maximum 1024). Each wheel applies unilateral spring and normal damping at its own terrain sample. Lateral slip and main-wheel braking use linear saturation at slip_mps and a shared Coulomb limit per wheel. BrakeLin clamps to [0,1]. Commands are instantaneous. No steering, rolling resistance, spin state, travel stops or airframe collision.

## Phase 2F axisymmetric ordnance

Production role ID `4` (`ordnance`), section `1`, payload schema `1` encodes an unguided 6-DOF axisymmetric ordnance body (little-endian): `launch_mass_kg`, `axial_inertia_kgm2`, `transverse_inertia_kgm2`, `area_m2`, `length_m`, `cx_k_lin`, `dist_from_cm_to_stab_m`, three `wdk_lin` components (10 `f64`), `drag_curve_count` (`u32 >= 2`) pairs of `(mach_lin, cd_lin)` (`f64`), and `stage_count` (`u32 >= 0`) motor stages of `(delay_s, burn_time_s, propellant_mass_kg, sea_level_thrust_n, vacuum_thrust_n)` (`f64`).

Drag acts at body X `-dist_from_cm_to_stab_m` opposing air-relative velocity as `0.5 * rho * V^2 * area * cx_k * Cd(Mach)`. Rotational damping is `-0.5 * rho * V * area * length^2 * (wdk .* body_rates)`. Unguided ordnance may optionally author `aero.cn_alpha_per_rad` (finite `>= 0`; default absent `0.0` preserves the legacy drag-only path), baked as optional role-local ordnance section `8` (`flags=0`, `version=1`, one little-endian `f64`); it adds linear normal force `0.5 * rho * V^2 * area * Cn` opposing body crossflow with `Cn = cn_alpha_per_rad * sin(alpha)` at the same aerodynamic center `(-dist_from_cm_to_stab_m, 0, 0)`, contributing lift force and weathercock restoring moment. Guided ordnance uses `guidance.cn_alpha_per_rad` and baking rejects `aero.cn_alpha_per_rad` when `guidance:` is present. `OrdnanceDefinition.UnguidedCnAlphaPerRad` exposes the value. Motor stages burn linearly over `[delay_s, delay_s + burn_time_s]` with thrust along body `+X` interpolated linearly between sea-level (`101325 Pa`) and vacuum (`0 Pa`) using `P = rho * R * T`, floored at `0 N`. Inertia scales proportionally with instantaneous mass ratio `m / launch_mass_kg`. Ordnance worlds use snapshot schema `8`, serializing `OrdnanceState` (`PositionM`, `VelocityMps`, `BodyToWorld`, `BodyRatesRadps`, `FlightTimeS`) after `Tick`. Scaffold (`1`) and airframe (`2`–`7`) schemas are unchanged.

## Phase 2G guided ordnance

**Optional fin hinge-moment derating (realism cleanup Slice 3).** `OrdnanceGuidanceDefinition` accepts a trailing optional `double finHingeQRefPa = 0.0` (property `FinHingeQRefPa`, finite and `>= 0`; invalid values throw `ArgumentOutOfRangeException`). It is authored as optional `guidance.fin_hinge_q_ref_pa` and baked only when `> 0` as optional role-local **section 19** (`flags=0`, `version=1`, `reserved=0`, `length=8`, one little-endian `f64`); omitted for zero/unset so existing guided packs stay byte-identical and the config-set hash is unchanged. Section 19 is rejected on non-ordnance roles, on unguided ordnance, with wrong flags/version/length, or with non-finite/negative payload. Section 17 emission remains driven only by the four existing capability fields, never by hinge derating. In `OrdnanceDynamics.StepGuided`, when `qRef = FinHingeQRefPa > 0`, local wind-relative dynamic pressure `qBar = 0.5 * rho * speed^2` (same `qBar` as aerodynamic forces) gives `finScale = 1 / (1 + qBar / qRef)`, `finMaxEff = fin_max_rad * finScale`, `finRateEff = fin_rate_radps * finScale`. Fin target per-axis clamps use `finMaxEff`, Slew steps use `finRateEff * dt` with limit `finMaxEff`, and after slew the `(FinPitchRad, FinYawRad)` vector is radially clamped to magnitude `finMaxEff` preserving direction. Fin aerodynamic authority coefficient and TVC deflection/rate/authority are unchanged. For `qRef == 0.0` the legacy fin arithmetic path executes unchanged (no extra radial clamp), preserving the legacy pack hash, guidance state hash and trajectory bit-for-bit. Positive `qRef` is an optional per-missile capability: no existing reference config authors it.

Guided ordnance uses production role `4`, section `1`, payload schema `2`: the schema `1` payload followed by twenty little-endian `f64` values (`midcourse_hz` and `terminal_hz` finite in `[0, 240]`, `pn_gain`, `apn_gain`, `cn_alpha_per_rad`, `cn_max`, `induced_drag_k`, `fin_cn_per_rad`, `fin_arm_m`, `fin_max_rad`, `fin_rate_radps`, `tvc_max_rad`, `tvc_rate_radps`, `tvc_arm_m`, `max_accel_mps2`, `max_aoa_rad`, `max_rate_radps`, `handoff_cone_rad`, `rate_kp`, `aoa_kp`). `pn_gain` must be positive except for `pure_pursuit`, which permits `>= 0`; the other existing scalar rules are unchanged. Optional additive capabilities are described below.

Bounded normal force is `cn_max * tanh(cn_alpha * sin(alpha) / cn_max)` opposing body crossflow at `-dist_from_cm_to_stab_m`, with induced drag `induced_drag_k * Cn_total^2` added to `cx_k * Cd(Mach)`. Fin steering and TVC gimbal deflections are rate-limited and clamped. Guidance reads a world-owned `OrdnanceTrackEstimate` and ends in a fixed-gain `rate_kp` inner rate loop with aerodynamic trim feedforward and control-authority normalization. Legacy defaults retain Cartesian PN/APN with gravity compensation on canonical midcourse/terminal clocks (switching to `terminal_hz` when estimated `t_go < 2 s`, wrapping elapsed phase into `[0, period)`), and HOBS turn-in with a permanent anti-loop latch once `theta_obs <= handoff_cone_rad` and `closingSpeed > speed * cos(min(handoff_cone_rad, max_aoa_rad))` (or `> 0` when `speed <= 1`); legacy PN/APN remains disabled post-CPA when `closingSpeed <= 0`. Guided ordnance worlds use snapshot schema `9`, serializing `OrdnanceState`, `OrdnanceGuidanceState`, and `OrdnanceTrackEstimate`; unguided schema `1` / snapshot `8` remain unchanged.

**Range-free modular guidance (Slice 1, audits #1/#2/#3/#5; full contract in [R3C_MISSILE_GUIDANCE_CONTRACT.md](design/R3C_MISSILE_GUIDANCE_CONTRACT.md)):** `OrdnanceTrackEstimate` keeps its four-argument Cartesian constructor and adds `Kind`, `LosDirWorld`, `LosRateRadpsWorld`, `ClosingSpeedMps`; `FromAngleRate(losDirWorld, losRateRadpsWorld, closingSpeedMps = 0)` builds a valid `AngleRateOnly` estimate with zero Cartesian fields, finite unit LOS direction, finite LOS rate and finite closing speed. In `OrdnanceDynamics.StepGuided`, an `AngleRateOnly` track consumes only those angle fields: `PnApn` falls back to angle-only PN with zero APN, `AngleOnlyPn` uses `a_cmd = N * Vc * (omega x u)` with `Vc` the positive measured `ClosingSpeedMps` or `NominalClosingSpeedMps`, and `PurePursuit` uses only `losDirWorld` with rate `min(MaxRateRadps, AoaKp * thetaObs)`. Own-ship position/velocity are never used to synthesize range, relative velocity, or `t_go` for an angle-rate track. PN-like commands add `+(0, 0, GravityMps2)` iff `NavigationSuite != None`; `None` exhibits physical gravity droop. **Phase 4B supersedes the gating and closure rules in this paragraph:** gravity compensation applies iff `(ActiveNavSensors & NavSensorMask.VerticalReference) != 0`, where `ActiveNavSensors = InstalledNavSensors & ~JammedMask`; a legacy pack maps `NavigationSuite` to `InstalledNavSensors` and starts unjammed with `ActiveNavSensors == InstalledNavSensors`, so its behaviour is unchanged until a sensor is jammed. Closing speed is resolved by `ClosingSpeedSource`: `NominalConstant` always uses the configured nominal speed, while `None`/`MeasuredDoppler`/`InsOrOpticalExpansion` use positive measured closure with nominal fallback (see the Phase 4B section below). `LoblFovOnly` commands zero rate outside `HandoffConeRad`, never sets `HobsLatched`, and guides inside with the configured law; `OmniscientHobs` keeps legacy pre-latch turn-in. Both frequencies accept finite `[0, 240]` Hz: `0` executes the law every substep with zero elapsed phase, positive rates keep canonical elapsed scheduling, and range-free tracks plus pure pursuit use `terminal_hz` directly. Optional YAML keys under `guidance:` are `navigation_suite` (`none|vertical_gyro|ins|ins_gnss`, default `ins_gnss`), `guidance_law` (`pn_apn|angle_only_pn|pure_pursuit`, default `pn_apn`), `handoff_mode` (`omniscient_hobs|lobl_fov_only`, default `omniscient_hobs`), and `nominal_closing_speed_mps` (finite `>= 0`, default `0`). Any non-default value appends optional role-local section `17` (`flags=0`, `version=1`, little-endian length `12`: three enum bytes `navigation_suite`, `guidance_law`, `handoff_mode`, zero reserved byte, then `f64 nominal_closing_speed_mps`); legacy packs emit no section 17 and remain byte-identical. State hashing keeps the legacy prefix and appends the new track fields only when non-default; both single-body and multi-body copies carry the full struct. `SIM_INVARIANTS` and `SetOrdnanceTrack` reject unknown kinds, nonfinite angle fields, non-unit LOS (squared norm within `1e-6` of `1`), and angle-only PN without positive measured or nominal closure (both single-body and multi-body sweeps; `PurePursuit` exempt). Audit #4 (three-loop autopilot) remains separate; audit #23 (real seeker observables) is implemented by the passive SARH seeker update below; extra roadmap laws and roll modes are not implemented.

## Phase 3F passive SARH seeker (3F-2/3F-3)

`OrdnanceSeekerKind : byte { None=0, LauncherTrackDatalink=1, ActiveRadar=2, SemiActiveRadar=3 }` is exposed on `OrdnanceDefinition.SeekerKind`. Phase 4B appends `IrGen1Reticle=4`, `IrGen2Rosette=5`, `IrGen3TwoColor=6`, `IrGen4Iir=7` (the last is reserved for 4C); see the Phase 4B section below. `SarhSeekerSpec? OrdnanceDefinition.SarhSeeker` is set only by inline `seeker:` YAML on guided ordnance, baked as optional role-local ordnance section `7` (`flags=1` required, `version=1`, 151-byte payload; layout in `ORDNANCE_SCHEMA.md`). Legacy packs and the `OrdnanceDefinition` constructor are unchanged: `SeekerKind` reports `SemiActiveRadar` for a guided SARH spec, `ActiveRadar` for guided ordnance carrying an onboard radar mount (the existing runtime `SetOrdnanceActiveSeeker` path), `LauncherTrackDatalink` for other guided ordnance, and `None` for unguided; no `seeker:` means existing launcher-track/datalink behavior is unchanged. A `seeker:` block on unguided ordnance (no `guidance:`) is rejected at bake time, and raw packs carrying a seeker section on an unguided schema are rejected on load. Calling `SetOrdnanceActiveSeeker(true)` on a SARH ordnance throws `InvalidOperationException`; `SetOrdnanceTrack` throws for SARH because the seeker owns its estimate. `BindOrdnanceToLauncherTrack` with a SARH ordnance records a preferred-illuminator hint. For a pure seeker (`RequireContinuousIllumination=true`) the track id is ignored and may be zero; the pure seeker never reads launcher `TrackSlot`. For a non-continuous seeker (`RequireContinuousIllumination=false`), the launcher track is used only if the missile explicitly declares the optional `midcourse_datalink: true` add-on (`MidcourseDatalinkEnabled`, flags bit 2; defaults to false) **and** a nonzero id of a live Firm/Coasting launcher track is bound: that enables the datalink fallback before terminal acquisition or outside `HandoffRangeM`. With `midcourse_datalink` false or track id zero, a non-continuous seeker gets no datalink fallback and guides only on its own detections. The baseline missile is a plain passive receiver; no midcourse datalink, rear-reference receiver, INS, GNSS, or other add-on is required or assumed unless explicitly configured.

`SarhSeekerSpec` is immutable and validated: `RfReceiverSpec Receiver` (`role=OneWayIntercept`), `GimbalLimitRad` in `(0, pi/2]`, `DopplerGateHalfWidthMps > 0`, `MinClosingSpeedMps >= 0`, `CoastDurationS > 0`, `DropThresholdS >= CoastDurationS`, `RequireContinuousIllumination`, `RequireRearReference`, `MidcourseDatalinkEnabled` (opt-in, only valid when `RequireContinuousIllumination=false`), `HandoffRangeM >= 0` (0 disables handoff; only effective with midcourse datalink enabled and a nonzero bound track), optional `RearReferenceAntenna` required when `RequireRearReference`, `CcmConfig` (default `SarhSeekerKernel.DefaultCcmConfig`, optionally authored through `seeker.ccm:` section 13; validated by `CounterCountermeasureGate.ValidateConfig`), and `FloodIllumination` (default false; explicit flood/HOJ illumination bypass, section-7 flags bit 3). `SarhSeekerSpec.FlagsByte` encodes continuous=bit0, rear=bit1, midcourse datalink=bit2, flood/HOJ bypass=bit3. `SarhSeekerState` (value record struct) is stored per ordnance slot in `SimWorld` SoA (`ordnanceSarhStates`, owned/copied/hashed only in `SimWorld.Soa.cs`): `Phase` (`Searching/Locked/Coasting/Lost`, with `Locked/Coasting/Lost/Searching` convenience booleans), `Illuminator`, `Target`, `CenterFrequencyHz`, `LastDetectTimeS`, `TrackedPathRateMps`, `DopplerHz`, `LosDirWorld`, `LosRateWorldRadps`, `ClosingSpeedMps`, `RangeAssumedM`, `LastSnrLin`, `LastSinrLin`, `RearReferenceValid`. `ClosingSpeedMps` is the observable or nominal-zero closure described under lifecycle below; `RangeAssumedM` is retained only as a zero-valued field for snapshot layout compatibility (that SARH layout compatibility kept the schema at `16`; the current multi-body schema is `18`) and no longer carries a synthetic 500 m range. `SimWorld.TryGetOrdnanceSeekerState(handle, out state)` is the public read accessor. Multi-body snapshot schema is `18`; the state and `ordnanceTracks` are included in `WriteMultiBodyHash`, `CopyMultiBodyTo`, `ClearSoaSlot` and `#if SIM_INVARIANTS` finite/lock checks.

`SarhSeekerKernel` is a pure, stateless, zero-allocation span kernel in `SimCore/SarhSeekerKernel.cs`. `EvaluateSarhSeeker(busEmissions, busModes, targets, terrain, spec, prior, missilePosM, missileVelMps, missileBodyToWorld, simTimeS, dt, frontEndConfig, chaffClouds, preferredIlluminator, ref rng, out next, out estimate, out diagnostics, double nominalClosingSpeedMps = 0.0)` consumes only the RF bus plus physical target descriptors, terrain, atmosphere, and the unified chaff cloud geometry; it never reads tracker state or launcher `TrackSlot`. The trailing optional `nominalClosingSpeedMps` must be finite and `>= 0` (otherwise `ArgumentOutOfRangeException`); `SimWorld.UpdateSarhOrdnance` forwards `OrdnanceGuidanceDefinition.Guidance?.NominalClosingSpeedMps ?? 0.0`. It is a guidance input only and is not stored or hashed in seeker state. Illuminator eligibility: live emitting radar in `Stt`/`Ram` dwell mode or `Cw`/`Hprf` regime, waveform not EW/passive/reserved, in-band/frequency overlap with the passive receiver. The dwell mode is supplied alongside the bus because `RfEmission` has no mode field. `SelectIllumination(...)` exposes the same deterministic latched/preferred/first-eligible selection to `SimWorld` so the seeker's target pool is partitioned against the actual illuminating dwell.

Link/geometry: Leg 1 transmit gain uses the actual `RfEmission.BeamDirection` and `RfEmission.Antenna` mainlobe/sidelobe selection; Leg 2 uses a body-fixed hard gimbal bound from missile +X (`GimbalLimitRad`) and the seeker's own receive pattern, with its receive mainlobe steered along the tracked LOS (`prior.LosDirWorld`, clamped to the gimbal cone; body +X fallback while searching or with no prior LOS). A target beyond the hard gimbal bound is culled; a within-gimbal target is evaluated against the steered receive pattern. Both legs evaluate 4/3-Earth radio horizon, `ITerrainService.RaycastLos`, ITU-R P.676 one-way atmospheric loss and the unified 3F-1 chaff chord extinction `ChaffObscuration.ComputeChaffPathAttenuationLin` (default max optical depth; the resolved chaff descriptor's own cloud handle is excluded from both legs so its return is not self-attenuated). Bistatic RCS uses `RfMath.QueryRcsM2` with both target-local endpoint directions and `RfMath.ComputeBistaticReceivedPowerW` with `totalLoss = emission.SystemLossLin * receiver.SystemLossLin * L_atm1 * L_atm2 * L_chaff1 * L_chaff2`. Bistatic path rate is `(v_t-v_tx).u1 + (v_t-v_msl).u2`, Doppler `-pathRate/lambda`; the tracking gate is `|pathRate - TrackedPathRateMps| <= DopplerGateHalfWidthMps` and `MinClosingSpeedMps` gates `-pathRate`. Coherent look-down applies the MLC notch on half the target ground-radial projection along both legs and a sidelobe-clutter floor; non-coherent look-down adds clutter with processing gain. Noise/CFAR/processing gain/Swerling Pd/CRLB/glint formulas mirror `FrontEndReceiver` using its defaults; detection consumes one uniform draw and detected returns consume three Gaussian draws from `random[0]`. In-band wideband noise jamming on the seeker aperture uses the steered receive mainlobe/sidelobe pattern and is constrained by the same 4/3-Earth horizon, terrain LOS, ITU-R P.676 atmosphere and chaff extinction as the target link; each jammer contributes its one-way received power with bandwidth ratio. Rear-reference (when required) is an independent one-way illuminator-to-missile direct path using its own aft-facing antenna pattern, the actual illuminator transmit pattern toward the missile, separate MDS threshold (`receiver.MinDetectableSignalW`), LOS/horizon/terrain/atmosphere/chaff; it is valid only when the received reference power meets MDS and its SINR against thermal noise plus in-band noise jamming received on that aft pattern is at least `1.0` (jammers use the same horizon/terrain/atmosphere/chaff constraints with rear-pattern gain). Failure prevents or breaks lock. After those validity checks pass, the direct-path carrier Doppler is computed deterministically from the actual illuminator and missile flight velocities and unit illuminator-to-missile direction `u_tx→msl`: `f_d,ref = -(v_msl - v_tx)·u_tx→msl / lambda`, and `RearReferencePathRateMps = -lambda * f_d,ref` (zero and invalid if nonfinite). That trailing non-hashed scratch diagnostic reports the reference leg used by the mixer beat; it is not guidance truth.

**SARH seeker CCM and collocated DRFM (R2-E, audit #34 partial; details `Docs/design/R2E_SEEKER_CCM_DRFM.md`):** after a detected target return, `SarhSeekerKernel.EvaluateTarget` scans `busEmissions` for in-band `DrfmRepeater`/`NoiseJammer` emissions arriving inside the seeker receive mainlobe and angularly collocated with the target return (`dot(jammerDir, receiveBoresight) >= cos(rxHalfBeam)` and `dot(jammerDir,u2) >= cos(rxHalfBeam)`; no identity comparison). It builds a seeker `RfDetection` from measured Az/El/Doppler, bistatic range `r1+r2` when range-valid, coherent Doppler mask, measured Sinr/Snr/sigmas, and observed deception terms `LeadingEdgeOffsetM=RangeOffsetM`, `VelocityGateOffsetMps=0.5*DopplerOffsetMps*f_emission/f_receiver` (bistatic-to-monostatic gate conversion), `ConicalScanAmDepth=AmModDepth`, `CrossEyeGainRatio=CrossEyeGainRatio`, wrapped `Q_anom=wrap(CrossEyePhaseRad-pi)` (noise-jammer RGPO/VGPO stripped; noise-power Js fields zero on the gate input; `Deception` diagnostic default; `HasExpectedTrackRangeRate=false`), then calls `CounterCountermeasureGate.Evaluate(detection, spec.Receiver, spec.CcmConfig, outcome)` using stackalloc length-1 buffers. `SarhSeekerSpec.CcmConfig` defaults to `SarhSeekerKernel.DefaultCcmConfig` (SLB 4, SLC 0.01, leading-edge gate 75 m, range-rate tol 40 m/s, conical-scan AM sensitivity 0.1 rad, cross-eye scale 0.05 rad, phase-anomaly tol 0.3 rad) and may be authored per seeker via `seeker.ccm:` (see below); `CounterCountermeasureGate.ValidateConfig` is shared by gate and spec validation. Rejected gate outcomes return `Detected=false`, `CcmRejected=true`, `CcmRejectionReason` and no target return/lock. Accepted outcomes adopt the gate-adjusted `AzRad`/`ElRad`/`DopplerHz`: conical-scan trackers accumulate AM angle bias while monopulse is AM-immune; cross-eye applies gain/phase angle bias unless a `PhaseAnomaly`-capable receiver rejects high-gain near-anti-phase returns; `LeadingEdge`-capable receivers reject RGPO range offsets over the leading-edge gate. For VGPO, the authored path-rate offset `V` is converted into the shared gate's monostatic input `Vg = 0.5*V*f_emission/f_receiver`, so the gate Doppler shift is `-V/lambda_emission` and the seeker's measured path rate (`-lambda_emission*Doppler`) shifts by exactly `+V`, including when receiver center frequency differs from the emission carrier. `SarhSeekerDiagnostics` gains trailing non-hashed fields `CcmInducedAngleBiasRad`, `CcmRejected`, `CcmRejectionReason`, `CcmDeceptionObserved`. Per-seeker CCM authoring: optional `seeker.ccm:` YAML mapping (`slb_guard_ratio_lin`, `slc_null_depth_lin`, `leading_edge_range_gate_m`, `range_rate_consistency_tol_mps`, `conical_scan_am_sensitivity_rad`, `cross_eye_angle_scale_rad`, `cross_eye_phase_anomaly_tol_rad`, `bypass_ccm_gates`; omitted fields inherit defaults; unknown/invalid fail bake) bakes to optional role-local binary section id 13 for `Ordnance` (flags=0, version=1, 57 bytes: seven LE `f64` + one strict 0/1 `u8`), valid only with a SARH seeker section 7; absent mapping leaves legacy packs byte-identical. `EvaluateTarget` uses `spec.CcmConfig`, so higher authored AM sensitivity scales conical-scan bias and authored bypass allows otherwise-rejected RGPO. Bistatic chaff partitioning now uses `ChaffBistaticCellSpec` + `ChaffObscuration.PartitionInCellBistaticRcsM2` (details `Docs/design/R2E_BISTATIC_CHAFF_CELL.md`). Illuminator matching (R2-E channel coding, B30; details `Docs/design/R2E_ILLUMINATOR_CHANNEL_MATCHING.md`): `IsIlluminatorEligible`/`SelectIllumination` gain optional `allowUnmatchedChannel=false`; in addition to existing mode/waveform/passband eligibility, a strict seeker accepts an illuminator only when `|emission.CenterFrequencyHz - seekerReceiver.CenterFrequencyHz| <= max(1.0, emission.BandwidthHz)` (seeker tuned carrier within one emission channel bandwidth of radar centre); latching does not retain an ineligible emitter. `SarhSeekerSpec.FloodIllumination` (optional ctor arg, optional `seeker.flood_illumination` YAML, section-7 flags bit 3 `0x08`, payload still 151 bytes) explicitly bypasses the tuned-channel check for flood/HOJ illumination; `EvaluateSarhSeeker` and `SimWorld.UpdateSarhOrdnance` pass `spec.FloodIllumination` so kernel and target pool select the same illuminator. Rear/direct-reference noise handling remains R1-E3 pattern/SINR behavior. Only optional seeker-side HOJ/SLC gate fallback remains unimplemented; all audit #34 scope is implemented.

Lifecycle: a gated detection with `draw < Pd` sets `Locked` and updates the range-free alpha-beta LOS observer (`LosDirWorld`, `LosRateWorldRadps`) and closing speed. Target association is purely physical: every non-emitter descriptor in the target pool (airframe, resolved chaff, or other scatterer) is evaluated on each dwell, and the seeker selects the highest processed-signal candidate among returns passing the gimbal/antenna and Doppler gates. While `Locked`/`Coasting`, or `Lost` with a retained LOS, the Doppler speedgate is anchored to the prior `TrackedPathRateMps`; the prior `Target` handle only decides whether LOS smoothing carries over and never excludes a candidate. A stronger gate-matched scatterer (resolved chaff, decoy or wingman) can therefore capture an existing lock; switching scatterers resets the LOS observer for the new return. Closing speed is purely observable or nominal: with `RequireRearReference=true`, the mixer beat `measuredPathRate - rearRefPathRateMps` cancels illuminator common motion and yields `Vc_est = clamp(max(0, -0.5 * (measuredPathRate - rearRefPathRateMps)))`; with `RequireRearReference=false` and `nominalClosingSpeedMps > 0`, `ClosingSpeedMps` is exactly `0.0` (AngleRateOnly plus `OrdnanceGuidanceDefinition.NominalClosingSpeedMps` supplies the PN closure); otherwise (no rear reference, nominal zero) the front-dish Doppler alone gives the forward-engagement approximation `Vc_est = clamp(max(0, -0.5 * measuredPathRate))`. On same-target updates `ClosingSpeedMps = 0.6*Vc_est + 0.4*prior.ClosingSpeedMps` for the two measured paths; a target switch or first lock uses `Vc_est`; nonfinite/negative results clamp to `0.0`. No un-noised LOS or ground-truth target velocity is read for this estimate: return kinematics enter only through measured bistatic path rate/Doppler, while flight-state illuminator/missile velocities enter only the deterministic direct-path carrier Doppler above. No INS, GNSS, or navigation-error model is required or implied, and the seeker never asks for a navigation add-on. `SarhSeekerKernel.BuildEstimate(in state, simTimeS)` returns default outside `Locked`/`Coasting`; otherwise it propagates `Normalize(RotateLos(LosDirWorld, LosRateWorldRadps, elapsed))` over `elapsed = max(0, simTimeS - LastDetectTimeS)`, rejects nonfinite/non-unit directions or nonfinite rate/closure, projects `LosRateWorldRadps` orthogonal to the propagated LOS, and returns `OrdnanceTrackEstimate.FromAngleRate(losDir, losRate, state.ClosingSpeedMps)` — an `AngleRateOnly` estimate whose Cartesian position, velocity and acceleration are all zero. No synthetic 500 m range or Cartesian track is constructed; `StepGuided` consumes the angle fields directly. Zero measured closure is valid seeker state but not automatically a valid angle-only PN track: after any optional midcourse-datalink choice, `SimWorld.UpdateSarhOrdnance` withholds the final `AngleRateOnly` guidance track (sets `ordnanceTracks[w]` invalid, leaving seeker state/history/diagnostics intact) whenever the guidance law is PN-like (`PnApn`/`AngleOnlyPn`) and neither `ClosingSpeedMps` nor `NominalClosingSpeedMps` is positive. `StepGuided` then commands zero steering, so zero-closure acquisition of a receding target or a cancelled rear-reference beat cannot throw from inside the handoff cone or run pre-latch turn-in instead of handoff; a positive measured closure, positive nominal fallback, or `PurePursuit` keeps the angle track valid, and tracking resumes when measured closure becomes positive again. `OrdnanceDynamics.AngleRateTrackHasUsablePnClosure` is shared with `SetOrdnanceTrack` and the `SIM_INVARIANTS` single-body and multi-body sweeps, which reject an injected zero- or negative-closure angle-only PN track without positive nominal fallback. Misses while tracking set `Coasting` and keep a valid extrapolated estimate; at `CoastDurationS` the phase becomes `Lost` and `ordnanceTracks[w]` is set invalid so `StepGuided` zeros steering at its next guidance update (≤1/25 s midcourse or ≤1/80 s terminal); at `DropThresholdS` latch/filter clear to `Searching`. Illuminator selection prefers the latched emitter while it publishes an eligible emission; if it stops being eligible, selection falls back to the preferred bound launcher and then the first eligible bus emission on that tick, so a searching seeker cannot deadlock on a shutdown latched emitter. Only when `MidcourseDatalinkEnabled=true`, `RequireContinuousIllumination=false`, a bound launcher exists and its track id is nonzero may `SimWorld` use that launcher track as midcourse datalink before terminal lock or while outside `HandoffRangeM`; a pure seeker or datalink-less missile never reads launcher tracker state.

**Receiver model limits (explicit):** the SARH seeker receiver parses and validates `RfReceiverSpec.AngleTracker` and `EccmFlags` and runs `CounterCountermeasureGate` on detected returns with `spec.CcmConfig` (default `DefaultCcmConfig`, optionally authored via `seeker.ccm:` section 13): a `conical_scan` tracker accumulates AM angle bias while `monopulse` is AM-immune; `LeadingEdge`, `PhaseAnomaly` and other ECCM flags follow shared gate behavior on the constructed seeker detection, with noise-power `Js` fields zero on that gate input (noise continues to act through the physical SINR denominator, and seeker-side HOJ/SLC fallback is not enabled). Angle accuracy still uses the same CRLB/glint formula and `MonopulseSlopeKm` regardless of `monopulse` versus `conical_scan`; bistatic chaff partitioning is implemented (see 3F-2/3F-3 below) and tuned-channel illuminator matching with explicit flood/HOJ bypass is implemented (see R2-E paragraph above); only optional seeker-side HOJ/SLC gate fallback remains unimplemented. Rear-reference noise handling remains the R1-E3 pattern/SINR behavior.

**3F-2/3F-3 chaff integration:** `SimWorld` builds `rfChaffCloudScratch` once per sensor tick (`BuildChaffCloudDescriptors`) and passes `rfChaffCloudScratch.AsSpan(0, rfChaffCloudCount)` into `UpdateSarhOrdnance`, which forwards it to the kernel. The seeker's target pool is built through the unified `SimWorld.BuildRadarTargetDescriptors` at the missile position with the seeker's own antenna pattern/bandwidth as the cell, but with a bistatic chaff cell (`ChaffBistaticCellSpec` built from the selected illumination position/velocity/carrier/band/dwell and missile position/velocity/receiver): non-chaff targets carry `RfTargetDescriptor.InCellChaffRcsM2` from `ChaffObscuration.PartitionInCellBistaticRcsM2`, which attributes clouds by two-leg path range `R1+R2` (range-sum half-width `0.5*c/B_eff`), receiver-referenced angle and bistatic path-rate Doppler `(v-v_tx).u1+(v-v_rx).u2` (same dipole resonance, coherent decorrelation, nearest-target single ownership and resolved-cloud semantics as the monostatic kernel); resolved clouds outside every bistatic target cell are appended as independent competing scatterer descriptors. Monostatic radar dwells keep `ChaffCellSpec`/`PartitionInCellRcsM2` unchanged. The kernel adds `target.InCellChaffRcsM2 + frontEndConfig.ChaffInCellRcsM2` to its SINR denominator as bistatic in-cell chaff interference at the target's range/gains with the coherent processing gain applied to the partition's already dipole-resonant and coherent-Doppler-decorrelated in-cell chaff RCS (a consistent approximation to a cloud return at the target's bistatic range); a cloud is either in that cell or a resolved descriptor, never both. Resolved-chaff descriptors are evaluated by the seeker as competing physical targets only (excluded from self-attenuation via their own cloud handle) and can capture an existing airframe lock when they win the same gimbal/antenna and Doppler-gated processed-signal selection; there is no EntityHandle lock-in. Path extinction uses the same unified cloud span on both legs and the direct rear-reference path; no duplicate ray/chord physics exists in the SARH code.

## Phase 2H 3-DOF ballistic solver

Production role ID `5` (`ballistic`), section `1`, payload schema `1` encodes a 3-DOF point-mass projectile (`1`), chaff cloud (`2`), or flare (`3`): `kind` (`u8`), `mass_kg`, `caliber_m`, `dispersion_rad` (3 `f64`), `has_decoy` (`u8`), optional decoy fields `(bloom_time_s, bloom_area_multiplier, burn_time_s, peak_intensity)` (4 `f64`), and `cd_curve_count` (`u32 >= 2`) pairs of `(mach, cd)` (`f64`).

Reference area is `pi * (caliber_m / 2)^2`, scaled for decoys by `1 + (bloom_area_multiplier - 1) * min(1, flight_time_s / bloom_time_s)`. Drag opposes air-relative velocity using analytical quadratic-drag integration `v_rel / (1 + k * |v_rel| * dt)` with `k = 0.5 * rho * area * Cd(Mach) / mass_kg` (preventing overshoot or sign-flip under stiff supersonic chaff bloom), plus `-g` along `+Z`. Optional launch dispersion perturbs the initial velocity direction using deterministic Box-Muller Gaussian samples from `SimWorld` RNG while preserving launch speed. Decoys are active while `flight_time_s < burn_time_s` with intensity `peak_intensity * (0.2 + 0.8 * bloom_fraction)` and `0` after burnout. Ballistic worlds use snapshot schema `10`, serializing `BallisticState` (`PositionM`, `VelocityMps`, `FlightTimeS`, `Active`, `Intensity`).

## Phase 2I terminal lethality

Terminal lethality is a decoupled evaluation module (`TerminalLethality`) operating on swept step segments rather than coupling single-body target hacks or file I/O into `SimWorld.AdvanceSteps`. Swept closest point of approach (CPA) uses linear-segment relative trajectory interpolation over `[0, dt]` (exact for constant-velocity Mach 5 head-on closure at both `120 Hz` and `25 Hz`), clamping $s^* \in [0, 1]$ and evaluating `flight_time_cpa = flight_time_0 + s^* dt`. Proximity fuzing requires `flight_time_cpa >= arming_delay_s`, `miss_distance_m <= proximity_radius_m`, and true CPA (`s* < 1`, or direct skin impact `miss_distance_m <= target_radius_m` so approaching endpoints at `s* = 1` do not trigger prematurely); all vector/scalar inputs are validated finite with guarded `SimMath` trigonometry and division (`SafeAcos`, `SafeCos`, `SafeDiv`, `SafeNormalize`). **Contact-fuzed and kinetic warheads (R3-C-1a, audit #7 partial; details `Docs/design/R3C1_CONTACT_KINETIC_WARHEADS.md`):** `ProximityRadiusM == 0` denotes a contact fuze that detonates only for a direct hit (`miss_distance_m <= target_radius_m`); `FragMassKg == 0` denotes a kinetic hit-to-kill warhead that triggers only on a direct hit even if a positive proximity radius is configured, returns `Detonated=true, Kills=AirframeDestroyed` with zero fragment density/energy, and consumes no fragment-damage RNG. A direct hit takes precedence over a configured proximity radius and triggers contact-fuzed fragmentation (with the normal frag model below); the legacy non-direct proximity trigger still requires `miss <= ProximityRadiusM` and interior CPA. `ArmingDelayS` still gates all modes; distance/G-setback arming, forward-canted fuze beams and per-target vulnerability profiles remain open R3-C work. Negative proximity radius/fragment mass are rejected; the six-field `WarheadParameters` and replay layout are unchanged. `SimWorld.SpawnOrdnance` uses the same relaxed bounds (zero accepted, negative rejected), so zero-valued contact/kinetic warheads work in multi-body fuzing; DLZ grid YAML authoring (`DlzBaker.ValidateGrid`) accepts nonnegative proximity radius and fragment mass (zero = contact-fuzed / kinetic hit-to-kill; negative rejected), matching `TerminalLethality`/`SpawnOrdnance`; contact/kinetic DLZ cells register direct-hit `Detonated` outcomes only. B43 optional DLZ grid root keys: `max_battery_s` (default +Infinity; finite >0 or +Infinity accepted) caps launch-to-detonation flight to `floor(max_battery_s/dt+1e-9)` steps in both `RunShot` and evading loops (zero steps returns miss with no flyout/detonation; a value shorter than one timestep permits no shot); `require_lethal_kill` (default false) requires `outcome.Detonated && (outcome.Kills & AirframeDestroyed) != 0` for a successful cell; in the evading loop **any** `outcome.Detonated` terminates the shot immediately and returns whether it was lethal (no post-detonation continuation); legacy chunks unchanged. B44 adds optional DLZ grid key `datalink_latency_s` (finite >=0, default0) / `RunShot(..., double trackLatencyS=0)` (validated finite nonnegative): guidance track is stale by lag=min(latency,weapon flight time); in RunShot and the finite-lag evading loop it is back-propagated from target truth (pos - v*lag + 0.5*a*lag^2, v - a*lag), while in the evading loop when latency >= elapsed flight the cue is held at launch-time evader position/velocity with zero cue acceleration (matching RunShot launch-state hold); finite-lag evading approximation disclosed; lethality still evaluates true target/EVA. B45 adds optional DLZ grid key `seeker_acquisition_range_m` (default +Infinity; finite >0 or +Infinity validated) / `RunShot(..., double seekerAcquisitionRangeM=Infinity)` (validated positive or Infinity): when finite and actual target range <= range, RunShot and the evading TryHit loop supply the current true target track (seeker lock); outside, RunShot uses the datalink_latency_s stale-track rule and the evading loop uses ComputeEvaderCue (zero latency truth both ways => legacy identical). B46 adds optional DLZ grid key `seeker_lock_time_s` (default 0; finite >= 0 validated) / `RunShot(..., double seekerLockTimeS=0)` (validated finite nonnegative): shared `TerminalLethality.AdvanceSeekerLock(range, acquisitionRange, lockTimeS, dt, ref dwell)` resets dwell outside the finite basket/infinite gate, activates immediately for zero lock time, otherwise accumulates continuous in-basket dt until dwell >= lock time (1e-12 tolerance); until locked guidance uses the datalink/INS cue, then the seeker true current track (RunShot and evading TryHit loop). Zero latency range/lock settings reproduce legacy exactly. B66 adds optional DLZ grid key `evasion_reaction_delay_s` (default 0.0 s; finite `>= 0`), a deterministic reaction delay before the `R_ne` evading target starts its lateral turn toward cold (+X): during the first delay seconds of flyout elapsed time the target keeps its nominal aspect heading, velocity and speed constant (zero turn/zero target acceleration), then the lateral turn law resumes from the first tick whose start-of-tick elapsed time reaches the delay (within `1e-12 s`); `DlzBaker.ComputeEvaderHeadingDelta` returns 0 while `elapsedS + 1e-12 < reactionDelayS`, else the shortest wrapped heading error toward +X clamped to `+/- (evasion_accel_g*9.80665/speed)*dt` (zero rate when current speed <= 1 m/s; speed equals target speed when induced-drag bleed is zero). The evading `TryHit` loop calls it with `elapsedS = step*dt`. B67 adds optional DLZ grid key `evasion_induced_drag_bleed_mps2_per_g2` (default 0.0 m/s^2 per squared lateral g; finite `>= 0`), effective excess induced-drag deceleration during that turn: achieved lateral acceleration `a_lat = speed * abs(deltaH) / dt`, excess drag deceleration `a_bleed = evasion_induced_drag_bleed_mps2_per_g2 * (a_lat / 9.80665)^2`, and explicit per-tick speed update `speed_next = max(0, speed - a_bleed*dt)` via `DlzBaker.ComputeEvaderNextSpeedMps` (returns speed unchanged when coefficient <= 0, deltaH == 0, speed <= 0 or dt <= 0; otherwise subtracts and clamps at zero if the decrement reaches or crosses zero). The evading loop uses current `speed` for `vel`, `turnRateMax = speed > 1 ? evasion_accel_g*9.80665/speed : 0` (so lateral acceleration stays capped at `evasion_accel_g` g), `nextVel = speed_next*(cos nextHeading, sin nextHeading)`, cue `accel = (nextVel - vel)/dt`, midpoint propagation `tEnd = tStart + 0.5*(vel+nextVel)*dt`, and advances heading and speed; with zero coefficient speed never changes so legacy arithmetic and RNe are bit-identical. There is no bleed while deltaH == 0 (reaction delay, straight/cold flight, completed turn or speed <= 1 m/s guard); at sustained full command deceleration is coefficient * evasion_accel_g^2. Otherwise, because the turn-rate guard is zero at speed <= 1 m/s, a step from above 1 m/s that lands in (0, 1] leaves a residual speed with deltaH == 0 on following ticks, so turning and further bleed stop and the evader coasts straight at that residual speed. There is no stall/altitude loss/dive/energy recovery. Non-evading `RunShot`, `RMax`/`RMin`, existing guidance/lethality/EVA models, RNG draw order/counts, pack layout and all other DLZ fields are unchanged (changed evader kinematics still feed the existing cue/guidance/lethality inputs). This models a deterministic pre-turn reaction delay and a deterministic 2D level-manoeuvre excess-drag slowdown only (no variable/random reaction-time distribution, drag polar/thrust/density/Mach dependence, stall, altitude loss, diving/3D evasion, energy recovery or additional turn-rate limits); negative/non-finite values of either evader key fail `InvalidDataException`. Details `Docs/design/R3C_DLZ_CONSTRAINTS.md`. **Audit #29 is Closed (v1-complete)** under the scoped decision in `Docs/Reports/PHASE_3E_B1_B77_EVALUATION.md`, not a claim of full causal-flyout fidelity. The 41 synthetic error-injection parameters from B47–B65 and B68–B77 have been removed from `TerminalLethality.RunShot`, `DlzGridConfig`, strict YAML parsing, tests and active docs. `RunShot` again accepts only its original arguments plus `failureReplayStream` and the kept B44–B46 optional `trackLatencyS`, `seekerAcquisitionRangeM`, `seekerLockTimeS`; `DlzGridConfig` has 12 core + 7 optional properties (the five B43–B46 keys plus the two B66–B67 evader keys), and the removed YAML keys fail strict parsing as unknown. Scope not modeled in v1: seeker acquisition probability/track quality/direction-dependent angle error, physical track loss/reacquisition, propagated INS error, battery-dependent guidance, and 3D/drag-polar/thrust-limited evasion. Details `Docs/design/R3C_DLZ_CONSTRAINTS.md`. Directional frag-cone lethality models an annular/radial blast-frag belt with constant explosive fragment ejection speed `TerminalLethality.DefaultFragEjectionVelocityMps = 1800.0 m/s` relative to the weapon (R1-C3; see `Docs/design/R1C3_FRAGMENT_MODEL.md`). CPA relative velocity is computed from the linear segment slopes `v_rel = (weaponEnd-weaponStart)/dt - (targetEnd-targetStart)/dt`; the legacy `closingSpeedMps` argument is validated but used only as a fallback when both segment slopes are degenerate. The belt is centered at `pi/2 - atan2(dot(v_rel, weaponForward), V_frag)` from weapon forward (dynamic forward tilt with relative closure; `0 < frag_cone_half_angle_rad <= pi/2`), and a non-direct proximity hit requires `|angle(forward, targetDirectionAtCpa) - beltAxisAngle| <= frag_cone_half_angle_rad`; direct skin impacts `miss_distance_m <= target_radius_m` always yield `coneFactor = 1.0`. Inverse-square range uses `r_eff = max(miss_distance_m, 0.25 m)` and `area_at_range = max(4 * pi * sin(frag_cone_half_angle_rad) * r_eff^2, 1e-3 m^2)` so a `0.0 m` direct hit cannot divide by zero. Mean-square fragment speed relative to the target over the symmetric annulus is `|v_rel|^2 + V_frag^2`, so deposited energy is `0.5 * frag_density * target_area * (|v_rel|^2 + V_frag^2)` (no artificial speed floor), mapping to discrete non-deforming `SubsystemKills` (`AirframeDestroyed`, `EngineFailed`, `RadarOffline`, `EwOffline`, `PilotIncapacitated`). `TerminalLethality.RunShot` and `EvaluateShotAndDumpOnFailure` write a `SKYDWELL_REPLAY_V1` `.replay` payload to a caller-supplied `Stream` for the exact closest-approach failing segment outside `SimWorld.AdvanceSteps` (keeping `TerminalLethality` free of filesystem I/O), encoding `rngStateHash` as `BinaryPrimitives.ReadUInt64BigEndian` of the SHA-256 digest of the 16-byte little-endian lethality RNG state `(State0, State1)` and `eventCount = 0` (typed `CausalEvent` emission belongs to multi-body `SimWorld.ResolveFuzesAndLethality` when entity pools are wired).

The `SKYDWELL_REPLAY_V1` binary layout (little-endian, `BinaryWriter` 7-bit-encoded-length UTF-8 `reason` string) is: 18-byte ASCII magic `"SKYDWELL_REPLAY_V1"`, `configSetHash` (`u64`), `tick` (`u64`), `dt` (`f64`), `rngStateHash` (`u64`), 6 `WarheadParameters` (`f64`: `ArmingDelayS`, `ProximityRadiusM`, `FragConeHalfAngleRad`, `FragMassKg`, `LethalEnergyThresholdJ`, `TargetRadiusM`), `Armed` (`u8`), `Detonated` (`u8`), `MissDistanceM` (`f64`), `FlightTimeS` (`f64`), `DepositedEnergyJ` (`f64`), `Kills` (`u32`), `weaponBefore` (`OrdnanceState`: 14 `f64`), `weaponAfter` (`OrdnanceState`: 14 `f64`), `targetStartM` (3 `f64`), `targetEndM` (3 `f64`), `eventCount` (`u32`), `eventCount` `CausalEvent` records (`Tick` `u64`, `Code` `u16`, `Reason` `u16`, `Subject` `u64`, `Target` `u64`), and `reason` (`BinaryWriter.Write(string)`).

## Phase 2J offline DLZ table

Production role ID `6` (`dlz`), section `1`, payload schema `1` encodes a 5D Dynamic Launch Zone lookup table (little-endian): five `u32` axis counts (`>= 2` each) followed by the strictly increasing `f64` axis arrays for `launch_altitudes_m`, `launch_machs`, `target_altitudes_m`, `target_machs`, and `target_aspects_rad` (`[0, pi]`, where `0` is hot/head-on, `pi/2` is beam, and `pi` is cold/tail-chase), and then the flattened row-major grid of `(r_min_m, r_ne_m, r_max_m)` (`f64`, `0 <= r_min_m <= r_ne_m <= r_max_m`). `SimCli bake-dlz` launches the missile level along `+X` (`Quatd(0, 0, 0, 1)`) at `(0, 0, launch_altitude_m)` and sweeps each grid cell using `OrdnanceDynamics` + `TerminalLethality.RunShot` binary-search flyouts for non-maneuvering `r_max_m`/`r_min_m` and constant-speed cold-turning flyouts (`TerminalLethality.Evaluate`) for `r_ne_m` into pre-indexed slots so parallel baking is bit-identical. `SimCore` evaluates `DlzTable.Evaluate` via edge-clamped 5D multilinear interpolation with zero allocations.

## Phase 3A RF bus, math, and culling funnel

Phase 3 RF & EW kernels are pure, zero-allocation span-based modules decoupled from single-body `SimWorld` ahead of multi-body SoA integration. All Phase 3 RF contract types live in `SimCore.Contracts`.

```csharp
namespace SimCore.Contracts;

[Flags] public enum RfBand : ushort { None = 0, Vhf = 1 << 0, Uhf = 1 << 1, L = 1 << 2, S = 1 << 3, C = 1 << 4, X = 1 << 5, Ku = 1 << 6, K = 1 << 7, Ka = 1 << 8, W = 1 << 9 }
public enum RfCoherenceMode : byte { NonCoherent = 0, CoherentPulseDoppler = 1 }
public enum RfPrfRegime : byte { Lprf = 0, Mprf = 1, Hprf = 2, Cw = 3 }
public enum RfAngleTrackerKind : byte { ConicalScan = 0, Monopulse = 1 }
public enum RfSteeringKind : byte { Msa = 0, Esa = 1 }
public enum RfPolarization : byte { Horizontal = 0, Vertical = 1, Circular = 2 }
[Flags] public enum RfEccmCapabilities : uint { None = 0, SidelobeBlanking = 1 << 0, SidelobeCancellation = 1 << 1, LeadingEdge = 1 << 2, RangeDopplerConsistency = 1 << 3, PhaseAnomaly = 1 << 4, FrequencyAgility = 1 << 5, LpiWaveform = 1 << 6, PriJitter = 1 << 7, HomeOnJam = 1 << 8, NctrHighRangeResolution = 1 << 9, NctrJetEngineModulation = 1 << 10 }
public enum RfReceiverRole : byte { OneWayIntercept = 0, TwoWayRadar = 1 }
public enum RfWaveformKind : byte { NonCoherentPulse = 0, ContinuousWave = 1, PulseDopplerLprf = 2, PulseDopplerMprf = 3, PulseDopplerHprf = 4, LpiAgile = 5, NoiseJammer = 6, DrfmRepeater = 7, ReservedSar = 8, ReservedGmti = 9, PassiveReturn = 10 }

public readonly struct RfAntennaPattern { public double MainlobeGainLin { get; init; } public double HalfBeamwidthRad { get; init; } public double SidelobeGainLin { get; init; } }
public readonly struct RcsProfile { public double NoseRcsM2 { get; init; } public double BeamRcsM2 { get; init; } public double TailRcsM2 { get; init; } }

public readonly struct RfEmission
{
    public EntityHandle Emitter { get; init; }
    public RfBand Band { get; init; }
    public RfWaveformKind WaveformKind { get; init; }
    public RfCoherenceMode Coherence { get; init; }
    public RfPrfRegime PrfRegime { get; init; }
    public RfAngleTrackerKind AngleTracker { get; init; }
    public RfSteeringKind Steering { get; init; }
    public RfPolarization Polarization { get; init; }
    public RfEccmCapabilities EccmFlags { get; init; }
    public Vec3d PositionM { get; init; }
    public Vec3d VelocityMps { get; init; }
    public Vec3d BeamDirection { get; init; }
    public double CenterFrequencyHz { get; init; }
    public double BandwidthHz { get; init; }
    public double PrfHz { get; init; }
    public double PulseWidthS { get; init; }
    public double DwellS { get; init; }
    public double DutyCycleLin { get; init; }
    public ushort HopSetSize { get; init; }
    public double PeakPowerW { get; init; }
    public RfAntennaPattern Antenna { get; init; }
    public double SystemLossLin { get; init; }
    public double ErpW => (PeakPowerW * Antenna.MainlobeGainLin) / SystemLossLin;
    public RfDeceptionParams Deception { get; init; }
}

public readonly struct PulseDescriptorWord
{
    public RfBand Band { get; init; }
    public double CenterFrequencyHz { get; init; }
    public double BandwidthHz { get; init; }
    public double PriS { get; init; }
    public double PulseWidthS { get; init; }
    public double ReceivedPowerW { get; init; }
    public double ArrivalTimeS { get; init; }
    public double AzimuthRad { get; init; }
    public double ElevationRad { get; init; }
    public MeasurementMask Mask { get; init; }
}

public readonly struct RfReceiverSpec
{
    public RfReceiverRole Role { get; init; }
    public RfBand Passband { get; init; }
    public RfCoherenceMode Coherence { get; init; }
    public RfAngleTrackerKind AngleTracker { get; init; }
    public RfSteeringKind Steering { get; init; }
    public RfPolarization Polarization { get; init; }
    public RfEccmCapabilities EccmFlags { get; init; }
    public double CenterFrequencyHz { get; init; }
    public double BandwidthHz { get; init; }
    public double NoiseFigureLin { get; init; }
    public double MinDetectableSignalW { get; init; }
    public double SystemLossLin { get; init; }
    public RfAntennaPattern Antenna { get; init; }
}

public readonly struct RfTargetDescriptor
{
    public EntityHandle Target { get; init; }
    public Vec3d PositionM { get; init; }
    public Vec3d VelocityMps { get; init; }
    public Quatd BodyToWorld { get; init; }
    public RcsProfile Rcs { get; init; }
    public double PhysicalLengthM { get; init; }
    public byte SwerlingCase { get; init; }
    public RfTargetPropulsionKind PropulsionKind { get; init; } // physical target class for gated NCTR; default Unknown
    public double InCellChaffRcsM2 { get; init; } // per-target same-cell chaff RCS: dipole-resonance-weighted and coherent-Doppler-decorrelated
}
```

```csharp
namespace SimCore;

public readonly struct RfCullStats
{
    public int TotalInput { get; init; }
    public int CulledByBand { get; init; }
    public int CulledByRole { get; init; }
    public int CulledByRangeHorizonMds { get; init; }
    public int CulledByAperture { get; init; }
    public int CulledByTerrainLos { get; init; }
    public int Survived { get; init; }
}

public static class RfCulling
{
    public static int FilterEmissions(
        ReadOnlySpan<RfEmission> emissions,
        in RfReceiverSpec receiver,
        Vec3d receiverPosM,
        Vec3d receiverBoresight,
    ITerrainService terrain,
    Span<int> survivingIndices,
    out RfCullStats stats,
        double originAltitudeM = 0.0,
        ReadOnlySpan<ChaffCloudDescriptor> chaffClouds = default);

    public static int FilterTargets(
        ReadOnlySpan<RfTargetDescriptor> targets,
        in RfEmission radarTx,
        in RfReceiverSpec radarRx,
        Vec3d radarPosM,
        Vec3d radarBoresight,
        ITerrainService terrain,
        Span<int> survivingIndices,
        out RfCullStats stats,
        double originAltitudeM = 0.0,
        ReadOnlySpan<ChaffCloudDescriptor> chaffClouds = default);

    /// <summary>Frozen off-boresight taper gain: full-sphere main; directional max(sidelobe floor, main * 2^-(theta/half)^2).</summary>
    public static double EvaluateAntennaGainLin(in RfAntennaPattern antenna, double cosAngle);
    /// <summary>Emitter Tx gain toward receiver using EvaluateAntennaGainLin; invalid/missing aim uses the sidelobe floor.</summary>
    public static double ComputeEmitterGainTowardReceiver(in RfEmission emission, Vec3d receiverPosM);
    /// <summary>Receiver Rx gain toward emitter using EvaluateAntennaGainLin; invalid/missing boresight uses the sidelobe floor.</summary>
    public static double ComputeReceiverGainTowardEmitter(
        in RfReceiverSpec receiver,
        Vec3d receiverBoresightWorld,
        Vec3d emitterPosM,
        Vec3d receiverPosM);
}
```

`RfMath` implements pure, finite-validated equations anchored to NAWCWD TP 8347 and ITU-R P.676 / P.834:
- **4/3-Earth RF horizon:** $R_{\text{LOS}} = \sqrt{2 R_e \max(0, h_1)} + \sqrt{2 R_e \max(0, h_2)}$ with $R_e = 8\,495\,000\text{ m}$ matching `PlanarTerrainService` (`ComputeRadioHorizonM`; negative heights clamp to `0 m` MSL).
- **Atmospheric attenuation (ITU-R P.676):** lightweight tabulated specific attenuation $\gamma(f, h)$ in dB/km (`ComputeSpecificAttenuationDbPerKm`) and linear path loss $L_{\text{atm}} = 10^{0.1 \cdot \min(300,\; \text{legs} \cdot \gamma(f, h) \cdot R_{\text{km}})}$ (`ComputeAtmosphericLossLin`, capped at `300 dB` to prevent IEEE-754 overflow).
- **Link budgets:** 1-way ($R^{-2}$), 2-way monostatic ($R^{-4}$), and bistatic ($R_{\text{tx}}^2 R_{\text{rx}}^2$) received power (`ComputeOneWayReceivedPowerW`, `ComputeTwoWayReceivedPowerW`, `ComputeBistaticReceivedPowerW`), plus path-gain helpers `ComputeOneWayPathGainLin` and `ComputePathLossLin`.
- **RCS aspect & band model (`QueryRcsM2`):** requires finite non-zero `txDirLocal`/`rxDirLocal`, blends `NoseRcsM2` / `BeamRcsM2` / `TailRcsM2` by bisector cos-aspect, and scales by `BandResonanceMultiplier` (`Vhf|Uhf = 1.35`, `L|S = 1.10`, `Ka|W = 0.85`, other = `1.0`).
- **Noise, jamming & ambiguities:** thermal noise floor $N_0 = k_B T_0 F_n B_n$ (`k_B = 1.380649e-23`, `T_0 = 290 K`), self-screening and stand-off $J/S$, burn-through range $R_{\text{BT}}$, and unambiguous range/velocity $R_{\text{unamb}} = c / (2 \cdot \text{PRF})$, $v_{\text{unamb}} = \lambda \cdot \text{PRF} / 2$.

`RfCulling` validates all receiver, transmitter, emission, and target inputs unconditionally before culling (so malformed entries are rejected regardless of band/horizon order), requires `0 <= SidelobeGainLin <= MainlobeGainLin` (absolute linear gain), and runs the canonical 5-step cheapest-first culling funnel (`1. Band bitmask & [f - B/2, f + B/2] frequency overlap -> 2. Free-space range / 4/3-Earth horizon / atmospheric loss / MDS -> 3. Directional off-boresight taper over the absolute sidelobe floor -> 4. Terrain LOS raycast -> 5. Stage 3 DSP`) with zero managed allocations. Step 2 first evaluates a conservative `L_atm = 1` free-space upper bound (system losses retained); because `L_atm >= 1`, pairs rejected by this bound can never pass the exact MDS check. `SimWorld` validates the shared `RfEmission` bus once per tick, uses an internal prevalidated path that carries computed per-survivor receive power and target RCS/path-loss values into `FrontEndReceiver`, and keeps the public `FilterEmissions`/`FilterTargets` validation and standalone `EvaluateRwrEsm`/`EvaluateRadarTargets` behavior unchanged:
- `RfCulling.FilterEmissions` evaluates 1-way $R^{-2}$ RF bus emissions (`OneWayIntercept` RWR/ESM receives all matching waveforms; `TwoWayRadar` receives `NoiseJammer`, `DrfmRepeater`, and `PassiveReturn` chaff/decoy returns, culling active radar waveforms as `CulledByRole`) using the emitter's actual transmit gain toward the receiver (`RfCulling.ComputeEmitterGainTowardReceiver`: mainlobe only inside the emitter half-beam aimed at the receiver, full-sphere patterns always main, missing/off-axis aiming sidelobe), `PeakPowerW * emitterGain / SystemLossLin` and `L_atm`, preserving off-boresight stand-off jammers and wide-angle RWR/ESM receivers via `SidelobeGainLin`. **One-way emitter beam pattern (R2-D-3, part of #12/#24 verification; details `Docs/design/R2D3_ONE_WAY_EMITTER_PATTERN.md`):** `EvaluateRwrEsm` direct power and the prevalidated RWR pipeline both use this actual emitter pattern toward the RWR, so mainlobe-to-mainlobe strength requires the emitter beam aimed at the receiver and off-axis radars are attenuated by `SidelobeGainLin/MainlobeGainLin` (e.g. 20-40 dB); the two-way noise-jammer power path shares the same helper. **Receiver beam pattern (R2-D-4, part of #12/#24 verification; details `Docs/design/R2D4_RWR_RECEIVER_PATTERN.md`):** `RfCulling.ComputeReceiverGainTowardEmitter(in receiver, receiverBoresightWorld, emitterPosM, receiverPosM)` returns full-sphere mainlobe gain for isotropic patterns, otherwise mainlobe gain only when the unit receiver→emitter direction lies inside the cone about the normalized receiver boresight and absolute sidelobe gain elsewhere. Public `EvaluateRwrEsm` gains a `rwrBoresightWorld` overload (legacy overload uses local +X; reference full-sphere assets are orientation-independent); internal `EvaluateRwrEsmPrevalidated` takes boresight and `SimWorld.Rf` passes mount/attitude-derived `rwrBoresight`/`ewBoresight` to culling and kernel. `RfCulling.FilterEmissionsCore` uses the actual receiver pattern power for its final MDS/aperture decision and writes actual power (not the mainlobe upper bound) into the prevalidated cache; directional off-axis MDS culls count under `CulledByAperture`. These R2-D-3/R2-D-4 slices were partial at B20/B21; explicit elevation cones/azimuth-only, noisy IFM/PDW measurement quality and identity-free EW latching were completed by B22–B24 (audit #12 fully verified at B23; #24 candidate pending B24 approval).

**RWR elevation coverage and azimuth-only receivers (R2-D-5; details `Docs/design/R2D5_RWR_ELEVATION_COVERAGE.md`):** `RwrCoverage(MinElevationRad, MaxElevationRad, HasElevationMeasurement)` is receiver-local elevation limits (`-pi/2 <= min < max <= pi/2`) plus a 4-quadrant azimuth-only flag; `RwrCoverage.FullSphere` is the default for legacy assets. `RwrDefinition` carries `Coverage`; optional RWR YAML mapping `elevation_coverage` (`min_elevation_rad`, `max_elevation_rad`, optional `has_elevation_measurement` default true) bakes to optional role-local binary section id 9 (flags=0, version 1, 17 bytes: two `f64` + one `u8`), omitted for legacy assets so their packs remain byte-identical. Public `EvaluateRwrEsm` gains a full overload taking `rwrUpWorld` and `in RwrCoverage`; internal prevalidated overload takes optional coverage/up. For each candidate the receiver-local elevation is `asin(dot(unit receiver→emitter, unit up))`; when `HasElevationMeasurement=true`, arrivals outside `[MinElevationRad, MaxElevationRad]` are rejected before power/LPI/cache detection (dorsal/ventral blind cones and rolled attitude follow from receiver mount up vector). When `HasElevationMeasurement=false` (azimuth-only), cone limits are skipped and detections report `Mask=Azimuth` only with `ElRad=0`. `SimWorld.Rf` passes mount/attitude-derived `rwrUp` and `rwrDef.Coverage`; EW pods use `FullSphere`/`ewUp`. Shipped reference RWR/EW assets omit the mapping (full-sphere) so config hash/Pk digest unchanged. These R2-D-3..D-5 slices were partial at B20–B22; noisy IFM/PDW measurement quality and identity-free EW latching were completed by B23–B24.

**RWR/ESM IFM/PDW measurement quality (R2-D-6, part of #24 verification; details `Docs/design/R2D6_RWR_MEASUREMENT_QUALITY.md`):** `RwrMeasurementQuality(FrequencySigmaHz, BandwidthRelativeSigma, PriRelativeSigma)` carries finite non-negative Gaussian IFM/PDW sigmas; `Ideal`/`default` is all zeros. `RwrDefinition.Quality` defaults to ideal. Optional RWR YAML mapping `measurement_quality` (`frequency_sigma_hz`, `bandwidth_relative_sigma`, `pri_relative_sigma`) bakes to optional role-local binary section id 10 for `Rwr` (flags=0, version 1, 24 bytes: three LE `f64`), omitted for legacy assets so their packs remain byte-identical; invalid values are wrapped as `InvalidDataException`. `SimDef` parses id9/id10 independently into `Coverage`/`Quality`. The full public `EvaluateRwrEsm` overload takes `in RwrMeasurementQuality`; B22's coverage overload delegates with `Ideal`, and internal prevalidated evaluation takes optional `quality`. For non-ideal quality, after detection noise/LPI dilution, each detection reports seeded Gaussian errors in fixed order: frequency `+N(0,FrequencySigmaHz)`, bandwidth `max(1, e.BandwidthHz*(1+N(0,BandwidthRelativeSigma)))`, PRF `max(1, e.PrfHz*(1+N(0,PriRelativeSigma)))` for positive PRF (CW remains 0); draws occur only for non-zero sigmas, so ideal quality reports exact emission truth and consumes no extra RNG draws. Band/Mode remain emission-derived; RWR `Source`/`Target` handles remain world telemetry only, and EW intercept detections are masked to default before `EwJammerKernel.Step` (B24). The same optional mapping/section id 10 is accepted for `role: ew_pod`, mapping to `EwPodDefinition.Quality` (legacy ideal). RWR and EW pod are independent one-way receivers: `SimWorld.Rf` passes `rwrDef.Quality` to RWR intercepts (noisy RWR detections/events) and `ewDef.Quality` to the EW pod's own intercept kernel; `EwJammerKernel.Step` latches the measured centre/bandwidth from those EW detections and `TryBuildEmission` re-emits them. Thus authoring `measurement_quality` on the EW pod asset produces measured noisy latched centre/bandwidth and re-emission, while authoring it only on the RWR asset affects RWR detections/events, not the separate EW pod receiver. Sigma validation bounds: frequency sigma <=1 THz and relative sigmas <1; measured frequency/bandwidth/PRF are clamped positive (`>=1`) with defensive fallback to emission truth for non-finite values. Identity-free EW latching and `LatchedEmitter` removal are implemented in R2-D-7/B24 below (schema 16 since B37; schema 15 at B34, schema 14 at B24).

**Identity-free EW threat-cell latching (R2-D-7, audit #24; details `Docs/design/R2D7_IDENTITY_FREE_EW_LATCHING.md`):** `LatchedEmitter` is removed from `EwJammerState`; multibody snapshot/hash schema was moved `13 -> 14` in B24 because the serialized/hashed EW state layout no longer includes an emitter handle (schema `16` from B37 own-ship sensor error state, `17` with the pooled track arena, and current `18` with radar mode profiles; schema `15` at B34, schema `14` at B24). `EwJammerKernel.Step` selects the highest-SINR detection whose measured band/frequency overlaps the pod's receiver passband (no bearing-cell comparison or tolerance, so another emitter in the beam can replace the latched threat); `LatchThreat`/`UpdateThreatDirection` read only measured `Band`, `CenterFrequencyHz`, `BandwidthHz`, measured `AzRad`/`ElRad` and store measured RF plus measured azimuth/elevation direction, with no handle comparison or storage. `SimWorld.Rf` EW-pod branch and `SimCli.PkEngagement` mask `Source=default, Target=default` on intercepts before `EwJammerKernel.Step`, so production EW paths feed identity-free measured detections; `TryBuildEmission` aims at measured latched bearing and emits latched measured centre/bandwidth. RWR `RwrDetected` causal events and public `RfDetection.Source` keep emitter handles as world telemetry only (they never feed EW latch); per-entity telemetry/sensor identity separation (`#12-track`) remains a separate R2-X enabler, and era-calibrated named quality profiles beyond authored `RwrMeasurementQuality` sigmas are not added.
**ARH active-seeker INS-cued acquisition basket (R3-X / audit #8 Closed v1-complete; details `Docs/design/R3X_ARH_ACQUISITION_BASKET.md`):** `SeekerAcquisitionBasket(CuePositionM, CueVelocityMps, MaxRangeM, MaxAngleRad, CueTimeS)` is a public value record; the cue propagates linearly `CuePositionM + CueVelocityMps*(queryTimeS-CueTimeS)`. `TrackerAndFusion.SelectBasketTrack(tracks, queryTimeS, sensorPosM, in basket, in config)` returns the `TrackId` of the Firm or Coasting track with the smallest angle between sensor-to-track and sensor-to-propagated-cue LOS, requiring slant range `<= MaxRangeM` and angle `<= MaxAngleRad` (`1e-12` rad tolerance, lowest index wins ties); Tentative/Dropped excluded, Coasting uses the same extrapolation/drop checks; zero when none qualifies; invalid geometry/non-positive bounds/query before cue throw `ArgumentOutOfRangeException`. `SimWorld.SetOrdnanceActiveSeekerBasket(handle, cuePos, cueVel, maxRangeM, maxAngleRad)` validates a live guided ordnance with onboard radar (passive SARH rejected with `InvalidOperationException`, missing onboard radar with `ArgumentException`), timestamps the cue at `Tick*Dt` and stores it; non-finite cue position/velocity or invalid range/angle report the corresponding parameter name; `ClearOrdnanceActiveSeekerBasket(handle)` clears it; `SetOrdnanceActiveSeeker(...)` always clears any basket. In `SimWorld.Rf` barrier 5 an active seeker with no explicit `seekerTrackId`/designated id and an installed basket selects with the onboard radar actual sensor pose and `TrackerConfig`; zero leaves the ordnance track invalid (no first-Firm fallback). Without a basket the legacy designated/first-Firm fallback is unchanged. Six per-slot basket arrays are allocated/cloned/copied/cleared and hashed (valid always, geometry when valid); `MultiBodySchemaVersion` moved `14 -> 15` (SARH snapshot assertion updated `14 -> 15`). Audit #8 is Closed (v1-complete) per `Docs/Reports/PHASE_3E_B1_B77_EVALUATION.md`: the optional acquisition-basket path and B35 hardening satisfy the accepted v1 capability. ARH still uses the onboard radar's full TrackSlot/IMM tracks rather than a dedicated lightweight active-seeker tracker, has no authored/automatic INS cue or INS error model, and adds no multi-target cue ambiguity beyond nearest-angle selection (Coasting tracks are eligible since B35); those are explicitly deferred post-v1 refinements, not implemented by this closure.
**Own-ship sensor error injection hook (R3-D/E / audit #13 partial; details `Docs/design/R3DE_SENSOR_ERROR_INJECTION.md`):** `OwnShipSensorError(Vec3d PositionErrorM, Vec3d VelocityErrorMps, Vec3d AttitudeErrorRad)` public value record; `None`/default exact; `Validate()`/`ValidateComponents(positionErrorM, velocityErrorMps, attitudeErrorRad)` require finite all components and report the offending lower-camel parameter name; `AttitudeErrorQuaternion(Vec3d rotationVectorRad)` identity for zero else axis-angle world-frame quaternion with overflow-safe magnitude, rejecting non-finite magnitude or above `1e6` rad (never NaN for extreme finite vectors); `Apply(in error, ref sensorPosM, ref sensorVelMps, ref sensorToWorld)` adds position/velocity offsets and composes attitude error onto sensor orientation. `SimWorld.SetOwnShipSensorError(owner, positionErrorM, velocityErrorMps, attitudeErrorRad)` requires live entity else `ArgumentException`, validates with `ValidateComponents` (rejecting non-finite components with the correct parameter name and extreme attitude vectors), stores per-slot vectors; `ClearOwnShipSensorError(owner)` resets to zero. Applied after `ComputeSensorPose`: radar barrier1 transmit corrected position/velocity/attitude feed `ApertureScheduler`/`WaveformEmitter`/emitted `RfEmission`; radar barrier4 corrected position, velocity and attitude feed culling/target evaluation/scan angle/CCM/TrackerAndFusion.Step; RWR and EW-pod receive branches corrected position and attitude (boresight/up from corrected orientation; own velocity unused); EW-pod emit branch corrected position and platform velocity (orientation is not consumed by the emission build); active ARH acquisition-basket selection in barrier5 corrected onboard-radar sensor pose; passive SARH `UpdateSarhOrdnance` corrected seeker position/velocity/orientation feed the bistatic chaff cell (`ChaffBistaticCellSpec.ReceiverPosM/ReceiverVelMps = corrected seeker pose`) and `EvaluateSarhSeeker`. Default zero errors leave legacy bit-identical. Three per-slot error vectors allocated/cleared/copied and written unconditionally in `WriteRfHash`; `MultiBodySchemaVersion` moved `15 -> 16` (SARH and active-seeker snapshot assertions updated `15 -> 16`). Audit #13 remains Partial: runtime constant per-platform world-frame errors only; authored/time-varying INS bias drift/random walk/clock offset, per-mount error budgets and navigation-suite/handoff cue error models remain open.

**Gated NCTR (R2-D-8, audit #10; details `Docs/design/R2D8_GATED_NCTR.md`):** `RfEccmCapabilities` adds explicit `NctrHighRangeResolution = 1 << 9` and `NctrJetEngineModulation = 1 << 10` bits (YAML `eccm_flags`: `nctr_hrr`/`nctr_high_range_resolution`, `nctr_jem`/`nctr_jet_engine_modulation`; valid mask `0x7FF`). `RfTargetDescriptor.PropulsionKind` (`RfTargetPropulsionKind { Unknown=0, PistonPropeller=1, Jet=2, Missile=3, Chaff=4, None=5 }`, default Unknown) classifies physical targets; validation rejects undefined enum values. In `EvaluateRadarTargets`, after a successful detection draw, NCTR is reported only when `snrLin >= 10`, `rxEffective.Coherence == CoherentPulseDoppler`, and target class is `Jet` or `PistonPropeller`: `HighRangeResolution` requires `NctrHighRangeResolution` capability and `effBwHz >= 100e6`; otherwise `JetEngineModulation` requires `NctrJetEngineModulation` capability, target `Jet`, and `|tgtToRadarLocal.X| >= 0.7`. Missiles/chaff/None/Unknown never get JEM; non-aircraft classes never get HRR; non-coherent receivers get neither. World target pool maps airframes from authored `AirframeDefinition.PropulsionKind` (optional airframe YAML `propulsion_kind` -> optional section id 11 flags=0 version=1 one byte, absent default Unknown/legacy byte-identical), ordnance to Missile, ballistic to None, resolved chaff to Chaff; Pk target is Jet. Reference assets omit the new flags/propulsion kind, so config hash/Pk digest are unchanged; track fusion refresh of non-None `TrackSlot.Nctr` is unchanged.

**EW pod angular FOR, look-through, hold timeout, and separate Tx antenna (R3-D/E EW limits, audit #15; details `Docs/design/R3DE_EW_POD_LIMITS.md`):** `EwPodLimits(FieldOfViewHalfAngleRad, ReceiveWhileTransmitting, HoldTimeoutS, TxAntenna)` is validated (`FieldOfViewHalfAngleRad` finite in `(0, pi]`, `HoldTimeoutS` finite non-negative, `TxAntenna` valid pattern) and carried by `EwPodDefinition.Limits` defaulting to `EwPodLimits.Legacy(receiver)` = `(pi, true, 0.5, receiver.Antenna)`. Optional `role: ew_pod` YAML mapping `pod_limits` (`field_of_view_half_angle_rad`, `receive_while_transmitting`, `hold_timeout_s`, optional `tx_antenna` pattern; each defaults to legacy) bakes to optional role-local section id 12 for `EwPod` (flags=0, version=1, 41 bytes: two `f64`, one `u8` strict 0/1, three `f64`); absent mapping is byte-identical legacy. `EwJammerKernel.Step(..., Vec3d podBoresightWorld = default)` enforces the receive FOR when `FieldOfViewHalfAngleRad < pi`: it normalizes the pod boresight (throws `ArgumentOutOfRangeException` if missing/invalid) and skips intercepts whose measured `AzRad`/`ElRad` direction has `dot(dir, boresight) < cos(FOV)`. `SimWorld.Rf` passes the mount/attitude-derived `ewBoresight`; the Pk synthetic harness uses legacy full-sphere `PkEwPod` definitions. When `ReceiveWhileTransmitting=false`, `Capture`/`WalkOff` (the emitting phases) cannot receive—they behave as empty intercepts so the hold timer advances—while `Dump`/`Cooldown` remain receive-only. The `Capture`/`WalkOff` no-intercept drop checks use `state.TimeSinceInterceptS > limits.HoldTimeoutS` instead of hardcoded `0.5`. `TryBuildEmission` sets `RfEmission.Antenna = limits.TxAntenna` (default receiver antenna), so jammer transmit gain/beamwidth uses the separate Tx pattern while intercept reception uses `Receiver.Antenna`; emission steering still follows the measured latched threat direction. B33 extends per-asset stage authoring beyond radar: `RwrDefinition` and `EwPodDefinition` gain optional trailing `FrontEndConfig? frontEnd = null`, `FrontEnd` properties defaulting/validating to `FrontEndConfig.LegacyRadarDefault`; `SarhSeekerSpec` gains optional trailing `FrontEndConfig? frontEnd = null` after `floodIllumination` with `FrontEnd` property preserved by `WithCcm`/`WithFrontEnd`. Optional root `front_end` mapping on `role: rwr`/`ew_pod` and nested `seeker.front_end` on SARH ordnance accept the twelve front-end keys with legacy defaults for omitted fields; RWR/EW pods bake optional role-local section id 15 (flags=0, version=1, 74 bytes: eight LE f64, int32 CFAR half-cells, int32 non-coherent integrations, u8 bypass-coherent, u8 bypass-CFAR strict) and SARH ordnance bakes optional section id 16 (same 74-byte layout; requires seeker section 7). Absent mappings leave legacy packs byte-identical. `SimWorld.Rf` passes `rwrDef.FrontEnd`/`ewDef.FrontEnd` to RWR/EW-pod reception and `SimWorld.UpdateSarhOrdnance` passes `spec.FrontEnd` to `EvaluateSarhSeeker`; reference assets omit the mappings so config hash/Pk digest are unchanged. Audit #14 is Closed (v1-complete) per `Docs/Reports/PHASE_3E_B1_B77_EVALUATION.md`: per-asset stage configuration across radars, RWR, EW pods and SARH seekers is the accepted v1 capability, while era-tuned reference profiles and Pk synthetic calibration remain deferred later calibration work rather than a kernel defect. Details `Docs/design/R3DE_PER_RADAR_STAGE_CONFIG.md`.

**Per-radar front-end and CCM stage configuration (R3-D/E, audit #14 Closed v1-complete; details `Docs/design/R3DE_PER_RADAR_STAGE_CONFIG.md`):** `FrontEndConfig.LegacyRadarDefault` and `CcmConfig.LegacyRadarDefault` hold the previous world-radar defaults; `FrontEndConfig.ValidateConfig` and `CounterCountermeasureGate.ValidateConfig` are shared validators. `RadarDefinition` gains optional trailing constructor arguments `FrontEndConfig? frontEnd = null, CcmConfig? ccm = null` and immutable `FrontEnd`/`Ccm` properties defaulting to the legacy configs. Optional `role: radar` root mappings `front_end` (false_alarm_probability_pfa, cfar_reference_cells_half_n, non_coherent_integrations_n, mlc_notch_half_width_mps, blind_speed_half_width_mps, monopulse_slope_km, glint_factor, look_down_clutter_sigma0_lin, chaff_in_cell_rcs_m2, origin_altitude_m, bypass_coherent_filter, bypass_cfar_threshold) and `ccm` (same eight keys as seeker ccm) inherit legacy defaults for omitted fields, reject unknown keys/non-integer counts/invalid ranges as `InvalidDataException`, and bake together as optional role-local section id 14 for `Radar` (131 bytes, layout in `SLICE 3E-2` bullet above) only when at least one mapping is present. `SimWorld.Rf` reads `radar.FrontEnd`/`radar.Ccm` per radar and passes them to `FrontEndReceiver.EvaluateRadarTargetsPrevalidated` and `CounterCountermeasureGate.Evaluate` instead of the static legacy defaults. RWR/EW/SARH paths also default to `FrontEndConfig.LegacyRadarDefault` unless the optional B33 sections 15/16 are authored (see following paragraph); Pk synthetic calibration is unchanged, and reference radar/RWR/EW/SARH assets omit the mappings so config hash/Pk digest are unchanged. Audit #14 is Closed (v1-complete) per `Docs/Reports/PHASE_3E_B1_B77_EVALUATION.md`: the per-radar/per-asset stage configuration surfaces are complete for accepted v1 scope; era-tuned reference profiles and Pk synthetic calibration are deferred later calibration work, not remaining kernel gaps.
- `RfCulling.FilterTargets` evaluates 2-way $R^{-4}$ monostatic radar skin returns against `ReadOnlySpan<RfTargetDescriptor>` using `radarTx.PeakPowerW`, mainlobe upper bounds at both ends of the link, `L_atm^2`, and each target's aspect/band RCS via `RfMath.QueryRcsM2`. Step 2's mainlobe-only free-space/atmospheric upper bounds stay conservative because `G(theta) <= Gmain` everywhere; Step 3's outside-cone directional MDS cull uses `EvaluateAntennaGainLin(in radarRx.Antenna, dot)` (not the absolute sidelobe value, which the taper may exceed near the cone edge). Culling omits ESA scan loss, keeping it an upper bound on the receiver's gain. The prevalidated and public paths execute the same gain/attribution code.
- **Slice 3F-1 chaff span (both culling funnels):** the trailing optional `chaffClouds` span carries the tick's active `ChaffCloudDescriptor` values. When it is empty the funnels execute exactly the legacy arithmetic (no extra factors). When non-empty, `FilterTargets` folds the two-way chaff loss `L_chaff^2` into every target `totalLoss`, where `L_chaff = ChaffObscuration.ComputeChaffPathAttenuationLin(radarPosM, targetPos, centerFrequencyHz, chaffClouds, excludeCloud: target.Target)` is `exp(min(tau_max, sum_i alpha_i * resonance_i(f) * chord_i)) >= 1.0`; a resolved chaff scatterer's own cloud is excluded so it cannot attenuate its own return. `FilterEmissions` folds the one-way loss `L_chaff` into the emission `totalLoss`. Attenuation-induced MDS culls remain in `CulledByRangeHorizonMds`; public and prevalidated funnels stay identical.

**Frozen off-boresight antenna taper (realism cleanup Slice 2).** All TX and RX gain stages use `RfCulling.EvaluateAntennaGainLin(in RfAntennaPattern antenna, double cosAngle)`:

```text
if HalfBeamwidthRad >= pi - 1e-9:                  G = MainlobeGainLin
else:
    theta = acos(clamp(cosAngle, -1, 1))
    G(theta) = max(SidelobeGainLin, MainlobeGainLin * 2^(-(theta / HalfBeamwidthRad)^2))
```

The function is pure and zero-allocation. Its properties are: `G(0) == MainlobeGainLin` exactly; `G(HalfBeamwidthRad) == max(SidelobeGainLin, 0.5 * MainlobeGainLin)` (exact -3 dB when the floor is below half power); `G` is continuous and monotone non-increasing in `theta`; the taper underflows smoothly into the exact absolute `SidelobeGainLin` floor; `G` is always within `[SidelobeGainLin, MainlobeGainLin]`; full-sphere patterns (`HalfBeamwidthRad >= pi - 1e-9`, including `pi`) return the mainlobe gain identically for every direction. `ComputeEmitterGainTowardReceiver` and `ComputeReceiverGainTowardEmitter` evaluate this helper from the actual normalized boresight dot product; missing/non-finite/invalid aiming or boresight geometry cannot claim mainlobe gain and returns the sidelobe floor. Where earlier R2-D-3/R2-D-4 paragraphs describe a hard mainlobe cone followed by an absolute sidelobe step, this taper supersedes that gain law for power; mainlobe/sidelobe *bucket* classification for sidelobe blanking/cancellation and raw clutter-ratio scaling remain separate ECCM/statistical conventions.

Shared consumers: `RfCulling.FilterEmissions` and `ComputeEmitter/ReceiverGainToward*` (RWR/ESM and passive returns); `FrontEndReceiver.EvaluateRadarTargetsCore` applies the taper to both ends of every radar skin return and to the receive side of every in-band noise jammer (`* esaScanGainScale` for ESA scan loss, as before), while jammer transmit power uses `ComputeEmitterGainTowardReceiver` so a misaimed jammer tapers toward its sidelobe floor; `SarhSeekerKernel` applies it to illuminator-to-target TX, target-to-missile gimballed RX, illuminator-to-missile rear reference TX/RX, and both ends of jammer noise links. A jammer just outside the half-beamwidth remains in the sidelobe interference bucket but is no longer blanked to the absolute sidelobe gain: e.g. a 0.25 rad half-beamwidth pattern at 0.5 rad gives `80 * 2^-4 = 5.0` instead of 0.3. `FrontEndReceiver` and culling agree on the same tapered receive gain (culling conservatively omits ESA scan loss). Reference-config hash change and Pk digest changes are recorded in the task handoff; no tracker or guidance tolerance is altered by this slice.

## Phase 3B aperture scheduler and waveform emitter

```csharp
namespace SimCore.Contracts;

public enum RfRadarMode : byte { Rws = 0, Vs = 1, Tws = 2, Sam = 3, Stt = 4, Acm = 5, Ram = 6 }

public readonly struct ApertureConfig
{
    public RfSteeringKind Steering { get; init; }
    public RfAngleTrackerKind AngleTracker { get; init; }
    public RfAntennaPattern Antenna { get; init; }
    public double AzimuthHalfWidthRad { get; init; }
    public double ElevationHalfWidthRad { get; init; }
    public byte BarCount { get; init; }
    public double MechanicalSlewRateRadps { get; init; }
    public double DwellBudgetSPerSec { get; init; }
    public ushort TotalTrModules { get; init; }
    public double NominalDwellS { get; init; }
    public double RamDwellS { get; init; }
    public double SearchRateHz { get; init; }
    public double TrackRateHz { get; init; }
    public double TerminalSttRateHz { get; init; }
}

public readonly struct DwellRequest
{
    public EntityHandle Target { get; init; }
    public Vec3d TargetPosM { get; init; }
    public RfRadarMode RequestedMode { get; init; }
    public byte Priority { get; init; }
    public double DesiredRateHz { get; init; }
    public bool IsActiveTerminalSeeker { get; init; }
}

public readonly struct ScheduledDwell
{
    public EntityHandle Target { get; init; }
    public RfRadarMode Mode { get; init; }
    public Vec3d BeamDirectionWorld { get; init; }
    public double AzimuthLocalRad { get; init; }
    public double ElevationLocalRad { get; init; }
    public double DwellS { get; init; }
    public double AllocatedTrFraction { get; init; }
    public double EffectiveGainLin { get; init; }
    public uint ScheduleStep { get; init; }
    public double BeamwidthScale { get; init; }
}
```

`ApertureScheduler.Step` schedules MSA gimbaled bar rasters (finite `MechanicalSlewRateRadps`) and PESA/AESA priority dwell queues (finite `DwellBudgetSPerSec` and `TotalTrModules`) with zero allocations, honoring `5–10 Hz` search/TWS rates and `20–50+ Hz` dedicated STT / active terminal seeker (`t_go < 2 s`) dwells.

`ApertureState.SearchAccumS` has steering-specific semantics used for deterministic search-phase stagger: for `RfSteeringKind.Msa` it is the rolling search accumulator in seconds (`-1e-12 <= SearchAccumS <= 1 / Math.Max(0.1, SearchRateHz) + 1e-12`, advanced by `dt` and reduced by one search period on emission; the same 0.1 Hz floor clamps the MSA search period for lower configured rates); for `RfSteeringKind.Esa` it is a unitless search phase in `[0, 1)` used directly inside the search cadence check `Math.Floor((tPrev * searchHz) + SearchAccumS + 1e-12) < Math.Floor((tNext * searchHz) + SearchAccumS + 1e-12)` with `searchHz = Math.Max(0.1, SearchRateHz)`, leaving `SttAccumS` and explicit request cadence unchanged. `SimWorld` initializes the phase from the deterministic golden-ratio slot fraction `((slot * 0.6180339887498949) % 1.0)` (slot `0` remains phase `0`, preserving single-radar behavior) at entity spawn; `SetRadarCommand`, mode changes and power transitions do not reset it. `ApertureScheduler.Step` rejects non-finite or out-of-range `SearchAccumS`, and `SIM_INVARIANTS` checks the same bounds after ticks. `WaveformEmitter.Emit` / `EmitBatch` emits validated `RfEmission` descriptors across `NonCoherentPulse`, `ContinuousWave`, `PulseDopplerLprf`/`Mprf`/`Hprf`, `LpiAgile`, `NoiseJammer`, and `DrfmRepeater`. `WaveformEmitter.ComputeProcessingGainLin` returns 1 for non-coherent waveforms, `max(1, B * dwell)` for coherent CW and LPI-agile integration, and `max(1, B * pulseWidth) * max(1, PRF * dwell)` for coherent pulsed waveforms. Note: `AllocatedTrFraction` scales both `PeakPowerW` and `Antenna.MainlobeGainLin` (so AESA subarray ERP scales as $f^2$), and ESA off-boresight scan loss is applied in Stage 3 (`FrontEndReceiver`). **Active ECCM and sub-array beamwidth (R3-D/E-1, audit #38; details `Docs/design/R3DE1_AGILITY_JITTER_SUBARRAY.md`):** `ScheduledDwell` carries transient `ScheduleStep` and `BeamwidthScale`. `ApertureState.PrfScheduleStep` is the dwell-emission sequence counter: it advances by the number of dwells actually emitted on a `Step` (not on idle ticks), and simultaneous explicit ESA dwells receive consecutive indices `base+count`. `BeamwidthScale` is 1 for full aperture/MSA/background search; explicit partitioned ESA dwells set `BeamwidthScale=1/sqrt(trFraction)`. `WaveformEmitter.Emit` emits `Antenna.HalfBeamwidthRad = apertureHalfBeamwidth*scale` clamped to pi and transient `RfEmission.BeamwidthScale=scale`. FrequencyAgility is active only with the flag, `HopSetSize>1` and positive finite `BandwidthHz` (`WaveformEmitter.IsFrequencyAgilityActive(in WaveformConfig|RfEmission)`): `BandwidthHz` is the total hop span; spacing `B/HopSetSize`; emitted centre `f0+((step mod H)-((H-1)/2))*spacing`; instantaneous emission bandwidth `0.8*spacing`; validation rejects nonpositive lowest hop centre. PriJitter is active only with the flag, non-CW and positive finite `PrfHz` (`IsPriJitterActive`): emission PRF is staggered by emission sequence mod 8 offsets `[-8%,+3%,-2%,+6%,-5%,+2%,-7%,+8%]`, and validation rejects worst-case duty `PulseWidthS*PrfHz*1.08>1`; duty, coherent processing gain, LPRF blind-speed ambiguity and RWR/DRFM latches use the actual emitted PRF. `WaveformEmitter.ComputeEmittedProcessingGainLin(in waveform, in dwell)` returns processing gain for the emitted carrier bandwidth/PRF; the config-only `ComputeProcessingGainLin(in waveform, double dwellS)` remains the nominal helper. Flags absent leave centre/bandwidth/PRF/duty/beamwidth nominal. `FrontEndReceiver.ComputeEffectiveReceiver(in configuredReceiver, in radarTx)` is the shared effective-receiver transform: it retunes centre and instantaneous bandwidth to an actively agile transmitter's emitted channel, and for transient `BeamwidthScale>1` it widens the receive half-beam by `scale` while scaling both receive `MainlobeGainLin` and absolute `SidelobeGainLin` by `1/scale^2 = trFraction` (so a partitioned f dwell has two-way skin power scaling f^3); legacy scale 0/1 keeps configured receive gains/beam. `FrontEndReceiver` uses this effective receiver for target detection, thermal noise/range cell, jammer spectral overlap and deception frequency checks; `SimWorld.Rf` uses the same effective receiver for target and emission culling, chaff range/angle cells, CCM wavelength and tracker fallback centre frequency. A narrowband jammer latched to a previous hop is out of band, co-channel jamming still applies. Pulse-predictive RGPO scheduling is not modeled; DRFM walk-off remains time-based. Polarization mismatch loss remains deferred to Future per D3.

**Field-of-regard steering limits (R1-D5):** `ApertureConfig.AzimuthHalfWidthRad` and `ElevationHalfWidthRad` bound steering as well as scanning. MSA `Stt`/`Acm`/`Ram` and `Sam` requests whose target local angles satisfy `|targetAz| > AzimuthHalfWidthRad + 1e-12` or `|targetEl| > ElevationHalfWidthRad + 1e-12` are skipped before selection/slew: the scheduler never commands the dish toward an out-of-FOR target. If no in-FOR explicit request exists the radar continues its normal in-sector raster search (which moves only within ±AzimuthHalfWidthRad and bar elevation bounds). Between two in-FOR azimuths the mechanical slew takes the direct unwrapped path inside `[-AzimuthHalfWidthRad, +AzimuthHalfWidthRad]` for sectors narrower than π, so it never exits the sector or wraps rearward; a full-sphere width of π may take wrapped shortest paths across the ±π seam. ESA excludes out-of-FOR requests from both due-request counting and selection: they do not update `AzimuthLocalRad`/`ElevationLocalRad`, consume TR modules/budget, or dilute the T/R allocation of in-FOR requests; if no in-FOR request is due the electronic boresight stays put (normal search fallback only on its search cadence). Zero width permits only exact boresight targets and zero scan; specifically, reference MSA radars with `elevation_half_width_rad: 0.0` (WWII Freya/Würzburg-Riese and the Cold War MPRF fighter radar) cannot designate off-plane STT/SAM targets until that width is widened or a dedicated elevation gimbal is modeled in R3-D/E. `SimWorld` launcher fixtures used for seeker-only tests may set full-sphere FOR when they deliberately isolate seeker behavior.

**Emitted boresight contract (Phase 3F Area C):** for `RfSteeringKind.Msa`, scheduled `Stt`/`Acm`/`Ram` and `Sam` dwells publish `BeamDirectionWorld = Rotate(platformBodyToWorld, LocalAnglesToUnitVec(state.AzimuthLocalRad, state.ElevationLocalRad))` — the actual slewed dish boresight, not the exact target direction. `WaveformEmitter` copies it to `RfEmission.BeamDirection`; target illumination gain and any SARH/RWR/reference receiver reading the bus use that actual pointing. MSA raster already did this; `RfSteeringKind.Esa` scheduled dwells intentionally keep the commanded electronic beam direction (`worldDir`) and its scan loss. The MSA `angErr <= HalfBeamwidthRad` gate is unchanged and the antenna pattern remains a binary peak-mainlobe/sidelobe selection; there is no gradual intra-mainlobe taper, so the model does not claim the physical ~3 dB one-way / ~6 dB two-way pointing roll-off at the beam edge. Do not apply a two-way dish-lag penalty to a SARH missile's Leg 2 receive path: only the illuminator transmit leg carries the transmit pointing geometry; each receiver uses its own aperture.

## Phase 3C front-end receiver and CCM gate

```csharp
namespace SimCore.Contracts;

public enum RfMeasurementKind : byte { Full3D = 0, VelocityAngleOnly = 1, AngleOnlyStrobe = 2 }
public enum NctrKind : byte { None = 0, JetEngineModulation = 1, HighRangeResolution = 2 }
public enum RfTargetPropulsionKind : byte { Unknown = 0, PistonPropeller = 1, Jet = 2, Missile = 3, Chaff = 4, None = 5 }

public readonly struct RfDeceptionParams
{
    public double RangeOffsetM { get; init; }
    public double DopplerOffsetMps { get; init; }
    public double AmModDepth { get; init; }
    public double CrossEyeGainRatio { get; init; }
    public double CrossEyePhaseRad { get; init; }
}

public readonly struct RfDetection
{
    public EntityHandle Source { get; init; }
    public EntityHandle Target { get; init; }
    public RfMeasurementKind Kind { get; init; }
    public NctrKind Nctr { get; init; }
    public MeasurementMask Mask { get; init; }
    public RfBand Band { get; init; }
    public RfRadarMode Mode { get; init; }
    public double CenterFrequencyHz { get; init; }
    public double BandwidthHz { get; init; }
    public double PrfHz { get; init; }
    public double RangeM { get; init; }
    public double AzRad { get; init; }
    public double ElRad { get; init; }
    public double DopplerHz { get; init; }
    public double RangeSigmaM { get; init; }
    public double AngleSigmaRad { get; init; }
    public double DopplerSigmaHz { get; init; }
    public double SinrLin { get; init; }
    public double SnrLin { get; init; }
    public double JsRatioLin { get; init; }
    public double MainlobeJsRatioLin { get; init; }
    public double SidelobeJsRatioLin { get; init; }
    public RfEccmCapabilities EccmFlags { get; init; }
    public bool HasDeception { get; init; }
    /// <summary>Measured physical deception observables (R2-D-1, audit #26); zero on clean detections.</summary>
    public double LeadingEdgeOffsetM { get; init; }
    public double VelocityGateOffsetMps { get; init; }
    public double ConicalScanAmDepth { get; init; }
    public double CrossEyeGainRatio { get; init; }
    /// <summary>Monopulse quadrature phase anomaly Q_anom = wrap(CrossEyePhaseRad - pi), in [-pi, pi].</summary>
    public double MonopulseQuadratureAnomalyRad { get; init; }
    /// <summary>Per-detection auxiliary guard/mainlobe power ratio for SLB (finite, >= 0; 0 = no guard trip).</summary>
    public double AuxGuardPowerRatioLin { get; init; }
    /// <summary>Expected radial range-rate for this detection's associated track (finite, m/s); used only when HasExpectedTrackRangeRate is true.</summary>
    public double ExpectedTrackRangeRateMps { get; init; }
    public bool HasExpectedTrackRangeRate { get; init; }
    /// <summary>Emitter-truth diagnostic only; CCM gates must not read this field.</summary>
    public RfDeceptionParams Deception { get; init; }
}

public readonly struct CcmOutcome
{
    public RfDetection Detection { get; init; }
    public bool Accepted { get; init; }
    public ReasonCode RejectionReason { get; init; }
    public bool HojFallback { get; init; }
    public double InducedAngleBiasRad { get; init; }
}
```

```csharp
namespace SimCore;

public readonly struct FrontEndConfig
{
    public double FalseAlarmProbabilityPfa { get; init; }
    public int CfarReferenceCellsHalfN { get; init; }
    public int NonCoherentIntegrationsN { get; init; }
    public double MlcNotchHalfWidthMps { get; init; }
    public double BlindSpeedHalfWidthMps { get; init; }
    public double MonopulseSlopeKm { get; init; }
    public double GlintFactor { get; init; }
    public double LookDownClutterSigma0Lin { get; init; }
    public double ChaffInCellRcsM2 { get; init; }
    public double OriginAltitudeM { get; init; }
    public bool BypassCoherentFilter { get; init; }
    public bool BypassCfarThreshold { get; init; }
}

public static class FrontEndReceiver
{
    public static double ComputeDetectionProbabilityPd(double sinrLin, double pfa, byte swerlingCase, int nonCoherentN = 1);
    public static int EvaluateRadarTargets(
        ReadOnlySpan<RfTargetDescriptor> targets,
        ReadOnlySpan<RfEmission> busEmissions,
        in RfEmission radarTx,
        in RfReceiverSpec radarRx,
        in FrontEndConfig config,
        Vec3d radarPosM,
        Vec3d radarVelMps,
        Vec3d radarBoresightWorld,
        double offBoresightScanAngleRad,
        RfRadarMode mode,
        ref Xoroshiro128Plus rng,
        Span<RfDetection> detections);
    public static int EvaluateRwrEsm(
        ReadOnlySpan<RfEmission> busEmissions,
        in RfReceiverSpec rwrRx,
        in FrontEndConfig config,
        Vec3d rwrPosM,
        ref Xoroshiro128Plus rng,
        Span<RfDetection> detections);
    /// <summary>Directional receiver overload; legacy overload above uses local +X as boresight.</summary>
    public static int EvaluateRwrEsm(
        ReadOnlySpan<RfEmission> busEmissions,
        in RfReceiverSpec rwrRx,
        in FrontEndConfig config,
        Vec3d rwrPosM,
        Vec3d rwrBoresightWorld,
        ref Xoroshiro128Plus rng,
        Span<RfDetection> detections);
    /// <summary>Full overload with receiver-local up vector and elevation coverage / azimuth-only capability.</summary>
    public static int EvaluateRwrEsm(
        ReadOnlySpan<RfEmission> busEmissions,
        in RfReceiverSpec rwrRx,
        in FrontEndConfig config,
        Vec3d rwrPosM,
        Vec3d rwrBoresightWorld,
        Vec3d rwrUpWorld,
        in RwrCoverage coverage,
        ref Xoroshiro128Plus rng,
        Span<RfDetection> detections);
    /// <summary>Full overload with optional IFM/PDW measurement quality (ideal zeros = legacy truth values, no extra RNG draws).</summary>
    public static int EvaluateRwrEsm(
        ReadOnlySpan<RfEmission> busEmissions,
        in RfReceiverSpec rwrRx,
        in FrontEndConfig config,
        Vec3d rwrPosM,
        Vec3d rwrBoresightWorld,
        Vec3d rwrUpWorld,
        in RwrCoverage coverage,
        in RwrMeasurementQuality quality,
        ref Xoroshiro128Plus rng,
        Span<RfDetection> detections);
}

public readonly struct CcmConfig
{
    public double SlbGuardRatioLin { get; init; }
    public double SlcNullDepthLin { get; init; }
    public double LeadingEdgeRangeGateM { get; init; }
    public double RangeRateConsistencyTolMps { get; init; }
    public double ConicalScanAmSensitivityRad { get; init; }
    public double CrossEyeAngleScaleRad { get; init; }
    public double CrossEyePhaseAnomalyTolRad { get; init; }
    public bool BypassCcmGates { get; init; }
}

public static class CounterCountermeasureGate
{
    // Legacy batch-scalar overload (applies both arguments to every detection).
    public static int Evaluate(
        ReadOnlySpan<RfDetection> detections,
        in RfReceiverSpec receiver,
        in CcmConfig config,
        double expectedTrackRangeRateMps,
        double auxGuardPowerRatioLin,
        Span<CcmOutcome> outcomes);
    // Per-detection overload used by SimWorld and Pk: reads AuxGuardPowerRatioLin,
    // ExpectedTrackRangeRateMps and HasExpectedTrackRangeRate from each detection.
    public static int Evaluate(
        ReadOnlySpan<RfDetection> detections,
        in RfReceiverSpec receiver,
        in CcmConfig config,
        Span<CcmOutcome> outcomes);
}
```

`FrontEndReceiver` and `CounterCountermeasureGate` are pure, stateless, zero-allocation span kernels decoupled from `SimWorld`. `WaveformEmitter.Emit` populates `RfEmission.Deception` directly from `WaveformConfig.Deception`, rejects reserved/post-v1 waveforms (`ReservedSar`, `ReservedGmti`, `PassiveReturn`), unknown `RfBand` bits, and pulsed `PulseWidthS * PrfHz > 1`. `EvaluateRadarTargets` requires `HasFrequencyOverlap(radarTx, radarRx)` and `skinPowerW >= radarRx.MinDetectableSignalW`, evaluates Tx and Rx mainlobe/sidelobe gains against their own `HalfBeamwidthRad`, omits `MeasurementMask.Range` on `Cw` (`VelocityAngleOnly` when coherent, `AngleOnlyStrobe` when non-coherent), and associates deception physically: any in-band `DrfmRepeater` or `NoiseJammer` whose arrival direction is within the receive mainlobe and angularly collocated with the target return (`dot(dirToEmitter, dirToTarget) >= cos(rxHalfBeam)`) can inject deception; RGPO/VGPO offsets come only from `DrfmRepeater` (preserving AM/CrossEye on in-band `NoiseJammer` with RGPO/VGPO stripped). No emitter/target `EntityHandle` equality is consulted, so escort or stand-off jammers with different handles deceive whenever they are unresolved in the same beam as the target. HOJ strobe emission suppresses its extra angle-only strobe only when a detected skin target is angularly collocated with the strongest jammer within the receive half-beam, not when a handle matches; HOJ `Target` remains `default`. Wideband noise jamming uses the jammer's transmit pattern toward the victim radar: the normalized `RfEmission.BeamDirection` is compared with the jammer→radar direction; within the jammer antenna `HalfBeamwidthRad` the mainlobe gain applies, otherwise (or when `BeamDirection` is missing/invalid) `SidelobeGainLin` applies, so jammer ERP is `PeakPowerW * jamTxGain / SystemLossLin` rather than isotropic mainlobe ERP. The noise PSD is scaled by the actual spectral overlap fraction `overlapHz / jammer.BandwidthHz` (with matching band bitmask and `overlapHz = max(0, min(jammerHi, rxHi) - max(jammerLo, rxLo))`; zero overlap is ignored), replacing the old binary-overlap receiver-bandwidth ratio. Each jammer→radar one-way path includes P.676 atmosphere and chaff chord extinction via `ChaffObscuration.ComputeChaffPathAttenuationLin` over the supplied `chaffClouds` span (default max optical depth); the chaff-aware `EvaluateRadarTargets`/`EvaluateRadarTargetsPrevalidated` overloads are used by `SimWorld` and the Pk harness, while the legacy overload passes an empty span for direct kernel callers. Noise jamming never receives coherent signal-processing gain $G_p$; same-cell chaff scales by full `processingGain`, coherent SLC scales by `pulseCompGain`, and non-coherent look-down clutter shares `processingGain` (`1.0`). `FrontEndReceiver` populates `MainlobeJsRatioLin` and `SidelobeJsRatioLin` by classifying each noise jammer against the receiver's mainlobe half-beamwidth: `JsRatioLin` is their total jammer-to-signal ratio. `CounterCountermeasureGate` SidelobeCancellation multiplies only `SidelobeJsRatioLin` by `SlcNullDepthLin`, leaves `MainlobeJsRatioLin` untouched, and recomputes `JsRatioLin` and `SinrLin`; mainlobe self-screening jamming is therefore not cancelled. Legacy/manual detections with both split fields zero keep the historical behavior of treating all `JsRatioLin` as sidelobe jamming. `FrontEndReceiver` and `SarhSeekerKernel` share coherent processing-gain computation through `WaveformEmitter.ComputeProcessingGainLin`. `FrontEndReceiver`'s LPRF MTI blind-speed notch applies only when the transmitter is `Lprf` and the receiver coherence is `CoherentPulseDoppler`, so non-coherent LPRF radars do not lose beaming targets to a coherent filter they do not have. Measurement noise sigmas enforce positive hardware/quantization floors (`MinRangeSigmaM = 0.05 m`, `MinAngleSigmaRad = 1e-4 rad`, `MinDopplerSigmaHz = 1.0 Hz`). Ground clutter geometry (R1-D7, details `Docs/design/R1D7_CLUTTER_GEOMETRY.md`) is a flat-ground mainlobe-cone intersection, not `losUnit.Z < 0`: radar height is `h=radarPosM.Z` above world ground `z=0`; with boresight elevation `el_b=asin(clamp(boresight.Z,-1,1))` and `h_beam=min(tx.HalfBeamwidthRad,rx.HalfBeamwidthRad)`, ground is illuminated only if the lower cone edge `el_b-h_beam<0`; the patch ray is boresight when pointing downward else the lower cone edge, with ground-intercept slant range `R_g=h/(-ray.Z)` required within `RfMath.ComputeRadioHorizonM(h+OriginAltitudeM, OriginAltitudeM)`. Patch RCS uses `R_g`, range cell `c/(2*max(rx,tx bandwidth))` and `sigma0*2*R_g*rx.HalfBeamwidthRad`; two-way power at `R_g` uses its own P.676 atmosphere and two-way chaff extinction from the chaffClouds span. Mainlobe ground clutter applies only when target slant range is within one range cell of `R_g`. The coherent MLC notch still rejects targets with ground-referenced radial velocity $|\vec{v}_{\text{target}} \cdot \hat{u}_{\text{LOS}}| \le \Delta v_{\text{MLC}}$ whenever a ground patch exists and filtering is not bypassed (range-independent Doppler notch); a coherent target outside the notch receives the sidelobe-clutter floor only in the patch's range cell. Non-coherent clutter with `processingGain` applies only in that cell. `LookDownClutterSigma0Lin == 0` or `BypassCoherentFilter == true` yields zero ground clutter; sloped/heightfield terrain, detailed cone footprint integration and out-of-cell sidelobe clutter remain R4 heightfield work. Target skin returns apply mainlobe gain within `HalfBeamwidthRad` and `SidelobeGainLin` off-boresight. HOJ strobes are emitted toward the strongest in-band noise jammer with deterministic Gaussian azimuth/elevation bearing error of sigma `receiver.Antenna.HalfBeamwidthRad` (two draws from the supplied RNG, same sigma reported in `RfDetection.AngleSigmaRad`); because the jammer identity is unresolved, `RfDetection.Target` is `default` rather than the jammer's `EntityHandle`. Single-CPI Swerling 1 & 3 use exact closed-form $P_d$; Swerling 0/2/4 and $N > 1$ use Albersheim/Shnidman. `TrackerAndFusion` refreshes `TrackSlot.Nctr` on non-`None` detections. Doppler wavelength conversion prefers the detection's measured `CenterFrequencyHz`, then the finite positive `sensorCenterFreqHz` passed to `Step`, and falls back to band-center constants only for legacy detections with both absent; `Step` rejects a negative/non-finite detection center frequency, and its existing API requires a positive sensor center frequency.

**Measured deception observables and per-detection guards (R2-D-1/R2-D-2, audit #26; details `Docs/design/R2D1_OBSERVABLE_CCM_FIELDS.md`):** `RfDetection` carries measured physical observables `LeadingEdgeOffsetM`, `VelocityGateOffsetMps`, `ConicalScanAmDepth`, `CrossEyeGainRatio` and `MonopulseQuadratureAnomalyRad` (`Q_anom = wrap(CrossEyePhaseRad - pi)`), populated by `FrontEndReceiver` from the physically associated deception waveform and zero on clean/RWR/HOJ detections. `CounterCountermeasureGate` consumes only these measured fields for leading-edge, range-rate consistency, conical-scan AM, cross-eye phase-anomaly and induced angle bias; it no longer reads `RfDetection.Deception` (nor the legacy `HasDeception` flag), which remains an emitter-truth telemetry diagnostic only; gates are keyed directly on nonzero measured observables. CCM upfront validation validates the measured fields, and the phase gate/bias wrap `Q_anom` into `[-pi, pi]` defensively (equivalent unwrapped direct-caller values behave like the old gate; `|Q_anom| = pi` is accepted as outside tolerance). Each detection also carries per-detection guard fields `AuxGuardPowerRatioLin` (finite non-negative; default 0 = no guard trip), `ExpectedTrackRangeRateMps` (finite) and `HasExpectedTrackRangeRate`. The per-detection `Evaluate` overload applies SLB using only that detection's auxiliary guard ratio and applies VGPO range-rate consistency only when that detection has an expected rate, comparing against its own expected value; detections without an expected rate skip only that rejection while still receiving the VGPO Doppler shift and all other gates. `SimWorld.Rf` calls the per-detection overload and resolves the designated target handle from the explicit `RadarCommand.DesignatedTargetHint` when set, otherwise from the designated `TrackSlot.LastTargetHint`; it sets the expected rate on detections whose `Target` matches that resolved handle, and keeps legacy whole-dwell association only when a nonzero `DesignatedTrackId` has no resolvable handle (never silently disabling VGPO consistency). Auxiliary guard defaults to 0 because no world guard receiver is modeled. `SimCli.PkEngagement` also calls the per-detection overload (expected rate set on its detection scratch, guard 0). The batch-scalar overload remains only as a backward-compatible legacy API applying its two scalars to every detection; production callers use the per-detection overload.

## Phase 3D tracker and fusion

```csharp
namespace SimCore.Contracts;

public enum TrackLifecycleState : byte { Dropped = 0, Tentative = 1, Firm = 2, Coasting = 3 }

public enum RadarTrackerKind : byte { ImmKalman = 0, AlphaBeta = 1, RawBlip = 2 }

[InlineArray(9)]
public struct StateVector9 { private double _element0; }

[InlineArray(81)]
public struct CovMatrix9 { private double _element0; }

public struct ImmFilterState
{
    public StateVector9 X;
    public CovMatrix9 P;
}

public readonly struct ImmModelParams
{
    public double CvProcessNoiseM2ps3 { get; init; }
    public double CaProcessNoiseM2ps5 { get; init; }
    public double TransitionCvToCv { get; init; }
    public double TransitionCaToCa { get; init; }
    public double InitialVelSigmaMps { get; init; }
    public double InitialAccelSigmaMps2 { get; init; }
}

public readonly struct TrackerConfig
{
    public const int DefaultMaxTracks = 16;
    public const double DefaultAlphaGain = 0.45;
    public const double DefaultBetaGain = 0.15;

    public byte InitM { get; init; }
    public byte InitN { get; init; }
    public double CoastThresholdS { get; init; }
    public double DropThresholdS { get; init; }
    public double GateGamma { get; init; }
    public double DefaultAngleRangeM { get; init; }
    public double AccelDecayTauS { get; init; }
    public ImmModelParams Imm { get; init; }
    public int MaxTracks { get; init; }
    public RadarTrackerKind Kind { get; init; }
    public double AlphaGain { get; init; } // raw 0.0 is the C# sentinel for DefaultAlphaGain
    public double BetaGain { get; init; }  // raw 0.0 is the C# sentinel for DefaultBetaGain

    public int ResolveMaxTracks() => MaxTracks == 0 ? DefaultMaxTracks : MaxTracks;
    public double ResolveAlphaGain() => AlphaGain == 0.0 ? DefaultAlphaGain : AlphaGain;
    public double ResolveBetaGain() => BetaGain == 0.0 ? DefaultBetaGain : BetaGain;
}

public struct TrackSlot
{
    public uint TrackId;
    public TrackLifecycleState State;
    public EntityHandle LastTargetHint;
    public double LastUpdateTimeS;
    public double LastDetectionTimeS;
    public uint HitHistoryMask;
    public byte HitCount;
    public byte WindowCount;
    public bool IsAngleOnly;
    public NctrKind Nctr;
    public double LastAzRad;
    public double LastElRad;
    public double LastRangeRateMps;
    public double ModeProbCv;
    public double ModeProbCa;
    public ImmFilterState CvState;
    public ImmFilterState CaState;
}
```

```csharp
namespace SimCore;

public static class TrackerAndFusion
{
    public const int MaxTracks = 256;

    public static void Step(
        Span<TrackSlot> tracks,
        ReadOnlySpan<CcmOutcome> outcomes,
        double currentTimeS,
        Vec3d sensorPosM,
        Vec3d sensorVelMps,
        double sensorCenterFreqHz,
        in TrackerConfig config,
        ref uint nextTrackId);

    public static OrdnanceTrackEstimate QueryOrdnanceTrackEstimate(
        ReadOnlySpan<TrackSlot> tracks,
        uint trackId,
        double queryTimeS,
        in TrackerConfig config);
}
```

`TrackerAndFusion` operates over caller-owned fixed-capacity `Span<TrackSlot>` buffers (`<= 256` tracks) with zero heap allocations (`stackalloc` GNN association scratch). It implements M-of-N initiation, Mahalanobis gating ($d^2 \le \gamma$), deterministic GNN assignment, 2-model CV/CA IMM filtering with spherical-to-Cartesian Jacobian $\mathbf{J}\mathbf{R}_{\text{sph}}\mathbf{J}^T$, optional Doppler scalar updates, Joseph-form symmetric PD covariance updates (verified under `SIM_INVARIANTS`), non-corrupting `AngleOnlyStrobe`/`VelocityAngleOnly` updates, coast-to-drop expiry, and continuous kinematic extrapolation with bounded acceleration decay ($e^{-\Delta t / \tau_a}$) between `5–10 Hz` radar dwells. Each `SimWorld` radar supplies its slice from the pooled `TrackSlot` arena at the capacity resolved from `TrackerConfig.MaxTracks` ([Per-radar track capacity and pooled `TrackSlot` arena](#per-radar-track-capacity-and-pooled-trackslot-arena)).

**Global GNN association (realism cleanup Slice 4).** In `TrackerAndFusion.Step`, phase-2 association over the live (non-dropped) tracks and `Accepted` outcomes forms a bipartite graph whose edges are exactly the gated pairs `d^2 <= GateGamma` computed by `ComputeMahalanobisDistanceSq`. The chosen assignment is a **maximum-cardinality matching of minimum total `d^2` cost**: it first maximizes the number of associated tracks/detections, then minimizes the sum of the matched edges' Mahalanobis squared distances. This replaces the former iterative greedy pass that selected the single lowest-cost remaining edge until no gated pair remained; the anti-swap fixture has a cheapest edge that would strand a second track, whereas the global optimum associates both. Track updates, missed tentative-track windows, and initiation of unassociated accepted detections are unchanged and run after association.

The gated graph is decomposed into connected components using tracks and currently unassigned accepted detections only. Components with at most **32 connected tracks and 32 connected detections** are solved exactly as a rectangular assignment problem: rows are connected tracks, columns are connected real detections followed by one miss/dummy column per row, gated edges cost `d^2`, forbidden (ungated) edges are `+infinity`, and every miss column costs `Cmiss = GateGamma + 1.0`. Since every feasible edge has cost in `[0, GateGamma]`, matching a feasible edge instead of missing strictly lowers cost; minimizing the total therefore yields maximum cardinality first and then minimum sum of matched `d^2` (unmatched detections have no cost and remain available for initiation). The solver is deterministic Hungarian/Kuhn-Munkres with dual potentials over rows and columns in ascending original track/outcome index order and strict `<` comparisons (lowest index wins equal minima/ties). No claim is made that equal-cost matchings choose a particular lexicographic assignment beyond this deterministic procedure.

Connected components larger than either exact bound (**more than 32 tracks or more than 32 detections**) fall back to the legacy deterministic iterative greedy pass restricted to that component: repeatedly select the globally lowest-cost remaining gated pair in ascending track then ascending outcome order, strict `<` keeping the earlier pair on equal cost. This is a bounded deterministic fallback, not an exact optimum for oversized components; it does not alter the exact optimum for small components. The decomposition isolates components deterministically, so the fallback cannot affect another component's exact result. Assigned outcomes are recorded in the fixed open-addressed table as before.

Kernel scratch is zero-heap, non-recursive, and independent of the outcome count: `Step` stackallocates `trackToOutcome` (`4*nTracks <= 1024 B`) plus the existing 512-entry `assignedOutcomes` table (`2048 B`); `AssignGnn` adds a 4-word visited bitset (`32 B`), a 256-entry component-track queue (`1024 B`) and a 32-entry component-detection list (`128 B`); `SolveExactComponent` adds at most a 32x32 cost matrix (`8192 B`), Hungarian arrays `u` (`264 B`), `v` and `minv` (`520 B` each), `p` and `way` (`260 B` each) and `used` (`65 B`). Peak kernel stack is at most **14,337 bytes** (below 16 KiB), no outcome-sized scratch is allocated, and the warmed exact/fallback paths allocate zero bytes and zero Gen-0 collections. `MaxTracks` remains 256; outcomes remain caller-bounded with no kernel cap. The fallback's time is the legacy `O(nTracks*nOutcomes*min(nTracks,assigned))` on an oversized component; exact components compute gated costs during discovery and fill their local matrix once.

### Radar tracker tiers (audit #9)

`RadarTrackerKind : byte { ImmKalman = 0, AlphaBeta = 1, RawBlip = 2 }` selects an era-appropriate per-radar tracker tier instead of forcing every radar through the digital 9-state CV/CA IMM filter. `TrackerConfig.Kind` defaults to `ImmKalman`, so existing C# object initializers, legacy packs and snapshots without a tier keep the legacy filter bit-for-bit. The tier changes only the tracking filter: every tier shares the `TrackSlot` layout, the pooled track arena, M-of-N initiation (`InitM`/`InitN`), `CoastThresholdS`/`DropThresholdS` lifecycle, global GNN association over `GateGamma` (using that tier's combined position covariance), and the `QueryOrdnanceTrackEstimate` entry point. `AlphaBeta` and `RawBlip` keep their single CV-shaped state in `CvState`, copy it bit-for-bit into `CaState`, and set `ModeProbCv = 1.0`, `ModeProbCa = 0.0`; only `ImmKalman` runs two IMM models and carries non-degenerate mode probabilities.

#### Tracker tier fields and gain resolution

- `TrackerConfig.Kind` is `RadarTrackerKind.ImmKalman` (`0`) unless set. `TrackerAndFusion.ValidateConfig` rejects any kind value outside the defined enum members.
- `TrackerConfig.AlphaGain` and `BetaGain` are the fixed-gain alpha-beta position and velocity gains. Raw `0.0` is the C# default sentinel for in-memory configuration: `ResolveAlphaGain()` returns `DefaultAlphaGain = 0.45` and `ResolveBetaGain()` returns `DefaultBetaGain = 0.15` when the raw field is `0.0`, and otherwise returns the raw value unchanged. This lets `new TrackerConfig { Kind = RadarTrackerKind.AlphaBeta }` select the tier with no gain plumbing. The sentinel is not a wire value: the baker always emits resolved `AlphaBeta` gains, and encoded section `20` is validated directly against its concrete-gain rule below.
- With `Kind == AlphaBeta`, `ValidateConfig` requires both resolved gains to be finite and in `(0, 1]`; for in-memory C# configs each raw `0.0` entry resolves to its default and is accepted, while raw negatives, values above `1`, NaN and infinities are rejected with `ArgumentOutOfRangeException`. Encoded `AlphaBeta` sections never reach that sentinel path: `SimDef.Load` requires both encoded gains to be concrete values finite and strictly in `(0, 1]`.
- With `Kind == ImmKalman` or `Kind == RawBlip`, `ValidateConfig` requires the raw `AlphaGain` and `BetaGain` to be exactly `0.0`; any non-zero value, including NaN and infinities, is rejected. Gains are never consumed by the IMM or raw-blip paths.
- The existing `ValidateConfig` rules are unchanged for every tier: `InitM` in `1..InitN`, `InitN <= 31`, `MaxTracks` raw `0..256`, positive `GateGamma`, `DefaultAngleRangeM` and `AccelDecayTauS`, non-negative `CoastThresholdS`, `DropThresholdS > CoastThresholdS`, and the six `Imm` fields finite with `CvProcessNoiseM2ps3 > 0`, `CaProcessNoiseM2ps5 > 0`, `TransitionCvToCv` and `TransitionCaToCa` strictly in `(0, 1)`, `InitialVelSigmaMps > 0` and `InitialAccelSigmaMps2 > 0`. The `Imm` block is therefore always schema-valid on a constructed `TrackerConfig`, including on non-IMM tiers where some or all of it is inert. `RadarDefinition` construction, `SimDef.Load` (after the direct section-`20` wire-gain check), `TrackerAndFusion.Step` and `QueryOrdnanceTrackEstimate` all run this validation.

#### YAML `tracker.kind`, `alpha_gain`, `beta_gain` and optional `imm`

For `role: radar`, `tracker:` accepts these optional tier keys alongside the existing keys:

- `kind:` is optional and accepts exactly `imm_kalman`, `alpha_beta` or `raw_blip`. Omitting it means `imm_kalman` and keeps the legacy pack byte-identical. Any other value, including different casing, is rejected at bake time.
- `alpha_gain:` and `beta_gain:` are valid only when `kind: alpha_beta`. Omitting either or both uses the defaults `0.45` and `0.15`. An explicit value must be a finite number in `(0, 1]`; `0`, negative values, values above `1`, NaN and infinities are rejected at bake time. Authoring either key under `kind: imm_kalman`, `kind: raw_blip` or an omitted `kind` is rejected, even when the authored value equals the default. The omitted-key defaults are always written to section `20` as concrete values (`0.45`/`0.15`); the raw-`0.0` sentinel is never encoded.
- `imm:` is required when `kind: imm_kalman` (as before). It is optional when `kind: alpha_beta` or `kind: raw_blip`; when omitted, the baker writes the fixed schema-valid defaults `cv_process_noise_m2ps3: 2.0`, `ca_process_noise_m2ps5: 20.0`, `transition_cv_to_cv: 0.96`, `transition_ca_to_ca: 0.92`, `initial_vel_sigma_mps: 40.0`, `initial_accel_sigma_mps2: 20.0` into the unchanged 90-byte base tracker payload. An explicitly authored `imm:` mapping is parsed and written as before and must satisfy the shared validation rules.
- `AlphaBeta` reads `imm.cv_process_noise_m2ps3` as its process-noise `q` and `imm.initial_vel_sigma_mps` as its initial per-axis velocity standard deviation (so an omitted block uses `q = 2.0` and velocity sigma `40.0`); its other four `imm` values are inert. `RawBlip` ignores all six `imm` values in its math. Neither tier uses `CaProcessNoiseM2ps5`, the transition probabilities, `InitialAccelSigmaMps2` or `AccelDecayTauS`.
- `max_tracks:` remains an independent optional strict integer in `[1, 256]` for every tier. `RawBlip` does not imply a single-track processor: Freya omits `max_tracks` and keeps the default 16-slot capacity, while Würzburg-Riese authors `max_tracks: 1` and reserves one track slot through section `18`.

#### Binary radar section `20`

Section `20` is role-local to `Radar` and optional: `flags = 0`, version `1`, payload exactly 17 bytes: one `u8` `Kind` (`RadarTrackerKind` byte), then little-endian `f64` `AlphaGain` and little-endian `f64` `BetaGain`.

- Emission: emit section `20` only when `Kind != ImmKalman`. `ImmKalman` emits nothing, keeping legacy radar packs (and all Cold War/Modern reference radar packs) byte-identical. For `AlphaBeta`, the payload carries the resolved gains (for example `0.45`/`0.15` for an omitted YAML key or a C# raw `0.0` sentinel), never the raw sentinel; for `RawBlip`, the payload carries `0.0`/`0.0`. Section `20` follows the other optional radar sections (`14`, `18`) in strictly increasing id order, and the pack's section count and body length include it.
- Loading: an absent section means `Kind = ImmKalman`, `AlphaGain = 0.0`, `BetaGain = 0.0`. A present section is accepted only on role `Radar`; a section `20` on any other role is corrupt and rejected, as are wrong flags, wrong version and a payload length other than 17 bytes. Duplicate or out-of-order section ids are rejected by the existing strictly-increasing rule. The kind byte must be `AlphaBeta` (`1`) or `RawBlip` (`2`); `ImmKalman` (`0`) and undefined byte values are rejected inside section `20`. Encoded gains are validated directly against the wire rule and never use the raw-`0.0` sentinel: an `AlphaBeta` section must carry both raw `AlphaGain` and raw `BetaGain` finite and strictly in `(0, 1]` (a both-zero pair or a single zero gain is rejected), and a `RawBlip` section must carry raw `0.0` for both gains. The C# raw-`0.0` sentinel remains only for in-memory `TrackerConfig` callers and YAML omission; the baker always emits resolved `AlphaBeta` gains (`0.45`/`0.15` when omitted) or `0.0`/`0.0` for `RawBlip`. Validation failures surface as `InvalidDataException`.
- The fixed `WriteTrackerConfig` definition payload is unchanged: `TrackerConfig` stays a 90-byte definition record (`byte InitM`, `byte InitN`, five little-endian `f64` threshold/gate fields — `CoastThresholdS`, `DropThresholdS`, `GateGamma`, `DefaultAngleRangeM`, `AccelDecayTauS` — followed by `ImmModelParams`, six little-endian `f64` fields: `2 + 5*8 + 6*8 = 90` bytes). `Kind`, `AlphaGain` and `BetaGain` are not written into the base payload and do not move later fields. The tier is part of the radar definition only through section `20`; no snapshot schema, state-hash stream, `TrackSlot` field or arena layout changes (the tracker-tier feature itself adds no schema field; the current multi-body schema is `18` after radar mode profiles).

#### `ImmKalman` tier (legacy default)

`ImmKalman` is the unchanged Phase 3D 2-model CV/CA IMM described above and in [Global GNN association](#phase-3d-tracker-and-fusion): `CvState` and `CaState` each carry `X[0..2]` position (m), `X[3..5]` velocity (m/s) and `X[6..8]` acceleration (m/s²), with 9x9 covariances, mode mixing/probability updates, spherical-to-Cartesian `J R_sph J^T`, Joseph-form position/Doppler updates, and query extrapolation with bounded exponential acceleration decay `e^(-dt / AccelDecayTauS)`. Initialization uses `Imm.InitialVelSigmaMps`, `Imm.InitialAccelSigmaMps2` and Doppler-seeded radial velocity; updates use both models and `Imm` transition/noise parameters. All legacy behavior, packs, snapshots, Pk outcomes and state hashes are unchanged; the reference Cold War MPRF radar, modern AESA radar and modern ARH seeker remain `imm_kalman`.

#### `AlphaBeta` tier

`AlphaBeta` is a fixed-gain, single-model alpha-beta tracker in the 9-double `CvState` layout. It keeps no second model: `CaState` bit-copies `CvState` (state and covariance) and `ModeProbCv = 1.0`, `ModeProbCa = 0.0` after every initialization, prediction and update. `X[0..2]` is world position in metres, `X[3..5]` is velocity in m/s, and `X[6..8]` is exactly zero. Covariance is strictly diagonal: off-diagonal entries are exactly zero at initialization and after every update; prediction only adds to the existing position and velocity diagonal entries.

- **Initialization.** Position is the spherical measurement converted to world Cartesian coordinates with `range = max(1, RangeM)` (`sensorPos + range * [cos(el)cos(az), cos(el)sin(az), sin(el)]`). Range sigma is floored at `0.5 m` and angle sigma at `1e-4 rad` before forming the Cartesian measurement covariance `R_cart = J R_sph J^T`; only its diagonal is retained. When the detection carries Doppler, `lambda = c / effectiveFrequencyHz` (measured detection centre frequency when positive, otherwise the sensor centre frequency; a band-centre constant is only a legacy fallback when neither is present), `vrMeas = -0.5 * DopplerHz * lambda`, `vRadialWorld = vrMeas + dot(losUnit, sensorVelMps)`, the initial velocity is `losUnit * vRadialWorld` and `LastRangeRateMps = vrMeas`. Without Doppler the initial velocity is zero. Initial covariance diagonals are `max(1e-6, diag(R_cart))` for position, `max(1e-6, Imm.InitialVelSigmaMps^2)` for each velocity axis, and `1e-6` for each acceleration axis.
- **Prediction.** At the start of `Step` for `dt = currentTimeS - LastUpdateTimeS > 0`: `p += v * dt`, acceleration is set to zero, each position diagonal entry is inflated by `q * dt^3 / 3` and each velocity diagonal entry by `q * dt`, where `q = Imm.CvProcessNoiseM2ps3`. No cross-covariance terms are created. Mode probabilities are reset to `(1, 0)` and `CaState` is re-copied from `CvState`. `AccelDecayTauS`, `CaProcessNoiseM2ps5`, the transition probabilities and the other IMM fields are not used.
- **Update with full position (Range + Azimuth + Elevation).** Let `dtMeas = max(currentTimeS - previousLastDetectionTimeS, 1e-3)` where `previousLastDetectionTimeS` is the track's `LastDetectionTimeS` before the update, `alpha = ResolveAlphaGain()`, `beta = ResolveBetaGain()` and `velGain = beta / dtMeas`. With `z` the measured world position and residual `r = z - p_pred`, each axis is updated as `p += alpha * r`, `v += velGain * r`, `a = 0`. The covariance is then replaced by a diagonal matrix: position entries `max(1e-6, diag(R_cart))` from this measurement, velocity entries `max(1e-6, velGain^2 * posDiag)` per axis, and acceleration entries `1e-6`. If the detection also carries Doppler, `LastRangeRateMps = -0.5 * DopplerHz * lambda` is recorded as a diagnostic only; Doppler never updates the alpha-beta state, covariance or gains. `IsAngleOnly` is cleared.
- **Update with angles only (Azimuth + Elevation, no Range).** `IsAngleOnly` is set. The predicted range is `max(1, |p_pred - sensorPos|)`; the measured angles are converted to a world point `zTrans` on that predicted range. The residual `r = zTrans - p_pred` has its radial component along the sensor-to-predicted-position unit line of sight projected out, so only the transverse position/velocity error is corrected; the 3D range state is not corrupted. The same `p += alpha * r_perp`, `v += velGain * r_perp`, `a = 0` update is applied and the covariance is left unchanged. `AngleOnlyStrobe` and `VelocityAngleOnly` detections take this path; any Doppler bit is ignored.
- **Range-only, single-angle, Doppler-only or otherwise incomplete updates.** These masks are lifecycle/bookkeeping only: position and velocity are unchanged and acceleration is set to zero. A range-only detection clears `IsAngleOnly`; a single-angle or Doppler-only detection leaves `IsAngleOnly` as it was. Mode probabilities end at `(1, 0)` and `CaState` mirrors `CvState` after every update path, including the no-state-change path. `LastRangeRateMps` is refreshed from Doppler only on a full Range+Az+El update that carries a Doppler bit, as described above.
- **Query.** `QueryOrdnanceTrackEstimate` accepts only a nonzero `TrackId` in `Firm` or `Coasting`, with finite valid state and `queryTimeS` not preceding `LastUpdateTimeS` (otherwise `ArgumentOutOfRangeException`); a query at or after `LastDetectionTimeS + DropThresholdS` returns the default invalid estimate. For `dt = queryTimeS - LastUpdateTimeS >= 0` it returns position `p + v * dt` (exactly `p` when `dt == 0`), velocity `v`, and zero acceleration. Extrapolation is linear with no acceleration decay; a Coasting track keeps the same linear extrapolation until it drops. The returned estimate carries no acceleration term, so guidance does not receive an alpha-beta estimated acceleration.
- **Association and lifecycle.** GNN gating uses the combined position and velocity state and covariances, which for `AlphaBeta` are exactly `CvState`'s because the mode weights are `(1, 0)` and `CaState` mirrors `CvState`. The position/angle gating terms add the measurement covariance and apply `GateGamma`. `AlphaBeta` also keeps the Doppler residual term in the Mahalanobis distance when the detection carries Doppler: gating uses the velocity state seeded from Doppler at initialization and the velocity covariance derived from position-residual updates (it does not assume the diagnostic `LastRangeRateMps` is a filtered state). M-of-N initiation, coast/drop and GNN assignment are shared with the other tiers.

#### `RawBlip` tier

`RawBlip` models an analog-scope plot feed: each detection plots a position; there is no kinematic filtering, no velocity or acceleration estimate, no extrapolated plot and no predictive coasting. `CvState.X[0..2]` holds the last plotted world position in metres, `X[3..8]` is exactly zero, `CaState` bit-copies `CvState`, and mode probabilities are exactly `(1, 0)`.

- **Initialization.** Position is the full Range + Azimuth + Elevation measurement converted to world Cartesian coordinates with the same `range = max(1, RangeM)` rule; velocity and acceleration are zero. Covariance is diagonal with position entries `max(1e-6, diag(R_cart))` from the measurement (`rangeSigma` floored at `0.5 m`, `angleSigma` at `1e-4 rad`) and velocity/acceleration entries `1e-6`. Doppler is ignored.
- **Prediction.** For `dt > 0`, `PredictRawBlip` leaves `X[0..2]` at the last plotted coordinates, zeroes `X[3..8]`, resets the mode weights to `(1, 0)` and copies `CvState` to `CaState`. It adds no process noise and does not move, decay or otherwise alter the covariance or plotted position. `Step` still advances `LastUpdateTimeS` to `currentTimeS`.
- **Update with full position (Range + Azimuth + Elevation).** The plotted position is overwritten with the new measured world position; velocity and acceleration are set to zero; covariance is replaced by the diagonal described above from this measurement; `IsAngleOnly` is cleared. No residual weighting, smoothing or gain is applied.
- **Update with angles only (Azimuth + Elevation, no Range).** The last plotted range/position is retained, the common update path records the measured `LastAzRad` and `LastElRad`, `IsAngleOnly` is set, and velocity/acceleration remain zero; covariance is unchanged.
- **Range-only, single-angle, Doppler-only or otherwise incomplete updates.** These masks are lifecycle/bookkeeping only: the last plotted position is retained, velocity and acceleration are set to zero, the mode weights stay `(1, 0)` and `CaState` mirrors `CvState`. A range-only detection clears `IsAngleOnly`; a single-angle or Doppler-only detection leaves it as it was. Doppler is never stored in `LastRangeRateMps` by `RawBlip`.
- **Query.** After the shared eligibility, timestamp and drop checks, `QueryOrdnanceTrackEstimate` returns the last plotted position `X[0..2]` with zero velocity and zero acceleration for every `dt >= 0`, including `dt == 0`; there is no extrapolation or decay. A track at or beyond `LastDetectionTimeS + DropThresholdS` returns the default invalid estimate, and Tentative/Dropped tracks are not queryable. In `Step`, a `Firm` raw-blip track still transitions to `Coasting` at `CoastThresholdS` and is cleared at `DropThresholdS`; its plotted position stays fixed in between.
- **Association and lifecycle.** GNN gating still runs on position and angles, comparing each candidate detection with the last plotted position using that diagonal covariance plus the measurement covariance and `GateGamma`. `RawBlip` has no velocity state, so it explicitly skips the Doppler residual term in `ComputeMahalanobisDistanceSq`; a Doppler-only detection (no azimuth, elevation or range) yields an infinite distance and cannot associate with a `RawBlip` track. M-of-N initiation is unchanged: with `init_m: 1` the first associated detection creates a `Firm` track immediately, while `init_m: 2` first creates a `Tentative` track that becomes queryable only after the second hit in its initiation window. A radar with `max_tracks: 1` can hold only one track slot; unassociated detections cannot initiate when that slot is occupied.

#### Tracker-tier invariants and input validation

Input validation and `SIM_INVARIANTS` are kind-aware:

- `TrackerAndFusion.ValidateStepInputs` and `QueryOrdnanceTrackEstimate` accept `ImmKalman` tracks whose mode probabilities are finite, both strictly positive and sum to `1` within `1e-9`; for `AlphaBeta` and `RawBlip` they require exactly `ModeProbCv == 1.0` and `ModeProbCa == 0.0`. Other invalid state, timestamps or mode probabilities throw `ArgumentOutOfRangeException`.
- Under `SIM_INVARIANTS`, `TrackerAndFusion.AssertTrackInvariants(in TrackSlot trk, RadarTrackerKind kind)` checks every non-dropped track after `Step` and from `SimWorld`'s pooled-arena sweep (`CheckTrackArenaInvariants`, passing each radar's `Tracker.Kind`). `ImmKalman` keeps the existing checks: mode probabilities finite, positive and summing to `1` within `1e-9`, and both 9x9 covariance matrices finite, symmetric and positive definite (Cholesky). `AlphaBeta` and `RawBlip` instead require exactly `(1, 0)` mode probabilities; all three acceleration axes exactly zero in both `CvState` and `CaState`; `RawBlip` additionally requires all three velocity axes exactly zero in both states; both `CaState.X` and `CaState.P` must equal `CvState`'s values bit-for-bit; and both covariance matrices must still be finite, symmetric and positive definite. Violations throw `InvalidOperationException`.

#### Reference config changes and legacy parity

- `configs/reference/wwii/freya-1940.yaml` becomes `kind: raw_blip` with `init_m: 1` and `init_n: 1` (first detection is Firm) and drops its authored `imm:` block, so the baker writes the six fixed non-IMM defaults. It still omits `max_tracks`, so its radar keeps the default 16-slot capacity but plots raw blips.
- `configs/reference/wwii/wuerzburg-riese-1943.yaml` becomes `kind: raw_blip` and adds `max_tracks: 1`; it keeps `init_m: 2`, `init_n: 9` and its existing `imm:` block, which is inert under `RawBlip`. Its capacity section `18` and tier section `20` are both emitted.
- `configs/reference/cold-war/mprf-fighter-radar.yaml`, `configs/reference/modern/aesa-radar.yaml` and `configs/reference/modern/arh-seeker.yaml` omit `kind`, stay `imm_kalman`, emit no section `20` and keep their packs byte-identical to the pre-tier revision.
- The reference config-set hash changes from `0x4d45631092f45cc8` to `0x78bf4a1c32afbbb1` because the two WWII radar packs changed. Freya's fixed 90-byte base tracker payload changed: `init_m`/`init_n` went from `3`/`25` to `1`/`1`, and its omitted `imm:` now emits the six fixed non-IMM defaults (`cv_process_noise_m2ps3: 2.0`, `ca_process_noise_m2ps5: 20.0`, `transition_cv_to_cv: 0.96`, `transition_ca_to_ca: 0.92`, `initial_vel_sigma_mps: 40.0`, `initial_accel_sigma_mps2: 20.0`) instead of the previously authored values (`5.0`, `25.0`, `0.97`, `0.93`, `40.0`, `10.0`); Freya also adds the tier/gain bytes of section `20`. Würzburg-Riese's base tracker payload is unchanged (`init_m: 2`/`init_n: 9` and the same authored `imm` values are kept, now inert for `RawBlip`) while it adds section `18` (`max_tracks: 1`) and the tier/gain bytes of section `20`. Cold War/Modern radar packs are byte-identical. The default `monte-carlo-pk` digest remains `0x6d20f4d89a5dd4c9`; legacy `imm_kalman` packs and legacy guided pack/trajectory baselines are unchanged. The tracker-tier feature itself added no state-hash or snapshot-schema change (schema stayed at `17` at that point); the current multi-body hash/snapshot schema is `18`, raised by the later radar mode profiles section `21`, which adds the radar command PRF-override fields to `WriteRfHash`. A still later config-only addition of the modular `radars/an-apg-66.yaml` reference pack left schema `18`, all old packs and Pk parity unchanged; it moved the config-set hash to `0x14ca2c1a38d0f7b8`. The later RadarFitter calibration of the AN/APG-66 `[MODEL]` waveform RF losses (`configs/components/radar/apg66/waveform-mprf.yaml` and `waveform-lprf.yaml`) moved the current config-set hash to `0x0e611e8b752f5590`; only `radars/an-apg-66.simdef` changed (SHA-256 `79FA11F0FAF0771E1D3FAAB9AC1638C6A01D5FFD9499BD769FFB1F960DDE1B5F`), all 14 other packs remain byte-identical, schema stays `18` and the `monte-carlo-pk` digest remains `0x6d20f4d89a5dd4c9`. After the look-down anchor was recentered on the published 37-55 km band midpoint 46 km, the fitted MPRF loss sits on its declared 4.0 linear (6.02 dB) upper bound and RadarFitter emits `parameter_hit_bound`; that is a censored optimum of the noise-limited model, not a calibrated estimate beyond the box, and it is recorded in the calibration report and handoff.

## Per-radar track capacity and pooled TrackSlot arena

`TrackerConfig.MaxTracks` configures how many `TrackSlot` entries a radar instance owns, and `SimWorld` reserves that many contiguous slots for the radar from one fixed-capacity pooled `TrackSlot` arena. The legacy capacity is 16 tracks per radar; the pure tracker kernel still accepts caller track spans up to `TrackerAndFusion.MaxTracks` (256). This section is the standalone contract for the C# capacity surface, YAML and binary section `18`, arena allocation and rollback, the state-hash/snapshot schema fields it introduced (the current multi-body schema is `18`: the capacity slice moved it `16 -> 17`, and radar mode profiles later moved it `17 -> 18`), and `SIM_INVARIANTS` checks. The fixed `TrackerConfig` definition payload is unchanged by capacity; the reference configs were unchanged when this slice landed and were later updated by the tracker-tier slice (see [Radar tracker tiers](#radar-tracker-tiers-audit-9)).

### Tracker capacity in `TrackerConfig`

`TrackerConfig` (readonly struct in `SimCore.Contracts`) adds `public int MaxTracks { get; init; }`, `public const int DefaultMaxTracks = 16`, and `ResolveMaxTracks()` returning `MaxTracks == 0 ? DefaultMaxTracks : MaxTracks`. Raw `0` is the legacy/default sentinel so existing C# object initializers that omit `MaxTracks` keep working and resolve to 16. `RadarDefinition` construction and tracker runtime validation (`TrackerAndFusion.ValidateConfig`) accept raw `MaxTracks` in `0..256` inclusive and reject negative values and values above `256`. Explicitly authored YAML values and encoded binary values must be in `[1, 256]`, so `0` is rejected when explicitly authored or encoded. `RadarDefinition.Tracker` carries the raw value; `SimWorld` always uses the resolved capacity for reservation, slice length, and invariants.

### YAML `tracker.max_tracks`

For `role: radar`, `tracker:` accepts an optional integer key `max_tracks`. Its value must be a strict decimal integer in `[1, 256]`: reject `0`, negative values, values above `256`, floats such as `16.5`, nonnumeric values, and unknown keys. Omitting `max_tracks` means 16 and keeps the legacy pack byte-identical; explicit `max_tracks: 16` resolves to 16, emits no new section, and is byte-identical to omission. Every other valid value bakes to radar section `18`.

### Binary radar section `18`

Section `18` is role-local to `Radar`: `flags = 0`, version `1`, payload exactly 4 bytes, one little-endian signed `int32` `max_tracks` in `[1, 256]`. Emit it only when the resolved capacity differs from 16. On load, an absent section means 16; a present section is accepted only on role `Radar`, with exact length, flags and version, and a value in `[1, 256]`; a section `18` on any non-radar role is rejected. Strictly increasing section ids already reject duplicate and out-of-order ids, and section `18` does not weaken that rule. The fixed `WriteTrackerConfig` definition payload is unchanged (the `TrackerConfig` definition record stays 90 bytes; no new bytes are written there). The Cold War reference radar's `tracker.gate_gamma` is `25.0`; the Cold War SARH asset's guidance defaults changed the config-set hash from `0x06f3ab1fa295bd4f` to `0x4d45631092f45cc8`, and the later tracker-tier slice moved it to `0x78bf4a1c32afbbb1` (see [Radar tracker tiers](#radar-tracker-tiers-audit-9)).

### Pooled `TrackSlot` arena in `SimWorld`

- `SimWorld.DefaultMaxTracksPerRadar = 16` (`TrackerConfig.DefaultMaxTracks`); `SimWorld.MaxTracksPerSlot = DefaultMaxTracksPerRadar` (16) remains as a compatibility constant for legacy callers and tests. `SimWorld.MaxTrackPoolCapacity = 262144`.
- `SimWorld.CreateMultiBody(double dt, ulong seed, int entityCapacity, int eventCapacity, ulong configSetHash, int? trackPoolCapacity = null)` adds the optional trailing `trackPoolCapacity`. `null` defaults to `Math.Max(entityCapacity * 16, 256)`; an explicit value must be in `[0, MaxTrackPoolCapacity]` and the default must not exceed `MaxTrackPoolCapacity`, otherwise `CreateMultiBody` throws `ArgumentOutOfRangeException` (an oversized default requires an explicit `trackPoolCapacity`). The public `TrackPoolCapacity` instance property returns the arena length (`0` for a non-multi-body world).
- The world preallocates `trackArena` (`TrackSlot[trackPoolCapacity]`), `slotTrackOffsets[entityCapacity]` initialized to `-1`, `slotTrackCounts[entityCapacity]` initialized to `0`, and a deterministic sorted coalescing free-block list of capacity `entityCapacity + 1`. A positive-capacity pool starts as one free block `[0, trackPoolCapacity)`; a zero-capacity pool starts with no free blocks.
- Allocation is first-fit over the sorted free-block list. A zero-count request consumes no block and yields offset `-1`. Deallocation (`ClearSoaSlot`/`ClearRfSlot` on despawn or slot clear) clears the arena slice, resets the slot's offset to `-1` and count to `0`, then inserts the freed block in offset order and coalesces it with adjacent free blocks (both neighbours when present).
- Spawning a radar (airframe, ordnance, or ballistic with a mounted radar) reserves its resolved capacity before any entity, RNG, or slot-radar mutation. If the arena cannot satisfy the contiguous request, the spawn throws `InvalidOperationException` with zero side effects: state hash, entity/allocation counts, and RNG state are unchanged. If entity allocation then fails, the reserved block is rolled back. Non-radar entities consume `0` track slots. A successful spawn records the slot's offset and resolved count. `DispenseChaff` preflights all contiguous blocks for a burst whose chaff ballistic asset mounts a radar and throws `InvalidOperationException` before spawning any cloud if the whole burst does not fit, so the burst neither partially spawns nor partially reserves.
- Multi-body spawn and despawn are zero-heap: `SimDef.NormalizePackPath` validates already-normalized keys in place with span scanning (only a backslash-separated input allocates the returned normalized string), and airframe, ordnance, and ballistic setup metadata is stored as readonly value types, so spawn and `CopyTo` do not allocate setup records.
- Snapshot copy validates that the destination arena length matches the source (the internal `CopyRfTo` throws `InvalidOperationException` on a mismatch). `IsCompatible` includes `TrackPoolCapacity` (so `CloneForScratch` and `TryRestoreSnapshot` reject a different pool capacity), and `CaptureSnapshot` preserves the pool capacity instead of resetting it to the default.
- `GetRadarTrackCapacity(EntityHandle)` returns the radar slot's reserved track capacity, or `0` for an invalid handle, a non-radar entity, or a non-multi-body world. `GetActiveRadarTracks(EntityHandle, Span<TrackSlot>)` copies at most `destination.Length` non-`Dropped` tracks from the radar's allocated slice, never throws on a short destination, and returns the number written; it still returns `0` for a dead, non-radar or disabled radar. The tracker step, track queries, active-track export, and seeker/datalink track selection all read the radar's resolved arena span, not a fixed 16-slot stride.

### State hash and snapshot schema `18`

`MultiBodySchemaVersion` is currently `18`. The per-radar capacity slice moved it `16 -> 17` and updated existing snapshot schema assertions `16 -> 17`; radar mode profiles later moved it `17 -> 18` and updated those assertions `17 -> 18`. For each occupied slot carrying a radar, `WriteRfHash` writes the radar command, aperture state, and `nextTrackId` as before, then writes the slot's reserved arena offset and track count (two little-endian `int32`s) followed by that slot's allocated arena entries in arena order. Each entry is encoded exactly as before: the `TrackState` byte; if `Dropped`, nothing more; otherwise the same fields from `TrackId` through `CaState.P` in the existing order. After the per-entity hash loop, `WriteMultiBodyHash` writes `freeBlockCount` (a little-endian `int32`) followed by each free block's offset and length (two little-endian `int32`s per block, in ascending offset order). The arena placement and free-block layout are included because first-fit allocation determines which future radar spawns fit: two states with identical occupied slots, generations and empty tracks but different radar offsets or free-block state must not share a digest. The added capacity fields changed the hash stream, which is why that slice moved the schema to 17. Radar mode profiles then added the radar command `OverridePrfRegime` bool and `PrfRegime` byte to each radar command record in `WriteRfHash` (immediately after `OverrideAzimuthHalfWidth` and before `DesignatedTrackId`; see [Radar mode profiles](#radar-mode-profiles)), moving the schema to its current `18`; this changes the multibody hash stream for radar-bearing worlds but not radar pack bytes, config-set hash or Pk digest.

### `SIM_INVARIANTS` arena checks

Under `SIM_INVARIANTS`, the SoA invariant sweep calls `CheckTrackArenaInvariants()`. For every slot: an inactive slot (`!Occupied` or pending despawn) and a radar-less slot have offset `-1` and count `0`; an occupied radar slot has count equal to `RadarDefinition.Tracker.ResolveMaxTracks()` (in `[1, 256]`), `0 <= offset`, and `offset + count <= trackArena.Length`. The free-block list has strictly increasing offsets, positive lengths, and no overlap with other free blocks or with any allocated block; adjacent free blocks are coalesced (for consecutive free blocks `prevOffset + prevLen < nextOffset`), and the sum of all allocated counts plus the sum of all free-block lengths equals `trackArena.Length`. Every non-`Dropped` `TrackSlot` in each allocated slice is checked with `TrackerAndFusion.AssertTrackInvariants`: finite, symmetric, positive-definite CV/CA covariance matrices and finite positive IMM mode probabilities summing to 1.

### Kernel and world detection/outcome bounds

`TrackerAndFusion.MaxTracks` remains `256` and caps only the `tracks` span. `TrackerAndFusion.Step` accepts track spans of `0..256` entries and throws `ArgumentOutOfRangeException` above `256`; `TrackerConfig.MaxTracks` is validated as raw `0..256` as above. `Step` does not cap `outcomes.Length` at `MaxTracks` or at any other fixed value: outcomes are caller-bounded, each outcome is scanned in order, and only accepted outcomes are associated or used for initiation. Kernel scratch is bounded by `MaxTracks` and fixed exact-component bounds, independent of the outcome count: `trackToOutcome` is an `int[nTracks]` (`<= 1 KiB`), assigned accepted outcomes are tracked in a fixed `512`-entry open-addressed table (`2 KiB`), and the bounded component/assignment scratches peak at 14,337 bytes total kernel stack, so there is no stack allocation proportional to `outcomes.Length` and no heap allocation. Association is the global maximum-cardinality/minimum-total-cost GNN described under [Global GNN association](#phase-3d-tracker-and-fusion): connected components with at most 32 tracks and 32 detections run exact Hungarian over a local matrix of at most 32x32 gated costs plus dummy columns; larger components use the deterministic legacy iterative greedy fallback (`O(componentTracks * nOutcomes * min(componentTracks, assigned))`) restricted to that component. No outcome-sized cost matrix or outcome-sized stack scratch is stored, and every accepted outcome is still scanned in original index order. In `SimWorld`, `MaxRfTargetsPerStep` is `entityCapacity` (the per-dwell target-descriptor pools `rfTargetPool` and `sarhTargetScratch` have `entityCapacity` entries) and `MaxRfDetectionsPerStep` is `Math.Max(16, entityCapacity * 4)` (the size of `rfDetectionScratch` and `rfCcmOutcomeScratch`; `busCap` is `Math.Max(16, entityCapacity * 4)` as well). A dwell emits at most one detection per detected target plus at most one HOJ strobe, so world detections and accepted CCM outcomes never exceed `MaxRfDetectionsPerStep`, and there is no fixed 256-outcome cap. Both bounds are `0` outside a multi-body world.

## Radar mode profiles

Radar mode profiles let one `role: radar` asset carry an ordered set of per-mode waveforms and optional per-mode receiver/front-end/CCM processing overrides, selected for each scheduled dwell from the dwell mode and an explicit command PRF override. `RadarDefinition.ModeProfiles` is empty by default, so existing single-waveform assets, legacy packs and all current reference radars keep only their base configuration. The aperture is always the base `RadarDefinition.Aperture`, and the tracker is always the base `RadarDefinition.Tracker`; profiles carry neither aperture nor tracker overrides. Automatic geometry/aspect-driven PRF switching or HPRF/MPRF bar interleaving is not implemented ([known issue 10](Tasks/KNOWN_ISSUES.md)); selection is only the authored lookup below plus `RadarCommand.OverridePrfRegime`.

### C# profile contracts

```csharp
using SimCore.Contracts;

namespace SimCore;

public readonly struct RadarModeProfile
{
    public RfRadarMode Mode { get; init; }
    public WaveformConfig Waveform { get; init; }
    public bool HasReceiverOverride { get; init; }
    public RfReceiverSpec Receiver { get; init; }
    public bool HasFrontEndOverride { get; init; }
    public FrontEndConfig FrontEnd { get; init; }
    public bool HasCcmOverride { get; init; }
    public CcmConfig Ccm { get; init; }
}

public readonly struct ResolvedRadarProfile
{
    public int ProfileIndex { get; init; }
    public WaveformConfig Waveform { get; init; }
    public RfReceiverSpec Receiver { get; init; }
    public FrontEndConfig FrontEnd { get; init; }
    public CcmConfig Ccm { get; init; }
}
```

`RadarModeProfile`, `ResolvedRadarProfile`, `RadarDefinition`, `WaveformConfig`, `FrontEndConfig` and `CcmConfig` are declared in `SimCore`; `RadarCommand`, `RfRadarMode`, `RfPrfRegime`, `RfReceiverSpec` and `RfReceiverRole` are declared in `SimCore.Contracts`. `RadarDefinition` exposes:

```csharp
public const int MaxModeProfiles = 32;
public ReadOnlySpan<RadarModeProfile> ModeProfiles { get; }
public RadarDefinition WithModeProfiles(ReadOnlySpan<RadarModeProfile> profiles);
public ResolvedRadarProfile ResolveProfile(RfRadarMode mode, bool overridePrf, RfPrfRegime prfRegime);
public ResolvedRadarProfile ResolveProfileByIndex(int profileIndex);
```

- `ModeProfiles` is empty for every `RadarDefinition` built through the existing constructor. `WithModeProfiles` validates and copies the supplied entries in authored order and returns a new `RadarDefinition` retaining the base aperture, waveform, receiver, tracker, front-end and CCM. Passing an empty span yields an empty profile list (base only).
- The list holds at most `MaxModeProfiles = 32` entries structurally. Each entry must have a defined `RfRadarMode`; `Waveform` must pass `WaveformEmitter.ValidateWaveform` (the same rules as the base waveform, including non-reserved waveform kinds, valid band/ECCM bits and the non-CW duty bound `PulseWidthS * PrfHz <= 1`); a receiver override (`HasReceiverOverride`) must be a valid `RfReceiverSpec` with `Role == RfReceiverRole.TwoWayRadar`; a front-end override (`HasFrontEndOverride`) must pass `FrontEndConfig.ValidateConfig`; a CCM override (`HasCcmOverride`) must pass `CounterCountermeasureGate.ValidateConfig`. `(Mode, Waveform.PrfRegime)` must be unique across the list; there are seven `RfRadarMode` values and four `RfPrfRegime` values, so only 28 distinct pairs exist and at most 28 semantically valid profiles can be authored even though the structural count cap is 32. `WithModeProfiles` reports invalid entries with `ArgumentOutOfRangeException` and duplicate pairs with `ArgumentException`; it copies the validated entries into private storage.
- `ModeProfiles`, `ResolveProfile` and `ResolveProfileByIndex` allocate no heap memory. `ModeProfiles` is a read-only span over the validated authored order stored by `WithModeProfiles`.

**Resolution precedence.** `ResolveProfile(mode, overridePrf, prfRegime)` returns a `ResolvedRadarProfile`:

1. If `overridePrf` is `true`, scan `ModeProfiles` in authored order for the first entry with `Mode == mode` and `Waveform.PrfRegime == prfRegime`; return that entry if found.
2. If `overridePrf` is `false`, scan `ModeProfiles` in authored order for the first entry with `Mode == mode`; return that entry if found.
3. If the scan finds no match, return the base profile: `ProfileIndex = -1`, `Waveform = RadarDefinition.Waveform`, `Receiver = RadarDefinition.Receiver`, `FrontEnd = RadarDefinition.FrontEnd`, `Ccm = RadarDefinition.Ccm`. With `overridePrf == true`, a mode that has profiles only for other PRF regimes still falls back to the base profile; it does not select another PRF of that mode.

For an authored entry `i`, the resolved view has `ProfileIndex = i`, `Waveform = entry.Waveform`, and each processing stage from the entry only when its matching `Has*Override` flag is set; otherwise that stage is inherited from the base radar. `ResolveProfileByIndex(-1)` returns the base profile; an index in `0..ModeProfiles.Length-1` returns that authored entry with the same inheritance rules. Any other index (including `0` when the list is empty, values below `-1`, or values at or above `ModeProfiles.Length`) throws `ArgumentOutOfRangeException`.

### `RadarCommand`, state hash and schema `18`

- `RadarCommand` gains `public bool OverridePrfRegime { get; init; }` (default `false`) and `public RfPrfRegime PrfRegime { get; init; }`, positioned after `OverrideAzimuthHalfWidth` and before `DesignatedTrackId`. When `OverridePrfRegime` is `false`, `PrfRegime` is ignored for profile selection and is not validated; when it is `true`, `PrfRegime` must be a defined `RfPrfRegime` member.
- `SimWorld.SetRadarCommand` validates the command as before and additionally rejects an undefined `PrfRegime` only when `OverridePrfRegime` is `true`, throwing `ArgumentOutOfRangeException`. Under `SIM_INVARIANTS`, `CheckRfInvariants` checks the same condition for every mounted radar and throws `InvalidOperationException` on failure. `CopyRfTo` copies the radar command array, preserving both new value fields; `RadarCommand` remains blittable.
- `SimWorld.WriteRfHash` now writes `OverridePrfRegime` (bool byte) and `PrfRegime` (byte) for each occupied slot carrying a radar, immediately after `OverrideAzimuthHalfWidth` and before `DesignatedTrackId`. The rest of the radar command, aperture state, `nextTrackId` and arena fields follow in their existing order (see [State hash and snapshot schema `18`](#state-hash-and-snapshot-schema-18)).
- `MultiBodySchemaVersion` moves `17 -> 18`; existing snapshot schema assertions are updated `17 -> 18`. The schema number and the two extra command bytes change the multibody hash stream for radar-bearing worlds even when every command leaves `OverridePrfRegime` at its default `false`. Radar pack bytes, the config-set hash and the `monte-carlo-pk` digest do not change.

### YAML `mode_profiles` for `role: radar`

The YAML authoring contract is in [SENSOR_SCHEMA](SENSOR_SCHEMA.md#role-radar). For `role: radar`, `mode_profiles` is an optional root sequence; omitting it means no profiles and emits no section `21`. The required top-level keys `aperture`, `waveform`, `receiver` and `tracker` are unchanged.

- Each entry is a mapping with required `radar_mode` and `waveform`, optional `receiver`, `front_end` and `ccm`, and no other keys. `radar_mode` accepts exactly the lowercase strings `rws`, `vs`, `tws`, `sam`, `stt`, `acm` and `ram` (mapping to `RfRadarMode`); any other value or casing is rejected. Unknown keys anywhere in the entry or nested mappings are rejected via `Fields.Finish`.
- `waveform` is a required mapping with the same keys and validation as the root `waveform`. A present `receiver` must be a complete receiver mapping with the same required keys as root `receiver` and must have `role: two_way_radar`. A present `front_end` or `ccm` mapping may be partial: its omitted fields inherit `FrontEndConfig.LegacyRadarDefault` or `CcmConfig.LegacyRadarDefault`, exactly like the canonical legacy root defaults, and the presence of the key marks that stage overridden. Omitting the whole `front_end` or `ccm` key inherits the base radar's effective stage configuration instead.
- Each of the four nested `waveform`, `receiver`, `front_end` and `ccm` mappings accepts either its inline mapping or a modular reference mapping `ref:` plus optional `override:` to a component of frozen type `rf_waveform`, `rf_receiver`, `rf_front_end` or `rf_ccm` respectively (see [Modular YAML component composition](#modular-yaml-component-composition)). References resolve at bake time and produce bytes identical to the equivalent inline mapping. `radar_mode` and the profile entry itself are not allowlisted component fields and cannot be references.
- An explicit empty sequence (`mode_profiles: []`), more than 32 entries, an undefined mode, a duplicate `(radar_mode, waveform.prf_regime)` pair, an invalid or reserved waveform, an invalid non-CW duty (`PulseWidthS * PrfHz > 1`), an invalid receiver or non-`two_way_radar` receiver override, and invalid front-end or CCM overrides are rejected at bake time. Multiple entries for one mode are valid only with distinct PRF regimes (for example `rws` with `mprf` and `rws` with `lprf`); the pair is what must be unique even when waveforms differ. The 32-entry structural cap is therefore never binding on valid data: seven modes × four PRF regimes give only 28 distinct pairs, so at most 28 valid entries can pass unique-pair validation.
- `ConfigBaker.Bake` round-trips each baked radar pack through `SimDef.Load`, so a pack carrying section `21` is re-parsed and its profile semantics are validated before baking returns.

### Binary radar section `21`

Section `21` is role-local to `Radar` and optional. Emit it only when `ModeProfiles.Length > 0`; it follows the lower optional radar sections in strictly increasing id order and is the next unused id after `20`. Omission keeps single-waveform and legacy packs byte-identical.

| Field | Encoding |
| --- | --- |
| Section header | id `21` (`u16`), `flags = 0` (`u16`), `version = 1` (`u16`), reserved `0` (`u16`), payload length (`u32`), as for every section |
| `count` | `u8`, required in `1..32` |
| Per profile: `Mode` | `u8` `RfRadarMode`; undefined mode bytes rejected |
| Per profile: `overrideFlags` | `u8`; `bit0` receiver override, `bit1` front_end override, `bit2` ccm override; bits outside `0x07` (values above `0x07`) are rejected |
| Per profile: `Waveform` | Exact 102-byte `WaveformConfig` encoding (`WriteWaveformConfig`/`ReadWaveformConfig`), the same codec as the base radar definition |
| Per profile: `Receiver` | Present only when `bit0` is set: exactly 77-byte `RfReceiverSpec` encoding |
| Per profile: `FrontEnd` | Present only when `bit1` is set: exactly 74-byte `FrontEndConfig` encoding |
| Per profile: `Ccm` | Present only when `bit2` is set: exactly 57-byte `CcmConfig` encoding |

Profiles are stored and loaded in authored order. Optional override bodies follow the waveform in the fixed order receiver, front-end, CCM according to the bits. All fixed-width fields are little-endian. A profile's payload is `2 + 102` bytes plus `77` for receiver, `74` for front-end and `57` for CCM, so the structural maximum payload length is `1 + 32 * (2 + 102 + 77 + 74 + 57) = 9985` bytes. That 32-entry/9985-byte figure is only the structural upper bound: because `(Mode, Waveform.PrfRegime)` pairs must be unique over seven modes × four PRF regimes, at most 28 semantically valid profiles can exist, so no valid pack can reach the 9985-byte structural maximum. Even with all 28 distinct pairs present and every optional override included, a valid payload is at most `1 + 28 * (2 + 102 + 77 + 74 + 57) = 8737` bytes.

Loading rules:

- An absent section means `ModeProfiles` is empty and the radar uses only its base profile.
- A present section is accepted only on role `Radar`; a section `21` on any other role is corrupt and rejected. Wrong flags or version, an empty payload, a count of `0` or above `32`, an undefined mode byte, override flags above `0x07`, truncated reads, or trailing bytes after the declared profile count are rejected with `InvalidDataException`. Existing strictly increasing section-id rules reject duplicate and out-of-order section ids.
- After structural decoding, `SimDef.Load` applies `RadarDefinition.WithModeProfiles`, so invalid waveform rules, a receiver override whose role is not `TwoWayRadar`, invalid front-end or CCM override values, and duplicate `(Mode, PrfRegime)` pairs are rejected as `InvalidDataException` (a semantic validation failure wraps the `ArgumentException`). Invalid profiles therefore cannot reach a live `RadarDefinition`.

### Runtime profile selection

- **Barrier 1 — Radar Emit.** For each scheduled emitting dwell, `SimWorld` resolves `profile = radar.ResolveProfile(dwell.Mode, command.OverridePrfRegime, command.PrfRegime)` from the dwell's mode and the platform's radar command. `WaveformEmitter.Emit` emits `profile.Waveform`. The aperture stays the base `radar.Aperture` (with the existing `OverrideAzimuthHalfWidth` command behavior), and the resolved `profile.ProfileIndex` is stored in per-emitting-radar scratch parallel to the scheduled dwell and bus index.
- **Barrier 4 — Radar Receive, ECCM and Tracker.** For each emitting radar dwell, `SimWorld` calls `radar.ResolveProfileByIndex(storedProfileIndex)` and uses that resolved profile's `Receiver`, `FrontEnd` and `Ccm` for the receive, CCM and tracking path of that dwell. Effective receive characteristics are computed from the profile receiver and the emitted transmission (`FrontEndReceiver.ComputeEffectiveReceiver`), and the emitting dwell's `TrackerAndFusion.Step` call receives that effective receiver's `CenterFrequencyHz`, not the base receiver's. Transmit waveform and receive/processing configuration therefore come from the same selected profile for a dwell. `TrackerAndFusion.Step` still receives the base `radar.Tracker`. Only a radar that did not emit any dwell this tick takes the non-emitting, empty-outcome tracker step, which uses the base `radar.Receiver.CenterFrequencyHz` because no profile was selected for that tick. This preserves the pre-profile two-branch tracker center-frequency behavior while resolving the emitting branch's receiver from the selected profile.
- The base `radar.Waveform` is emitted only when resolution returns `ProfileIndex = -1` (or when a radar has no profiles). Scheduling, aperture state and command mode handling are unchanged. `Command.PrfRegime` is consulted only when `Command.OverridePrfRegime` is `true`.

### Baselines and compatibility

- At the close of the radar mode profiles slice, `verify-configs configs/` was `0x78bf4a1c32afbbb1`; the config-only APG-66 reference addition moved it to `0x14ca2c1a38d0f7b8`, and the later RadarFitter calibration of the APG-66 `[MODEL]` waveform RF losses moved the current hash to `0x0e611e8b752f5590` (fitted MPRF loss at its declared upper bound with a `parameter_hit_bound` warning; LPRF interior); the `monte-carlo-pk` outcome digest remains `0x6d20f4d89a5dd4c9`.
- No pre-existing asset under `configs/` was modified by radar mode profiles: every existing radar pack, including the Cold War and Modern single-waveform reference radars, stayed byte-identical and emits no section `21`; the radar, RWR and EW-pod pack bytes for assets without `mode_profiles` are unchanged. The only later addition is `configs/radars/an-apg-66.yaml` plus its `configs/components/radar/apg66/` components, which bakes to the one new pack `radars/an-apg-66.simdef`. All 14 older packs are still byte-identical.
- Radar-bearing multi-body worlds use schema `18` and a changed hash stream as described above. Asset pack hashing, config-set hashing and Pk outcome hashing are unaffected by the command-stream schema change.

## Multi-Body SoA SimWorld Architecture Rules

See also [Sensor Unification](design/SENSOR_UNIFICATION.md). The following three architectural rules are locked for the post-Phase 3 Multi-Body Fixed-Capacity SoA `SimWorld` integration:

1. **Decoupled sensor/EW assets:** Radar, RWR, and EW pods remain standalone `.simdef` config roles (`role: radar`, `role: rwr`, `role: ew_pod`) referenced by platform mount slots on airframes, SAMs, and missiles, while `RcsProfile` stays on the physical body asset (`airframe`, `ordnance`, `ballistic`).
2. **Strict RF causality (no spooky action at a distance):**
   - `SimWorld` schedules flat span phases across the shared `RfEmission` bus; no entity may read another entity's internal tracker, lock, or radar state.
   - Stateful DRFM repeaters (`RGPO`/`VGPO` capture $\rightarrow$ walk-off $\rightarrow$ dump) advance a per-entity `EwJammerState` driven solely by what that platform's own `FrontEndReceiver.EvaluateRwrEsm` physically intercepted on the `RfEmission` bus, then publish `DrfmRepeater` emissions back onto the bus.
   - Active Phase 2H chaff clouds act strictly as passive scatterers (feeding the passive scatterer / `PassiveReturn` RF path from their own ballistic state and bloom curve), never querying radars.
3. **Minimal control surface, no UI yet:**
   - Platform radars are driven via a small blittable `RadarCommand` struct alongside `PlayerInput` (`PowerOn`/silent, `RfRadarMode`, azimuth/bar sector, elevation tilt, designated track ID).
   - Scope/HUD/RWR display snapshots and UI rendering remain deferred; verify the SoA loop with headless multi-entity closed-loop tests first.

## Slice 3E-1 Core SoA `SimWorld` & Multi-Body Lethality

```csharp
namespace SimCore.Contracts;

public enum SimEntityKind : byte { None = 0, Airframe = 1, Ordnance = 2, Ballistic = 3 }
```

- `SimWorld.CreateMultiBody(double dt, ulong seed, int entityCapacity, int eventCapacity, ulong configSetHash, int? trackPoolCapacity = null)` creates a fixed-capacity multi-body SoA world indexed by generational `EntityHandle` (`0 <= handle.Index < entityCapacity`); the optional trailing `trackPoolCapacity` sizes the pooled `TrackSlot` arena ([Per-radar track capacity and pooled `TrackSlot` arena](#per-radar-track-capacity-and-pooled-trackslot-arena)).
- Slot-indexed SoA arrays store `SimEntityKind`, `FlightState`/`PlayerInput`/`SubsystemKills`, `OrdnanceState`/`OrdnanceGuidanceState`/`OrdnanceTrackEstimate`/`WarheadParameters`, and `BallisticState` without per-tick heap allocations (`0 B` / `0 Gen-0` warmed ticks).
- Deterministic slot iteration (`0 .. capacity - 1`) steps kinematics, captures segment start/end positions/velocities, and runs `ResolveFuzesAndLethality` across active armed ordnance vs. live airframes via `TerminalLethality.Evaluate` (skipping only the owning aircraft `owner` handle while it remains live, unconditionally for the whole flight; there is no faction-based IFF bypass, so any other armed airframe including a same-faction wingman can be hit. Time- or separation-distance-limited owner/arming gating is not implemented here and remains part of the separate warhead-arming work #7/R3-C.), applying `SubsystemKills` and queuing despawns, causal events (`FuzeTriggered`, `SubsystemDisabled`, `EntityDestroyed`), and optional failure replays (`SetFailureReplayStream`) for Phase 6 commit in `FlushLifecycleAndLog`.
- `CloneForScratch`, `ComputeStateHash`, and `#if SIM_INVARIANTS` sweeps cover all occupied SoA slots while preserving bit-exact backward compatibility for single-body `SimWorld` modes.

## Slice 3E-2 Decoupled Sensor/EW `.simdef` Assets & Body `RcsProfile`

- `SimDefRole`: `Radar = 7`, `Rwr = 8`, `EwPod = 9`.
- `SensorMountKind : byte`: `Radar = 1`, `Rwr = 2`, `EwPod = 3`.
- Standalone `.simdef` binary section `id == 1` (`flags = 1, version = 1`, little-endian):
  - Binary block layouts:
    - `RfAntennaPattern` (24 bytes): `double MainlobeGainLin, double SidelobeGainLin, double HalfBeamwidthRad`.
    - `RfReceiverSpec` (77 bytes): `byte Role` (`RadarDefinition` requires `TwoWayRadar`; `RwrDefinition` and `EwPodDefinition` require `OneWayIntercept`), `uint Passband` (validated `<= 0xFFFF`, `RfBand`), `byte Coherence`, `byte AngleTracker`, `byte Steering`, `byte Polarization`, `uint EccmFlags` (validated `(raw & ~0x7FFu) == 0`), `double CenterFrequencyHz`, `double BandwidthHz`, `double NoiseFigureLin`, `double MinDetectableSignalW`, `double SystemLossLin`, `RfAntennaPattern Antenna`.
    - `ApertureConfig` (101 bytes): `byte Steering`, `byte AngleTracker`, `RfAntennaPattern Antenna`, `double AzimuthHalfWidthRad`, `double ElevationHalfWidthRad`, `byte BarCount`, `double MechanicalSlewRateRadps`, `double DwellBudgetSPerSec`, `ushort TotalTrModules`, `double NominalDwellS`, `double RamDwellS`, `double SearchRateHz`, `double TrackRateHz`, `double TerminalSttRateHz`.
    - `WaveformConfig` (102 bytes): `uint Band` (validated `<= 0xFFFF`), `byte WaveformKind`, `byte Coherence`, `byte PrfRegime`, `byte Polarization`, `uint EccmFlags` (validated `(raw & ~0x7FFu) == 0`), `double CenterFrequencyHz`, `double BandwidthHz`, `double PrfHz`, `double PulseWidthS`, `ushort HopSetSize`, `double PeakPowerW`, `double SystemLossLin`, `RfDeceptionParams` (`5 * double`: `RangeOffsetM`, `DopplerOffsetMps`, `AmModDepth`, `CrossEyeGainRatio`, `CrossEyePhaseRad`).
    - `TrackerConfig` (90 bytes): `byte InitM`, `byte InitN`, `double CoastThresholdS`, `double DropThresholdS`, `double GateGamma`, `double DefaultAngleRangeM`, `double AccelDecayTauS`, `ImmModelParams` (`6 * double`). This fixed `WriteTrackerConfig` definition payload is unchanged by per-radar track capacity or tracker tiers: `max_tracks` is not written here but carried in optional radar section `18` (see [Per-radar track capacity and pooled `TrackSlot` arena](#per-radar-track-capacity-and-pooled-trackslot-arena)), and the tracker tier/gains are not written here but carried in optional radar section `20` (see [Radar tracker tiers](#radar-tracker-tiers-audit-9)).
    - `EwJammerParams` (48 bytes): `double CaptureTimeS`, `double RangeWalkOffRateMps`, `double VelocityWalkOffRateMps2`, `double MaxRangeOffsetM`, `double MaxVelocityOffsetMps`, `double DumpDurationS`.
  - `SimDefRole.Radar` (`RadarDefinition`): `ApertureConfig` + `WaveformConfig` + `RfReceiverSpec` + `TrackerConfig` (370 bytes), plus optional role-local section id `14` (flags=0, version=1, 131 bytes: eight LE `f64` Pfa, MLC half-width, blind-speed half-width, monopulse slope, glint, look-down σ0, chaff RCS, origin altitude; `int32` CFAR half-cells; `int32` non-coherent integrations; `u8` bypass-coherent; `u8` bypass-CFAR; seven LE `f64` CCM thresholds SLB/SLC/leading-edge gate/range-rate tol/conical AM sensitivity/cross-eye scale/phase tol; `u8` bypass-CCM; flag bytes strict 0/1) mapped to `RadarDefinition.FrontEnd`/`RadarDefinition.Ccm`; absent section defaults to `FrontEndConfig.LegacyRadarDefault`/`CcmConfig.LegacyRadarDefault` and keeps legacy packs byte-identical. Optional role-local section id `18` (flags=0, version=1, 4 bytes: LE signed `int32` `max_tracks` in `[1, 256]`) carries per-radar track capacity only when the resolved capacity differs from 16; absent means 16, explicit 16 emits nothing (byte-identical to omission), and a section `18` on a non-radar role is rejected (see [Per-radar track capacity and pooled `TrackSlot` arena](#per-radar-track-capacity-and-pooled-trackslot-arena)). Optional role-local section id `20` (flags=0, version=1, 17 bytes: `u8` `RadarTrackerKind`, LE `f64` `AlphaGain`, LE `f64` `BetaGain`) carries the tracker tier only when `Kind != ImmKalman` (`AlphaBeta` writes resolved gains; `RawBlip` writes `0.0`/`0.0`); absent means `ImmKalman`/`0.0`/`0.0`, and a section `20` on a non-radar role or with kind `ImmKalman`/undefined is rejected. Encoded `AlphaBeta` gains must each be concrete and finite in `(0, 1]` (raw `0.0` is not a wire sentinel; both-zero and partial-zero pairs are rejected); encoded `RawBlip` gains must be exactly `0.0`/`0.0` (see [Radar tracker tiers](#radar-tracker-tiers-audit-9)). Optional role-local section id `21` (`flags=0`, `version=1`, variable payload up to 9985 bytes: `u8` count in `1..32`, then per profile `u8` mode, `u8` override flags, exact 102-byte `WaveformConfig`, and in bit order optional 77-byte `RfReceiverSpec`, 74-byte `FrontEndConfig` and 57-byte `CcmConfig`) carries per-mode profiles only when `mode_profiles` is authored; absent means empty profiles, a section `21` on a non-radar role or with wrong flags/version/length/count/mode/override flags or invalid profile semantics is rejected (`InvalidDataException`), and existing packs without it remain byte-identical (see [Radar mode profiles](#radar-mode-profiles)).
  - `SimDefRole.Rwr` (`RwrDefinition`): `RfReceiverSpec` (77 bytes), plus optional section id `9` (flags=0, version 1, 17 bytes: `f64 min_elevation_rad`, `f64 max_elevation_rad`, `u8 has_elevation_measurement`) mapped to `Coverage` and optional section id `10` (flags=0, version 1, 24 bytes: three `f64`: frequency sigma Hz, relative bandwidth sigma, relative PRI sigma) mapped to `Quality`; absent coverage means `RwrCoverage.FullSphere`, absent quality means `RwrMeasurementQuality.Ideal`, and legacy packs remain byte-identical.
  - `SimDefRole.EwPod` (`EwPodDefinition`): `RfReceiverSpec` + `WaveformConfig` + `EwJammerParams` (227 bytes), plus optional section id `10` (flags=0, version 1, 24 bytes: frequency sigma Hz, relative bandwidth sigma, relative PRI sigma) mapped to `Quality` (absent means `RwrMeasurementQuality.Ideal`) and optional section id `12` (flags=0, version 1, 41 bytes: `f64 field_of_view_half_angle_rad`, `f64 hold_timeout_s`, `u8 receive_while_transmitting` strict 0/1, three `f64` Tx antenna `MainlobeGainLin, SidelobeGainLin, HalfBeamwidthRad`) mapped to `EwPodLimits Limits`; absent limits mean `EwPodLimits.Legacy(receiver)` = `(pi, true, 0.5, receiver.Antenna)` and legacy packs remain byte-identical.
- Optional body sections on `Airframe`, `Ordnance`, and `Ballistic` (omitted when absent in YAML so existing `configs/` bytes and `ConfigSetHash` remain unchanged):
  - Section `id == 4` (`flags = 1, version = 1`, 24 bytes): `RcsProfile` (`double NoseRcsM2, double BeamRcsM2, double TailRcsM2`, each finite and `> 0`).
  - Section `id == 5` (`flags = 1, version = 1`, `length >= 4` bytes): `SensorMountSpec[]` (`uint count`, then per mount: `byte kind`, `uint utf8ByteLen` + UTF-8 `assetPath`, `Vec3d offsetBodyM` (`3 * double`), unit `Quatd mountToBody` (`4 * double`)). Zero-length section 5 payloads are rejected.
  - Section `id == 6` on `Ballistic` (`flags = 1, version = 1`, 8 bytes): chaff bloom `double PeakRcsM2` (finite `> 0`, `BallisticKind.Chaff` only).
  - Section `id == 7` on `Ballistic` (`flags = 0` optional, `version = 1`, exactly 64 bytes = 8 little-endian `double`): chaff obscuration `(InitialRadiusM, MaxCloudRadiusM, BloomTimeS, ExtinctionCrossSectionM2PerKg, BandExtinctionScale, ResonanceFrequencyHz, ResonanceHalfWidthHz, DopplerSpreadMps)`; `BallisticKind.Chaff` only, validated on load. Written only when the YAML `chaff_obscuration:` block is present, so existing packs and `ConfigSetHash` are unchanged.
  - Section `id == 13` on `Ordnance` (`flags = 0` optional, `version = 1`, 57 bytes = seven little-endian `double` `SlbGuardRatioLin, SlcNullDepthLin, LeadingEdgeRangeGateM, RangeRateConsistencyTolMps, ConicalScanAmSensitivityRad, CrossEyeAngleScaleRad, CrossEyePhaseAnomalyTolRad` + one strict 0/1 `u8` `BypassCcmGates`): per-SARH-seeker CCM thresholds from optional YAML `seeker.ccm:`; valid only alongside SARH seeker section 7; absent mapping keeps legacy packs byte-identical and defaults to `SarhSeekerKernel.DefaultCcmConfig`.
  - Section `id == 11` on `Airframe` (`flags = 0` optional, `version = 1`, 1 byte): `RfTargetPropulsionKind` target radar class from optional root YAML `propulsion_kind: unknown|piston_propeller|jet|none` (alias `piston`); `missile`/`chaff`/unknown strings rejected at bake. Absent mapping -> `Unknown` and legacy airframe packs byte-identical; `AirframeDefinition.PropulsionKind` is preserved through With-copies and feeds world airframe `RfTargetDescriptor.PropulsionKind` (ordnance -> Missile, ballistic -> None, resolved chaff -> Chaff).
- `SimDefSet.VerifySensorMounts()` validates that every `SensorMountSpec` on loaded `Airframe`, `Ordnance`, and `Ballistic` definitions resolves to an existing `Radar`, `Rwr`, or `EwPod` entry in the same `SimDefSet` with matching role. `ConfigBaker.VerifyDirectory` runs `VerifySensorMounts()` automatically.

## Slice 3E-3 Causal RF Bus Orchestrator, `EwJammerState`, & Closed-Loop Combat

- **Controls & State Contracts (`SimCore.Contracts`):**
  - `RadarCommand`: blittable per-platform command (`PowerOn`, `Mode`, `AzimuthCenterRad`, `ElevationTiltRad`, `AzimuthHalfWidthRad`, `OverrideAzimuthHalfWidth`, `OverridePrfRegime`, `PrfRegime`, `DesignatedTrackId`, `DesignatedTargetHint`). `OverridePrfRegime` defaults to `false`; when true, `PrfRegime` selects the matching authored `(Mode, PrfRegime)` mode profile or falls back to the base waveform (see [Radar mode profiles](#radar-mode-profiles)).
  - `EwJammerPhase : byte` (`Idle = 0, Capture = 1, WalkOff = 2, Dump = 3, Cooldown = 4`) and blittable `EwJammerState` (`Phase`, `PhaseElapsedS`, `TimeSinceInterceptS`, `LatchedBand`, `LatchedCenterFreqHz`, `LatchedBandwidthHz`, `LatchedThreatDirWorld`, `ActiveDeception`). `LatchedEmitter` identity was removed in R2-D-7 (multibody snapshot/hash schema `14` at B24, `15` at B34, `16` since B37, `17` with the pooled track arena, current `18` with radar mode profiles); EW state stores only measured RF/bearing/deception observables.
- **Strict Barriered Causal RF Tick (`SimWorld.AdvanceSteps`, `0 B` / `0 Gen-0` warmed):**
  1. **Radar Emit:** Live platforms with mounted `RadarDefinition` and `RadarCommand.PowerOn` run `ApertureScheduler.Step`, resolve each emitting dwell's `RadarModeProfile` from `dwell.Mode` and `RadarCommand.OverridePrfRegime`/`PrfRegime` (storing its `ProfileIndex`), and run `WaveformEmitter.Emit` with that profile's `Waveform` onto the shared `RfEmission` bus.
  2. **EW Pod Emit:** Live platforms with mounted `EwPodDefinition` and `EwJammerState.Phase is Capture or WalkOff` emit onto the shared `RfEmission` bus using their current `ActiveDeception` (1-tick causal delay from prior intercepts).
  3. **RWR / EW Intercept & Jammer Advance:** Live platforms with `RwrDefinition` or `EwPodDefinition` filter `RfEmission` bus (excluding `e.Emitter == self`) via `RfCulling.FilterEmissions` -> `FrontEndReceiver.EvaluateRwrEsm`, and advance local `EwJammerState` strictly from those intercepts (`EwJammerKernel.Step`).
  4. **Radar Receive, ECCM & Tracker:** Emitting radars use the resolved mode profile (`ResolveProfileByIndex` of the `ProfileIndex` stored at emit) for `Receiver`, `FrontEnd` and `Ccm`, filter 1-way jamming (`RfCulling.FilterEmissions`, excluding self) and 2-way targets (`RfCulling.FilterTargets`) -> `FrontEndReceiver.EvaluateRadarTargets` -> `CounterCountermeasureGate.Evaluate` -> `TrackerAndFusion.Step` with the base `radar.Tracker` (each radar's resolved-capacity slice of the pooled `TrackSlot` arena; `16` tracks by default, up to `256` when `tracker.max_tracks` configures it) and that emitting dwell's resolved effective receiver center frequency. Only non-emitting, empty-outcome coast steps (no dwell emitted that tick) use the base receiver center frequency.
  5. **Ordnance Track Update:** Live guided ordnance bound to a launcher track (`BindOrdnanceToLauncherTrack`) or active onboard seeker updates its `OrdnanceTrackEstimate` strictly via `TrackerAndFusion.QueryOrdnanceTrackEstimate(trackId, simTimeS)` (never ground-truth target state).
- **Canonical Chaff Path (Slice 3F-1 — Unified Extinction + Single-Owner Resolution-Cell Partitioning, Zero Double-Counting):**
  - **Cloud snapshot:** at the start of each sensor tick `SimWorld` rebuilds a preallocated `ChaffCloudDescriptor[]` scratch from active `BallisticKind.Chaff` entities (`bs.Active && bs.Intensity > 0`): `PositionM`, `VelocityMps`, `RadiusM = def.EvaluateCloudRadiusM(FlightTimeS)`, `EffectiveRcsM2 = PeakRcsM2 * bs.Intensity` (or `0` without peak RCS), `ExtinctionCoeffPerM = def.EvaluateChaffExtinctionCoeffPerM(FlightTimeS, bs.Intensity)`, plus resonance/spread from `def.Obscuration`. Scratch only: rebuilt each tick, never hashed or copied; `#if SIM_INVARIANTS` validates finiteness, nonnegativity and bloom-radius bounds.
  - **Resolution cell:** for each emitting radar dwell, non-chaff targets (airframes, RCS ordnance, non-chaff RCS ballistics) are built first. The cell is `RangeHalfWidthM = c / (4 * max(tx.BandwidthHz, rx.BandwidthHz))` (half of `c / (2B)`), `AngleHalfWidthRad = radarTx.Antenna.HalfBeamwidthRad`, and, for `CoherentPulseDoppler` receivers only, `DopplerHalfWidthHz = 1 / max(1e-6, dwell.DwellS)` widened by `2 * DopplerSpreadMps / lambda`; `CoherentIntegrationTimeS` carries the coherent CPI (`dwell.DwellS`, clamped to at least `1e-6` s) and is ignored for non-coherent reception. In-cell dipole resonance is `ResonanceLin(c / WavelengthM, cloud.DesignFrequencyHz, cloud.ResonanceHalfWidthHz)` evaluated at the cell carrier; the `Band` field is retained metadata and does not scale in-cell RCS.
  - **Single-owner partition:** `ChaffObscuration.PartitionInCellRcsM2` attributes each positive-RCS cloud that falls inside one or more non-chaff target cells to the nearest in-cell target only (minimum normalized range/angle/Doppler distance, deterministic lowest-index tie-break) and adds `EffectiveRcsM2 * resonance(c / WavelengthM) * decorrelation` to that target's `RfTargetDescriptor.InCellChaffRcsM2`. For coherent reception with positive `CoherentIntegrationTimeS` and `DopplerSpreadMps`, `decorrelation = min(1, 1 / (1 + 2 * DopplerSpreadMps * CoherentIntegrationTimeS / lambda))`; otherwise it is `1.0`, so non-coherent chaff keeps its full coherent gain of `1.0`. A cloud in no target's cell is returned as a resolved index and emitted as an independent `RfTargetDescriptor` scatterer (`PositionM = cloud.PositionM`, `VelocityMps = cloud.VelocityMps`, `BodyToWorld = identity`, isotropic `RcsProfile`, `PhysicalLengthM = CaliberM`, `SwerlingCase = 1`, `InCellChaffRcsM2 = 0`). Resolved chaff has effective RCS `EffectiveRcsM2 * ResonanceLin(c / WavelengthM, DesignFrequencyHz, ResonanceHalfWidthHz)`; because `RfMath.QueryRcsM2` applies the aircraft-style `BandResonanceMultiplier` to any `RcsProfile`, `SimWorld` divides the isotropic profile by that multiplier so the RF path evaluates exactly the dipole-resonant resolved RCS. A zero-RCS cloud (`EffectiveRcsM2 == 0`) or a zero-resonance cloud is never in-cell interference and never a descriptor; it only contributes path extinction. A cloud is never both in-cell and resolved on the same dwell.
  - **Receiver:** `FrontEndReceiver.EvaluateRadarTargetsCore` adds `t.InCellChaffRcsM2 + config.ChaffInCellRcsM2` as the same-cell chaff RCS (the legacy scalar is kept for direct kernel/Pk-style callers; `DefaultFrontEndConfig.ChaffInCellRcsM2` remains `0.0` in world ticks). In-cell chaff power uses the target's range, mainlobe/scan gains, `totalLoss` (which already carries `L_chaff^2`) and full coherent processing gain; it is additive interference in SINR/Pd/Cramér-Rao, never a detection by itself. Both fields are validated finite and nonnegative.
  - **Dispenser & causal event:** `SimWorld.DispenseChaff(assets, ballisticKey, atmosphereKey, parent, out firstCloud, cloudCount = 1, releaseSpanS = 0.0, in ejectionVelocityBodyMps = default, applyDispersion = false)` returns `int` clouds spawned. Cloud `i` of `N` (`fraction = N == 1 ? 0 : i / (N - 1)`) is released at `parentPos - parentVel * (fraction * releaseSpanS)` with velocity `parentVel + Rotate(parentBodyToWorld, ejectionVelocityBodyMps)` and a fresh `BallisticState(FlightTimeS = 0, Active = EvaluateActive(0), Intensity = EvaluateIntensity(0))`, owned by `parent` with its faction. Each cloud appends one `CausalEvent { Tick = Tick, Code = EventCode.ChaffDeployed, Reason = ReasonCode.None, Subject = parent, Target = cloud }` to the world event ring. `cloudCount` must lie in `[1, 16]`; all keys, kind, parent liveness/kinematics, finite arguments, free entity capacity and free event-ring capacity are validated before the first spawn, so a failed call leaves entities, RNG streams, events and `ComputeStateHash` untouched. The dispenser adds no persistent state; dispensed clouds are ordinary ballistic entities and events are already hashed. (The dispenser itself did not change the multi-body schema from `12`; the Phase 3F SARH state later bumps it to `13`.) Repeated calls across ticks build a corridor.

### Slice 3F-1 kernel contract (`SimCore/ChaffObscuration.cs`, namespace `SimCore`)

```csharp
public readonly record struct ChaffObscurationParameters(
    double InitialRadiusM, double MaxCloudRadiusM, double BloomTimeS,
    double ExtinctionCrossSectionM2PerKg, double BandExtinctionScale,
    double ResonanceFrequencyHz, double ResonanceHalfWidthHz, double DopplerSpreadMps)
{
    public const int PayloadDoubleCount = 8;
    public const int PayloadBytes = 64;
    public void Validate();
}

public readonly struct ChaffCloudDescriptor
{
    public EntityHandle Cloud { get; init; }            // default for synthetic/harness clouds
    public Vec3d PositionM { get; init; }
    public Vec3d VelocityMps { get; init; }
    public double RadiusM { get; init; }                 // r(t), 0 disables chord extinction
    public double EffectiveRcsM2 { get; init; }          // unbanded PeakRcsM2 * Intensity; 0 = pure obscurant
    public double ExtinctionCoeffPerM { get; init; }     // alpha at cloud centre, 1/m
    public double DesignFrequencyHz { get; init; }       // 0 disables resonance roll-off
    public double ResonanceHalfWidthHz { get; init; }
    public double DopplerSpreadMps { get; init; }
}

public readonly struct ChaffCellSpec
{
    public Vec3d RadarPosM { get; init; }
    public double WavelengthM { get; init; }
    public double RangeHalfWidthM { get; init; }
    public double AngleHalfWidthRad { get; init; }
    public double DopplerHalfWidthHz { get; init; }
    public bool HasDoppler { get; init; }
    public RfBand Band { get; init; }
    public double CoherentIntegrationTimeS { get; init; }
}

public readonly struct ChaffBistaticCellSpec
{
    public Vec3d TransmitterPosM { get; init; }
    public Vec3d TransmitterVelMps { get; init; }
    public Vec3d ReceiverPosM { get; init; }
    public Vec3d ReceiverVelMps { get; init; }
    public double WavelengthM { get; init; }
    public double RangeHalfWidthM { get; init; }
    public double AngleHalfWidthRad { get; init; }
    public double DopplerHalfWidthHz { get; init; }
    public bool HasDoppler { get; init; }
    public RfBand Band { get; init; }
    public double CoherentIntegrationTimeS { get; init; }
}

public static class ChaffObscuration
{
    public const double DefaultMaxOpticalDepth = 60.0;
    public static double ResonanceLin(double frequencyHz, double designFrequencyHz, double halfWidthHz);
    public static void ValidateCloud(in ChaffCloudDescriptor cloud);
    public static double ResolvedChaffRcsM2(double effectiveRcsM2, double frequencyHz, double designFrequencyHz, double halfWidthHz);
    public static double ComputeChaffPathAttenuationLin(
        Vec3d startM, Vec3d endM, double frequencyHz,
        ReadOnlySpan<ChaffCloudDescriptor> clouds,
        double maxOpticalDepth = DefaultMaxOpticalDepth,
        EntityHandle excludeCloud = default);
    public static int PartitionInCellRcsM2(
        ReadOnlySpan<RfTargetDescriptor> nonChaffTargets,
        ReadOnlySpan<ChaffCloudDescriptor> clouds,
        in ChaffCellSpec cell,
        Span<double> inCellRcsPerTarget,
        Span<int> resolvedCloudIndices);
    public static int PartitionInCellBistaticRcsM2(
        ReadOnlySpan<RfTargetDescriptor> nonChaffTargets,
        ReadOnlySpan<ChaffCloudDescriptor> clouds,
        in ChaffBistaticCellSpec cell,
        Span<double> inCellRcsPerTarget,
        Span<int> resolvedCloudIndices);
}
```

- `ResonanceLin`: Lorentzian dipole coupling `1 / (1 + ((f - f0) / halfWidth)^2)`; `f0 == 0` (with any finite nonnegative half-width) disables the roll-off and returns `1.0`. Negative `f0`, negative half-width or nonpositive frequency throw; all arguments are validated.
- `ResolvedChaffRcsM2`: returns `effectiveRcsM2 * ResonanceLin(frequencyHz, designFrequencyHz, halfWidthHz)` after validating a finite nonnegative effective RCS; negative/nonfinite RCS throw and frequency/resonance arguments validate as for `ResonanceLin`.
- `ComputeChaffPathAttenuationLin`: validates every cloud descriptor up front (even if a dense cloud reaches the optical-depth cap early), then returns the loss factor `L >= 1.0`, `L = exp(min(tau_max, sum_i alpha_i * resonance_i(f) * chord_i))`. For each cloud, project the cloud centre onto the infinite segment line, find the two ray-sphere parameters `t_center -/+ sqrt(r^2 - d_perp^2)/|end-start|`, clip both to `[0, 1]`, and set `chord_i = (exit - entry) * |end - start|`; a miss/tangent, a zero-length segment, or an empty clipped interval contributes no chord, and endpoints inside the cloud shorten the chord accordingly. The cloud whose `Cloud` handle equals `excludeCloud` (when nonzero) is skipped. With an empty span, zero extinction coefficient, zero radius, a miss/tangent, or an excluded cloud only, the result is exactly `1.0`; negative/nonfinite descriptors throw. No managed allocation occurs.
- `PartitionInCellRcsM2`: zeroes `inCellRcsPerTarget[0..targets.Length)`; for each cloud with `EffectiveRcsM2 * ResonanceLin(c / WavelengthM, DesignFrequencyHz, ResonanceHalfWidthHz) * decorrelation > 0`, tests range `|R_cloud - R_target| <= RangeHalfWidthM`, angle between radar LOS vectors `<= AngleHalfWidthRad` (skipped when `>= pi`), and when `HasDoppler` `2 * |v_cloud . u_cloud - v_target . u_target| / lambda <= DopplerHalfWidthHz + 2 * DopplerSpreadMps / lambda`. `decorrelation` is `min(1, 1 / (1 + 2 * DopplerSpreadMps * CoherentIntegrationTimeS / lambda))` for coherent (`HasDoppler`) reception with positive integration time and spread, and `1.0` otherwise. In-cell clouds are added to the single nearest target's slot using normalized squared range/angle/Doppler distance (lowest target index wins ties); clouds in no cell are appended as indices to `resolvedCloudIndices`. Returns the resolved count. Zero-RCS clouds are ignored; legacy clouds with `DesignFrequencyHz == 0` have unity dipole coupling at every carrier. `Band` is metadata only and is not used for in-cell scaling. `CoherentIntegrationTimeS` must be finite and nonnegative; zero disables decorrelation for legacy callers. Buffers too small and nonfinite/out-of-range geometry throw.
- `PartitionInCellBistaticRcsM2` (R2-E bistatic chaff cell, B29): same buffer/geometry/target/cloud validation, buffer zeroing, dipole resonance, coherent decorrelation, nearest-owner normalized metric, resolved-cloud indexing and zero-RCS handling as `PartitionInCellRcsM2`, but attribution uses bistatic path range `|(R1c+R2c)-(R1t+R2t)| <= RangeHalfWidthM` with `R1=|p-tx|`, `R2=|p-rx|` (cell expressed in total path length `L=R1+R2`; the SARH world uses half-width `0.5*c/B_eff`, versus monostatic geometric-range `0.25*c/B`, equivalent when tx and rx are collocated), receiver-referenced angle between cloud and target directions from `ReceiverPosM`, and bistatic path-rate Doppler `|pathRate_c-pathRate_t|/lambda <= DopplerHalfWidthHz + 2*DopplerSpreadMps/lambda` where `pathRate = (v-v_tx).u1 + (v-v_rx).u2` with `u1`/`u2` the transmitter/receiver-to-point unit vectors (`u1c,u2c` for cloud and `u1t,u2t` for target). `SimWorld.UpdateSarhOrdnance` builds the cell from the selected illumination (position, velocity, carrier, band, dwell), missile state and seeker receiver, and passes it through the optional `bistaticCell` parameter of `BuildRadarTargetDescriptors`; radar dwells omit it and keep monostatic `ChaffCellSpec`/`PartitionInCellRcsM2`. Resolved chaff descriptors are constructed against the bistatic cell wavelength/band. See `Docs/design/R2E_BISTATIC_CHAFF_CELL.md`.
- `BallisticDefinition.Obscuration` (nullable) plus `EvaluateCloudRadiusM(flightTimeS)` and `EvaluateChaffExtinctionCoeffPerM(flightTimeS, intensity)` expose the per-entity evaluation; non-chaff or non-obscuring definitions return `0.0`. `ChaffObscurationTests` covers analytic attenuation, gating, single-owner/no-double-count, schema round-trip/rejection, Pk alignment and zero allocation; `ChaffWorldTests` covers dispenser events/atomicity, world masking vs resolved false track, two-way world extinction with self-exclusion, snapshot/hash parity and warmed-tick allocation.

## Phase 4A EO/IR environment, signatures and physical flares

This section freezes the public contracts added by slice 4A. Units are linear SI doubles; world is ENU (+X East, +Y North, +Z Up) and aircraft body is FRD (+X Forward, +Y Right, +Z Down). Body attitude uses `FrameRotation.BodyToWorld(yaw, pitch, roll)` and `FrameRotation.Rotate(quaternion, vector)`. All kernels are deterministic, CPU-only and zero-managed-allocation on their evaluation paths.

### Optical horizon split (`WorldServiceContracts.cs`, `OpticalMath.cs`, `PlanarTerrainService.cs`)

```csharp
public enum HorizonModel : byte { RfFourThirds = 0, OpticalGeometric = 1 }

public static class OpticalMath
{
    public const double OpticalEarthRadiusM = 6_371_000.0;
    public const double RfFourThirdsRadiusM = 8_495_000.0;
    public static double ComputeHorizonM(double h1M, double h2M, HorizonModel model);
    public static double ComputeOpticalHorizonM(double h1M, double h2M);
    public static double ComputeRfHorizonM(double h1M, double h2M);
}
```

- `ComputeHorizonM = sqrt(h1*(2R+h1)) + sqrt(h2*(2R+h2))` for geometric altitudes `h >= 0`; nonfinite/negative heights and undefined enum values throw `ArgumentOutOfRangeException`.
- `ITerrainService.RaycastLos(originM, targetM)` remains the legacy RF four-thirds contract and is bit-identical to `RaycastLos(originM, targetM, HorizonModel.RfFourThirds)`. `RaycastLos(..., OpticalGeometric)` uses `R = 6,371 km`; the default interface implementation throws `NotSupportedException` so a custom terrain that has not implemented optical geometry cannot silently use the RF radius. `PlanarTerrainService` implements both with identical arithmetic/order for RF.
- `PlanarTerrainService.Bounds` exposes the baked ENU `TerrainBounds`. EO/IR links and the optical background integrator always select `HorizonModel.OpticalGeometric`; RF/radar culling remains four-thirds.

### Blind EO/IR contracts (`EoIrContracts.cs`, namespace `SimCore.Contracts`)

- `SpectralBand : byte` order: `Uvc=0`, `NearUv=1`, `Swir=2`, `MwirCont=3`, `MwirPlume=4`, `Lwir=5`, `Laser1064=6`, `Laser1540=7`, `Laser10600=8`. `[Flags] SpectralBandMask : ushort` has one bit per band plus `None`, `AllRadiometric` (bands 0-5), `AllLasers` (6-8) and `All`. `SpectralBands.Count == 9`; `ToMask`, `Includes`, `IsRadiometric`, `Validate` reject undefined bands/masks.
- `[InlineArray(9)] SpectralBandValues` is a stack-only nine-double band vector.
- `RadiantPrimitive` is a blind `readonly struct`: `PositionM`, `VelocityMps`, `ProjectedAreaM2`, `RadiusM`, `IsOpaqueSolid`, `IntensitiesWsr` (`W/sr` per band). `GetIntensityWsr`, `TotalRadiometricIntensityWsr`, `WithIntensityWsr` are allocation-free. It contains **no** `EntityHandle`, `EntityKind`, `IsFlare`, `FlareKind`, `AfterburnerOn` or `Faction` field/property (R-01); `VelocityMps` is deliberately allowed for Doppler/kinematics. `RuntimeHelpers.IsReferenceOrContainsReferences<RadiantPrimitive>()` is `false`.
- `OpticalObstruction : byte { None, Horizon, Terrain }`; `BackgroundKind : byte { None, Sky, Terrain, Water, CloudDeck, EarthLimb }`.
- `OpticalPathRequest` is a readonly struct initialised with `FromM`, `ToM`, `Bands` (default `AllRadiometric`), `Target` (`RadiantPrimitive`) and `IfovRad` (default `1e-3`).
- `OpticalPathResult` carries `EvaluatedBands`, `Obstruction`, `Background`, `RangeM`, `HorizonLimitM`, `BackgroundRangeM`, `CloudOpticalDepth`, plus inline arrays `TransmittanceLin`, `PathRadianceWm2Sr`, `BackgroundRadianceWm2Sr`, `SignedContrastIrradianceWm2`, `BackgroundPixelIrradianceWm2` with `Get*` accessors. `OccludedByHorizon`/`OccludedByTerrain` test `Obstruction`. Bands not in the request and all fields on an obstructed link are exactly zero.

### Cloud volume field (`CloudVolumeField.cs`, namespace `SimCore`)

- `CloudVolume` = ENU world AABB `MinM`/`MaxM` plus uniform liquid water content `LwcKgM3` (kg/m^3, finite `> 0`; `Min < Max` each axis). `CloudVolumeField(capacity = 32)` stores a fixed array (`MaxCapacity = 256`); `Add`, `Clear`, `Count`, `Capacity`, `Volumes`, `GetVolume`; a full field throws `InvalidOperationException`. Overlapping volumes add their LWC at a sample point (`SampleLwcKgM3`). `Clear` zeroes populated slots so the state digest is deterministic.
- Spectral mass extinction (`SpecificExtinctionM2PerKg`, m^2/kg of liquid water): UVC/NearUV `160`, SWIR `150`, MWIR_Cont/MWIR_Plume/LWIR `140`, Laser1064 `160`, Laser1540 `150`, Laser10600 `140`.
- `ComputeOpticalDepth(from, to, band)` integrates with fixed `Delta s = 100 m` midpoint samples until the path ends or accumulated depth exceeds `6.9` (`EarlyExitOpticalDepth`); each step contributes `k_ext * LWC(sample) * ds`. A 120 m thick cumulus at `5e-4 kg/m^3` therefore reaches `tau >= 7.0` (transmittance `< 1e-3`) in every band. `ComputePathTransmittance = exp(-tau)`.
- RF cloud attenuation is separate so optical cloud whiteout does not hide radar targets: `k_RF = 0.01 m^2/kg * (f / 10 GHz)^2`; the exact AABB chord of each volume contributes `tau_RF += k_RF * LWC * chord`. `ComputeRfPathAttenuationLin = exp(+tau_RF)` (loss factor `L >= 1`, matching `ChaffObscuration.ComputeChaffPathAttenuationLin`); `ComputeRfPathTransmittanceLin = 1/L`. A 120 m dense cumulus at X-band gives `tau_RF = 6e-4`, `L = 1.0006`, transmittance `0.9994 > 0.99`.
- `TryFindFirstCloudEntry(origin, unitDirection, maxDistanceM, out distanceM)` uses analytic slab ray-AABB tests over every volume; an origin inside a volume returns `0`. `ComputeStateDigest()` is deterministic FNV-1a 64 over count and volumes in insertion order (used for signature/state tests; not part of the `SimWorld` hash).

### Thermal signature model (`ThermalSignatureModel.cs`, namespace `SimCore`)

- `ThermalSourceKind : byte { Aircraft, RocketMotor }`. `ThermalSourceProfile` is an input-only readonly record struct holding kinematics/attitude/ambient state, geometry, nozzle (`NozzleExitAreaM2`, emissivity, idle/mil/afterburner temperatures, `NozzleCavityHalfAngleRad`, exponent, ventral mask start/end/strength), plume (MIL/afterburner `W/sr` references for SWIR, MWIR_Cont, MWIR_Plume, pressure exponent, aspect base, length, radius, occlusion strength), skin (planform/frontal areas, emissivity, recovery factor), straight-duct intake (`IntakeCompressorAreaM2`, temperature, emissivity, half-angle, exponent), and rocket motor thrust/reference/peak bands/geometry. Presets: `DefaultAircraft` (conventional, 88 degree cavity, 25 degree straight intake, 12 m^2 planform), `RecessedLoAircraft` (60 degree recessed cavity `p=1.5`, ventral mask 0.15-0.55 strength 1, reduced nozzle/plume, S-duct with zero intake area), `DefaultRocketMotor` (10 kN reference, UVC/NearUV/SWIR/MWIR_Cont/MWIR_Plume/LWIR peak inputs, NearUV peak 0). `with` creates test variants.
- `EvaluatePrimitives(ReadOnlySpan<ThermalSourceProfile> sources, Vec3d observerPositionM, Span<RadiantPrimitive> destination)` writes in source order and returns the count. Aircraft emits in fixed component order **nozzle, plume, skin, intake**, skipping any component whose area/emissivity/intensity sum is zero (so a recessed/S-duct profile emits no intake primitive and an unlit band remains zero). RocketMotor emits at most its plume. `MaxPrimitivesPerSource = 4`; the destination must hold at least `sources.Length * 4` entries. Nonfinite inputs, negative temperatures/areas/emissivities/intensities or non-unit attitude throw `ArgumentOutOfRangeException`. A zero nozzle temperature (idle/mil/afterburner) or zero intake compressor temperature is valid and means that component is radiometrically dark: it emits no primitive and never throws on the evaluation path.
- Aspect is `u = normalize(observer - source)`; `theta = acos(clamp(dot(aftAxis, u), -1, 1))` where `aftAxis = Rotate(BodyToWorld, (-1,0,0))` is the rotated FRD **-X body axis**, never velocity and never AoA. `bodyDown = Rotate(Inverse(BodyToWorld), u).Z`.
- Greybody emission uses `I_band = eps * A_proj * sigma*T^4 * F_band(T) / pi` (W/sr), `sigma = 5.670374419e-8`, `c2 = 1.43878e4 um*K`, Widger-Woodall `F(x) = (15/pi^4) * sum_{n=1..3} e^{-n u}/n^4 * (((n u + 3) n u + 6) n u + 6)` with `u = c2/x`; band bounds (um): UVC 0.25-0.28, NearUV 0.30-0.38, SWIR 1-3, MWIR_Cont 3-5, MWIR_Plume 4.15-4.55, LWIR 8-12; laser lines return fraction `0`. Helpers `WidgerWoodallF`, `PlanckBandFraction`, `BlackbodyBandRadianceWm2Sr`, `GraybodyBandIntensityWsr` validate their arguments.
- **Nozzle**: `A_cav = A0 * max(0, (cos(theta) - cos(thetaMax))/(1 - cos(thetaMax)))^p * M_body`, zero outside the hard cutoff. Ventral mask `t = clamp((bodyDown - start)/(end - start), 0, 1)`, `smooth = t^2(3-2t)`, `M_body = 1 - strength * smooth` (strength 1 reaches exactly 0 from below). Nozzle temperature is afterburner temperature when lit, otherwise `idle + (mil - idle) * clamp(throttle, 0, 1)`. Position is the tail `position - forward*Length/2`, opaque, radius `sqrt(A0/pi)`; only SWIR/MWIR_Cont/LWIR greybody, omitted when the evaluated nozzle temperature is zero.
- **Plume**: `scale = (P/101325)^k_p * (aspectBase + (1-aspectBase) * sin(theta)) * throttleFactor * (1 - occlusion)`, `throttleFactor = 1` in afterburner else `0.25 + 0.75 * clamp(throttle)`. MIL/AB references supply SWIR, MWIR_Cont and MWIR_Plume intensities. Occlusion is `strength * clamp(1 - d/R_fuselage, 0, 1)` where `d` is the closest distance between the fuselage axis segment and the segment from plume centre (`tail - forward*PlumeLength/2`) to the observer; clear astern/beam, partial near head-on. Position is plume centre, projected area `pi*R_plume^2*(0.25+0.75*sin(theta))`, non-opaque.
- **Skin**: recovery temperature `T_skin = T_inf * (1 + r * (gamma-1)/2 * M^2)` (`gamma = 1.4`); projected area `A_frontal + (A_planform - A_frontal) * sin(theta)` (axial aspects project frontal area, beam aspect the planform). Emits SWIR/MWIR_Cont/LWIR greybody at the airframe centre, opaque. Exposed `ComputeSkinTemperatureK`.
- **Intake**: `thetaNose = pi - theta`; zero unless straight-duct area `> 0` and `thetaNose < thetaMax`. `A = A0 * max(0, (cos(thetaNose) - cos(thetaMax))/(1 - cos(thetaMax)))^p`, radius `sqrt(A0/pi)`, at the nose, opaque; emits only MWIR_Cont/LWIR greybody at compressor temperature and is omitted when that temperature is zero. The 25 degree baseline is visible head-on and vanishes beyond the cone; S-duct presets have area 0.
- **Rocket motor**: intensity exactly zero (no primitive) when thrust `<= 0`; otherwise each active band scales linearly by `clamp(thrust/referenceThrust, 0, 1)` and is emitted as one non-opaque plume primitive at `position + aft*RocketPlumeLength/2`, area `pi*RocketPlumeRadius^2`. UVC/SWIR/MWIR_Plume/MWIR_Cont/LWIR are all exactly zero at zero thrust. Aircraft greybody surfaces never emit UVC, NearUV or MWIR_Plume; only the rocket plume emits UVC. `ComputeSkinTemperatureK`, `EvaluateNozzleCavityAreaM2`, `EvaluateIntakeAreaM2`, `EvaluateSkinProjectedAreaM2`, `EvaluatePlumeOcclusionFactor` expose the intermediate geometry.

### Optical path integrator (`OpticalPathIntegrator.cs`, namespace `SimCore`)

`OpticalEnvironment` (sealed, init properties) carries `Atmosphere` (`IAtmosphereService`, required), optional `Terrain` and `Clouds`, `VisibilityKm = 23`, `WaterVaporDensityGm3 = 7.5`, `SunDirectionWorld = (0,0,1)` (direction toward the sun), `BackgroundMaxRangeM = 300_000`, `AtmosphereEffectiveTemperatureK = 260`, `TerrainTemperatureK = 290`, `WaterTemperatureK = 288`, `CloudTemperatureK = 265`, emissivities `Terrain 0.90`, `Water 0.96`, `Cloud 0.95`, `TerrainEmissivity` etc., glint calibration `WaterSpecularReflectivityLin = 0.004`, `CloudSpecularReflectivityLin = 0.03`, `WaterGlintExponentCalm/Moderate/Rough = 150/90/40`, `CloudGlintExponent = 12`, and solar band irradiances `UVC 0`, `NearUV 120`, `SWIR 250`, `MWIR_Cont 60`, `MWIR_Plume 5`, `LWIR 0` W/m^2. `Evaluate(in OpticalEnvironment, in OpticalPathRequest)` validates nonfinite/negative inputs and returns by value with no allocation. `BackgroundKind.None` is used only for an obstructed or zero-length path; zero-length returns unit transmittance in requested bands.

**Obstruction and transmittance.** With `R = |to - from|`, altitudes `h = max(0, Atmosphere.GeometricAltitudeM)`: if `R > ComputeOpticalHorizonM(hFrom, hTo)` the result is `OpticalObstruction.Horizon`; otherwise an optical `Terrain.RaycastLos(from, to, OpticalGeometric)` hit yields `OpticalObstruction.Terrain`. Both zero every band field. Clear-air transmittance is Beer-Lambert for continuum bands, with sea-level (V=23 km, rho_w=7.5 g/m^3) `beta0` km^-1 triples `(H2O, gas, aerosol)`: UVC `(0.01,0.45,0.35)`, NearUV `(0,0.08,0.25)`, SWIR `(0.08,0.02,0.09)`, MWIR_Cont `(0.06,0.05,0.04)`, LWIR `(0.12,0.01,0.02)`; lasers 1064/1540/10600 use `(0.04,0.04,0.10)`, `(0.10,0.02,0.07)`, `(0.12,0.01,0.02)`. Scale heights are H2O `2000 m`, gas `7500 m`, aerosol `1500 m`. The vertical column over slant range `R` is `ColumnKm = (R/1000) * H/(h2-h1) * (exp(-h1/H) - exp(-h2/H))` with the equal-altitude limit `(R/1000)*exp(-h/H)`. H2O scales linearly with `rho_w/7.5`, except LWIR (and Laser10600) which scales as `(rho_w/7.5)^1.5`; aerosol scales by `23/VisibilityKm`; gas uses `exp(-beta_gas * ColumnGas)`. **MWIR_Plume** is the two-term CO2 law with density scale height `7500 m` over the geometric altitude path: `T = [0.65*exp(-4.5*ColumnCo2) + 0.35*exp(-0.12*ColumnCo2)] * exp(-beta_H2O*ColumnH2O - beta_aer*ColumnAer)` (core weight `0.65`, core `4.5 km^-1`, wing `0.12 km^-1`, and `ColumnCo2 = SlantColumnKm(h1, h2, R, 7500 m)` is the density-weighted CO2 column in km-equivalent units). This yields about `T(MWIR_Cont)=0.63` and `T(MWIR_Plume)=0.15` for a sea-level vertical 10 km path, and about `0.87`/`0.25` for a 10 km horizontal path at 10 km altitude. `ComputeClearAirTransmittance(band, hFrom, hTo, rangeM, environment)` exposes this kernel; clouds are not included there. The target path multiplies clear air by `tau_cloud = exp(-Clouds.ComputeOpticalDepth(from, to, band))`, `tau_R = tauClear * tauCloud`; `CloudOpticalDepth` in the result is the maximum raymarch depth over evaluated bands.

**Two-layer path and background.** For each requested band `b`:

- `L_path = (1 - tau_cloud) * L_cloud_bulk + tau_cloud * (1 - tau_clear) * L_clear_fg`, where `L_cloud_bulk` is cloud emission `eps_c*B_b(T_cloud)` plus diffuse solar `daylight*albedo_cloud*E_sun_b*max(sunDir.Z,0)*tau_sun/pi`, and `L_clear_fg = B_b(AtmosphereEffectiveTemperatureK)` for LWIR or the horizon sky radiance otherwise.
- The target-plane ray starts at `to` along `u = normalize(to - from)` and terminates at the nearest of: first cloud entry, optical terrain/water intersection, Earth limb (`R = 6,371 km`, only when `u.Z < 0`), or sky. The ray is straight in the tangent frame over the curved optical Earth: at path distance `t` from `to`, with horizontal speed `h = sqrt(u.X^2 + u.Y^2)`, its altitude above the curved datum is `z_ray(t) = to.Z + u.Z*t + (h*t)^2/(2*R)`. For `PlanarTerrainService`, terrain rays are clipped to `Bounds` in `t`, and clearance `z_ray(t) - Height(x(t), y(t))` is solved directly as a quadratic over the clipped interval (the first `t` with clearance `<= 0` gives the exact intercept; flat-projected endpoints are never passed to `RaycastLos`, so its chord sag cannot be applied twice). Generic `ITerrainService` probes raise their far endpoint to `z_ray(BackgroundMaxRangeM)` before `RaycastLos(..., HorizonModel.OpticalGeometric)`, so the service's chord sag cancels, and recover the straight-ray hit distance `t` from horizontal motion rather than the slightly longer curved chord. The Earth-limb fallback is used only when terrain/cloud do not hit. Sky uses a zenith-to-horizon linear profile in `cos(zenith) = clamp(u.Z,0,1)`: (zenith day/night, horizon day/night) W/m^2/sr for UVC `(1e-6/0, 1e-4/0)`, NearUV `(0.8/0, 4/0)`, SWIR `(0.08/0.015, 2/0.12)`, MWIR_Cont `(0.25/0.15, 1.5/0.8)`, MWIR_Plume `(0.07/0.05, 0.8/0.55)`, LWIR `(8/8, 28/28)`, lasers zero; `daylight = smoothstep(-0.08, 0.10, sunDir.Z)`. Background selection never uses a simple `los.Z < 0` test: a downward ray with no terrain reaches `EarthLimb`, while an upward/level ray chooses sky unless terrain/cloud intercepts it.
- Surface radiance is `eps*B_b(T) + daylight*albedo_b*E_sun_b*max(dot(n,sunDir),0)*tau_sun/pi + glint`. Terrain/water temperature and emissivity come from the environment; water is `SeawaterCalm/Moderate/Rough` (`Water`), other materials are `Terrain`; `IceFlat` is treated as non-water land. Solar albedos: water NearUV `0.06`, SWIR `0.04`, MWIR `0.02`, UVC `0.02`; land NearUV `0.08`, SWIR `0.18` (forest `0.12`, urban `0.20`, ice `0.45`), MWIR `0.04`, LWIR `0`. Cloud albedos: NearUV `0.50`, SWIR `0.45`, MWIR_Cont `0.12`, MWIR_Plume `0.03`, others `0`. `tau_sun` is the clear-air slant transmittance from the surface toward the sun to 30 km altitude (`SunPathTopAltitudeM`), zero when the sun is below the horizon.
- **Blinn-Phong glint**: `L_glint = rho_s * E_sun_b * tau_sun * (m+2)/(2*pi) * max(dot(n, normalize(sunDir + viewDir)), 0)^m * daylight`, where `viewDir` is normalize(sensor - surface). Water uses `rho_s = WaterSpecularReflectivityLin`, `m = 150/90/40` for calm/moderate/rough seas and `n = (0,0,1)`; cloud decks use `rho_s = CloudSpecularReflectivityLin`, `m = CloudGlintExponent`, `n = (0,0,1)`. A sun-zenith view onto calm water is the specular peak; tilting the sun by 30 degrees drops the SWIR glint by more than an order of magnitude. Glint is zero for non-radiometric laser bands, night sun below the horizon, or nonpositive `cos(gamma)`.
- Background radiance is `L_bg = tau_bg * L_surface + (1 - tau_bg) * L_clear_fg` for cloud/terrain/water/limb, with `tau_bg` the clear-air transmittance from the target to the surface; sky uses the profile directly. `BackgroundRangeM` is the distance from `to` to the true termination (0 for sky).
- **Contrast and pixel irradiance** (signed contrast, never clamped): `DeltaE_b = tau_R * (I_target_b - L_bg_b * A_proj) / R^2` W/m^2, and `E_bg,pixel_b = (tau_R * L_bg_b + L_path_b) * IfovRad^2` W/m^2. A cooler/less radiant target against warm terrain or a sunlit cloud deck therefore has negative LWIR/MWIR contrast; a dark target against daytime near-UV sky has negative NearUV contrast. `I_target_b` is exactly the primitive band intensity in W/sr, so target primitives remain blind.
- **Two-colour helper**: `ComputeTwoColorRatio(mwirIrradiance, swirIrradiance, epsilonNoise = 1e-18) = mwir / max(swir, epsilonNoise)` preserving signed inputs; `ComputeTwoColorRatio(in OpticalPathResult result, epsilonNoise = 1e-18)` sums `MwirCont + MwirPlume` contrast over `Swir` contrast. Source YAML peaks are specified in W/sr at the flare; the measured ratio through the atmosphere includes CO2/continuum attenuation (e.g. in `FlareBallisticTests`, 4-5 km altitude, 1 km night-sky link: MTV source peaks `SWIR 300, MWIR_Cont 60, MWIR_Plume 240` give measured `R ~ 0.47`; spectral `SWIR 65, MWIR_Cont 80, MWIR_Plume 600` give `R ~ 4.4`), covering the MTV `0.40-0.75` and spectral-flare `2.0-5.0` regimes while both remain inside the optical band contract.

- **Solar-path helper**: `OpticalPathIntegrator.ComputeSunTransmittance(SpectralBand band, Vec3d observerPositionM, in OpticalEnvironment environment)` returns the fraction of top-of-atmosphere band irradiance reaching the observer along the sun ray: `0` when `sunDir.Z <= 0`, when terrain blocks the ray, or when cloud optical depth reaches `CloudVolumeField.EarlyExitOpticalDepth` (6.9, dense-deck opacity); otherwise `tau_clear(h_observer -> h_top, pathM, band) * exp(-cloudDepth(observer -> solar ray end, band))`, clamped to `[0, 1]`. It validates the environment, band and finite observer position. `IrSeekerKernel` multiplies each environment `Sun*IrradianceWm2` channel by this transmittance for `envSunInBand`; the world solar primitive is independently path-integrated by `Evaluate` and is ignored for dazzle when its path is occluded or at dense-deck opacity.

### Physical thermal flares (`BallisticDefinition.cs`, `BallisticDynamics.cs`, `SimDef.cs`, `ConfigBaker.cs`, `SimWorld.Soa.cs`)

- `FlareThermalParameters` positional record struct (11 doubles in YAML/binary order): `RiseTimeS, BurnTimeS, MinMassFraction, ThrusterForceN, ThrusterBurnS, UvcPeakWsr, NearUvPeakWsr, SwirPeakWsr, MwirContPeakWsr, MwirPlumePeakWsr, LwirPeakWsr`. `Validate`: rise/burn finite positive; `0 < minMassFraction <= 1`; force/burn finite nonnegative, positive force requires positive burn; all six peaks finite nonnegative with positive total.
- **Envelope** `E(t) = (1 - exp(-t/rise)) * fade(t)` for `0 < t < burn`, exactly `0` at `t <= 0` and at/after `burn`. `fade(t) = 1` through `0.85*burn`, then descending smoothstep `x^2(3-2x)` with `x = (t - burn)/(0.85*burn - burn)` (from `1` down to `0`). `EvaluateEnvelope`; `EvaluateBandIntensityWsr(band,t)` scales the matching peak by `E(t)` (laser lines zero); `EvaluateBandIntensitiesWsr(t)` returns a `SpectralBandValues`. `BallisticDefinition.EvaluateActive` uses `t < BurnTimeS` when `FlareThermal` is present; `EvaluateIntensity = Decoy.PeakIntensity * E(t)`. `EvaluateMassFraction(t) = max(mu_min, 1 - (1-mu_min)*t/t_burn)` for thermal flares (clamped at `mu_min` after burnout); legacy definitions return `1.0`. `EvaluateThrusterForceN(t)` is the constant force while `t < ThrusterBurnS`, else `0`.
- `BallisticDefinition.WithFlareThermal(in params)` is internal, flare-only, validates, and returns a memberwise clone; `FlareThermal` is `null` on legacy packs. `EvaluateRadiantPrimitive(in BallisticState state)` returns a non-opaque blind primitive at the state position/velocity with area `EvaluateAreaM2(t)`, `RadiusM = sqrt(area/pi)`, and per-band intensities `EvaluateBandIntensitiesWsr(t)`; it returns `default` at/after envelope zero (ignition instant or burnout) or for legacy definitions.
- **ODE** (`BallisticDynamics.Step`; legacy path executes unchanged when `FlareThermal is null`): with `mu = EvaluateMassFraction(t)`, `m_eff = MassKg * mu`, wind-relative speed `s = |v - wind|`, `k = 0.5 * rho * area(t) * Cd(M) / m_eff`, thrust acceleration `a_T = T(t)/m_eff` along the current wind-relative velocity direction (world +X only if the relative velocity is exactly zero and ground velocity also zero), and gravity `g = 9.80665 m/s^2`. `ds/dt = a_T - k s^2` is integrated exactly per tick: with `s* = sqrt(a_T/k)`, `s_next = s* tanh(atanh(s0/s*) + s* k dt)` for `s0 < s*`, `s* coth(acoth(s0/s*))` for `s0 > s*`, `s*` at equality; `a_T == 0` keeps the legacy `s_next = s0/(1 + k s0 dt)`. `nextVel = wind + e_s*s_next + (0,0,-g dt)`, `nextPos = position + nextVel*dt`, `FlightTimeS += dt`, then `Active`/`Intensity` are evaluated at the new time. Mass burn raises drag as fuel is consumed; a positive thruster reduces deceleration/accelerates during its burn window. The RNG is consumed only by the existing optional dispersion in `Prepare`, never by the ODE.
- **YAML** `flare_thermal:` on `role: ballistic, kind: flare` only (see `Docs/ORDNANCE_SCHEMA.md`). Optional binary section **22** is appended after existing optional ballistic sections only when authored: `id=22, flags=0, version=1, reserved=0, length=88`, payload 11 little-endian f64 in the order above. Packs without the block are byte-identical (no section 22; baseline config-set hash unchanged). Reader rejects wrong role/flags/version/length/trailing bytes and invalid payload values as `InvalidDataException`.
- `SimWorld.DispenseFlare(assets, ballisticKey, atmosphereKey, parent, out firstFlare, int flareCount = 1, double releaseSpanS = 0, in Vec3d ejectionVelocityBodyMps = default, bool applyDispersion = false)` mirrors `DispenseChaff` through a shared prevalidated `DispenseDecoy` path: requires a `Flare` ballistic; spawns `flareCount` in `[1, MaxDispenseClouds = 16]` ascending index order with parent position/velocity plus body-rotated ejection, trail `i/(count-1)*releaseSpanS`, fresh state `FlightTimeS=0, Active=true, Intensity=EvaluateIntensity(0)` (zero for thermal flares); each emits `EventCode.FlareDeployed` with `Subject = parent`, `Target = flare`, stamped at the current tick. All validation, capacity/event-ring checks and per-flare derived states happen before the first mutation, so failures leave entity pool, RNG, event ring, occupancy, tick and state hash untouched. No new persistent world/snapshot fields are introduced: snapshot schema stays **18**, state hash and `CloneForScratch` already cover `BallisticSetup`/`BallisticState`; `SIM_INVARIANTS` additionally checks finite/nonnegative flare primitive intensities, exact zero at/after burnout, and `Active` agreement.
- **Verification**: `EoIrEnvironmentTests` (19 facts) covers R-01 reflection, horizon split/legacy RF bit-identity and terrain occlusion parity, clear-air/CO2/MWIR/LWIR formulas, dense cloud optical opacity vs X-band transparency, true background termination (warm terrain, cloud deck, day/night sky), curved-Earth background rays (1 km horizontal ray clears to sky, limb-clearing look-down ray clears to sky, steep look-down hits flat terrain at the analytic intersection distance, and the generic `ITerrainService` probe path does both with recovered range), water/cloud glint, frozen surface/cloud albedo tables, strict band/mask validation, zero-temperature dark components, thermal geometry/nozzle/skin/intake/rocket contracts and two-colour helper. `FlareBallisticTests` (10 facts) covers bake/load round-trip and checked-in pre-Phase-4A golden legacy-byte identity, malformed YAML and tampered pack rejection (including a header-consistent 79-byte section-22 length), envelope/mass/thruster/primitive/two-colour measurement, exact one-step ODE vs closed form including the zero air-relative speed thrust limit, mass-burn/thruster comparisons, dispenser events/replay/snapshot/scratch parity, atomic failure validation, and 1,000 warmed ticks (world + direct signature and optical kernels) with zero managed allocation and zero Gen-0 collections.

## Phase 4B Gen 1–3 IR seekers, IRCCM, DIRCM and composable missile GNC

This section freezes the public contracts added by slice 4B. Units are linear SI doubles; world is ENU (+X East, +Y North, +Z Up) and body is FRD (+X Forward, +Y Right, +Z Down). All kernels are deterministic, CPU-only and zero-managed-allocation on their evaluation paths. Legacy assets that author none of the new keys emit no new binary section, remain byte-identical, and leave `config-set-hash=0x0e611e8b752f5590` unchanged. Everything here is additive over the Phase 4A and Phase 3 contracts; the 4C/4D items under "Deferred scope" are not implemented or claimed.

### Composable GNC enums and track provenance (`OrdnanceDefinition.cs`, `OrdnanceDynamics.cs`)

```csharp
[Flags] public enum NavSensorMask : ushort
{
    None = 0,
    RollRateDamper = 1 << 0,      // passive rollerons: roll damping only, no Earth vertical reference
    RateGyro3Axis = 1 << 1,       // active 3-axis body-rate gyros
    VerticalReference = 1 << 2,   // vertical/attitude gyro: enables Earth-frame gravity compensation
    ImuIns = 1 << 3,              // 6-DOF strapdown IMU/INS
    Gnss = 1 << 4,                // stand-off/cruise only, never AAMs
    BaroAltimeter = 1 << 5,       // reserved
    RadarAltimeter = 1 << 6,      // reserved
}

public static class NavSensorMapping
{
    public const NavSensorMask DefinedMask = RollRateDamper | RateGyro3Axis | VerticalReference |
        ImuIns | Gnss | BaroAltimeter | RadarAltimeter;
    public const NavSensorMask LegacyDefault = ImuIns | VerticalReference | Gnss;
    public static NavSensorMask FromLegacy(OrdnanceNavigationSuite suite);
}

public enum GuidanceComputerKind : byte { AnalogRateLoop = 0, DigitalHybridGnc = 1 }

public enum ClosingSpeedSource : byte
{
    None = 0,                    // legacy Cartesian / pure-pursuit default
    MeasuredDoppler = 1,         // SARH beat/front-dish Doppler
    NominalConstant = 2,         // passive IR: use NominalClosingSpeedMps, never a measured value
    InsOrOpticalExpansion = 3,   // reserved for Gen 4 IIR (4C); accepted and stored, no new behavior in 4B
}
```

- `OrdnanceTrackEstimate` gains a trailing `ClosingSpeedSource ClosingSpeedSource { get; init; }`. The existing four-argument constructor leaves it `None`; `FromAngleRate(losDirWorld, losRateRadpsWorld, closingSpeedMps = 0.0, closingSpeedSource = ClosingSpeedSource.None)` stamps the trailing source; the full eight-argument constructor gains a trailing optional `closingSpeedSource = None`. An undefined source throws `ArgumentOutOfRangeException`. `FromAngleRate`'s validation is unchanged: finite vectors, unit LOS direction (`| |u|² - 1 | <= 1e-6`), finite closing speed (negative allowed to represent receding geometry). `OrdnanceDynamics.ValidateTrack`/`RequireValidOrdnanceTrack` reject unknown source bytes and keep the existing angle-rate checks.
- **Landed enum name.** The task brief calls the sensor bitmask `NavSensorFlags`; the landed type is `NavSensorMask` (`[Flags] public enum NavSensorMask : ushort`) with the same members, bit values and mapping helpers. The task brief's `NavSensorFlags`/`NavSensorMask` should be read as this one type.
- `OrdnanceGuidanceDefinition` keeps its twenty-argument legacy constructor (it now forwards to the full constructor with the legacy defaults) and its trailing optional section-17 parameters (`navigationSuite`, `guidanceLaw`, `handoffMode`, `nominalClosingSpeedMps`, `finHingeQRefPa`); it gains trailing optional `NavSensorMask? installedNavSensors = null`, `GuidanceComputerKind guidanceComputerKind = GuidanceComputerKind.DigitalHybridGnc`, `ClosingSpeedSource closingSpeedSource = ClosingSpeedSource.None`, exposed as `InstalledNavSensors`, `GuidanceComputerKind`, `ClosingSpeedSource`. Unknown enum values and undefined nav-sensor bits throw `ArgumentOutOfRangeException`. `HasNonDefaultCapabilities` is unchanged (section 17 is still driven only by the four legacy capability fields). New `HasNonDefaultGncExtensions` is true when `GuidanceComputerKind != DigitalHybridGnc`, `ClosingSpeedSource != None`, or `InstalledNavSensors != FromLegacy(NavigationSuite)`; `WithGncExtension(...)` and `WithClosingSpeedSource(...)` are the internal copy helpers.
- **Installed mask resolution.** When `nav_sensors` is authored, its resolved bits are authoritative. When omitted, an `AnalogRateLoop` asset defaults to `RollRateDamper` only, so an analog asset never inherits the legacy `ins_gnss` default's gravity compensation; a `DigitalHybridGnc` asset resolves `NavSensorMapping.FromLegacy(NavigationSuite)`.
- **Legacy mapping.** `FromLegacy`: `None → RollRateDamper`, `VerticalGyro → VerticalReference`, `Ins → ImuIns | VerticalReference`, `InsGnss → ImuIns | VerticalReference | Gnss`; any other byte throws `ArgumentOutOfRangeException`. `LegacyDefault` is the `ins_gnss` mapping and the pre-4B default mask. `NavigationSuite` remains stored; its section-17 encoding is byte-identical. When `nav_sensors` is authored it overrides the mapped installed mask; `navigation_suite` remains the legacy compatibility field.
- **Binary section 23 (GNC extension), optional role-local ordnance section.** Emitted only when `HasNonDefaultGncExtensions` is true, after section 19 and before sections 24/25; header `id=23, flags=0, version=1, reserved=0, length=6`; payload little-endian `u16 installed_nav_sensors`, `u8 guidance_computer` (`0=AnalogRateLoop`, `1=DigitalHybridGnc`), `u8 closing_speed_source` (`0..3`), `u16 reserved` (must be zero). Absent section 23 keeps the mapping above. On load, section 23 on a non-ordnance role or unguided ordnance, wrong flags/version/length, nonzero reserved bytes, undefined nav bits, or unknown enum bytes fail as `InvalidDataException`; the base ordnance payload schema stays `2`; older readers skip it because `flags=0`.
- **YAML.** Under `guidance:`, optional `guidance_computer` (`analog_rate_loop | digital_hybrid_gnc`, default `digital_hybrid_gnc`), `closing_speed_source` (`none | measured_doppler | nominal_constant | ins_or_optical_expansion`, default `none`), and `nav_sensors` (sequence of `none | roll_rate_damper | rate_gyro_3axis | vertical_reference | imu_ins | gnss | baro_altimeter | radar_altimeter`; `none` cannot be combined with another flag; `[]` or `[none]` resolves `None`). Unknown spellings/keys fail bake. Exact fields are in `Docs/ORDNANCE_SCHEMA.md`.
- **Analog capability boundary.** `OrdnanceDefinition.ValidateGncCompatibility()` runs when a guidance definition, SARH seeker, IR seeker or sensor-mount list is attached (`WithGuidance`, `WithSarhSeeker`, `WithIrSeeker`, `WithSensorMounts`), and therefore on `SimDef.Load`/`ConfigBaker` self-load. With `GuidanceComputerKind == AnalogRateLoop` it throws `ArgumentException` when: any `sensor_mounts` are present (multi-sensor/fusion mounts), `SarhSeeker.MidcourseDatalinkEnabled` is true, or both a SARH and an IR seeker are present. Digital-hybrid assets are unrestricted. `WithIrSeeker` additionally rejects a missing `guidance:` and a second seeker channel, validates the spec through `IrSeekerSpec.Validate()`, and the SARH/IR mutual exclusion is checked in both attach directions.

### Runtime `ActiveNavSensors`, jamming, and analog loop state

- `OrdnanceGuidanceState` appends, in order after `HobsLatched`: `bool AnalogLosRateFilterInitialized = false`, `Vec3d AnalogFilteredLosRateWorld = default`, `NavSensorMask ActiveNavSensors = NavSensorMask.None`, `ushort JammedMask = 0`. The record defaults preserve pre-4B positional `with` construction; live worlds initialize `ActiveNavSensors = InstalledNavSensors` at spawn (`SimWorld` single-body ordnance state and `SimWorld.Soa` multi-body slot setup), so before any jamming or guidance step the active mask equals the installed mask rather than `None`.
- At the start of `OrdnanceDynamics.StepGuided`, `activeNavSensors = guidance.InstalledNavSensors & ~(NavSensorMask)guidanceState.JammedMask`; the same value is written to `OrdnanceGuidanceState.ActiveNavSensors` of the next state. It is never inferred from `NavigationSuite`. With `JammedMask == 0` this reproduces `InstalledNavSensors` exactly (including a legacy pack's mapped section-17 mask).
- `SimWorld.SetOrdnanceNavJammedMask(EntityHandle handle, NavSensorMask jammedMask)` is the public runtime degradation entry point for a live guided ordnance (multi-body worlds). It rejects a non-live/non-ordnance/unguided handle with `ArgumentException` and bits outside `NavSensorMapping.DefinedMask` with `ArgumentOutOfRangeException`; it stores `JammedMask` and immediately refreshes `ActiveNavSensors = InstalledNavSensors & ~jammedMask`. Guidance applies the new mask on the next tick. Jamming a sensor that was never installed is harmless. `BaroAltimeter`/`RadarAltimeter`, `RateGyro3Axis`, `ImuIns`, `Gnss` and `RollRateDamper` currently gate no additional 4B physics: only `VerticalReference` gates gravity compensation. The bits exist so runtime degradation, hashing and invariants carry them; 4C/4D may add dynamics.
- **Analog rate loop.** For `AnalogRateLoop`, `StepGuided` keeps a first-order incremental lag on the demodulated world LOS rate with `AnalogLosRateLagTauS = 0.08 s`: with `α = dt / (τ + dt)`, the first valid angle-rate track with a PN-like law initializes `filtered = track.LosRateRadpsWorld`, and each later substep updates `filtered = (1 - α) * filtered + α * track.LosRateRadpsWorld`. PN uses this filtered rate in the angle-rate branch; `PurePursuit` does not filter (it turns directly on `LosDirWorld`), and Cartesian tracks keep their geometric `omega = (r × v)/r²` unchanged. The filter is single-channel: no EKF, no multi-seeker/datalink fusion, and `SetOrdnanceTrack` validation remains the existing angle-rate contract. The filtered rate and initialized flag are written back into the guidance state.
- **Gravity gating.** In `StepGuided`, `hasVerticalReference = (activeNavSensors & NavSensorMask.VerticalReference) != 0`. Both pre-4B `NavigationSuite != None` checks are replaced by `hasVerticalReference`: the Cartesian `PnApn` branch adds `+(0, 0, 9.80665)` only when a vertical reference is active, and the angle-rate PN branch adds it only when a vertical reference is active. `PurePursuit` adds no gravity-compensation acceleration, and the Cartesian post-CPA `PnApn` branch still disables both PN/APN and compensation. Consequently a Gen 1–2 IR missile with `RollRateDamper` only (or any asset whose `VerticalReference` bit is jammed or absent) exhibits physical `-g` droop; an analog SARH asset with `VerticalReference` (AIM-7E/F class) compensates; the pre-4B digital default (`InsGnss` → `ImuIns | VerticalReference | Gnss`) keeps its previous arithmetic bit-for-bit.
- **Closing speed provenance.** `OrdnanceDynamics.EffectiveAngleRateClosingSpeed(in track, guidance)` resolves the closing speed consumed by angle-rate PN and the angle-rate handoff latch: for `ClosingSpeedSource.NominalConstant` it returns `guidance.NominalClosingSpeedMps` unconditionally (a measured `ClosingSpeedMps` is ignored); for `None`, `MeasuredDoppler` or `InsOrOpticalExpansion` it returns `track.ClosingSpeedMps` when positive, else `guidance.NominalClosingSpeedMps`. `AngleRateTrackHasUsablePnClosure` and both `SIM_INVARIANTS` sweeps use the same helper (externally injected tracks are rejected for passive SARH and IR ordnance by `SetOrdnanceTrack`; see below): a PN-like angle-rate track with `NominalConstant` and zero nominal closing speed is unusable and withheld, never reconstructed from own-ship state. `PurePursuit` needs no closure. `SarhSeekerKernel.BuildEstimate` stamps `ClosingSpeedSource.MeasuredDoppler`; `IrSeekerKernel.Evaluate` returns estimates stamped `ClosingSpeedSource.NominalConstant` with `closingSpeedMps: 0.0` (see below).
- **State hashing (additive and hash-guarded).** `WriteGuidanceExtensionHash` is the only 4B change to the guided-ordnance hash prefix; it appends, in order, `bool AnalogLosRateFilterInitialized`, `Vec3d AnalogFilteredLosRateWorld` (three `f64`), `ushort ActiveNavSensors`, `ushort JammedMask` **only when** `AnalogLosRateFilterInitialized` is true, any `AnalogFilteredLosRateWorld` component is nonzero, `JammedMask != 0`, or `ActiveNavSensors != guidance.InstalledNavSensors`. Because `ActiveNavSensors` starts equal to `InstalledNavSensors` at spawn, **an unjammed legacy pack writes no extension bytes and keeps its exact pre-4B state hash even when it authored a non-default section 17** (e.g. `navigation_suite: vertical_gyro` → `InstalledNavSensors = ActiveNavSensors = VerticalReference`); the same holds for the legacy-default `ins_gnss` mapping and for all unjammed legacy digital assets. Unjamming (`JammedMask = 0`) restores `ActiveNavSensors = InstalledNavSensors` and the extension is omitted again, so hash bytes depend only on the current state, not on jam history; jamming writes `JammedMask != 0` together with the reduced `ActiveNavSensors`, which extends the stream. The reference `configs/reference/cold-war/sarh-missile.yaml` (`vertical_gyro`) therefore keeps both its pack bytes and its legacy guided state hash. `WriteOrdnanceTrackHash` appends one `byte` `ClosingSpeedSource` after `ClosingSpeedMps` only when the source is not `None`, so legacy tracks keep their exact bytes. The legacy golden `GuidedOrdnanceTests.LegacyGuidancePackAndStateHashRemainByteIdentical` (state hash `48863ADA653988C4C6A02D867B98D9CC009EA5AC0C7601BFE52DAC9CC4514291`) remains the contract anchor. Any IR track or changed provenance, an initialized analog filter or nonzero filtered rate, or a nonzero jam mask changes the hash. Copying, snapshotting and scratch cloning carry the appended fields.
- **Invariants.** `SIM_INVARIANTS` (`RequireValidGuidanceExtension` in single-body and multi-body sweeps) rejects undefined `ActiveNavSensors`/`JammedMask` bits and any `ActiveNavSensors != InstalledNavSensors & ~JammedMask`; it also rejects nonfinite `AnalogFilteredLosRateWorld`, unknown `ClosingSpeedSource` bytes, and the existing invalid angle-rate tracks. `SetOrdnanceTrack` validates the same track fields before storing.

### Blind Gen 1–3 IR seeker kernels (`IrSeeker.cs`, `IrSeekerKernel.cs`)

- **Types (landed).** `IrSeekerKind : byte { Gen1Reticle = 1, Gen2Rosette = 2, Gen3TwoColor = 3 }`; `IrSeekerPhase : byte { Searching = 0, Locked = 1, Coasting = 2, Lost = 3 }`; `IrSeekerMode : byte { None = 0, ReticleAm = 1, RosetteFm = 2, TwoColorRatio = 3, TwoColorNearUv = 4, RosetteFallback = 5 }`. `IrSeekerSpec` is an immutable `sealed record` (init-only properties; a bare `new IrSeekerSpec()` carries Gen 1 defaults, `IrSeekerSpec.Default(kind, preferredMode)` returns the per-generation baseline) with `Kind`, `PreferredMode` and 33 numeric knobs (32 physical/detector/IRCCM/spectral values plus `IrccmBrightnessBaselineTauS`, default `0.5 s`, valid `(0, 10] s`); `Validate()` throws `ArgumentOutOfRangeException` for undefined kinds, an invalid `PreferredMode` for the kind, non-finite/out-of-domain values and inconsistent dependent bounds. The full field/default/range table is in `Docs/ORDNANCE_SCHEMA.md` (IR seeker block); section 24 persists `kind` byte, `preferred_mode` byte, `u16` zero reserved and the 33 doubles in `IrSeekerPersistence.Write` order = `268` bytes (`DoubleCount = 33`, `PayloadBytes = 4 + 33*8`), and `ConfigBaker` writes exactly that payload with header length 268. `IrSeekerState` and `IrSeekerDiagnostics` are `readonly record struct`s.
- **Kind mapping.** `OrdnanceSeekerKind` gains `IrGen1Reticle = 4`, `IrGen2Rosette = 5`, `IrGen3TwoColor = 6`, `IrGen4Iir = 7` (in `SimCore/SarhSeeker.cs`). `OrdnanceDefinition.IrSeeker` is `IrSeekerSpec?`; `OrdnanceDefinition.SeekerKind` maps `IrSeekerKind.Gen1Reticle → IrGen1Reticle`, `Gen2Rosette → IrGen2Rosette`, `Gen3TwoColor → IrGen3TwoColor`, `_ → IrGen4Iir`. `IrGen4Iir` is an enum-only reservation for slice 4C: there is no Gen 4 `IrSeekerKind`, `Validate()` accepts only kinds 1–3, and no 4B bake or load path can produce it, so `SeekerKind` never returns `IrGen4Iir` in 4B.
- **Kernel surface (`IrSeekerKernel`, `SimCore/IrSeekerKernel.cs`).** `IrSeekerState InitializeState(in IrSeekerSpec spec)`: validates the spec and returns `Phase = Searching`, `Mode = ResolveBaseMode(spec)` (`ReticleAm` for Gen 1; `RosetteFm` for Gen 2; `TwoColorRatio` for Gen 3 unless `PreferredMode == TwoColorNearUv`, then `TwoColorNearUv`), `GimbalDirBody = (1, 0, 0)` (caged on body `+X`), `CoolantRemainingS = CoolantDurationS` for cooled Gen 2/3 (0 and `CoolantExhausted = false` for Gen 1), zero memory/counters. `bool Evaluate(in IrSeekerSpec spec, in IrSeekerState prior, ReadOnlySpan<RadiantPrimitive> primitives, ReadOnlySpan<DircmBeam> dircmBeams, in OpticalEnvironment environment, Vec3d sensorPositionM, Vec3d sensorVelocityMps, Quatd sensorBodyToWorld, double simTimeS, double dt, out IrSeekerState next, out OrdnanceTrackEstimate estimate, out IrSeekerDiagnostics diagnostics)` returns `true` iff `Tone` is true (phase `Locked` or `Coasting` and `estimate.Valid`); otherwise `estimate = default`. It validates spec/inputs (`ArgumentOutOfRangeException` for non-finite position/velocity, negative/non-finite `simTimeS` or `dt`), normalizes `sensorBodyToWorld`, treats a prior state with non-finite/zero `GimbalDirBody` as `InitializeState(spec)`, and is a pure deterministic function of its arguments — **no RNG, no wall clock, no ambient state**. `void ValidateState(in IrSeekerState state, in IrSeekerSpec spec)` throws `InvalidOperationException` for non-finite/out-of-domain values, undefined enums, non-unit directions, gimbal beyond `GimbalLimitRad`, inconsistent coolant/coast/track combinations, or a tracked centroid outside the IFOV; `default(IrSeekerState)`/`InitializeState` are valid pre-first-tick states. `void WriteStateHash(in IrSeekerState state, BinaryWriter writer)` writes the complete state (layout below). `WithIrSeeker` calls `seeker.Validate()` and throws `ArgumentException` when guidance is absent or a SARH seeker is already attached; `ConfigBaker` additionally rejects both blocks authored together.
- **State (hashed, every field).** `Phase`, `Mode`, `GimbalDirBody` (unit boresight in sensor body FRD), `LosDirWorld` (unit, zero when no track), `LosRateWorldRadps` (emitted LOS rate, world ENU rad/s, zero when no track), `TrackCentroidDirBody` (unit tracked centroid in sensor body FRD at last tracked tick), `LastCentroidErrorRd` (last measured in-gate centroid error in normalised reticle coordinates: X = gimbal right, Y = gimbal down, Z = 0; energy-weighted `eTR/eTD`), `CoastRateMemoryWorldRadps` (inertial gimbal rate memory held during coast), `CoastAnchorLosDirWorld` (world LOS at coast trigger; prior `LosDirWorld` or prior boresight if zero), `CoolantRemainingS`, `CoolantExhausted`, `CoastRemainingS`, `CoastElapsedS`, `PostCoastHoldS` (remaining narrowed-gate settling hold after a coast-expiry reacquisition; set to `IrccmCoastMinS` on that reacquisition and decremented during `Locked`; zero otherwise), `TrackIrradianceWm2` (tracked reference-energy baseline `E_baseline(t⁻)` used by the brightness-jump trigger; an EMA of tracked in-gate in-band energy updated only on non-trigger `Locked` ticks, reset to `sumTrack` on acquisition and on coast-expiry reacquisition, zero on track reset), `TrackSnr`, `LockTimeS` (accumulated time in Locked; reset to 0 on track reset), `SimTimeS`, `LastDtS`, `TickCount` (`ulong`, incremented every Evaluate), `CoastTriggerCount` (`uint`, incremented on every coast entry including a trigger that immediately diverges/expires). No handle, entity kind, flare flag or faction is stored. `ResetTrack` clears the track fields (LOS dir/rate, tracked centroid, last centroid error, coast memory/anchor/timers including `PostCoastHoldS`, tracked baseline/SNR, lock time) while preserving gimbal direction (unless overridden), coolant, counters and phase set by the caller.
- **`WriteStateHash` layout (landed, little-endian via `BinaryWriter`; no format tag).** `Phase` `u8`; `Mode` `u8`; seven vectors as 3×`f64` each in order `GimbalDirBody`, `LosDirWorld`, `LosRateWorldRadps`, `TrackCentroidDirBody`, `LastCentroidErrorRd`, `CoastRateMemoryWorldRadps`, `CoastAnchorLosDirWorld` (168 bytes); `CoolantRemainingS` `f64`; `CoolantExhausted` `bool`; then `CoastRemainingS`, `CoastElapsedS`, `PostCoastHoldS`, `TrackIrradianceWm2`, `TrackSnr`, `LockTimeS`, `SimTimeS`, `LastDtS` (`f64` each, 64 bytes); `TickCount` `u64`; `CoastTriggerCount` `u32`. Total **255 bytes** before any outer framing; the world calls it only for ordnance with `IrSeeker != null`, after the SARH block.
- **Diagnostics (not hashed; finite-only).** `Mode`, `Tone` (true iff returned true: `Locked`/`Coasting` with valid estimate), `Snr` (aggregate in-gate SNR used for acquisition/track decisions), `MwirIrradianceWm2` (positive MWIR `MWIR_Cont + MWIR_Plume` contrast of the dominant in-gate dwell; 0 for Gen 1), `SwirIrradianceWm2` (SWIR contrast of the dominant in-gate dwell: positive part for Gen 1, 0 for Gen 2, signed for Gen 3), `NearUvContrastWm2` (signed raw Near-UV contrast `dUv` of the dominant in-gate dwell; 0 outside Gen 3), `Ratio` (Gen 3 dominant-dwell `domMwir / max(domSwir, eps)` using the raw dwell contrasts; 0 for Gen 1/2), `SunExcluded`, `IrccmCoasting` (next state's phase is `Coasting`), `CoastRemainingS` (next state's coast timer), `EffectiveNei` (hot-channel NEI in effect: `NoiseEquivalentIrradianceWm2`, or `UncooledNoiseEquivalentIrradianceWm2` after exhaustion), `JamIrradianceWm2` (total in-band DIRCM on-dome irradiance from all valid beams for the generation/mode — lamps and lasers), `PrimitivesInField` (unoccluded primitives inside the active gate: `FieldOfViewRad`, or `min(IrccmNarrowGateRad, FieldOfViewRad)` while coasting or during the post-coast settling hold), `TrackedIrradianceWm2` (instantaneous admitted in-band irradiance `sumTrack` on this tick), `LampPullIrradianceWm2` (total in-band irradiance of reticle-frequency-coupled modulated arc lamps; 0 outside Gen 1/2), `Dazzled` (in-band **laser** DIRCM at/above `LaserDazzleThresholdWm2`), `IrccmBrightnessJump`/`IrccmCentroidJump` (true on the tick a coast was triggered by that branch; both false outside IRCCM-active `Locked` ticks), `CentroidJumpRad` (`jumpRad`, the angle between the measured centroid LOS and the constant-rate prediction from prior `LosDirWorld`/`LosRateWorldRadps`; 0 when not computed — outside IRCCM-active `Locked` ticks or before `LockTimeS >= 2*dt`), `SpectralRejectedPrimitives` (in-gate dwells rejected by the Gen 3 ratio/Near-UV gate), `CoastTriggerCount` (from `next`), `GimbalAtLimit`, `SlewSaturated`.
- **Inputs.** The kernel consumes only: (a) the blind `ReadOnlySpan<RadiantPrimitive>` scene for this seeker tick (airframe/ordnance thermal templates at live state, physical flares, solar disk — see "World SoA, scene projection, hashing and invariants"); (b) `ReadOnlySpan<DircmBeam>` for all platforms; (c) `OpticalEnvironment` (atmosphere, optional terrain/clouds, sun direction and in-band sun irradiances) through `OpticalPathIntegrator` on `HorizonModel.OpticalGeometric`; (d) the seeker's own body position/velocity/attitude (`sensorBodyToWorld`), prior `IrSeekerState`, `simTimeS` and `dt`. It never reads entity tables, `EntityHandle`, `EntityKind`, `IsFlare`, `FlareKind`, `AfterburnerOn`, `Faction`, or ground-truth target state.
- **Blindness (R-01, S-01, C-04).** `RadiantPrimitive` is blind (Phase 4A). `IrSeekerState` stores only internal estimables and no identity field is stored or passed. Flares and the sun act identically on friendly, hostile and own-ship seekers. `Radiometry_NoEntityIdentityLeak_Test` (test evidence `TBD`: the named fact was not present in the landed test files at draft time) asserts identical lock/rejection decisions and state for the same radiant vector/trajectory labelled as aircraft vs flare.
- **Coolant and effective noise.** On every `Evaluate`, for Gen 2/3 the coolant clock is advanced `CoolantRemainingS = prior.CoolantRemainingS − dt`; if `<= 0` it is clamped to 0 and `CoolantExhausted = true`; once exhausted it stays 0. Gen 1 is always uncooled (`CoolantRemainingS = 0`, `CoolantExhausted = false`). The hot-channel read-noise NEI `nei` is `NoiseEquivalentIrradianceWm2`, switching to `UncooledNoiseEquivalentIrradianceWm2` when `Kind != Gen1Reticle && exhausted` (defaults Gen 2/3: `1e-10 → 2e-5`). There is no separate caged/powered flag in the kernel: every call decrements the clock. The Near-UV channel always uses `NearUvNoiseEquivalentIrradianceWm2` plus its own BLIP term (the uncooled switch applies to the hot channels).
- **Per-primitive optical evaluation and noise.** Boresight for this tick is the gate direction `gateBody` in sensor body FRD: the prior gimbal direction normally; while already `Coasting`, the prior boresight inertially advanced about `ClampRate(CoastRateMemoryWorldRadps, MaxLosRateRadps)` by `dt` (the "free" boresight). Gate radius `gateRad = min(IrccmNarrowGateRad, FieldOfViewRad)` while coasting, else `FieldOfViewRad`; an orthonormal gimbal basis (`right`, `down`) is built from the boresight. For each primitive `k`: `rel = PositionM − sensorPositionM`; skip if `|rel|² <= 1e-12`; `dWorld = rel/|rel|`, `dBody = q⁻¹·dWorld`; `rcomp = dBody·right`, `dcomp = dBody·down`, `fcomp = dBody·gateBody`; `sinθ = sqrt(rcomp² + dcomp²)`, `θ = atan2(sinθ, fcomp)`; skip if `θ > gateRad + 1e-12`; `cosφ = rcomp/sinθ`, `sinφ = dcomp/sinθ` (degenerate `sinθ ≤ 1e-12`: `cosφ = 0`, `sinφ = 1`); `rNorm = clamp(θ / FieldOfViewRad, 0, 1)`. Hot channels use the positive part of the integrator's signed contrast, Near-UV uses the signed value (`dUv`, positive for emission, negative for silhouette). `OpticalPathIntegrator.Evaluate` is called with `FromM = sensorPositionM`, `ToM = primitive.PositionM`, `Target = primitive`, `IfovRad = FieldOfViewRad`, `Bands` = `SWIR` (Gen 1); `MWIR_Cont | MWIR_Plume` (Gen 2); `SWIR | MWIR_Cont | MWIR_Plume` (Gen 3 ratio); `NearUv | SWIR | MWIR_Cont | MWIR_Plume` (Gen 3 Near-UV and night fallback — both evaluate every channel so all diagnostics are populated). Occluded paths are skipped and not counted in `PrimitivesInField`; unoccluded primitives inside the gate increment `inField` even if later rejected by a spectral gate. Band noise irradiances: `n_sw = sqrt(nei² + c_swir·bg_sw)`, `n_mw = sqrt(nei² + c_mwir·(bg_mc + bg_mp))`, `n_uv = sqrt(nei_uv² + c_uv·bg_uv)`, using the integrator's per-band `GetBackgroundPixelIrradianceWm2` (target-plane sky/terrain plus foreground `L_path` over the IFOV) and the spec BLIP coefficients; non-positive/non-finite values fall back to the read NEI. The kernel applies `N_eff² = NEI² + c_b·E_bgPixel` directly with `c_b` in W/m², as documented on `IrSeekerSpec`; `GetBackgroundPixelIrradianceWm2` and the BLIP coefficients are Phase 4A/4B inputs used as-is.
- **SNR.** `sumTrack` is the sum of admitted in-band contrast irradiance over all admitted in-gate dwells; `bestNoise` is the band noise of the single strongest admitted dwell (largest admitted `e`; if none, `bestNoise = nei`); `SNR = sumTrack / bestNoise` (0 when no admittance). Acquisition requires `SNR ≥ AcquisitionSnrThreshold` (default 2.0); holding a lock or reacquiring after coast requires `SNR ≥ TrackSnrThreshold` (default 1.4). `Tone` is true only when an estimate is emitted (`Locked`/`Coasting`).
- **Gimbal slew (`SlewGimbal`).** Per axis the command is `rate = ReticleGainRadpsPerUnit · error` (rad/s); if the magnitude `sqrt(rateR² + rateD²) > MaxSlewRateRadps` both axes are scaled and `SlewSaturated` is reported. Angular increments `aR = clamp(rateR·dt, −0.5, 0.5)`, `aD = clamp(rateD·dt, −0.5, 0.5)`; the new body boresight is `normalize(start + right·tan(aR) + down·tan(aD))`, then clamped to `GimbalLimitRad` around body `+X` (if the clamped direction differs, `GimbalAtLimit` is reported). The error vectors are defined per generation below.
- **Phase machine (exact decisions).** Order each tick: coolant advance → gimbal basis / coast advance → mode selection (Near-UV day/night) → sun cone evaluation → DIRCM beam sums/lamp pull → dwell accumulation → SNR/centroid/command → **sun/dazzle exclusion first**, then the phase branch. At the top: `gimbalPriorBody = normalize(prior.GimbalDirBody)`; `boresightPriorWorld = rotate(q, gimbalPriorBody)`; `wasCoasting = prior.Phase == Coasting`; `settling = prior.Phase == Locked && prior.PostCoastHoldS > 0`; `gateBody = gimbalPriorBody`, except while `wasCoasting` it is `q⁻¹·normalize(rotate(boresightPriorWorld, ClampRate(prior.CoastRateMemoryWorldRadps, MaxLosRateRadps), dt))` (the inertially advanced free boresight, fallback prior gimbal). The gimbal basis is built around `gateBody`. Gate radius `gateRad = (wasCoasting || settling) ? min(IrccmNarrowGateRad, FieldOfViewRad) : FieldOfViewRad`. Sun exclusion and dazzle are evaluated before the phase branch and always win.
  - *Sun excluded or dazzled:* `ResetTrack`; `Phase = prior.Phase == Searching ? Searching : Lost`; gimbal holds its prior direction; no estimate, `Tone = false`. An existing lock is broken and reacquisition is required even after the cone clears/beam stops.
  - *Prior `Locked`:* `irccmActive = (Gen 2 || (Gen 3 && mode == RosetteFallback)) && !settling`. Track valid iff `sumTrack > 0 && centroidWorld != 0 && SNR ≥ TrackSnrThreshold`; if invalid → `ResetTrack`, `Phase = Lost`, gimbal holds prior, no estimate. Otherwise compute triggers only when `irccmActive`. **Brightness jump:** with `baselineE = prior.TrackIrradianceWm2`, `brightJump = baselineE > 0 && sumTrack > IrccmBrightnessJumpEta * baselineE` (default `eta = 1.5`; the comparison is against the EMA baseline, not the previous raw sample, so a flare that ignites over tens of milliseconds still triggers before the baseline adapts). **Centroid jump:** only when `prior.LockTimeS ≥ 2·dt − 1e-12` and prior `LosDirWorld` is nonzero: `predicted = normalize(rotate(prior.LosDirWorld, ClampRate(prior.LosRateWorldRadps, MaxLosRateRadps), dt))`; `jumpRad = angle(centroidWorld, predicted)`; `centJump = jumpRad > IrccmCentroidStepRad` (default `0.0087266 rad = 0.5°`). On either trigger: `duration = clamp(IrccmCoastDurationS, IrccmCoastMinS, IrccmCoastMaxS)`; `mem = ClampRate(prior.LosRateWorldRadps, MaxLosRateRadps)`; `freeWorld = normalize(rotate(priorBoresight, mem, dt))`; `actualWorld = clamp freeWorld to GimbalLimitRad`; `diverged = angle(freeWorld, actualWorld) > FieldOfViewRad`; `remaining = duration − dt`; `elapsed = 0`. If `diverged || remaining <= 0` → `ResetTrack`, `Phase = Lost`, gimbal = actualWorld, `CoastTriggerCount++`, no estimate. Otherwise → `Phase = Coasting`, gimbal = actualWorld, `CoastRateMemoryWorldRadps = mem`, `CoastAnchorLosDirWorld = prior.LosDirWorld` (prior boresight if zero), `CoastRemainingS = remaining`, `CoastElapsedS = 0`, `PostCoastHoldS = 0`, `LosDirWorld = actualWorld`, `LosRateWorldRadps = mem`, `CoastTriggerCount++`; estimate `FromAngleRate(actualWorld, mem, 0.0, ClosingSpeedSource.NominalConstant)`; `Tone = true`. If no trigger: `SlewGimbal` from `gimbalPriorBody` with the generation error vector → `newGimbalBody`; if `angle(centroidWorld, rotate(q, newGimbalBody)) > FieldOfViewRad` → `ResetTrack`, `Phase = Lost`, gimbal = newGimbalBody (gimbal stop/slew saturation let the tracked centroid leave the IFOV); otherwise `Phase = Locked`, gimbal = newGimbalBody, `LosDirWorld = centroidWorld`, `TrackCentroidDirBody = q⁻¹·centroidWorld`, `LastCentroidErrorRd = (eTR, eTD, 0)`, coast memory/anchor/timers cleared, baseline adapted: `α = dt > 0 ? 1 − exp(−dt / IrccmBrightnessBaselineTauS) : 0` (default `τ = 0.5 s`); `updatedBaseline = prior.TrackIrradianceWm2 + (sumTrack − prior.TrackIrradianceWm2)·α`, falling back to `sumTrack` if non-finite or non-positive; `PostCoastHoldS = prior.PostCoastHoldS > 0 ? max(0, prior.PostCoastHoldS − dt) : 0`; `TrackIrradianceWm2 = updatedBaseline`, `TrackSnr = SNR`, `LockTimeS += dt`; LOS rate `= clamp(cross(centroidWorld, (centroidWorld − prior.LosDirWorld)/dt), MaxLosRateRadps)` when `dt > 0` and prior `LosDirWorld` is nonzero, else zero; estimate `FromAngleRate(centroidWorld, rate, 0.0, NominalConstant)`; `Tone = true`.
  - *Prior `Coasting`:* the gate/geometry were already evaluated around the advanced free boresight `freeWorld = gateWorld`; `actualWorld = clamp freeWorld to GimbalLimitRad`; `diverged = angle(freeWorld, actualWorld) > FieldOfViewRad`; `elapsed = prior.CoastElapsedS + dt`; `remaining = prior.CoastRemainingS − dt`; `decay = exp(−IrccmCoastRateDecayPerS·elapsed)`; `memOut = rateMemory·decay` where `rateMemory = ClampRate(prior.CoastRateMemoryWorldRadps, MaxLosRateRadps)`. If diverged → `ResetTrack`, `Phase = Lost`, gimbal = actualWorld, no estimate. Else if `remaining > 0` → stay `Coasting`, gimbal = actualWorld, `CoastRemainingS = remaining`, `CoastElapsedS = elapsed`, `PostCoastHoldS = 0`, `LosDirWorld = actualWorld`, `LosRateWorldRadps = memOut`; estimate `FromAngleRate(actualWorld, memOut, 0.0, NominalConstant)`; `Tone = true`. Else (coast complete, `remaining <= 0`): reacquisition requires `sumTrack > 0 && centroidWorld != 0 && SNR ≥ TrackSnrThreshold`; if so `SlewGimbal` from the free `gateBody` using the centroid error `(eTR, eTD)` and accept only if the new boresight is within `FieldOfViewRad` of `centroidWorld`; on success → `Phase = Locked`, gimbal = new body direction, `LosDirWorld = centroidWorld`, `LosRateWorldRadps = memOut` (the decayed memory rate carried into the new lock), `TrackCentroidDirBody`, `LastCentroidErrorRd = (eTR, eTD, 0)`, coast memory/anchor/timers cleared, **`PostCoastHoldS = IrccmCoastMinS`**, **`TrackIrradianceWm2 = sumTrack` (baseline reset)**, `TrackSnr = SNR`, `LockTimeS += dt`, estimate `FromAngleRate(centroidWorld, memOut, 0.0, NominalConstant)`, `Tone = true`; otherwise `ResetTrack`, `Phase = Lost`, gimbal = actualWorld, no estimate. Reacquisition does not select a peak by identity: it sums whatever admitted primitives lie inside the narrowed gate around the inertially extrapolated boresight, and accepts the combined centroid if the SNR and IFOV checks pass.
  - *Prior `Searching` or `Lost`:* caged/slaved — the gimbal holds its prior direction and no autonomous scan occurs. Acquired iff `sumTrack > 0 && centroidWorld != 0 && SNR ≥ AcquisitionSnrThreshold`. If acquired: `SlewGimbal(priorGimbal, cmd error, dt)`; if the centroid is then outside the IFOV → `ResetTrack`, `Phase = Lost`, gimbal = new direction; otherwise → `Phase = Locked`, gimbal = new direction, `LosDirWorld = centroidWorld`, `LosRateWorldRadps = 0` (zero on the acquisition tick), `TrackCentroidDirBody = q⁻¹·centroidWorld`, `LastCentroidErrorRd = (eTR, eTD, 0)`, coast fields cleared, `PostCoastHoldS = 0`, `TrackIrradianceWm2 = sumTrack` (baseline starts at the first tracked energy), `TrackSnr = SNR`, `LockTimeS = dt`; estimate `FromAngleRate(centroidWorld, default, 0.0, NominalConstant)`; `Tone = true`. If not acquired: `ResetTrack`, `Phase = prior.Phase == Lost ? Lost : Searching`, gimbal holds prior, `TrackSnr = 0`.
  - *Post-coast settling hold.* After a successful coast-expiry reacquisition, `PostCoastHoldS = IrccmCoastMinS` (default 0.4 s). While the seeker is `Locked` with `PostCoastHoldS > 0`, the dwell gate stays narrowed to `min(IrccmNarrowGateRad, FieldOfViewRad)` around the actual gimbal boresight and the IRCCM triggers are disabled (`irccmActive && !settling`). Each non-trigger `Locked` tick decrements the hold by `dt` to a floor of zero; once it reaches zero the gate returns to the full IFOV and the triggers re-arm. This gives a flare that separated during the coast time to drift out of the full IFOV before full-IFOV tracking resumes. The hold is part of the hashed state; it is zero on ordinary acquisition, during coast, and after any track reset.
- **Output estimate.** Every `tone == true` estimate is `OrdnanceTrackEstimate.FromAngleRate(losDirWorld, losRateWorldRadps, closingSpeedMps: 0.0, closingSpeedSource: ClosingSpeedSource.NominalConstant)` — `AngleRateOnly`, zero Cartesian position/velocity/acceleration, zero measured closing speed, world LOS = centroid (or gimbal world direction during coast), LOS rate = finite-difference centroid rate (or zero on acquisition) or clamped rate memory (decaying output during coast). The world stores `default` unless `tracked && estimate.Valid` and, for `AngleRateOnly`, `AngleRateTrackHasUsablePnClosure(estimate, guidance)`; guidance then substitutes `guidance.NominalClosingSpeedMps` via `EffectiveAngleRateClosingSpeed`, so a passive IR asset must author `nominal_closing_speed_mps > 0` for PN-like angle-rate laws (or use `PurePursuit`). `SimWorld.SetOrdnanceTrack` rejects externally injected tracks for both passive IR and passive SARH ordnance (`InvalidOperationException("A passive IR ordnance derives its track from its seeker and does not accept injected tracks.")` / `"A passive SARH ordnance derives its track from its seeker and does not accept injected tracks."`).

### Gen 1 — `IrGen1Reticle` (`ir_seeker.kind: gen1_reticle`; always `IrSeekerMode.ReticleAm`)

- **Detector and defaults.** Inherently uncooled PbS `SWIR` spin-scan AM reticle; `gen1_reticle` defaults: `NoiseEquivalentIrradianceWm2 = 5e-8`, `UncooledNoiseEquivalentIrradianceWm2 = 5e-8`, `CoolantDurationS = 0`, `FieldOfViewRad = 0.05` (2.86° half-angle), `GimbalLimitRad = 0.45` (25.8° from body `+X`), `MaxSlewRateRadps = 1.0472` (60°/s), `ReticleGainRadpsPerUnit = 1.5`, `ReticleSpinHz = 100`, `DeadZoneRadius = 0.15`, `LinearZoneRadius = 0.45`, SNR thresholds 2.0/1.4, `MaxLosRateRadps = 5.0`. Tail-aspect-only engagement is emergent from the physical SWIR signature against the BLIP noise floor (only hot nozzle/turbine cavities and afterburner/plume exceed it); the kernel has no aspect test, target flag or `IsFlare` branch. Guidance is authored as `guidance_computer: analog_rate_loop`, `nav_sensors: [roll_rate_damper]` (no vertical reference → no gravity compensation) and `handoff_mode: lobl_fov_only`.
- **Polar AM reticle summation.** With `e = swPos = max(dSwir, 0)` for each unoccluded in-gate primitive and `w = 0` if `rNorm ≤ DeadZoneRadius`, else `w = min((rNorm − DeadZoneRadius)/(LinearZoneRadius − DeadZoneRadius), 1)`: the kernel accumulates `sumEw = Σ e·w`, `numWR = Σ e·w·rNorm·cosφ`, `numWD = Σ e·w·rNorm·sinφ` (energy-weighted, dead-zone-windowed centroids); for detection/SNR it uses `sumTrack = Σ e`, `numR = Σ e·rNorm·cosφ`, `numD = Σ e·rNorm·sinφ`, `bestSignal = max e` with its SWIR noise `n_sw`; the world centroid is `centroidWorld = normalize(Σ e·dWorld)`; `eTR = numR/sumTrack`, `eTD = numD/sumTrack`. The gimbal command error is `cmdR = (numWR + lampPullR) / max(sumEw, bestNoise)`, `cmdD = (numWD + lampPullD) / max(sumEw, bestNoise)` (denominator floor = strongest admitted dwell noise). A source in the central dead zone contributes zero numerator and zero `sumEw`; sources outside the IFOV are excluded. Detection/SNR still includes dead-zone energy (`sumTrack = Σ e`).
- **Modulated arc-lamp DIRCM pull.** Only `DircmKind.ArcLamp` beams with `Valid == true`, `ModulatedAtReticle == true`, positive in-band SWIR (`Swir` + any `Laser1064/1540` values) and `|ModulationFrequencyHz − ReticleSpinHz| ≤ IrccmLampFrequencyToleranceHz` (default 2.0 Hz) couple. The lamp's apparent direction is `normalize(beam.OriginM − sensorPositionM)` (if zero, `−beam.DirectionWorld`); expressed in the gate body basis it must lie within `FieldOfViewRad` of the boresight. With `φ_j = atan2(jd, jr)` (gimbal right/down), `Δφ_jam(t) = beam.ModulationPhaseOffsetRad + 2π·(f_beam − ReticleSpinHz)·simTimeS`, `θ_j = φ_j + Δφ_jam(t)`: `lampPullR += lampBand·cos θ_j`, `lampPullD += lampBand·sin θ_j`, `lampPullTotal += lampBand` (diagnostic `LampPullIrradianceWm2`; the explicit phase is `ModulationPhaseOffsetRad` plus any frequency difference from the reticle spin). The pull is added to the centroid numerator and drives the gimbal off the aircraft even when the lamp is colocated with the fuselage. A lamp outside the IFOV, out of band, blocked by the DIRCM chain, unmodulated, or outside the frequency tolerance produces no pull. Because defaults are Gen 1 `ReticleSpinHz = 100 Hz` and arc-lamp `ModulationFrequencyHz = 275 Hz`, a default Gen 1 asset and a default lamp do not couple unless the asset/lamp frequencies are matched within tolerance (Gen 2/3 defaults are `275 Hz` and do couple with the default lamp). In-band lamp energy does **not** trigger `Dazzled`/sun-exclusion logic (`Dazzled` counts laser beams only).
- **Vulnerability.** Zero kinematic IRCCM: a single MTV flare whose SWIR contrast dominates the numerator captures the centroid; the sun inside the exclusion cone or an in-band laser at/above `LaserDazzleThresholdWm2` breaks/refuses lock.

### Gen 2 — `IrGen2Rosette` (`ir_seeker.kind: gen2_rosette`; always `IrSeekerMode.RosetteFm`)

- **Detector and defaults.** Cryogenically cooled 77 K InSb `MWIR_Cont + MWIR_Plume` con-scan FM / rosette seeker; all-aspect engagement is emergent from MWIR plume/skin/nozzle radiometry. `gen2_rosette` defaults: `NoiseEquivalentIrradianceWm2 = 1e-10`, `UncooledNoiseEquivalentIrradianceWm2 = 2e-5`, `CoolantDurationS = 60`, `MwirBlipNoiseCoefficientWm2 = 8e-11`, `FieldOfViewRad = 0.035` (2.0°), `GimbalLimitRad = 0.90` (51.6°), `MaxSlewRateRadps = 1.0472` (60°/s), `ReticleGainRadpsPerUnit = 1.4`, `ReticleSpinHz = 275`, `DeadZoneRadius = 0.0`, `LinearZoneRadius = 1.0`, SNR thresholds 2.0/1.4, `MaxLosRateRadps = 5.0`, `IrccmBrightnessJumpEta = 1.5`, `IrccmBrightnessBaselineTauS = 0.5`, `IrccmCentroidStepRad = 0.008726646` (0.5°), `IrccmCoastMinS = 0.4`, `IrccmCoastMaxS = 1.2`, `IrccmCoastDurationS = 0.8`, `IrccmNarrowGateRad = 0.013089969` (0.75°), `IrccmCoastRateDecayPerS = 0.25`, `IrccmLampFrequencyToleranceHz = 2.0`. Guidance `analog_rate_loop` + `[roll_rate_damper]` + `lobl_fov_only`.
- **Energy-weighted centroid tracking.** For each unoccluded in-gate primitive, `e = mwir = max(dMwIRCont, 0) + max(dMwIRPlume, 0)`; the kernel accumulates `sumTrack = Σ e`, `numR = Σ e·rNorm·cosφ`, `numD = Σ e·rNorm·sinφ`, and `centroidWorld = normalize(Σ e·dWorld)`; `eTR = numR/sumTrack`, `eTD = numD/sumTrack`; `bestSignal = max e` with its MWIR noise `n_mw`. The gimbal command error is `cmdR = (numR + lampPullR) / max(sumTrack, bestNoise)`, `cmdD = (numD + lampPullD) / max(sumTrack, bestNoise)` — energy-weighted normalised centroid error plus reticle-frequency arc-lamp pull with the same coupling rule as Gen 1 (in-band MWIR, `|f_beam − 275 Hz| ≤ tolerance`, apparent lamp direction within the IFOV). No dead zone. `LastCentroidErrorRd = (eTR, eTD, 0)` is stored each tracked tick. `TrackIrradianceWm2` in state is the EMA reference baseline `E_baseline` (starts at `sumTrack` on acquisition/reacquisition and is adapted on non-trigger Locked ticks); `TrackedIrradianceWm2` in diagnostics is this tick's instantaneous `sumTrack`.
- **Dual-trigger kinematic IRCCM (active while `Locked` for Gen 2 and for Gen 3 in `RosetteFallback`, except during the post-coast settling hold `!settling`).** Both branches are evaluated only on IRCCM-active ticks and reported in `IrccmBrightnessJump`/`IrccmCentroidJump`. **Brightness trigger:** `prior.TrackIrradianceWm2 > 0 && sumTrack > IrccmBrightnessJumpEta · prior.TrackIrradianceWm2` (default `eta = 1.5`, i.e. the current in-gate energy must exceed 150% of the tracked baseline; `Validate` only requires finite positive eta). The baseline is an EMA of tracked in-gate energy with time constant `IrccmBrightnessBaselineTauS` (default 0.5 s): on each non-trigger Locked tick `E_baseline ← E_baseline + (sumTrack − E_baseline)·(1 − exp(−dt/τ))`, reset to `sumTrack` on acquisition/reacquire. The EMA is deliberately slower than a physical MTV ignition ramp, so a flare that brightens over tens of milliseconds still registers as a jump before the baseline adapts. **Centroid trigger:** once `prior.LockTimeS ≥ 2·dt` the angle between the measured centroid LOS and the one-step constant-rate prediction from prior `LosDirWorld`/`LosRateWorldRadps` must exceed `IrccmCentroidStepRad` (default `0.5°`); it is not a comparison of consecutive raw centroid errors. Either trigger enters the gimbal rate-memory coast with effective duration `clamp(IrccmCoastDurationS, IrccmCoastMinS, IrccmCoastMaxS)` (defaults 0.8 s clamped to [0.4, 1.2] s), advancing the gimbal about `mem = ClampRate(prior.LosRateWorldRadps, MaxLosRateRadps)` and clamping to `GimbalLimitRad`. If the gimbal cannot follow the free trajectory (`angle(freeWorld, actualWorld) > FieldOfViewRad`) or `duration − dt <= 0`, the trigger ends immediately in `Lost` (no coast state). Otherwise the trigger tick reports `Phase = Coasting`, `LosDirWorld = actualWorld`, `LosRateWorldRadps = mem`, `CoastRemainingS = duration − dt`, `CoastElapsedS = 0`, `PostCoastHoldS = 0`, and emits an `AngleRateOnly` `NominalConstant` estimate at the coast aim/rate. (Exact branch code is the `Locked` branch of `IrSeekerKernel.Evaluate` summarized under "Phase machine".)
- **Coast dynamics, reacquisition and post-coast settling.** On each subsequent tick the gate is evaluated around the inertially advanced free boresight; the kernel keeps the gimbal clamped (`GimbalAtLimit` if clamped) and treats `angle(freeWorld, actualWorld) > FieldOfViewRad` as divergence → `Lost`. While `remaining = prior.CoastRemainingS − dt > 0`: stays `Coasting`, `elapsed = prior.CoastElapsedS + dt`, `LosDirWorld = actualWorld`, emitted `LosRateWorldRadps = memOut = rateMemory·exp(−IrccmCoastRateDecayPerS·elapsed)` (default decay `0.25 /s`); the physical gimbal keeps its memorised rate while the *output* rate decays; estimate uses `(actualWorld, memOut)` and `Tone = true`. During coast, sun exclusion/laser dazzle still break the lock first; SNR is not re-evaluated until expiry. On the expiry tick (`remaining <= 0`): reacquire if `sumTrack > 0 && centroidWorld != 0 && SNR ≥ TrackSnrThreshold` and slewing from the free gate direction toward the centroid error keeps the centroid within `FieldOfViewRad`; success → `Locked` with `LosDirWorld = centroidWorld`, `LosRateWorldRadps = memOut` (the decayed memory rate carried into the new lock), `TrackIrradianceWm2 = sumTrack` (baseline reset), `TrackSnr = SNR`, `LockTimeS += dt`, `PostCoastHoldS = IrccmCoastMinS` (default 0.4 s), estimate `(centroidWorld, memOut)`; failure → `ResetTrack`, `Lost`. There is no per-peak identity selection: the narrowed gate `min(IrccmNarrowGateRad, FieldOfViewRad)` (default 0.75°) around the inertially extrapolated boresight removes decelerating flares, and the combined admitted centroid is accepted if SNR and IFOV checks pass. During the settling hold the dwell gate stays narrowed around the actual gimbal boresight and the IRCCM triggers are disabled until `PostCoastHoldS` counts down to zero at `dt` per non-trigger Locked tick; by then a flare that separated from the target has drifted out of the full IFOV, so full-IFOV tracking resumes without recapturing it. Exit-gate capture percentages and acquisition ranges are test measurements and are recorded as `TBD` in the handoff until the lead supplies final logs; the kernel defines only the deterministic physics above.
- **Coolant.** Consumed one `dt` per `Evaluate` for Gen 2/3; at exhaustion `CoolantExhausted = true`, `EffectiveNei` switches to `2e-5` W/m² (from `1e-10`) for the hot channels and detection range collapses; the Near-UV channel keeps its own read noise.
- **Limits and vulnerability.** Loss of SNR below 1.4 while locked, sun exclusion, laser dazzle at/above `LaserDazzleThresholdWm2`, gimbal divergence/stop, coast expiry without reacquisition → `Lost`. A modulated in-band arc lamp at the reticle frequency (default 275 Hz) with sufficient in-band irradiance pulls the centroid as in Gen 1 (ALQ-144-class vulnerability). Standard MTV flares trigger the brightness and/or centroid jump and are kinematically rejected by the narrowed-gate coast when their deceleration separates them from the aircraft.

### Gen 3 — `IrGen3TwoColor` (`ir_seeker.kind: gen3_two_color`)

- **Detector and defaults.** Cooled 77 K dual-band seeker with finite coolant (`CoolantDurationS = 60`, `UncooledNoiseEquivalentIrradianceWm2 = 2e-5`), `NoiseEquivalentIrradianceWm2 = 1e-10`, `FieldOfViewRad = 0.035`, `GimbalLimitRad = 1.0472` (60°), `MaxSlewRateRadps = 1.3090` (75°/s), `ReticleGainRadpsPerUnit = 1.6`, `ReticleSpinHz = 275`, SNR thresholds 2.0/1.4, `MaxLosRateRadps = 5.0`, `TwoColorRatioThreshold = 1.5`, `TwoColorNoiseFloorWm2 = 1e-18`, `NearUvNegativeThresholdWm2 = 1e-8`, `NearUvDaylightThresholdWm2 = 1e-5`, `NearUvNoiseEquivalentIrradianceWm2 = 5e-8`. `preferred_mode: none|two_color_ratio` → base mode `TwoColorRatio`; `two_color_near_uv` → base mode `TwoColorNearUv` with per-tick day/night selection. The Gen 2 IRCCM defaults apply unchanged when it is in `RosetteFallback` (`eta 1.5`, baseline `tau 0.5 s`, centroid step `0.5°`, coast `[0.4, 1.2] s` nominal `0.8 s`, narrow gate `0.75°`, decay `0.25 /s`, lamp tolerance `2.0 Hz`); as a Gen 3 kind it never adds the arc-lamp pull vector. It supports off-boresight cueing up to the gimbal limit and optional `RateGyro3Axis` / `VerticalReference` / `ImuIns` nav-sensor bits (gravity compensation only if `VerticalReference` is active). It remains fire-and-forget / LOBL: `ir_seeker.midcourse_datalink: true` is rejected at bake; no LOAL, no multi-sensor fusion.
- **Gimbal command.** For all Gen 3 modes the command error is the energy-weighted centroid `cmdR = eTR`, `cmdD = eTD` — **no lamp pull vector** is added (`lampKindEligible` is false for Gen 3), even in `RosetteFallback`.
- **MWIR + SWIR per-dwell ratio (`TwoColorRatio`).** Each unoccluded in-gate primitive is a dwell with `mwir = max(dMwIRCont,0) + max(dMwIRPlume,0)`, signed `dSwir`, and in-band DIRCM jam totals `jamSwirTotal`, `jamMwirTotal` (summed over all valid `DircmBeam`s for this generation/mode, lamps and lasers alike). The kernel computes `denom = max(dSwir + jamSwirTotal, TwoColorNoiseFloorWm2)`, `numer = mwir + jamMwirTotal`, `ratioK = numer/denom`, and admits the dwell iff `mwir > 0 && ratioK ≥ TwoColorRatioThreshold`. Admitted dwells contribute `e = mwir`; a non-admitted dwell with `mwir > 0 || swPos > 0` increments `SpectralRejectedPrimitives`. Thus in-band SWIR jam collapses the ratio (denominator), MWIR jam raises the numerator. The diagnostic `Ratio` is computed from the **raw** dominant dwell (`domMwir / max(domSwir, eps)`; dominant = largest `mwir`, even if rejected); `MwirIrradianceWm2`/`SwirIrradianceWm2` are that dwell's raw `mwir`/signed `dSwir`. Measured source physics: MTV (`~2100 K`) gives `R ~ 0.40–0.75` and is rejected; jet plume (`~2.5–10.0`) and spectral/pyrophoric flares (`~2.0–5.0`) pass. Atmospheric attenuation is whatever `OpticalPathIntegrator` returns. Rejection is per primitive/dwell, so a spectral flare spatially coincident with a jet passes and can capture the track while MTV is ignored.
- **MWIR + Near-UV daylight silhouette (`TwoColorNearUv`, selected per tick when `preferred_mode: two_color_near_uv`).** The Near-UV variant first calls `EvaluateNearUvBackground`: `OpticalPathIntegrator.Evaluate` along the gate boresight at ranges `5000`, `1000`, `200` m in turn (first unoccluded), `Bands = NearUv`, `IfovRad = FieldOfViewRad`, `Target = default`, and reads `GetBackgroundPixelIrradianceWm2(NearUv)`. If that boresight near-UV background irradiance is `> NearUvDaylightThresholdWm2` the tick's mode is `TwoColorNearUv` (daytime), otherwise `RosetteFallback` (night). In daytime each unoccluded in-gate primitive has `uv = dUv + jamNearUvTotal` (signed raw near-UV contrast plus in-band near-UV jam); it is admitted as a silhouette iff `uv < −NearUvNegativeThresholdWm2` (strictly below minus 1e-8 W/m²), contributing `e = −uv` with Near-UV noise `n_uv`. Positive-emission dwells (MTV in near-UV) are rejected; a dwell is counted in `SpectralRejectedPrimitives` when not a silhouette and `dUv != 0 || mwir > 0 || swPos > 0`. The dominant diagnostic dwell is the one with largest `|dUv|` (raw signed contrast); `NearUvContrastWm2 = domUv` stays signed, and `Ratio` is still reported from that dwell's raw MWIR/SWIR. At night the mode is `RosetteFallback`: `e = mwir` for every in-gate primitive with no spectral gate, the Gen 2 IRCCM triggers/coast/reacquisition apply (see Gen 2), and the gimbal command remains the centroid (no lamp pull). In-band MWIR/SWIR lamps are not spectrally gated at night and affect only `JamIrradianceWm2`; laser dazzle at/above threshold still breaks lock. `Mode` in state/diagnostics records the actual tick mode (`TwoColorNearUv` or `RosetteFallback`), while `InitializeState`/the first pre-tick state report the base mode `TwoColorNearUv`.
- **Vulnerability.** Standard MTV flares are rejected by day by both the SWIR ratio and the Near-UV emission sign; a spectral-matched/pyrophoric flare (`R_m ≥ 1.5`) can capture a dwell when combined with kinematic separation, and in Near-UV mode a decoy must also present negative near-UV contrast (silhouette-like) to be admitted. At night the Near-UV discriminant is dropped and only MWIR + rosette kinematics remain. In-band laser DIRCM at/above `LaserDazzleThresholdWm2` dazzles/saturates and breaks lock; in-band SWIR/MWIR/near-UV lamp or laser energy shifts the spectral gates through the jam totals above.

### Sun exclusion and laser dazzle (all generations; landed logic)

- **Solar input.** The world emits the sun as a physical opaque broadband `RadiantPrimitive` only while `eoIrSunDirectionWorld.Z > 0`, at `receiverPosM + sunDir·5000 m`, radius `5000·0.00465 m`, projected area `π(0.00465)²·5000²`, band intensities `environment.Sun*IrradianceWm2·5000²`; clouds/horizon attenuate it through the same `OpticalPathIntegrator` path as any primitive. At night (`Z ≤ 0`) no solar primitive is emitted.
- **`SunExcluded`.** Computed before the phase branch: `sunAngle = angle(gateWorld, sunDir)` (gate boresight vs normalized environment sun direction); `withinSunCone = sunDirValid && sunAngle ≤ SunExclusionHalfAngleRad` (default `0.261799 rad = 15°`). `envSunInBand` is the environment's in-band solar irradiance when `sunDir.Z > 0`, with each contributing band attenuated by `OpticalPathIntegrator.ComputeSunTransmittance(band, sensorPositionM, environment)` along the observer-to-sun ray: clear-air slant extinction, cloud optical depth along that same ray, and terrain occlusion (zero behind terrain, when `sunDir.Z <= 0`, or when cloud optical depth reaches the raymarcher's dense-deck opacity early-exit depth of 6.9; a deck at that depth is treated as opaque to direct solar irradiance, consistent with the DIRCM `MinUsefulTransmittanceLin` opacity rule). Bands: Gen 1 `SunSwir`; Gen 2 `SunMwirCont + SunMwirPlume`; Gen 3 `TwoColorNearUv` = `SunNearUv + SunMwirCont + SunMwirPlume`, `RosetteFallback` = `SunMwirCont + SunMwirPlume`, ratio = `SunSwir + SunMwirCont + SunMwirPlume`; otherwise 0. `sunPrimDazzle` is set when any primitive within `SunExclusionHalfAngleRad` of the sun direction (checked before the tracking-gate reject, so an unoccluded solar disk outside the IFOV still counts) has positive in-band contrast `swPos + mwir + max(dUv, 0) ≥ SunDazzleThresholdWm2` (default `1e-3`) along an optical path that is neither occluded nor at dense-deck opacity (`result.CloudOpticalDepth < 6.9`). `SunExcluded = withinSunCone && (envSunInBand ≥ SunDazzleThresholdWm2 || sunPrimDazzle)`. Sun exclusion breaks an existing lock or refuses acquisition, resets the track and holds the gimbal; dense cloud or the horizon evaluated by the integrator removes the dazzle.
- **`Dazzled`.** `jamInBand` sums over all valid `DircmBeam`s the on-dome irradiance in bands the generation/mode uses: Gen 1 `Swir + Laser1064 + Laser1540`; Gen 2 `MwirCont + MwirPlume`; Gen 3 `TwoColorNearUv` = `NearUv + Uvc + MWIR`, `RosetteFallback` = `MWIR`, ratio = `SWIR + MWIR`. `laserJamInBand` is the subset from `beam.Kind == DircmKind.Laser`; `dazzled = laserJamInBand >= LaserDazzleThresholdWm2` (default `1e-3`). Arc-lamp beams never trigger `Dazzled`; in-band laser at/above threshold breaks/refuses lock exactly like sun exclusion (checked first, track reset). `JamIrradianceWm2` reports `jamInBand` (lamps + lasers). Separately, the Gen 3 ratio/silhouette gates add `jamSwirTotal`, `jamMwirTotal` or `jamNearUvTotal` per dwell as described above; Gen 1/2 use lamp energy only through the reticle-frequency pull vector (and laser through dazzle).
- These are physical thresholds, not target flags. Exact realizations are in `IrSeekerKernel.Evaluate` (sun/mode/DIRCM sums near the top of the method; decision branch after dwell accumulation).

### DIRCM physical kill chain (`DircmKernel.cs`)

- **Types.** `DircmKind : byte { ArcLamp = 0, Laser = 1 }`; `DircmSpec` (authored turret, class, validated by `Validate()`); `DircmCue` (external cue struct); `DircmState` (immutable record struct turret/jitter/RNG/engagement state); `DircmBeam` (physical beam delivered on one tick); `DircmDiagnostics` (per-stage finite diagnostics). `role: dircm` packs load into `SimDefSet.Dircms` (`SimDefRole.Dircm = 10`); `SimWorld` holds `DircmSpec?[] dircmSpecs`, `SensorMountSpec[] dircmMounts`, `DircmState[] dircmStates`, `DircmBeam[] dircmBeams`, `DircmDiagnostics[] dircmDiagnostics`, `DircmCue[] dircmCues`. Schema in `Docs/SENSOR_SCHEMA.md#role-dircm`.
- **Kernel surface.**
  `DircmState DircmKernel.InitializeState(DircmSpec spec, ulong seed)` (validates spec; seeds SplitMix64 → two xorshift128+ words; idle, unengaged, turret parked at the in-FOR position nearest `(0,0)`; zero jitter); `bool DircmKernel.Evaluate(DircmSpec spec, in DircmState prior, in DircmCue cue, Vec3d originM, Quatd mountToWorld, in OpticalEnvironment environment, double simTimeS, double dt, out DircmState next, out DircmBeam beam, out DircmDiagnostics diagnostics)` (returns `beam.Valid`; `spec.Validate()` on every call; `dt >= 0` finite; `originM` finite; `mountToWorld` unit quaternion; prior state validated for finite turret/jitter values, RNG-word consistency with `JitterRngInitialized`, engaged stored-cue unit direction/positive range/dome cosine/radiometric-only passband, and zero stored fields while disengaged; the one parking exception is that finite turret angles outside the authored FOR — including the all-zero default prior for a ventral-only spec — are accepted and parked into the FOR before slewing, and the produced next state then satisfies `ValidateState`); `double ComputeDomeTransmission(double cosineAlphaObs)`; `void WriteStateHash(in DircmState state, BinaryWriter writer)`; `void ValidateState(in DircmState state, DircmSpec spec)` (throws `InvalidOperationException`); constants `MinUsefulTransmittanceLin = 1e-3`, `DefaultJitterSeed = 0x44495243504A4954UL`, `StateHashVersion = 1u`. Pure, zero-allocation, memoryless in `simTimeS` except through `dt` and state.
- **1. Cueing.** The DIRCM accepts only the external `DircmCue` set through `SimWorld.SetDircmCue(handle, in cue)` (`ClearDircmCue(handle)` releases) or a prior stored cue. `DircmCue` fields: `Valid`, `DirectionWorld` (world ENU direction from the turret toward the threat; need not be exactly unit, normalized on acceptance; zero/non-finite rejected), `RangeM` (external range to the threat, finite `> 0`), `VictimPassband` (`SpectralBandMask`; `None` = unknown/unrestricted, else must be a subset of `AllRadiometric`), `DomeCosineAlpha` (`cos(alpha_obs)` in `[0, 1]`; `0` is a valid grazing rim with zero dome transmission, not an unset sentinel), `CueToken` (opaque external ID; `0` anonymous). `SetDircmCue` validates the handle is a live platform with a DIRCM mount and, for a valid cue, a unit direction (`| |u|² - 1 | <= 1e-6`), positive finite range, dome cosine in `[0,1]`, radiometric-only passband; invalid inputs throw `ArgumentOutOfRangeException`; `Valid == false` releases. The kernel enforces the same radiometric-only victim-passband rule on a Valid cue: a cue carrying a laser-line or undefined bit is rejected with `CueRejectedInvalidFields` (previous engagement continues), and `ValidateState`/prior validation reject stored passbands outside `AllRadiometric`. The kernel never reads entity, faction, flare or seeker identity; MAWS cueing is 4D.
- **Token / one-active-threat rule.** `Valid == false` releases any engagement (state returns idle, beam invalid/zero, turret holds last aim, jitter keeps running). A Valid cue with invalid fields is rejected and the previous stored engagement continues. While engaged with a nonzero active token, a Valid cue with a different nonzero token is ignored (`CueIgnoredCompetingToken`) and the stored cue continues: one active threat per turret. A Valid cue with the same token, token `0` while a nonzero token is active (stored token retained), or any Valid cue while idle/anonymous updates the stored direction/range/passband/dome cosine. Releasing clears the token so a later new token is accepted.
- **2. Turret FOR, slew and capacity.** Turret pointing is expressed in the mount frame (FRD): `az = atan2(Y, X)` positive right, `el = atan2(-Z, sqrt(X^2 + Y^2))` positive up. The raw cue direction is transformed into the mount frame; `InFieldOfRegard` is true when its azimuth and elevation lie within the authored bounds (`azimuth_min/max_rad` within `[-π, π]`, `elevation_min/max_rad` within `[-π/2, π/2]`, `min < max`). The desired aim is the clamped cue; the actual turret angles slew toward it by at most `MaxSlewRateRadps * dt` per axis and are clamped to the FOR (parked inside the FOR when idle). `aimLocal = (cos el cos az, cos el sin az, -sin el)` in the mount frame, rotated to world by `mountToWorld`; the actual aim (not the cue) is the beam direction. Aim error is measured in the actual aim's tangent plane: `aimErrorAz = atan2(dot(cueLocal, e_az), dot(cueLocal, aimLocal))`, `aimErrorEl = atan2(dot(cueLocal, e_el), dot(cueLocal, aimLocal))`, with `e_az = (-sin az, cos az, 0)` and `e_el = (-sin el cos az, -sin el sin az, -cos el)`. The FOR is a hard mask modelling airframe/fuselage/wing masking (no mesh raycast). Out-of-FOR cue, a turret still slewing onto the cue (aim error large), or a competing active cue yields zero/invalid beam. The world skips a destroyed airframe's DIRCM (clears beam/diagnostics to default without advancing the state).
- **3. Optical propagation and band match.** `EffectiveEmissionBands = VictimPassband == None ? EmissionBands : EmissionBands & VictimPassband`; `SpectralOverlap = EffectiveEmissionBands != None` (wrong-band → zero). For an engaged, in-FOR, overlapping cue the kernel builds the target point `originM + storedDir * RangeM` and calls `OpticalPathIntegrator.Evaluate` with `OpticalPathRequest { FromM = originM, ToM = targetM, Bands = EffectiveEmissionBands, Target = default, IfovRad = spec.DivergenceRad }`. Horizon/terrain obstruction (`path.Occluded`) sets `BlockedByObstruction`/`Obstruction`; the path's `CloudOpticalDepth` is reported. The selected band is the effective band with the largest transmittance (ties → lowest band index); `PathTransmittanceLin = max tau_b`. If the maximum in-band transmittance is below `MinUsefulTransmittanceLin = 1e-3` (dense cumulus/extreme extinction, `tau_opt >= ~7`) the beam is completely blocked (`BlockedByAttenuation`, `BlockedByClouds` when cloud optical depth > 0). Every other path failure is a physical zero: no probability modifier. If the target endpoint is not representable the kernel reports `Obstruction = Horizon` and zero irradiance.
- **4. Beam-on-dome irradiance with AR(1) jitter.** For each effective band `b` with `tau_b > 0`:
  `E_jam,b = P_b * tau_b * exp(-2 * δθ_jit² / θ_div²) * T_dome(alpha_obs) / ((π/4) * (R * θ_div)²)`,
  where `P_b = PowerW / count(EmissionBands)` (total power split equally over the **authored** emission bands; restricting delivery to the victim passband removes non-overlapping shares), `θ_div = spec.DivergenceRad` is the **full** beam divergence (`spot diameter R θ_div`, `area = (π/4)(R θ_div)²`), `δθ_jit² = (aimErrorAz + jitterX)² + (aimErrorEl + jitterY)²`, `T_dome(alpha_obs) = max(0, cos alpha_obs)^1.5` (`cos >= 1 → 1`; `<= 0 → 0`), and `R = stored cue range`. `OnDomeIrradianceWm2[b]` is exactly `0.0` outside the effective bands; total is the sum over delivered bands; `beam.Valid` is `total > 0`. **AR(1) jitter:** two independent tangent axes advance every `Evaluate` call regardless of engagement: `x_t = φ x_{t-1} + σ sqrt(1 - φ²) z_t`, `φ = exp(-dt / tau)`, `τ = JitterCorrelationTimeS`, `σ = JitterSigmaRad`; `1 - φ²` is evaluated as `2 φ sinh(dt/τ)` for small `dt/τ`. Each tick draws two independent standard normals (cosine → `x` azimuth tangent, sine → `y` elevation tangent) by Box–Muller from a private xorshift128+ generator seeded through SplitMix64; two 64-bit draws per tick. An uninitialized prior state seeds from `DefaultJitterSeed`; `InitializeState(spec, seed)` seeds from the slot seed. Non-finite jitter is clamped to zero. The jitter state and both RNG words are in `DircmState` and hashed/copied. On-axis clear-air sanity (`R = 2 km`, `P = 5 W` in one band, `θ_div = 2 mrad`, `τ = 0.7`, zero aim error/jitter, `α_obs = 0`, in FOR): `E_jam ≈ 5*0.7 / (π/4 * (2000*0.002)^2) = 0.2785 W/m²`.
- **5. Physical effect.** `DircmBeam` carries `Valid`, `Kind`, `OriginM`, `DirectionWorld` (actual aim), `RangeM`, `OnDomeIrradianceWm2`, `ModulatedAtReticle` (true only for `ArcLamp` with positive modulation frequency; always false for `Laser`), `ModulationFrequencyHz`, `ModulationPhaseOffsetRad` (from spec; default `π`). Modulated lamp beams inject into the Gen 1–2 reticle/con-scan demodulators as the rotating false vector `E_{j,mod}` with phase `Δφ_jam(t)` (Gen 1 equation above). In-band laser energy is added to the seeker's in-band optical irradiance: Gen 3 uses it as ordinary in-band MWIR/SWIR/NearUV energy in its SNR/ratio/noise terms (dazzle/saturation can break lock); Gen 1–2 reticle seekers also receive in-band laser energy, but only coherent modulation at the reticle frequency produces reticle pull. Gen 4 FPA saturation/bloom is 4C. `DircmBeam.Valid == false` carries zero irradiance in every band.
- **Diagnostics.** `DircmDiagnostics` exposes finite per-stage fields including `Engaged`, `CueAccepted/Released/Rejected`, `CueIgnoredCompetingToken`, `CueRejectedInvalidFields`, `ActiveCueToken`, `RangeM`, raw cue `CueAzimuthRad`/`CueElevationRad`, `DesiredAzimuthRad`/`DesiredElevationRad`, actual `TurretAzimuthRad`/`TurretElevationRad`, `InFieldOfRegard`, `SpectralOverlap`, `EffectiveEmissionBands`, `BlockedByObstruction`, `Obstruction`, `BlockedByClouds`, `BlockedByAttenuation`, `CloudOpticalDepth`, `PathEvaluated`, `SelectedBand`, `PathTransmittanceLin`, `AimErrorRad/AzimuthRad/ElevationRad`, `JitterXRad/YRad`, `DomeTransmissionLin`, `PointingAttenuationLin`, `SpotAreaM2`, `OnDomeIrradianceTotalWm2`, `OnDomeIrradianceInBandWm2`, `OnDomeIrradiancePeakBandWm2`. The last three are zero for an invalid beam.

### World SoA, scene projection, hashing and invariants (`SimWorld.EoIr.cs`, `SimWorld.Soa.cs`, `SimDef.cs`, `ConfigBaker.cs`)

- **Schema.** `SimDefRole.Dircm = 10`; `SimDefSet.Dircms`; ordnance payload schema stays `2`; optional role-local sections: `23` GNC extension (ordnance, 6 bytes), `24` IR seeker definition (ordnance, fixed `268` bytes = `u8 kind`, `u8 preferred_mode`, `u16` zero reserved, 33 LE `f64` in `IrSeekerPersistence.Write` order; emitted only when `ir_seeker:` is authored; layout in `Docs/ORDNANCE_SCHEMA.md`), `25` thermal-source template (airframe/ordnance, 330 bytes = `u8 kind`, `u8 afterburner_on`, 41 LE `f64`); `role: dircm` definition payload (schema `1`, 92 bytes = `u8 kind`, `u16 emission_bands`, `u8 reserved=0`, 11 LE `f64`, documented in `Docs/SENSOR_SCHEMA.md#role-dircm`). Sections on the wrong role, with wrong flags/version/length, nonzero reserved bytes or invalid payload fail `SimDef.Load` as `InvalidDataException`. Older readers skip `flags=0` sections. Assets without these blocks emit no section and remain byte-identical; `configs/` hash `0x0e611e8b752f5590` stays unchanged because no existing config authors the new keys and no new asset is added under `configs/` for 4B.
- **`thermal_source:`** on `role: airframe` and `role: ordnance` stores only the static template of `ThermalSourceProfile`: `Kind` (`aircraft=0`, `rocket_motor=1`), template `AfterburnerOn`, the 41 doubles in `ThermalSourcePersistence` order (geometry, nozzle, plume, skin, intake, rocket constants), validated through the now-public `ThermalSignatureModel.ValidateProfile` at bake and load. `AirframeDefinition.ThermalSource` / `OrdnanceDefinition.ThermalSource` are nullable; absent means no extra radiator from this template and legacy behavior. Runtime fields are filled from live state at projection: airframes get `PositionM`, `VelocityMps`, `BodyToWorld`, `AmbientTemperatureK`, `AmbientPressurePa = rho R T`, `Mach = speed / a`, `ThrottleLin = clamp(input throttle, 0, 1)`, and `AfterburnerOn = template.AfterburnerOn`; ordnance gets the forward-offset plume-centered position (`PositionM + forward * ReferenceLengthM/2`), live velocity/attitude/atmosphere, `ThrottleLin = 1`, and `RocketMotorThrustN = live thrust`, and contributes only while thrust `> 0`; same-role templates on other entities contribute to the scene.
- **Per-ordnance IR seeker state.** `IrSeekerState[] ordnanceIrStates` + `IrSeekerDiagnostics[] ordnanceIrDiagnostics` (multi-body SoA, indexed by entity slot, allocated with the world; `ClearSoaSlot` resets them; `CopyTo`/`CopyMultiBodyTo` copy them; `CloneForScratch` copies the whole world). `InitializeState(in spec)` is called when a live IR ordnance has no usable kinematics (state reset, track default); otherwise `Evaluate` advances the state each sensor tick. `SIM_INVARIANTS` calls `IrSeekerKernel.ValidateState(in state, spec)` for every occupied IR-armed ordnance. Public read APIs: `TryGetIrSeekerState(EntityHandle, out IrSeekerState, out IrSeekerDiagnostics)` and `TryGetIrSeekerDiagnostics(EntityHandle, out IrSeekerDiagnostics)` (return false unless multi-body, live, and the slot is an IR-armed ordnance).
- **Per-platform DIRCM state.** `dircmSpecs`, `dircmMounts`, `dircmStates`, `dircmBeams`, `dircmDiagnostics`, `dircmCues` are slot-indexed arrays. On `AddAirframe`/`AddOrdnance`/`AddBallistic`, `ResolveMounts` resolves a `kind: dircm` mount to `SimDefSet.Dircms[path]` (duplicate DIRCM mount on one entity or unknown asset throws `ArgumentException`); `InitializeDircmSlot(idx, spec, mount)` stores spec/mount and creates `DircmKernel.InitializeState(spec, DircmSeedForSlot(idx))` with `DircmSeedForSlot(idx) = ((ulong)(idx + 1) * 0x9E3779B97F4A7C15UL) ^ ConfigSetHash`; all other slots hold default. `Irst/Maws/Lwr` mounts are ignored as reserved 4B (no behavior). Public APIs: `SetDircmCue(EntityHandle, in DircmCue)`, `ClearDircmCue(EntityHandle)`, `TryGetDircmState/Beam/Diagnostics(EntityHandle, out ...)` (return false unless multi-body, live, and the slot has a DIRCM spec). Cue validation in `SetDircmCue` is as described in the DIRCM section and throws `ArgumentException`/`ArgumentOutOfRangeException`; `ClearDircmCue` is `SetDircmCue(handle, default)`.
- **EO/IR world settings.** `SimWorld.SetEoIrCloudField(CloudVolumeField? clouds)` installs/clears the optical cloud field used by DIRCM and IR seeker path integration (default null); `SetEoIrSunDirectionWorld(Vec3d directionWorld)` sets the world sun direction (finite, nonzero, normalized; default `+Z`). Both are optional; worlds not using EO/IR are unaffected. `OpticalEnvironment` is built by `BuildOpticalEnvironment(slot, positionM)` and cached per slot (`dircmEnvironments[i] ??= …`, `irEnvironments[w] ??= …`; the environment depends only on the slot's services and the two world settings, not on position): `Atmosphere` from the slot's setup (airframe/ordnance/ballistic), `Terrain` only for airframes, `Clouds = eoIrCloudField`, `SunDirectionWorld = eoIrSunDirectionWorld`.
- **Tick ordering.** In `SimWorld`'s RF/sensor phase, after Barrier 4 (radar culling/tracking) and before RF Barrier 5, `UpdateDircmAndIrSeekers(simTimeS)` runs: first every occupied, non-pending slot with a DIRCM spec (destroyed airframes are skipped with zeroed beam/diagnostics; turret pose from `ComputeSensorPose` using `dircmMounts`; `DircmKernel.Evaluate` with `Dt`), then every occupied, non-pending, guided IR-armed ordnance (scene + `IrSeekerKernel.Evaluate`, track written to `ordnanceTracks[w]` subject to the usable-closure check). The RF Barrier 5 tracker loop then skips IR ordnances (`Definition.IrSeeker is not null`); SARH/active/datalink behavior and order are unchanged. `StepGuided` consumes `ordnanceTracks[w]` on the same tick. No seeker reads post-step target truth; the IR scene/projection is receiver-relative and built before guidance.
- **Scene projection (`BuildRadiantScene`).** For each IR seeker evaluation the world fills the preallocated `eoIrPrimitiveScratch`/`eoIrThermalScratch` (sized from entity capacity; no per-tick allocation; scene is receiver-relative so it is built per seeker evaluation, not shared across seekers): (1) every occupied non-destroyed airframe whose definition authors `ThermalSource` becomes a `ThermalSourceProfile` with live state as above; (2) every occupied ordnance other than the receiver that authors `ThermalSource` and has `EvaluateThrustN(...) > 0` becomes a rocket-motor profile; (3) every occupied ballistic with `FlareThermal != null` contributes `EvaluateRadiantPrimitive(in state)` when its total radiometric intensity is positive (legacy flares without `flare_thermal` emit nothing, so they are invisible to EO/IR); (4) `ThermalSignatureModel.EvaluatePrimitives(profiles, receiverPosM, primitives[..])` appends the blind aircraft/rocket primitives; (5) if `sunDirectionWorld.Z > 0`, an opaque broadband solar-disk primitive is appended at `receiverPosM + sunDir * 5000 m` with `RadiusM = 5000 * 0.00465`, `ProjectedAreaM2 = π (0.00465)^2 * 5000^2`, `IsOpaqueSolid = true`, and band intensities `Sun*IrradianceWm2 * 5000^2`. Below the horizon no solar primitive is emitted. No `EntityHandle`, kind, faction, `IsFlare` or `AfterburnerOn` label is written into the primitive span; flares are not double-counted.
- **State hashing (world layer).** In `WriteMultiBodyHash`: for a guided IR ordnance, after the SARH seeker state block (SARH and IR are mutually exclusive), `WriteIrSeekerStateHash(writer, in state)` = `IrSeekerKernel.WriteStateHash(in state, writer)`; it is included only when `setup.Definition.IrSeeker is not null`. For every slot with a DIRCM spec, after `WriteRfHash`, `WriteDircmStateHash` writes `DircmKernel.WriteStateHash(state)` (format tag `StateHashVersion = 1`, then `Engaged`, `TurretAzimuthRad`, `TurretElevationRad`, `ActiveCueToken`, `CueDirectionWorld` xyz, `CueRangeM`, `CuePassband` `u16`, `CueDomeCosineAlpha`, `JitterXRad`, `JitterYRad`, `JitterRngState0`, `JitterRngState1`, `JitterRngInitialized`), followed by the delivered beam: `Valid` bool, `Kind` byte, `OriginM` vec3, `DirectionWorld` vec3, `RangeM`, six `OnDomeIrradianceWm2` doubles (band order `Uvc..Lwir`), `ModulatedAtReticle` bool, `ModulationFrequencyHz`, `ModulationPhaseOffsetRad`. The IR state block is fixed 255 bytes with no format tag (`Phase` `u8`, `Mode` `u8`, seven vec3s, `CoolantRemainingS`, `CoolantExhausted`, `CoastRemainingS`, `CoastElapsedS`, `PostCoastHoldS`, `TrackIrradianceWm2`, `TrackSnr`, `LockTimeS`, `SimTimeS`, `LastDtS`, `TickCount`, `CoastTriggerCount`; layout in the IR section). Both IR and DIRCM additions are conditional on the asset being present, so worlds without IR seekers/DIRCM keep their legacy hash stream; any change to turret engagement, aim, jitter/RNG state, delivered beam or IR seeker state changes the hash.
- **Snapshot and clone (no schema bump).** `SimWorld.CaptureSnapshot`/`CopyTo` copies the whole world state; the new IR and DIRCM arrays are copied in `CopyMultiBodyTo` and reset in `ClearSoaSlot`, so `CloneForScratch` scratch isolation and snapshot restore carry them. **Snapshot schema constants are unchanged in 4B:** `GuidedOrdnanceSchemaVersion` remains `9` (unguided `OrdnanceSchemaVersion` remains `8`; `BallisticSchemaVersion` remains `10`) and `MultiBodySchemaVersion` remains `18`; existing snapshot-schema assertions in `GuidedOrdnanceTests`, `MultiBodyRfCombatTests`, `RadarModeProfileTests`, `RadarTrackPoolTests` and `SarhSeekerTests` stay at `9`/`18`. Phase 4B state is additive inside the existing snapshot bodies and hash-guarded: IR seeker state is written only for ordnance with `IrSeeker != null`, DIRCM state/beam only for slots with a DIRCM spec, and the guidance extension only when the analog filter is initialized/nonzero, `JammedMask != 0`, or `ActiveNavSensors != InstalledNavSensors`. A schema bump was deliberately rejected: the state hash begins with the schema version, so raising `GuidedOrdnanceSchemaVersion` `9 → 10` or `MultiBodySchemaVersion` `18 → 19` would break the non-negotiable legacy golden `GuidedOrdnanceTests.LegacyGuidancePackAndStateHashRemainByteIdentical` (state hash `48863ADA653988C4C6A02D867B98D9CC009EA5AC0C7601BFE52DAC9CC4514291`). The legacy `Docs/CONTRACTS.md` sentences stating guided snapshot schema `9` (Phase 2G) and multi-body schema `18` remain correct and are not edited.
- **Invariants.** `SIM_INVARIANTS`: `IrSeekerKernel.ValidateState(in state, spec)` for IR-armed ordnances (finite gimbal/rate/state, owned seeker invariants); `CheckDircmInvariants(i)` = `DircmKernel.ValidateState(state, spec)` (finite fields, turret inside FOR, RNG words consistent with the init flag, engaged state has unit cue direction, positive range, dome cosine in `[0,1]`, radiometric passband, disengaged state carries no token/cue fields) plus finite beam origin/direction, finite nonnegative range/frequency/phase, finite nonnegative irradiance in every band, and zero irradiance for an invalid beam. GNC invariants as described above.

### Determinism, performance and blindness rules

- Kernel evaluation is deterministic given the same state, scene, cue and `dt`: no `Random`, no wall clock, no culture-dependent math, no parallelism; the IR kernel uses no random generator at all (every value is a deterministic function of state, spans, environment, `simTimeS` and `dt`); the only private generator is DIRCM's xorshift128+ seeded through SplitMix64, whose words live in `DircmState`. Re-running a scenario from the same seed/state is bit-identical; scratch/clone worlds reproduce jitter and seeker state exactly because the RNG words are in the copied/hashed state.. The warmed-tick `0 B`/`0 Gen-0` claim is asserted at kernel level by `DircmTests.EvaluateIsZeroAllocationOverWarmedTicks` and at world level (IR seeker + DIRCM active, 1,000 warmed ticks) by `Phase4BEoIrAssetTests.WarmedWorldIrSeekerAndDircmTicksAreZeroAllocationAndDeterministic`; measured pass counts remain `TBD` until lead evidence.
- Warmed-tick allocation is `0 B` / `0 Gen-0` on the full sensor/world loop with Gen 1–3 IR seekers, flares and DIRCM active over 1,000 ticks, measured with `GC.GetAllocatedBytesForCurrentThread()` and `GC.CollectionCount(0)`. Kernel paths use no LINQ, closures, string formatting, logging or `new`; world scratch arrays are preallocated (scene scratch sized `entityCapacity*5 + 8`, thermal scratch `entityCapacity`); kernels take spans/`in` parameters and use `stackalloc` only for bounded local scratch. Per-seeker scene projection is O(entities) and allocation-free.
- **Blindness rules (R-01, S-01, C-04, R-06).** Seeker and DIRCM kernels accept only blind physical inputs (`RadiantPrimitive` spans, `OpticalEnvironment`/integrator results, own-ship kinematics, prior state, external cue, `DircmBeam` records). They must not accept or read `EntityHandle`, `EntityKind`, `IsFlare`, `FlareKind`, `AfterburnerOn`, `Faction`, `TargetVelocityTruth` or a target platform truth struct. Flare/sun/DIRCM effects are identical for friendly, hostile and own-ship emitters. No per-seeker or DIRCM probability knobs (`IrccmRejectChance`, `DircmBreakChance` etc.); every acceptance/rejection is a physical threshold in `E`, `R_m`, angle or time.
- **Deferred scope (do not claim in 4B).** Gen 4 `IrGen4Iir` / `64×64 IIirRasterizer`, live `ImuIns` terminal coast, optical-expansion `t_go` (`InsOrOpticalExpansion` behavior), `Irst`/`Maws`/`Lwr` sensor behavior and MAWS cueing of DIRCM, `BearingTrack` pool, multi-sensor fusion, datalinks. `SensorMountKind` values 4–6 exist only as enum/mount reservations in 4B; `IrGen4Iir` is an enum-only reservation.
- **Verification (counts as of draft time; final pass counts and measured values are `TBD` until the lead records command logs).** Landed test files: `SimTests/DircmTests.cs` = **23 facts** (`SpecValidateAcceptsValidLampAndLaserAndRejectsInvalidValues`, `MalformedValidCueIsRejectedWhileStoredEngagementContinues`, `EvaluateIsZeroAllocationOverWarmedTicks`, `StateIsValueTypeWithFullHashCoverageAndStrictValidation`, `RepeatRunsAndResumedCopiesAreBitIdentical`, `JitterMatchesGoldenAr1SequenceFromSeedAndDefaultFallback`, `LampAndLaserBeamFlagsAndBandMasksAreExact`, `WrongBandEmissionProducesZeroOverlapAndZeroIrradiance`, `ClearAirLinkBudgetMatchesAnalyticFormula`, `RangeTransmittanceAndDivergenceScalingMatchLinkBudget`, `DomeTransmissionFollowsCosinePowerAndRimGivesZero`, `JitterAttenuationMatchesAr1StatisticsAndTheory`, `SlewLagCreatesAimErrorAndAttenuatesBeam`, `OutOfForCueBlocksBeamAndClampsTurretWhileSlewingWithinFor`, `BodyFrameMountRotationAndElevationSignConvention`, `SingleActiveThreatTokenPolicyIgnoresCompetingCuesAndReleasesCleanly`, `DenseCumulusBlocksBeamCompletelyWhileClearPathAndOffAxisCloudPass`, `HorizonTerrainAndEndpointOverflowBlockBeamWhileStateStaysFinite`, `LampAtReticleSpinFrequencyBreaksGen1AndGen2LockWhileLampOffStaysLocked`, `LampModulationMustMatchReticleSpinToBeTreatedAsReticleModulation`, `WrongBandLaserBeamIsIgnoredWhileInBandLaserDazzles`, `OutOfForTurretBeamIsIgnoredWhileCoveredTurretBreaksLock`, `DenseCumulusBetweenTurretAndVictimBlocksLampSoSeekerMatchesNoBeamRun`); `SimTests/Phase4BGncTests.cs` = **7 facts** (`LegacyNavigationSuitesMapToNavSensorBitsAndDefaultDigitalStateIsUnchanged`, `GuidanceComputerClosingSourceAndExplicitNavSensorsRoundTripThroughSection23`, `GuidanceConstructorRejectsUndefinedSensorBitsAndAcceptsAnalogDefaults`, `AnalogLoopFiltersLosRateAndGravityCompIsGatedStrictlyOnActiveVerticalReference`, `DigitalHybridLoopKeepsLegacyFilterAndNavDefaults`, `AnalogRateLoopRejectsMultiSensorMountsAndDatalinkFusion`, `ClosingSpeedSourceSelectsNominalOrMeasuredClosureByProvenance`); `SimTests/Phase4BEoIrAssetTests.cs` = **4 facts + 1 theory with 3 inline cases** (`DircmAssetBakesLoadsAndRejectsInvalidDefinitions`, `AirframeThermalSourceAndDircmMountRoundTripAndRejectBadInputs`, `WorldDircmTurretUsesAuthoredAssetCueAndPassbandAndBlocksOnCloud`, `WorldIrSeekerAcquiresAuthoredThermalTargetAndEmitsNominalConstantTrack(kind)` for `gen1_reticle`/`gen2_rosette`/`gen3_two_color`, `WarmedWorldIrSeekerAndDircmTicksAreZeroAllocationAndDeterministic`). `SimTests/IrSeekerTests.cs` (or equivalent) is not on disk at draft time: `Radiometry_NoEntityIdentityLeak_Test`, the dedicated Gen 1 range/capture gates and the Gen 2/Gen 3 acquisition/ratio/Near-UV exit-gate measurements were not evidenced there at draft time. End-to-end behaviour that did land: the last five `DircmTests` facts above (arc lamp at reticle spin frequency breaks Gen 1/2 lock while lamp-off stays locked; modulation-frequency matching; wrong-band laser ignored vs in-band laser dazzles; out-of-FOR beam ignored while covered turret breaks lock; dense cumulus between turret and victim blocks the lamp so the seeker matches the no-beam run); `Phase4BEoIrAssetTests.WarmedWorldIrSeekerAndDircmTicksAreZeroAllocationAndDeterministic` asserts `0` managed bytes and unchanged Gen-0 count over 1,000 warmed `AdvanceSteps` with an IR seeker and DIRCM active. Existing `GuidedOrdnanceTests` (including the legacy golden) / `SarhSeekerTests` / `FlareBallisticTests` / `EoIrEnvironmentTests` are expected green with guided/multi-body schema assertions kept at `9`/`18`; pass counts and measured values are `TBD` until the lead records command logs.

### Deferred scope

Gen 4 imaging seeker (`IrGen4Iir`, `IIirRasterizer`, `InsOrOpticalExpansion`, live `ImuIns` terminal coast) is slice 4C. `IRST`/`MAWS`/`LWR` behavior, MAWS cueing of DIRCM, `BearingTrack`, multi-input `DigitalHybridGnc` fusion and tactical datalinks are slice 4D. `SensorMountKind.Irst/Maws/Lwr` and the reserved `ClosingSpeedSource.InsOrOpticalExpansion` value are schema-forward declarations only in 4B.

### Verification evidence status (TBD)

- `SimTests/DircmTests.cs` (23 facts), `SimTests/Phase4BGncTests.cs` (7 facts) and `SimTests/Phase4BEoIrAssetTests.cs` (4 facts + 1 theory with 3 inline cases) are present in the working tree. Their pass counts, the standard/`SIM_INVARIANTS` suite totals and the focused gate measurements are `TBD` until final command logs are recorded in the Phase 4B handoff.
- `SimTests/IrSeekerTests.cs` or equivalent was not present at integration time. `Radiometry_NoEntityIdentityLeak_Test`, the dedicated Gen 1 head-on/tail and capture-rate gates, and the Gen 2/Gen 3 acquisition/capture exit measurements remain `TBD`; the landed end-to-end coverage is listed in the Verification bullet above and in the handoff.
- `verify-configs configs/`, `dotnet format --verify-no-changes --no-restore`, Release and `-p:SimInvariants=true` build/test results are `TBD`; `configs/` is unchanged by Phase 4B, so the expected config-set hash is `0x0e611e8b752f5590`.
