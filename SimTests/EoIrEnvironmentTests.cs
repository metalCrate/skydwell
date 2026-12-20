using System;
using System.Collections.Generic;
using System.IO;
using System.Reflection;
using System.Runtime.CompilerServices;
using SimCli;
using SimCore;
using SimCore.Contracts;
using Xunit;

namespace SimTests;

public sealed class EoIrEnvironmentTests
{
    private const double Pi = Math.PI;

    [Fact]
    public void RadiantPrimitiveIsBlindValueTypeWithoutFactionOrFlareDiscriminators()
    {
        Assert.False(RuntimeHelpers.IsReferenceOrContainsReferences<RadiantPrimitive>());
        string[] forbidden = ["EntityHandle", "EntityKind", "IsFlare", "FlareKind", "AfterburnerOn", "Faction"];
        foreach (PropertyInfo property in typeof(RadiantPrimitive).GetProperties(BindingFlags.Public | BindingFlags.Instance))
        {
            Assert.DoesNotContain(property.Name, forbidden);
        }

        foreach (FieldInfo field in typeof(RadiantPrimitive).GetFields(BindingFlags.Public | BindingFlags.Instance))
        {
            Assert.DoesNotContain(field.Name, forbidden);
        }

        Assert.Contains(typeof(RadiantPrimitive).GetProperty(nameof(RadiantPrimitive.VelocityMps))!, typeof(RadiantPrimitive).GetProperties());
        Assert.DoesNotContain(typeof(RadiantPrimitive).GetProperties(), p => p.Name.Contains("Entity", StringComparison.Ordinal));
    }

    [Fact]
    public void HorizonSplitUsesOpticalGeometricForEoIrAndRfFourThirdsForLegacyRf()
    {
        double optical = OpticalMath.ComputeOpticalHorizonM(100.0, 1000.0);
        double rf = OpticalMath.ComputeRfHorizonM(100.0, 1000.0);
        Assert.True(optical < rf);
        Assert.Equal(optical, OpticalMath.ComputeHorizonM(100.0, 1000.0, HorizonModel.OpticalGeometric), 9);
        Assert.Equal(rf, OpticalMath.ComputeHorizonM(100.0, 1000.0, HorizonModel.RfFourThirds), 9);
        Assert.True(optical > 148_000.0 && optical < 149_500.0);
        Assert.True(rf > 170_500.0 && rf < 172_500.0);
        Assert.Throws<ArgumentOutOfRangeException>(() => OpticalMath.ComputeOpticalHorizonM(-1.0, 100.0));
        Assert.Throws<ArgumentOutOfRangeException>(() => OpticalMath.ComputeHorizonM(100.0, 100.0, (HorizonModel)7));

        SimDefSet assets = LoadEnvironmentAssets(terrainMaterial: "Grassland", boundsNm: 220.0);
        AtmosphereService atmosphere = assets.Atmospheres["air.simdef"];
        PlanarTerrainService terrain = assets.Terrains["terrain.simdef"];
        var fromM = new Vec3d(0.0, 0.0, 100.0);
        var toM = new Vec3d(160_000.0, 0.0, 1000.0);

        // RF four-thirds sees through the 160 km, 100 m -> 1000 m link; optical geometry does not.
        Assert.False(terrain.RaycastLos(fromM, toM, HorizonModel.RfFourThirds).Occluded);
        Assert.True(terrain.RaycastLos(fromM, toM, HorizonModel.OpticalGeometric).Occluded);
        Assert.Equal(
            terrain.RaycastLos(fromM, toM, HorizonModel.RfFourThirds),
            terrain.RaycastLos(fromM, toM));
        Assert.Equal(
            terrain.RaycastLos(fromM, toM, HorizonModel.RfFourThirds),
            ((ITerrainService)terrain).RaycastLos(fromM, toM));

        var environment = new OpticalEnvironment { Atmosphere = atmosphere };
        var request = new OpticalPathRequest
        {
            FromM = fromM,
            ToM = toM,
            Bands = SpectralBandMask.MwirCont,
            Target = new RadiantPrimitive { ProjectedAreaM2 = 1.0 },
        };
        OpticalPathResult result = OpticalPathIntegrator.Evaluate(environment, request);
        Assert.Equal(OpticalObstruction.Horizon, result.Obstruction);
        Assert.True(result.OccludedByHorizon);
        Assert.False(result.OccludedByTerrain);
        Assert.Equal(optical, result.HorizonLimitM, 9);
        Assert.Equal(0.0, result.GetTransmittanceLin(SpectralBand.MwirCont));
        Assert.Equal(0.0, result.GetSignedContrastIrradianceWm2(SpectralBand.MwirCont));

        // The legacy two-argument contract remains the RF four-thirds model.
        Assert.Equal(HorizonModel.RfFourThirds, default(HorizonModel));
        Assert.Equal(OpticalMath.RfFourThirdsRadiusM, 8_495_000.0);
        Assert.Equal(OpticalMath.OpticalEarthRadiusM, 6_371_000.0);
    }

    [Fact]
    public void TerrainOcclusionIsReportedSeparatelyFromHorizon()
    {
        SimDefSet assets = LoadEnvironmentAssets(terrainMaterial: "Grassland", boundsNm: 220.0, slopeXRad: 0.01);
        var environment = new OpticalEnvironment
        {
            Atmosphere = assets.Atmospheres["air.simdef"],
            Terrain = assets.Terrains["terrain.simdef"],
        };
        var request = new OpticalPathRequest
        {
            FromM = new Vec3d(0.0, 0.0, 50.0),
            ToM = new Vec3d(5000.0, 0.0, 20.0),
            Bands = SpectralBandMask.Lwir | SpectralBandMask.MwirCont,
            Target = new RadiantPrimitive { ProjectedAreaM2 = 1.0 },
        };
        OpticalPathResult result = OpticalPathIntegrator.Evaluate(environment, request);
        Assert.Equal(OpticalObstruction.Terrain, result.Obstruction);
        Assert.True(result.OccludedByTerrain);
        Assert.False(result.OccludedByHorizon);
        Assert.Equal(OpticalObstruction.Terrain, result.Obstruction);
        Assert.Equal(0.0, result.GetBackgroundRadianceWm2Sr(SpectralBand.Lwir));
    }

    [Fact]
    public void ClearAirBeerLambertAndTwoTermCo2PlumeMatchFreezeConstants()
    {
        SimDefSet assets = LoadEnvironmentAssets();
        var environment = new OpticalEnvironment { Atmosphere = assets.Atmospheres["air.simdef"] };

        double H2O = 2000.0;
        double gas = 7500.0;
        double aer = 1500.0;
        double Column(double h1, double h2, double rangeM, double scale)
        {
            if (Math.Abs(h2 - h1) < 1e-9)
            {
                return (rangeM / 1000.0) * Math.Exp(-h1 / scale);
            }

            return (rangeM / 1000.0) * (Math.Exp(-h1 / scale) - Math.Exp(-h2 / scale)) / ((h2 - h1) / scale);
        }

        double mwirSl = OpticalPathIntegrator.ComputeClearAirTransmittance(SpectralBand.MwirCont, 0.0, 10_000.0, 10_000.0, environment);
        double expectedMwirSl = Math.Exp(-((0.06 * Column(0, 10_000, 10_000, H2O)) + (0.05 * Column(0, 10_000, 10_000, gas)) + (0.04 * Column(0, 10_000, 10_000, aer))));
        Assert.Equal(expectedMwirSl, mwirSl, 12);
        Assert.InRange(mwirSl, 0.60, 0.67);

        double colCo2Sl = Column(0, 10_000, 10_000, gas);
        double plumeShapeSl = (0.65 * Math.Exp(-4.5 * colCo2Sl)) + (0.35 * Math.Exp(-0.12 * colCo2Sl));
        double expectedPlumeSl = plumeShapeSl * Math.Exp(-((0.06 * Column(0, 10_000, 10_000, H2O)) + (0.04 * Column(0, 10_000, 10_000, aer))));
        double plumeSl = OpticalPathIntegrator.ComputeClearAirTransmittance(SpectralBand.MwirPlume, 0.0, 10_000.0, 10_000.0, environment);
        Assert.Equal(expectedPlumeSl, plumeSl, 12);
        Assert.True(plumeSl < mwirSl * 0.35);

        double mwirFl = OpticalPathIntegrator.ComputeClearAirTransmittance(SpectralBand.MwirCont, 10_000.0, 10_000.0, 10_000.0, environment);
        double colCo2Fl = Column(10_000, 10_000, 10_000, gas);
        double expectedMwirFl = Math.Exp(-((0.06 * Column(10_000, 10_000, 10_000, H2O)) + (0.05 * colCo2Fl) + (0.04 * Column(10_000, 10_000, 10_000, aer))));
        Assert.Equal(expectedMwirFl, mwirFl, 12);
        Assert.InRange(mwirFl, 0.85, 0.90);

        double plumeFl = OpticalPathIntegrator.ComputeClearAirTransmittance(SpectralBand.MwirPlume, 10_000.0, 10_000.0, 10_000.0, environment);
        double expectedPlumeFl = ((0.65 * Math.Exp(-4.5 * colCo2Fl)) + (0.35 * Math.Exp(-0.12 * colCo2Fl))) *
            Math.Exp(-((0.06 * Column(10_000, 10_000, 10_000, H2O)) + (0.04 * Column(10_000, 10_000, 10_000, aer))));
        Assert.Equal(expectedPlumeFl, plumeFl, 12);
        Assert.True(plumeFl > mwirFl * 0.2);
        Assert.Equal(1.0, OpticalPathIntegrator.ComputeClearAirTransmittance(SpectralBand.Lwir, 5000.0, 5000.0, 0.0, environment));

        // Humid marine LWIR uses the 1.5 power water-vapour scaling and is more opaque than dry air.
        var humid = new OpticalEnvironment { Atmosphere = assets.Atmospheres["air.simdef"], WaterVaporDensityGm3 = 20.0 };
        double dryLwir = OpticalPathIntegrator.ComputeClearAirTransmittance(SpectralBand.Lwir, 0.0, 0.0, 10_000.0, environment);
        double humidLwir = OpticalPathIntegrator.ComputeClearAirTransmittance(SpectralBand.Lwir, 0.0, 0.0, 10_000.0, humid);
        double humidScale = Math.Pow(20.0 / 7.5, 1.5);
        double expectedHumidLwir = Math.Exp(-(0.12 * humidScale * 10.0 + 0.01 * 10.0 * Math.Exp(0.0) + 0.02 * 10.0 * Math.Exp(0.0)));
        double expectedHumidLwirExact = Math.Exp(-((0.12 * humidScale * Column(0, 0, 10_000, H2O)) + (0.01 * Column(0, 0, 10_000, gas)) + (0.02 * Column(0, 0, 10_000, aer))));
        Assert.Equal(expectedHumidLwirExact, humidLwir, 12);
        Assert.True(expectedHumidLwir > 0.0);
        Assert.True(humidLwir < dryLwir);
    }

    [Fact]
    public void DenseCumulusIsOpticallyOpaqueInEveryBandWhileXBandRadarStaysTransparent()
    {
        var clouds = new CloudVolumeField(4);
        int index = clouds.Add(new Vec3d(-500.0, -500.0, 500.0), new Vec3d(500.0, 500.0, 620.0), 5.0e-4);
        Assert.Equal(0, index);
        Assert.Equal(1, clouds.Count);
        Assert.Equal(5.0e-4, clouds.SampleLwcKgM3(new Vec3d(0.0, 0.0, 560.0)));
        Assert.Equal(0.0, clouds.SampleLwcKgM3(new Vec3d(0.0, 0.0, 499.0)));
        Assert.True(clouds.TryFindFirstCloudEntry(new Vec3d(-800.0, 0.0, 560.0), new Vec3d(1.0, 0.0, 0.0), 2000.0, out double entry));
        Assert.Equal(300.0, entry, 9);
        Assert.True(clouds.TryFindFirstCloudEntry(new Vec3d(0.0, 0.0, 560.0), new Vec3d(0.0, 0.0, 1.0), 2000.0, out double insideEntry));
        Assert.Equal(0.0, insideEntry);

        var fromM = new Vec3d(0.0, 0.0, 500.0);
        var toM = new Vec3d(0.0, 0.0, 620.0);
        for (int bandIndex = 0; bandIndex < 6; bandIndex++)
        {
            var band = (SpectralBand)bandIndex;
            double depth = clouds.ComputeOpticalDepth(fromM, toM, band);
            double transmittance = clouds.ComputePathTransmittance(fromM, toM, band);
            Assert.True(depth >= 7.0, $"{band} depth {depth}");
            Assert.True(transmittance < 1e-3, $"{band} transmittance {transmittance}");
        }

        Assert.True(clouds.ComputeOpticalDepth(fromM, toM, SpectralBand.Laser1064) >= 7.0);
        Assert.True(clouds.ComputeOpticalDepth(fromM, toM, SpectralBand.Laser1540) >= 7.0);
        Assert.True(clouds.ComputeOpticalDepth(fromM, toM, SpectralBand.Laser10600) >= 7.0);

        double rfAttenuation = clouds.ComputeRfPathAttenuationLin(fromM, toM, 10.0e9);
        double rfTransmittance = clouds.ComputeRfPathTransmittanceLin(fromM, toM, 10.0e9);
        Assert.True(rfAttenuation >= 1.0);
        Assert.InRange(rfAttenuation, 1.0001, 1.002);
        Assert.True(rfTransmittance > 0.99);
        Assert.Equal(1.0, rfAttenuation * rfTransmittance, 12);

        // Off-axis ray misses entirely; clearing resets state and digest.
        Assert.Equal(0.0, clouds.ComputeOpticalDepth(new Vec3d(-800.0, 600.0, 560.0), new Vec3d(-700.0, 600.0, 560.0), SpectralBand.MwirCont));
        Assert.False(clouds.TryFindFirstCloudEntry(new Vec3d(-800.0, 600.0, 560.0), new Vec3d(-1.0, 0.0, 0.0), 2000.0, out _));
        ulong populatedDigest = clouds.ComputeStateDigest();
        Assert.Equal(populatedDigest, clouds.ComputeStateDigest());
        clouds.Clear();
        Assert.Equal(0, clouds.Count);
        Assert.NotEqual(populatedDigest, clouds.ComputeStateDigest());
        Assert.Equal(0.0, clouds.ComputeOpticalDepth(fromM, toM, SpectralBand.Lwir));
        Assert.Throws<ArgumentOutOfRangeException>(() => clouds.Add(new Vec3d(1, 1, 1), new Vec3d(0, 0, 0), 1e-4));
        Assert.Throws<ArgumentOutOfRangeException>(() => clouds.Add(new Vec3d(0, 0, 0), new Vec3d(1, 1, 1), 0.0));
    }

    [Fact]
    public void TrueBackgroundTerminationYieldsWarmTerrainWarmCloudDeckAndDaytimeSkySilhouettes()
    {
        SimDefSet assets = LoadEnvironmentAssets(terrainMaterial: "Grassland", boundsNm: 220.0);
        AtmosphereService atmosphere = assets.Atmospheres["air.simdef"];
        PlanarTerrainService terrain = assets.Terrains["terrain.simdef"];
        var environment = new OpticalEnvironment
        {
            Atmosphere = atmosphere,
            Terrain = terrain,
            TerrainTemperatureK = 320.0,
            SunDirectionWorld = new Vec3d(0.0, 0.0, 1.0),
        };

        // Cool low target against warm ground seen from above.
        var terrainTarget = new RadiantPrimitive
        {
            ProjectedAreaM2 = 0.5,
            IntensitiesWsr = WithBand(default, SpectralBand.Lwir, 5.0),
        };
        OpticalPathResult againstTerrain = OpticalPathIntegrator.Evaluate(
            environment,
            new OpticalPathRequest
            {
                FromM = new Vec3d(0.0, 0.0, 1500.0),
                ToM = new Vec3d(0.0, 0.0, 500.0),
                Bands = SpectralBandMask.Lwir | SpectralBandMask.MwirCont,
                Target = terrainTarget,
            });
        Assert.Equal(OpticalObstruction.None, againstTerrain.Obstruction);
        Assert.Equal(BackgroundKind.Terrain, againstTerrain.Background);
        Assert.InRange(againstTerrain.BackgroundRangeM, 499.0, 501.0);
        Assert.True(againstTerrain.GetBackgroundRadianceWm2Sr(SpectralBand.Lwir) > 20.0);
        Assert.True(againstTerrain.GetSignedContrastIrradianceWm2(SpectralBand.Lwir) < 0.0);
        Assert.True(againstTerrain.GetBackgroundPixelIrradianceWm2(SpectralBand.Lwir) > 0.0);
        Assert.Equal(0.0, againstTerrain.GetPathRadianceWm2Sr(SpectralBand.NearUv));

        // Same geometry looking up through the target plane hits the cloud deck, not negative-Z sky.
        var clouds = new CloudVolumeField(4);
        _ = clouds.Add(new Vec3d(-2000.0, -2000.0, 8000.0), new Vec3d(2000.0, 2000.0, 8200.0), 5.0e-4);
        var cloudy = new OpticalEnvironment
        {
            Atmosphere = atmosphere,
            Terrain = terrain,
            Clouds = clouds,
            CloudTemperatureK = 270.0,
            SunDirectionWorld = new Vec3d(0.0, 0.0, 1.0),
        };
        var coolCloudTarget = new RadiantPrimitive
        {
            ProjectedAreaM2 = 0.5,
            IntensitiesWsr = WithBand(default, SpectralBand.Lwir, 1.0),
        };
        OpticalPathResult againstCloud = OpticalPathIntegrator.Evaluate(
            cloudy,
            new OpticalPathRequest
            {
                FromM = new Vec3d(0.0, 0.0, 3000.0),
                ToM = new Vec3d(0.0, 0.0, 6000.0),
                Bands = SpectralBandMask.Lwir | SpectralBandMask.Swir,
                Target = coolCloudTarget,
            });
        Assert.Equal(OpticalObstruction.None, againstCloud.Obstruction);
        Assert.Equal(BackgroundKind.CloudDeck, againstCloud.Background);
        Assert.InRange(againstCloud.BackgroundRangeM, 1999.0, 2001.0);
        Assert.True(againstCloud.GetBackgroundRadianceWm2Sr(SpectralBand.Lwir) > 15.0);
        Assert.True(againstCloud.GetBackgroundRadianceWm2Sr(SpectralBand.Swir) > 5.0);
        Assert.True(againstCloud.GetSignedContrastIrradianceWm2(SpectralBand.Lwir) < 0.0);

        // Daytime near-UV sky: a zero-intensity object is a negative-contrast silhouette.
        var skyEnvironment = new OpticalEnvironment
        {
            Atmosphere = atmosphere,
            Terrain = terrain,
            SunDirectionWorld = new Vec3d(0.0, 0.0, 1.0),
        };
        OpticalPathResult againstSky = OpticalPathIntegrator.Evaluate(
            skyEnvironment,
            new OpticalPathRequest
            {
                FromM = new Vec3d(0.0, 0.0, 5000.0),
                ToM = new Vec3d(5000.0, 0.0, 5000.0),
                Bands = SpectralBandMask.NearUv | SpectralBandMask.Lwir,
                Target = new RadiantPrimitive { ProjectedAreaM2 = 0.5 },
            });
        Assert.Equal(OpticalObstruction.None, againstSky.Obstruction);
        Assert.Equal(BackgroundKind.Sky, againstSky.Background);
        Assert.True(againstSky.GetBackgroundRadianceWm2Sr(SpectralBand.NearUv) > 2.0);
        Assert.True(againstSky.GetSignedContrastIrradianceWm2(SpectralBand.NearUv) < 0.0);
        Assert.Equal(0.0, againstSky.GetBackgroundRadianceWm2Sr(SpectralBand.Uvc));
        Assert.Equal(0.0, againstSky.GetSignedContrastIrradianceWm2(SpectralBand.Uvc));

        // Night removes the near-UV sky contribution.
        var night = new OpticalEnvironment
        {
            Atmosphere = atmosphere,
            Terrain = terrain,
            SunDirectionWorld = new Vec3d(0.0, 0.0, -1.0),
        };
        OpticalPathResult nightSky = OpticalPathIntegrator.Evaluate(
            night,
            new OpticalPathRequest
            {
                FromM = new Vec3d(0.0, 0.0, 5000.0),
                ToM = new Vec3d(5000.0, 0.0, 5000.0),
                Bands = SpectralBandMask.NearUv,
                Target = new RadiantPrimitive { ProjectedAreaM2 = 0.5 },
            });
        Assert.Equal(0.0, nightSky.GetBackgroundRadianceWm2Sr(SpectralBand.NearUv));
    }

    [Fact]
    public void HorizontalRayAtClutterHeightOverFlatTerrainTerminatesInSkyNotGround()
    {
        SimDefSet assets = LoadEnvironmentAssets(terrainMaterial: "Grassland", boundsNm: 220.0);
        OpticalPathResult result = EvaluateBackground(
            assets,
            new Vec3d(0.0, 0.0, 1000.0),
            new Vec3d(5000.0, 0.0, 1000.0));

        // z_ray(t) = 1000 + t^2/(2R) rises above the datum; the old flat endpoint
        // double-counted Earth sag (1000 - 300000^2/(8R) = -765.8 m) and reported terrain.
        Assert.Equal(OpticalObstruction.None, result.Obstruction);
        Assert.Equal(BackgroundKind.Sky, result.Background);
    }

    [Fact]
    public void LookDownLimbClearingRayOverFlatTerrainTerminatesInSkyNotGround()
    {
        SimDefSet assets = LoadEnvironmentAssets(terrainMaterial: "Grassland", boundsNm: 220.0);
        OpticalPathResult result = EvaluateBackground(
            assets,
            new Vec3d(0.0, 0.0, 12_000.0),
            new Vec3d(45_000.0, 0.0, 10_000.0));

        // From 10 km altitude the ray descends gently, bottoms out near 3.7 km altitude
        // about 283 km downrange, and clears the curved optical Earth limb.
        Assert.Equal(OpticalObstruction.None, result.Obstruction);
        Assert.Equal(BackgroundKind.Sky, result.Background);
    }

    [Fact]
    public void SteepLookDownRayHitsFlatTerrainAtTheCurvedEarthIntersectionDistance()
    {
        SimDefSet assets = LoadEnvironmentAssets(terrainMaterial: "Grassland", boundsNm: 220.0);
        var fromM = new Vec3d(0.0, 0.0, 5000.0);
        var toM = new Vec3d(10_000.0, 0.0, 4000.0);
        OpticalPathResult result = EvaluateBackground(assets, fromM, toM);

        // Continue the line of sight through the target: solve z_ray(t)=0 for the straight
        // ray's altitude above the curved datum z_ray(t)=z0+uz*t+h^2*t^2/(2R).
        double dx = toM.X - fromM.X;
        double dz = toM.Z - fromM.Z;
        double range = Math.Sqrt((dx * dx) + (dz * dz));
        double ux = dx / range;
        double uz = dz / range;
        double a = (ux * ux) / (2.0 * OpticalMath.OpticalEarthRadiusM);
        double expectedRangeM = (-uz - Math.Sqrt((uz * uz) - (4.0 * a * toM.Z))) / (2.0 * a);

        Assert.Equal(OpticalObstruction.None, result.Obstruction);
        Assert.Equal(BackgroundKind.Terrain, result.Background);
        Assert.Equal(expectedRangeM, result.BackgroundRangeM, 6);
        Assert.InRange(result.BackgroundRangeM, 41_000.0, 42_000.0);
    }

    [Fact]
    public void GenericTerrainProbeAppliesCurvedEarthElevationAndRecoversRange()
    {
        SimDefSet assets = LoadEnvironmentAssets(terrainMaterial: "Grassland", boundsNm: 220.0);
        var forwarder = new OpticalTerrainForwarder(assets.Terrains["terrain.simdef"]);
        var environment = new OpticalEnvironment
        {
            Atmosphere = assets.Atmospheres["air.simdef"],
            Terrain = forwarder,
            SunDirectionWorld = new Vec3d(0.0, 0.0, 1.0),
        };
        OpticalPathResult horizontal = OpticalPathIntegrator.Evaluate(
            environment,
            new OpticalPathRequest
            {
                FromM = new Vec3d(0.0, 0.0, 1000.0),
                ToM = new Vec3d(5000.0, 0.0, 1000.0),
                Bands = SpectralBandMask.NearUv | SpectralBandMask.Lwir,
                Target = new RadiantPrimitive { ProjectedAreaM2 = 0.5 },
            });
        Assert.Equal(OpticalObstruction.None, horizontal.Obstruction);
        Assert.Equal(BackgroundKind.Sky, horizontal.Background);

        var fromM = new Vec3d(0.0, 0.0, 5000.0);
        var toM = new Vec3d(10_000.0, 0.0, 4000.0);
        OpticalPathResult lookDown = OpticalPathIntegrator.Evaluate(
            environment,
            new OpticalPathRequest
            {
                FromM = fromM,
                ToM = toM,
                Bands = SpectralBandMask.NearUv | SpectralBandMask.Lwir,
                Target = new RadiantPrimitive { ProjectedAreaM2 = 0.5 },
            });
        double dx = toM.X - fromM.X;
        double dz = toM.Z - fromM.Z;
        double range = Math.Sqrt((dx * dx) + (dz * dz));
        double ux = dx / range;
        double uz = dz / range;
        double a = (ux * ux) / (2.0 * OpticalMath.OpticalEarthRadiusM);
        double expectedRangeM = (-uz - Math.Sqrt((uz * uz) - (4.0 * a * toM.Z))) / (2.0 * a);
        Assert.Equal(OpticalObstruction.None, lookDown.Obstruction);
        Assert.Equal(BackgroundKind.Terrain, lookDown.Background);
        Assert.Equal(expectedRangeM, lookDown.BackgroundRangeM, 6);
    }

    [Fact]
    public void BlinnPhongSunGlintOnCalmWaterPeaksAtSpecularGeometryAndDropsOffSpecular()
    {
        SimDefSet assets = LoadEnvironmentAssets(terrainMaterial: "SeawaterCalm", boundsNm: 220.0);
        AtmosphereService atmosphere = assets.Atmospheres["air.simdef"];
        PlanarTerrainService water = assets.Terrains["terrain.simdef"];
        var zenith = new OpticalEnvironment
        {
            Atmosphere = atmosphere,
            Terrain = water,
            SunDirectionWorld = new Vec3d(0.0, 0.0, 1.0),
        };
        double tiltRad = 30.0 * Math.PI / 180.0;
        var tilted = new OpticalEnvironment
        {
            Atmosphere = atmosphere,
            Terrain = water,
            SunDirectionWorld = new Vec3d(Math.Sin(tiltRad), 0.0, Math.Cos(tiltRad)),
        };
        var request = new OpticalPathRequest
        {
            FromM = new Vec3d(0.0, 0.0, 1000.0),
            ToM = new Vec3d(0.0, 0.0, 100.0),
            Bands = SpectralBandMask.Swir,
            Target = new RadiantPrimitive { ProjectedAreaM2 = 1.0 },
        };
        OpticalPathResult peak = OpticalPathIntegrator.Evaluate(zenith, request);
        OpticalPathResult offSpecular = OpticalPathIntegrator.Evaluate(tilted, request);
        Assert.Equal(BackgroundKind.Water, peak.Background);
        Assert.Equal(BackgroundKind.Water, offSpecular.Background);
        Assert.InRange(peak.BackgroundRangeM, 99.0, 101.0);
        Assert.True(peak.GetBackgroundRadianceWm2Sr(SpectralBand.Swir) > 5.0);
        Assert.True(peak.GetBackgroundRadianceWm2Sr(SpectralBand.Swir) > offSpecular.GetBackgroundRadianceWm2Sr(SpectralBand.Swir) * 3.0);
        Assert.True(peak.GetTransmittanceLin(SpectralBand.Swir) > 0.8);
        Assert.Equal(peak.GetBackgroundRadianceWm2Sr(SpectralBand.Swir), PeakGlintReference(zenith, peak), 2);

        // Cloud deck glint: same specular calibration against a flat cloud top.
        var clouds = new CloudVolumeField(4);
        _ = clouds.Add(new Vec3d(-2000.0, -2000.0, 800.0), new Vec3d(2000.0, 2000.0, 1000.0), 1.0e-4);
        var cloudEnv = new OpticalEnvironment
        {
            Atmosphere = atmosphere,
            Terrain = water,
            Clouds = clouds,
            SunDirectionWorld = new Vec3d(0.0, 0.0, 1.0),
            CloudTemperatureK = 265.0,
        };
        OpticalPathResult cloudPeak = OpticalPathIntegrator.Evaluate(
            cloudEnv,
            new OpticalPathRequest
            {
                FromM = new Vec3d(0.0, 0.0, 3000.0),
                ToM = new Vec3d(0.0, 0.0, 1500.0),
                Bands = SpectralBandMask.Swir,
                Target = new RadiantPrimitive { ProjectedAreaM2 = 1.0 },
            });
        Assert.Equal(BackgroundKind.CloudDeck, cloudPeak.Background);
        Assert.InRange(cloudPeak.BackgroundRangeM, 499.0, 501.0);
        Assert.True(cloudPeak.GetBackgroundRadianceWm2Sr(SpectralBand.Swir) > 30.0);
    }

    private static double PeakGlintReference(OpticalEnvironment environment, OpticalPathResult peak)
    {
        // Background includes attenuated surface thermal/diffuse terms; glint must dominate peak SWIR.
        double sunTransmittance = OpticalPathIntegrator.ComputeClearAirTransmittance(SpectralBand.Swir, 0.0, 30_000.0, 30_000.0, environment);
        double glint = environment.WaterSpecularReflectivityLin * environment.SunSwirIrradianceWm2 * sunTransmittance *
            ((environment.WaterGlintExponentCalm + 2.0) / (2.0 * Pi));
        double thermal = environment.WaterEmissivity * ThermalSignatureModel.BlackbodyBandRadianceWm2Sr(SpectralBand.Swir, environment.WaterTemperatureK);
        double diffuse = environment.SunSwirIrradianceWm2 * sunTransmittance * 0.04 / Pi;
        double surface = thermal + diffuse + glint;
        double tauBg = OpticalPathIntegrator.ComputeClearAirTransmittance(SpectralBand.Swir, 100.0, 0.0, 100.0, environment);
        double horizonSky = 2.0;
        double expectedBackground = (tauBg * surface) + ((1.0 - tauBg) * horizonSky);
        _ = peak;
        return expectedBackground;
    }

    [Fact]
    public void NozzleCavityUsesRotatedBodyAftAxisCutoffAndVentralMask()
    {
        ThermalSourceProfile conventional = ThermalSourceProfile.DefaultAircraft;
        ThermalSourceProfile recessed = ThermalSourceProfile.RecessedLoAircraft;

        // Directly behind (theta = 0): full cavity on the rotated aft axis regardless of velocity direction.
        var behind = new Vec3d(0.0, -100.0, 0.0);
        double conventionalAft = ThermalSignatureModel.EvaluateNozzleCavityAreaM2(conventional, behind);
        Assert.Equal(0.55, conventionalAft, 9);

        ThermalSourceProfile crossflow = conventional with { VelocityMps = new Vec3d(200.0, 0.0, 0.0) };
        Assert.Equal(conventionalAft, ThermalSignatureModel.EvaluateNozzleCavityAreaM2(crossflow, behind), 12);

        // Rotate the body 90 degrees about yaw: aft axis follows body attitude, not the world -Y or the velocity vector.
        Quatd yaw = FrameRotation.BodyToWorld(Math.PI * 0.5, 0.0, 0.0);
        Vec3d rotatedAft = FrameRotation.Rotate(yaw, new Vec3d(-1.0, 0.0, 0.0));
        ThermalSourceProfile rotated = conventional with { BodyToWorld = yaw, VelocityMps = new Vec3d(0.0, 0.0, 0.0) };
        var rotatedObserver = new Vec3d(rotatedAft.X * 100.0, rotatedAft.Y * 100.0, 0.0);
        Assert.Equal(0.55, ThermalSignatureModel.EvaluateNozzleCavityAreaM2(rotated, rotatedObserver), 9);
        Assert.NotEqual(0.55, ThermalSignatureModel.EvaluateNozzleCavityAreaM2(rotated, behind), 6);

        // 30 degrees off the aft axis: cos-cutoff shape with the recessed 60 degree cavity and p = 1.5.
        var thirty = new Vec3d(100.0 * Math.Sin(Math.PI / 6.0), -100.0 * Math.Cos(Math.PI / 6.0), 0.0);
        double expectedRecessed = 0.35 * Math.Pow((Math.Cos(Math.PI / 6.0) - Math.Cos(Math.PI / 3.0)) / (1.0 - Math.Cos(Math.PI / 3.0)), 1.5);
        Assert.Equal(expectedRecessed, ThermalSignatureModel.EvaluateNozzleCavityAreaM2(recessed, thirty), 9);
        Assert.True(ThermalSignatureModel.EvaluateNozzleCavityAreaM2(recessed, thirty) < 0.35);

        // Outside the recessed 60 degree cutoff the cavity is exactly closed.
        var outside = new Vec3d(100.0 * Math.Sin(80.0 * Math.PI / 180.0), -100.0 * Math.Cos(80.0 * Math.PI / 180.0), 0.0);
        Assert.Equal(0.0, ThermalSignatureModel.EvaluateNozzleCavityAreaM2(recessed, outside));
        Assert.True(ThermalSignatureModel.EvaluateNozzleCavityAreaM2(conventional, outside) > 0.0);

        // Viewed from below at 45 degrees: recessed ventral mask reaches zero while the conventional cavity does not.
        double c45 = Math.Cos(Math.PI / 4.0);
        var belowBehind = new Vec3d(0.0, -100.0 * c45, -100.0 * c45);
        Assert.Equal(0.0, ThermalSignatureModel.EvaluateNozzleCavityAreaM2(recessed, belowBehind), 9);
        Assert.True(ThermalSignatureModel.EvaluateNozzleCavityAreaM2(conventional, belowBehind) > 0.1);

        // Plume occlusion is zero directly astern and partially occluded near head-on.
        Assert.Equal(0.0, ThermalSignatureModel.EvaluatePlumeOcclusionFactor(conventional, behind), 9);
        double headOn = ThermalSignatureModel.EvaluatePlumeOcclusionFactor(conventional, new Vec3d(0.0, 100.0, 0.0));
        // The conventional fuselage remains a near-total head-on plume occulter (0.999 with
        // the hardening calibration so off-axis MIL plume SWIR does not leak into Gen 1's
        // head-on field; rear/quarter occlusion is unchanged).
        Assert.InRange(headOn, 0.5, 1.0);
        double frontQuarter = ThermalSignatureModel.EvaluatePlumeOcclusionFactor(conventional, new Vec3d(100.0 * Math.Sin(30.0 * Math.PI / 180.0), 100.0 * Math.Cos(30.0 * Math.PI / 180.0), 0.0));
        Assert.True(frontQuarter > 0.0 && frontQuarter < headOn);
    }

    [Fact]
    public void PrimitiveOrderNozzleCutoffAndAfterburnerRaiseNozzleRadiance()
    {
        ThermalSourceProfile rearProfile = ThermalSourceProfile.DefaultAircraft with { PositionM = new Vec3d(0.0, 0.0, 1000.0) };
        RadiantPrimitive[] rear = Evaluate(rearProfile, new Vec3d(0.0, -100.0, 1000.0));
        Assert.Equal(3, rear.Length);

        // Order: nozzle at tail, plume behind tail, skin at airframe centre; intake is not visible from astern.
        AssertVec(new Vec3d(0.0, -7.5, 1000.0), rear[0].PositionM);
        AssertVec(new Vec3d(0.0, -7.5 - 3.0, 1000.0), rear[1].PositionM);
        AssertVec(new Vec3d(0.0, 0.0, 1000.0), rear[2].PositionM);
        Assert.True(rear[0].IsOpaqueSolid);
        Assert.False(rear[1].IsOpaqueSolid);
        Assert.True(rear[2].IsOpaqueSolid);
        Assert.True(rear[0].GetIntensityWsr(SpectralBand.Lwir) > 0.0);
        Assert.True(rear[1].GetIntensityWsr(SpectralBand.MwirPlume) > 0.0);
        Assert.True(rear[1].GetIntensityWsr(SpectralBand.Swir) > 0.0);
        Assert.True(rear[2].GetIntensityWsr(SpectralBand.Lwir) > 0.0);
        foreach (RadiantPrimitive primitive in rear)
        {
            Assert.Equal(0.0, primitive.GetIntensityWsr(SpectralBand.Uvc));
            Assert.Equal(0.0, primitive.GetIntensityWsr(SpectralBand.NearUv));
            if (primitive.IsOpaqueSolid)
            {
                // Greybody airframe surfaces never emit the selective CO2 plume band.
                Assert.Equal(0.0, primitive.GetIntensityWsr(SpectralBand.MwirPlume));
            }

            for (int b = 6; b < SpectralBands.Count; b++)
            {
                Assert.Equal(0.0, primitive.GetIntensityWsr((SpectralBand)b));
            }
        }

        // From straight ahead: plume, skin, then straight-duct compressor face at the nose.
        RadiantPrimitive[] front = Evaluate(rearProfile, new Vec3d(0.0, 1100.0, 1000.0));
        Assert.Equal(3, front.Length);
        AssertVec(new Vec3d(0.0, -7.5 - 3.0, 1000.0), front[0].PositionM);
        AssertVec(new Vec3d(0.0, 0.0, 1000.0), front[1].PositionM);
        AssertVec(new Vec3d(0.0, 7.5, 1000.0), front[2].PositionM);
        Assert.True(front[2].GetIntensityWsr(SpectralBand.MwirCont) > 0.0);
        Assert.Equal(0.0, front[2].GetIntensityWsr(SpectralBand.Swir));
        Assert.True(front[2].ProjectedAreaM2 <= rearProfile.IntakeCompressorAreaM2);

        // S-duct / LO profile has no compressor face from ahead and much weaker plume.
        ThermalSourceProfile lo = ThermalSourceProfile.RecessedLoAircraft with { PositionM = new Vec3d(0.0, 0.0, 1000.0) };
        RadiantPrimitive[] loFront = Evaluate(lo, new Vec3d(0.0, 1100.0, 1000.0));
        Assert.Equal(2, loFront.Length);
        Assert.DoesNotContain(loFront, p => Math.Abs(p.PositionM.Y - 7.5) < 1e-6);
        Assert.True(loFront[0].GetIntensityWsr(SpectralBand.MwirPlume) < front[0].GetIntensityWsr(SpectralBand.MwirPlume));

        // Nozzle state: idle < military < afterburner, plotted as MWIR_Cont/LWIR greybody radiance.
        ThermalSourceProfile nozzleOnly = DefaultNozzleOnly();
        RadiantPrimitive[] idle = Evaluate(nozzleOnly with { ThrottleLin = 0.0 }, new Vec3d(0.0, -100.0, 0.0));
        RadiantPrimitive[] military = Evaluate(nozzleOnly with { ThrottleLin = 1.0 }, new Vec3d(0.0, -100.0, 0.0));
        RadiantPrimitive[] afterburner = Evaluate(nozzleOnly with { AfterburnerOn = true }, new Vec3d(0.0, -100.0, 0.0));
        Assert.Single(idle);
        Assert.Single(military);
        Assert.Single(afterburner);
        Assert.True(idle[0].GetIntensityWsr(SpectralBand.MwirCont) < military[0].GetIntensityWsr(SpectralBand.MwirCont));
        Assert.True(military[0].GetIntensityWsr(SpectralBand.MwirCont) < afterburner[0].GetIntensityWsr(SpectralBand.MwirCont));
        Assert.True(idle[0].GetIntensityWsr(SpectralBand.Lwir) < afterburner[0].GetIntensityWsr(SpectralBand.Lwir));

        // Plume pressure/aspect scaling: altitude reduces intensity; afterburner raises it strongly.
        ThermalSourceProfile seaLevel = ThermalSourceProfile.DefaultAircraft with { PositionM = new Vec3d(0.0, 0.0, 1000.0), AfterburnerOn = true };
        ThermalSourceProfile altitude = seaLevel with { AmbientPressurePa = 20_000.0 };
        double seaLevelPlume = Evaluate(seaLevel, new Vec3d(0.0, -100.0, 1000.0))[1].GetIntensityWsr(SpectralBand.MwirPlume);
        double altitudePlume = Evaluate(altitude, new Vec3d(0.0, -100.0, 1000.0))[1].GetIntensityWsr(SpectralBand.MwirPlume);
        Assert.True(altitudePlume < seaLevelPlume);
        double expectedPressureScale = Math.Pow(20_000.0 / 101_325.0, 0.32);
        Assert.Equal(seaLevelPlume * expectedPressureScale, altitudePlume, 9);
        ThermalSourceProfile dryMil = ThermalSourceProfile.DefaultAircraft with { ThrottleLin = 1.0, PositionM = new Vec3d(0.0, 0.0, 1000.0) };
        double milPlume = Evaluate(dryMil, new Vec3d(0.0, -100.0, 1000.0))[1].GetIntensityWsr(SpectralBand.MwirPlume);
        Assert.True(seaLevelPlume > milPlume * 2.0);
    }

    [Fact]
    public void AerodynamicSkinHeatingRaisesMach2RadianceByMoreThanTenTimes()
    {
        Assert.Equal(426.0, ThermalSignatureModel.ComputeSkinTemperatureK(250.0, 2.0, 0.88), 9);
        Assert.Equal(251.76, ThermalSignatureModel.ComputeSkinTemperatureK(250.0, 0.2, 0.88), 9);
        Assert.Throws<ArgumentOutOfRangeException>(() => ThermalSignatureModel.ComputeSkinTemperatureK(250.0, double.NaN));
        Assert.Throws<ArgumentOutOfRangeException>(() => ThermalSignatureModel.ComputeSkinTemperatureK(0.0, 1.0));

        ThermalSourceProfile skinOnly = ThermalSourceProfile.DefaultAircraft with
        {
            AmbientTemperatureK = 250.0,
            NozzleExitAreaM2 = 0.0,
            PlumeMwirPlumeMilWsr = 0.0,
            PlumeMwirPlumeAfterburnerWsr = 0.0,
            PlumeSwirMilWsr = 0.0,
            PlumeSwirAfterburnerWsr = 0.0,
            PlumeMwirContMilWsr = 0.0,
            PlumeMwirContAfterburnerWsr = 0.0,
            IntakeCompressorAreaM2 = 0.0,
            ThrottleLin = 0.0,
        };
        RadiantPrimitive[] subsonic = Evaluate(skinOnly with { Mach = 0.2 }, new Vec3d(0.0, -100.0, 0.0));
        RadiantPrimitive[] supersonic = Evaluate(skinOnly with { Mach = 2.0 }, new Vec3d(0.0, -100.0, 0.0));
        Assert.Single(subsonic);
        Assert.Single(supersonic);
        double lwirRatio = supersonic[0].GetIntensityWsr(SpectralBand.Lwir) / subsonic[0].GetIntensityWsr(SpectralBand.Lwir);
        double mwirRatio = supersonic[0].GetIntensityWsr(SpectralBand.MwirCont) / subsonic[0].GetIntensityWsr(SpectralBand.MwirCont);
        Assert.True(lwirRatio > 10.0, $"LWIR ratio {lwirRatio}");
        Assert.True(mwirRatio > 10.0, $"MWIR ratio {mwirRatio}");
        Assert.True(supersonic[0].GetIntensityWsr(SpectralBand.Swir) > subsonic[0].GetIntensityWsr(SpectralBand.Swir) * 10.0);
        // Axial (nose or tail) aspect projects the frontal area; beam aspect projects the full planform.
        Assert.Equal(3.0, supersonic[0].ProjectedAreaM2, 9);
        Assert.Equal(3.0, Evaluate(skinOnly with { Mach = 2.0 }, new Vec3d(0.0, 100.0, 0.0))[0].ProjectedAreaM2, 9);
        Assert.Equal(12.0, Evaluate(skinOnly with { Mach = 2.0 }, new Vec3d(100.0, 0.0, 0.0))[0].ProjectedAreaM2, 9);

        // Head-on total LWIR: Mach 2.2 idle is hotter than subsonic military power.
        ThermalSourceProfile idleHot = ThermalSourceProfile.DefaultAircraft with { AmbientTemperatureK = 250.0, Mach = 2.2, ThrottleLin = 0.0, AfterburnerOn = false };
        ThermalSourceProfile milSlow = ThermalSourceProfile.DefaultAircraft with { AmbientTemperatureK = 250.0, Mach = 0.8, ThrottleLin = 1.0, AfterburnerOn = false };
        double idleHeadOn = TotalBand(Evaluate(idleHot, new Vec3d(0.0, 100.0, 0.0)), SpectralBand.Lwir);
        double milHeadOn = TotalBand(Evaluate(milSlow, new Vec3d(0.0, 100.0, 0.0)), SpectralBand.Lwir);
        Assert.True(idleHeadOn > milHeadOn, $"idle head-on {idleHeadOn} vs mil {milHeadOn}");

        // Intake visibility cone: straight-duct compressor face inside 25 degrees of the nose, zero outside and for S-duct.
        ThermalSourceProfile straight = ThermalSourceProfile.DefaultAircraft;
        Assert.Equal(0.35, ThermalSignatureModel.EvaluateIntakeAreaM2(straight, new Vec3d(0.0, 100.0, 0.0)), 9);
        double twentyRad = 20.0 * Math.PI / 180.0;
        Assert.True(ThermalSignatureModel.EvaluateIntakeAreaM2(straight, new Vec3d(100.0 * Math.Sin(twentyRad), 100.0 * Math.Cos(twentyRad), 0.0)) > 0.0);
        double thirtyRad = 30.0 * Math.PI / 180.0;
        Assert.Equal(0.0, ThermalSignatureModel.EvaluateIntakeAreaM2(straight, new Vec3d(100.0 * Math.Sin(thirtyRad), 100.0 * Math.Cos(thirtyRad), 0.0)));
        Assert.Equal(0.0, ThermalSignatureModel.EvaluateIntakeAreaM2(ThermalSourceProfile.RecessedLoAircraft, new Vec3d(0.0, 100.0, 0.0)));
    }

    [Fact]
    public void RocketMotorIsZeroAtZeroThrustAndScalesLinearlyWithThrust()
    {
        ThermalSourceProfile off = ThermalSourceProfile.DefaultRocketMotor with { RocketMotorThrustN = 0.0, PositionM = new Vec3d(0.0, 0.0, 5000.0) };
        Assert.Empty(Evaluate(off, new Vec3d(1000.0, 0.0, 5000.0)));
        ThermalSourceProfile full = off with { RocketMotorThrustN = 10_000.0 };
        ThermalSourceProfile half = off with { RocketMotorThrustN = 5000.0 };
        RadiantPrimitive[] fullPrimitives = Evaluate(full, new Vec3d(1000.0, 0.0, 5000.0));
        RadiantPrimitive[] halfPrimitives = Evaluate(half, new Vec3d(1000.0, 0.0, 5000.0));
        Assert.Single(fullPrimitives);
        Assert.Single(halfPrimitives);
        foreach (SpectralBand band in new[] { SpectralBand.Uvc, SpectralBand.Swir, SpectralBand.MwirCont, SpectralBand.MwirPlume, SpectralBand.Lwir })
        {
            Assert.True(fullPrimitives[0].GetIntensityWsr(band) > 0.0, band.ToString());
            Assert.Equal(fullPrimitives[0].GetIntensityWsr(band) * 0.5, halfPrimitives[0].GetIntensityWsr(band), 9);
        }

        Assert.Equal(0.0, fullPrimitives[0].GetIntensityWsr(SpectralBand.NearUv));
        Assert.False(fullPrimitives[0].IsOpaqueSolid);
        Assert.True(fullPrimitives[0].GetIntensityWsr(SpectralBand.Uvc) > 0.0);
        Assert.True(fullPrimitives[0].GetIntensityWsr(SpectralBand.MwirPlume) > fullPrimitives[0].GetIntensityWsr(SpectralBand.MwirCont));

        // Widger-Woodall helper sanity and validation.
        double fShort = ThermalSignatureModel.WidgerWoodallF(0.25 * 5800.0);
        double fLong = ThermalSignatureModel.WidgerWoodallF(0.55 * 5800.0);
        Assert.True(fLong > fShort && fLong > 0.25 && fLong < 0.4);
        Assert.Throws<ArgumentOutOfRangeException>(() => ThermalSignatureModel.WidgerWoodallF(0.0));
        Assert.Throws<ArgumentOutOfRangeException>(() => ThermalSignatureModel.PlanckBandFraction(SpectralBand.Lwir, -1.0));
        Assert.Equal(0.0, ThermalSignatureModel.PlanckBandFraction(SpectralBand.Laser1064, 5800.0));
    }

    [Fact]
    public void TwoColorRatioUsesMwirOverMaxSwirNoiseFloorAndPreservesSigns()
    {
        Assert.Equal(4.5, OpticalPathIntegrator.ComputeTwoColorRatio(4.5, 1.0), 12);
        Assert.Equal(0.0, OpticalPathIntegrator.ComputeTwoColorRatio(0.0, 0.0), 12);
        Assert.InRange(OpticalPathIntegrator.ComputeTwoColorRatio(2.0, 0.0), 1.99e18, 2.01e18);
        Assert.Equal(4.0, OpticalPathIntegrator.ComputeTwoColorRatio(2.0, -1.0, 0.5), 12);
        Assert.Equal(2.0 / 0.25, OpticalPathIntegrator.ComputeTwoColorRatio(2.0, 0.25), 12);
        Assert.Throws<ArgumentOutOfRangeException>(() => OpticalPathIntegrator.ComputeTwoColorRatio(double.NaN, 1.0));
        Assert.Throws<ArgumentOutOfRangeException>(() => OpticalPathIntegrator.ComputeTwoColorRatio(1.0, 1.0, 0.0));
    }

    [Fact]
    public void SpectralBandAndMaskValidationRejectsUndefinedValuesIncludingOpticalRequests()
    {
        Assert.Equal(SpectralBandMask.MwirPlume, SpectralBands.ToMask(SpectralBand.MwirPlume));
        Assert.Equal(SpectralBandMask.Laser10600, SpectralBands.ToMask(SpectralBand.Laser10600));
        Assert.True(SpectralBands.Includes(SpectralBandMask.All, SpectralBand.Laser10600));
        Assert.False(SpectralBands.Includes(SpectralBandMask.None, SpectralBand.Uvc));
        Assert.True(SpectralBands.IsRadiometric(SpectralBand.Lwir));
        Assert.False(SpectralBands.IsRadiometric(SpectralBand.Laser1064));
        SpectralBands.Validate(SpectralBandMask.None);
        SpectralBands.Validate(SpectralBandMask.All);

        Assert.Throws<ArgumentOutOfRangeException>(() => SpectralBands.ToMask((SpectralBand)9));
        Assert.Throws<ArgumentOutOfRangeException>(() => SpectralBands.ToMask((SpectralBand)byte.MaxValue));
        Assert.Throws<ArgumentOutOfRangeException>(() => SpectralBands.Includes(SpectralBandMask.All, (SpectralBand)9));
        Assert.Throws<ArgumentOutOfRangeException>(() => SpectralBands.Includes((SpectralBandMask)(1 << 9), SpectralBand.Uvc));
        Assert.Throws<ArgumentOutOfRangeException>(() => SpectralBands.Includes((SpectralBandMask)0x8000, SpectralBand.Uvc));
        Assert.Throws<ArgumentOutOfRangeException>(() => SpectralBands.IsRadiometric((SpectralBand)200));
        Assert.Throws<ArgumentOutOfRangeException>(() => SpectralBands.Validate((SpectralBandMask)(1 << 9)));
        Assert.Throws<ArgumentOutOfRangeException>(() => SpectralBands.Validate((SpectralBandMask)0xFFFF));

        SimDefSet assets = LoadEnvironmentAssets();
        var environment = new OpticalEnvironment { Atmosphere = assets.Atmospheres["air.simdef"] };
        SpectralBandMask[] invalidMasks =
        [
            (SpectralBandMask)(1 << 9),
            SpectralBandMask.MwirCont | (SpectralBandMask)(1 << 10),
            (SpectralBandMask)0x8001,
        ];
        foreach (SpectralBandMask invalid in invalidMasks)
        {
            Assert.Throws<ArgumentOutOfRangeException>(() => OpticalPathIntegrator.Evaluate(
                environment,
                new OpticalPathRequest
                {
                    FromM = new Vec3d(0.0, 0.0, 1500.0),
                    ToM = new Vec3d(0.0, 0.0, 500.0),
                    Bands = invalid,
                    Target = new RadiantPrimitive { ProjectedAreaM2 = 1.0 },
                }));
        }
    }

    [Fact]
    public void ZeroTemperatureNozzleAndIntakeComponentsEvaluateDarkInsteadOfThrowing()
    {
        ThermalSourceProfile dark = ThermalSourceProfile.DefaultAircraft with
        {
            PositionM = new Vec3d(0.0, 0.0, 1000.0),
            NozzleIdleTemperatureK = 0.0,
            NozzleMilTemperatureK = 0.0,
            NozzleAfterburnerTemperatureK = 0.0,
            IntakeCompressorTemperatureK = 0.0,
        };

        // Rear hemisphere: the zero-temperature nozzle is omitted; the exhaust plume and skin remain.
        RadiantPrimitive[] rear = Evaluate(dark, new Vec3d(0.0, -100.0, 1000.0));
        Assert.Equal(2, rear.Length);
        Assert.False(rear[0].IsOpaqueSolid);
        AssertVec(new Vec3d(0.0, -7.5 - 3.0, 1000.0), rear[0].PositionM);
        Assert.True(rear[0].GetIntensityWsr(SpectralBand.MwirPlume) > 0.0);
        Assert.True(rear[1].IsOpaqueSolid);
        AssertVec(new Vec3d(0.0, 0.0, 1000.0), rear[1].PositionM);
        Assert.True(rear[1].GetIntensityWsr(SpectralBand.Lwir) > 0.0);

        // Front hemisphere: the zero-temperature straight intake face is omitted too.
        RadiantPrimitive[] front = Evaluate(dark, new Vec3d(0.0, 100.0, 1000.0));
        Assert.Equal(2, front.Length);
        Assert.False(front[0].IsOpaqueSolid);
        AssertVec(new Vec3d(0.0, -7.5 - 3.0, 1000.0), front[0].PositionM);
        Assert.True(front[1].IsOpaqueSolid);
        AssertVec(new Vec3d(0.0, 0.0, 1000.0), front[1].PositionM);

        // Lit afterburner at a zero afterburner temperature is likewise radiometrically dark.
        ThermalSourceProfile darkAfterburner = dark with
        {
            AfterburnerOn = true,
            NozzleIdleTemperatureK = 650.0,
            NozzleMilTemperatureK = 900.0,
        };
        RadiantPrimitive[] abRear = Evaluate(darkAfterburner, new Vec3d(0.0, -100.0, 1000.0));
        Assert.Equal(2, abRear.Length);
        Assert.False(abRear[0].IsOpaqueSolid);
        Assert.True(abRear[0].GetIntensityWsr(SpectralBand.MwirPlume) > 0.0);
        Assert.True(abRear[1].IsOpaqueSolid);

        // Negative temperatures remain rejected at the validation boundary.
        Assert.Throws<ArgumentOutOfRangeException>(() => Evaluate(dark with { NozzleIdleTemperatureK = -1.0 }, new Vec3d(0.0, -100.0, 1000.0)));
        Assert.Throws<ArgumentOutOfRangeException>(() => Evaluate(dark with { IntakeCompressorTemperatureK = -1.0 }, new Vec3d(0.0, 100.0, 1000.0)));
    }

    [Fact]
    public void SurfaceAndCloudAlbedoTablesMatchTheFrozenBandContract()
    {
        SimDefSet grassAssets = LoadEnvironmentAssets(terrainMaterial: "Grassland", boundsNm: 220.0);
        SimDefSet iceAssets = LoadEnvironmentAssets(terrainMaterial: "IceFlat", boundsNm: 220.0);
        var grassLit = new OpticalEnvironment
        {
            Atmosphere = grassAssets.Atmospheres["air.simdef"],
            Terrain = grassAssets.Terrains["terrain.simdef"],
            SunDirectionWorld = new Vec3d(0.0, 0.0, 1.0),
            SunUvcIrradianceWm2 = 10.0,
        };
        var grassDarkUvc = new OpticalEnvironment
        {
            Atmosphere = grassAssets.Atmospheres["air.simdef"],
            Terrain = grassAssets.Terrains["terrain.simdef"],
            SunDirectionWorld = new Vec3d(0.0, 0.0, 1.0),
            SunUvcIrradianceWm2 = 0.0,
        };
        var iceLit = new OpticalEnvironment
        {
            Atmosphere = iceAssets.Atmospheres["air.simdef"],
            Terrain = iceAssets.Terrains["terrain.simdef"],
            SunDirectionWorld = new Vec3d(0.0, 0.0, 1.0),
            SunUvcIrradianceWm2 = 10.0,
        };
        var iceDarkUvc = new OpticalEnvironment
        {
            Atmosphere = iceAssets.Atmospheres["air.simdef"],
            Terrain = iceAssets.Terrains["terrain.simdef"],
            SunDirectionWorld = new Vec3d(0.0, 0.0, 1.0),
            SunUvcIrradianceWm2 = 0.0,
        };
        OpticalPathRequest terrainRequest = new()
        {
            FromM = new Vec3d(0.0, 0.0, 1500.0),
            ToM = new Vec3d(0.0, 0.0, 500.0),
            Bands = SpectralBandMask.Uvc | SpectralBandMask.NearUv | SpectralBandMask.Swir | SpectralBandMask.MwirCont,
            Target = new RadiantPrimitive { ProjectedAreaM2 = 0.5 },
        };
        OpticalPathResult grass = OpticalPathIntegrator.Evaluate(grassLit, terrainRequest);
        OpticalPathResult grassNoUvcSun = OpticalPathIntegrator.Evaluate(grassDarkUvc, terrainRequest);
        OpticalPathResult ice = OpticalPathIntegrator.Evaluate(iceLit, terrainRequest);
        OpticalPathResult iceNoUvcSun = OpticalPathIntegrator.Evaluate(iceDarkUvc, terrainRequest);
        Assert.Equal(BackgroundKind.Terrain, grass.Background);
        Assert.Equal(BackgroundKind.Terrain, ice.Background);

        // Land UVC albedo is exactly zero: a UVC solar irradiance cannot brighten grassland or ice.
        Assert.Equal(grass.GetBackgroundRadianceWm2Sr(SpectralBand.Uvc), grassNoUvcSun.GetBackgroundRadianceWm2Sr(SpectralBand.Uvc), 15);
        Assert.Equal(ice.GetBackgroundRadianceWm2Sr(SpectralBand.Uvc), iceNoUvcSun.GetBackgroundRadianceWm2Sr(SpectralBand.Uvc), 15);

        // Ice shares the land NearUV (0.08) and MWIR (0.04) albedos; only its SWIR albedo (0.45) is higher.
        Assert.Equal(grass.GetBackgroundRadianceWm2Sr(SpectralBand.NearUv), ice.GetBackgroundRadianceWm2Sr(SpectralBand.NearUv), 9);
        Assert.Equal(grass.GetBackgroundRadianceWm2Sr(SpectralBand.MwirCont), ice.GetBackgroundRadianceWm2Sr(SpectralBand.MwirCont), 9);
        Assert.True(ice.GetBackgroundRadianceWm2Sr(SpectralBand.Swir) > grass.GetBackgroundRadianceWm2Sr(SpectralBand.Swir) * 2.0);

        // Cloud UVC albedo is zero: UVC sun cannot brighten a cloud deck, while SWIR sun does.
        var clouds = new CloudVolumeField(4);
        _ = clouds.Add(new Vec3d(-2000.0, -2000.0, 8000.0), new Vec3d(2000.0, 2000.0, 8200.0), 5.0e-4);
        var cloudLit = new OpticalEnvironment
        {
            Atmosphere = grassAssets.Atmospheres["air.simdef"],
            Clouds = clouds,
            SunDirectionWorld = new Vec3d(0.0, 0.0, 1.0),
            SunUvcIrradianceWm2 = 10.0,
        };
        var cloudDarkUvc = new OpticalEnvironment
        {
            Atmosphere = grassAssets.Atmospheres["air.simdef"],
            Clouds = clouds,
            SunDirectionWorld = new Vec3d(0.0, 0.0, 1.0),
            SunUvcIrradianceWm2 = 0.0,
        };
        var cloudDarkSwir = new OpticalEnvironment
        {
            Atmosphere = grassAssets.Atmospheres["air.simdef"],
            Clouds = clouds,
            SunDirectionWorld = new Vec3d(0.0, 0.0, 1.0),
            SunUvcIrradianceWm2 = 0.0,
            SunSwirIrradianceWm2 = 0.0,
        };
        OpticalPathRequest cloudRequest = new()
        {
            FromM = new Vec3d(0.0, 0.0, 3000.0),
            ToM = new Vec3d(0.0, 0.0, 6000.0),
            Bands = SpectralBandMask.Uvc | SpectralBandMask.Swir,
            Target = new RadiantPrimitive { ProjectedAreaM2 = 0.5 },
        };
        OpticalPathResult cloudSunlit = OpticalPathIntegrator.Evaluate(cloudLit, cloudRequest);
        OpticalPathResult cloudNoUvcSun = OpticalPathIntegrator.Evaluate(cloudDarkUvc, cloudRequest);
        OpticalPathResult cloudNoSwirSun = OpticalPathIntegrator.Evaluate(cloudDarkSwir, cloudRequest);
        Assert.Equal(BackgroundKind.CloudDeck, cloudSunlit.Background);
        Assert.Equal(cloudSunlit.GetBackgroundRadianceWm2Sr(SpectralBand.Uvc), cloudNoUvcSun.GetBackgroundRadianceWm2Sr(SpectralBand.Uvc), 15);
        Assert.True(
            cloudSunlit.GetBackgroundRadianceWm2Sr(SpectralBand.Swir) > cloudNoSwirSun.GetBackgroundRadianceWm2Sr(SpectralBand.Swir) + 1.0,
            $"Cloud SWIR sunlit={cloudSunlit.GetBackgroundRadianceWm2Sr(SpectralBand.Swir)} darkSun={cloudNoSwirSun.GetBackgroundRadianceWm2Sr(SpectralBand.Swir)}");
    }

    private static ThermalSourceProfile DefaultNozzleOnly() => ThermalSourceProfile.DefaultAircraft with
    {
        PlumeMwirPlumeMilWsr = 0.0,
        PlumeMwirPlumeAfterburnerWsr = 0.0,
        PlumeSwirMilWsr = 0.0,
        PlumeSwirAfterburnerWsr = 0.0,
        PlumeMwirContMilWsr = 0.0,
        PlumeMwirContAfterburnerWsr = 0.0,
        SkinPlanformAreaM2 = 0.0,
        SkinFrontalAreaM2 = 0.0,
        IntakeCompressorAreaM2 = 0.0,
    };

    private static RadiantPrimitive[] Evaluate(ThermalSourceProfile profile, Vec3d observer)
    {
        var sources = new[] { profile };
        var destination = new RadiantPrimitive[sources.Length * ThermalSignatureModel.MaxPrimitivesPerSource];
        int count = ThermalSignatureModel.EvaluatePrimitives(sources, observer, destination);
        var result = new RadiantPrimitive[count];
        Array.Copy(destination, result, count);
        return result;
    }

    private static SpectralBandValues WithBand(SpectralBandValues values, SpectralBand band, double intensity)
    {
        values[(int)band] = intensity;
        return values;
    }

    private static double TotalBand(RadiantPrimitive[] primitives, SpectralBand band)
    {
        double total = 0.0;
        foreach (RadiantPrimitive primitive in primitives)
        {
            total += primitive.GetIntensityWsr(band);
        }

        return total;
    }

    private static void AssertVec(Vec3d expected, Vec3d actual)
    {
        Assert.Equal(expected.X, actual.X, 9);
        Assert.Equal(expected.Y, actual.Y, 9);
        Assert.Equal(expected.Z, actual.Z, 9);
    }

    private static OpticalPathResult EvaluateBackground(SimDefSet assets, Vec3d fromM, Vec3d toM)
    {
        var environment = new OpticalEnvironment
        {
            Atmosphere = assets.Atmospheres["air.simdef"],
            Terrain = assets.Terrains["terrain.simdef"],
            SunDirectionWorld = new Vec3d(0.0, 0.0, 1.0),
        };
        return OpticalPathIntegrator.Evaluate(
            environment,
            new OpticalPathRequest
            {
                FromM = fromM,
                ToM = toM,
                Bands = SpectralBandMask.NearUv | SpectralBandMask.Lwir,
                Target = new RadiantPrimitive { ProjectedAreaM2 = 0.5 },
            });
    }

    /// <summary>Exposes a planar terrain only through ITerrainService to exercise the generic probe path.</summary>
    private sealed class OpticalTerrainForwarder : ITerrainService
    {
        private readonly PlanarTerrainService inner;

        public OpticalTerrainForwarder(PlanarTerrainService inner) => this.inner = inner;

        public TerrainRayHit RaycastLos(Vec3d originM, Vec3d targetM) => inner.RaycastLos(originM, targetM);

        public TerrainRayHit RaycastLos(Vec3d originM, Vec3d targetM, HorizonModel horizon) =>
            inner.RaycastLos(originM, targetM, horizon);

        public SurfaceSample SampleSurface(double xM, double yM) => inner.SampleSurface(xM, yM);
    }

    private static SimDefSet LoadEnvironmentAssets(string terrainMaterial = "Grassland", double boundsNm = 220.0, double slopeXRad = 0.0)
    {
        string airYaml = File.ReadAllText(Path.Combine(AppContext.BaseDirectory, "FlightFixtures", "air.yaml"));
        string terrainYaml = FormattableString.Invariant($"""
            role: terrain
            min_x_nm: {-boundsNm}
            min_y_nm: {-boundsNm}
            max_x_nm: {boundsNm}
            max_y_nm: {boundsNm}
            origin_height_m: 0
            slope_x_rad: {slopeXRad}
            slope_y_rad: 0
            roughness_m: 0
            material: {terrainMaterial}
            """);
        return SimDef.Load(new Dictionary<string, ReadOnlyMemory<byte>>
        {
            ["air.simdef"] = ConfigBaker.Bake(airYaml),
            ["terrain.simdef"] = ConfigBaker.Bake(terrainYaml),
        });
    }
}
