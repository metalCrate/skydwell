using System;
using SimCore.Contracts;

namespace SimCore;

public readonly record struct OrdnanceDragPoint(double Mach, double Cd);

public readonly record struct OrdnanceMotorStage(
    double DelayS,
    double BurnTimeS,
    double PropellantMassKg,
    double SeaLevelThrustN,
    double VacuumThrustN);

public readonly record struct OrdnanceState(
    Vec3d PositionM,
    Vec3d VelocityMps,
    Quatd BodyToWorld,
    Vec3d BodyRatesRadps,
    double FlightTimeS);

public enum OrdnanceTrackKind : byte
{
    Cartesian3D = 0,
    AngleRateOnly = 1,
}

/// <summary>
/// Physical provenance of the closing-speed term carried by an angle-rate
/// <see cref="OrdnanceTrackEstimate"/>. Passive IR seekers have no Doppler
/// measurement and must emit <see cref="NominalConstant"/>; SARH seekers emit
/// <see cref="MeasuredDoppler"/>; <see cref="InsOrOpticalExpansion"/> is reserved
/// for the Gen 4 IIR slice. <see cref="None"/> is the legacy Cartesian/pure-pursuit
/// default and keeps pre-4B tracks bit-identical.
/// </summary>
public enum ClosingSpeedSource : byte
{
    None = 0,
    MeasuredDoppler = 1,
    NominalConstant = 2,
    InsOrOpticalExpansion = 3,
}

public readonly record struct OrdnanceTrackEstimate
{
    public OrdnanceTrackEstimate(
        bool Valid,
        Vec3d PositionM,
        Vec3d VelocityMps,
        Vec3d AccelerationMps2)
        : this(Valid, PositionM, VelocityMps, AccelerationMps2,
            OrdnanceTrackKind.Cartesian3D, default, default, 0.0)
    {
    }

    public OrdnanceTrackEstimate(
        bool Valid,
        Vec3d PositionM,
        Vec3d VelocityMps,
        Vec3d AccelerationMps2,
        OrdnanceTrackKind Kind,
        Vec3d LosDirWorld,
        Vec3d LosRateRadpsWorld,
        double ClosingSpeedMps,
        ClosingSpeedSource closingSpeedSource = ClosingSpeedSource.None,
        double estimatedTimeToGoS = 0.0)
    {
        this.Valid = Valid;
        this.PositionM = PositionM;
        this.VelocityMps = VelocityMps;
        this.AccelerationMps2 = AccelerationMps2;
        this.Kind = Kind;
        this.LosDirWorld = LosDirWorld;
        this.LosRateRadpsWorld = LosRateRadpsWorld;
        this.ClosingSpeedMps = ClosingSpeedMps;
        this.ClosingSpeedSource = closingSpeedSource;
        this.EstimatedTimeToGoS = estimatedTimeToGoS;
    }

    public bool Valid { get; init; }
    public Vec3d PositionM { get; init; }
    public Vec3d VelocityMps { get; init; }
    public Vec3d AccelerationMps2 { get; init; }
    public OrdnanceTrackKind Kind { get; init; }
    public Vec3d LosDirWorld { get; init; }
    public Vec3d LosRateRadpsWorld { get; init; }
    public double ClosingSpeedMps { get; init; }
    public ClosingSpeedSource ClosingSpeedSource { get; init; }

    /// <summary>
    /// Finite optical-expansion time-to-go estimate theta/theta-dot in seconds when the Gen 4
    /// seeker publishes <see cref="ClosingSpeedSource.InsOrOpticalExpansion"/>; 0.0 when
    /// unavailable or for legacy Cartesian/angle-rate tracks.
    /// </summary>
    public double EstimatedTimeToGoS { get; init; }

    public void Deconstruct(
        out bool valid,
        out Vec3d positionM,
        out Vec3d velocityMps,
        out Vec3d accelerationMps2)
    {
        valid = Valid;
        positionM = PositionM;
        velocityMps = VelocityMps;
        accelerationMps2 = AccelerationMps2;
    }

    public static OrdnanceTrackEstimate FromAngleRate(
        Vec3d losDirWorld,
        Vec3d losRateRadpsWorld,
        double closingSpeedMps = 0.0,
        ClosingSpeedSource closingSpeedSource = ClosingSpeedSource.None,
        double estimatedTimeToGoS = 0.0)
    {
        if (!double.IsFinite(losDirWorld.X) || !double.IsFinite(losDirWorld.Y) || !double.IsFinite(losDirWorld.Z))
        {
            throw new ArgumentOutOfRangeException(nameof(losDirWorld), "LOS direction must be finite.");
        }

        double normSq = (losDirWorld.X * losDirWorld.X) + (losDirWorld.Y * losDirWorld.Y) +
            (losDirWorld.Z * losDirWorld.Z);
        if (!double.IsFinite(normSq) || Math.Abs(normSq - 1.0) > 1e-6)
        {
            throw new ArgumentOutOfRangeException(nameof(losDirWorld), "LOS direction must be a finite unit vector.");
        }

        if (!double.IsFinite(losRateRadpsWorld.X) || !double.IsFinite(losRateRadpsWorld.Y) ||
            !double.IsFinite(losRateRadpsWorld.Z))
        {
            throw new ArgumentOutOfRangeException(nameof(losRateRadpsWorld), "LOS rate must be finite.");
        }

        if (!double.IsFinite(closingSpeedMps))
        {
            throw new ArgumentOutOfRangeException(nameof(closingSpeedMps), "Closing speed must be finite.");
        }

        if (!double.IsFinite(estimatedTimeToGoS) || estimatedTimeToGoS < 0.0)
        {
            throw new ArgumentOutOfRangeException(nameof(estimatedTimeToGoS), "Estimated time-to-go must be finite and nonnegative.");
        }

        if (closingSpeedSource is not (ClosingSpeedSource.None or ClosingSpeedSource.MeasuredDoppler or
            ClosingSpeedSource.NominalConstant or ClosingSpeedSource.InsOrOpticalExpansion))
        {
            throw new ArgumentOutOfRangeException(nameof(closingSpeedSource), "Undefined closing speed source.");
        }

        return new OrdnanceTrackEstimate(
            true,
            default,
            default,
            default,
            OrdnanceTrackKind.AngleRateOnly,
            losDirWorld,
            losRateRadpsWorld,
            closingSpeedMps,
            closingSpeedSource,
            estimatedTimeToGoS);
    }
}

/// <summary>
/// Optional INS/datalink-cued acquisition basket for an active ARH seeker (R3-X / audit #8 partial).
/// The cue position/velocity is propagated linearly from <see cref="CueTimeS"/> to the query time;
/// Firm tracks must lie within MaxRangeM of the seeker sensor and within MaxAngleRad of the
/// sensor-to-cue line of sight.
/// </summary>
public readonly record struct SeekerAcquisitionBasket(
    Vec3d CuePositionM,
    Vec3d CueVelocityMps,
    double MaxRangeM,
    double MaxAngleRad,
    double CueTimeS);

public readonly record struct OrdnanceGuidanceState(
    double FinPitchRad,
    double FinYawRad,
    double TvcPitchRad,
    double TvcYawRad,
    double GuidanceElapsedS,
    double CmdRatePitchRadps,
    double CmdRateYawRadps,
    bool GuidanceInitialized,
    bool HobsLatched,
    bool AnalogLosRateFilterInitialized = false,
    Vec3d AnalogFilteredLosRateWorld = default,
    NavSensorMask ActiveNavSensors = NavSensorMask.None,
    ushort JammedMask = 0);

/// <summary>
/// Additive navigation-sensor capability bits installed on a missile. Legacy section-17
/// <see cref="OrdnanceNavigationSuite"/> values map onto these bits at load time. Software
/// jamming clears installed bits at runtime via <see cref="OrdnanceGuidanceState.JammedMask"/>.
/// </summary>
[Flags]
public enum NavSensorMask : ushort
{
    None = 0,
    RollRateDamper = 1 << 0,
    RateGyro3Axis = 1 << 1,
    VerticalReference = 1 << 2,
    ImuIns = 1 << 3,
    Gnss = 1 << 4,
    BaroAltimeter = 1 << 5,
    RadarAltimeter = 1 << 6,
}

public static class NavSensorMapping
{
    public const NavSensorMask DefinedMask =
        NavSensorMask.RollRateDamper |
        NavSensorMask.RateGyro3Axis |
        NavSensorMask.VerticalReference |
        NavSensorMask.ImuIns |
        NavSensorMask.Gnss |
        NavSensorMask.BaroAltimeter |
        NavSensorMask.RadarAltimeter;

    /// <summary>Active-sensor bitmask produced by a default legacy <c>ins_gnss</c> pack.</summary>
    public const NavSensorMask LegacyDefault =
        NavSensorMask.ImuIns | NavSensorMask.VerticalReference | NavSensorMask.Gnss;

    /// <summary>Legacy section-17 <see cref="OrdnanceNavigationSuite"/> to sensor-bit mapping.</summary>
    public static NavSensorMask FromLegacy(OrdnanceNavigationSuite suite) => suite switch
    {
        OrdnanceNavigationSuite.None => NavSensorMask.RollRateDamper,
        OrdnanceNavigationSuite.VerticalGyro => NavSensorMask.VerticalReference,
        OrdnanceNavigationSuite.Ins => NavSensorMask.ImuIns | NavSensorMask.VerticalReference,
        OrdnanceNavigationSuite.InsGnss => NavSensorMask.ImuIns | NavSensorMask.VerticalReference | NavSensorMask.Gnss,
        _ => throw new ArgumentOutOfRangeException(nameof(suite)),
    };
}

/// <summary>
/// Guidance flight-computer class. <see cref="AnalogRateLoop"/> is the single-channel
/// lag-filtered analog rate loop of early IR/SARH missiles: one seeker channel only, no
/// multi-sensor/datalink fusion, and gravity compensation gated strictly on an installed
/// (and unjammed) <see cref="NavSensorMask.VerticalReference"/>. <see cref="DigitalHybridGnc"/>
/// preserves the legacy Cartesian/datalink/SARH behavior bit-for-bit.
/// </summary>
public enum GuidanceComputerKind : byte
{
    AnalogRateLoop = 0,
    DigitalHybridGnc = 1,
}

public enum OrdnanceNavigationSuite : byte
{
    None = 0,
    VerticalGyro = 1,
    Ins = 2,
    InsGnss = 3,
}

public enum OrdnanceGuidanceLaw : byte
{
    PnApn = 0,
    AngleOnlyPn = 1,
    PurePursuit = 2,
}

public enum OrdnanceHandoffMode : byte
{
    OmniscientHobs = 0,
    LoblFovOnly = 1,
}

public sealed class OrdnanceGuidanceDefinition
{
    public OrdnanceGuidanceDefinition(
        double midcourseHz,
        double terminalHz,
        double pnGain,
        double apnGain,
        double cnAlphaPerRad,
        double cnMax,
        double inducedDragK,
        double finCnPerRad,
        double finArmM,
        double finMaxRad,
        double finRateRadps,
        double tvcMaxRad,
        double tvcRateRadps,
        double tvcArmM,
        double maxAccelMps2,
        double maxAoaRad,
        double maxRateRadps,
        double handoffConeRad,
        double rateKp,
        double aoaKp)
        : this(
            midcourseHz,
            terminalHz,
            pnGain,
            apnGain,
            cnAlphaPerRad,
            cnMax,
            inducedDragK,
            finCnPerRad,
            finArmM,
            finMaxRad,
            finRateRadps,
            tvcMaxRad,
            tvcRateRadps,
            tvcArmM,
            maxAccelMps2,
            maxAoaRad,
            maxRateRadps,
            handoffConeRad,
            rateKp,
            aoaKp,
            OrdnanceNavigationSuite.InsGnss,
            OrdnanceGuidanceLaw.PnApn,
            OrdnanceHandoffMode.OmniscientHobs,
            0.0)
    {
    }

    public OrdnanceGuidanceDefinition(
        double midcourseHz,
        double terminalHz,
        double pnGain,
        double apnGain,
        double cnAlphaPerRad,
        double cnMax,
        double inducedDragK,
        double finCnPerRad,
        double finArmM,
        double finMaxRad,
        double finRateRadps,
        double tvcMaxRad,
        double tvcRateRadps,
        double tvcArmM,
        double maxAccelMps2,
        double maxAoaRad,
        double maxRateRadps,
        double handoffConeRad,
        double rateKp,
        double aoaKp,
        OrdnanceNavigationSuite navigationSuite = OrdnanceNavigationSuite.InsGnss,
        OrdnanceGuidanceLaw guidanceLaw = OrdnanceGuidanceLaw.PnApn,
        OrdnanceHandoffMode handoffMode = OrdnanceHandoffMode.OmniscientHobs,
        double nominalClosingSpeedMps = 0.0,
        double finHingeQRefPa = 0.0,
        NavSensorMask? installedNavSensors = null,
        GuidanceComputerKind guidanceComputerKind = GuidanceComputerKind.DigitalHybridGnc,
        ClosingSpeedSource closingSpeedSource = ClosingSpeedSource.None)
    {
        if (navigationSuite is not (OrdnanceNavigationSuite.None or OrdnanceNavigationSuite.VerticalGyro or
            OrdnanceNavigationSuite.Ins or OrdnanceNavigationSuite.InsGnss))
        {
            throw new ArgumentOutOfRangeException(nameof(navigationSuite));
        }

        if (guidanceLaw is not (OrdnanceGuidanceLaw.PnApn or OrdnanceGuidanceLaw.AngleOnlyPn or
            OrdnanceGuidanceLaw.PurePursuit))
        {
            throw new ArgumentOutOfRangeException(nameof(guidanceLaw));
        }

        if (handoffMode is not (OrdnanceHandoffMode.OmniscientHobs or OrdnanceHandoffMode.LoblFovOnly))
        {
            throw new ArgumentOutOfRangeException(nameof(handoffMode));
        }

        if (guidanceComputerKind is not (GuidanceComputerKind.AnalogRateLoop or GuidanceComputerKind.DigitalHybridGnc))
        {
            throw new ArgumentOutOfRangeException(nameof(guidanceComputerKind));
        }

        if (closingSpeedSource is not (ClosingSpeedSource.None or ClosingSpeedSource.MeasuredDoppler or
            ClosingSpeedSource.NominalConstant or ClosingSpeedSource.InsOrOpticalExpansion))
        {
            throw new ArgumentOutOfRangeException(nameof(closingSpeedSource));
        }

        // Analog rate loops default to passive rollerons (no Earth vertical reference), so an
        // analog IR/SARH asset authored without explicit nav_sensors never inherits gravity
        // compensation from the legacy ins_gnss default. Legacy/digital packs map section-17.
        NavSensorMask resolvedNavSensors = installedNavSensors ??
            (guidanceComputerKind == GuidanceComputerKind.AnalogRateLoop
                ? NavSensorMask.RollRateDamper
                : NavSensorMapping.FromLegacy(navigationSuite));
        if ((resolvedNavSensors & ~NavSensorMapping.DefinedMask) != 0)
        {
            throw new ArgumentOutOfRangeException(nameof(installedNavSensors), "Undefined navigation sensor flag bits.");
        }

        if (!double.IsFinite(midcourseHz) || midcourseHz < 0.0 || midcourseHz > 240.0)
        {
            throw new ArgumentOutOfRangeException(nameof(midcourseHz));
        }

        if (!double.IsFinite(terminalHz) || terminalHz < 0.0 || terminalHz > 240.0)
        {
            throw new ArgumentOutOfRangeException(nameof(terminalHz));
        }

        if (guidanceLaw == OrdnanceGuidanceLaw.PurePursuit)
        {
            RequireNonNegative(pnGain, nameof(pnGain));
        }
        else
        {
            RequirePositive(pnGain, nameof(pnGain));
        }

        RequireNonNegative(apnGain, nameof(apnGain));
        RequirePositive(cnAlphaPerRad, nameof(cnAlphaPerRad));
        RequirePositive(cnMax, nameof(cnMax));
        RequireNonNegative(inducedDragK, nameof(inducedDragK));
        RequireNonNegative(finCnPerRad, nameof(finCnPerRad));
        RequireNonNegative(finArmM, nameof(finArmM));
        RequireNonNegative(finMaxRad, nameof(finMaxRad));
        RequirePositive(finRateRadps, nameof(finRateRadps));
        RequireNonNegative(tvcMaxRad, nameof(tvcMaxRad));
        RequirePositive(tvcRateRadps, nameof(tvcRateRadps));
        RequireNonNegative(tvcArmM, nameof(tvcArmM));
        RequirePositive(maxAccelMps2, nameof(maxAccelMps2));
        RequirePositive(maxAoaRad, nameof(maxAoaRad));
        RequirePositive(maxRateRadps, nameof(maxRateRadps));
        if (!double.IsFinite(handoffConeRad) || handoffConeRad <= 0 || handoffConeRad > Math.PI)
        {
            throw new ArgumentOutOfRangeException(nameof(handoffConeRad));
        }

        RequirePositive(rateKp, nameof(rateKp));
        RequirePositive(aoaKp, nameof(aoaKp));
        RequireNonNegative(nominalClosingSpeedMps, nameof(nominalClosingSpeedMps));
        RequireNonNegative(finHingeQRefPa, nameof(finHingeQRefPa));

        MidcourseHz = midcourseHz;
        TerminalHz = terminalHz;
        PnGain = pnGain;
        ApnGain = apnGain;
        CnAlphaPerRad = cnAlphaPerRad;
        CnMax = cnMax;
        InducedDragK = inducedDragK;
        FinCnPerRad = finCnPerRad;
        FinArmM = finArmM;
        FinMaxRad = finMaxRad;
        FinRateRadps = finRateRadps;
        TvcMaxRad = tvcMaxRad;
        TvcRateRadps = tvcRateRadps;
        TvcArmM = tvcArmM;
        MaxAccelMps2 = maxAccelMps2;
        MaxAoaRad = maxAoaRad;
        MaxRateRadps = maxRateRadps;
        HandoffConeRad = handoffConeRad;
        RateKp = rateKp;
        AoaKp = aoaKp;
        NavigationSuite = navigationSuite;
        GuidanceLaw = guidanceLaw;
        HandoffMode = handoffMode;
        NominalClosingSpeedMps = nominalClosingSpeedMps;
        FinHingeQRefPa = finHingeQRefPa;
        InstalledNavSensors = resolvedNavSensors;
        GuidanceComputerKind = guidanceComputerKind;
        ClosingSpeedSource = closingSpeedSource;
    }

    public double MidcourseHz { get; }
    public double TerminalHz { get; }
    public double PnGain { get; }
    public double ApnGain { get; }
    public double CnAlphaPerRad { get; }
    public double CnMax { get; }
    public double InducedDragK { get; }
    public double FinCnPerRad { get; }
    public double FinArmM { get; }
    public double FinMaxRad { get; }
    public double FinRateRadps { get; }
    public double TvcMaxRad { get; }
    public double TvcRateRadps { get; }
    public double TvcArmM { get; }
    public double MaxAccelMps2 { get; }
    public double MaxAoaRad { get; }
    public double MaxRateRadps { get; }
    public double HandoffConeRad { get; }
    public double RateKp { get; }
    public double AoaKp { get; }
    public OrdnanceNavigationSuite NavigationSuite { get; }
    public OrdnanceGuidanceLaw GuidanceLaw { get; }
    public OrdnanceHandoffMode HandoffMode { get; }
    public double NominalClosingSpeedMps { get; }
    /// <summary>
    /// Optional positive dynamic-pressure scale (Pa) for the fin hinge-moment derating
    /// factor <c>1 / (1 + qBar / FinHingeQRefPa)</c>. Zero disables derating and preserves
    /// the legacy bit-identical fin law; it is deliberately not part of section 17 flags.
    /// </summary>
    public double FinHingeQRefPa { get; }
    /// <summary>Navigation sensors installed on the airframe at load time.</summary>
    public NavSensorMask InstalledNavSensors { get; }
    public GuidanceComputerKind GuidanceComputerKind { get; }
    /// <summary>Configured closing-speed provenance; seeker kernels also stamp the track estimate.</summary>
    public ClosingSpeedSource ClosingSpeedSource { get; }
    internal bool HasNonDefaultCapabilities =>
        NavigationSuite != OrdnanceNavigationSuite.InsGnss ||
        GuidanceLaw != OrdnanceGuidanceLaw.PnApn ||
        HandoffMode != OrdnanceHandoffMode.OmniscientHobs ||
        NominalClosingSpeedMps != 0.0;
    internal bool HasNonDefaultGncExtensions =>
        GuidanceComputerKind != GuidanceComputerKind.DigitalHybridGnc ||
        ClosingSpeedSource != ClosingSpeedSource.None ||
        InstalledNavSensors != NavSensorMapping.FromLegacy(NavigationSuite);

    internal OrdnanceGuidanceDefinition WithFinHingeQRefPa(double finHingeQRefPa) =>
        new(
            MidcourseHz,
            TerminalHz,
            PnGain,
            ApnGain,
            CnAlphaPerRad,
            CnMax,
            InducedDragK,
            FinCnPerRad,
            FinArmM,
            FinMaxRad,
            FinRateRadps,
            TvcMaxRad,
            TvcRateRadps,
            TvcArmM,
            MaxAccelMps2,
            MaxAoaRad,
            MaxRateRadps,
            HandoffConeRad,
            RateKp,
            AoaKp,
            NavigationSuite,
            GuidanceLaw,
            HandoffMode,
            NominalClosingSpeedMps,
            finHingeQRefPa,
            InstalledNavSensors,
            GuidanceComputerKind,
            ClosingSpeedSource);

    internal OrdnanceGuidanceDefinition WithClosingSpeedSource(ClosingSpeedSource closingSpeedSource) =>
        WithGncExtension(InstalledNavSensors, GuidanceComputerKind, closingSpeedSource);

    internal OrdnanceGuidanceDefinition WithGncExtension(
        NavSensorMask installedNavSensors,
        GuidanceComputerKind guidanceComputerKind,
        ClosingSpeedSource closingSpeedSource) =>
        new(
            MidcourseHz,
            TerminalHz,
            PnGain,
            ApnGain,
            CnAlphaPerRad,
            CnMax,
            InducedDragK,
            FinCnPerRad,
            FinArmM,
            FinMaxRad,
            FinRateRadps,
            TvcMaxRad,
            TvcRateRadps,
            TvcArmM,
            MaxAccelMps2,
            MaxAoaRad,
            MaxRateRadps,
            HandoffConeRad,
            RateKp,
            AoaKp,
            NavigationSuite,
            GuidanceLaw,
            HandoffMode,
            NominalClosingSpeedMps,
            FinHingeQRefPa,
            installedNavSensors,
            guidanceComputerKind,
            closingSpeedSource);

    private static void RequirePositive(double value, string name)
    {
        if (!double.IsFinite(value) || value <= 0)
        {
            throw new ArgumentOutOfRangeException(name);
        }
    }

    private static void RequireNonNegative(double value, string name)
    {
        if (!double.IsFinite(value) || value < 0)
        {
            throw new ArgumentOutOfRangeException(name);
        }
    }
}

public sealed class OrdnanceDefinition
{
    public const double StandardSeaLevelPressurePa = 101325.0;

    private readonly OrdnanceDragPoint[] dragCurve;
    private readonly OrdnanceMotorStage[] motorStages;

    public RcsProfile? Rcs { get; private set; }
    public System.Collections.Generic.IReadOnlyList<SensorMountSpec> SensorMounts { get; private set; } = Array.Empty<SensorMountSpec>();
    public SarhSeekerSpec? SarhSeeker { get; private set; }
    /// <summary>Optional blind Gen 1-3 infrared seeker definition.</summary>
    public IrSeekerSpec? IrSeeker { get; private set; }
    /// <summary>Optional authored static thermal-source template (e.g. rocket motor plume).</summary>
    public ThermalSourceProfile? ThermalSource { get; private set; }

    /// <summary>
    /// Seeker/homing mode implied by the definition. An inline passive
    /// <c>seeker:</c> block selects SemiActiveRadar; a guided ordnance with an
    /// onboard radar mount exposes the ActiveRadar path (selected at runtime by
    /// <c>SetOrdnanceActiveSeeker</c>); other guided ordnance uses the legacy
    /// launcher-track/datalink path; unguided ordnance is None.
    /// </summary>
    public OrdnanceSeekerKind SeekerKind
    {
        get
        {
            if (Guidance is null)
            {
                return OrdnanceSeekerKind.None;
            }

            if (SarhSeeker is not null)
            {
                return OrdnanceSeekerKind.SemiActiveRadar;
            }

            if (IrSeeker is not null)
            {
                return IrSeeker.Kind switch
                {
                    IrSeekerKind.Gen1Reticle => OrdnanceSeekerKind.IrGen1Reticle,
                    IrSeekerKind.Gen2Rosette => OrdnanceSeekerKind.IrGen2Rosette,
                    IrSeekerKind.Gen3TwoColor => OrdnanceSeekerKind.IrGen3TwoColor,
                    _ => OrdnanceSeekerKind.IrGen4Iir,
                };
            }

            for (int i = 0; i < SensorMounts.Count; i++)
            {
                if (SensorMounts[i].Kind == SensorMountKind.Radar)
                {
                    return OrdnanceSeekerKind.ActiveRadar;
                }
            }

            return OrdnanceSeekerKind.LauncherTrackDatalink;
        }
    }

    internal OrdnanceDefinition WithSarhSeeker(SarhSeekerSpec seeker)
    {
        ArgumentNullException.ThrowIfNull(seeker);
        if (Guidance is null)
        {
            throw new ArgumentException("A passive SARH seeker requires guidance.", nameof(seeker));
        }

        if (IrSeeker is not null && Guidance.GuidanceComputerKind == GuidanceComputerKind.AnalogRateLoop)
        {
            throw new ArgumentException("An AnalogRateLoop ordnance cannot carry both a SARH and an IR seeker.", nameof(seeker));
        }

        var copy = (OrdnanceDefinition)MemberwiseClone();
        copy.SarhSeeker = seeker;
        copy.ValidateGncCompatibility();
        return copy;
    }

    internal OrdnanceDefinition WithIrSeeker(IrSeekerSpec seeker)
    {
        ArgumentNullException.ThrowIfNull(seeker);
        if (Guidance is null)
        {
            throw new ArgumentException("An infrared seeker requires guidance.", nameof(seeker));
        }

        if (SarhSeeker is not null && Guidance.GuidanceComputerKind == GuidanceComputerKind.AnalogRateLoop)
        {
            throw new ArgumentException("An AnalogRateLoop ordnance cannot carry both a SARH and an IR seeker.", nameof(seeker));
        }

        seeker.Validate();
        var copy = (OrdnanceDefinition)MemberwiseClone();
        copy.IrSeeker = seeker;
        copy.ValidateGncCompatibility();
        return copy;
    }

    /// <summary>
    /// Enforces the analog rate-loop capability boundary: one inline seeker channel, no
    /// multi-sensor/fusion mounts, no midcourse datalink, and no seeker pairing. Digital
    /// hybrid assets are unrestricted. Throws <see cref="ArgumentException"/> so both direct
    /// construction and <see cref="SimDef"/> loading reject invalid combinations.
    /// </summary>
    internal void ValidateGncCompatibility()
    {
        if (Guidance is null || Guidance.GuidanceComputerKind != GuidanceComputerKind.AnalogRateLoop)
        {
            return;
        }

        if (SensorMounts.Count > 0)
        {
            throw new ArgumentException(
                "AnalogRateLoop supports a single inline seeker channel and rejects multi-sensor/fusion sensor mounts.");
        }

        if (SarhSeeker is { MidcourseDatalinkEnabled: true })
        {
            throw new ArgumentException(
                "AnalogRateLoop rejects midcourse datalink/multi-sensor fusion (seeker.midcourse_datalink must be false).");
        }

        if (SarhSeeker is not null && IrSeeker is not null)
        {
            throw new ArgumentException("An ordnance cannot carry both a SARH and an IR seeker.");
        }
    }

    internal OrdnanceDefinition WithRcs(in RcsProfile rcs)
    {
        RfDefinitionValidation.ValidateRcsProfile(in rcs);
        var copy = (OrdnanceDefinition)MemberwiseClone();
        copy.Rcs = rcs;
        return copy;
    }

    internal OrdnanceDefinition WithThermalSource(in ThermalSourceProfile profile)
    {
        ThermalSignatureModel.ValidateProfile(in profile);
        var copy = (OrdnanceDefinition)MemberwiseClone();
        copy.ThermalSource = profile;
        return copy;
    }

    internal OrdnanceDefinition WithSensorMounts(SensorMountSpec[] mounts)
    {
        RfDefinitionValidation.ValidateSensorMountList(mounts);
        var copy = (OrdnanceDefinition)MemberwiseClone();
        copy.SensorMounts = Array.AsReadOnly(mounts);
        copy.ValidateGncCompatibility();
        return copy;
    }

    internal OrdnanceDefinition WithUnguidedCnAlphaPerRad(double cnAlphaPerRad)
    {
        if (!double.IsFinite(cnAlphaPerRad) || cnAlphaPerRad < 0.0)
        {
            throw new ArgumentOutOfRangeException(nameof(cnAlphaPerRad));
        }

        var copy = (OrdnanceDefinition)MemberwiseClone();
        copy.UnguidedCnAlphaPerRad = cnAlphaPerRad;
        return copy;
    }

    internal OrdnanceDefinition WithFinHingeQRefPa(double finHingeQRefPa)
    {
        if (Guidance is null)
        {
            throw new InvalidOperationException("Fin hinge-moment derating requires guided ordnance.");
        }

        var copy = (OrdnanceDefinition)MemberwiseClone();
        copy.Guidance = Guidance.WithFinHingeQRefPa(finHingeQRefPa);
        return copy;
    }

    internal OrdnanceDefinition WithGuidance(OrdnanceGuidanceDefinition guidance)
    {
        ArgumentNullException.ThrowIfNull(guidance);
        if (Guidance is null)
        {
            throw new InvalidOperationException("Unguided ordnance has no guidance block.");
        }

        var copy = (OrdnanceDefinition)MemberwiseClone();
        copy.Guidance = guidance;
        copy.ValidateGncCompatibility();
        return copy;
    }

    public OrdnanceDefinition(
        double launchMassKg,
        double axialInertiaKgM2,
        double transverseInertiaKgM2,
        double referenceAreaM2,
        double referenceLengthM,
        double cxK,
        double distFromCmToStabM,
        Vec3d wdK,
        ReadOnlySpan<OrdnanceDragPoint> dragCurve,
        ReadOnlySpan<OrdnanceMotorStage> motorStages,
        OrdnanceGuidanceDefinition? guidance = null,
        double unguidedCnAlphaPerRad = 0.0,
        double maxBatteryS = double.PositiveInfinity)
    {
        if (!double.IsFinite(launchMassKg) || launchMassKg <= 0)
        {
            throw new ArgumentOutOfRangeException(nameof(launchMassKg));
        }

        if (!double.IsFinite(axialInertiaKgM2) || axialInertiaKgM2 <= 0)
        {
            throw new ArgumentOutOfRangeException(nameof(axialInertiaKgM2));
        }

        if (!double.IsFinite(transverseInertiaKgM2) || transverseInertiaKgM2 <= 0)
        {
            throw new ArgumentOutOfRangeException(nameof(transverseInertiaKgM2));
        }

        if (!double.IsFinite(referenceAreaM2) || referenceAreaM2 <= 0)
        {
            throw new ArgumentOutOfRangeException(nameof(referenceAreaM2));
        }

        if (!double.IsFinite(referenceLengthM) || referenceLengthM <= 0)
        {
            throw new ArgumentOutOfRangeException(nameof(referenceLengthM));
        }

        if (!double.IsFinite(cxK) || cxK < 0)
        {
            throw new ArgumentOutOfRangeException(nameof(cxK));
        }

        if (!double.IsFinite(distFromCmToStabM))
        {
            throw new ArgumentOutOfRangeException(nameof(distFromCmToStabM));
        }

        if (!double.IsFinite(unguidedCnAlphaPerRad) || unguidedCnAlphaPerRad < 0.0)
        {
            throw new ArgumentOutOfRangeException(nameof(unguidedCnAlphaPerRad));
        }

        if (!(maxBatteryS > 0.0))
        {
            throw new ArgumentOutOfRangeException(nameof(maxBatteryS));
        }

        if (!double.IsFinite(wdK.X) || wdK.X < 0 ||
            !double.IsFinite(wdK.Y) || wdK.Y < 0 ||
            !double.IsFinite(wdK.Z) || wdK.Z < 0)
        {
            throw new ArgumentOutOfRangeException(nameof(wdK));
        }

        if (dragCurve.Length < 2)
        {
            throw new ArgumentException("Drag curve requires at least two points.", nameof(dragCurve));
        }

        var validatedCurve = new OrdnanceDragPoint[dragCurve.Length];
        double previousMach = double.NegativeInfinity;
        for (int i = 0; i < dragCurve.Length; i++)
        {
            OrdnanceDragPoint point = dragCurve[i];
            if (!double.IsFinite(point.Mach) || point.Mach < 0 || point.Mach <= previousMach)
            {
                throw new ArgumentException("Drag curve Mach knots must be finite, nonnegative, and strictly increasing.", nameof(dragCurve));
            }

            if (!double.IsFinite(point.Cd) || point.Cd < 0)
            {
                throw new ArgumentException("Drag curve Cd values must be finite and nonnegative.", nameof(dragCurve));
            }

            validatedCurve[i] = point;
            previousMach = point.Mach;
        }

        var validatedStages = new OrdnanceMotorStage[motorStages.Length];
        double previousDelay = 0;
        double totalPropellant = 0;
        for (int i = 0; i < motorStages.Length; i++)
        {
            OrdnanceMotorStage stage = motorStages[i];
            if (!double.IsFinite(stage.DelayS) || stage.DelayS < previousDelay)
            {
                throw new ArgumentException("Motor stage delays must be finite, nonnegative, and non-decreasing.", nameof(motorStages));
            }

            if (!double.IsFinite(stage.BurnTimeS) || stage.BurnTimeS <= 0)
            {
                throw new ArgumentException("Motor stage burn time must be finite and positive.", nameof(motorStages));
            }

            if (!double.IsFinite(stage.PropellantMassKg) || stage.PropellantMassKg <= 0)
            {
                throw new ArgumentException("Motor stage propellant mass must be finite and positive.", nameof(motorStages));
            }

            if (!double.IsFinite(stage.VacuumThrustN) || stage.VacuumThrustN <= 0 ||
                !double.IsFinite(stage.SeaLevelThrustN) || stage.SeaLevelThrustN < 0 ||
                stage.SeaLevelThrustN > stage.VacuumThrustN)
            {
                throw new ArgumentException("Motor stage thrust must satisfy 0 <= sea_level <= vacuum and vacuum > 0.", nameof(motorStages));
            }

            validatedStages[i] = stage;
            previousDelay = stage.DelayS;
            totalPropellant += stage.PropellantMassKg;
        }

        double dryMassKg = launchMassKg - totalPropellant;
        if (!double.IsFinite(dryMassKg) || dryMassKg <= 0)
        {
            throw new ArgumentException("Total propellant mass must leave a positive dry mass.", nameof(motorStages));
        }

        LaunchMassKg = launchMassKg;
        DryMassKg = dryMassKg;
        AxialInertiaKgM2 = axialInertiaKgM2;
        TransverseInertiaKgM2 = transverseInertiaKgM2;
        ReferenceAreaM2 = referenceAreaM2;
        ReferenceLengthM = referenceLengthM;
        CxK = cxK;
        DistFromCmToStabM = distFromCmToStabM;
        WdK = wdK;
        this.dragCurve = validatedCurve;
        this.motorStages = validatedStages;
        Guidance = guidance;
        UnguidedCnAlphaPerRad = unguidedCnAlphaPerRad;
        MaxBatteryS = maxBatteryS;
    }

    public double LaunchMassKg { get; }
    public double DryMassKg { get; }
    public double AxialInertiaKgM2 { get; }
    public double TransverseInertiaKgM2 { get; }
    public double ReferenceAreaM2 { get; }
    public double ReferenceLengthM { get; }
    public double CxK { get; }
    public double DistFromCmToStabM { get; }
    public Vec3d WdK { get; }
    public OrdnanceGuidanceDefinition? Guidance { get; private set; }
    /// <summary>Optional linear normal-force slope Cn_alpha (per rad) for unguided body aerodynamics; 0 means legacy drag-only.</summary>
    public double UnguidedCnAlphaPerRad { get; private set; }
    /// <summary>
    /// Optional live battery/propulsion lifetime in seconds from launch. The default
    /// <see cref="double.PositiveInfinity"/> keeps the legacy unlimited-lifetime behavior.
    /// A finite value is consumed only in complete simulation steps so a step that ends at
    /// the deadline is still simulated; no later step, guidance update, thrust or detonation runs.
    /// </summary>
    public double MaxBatteryS { get; private set; }
    public ReadOnlySpan<OrdnanceDragPoint> DragCurve => dragCurve;
    public ReadOnlySpan<OrdnanceMotorStage> MotorStages => motorStages;

    internal OrdnanceDefinition WithMaxBatteryS(double maxBatteryS)
    {
        if (!(maxBatteryS > 0.0))
        {
            throw new ArgumentOutOfRangeException(nameof(maxBatteryS));
        }

        var copy = (OrdnanceDefinition)MemberwiseClone();
        copy.MaxBatteryS = maxBatteryS;
        return copy;
    }

    internal static double BatteryStepToleranceS(double maxBatteryS, double dt) =>
        1e-9 * Math.Max(dt, maxBatteryS);

    /// <summary>
    /// True when another complete fixed-timestep integration is within the battery lifetime.
    /// The step endpoint at the lifetime is inclusive, matching the DLZ evaluator's step cap.
    /// </summary>
    internal bool HasBatteryBudgetForStep(double flightTimeS, double dt)
    {
        if (!double.IsFinite(flightTimeS) || flightTimeS < 0.0)
        {
            throw new ArgumentOutOfRangeException(nameof(flightTimeS));
        }

        if (!double.IsFinite(dt) || dt <= 0.0)
        {
            throw new ArgumentOutOfRangeException(nameof(dt));
        }

        if (double.IsPositiveInfinity(MaxBatteryS))
        {
            return true;
        }

        double toleranceS = BatteryStepToleranceS(MaxBatteryS, dt);
        return flightTimeS + dt <= MaxBatteryS + toleranceS;
    }

    public double EvaluateCd(double mach)
    {
        if (!double.IsFinite(mach))
        {
            throw new ArgumentOutOfRangeException(nameof(mach));
        }

        return EvaluateCdUnchecked(mach);
    }

    internal double EvaluateCdUnchecked(double mach)
    {
        if (mach <= dragCurve[0].Mach)
        {
            return dragCurve[0].Cd;
        }

        int last = dragCurve.Length - 1;
        if (mach >= dragCurve[last].Mach)
        {
            return dragCurve[last].Cd;
        }

        for (int i = 1; i < dragCurve.Length; i++)
        {
            if (mach <= dragCurve[i].Mach)
            {
                OrdnanceDragPoint low = dragCurve[i - 1];
                OrdnanceDragPoint high = dragCurve[i];
                double fraction = (mach - low.Mach) / (high.Mach - low.Mach);
                return low.Cd + fraction * (high.Cd - low.Cd);
            }
        }

        return dragCurve[last].Cd;
    }

    public double EvaluateMassKg(double flightTimeS)
    {
        if (!double.IsFinite(flightTimeS))
        {
            throw new ArgumentOutOfRangeException(nameof(flightTimeS));
        }

        double burned = 0;
        for (int i = 0; i < motorStages.Length; i++)
        {
            OrdnanceMotorStage stage = motorStages[i];
            if (flightTimeS > stage.DelayS)
            {
                double elapsed = flightTimeS - stage.DelayS;
                double fraction = elapsed >= stage.BurnTimeS ? 1.0 : elapsed / stage.BurnTimeS;
                burned += stage.PropellantMassKg * fraction;
            }
        }

        return Math.Max(DryMassKg, LaunchMassKg - burned);
    }

    public double EvaluateThrustN(double flightTimeS, double pressurePa)
    {
        if (!double.IsFinite(flightTimeS))
        {
            throw new ArgumentOutOfRangeException(nameof(flightTimeS));
        }

        if (!double.IsFinite(pressurePa))
        {
            throw new ArgumentOutOfRangeException(nameof(pressurePa));
        }

        double total = 0;
        double pressureRatio = pressurePa / StandardSeaLevelPressurePa;
        for (int i = 0; i < motorStages.Length; i++)
        {
            OrdnanceMotorStage stage = motorStages[i];
            if (flightTimeS >= stage.DelayS && flightTimeS < stage.DelayS + stage.BurnTimeS)
            {
                double thrust = stage.VacuumThrustN - (stage.VacuumThrustN - stage.SeaLevelThrustN) * pressureRatio;
                if (thrust > 0)
                {
                    total += thrust;
                }
            }
        }

        return total;
    }
}
