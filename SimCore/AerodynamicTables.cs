using System;
using System.Buffers.Binary;
using System.IO;
using SimCore.Contracts;

namespace SimCore;

// Independent variables of a table. Angles are radians. Each surface deflection is positive in the direction that
// positive stick commands it.
public enum AeroVariable : byte { Alpha = 0, Beta = 1, Elevator = 2, Aileron = 3, Rudder = 4, Mach = 5 }

// Body axes forward, right, down. Cl, Cm and Cn are positive right wing down, nose up and nose right.
public enum AeroCoefficient : byte { Cx = 0, Cy = 1, Cz = 2, Cl = 3, Cm = 4, Cn = 5 }

// A term may be multiplied by one nondimensional body rate: pb/2V, qc/2V or rb/2V.
public enum AeroRate : byte { None = 0, Roll = 1, Pitch = 2, Yaw = 3 }

[Flags]
public enum AeroRanges : byte
{
    None = 0,
    Alpha = 1,
    Beta = 2,
    Elevator = 4,
    Aileron = 8,
    Rudder = 16,
    Mach = 32,
}

public readonly record struct AeroAxis(AeroVariable Variable, double[] Breakpoints);

// Values run with the last axis fastest. A term without axes is a constant.
public readonly record struct AeroTerm(AeroCoefficient Coefficient, AeroRate Rate, AeroAxis[] Axes, double[] Values);

public readonly record struct AeroInputs(double AlphaRad, double BetaRad, double ElevatorRad, double AileronRad,
    double RudderRad, double Mach, double RollRateHat, double PitchRateHat, double YawRateHat);

public readonly record struct AeroCoefficients(double Cx, double Cy, double Cz, double Cl, double Cm, double Cn,
    AeroRanges OutOfRange);

public readonly record struct AngleRange(double MinimumRad, double MaximumRad);

public readonly record struct ReferenceGeometry(double AreaM2, double SpanM, double ChordM);

// Whole-aircraft coefficients as sums of small tables. A lookup outside an axis holds the edge value and raises a
// flag, which reports only and never changes the result.
public sealed class AerodynamicTables
{
    public const int MaximumTerms = 256;
    public const int MaximumValues = 1 << 20;
    private const int VariableCount = 6;
    private const int CoefficientCount = 6;

    private readonly AeroTerm[] terms;

    public AerodynamicTables(ReferenceGeometry reference, Vec3d momentReferenceM, SurfaceLimits limits,
        AngleRange alpha, AngleRange beta, ReadOnlySpan<AeroTerm> terms)
    {
        if (!Positive(reference.AreaM2) || !Positive(reference.SpanM) || !Positive(reference.ChordM))
        {
            throw new ArgumentException("Reference area, span and chord are finite and positive.", nameof(reference));
        }

        if (!AtmosphereService.IsFinite(momentReferenceM))
        {
            throw new ArgumentException("The moment reference is finite.", nameof(momentReferenceM));
        }

        if (!Travel(limits.RollRad) || !Travel(limits.PitchRad) || !Travel(limits.YawRad))
        {
            throw new ArgumentException("Surface travel lies between zero and a right angle.", nameof(limits));
        }

        if (!Ordered(alpha) || !Ordered(beta))
        {
            throw new ArgumentException("Angle ranges are ordered and within a half turn.", nameof(alpha));
        }

        if (terms.Length is 0 or > MaximumTerms)
        {
            throw new ArgumentException("Aerodynamic tables need between one and 256 terms.", nameof(terms));
        }

        this.terms = new AeroTerm[terms.Length];
        int present = 0;
        long total = 0;
        for (int index = 0; index < terms.Length; index++)
        {
            this.terms[index] = Copy(terms[index]);
            present |= 1 << (int)terms[index].Coefficient;
            total += this.terms[index].Values.Length;
        }

        // An absent coefficient would silently be zero, so a zero coefficient has to be stated.
        if (present != (1 << CoefficientCount) - 1 || total > MaximumValues)
        {
            throw new ArgumentException("Every coefficient needs a term and the tables must fit the size limit.", nameof(terms));
        }

        Reference = reference;
        MomentReferenceM = momentReferenceM;
        Limits = limits;
        Alpha = alpha;
        Beta = beta;
    }

    public ReferenceGeometry Reference { get; }

    // Where the moment coefficients apply, relative to the center of gravity of the empty airframe.
    public Vec3d MomentReferenceM { get; }
    public SurfaceLimits Limits { get; }
    public AngleRange Alpha { get; }
    public AngleRange Beta { get; }

    internal AerodynamicTables WithPitchLimit(double limitRad) =>
        new(Reference, MomentReferenceM, Limits with { PitchRad = limitRad }, Alpha, Beta, terms);

    // Whether any summed term for this coefficient carries a per-term Mach axis.
    internal bool HasMachAxis(AeroCoefficient coefficient)
    {
        foreach (AeroTerm term in terms)
        {
            if (term.Coefficient != coefficient)
            {
                continue;
            }

            foreach (AeroAxis axis in term.Axes)
            {
                if (axis.Variable == AeroVariable.Mach)
                {
                    return true;
                }
            }
        }

        return false;
    }

    public AeroCoefficients Evaluate(in AeroInputs inputs)
    {
        Span<double> sums = stackalloc double[CoefficientCount];
        sums.Clear();
        AeroRanges flags = AeroRanges.None;
        if (inputs.AlphaRad < Alpha.MinimumRad || inputs.AlphaRad > Alpha.MaximumRad)
        {
            flags |= AeroRanges.Alpha;
        }

        if (inputs.BetaRad < Beta.MinimumRad || inputs.BetaRad > Beta.MaximumRad)
        {
            flags |= AeroRanges.Beta;
        }

        for (int index = 0; index < terms.Length; index++)
        {
            ref readonly AeroTerm term = ref terms[index];
            double value = Interpolate(term, inputs, ref flags);
            value *= term.Rate switch
            {
                AeroRate.Roll => inputs.RollRateHat,
                AeroRate.Pitch => inputs.PitchRateHat,
                AeroRate.Yaw => inputs.YawRateHat,
                _ => 1,
            };
            sums[(int)term.Coefficient] += value;
        }

        return new AeroCoefficients(sums[0], sums[1], sums[2], sums[3], sums[4], sums[5], flags);
    }

    // Multilinear interpolation over the term's own axes.
    private static double Interpolate(in AeroTerm term, in AeroInputs inputs, ref AeroRanges flags)
    {
        AeroAxis[] axes = term.Axes;
        Span<int> lower = stackalloc int[VariableCount];
        Span<double> weight = stackalloc double[VariableCount];
        for (int a = 0; a < axes.Length; a++)
        {
            double x = axes[a].Variable switch
            {
                AeroVariable.Alpha => inputs.AlphaRad,
                AeroVariable.Beta => inputs.BetaRad,
                AeroVariable.Elevator => inputs.ElevatorRad,
                AeroVariable.Aileron => inputs.AileronRad,
                AeroVariable.Rudder => inputs.RudderRad,
                _ => inputs.Mach,
            };
            double[] points = axes[a].Breakpoints;
            if (x < points[0] || x > points[^1])
            {
                flags |= (AeroRanges)(1 << (int)axes[a].Variable);
            }

            int low = 0;
            int high = points.Length - 1;
            while (high - low > 1)
            {
                int middle = (low + high) / 2;
                if (x < points[middle])
                {
                    high = middle;
                }
                else
                {
                    low = middle;
                }
            }

            lower[a] = low;
            weight[a] = Math.Clamp((x - points[low]) / (points[low + 1] - points[low]), 0, 1);
        }

        double result = 0;
        for (int corner = 0; corner < 1 << axes.Length; corner++)
        {
            int offset = 0;
            double share = 1;
            for (int a = 0; a < axes.Length; a++)
            {
                bool upper = (corner & (1 << a)) != 0;
                offset = (offset * axes[a].Breakpoints.Length) + lower[a] + (upper ? 1 : 0);
                share *= upper ? weight[a] : 1 - weight[a];
            }

            result += share * term.Values[offset];
        }

        return result;
    }

    // Little-endian: thirteen f64 header values and a u32 term count, then each term. CONTRACTS.md gives the order.
    internal void Write(BinaryWriter writer)
    {
        ReadOnlySpan<double> header =
        [
            Reference.AreaM2, Reference.SpanM, Reference.ChordM,
            MomentReferenceM.X, MomentReferenceM.Y, MomentReferenceM.Z,
            Limits.RollRad, Limits.PitchRad, Limits.YawRad,
            Alpha.MinimumRad, Alpha.MaximumRad, Beta.MinimumRad, Beta.MaximumRad,
        ];
        foreach (double value in header)
        {
            writer.Write(value);
        }

        writer.Write((uint)terms.Length);
        foreach (AeroTerm term in terms)
        {
            writer.Write((byte)term.Coefficient);
            writer.Write((byte)term.Rate);
            writer.Write((byte)term.Axes.Length);
            foreach (AeroAxis axis in term.Axes)
            {
                writer.Write((byte)axis.Variable);
                writer.Write((uint)axis.Breakpoints.Length);
                foreach (double point in axis.Breakpoints)
                {
                    writer.Write(point);
                }
            }

            foreach (double value in term.Values)
            {
                writer.Write(value);
            }
        }
    }

    internal static AerodynamicTables Read(ref ReadOnlySpan<byte> bytes)
    {
        var reference = new ReferenceGeometry(Double(ref bytes), Double(ref bytes), Double(ref bytes));
        var moment = new Vec3d(Double(ref bytes), Double(ref bytes), Double(ref bytes));
        var limits = new SurfaceLimits(Double(ref bytes), Double(ref bytes), Double(ref bytes));
        var alpha = new AngleRange(Double(ref bytes), Double(ref bytes));
        var beta = new AngleRange(Double(ref bytes), Double(ref bytes));
        uint count = BinaryPrimitives.ReadUInt32LittleEndian(Take(ref bytes, sizeof(uint)));
        if (count is 0 or > MaximumTerms)
        {
            throw new InvalidDataException("Invalid aerodynamic term count.");
        }

        var terms = new AeroTerm[count];
        for (int index = 0; index < terms.Length; index++)
        {
            ReadOnlySpan<byte> head = Take(ref bytes, 3);
            if (head[2] > VariableCount)
            {
                throw new InvalidDataException("Invalid aerodynamic axis count.");
            }

            var axes = new AeroAxis[head[2]];
            long size = 1;
            for (int a = 0; a < axes.Length; a++)
            {
                var variable = (AeroVariable)Take(ref bytes, 1)[0];
                uint length = BinaryPrimitives.ReadUInt32LittleEndian(Take(ref bytes, sizeof(uint)));
                axes[a] = new AeroAxis(variable, Doubles(ref bytes, length));
                size *= length;
                if (size > MaximumValues)
                {
                    throw new InvalidDataException("An aerodynamic table is too large.");
                }
            }

            terms[index] = new AeroTerm((AeroCoefficient)head[0], (AeroRate)head[1], axes, Doubles(ref bytes, size));
        }

        return new AerodynamicTables(reference, moment, limits, alpha, beta, terms);
    }

    private static ReadOnlySpan<byte> Take(ref ReadOnlySpan<byte> bytes, int length)
    {
        if (bytes.Length < length)
        {
            throw new InvalidDataException("Truncated aerodynamic tables.");
        }

        ReadOnlySpan<byte> taken = bytes[..length];
        bytes = bytes[length..];
        return taken;
    }

    private static double Double(ref ReadOnlySpan<byte> bytes) =>
        BinaryPrimitives.ReadDoubleLittleEndian(Take(ref bytes, sizeof(double)));

    private static double[] Doubles(ref ReadOnlySpan<byte> bytes, long count)
    {
        if (count < 0 || count > bytes.Length / sizeof(double))
        {
            throw new InvalidDataException("Truncated aerodynamic tables.");
        }

        var values = new double[count];
        for (int index = 0; index < values.Length; index++)
        {
            values[index] = Double(ref bytes);
        }

        return values;
    }

    private static AeroTerm Copy(in AeroTerm term)
    {
        if ((int)term.Coefficient >= CoefficientCount || term.Rate > AeroRate.Yaw || term.Axes is null ||
            term.Values is null || term.Axes.Length > VariableCount)
        {
            throw new ArgumentException("A term names a known coefficient and rate and up to six axes.", nameof(term));
        }

        var axes = new AeroAxis[term.Axes.Length];
        int used = 0;
        long size = 1;
        for (int a = 0; a < axes.Length; a++)
        {
            (AeroVariable variable, double[] points) = term.Axes[a];
            if ((int)variable >= VariableCount || (used & (1 << (int)variable)) != 0 || points is null || points.Length < 2)
            {
                throw new ArgumentException("Axes name distinct variables with at least two breakpoints.", nameof(term));
            }

            used |= 1 << (int)variable;
            for (int i = 0; i < points.Length; i++)
            {
                if (!double.IsFinite(points[i]) || (i > 0 && points[i] <= points[i - 1]) ||
                    (variable == AeroVariable.Mach && points[i] < 0))
                {
                    throw new ArgumentException("Breakpoints are finite and strictly increasing, and Mach is nonnegative.",
                        nameof(term));
                }
            }

            axes[a] = new AeroAxis(variable, points.AsSpan().ToArray());
            size = Math.Min(size * points.Length, MaximumValues + 1L);
        }

        if (term.Values.Length != size || size > MaximumValues)
        {
            throw new ArgumentException("A table needs exactly one value for every breakpoint combination.", nameof(term));
        }

        foreach (double value in term.Values)
        {
            if (!double.IsFinite(value))
            {
                throw new ArgumentException("Table values are finite.", nameof(term));
            }
        }

        return new AeroTerm(term.Coefficient, term.Rate, axes, term.Values.AsSpan().ToArray());
    }

    private static bool Positive(double value) => double.IsFinite(value) && value > 0;

    private static bool Travel(double value) => value >= 0 && value <= Math.PI / 2;

    private static bool Ordered(AngleRange range) =>
        range.MinimumRad < range.MaximumRad && range.MinimumRad >= -Math.PI && range.MaximumRad <= Math.PI;
}
