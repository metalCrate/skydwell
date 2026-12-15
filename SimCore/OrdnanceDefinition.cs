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

// Axisymmetric rigid body. MassKg, inertia and motor propellant are the launch values. Body axes are FRD.
public sealed class OrdnanceDefinition
{
    public OrdnanceDefinition(double massKg, double inertiaAxialKgM2, double inertiaTransverseKgM2,
        double referenceAreaM2, double referenceLengthM, double cxKLin, OrdnanceDragCurve dragCurve,
        double distFromCmToStabM, Vec3d wdkLin, OrdnanceMotor? motor)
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
}

public readonly record struct OrdnanceState(Vec3d PositionM, Vec3d VelocityMps, Quatd BodyToWorld,
    Vec3d BodyRatesRadps)
{
    // Time since launch. The motor schedule and current mass are derived from it.
    public double ElapsedS { get; init; }
}
