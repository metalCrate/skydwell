using System;
using System.Runtime.CompilerServices;

namespace SimCore.Contracts;

/// <summary>
/// Complex double-precision scalar used for coherent RF field amplitudes.
/// </summary>
#pragma warning disable CA1051 // Locked contract layout in Docs/CONTRACTS.md
public readonly struct ComplexD(double re, double im)
{
    public readonly double Re = re;
    public readonly double Im = im;

    public double MagnitudeSq => (Re * Re) + (Im * Im);
    public double Magnitude => Math.Sqrt(MagnitudeSq);
}
#pragma warning restore CA1051

/// <summary>
/// Operating RF frequency band bitmask for 1-op spectral culling.
/// </summary>
[Flags]
public enum RfBand : ushort
{
    None = 0,
    Vhf = 1 << 0,
    Uhf = 1 << 1,
    L = 1 << 2,
    S = 1 << 3,
    C = 1 << 4,
    X = 1 << 5,
    Ku = 1 << 6,
    K = 1 << 7,
    Ka = 1 << 8,
    W = 1 << 9,
}

public enum RfCoherenceMode : byte
{
    NonCoherent = 0,
    CoherentPulseDoppler = 1,
}

public enum RfPrfRegime : byte
{
    Lprf = 0,
    Mprf = 1,
    Hprf = 2,
    Cw = 3,
}

public enum RfAngleTrackerKind : byte
{
    ConicalScan = 0,
    Monopulse = 1,
}

public enum RfSteeringKind : byte
{
    Msa = 0,
    Esa = 1,
}

public enum RfPolarization : byte
{
    Horizontal = 0,
    Vertical = 1,
    Circular = 2,
}

[Flags]
public enum RfEccmCapabilities : uint
{
    None = 0,
    SidelobeBlanking = 1 << 0,
    SidelobeCancellation = 1 << 1,
    LeadingEdge = 1 << 2,
    RangeDopplerConsistency = 1 << 3,
    PhaseAnomaly = 1 << 4,
    FrequencyAgility = 1 << 5,
    LpiWaveform = 1 << 6,
    PriJitter = 1 << 7,
    HomeOnJam = 1 << 8,
    NctrHighRangeResolution = 1 << 9,
    NctrJetEngineModulation = 1 << 10,
}

public enum RfReceiverRole : byte
{
    /// <summary>1-way R^-2 link budget (RWR, ESM, jammer-to-radar, passive HOJ).</summary>
    OneWayIntercept = 0,

    /// <summary>2-way R^-4 monostatic skin-return budget (active radar).</summary>
    TwoWayRadar = 1,
}

public enum ArrivalKind : byte
{
    DirectSkinEcho,
    SpecularMultipath,
    CrossEyeRepeater,
    TerrainBounceJam,
    ChaffOrDecoy,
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

/// <summary>
/// Strictly Count == 1 in v1; Count 2..4 enabled post-v1 (Multipath / Terrain Bounce / Cross-Eye).
/// </summary>
#pragma warning disable CA1051 // Locked contract layout in Docs/CONTRACTS.md
public struct RfArrivalCluster
{
    public byte Count;
    public RfArrivalBuffer Items;
}
#pragma warning restore CA1051

[Flags]
public enum MeasurementMask : byte
{
    None = 0,
    Range = 1 << 0,
    Azimuth = 1 << 1,
    Elevation = 1 << 2,
    Doppler = 1 << 3,
}

/// <summary>
/// Standardized sensor detection output. Masked-out fields carry 0.0 (never Infinity/NaN)
/// and are omitted from Kalman innovation H/R.
/// </summary>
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

/// <summary>
/// Extensible waveform discriminator (A2G/SAR/GMTI values reserved for post-Phase-3 slices).
/// </summary>
public enum RfWaveformKind : byte
{
    NonCoherentPulse = 0,
    ContinuousWave = 1,
    PulseDopplerLprf = 2,
    PulseDopplerMprf = 3,
    PulseDopplerHprf = 4,
    LpiAgile = 5,
    NoiseJammer = 6,
    DrfmRepeater = 7,
    ReservedSar = 8,
    ReservedGmti = 9,
    PassiveReturn = 10,
}

/// <summary>
/// Antenna pattern descriptor with mainlobe peak gain, 3 dB half-angle, and absolute linear sidelobe gain.
/// </summary>
public readonly struct RfAntennaPattern
{
    public double MainlobeGainLin { get; init; }
    public double HalfBeamwidthRad { get; init; }
    public double SidelobeGainLin { get; init; }
}

/// <summary>
/// Compact blittable RF emission descriptor published onto the tick's RF signal bus.
/// Radiated power is derived solely from PeakPowerW, Antenna.MainlobeGainLin, and SystemLossLin.
/// </summary>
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
    /// <summary>Transient sub-array beam-broadening factor carried from the scheduled dwell (0/1 = full aperture).</summary>
    public double BeamwidthScale { get; init; }
    public double SystemLossLin { get; init; }
    public double ErpW => (PeakPowerW * Antenna.MainlobeGainLin) / SystemLossLin;
    public RfDeceptionParams Deception { get; init; }
}

/// <summary>
/// Receiver-local RWR/ESM observation derived from an intercepted RfEmission.
/// </summary>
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

/// <summary>
/// Receiver front-end parameters used by the 5-step culling funnel and receiver stages.
/// </summary>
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

/// <summary>
/// Aspect- and band-dependent RCS signature in square meters.
/// </summary>
public readonly struct RcsProfile
{
    public double NoseRcsM2 { get; init; }
    public double BeamRcsM2 { get; init; }
    public double TailRcsM2 { get; init; }
}

/// <summary>
/// Blittable target descriptor for decoupled 2-way radar culling and receiver evaluation.
/// </summary>
public readonly struct RfTargetDescriptor
{
    public EntityHandle Target { get; init; }
    public Vec3d PositionM { get; init; }
    public Vec3d VelocityMps { get; init; }
    public Quatd BodyToWorld { get; init; }
    public RcsProfile Rcs { get; init; }
    public double PhysicalLengthM { get; init; }
    public byte SwerlingCase { get; init; }
    public RfTargetPropulsionKind PropulsionKind { get; init; }

    /// <summary>
    /// Same-cell chaff RCS (m^2) produced by the dwell's resolution-cell partitioning: weighted by dipole
    /// resonance at the cell carrier and, for coherent reception, decorrelated by internal Doppler spread over
    /// the coherent integration time. It is not the aircraft-style band-scaled RCS. Added to the
    /// <c>FrontEndConfig</c>-level legacy scalar interference. Zero for resolved chaff descriptors.
    /// </summary>
    public double InCellChaffRcsM2 { get; init; }
}

public enum RfRadarMode : byte
{
    Rws = 0,
    Vs = 1,
    Tws = 2,
    Sam = 3,
    Stt = 4,
    Acm = 5,
    Ram = 6,
}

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

    // Phase 4D-2 additive cue-basket descriptor. Legacy callers leave these at zero/false
    // and retain the original beam/raster schedule.
    public double AzimuthHalfWidthRad { get; init; }
    public double ElevationHalfWidthRad { get; init; }
    public double MinRangeM { get; init; }
    public double MaxRangeM { get; init; }
    public bool FullInstrumentedRange { get; init; }
    public CueRangeGateM RangeGate { get; init; }

    public bool HasCueBasket =>
        AzimuthHalfWidthRad > 0.0 || ElevationHalfWidthRad > 0.0 ||
        MaxRangeM > 0.0 || FullInstrumentedRange || RangeGate.MaxRangeM > 0.0;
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
    /// <summary>Monotonic aperture schedule step used for deterministic frequency-hop and PRI-jitter indexing.</summary>
    public uint ScheduleStep { get; init; }
    /// <summary>Sub-array beam broadening factor (1/sqrt(T/R fraction) for partitioned ESA dwells; 0 or 1 = full aperture).</summary>
    public double BeamwidthScale { get; init; }

    /// <summary>Phase 4D-2 cue angular half-widths and range gate carried from the request (zero for legacy dwells).</summary>
    public double AzimuthHalfWidthRad { get; init; }
    public double ElevationHalfWidthRad { get; init; }
    public double MinRangeM { get; init; }
    public double MaxRangeM { get; init; }
    public bool FullInstrumentedRange { get; init; }
    public CueRangeGateM RangeGate { get; init; }
}

public enum RfMeasurementKind : byte
{
    Full3D = 0,
    VelocityAngleOnly = 1,
    AngleOnlyStrobe = 2,
}

public enum NctrKind : byte
{
    None = 0,
    JetEngineModulation = 1,
    HighRangeResolution = 2,
}

/// <summary>
/// Physical target propulsion/class for NCTR gating (R2-D-8, audit #10). Unknown is the safe
/// default: no JEM/HRR is reported for unclassified targets, missiles, chaff, or non-emitting bodies.
/// </summary>
public enum RfTargetPropulsionKind : byte
{
    Unknown = 0,
    PistonPropeller = 1,
    Jet = 2,
    Missile = 3,
    Chaff = 4,
    None = 5,
}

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

    /// <summary>
    /// Portion of <see cref="JsRatioLin"/> caused by noise jammers inside the receiver's mainlobe.
    /// Sidelobe cancellation cannot null this component. Zero on legacy/manual detections.
    /// </summary>
    public double MainlobeJsRatioLin { get; init; }

    /// <summary>
    /// Portion of <see cref="JsRatioLin"/> caused by noise jammers outside the receiver's mainlobe.
    /// Sidelobe cancellation nulls only this component. When both split fields are zero on a legacy
    /// detection, the counter-countermeasure gate treats the total <see cref="JsRatioLin"/> as sidelobe.
    /// </summary>
    public double SidelobeJsRatioLin { get; init; }

    public RfEccmCapabilities EccmFlags { get; init; }
    public bool HasDeception { get; init; }
    /// <summary>
    /// Physical waveform observables measured by the receiver (R2-D #26). CCM gates consume
    /// these fields rather than inspecting the emitter's internal <see cref="Deception"/> truth.
    /// Zero on clean/un-deceived detections.
    /// </summary>
    public double LeadingEdgeOffsetM { get; init; }
    public double VelocityGateOffsetMps { get; init; }
    public double ConicalScanAmDepth { get; init; }
    public double CrossEyeGainRatio { get; init; }
    /// <summary>Monopulse quadrature phase anomaly Q_anom = wrap(CrossEyePhaseRad - pi).</summary>
    public double MonopulseQuadratureAnomalyRad { get; init; }
    /// <summary>Per-detection auxiliary guard/mainlobe power ratio for SLB (0 = no guard trip; must be finite non-negative).</summary>
    public double AuxGuardPowerRatioLin { get; init; }
    /// <summary>Expected radial range-rate for this detection's associated track (m/s), used only when <see cref="HasExpectedTrackRangeRate"/> is true.</summary>
    public double ExpectedTrackRangeRateMps { get; init; }
    /// <summary>True when <see cref="ExpectedTrackRangeRateMps"/> is available for this detection (otherwise range-rate consistency is skipped).</summary>
    public bool HasExpectedTrackRangeRate { get; init; }
    /// <summary>Legacy diagnostic copy of the emitter deception parameters; CCM gates must not read this.</summary>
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

public enum TrackLifecycleState : byte
{
    Dropped = 0,
    Tentative = 1,
    Firm = 2,
    Coasting = 3,
}

[InlineArray(9)]
public struct StateVector9
{
    private double _element0;
}

[InlineArray(81)]
public struct CovMatrix9
{
    private double _element0;
}

#pragma warning disable CA1051 // Locked blittable contract layout in Docs/CONTRACTS.md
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

/// <summary>
/// Era-appropriate radar tracker tier (audit #9). <see cref="ImmKalman"/> is the legacy
/// default 9-state CV/CA IMM filter. <see cref="AlphaBeta"/> is a fixed-gain alpha-beta
/// tracker for Cold War digital/analog-assisted track-while-scan sets. <see cref="RawBlip"/>
/// is the WWII analog-scope model: raw plotted positions with no kinematic filtering,
/// no velocity/acceleration estimate, and no predictive coasting.
/// </summary>
public enum RadarTrackerKind : byte
{
    ImmKalman = 0,
    AlphaBeta = 1,
    RawBlip = 2,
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

    /// <summary>
    /// Alpha-beta position gain. Zero is the C# default sentinel and resolves to
    /// <see cref="DefaultAlphaGain"/>; only valid when <see cref="Kind"/> is
    /// <see cref="RadarTrackerKind.AlphaBeta"/>.
    /// </summary>
    public double AlphaGain { get; init; }

    /// <summary>
    /// Alpha-beta velocity gain. Zero is the C# default sentinel and resolves to
    /// <see cref="DefaultBetaGain"/>; only valid when <see cref="Kind"/> is
    /// <see cref="RadarTrackerKind.AlphaBeta"/>.
    /// </summary>
    public double BetaGain { get; init; }

    /// <summary>
    /// Resolves the tracker's track capacity. A raw <see cref="MaxTracks"/> of zero is the
    /// legacy/default sentinel (C# callers that omit the property) and means
    /// <see cref="DefaultMaxTracks"/>; explicit configuration values are in [1, 256].
    /// </summary>
    public int ResolveMaxTracks() => MaxTracks == 0 ? DefaultMaxTracks : MaxTracks;

    /// <summary>Resolves the alpha-beta position gain; raw 0.0 means <see cref="DefaultAlphaGain"/>.</summary>
    public double ResolveAlphaGain() => AlphaGain == 0.0 ? DefaultAlphaGain : AlphaGain;

    /// <summary>Resolves the alpha-beta velocity gain; raw 0.0 means <see cref="DefaultBetaGain"/>.</summary>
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

    // Phase 4D-2 additive fusion metadata. Legacy radar tracks encode HasValidRange as
    // !IsAngleOnly and carry Confidence=Nominal, ContributorMask=0, LastFusedTick=0, so
    // their state-hash stream remains the legacy one (see WriteRfHash hash guard).
    public TrackConfidence Confidence;
    public bool HasValidRange;
    public ulong ContributorMask;
    public uint LastFusedTick;
}

public readonly struct RadarCommand
{
    public bool PowerOn { get; init; }
    public RfRadarMode Mode { get; init; }
    public double AzimuthCenterRad { get; init; }
    public double ElevationTiltRad { get; init; }
    public double AzimuthHalfWidthRad { get; init; }
    public bool OverrideAzimuthHalfWidth { get; init; }
    public bool OverridePrfRegime { get; init; }
    public RfPrfRegime PrfRegime { get; init; }
    public uint DesignatedTrackId { get; init; }
    public EntityHandle DesignatedTargetHint { get; init; }
}

public enum EwJammerPhase : byte
{
    Idle = 0,
    Capture = 1,
    WalkOff = 2,
    Dump = 3,
    Cooldown = 4,
}

public struct EwJammerState
{
    public EwJammerPhase Phase;
    public double PhaseElapsedS;
    public double TimeSinceInterceptS;
    public RfBand LatchedBand;
    public double LatchedCenterFreqHz;
    public double LatchedBandwidthHz;
    public Vec3d LatchedThreatDirWorld;
    public RfDeceptionParams ActiveDeception;
}
#pragma warning restore CA1051
