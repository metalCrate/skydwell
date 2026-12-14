using System;

namespace SimCore;

public readonly record struct StallPolar(double PlateauIncidenceRad, double ResidualLiftFraction, double DragRiseLin);

public readonly record struct MachKnot(double Mach, double LiftMultiplierLin, double WaveDragLin);

public sealed class MachPolar
{
    private readonly MachKnot[] knots;

    public MachPolar(ReadOnlySpan<MachKnot> knots)
    {
        if (knots.Length < 2)
        {
            throw new ArgumentException("A Mach polar requires at least two knots.", nameof(knots));
        }

        this.knots = knots.ToArray();
        double previous = -1;
        foreach (MachKnot knot in this.knots)
        {
            if (!(knot.Mach >= 0 && knot.Mach > previous) || !double.IsFinite(knot.Mach) ||
                !double.IsFinite(knot.LiftMultiplierLin) || knot.LiftMultiplierLin < 0 ||
                !double.IsFinite(knot.WaveDragLin) || knot.WaveDragLin < 0)
            {
                throw new ArgumentException("Mach knots must be finite, nonnegative, and strictly ordered.", nameof(knots));
            }

            previous = knot.Mach;
        }
    }

    internal (double LiftMultiplier, double WaveDrag) Sample(double mach)
    {
        int lower = 0;
        int upper = knots.Length - 1;
        if (mach <= knots[lower].Mach)
        {
            return (knots[lower].LiftMultiplierLin, knots[lower].WaveDragLin);
        }

        if (mach >= knots[upper].Mach)
        {
            return (knots[upper].LiftMultiplierLin, knots[upper].WaveDragLin);
        }

        while (upper - lower > 1)
        {
            int midpoint = lower + (upper - lower) / 2;
            if (mach < knots[midpoint].Mach)
            {
                upper = midpoint;
            }
            else
            {
                lower = midpoint;
            }
        }

        MachKnot a = knots[lower];
        MachKnot b = knots[upper];
        double t = (mach - a.Mach) / (b.Mach - a.Mach);
        return (double.Lerp(a.LiftMultiplierLin, b.LiftMultiplierLin, t),
            double.Lerp(a.WaveDragLin, b.WaveDragLin, t));
    }
}

// Induced is the part of Drag that comes from lift.
internal readonly record struct PolarCoefficients(double Lift, double Drag, double Induced);

internal static class StationPolar
{
    internal static PolarCoefficients Evaluate(in AeroStation station, double effectiveIncidenceRad, double mach)
    {
        double angle = Math.Clamp(effectiveIncidenceRad, -station.IncidenceLimitRad, station.IncidenceLimitRad);
        double increment = station.LiftSlopePerRad * angle;
        double waveDrag = 0;
        if (station.Mach is not null)
        {
            (double liftMultiplier, waveDrag) = station.Mach.Sample(mach);
            increment *= liftMultiplier;
        }

        double lift = station.LiftZeroLin + increment;
        double stallDrag = 0;
        if (station.Stall is StallPolar stall && Math.Abs(effectiveIncidenceRad) > station.IncidenceLimitRad)
        {
            double progress = Math.Min(1, (Math.Abs(effectiveIncidenceRad) - station.IncidenceLimitRad) /
                (stall.PlateauIncidenceRad - station.IncidenceLimitRad));
            lift *= double.Lerp(1, stall.ResidualLiftFraction, progress);
            increment = lift - station.LiftZeroLin;
            stallDrag = stall.DragRiseLin * progress * progress;
        }

        double induced = station.TotalLiftInducedDrag ? lift : increment;
        double inducedDrag = station.InducedDragLin * induced * induced;
        double drag = station.DragZeroLin + inducedDrag;
        return new PolarCoefficients(lift, drag + waveDrag + stallDrag, inducedDrag);
    }
}
