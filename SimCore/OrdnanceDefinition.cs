using System;
using SimCore.Contracts;

namespace SimCore;

// One Mach breakpoint of the ordnance base drag coefficient.
public readonly record struct OrdnanceDragKnot(double Mach, double CdLin);

// Dimensionless base drag coefficient over Mach. Linear between knots and held at the ends.
public sealed class OrdnanceDragCurve
{
    public const int MaximumKnots = 256;
    private readonly OrdnanceDragKnot[] knots;

    public OrdnanceDragCurve(ReadOnlySpan<OrdnanceDragKnot> knots)
    {
        if (knots.Length is < 2 or > MaximumKnots)
        {
            throw new ArgumentException("A drag curve needs between two and 256 Mach knots.", nameof(knots));
        }

        this.knots = knots.ToArray();
        double previous = -1;
        for (int index = 0; index < this.knots.Length; index++)
        {
            OrdnanceDragKnot knot = this.knots[index];
            if (!double.IsFinite(knot.Mach) || knot.Mach < 0 || (index > 0 && knot.Mach <= previous) ||
                !double.IsFinite(knot.CdLin) || knot.CdLin < 0)
            {
                throw new ArgumentException(
                    "Drag knots need finite, nonnegative, strictly increasing Mach and nonnegative drag.", nameof(knots));
            }

            previous = knot.Mach;
        }
    }

    public ReadOnlySpan<OrdnanceDragKnot> Knots => knots;

    public double Evaluate(double mach)
    {
        int lower = 0;
        int upper = knots.Length - 1;
        if (mach <= knots[lower].Mach)
        {
            return knots[lower].CdLin;
        }

        if (mach >= knots[upper].Mach)
        {
            return knots[upper].CdLin;
        }

        while (upper - lower > 1)
        {
            int middle = lower + ((upper - lower) / 2);
            if (mach < knots[middle].Mach)
            {
                upper = middle;
            }
            else
            {
                lower = middle;
            }
        }

        double weight = (mach - knots[lower].Mach) / (knots[upper].Mach - knots[lower].Mach);
        return double.Lerp(knots[lower].CdLin, knots[upper].CdLin, weight);
    }
}

// One motor stage. DelayS runs from launch for the first stage and from the previous stage burnout afterwards.
public readonly record struct OrdnanceMotorStage(double DelayS, double BurnTimeS, double PropellantKg,
    double ThrustSeaLevelN, double ThrustVacuumN);

public sealed class OrdnanceMotor
{
    public const int MaximumStages = 16;
    private readonly OrdnanceMotorStage[] stages;

    public OrdnanceMotor(ReadOnlySpan<OrdnanceMotorStage> stages)
    {
        if (stages.Length is < 1 or > MaximumStages)
        {
            throw new ArgumentException("A motor needs between one and 16 stages.", nameof(stages));
        }

        this.stages = stages.ToArray();
        double end = 0;
        double propellant = 0;
        for (int index = 0; index < this.stages.Length; index++)
        {
            OrdnanceMotorStage stage = this.stages[index];
            if (!double.IsFinite(stage.DelayS) || stage.DelayS < 0 ||
                !double.IsFinite(stage.BurnTimeS) || stage.BurnTimeS <= 0 ||
                !double.IsFinite(stage.PropellantKg) || stage.PropellantKg <= 0 ||
                !double.IsFinite(stage.ThrustSeaLevelN) || stage.ThrustSeaLevelN < 0 ||
                !double.IsFinite(stage.ThrustVacuumN) || stage.ThrustVacuumN < stage.ThrustSeaLevelN ||
                !(stage.ThrustVacuumN > 0))
            {
                throw new ArgumentException("Motor stages need finite nonnegative delays and thrust with positive burn, propellant and vacuum thrust.", nameof(stages));
            }

            end = end + stage.DelayS + stage.BurnTimeS;
            propellant += stage.PropellantKg;
            if (!double.IsFinite(end) || !double.IsFinite(propellant))
            {
                throw new ArgumentException("The motor schedule must stay finite.", nameof(stages));
            }
        }

        TotalPropellantKg = propellant;
    }

    public ReadOnlySpan<OrdnanceMotorStage> Stages => stages;
    public double TotalPropellantKg { get; }
}

public enum GuidanceMode : byte { Pn = 0, Apn = 1 }

// Target track estimate consumed by the outer guidance law. It is not a ground-truth entity reference.
public readonly record struct OrdnanceTargetTrack(Vec3d PositionM, Vec3d VelocityMps, Vec3d AccelerationMps2,
    bool Valid);

// Outer PN/APN guidance and attitude/rate autopilot gains for the schema 3 guided ordnance.
public sealed class OrdnanceGuidance
{
    public const double TerminalSwitchTimeToGoS = 2.0;

    public OrdnanceGuidance(GuidanceMode mode, double navigationConstantLin, double maximumAccelerationMps2,
        double midcourseRateHz, double terminalRateHz, double attitudeGainPerS, double rateTimeConstantS,
        double tvcMaximumAngleRad, double tvcSlewRateRadPerS, double tvcLeverM)
    {
        if (mode is not (GuidanceMode.Pn or GuidanceMode.Apn))
        {
            throw new ArgumentException("Guidance mode must be pn or apn.", nameof(mode));
        }

        if (!Positive(navigationConstantLin))
        {
            throw new ArgumentOutOfRangeException(nameof(navigationConstantLin), "The navigation constant must be finite and positive.");
        }

        if (!Positive(maximumAccelerationMps2))
        {
            throw new ArgumentOutOfRangeException(nameof(maximumAccelerationMps2), "Maximum acceleration must be finite and positive.");
        }

        if (!double.IsFinite(midcourseRateHz) || midcourseRateHz < 20 || midcourseRateHz > 30)
        {
            throw new ArgumentOutOfRangeException(nameof(midcourseRateHz), "The midcourse guidance rate must be between 20 and 30 Hz.");
        }

        if (!double.IsFinite(terminalRateHz) || terminalRateHz < 50 || terminalRateHz > 100)
        {
            throw new ArgumentOutOfRangeException(nameof(terminalRateHz), "The terminal guidance rate must be between 50 and 100 Hz.");
        }

        if (!Positive(attitudeGainPerS))
        {
            throw new ArgumentOutOfRangeException(nameof(attitudeGainPerS), "Attitude gain must be finite and positive.");
        }

        if (!Positive(rateTimeConstantS))
        {
            throw new ArgumentOutOfRangeException(nameof(rateTimeConstantS), "Rate time constant must be finite and positive.");
        }

        if (!Positive(tvcMaximumAngleRad) || !(tvcMaximumAngleRad < Math.PI / 2))
        {
            throw new ArgumentOutOfRangeException(nameof(tvcMaximumAngleRad), "TVC maximum angle must be finite, positive and below a right angle.");
        }

        if (!Positive(tvcSlewRateRadPerS))
        {
            throw new ArgumentOutOfRangeException(nameof(tvcSlewRateRadPerS), "TVC slew rate must be finite and positive.");
        }

        if (!Positive(tvcLeverM))
        {
            throw new ArgumentOutOfRangeException(nameof(tvcLeverM), "TVC lever arm must be finite and positive.");
        }

        Mode = mode;
        NavigationConstantLin = navigationConstantLin;
        MaximumAccelerationMps2 = maximumAccelerationMps2;
        MidcourseRateHz = midcourseRateHz;
        TerminalRateHz = terminalRateHz;
        AttitudeGainPerS = attitudeGainPerS;
        RateTimeConstantS = rateTimeConstantS;
        TvcMaximumAngleRad = tvcMaximumAngleRad;
        TvcSlewRateRadPerS = tvcSlewRateRadPerS;
        TvcLeverM = tvcLeverM;
    }

    public GuidanceMode Mode { get; }
    public double NavigationConstantLin { get; }
    public double MaximumAccelerationMps2 { get; }
    public double MidcourseRateHz { get; }
    public double TerminalRateHz { get; }
    public double AttitudeGainPerS { get; }
    public double RateTimeConstantS { get; }
    public double TvcMaximumAngleRad { get; }
    public double TvcSlewRateRadPerS { get; }
    public double TvcLeverM { get; }

    private static bool Positive(double value) => double.IsFinite(value) && value > 0;
}

// Bounded body normal force, induced drag and fin steering for guided schema 3 ordnance.
public sealed class OrdnanceAerodynamics
{
    public OrdnanceAerodynamics(double cnAlphaPerRad, double cnMaxLin, double inducedDragLin,
        double cnDeltaPerRad, double finControlLimitRad, double finLeverM, double finSlewRateRadPerS)
    {
        if (!Nonnegative(cnAlphaPerRad))
        {
            throw new ArgumentOutOfRangeException(nameof(cnAlphaPerRad), "Normal-force slope must be finite and nonnegative.");
        }

        if (!Positive(cnMaxLin))
        {
            throw new ArgumentOutOfRangeException(nameof(cnMaxLin), "Maximum normal coefficient must be finite and positive.");
        }

        if (!Nonnegative(inducedDragLin))
        {
            throw new ArgumentOutOfRangeException(nameof(inducedDragLin), "Induced-drag multiplier must be finite and nonnegative.");
        }

        if (!Nonnegative(cnDeltaPerRad))
        {
            throw new ArgumentOutOfRangeException(nameof(cnDeltaPerRad), "Fin normal-force slope must be finite and nonnegative.");
        }

        if (!Positive(finControlLimitRad) || !(finControlLimitRad < Math.PI / 2))
        {
            throw new ArgumentOutOfRangeException(nameof(finControlLimitRad), "Fin limit must be finite, positive and below a right angle.");
        }

        if (!Positive(finLeverM))
        {
            throw new ArgumentOutOfRangeException(nameof(finLeverM), "Fin lever arm must be finite and positive.");
        }

        if (!Positive(finSlewRateRadPerS))
        {
            throw new ArgumentOutOfRangeException(nameof(finSlewRateRadPerS), "Fin slew rate must be finite and positive.");
        }

        CnAlphaPerRad = cnAlphaPerRad;
        CnMaxLin = cnMaxLin;
        InducedDragLin = inducedDragLin;
        CnDeltaPerRad = cnDeltaPerRad;
        FinControlLimitRad = finControlLimitRad;
        FinLeverM = finLeverM;
        FinSlewRateRadPerS = finSlewRateRadPerS;
    }

    public double CnAlphaPerRad { get; }
    public double CnMaxLin { get; }
    public double InducedDragLin { get; }
    public double CnDeltaPerRad { get; }
    public double FinControlLimitRad { get; }
    public double FinLeverM { get; }
    public double FinSlewRateRadPerS { get; }

    private static bool Positive(double value) => double.IsFinite(value) && value > 0;
    private static bool Nonnegative(double value) => double.IsFinite(value) && value >= 0;
}

// Axisymmetric rigid body. MassKg, inertia and motor propellant are the launch values. Body axes are FRD.
public sealed class OrdnanceDefinition
{
    public OrdnanceDefinition(double massKg, double inertiaAxialKgM2, double inertiaTransverseKgM2,
        double referenceAreaM2, double referenceLengthM, double cxKLin, OrdnanceDragCurve dragCurve,
        double distFromCmToStabM, Vec3d wdkLin, OrdnanceMotor? motor, OrdnanceGuidance? guidance = null,
        OrdnanceAerodynamics? aerodynamics = null)
    {
        ArgumentNullException.ThrowIfNull(dragCurve);
        if (!double.IsFinite(massKg) || massKg <= 0)
        {
            throw new ArgumentOutOfRangeException(nameof(massKg), "Launch mass must be finite and positive.");
        }

        if (!double.IsFinite(inertiaAxialKgM2) || inertiaAxialKgM2 <= 0 ||
            !double.IsFinite(inertiaTransverseKgM2) || inertiaTransverseKgM2 <= 0)
        {
            throw new ArgumentOutOfRangeException(nameof(inertiaAxialKgM2), "Each inertia must be finite and positive.");
        }

        if (!double.IsFinite(referenceAreaM2) || referenceAreaM2 <= 0 ||
            !double.IsFinite(referenceLengthM) || referenceLengthM <= 0)
        {
            throw new ArgumentOutOfRangeException(nameof(referenceAreaM2), "Reference area and length must be finite and positive.");
        }

        if (!double.IsFinite(cxKLin) || cxKLin < 0)
        {
            throw new ArgumentOutOfRangeException(nameof(cxKLin), "CxK must be finite and nonnegative.");
        }

        if (!double.IsFinite(distFromCmToStabM))
        {
            throw new ArgumentOutOfRangeException(nameof(distFromCmToStabM), "Distance to the aerodynamic center must be finite.");
        }

        if (!AtmosphereService.IsFinite(wdkLin) || wdkLin.X < 0 || wdkLin.Y < 0 || wdkLin.Z < 0)
        {
            throw new ArgumentOutOfRangeException(nameof(wdkLin), "WdK must be finite and nonnegative on every axis.");
        }

        double dryMassKg = massKg - (motor?.TotalPropellantKg ?? 0);
        if (!(dryMassKg > 0) || !double.IsFinite(dryMassKg))
        {
            throw new ArgumentException("Total motor propellant must leave a positive dry mass.", nameof(motor));
        }

        if (guidance is not null && motor is null)
        {
            throw new ArgumentException("Guidance needs a motor.", nameof(guidance));
        }

        if ((guidance is null) != (aerodynamics is null))
        {
            throw new ArgumentException("Guided ordnance requires both aerodynamics and guidance.", nameof(aerodynamics));
        }

        MassKg = massKg;
        InertiaAxialKgM2 = inertiaAxialKgM2;
        InertiaTransverseKgM2 = inertiaTransverseKgM2;
        ReferenceAreaM2 = referenceAreaM2;
        ReferenceLengthM = referenceLengthM;
        CxKLin = cxKLin;
        DragCurve = dragCurve;
        DistFromCmToStabM = distFromCmToStabM;
        WdkLin = wdkLin;
        Motor = motor;
        Guidance = guidance;
        Aerodynamics = aerodynamics;
    }

    public double MassKg { get; }
    public double InertiaAxialKgM2 { get; }
    public double InertiaTransverseKgM2 { get; }
    public double ReferenceAreaM2 { get; }
    public double ReferenceLengthM { get; }
    public double CxKLin { get; }
    public OrdnanceDragCurve DragCurve { get; }

    // Signed body-X distance from the CG to the aerodynamic center. Positive means the aerodynamic center is aft
    // of the CG: the point (-value, 0, 0) in body axes. Zero is neutral and negative is destabilizing.
    public double DistFromCmToStabM { get; }

    // Dimensionless 3-axis angular damping multipliers.
    public Vec3d WdkLin { get; }
    public OrdnanceMotor? Motor { get; }
    public OrdnanceGuidance? Guidance { get; }
    public OrdnanceAerodynamics? Aerodynamics { get; }
}

public readonly record struct OrdnanceState(Vec3d PositionM, Vec3d VelocityMps, Quatd BodyToWorld,
    Vec3d BodyRatesRadps)
{
    // Time since launch. The motor schedule and current mass are derived from it.
    public double ElapsedS { get; init; }

    // Guided state. Unguided schema 1 worlds keep these at their default values.
    public Vec3d CommandedAccelerationMps2 { get; init; }
    public double NextGuidanceTimeS { get; init; }
    public bool TvcInitialized { get; init; }
    public double TvcPitchRad { get; init; }
    public double TvcYawRad { get; init; }
    public bool FinInitialized { get; init; }
    public double FinPitchRad { get; init; }
    public double FinYawRad { get; init; }
    public bool TurnInLatched { get; init; }
}
