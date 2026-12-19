using System;
using SimCore.Contracts;

namespace SimCore;

/// <summary>
/// One axis-aligned cloud volume in world ENU metres carrying a uniform SI liquid water
/// content. Overlapping volumes add their liquid water content at a sample point.
/// </summary>
public readonly struct CloudVolume
{
    public Vec3d MinM { get; init; }
    public Vec3d MaxM { get; init; }
    public double LwcKgM3 { get; init; }

    public bool Contains(Vec3d positionM) =>
        positionM.X >= MinM.X && positionM.X <= MaxM.X &&
        positionM.Y >= MinM.Y && positionM.Y <= MaxM.Y &&
        positionM.Z >= MinM.Z && positionM.Z <= MaxM.Z;

    internal void Validate()
    {
        if (!double.IsFinite(MinM.X) || !double.IsFinite(MinM.Y) || !double.IsFinite(MinM.Z) ||
            !double.IsFinite(MaxM.X) || !double.IsFinite(MaxM.Y) || !double.IsFinite(MaxM.Z) ||
            !(MinM.X < MaxM.X) || !(MinM.Y < MaxM.Y) || !(MinM.Z < MaxM.Z))
        {
            throw new ArgumentOutOfRangeException(nameof(MinM), "Cloud volume bounds must be finite with Min < Max on every axis.");
        }

        if (!double.IsFinite(LwcKgM3) || LwcKgM3 <= 0.0)
        {
            throw new ArgumentOutOfRangeException(nameof(LwcKgM3), "Cloud liquid water content must be finite and positive (kg/m^3).");
        }
    }
}

/// <summary>
/// Deterministic, fixed-capacity CPU 3-D cloud volume grid. Volumes are axis-aligned boxes
/// carrying SI liquid water content (<see cref="CloudVolume.LwcKgM3"/>, kg/m^3). Queries
/// allocate no memory and use a fixed 100 m midpoint raymarch with early exit once the
/// optical depth exceeds 6.9 (transmittance below about 1e-3). RF cloud attenuation is a
/// separate Rayleigh/X-band term so optical cloud opacity does not hide radar targets.
/// </summary>
public sealed class CloudVolumeField
{
    public const int DefaultCapacity = 32;
    public const int MaxCapacity = 256;
    public const double RaymarchStepM = 100.0;
    public const double EarlyExitOpticalDepth = 6.9;
    public const double XBandReferenceFrequencyHz = 10_000_000_000.0;
    public const double XBandSpecificAttenuationM2PerKg = 0.01;

    // Mass extinction coefficients in m^2/kg of liquid water for cloud droplets with an
    // effective radius near 10 micrometres (geometric-optics plateau, Q_ext ~ 2).
    private const double UvcSpecificExtinctionM2PerKg = 160.0;
    private const double NearUvSpecificExtinctionM2PerKg = 160.0;
    private const double SwirSpecificExtinctionM2PerKg = 150.0;
    private const double MwirSpecificExtinctionM2PerKg = 140.0;
    private const double LwirSpecificExtinctionM2PerKg = 140.0;

    private readonly CloudVolume[] volumes;
    private int count;

    public CloudVolumeField(int capacity = DefaultCapacity)
    {
        if (capacity < 1 || capacity > MaxCapacity)
        {
            throw new ArgumentOutOfRangeException(nameof(capacity), "Cloud volume capacity must be between 1 and MaxCapacity.");
        }

        volumes = new CloudVolume[capacity];
    }

    public int Capacity => volumes.Length;
    public int Count => count;
    public ReadOnlySpan<CloudVolume> Volumes => volumes.AsSpan(0, count);

    /// <summary>Appends a cloud volume. Throws when the fixed capacity is full or the bounds/LWC are invalid.</summary>
    public int Add(Vec3d minM, Vec3d maxM, double lwcKgM3)
    {
        var volume = new CloudVolume { MinM = minM, MaxM = maxM, LwcKgM3 = lwcKgM3 };
        volume.Validate();
        if (count >= volumes.Length)
        {
            throw new InvalidOperationException("Cloud volume capacity exhausted.");
        }

        volumes[count] = volume;
        return count++;
    }

    public void Clear()
    {
        if (count > 0)
        {
            Array.Clear(volumes, 0, count);
        }

        count = 0;
    }

    public CloudVolume GetVolume(int index)
    {
        if ((uint)index >= (uint)count)
        {
            throw new ArgumentOutOfRangeException(nameof(index));
        }

        return volumes[index];
    }

    /// <summary>Sums the liquid water content (kg/m^3) of every volume containing the point.</summary>
    public double SampleLwcKgM3(Vec3d positionM)
    {
        double lwc = 0.0;
        for (int i = 0; i < count; i++)
        {
            if (volumes[i].Contains(positionM))
            {
                lwc += volumes[i].LwcKgM3;
            }
        }

        return lwc;
    }

    /// <summary>Mass extinction coefficient (m^2/kg) for a spectral band.</summary>
    public static double SpecificExtinctionM2PerKg(SpectralBand band)
    {
        SpectralBands.Validate(band);
        return band switch
        {
            SpectralBand.Uvc => UvcSpecificExtinctionM2PerKg,
            SpectralBand.NearUv => NearUvSpecificExtinctionM2PerKg,
            SpectralBand.Swir => SwirSpecificExtinctionM2PerKg,
            SpectralBand.MwirCont => MwirSpecificExtinctionM2PerKg,
            SpectralBand.MwirPlume => MwirSpecificExtinctionM2PerKg,
            SpectralBand.Lwir => LwirSpecificExtinctionM2PerKg,
            SpectralBand.Laser1064 => UvcSpecificExtinctionM2PerKg,
            SpectralBand.Laser1540 => SwirSpecificExtinctionM2PerKg,
            SpectralBand.Laser10600 => LwirSpecificExtinctionM2PerKg,
            _ => throw new ArgumentOutOfRangeException(nameof(band)),
        };
    }

    /// <summary>
    /// Fixed-step (Delta s = 100 m) midpoint raymarch optical depth for one band. Stops as
    /// soon as the accumulated depth exceeds 6.9. A 120 m thick cumulus at 0.5 g/m^3
    /// contributes at least one full step (tau = 7.0 in MWIR/LWIR).
    /// </summary>
    public double ComputeOpticalDepth(Vec3d fromM, Vec3d toM, SpectralBand band)
    {
        ValidateEndpoints(fromM, toM);
        SpectralBands.Validate(band);
        double dx = toM.X - fromM.X;
        double dy = toM.Y - fromM.Y;
        double dz = toM.Z - fromM.Z;
        double lengthM = Math.Sqrt((dx * dx) + (dy * dy) + (dz * dz));
        if (!double.IsFinite(lengthM))
        {
            throw new ArgumentOutOfRangeException(nameof(toM));
        }

        if (lengthM <= 0.0 || count == 0)
        {
            return 0.0;
        }

        double specificExtinction = SpecificExtinctionM2PerKg(band);
        double tau = 0.0;
        double s = 0.0;
        while (s < lengthM)
        {
            double step = Math.Min(RaymarchStepM, lengthM - s);
            double mid = s + (0.5 * step);
            double fraction = mid / lengthM;
            var sample = new Vec3d(fromM.X + (dx * fraction), fromM.Y + (dy * fraction), fromM.Z + (dz * fraction));
            double lwc = SampleLwcKgM3(sample);
            if (lwc > 0.0)
            {
                tau += specificExtinction * lwc * step;
            }

            s += step;
            if (tau > EarlyExitOpticalDepth)
            {
                break;
            }
        }

        return tau;
    }

    public double ComputePathTransmittance(Vec3d fromM, Vec3d toM, SpectralBand band) =>
        Math.Exp(-ComputeOpticalDepth(fromM, toM, band));

    /// <summary>
    /// X-band (or Rayleigh-scaled) RF power attenuation factor L >= 1 through the cloud
    /// field. The mass attenuation is 0.01 m^2/kg at 10 GHz and scales as (f/10 GHz)^2.
    /// </summary>
    public double ComputeRfPathAttenuationLin(Vec3d fromM, Vec3d toM, double frequencyHz)
    {
        ValidateEndpoints(fromM, toM);
        if (!double.IsFinite(frequencyHz) || frequencyHz <= 0.0)
        {
            throw new ArgumentOutOfRangeException(nameof(frequencyHz));
        }

        double dx = toM.X - fromM.X;
        double dy = toM.Y - fromM.Y;
        double dz = toM.Z - fromM.Z;
        double lengthM = Math.Sqrt((dx * dx) + (dy * dy) + (dz * dz));
        if (!double.IsFinite(lengthM))
        {
            throw new ArgumentOutOfRangeException(nameof(toM));
        }

        if (lengthM <= 0.0 || count == 0)
        {
            return 1.0;
        }

        double frequencyRatio = frequencyHz / XBandReferenceFrequencyHz;
        double specificAttenuation = XBandSpecificAttenuationM2PerKg * frequencyRatio * frequencyRatio;
        double tau = 0.0;
        for (int i = 0; i < count; i++)
        {
            CloudVolume volume = volumes[i];
            double chordM = RayBoxChordLengthM(fromM, dx, dy, dz, lengthM, in volume);
            if (chordM > 0.0)
            {
                tau += specificAttenuation * volume.LwcKgM3 * chordM;
            }
        }

        return Math.Exp(tau);
    }

    public double ComputeRfPathTransmittanceLin(Vec3d fromM, Vec3d toM, double frequencyHz) =>
        1.0 / ComputeRfPathAttenuationLin(fromM, toM, frequencyHz);

    /// <summary>
    /// Nearest cloud entry along a unit ray from the origin, using analytic slab tests
    /// against every volume. Returns false when no volume is entered within the range.
    /// </summary>
    public bool TryFindFirstCloudEntry(Vec3d originM, Vec3d directionUnit, double maxDistanceM, out double distanceM)
    {
        if (!IsFinite(originM) || !IsFinite(directionUnit))
        {
            throw new ArgumentOutOfRangeException(nameof(originM));
        }

        if (!double.IsFinite(maxDistanceM) || maxDistanceM < 0.0)
        {
            throw new ArgumentOutOfRangeException(nameof(maxDistanceM));
        }

        double best = double.PositiveInfinity;
        for (int i = 0; i < count; i++)
        {
            CloudVolume volume = volumes[i];
            double tMin = 0.0;
            double tMax = maxDistanceM;
            bool hit = true;
            hit &= Slab(originM.X, directionUnit.X, volume.MinM.X, volume.MaxM.X, ref tMin, ref tMax);
            hit &= Slab(originM.Y, directionUnit.Y, volume.MinM.Y, volume.MaxM.Y, ref tMin, ref tMax);
            hit &= Slab(originM.Z, directionUnit.Z, volume.MinM.Z, volume.MaxM.Z, ref tMin, ref tMax);
            if (hit && tMin <= tMax && tMin >= 0.0 && tMin < best)
            {
                best = tMin;
            }
        }

        if (double.IsPositiveInfinity(best))
        {
            distanceM = 0.0;
            return false;
        }

        distanceM = best;
        return true;
    }

    /// <summary>Deterministic FNV-1a 64-bit digest over the volume count and populated volumes in insertion order.</summary>
    public ulong ComputeStateDigest()
    {
        const ulong OffsetBasis = 14695981039346656037UL;
        ulong hash = OffsetBasis;
        hash = Mix(hash, (ulong)count);
        for (int i = 0; i < count; i++)
        {
            CloudVolume volume = volumes[i];
            hash = Mix(hash, BitConverter.DoubleToUInt64Bits(volume.MinM.X));
            hash = Mix(hash, BitConverter.DoubleToUInt64Bits(volume.MinM.Y));
            hash = Mix(hash, BitConverter.DoubleToUInt64Bits(volume.MinM.Z));
            hash = Mix(hash, BitConverter.DoubleToUInt64Bits(volume.MaxM.X));
            hash = Mix(hash, BitConverter.DoubleToUInt64Bits(volume.MaxM.Y));
            hash = Mix(hash, BitConverter.DoubleToUInt64Bits(volume.MaxM.Z));
            hash = Mix(hash, BitConverter.DoubleToUInt64Bits(volume.LwcKgM3));
        }

        return hash;
    }

    private static ulong Mix(ulong hash, ulong value)
    {
        const ulong Prime = 1099511628211UL;
        for (int shift = 0; shift < 64; shift += 8)
        {
            hash ^= (value >> shift) & 0xFFUL;
            hash *= Prime;
        }

        return hash;
    }

    private static double RayBoxChordLengthM(Vec3d originM, double dx, double dy, double dz, double lengthM, in CloudVolume volume)
    {
        double tMin = 0.0;
        double tMax = 1.0;
        if (!SlabUnit(originM.X, dx, volume.MinM.X, volume.MaxM.X, ref tMin, ref tMax) ||
            !SlabUnit(originM.Y, dy, volume.MinM.Y, volume.MaxM.Y, ref tMin, ref tMax) ||
            !SlabUnit(originM.Z, dz, volume.MinM.Z, volume.MaxM.Z, ref tMin, ref tMax) ||
            tMax < tMin)
        {
            return 0.0;
        }

        return (tMax - tMin) * lengthM;
    }

    private static bool SlabUnit(double origin, double delta, double min, double max, ref double tMin, ref double tMax)
    {
        if (Math.Abs(delta) < 1e-15)
        {
            return origin >= min && origin <= max;
        }

        double inverse = 1.0 / delta;
        double t1 = (min - origin) * inverse;
        double t2 = (max - origin) * inverse;
        if (t1 > t2)
        {
            (t1, t2) = (t2, t1);
        }

        if (t1 > tMin)
        {
            tMin = t1;
        }

        if (t2 < tMax)
        {
            tMax = t2;
        }

        return tMin <= tMax;
    }

    private static bool Slab(double origin, double direction, double min, double max, ref double tMin, ref double tMax)
    {
        if (Math.Abs(direction) < 1e-15)
        {
            return origin >= min && origin <= max;
        }

        double inverse = 1.0 / direction;
        double t1 = (min - origin) * inverse;
        double t2 = (max - origin) * inverse;
        if (t1 > t2)
        {
            (t1, t2) = (t2, t1);
        }

        if (t1 > tMin)
        {
            tMin = t1;
        }

        if (t2 < tMax)
        {
            tMax = t2;
        }

        return tMin <= tMax;
    }

    private static void ValidateEndpoints(Vec3d fromM, Vec3d toM)
    {
        if (!IsFinite(fromM) || !IsFinite(toM))
        {
            throw new ArgumentOutOfRangeException(nameof(toM), "Cloud ray endpoints must be finite.");
        }
    }

    private static bool IsFinite(Vec3d v) =>
        double.IsFinite(v.X) && double.IsFinite(v.Y) && double.IsFinite(v.Z);
}
