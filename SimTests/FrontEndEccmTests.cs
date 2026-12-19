using System;
using SimCore;
using SimCore.Contracts;
using Xunit;

namespace SimTests;

public sealed class FrontEndEccmTests
{
    private static RfReceiverSpec MakeRadarRx(
        RfCoherenceMode coherence = RfCoherenceMode.CoherentPulseDoppler,
        RfAngleTrackerKind tracker = RfAngleTrackerKind.Monopulse,
        RfEccmCapabilities eccm = RfEccmCapabilities.None) => new()
        {
            Role = RfReceiverRole.TwoWayRadar,
            Passband = RfBand.X,
            Coherence = coherence,
            AngleTracker = tracker,
            Steering = RfSteeringKind.Esa,
            Polarization = RfPolarization.Horizontal,
            EccmFlags = eccm,
            CenterFrequencyHz = 10.0e9,
            BandwidthHz = 2.0e6,
            NoiseFigureLin = 2.5,
            MinDetectableSignalW = 1e-14,
            SystemLossLin = 1.5,
            Antenna = new RfAntennaPattern { MainlobeGainLin = 2000.0, HalfBeamwidthRad = 0.05, SidelobeGainLin = 2.0 },
        };

    private static RfEmission MakeRadarTx(
        RfPrfRegime prfRegime = RfPrfRegime.Mprf,
        double prfHz = 15_000.0,
        double pulseWidthS = 2e-6,
        double peakPowerW = 100_000.0,
        double bwHz = 2.0e6) => new()
        {
            Emitter = EntityHandle.Create(1, 1),
            Band = RfBand.X,
            WaveformKind = prfRegime == RfPrfRegime.Lprf ? RfWaveformKind.PulseDopplerLprf
                : (prfRegime == RfPrfRegime.Hprf ? RfWaveformKind.PulseDopplerHprf : RfWaveformKind.PulseDopplerMprf),
            Coherence = RfCoherenceMode.CoherentPulseDoppler,
            PrfRegime = prfRegime,
            AngleTracker = RfAngleTrackerKind.Monopulse,
            Steering = RfSteeringKind.Esa,
            CenterFrequencyHz = 10.0e9,
            BandwidthHz = bwHz,
            PrfHz = prfHz,
            PulseWidthS = pulseWidthS,
            DwellS = 0.005,
            PeakPowerW = peakPowerW,
            SystemLossLin = 1.5,
            Antenna = new RfAntennaPattern { MainlobeGainLin = 2000.0, HalfBeamwidthRad = 0.05, SidelobeGainLin = 2.0 },
        };

    private static FrontEndConfig MakeFeConfig(double chaffRcs = 0.0) => new()
    {
        FalseAlarmProbabilityPfa = 1e-6,
        CfarReferenceCellsHalfN = 8,
        NonCoherentIntegrationsN = 1,
        MlcNotchHalfWidthMps = 25.0,
        BlindSpeedHalfWidthMps = 15.0,
        MonopulseSlopeKm = 1.5,
        GlintFactor = 0.20,
        LookDownClutterSigma0Lin = 0.02,
        ChaffInCellRcsM2 = chaffRcs,
    };

    private static RfTargetDescriptor MakeTarget(Vec3d pos, Vec3d vel, double lengthM = 15.0, byte swerling = 1) => new()
    {
        Target = EntityHandle.Create(2, 1),
        PositionM = pos,
        VelocityMps = vel,
        BodyToWorld = new Quatd(0, 0, 1, 0),
        Rcs = new RcsProfile { NoseRcsM2 = 5.0, BeamRcsM2 = 15.0, TailRcsM2 = 8.0 },
        PhysicalLengthM = lengthM,
        SwerlingCase = swerling,
        PropulsionKind = RfTargetPropulsionKind.Jet,
    };

    private static RfDetection EvaluateSingleTargetWithJammer(
        RfReceiverSpec rx,
        RfEmission tx,
        FrontEndConfig fe,
        RfTargetDescriptor target,
        ReadOnlySpan<RfEmission> jamBus,
        ReadOnlySpan<ChaffCloudDescriptor> chaff,
        ulong seed)
    {
        var rng = Xoroshiro128Plus.FromSeed(seed);
        Span<RfDetection> detections = stackalloc RfDetection[1];
        int count = FrontEndReceiver.EvaluateRadarTargets(
            [target], jamBus, in tx, in rx, in fe,
            new Vec3d(0, 0, 5000), default, new Vec3d(1, 0, 0), 0.0, RfRadarMode.Stt,
            chaff, ref rng, detections);
        Assert.Equal(1, count);
        return detections[0];
    }

    [Fact]
    public void SwerlingPdCurvesMatchAnalyticalEquationsAndMonotonicity()
    {
        double pfa = 1e-6;
        // Exact Swerling 1 (N=1): Pd = Pfa^(1 / (1 + SNR))
        double snr10 = 10.0;
        Assert.Equal(Math.Pow(pfa, 1.0 / 11.0), FrontEndReceiver.ComputeDetectionProbabilityPd(snr10, pfa, 1, 1), 9);

        // Exact Swerling 3 (N=1)
        double u = -Math.Log(pfa);
        double a = 2.0 + snr10;
        double expectedSw3 = (1.0 + (2.0 * snr10 * u) / (a * a)) * Math.Exp((-2.0 * u) / a);
        Assert.Equal(expectedSw3, FrontEndReceiver.ComputeDetectionProbabilityPd(snr10, pfa, 3, 1), 9);

        // Swerling 0, 2, 4 & N > 1 are monotonically increasing with SINR
        foreach (byte sw in new byte[] { 0, 2, 4 })
        {
            double pdLow = FrontEndReceiver.ComputeDetectionProbabilityPd(2.0, pfa, sw, 4);
            double pdHigh = FrontEndReceiver.ComputeDetectionProbabilityPd(20.0, pfa, sw, 4);
            Assert.True(pdHigh > pdLow);
        }
    }

    [Fact]
    public void ReceiverModelsBurnThroughClutterNotchEclipsingBlindSpeedCfarAndGlint()
    {
        RfReceiverSpec rx = MakeRadarRx(eccm: RfEccmCapabilities.NctrJetEngineModulation);
        RfEmission tx = MakeRadarTx();
        FrontEndConfig fe = MakeFeConfig();
        var rng = Xoroshiro128Plus.FromSeed(42);
        Span<RfDetection> det = stackalloc RfDetection[4];

        // 1. Burn-through & wideband noise scaling (jammer BW = 20 MHz vs radar BW = 2 MHz -> 1/10 spectral scaling, no Gp boost on noise)
        RfEmission[] jammer =
        [
            new RfEmission
            {
                Emitter = EntityHandle.Create(2, 1),
                Band = RfBand.X,
                WaveformKind = RfWaveformKind.NoiseJammer,
                PositionM = new Vec3d(40_000, 0, 5000),
                BeamDirection = new Vec3d(-1, 0, 0),
                CenterFrequencyHz = 10.0e9,
                BandwidthHz = 20.0e6,
                PeakPowerW = 500.0,
                SystemLossLin = 1.0,
                Antenna = new RfAntennaPattern { MainlobeGainLin = 4.0, HalfBeamwidthRad = Math.PI, SidelobeGainLin = 4.0 },
            },
        ];

        RfTargetDescriptor[] farTgt = [MakeTarget(new Vec3d(40_000, 0, 5000), new Vec3d(-250, 0, 0))];
        RfTargetDescriptor[] closeTgt = [MakeTarget(new Vec3d(5_000, 0, 5000), new Vec3d(-250, 0, 0))];
        int nFar = FrontEndReceiver.EvaluateRadarTargets(farTgt, jammer, in tx, in rx, in fe, new Vec3d(0, 0, 5000), new Vec3d(200, 0, 0), new Vec3d(1, 0, 0), 0.0, RfRadarMode.Stt, ref rng, det);
        double sinrFar = nFar > 0 ? det[0].SinrLin : 0.0;
        int nClose = FrontEndReceiver.EvaluateRadarTargets(closeTgt, jammer, in tx, in rx, in fe, new Vec3d(0, 0, 5000), new Vec3d(200, 0, 0), new Vec3d(1, 0, 0), 0.0, RfRadarMode.Stt, ref rng, det);
        Assert.Equal(1, nClose);
        Assert.True(det[0].SinrLin > sinrFar);

        // 2. Look-down MLC notch vs Look-up immunity (target moving perpendicular to LOS -> 0 ground radial velocity)
        RfTargetDescriptor[] beamLookDown = [MakeTarget(new Vec3d(20_000, 0, 1000), new Vec3d(0, 250, 0))];
        int nNotched = FrontEndReceiver.EvaluateRadarTargets(beamLookDown, [], in tx, in rx, in fe, new Vec3d(0, 0, 5000), new Vec3d(200, 0, 0), new Vec3d(1, 0, -0.2), 0.0, RfRadarMode.Tws, ref rng, det);
        Assert.Equal(0, nNotched);

        RfTargetDescriptor[] beamLookUp = [MakeTarget(new Vec3d(20_000, 0, 8000), new Vec3d(0, 250, 0)) with { BodyToWorld = new Quatd(0, 0, Math.Sqrt(0.5), Math.Sqrt(0.5)) }];
        int nLookUp = FrontEndReceiver.EvaluateRadarTargets(beamLookUp, [], in tx, in rx, in fe, new Vec3d(0, 0, 5000), new Vec3d(200, 0, 0), new Vec3d(1, 0, 0.15), 0.0, RfRadarMode.Tws, ref rng, det);
        Assert.Equal(1, nLookUp);
        Assert.Equal(NctrKind.None, det[0].Nctr); // beam aspect has |cos| < 0.7

        // 3. Non-coherent look-down clutter swamping vs Coherent look-down detection.
        // Boresight depression ~0.197 rad from 5 km gives a ground patch at ~25,495 m;
        // this low-altitude closing target at ~25,444 m lies inside one 75 m range cell
        // of that patch, so non-coherent clutter is actually injected (not a clear-sky miss).
        RfReceiverSpec nonCohRx = MakeRadarRx(coherence: RfCoherenceMode.NonCoherent);
        RfEmission nonCohTx = tx with { Coherence = RfCoherenceMode.NonCoherent, WaveformKind = RfWaveformKind.NonCoherentPulse };
        RfTargetDescriptor[] closingLookDown = [MakeTarget(new Vec3d(24_950, 0, 10), new Vec3d(-300, 0, 0)) with
        {
            Rcs = new RcsProfile { NoseRcsM2 = 100.0, BeamRcsM2 = 100.0, TailRcsM2 = 100.0 },
        }];
        int nNonCoh = FrontEndReceiver.EvaluateRadarTargets(closingLookDown, [], in nonCohTx, in nonCohRx, in fe, new Vec3d(0, 0, 5000), new Vec3d(200, 0, 0), new Vec3d(1, 0, -0.2), 0.0, RfRadarMode.Rws, ref rng, det);
        Assert.Equal(0, nNonCoh);
        // Control: the same target and seed without ground clutter is detected.
        FrontEndConfig clearFe = fe with { LookDownClutterSigma0Lin = 0.0 };
        var clearRng = Xoroshiro128Plus.FromSeed(42);
        int nNonCohClear = FrontEndReceiver.EvaluateRadarTargets(closingLookDown, [], in nonCohTx, in nonCohRx, in clearFe, new Vec3d(0, 0, 5000), new Vec3d(200, 0, 0), new Vec3d(1, 0, -0.2), 0.0, RfRadarMode.Rws, ref clearRng, det);
        Assert.Equal(1, nNonCohClear);
        int nCoh = FrontEndReceiver.EvaluateRadarTargets(closingLookDown, [], in tx, in rx, in fe, new Vec3d(0, 0, 5000), new Vec3d(200, 0, 0), new Vec3d(1, 0, -0.2), 0.0, RfRadarMode.Tws, ref rng, det);
        Assert.Equal(1, nCoh);
        Assert.Equal(NctrKind.JetEngineModulation, det[0].Nctr); // nose-on high SNR -> JEM NCTR!

        // 4. HPRF range eclipsing (PRF = 200 kHz -> PRI = 5 us, PW = 1.5 us -> R = 15,000 m => roundTrip = 100 us = 20.0 * PRI => eclipsed!)
        RfEmission hprfTx = MakeRadarTx(RfPrfRegime.Hprf, prfHz: 200_000.0, pulseWidthS: 1.5e-6);
        RfTargetDescriptor[] eclipsedTgt = [MakeTarget(new Vec3d(15_000, 0, 5000), new Vec3d(-300, 0, 0))];
        Assert.Equal(0, FrontEndReceiver.EvaluateRadarTargets(eclipsedTgt, [], in hprfTx, in rx, in fe, new Vec3d(0, 0, 5000), default, new Vec3d(1, 0, 0), 0.0, RfRadarMode.Vs, ref rng, det));

        // 5. LPRF blind speed (PRF = 2000 Hz, lambda = 0.03 m -> v_unamb = 30 m/s -> closing at 300 m/s is 10 * v_unamb => blind!)
        RfEmission lprfTx = MakeRadarTx(RfPrfRegime.Lprf, prfHz: 2000.0, pulseWidthS: 2e-6);
        RfTargetDescriptor[] blindTgt = [MakeTarget(new Vec3d(20_000, 0, 5000), new Vec3d(-300, 0, 0))];
        Assert.Equal(0, FrontEndReceiver.EvaluateRadarTargets(blindTgt, [], in lprfTx, in rx, in fe, new Vec3d(0, 0, 5000), default, new Vec3d(1, 0, 0), 0.0, RfRadarMode.Rws, ref rng, det));

        // 6. CA-CFAR chaff desensitization lowers SINR
        FrontEndConfig chaffFe = MakeFeConfig(chaffRcs: 100.0);
        int nChaff = FrontEndReceiver.EvaluateRadarTargets(closingLookDown, [], in tx, in rx, in chaffFe, new Vec3d(0, 0, 5000), new Vec3d(200, 0, 0), new Vec3d(1, 0, -0.2), 0.0, RfRadarMode.Tws, ref rng, det);
        Assert.True(nChaff == 0 || det[0].SinrLin < 100.0);

        // 7. Close-range glint increases AngleSigmaRad relative to long-range thermal-only
        RfTargetDescriptor[] glintClose = [MakeTarget(new Vec3d(500, 0, 5000), new Vec3d(-200, 0, 0), lengthM: 20.0)];
        Assert.Equal(1, FrontEndReceiver.EvaluateRadarTargets(glintClose, [], in tx, in rx, in fe, new Vec3d(0, 0, 5000), default, new Vec3d(1, 0, 0), 0.0, RfRadarMode.Stt, ref rng, det));
        Assert.True(det[0].AngleSigmaRad >= (0.20 * 20.0) / 500.0 - 1e-6);

        // 8. Same-cell chaff S/C is invariant across 10x processingGain (DwellS 0.002 vs 0.02)
        FrontEndConfig chaffInvFe = MakeFeConfig(chaffRcs: 5.0) with { LookDownClutterSigma0Lin = 0.0, BypassCfarThreshold = true };
        RfTargetDescriptor[] chaffTgt = [MakeTarget(new Vec3d(5_000, 0, 5000), new Vec3d(-250, 0, 0))];
        RfEmission txShort = tx with { DwellS = 0.002 };
        RfEmission txLong = tx with { DwellS = 0.02 };
        Assert.Equal(1, FrontEndReceiver.EvaluateRadarTargets(chaffTgt, [], in txShort, in rx, in chaffInvFe, new Vec3d(0, 0, 5000), default, new Vec3d(1, 0, 0), 0.0, RfRadarMode.Stt, ref rng, det));
        double sinrShort = det[0].SinrLin;
        Assert.Equal(1, FrontEndReceiver.EvaluateRadarTargets(chaffTgt, [], in txLong, in rx, in chaffInvFe, new Vec3d(0, 0, 5000), default, new Vec3d(1, 0, 0), 0.0, RfRadarMode.Stt, ref rng, det));
        double sinrLong = det[0].SinrLin;
        Assert.InRange(sinrLong / sinrShort, 0.99, 1.01);

        // 9. Ultra-close high-SNR targets enforce positive hardware/quantization measurement noise floors
        RfEmission ultraTx = tx with { PeakPowerW = 10_000_000.0 };
        RfTargetDescriptor[] ultraClose = [MakeTarget(new Vec3d(100, 0, 5000), new Vec3d(-200, 0, 0), lengthM: 0.01)];
        Assert.Equal(1, FrontEndReceiver.EvaluateRadarTargets(ultraClose, [], in ultraTx, in rx, in fe, new Vec3d(0, 0, 5000), default, new Vec3d(1, 0, 0), 0.0, RfRadarMode.Stt, ref rng, det));
        Assert.True(det[0].RangeSigmaM >= FrontEndReceiver.MinRangeSigmaM);
        Assert.True(det[0].AngleSigmaRad >= FrontEndReceiver.MinAngleSigmaRad);
        Assert.True(det[0].DopplerSigmaHz >= FrontEndReceiver.MinDopplerSigmaHz);
    }

    [Fact]
    public void NonCoherentLprfRadarIsNotSubjectToCoherentBlindSpeedCancellation()
    {
        FrontEndConfig fe = MakeFeConfig() with { LookDownClutterSigma0Lin = 0.0, BypassCfarThreshold = true };
        RfTargetDescriptor[] beamingTarget = [MakeTarget(new Vec3d(10_000, 0, 5000), new Vec3d(-300, 0, 0))];
        Span<RfDetection> detections = stackalloc RfDetection[2];

        // PRF 2 kHz at 10 GHz gives v_unamb ~= 30 m/s; 300 m/s closing is a blind-speed multiple.
        // A non-coherent LPRF radar has no coherent MTI filter, so the target must remain detectable.
        RfReceiverSpec nonCoherentRx = MakeRadarRx(coherence: RfCoherenceMode.NonCoherent);
        RfEmission nonCoherentTx = MakeRadarTx(RfPrfRegime.Lprf, prfHz: 2000.0, pulseWidthS: 2e-6) with
        {
            Coherence = RfCoherenceMode.NonCoherent,
            WaveformKind = RfWaveformKind.NonCoherentPulse,
        };
        var rng = Xoroshiro128Plus.FromSeed(41);
        int nonCoherentCount = FrontEndReceiver.EvaluateRadarTargets(
            beamingTarget, [], in nonCoherentTx, in nonCoherentRx, in fe,
            new Vec3d(0, 0, 5000), default, new Vec3d(1, 0, 0), 0.0, RfRadarMode.Rws, ref rng, detections);
        Assert.Equal(1, nonCoherentCount);

        // The same geometry with coherent pulse-Doppler processing must still hit the blind-speed notch.
        RfEmission coherentTx = MakeRadarTx(RfPrfRegime.Lprf, prfHz: 2000.0, pulseWidthS: 2e-6);
        RfReceiverSpec coherentRx = MakeRadarRx();
        int coherentCount = FrontEndReceiver.EvaluateRadarTargets(
            beamingTarget, [], in coherentTx, in coherentRx, in fe,
            new Vec3d(0, 0, 5000), default, new Vec3d(1, 0, 0), 0.0, RfRadarMode.Rws, ref rng, detections);
        Assert.Equal(0, coherentCount);
    }

    [Fact]
    public void CoherentCwProcessingGainUsesDwellTimeBandwidthProduct()
    {
        var cwWaveform = new WaveformConfig
        {
            Band = RfBand.X,
            WaveformKind = RfWaveformKind.ContinuousWave,
            Coherence = RfCoherenceMode.CoherentPulseDoppler,
            PrfRegime = RfPrfRegime.Cw,
            Polarization = RfPolarization.Horizontal,
            CenterFrequencyHz = 10.0e9,
            BandwidthHz = 2.0e6,
            PrfHz = 0.0,
            PulseWidthS = 2e-6,
            PeakPowerW = 100_000.0,
            SystemLossLin = 1.5,
        };
        Assert.Equal(2.0e6 * 0.005, WaveformEmitter.ComputeProcessingGainLin(in cwWaveform, 0.005), 6);
        Assert.Equal(2.0e6 * 0.02, WaveformEmitter.ComputeProcessingGainLin(in cwWaveform, 0.02), 6);
        var nonCoherentCw = cwWaveform with { Coherence = RfCoherenceMode.NonCoherent };
        Assert.Equal(1.0, WaveformEmitter.ComputeProcessingGainLin(in nonCoherentCw, 0.005), 9);

        // The receiver's coherent CW path must use the same dwell-time gain: 4x dwell gives 4x SNR.
        FrontEndConfig fe = MakeFeConfig() with { LookDownClutterSigma0Lin = 0.0, BypassCfarThreshold = true };
        RfReceiverSpec rx = MakeRadarRx();
        RfEmission shortTx = MakeRadarTx() with
        {
            WaveformKind = RfWaveformKind.ContinuousWave,
            PrfRegime = RfPrfRegime.Cw,
            PrfHz = 0.0,
            DwellS = 0.005,
        };
        RfEmission longTx = shortTx with { DwellS = 0.02 };
        RfTargetDescriptor[] target = [MakeTarget(new Vec3d(10_000, 0, 5000), new Vec3d(-250, 0, 0))];
        Span<RfDetection> detections = stackalloc RfDetection[2];
        var rng = Xoroshiro128Plus.FromSeed(43);
        Assert.Equal(1, FrontEndReceiver.EvaluateRadarTargets(
            target, [], in shortTx, in rx, in fe,
            new Vec3d(0, 0, 5000), default, new Vec3d(1, 0, 0), 0.0, RfRadarMode.Stt, ref rng, detections));
        double shortSnr = detections[0].SnrLin;
        Assert.Equal(1, FrontEndReceiver.EvaluateRadarTargets(
            target, [], in longTx, in rx, in fe,
            new Vec3d(0, 0, 5000), default, new Vec3d(1, 0, 0), 0.0, RfRadarMode.Stt, ref rng, detections));
        double longSnr = detections[0].SnrLin;
        Assert.Equal(4.0, longSnr / shortSnr, 6);
    }

    [Fact]
    public void EccmGatesHandleSlbSlcRgpoVgpoConicalScanMonopulseCrossEyeHojAndLpiRwr()
    {
        var ccmCfg = new CcmConfig
        {
            SlbGuardRatioLin = 1.0,
            SlcNullDepthLin = 0.01,
            LeadingEdgeRangeGateM = 150.0,
            RangeRateConsistencyTolMps = 40.0,
            ConicalScanAmSensitivityRad = 0.15,
            CrossEyeAngleScaleRad = 0.10,
            CrossEyePhaseAnomalyTolRad = 0.35,
        };

        var baseDet = new RfDetection
        {
            Source = EntityHandle.Create(1, 1),
            Target = EntityHandle.Create(2, 1),
            Kind = RfMeasurementKind.Full3D,
            Mask = MeasurementMask.Range | MeasurementMask.Azimuth | MeasurementMask.Elevation | MeasurementMask.Doppler,
            Band = RfBand.X,
            Mode = RfRadarMode.Stt,
            PrfHz = 15_000.0,
            RangeM = 20_000.0,
            DopplerHz = 20_000.0, // -300 m/s at 0.03 m
            SinrLin = 50.0,
            SnrLin = 50.0,
            HasDeception = true,
            LeadingEdgeOffsetM = 500.0,
            VelocityGateOffsetMps = 120.0,
            ConicalScanAmDepth = 0.8,
            CrossEyeGainRatio = 0.9,
            MonopulseQuadratureAnomalyRad = 0.0,
            Deception = new RfDeceptionParams
            {
                RangeOffsetM = 500.0,
                DopplerOffsetMps = 120.0,
                AmModDepth = 0.8,
                CrossEyeGainRatio = 0.9,
                CrossEyePhaseRad = Math.PI,
            },
        };

        Span<RfDetection> dets = [baseDet];
        Span<CcmOutcome> outcomes = stackalloc CcmOutcome[1];

        // 1. SLB blanks pulsed sidelobe when auxGuardPowerRatio > 1.0
        RfReceiverSpec slbRx = MakeRadarRx(eccm: RfEccmCapabilities.SidelobeBlanking);
        CounterCountermeasureGate.Evaluate(dets, in slbRx, in ccmCfg, -300.0, auxGuardPowerRatioLin: 2.0, outcomes);
        Assert.False(outcomes[0].Accepted);
        Assert.Equal(ReasonCode.SpectralRatioMismatch, outcomes[0].RejectionReason);

        // 2. RGPO leading-edge rejects RangeOffsetM = 500 > 150
        RfReceiverSpec leRx = MakeRadarRx(eccm: RfEccmCapabilities.LeadingEdge);
        CounterCountermeasureGate.Evaluate(dets, in leRx, in ccmCfg, -300.0, auxGuardPowerRatioLin: 0.0, outcomes);
        Assert.False(outcomes[0].Accepted);
        Assert.Equal(ReasonCode.KinematicGateMismatch, outcomes[0].RejectionReason);

        // 3. VGPO range-rate consistency rejects DopplerOffsetMps = 120
        RfDetection[] vgpoDet = [baseDet with { LeadingEdgeOffsetM = 0.0 }];
        RfReceiverSpec rdRx = MakeRadarRx(eccm: RfEccmCapabilities.RangeDopplerConsistency);
        CounterCountermeasureGate.Evaluate(vgpoDet, in rdRx, in ccmCfg, -300.0, auxGuardPowerRatioLin: 0.0, outcomes);
        Assert.False(outcomes[0].Accepted);
        Assert.Equal(ReasonCode.KinematicGateMismatch, outcomes[0].RejectionReason);

        // 4. ConicalScan suffers AM bias; Monopulse is immune to AM; CrossEye biases Monopulse unless PhaseAnomaly rejects
        RfDetection[] amDet = [baseDet with { LeadingEdgeOffsetM = 0.0, VelocityGateOffsetMps = 0.0, ConicalScanAmDepth = 0.8, CrossEyeGainRatio = 0.0, MonopulseQuadratureAnomalyRad = 0.0 }];
        RfReceiverSpec conScanRx = MakeRadarRx(tracker: RfAngleTrackerKind.ConicalScan);
        CounterCountermeasureGate.Evaluate(amDet, in conScanRx, in ccmCfg, -300.0, 0.0, outcomes);
        Assert.True(outcomes[0].Accepted);
        Assert.True(outcomes[0].InducedAngleBiasRad > 0.1);

        RfReceiverSpec monoRx = MakeRadarRx(tracker: RfAngleTrackerKind.Monopulse);
        CounterCountermeasureGate.Evaluate(amDet, in monoRx, in ccmCfg, -300.0, 0.0, outcomes);
        Assert.Equal(0.0, outcomes[0].InducedAngleBiasRad, 9);

        RfDetection[] ceDet = [baseDet with { LeadingEdgeOffsetM = 0.0, VelocityGateOffsetMps = 0.0, ConicalScanAmDepth = 0.0, CrossEyeGainRatio = 0.9, MonopulseQuadratureAnomalyRad = 0.0 }];
        CounterCountermeasureGate.Evaluate(ceDet, in monoRx, in ccmCfg, -300.0, 0.0, outcomes);
        Assert.True(outcomes[0].Accepted);
        Assert.True(Math.Abs(outcomes[0].InducedAngleBiasRad) > 0.01);

        RfReceiverSpec phaseRx = MakeRadarRx(tracker: RfAngleTrackerKind.Monopulse, eccm: RfEccmCapabilities.PhaseAnomaly);
        CounterCountermeasureGate.Evaluate(ceDet, in phaseRx, in ccmCfg, -300.0, 0.0, outcomes);
        Assert.False(outcomes[0].Accepted);

        // 5. SLC improves SINR & HOJ emits AngleOnlyStrobe when jamming denies range/Doppler
        RfDetection[] jamDet =
        [
            baseDet with
            {
                HasDeception = false,
                Deception = default,
                LeadingEdgeOffsetM = 0.0,
                VelocityGateOffsetMps = 0.0,
                ConicalScanAmDepth = 0.0,
                CrossEyeGainRatio = 0.0,
                MonopulseQuadratureAnomalyRad = 0.0,
                SinrLin = 0.2,
                JsRatioLin = 10.0,
            },
        ];
        RfReceiverSpec hojRx = MakeRadarRx(eccm: RfEccmCapabilities.HomeOnJam);
        CounterCountermeasureGate.Evaluate(jamDet, in hojRx, in ccmCfg, -300.0, 0.0, outcomes);
        Assert.True(outcomes[0].Accepted);
        Assert.True(outcomes[0].HojFallback);
        Assert.Equal(RfMeasurementKind.AngleOnlyStrobe, outcomes[0].Detection.Kind);

        // 6. LPI RWR penalty: LpiAgile is diluted below MDS at 50 km while standard MPRF is intercepted
        RfReceiverSpec rwrRx = MakeRadarRx() with
        {
            Role = RfReceiverRole.OneWayIntercept,
            MinDetectableSignalW = 1e-11,
            Antenna = new RfAntennaPattern { MainlobeGainLin = 2.0, HalfBeamwidthRad = Math.PI, SidelobeGainLin = 2.0 },
        };
        RfEmission stdEm = MakeRadarTx(peakPowerW: 1000.0) with { PositionM = new Vec3d(50_000, 0, 5000), BeamDirection = new Vec3d(-1, 0, 0) };
        RfEmission lpiEm = stdEm with
        {
            WaveformKind = RfWaveformKind.LpiAgile,
            HopSetSize = 64,
            BandwidthHz = 50e6,
            DwellS = 0.01,
            EccmFlags = RfEccmCapabilities.LpiWaveform,
        };
        var rng = Xoroshiro128Plus.FromSeed(7);
        FrontEndConfig fe = MakeFeConfig();
        Span<RfDetection> rwrDets = stackalloc RfDetection[2];
        Assert.Equal(1, FrontEndReceiver.EvaluateRwrEsm([stdEm], in rwrRx, in fe, new Vec3d(0, 0, 5000), ref rng, rwrDets));
        Assert.Equal(RfMeasurementKind.AngleOnlyStrobe, rwrDets[0].Kind);
        Assert.Equal(0, FrontEndReceiver.EvaluateRwrEsm([lpiEm], in rwrRx, in fe, new Vec3d(0, 0, 5000), ref rng, rwrDets));
    }

    [Fact]
    public void SidelobeCancellationNullsOnlyTheSidelobeJammingComponent()
    {
        var cfg = new CcmConfig
        {
            SlbGuardRatioLin = 1.0,
            SlcNullDepthLin = 0.01,
            LeadingEdgeRangeGateM = 150.0,
            RangeRateConsistencyTolMps = 40.0,
            ConicalScanAmSensitivityRad = 0.15,
            CrossEyeAngleScaleRad = 0.10,
            CrossEyePhaseAnomalyTolRad = 0.35,
        };
        RfReceiverSpec slcRx = MakeRadarRx(eccm: RfEccmCapabilities.SidelobeCancellation);
        RfDetection baseDet = new()
        {
            Source = EntityHandle.Create(1, 1),
            Target = EntityHandle.Create(2, 1),
            Kind = RfMeasurementKind.Full3D,
            Mask = MeasurementMask.Range | MeasurementMask.Azimuth | MeasurementMask.Elevation | MeasurementMask.Doppler,
            Band = RfBand.X,
            Mode = RfRadarMode.Stt,
            RangeM = 20_000.0,
            DopplerHz = -2_000.0,
            RangeSigmaM = 5.0,
            AngleSigmaRad = 0.002,
            DopplerSigmaHz = 50.0,
            SinrLin = 5.0,
            SnrLin = 20.0,
            JsRatioLin = 0.0,
        };
        Span<CcmOutcome> outcomes = stackalloc CcmOutcome[1];

        // Mainlobe self-screening jamming cannot be nulled by sidelobe cancellation.
        RfDetection mainlobeOnly = baseDet with { JsRatioLin = 10.0, MainlobeJsRatioLin = 10.0, SidelobeJsRatioLin = 0.0 };
        CounterCountermeasureGate.Evaluate([mainlobeOnly], in slcRx, in cfg, -300.0, 0.0, outcomes);
        Assert.True(outcomes[0].Accepted);
        Assert.Equal(10.0, outcomes[0].Detection.JsRatioLin, 9);
        Assert.Equal(10.0, outcomes[0].Detection.MainlobeJsRatioLin, 9);
        Assert.Equal(0.0, outcomes[0].Detection.SidelobeJsRatioLin, 9);
        Assert.Equal(5.0, outcomes[0].Detection.SinrLin, 9);

        // Sidelobe-only jamming is nulled by SlcNullDepthLin and improves SINR.
        RfDetection sidelobeOnly = baseDet with { JsRatioLin = 10.0, MainlobeJsRatioLin = 0.0, SidelobeJsRatioLin = 10.0 };
        CounterCountermeasureGate.Evaluate([sidelobeOnly], in slcRx, in cfg, -300.0, 0.0, outcomes);
        Assert.True(outcomes[0].Accepted);
        Assert.Equal(0.1, outcomes[0].Detection.JsRatioLin, 9);
        Assert.Equal(0.0, outcomes[0].Detection.MainlobeJsRatioLin, 9);
        Assert.Equal(0.1, outcomes[0].Detection.SidelobeJsRatioLin, 9);
        Assert.Equal(50.0, outcomes[0].Detection.SinrLin, 9);

        // Mixed jamming: only the sidelobe half is nulled, and the mainlobe half remains in JS/SINR.
        RfDetection mixed = baseDet with { JsRatioLin = 20.0, MainlobeJsRatioLin = 10.0, SidelobeJsRatioLin = 10.0 };
        CounterCountermeasureGate.Evaluate([mixed], in slcRx, in cfg, -300.0, 0.0, outcomes);
        Assert.True(outcomes[0].Accepted);
        Assert.Equal(10.1, outcomes[0].Detection.JsRatioLin, 9);
        Assert.Equal(10.0, outcomes[0].Detection.MainlobeJsRatioLin, 9);
        Assert.Equal(0.1, outcomes[0].Detection.SidelobeJsRatioLin, 9);
        Assert.Equal(5.0 * 21.0 / 11.1, outcomes[0].Detection.SinrLin, 9);

        // Legacy/manual detections without the split keep the historical sidelobe interpretation.
        RfDetection legacy = baseDet with { JsRatioLin = 10.0 };
        CounterCountermeasureGate.Evaluate([legacy], in slcRx, in cfg, -300.0, 0.0, outcomes);
        Assert.True(outcomes[0].Accepted);
        Assert.Equal(0.1, outcomes[0].Detection.JsRatioLin, 9);
        Assert.Equal(0.0, outcomes[0].Detection.MainlobeJsRatioLin, 9);
        Assert.Equal(0.1, outcomes[0].Detection.SidelobeJsRatioLin, 9);
        Assert.Equal(50.0, outcomes[0].Detection.SinrLin, 9);

        // Invalid jammer split components are rejected before any outcome is written.
        Assert.Throws<ArgumentOutOfRangeException>(() =>
            CounterCountermeasureGate.Evaluate([baseDet with { MainlobeJsRatioLin = -1.0 }], in slcRx, in cfg, -300.0, 0.0, new CcmOutcome[1]));
        Assert.Throws<ArgumentOutOfRangeException>(() =>
            CounterCountermeasureGate.Evaluate([baseDet with { SidelobeJsRatioLin = double.NaN }], in slcRx, in cfg, -300.0, 0.0, new CcmOutcome[1]));
    }

    [Fact]
    public void FrontEndJammerPatternSpectralOverlapAndChaffPathReduceNoise()
    {
        RfReceiverSpec rx = MakeRadarRx();
        RfEmission tx = MakeRadarTx();
        FrontEndConfig fe = MakeFeConfig() with { LookDownClutterSigma0Lin = 0.0, BypassCfarThreshold = true };
        // Target is 200 m off the radar boresight so the jammer-to-radar ray along +X is
        // geometrically separate from the target path for the chaff-screen check.
        RfTargetDescriptor target = MakeTarget(new Vec3d(30_000, 200, 5000), new Vec3d(-250, 0, 0));
        RfEmission jammer = new()
        {
            Emitter = EntityHandle.Create(60, 1),
            Band = RfBand.X,
            WaveformKind = RfWaveformKind.NoiseJammer,
            Coherence = RfCoherenceMode.NonCoherent,
            PositionM = new Vec3d(30_000, 0, 5000),
            BeamDirection = new Vec3d(-1, 0, 0),
            CenterFrequencyHz = 10.0e9,
            BandwidthHz = 20.0e6,
            PeakPowerW = 1000.0,
            SystemLossLin = 1.2,
            Antenna = new RfAntennaPattern { MainlobeGainLin = 100.0, HalfBeamwidthRad = 0.2, SidelobeGainLin = 10.0 },
        };

        RfDetection aimed = EvaluateSingleTargetWithJammer(rx, tx, fe, target, [jammer], ReadOnlySpan<ChaffCloudDescriptor>.Empty, 1);
        double jsAimed = aimed.JsRatioLin;
        Assert.True(jsAimed > 0.0);

        // Beam pointed 90 degrees away from the victim: jammer sidelobe 10 vs mainlobe 100 -> 0.1x noise.
        RfEmission misaimed = jammer with { BeamDirection = new Vec3d(0, 1, 0) };
        RfDetection offAxis = EvaluateSingleTargetWithJammer(rx, tx, fe, target, [misaimed], ReadOnlySpan<ChaffCloudDescriptor>.Empty, 2);
        Assert.True(Math.Abs((offAxis.JsRatioLin / jsAimed) - 0.1) < 1e-9,
            $"Misaimed jammer should contribute its sidelobe ratio 0.1 (got {offAxis.JsRatioLin / jsAimed:E3}).");

        // Missing/invalid beam aiming cannot claim mainlobe gain; it uses the sidelobe floor.
        RfEmission noBeam = jammer with { BeamDirection = default };
        RfDetection unaimed = EvaluateSingleTargetWithJammer(rx, tx, fe, target, [noBeam], ReadOnlySpan<ChaffCloudDescriptor>.Empty, 3);
        Assert.True(Math.Abs((unaimed.JsRatioLin / jsAimed) - 0.1) < 1e-9);

        // Only the 0.5 MHz band-edge overlap of a 20 MHz jammer enters the 2 MHz receiver:
        // fraction 0.025 instead of the old binary-overlap full 2/20 = 0.1 -> 0.25x noise.
        RfEmission edge = jammer with { CenterFrequencyHz = 9.9895e9 };
        RfDetection spectralEdge = EvaluateSingleTargetWithJammer(rx, tx, fe, target, [edge], ReadOnlySpan<ChaffCloudDescriptor>.Empty, 4);
        double edgeRatio = spectralEdge.JsRatioLin / jsAimed;
        Assert.InRange(edgeRatio, 0.24, 0.26);

        // A 10 m-radius cloud with extinction 0.025/m on the jammer ray gives optical depth 0.5
        // (single-way transmission exp(-0.5)); the target rays miss it by >90 m.
        ChaffCloudDescriptor screen = new()
        {
            Cloud = EntityHandle.Create(70, 1),
            PositionM = new Vec3d(15_000, 0, 5000),
            RadiusM = 10.0,
            EffectiveRcsM2 = 0.0,
            ExtinctionCoeffPerM = 0.025,
            DesignFrequencyHz = 10.0e9,
            ResonanceHalfWidthHz = 2.0e9,
        };
        RfDetection screened = EvaluateSingleTargetWithJammer(rx, tx, fe, target, [jammer], [screen], 5);
        double chaffRatio = screened.JsRatioLin / jsAimed;
        Assert.True(Math.Abs(chaffRatio - Math.Exp(-0.5)) < 1e-6,
            $"Jammer link through chaff should be attenuated by exp(-0.5) (got {chaffRatio:E6}).");

        // A malformed chaff descriptor is rejected by the public chaff-aware overload up front,
        // even when the bus has no qualifying noise jammer that would consume the cloud.
        Span<RfDetection> invalidDets = stackalloc RfDetection[1];
        var invalidRng = Xoroshiro128Plus.FromSeed(6);
        ChaffCloudDescriptor invalidScreen = screen with { RadiusM = -1.0 };
        bool threwOnInvalidCloud = false;
        try
        {
            FrontEndReceiver.EvaluateRadarTargets(
                [target], ReadOnlySpan<RfEmission>.Empty, in tx, in rx, in fe,
                new Vec3d(0, 0, 5000), default, new Vec3d(1, 0, 0), 0.0, RfRadarMode.Stt,
                [invalidScreen], ref invalidRng, invalidDets);
        }
        catch (ArgumentOutOfRangeException)
        {
            threwOnInvalidCloud = true;
        }

        Assert.True(threwOnInvalidCloud, "Public chaff-aware overload must validate chaff descriptors even with an empty jammer bus.");
    }

    [Fact]
    public void OffBoresightJammerJustOutsideHalfBeamReceivesTaperedGainAndSurvives()
    {
        RfReceiverSpec rx = MakeRadarRx();
        RfEmission tx = MakeRadarTx();
        FrontEndConfig fe = MakeFeConfig() with { LookDownClutterSigma0Lin = 0.0, BypassCfarThreshold = true };
        RfTargetDescriptor target = MakeTarget(new Vec3d(30_000, 200, 5000), new Vec3d(-250, 0, 0));
        RfEmission aimed = new()
        {
            Emitter = EntityHandle.Create(60, 1),
            Band = RfBand.X,
            WaveformKind = RfWaveformKind.NoiseJammer,
            Coherence = RfCoherenceMode.NonCoherent,
            PositionM = new Vec3d(30_000, 0, 5000),
            BeamDirection = new Vec3d(-1, 0, 0),
            CenterFrequencyHz = 10.0e9,
            BandwidthHz = 20.0e6,
            PeakPowerW = 1000.0,
            SystemLossLin = 1.2,
            Antenna = new RfAntennaPattern { MainlobeGainLin = 100.0, HalfBeamwidthRad = 0.2, SidelobeGainLin = 10.0 },
        };
        RfDetection onAxis = EvaluateSingleTargetWithJammer(rx, tx, fe, target, [aimed], ReadOnlySpan<ChaffCloudDescriptor>.Empty, 1);
        Assert.True(onAxis.JsRatioLin > 0.0);
        Assert.True(onAxis.MainlobeJsRatioLin > 0.0);

        // Jammer 0.055 rad off the radar boresight with a 0.05 rad receive half-beam:
        // outside the mainlobe cone, so it belongs to the sidelobe interference bucket,
        // but the continuous taper is 2000 * 2^-(0.055/0.05)^2 ~= 864.54, far above the
        // 2.0 absolute sidelobe floor. The old step gave 2.0 / 2000 = 0.001 of on-axis
        // jamming; the old exact-sidelobe culls could also have discarded this direction.
        const double ThetaRad = 0.055;
        Vec3d direction = new(Math.Cos(ThetaRad), Math.Sin(ThetaRad), 0.0);
        Vec3d jammerPos = new(direction.X * 30_000.0, direction.Y * 30_000.0, 5000.0);
        RfEmission nearOutside = aimed with
        {
            PositionM = jammerPos,
            BeamDirection = new Vec3d(-direction.X, -direction.Y, 0.0),
        };
        RfDetection tapered = EvaluateSingleTargetWithJammer(rx, tx, fe, target, [nearOutside], ReadOnlySpan<ChaffCloudDescriptor>.Empty, 6);
        Assert.True(tapered.JsRatioLin > 0.0, "Off-boresight jammer just outside the cone must still contribute noise.");
        Assert.Equal(0.0, tapered.MainlobeJsRatioLin, 12);
        Assert.Equal(tapered.JsRatioLin, tapered.SidelobeJsRatioLin, 12);
        RfAntennaPattern rxPattern = rx.Antenna;
        double expectedGain = RfCulling.EvaluateAntennaGainLin(in rxPattern, direction.X);
        Assert.InRange(expectedGain, 864.0, 865.0);
        Assert.True(expectedGain > rx.Antenna.SidelobeGainLin * 400.0);
        double expectedRatio = expectedGain / rx.Antenna.MainlobeGainLin;
        double measuredRatio = tapered.JsRatioLin / onAxis.JsRatioLin;
        Assert.InRange(measuredRatio, expectedRatio * 0.99, expectedRatio * 1.01);
        Assert.True(measuredRatio > 0.40, $"Tapered sidelobe-bucket jamming should survive at ~0.43x on-axis, got {measuredRatio:F4}.");
    }

    [Fact]
    public void FrontEndSplitsMainlobeAndSidelobeJammingForSidelobeCancellation()
    {
        RfReceiverSpec rx = MakeRadarRx(eccm: RfEccmCapabilities.SidelobeCancellation);
        RfEmission tx = MakeRadarTx();
        FrontEndConfig fe = MakeFeConfig() with { LookDownClutterSigma0Lin = 0.0, BypassCfarThreshold = true };
        var mainJammer = new RfEmission
        {
            Emitter = EntityHandle.Create(90, 1),
            Band = RfBand.X,
            WaveformKind = RfWaveformKind.NoiseJammer,
            Coherence = RfCoherenceMode.NonCoherent,
            CenterFrequencyHz = 10.0e9,
            BandwidthHz = 2.0e6,
            DwellS = 0.005,
            PeakPowerW = 1.0,
            SystemLossLin = 1.5,
            PositionM = new Vec3d(30_000, 0, 5000),
            BeamDirection = new Vec3d(-1, 0, 0),
            Antenna = new RfAntennaPattern { MainlobeGainLin = 1.0, HalfBeamwidthRad = 0.1, SidelobeGainLin = 1.0 },
        };
        RfEmission sideJammer = mainJammer with { Emitter = EntityHandle.Create(91, 1), PositionM = new Vec3d(30_000, 5000, 5000) };
        RfTargetDescriptor[] target = [MakeTarget(new Vec3d(20_000, 0, 5000), new Vec3d(-250, 0, 0))];
        Span<RfDetection> detections = stackalloc RfDetection[1];
        var rng = Xoroshiro128Plus.FromSeed(47);
        int count = FrontEndReceiver.EvaluateRadarTargets(
            target, [mainJammer, sideJammer], in tx, in rx, in fe,
            new Vec3d(0, 0, 5000), default, new Vec3d(1, 0, 0), 0.0, RfRadarMode.Stt, ref rng, detections);
        Assert.Equal(1, count);
        RfDetection det = detections[0];
        Assert.True(det.MainlobeJsRatioLin > 0.0, "Expected the +X-boresight jammer in the mainlobe bucket.");
        Assert.True(det.SidelobeJsRatioLin > 0.0, "Expected the off-boresight jammer in the sidelobe bucket.");
        Assert.Equal(det.MainlobeJsRatioLin + det.SidelobeJsRatioLin, det.JsRatioLin, 12);

        var cfg = new CcmConfig
        {
            SlbGuardRatioLin = 1.0,
            SlcNullDepthLin = 0.01,
            LeadingEdgeRangeGateM = 150.0,
            RangeRateConsistencyTolMps = 40.0,
            ConicalScanAmSensitivityRad = 0.15,
            CrossEyeAngleScaleRad = 0.10,
            CrossEyePhaseAnomalyTolRad = 0.35,
        };
        Span<CcmOutcome> outcomes = stackalloc CcmOutcome[1];
        CounterCountermeasureGate.Evaluate(detections[..count], in rx, in cfg, -300.0, 0.0, outcomes);
        Assert.True(outcomes[0].Accepted);
        RfDetection after = outcomes[0].Detection;
        Assert.Equal(det.MainlobeJsRatioLin, after.MainlobeJsRatioLin, 12);
        Assert.Equal(det.SidelobeJsRatioLin * 0.01, after.SidelobeJsRatioLin, 12);
        Assert.Equal(det.MainlobeJsRatioLin + (det.SidelobeJsRatioLin * 0.01), after.JsRatioLin, 12);
        Assert.True(after.SinrLin > det.SinrLin, "Nulling the sidelobe component should improve SINR.");
    }

    [Fact]
    public void EscortDrfmDeceivesByAngularCollocationWithoutEmitterIdentity()
    {
        RfReceiverSpec rx = MakeRadarRx();
        RfEmission tx = MakeRadarTx();
        FrontEndConfig fe = MakeFeConfig() with { LookDownClutterSigma0Lin = 0.0, BypassCfarThreshold = true };
        RfTargetDescriptor target = MakeTarget(new Vec3d(20_000, 0, 5000), new Vec3d(-250, 0, 0));
        RfEmission escortDrfm = new()
        {
            Emitter = EntityHandle.Create(77, 1), // different from target handle: no identity shortcut
            Band = RfBand.X,
            WaveformKind = RfWaveformKind.DrfmRepeater,
            Coherence = RfCoherenceMode.CoherentPulseDoppler,
            PositionM = new Vec3d(20_000, 800, 5000), // ~0.04 rad from target LOS, inside 0.05 rad half-beam
            CenterFrequencyHz = 10.0e9,
            BandwidthHz = 2.0e6,
            PeakPowerW = 1000.0,
            SystemLossLin = 1.2,
            Antenna = new RfAntennaPattern { MainlobeGainLin = 100.0, HalfBeamwidthRad = 0.2, SidelobeGainLin = 10.0 },
            Deception = new RfDeceptionParams
            {
                RangeOffsetM = 500.0,
                DopplerOffsetMps = 100.0,
                AmModDepth = 0.5,
                CrossEyeGainRatio = 0.3,
                CrossEyePhaseRad = 1.0,
            },
        };
        Span<RfDetection> dets = stackalloc RfDetection[2];
        var rng = Xoroshiro128Plus.FromSeed(71);
        int count = FrontEndReceiver.EvaluateRadarTargets(
            [target], [escortDrfm], in tx, in rx, in fe,
            new Vec3d(0, 0, 5000), default, new Vec3d(1, 0, 0), 0.0, RfRadarMode.Stt, ref rng, dets);
        Assert.Equal(1, count);
        Assert.True(dets[0].HasDeception, "Escort repeater with a different handle must deceive when angularly collocated.");
        Assert.Equal(500.0, dets[0].Deception.RangeOffsetM, 12);
        Assert.Equal(100.0, dets[0].Deception.DopplerOffsetMps, 12);
        Assert.Equal(0.5, dets[0].Deception.AmModDepth, 12);
        Assert.Equal(500.0, dets[0].LeadingEdgeOffsetM, 12);
        Assert.Equal(100.0, dets[0].VelocityGateOffsetMps, 12);
        Assert.Equal(0.5, dets[0].ConicalScanAmDepth, 12);
        Assert.Equal(0.3, dets[0].CrossEyeGainRatio, 12);
        Assert.Equal(1.0 - Math.PI, dets[0].MonopulseQuadratureAnomalyRad, 12);

        // A different-handle noise jammer in the same angular cell also supplies AM/CrossEye
        // (with RGPO/VGPO stripped), again without any identity match.
        RfEmission escortNoise = escortDrfm with
        {
            WaveformKind = RfWaveformKind.NoiseJammer,
            Deception = new RfDeceptionParams { RangeOffsetM = 500.0, DopplerOffsetMps = 100.0, AmModDepth = 0.4, CrossEyeGainRatio = 0.2, CrossEyePhaseRad = 0.7 },
        };
        var rngNoise = Xoroshiro128Plus.FromSeed(72);
        count = FrontEndReceiver.EvaluateRadarTargets(
            [target], [escortNoise], in tx, in rx, in fe,
            new Vec3d(0, 0, 5000), default, new Vec3d(1, 0, 0), 0.0, RfRadarMode.Stt, ref rngNoise, dets);
        Assert.Equal(1, count);
        Assert.True(dets[0].HasDeception);
        Assert.Equal(0.0, dets[0].Deception.RangeOffsetM, 12);
        Assert.Equal(0.0, dets[0].Deception.DopplerOffsetMps, 12);
        Assert.Equal(0.4, dets[0].Deception.AmModDepth, 12);
        Assert.Equal(0.0, dets[0].LeadingEdgeOffsetM, 12);
        Assert.Equal(0.0, dets[0].VelocityGateOffsetMps, 12);
        Assert.Equal(0.4, dets[0].ConicalScanAmDepth, 12);
        Assert.Equal(0.2, dets[0].CrossEyeGainRatio, 12);
        Assert.Equal(0.7 - Math.PI, dets[0].MonopulseQuadratureAnomalyRad, 12);

        // Identity equality cannot buy deception when the emitter is angularly separated
        // from the target by more than the receive half-beam. Target is in the sidelobe but
        // still detectable at short range with bypassed CFAR; emitter sits on boresight.
        RfTargetDescriptor nearTarget = MakeTarget(new Vec3d(1000, 100, 5000), new Vec3d(-250, 0, 0));
        RfEmission identityOnly = escortDrfm with
        {
            Emitter = nearTarget.Target,
            PositionM = new Vec3d(1000, 0, 5000),
        };
        var rngSep = Xoroshiro128Plus.FromSeed(73);
        count = FrontEndReceiver.EvaluateRadarTargets(
            [nearTarget], [identityOnly], in tx, in rx, in fe,
            new Vec3d(0, 0, 5000), default, new Vec3d(1, 0, 0), 0.0, RfRadarMode.Stt, ref rngSep, dets);
        Assert.Equal(1, count);
        Assert.False(dets[0].HasDeception, "Emitter identity must not substitute for angular-beam collocation.");
    }

    [Fact]
    public void HojSkinSuppressionUsesAngularCollocationNotJammerHandle()
    {
        RfReceiverSpec hojRx = MakeRadarRx(eccm: RfEccmCapabilities.HomeOnJam);
        RfEmission tx = MakeRadarTx();
        FrontEndConfig fe = MakeFeConfig() with { LookDownClutterSigma0Lin = 0.0, BypassCfarThreshold = true };
        RfTargetDescriptor target = MakeTarget(new Vec3d(20_000, 0, 5000), new Vec3d(-250, 0, 0));
        EntityHandle otherJammer = EntityHandle.Create(78, 1);
        RfEmission RfJammer(EntityHandle emitter, Vec3d pos) => new()
        {
            Emitter = emitter,
            Band = RfBand.X,
            WaveformKind = RfWaveformKind.NoiseJammer,
            Coherence = RfCoherenceMode.NonCoherent,
            PositionM = pos,
            BeamDirection = SimMath.SafeNormalize(new Vec3d(-pos.X, -pos.Y, -pos.Z)),
            CenterFrequencyHz = 10.0e9,
            BandwidthHz = 2.0e6,
            PeakPowerW = 50_000.0,
            SystemLossLin = 1.2,
            Antenna = new RfAntennaPattern { MainlobeGainLin = 20.0, HalfBeamwidthRad = 0.2, SidelobeGainLin = 1.0 },
        };
        Span<RfDetection> dets = stackalloc RfDetection[2];

        // Different handle, same angular cell (~0.04 rad): detected skin return already resolves
        // the target, so the radar emits only the skin detection and no extra HOJ strobe.
        RfEmission collocated = RfJammer(otherJammer, new Vec3d(20_000, 800, 5000));
        var rngCollocated = Xoroshiro128Plus.FromSeed(74);
        int collocatedCount = FrontEndReceiver.EvaluateRadarTargets(
            [target], [collocated], in tx, in hojRx, in fe,
            new Vec3d(0, 0, 5000), default, new Vec3d(1, 0, 0), 0.0, RfRadarMode.Stt, ref rngCollocated, dets);
        Assert.Equal(1, collocatedCount);
        Assert.NotEqual(RfMeasurementKind.AngleOnlyStrobe, dets[0].Kind);

        // Same handle as the target but angularly separated (~0.149 rad > 0.05 rad): identity
        // must not suppress HOJ; the radar emits the skin detection plus an HOJ strobe.
        RfEmission separated = RfJammer(target.Target, new Vec3d(20_000, 3000, 5000));
        var rngSeparated = Xoroshiro128Plus.FromSeed(75);
        int separatedCount = FrontEndReceiver.EvaluateRadarTargets(
            [target], [separated], in tx, in hojRx, in fe,
            new Vec3d(0, 0, 5000), default, new Vec3d(1, 0, 0), 0.0, RfRadarMode.Stt, ref rngSeparated, dets);
        Assert.Equal(2, separatedCount);
        bool foundStrobe = false;
        for (int i = 0; i < separatedCount; i++)
        {
            foundStrobe |= dets[i].Kind == RfMeasurementKind.AngleOnlyStrobe;
        }

        Assert.True(foundStrobe, "Angularly separated jammer must not be suppressed merely because its handle equals the target's.");
    }

    [Fact]
    public void GroundClutterUsesConeGroundIntersectionAndRangeCell()
    {
        RfReceiverSpec nonCohRx = MakeRadarRx(coherence: RfCoherenceMode.NonCoherent);
        RfEmission nonCohTx = MakeRadarTx() with { Coherence = RfCoherenceMode.NonCoherent, WaveformKind = RfWaveformKind.NonCoherentPulse };
        FrontEndConfig feClutter = MakeFeConfig() with { BypassCfarThreshold = true, LookDownClutterSigma0Lin = 0.02 };
        FrontEndConfig feNoClutter = feClutter with { LookDownClutterSigma0Lin = 0.0 };
        Span<RfDetection> dets = stackalloc RfDetection[1];

        // High (10 km) radar looking only 10 m downward at a 1 km target: the boresight
        // ray would meet flat ground ~1000 km away, beyond radio horizon. No clutter may
        // be injected merely because losUnit.Z < 0.
        var highRadarPos = new Vec3d(0, 0, 10_000);
        var highTarget = MakeTarget(new Vec3d(1000, 0, 9990), new Vec3d(-250, 0, 0));
        Vec3d highBoresight = SimMath.SafeNormalize(new Vec3d(1000, 0, -10));
        var rngHighClutter = Xoroshiro128Plus.FromSeed(81);
        int highClutterCount = FrontEndReceiver.EvaluateRadarTargets(
            [highTarget], [], in nonCohTx, in nonCohRx, in feClutter, highRadarPos, default, highBoresight,
            0.0, RfRadarMode.Rws, ref rngHighClutter, dets);
        Assert.Equal(1, highClutterCount);
        double highClutterSinr = dets[0].SinrLin;
        var rngHighClear = Xoroshiro128Plus.FromSeed(81);
        int highClearCount = FrontEndReceiver.EvaluateRadarTargets(
            [highTarget], [], in nonCohTx, in nonCohRx, in feNoClutter, highRadarPos, default, highBoresight,
            0.0, RfRadarMode.Rws, ref rngHighClear, dets);
        Assert.Equal(1, highClearCount);
        Assert.True(Math.Abs((highClutterSinr / dets[0].SinrLin) - 1.0) < 1e-9,
            $"Near-level high-altitude target should see no ground clutter (clutter SINR {highClutterSinr:E6}, clear {dets[0].SinrLin:E6}).");

        // Low radar (10 m) with boresight slightly above horizon (+0.02 rad) and 0.05 rad
        // half-beam: lower cone edge (-0.03 rad) hits ground at ~333 m. A target in that
        // same range cell (~333 m, +0.01 rad elevation) must receive strong ground clutter.
        var lowRadarPos = new Vec3d(0, 0, 10);
        var lowTarget = MakeTarget(new Vec3d(333.0, 0, 13.33), new Vec3d(-50, 0, 0));
        Vec3d lowBoresight = SimMath.SafeNormalize(new Vec3d(1000, 0, 20));
        var rngLowClutter = Xoroshiro128Plus.FromSeed(82);
        int lowClutterCount = FrontEndReceiver.EvaluateRadarTargets(
            [lowTarget], [], in nonCohTx, in nonCohRx, in feClutter, lowRadarPos, default, lowBoresight,
            0.0, RfRadarMode.Rws, ref rngLowClutter, dets);
        Assert.Equal(1, lowClutterCount);
        double lowClutterSinr = dets[0].SinrLin;
        var rngLowClear = Xoroshiro128Plus.FromSeed(82);
        int lowClearCount = FrontEndReceiver.EvaluateRadarTargets(
            [lowTarget], [], in nonCohTx, in nonCohRx, in feNoClutter, lowRadarPos, default, lowBoresight,
            0.0, RfRadarMode.Rws, ref rngLowClear, dets);
        Assert.Equal(1, lowClearCount);
        Assert.True(lowClutterSinr < dets[0].SinrLin * 1e-3,
            $"Grazing upward mainlobe cone should illuminate ground at ~333 m and swamp a same-cell target (clutter SINR {lowClutterSinr:E6}, clear {dets[0].SinrLin:E6}).");
    }

    [Fact]
    public void Review349FixesHoldAcrossEccmHojSidelobeDrfmClutterAndFrequencyOverlap()
    {
        var ccmCfg = new CcmConfig
        {
            SlbGuardRatioLin = 1.0,
            SlcNullDepthLin = 0.01,
            LeadingEdgeRangeGateM = 150.0,
            RangeRateConsistencyTolMps = 40.0,
            ConicalScanAmSensitivityRad = 0.15,
            CrossEyeAngleScaleRad = 0.10,
            CrossEyePhaseAnomalyTolRad = 0.35,
        };
        Span<CcmOutcome> outcomes = stackalloc CcmOutcome[1];

        // F1: Without HomeOnJam, jammed Full3D rejects with BurnThroughSnr; AngleOnlyStrobe passes with HojFallback = false.
        RfDetection jammedFull = new()
        {
            Source = EntityHandle.Create(1, 1),
            Target = EntityHandle.Create(2, 1),
            Kind = RfMeasurementKind.Full3D,
            Mask = MeasurementMask.Range | MeasurementMask.Azimuth | MeasurementMask.Elevation | MeasurementMask.Doppler,
            Band = RfBand.X,
            RangeM = 20_000.0,
            SinrLin = 0.2,
            JsRatioLin = 10.0,
        };
        RfReceiverSpec plainRx = MakeRadarRx(eccm: RfEccmCapabilities.None);
        CounterCountermeasureGate.Evaluate([jammedFull], in plainRx, in ccmCfg, -300.0, 0.0, outcomes);
        Assert.False(outcomes[0].Accepted);
        Assert.Equal(ReasonCode.BurnThroughSnr, outcomes[0].RejectionReason);

        RfDetection rwrStrobe = jammedFull with { Kind = RfMeasurementKind.AngleOnlyStrobe, Mask = MeasurementMask.Azimuth | MeasurementMask.Elevation, RangeM = 0.0 };
        CounterCountermeasureGate.Evaluate([rwrStrobe], in plainRx, in ccmCfg, -300.0, 0.0, outcomes);
        Assert.True(outcomes[0].Accepted);
        Assert.False(outcomes[0].HojFallback);

        // F2 & F3: RGPO below LeadingEdgeRangeGateM still walks off when LeadingEdge is off, but never writes RangeM when Range mask is absent.
        RfDetection smallRgpo = jammedFull with
        {
            SinrLin = 20.0,
            JsRatioLin = 0.0,
            HasDeception = true,
            LeadingEdgeOffsetM = 50.0,
            VelocityGateOffsetMps = 0.0,
            ConicalScanAmDepth = 0.0,
            CrossEyeGainRatio = 0.0,
            MonopulseQuadratureAnomalyRad = 0.0,
        };
        CounterCountermeasureGate.Evaluate([smallRgpo], in plainRx, in ccmCfg, -300.0, 0.0, outcomes);
        Assert.True(outcomes[0].Accepted);
        Assert.Equal(20_050.0, outcomes[0].Detection.RangeM, 6);

        RfDetection velOnlyDeception = smallRgpo with
        {
            Kind = RfMeasurementKind.VelocityAngleOnly,
            Mask = MeasurementMask.Azimuth | MeasurementMask.Elevation | MeasurementMask.Doppler,
            RangeM = 0.0,
            LeadingEdgeOffsetM = 500.0,
        };
        CounterCountermeasureGate.Evaluate([velOnlyDeception], in plainRx, in ccmCfg, -300.0, 0.0, outcomes);
        Assert.True(outcomes[0].Accepted);
        Assert.Equal(0.0, outcomes[0].Detection.RangeM);

        // F4: Stand-off jammer masking a target emits HOJ strobe pointing at the jammer, not the target.
        RfReceiverSpec hojRx = MakeRadarRx(eccm: RfEccmCapabilities.HomeOnJam);
        RfEmission tx = MakeRadarTx();
        FrontEndConfig fe = MakeFeConfig();
        EntityHandle sojId = EntityHandle.Create(99, 1);
        RfEmission soj = new()
        {
            Emitter = sojId,
            Band = RfBand.X,
            WaveformKind = RfWaveformKind.NoiseJammer,
            Coherence = RfCoherenceMode.NonCoherent,
            CenterFrequencyHz = 10.0e9,
            BandwidthHz = 2.0e6,
            DwellS = 0.01,
            PeakPowerW = 50_000.0,
            SystemLossLin = 1.0,
            PositionM = new Vec3d(30_000, 10_000, 5000),
            BeamDirection = new Vec3d(-1, 0, 0),
            Antenna = new RfAntennaPattern { MainlobeGainLin = 20.0, HalfBeamwidthRad = 0.2, SidelobeGainLin = 1.0 },
        };
        RfTargetDescriptor[] maskedTgt = [MakeTarget(new Vec3d(40_000, 0, 5000), new Vec3d(-250, 0, 0))];
        var rng = Xoroshiro128Plus.FromSeed(5);
        Span<RfDetection> dets = stackalloc RfDetection[2];
        int nHoj = FrontEndReceiver.EvaluateRadarTargets(maskedTgt, [soj], in tx, in hojRx, in fe, new Vec3d(0, 0, 5000), default, new Vec3d(1, 0, 0), 0.0, RfRadarMode.Stt, ref rng, dets);
        Assert.Equal(1, nHoj);
        Assert.Equal(RfMeasurementKind.AngleOnlyStrobe, dets[0].Kind);
        Assert.Equal(default(EntityHandle), dets[0].Target);
        Assert.Equal(hojRx.Antenna.HalfBeamwidthRad, dets[0].AngleSigmaRad, 12);
        double trueHojAz = Math.Atan2(10_000.0, 30_000.0);
        double sixSigma = 6.0 * hojRx.Antenna.HalfBeamwidthRad;
        Assert.True(Math.Abs(dets[0].AzRad - trueHojAz) > 1e-6 || Math.Abs(dets[0].ElRad) > 1e-6,
            "HOJ bearing must be noisy rather than the exact ground-truth jammer direction.");
        Assert.InRange(dets[0].AzRad, trueHojAz - sixSigma, trueHojAz + sixSigma);
        Assert.InRange(dets[0].ElRad, -sixSigma, sixSigma);

        // F5: Off-boresight target skin power uses SidelobeGainLin rather than MainlobeGainLin.
        RfTargetDescriptor[] offBoresightTgt = [MakeTarget(new Vec3d(0, 20_000, 5000), new Vec3d(0, -250, 0))];
        Span<RfDetection> onDet = stackalloc RfDetection[1];
        Span<RfDetection> offDet = stackalloc RfDetection[1];
        Assert.Equal(1, FrontEndReceiver.EvaluateRadarTargets([MakeTarget(new Vec3d(20_000, 0, 5000), new Vec3d(-250, 0, 0))], [], in tx, in plainRx, in fe, new Vec3d(0, 0, 5000), default, new Vec3d(1, 0, 0), 0.0, RfRadarMode.Stt, ref rng, onDet));
        FrontEndConfig feBypass = fe with { BypassCfarThreshold = true };
        RfReceiverSpec sensitiveRx = plainRx with { MinDetectableSignalW = 1e-18 };
        int nOff = FrontEndReceiver.EvaluateRadarTargets(offBoresightTgt, [], in tx, in sensitiveRx, in feBypass, new Vec3d(0, 0, 5000), default, new Vec3d(1, 0, 0), 0.0, RfRadarMode.Stt, ref rng, offDet);
        Assert.Equal(1, nOff);
        Assert.True(offDet[0].SnrLin < onDet[0].SnrLin * 1e-4);

        // F6: WaveformEmitter populates RfEmission.Deception and scales PeakPowerW by AllocatedTrFraction.
        var aperture = new ApertureConfig
        {
            Steering = RfSteeringKind.Esa,
            Antenna = new RfAntennaPattern { MainlobeGainLin = 100.0, HalfBeamwidthRad = 0.05, SidelobeGainLin = 1.0 },
            TotalTrModules = 100,
            DwellBudgetSPerSec = 1.0,
        };
        var wfCfg = new WaveformConfig
        {
            Band = RfBand.X,
            WaveformKind = RfWaveformKind.DrfmRepeater,
            Coherence = RfCoherenceMode.CoherentPulseDoppler,
            PrfRegime = RfPrfRegime.Mprf,
            CenterFrequencyHz = 10.0e9,
            BandwidthHz = 2.0e6,
            PrfHz = 10_000.0,
            PulseWidthS = 1e-6,
            PeakPowerW = 100.0,
            SystemLossLin = 1.0,
            Deception = new RfDeceptionParams { RangeOffsetM = 350.0, DopplerOffsetMps = 75.0 },
        };
        var dwell = new ScheduledDwell { BeamDirectionWorld = new Vec3d(1, 0, 0), DwellS = 0.005, AllocatedTrFraction = 0.5, EffectiveGainLin = 50.0 };
        WaveformEmitter.Emit(in aperture, in wfCfg, in dwell, EntityHandle.Create(2, 1), default, default, out RfEmission drfmEm);
        Assert.Equal(50.0, drfmEm.PeakPowerW);
        Assert.Equal(350.0, drfmEm.Deception.RangeOffsetM);
        Assert.Equal(75.0, drfmEm.Deception.DopplerOffsetMps);

        // F7: LookDownClutterSigma0Lin == 0 produces zero look-down clutter (identical SNR/SINR to look-up at same range).
        FrontEndConfig zeroClutterFe = fe with { LookDownClutterSigma0Lin = 0.0 };
        RfTargetDescriptor[] lookDownZero = [MakeTarget(new Vec3d(20_000, 0, 1000), new Vec3d(-300, 0, 0))];
        RfEmission nonCohTx = tx with { Coherence = RfCoherenceMode.NonCoherent, WaveformKind = RfWaveformKind.NonCoherentPulse };
        RfReceiverSpec nonCohRx = MakeRadarRx(coherence: RfCoherenceMode.NonCoherent);
        // Independent subcheck uses its own RNG so HOJ's extra Gaussian bearing draws in F4 do not
        // shift this detection draw.
        var clutterRng = Xoroshiro128Plus.FromSeed(6);
        Assert.Equal(1, FrontEndReceiver.EvaluateRadarTargets(lookDownZero, [], in nonCohTx, in nonCohRx, in zeroClutterFe, new Vec3d(0, 0, 5000), default, new Vec3d(1, 0, -0.2), 0.0, RfRadarMode.Rws, ref clutterRng, onDet));

        // F8: Out-of-interval emitter sharing RfBand.X is ignored by both jammer loop and RWR/ESM.
        RfEmission outOfInterval = soj with { CenterFrequencyHz = 8.2e9, BandwidthHz = 1.0e6 };
        RfReceiverSpec rwrRx = MakeRadarRx() with { Role = RfReceiverRole.OneWayIntercept, MinDetectableSignalW = 1e-14 };
        Assert.Equal(0, FrontEndReceiver.EvaluateRwrEsm([outOfInterval], in rwrRx, in fe, new Vec3d(0, 0, 5000), ref rng, dets));
    }

    [Fact]
    public void RejectsInvalidInputsAndAllocatesZeroBytesAcrossHotBranches()
    {
        RfReceiverSpec rx = MakeRadarRx(eccm: RfEccmCapabilities.LeadingEdge | RfEccmCapabilities.SidelobeCancellation);
        RfEmission tx = MakeRadarTx();
        FrontEndConfig fe = MakeFeConfig();
        var rng = Xoroshiro128Plus.FromSeed(11);
        var ccmCfg = new CcmConfig
        {
            SlbGuardRatioLin = 1.0,
            SlcNullDepthLin = 0.01,
            LeadingEdgeRangeGateM = 150.0,
            RangeRateConsistencyTolMps = 40.0,
            ConicalScanAmSensitivityRad = 0.15,
            CrossEyeAngleScaleRad = 0.10,
            CrossEyePhaseAnomalyTolRad = 0.35,
        };

        // Invalid input rejection
        Assert.Throws<ArgumentOutOfRangeException>(() => FrontEndReceiver.ComputeDetectionProbabilityPd(-1.0, 1e-6, 1, 1));
        Assert.Throws<ArgumentOutOfRangeException>(() => FrontEndReceiver.ComputeDetectionProbabilityPd(1.0, 1.0, 1, 1));

        RfTargetDescriptor[] badTargets = [MakeTarget(new Vec3d(double.NaN, 0, 5000), default)];
        RfDetection[] detBuf = new RfDetection[2];
        Assert.Throws<ArgumentOutOfRangeException>(() =>
        {
            var r = rng;
            FrontEndReceiver.EvaluateRadarTargets(badTargets, [], in tx, in rx, in fe, default, default, new Vec3d(1, 0, 0), 0.0, RfRadarMode.Tws, ref r, detBuf);
        });

        CcmOutcome[] outBuf = new CcmOutcome[1];
        Assert.Throws<ArgumentOutOfRangeException>(() =>
            CounterCountermeasureGate.Evaluate([new RfDetection { RangeM = double.NaN }], in rx, in ccmCfg, 0.0, 0.0, outBuf));

        // Zero-allocation & zero Gen-0 gate across all hot branches
        RfTargetDescriptor[] targets = [MakeTarget(new Vec3d(20_000, 0, 5000), new Vec3d(-300, 0, 0))];
        RfEmission[] bus = [tx with { PositionM = new Vec3d(20_000, 0, 5000) }];
        RfReceiverSpec rwrRx = rx with { Role = RfReceiverRole.OneWayIntercept };
        Span<RfDetection> dets = stackalloc RfDetection[2];
        Span<CcmOutcome> outcomes = stackalloc CcmOutcome[2];

        for (int i = 0; i < 16; i++)
        {
            int n = FrontEndReceiver.EvaluateRadarTargets(targets, bus, in tx, in rx, in fe, new Vec3d(0, 0, 5000), default, new Vec3d(1, 0, 0), 0.1, RfRadarMode.Tws, ref rng, dets);
            CounterCountermeasureGate.Evaluate(dets[..n], in rx, in ccmCfg, -300.0, 0.0, outcomes);
            FrontEndReceiver.EvaluateRwrEsm(bus, in rwrRx, in fe, new Vec3d(0, 0, 5000), ref rng, dets);
        }

        int gen0Before = GC.CollectionCount(0);
        long bytesBefore = GC.GetAllocatedBytesForCurrentThread();
        for (int i = 0; i < 200; i++)
        {
            int n = FrontEndReceiver.EvaluateRadarTargets(targets, bus, in tx, in rx, in fe, new Vec3d(0, 0, 5000), default, new Vec3d(1, 0, 0), 0.1, RfRadarMode.Tws, ref rng, dets);
            CounterCountermeasureGate.Evaluate(dets[..n], in rx, in ccmCfg, -300.0, 0.0, outcomes);
            FrontEndReceiver.EvaluateRwrEsm(bus, in rwrRx, in fe, new Vec3d(0, 0, 5000), ref rng, dets);
        }
        long bytesAfter = GC.GetAllocatedBytesForCurrentThread();
        int gen0After = GC.CollectionCount(0);
        Assert.Equal(0, bytesAfter - bytesBefore);
        Assert.Equal(gen0Before, gen0After);
    }

    [Fact]
    public void RedteamHardeningFixesHoldAcrossCwBeamwidthDeceptionOverlapAndCcmAtomicity()
    {
        var rng = Xoroshiro128Plus.FromSeed(33);
        FrontEndConfig fe = MakeFeConfig() with { LookDownClutterSigma0Lin = 0.0, BypassCfarThreshold = true };
        RfReceiverSpec rx = MakeRadarRx();
        RfEmission tx = MakeRadarTx();
        Span<RfDetection> dets = stackalloc RfDetection[2];

        // #5: CW has no Range mask and non-coherent CW emits AngleOnlyStrobe
        RfEmission cwTx = tx with { WaveformKind = RfWaveformKind.ContinuousWave, PrfRegime = RfPrfRegime.Cw, PrfHz = 0.0 };
        RfTargetDescriptor[] tgt = [MakeTarget(new Vec3d(10_000, 0, 5000), new Vec3d(-250, 0, 0))];
        Assert.Equal(1, FrontEndReceiver.EvaluateRadarTargets(tgt, [], in cwTx, in rx, in fe, new Vec3d(0, 0, 5000), default, new Vec3d(1, 0, 0), 0.0, RfRadarMode.Stt, ref rng, dets));
        Assert.Equal(RfMeasurementKind.VelocityAngleOnly, dets[0].Kind);
        Assert.Equal(MeasurementMask.None, dets[0].Mask & MeasurementMask.Range);

        RfReceiverSpec nonCohRx = MakeRadarRx(coherence: RfCoherenceMode.NonCoherent);
        RfEmission cwNonCohTx = cwTx with { Coherence = RfCoherenceMode.NonCoherent };
        Assert.Equal(1, FrontEndReceiver.EvaluateRadarTargets(tgt, [], in cwNonCohTx, in nonCohRx, in fe, new Vec3d(0, 0, 5000), default, new Vec3d(1, 0, 0), 0.0, RfRadarMode.Stt, ref rng, dets));
        Assert.Equal(RfMeasurementKind.AngleOnlyStrobe, dets[0].Kind);

        // #2: Tx gain uses Tx HalfBeamwidthRad independently of Rx HalfBeamwidthRad
        RfEmission narrowTx = tx with { Antenna = tx.Antenna with { HalfBeamwidthRad = 0.01 } };
        RfReceiverSpec wideRx = rx with { Antenna = rx.Antenna with { HalfBeamwidthRad = 0.2 } };
        RfTargetDescriptor[] offTxTgt = [MakeTarget(new Vec3d(10_000, 500, 5000), new Vec3d(-250, 0, 0))]; // ~0.05 rad off boresight: inside wideRx, outside narrowTx
        Assert.Equal(1, FrontEndReceiver.EvaluateRadarTargets(offTxTgt, [], in narrowTx, in wideRx, in fe, new Vec3d(0, 0, 5000), default, new Vec3d(1, 0, 0), 0.0, RfRadarMode.Stt, ref rng, dets));
        double snrNarrowTx = dets[0].SnrLin;
        RfEmission wideTx = tx with { Antenna = tx.Antenna with { HalfBeamwidthRad = 0.2 } };
        Assert.Equal(1, FrontEndReceiver.EvaluateRadarTargets(offTxTgt, [], in wideTx, in wideRx, in fe, new Vec3d(0, 0, 5000), default, new Vec3d(1, 0, 0), 0.0, RfRadarMode.Stt, ref rng, dets));
        Assert.True(snrNarrowTx < dets[0].SnrLin * 1e-2);

        // #4: Out-of-band DrfmRepeater is ignored for deception; NoiseJammer strips RGPO/VGPO while keeping AM/CrossEye
        RfEmission oobDrfm = tx with
        {
            Emitter = tgt[0].Target,
            WaveformKind = RfWaveformKind.DrfmRepeater,
            CenterFrequencyHz = 8.0e9,
            PositionM = tgt[0].PositionM,
            BeamDirection = new Vec3d(-1, 0, 0),
            Deception = new RfDeceptionParams { RangeOffsetM = 500.0 },
        };
        Assert.Equal(1, FrontEndReceiver.EvaluateRadarTargets(tgt, [oobDrfm], in tx, in rx, in fe, new Vec3d(0, 0, 5000), default, new Vec3d(1, 0, 0), 0.0, RfRadarMode.Stt, ref rng, dets));
        Assert.False(dets[0].HasDeception);

        RfEmission inBandNoise = oobDrfm with
        {
            WaveformKind = RfWaveformKind.NoiseJammer,
            CenterFrequencyHz = 10.0e9,
            Deception = new RfDeceptionParams { RangeOffsetM = 500.0, DopplerOffsetMps = 100.0, AmModDepth = 0.5 },
        };
        Assert.Equal(1, FrontEndReceiver.EvaluateRadarTargets(tgt, [inBandNoise], in tx, in rx, in fe, new Vec3d(0, 0, 5000), default, new Vec3d(1, 0, 0), 0.0, RfRadarMode.Stt, ref rng, dets));
        Assert.True(dets[0].HasDeception);
        Assert.Equal(0.0, dets[0].Deception.RangeOffsetM);
        Assert.Equal(0.0, dets[0].Deception.DopplerOffsetMps);
        Assert.Equal(0.5, dets[0].Deception.AmModDepth);

        // #6: Disjoint Tx/Rx frequency or below-MDS skin return produces 0 detections
        RfEmission oobTx = tx with { CenterFrequencyHz = 8.0e9 };
        RfReceiverSpec deafRx = rx with { MinDetectableSignalW = 1.0 };
        Assert.Equal(0, FrontEndReceiver.EvaluateRadarTargets(tgt, [], in oobTx, in rx, in fe, new Vec3d(0, 0, 5000), default, new Vec3d(1, 0, 0), 0.0, RfRadarMode.Stt, ref rng, dets));
        Assert.Equal(0, FrontEndReceiver.EvaluateRadarTargets(tgt, [], in tx, in deafRx, in fe, new Vec3d(0, 0, 5000), default, new Vec3d(1, 0, 0), 0.0, RfRadarMode.Stt, ref rng, dets));

        // #386 F3: Off-boresight collocated DrfmRepeater (eDotLos == 1, eDotBore < cosRxHalfBeam) must NOT tag HasDeception
        RfTargetDescriptor[] offBoreTgt = [MakeTarget(new Vec3d(0, 10_000, 5000), new Vec3d(0, -250, 0))];
        RfEmission offBoreDrfm = oobDrfm with { CenterFrequencyHz = 10.0e9, PositionM = offBoreTgt[0].PositionM };
        RfReceiverSpec sensitiveRx = rx with { MinDetectableSignalW = 1e-20 };
        Assert.Equal(1, FrontEndReceiver.EvaluateRadarTargets(offBoreTgt, [offBoreDrfm], in tx, in sensitiveRx, in fe, new Vec3d(0, 0, 5000), default, new Vec3d(1, 0, 0), 0.0, RfRadarMode.Stt, ref rng, dets));
        Assert.False(dets[0].HasDeception);

        // #3 & #11: CCM upfront validation throws before mutating outcomes[0] when outcomes[1] has infinite measured LeadingEdgeOffsetM
        var ccmCfg = new CcmConfig { SlbGuardRatioLin = 1.0, SlcNullDepthLin = 0.01, LeadingEdgeRangeGateM = 150.0, RangeRateConsistencyTolMps = 40.0 };
        RfDetection cleanDet = dets[0] with { HasDeception = false, SinrLin = 20.0, JsRatioLin = 0.0 };
        RfDetection[] pair = [cleanDet, cleanDet with { HasDeception = true, LeadingEdgeOffsetM = double.PositiveInfinity }];
        var outcomesArr = new CcmOutcome[2];
        Assert.Throws<ArgumentOutOfRangeException>(() => CounterCountermeasureGate.Evaluate(pair, in rx, in ccmCfg, 0.0, 0.0, outcomesArr));
        Assert.Equal(default, outcomesArr[0]);
    }

    [Fact]
    public void FrequencyAgilityRetunesReceiverAndRejectsStaleNarrowbandJammerLatch()
    {
        RfReceiverSpec agileRx = MakeRadarRx() with
        {
            CenterFrequencyHz = 10.0e9,
            BandwidthHz = 80.0e6,
            EccmFlags = RfEccmCapabilities.FrequencyAgility,
        };
        RfEmission agileTx = MakeRadarTx(bwHz: 80.0e6) with
        {
            CenterFrequencyHz = 9.985e9, // hop index 2 of 8 across 80 MHz: 10 GHz + (2-3.5)*10 MHz
            BandwidthHz = 8.0e6,        // 80% of 10 MHz channel spacing
            HopSetSize = 8,
            EccmFlags = RfEccmCapabilities.FrequencyAgility,
        };
        FrontEndConfig fe = MakeFeConfig() with { LookDownClutterSigma0Lin = 0.0, BypassCfarThreshold = true };
        RfTargetDescriptor target = MakeTarget(new Vec3d(20_000, 0, 5000), new Vec3d(-250, 0, 0));
        RfEmission Jammer(double centerHz) => new()
        {
            Emitter = EntityHandle.Create(81, 1),
            Band = RfBand.X,
            WaveformKind = RfWaveformKind.NoiseJammer,
            Coherence = RfCoherenceMode.NonCoherent,
            PositionM = new Vec3d(20_000, 0, 5000),
            BeamDirection = new Vec3d(-1, 0, 0),
            CenterFrequencyHz = centerHz,
            BandwidthHz = 8.0e6,
            PeakPowerW = 50_000.0,
            SystemLossLin = 1.2,
            Antenna = new RfAntennaPattern { MainlobeGainLin = 20.0, HalfBeamwidthRad = 0.2, SidelobeGainLin = 1.0 },
        };
        Span<RfDetection> det = stackalloc RfDetection[1];
        var rngClear = Xoroshiro128Plus.FromSeed(91);
        Assert.Equal(1, FrontEndReceiver.EvaluateRadarTargets([target], [], in agileTx, in agileRx, in fe,
            new Vec3d(0, 0, 5000), default, new Vec3d(1, 0, 0), 0.0, RfRadarMode.Stt, ref rngClear, det));
        double clearSinr = det[0].SinrLin;
        Assert.Equal(0.0, det[0].JsRatioLin, 12);

        // Reactive jammer latched to the previous channel (9.995 GHz, 8 MHz bandwidth):
        // disjoint from the receiver tuned to the current 9.985 GHz hop channel.
        var rngStale = Xoroshiro128Plus.FromSeed(92);
        Assert.Equal(1, FrontEndReceiver.EvaluateRadarTargets([target], [Jammer(9.995e9)], in agileTx, in agileRx, in fe,
            new Vec3d(0, 0, 5000), default, new Vec3d(1, 0, 0), 0.0, RfRadarMode.Stt, ref rngStale, det));
        Assert.Equal(0.0, det[0].JsRatioLin, 12);
        Assert.True(Math.Abs((det[0].SinrLin / clearSinr) - 1.0) < 1e-12,
            $"Stale-hop narrowband jammer must be outside the retuned receiver channel (Sinr {det[0].SinrLin:E6} vs clear {clearSinr:E6}).");

        // A jammer actually on the current hop channel still injects full noise power.
        var rngCoChannel = Xoroshiro128Plus.FromSeed(93);
        Assert.Equal(1, FrontEndReceiver.EvaluateRadarTargets([target], [Jammer(9.985e9)], in agileTx, in agileRx, in fe,
            new Vec3d(0, 0, 5000), default, new Vec3d(1, 0, 0), 0.0, RfRadarMode.Stt, ref rngCoChannel, det));
        Assert.True(det[0].JsRatioLin > 0.0);
        Assert.True(det[0].SinrLin < clearSinr * 0.9, "Expected co-channel jammer to degrade SINR.");
    }

    [Fact]
    public void PriJitterBreaksNominalLprfBlindSpeed()
    {
        var aperture = new ApertureConfig
        {
            Steering = RfSteeringKind.Esa,
            AngleTracker = RfAngleTrackerKind.Monopulse,
            Antenna = new RfAntennaPattern { MainlobeGainLin = 2000.0, HalfBeamwidthRad = 0.05, SidelobeGainLin = 2.0 },
            AzimuthHalfWidthRad = 1.0,
            ElevationHalfWidthRad = 0.5,
            BarCount = 1,
            MechanicalSlewRateRadps = 1.0,
            DwellBudgetSPerSec = 1.0,
            TotalTrModules = 100,
            NominalDwellS = 0.005,
            RamDwellS = 0.005,
            SearchRateHz = 10.0,
            TrackRateHz = 10.0,
            TerminalSttRateHz = 10.0,
        };
        var lprf = new WaveformConfig
        {
            Band = RfBand.X,
            WaveformKind = RfWaveformKind.PulseDopplerLprf,
            Coherence = RfCoherenceMode.CoherentPulseDoppler,
            PrfRegime = RfPrfRegime.Lprf,
            Polarization = RfPolarization.Horizontal,
            EccmFlags = RfEccmCapabilities.PriJitter,
            CenterFrequencyHz = 10.0e9,
            BandwidthHz = 2.0e6,
            PrfHz = 2000.0,
            PulseWidthS = 2.0e-6,
            PeakPowerW = 100_000.0,
            SystemLossLin = 1.5,
        };
        var dwell = new ScheduledDwell
        {
            Target = EntityHandle.Create(2, 1),
            Mode = RfRadarMode.Rws,
            BeamDirectionWorld = new Vec3d(1, 0, 0),
            DwellS = 0.005,
            AllocatedTrFraction = 1.0,
            EffectiveGainLin = aperture.Antenna.MainlobeGainLin,
            ScheduleStep = 7u, // +8% PRF jitter -> v_unamb 32.4 m/s; 600 m/s is 15.6 m/s from blind
            BeamwidthScale = 1.0,
        };
        WaveformEmitter.Emit(in aperture, in lprf, in dwell, EntityHandle.Create(1, 1), default, default, out RfEmission jitteredTx);
        Assert.Equal(2160.0, jitteredTx.PrfHz, 6);
        RfReceiverSpec rx = MakeRadarRx();
        FrontEndConfig fe = MakeFeConfig() with { BypassCfarThreshold = true };
        RfTargetDescriptor target = MakeTarget(new Vec3d(20_000, 0, 5000), new Vec3d(-600, 0, 0));
        Span<RfDetection> det = stackalloc RfDetection[1];
        var rngJittered = Xoroshiro128Plus.FromSeed(94);
        int nJittered = FrontEndReceiver.EvaluateRadarTargets([target], [], in jitteredTx, in rx, in fe,
            new Vec3d(0, 0, 5000), default, new Vec3d(1, 0, 0), 0.0, RfRadarMode.Rws, ref rngJittered, det);
        Assert.Equal(1, nJittered);

        // Same target with nominal 2000 Hz PRI is exactly blind (600 m/s = 20 * 30 m/s unamb).
        RfEmission nominalTx = MakeRadarTx(RfPrfRegime.Lprf, prfHz: 2000.0, pulseWidthS: 2.0e-6) with { EccmFlags = RfEccmCapabilities.PriJitter };
        var rngNominal = Xoroshiro128Plus.FromSeed(94);
        int nNominal = FrontEndReceiver.EvaluateRadarTargets([target], [], in nominalTx, in rx, in fe,
            new Vec3d(0, 0, 5000), default, new Vec3d(1, 0, 0), 0.0, RfRadarMode.Rws, ref rngNominal, det);
        Assert.Equal(0, nNominal);
    }

    [Fact]
    public void EsaSubarrayBeamwidthWidensSmoothTaperedReceivePattern()
    {
        RfReceiverSpec rx = MakeRadarRx();
        double widenedHalfBeam = rx.Antenna.HalfBeamwidthRad * Math.Sqrt(2.0);
        RfEmission tx = MakeRadarTx() with
        {
            Antenna = new RfAntennaPattern { MainlobeGainLin = 2000.0, HalfBeamwidthRad = widenedHalfBeam, SidelobeGainLin = 2.0 },
        };
        FrontEndConfig fe = MakeFeConfig() with { LookDownClutterSigma0Lin = 0.0, BypassCfarThreshold = true };
        // Target at ~0.0699 rad: inside the sqrt(2)-widened 0.0707 rad beam, outside the full-aperture 0.05 rad beam.
        RfTargetDescriptor target = MakeTarget(new Vec3d(5000, 350, 5000), new Vec3d(-250, 0, 0));
        // Transmit pattern is already widened in both cases; only the transient BeamwidthScale widens the receive pattern.
        RfEmission narrowRxTx = tx with { BeamwidthScale = 0.0 };
        RfEmission widenedRxTx = tx with { BeamwidthScale = Math.Sqrt(2.0) };
        Span<RfDetection> det = stackalloc RfDetection[1];
        var rngNarrow = Xoroshiro128Plus.FromSeed(95);
        int nNarrow = FrontEndReceiver.EvaluateRadarTargets([target], [], in narrowRxTx, in rx, in fe,
            new Vec3d(0, 0, 5000), default, new Vec3d(1, 0, 0), 0.0, RfRadarMode.Stt, ref rngNarrow, det);
        Assert.Equal(1, nNarrow);
        double narrowSinr = det[0].SinrLin;
        var rngWide = Xoroshiro128Plus.FromSeed(95);
        int nWide = FrontEndReceiver.EvaluateRadarTargets([target], [], in widenedRxTx, in rx, in fe,
            new Vec3d(0, 0, 5000), default, new Vec3d(1, 0, 0), 0.0, RfRadarMode.Stt, ref rngWide, det);
        Assert.Equal(1, nWide);
        // This geometry sits at 0.0699 rad, just outside the 0.05 rad full-aperture
        // half-beamwidth and just inside the sqrt(2)-widened effective half-beamwidth.
        // The old discontinuous pattern jumped from 2.0 sidelobe to 1000.0 mainlobe here.
        // Under the frozen continuous taper both receive gains are smooth values between
        // the sidelobe floor and mainlobe gain: the narrowed aperture decays as
        // 2000 * 2^-(0.0699/0.05)^2 ~= 516, while the widened effective aperture has half
        // the gain, sqrt(2) the width and evaluates to 1000 * 2^-(theta/(sqrt(2)*0.05))^2
        // ~= 507. Widening therefore stays near unity gain instead of producing a 100x step.
        Vec3d targetDir = SimMath.SafeNormalize(new Vec3d(5000.0, 350.0, 0.0));
        double cosAngle = targetDir.X;
        RfAntennaPattern narrowPattern = rx.Antenna;
        RfReceiverSpec effective = FrontEndReceiver.ComputeEffectiveReceiver(in rx, in widenedRxTx);
        RfAntennaPattern widePattern = effective.Antenna;
        double narrowGain = RfCulling.EvaluateAntennaGainLin(in narrowPattern, cosAngle);
        double wideGain = RfCulling.EvaluateAntennaGainLin(in widePattern, cosAngle);
        Assert.True(narrowGain > rx.Antenna.SidelobeGainLin * 100.0);
        Assert.True(narrowGain < rx.Antenna.MainlobeGainLin);
        Assert.True(wideGain > effective.Antenna.SidelobeGainLin * 100.0);
        Assert.True(wideGain < effective.Antenna.MainlobeGainLin);
        double expectedRatio = wideGain / narrowGain;
        double actualRatio = det[0].SinrLin / narrowSinr;
        // The widened/narrow gain difference is only ~1.7% here, so the tolerance must be
        // much tighter than that: a pipeline regression that ignores BeamwidthScale and
        // reuses the narrow gain for both calls would give actualRatio ~= 1.000 and must fail.
        const double RelativeTolerance = 0.0025;
        Assert.InRange(actualRatio, expectedRatio * (1.0 - RelativeTolerance), expectedRatio * (1.0 + RelativeTolerance));
        Assert.True(actualRatio < 0.995,
            $"Widened smooth receive taper must measurably lower detection SINR versus the narrow aperture (wide SINR {det[0].SinrLin:E3}, narrow {narrowSinr:E3}, expected ratio {expectedRatio:F4}, actual {actualRatio:F5}).");
    }

    [Fact]
    public void EffectiveReceiverAppliesAgileTuningAndPartitionGainScale()
    {
        RfReceiverSpec rx = MakeRadarRx() with { CenterFrequencyHz = 10.0e9, BandwidthHz = 80.0e6 };
        double sqrt2 = Math.Sqrt(2.0);
        RfEmission partitioned = MakeRadarTx(bwHz: 80.0e6) with
        {
            CenterFrequencyHz = 9.985e9,
            BandwidthHz = 8.0e6,
            HopSetSize = 8,
            EccmFlags = RfEccmCapabilities.FrequencyAgility,
            BeamwidthScale = sqrt2,
        };
        RfReceiverSpec effective = FrontEndReceiver.ComputeEffectiveReceiver(in rx, in partitioned);
        Assert.Equal(9.985e9, effective.CenterFrequencyHz);
        Assert.Equal(8.0e6, effective.BandwidthHz);
        Assert.Equal(rx.Antenna.HalfBeamwidthRad * sqrt2, effective.Antenna.HalfBeamwidthRad, 12);
        Assert.Equal(rx.Antenna.MainlobeGainLin * 0.5, effective.Antenna.MainlobeGainLin, 9);
        Assert.Equal(rx.Antenna.SidelobeGainLin * 0.5, effective.Antenna.SidelobeGainLin, 9);

        // Agility flag but inactive hop configuration (HopSetSize<=1) must not retune; a
        // non-partitioned emission keeps the configured pattern.
        RfEmission notAgile = partitioned with { HopSetSize = 1, BeamwidthScale = 0.0 };
        RfReceiverSpec unchanged = FrontEndReceiver.ComputeEffectiveReceiver(in rx, in notAgile);
        Assert.Equal(rx.CenterFrequencyHz, unchanged.CenterFrequencyHz);
        Assert.Equal(rx.BandwidthHz, unchanged.BandwidthHz);
        Assert.Equal(rx.Antenna.MainlobeGainLin, unchanged.Antenna.MainlobeGainLin);
        Assert.Equal(rx.Antenna.HalfBeamwidthRad, unchanged.Antenna.HalfBeamwidthRad);
    }

    [Fact]
    public void EsaPartitionedDwellScalesTwoWayPowerByFractionCubed()
    {
        RfReceiverSpec rx = MakeRadarRx();
        RfEmission full = MakeRadarTx();
        const double fraction = 0.5;
        RfEmission half = full with
        {
            PeakPowerW = full.PeakPowerW * fraction,
            Antenna = new RfAntennaPattern
            {
                MainlobeGainLin = full.Antenna.MainlobeGainLin * fraction,
                HalfBeamwidthRad = full.Antenna.HalfBeamwidthRad * Math.Sqrt(2.0),
                SidelobeGainLin = full.Antenna.SidelobeGainLin,
            },
            BeamwidthScale = Math.Sqrt(2.0),
        };
        FrontEndConfig fe = MakeFeConfig() with { LookDownClutterSigma0Lin = 0.0, BypassCfarThreshold = true };
        RfTargetDescriptor target = MakeTarget(new Vec3d(20_000, 0, 5000), new Vec3d(-250, 0, 0));
        Span<RfDetection> det = stackalloc RfDetection[1];
        var rngFull = Xoroshiro128Plus.FromSeed(96);
        Assert.Equal(1, FrontEndReceiver.EvaluateRadarTargets([target], [], in full, in rx, in fe,
            new Vec3d(0, 0, 5000), default, new Vec3d(1, 0, 0), 0.0, RfRadarMode.Stt, ref rngFull, det));
        double fullSinr = det[0].SinrLin;
        var rngHalf = Xoroshiro128Plus.FromSeed(96);
        Assert.Equal(1, FrontEndReceiver.EvaluateRadarTargets([target], [], in half, in rx, in fe,
            new Vec3d(0, 0, 5000), default, new Vec3d(1, 0, 0), 0.0, RfRadarMode.Stt, ref rngHalf, det));
        double ratio = det[0].SinrLin / fullSinr;
        Assert.Equal(fraction * fraction * fraction, ratio, 9);
    }

    [Fact]
    public void CcmGatesUseMeasuredObservablesNotEmitterDeceptionDiagnostic()
    {
        var ccm = new CcmConfig
        {
            SlbGuardRatioLin = 1.0,
            SlcNullDepthLin = 0.01,
            LeadingEdgeRangeGateM = 150.0,
            RangeRateConsistencyTolMps = 40.0,
            ConicalScanAmSensitivityRad = 0.2,
            CrossEyeAngleScaleRad = 0.1,
            CrossEyePhaseAnomalyTolRad = 0.1,
        };
        var clean = new RfDetection
        {
            Source = EntityHandle.Create(1, 1),
            Target = EntityHandle.Create(2, 1),
            Kind = RfMeasurementKind.Full3D,
            Mask = MeasurementMask.Range | MeasurementMask.Azimuth | MeasurementMask.Elevation | MeasurementMask.Doppler,
            Band = RfBand.X,
            Mode = RfRadarMode.Stt,
            PrfHz = 15_000.0,
            RangeM = 20_000.0,
            DopplerHz = 20_000.0,
            SinrLin = 50.0,
            SnrLin = 50.0,
        };
        Span<RfDetection> one = stackalloc RfDetection[1];
        Span<CcmOutcome> outcomes = stackalloc CcmOutcome[1];
        RfReceiverSpec conRx = MakeRadarRx(tracker: RfAngleTrackerKind.ConicalScan,
            eccm: RfEccmCapabilities.LeadingEdge | RfEccmCapabilities.RangeDopplerConsistency | RfEccmCapabilities.PhaseAnomaly);

        // Emitter-truth diagnostic is populated with large RGPO/VGPO/AM/cross-eye values, but
        // the receiver measured no observables: gates must accept and apply no bias/shift.
        RfDetection contaminatedDiagnostic = clean with
        {
            HasDeception = true,
            Deception = new RfDeceptionParams
            {
                RangeOffsetM = 5000.0,
                DopplerOffsetMps = 1000.0,
                AmModDepth = 0.9,
                CrossEyeGainRatio = 0.95,
                CrossEyePhaseRad = Math.PI,
            },
        };
        one[0] = contaminatedDiagnostic;
        CounterCountermeasureGate.Evaluate(one, in conRx, in ccm, -300.0, 0.0, outcomes);
        Assert.True(outcomes[0].Accepted);
        Assert.Equal(20_000.0, outcomes[0].Detection.RangeM, 9);
        Assert.Equal(20_000.0, outcomes[0].Detection.DopplerHz, 9);
        Assert.Equal(0.0, outcomes[0].InducedAngleBiasRad, 12);

        // Conversely, Deception diagnostic is default/zero, but physical observables are present:
        // gates must reject/bias strictly from the measured observables.
        RfDetection observed = clean with
        {
            HasDeception = true,
            LeadingEdgeOffsetM = 500.0,
            VelocityGateOffsetMps = 120.0,
            ConicalScanAmDepth = 0.8,
            CrossEyeGainRatio = 0.9,
            MonopulseQuadratureAnomalyRad = 0.0,
        };
        one[0] = observed;
        CounterCountermeasureGate.Evaluate(one, in conRx, in ccm, -300.0, 0.0, outcomes);
        Assert.False(outcomes[0].Accepted);
        Assert.Equal(ReasonCode.KinematicGateMismatch, outcomes[0].RejectionReason);

        // Gates are driven by measured observables themselves, even if a caller leaves the
        // legacy HasDeception convenience flag false.
        one[0] = observed with { HasDeception = false };
        CounterCountermeasureGate.Evaluate(one, in conRx, in ccm, -300.0, 0.0, outcomes);
        Assert.False(outcomes[0].Accepted);
        Assert.Equal(ReasonCode.KinematicGateMismatch, outcomes[0].RejectionReason);

        RfDetection velocityOnly = observed with { LeadingEdgeOffsetM = 0.0 };
        one[0] = velocityOnly;
        CounterCountermeasureGate.Evaluate(one, in conRx, in ccm, -300.0, 0.0, outcomes);
        Assert.False(outcomes[0].Accepted);
        Assert.Equal(ReasonCode.KinematicGateMismatch, outcomes[0].RejectionReason);

        // Monopulse is immune to AM; conical-scan angle bias reads measured ConicalScanAmDepth.
        RfDetection amOnly = observed with { LeadingEdgeOffsetM = 0.0, VelocityGateOffsetMps = 0.0, CrossEyeGainRatio = 0.0 };
        one[0] = amOnly;
        RfReceiverSpec conScanRx = MakeRadarRx(tracker: RfAngleTrackerKind.ConicalScan);
        CounterCountermeasureGate.Evaluate(one, in conScanRx, in ccm, -300.0, 0.0, outcomes);
        Assert.True(outcomes[0].Accepted);
        Assert.True(outcomes[0].InducedAngleBiasRad > 0.1);
        RfReceiverSpec monoRx = MakeRadarRx(tracker: RfAngleTrackerKind.Monopulse);
        CounterCountermeasureGate.Evaluate(one, in monoRx, in ccm, -300.0, 0.0, outcomes);
        Assert.True(outcomes[0].Accepted);
        Assert.Equal(0.0, outcomes[0].InducedAngleBiasRad, 12);

        // Cross-eye phase anomaly (Q_anom ~ 0 means phase ~ pi) rejects under PhaseAnomaly + gain>0.7.
        RfDetection crossEyeOnly = observed with { LeadingEdgeOffsetM = 0.0, VelocityGateOffsetMps = 0.0, ConicalScanAmDepth = 0.0 };
        one[0] = crossEyeOnly;
        RfReceiverSpec phaseRx = MakeRadarRx(tracker: RfAngleTrackerKind.Monopulse, eccm: RfEccmCapabilities.PhaseAnomaly);
        CounterCountermeasureGate.Evaluate(one, in phaseRx, in ccm, -300.0, 0.0, outcomes);
        Assert.False(outcomes[0].Accepted);
        Assert.Equal(ReasonCode.SpectralRatioMismatch, outcomes[0].RejectionReason);
        CounterCountermeasureGate.Evaluate(one, in monoRx, in ccm, -300.0, 0.0, outcomes);
        Assert.True(outcomes[0].Accepted);
        Assert.True(Math.Abs(outcomes[0].InducedAngleBiasRad) > 0.01);

        // Equivalent unwrapped anomaly (2*pi ~ 0) still rejects under PhaseAnomaly, and
        // boundary Q_anom = +/-pi is accepted (just outside the 0.1 rad tolerance).
        RfDetection unwrapped = crossEyeOnly with { MonopulseQuadratureAnomalyRad = 2.0 * Math.PI };
        one[0] = unwrapped;
        CounterCountermeasureGate.Evaluate(one, in phaseRx, in ccm, -300.0, 0.0, outcomes);
        Assert.False(outcomes[0].Accepted);
        Assert.Equal(ReasonCode.SpectralRatioMismatch, outcomes[0].RejectionReason);
        RfDetection boundary = crossEyeOnly with { MonopulseQuadratureAnomalyRad = Math.PI };
        one[0] = boundary;
        CounterCountermeasureGate.Evaluate(one, in phaseRx, in ccm, -300.0, 0.0, outcomes);
        Assert.True(outcomes[0].Accepted);
        Assert.True(outcomes[0].InducedAngleBiasRad > 0.0);
    }

    [Fact]
    public void CcmPerDetectionGuardsDoNotBlankOrMisGateUnrelatedDetections()
    {
        var ccm = new CcmConfig
        {
            SlbGuardRatioLin = 1.0,
            SlcNullDepthLin = 0.01,
            LeadingEdgeRangeGateM = 150.0,
            RangeRateConsistencyTolMps = 40.0,
            ConicalScanAmSensitivityRad = 0.2,
            CrossEyeAngleScaleRad = 0.1,
            CrossEyePhaseAnomalyTolRad = 0.1,
        };
        RfReceiverSpec rx = MakeRadarRx(eccm: RfEccmCapabilities.SidelobeBlanking | RfEccmCapabilities.RangeDopplerConsistency);
        var clean = new RfDetection
        {
            Source = EntityHandle.Create(1, 1),
            Kind = RfMeasurementKind.Full3D,
            Mask = MeasurementMask.Range | MeasurementMask.Azimuth | MeasurementMask.Elevation | MeasurementMask.Doppler,
            Band = RfBand.X,
            Mode = RfRadarMode.Stt,
            PrfHz = 15_000.0,
            RangeM = 20_000.0,
            DopplerHz = 20_000.0,
            SinrLin = 50.0,
            SnrLin = 50.0,
        };

        // SLB: only the detection whose own auxiliary guard ratio trips is blanked; the
        // mainlobe target in the same dwell (guard ratio 0.2) remains accepted.
        RfDetection trip = clean with { Target = EntityHandle.Create(2, 1), AuxGuardPowerRatioLin = 2.0 };
        RfDetection main = clean with { Target = EntityHandle.Create(3, 1), AuxGuardPowerRatioLin = 0.2 };
        RfDetection[] pair = [trip, main];
        CcmOutcome[] outcomes = new CcmOutcome[2];
        Assert.Equal(2, CounterCountermeasureGate.Evaluate(pair, in rx, in ccm, outcomes));
        Assert.False(outcomes[0].Accepted);
        Assert.Equal(ReasonCode.SpectralRatioMismatch, outcomes[0].RejectionReason);
        Assert.True(outcomes[1].Accepted);
        Assert.Equal(ReasonCode.None, outcomes[1].RejectionReason);

        // Legacy batch-scalar overload still applies one guard ratio to every detection
        // (both blanked here); it is retained only for backward compatibility.
        Span<CcmOutcome> legacyOut = stackalloc CcmOutcome[2];
        CounterCountermeasureGate.Evaluate(pair, in rx, in ccm, expectedTrackRangeRateMps: 0.0, auxGuardPowerRatioLin: 2.0, legacyOut);
        Assert.False(legacyOut[0].Accepted);
        Assert.False(legacyOut[1].Accepted);

        // VGPO consistency: identical measured range-rate (-180 m/s with +120 m/s walk-off)
        // is rejected for the detection expecting -300 m/s but accepted for another target
        // whose own expected rate is -180 m/s; a detection without an expected rate skips
        // the consistency rejection yet still gets the VGPO Doppler shift.
        RfDetection walkOff = clean with { Target = EntityHandle.Create(4, 1), VelocityGateOffsetMps = 120.0 };
        RfDetection expectsMismatch = walkOff with { ExpectedTrackRangeRateMps = -300.0, HasExpectedTrackRangeRate = true };
        RfDetection expectsMatch = walkOff with { Target = EntityHandle.Create(5, 1), ExpectedTrackRangeRateMps = -180.0, HasExpectedTrackRangeRate = true };
        RfDetection noExpectation = walkOff with { Target = EntityHandle.Create(6, 1), HasExpectedTrackRangeRate = false };
        RfDetection[] three = [expectsMismatch, expectsMatch, noExpectation];
        CcmOutcome[] threeOut = new CcmOutcome[3];
        CounterCountermeasureGate.Evaluate(three, in rx, in ccm, threeOut);
        Assert.False(threeOut[0].Accepted);
        Assert.Equal(ReasonCode.KinematicGateMismatch, threeOut[0].RejectionReason);
        Assert.True(threeOut[1].Accepted);
        double expectedShiftHz = (-2.0 * 120.0) / (RfMath.SpeedOfLightMps / rx.CenterFrequencyHz);
        Assert.Equal(20_000.0 + expectedShiftHz, threeOut[1].Detection.DopplerHz, 9);
        Assert.True(threeOut[2].Accepted);
        Assert.Equal(20_000.0 + expectedShiftHz, threeOut[2].Detection.DopplerHz, 9);

        // Per-detection guard validation is upfront/atomic before any outcome mutation.
        RfDetection badGuard = clean with { Target = EntityHandle.Create(7, 1), AuxGuardPowerRatioLin = -1.0 };
        RfDetection[] badPair = [clean, badGuard];
        CcmOutcome[] badOut = new CcmOutcome[2];
        Assert.Throws<ArgumentOutOfRangeException>(() => CounterCountermeasureGate.Evaluate(badPair, in rx, in ccm, badOut));
        Assert.Equal(default, badOut[0]);
        RfDetection badRate = clean with { Target = EntityHandle.Create(8, 1), ExpectedTrackRangeRateMps = double.NaN, HasExpectedTrackRangeRate = true };
        Assert.Throws<ArgumentOutOfRangeException>(() => CounterCountermeasureGate.Evaluate([badRate], in rx, in ccm, new CcmOutcome[1]));
    }

    [Fact]
    public void RwrOneWayInterceptUsesEmitterBeamPatternTowardReceiver()
    {
        RfReceiverSpec rwrRx = MakeRadarRx() with
        {
            Role = RfReceiverRole.OneWayIntercept,
            Passband = RfBand.X,
            Coherence = RfCoherenceMode.NonCoherent,
            CenterFrequencyHz = 10.0e9,
            BandwidthHz = 2.0e9,
            NoiseFigureLin = 4.0,
            MinDetectableSignalW = 1e-20,
            Antenna = new RfAntennaPattern { MainlobeGainLin = 4.0, HalfBeamwidthRad = Math.PI, SidelobeGainLin = 4.0 },
        };
        RfEmission mainBeam = MakeRadarTx(peakPowerW: 1000.0) with
        {
            PositionM = new Vec3d(10_000, 0, 5000),
            BeamDirection = new Vec3d(-1, 0, 0), // aimed at the RWR at origin
            Antenna = new RfAntennaPattern { MainlobeGainLin = 1000.0, HalfBeamwidthRad = 0.1, SidelobeGainLin = 10.0 },
        };
        RfEmission sideBeam = mainBeam with { BeamDirection = new Vec3d(1, 0, 0) };
        RfEmission missingAim = mainBeam with { BeamDirection = default };
        FrontEndConfig fe = MakeFeConfig();
        var rwrPos = new Vec3d(0, 0, 5000);
        Span<RfDetection> det = stackalloc RfDetection[1];
        var rngMain = Xoroshiro128Plus.FromSeed(101);
        Assert.Equal(1, FrontEndReceiver.EvaluateRwrEsm([mainBeam], in rwrRx, in fe, rwrPos, ref rngMain, det));
        double mainSinr = det[0].SinrLin;
        var rngSide = Xoroshiro128Plus.FromSeed(102);
        Assert.Equal(1, FrontEndReceiver.EvaluateRwrEsm([sideBeam], in rwrRx, in fe, rwrPos, ref rngSide, det));
        double sideSinr = det[0].SinrLin;
        Assert.Equal(100.0, mainSinr / sideSinr, 9);
        var rngMissing = Xoroshiro128Plus.FromSeed(103);
        Assert.Equal(1, FrontEndReceiver.EvaluateRwrEsm([missingAim], in rwrRx, in fe, rwrPos, ref rngMissing, det));
        Assert.Equal(sideSinr, det[0].SinrLin, 12);
    }

    [Fact]
    public void RwrDirectionalReceiverUsesBoresightPatternForIntercept()
    {
        RfReceiverSpec rwrRx = MakeRadarRx() with
        {
            Role = RfReceiverRole.OneWayIntercept,
            Passband = RfBand.X,
            Coherence = RfCoherenceMode.NonCoherent,
            CenterFrequencyHz = 10.0e9,
            BandwidthHz = 2.0e9,
            NoiseFigureLin = 4.0,
            MinDetectableSignalW = 1e-20,
            Antenna = new RfAntennaPattern { MainlobeGainLin = 100.0, HalfBeamwidthRad = 0.1, SidelobeGainLin = 1.0 },
        };
        RfEmission aimedEmitter = MakeRadarTx(peakPowerW: 1000.0) with
        {
            PositionM = new Vec3d(10_000, 0, 2500),
            BeamDirection = new Vec3d(-1, 0, 0.25), // aimed at the RWR at (0,0,5000)
        };
        FrontEndConfig fe = MakeFeConfig();
        var rwrPos = new Vec3d(0, 0, 5000);
        Span<RfDetection> det = stackalloc RfDetection[1];
        Vec3d boresightAtEmitter = SimMath.SafeNormalize(new Vec3d(10_000, 0, -2500));
        var rngOn = Xoroshiro128Plus.FromSeed(111);
        Assert.Equal(1, FrontEndReceiver.EvaluateRwrEsm([aimedEmitter], in rwrRx, in fe, rwrPos, boresightAtEmitter, ref rngOn, det));
        double onAxisSinr = det[0].SinrLin;
        Vec3d boresightAway = new(0, 1, 0);
        var rngOff = Xoroshiro128Plus.FromSeed(112);
        Assert.Equal(1, FrontEndReceiver.EvaluateRwrEsm([aimedEmitter], in rwrRx, in fe, rwrPos, boresightAway, ref rngOff, det));
        double offAxisSinr = det[0].SinrLin;
        Assert.Equal(100.0, onAxisSinr / offAxisSinr, 9);
    }

    [Fact]
    public void RwrElevationCoverageRejectsBlindConeAndSupportsAzimuthOnlyReceiver()
    {
        RfReceiverSpec rwrRx = MakeRadarRx() with
        {
            Role = RfReceiverRole.OneWayIntercept,
            Passband = RfBand.X,
            Coherence = RfCoherenceMode.NonCoherent,
            CenterFrequencyHz = 10.0e9,
            BandwidthHz = 2.0e9,
            NoiseFigureLin = 4.0,
            MinDetectableSignalW = 1e-20,
            Antenna = new RfAntennaPattern { MainlobeGainLin = 4.0, HalfBeamwidthRad = Math.PI, SidelobeGainLin = 4.0 },
        };
        var emitterPos = new Vec3d(10_000, 0, 6000);
        var rwrPos = new Vec3d(0, 0, 5000);
        RfEmission emitter = MakeRadarTx(peakPowerW: 1000.0) with
        {
            PositionM = emitterPos,
            BeamDirection = SimMath.SafeNormalize(new Vec3d(-10_000, 0, 1000)),
        };
        Vec3d boresight = SimMath.SafeNormalize(new Vec3d(10_000, 0, 1000));
        Vec3d up = new(0, 0, 1);
        FrontEndConfig fe = MakeFeConfig();
        Span<RfDetection> det = stackalloc RfDetection[1];

        // Emitter arrival elevation is atan2(1000,10000) ~= +0.09967 rad: outside a +/-0.05 rad cone.
        var narrow = new RwrCoverage(-0.05, 0.05, HasElevationMeasurement: true);
        var rngNarrow = Xoroshiro128Plus.FromSeed(121);
        Assert.Equal(0, FrontEndReceiver.EvaluateRwrEsm([emitter], in rwrRx, in fe, rwrPos, boresight, up, in narrow, ref rngNarrow, det));

        var wide = new RwrCoverage(-0.2, 0.2, HasElevationMeasurement: true);
        var rngWide = Xoroshiro128Plus.FromSeed(121);
        Assert.Equal(1, FrontEndReceiver.EvaluateRwrEsm([emitter], in rwrRx, in fe, rwrPos, boresight, up, in wide, ref rngWide, det));
        Assert.True((det[0].Mask & MeasurementMask.Elevation) != 0);
        Assert.NotEqual(0.0, det[0].ElRad);

        // Receiver rolled upside down (up = -Z): local elevation is -0.09967 rad. An asymmetric
        // ventral/dorsal cone [-0.2, +0.05] accepts it on -Z but rejects the upright arrival.
        var asymmetric = new RwrCoverage(-0.2, 0.05, HasElevationMeasurement: true);
        var rngUp = Xoroshiro128Plus.FromSeed(122);
        Assert.Equal(0, FrontEndReceiver.EvaluateRwrEsm([emitter], in rwrRx, in fe, rwrPos, boresight, up, in asymmetric, ref rngUp, det));
        var rngDown = Xoroshiro128Plus.FromSeed(122);
        Assert.Equal(1, FrontEndReceiver.EvaluateRwrEsm([emitter], in rwrRx, in fe, rwrPos, boresight, new Vec3d(0, 0, -1), in asymmetric, ref rngDown, det));

        // Azimuth-only 4-quadrant receiver ignores elevation-cone limits and reports no elevation.
        var azimuthOnly = new RwrCoverage(-0.05, 0.05, HasElevationMeasurement: false);
        var rngAz = Xoroshiro128Plus.FromSeed(123);
        Assert.Equal(1, FrontEndReceiver.EvaluateRwrEsm([emitter], in rwrRx, in fe, rwrPos, boresight, up, in azimuthOnly, ref rngAz, det));
        Assert.Equal(MeasurementMask.Azimuth, det[0].Mask & (MeasurementMask.Azimuth | MeasurementMask.Elevation));
        Assert.Equal(0.0, det[0].ElRad);

        Assert.Throws<ArgumentOutOfRangeException>(() => new RwrCoverage(0.2, -0.2, true).Validate());
        Assert.Throws<ArgumentOutOfRangeException>(() => new RwrCoverage(-0.2, 2.0, true).Validate());
    }

    [Fact]
    public void RwrMeasurementQualityAddsSeededIfmErrorsWhileIdealMatchesTruth()
    {
        RfReceiverSpec rwrRx = MakeRadarRx() with
        {
            Role = RfReceiverRole.OneWayIntercept,
            Passband = RfBand.X,
            Coherence = RfCoherenceMode.NonCoherent,
            CenterFrequencyHz = 10.0e9,
            BandwidthHz = 2.0e9,
            NoiseFigureLin = 4.0,
            MinDetectableSignalW = 1e-20,
            Antenna = new RfAntennaPattern { MainlobeGainLin = 4.0, HalfBeamwidthRad = Math.PI, SidelobeGainLin = 4.0 },
        };
        var rwrPos = new Vec3d(0, 0, 5000);
        RfEmission emitter = MakeRadarTx(peakPowerW: 1000.0) with
        {
            PositionM = new Vec3d(10_000, 0, 5000),
            BeamDirection = new Vec3d(-1, 0, 0),
        };
        Vec3d boresight = new(1, 0, 0);
        Vec3d up = new(0, 0, 1);
        FrontEndConfig fe = MakeFeConfig();
        Span<RfDetection> detIdeal = stackalloc RfDetection[1];
        var rngIdeal = Xoroshiro128Plus.FromSeed(130);
        Assert.Equal(1, FrontEndReceiver.EvaluateRwrEsm([emitter], in rwrRx, in fe, rwrPos, boresight, up,
            RwrCoverage.FullSphere, RwrMeasurementQuality.Ideal, ref rngIdeal, detIdeal));
        Assert.Equal(10.0e9, detIdeal[0].CenterFrequencyHz, 6);
        Assert.Equal(2.0e6, detIdeal[0].BandwidthHz, 6);
        Assert.Equal(15_000.0, detIdeal[0].PrfHz, 6);

        // Ideal-quality full overload consumes no extra RNG draws: same seed as the legacy
        // boresight-only overload yields identical detection fields.
        Span<RfDetection> detLegacy = stackalloc RfDetection[1];
        var rngLegacy = Xoroshiro128Plus.FromSeed(130);
        Assert.Equal(1, FrontEndReceiver.EvaluateRwrEsm([emitter], in rwrRx, in fe, rwrPos, boresight, ref rngLegacy, detLegacy));
        Assert.Equal(detIdeal[0], detLegacy[0]);

        var noisy = new RwrMeasurementQuality(2.0e6, 0.05, 0.02);
        noisy.Validate();
        Span<RfDetection> detNoisyA = stackalloc RfDetection[1];
        var rngNoisyA = Xoroshiro128Plus.FromSeed(131);
        Assert.Equal(1, FrontEndReceiver.EvaluateRwrEsm([emitter], in rwrRx, in fe, rwrPos, boresight, up,
            RwrCoverage.FullSphere, noisy, ref rngNoisyA, detNoisyA));
        RfDetection measured = detNoisyA[0];
        Assert.NotEqual(10.0e9, measured.CenterFrequencyHz);
        Assert.InRange(Math.Abs(measured.CenterFrequencyHz - 10.0e9), 1.0, 6.0 * 2.0e6);
        Assert.NotEqual(2.0e6, measured.BandwidthHz);
        Assert.InRange(measured.BandwidthHz, 2.0e6 * (1.0 - 6.0 * 0.05), 2.0e6 * (1.0 + 6.0 * 0.05));
        Assert.NotEqual(15_000.0, measured.PrfHz);
        Assert.InRange(measured.PrfHz, 15_000.0 * (1.0 - 6.0 * 0.02), 15_000.0 * (1.0 + 6.0 * 0.02));

        // Same seed is deterministic; a different seed produces a different measured tuple.
        Span<RfDetection> detRepeat = stackalloc RfDetection[1];
        var rngRepeat = Xoroshiro128Plus.FromSeed(131);
        Assert.Equal(1, FrontEndReceiver.EvaluateRwrEsm([emitter], in rwrRx, in fe, rwrPos, boresight, up,
            RwrCoverage.FullSphere, noisy, ref rngRepeat, detRepeat));
        Assert.Equal(measured, detRepeat[0]);
        Span<RfDetection> detOther = stackalloc RfDetection[1];
        var rngOther = Xoroshiro128Plus.FromSeed(132);
        Assert.Equal(1, FrontEndReceiver.EvaluateRwrEsm([emitter], in rwrRx, in fe, rwrPos, boresight, up,
            RwrCoverage.FullSphere, noisy, ref rngOther, detOther));
        Assert.True(detOther[0].CenterFrequencyHz != measured.CenterFrequencyHz ||
                    detOther[0].BandwidthHz != measured.BandwidthHz ||
                    detOther[0].PrfHz != measured.PrfHz);

        Assert.Throws<ArgumentOutOfRangeException>(() => new RwrMeasurementQuality(-1.0, 0.0, 0.0).Validate());
        Assert.Throws<ArgumentOutOfRangeException>(() => new RwrMeasurementQuality(0.0, double.NaN, 0.0).Validate());
        Assert.Throws<ArgumentOutOfRangeException>(() => new RwrMeasurementQuality(0.0, 1.0, 0.0).Validate());
        Assert.Throws<ArgumentOutOfRangeException>(() => new RwrMeasurementQuality(0.0, 0.0, 1.0).Validate());
        Assert.Throws<ArgumentOutOfRangeException>(() => new RwrMeasurementQuality(1.0e12 + 1.0, 0.0, 0.0).Validate());
    }

    [Fact]
    public void RwrMeasurementQualityFlowsIntoEwJammerLatchAndReEmission()
    {
        RfReceiverSpec ewRx = MakeRadarRx() with
        {
            Role = RfReceiverRole.OneWayIntercept,
            Passband = RfBand.X,
            Coherence = RfCoherenceMode.NonCoherent,
            CenterFrequencyHz = 10.0e9,
            BandwidthHz = 2.0e9,
            NoiseFigureLin = 4.0,
            MinDetectableSignalW = 1e-20,
            Antenna = new RfAntennaPattern { MainlobeGainLin = 4.0, HalfBeamwidthRad = Math.PI, SidelobeGainLin = 4.0 },
        };
        RfEmission threat = MakeRadarTx(peakPowerW: 1000.0) with
        {
            PositionM = new Vec3d(10_000, 0, 5000),
            BeamDirection = new Vec3d(-1, 0, 0),
        };
        FrontEndConfig fe = MakeFeConfig();
        var quality = new RwrMeasurementQuality(2.0e6, 0.05, 0.02);
        Span<RfDetection> det = stackalloc RfDetection[1];
        var rng = Xoroshiro128Plus.FromSeed(135);
        Assert.Equal(1, FrontEndReceiver.EvaluateRwrEsm([threat], in ewRx, in fe, default, new Vec3d(1, 0, 0), new Vec3d(0, 0, 1),
            RwrCoverage.FullSphere, quality, ref rng, det));
        Assert.NotEqual(10.0e9, det[0].CenterFrequencyHz);
        Assert.NotEqual(2.0e6, det[0].BandwidthHz);

        var waveform = new WaveformConfig
        {
            Band = RfBand.X,
            WaveformKind = RfWaveformKind.DrfmRepeater,
            Coherence = RfCoherenceMode.CoherentPulseDoppler,
            PrfRegime = RfPrfRegime.Mprf,
            Polarization = RfPolarization.Horizontal,
            CenterFrequencyHz = 10.0e9,
            BandwidthHz = 2.0e6,
            PrfHz = 15_000.0,
            PulseWidthS = 2e-6,
            PeakPowerW = 1000.0,
            SystemLossLin = 1.2,
            Deception = new RfDeceptionParams { AmModDepth = 0.25 },
        };
        var jammer = new EwJammerParams
        {
            CaptureTimeS = 0.1,
            RangeWalkOffRateMps = 80.0,
            VelocityWalkOffRateMps2 = 20.0,
            MaxRangeOffsetM = 1500.0,
            MaxVelocityOffsetMps = 250.0,
            DumpDurationS = 0.2,
        };
        var pod = new EwPodDefinition(in ewRx, in waveform, in jammer, quality);
        var state = new EwJammerState();
        EwJammerKernel.Step(in pod, det, default, 1.0 / 120.0, ref state);
        Assert.Equal(EwJammerPhase.Capture, state.Phase);
        Assert.Equal(det[0].CenterFrequencyHz, state.LatchedCenterFreqHz, 9);
        Assert.Equal(det[0].BandwidthHz, state.LatchedBandwidthHz, 9);
        Assert.NotEqual(10.0e9, state.LatchedCenterFreqHz);
        Assert.NotEqual(2.0e6, state.LatchedBandwidthHz);
        Assert.True(EwJammerKernel.TryBuildEmission(in pod, in state, EntityHandle.Create(9, 1), default, default, 1.0 / 120.0, out RfEmission reEmitted));
        Assert.Equal(state.LatchedCenterFreqHz, reEmitted.CenterFrequencyHz, 9);
        Assert.Equal(state.LatchedBandwidthHz, reEmitted.BandwidthHz, 9);
        Assert.NotEqual(10.0e9, reEmitted.CenterFrequencyHz);
        Assert.NotEqual(2.0e6, reEmitted.BandwidthHz);
    }

    [Fact]
    public void EwJammerLatchingIgnoresDetectionIdentityAndUsesMeasuredRfBearing()
    {
        RfReceiverSpec ewRx = MakeRadarRx() with
        {
            Role = RfReceiverRole.OneWayIntercept,
            Passband = RfBand.X,
            Coherence = RfCoherenceMode.NonCoherent,
            CenterFrequencyHz = 10.0e9,
            BandwidthHz = 2.0e9,
            NoiseFigureLin = 4.0,
            MinDetectableSignalW = 1e-20,
            Antenna = new RfAntennaPattern { MainlobeGainLin = 4.0, HalfBeamwidthRad = Math.PI, SidelobeGainLin = 4.0 },
        };
        var waveform = new WaveformConfig
        {
            Band = RfBand.X,
            WaveformKind = RfWaveformKind.DrfmRepeater,
            Coherence = RfCoherenceMode.CoherentPulseDoppler,
            PrfRegime = RfPrfRegime.Mprf,
            CenterFrequencyHz = 10.0e9,
            BandwidthHz = 2.0e6,
            PrfHz = 15_000.0,
            PulseWidthS = 2e-6,
            PeakPowerW = 1000.0,
            SystemLossLin = 1.2,
        };
        var jammer = new EwJammerParams
        {
            CaptureTimeS = 0.1,
            RangeWalkOffRateMps = 80.0,
            VelocityWalkOffRateMps2 = 20.0,
            MaxRangeOffsetM = 1500.0,
            MaxVelocityOffsetMps = 250.0,
            DumpDurationS = 0.2,
        };
        var pod = new EwPodDefinition(in ewRx, in waveform, in jammer);
        RfDetection perSource = new()
        {
            Source = EntityHandle.Create(41, 3),
            Target = EntityHandle.Create(42, 1),
            Kind = RfMeasurementKind.AngleOnlyStrobe,
            Mask = MeasurementMask.Azimuth | MeasurementMask.Elevation,
            Band = RfBand.X,
            CenterFrequencyHz = 10.05e9,
            BandwidthHz = 3.0e6,
            PrfHz = 14_700.0,
            AzRad = 0.2,
            ElRad = -0.1,
            SinrLin = 10.0,
            SnrLin = 10.0,
        };
        RfDetection otherSource = perSource with { Source = EntityHandle.Create(99, 7), Target = default };
        var stateA = new EwJammerState();
        var stateB = new EwJammerState();
        EwJammerKernel.Step(in pod, [perSource], default, 1.0 / 120.0, ref stateA);
        EwJammerKernel.Step(in pod, [otherSource], default, 1.0 / 120.0, ref stateB);
        Assert.Equal(EwJammerPhase.Capture, stateA.Phase);
        Assert.Equal(10.05e9, stateA.LatchedCenterFreqHz, 6);
        Assert.Equal(3.0e6, stateA.LatchedBandwidthHz, 6);
        // Different emitter/target handles with identical measured RF/bearing produce identical
        // EW state: identity is neither stored nor used by the jammer kernel.
        Assert.Equal(stateA, stateB);
        Assert.True(EwJammerKernel.TryBuildEmission(in pod, in stateA, EntityHandle.Create(41, 3), default, default, 1.0 / 120.0, out RfEmission emission));
        Assert.Equal(10.05e9, emission.CenterFrequencyHz, 6);
        Assert.Equal(3.0e6, emission.BandwidthHz, 6);
        var dir = emission.BeamDirection;
        Assert.Equal(Math.Cos(0.2) * Math.Cos(-0.1), dir.X, 9);
        Assert.Equal(Math.Sin(0.2) * Math.Cos(-0.1), dir.Y, 9);
        Assert.Equal(Math.Sin(-0.1), dir.Z, 9);
    }

    [Fact]
    public void NctrRequiresExplicitCapabilityCoherenceAndTargetClass()
    {
        FrontEndConfig fe = MakeFeConfig() with { LookDownClutterSigma0Lin = 0.0, BypassCfarThreshold = true };
        RfEmission narrowTx = MakeRadarTx();
        RfEmission wideTx = MakeRadarTx(peakPowerW: 100_000.0, bwHz: 200e6);
        RfEmission nonCohNarrowTx = narrowTx with { Coherence = RfCoherenceMode.NonCoherent, WaveformKind = RfWaveformKind.NonCoherentPulse };
        RfEmission nonCohWideTx = wideTx with { Coherence = RfCoherenceMode.NonCoherent, WaveformKind = RfWaveformKind.NonCoherentPulse };
        RfReceiverSpec rxJem = MakeRadarRx(eccm: RfEccmCapabilities.NctrJetEngineModulation);
        RfReceiverSpec rxHrr = MakeRadarRx(eccm: RfEccmCapabilities.NctrHighRangeResolution) with { BandwidthHz = 200e6 };
        RfReceiverSpec rxNone = MakeRadarRx();
        RfReceiverSpec rxWideNone = MakeRadarRx() with { BandwidthHz = 200e6 };
        RfTargetDescriptor target = MakeTarget(new Vec3d(20_000, 0, 5000), new Vec3d(-300, 0, 0));

        NctrKind Eval(RfReceiverSpec receiver, RfEmission emission, RfTargetPropulsionKind kind, int seed)
        {
            RfTargetDescriptor classified = target with { PropulsionKind = kind };
            var rng = Xoroshiro128Plus.FromSeed((ulong)seed);
            Span<RfDetection> det = stackalloc RfDetection[1];
            int count = FrontEndReceiver.EvaluateRadarTargets([classified], [], in emission, in receiver, in fe,
                new Vec3d(0, 0, 5000), new Vec3d(200, 0, 0), new Vec3d(1, 0, 0), 0.0, RfRadarMode.Tws, ref rng, det);
            Assert.Equal(1, count);
            return det[0].Nctr;
        }

        // JEM: capability + coherent pulse-Doppler + jet target + nose/tail aspect.
        Assert.Equal(NctrKind.JetEngineModulation, Eval(rxJem, narrowTx, RfTargetPropulsionKind.Jet, 201));
        Assert.Equal(NctrKind.None, Eval(rxNone, narrowTx, RfTargetPropulsionKind.Jet, 201));
        RfReceiverSpec rxJemNonCoh = rxJem with { Coherence = RfCoherenceMode.NonCoherent };
        Assert.Equal(NctrKind.None, Eval(rxJemNonCoh, nonCohNarrowTx, RfTargetPropulsionKind.Jet, 201));
        Assert.Equal(NctrKind.None, Eval(rxJem, narrowTx, RfTargetPropulsionKind.PistonPropeller, 201));
        Assert.Equal(NctrKind.None, Eval(rxJem, narrowTx, RfTargetPropulsionKind.Missile, 201));
        Assert.Equal(NctrKind.None, Eval(rxJem, narrowTx, RfTargetPropulsionKind.Chaff, 201));
        Assert.Equal(NctrKind.None, Eval(rxJem, narrowTx, RfTargetPropulsionKind.None, 201));
        Assert.Equal(NctrKind.None, Eval(rxJem, narrowTx, RfTargetPropulsionKind.Unknown, 201));

        // HRR: capability + coherent + >=100 MHz bandwidth + propelled aircraft target.
        Assert.Equal(NctrKind.HighRangeResolution, Eval(rxHrr, wideTx, RfTargetPropulsionKind.Jet, 202));
        Assert.Equal(NctrKind.HighRangeResolution, Eval(rxHrr, wideTx, RfTargetPropulsionKind.PistonPropeller, 202));
        Assert.Equal(NctrKind.None, Eval(rxHrr, wideTx, RfTargetPropulsionKind.Missile, 202));
        Assert.Equal(NctrKind.None, Eval(rxHrr, wideTx, RfTargetPropulsionKind.Chaff, 202));
        Assert.Equal(NctrKind.None, Eval(rxHrr, wideTx, RfTargetPropulsionKind.None, 202));
        Assert.Equal(NctrKind.None, Eval(rxHrr, wideTx, RfTargetPropulsionKind.Unknown, 202));
        Assert.Equal(NctrKind.None, Eval(rxWideNone, wideTx, RfTargetPropulsionKind.Jet, 202));
        RfReceiverSpec rxHrrNonCoh = rxHrr with { Coherence = RfCoherenceMode.NonCoherent };
        Assert.Equal(NctrKind.None, Eval(rxHrrNonCoh, nonCohWideTx, RfTargetPropulsionKind.Jet, 202));
        // Narrowband sets never yield HRR even with the HRR capability.
        RfReceiverSpec rxHrrNarrow = rxHrr with { BandwidthHz = 2.0e6 };
        Assert.Equal(NctrKind.None, Eval(rxHrrNarrow, narrowTx, RfTargetPropulsionKind.Jet, 202));
    }

    [Fact]
    public void EwPodLimitsGateFieldOfViewLookThroughHoldTimeoutAndTxAntenna()
    {
        RfReceiverSpec ewRx = MakeRadarRx() with
        {
            Role = RfReceiverRole.OneWayIntercept,
            Passband = RfBand.X,
            Coherence = RfCoherenceMode.NonCoherent,
            CenterFrequencyHz = 10.0e9,
            BandwidthHz = 2.0e9,
            NoiseFigureLin = 4.0,
            MinDetectableSignalW = 1e-20,
            Antenna = new RfAntennaPattern { MainlobeGainLin = 4.0, HalfBeamwidthRad = Math.PI, SidelobeGainLin = 4.0 },
        };
        var waveform = new WaveformConfig
        {
            Band = RfBand.X,
            WaveformKind = RfWaveformKind.DrfmRepeater,
            Coherence = RfCoherenceMode.CoherentPulseDoppler,
            PrfRegime = RfPrfRegime.Mprf,
            CenterFrequencyHz = 10.0e9,
            BandwidthHz = 2.0e6,
            PrfHz = 15_000.0,
            PulseWidthS = 2e-6,
            PeakPowerW = 1000.0,
            SystemLossLin = 1.2,
        };
        var jammer = new EwJammerParams
        {
            CaptureTimeS = 0.1,
            RangeWalkOffRateMps = 80.0,
            VelocityWalkOffRateMps2 = 20.0,
            MaxRangeOffsetM = 1500.0,
            MaxVelocityOffsetMps = 250.0,
            DumpDurationS = 0.2,
        };
        var legacy = new EwPodDefinition(in ewRx, in waveform, in jammer);
        Assert.Equal(Math.PI, legacy.Limits.FieldOfViewHalfAngleRad, 12);
        Assert.True(legacy.Limits.ReceiveWhileTransmitting);
        Assert.Equal(0.5, legacy.Limits.HoldTimeoutS, 12);
        Assert.Equal(ewRx.Antenna, legacy.Limits.TxAntenna);

        var txAntenna = new RfAntennaPattern { MainlobeGainLin = 80.0, SidelobeGainLin = 1.5, HalfBeamwidthRad = 0.2 };
        var limits = new EwPodLimits(0.3, ReceiveWhileTransmitting: false, HoldTimeoutS: 0.05, txAntenna);
        var restricted = new EwPodDefinition(in ewRx, in waveform, in jammer, RwrMeasurementQuality.Ideal, limits);
        RfDetection inFov = new()
        {
            Kind = RfMeasurementKind.AngleOnlyStrobe,
            Mask = MeasurementMask.Azimuth | MeasurementMask.Elevation,
            Band = RfBand.X,
            CenterFrequencyHz = 10.05e9,
            BandwidthHz = 3.0e6,
            PrfHz = 14_700.0,
            AzRad = 0.1,
            ElRad = 0.0,
            SinrLin = 10.0,
            SnrLin = 10.0,
        };
        RfDetection outsideFov = inFov with { AzRad = 0.8 };
        Vec3d podForward = new(1, 0, 0);

        // In-FOR arrival latches; an out-of-FOR arrival alone never enters Capture.
        var inState = new EwJammerState();
        EwJammerKernel.Step(in restricted, [inFov], default, 1.0 / 120.0, ref inState, podForward);
        Assert.Equal(EwJammerPhase.Capture, inState.Phase);
        Assert.Equal(10.05e9, inState.LatchedCenterFreqHz, 6);
        var outState = new EwJammerState();
        EwJammerKernel.Step(in restricted, [outsideFov], default, 1.0 / 120.0, ref outState, podForward);
        Assert.Equal(EwJammerPhase.Idle, outState.Phase);
        Assert.Throws<ArgumentOutOfRangeException>(() =>
        {
            var missingBoresight = new EwJammerState();
            EwJammerKernel.Step(in restricted, [inFov], default, 1.0 / 120.0, ref missingBoresight);
        });
        Assert.Throws<ArgumentOutOfRangeException>(() =>
        {
            var nanBoresight = new EwJammerState();
            EwJammerKernel.Step(in restricted, [inFov], default, 1.0 / 120.0, ref nanBoresight, new Vec3d(double.NaN, 0, 0));
        });
        Assert.Throws<ArgumentOutOfRangeException>(() =>
        {
            var infiniteBoresight = new EwJammerState();
            EwJammerKernel.Step(in restricted, [inFov], default, 1.0 / 120.0, ref infiniteBoresight, new Vec3d(double.PositiveInfinity, 0, 0));
        });

        // No look-through: while emitting (Capture/WalkOff) the pod cannot refresh its latch.
        RfDetection updatedIntercept = inFov with { CenterFrequencyHz = 10.2e9, SinrLin = 20.0 };
        EwJammerKernel.Step(in restricted, [updatedIntercept], default, 1.0 / 120.0, ref inState, podForward);
        Assert.Equal(EwJammerPhase.Capture, inState.Phase);
        Assert.Equal(10.05e9, inState.LatchedCenterFreqHz, 6);
        var legacyState = new EwJammerState();
        EwJammerKernel.Step(in legacy, [inFov], default, 1.0 / 120.0, ref legacyState);
        EwJammerKernel.Step(in legacy, [updatedIntercept], default, 1.0 / 120.0, ref legacyState);
        Assert.Equal(EwJammerPhase.Capture, legacyState.Phase);
        Assert.Equal(10.2e9, legacyState.LatchedCenterFreqHz, 6);

        // Configurable hold timeout: 0.05 s drops before the legacy 0.5 s hold / 0.1 s Capture phase ends.
        EwJammerKernel.Step(in restricted, [], default, 0.06, ref inState, podForward);
        Assert.Equal(EwJammerPhase.Idle, inState.Phase);
        EwJammerKernel.Step(in legacy, [], default, 0.06, ref legacyState);
        Assert.Equal(EwJammerPhase.Capture, legacyState.Phase);

        // Separate Tx antenna applies to emission only; receiver pattern is untouched.
        var txState = new EwJammerState();
        EwJammerKernel.Step(in restricted, [inFov], default, 1.0 / 120.0, ref txState, podForward);
        Assert.True(EwJammerKernel.TryBuildEmission(in restricted, in txState, EntityHandle.Create(9, 1), default, default, 1.0 / 120.0, out RfEmission txEmission));
        Assert.Equal(txAntenna, txEmission.Antenna);
        Assert.NotEqual(ewRx.Antenna, txEmission.Antenna);
        Assert.True(EwJammerKernel.TryBuildEmission(in legacy, in legacyState, EntityHandle.Create(9, 1), default, default, 1.0 / 120.0, out RfEmission legacyEmission));
        Assert.Equal(ewRx.Antenna, legacyEmission.Antenna);

        // Own-ship sensor error applied to emission inputs reaches the jammer emission output
        // (the world passes error-corrected pod position/velocity into TryBuildEmission).
        var emitError = new OwnShipSensorError(new Vec3d(125.0, -30.0, 8.0), new Vec3d(12.0, 0.0, 0.0), default);
        Vec3d errorPos = new(2000.0, 1000.0, 5000.0);
        Vec3d errorVel = new(210.0, 0.0, 0.0);
        Quatd errorRot = new(0, 0, 0, 1);
        OwnShipSensorError.Apply(in emitError, ref errorPos, ref errorVel, ref errorRot);
        Assert.True(EwJammerKernel.TryBuildEmission(in restricted, in txState, EntityHandle.Create(9, 1), errorPos, errorVel, 1.0 / 120.0, out RfEmission errorEmission));
        Assert.Equal(2125.0, errorEmission.PositionM.X, 12);
        Assert.Equal(970.0, errorEmission.PositionM.Y, 12);
        Assert.Equal(5008.0, errorEmission.PositionM.Z, 12);
        Assert.Equal(222.0, errorEmission.VelocityMps.X, 12);
        Assert.Equal(0.0, errorEmission.VelocityMps.Y, 12);
        Assert.Equal(0.0, errorEmission.VelocityMps.Z, 12);

        Assert.Throws<ArgumentOutOfRangeException>(() => new EwPodLimits(0.0, true, 0.5, ewRx.Antenna).Validate());
        Assert.Throws<ArgumentOutOfRangeException>(() => new EwPodLimits(Math.PI + 0.1, true, 0.5, ewRx.Antenna).Validate());
        Assert.Throws<ArgumentOutOfRangeException>(() => new EwPodLimits(1.0, true, -0.1, ewRx.Antenna).Validate());
    }
}
