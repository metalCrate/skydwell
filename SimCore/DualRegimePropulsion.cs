using System;

namespace SimCore;

// Optional dual-regime dry/afterburner engine with flight-condition thrust and TSFC tables.
// Tables are indexed by altitude row, then Mach column. Thrust is in newtons and TSFC is in
// kg/(N*s); 1 kg/(N*h) = 1/3600 kg/(N*s).
public sealed class DualRegimePropulsion
{
    public const double KgPerNewtonHourToKgPerNewtonSecond = 1.0 / 3600.0;

    private readonly double[] altitudesM;
    private readonly double[] machs;
    private readonly double[] dryIdleThrustN;
    private readonly double[] dryMilThrustN;
    private readonly double[] tsfcDryKgPerNs;
    private readonly double[] abMaxThrustN;
    private readonly double[] tsfcAbTotalKgPerNs;

    public DualRegimePropulsion(double milThrottle, double abMinFraction,
        double dryLagUpS, double dryLagDownS, double abLagUpS, double abLagDownS,
        ReadOnlySpan<double> altitudesM, ReadOnlySpan<double> machs,
        ReadOnlySpan<double> dryIdleThrustN, ReadOnlySpan<double> dryMilThrustN,
        ReadOnlySpan<double> tsfcDryKgPerNs, ReadOnlySpan<double> abMaxThrustN = default,
        ReadOnlySpan<double> tsfcAbTotalKgPerNs = default)
    {
        if (!double.IsFinite(milThrottle) || milThrottle <= 0 || milThrottle > 1)
        {
            throw new ArgumentOutOfRangeException(nameof(milThrottle), "mil_throttle must be finite and in (0, 1].");
        }

        if (!double.IsFinite(abMinFraction) || abMinFraction < 0 || abMinFraction > 1)
        {
            throw new ArgumentOutOfRangeException(nameof(abMinFraction), "ab_min_fraction must be finite and in [0, 1].");
        }

        double[] lags = [dryLagUpS, dryLagDownS, abLagUpS, abLagDownS];
        foreach (double lag in lags)
        {
            if (!double.IsFinite(lag) || lag < 0)
            {
                throw new ArgumentOutOfRangeException(nameof(dryLagUpS), "Dual-regime lag time constants must be finite and nonnegative.");
            }
        }

        bool hasAb = milThrottle < 1.0;
        if (!hasAb)
        {
            if (abMinFraction != 0.0)
            {
                throw new ArgumentException("ab_min_fraction must be zero when mil_throttle is 1.", nameof(abMinFraction));
            }

            if (!abMaxThrustN.IsEmpty || !tsfcAbTotalKgPerNs.IsEmpty)
            {
                throw new ArgumentException("Afterburner tables are forbidden when mil_throttle is 1.", nameof(abMaxThrustN));
            }
        }
        else if (abMaxThrustN.IsEmpty || tsfcAbTotalKgPerNs.IsEmpty)
        {
            throw new ArgumentException("Afterburner tables are required when mil_throttle is below 1.", nameof(abMaxThrustN));
        }

        RequireAxis(altitudesM, nameof(altitudesM));
        RequireAxis(machs, nameof(machs));
        if (machs[0] < 0)
        {
            throw new ArgumentException("Mach breakpoints are nonnegative.", nameof(machs));
        }

        long count = (long)altitudesM.Length * machs.Length;
        if (count > int.MaxValue || dryIdleThrustN.Length != count || dryMilThrustN.Length != count ||
            tsfcDryKgPerNs.Length != count ||
            (hasAb && (abMaxThrustN.Length != count || tsfcAbTotalKgPerNs.Length != count)) ||
            (!hasAb && (!abMaxThrustN.IsEmpty || !tsfcAbTotalKgPerNs.IsEmpty)))
        {
            throw new ArgumentException("Every engine table needs one value for each altitude and Mach knot.", nameof(dryIdleThrustN));
        }

        for (int index = 0; index < (int)count; index++)
        {
            double idle = dryIdleThrustN[index];
            double mil = dryMilThrustN[index];
            double tsfcDry = tsfcDryKgPerNs[index];
            if (!double.IsFinite(idle) || idle < 0)
            {
                throw new ArgumentException("Idle thrust must be finite and nonnegative at every knot.", nameof(dryIdleThrustN));
            }

            if (!double.IsFinite(mil) || !(mil > idle))
            {
                throw new ArgumentException("Military thrust must be finite and strictly greater than idle thrust at every knot.",
                    nameof(dryMilThrustN));
            }

            if (!double.IsFinite(tsfcDry) || !(tsfcDry > 0))
            {
                throw new ArgumentException("Dry TSFC must be finite and positive at every knot.", nameof(tsfcDryKgPerNs));
            }

            if (!hasAb)
            {
                continue;
            }

            double abMax = abMaxThrustN[index];
            double tsfcAb = tsfcAbTotalKgPerNs[index];
            if (!double.IsFinite(abMax) || !(abMax > mil))
            {
                throw new ArgumentException("Maximum afterburner thrust must be finite and strictly greater than military thrust at every knot.",
                    nameof(abMaxThrustN));
            }

            if (!double.IsFinite(tsfcAb) || !(tsfcAb > 0))
            {
                throw new ArgumentException("Afterburner TSFC must be finite and positive at every knot.", nameof(tsfcAbTotalKgPerNs));
            }

            if (tsfcAb < tsfcDry)
            {
                throw new ArgumentException("Afterburner TSFC must be at least dry TSFC at every knot.", nameof(tsfcAbTotalKgPerNs));
            }
        }

        this.altitudesM = altitudesM.ToArray();
        this.machs = machs.ToArray();
        this.dryIdleThrustN = dryIdleThrustN.ToArray();
        this.dryMilThrustN = dryMilThrustN.ToArray();
        this.tsfcDryKgPerNs = tsfcDryKgPerNs.ToArray();
        this.abMaxThrustN = hasAb ? abMaxThrustN.ToArray() : [];
        this.tsfcAbTotalKgPerNs = hasAb ? tsfcAbTotalKgPerNs.ToArray() : [];
        MilThrottle = milThrottle;
        AbMinFraction = abMinFraction;
        DryLagUpS = dryLagUpS;
        DryLagDownS = dryLagDownS;
        AbLagUpS = abLagUpS;
        AbLagDownS = abLagDownS;
        HasAfterburnerTables = hasAb;
    }

    public double MilThrottle { get; }
    public double AbMinFraction { get; }
    public double DryLagUpS { get; }
    public double DryLagDownS { get; }
    public double AbLagUpS { get; }
    public double AbLagDownS { get; }
    public bool HasAfterburnerTables { get; }
    public ReadOnlySpan<double> AltitudesM => altitudesM;
    public ReadOnlySpan<double> Machs => machs;
    public ReadOnlySpan<double> DryIdleThrustN => dryIdleThrustN;
    public ReadOnlySpan<double> DryMilThrustN => dryMilThrustN;
    public ReadOnlySpan<double> TsfcDryKgPerNs => tsfcDryKgPerNs;
    public ReadOnlySpan<double> AbMaxThrustN => abMaxThrustN;
    public ReadOnlySpan<double> TsfcAbTotalKgPerNs => tsfcAbTotalKgPerNs;

    // Single-valued throttle split. u <= u_mil is dry power, u > u_mil adds afterburner; no hysteresis.
    public void CommandFractions(double throttle, out double dryCmd, out double abCmd)
    {
        double u = Math.Clamp(throttle, 0.0, 1.0);
        if (u <= MilThrottle)
        {
            dryCmd = u / MilThrottle;
            abCmd = 0.0;
            return;
        }

        dryCmd = 1.0;
        abCmd = HasAfterburnerTables
            ? AbMinFraction + ((1.0 - AbMinFraction) * (u - MilThrottle) / (1.0 - MilThrottle))
            : 0.0;
    }

    // One shared bilinear lookup over the identical grids of all five engine tables.
    public void Sample(double altitudeM, double mach, out double idleThrustN, out double milThrustN,
        out double tsfcDry, out double abMaxThrustN, out double tsfcAbTotal)
    {
        (int row, double rowWeight) = Locate(altitudesM, altitudeM);
        (int column, double columnWeight) = Locate(machs, mach);
        int index = (row * machs.Length) + column;
        idleThrustN = Blend(dryIdleThrustN, index, machs.Length, columnWeight, rowWeight);
        milThrustN = Blend(dryMilThrustN, index, machs.Length, columnWeight, rowWeight);
        tsfcDry = Blend(tsfcDryKgPerNs, index, machs.Length, columnWeight, rowWeight);
        if (HasAfterburnerTables)
        {
            abMaxThrustN = Blend(this.abMaxThrustN, index, machs.Length, columnWeight, rowWeight);
            tsfcAbTotal = Blend(tsfcAbTotalKgPerNs, index, machs.Length, columnWeight, rowWeight);
        }
        else
        {
            abMaxThrustN = milThrustN;
            tsfcAbTotal = tsfcDry;
        }
    }

    public double DryThrustN(double altitudeM, double mach, double dryFrac)
    {
        Sample(altitudeM, mach, out double idle, out double mil, out _, out _, out _);
        double dry = Math.Clamp(dryFrac, 0.0, 1.0);
        return idle + (dry * (mil - idle));
    }

    public double AbThrustN(double altitudeM, double mach, double abFrac)
    {
        if (!HasAfterburnerTables)
        {
            return 0.0;
        }

        Sample(altitudeM, mach, out _, out double mil, out _, out double abMax, out _);
        double ab = Math.Clamp(abFrac, 0.0, 1.0);
        return ab * (abMax - mil);
    }

    public double ThrustN(double altitudeM, double mach, double dryFrac, double abFrac)
    {
        Sample(altitudeM, mach, out double idle, out double mil, out _, out double abMax, out _);
        double dry = idle + (Math.Clamp(dryFrac, 0.0, 1.0) * (mil - idle));
        double ab = HasAfterburnerTables ? Math.Clamp(abFrac, 0.0, 1.0) * (abMax - mil) : 0.0;
        return dry + ab;
    }

    // Actual mass flow from the same shared sample and post-lag fractions:
    // mdot = TSFC_dry*T_dry + f_ab*(TSFC_ab_total*T_ab_max - TSFC_dry*T_mil).
    public double MassFlowKgPerS(double altitudeM, double mach, double dryFrac, double abFrac)
    {
        Sample(altitudeM, mach, out double idle, out double mil, out double tsfcDry, out double abMax, out double tsfcAb);
        double dry = idle + (Math.Clamp(dryFrac, 0.0, 1.0) * (mil - idle));
        double ab = HasAfterburnerTables ? Math.Clamp(abFrac, 0.0, 1.0) : 0.0;
        return (tsfcDry * dry) + (ab * ((tsfcAb * abMax) - (tsfcDry * mil)));
    }

    private static double Blend(double[] values, int index, int columns, double columnWeight, double rowWeight)
    {
        double lower = values[index] + ((values[index + 1] - values[index]) * columnWeight);
        int below = index + columns;
        double upper = values[below] + ((values[below + 1] - values[below]) * columnWeight);
        return lower + ((upper - lower) * rowWeight);
    }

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
