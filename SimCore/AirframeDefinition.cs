using System;
using SimCore.Contracts;

namespace SimCore;

public readonly record struct AeroStation(Vec3d OffsetM, double AreaM2, double LiftZeroLin,
    double LiftSlopePerRad, double DragZeroLin, double InducedDragLin, double IncidenceLimitRad,
    double ControlLimitRad)
{
    public StallPolar? Stall { get; init; }
    public MachPolar? Mach { get; init; }

    // Induced drag follows the total lift coefficient instead of the lift added to LiftZeroLin.
    public bool TotalLiftInducedDrag { get; init; }
}

// Mass and inertia of the airframe are the empty values when it carries fuel. The CG moves along body X.
public readonly record struct FuelSystem(double CapacityKg, double MaximumFlowKgPerS, Vec3d FullInertiaKgM2,
    double FullCgShiftXM);

public sealed class AirframeDefinition
{
    public AirframeDefinition(double massKg, Vec3d inertiaKgM2, double maximumThrustN, AeroStation rightWing,
        AeroStation horizontalTail, AeroStation verticalTail, AeroStation fuselage,
        double horizontalTailLagS = 0, double verticalTailLagS = 0, double thrustLagS = 0,
        FuelSystem? fuel = null, ControlSystem? control = null,
        ThrustTable? thrustTable = null)
    {
        if (!double.IsFinite(massKg) || massKg <= 0 ||
            !AtmosphereService.IsFinite(inertiaKgM2) || inertiaKgM2.X <= 0 ||
            inertiaKgM2.Y <= 0 || inertiaKgM2.Z <= 0)
        {
            throw new ArgumentOutOfRangeException(nameof(massKg), "Mass and each principal inertia must be finite and positive.");
        }

        if (!double.IsFinite(maximumThrustN) || maximumThrustN < 0)
        {
            throw new ArgumentOutOfRangeException(nameof(maximumThrustN));
        }

        ValidateStation(rightWing, nameof(rightWing));
        ValidateStation(horizontalTail, nameof(horizontalTail));
        ValidateStation(verticalTail, nameof(verticalTail));
        ValidateStation(fuselage, nameof(fuselage));
        if (rightWing.OffsetM.Y <= 0 || horizontalTail.OffsetM.Y != 0 ||
            verticalTail.OffsetM.Y != 0 || fuselage.OffsetM.Y != 0)
        {
            throw new ArgumentException("The right wing must have positive Y and the other definitions must lie on the centerline.");
        }

        if (fuselage.LiftZeroLin != 0 || fuselage.LiftSlopePerRad != 0 || fuselage.InducedDragLin != 0 ||
            fuselage.IncidenceLimitRad != 0 || fuselage.ControlLimitRad != 0 || fuselage.Stall is not null)
        {
            throw new ArgumentException("The fuselage station supports parasitic drag only.", nameof(fuselage));
        }

        ArgumentOutOfRangeException.ThrowIfNegative(horizontalTailLagS);
        ArgumentOutOfRangeException.ThrowIfNegative(verticalTailLagS);
        if (!double.IsFinite(horizontalTailLagS) || !double.IsFinite(verticalTailLagS))
        {
            throw new ArgumentException("Tail airflow time constants must be finite.");
        }

        if (!double.IsFinite(thrustLagS) || thrustLagS < 0)
        {
            throw new ArgumentOutOfRangeException(nameof(thrustLagS), "The thrust time constant must be finite and nonnegative.");
        }

        if (fuel is { } tank && (!double.IsFinite(tank.CapacityKg) || tank.CapacityKg <= 0 ||
            !double.IsFinite(tank.MaximumFlowKgPerS) || tank.MaximumFlowKgPerS < 0 ||
            !AtmosphereService.IsFinite(tank.FullInertiaKgM2) || tank.FullInertiaKgM2.X <= 0 ||
            tank.FullInertiaKgM2.Y <= 0 || tank.FullInertiaKgM2.Z <= 0 || !double.IsFinite(tank.FullCgShiftXM)))
        {
            throw new ArgumentException("Fuel values must be finite and within their configured domains.", nameof(fuel));
        }

        ThrustTable = thrustTable;
        Control = control;
        Fuel = fuel;
        ThrustLagS = thrustLagS;
        HorizontalTailLagS = horizontalTailLagS;
        VerticalTailLagS = verticalTailLagS;
        MassKg = massKg;
        InertiaKgM2 = inertiaKgM2;
        MaximumThrustN = maximumThrustN;
        RightWing = rightWing;
        Vec3d rightOffset = rightWing.OffsetM;
        LeftWing = rightWing with { OffsetM = new Vec3d(rightOffset.X, -rightOffset.Y, rightOffset.Z) };
        HorizontalTail = horizontalTail;
        VerticalTail = verticalTail;
        Fuselage = fuselage;
    }

    public double MassKg { get; }
    public Vec3d InertiaKgM2 { get; }
    public double MaximumThrustN { get; }
    public AeroStation RightWing { get; }
    public AeroStation LeftWing { get; }
    public AeroStation HorizontalTail { get; }
    public AeroStation VerticalTail { get; }
    public AeroStation Fuselage { get; }
    public double HorizontalTailLagS { get; }
    public double VerticalTailLagS { get; }
    public double ThrustLagS { get; }
    public FuelSystem? Fuel { get; }
    public ControlSystem? Control { get; }
    public ThrustTable? ThrustTable { get; }
    internal bool HasTailFlowLag => HorizontalTailLagS > 0 || VerticalTailLagS > 0;

    private static void ValidateStation(AeroStation station, string name)
    {
        if (!AtmosphereService.IsFinite(station.OffsetM) || !double.IsFinite(station.AreaM2) || station.AreaM2 <= 0 ||
            !double.IsFinite(station.LiftZeroLin) || !double.IsFinite(station.LiftSlopePerRad) ||
            !double.IsFinite(station.DragZeroLin) || !double.IsFinite(station.InducedDragLin) ||
            !(station.IncidenceLimitRad >= 0 && station.IncidenceLimitRad <= Math.PI / 2) ||
            !(station.ControlLimitRad >= 0 && station.ControlLimitRad <= Math.PI / 2) ||
            station.LiftSlopePerRad < 0 || station.DragZeroLin < 0 || station.InducedDragLin < 0)
        {
            throw new ArgumentException("Station values must be finite and within their configured domains.", name);
        }

        if (station.Stall is StallPolar stall &&
            (!(stall.PlateauIncidenceRad > station.IncidenceLimitRad && stall.PlateauIncidenceRad <= Math.PI / 2) ||
            !(stall.ResidualLiftFraction >= 0 && stall.ResidualLiftFraction <= 1) ||
            !double.IsFinite(stall.DragRiseLin) || stall.DragRiseLin < 0))
        {
            throw new ArgumentException("Stall limits and coefficients must be finite and within their configured domains.", name);
        }
    }
}

public readonly record struct FlightState(Vec3d PositionM, Vec3d VelocityMps, Quatd BodyToWorld, Vec3d BodyRatesRadps)
{
    // Fuel used since full tanks. Zero on an airframe without a fuel system.
    public double FuelBurnedKg { get; init; }
    internal TailFlowState TailFlow { get; init; }
    internal ThrustSample Thrust { get; init; }
    internal ControlState Control { get; init; }
}

internal readonly record struct ThrustSample(bool Initialized, double ThrottleLin);

internal readonly record struct TailFlowSample(bool Initialized, double IncidenceRad);

internal readonly record struct TailFlowState(TailFlowSample Horizontal, TailFlowSample Vertical);
