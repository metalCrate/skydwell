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
