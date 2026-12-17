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
        double handoffRangeM,
        RfAntennaPattern rearReferenceAntenna)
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

        Receiver = receiver;
        GimbalLimitRad = gimbalLimitRad;
        DopplerGateHalfWidthMps = dopplerGateHalfWidthMps;
        MinClosingSpeedMps = minClosingSpeedMps;
        CoastDurationS = coastDurationS;
        DropThresholdS = dropThresholdS;
        RequireContinuousIllumination = requireContinuousIllumination;
        RequireRearReference = requireRearReference;
        HandoffRangeM = handoffRangeM;
        RearReferenceAntenna = rearReferenceAntenna;
    }

    public RfReceiverSpec Receiver { get; }
    public double GimbalLimitRad { get; }
    public double DopplerGateHalfWidthMps { get; }
    public double MinClosingSpeedMps { get; }
    public double CoastDurationS { get; }
    public double DropThresholdS { get; }
    public bool RequireContinuousIllumination { get; }
    public bool RequireRearReference { get; }
    public double HandoffRangeM { get; }
    public RfAntennaPattern RearReferenceAntenna { get; }

    /// <summary>Stable flags byte used by the binary seeker section.</summary>
    public byte FlagsByte =>
        (byte)((RequireContinuousIllumination ? 1 : 0) | (RequireRearReference ? 2 : 0));
}

/// <summary>
/// Per-ordnance passive seeker runtime state. All members are value types so
/// the SoA array is copied/hashed without allocation. <see cref="LosDirWorld"/>
/// and <see cref="LosRateWorldRadps"/> are the filtered seeker-to-target LOS
/// unit vector and inertial angular velocity at <see cref="LastDetectTimeS"/>.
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
    double DopplerSigmaHz);

/// <summary>
/// Provisional local chaff sphere used by 3F-2/3F-3 before the unified 3F-1
/// chaff kernel lands. It is intentionally isolated from the chaff owner's
/// eventual <c>ChaffCloudDescriptor</c> type so the lead can replace this shim
/// at merge time. The ray-cloud kernel below uses the same chord/optical-depth
/// physics expected of the unified kernel.
/// </summary>
public readonly record struct SarhChaffCloud(Vec3d CenterM, double RadiusM, double PeakOpticalDepth);

public static class SarhChaffExtinction
{
    public const double DefaultCloudRadiusM = 25.0;
    public const double DefaultPeakOpticalDepth = 2.5;
    public const double DefaultReferenceRcsM2 = 30.0;
    public const double MaxOpticalDepth = 40.0;

    public static SarhChaffCloud FromBallistic(in BallisticState state, BallisticDefinition definition)
    {
        double intensity = Math.Clamp(state.Intensity, 0.0, 1.0);
        double rcsScale = (definition.PeakRcsM2 ?? DefaultReferenceRcsM2) / DefaultReferenceRcsM2;
        return new SarhChaffCloud(
            state.PositionM,
            DefaultCloudRadiusM,
            DefaultPeakOpticalDepth * intensity * rcsScale);
    }

    /// <summary>Linear attenuation factor L_chaff = exp(min(tau_max, sum(tau_i))) >= 1.</summary>
    public static double ComputeChaffPathAttenuationLin(
        Vec3d aM,
        Vec3d bM,
        double frequencyHz,
        ReadOnlySpan<SarhChaffCloud> clouds)
    {
        if (clouds.Length == 0)
        {
            return 1.0;
        }

        double bandScale = ComputeBandScaleLin(frequencyHz);
        if (bandScale <= 0.0)
        {
            return 1.0;
        }

        double dx = bM.X - aM.X;
        double dy = bM.Y - aM.Y;
        double dz = bM.Z - aM.Z;
        double segLenSq = (dx * dx) + (dy * dy) + (dz * dz);
        if (segLenSq <= 1e-12)
        {
            return 1.0;
        }

        double segLen = Math.Sqrt(segLenSq);
        double ux = dx / segLen;
        double uy = dy / segLen;
        double uz = dz / segLen;
        double tau = 0.0;
        for (int i = 0; i < clouds.Length; i++)
        {
            SarhChaffCloud cloud = clouds[i];
            if (cloud.RadiusM <= 0.0 || cloud.PeakOpticalDepth <= 0.0)
            {
                continue;
            }

            double ox = cloud.CenterM.X - aM.X;
            double oy = cloud.CenterM.Y - aM.Y;
            double oz = cloud.CenterM.Z - aM.Z;
            double tMid = (ox * ux) + (oy * uy) + (oz * uz);
            double cx = aM.X + (ux * tMid);
            double cy = aM.Y + (uy * tMid);
            double cz = aM.Z + (uz * tMid);
            double ex = cloud.CenterM.X - cx;
            double ey = cloud.CenterM.Y - cy;
            double ez = cloud.CenterM.Z - cz;
            double d2 = (ex * ex) + (ey * ey) + (ez * ez);
            double r2 = cloud.RadiusM * cloud.RadiusM;
            if (d2 >= r2)
            {
                continue;
            }

            double halfChord = Math.Sqrt(r2 - d2);
            double t0 = Math.Max(0.0, tMid - halfChord);
            double t1 = Math.Min(segLen, tMid + halfChord);
            double chord = t1 - t0;
            if (chord <= 0.0)
            {
                continue;
            }

            // PeakOpticalDepth is the centre-crossing optical depth through the
            // full 2r diameter; an off-centre chord scales it by chord / (2r).
            tau += bandScale * cloud.PeakOpticalDepth * (chord / (2.0 * cloud.RadiusM));
            if (tau >= MaxOpticalDepth)
            {
                return Math.Exp(MaxOpticalDepth);
            }
        }

        return tau <= 0.0 ? 1.0 : Math.Exp(tau);
    }

    /// <summary>Simple X-band dipole resonance proxy for the provisional shim.</summary>
    public static double ComputeBandScaleLin(double frequencyHz)
    {
        if (!double.IsFinite(frequencyHz) || frequencyHz <= 0.0)
        {
            return 0.0;
        }

        double ghz = frequencyHz * 1e-9;
        double delta = (ghz - 10.0) / 4.0;
        return Math.Exp(-(delta * delta));
    }
}
