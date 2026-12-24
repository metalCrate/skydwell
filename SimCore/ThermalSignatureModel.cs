using System;
using SimCore.Contracts;

namespace SimCore;

public enum ThermalSourceKind : byte
{
    Aircraft = 0,
    RocketMotor = 1,
}

/// <summary>
/// Complete physical descriptor of one thermal source (airframe engine/nozzle/plume/skin/intake
/// or rocket motor plume). This is an input to <see cref="ThermalSignatureModel"/>; it is not
/// visible to seekers. The blind output is <see cref="RadiantPrimitive"/>.
/// </summary>
public readonly record struct ThermalSourceProfile
{
    public ThermalSourceKind Kind { get; init; }
    public Vec3d PositionM { get; init; }
    public Vec3d VelocityMps { get; init; }
    public Quatd BodyToWorld { get; init; }
    public double AmbientTemperatureK { get; init; }
    public double AmbientPressurePa { get; init; }
    public double Mach { get; init; }
    public double ThrottleLin { get; init; }
    public bool AfterburnerOn { get; init; }

    /// <summary>
    /// True when the nozzle and plume are driven by a dual-regime engine's actual post-lag
    /// power fractions instead of the authored <see cref="ThrottleLin"/> and
    /// <see cref="AfterburnerOn"/> values. Runtime only; never persisted. The authored
    /// afterburner flag is ignored on this path.
    /// </summary>
    public bool EnginePowerDriven { get; init; }

    /// <summary>Actual post-lag dry power fraction in [0, 1] when <see cref="EnginePowerDriven"/>.</summary>
    public double EngineDryPowerFrac { get; init; }

    /// <summary>Actual post-lag afterburner power fraction in [0, 1] when <see cref="EnginePowerDriven"/>.</summary>
    public double EngineAbPowerFrac { get; init; }

    /// <summary>
    /// True when an engine-driven airframe has no usable fuel remaining. The nozzle then radiates
    /// as a cold greybody at <see cref="AmbientTemperatureK"/> and the exhaust plume is absent;
    /// Mach skin heating is unchanged. Runtime only; never persisted. Only valid with
    /// <see cref="EnginePowerDriven"/>.
    /// </summary>
    public bool EngineNoFuel { get; init; }

    public double LengthM { get; init; }
    public double FuselageRadiusM { get; init; }

    public double NozzleExitAreaM2 { get; init; }
    public double NozzleEmissivity { get; init; }
    public double NozzleIdleTemperatureK { get; init; }
    public double NozzleMilTemperatureK { get; init; }
    public double NozzleAfterburnerTemperatureK { get; init; }
    public double NozzleCavityHalfAngleRad { get; init; }
    public double NozzleCavityExponent { get; init; }
    public double NozzleVentralMaskStart { get; init; }
    public double NozzleVentralMaskEnd { get; init; }
    public double NozzleVentralMaskStrength { get; init; }

    public double PlumeMwirPlumeMilWsr { get; init; }
    public double PlumeMwirPlumeAfterburnerWsr { get; init; }
    public double PlumeSwirMilWsr { get; init; }
    public double PlumeSwirAfterburnerWsr { get; init; }
    public double PlumeMwirContMilWsr { get; init; }
    public double PlumeMwirContAfterburnerWsr { get; init; }
    public double PlumePressureExponent { get; init; }
    public double PlumeAspectBase { get; init; }
    public double PlumeLengthM { get; init; }
    public double PlumeRadiusM { get; init; }
    public double PlumeOcclusionStrength { get; init; }

    public double SkinPlanformAreaM2 { get; init; }
    public double SkinFrontalAreaM2 { get; init; }
    /// <summary>
    /// Optional beam/side projected skin area (m²). When zero, <see cref="ThermalSignatureModel"/>
    /// preserves the legacy frontal-to-planform blend. When positive, side-aspect projection blends
    /// smoothly from <see cref="SkinFrontalAreaM2"/> (head-on/tail) to <see cref="SkinSideAreaM2"/> (beam).
    /// </summary>
    public double SkinSideAreaM2 { get; init; }
    /// <summary>
    /// Optional number of overlapping fuselage skin primitives (0 = legacy single CG primitive;
    /// valid 0..5). When &gt; 1, primitives span continuously from tail/nozzle to nose while
    /// conserving total projected area and graybody radiant intensity.
    /// </summary>
    public int SkinSegmentCount { get; init; }
    /// <summary>
    /// Optional number of overlapping exhaust plume primitives (0 = legacy single centered disk;
    /// valid 0..8). When &gt; 1, primitives start flush at the nozzle exit plane and taper aft
    /// over <see cref="PlumeLengthM"/> while conserving total band intensities.
    /// </summary>
    public int PlumeSegmentCount { get; init; }
    /// <summary>
    /// Optional tip-to-root radius ratio for multi-segment plumes (0 = default 0.35; valid (0, 1]).
    /// </summary>
    public double PlumeTaperRatio { get; init; }
    /// <summary>
    /// Optional axial intensity falloff exponent for multi-segment plumes (0 = uniform; &gt;= 0).
    /// Higher values concentrate radiance closer to the nozzle exit plane.
    /// </summary>
    public double PlumeFalloffExponent { get; init; }
    /// <summary>
    /// Optional full wingspan (m) for lateral wing thermal primitives visible from top/underside
    /// aspects (0 = disabled). Must be paired with <see cref="WingAreaM2"/>.
    /// </summary>
    public double WingSpanM { get; init; }
    /// <summary>
    /// Optional reference wing planform area (m²) for lateral wing thermal primitives (0 = disabled).
    /// Projected by <c>|dot(bodyUp, los)|</c> and subtracted from fuselage area to conserve total skin radiance.
    /// </summary>
    public double WingAreaM2 { get; init; }
    public double SkinEmissivity { get; init; }
    public double SkinRecoveryFactor { get; init; }

    /// <summary>True when any optional v2 geometry extension field is explicitly populated.</summary>
    public bool HasGeometryExtensions =>
        SkinSideAreaM2 > 0.0 ||
        SkinSegmentCount > 0 ||
        PlumeSegmentCount > 0 ||
        PlumeTaperRatio > 0.0 ||
        PlumeFalloffExponent > 0.0 ||
        WingSpanM > 0.0 ||
        WingAreaM2 > 0.0;

    public double IntakeCompressorAreaM2 { get; init; }
    public double IntakeCompressorTemperatureK { get; init; }
    public double IntakeEmissivity { get; init; }
    public double IntakeHalfAngleRad { get; init; }
    public double IntakeExponent { get; init; }

    public double RocketMotorThrustN { get; init; }
    public double RocketMotorReferenceThrustN { get; init; }
    public double RocketUvcPeakWsr { get; init; }
    public double RocketSwirPeakWsr { get; init; }
    public double RocketMwirPlumePeakWsr { get; init; }
    public double RocketMwirContPeakWsr { get; init; }
    public double RocketLwirPeakWsr { get; init; }
    public double RocketPlumeLengthM { get; init; }
    public double RocketPlumeRadiusM { get; init; }

    /// <summary>
    /// Conventional straight-duct turbojet/fighter baseline: greybody nozzle cavity with a
    /// 88 degree cutoff, selective CO2 plume, aerodynamic skin heating, and a straight-duct
    /// compressor face visible within 25 degrees of the nose.
    /// <para>
    /// Calibrated signature (clean-window intensities at the 5 km template, sea-level ambient):
    /// the turbine/nozzle cavity runs idle 450 K, military 600 K and afterburner 840 K, so the
    /// afterburner nozzle is a mostly MWIR_Cont greybody (SWIR 736.7, MWIR_Cont 1558.4 W/sr with
    /// a 2.12 continuum ratio). The afterburner CO2 plume adds a MWIR-rich exhaust signature:
    /// tail-aspect SWIR 260, MWIR_Cont 1000 and MWIR_Plume 2230 W/sr. Together the afterburner
    /// tail emits SWIR ~997 W/sr (clean window 600-1100) and total MWIR ~4801 W/sr (4000-5500),
    /// split 53.6% MWIR_Cont (nozzle/plume continuum) / 46.4% MWIR_Plume (CO2 gas), with a
    /// source two-colour ratio ~4.8 that stays well above the 2100 K-class MTV flare band. The
    /// 840 K nozzle keeps its own observed MWIR/SWIR ratio above the 1.5 two-colour gate through
    /// 26 km (1.876 at 10 km, 1.664 at 20 km, 1.625 at 22 km, 1.549 at 26 km), so both nozzle and
    /// plume are admitted by a dual-band seeker at 1-20 km with no rejected primitive.
    /// </para>
    /// <para>
    /// The military-power plume is instead SWIR-rich: tail-aspect SWIR 862.7 W/sr (with the 600 K
    /// military nozzle, which the 0.85 test throttle sets to 577.5 K, and the skin this gives the
    /// ~894 W/sr SWIR tail seen by the uncooled Gen 1 reticle out to ~5 km) but only ~10.6 W/sr
    /// MWIR, so the 1.5 two-colour ratio gate rejects
    /// the military plume and the dual-band seeker tracks the hot nozzle cavity (MWIR_Cont
    /// 214.5, SWIR 31.6 W/sr, ratio ~6.8) instead. The straight-duct compressor face is held at
    /// a physically representative 630 K (military compressor delivery temperature) and is the
    /// dominant head-on MWIR emitter (~153 W/sr at 90 degrees aspect), giving the all-aspect
    /// Gen 2 rosette a MIL front acquisition range of ~6.5 km against the ~7.75 km MIL tail and
    /// 22.0 km afterburner tail ranges.
    /// </para>
    /// <para>
    /// Because the military plume now carries most of the tail-aspect SWIR, the fuselage capsule
    /// occlusion strength is 0.999 (up from 0.85): directly head-on the fuselage hides the
    /// plume core almost completely (~0.9 W/sr leaked SWIR, ~0.01 W/sr MWIR), which keeps the
    /// uncooled Gen 1 reticle blind to a 1-2 km head-on fighter (SNR &lt; 0.1, tone never
    /// established) while directly astern and clear beam-quarter views are unaffected (their
    /// occlusion factor is zero).
    /// </para>
    /// <para>
    /// The plume axial-to-beam aspect base is 0.35 (up from 0.20) with every plume band reference
    /// scaled so the tail-aspect products are unchanged: off-axis rear-quarter views (30-40 deg)
    /// raise the military plume only ~2.1x above its tail value instead of ~3.3x. That keeps the
    /// uncooled Gen 1 reticle's single-MTV-flare capture rate at 93/100 in the deterministic
    /// 100-run rear-quarter sweep (>= 90 required) without changing tail or head-on radiometry.
    /// </para>
    /// </summary>
    public static ThermalSourceProfile DefaultAircraft => new()
    {
        Kind = ThermalSourceKind.Aircraft,
        BodyToWorld = FrameRotation.BodyToWorld(0.0, 0.0, 0.0),
        AmbientTemperatureK = 288.15,
        AmbientPressurePa = 101_325.0,
        Mach = 0.8,
        ThrottleLin = 0.8,
        AfterburnerOn = false,
        LengthM = 15.0,
        FuselageRadiusM = 1.5,
        NozzleExitAreaM2 = 0.55,
        NozzleEmissivity = 0.90,
        NozzleIdleTemperatureK = 450.0,
        NozzleMilTemperatureK = 600.0,
        NozzleAfterburnerTemperatureK = 840.0,
        NozzleCavityHalfAngleRad = 1.53588974175501, // 88 degrees
        NozzleCavityExponent = 1.0,
        NozzleVentralMaskStart = 0.20,
        NozzleVentralMaskEnd = 0.55,
        NozzleVentralMaskStrength = 0.0,
        PlumeMwirPlumeMilWsr = 28.6,
        PlumeMwirPlumeAfterburnerWsr = 6371.0,
        PlumeSwirMilWsr = 2777.0,
        PlumeSwirAfterburnerWsr = 743.0,
        PlumeMwirContMilWsr = 5.7,
        PlumeMwirContAfterburnerWsr = 2857.0,
        PlumePressureExponent = 0.32,
        PlumeAspectBase = 0.35,
        PlumeLengthM = 6.0,
        PlumeRadiusM = 1.0,
        PlumeOcclusionStrength = 0.999,
        SkinPlanformAreaM2 = 12.0,
        SkinFrontalAreaM2 = 3.0,
        SkinEmissivity = 0.85,
        SkinRecoveryFactor = 0.88,
        IntakeCompressorAreaM2 = 0.35,
        IntakeCompressorTemperatureK = 630.0,
        IntakeEmissivity = 0.60,
        IntakeHalfAngleRad = 0.4363323129985824, // 25 degrees
        IntakeExponent = 1.0,
    };

    /// <summary>
    /// Low-observable recessed-nozzle / S-duct variant: narrower 60 degree cavity with
    /// stronger ventral masking, cooler and less emissive nozzle (400/520/740 K idle/MIL/AB
    /// against the conventional 450/600/840 K), reduced plume (roughly 0.2-0.4x the
    /// conventional band references and the original 0.20 aspect base, kept below the
    /// conventional plume at every aspect), and no straight-duct compressor face.
    /// </summary>
    public static ThermalSourceProfile RecessedLoAircraft => DefaultAircraft with
    {
        NozzleExitAreaM2 = 0.35,
        NozzleEmissivity = 0.65,
        NozzleIdleTemperatureK = 400.0,
        NozzleMilTemperatureK = 520.0,
        NozzleAfterburnerTemperatureK = 740.0,
        NozzleCavityHalfAngleRad = 1.0471975511965976, // 60 degrees
        NozzleCavityExponent = 1.5,
        NozzleVentralMaskStart = 0.15,
        NozzleVentralMaskEnd = 0.55,
        NozzleVentralMaskStrength = 1.0,
        PlumeMwirPlumeMilWsr = 12.0,
        PlumeMwirPlumeAfterburnerWsr = 1700.0,
        PlumeSwirMilWsr = 970.0,
        PlumeSwirAfterburnerWsr = 160.0,
        PlumeMwirContMilWsr = 2.0,
        PlumeMwirContAfterburnerWsr = 1000.0,
        PlumeAspectBase = 0.20,
        SkinEmissivity = 0.75,
        IntakeCompressorAreaM2 = 0.0,
    };

    /// <summary>Baseline solid/rocket motor plume at a nominal 10 kN reference thrust.</summary>
    public static ThermalSourceProfile DefaultRocketMotor => new()
    {
        Kind = ThermalSourceKind.RocketMotor,
        BodyToWorld = FrameRotation.BodyToWorld(0.0, 0.0, 0.0),
        AmbientTemperatureK = 250.0,
        AmbientPressurePa = 22_632.0,
        Mach = 3.0,
        ThrottleLin = 1.0,
        RocketMotorThrustN = 10_000.0,
        RocketMotorReferenceThrustN = 10_000.0,
        RocketUvcPeakWsr = 25.0,
        RocketSwirPeakWsr = 3000.0,
        RocketMwirPlumePeakWsr = 5000.0,
        RocketMwirContPeakWsr = 1200.0,
        RocketLwirPeakWsr = 500.0,
        RocketPlumeLengthM = 6.0,
        RocketPlumeRadiusM = 1.5,
    };
}

/// <summary>
/// Zero-allocation thermal signature kernel. Evaluates blind <see cref="RadiantPrimitive"/>
/// records from <see cref="ThermalSourceProfile"/> inputs using blackbody band exitance
/// (Widger-Woodall F(lambda*T)), a recessed nozzle cavity cut off along the rotated body
/// aft axis, a pressure- and aspect-scaled selective CO2 plume with fuselage occlusion,
/// aerodynamic recovery-temperature skin heating, a straight-duct compressor face, and a
/// rocket motor plume that is exactly zero at zero thrust.
/// </summary>
public static class ThermalSignatureModel
{
    public const int MaxSkinSegments = 5;
    public const int MaxPlumeSegments = 8;
    public const double DefaultPlumeTaperRatio = 0.35;
    public const int MaxPrimitivesPerSource = 17; // 1 nozzle + 8 plume + 5 skin + 2 wing + 1 intake
    public const double StefanBoltzmannWm2K4 = 5.670374419e-8;
    public const double SecondRadiationConstantUmK = 1.43878e4;
    public const double StandardPressurePa = 101_325.0;
    public const double GammaAir = 1.4;

    private const double UvcLowUm = 0.25;
    private const double UvcHighUm = 0.28;
    private const double NearUvLowUm = 0.30;
    private const double NearUvHighUm = 0.38;
    private const double SwirLowUm = 1.0;
    private const double SwirHighUm = 3.0;
    private const double MwirLowUm = 3.0;
    private const double MwirHighUm = 5.0;
    private const double MwirPlumeLowUm = 4.15;
    private const double MwirPlumeHighUm = 4.55;
    private const double LwirLowUm = 8.0;
    private const double LwirHighUm = 12.0;

    /// <summary>
    /// Evaluates every source into blind primitives, writing in source order and, per
    /// aircraft source, in the fixed component order nozzle, plume, skin, intake. Rocket
    /// motor sources emit at most their plume. Zero-radiance components are omitted. The
    /// destination must hold at least <c>sources.Length * MaxPrimitivesPerSource</c>
    /// entries; the return value is the number written.
    /// </summary>
    public static int EvaluatePrimitives(
        ReadOnlySpan<ThermalSourceProfile> sources,
        Vec3d observerPositionM,
        Span<RadiantPrimitive> destination)
    {
        if (!IsFinite(observerPositionM))
        {
            throw new ArgumentOutOfRangeException(nameof(observerPositionM), "Observer position must be finite.");
        }

        if (destination.Length < sources.Length * MaxPrimitivesPerSource)
        {
            throw new ArgumentException("Destination span is too small for the evaluated sources.", nameof(destination));
        }

        int written = 0;
        for (int i = 0; i < sources.Length; i++)
        {
            ThermalSourceProfile profile = sources[i];
            ValidateProfile(in profile);
            if (profile.Kind == ThermalSourceKind.RocketMotor)
            {
                RadiantPrimitive rocket = EvaluateRocketPrimitive(in profile);
                if (rocket.TotalRadiometricIntensityWsr > 0.0)
                {
                    destination[written++] = rocket;
                }

                continue;
            }

            written = EvaluateAircraftPrimitives(in profile, observerPositionM, destination, written);
        }

        return written;
    }

    /// <summary>Widger-Woodall approximation of the blackbody fraction F(0 -&gt; lambda*T) for x = lambda*T in um*K.</summary>
    public static double WidgerWoodallF(double x)
    {
        if (!double.IsFinite(x) || x <= 0.0)
        {
            throw new ArgumentOutOfRangeException(nameof(x), "lambda*T must be finite and positive.");
        }

        double u = SecondRadiationConstantUmK / x;
        double sum = 0.0;
        double n = 1.0;
        for (int term = 0; term < 3; term++)
        {
            double nu = n * u;
            double nSquared = n * n;
            double polynomial = (((nu + 3.0) * nu) + 6.0) * nu + 6.0;
            sum += Math.Exp(-nu) * polynomial / (nSquared * nSquared);
            n += 1.0;
        }

        double fraction = (15.0 / (Math.Pow(Math.PI, 4.0))) * sum;
        return Math.Clamp(fraction, 0.0, 1.0);
    }

    /// <summary>Fraction of blackbody exitance inside a passive spectral band at temperature T (K). Laser lines return 0.</summary>
    public static double PlanckBandFraction(SpectralBand band, double temperatureK)
    {
        SpectralBands.Validate(band);
        if (!double.IsFinite(temperatureK) || temperatureK <= 0.0)
        {
            throw new ArgumentOutOfRangeException(nameof(temperatureK), "Temperature must be finite and positive.");
        }

        (double lowUm, double highUm) = BandEdgesUm(band);
        if (!(highUm > lowUm))
        {
            return 0.0;
        }

        double fraction = WidgerWoodallF(highUm * temperatureK) - WidgerWoodallF(lowUm * temperatureK);
        return Math.Clamp(fraction, 0.0, 1.0);
    }

    /// <summary>Blackbody spectral band radiance in W/(m^2 sr) integrated over the band.</summary>
    public static double BlackbodyBandRadianceWm2Sr(SpectralBand band, double temperatureK)
    {
        double fraction = PlanckBandFraction(band, temperatureK);
        double t2 = temperatureK * temperatureK;
        double exitance = StefanBoltzmannWm2K4 * t2 * t2;
        return exitance * fraction / Math.PI;
    }

    /// <summary>Greybody band intensity eps * A_proj * M_band(T) / pi in W/sr.</summary>
    public static double GraybodyBandIntensityWsr(double emissivity, double projectedAreaM2, SpectralBand band, double temperatureK)
    {
        if (!double.IsFinite(emissivity) || emissivity < 0.0 || !double.IsFinite(projectedAreaM2) || projectedAreaM2 < 0.0)
        {
            throw new ArgumentOutOfRangeException(nameof(emissivity));
        }

        return emissivity * projectedAreaM2 * BlackbodyBandRadianceWm2Sr(band, temperatureK);
    }

    /// <summary>Stagnation/recovery skin temperature T_inf * (1 + r * (gamma - 1)/2 * M^2) in kelvin.</summary>
    public static double ComputeSkinTemperatureK(double ambientTemperatureK, double mach, double recoveryFactor = 0.88)
    {
        if (!double.IsFinite(ambientTemperatureK) || ambientTemperatureK <= 0.0)
        {
            throw new ArgumentOutOfRangeException(nameof(ambientTemperatureK));
        }

        if (!double.IsFinite(mach) || mach < 0.0)
        {
            throw new ArgumentOutOfRangeException(nameof(mach));
        }

        if (!double.IsFinite(recoveryFactor) || recoveryFactor < 0.0 || recoveryFactor > 1.0)
        {
            throw new ArgumentOutOfRangeException(nameof(recoveryFactor));
        }

        double temperatureK = ambientTemperatureK * (1.0 + (recoveryFactor * (GammaAir - 1.0) * 0.5 * mach * mach));
        return double.IsFinite(temperatureK) ? temperatureK : throw new ArgumentOutOfRangeException(nameof(mach));
    }

    /// <summary>
    /// Recessed nozzle cavity projected area A_cav(theta, phi) = A0 * max(0, (cos theta -
    /// cos theta_max)/(1 - cos theta_max))^p * M_body. Theta is measured from the rotated
    /// body FRD aft axis (-x_body), never from velocity. Ventral masking drives the area
    /// toward zero as the observer moves below the body (+z_body).
    /// </summary>
    public static double EvaluateNozzleCavityAreaM2(in ThermalSourceProfile profile, Vec3d observerPositionM)
    {
        ValidateProfile(in profile);
        AspectGeometry geometry = ResolveAspect(in profile, observerPositionM);
        return NozzleAreaCore(in profile, in geometry);
    }

    /// <summary>Compressor-face projected area: nonzero only inside the straight-duct nose cone (theta_nose &lt; half-angle).</summary>
    public static double EvaluateIntakeAreaM2(in ThermalSourceProfile profile, Vec3d observerPositionM)
    {
        ValidateProfile(in profile);
        AspectGeometry geometry = ResolveAspect(in profile, observerPositionM);
        return IntakeAreaCore(in profile, in geometry);
    }

    /// <summary>Projected skin area at an aspect angle theta measured from the body aft axis.</summary>
    public static double EvaluateSkinProjectedAreaM2(in ThermalSourceProfile profile, double aspectAngleRad)
    {
        ValidateProfile(in profile);
        if (!double.IsFinite(aspectAngleRad) || aspectAngleRad < 0.0 || aspectAngleRad > Math.PI)
        {
            throw new ArgumentOutOfRangeException(nameof(aspectAngleRad));
        }

        double sinTheta = Math.Sin(aspectAngleRad);
        return SkinAreaForSin(in profile, sinTheta);
    }

    /// <summary>
    /// Fraction of plume intensity removed by the fuselage capsule intersecting the line of
    /// sight to the plume centre, in [0, PlumeOcclusionStrength]. Rear/beam views are clear;
    /// near head-on views are partially occluded.
    /// </summary>
    public static double EvaluatePlumeOcclusionFactor(in ThermalSourceProfile profile, Vec3d observerPositionM)
    {
        ValidateProfile(in profile);
        AspectGeometry geometry = ResolveAspect(in profile, observerPositionM);
        return PlumeOcclusionCore(in profile, observerPositionM, in geometry);
    }

    private static int EvaluateAircraftPrimitives(
        in ThermalSourceProfile profile,
        Vec3d observerPositionM,
        Span<RadiantPrimitive> destination,
        int written)
    {
        AspectGeometry geometry = ResolveAspect(in profile, observerPositionM);
        Vec3d forward = geometry.ForwardAxis;
        Vec3d aft = geometry.AftAxis;
        Vec3d tail = new(
            profile.PositionM.X - (forward.X * profile.LengthM * 0.5),
            profile.PositionM.Y - (forward.Y * profile.LengthM * 0.5),
            profile.PositionM.Z - (forward.Z * profile.LengthM * 0.5));
        Vec3d nose = new(
            profile.PositionM.X + (forward.X * profile.LengthM * 0.5),
            profile.PositionM.Y + (forward.Y * profile.LengthM * 0.5),
            profile.PositionM.Z + (forward.Z * profile.LengthM * 0.5));
        double throttle = Math.Clamp(profile.ThrottleLin, 0.0, 1.0);
        bool engineDriven = profile.EnginePowerDriven;
        bool engineNoFuel = engineDriven && profile.EngineNoFuel;
        double dryPowerFrac = engineDriven ? profile.EngineDryPowerFrac : 0.0;
        double abPowerFrac = engineDriven ? profile.EngineAbPowerFrac : 0.0;

        // 1. Recessed nozzle cavity: hard theta cutoff, soft ventral body mask.
        double nozzleArea = NozzleAreaCore(in profile, in geometry);
        double nozzleTemperatureK;
        if (engineDriven && engineNoFuel)
        {
            // No combustion: the nozzle settles to ambient temperature instead of the calibrated
            // idle/MIL/AB temperatures. Skin heating below is unaffected and still uses Mach.
            nozzleTemperatureK = profile.AmbientTemperatureK;
        }
        else if (engineDriven)
        {
            // Endpoint-anchored blend of the template's calibrated idle/military/afterburner temperatures.
            nozzleTemperatureK = profile.NozzleIdleTemperatureK
                + (dryPowerFrac * (profile.NozzleMilTemperatureK - profile.NozzleIdleTemperatureK))
                + (abPowerFrac * (profile.NozzleAfterburnerTemperatureK - profile.NozzleMilTemperatureK));
        }
        else
        {
            nozzleTemperatureK = profile.AfterburnerOn
                ? profile.NozzleAfterburnerTemperatureK
                : profile.NozzleIdleTemperatureK + ((profile.NozzleMilTemperatureK - profile.NozzleIdleTemperatureK) * throttle);
        }

        if (nozzleArea > 0.0 && profile.NozzleEmissivity > 0.0 && nozzleTemperatureK > 0.0)
        {
            SpectralBandValues values = default;
            values[(int)SpectralBand.Swir] = GraybodyBandIntensityWsr(profile.NozzleEmissivity, nozzleArea, SpectralBand.Swir, nozzleTemperatureK);
            values[(int)SpectralBand.MwirCont] = GraybodyBandIntensityWsr(profile.NozzleEmissivity, nozzleArea, SpectralBand.MwirCont, nozzleTemperatureK);
            values[(int)SpectralBand.Lwir] = GraybodyBandIntensityWsr(profile.NozzleEmissivity, nozzleArea, SpectralBand.Lwir, nozzleTemperatureK);
            if (BandSum(in values, 0, 6) > 0.0)
            {
                destination[written++] = new RadiantPrimitive
                {
                    PositionM = tail,
                    VelocityMps = profile.VelocityMps,
                    ProjectedAreaM2 = nozzleArea,
                    RadiusM = Math.Sqrt(profile.NozzleExitAreaM2 / Math.PI),
                    IsOpaqueSolid = true,
                    IntensitiesWsr = values,
                };
            }
        }

        // 2. Exhaust plume: selective CO2 + soot continuum, pressure/aspect scaled and fuselage occluded.
        double occlusion = PlumeOcclusionCore(in profile, observerPositionM, in geometry);
        double pressureScale = Math.Pow(Math.Clamp(profile.AmbientPressurePa / StandardPressurePa, 0.0, 100.0), profile.PlumePressureExponent);
        double aspectScale = profile.PlumeAspectBase + ((1.0 - profile.PlumeAspectBase) * geometry.SinTheta);
        SpectralBandValues plumeValues = default;
        if (engineDriven)
        {
            // No fuel means no exhaust plume, whatever the post-lag fractions or throttle command
            // still say; plumeValues stays zero so no plume primitive is emitted.
            if (!engineNoFuel)
            {
                // Nested endpoint-anchored blend: a military reference that keeps the 25% idle floor and
                // rises with the dry fraction, then an afterburner reference weighted by the actual AB
                // fraction. Pressure, aspect and occlusion stay a separate common scale. Every reference
                // is nonnegative and every weight lies in [0, 1], so each band stays nonnegative even when
                // the afterburner reference is below the military one (SWIR).
                double plumeScale = pressureScale * aspectScale * (1.0 - occlusion);
                if (plumeScale > 0.0)
                {
                    double milWeight = (1.0 - abPowerFrac) * (0.25 + (0.75 * dryPowerFrac));
                    plumeValues[(int)SpectralBand.Swir] = ((milWeight * profile.PlumeSwirMilWsr) + (abPowerFrac * profile.PlumeSwirAfterburnerWsr)) * plumeScale;
                    plumeValues[(int)SpectralBand.MwirCont] = ((milWeight * profile.PlumeMwirContMilWsr) + (abPowerFrac * profile.PlumeMwirContAfterburnerWsr)) * plumeScale;
                    plumeValues[(int)SpectralBand.MwirPlume] = ((milWeight * profile.PlumeMwirPlumeMilWsr) + (abPowerFrac * profile.PlumeMwirPlumeAfterburnerWsr)) * plumeScale;
                }
            }
        }
        else
        {
            double throttleScale = profile.AfterburnerOn ? 1.0 : 0.25 + (0.75 * throttle);
            double plumeScale = pressureScale * aspectScale * throttleScale * (1.0 - occlusion);
            if (plumeScale > 0.0)
            {
                plumeValues[(int)SpectralBand.Swir] = (profile.AfterburnerOn ? profile.PlumeSwirAfterburnerWsr : profile.PlumeSwirMilWsr) * plumeScale;
                plumeValues[(int)SpectralBand.MwirCont] = (profile.AfterburnerOn ? profile.PlumeMwirContAfterburnerWsr : profile.PlumeMwirContMilWsr) * plumeScale;
                plumeValues[(int)SpectralBand.MwirPlume] = (profile.AfterburnerOn ? profile.PlumeMwirPlumeAfterburnerWsr : profile.PlumeMwirPlumeMilWsr) * plumeScale;
            }
        }

        if (BandSum(in plumeValues, 0, 6) > 0.0)
        {
            int plumeSegments = profile.PlumeSegmentCount > 0 ? profile.PlumeSegmentCount : 1;
            double totalPlumeArea = Math.PI * profile.PlumeRadiusM * profile.PlumeRadiusM * (0.25 + (0.75 * geometry.SinTheta));
            if (plumeSegments == 1 || profile.PlumeLengthM <= 0.0)
            {
                double halfLength = profile.PlumeLengthM * 0.5;
                destination[written++] = new RadiantPrimitive
                {
                    PositionM = new Vec3d(
                        tail.X + (aft.X * halfLength),
                        tail.Y + (aft.Y * halfLength),
                        tail.Z + (aft.Z * halfLength)),
                    VelocityMps = profile.VelocityMps,
                    ProjectedAreaM2 = totalPlumeArea,
                    RadiusM = profile.PlumeRadiusM,
                    IsOpaqueSolid = false,
                    IntensitiesWsr = plumeValues,
                };
            }
            else
            {
                double taperRatio = profile.PlumeTaperRatio > 0.0 ? profile.PlumeTaperRatio : DefaultPlumeTaperRatio;
                double falloff = profile.PlumeFalloffExponent;
                double nozzleRadius = profile.NozzleExitAreaM2 > 0.0 ? Math.Sqrt(profile.NozzleExitAreaM2 / Math.PI) : 0.0;
                double rootRadius = Math.Max(nozzleRadius, profile.PlumeRadiusM);
                double tipRadius = Math.Min(rootRadius, Math.Max(0.05, rootRadius * taperRatio));
                double spanM = profile.PlumeLengthM;
                double plumeSpacingM = spanM / (plumeSegments - 1);
                Span<double> weights = stackalloc double[MaxPlumeSegments];
                double weightSum = 0.0;
                for (int s = 0; s < plumeSegments; s++)
                {
                    double frac = (double)s / (plumeSegments - 1);
                    double w = falloff > 0.0 ? Math.Pow(Math.Max(1.0 - (0.85 * frac), 1e-6), falloff) : 1.0;
                    weights[s] = w;
                    weightSum += w;
                }

                double invWeightSum = weightSum > 0.0 ? 1.0 / weightSum : 1.0 / plumeSegments;
                double segAreaSum = 0.0;
                Span<double> segRadii = stackalloc double[MaxPlumeSegments];
                for (int s = 0; s < plumeSegments; s++)
                {
                    double frac = (double)s / (plumeSegments - 1);
                    double r = rootRadius + ((tipRadius - rootRadius) * frac);
                    segRadii[s] = r;
                    segAreaSum += r * r;
                }

                double invSegAreaSum = segAreaSum > 0.0 ? 1.0 / segAreaSum : 1.0 / plumeSegments;
                for (int s = 0; s < plumeSegments; s++)
                {
                    double frac = (double)s / (plumeSegments - 1);
                    // Segment 0 starts flush at the nozzle exit plane (tail) with zero dark gap.
                    double axialOffsetM = frac * spanM;
                    double w = weights[s] * invWeightSum;
                    double segArea = totalPlumeArea * (segRadii[s] * segRadii[s]) * invSegAreaSum;
                    SpectralBandValues segValues = default;
                    segValues[(int)SpectralBand.Swir] = plumeValues[(int)SpectralBand.Swir] * w;
                    segValues[(int)SpectralBand.MwirCont] = plumeValues[(int)SpectralBand.MwirCont] * w;
                    segValues[(int)SpectralBand.MwirPlume] = plumeValues[(int)SpectralBand.MwirPlume] * w;
                    destination[written++] = new RadiantPrimitive
                    {
                        PositionM = new Vec3d(
                            tail.X + (aft.X * axialOffsetM),
                            tail.Y + (aft.Y * axialOffsetM),
                            tail.Z + (aft.Z * axialOffsetM)),
                        VelocityMps = profile.VelocityMps,
                        ProjectedAreaM2 = segArea,
                        RadiusM = segRadii[s],
                        // Guarantee rasterizer sees continuous tapered overlap without breaking single-segment legacy plumes.
                        GeometricRadiusM = Math.Max(segRadii[s], plumeSpacingM * 0.55),
                        IsOpaqueSolid = false,
                        IntensitiesWsr = segValues,
                    };
                }
            }
        }

        // 3. Aerodynamic skin heating: recovery temperature over the aspect-projected planform/side area.
        double skinArea = SkinAreaForSin(in profile, geometry.SinTheta);
        if (skinArea > 0.0 && profile.SkinEmissivity > 0.0)
        {
            double skinTemperatureK = ComputeSkinTemperatureK(profile.AmbientTemperatureK, profile.Mach, profile.SkinRecoveryFactor);
            SpectralBandValues values = default;
            values[(int)SpectralBand.Swir] = GraybodyBandIntensityWsr(profile.SkinEmissivity, skinArea, SpectralBand.Swir, skinTemperatureK);
            values[(int)SpectralBand.MwirCont] = GraybodyBandIntensityWsr(profile.SkinEmissivity, skinArea, SpectralBand.MwirCont, skinTemperatureK);
            values[(int)SpectralBand.Lwir] = GraybodyBandIntensityWsr(profile.SkinEmissivity, skinArea, SpectralBand.Lwir, skinTemperatureK);
            if (BandSum(in values, 0, 6) > 0.0)
            {
                int skinSegments = profile.SkinSegmentCount > 0 ? profile.SkinSegmentCount : 1;
                if (skinSegments == 1 || profile.LengthM <= 0.0)
                {
                    destination[written++] = new RadiantPrimitive
                    {
                        PositionM = profile.PositionM,
                        VelocityMps = profile.VelocityMps,
                        ProjectedAreaM2 = skinArea,
                        RadiusM = Math.Sqrt(skinArea / Math.PI),
                        IsOpaqueSolid = true,
                        IntensitiesWsr = values,
                    };
                }
                else
                {
                    // Optional lateral wing primitives visible from top/underside aspects.
                    // Wing area is projected by |dot(bodyUp, los)| and subtracted from the fuselage
                    // budget so total skin projected area and graybody intensity stay conserved.
                    bool emitWings = false;
                    double eachWingArea = 0.0;
                    double fuselageTotalArea = skinArea;
                    double fuselageShare = 1.0;
                    double eachWingShare = 0.0;
                    Vec3d bodyRight = default;
                    if (profile.WingSpanM > 0.0 && profile.WingAreaM2 > 0.0)
                    {
                        Vec3d bodyUp = FrameRotation.Rotate(profile.BodyToWorld, new Vec3d(0.0, 0.0, 1.0));
                        Vec3d toObs = Sub(observerPositionM, profile.PositionM);
                        double obsDist = Math.Sqrt(Dot(toObs, toObs));
                        double cosTopDown = obsDist > 1e-9 ? Math.Abs(Dot(bodyUp, toObs)) / obsDist : 0.0;
                        double visibleWingArea = profile.WingAreaM2 * cosTopDown;
                        if (visibleWingArea > 1e-6)
                        {
                            // Cap wing share so the fuselage spine always retains a continuous core.
                            eachWingShare = Math.Min((visibleWingArea * 0.5) / skinArea, 0.35);
                            eachWingArea = skinArea * eachWingShare;
                            fuselageShare = 1.0 - (2.0 * eachWingShare);
                            fuselageTotalArea = skinArea * fuselageShare;
                            bodyRight = FrameRotation.Rotate(profile.BodyToWorld, new Vec3d(0.0, 1.0, 0.0));
                            emitWings = true;
                        }
                    }

                    // Distribute overlapping fuselage segments continuously from tail/nozzle to nose,
                    // conserving total projected area and graybody radiant intensity identically.
                    double segArea = fuselageTotalArea / skinSegments;
                    double areaRadius = Math.Sqrt(segArea / Math.PI);
                    double invCount = fuselageShare / skinSegments;
                    SpectralBandValues segValues = default;
                    segValues[(int)SpectralBand.Swir] = values[(int)SpectralBand.Swir] * invCount;
                    segValues[(int)SpectralBand.MwirCont] = values[(int)SpectralBand.MwirCont] * invCount;
                    segValues[(int)SpectralBand.Lwir] = values[(int)SpectralBand.Lwir] * invCount;
                    double insetM = Math.Min(areaRadius * 0.5, profile.LengthM * 0.15);
                    double spanM = Math.Max(0.0, profile.LengthM - (2.0 * insetM));
                    double spacingM = spanM / (skinSegments - 1);
                    // Ensure adjacent segments geometrically overlap even at slim head-on/side areas
                    // while keeping ProjectedAreaM2 and graybody intensity strictly conserved.
                    double segRadius = Math.Max(areaRadius, spacingM * 0.55);
                    for (int s = 0; s < skinSegments; s++)
                    {
                        double frac = (double)s / (skinSegments - 1);
                        double distFromTailM = insetM + (frac * spanM);
                        destination[written++] = new RadiantPrimitive
                        {
                            PositionM = new Vec3d(
                                tail.X + (forward.X * distFromTailM),
                                tail.Y + (forward.Y * distFromTailM),
                                tail.Z + (forward.Z * distFromTailM)),
                            VelocityMps = profile.VelocityMps,
                            ProjectedAreaM2 = segArea,
                            RadiusM = segRadius,
                            GeometricRadiusM = segRadius,
                            IsOpaqueSolid = true,
                            IntensitiesWsr = segValues,
                        };
                    }

                    if (emitWings)
                    {
                        double wingHalfOffsetM = profile.WingSpanM * 0.25;
                        double wingGeomRadiusM = Math.Max(Math.Sqrt(eachWingArea / Math.PI), profile.WingSpanM * 0.22);
                        // Slight aft offset puts wings near F-16 mid-aft fuselage rather than ahead of CG.
                        Vec3d wingRoot = new(
                            profile.PositionM.X + (aft.X * (profile.LengthM * 0.08)),
                            profile.PositionM.Y + (aft.Y * (profile.LengthM * 0.08)),
                            profile.PositionM.Z + (aft.Z * (profile.LengthM * 0.08)));
                        SpectralBandValues wingValues = default;
                        wingValues[(int)SpectralBand.Swir] = values[(int)SpectralBand.Swir] * eachWingShare;
                        wingValues[(int)SpectralBand.MwirCont] = values[(int)SpectralBand.MwirCont] * eachWingShare;
                        wingValues[(int)SpectralBand.Lwir] = values[(int)SpectralBand.Lwir] * eachWingShare;
                        for (int side = -1; side <= 1; side += 2)
                        {
                            destination[written++] = new RadiantPrimitive
                            {
                                PositionM = new Vec3d(
                                    wingRoot.X + (side * bodyRight.X * wingHalfOffsetM),
                                    wingRoot.Y + (side * bodyRight.Y * wingHalfOffsetM),
                                    wingRoot.Z + (side * bodyRight.Z * wingHalfOffsetM)),
                                VelocityMps = profile.VelocityMps,
                                ProjectedAreaM2 = eachWingArea,
                                RadiusM = wingGeomRadiusM,
                                GeometricRadiusM = wingGeomRadiusM,
                                IsOpaqueSolid = true,
                                IntensitiesWsr = wingValues,
                            };
                        }
                    }
                }
            }
        }

        // 4. Straight-duct front intake compressor face (zero for S-duct/LO profiles).
        double intakeArea = IntakeAreaCore(in profile, in geometry);
        if (intakeArea > 0.0 && profile.IntakeEmissivity > 0.0 && profile.IntakeCompressorTemperatureK > 0.0)
        {
            SpectralBandValues values = default;
            values[(int)SpectralBand.MwirCont] = GraybodyBandIntensityWsr(profile.IntakeEmissivity, intakeArea, SpectralBand.MwirCont, profile.IntakeCompressorTemperatureK);
            values[(int)SpectralBand.Lwir] = GraybodyBandIntensityWsr(profile.IntakeEmissivity, intakeArea, SpectralBand.Lwir, profile.IntakeCompressorTemperatureK);
            if (BandSum(in values, 0, 6) > 0.0)
            {
                destination[written++] = new RadiantPrimitive
                {
                    PositionM = nose,
                    VelocityMps = profile.VelocityMps,
                    ProjectedAreaM2 = intakeArea,
                    RadiusM = Math.Sqrt(profile.IntakeCompressorAreaM2 / Math.PI),
                    IsOpaqueSolid = true,
                    IntensitiesWsr = values,
                };
            }
        }

        return written;
    }

    private static RadiantPrimitive EvaluateRocketPrimitive(in ThermalSourceProfile profile)
    {
        if (profile.RocketMotorThrustN <= 0.0)
        {
            // Post-burnout aerodynamic stagnation skin heating for coasting supersonic missiles
            // (zero UV-C emission; ~14-37 W/sr MWIR at Mach 2.5-4.0 depending on airframe scale).
            // Requires authored body geometry so legacy plume-only profiles stay zero at burnout.
            bool hasBodyGeometry = profile.SkinPlanformAreaM2 > 0.0 ||
                (profile.LengthM > 0.0 && profile.FuselageRadiusM > 0.0);
            if (!hasBodyGeometry || profile.Mach <= 0.5)
            {
                return default;
            }

            // Recovery factor falls with Mach (shock-layer / radiative cooling at high Mach),
            // keeping coasting-missile MWIR skin heating ~14-37 W/sr across Mach 2.5-4.0.
            double recovery = profile.SkinRecoveryFactor > 0.0
                ? profile.SkinRecoveryFactor
                : Math.Clamp(0.80 - (0.22 * (profile.Mach - 2.5)), 0.35, 0.80);
            double emissivity = profile.SkinEmissivity > 0.0 ? profile.SkinEmissivity : 0.85;
            double skinTempK = ComputeSkinTemperatureK(profile.AmbientTemperatureK, profile.Mach, recovery);
            double effectiveArea = profile.SkinPlanformAreaM2 > 0.0
                ? Math.Min(0.07, profile.SkinPlanformAreaM2 * 0.25)
                : Math.Clamp(profile.LengthM * profile.FuselageRadiusM * 0.20, 0.02, 0.07);
            if (!(effectiveArea > 0.0) || !(skinTempK > 0.0))
            {
                return default;
            }

            SpectralBandValues skinValues = default;
            skinValues[(int)SpectralBand.Uvc] = 0.0;
            skinValues[(int)SpectralBand.NearUv] = 0.0;
            skinValues[(int)SpectralBand.Swir] = GraybodyBandIntensityWsr(emissivity, effectiveArea, SpectralBand.Swir, skinTempK);
            skinValues[(int)SpectralBand.MwirCont] = GraybodyBandIntensityWsr(emissivity, effectiveArea, SpectralBand.MwirCont, skinTempK);
            skinValues[(int)SpectralBand.MwirPlume] = 0.0;
            skinValues[(int)SpectralBand.Lwir] = GraybodyBandIntensityWsr(emissivity, effectiveArea, SpectralBand.Lwir, skinTempK);
            if (BandSum(in skinValues, 0, 6) <= 0.0)
            {
                return default;
            }

            return new RadiantPrimitive
            {
                PositionM = profile.PositionM,
                VelocityMps = profile.VelocityMps,
                ProjectedAreaM2 = effectiveArea,
                RadiusM = Math.Max(0.08, profile.FuselageRadiusM),
                IsOpaqueSolid = true,
                IntensitiesWsr = skinValues,
            };
        }

        double thrustRatio = Math.Clamp(profile.RocketMotorThrustN / profile.RocketMotorReferenceThrustN, 0.0, 1.0);
        if (thrustRatio <= 0.0)
        {
            return default;
        }

        SpectralBandValues values = default;
        values[(int)SpectralBand.Uvc] = profile.RocketUvcPeakWsr * thrustRatio;
        values[(int)SpectralBand.Swir] = profile.RocketSwirPeakWsr * thrustRatio;
        values[(int)SpectralBand.MwirCont] = profile.RocketMwirContPeakWsr * thrustRatio;
        values[(int)SpectralBand.MwirPlume] = profile.RocketMwirPlumePeakWsr * thrustRatio;
        values[(int)SpectralBand.Lwir] = profile.RocketLwirPeakWsr * thrustRatio;
        if (BandSum(in values, 0, 6) <= 0.0)
        {
            return default;
        }

        Vec3d forward = FrameRotation.Rotate(profile.BodyToWorld, new Vec3d(1.0, 0.0, 0.0));
        Vec3d aft = new(-forward.X, -forward.Y, -forward.Z);
        double halfLength = profile.RocketPlumeLengthM * 0.5;
        return new RadiantPrimitive
        {
            PositionM = new Vec3d(
                profile.PositionM.X + (aft.X * halfLength),
                profile.PositionM.Y + (aft.Y * halfLength),
                profile.PositionM.Z + (aft.Z * halfLength)),
            VelocityMps = profile.VelocityMps,
            ProjectedAreaM2 = Math.PI * profile.RocketPlumeRadiusM * profile.RocketPlumeRadiusM,
            RadiusM = profile.RocketPlumeRadiusM,
            IsOpaqueSolid = false,
            IntensitiesWsr = values,
        };
    }

    private static double NozzleAreaCore(in ThermalSourceProfile profile, in AspectGeometry geometry)
    {
        if (profile.NozzleExitAreaM2 <= 0.0)
        {
            return 0.0;
        }

        double cosMax = Math.Cos(profile.NozzleCavityHalfAngleRad);
        double denominator = 1.0 - cosMax;
        double ratio = denominator > 0.0 ? (geometry.CosTheta - cosMax) / denominator : 0.0;
        if (!(ratio > 0.0))
        {
            return 0.0;
        }

        double shape = Math.Pow(Math.Min(ratio, 1.0), profile.NozzleCavityExponent);
        return profile.NozzleExitAreaM2 * shape * VentralMask(profile, geometry.BodyDownComponent);
    }

    private static double VentralMask(in ThermalSourceProfile profile, double bodyDownComponent)
    {
        double strength = profile.NozzleVentralMaskStrength;
        if (!(strength > 0.0))
        {
            return 1.0;
        }

        double start = profile.NozzleVentralMaskStart;
        double end = profile.NozzleVentralMaskEnd;
        if (!(end > start))
        {
            return bodyDownComponent >= end ? 1.0 - strength : 1.0;
        }

        double t = Math.Clamp((bodyDownComponent - start) / (end - start), 0.0, 1.0);
        double smooth = t * t * (3.0 - (2.0 * t));
        return 1.0 - (strength * smooth);
    }

    private static double IntakeAreaCore(in ThermalSourceProfile profile, in AspectGeometry geometry)
    {
        if (profile.IntakeCompressorAreaM2 <= 0.0)
        {
            return 0.0;
        }

        double thetaNose = Math.PI - geometry.Theta;
        if (thetaNose >= profile.IntakeHalfAngleRad)
        {
            return 0.0;
        }

        double cosNose = Math.Cos(thetaNose);
        double cosMax = Math.Cos(profile.IntakeHalfAngleRad);
        double denominator = 1.0 - cosMax;
        double ratio = denominator > 0.0 ? (cosNose - cosMax) / denominator : 0.0;
        if (!(ratio > 0.0))
        {
            return 0.0;
        }

        return profile.IntakeCompressorAreaM2 * Math.Pow(Math.Min(ratio, 1.0), profile.IntakeExponent);
    }

    private static double SkinAreaForSin(in ThermalSourceProfile profile, double sinTheta)
    {
        double beamArea = profile.SkinSideAreaM2 > 0.0 ? profile.SkinSideAreaM2 : profile.SkinPlanformAreaM2;
        double area = profile.SkinFrontalAreaM2 + ((beamArea - profile.SkinFrontalAreaM2) * sinTheta);
        return Math.Max(0.0, area);
    }

    private static double PlumeOcclusionCore(in ThermalSourceProfile profile, Vec3d observerPositionM, in AspectGeometry geometry)
    {
        double strength = profile.PlumeOcclusionStrength;
        if (strength <= 0.0 || profile.PlumeLengthM <= 0.0 || profile.LengthM <= 0.0 || profile.FuselageRadiusM <= 0.0)
        {
            return 0.0;
        }

        Vec3d forward = geometry.ForwardAxis;
        Vec3d aft = geometry.AftAxis;
        double halfLength = profile.LengthM * 0.5;
        Vec3d tail = new(
            profile.PositionM.X - (forward.X * halfLength),
            profile.PositionM.Y - (forward.Y * halfLength),
            profile.PositionM.Z - (forward.Z * halfLength));
        Vec3d nose = new(
            profile.PositionM.X + (forward.X * halfLength),
            profile.PositionM.Y + (forward.Y * halfLength),
            profile.PositionM.Z + (forward.Z * halfLength));
        double gap = profile.PlumeLengthM * 0.5;
        Vec3d plumeCenter = new(
            tail.X - (forward.X * gap),
            tail.Y - (forward.Y * gap),
            tail.Z - (forward.Z * gap));
        double distance = SegmentSegmentDistance(tail, nose, plumeCenter, observerPositionM);
        if (!(distance < profile.FuselageRadiusM))
        {
            return 0.0;
        }

        double occlusion = strength * (1.0 - (distance / profile.FuselageRadiusM));
        return Math.Clamp(occlusion, 0.0, strength);
    }

    private static AspectGeometry ResolveAspect(in ThermalSourceProfile profile, Vec3d observerPositionM)
    {
        if (!IsFinite(observerPositionM))
        {
            throw new ArgumentOutOfRangeException(nameof(observerPositionM), "Observer position must be finite.");
        }

        double dx = observerPositionM.X - profile.PositionM.X;
        double dy = observerPositionM.Y - profile.PositionM.Y;
        double dz = observerPositionM.Z - profile.PositionM.Z;
        double distance = Math.Sqrt((dx * dx) + (dy * dy) + (dz * dz));
        if (!double.IsFinite(distance) || distance <= 0.0)
        {
            throw new ArgumentOutOfRangeException(nameof(observerPositionM), "Observer must be separated from the source.");
        }

        Vec3d observerDirection = new(dx / distance, dy / distance, dz / distance);
        Vec3d forward = FrameRotation.Rotate(profile.BodyToWorld, new Vec3d(1.0, 0.0, 0.0));
        Vec3d aft = new(-forward.X, -forward.Y, -forward.Z);
        double cosTheta = Math.Clamp((aft.X * observerDirection.X) + (aft.Y * observerDirection.Y) + (aft.Z * observerDirection.Z), -1.0, 1.0);
        double theta = Math.Acos(cosTheta);
        double sinTheta = Math.Sqrt(Math.Max(0.0, 1.0 - (cosTheta * cosTheta)));
        Vec3d bodyDirection = FrameRotation.Rotate(FrameRotation.Inverse(profile.BodyToWorld), observerDirection);
        return new AspectGeometry(forward, aft, cosTheta, sinTheta, theta, bodyDirection.Z);
    }

    private static double SegmentSegmentDistance(Vec3d p1, Vec3d q1, Vec3d p2, Vec3d q2)
    {
        const double Epsilon = 1e-12;
        Vec3d d1 = Sub(q1, p1);
        Vec3d d2 = Sub(q2, p2);
        Vec3d r = Sub(p1, p2);
        double a = Dot(d1, d1);
        double e = Dot(d2, d2);
        double f = Dot(d2, r);
        double s;
        double t;
        if (a <= Epsilon && e <= Epsilon)
        {
            return Math.Sqrt(Dot(r, r));
        }

        if (a <= Epsilon)
        {
            s = 0.0;
            t = Math.Clamp(f / e, 0.0, 1.0);
        }
        else
        {
            double c = Dot(d1, r);
            if (e <= Epsilon)
            {
                t = 0.0;
                s = Math.Clamp(-c / a, 0.0, 1.0);
            }
            else
            {
                double b = Dot(d1, d2);
                double denominator = (a * e) - (b * b);
                s = denominator > Epsilon ? Math.Clamp(((b * f) - (c * e)) / denominator, 0.0, 1.0) : 0.0;
                t = (b * s) + f;
                if (t < 0.0)
                {
                    t = 0.0;
                    s = Math.Clamp(-c / a, 0.0, 1.0);
                }
                else if (t > e)
                {
                    t = 1.0;
                    s = Math.Clamp((b - c) / a, 0.0, 1.0);
                }
                else
                {
                    t /= e;
                }
            }
        }

        Vec3d closest1 = new(p1.X + (d1.X * s), p1.Y + (d1.Y * s), p1.Z + (d1.Z * s));
        Vec3d closest2 = new(p2.X + (d2.X * t), p2.Y + (d2.Y * t), p2.Z + (d2.Z * t));
        Vec3d delta = Sub(closest1, closest2);
        return Math.Sqrt(Dot(delta, delta));
    }

    /// <summary>Validates every finite/nonnegative/unit-interval invariant of a thermal source profile.</summary>
    public static void ValidateProfile(in ThermalSourceProfile p)
    {
        if (!Enum.IsDefined(p.Kind))
        {
            throw new ArgumentOutOfRangeException(nameof(p), "Unknown thermal source kind.");
        }

        if (!IsFinite(p.PositionM) || !IsFinite(p.VelocityMps))
        {
            throw new ArgumentOutOfRangeException(nameof(p), "Thermal source position and velocity must be finite.");
        }

        double qNormSquared = (p.BodyToWorld.X * p.BodyToWorld.X) + (p.BodyToWorld.Y * p.BodyToWorld.Y) +
            (p.BodyToWorld.Z * p.BodyToWorld.Z) + (p.BodyToWorld.W * p.BodyToWorld.W);
        if (!double.IsFinite(qNormSquared) || Math.Abs(qNormSquared - 1.0) > 1e-6)
        {
            throw new ArgumentOutOfRangeException(nameof(p), "Thermal source attitude must be a finite unit quaternion.");
        }

        if (!double.IsFinite(p.AmbientTemperatureK) || p.AmbientTemperatureK <= 0.0 || !double.IsFinite(p.AmbientPressurePa) || p.AmbientPressurePa <= 0.0)
        {
            throw new ArgumentOutOfRangeException(nameof(p), "Ambient temperature and pressure must be finite and positive.");
        }

        if (!double.IsFinite(p.Mach) || p.Mach < 0.0 || !double.IsFinite(p.ThrottleLin))
        {
            throw new ArgumentOutOfRangeException(nameof(p), "Mach must be finite and nonnegative and throttle finite.");
        }

        if (p.EngineNoFuel && !p.EnginePowerDriven)
        {
            throw new ArgumentOutOfRangeException(nameof(p), "Engine fuel exhaustion is only valid when engine power drives the profile.");
        }

        if (p.Kind == ThermalSourceKind.RocketMotor)
        {
            if (!double.IsFinite(p.RocketMotorThrustN) || p.RocketMotorThrustN < 0.0 ||
                !double.IsFinite(p.RocketMotorReferenceThrustN) || p.RocketMotorReferenceThrustN <= 0.0 ||
                !double.IsFinite(p.RocketPlumeLengthM) || p.RocketPlumeLengthM < 0.0 ||
                !double.IsFinite(p.RocketPlumeRadiusM) || p.RocketPlumeRadiusM < 0.0 ||
                !NonNegative(p.RocketUvcPeakWsr) || !NonNegative(p.RocketSwirPeakWsr) ||
                !NonNegative(p.RocketMwirPlumePeakWsr) || !NonNegative(p.RocketMwirContPeakWsr) ||
                !NonNegative(p.RocketLwirPeakWsr))
            {
                throw new ArgumentOutOfRangeException(nameof(p), "Rocket motor thrust, reference thrust, geometry and peak intensities must be valid.");
            }

            return;
        }

        if (p.EnginePowerDriven && (!InUnitInterval(p.EngineDryPowerFrac) || !InUnitInterval(p.EngineAbPowerFrac)))
        {
            throw new ArgumentOutOfRangeException(nameof(p), "Engine-driven dry and afterburner power fractions must be finite and within [0, 1].");
        }

        bool invalid =
            !double.IsFinite(p.LengthM) || p.LengthM < 0.0 || !double.IsFinite(p.FuselageRadiusM) || p.FuselageRadiusM < 0.0 ||
            !NonNegative(p.NozzleExitAreaM2) || !InUnitInterval(p.NozzleEmissivity) ||
            !double.IsFinite(p.NozzleIdleTemperatureK) || p.NozzleIdleTemperatureK < 0.0 ||
            !double.IsFinite(p.NozzleMilTemperatureK) || p.NozzleMilTemperatureK < 0.0 ||
            !double.IsFinite(p.NozzleAfterburnerTemperatureK) || p.NozzleAfterburnerTemperatureK < 0.0 ||
            p.NozzleIdleTemperatureK > p.NozzleMilTemperatureK ||
            p.NozzleMilTemperatureK > p.NozzleAfterburnerTemperatureK ||
            !double.IsFinite(p.NozzleCavityHalfAngleRad) || p.NozzleCavityHalfAngleRad <= 0.0 || p.NozzleCavityHalfAngleRad > Math.PI ||
            !double.IsFinite(p.NozzleCavityExponent) || p.NozzleCavityExponent <= 0.0 ||
            !double.IsFinite(p.NozzleVentralMaskStart) || !double.IsFinite(p.NozzleVentralMaskEnd) ||
            !double.IsFinite(p.NozzleVentralMaskStrength) || p.NozzleVentralMaskStrength < 0.0 || p.NozzleVentralMaskStrength > 1.0 ||
            !NonNegative(p.PlumeMwirPlumeMilWsr) || !NonNegative(p.PlumeMwirPlumeAfterburnerWsr) ||
            !NonNegative(p.PlumeSwirMilWsr) || !NonNegative(p.PlumeSwirAfterburnerWsr) ||
            !NonNegative(p.PlumeMwirContMilWsr) || !NonNegative(p.PlumeMwirContAfterburnerWsr) ||
            !double.IsFinite(p.PlumePressureExponent) || p.PlumePressureExponent < 0.0 ||
            !double.IsFinite(p.PlumeAspectBase) || p.PlumeAspectBase < 0.0 || p.PlumeAspectBase > 1.0 ||
            !double.IsFinite(p.PlumeLengthM) || p.PlumeLengthM < 0.0 || !double.IsFinite(p.PlumeRadiusM) || p.PlumeRadiusM < 0.0 ||
            !double.IsFinite(p.PlumeOcclusionStrength) || p.PlumeOcclusionStrength < 0.0 || p.PlumeOcclusionStrength > 1.0 ||
            !NonNegative(p.SkinPlanformAreaM2) || !NonNegative(p.SkinFrontalAreaM2) ||
            !NonNegative(p.SkinSideAreaM2) ||
            p.SkinSegmentCount < 0 || p.SkinSegmentCount > MaxSkinSegments ||
            p.PlumeSegmentCount < 0 || p.PlumeSegmentCount > MaxPlumeSegments ||
            !double.IsFinite(p.PlumeTaperRatio) || p.PlumeTaperRatio < 0.0 || p.PlumeTaperRatio > 1.0 ||
            !NonNegative(p.PlumeFalloffExponent) ||
            !NonNegative(p.WingSpanM) || !NonNegative(p.WingAreaM2) ||
            ((p.WingSpanM > 0.0) != (p.WingAreaM2 > 0.0)) ||
            !InUnitInterval(p.SkinEmissivity) || !InUnitInterval(p.SkinRecoveryFactor) ||
            !NonNegative(p.IntakeCompressorAreaM2) || !double.IsFinite(p.IntakeCompressorTemperatureK) || p.IntakeCompressorTemperatureK < 0.0 ||
            !InUnitInterval(p.IntakeEmissivity) || !double.IsFinite(p.IntakeHalfAngleRad) || p.IntakeHalfAngleRad <= 0.0 || p.IntakeHalfAngleRad > Math.PI ||
            !double.IsFinite(p.IntakeExponent) || p.IntakeExponent <= 0.0;
        if (invalid)
        {
            throw new ArgumentOutOfRangeException(nameof(p), "Thermal source geometry, temperatures, emissivities and intensities must be valid.");
        }
    }

    private static bool NonNegative(double value) => double.IsFinite(value) && value >= 0.0;

    private static bool InUnitInterval(double value) => double.IsFinite(value) && value >= 0.0 && value <= 1.0;

    private static (double LowUm, double HighUm) BandEdgesUm(SpectralBand band) => band switch
    {
        SpectralBand.Uvc => (UvcLowUm, UvcHighUm),
        SpectralBand.NearUv => (NearUvLowUm, NearUvHighUm),
        SpectralBand.Swir => (SwirLowUm, SwirHighUm),
        SpectralBand.MwirCont => (MwirLowUm, MwirHighUm),
        SpectralBand.MwirPlume => (MwirPlumeLowUm, MwirPlumeHighUm),
        SpectralBand.Lwir => (LwirLowUm, LwirHighUm),
        _ => (0.0, 0.0),
    };

    private static double BandSum(in SpectralBandValues values, int start, int count)
    {
        SpectralBandValues copy = values;
        double sum = 0.0;
        for (int i = start; i < start + count; i++)
        {
            sum += copy[i];
        }

        return sum;
    }

    private static bool IsFinite(Vec3d v) =>
        double.IsFinite(v.X) && double.IsFinite(v.Y) && double.IsFinite(v.Z);

    private static Vec3d Sub(Vec3d a, Vec3d b) => new(a.X - b.X, a.Y - b.Y, a.Z - b.Z);
    private static double Dot(Vec3d a, Vec3d b) => (a.X * b.X) + (a.Y * b.Y) + (a.Z * b.Z);

    private readonly struct AspectGeometry
    {
        public AspectGeometry(Vec3d forwardAxis, Vec3d aftAxis, double cosTheta, double sinTheta, double theta, double bodyDownComponent)
        {
            ForwardAxis = forwardAxis;
            AftAxis = aftAxis;
            CosTheta = cosTheta;
            SinTheta = sinTheta;
            Theta = theta;
            BodyDownComponent = bodyDownComponent;
        }

        public Vec3d ForwardAxis { get; }
        public Vec3d AftAxis { get; }
        public double CosTheta { get; }
        public double SinTheta { get; }
        public double Theta { get; }
        public double BodyDownComponent { get; }
    }
}
