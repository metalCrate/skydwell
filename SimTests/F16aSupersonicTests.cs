using System;
using System.Collections.Generic;
using System.IO;
using System.Linq;
using SimCli;
using SimCore;
using SimCore.Contracts;
using Xunit;

namespace SimTests;

// Track B2 derived-sibling provenance and schema/contract tests.  The legacy F-16 draft and its tests are not
// modified; this asset lives out of tree under calibration/f16a_supersonic/generated and is never a configs/ pack.
public sealed class F16aSupersonicTests
{
    private static string GeneratedYamlPath() => Path.Combine(AppContext.BaseDirectory, "B2Fixtures", "f16a_supersonic.yaml");

    private static string AtmosphereYamlPath() => Path.Combine(AppContext.BaseDirectory, "FlightFixtures", "air.yaml");

    private static string GeneratedYaml() => File.ReadAllText(GeneratedYamlPath());

    private static (AirframeDefinition Definition, SimDefSet Set, byte[] Pack) LoadB2()
    {
        byte[] pack = ConfigBaker.Bake(GeneratedYaml());
        byte[] atmosphere = ConfigBaker.Bake(File.ReadAllText(AtmosphereYamlPath()));
        var set = SimDef.Load(new Dictionary<string, ReadOnlyMemory<byte>>
        {
            ["f16a_supersonic.simdef"] = pack,
            ["standard-atmosphere.simdef"] = atmosphere,
        });
        return (set.Airframes["f16a_supersonic.simdef"], set, pack);
    }

    [Fact]
    public void GeneratedAssetBakesLoadsAndRoundTripsCleanly()
    {
        string yaml = GeneratedYaml();
        string sources = Path.Combine(AppContext.BaseDirectory, "B2Fixtures", "SOURCES.md");
        Assert.True(File.Exists(sources), "B2 SOURCES.md must be copied beside the generated asset for provenance checks.");

        byte[] first = ConfigBaker.Bake(yaml);
        byte[] second = ConfigBaker.Bake(yaml);
        Assert.True(first.Length > 20_000);
        Assert.Equal(first, second);

        (AirframeDefinition definition, SimDefSet set, byte[] pack) = LoadB2();
        Assert.Equal(pack, first);
        Assert.Single(set.Airframes);
        Assert.NotNull(definition.Aerodynamics);
        Assert.NotNull(definition.DualRegimePropulsion);
        Assert.NotNull(definition.MachCorrections);
        Assert.NotNull(definition.ThermalSource);
        Assert.True(definition.HasMachCorrections);
        Assert.True(definition.HasDualRegimePropulsion);
        Assert.Equal(RfTargetPropulsionKind.Jet, definition.PropulsionKind);
        Assert.Equal(ControlMode.Fbw, definition.Control!.Mode);
        Assert.True(definition.Control.HasLateralGainSchedule);
        Assert.Equal(3162.0, definition.Fuel!.Value.CapacityKg);
        Assert.Equal(0.0, definition.Fuel!.Value.MaximumFlowKgPerS);
        Assert.Equal(0.0, definition.MaximumThrustN);
        Assert.Equal(0.0, definition.ThrustLagS);
        Assert.Null(definition.ThrustTable);
    }

    [Fact]
    public void GeneratedAssetPinsReferenceStateInertiaFuelAndGeometry()
    {
        string yaml = GeneratedYaml();
        Assert.Contains("TRACK B2 DERIVED F-16A BLOCK 10 CLASS SUPERSONIC PROFILE", yaml);
        Assert.Contains("NOT FLIGHT TEST", yaml);
        Assert.Contains("NASA TP-1538 was not read", yaml);
        Assert.DoesNotContain("allow_mach_term_stacking", yaml);
        Assert.DoesNotContain("\nmaximum_thrust_n:", yaml);
        Assert.DoesNotContain("\nthrust_table:", yaml);
        Assert.DoesNotContain("\nthrust_lag_s:", yaml);

        (AirframeDefinition definition, _, _) = LoadB2();
        Assert.Equal(7300.0, definition.MassKg);
        Assert.Equal(3162.0, definition.Fuel!.Value.CapacityKg);
        Assert.Equal(0.0, definition.Fuel!.Value.FullCgShiftXM);
        AeroTables(definition, out double area, out double span, out double chord, out Vec3d momentReference);
        Assert.Equal(27.870912, area, 9);
        Assert.Equal(9.144, span, 9);
        Assert.Equal(3.450336, chord, 9);
        Assert.Equal(-0.3450336, momentReference.X, 9);
        Assert.Equal(0.0, momentReference.Y, 12);
        Assert.Equal(0.0, momentReference.Z, 12);

        // Combat loading: dry 7300 kg + 2000 kg fuel = 9300 kg gross and the inherited NESC inertia.
        Vec3d empty = definition.InertiaKgM2;
        Vec3d full = definition.Fuel!.Value.FullInertiaKgM2;
        Assert.InRange(empty.X, 10106.0, 10106.1);
        Assert.InRange(empty.Y, 59399.7, 59399.8);
        Assert.InRange(empty.Z, 67153.7, 67153.9);
        Assert.InRange(definition.ProductXzKgM2, 1045.07, 1045.08);
        Assert.InRange(full.X, 14483.4, 14483.5);
        Assert.InRange(full.Y, 85128.7, 85128.8);
        Assert.InRange(full.Z, 96241.5, 96241.6);
        Assert.InRange(definition.FullProductXzKgM2, 1497.75, 1497.76);

        double fraction = (3162.0 - 1162.0) / 3162.0;
        Assert.Equal(12874.8, double.Lerp(empty.X, full.X, fraction), 5);
        Assert.Equal(75673.6, double.Lerp(empty.Y, full.Y, fraction), 5);
        Assert.Equal(85552.1, double.Lerp(empty.Z, full.Z, fraction), 5);
        Assert.Equal(1331.4, double.Lerp(definition.ProductXzKgM2, definition.FullProductXzKgM2, fraction), 5);

        // Inherited subsonic aero block exactly matches the pinned base draft's block.
        string basePath = FindRepoFile(Path.Combine("configs", "f16-test-airframe.yaml"));
        string baseYaml = File.ReadAllText(basePath);
        string baseAero = Slice(baseYaml, "aerodynamics:", "control:");
        string b2Aero = Slice(yaml, "aerodynamics:", "mach_ac_shift:");
        // The generated file inserts its tag comment immediately before mach_ac_shift, so the inherited block
        // is the exact prefix of the slice up to that marker.
        Assert.StartsWith(baseAero.TrimEnd('\n'), b2Aero);
    }

    [Fact]
    public void MachExtensionsCoverDenseTransonicBandAndStayZeroBelow()
    {
        (AirframeDefinition definition, _, _) = LoadB2();
        MachAeroCorrections corrections = definition.MachCorrections!;
        Assert.True(corrections.HasAcShift);
        Assert.True(corrections.HasWaveDrag);
        Assert.False(corrections.AllowMachTermStacking);
        double[] dense = [0.80, 0.85, 0.90, 0.95, 1.00, 1.05, 1.10, 1.15, 1.20, 1.25];
        foreach (double mach in dense)
        {
            Assert.Contains(corrections.AcMachs.ToArray(), m => Math.Abs(m - mach) < 1e-12);
            Assert.Contains(corrections.WaveMachs.ToArray(), m => Math.Abs(m - mach) < 1e-12);
        }

        Assert.Equal(0.0, SampleAc(corrections, 0.80));
        Assert.Equal(0.0, SampleAc(corrections, 0.60));
        Assert.True(SampleAc(corrections, 1.20) > 0.15);
        Assert.InRange(SampleAc(corrections, 2.20), 0.14, 0.19);
        Assert.Equal(0.0, SampleWave(corrections, 0.80, 0.5));
        Assert.Equal(0.0, SampleWave(corrections, 0.50, 1.0));
        Assert.True(SampleWave(corrections, 1.15, 0.0) > 0.02);
        Assert.True(SampleWave(corrections, 1.15, 1.0) > SampleWave(corrections, 1.15, 0.0));
        Assert.True(SampleWave(corrections, 2.20, 0.0) > 0.0);
    }

    [Fact]
    public void DualRegimeDecksHaveIdenticalGridsAndHonestStaticAnchors()
    {
        (AirframeDefinition definition, _, _) = LoadB2();
        DualRegimePropulsion dual = definition.DualRegimePropulsion!;
        Assert.True(dual.HasAfterburnerTables);
        Assert.Equal(0.80, dual.MilThrottle);
        Assert.Equal(0.18, dual.AbMinFraction);
        Assert.Equal(0.8, dual.DryLagUpS);
        Assert.Equal(0.5, dual.DryLagDownS);
        Assert.Equal(0.4, dual.AbLagUpS);
        Assert.Equal(0.25, dual.AbLagDownS);

        // Installed static sea-level anchors: ~61 kN MIL, ~100 kN max AB; idle about 5.5% of MIL.
        dual.Sample(0.0, 0.0, out double idle, out double mil, out double tsfcDry, out double abMax, out double tsfcAb);
        Assert.InRange(idle, 3350.0, 3360.0);
        Assert.InRange(mil, 60999.99, 61000.01);
        Assert.InRange(abMax, 99999.99, 100000.01);
        Assert.InRange(tsfcDry, 2.0e-5, 2.15e-5);
        Assert.InRange(tsfcAb, 6.0e-5, 7.0e-5);
        Assert.True(tsfcAb > tsfcDry);
        Assert.Equal(tsfcDry * mil, dual.MassFlowKgPerS(0.0, 0.0, 1.0, 0.0), 9);
        Assert.Equal(tsfcAb * abMax, dual.MassFlowKgPerS(0.0, 0.0, 1.0, 1.0), 9);

        // Edge checks over the whole table: all knots positive-ordered and strict AB > MIL.
        foreach (double altitude in new[] { 0.0, 4600.0, 10000.0, 11000.0, 18000.0 })
        {
            foreach (double mach in new[] { 0.0, 0.4, 0.8, 0.9, 1.0, 1.2, 1.9, 2.05, 2.2 })
            {
                dual.Sample(altitude, mach, out double knotIdle, out double knotMil, out double knotDry, out double knotAbMax, out double knotAb);
                Assert.True(knotIdle >= 0.0);
                Assert.True(knotMil > knotIdle);
                Assert.True(knotAbMax > knotMil);
                Assert.True(knotDry > 0.0);
                Assert.True(knotAb >= knotDry);
                Assert.True(double.IsFinite(dual.ThrustN(altitude, mach, 1.0, 1.0)));
            }
        }
    }

    [Fact]
    public void GenericFbwFinalAssetAuthorsNineByNegativeThreeLimitsAndEngineBackedThermalTemplate()
    {
        (AirframeDefinition definition, _, _) = LoadB2();
        ControlSystem control = definition.Control!;
        LoadFactorLaw law = control.LoadFactor!.Value;
        Assert.Equal(9.0, law.MaximumLin);
        Assert.Equal(-3.0, law.MinimumLin);
        Assert.Equal(0.10, law.KneeLin);
        // B2R_4 baked the reviewed B2R_3 winner gains into the out-of-tree generic FBW.
        Assert.Equal(0.0635, law.ProportionalLin);
        Assert.Equal(0.3155, law.IntegralPerS);
        Assert.Equal(1.0472, control.SlewRadPerS.X, 9);
        Assert.Equal(1.3963, control.SlewRadPerS.Y, 9);
        Assert.Equal(2.0944, control.SlewRadPerS.Z, 9);
        Assert.Equal(2.49, control.DampingS.X, 9);
        Assert.Equal(0.35, control.DampingS.Y, 9);
        Assert.Equal(1.5, control.DampingS.Z, 9);
        AlphaLimit alpha = control.Alpha!.Value;
        Assert.Equal(25.0 * Math.PI / 180.0, alpha.MaximumRad, 9);
        Assert.Equal(-8.0 * Math.PI / 180.0, alpha.MinimumRad, 9);
        // Full-stick shaped command with the soft knee remains inside 9/-3 by ~0.024 g.
        double up = law.MaximumLin - law.KneeLin + (law.KneeLin * Math.Tanh(1.0));
        double down = law.MinimumLin + law.KneeLin - (law.KneeLin * Math.Tanh(1.0));
        Assert.InRange(up, 8.97, 8.98);
        Assert.InRange(down, -2.98, -2.97);

        ThermalSourceProfile thermal = definition.ThermalSource!.Value;
        Assert.Equal(0.65, thermal.NozzleExitAreaM2);
        Assert.Equal(480.0, thermal.NozzleIdleTemperatureK);
        Assert.Equal(700.0, thermal.NozzleMilTemperatureK);
        Assert.Equal(1050.0, thermal.NozzleAfterburnerTemperatureK);
        Assert.False(thermal.EnginePowerDriven);
        Assert.False(thermal.EngineNoFuel);
    }

    private static void AeroTables(AirframeDefinition definition, out double area, out double span, out double chord,
        out Vec3d momentReference)
    {
        AerodynamicTables aero = definition.Aerodynamics!;
        area = aero.Reference.AreaM2;
        span = aero.Reference.SpanM;
        chord = aero.Reference.ChordM;
        momentReference = aero.MomentReferenceM;
    }

    private static double SampleAc(MachAeroCorrections corrections, double mach)
    {
        ReadOnlySpan<double> machs = corrections.AcMachs;
        ReadOnlySpan<double> values = corrections.DeltaXAcMac;
        if (mach <= machs[0])
        {
            return values[0];
        }

        for (int i = 1; i < machs.Length; i++)
        {
            if (mach <= machs[i])
            {
                double f = (mach - machs[i - 1]) / (machs[i] - machs[i - 1]);
                return values[i - 1] + (f * (values[i] - values[i - 1]));
            }
        }

        return values[^1];
    }

    private static double SampleWave(MachAeroCorrections corrections, double mach, double cl)
    {
        ReadOnlySpan<double> machs = corrections.WaveMachs;
        ReadOnlySpan<double> cls = corrections.WaveCls;
        ReadOnlySpan<double> values = corrections.DeltaCdWave;
        int im = 0;
        double mf = 0.0;
        if (mach >= machs[^1])
        {
            im = machs.Length - 2;
            mf = 1.0;
        }
        else if (mach > machs[0])
        {
            while (im < machs.Length - 2 && mach > machs[im + 1])
            {
                im++;
            }

            mf = (mach - machs[im]) / (machs[im + 1] - machs[im]);
        }

        int ic = 0;
        double cf = 0.0;
        if (cl >= cls[^1])
        {
            ic = cls.Length - 2;
            cf = 1.0;
        }
        else if (cl > cls[0])
        {
            while (ic < cls.Length - 2 && cl > cls[ic + 1])
            {
                ic++;
            }

            cf = (cl - cls[ic]) / (cls[ic + 1] - cls[ic]);
        }

        int stride = cls.Length;
        return ((1 - mf) * (1 - cf) * values[(im * stride) + ic]) +
            ((1 - mf) * cf * values[(im * stride) + ic + 1]) +
            (mf * (1 - cf) * values[((im + 1) * stride) + ic]) +
            (mf * cf * values[((im + 1) * stride) + ic + 1]);
    }

    private static string Slice(string yaml, string startMarker, string endMarker)
    {
        string normalized = yaml.Replace("\r\n", "\n", StringComparison.Ordinal);
        int start = normalized.IndexOf("\n" + startMarker + "\n", StringComparison.Ordinal);
        Assert.True(start >= 0, $"missing marker {startMarker}");
        start += 1;
        int end = normalized.IndexOf("\n" + endMarker + "\n", start + startMarker.Length, StringComparison.Ordinal);
        Assert.True(end >= 0, $"missing marker {endMarker}");
        return string.Concat(normalized.AsSpan(start, end - start), "\n");
    }

    private static string FindRepoFile(string relative)
    {
        foreach (string start in new[] { AppContext.BaseDirectory, Directory.GetCurrentDirectory() })
        {
            for (DirectoryInfo? directory = new(start); directory is not null; directory = directory.Parent)
            {
                string candidate = Path.Combine(directory.FullName, relative);
                if (File.Exists(candidate))
                {
                    return candidate;
                }
            }
        }

        throw new InvalidOperationException($"Could not locate repository file {relative}.");
    }
}
