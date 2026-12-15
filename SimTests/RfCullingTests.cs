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
        double re = (4.0 / 3.0) * 6_371_000.0;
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
    public void CullingFunnelEnforcesAllFiveStagesPreservesSidelobeAndOneWayRwrAndAllocatesZeroBytes()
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
            ReferenceRcsM2 = 5.0,
            Antenna = new RfAntennaPattern
            {
                MainlobeGainLin = 2000.0,
                HalfBeamwidthRad = 0.06,
                SidelobeFloorLin = 1e-3, // -30 dB sidelobe floor
            },
        };

        // Low-altitude receiver at 10 m -> 4/3-Earth horizon to 10 m target is ~26.1 km
        var lowPos = new Vec3d(0, 0, 10);
        var boresight = new Vec3d(1, 0, 0);

        RfEmission[] emissions =
        [
            // 0: Wrong band (UHF) -> culled at step 1
            new RfEmission
            {
                Band = RfBand.Uhf,
                PositionM = new Vec3d(5_000, 0, 10),
                CenterFrequencyHz = 500e6,
                ErpW = 1e6,
            },
            // 1: Beyond 4/3-Earth horizon (60 km at 10 m vs 10 m) -> culled at step 2
            new RfEmission
            {
                Band = RfBand.X,
                PositionM = new Vec3d(60_000, 0, 10),
                CenterFrequencyHz = 10e9,
                ErpW = 1e9,
            },
            // 2: Inside horizon (high alt 5 km -> horizon > 290 km), 10 kW ERP: too weak for 2-way R^-4 -> culled at step 3,
            //    yet strong enough for 1-way R^-2 RWR!
            new RfEmission
            {
                Band = RfBand.X,
                PositionM = new Vec3d(200_000, 0, 5_000),
                CenterFrequencyHz = 10e9,
                ErpW = 1e4,
            },
            // 3: Off-boresight (90 deg) emitter: passes 2-way mainlobe MDS, but sidelobe power < MDS -> culled at step 4
            new RfEmission
            {
                Band = RfBand.X,
                PositionM = new Vec3d(0, 20_000, 5_000),
                CenterFrequencyHz = 10e9,
                ErpW = 1e8,
            },
            // 4: Off-boresight (90 deg) strong stand-off jammer (1-way R^-2, sidelobe power >= MDS) -> MUST SURVIVE step 4!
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

        int count = RfCulling.FilterEmissions(emissions, in radarRx, lowPos, boresight, clearTerrain, surviving, out RfCullStats stats);
        Assert.Equal(1, count);
        Assert.Equal(4, surviving[0]); // off-boresight stand-off jammer survives!
        Assert.Equal(1, stats.CulledByBand);
        Assert.Equal(1, stats.CulledByHorizon);
        Assert.Equal(1, stats.CulledBySensitivityRange);
        Assert.Equal(1, stats.CulledByAperture);
        Assert.Equal(0, stats.CulledByTerrainLos);
        Assert.Equal(1, stats.Survived);
        // Only the 1 candidate surviving steps 1-4 triggered ITerrainService.RaycastLos
        Assert.Equal(1, clearTerrain.RaycastCalls);

        // 1-way RWR receiver must detect emission #2 far beyond 2-way radar range
        RfReceiverSpec rwrRx = radarRx with
        {
            Role = RfReceiverRole.OneWayIntercept,
            Antenna = new RfAntennaPattern { MainlobeGainLin = 2.0, HalfBeamwidthRad = Math.PI, SidelobeFloorLin = 1.0 },
        };
        int rwrCount = RfCulling.FilterEmissions(emissions, in rwrRx, lowPos, boresight, clearTerrain, surviving, out RfCullStats rwrStats);
        Assert.Equal(3, rwrCount); // emissions 2, 3, 4 survive 1-way RWR
        Assert.Equal(0, rwrStats.CulledBySensitivityRange);

        // Terrain masking culls surviving emitters at step 5
        var occludedTerrain = new CountingTerrainService(occlude: true);
        int occludedCount = RfCulling.FilterEmissions(emissions, in radarRx, lowPos, boresight, occludedTerrain, surviving, out RfCullStats occludedStats);
        Assert.Equal(0, occludedCount);
        Assert.Equal(1, occludedStats.CulledByTerrainLos);

        // Warmed zero-allocation and zero Gen-0 collection gate
        for (int i = 0; i < 16; i++)
        {
            RfCulling.FilterEmissions(emissions, in radarRx, lowPos, boresight, clearTerrain, surviving, out _);
        }

        int gen0Before = GC.CollectionCount(0);
        long bytesBefore = GC.GetAllocatedBytesForCurrentThread();
        for (int i = 0; i < 200; i++)
        {
            RfCulling.FilterEmissions(emissions, in radarRx, lowPos, boresight, clearTerrain, surviving, out _);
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

        var badRx = new RfReceiverSpec
        {
            Role = RfReceiverRole.OneWayIntercept,
            Passband = RfBand.X,
            MinDetectableSignalW = double.NaN,
            Antenna = new RfAntennaPattern { MainlobeGainLin = 10.0, HalfBeamwidthRad = 0.5, SidelobeFloorLin = 0.0 },
        };
        int[] surviving = new int[1];
        Assert.Throws<ArgumentOutOfRangeException>(() =>
            RfCulling.FilterEmissions(ReadOnlySpan<RfEmission>.Empty, in badRx, new Vec3d(0, 0, 100), new Vec3d(1, 0, 0), new CountingTerrainService(), surviving, out _));
    }
}
