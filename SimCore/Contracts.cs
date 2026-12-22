using System;

namespace SimCore.Contracts;

public readonly struct Vec3d(double x, double y, double z)
{
    public double X { get; } = x;
    public double Y { get; } = y;
    public double Z { get; } = z;
}

public readonly struct Quatd(double x, double y, double z, double w)
{
    public double X { get; } = x;
    public double Y { get; } = y;
    public double Z { get; } = z;
    public double W { get; } = w;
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

public readonly struct EntityHandle(ulong raw) : IEquatable<EntityHandle>
{
    public ulong Raw { get; } = raw;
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
    BatteryExpired,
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

public readonly struct ScratchOptions
{
    public bool BypassCoherentFilter { get; init; }
    public bool BypassCfarThreshold { get; init; }
    public bool BypassCcmGates { get; init; }
    public bool DisableSpecularMultipath { get; init; } // Post-v1 teaching toggle
}

public enum SimEntityKind : byte
{
    None = 0,
    Airframe = 1,
    Ordnance = 2,
    Ballistic = 3,
}
