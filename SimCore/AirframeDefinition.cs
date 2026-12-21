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

// Surface travel about each axis, in radians of incidence at the surface.
public readonly record struct SurfaceLimits(double RollRad, double PitchRad, double YawRad);

// The span sets the height scale; the gain is the added lift fraction with the wing on the ground.
public readonly record struct GroundEffect(double SpanM, double LiftGainLin);

public sealed class AirframeDefinition
{
    public AirframeDefinition(double massKg, Vec3d inertiaKgM2, double maximumThrustN, AeroStation rightWing,
        AeroStation horizontalTail, AeroStation verticalTail, AeroStation fuselage,
        double horizontalTailLagS = 0, double verticalTailLagS = 0, double thrustLagS = 0,
        FuelSystem? fuel = null, ControlSystem? control = null,
        ThrustTable? thrustTable = null, double productXzKgM2 = 0, double fullProductXzKgM2 = 0,
        DualRegimePropulsion? dualRegimePropulsion = null, MachAeroCorrections? machCorrections = null)
    {
        ValidateBody(massKg, inertiaKgM2, maximumThrustN, thrustLagS, fuel, productXzKgM2, fullProductXzKgM2);
        ValidateFeatures(maximumThrustN, thrustLagS, fuel, thrustTable, null, dualRegimePropulsion, machCorrections);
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

        ProductXzKgM2 = productXzKgM2;
        FullProductXzKgM2 = fullProductXzKgM2;
        ThrustTable = thrustTable;
        DualRegimePropulsion = dualRegimePropulsion;
        MachCorrections = machCorrections;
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

    // A table-based airframe. It has no stations; their properties stay zero.
    public AirframeDefinition(double massKg, Vec3d inertiaKgM2, double maximumThrustN, AerodynamicTables aerodynamics,
        double thrustLagS = 0, FuelSystem? fuel = null, ControlSystem? control = null, ThrustTable? thrustTable = null,
        double productXzKgM2 = 0, double fullProductXzKgM2 = 0,
        DualRegimePropulsion? dualRegimePropulsion = null, MachAeroCorrections? machCorrections = null)
    {
        ArgumentNullException.ThrowIfNull(aerodynamics);
        ValidateBody(massKg, inertiaKgM2, maximumThrustN, thrustLagS, fuel, productXzKgM2, fullProductXzKgM2);
        ValidateFeatures(maximumThrustN, thrustLagS, fuel, thrustTable, aerodynamics, dualRegimePropulsion,
            machCorrections);
        Aerodynamics = aerodynamics;
        MassKg = massKg;
        InertiaKgM2 = inertiaKgM2;
        MaximumThrustN = maximumThrustN;
        ThrustLagS = thrustLagS;
        Fuel = fuel;
        Control = control;
        ThrustTable = thrustTable;
        DualRegimePropulsion = dualRegimePropulsion;
        MachCorrections = machCorrections;
        ProductXzKgM2 = productXzKgM2;
        FullProductXzKgM2 = fullProductXzKgM2;
    }

    // Wing-in-ground effect of a station airframe. Absent over a world without terrain.
    public GroundEffect? GroundEffect { get; private init; }

    internal LandingGear? Gear { get; private set; }

    internal AirframeDefinition WithGear(LandingGear gear)
    {
        if (!AtmosphereService.IsFinite(gear.Nose) || !AtmosphereService.IsFinite(gear.Main) ||
            gear.Nose.Y != 0 || gear.Main.Y <= 0 || gear.Nose.X <= gear.Main.X ||
            gear.Main.Z <= 0 || gear.Nose.Z <= 0 || !(gear.Spring > 0 && double.IsFinite(gear.Spring)) ||
            !(gear.Damping >= 0 && double.IsFinite(gear.Damping)) || !(gear.Mu > 0 && double.IsFinite(gear.Mu)) ||
            !(gear.SlipSpeed > 0 && double.IsFinite(gear.SlipSpeed)) ||
            !(gear.Area > 0 && double.IsFinite(gear.Area)) || !(gear.DeltaCd0 >= 0 && double.IsFinite(gear.DeltaCd0)))
        {
            throw new ArgumentException("Invalid landing gear geometry or coefficients.", nameof(gear));
        }

        var copy = (AirframeDefinition)MemberwiseClone();
        copy.Gear = gear;
        return copy;
    }

    public RcsProfile? Rcs { get; private set; }
    public System.Collections.Generic.IReadOnlyList<SensorMountSpec> SensorMounts { get; private set; } = Array.Empty<SensorMountSpec>();
    public RfTargetPropulsionKind PropulsionKind { get; private set; }
    /// <summary>Optional authored static thermal-source template emitted as blind EO/IR primitives.</summary>
    public ThermalSourceProfile? ThermalSource { get; private set; }

    internal AirframeDefinition WithPropulsionKind(RfTargetPropulsionKind propulsionKind)
    {
        if (!Enum.IsDefined(propulsionKind))
        {
            throw new ArgumentOutOfRangeException(nameof(propulsionKind));
        }

        var copy = (AirframeDefinition)MemberwiseClone();
        copy.PropulsionKind = propulsionKind;
        return copy;
    }

    internal AirframeDefinition WithRcs(in RcsProfile rcs)
    {
        RfDefinitionValidation.ValidateRcsProfile(in rcs);
        var copy = (AirframeDefinition)MemberwiseClone();
        copy.Rcs = rcs;
        return copy;
    }

    internal AirframeDefinition WithSensorMounts(SensorMountSpec[] mounts)
    {
        RfDefinitionValidation.ValidateSensorMountList(mounts);
        var copy = (AirframeDefinition)MemberwiseClone();
        copy.SensorMounts = Array.AsReadOnly(mounts);
        return copy;
    }

    internal AirframeDefinition WithThermalSource(in ThermalSourceProfile profile)
    {
        ThermalSignatureModel.ValidateProfile(in profile);
        var copy = (AirframeDefinition)MemberwiseClone();
        copy.ThermalSource = profile;
        return copy;
    }

    internal AirframeDefinition WithGroundEffect(GroundEffect effect)
    {
        if (Aerodynamics is not null || !double.IsFinite(effect.SpanM) || effect.SpanM <= 0 ||
            !(effect.LiftGainLin >= 0 && effect.LiftGainLin <= 1))
        {
            throw new ArgumentException("Ground effect needs a station airframe, a span and a lift gain from 0 to 1.",
                nameof(effect));
        }

        return new AirframeDefinition(MassKg, InertiaKgM2, MaximumThrustN, RightWing, HorizontalTail, VerticalTail,
            Fuselage, HorizontalTailLagS, VerticalTailLagS, ThrustLagS, Fuel, Control, ThrustTable, ProductXzKgM2,
            FullProductXzKgM2, DualRegimePropulsion, MachCorrections)
        {
            GroundEffect = effect,
            Gear = Gear,
            Rcs = Rcs,
            SensorMounts = SensorMounts,
            PropulsionKind = PropulsionKind,
        };
    }

    // Set for a table-based airframe, and then the only source of aerodynamic loads.
    public AerodynamicTables? Aerodynamics { get; }

    private static void ValidateBody(double massKg, Vec3d inertiaKgM2, double maximumThrustN, double thrustLagS,
        FuelSystem? fuel, double productXzKgM2, double fullProductXzKgM2)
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

        if (!ValidProduct(inertiaKgM2, productXzKgM2) ||
            (fuel is { } full ? !ValidProduct(full.FullInertiaKgM2, fullProductXzKgM2) : fullProductXzKgM2 != 0))
        {
            throw new ArgumentException("The product of inertia must be finite and leave the inertia positive definite.",
                nameof(productXzKgM2));
        }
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
    // Optional dual dry/afterburner engine. Legacy thrust, lag and fuel-flow slots are zero placeholders when set.
    public DualRegimePropulsion? DualRegimePropulsion { get; }
    public bool HasDualRegimePropulsion => DualRegimePropulsion is not null;
    // Optional whole-aircraft Mach AC shift / wave drag. Only table airframes carry these corrections.
    public MachAeroCorrections? MachCorrections { get; }
    public bool HasMachCorrections => MachCorrections is not null;

    // Integral of x*z over the mass in body axes. The inertia tensor element is its negative. The full-fuel value
    // applies only with a fuel system.
    public double ProductXzKgM2 { get; }
    public double FullProductXzKgM2 { get; }

    // What control laws and performance analysis may know about the aerodynamics, whatever their representation.
    public SurfaceLimits ControlLimits => Aerodynamics?.Limits ??
        new SurfaceLimits(RightWing.ControlLimitRad, HorizontalTail.ControlLimitRad, VerticalTail.ControlLimitRad);
    public double MaximumAlphaRad => Aerodynamics?.Alpha.MaximumRad ?? RightWing.IncidenceLimitRad;
    public double MinimumAlphaRad => Aerodynamics?.Alpha.MinimumRad ?? -RightWing.IncidenceLimitRad;

    // The same airframe with another pitch surface travel, for trimming beyond the real one.
    internal AirframeDefinition WithPitchLimit(double limitRad) => Aerodynamics is { } tables
        ? With(tables.WithPitchLimit(limitRad), MassKg, Control)
        : With(MassKg, HorizontalTail with { ControlLimitRad = limitRad }, Control);

    internal AirframeDefinition WithMass(double massKg) => Aerodynamics is { } tables
        ? With(tables, massKg, Control)
        : With(massKg, HorizontalTail, Control);

    internal AirframeDefinition WithoutControlSystem() => Aerodynamics is { } tables
        ? With(tables, MassKg, null)
        : With(MassKg, HorizontalTail, null);

    private AirframeDefinition With(AerodynamicTables tables, double massKg, ControlSystem? control) =>
        new(massKg, InertiaKgM2, MaximumThrustN, tables, ThrustLagS, Fuel, control, ThrustTable, ProductXzKgM2,
            FullProductXzKgM2, DualRegimePropulsion, MachCorrections)
        {
            Gear = Gear,
            Rcs = Rcs,
            SensorMounts = SensorMounts,
            PropulsionKind = PropulsionKind,
        };

    private AirframeDefinition With(double massKg, AeroStation horizontalTail, ControlSystem? control) =>
        new(massKg, InertiaKgM2, MaximumThrustN, RightWing, horizontalTail, VerticalTail, Fuselage,
            HorizontalTailLagS, VerticalTailLagS, ThrustLagS, Fuel, control, ThrustTable, ProductXzKgM2,
            FullProductXzKgM2, DualRegimePropulsion, MachCorrections)
        {
            GroundEffect = GroundEffect,
            Gear = Gear,
            Rcs = Rcs,
            SensorMounts = SensorMounts,
            PropulsionKind = PropulsionKind,
        };

    private static bool ValidProduct(Vec3d inertia, double product) =>
        double.IsFinite(product) && (product == 0 || inertia.X * inertia.Z > product * product);
    internal bool HasTailFlowLag => HorizontalTailLagS > 0 || VerticalTailLagS > 0;

    private static void ValidateFeatures(double maximumThrustN, double thrustLagS, FuelSystem? fuel,
        ThrustTable? thrustTable, AerodynamicTables? aerodynamics, DualRegimePropulsion? dual,
        MachAeroCorrections? mach)
    {
        if (dual is not null)
        {
            if (fuel is not { } tank || tank.CapacityKg <= 0 || tank.MaximumFlowKgPerS != 0 || maximumThrustN != 0 ||
                thrustLagS != 0 || thrustTable is not null)
            {
                throw new ArgumentException(
                    "Dual-regime propulsion requires a positive-capacity tank and zero legacy thrust, lag and fuel-flow slots.");
            }
        }
        else if (fuel is { } legacyTank && (maximumThrustN == 0 || legacyTank.MaximumFlowKgPerS == 0))
        {
            // Zero legacy thrust or fuel-flow slots are dual-regime placeholders and need the required engine
            // section. A fuel-less zero-thrust glider predates dual regime and keeps its legacy meaning.
            throw new ArgumentException(
                "Zero legacy thrust or fuel-flow slots require the required DualRegimePropulsion section.");
        }

        if (mach is null)
        {
            return;
        }

        if (aerodynamics is null)
        {
            throw new ArgumentException("Whole-aircraft Mach corrections require a table airframe.");
        }

        mach.ValidateCompatibility(aerodynamics);
    }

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
    internal DualRegimeState Engine { get; init; }
    internal ControlState Control { get; init; }
}

internal readonly record struct ThrustSample(bool Initialized, double ThrottleLin);

internal readonly record struct DualRegimeState(bool Initialized, double DryPowerFrac, double AbPowerFrac);

internal readonly record struct TailFlowSample(bool Initialized, double IncidenceRad);

internal readonly record struct TailFlowState(TailFlowSample Horizontal, TailFlowSample Vertical);
