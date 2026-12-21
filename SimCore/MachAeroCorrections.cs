using System;

namespace SimCore;

// Optional whole-aircraft Mach corrections evaluated after the base aerodynamic tables sum.
// Mach is densely tabulated at 0.05 spacing across at least [0.80, 1.25]. C0 piecewise-linear
// interpolation holds the edge values outside a grid.
public sealed class MachAeroCorrections
{
    private const double DenseMachStart = 0.80;
    private const double DenseMachEnd = 1.25;
    private const double DenseMachStep = 0.05;
    private const double DensityTolerance = 1e-9;

    private readonly double[] acMachs;
    private readonly double[] deltaXAcMac;
    private readonly double[] deltaCm0;
    private readonly double[] waveMachs;
    private readonly double[] waveCls;
    private readonly double[] deltaCdWave;

    public MachAeroCorrections(ReadOnlySpan<double> acMachs, ReadOnlySpan<double> deltaXAcMac, ReadOnlySpan<double> deltaCm0,
        ReadOnlySpan<double> waveMachs, ReadOnlySpan<double> waveCls, ReadOnlySpan<double> deltaCdWave,
        bool allowMachTermStacking = false)
    {
        bool hasAc = !acMachs.IsEmpty;
        bool hasWave = !waveMachs.IsEmpty;
        if (!hasAc && !hasWave)
        {
            throw new ArgumentException("Mach corrections need an AC shift or wave-drag block.", nameof(acMachs));
        }

        if (hasAc)
        {
            RequireDenseMach(acMachs, nameof(acMachs));
            if (deltaXAcMac.Length != acMachs.Length || deltaCm0.Length != acMachs.Length)
            {
                throw new ArgumentException("Every AC-shift knot needs one x_ac shift and one Cm0 increment.", nameof(deltaXAcMac));
            }

            RequireFinite(deltaXAcMac, nameof(deltaXAcMac));
            RequireFinite(deltaCm0, nameof(deltaCm0));
            this.acMachs = acMachs.ToArray();
            this.deltaXAcMac = deltaXAcMac.ToArray();
            this.deltaCm0 = deltaCm0.ToArray();
        }
        else
        {
            if (!deltaXAcMac.IsEmpty || !deltaCm0.IsEmpty)
            {
                throw new ArgumentException("AC-shift values require AC-shift Mach knots.", nameof(deltaXAcMac));
            }

            this.acMachs = [];
            this.deltaXAcMac = [];
            this.deltaCm0 = [];
        }

        if (hasWave)
        {
            RequireDenseMach(waveMachs, nameof(waveMachs));
            RequireClAxis(waveCls);
            long count = (long)waveMachs.Length * waveCls.Length;
            if (count > int.MaxValue || deltaCdWave.Length != count)
            {
                throw new ArgumentException("Wave drag needs one value for every Mach and lift-coefficient knot.", nameof(deltaCdWave));
            }

            foreach (double value in deltaCdWave)
            {
                if (!double.IsFinite(value) || value < 0)
                {
                    throw new ArgumentException("Wave-drag increments must be finite and nonnegative.", nameof(deltaCdWave));
                }
            }

            this.waveMachs = waveMachs.ToArray();
            this.waveCls = waveCls.ToArray();
            this.deltaCdWave = deltaCdWave.ToArray();
        }
        else
        {
            if (!waveCls.IsEmpty || !deltaCdWave.IsEmpty)
            {
                throw new ArgumentException("Wave-drag values require wave-drag Mach knots.", nameof(deltaCdWave));
            }

            this.waveMachs = [];
            this.waveCls = [];
            this.deltaCdWave = [];
        }

        HasAcShift = hasAc;
        HasWaveDrag = hasWave;
        AllowMachTermStacking = allowMachTermStacking;
    }

    public bool HasAcShift { get; }
    public bool HasWaveDrag { get; }
    public bool AllowMachTermStacking { get; }
    public ReadOnlySpan<double> AcMachs => acMachs;
    public ReadOnlySpan<double> DeltaXAcMac => deltaXAcMac;
    public ReadOnlySpan<double> DeltaCm0 => deltaCm0;
    public ReadOnlySpan<double> WaveMachs => waveMachs;
    public ReadOnlySpan<double> WaveCls => waveCls;
    public ReadOnlySpan<double> DeltaCdWave => deltaCdWave;

    // Default rejects whole-aircraft corrections that overlap a per-term Mach table on the same axis.
    internal void ValidateCompatibility(AerodynamicTables tables)
    {
        if (AllowMachTermStacking)
        {
            return;
        }

        if (HasWaveDrag && tables.HasMachAxis(AeroCoefficient.Cx))
        {
            throw new ArgumentException(
                "mach_wave_drag overlaps a Cx term with a Mach axis; set allow_mach_term_stacking: true to permit it.");
        }

        if (HasAcShift && tables.HasMachAxis(AeroCoefficient.Cm))
        {
            throw new ArgumentException(
                "mach_ac_shift overlaps a Cm term with a Mach axis; set allow_mach_term_stacking: true to permit it.");
        }
    }

    // C0 piecewise-linear shift in Mach, clamped at the edge knots.
    public void EvaluateAcShift(double mach, out double deltaXAcMacValue, out double deltaCm0Value)
    {
        if (!HasAcShift)
        {
            deltaXAcMacValue = 0.0;
            deltaCm0Value = 0.0;
            return;
        }

        (int index, double weight) = Locate(acMachs, mach);
        deltaXAcMacValue = deltaXAcMac[index] + ((deltaXAcMac[index + 1] - deltaXAcMac[index]) * weight);
        deltaCm0Value = deltaCm0[index] + ((deltaCm0[index + 1] - deltaCm0[index]) * weight);
    }

    // C0 bilinear lift-coefficient/Mach lookup, clamped at the edge knots.
    public double EvaluateWaveDrag(double mach, double cl)
    {
        if (!HasWaveDrag)
        {
            return 0.0;
        }

        (int row, double rowWeight) = Locate(waveMachs, mach);
        (int column, double columnWeight) = Locate(waveCls, cl);
        int columns = waveCls.Length;
        int index = (row * columns) + column;
        double lower = deltaCdWave[index] + ((deltaCdWave[index + 1] - deltaCdWave[index]) * columnWeight);
        int below = index + columns;
        double upper = deltaCdWave[below] + ((deltaCdWave[below + 1] - deltaCdWave[below]) * columnWeight);
        return lower + ((upper - lower) * rowWeight);
    }

    // Applies the corrections to the summed base body coefficients. The AC shift uses the
    // base upward normal force C_N = -Cz and the base Cm before wave drag; wave drag uses the
    // base lift C_L = -Cz*cos(alpha) + Cx*sin(alpha) and projects opposite the 3-D wind vector.
    public AeroCoefficients ApplyToBase(in AeroCoefficients baseCoefficients, double alphaRad, double betaRad, double mach)
    {
        double cx = baseCoefficients.Cx;
        double cy = baseCoefficients.Cy;
        double cz = baseCoefficients.Cz;
        double cm = baseCoefficients.Cm;

        if (HasAcShift)
        {
            EvaluateAcShift(mach, out double deltaXAc, out double deltaCm0);
            double normalForceCoefficient = -cz;
            // Aft shift (positive Delta x_ac) at positive lift (C_N = -Cz > 0) gives -C_N*Delta x_ac: nose-down.
            cm += (-normalForceCoefficient * deltaXAc) + deltaCm0;
        }

        if (HasWaveDrag)
        {
            double cl = (-cz * Math.Cos(alphaRad)) + (cx * Math.Sin(alphaRad));
            double wave = EvaluateWaveDrag(mach, cl);
            double cosAlpha = Math.Cos(alphaRad);
            double sinAlpha = Math.Sin(alphaRad);
            double cosBeta = Math.Cos(betaRad);
            double sinBeta = Math.Sin(betaRad);
            cx += -wave * cosAlpha * cosBeta;
            cy += -wave * sinBeta;
            cz += -wave * sinAlpha * cosBeta;
        }

        return baseCoefficients with { Cx = cx, Cy = cy, Cz = cz, Cm = cm };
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

    private static void RequireDenseMach(ReadOnlySpan<double> axis, string name)
    {
        if (axis.Length < 2)
        {
            throw new ArgumentException("A Mach correction table needs at least two knots.", name);
        }

        for (int index = 0; index < axis.Length; index++)
        {
            if (!double.IsFinite(axis[index]) || axis[index] < 0 || (index > 0 && axis[index] <= axis[index - 1]))
            {
                throw new ArgumentException("Mach knots must be finite, nonnegative and strictly increasing.", name);
            }
        }

        if (axis[0] > DenseMachStart + DensityTolerance || axis[^1] < DenseMachEnd - DensityTolerance)
        {
            throw new ArgumentException("Mach knots must cover [0.80, 1.25] at 0.05 spacing.", name);
        }

        for (double target = DenseMachStart; target <= DenseMachEnd + DensityTolerance; target += DenseMachStep)
        {
            bool found = false;
            foreach (double knot in axis)
            {
                if (Math.Abs(knot - target) <= DensityTolerance)
                {
                    found = true;
                    break;
                }
            }

            if (!found)
            {
                throw new ArgumentException("Mach knots must include every 0.05 step from 0.80 through 1.25.", name);
            }
        }

        for (int index = 0; index < axis.Length - 1; index++)
        {
            double low = axis[index];
            double high = axis[index + 1];
            if (high > DenseMachStart + DensityTolerance && low < DenseMachEnd - DensityTolerance &&
                high - low > DenseMachStep + DensityTolerance)
            {
                throw new ArgumentException("Mach knots may not leave a gap wider than 0.05 inside [0.80, 1.25].", name);
            }
        }
    }

    private static void RequireClAxis(ReadOnlySpan<double> axis)
    {
        if (axis.Length < 2)
        {
            throw new ArgumentException("A wave-drag table needs at least two lift-coefficient knots.", nameof(axis));
        }

        for (int index = 0; index < axis.Length; index++)
        {
            if (!double.IsFinite(axis[index]) || (index > 0 && axis[index] <= axis[index - 1]))
            {
                throw new ArgumentException("Lift-coefficient knots must be finite and strictly increasing.", nameof(axis));
            }
        }
    }

    private static void RequireFinite(ReadOnlySpan<double> values, string name)
    {
        foreach (double value in values)
        {
            if (!double.IsFinite(value))
            {
                throw new ArgumentException("Mach-correction values must be finite.", name);
            }
        }
    }
}
