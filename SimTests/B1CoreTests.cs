using System;
using System.Buffers.Binary;
using System.Collections.Generic;
using System.Globalization;
using System.IO;
using System.Linq;
using System.Text;
using SimCli;
using SimCore;
using SimCore.Contracts;
using Xunit;

namespace SimTests;

public sealed class B1CoreTests
{
    private const double Dt = 1.0 / 120;
    private static readonly double[] DenseMach =
        [0.80, 0.85, 0.90, 0.95, 1.00, 1.05, 1.10, 1.15, 1.20, 1.25];
    private static readonly double[] WaveCl = [-0.5, 0.0, 0.5, 1.0, 1.5];
    private static readonly double[] WaveValues = [0.0, 0.0, 0.08, 0.12, 0.18];
    private static readonly double[] WavePair = [0.02, 0.06];
    private static readonly double[] DualMachs = [0.0, 1.0, 2.0];
    private static readonly double[] DualAltitudes = [0.0, 11000.0];

    private const string DualRoot = """
        dual_regime_propulsion:
          mil_throttle: 0.8
          ab_min_fraction: 0.25
          dry_lag_up_s: 0.5
          dry_lag_down_s: 0.7
          ab_lag_up_s: 0.3
          ab_lag_down_s: 0.4
          dry_idle_thrust_table:
            mach: [0.0, 1.0, 2.0]
            rows:
              - { altitude_m: 0, thrust_n: [1000, 1200, 1500] }
              - { altitude_m: 11000, thrust_n: [400, 500, 700] }
          dry_mil_thrust_table:
            mach: [0.0, 1.0, 2.0]
            rows:
              - { altitude_m: 0, thrust_n: [1800, 2200, 2600] }
              - { altitude_m: 11000, thrust_n: [800, 900, 1000] }
          tsfc_dry_kg_per_n_s_table:
            mach: [0.0, 1.0, 2.0]
            rows:
              - { altitude_m: 0, tsfc_kg_per_n_s: [0.0001, 0.00012, 0.00015] }
              - { altitude_m: 11000, tsfc_kg_per_n_s: [0.00008, 0.00009, 0.0001] }
          ab_max_thrust_table:
            mach: [0.0, 1.0, 2.0]
            rows:
              - { altitude_m: 0, thrust_n: [3000, 3600, 4200] }
              - { altitude_m: 11000, thrust_n: [1300, 1500, 1700] }
          tsfc_ab_total_kg_per_n_s_table:
            mach: [0.0, 1.0, 2.0]
            rows:
              - { altitude_m: 0, tsfc_kg_per_n_s: [0.0002, 0.00022, 0.00025] }
              - { altitude_m: 11000, tsfc_kg_per_n_s: [0.00015, 0.00017, 0.0002] }
        fuel:
          capacity_kg: 2000
          full_inertia: { x_kg_m2: 2000, y_kg_m2: 2500, z_kg_m2: 4000 }
          full_cg_shift_x_m: 0
        """;

    [Fact]
    public void MachCorrectionsApplyAcShiftWaveDragAndProjectionFromBaseCoefficients()
    {
        double[] dx = Enumerable.Repeat(0.1, DenseMach.Length).ToArray();
        double[] dcm0 = Enumerable.Repeat(0.02, DenseMach.Length).ToArray();
        double[] wave = DenseMach.SelectMany(_ => WaveValues).ToArray();
        var onlyAc = new MachAeroCorrections(DenseMach, dx, dcm0, [], [], []);
        var onlyWave = new MachAeroCorrections([], [], [], DenseMach, WaveCl, wave);
        var both = new MachAeroCorrections(DenseMach, dx, dcm0, DenseMach, WaveCl, wave);
        var baseCoefficients = new AeroCoefficients(-0.02, 0.01, -0.5, 0.03, 0.10, 0.04, AeroRanges.Beta);
        const double alpha = 0.1;
        const double beta = 0.05;
        const double mach = 1.0;
        double cosAlpha = Math.Cos(alpha), sinAlpha = Math.Sin(alpha);
        double cosBeta = Math.Cos(beta), sinBeta = Math.Sin(beta);
        double cl = (-baseCoefficients.Cz * cosAlpha) + (baseCoefficients.Cx * sinAlpha);
        double clWeight = (cl - WaveCl[1]) / (WaveCl[2] - WaveCl[1]);
        double deltaCd = WaveValues[1] + ((WaveValues[2] - WaveValues[1]) * clWeight);
        double expectedCx = baseCoefficients.Cx - (deltaCd * cosAlpha * cosBeta);
        double expectedCy = baseCoefficients.Cy - (deltaCd * sinBeta);
        double expectedCz = baseCoefficients.Cz - (deltaCd * sinAlpha * cosBeta);
        // C_N = -Cz = +0.5; aft shift 0.1 at positive normal force gives -0.05 nose-down.
        double expectedCm = baseCoefficients.Cm - (0.5 * 0.1) + 0.02;

        AeroCoefficients ac = onlyAc.ApplyToBase(in baseCoefficients, alpha, beta, mach);
        Assert.Equal(baseCoefficients.Cx, ac.Cx);
        Assert.Equal(baseCoefficients.Cy, ac.Cy);
        Assert.Equal(baseCoefficients.Cz, ac.Cz);
        Assert.Equal(expectedCm, ac.Cm, 12);
        Assert.Equal(AeroRanges.Beta, ac.OutOfRange);

        AeroCoefficients waveResult = onlyWave.ApplyToBase(in baseCoefficients, alpha, beta, mach);
        Assert.Equal(expectedCx, waveResult.Cx, 12);
        Assert.Equal(expectedCy, waveResult.Cy, 12);
        Assert.Equal(expectedCz, waveResult.Cz, 12);
        Assert.Equal(baseCoefficients.Cm, waveResult.Cm);
        Assert.Equal(baseCoefficients.Cl, waveResult.Cl);
        Assert.Equal(baseCoefficients.Cn, waveResult.Cn);
        Assert.Equal(AeroRanges.Beta, waveResult.OutOfRange);
        Assert.True(waveResult.Cz < baseCoefficients.Cz, "positive alpha projects wave drag toward negative body Z");

        AeroCoefficients combined = both.ApplyToBase(in baseCoefficients, alpha, beta, mach);
        Assert.Equal(expectedCm, combined.Cm, 12);
        Assert.Equal(expectedCx, combined.Cx, 12);
        Assert.Equal(expectedCy, combined.Cy, 12);
        Assert.Equal(expectedCz, combined.Cz, 12);
    }

    [Fact]
    public void MachCorrectionsArePiecewiseLinearInMachAndClampedAtEdges()
    {
        double[] machs = [0.75, 0.80, 0.85, 0.90, 0.95, 1.00, 1.05, 1.10, 1.15, 1.20, 1.25, 1.30];
        double[] dx = machs.Select(m => 0.20 * (m - 0.75)).ToArray();
        double[] dcm0 = machs.Select(m => 0.10 * (m - 0.75)).ToArray();
        double[] cl = [0.0, 1.0];
        double[] wave = machs.SelectMany(_ => WavePair).ToArray();
        var corrections = new MachAeroCorrections(machs, dx, dcm0, machs, cl, wave);
        corrections.EvaluateAcShift(0.825, out double shiftedDx, out double shiftedDcm0);
        Assert.Equal(0.20 * (0.825 - 0.75), shiftedDx, 12);
        Assert.Equal(0.10 * (0.825 - 0.75), shiftedDcm0, 12);
        corrections.EvaluateAcShift(0.70, out double clampedDx, out _);
        Assert.Equal(0.0, clampedDx, 12);
        corrections.EvaluateAcShift(1.50, out double highDx, out _);
        Assert.Equal(0.20 * (1.30 - 0.75), highDx, 12);

        // At Mach 1.025 the wave drag is the average of the 1.00 and 1.05 rows; at CL 0.25 halfway to 1.0.
        double rowLow = 0.02 + ((0.06 - 0.02) * 0.25);
        double rowHigh = 0.02 + ((0.06 - 0.02) * 0.25);
        double expected = (rowLow + rowHigh) / 2;
        Assert.Equal(expected, corrections.EvaluateWaveDrag(1.025, 0.25), 12);
        Assert.Equal(0.02, corrections.EvaluateWaveDrag(0.50, -1.0), 12);
        Assert.Equal(0.06, corrections.EvaluateWaveDrag(2.0, 5.0), 12);
        Assert.Equal(0.04, corrections.EvaluateWaveDrag(2.0, 0.5), 12);
    }

    [Fact]
    public void MachCorrectionsYamlRoundTripAndOverlapGuards()
    {
        string acBlock = """
            mach_ac_shift:
              mach: [0.80, 0.85, 0.90, 0.95, 1.00, 1.05, 1.10, 1.15, 1.20, 1.25]
              delta_x_ac_mac: [0.1, 0.1, 0.1, 0.1, 0.1, 0.1, 0.1, 0.1, 0.1, 0.1]
              delta_cm0: [0.02, 0.02, 0.02, 0.02, 0.02, 0.02, 0.02, 0.02, 0.02, 0.02]
            """;
        string waveBlock = WaveBlock();
        byte[] legacy = ConfigBaker.Bake(TableAirframe());
        Assert.Equal(10, Schema(legacy));
        Assert.DoesNotContain((ushort)29, SectionIds(legacy));
        Assert.DoesNotContain((ushort)30, SectionIds(legacy));
        Assert.False(Load(legacy).HasMachCorrections);

        byte[] pack = ConfigBaker.Bake(TableAirframe() + acBlock + "\n" + waveBlock);
        Assert.Equal(10, Schema(pack));
        Assert.Contains((ushort)29, SectionIds(pack));
        AirframeDefinition aircraft = Load(pack);
        Assert.True(aircraft.HasMachCorrections);
        MachAeroCorrections loaded = aircraft.MachCorrections!;
        Assert.True(loaded.HasAcShift && loaded.HasWaveDrag && !loaded.AllowMachTermStacking);
        Assert.Equal(DenseMach, loaded.AcMachs.ToArray());
        Assert.Equal(0.1, loaded.DeltaXAcMac[4], 12);
        Assert.Equal(0.02, loaded.DeltaCm0[4], 12);
        Assert.Equal(WaveCl, loaded.WaveCls.ToArray());
        Assert.Equal(WaveValues, loaded.DeltaCdWave[..5].ToArray());
        Assert.Equal(0.08, loaded.EvaluateWaveDrag(1.0, 0.5), 12);

        string cmMachTerm = "    - { coefficient: cm, axes: [ { variable: mach, breakpoints_lin: [0.5, 1.5] } ], values: [0.0, 0.0] }\n";
        string cxMachTerm = "    - { coefficient: cx, axes: [ { variable: mach, breakpoints_lin: [0.5, 1.5] } ], values: [0.0, 0.0] }\n";
        string baseCm = TableAirframe(extraTerms: cmMachTerm);
        string baseCx = TableAirframe(extraTerms: cxMachTerm);
        Assert.Throws<InvalidDataException>(() => ConfigBaker.Bake(baseCm + acBlock));
        Assert.Throws<InvalidDataException>(() => ConfigBaker.Bake(baseCx + waveBlock));
        byte[] allowedAc = ConfigBaker.Bake(baseCm + "allow_mach_term_stacking: true\n" + acBlock);
        Assert.True(Load(allowedAc).MachCorrections!.AllowMachTermStacking);
        byte[] allowedWave = ConfigBaker.Bake(baseCx + "allow_mach_term_stacking: true\n" + waveBlock);
        Assert.True(Load(allowedWave).MachCorrections!.AllowMachTermStacking);

        // AC shift does not overlap Cx; wave drag does not overlap Cm.
        Assert.True(Load(ConfigBaker.Bake(baseCx + acBlock)).HasMachCorrections);
        Assert.True(Load(ConfigBaker.Bake(baseCm + waveBlock)).HasMachCorrections);

        Assert.Throws<InvalidDataException>(() => ConfigBaker.Bake(TableAirframe() + "allow_mach_term_stacking: true\n"));
        Assert.Throws<InvalidDataException>(() => ConfigBaker.Bake(TableAirframe() + acBlock + "\n" + waveBlock
            .Replace("    - { mach: 0.90, delta_cd_wave: [0.0, 0.0, 0.08, 0.12, 0.18] }\n", "", StringComparison.Ordinal)));
        Assert.Throws<InvalidDataException>(() => ConfigBaker.Bake(TableAirframe() + acBlock + "\n" + waveBlock
            .Replace("[0.0, 0.0, 0.08, 0.12, 0.18]", "[0.0, 0.0, -0.08, 0.12, 0.18]", StringComparison.Ordinal)));
        Assert.Throws<InvalidDataException>(() => ConfigBaker.Bake(TableAirframe() + acBlock
            .Replace("delta_cm0: [0.02, 0.02, 0.02, 0.02, 0.02, 0.02, 0.02, 0.02, 0.02, 0.02]", "delta_cm0: [0.02]")));
        string station = File.ReadAllText(Path.Combine(AppContext.BaseDirectory, "FlightFixtures", "synthetic-airframe.yaml"));
        Assert.Throws<InvalidDataException>(() => ConfigBaker.Bake(station + acBlock));

        // Omitted delta_cm0 defaults to zero at every knot.
        byte[] noCm0 = ConfigBaker.Bake(TableAirframe() + acBlock.Replace(
            "  delta_cm0: [0.02, 0.02, 0.02, 0.02, 0.02, 0.02, 0.02, 0.02, 0.02, 0.02]", ""));
        MachAeroCorrections defaulted = Load(noCm0).MachCorrections!;
        Assert.All(defaulted.DeltaCm0.ToArray(), value => Assert.Equal(0.0, value));
    }

    [Fact]
    public void DualRegimeYamlRoundTripTablesCommandsAndFuelIdentity()
    {
        byte[] pack = ConfigBaker.Bake(TableAirframe(withEngine: false) + "\n" + DualRoot);
        Assert.Equal(10, Schema(pack));
        List<SectionInfo> sections = Sections(pack);
        SectionInfo engine = Assert.Single(sections, s => s.Id == 30);
        Assert.Equal(1, engine.Flags);
        Assert.Equal(1, engine.Version);
        Assert.DoesNotContain(sections, s => s.Id == 29);

        AirframeDefinition aircraft = Load(pack);
        Assert.True(aircraft.HasDualRegimePropulsion);
        Assert.Equal(0.0, aircraft.MaximumThrustN);
        Assert.Equal(0.0, aircraft.ThrustLagS);
        Assert.Null(aircraft.ThrustTable);
        Assert.NotNull(aircraft.Fuel);
        Assert.Equal(0.0, aircraft.Fuel!.Value.MaximumFlowKgPerS);
        Assert.Equal(2000, aircraft.Fuel.Value.CapacityKg);
        DualRegimePropulsion dual = aircraft.DualRegimePropulsion!;
        Assert.Equal(0.8, dual.MilThrottle);
        Assert.Equal(0.25, dual.AbMinFraction);
        Assert.Equal(0.5, dual.DryLagUpS);
        Assert.Equal(0.7, dual.DryLagDownS);
        Assert.Equal(0.3, dual.AbLagUpS);
        Assert.Equal(0.4, dual.AbLagDownS);
        Assert.Equal(DualMachs, dual.Machs.ToArray());
        Assert.Equal(DualAltitudes, dual.AltitudesM.ToArray());
        Assert.Equal(0.0001, dual.TsfcDryKgPerNs[0], 15);
        Assert.Equal(0.00017, dual.TsfcAbTotalKgPerNs[4], 15);

        dual.Sample(5500, 0.5, out double idle, out double mil, out double tsfcDry, out double abMax, out double tsfcAb);
        Assert.Equal(775, idle, 9);
        Assert.Equal(1425, mil, 9);
        Assert.Equal(9.75e-5, tsfcDry, 15);
        Assert.Equal(2350, abMax, 9);
        Assert.Equal(1.85e-4, tsfcAb, 15);

        dual.CommandFractions(0.4, out double dry04, out double ab04);
        Assert.Equal(0.5, dry04, 12);
        Assert.Equal(0.0, ab04, 12);
        dual.CommandFractions(0.8, out double dryMil, out double abMil);
        Assert.Equal(1.0, dryMil, 12);
        Assert.Equal(0.0, abMil, 12);
        dual.CommandFractions(0.9, out double dry09, out double ab09);
        Assert.Equal(1.0, dry09, 12);
        Assert.Equal(0.625, ab09, 12);
        dual.CommandFractions(1.0, out double dryFull, out double abFull);
        Assert.Equal(1.0, dryFull, 12);
        Assert.Equal(1.0, abFull, 12);

        // MIL and full-AB fuel identities are exact at this mid-knot point.
        Assert.Equal(mil, dual.ThrustN(5500, 0.5, 1.0, 0.0), 9);
        Assert.Equal(tsfcDry * mil, dual.MassFlowKgPerS(5500, 0.5, 1.0, 0.0), 15);
        Assert.Equal(abMax, dual.ThrustN(5500, 0.5, 1.0, 1.0), 9);
        Assert.Equal(tsfcAb * abMax, dual.MassFlowKgPerS(5500, 0.5, 1.0, 1.0), 15);
        double expectedThrust = mil + (0.625 * (abMax - mil));
        Assert.Equal(expectedThrust, dual.ThrustN(5500, 0.5, 1.0, ab09), 9);
        double expectedFlow = (tsfcDry * mil) + (0.625 * ((tsfcAb * abMax) - (tsfcDry * mil)));
        Assert.Equal(expectedFlow, dual.MassFlowKgPerS(5500, 0.5, 1.0, ab09), 15);

        // The engine section is required and role-local; a wrong flag/version is rejected by SimDef.
        byte[] badFlags = (byte[])pack.Clone();
        int sectionOffset = SectionOffset(pack, 30);
        BinaryPrimitives.WriteUInt16LittleEndian(badFlags.AsSpan(sectionOffset + 2), 0);
        Assert.Throws<InvalidDataException>(() => Load(badFlags));
        byte[] badVersion = (byte[])pack.Clone();
        BinaryPrimitives.WriteUInt16LittleEndian(badVersion.AsSpan(sectionOffset + 4), 2);
        Assert.Throws<InvalidDataException>(() => Load(badVersion));
    }

    [Fact]
    public void DualRegimeYamlRejectionsCoverLegacySlotsFuelGridsKnotsAndAfterburnerEdges()
    {
        string table = TableAirframe(withEngine: false);
        Assert.Throws<InvalidDataException>(() => ConfigBaker.Bake(table + "\n" + DualRoot + "\nmaximum_thrust_n: 100\n"));
        Assert.Throws<InvalidDataException>(() => ConfigBaker.Bake(table + "\n" + DualRoot.Replace(
            "  capacity_kg: 2000\n", "  capacity_kg: 2000\n  maximum_flow_kg_per_s: 1\n", StringComparison.Ordinal)));
        Assert.Throws<InvalidDataException>(() => ConfigBaker.Bake(table + "\n" + DualRoot.Replace(
            "  capacity_kg: 2000\n", "  capacity_kg: 0\n", StringComparison.Ordinal)));
        Assert.Throws<InvalidDataException>(() => ConfigBaker.Bake(table + "\n" + DualRoot.Replace(
            "fuel:\n  capacity_kg: 2000\n  full_inertia: { x_kg_m2: 2000, y_kg_m2: 2500, z_kg_m2: 4000 }\n  full_cg_shift_x_m: 0", "", StringComparison.Ordinal)));
        Assert.Throws<InvalidDataException>(() => ConfigBaker.Bake(table + "\n" + DualRoot.Replace(
            "  dry_lag_up_s: 0.5\n  dry_lag_down_s: 0.7\n  ab_lag_up_s: 0.3\n  ab_lag_down_s: 0.4\n", "")));

        // Grid mismatch between tables.
        Assert.Throws<InvalidDataException>(() => ConfigBaker.Bake(table + "\n" + DualRoot.Replace(
            "    mach: [0.0, 1.0, 2.0]\n    rows:\n      - { altitude_m: 0, thrust_n: [3000, 3600, 4200] }",
            "    mach: [0.0, 1.0, 2.1]\n    rows:\n      - { altitude_m: 0, thrust_n: [3000, 3600, 4200] }", StringComparison.Ordinal)));

        // Knot-rule violations.
        string badMil = DualRoot.Replace("thrust_n: [1800, 2200, 2600]", "thrust_n: [1000, 2200, 2600]", StringComparison.Ordinal);
        Assert.Throws<InvalidDataException>(() => ConfigBaker.Bake(table + "\n" + badMil));
        string badAb = DualRoot.Replace("thrust_n: [3000, 3600, 4200]", "thrust_n: [1800, 3600, 4200]", StringComparison.Ordinal);
        Assert.Throws<InvalidDataException>(() => ConfigBaker.Bake(table + "\n" + badAb));
        string badTsfc = DualRoot.Replace("tsfc_kg_per_n_s: [0.0002, 0.00022, 0.00025]", "tsfc_kg_per_n_s: [0.00009, 0.00022, 0.00025]", StringComparison.Ordinal);
        Assert.Throws<InvalidDataException>(() => ConfigBaker.Bake(table + "\n" + badTsfc));
        string zeroFlow = DualRoot.Replace("tsfc_kg_per_n_s: [0.0001, 0.00012, 0.00015]", "tsfc_kg_per_n_s: [0.0, 0.00012, 0.00015]", StringComparison.Ordinal);
        Assert.Throws<InvalidDataException>(() => ConfigBaker.Bake(table + "\n" + zeroFlow));

        // mil_throttle == 1 forbids AB tables and a nonzero ab_min_fraction.
        string noAb = DualRoot.Replace("  mil_throttle: 0.8\n  ab_min_fraction: 0.25\n", "  mil_throttle: 1.0\n")
            .Replace("  ab_max_thrust_table:\n    mach: [0.0, 1.0, 2.0]\n    rows:\n      - { altitude_m: 0, thrust_n: [3000, 3600, 4200] }\n      - { altitude_m: 11000, thrust_n: [1300, 1500, 1700] }\n", "", StringComparison.Ordinal)
            .Replace("  tsfc_ab_total_kg_per_n_s_table:\n    mach: [0.0, 1.0, 2.0]\n    rows:\n      - { altitude_m: 0, tsfc_kg_per_n_s: [0.0002, 0.00022, 0.00025] }\n      - { altitude_m: 11000, tsfc_kg_per_n_s: [0.00015, 0.00017, 0.0002] }\n", "", StringComparison.Ordinal);
        AirframeDefinition noAbAircraft = Load(ConfigBaker.Bake(table + "\n" + noAb));
        Assert.False(noAbAircraft.DualRegimePropulsion!.HasAfterburnerTables);
        Assert.Throws<InvalidDataException>(() => ConfigBaker.Bake(table + "\n" + DualRoot.Replace(
            "  mil_throttle: 0.8\n  ab_min_fraction: 0.25\n", "  mil_throttle: 1.0\n  ab_min_fraction: 0.25\n", StringComparison.Ordinal)));
        Assert.Throws<InvalidDataException>(() => ConfigBaker.Bake(table + "\n" + noAb.Replace(
            "  mil_throttle: 1.0\n", "  mil_throttle: 1.0\n  ab_min_fraction: 0.25\n", StringComparison.Ordinal)));

        // AB tables are required when mil_throttle < 1.
        Assert.Throws<InvalidDataException>(() => ConfigBaker.Bake(table + "\n" + DualRoot.Replace(
            "  ab_max_thrust_table:\n    mach: [0.0, 1.0, 2.0]\n    rows:\n      - { altitude_m: 0, thrust_n: [3000, 3600, 4200] }\n      - { altitude_m: 11000, thrust_n: [1300, 1500, 1700] }\n", "", StringComparison.Ordinal)));
        Assert.Throws<InvalidDataException>(() => ConfigBaker.Bake(table + "\n" + DualRoot
            + "\nthrust_table:\n  mach: [0, 1]\n  rows:\n    - { altitude_m: 0, multiplier_lin: [1, 1] }\n"));

        // Legacy raw packs with zero placeholders and no engine section are rejected; fuel-less gliders stay valid.
        byte[] dualPack = ConfigBaker.Bake(table + "\n" + DualRoot);
        Assert.Throws<InvalidDataException>(() => Load(RemoveSection(dualPack, 30)));
        Assert.False(Load(ConfigBaker.Bake(TableAirframe("\nmaximum_thrust_n: 0\n", withEngine: false))).HasDualRegimePropulsion);
    }

    [Fact]
    public void DualRegimeSingleBodySnapshotUsesSchemaNineteenAndCoversFractions()
    {
        byte[] pack = ConfigBaker.Bake(TableAirframe(withEngine: false) + "\n" + DualRoot);
        var packs = new Dictionary<string, ReadOnlyMemory<byte>>
        {
            ["a.simdef"] = pack,
            ["air.simdef"] = ConfigBaker.Bake(File.ReadAllText(Path.Combine(AppContext.BaseDirectory, "FlightFixtures", "air.yaml"))),
        };
        SimDefSet assets = SimDef.Load(packs);
        AirframeDefinition aircraft = assets.Airframes["a.simdef"];
        var setup = new FlightSetup(aircraft, assets.Atmospheres["air.simdef"], "a.simdef", "air.simdef");
        var initial = new FlightState(new Vec3d(0, 0, 1000), new Vec3d(0, 150, 0), new Quatd(0, 0, 0, 1), default);
        var world = new SimWorld(Dt, 7, 4, 4, 23, setup, initial);
        var scratch = new SimWorld(Dt, 7, 4, 4, 23, setup, initial);
        var direct = new SimWorld(Dt, 7, 4, 4, 23, setup with { Definition = Load(ConfigBaker.Bake(TableAirframe())) }, initial);
        var idle = new PlayerInput { ThrottleLin = 0.4 };
        var full = new PlayerInput { ThrottleLin = 1.0 };
        SimWorld.AdvanceSteps(ref world, in idle, 3, Dt);
        SimSnapshot capture = SimWorld.CaptureSnapshot(in world);
        Assert.Equal(19u, capture.Header.SchemaVersion);
        byte[] captured = Digest(world);
        Assert.False(SimWorld.TryRestoreSnapshot(in capture, ref direct));
        SimWorld.CloneForScratch(in world, ref scratch);
        SimWorld.AdvanceSteps(ref scratch, in full, 30, Dt);
        Assert.Equal(captured, Digest(world));
        SimWorld.AdvanceSteps(ref world, in full, 30, Dt);
        Assert.Equal(Digest(world), Digest(scratch));
        Assert.True(SimWorld.TryRestoreSnapshot(in capture, ref scratch));
        Assert.Equal(captured, Digest(scratch));
        Assert.True(world.AirframeState.Engine.Initialized);
        Assert.InRange(world.AirframeState.Engine.DryPowerFrac, 0.0, 1.0);
        Assert.InRange(world.AirframeState.Engine.AbPowerFrac, 0.0, 1.0);
        byte[] before = Digest(world);
        SimWorld.AdvanceSteps(ref world, in full, 20, Dt);
        Assert.NotEqual(Convert.ToHexString(before), Convert.ToHexString(Digest(world)));
    }

    [Fact]
    public void MachOnlyWorldsKeepLegacySchemasAndMultiBodyDualUsesSchemaTwenty()
    {
        string table = TableAirframe();
        string acBlock = """
            mach_ac_shift:
              mach: [0.80, 0.85, 0.90, 0.95, 1.00, 1.05, 1.10, 1.15, 1.20, 1.25]
              delta_x_ac_mac: [0.0, 0.0, 0.0, 0.0, 0.05, 0.05, 0.05, 0.05, 0.05, 0.05]
            """;
        byte[] machOnly = ConfigBaker.Bake(table + acBlock);
        byte[] dualOnly = ConfigBaker.Bake(TableAirframe(withEngine: false) + "\n" + DualRoot);
        byte[] both = ConfigBaker.Bake(TableAirframe(withEngine: false) + acBlock + "\n" + DualRoot);
        var packs = new Dictionary<string, ReadOnlyMemory<byte>>
        {
            ["legacy.simdef"] = ConfigBaker.Bake(table),
            ["mach.simdef"] = machOnly,
            ["dual.simdef"] = dualOnly,
            ["both.simdef"] = both,
            ["air.simdef"] = ConfigBaker.Bake(File.ReadAllText(Path.Combine(AppContext.BaseDirectory, "FlightFixtures", "air.yaml"))),
        };
        SimDefSet assets = SimDef.Load(packs);
        var initial = new FlightState(new Vec3d(0, 0, 5000), new Vec3d(0, 180, 0), new Quatd(0, 0, 0, 1), default);
        var input = new PlayerInput { ThrottleLin = 0.9 };

        var legacyWorld = SimWorld.CreateFlight(Dt, 1, 8, 8, assets, "legacy.simdef", "air.simdef", initial);
        var machWorld = SimWorld.CreateFlight(Dt, 1, 8, 8, assets, "mach.simdef", "air.simdef", initial);
        SimWorld.AdvanceSteps(ref legacyWorld, in input, 10, Dt);
        SimWorld.AdvanceSteps(ref machWorld, in input, 10, Dt);
        Assert.Equal(2u, SimWorld.CaptureSnapshot(in legacyWorld).Header.SchemaVersion);
        Assert.Equal(2u, SimWorld.CaptureSnapshot(in machWorld).Header.SchemaVersion);
        Assert.NotEqual(Convert.ToHexString(Digest(legacyWorld)), Convert.ToHexString(Digest(machWorld)));

        SimWorld multiLegacy = SimWorld.CreateMultiBody(Dt, 3003, 16, 4096, assets.ConfigSetHash);
        multiLegacy.SpawnAirframe(assets, "legacy.simdef", "air.simdef", null, initial, faction: 1);
        SimWorld.AdvanceSteps(ref multiLegacy, in input, 10, Dt);
        Assert.Equal(18u, SimWorld.CaptureSnapshot(in multiLegacy).Header.SchemaVersion);

        SimWorld multiMach = SimWorld.CreateMultiBody(Dt, 3003, 16, 4096, assets.ConfigSetHash);
        multiMach.SpawnAirframe(assets, "mach.simdef", "air.simdef", null, initial, faction: 1);
        SimWorld.AdvanceSteps(ref multiMach, in input, 10, Dt);
        Assert.Equal(18u, SimWorld.CaptureSnapshot(in multiMach).Header.SchemaVersion);

        SimWorld multiDual = SimWorld.CreateMultiBody(Dt, 3003, 16, 4096, assets.ConfigSetHash);
        multiDual.SpawnAirframe(assets, "legacy.simdef", "air.simdef", null, initial, faction: 1);
        multiDual.SpawnAirframe(assets, "dual.simdef", "air.simdef", null, initial with { PositionM = new Vec3d(200, 0, 5000) }, faction: 2);
        SimWorld.AdvanceSteps(ref multiDual, in input, 10, Dt);
        SimSnapshot snapshot = SimWorld.CaptureSnapshot(in multiDual);
        Assert.Equal(20u, snapshot.Header.SchemaVersion);
        byte[] captured = Digest(multiDual);
        SimWorld scratch = SimWorld.CreateMultiBody(Dt, 0, 16, 4096, assets.ConfigSetHash);
        Assert.True(SimWorld.TryRestoreSnapshot(in snapshot, ref scratch));
        Assert.Equal(captured, Digest(scratch));
        SimWorld clone = SimWorld.CreateMultiBody(Dt, 0, 16, 4096, assets.ConfigSetHash);
        SimWorld.CloneForScratch(in multiDual, ref clone);
        Assert.Equal(captured, Digest(clone));
        SimWorld.AdvanceSteps(ref multiDual, in input, 10, Dt);
        SimWorld.AdvanceSteps(ref scratch, in input, 10, Dt);
        SimWorld.AdvanceSteps(ref clone, in input, 10, Dt);
        Assert.Equal(Digest(multiDual), Digest(scratch));
        Assert.Equal(Digest(multiDual), Digest(clone));

        SimWorld multiBoth = SimWorld.CreateMultiBody(Dt, 3003, 16, 4096, assets.ConfigSetHash);
        multiBoth.SpawnAirframe(assets, "both.simdef", "air.simdef", null, initial, faction: 1);
        SimWorld.AdvanceSteps(ref multiBoth, in input, 10, Dt);
        Assert.Equal(20u, SimWorld.CaptureSnapshot(in multiBoth).Header.SchemaVersion);
    }

    private static string TableAirframe(string extraRoot = "", string extraTerms = "", bool withEngine = true) => $$"""
        role: airframe
        meta: { schema_version: 1, status: draft, sources: [], estimates: ["Synthetic test data."] }
        mass_kg: 1000
        inertia: { x_kg_m2: 1600, y_kg_m2: 2100, z_kg_m2: 3200 }
        {{(withEngine ? "maximum_thrust_n: 4000" : "")}}
        aerodynamics:
          reference: { area_m2: 10, span_m: 5, chord_m: 2 }
          moment_reference: { x_m: 0, y_m: 0, z_m: 0 }
          surface_limits: { roll_deg: 20, pitch_deg: 25, yaw_deg: 25 }
          alpha_range: { minimum_deg: -10, maximum_deg: 30 }
          beta_range: { minimum_deg: -20, maximum_deg: 20 }
          terms:
        {{extraTerms}}    - { coefficient: cx, values: [-0.03] }
            - { coefficient: cy, axes: [ { variable: beta, breakpoints_deg: [-20, 20] } ], values: [0.2, -0.2] }
            - coefficient: cz
              axes: [ { variable: alpha, breakpoints_deg: [-10, 30] } ]
              values: [0.5, -0.5]
            - { coefficient: cl, values: [0] }
            - { coefficient: cm, values: [0.02] }
            - { coefficient: cn, values: [0] }
        """ + "\n" + extraRoot;

    private static string WaveBlock()
    {
        var builder = new StringBuilder();
        builder.Append("mach_wave_drag:\n  cl: [-0.5, 0.0, 0.5, 1.0, 1.5]\n  rows:\n");
        foreach (double mach in DenseMach)
        {
            builder.Append("    - { mach: ").Append(mach.ToString("0.00", CultureInfo.InvariantCulture))
                .Append(", delta_cd_wave: [0.0, 0.0, 0.08, 0.12, 0.18] }\n");
        }

        return builder.ToString();
    }

    private static int Schema(byte[] pack) => BinaryPrimitives.ReadUInt16LittleEndian(pack.AsSpan(SimDef.HeaderSize + 4));

    private static AirframeDefinition Load(byte[] pack) =>
        SimDef.Load(new Dictionary<string, ReadOnlyMemory<byte>> { ["a.simdef"] = pack }).Airframes["a.simdef"];

    private readonly record struct SectionInfo(int Offset, ushort Id, ushort Flags, ushort Version, uint Length);

    private static List<SectionInfo> Sections(byte[] pack)
    {
        int count = BinaryPrimitives.ReadUInt16LittleEndian(pack.AsSpan(14));
        int offset = SimDef.HeaderSize;
        var sections = new List<SectionInfo>();
        for (int index = 0; index < count; index++)
        {
            ushort id = BinaryPrimitives.ReadUInt16LittleEndian(pack.AsSpan(offset));
            ushort flags = BinaryPrimitives.ReadUInt16LittleEndian(pack.AsSpan(offset + 2));
            ushort version = BinaryPrimitives.ReadUInt16LittleEndian(pack.AsSpan(offset + 4));
            uint length = BinaryPrimitives.ReadUInt32LittleEndian(pack.AsSpan(offset + 8));
            sections.Add(new SectionInfo(offset, id, flags, version, length));
            offset += SimDef.SectionHeaderSize + checked((int)length);
        }

        return sections;
    }

    private static ushort[] SectionIds(byte[] pack) => Sections(pack).Select(section => section.Id).ToArray();

    private static int SectionOffset(byte[] pack, ushort id) => Sections(pack).Single(section => section.Id == id).Offset;

    private static byte[] RemoveSection(byte[] pack, ushort removeId)
    {
        List<SectionInfo> sections = Sections(pack);
        var kept = sections.Where(section => section.Id != removeId).ToArray();
        using var stream = new MemoryStream();
        using var writer = new BinaryWriter(stream);
        writer.Write(pack, 0, SimDef.HeaderSize);
        foreach (SectionInfo section in kept)
        {
            writer.Write(pack, section.Offset, SimDef.SectionHeaderSize + checked((int)section.Length));
        }

        byte[] result = stream.ToArray();
        BinaryPrimitives.WriteUInt16LittleEndian(result.AsSpan(14), (ushort)kept.Length);
        BinaryPrimitives.WriteUInt32LittleEndian(result.AsSpan(16), (uint)(result.Length - SimDef.HeaderSize));
        return result;
    }

    private static byte[] Digest(SimWorld world)
    {
        var digest = new byte[32];
        SimWorld.ComputeStateHash(in world, digest);
        return digest;
    }
}
