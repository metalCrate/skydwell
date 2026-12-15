using System;
using System.Globalization;
using System.IO;
using System.Linq;
using System.Security.Cryptography;
using SimCore;
using Xunit;

namespace SimTests;

// One scalar channel at a time. Unit geometry and zero terms only satisfy the table API.
// No reference series is converted to loads or combined into an aircraft.
public sealed class SharedTableTests
{
    private const double Degree = Math.PI / 180;

    private static AerodynamicTables Channel(AeroTerm term)
    {
        AeroTerm[] channels = Enum.GetValues<AeroCoefficient>().Select(c =>
            c == term.Coefficient ? term : new AeroTerm(c, AeroRate.None, [], [0])).ToArray();
        return new AerodynamicTables(new ReferenceGeometry(1, 1, 1), default, new SurfaceLimits(1, 1, 1),
            new AngleRange(-1, 1), new AngleRange(-1, 1), channels);
    }

    [Fact]
    public void SyntheticMachAndElevatorResponseScalesWithSignedPitchRate()
    {
        double[] mach = [0.25, 0.95, 1, 1.08, 2];
        double[] travel = [-0.3, 0, 0.2];
        static double Slope(double m, double e) => -2 - m + 3 * e - m * e;
        var tables = Channel(new AeroTerm(AeroCoefficient.Cm, AeroRate.Pitch,
            [new(AeroVariable.Mach, mach), new(AeroVariable.Elevator, travel)],
            mach.SelectMany(m => travel.Select(e => Slope(m, e))).ToArray()));
        foreach (double m in new[] { 0.25, 0.92, 0.99, 1, 1.03, 1.5, 2, 2.1 })
        {
            foreach (double rate in new[] { -0.07, 0, 0.04 })
            {
                foreach (double e in new[] { -0.12, 0.15 })
                {
                    var result = tables.Evaluate(new AeroInputs(0, 0, e, 0, 0, m, 0.1, rate, -0.3));
                    Assert.Equal(rate * Slope(Math.Min(m, 2), e), result.Cm, 12);
                    Assert.Equal(m > 2 ? AeroRanges.Mach : AeroRanges.None, result.OutOfRange);
                }
            }
        }
    }

    private sealed class ReferenceFactAttribute : FactAttribute
    {
        public ReferenceFactAttribute()
        {
            if (string.IsNullOrEmpty(Environment.GetEnvironmentVariable("SKYDWELL_REFERENCE_ROOT")))
            {
                Skip = "Local CSV references require SKYDWELL_REFERENCE_ROOT.";
            }
        }
    }

    // Only the pinned, unquoted CSV layouts below are supported.
    private static string[][] Rows(string file, string hash, int count)
    {
        string path = Path.Combine(Environment.GetEnvironmentVariable("SKYDWELL_REFERENCE_ROOT")!, file);
        byte[] bytes = File.ReadAllBytes(path);
        Assert.Equal(hash, Convert.ToHexString(SHA256.HashData(bytes)));
        using var reader = new StringReader(System.Text.Encoding.UTF8.GetString(bytes));
        reader.ReadLine();
        var rows = new string[count][];
        for (int i = 0; i < count; i++)
        {
            rows[i] = reader.ReadLine()!.Split(',');
        }

        Assert.Null(reader.ReadLine());
        return rows;
    }

    private static double Number(string value) => double.Parse(value, CultureInfo.InvariantCulture);

    // Check every knot and an asymmetric interior point in each interval.
    private static void CheckCurve(double[] x, double[] y, AeroVariable axis, AeroRate rate = AeroRate.None)
    {
        var table = Channel(new AeroTerm(AeroCoefficient.Cm, rate, [new(axis, x)], y));
        for (int i = 0; i < x.Length; i++)
        {
            int j = Math.Min(i + 1, x.Length - 1);
            foreach (double t in new[] { 0, 0.37 })
            {
                double position = x[i] + t * (x[j] - x[i]);
                double expected = (1 - t) * y[i] + t * y[j];
                var inputs = new AeroInputs(axis == AeroVariable.Alpha ? position : 0,
                    axis == AeroVariable.Beta ? position : 0, axis == AeroVariable.Elevator ? position : 0,
                    0, 0, axis == AeroVariable.Mach ? position : 0, 0, -0.07, 0);
                AeroCoefficients result = table.Evaluate(inputs);
                Assert.Equal(AeroRanges.None, result.OutOfRange);
                Assert.Equal(rate == AeroRate.Pitch ? -0.07 * expected : expected, result.Cm, 12);
            }
        }
    }

    [ReferenceFact]
    public void Tp3355OwnReferenceMachSeriesRemainSeparate()
    {
        var rows = Rows("NASA_TP3355_digitized/mach_summary.csv",
            "ACD06C78D53C0FBB3A028384DE6737A1A9498AE1C1A11B18B6B47037484D6007", 12);
        var curves = rows.GroupBy(r => (r[13], r[6])).ToArray();
        Assert.Equal(3, curves.Length);
        foreach (var curve in curves)
        {
            Assert.Equal(4, curve.Count());
            CheckCurve(curve.Select(r => Number(r[5])).ToArray(), curve.Select(r => Number(r[7])).ToArray(), AeroVariable.Mach);
        }
    }

    [ReferenceFact]
    public void Cr158922ProvisionalTracesStayWithinEachRunAndPanel()
    {
        var rows = Rows("NASA_CR158922_selected/lateral_trace_samples_provisional.csv",
            "0FC08ADD8130823A2C68D937F62103DD4DBBFE88E53D3A2D74A3ECC0D0E1D4CE", 72);
        var curves = rows.GroupBy(r => (r[1], r[4], r[5], r[6], r[7], r[9], r[16])).ToArray();
        Assert.Equal(24, curves.Length);
        foreach (var curve in curves)
        {
            Assert.Equal(3, curve.Count());
            CheckCurve(curve.Select(r => Number(r[8]) * Degree).ToArray(),
                curve.Select(r => Number(r[10])).ToArray(), AeroVariable.Beta);
        }
    }

    [ReferenceFact]
    public void SubsonicPitchDampingUsesDimensionlessRate()
    {
        var rows = Rows("F16_reference_additional_data/damping_subsonic.csv",
            "14F837465F9F344E1A080235E85EC77715666A5F7AD88F320820068F35A3564D", 12);
        CheckCurve(rows.Select(r => Number(r[0]) * Degree).ToArray(), rows.Select(r => Number(r[7])).ToArray(),
            AeroVariable.Alpha, AeroRate.Pitch);
    }

    [ReferenceFact]
    public void SubsonicElevatorCurvesKeepAlphaFixed()
    {
        var rows = Rows("F16_reference_additional_data/longitudinal_control_subsonic.csv",
            "0E3DE72EAB0CC3CDAC09F89AF72D7D759D7241D68BD7B54B3CE45E18A473E4C6", 60);
        var curves = rows.GroupBy(r => r[1]).ToArray();
        Assert.Equal(12, curves.Length);
        foreach (var curve in curves)
        {
            Assert.Equal(5, curve.Count());
            CheckCurve(curve.Select(r => Number(r[0]) * Degree).ToArray(),
                curve.Select(r => Number(r[3])).ToArray(), AeroVariable.Elevator);
        }
    }
}
