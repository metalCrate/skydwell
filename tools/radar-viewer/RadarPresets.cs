using SimCore;
using SimCore.Contracts;

namespace RadarViewer;

internal sealed class RadarPreset
{
    public required string Id { get; init; }
    public required string Name { get; init; }
    public required string Eyebrow { get; init; }
    public required string SteeringLabel { get; init; }
    public required string TechniqueLabel { get; init; }
    public required string Description { get; init; }
    public required string LimbLabel { get; init; }
    public required bool IsEsa { get; init; }
    public required double SectorHalfAngleRad { get; init; }
    public required double MaxRangeM { get; init; }
    public required double SearchRateHz { get; init; }
    public required double TrackRateHz { get; init; }
    public required double BeamAfterglowS { get; init; }
    public required double ReturnAfterglowS { get; init; }
    public required bool TrackOnlyInsideFootprint { get; init; }
    // These are fields rather than auto-properties so the value-type SimCore
    // configuration structs can be passed by readonly reference to the kernels.
    public required ApertureConfig Aperture;
    public required WaveformConfig Waveform;
    public required RfReceiverSpec Receiver;
    public required TrackerConfig Tracker;
    public required FrontEndConfig FrontEnd;
    public required CcmConfig Ccm;
}

internal static class RadarPresets
{
    public const string AesaId = "aesa";
    public const string MechanicalId = "mechanical";
    private static readonly double[] SurveyAzDeg =
    [
        0.0, 14.0, -14.0, 26.0, -26.0, 38.0, -38.0, 50.0, -50.0,
    ];

    public static RadarPreset Get(string? mode)
    {
        string normalized = Normalize(mode);
        return normalized == MechanicalId ? CreateMechanical() : CreateAesa();
    }

    public static string Normalize(string? mode)
    {
        string id = (mode ?? AesaId).Trim().ToLowerInvariant();
        return id switch
        {
            AesaId or "esa" or "electronic" => AesaId,
            MechanicalId or "msa" or "mech" => MechanicalId,
            _ => throw new ArgumentException("Unknown viewer mode. Use 'aesa' or 'mechanical'.", nameof(mode)),
        };
    }

    public static double SurveyAzRad(int cursor)
    {
        int index = ((cursor % SurveyAzDeg.Length) + SurveyAzDeg.Length) % SurveyAzDeg.Length;
        return SurveyAzDeg[index] * Math.PI / 180.0;
    }

    /// <summary>
    /// AESA-style TWS preset. Aperture and waveform values start from the
    /// illustrative modern reference radar; dwell time and revisit cadence
    /// are tuned in the viewer so a 12-target fan fits the shared time budget.
    /// </summary>
    private static RadarPreset CreateAesa()
    {
        const RfEccmCapabilities eccm =
            RfEccmCapabilities.SidelobeBlanking |
            RfEccmCapabilities.SidelobeCancellation |
            RfEccmCapabilities.LeadingEdge |
            RfEccmCapabilities.RangeDopplerConsistency |
            RfEccmCapabilities.PhaseAnomaly |
            RfEccmCapabilities.FrequencyAgility |
            RfEccmCapabilities.LpiWaveform |
            RfEccmCapabilities.PriJitter |
            RfEccmCapabilities.HomeOnJam;

        var antenna = new RfAntennaPattern
        {
            MainlobeGainLin = 3000.0,
            HalfBeamwidthRad = 0.04,
            SidelobeGainLin = 0.5,
        };
        var aperture = new ApertureConfig
        {
            Steering = RfSteeringKind.Esa,
            AngleTracker = RfAngleTrackerKind.Monopulse,
            Antenna = antenna,
            AzimuthHalfWidthRad = Math.PI / 3.0,
            ElevationHalfWidthRad = Math.PI / 6.0,
            BarCount = 1,
            MechanicalSlewRateRadps = 2.0,
            DwellBudgetSPerSec = 0.9,
            TotalTrModules = 1200,
            NominalDwellS = 0.004,
            RamDwellS = 0.004,
            SearchRateHz = 15.0,
            TrackRateHz = 15.0,
            TerminalSttRateHz = 60.0,
        };
        var waveform = new WaveformConfig
        {
            Band = RfBand.X,
            WaveformKind = RfWaveformKind.LpiAgile,
            Coherence = RfCoherenceMode.CoherentPulseDoppler,
            PrfRegime = RfPrfRegime.Mprf,
            Polarization = RfPolarization.Horizontal,
            EccmFlags = eccm,
            CenterFrequencyHz = 10.0e9,
            BandwidthHz = 500.0e6,
            PrfHz = 15_000.0,
            PulseWidthS = 2.0e-6,
            HopSetSize = 32,
            PeakPowerW = 20_000.0,
            SystemLossLin = 1.5,
        };
        var receiver = new RfReceiverSpec
        {
            Role = RfReceiverRole.TwoWayRadar,
            Passband = RfBand.X,
            Coherence = RfCoherenceMode.CoherentPulseDoppler,
            AngleTracker = RfAngleTrackerKind.Monopulse,
            Steering = RfSteeringKind.Esa,
            Polarization = RfPolarization.Horizontal,
            EccmFlags = eccm,
            CenterFrequencyHz = 10.0e9,
            BandwidthHz = 500.0e6,
            NoiseFigureLin = 2.5,
            MinDetectableSignalW = 1.0e-18,
            SystemLossLin = 1.5,
            Antenna = antenna,
        };
        var tracker = new TrackerConfig
        {
            Kind = RadarTrackerKind.ImmKalman,
            InitM = 2,
            InitN = 16,
            CoastThresholdS = 2.0,
            DropThresholdS = 5.0,
            GateGamma = 500.0,
            DefaultAngleRangeM = 150_000.0,
            AccelDecayTauS = 1.5,
            MaxTracks = RadarDemoSim.MaxTracks,
            Imm = new ImmModelParams
            {
                CvProcessNoiseM2ps3 = 2.0,
                CaProcessNoiseM2ps5 = 100.0,
                TransitionCvToCv = 0.96,
                TransitionCaToCa = 0.92,
                InitialVelSigmaMps = 50.0,
                InitialAccelSigmaMps2 = 20.0,
            },
        };

        ValidateDefinition(aperture, waveform, receiver, tracker);
        return new RadarPreset
        {
            Id = AesaId,
            Name = "AESA · TWS",
            Eyebrow = "ELECTRONICALLY SCANNED ARRAY",
            SteeringLabel = "ELECTRONIC STEERING",
            TechniqueLabel = "TRACK-WHILE-SCAN",
            Description = "Shared T/R aperture. Target revisits and a search fence compete for dwell time and module allocation.",
            LimbLabel = "X-BAND / LPI AGILE",
            IsEsa = true,
            SectorHalfAngleRad = Math.PI / 3.0,
            MaxRangeM = 60_000.0,
            SearchRateHz = aperture.SearchRateHz,
            TrackRateHz = aperture.TrackRateHz,
            BeamAfterglowS = 0.78,
            ReturnAfterglowS = 0.40,
            TrackOnlyInsideFootprint = false,
            Aperture = aperture,
            Waveform = waveform,
            Receiver = receiver,
            Tracker = tracker,
            FrontEnd = FrontEndConfig.LegacyRadarDefault,
            Ccm = CcmConfig.LegacyRadarDefault,
        };
    }

    /// <summary>
    /// Mechanical MSA multi-target TWS preset. The aperture uses APG-66-style
    /// gain and a single azimuth bar; the half-beamwidth is slightly widened
    /// so the sampled raster tiles the sector without gaps. The multi-target
    /// alpha-beta pairing is a viewer scenario, not a claim about the early APG-66.
    /// </summary>
    private static RadarPreset CreateMechanical()
    {
        var antenna = new RfAntennaPattern
        {
            MainlobeGainLin = 2864.0,
            HalfBeamwidthRad = 0.0375,
            SidelobeGainLin = 9.06,
        };
        var aperture = new ApertureConfig
        {
            Steering = RfSteeringKind.Msa,
            AngleTracker = RfAngleTrackerKind.Monopulse,
            Antenna = antenna,
            AzimuthHalfWidthRad = Math.PI / 3.0,
            ElevationHalfWidthRad = Math.PI / 3.0,
            BarCount = 1,
            MechanicalSlewRateRadps = 1.0,
            DwellBudgetSPerSec = 1.0,
            TotalTrModules = 1,
            NominalDwellS = 0.005,
            RamDwellS = 0.004,
            SearchRateHz = 14.0,
            TrackRateHz = 15.0,
            TerminalSttRateHz = 40.0,
        };
        var waveform = new WaveformConfig
        {
            Band = RfBand.X,
            WaveformKind = RfWaveformKind.PulseDopplerMprf,
            Coherence = RfCoherenceMode.CoherentPulseDoppler,
            PrfRegime = RfPrfRegime.Mprf,
            Polarization = RfPolarization.Vertical,
            EccmFlags = RfEccmCapabilities.FrequencyAgility,
            CenterFrequencyHz = 9.8e9,
            BandwidthHz = 8.0e6,
            PrfHz = 12_500.0,
            PulseWidthS = 1.0e-6,
            HopSetSize = 4,
            PeakPowerW = 25_000.0,
            SystemLossLin = 2.5,
        };
        var receiver = new RfReceiverSpec
        {
            Role = RfReceiverRole.TwoWayRadar,
            Passband = RfBand.X,
            Coherence = RfCoherenceMode.CoherentPulseDoppler,
            AngleTracker = RfAngleTrackerKind.Monopulse,
            Steering = RfSteeringKind.Msa,
            Polarization = RfPolarization.Vertical,
            EccmFlags = RfEccmCapabilities.FrequencyAgility,
            CenterFrequencyHz = 9.8e9,
            BandwidthHz = 8.0e6,
            NoiseFigureLin = 3.16,
            MinDetectableSignalW = 1.0e-17,
            SystemLossLin = 1.5,
            Antenna = antenna,
        };
        var tracker = new TrackerConfig
        {
            Kind = RadarTrackerKind.AlphaBeta,
            AlphaGain = 0.55,
            BetaGain = 0.15,
            InitM = 1,
            InitN = 1,
            CoastThresholdS = 2.5,
            DropThresholdS = 5.0,
            GateGamma = 100.0,
            DefaultAngleRangeM = 120_000.0,
            AccelDecayTauS = 1.5,
            MaxTracks = RadarDemoSim.MaxTracks,
            Imm = new ImmModelParams
            {
                CvProcessNoiseM2ps3 = 2.0,
                CaProcessNoiseM2ps5 = 20.0,
                TransitionCvToCv = 0.96,
                TransitionCaToCa = 0.92,
                InitialVelSigmaMps = 40.0,
                InitialAccelSigmaMps2 = 20.0,
            },
        };

        ValidateDefinition(aperture, waveform, receiver, tracker);
        return new RadarPreset
        {
            Id = MechanicalId,
            Name = "MECHANICAL · MSA",
            Eyebrow = "GIMBALLED SINGLE-BAR RASTER",
            SteeringLabel = "MECHANICAL STEERING",
            TechniqueLabel = "TRACK-WHILE-SCAN",
            Description = "One beam sweeps the sector. Tracks coast between revisits and firm again on re-contact.",
            LimbLabel = "X-BAND / PULSE DOPPLER",
            IsEsa = false,
            SectorHalfAngleRad = Math.PI / 3.0,
            MaxRangeM = 60_000.0,
            SearchRateHz = aperture.SearchRateHz,
            TrackRateHz = aperture.TrackRateHz,
            BeamAfterglowS = 3.05,
            ReturnAfterglowS = 3.05,
            TrackOnlyInsideFootprint = true,
            Aperture = aperture,
            Waveform = waveform,
            Receiver = receiver,
            Tracker = tracker,
            FrontEnd = FrontEndConfig.LegacyRadarDefault,
            Ccm = CcmConfig.LegacyRadarDefault,
        };
    }

    private static void ValidateDefinition(
        in ApertureConfig aperture,
        in WaveformConfig waveform,
        in RfReceiverSpec receiver,
        in TrackerConfig tracker)
    {
        // Public RadarDefinition validation catches invalid preset edits at startup.
        _ = new RadarDefinition(in aperture, in waveform, in receiver, in tracker);
    }
}
