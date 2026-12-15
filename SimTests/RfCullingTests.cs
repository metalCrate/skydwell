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

    [Fact]
    public void RfMathMatchesAnalyticalReferenceEquations()
    {
        // 1. 4/3-Earth RF horizon: sqrt(2 * Re * h1) + sqrt(2 * Re * h2)
        double re = 8_495_000.0;
        double expectedHorizon = Math.Sqrt(2.0 * re * 100.0) + Math.Sqrt(2.0 * re * 10_000.0);
        Assert.Equal(expectedHorizon, RfMath.ComputeRadioHorizonM(100.0, 10_000.0), 6);

        // 2. ITU-R P.676 atmospheric attenuation peaks at 60 GHz O2 and decays with altitude
        double gamma10 = RfMath.ComputeSpecificAttenuationDbPerKm(10e9, 0.0);
        double gamma22 = RfMath.ComputeSpecificAttenuationDbPerKm(22.2e9, 0.0);
        double gamma60 = RfMath.ComputeSpecificAttenuationDbPerKm(60e9, 0.0);
        double gamma60High = RfMath.ComputeSpecificAttenuationDbPerKm(60e9, 10_000.0);
        Assert.True(gamma22 > gamma10);
        Assert.True(gamma60 > gamma22);
        Assert.True(gamma60High < gamma60);
        double atmTwoWay = RfMath.ComputeAtmosphericLossLin(10_000.0, 10e9, 0.0, twoWay: true);
        Assert.Equal(Math.Pow(10.0, 0.1 * (2.0 * gamma10 * 10.0)), atmTwoWay, 9);

        // 3. 1-way (R^-2), 2-way monostatic (R^-4), and bistatic (R_tx^2 * R_rx^2) received power
        double wavelength = RfMath.SpeedOfLightMps / 10e9;
        double pr1Way10 = RfMath.ComputeOneWayReceivedPowerW(1000.0, 100.0, 10.0, wavelength, 10_000.0);
        double pr1Way20 = RfMath.ComputeOneWayReceivedPowerW(1000.0, 100.0, 10.0, wavelength, 20_000.0);
        Assert.Equal(4.0, pr1Way10 / pr1Way20, 9);

        double pr2Way10 = RfMath.ComputeTwoWayReceivedPowerW(1000.0, 100.0, 100.0, wavelength, 5.0, 10_000.0);
        double pr2Way20 = RfMath.ComputeTwoWayReceivedPowerW(1000.0, 100.0, 100.0, wavelength, 5.0, 20_000.0);
        Assert.Equal(16.0, pr2Way10 / pr2Way20, 9);

        double prBistaticMono = RfMath.ComputeBistaticReceivedPowerW(
            1000.0, 100.0, 100.0, wavelength, 5.0,
            new Vec3d(0, 0, 1000), new Vec3d(10_000, 0, 1000), new Vec3d(0, 0, 1000));
        Assert.True(Math.Abs(prBistaticMono - pr2Way10) <= 1e-12 * pr2Way10);

        // 4. Thermal noise floor N0 = kB * T0 * Fn * Bn
        double n0 = RfMath.ComputeThermalNoisePowerW(noiseFigureLin: 2.0, bandwidthHz: 1e6);
        double expectedN0 = 1.380649e-23 * 290.0 * 2.0 * 1e6;
        Assert.True(Math.Abs(n0 - expectedN0) <= 1e-12 * expectedN0);

        // 5. Self-screening J/S == minJsLin at burn-through range R_BT, plus stand-off J/S
        double rBt = RfMath.ComputeBurnThroughRangeM(
            radarPowerW: 50_000.0,
            radarGainLin: 1000.0,
            targetRcsM2: 2.0,
            jammerBandwidthHz: 20e6,
            radarBandwidthHz: 2e6,
            jammerPowerW: 500.0,
            jammerAntennaGainLin: 4.0,
            minJsLin: 1.0);
        double jsAtBt = RfMath.ComputeSelfScreeningJsLin(
            jammerPowerW: 500.0,
            jammerAntennaGainLin: 4.0,
            rangeM: rBt,
            radarPowerW: 50_000.0,
            radarGainLin: 1000.0,
            targetRcsM2: 2.0,
            radarBandwidthHz: 2e6,
            jammerBandwidthHz: 20e6);
        Assert.Equal(1.0, jsAtBt, 9);

        double sojJs = RfMath.ComputeStandOffJsLin(
            jammerPowerW: 2000.0,
            jammerAntennaGainLin: 10.0,
            radarRxGainTowardJammerLin: 0.01,
            jammerRangeM: 80_000.0,
            radarPowerW: 50_000.0,
            radarMainGainLin: 1000.0,
            targetRcsM2: 2.0,
            targetRangeM: 40_000.0,
            radarBandwidthHz: 2e6,
            jammerBandwidthHz: 20e6);
        Assert.True(sojJs > 0.0 && double.IsFinite(sojJs));

        // 6. Unambiguous range & velocity
        Assert.Equal(RfMath.SpeedOfLightMps / 20_000.0, RfMath.ComputeUnambiguousRangeM(10_000.0), 6);
        Assert.Equal(150.0, RfMath.ComputeUnambiguousVelocityMps(0.03, 10_000.0), 9);

        // 7. Aspect-dependent RCS
        var profile = new RcsProfile { NoseRcsM2 = 1.0, BeamRcsM2 = 10.0, TailRcsM2 = 3.0 };
        Assert.Equal(1.0, RfMath.QueryRcsM2(in profile, new Vec3d(1, 0, 0), new Vec3d(1, 0, 0), RfBand.X), 9);
        Assert.Equal(10.0, RfMath.QueryRcsM2(in profile, new Vec3d(0, 1, 0), new Vec3d(0, 1, 0), RfBand.X), 9);
        Assert.Equal(3.0, RfMath.QueryRcsM2(in profile, new Vec3d(-1, 0, 0), new Vec3d(-1, 0, 0), RfBand.X), 9);
    }

    [Fact]
    public void FilterEmissionsAndFilterTargetsEnforceAllFiveStagesAndAllocateZeroBytes()
    {
        var radarRx = new RfReceiverSpec
        {
            Role = RfReceiverRole.TwoWayRadar,
            Passband = RfBand.X,
            Coherence = RfCoherenceMode.CoherentPulseDoppler,
            AngleTracker = RfAngleTrackerKind.Monopulse,
            Steering = RfSteeringKind.Esa,
            Polarization = RfPolarization.Horizontal,
            EccmFlags = RfEccmCapabilities.SidelobeBlanking | RfEccmCapabilities.LeadingEdge,
            CenterFrequencyHz = 10e9,
            BandwidthHz = 2e6,
            NoiseFigureLin = 2.5,
            MinDetectableSignalW = 1e-13,
            SystemLossLin = 2.0,
            Antenna = new RfAntennaPattern
            {
                MainlobeGainLin = 2000.0,
                HalfBeamwidthRad = 0.06,
                SidelobeFloorLin = 1e-3, // -30 dB sidelobe floor
            },
        };

        var radarTx = new RfEmission
        {
            Band = RfBand.X,
            WaveformKind = RfWaveformKind.PulseDopplerMprf,
            CenterFrequencyHz = 10e9,
            PeakPowerW = 200_000.0,
            SystemLossLin = 1.5,
            Antenna = radarRx.Antenna,
        };

        var lowPos = new Vec3d(0, 0, 10);
        var boresight = new Vec3d(1, 0, 0);

        // --- Part A: 1-way RF bus emission culling (RWR/ESM + 1-way jammers) ---
        RfEmission[] emissions =
        [
            // 0: Wrong band (UHF) -> culled at step 1
            new RfEmission
            {
                Band = RfBand.Uhf,
                WaveformKind = RfWaveformKind.NoiseJammer,
                PositionM = new Vec3d(5_000, 0, 10),
                CenterFrequencyHz = 500e6,
                ErpW = 1e6,
            },
            // 1: Beyond 4/3-Earth horizon (60 km at 10 m vs 10 m) -> culled at step 2
            new RfEmission
            {
                Band = RfBand.X,
                WaveformKind = RfWaveformKind.NoiseJammer,
                PositionM = new Vec3d(60_000, 0, 10),
                CenterFrequencyHz = 10e9,
                ErpW = 1e9,
            },
            // 2: Inside horizon (high alt 5 km), 10 kW ERP: culled for jammer MDS if weak, OR survives 1-way RWR
            new RfEmission
            {
                Band = RfBand.X,
                WaveformKind = RfWaveformKind.PulseDopplerMprf,
                PositionM = new Vec3d(200_000, 0, 5_000),
                CenterFrequencyHz = 10e9,
                ErpW = 1e4,
            },
            // 3: Off-boresight (90 deg) weak jammer: passes 1-way mainlobe MDS, but sidelobe power < MDS -> culled at step 3
            new RfEmission
            {
                Band = RfBand.X,
                WaveformKind = RfWaveformKind.NoiseJammer,
                PositionM = new Vec3d(0, 20_000, 5_000),
                CenterFrequencyHz = 10e9,
                ErpW = 5.0,
            },
            // 4: Off-boresight (90 deg) strong stand-off jammer (1-way R^-2, sidelobe power >= MDS) -> MUST SURVIVE step 3!
            new RfEmission
            {
                Band = RfBand.X,
                WaveformKind = RfWaveformKind.NoiseJammer,
                PositionM = new Vec3d(0, 20_000, 5_000),
                CenterFrequencyHz = 10e9,
                ErpW = 1e6,
            },
        ];

        Span<int> surviving = stackalloc int[emissions.Length];
        var clearTerrain = new CountingTerrainService(occlude: false);

        int jamCount = RfCulling.FilterEmissions(emissions, in radarRx, lowPos, boresight, clearTerrain, surviving, out RfCullStats jamStats);
        Assert.Equal(1, jamCount);
        Assert.Equal(4, surviving[0]); // off-boresight stand-off jammer survives!
        Assert.Equal(2, jamStats.CulledByBand); // #0 (UHF) + #2 (non-jammer emission on TwoWayRadar bus)
        Assert.Equal(1, jamStats.CulledByRangeHorizonMds); // #1 (horizon)
        Assert.Equal(1, jamStats.CulledByAperture); // #3 (weak sidelobe)
        Assert.Equal(1, clearTerrain.RaycastCalls); // only #4 triggered RaycastLos

        // 1-way RWR receiver detects #2, #3, #4 (even #2 at 200 km far beyond 2-way radar range)
        RfReceiverSpec rwrRx = radarRx with
        {
            Role = RfReceiverRole.OneWayIntercept,
            Antenna = new RfAntennaPattern { MainlobeGainLin = 4.0, HalfBeamwidthRad = Math.PI, SidelobeFloorLin = 1.0 },
        };
        int rwrCount = RfCulling.FilterEmissions(emissions, in rwrRx, lowPos, boresight, clearTerrain, surviving, out RfCullStats rwrStats);
        Assert.Equal(3, rwrCount);
        Assert.Equal(1, rwrStats.CulledByBand);
        Assert.Equal(1, rwrStats.CulledByRangeHorizonMds);

        // Origin altitude offset lifts 10 m -> 2010 m MSL, extending 4/3-Earth horizon past 60 km so #1 survives!
        int liftedCount = RfCulling.FilterEmissions(
            emissions, in rwrRx, lowPos, boresight, clearTerrain, surviving, out RfCullStats liftedStats, originAltitudeM: 2000.0);
        Assert.Equal(4, liftedCount);
        Assert.Equal(0, liftedStats.CulledByRangeHorizonMds);

        // --- Part B: 2-way radar target skin culling using target aspect/band RCS ---
        RfTargetDescriptor[] targets =
        [
            // 0: Beyond 4/3-Earth horizon at 10 m MSL -> culled at step 2
            new RfTargetDescriptor
            {
                PositionM = new Vec3d(60_000, 0, 10),
                BodyToWorld = new Quatd(0, 0, 0, 1),
                Rcs = new RcsProfile { NoseRcsM2 = 10.0, BeamRcsM2 = 20.0, TailRcsM2 = 10.0 },
            },
            // 1: Nose-on stealthy target at 120 km -> 2-way R^-4 below MDS -> culled at step 2
            new RfTargetDescriptor
            {
                PositionM = new Vec3d(120_000, 0, 5_000),
                BodyToWorld = new Quatd(0, 0, 0, 1),
                Rcs = new RcsProfile { NoseRcsM2 = 0.001, BeamRcsM2 = 1.0, TailRcsM2 = 0.5 },
            },
            // 2: Off-boresight (90 deg) target -> culled by aperture/sidelobe at step 3
            new RfTargetDescriptor
            {
                PositionM = new Vec3d(0, 30_000, 5_000),
                BodyToWorld = new Quatd(0, 0, 0, 1),
                Rcs = new RcsProfile { NoseRcsM2 = 5.0, BeamRcsM2 = 10.0, TailRcsM2 = 5.0 },
            },
            // 3: In-beam fighter at 40 km -> survives!
            new RfTargetDescriptor
            {
                PositionM = new Vec3d(40_000, 0, 1_000),
                BodyToWorld = new Quatd(0, 0, 0, 1),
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

        // Warmed zero-allocation and zero Gen-0 collection gate for both FilterEmissions and FilterTargets
        for (int i = 0; i < 16; i++)
        {
            RfCulling.FilterEmissions(emissions, in radarRx, lowPos, boresight, clearTerrain, surviving, out _);
            RfCulling.FilterTargets(targets, in radarTx, in radarRx, lowPos, boresight, targetTerrain, surviving, out _);
        }

        int gen0Before = GC.CollectionCount(0);
        long bytesBefore = GC.GetAllocatedBytesForCurrentThread();
        for (int i = 0; i < 200; i++)
        {
            RfCulling.FilterEmissions(emissions, in radarRx, lowPos, boresight, clearTerrain, surviving, out _);
            RfCulling.FilterTargets(targets, in radarTx, in radarRx, lowPos, boresight, targetTerrain, surviving, out _);
        }
        long bytesAfter = GC.GetAllocatedBytesForCurrentThread();
        int gen0After = GC.CollectionCount(0);
        Assert.Equal(0, bytesAfter - bytesBefore);
        Assert.Equal(gen0Before, gen0After);
    }

    [Fact]
    public void RejectsNonfiniteAndInvalidRfInputs()
    {
        Assert.Throws<ArgumentOutOfRangeException>(() => RfMath.ComputeRadioHorizonM(double.NaN, 100.0));
        Assert.Throws<ArgumentOutOfRangeException>(() => RfMath.ComputeSpecificAttenuationDbPerKm(0.0, 0.0));
        Assert.Throws<ArgumentOutOfRangeException>(() => RfMath.ComputeThermalNoisePowerW(0.0, 1e6));
        Assert.Throws<ArgumentOutOfRangeException>(() => RfMath.ComputeUnambiguousRangeM(-100.0));
        Assert.Throws<ArgumentOutOfRangeException>(() => RfMath.ComputeUnambiguousVelocityMps(0.03, double.PositiveInfinity));

        var badMdsRx = new RfReceiverSpec
        {
            Role = RfReceiverRole.OneWayIntercept,
            Passband = RfBand.X,
            MinDetectableSignalW = double.NaN,
            SystemLossLin = 1.0,
            Antenna = new RfAntennaPattern { MainlobeGainLin = 10.0, HalfBeamwidthRad = 0.5, SidelobeFloorLin = 0.0 },
        };
        int[] surviving = new int[1];
        Assert.Throws<ArgumentOutOfRangeException>(() =>
            RfCulling.FilterEmissions(ReadOnlySpan<RfEmission>.Empty, in badMdsRx, new Vec3d(0, 0, 100), new Vec3d(1, 0, 0), new CountingTerrainService(), surviving, out _));

        // F5: Invalid SystemLossLin must throw, never silently coerce to 1.0.
        var badLossRx = badMdsRx with { MinDetectableSignalW = 1e-12, SystemLossLin = 0.0 };
        Assert.Throws<ArgumentOutOfRangeException>(() =>
            RfCulling.FilterEmissions(ReadOnlySpan<RfEmission>.Empty, in badLossRx, new Vec3d(0, 0, 100), new Vec3d(1, 0, 0), new CountingTerrainService(), surviving, out _));
    }
}
