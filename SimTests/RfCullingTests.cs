using System;
using SimCore;
using SimCore.Contracts;
using Xunit;

namespace SimTests;

public sealed class RfCullingTests
{
    private sealed class CountingTerrainService : ITerrainService
    {
        private readonly bool _occlude;
        public int RaycastCalls { get; private set; }

        public CountingTerrainService(bool occlude = false)
        {
            _occlude = occlude;
        }

        public TerrainRayHit RaycastLos(Vec3d originM, Vec3d targetM)
        {
            RaycastCalls++;
            return new TerrainRayHit
            {
                Occluded = _occlude,
                HitPosM = targetM,
                HitNormal = new Vec3d(0, 0, 1),
                HitDistanceM = 100.0,
                MaterialId = SurfaceMaterialId.RockMountain,
            };
        }

        public SurfaceSample SampleSurface(double xM, double yM) => new()
        {
            HeightM = 0.0,
            Normal = new Vec3d(0, 0, 1),
            MaterialId = SurfaceMaterialId.Grassland,
            LocalRoughnessSigmaHM = 0.1,
        };
    }

    private static RfEmission MakeEmission(
        RfBand band,
        RfWaveformKind kind,
        Vec3d pos,
        double freqHz,
        double bwHz,
        double peakPowerW,
        double mainGainLin = 1.0,
        double sidelobeGainLin = 0.0,
        double sysLossLin = 1.0) => new()
        {
            Band = band,
            WaveformKind = kind,
            PositionM = pos,
            CenterFrequencyHz = freqHz,
            BandwidthHz = bwHz,
            PeakPowerW = peakPowerW,
            SystemLossLin = sysLossLin,
            Antenna = new RfAntennaPattern
            {
                MainlobeGainLin = mainGainLin,
                HalfBeamwidthRad = Math.PI,
                SidelobeGainLin = sidelobeGainLin,
            },
        };

    [Fact]
    public void RfMathMatchesAnalyticalReferenceEquations()
    {
        // 1. 4/3-Earth RF horizon (EffectiveEarthRadiusM = 8_495_000.0) and negative-height clamping
        double re = 8_495_000.0;
        double expectedHorizon = Math.Sqrt(2.0 * re * 100.0) + Math.Sqrt(2.0 * re * 10_000.0);
        Assert.Equal(expectedHorizon, RfMath.ComputeRadioHorizonM(100.0, 10_000.0), 6);
        Assert.Equal(Math.Sqrt(2.0 * re * 100.0), RfMath.ComputeRadioHorizonM(100.0, -50.0), 6);

        // 2. ITU-R P.676 atmospheric attenuation peaks at 60 GHz O2, decays with altitude, caps at 300 dB
        double gamma10 = RfMath.ComputeSpecificAttenuationDbPerKm(10e9, 0.0);
        double gamma22 = RfMath.ComputeSpecificAttenuationDbPerKm(22.2e9, 0.0);
        double gamma60 = RfMath.ComputeSpecificAttenuationDbPerKm(60e9, 0.0);
        double gamma60High = RfMath.ComputeSpecificAttenuationDbPerKm(60e9, 10_000.0);
        Assert.True(gamma22 > gamma10);
        Assert.True(gamma60 > gamma22);
        Assert.True(gamma60High < gamma60);
        double atmTwoWay = RfMath.ComputeAtmosphericLossLin(10_000.0, 10e9, 0.0, twoWay: true);
        Assert.Equal(Math.Pow(10.0, 0.1 * (2.0 * gamma10 * 10.0)), atmTwoWay, 9);
        Assert.Equal(1e30, RfMath.ComputeAtmosphericLossLin(1_000_000.0, 60e9, 0.0, twoWay: true), 1);

        // 3. 1-way (R^-2), 2-way monostatic (R^-4), and asymmetric bistatic (R_tx^2 * R_rx^2)
        double wavelength = RfMath.SpeedOfLightMps / 10e9;
        double pr1Way = RfMath.ComputeOneWayReceivedPowerW(1000.0, 100.0, 10.0, wavelength, 10_000.0, 2.0);
        double expected1Way = (1000.0 * 100.0 * 10.0 * wavelength * wavelength) /
                              (Math.Pow(4.0 * Math.PI * 10_000.0, 2) * 2.0);
        Assert.True(Math.Abs(pr1Way - expected1Way) <= 1e-12 * expected1Way);

        double pr2Way = RfMath.ComputeTwoWayReceivedPowerW(1000.0, 100.0, 100.0, wavelength, 5.0, 10_000.0, 2.0);
        double expected2Way = (1000.0 * 100.0 * 100.0 * wavelength * wavelength * 5.0) /
                              (Math.Pow(4.0 * Math.PI, 3) * Math.Pow(10_000.0, 4) * 2.0);
        Assert.True(Math.Abs(pr2Way - expected2Way) <= 1e-12 * expected2Way);

        // Asymmetric bistatic: R_tx = 10 km, R_rx = 20 km
        double prBistaticAsym = RfMath.ComputeBistaticReceivedPowerW(
            1000.0, 100.0, 50.0, wavelength, 5.0,
            new Vec3d(0, 0, 1000), new Vec3d(10_000, 0, 1000), new Vec3d(30_000, 0, 1000), 2.0);
        double expectedBistaticAsym = (1000.0 * 100.0 * 50.0 * wavelength * wavelength * 5.0) /
                                      (Math.Pow(4.0 * Math.PI, 3) * (10_000.0 * 10_000.0) * (20_000.0 * 20_000.0) * 2.0);
        Assert.True(Math.Abs(prBistaticAsym - expectedBistaticAsym) <= 1e-12 * expectedBistaticAsym);

        // 4. Thermal noise floor N0 = kB * T0 * Fn * Bn
        double n0 = RfMath.ComputeThermalNoisePowerW(noiseFigureLin: 2.0, bandwidthHz: 1e6);
        double expectedN0 = 1.380649e-23 * 290.0 * 2.0 * 1e6;
        Assert.True(Math.Abs(n0 - expectedN0) <= 1e-12 * expectedN0);

        // 5. Unequal-bandwidth Self-Screening J/S (B_j != B_r), Burn-Through R_BT, and Stand-Off J/S
        double jsUnequal = RfMath.ComputeSelfScreeningJsLin(
            jammerPowerW: 500.0, jammerAntennaGainLin: 4.0, rangeM: 30_000.0,
            radarPowerW: 50_000.0, radarGainLin: 1000.0, targetRcsM2: 2.0,
            radarBandwidthHz: 2e6, jammerBandwidthHz: 20e6, polLossLin: 2.0);
        double expectedJsUnequal = (500.0 * 4.0 * 4.0 * Math.PI * 30_000.0 * 30_000.0 * 2e6) /
                                   (50_000.0 * 1000.0 * 2.0 * 20e6 * 2.0);
        Assert.True(Math.Abs(jsUnequal - expectedJsUnequal) <= 1e-12 * expectedJsUnequal);

        double rBt = RfMath.ComputeBurnThroughRangeM(
            radarPowerW: 50_000.0, radarGainLin: 1000.0, targetRcsM2: 2.0,
            jammerBandwidthHz: 20e6, radarBandwidthHz: 2e6,
            jammerPowerW: 500.0, jammerAntennaGainLin: 4.0, minJsLin: 2.0, polLossLin: 2.0);
        double expectedRbt = Math.Sqrt((50_000.0 * 1000.0 * 2.0 * (20e6 / 2e6)) /
                                       (4.0 * Math.PI * 500.0 * 4.0 * 2.0 * 2.0));
        Assert.True(Math.Abs(rBt - expectedRbt) <= 1e-12 * expectedRbt);

        double sojJs = RfMath.ComputeStandOffJsLin(
            jammerPowerW: 2000.0, jammerAntennaGainLin: 10.0, radarRxGainTowardJammerLin: 0.01,
            jammerRangeM: 80_000.0, radarPowerW: 50_000.0, radarMainGainLin: 1000.0,
            targetRcsM2: 2.0, targetRangeM: 40_000.0,
            radarBandwidthHz: 2e6, jammerBandwidthHz: 20e6, polLossLin: 1.0);
        double expectedSojJs = (2000.0 * 10.0 * 0.01 * 4.0 * Math.PI * Math.Pow(40_000.0, 4) * 2e6) /
                               (50_000.0 * 1000.0 * 1000.0 * 2.0 * Math.Pow(80_000.0, 2) * 20e6);
        Assert.True(Math.Abs(sojJs - expectedSojJs) <= 1e-12 * expectedSojJs);

        // 6. Unambiguous range & velocity
        Assert.Equal(RfMath.SpeedOfLightMps / 20_000.0, RfMath.ComputeUnambiguousRangeM(10_000.0), 6);
        Assert.Equal(150.0, RfMath.ComputeUnambiguousVelocityMps(0.03, 10_000.0), 9);

        // 7. Aspect blending (0, 45, 90, 180 deg) & BandResonanceMultiplier (Uhf=1.35, S=1.10, X=1.0, Ka=0.85)
        var profile = new RcsProfile { NoseRcsM2 = 1.0, BeamRcsM2 = 10.0, TailRcsM2 = 3.0 };
        Assert.Equal(1.0, RfMath.QueryRcsM2(in profile, new Vec3d(1, 0, 0), new Vec3d(1, 0, 0), RfBand.X), 9);
        Assert.Equal(10.0, RfMath.QueryRcsM2(in profile, new Vec3d(0, 1, 0), new Vec3d(0, 1, 0), RfBand.X), 9);
        Assert.Equal(3.0, RfMath.QueryRcsM2(in profile, new Vec3d(-1, 0, 0), new Vec3d(-1, 0, 0), RfBand.X), 9);

        double c45 = Math.Sqrt(0.5);
        double expected45 = ((c45 * 1.0) + (0.5 * 10.0)) / (c45 + 0.5);
        Assert.Equal(expected45, RfMath.QueryRcsM2(in profile, new Vec3d(1, 1, 0), new Vec3d(1, 1, 0), RfBand.X), 9);

        Assert.Equal(1.35, RfMath.QueryRcsM2(in profile, new Vec3d(1, 0, 0), new Vec3d(1, 0, 0), RfBand.Uhf), 9);
        Assert.Equal(1.10, RfMath.QueryRcsM2(in profile, new Vec3d(1, 0, 0), new Vec3d(1, 0, 0), RfBand.S), 9);
        Assert.Equal(0.85, RfMath.QueryRcsM2(in profile, new Vec3d(1, 0, 0), new Vec3d(1, 0, 0), RfBand.Ka), 9);
    }

    [Fact]
    public void FilterEmissionsAndFilterTargetsEnforceAllFiveStagesAndAllocateZeroBytes()
    {
        // Absolute SidelobeGainLin = 2.0 (MainlobeGainLin = 2000.0 -> 30 dB below mainlobe, NOT relative * 2.0!).
        var radarRx = new RfReceiverSpec
        {
            Role = RfReceiverRole.TwoWayRadar,
            Passband = RfBand.X,
            Coherence = RfCoherenceMode.CoherentPulseDoppler,
            AngleTracker = RfAngleTrackerKind.Monopulse,
            Steering = RfSteeringKind.Esa,
            Polarization = RfPolarization.Horizontal,
            EccmFlags = RfEccmCapabilities.SidelobeBlanking | RfEccmCapabilities.LeadingEdge,
            CenterFrequencyHz = 10.0e9,
            BandwidthHz = 100e6, // [9.95 GHz, 10.05 GHz]
            NoiseFigureLin = 2.5,
            MinDetectableSignalW = 1e-13,
            SystemLossLin = 2.0,
            Antenna = new RfAntennaPattern
            {
                MainlobeGainLin = 2000.0,
                HalfBeamwidthRad = 0.06,
                SidelobeGainLin = 2.0,
            },
        };

        var radarTx = new RfEmission
        {
            Band = RfBand.X,
            WaveformKind = RfWaveformKind.PulseDopplerMprf,
            CenterFrequencyHz = 10.0e9,
            BandwidthHz = 2e6,
            PeakPowerW = 200_000.0,
            SystemLossLin = 1.5,
            Antenna = radarRx.Antenna,
        };

        var lowPos = new Vec3d(0, 0, 10);
        var boresight = new Vec3d(1, 0, 0);

        // --- Part A: 1-way RF bus emission culling ---
        RfEmission[] emissions =
        [
            // 0: Wrong band (UHF) -> culled at step 1
            MakeEmission(RfBand.Uhf, RfWaveformKind.NoiseJammer, new Vec3d(5_000, 0, 10), 500e6, 2e6, 1e6),
            // 1: Same X band, non-overlapping channel frequency (10.5 GHz vs 10.0 +/- 0.05 GHz) -> culled at step 1
            MakeEmission(RfBand.X, RfWaveformKind.NoiseJammer, new Vec3d(5_000, 0, 10), 10.5e9, 10e6, 1e6),
            // 2: Beyond 4/3-Earth horizon (60 km at 10 m vs 10 m) -> culled at step 2
            MakeEmission(RfBand.X, RfWaveformKind.NoiseJammer, new Vec3d(60_000, 0, 10), 10.0e9, 10e6, 1e9),
            // 3: Off-boresight (90 deg) weak jammer: PeakPowerW=50 W -> mainlobe ~6.7e-10 >= 1e-13,
            //    absolute sidelobe (G=2.0) ~6.7e-13? Wait: 50 * 2 * (0.03/(4pi*20615))^2 / 2 = 6.7e-13; use 1.0 W -> 1.34e-14 < 1e-13
            //    (note: if SidelobeGainLin=2.0 were treated as relative, 1.0*2000*2.0*... = 2.7e-11 would falsely pass!)
            MakeEmission(RfBand.X, RfWaveformKind.NoiseJammer, new Vec3d(0, 20_000, 5_000), 10.0e9, 10e6, 1.0),
            // 4: Off-boresight (90 deg) strong stand-off jammer (1e6 W, absolute G_sl=2.0 -> 1.34e-8 >= 1e-13) -> SURVIVES step 3!
            MakeEmission(RfBand.X, RfWaveformKind.NoiseJammer, new Vec3d(0, 20_000, 5_000), 10.0e9, 10e6, 1e6),
            // 5: Passive chaff/decoy return on TwoWayRadar bus -> MUST SURVIVE FilterEmissions!
            MakeEmission(RfBand.X, RfWaveformKind.PassiveReturn, new Vec3d(20_000, 0, 1_000), 10.0e9, 2e6, 100.0),
            // 6: Active radar waveform on TwoWayRadar bus -> culled by role (CulledByRole), yet survives OneWayIntercept (RWR)!
            MakeEmission(RfBand.X, RfWaveformKind.PulseDopplerMprf, new Vec3d(20_000, 0, 1_000), 10.0e9, 2e6, 10_000.0),
        ];

        Span<int> surviving = stackalloc int[emissions.Length];
        var clearTerrain = new CountingTerrainService(occlude: false);

        int emCount = RfCulling.FilterEmissions(emissions, in radarRx, lowPos, boresight, clearTerrain, surviving, out RfCullStats emStats);
        Assert.Equal(2, emCount);
        Assert.Equal(4, surviving[0]);
        Assert.Equal(5, surviving[1]);
        Assert.Equal(2, emStats.CulledByBand); // #0 (UHF) + #1 (10.5 GHz out-of-channel)
        Assert.Equal(1, emStats.CulledByRole); // #6 (PulseDopplerMprf culled on TwoWayRadar)
        Assert.Equal(1, emStats.CulledByRangeHorizonMds); // #2 (horizon)
        Assert.Equal(1, emStats.CulledByAperture); // #3 (absolute sidelobe < MDS)
        Assert.Equal(2, clearTerrain.RaycastCalls); // only #4 and #5 reached RaycastLos

        // F3: Explicit divergence check between absolute (SidelobeGainLin = 2.0) and relative (* 2.0) sidelobe gain:
        // At 0.05 W off-boresight: mainlobe (2000) receives ~6.7e-13 >= 1e-13 (passes Step 2),
        // absolute sidelobe (2.0) receives ~6.7e-16 < 1e-13 (culled at Step 3!),
        // whereas relative (* 2.0) would have received ~1.3e-12 >= 1e-13 and falsely survived.
        RfEmission[] slTest = [MakeEmission(RfBand.X, RfWaveformKind.NoiseJammer, new Vec3d(0, 20_000, 5_000), 10.0e9, 10e6, 0.05)];
        Assert.Equal(0, RfCulling.FilterEmissions(slTest, in radarRx, lowPos, boresight, clearTerrain, surviving, out RfCullStats slStats));
        Assert.Equal(1, slStats.CulledByAperture);

        // 1-way RWR beyond 2-way radar range, plus originAltitudeM lifting #2 inside 4/3-Earth horizon
        RfReceiverSpec rwrRx = radarRx with
        {
            Role = RfReceiverRole.OneWayIntercept,
            Antenna = new RfAntennaPattern { MainlobeGainLin = 4.0, HalfBeamwidthRad = Math.PI, SidelobeGainLin = 4.0 },
        };
        RfEmission[] longRange = [MakeEmission(RfBand.X, RfWaveformKind.PulseDopplerMprf, new Vec3d(200_000, 0, 5_000), 10.0e9, 2e6, 1e4)];
        Assert.Equal(1, RfCulling.FilterEmissions(longRange, in rwrRx, lowPos, boresight, clearTerrain, surviving, out _));

        // F3: originAltitudeM = 2000 m lifts 10 m -> 2010 m MSL, extending 4/3-Earth horizon past 60 km so #2 survives.
        RfEmission[] horizonLink = [emissions[2]];
        Assert.Equal(0, RfCulling.FilterEmissions(horizonLink, in rwrRx, lowPos, boresight, clearTerrain, surviving, out RfCullStats horStats0));
        Assert.Equal(1, horStats0.CulledByRangeHorizonMds);
        Assert.Equal(1, RfCulling.FilterEmissions(horizonLink, in rwrRx, lowPos, boresight, clearTerrain, surviving, out RfCullStats horStatsLift, originAltitudeM: 2000.0));
        Assert.Equal(0, horStatsLift.CulledByRangeHorizonMds);

        // F6: 60 GHz O2 atmospheric attenuation culls a link whose free-space power exceeds MDS
        RfReceiverSpec wBandRx = radarRx with
        {
            Role = RfReceiverRole.OneWayIntercept,
            Passband = RfBand.K | RfBand.W,
            CenterFrequencyHz = 60.0e9,
            BandwidthHz = 100e6,
            MinDetectableSignalW = 1e-13,
            Antenna = new RfAntennaPattern { MainlobeGainLin = 100.0, HalfBeamwidthRad = Math.PI, SidelobeGainLin = 100.0 },
        };
        // At 15 km sea level, 60 GHz has ~15 dB/km -> 225 dB loss! Free-space power at 15 km for 1 W is ~1.1e-12 W > 1e-13 W,
        // but atmospheric loss reduces it to ~3.5e-35 W << 1e-13 W -> culled at Step 2!
        RfEmission[] o2Link = [MakeEmission(RfBand.W, RfWaveformKind.ContinuousWave, new Vec3d(15_000, 0, 10), 60.0e9, 1e6, 1.0)];
        Assert.Equal(0, RfCulling.FilterEmissions(o2Link, in wBandRx, lowPos, boresight, clearTerrain, surviving, out RfCullStats o2Stats));
        Assert.Equal(1, o2Stats.CulledByRangeHorizonMds);

        // --- Part B: 2-way radar target skin culling with proper BodyToWorld nose-on orientation ---
        var faceOrigin180Z = new Quatd(0, 0, 1, 0); // +X rotated 180 deg around Z = -X (nose faces radar at origin)
        RfTargetDescriptor[] targets =
        [
            // 0: Beyond 4/3-Earth horizon at 10 m MSL -> culled at step 2
            new RfTargetDescriptor
            {
                PositionM = new Vec3d(60_000, 0, 10),
                BodyToWorld = faceOrigin180Z,
                Rcs = new RcsProfile { NoseRcsM2 = 10.0, BeamRcsM2 = 20.0, TailRcsM2 = 10.0 },
            },
            // 1: Nose-on stealthy target at 120 km (BodyToWorld rotates +X nose toward origin!) -> NoseRcsM2 = 0.001 -> culled at step 2
            new RfTargetDescriptor
            {
                PositionM = new Vec3d(120_000, 0, 5_000),
                BodyToWorld = faceOrigin180Z,
                Rcs = new RcsProfile { NoseRcsM2 = 0.001, BeamRcsM2 = 1.0, TailRcsM2 = 0.5 },
            },
            // 2: Off-boresight (90 deg) target -> culled by aperture/sidelobe at step 3
            new RfTargetDescriptor
            {
                PositionM = new Vec3d(0, 30_000, 5_000),
                BodyToWorld = faceOrigin180Z,
                Rcs = new RcsProfile { NoseRcsM2 = 5.0, BeamRcsM2 = 10.0, TailRcsM2 = 5.0 },
            },
            // 3: In-beam nose-on fighter at 40 km -> survives!
            new RfTargetDescriptor
            {
                PositionM = new Vec3d(40_000, 0, 1_000),
                BodyToWorld = faceOrigin180Z,
                Rcs = new RcsProfile { NoseRcsM2 = 3.0, BeamRcsM2 = 15.0, TailRcsM2 = 5.0 },
            },
        ];

        var targetTerrain = new CountingTerrainService(occlude: false);
        int tgtCount = RfCulling.FilterTargets(targets, in radarTx, in radarRx, lowPos, boresight, targetTerrain, surviving, out RfCullStats tgtStats);
        Assert.Equal(1, tgtCount);
        Assert.Equal(3, surviving[0]);
        Assert.Equal(2, tgtStats.CulledByRangeHorizonMds);
        Assert.Equal(1, tgtStats.CulledByAperture);
        Assert.Equal(1, targetTerrain.RaycastCalls);

        // Terrain masking culls surviving target at step 4
        var occludedTerrain = new CountingTerrainService(occlude: true);
        int occludedCount = RfCulling.FilterTargets(targets, in radarTx, in radarRx, lowPos, boresight, occludedTerrain, surviving, out RfCullStats occludedStats);
        Assert.Equal(0, occludedCount);
        Assert.Equal(1, occludedStats.CulledByTerrainLos);

        // Warmed zero-allocation & zero Gen-0 collection gate exercising BOTH clear and occluded terrain branches
        for (int i = 0; i < 16; i++)
        {
            RfCulling.FilterEmissions(emissions, in radarRx, lowPos, boresight, clearTerrain, surviving, out _);
            RfCulling.FilterEmissions(emissions, in radarRx, lowPos, boresight, occludedTerrain, surviving, out _);
            RfCulling.FilterTargets(targets, in radarTx, in radarRx, lowPos, boresight, targetTerrain, surviving, out _);
            RfCulling.FilterTargets(targets, in radarTx, in radarRx, lowPos, boresight, occludedTerrain, surviving, out _);
        }

        int gen0Before = GC.CollectionCount(0);
        long bytesBefore = GC.GetAllocatedBytesForCurrentThread();
        for (int i = 0; i < 200; i++)
        {
            RfCulling.FilterEmissions(emissions, in radarRx, lowPos, boresight, clearTerrain, surviving, out _);
            RfCulling.FilterEmissions(emissions, in radarRx, lowPos, boresight, occludedTerrain, surviving, out _);
            RfCulling.FilterTargets(targets, in radarTx, in radarRx, lowPos, boresight, targetTerrain, surviving, out _);
            RfCulling.FilterTargets(targets, in radarTx, in radarRx, lowPos, boresight, occludedTerrain, surviving, out _);
        }
        long bytesAfter = GC.GetAllocatedBytesForCurrentThread();
        int gen0After = GC.CollectionCount(0);
        Assert.Equal(0, bytesAfter - bytesBefore);
        Assert.Equal(gen0Before, gen0After);
    }

    [Fact]
    public void RejectsNonfiniteAndInvalidRfInputsRegardlessOfOrder()
    {
        Assert.Throws<ArgumentOutOfRangeException>(() => RfMath.ComputeRadioHorizonM(double.NaN, 100.0));
        var exH2 = Assert.Throws<ArgumentOutOfRangeException>(() => RfMath.ComputeRadioHorizonM(100.0, double.NaN));
        Assert.Equal("height2M", exH2.ParamName);
        Assert.Throws<ArgumentOutOfRangeException>(() => RfMath.ComputeSpecificAttenuationDbPerKm(0.0, 0.0));
        Assert.Throws<ArgumentOutOfRangeException>(() => RfMath.ComputeThermalNoisePowerW(0.0, 1e6));
        Assert.Throws<ArgumentOutOfRangeException>(() => RfMath.ComputeUnambiguousRangeM(-100.0));
        Assert.Throws<ArgumentOutOfRangeException>(() => RfMath.ComputeUnambiguousVelocityMps(0.03, double.PositiveInfinity));

        var profile = new RcsProfile { NoseRcsM2 = 1.0, BeamRcsM2 = 2.0, TailRcsM2 = 1.5 };
        Assert.Throws<ArgumentOutOfRangeException>(() => RfMath.QueryRcsM2(in profile, new Vec3d(0, 0, 0), new Vec3d(1, 0, 0), RfBand.X));
        Assert.Throws<ArgumentOutOfRangeException>(() => RfMath.QueryRcsM2(in profile, new Vec3d(1, 0, 0), new Vec3d(0, 0, 0), RfBand.X));

        var validRx = new RfReceiverSpec
        {
            Role = RfReceiverRole.TwoWayRadar,
            Passband = RfBand.X,
            CenterFrequencyHz = 10e9,
            BandwidthHz = 2e6,
            NoiseFigureLin = 2.0,
            MinDetectableSignalW = 1e-12,
            SystemLossLin = 1.5,
            Antenna = new RfAntennaPattern { MainlobeGainLin = 100.0, HalfBeamwidthRad = 0.5, SidelobeGainLin = 1.0 },
        };
        var validTx = MakeEmission(RfBand.X, RfWaveformKind.PulseDopplerMprf, new Vec3d(0, 0, 100), 10e9, 2e6, 1000.0, 100.0, 1.0, 1.5);
        var terrain = new CountingTerrainService();
        int[] surviving = new int[2];

        // Receiver validation: zero boresight, undefined Role, invalid SystemLossLin, SidelobeGainLin > MainlobeGainLin
        Assert.Throws<ArgumentOutOfRangeException>(() =>
            RfCulling.FilterEmissions([], in validRx, new Vec3d(0, 0, 100), new Vec3d(0, 0, 0), terrain, surviving, out _));
        RfReceiverSpec badRoleRx = validRx with { Role = (RfReceiverRole)99 };
        Assert.Throws<ArgumentOutOfRangeException>(() =>
            RfCulling.FilterEmissions([], in badRoleRx, new Vec3d(0, 0, 100), new Vec3d(1, 0, 0), terrain, surviving, out _));
        RfReceiverSpec badLossRx = validRx with { SystemLossLin = 0.0 };
        Assert.Throws<ArgumentOutOfRangeException>(() =>
            RfCulling.FilterEmissions([], in badLossRx, new Vec3d(0, 0, 100), new Vec3d(1, 0, 0), terrain, surviving, out _));
        RfReceiverSpec badSidelobeRx = validRx with { Antenna = validRx.Antenna with { SidelobeGainLin = 101.0 } };
        Assert.Throws<ArgumentOutOfRangeException>(() =>
            RfCulling.FilterEmissions([], in badSidelobeRx, new Vec3d(0, 0, 100), new Vec3d(1, 0, 0), terrain, surviving, out _));

        // F1: Band-mismatched malformed emission must STILL throw (not be silently culled by Step 1!)
        RfEmission[] badBandMismatchedEmission =
        [
            MakeEmission(RfBand.Uhf, RfWaveformKind.NoiseJammer, new Vec3d(double.NaN, 0, 100), 500e6, 1e6, 100.0),
        ];
        Assert.Throws<ArgumentOutOfRangeException>(() =>
            RfCulling.FilterEmissions(badBandMismatchedEmission, in validRx, new Vec3d(0, 0, 100), new Vec3d(1, 0, 0), terrain, surviving, out _));

        // Invalid radarTx in FilterTargets
        RfEmission badTx = validTx with { SystemLossLin = -1.0 };
        Assert.Throws<ArgumentOutOfRangeException>(() =>
            RfCulling.FilterTargets([], in badTx, in validRx, new Vec3d(0, 0, 100), new Vec3d(1, 0, 0), terrain, surviving, out _));

        // Invalid targets even when radarTx band does not match radarRx passband!
        RfReceiverSpec uhfRx = validRx with { Passband = RfBand.Uhf };
        RfTargetDescriptor[] zeroQuatTarget =
        [
            new RfTargetDescriptor
            {
                PositionM = new Vec3d(10_000, 0, 100),
                BodyToWorld = new Quatd(0, 0, 0, 0),
                Rcs = profile,
            },
        ];
        Assert.Throws<ArgumentOutOfRangeException>(() =>
            RfCulling.FilterTargets(zeroQuatTarget, in validTx, in uhfRx, new Vec3d(0, 0, 100), new Vec3d(1, 0, 0), terrain, surviving, out _));

        RfTargetDescriptor[] nonUnitQuatTarget =
        [
            new RfTargetDescriptor
            {
                PositionM = new Vec3d(10_000, 0, 100),
                BodyToWorld = new Quatd(0, 0, 0, 2.0),
                Rcs = profile,
            },
        ];
        Assert.Throws<ArgumentOutOfRangeException>(() =>
            RfCulling.FilterTargets(nonUnitQuatTarget, in validTx, in validRx, new Vec3d(0, 0, 100), new Vec3d(1, 0, 0), terrain, surviving, out _));

        RfTargetDescriptor[] badRcsTarget =
        [
            new RfTargetDescriptor
            {
                PositionM = new Vec3d(10_000, 0, 100),
                BodyToWorld = new Quatd(0, 0, 0, 1),
                Rcs = new RcsProfile { NoseRcsM2 = 0.0, BeamRcsM2 = 2.0, TailRcsM2 = 1.5 },
            },
        ];
        Assert.Throws<ArgumentOutOfRangeException>(() =>
            RfCulling.FilterTargets(badRcsTarget, in validTx, in validRx, new Vec3d(0, 0, 100), new Vec3d(1, 0, 0), terrain, surviving, out _));
    }

    [Fact]
    public void FreeSpaceMdsBoundIsConservativeForAtmosphericCulling()
    {
        double[] freqs = [0.1e9, 1.0e9, 10.0e9, 22.2e9, 60.0e9, 94.0e9, 100.0e9];
        double[] ranges = [100.0, 2_000.0, 10_000.0, 25_000.0];
        double[] alts = [0.0, 2_000.0, 10_000.0];
        double[] sysLosses = [1.0, 1.5, 2.0];
        const double mds = 1e-11;
        const double gain = 100.0;
        foreach (double freq in freqs)
        {
            foreach (double range in ranges)
            {
                foreach (double alt in alts)
                {
                    foreach (double sysLoss in sysLosses)
                    {
                        double wavelength = RfMath.SpeedOfLightMps / freq;
                        double erp = 1_000.0 * gain;
                        double freeSpace = RfMath.ComputeOneWayReceivedPowerW(erp, 1.0, gain, wavelength, range, sysLoss);
                        double atm = RfMath.ComputeAtmosphericLossLin(range, freq, alt, twoWay: false);
                        double actual = RfMath.ComputeOneWayReceivedPowerW(erp, 1.0, gain, wavelength, range, sysLoss * atm);
                        Assert.True(atm >= 1.0);
                        Assert.True(actual <= freeSpace * (1.0 + 1e-12));
                        if (freeSpace < mds)
                        {
                            Assert.True(actual < mds);
                        }

                        double wavelengthTwo = RfMath.SpeedOfLightMps / freq;
                        double freeTwo = RfMath.ComputeTwoWayReceivedPowerW(1_000.0, gain, gain, wavelengthTwo, 5.0, range, sysLoss);
                        double atmTwo = RfMath.ComputeAtmosphericLossLin(range, freq, alt, twoWay: true);
                        double actualTwo = RfMath.ComputeTwoWayReceivedPowerW(1_000.0, gain, gain, wavelengthTwo, 5.0, range, sysLoss * atmTwo);
                        Assert.True(atmTwo >= 1.0);
                        Assert.True(actualTwo <= freeTwo * (1.0 + 1e-12));
                        if (freeTwo < mds)
                        {
                            Assert.True(actualTwo < mds);
                        }
                    }
                }
            }
        }

        var terrain = new CountingTerrainService();
        var rx = new RfReceiverSpec
        {
            Role = RfReceiverRole.OneWayIntercept,
            Passband = RfBand.K | RfBand.W,
            Coherence = RfCoherenceMode.NonCoherent,
            AngleTracker = RfAngleTrackerKind.Monopulse,
            Steering = RfSteeringKind.Esa,
            CenterFrequencyHz = 60.0e9,
            BandwidthHz = 100e6,
            NoiseFigureLin = 3.0,
            MinDetectableSignalW = mds,
            SystemLossLin = 1.2,
            Antenna = new RfAntennaPattern { MainlobeGainLin = gain, HalfBeamwidthRad = Math.PI, SidelobeGainLin = gain },
        };
        // Keep both ends above the horizon so the free-space upper bound, not the
        // radio horizon, is what passes and the atmospheric loss is what culls.
        const double linkAltitudeM = 100.0;
        Vec3d rxPos = new(0, 0, linkAltitudeM);
        RfEmission[] em = [MakeEmission(RfBand.W, RfWaveformKind.ContinuousWave, new Vec3d(15_000, 0, linkAltitudeM), 60.0e9, 1e6, 1_000.0)];
        double wl = RfMath.SpeedOfLightMps / 60.0e9;
        double freeW = RfMath.ComputeOneWayReceivedPowerW(em[0].ErpW, 1.0, gain, wl, 15_000.0, rx.SystemLossLin);
        double atmW = RfMath.ComputeAtmosphericLossLin(15_000.0, 60.0e9, linkAltitudeM, twoWay: false);
        double actualW = RfMath.ComputeOneWayReceivedPowerW(em[0].ErpW, 1.0, gain, wl, 15_000.0, rx.SystemLossLin * atmW);
        Assert.True(RfMath.ComputeRadioHorizonM(linkAltitudeM, linkAltitudeM) > 15_000.0);
        Assert.True(freeW >= mds);
        Assert.True(actualW < mds);
        Span<int> surviving = stackalloc int[1];
        Assert.Equal(0, RfCulling.FilterEmissions(em, in rx, rxPos, new Vec3d(1, 0, 0), terrain, surviving, out RfCullStats stats));
        Assert.Equal(1, stats.CulledByRangeHorizonMds);
        Assert.Equal(0, stats.CulledByAperture);
        Assert.Equal(0, stats.Survived);
        Assert.Equal(0, terrain.RaycastCalls);
    }

    [Fact]
    public void PrevalidatedRwrPipelineMatchesPublicPipelineAndReusesPropagation()
    {
        var terrain = new CountingTerrainService();
        var rwrRx = new RfReceiverSpec
        {
            Role = RfReceiverRole.OneWayIntercept,
            Passband = RfBand.X,
            Coherence = RfCoherenceMode.NonCoherent,
            AngleTracker = RfAngleTrackerKind.Monopulse,
            Steering = RfSteeringKind.Esa,
            CenterFrequencyHz = 10.0e9,
            BandwidthHz = 1.0e9,
            NoiseFigureLin = 3.0,
            MinDetectableSignalW = 1e-11,
            SystemLossLin = 1.2,
            Antenna = new RfAntennaPattern { MainlobeGainLin = 4.0, HalfBeamwidthRad = Math.PI, SidelobeGainLin = 1.0 },
        };
        RfEmission[] bus =
        [
            // Index 0 is band-culled, so survivors index 1 and 2 exercise compaction.
            MakeEmission(RfBand.Uhf, RfWaveformKind.PulseDopplerLprf, new Vec3d(0, 5_000, 5_000), 500e6, 2e6, 5_000.0),
            MakeEmission(RfBand.X, RfWaveformKind.PulseDopplerMprf, new Vec3d(10_000, 0, 5_000), 10.0e9, 2e6, 25_000.0),
            MakeEmission(RfBand.X, RfWaveformKind.PulseDopplerLprf, new Vec3d(0, 15_000, 5_000), 10.0e9, 2e6, 5_000.0),
        ];
        int[] survivePublic = new int[bus.Length];
        int[] surviveFast = new int[bus.Length];
        double[] powerCache = new double[bus.Length];
        Vec3d pos = new(0, 0, 5_000);
        Vec3d bore = new(1, 0, 0);
        int nPublic = RfCulling.FilterEmissions(bus, in rwrRx, pos, bore, terrain, survivePublic, out _);
        int nFast = RfCulling.FilterEmissionsPrevalidated(bus, in rwrRx, pos, bore, terrain, surviveFast, powerCache, out _);
        Assert.Equal(nPublic, nFast);
        int[] expectedRwrSurvivors = [1, 2];
        Assert.Equal(expectedRwrSurvivors, survivePublic.AsSpan(0, nPublic).ToArray());
        Assert.Equal(expectedRwrSurvivors, surviveFast.AsSpan(0, nFast).ToArray());
        for (int i = 0; i < nPublic; i++)
        {
            Assert.Equal(survivePublic[i], surviveFast[i]);
            RfEmission e = bus[surviveFast[i]];
            double wl = RfMath.SpeedOfLightMps / e.CenterFrequencyHz;
            double dx = e.PositionM.X - pos.X;
            double dy = e.PositionM.Y - pos.Y;
            double dz = e.PositionM.Z - pos.Z;
            double range = Math.Sqrt((dx * dx) + (dy * dy) + (dz * dz));
            double avgAlt = 0.5 * (e.PositionM.Z + pos.Z);
            double atm = RfMath.ComputeAtmosphericLossLin(range, e.CenterFrequencyHz, avgAlt, twoWay: false);
            double expected = RfMath.ComputeOneWayReceivedPowerW(e.ErpW, 1.0, rwrRx.Antenna.MainlobeGainLin, wl, range, rwrRx.SystemLossLin * atm);
            Assert.Equal(expected, powerCache[i]);
        }

        RfEmission[] filtered = new RfEmission[nFast];
        for (int i = 0; i < nFast; i++) filtered[i] = bus[surviveFast[i]];
        var fe = new FrontEndConfig
        {
            FalseAlarmProbabilityPfa = 1e-6,
            CfarReferenceCellsHalfN = 8,
            NonCoherentIntegrationsN = 1,
            MlcNotchHalfWidthMps = 25.0,
            BlindSpeedHalfWidthMps = 5.0,
            MonopulseSlopeKm = 1.6,
            GlintFactor = 0.25,
            LookDownClutterSigma0Lin = 1e-3,
            ChaffInCellRcsM2 = 0.0,
            OriginAltitudeM = 0.0,
        };
        var rngA = Xoroshiro128Plus.FromSeed(424242UL);
        var rngB = Xoroshiro128Plus.FromSeed(424242UL);
        RfDetection[] detA = new RfDetection[bus.Length];
        RfDetection[] detB = new RfDetection[bus.Length];
        int nDetA = FrontEndReceiver.EvaluateRwrEsm(filtered, in rwrRx, in fe, pos, bore, ref rngA, detA);
        int nDetB = FrontEndReceiver.EvaluateRwrEsmPrevalidated(filtered, in rwrRx, in fe, pos, bore, powerCache.AsSpan(0, nFast), ref rngB, detB);
        Assert.Equal(nDetA, nDetB);
        Assert.True(nDetA > 0);
        Assert.True(detA.AsSpan(0, nDetA).SequenceEqual(detB.AsSpan(0, nDetB)));

        // Poisoning the compacted cache must suppress detections. If the prevalidated
        // receiver recomputed propagation instead of consuming the cache, this would still detect.
        double[] poisonedCache = new double[nFast];
        var rngC = Xoroshiro128Plus.FromSeed(424242UL);
        RfDetection[] detC = new RfDetection[bus.Length];
        int nDetC = FrontEndReceiver.EvaluateRwrEsmPrevalidated(filtered, in rwrRx, in fe, pos, bore, poisonedCache, ref rngC, detC);
        Assert.Equal(0, nDetC);
    }

    [Fact]
    public void PrevalidatedRadarPipelineMatchesPublicPipelineAcrossCullBranches()
    {
        var radarRx = new RfReceiverSpec
        {
            Role = RfReceiverRole.TwoWayRadar,
            Passband = RfBand.X,
            Coherence = RfCoherenceMode.CoherentPulseDoppler,
            AngleTracker = RfAngleTrackerKind.Monopulse,
            Steering = RfSteeringKind.Esa,
            CenterFrequencyHz = 10.0e9,
            BandwidthHz = 100e6,
            NoiseFigureLin = 2.5,
            MinDetectableSignalW = 1e-13,
            SystemLossLin = 2.0,
            Antenna = new RfAntennaPattern { MainlobeGainLin = 2000.0, HalfBeamwidthRad = 0.06, SidelobeGainLin = 2.0 },
        };
        var radarTx = new RfEmission
        {
            Band = RfBand.X,
            WaveformKind = RfWaveformKind.PulseDopplerMprf,
            CenterFrequencyHz = 10.0e9,
            BandwidthHz = 2e6,
            PeakPowerW = 200_000.0,
            SystemLossLin = 1.5,
            Antenna = radarRx.Antenna,
        };
        var faceOrigin180Z = new Quatd(0, 0, 1, 0);
        RfTargetDescriptor[] targets =
        [
            // 0: mainlobe survivor. At 35 km the continuous taper (~1715x at 0.0283 rad)
            // still leaves enough two-way power for Stage-3 detection; at the old 40 km
            // geometry the tapered signal fell below MDS even though the mainlobe upper
            // bound kept the target in the culling funnel.
            MakeRadarTarget(new Vec3d(35_000, 0, 1_000), faceOrigin180Z),
            // 1: off-boresight survivor via the sidelobe gain branch.
            MakeRadarTarget(new Vec3d(5_000, 1_000, 200), faceOrigin180Z),
            // 2: off-boresight, beyond free-space MDS even on the mainlobe; public attributes range/MDS.
            MakeRadarTarget(new Vec3d(0, 300_000, 5_000), faceOrigin180Z),
            // 3: off-boresight, range passes but sidelobe power is below MDS; public attributes aperture.
            MakeRadarTarget(new Vec3d(0, 30_000, 5_000), faceOrigin180Z),
            // 4: in-aperture, free-space bound passes but atmospheric two-way MDS check fails.
            MakeRadarTarget(new Vec3d(42_000, 0, 1_000), faceOrigin180Z),
            // 5: second off-boresight survivor via sidelobe.
            MakeRadarTarget(new Vec3d(2_000, 500, 100), faceOrigin180Z),
            // 6: another off-boresight aperture cull.
            MakeRadarTarget(new Vec3d(10_000, 2_000, 1_000), faceOrigin180Z),
            // 7: second mainlobe survivor.
            MakeRadarTarget(new Vec3d(20_000, 0, 1_000), faceOrigin180Z),
        ];
        var terrain = new CountingTerrainService();
        Vec3d lowPos = new(0, 0, 10);
        Vec3d boresight = new(1, 0, 0);
        int[] survivePublic = new int[targets.Length];
        int[] surviveFast = new int[targets.Length];
        double[] rcsCache = new double[targets.Length];
        double[] lossCache = new double[targets.Length];
        int[] singleIdx = new int[1];
        double[] singleRcs = new double[1];
        double[] singleLoss = new double[1];
        RfTargetDescriptor atmosphericOnly = targets[4];
        double atmRangeM = Math.Sqrt(
            ((atmosphericOnly.PositionM.X - lowPos.X) * (atmosphericOnly.PositionM.X - lowPos.X)) +
            ((atmosphericOnly.PositionM.Y - lowPos.Y) * (atmosphericOnly.PositionM.Y - lowPos.Y)) +
            ((atmosphericOnly.PositionM.Z - lowPos.Z) * (atmosphericOnly.PositionM.Z - lowPos.Z)));
        Assert.True(RfMath.ComputeRadioHorizonM(lowPos.Z, atmosphericOnly.PositionM.Z) > atmRangeM);
        Vec3d atmosphericTargetToRadar = SimMath.SafeNormalize(new Vec3d(
            lowPos.X - atmosphericOnly.PositionM.X,
            lowPos.Y - atmosphericOnly.PositionM.Y,
            lowPos.Z - atmosphericOnly.PositionM.Z));
        Vec3d atmosphericRadarToTarget = new(
            -atmosphericTargetToRadar.X, -atmosphericTargetToRadar.Y, -atmosphericTargetToRadar.Z);
        double atmosphericCosScan = (atmosphericRadarToTarget.X * boresight.X) + (atmosphericRadarToTarget.Y * boresight.Y) + (atmosphericRadarToTarget.Z * boresight.Z);
        Assert.True(atmosphericCosScan >= Math.Cos(radarRx.Antenna.HalfBeamwidthRad));
        Vec3d atmosphericDirLocal = FrameRotation.Rotate(FrameRotation.Inverse(atmosphericOnly.BodyToWorld), atmosphericTargetToRadar);
        RcsProfile atmosphericRcs = atmosphericOnly.Rcs;
        double atmosphericRcsM2 = RfMath.QueryRcsM2(in atmosphericRcs, atmosphericDirLocal, atmosphericDirLocal, radarTx.Band);
        double atmosphericWavelengthM = RfMath.SpeedOfLightMps / radarTx.CenterFrequencyHz;
        double atmosphericFreeSpaceW = RfMath.ComputeTwoWayReceivedPowerW(
            radarTx.PeakPowerW, radarTx.Antenna.MainlobeGainLin, radarRx.Antenna.MainlobeGainLin,
            atmosphericWavelengthM, atmosphericRcsM2, atmRangeM, radarTx.SystemLossLin * radarRx.SystemLossLin);
        double atmosphericLossTwoWay = RfMath.ComputeAtmosphericLossLin(
            atmRangeM, radarTx.CenterFrequencyHz, 0.5 * (lowPos.Z + atmosphericOnly.PositionM.Z), twoWay: true);
        double atmosphericExactW = RfMath.ComputeTwoWayReceivedPowerW(
            radarTx.PeakPowerW, radarTx.Antenna.MainlobeGainLin, radarRx.Antenna.MainlobeGainLin,
            atmosphericWavelengthM, atmosphericRcsM2, atmRangeM, radarTx.SystemLossLin * radarRx.SystemLossLin * atmosphericLossTwoWay);
        Assert.True(atmosphericFreeSpaceW >= radarRx.MinDetectableSignalW);
        Assert.True(atmosphericExactW < radarRx.MinDetectableSignalW);
        Assert.Equal(0, RfCulling.FilterTargets([atmosphericOnly], in radarTx, in radarRx, lowPos, boresight, terrain, singleIdx, out RfCullStats atmosphericOnlyPublic));
        int atmosphericOnlyFast = RfCulling.FilterTargetsPrevalidated([atmosphericOnly], in radarTx, in radarRx, lowPos, boresight, terrain, singleIdx, singleRcs, singleLoss, out RfCullStats atmosphericOnlyFastStats);
        Assert.Equal(0, atmosphericOnlyFast);
        Assert.Equal(1, atmosphericOnlyPublic.CulledByRangeHorizonMds);
        Assert.Equal(0, atmosphericOnlyPublic.CulledByAperture);
        Assert.Equal(atmosphericOnlyPublic, atmosphericOnlyFastStats);
        foreach (RfTargetDescriptor one in targets)
        {
            int onePublic = RfCulling.FilterTargets([one], in radarTx, in radarRx, lowPos, boresight, terrain, singleIdx, out RfCullStats singlePublicStats);
            int oneFast = RfCulling.FilterTargetsPrevalidated([one], in radarTx, in radarRx, lowPos, boresight, terrain, singleIdx, singleRcs, singleLoss, out RfCullStats singleFastStats);
            Assert.Equal(onePublic, oneFast);
            Assert.Equal(singlePublicStats, singleFastStats);
        }

        int nPublic = RfCulling.FilterTargets(targets, in radarTx, in radarRx, lowPos, boresight, terrain, survivePublic, out RfCullStats publicStats);
        int nFast = RfCulling.FilterTargetsPrevalidated(targets, in radarTx, in radarRx, lowPos, boresight, terrain, surviveFast, rcsCache, lossCache, out RfCullStats fastStats);
        Assert.Equal(nPublic, nFast);
        Assert.Equal(publicStats, fastStats);
        int[] expectedRadarSurvivors = [0, 1, 5, 7];
        Assert.Equal(expectedRadarSurvivors, survivePublic.AsSpan(0, nPublic).ToArray());
        Assert.Equal(expectedRadarSurvivors, surviveFast.AsSpan(0, nFast).ToArray());
        Assert.Equal(4, publicStats.Survived);
        Assert.Equal(2, publicStats.CulledByRangeHorizonMds);
        Assert.Equal(2, publicStats.CulledByAperture);
        for (int i = 0; i < nPublic; i++)
        {
            Assert.Equal(survivePublic[i], surviveFast[i]);
            Assert.Equal(1, RfCulling.FilterTargetsPrevalidated([targets[surviveFast[i]]], in radarTx, in radarRx, lowPos, boresight, terrain, singleIdx, singleRcs, singleLoss, out _));
            Assert.Equal(singleRcs[0], rcsCache[i]);
            Assert.Equal(singleLoss[0], lossCache[i]);
            Assert.True(rcsCache[i] > 0.0);
            Assert.True(lossCache[i] >= 1.5 * 2.0);
        }

        RfTargetDescriptor[] filtered = new RfTargetDescriptor[nFast];
        for (int i = 0; i < nFast; i++) filtered[i] = targets[surviveFast[i]];
        var fe = new FrontEndConfig
        {
            FalseAlarmProbabilityPfa = 1e-6,
            CfarReferenceCellsHalfN = 8,
            NonCoherentIntegrationsN = 1,
            MlcNotchHalfWidthMps = 25.0,
            BlindSpeedHalfWidthMps = 5.0,
            MonopulseSlopeKm = 1.6,
            GlintFactor = 0.25,
            // Culling parity fixture: stationary targets at low altitude would all fall in
            // the MLC notch once the 10 m-high horizontal beam's mainlobe cone is recognized
            // as illuminating ground; clutter geometry is covered by FrontEndEccmTests.
            LookDownClutterSigma0Lin = 0.0,
            ChaffInCellRcsM2 = 0.0,
            OriginAltitudeM = 0.0,
            BypassCfarThreshold = true,
        };
        var rngA = Xoroshiro128Plus.FromSeed(777UL);
        var rngB = Xoroshiro128Plus.FromSeed(777UL);
        RfDetection[] detA = new RfDetection[targets.Length];
        RfDetection[] detB = new RfDetection[targets.Length];
        Vec3d vel = new(100, 0, 0);
        int nDetA = FrontEndReceiver.EvaluateRadarTargets(filtered, [], in radarTx, in radarRx, in fe, lowPos, vel, boresight, 0.0, RfRadarMode.Tws, ref rngA, detA);
        int nDetB = FrontEndReceiver.EvaluateRadarTargetsPrevalidated(filtered, [], in radarTx, in radarRx, in fe, lowPos, vel, boresight, 0.0, RfRadarMode.Tws, rcsCache.AsSpan(0, nFast), lossCache.AsSpan(0, nFast), ref rngB, detB);
        Assert.Equal(nDetA, nDetB);
        Assert.True(nDetA >= 2, $"public detections={nDetA}, prevalidated detections={nDetB}, filtered targets={nFast}; detected range={detA[0].RangeM:F1} m, SINR={detA[0].SinrLin:F3}");
        Assert.True(detA.AsSpan(0, nDetA).SequenceEqual(detB.AsSpan(0, nDetB)));

        // A zeroed RCS cache must eliminate detections, proving the prevalidated
        // radar receiver consumes the cached propagation values.
        double[] poisonedRcs = new double[nFast];
        var rngC = Xoroshiro128Plus.FromSeed(777UL);
        RfDetection[] detC = new RfDetection[targets.Length];
        int nDetC = FrontEndReceiver.EvaluateRadarTargetsPrevalidated(filtered, [], in radarTx, in radarRx, in fe, lowPos, vel, boresight, 0.0, RfRadarMode.Tws, poisonedRcs, lossCache.AsSpan(0, nFast), ref rngC, detC);
        Assert.Equal(0, nDetC);
    }

    [Fact]
    public void EffectiveReceiverWidensAndScalesPartitionedEsaForCulling()
    {
        double sqrt2 = Math.Sqrt(2.0);
        var rx = new RfReceiverSpec
        {
            Role = RfReceiverRole.TwoWayRadar,
            Passband = RfBand.X,
            Coherence = RfCoherenceMode.CoherentPulseDoppler,
            AngleTracker = RfAngleTrackerKind.Monopulse,
            Steering = RfSteeringKind.Esa,
            CenterFrequencyHz = 10.0e9,
            BandwidthHz = 80.0e6,
            NoiseFigureLin = 2.5,
            MinDetectableSignalW = 1.0e-11,
            SystemLossLin = 2.0,
            Antenna = new RfAntennaPattern { MainlobeGainLin = 2000.0, HalfBeamwidthRad = 0.05, SidelobeGainLin = 2.0 },
        };
        var tx = new RfEmission
        {
            Emitter = EntityHandle.Create(1, 1),
            Band = RfBand.X,
            WaveformKind = RfWaveformKind.PulseDopplerMprf,
            Coherence = RfCoherenceMode.CoherentPulseDoppler,
            PrfRegime = RfPrfRegime.Mprf,
            AngleTracker = RfAngleTrackerKind.Monopulse,
            Steering = RfSteeringKind.Esa,
            EccmFlags = RfEccmCapabilities.FrequencyAgility,
            PositionM = new Vec3d(0, 0, 5000),
            BeamDirection = new Vec3d(1, 0, 0),
            CenterFrequencyHz = 9.985e9,
            BandwidthHz = 8.0e6,
            PrfHz = 20_000.0,
            PulseWidthS = 2e-6,
            DwellS = 0.005,
            DutyCycleLin = 0.04,
            HopSetSize = 8,
            PeakPowerW = 100_000.0,
            Antenna = new RfAntennaPattern { MainlobeGainLin = 1000.0, HalfBeamwidthRad = 0.05 * sqrt2, SidelobeGainLin = 2.0 },
            BeamwidthScale = sqrt2,
            SystemLossLin = 1.5,
        };
        var radarPos = new Vec3d(0, 0, 5000);
        var boresight = new Vec3d(1, 0, 0);
        var terrain = new CountingTerrainService();
        int[] indices = new int[1];
        // Target at ~0.1095 rad. Under the frozen continuous taper the configured
        // 2000x / 2.0-floor / 0.05 rad pattern has decayed to ~71.7x, below the MDS
        // power threshold even though it is above the 2.0 sidelobe floor. The half-aperture
        // sqrt(2)-widened effective receiver (1000x main, 1.0 floor, 0.0707 rad half-width)
        // still gives ~189.4x and survives. The sweep at this geometry shows the MDS
        // power threshold sits near 127-138x for these fixture parameters (y=450 both
        // survive; y=620 neither survives). The old step fixture used 350 m (~0.0699 rad),
        // where both patterns now give nearly the same ~510x instead of 2 vs 1000.
        RfTargetDescriptor target = MakeRadarTarget(new Vec3d(5000, 550, 5000), new Quatd(0, 0, 1, 0));
        int configuredCount = RfCulling.FilterTargets([target], in tx, in rx, radarPos, boresight, terrain, indices, out RfCullStats configuredStats);
        RfReceiverSpec effectiveRx = FrontEndReceiver.ComputeEffectiveReceiver(in rx, in tx);
        int effectiveCount = RfCulling.FilterTargets([target], in tx, in effectiveRx, radarPos, boresight, terrain, indices, out RfCullStats effectiveStats);
        RfAntennaPattern configuredRxPattern = rx.Antenna;
        RfAntennaPattern effectiveRxPattern = effectiveRx.Antenna;
        Vec3d targetDir = SimMath.SafeNormalize(new Vec3d(5000.0, 550.0, 0.0));
        double configuredGain = RfCulling.EvaluateAntennaGainLin(in configuredRxPattern, targetDir.X);
        double effectiveGain = RfCulling.EvaluateAntennaGainLin(in effectiveRxPattern, targetDir.X);
        Assert.Equal(0, configuredCount);
        Assert.InRange(configuredGain, 71.0, 73.0);
        Assert.InRange(effectiveGain, 188.0, 191.0);
        Assert.Equal(1, effectiveCount);
        Assert.True(effectiveStats.Survived == 1);
        Assert.True(configuredStats.CulledByAperture + configuredStats.CulledByRangeHorizonMds == 1);

        // Just outside the cone the taper is far above the absolute sidelobe floor.
        // The configured receiver at ~0.0599 rad has tapered gain ~738x; using the old
        // exact sidelobe value 2.0x here would false-cull this target below MDS.
        RfTargetDescriptor nearEdge = MakeRadarTarget(new Vec3d(5000, 300, 5000), new Quatd(0, 0, 1, 0));
        int nearCount = RfCulling.FilterTargets([nearEdge], in tx, in rx, radarPos, boresight, terrain, indices, out RfCullStats nearStats);
        Vec3d nearDir = SimMath.SafeNormalize(new Vec3d(5000.0, 300.0, 0.0));
        RfAntennaPattern configuredPattern = rx.Antenna;
        double nearGain = RfCulling.EvaluateAntennaGainLin(in configuredPattern, nearDir.X);
        Assert.InRange(nearGain, 730.0, 750.0);
        Assert.True(nearGain > rx.Antenna.SidelobeGainLin * 300.0);
        Assert.Equal(1, nearCount);
        Assert.Equal(1, nearStats.Survived);
        Assert.Equal(0, nearStats.CulledByAperture);
    }

    [Fact]
    public void OneWayCullingEvaluatesActualEmitterBeamGainNotMainlobeErp()
    {
        var rwrRx = new RfReceiverSpec
        {
            Role = RfReceiverRole.OneWayIntercept,
            Passband = RfBand.X,
            Coherence = RfCoherenceMode.NonCoherent,
            AngleTracker = RfAngleTrackerKind.Monopulse,
            Steering = RfSteeringKind.Esa,
            CenterFrequencyHz = 10.0e9,
            BandwidthHz = 2.0e9,
            NoiseFigureLin = 4.0,
            MinDetectableSignalW = 1.0e-11,
            SystemLossLin = 1.2,
            Antenna = new RfAntennaPattern { MainlobeGainLin = 4.0, HalfBeamwidthRad = Math.PI, SidelobeGainLin = 4.0 },
        };
        var mainAimed = new RfEmission
        {
            Emitter = EntityHandle.Create(1, 1),
            Band = RfBand.X,
            WaveformKind = RfWaveformKind.PulseDopplerMprf,
            CenterFrequencyHz = 10.0e9,
            BandwidthHz = 2.0e6,
            PeakPowerW = 1.0,
            SystemLossLin = 1.0,
            PositionM = new Vec3d(10_000, 0, 5000),
            BeamDirection = new Vec3d(-1, 0, 0),
            Antenna = new RfAntennaPattern { MainlobeGainLin = 1000.0, HalfBeamwidthRad = 0.1, SidelobeGainLin = 10.0 },
        };
        RfEmission aimedAway = mainAimed with { BeamDirection = new Vec3d(1, 0, 0) };
        var terrain = new CountingTerrainService();
        var rwrPos = new Vec3d(0, 0, 5000);
        int[] surviving = new int[1];
        int mainCount = RfCulling.FilterEmissions([mainAimed], in rwrRx, rwrPos, new Vec3d(1, 0, 0), terrain, surviving, out RfCullStats mainStats);
        Assert.Equal(1, mainCount);
        Assert.Equal(1, mainStats.Survived);
        // Mainlobe ERP would pass MDS (~1000x higher), but the actual sidelobe gain (10, -20 dB)
        // toward the RWR puts the link below the receiver's minimum detectable signal.
        Assert.Equal(1000.0, RfCulling.ComputeEmitterGainTowardReceiver(in mainAimed, rwrPos));
        Assert.Equal(10.0, RfCulling.ComputeEmitterGainTowardReceiver(in aimedAway, rwrPos));
        int awayCount = RfCulling.FilterEmissions([aimedAway], in rwrRx, rwrPos, new Vec3d(1, 0, 0), terrain, surviving, out RfCullStats awayStats);
        Assert.Equal(0, awayCount);
        Assert.Equal(1, awayStats.CulledByRangeHorizonMds);
        Assert.Equal(0, awayStats.Survived);
        Assert.Equal(1, terrain.RaycastCalls);
    }

    [Fact]
    public void DirectionalRwrPrevalidatedCacheUsesReceiverBoresightPattern()
    {
        var rwrRx = new RfReceiverSpec
        {
            Role = RfReceiverRole.OneWayIntercept,
            Passband = RfBand.X,
            Coherence = RfCoherenceMode.NonCoherent,
            AngleTracker = RfAngleTrackerKind.Monopulse,
            Steering = RfSteeringKind.Esa,
            CenterFrequencyHz = 10.0e9,
            BandwidthHz = 2.0e9,
            NoiseFigureLin = 4.0,
            MinDetectableSignalW = 1e-20,
            SystemLossLin = 1.2,
            Antenna = new RfAntennaPattern { MainlobeGainLin = 100.0, HalfBeamwidthRad = 0.1, SidelobeGainLin = 1.0 },
        };
        RfEmission isotropic = new()
        {
            Emitter = EntityHandle.Create(1, 1),
            Band = RfBand.X,
            WaveformKind = RfWaveformKind.PulseDopplerMprf,
            CenterFrequencyHz = 10.0e9,
            BandwidthHz = 2.0e6,
            PeakPowerW = 1.0,
            SystemLossLin = 1.0,
            PositionM = new Vec3d(10_000, 0, 5000),
            Antenna = new RfAntennaPattern { MainlobeGainLin = 1.0, HalfBeamwidthRad = Math.PI, SidelobeGainLin = 1.0 },
        };
        var rwrPos = new Vec3d(0, 0, 5000);
        var terrain = new CountingTerrainService();
        int[] surviving = new int[1];
        double[] onCache = new double[1];
        double[] offCache = new double[1];
        int on = RfCulling.FilterEmissionsPrevalidated([isotropic], in rwrRx, rwrPos, new Vec3d(1, 0, 0), terrain,
            surviving, onCache, out RfCullStats onStats);
        int off = RfCulling.FilterEmissionsPrevalidated([isotropic], in rwrRx, rwrPos, new Vec3d(0, 1, 0), terrain,
            surviving, offCache, out RfCullStats offStats);
        Assert.Equal(1, on);
        Assert.Equal(1, off);
        Assert.Equal(1, onStats.Survived);
        Assert.Equal(1, offStats.Survived);
        Assert.Equal(100.0, onCache[0] / offCache[0], 9);

        // Direct kernel with the same boresights matches the prevalidated cache's receiver pattern.
        var fe = new FrontEndConfig
        {
            FalseAlarmProbabilityPfa = 1e-6,
            CfarReferenceCellsHalfN = 8,
            NonCoherentIntegrationsN = 1,
            MlcNotchHalfWidthMps = 25.0,
            BlindSpeedHalfWidthMps = 15.0,
            MonopulseSlopeKm = 1.5,
            GlintFactor = 0.10,
            LookDownClutterSigma0Lin = 0.0,
            ChaffInCellRcsM2 = 0.0,
        };
        RfDetection[] det = new RfDetection[1];
        var rngOn = Xoroshiro128Plus.FromSeed(77);
        Assert.Equal(1, FrontEndReceiver.EvaluateRwrEsm([isotropic], in rwrRx, in fe, rwrPos, new Vec3d(1, 0, 0), ref rngOn, det));
        double directOnSinr = det[0].SinrLin;
        var rngOff = Xoroshiro128Plus.FromSeed(78);
        Assert.Equal(1, FrontEndReceiver.EvaluateRwrEsm([isotropic], in rwrRx, in fe, rwrPos, new Vec3d(0, 1, 0), ref rngOff, det));
        double directOffSinr = det[0].SinrLin;
        Assert.Equal(100.0, directOnSinr / directOffSinr, 9);
        var rngCache = Xoroshiro128Plus.FromSeed(77);
        Assert.Equal(1, FrontEndReceiver.EvaluateRwrEsmPrevalidated([isotropic], in rwrRx, in fe, rwrPos, new Vec3d(1, 0, 0), onCache, ref rngCache, det));
        Assert.Equal(directOnSinr, det[0].SinrLin, 12);
        var rngCacheOff = Xoroshiro128Plus.FromSeed(78);
        Assert.Equal(1, FrontEndReceiver.EvaluateRwrEsmPrevalidated([isotropic], in rwrRx, in fe, rwrPos, new Vec3d(0, 1, 0), offCache, ref rngCacheOff, det));
        Assert.Equal(directOffSinr, det[0].SinrLin, 12);
    }

    private static RfTargetDescriptor MakeRadarTarget(Vec3d positionM, Quatd bodyToWorld) => new()
    {
        PositionM = positionM,
        BodyToWorld = bodyToWorld,
        Rcs = new RcsProfile { NoseRcsM2 = 3.0, BeamRcsM2 = 15.0, TailRcsM2 = 5.0 },
        PhysicalLengthM = 12.0,
        SwerlingCase = 1,
    };
}
