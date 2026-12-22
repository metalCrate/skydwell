using System;
using System.Buffers.Binary;
using System.Collections.Generic;
using System.Globalization;
using System.IO;
using System.Linq;
using SimCli;
using SimCore;
using SimCore.Contracts;
using Xunit;

namespace SimTests;

// Independent verification of the approved Track B1 contract (artifacts/b1-design-contract.md,
// finalised in Docs/AIRFRAME_SCHEMA.md and Docs/CONTRACTS.md): strict authoring/YAML rules,
// raw pack sections 29/30, dual/Mach flight state in snapshots and warmed allocation gates.
public sealed class B1ContractTests
{
    private const double Dt = 1.0 / 120;

#if SIM_INVARIANTS
    private const uint ExpectedBuildId = 2;
#else
    private const uint ExpectedBuildId = 1;
#endif

    // ---- authoring blocks -------------------------------------------------------------------

    private const string AcMachLine =
        "  mach: [0.80, 0.85, 0.90, 0.95, 1.00, 1.05, 1.10, 1.15, 1.20, 1.25]";

    private const string AcBlock = """
        mach_ac_shift:
          mach: [0.80, 0.85, 0.90, 0.95, 1.00, 1.05, 1.10, 1.15, 1.20, 1.25]
          delta_x_ac_mac: [-0.020, -0.018, -0.016, -0.014, -0.012, -0.010, -0.008, -0.006, -0.004, -0.002]
          delta_cm0: [0.003, 0.003, 0.004, 0.004, 0.005, 0.005, 0.004, 0.004, 0.003, 0.003]
        """;

    private const string WaveBlock = """
        mach_wave_drag:
          cl: [-0.5, 0.0, 0.5, 1.0, 1.5]
          rows:
            - { mach: 0.80, delta_cd_wave: [0.000, 0.004, 0.008, 0.012, 0.016] }
            - { mach: 0.85, delta_cd_wave: [0.002, 0.006, 0.010, 0.014, 0.018] }
            - { mach: 0.90, delta_cd_wave: [0.004, 0.008, 0.012, 0.016, 0.020] }
            - { mach: 0.95, delta_cd_wave: [0.008, 0.012, 0.016, 0.020, 0.024] }
            - { mach: 1.00, delta_cd_wave: [0.012, 0.016, 0.020, 0.024, 0.028] }
            - { mach: 1.05, delta_cd_wave: [0.014, 0.018, 0.022, 0.026, 0.030] }
            - { mach: 1.10, delta_cd_wave: [0.012, 0.016, 0.020, 0.024, 0.028] }
            - { mach: 1.15, delta_cd_wave: [0.010, 0.014, 0.018, 0.022, 0.026] }
            - { mach: 1.20, delta_cd_wave: [0.008, 0.012, 0.016, 0.020, 0.024] }
            - { mach: 1.25, delta_cd_wave: [0.006, 0.010, 0.014, 0.018, 0.022] }
        """;

    private const string DualFuelBlock = """
        fuel:
          capacity_kg: 200
          full_inertia: { x_kg_m2: 2000, y_kg_m2: 2500, z_kg_m2: 4000 }
          full_cg_shift_x_m: 0.5
        """;

    private const string DualBlock = """
        dual_regime_propulsion:
          mil_throttle: 0.8
          ab_min_fraction: 0.1
          dry_lag_up_s: 0.5
          dry_lag_down_s: 0.6
          ab_lag_up_s: 0.3
          ab_lag_down_s: 0.4
          dry_idle_thrust_table:
            mach: [0.0, 0.8, 1.6]
            rows:
              - { altitude_m: 0, thrust_n: [200, 180, 160] }
              - { altitude_m: 10000, thrust_n: [100, 90, 80] }
          dry_mil_thrust_table:
            mach: [0.0, 0.8, 1.6]
            rows:
              - { altitude_m: 0, thrust_n: [12000, 14000, 16000] }
              - { altitude_m: 10000, thrust_n: [5000, 6000, 7000] }
          tsfc_dry_kg_per_n_s_table:
            mach: [0.0, 0.8, 1.6]
            rows:
              - { altitude_m: 0, tsfc_kg_per_n_s: [0.00003, 0.000035, 0.00004] }
              - { altitude_m: 10000, tsfc_kg_per_n_s: [0.000025, 0.00003, 0.000035] }
          ab_max_thrust_table:
            mach: [0.0, 0.8, 1.6]
            rows:
              - { altitude_m: 0, thrust_n: [20000, 24000, 28000] }
              - { altitude_m: 10000, thrust_n: [9000, 11000, 13000] }
          tsfc_ab_total_kg_per_n_s_table:
            mach: [0.0, 0.8, 1.6]
            rows:
              - { altitude_m: 0, tsfc_kg_per_n_s: [0.00008, 0.00009, 0.0001] }
              - { altitude_m: 10000, tsfc_kg_per_n_s: [0.00006, 0.00007, 0.00008] }
        """;

    private static readonly double[] DenseMach =
        [0.80, 0.85, 0.90, 0.95, 1.00, 1.05, 1.10, 1.15, 1.20, 1.25];

    private static readonly double[] AcDeltaX = [-0.020, -0.018, -0.016, -0.014, -0.012, -0.010, -0.008, -0.006, -0.004, -0.002];
    private static readonly double[] AcDeltaCm0 = [0.003, 0.003, 0.004, 0.004, 0.005, 0.005, 0.004, 0.004, 0.003, 0.003];

    private static readonly double[] WaveCl = [-0.5, 0.0, 0.5, 1.0, 1.5];
    private static readonly double[] WaveValues =
    [
        0.000, 0.004, 0.008, 0.012, 0.016,
        0.002, 0.006, 0.010, 0.014, 0.018,
        0.004, 0.008, 0.012, 0.016, 0.020,
        0.008, 0.012, 0.016, 0.020, 0.024,
        0.012, 0.016, 0.020, 0.024, 0.028,
        0.014, 0.018, 0.022, 0.026, 0.030,
        0.012, 0.016, 0.020, 0.024, 0.028,
        0.010, 0.014, 0.018, 0.022, 0.026,
        0.008, 0.012, 0.016, 0.020, 0.024,
        0.006, 0.010, 0.014, 0.018, 0.022,
    ];

    private static readonly double[] DualMachs = [0.0, 0.8, 1.6];
    private static readonly double[] DualAltitudes = [0.0, 10000.0];
    private static readonly double[] DualIdle = [200, 180, 160, 100, 90, 80];
    private static readonly double[] DualMil = [12000, 14000, 16000, 5000, 6000, 7000];
    private static readonly double[] DualTsfcDry = [0.00003, 0.000035, 0.00004, 0.000025, 0.00003, 0.000035];
    private static readonly double[] DualAbMax = [20000, 24000, 28000, 9000, 11000, 13000];
    private static readonly double[] DualTsfcAb = [0.00008, 0.00009, 0.0001, 0.00006, 0.00007, 0.00008];

    private static readonly PlayerInput DryInput = new() { ThrottleLin = 0.3 };
    private static readonly PlayerInput AbInput = new() { ThrottleLin = 1.0, PitchLin = 0.1 };
    private static readonly PlayerInput MidInput = new() { ThrottleLin = 0.9, RollLin = 0.15 };

    // ---- strict YAML and round trip -----------------------------------------------------------

    [Fact]
    public void MachCorrectionsRoundTripFromYamlWithDefaultsAndExplicitStacking()
    {
        // Neither block overlaps per-term Mach axes: a table with no Mach terms accepts AC shift alone.
        AirframeDefinition acOnly = LoadAirframe(ConfigBaker.Bake(TableAirframeYaml() + "\n" + AcBlock));
        Assert.True(acOnly.HasMachCorrections);
        MachAeroCorrections ac = acOnly.MachCorrections!;
        Assert.True(ac.HasAcShift);
        Assert.False(ac.HasWaveDrag);
        Assert.False(ac.AllowMachTermStacking);
        Assert.Equal(DenseMach, ac.AcMachs.ToArray());
        Assert.Equal(AcDeltaX, ac.DeltaXAcMac.ToArray());
        Assert.Equal(AcDeltaCm0, ac.DeltaCm0.ToArray());

        // delta_cm0 is optional and defaults to zero at every AC knot.
        string noCm0 = RemoveFirst(AcBlock, "\n  delta_cm0: [0.003, 0.003, 0.004, 0.004, 0.005, 0.005, 0.004, 0.004, 0.003, 0.003]");
        Assert.NotEqual(AcBlock, noCm0);
        MachAeroCorrections defaulted = LoadAirframe(ConfigBaker.Bake(TableAirframeYaml() + "\n" + noCm0)).MachCorrections!;
        Assert.True(defaulted.HasAcShift);
        Assert.Equal(DenseMach, defaulted.AcMachs.ToArray());
        Assert.Equal(AcDeltaX, defaulted.DeltaXAcMac.ToArray());
        Assert.Equal(new double[DenseMach.Length], defaulted.DeltaCm0.ToArray());

        // Both blocks on the overlapping fixture require explicit allow_mach_term_stacking: true.
        string allowedYaml = TableAirframeYaml(cxMach: true, cmMach: true) + "\nallow_mach_term_stacking: true\n" + AcBlock + "\n" + WaveBlock;
        MachAeroCorrections both = LoadAirframe(ConfigBaker.Bake(allowedYaml)).MachCorrections!;
        Assert.True(both.HasAcShift);
        Assert.True(both.HasWaveDrag);
        Assert.True(both.AllowMachTermStacking);
        Assert.Equal(DenseMach, both.AcMachs.ToArray());
        Assert.Equal(AcDeltaX, both.DeltaXAcMac.ToArray());
        Assert.Equal(AcDeltaCm0, both.DeltaCm0.ToArray());
        Assert.Equal(DenseMach, both.WaveMachs.ToArray());
        Assert.Equal(WaveCl, both.WaveCls.ToArray());
        Assert.Equal(WaveValues, both.DeltaCdWave.ToArray());
        Assert.Equal(0.012, both.EvaluateWaveDrag(0.90, 0.5), 12);
        Assert.Equal(0.022, both.EvaluateWaveDrag(1.05, 0.5), 12);
        Assert.Equal(0.016, both.EvaluateWaveDrag(0.925, 0.75), 12);

        byte[] pack = ConfigBaker.Bake(allowedYaml);
        RawSection mach = Assert.Single(ParseSections(pack), section => section.Id == 29);
        Assert.Equal((ushort)1, mach.Flags);
        Assert.Equal((ushort)1, mach.Version);

        // A Mach-terminated airframe that never authors corrections stays a legacy pack.
        AirframeDefinition plain = LoadAirframe(ConfigBaker.Bake(TableAirframeYaml(cxMach: true, cmMach: true)));
        Assert.False(plain.HasMachCorrections);
        Assert.Null(plain.MachCorrections);
        List<RawSection> plainSections = ParseSections(ConfigBaker.Bake(TableAirframeYaml(cxMach: true, cmMach: true)));
        Assert.DoesNotContain(plainSections, section => section.Id is 29 or 30);
    }

    [Fact]
    public void MachCorrectionsYamlRejectsMalformedKnotsGridsAndStacking()
    {
        string plain = TableAirframeYaml();
        var cases = new List<(string Name, string Yaml)>
        {
            ("AC missing mach", plain + "\n" + RemoveFirst(AcBlock, AcMachLine + "\n")),
            ("AC missing delta_x_ac_mac", plain + "\n" + RemoveFirst(AcBlock,
                "  delta_x_ac_mac: [-0.020, -0.018, -0.016, -0.014, -0.012, -0.010, -0.008, -0.006, -0.004, -0.002]\n")),
            ("AC delta_x length mismatch", plain + "\n" + ReplaceFirst(AcBlock, ", -0.002]", "]")),
            ("AC delta_cm0 length mismatch", plain + "\n" + ReplaceFirst(AcBlock, "0.005, 0.004, 0.004, 0.003, 0.003]", "0.005, 0.004, 0.004, 0.003]")),
            ("AC NaN value", plain + "\n" + ReplaceFirst(AcBlock, "0.003, 0.003, 0.004", "NaN, 0.003, 0.004")),
            ("AC infinite value", plain + "\n" + ReplaceFirst(AcBlock, "-0.020,", "Infinity,")),
            ("AC missing interior 0.85 knot", plain + "\n" + ReplaceFirst(ReplaceFirst(ReplaceFirst(AcBlock, "0.85, ", ""), "-0.018, ", ""), "0.003, 0.003,", "0.003,")),
            ("AC missing upper 1.25 knot", plain + "\n" + ReplaceFirst(ReplaceFirst(ReplaceFirst(AcBlock, ", 1.25]", "]"), ", -0.002]", "]"), "0.003, 0.003]", "0.003]")),
            ("AC duplicate knot", plain + "\n" + ReplaceFirst(AcBlock, "0.85", "0.80")),
            ("AC decreasing knots", plain + "\n" + ReplaceFirst(AcBlock, "0.85, 0.90", "0.90, 0.85")),
            ("allow stacking without a block", plain + "\nallow_mach_term_stacking: true"),
            ("allow stacking non-boolean", plain + "\nallow_mach_term_stacking: yes\n" + AcBlock),
            ("AC unknown key", plain + "\n" + ReplaceFirst(AcBlock, "mach_ac_shift:\n", "mach_ac_shift:\n  unexpected_key: 1\n")),
            ("wave missing cl", plain + "\n" + RemoveFirst(WaveBlock, "  cl: [-0.5, 0.0, 0.5, 1.0, 1.5]\n")),
            ("wave cl not strictly increasing", plain + "\n" + ReplaceFirst(WaveBlock, "cl: [-0.5, 0.0, 0.5, 1.0, 1.5]", "cl: [-0.5, 0.0, 0.5, 0.5, 1.5]")),
            ("wave cl non-finite", plain + "\n" + ReplaceFirst(WaveBlock, "cl: [-0.5, 0.0, 0.5, 1.0, 1.5]", "cl: [-0.5, 0.0, 0.5, NaN, 1.5]")),
            ("wave missing 0.80 row", plain + "\n" + RemoveFirst(WaveBlock, "    - { mach: 0.80, delta_cd_wave: [0.000, 0.004, 0.008, 0.012, 0.016] }\n")),
            ("wave row off the dense grid", plain + "\n" + ReplaceFirst(WaveBlock, "{ mach: 0.80,", "{ mach: 0.82,")),
            ("wave duplicate row Mach", plain + "\n" + ReplaceFirst(WaveBlock, "{ mach: 1.25,", "{ mach: 1.20,")),
            ("wave row shorter than cl", plain + "\n" + ReplaceFirst(WaveBlock,
                "delta_cd_wave: [0.000, 0.004, 0.008, 0.012, 0.016] }", "delta_cd_wave: [0.000, 0.004, 0.008, 0.012] }")),
            ("wave negative increment", plain + "\n" + ReplaceFirst(WaveBlock, "delta_cd_wave: [0.000,", "delta_cd_wave: [-0.001,")),
            ("wave NaN increment", plain + "\n" + ReplaceFirst(WaveBlock, "delta_cd_wave: [0.000,", "delta_cd_wave: [NaN,")),
            ("wave unknown row key", plain + "\n" + ReplaceFirst(WaveBlock, "delta_cd_wave: [0.000, 0.004, 0.008, 0.012, 0.016] }", "delta_cd_wave: [0.000, 0.004, 0.008, 0.012, 0.016], unexpected: 1 }")),
            ("wave unknown block key", plain + "\n" + ReplaceFirst(WaveBlock, "mach_wave_drag:\n", "mach_wave_drag:\n  unexpected_key: 1\n")),
        };

        // Overlap guards: the default rejects only the overlapping coefficient, and explicit
        // allow_mach_term_stacking: false behaves exactly like omission.
        string cmMach = TableAirframeYaml(cmMach: true);
        string cxMach = TableAirframeYaml(cxMach: true);
        cases.Add(("AC overlapping Cm Mach term by default", cmMach + "\n" + AcBlock));
        cases.Add(("AC overlapping Cm Mach term with allow false", cmMach + "\nallow_mach_term_stacking: false\n" + AcBlock));
        cases.Add(("wave overlapping Cx Mach term by default", cxMach + "\n" + WaveBlock));
        cases.Add(("wave overlapping Cx Mach term with allow false", cxMach + "\nallow_mach_term_stacking: false\n" + WaveBlock));

        foreach ((string name, string yaml) in cases)
        {
            AssertRejectedYaml(name, yaml);
        }

        // Neither key is valid on a station airframe, even with the non-overlapping combination.
        string station = SyntheticStation();
        AssertRejectedYaml("station airframe AC shift", station + "\n" + AcBlock);
        AssertRejectedYaml("station airframe wave drag", station + "\n" + WaveBlock);

        // Per-coefficient guard does not over-reject the independent axis: AC shift may coexist
        // with per-term Cx Mach tables, and wave drag with per-term Cm Mach tables.
        Assert.True(LoadAirframe(ConfigBaker.Bake(cxMach + "\n" + AcBlock)).MachCorrections is { HasAcShift: true, HasWaveDrag: false, AllowMachTermStacking: false });
        Assert.True(LoadAirframe(ConfigBaker.Bake(cmMach + "\n" + WaveBlock)).MachCorrections is { HasAcShift: false, HasWaveDrag: true, AllowMachTermStacking: false });
    }

    [Fact]
    public void DualRegimeYamlRoundTripsStationTableAndMilOnlyEngines()
    {
        // Station airframe: synthetic geometry, thrust removed, fuel + dual block added at root.
        string stationDual = AttachDual(RemoveLegacyThrust(SyntheticStation()), DualFuelBlock, DualBlock);
        byte[] stationPack = ConfigBaker.Bake(stationDual);
        Assert.Equal(5, Schema(stationPack));
        Assert.Equal([1, 30], ParseSections(stationPack).Select(section => (int)section.Id).ToArray());
        AirframeDefinition station = LoadAirframe(stationPack);
        AssertDualDefinition(station, expectedCapacityKg: 200, hasAfterburner: true);
        AssertDualValues(station.DualRegimePropulsion!);

        // Table airframe: same engine block on the schema-10 fixture.
        string tableDual = AttachDual(TableAirframeYaml(includeThrust: false), DualFuelBlock, DualBlock);
        byte[] tablePack = ConfigBaker.Bake(tableDual);
        Assert.Equal(10, Schema(tablePack));
        RawSection engineSection = Assert.Single(ParseSections(tablePack), section => section.Id == 30);
        Assert.Equal((ushort)1, engineSection.Flags);
        Assert.Equal((ushort)1, engineSection.Version);
        AirframeDefinition table = LoadAirframe(tablePack);
        AssertDualDefinition(table, expectedCapacityKg: 200, hasAfterburner: true);
        AssertDualValues(table.DualRegimePropulsion!);

        // mil_throttle == 1: AB tables and ab_min_fraction omitted; optional explicit zero accepted.
        string milOnlyBlock = MilOnlyBlock(DualBlock, explicitZeroAbMin: false);
        string milOnly = AttachDual(TableAirframeYaml(includeThrust: false), DualFuelBlock, milOnlyBlock);
        AirframeDefinition mil = LoadAirframe(ConfigBaker.Bake(milOnly));
        AssertDualDefinition(mil, expectedCapacityKg: 200, hasAfterburner: false);
        DualRegimePropulsion noAb = mil.DualRegimePropulsion!;
        Assert.Equal(1.0, noAb.MilThrottle);
        Assert.Equal(0.0, noAb.AbMinFraction);
        Assert.Equal(DualMachs, noAb.Machs.ToArray());
        Assert.Equal(DualAltitudes, noAb.AltitudesM.ToArray());
        Assert.Empty(noAb.AbMaxThrustN.ToArray());
        Assert.Empty(noAb.TsfcAbTotalKgPerNs.ToArray());
        noAb.Sample(5000, 0.4, out double tIdle, out double tMil, out double tsfcDry, out double tabMax, out double tsfcAb);
        Assert.Equal(142.5, tIdle, 12);
        Assert.Equal(9250, tMil, 9);
        Assert.Equal(tMil, tabMax);
        Assert.Equal(tsfcDry, tsfcAb, 15);
        noAb.CommandFractions(0.35, out double dry35, out double ab35);
        Assert.Equal(0.35, dry35, 12);
        Assert.Equal(0.0, ab35);
        noAb.CommandFractions(1.0, out double dryFull, out double abFull);
        Assert.Equal(1.0, dryFull, 12);
        Assert.Equal(0.0, abFull);
        Assert.Equal(4696.25, noAb.ThrustN(5000, 0.4, 0.5, 0.7), 9);
        Assert.Equal(tsfcDry * 4696.25, noAb.MassFlowKgPerS(5000, 0.4, 0.5, 0.7), 12);

        string explicitZero = AttachDual(TableAirframeYaml(includeThrust: false), DualFuelBlock, MilOnlyBlock(DualBlock, explicitZeroAbMin: true));
        AirframeDefinition zeroMil = LoadAirframe(ConfigBaker.Bake(explicitZero));
        Assert.False(zeroMil.DualRegimePropulsion!.HasAfterburnerTables);
        Assert.Equal(0.0, zeroMil.DualRegimePropulsion.AbMinFraction);

        // Boundary values: ab_min_fraction defaults to 0, zero lags are legal and TSFC_ab == TSFC_dry is legal.
        string defaultAbMinAndZeroLags = DualBlock
            .Replace("  ab_min_fraction: 0.1\n", "", StringComparison.Ordinal)
            .Replace("  dry_lag_up_s: 0.5\n", "  dry_lag_up_s: 0\n", StringComparison.Ordinal)
            .Replace("  dry_lag_down_s: 0.6\n", "  dry_lag_down_s: 0.0\n", StringComparison.Ordinal)
            .Replace("  ab_lag_up_s: 0.3\n", "  ab_lag_up_s: 0\n", StringComparison.Ordinal)
            .Replace("  ab_lag_down_s: 0.4\n", "  ab_lag_down_s: 0\n", StringComparison.Ordinal)
            .Replace("tsfc_kg_per_n_s: [0.00008, 0.00009, 0.0001]", "tsfc_kg_per_n_s: [0.00003, 0.000035, 0.00004]", StringComparison.Ordinal)
            .Replace("tsfc_kg_per_n_s: [0.00006, 0.00007, 0.00008]", "tsfc_kg_per_n_s: [0.000025, 0.00003, 0.000035]", StringComparison.Ordinal);
        Assert.Equal(0.0, LoadAirframe(ConfigBaker.Bake(AttachDual(TableAirframeYaml(includeThrust: false), DualFuelBlock, defaultAbMinAndZeroLags))).DualRegimePropulsion!.AbMinFraction);
        DualRegimePropulsion boundary = LoadAirframe(ConfigBaker.Bake(AttachDual(TableAirframeYaml(includeThrust: false), DualFuelBlock, defaultAbMinAndZeroLags))).DualRegimePropulsion!;
        Assert.Equal(0.0, boundary.DryLagUpS);
        Assert.Equal(0.0, boundary.AbLagDownS);
        // Full dry power flow equals TSFC_dry * T_mil exactly when TSFC_ab_total == TSFC_dry.
        Assert.Equal(boundary.TsfcDryKgPerNs[0] * boundary.AbMaxThrustN[0], boundary.MassFlowKgPerS(0, 0, 1, 1), 12);
    }

    private static void AssertDualDefinition(AirframeDefinition definition, double expectedCapacityKg, bool hasAfterburner)
    {
        Assert.True(definition.HasDualRegimePropulsion);
        DualRegimePropulsion dual = definition.DualRegimePropulsion!;
        Assert.Equal(hasAfterburner, dual.HasAfterburnerTables);
        Assert.Equal(0.0, definition.MaximumThrustN);
        Assert.Equal(0.0, definition.ThrustLagS);
        Assert.Null(definition.ThrustTable);
        Assert.NotNull(definition.Fuel);
        Assert.Equal(expectedCapacityKg, definition.Fuel!.Value.CapacityKg);
        Assert.Equal(0.0, definition.Fuel.Value.MaximumFlowKgPerS);
        Assert.Equal(2000, definition.Fuel.Value.FullInertiaKgM2.X);
        Assert.Equal(2500, definition.Fuel.Value.FullInertiaKgM2.Y);
        Assert.Equal(4000, definition.Fuel.Value.FullInertiaKgM2.Z);
        Assert.Equal(0.5, definition.Fuel.Value.FullCgShiftXM);
    }

    private static void AssertDualValues(DualRegimePropulsion dual)
    {
        Assert.Equal(0.8, dual.MilThrottle);
        Assert.Equal(0.1, dual.AbMinFraction);
        Assert.Equal(0.5, dual.DryLagUpS);
        Assert.Equal(0.6, dual.DryLagDownS);
        Assert.Equal(0.3, dual.AbLagUpS);
        Assert.Equal(0.4, dual.AbLagDownS);
        Assert.Equal(DualMachs, dual.Machs.ToArray());
        Assert.Equal(DualAltitudes, dual.AltitudesM.ToArray());
        Assert.Equal(DualIdle, dual.DryIdleThrustN.ToArray());
        Assert.Equal(DualMil, dual.DryMilThrustN.ToArray());
        Assert.Equal(DualTsfcDry, dual.TsfcDryKgPerNs.ToArray());
        Assert.Equal(DualAbMax, dual.AbMaxThrustN.ToArray());
        Assert.Equal(DualTsfcAb, dual.TsfcAbTotalKgPerNs.ToArray());

        // Bilinear interior sample: altitude halfway 0..10000, Mach halfway 0..0.8.
        dual.Sample(5000, 0.4, out double idle, out double mil, out double tsfcDry, out double abMax, out double tsfcAb);
        Assert.Equal(142.5, idle, 12);
        Assert.Equal(9250, mil, 9);
        Assert.Equal(0.00003, tsfcDry, 15);
        Assert.Equal(16000, abMax, 9);
        Assert.Equal(0.000075, tsfcAb, 15);

        // Single-valued split, clamped at [0,1]; the same command always gives the same split (no hysteresis).
        (double Throttle, double Dry, double Ab)[] splits =
        [
            (-1.0, 0.0, 0.0), (0.0, 0.0, 0.0), (0.4, 0.5, 0.0), (0.8, 1.0, 0.0), (0.9, 1.0, 0.55), (1.0, 1.0, 1.0), (1.5, 1.0, 1.0)
        ];
        foreach ((double throttle, double dry, double ab) in splits)
        {
            dual.CommandFractions(throttle, out double dryCommand, out double abCommand);
            Assert.Equal(dry, dryCommand, 12);
            Assert.Equal(ab, abCommand, 12);
        }

        dual.CommandFractions(0.9, out _, out double abUp);
        dual.CommandFractions(0.4, out double dryDown, out double abDown);
        dual.CommandFractions(0.9, out _, out double abAgain);
        Assert.Equal(0.55, abUp, 12);
        Assert.Equal(abUp, abAgain, 12);
        Assert.Equal(0.0, abDown);
        Assert.Equal(0.5, dryDown, 12);

        // Thrust and mass-flow identities from the contract at the interior sample.
        Assert.Equal(mil, dual.ThrustN(5000, 0.4, 1.0, 0.0), 9);
        Assert.Equal(abMax, dual.ThrustN(5000, 0.4, 1.0, 1.0), 9);
        Assert.Equal(4696.25, dual.ThrustN(5000, 0.4, 0.5, 0.0), 9);
        Assert.Equal(9250 + (0.55 * (16000 - 9250)), dual.ThrustN(5000, 0.4, 1.0, 0.55), 9);
        Assert.Equal(tsfcDry * mil, dual.MassFlowKgPerS(5000, 0.4, 1.0, 0.0), 12);
        Assert.Equal(tsfcAb * abMax, dual.MassFlowKgPerS(5000, 0.4, 1.0, 1.0), 12);
        Assert.Equal((tsfcDry * 4696.25) + (0.55 * ((tsfcAb * abMax) - (tsfcDry * mil))), dual.MassFlowKgPerS(5000, 0.4, 0.5, 0.55), 12);
    }

    [Fact]
    public void DualRegimeYamlRejectsForbiddenLegacyKeysFuelProblemsAndBadEnvelopeValues()
    {
        string table = TableAirframeYaml(includeThrust: false);
        string valid = AttachDual(table, DualFuelBlock, DualBlock);
        var cases = new List<(string Name, string Yaml)>
        {
            ("missing fuel with dual", TableAirframeYaml(includeThrust: false) + "\n" + DualBlock),
            ("zero fuel capacity", AttachDual(table, DualFuelBlock.Replace("capacity_kg: 200", "capacity_kg: 0", StringComparison.Ordinal), DualBlock)),
            ("negative fuel capacity", AttachDual(table, DualFuelBlock.Replace("capacity_kg: 200", "capacity_kg: -5", StringComparison.Ordinal), DualBlock)),
            ("legacy maximum_thrust_n with dual", valid + "\nmaximum_thrust_n: 1\n"),
            ("legacy thrust_lag_s with dual", valid + "\nthrust_lag_s: 0.5\n"),
            ("legacy thrust_lag_ms with dual", valid + "\nthrust_lag_ms: 500\n"),
            ("legacy thrust_table with dual", valid + "\nthrust_table:\n  mach: [0.0, 1.0]\n  rows:\n    - { altitude_m: 0, multiplier_lin: [1.0, 1.0] }\n"),
            ("legacy fuel.maximum_flow_kg_per_s with dual", valid.Replace("  capacity_kg: 200\n", "  capacity_kg: 200\n  maximum_flow_kg_per_s: 24\n", StringComparison.Ordinal)),
            ("dual unknown block key", AttachDual(table, DualFuelBlock, ReplaceFirst(DualBlock, "  mil_throttle: 0.8\n", "  mil_throttle: 0.8\n  unexpected_key: 1\n"))),
            ("mil_throttle zero", AttachDual(table, DualFuelBlock, ReplaceFirst(DualBlock, "mil_throttle: 0.8", "mil_throttle: 0.0"))),
            ("mil_throttle negative", AttachDual(table, DualFuelBlock, ReplaceFirst(DualBlock, "mil_throttle: 0.8", "mil_throttle: -0.1"))),
            ("mil_throttle above one", AttachDual(table, DualFuelBlock, ReplaceFirst(DualBlock, "mil_throttle: 0.8", "mil_throttle: 1.01"))),
            ("mil_throttle NaN", AttachDual(table, DualFuelBlock, ReplaceFirst(DualBlock, "mil_throttle: 0.8", "mil_throttle: NaN"))),
            ("mil_throttle missing", AttachDual(table, DualFuelBlock, ReplaceFirst(DualBlock, "  mil_throttle: 0.8\n", ""))),
            ("mil_throttle one with AB tables", AttachDual(table, DualFuelBlock, ReplaceFirst(DualBlock, "mil_throttle: 0.8", "mil_throttle: 1.0"))),
            ("mil_throttle one with nonzero ab_min", AttachDual(table, DualFuelBlock, ReplaceFirst(MilOnlyBlock(DualBlock, explicitZeroAbMin: false), "mil_throttle: 1.0\n", "mil_throttle: 1.0\n  ab_min_fraction: 0.1\n"))),
            ("mil_throttle one with ab_max table", AttachDual(table, DualFuelBlock, MilOnlyBlock(DualBlock, explicitZeroAbMin: false) + "\n" + TableSection(DualBlock, "ab_max_thrust_table"))),
            ("mil_throttle one with ab TSFC table", AttachDual(table, DualFuelBlock, MilOnlyBlock(DualBlock, explicitZeroAbMin: false) + "\n" + TableSection(DualBlock, "tsfc_ab_total_kg_per_n_s_table"))),
            ("ab_min_fraction negative", AttachDual(table, DualFuelBlock, ReplaceFirst(DualBlock, "ab_min_fraction: 0.1", "ab_min_fraction: -0.1"))),
            ("ab_min_fraction above one", AttachDual(table, DualFuelBlock, ReplaceFirst(DualBlock, "ab_min_fraction: 0.1", "ab_min_fraction: 1.1"))),
            ("ab_min_fraction NaN", AttachDual(table, DualFuelBlock, ReplaceFirst(DualBlock, "ab_min_fraction: 0.1", "ab_min_fraction: NaN"))),
            ("dry_lag_up_s negative", AttachDual(table, DualFuelBlock, ReplaceFirst(DualBlock, "dry_lag_up_s: 0.5", "dry_lag_up_s: -0.1"))),
            ("dry_lag_down_s NaN", AttachDual(table, DualFuelBlock, ReplaceFirst(DualBlock, "dry_lag_down_s: 0.6", "dry_lag_down_s: NaN"))),
            ("ab_lag_up_s negative", AttachDual(table, DualFuelBlock, ReplaceFirst(DualBlock, "ab_lag_up_s: 0.3", "ab_lag_up_s: -1.0"))),
            ("ab_lag_down_s missing", AttachDual(table, DualFuelBlock, ReplaceFirst(DualBlock, "  ab_lag_down_s: 0.4\n", ""))),
            ("ab_lag_down_s infinite", AttachDual(table, DualFuelBlock, ReplaceFirst(DualBlock, "ab_lag_down_s: 0.4", "ab_lag_down_s: Infinity"))),
            ("mil below one missing ab_max", AttachDual(table, DualFuelBlock, ReplaceTable(DualBlock, "ab_max_thrust_table", null))),
            ("mil below one missing ab TSFC", AttachDual(table, DualFuelBlock, ReplaceTable(DualBlock, "tsfc_ab_total_kg_per_n_s_table", null))),
            ("missing dry_mil table", AttachDual(table, DualFuelBlock, ReplaceTable(DualBlock, "dry_mil_thrust_table", null))),
            ("missing dry idle rows", AttachDual(table, DualFuelBlock, ReplaceTable(DualBlock, "dry_idle_thrust_table",
                "  dry_idle_thrust_table:\n    mach: [0.0, 0.8, 1.6]\n    rows:\n      - { altitude_m: 0, thrust_n: [200, 180, 160] }"))),
            ("idle thrust negative", AttachDual(table, DualFuelBlock, ReplaceFirst(DualBlock, "thrust_n: [200, 180, 160]", "thrust_n: [-1, 180, 160]"))),
            ("mil thrust equals idle", AttachDual(table, DualFuelBlock, ReplaceFirst(DualBlock, "thrust_n: [12000, 14000, 16000]", "thrust_n: [200, 14000, 16000]"))),
            ("mil thrust below idle", AttachDual(table, DualFuelBlock, ReplaceFirst(DualBlock, "thrust_n: [12000, 14000, 16000]", "thrust_n: [150, 14000, 16000]"))),
            ("mil thrust NaN", AttachDual(table, DualFuelBlock, ReplaceFirst(DualBlock, "thrust_n: [12000, 14000, 16000]", "thrust_n: [NaN, 14000, 16000]"))),
            ("dry TSFC zero", AttachDual(table, DualFuelBlock, ReplaceFirst(DualBlock, "tsfc_kg_per_n_s: [0.00003, 0.000035, 0.00004]", "tsfc_kg_per_n_s: [0.0, 0.000035, 0.00004]"))),
            ("dry TSFC negative", AttachDual(table, DualFuelBlock, ReplaceFirst(DualBlock, "tsfc_kg_per_n_s: [0.00003, 0.000035, 0.00004]", "tsfc_kg_per_n_s: [-0.00003, 0.000035, 0.00004]"))),
            ("dry TSFC NaN", AttachDual(table, DualFuelBlock, ReplaceFirst(DualBlock, "tsfc_kg_per_n_s: [0.00003, 0.000035, 0.00004]", "tsfc_kg_per_n_s: [NaN, 0.000035, 0.00004]"))),
            ("AB max thrust equals mil", AttachDual(table, DualFuelBlock, ReplaceFirst(DualBlock, "thrust_n: [20000, 24000, 28000]", "thrust_n: [12000, 24000, 28000]"))),
            ("AB max thrust below mil", AttachDual(table, DualFuelBlock, ReplaceFirst(DualBlock, "thrust_n: [20000, 24000, 28000]", "thrust_n: [11000, 24000, 28000]"))),
            ("AB TSFC zero", AttachDual(table, DualFuelBlock, ReplaceFirst(DualBlock, "tsfc_kg_per_n_s: [0.00008, 0.00009, 0.0001]", "tsfc_kg_per_n_s: [0.0, 0.00009, 0.0001]"))),
            ("AB TSFC below dry", AttachDual(table, DualFuelBlock, ReplaceFirst(DualBlock, "tsfc_kg_per_n_s: [0.00008, 0.00009, 0.0001]", "tsfc_kg_per_n_s: [0.00002, 0.00009, 0.0001]"))),
            ("AB TSFC NaN", AttachDual(table, DualFuelBlock, ReplaceFirst(DualBlock, "tsfc_kg_per_n_s: [0.00008, 0.00009, 0.0001]", "tsfc_kg_per_n_s: [NaN, 0.00009, 0.0001]"))),
            ("idle row shorter than mach", AttachDual(table, DualFuelBlock, ReplaceFirst(DualBlock, "thrust_n: [200, 180, 160]", "thrust_n: [200, 180]"))),
            ("engine row unknown key", AttachDual(table, DualFuelBlock, ReplaceFirst(DualBlock, "thrust_n: [200, 180, 160] }", "thrust_n: [200, 180, 160], unexpected: 1 }"))),
            ("engine table wrong value key", AttachDual(table, DualFuelBlock, ReplaceFirst(DualBlock, "tsfc_kg_per_n_s: [0.00003, 0.000035, 0.00004]", "thrust_n: [0.00003, 0.000035, 0.00004]"))),
            ("station dual with legacy thrust_table", RemoveLegacyThrust(SyntheticStation()) + "\nthrust_table:\n  mach: [0.0, 1.0]\n  rows:\n    - { altitude_m: 0, multiplier_lin: [1.0, 1.0] }\n" + DualFuelBlock + "\n" + DualBlock),
        };

        // Every grid must be byte-for-byte identical in order and count across all five tables.
        cases.Add(("mil table Mach grid differs", AttachDual(table, DualFuelBlock, ReplaceTable(DualBlock, "dry_mil_thrust_table",
            "  dry_mil_thrust_table:\n    mach: [0.0, 0.8, 1.7]\n    rows:\n      - { altitude_m: 0, thrust_n: [12000, 14000, 16000] }\n      - { altitude_m: 10000, thrust_n: [5000, 6000, 7000] }"))));
        cases.Add(("idle table altitude grid differs", AttachDual(table, DualFuelBlock, ReplaceTable(DualBlock, "dry_idle_thrust_table",
            "  dry_idle_thrust_table:\n    mach: [0.0, 0.8, 1.6]\n    rows:\n      - { altitude_m: 0, thrust_n: [200, 180, 160] }\n      - { altitude_m: 9000, thrust_n: [100, 90, 80] }"))));
        cases.Add(("dry TSFC table Mach order differs", AttachDual(table, DualFuelBlock, ReplaceTable(DualBlock, "tsfc_dry_kg_per_n_s_table",
            "  tsfc_dry_kg_per_n_s_table:\n    mach: [0.8, 0.0, 1.6]\n    rows:\n      - { altitude_m: 0, tsfc_kg_per_n_s: [0.000035, 0.00003, 0.00004] }\n      - { altitude_m: 10000, tsfc_kg_per_n_s: [0.00003, 0.000025, 0.000035] }"))));
        cases.Add(("AB max table altitude count differs", AttachDual(table, DualFuelBlock, ReplaceTable(DualBlock, "ab_max_thrust_table",
            "  ab_max_thrust_table:\n    mach: [0.0, 0.8, 1.6]\n    rows:\n      - { altitude_m: 0, thrust_n: [20000, 24000, 28000] }\n      - { altitude_m: 5000, thrust_n: [14000, 16000, 19000] }\n      - { altitude_m: 10000, thrust_n: [9000, 11000, 13000] }"))));
        cases.Add(("AB TSFC table Mach grid differs", AttachDual(table, DualFuelBlock, ReplaceTable(DualBlock, "tsfc_ab_total_kg_per_n_s_table",
            "  tsfc_ab_total_kg_per_n_s_table:\n    mach: [0.0, 0.8, 1.5]\n    rows:\n      - { altitude_m: 0, tsfc_kg_per_n_s: [0.00008, 0.00009, 0.0001] }\n      - { altitude_m: 10000, tsfc_kg_per_n_s: [0.00006, 0.00007, 0.00008] }"))));

        foreach ((string name, string yaml) in cases)
        {
            AssertRejectedYaml(name, yaml);
        }

        // Positive control: the untouched assembled YAML really is valid.
        Assert.True(LoadAirframe(ConfigBaker.Bake(valid)).HasDualRegimePropulsion);
    }

    // ---- raw pack sections 29 and 30 ----------------------------------------------------------

    [Fact]
    public void RawPackGatingAcceptsZeroLegacyPlaceholdersOnlyBesideAValidEngineSection()
    {
        byte[] legacyFuelPack = ConfigBaker.Bake(TableAirframeYaml() + "\n" + DualFuelBlock.Replace(
            "  capacity_kg: 200\n", "  capacity_kg: 200\n  maximum_flow_kg_per_s: 24\n", StringComparison.Ordinal));
        AirframeDefinition legacyFuel = LoadAirframe(legacyFuelPack);
        Assert.False(legacyFuel.HasDualRegimePropulsion);
        Assert.Equal(4000, legacyFuel.MaximumThrustN);
        Assert.Equal(24, legacyFuel.Fuel!.Value.MaximumFlowKgPerS);

        // Schema 10 table payload prefix: mass 0, inertia 8..32, maximum_thrust_n at 32,
        // thrust_lag_s at 40, product fields 48..64, fuel flag 64, capacity 65..73, max flow 73..81.
        byte[] zeroThrust = PatchDefinitionDouble(legacyFuelPack, 32, 0.0);
        AssertRejectedPack("legacy tank with zero maximum thrust and no engine section", zeroThrust);
        byte[] zeroFlow = PatchDefinitionDouble(legacyFuelPack, 73, 0.0);
        AssertRejectedPack("legacy tank with zero fuel flow and no engine section", zeroFlow);
        byte[] zeroBoth = PatchDefinitionDouble(zeroThrust, 73, 0.0);
        AssertRejectedPack("legacy tank with both zero placeholders and no engine section", zeroBoth);

        // A fuel-less zero-thrust glider is a legal legacy schema-10 pack (pinned by TableFlightTests).
        byte[] glider = ConfigBaker.Bake(TableAirframeYaml(includeThrust: false) + "\nmaximum_thrust_n: 0\n");
        AirframeDefinition gliderDefinition = LoadAirframe(glider);
        Assert.False(gliderDefinition.HasDualRegimePropulsion);
        Assert.Null(gliderDefinition.Fuel);
        Assert.Equal(0.0, gliderDefinition.MaximumThrustN);

        // Valid dual pack: the zero legacy slots are accepted only while section 30 is present and valid.
        string dualYaml = AttachDual(TableAirframeYaml(includeThrust: false), DualFuelBlock, DualBlock);
        byte[] dualPack = ConfigBaker.Bake(dualYaml);
        Assert.Equal([1, 30], ParseSections(dualPack).Select(section => (int)section.Id).ToArray());
        AirframeDefinition dualDefinition = LoadAirframe(dualPack);
        Assert.True(dualDefinition.HasDualRegimePropulsion);
        Assert.Equal(0.0, dualDefinition.MaximumThrustN);
        Assert.Equal(0.0, dualDefinition.ThrustLagS);
        Assert.Equal(0.0, dualDefinition.Fuel!.Value.MaximumFlowKgPerS);

        // Missing section 30 leaves the zero placeholders behind and must be rejected.
        AssertRejectedPack("dual payload without its engine section", BuildWithout(dualPack, 30));
        byte[] bothPack = ConfigBaker.Bake(AttachDual(TableAirframeYaml(includeThrust: false), DualFuelBlock, DualBlock + "\n" + AcBlock));
        Assert.Contains(ParseSections(bothPack), section => section.Id == 29);
        AssertRejectedPack("Mach+dual payload without its engine section", BuildWithout(bothPack, 30));

        // With section 30 present, any nonzero legacy slot is a contradiction.
        AssertRejectedPack("dual pack with nonzero maximum thrust", PatchDefinitionDouble(dualPack, 32, 1.0));
        AssertRejectedPack("dual pack with nonzero thrust lag", PatchDefinitionDouble(dualPack, 40, 0.1));
        AssertRejectedPack("dual pack with nonzero fuel flow", PatchDefinitionDouble(dualPack, 73, 24.0));
        AssertRejectedPack("dual pack with NaN fuel flow", PatchDefinitionDouble(dualPack, 73, double.NaN));
        AssertRejectedPack("dual pack with negative fuel flow", PatchDefinitionDouble(dualPack, 73, -1.0));
    }

    [Fact]
    public void NewSectionsRejectWrongHeaderFieldsRoleAndEmptyPayloads()
    {
        byte[] both = MachAndDualPack();
        foreach (ushort id in new ushort[] { 29, 30 })
        {
            foreach (ushort flags in new ushort[] { 0, 2, 3, 0x0100, 0xFFFF })
            {
                byte[] damaged = MutateSection(both, id, section => section with { Flags = flags });
                AssertRejectedPack($"section {id} flags {flags}", damaged);
            }

            foreach (ushort version in new ushort[] { 0, 2, 7, 0xFFFF })
            {
                byte[] damaged = MutateSection(both, id, section => section with { Version = version });
                AssertRejectedPack($"section {id} version {version}", damaged);
            }

            byte[] empty = MutateSection(both, id, section => section with { Payload = [] });
            AssertRejectedPack($"section {id} empty payload", empty);

            // Section 29/30 are airframe-only: append each to a valid atmosphere pack (id 1 then 29/30).
            byte[] atmosphere = ConfigBaker.Bake(Fixture("FlightFixtures/air.yaml"));
            List<RawSection> atmosphereSections = ParseSections(atmosphere);
            RawSection feature = Assert.Single(ParseSections(both), section => section.Id == id);
            atmosphereSections.Add(feature);
            byte[] foreign = BuildPack(atmosphere, atmosphereSections);
            AssertRejectedPack($"section {id} on an atmosphere pack", foreign, "air.simdef");
        }

        // Positive control.
        Assert.True(LoadAirframe(both).HasDualRegimePropulsion);
        Assert.True(LoadAirframe(both).HasMachCorrections);
    }

    [Fact]
    public void NewSectionPayloadsRejectEveryTruncationTrailingByteAndTrailingPackBytes()
    {
        byte[] both = MachAndDualPack();
        foreach (ushort id in new ushort[] { 29, 30 })
        {
            RawSection section = Assert.Single(ParseSections(both), item => item.Id == id);
            Assert.True(section.Payload.Length > 100);
            for (int cut = 1; cut < section.Payload.Length; cut++)
            {
                byte[] payload = section.Payload.AsSpan(0, section.Payload.Length - cut).ToArray();
                byte[] damaged = MutateSection(both, id, item => item with { Payload = payload });
                AssertRejectedPack($"section {id} truncated by {cut} byte(s)", damaged);
            }

            foreach (int extra in new[] { 1, 2, 3, 7, 8, 9, 32 })
            {
                byte[] payload = [.. section.Payload, .. new byte[extra]];
                byte[] damaged = MutateSection(both, id, item => item with { Payload = payload });
                AssertRejectedPack($"section {id} with {extra} trailing payload byte(s)", damaged);
            }
        }

        // Raw bytes appended after the last section without updating the header.
        byte[] tailOne = [.. both, 0];
        AssertRejectedPack("one raw byte appended after the pack", tailOne);
        byte[] tailEight = [.. both, .. new byte[8]];
        AssertRejectedPack("eight raw bytes appended after the pack", tailEight);
    }

    [Fact]
    public void NewSectionsRejectReorderingDuplicationUnknownRequiredIdsAndMissingRequiredSibling()
    {
        byte[] both = MachAndDualPack();
        List<RawSection> sections = ParseSections(both);
        Assert.Equal([1, 29, 30], sections.Select(section => (int)section.Id).ToArray());
        RawSection definition = sections[0];
        RawSection mach = sections[1];
        RawSection engine = sections[2];

        var cases = new List<(string Name, byte[] Pack)>
        {
            ("sections 30 before 29", BuildPack(both, [definition, engine, mach])),
            ("section 29 before definition", BuildPack(both, [mach, definition, engine])),
            ("duplicate section 29", BuildPack(both, [definition, mach, mach, engine])),
            ("duplicate section 30", BuildPack(both, [definition, mach, engine, engine])),
            ("duplicate definition section", BuildPack(both, [definition, definition, mach, engine])),
            ("Mach-only pack with duplicate 29", BuildPack(both, [definition, mach, mach])),
            ("dual-only pack with duplicate 30", BuildPack(both, [definition, engine, engine])),
            ("unknown required section 32 after 30", BuildPack(both, [definition, mach, engine, new RawSection(32, 1, 1, [1, 2, 3, 4])])),
            ("unknown required section 63 on legacy definition", BuildPack(both, [definition, new RawSection(63, 1, 1, [0])])),
            ("unknown required section 32 before 29", BuildPack(both, [definition, new RawSection(32, 1, 1, [0]), mach, engine])),
        };

        foreach ((string name, byte[] pack) in cases)
        {
            AssertRejectedPack(name, pack);
        }

        // Optional unknown sections remain skippable for forward compatibility; required ones do not.
        byte[] optionalUnknown = BuildPack(both, [definition, mach, engine, new RawSection(32, 0, 1, [1, 2, 3, 4])]);
        AirframeDefinition loaded = LoadAirframe(optionalUnknown);
        Assert.True(loaded.HasMachCorrections && loaded.HasDualRegimePropulsion);

        // A new section's id is role/required; removing only 29 from a Mach+dual pack leaves a
        // well-formed dual engine and is allowed (Mach corrections are optional).
        byte[] withoutMach = BuildWithout(both, 29);
        AirframeDefinition engineOnly = LoadAirframe(withoutMach);
        Assert.True(engineOnly.HasDualRegimePropulsion);
        Assert.False(engineOnly.HasMachCorrections);
    }

    [Fact]
    public void RawSectionPayloadsRejectBadMasksCountsKnotDomainsAndStationPlacement()
    {
        const int MachCount = 10; // dense 0.80..1.25 grid in the fixtures above
        const int ClCount = 5;
        const int EngineKnots = 6; // 3 Mach x 2 altitude
        byte[] both = MachAndDualPack();
        RawSection mach = Assert.Single(ParseSections(both), section => section.Id == 29);
        RawSection engine = Assert.Single(ParseSections(both), section => section.Id == 30);

        // Section 29 layout: mask u8, AC count/mach/dx/dcm0, then wave mach count, cl count, grids, increments.
        int acCountOffset = 1;
        int acMachOffset = acCountOffset + sizeof(uint);
        int acDxOffset = acMachOffset + (MachCount * sizeof(double));
        int acDcmOffset = acDxOffset + (MachCount * sizeof(double));
        int waveMachCountOffset = acDcmOffset + (MachCount * sizeof(double));
        int waveClCountOffset = waveMachCountOffset + sizeof(uint);
        int waveMachOffset = waveClCountOffset + sizeof(uint);
        int waveClOffset = waveMachOffset + (MachCount * sizeof(double));
        int waveValuesOffset = waveClOffset + (ClCount * sizeof(double));
        Assert.Equal(773, mach.Payload.Length);
        Assert.Equal(373, waveValuesOffset);
        Assert.Equal(0x03, mach.Payload[0]);

        foreach (byte mask in new byte[] { 0x00, 0x04, 0x08, 0x10, 0x80, 0xFF })
        {
            AssertRejectedPack($"section 29 mask 0x{mask:X2}", PatchPayloadByte(both, 29, 0, mask));
        }

        foreach (uint count in new uint[] { 0, 1, 4097, 0xFFFF_FFFF })
        {
            AssertRejectedPack($"section 29 AC knot count {count}", PatchPayloadUInt32(both, 29, acCountOffset, count));
        }

        foreach (uint count in new uint[] { 0, 1, 4097, 0xFFFF_FFFF })
        {
            AssertRejectedPack($"section 29 wave Mach count {count}", PatchPayloadUInt32(both, 29, waveMachCountOffset, count));
        }

        foreach (uint count in new uint[] { 0, 1, 1025, 0xFFFF_FFFF })
        {
            AssertRejectedPack($"section 29 wave CL count {count}", PatchPayloadUInt32(both, 29, waveClCountOffset, count));
        }

        var machCases = new List<(string Name, int Offset, double Value)>
        {
            ("AC first Mach off the dense grid", acMachOffset, 0.82),
            ("AC negative Mach", acMachOffset, -0.05),
            ("AC interior Mach missing", acMachOffset + sizeof(double), 0.80),
            ("AC Mach NaN", acMachOffset, double.NaN),
            ("AC delta_x NaN", acDxOffset, double.NaN),
            ("AC delta_cm0 infinite", acDcmOffset + sizeof(double), double.PositiveInfinity),
            ("wave CL duplicate", waveClOffset + sizeof(double), -0.5),
            ("wave CL NaN", waveClOffset + sizeof(double), double.NaN),
            ("wave row Mach duplicate", waveMachOffset + sizeof(double), 0.80),
            ("wave row Mach NaN", waveMachOffset, double.NaN),
            ("wave negative increment", waveValuesOffset, -0.001),
            ("wave NaN increment", waveValuesOffset + sizeof(double), double.NaN),
            ("wave infinite increment", waveValuesOffset + (ClCount * sizeof(double)), double.PositiveInfinity),
        };
        foreach ((string name, int offset, double value) in machCases)
        {
            AssertRejectedPack($"section 29 {name}", PatchPayloadDouble(both, 29, offset, value));
        }

        // Section 30 layout: six f64 (48), mach_count u32, altitude_count u32, mach grid, altitude grid,
        // then idle, mil, dry TSFC, AB max, AB TSFC, each row-major with six values.
        const int EngineMachCountOffset = 6 * sizeof(double);
        const int EngineAltCountOffset = EngineMachCountOffset + sizeof(uint);
        int engineMachOffset = EngineAltCountOffset + sizeof(uint);
        int engineAltOffset = engineMachOffset + (3 * sizeof(double));
        int idleOffset = engineAltOffset + (2 * sizeof(double));
        int milOffset = idleOffset + (EngineKnots * sizeof(double));
        int tsfcDryOffset = milOffset + (EngineKnots * sizeof(double));
        int abMaxOffset = tsfcDryOffset + (EngineKnots * sizeof(double));
        int tsfcAbOffset = abMaxOffset + (EngineKnots * sizeof(double));
        Assert.Equal(336, engine.Payload.Length);
        Assert.Equal(96, idleOffset);
        Assert.Equal(288, tsfcAbOffset);

        foreach (uint count in new uint[] { 0, 1, 4097, 0xFFFF_FFFF })
        {
            AssertRejectedPack($"section 30 Mach count {count}", PatchPayloadUInt32(both, 30, EngineMachCountOffset, count));
            AssertRejectedPack($"section 30 altitude count {count}", PatchPayloadUInt32(both, 30, EngineAltCountOffset, count));
        }

        var engineCases = new List<(string Name, int Offset, double Value)>
        {
            ("mil_throttle zero", 0, 0.0),
            ("mil_throttle NaN", 0, double.NaN),
            ("mil_throttle above one with AB arrays", 0, 1.5),
            ("ab_min_fraction negative", 8, -0.1),
            ("ab_min_fraction above one", 8, 1.1),
            ("ab_min_fraction NaN", 8, double.NaN),
            ("dry_lag_up_s negative", 16, -0.1),
            ("ab_lag_down_s NaN", 40, double.NaN),
            ("idle thrust negative", idleOffset, -1.0),
            ("mil thrust not above idle", milOffset, 200.0),
            ("dry TSFC zero", tsfcDryOffset, 0.0),
            ("AB max thrust not above mil", abMaxOffset, 12000.0),
            ("AB TSFC below dry", tsfcAbOffset, 0.00002),
            ("AB TSFC NaN", tsfcAbOffset + sizeof(double), double.NaN),
            ("Mach grid knot NaN", engineMachOffset, double.NaN),
            ("Mach grid knot duplicate", engineMachOffset + sizeof(double), 0.0),
            ("altitude grid knot NaN", engineAltOffset, double.NaN),
            ("altitude grid knot duplicate", engineAltOffset + sizeof(double), 0.0),
        };
        foreach ((string name, int offset, double value) in engineCases)
        {
            AssertRejectedPack($"section 30 {name}", PatchPayloadDouble(both, 30, offset, value));
        }

        // mil_throttle == 1 omits both AB arrays: the payload ends after dry TSFC (240 bytes),
        // and appending AB array bytes is trailing data rather than a silently ignored payload.
        byte[] milOnly = ConfigBaker.Bake(AttachDual(TableAirframeYaml(includeThrust: false), DualFuelBlock, MilOnlyBlock(DualBlock, explicitZeroAbMin: false)));
        RawSection milEngine = Assert.Single(ParseSections(milOnly), section => section.Id == 30);
        Assert.Equal(240, milEngine.Payload.Length);
        Assert.False(LoadAirframe(milOnly).DualRegimePropulsion!.HasAfterburnerTables);
        byte[] appendedAb = [.. milEngine.Payload, .. new byte[EngineKnots * 2 * sizeof(double)]];
        AssertRejectedPack("mil-only section 30 with trailing AB arrays", MutateSection(milOnly, 30, section => section with { Payload = appendedAb }));

        // A station airframe keeps its ordinary payload schema (5 for synthetic + fuel) and may carry
        // section 30, but never section 29: whole-aircraft Mach corrections are table-only.
        byte[] stationDual = ConfigBaker.Bake(AttachDual(RemoveLegacyThrust(SyntheticStation()), DualFuelBlock, DualBlock));
        Assert.Equal(5, Schema(stationDual));
        Assert.Equal([1, 30], ParseSections(stationDual).Select(section => (int)section.Id).ToArray());
        Assert.True(LoadAirframe(stationDual).HasDualRegimePropulsion);
        List<RawSection> stationWithMach = ParseSections(stationDual);
        stationWithMach.Insert(1, mach);
        AssertRejectedPack("section 29 on station payload schema 5", BuildPack(stationDual, stationWithMach));
    }

    // ---- snapshots, state hashes, restore and clone -------------------------------------------

    [Fact]
    public void DualRegimeSingleBodySnapshotUsesSchemaNineteenAndCoversEngineFractions()
    {
        string legacyYaml = TableAirframeYaml();
        string dualYaml = AttachDual(TableAirframeYaml(includeThrust: false), DualFuelBlock, DualBlock);
        SimDefSet assets = LoadAssets(("legacy.simdef", legacyYaml), ("dual.simdef", dualYaml));
        AirframeDefinition dualDefinition = assets.Airframes["dual.simdef"];
        AirframeDefinition legacyDefinition = assets.Airframes["legacy.simdef"];
        Assert.True(dualDefinition.HasDualRegimePropulsion);
        Assert.False(legacyDefinition.HasDualRegimePropulsion);
        var initial = new FlightState(new Vec3d(0, 0, 3000), new Vec3d(0, 200, 0), new Quatd(0, 0, 0, 1), default);

        SimWorld world = SimWorld.CreateFlight(Dt, 1, 16, 16, assets, "dual.simdef", "air.simdef", initial);
        SimWorld otherHistory = SimWorld.CreateFlight(Dt, 1, 16, 16, assets, "dual.simdef", "air.simdef", initial);
        SimWorld.AdvanceSteps(ref world, DryInput, 12, Dt);
        SimWorld.AdvanceSteps(ref otherHistory, DryInput, 12, Dt);
        SimWorld.AdvanceSteps(ref world, AbInput, 24, Dt);
        SimWorld.AdvanceSteps(ref otherHistory, DryInput, 24, Dt);
        Assert.True(world.AirframeState.Engine is { Initialized: true });
        Assert.True(world.AirframeState.Engine.AbPowerFrac > 0.0);
        Assert.Equal(0.0, otherHistory.AirframeState.Engine.AbPowerFrac);
        Assert.True(world.AirframeState.Engine.DryPowerFrac > otherHistory.AirframeState.Engine.DryPowerFrac);
        string differentHistoryDigest = Hex(Digest(otherHistory));

        SimSnapshot snapshot = SimWorld.CaptureSnapshot(in world);
        byte[] captured = Digest(in world);
        SimSnapshotHeader header = snapshot.Header;
        Assert.Equal(19u, header.SchemaVersion);
        Assert.Equal(ExpectedBuildId, header.BuildId);
        Assert.Equal(36UL, header.Tick);
        Assert.Equal(assets.ConfigSetHash, header.ConfigSetHash);
        Assert.Equal(captured, Digest(in world));
        Assert.NotEqual(Hex(captured), differentHistoryDigest);

        // Restore into a compatible dual world with a different engine history; fractions must be overwritten.
        Assert.True(SimWorld.TryRestoreSnapshot(in snapshot, ref otherHistory));
        Assert.Equal(captured, Digest(in otherHistory));
        Assert.Equal(world.AirframeState.Engine, otherHistory.AirframeState.Engine);
        Assert.Equal(world.AirframeState, otherHistory.AirframeState);

        SimWorld clone = SimWorld.CreateFlight(Dt, 1, 16, 16, assets, "dual.simdef", "air.simdef", initial);
        SimWorld.CloneForScratch(in world, ref clone);
        Assert.Equal(captured, Digest(in clone));
        Assert.Equal(world.AirframeState.Engine, clone.AirframeState.Engine);

        // Same input schedule after the restore point: all three worlds reach the same state, and the
        // mixed dry -> afterburner -> dry history moves away from the captured digest.
        var phases = new (PlayerInput Input, int Steps)[] { (AbInput, 25), (DryInput, 20), (MidInput, 15) };
        foreach ((PlayerInput input, int steps) in phases)
        {
            SimWorld.AdvanceSteps(ref world, input, steps, Dt);
            SimWorld.AdvanceSteps(ref otherHistory, input, steps, Dt);
            SimWorld.AdvanceSteps(ref clone, input, steps, Dt);
            Assert.Equal(Hex(Digest(in world)), Hex(Digest(in otherHistory)));
            Assert.Equal(Hex(Digest(in world)), Hex(Digest(in clone)));
        }

        Assert.Equal(96UL, world.Tick);
        Assert.NotEqual(Hex(captured), Hex(Digest(in world)));
        Assert.True(world.AirframeState.Engine.DryPowerFrac > 0.0);

        // Schema isolation: a legacy schema-2 world never accepts a schema-19 snapshot, and a dual
        // world never accepts a legacy snapshot, even with the same config set and seed.
        SimWorld legacyWorld = SimWorld.CreateFlight(Dt, 1, 16, 16, assets, "legacy.simdef", "air.simdef", initial);
        SimWorld.AdvanceSteps(ref legacyWorld, DryInput, 10, Dt);
        SimSnapshot legacySnapshot = SimWorld.CaptureSnapshot(in legacyWorld);
        Assert.Equal(2u, legacySnapshot.Header.SchemaVersion);
        SimWorld legacyTarget = SimWorld.CreateFlight(Dt, 0, 16, 16, assets, "legacy.simdef", "air.simdef", initial);
        SimSnapshot dualSnapshot = SimWorld.CaptureSnapshot(in world);
        Assert.Equal(19u, dualSnapshot.Header.SchemaVersion);
        Assert.False(SimWorld.TryRestoreSnapshot(in dualSnapshot, ref legacyTarget));
        Assert.Equal(0UL, legacyTarget.Tick);
        SimWorld freshDual = SimWorld.CreateFlight(Dt, 0, 16, 16, assets, "dual.simdef", "air.simdef", initial);
        Assert.False(SimWorld.TryRestoreSnapshot(in legacySnapshot, ref freshDual));
        Assert.Equal(0UL, freshDual.Tick);

        // Isolate the hashed engine state: worlds identical except for FlightState.Engine.
        var dualSetup = new FlightSetup(dualDefinition, assets.Atmospheres["air.simdef"], "dual.simdef", "air.simdef");
        SimWorld WithEngine(DualRegimeState? engine = null) => new(Dt, 7, 4, 4, 23, dualSetup,
            engine is { } state ? initial with { Engine = state } : initial);
        // Only the two power fractions are appended to the hashed state; the internal Initialized
        // flag is not part of the documented schema-19 payload, so all-zero fractions hash like an
        // uninitialized engine, and each distinct fraction pair hashes differently.
        string cold = Hex(Digest(WithEngine()));
        string initializedZero = Hex(Digest(WithEngine(new DualRegimeState(true, 0.0, 0.0))));
        string quarterDry = Hex(Digest(WithEngine(new DualRegimeState(true, 0.25, 0.0))));
        string halfDry = Hex(Digest(WithEngine(new DualRegimeState(true, 0.5, 0.0))));
        string halfDryQuarterAb = Hex(Digest(WithEngine(new DualRegimeState(true, 0.5, 0.25))));
        string halfDryFullAb = Hex(Digest(WithEngine(new DualRegimeState(true, 0.5, 1.0))));
        Assert.Equal(cold, initializedZero);
        Assert.NotEqual(initializedZero, quarterDry);
        Assert.NotEqual(quarterDry, halfDry);
        Assert.NotEqual(halfDry, halfDryQuarterAb);
        Assert.NotEqual(halfDryQuarterAb, halfDryFullAb);
        Assert.Equal(19u, SimWorld.CaptureSnapshot(WithEngine(new DualRegimeState(true, 0.5, 0.25))).Header.SchemaVersion);

        // Legacy schema and hash ignore the new Engine field entirely.
        var legacySetup = new FlightSetup(legacyDefinition, assets.Atmospheres["air.simdef"], "legacy.simdef", "air.simdef");
        SimWorld LegacyWithEngine(DualRegimeState? engine = null) => new(Dt, 7, 4, 4, 23, legacySetup,
            engine is { } state ? initial with { Engine = state } : initial);
        string legacyCold = Hex(Digest(LegacyWithEngine()));
        Assert.Equal(legacyCold, Hex(Digest(LegacyWithEngine(new DualRegimeState(true, 0.9, 0.9)))));
        SimSnapshot legacyOnly = SimWorld.CaptureSnapshot(LegacyWithEngine(new DualRegimeState(true, 0.9, 0.9)));
        Assert.Equal(2u, legacyOnly.Header.SchemaVersion);
        Assert.Equal(ExpectedBuildId, legacyOnly.Header.BuildId);
        Assert.Equal(23UL, legacyOnly.Header.ConfigSetHash);
    }

    [Fact]
    public void MachOnlyAddsNoSnapshotStateAndMultiBodyDualUsesSchemaTwenty()
    {
        string legacyYaml = TableAirframeYaml();
        string machYaml = TableAirframeYaml() + "\n" + AcBlock + "\n" + WaveBlock;
        string dualYaml = AttachDual(TableAirframeYaml(includeThrust: false), DualFuelBlock, DualBlock);
        string bothYaml = AttachDual(TableAirframeYaml(includeThrust: false), DualFuelBlock, DualBlock + "\n" + AcBlock + "\n" + WaveBlock);
        string stationDualYaml = AttachDual(RemoveLegacyThrust(SyntheticStation()), DualFuelBlock, DualBlock);
        SimDefSet assets = LoadAssets(
            ("legacy.simdef", legacyYaml),
            ("mach.simdef", machYaml),
            ("dual.simdef", dualYaml),
            ("both.simdef", bothYaml),
            ("stationdual.simdef", stationDualYaml));
        var initial = new FlightState(new Vec3d(0, 0, 3000), new Vec3d(0, 200, 0), new Quatd(0, 0, 0, 1), default);
        var phases = new (PlayerInput Input, int Steps)[] { (DryInput, 12), (AbInput, 24), (MidInput, 16) };

        // Single-body: Mach corrections add no state, so a plain table airframe stays schema 2.
        SimWorld legacySingle = SimWorld.CreateFlight(Dt, 1, 16, 16, assets, "legacy.simdef", "air.simdef", initial);
        SimWorld machSingle = SimWorld.CreateFlight(Dt, 1, 16, 16, assets, "mach.simdef", "air.simdef", initial);
        foreach ((PlayerInput input, int steps) in phases)
        {
            SimWorld.AdvanceSteps(ref legacySingle, input, steps, Dt);
            SimWorld.AdvanceSteps(ref machSingle, input, steps, Dt);
        }

        SimSnapshot legacyHeader = SimWorld.CaptureSnapshot(in legacySingle);
        SimSnapshot machHeader = SimWorld.CaptureSnapshot(in machSingle);
        Assert.Equal(2u, legacyHeader.Header.SchemaVersion);
        Assert.Equal(2u, machHeader.Header.SchemaVersion);
        Assert.Equal(ExpectedBuildId, machHeader.Header.BuildId);
        Assert.Equal(legacyHeader.Header.Tick, machHeader.Header.Tick);
        Assert.NotEqual(Hex(Digest(in legacySingle)), Hex(Digest(in machSingle)));

        // Multi-body schema selection: only an entity carrying dual-regime propulsion selects 20.
        uint SchemaFor(string key, DualRegimeState? engine = null)
        {
            SimWorld multi = SimWorld.CreateMultiBody(Dt, 77UL, 8, 64, assets.ConfigSetHash);
            FlightState state = engine is { } value ? initial with { Engine = value } : initial;
            multi.SpawnAirframe(assets, key, "air.simdef", null, in state, faction: 1);
            foreach ((PlayerInput input, int steps) in phases)
            {
                SimWorld.AdvanceSteps(ref multi, input, steps, Dt);
            }

            return SimWorld.CaptureSnapshot(in multi).Header.SchemaVersion;
        }

        Assert.Equal(18u, SchemaFor("legacy.simdef"));
        Assert.Equal(18u, SchemaFor("legacy.simdef", new DualRegimeState(true, 0.9, 0.9)));
        Assert.Equal(18u, SchemaFor("mach.simdef"));
        Assert.Equal(20u, SchemaFor("dual.simdef"));
        Assert.Equal(20u, SchemaFor("dual.simdef", new DualRegimeState(true, 0.5, 0.25)));
        Assert.Equal(20u, SchemaFor("both.simdef"));
        Assert.Equal(20u, SchemaFor("stationdual.simdef", new DualRegimeState(false, 0.0, 0.0)));
        Assert.True(assets.Airframes["stationdual.simdef"].HasDualRegimePropulsion);
        Assert.Equal(5, Schema(ConfigBaker.Bake(stationDualYaml)));

        // Isolate the per-entity engine contribution to the multi-body hash.
        string MultiHash(string key, DualRegimeState? engine)
        {
            SimWorld multi = SimWorld.CreateMultiBody(Dt, 55UL, 8, 64, assets.ConfigSetHash);
            FlightState state = engine is { } value ? initial with { Engine = value } : initial;
            multi.SpawnAirframe(assets, key, "air.simdef", null, in state, faction: 1);
            return Hex(Digest(in multi));
        }

        string legacyPlain = MultiHash("legacy.simdef", null);
        string legacyWithEngine = MultiHash("legacy.simdef", new DualRegimeState(true, 0.75, 0.75));
        Assert.Equal(legacyPlain, legacyWithEngine);
        string dualCold = MultiHash("dual.simdef", null);
        string dualZero = MultiHash("dual.simdef", new DualRegimeState(true, 0.0, 0.0));
        string dualQuarterDry = MultiHash("dual.simdef", new DualRegimeState(true, 0.25, 0.0));
        string dualHalfDry = MultiHash("dual.simdef", new DualRegimeState(true, 0.5, 0.0));
        string dualHalfAb = MultiHash("dual.simdef", new DualRegimeState(true, 0.5, 0.5));
        string dualHalfAbUninitialized = MultiHash("dual.simdef", new DualRegimeState(false, 0.5, 0.5));
        Assert.Equal(dualCold, dualZero);
        Assert.Equal(dualHalfAb, dualHalfAbUninitialized);
        Assert.NotEqual(dualZero, dualQuarterDry);
        Assert.NotEqual(dualQuarterDry, dualHalfDry);
        Assert.NotEqual(dualHalfDry, dualHalfAb);

        // Sticky schema 20: once a dual airframe has spawned, despawning it must not revert the
        // world's schema, hash layout, clone/scratch identity or empty-target restore behaviour.
        SimWorld sticky = SimWorld.CreateMultiBody(Dt, 9UL, 8, 64, assets.ConfigSetHash);
        EntityHandle stickyDual = sticky.SpawnAirframe(assets, "dual.simdef", "air.simdef", null, initial, faction: 1);
        SimWorld.AdvanceSteps(ref sticky, AbInput, 5, Dt);
        Assert.Equal(20u, SimWorld.CaptureSnapshot(in sticky).Header.SchemaVersion);
        Assert.True(sticky.Despawn(stickyDual));
        Assert.False(sticky.Entities.IsAlive(stickyDual));
        SimSnapshot emptyDualSnapshot = SimWorld.CaptureSnapshot(in sticky);
        Assert.Equal(20u, emptyDualSnapshot.Header.SchemaVersion);
        SimWorld stickyClone = SimWorld.CreateMultiBody(Dt, 0UL, 8, 64, assets.ConfigSetHash);
        SimWorld.CloneForScratch(in sticky, ref stickyClone);
        Assert.Equal(20u, SimWorld.CaptureSnapshot(in stickyClone).Header.SchemaVersion);
        Assert.Equal(Hex(Digest(in sticky)), Hex(Digest(in stickyClone)));
        SimWorld stickyRestore = SimWorld.CreateMultiBody(Dt, 0UL, 8, 64, assets.ConfigSetHash);
        Assert.True(SimWorld.TryRestoreSnapshot(in emptyDualSnapshot, ref stickyRestore));
        Assert.Equal(20u, SimWorld.CaptureSnapshot(in stickyRestore).Header.SchemaVersion);
        Assert.Equal(Hex(Digest(in sticky)), Hex(Digest(in stickyRestore)));

        // Dual-history destinations refuse legacy sources even when empty after despawn: restoring
        // a schema-18 snapshot or cloning legacy state over sticky must not revert its schema.
        SimWorld legacySource = SimWorld.CreateMultiBody(Dt, 3003UL, 8, 64, assets.ConfigSetHash);
        legacySource.SpawnAirframe(assets, "legacy.simdef", "air.simdef", null, initial, faction: 1);
        SimWorld.AdvanceSteps(ref legacySource, AbInput, 3, Dt);
        SimSnapshot legacySnapshot = SimWorld.CaptureSnapshot(in legacySource);
        Assert.Equal(18u, legacySnapshot.Header.SchemaVersion);
        byte[] stickyBefore = Digest(in sticky);
        Assert.False(SimWorld.TryRestoreSnapshot(in legacySnapshot, ref sticky));
        Assert.Equal(20u, SimWorld.CaptureSnapshot(in sticky).Header.SchemaVersion);
        Assert.Equal(stickyBefore, Digest(in sticky));
        SimWorld stickyCloneTarget = sticky;
        Assert.Throws<ArgumentException>(() => SimWorld.CloneForScratch(in legacySource, ref stickyCloneTarget));
        Assert.Equal(20u, SimWorld.CaptureSnapshot(in stickyCloneTarget).Header.SchemaVersion);
        Assert.Equal(stickyBefore, Digest(in stickyCloneTarget));

        // A fresh empty schema-18 destination has no dual history and still adopts the legacy snapshot.
        SimWorld freshLegacy = SimWorld.CreateMultiBody(Dt, 0UL, 8, 64, assets.ConfigSetHash);
        Assert.True(SimWorld.TryRestoreSnapshot(in legacySnapshot, ref freshLegacy));
        Assert.Equal(18u, SimWorld.CaptureSnapshot(in freshLegacy).Header.SchemaVersion);
        Assert.Equal(Hex(Digest(in legacySource)), Hex(Digest(in freshLegacy)));
    }

    [Fact]
    public void MixedMultiBodySchemaTwentySnapshotRestoresClonesAndRestoresFractions()
    {
        string legacyYaml = TableAirframeYaml();
        string machYaml = TableAirframeYaml() + "\n" + AcBlock;
        string dualYaml = AttachDual(TableAirframeYaml(includeThrust: false), DualFuelBlock, DualBlock);
        string bothYaml = AttachDual(TableAirframeYaml(includeThrust: false), DualFuelBlock, DualBlock + "\n" + AcBlock);
        string stationDualYaml = AttachDual(RemoveLegacyThrust(SyntheticStation()), DualFuelBlock, DualBlock);
        SimDefSet assets = LoadAssets(
            ("legacy.simdef", legacyYaml),
            ("mach.simdef", machYaml),
            ("dual.simdef", dualYaml),
            ("both.simdef", bothYaml),
            ("stationdual.simdef", stationDualYaml));

        SimWorld CreateMixed(ulong seed)
        {
            SimWorld world = SimWorld.CreateMultiBody(Dt, seed, 16, 4096, assets.ConfigSetHash);
            world.SpawnAirframe(assets, "legacy.simdef", "air.simdef", null,
                new FlightState(new Vec3d(0, 0, 3000), new Vec3d(0, 180, 0), new Quatd(0, 0, 0, 1), default), faction: 1);
            world.SpawnAirframe(assets, "mach.simdef", "air.simdef", null,
                new FlightState(new Vec3d(2500, 0, 3100), new Vec3d(0, 220, 0), new Quatd(0, 0, 0, 1), default), faction: 1);
            world.SpawnAirframe(assets, "dual.simdef", "air.simdef", null,
                new FlightState(new Vec3d(5000, 0, 3200), new Vec3d(0, 210, 0), new Quatd(0, 0, 0, 1), default), faction: 2);
            world.SpawnAirframe(assets, "both.simdef", "air.simdef", null,
                new FlightState(new Vec3d(7500, 0, 3300), new Vec3d(0, 240, 0), FrameRotation.BodyToWorld(0, 0.02, 0), default), faction: 2);
            world.SpawnAirframe(assets, "stationdual.simdef", "air.simdef", null,
                new FlightState(new Vec3d(10000, 0, 3400), new Vec3d(0, 190, 0), FrameRotation.BodyToWorld(0, 0.02, 0), default), faction: 2);
            return world;
        }

        SimWorld world = CreateMixed(3003UL);
        var first = new (PlayerInput Input, int Steps)[] { (DryInput, 20), (AbInput, 25), (MidInput, 15) };
        foreach ((PlayerInput input, int steps) in first)
        {
            SimWorld.AdvanceSteps(ref world, input, steps, Dt);
        }

        Assert.Equal(60UL, world.Tick);
        SimSnapshot snapshot = SimWorld.CaptureSnapshot(in world);
        SimSnapshotHeader header = snapshot.Header;
        Assert.Equal(20u, header.SchemaVersion);
        Assert.Equal(ExpectedBuildId, header.BuildId);
        Assert.Equal(60UL, header.Tick);
        Assert.Equal(assets.ConfigSetHash, header.ConfigSetHash);
        byte[] captured = Digest(in world);
        Assert.Equal(captured, Digest(in world));

        // Restore into an empty schema-18 world is the documented bootstrap path: the snapshot
        // carries the dual-regime flag and all per-entity engine fractions.
        SimWorld scratch = SimWorld.CreateMultiBody(Dt, 0UL, 16, 4096, assets.ConfigSetHash);
        Assert.Equal(18u, SimWorld.CaptureSnapshot(in scratch).Header.SchemaVersion);
        Assert.True(SimWorld.TryRestoreSnapshot(in snapshot, ref scratch));
        Assert.Equal(captured, Digest(in scratch));
        Assert.Equal(20u, SimWorld.CaptureSnapshot(in scratch).Header.SchemaVersion);

        SimWorld clone = SimWorld.CreateMultiBody(Dt, 0UL, 16, 4096, assets.ConfigSetHash);
        SimWorld.CloneForScratch(in world, ref clone);
        Assert.Equal(captured, Digest(in clone));
        Assert.Equal(20u, SimWorld.CaptureSnapshot(in clone).Header.SchemaVersion);

        // A populated legacy-schema world is not an acceptable schema-20 restore target.
        SimWorld populatedLegacy = SimWorld.CreateMultiBody(Dt, 0UL, 16, 4096, assets.ConfigSetHash);
        populatedLegacy.SpawnAirframe(assets, "legacy.simdef", "air.simdef", null,
            new FlightState(new Vec3d(0, 0, 3000), new Vec3d(0, 180, 0), new Quatd(0, 0, 0, 1), default), faction: 1);
        Assert.False(SimWorld.TryRestoreSnapshot(in snapshot, ref populatedLegacy));
        Assert.Equal(0UL, populatedLegacy.Tick);

        // A populated schema-20 world with a different engine history is restored over completely.
        SimWorld otherHistory = CreateMixed(3003UL);
        SimWorld.AdvanceSteps(ref otherHistory, DryInput, 60, Dt);
        Assert.Equal(20u, SimWorld.CaptureSnapshot(in otherHistory).Header.SchemaVersion);
        Assert.NotEqual(Hex(captured), Hex(Digest(in otherHistory)));
        Assert.True(SimWorld.TryRestoreSnapshot(in snapshot, ref otherHistory));
        Assert.Equal(captured, Digest(in otherHistory));

        var second = new (PlayerInput Input, int Steps)[] { (AbInput, 25), (DryInput, 20), (MidInput, 15) };
        foreach ((PlayerInput input, int steps) in second)
        {
            SimWorld.AdvanceSteps(ref world, input, steps, Dt);
            SimWorld.AdvanceSteps(ref scratch, input, steps, Dt);
            SimWorld.AdvanceSteps(ref clone, input, steps, Dt);
            SimWorld.AdvanceSteps(ref otherHistory, input, steps, Dt);
            Assert.Equal(Hex(Digest(in world)), Hex(Digest(in scratch)));
            Assert.Equal(Hex(Digest(in world)), Hex(Digest(in clone)));
            Assert.Equal(Hex(Digest(in world)), Hex(Digest(in otherHistory)));
        }

        Assert.Equal(120UL, world.Tick);
        Assert.Equal(120UL, scratch.Tick);
        Assert.Equal(120UL, clone.Tick);
        Assert.Equal(120UL, otherHistory.Tick);
        Assert.NotEqual(Hex(captured), Hex(Digest(in world)));
    }

    // ---- warmed allocation gates --------------------------------------------------------------

    [Fact]
    public void WarmedTicksAllocateNothingForLegacyMachDualAndBothInSingleAndMultiBody()
    {
        string bothBlocks = AcBlock + "\n" + WaveBlock;
        SimDefSet assets = LoadAssets(
            ("legacy.simdef", TableAirframeYaml()),
            ("mach.simdef", TableAirframeYaml() + "\n" + bothBlocks),
            ("dual.simdef", AttachDual(TableAirframeYaml(includeThrust: false), DualFuelBlock, DualBlock)),
            ("both.simdef", AttachDual(TableAirframeYaml(includeThrust: false), DualFuelBlock, DualBlock + "\n" + bothBlocks)));
        Assert.False(assets.Airframes["legacy.simdef"].HasDualRegimePropulsion || assets.Airframes["legacy.simdef"].HasMachCorrections);
        Assert.True(assets.Airframes["mach.simdef"] is { HasMachCorrections: true, HasDualRegimePropulsion: false });
        Assert.True(assets.Airframes["dual.simdef"] is { HasMachCorrections: false, HasDualRegimePropulsion: true });
        Assert.True(assets.Airframes["both.simdef"] is { HasMachCorrections: true, HasDualRegimePropulsion: true });
        foreach (string key in new[] { "mach.simdef", "both.simdef" })
        {
            Assert.True(assets.Airframes[key].MachCorrections is { HasAcShift: true, HasWaveDrag: true });
        }

        var initial = new FlightState(new Vec3d(0, 0, 3000), new Vec3d(0, 250, 0), new Quatd(0, 0, 0, 1), default);
        var warmup = new (PlayerInput Input, int Steps)[] { (DryInput, 60), (AbInput, 180), (DryInput, 60), (AbInput, 60) };
        var measured = new (PlayerInput Input, int Steps)[] { (AbInput, 120), (DryInput, 60), (AbInput, 60) };
        var results = new List<string>();
        foreach (string mode in new[] { "single", "multi" })
        {
            foreach (string key in new[] { "legacy.simdef", "mach.simdef", "dual.simdef", "both.simdef" })
            {
                SimWorld world;
                if (mode == "single")
                {
                    world = SimWorld.CreateFlight(Dt, 1, 16, 16, assets, key, "air.simdef", initial);
                }
                else
                {
                    world = SimWorld.CreateMultiBody(Dt, 3003UL, 8, 64, assets.ConfigSetHash);
                    world.SpawnAirframe(assets, key, "air.simdef", null, initial, faction: 1);
                    world.SpawnAirframe(assets, key, "air.simdef", null,
                        initial with { PositionM = new Vec3d(1200, 60, 3100), VelocityMps = new Vec3d(0, 235, 0) }, faction: 2);
                }

                foreach ((PlayerInput input, int steps) in warmup)
                {
                    SimWorld.AdvanceSteps(ref world, input, steps, Dt);
                }

                // Drain pending garbage from warm-up and earlier worlds before opening the measured
                // window; the generated-code counters are process-wide while the byte counter is
                // per-thread. A clean warmed tick must move neither.
                GC.Collect(GC.MaxGeneration, GCCollectionMode.Forced, blocking: true, compacting: true);
                GC.WaitForPendingFinalizers();
                GC.Collect(GC.MaxGeneration, GCCollectionMode.Forced, blocking: true, compacting: true);
                int gen0Before = GC.CollectionCount(0);
                long bytesBefore = GC.GetAllocatedBytesForCurrentThread();
                foreach ((PlayerInput input, int steps) in measured)
                {
                    SimWorld.AdvanceSteps(ref world, input, steps, Dt);
                }

                long bytes = GC.GetAllocatedBytesForCurrentThread() - bytesBefore;
                int gen0 = GC.CollectionCount(0) - gen0Before;
                results.Add(FormattableString.Invariant($"{mode}/{key}: bytes={bytes} gen0={gen0}"));
                Assert.True(bytes == 0, $"{mode}/{key}: warmed ticks allocated {bytes} bytes ({string.Join("; ", results)}).");
                Assert.True(gen0 == 0, $"{mode}/{key}: warmed ticks triggered {gen0} gen-0 collections ({string.Join("; ", results)}).");
                Assert.Equal(600UL, world.Tick);
            }
        }

        Assert.Equal(8, results.Count);
    }

    // ---- helpers ------------------------------------------------------------------------------

    private static string TableAirframeYaml(bool includeThrust = true, bool cxMach = false, bool cmMach = false, string extraRoot = "")
    {
        string thrustLine = includeThrust ? "maximum_thrust_n: 4000\n" : "";
        string machTerms = "";
        if (cxMach)
        {
            machTerms += "    - { coefficient: cx, axes: [ { variable: mach, breakpoints_lin: [0.5, 1.5] } ], values: [0.0, 0.0] }\n";
        }

        if (cmMach)
        {
            machTerms += "    - { coefficient: cm, axes: [ { variable: mach, breakpoints_lin: [0.5, 1.5] } ], values: [0.0, 0.0] }\n";
        }

        return $$"""
            role: airframe
            meta: { schema_version: 1, status: draft, sources: [], estimates: ["Synthetic B1 verification fixture; no real aircraft."] }
            mass_kg: 1000
            inertia: { x_kg_m2: 1600, y_kg_m2: 2100, z_kg_m2: 3200 }
            {{thrustLine}}aerodynamics:
              reference: { area_m2: 10, span_m: 5, chord_m: 2 }
              moment_reference: { x_m: 0, y_m: 0, z_m: 0 }
              surface_limits: { roll_deg: 20, pitch_deg: 25, yaw_deg: 25 }
              alpha_range: { minimum_deg: -10, maximum_deg: 30 }
              beta_range: { minimum_deg: -20, maximum_deg: 20 }
              terms:
            {{machTerms}}    - { coefficient: cx, values: [-0.03] }
                - { coefficient: cy, axes: [ { variable: beta, breakpoints_deg: [-20, 20] } ], values: [0.2, -0.2] }
                - coefficient: cz
                  axes: [ { variable: alpha, breakpoints_deg: [-10, 30] } ]
                  values: [0.5, -0.5]
                - { coefficient: cl, values: [0] }
                - { coefficient: cm, values: [0.02] }
                - { coefficient: cn, values: [0] }
            """ + extraRoot;
    }

    private static string SyntheticStation() => Fixture("FlightFixtures/synthetic-airframe.yaml").ReplaceLineEndings("\n");

    private static string RemoveLegacyThrust(string stationYaml)
    {
        const string LegacyThrust = "maximum_thrust_n: 1800\n";
        Assert.Contains(LegacyThrust, stationYaml, StringComparison.Ordinal);
        return ReplaceFirst(stationYaml, LegacyThrust, "");
    }

    private static string AttachDual(string airframeWithoutThrust, string fuelBlock, string dualBlock) =>
        airframeWithoutThrust.TrimEnd() + "\n" + fuelBlock + "\n" + dualBlock + "\n";

    private static string MilOnlyBlock(string dualBlock, bool explicitZeroAbMin)
    {
        const string AbStart = "  ab_max_thrust_table:";
        int index = dualBlock.IndexOf(AbStart, StringComparison.Ordinal);
        Assert.True(index > 0);
        string text = dualBlock[..index];
        text = ReplaceFirst(text, "  mil_throttle: 0.8\n", "  mil_throttle: 1.0\n");
        text = explicitZeroAbMin
            ? ReplaceFirst(text, "  ab_min_fraction: 0.1\n", "  ab_min_fraction: 0.0\n")
            : ReplaceFirst(text, "  ab_min_fraction: 0.1\n", "");
        return text.TrimEnd();
    }

    private static string TableSection(string dualBlock, string tableName)
    {
        string[] lines = dualBlock.Split('\n');
        string header = "  " + tableName + ":";
        int start = Array.IndexOf(lines, header);
        Assert.True(start >= 0, $"Missing table {tableName}.");
        int end = start + 1;
        while (end < lines.Length && lines[end].StartsWith("    ", StringComparison.Ordinal))
        {
            end++;
        }

        return string.Join('\n', lines[start..end]);
    }

    private static string ReplaceTable(string dualBlock, string tableName, string? replacement)
    {
        string[] lines = dualBlock.Split('\n');
        string header = "  " + tableName + ":";
        int start = Array.IndexOf(lines, header);
        Assert.True(start >= 0, $"Missing table {tableName}.");
        int end = start + 1;
        while (end < lines.Length && lines[end].StartsWith("    ", StringComparison.Ordinal))
        {
            end++;
        }

        var kept = new List<string>(lines[..start]);
        if (replacement is not null)
        {
            kept.AddRange(replacement.Split('\n'));
        }

        kept.AddRange(lines[end..]);
        return string.Join('\n', kept).TrimEnd();
    }

    private static string ReplaceFirst(string text, string oldValue, string newValue)
    {
        int index = text.IndexOf(oldValue, StringComparison.Ordinal);
        Assert.True(index >= 0, $"Expected text not found: '{oldValue}'.");
        return text[..index] + newValue + text[(index + oldValue.Length)..];
    }

    private static string RemoveFirst(string text, string value) => ReplaceFirst(text, value, "");

    private static string Fixture(string relative) => File.ReadAllText(Path.Combine(AppContext.BaseDirectory, relative));

    private static SimDefSet LoadAssets(params (string Key, string Yaml)[] airframes)
    {
        var packs = new Dictionary<string, ReadOnlyMemory<byte>>
        {
            ["air.simdef"] = ConfigBaker.Bake(Fixture("FlightFixtures/air.yaml"))
        };
        foreach ((string key, string yaml) in airframes)
        {
            packs.Add(key, ConfigBaker.Bake(yaml));
        }

        return SimDef.Load(packs);
    }

    private static byte[] MachAndDualPack() => ConfigBaker.Bake(
        AttachDual(TableAirframeYaml(includeThrust: false), DualFuelBlock, DualBlock + "\n" + AcBlock + "\n" + WaveBlock));

    private static void AssertRejectedYaml(string name, string yaml)
    {
        Exception? error = Record.Exception(() => ConfigBaker.Bake(yaml));
        Assert.True(error is InvalidDataException, $"{name}: expected InvalidDataException, got {error?.GetType().Name ?? "success"} {error?.Message}");
    }

    private static void AssertRejectedPack(string name, byte[] pack, string key = "airframe.simdef")
    {
        Exception? error = Record.Exception(() => SimDef.Load(new Dictionary<string, ReadOnlyMemory<byte>> { [key] = pack }));
        Assert.True(error is InvalidDataException, $"{name}: expected InvalidDataException, got {error?.GetType().Name ?? "success"} {error?.Message}");
    }

    private static int Schema(byte[] pack) => BinaryPrimitives.ReadUInt16LittleEndian(pack.AsSpan(SimDef.HeaderSize + 4));

    private static AirframeDefinition LoadAirframe(byte[] pack) =>
        SimDef.Load(new Dictionary<string, ReadOnlyMemory<byte>> { ["airframe.simdef"] = pack }).Airframes["airframe.simdef"];

    private readonly record struct RawSection(ushort Id, ushort Flags, ushort Version, byte[] Payload);

    private static List<RawSection> ParseSections(byte[] pack)
    {
        Assert.True(pack.Length >= SimDef.HeaderSize, "pack shorter than its header");
        Assert.True(pack.AsSpan(0, 8).SequenceEqual(SimDef.Magic), "bad pack magic");
        Assert.Equal((ushort)1, BinaryPrimitives.ReadUInt16LittleEndian(pack.AsSpan(8)));
        int count = BinaryPrimitives.ReadUInt16LittleEndian(pack.AsSpan(14));
        Assert.Equal((uint)(pack.Length - SimDef.HeaderSize), BinaryPrimitives.ReadUInt32LittleEndian(pack.AsSpan(16)));
        int offset = SimDef.HeaderSize;
        var sections = new List<RawSection>();
        for (int index = 0; index < count; index++)
        {
            Assert.True(offset + SimDef.SectionHeaderSize <= pack.Length, "section header past end of pack");
            ushort id = BinaryPrimitives.ReadUInt16LittleEndian(pack.AsSpan(offset));
            ushort flags = BinaryPrimitives.ReadUInt16LittleEndian(pack.AsSpan(offset + 2));
            ushort version = BinaryPrimitives.ReadUInt16LittleEndian(pack.AsSpan(offset + 4));
            Assert.Equal((ushort)0, BinaryPrimitives.ReadUInt16LittleEndian(pack.AsSpan(offset + 6)));
            uint length = BinaryPrimitives.ReadUInt32LittleEndian(pack.AsSpan(offset + 8));
            Assert.True(offset + SimDef.SectionHeaderSize + length <= pack.Length, "section payload past end of pack");
            sections.Add(new RawSection(id, flags, version, pack.AsSpan(offset + SimDef.SectionHeaderSize, checked((int)length)).ToArray()));
            offset += SimDef.SectionHeaderSize + checked((int)length);
        }

        Assert.Equal(pack.Length, offset);
        return sections;
    }

    private static byte[] BuildPack(byte[] template, IReadOnlyList<RawSection> sections)
    {
        int payloadBytes = sections.Sum(section => SimDef.SectionHeaderSize + section.Payload.Length);
        var result = new byte[SimDef.HeaderSize + payloadBytes];
        template.AsSpan(0, SimDef.HeaderSize).CopyTo(result);
        BinaryPrimitives.WriteUInt16LittleEndian(result.AsSpan(14), checked((ushort)sections.Count));
        BinaryPrimitives.WriteUInt32LittleEndian(result.AsSpan(16), checked((uint)payloadBytes));
        int offset = SimDef.HeaderSize;
        foreach (RawSection section in sections)
        {
            BinaryPrimitives.WriteUInt16LittleEndian(result.AsSpan(offset), section.Id);
            BinaryPrimitives.WriteUInt16LittleEndian(result.AsSpan(offset + 2), section.Flags);
            BinaryPrimitives.WriteUInt16LittleEndian(result.AsSpan(offset + 4), section.Version);
            BinaryPrimitives.WriteUInt16LittleEndian(result.AsSpan(offset + 6), 0);
            BinaryPrimitives.WriteUInt32LittleEndian(result.AsSpan(offset + 8), checked((uint)section.Payload.Length));
            section.Payload.CopyTo(result.AsSpan(offset + SimDef.SectionHeaderSize));
            offset += SimDef.SectionHeaderSize + section.Payload.Length;
        }

        return result;
    }

    private static byte[] MutateSection(byte[] pack, ushort id, Func<RawSection, RawSection> mutate)
    {
        List<RawSection> sections = ParseSections(pack);
        int index = sections.FindIndex(section => section.Id == id);
        Assert.True(index >= 0, $"Section {id} missing from pack.");
        sections[index] = mutate(sections[index]);
        return BuildPack(pack, sections);
    }

    private static byte[] BuildWithout(byte[] pack, ushort removeId)
    {
        List<RawSection> sections = ParseSections(pack);
        Assert.Contains(sections, section => section.Id == removeId);
        return BuildPack(pack, sections.Where(section => section.Id != removeId).ToArray());
    }

    private static byte[] PatchPayloadByte(byte[] pack, ushort id, int offset, byte value) =>
        MutateSection(pack, id, section =>
        {
            byte[] payload = (byte[])section.Payload.Clone();
            payload[offset] = value;
            return section with { Payload = payload };
        });

    private static byte[] PatchPayloadUInt32(byte[] pack, ushort id, int offset, uint value) =>
        MutateSection(pack, id, section =>
        {
            byte[] payload = (byte[])section.Payload.Clone();
            BinaryPrimitives.WriteUInt32LittleEndian(payload.AsSpan(offset), value);
            return section with { Payload = payload };
        });

    private static byte[] PatchPayloadDouble(byte[] pack, ushort id, int offset, double value) =>
        MutateSection(pack, id, section =>
        {
            byte[] payload = (byte[])section.Payload.Clone();
            BinaryPrimitives.WriteDoubleLittleEndian(payload.AsSpan(offset), value);
            return section with { Payload = payload };
        });

    private static byte[] PatchDefinitionDouble(byte[] pack, int payloadOffset, double value)
    {
        List<RawSection> sections = ParseSections(pack);
        int index = sections.FindIndex(section => section.Id == 1);
        Assert.True(index >= 0, "Definition section 1 missing.");
        byte[] payload = (byte[])sections[index].Payload.Clone();
        Assert.True(payloadOffset >= 0 && payloadOffset + sizeof(double) <= payload.Length);
        BinaryPrimitives.WriteDoubleLittleEndian(payload.AsSpan(payloadOffset), value);
        sections[index] = sections[index] with { Payload = payload };
        return BuildPack(pack, sections);
    }

    private static byte[] Digest(in SimWorld world)
    {
        var digest = new byte[32];
        SimWorld.ComputeStateHash(in world, digest);
        return digest;
    }

    private static string Hex(ReadOnlySpan<byte> bytes) => Convert.ToHexString(bytes);
}
