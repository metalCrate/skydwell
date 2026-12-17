using System;
using SimCore;
using SimCore.Contracts;

namespace SimCli;

/// <summary>Radar waveform family used by a Pk scenario.</summary>
public enum PkRadarKind
{
    /// <summary>Coherent X-band MPRF pulse-Doppler fire-control radar (range + Doppler + monopulse angles).</summary>
    CoherentMprf,

    /// <summary>Non-coherent pulse radar (range + angles only, no Doppler processing / MLC notch).</summary>
    NonCoherentPulse,
}

/// <summary>Countermeasure / jamming model layered onto a Pk scenario.</summary>
public enum PkEcmKind
{
    None,

    /// <summary>Chaff corridor dispensed by the target; in-cell RCS is derived from real ballistic cloud states.</summary>
    ChaffCorridor,

    /// <summary>On-board DRFM repeater driven by the target RWR/EW pod; range-gate pull-off.</summary>
    DrfmRgpo,

    /// <summary>On-board DRFM repeater driven by the target RWR/EW pod; velocity-gate pull-off.</summary>
    DrfmVgpo,

    /// <summary>Stand-off noise jammer on the radar's receive bus (fixed off-boresight emitter).</summary>
    StandOffNoise,
}

/// <summary>Fixed model constants shared by the scenario matrix, engagement loop and report.</summary>
public static class PkModel
{
    /// <summary>Update cadence between emitted STT dwells (seconds).</summary>
    public const double DwellPeriodS = 0.1;

    /// <summary>Number of STT updates (each emitting one 5 ms dwell) in the 2 s engagement.</summary>
    public const int DwellCount = 20;
    public const double EngagementEndS = DwellCount * DwellPeriodS;

    public const double RadarFrequencyHz = 10.0e9;
    public const double RadarBandwidthHz = 2.0e6;
    public const double RadarPeakPowerW = 100_000.0;
    public const double RadarAntennaGainLin = 2000.0;
    public const double RadarAntennaHalfBeamwidthRad = 0.05;
    public const double RadarSidelobeGainLin = 2.0;
    public const double RadarSystemLossLin = 1.5;
    public const double RadarNoiseFigureLin = 2.5;
    public const double RadarMinDetectableSignalW = 1e-14;
    public const double RadarPulseWidthS = 2.0e-6;
    public const double RadarPrfHz = 15_000.0;

    /// <summary>Emitted radar dwell duration per update (seconds), distinct from <see cref="DwellPeriodS"/>.</summary>
    public const double RadarDwellS = 0.005;

    public const double RadarAltitudeM = 5000.0;
    public const double TargetLookUpAltitudeM = 8000.0;
    public const double TargetLookDownAltitudeM = 3000.0;
    public const double TargetSpeedMps = 250.0;
    public const double TargetRangeM = 20_000.0;

    public const double LookDownClutterSigma0Lin = 0.005;
    public const double MlcNotchHalfWidthMps = 25.0;
    public const double FalseAlarmProbabilityPfa = 1e-6;
    public const int CfarReferenceCellsHalfN = 8;
    public const double GlintFactor = 0.2;
    public const double MonopulseSlopeKm = 1.5;

    public const byte TrackerInitM = 2;
    public const byte TrackerInitN = 3;
    public const double TrackerCoastThresholdS = 2.0;
    public const double TrackerDropThresholdS = 5.0;
    /// <summary>
    /// Very wide Mahalanobis validation gate: the legacy tracks in this matrix are meant to follow the strongest
    /// return (so an un-gated RGPO/VGPO return walks the designated track off); ECM rejection is done by the
    /// Stage-4 ECCM gates, not by track gating.
    /// </summary>
    public const double TrackerGateGamma = 1.0e9;
    public const double TrackerDefaultAngleRangeM = 30_000.0;
    public const double TrackerAccelDecayTauS = 1.5;
    public const double TrackerCvProcessNoiseM2ps3 = 2.0;
    public const double TrackerCaProcessNoiseM2ps5 = 400.0;
    public const double TrackerCvToCv = 0.96;
    public const double TrackerCaToCa = 0.92;
    public const double TrackerInitialVelSigmaMps = 30.0;
    public const double TrackerInitialAccelSigmaMps2 = 15.0;

    public const double CcmSlbGuardRatioLin = 4.0;
    public const double CcmSlcNullDepthLin = 0.01;
    public const double CcmLeadingEdgeRangeGateM = 50.0;
    public const double CcmRangeRateConsistencyTolMps = 20.0;
    public const double CcmConicalScanAmSensitivityRad = 0.1;
    public const double CcmCrossEyeAngleScaleRad = 0.05;
    public const double CcmCrossEyePhaseAnomalyTolRad = 0.3;

    /// <summary>Half-width of the radar range resolution cell used to decide chaff in-cell membership (m).</summary>
    public const double ChaffRangeCellHalfWidthM = 0.25 * RfMath.SpeedOfLightMps / RadarBandwidthHz;

    /// <summary>Half-width of the MPRF Doppler gate used to decide chaff in-cell membership (Hz).</summary>
    public const double ChaffDopplerCellHalfWidthHz = 1000.0;

    /// <summary>Default terminal fire-control accuracy required for a kill (position, metres).</summary>
    public const double DefaultLethalRadiusM = 100.0;

    /// <summary>Default terminal fire-control accuracy required for a kill (velocity, m/s).</summary>
    public const double DefaultMaxVelocityErrorMps = 60.0;

    /// <summary>Default wall-clock budget for the whole suite (milliseconds).</summary>
    public const double DefaultTimingBudgetMs = 30_000.0;

    /// <summary>Default base seed for the deterministic scenario/trial streams.</summary>
    public const ulong DefaultSeedBase = 0x504B5355495445UL; // "PKSUITE"

    /// <summary>SplitMix64 finalizer used to derive scenario/trial seeds from the run seed.</summary>
    public static ulong MixSeed(ulong value)
    {
        unchecked
        {
            value += 0x9E3779B97F4A7C15UL;
            value = (value ^ (value >> 30)) * 0xBF58476D1CE4E5B9UL;
            value = (value ^ (value >> 27)) * 0x94D049BB133111EBUL;
            return value ^ (value >> 31);
        }
    }

    /// <summary>Deterministic per-trial seed; warm-up trials use indices at or above <see cref="WarmupTrialIndexBase"/>.</summary>
    public const ulong WarmupTrialIndexBase = 0x4000_0000UL;

    public static ulong TrialSeed(ulong scenarioSeed, ulong trialIndex) =>
        MixSeed(scenarioSeed ^ unchecked(trialIndex * 0xD1B54A32D192ED03UL));
}

/// <summary>
/// One documented row of the Monte Carlo Pk matrix. Outcomes are never stored here; only the physical
/// geometry, radar/ECM configuration and the fixed seed that drive the real SimCore kernels.
/// </summary>
public sealed class PkScenario
{
    public string Id { get; init; } = string.Empty;
    public string Case { get; init; } = string.Empty;
    public string Description { get; init; } = string.Empty;
    public ulong Seed { get; init; }
    public PkRadarKind Radar { get; init; }
    public PkEcmKind Ecm { get; init; }
    public RfEccmCapabilities Eccm { get; init; }
    public Vec3d RadarPosM { get; init; }
    public Vec3d TargetStartM { get; init; }
    public Vec3d TargetVelMps { get; init; }
    public Quatd TargetBodyToWorld { get; init; }
    public double ClutterSigma0Lin { get; init; }
    public bool LookDown { get; init; }
}

/// <summary>The small, fixed Phase 3 Pk scenario matrix.</summary>
public static class PkScenarioMatrix
{
    private const double RadarX = 0.0;
    private const double RadarY = 0.0;
    private const double RadarZ = PkModel.RadarAltitudeM;

    // Stand-off jammer 80 km abeam of the radar: fixed off-boresight emitter on the radar receive bus.
    private const double SojX = 0.0;
    private const double SojY = 80_000.0;
    private const double SojZ = PkModel.RadarAltitudeM;

    // Body +X nose. Head-on target at +X pointing back at the radar (nose aspect, nose RCS).
    private static readonly Quatd NoseTowardRadar = new(0.0, 0.0, 1.0, 0.0);

    // Beaming target flying +Y with its nose along +Y: the radar sees the beam aspect.
    private static readonly Quatd NoseAlongPlusY = new(0.0, 0.0, Math.Sqrt(0.5), Math.Sqrt(0.5));

    private static readonly Vec3d HeadOnVelocity = new(-PkModel.TargetSpeedMps, 0.0, 0.0);
    private static readonly Vec3d BeamingVelocity = new(0.0, PkModel.TargetSpeedMps, 0.0);

    private static readonly Vec3d RadarAtAltitude = new(RadarX, RadarY, RadarZ);

    public static PkScenario[] Build(ulong seedBase = PkModel.DefaultSeedBase)
    {
        PkScenario[] rows =
        [
            Row("mprf-lookdown-headon", "baseline", "MPRF look-down, head-on nose aspect, no ECM (clutter + MLC active).",
                seedBase, 0, PkRadarKind.CoherentMprf, PkEcmKind.None, RfEccmCapabilities.None,
                PkModel.TargetLookDownAltitudeM, HeadOnVelocity, NoseTowardRadar, PkModel.LookDownClutterSigma0Lin, lookDown: true),
            Row("mprf-lookdown-beaming", "beaming", "MPRF look-down, target beaming (radial velocity ~0): ground-referenced MLC notch.",
                seedBase, 1, PkRadarKind.CoherentMprf, PkEcmKind.None, RfEccmCapabilities.None,
                PkModel.TargetLookDownAltitudeM, BeamingVelocity, NoseAlongPlusY, PkModel.LookDownClutterSigma0Lin, lookDown: true),
            Row("noncoh-lookup-baseline", "chaff", "Non-coherent pulse radar, look-up head-on, no chaff (control).",
                seedBase, 2, PkRadarKind.NonCoherentPulse, PkEcmKind.None, RfEccmCapabilities.None,
                PkModel.TargetLookUpAltitudeM, HeadOnVelocity, NoseTowardRadar, 0.0, lookDown: false),
            Row("chaff-noncoh-lookup", "chaff", "Non-coherent pulse radar, look-up head-on, chaff corridor in the range cell (no Doppler resolution).",
                seedBase, 3, PkRadarKind.NonCoherentPulse, PkEcmKind.ChaffCorridor, RfEccmCapabilities.None,
                PkModel.TargetLookUpAltitudeM, HeadOnVelocity, NoseTowardRadar, 0.0, lookDown: false),
            Row("mprf-lookup-headon-nochaff", "chaff", "MPRF, look-up head-on, no chaff (control).",
                seedBase, 4, PkRadarKind.CoherentMprf, PkEcmKind.None, RfEccmCapabilities.None,
                PkModel.TargetLookUpAltitudeM, HeadOnVelocity, NoseTowardRadar, 0.0, lookDown: false),
            Row("mprf-lookup-headon-chaff", "chaff", "MPRF, look-up head-on, chaff corridor: chaff decelerates out of the target Doppler cell.",
                seedBase, 5, PkRadarKind.CoherentMprf, PkEcmKind.ChaffCorridor, RfEccmCapabilities.None,
                PkModel.TargetLookUpAltitudeM, HeadOnVelocity, NoseTowardRadar, 0.0, lookDown: false),
            Row("mprf-lookup-beaming-nochaff", "chaff", "MPRF, look-up beaming (no MLC notch above the horizon), no chaff (control).",
                seedBase, 6, PkRadarKind.CoherentMprf, PkEcmKind.None, RfEccmCapabilities.None,
                PkModel.TargetLookUpAltitudeM, BeamingVelocity, NoseAlongPlusY, 0.0, lookDown: false),
            Row("mprf-lookup-beaming-chaff", "chaff", "MPRF, look-up beaming, chaff corridor: target and chaff share the range-Doppler cell.",
                seedBase, 7, PkRadarKind.CoherentMprf, PkEcmKind.ChaffCorridor, RfEccmCapabilities.None,
                PkModel.TargetLookUpAltitudeM, BeamingVelocity, NoseAlongPlusY, 0.0, lookDown: false),
            Row("rgpo-legacy", "rgpo", "DRFM RGPO walk-off driven by target RWR/EW pod; legacy radar has no ECCM gate.",
                seedBase, 8, PkRadarKind.CoherentMprf, PkEcmKind.DrfmRgpo, RfEccmCapabilities.None,
                PkModel.TargetLookUpAltitudeM, HeadOnVelocity, NoseTowardRadar, 0.0, lookDown: false),
            Row("rgpo-leading-edge", "rgpo", "Same RGPO walk-off; radar ECCM enables the LeadingEdge range gate.",
                seedBase, 9, PkRadarKind.CoherentMprf, PkEcmKind.DrfmRgpo, RfEccmCapabilities.LeadingEdge,
                PkModel.TargetLookUpAltitudeM, HeadOnVelocity, NoseTowardRadar, 0.0, lookDown: false),
            Row("vgpo-legacy", "vgpo", "DRFM VGPO walk-off driven by target RWR/EW pod; legacy radar has no ECCM gate.",
                seedBase, 10, PkRadarKind.CoherentMprf, PkEcmKind.DrfmVgpo, RfEccmCapabilities.None,
                PkModel.TargetLookUpAltitudeM, HeadOnVelocity, NoseTowardRadar, 0.0, lookDown: false),
            Row("vgpo-rdc", "vgpo", "Same VGPO walk-off; radar ECCM enables the RangeDopplerConsistency gate.",
                seedBase, 11, PkRadarKind.CoherentMprf, PkEcmKind.DrfmVgpo, RfEccmCapabilities.RangeDopplerConsistency,
                PkModel.TargetLookUpAltitudeM, HeadOnVelocity, NoseTowardRadar, 0.0, lookDown: false),
            Row("burnthrough-nojam-48km", "burn-through", "MPRF, look-up head-on at 48 km, no jammer (far-range control).",
                seedBase, 12, PkRadarKind.CoherentMprf, PkEcmKind.None, RfEccmCapabilities.None,
                PkModel.TargetLookUpAltitudeM, HeadOnVelocity, NoseTowardRadar, 0.0, lookDown: false, rangeM: 48_000.0),
            Row("burnthrough-soj-48km", "burn-through", "MPRF, look-up head-on at 48 km, stand-off noise jammer at 80 km abeam (sidelobe entry).",
                seedBase, 13, PkRadarKind.CoherentMprf, PkEcmKind.StandOffNoise, RfEccmCapabilities.None,
                PkModel.TargetLookUpAltitudeM, HeadOnVelocity, NoseTowardRadar, 0.0, lookDown: false, rangeM: 48_000.0),
            Row("burnthrough-soj-40km", "burn-through", "MPRF, look-up head-on at 40 km, stand-off noise jammer at 80 km abeam.",
                seedBase, 14, PkRadarKind.CoherentMprf, PkEcmKind.StandOffNoise, RfEccmCapabilities.None,
                PkModel.TargetLookUpAltitudeM, HeadOnVelocity, NoseTowardRadar, 0.0, lookDown: false, rangeM: 40_000.0),
            Row("burnthrough-soj-32km", "burn-through", "MPRF, look-up head-on at 32 km, stand-off noise jammer at 80 km abeam.",
                seedBase, 15, PkRadarKind.CoherentMprf, PkEcmKind.StandOffNoise, RfEccmCapabilities.None,
                PkModel.TargetLookUpAltitudeM, HeadOnVelocity, NoseTowardRadar, 0.0, lookDown: false, rangeM: 32_000.0),
            Row("burnthrough-soj-26km", "burn-through", "MPRF, look-up head-on at 26 km, stand-off noise jammer at 80 km abeam.",
                seedBase, 16, PkRadarKind.CoherentMprf, PkEcmKind.StandOffNoise, RfEccmCapabilities.None,
                PkModel.TargetLookUpAltitudeM, HeadOnVelocity, NoseTowardRadar, 0.0, lookDown: false, rangeM: 26_000.0),
            Row("burnthrough-soj-20km", "burn-through", "MPRF, look-up head-on at 20 km, stand-off noise jammer at 80 km abeam (inside burn-through).",
                seedBase, 17, PkRadarKind.CoherentMprf, PkEcmKind.StandOffNoise, RfEccmCapabilities.None,
                PkModel.TargetLookUpAltitudeM, HeadOnVelocity, NoseTowardRadar, 0.0, lookDown: false, rangeM: 20_000.0),
            Row("burnthrough-soj-14km", "burn-through", "MPRF, look-up head-on at 14 km, stand-off noise jammer at 80 km abeam (well inside burn-through).",
                seedBase, 18, PkRadarKind.CoherentMprf, PkEcmKind.StandOffNoise, RfEccmCapabilities.None,
                PkModel.TargetLookUpAltitudeM, HeadOnVelocity, NoseTowardRadar, 0.0, lookDown: false, rangeM: 14_000.0),
        ];
        return rows;
    }

    private static PkScenario Row(
        string id,
        string gateCase,
        string description,
        ulong seedBase,
        int seedIndex,
        PkRadarKind radar,
        PkEcmKind ecm,
        RfEccmCapabilities eccm,
        double targetAltitudeM,
        Vec3d targetVelocityMps,
        Quatd bodyToWorld,
        double clutterSigma0Lin,
        bool lookDown,
        double rangeM = PkModel.TargetRangeM) => new()
        {
            Id = id,
            Case = gateCase,
            Description = description,
            Seed = PkModel.MixSeed(seedBase + ((ulong)(seedIndex + 1) * 0x9E3779B97F4A7C15UL)),
            Radar = radar,
            Ecm = ecm,
            Eccm = eccm,
            RadarPosM = RadarAtAltitude,
            TargetStartM = new Vec3d(rangeM, 0.0, targetAltitudeM),
            TargetVelMps = targetVelocityMps,
            TargetBodyToWorld = bodyToWorld,
            ClutterSigma0Lin = clutterSigma0Lin,
            LookDown = lookDown,
        };
}

/// <summary>On-board EW pod parameters (shared by the RGPO and VGPO scenarios).</summary>
public static class PkEwPod
{
    public const double PeakPowerW = 500.0;
    public const double SystemLossLin = 1.2;
    public const double CaptureTimeS = 0.2;
    public const double DumpDurationS = 0.5;

    public static EwPodDefinition Create(PkEcmKind kind)
    {
        var receiver = new RfReceiverSpec
        {
            Role = RfReceiverRole.OneWayIntercept,
            Passband = RfBand.X,
            Coherence = RfCoherenceMode.NonCoherent,
            AngleTracker = RfAngleTrackerKind.Monopulse,
            Steering = RfSteeringKind.Esa,
            Polarization = RfPolarization.Horizontal,
            EccmFlags = RfEccmCapabilities.None,
            CenterFrequencyHz = PkModel.RadarFrequencyHz,
            BandwidthHz = 1.0e9,
            NoiseFigureLin = 3.0,
            MinDetectableSignalW = 1e-11,
            SystemLossLin = 1.2,
            Antenna = new RfAntennaPattern { MainlobeGainLin = 10.0, HalfBeamwidthRad = Math.PI, SidelobeGainLin = 2.0 },
        };
        var waveform = new WaveformConfig
        {
            Band = RfBand.X,
            WaveformKind = RfWaveformKind.DrfmRepeater,
            Coherence = RfCoherenceMode.CoherentPulseDoppler,
            PrfRegime = RfPrfRegime.Mprf,
            Polarization = RfPolarization.Horizontal,
            EccmFlags = RfEccmCapabilities.None,
            CenterFrequencyHz = PkModel.RadarFrequencyHz,
            BandwidthHz = 10.0e6,
            PrfHz = PkModel.RadarPrfHz,
            PulseWidthS = PkModel.RadarPulseWidthS,
            PeakPowerW = PeakPowerW,
            SystemLossLin = SystemLossLin,
            Deception = default,
        };
        EwJammerParams jammer = kind switch
        {
            PkEcmKind.DrfmRgpo => new EwJammerParams
            {
                CaptureTimeS = CaptureTimeS,
                RangeWalkOffRateMps = 200.0,
                VelocityWalkOffRateMps2 = 0.0,
                MaxRangeOffsetM = 1500.0,
                MaxVelocityOffsetMps = 0.0,
                DumpDurationS = DumpDurationS,
            },
            PkEcmKind.DrfmVgpo => new EwJammerParams
            {
                CaptureTimeS = CaptureTimeS,
                RangeWalkOffRateMps = 0.0,
                VelocityWalkOffRateMps2 = 250.0,
                MaxRangeOffsetM = 0.0,
                MaxVelocityOffsetMps = 1000.0,
                DumpDurationS = DumpDurationS,
            },
            _ => throw new ArgumentOutOfRangeException(nameof(kind), "Only DRFM RGPO/VGPO scenarios use an on-board EW pod."),
        };
        return new EwPodDefinition(in receiver, in waveform, in jammer);
    }
}

/// <summary>Stand-off noise jammer emission parameters (burn-through rows).</summary>
public static class PkSoj
{
    public const double PositionX = 0.0;
    public const double PositionY = 80_000.0;
    public const double PositionZ = PkModel.RadarAltitudeM;
    public const double PeakPowerW = 1000.0;
    public const double AntennaGainLin = 100.0;
    public const double AntennaHalfBeamwidthRad = 0.2;
    public const double SidelobeGainLin = 10.0;
    public const double SystemLossLin = 1.2;
    public const double BandwidthHz = 20.0e6;

    public static Vec3d PositionM => new(PositionX, PositionY, PositionZ);

    /// <summary>Builds the stand-off jammer emission through the real Stage-2 <see cref="WaveformEmitter"/>.</summary>
    public static RfEmission BuildEmission(Vec3d radarPosM, EntityHandle emitter)
    {
        var aperture = new ApertureConfig
        {
            Steering = RfSteeringKind.Esa,
            AngleTracker = RfAngleTrackerKind.Monopulse,
            Antenna = new RfAntennaPattern
            {
                MainlobeGainLin = AntennaGainLin,
                HalfBeamwidthRad = AntennaHalfBeamwidthRad,
                SidelobeGainLin = SidelobeGainLin,
            },
            AzimuthHalfWidthRad = 1.0,
            ElevationHalfWidthRad = 0.5,
            BarCount = 1,
            MechanicalSlewRateRadps = 1.0,
            DwellBudgetSPerSec = 1.0,
            TotalTrModules = 100,
            NominalDwellS = 0.01,
            RamDwellS = 0.01,
            SearchRateHz = 10.0,
            TrackRateHz = 10.0,
            TerminalSttRateHz = 10.0,
        };
        var waveform = new WaveformConfig
        {
            Band = RfBand.X,
            WaveformKind = RfWaveformKind.NoiseJammer,
            Coherence = RfCoherenceMode.NonCoherent,
            PrfRegime = RfPrfRegime.Mprf,
            Polarization = RfPolarization.Horizontal,
            EccmFlags = RfEccmCapabilities.None,
            CenterFrequencyHz = PkModel.RadarFrequencyHz,
            BandwidthHz = BandwidthHz,
            PrfHz = PkModel.RadarPrfHz,
            PulseWidthS = PkModel.RadarPulseWidthS,
            PeakPowerW = PeakPowerW,
            SystemLossLin = SystemLossLin,
            Deception = default,
        };
        Vec3d toRadar = new(radarPosM.X - PositionX, radarPosM.Y - PositionY, radarPosM.Z - PositionZ);
        var dwell = new ScheduledDwell
        {
            Target = default,
            Mode = RfRadarMode.Rws,
            BeamDirectionWorld = SimMath.SafeNormalize(toRadar),
            AzimuthLocalRad = 0.0,
            ElevationLocalRad = 0.0,
            DwellS = 0.01,
            AllocatedTrFraction = 1.0,
            EffectiveGainLin = AntennaGainLin,
        };
        WaveformEmitter.Emit(in aperture, in waveform, in dwell, emitter, PositionM, default, out RfEmission emission);
        return emission;
    }
}

/// <summary>Chaff corridor parameters: one real 3-DOF ballistic cloud per radar update, released mid-update.</summary>
public static class PkChaff
{
    public const double MassKg = 0.2;
    public const double CaliberM = 0.05;
    public const double BloomTimeS = 0.02;
    public const double BloomAreaMultiplier = 15.0;
    public const double BurnTimeS = 10.0;
    public const double PeakIntensity = 1.0;
    public const double PeakRcsM2 = 30.0;
    public const double DispersionRad = 0.0;
    public const double ReleaseAgeS = 0.5 * PkModel.DwellPeriodS;
    public const int ReleaseBloomSubsteps = 5;

    public static BallisticDefinition CreateDefinition()
    {
        ReadOnlySpan<OrdnanceDragPoint> cdCurve =
        [
            new OrdnanceDragPoint(0.0, 1.2),
            new OrdnanceDragPoint(2.0, 1.2),
        ];
        var decoy = new BallisticDecoyParameters(BloomTimeS, BloomAreaMultiplier, BurnTimeS, PeakIntensity);
        return new BallisticDefinition(BallisticKind.Chaff, MassKg, CaliberM, DispersionRad, cdCurve, decoy)
            .WithPeakRcsM2(PeakRcsM2);
    }

    public static IAtmosphereService CreateAtmosphere() => new AtmosphereService(0.0, ReadOnlySpan<WindKnot>.Empty);
}
