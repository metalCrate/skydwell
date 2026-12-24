using System;
using System.Runtime.CompilerServices;

namespace SimCore.Contracts;

/// <summary>
/// Frozen EO/IR spectral bands. Radiometric bands 0-5 are the passive thermal/reflected
/// bands; 6-8 are active laser lines carried through the same path integrator.
/// </summary>
public enum SpectralBand : byte
{
    Uvc = 0,
    NearUv = 1,
    Swir = 2,
    MwirCont = 3,
    MwirPlume = 4,
    Lwir = 5,
    Laser1064 = 6,
    Laser1540 = 7,
    Laser10600 = 8,
}

[Flags]
public enum SpectralBandMask : ushort
{
    None = 0,
    Uvc = 1 << 0,
    NearUv = 1 << 1,
    Swir = 1 << 2,
    MwirCont = 1 << 3,
    MwirPlume = 1 << 4,
    Lwir = 1 << 5,
    Laser1064 = 1 << 6,
    Laser1540 = 1 << 7,
    Laser10600 = 1 << 8,
    AllRadiometric = Uvc | NearUv | Swir | MwirCont | MwirPlume | Lwir,
    AllLasers = Laser1064 | Laser1540 | Laser10600,
    All = AllRadiometric | AllLasers,
}

public static class SpectralBands
{
    public const int Count = 9;

    public static SpectralBandMask ToMask(SpectralBand band)
    {
        Validate(band);
        return (SpectralBandMask)(1 << (int)band);
    }

    public static bool Includes(SpectralBandMask mask, SpectralBand band)
    {
        Validate(mask);
        Validate(band);
        return (mask & (SpectralBandMask)(1 << (int)band)) != 0;
    }

    public static bool IsRadiometric(SpectralBand band)
    {
        Validate(band);
        return band <= SpectralBand.Lwir;
    }

    public static void Validate(SpectralBand band)
    {
        if ((uint)band >= Count)
        {
            throw new ArgumentOutOfRangeException(nameof(band));
        }
    }

    public static void Validate(SpectralBandMask mask)
    {
        if ((mask & ~SpectralBandMask.All) != 0)
        {
            throw new ArgumentOutOfRangeException(nameof(mask));
        }
    }
}

/// <summary>Fixed-width per-band double values indexed by <see cref="SpectralBand"/>.</summary>
[InlineArray(SpectralBands.Count)]
public struct SpectralBandValues
{
    private double _element0;
}

/// <summary>
/// Blind physical radiant emitter consumed by EO/IR seekers and scene rasterizers.
/// It carries world kinematics, projected geometry and band-integrated radiant intensity
/// I_b (W/sr) only. By contract it must never grow EntityHandle, EntityKind, IsFlare,
/// FlareKind, AfterburnerOn or Faction fields (guardrail R-01).
/// </summary>
public readonly struct RadiantPrimitive
{
    public Vec3d PositionM { get; init; }
    public Vec3d VelocityMps { get; init; }
    public double ProjectedAreaM2 { get; init; }
    public double RadiusM { get; init; }
    /// <summary>
    /// Optional geometric rasterization radius (m) for multi-segment primitives whose drawn
    /// overlap radius exceeds <c>sqrt(ProjectedAreaM2 / pi)</c>. Zero preserves legacy behavior.
    /// </summary>
    public double GeometricRadiusM { get; init; }
    public bool IsOpaqueSolid { get; init; }
    public SpectralBandValues IntensitiesWsr { get; init; }

    public double GetIntensityWsr(SpectralBand band)
    {
        SpectralBands.Validate(band);
        SpectralBandValues values = IntensitiesWsr;
        return values[(int)band];
    }

    /// <summary>Sum of the six passive radiometric bands (laser lines excluded).</summary>
    public double TotalRadiometricIntensityWsr
    {
        get
        {
            SpectralBandValues values = IntensitiesWsr;
            double total = 0.0;
            for (int i = 0; i < 6; i++)
            {
                total += values[i];
            }

            return total;
        }
    }

    public RadiantPrimitive WithIntensityWsr(SpectralBand band, double intensityWsr)
    {
        SpectralBands.Validate(band);
        if (!double.IsFinite(intensityWsr) || intensityWsr < 0.0)
        {
            throw new ArgumentOutOfRangeException(nameof(intensityWsr));
        }

        SpectralBandValues values = IntensitiesWsr;
        values[(int)band] = intensityWsr;
        return new RadiantPrimitive
        {
            PositionM = PositionM,
            VelocityMps = VelocityMps,
            ProjectedAreaM2 = ProjectedAreaM2,
            RadiusM = RadiusM,
            GeometricRadiusM = GeometricRadiusM,
            IsOpaqueSolid = IsOpaqueSolid,
            IntensitiesWsr = values,
        };
    }
}

public enum OpticalObstruction : byte
{
    None = 0,
    Horizon = 1,
    Terrain = 2,
}

public enum BackgroundKind : byte
{
    None = 0,
    Sky = 1,
    Terrain = 2,
    Water = 3,
    CloudDeck = 4,
    EarthLimb = 5,
}

/// <summary>
/// One shared optical path query: observer/sensor <see cref="FromM"/>, target/emitter
/// <see cref="ToM"/>, the bands to evaluate and the blind target primitive used for the
/// signed contrast term. A zero target primitive (or zero area) evaluates transmittance,
/// path radiance and background only.
/// </summary>
public readonly struct OpticalPathRequest
{
    public OpticalPathRequest()
    {
    }

    public Vec3d FromM { get; init; }
    public Vec3d ToM { get; init; }
    public SpectralBandMask Bands { get; init; } = SpectralBandMask.AllRadiometric;
    public RadiantPrimitive Target { get; init; }
    public double IfovRad { get; init; } = 1e-3;
}

/// <summary>
/// Result of <c>OpticalPathIntegrator.Evaluate</c>. Entries for bands outside the requested
/// mask are finite 0.0. An obstructed target path zeroes every per-band field and records
/// the obstruction; callers must check <see cref="Obstruction"/> before using irradiance.
/// </summary>
public readonly struct OpticalPathResult
{
    public SpectralBandMask EvaluatedBands { get; init; }
    public OpticalObstruction Obstruction { get; init; }
    public BackgroundKind Background { get; init; }
    public bool Occluded => Obstruction != OpticalObstruction.None;
    public bool OccludedByHorizon => Obstruction == OpticalObstruction.Horizon;
    public bool OccludedByTerrain => Obstruction == OpticalObstruction.Terrain;
    public double RangeM { get; init; }
    public double HorizonLimitM { get; init; }
    public double BackgroundRangeM { get; init; }
    public double CloudOpticalDepth { get; init; }
    public SpectralBandValues TransmittanceLin { get; init; }
    public SpectralBandValues PathRadianceWm2Sr { get; init; }
    public SpectralBandValues BackgroundRadianceWm2Sr { get; init; }
    public SpectralBandValues SignedContrastIrradianceWm2 { get; init; }
    public SpectralBandValues BackgroundPixelIrradianceWm2 { get; init; }

    public double GetTransmittanceLin(SpectralBand band)
    {
        SpectralBandValues values = TransmittanceLin;
        return values[(int)band];
    }

    public double GetPathRadianceWm2Sr(SpectralBand band)
    {
        SpectralBandValues values = PathRadianceWm2Sr;
        return values[(int)band];
    }

    public double GetBackgroundRadianceWm2Sr(SpectralBand band)
    {
        SpectralBandValues values = BackgroundRadianceWm2Sr;
        return values[(int)band];
    }

    public double GetSignedContrastIrradianceWm2(SpectralBand band)
    {
        SpectralBandValues values = SignedContrastIrradianceWm2;
        return values[(int)band];
    }

    public double GetBackgroundPixelIrradianceWm2(SpectralBand band)
    {
        SpectralBandValues values = BackgroundPixelIrradianceWm2;
        return values[(int)band];
    }
}
