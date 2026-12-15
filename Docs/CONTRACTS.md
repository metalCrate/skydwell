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

The RF subsystem implements these static methods on `RfMath`. `SimWorld` and `RfBand` belong to that subsystem's world and asset model. The v1 call supplies coincident transmitter and receiver positions.

```text
double RfMath.QueryRcsM2(in SimWorld world, EntityHandle target, Vec3d txDirLocal, Vec3d rxDirLocal, RfBand band)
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
| Radar dwell processing, lock updates, and EW state | 5–10 Hz | Simulation update rate. Individual pulses and dwell details are represented in descriptors. |
| Mechanical volume-search revisit | 0.1–1 Hz | Per-sector revisit determined by `ApertureScheduler` scan geometry. |
| Sensor fusion and threat classification | Measurement-driven | Update when new observations arrive. |

## Phase 1A world service contracts

These interfaces use the [canonical ENU frame and SI units](CONVENTIONS.md#world-body-and-control-signs). Each world owns immutable service configuration. The same service instance serves live physics and read-only prediction. Prepare lookup data before stepping. Valid queries allocate no memory, mutate no state, and give the same result for the same inputs and configuration on the pinned replay platform.

### Atmosphere

```csharp
public readonly struct AtmosphereSample
{
    public double TemperatureK { get; init; }
    public double PressurePa { get; init; }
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

Use the dry standard atmosphere profile through 20,000 geopotential meters. Clamp geometric altitude to the geometric heights corresponding to 0 and 20,000 geopotential meters before converting with `h = r*z/(r+z)`, where `r = 6_356_766 m`. Require a finite origin altitude. Use `g = 9.80665 m/s²`, `R = 287.05287 J/(kg·K)` and `gamma = 1.4`. Start at `T0 = 288.15 K` and `p0 = 101325 Pa`.

- From 0 through 11,000 m, `T = T0 - 0.0065*h` and `p = p0*(T/T0)^(g/(R*0.0065))`.
- Above 11,000 m, use the temperature and pressure computed at 11,000 m as the base `Tb` and `pb`. Then `T = Tb` and `p = pb*exp(-g*(h-11000)/(R*Tb))`.
- Return `p` for `PressurePa`, `p/(R*T)` for density and `sqrt(gamma*R*T)` for sound speed.

Winds aloft are an ordered set of strictly increasing geopotential-altitude knots in the supported range, each with a finite ENU velocity. Interpolate velocity component-wise, return the knot value at an exact knot, and hold the nearest endpoint beyond the configured knots. An empty profile gives zero background wind. Add the configured deterministic gust field sampled at the original world position and simulation time. A disabled gust field returns zero. An enabled field defines its spatial and time domain in world units, returns zero outside that domain, and tapers to zero at its boundary. Gust generation may use a world seed and immutable precomputed data. Sampling consumes no mutable RNG state and remains independent of call order. Reject invalid model configuration before the world starts, including values whose configured wind and gust bounds cannot be added finitely.

The layer values follow the [U.S. Standard Atmosphere reference](https://www.ngdc.noaa.gov/stp/space-weather/online-publications/miscellaneous/us-standard-atmosphere-1976/us-standard-atmosphere_st76-1562_noaa.pdf#page=20). The supported altitude range and clamping are simulator policy.

### Terrain

Use the existing `ITerrainService`, `TerrainRayHit` and `SurfaceSample` signatures. The configured surface is a continuous height field across its horizontal domain. `SampleSurface(xM, yM)` returns world Z in meters, a unit ENU surface normal with positive Z, the material, and finite nonnegative height roughness in meters. Samples at cell or material boundaries use a deterministic choice defined by the terrain asset. Require finite inputs and throw `ArgumentOutOfRangeException` for a query outside the configured domain. A world must cover its intended queries, including the full horizontal projection of a LOS segment.

`RaycastLos(originM, targetM)` checks the closed segment in origin-to-target order. Let `u` range from 0 to 1, `D` be the horizontal endpoint separation and `R_eff = 8_495_000 m`. Evaluate the line at its interpolated XY with vertical clearance

```text
interpolated Z - SampleSurface(interpolated X, interpolated Y).HeightM
               - D²*u*(1-u)/(2*R_eff)
```

The correction is zero at both endpoints. It is the chord form of the effective-Earth correction and applies inside LOS and its internal elevation calculations only. Local surface samples retain their uncorrected heights and normals. Require finite endpoints and finite segment length and curvature terms.

The earliest parameter with clearance at or below zero is occluded, including tangency, endpoints, and an origin already at or below the surface. Report the local surface point at that XY, its normal and material, and distance `u * |targetM - originM|` along the original segment. Consequently, the reported surface point may differ from the original segment point in Z. A zero-length query reports a hit at distance zero if its point is at or below the surface. A clear segment returns `default(TerrainRayHit)`. Hit-only fields have meaning when `Occluded` is true.

## Phase 1A baked asset format

`SimCli` validates role-discriminated YAML and converts physical values to linear SI before baking. The pack role identifies the top-level asset kind. YAML variants inside an asset are validated against that kind's schema. Each role schema owns its payload field order, types, unit names and allowed values. Version 1 assigns production role IDs 1 to atmosphere, 2 to terrain, 3 to airframe and 4 to ordnance. A loader enables a role only when its required payload schema is implemented. Role 65535 is a fixture role and is rejected by production loaders.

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

## Airframe provenance

An airframe YAML asset requires a `meta` mapping with exactly `schema_version` (1), `status` (`draft`, `calibrated` or `locked`), `sources` and `estimates`. The last two are sequences of non-blank strings; `calibrated` and `locked` require at least one source. The baker validates the block and does not encode it. Packs, `ConfigSetHash`, replay state and `SimCore` carry no provenance. Ordnance assets take the same `meta` block as airframes; atmosphere and terrain assets do not take `meta` yet.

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

## Phase 2F ordnance solver

An ordnance asset uses production role ID 4, YAML `role: ordnance`, required section 1 payload schema 1, and the same required `meta` provenance block as airframes. Its payload is little-endian with no padding: ten f64 values (`mass_kg`, inertial axial and transverse values in kg·m², reference area in m², reference length in m, `cx_k_lin`, signed `dist_from_cm_to_stab_m`, and `wdk` X, Y and Z), a u32 Mach drag-knot count from 2 to 256, that many f64 pairs (Mach, `cd_lin`), a u8 motor flag (0 or 1), and, when set, a u32 stage count from 1 to 16 followed by five f64 values per stage (`delay_s`, `burn_time_s`, `propellant_kg`, `thrust_sea_level_n`, `thrust_vacuum_n`). Launch mass, inertias, reference area and length are finite and positive. `cx_k_lin` and every `wdk` component are finite and nonnegative. Drag knots have finite nonnegative strictly increasing Mach and finite nonnegative drag. `dist_from_cm_to_stab_m` is finite and signed. Stage delays and thrusts are finite and nonnegative, burn times and propellant are finite and positive, vacuum thrust is at least sea-level thrust and positive, total propellant is finite and less than launch mass, and the cumulative stage schedule is finite. The total propellant leaves a positive dry mass.

`OrdnanceState` holds position in ENU, velocity in ENU, the unit FRD-to-ENU quaternion, body rates in FRD radians per second and elapsed time since launch. A world created with `SimWorld.CreateOrdnance` holds either one ordnance body or an airframe, not both. It selects the ordnance and atmosphere packs, consumes no player input, and exposes `Ordnance`. `Position` refers to the active body. A world without an ordnance throws when `Ordnance` is read. The ordnance world uses snapshot schema 8: its state hash writes the schema version, both selected pack paths, velocity, quaternion, body rates and elapsed time after the common scaffold fields, with position in the common prefix. Existing scaffold and airframe worlds keep their schemas, serialization and digests. Snapshot and scratch compatibility also requires the same ordnance paths.

At the start of each tick, sample the shared atmosphere at the body position and `Tick * Dt`. The air-relative velocity is world velocity minus wind, rotated into body FRD axes. If its speed V is zero, the aerodynamic force and moment are zero. Otherwise the dynamic pressure is `0.5 * rho * V^2`, Mach is `V / speed_of_sound`, and the drag magnitude is dynamic pressure times reference area times `cx_k_lin` times the interpolated drag curve at Mach. Drag opposes the body-frame flow vector. The base drag curve holds its first and last knot values outside its Mach range. The drag force acts at the aerodynamic center, which lies at body X `-dist_from_cm_to_stab_m`: a positive value puts it behind the center of mass and gives restoring static stability, zero is neutral and a negative value is destabilizing. Angular damping is a body-axis moment `-0.5 * rho * V * area * length^2 * (wdk component * body rate component)`. Motor thrust acts along body +X with no moment.

The motor schedule is derived from elapsed time. Each stage delays from launch for the first stage and from the previous burnout afterwards, burns propellant linearly over its burn time, and contributes no thrust before its start or after its burnout. Thrust is active only during a stage's burn interval. Phase 2H replaces the original derived and clamped pressure with `AtmosphereSample.PressurePa`: inside a burn interval, stage thrust is `T_vac - (T_vac - T_sl) * (PressurePa / 101325)`, floored at 0 N without clamping pressure. Burned propellant is the sum of completed stage propellant plus the active stage fraction. Current mass is launch mass minus burned propellant. Axial and transverse inertia each scale linearly with current mass over launch mass.

The tick integrates with gravity `9.80665 m/s²` downward. It uses the start-of-tick mass, inertia, loads and burned propellant, adds body force rotated into ENU divided by mass plus gravity to velocity, advances position with the updated velocity, advances body rates by one explicit step of Euler's equations with diagonal axisymmetric inertia including the gyroscopic term, and advances attitude by the same quaternion half-angle method as an airframe. Zero angular rate preserves attitude. Elapsed time increases by `dt`. A nonfinite result throws `InvalidOperationException`. Snapshot capture/restore, scratch isolation and replay hashing follow the shared contract.

The YAML keys are described in [ORDNANCE_SCHEMA.md](ORDNANCE_SCHEMA.md). Schema 1 unguided ordnance does not implement guidance, autopilot, thrust vectoring, fins or control surfaces, aerodynamic lift, air-breathing motors, multi-body worlds, terminal lethality or DLZ baking. The Phase 2F pressure-derived thrust formula is updated by Phase 2H: ambient pressure comes from the shared atmosphere object and the pressure-adjusted thrust is floored at 0 N. Existing schema 1 payload bytes, schema 8 unguided snapshot layout and all airframe/scaffold digests stay unchanged.

## Phase 2G ordnance guidance and thrust vectoring (superseded)

The Phase 2G guided payload schema 2, snapshot schema 9 and direct-force TVC/autopilot contract are superseded by Phase 2H. Schema 2 packs are rejected; no build or runtime path preserves the inverted-sign Phase 2G autopilot. Schema 1 unguided packs remain valid.

## Phase 2H ordnance aerodynamic control and guidance corrections

Guided ordnance uses production role ID 4, required section 1 payload schema 3. Schema 3 is the complete schema 1 payload followed by seven little-endian f64 aerodynamic values (`cn_alpha_per_rad`, `cn_max_lin`, `induced_drag_lin`, `cn_delta_per_rad`, `fin_control_limit_rad`, `fin_lever_m`, `fin_slew_rate_rad_per_s`), then one u8 guidance mode (0 PN, 1 APN) and nine little-endian f64 guidance values (`navigation_constant_lin`, `maximum_acceleration_mps2`, `midcourse_rate_hz`, `terminal_rate_hz`, `attitude_gain_per_s`, `rate_time_constant_s`, TVC maximum angle in radians, TVC slew rate in rad/s, TVC lever arm in m). Schema 1 stays byte-for-byte unchanged. Schema 2 is rejected as superseded. Schema 3 requires a motor, an aerodynamics block and a guidance block. All seven aerodynamic values are finite: `cn_alpha_per_rad` and `induced_drag_lin` are nonnegative; `cn_max_lin` is positive; `cn_delta_per_rad` is nonnegative; `fin_control_limit_rad` is positive and below a right angle; `fin_lever_m` and `fin_slew_rate_rad_per_s` are positive. Guidance mode is 0 or 1; navigation constant, maximum acceleration, attitude gain and rate time constant are finite and positive; midcourse rate is in [20, 30] Hz and terminal rate is in [50, 100] Hz; TVC maximum angle is finite, positive and below a right angle; TVC slew rate and lever arm are finite and positive.

`OrdnanceState` guided fields are world commanded acceleration (Vec3d), `NextGuidanceTimeS`, TVC initialization flag and pitch/yaw angles, fin initialization flag and pitch/yaw angles, and `TurnInLatched`. They stay at default values for unguided schema 1 packs. `NextGuidanceTimeS` is finite and nonnegative; initial TVC deflection magnitude is within the TVC maximum angle and initial fin deflection magnitude is within the fin control limit. Positive pitch/yaw deflection at either tail actuator produces body +Z/+Y normal or thrust lateral force respectively: fin normal force and TVC lateral thrust force are along `(0, yaw, pitch)` direction; the tail arm `(-lever, 0, 0)` turns that force into body moment `(0, +lever * F_Z, -lever * F_Y)`. Fin deflection vector magnitude is limited by `fin_control_limit_rad`; TVC deflection vector magnitude is limited by its maximum angle. The world holds one `OrdnanceTargetTrack` (`PositionM`, `VelocityMps`, `AccelerationMps2`, `Valid`), supplied by `SimWorld.SetOrdnanceTargetTrack` or the `CreateOrdnance` overload with a track. It is an estimate, not ground truth; nonfinite values and unguided worlds are rejected. It is copied by snapshots/scratch clones, included in the guided state hash, does not advance by itself, and is updated externally until a tracker exists. Guided ordnance worlds use snapshot schema 10; unguided schema 8 and all airframe/scaffold schemas and digests are unchanged. The guided hash writes schema, both pack paths, velocity, quaternion, rates and elapsed time, then commanded acceleration, next guidance time, TVC initialization and angles, fin initialization and angles, `TurnInLatched`, and track position, velocity, acceleration and valid flag. Snapshot capture/restore and scratch cloning copy the complete mutable `SimWorld` state through `CopyTo`, including every guided field and `TargetTrack`.

The shared atmosphere sample gains `PressurePa`. `AtmosphereService` supplies the actual sampled pressure; ordnance does not derive pressure from density and temperature and never clamps it at 101325 Pa. Inside a motor stage's burn interval, pressure-adjusted thrust is `T_vac - (T_vac - T_sl) * (PressurePa / 101325)` and is floored at 0 N. At `PressurePa = 0` this is `T_vac`; above standard sea-level pressure it decreases below `T_sl` and stops at 0 N rather than being clamped. `T_vac >= T_sl >= 0` remains required. Burn schedule, mass depletion and inertia scaling are unchanged from Phase 2F.

At tick start sample the shared atmosphere at the body position and tick time. Air-relative velocity is world velocity minus wind; `V` is its magnitude, `flow` is air-relative velocity in body FRD and `q = 0.5 * rho * V^2`. At zero speed aerodynamic force and moment are zero. Otherwise, Mach and the axial drag coefficient use the existing drag curve and `cx_k_lin`. For schema 3 aerodynamics, let lateral body flow be `(0, flow.Y, flow.Z)` with magnitude `vLat`, `sinAlpha = min(1, vLat / V)` and lateral unit direction `lateralHat`. Body normal force coefficient magnitude is `CN_body = cn_max * tanh(cn_alpha * sinAlpha / cn_max)`; its force is `q * area * CN_body` in direction `-(0, flow.Y, flow.Z) / vLat` (zero if `vLat = 0`), acting at the aerodynamic-center arm `(-dist_from_cm_to_stab_m, 0, 0)`. Fin deflection `(0, finYaw, finPitch)` with magnitude `delta` produces fin coefficient vector `cn_delta * (sin(delta) / delta) * (0, finYaw, finPitch)` (zero at zero deflection), force `q * area` times that coefficient vector, acting at the fin arm `(-fin_lever_m, 0, 0)`. Thus `|CN_body| <= cn_max` and `|CN_fin| <= cn_delta * sin(fin_control_limit_rad)` at all angles, including 120 degrees. Total normal coefficient vector is `CN_total = CN_body_vec + CN_fin_vec`; induced drag coefficient is `induced_drag_lin * |CN_total|^2`. Axial drag and induced drag oppose the flow unit vector, with magnitude `q * area` times their summed coefficient, and both act at the aerodynamic-center arm. Angular damping remains `-0.5 * rho * V * area * length^2 * (wdk component * body rate component)`. Schema 3 total force is TVC thrust plus axial/induced drag, body normal force and fin normal force; total moment is TVC moment plus aerodynamic-center arm crossed with drag plus body normal force, fin arm crossed with fin normal force, minus damping. Schema 1 uses only the Phase 2F drag-at-center, damping and axial thrust loads.

Outer guidance runs when `ElapsedS >= NextGuidanceTimeS`. Let `r`, `vRel`, `R`, `rHat`, `losRate`, `Vc`, `bodyForward` be as above. The schedule grid advances from the previous scheduled time, never from actual elapsed time: after an update with interval `I`, `next = previousScheduled + I`; while `next <= ElapsedS`, `next += I`. Ticks hold the command until `ElapsedS >= next`. At target 25 Hz (`I = 0.04 s`) on a 120 Hz tick this yields the anchored update ticks for due times 0.04, 0.08, 0.12, ... rather than resetting the phase from the delayed update tick, so there is no cumulative quantization drift.

Turn-in and latch rules for a valid track with `R > 0`. Compute `Vc`. If `TurnInLatched` is false and `Vc > 0` with the missile velocity direction `vHat . rHat >= 0.5` (positive closure and within the 60-degree turn-in handoff cone; `vHat` falls back to body forward at zero speed), set `TurnInLatched = true` and use PN/APN. Otherwise, while not latched, command turn-in: `perp = rHat - bodyForward * (bodyForward . rHat)`; if `|perp| <= 1e-9`, use the deterministic fallback direction `Rotate(BodyToWorld, (0, 0, 1))` (body +Z), otherwise `perp / |perp|`; the command is `maximum_acceleration * turnDirection`, scheduled at the midcourse rate, and `TurnInLatched` stays false. Once latched with `Vc > 0`, use PN/APN: `raw = N * Vc * (losRate x rHat)` plus `(N / 2)` times the track acceleration component perpendicular to `rHat` in APN mode, softly limited by `maximum * tanh(|raw| / maximum)` preserving direction; use the terminal rate when `R / Vc < 2.0 s`, otherwise midcourse. If `TurnInLatched` is true and `Vc <= 0` (for example after passing CPA), output zero command at the midcourse rate and keep the latch true; it never re-enters turn-in. An invalid track or zero range outputs zero command at the midcourse rate and does not alter the latch.

The autopilot runs every tick for schema 3 guided ordnance. Let `vAirWorld` be world air-relative velocity. If `V > 0`, `vHat = vAirWorld / V`; otherwise `vHat = bodyForward`. The held command is a desired inertial acceleration; add gravity compensation `forceAccel = a_cmd + (0, 0, 9.80665)` and project perpendicular to `vHat`: `a_lat = forceAccel - vHat * (vHat . forceAccel)`, with magnitude `aMag`. This lets the autopilot trim lift against gravity while tracking the outer command. If `aMag > 0`, `q > 0` and `cn_alpha > 0`, let `cnReq = mass * aMag / (q * area)` and `sinAlphaDes = min(1, (cn_max / cn_alpha) * tanh(cnReq / cn_max))`; otherwise `sinAlphaDes = 0`. Desired body forward in world is `fDes = cos(asin(sinAlphaDes)) * vHat + sinAlphaDes * (a_lat / aMag)` (using `fDes = vHat` when `aMag = 0`). With `bodyForward = Rotate(BodyToWorld, (1, 0, 0))`, `errWorld = Cross(bodyForward, fDes)` and `errBody = Rotate(Inverse(BodyToWorld), errWorld)`. Desired body rates are `omegaDes = (0, attitude_gain_per_s * errBody.Y, attitude_gain_per_s * errBody.Z)`. Desired body moments are `M_Y = I_trans * (omegaDes.Y - bodyRate.Y) / rate_time_constant_s + gyro.Y` and `M_Z = I_trans * (omegaDes.Z - bodyRate.Z) / rate_time_constant_s + gyro.Z`, where `gyro = Cross(bodyRates, (I_axial * p, I_trans * q, I_trans * r))`; roll moment is zero. To hold the desired angle of attack against static stability, add a trim feedforward moment: when `aMag > 0`, `q > 0` and `cn_alpha > 0`, let `CN_des = cn_max * tanh(cn_alpha * sinAlphaDes / cn_max)`, `normalDirectionBody = Rotate(Inverse(BodyToWorld), a_lat / aMag)` and `desiredNormalForce = q * area * CN_des * normalDirectionBody`; subtract `Cross((-dist_from_cm_to_stab_m, 0, 0), desiredNormalForce)` from the Y and Z desired moments before actuator allocation.

Actuator allocation uses desired moment `(0, M_Y, M_Z)`. Fins get first claim: desired fin lateral force components are `F_Y = -M_Z / fin_lever_m` and `F_Z = M_Y / fin_lever_m`. If `q * area * cn_delta > 0` and `|F| > 0`, `ratio = min(1, |F| / (q * area * cn_delta))`, `rawAngle = asin(ratio)`, `angleCommand = fin_control_limit_rad * tanh(rawAngle / fin_control_limit_rad)`, and the fin deflection command is `angleCommand * F / |F|`; otherwise the fin command is zero. The FIN actuators initialize at their command on the first guided tick and otherwise vector-slew along the segment toward it by at most `fin_slew_rate_rad_per_s * dt`. Compute actual fin moment from the resulting fin deflection angles and normal-force formula and subtract it from desired moment to obtain residual `(0, Mres_Y, Mres_Z)`. If thrust is positive, desired TVC lateral force components are `F_Y = -Mres_Z / tvc_lever_m`, `F_Z = Mres_Y / tvc_lever_m`; raw TVC angles are `atan2(F_Y, thrust)` and `atan2(F_Z, thrust)`, softly vector-limited to the TVC maximum angle by `max * tanh(|raw| / max)` preserving direction; if thrust is nonpositive, the TVC command is zero. TVC actuators initialize at their command on the first guided tick and otherwise vector-slew along the segment toward it by at most `tvc_slew_rate_rad_per_s * dt`. TVC thrust direction is `Normalize(1, tan(tvcYaw), tan(tvcPitch))` times thrust, with moment `(-tvc_lever_m, 0, 0) x thrustForce`. Because fin deflection angle and TVC angle per unit moment divide by `q * area * cn_delta` and by thrust respectively, actuator gains scale inversely with dynamic pressure and thrust; both actuator deflection vectors remain inside their configured disks throughout slew. All other loads and integration are unchanged. There are no seekers, no ground-truth branching, and no air-breathing motors.
