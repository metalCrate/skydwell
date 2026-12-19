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

/// <summary>
/// Optional physical flare model attached to a <see cref="BallisticKind.Flare"/> definition
/// by the YAML <c>flare_thermal:</c> block and role-local pack section 22. It carries the
/// smooth rise/burnout envelope, mass-burn fraction and optional thruster, plus the peak
/// per-band radiant intensities authored in W/sr.
/// </summary>
public readonly record struct FlareThermalParameters(
    double RiseTimeS,
    double BurnTimeS,
    double MinMassFraction,
    double ThrusterForceN,
    double ThrusterBurnS,
    double UvcPeakWsr,
    double NearUvPeakWsr,
    double SwirPeakWsr,
    double MwirContPeakWsr,
    double MwirPlumePeakWsr,
    double LwirPeakWsr)
{
    /// <summary>Number of little-endian f64 payload values in role-local ballistic section 22.</summary>
    public const int PayloadDoubleCount = 11;

    /// <summary>Exact payload length in bytes of optional section 22 (version 1): 88 bytes.</summary>
    public const int PayloadBytes = PayloadDoubleCount * sizeof(double);

    public void Validate()
    {
        if (!double.IsFinite(RiseTimeS) || RiseTimeS <= 0.0)
        {
            throw new ArgumentOutOfRangeException(nameof(RiseTimeS), "Flare rise time must be finite and positive.");
        }

        if (!double.IsFinite(BurnTimeS) || BurnTimeS <= 0.0)
        {
            throw new ArgumentOutOfRangeException(nameof(BurnTimeS), "Flare burn time must be finite and positive.");
        }

        if (!double.IsFinite(MinMassFraction) || MinMassFraction <= 0.0 || MinMassFraction > 1.0)
        {
            throw new ArgumentOutOfRangeException(nameof(MinMassFraction), "Flare minimum mass fraction must be in (0, 1].");
        }

        if (!double.IsFinite(ThrusterForceN) || ThrusterForceN < 0.0)
        {
            throw new ArgumentOutOfRangeException(nameof(ThrusterForceN), "Flare thruster force must be finite and nonnegative.");
        }

        if (!double.IsFinite(ThrusterBurnS) || ThrusterBurnS < 0.0)
        {
            throw new ArgumentOutOfRangeException(nameof(ThrusterBurnS), "Flare thruster burn time must be finite and nonnegative.");
        }

        if (ThrusterForceN > 0.0 && ThrusterBurnS <= 0.0)
        {
            throw new ArgumentOutOfRangeException(nameof(ThrusterBurnS), "A positive flare thruster force requires a positive thruster burn time.");
        }

        if (!NonNegative(UvcPeakWsr) || !NonNegative(NearUvPeakWsr) || !NonNegative(SwirPeakWsr) ||
            !NonNegative(MwirContPeakWsr) || !NonNegative(MwirPlumePeakWsr) || !NonNegative(LwirPeakWsr))
        {
            throw new ArgumentOutOfRangeException(nameof(UvcPeakWsr), "Flare peak band intensities must be finite and nonnegative.");
        }

        if (TotalPeakWsr <= 0.0)
        {
            throw new ArgumentOutOfRangeException(nameof(UvcPeakWsr), "A thermal flare must emit in at least one radiometric band.");
        }
    }

    public double TotalPeakWsr => UvcPeakWsr + NearUvPeakWsr + SwirPeakWsr + MwirContPeakWsr + MwirPlumePeakWsr + LwirPeakWsr;

    /// <summary>
    /// Smooth temporal envelope (1 - exp(-t/rise)) * smoothstep(t_burn, 0.85*t_burn, t).
    /// The descending smoothstep is 1 through 0.85*t_burn and falls smoothly to 0 at t_burn;
    /// it is exactly 0 from t_burn onward.
    /// </summary>
    public double EvaluateEnvelope(double flightTimeS)
    {
        if (!double.IsFinite(flightTimeS) || flightTimeS < 0.0)
        {
            throw new ArgumentOutOfRangeException(nameof(flightTimeS));
        }

        if (flightTimeS <= 0.0 || flightTimeS >= BurnTimeS)
        {
            return 0.0;
        }

        double rise = 1.0 - Math.Exp(-flightTimeS / RiseTimeS);
        double fadeStart = 0.85 * BurnTimeS;
        double fade = 1.0;
        if (flightTimeS > fadeStart)
        {
            double x = Math.Clamp((flightTimeS - BurnTimeS) / (fadeStart - BurnTimeS), 0.0, 1.0);
            fade = x * x * (3.0 - (2.0 * x));
        }

        return rise * fade;
    }

    /// <summary>Peak intensity in one band scaled by the smooth temporal envelope, in W/sr. Laser lines are zero.</summary>
    public double EvaluateBandIntensityWsr(SpectralBand band, double flightTimeS)
    {
        double peak = PeakForBand(band);
        return peak * EvaluateEnvelope(flightTimeS);
    }

    public SpectralBandValues EvaluateBandIntensitiesWsr(double flightTimeS)
    {
        double envelope = EvaluateEnvelope(flightTimeS);
        SpectralBandValues values = default;
        values[(int)SpectralBand.Uvc] = UvcPeakWsr * envelope;
        values[(int)SpectralBand.NearUv] = NearUvPeakWsr * envelope;
        values[(int)SpectralBand.Swir] = SwirPeakWsr * envelope;
        values[(int)SpectralBand.MwirCont] = MwirContPeakWsr * envelope;
        values[(int)SpectralBand.MwirPlume] = MwirPlumePeakWsr * envelope;
        values[(int)SpectralBand.Lwir] = LwirPeakWsr * envelope;
        return values;
    }

    private double PeakForBand(SpectralBand band) => band switch
    {
        SpectralBand.Uvc => UvcPeakWsr,
        SpectralBand.NearUv => NearUvPeakWsr,
        SpectralBand.Swir => SwirPeakWsr,
        SpectralBand.MwirCont => MwirContPeakWsr,
        SpectralBand.MwirPlume => MwirPlumePeakWsr,
        SpectralBand.Lwir => LwirPeakWsr,
        SpectralBand.Laser1064 or SpectralBand.Laser1540 or SpectralBand.Laser10600 => 0.0,
        _ => throw new ArgumentOutOfRangeException(nameof(band)),
    };

    private static bool NonNegative(double value) => double.IsFinite(value) && value >= 0.0;
}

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

    /// <summary>Optional physical mass-burn/spectral flare model; null keeps legacy flare kinematics and intensity curve bit-identical.</summary>
    public FlareThermalParameters? FlareThermal { get; private set; }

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

    internal BallisticDefinition WithFlareThermal(in FlareThermalParameters thermal)
    {
        if (Kind != BallisticKind.Flare)
        {
            throw new ArgumentException("Flare thermal parameters require a flare ballistic definition.", nameof(thermal));
        }

        thermal.Validate();
        var copy = (BallisticDefinition)MemberwiseClone();
        copy.FlareThermal = thermal;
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

        if (FlareThermal is { } thermal)
        {
            return flightTimeS < thermal.BurnTimeS;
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

        if (FlareThermal is { } thermal)
        {
            return d.PeakIntensity * thermal.EvaluateEnvelope(flightTimeS);
        }

        if (flightTimeS >= d.BurnTimeS)
        {
            return 0.0;
        }

        double bloom = Math.Clamp(flightTimeS / d.BloomTimeS, 0.0, 1.0);
        return d.PeakIntensity * (0.2 + 0.8 * bloom);
    }

    /// <summary>
    /// Remaining mass fraction mu(t) = max(mu_min, 1 - (1 - mu_min) * t / t_burn) for a
    /// thermal flare; legacy definitions return 1.0.
    /// </summary>
    public double EvaluateMassFraction(double flightTimeS)
    {
        if (!double.IsFinite(flightTimeS) || flightTimeS < 0.0)
        {
            throw new ArgumentOutOfRangeException(nameof(flightTimeS));
        }

        if (FlareThermal is not { } thermal)
        {
            return 1.0;
        }

        return Math.Max(thermal.MinMassFraction, 1.0 - ((1.0 - thermal.MinMassFraction) * flightTimeS / thermal.BurnTimeS));
    }

    /// <summary>Active thruster force in newtons: constant <c>thruster_force_n</c> while t &lt; thruster_burn_s, otherwise zero.</summary>
    public double EvaluateThrusterForceN(double flightTimeS)
    {
        if (!double.IsFinite(flightTimeS) || flightTimeS < 0.0)
        {
            throw new ArgumentOutOfRangeException(nameof(flightTimeS));
        }

        if (FlareThermal is not { } thermal)
        {
            return 0.0;
        }

        return flightTimeS < thermal.ThrusterBurnS ? thermal.ThrusterForceN : 0.0;
    }

    /// <summary>
    /// Evaluates a blind flare primitive for a live thermal flare state. Returns default when
    /// the definition has no <c>flare_thermal</c> model or the envelope has reached zero
    /// (before ignition or at/after burnout).
    /// </summary>
    public RadiantPrimitive EvaluateRadiantPrimitive(in BallisticState state)
    {
        if (FlareThermal is not { } thermal)
        {
            return default;
        }

        if (!double.IsFinite(state.FlightTimeS) || state.FlightTimeS < 0.0 ||
            !double.IsFinite(state.PositionM.X) || !double.IsFinite(state.PositionM.Y) || !double.IsFinite(state.PositionM.Z) ||
            !double.IsFinite(state.VelocityMps.X) || !double.IsFinite(state.VelocityMps.Y) || !double.IsFinite(state.VelocityMps.Z))
        {
            throw new ArgumentOutOfRangeException(nameof(state), "Flare state must be finite with nonnegative flight time.");
        }

        SpectralBandValues values = thermal.EvaluateBandIntensitiesWsr(state.FlightTimeS);
        double total = 0.0;
        for (int i = 0; i < 6; i++)
        {
            total += values[i];
        }

        if (!(total > 0.0))
        {
            return default;
        }

        double areaM2 = EvaluateAreaM2(state.FlightTimeS);
        return new RadiantPrimitive
        {
            PositionM = state.PositionM,
            VelocityMps = state.VelocityMps,
            ProjectedAreaM2 = areaM2,
            RadiusM = Math.Sqrt(areaM2 / Math.PI),
            IsOpaqueSolid = false,
            IntensitiesWsr = values,
        };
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
