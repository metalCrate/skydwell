using System;

namespace SimCore;

public readonly record struct DlzRangeBracket(double RMinM, double RNeM, double RMaxM);

public sealed class DlzTable
{
    public const int MaxCells = 500_000;

    private readonly double[] launchAltitudesM;
    private readonly double[] launchMachs;
    private readonly double[] targetAltitudesM;
    private readonly double[] targetMachs;
    private readonly double[] targetAspectsRad;
    private readonly DlzRangeBracket[] cells;

    private readonly int s3;
    private readonly int s2;
    private readonly int s1;
    private readonly int s0;

    public DlzTable(
        ReadOnlySpan<double> launchAltitudesM,
        ReadOnlySpan<double> launchMachs,
        ReadOnlySpan<double> targetAltitudesM,
        ReadOnlySpan<double> targetMachs,
        ReadOnlySpan<double> targetAspectsRad,
        ReadOnlySpan<DlzRangeBracket> cells)
    {
        this.launchAltitudesM = ValidateAxis(launchAltitudesM, nameof(launchAltitudesM), double.NegativeInfinity, double.PositiveInfinity);
        this.launchMachs = ValidateAxis(launchMachs, nameof(launchMachs), 0.0, double.PositiveInfinity);
        this.targetAltitudesM = ValidateAxis(targetAltitudesM, nameof(targetAltitudesM), double.NegativeInfinity, double.PositiveInfinity);
        this.targetMachs = ValidateAxis(targetMachs, nameof(targetMachs), 0.0, double.PositiveInfinity);
        this.targetAspectsRad = ValidateAxis(targetAspectsRad, nameof(targetAspectsRad), 0.0, Math.PI);

        long expectedCount;
        try
        {
            expectedCount = checked((long)this.launchAltitudesM.Length *
                                    this.launchMachs.Length *
                                    this.targetAltitudesM.Length *
                                    this.targetMachs.Length *
                                    this.targetAspectsRad.Length);
        }
        catch (OverflowException ex)
        {
            throw new ArgumentException("DLZ grid dimensions overflow supported size.", nameof(cells), ex);
        }

        if (expectedCount != cells.Length)
        {
            throw new ArgumentException("DLZ cell count does not match axis product.", nameof(cells));
        }

        var validatedCells = new DlzRangeBracket[cells.Length];
        for (int i = 0; i < cells.Length; i++)
        {
            DlzRangeBracket b = cells[i];
            if (!double.IsFinite(b.RMinM) || !double.IsFinite(b.RNeM) || !double.IsFinite(b.RMaxM) ||
                b.RMinM < 0 || b.RMinM > b.RNeM || b.RNeM > b.RMaxM)
            {
                throw new ArgumentException("DLZ range brackets must be finite and satisfy 0 <= RMinM <= RNeM <= RMaxM.", nameof(cells));
            }

            validatedCells[i] = b;
        }

        this.cells = validatedCells;
        checked
        {
            s3 = this.targetAspectsRad.Length;
            s2 = this.targetMachs.Length * s3;
            s1 = this.targetAltitudesM.Length * s2;
            s0 = this.launchMachs.Length * s1;
        }
    }

    public ReadOnlySpan<double> LaunchAltitudesM => launchAltitudesM;
    public ReadOnlySpan<double> LaunchMachs => launchMachs;
    public ReadOnlySpan<double> TargetAltitudesM => targetAltitudesM;
    public ReadOnlySpan<double> TargetMachs => targetMachs;
    public ReadOnlySpan<double> TargetAspectsRad => targetAspectsRad;
    public ReadOnlySpan<DlzRangeBracket> Cells => cells;

    public DlzRangeBracket Evaluate(
        double launchAltM,
        double launchMach,
        double targetAltM,
        double targetMach,
        double targetAspectRad)
    {
        if (!double.IsFinite(launchAltM) || !double.IsFinite(launchMach) ||
            !double.IsFinite(targetAltM) || !double.IsFinite(targetMach) ||
            !double.IsFinite(targetAspectRad))
        {
            throw new ArgumentOutOfRangeException(nameof(launchAltM), "DLZ query coordinates must be finite.");
        }

        Locate(launchAltitudesM, launchAltM, out int i0, out double t0);
        Locate(launchMachs, launchMach, out int i1, out double t1);
        Locate(targetAltitudesM, targetAltM, out int i2, out double t2);
        Locate(targetMachs, targetMach, out int i3, out double t3);
        Locate(targetAspectsRad, targetAspectRad, out int i4, out double t4);

        double rMin = 0;
        double rNe = 0;
        double rMax = 0;

        for (int mask = 0; mask < 32; mask++)
        {
            int c0 = i0 + ((mask >> 4) & 1);
            int c1 = i1 + ((mask >> 3) & 1);
            int c2 = i2 + ((mask >> 2) & 1);
            int c3 = i3 + ((mask >> 1) & 1);
            int c4 = i4 + (mask & 1);

            double w = ((mask & 16) != 0 ? t0 : 1.0 - t0) *
                       ((mask & 8) != 0 ? t1 : 1.0 - t1) *
                       ((mask & 4) != 0 ? t2 : 1.0 - t2) *
                       ((mask & 2) != 0 ? t3 : 1.0 - t3) *
                       ((mask & 1) != 0 ? t4 : 1.0 - t4);

            int flat = c0 * s0 + c1 * s1 + c2 * s2 + c3 * s3 + c4;
            DlzRangeBracket cell = cells[flat];
            rMin += w * cell.RMinM;
            rNe += w * cell.RNeM;
            rMax += w * cell.RMaxM;
        }

        return new DlzRangeBracket(rMin, rNe, rMax);
    }

    private static void Locate(double[] axis, double value, out int index, out double fraction)
    {
        if (value <= axis[0])
        {
            index = 0;
            fraction = 0.0;
            return;
        }

        int last = axis.Length - 1;
        if (value >= axis[last])
        {
            index = last - 1;
            fraction = 1.0;
            return;
        }

        for (int i = 1; i < axis.Length; i++)
        {
            if (value <= axis[i])
            {
                index = i - 1;
                fraction = (value - axis[i - 1]) / (axis[i] - axis[i - 1]);
                return;
            }
        }

        index = last - 1;
        fraction = 1.0;
    }

    private static double[] ValidateAxis(ReadOnlySpan<double> axis, string name, double minAllowed, double maxAllowed)
    {
        if (axis.Length < 2)
        {
            throw new ArgumentException("DLZ axis requires at least two breakpoints.", name);
        }

        var copy = new double[axis.Length];
        double previous = double.NegativeInfinity;
        for (int i = 0; i < axis.Length; i++)
        {
            double v = axis[i];
            if (!double.IsFinite(v) || v < minAllowed || v > maxAllowed || v <= previous)
            {
                throw new ArgumentException("DLZ axis values must be finite, within bounds, and strictly increasing.", name);
            }

            copy[i] = v;
            previous = v;
        }

        return copy;
    }
}
