using System;
using SimCore.Contracts;

namespace SimCore;

/// <summary>
/// Seeker/homing mode of an ordnance. Legacy guided ordnance without a passive
/// seeker block derives <see cref="OrdnanceSeekerKind.LauncherTrackDatalink"/>,
/// unguided ordnance derives <see cref="None"/>. ActiveRadar is selected at
/// runtime by <c>SetOrdnanceActiveSeeker</c>.
/// </summary>
public enum OrdnanceSeekerKind : byte
{
    None = 0,
    LauncherTrackDatalink = 1,
    ActiveRadar = 2,
    SemiActiveRadar = 3,
    IrGen1Reticle = 4,
    IrGen2Rosette = 5,
    IrGen3TwoColor = 6,
    IrGen4Iir = 7,
}

public enum SarhSeekerPhase : byte
{
    Searching = 0,
    Locked = 1,
    Coasting = 2,
    Lost = 3,
}

/// <summary>
/// Immutable, validated passive semi-active radar homing seeker definition.
/// The receiver's <see cref="RfReceiverSpec.Antenna"/> is the seeker receive
/// aperture; it is never the illuminator's antenna. The illuminator pointing is
/// carried by each tick's <see cref="RfEmission.BeamDirection"/> and
/// <see cref="RfEmission.Antenna"/>.
/// </summary>
public sealed class SarhSeekerSpec
{
    public SarhSeekerSpec(
        RfReceiverSpec receiver,
        double gimbalLimitRad,
        double dopplerGateHalfWidthMps,
        double minClosingSpeedMps,
        double coastDurationS,
        double dropThresholdS,
        bool requireContinuousIllumination,
        bool requireRearReference,
        bool midcourseDatalinkEnabled,
        double handoffRangeM,
        RfAntennaPattern rearReferenceAntenna,
        CcmConfig? ccmConfig = null,
        bool floodIllumination = false,
        FrontEndConfig? frontEnd = null)
    {
        RfDefinitionValidation.ValidateReceiverSpec(in receiver);
        if (receiver.Role != RfReceiverRole.OneWayIntercept)
        {
            throw new ArgumentOutOfRangeException(nameof(receiver), "A passive SARH receiver must use the one_way_intercept role.");
        }

        if (!double.IsFinite(gimbalLimitRad) || gimbalLimitRad <= 0.0 || gimbalLimitRad > Math.PI * 0.5)
        {
            throw new ArgumentOutOfRangeException(nameof(gimbalLimitRad), "Gimbal limit must be in (0, pi/2] rad.");
        }

        if (!double.IsFinite(dopplerGateHalfWidthMps) || dopplerGateHalfWidthMps <= 0.0)
        {
            throw new ArgumentOutOfRangeException(nameof(dopplerGateHalfWidthMps), "Doppler gate half-width must be finite and positive.");
        }

        if (!double.IsFinite(minClosingSpeedMps) || minClosingSpeedMps < 0.0)
        {
            throw new ArgumentOutOfRangeException(nameof(minClosingSpeedMps), "Minimum closing speed must be finite and nonnegative.");
        }

        if (!double.IsFinite(coastDurationS) || coastDurationS <= 0.0)
        {
            throw new ArgumentOutOfRangeException(nameof(coastDurationS), "Coast duration must be finite and positive.");
        }

        if (!double.IsFinite(dropThresholdS) || dropThresholdS < coastDurationS)
        {
            throw new ArgumentOutOfRangeException(nameof(dropThresholdS), "Drop threshold must be finite and at least the coast duration.");
        }

        if (!double.IsFinite(handoffRangeM) || handoffRangeM < 0.0)
        {
            throw new ArgumentOutOfRangeException(nameof(handoffRangeM), "Handoff range must be finite and nonnegative (zero disables midcourse handoff).");
        }

        if (midcourseDatalinkEnabled && requireContinuousIllumination)
        {
            throw new ArgumentOutOfRangeException(nameof(midcourseDatalinkEnabled), "Midcourse datalink is only valid for a non-continuous (RequireContinuousIllumination=false) seeker.");
        }

        bool hasRearAntenna = rearReferenceAntenna.MainlobeGainLin != 0.0 ||
                              rearReferenceAntenna.SidelobeGainLin != 0.0 ||
                              rearReferenceAntenna.HalfBeamwidthRad != 0.0;
        if (requireRearReference && !hasRearAntenna)
        {
            throw new ArgumentOutOfRangeException(nameof(rearReferenceAntenna), "Rear reference requires a dedicated rear-reference antenna pattern.");
        }

        if (requireRearReference || hasRearAntenna)
        {
            RfCulling.ValidateAntenna(rearReferenceAntenna, nameof(rearReferenceAntenna));
        }

        CcmConfig effectiveCcm = ccmConfig ?? SarhSeekerKernel.DefaultCcmConfig;
        CounterCountermeasureGate.ValidateConfig(in effectiveCcm);
        Receiver = receiver;
        GimbalLimitRad = gimbalLimitRad;
        DopplerGateHalfWidthMps = dopplerGateHalfWidthMps;
        MinClosingSpeedMps = minClosingSpeedMps;
        CoastDurationS = coastDurationS;
        DropThresholdS = dropThresholdS;
        RequireContinuousIllumination = requireContinuousIllumination;
        RequireRearReference = requireRearReference;
        MidcourseDatalinkEnabled = midcourseDatalinkEnabled;
        HandoffRangeM = handoffRangeM;
        RearReferenceAntenna = rearReferenceAntenna;
        CcmConfig = effectiveCcm;
        FloodIllumination = floodIllumination;
        FrontEndConfig effectiveFrontEnd = frontEnd ?? FrontEndConfig.LegacyRadarDefault;
        FrontEndConfig.ValidateConfig(in effectiveFrontEnd);
        FrontEnd = effectiveFrontEnd;
    }

    public RfReceiverSpec Receiver { get; }
    public double GimbalLimitRad { get; }
    public double DopplerGateHalfWidthMps { get; }
    public double MinClosingSpeedMps { get; }
    public double CoastDurationS { get; }
    public double DropThresholdS { get; }
    public bool RequireContinuousIllumination { get; }
    public bool RequireRearReference { get; }
    /// <summary>True only when this missile is explicitly configured with an optional launcher midcourse datalink.</summary>
    public bool MidcourseDatalinkEnabled { get; }
    public double HandoffRangeM { get; }
    public RfAntennaPattern RearReferenceAntenna { get; }
    /// <summary>Per-seeker CCM gate thresholds (defaults to SarhSeekerKernel.DefaultCcmConfig).</summary>
    public CcmConfig CcmConfig { get; }
    /// <summary>Explicit flood/HOJ illumination mode: accepts any eligible in-passband illuminator channel.</summary>
    public bool FloodIllumination { get; }
    /// <summary>Seeker receiver-stage configuration (defaults to the legacy world defaults).</summary>
    public FrontEndConfig FrontEnd { get; }

    internal SarhSeekerSpec WithCcm(CcmConfig ccmConfig) =>
        new(Receiver, GimbalLimitRad, DopplerGateHalfWidthMps, MinClosingSpeedMps, CoastDurationS, DropThresholdS,
            RequireContinuousIllumination, RequireRearReference, MidcourseDatalinkEnabled, HandoffRangeM,
            RearReferenceAntenna, ccmConfig, FloodIllumination, FrontEnd);

    internal SarhSeekerSpec WithFrontEnd(FrontEndConfig frontEnd) =>
        new(Receiver, GimbalLimitRad, DopplerGateHalfWidthMps, MinClosingSpeedMps, CoastDurationS, DropThresholdS,
            RequireContinuousIllumination, RequireRearReference, MidcourseDatalinkEnabled, HandoffRangeM,
            RearReferenceAntenna, CcmConfig, FloodIllumination, frontEnd);

    /// <summary>Stable flags byte used by the binary seeker section.</summary>
    public byte FlagsByte =>
        (byte)((RequireContinuousIllumination ? 1 : 0) | (RequireRearReference ? 2 : 0) | (MidcourseDatalinkEnabled ? 4 : 0) |
            (FloodIllumination ? 8 : 0));
}

/// <summary>
/// Per-ordnance passive seeker runtime state. All members are value types so
/// the SoA array is copied/hashed without allocation. <see cref="LosDirWorld"/>
/// and <see cref="LosRateWorldRadps"/> are the filtered seeker-to-target LOS
/// unit vector and inertial angular velocity at <see cref="LastDetectTimeS"/>.
/// <see cref="ClosingSpeedMps"/> is the observable Doppler-derived closure (or
/// zero for an angle-only seeker that uses guidance nominal closure).
/// <see cref="RangeAssumedM"/> is a retained zero-valued snapshot field kept
/// only for binary/snapshot layout compatibility; guidance never reads it.
/// </summary>
public readonly record struct SarhSeekerState(
    SarhSeekerPhase Phase,
    EntityHandle Illuminator,
    EntityHandle Target,
    double CenterFrequencyHz,
    double LastDetectTimeS,
    double TrackedPathRateMps,
    double DopplerHz,
    Vec3d LosDirWorld,
    Vec3d LosRateWorldRadps,
    double ClosingSpeedMps,
    double RangeAssumedM,
    double LastSnrLin,
    double LastSinrLin,
    bool RearReferenceValid)
{
    public bool Locked => Phase == SarhSeekerPhase.Locked;
    public bool Coasting => Phase == SarhSeekerPhase.Coasting;
    public bool Lost => Phase == SarhSeekerPhase.Lost;
    public bool Searching => Phase == SarhSeekerPhase.Searching;
}

/// <summary>
/// Diagnostic result of one seeker tick. Not part of hashed world state; used by
/// direct kernel tests and optional test accessors.
/// </summary>
public readonly record struct SarhSeekerDiagnostics(
    bool IlluminationValid,
    bool RearReferenceRequired,
    bool RearReferenceValid,
    EntityHandle Illuminator,
    EntityHandle EvaluatedTarget,
    int CandidatesEvaluated,
    bool Detected,
    bool CulledBand,
    bool CulledGimbal,
    bool CulledHorizon,
    bool CulledTerrain,
    bool CulledPower,
    bool CulledDopplerGate,
    bool CulledMinClosing,
    bool CulledMlc,
    double ReceivedPowerW,
    double ProcessedSignalW,
    double SnrLin,
    double SinrLin,
    double Pd,
    double Draw,
    double DopplerHz,
    double PathRateMps,
    double BistaticRcsM2,
    double TxGainLin,
    double RxGainLin,
    double TotalLossLin,
    double Leg1AtmLossLin,
    double Leg2AtmLossLin,
    double Leg1ChaffLossLin,
    double Leg2ChaffLossLin,
    double RearReferencePowerW,
    double BistaticRangeM,
    bool RangeValid,
    double AngleSigmaRad,
    double DopplerSigmaHz,
    double CcmInducedAngleBiasRad,
    bool CcmRejected,
    ReasonCode CcmRejectionReason,
    bool CcmDeceptionObserved,
    double RearReferencePathRateMps);
