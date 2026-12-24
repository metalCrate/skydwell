using System;
using System.Collections.Generic;
using System.Globalization;
using System.IO;
using System.Linq;
using SimCli;
using SimCore;
using SimCore.Contracts;
using Xunit;

namespace SimTests;

public sealed class DlzTests
{
    private static readonly string[] PackFiles = ["air.simdef", "ord.simdef", "dlz.simdef"];

    [Fact]
    public void DlzBakeLoadAndParallelDeterminismMatchSequential()
    {
        string tempDir = Path.Combine(Path.GetTempPath(), $"skydwell-dlz-{Guid.NewGuid():N}");
        Directory.CreateDirectory(tempDir);
        try
        {
            SimDefSet baseAssets = BuildSyntheticGuidedAssets(tempDir);
            DlzGridConfig grid = DlzBaker.ParseGrid(CoarseGridYaml);

            byte[] seqBytes = DlzBaker.Bake(baseAssets, "ord.simdef", "air.simdef", grid, parallel: false);
            byte[] parBytesA = DlzBaker.Bake(baseAssets, "ord.simdef", "air.simdef", grid, parallel: true);
            byte[] parBytesB = DlzBaker.Bake(baseAssets, "ord.simdef", "air.simdef", grid, parallel: true);

            Assert.Equal(seqBytes, parBytesA);
            Assert.Equal(parBytesA, parBytesB);

            File.WriteAllBytes(Path.Combine(tempDir, "dlz.simdef"), parBytesA);
            SimDefSet loaded = SimDef.LoadDirectory(tempDir, PackFiles);
            Assert.True(loaded.DlzTables.TryGetValue("dlz.simdef", out DlzTable? table));
            Assert.Equal(2, table.LaunchAltitudesM.Length);
            Assert.Equal(32, table.Cells.Length);

            foreach (DlzRangeBracket cell in table.Cells)
            {
                Assert.True(cell.RMinM >= 0.0);
                Assert.True(cell.RMinM <= cell.RNeM);
                Assert.True(cell.RNeM <= cell.RMaxM);
            }

            // Head-on (aspect = 0) at 5000 m, Mach 1.2 must have substantial R_max > R_ne > 0, and M1.2 > M0.6.
            DlzRangeBracket headOn = table.Evaluate(5000.0, 1.2, 5000.0, 0.8, 0.0);
            DlzRangeBracket lowMachLowAlt = table.Evaluate(1000.0, 0.6, 1000.0, 0.8, 0.0);
            DlzRangeBracket highMachLowAlt = table.Evaluate(1000.0, 1.2, 1000.0, 0.8, 0.0);
            DlzRangeBracket beam = table.Evaluate(5000.0, 1.2, 5000.0, 0.8, Math.PI * 0.5);
            Assert.True(headOn.RMaxM > 2000.0, $"Expected head-on R_max > 2000 m, got {headOn.RMaxM:F1} m.");
            Assert.True(headOn.RNeM >= headOn.RMinM && headOn.RNeM <= headOn.RMaxM);
            Assert.True(highMachLowAlt.RMaxM > lowMachLowAlt.RMaxM,
                $"Expected M1.2 > M0.6 head-on R_max at 1000 m (M1.2={highMachLowAlt.RMaxM:F1}, M0.6={lowMachLowAlt.RMaxM:F1}).");
            Assert.True(highMachLowAlt.RNeM > lowMachLowAlt.RNeM,
                $"Expected M1.2 > M0.6 head-on R_ne at 1000 m (M1.2={highMachLowAlt.RNeM:F1}, M0.6={lowMachLowAlt.RNeM:F1}).");
            // Evading target turn depends on initial aspect, so head-on vs beam R_ne differ.
            Assert.NotEqual(headOn.RNeM, beam.RNeM);

            // When min_range_m is inside arming distance, R_max and R_ne must not collapse to zero.
            DlzGridConfig armingGrid = DlzBaker.ParseGrid(ArmingTestGridYaml);
            byte[] armingBytes = DlzBaker.Bake(baseAssets, "ord.simdef", "air.simdef", armingGrid, parallel: true);
            File.WriteAllBytes(Path.Combine(tempDir, "dlz.simdef"), armingBytes);
            SimDefSet armingLoaded = SimDef.LoadDirectory(tempDir, PackFiles);
            DlzTable armingTable = armingLoaded.DlzTables["dlz.simdef"];
            DlzRangeBracket armingBracket = armingTable.Evaluate(5000.0, 1.2, 5000.0, 0.8, 0.0);
            Assert.True(armingBracket.RMinM > 150.0, $"Expected R_min > 150 m due to arming delay, got {armingBracket.RMinM:F1} m.");
            Assert.True(armingBracket.RMaxM > 2000.0, $"Expected R_max > 2000 m even when min_range_m is unarmed, got {armingBracket.RMaxM:F1} m.");
            Assert.True(armingBracket.RNeM > armingBracket.RMinM, $"Expected evading R_ne > R_min, got RNe={armingBracket.RNeM:F1}, RMin={armingBracket.RMinM:F1}.");
            Assert.True(armingBracket.RNeM <= armingBracket.RMaxM);
        }
        finally
        {
            Directory.Delete(tempDir, recursive: true);
        }
    }

    [Fact]
    public void DlzMultilinearInterpolationClampingAndZeroAllocation()
    {
        double[] a0 = [1000.0, 5000.0];
        double[] a1 = [0.6, 1.2];
        double[] a2 = [1000.0, 5000.0];
        double[] a3 = [0.5, 1.0];
        double[] a4 = [0.0, Math.PI];

        var cells = new DlzRangeBracket[32];
        for (int i = 0; i < 32; i++)
        {
            cells[i] = new DlzRangeBracket(500.0 + i * 10.0, 2000.0 + i * 50.0, 4000.0 + i * 100.0);
        }

        var table = new DlzTable(a0, a1, a2, a3, a4, cells);

        // Exact corner and out-of-bounds clamping.
        DlzRangeBracket lowCorner = table.Evaluate(1000.0, 0.6, 1000.0, 0.5, 0.0);
        Assert.Equal(cells[0], lowCorner);
        Assert.Equal(cells[0], table.Evaluate(0.0, 0.1, 0.0, 0.0, -1.0));
        Assert.Equal(cells[31], table.Evaluate(20000.0, 3.0, 20000.0, 3.0, 5.0));

        // Center midpoint equals average of all 32 corners.
        DlzRangeBracket mid = table.Evaluate(3000.0, 0.9, 3000.0, 0.75, Math.PI * 0.5);
        double avgMin = 0, avgNe = 0, avgMax = 0;
        for (int i = 0; i < 32; i++)
        {
            avgMin += cells[i].RMinM / 32.0;
            avgNe += cells[i].RNeM / 32.0;
            avgMax += cells[i].RMaxM / 32.0;
        }

        Assert.Equal(avgMin, mid.RMinM, 9);
        Assert.Equal(avgNe, mid.RNeM, 9);
        Assert.Equal(avgMax, mid.RMaxM, 9);

        // Warmup then verify zero managed allocations in Evaluate.
        _ = table.Evaluate(3000.0, 0.9, 3000.0, 0.75, 1.0);
        int gen0Before = GC.CollectionCount(0);
        long allocBefore = GC.GetAllocatedBytesForCurrentThread();
        for (int i = 0; i < 1000; i++)
        {
            _ = table.Evaluate(2500.0, 0.85, 4000.0, 0.7, 0.5);
        }

        long allocAfter = GC.GetAllocatedBytesForCurrentThread();
        int gen0After = GC.CollectionCount(0);
        Assert.Equal(0L, allocAfter - allocBefore);
        Assert.Equal(gen0Before, gen0After);
    }

    [Fact]
    public void DlzValidationRejectsNonMonotonicAxesAndInvalidBrackets()
    {
        double[] valid = [1.0, 2.0];
        double[] validAspect = [0.0, 1.0];
        var cells = new DlzRangeBracket[32];
        for (int i = 0; i < 32; i++)
        {
            cells[i] = new DlzRangeBracket(100.0, 500.0, 1000.0);
        }

        Assert.Throws<ArgumentException>(() => new DlzTable([1.0], valid, valid, valid, validAspect, cells));
        Assert.Throws<ArgumentException>(() => new DlzTable([2.0, 1.0], valid, valid, valid, validAspect, cells));

        var badCells = (DlzRangeBracket[])cells.Clone();
        badCells[0] = new DlzRangeBracket(600.0, 500.0, 1000.0);
        Assert.Throws<ArgumentException>(() => new DlzTable(valid, valid, valid, valid, validAspect, badCells));

        // Reject malformed DLZ pack with overflowing axis counts cleanly via InvalidDataException.
        string tempDir = Path.Combine(Path.GetTempPath(), $"skydwell-dlz-bad-{Guid.NewGuid():N}");
        Directory.CreateDirectory(tempDir);
        try
        {
            SimDefSet baseAssets = BuildSyntheticGuidedAssets(tempDir);
            byte[] validDlz = DlzBaker.Bake(baseAssets, "ord.simdef", "air.simdef", DlzBaker.ParseGrid(CoarseGridYaml), parallel: false);
            byte[] overflowDlz = (byte[])validDlz.Clone();
            System.Buffers.Binary.BinaryPrimitives.WriteUInt32LittleEndian(overflowDlz.AsSpan(SimDef.HeaderSize + SimDef.SectionHeaderSize), 0x40000001u);
            System.Buffers.Binary.BinaryPrimitives.WriteUInt32LittleEndian(overflowDlz.AsSpan(SimDef.HeaderSize + SimDef.SectionHeaderSize + 4), 0x40000001u);
            Assert.Throws<InvalidDataException>(() => SimDef.Load(new Dictionary<string, ReadOnlyMemory<byte>>
            {
                ["air.simdef"] = File.ReadAllBytes(Path.Combine(tempDir, "air.simdef")),
                ["ord.simdef"] = File.ReadAllBytes(Path.Combine(tempDir, "ord.simdef")),
                ["dlz.simdef"] = overflowDlz,
            }));

            // Invalid warhead and oversized 5x100-axis grid fail upfront in ParseGrid (not OverflowException/AggregateException).
            string badGridYaml = CoarseGridYaml.Replace("proximity_radius_m: 12.0", "proximity_radius_m: -1.0");
            Assert.Throws<InvalidDataException>(() => DlzBaker.ParseGrid(badGridYaml));

            string axis100 = "[" + string.Join(", ", System.Linq.Enumerable.Range(1, 100).Select(i => i.ToString(System.Globalization.CultureInfo.InvariantCulture))) + "]";
            string aspect100 = "[" + string.Join(", ", System.Linq.Enumerable.Range(0, 100).Select(i => (i * 0.03).ToString(System.Globalization.CultureInfo.InvariantCulture))) + "]";
            string hugeGridYaml = $"""
                launch_altitudes_m: {axis100}
                launch_machs: {axis100}
                target_altitudes_m: {axis100}
                target_machs: {axis100}
                target_aspects_rad: {aspect100}
                min_range_m: 500.0
                max_range_m: 8000.0
                search_steps: 10
                max_flight_s: 12.0
                dt: 0.016666666666666666
                evasion_accel_g: 5.0
                warhead:
                  arming_delay_s: 0.5
                  proximity_radius_m: 12.0
                  frag_cone_half_angle_rad: 1.0471975511965976
                  frag_mass_kg: 4.5
                  lethal_energy_threshold_j: 50000.0
                  target_radius_m: 2.0
                """;
            Assert.Throws<InvalidDataException>(() => DlzBaker.ParseGrid(hugeGridYaml));

            // End-to-end SimCli bake-dlz invocation and error-exit check.
            string gridPath = Path.Combine(tempDir, "grid.yaml");
            string dlzOutPath = Path.Combine(tempDir, "cli-dlz.simdef");
            File.WriteAllText(gridPath, CoarseGridYaml);
            string simCliDll = typeof(DlzBaker).Assembly.Location;
            using var okProc = System.Diagnostics.Process.Start(new System.Diagnostics.ProcessStartInfo
            {
                FileName = "dotnet",
                ArgumentList = { simCliDll, "bake-dlz", tempDir, "ord.simdef", "air.simdef", gridPath, dlzOutPath },
                RedirectStandardOutput = true,
                RedirectStandardError = true,
                UseShellExecute = false
            })!;
            okProc.WaitForExit();
            Assert.Equal(0, okProc.ExitCode);
            Assert.True(File.Exists(dlzOutPath));
            Assert.Equal(validDlz, File.ReadAllBytes(dlzOutPath));

            string badGridPath = Path.Combine(tempDir, "bad-grid.yaml");
            File.WriteAllText(badGridPath, hugeGridYaml);
            using var badProc = System.Diagnostics.Process.Start(new System.Diagnostics.ProcessStartInfo
            {
                FileName = "dotnet",
                ArgumentList = { simCliDll, "bake-dlz", tempDir, "ord.simdef", "air.simdef", badGridPath, dlzOutPath },
                RedirectStandardOutput = true,
                RedirectStandardError = true,
                UseShellExecute = false
            })!;
            badProc.WaitForExit();
            Assert.Equal(1, badProc.ExitCode);
        }
        finally
        {
            Directory.Delete(tempDir, recursive: true);
        }
    }

    [Fact]
    public void DlzBakeAcceptsContactAndKineticZeroWarheads()
    {
        string tempDir = Path.Combine(Path.GetTempPath(), $"skydwell-dlz-zero-{Guid.NewGuid():N}");
        Directory.CreateDirectory(tempDir);
        try
        {
            SimDefSet baseAssets = BuildSyntheticGuidedAssets(tempDir);
            string contactYaml = CoarseGridYaml.Replace("proximity_radius_m: 12.0", "proximity_radius_m: 0.0");
            DlzGridConfig contactGrid = DlzBaker.ParseGrid(contactYaml);
            Assert.Equal(0.0, contactGrid.Warhead.ProximityRadiusM);
            Assert.True(contactGrid.Warhead.FragMassKg > 0.0);
            byte[] contactPack = DlzBaker.Bake(baseAssets, "ord.simdef", "air.simdef", contactGrid, parallel: false);
            File.WriteAllBytes(Path.Combine(tempDir, "dlz.simdef"), contactPack);
            SimDefSet contactLoaded = SimDef.LoadDirectory(tempDir, PackFiles);
            Assert.True(contactLoaded.DlzTables.TryGetValue("dlz.simdef", out DlzTable? contactTable));
            Assert.NotNull(contactTable);
            bool anyContactDetonation = false;
            foreach (DlzRangeBracket cell in contactTable!.Cells)
            {
                Assert.True(cell.RMinM >= 0.0 && cell.RMinM <= cell.RNeM && cell.RNeM <= cell.RMaxM);
                anyContactDetonation |= cell.RMaxM > 0.0;
            }
            Assert.True(anyContactDetonation, "Expected at least one contact-fuzed DLZ cell to register a direct-hit detonation.");

            string kineticYaml = CoarseGridYaml
                .Replace("proximity_radius_m: 12.0", "proximity_radius_m: 0.0")
                .Replace("frag_mass_kg: 4.5", "frag_mass_kg: 0.0");
            DlzGridConfig kineticGrid = DlzBaker.ParseGrid(kineticYaml);
            Assert.Equal(0.0, kineticGrid.Warhead.FragMassKg);
            Assert.Equal(0.0, kineticGrid.Warhead.ProximityRadiusM);
            byte[] kineticPack = DlzBaker.Bake(baseAssets, "ord.simdef", "air.simdef", kineticGrid, parallel: false);
            Assert.True(kineticPack.Length > 0);
            File.WriteAllBytes(Path.Combine(tempDir, "dlz.simdef"), kineticPack);
            SimDefSet kineticLoaded = SimDef.LoadDirectory(tempDir, PackFiles);
            Assert.True(kineticLoaded.DlzTables.ContainsKey("dlz.simdef"));
            bool anyKineticDetonation = false;
            foreach (DlzRangeBracket cell in kineticLoaded.DlzTables["dlz.simdef"].Cells)
            {
                Assert.True(cell.RMinM >= 0.0 && cell.RMinM <= cell.RNeM && cell.RNeM <= cell.RMaxM);
                anyKineticDetonation |= cell.RMaxM > 0.0;
            }
            Assert.True(anyKineticDetonation, "Expected at least one kinetic DLZ cell to register a direct-hit detonation.");

            Assert.Throws<InvalidDataException>(() => DlzBaker.ParseGrid(
                CoarseGridYaml.Replace("frag_mass_kg: 4.5", "frag_mass_kg: -0.1")));
        }
        finally
        {
            try { Directory.Delete(tempDir, recursive: true); } catch (IOException) { } catch (UnauthorizedAccessException) { }
        }
    }

    [Fact]
    public void DlzOptionalBatteryAndLethalKillConstraintsNarrowEngagementEnvelope()
    {
        string tempDir = Path.Combine(Path.GetTempPath(), $"skydwell-dlz-constraints-{Guid.NewGuid():N}");
        Directory.CreateDirectory(tempDir);
        try
        {
            SimDefSet assets = BuildSyntheticGuidedAssets(tempDir);
            DlzGridConfig legacyGrid = DlzBaker.ParseGrid(CoarseGridYaml);
            Assert.True(double.IsPositiveInfinity(legacyGrid.MaxBatteryS));
            Assert.False(legacyGrid.RequireLethalKill);
            Assert.Equal(0.0, legacyGrid.DatalinkLatencyS);
            byte[] legacyPack = DlzBaker.Bake(assets, "ord.simdef", "air.simdef", legacyGrid, parallel: false);
            File.WriteAllBytes(Path.Combine(tempDir, "dlz.simdef"), legacyPack);
            DlzTable legacyTable = SimDef.LoadDirectory(tempDir, PackFiles).DlzTables["dlz.simdef"];
            DlzRangeBracket legacyHeadOn = legacyTable.Evaluate(5000.0, 1.2, 5000.0, 0.8, 0.0);
            Assert.True(legacyHeadOn.RMaxM > 2000.0);

            // Battery lifetime shorter than minimum time-to-intercept suppresses every DLZ cell.
            DlzGridConfig batteryGrid = DlzBaker.ParseGrid(CoarseGridYaml + "\nmax_battery_s: 0.15\n");
            Assert.Equal(0.15, batteryGrid.MaxBatteryS, 12);
            byte[] batteryPack = DlzBaker.Bake(assets, "ord.simdef", "air.simdef", batteryGrid, parallel: false);
            File.WriteAllBytes(Path.Combine(tempDir, "dlz.simdef"), batteryPack);
            DlzTable batteryTable = SimDef.LoadDirectory(tempDir, PackFiles).DlzTables["dlz.simdef"];
            foreach (DlzRangeBracket cell in batteryTable.Cells)
            {
                Assert.Equal(0.0, cell.RMaxM);
            }

            // A battery shorter than one timestep yields no flyout/detonation at all.
            DlzGridConfig tinyBatteryGrid = DlzBaker.ParseGrid(CoarseGridYaml + "\nmax_battery_s: 0.001\n");
            byte[] tinyBatteryPack = DlzBaker.Bake(assets, "ord.simdef", "air.simdef", tinyBatteryGrid, parallel: false);
            File.WriteAllBytes(Path.Combine(tempDir, "dlz.simdef"), tinyBatteryPack);
            foreach (DlzRangeBracket cell in SimDef.LoadDirectory(tempDir, PackFiles).DlzTables["dlz.simdef"].Cells)
            {
                Assert.Equal(0.0, cell.RMaxM);
            }

            // An intermediate battery keeps a positive, strictly narrower envelope and exercises the
            // evading branch (R_ne) with the battery step cap active.
            DlzGridConfig partialBatteryGrid = DlzBaker.ParseGrid(CoarseGridYaml + "\nmax_battery_s: 1.2\n");
            byte[] partialBatteryPack = DlzBaker.Bake(assets, "ord.simdef", "air.simdef", partialBatteryGrid, parallel: false);
            File.WriteAllBytes(Path.Combine(tempDir, "dlz.simdef"), partialBatteryPack);
            DlzTable partialBatteryTable = SimDef.LoadDirectory(tempDir, PackFiles).DlzTables["dlz.simdef"];
            DlzRangeBracket partialHeadOn = partialBatteryTable.Evaluate(5000.0, 1.2, 5000.0, 0.8, 0.0);
            Assert.True(partialHeadOn.RMaxM > 0.0 && partialHeadOn.RMaxM < legacyHeadOn.RMaxM,
                $"Expected intermediate battery RMax in (0, legacy={legacyHeadOn.RMaxM:F1}), got {partialHeadOn.RMaxM:F1}.");

            // Huge finite battery lifetimes (step quotient overflowing int) must not wrap the step cap.
            DlzGridConfig hugeBatteryGrid = DlzBaker.ParseGrid(CoarseGridYaml + "\nmax_battery_s: 1.0e300\n");
            Assert.True(hugeBatteryGrid.MaxBatteryS > 1.0e299);
            byte[] hugeBatteryPack = DlzBaker.Bake(assets, "ord.simdef", "air.simdef", hugeBatteryGrid, parallel: false);
            File.WriteAllBytes(Path.Combine(tempDir, "dlz.simdef"), hugeBatteryPack);
            DlzTable hugeBatteryTable = SimDef.LoadDirectory(tempDir, PackFiles).DlzTables["dlz.simdef"];
            Assert.True(hugeBatteryTable.Evaluate(5000.0, 1.2, 5000.0, 0.8, 0.0).RMaxM > 2000.0);

            // Datalink/track cue latency feeds a stale track into the guided flyout: the resulting
            // envelope must differ from the zero-latency legacy grid, while zero latency stays identical.
            DlzGridConfig latencyGrid = DlzBaker.ParseGrid(CoarseGridYaml + "\ndatalink_latency_s: 0.8\n");
            Assert.Equal(0.8, latencyGrid.DatalinkLatencyS, 12);
            byte[] latencyPack = DlzBaker.Bake(assets, "ord.simdef", "air.simdef", latencyGrid, parallel: false);
            File.WriteAllBytes(Path.Combine(tempDir, "dlz.simdef"), latencyPack);
            DlzTable latencyTable = SimDef.LoadDirectory(tempDir, PackFiles).DlzTables["dlz.simdef"];
            DlzRangeBracket latencyHeadOn = latencyTable.Evaluate(5000.0, 1.2, 5000.0, 0.8, 0.0);
            Assert.True(latencyHeadOn.RMaxM != legacyHeadOn.RMaxM || latencyHeadOn.RNeM != legacyHeadOn.RNeM,
                "Expected datalink cue latency to change the DLZ envelope versus zero-latency truth cue.");

            // Latency covering the whole flight holds the launch-time target state (RunShot and
            // evading-loop launch-state hold) instead of extrapolating the turning target backward.
            DlzGridConfig longLatencyGrid = DlzBaker.ParseGrid(CoarseGridYaml + "\ndatalink_latency_s: 100.0\n");
            byte[] longLatencyPack = DlzBaker.Bake(assets, "ord.simdef", "air.simdef", longLatencyGrid, parallel: false);
            File.WriteAllBytes(Path.Combine(tempDir, "dlz.simdef"), longLatencyPack);
            DlzTable longLatencyTable = SimDef.LoadDirectory(tempDir, PackFiles).DlzTables["dlz.simdef"];
            DlzRangeBracket longLatencyHeadOn = longLatencyTable.Evaluate(5000.0, 1.2, 5000.0, 0.8, 0.0);
            Assert.True(longLatencyHeadOn.RMaxM > 0.0, "Expected launch-state-held cue to retain a positive head-on DLZ envelope.");
            Assert.True(longLatencyHeadOn.RNeM > 0.0, "Expected launch-state-held cue to exercise a positive evading R_ne.");
            var cueCurrentPos = new Vec3d(100.0, 20.0, 5000.0);
            var cueCurrentVel = new Vec3d(30.0, 40.0, 0.0);
            var cueCurrentAccel = new Vec3d(0.0, -50.0, 0.0);
            var cueInitialPos = new Vec3d(500.0, 0.0, 5000.0);
            var cueInitialVel = new Vec3d(-250.0, 0.0, 0.0);
            (Vec3d heldPos, Vec3d heldVel, Vec3d heldAccel) = DlzBaker.ComputeEvaderCue(
                100.0, 1.0, cueCurrentPos, cueCurrentVel, cueCurrentAccel, cueInitialPos, cueInitialVel);
            Assert.Equal(cueInitialPos, heldPos);
            Assert.Equal(cueInitialVel, heldVel);
            Assert.Equal(default, heldAccel);
            (Vec3d laggedPos, Vec3d laggedVel, Vec3d laggedAccel) = DlzBaker.ComputeEvaderCue(
                0.4, 2.0, cueCurrentPos, cueCurrentVel, cueCurrentAccel, cueInitialPos, cueInitialVel);
            Assert.Equal(88.0, laggedPos.X, 12);
            Assert.Equal(0.0, laggedPos.Y, 12);
            Assert.Equal(5000.0, laggedPos.Z, 12);
            Assert.Equal(30.0, laggedVel.X, 12);
            Assert.Equal(60.0, laggedVel.Y, 12);
            Assert.Equal(0.0, laggedVel.Z, 12);
            Assert.Equal(cueCurrentAccel, laggedAccel);
            (Vec3d truthPos, Vec3d truthVel, Vec3d truthAccel) = DlzBaker.ComputeEvaderCue(
                0.0, 2.0, cueCurrentPos, cueCurrentVel, cueCurrentAccel, cueInitialPos, cueInitialVel);
            Assert.Equal(cueCurrentPos, truthPos);
            Assert.Equal(cueCurrentVel, truthVel);
            Assert.Equal(cueCurrentAccel, truthAccel);

            // Active-seeker acquisition range: outside the basket the latency cue guides; inside it
            // the seeker supplies the true current track. With zero latency and no seeker gate the
            // track is truth either way, so a finite acquisition range must reproduce legacy exactly.
            Assert.True(double.IsPositiveInfinity(legacyGrid.SeekerAcquisitionRangeM));
            DlzGridConfig seekerNoLatencyGrid = DlzBaker.ParseGrid(CoarseGridYaml + "\nseeker_acquisition_range_m: 1500.0\n");
            Assert.Equal(1500.0, seekerNoLatencyGrid.SeekerAcquisitionRangeM, 12);
            byte[] seekerNoLatencyPack = DlzBaker.Bake(assets, "ord.simdef", "air.simdef", seekerNoLatencyGrid, parallel: false);
            File.WriteAllBytes(Path.Combine(tempDir, "dlz.simdef"), seekerNoLatencyPack);
            DlzRangeBracket seekerNoLatencyHeadOn = SimDef.LoadDirectory(tempDir, PackFiles).DlzTables["dlz.simdef"].Evaluate(5000.0, 1.2, 5000.0, 0.8, 0.0);
            Assert.Equal(legacyHeadOn.RMaxM, seekerNoLatencyHeadOn.RMaxM);
            Assert.Equal(legacyHeadOn.RNeM, seekerNoLatencyHeadOn.RNeM);

            DlzGridConfig seekerOnlyGrid = DlzBaker.ParseGrid(
                CoarseGridYaml + "\ndatalink_latency_s: 100.0\nseeker_acquisition_range_m: 1500.0\n");
            Assert.Equal(1500.0, seekerOnlyGrid.SeekerAcquisitionRangeM, 12);
            byte[] seekerOnlyPack = DlzBaker.Bake(assets, "ord.simdef", "air.simdef", seekerOnlyGrid, parallel: false);
            File.WriteAllBytes(Path.Combine(tempDir, "dlz.simdef"), seekerOnlyPack);
            DlzRangeBracket seekerOnlyHeadOn = SimDef.LoadDirectory(tempDir, PackFiles).DlzTables["dlz.simdef"].Evaluate(5000.0, 1.2, 5000.0, 0.8, 0.0);
            Assert.True(seekerOnlyHeadOn.RMaxM != longLatencyHeadOn.RMaxM || seekerOnlyHeadOn.RNeM != longLatencyHeadOn.RNeM,
                "Expected seeker acquisition inside 1500 m to change the envelope versus launch-state-held cue without a seeker gate.");

            // Active-seeker lock dwell: continuous time inside the acquisition basket is required
            // before the seeker track replaces the datalink cue; leaving resets the dwell.
            Assert.Equal(0.0, legacyGrid.SeekerLockTimeS);
            double dwell = 0.0;
            Assert.False(TerminalLethality.AdvanceSeekerLock(1600.0, 1500.0, 0.5, 0.2, ref dwell));
            Assert.Equal(0.0, dwell);
            Assert.False(TerminalLethality.AdvanceSeekerLock(1400.0, 1500.0, 0.5, 0.2, ref dwell));
            Assert.Equal(0.2, dwell, 12);
            Assert.False(TerminalLethality.AdvanceSeekerLock(1499.0, 1500.0, 0.5, 0.2, ref dwell));
            Assert.Equal(0.4, dwell, 12);
            Assert.True(TerminalLethality.AdvanceSeekerLock(1000.0, 1500.0, 0.5, 0.2, ref dwell));
            Assert.Equal(0.6, dwell, 12);
            Assert.True(TerminalLethality.AdvanceSeekerLock(1000.0, 1500.0, 0.5, 0.2, ref dwell));
            Assert.False(TerminalLethality.AdvanceSeekerLock(1501.0, 1500.0, 0.5, 0.2, ref dwell));
            Assert.Equal(0.0, dwell);
            Assert.True(TerminalLethality.AdvanceSeekerLock(1000.0, 1500.0, 0.0, 0.2, ref dwell));
            Assert.Equal(0.0, dwell);
            double infiniteGateDwell = 0.0;
            Assert.False(TerminalLethality.AdvanceSeekerLock(1000.0, double.PositiveInfinity, 0.5, 0.2, ref infiniteGateDwell));
            Assert.Equal(0.0, infiniteGateDwell);

            DlzGridConfig seekerNoLatencyLockGrid = DlzBaker.ParseGrid(
                CoarseGridYaml + "\nseeker_acquisition_range_m: 1500.0\nseeker_lock_time_s: 0.5\n");
            Assert.Equal(0.5, seekerNoLatencyLockGrid.SeekerLockTimeS, 12);
            byte[] seekerNoLatencyLockPack = DlzBaker.Bake(assets, "ord.simdef", "air.simdef", seekerNoLatencyLockGrid, parallel: false);
            File.WriteAllBytes(Path.Combine(tempDir, "dlz.simdef"), seekerNoLatencyLockPack);
            DlzRangeBracket seekerNoLatencyLockHeadOn = SimDef.LoadDirectory(tempDir, PackFiles).DlzTables["dlz.simdef"].Evaluate(5000.0, 1.2, 5000.0, 0.8, 0.0);
            Assert.Equal(legacyHeadOn.RMaxM, seekerNoLatencyLockHeadOn.RMaxM);
            Assert.Equal(legacyHeadOn.RNeM, seekerNoLatencyLockHeadOn.RNeM);

            DlzGridConfig seekerLockGrid = DlzBaker.ParseGrid(
                CoarseGridYaml + "\ndatalink_latency_s: 100.0\nseeker_acquisition_range_m: 1500.0\nseeker_lock_time_s: 0.5\n");
            Assert.Equal(0.5, seekerLockGrid.SeekerLockTimeS, 12);
            byte[] seekerLockPack = DlzBaker.Bake(assets, "ord.simdef", "air.simdef", seekerLockGrid, parallel: false);
            File.WriteAllBytes(Path.Combine(tempDir, "dlz.simdef"), seekerLockPack);
            DlzRangeBracket seekerLockHeadOn = SimDef.LoadDirectory(tempDir, PackFiles).DlzTables["dlz.simdef"].Evaluate(5000.0, 1.2, 5000.0, 0.8, 0.0);
            Assert.True(seekerLockHeadOn.RMaxM != seekerOnlyHeadOn.RMaxM || seekerLockHeadOn.RNeM != seekerOnlyHeadOn.RNeM,
                "Expected a 0.5 s seeker lock dwell to delay terminal track acquisition and change the envelope versus immediate lock.");

            // A huge lethal-energy threshold makes proximity detonations non-lethal for the airframe:
            // legacy detonation-only DLZ still reports hits, while require_lethal_kill suppresses all cells.
            string nonLethalYaml = CoarseGridYaml.Replace("lethal_energy_threshold_j: 50000.0", "lethal_energy_threshold_j: 1.0e15");
            DlzGridConfig nonLethalGrid = DlzBaker.ParseGrid(nonLethalYaml);
            Assert.False(nonLethalGrid.RequireLethalKill);
            byte[] nonLethalPack = DlzBaker.Bake(assets, "ord.simdef", "air.simdef", nonLethalGrid, parallel: false);
            File.WriteAllBytes(Path.Combine(tempDir, "dlz.simdef"), nonLethalPack);
            DlzTable nonLethalTable = SimDef.LoadDirectory(tempDir, PackFiles).DlzTables["dlz.simdef"];
            Assert.True(nonLethalTable.Evaluate(5000.0, 1.2, 5000.0, 0.8, 0.0).RMaxM > 2000.0);

            DlzGridConfig lethalGrid = DlzBaker.ParseGrid(nonLethalYaml + "\nrequire_lethal_kill: true\n");
            Assert.True(lethalGrid.RequireLethalKill);
            byte[] lethalPack = DlzBaker.Bake(assets, "ord.simdef", "air.simdef", lethalGrid, parallel: false);
            File.WriteAllBytes(Path.Combine(tempDir, "dlz.simdef"), lethalPack);
            DlzTable lethalTable = SimDef.LoadDirectory(tempDir, PackFiles).DlzTables["dlz.simdef"];
            foreach (DlzRangeBracket cell in lethalTable.Cells)
            {
                Assert.Equal(0.0, cell.RMaxM);
            }

            // A normal lethal warhead still yields positive head-on and evading (R_ne) cells when
            // require_lethal_kill is true.
            DlzGridConfig lethalDefaultGrid = DlzBaker.ParseGrid(CoarseGridYaml + "\nrequire_lethal_kill: true\n");
            Assert.True(lethalDefaultGrid.RequireLethalKill);
            byte[] lethalDefaultPack = DlzBaker.Bake(assets, "ord.simdef", "air.simdef", lethalDefaultGrid, parallel: false);
            File.WriteAllBytes(Path.Combine(tempDir, "dlz.simdef"), lethalDefaultPack);
            DlzTable lethalDefaultTable = SimDef.LoadDirectory(tempDir, PackFiles).DlzTables["dlz.simdef"];
            DlzRangeBracket lethalDefaultHeadOn = lethalDefaultTable.Evaluate(5000.0, 1.2, 5000.0, 0.8, 0.0);
            Assert.True(lethalDefaultHeadOn.RMaxM > 2000.0, $"Lethal-kill-constrained DLZ should retain head-on RMax > 2000 m, got {lethalDefaultHeadOn.RMaxM:F1} m.");
            Assert.True(lethalDefaultHeadOn.RNeM > 0.0, $"Lethal-kill-constrained DLZ should retain a positive evading R_ne, got {lethalDefaultHeadOn.RNeM:F1} m.");

            // B66: configurable evader reaction delay before the R_ne target starts its lateral
            // turn toward cold (+X). Default 0 keeps the legacy immediate turn; before the delay
            // elapses heading and velocity stay constant, so the target flies straight.
            Assert.Equal(0.0, legacyGrid.EvasionReactionDelayS);
            const double evaderTurnRateRadPerS = 2.0;
            Assert.Equal(0.0, DlzBaker.ComputeEvaderHeadingDelta(1.0, evaderTurnRateRadPerS, 0.1, 0.0, 0.5));
            Assert.Equal(0.0, DlzBaker.ComputeEvaderHeadingDelta(1.0, evaderTurnRateRadPerS, 0.1, 0.499, 0.5));
            Assert.Equal(-0.2, DlzBaker.ComputeEvaderHeadingDelta(1.0, evaderTurnRateRadPerS, 0.1, 0.5, 0.5), 12);
            Assert.Equal(-0.2, DlzBaker.ComputeEvaderHeadingDelta(1.0, evaderTurnRateRadPerS, 0.1, 1.0, 0.0), 12);
            Assert.Equal(-0.05, DlzBaker.ComputeEvaderHeadingDelta(0.05, evaderTurnRateRadPerS, 0.1, 0.0, 0.0), 12);
            Assert.Equal(0.05, DlzBaker.ComputeEvaderHeadingDelta(-0.05, evaderTurnRateRadPerS, 0.1, 0.0, 0.0), 12);
            Assert.Equal(0.05, DlzBaker.ComputeEvaderHeadingDelta((-0.05) + (2.0 * Math.PI), evaderTurnRateRadPerS, 0.1, 1.0, 0.0), 12);

            DlzGridConfig zeroEvasionDelayGrid = DlzBaker.ParseGrid(CoarseGridYaml + "\nevasion_reaction_delay_s: 0.0\n");
            Assert.Equal(0.0, zeroEvasionDelayGrid.EvasionReactionDelayS);
            byte[] zeroEvasionDelayPack = DlzBaker.Bake(assets, "ord.simdef", "air.simdef", zeroEvasionDelayGrid, parallel: false);
            File.WriteAllBytes(Path.Combine(tempDir, "dlz.simdef"), zeroEvasionDelayPack);
            DlzRangeBracket zeroEvasionDelayHeadOn = SimDef.LoadDirectory(tempDir, PackFiles).DlzTables["dlz.simdef"].Evaluate(5000.0, 1.2, 5000.0, 0.8, 0.0);
            Assert.Equal(legacyHeadOn.RMaxM, zeroEvasionDelayHeadOn.RMaxM);
            Assert.Equal(legacyHeadOn.RNeM, zeroEvasionDelayHeadOn.RNeM);
            DlzGridConfig evasionDelayGrid = DlzBaker.ParseGrid(CoarseGridYaml + "\nevasion_reaction_delay_s: 0.5\n");
            Assert.Equal(0.5, evasionDelayGrid.EvasionReactionDelayS, 12);
            byte[] evasionDelayPackA = DlzBaker.Bake(assets, "ord.simdef", "air.simdef", evasionDelayGrid, parallel: false);
            byte[] evasionDelayPackB = DlzBaker.Bake(assets, "ord.simdef", "air.simdef", evasionDelayGrid, parallel: false);
            Assert.True(evasionDelayPackA.AsSpan().SequenceEqual(evasionDelayPackB), "Reaction-delay DLZ bake should be deterministic for fixed cell seeds.");
            File.WriteAllBytes(Path.Combine(tempDir, "dlz.simdef"), evasionDelayPackA);
            DlzRangeBracket evasionDelayHeadOn = SimDef.LoadDirectory(tempDir, PackFiles).DlzTables["dlz.simdef"].Evaluate(5000.0, 1.2, 5000.0, 0.8, 0.0);
            Assert.Equal(legacyHeadOn.RMaxM, evasionDelayHeadOn.RMaxM);
            Assert.True(evasionDelayHeadOn.RNeM > legacyHeadOn.RNeM,
                $"Expected a 0.5 s evader reaction delay to increase head-on R_ne (legacy={legacyHeadOn.RNeM:F3} m, delayed={evasionDelayHeadOn.RNeM:F3} m).");
            Assert.True(evasionDelayHeadOn.RNeM <= evasionDelayHeadOn.RMaxM);
            DlzGridConfig noEvasionTurnGrid = DlzBaker.ParseGrid(CoarseGridYaml + "\nevasion_reaction_delay_s: 1000.0\n");
            Assert.Equal(1000.0, noEvasionTurnGrid.EvasionReactionDelayS, 12);
            byte[] noEvasionTurnPack = DlzBaker.Bake(assets, "ord.simdef", "air.simdef", noEvasionTurnGrid, parallel: false);
            File.WriteAllBytes(Path.Combine(tempDir, "dlz.simdef"), noEvasionTurnPack);
            DlzRangeBracket noEvasionTurnHeadOn = SimDef.LoadDirectory(tempDir, PackFiles).DlzTables["dlz.simdef"].Evaluate(5000.0, 1.2, 5000.0, 0.8, 0.0);
            Assert.True(noEvasionTurnHeadOn.RNeM >= evasionDelayHeadOn.RNeM,
                $"Expected a longer reaction delay not to decrease R_ne (0.5 s={evasionDelayHeadOn.RNeM:F3} m, 1000 s={noEvasionTurnHeadOn.RNeM:F3} m).");
            Assert.True(noEvasionTurnHeadOn.RNeM <= noEvasionTurnHeadOn.RMaxM);

            // B67: configurable evader induced-drag energy bleed during the R_ne lateral turn.
            // The bleed deceleration is proportional to the square of the achieved lateral load
            // factor and applies only on turning ticks; zero keeps the legacy constant-speed path.
            Assert.Equal(0.0, legacyGrid.EvasionInducedDragBleedMps2PerG2);
            const double g0 = 9.80665;
            // 200 m/s with a 0.01 rad heading change in 0.02 s gives a_lat = 100 m/s^2.
            // At k = 0.25 m/s^2 per g^2 the decel is 0.25*(100/g0)^2 m/s^2 for one tick.
            double expectedBleedDecel = 0.25 * Math.Pow(100.0 / g0, 2);
            double expectedAfterOneTick = 200.0 - (expectedBleedDecel * 0.02);
            Assert.Equal(expectedAfterOneTick,
                DlzBaker.ComputeEvaderNextSpeedMps(200.0, -0.01, 0.02, 0.25), 12);
            // The heading-change sign does not matter, and doubling the lateral acceleration
            // quadruples the deceleration.
            Assert.Equal(expectedAfterOneTick,
                DlzBaker.ComputeEvaderNextSpeedMps(200.0, 0.01, 0.02, 0.25), 12);
            double expectedAfterDoubledTurn = 200.0 - (0.25 * Math.Pow(200.0 / g0, 2) * 0.02);
            Assert.Equal(expectedAfterDoubledTurn,
                DlzBaker.ComputeEvaderNextSpeedMps(200.0, -0.02, 0.02, 0.25), 12);
            // No bleed for zero coefficient, zero heading change (reaction delay, straight flight
            // or completed turn), a nonpositive speed, or a nonpositive timestep.
            Assert.Equal(200.0, DlzBaker.ComputeEvaderNextSpeedMps(200.0, -0.01, 0.02, 0.0));
            Assert.Equal(200.0, DlzBaker.ComputeEvaderNextSpeedMps(200.0, 0.0, 0.02, 0.5));
            Assert.Equal(0.0, DlzBaker.ComputeEvaderNextSpeedMps(0.0, -0.01, 0.02, 0.5));
            Assert.Equal(200.0, DlzBaker.ComputeEvaderNextSpeedMps(200.0, -0.01, 0.0, 0.5));
            // Extreme bleed floors speed at zero instead of reversing it.
            Assert.Equal(0.0, DlzBaker.ComputeEvaderNextSpeedMps(200.0, -0.01, 0.02, 1.0e9));

            DlzGridConfig zeroInducedDragGrid = DlzBaker.ParseGrid(
                CoarseGridYaml + "\nevasion_induced_drag_bleed_mps2_per_g2: 0.0\n");
            Assert.Equal(0.0, zeroInducedDragGrid.EvasionInducedDragBleedMps2PerG2);
            byte[] zeroInducedDragPack = DlzBaker.Bake(assets, "ord.simdef", "air.simdef", zeroInducedDragGrid, parallel: false);
            Assert.True(zeroInducedDragPack.AsSpan().SequenceEqual(legacyPack),
                "A zero induced-drag bleed coefficient should reproduce legacy DLZ pack bytes exactly.");
            File.WriteAllBytes(Path.Combine(tempDir, "dlz.simdef"), zeroInducedDragPack);
            DlzRangeBracket zeroInducedDragHeadOn = SimDef.LoadDirectory(tempDir, PackFiles).DlzTables["dlz.simdef"].Evaluate(5000.0, 1.2, 5000.0, 0.8, 0.0);
            Assert.Equal(legacyHeadOn.RMaxM, zeroInducedDragHeadOn.RMaxM);
            Assert.Equal(legacyHeadOn.RNeM, zeroInducedDragHeadOn.RNeM);
            DlzGridConfig inducedDragGrid = DlzBaker.ParseGrid(
                CoarseGridYaml + "\nevasion_induced_drag_bleed_mps2_per_g2: 0.5\n");
            Assert.Equal(0.5, inducedDragGrid.EvasionInducedDragBleedMps2PerG2, 12);
            byte[] inducedDragPackA = DlzBaker.Bake(assets, "ord.simdef", "air.simdef", inducedDragGrid, parallel: false);
            byte[] inducedDragPackB = DlzBaker.Bake(assets, "ord.simdef", "air.simdef", inducedDragGrid, parallel: false);
            Assert.True(inducedDragPackA.AsSpan().SequenceEqual(inducedDragPackB),
                "Induced-drag bleed DLZ bake should be deterministic for fixed cell seeds.");
            File.WriteAllBytes(Path.Combine(tempDir, "dlz.simdef"), inducedDragPackA);
            DlzRangeBracket inducedDragHeadOn = SimDef.LoadDirectory(tempDir, PackFiles).DlzTables["dlz.simdef"].Evaluate(5000.0, 1.2, 5000.0, 0.8, 0.0);
            Assert.Equal(legacyHeadOn.RMaxM, inducedDragHeadOn.RMaxM);
            Assert.True(inducedDragHeadOn.RNeM < legacyHeadOn.RNeM,
                $"Expected evader induced-drag speed bleed to reduce head-on R_ne (legacy={legacyHeadOn.RNeM:F3} m, bled={inducedDragHeadOn.RNeM:F3} m).");
            Assert.True(inducedDragHeadOn.RNeM >= 0.0 && inducedDragHeadOn.RNeM <= inducedDragHeadOn.RMaxM);
            // A reaction delay covering the whole flyout means no lateral acceleration, so the
            // bleed coefficient stays inactive and reproduces the no-turn (1000 s) envelope exactly.
            DlzGridConfig noTurnBleedGrid = DlzBaker.ParseGrid(
                CoarseGridYaml + "\nevasion_reaction_delay_s: 1000.0\nevasion_induced_drag_bleed_mps2_per_g2: 0.5\n");
            Assert.Equal(1000.0, noTurnBleedGrid.EvasionReactionDelayS);
            Assert.Equal(0.5, noTurnBleedGrid.EvasionInducedDragBleedMps2PerG2);
            byte[] noTurnBleedPack = DlzBaker.Bake(assets, "ord.simdef", "air.simdef", noTurnBleedGrid, parallel: false);
            File.WriteAllBytes(Path.Combine(tempDir, "dlz.simdef"), noTurnBleedPack);
            DlzRangeBracket noTurnBleedHeadOn = SimDef.LoadDirectory(tempDir, PackFiles).DlzTables["dlz.simdef"].Evaluate(5000.0, 1.2, 5000.0, 0.8, 0.0);
            Assert.Equal(noEvasionTurnHeadOn.RMaxM, noTurnBleedHeadOn.RMaxM);
            Assert.Equal(noEvasionTurnHeadOn.RNeM, noTurnBleedHeadOn.RNeM);

            Assert.Throws<InvalidDataException>(() => DlzBaker.ParseGrid(CoarseGridYaml + "\nmax_battery_s: 0.0\n"));
            Assert.Throws<InvalidDataException>(() => DlzBaker.ParseGrid(CoarseGridYaml + "\nmax_battery_s: -1.0\n"));
            Assert.Throws<InvalidDataException>(() => DlzBaker.ParseGrid(CoarseGridYaml + "\nrequire_lethal_kill: maybe\n"));
            Assert.Throws<InvalidDataException>(() => DlzBaker.ParseGrid(CoarseGridYaml + "\ndatalink_latency_s: -0.1\n"));
            Assert.Throws<InvalidDataException>(() => DlzBaker.ParseGrid(CoarseGridYaml + "\nseeker_acquisition_range_m: 0.0\n"));
            Assert.Throws<InvalidDataException>(() => DlzBaker.ParseGrid(CoarseGridYaml + "\nseeker_acquisition_range_m: -500.0\n"));
            Assert.Throws<InvalidDataException>(() => DlzBaker.ParseGrid(CoarseGridYaml + "\nseeker_lock_time_s: -0.1\n"));
            Assert.Throws<InvalidDataException>(() => DlzBaker.ParseGrid(CoarseGridYaml + "\nevasion_reaction_delay_s: -0.5\n"));
            Assert.Throws<InvalidDataException>(() => DlzBaker.ParseGrid(CoarseGridYaml + "\nevasion_reaction_delay_s: Infinity\n"));
            Assert.Throws<InvalidDataException>(() => DlzBaker.ParseGrid(CoarseGridYaml + "\nevasion_induced_drag_bleed_mps2_per_g2: -0.01\n"));
            Assert.Throws<InvalidDataException>(() => DlzBaker.ParseGrid(CoarseGridYaml + "\nevasion_induced_drag_bleed_mps2_per_g2: NaN\n"));
            Assert.Throws<InvalidDataException>(() => DlzBaker.ParseGrid(CoarseGridYaml + "\nevasion_induced_drag_bleed_mps2_per_g2: Infinity\n"));
        }
        finally
        {
            try { Directory.Delete(tempDir, recursive: true); } catch (IOException) { } catch (UnauthorizedAccessException) { }
        }
    }

    [Fact]
    public void DlzRemovedSyntheticErrorKeysAreRejectedAsUnknown()
    {
        (string Key, string Value)[] removedKeys =
        [
            ("datalink_track_noise_m", "0.0"),
            ("seeker_track_noise_m", "0.0"),
            ("datalink_track_bias_m", "[1.0, 0.0, 0.0]"),
            ("datalink_track_bias_rate_mps", "[1.0, 0.0, 0.0]"),
            ("seeker_track_bias_m", "[1.0, 0.0, 0.0]"),
            ("datalink_track_velocity_bias_mps", "[1.0, 0.0, 0.0]"),
            ("seeker_track_velocity_bias_mps", "[1.0, 0.0, 0.0]"),
            ("datalink_track_velocity_bias_decay_per_s", "0.0"),
            ("seeker_track_velocity_bias_decay_per_s", "0.0"),
            ("datalink_track_velocity_bias_oscillation_rad_per_s", "0.0"),
            ("seeker_track_velocity_bias_oscillation_rad_per_s", "0.0"),
            ("datalink_track_velocity_bias_oscillation_phase_rad", "0.0"),
            ("seeker_track_velocity_bias_oscillation_phase_rad", "0.0"),
            ("datalink_track_velocity_scale_error_oscillation_amplitude", "0.0"),
            ("seeker_track_velocity_scale_error_oscillation_amplitude", "0.0"),
            ("datalink_track_velocity_scale_error_oscillation_rad_per_s", "0.0"),
            ("seeker_track_velocity_scale_error_oscillation_rad_per_s", "0.0"),
            ("datalink_track_velocity_noise_mps", "0.0"),
            ("seeker_track_velocity_noise_mps", "0.0"),
            ("datalink_track_velocity_scale_error", "0.0"),
            ("seeker_track_velocity_scale_error", "0.0"),
            ("datalink_track_velocity_scale_error_rate_per_s", "0.0"),
            ("seeker_track_velocity_scale_error_rate_per_s", "0.0"),
            ("datalink_track_velocity_scale_error_quadratic_per_s2", "0.0"),
            ("seeker_track_velocity_scale_error_quadratic_per_s2", "0.0"),
            ("datalink_track_velocity_scale_error_cubic_per_s3", "0.0"),
            ("seeker_track_velocity_scale_error_cubic_per_s3", "0.0"),
            ("datalink_track_velocity_scale_error_quartic_per_s4", "0.0"),
            ("seeker_track_velocity_scale_error_quartic_per_s4", "0.0"),
            ("datalink_track_correlated_bias_sigma_m", "0.0"),
            ("seeker_track_correlated_bias_sigma_m", "0.0"),
            ("datalink_track_velocity_correlated_bias_sigma_mps", "0.0"),
            ("seeker_track_velocity_correlated_bias_sigma_mps", "0.0"),
            ("datalink_track_colored_noise_sigma_m", "0.0"),
            ("datalink_track_colored_noise_tau_s", "1.0"),
            ("seeker_track_colored_noise_sigma_m", "0.0"),
            ("seeker_track_colored_noise_tau_s", "1.0"),
            ("datalink_track_velocity_colored_noise_sigma_mps", "0.0"),
            ("datalink_track_velocity_colored_noise_tau_s", "1.0"),
            ("seeker_track_velocity_colored_noise_sigma_mps", "0.0"),
            ("seeker_track_velocity_colored_noise_tau_s", "1.0")
        ];

        Assert.Equal(41, removedKeys.Length);
        foreach ((string key, string value) in removedKeys)
        {
            InvalidDataException ex = Assert.Throws<InvalidDataException>(
                () => DlzBaker.ParseGrid($"{CoarseGridYaml}\n{key}: {value}\n"));
            Assert.Contains($"Unknown key '{key}' in DLZ grid root.", ex.Message, StringComparison.Ordinal);
        }
    }

    private static SimDefSet BuildSyntheticGuidedAssets(string tempDir, double cxK = 1.0)
    {
        string airYaml = Path.Combine(AppContext.BaseDirectory, "FlightFixtures", "air.yaml");
        string ordYaml = $"""
            role: ordnance
            launch_mass_kg: 85.0
            inertia_kgm2: [0.25, 42.0]
            reference:
              area_m2: 0.0127
              length_m: 2.87
            aero:
              cx_k_lin: {cxK.ToString("R", CultureInfo.InvariantCulture)}
              dist_from_cm_to_stab_m: 0.25
              wdk_lin: [0.1, 0.2, 0.2]
              drag_curve:
                - [0.0, 0.25]
                - [0.8, 0.28]
                - [1.2, 0.65]
                - [3.0, 0.42]
            motor:
              stages:
                - delay_s: 0.0
                  burn_time_s: 3.0
                  propellant_mass_kg: 27.0
                  sea_level_thrust_n: 12000.0
                  vacuum_thrust_n: 13500.0
            guidance:
              midcourse_hz: 25.0
              terminal_hz: 80.0
              pn_gain: 4.0
              apn_gain: 2.0
              cn_alpha_per_rad: 24.0
              cn_max: 10.0
              induced_drag_k: 0.03
              fin_cn_per_rad: 6.0
              fin_arm_m: 1.1
              fin_max_rad: 0.35
              fin_rate_radps: 8.0
              tvc_max_rad: 0.20
              tvc_rate_radps: 8.0
              tvc_arm_m: 1.3
              max_accel_mps2: 400.0
              max_aoa_rad: 0.45
              max_rate_radps: 6.0
              handoff_cone_rad: 1.0471975511965976
              rate_kp: 12.0
              aoa_kp: 5.0
            """;

        File.WriteAllBytes(Path.Combine(tempDir, "air.simdef"), ConfigBaker.Bake(File.ReadAllText(airYaml)));
        File.WriteAllBytes(Path.Combine(tempDir, "ord.simdef"), ConfigBaker.Bake(ordYaml));
        return SimDef.LoadDirectory(tempDir, ["air.simdef", "ord.simdef"]);
    }

    private const string CoarseGridYaml = """
        launch_altitudes_m: [1000.0, 5000.0]
        launch_machs: [0.6, 1.2]
        target_altitudes_m: [1000.0, 5000.0]
        target_machs: [0.5, 0.8]
        target_aspects_rad: [0.0, 1.5707963267948966]
        min_range_m: 500.0
        max_range_m: 15000.0
        search_steps: 10
        max_flight_s: 15.0
        dt: 0.016666666666666666
        evasion_accel_g: 5.0
        warhead:
          arming_delay_s: 0.5
          proximity_radius_m: 12.0
          frag_cone_half_angle_rad: 1.0471975511965976
          frag_mass_kg: 4.5
          lethal_energy_threshold_j: 50000.0
          target_radius_m: 2.0
        """;

    private const string ArmingTestGridYaml = """
        launch_altitudes_m: [1000.0, 5000.0]
        launch_machs: [0.8, 1.2]
        target_altitudes_m: [1000.0, 5000.0]
        target_machs: [0.5, 0.8]
        target_aspects_rad: [0.0, 1.5707963267948966]
        min_range_m: 150.0
        max_range_m: 15000.0
        search_steps: 10
        max_flight_s: 15.0
        dt: 0.016666666666666666
        evasion_accel_g: 5.0
        warhead:
          arming_delay_s: 0.8
          proximity_radius_m: 12.0
          frag_cone_half_angle_rad: 1.0471975511965976
          frag_mass_kg: 4.5
          lethal_energy_threshold_j: 50000.0
          target_radius_m: 2.0
        """;

    [Fact]
    public void DlzHeadOnMonotonicityIsUnsaturatedAndRejectsWideFragBelt()
    {
        string tempDir = Path.Combine(Path.GetTempPath(), $"skydwell-dlz-unsat-{Guid.NewGuid():N}");
        Directory.CreateDirectory(tempDir);
        try
        {
            SimDefSet baseAssets = BuildSyntheticGuidedAssets(tempDir);

            // F2: DlzBaker must reject frag_cone_half_angle_rad > pi/2 and accept pi/2.
            var parseEx = Assert.Throws<InvalidDataException>(() => DlzBaker.ParseGrid(CoarseGridYaml.Replace(
                "frag_cone_half_angle_rad: 1.0471975511965976",
                "frag_cone_half_angle_rad: 1.5709")));
            Assert.IsType<ArgumentOutOfRangeException>(parseEx.InnerException);

            DlzGridConfig boundaryGrid = DlzBaker.ParseGrid(CoarseGridYaml.Replace(
                "frag_cone_half_angle_rad: 1.0471975511965976",
                $"frag_cone_half_angle_rad: {(Math.PI * 0.5).ToString("R", CultureInfo.InvariantCulture)}"));
            Assert.Equal(Math.PI * 0.5, boundaryGrid.Warhead.FragConeHalfAngleRad, 12);

            // F1: Use higher cx_k_lin so the missile is energy-limited well before max_flight_s / max_range_m,
            // and verify that extending max_flight_s from 25 s to 45 s (with max_range_m = 15000 m) leaves R_max and R_ne unchanged.
            SimDefSet highDragAssets = BuildSyntheticGuidedAssets(tempDir, cxK: 8.0);

            string horizon25Yaml = """
                launch_altitudes_m: [1000.0, 5000.0]
                launch_machs: [0.6, 1.2]
                target_altitudes_m: [1000.0, 5000.0]
                target_machs: [0.5, 0.8]
                target_aspects_rad: [0.0, 1.5707963267948966]
                min_range_m: 500.0
                max_range_m: 15000.0
                search_steps: 10
                max_flight_s: 25.0
                dt: 0.016666666666666666
                evasion_accel_g: 5.0
                warhead:
                  arming_delay_s: 0.5
                  proximity_radius_m: 12.0
                  frag_cone_half_angle_rad: 1.0471975511965976
                  frag_mass_kg: 4.5
                  lethal_energy_threshold_j: 50000.0
                  target_radius_m: 2.0
                """;
            string horizon45Yaml = horizon25Yaml
                .Replace("max_flight_s: 25.0", "max_flight_s: 45.0");

            byte[] bytes25 = DlzBaker.Bake(highDragAssets, "ord.simdef", "air.simdef", DlzBaker.ParseGrid(horizon25Yaml), parallel: true);
            byte[] bytes45 = DlzBaker.Bake(highDragAssets, "ord.simdef", "air.simdef", DlzBaker.ParseGrid(horizon45Yaml), parallel: true);

            File.WriteAllBytes(Path.Combine(tempDir, "dlz.simdef"), bytes25);
            DlzTable table25 = SimDef.LoadDirectory(tempDir, PackFiles).DlzTables["dlz.simdef"];
            File.WriteAllBytes(Path.Combine(tempDir, "dlz.simdef"), bytes45);
            DlzTable table45 = SimDef.LoadDirectory(tempDir, PackFiles).DlzTables["dlz.simdef"];

            DlzRangeBracket low25 = table25.Evaluate(1000.0, 0.6, 1000.0, 0.8, 0.0);
            DlzRangeBracket high25 = table25.Evaluate(1000.0, 1.2, 1000.0, 0.8, 0.0);
            DlzRangeBracket low45 = table45.Evaluate(1000.0, 0.6, 1000.0, 0.8, 0.0);
            DlzRangeBracket high45 = table45.Evaluate(1000.0, 1.2, 1000.0, 0.8, 0.0);

            Assert.True(high25.RMaxM < 15000.0 && low25.RMaxM < 15000.0);
            Assert.Equal(low25.RMaxM, low45.RMaxM, 6);
            Assert.Equal(low25.RNeM, low45.RNeM, 6);
            Assert.Equal(high25.RMaxM, high45.RMaxM, 6);
            Assert.Equal(high25.RNeM, high45.RNeM, 6);
            Assert.True(high25.RMaxM > low25.RMaxM,
                $"Expected unsaturated M1.2 > M0.6 head-on R_max (M1.2={high25.RMaxM:F1}, M0.6={low25.RMaxM:F1}).");
            Assert.True(high25.RNeM > low25.RNeM,
                $"Expected unsaturated M1.2 > M0.6 head-on R_ne (M1.2={high25.RNeM:F1}, M0.6={low25.RNeM:F1}).");
        }
        finally
        {
            if (Directory.Exists(tempDir))
            {
                Directory.Delete(tempDir, true);
            }
        }
    }

    [Fact]
    public void DlzStrictParsingAdaptiveNarrowWindowAndReadDlzCellCapWork()
    {
        // F4: Strict ParseGrid rejects unknown keys, float search_steps, aliases, and excessive flyout steps.
        Assert.Throws<InvalidDataException>(() => DlzBaker.ParseGrid(CoarseGridYaml + "\nextra_unknown_key: 1.0\n"));
        Assert.Throws<InvalidDataException>(() => DlzBaker.ParseGrid(CoarseGridYaml.Replace("target_radius_m: 2.0", "target_radius_m: 2.0\n  unknown_warhead_key: 1.0")));
        Assert.Throws<InvalidDataException>(() => DlzBaker.ParseGrid(CoarseGridYaml.Replace("search_steps: 10", "search_steps: 10.5")));
        Assert.Throws<InvalidDataException>(() => DlzBaker.ParseGrid(CoarseGridYaml.Replace("min_range_m: 500.0", "min_range_m: &mr 500.0") + "\n"));
        var excessStepsEx = Assert.Throws<InvalidDataException>(() => DlzBaker.ParseGrid(CoarseGridYaml.Replace("max_flight_s: 15.0", "max_flight_s: 10000.0")));
        Assert.IsType<ArgumentOutOfRangeException>(excessStepsEx.InnerException);

        // F5: SimDef.ReadDlz enforces DlzTable.MaxCells = 500_000 on crafted binary payloads.
        string tempDir = Path.Combine(Path.GetTempPath(), $"skydwell-dlz-cap-{Guid.NewGuid():N}");
        Directory.CreateDirectory(tempDir);
        try
        {
            // Craft a minimal valid SimDef header + section 1 DLZ header whose axis product is 10*10*10*10*6 = 600_000 > 500_000.
            // Even with truncated payload, ReadDlz must reject cellCount > DlzTable.MaxCells before reading cells.
            using (var ms = new MemoryStream())
            using (var bw = new BinaryWriter(ms))
            {
                bw.Write(SimDef.Magic);
                bw.Write((ushort)1);
                bw.Write((ushort)0);
                bw.Write((ushort)SimDefRole.Dlz);
                bw.Write((ushort)1);
                bw.Write(0u);
                bw.Write((ushort)1);
                bw.Write((ushort)1);
                bw.Write((ushort)1);
                bw.Write((ushort)0);
                bw.Write(0u);
                bw.Write(10u);
                bw.Write(10u);
                bw.Write(10u);
                bw.Write(10u);
                bw.Write(60u);
                bw.Flush();
                uint totalLen = checked((uint)ms.Length);
                ms.Position = 16;
                bw.Write(totalLen - SimDef.HeaderSize);
                ms.Position = SimDef.HeaderSize + 8;
                bw.Write(totalLen - SimDef.HeaderSize - SimDef.SectionHeaderSize);
                bw.Flush();
                File.WriteAllBytes(Path.Combine(tempDir, "huge_dlz.simdef"), ms.ToArray());
            }

            var capEx = Assert.Throws<InvalidDataException>(() => SimDef.LoadDirectory(tempDir, ["huge_dlz.simdef"]));
            Assert.Contains("DLZ cell count exceeds maximum", capEx.Message, StringComparison.Ordinal);

            // F3: Adaptive probe finds a narrow firing window inside a wide [0, 100 km] range bound (does not bake 0/0/0).
            SimDefSet highDragAssets = BuildSyntheticGuidedAssets(tempDir, cxK: 8.0);
            string wideGridYaml = """
                launch_altitudes_m: [1000.0, 5000.0]
                launch_machs: [0.6, 1.2]
                target_altitudes_m: [1000.0, 5000.0]
                target_machs: [0.5, 0.8]
                target_aspects_rad: [0.0, 1.5707963267948966]
                min_range_m: 0.0
                max_range_m: 100000.0
                search_steps: 10
                max_flight_s: 25.0
                dt: 0.016666666666666666
                evasion_accel_g: 5.0
                warhead:
                  arming_delay_s: 2.0
                  proximity_radius_m: 12.0
                  frag_cone_half_angle_rad: 1.0471975511965976
                  frag_mass_kg: 4.5
                  lethal_energy_threshold_j: 50000.0
                  target_radius_m: 2.0
                """;
            byte[] wideDlz = DlzBaker.Bake(highDragAssets, "ord.simdef", "air.simdef", DlzBaker.ParseGrid(wideGridYaml), parallel: true);
            File.WriteAllBytes(Path.Combine(tempDir, "dlz.simdef"), wideDlz);
            DlzTable wideTable = SimDef.LoadDirectory(tempDir, PackFiles).DlzTables["dlz.simdef"];
            DlzRangeBracket narrowCell = wideTable.Evaluate(1000.0, 0.6, 1000.0, 0.8, 0.0);
            Assert.True(narrowCell.RMaxM > narrowCell.RMinM && narrowCell.RMaxM < 10_000.0,
                $"Expected narrow window inside 0..100 km to be bracketed, got ({narrowCell.RMinM:F1}, {narrowCell.RNeM:F1}, {narrowCell.RMaxM:F1}).");
        }
        finally
        {
            if (Directory.Exists(tempDir))
            {
                Directory.Delete(tempDir, true);
            }
        }
    }

    [Fact]
    public void DlzBakerUsesTighterOfGridAndAssetBatteryAndMatchesCoreStepTolerance()
    {
        string tempDir = Path.Combine(Path.GetTempPath(), $"skydwell-dlz-asset-batt-{Guid.NewGuid():N}");
        Directory.CreateDirectory(tempDir);
        try
        {
            // Case 1: Asset max_battery_s alone (grid max_battery_s unset / Infinity) restricts DLZ.
            SimDefSet shortAsset = BuildSyntheticGuidedAssetsWithBattery(tempDir, "0.15");
            DlzGridConfig openGrid = DlzBaker.ParseGrid(CoarseGridYaml);
            byte[] assetShortPack = DlzBaker.Bake(shortAsset, "ord.simdef", "air.simdef", openGrid, parallel: false);
            File.WriteAllBytes(Path.Combine(tempDir, "dlz.simdef"), assetShortPack);
            foreach (DlzRangeBracket cell in SimDef.LoadDirectory(tempDir, PackFiles).DlzTables["dlz.simdef"].Cells)
            {
                Assert.Equal(0.0, cell.RMaxM);
            }

            // Case 2: Tighter-of precedence:
            // 2a: Grid gives 10.0 s, asset gives 0.15 s -> effective 0.15 s zeroes envelope.
            DlzGridConfig looseGrid = DlzBaker.ParseGrid(CoarseGridYaml + "\nmax_battery_s: 10.0\n");
            byte[] tighterAssetPack = DlzBaker.Bake(shortAsset, "ord.simdef", "air.simdef", looseGrid, parallel: false);
            Assert.Equal(assetShortPack, tighterAssetPack);

            // 2b: Asset gives 10.0 s, grid gives 0.15 s -> effective 0.15 s zeroes envelope;
            // whereas grid 10.0 s + asset 10.0 s retains positive envelope.
            SimDefSet longAsset = BuildSyntheticGuidedAssetsWithBattery(tempDir, "10.0");
            byte[] bothLoosePack = DlzBaker.Bake(longAsset, "ord.simdef", "air.simdef", looseGrid, parallel: false);
            File.WriteAllBytes(Path.Combine(tempDir, "dlz.simdef"), bothLoosePack);
            Assert.True(SimDef.LoadDirectory(tempDir, PackFiles).DlzTables["dlz.simdef"]
                .Evaluate(5000.0, 1.2, 5000.0, 0.8, 0.0).RMaxM > 2000.0);

            DlzGridConfig tightGrid = DlzBaker.ParseGrid(CoarseGridYaml + "\nmax_battery_s: 0.15\n");
            byte[] tighterGridPack = DlzBaker.Bake(longAsset, "ord.simdef", "air.simdef", tightGrid, parallel: false);
            File.WriteAllBytes(Path.Combine(tempDir, "dlz.simdef"), tighterGridPack);
            foreach (DlzRangeBracket cell in SimDef.LoadDirectory(tempDir, PackFiles).DlzTables["dlz.simdef"].Cells)
            {
                Assert.Equal(0.0, cell.RMaxM);
            }

            // Case 3: Shared tolerance alignment between OrdnanceDefinition.HasBatteryBudgetForStep
            // and DlzBaker's Math.Floor((effectiveBatteryS + tol) / dt) step budget.
            const double dt = 0.05;
            double nominalFiveSteps = 5.0 * dt;
            double tol = OrdnanceDefinition.BatteryStepToleranceS(nominalFiveSteps, dt);
            double justInsideTolerance = nominalFiveSteps - (0.5 * tol);
            double justOutsideTolerance = nominalFiveSteps - (2.0 * tol);

            var ordInside = new OrdnanceDefinition(
                85.0, 0.25, 42.0, 0.0127, 2.87, 1.0, 0.25, new Vec3d(0.1, 0.2, 0.2),
                [new(0.0, 0.25), new(3.0, 0.42)],
                [new(0.0, 3.0, 27.0, 12000.0, 13500.0)],
                maxBatteryS: justInsideTolerance);
            Assert.True(ordInside.HasBatteryBudgetForStep(4.0 * dt, dt));
            Assert.Equal(5, (int)Math.Floor((justInsideTolerance + tol) / dt));

            var ordOutside = new OrdnanceDefinition(
                85.0, 0.25, 42.0, 0.0127, 2.87, 1.0, 0.25, new Vec3d(0.1, 0.2, 0.2),
                [new(0.0, 0.25), new(3.0, 0.42)],
                [new(0.0, 3.0, 27.0, 12000.0, 13500.0)],
                maxBatteryS: justOutsideTolerance);
            Assert.False(ordOutside.HasBatteryBudgetForStep(4.0 * dt, dt));
            Assert.Equal(4, (int)Math.Floor((justOutsideTolerance + OrdnanceDefinition.BatteryStepToleranceS(justOutsideTolerance, dt)) / dt));
        }
        finally
        {
            if (Directory.Exists(tempDir))
            {
                Directory.Delete(tempDir, true);
            }
        }
    }

    private static SimDefSet BuildSyntheticGuidedAssetsWithBattery(string tempDir, string maxBatteryLiteral)
    {
        string airYaml = Path.Combine(AppContext.BaseDirectory, "FlightFixtures", "air.yaml");
        string ordYaml = $"""
            role: ordnance
            launch_mass_kg: 85.0
            inertia_kgm2: [0.25, 42.0]
            reference:
              area_m2: 0.0127
              length_m: 2.87
            max_battery_s: {maxBatteryLiteral}
            aero:
              cx_k_lin: 1.0
              dist_from_cm_to_stab_m: 0.25
              wdk_lin: [0.1, 0.2, 0.2]
              drag_curve:
                - [0.0, 0.25]
                - [0.8, 0.28]
                - [1.2, 0.65]
                - [3.0, 0.42]
            motor:
              stages:
                - delay_s: 0.0
                  burn_time_s: 3.0
                  propellant_mass_kg: 27.0
                  sea_level_thrust_n: 12000.0
                  vacuum_thrust_n: 13500.0
            guidance:
              midcourse_hz: 25.0
              terminal_hz: 80.0
              pn_gain: 4.0
              apn_gain: 2.0
              cn_alpha_per_rad: 24.0
              cn_max: 10.0
              induced_drag_k: 0.03
              fin_cn_per_rad: 6.0
              fin_arm_m: 1.1
              fin_max_rad: 0.35
              fin_rate_radps: 8.0
              tvc_max_rad: 0.20
              tvc_rate_radps: 8.0
              tvc_arm_m: 1.3
              max_accel_mps2: 400.0
              max_aoa_rad: 0.45
              max_rate_radps: 6.0
              handoff_cone_rad: 1.0471975511965976
              rate_kp: 12.0
              aoa_kp: 5.0
            """;

        File.WriteAllBytes(Path.Combine(tempDir, "air.simdef"), ConfigBaker.Bake(File.ReadAllText(airYaml)));
        File.WriteAllBytes(Path.Combine(tempDir, "ord.simdef"), ConfigBaker.Bake(ordYaml));
        return SimDef.LoadDirectory(tempDir, ["air.simdef", "ord.simdef"]);
    }
}
