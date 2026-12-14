using System;
using System.Buffers.Binary;
using System.IO;
using SimCli;
using SimCore;
using Xunit;

namespace SimTests;

// Analytically constructed tables with no relation to any aircraft.
public sealed class AerodynamicTablesTests
{
    private const double Degree = Math.PI / 180;

    // CZ is multilinear in alpha, beta and Mach on uneven axes, so interpolation must reproduce it exactly.
    private static double Lift(double alphaDeg, double betaDeg, double mach) =>
        1 + (0.1 * alphaDeg) - (0.02 * betaDeg) + (0.5 * mach) + (0.003 * alphaDeg * betaDeg) +
        (0.01 * alphaDeg * mach) + (0.0004 * alphaDeg * betaDeg * mach);

    private static readonly double[] Alphas = [-10, 0, 1, 7, 30];
    private static readonly double[] Betas = [-20, -2, 15];
    private static readonly double[] Machs = [0, 0.3, 0.35, 0.9];

    [Theory]
    [InlineData(0.5, -1, 0.31)]
    [InlineData(-9.9, -19, 0)]
    [InlineData(19, 14, 0.62)]
    [InlineData(7, -2, 0.35)]
    [InlineData(30, 15, 0.9)]
    public void UnevenAxesInterpolateAMultilinearFunctionExactly(double alphaDeg, double betaDeg, double mach)
    {
        AeroCoefficients found = Load(Source()).Evaluate(Inputs(alphaDeg, betaDeg, mach: mach));

        Assert.Equal(Lift(alphaDeg, betaDeg, mach), found.Cz, 12);
        Assert.Equal(AeroRanges.None, found.OutOfRange);
    }

    [Theory]
    [InlineData(45, 0, 0.5, AeroRanges.Alpha)]
    [InlineData(-12, 0, 0.5, AeroRanges.Alpha)]
    [InlineData(5, 25, 0.5, AeroRanges.Beta)]
    [InlineData(5, 0, 1.2, AeroRanges.Mach)]
    [InlineData(45, -30, 2, AeroRanges.Alpha | AeroRanges.Beta | AeroRanges.Mach)]
    public void OutsideTheTableTheEdgeHoldsAndIsFlagged(double alphaDeg, double betaDeg, double mach, AeroRanges expected)
    {
        AeroCoefficients found = Load(Source()).Evaluate(Inputs(alphaDeg, betaDeg, mach: mach));

        Assert.Equal(Lift(Math.Clamp(alphaDeg, -10, 30), Math.Clamp(betaDeg, -20, 15), Math.Clamp(mach, 0, 0.9)), found.Cz, 12);
        Assert.Equal(expected, found.OutOfRange);
    }

    [Fact]
    public void TermsAddAndRateTermsFollowTheirRate()
    {
        AerodynamicTables tables = Load(Source());
        AeroCoefficients still = tables.Evaluate(Inputs(4, 0, elevatorDeg: 10));
        AeroCoefficients moving = tables.Evaluate(Inputs(4, 0, elevatorDeg: 10) with
        {
            RollRateHat = 0.1,
            PitchRateHat = -0.02,
            YawRateHat = 0.05,
        });

        // Cm = constant 0.05 + 0.02 per elevator degree; damping adds -8 qc/2V.
        Assert.Equal(0.25, still.Cm, 12);
        Assert.Equal(0.41, moving.Cm, 12);
        Assert.Equal(0, still.Cl, 12);
        Assert.Equal(-0.04, moving.Cl, 12);
        Assert.Equal(0, still.Cn, 12);
        Assert.Equal(-0.005, moving.Cn, 12);
        Assert.Equal(-0.03, still.Cx, 12);
        Assert.Equal(AeroRanges.Elevator, tables.Evaluate(Inputs(4, 0, elevatorDeg: 40)).OutOfRange);
    }

    [Fact]
    public void TablesSurviveTheBinaryRoundTripUnchanged()
    {
        AerodynamicTables tables = Load(Source());
        byte[] bytes = Bytes(tables);
        ReadOnlySpan<byte> rest = bytes;
        AerodynamicTables read = AerodynamicTables.Read(ref rest);

        Assert.True(rest.IsEmpty);
        Assert.Equal(bytes, Bytes(read));
        Assert.Equal(bytes, Bytes(Load(Source())));
        Assert.Equal(tables.Evaluate(Inputs(3, 1, mach: 0.4)), read.Evaluate(Inputs(3, 1, mach: 0.4)));
        Assert.Equal(-0.345, read.MomentReferenceM.X, 12);
        Assert.Equal(25 * Degree, read.Limits.PitchRad, 12);
    }

    [Fact]
    public void EvaluationDoesNotAllocate()
    {
        AerodynamicTables tables = Load(Source());
        AeroInputs inputs = Inputs(3, 1, mach: 0.4);
        double sum = tables.Evaluate(inputs).Cz;
        long before = GC.GetAllocatedBytesForCurrentThread();
        for (int i = 0; i < 1000; i++)
        {
            sum += tables.Evaluate(inputs).Cz;
        }

        Assert.Equal(0, GC.GetAllocatedBytesForCurrentThread() - before);
        Assert.True(double.IsFinite(sum));
    }

    [Theory]
    [InlineData("breakpoints_deg: [-10, 0, 1, 7, 30]", "breakpoints_deg: [-10, 0, 0, 7, 30]")]
    [InlineData("breakpoints_deg: [-20, -2, 15]", "breakpoints_deg: [-20]")]
    [InlineData("breakpoints_lin: [0, 0.3, 0.35, 0.9]", "breakpoints_lin: [-0.1, 0.3, 0.35, 0.9]")]
    [InlineData("values: [-0.03]", "values: [-0.03, 1]")]
    [InlineData("values: [-0.03]", "values: [nan]")]
    [InlineData("coefficient: cx", "coefficient: cy")]
    [InlineData("coefficient: cx", "coefficient: cq")]
    [InlineData("rate: roll", "rate: heave")]
    [InlineData("variable: beta", "variable: alpha")]
    [InlineData("variable: beta", "variable: flap")]
    [InlineData("area_m2: 10", "area_m2: 0")]
    [InlineData("chord_m: 1.5", "chord_m: 1.5, extra: 1")]
    [InlineData("pitch_deg: 25", "pitch_deg: 100")]
    [InlineData("maximum_deg: 30 }", "maximum_deg: -30 }")]
    public void MalformedTablesAreRejected(string from, string to)
    {
        string source = Source();
        Assert.Contains(from, source, StringComparison.Ordinal);
        Assert.Throws<InvalidDataException>(() => Load(source.Replace(from, to, StringComparison.Ordinal)));
    }

    [Fact]
    public void TruncatedOrOversizedBinaryTablesAreRejected()
    {
        byte[] bytes = Bytes(Load(Source()));
        for (int length = 0; length < bytes.Length; length += 7)
        {
            Assert.Throws<InvalidDataException>(() =>
            {
                ReadOnlySpan<byte> part = bytes.AsSpan(0, length);
                AerodynamicTables.Read(ref part);
            });
        }

        byte[] huge = (byte[])bytes.Clone();
        huge.AsSpan(13 * sizeof(double), sizeof(uint)).Fill(0xFF);
        Assert.Throws<InvalidDataException>(() =>
        {
            ReadOnlySpan<byte> all = huge;
            AerodynamicTables.Read(ref all);
        });
    }

    [Fact]
    public void BinaryTermMetadataBreakpointsAndValuesAreValidated()
    {
        byte[] valid = Bytes(Load(Source()));
        // The first two terms are constants. The third is a 5 by 3 by 4 Cz grid.
        const int term = 13 * sizeof(double) + sizeof(uint) + 2 * (3 + sizeof(double));
        const int alpha = term + 3;
        const int beta = alpha + 5 + 5 * sizeof(double);
        const int mach = beta + 5 + 3 * sizeof(double);
        const int values = mach + 5 + 4 * sizeof(double);
        Assert.Equal((byte)AeroCoefficient.Cz, valid[term]);
        Assert.Equal(3, valid[term + 2]);
        Assert.Equal((byte)AeroVariable.Mach, valid[mach]);
        static void Read(byte[] bytes)
        {
            ReadOnlySpan<byte> rest = bytes;
            AerodynamicTables.Read(ref rest);
            Assert.True(rest.IsEmpty);
        }

        Read(valid);
        foreach (int offset in new[] { term, term + 1, alpha, beta, mach })
        {
            byte[] copy = (byte[])valid.Clone();
            copy[offset] = 255;
            Assert.Throws<ArgumentException>(() => Read(copy));
        }

        byte[] duplicate = (byte[])valid.Clone();
        duplicate[beta] = duplicate[alpha];
        Assert.Throws<ArgumentException>(() => Read(duplicate));
        foreach (int offset in new[] { alpha + 5, mach + 5, values, values + 59 * sizeof(double) })
        {
            byte[] copy = (byte[])valid.Clone();
            BinaryPrimitives.WriteDoubleLittleEndian(copy.AsSpan(offset), double.NaN);
            Assert.Throws<ArgumentException>(() => Read(copy));
        }

        byte[] badAxes = (byte[])valid.Clone();
        badAxes[term + 2] = 7;
        Assert.Throws<InvalidDataException>(() => Read(badAxes));
        byte[] badCount = (byte[])valid.Clone();
        BinaryPrimitives.WriteUInt32LittleEndian(badCount.AsSpan(alpha + 1), uint.MaxValue);
        Assert.Throws<InvalidDataException>(() => Read(badCount));
    }

    private static AeroInputs Inputs(double alphaDeg, double betaDeg, double elevatorDeg = 0, double mach = 0.3) =>
        new(alphaDeg * Degree, betaDeg * Degree, elevatorDeg * Degree, 0, 0, mach, 0, 0, 0);

    private static AerodynamicTables Load(string yaml) => ConfigBaker.ReadAerodynamics(yaml);

    private static byte[] Bytes(AerodynamicTables tables)
    {
        using var stream = new MemoryStream();
        using var writer = new BinaryWriter(stream);
        tables.Write(writer);
        return stream.ToArray();
    }

    [Fact]
    public void TableTransformationsPreserveGear()
    {
        var gear = new LandingGear(new SimCore.Contracts.Vec3d(2, 0, 1), new SimCore.Contracts.Vec3d(-1, 1, 1),
            40000, 3000, 0.6, 1, 10, 0.02);
        var aircraft = new AirframeDefinition(1000, new SimCore.Contracts.Vec3d(100, 100, 100), 1000, Load(Source()))
            .WithGear(gear);
        Assert.Same(gear, aircraft.WithMass(1200).Gear);
        Assert.Same(gear, aircraft.WithPitchLimit(0.1).Gear);
        Assert.Same(gear, aircraft.WithoutControlSystem().Gear);
    }

    private static string Source()
    {
        var values = new double[Alphas.Length * Betas.Length * Machs.Length];
        int index = 0;
        foreach (double alpha in Alphas)
        {
            foreach (double beta in Betas)
            {
                foreach (double mach in Machs)
                {
                    values[index++] = Lift(alpha, beta, mach);
                }
            }
        }

        string lift = string.Join(", ", Array.ConvertAll(values, value => value.ToString("R", System.Globalization.CultureInfo.InvariantCulture)));
        return """
            reference: { area_m2: 10, span_m: 8, chord_m: 1.5 }
            moment_reference: { x_m: -0.345, y_m: 0, z_m: 0 }
            surface_limits: { roll_deg: 20, pitch_deg: 25, yaw_deg: 30 }
            alpha_range: { minimum_deg: -10, maximum_deg: 30 }
            beta_range: { minimum_deg: -20, maximum_deg: 15 }
            terms:
              - { coefficient: cx, values: [-0.03] }
              - { coefficient: cy, values: [0] }
              - coefficient: cz
                axes:
                  - { variable: alpha, breakpoints_deg: [-10, 0, 1, 7, 30] }
                  - { variable: beta, breakpoints_deg: [-20, -2, 15] }
                  - { variable: mach, breakpoints_lin: [0, 0.3, 0.35, 0.9] }
                values: [LIFT]
              - { coefficient: cl, rate: roll, values: [-0.4] }
              - { coefficient: cm, values: [0.05] }
              - coefficient: cm
                axes:
                  - { variable: elevator, breakpoints_deg: [-25, 25] }
                values: [-0.5, 0.5]
              - { coefficient: cm, rate: pitch, values: [-8] }
              - { coefficient: cn, rate: yaw, values: [-0.1] }
            """.Replace("LIFT", lift, StringComparison.Ordinal);
    }
}
