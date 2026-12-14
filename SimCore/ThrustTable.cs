using System;

namespace SimCore;

// Dimensionless multipliers on maximum thrust over geometric altitude and Mach. Edge values hold outside the grid.
public sealed class ThrustTable
{
    private readonly double[] altitudesM;
    private readonly double[] machs;
    private readonly double[] multipliers;

    // Multipliers are stored by altitude row, then Mach column.
    public ThrustTable(ReadOnlySpan<double> altitudesM, ReadOnlySpan<double> machs, ReadOnlySpan<double> multipliers)
    {
        RequireAxis(altitudesM, nameof(altitudesM));
        RequireAxis(machs, nameof(machs));
        if (machs[0] < 0)
        {
            throw new ArgumentException("Mach breakpoints are nonnegative.", nameof(machs));
        }

        if (multipliers.Length != (long)altitudesM.Length * machs.Length)
        {
            throw new ArgumentException("The table needs one multiplier for every altitude and Mach pair.", nameof(multipliers));
        }

        foreach (double value in multipliers)
        {
            if (!double.IsFinite(value) || value < 0)
            {
                throw new ArgumentException("Thrust multipliers are finite and nonnegative.", nameof(multipliers));
            }
        }

        this.altitudesM = altitudesM.ToArray();
        this.machs = machs.ToArray();
        this.multipliers = multipliers.ToArray();
    }

    public ReadOnlySpan<double> AltitudesM => altitudesM;
    public ReadOnlySpan<double> Machs => machs;

    public double Evaluate(double altitudeM, double mach)
    {
        (int row, double rowWeight) = Locate(altitudesM, altitudeM);
        (int column, double columnWeight) = Locate(machs, mach);
        double lower = Blend((row * machs.Length) + column, columnWeight);
        double upper = Blend(((row + 1) * machs.Length) + column, columnWeight);
        return lower + ((upper - lower) * rowWeight);
    }

    private double Blend(int index, double weight) =>
        multipliers[index] + ((multipliers[index + 1] - multipliers[index]) * weight);

    private static (int Index, double Weight) Locate(double[] axis, double value)
    {
        int index = 0;
        while (index < axis.Length - 2 && value > axis[index + 1])
        {
            index++;
        }

        return (index, Math.Clamp((value - axis[index]) / (axis[index + 1] - axis[index]), 0, 1));
    }

    private static void RequireAxis(ReadOnlySpan<double> axis, string name)
    {
        if (axis.Length < 2)
        {
            throw new ArgumentException("A table axis needs at least two breakpoints.", name);
        }

        for (int index = 0; index < axis.Length; index++)
        {
            if (!double.IsFinite(axis[index]) || (index > 0 && axis[index] <= axis[index - 1]))
            {
                throw new ArgumentException("Breakpoints are finite and strictly increasing.", name);
            }
        }
    }
}
