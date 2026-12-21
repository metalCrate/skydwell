using System;
using System.Runtime.CompilerServices;
using SimCore.Contracts;

namespace SimCore;

/// <summary>
/// Provenance of a passive or fused measurement. This is deliberately a coarse sensor
/// domain (never an entity identity) so bearing-only tracking and blind triangulation
/// cannot leak ground-truth handles.
/// </summary>
public enum SensorDomain : byte
{
    Unknown = 0,
    Radar = 1,
    Irst = 2,
    Rwr = 3,
    Maws = 4,
    Datalink = 5,
    Triangulation = 6,
}

/// <summary>
/// Track confidence. <see cref="TentativeGhostAmbiguous"/> marks a geometrically valid
/// two-ship triangulation solution whose ghost ambiguity was not resolved by observable
/// angular rates. Such a track is prohibited from weapon launch / fire-control binding
/// and is eligible only for active-radar verification cueing.
/// </summary>
public enum TrackConfidence : byte
{
    Nominal = 0,
    TentativeGhostAmbiguous = 1,
}

[InlineArray(16)]
public struct CovMatrix4
{
    private double _element0;
}

/// <summary>
/// Isolated four-state bearing-only track in world-ENU tangent coordinates
/// x = [psi, theta, psi_dot, theta_dot] (azimuth CCW from +X, elevation positive up).
/// Bearing tracks carry no Cartesian range state; <see cref="HasValidRange"/> stays false,
/// and <see cref="RangeM"/>/<see cref="Covariance"/> remain finite zero, until an explicit
/// promotion gate succeeds. The bearing covariance is the only angular uncertainty used by
/// cueing while unpromoted.
/// </summary>
#pragma warning disable CA1051 // Fixed-slot deterministic state layout.
public struct BearingTrack
{
    public uint TrackId;
    public uint ShipId;
    public TrackLifecycleState State;
    public SensorDomain Domain;
    public uint BandMask;
    public MeasurementMask MeasurementMask;
    public TrackConfidence Confidence;
    public bool HasValidRange;
    public bool Promoted;
    public bool SupportsOwnShipPassiveRanging;
    public double PsiRad;
    public double ThetaRad;
    public double PsiDotRadps;
    public double ThetaDotRadps;
    public CovMatrix4 Covariance;
    public double LastUpdateTimeS;
    public double CreatedTimeS;
    public uint UpdateCount;
    public double RangeM;
    public double RangeSigmaM;
    public double FrequencyHz;
    public double FrequencySigmaHz;
    public double PriS;
    public Vec3d ObserverPosM;
    public Vec3d ObserverVelMps;
    public Vec3d BaselineObserverPosM;
    public double BaselinePsiRad;
    public double BaselineThetaRad;
    public double DeltaSPerpM;
    public double PreviousAzStepRad;
    public int CurvatureSign;
    public bool CurvatureMonotonic;
}
#pragma warning restore CA1051

/// <summary>
/// Blind passive strobe observable handed to <see cref="BearingTrackPool"/> and
/// <see cref="TriangulationKernel"/>. It carries physical ship geometry and measured
/// signature observables only; <see cref="ShipId"/> is a network participant slot (not an
/// <see cref="EntityHandle"/> and never a target identity).
/// </summary>
#pragma warning disable CA1051
public struct BearingStrobeObservation
{
    public uint ShipId;
    public Vec3d ShipPosM;
    public Vec3d ShipVelMps;
    public double AzRad;
    public double ElRad;
    public double AzSigmaRad;
    public double ElSigmaRad;
    public MeasurementMask Mask;
    public SensorDomain Domain;
    public uint BandMask;
    public double FrequencyHz;
    public double FrequencySigmaHz;
    public double PriS;
    public bool HasAngularRate;
    public double AzRateRadps;
    public double ElRateRadps;
    public double TimestampS;
    public uint TimestampTick;
    public bool SupportsOwnShipPassiveRanging;
}
#pragma warning restore CA1051

/// <summary>
/// Public representation of a promoted/fused 3D track used by the Phase 4D-2 kernels.
/// World radar-track storage remains <see cref="TrackSlot"/>; <see cref="TrackerAndFusion"/>
/// converts between the two without changing legacy track semantics. A promoted passive
/// estimate only becomes a fire-control <see cref="TrackSlot"/> when nominal and explicitly
/// imported by the caller.
/// </summary>
#pragma warning disable CA1051
public struct Track3D
{
    public uint TrackId;
    public bool Valid;
    public TrackLifecycleState State;
    public TrackConfidence Confidence;
    public SensorDomain SourceDomain;
    public MeasurementMask MeasurementMask;
    public bool HasValidRange;
    public bool HasAcceleration;
    public Vec3d PositionM;
    public Vec3d VelocityMps;
    public Vec3d AccelerationMps2;
    public CovMatrix9 Covariance;
    public ulong ContributorMask;
    public uint LastFusedTick;
    public uint TimestampTick;
    public double TimestampS;
}
#pragma warning restore CA1051

/// <summary>
/// One blind triangulation solution. Two-ship coplanar ghosts are emitted with
/// <see cref="Confidence"/> = <see cref="TrackConfidence.TentativeGhostAmbiguous"/> until a
/// third ship or observable angular-rate consistency uniquely resolves them.
/// </summary>
#pragma warning disable CA1051
public struct TriangulationCandidate
{
    public bool Valid;
    public Vec3d PositionM;
    public Vec3d VelocityMps;
    public bool HasVelocity;
    public double SpeedMps;
    public CovMatrix9 Covariance;
    public TrackConfidence Confidence;
    public double RangeAM;
    public double RangeBM;
    public double CrossingAngleRad;
    public double SigmaPosM;
    public double Chi2Perp;
    public double MissDistanceM;
    public int StrobeAIndex;
    public int StrobeBIndex;
    public uint ShipAId;
    public uint ShipBId;
    public int SupportingShips;
    public SensorDomain Domain;
    public double TimestampS;
}
#pragma warning restore CA1051

/// <summary>
/// Range-gate descriptor produced by cross-domain cueing. A promoted nominal 3D track
/// requests a narrow gate around its range estimate; an unpromoted bearing track or a
/// ghost-ambiguous triangulation requests a full-instrumented-range search inside the
/// angular basket.
/// </summary>
public readonly record struct CueRangeGateM(
    bool FullInstrumentedRange,
    double MinRangeM,
    double MaxRangeM,
    double CenterRangeM,
    double HalfWidthM)
{
    public static CueRangeGateM Full(double minRangeM, double maxRangeM) =>
        new(true, minRangeM, maxRangeM, 0.0, 0.0);

    public static CueRangeGateM Narrow(double centerRangeM, double sigmaRangeM) =>
        new(false, Math.Max(0.0, centerRangeM - (3.0 * sigmaRangeM)), centerRangeM + (3.0 * sigmaRangeM), centerRangeM, 3.0 * sigmaRangeM);
}

/// <summary>
/// Datalink node role. AWACS/GCI surveillance sources carry the long stale cutoff
/// (15 s); fighter tactical links use 6 s.
/// </summary>
public enum DatalinkNodeRole : byte
{
    Fighter = 0,
    AwacsGci = 1,
}

public enum DatalinkKind : byte
{
    None = 0,
    VoiceGciWw2 = 1,
    ColdWarGciLink4 = 2,
    Link16 = 3,
    MadlIfdl = 4,
}

/// <summary>
/// Authored/programmatic datalink capability profile. Defaults are resolved by
/// <see cref="DatalinkKernel.ForKind"/>. <see cref="DatalinkSpec"/> is a pure immutable
/// capability descriptor and never carries entity identity.
/// </summary>
public sealed record DatalinkSpec
{
    public DatalinkKind Kind { get; init; } = DatalinkKind.None;
    public DatalinkNodeRole Role { get; init; } = DatalinkNodeRole.Fighter;

    /// <summary>Transmission cadence in seconds.</summary>
    public double CadenceS { get; init; } = 1.0;

    /// <summary>Nominal channel latency in seconds.</summary>
    public double LatencyS { get; init; } = 0.5;

    /// <summary>Position/velocity grid quantization in metres.</summary>
    public double QuantizationM { get; init; } = 30.0;

    /// <summary>Stale-packet discard cutoff in seconds (fighter 6 s, AWACS/GCI 15 s).</summary>
    public double MaxLatencyS { get; init; } = 6.0;

    /// <summary>True only for Link-16 and MADL/IFDL: packets may enter 3D IMM / OOSM / Fast CI.</summary>
    public bool SupportsThreeDimensionalFusion { get; init; }

    /// <summary>True for peer-to-peer tactical meshes (Link-16, MADL/IFDL).</summary>
    public bool SupportsPeerMesh { get; init; }

    /// <summary>True only for Link-16: an intermediate live node with LOS to both endpoints may relay.</summary>
    public bool SupportsRelay { get; init; }

    /// <summary>True for LPI directional links (MADL/IFDL); enforces strict body-FRD antenna FOR.</summary>
    public bool Directional { get; init; }

    /// <summary>3 dB mainlobe half-angle in radians for directional links (2-5 deg).</summary>
    public double MainlobeHalfAngleRad { get; init; } = 3.0 * Math.PI / 180.0;

    /// <summary>True when an omni emission is observable by enemy ESM/RWR.</summary>
    public bool OmniEsmDetectable { get; init; }

    /// <summary>True when the link can share passive bearing strobes for cooperative triangulation.</summary>
    public bool SharesBearingStrobes { get; init; }

    /// <summary>Era RF centre frequency in hertz (for ESM band observability/cueing).</summary>
    public double CenterFrequencyHz { get; init; } = 1.0e9;

    /// <summary>True when packets may be used as a steering/cueing vector only (Cold War Link-4A).</summary>
    public bool SteeringVectorOnly { get; init; }

    /// <summary>True for quantized voice SA plots only; strictly excluded from 3D IMM/OOSM.</summary>
    public bool QuantizedSaOnly { get; init; }
}

/// <summary>
/// Per-node mutable datalink state. All fields are finite, deterministic simulation state
/// and are included in world snapshots and hashing.
/// </summary>
#pragma warning disable CA1051
public struct DatalinkState
{
    public bool Configured;
    public uint NodeBitIndex;
    public uint NextPacketId;
    public double TxAccumulatorS;
    public uint PacketsSent;
    public uint PacketsReceived;
    public uint PacketsFused;
    public uint PacketsSkippedRumor;
    public uint PacketsDroppedStale;
    public uint LastFusedTick;
    public ulong LocalContributorMask;
}
#pragma warning restore CA1051

/// <summary>
/// Offboard 3D track packet carried by <see cref="DatalinkPacketRing"/>. TimestampS/TimestampTick
/// are the original measurement source time/tick; <see cref="StateTimestampS"/> is the time at
/// which the kinematic payload was valid (equal to TimestampS for legacy/kernel packets, and the
/// sender's current time for a coasted world packet whose source measurement is older).
/// <see cref="DeliveryTick"/> is the scheduled arrival tick at the receiver. The payload is purely
/// kinematic plus network metadata (no target identity handle).
/// </summary>
#pragma warning disable CA1051
public struct DatalinkTrackPacket
{
    public uint PacketId;
    public uint SenderId;
    public DatalinkKind Kind;
    public DatalinkNodeRole SenderRole;
    public uint TimestampTick;
    public double TimestampS;
    public double StateTimestampS;
    public uint DeliveryTick;
    public Vec3d PositionM;
    public Vec3d VelocityMps;
    public Vec3d AccelerationMps2;
    public CovMatrix9 Covariance;
    public ulong ContributorMask;
    public uint LastFusedTick;
    public bool HasAcceleration;
    public bool HasValidRange;
    public TrackConfidence Confidence;
    public uint TrackId;
    public double QuantizationM;
}
#pragma warning restore CA1051
