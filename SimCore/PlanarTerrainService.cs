using System;
using SimCore.Contracts;

namespace SimCore;

public readonly record struct TerrainBounds(double MinXM, double MinYM, double MaxXM, double MaxYM);

public sealed class PlanarTerrainService : ITerrainService
{
    private const double TangencyToleranceM = 1e-9;
    private readonly TerrainBounds bounds;
    private readonly double originHeightM;
    private readonly double slopeX;
    private readonly double slopeY;
    private readonly SurfaceSample surface;

    public PlanarTerrainService(TerrainBounds bounds, double originHeightM, double slopeX, double slopeY,
        SurfaceMaterialId materialId, double roughnessM)
    {
        if (!double.IsFinite(bounds.MinXM) || !double.IsFinite(bounds.MinYM) ||
            !double.IsFinite(bounds.MaxXM) || !double.IsFinite(bounds.MaxYM) ||
            bounds.MinXM >= bounds.MaxXM || bounds.MinYM >= bounds.MaxYM ||
            !double.IsFinite(bounds.MaxXM - bounds.MinXM) || !double.IsFinite(bounds.MaxYM - bounds.MinYM))
        {
            throw new ArgumentOutOfRangeException(nameof(bounds));
        }

        this.bounds = bounds;
        this.originHeightM = originHeightM;
        this.slopeX = slopeX;
        this.slopeY = slopeY;
        if (!double.IsFinite(Height(bounds.MinXM, bounds.MinYM)) ||
            !double.IsFinite(Height(bounds.MinXM, bounds.MaxYM)) ||
            !double.IsFinite(Height(bounds.MaxXM, bounds.MinYM)) ||
            !double.IsFinite(Height(bounds.MaxXM, bounds.MaxYM)))
        {
            throw new ArgumentException("The terrain plane must have finite heights throughout its bounds.", nameof(bounds));
        }

        if (!double.IsFinite(roughnessM) || roughnessM < 0 || !Enum.IsDefined(materialId))
        {
            throw new ArgumentException("The surface material or roughness is invalid.", nameof(materialId));
        }

        surface = new SurfaceSample
        {
            Normal = SimMath.SafeNormalize(new Vec3d(-slopeX, -slopeY, 1)),
            MaterialId = materialId,
            LocalRoughnessSigmaHM = roughnessM
        };
    }

    public SurfaceSample SampleSurface(double xM, double yM)
    {
        if (!(xM >= bounds.MinXM && xM <= bounds.MaxXM))
        {
            throw new ArgumentOutOfRangeException(nameof(xM));
        }

        if (!(yM >= bounds.MinYM && yM <= bounds.MaxYM))
        {
            throw new ArgumentOutOfRangeException(nameof(yM));
        }

        return new SurfaceSample
        {
            HeightM = Height(xM, yM),
            Normal = surface.Normal,
            MaterialId = surface.MaterialId,
            LocalRoughnessSigmaHM = surface.LocalRoughnessSigmaHM
        };
    }

    /// <summary>The validated planar terrain bounds in world ENU metres.</summary>
    public TerrainBounds Bounds => bounds;

    public TerrainRayHit RaycastLos(Vec3d originM, Vec3d targetM) =>
        RaycastLos(originM, targetM, HorizonModel.RfFourThirds);

    public TerrainRayHit RaycastLos(Vec3d originM, Vec3d targetM, HorizonModel horizon)
    {
        double effectiveRadiusM = horizon switch
        {
            HorizonModel.RfFourThirds => OpticalMath.RfFourThirdsRadiusM,
            HorizonModel.OpticalGeometric => OpticalMath.OpticalEarthRadiusM,
            _ => throw new ArgumentOutOfRangeException(nameof(horizon)),
        };

        double start = originM.Z - SampleSurface(originM.X, originM.Y).HeightM;
        double end = targetM.Z - SampleSurface(targetM.X, targetM.Y).HeightM;
        double dx = targetM.X - originM.X;
        double dy = targetM.Y - originM.Y;
        double length = double.Hypot(double.Hypot(dx, dy), targetM.Z - originM.Z);
        double curvature = (dx / (2 * effectiveRadiusM)) * dx + (dy / (2 * effectiveRadiusM)) * dy;
        double slope = end - start - curvature;
        if (!double.IsFinite(start) || !double.IsFinite(end) || !double.IsFinite(length) ||
            !double.IsFinite(curvature) || !double.IsFinite(slope))
        {
            throw new ArgumentOutOfRangeException(nameof(targetM));
        }

        double u = 0;
        if (start > TangencyToleranceM)
        {
            // Clearance is convex. Find its minimum, then bisect only the descending limb.
            double high = curvature == 0 ? 1 : Math.Clamp(-0.5 * (slope / curvature), 0, 1);
            if (Clearance(start, end, curvature, high) > TangencyToleranceM)
            {
                return default;
            }

            double low = 0;
            for (int i = 0; i < 64; i++)
            {
                double midpoint = (low + high) * 0.5;
                if (Clearance(start, end, curvature, midpoint) > 0)
                {
                    low = midpoint;
                }
                else
                {
                    high = midpoint;
                }
            }

            u = high;
        }

        double x = double.Lerp(originM.X, targetM.X, u);
        double y = double.Lerp(originM.Y, targetM.Y, u);
        return new TerrainRayHit
        {
            Occluded = true,
            HitPosM = new Vec3d(x, y, Height(x, y)),
            HitNormal = surface.Normal,
            HitDistanceM = u * length,
            MaterialId = surface.MaterialId
        };
    }

    private static double Clearance(double start, double end, double curvature, double u) =>
        double.Lerp(start, end, u) - (curvature * u) * (1 - u);

    private double Height(double xM, double yM) => originHeightM + slopeX * xM + slopeY * yM;

    internal void WriteHash(System.IO.BinaryWriter writer)
    {
        writer.Write(bounds.MinXM);
        writer.Write(bounds.MinYM);
        writer.Write(bounds.MaxXM);
        writer.Write(bounds.MaxYM);
        writer.Write(originHeightM);
        writer.Write(slopeX);
        writer.Write(slopeY);
        writer.Write((byte)surface.MaterialId);
        writer.Write(surface.LocalRoughnessSigmaHM);
    }
}
