using System;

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

/// <summary>
/// Effective Earth radius used for line-of-sight refraction. RF keeps the 4/3-Earth
/// radius (8,495 km) for bit-identical Phase 1-3 behaviour; optical links use the
/// geometric radius (6,371 km). See Docs/CONTRACTS.md.
/// </summary>
public enum HorizonModel : byte
{
    RfFourThirds = 0,
    OpticalGeometric = 1,
}

public interface ITerrainService
{
    TerrainRayHit RaycastLos(Vec3d originM, Vec3d targetM);

    /// <summary>
    /// Horizon-model-specific terrain line-of-sight ray. The two-argument overload remains
    /// strictly <see cref="HorizonModel.RfFourThirds"/> so legacy RF and replay hashes are
    /// unchanged. Implementations that only support RF inherit this default method.
    /// </summary>
    TerrainRayHit RaycastLos(Vec3d originM, Vec3d targetM, HorizonModel horizon)
    {
        if (horizon == HorizonModel.RfFourThirds)
        {
            return RaycastLos(originM, targetM);
        }

        if (horizon != HorizonModel.OpticalGeometric)
        {
            throw new ArgumentOutOfRangeException(nameof(horizon));
        }

        throw new NotSupportedException("Terrain service does not implement the optical geometric horizon raycast.");
    }

    SurfaceSample SampleSurface(double xM, double yM);
}

public interface IDeterministicTerrainDigest
{
    ulong ComputeStateDigest();
}
