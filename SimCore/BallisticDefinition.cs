using System;
using SimCore.Contracts;

namespace SimCore;

public enum BallisticKind : byte
{
    Projectile = 1,
    Chaff = 2,
    Flare = 3
}

public readonly record struct BallisticDecoyParameters(
    double BloomTimeS,
    double BloomAreaMultiplier,
    double BurnTimeS,
    double PeakIntensity);

public readonly record struct BallisticState(
    Vec3d PositionM,
    Vec3d VelocityMps,
    double FlightTimeS,
    bool Active,
    double Intensity);

public sealed class BallisticDefinition
{
    private readonly OrdnanceDragPoint[] cdCurve;

    public RcsProfile? Rcs { get; private set; }
    public System.Collections.Generic.IReadOnlyList<SensorMountSpec> SensorMounts { get; private set; } = Array.Empty<SensorMountSpec>();
    public double? PeakRcsM2 { get; private set; }

    /// <summary>Optional physical chaff-cloud volume/extinction parameters; null keeps chaff as a pure resolved scatterer.</summary>
    public ChaffObscurationParameters? Obscuration { get; private set; }

    internal BallisticDefinition WithRcs(in RcsProfile rcs)
    {
        RfDefinitionValidation.ValidateRcsProfile(in rcs);
        var copy = (BallisticDefinition)MemberwiseClone();
        copy.Rcs = rcs;
        return copy;
    }

    internal BallisticDefinition WithSensorMounts(SensorMountSpec[] mounts)
    {
        RfDefinitionValidation.ValidateSensorMountList(mounts);
        var copy = (BallisticDefinition)MemberwiseClone();
        copy.SensorMounts = Array.AsReadOnly(mounts);
        return copy;
    }

    internal BallisticDefinition WithPeakRcsM2(double peakRcsM2)
    {
        if (Kind != BallisticKind.Chaff || !double.IsFinite(peakRcsM2) || peakRcsM2 <= 0.0)
        {
            throw new ArgumentOutOfRangeException(nameof(peakRcsM2), "Peak RCS requires a chaff ballistic definition and a finite positive value.");
        }

        var copy = (BallisticDefinition)MemberwiseClone();
        copy.PeakRcsM2 = peakRcsM2;
        return copy;
    }

    internal BallisticDefinition WithChaffObscuration(in ChaffObscurationParameters obscuration)
    {
        if (Kind != BallisticKind.Chaff)
        {
            throw new ArgumentException("Chaff obscuration parameters require a chaff ballistic definition.", nameof(obscuration));
        }

        obscuration.Validate();
        var copy = (BallisticDefinition)MemberwiseClone();
        copy.Obscuration = obscuration;
        return copy;
    }

    public BallisticDefinition(
        BallisticKind kind,
        double massKg,
        double caliberM,
        double dispersionRad,
        ReadOnlySpan<OrdnanceDragPoint> cdCurve,
        BallisticDecoyParameters? decoy = null)
    {
        if (kind is not (BallisticKind.Projectile or BallisticKind.Chaff or BallisticKind.Flare))
        {
            throw new ArgumentOutOfRangeException(nameof(kind));
        }

        if (!double.IsFinite(massKg) || massKg <= 0)
        {
            throw new ArgumentOutOfRangeException(nameof(massKg));
        }

        if (!double.IsFinite(caliberM) || caliberM <= 0)
        {
            throw new ArgumentOutOfRangeException(nameof(caliberM));
        }

        if (!double.IsFinite(dispersionRad) || dispersionRad < 0)
        {
            throw new ArgumentOutOfRangeException(nameof(dispersionRad));
        }

        if (cdCurve.Length < 2)
        {
            throw new ArgumentException("Drag curve requires at least two points.", nameof(cdCurve));
        }

        var validatedCurve = new OrdnanceDragPoint[cdCurve.Length];
        double previousMach = double.NegativeInfinity;
        for (int i = 0; i < cdCurve.Length; i++)
        {
            OrdnanceDragPoint point = cdCurve[i];
            if (!double.IsFinite(point.Mach) || point.Mach < 0 || point.Mach <= previousMach)
            {
                throw new ArgumentException("Drag curve Mach knots must be finite, nonnegative, and strictly increasing.", nameof(cdCurve));
            }

            if (!double.IsFinite(point.Cd) || point.Cd < 0)
            {
                throw new ArgumentException("Drag curve Cd values must be finite and nonnegative.", nameof(cdCurve));
            }

            validatedCurve[i] = point;
            previousMach = point.Mach;
        }

        if (kind == BallisticKind.Projectile && decoy is not null)
        {
            throw new ArgumentException("Projectiles must not define a decoy block.", nameof(decoy));
        }

        if (kind != BallisticKind.Projectile)
        {
            if (decoy is not { } d)
            {
                throw new ArgumentException("Chaff and flare assets require a decoy block.", nameof(decoy));
            }

            if (!double.IsFinite(d.BloomTimeS) || d.BloomTimeS <= 0 ||
                !double.IsFinite(d.BloomAreaMultiplier) || d.BloomAreaMultiplier < 1.0 ||
                !double.IsFinite(d.BurnTimeS) || d.BurnTimeS <= 0 ||
                !double.IsFinite(d.PeakIntensity) || d.PeakIntensity <= 0)
            {
                throw new ArgumentOutOfRangeException(nameof(decoy));
            }
        }

        Kind = kind;
        MassKg = massKg;
        CaliberM = caliberM;
        ReferenceAreaM2 = Math.PI * (caliberM * 0.5) * (caliberM * 0.5);
        DispersionRad = dispersionRad;
        Decoy = decoy;
        this.cdCurve = validatedCurve;
    }

    public BallisticKind Kind { get; }
    public double MassKg { get; }
    public double CaliberM { get; }
    public double ReferenceAreaM2 { get; }
    public double DispersionRad { get; }
    public BallisticDecoyParameters? Decoy { get; }
    public ReadOnlySpan<OrdnanceDragPoint> CdCurve => cdCurve;

    public double EvaluateCd(double mach)
    {
        if (!double.IsFinite(mach))
        {
            throw new ArgumentOutOfRangeException(nameof(mach));
        }

        if (mach <= cdCurve[0].Mach)
        {
            return cdCurve[0].Cd;
        }

        int last = cdCurve.Length - 1;
        if (mach >= cdCurve[last].Mach)
        {
            return cdCurve[last].Cd;
        }

        for (int i = 1; i < cdCurve.Length; i++)
        {
            if (mach <= cdCurve[i].Mach)
            {
                OrdnanceDragPoint low = cdCurve[i - 1];
                OrdnanceDragPoint high = cdCurve[i];
                double fraction = (mach - low.Mach) / (high.Mach - low.Mach);
                return low.Cd + fraction * (high.Cd - low.Cd);
            }
        }

        return cdCurve[last].Cd;
    }

    public double EvaluateAreaM2(double flightTimeS)
    {
        if (!double.IsFinite(flightTimeS))
        {
            throw new ArgumentOutOfRangeException(nameof(flightTimeS));
        }

        if (Decoy is not { } d)
        {
            return ReferenceAreaM2;
        }

        double bloom = Math.Clamp(flightTimeS / d.BloomTimeS, 0.0, 1.0);
        return ReferenceAreaM2 * (1.0 + (d.BloomAreaMultiplier - 1.0) * bloom);
    }

    public bool EvaluateActive(double flightTimeS)
    {
        if (!double.IsFinite(flightTimeS))
        {
            throw new ArgumentOutOfRangeException(nameof(flightTimeS));
        }

        return Decoy is not { } d || flightTimeS < d.BurnTimeS;
    }

    public double EvaluateIntensity(double flightTimeS)
    {
        if (!double.IsFinite(flightTimeS))
        {
            throw new ArgumentOutOfRangeException(nameof(flightTimeS));
        }

        if (Decoy is not { } d)
        {
            return 0.0;
        }

        if (flightTimeS >= d.BurnTimeS)
        {
            return 0.0;
        }

        double bloom = Math.Clamp(flightTimeS / d.BloomTimeS, 0.0, 1.0);
        return d.PeakIntensity * (0.2 + 0.8 * bloom);
    }

    /// <summary>
    /// Current bloomed chaff cloud radius r(t) in metres: linear from InitialRadiusM to MaxCloudRadiusM over
    /// BloomTimeS. Returns 0 for non-chaff definitions or chaff without obscuration parameters.
    /// </summary>
    public double EvaluateCloudRadiusM(double flightTimeS)
    {
        if (!double.IsFinite(flightTimeS))
        {
            throw new ArgumentOutOfRangeException(nameof(flightTimeS));
        }

        if (Kind != BallisticKind.Chaff || Obscuration is not { } o)
        {
            return 0.0;
        }

        double bloom = Math.Clamp(flightTimeS / o.BloomTimeS, 0.0, 1.0);
        return o.InitialRadiusM + ((o.MaxCloudRadiusM - o.InitialRadiusM) * bloom);
    }

    /// <summary>
    /// Volumetric extinction coefficient alpha (1/m) at the cloud centre:
    /// <c>sigma_m * MassKg * intensity * BandExtinctionScale / ((4/3) * pi * r(t)^3)</c>.
    /// Returns 0 for non-chaff definitions, chaff without obscuration parameters, or zero intensity.
    /// </summary>
    public double EvaluateChaffExtinctionCoeffPerM(double flightTimeS, double intensity)
    {
        if (!double.IsFinite(flightTimeS))
        {
            throw new ArgumentOutOfRangeException(nameof(flightTimeS));
        }

        if (!double.IsFinite(intensity) || intensity < 0.0)
        {
            throw new ArgumentOutOfRangeException(nameof(intensity));
        }

        if (Kind != BallisticKind.Chaff || Obscuration is not { } o)
        {
            return 0.0;
        }

        double radiusM = EvaluateCloudRadiusM(flightTimeS);
        if (!(radiusM > 0.0))
        {
            return 0.0;
        }

        double volumeM3 = (4.0 / 3.0) * Math.PI * radiusM * radiusM * radiusM;
        return o.ExtinctionCrossSectionM2PerKg * MassKg * intensity * o.BandExtinctionScale / volumeM3;
    }
}
