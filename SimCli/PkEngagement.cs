using System;
using SimCore;
using SimCore.Contracts;

namespace SimCli;

/// <summary>Result of a single deterministic Monte Carlo trial.</summary>
public readonly struct PkTrialOutcome
{
    public PkTrialOutcome(bool kill, bool tracked, double posErrorM, double velErrorMps)
    {
        Kill = kill;
        Tracked = tracked;
        PosErrorM = posErrorM;
        VelErrorMps = velErrorMps;
    }

    /// <summary>True when a terminal fire-control solution on the aircraft met both accuracy tolerances.</summary>
    public bool Kill { get; }

    /// <summary>True when any Firm/Coasting track on the aircraft existed at evaluation time.</summary>
    public bool Tracked { get; }

    /// <summary>Position error of the best terminal track on the aircraft (NaN when untracked).</summary>
    public double PosErrorM { get; }

    /// <summary>Velocity error of the best terminal track on the aircraft (NaN when untracked).</summary>
    public double VelErrorMps { get; }
}

/// <summary>Clear-sky flat terrain for the RF culling funnel (no terrain occlusion in the Pk matrix).</summary>
internal sealed class PkFlatTerrain : ITerrainService
{
    public TerrainRayHit RaycastLos(Vec3d originM, Vec3d targetM) => new()
    {
        Occluded = false,
        HitPosM = targetM,
        HitNormal = new Vec3d(0.0, 0.0, 1.0),
        HitDistanceM = 0.0,
        MaterialId = SurfaceMaterialId.SoilDryFlat,
    };

    public SurfaceSample SampleSurface(double xM, double yM) => new()
    {
        HeightM = 0.0,
        Normal = new Vec3d(0.0, 0.0, 1.0),
        MaterialId = SurfaceMaterialId.SoilDryFlat,
        LocalRoughnessSigmaHM = 0.0,
    };
}

/// <summary>
/// Zero-allocation per-trial engagement engine for one Pk scenario. Every dwell composes the real kernels:
/// <list type="bullet">
/// <item>chaff substep: <see cref="BallisticDynamics"/> cloud states + range/Doppler in-cell aggregation;</item>
/// <item>radar dwell: <see cref="WaveformEmitter.Emit"/> -&gt; <see cref="RfCulling.FilterTargets"/> / <see cref="RfCulling.FilterEmissions"/>
///   -&gt; <see cref="FrontEndReceiver.EvaluateRadarTargets"/> -&gt; <see cref="CounterCountermeasureGate.Evaluate"/>
///   -&gt; <see cref="TrackerAndFusion.Step"/>;</item>
/// <item>EW substep: RWR cull -&gt; <see cref="FrontEndReceiver.EvaluateRwrEsm"/> -&gt; <see cref="EwJammerKernel.Step"/>
///   -&gt; <see cref="EwJammerKernel.TryBuildEmission"/> (one-dwell causal delay into the next radar dwell bus).</item>
/// </list>
/// All buffers are owned by the workspace and reused across trials; measured substeps must allocate 0 managed bytes.
/// </summary>
internal sealed class PkEngagement
{
    private const int MaxTargets = 2;
    private const int MaxBusEmissions = 2;
    private const int MaxDetections = 4;
    private const int MaxTracks = 16;
    private const int MaxChaffElements = 64;

    private static readonly EntityHandle RadarHandle = EntityHandle.Create(1, 1);
    private static readonly EntityHandle TargetHandle = EntityHandle.Create(2, 1);
    private static readonly EntityHandle SojHandle = EntityHandle.Create(90, 1);
    private static readonly RcsProfile TargetRcs = new() { NoseRcsM2 = 5.0, BeamRcsM2 = 15.0, TailRcsM2 = 8.0 };
    private const double TargetLengthM = 15.0;

    private readonly PkRadarKind radarKind;
    private readonly PkEcmKind ecmKind;
    private readonly Vec3d radarPosM;
    private readonly Vec3d targetStartM;
    private readonly Vec3d targetVelMps;
    private readonly bool chaffEnabled;
    private readonly bool ewEnabled;
    private readonly bool sojEnabled;

    // Radar / receiver / gate configuration (immutable per scenario).
    private readonly ApertureConfig radarAperture;
    private readonly WaveformConfig radarWaveform;
    private readonly RfReceiverSpec radarRx;
    private readonly FrontEndConfig frontEndBase;
    private readonly CcmConfig ccmConfig;
    private readonly TrackerConfig trackerConfig;
    private readonly EwPodDefinition ewPod;
    private readonly RfReceiverSpec rwrRx;
    private ScheduledDwell radarDwell;

    // Chaff corridor (real BallisticDynamics clouds, one released per update period).
    private readonly BallisticDefinition chaffDefinition;
    private readonly BallisticSetup chaffSetup;
    private readonly BallisticState[] chaffStates = new BallisticState[MaxChaffElements];
    private int chaffCount;
    private double chaffInCellRcsM2;
    private readonly ChaffCloudDescriptor[] chaffDescriptors = new ChaffCloudDescriptor[MaxChaffElements];
    private readonly double[] inCellRcsScratch = new double[MaxTargets];
    private readonly int[] resolvedChaffScratch = new int[MaxChaffElements];

    // Stand-off jammer emission on the radar receive bus.
    private readonly RfEmission sojEmission;

    // Reused buffers (allocated once per scenario, never inside a measured substep).
    private readonly PkFlatTerrain terrain = new();
    private readonly RfTargetDescriptor[] targetPool = new RfTargetDescriptor[MaxTargets];
    private readonly RfTargetDescriptor[] filteredTargets = new RfTargetDescriptor[MaxTargets];
    private readonly int[] survivingTargetIndices = new int[MaxTargets];
    private readonly RfEmission[] jamBus = new RfEmission[MaxBusEmissions];
    private readonly RfEmission[] filteredBus = new RfEmission[MaxBusEmissions];
    private readonly int[] survivingBusIndices = new int[MaxBusEmissions];
    private readonly RfEmission[] rwrRadarBus = new RfEmission[1];
    private readonly RfEmission[] rwrSurvivingEmissions = new RfEmission[MaxBusEmissions];
    private readonly int[] rwrSurvivingIndices = new int[MaxBusEmissions];
    private readonly RfDetection[] detectionScratch = new RfDetection[MaxDetections];
    private readonly RfDetection[] rwrInterceptScratch = new RfDetection[MaxDetections];
    private readonly CcmOutcome[] outcomeScratch = new CcmOutcome[MaxDetections];
    private readonly TrackSlot[] tracks = new TrackSlot[MaxTracks];

    // Per-trial mutable state.
    private Xoroshiro128Plus rng;
    private EwJammerState ewState;
    private uint nextTrackId;
    private int jamBusCount;

    // Measured allocation counters (reset before the measured pass).
    public long RadarDwellSubsteps { get; private set; }
    public long RadarDwellAllocBytes { get; private set; }
    public long EwrEwSubsteps { get; private set; }
    public long EwrEwAllocBytes { get; private set; }
    public long ChaffSubsteps { get; private set; }
    public long ChaffAllocBytes { get; private set; }

    /// <summary>Largest in-cell chaff RCS fed to <see cref="FrontEndReceiver"/> in the most recent trial (m^2).</summary>
    public double MaxChaffInCellRcsM2 { get; private set; }

    public PkEngagement(PkScenario scenario)
    {
        radarKind = scenario.Radar;
        ecmKind = scenario.Ecm;
        radarPosM = scenario.RadarPosM;
        targetStartM = scenario.TargetStartM;
        targetVelMps = scenario.TargetVelMps;
        chaffEnabled = ecmKind == PkEcmKind.ChaffCorridor;
        ewEnabled = ecmKind is PkEcmKind.DrfmRgpo or PkEcmKind.DrfmVgpo;
        sojEnabled = ecmKind == PkEcmKind.StandOffNoise;

        bool coherent = radarKind == PkRadarKind.CoherentMprf;
        var antenna = new RfAntennaPattern
        {
            MainlobeGainLin = PkModel.RadarAntennaGainLin,
            HalfBeamwidthRad = PkModel.RadarAntennaHalfBeamwidthRad,
            SidelobeGainLin = PkModel.RadarSidelobeGainLin,
        };

        radarAperture = new ApertureConfig
        {
            Steering = coherent ? RfSteeringKind.Esa : RfSteeringKind.Msa,
            AngleTracker = RfAngleTrackerKind.Monopulse,
            Antenna = antenna,
            AzimuthHalfWidthRad = 1.0,
            ElevationHalfWidthRad = 0.5,
            BarCount = 1,
            MechanicalSlewRateRadps = 2.0,
            DwellBudgetSPerSec = 1.0,
            TotalTrModules = 1000,
            NominalDwellS = PkModel.RadarDwellS,
            RamDwellS = 0.002,
            SearchRateHz = 15.0,
            TrackRateHz = 30.0,
            TerminalSttRateHz = 60.0,
        };
        radarWaveform = new WaveformConfig
        {
            Band = RfBand.X,
            WaveformKind = coherent ? RfWaveformKind.PulseDopplerMprf : RfWaveformKind.NonCoherentPulse,
            Coherence = coherent ? RfCoherenceMode.CoherentPulseDoppler : RfCoherenceMode.NonCoherent,
            PrfRegime = coherent ? RfPrfRegime.Mprf : RfPrfRegime.Lprf,
            Polarization = RfPolarization.Horizontal,
            EccmFlags = scenario.Eccm,
            CenterFrequencyHz = PkModel.RadarFrequencyHz,
            BandwidthHz = PkModel.RadarBandwidthHz,
            PrfHz = coherent ? PkModel.RadarPrfHz : 10_000.0,
            PulseWidthS = PkModel.RadarPulseWidthS,
            HopSetSize = 4,
            PeakPowerW = PkModel.RadarPeakPowerW,
            SystemLossLin = PkModel.RadarSystemLossLin,
            Deception = default,
        };
        radarRx = new RfReceiverSpec
        {
            Role = RfReceiverRole.TwoWayRadar,
            Passband = RfBand.X,
            Coherence = coherent ? RfCoherenceMode.CoherentPulseDoppler : RfCoherenceMode.NonCoherent,
            AngleTracker = RfAngleTrackerKind.Monopulse,
            Steering = coherent ? RfSteeringKind.Esa : RfSteeringKind.Msa,
            Polarization = RfPolarization.Horizontal,
            EccmFlags = scenario.Eccm,
            CenterFrequencyHz = PkModel.RadarFrequencyHz,
            BandwidthHz = PkModel.RadarBandwidthHz,
            NoiseFigureLin = PkModel.RadarNoiseFigureLin,
            MinDetectableSignalW = PkModel.RadarMinDetectableSignalW,
            SystemLossLin = PkModel.RadarSystemLossLin,
            Antenna = antenna,
        };
        frontEndBase = new FrontEndConfig
        {
            FalseAlarmProbabilityPfa = PkModel.FalseAlarmProbabilityPfa,
            CfarReferenceCellsHalfN = PkModel.CfarReferenceCellsHalfN,
            NonCoherentIntegrationsN = 1,
            MlcNotchHalfWidthMps = PkModel.MlcNotchHalfWidthMps,
            BlindSpeedHalfWidthMps = 15.0,
            MonopulseSlopeKm = PkModel.MonopulseSlopeKm,
            GlintFactor = PkModel.GlintFactor,
            LookDownClutterSigma0Lin = scenario.ClutterSigma0Lin,
            ChaffInCellRcsM2 = 0.0,
            OriginAltitudeM = 0.0,
        };
        ccmConfig = new CcmConfig
        {
            SlbGuardRatioLin = PkModel.CcmSlbGuardRatioLin,
            SlcNullDepthLin = PkModel.CcmSlcNullDepthLin,
            LeadingEdgeRangeGateM = PkModel.CcmLeadingEdgeRangeGateM,
            RangeRateConsistencyTolMps = PkModel.CcmRangeRateConsistencyTolMps,
            ConicalScanAmSensitivityRad = PkModel.CcmConicalScanAmSensitivityRad,
            CrossEyeAngleScaleRad = PkModel.CcmCrossEyeAngleScaleRad,
            CrossEyePhaseAnomalyTolRad = PkModel.CcmCrossEyePhaseAnomalyTolRad,
            BypassCcmGates = false,
        };
        trackerConfig = new TrackerConfig
        {
            InitM = PkModel.TrackerInitM,
            InitN = PkModel.TrackerInitN,
            CoastThresholdS = PkModel.TrackerCoastThresholdS,
            DropThresholdS = PkModel.TrackerDropThresholdS,
            GateGamma = PkModel.TrackerGateGamma,
            DefaultAngleRangeM = PkModel.TrackerDefaultAngleRangeM,
            AccelDecayTauS = PkModel.TrackerAccelDecayTauS,
            Imm = new ImmModelParams
            {
                CvProcessNoiseM2ps3 = PkModel.TrackerCvProcessNoiseM2ps3,
                CaProcessNoiseM2ps5 = PkModel.TrackerCaProcessNoiseM2ps5,
                TransitionCvToCv = PkModel.TrackerCvToCv,
                TransitionCaToCa = PkModel.TrackerCaToCa,
                InitialVelSigmaMps = PkModel.TrackerInitialVelSigmaMps,
                InitialAccelSigmaMps2 = PkModel.TrackerInitialAccelSigmaMps2,
            },
        };

        // The EW pod is only stepped for DRFM scenarios; non-DRFM rows carry an inert pod definition.
        ewPod = PkEwPod.Create(ecmKind == PkEcmKind.DrfmVgpo ? PkEcmKind.DrfmVgpo : PkEcmKind.DrfmRgpo);
        rwrRx = ewPod.Receiver;

        radarDwell = new ScheduledDwell
        {
            Target = TargetHandle,
            Mode = RfRadarMode.Stt,
            BeamDirectionWorld = new Vec3d(1.0, 0.0, 0.0),
            AzimuthLocalRad = 0.0,
            ElevationLocalRad = 0.0,
            DwellS = PkModel.RadarDwellS,
            AllocatedTrFraction = 1.0,
            EffectiveGainLin = PkModel.RadarAntennaGainLin,
        };

        targetPool[0] = new RfTargetDescriptor
        {
            Target = TargetHandle,
            PositionM = targetStartM,
            VelocityMps = targetVelMps,
            BodyToWorld = scenario.TargetBodyToWorld,
            Rcs = TargetRcs,
            PhysicalLengthM = TargetLengthM,
            SwerlingCase = 1,
            PropulsionKind = RfTargetPropulsionKind.Jet,
        };

        chaffDefinition = PkChaff.CreateDefinition();
        chaffSetup = new BallisticSetup(chaffDefinition, PkChaff.CreateAtmosphere(), "pk-chaff", "pk-atmosphere");

        sojEmission = sojEnabled ? PkSoj.BuildEmission(radarPosM, SojHandle) : default;
    }

    public void ResetCounters()
    {
        RadarDwellSubsteps = 0;
        RadarDwellAllocBytes = 0;
        EwrEwSubsteps = 0;
        EwrEwAllocBytes = 0;
        ChaffSubsteps = 0;
        ChaffAllocBytes = 0;
    }

    /// <summary>Runs one independent, fixed-seed trial. Allocates no managed memory after the first warm-up trial.</summary>
    public PkTrialOutcome RunTrial(ulong trialSeed, in PkRunOptions options)
    {
        rng = Xoroshiro128Plus.FromSeed(trialSeed);
        Array.Clear(tracks, 0, tracks.Length);
        nextTrackId = 1;
        ewState = default;
        chaffCount = 0;
        chaffInCellRcsM2 = 0.0;
        MaxChaffInCellRcsM2 = 0.0;
        jamBusCount = 0;
        if (sojEnabled)
        {
            jamBus[0] = sojEmission;
            jamBusCount = 1;
        }

        const double halfPeriodS = 0.5 * PkModel.DwellPeriodS;
        for (int k = 0; k < PkModel.DwellCount; k++)
        {
            double t = (k + 1) * PkModel.DwellPeriodS;
            var targetPos = new Vec3d(
                targetStartM.X + (targetVelMps.X * t),
                targetStartM.Y + (targetVelMps.Y * t),
                targetStartM.Z + (targetVelMps.Z * t));

            // 1. Chaff corridor substep: advance real 3-DOF clouds and derive the in-cell chaff RCS input.
            if (chaffEnabled)
            {
                long c0 = GC.GetAllocatedBytesForCurrentThread();
                UpdateChaff(t, halfPeriodS);
                FillChaffDescriptors();
                targetPool[0] = targetPool[0] with { PositionM = targetPos };
                var chaffCell = new ChaffCellSpec
                {
                    RadarPosM = radarPosM,
                    WavelengthM = RfMath.SpeedOfLightMps / PkModel.RadarFrequencyHz,
                    RangeHalfWidthM = PkModel.ChaffRangeCellHalfWidthM,
                    AngleHalfWidthRad = Math.PI,
                    DopplerHalfWidthHz = PkModel.ChaffDopplerCellHalfWidthHz,
                    HasDoppler = radarKind == PkRadarKind.CoherentMprf,
                    Band = RfBand.X,
                    CoherentIntegrationTimeS = PkModel.RadarDwellS,
                };
                _ = ChaffObscuration.PartitionInCellRcsM2(
                    targetPool.AsSpan(0, 1),
                    chaffDescriptors.AsSpan(0, chaffCount),
                    in chaffCell,
                    inCellRcsScratch.AsSpan(0, 1),
                    resolvedChaffScratch);
                chaffInCellRcsM2 = inCellRcsScratch[0];
                targetPool[0] = targetPool[0] with { InCellChaffRcsM2 = chaffInCellRcsM2 };
                if (chaffInCellRcsM2 > MaxChaffInCellRcsM2)
                {
                    MaxChaffInCellRcsM2 = chaffInCellRcsM2;
                }

                long c1 = GC.GetAllocatedBytesForCurrentThread();
                ChaffAllocBytes += c1 - c0;
                ChaffSubsteps++;
            }

            // 2. Radar dwell substep: emit -> cull -> receive -> CCM gate -> track.
            long r0 = GC.GetAllocatedBytesForCurrentThread();
            Vec3d boresight = SimMath.SafeNormalize(new Vec3d(
                targetPos.X - radarPosM.X, targetPos.Y - radarPosM.Y, targetPos.Z - radarPosM.Z));
            radarDwell = radarDwell with { BeamDirectionWorld = boresight };
            WaveformEmitter.Emit(in radarAperture, in radarWaveform, in radarDwell, RadarHandle, radarPosM, default, out RfEmission radarTx);
            targetPool[0] = targetPool[0] with { PositionM = targetPos };

            int targetCount = RfCulling.FilterTargets(
                targetPool.AsSpan(0, 1), in radarTx, in radarRx, radarPosM, boresight, terrain, survivingTargetIndices, out _);
            int filteredTargetCount = 0;
            for (int i = 0; i < targetCount; i++)
            {
                filteredTargets[filteredTargetCount++] = targetPool[survivingTargetIndices[i]];
            }

            int filteredBusCount = 0;
            if (jamBusCount > 0)
            {
                int busCount = RfCulling.FilterEmissions(
                    jamBus.AsSpan(0, jamBusCount), in radarRx, radarPosM, boresight, terrain, survivingBusIndices, out _);
                for (int i = 0; i < busCount; i++)
                {
                    filteredBus[filteredBusCount++] = jamBus[survivingBusIndices[i]];
                }
            }

            // In-cell chaff now rides on the aircraft target descriptor; the legacy scalar stays 0.
            FrontEndConfig frontEnd = frontEndBase;
            int detectionCount = FrontEndReceiver.EvaluateRadarTargets(
                filteredTargets.AsSpan(0, filteredTargetCount),
                filteredBus.AsSpan(0, filteredBusCount),
                in radarTx,
                in radarRx,
                in frontEnd,
                radarPosM,
                default,
                boresight,
                0.0,
                RfRadarMode.Stt,
                chaffDescriptors.AsSpan(0, chaffCount),
                ref rng,
                detectionScratch);
            double expectedRangeRateMps = ResolveExpectedTrackRangeRate(t);
            for (int d = 0; d < detectionCount; d++)
            {
                detectionScratch[d] = detectionScratch[d] with
                {
                    ExpectedTrackRangeRateMps = expectedRangeRateMps,
                    HasExpectedTrackRangeRate = true,
                };
            }
            int outcomeCount = CounterCountermeasureGate.Evaluate(
                detectionScratch.AsSpan(0, detectionCount),
                in radarRx,
                in ccmConfig,
                outcomeScratch);
            TrackerAndFusion.Step(
                tracks,
                outcomeScratch.AsSpan(0, outcomeCount),
                t,
                radarPosM,
                default,
                radarRx.CenterFrequencyHz,
                in trackerConfig,
                ref nextTrackId);
            long r1 = GC.GetAllocatedBytesForCurrentThread();
            RadarDwellAllocBytes += r1 - r0;
            RadarDwellSubsteps++;

            // 3. EW substep: RWR intercept of the radar emission -> jammer state -> next dwell's DRFM emission.
            if (ewEnabled)
            {
                long e0 = GC.GetAllocatedBytesForCurrentThread();
                rwrRadarBus[0] = radarTx;
                int rwrCount = RfCulling.FilterEmissions(
                    rwrRadarBus.AsSpan(0, 1), in rwrRx, targetPos, boresight, terrain, rwrSurvivingIndices, out _);
                for (int i = 0; i < rwrCount; i++)
                {
                    rwrSurvivingEmissions[i] = rwrRadarBus[rwrSurvivingIndices[i]];
                }

                int interceptCount = FrontEndReceiver.EvaluateRwrEsm(
                    rwrSurvivingEmissions.AsSpan(0, rwrCount),
                    in rwrRx,
                    in frontEndBase,
                    targetPos,
                    boresight,
                    ref rng,
                    rwrInterceptScratch);
                for (int i = 0; i < interceptCount; i++)
                {
                    rwrInterceptScratch[i] = rwrInterceptScratch[i] with { Source = default, Target = default };
                }

                EwJammerKernel.Step(
                    ewPod,
                    rwrInterceptScratch.AsSpan(0, interceptCount),
                    targetPos,
                    PkModel.DwellPeriodS,
                    ref ewState);
                if (EwJammerKernel.TryBuildEmission(
                        ewPod, in ewState, TargetHandle, targetPos, targetVelMps, PkModel.DwellPeriodS, out RfEmission jam))
                {
                    jamBus[0] = jam;
                    jamBusCount = 1;
                }
                else
                {
                    jamBusCount = 0;
                }

                long e1 = GC.GetAllocatedBytesForCurrentThread();
                EwrEwAllocBytes += e1 - e0;
                EwrEwSubsteps++;
            }
        }

        double tEnd = PkModel.EngagementEndS;
        var trueEnd = new Vec3d(
            targetStartM.X + (targetVelMps.X * tEnd),
            targetStartM.Y + (targetVelMps.Y * tEnd),
            targetStartM.Z + (targetVelMps.Z * tEnd));
        return EvaluateTerminal(trueEnd, tEnd, options.LethalRadiusM, options.MaxVelocityErrorMps);
    }

    private void UpdateChaff(double t, double halfPeriodS)
    {
        // Advance clouds released on earlier updates by one full update period.
        for (int i = 0; i < chaffCount; i++)
        {
            chaffStates[i] = BallisticDynamics.Step(chaffSetup, in chaffStates[i], t, PkModel.DwellPeriodS);
        }

        // Release a fresh cloud at the target's mid-update position/velocity and age it by half an update,
        // so the radar never observes chaff that is exactly co-moving with the aircraft.
        double releaseTimeS = t - halfPeriodS;
        var releasePos = new Vec3d(
            targetStartM.X + (targetVelMps.X * releaseTimeS),
            targetStartM.Y + (targetVelMps.Y * releaseTimeS),
            targetStartM.Z + (targetVelMps.Z * releaseTimeS));
        var initial = new BallisticState(releasePos, targetVelMps, 0.0, true, chaffDefinition.EvaluateIntensity(0.0));
        BallisticState fresh = BallisticDynamics.Prepare(chaffDefinition, in initial, applyDispersion: false, ref rng);
        // Fine-stepped release: cloud area (and drag) blooms during this half update period.
        const double releaseStepS = PkChaff.ReleaseAgeS / PkChaff.ReleaseBloomSubsteps;
        for (int s = 0; s < PkChaff.ReleaseBloomSubsteps; s++)
        {
            fresh = BallisticDynamics.Step(chaffSetup, in fresh, t, releaseStepS);
        }

        if (chaffCount >= chaffStates.Length)
        {
            throw new InvalidOperationException("Chaff corridor capacity exceeded.");
        }

        chaffStates[chaffCount++] = fresh;
    }

    /// <summary>
    /// Projects the Pk corridor clouds into the shared <see cref="ChaffCloudDescriptor"/> form. PkChaff carries no
    /// <c>chaff_obscuration</c> block, so radius/extinction/resonance/spread stay 0 and path extinction is exactly
    /// unity while the bloomed RCS <c>PeakRcsM2 * Intensity</c> feeds the shared in-cell partition helper.
    /// </summary>
    private void FillChaffDescriptors()
    {
        double peakRcsM2 = chaffDefinition.PeakRcsM2!.Value;
        for (int i = 0; i < chaffCount; i++)
        {
            ref readonly BallisticState cloud = ref chaffStates[i];
            chaffDescriptors[i] = new ChaffCloudDescriptor
            {
                PositionM = cloud.PositionM,
                VelocityMps = cloud.VelocityMps,
                EffectiveRcsM2 = cloud.Active && cloud.Intensity > 0.0 ? peakRcsM2 * cloud.Intensity : 0.0,
            };
        }
    }

    private double ResolveExpectedTrackRangeRate(double currentTimeS)
    {
        // The designated fire-control track is the aircraft track with the smallest TrackId (first acquired).
        uint bestTrackId = uint.MaxValue;
        for (int i = 0; i < tracks.Length; i++)
        {
            ref readonly TrackSlot trk = ref tracks[i];
            if (trk.TrackId == 0 || trk.LastTargetHint != TargetHandle ||
                trk.State is not (TrackLifecycleState.Firm or TrackLifecycleState.Coasting))
            {
                continue;
            }

            if (trk.TrackId < bestTrackId)
            {
                bestTrackId = trk.TrackId;
            }
        }

        if (bestTrackId == uint.MaxValue)
        {
            return 0.0;
        }

        OrdnanceTrackEstimate estimate = TrackerAndFusion.QueryOrdnanceTrackEstimate(tracks, bestTrackId, currentTimeS, in trackerConfig);
        if (!estimate.Valid)
        {
            return 0.0;
        }

        Vec3d los = new(estimate.PositionM.X - radarPosM.X, estimate.PositionM.Y - radarPosM.Y, estimate.PositionM.Z - radarPosM.Z);
        double distance = Math.Sqrt((los.X * los.X) + (los.Y * los.Y) + (los.Z * los.Z));
        if (distance <= 1e-6)
        {
            return 0.0;
        }

        return ((los.X * estimate.VelocityMps.X) + (los.Y * estimate.VelocityMps.Y) + (los.Z * estimate.VelocityMps.Z)) / distance;
    }

    private PkTrialOutcome EvaluateTerminal(Vec3d truePosM, double tEnd, double lethalRadiusM, double maxVelocityErrorMps)
    {
        // Only the designated fire-control track (smallest TrackId still Firm/Coasting on the aircraft) counts.
        // Additional tracks spawned on a walked-off return cannot rescue the designated solution.
        uint designatedTrackId = uint.MaxValue;
        for (int i = 0; i < tracks.Length; i++)
        {
            ref readonly TrackSlot trk = ref tracks[i];
            if (trk.TrackId == 0 || trk.LastTargetHint != TargetHandle ||
                trk.State is not (TrackLifecycleState.Firm or TrackLifecycleState.Coasting))
            {
                continue;
            }

            if (trk.TrackId < designatedTrackId)
            {
                designatedTrackId = trk.TrackId;
            }
        }

        if (designatedTrackId == uint.MaxValue)
        {
            return new PkTrialOutcome(false, false, double.NaN, double.NaN);
        }

        OrdnanceTrackEstimate estimate = TrackerAndFusion.QueryOrdnanceTrackEstimate(tracks, designatedTrackId, tEnd, in trackerConfig);
        if (!estimate.Valid)
        {
            return new PkTrialOutcome(false, false, double.NaN, double.NaN);
        }

        double posErrorM = Distance(estimate.PositionM, truePosM);
        double velErrorMps = Distance(estimate.VelocityMps, targetVelMps);
        bool kill = posErrorM <= lethalRadiusM && velErrorMps <= maxVelocityErrorMps;
        return new PkTrialOutcome(kill, tracked: true, posErrorM, velErrorMps);
    }

    private static double Distance(Vec3d a, Vec3d b)
    {
        double dx = a.X - b.X;
        double dy = a.Y - b.Y;
        double dz = a.Z - b.Z;
        return Math.Sqrt((dx * dx) + (dy * dy) + (dz * dz));
    }
}
