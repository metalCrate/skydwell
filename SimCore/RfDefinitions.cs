using System;
using SimCore.Contracts;

namespace SimCore;

public enum SensorMountKind : byte
{
    Radar = 1,
    Rwr = 2,
    EwPod = 3,
    Irst = 4,
    Maws = 5,
    Lwr = 6,
    Dircm = 7,
}

public readonly struct SensorMountSpec
{
    public string AssetPath { get; init; }
    public SensorMountKind Kind { get; init; }
    public Vec3d OffsetBodyM { get; init; }
    public Quatd MountToBody { get; init; }
}

public readonly struct EwJammerParams
{
    public double CaptureTimeS { get; init; }
    public double RangeWalkOffRateMps { get; init; }
    public double VelocityWalkOffRateMps2 { get; init; }
    public double MaxRangeOffsetM { get; init; }
    public double MaxVelocityOffsetMps { get; init; }
    public double DumpDurationS { get; init; }
}

/// <summary>
/// Authored per-mode radar profile. <see cref="Waveform"/> is always used for the selected profile;
/// receiver, front-end and CCM overrides apply only when their matching <c>Has*Override</c> flag is set,
/// otherwise the base <see cref="RadarDefinition"/> value is inherited.
/// </summary>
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

/// <summary>
/// Zero-allocation resolved view of the base radar configuration or one authored mode profile.
/// <see cref="ProfileIndex"/> is <c>-1</c> for the base default profile and otherwise the authored
/// index in <see cref="RadarDefinition.ModeProfiles"/>.
/// </summary>
public readonly struct ResolvedRadarProfile
{
    public int ProfileIndex { get; init; }
    public WaveformConfig Waveform { get; init; }
    public RfReceiverSpec Receiver { get; init; }
    public FrontEndConfig FrontEnd { get; init; }
    public CcmConfig Ccm { get; init; }
}

public sealed class RadarDefinition
{
    public const int MaxModeProfiles = 32;

    private readonly RadarModeProfile[]? modeProfiles;

    public RadarDefinition(in ApertureConfig aperture, in WaveformConfig waveform, in RfReceiverSpec receiver, in TrackerConfig tracker,
        FrontEndConfig? frontEnd = null, CcmConfig? ccm = null)
    {
        ApertureScheduler.ValidateConfig(in aperture);
        WaveformEmitter.ValidateWaveform(in waveform);
        RfDefinitionValidation.ValidateReceiverSpec(in receiver);
        if (receiver.Role != RfReceiverRole.TwoWayRadar)
        {
            throw new ArgumentOutOfRangeException(nameof(receiver), "Radar definition requires TwoWayRadar receiver role.");
        }

        TrackerAndFusion.ValidateConfig(in tracker);
        FrontEndConfig effectiveFrontEnd = frontEnd ?? FrontEndConfig.LegacyRadarDefault;
        CcmConfig effectiveCcm = ccm ?? CcmConfig.LegacyRadarDefault;
        FrontEndConfig.ValidateConfig(in effectiveFrontEnd);
        CounterCountermeasureGate.ValidateConfig(in effectiveCcm);
        Aperture = aperture;
        Waveform = waveform;
        Receiver = receiver;
        Tracker = tracker;
        FrontEnd = effectiveFrontEnd;
        Ccm = effectiveCcm;
        modeProfiles = null;
    }

    private RadarDefinition(RadarDefinition source, RadarModeProfile[]? validatedProfiles)
    {
        Aperture = source.Aperture;
        Waveform = source.Waveform;
        Receiver = source.Receiver;
        Tracker = source.Tracker;
        FrontEnd = source.FrontEnd;
        Ccm = source.Ccm;
        modeProfiles = validatedProfiles;
    }

    public ApertureConfig Aperture { get; }
    public WaveformConfig Waveform { get; }
    public RfReceiverSpec Receiver { get; }
    public TrackerConfig Tracker { get; }
    public FrontEndConfig FrontEnd { get; }
    public CcmConfig Ccm { get; }

    /// <summary>Authored optional mode profiles in pack order; empty for legacy single-waveform radars.</summary>
    public ReadOnlySpan<RadarModeProfile> ModeProfiles =>
        modeProfiles is null ? ReadOnlySpan<RadarModeProfile>.Empty : modeProfiles.AsSpan();

    /// <summary>Returns a validated radar definition carrying <paramref name="profiles"/> in authored order.</summary>
    public RadarDefinition WithModeProfiles(ReadOnlySpan<RadarModeProfile> profiles) =>
        new(this, ValidateAndCopyModeProfiles(profiles));

    /// <summary>
    /// Resolves the profile for <paramref name="mode"/> without allocating. With
    /// <paramref name="overridePrf"/> the first exact <c>(mode, prfRegime)</c> match in authored order wins,
    /// otherwise the first authored profile for <paramref name="mode"/> wins; either search falls back
    /// to the base default profile (<see cref="ResolvedRadarProfile.ProfileIndex"/> = <c>-1</c>) when no
    /// entry matches. Omitted overrides inherit the base radar receiver/front-end/CCM.
    /// </summary>
    public ResolvedRadarProfile ResolveProfile(RfRadarMode mode, bool overridePrf, RfPrfRegime prfRegime)
    {
        ReadOnlySpan<RadarModeProfile> profiles = ModeProfiles;
        if (overridePrf)
        {
            for (int i = 0; i < profiles.Length; i++)
            {
                ref readonly RadarModeProfile profile = ref profiles[i];
                if (profile.Mode == mode && profile.Waveform.PrfRegime == prfRegime)
                {
                    return CreateResolvedProfile(i, in profile);
                }
            }

            return BaseResolvedProfile;
        }

        for (int i = 0; i < profiles.Length; i++)
        {
            ref readonly RadarModeProfile profile = ref profiles[i];
            if (profile.Mode == mode)
            {
                return CreateResolvedProfile(i, in profile);
            }
        }

        return BaseResolvedProfile;
    }

    /// <summary>
    /// Resolves a previously selected profile index in O(1): <c>-1</c> returns the base default,
    /// <c>0..ModeProfiles.Length-1</c> returns that authored entry with inherited base defaults.
    /// Any other index throws <see cref="ArgumentOutOfRangeException"/>.
    /// </summary>
    public ResolvedRadarProfile ResolveProfileByIndex(int profileIndex)
    {
        if (profileIndex == -1)
        {
            return BaseResolvedProfile;
        }

        ReadOnlySpan<RadarModeProfile> profiles = ModeProfiles;
        if ((uint)profileIndex >= (uint)profiles.Length)
        {
            throw new ArgumentOutOfRangeException(nameof(profileIndex), "Radar mode profile index is outside the authored profile range.");
        }

        ref readonly RadarModeProfile profile = ref profiles[profileIndex];
        return CreateResolvedProfile(profileIndex, in profile);
    }

    private ResolvedRadarProfile BaseResolvedProfile => new()
    {
        ProfileIndex = -1,
        Waveform = Waveform,
        Receiver = Receiver,
        FrontEnd = FrontEnd,
        Ccm = Ccm,
    };

    private ResolvedRadarProfile CreateResolvedProfile(int index, in RadarModeProfile profile) => new()
    {
        ProfileIndex = index,
        Waveform = profile.Waveform,
        Receiver = profile.HasReceiverOverride ? profile.Receiver : Receiver,
        FrontEnd = profile.HasFrontEndOverride ? profile.FrontEnd : FrontEnd,
        Ccm = profile.HasCcmOverride ? profile.Ccm : Ccm,
    };

    private static RadarModeProfile[]? ValidateAndCopyModeProfiles(ReadOnlySpan<RadarModeProfile> profiles)
    {
        if (profiles.Length == 0)
        {
            return null;
        }

        if (profiles.Length > MaxModeProfiles)
        {
            throw new ArgumentOutOfRangeException(nameof(profiles), "Radar definition supports at most 32 mode profiles.");
        }

        var copy = new RadarModeProfile[profiles.Length];
        ulong seenPairs = 0;
        for (int i = 0; i < profiles.Length; i++)
        {
            RadarModeProfile profile = profiles[i];
            if (!Enum.IsDefined(profile.Mode))
            {
                throw new ArgumentOutOfRangeException(nameof(profiles), "A radar mode profile has an undefined radar mode.");
            }

            WaveformConfig waveform = profile.Waveform;
            try
            {
                WaveformEmitter.ValidateWaveform(in waveform);
            }
            catch (ArgumentException)
            {
                throw new ArgumentOutOfRangeException(nameof(profiles), "A radar mode profile has an invalid waveform.");
            }

            if (profile.HasReceiverOverride)
            {
                RfReceiverSpec receiver = profile.Receiver;
                try
                {
                    RfDefinitionValidation.ValidateReceiverSpec(in receiver);
                }
                catch (ArgumentException)
                {
                    throw new ArgumentOutOfRangeException(nameof(profiles), "A radar mode profile has an invalid receiver override.");
                }

                if (receiver.Role != RfReceiverRole.TwoWayRadar)
                {
                    throw new ArgumentOutOfRangeException(nameof(profiles), "A radar mode profile receiver override requires TwoWayRadar receiver role.");
                }
            }

            if (profile.HasFrontEndOverride)
            {
                FrontEndConfig frontEnd = profile.FrontEnd;
                try
                {
                    FrontEndConfig.ValidateConfig(in frontEnd);
                }
                catch (ArgumentException)
                {
                    throw new ArgumentOutOfRangeException(nameof(profiles), "A radar mode profile has an invalid front-end override.");
                }
            }

            if (profile.HasCcmOverride)
            {
                CcmConfig ccm = profile.Ccm;
                try
                {
                    CounterCountermeasureGate.ValidateConfig(in ccm);
                }
                catch (ArgumentException)
                {
                    throw new ArgumentOutOfRangeException(nameof(profiles), "A radar mode profile has an invalid CCM override.");
                }
            }

            // The waveform is validated above, so PrfRegime is a defined enum member in 0..3 and
            // the mode is a defined RfRadarMode in 0..6; their pair fits in bits 0..27.
            int pairBit = ((int)profile.Mode * 4) + (int)profile.Waveform.PrfRegime;
            ulong pairMask = 1UL << pairBit;
            if ((seenPairs & pairMask) != 0)
            {
                throw new ArgumentException("A radar mode profile duplicates an earlier (mode, prf_regime) pair.", nameof(profiles));
            }

            seenPairs |= pairMask;
            copy[i] = profile;
        }

        return copy;
    }
}

/// <summary>
/// Optional RWR/ESM receiver elevation coverage and measurement capability (R2-D-5, audit #12/#24).
/// Elevations are in radians in the receiver's local frame (+up); HasElevationMeasurement=false
/// denotes a 4-quadrant azimuth-only receiver that reports no elevation measurement and ignores
/// the elevation cone limits.
/// </summary>
public readonly record struct RwrCoverage(double MinElevationRad, double MaxElevationRad, bool HasElevationMeasurement)
{
    public static RwrCoverage FullSphere => new(-Math.PI * 0.5, Math.PI * 0.5, true);

    public void Validate()
    {
        if (!double.IsFinite(MinElevationRad) || !double.IsFinite(MaxElevationRad) ||
            MinElevationRad < -Math.PI * 0.5 - 1e-12 || MaxElevationRad > Math.PI * 0.5 + 1e-12 ||
            MinElevationRad >= MaxElevationRad)
        {
            throw new ArgumentOutOfRangeException(nameof(MinElevationRad), "RWR elevation coverage must satisfy -pi/2 <= min < max <= pi/2.");
        }
    }
}

/// <summary>
/// Optional RWR/ESM IFM/PDW measurement quality (R2-D-6, audit #24): Gaussian frequency error
/// sigma in Hz, relative bandwidth error sigma, and relative PRI/PRF error sigma. Zero (default)
/// reproduces ideal measurements for legacy assets.
/// </summary>
public readonly record struct RwrMeasurementQuality(double FrequencySigmaHz, double BandwidthRelativeSigma, double PriRelativeSigma)
{
    public static RwrMeasurementQuality Ideal => default;

    public bool IsIdeal => FrequencySigmaHz == 0.0 && BandwidthRelativeSigma == 0.0 && PriRelativeSigma == 0.0;

    public void Validate()
    {
        if (!double.IsFinite(FrequencySigmaHz) || FrequencySigmaHz < 0.0 ||
            !double.IsFinite(BandwidthRelativeSigma) || BandwidthRelativeSigma < 0.0 ||
            !double.IsFinite(PriRelativeSigma) || PriRelativeSigma < 0.0)
        {
            throw new ArgumentOutOfRangeException(nameof(FrequencySigmaHz), "RWR measurement quality sigmas must be finite and non-negative.");
        }

        if (FrequencySigmaHz > 1.0e12 ||
            BandwidthRelativeSigma >= 1.0 || PriRelativeSigma >= 1.0)
        {
            throw new ArgumentOutOfRangeException(nameof(FrequencySigmaHz), "RWR measurement quality requires frequency sigma <= 1 THz and relative sigmas < 1.");
        }
    }
}

public sealed class RwrDefinition
{
    public RwrDefinition(in RfReceiverSpec receiver, RwrCoverage coverage, RwrMeasurementQuality quality,
        FrontEndConfig? frontEnd = null)
    {
        RfDefinitionValidation.ValidateReceiverSpec(in receiver);
        if (receiver.Role != RfReceiverRole.OneWayIntercept)
        {
            throw new ArgumentOutOfRangeException(nameof(receiver), "RWR definition requires OneWayIntercept receiver role.");
        }

        coverage.Validate();
        quality.Validate();
        FrontEndConfig effectiveFrontEnd = frontEnd ?? FrontEndConfig.LegacyRadarDefault;
        FrontEndConfig.ValidateConfig(in effectiveFrontEnd);
        Receiver = receiver;
        Coverage = coverage;
        Quality = quality;
        FrontEnd = effectiveFrontEnd;
    }

    public RwrDefinition(in RfReceiverSpec receiver, RwrCoverage coverage) : this(in receiver, coverage, RwrMeasurementQuality.Ideal)
    {
    }

    public RwrDefinition(in RfReceiverSpec receiver) : this(in receiver, RwrCoverage.FullSphere, RwrMeasurementQuality.Ideal)
    {
    }

    public RfReceiverSpec Receiver { get; }
    public RwrCoverage Coverage { get; }
    public RwrMeasurementQuality Quality { get; }
    public FrontEndConfig FrontEnd { get; }

    /// <summary>Opt-in modern Gen 4 own-ship passive ranging for ESM. Disabled by default for RWRs.</summary>
    public bool SupportsOwnShipPassiveRanging { get; init; }
}

/// <summary>
/// Optional EW pod emitter/intercept limits (R3-D/E R3-DE-EW, audit #15): receive angular
/// field-of-view half-angle around pod boresight, whether the pod can receive while emitting
/// (look-through), configurable intercept-hold timeout, and a separate transmit antenna pattern.
/// Legacy defaults are full 360° FOR, simultaneous receive/transmit, 0.5 s hold, and
/// TxAntenna = Receiver.Antenna.
/// </summary>
public readonly record struct EwPodLimits(
    double FieldOfViewHalfAngleRad,
    bool ReceiveWhileTransmitting,
    double HoldTimeoutS,
    RfAntennaPattern TxAntenna)
{
    public static EwPodLimits Legacy(in RfReceiverSpec receiver) => new(Math.PI, true, 0.5, receiver.Antenna);

    public void Validate()
    {
        if (!double.IsFinite(FieldOfViewHalfAngleRad) || FieldOfViewHalfAngleRad <= 0.0 ||
            FieldOfViewHalfAngleRad > Math.PI + 1e-12)
        {
            throw new ArgumentOutOfRangeException(nameof(FieldOfViewHalfAngleRad), "EW pod field of view half-angle must be finite and in (0, pi].");
        }

        if (!double.IsFinite(HoldTimeoutS) || HoldTimeoutS < 0.0)
        {
            throw new ArgumentOutOfRangeException(nameof(HoldTimeoutS), "EW pod intercept-hold timeout must be finite and non-negative.");
        }

        RfCulling.ValidateAntenna(TxAntenna, nameof(TxAntenna));
    }
}

public sealed class EwPodDefinition
{
    public EwPodDefinition(in RfReceiverSpec receiver, in WaveformConfig waveform, in EwJammerParams jammer, RwrMeasurementQuality quality, EwPodLimits limits,
        FrontEndConfig? frontEnd = null)
    {
        RfDefinitionValidation.ValidateReceiverSpec(in receiver);
        if (receiver.Role != RfReceiverRole.OneWayIntercept)
        {
            throw new ArgumentOutOfRangeException(nameof(receiver), "EW pod definition requires OneWayIntercept receiver role.");
        }

        WaveformEmitter.ValidateWaveform(in waveform);
        RfDefinitionValidation.ValidateJammerParams(in jammer);
        quality.Validate();
        limits.Validate();
        FrontEndConfig effectiveFrontEnd = frontEnd ?? FrontEndConfig.LegacyRadarDefault;
        FrontEndConfig.ValidateConfig(in effectiveFrontEnd);
        Receiver = receiver;
        Waveform = waveform;
        Jammer = jammer;
        Quality = quality;
        Limits = limits;
        FrontEnd = effectiveFrontEnd;
    }

    public EwPodDefinition(in RfReceiverSpec receiver, in WaveformConfig waveform, in EwJammerParams jammer, RwrMeasurementQuality quality)
        : this(in receiver, in waveform, in jammer, quality, EwPodLimits.Legacy(in receiver))
    {
    }

    public EwPodDefinition(in RfReceiverSpec receiver, in WaveformConfig waveform, in EwJammerParams jammer)
        : this(in receiver, in waveform, in jammer, RwrMeasurementQuality.Ideal)
    {
    }

    public RfReceiverSpec Receiver { get; }
    public WaveformConfig Waveform { get; }
    public EwJammerParams Jammer { get; }
    public RwrMeasurementQuality Quality { get; }
    public EwPodLimits Limits { get; }
    public FrontEndConfig FrontEnd { get; }
}

internal static class RfDefinitionValidation
{
    private const RfBand AllBands = RfBand.Vhf | RfBand.Uhf | RfBand.L | RfBand.S | RfBand.C |
        RfBand.X | RfBand.Ku | RfBand.K | RfBand.Ka | RfBand.W;

    internal const RfEccmCapabilities AllEccmFlags = (RfEccmCapabilities)0x7FFu;

    public static void ValidateReceiverSpec(in RfReceiverSpec rx)
    {
        if (!Enum.IsDefined(rx.Role) ||
            rx.Passband == RfBand.None ||
            (rx.Passband & ~AllBands) != 0 ||
            (rx.EccmFlags & ~AllEccmFlags) != 0 ||
            !Enum.IsDefined(rx.Coherence) ||
            !Enum.IsDefined(rx.AngleTracker) ||
            !Enum.IsDefined(rx.Steering) ||
            !Enum.IsDefined(rx.Polarization))
        {
            throw new ArgumentOutOfRangeException(nameof(rx), "Receiver spec has invalid enum or band flags.");
        }

        if (!double.IsFinite(rx.CenterFrequencyHz) || rx.CenterFrequencyHz <= 0.0 ||
            !double.IsFinite(rx.BandwidthHz) || rx.BandwidthHz <= 0.0 ||
            !double.IsFinite(rx.NoiseFigureLin) || rx.NoiseFigureLin < 1.0 ||
            !double.IsFinite(rx.MinDetectableSignalW) || rx.MinDetectableSignalW <= 0.0 ||
            !double.IsFinite(rx.SystemLossLin) || rx.SystemLossLin < 1.0)
        {
            throw new ArgumentOutOfRangeException(nameof(rx), "Receiver spec has invalid scalar parameters.");
        }

        RfCulling.ValidateAntenna(rx.Antenna, nameof(rx));
    }

    public static void ValidateJammerParams(in EwJammerParams jammer)
    {
        if (!double.IsFinite(jammer.CaptureTimeS) || jammer.CaptureTimeS < 0.0 ||
            !double.IsFinite(jammer.RangeWalkOffRateMps) || jammer.RangeWalkOffRateMps < 0.0 ||
            !double.IsFinite(jammer.VelocityWalkOffRateMps2) || jammer.VelocityWalkOffRateMps2 < 0.0 ||
            !double.IsFinite(jammer.MaxRangeOffsetM) || jammer.MaxRangeOffsetM < 0.0 ||
            !double.IsFinite(jammer.MaxVelocityOffsetMps) || jammer.MaxVelocityOffsetMps < 0.0 ||
            !double.IsFinite(jammer.DumpDurationS) || jammer.DumpDurationS < 0.0)
        {
            throw new ArgumentOutOfRangeException(nameof(jammer), "Jammer parameters must be finite and non-negative.");
        }
    }

    public static void ValidateRcsProfile(in RcsProfile rcs)
    {
        if (!double.IsFinite(rcs.NoseRcsM2) || rcs.NoseRcsM2 <= 0.0 ||
            !double.IsFinite(rcs.BeamRcsM2) || rcs.BeamRcsM2 <= 0.0 ||
            !double.IsFinite(rcs.TailRcsM2) || rcs.TailRcsM2 <= 0.0)
        {
            throw new ArgumentOutOfRangeException(nameof(rcs), "RCS profile values must be finite and strictly positive.");
        }
    }

    public static void ValidateSensorMount(in SensorMountSpec mount)
    {
        if (string.IsNullOrEmpty(mount.AssetPath) || !Enum.IsDefined(mount.Kind))
        {
            throw new ArgumentException("Sensor mount requires a valid asset path and kind.", nameof(mount));
        }

        if (!double.IsFinite(mount.OffsetBodyM.X) || !double.IsFinite(mount.OffsetBodyM.Y) || !double.IsFinite(mount.OffsetBodyM.Z))
        {
            throw new ArgumentOutOfRangeException(nameof(mount), "Sensor mount offset must be finite.");
        }

        double q2 = (mount.MountToBody.X * mount.MountToBody.X) +
                    (mount.MountToBody.Y * mount.MountToBody.Y) +
                    (mount.MountToBody.Z * mount.MountToBody.Z) +
                    (mount.MountToBody.W * mount.MountToBody.W);
        if (!double.IsFinite(q2) || Math.Abs(q2 - 1.0) > 1e-6)
        {
            throw new ArgumentOutOfRangeException(nameof(mount), "Sensor mount orientation must be a unit quaternion.");
        }
    }

    public static void ValidateSensorMountList(SensorMountSpec[] mounts)
    {
        uint seenMask = 0;
        for (int i = 0; i < mounts.Length; i++)
        {
            ValidateSensorMount(in mounts[i]);
            uint bit = 1u << (int)mounts[i].Kind;
            if ((seenMask & bit) != 0)
            {
                throw new ArgumentException("Duplicate sensor mount kind on single entity.", nameof(mounts));
            }

            seenMask |= bit;
        }
    }
}
