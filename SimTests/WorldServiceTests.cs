using System;
using SimCore;
using SimCore.Contracts;
using Xunit;

namespace SimTests;

public sealed class WorldServiceTests
{
    [Theory]
    [InlineData(0, 288.15, 1.225000018, 340.293988026)]
    [InlineData(11000, 216.65, 0.363917648, 295.069493509)]
    [InlineData(20000, 216.65, 0.088034685, 295.069493509)]
    [InlineData(25000, 221.65, 0.03946571655883877, 298.45498168015223)]
    [InlineData(40000, 251.05, 0.0038509935926590456, 317.6326057238142)]
    [InlineData(60000, 245.45, 0.00028831915511117254, 314.0700204064374)]
    [InlineData(80000, 196.65, 1.570042113233358e-05, 281.12012670689376)]
    [InlineData(84852, 186.946, 6.957822285572007e-06, 274.0962242881649)]
    public void AtmosphereMatchesReference(double altitudeM, double temperature, double density, double soundSpeed)
    {
        const double radiusM = 6_356_766;
        var atmosphere = new AtmosphereService(0, []);
        double geometricM = radiusM * altitudeM / (radiusM - altitudeM);
        AtmosphereSample sample = atmosphere.Sample(new Vec3d(0, 0, geometricM), 0);
        Assert.InRange(sample.TemperatureK, temperature - 1e-9, temperature + 1e-9);
        Assert.InRange(sample.DensityKgM3, density - 1e-8, density + 1e-8);
        Assert.InRange(sample.SpeedOfSoundMps, soundSpeed - 1e-6, soundSpeed + 1e-6);
    }

    [Fact]
    public void AtmosphereClampsAtModelTopAndSeaLevel()
    {
        const double radiusM = 6_356_766;
        const double topGeopotentialM = 84_852;
        double topGeometricM = radiusM * topGeopotentialM / (radiusM - topGeopotentialM);
        var atmosphere = new AtmosphereService(0, []);

        AtmosphereSample atTop = atmosphere.Sample(new Vec3d(0, 0, topGeometricM), 0);
        AtmosphereSample aboveTop = atmosphere.Sample(new Vec3d(0, 0, topGeometricM + 50_000), 0);
        AtmosphereSample farAbove = atmosphere.Sample(new Vec3d(0, 0, 1e30), 0);
        foreach (AtmosphereSample sample in new[] { aboveTop, farAbove })
        {
            Assert.Equal(atTop.TemperatureK, sample.TemperatureK, 12);
            Assert.Equal(atTop.DensityKgM3, sample.DensityKgM3, 12);
            Assert.Equal(atTop.SpeedOfSoundMps, sample.SpeedOfSoundMps, 12);
        }

        AtmosphereSample atSeaLevel = atmosphere.Sample(default, 0);
        AtmosphereSample belowSeaLevel = atmosphere.Sample(new Vec3d(0, 0, -5000), 0);
        Assert.Equal(atSeaLevel.TemperatureK, belowSeaLevel.TemperatureK, 12);
        Assert.Equal(atSeaLevel.DensityKgM3, belowSeaLevel.DensityKgM3, 12);
        Assert.Equal(atSeaLevel.SpeedOfSoundMps, belowSeaLevel.SpeedOfSoundMps, 12);
    }

    [Fact]
    public void AtmosphereAcceptsWindKnotsThroughModelTop()
    {
        var knots = new[]
        {
            new WindKnot(0, new Vec3d(1, 0, 0)),
            new WindKnot(60_000, new Vec3d(9, 0, 0)),
        };
        var atmosphere = new AtmosphereService(0, knots);
        const double radiusM = 6_356_766;
        double geometric30Km = radiusM * 30_000 / (radiusM - 30_000);
        Assert.Equal(5.0, atmosphere.Sample(new Vec3d(0, 0, geometric30Km), 0).WindMps.X, 12);

        double geometricTop = radiusM * 84_852 / (radiusM - 84_852);
        Assert.Equal(9.0, atmosphere.Sample(new Vec3d(0, 0, geometricTop), 0).WindMps.X, 12);
        Assert.Throws<ArgumentException>(() => new AtmosphereService(0, [new WindKnot(84_853, new Vec3d(1, 0, 0))]));
        Assert.Throws<ArgumentException>(() => new AtmosphereService(0, [new WindKnot(-1, new Vec3d(1, 0, 0))]));
        Assert.Throws<ArgumentException>(() => new AtmosphereService(0, [new WindKnot(2000, new Vec3d(1, 0, 0)), new WindKnot(2000, new Vec3d(2, 0, 0))]));
    }

    [Fact]
    public void WindIsInterpolatedAndGustQueriesDoNotChangeState()
    {
        var knots = new[] { new WindKnot(0, new Vec3d(2, 0, 0)), new WindKnot(2000, new Vec3d(10, 0, 0)) };
        var gust = new GustField(default, new Vec3d(10, 10, 2000), 0, 10, new Vec3d(1, 2, 3), 123);
        var atmosphere = new AtmosphereService(0, knots, gust);
        knots[0] = default;
        const double radiusM = 6_356_766;
        var point = new Vec3d(5, 5, radiusM * 1000 / (radiusM - 1000));
        Assert.Equal(6, atmosphere.Sample(point, 0).WindMps.X, 12);
        Vec3d first = atmosphere.Sample(point, 5).WindMps;
        Assert.NotEqual(0, first.Y);
        Assert.Equal(0, atmosphere.Sample(new Vec3d(0, 5, point.Z), 5).WindMps.Y);
        Assert.Equal(first, atmosphere.Sample(point, 5).WindMps);
        Assert.Equal(2, atmosphere.Sample(new Vec3d(0, 0, -100), 0).WindMps.X);
        Assert.Equal(10, atmosphere.Sample(new Vec3d(0, 0, 1e30), 0).WindMps.X);
        Assert.Throws<ArgumentOutOfRangeException>(() => atmosphere.Sample(new Vec3d(double.NaN, 0, 0), 0));
        Assert.Throws<ArgumentOutOfRangeException>(() => atmosphere.Sample(default, -1));
    }

    [Fact]
    public void TerrainDistinguishesContactFromClearance()
    {
        var bounds = new TerrainBounds(-1, -1, 25_000, 10);
        var flat = new PlanarTerrainService(bounds, 0, 0, 0, SurfaceMaterialId.Grassland, 0);
        var slope = new PlanarTerrainService(bounds, 0, 0.5, 0, SurfaceMaterialId.Grassland, 0);
        TerrainRayHit vertical = flat.RaycastLos(new Vec3d(0, 0, 10), new Vec3d(0, 0, -10));
        Assert.True(vertical.Occluded);
        Assert.Equal(10, vertical.HitDistanceM, 12);
        Assert.Equal(0, vertical.HitPosM.Z);
        Assert.False(flat.RaycastLos(new Vec3d(0, 0, 10), new Vec3d(100, 0, 10)).Occluded);
        TerrainRayHit chord = flat.RaycastLos(new Vec3d(0, 0, 5), new Vec3d(20_000, 0, 5));
        Assert.True(chord.Occluded);
        Assert.InRange(chord.HitDistanceM, 0, 10_000);
        Assert.True(flat.RaycastLos(new Vec3d(0, 0, 0), new Vec3d(0, 0, 0)).Occluded);
        Assert.False(flat.RaycastLos(new Vec3d(0, 0, 1), new Vec3d(0, 0, 1)).Occluded);
        TerrainRayHit endpoint = slope.RaycastLos(new Vec3d(4, 0, 6), new Vec3d(4, 0, 2));
        Assert.True(endpoint.Occluded);
        Assert.Equal(4, endpoint.HitDistanceM, 12);
        Assert.Equal(2, endpoint.HitPosM.Z);
        Assert.Equal(-1 / Math.Sqrt(5), endpoint.HitNormal.X, 12);
        Assert.Equal(SurfaceMaterialId.Grassland, endpoint.MaterialId);
        Assert.False(slope.RaycastLos(new Vec3d(0, 0, 5), new Vec3d(4, 0, 5)).Occluded);
        Assert.Throws<ArgumentOutOfRangeException>(() => slope.SampleSurface(-2, 0));
    }

    [Fact]
    public void WarmedWorldQueriesAllocateNothing()
    {
        var air = new AtmosphereService(0, []);
        var ground = new PlanarTerrainService(new TerrainBounds(-1, -1, 100, 1),
            0, 0, 0, SurfaceMaterialId.Grassland, 0);
        var point = new Vec3d(0, 0, 5);
        var target = new Vec3d(10, 0, -1);
        for (int i = 0; i < 2000; i++)
        {
            _ = air.Sample(point, i);
            _ = ground.RaycastLos(point, target);
        }

        long before = GC.GetAllocatedBytesForCurrentThread();
        double total = 0;
        for (int i = 0; i < 1000; i++)
        {
            total += air.Sample(point, i).DensityKgM3;
            total += ground.RaycastLos(point, target).HitDistanceM;
        }

        long used = GC.GetAllocatedBytesForCurrentThread() - before;
        Assert.Equal(0, used);
        Assert.True(total > 0);
    }

    [Fact]
    public void RaycastLosOccludesExactGrazingTangency()
    {
        const double effectiveRadiusM = 8_495_000.0;
        const double distanceM = 20_000.0;
        // At equal heights h = D^2 / (8 * Re), the midpoint clearance over 4/3-Earth curvature is 0.0 m.
        double h = (distanceM * distanceM) / (8.0 * effectiveRadiusM);
        var ground = new PlanarTerrainService(new TerrainBounds(-1000, -1000, 30_000, 1000),
            0, 0, 0, SurfaceMaterialId.Grassland, 0);

        TerrainRayHit tangentHit = ground.RaycastLos(new Vec3d(0, 0, h), new Vec3d(distanceM, 0, h));
        Assert.True(tangentHit.Occluded);

        TerrainRayHit clearHit = ground.RaycastLos(new Vec3d(0, 0, h + 1e-3), new Vec3d(distanceM, 0, h + 1e-3));
        Assert.False(clearHit.Occluded);
    }
}
