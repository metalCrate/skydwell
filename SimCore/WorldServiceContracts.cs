namespace SimCore.Contracts;

public readonly struct AtmosphereSample
{
    public double TemperatureK { get; init; }
    public double DensityKgM3 { get; init; }
    public double SpeedOfSoundMps { get; init; }
    public Vec3d WindMps { get; init; }
}

public interface IAtmosphereService
{
    AtmosphereSample Sample(Vec3d positionM, double simTimeS);

    // Geometric mean-sea-level altitude of a world position. A service with a raised origin overrides this.
    double GeometricAltitudeM(Vec3d positionM) => positionM.Z;
}

public enum SurfaceMaterialId : byte
{
    SeawaterCalm, SeawaterModerate, SeawaterRough, IceFlat,
    SoilDryFlat, SoilWetFlat, Grassland, Forest, Urban, RockMountain
}

public readonly struct TerrainRayHit
{
    public bool Occluded { get; init; }
    public Vec3d HitPosM { get; init; }
    public Vec3d HitNormal { get; init; }
    public double HitDistanceM { get; init; }
    public SurfaceMaterialId MaterialId { get; init; }
}

public readonly struct SurfaceSample
{
    public double HeightM { get; init; }
    public Vec3d Normal { get; init; }
    public SurfaceMaterialId MaterialId { get; init; }
    public double LocalRoughnessSigmaHM { get; init; }
}

public interface ITerrainService
{
    TerrainRayHit RaycastLos(Vec3d originM, Vec3d targetM);
    SurfaceSample SampleSurface(double xM, double yM);
}

public interface IDeterministicTerrainDigest
{
    ulong ComputeStateDigest();
}
