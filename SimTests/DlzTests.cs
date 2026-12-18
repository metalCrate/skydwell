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

            // Datalink track noise: zero sigma is an exact no-op that does not advance the RNG;
            // nonzero sigma adds deterministic, reproducible bounded zero-mean per-axis position noise.
            Assert.Equal(0.0, legacyGrid.DatalinkTrackNoiseM);
            var noiseRngZero = Xoroshiro128Plus.FromSeed(777UL);
            var noiseRngReference = Xoroshiro128Plus.FromSeed(777UL);
            var cleanCue = new Vec3d(1000.0, 2000.0, 5000.0);
            Vec3d zeroNoiseCue = cleanCue;
            TerminalLethality.ApplyDatalinkTrackNoise(ref zeroNoiseCue, 0.0, ref noiseRngZero);
            Assert.Equal(cleanCue, zeroNoiseCue);
            Assert.Equal(noiseRngReference.NextUInt64(), noiseRngZero.NextUInt64());
            var noiseRngA = Xoroshiro128Plus.FromSeed(777UL);
            var noiseRngB = Xoroshiro128Plus.FromSeed(777UL);
            Vec3d noisyCueA = cleanCue;
            Vec3d noisyCueB = cleanCue;
            TerminalLethality.ApplyDatalinkTrackNoise(ref noisyCueA, 50.0, ref noiseRngA);
            TerminalLethality.ApplyDatalinkTrackNoise(ref noisyCueB, 50.0, ref noiseRngB);
            Assert.Equal(noisyCueA, noisyCueB);
            Assert.NotEqual(cleanCue, noisyCueA);
            double noiseBoundM = Math.Sqrt(3.0) * 50.0 + 1e-9;
            Assert.True(Math.Abs(noisyCueA.X - cleanCue.X) <= noiseBoundM);
            Assert.True(Math.Abs(noisyCueA.Y - cleanCue.Y) <= noiseBoundM);
            Assert.True(Math.Abs(noisyCueA.Z - cleanCue.Z) <= noiseBoundM);

            DlzGridConfig noiseGrid = DlzBaker.ParseGrid(CoarseGridYaml + "\ndatalink_track_noise_m: 50.0\n");
            Assert.Equal(50.0, noiseGrid.DatalinkTrackNoiseM, 12);
            byte[] noisePackA = DlzBaker.Bake(assets, "ord.simdef", "air.simdef", noiseGrid, parallel: false);
            byte[] noisePackB = DlzBaker.Bake(assets, "ord.simdef", "air.simdef", noiseGrid, parallel: false);
            Assert.True(noisePackA.AsSpan().SequenceEqual(noisePackB), "Noisy DLZ bake should be deterministic for fixed cell seeds.");
            File.WriteAllBytes(Path.Combine(tempDir, "dlz.simdef"), noisePackA);
            DlzRangeBracket noiseHeadOn = SimDef.LoadDirectory(tempDir, PackFiles).DlzTables["dlz.simdef"].Evaluate(5000.0, 1.2, 5000.0, 0.8, 0.0);
            Assert.True(noiseHeadOn.RMaxM != legacyHeadOn.RMaxM || noiseHeadOn.RNeM != legacyHeadOn.RNeM,
                "Expected datalink track noise to change the DLZ envelope versus the noiseless cue.");

            // Seeker track noise applies only on active-seeker ticks. Without a finite acquisition
            // gate the seeker never activates, so nonzero seeker noise must leave legacy unchanged;
            // with a 1500 m gate it perturbs the terminal track and changes the envelope.
            Assert.Equal(0.0, legacyGrid.SeekerTrackNoiseM);
            DlzGridConfig seekerNoiseWithoutGateGrid = DlzBaker.ParseGrid(CoarseGridYaml + "\nseeker_track_noise_m: 50.0\n");
            Assert.Equal(50.0, seekerNoiseWithoutGateGrid.SeekerTrackNoiseM, 12);
            byte[] seekerNoiseWithoutGatePack = DlzBaker.Bake(assets, "ord.simdef", "air.simdef", seekerNoiseWithoutGateGrid, parallel: false);
            File.WriteAllBytes(Path.Combine(tempDir, "dlz.simdef"), seekerNoiseWithoutGatePack);
            DlzRangeBracket seekerNoiseWithoutGateHeadOn = SimDef.LoadDirectory(tempDir, PackFiles).DlzTables["dlz.simdef"].Evaluate(5000.0, 1.2, 5000.0, 0.8, 0.0);
            Assert.Equal(legacyHeadOn.RMaxM, seekerNoiseWithoutGateHeadOn.RMaxM);
            Assert.Equal(legacyHeadOn.RNeM, seekerNoiseWithoutGateHeadOn.RNeM);
            DlzGridConfig seekerNoiseGrid = DlzBaker.ParseGrid(
                CoarseGridYaml + "\nseeker_acquisition_range_m: 1500.0\nseeker_track_noise_m: 50.0\n");
            Assert.Equal(50.0, seekerNoiseGrid.SeekerTrackNoiseM, 12);
            byte[] seekerNoisePack = DlzBaker.Bake(assets, "ord.simdef", "air.simdef", seekerNoiseGrid, parallel: false);
            File.WriteAllBytes(Path.Combine(tempDir, "dlz.simdef"), seekerNoisePack);
            DlzRangeBracket seekerNoiseHeadOn = SimDef.LoadDirectory(tempDir, PackFiles).DlzTables["dlz.simdef"].Evaluate(5000.0, 1.2, 5000.0, 0.8, 0.0);
            Assert.True(seekerNoiseHeadOn.RMaxM != legacyHeadOn.RMaxM || seekerNoiseHeadOn.RNeM != legacyHeadOn.RNeM,
                "Expected active-seeker track noise inside a finite acquisition gate to change the DLZ envelope.");

            // Datalink cue bias: constant world-frame position offset on non-seeker cue ticks, no RNG.
            Assert.Equal(default, legacyGrid.DatalinkTrackBiasM);
            var biasCue = new Vec3d(1000.0, 2000.0, 5000.0);
            Vec3d biasedCue = biasCue;
            TerminalLethality.ApplyDatalinkTrackBias(ref biasedCue, new Vec3d(80.0, -15.0, 4.0));
            Assert.Equal(new Vec3d(1080.0, 1985.0, 5004.0), biasedCue);
            Vec3d unbiasedCue = biasCue;
            TerminalLethality.ApplyDatalinkTrackBias(ref unbiasedCue, default);
            Assert.Equal(biasCue, unbiasedCue);

            DlzGridConfig zeroBiasGrid = DlzBaker.ParseGrid(CoarseGridYaml + "\ndatalink_track_bias_m: [0.0, 0.0, 0.0]\n");
            Assert.Equal(default, zeroBiasGrid.DatalinkTrackBiasM);
            byte[] zeroBiasPack = DlzBaker.Bake(assets, "ord.simdef", "air.simdef", zeroBiasGrid, parallel: false);
            File.WriteAllBytes(Path.Combine(tempDir, "dlz.simdef"), zeroBiasPack);
            DlzRangeBracket zeroBiasHeadOn = SimDef.LoadDirectory(tempDir, PackFiles).DlzTables["dlz.simdef"].Evaluate(5000.0, 1.2, 5000.0, 0.8, 0.0);
            Assert.Equal(legacyHeadOn.RMaxM, zeroBiasHeadOn.RMaxM);
            Assert.Equal(legacyHeadOn.RNeM, zeroBiasHeadOn.RNeM);

            DlzGridConfig biasGrid = DlzBaker.ParseGrid(CoarseGridYaml + "\ndatalink_track_bias_m: [80.0, -15.0, 4.0]\n");
            Assert.Equal(new Vec3d(80.0, -15.0, 4.0), biasGrid.DatalinkTrackBiasM);
            byte[] biasPack = DlzBaker.Bake(assets, "ord.simdef", "air.simdef", biasGrid, parallel: false);
            File.WriteAllBytes(Path.Combine(tempDir, "dlz.simdef"), biasPack);
            DlzRangeBracket biasHeadOn = SimDef.LoadDirectory(tempDir, PackFiles).DlzTables["dlz.simdef"].Evaluate(5000.0, 1.2, 5000.0, 0.8, 0.0);
            Assert.True(biasHeadOn.RMaxM != legacyHeadOn.RMaxM || biasHeadOn.RNeM != legacyHeadOn.RNeM,
                "Expected constant datalink cue bias to change the DLZ envelope versus the unbiased cue.");

            // Datalink cue bias drift: constant world-frame rate times elapsed flight time, no RNG.
            Assert.Equal(default, legacyGrid.DatalinkTrackBiasRateMps);
            Vec3d driftCue = biasCue;
            TerminalLethality.ApplyDatalinkTrackBiasDrift(ref driftCue, new Vec3d(20.0, -10.0, 2.0), 2.5);
            Assert.Equal(new Vec3d(1050.0, 1975.0, 5005.0), driftCue);
            Vec3d zeroDriftCue = biasCue;
            TerminalLethality.ApplyDatalinkTrackBiasDrift(ref zeroDriftCue, default, 2.5);
            Assert.Equal(biasCue, zeroDriftCue);
            Vec3d timeZeroCue = biasCue;
            TerminalLethality.ApplyDatalinkTrackBiasDrift(ref timeZeroCue, new Vec3d(20.0, -10.0, 2.0), 0.0);
            Assert.Equal(biasCue, timeZeroCue);

            DlzGridConfig zeroDriftGrid = DlzBaker.ParseGrid(CoarseGridYaml + "\ndatalink_track_bias_rate_mps: [0.0, 0.0, 0.0]\n");
            Assert.Equal(default, zeroDriftGrid.DatalinkTrackBiasRateMps);
            byte[] zeroDriftPack = DlzBaker.Bake(assets, "ord.simdef", "air.simdef", zeroDriftGrid, parallel: false);
            File.WriteAllBytes(Path.Combine(tempDir, "dlz.simdef"), zeroDriftPack);
            DlzRangeBracket zeroDriftHeadOn = SimDef.LoadDirectory(tempDir, PackFiles).DlzTables["dlz.simdef"].Evaluate(5000.0, 1.2, 5000.0, 0.8, 0.0);
            Assert.Equal(legacyHeadOn.RMaxM, zeroDriftHeadOn.RMaxM);
            Assert.Equal(legacyHeadOn.RNeM, zeroDriftHeadOn.RNeM);

            DlzGridConfig driftGrid = DlzBaker.ParseGrid(CoarseGridYaml + "\ndatalink_track_bias_rate_mps: [20.0, -5.0, 2.0]\n");
            Assert.Equal(new Vec3d(20.0, -5.0, 2.0), driftGrid.DatalinkTrackBiasRateMps);
            byte[] driftPack = DlzBaker.Bake(assets, "ord.simdef", "air.simdef", driftGrid, parallel: false);
            File.WriteAllBytes(Path.Combine(tempDir, "dlz.simdef"), driftPack);
            DlzRangeBracket driftHeadOn = SimDef.LoadDirectory(tempDir, PackFiles).DlzTables["dlz.simdef"].Evaluate(5000.0, 1.2, 5000.0, 0.8, 0.0);
            Assert.True(driftHeadOn.RMaxM != legacyHeadOn.RMaxM || driftHeadOn.RNeM != legacyHeadOn.RNeM,
                "Expected linearly drifting datalink cue bias to change the DLZ envelope versus the undrifted cue.");

            // Active-seeker track bias: constant world-frame offset on seeker-locked ticks only;
            // without a finite acquisition gate the seeker never activates so legacy is unchanged.
            Assert.Equal(default, legacyGrid.SeekerTrackBiasM);
            Vec3d seekerBiasCue = biasCue;
            TerminalLethality.ApplySeekerTrackBias(ref seekerBiasCue, new Vec3d(60.0, -20.0, 5.0));
            Assert.Equal(new Vec3d(1060.0, 1980.0, 5005.0), seekerBiasCue);
            Vec3d unbiasedSeekerCue = biasCue;
            TerminalLethality.ApplySeekerTrackBias(ref unbiasedSeekerCue, default);
            Assert.Equal(biasCue, unbiasedSeekerCue);
            DlzGridConfig seekerBiasWithoutGateGrid = DlzBaker.ParseGrid(CoarseGridYaml + "\nseeker_track_bias_m: [60.0, -20.0, 5.0]\n");
            Assert.Equal(new Vec3d(60.0, -20.0, 5.0), seekerBiasWithoutGateGrid.SeekerTrackBiasM);
            byte[] seekerBiasWithoutGatePack = DlzBaker.Bake(assets, "ord.simdef", "air.simdef", seekerBiasWithoutGateGrid, parallel: false);
            File.WriteAllBytes(Path.Combine(tempDir, "dlz.simdef"), seekerBiasWithoutGatePack);
            DlzRangeBracket seekerBiasWithoutGateHeadOn = SimDef.LoadDirectory(tempDir, PackFiles).DlzTables["dlz.simdef"].Evaluate(5000.0, 1.2, 5000.0, 0.8, 0.0);
            Assert.Equal(legacyHeadOn.RMaxM, seekerBiasWithoutGateHeadOn.RMaxM);
            Assert.Equal(legacyHeadOn.RNeM, seekerBiasWithoutGateHeadOn.RNeM);
            DlzGridConfig seekerBiasGrid = DlzBaker.ParseGrid(
                CoarseGridYaml + "\nseeker_acquisition_range_m: 1500.0\nseeker_track_bias_m: [60.0, -20.0, 5.0]\n");
            Assert.Equal(new Vec3d(60.0, -20.0, 5.0), seekerBiasGrid.SeekerTrackBiasM);
            byte[] seekerBiasPack = DlzBaker.Bake(assets, "ord.simdef", "air.simdef", seekerBiasGrid, parallel: false);
            File.WriteAllBytes(Path.Combine(tempDir, "dlz.simdef"), seekerBiasPack);
            DlzRangeBracket seekerBiasHeadOn = SimDef.LoadDirectory(tempDir, PackFiles).DlzTables["dlz.simdef"].Evaluate(5000.0, 1.2, 5000.0, 0.8, 0.0);
            Assert.True(seekerBiasHeadOn.RMaxM != legacyHeadOn.RMaxM || seekerBiasHeadOn.RNeM != legacyHeadOn.RNeM,
                "Expected active-seeker track bias inside a finite acquisition gate to change the DLZ envelope.");

            // Datalink cue velocity bias: constant world-frame offset on non-seeker cue velocity only, no RNG.
            Assert.Equal(default, legacyGrid.DatalinkTrackVelocityBiasMps);
            var cleanVel = new Vec3d(210.0, 0.0, 0.0);
            Vec3d biasedVel = cleanVel;
            TerminalLethality.ApplyDatalinkTrackVelocityBias(ref biasedVel, new Vec3d(30.0, -10.0, 5.0));
            Assert.Equal(new Vec3d(240.0, -10.0, 5.0), biasedVel);
            Vec3d unbiasedVel = cleanVel;
            TerminalLethality.ApplyDatalinkTrackVelocityBias(ref unbiasedVel, default);
            Assert.Equal(cleanVel, unbiasedVel);

            DlzGridConfig zeroVelBiasGrid = DlzBaker.ParseGrid(CoarseGridYaml + "\ndatalink_track_velocity_bias_mps: [0.0, 0.0, 0.0]\n");
            Assert.Equal(default, zeroVelBiasGrid.DatalinkTrackVelocityBiasMps);
            byte[] zeroVelBiasPack = DlzBaker.Bake(assets, "ord.simdef", "air.simdef", zeroVelBiasGrid, parallel: false);
            File.WriteAllBytes(Path.Combine(tempDir, "dlz.simdef"), zeroVelBiasPack);
            DlzRangeBracket zeroVelBiasHeadOn = SimDef.LoadDirectory(tempDir, PackFiles).DlzTables["dlz.simdef"].Evaluate(5000.0, 1.2, 5000.0, 0.8, 0.0);
            Assert.Equal(legacyHeadOn.RMaxM, zeroVelBiasHeadOn.RMaxM);
            Assert.Equal(legacyHeadOn.RNeM, zeroVelBiasHeadOn.RNeM);

            DlzGridConfig velBiasGrid = DlzBaker.ParseGrid(CoarseGridYaml + "\ndatalink_track_velocity_bias_mps: [30.0, -10.0, 5.0]\n");
            Assert.Equal(new Vec3d(30.0, -10.0, 5.0), velBiasGrid.DatalinkTrackVelocityBiasMps);
            byte[] velBiasPack = DlzBaker.Bake(assets, "ord.simdef", "air.simdef", velBiasGrid, parallel: false);
            File.WriteAllBytes(Path.Combine(tempDir, "dlz.simdef"), velBiasPack);
            DlzRangeBracket velBiasHeadOn = SimDef.LoadDirectory(tempDir, PackFiles).DlzTables["dlz.simdef"].Evaluate(5000.0, 1.2, 5000.0, 0.8, 0.0);
            Assert.True(velBiasHeadOn.RMaxM != legacyHeadOn.RMaxM || velBiasHeadOn.RNeM != legacyHeadOn.RNeM,
                "Expected constant datalink cue velocity bias to change the DLZ envelope versus the unbiased cue velocity.");

            // Active-seeker track velocity bias: constant world-frame offset on seeker-locked ticks
            // only; without a finite acquisition gate the seeker never activates so legacy is unchanged.
            Assert.Equal(default, legacyGrid.SeekerTrackVelocityBiasMps);
            var cleanSeekerVel = new Vec3d(30.0, 40.0, 0.0);
            Vec3d biasedSeekerVel = cleanSeekerVel;
            TerminalLethality.ApplySeekerTrackVelocityBias(ref biasedSeekerVel, new Vec3d(20.0, -8.0, 2.0));
            Assert.Equal(new Vec3d(50.0, 32.0, 2.0), biasedSeekerVel);
            Vec3d unbiasedSeekerVel = cleanSeekerVel;
            TerminalLethality.ApplySeekerTrackVelocityBias(ref unbiasedSeekerVel, default);
            Assert.Equal(cleanSeekerVel, unbiasedSeekerVel);
            DlzGridConfig seekerVelBiasWithoutGateGrid = DlzBaker.ParseGrid(CoarseGridYaml + "\nseeker_track_velocity_bias_mps: [20.0, -8.0, 2.0]\n");
            Assert.Equal(new Vec3d(20.0, -8.0, 2.0), seekerVelBiasWithoutGateGrid.SeekerTrackVelocityBiasMps);
            byte[] seekerVelBiasWithoutGatePack = DlzBaker.Bake(assets, "ord.simdef", "air.simdef", seekerVelBiasWithoutGateGrid, parallel: false);
            File.WriteAllBytes(Path.Combine(tempDir, "dlz.simdef"), seekerVelBiasWithoutGatePack);
            DlzRangeBracket seekerVelBiasWithoutGateHeadOn = SimDef.LoadDirectory(tempDir, PackFiles).DlzTables["dlz.simdef"].Evaluate(5000.0, 1.2, 5000.0, 0.8, 0.0);
            Assert.Equal(legacyHeadOn.RMaxM, seekerVelBiasWithoutGateHeadOn.RMaxM);
            Assert.Equal(legacyHeadOn.RNeM, seekerVelBiasWithoutGateHeadOn.RNeM);
            DlzGridConfig seekerVelBiasGrid = DlzBaker.ParseGrid(
                CoarseGridYaml + "\nseeker_acquisition_range_m: 1500.0\nseeker_track_velocity_bias_mps: [20.0, -8.0, 2.0]\n");
            Assert.Equal(new Vec3d(20.0, -8.0, 2.0), seekerVelBiasGrid.SeekerTrackVelocityBiasMps);
            byte[] seekerVelBiasPack = DlzBaker.Bake(assets, "ord.simdef", "air.simdef", seekerVelBiasGrid, parallel: false);
            File.WriteAllBytes(Path.Combine(tempDir, "dlz.simdef"), seekerVelBiasPack);
            DlzRangeBracket seekerVelBiasHeadOn = SimDef.LoadDirectory(tempDir, PackFiles).DlzTables["dlz.simdef"].Evaluate(5000.0, 1.2, 5000.0, 0.8, 0.0);
            Assert.True(seekerVelBiasHeadOn.RMaxM != legacyHeadOn.RMaxM || seekerVelBiasHeadOn.RNeM != legacyHeadOn.RNeM,
                "Expected active-seeker track velocity bias inside a finite acquisition gate to change the DLZ envelope.");

            // Datalink cue velocity noise: zero sigma is an exact no-op that does not advance the RNG;
            // positive sigma adds deterministic bounded per-axis white noise to cue velocity only.
            Assert.Equal(0.0, legacyGrid.DatalinkTrackVelocityNoiseMps);
            var velNoiseRngZero = Xoroshiro128Plus.FromSeed(888UL);
            var velNoiseRngReference = Xoroshiro128Plus.FromSeed(888UL);
            var cleanCueVel = new Vec3d(210.0, 40.0, 0.0);
            Vec3d zeroNoiseCueVel = cleanCueVel;
            TerminalLethality.ApplyDatalinkTrackVelocityNoise(ref zeroNoiseCueVel, 0.0, ref velNoiseRngZero);
            Assert.Equal(cleanCueVel, zeroNoiseCueVel);
            Assert.Equal(velNoiseRngReference.NextUInt64(), velNoiseRngZero.NextUInt64());
            var velNoiseRngA = Xoroshiro128Plus.FromSeed(888UL);
            var velNoiseRngB = Xoroshiro128Plus.FromSeed(888UL);
            var velNoiseRngThree = Xoroshiro128Plus.FromSeed(888UL);
            Vec3d noisyCueVelA = cleanCueVel;
            Vec3d noisyCueVelB = cleanCueVel;
            TerminalLethality.ApplyDatalinkTrackVelocityNoise(ref noisyCueVelA, 25.0, ref velNoiseRngA);
            TerminalLethality.ApplyDatalinkTrackVelocityNoise(ref noisyCueVelB, 25.0, ref velNoiseRngB);
            Assert.Equal(noisyCueVelA, noisyCueVelB);
            Assert.NotEqual(cleanCueVel, noisyCueVelA);
            double velNoiseBoundMps = Math.Sqrt(3.0) * 25.0 + 1e-9;
            Assert.True(Math.Abs(noisyCueVelA.X - cleanCueVel.X) <= velNoiseBoundMps);
            Assert.True(Math.Abs(noisyCueVelA.Y - cleanCueVel.Y) <= velNoiseBoundMps);
            Assert.True(Math.Abs(noisyCueVelA.Z - cleanCueVel.Z) <= velNoiseBoundMps);
            velNoiseRngThree.NextUInt64();
            velNoiseRngThree.NextUInt64();
            velNoiseRngThree.NextUInt64();
            Assert.Equal(velNoiseRngThree.NextUInt64(), velNoiseRngA.NextUInt64());

            DlzGridConfig zeroVelNoiseGrid = DlzBaker.ParseGrid(CoarseGridYaml + "\ndatalink_track_velocity_noise_mps: 0.0\n");
            Assert.Equal(0.0, zeroVelNoiseGrid.DatalinkTrackVelocityNoiseMps);
            byte[] zeroVelNoisePack = DlzBaker.Bake(assets, "ord.simdef", "air.simdef", zeroVelNoiseGrid, parallel: false);
            File.WriteAllBytes(Path.Combine(tempDir, "dlz.simdef"), zeroVelNoisePack);
            DlzRangeBracket zeroVelNoiseHeadOn = SimDef.LoadDirectory(tempDir, PackFiles).DlzTables["dlz.simdef"].Evaluate(5000.0, 1.2, 5000.0, 0.8, 0.0);
            Assert.Equal(legacyHeadOn.RMaxM, zeroVelNoiseHeadOn.RMaxM);
            Assert.Equal(legacyHeadOn.RNeM, zeroVelNoiseHeadOn.RNeM);
            DlzGridConfig velNoiseGrid = DlzBaker.ParseGrid(CoarseGridYaml + "\ndatalink_track_velocity_noise_mps: 25.0\n");
            Assert.Equal(25.0, velNoiseGrid.DatalinkTrackVelocityNoiseMps, 12);
            byte[] velNoisePackA = DlzBaker.Bake(assets, "ord.simdef", "air.simdef", velNoiseGrid, parallel: false);
            byte[] velNoisePackB = DlzBaker.Bake(assets, "ord.simdef", "air.simdef", velNoiseGrid, parallel: false);
            Assert.True(velNoisePackA.AsSpan().SequenceEqual(velNoisePackB), "Velocity-noisy DLZ bake should be deterministic for fixed cell seeds.");
            File.WriteAllBytes(Path.Combine(tempDir, "dlz.simdef"), velNoisePackA);
            DlzRangeBracket velNoiseHeadOn = SimDef.LoadDirectory(tempDir, PackFiles).DlzTables["dlz.simdef"].Evaluate(5000.0, 1.2, 5000.0, 0.8, 0.0);
            Assert.True(velNoiseHeadOn.RMaxM != legacyHeadOn.RMaxM || velNoiseHeadOn.RNeM != legacyHeadOn.RNeM,
                "Expected datalink cue velocity noise to change the DLZ envelope versus the noiseless cue velocity.");

            // Active-seeker track velocity noise: zero sigma is an exact no-op that does not advance the RNG;
            // positive sigma adds bounded white noise to active-seeker velocity only, and without a finite
            // acquisition gate the seeker never activates so legacy is unchanged.
            Assert.Equal(0.0, legacyGrid.SeekerTrackVelocityNoiseMps);
            var seekerVelNoiseRngZero = Xoroshiro128Plus.FromSeed(999UL);
            var seekerVelNoiseRngReference = Xoroshiro128Plus.FromSeed(999UL);
            var cleanSeekerNoiseVel = new Vec3d(30.0, 40.0, 0.0);
            Vec3d zeroNoiseSeekerVel = cleanSeekerNoiseVel;
            TerminalLethality.ApplySeekerTrackVelocityNoise(ref zeroNoiseSeekerVel, 0.0, ref seekerVelNoiseRngZero);
            Assert.Equal(cleanSeekerNoiseVel, zeroNoiseSeekerVel);
            Assert.Equal(seekerVelNoiseRngReference.NextUInt64(), seekerVelNoiseRngZero.NextUInt64());
            var seekerVelNoiseRngA = Xoroshiro128Plus.FromSeed(999UL);
            var seekerVelNoiseRngB = Xoroshiro128Plus.FromSeed(999UL);
            var seekerVelNoiseRngThree = Xoroshiro128Plus.FromSeed(999UL);
            Vec3d noisySeekerVelA = cleanSeekerNoiseVel;
            Vec3d noisySeekerVelB = cleanSeekerNoiseVel;
            TerminalLethality.ApplySeekerTrackVelocityNoise(ref noisySeekerVelA, 25.0, ref seekerVelNoiseRngA);
            TerminalLethality.ApplySeekerTrackVelocityNoise(ref noisySeekerVelB, 25.0, ref seekerVelNoiseRngB);
            Assert.Equal(noisySeekerVelA, noisySeekerVelB);
            Assert.NotEqual(cleanSeekerNoiseVel, noisySeekerVelA);
            double seekerVelNoiseBoundMps = Math.Sqrt(3.0) * 25.0 + 1e-9;
            Assert.True(Math.Abs(noisySeekerVelA.X - cleanSeekerNoiseVel.X) <= seekerVelNoiseBoundMps);
            Assert.True(Math.Abs(noisySeekerVelA.Y - cleanSeekerNoiseVel.Y) <= seekerVelNoiseBoundMps);
            Assert.True(Math.Abs(noisySeekerVelA.Z - cleanSeekerNoiseVel.Z) <= seekerVelNoiseBoundMps);
            seekerVelNoiseRngThree.NextUInt64();
            seekerVelNoiseRngThree.NextUInt64();
            seekerVelNoiseRngThree.NextUInt64();
            Assert.Equal(seekerVelNoiseRngThree.NextUInt64(), seekerVelNoiseRngA.NextUInt64());

            DlzGridConfig seekerVelNoiseWithoutGateGrid = DlzBaker.ParseGrid(CoarseGridYaml + "\nseeker_track_velocity_noise_mps: 25.0\n");
            Assert.Equal(25.0, seekerVelNoiseWithoutGateGrid.SeekerTrackVelocityNoiseMps, 12);
            byte[] seekerVelNoiseWithoutGatePack = DlzBaker.Bake(assets, "ord.simdef", "air.simdef", seekerVelNoiseWithoutGateGrid, parallel: false);
            File.WriteAllBytes(Path.Combine(tempDir, "dlz.simdef"), seekerVelNoiseWithoutGatePack);
            DlzRangeBracket seekerVelNoiseWithoutGateHeadOn = SimDef.LoadDirectory(tempDir, PackFiles).DlzTables["dlz.simdef"].Evaluate(5000.0, 1.2, 5000.0, 0.8, 0.0);
            Assert.Equal(legacyHeadOn.RMaxM, seekerVelNoiseWithoutGateHeadOn.RMaxM);
            Assert.Equal(legacyHeadOn.RNeM, seekerVelNoiseWithoutGateHeadOn.RNeM);
            DlzGridConfig seekerVelNoiseGrid = DlzBaker.ParseGrid(
                CoarseGridYaml + "\nseeker_acquisition_range_m: 1500.0\nseeker_track_velocity_noise_mps: 25.0\n");
            Assert.Equal(25.0, seekerVelNoiseGrid.SeekerTrackVelocityNoiseMps, 12);
            byte[] seekerVelNoisePackA = DlzBaker.Bake(assets, "ord.simdef", "air.simdef", seekerVelNoiseGrid, parallel: false);
            byte[] seekerVelNoisePackB = DlzBaker.Bake(assets, "ord.simdef", "air.simdef", seekerVelNoiseGrid, parallel: false);
            Assert.True(seekerVelNoisePackA.AsSpan().SequenceEqual(seekerVelNoisePackB), "Seeker-velocity-noisy DLZ bake should be deterministic for fixed cell seeds.");
            File.WriteAllBytes(Path.Combine(tempDir, "dlz.simdef"), seekerVelNoisePackA);
            DlzRangeBracket seekerVelNoiseHeadOn = SimDef.LoadDirectory(tempDir, PackFiles).DlzTables["dlz.simdef"].Evaluate(5000.0, 1.2, 5000.0, 0.8, 0.0);
            Assert.True(seekerVelNoiseHeadOn.RMaxM != legacyHeadOn.RMaxM || seekerVelNoiseHeadOn.RNeM != legacyHeadOn.RNeM,
                "Expected active-seeker track velocity noise inside a finite acquisition gate to change the DLZ envelope.");

            // Datalink cue velocity scale error: multiplicative (1 + error) factor on non-seeker cue
            // velocity before additive velocity bias/noise; zero error is exact legacy and no RNG.
            Assert.Equal(0.0, legacyGrid.DatalinkTrackVelocityScaleError);
            var scaleCueVel = new Vec3d(210.0, 40.0, 0.0);
            Vec3d scaledCueVel = scaleCueVel;
            TerminalLethality.ApplyDatalinkTrackVelocityScaleError(ref scaledCueVel, 0.2);
            Assert.Equal(new Vec3d(252.0, 48.0, 0.0), scaledCueVel);
            Vec3d zeroScaleCueVel = scaleCueVel;
            TerminalLethality.ApplyDatalinkTrackVelocityScaleError(ref zeroScaleCueVel, 0.0);
            Assert.Equal(scaleCueVel, zeroScaleCueVel);
            Vec3d reducedCueVel = scaleCueVel;
            TerminalLethality.ApplyDatalinkTrackVelocityScaleError(ref reducedCueVel, -0.5);
            Assert.Equal(new Vec3d(105.0, 20.0, 0.0), reducedCueVel);
            Vec3d scaledThenBiasedCueVel = scaleCueVel;
            TerminalLethality.ApplyDatalinkTrackVelocityScaleError(ref scaledThenBiasedCueVel, 0.2);
            TerminalLethality.ApplyDatalinkTrackVelocityBias(ref scaledThenBiasedCueVel, new Vec3d(30.0, -10.0, 5.0));
            Assert.Equal(new Vec3d(282.0, 38.0, 5.0), scaledThenBiasedCueVel);

            DlzGridConfig zeroVelScaleGrid = DlzBaker.ParseGrid(CoarseGridYaml + "\ndatalink_track_velocity_scale_error: 0.0\n");
            Assert.Equal(0.0, zeroVelScaleGrid.DatalinkTrackVelocityScaleError);
            byte[] zeroVelScalePack = DlzBaker.Bake(assets, "ord.simdef", "air.simdef", zeroVelScaleGrid, parallel: false);
            File.WriteAllBytes(Path.Combine(tempDir, "dlz.simdef"), zeroVelScalePack);
            DlzRangeBracket zeroVelScaleHeadOn = SimDef.LoadDirectory(tempDir, PackFiles).DlzTables["dlz.simdef"].Evaluate(5000.0, 1.2, 5000.0, 0.8, 0.0);
            Assert.Equal(legacyHeadOn.RMaxM, zeroVelScaleHeadOn.RMaxM);
            Assert.Equal(legacyHeadOn.RNeM, zeroVelScaleHeadOn.RNeM);
            DlzGridConfig velScaleGrid = DlzBaker.ParseGrid(CoarseGridYaml + "\ndatalink_track_velocity_scale_error: 0.25\n");
            Assert.Equal(0.25, velScaleGrid.DatalinkTrackVelocityScaleError, 12);
            byte[] velScalePack = DlzBaker.Bake(assets, "ord.simdef", "air.simdef", velScaleGrid, parallel: false);
            File.WriteAllBytes(Path.Combine(tempDir, "dlz.simdef"), velScalePack);
            DlzRangeBracket velScaleHeadOn = SimDef.LoadDirectory(tempDir, PackFiles).DlzTables["dlz.simdef"].Evaluate(5000.0, 1.2, 5000.0, 0.8, 0.0);
            Assert.True(velScaleHeadOn.RMaxM != legacyHeadOn.RMaxM || velScaleHeadOn.RNeM != legacyHeadOn.RNeM,
                "Expected datalink cue velocity scale error to change the DLZ envelope versus the exact-scale cue velocity.");

            // Active-seeker track velocity scale error: multiplicative (1 + error) factor on seeker
            // velocity before additive seeker bias/noise; without a finite acquisition gate the
            // seeker never activates so legacy is unchanged, and zero error is exact legacy.
            Assert.Equal(0.0, legacyGrid.SeekerTrackVelocityScaleError);
            var scaleSeekerVel = new Vec3d(30.0, 40.0, 0.0);
            Vec3d scaledSeekerVel = scaleSeekerVel;
            TerminalLethality.ApplySeekerTrackVelocityScaleError(ref scaledSeekerVel, 0.2);
            Assert.Equal(new Vec3d(36.0, 48.0, 0.0), scaledSeekerVel);
            Vec3d zeroScaleSeekerVel = scaleSeekerVel;
            TerminalLethality.ApplySeekerTrackVelocityScaleError(ref zeroScaleSeekerVel, 0.0);
            Assert.Equal(scaleSeekerVel, zeroScaleSeekerVel);
            Vec3d reducedSeekerVel = scaleSeekerVel;
            TerminalLethality.ApplySeekerTrackVelocityScaleError(ref reducedSeekerVel, -0.5);
            Assert.Equal(new Vec3d(15.0, 20.0, 0.0), reducedSeekerVel);
            Vec3d scaledThenBiasedSeekerVel = scaleSeekerVel;
            TerminalLethality.ApplySeekerTrackVelocityScaleError(ref scaledThenBiasedSeekerVel, 0.2);
            TerminalLethality.ApplySeekerTrackVelocityBias(ref scaledThenBiasedSeekerVel, new Vec3d(20.0, -8.0, 2.0));
            Assert.Equal(new Vec3d(56.0, 40.0, 2.0), scaledThenBiasedSeekerVel);

            DlzGridConfig seekerVelScaleWithoutGateGrid = DlzBaker.ParseGrid(CoarseGridYaml + "\nseeker_track_velocity_scale_error: 0.25\n");
            Assert.Equal(0.25, seekerVelScaleWithoutGateGrid.SeekerTrackVelocityScaleError, 12);
            byte[] seekerVelScaleWithoutGatePack = DlzBaker.Bake(assets, "ord.simdef", "air.simdef", seekerVelScaleWithoutGateGrid, parallel: false);
            File.WriteAllBytes(Path.Combine(tempDir, "dlz.simdef"), seekerVelScaleWithoutGatePack);
            DlzRangeBracket seekerVelScaleWithoutGateHeadOn = SimDef.LoadDirectory(tempDir, PackFiles).DlzTables["dlz.simdef"].Evaluate(5000.0, 1.2, 5000.0, 0.8, 0.0);
            Assert.Equal(legacyHeadOn.RMaxM, seekerVelScaleWithoutGateHeadOn.RMaxM);
            Assert.Equal(legacyHeadOn.RNeM, seekerVelScaleWithoutGateHeadOn.RNeM);
            DlzGridConfig seekerVelScaleGrid = DlzBaker.ParseGrid(
                CoarseGridYaml + "\nseeker_acquisition_range_m: 1500.0\nseeker_track_velocity_scale_error: 0.25\n");
            Assert.Equal(0.25, seekerVelScaleGrid.SeekerTrackVelocityScaleError, 12);
            byte[] seekerVelScalePack = DlzBaker.Bake(assets, "ord.simdef", "air.simdef", seekerVelScaleGrid, parallel: false);
            File.WriteAllBytes(Path.Combine(tempDir, "dlz.simdef"), seekerVelScalePack);
            DlzRangeBracket seekerVelScaleHeadOn = SimDef.LoadDirectory(tempDir, PackFiles).DlzTables["dlz.simdef"].Evaluate(5000.0, 1.2, 5000.0, 0.8, 0.0);
            Assert.True(seekerVelScaleHeadOn.RMaxM != legacyHeadOn.RMaxM || seekerVelScaleHeadOn.RNeM != legacyHeadOn.RNeM,
                "Expected active-seeker track velocity scale error inside a finite acquisition gate to change the DLZ envelope.");

            // Datalink cue velocity time-varying scale error: linear growth rate applied as
            // factor = (1 + constant scale error) + rate * max(0, elapsed flight time), before
            // additive cue velocity bias/noise and consuming no RNG.
            Assert.Equal(0.0, legacyGrid.DatalinkTrackVelocityScaleErrorRatePerS);
            var rateScaleCueVel = new Vec3d(210.0, 40.0, 0.0);
            Vec3d rateOnlyCueVel = rateScaleCueVel;
            TerminalLethality.ApplyDatalinkTrackVelocityScaleError(ref rateOnlyCueVel, 0.0, 0.05, 10.0);
            Assert.Equal(new Vec3d(315.0, 60.0, 0.0), rateOnlyCueVel);
            Vec3d combinedRateScaleCueVel = rateScaleCueVel;
            TerminalLethality.ApplyDatalinkTrackVelocityScaleError(ref combinedRateScaleCueVel, 0.2, 0.04, 5.0);
            Assert.Equal(new Vec3d(294.0, 56.0, 0.0), combinedRateScaleCueVel);
            Vec3d zeroElapsedRateCueVel = rateScaleCueVel;
            TerminalLethality.ApplyDatalinkTrackVelocityScaleError(ref zeroElapsedRateCueVel, 0.0, 0.05, 0.0);
            Assert.Equal(rateScaleCueVel, zeroElapsedRateCueVel);
            Vec3d negativeElapsedRateCueVel = rateScaleCueVel;
            TerminalLethality.ApplyDatalinkTrackVelocityScaleError(ref negativeElapsedRateCueVel, 0.0, 0.05, -3.0);
            Assert.Equal(rateScaleCueVel, negativeElapsedRateCueVel);
            Vec3d rateScaledThenBiasedCueVel = rateScaleCueVel;
            TerminalLethality.ApplyDatalinkTrackVelocityScaleError(ref rateScaledThenBiasedCueVel, 0.2, 0.04, 5.0);
            TerminalLethality.ApplyDatalinkTrackVelocityBias(ref rateScaledThenBiasedCueVel, new Vec3d(30.0, -10.0, 5.0));
            Assert.Equal(new Vec3d(324.0, 46.0, 5.0), rateScaledThenBiasedCueVel);

            DlzGridConfig zeroVelScaleRateGrid = DlzBaker.ParseGrid(CoarseGridYaml + "\ndatalink_track_velocity_scale_error_rate_per_s: 0.0\n");
            Assert.Equal(0.0, zeroVelScaleRateGrid.DatalinkTrackVelocityScaleErrorRatePerS);
            byte[] zeroVelScaleRatePack = DlzBaker.Bake(assets, "ord.simdef", "air.simdef", zeroVelScaleRateGrid, parallel: false);
            File.WriteAllBytes(Path.Combine(tempDir, "dlz.simdef"), zeroVelScaleRatePack);
            DlzRangeBracket zeroVelScaleRateHeadOn = SimDef.LoadDirectory(tempDir, PackFiles).DlzTables["dlz.simdef"].Evaluate(5000.0, 1.2, 5000.0, 0.8, 0.0);
            Assert.Equal(legacyHeadOn.RMaxM, zeroVelScaleRateHeadOn.RMaxM);
            Assert.Equal(legacyHeadOn.RNeM, zeroVelScaleRateHeadOn.RNeM);
            DlzGridConfig velScaleRateGrid = DlzBaker.ParseGrid(CoarseGridYaml + "\ndatalink_track_velocity_scale_error_rate_per_s: 0.1\n");
            Assert.Equal(0.1, velScaleRateGrid.DatalinkTrackVelocityScaleErrorRatePerS, 12);
            byte[] velScaleRatePack = DlzBaker.Bake(assets, "ord.simdef", "air.simdef", velScaleRateGrid, parallel: false);
            File.WriteAllBytes(Path.Combine(tempDir, "dlz.simdef"), velScaleRatePack);
            DlzRangeBracket velScaleRateHeadOn = SimDef.LoadDirectory(tempDir, PackFiles).DlzTables["dlz.simdef"].Evaluate(5000.0, 1.2, 5000.0, 0.8, 0.0);
            Assert.True(velScaleRateHeadOn.RMaxM != legacyHeadOn.RMaxM || velScaleRateHeadOn.RNeM != legacyHeadOn.RNeM,
                "Expected linear datalink cue velocity scale-error growth to change the DLZ envelope versus the constant-scale cue velocity.");

            // Active-seeker track velocity time-varying scale error: linear growth rate applied as
            // factor = (1 + constant scale error) + rate * max(0, elapsed flight time), before
            // additive seeker velocity bias/noise, consuming no RNG; no finite gate leaves legacy.
            Assert.Equal(0.0, legacyGrid.SeekerTrackVelocityScaleErrorRatePerS);
            var seekerRateVel = new Vec3d(30.0, 40.0, 0.0);
            Vec3d rateOnlySeekerVel = seekerRateVel;
            TerminalLethality.ApplySeekerTrackVelocityScaleError(ref rateOnlySeekerVel, 0.0, 0.05, 10.0);
            Assert.Equal(new Vec3d(45.0, 60.0, 0.0), rateOnlySeekerVel);
            Vec3d combinedSeekerRateVel = seekerRateVel;
            TerminalLethality.ApplySeekerTrackVelocityScaleError(ref combinedSeekerRateVel, 0.2, 0.04, 5.0);
            Assert.Equal(new Vec3d(42.0, 56.0, 0.0), combinedSeekerRateVel);
            Vec3d zeroElapsedSeekerRateVel = seekerRateVel;
            TerminalLethality.ApplySeekerTrackVelocityScaleError(ref zeroElapsedSeekerRateVel, 0.0, 0.05, 0.0);
            Assert.Equal(seekerRateVel, zeroElapsedSeekerRateVel);
            Vec3d negativeElapsedSeekerRateVel = seekerRateVel;
            TerminalLethality.ApplySeekerTrackVelocityScaleError(ref negativeElapsedSeekerRateVel, 0.0, 0.05, -3.0);
            Assert.Equal(seekerRateVel, negativeElapsedSeekerRateVel);
            Vec3d rateScaledThenBiasedSeekerVel = seekerRateVel;
            TerminalLethality.ApplySeekerTrackVelocityScaleError(ref rateScaledThenBiasedSeekerVel, 0.2, 0.04, 5.0);
            TerminalLethality.ApplySeekerTrackVelocityBias(ref rateScaledThenBiasedSeekerVel, new Vec3d(20.0, -8.0, 2.0));
            Assert.Equal(new Vec3d(62.0, 48.0, 2.0), rateScaledThenBiasedSeekerVel);

            DlzGridConfig seekerVelScaleRateWithoutGateGrid = DlzBaker.ParseGrid(CoarseGridYaml + "\nseeker_track_velocity_scale_error_rate_per_s: 0.1\n");
            Assert.Equal(0.1, seekerVelScaleRateWithoutGateGrid.SeekerTrackVelocityScaleErrorRatePerS, 12);
            byte[] seekerVelScaleRateWithoutGatePack = DlzBaker.Bake(assets, "ord.simdef", "air.simdef", seekerVelScaleRateWithoutGateGrid, parallel: false);
            File.WriteAllBytes(Path.Combine(tempDir, "dlz.simdef"), seekerVelScaleRateWithoutGatePack);
            DlzRangeBracket seekerVelScaleRateWithoutGateHeadOn = SimDef.LoadDirectory(tempDir, PackFiles).DlzTables["dlz.simdef"].Evaluate(5000.0, 1.2, 5000.0, 0.8, 0.0);
            Assert.Equal(legacyHeadOn.RMaxM, seekerVelScaleRateWithoutGateHeadOn.RMaxM);
            Assert.Equal(legacyHeadOn.RNeM, seekerVelScaleRateWithoutGateHeadOn.RNeM);
            DlzGridConfig seekerVelScaleRateGrid = DlzBaker.ParseGrid(
                CoarseGridYaml + "\nseeker_acquisition_range_m: 1500.0\nseeker_track_velocity_scale_error_rate_per_s: 0.1\n");
            Assert.Equal(0.1, seekerVelScaleRateGrid.SeekerTrackVelocityScaleErrorRatePerS, 12);
            byte[] seekerVelScaleRatePack = DlzBaker.Bake(assets, "ord.simdef", "air.simdef", seekerVelScaleRateGrid, parallel: false);
            File.WriteAllBytes(Path.Combine(tempDir, "dlz.simdef"), seekerVelScaleRatePack);
            DlzRangeBracket seekerVelScaleRateHeadOn = SimDef.LoadDirectory(tempDir, PackFiles).DlzTables["dlz.simdef"].Evaluate(5000.0, 1.2, 5000.0, 0.8, 0.0);
            Assert.True(seekerVelScaleRateHeadOn.RMaxM != legacyHeadOn.RMaxM || seekerVelScaleRateHeadOn.RNeM != legacyHeadOn.RNeM,
                "Expected linear active-seeker track velocity scale-error growth inside a finite acquisition gate to change the DLZ envelope.");

            // Datalink cue velocity quadratic scale-error growth: factor includes
            // + quadratic * elapsed^2 on non-seeker cue velocity before additive bias/noise.
            Assert.Equal(0.0, legacyGrid.DatalinkTrackVelocityScaleErrorQuadraticPerS2);
            var quadScaleCueVel = new Vec3d(210.0, 40.0, 0.0);
            Vec3d quadraticOnlyCueVel = quadScaleCueVel;
            TerminalLethality.ApplyDatalinkTrackVelocityScaleError(ref quadraticOnlyCueVel, 0.0, 0.0, 8.0, 0.03125);
            Assert.Equal(new Vec3d(630.0, 120.0, 0.0), quadraticOnlyCueVel);
            Vec3d combinedQuadCueVel = quadScaleCueVel;
            TerminalLethality.ApplyDatalinkTrackVelocityScaleError(ref combinedQuadCueVel, 0.25, 0.125, 4.0, 0.03125);
            Assert.Equal(new Vec3d(472.5, 90.0, 0.0), combinedQuadCueVel);
            Vec3d zeroElapsedQuadCueVel = quadScaleCueVel;
            TerminalLethality.ApplyDatalinkTrackVelocityScaleError(ref zeroElapsedQuadCueVel, 0.0, 0.125, 0.0, 0.03125);
            Assert.Equal(quadScaleCueVel, zeroElapsedQuadCueVel);
            Vec3d negativeElapsedQuadCueVel = quadScaleCueVel;
            TerminalLethality.ApplyDatalinkTrackVelocityScaleError(ref negativeElapsedQuadCueVel, 0.0, 0.125, -4.0, 0.03125);
            Assert.Equal(quadScaleCueVel, negativeElapsedQuadCueVel);
            Vec3d quadScaledThenBiasedCueVel = quadScaleCueVel;
            TerminalLethality.ApplyDatalinkTrackVelocityScaleError(ref quadScaledThenBiasedCueVel, 0.25, 0.125, 4.0, 0.03125);
            TerminalLethality.ApplyDatalinkTrackVelocityBias(ref quadScaledThenBiasedCueVel, new Vec3d(30.0, -10.0, 5.0));
            Assert.Equal(new Vec3d(502.5, 80.0, 5.0), quadScaledThenBiasedCueVel);

            DlzGridConfig zeroVelScaleQuadraticGrid = DlzBaker.ParseGrid(CoarseGridYaml + "\ndatalink_track_velocity_scale_error_quadratic_per_s2: 0.0\n");
            Assert.Equal(0.0, zeroVelScaleQuadraticGrid.DatalinkTrackVelocityScaleErrorQuadraticPerS2);
            byte[] zeroVelScaleQuadraticPack = DlzBaker.Bake(assets, "ord.simdef", "air.simdef", zeroVelScaleQuadraticGrid, parallel: false);
            File.WriteAllBytes(Path.Combine(tempDir, "dlz.simdef"), zeroVelScaleQuadraticPack);
            DlzRangeBracket zeroVelScaleQuadraticHeadOn = SimDef.LoadDirectory(tempDir, PackFiles).DlzTables["dlz.simdef"].Evaluate(5000.0, 1.2, 5000.0, 0.8, 0.0);
            Assert.Equal(legacyHeadOn.RMaxM, zeroVelScaleQuadraticHeadOn.RMaxM);
            Assert.Equal(legacyHeadOn.RNeM, zeroVelScaleQuadraticHeadOn.RNeM);
            DlzGridConfig velScaleQuadraticGrid = DlzBaker.ParseGrid(CoarseGridYaml + "\ndatalink_track_velocity_scale_error_quadratic_per_s2: 0.03125\n");
            Assert.Equal(0.03125, velScaleQuadraticGrid.DatalinkTrackVelocityScaleErrorQuadraticPerS2, 12);
            byte[] velScaleQuadraticPack = DlzBaker.Bake(assets, "ord.simdef", "air.simdef", velScaleQuadraticGrid, parallel: false);
            File.WriteAllBytes(Path.Combine(tempDir, "dlz.simdef"), velScaleQuadraticPack);
            DlzRangeBracket velScaleQuadraticHeadOn = SimDef.LoadDirectory(tempDir, PackFiles).DlzTables["dlz.simdef"].Evaluate(5000.0, 1.2, 5000.0, 0.8, 0.0);
            Assert.True(velScaleQuadraticHeadOn.RMaxM != legacyHeadOn.RMaxM || velScaleQuadraticHeadOn.RNeM != legacyHeadOn.RNeM,
                "Expected quadratic datalink cue velocity scale-error growth to change the DLZ envelope versus the legacy constant-scale cue velocity.");

            // Active-seeker track velocity quadratic scale-error growth: factor includes
            // + quadratic * elapsed^2 on seeker velocity before additive seeker bias/noise;
            // without a finite acquisition gate the seeker never activates so legacy is unchanged.
            Assert.Equal(0.0, legacyGrid.SeekerTrackVelocityScaleErrorQuadraticPerS2);
            var seekerQuadVel = new Vec3d(30.0, 40.0, 0.0);
            Vec3d quadraticOnlySeekerVel = seekerQuadVel;
            TerminalLethality.ApplySeekerTrackVelocityScaleError(ref quadraticOnlySeekerVel, 0.0, 0.0, 8.0, 0.03125);
            Assert.Equal(new Vec3d(90.0, 120.0, 0.0), quadraticOnlySeekerVel);
            Vec3d combinedSeekerQuadVel = seekerQuadVel;
            TerminalLethality.ApplySeekerTrackVelocityScaleError(ref combinedSeekerQuadVel, 0.25, 0.125, 4.0, 0.03125);
            Assert.Equal(new Vec3d(67.5, 90.0, 0.0), combinedSeekerQuadVel);
            Vec3d zeroElapsedSeekerQuadVel = seekerQuadVel;
            TerminalLethality.ApplySeekerTrackVelocityScaleError(ref zeroElapsedSeekerQuadVel, 0.0, 0.125, 0.0, 0.03125);
            Assert.Equal(seekerQuadVel, zeroElapsedSeekerQuadVel);
            Vec3d negativeElapsedSeekerQuadVel = seekerQuadVel;
            TerminalLethality.ApplySeekerTrackVelocityScaleError(ref negativeElapsedSeekerQuadVel, 0.0, 0.125, -4.0, 0.03125);
            Assert.Equal(seekerQuadVel, negativeElapsedSeekerQuadVel);
            Vec3d quadScaledThenBiasedSeekerVel = seekerQuadVel;
            TerminalLethality.ApplySeekerTrackVelocityScaleError(ref quadScaledThenBiasedSeekerVel, 0.25, 0.125, 4.0, 0.03125);
            TerminalLethality.ApplySeekerTrackVelocityBias(ref quadScaledThenBiasedSeekerVel, new Vec3d(20.0, -8.0, 2.0));
            Assert.Equal(new Vec3d(87.5, 82.0, 2.0), quadScaledThenBiasedSeekerVel);

            DlzGridConfig seekerVelScaleQuadraticWithoutGateGrid = DlzBaker.ParseGrid(CoarseGridYaml + "\nseeker_track_velocity_scale_error_quadratic_per_s2: 0.03125\n");
            Assert.Equal(0.03125, seekerVelScaleQuadraticWithoutGateGrid.SeekerTrackVelocityScaleErrorQuadraticPerS2, 12);
            byte[] seekerVelScaleQuadraticWithoutGatePack = DlzBaker.Bake(assets, "ord.simdef", "air.simdef", seekerVelScaleQuadraticWithoutGateGrid, parallel: false);
            File.WriteAllBytes(Path.Combine(tempDir, "dlz.simdef"), seekerVelScaleQuadraticWithoutGatePack);
            DlzRangeBracket seekerVelScaleQuadraticWithoutGateHeadOn = SimDef.LoadDirectory(tempDir, PackFiles).DlzTables["dlz.simdef"].Evaluate(5000.0, 1.2, 5000.0, 0.8, 0.0);
            Assert.Equal(legacyHeadOn.RMaxM, seekerVelScaleQuadraticWithoutGateHeadOn.RMaxM);
            Assert.Equal(legacyHeadOn.RNeM, seekerVelScaleQuadraticWithoutGateHeadOn.RNeM);
            DlzGridConfig seekerVelScaleQuadraticGrid = DlzBaker.ParseGrid(
                CoarseGridYaml + "\nseeker_acquisition_range_m: 1500.0\nseeker_track_velocity_scale_error_quadratic_per_s2: 0.03125\n");
            Assert.Equal(0.03125, seekerVelScaleQuadraticGrid.SeekerTrackVelocityScaleErrorQuadraticPerS2, 12);
            byte[] seekerVelScaleQuadraticPack = DlzBaker.Bake(assets, "ord.simdef", "air.simdef", seekerVelScaleQuadraticGrid, parallel: false);
            File.WriteAllBytes(Path.Combine(tempDir, "dlz.simdef"), seekerVelScaleQuadraticPack);
            DlzRangeBracket seekerVelScaleQuadraticHeadOn = SimDef.LoadDirectory(tempDir, PackFiles).DlzTables["dlz.simdef"].Evaluate(5000.0, 1.2, 5000.0, 0.8, 0.0);
            Assert.True(seekerVelScaleQuadraticHeadOn.RMaxM != legacyHeadOn.RMaxM || seekerVelScaleQuadraticHeadOn.RNeM != legacyHeadOn.RNeM,
                "Expected quadratic active-seeker track velocity scale-error growth inside a finite acquisition gate to change the DLZ envelope.");

            // B72: cubic-in-time velocity scale-error growth adds + cubic * elapsed^3 to the
            // deterministic multiplicative cue/seeker factor (no RNG, elapsed floored at zero).
            Assert.Equal(0.0, legacyGrid.DatalinkTrackVelocityScaleErrorCubicPerS3);
            var cubicScaleCueVel = new Vec3d(210.0, 40.0, 0.0);
            Vec3d cubicOnlyCueVel = cubicScaleCueVel;
            TerminalLethality.ApplyDatalinkTrackVelocityScaleError(ref cubicOnlyCueVel, 0.0, 0.0, 8.0, 0.0, 0.001953125);
            Assert.Equal(new Vec3d(420.0, 80.0, 0.0), cubicOnlyCueVel);
            Vec3d combinedCubicCueVel = cubicScaleCueVel;
            TerminalLethality.ApplyDatalinkTrackVelocityScaleError(ref combinedCubicCueVel, 0.25, 0.125, 4.0, 0.03125, 0.001953125);
            Assert.Equal(new Vec3d(498.75, 95.0, 0.0), combinedCubicCueVel);
            Vec3d zeroElapsedCubicCueVel = cubicScaleCueVel;
            TerminalLethality.ApplyDatalinkTrackVelocityScaleError(ref zeroElapsedCubicCueVel, 0.0, 0.125, 0.0, 0.0, 0.001953125);
            Assert.Equal(cubicScaleCueVel, zeroElapsedCubicCueVel);
            Vec3d negativeElapsedCubicCueVel = cubicScaleCueVel;
            TerminalLethality.ApplyDatalinkTrackVelocityScaleError(ref negativeElapsedCubicCueVel, 0.0, 0.125, -4.0, 0.0, 0.001953125);
            Assert.Equal(cubicScaleCueVel, negativeElapsedCubicCueVel);
            Vec3d cubicScaledThenBiasedCueVel = cubicScaleCueVel;
            TerminalLethality.ApplyDatalinkTrackVelocityScaleError(ref cubicScaledThenBiasedCueVel, 0.25, 0.125, 4.0, 0.03125, 0.001953125);
            TerminalLethality.ApplyDatalinkTrackVelocityBias(ref cubicScaledThenBiasedCueVel, new Vec3d(30.0, -10.0, 5.0));
            Assert.Equal(new Vec3d(528.75, 85.0, 5.0), cubicScaledThenBiasedCueVel);

            DlzGridConfig zeroVelScaleCubicGrid = DlzBaker.ParseGrid(CoarseGridYaml + "\ndatalink_track_velocity_scale_error_cubic_per_s3: 0.0\n");
            Assert.Equal(0.0, zeroVelScaleCubicGrid.DatalinkTrackVelocityScaleErrorCubicPerS3);
            byte[] zeroVelScaleCubicPack = DlzBaker.Bake(assets, "ord.simdef", "air.simdef", zeroVelScaleCubicGrid, parallel: false);
            Assert.True(zeroVelScaleCubicPack.AsSpan().SequenceEqual(legacyPack),
                "Zero cubic datalink velocity scale-error coefficient should reproduce legacy DLZ pack bytes exactly.");
            DlzGridConfig velScaleCubicGrid = DlzBaker.ParseGrid(CoarseGridYaml + "\ndatalink_track_velocity_scale_error_cubic_per_s3: 0.0009765625\n");
            Assert.Equal(0.0009765625, velScaleCubicGrid.DatalinkTrackVelocityScaleErrorCubicPerS3, 12);
            byte[] velScaleCubicPack = DlzBaker.Bake(assets, "ord.simdef", "air.simdef", velScaleCubicGrid, parallel: false);
            File.WriteAllBytes(Path.Combine(tempDir, "dlz.simdef"), velScaleCubicPack);
            DlzRangeBracket velScaleCubicHeadOn = SimDef.LoadDirectory(tempDir, PackFiles).DlzTables["dlz.simdef"].Evaluate(5000.0, 1.2, 5000.0, 0.8, 0.0);
            Assert.True(velScaleCubicHeadOn.RMaxM != legacyHeadOn.RMaxM || velScaleCubicHeadOn.RNeM != legacyHeadOn.RNeM,
                "Expected cubic datalink cue velocity scale-error growth to change the DLZ envelope versus the legacy quadratic-and-lower cue velocity.");

            Assert.Equal(0.0, legacyGrid.SeekerTrackVelocityScaleErrorCubicPerS3);
            var seekerCubicVel = new Vec3d(30.0, 40.0, 0.0);
            Vec3d cubicOnlySeekerVel = seekerCubicVel;
            TerminalLethality.ApplySeekerTrackVelocityScaleError(ref cubicOnlySeekerVel, 0.0, 0.0, 8.0, 0.0, 0.001953125);
            Assert.Equal(new Vec3d(60.0, 80.0, 0.0), cubicOnlySeekerVel);
            Vec3d combinedSeekerCubicVel = seekerCubicVel;
            TerminalLethality.ApplySeekerTrackVelocityScaleError(ref combinedSeekerCubicVel, 0.25, 0.125, 4.0, 0.03125, 0.001953125);
            Assert.Equal(new Vec3d(71.25, 95.0, 0.0), combinedSeekerCubicVel);
            Vec3d zeroElapsedSeekerCubicVel = seekerCubicVel;
            TerminalLethality.ApplySeekerTrackVelocityScaleError(ref zeroElapsedSeekerCubicVel, 0.0, 0.125, 0.0, 0.0, 0.001953125);
            Assert.Equal(seekerCubicVel, zeroElapsedSeekerCubicVel);
            Vec3d negativeElapsedSeekerCubicVel = seekerCubicVel;
            TerminalLethality.ApplySeekerTrackVelocityScaleError(ref negativeElapsedSeekerCubicVel, 0.0, 0.125, -4.0, 0.0, 0.001953125);
            Assert.Equal(seekerCubicVel, negativeElapsedSeekerCubicVel);
            Vec3d cubicScaledThenBiasedSeekerVel = seekerCubicVel;
            TerminalLethality.ApplySeekerTrackVelocityScaleError(ref cubicScaledThenBiasedSeekerVel, 0.25, 0.125, 4.0, 0.03125, 0.001953125);
            TerminalLethality.ApplySeekerTrackVelocityBias(ref cubicScaledThenBiasedSeekerVel, new Vec3d(20.0, -8.0, 2.0));
            Assert.Equal(new Vec3d(91.25, 87.0, 2.0), cubicScaledThenBiasedSeekerVel);

            DlzGridConfig seekerVelScaleCubicWithoutGateGrid = DlzBaker.ParseGrid(CoarseGridYaml + "\nseeker_track_velocity_scale_error_cubic_per_s3: 0.0009765625\n");
            Assert.Equal(0.0009765625, seekerVelScaleCubicWithoutGateGrid.SeekerTrackVelocityScaleErrorCubicPerS3, 12);
            byte[] seekerVelScaleCubicWithoutGatePack = DlzBaker.Bake(assets, "ord.simdef", "air.simdef", seekerVelScaleCubicWithoutGateGrid, parallel: false);
            Assert.True(seekerVelScaleCubicWithoutGatePack.AsSpan().SequenceEqual(legacyPack),
                "Cubic seeker velocity scale-error coefficient without a finite acquisition gate should reproduce legacy pack bytes exactly (seeker never activates).");
            DlzGridConfig seekerVelScaleCubicGrid = DlzBaker.ParseGrid(
                CoarseGridYaml + "\nseeker_acquisition_range_m: 1500.0\nseeker_track_velocity_scale_error_cubic_per_s3: 0.0009765625\n");
            Assert.Equal(0.0009765625, seekerVelScaleCubicGrid.SeekerTrackVelocityScaleErrorCubicPerS3, 12);
            byte[] seekerVelScaleCubicPack = DlzBaker.Bake(assets, "ord.simdef", "air.simdef", seekerVelScaleCubicGrid, parallel: false);
            File.WriteAllBytes(Path.Combine(tempDir, "dlz.simdef"), seekerVelScaleCubicPack);
            DlzRangeBracket seekerVelScaleCubicHeadOn = SimDef.LoadDirectory(tempDir, PackFiles).DlzTables["dlz.simdef"].Evaluate(5000.0, 1.2, 5000.0, 0.8, 0.0);
            Assert.True(seekerVelScaleCubicHeadOn.RMaxM != legacyHeadOn.RMaxM || seekerVelScaleCubicHeadOn.RNeM != legacyHeadOn.RNeM,
                "Expected cubic active-seeker track velocity scale-error growth inside a finite acquisition gate to change the DLZ envelope.");

            // B73: quartic-in-time velocity scale-error growth adds + quartic * elapsed^4 to the
            // deterministic multiplicative cue/seeker factor (no RNG, elapsed floored at zero).
            Assert.Equal(0.0, legacyGrid.DatalinkTrackVelocityScaleErrorQuarticPerS4);
            var quarticScaleCueVel = new Vec3d(210.0, 40.0, 0.0);
            Vec3d quarticOnlyCueVel = quarticScaleCueVel;
            TerminalLethality.ApplyDatalinkTrackVelocityScaleError(ref quarticOnlyCueVel, 0.0, 0.0, 8.0, 0.0, 0.0, 0.000244140625);
            Assert.Equal(new Vec3d(420.0, 80.0, 0.0), quarticOnlyCueVel);
            Vec3d combinedQuarticCueVel = quarticScaleCueVel;
            TerminalLethality.ApplyDatalinkTrackVelocityScaleError(ref combinedQuarticCueVel, 0.25, 0.125, 4.0, 0.03125, 0.001953125, 0.000244140625);
            Assert.Equal(new Vec3d(511.875, 97.5, 0.0), combinedQuarticCueVel);
            Vec3d zeroElapsedQuarticCueVel = quarticScaleCueVel;
            TerminalLethality.ApplyDatalinkTrackVelocityScaleError(ref zeroElapsedQuarticCueVel, 0.0, 0.125, 0.0, 0.0, 0.0, 0.000244140625);
            Assert.Equal(quarticScaleCueVel, zeroElapsedQuarticCueVel);
            Vec3d negativeElapsedQuarticCueVel = quarticScaleCueVel;
            TerminalLethality.ApplyDatalinkTrackVelocityScaleError(ref negativeElapsedQuarticCueVel, 0.0, 0.125, -4.0, 0.0, 0.0, 0.000244140625);
            Assert.Equal(quarticScaleCueVel, negativeElapsedQuarticCueVel);
            Vec3d quarticScaledThenBiasedCueVel = quarticScaleCueVel;
            TerminalLethality.ApplyDatalinkTrackVelocityScaleError(ref quarticScaledThenBiasedCueVel, 0.25, 0.125, 4.0, 0.03125, 0.001953125, 0.000244140625);
            TerminalLethality.ApplyDatalinkTrackVelocityBias(ref quarticScaledThenBiasedCueVel, new Vec3d(30.0, -10.0, 5.0));
            Assert.Equal(new Vec3d(541.875, 87.5, 5.0), quarticScaledThenBiasedCueVel);

            DlzGridConfig zeroVelScaleQuarticGrid = DlzBaker.ParseGrid(CoarseGridYaml + "\ndatalink_track_velocity_scale_error_quartic_per_s4: 0.0\n");
            Assert.Equal(0.0, zeroVelScaleQuarticGrid.DatalinkTrackVelocityScaleErrorQuarticPerS4);
            byte[] zeroVelScaleQuarticPack = DlzBaker.Bake(assets, "ord.simdef", "air.simdef", zeroVelScaleQuarticGrid, parallel: false);
            Assert.True(zeroVelScaleQuarticPack.AsSpan().SequenceEqual(legacyPack),
                "Zero quartic datalink velocity scale-error coefficient should reproduce legacy DLZ pack bytes exactly.");
            DlzGridConfig velScaleQuarticGrid = DlzBaker.ParseGrid(CoarseGridYaml + "\ndatalink_track_velocity_scale_error_quartic_per_s4: 0.0001220703125\n");
            Assert.Equal(0.0001220703125, velScaleQuarticGrid.DatalinkTrackVelocityScaleErrorQuarticPerS4, 12);
            byte[] velScaleQuarticPack = DlzBaker.Bake(assets, "ord.simdef", "air.simdef", velScaleQuarticGrid, parallel: false);
            File.WriteAllBytes(Path.Combine(tempDir, "dlz.simdef"), velScaleQuarticPack);
            DlzRangeBracket velScaleQuarticHeadOn = SimDef.LoadDirectory(tempDir, PackFiles).DlzTables["dlz.simdef"].Evaluate(5000.0, 1.2, 5000.0, 0.8, 0.0);
            Assert.True(velScaleQuarticHeadOn.RMaxM != legacyHeadOn.RMaxM || velScaleQuarticHeadOn.RNeM != legacyHeadOn.RNeM,
                "Expected quartic datalink cue velocity scale-error growth to change the DLZ envelope versus the legacy cubic-and-lower cue velocity.");

            Assert.Equal(0.0, legacyGrid.SeekerTrackVelocityScaleErrorQuarticPerS4);
            var seekerQuarticVel = new Vec3d(30.0, 40.0, 0.0);
            Vec3d quarticOnlySeekerVel = seekerQuarticVel;
            TerminalLethality.ApplySeekerTrackVelocityScaleError(ref quarticOnlySeekerVel, 0.0, 0.0, 8.0, 0.0, 0.0, 0.000244140625);
            Assert.Equal(new Vec3d(60.0, 80.0, 0.0), quarticOnlySeekerVel);
            Vec3d combinedSeekerQuarticVel = seekerQuarticVel;
            TerminalLethality.ApplySeekerTrackVelocityScaleError(ref combinedSeekerQuarticVel, 0.25, 0.125, 4.0, 0.03125, 0.001953125, 0.000244140625);
            Assert.Equal(new Vec3d(73.125, 97.5, 0.0), combinedSeekerQuarticVel);
            Vec3d zeroElapsedSeekerQuarticVel = seekerQuarticVel;
            TerminalLethality.ApplySeekerTrackVelocityScaleError(ref zeroElapsedSeekerQuarticVel, 0.0, 0.125, 0.0, 0.0, 0.0, 0.000244140625);
            Assert.Equal(seekerQuarticVel, zeroElapsedSeekerQuarticVel);
            Vec3d negativeElapsedSeekerQuarticVel = seekerQuarticVel;
            TerminalLethality.ApplySeekerTrackVelocityScaleError(ref negativeElapsedSeekerQuarticVel, 0.0, 0.125, -4.0, 0.0, 0.0, 0.000244140625);
            Assert.Equal(seekerQuarticVel, negativeElapsedSeekerQuarticVel);
            Vec3d quarticScaledThenBiasedSeekerVel = seekerQuarticVel;
            TerminalLethality.ApplySeekerTrackVelocityScaleError(ref quarticScaledThenBiasedSeekerVel, 0.25, 0.125, 4.0, 0.03125, 0.001953125, 0.000244140625);
            TerminalLethality.ApplySeekerTrackVelocityBias(ref quarticScaledThenBiasedSeekerVel, new Vec3d(20.0, -8.0, 2.0));
            Assert.Equal(new Vec3d(93.125, 89.5, 2.0), quarticScaledThenBiasedSeekerVel);

            DlzGridConfig seekerVelScaleQuarticWithoutGateGrid = DlzBaker.ParseGrid(CoarseGridYaml + "\nseeker_track_velocity_scale_error_quartic_per_s4: 0.0001220703125\n");
            Assert.Equal(0.0001220703125, seekerVelScaleQuarticWithoutGateGrid.SeekerTrackVelocityScaleErrorQuarticPerS4, 12);
            byte[] seekerVelScaleQuarticWithoutGatePack = DlzBaker.Bake(assets, "ord.simdef", "air.simdef", seekerVelScaleQuarticWithoutGateGrid, parallel: false);
            Assert.True(seekerVelScaleQuarticWithoutGatePack.AsSpan().SequenceEqual(legacyPack),
                "Quartic seeker velocity scale-error coefficient without a finite acquisition gate should reproduce legacy pack bytes exactly (seeker never activates).");
            DlzGridConfig seekerVelScaleQuarticGrid = DlzBaker.ParseGrid(
                CoarseGridYaml + "\nseeker_acquisition_range_m: 1500.0\nseeker_track_velocity_scale_error_quartic_per_s4: 0.0001220703125\n");
            Assert.Equal(0.0001220703125, seekerVelScaleQuarticGrid.SeekerTrackVelocityScaleErrorQuarticPerS4, 12);
            byte[] seekerVelScaleQuarticPack = DlzBaker.Bake(assets, "ord.simdef", "air.simdef", seekerVelScaleQuarticGrid, parallel: false);
            File.WriteAllBytes(Path.Combine(tempDir, "dlz.simdef"), seekerVelScaleQuarticPack);
            DlzRangeBracket seekerVelScaleQuarticHeadOn = SimDef.LoadDirectory(tempDir, PackFiles).DlzTables["dlz.simdef"].Evaluate(5000.0, 1.2, 5000.0, 0.8, 0.0);
            Assert.True(seekerVelScaleQuarticHeadOn.RMaxM != legacyHeadOn.RMaxM || seekerVelScaleQuarticHeadOn.RNeM != legacyHeadOn.RNeM,
                "Expected quartic active-seeker track velocity scale-error growth inside a finite acquisition gate to change the DLZ envelope.");

            // B74: deterministic datalink/active-seeker additive velocity biases can decay
            // exponentially with elapsed flight time, attenuation exp(-decayPerS * max(0,t)).
            // Zero decay is exactly the prior constant-bias helper; bias amplitude does not scale
            // the underlying track velocity.
            Assert.Equal(0.0, legacyGrid.DatalinkTrackVelocityBiasDecayPerS);
            Assert.Equal(0.0, legacyGrid.SeekerTrackVelocityBiasDecayPerS);
            var decayCleanVel = new Vec3d(100.0, 20.0, 5.0);
            var decayBiasVel = new Vec3d(30.0, -10.0, 5.0);
            Vec3d zeroDecayVel = decayCleanVel;
            TerminalLethality.ApplyDatalinkTrackVelocityBiasWithDecay(ref zeroDecayVel, decayBiasVel, 0.0, 2.0);
            Assert.Equal(new Vec3d(130.0, 10.0, 10.0), zeroDecayVel);
            Vec3d halfDecayVel = decayCleanVel;
            TerminalLethality.ApplyDatalinkTrackVelocityBiasWithDecay(ref halfDecayVel, decayBiasVel, Math.Log(2.0), 1.0);
            Assert.Equal(new Vec3d(115.0, 15.0, 7.5), halfDecayVel);
            Vec3d quarterDecayVel = decayCleanVel;
            TerminalLethality.ApplyDatalinkTrackVelocityBiasWithDecay(ref quarterDecayVel, decayBiasVel, Math.Log(2.0), 2.0);
            Assert.Equal(new Vec3d(107.5, 17.5, 6.25), quarterDecayVel);
            Vec3d zeroElapsedDecayVel = decayCleanVel;
            TerminalLethality.ApplyDatalinkTrackVelocityBiasWithDecay(ref zeroElapsedDecayVel, decayBiasVel, Math.Log(2.0), 0.0);
            Assert.Equal(new Vec3d(130.0, 10.0, 10.0), zeroElapsedDecayVel);
            Vec3d negativeElapsedDecayVel = decayCleanVel;
            TerminalLethality.ApplyDatalinkTrackVelocityBiasWithDecay(ref negativeElapsedDecayVel, decayBiasVel, Math.Log(2.0), -2.0);
            Assert.Equal(new Vec3d(130.0, 10.0, 10.0), negativeElapsedDecayVel);
            Vec3d extremeDecayVel = decayCleanVel;
            TerminalLethality.ApplyDatalinkTrackVelocityBiasWithDecay(ref extremeDecayVel, decayBiasVel, 1000.0, 1.0);
            Assert.Equal(decayCleanVel, extremeDecayVel);
            Vec3d zeroBiasDecayVel = decayCleanVel;
            TerminalLethality.ApplyDatalinkTrackVelocityBiasWithDecay(ref zeroBiasDecayVel, default, Math.Log(2.0), 1.0);
            Assert.Equal(decayCleanVel, zeroBiasDecayVel);
            Vec3d halfDecaySeekerVel = decayCleanVel;
            TerminalLethality.ApplySeekerTrackVelocityBiasWithDecay(ref halfDecaySeekerVel, decayBiasVel, Math.Log(2.0), 1.0);
            Assert.Equal(new Vec3d(115.0, 15.0, 7.5), halfDecaySeekerVel);
            Vec3d zeroDecaySeekerVel = decayCleanVel;
            TerminalLethality.ApplySeekerTrackVelocityBiasWithDecay(ref zeroDecaySeekerVel, decayBiasVel, 0.0, 2.0);
            Assert.Equal(new Vec3d(130.0, 10.0, 10.0), zeroDecaySeekerVel);

            DlzGridConfig zeroVelBiasDecayGrid = DlzBaker.ParseGrid(
                CoarseGridYaml + "\ndatalink_track_velocity_bias_mps: [30.0, -10.0, 5.0]\ndatalink_track_velocity_bias_decay_per_s: 0.0\n");
            Assert.Equal(0.0, zeroVelBiasDecayGrid.DatalinkTrackVelocityBiasDecayPerS);
            byte[] zeroVelBiasDecayPack = DlzBaker.Bake(assets, "ord.simdef", "air.simdef", zeroVelBiasDecayGrid, parallel: false);
            Assert.True(zeroVelBiasDecayPack.AsSpan().SequenceEqual(velBiasPack),
                "Zero datalink velocity bias decay rate should reproduce the constant-bias DLZ pack bytes exactly.");
            DlzGridConfig velBiasDecayGrid = DlzBaker.ParseGrid(
                CoarseGridYaml + "\ndatalink_track_velocity_bias_mps: [30.0, -10.0, 5.0]\ndatalink_track_velocity_bias_decay_per_s: 0.6931471805599453\n");
            Assert.Equal(0.6931471805599453, velBiasDecayGrid.DatalinkTrackVelocityBiasDecayPerS, 12);
            byte[] velBiasDecayPack = DlzBaker.Bake(assets, "ord.simdef", "air.simdef", velBiasDecayGrid, parallel: false);
            File.WriteAllBytes(Path.Combine(tempDir, "dlz.simdef"), velBiasDecayPack);
            DlzRangeBracket velBiasDecayHeadOn = SimDef.LoadDirectory(tempDir, PackFiles).DlzTables["dlz.simdef"].Evaluate(5000.0, 1.2, 5000.0, 0.8, 0.0);
            Assert.True(velBiasDecayHeadOn.RMaxM != velBiasHeadOn.RMaxM || velBiasDecayHeadOn.RNeM != velBiasHeadOn.RNeM,
                "Expected exponentially decaying datalink cue velocity bias to change the DLZ envelope versus the equal-amplitude constant bias.");

            DlzGridConfig zeroSeekerVelBiasDecayGrid = DlzBaker.ParseGrid(
                CoarseGridYaml + "\nseeker_acquisition_range_m: 1500.0\nseeker_track_velocity_bias_mps: [20.0, -8.0, 2.0]\nseeker_track_velocity_bias_decay_per_s: 0.0\n");
            Assert.Equal(0.0, zeroSeekerVelBiasDecayGrid.SeekerTrackVelocityBiasDecayPerS);
            byte[] zeroSeekerVelBiasDecayPack = DlzBaker.Bake(assets, "ord.simdef", "air.simdef", zeroSeekerVelBiasDecayGrid, parallel: false);
            Assert.True(zeroSeekerVelBiasDecayPack.AsSpan().SequenceEqual(seekerVelBiasPack),
                "Zero seeker velocity bias decay rate should reproduce the constant-bias DLZ pack bytes exactly.");
            DlzGridConfig seekerVelBiasDecayNoGateGrid = DlzBaker.ParseGrid(
                CoarseGridYaml + "\nseeker_track_velocity_bias_mps: [20.0, -8.0, 2.0]\nseeker_track_velocity_bias_decay_per_s: 0.6931471805599453\n");
            Assert.Equal(0.6931471805599453, seekerVelBiasDecayNoGateGrid.SeekerTrackVelocityBiasDecayPerS, 12);
            byte[] seekerVelBiasDecayNoGatePack = DlzBaker.Bake(assets, "ord.simdef", "air.simdef", seekerVelBiasDecayNoGateGrid, parallel: false);
            Assert.True(seekerVelBiasDecayNoGatePack.AsSpan().SequenceEqual(legacyPack),
                "Positive seeker velocity bias decay without a finite acquisition gate should reproduce legacy pack bytes exactly (seeker never activates).");
            DlzGridConfig seekerVelBiasDecayGrid = DlzBaker.ParseGrid(
                CoarseGridYaml + "\nseeker_acquisition_range_m: 1500.0\nseeker_track_velocity_bias_mps: [20.0, -8.0, 2.0]\nseeker_track_velocity_bias_decay_per_s: 0.6931471805599453\n");
            Assert.Equal(0.6931471805599453, seekerVelBiasDecayGrid.SeekerTrackVelocityBiasDecayPerS, 12);
            byte[] seekerVelBiasDecayPack = DlzBaker.Bake(assets, "ord.simdef", "air.simdef", seekerVelBiasDecayGrid, parallel: false);
            File.WriteAllBytes(Path.Combine(tempDir, "dlz.simdef"), seekerVelBiasDecayPack);
            DlzRangeBracket seekerVelBiasDecayHeadOn = SimDef.LoadDirectory(tempDir, PackFiles).DlzTables["dlz.simdef"].Evaluate(5000.0, 1.2, 5000.0, 0.8, 0.0);
            Assert.True(seekerVelBiasDecayHeadOn.RMaxM != seekerVelBiasHeadOn.RMaxM || seekerVelBiasDecayHeadOn.RNeM != seekerVelBiasHeadOn.RNeM,
                "Expected exponentially decaying active-seeker velocity bias inside a finite acquisition gate to change the DLZ envelope versus the equal-amplitude constant bias.");

            // B75: the same deterministic additive velocity bias can be modulated by
            // cos(oscillationRadPerS * t), optionally damped by the B74 exponential factor.
            // This alternates sign/magnitude along the fixed world-frame bias vector; it does
            // not rotate the vector or modulate stochastic/correlated terms.
            Assert.Equal(0.0, legacyGrid.DatalinkTrackVelocityBiasOscillationRadPerS);
            Assert.Equal(0.0, legacyGrid.SeekerTrackVelocityBiasOscillationRadPerS);
            Vec3d flippedOscVel = decayCleanVel;
            TerminalLethality.ApplyDatalinkTrackVelocityBiasWithDecay(ref flippedOscVel, decayBiasVel, 0.0, 1.0, Math.PI);
            Assert.Equal(new Vec3d(70.0, 30.0, 0.0), flippedOscVel);
            Vec3d fullPeriodOscVel = decayCleanVel;
            TerminalLethality.ApplyDatalinkTrackVelocityBiasWithDecay(ref fullPeriodOscVel, decayBiasVel, 0.0, 2.0, Math.PI);
            Assert.Equal(new Vec3d(130.0, 10.0, 10.0), fullPeriodOscVel);
            Vec3d twoPiOscVel = decayCleanVel;
            TerminalLethality.ApplyDatalinkTrackVelocityBiasWithDecay(ref twoPiOscVel, decayBiasVel, 0.0, 1.0, 2.0 * Math.PI);
            Assert.Equal(new Vec3d(130.0, 10.0, 10.0), twoPiOscVel);
            Vec3d dampedFlippedOscVel = decayCleanVel;
            TerminalLethality.ApplyDatalinkTrackVelocityBiasWithDecay(ref dampedFlippedOscVel, decayBiasVel, Math.Log(2.0), 1.0, Math.PI);
            Assert.Equal(new Vec3d(85.0, 25.0, 2.5), dampedFlippedOscVel);
            Vec3d zeroElapsedOscVel = decayCleanVel;
            TerminalLethality.ApplyDatalinkTrackVelocityBiasWithDecay(ref zeroElapsedOscVel, decayBiasVel, 0.0, 0.0, Math.PI);
            Assert.Equal(new Vec3d(130.0, 10.0, 10.0), zeroElapsedOscVel);
            Vec3d negativeElapsedOscVel = decayCleanVel;
            TerminalLethality.ApplyDatalinkTrackVelocityBiasWithDecay(ref negativeElapsedOscVel, decayBiasVel, 0.0, -1.0, Math.PI);
            Assert.Equal(new Vec3d(130.0, 10.0, 10.0), negativeElapsedOscVel);
            Vec3d zeroBiasOscVel = decayCleanVel;
            TerminalLethality.ApplyDatalinkTrackVelocityBiasWithDecay(ref zeroBiasOscVel, default, 0.0, 1.0, Math.PI);
            Assert.Equal(decayCleanVel, zeroBiasOscVel);
            Vec3d flippedSeekerOscVel = decayCleanVel;
            TerminalLethality.ApplySeekerTrackVelocityBiasWithDecay(ref flippedSeekerOscVel, decayBiasVel, 0.0, 1.0, Math.PI);
            Assert.Equal(new Vec3d(70.0, 30.0, 0.0), flippedSeekerOscVel);
            Vec3d dampedSeekerOscVel = decayCleanVel;
            TerminalLethality.ApplySeekerTrackVelocityBiasWithDecay(ref dampedSeekerOscVel, decayBiasVel, Math.Log(2.0), 1.0, Math.PI);
            Assert.Equal(new Vec3d(85.0, 25.0, 2.5), dampedSeekerOscVel);

            DlzGridConfig zeroVelBiasOscGrid = DlzBaker.ParseGrid(
                CoarseGridYaml + "\ndatalink_track_velocity_bias_mps: [30.0, -10.0, 5.0]\ndatalink_track_velocity_bias_oscillation_rad_per_s: 0.0\n");
            Assert.Equal(0.0, zeroVelBiasOscGrid.DatalinkTrackVelocityBiasOscillationRadPerS);
            byte[] zeroVelBiasOscPack = DlzBaker.Bake(assets, "ord.simdef", "air.simdef", zeroVelBiasOscGrid, parallel: false);
            Assert.True(zeroVelBiasOscPack.AsSpan().SequenceEqual(velBiasPack),
                "Zero datalink velocity bias oscillation angular frequency should reproduce the constant-bias DLZ pack bytes exactly.");
            DlzGridConfig velBiasOscGrid = DlzBaker.ParseGrid(
                CoarseGridYaml + "\ndatalink_track_velocity_bias_mps: [30.0, -10.0, 5.0]\ndatalink_track_velocity_bias_oscillation_rad_per_s: 3.141592653589793\n");
            Assert.Equal(Math.PI, velBiasOscGrid.DatalinkTrackVelocityBiasOscillationRadPerS, 12);
            byte[] velBiasOscPack = DlzBaker.Bake(assets, "ord.simdef", "air.simdef", velBiasOscGrid, parallel: false);
            File.WriteAllBytes(Path.Combine(tempDir, "dlz.simdef"), velBiasOscPack);
            DlzRangeBracket velBiasOscHeadOn = SimDef.LoadDirectory(tempDir, PackFiles).DlzTables["dlz.simdef"].Evaluate(5000.0, 1.2, 5000.0, 0.8, 0.0);
            Assert.True(velBiasOscHeadOn.RMaxM != velBiasHeadOn.RMaxM || velBiasOscHeadOn.RNeM != velBiasHeadOn.RNeM,
                "Expected cosinusoidally modulated datalink cue velocity bias to change the DLZ envelope versus the equal-amplitude constant bias.");

            DlzGridConfig zeroSeekerVelBiasOscGrid = DlzBaker.ParseGrid(
                CoarseGridYaml + "\nseeker_acquisition_range_m: 1500.0\nseeker_track_velocity_bias_mps: [20.0, -8.0, 2.0]\nseeker_track_velocity_bias_oscillation_rad_per_s: 0.0\n");
            Assert.Equal(0.0, zeroSeekerVelBiasOscGrid.SeekerTrackVelocityBiasOscillationRadPerS);
            byte[] zeroSeekerVelBiasOscPack = DlzBaker.Bake(assets, "ord.simdef", "air.simdef", zeroSeekerVelBiasOscGrid, parallel: false);
            Assert.True(zeroSeekerVelBiasOscPack.AsSpan().SequenceEqual(seekerVelBiasPack),
                "Zero seeker velocity bias oscillation angular frequency should reproduce the constant-bias DLZ pack bytes exactly.");
            DlzGridConfig seekerVelBiasOscNoGateGrid = DlzBaker.ParseGrid(
                CoarseGridYaml + "\nseeker_track_velocity_bias_mps: [20.0, -8.0, 2.0]\nseeker_track_velocity_bias_oscillation_rad_per_s: 3.141592653589793\n");
            Assert.Equal(Math.PI, seekerVelBiasOscNoGateGrid.SeekerTrackVelocityBiasOscillationRadPerS, 12);
            byte[] seekerVelBiasOscNoGatePack = DlzBaker.Bake(assets, "ord.simdef", "air.simdef", seekerVelBiasOscNoGateGrid, parallel: false);
            Assert.True(seekerVelBiasOscNoGatePack.AsSpan().SequenceEqual(legacyPack),
                "Positive seeker velocity bias oscillation without a finite acquisition gate should reproduce legacy pack bytes exactly (seeker never activates).");
            DlzGridConfig seekerVelBiasOscGrid = DlzBaker.ParseGrid(
                CoarseGridYaml + "\nseeker_acquisition_range_m: 1500.0\nseeker_track_velocity_bias_mps: [20.0, -8.0, 2.0]\nseeker_track_velocity_bias_oscillation_rad_per_s: 3.141592653589793\n");
            Assert.Equal(Math.PI, seekerVelBiasOscGrid.SeekerTrackVelocityBiasOscillationRadPerS, 12);
            byte[] seekerVelBiasOscPack = DlzBaker.Bake(assets, "ord.simdef", "air.simdef", seekerVelBiasOscGrid, parallel: false);
            File.WriteAllBytes(Path.Combine(tempDir, "dlz.simdef"), seekerVelBiasOscPack);
            DlzRangeBracket seekerVelBiasOscHeadOn = SimDef.LoadDirectory(tempDir, PackFiles).DlzTables["dlz.simdef"].Evaluate(5000.0, 1.2, 5000.0, 0.8, 0.0);
            Assert.True(seekerVelBiasOscHeadOn.RMaxM != seekerVelBiasHeadOn.RMaxM || seekerVelBiasOscHeadOn.RNeM != seekerVelBiasHeadOn.RNeM,
                "Expected cosinusoidally modulated active-seeker velocity bias inside a finite acquisition gate to change the DLZ envelope versus the equal-amplitude constant bias.");

            // B76: phase offset in the scalar deterministic additive-bias modulation,
            // cos(omega*t + phase), allowing sine-like or initially reversed bias without
            // changing the fixed world-frame vector or any stochastic/correlated term.
            Assert.Equal(0.0, legacyGrid.DatalinkTrackVelocityBiasOscillationPhaseRad);
            Assert.Equal(0.0, legacyGrid.SeekerTrackVelocityBiasOscillationPhaseRad);
            Vec3d phaseZeroVel = decayCleanVel;
            TerminalLethality.ApplyDatalinkTrackVelocityBiasWithDecay(ref phaseZeroVel, decayBiasVel, 0.0, 0.0, Math.PI, Math.PI);
            Assert.Equal(new Vec3d(70.0, 30.0, 0.0), phaseZeroVel);
            Vec3d phaseOnePeriodVel = decayCleanVel;
            TerminalLethality.ApplyDatalinkTrackVelocityBiasWithDecay(ref phaseOnePeriodVel, decayBiasVel, 0.0, 1.0, Math.PI, Math.PI);
            Assert.Equal(new Vec3d(130.0, 10.0, 10.0), phaseOnePeriodVel);
            Vec3d phaseThreePiVel = decayCleanVel;
            TerminalLethality.ApplyDatalinkTrackVelocityBiasWithDecay(ref phaseThreePiVel, decayBiasVel, 0.0, 2.0, Math.PI, Math.PI);
            Assert.Equal(new Vec3d(70.0, 30.0, 0.0), phaseThreePiVel);
            Vec3d phaseDampedVel = decayCleanVel;
            TerminalLethality.ApplyDatalinkTrackVelocityBiasWithDecay(ref phaseDampedVel, decayBiasVel, Math.Log(2.0), 1.0, Math.PI, Math.PI);
            Assert.Equal(new Vec3d(115.0, 15.0, 7.5), phaseDampedVel);
            Vec3d negativeElapsedPhaseVel = decayCleanVel;
            TerminalLethality.ApplyDatalinkTrackVelocityBiasWithDecay(ref negativeElapsedPhaseVel, decayBiasVel, 0.0, -1.0, Math.PI, Math.PI);
            Assert.Equal(new Vec3d(70.0, 30.0, 0.0), negativeElapsedPhaseVel);
            Vec3d zeroFrequencyNegativePhaseVel = decayCleanVel;
            TerminalLethality.ApplyDatalinkTrackVelocityBiasWithDecay(ref zeroFrequencyNegativePhaseVel, decayBiasVel, 0.0, 3.0, 0.0, -Math.PI);
            Assert.Equal(new Vec3d(70.0, 30.0, 0.0), zeroFrequencyNegativePhaseVel);
            Vec3d zeroBiasPhaseVel = decayCleanVel;
            TerminalLethality.ApplyDatalinkTrackVelocityBiasWithDecay(ref zeroBiasPhaseVel, default, 0.0, 0.0, Math.PI, Math.PI);
            Assert.Equal(decayCleanVel, zeroBiasPhaseVel);
            Vec3d phaseSeekerZeroVel = decayCleanVel;
            TerminalLethality.ApplySeekerTrackVelocityBiasWithDecay(ref phaseSeekerZeroVel, decayBiasVel, 0.0, 0.0, Math.PI, Math.PI);
            Assert.Equal(new Vec3d(70.0, 30.0, 0.0), phaseSeekerZeroVel);
            Vec3d phaseSeekerDampedVel = decayCleanVel;
            TerminalLethality.ApplySeekerTrackVelocityBiasWithDecay(ref phaseSeekerDampedVel, decayBiasVel, Math.Log(2.0), 1.0, Math.PI, Math.PI);
            Assert.Equal(new Vec3d(115.0, 15.0, 7.5), phaseSeekerDampedVel);

            DlzGridConfig zeroDatalinkPhaseGrid = DlzBaker.ParseGrid(
                CoarseGridYaml + "\ndatalink_track_velocity_bias_mps: [30.0, -10.0, 5.0]\ndatalink_track_velocity_bias_oscillation_rad_per_s: 3.141592653589793\ndatalink_track_velocity_bias_oscillation_phase_rad: 0.0\n");
            Assert.Equal(0.0, zeroDatalinkPhaseGrid.DatalinkTrackVelocityBiasOscillationPhaseRad);
            byte[] zeroDatalinkPhasePack = DlzBaker.Bake(assets, "ord.simdef", "air.simdef", zeroDatalinkPhaseGrid, parallel: false);
            Assert.True(zeroDatalinkPhasePack.AsSpan().SequenceEqual(velBiasOscPack),
                "Zero datalink oscillation phase should reproduce the zero-phase B75 pack bytes exactly.");
            DlzGridConfig reversedDatalinkPhaseGrid = DlzBaker.ParseGrid(
                CoarseGridYaml + "\ndatalink_track_velocity_bias_mps: [30.0, -10.0, 5.0]\ndatalink_track_velocity_bias_oscillation_phase_rad: 3.141592653589793\n");
            Assert.Equal(Math.PI, reversedDatalinkPhaseGrid.DatalinkTrackVelocityBiasOscillationPhaseRad, 12);
            byte[] reversedDatalinkPhasePack = DlzBaker.Bake(assets, "ord.simdef", "air.simdef", reversedDatalinkPhaseGrid, parallel: false);
            File.WriteAllBytes(Path.Combine(tempDir, "dlz.simdef"), reversedDatalinkPhasePack);
            DlzRangeBracket reversedDatalinkPhaseHeadOn = SimDef.LoadDirectory(tempDir, PackFiles).DlzTables["dlz.simdef"].Evaluate(5000.0, 1.2, 5000.0, 0.8, 0.0);
            Assert.True(reversedDatalinkPhaseHeadOn.RMaxM != velBiasHeadOn.RMaxM || reversedDatalinkPhaseHeadOn.RNeM != velBiasHeadOn.RNeM,
                "Expected pi-phase reversed deterministic datalink velocity bias to change the DLZ envelope versus the equal-amplitude zero-phase constant bias.");
            DlzGridConfig negativeDatalinkPhaseGrid = DlzBaker.ParseGrid(
                CoarseGridYaml + "\ndatalink_track_velocity_bias_mps: [30.0, -10.0, 5.0]\ndatalink_track_velocity_bias_oscillation_phase_rad: -3.141592653589793\n");
            Assert.Equal(-Math.PI, negativeDatalinkPhaseGrid.DatalinkTrackVelocityBiasOscillationPhaseRad, 12);

            DlzGridConfig zeroSeekerPhaseGrid = DlzBaker.ParseGrid(
                CoarseGridYaml + "\nseeker_acquisition_range_m: 1500.0\nseeker_track_velocity_bias_mps: [20.0, -8.0, 2.0]\nseeker_track_velocity_bias_oscillation_rad_per_s: 3.141592653589793\nseeker_track_velocity_bias_oscillation_phase_rad: 0.0\n");
            Assert.Equal(0.0, zeroSeekerPhaseGrid.SeekerTrackVelocityBiasOscillationPhaseRad);
            byte[] zeroSeekerPhasePack = DlzBaker.Bake(assets, "ord.simdef", "air.simdef", zeroSeekerPhaseGrid, parallel: false);
            Assert.True(zeroSeekerPhasePack.AsSpan().SequenceEqual(seekerVelBiasOscPack),
                "Zero seeker oscillation phase should reproduce the zero-phase B75 pack bytes exactly.");
            DlzGridConfig reversedSeekerPhaseNoGateGrid = DlzBaker.ParseGrid(
                CoarseGridYaml + "\nseeker_track_velocity_bias_mps: [20.0, -8.0, 2.0]\nseeker_track_velocity_bias_oscillation_phase_rad: 3.141592653589793\n");
            Assert.Equal(Math.PI, reversedSeekerPhaseNoGateGrid.SeekerTrackVelocityBiasOscillationPhaseRad, 12);
            byte[] reversedSeekerPhaseNoGatePack = DlzBaker.Bake(assets, "ord.simdef", "air.simdef", reversedSeekerPhaseNoGateGrid, parallel: false);
            Assert.True(reversedSeekerPhaseNoGatePack.AsSpan().SequenceEqual(legacyPack),
                "Positive seeker oscillation phase without a finite acquisition gate should reproduce legacy pack bytes exactly (seeker never activates).");
            DlzGridConfig reversedSeekerPhaseGrid = DlzBaker.ParseGrid(
                CoarseGridYaml + "\nseeker_acquisition_range_m: 1500.0\nseeker_track_velocity_bias_mps: [20.0, -8.0, 2.0]\nseeker_track_velocity_bias_oscillation_phase_rad: 3.141592653589793\n");
            Assert.Equal(Math.PI, reversedSeekerPhaseGrid.SeekerTrackVelocityBiasOscillationPhaseRad, 12);
            byte[] reversedSeekerPhasePack = DlzBaker.Bake(assets, "ord.simdef", "air.simdef", reversedSeekerPhaseGrid, parallel: false);
            File.WriteAllBytes(Path.Combine(tempDir, "dlz.simdef"), reversedSeekerPhasePack);
            DlzRangeBracket reversedSeekerPhaseHeadOn = SimDef.LoadDirectory(tempDir, PackFiles).DlzTables["dlz.simdef"].Evaluate(5000.0, 1.2, 5000.0, 0.8, 0.0);
            Assert.True(reversedSeekerPhaseHeadOn.RMaxM != seekerVelBiasHeadOn.RMaxM || reversedSeekerPhaseHeadOn.RNeM != seekerVelBiasHeadOn.RNeM,
                "Expected pi-phase reversed deterministic active-seeker velocity bias inside a finite acquisition gate to change the DLZ envelope versus the equal-amplitude zero-phase constant bias.");
            DlzGridConfig negativeSeekerPhaseGrid = DlzBaker.ParseGrid(
                CoarseGridYaml + "\nseeker_track_velocity_bias_mps: [20.0, -8.0, 2.0]\nseeker_track_velocity_bias_oscillation_phase_rad: -3.141592653589793\n");
            Assert.Equal(-Math.PI, negativeSeekerPhaseGrid.SeekerTrackVelocityBiasOscillationPhaseRad, 12);

            // B77: bounded deterministic oscillatory multiplicative velocity scale error:
            // polynomial factor * (1 + amplitude*sin(omega*t)), amplitude in [0,1].
            // Unit amplitude at sin=-1 gives a nonnegative zero factor; it never reverses velocity.
            Assert.Equal(0.0, legacyGrid.DatalinkTrackVelocityScaleErrorOscillationAmplitude);
            Assert.Equal(0.0, legacyGrid.SeekerTrackVelocityScaleErrorOscillationAmplitude);
            Assert.Equal(0.0, legacyGrid.DatalinkTrackVelocityScaleErrorOscillationRadPerS);
            Assert.Equal(0.0, legacyGrid.SeekerTrackVelocityScaleErrorOscillationRadPerS);
            Vec3d scaleOscPeakDl = decayCleanVel;
            TerminalLethality.ApplyDatalinkTrackVelocityScaleError(ref scaleOscPeakDl, 0.0, elapsedS: 1.0, oscillationAmplitude: 0.5, oscillationRadPerS: Math.PI * 0.5);
            Assert.Equal(new Vec3d(150.0, 30.0, 7.5), scaleOscPeakDl);
            Vec3d scaleOscTroughDl = decayCleanVel;
            TerminalLethality.ApplyDatalinkTrackVelocityScaleError(ref scaleOscTroughDl, 0.0, elapsedS: 1.0, oscillationAmplitude: 0.25, oscillationRadPerS: Math.PI * 1.5);
            Assert.Equal(new Vec3d(75.0, 15.0, 3.75), scaleOscTroughDl);
            Vec3d scaleOscUnitAmpDl = decayCleanVel;
            TerminalLethality.ApplyDatalinkTrackVelocityScaleError(ref scaleOscUnitAmpDl, 0.0, elapsedS: 1.0, oscillationAmplitude: 1.0, oscillationRadPerS: Math.PI * 1.5);
            Assert.Equal(default(Vec3d), scaleOscUnitAmpDl);
            Vec3d scaleOscZeroFreqDl = decayCleanVel;
            TerminalLethality.ApplyDatalinkTrackVelocityScaleError(ref scaleOscZeroFreqDl, 0.0, elapsedS: 1.0, oscillationAmplitude: 0.5, oscillationRadPerS: 0.0);
            Assert.Equal(decayCleanVel, scaleOscZeroFreqDl);
            Vec3d scaleOscExtremeFreqZeroAmpDl = decayCleanVel;
            TerminalLethality.ApplyDatalinkTrackVelocityScaleError(ref scaleOscExtremeFreqZeroAmpDl, 0.0, elapsedS: 2.0, oscillationAmplitude: 0.0, oscillationRadPerS: 1.0e308);
            Assert.Equal(decayCleanVel, scaleOscExtremeFreqZeroAmpDl);
            Vec3d scaleOscOverflowPhaseDl = decayCleanVel;
            TerminalLethality.ApplyDatalinkTrackVelocityScaleError(ref scaleOscOverflowPhaseDl, 0.0, elapsedS: 2.0, oscillationAmplitude: 0.5, oscillationRadPerS: 1.0e308);
            Assert.Equal(decayCleanVel, scaleOscOverflowPhaseDl);
            Vec3d scaleOscOverflowWithPolynomialDl = decayCleanVel;
            TerminalLethality.ApplyDatalinkTrackVelocityScaleError(ref scaleOscOverflowWithPolynomialDl, 0.25, elapsedS: 2.0, oscillationAmplitude: 0.5, oscillationRadPerS: 1.0e308);
            Assert.Equal(new Vec3d(125.0, 25.0, 6.25), scaleOscOverflowWithPolynomialDl);
            Vec3d scaleOscZeroElapsedDl = decayCleanVel;
            TerminalLethality.ApplyDatalinkTrackVelocityScaleError(ref scaleOscZeroElapsedDl, 0.0, elapsedS: 0.0, oscillationAmplitude: 0.5, oscillationRadPerS: Math.PI * 0.5);
            Assert.Equal(decayCleanVel, scaleOscZeroElapsedDl);
            Vec3d scaleOscNegativeElapsedDl = decayCleanVel;
            TerminalLethality.ApplyDatalinkTrackVelocityScaleError(ref scaleOscNegativeElapsedDl, 0.0, elapsedS: -1.0, oscillationAmplitude: 0.5, oscillationRadPerS: Math.PI * 0.5);
            Assert.Equal(decayCleanVel, scaleOscNegativeElapsedDl);
            Vec3d scaleOscCombinedDl = decayCleanVel;
            TerminalLethality.ApplyDatalinkTrackVelocityScaleError(ref scaleOscCombinedDl, 0.25, elapsedS: 1.0, oscillationAmplitude: 0.5, oscillationRadPerS: Math.PI * 0.5);
            Assert.Equal(new Vec3d(187.5, 37.5, 9.375), scaleOscCombinedDl);
            Vec3d scaleOscPeakSeeker = decayCleanVel;
            TerminalLethality.ApplySeekerTrackVelocityScaleError(ref scaleOscPeakSeeker, 0.0, elapsedS: 1.0, oscillationAmplitude: 0.5, oscillationRadPerS: Math.PI * 0.5);
            Assert.Equal(new Vec3d(150.0, 30.0, 7.5), scaleOscPeakSeeker);
            Vec3d scaleOscTroughSeeker = decayCleanVel;
            TerminalLethality.ApplySeekerTrackVelocityScaleError(ref scaleOscTroughSeeker, 0.0, elapsedS: 1.0, oscillationAmplitude: 0.25, oscillationRadPerS: Math.PI * 1.5);
            Assert.Equal(new Vec3d(75.0, 15.0, 3.75), scaleOscTroughSeeker);
            Vec3d scaleOscZeroFreqSeeker = decayCleanVel;
            TerminalLethality.ApplySeekerTrackVelocityScaleError(ref scaleOscZeroFreqSeeker, 0.0, elapsedS: 1.0, oscillationAmplitude: 0.5, oscillationRadPerS: 0.0);
            Assert.Equal(decayCleanVel, scaleOscZeroFreqSeeker);
            Vec3d scaleOscOverflowPhaseSeeker = decayCleanVel;
            TerminalLethality.ApplySeekerTrackVelocityScaleError(ref scaleOscOverflowPhaseSeeker, 0.0, elapsedS: 2.0, oscillationAmplitude: 0.5, oscillationRadPerS: 1.0e308);
            Assert.Equal(decayCleanVel, scaleOscOverflowPhaseSeeker);

            DlzGridConfig zeroDatalinkScaleOscAmpGrid = DlzBaker.ParseGrid(
                CoarseGridYaml + "\ndatalink_track_velocity_scale_error_oscillation_amplitude: 0.0\ndatalink_track_velocity_scale_error_oscillation_rad_per_s: 1.5707963267948966\n");
            byte[] zeroDatalinkScaleOscAmpPack = DlzBaker.Bake(assets, "ord.simdef", "air.simdef", zeroDatalinkScaleOscAmpGrid, parallel: false);
            Assert.True(zeroDatalinkScaleOscAmpPack.AsSpan().SequenceEqual(legacyPack),
                "Zero datalink oscillatory scale-error amplitude should reproduce legacy full pack bytes exactly.");
            DlzGridConfig zeroDatalinkScaleOscFreqGrid = DlzBaker.ParseGrid(
                CoarseGridYaml + "\ndatalink_track_velocity_scale_error_oscillation_amplitude: 0.5\ndatalink_track_velocity_scale_error_oscillation_rad_per_s: 0.0\n");
            byte[] zeroDatalinkScaleOscFreqPack = DlzBaker.Bake(assets, "ord.simdef", "air.simdef", zeroDatalinkScaleOscFreqGrid, parallel: false);
            Assert.True(zeroDatalinkScaleOscFreqPack.AsSpan().SequenceEqual(legacyPack),
                "Zero datalink oscillatory scale-error angular frequency should reproduce legacy full pack bytes exactly (sin(0)=0).");
            DlzGridConfig datalinkScaleOscGrid = DlzBaker.ParseGrid(
                CoarseGridYaml + "\ndatalink_track_velocity_scale_error_oscillation_amplitude: 0.5\ndatalink_track_velocity_scale_error_oscillation_rad_per_s: 1.5707963267948966\n");
            Assert.Equal(0.5, datalinkScaleOscGrid.DatalinkTrackVelocityScaleErrorOscillationAmplitude);
            Assert.Equal(Math.PI * 0.5, datalinkScaleOscGrid.DatalinkTrackVelocityScaleErrorOscillationRadPerS, 12);
            byte[] datalinkScaleOscPack = DlzBaker.Bake(assets, "ord.simdef", "air.simdef", datalinkScaleOscGrid, parallel: false);
            File.WriteAllBytes(Path.Combine(tempDir, "dlz.simdef"), datalinkScaleOscPack);
            DlzRangeBracket datalinkScaleOscHeadOn = SimDef.LoadDirectory(tempDir, PackFiles).DlzTables["dlz.simdef"].Evaluate(5000.0, 1.2, 5000.0, 0.8, 0.0);
            Assert.True(datalinkScaleOscHeadOn.RMaxM != legacyHeadOn.RMaxM || datalinkScaleOscHeadOn.RNeM != legacyHeadOn.RNeM,
                "Expected deterministic oscillatory multiplicative datalink velocity scale error to change the DLZ envelope versus legacy.");

            DlzGridConfig seekerScaleOscNoGateGrid = DlzBaker.ParseGrid(
                CoarseGridYaml + "\nseeker_track_velocity_scale_error_oscillation_amplitude: 0.5\nseeker_track_velocity_scale_error_oscillation_rad_per_s: 1.5707963267948966\n");
            byte[] seekerScaleOscNoGatePack = DlzBaker.Bake(assets, "ord.simdef", "air.simdef", seekerScaleOscNoGateGrid, parallel: false);
            Assert.True(seekerScaleOscNoGatePack.AsSpan().SequenceEqual(legacyPack),
                "Positive seeker oscillatory scale-error amplitude and frequency without a finite acquisition gate should reproduce legacy pack bytes exactly (seeker never activates).");
            DlzGridConfig seekerScaleOscGrid = DlzBaker.ParseGrid(
                CoarseGridYaml + "\nseeker_acquisition_range_m: 1500.0\nseeker_track_velocity_scale_error_oscillation_amplitude: 0.5\nseeker_track_velocity_scale_error_oscillation_rad_per_s: 1.5707963267948966\n");
            Assert.Equal(0.5, seekerScaleOscGrid.SeekerTrackVelocityScaleErrorOscillationAmplitude);
            Assert.Equal(Math.PI * 0.5, seekerScaleOscGrid.SeekerTrackVelocityScaleErrorOscillationRadPerS, 12);
            byte[] seekerScaleOscPack = DlzBaker.Bake(assets, "ord.simdef", "air.simdef", seekerScaleOscGrid, parallel: false);
            File.WriteAllBytes(Path.Combine(tempDir, "dlz.simdef"), seekerScaleOscPack);
            DlzRangeBracket seekerScaleOscHeadOn = SimDef.LoadDirectory(tempDir, PackFiles).DlzTables["dlz.simdef"].Evaluate(5000.0, 1.2, 5000.0, 0.8, 0.0);
            Assert.True(seekerScaleOscHeadOn.RMaxM != legacyHeadOn.RMaxM || seekerScaleOscHeadOn.RNeM != legacyHeadOn.RNeM,
                "Expected deterministic oscillatory multiplicative active-seeker velocity scale error inside a finite acquisition gate to change the DLZ envelope versus legacy.");
            DlzGridConfig unitSeekerScaleOscGrid = DlzBaker.ParseGrid(
                CoarseGridYaml + "\nseeker_track_velocity_scale_error_oscillation_amplitude: 1.0\nseeker_track_velocity_scale_error_oscillation_rad_per_s: 1.5707963267948966\n");
            Assert.Equal(1.0, unitSeekerScaleOscGrid.SeekerTrackVelocityScaleErrorOscillationAmplitude);
            Assert.Equal(1.0, DlzBaker.ParseGrid(CoarseGridYaml + "\ndatalink_track_velocity_scale_error_oscillation_amplitude: 1.0\n").DatalinkTrackVelocityScaleErrorOscillationAmplitude);

            // Shot-correlated datalink cue position bias: one random world-frame bias draw per
            // shot/flyout held constant on every non-seeker tick (perfectly correlated over time).
            // Zero sigma is an exact no-op with no RNG advance; positive sigma uses three draws.
            Assert.Equal(0.0, legacyGrid.DatalinkTrackCorrelatedBiasSigmaM);
            var corrRngZero = Xoroshiro128Plus.FromSeed(1234UL);
            var corrRngReference = Xoroshiro128Plus.FromSeed(1234UL);
            Vec3d zeroCorrBias = TerminalLethality.DrawDatalinkTrackCorrelatedBias(0.0, ref corrRngZero);
            Assert.Equal(default, zeroCorrBias);
            Assert.Equal(corrRngReference.NextUInt64(), corrRngZero.NextUInt64());
            var corrRngA = Xoroshiro128Plus.FromSeed(1234UL);
            var corrRngB = Xoroshiro128Plus.FromSeed(1234UL);
            var corrRngThree = Xoroshiro128Plus.FromSeed(1234UL);
            Vec3d corrBiasA = TerminalLethality.DrawDatalinkTrackCorrelatedBias(50.0, ref corrRngA);
            Vec3d corrBiasB = TerminalLethality.DrawDatalinkTrackCorrelatedBias(50.0, ref corrRngB);
            Assert.Equal(corrBiasA, corrBiasB);
            Assert.NotEqual(default, corrBiasA);
            double corrBoundM = Math.Sqrt(3.0) * 50.0 + 1e-9;
            Assert.True(Math.Abs(corrBiasA.X) <= corrBoundM);
            Assert.True(Math.Abs(corrBiasA.Y) <= corrBoundM);
            Assert.True(Math.Abs(corrBiasA.Z) <= corrBoundM);
            corrRngThree.NextUInt64();
            corrRngThree.NextUInt64();
            corrRngThree.NextUInt64();
            Assert.Equal(corrRngThree.NextUInt64(), corrRngA.NextUInt64());

            DlzGridConfig zeroCorrBiasGrid = DlzBaker.ParseGrid(CoarseGridYaml + "\ndatalink_track_correlated_bias_sigma_m: 0.0\n");
            Assert.Equal(0.0, zeroCorrBiasGrid.DatalinkTrackCorrelatedBiasSigmaM);
            byte[] zeroCorrBiasPack = DlzBaker.Bake(assets, "ord.simdef", "air.simdef", zeroCorrBiasGrid, parallel: false);
            File.WriteAllBytes(Path.Combine(tempDir, "dlz.simdef"), zeroCorrBiasPack);
            DlzRangeBracket zeroCorrBiasHeadOn = SimDef.LoadDirectory(tempDir, PackFiles).DlzTables["dlz.simdef"].Evaluate(5000.0, 1.2, 5000.0, 0.8, 0.0);
            Assert.Equal(legacyHeadOn.RMaxM, zeroCorrBiasHeadOn.RMaxM);
            Assert.Equal(legacyHeadOn.RNeM, zeroCorrBiasHeadOn.RNeM);
            DlzGridConfig corrBiasGrid = DlzBaker.ParseGrid(CoarseGridYaml + "\ndatalink_track_correlated_bias_sigma_m: 50.0\n");
            Assert.Equal(50.0, corrBiasGrid.DatalinkTrackCorrelatedBiasSigmaM, 12);
            byte[] corrBiasPackA = DlzBaker.Bake(assets, "ord.simdef", "air.simdef", corrBiasGrid, parallel: false);
            byte[] corrBiasPackB = DlzBaker.Bake(assets, "ord.simdef", "air.simdef", corrBiasGrid, parallel: false);
            Assert.True(corrBiasPackA.AsSpan().SequenceEqual(corrBiasPackB), "Correlated-bias DLZ bake should be deterministic for fixed cell seeds.");
            File.WriteAllBytes(Path.Combine(tempDir, "dlz.simdef"), corrBiasPackA);
            DlzRangeBracket corrBiasHeadOn = SimDef.LoadDirectory(tempDir, PackFiles).DlzTables["dlz.simdef"].Evaluate(5000.0, 1.2, 5000.0, 0.8, 0.0);
            Assert.True(corrBiasHeadOn.RMaxM != legacyHeadOn.RMaxM || corrBiasHeadOn.RNeM != legacyHeadOn.RNeM,
                "Expected shot-correlated random datalink cue position bias to change the DLZ envelope versus the legacy zero bias.");

            // Colored (first-order autoregressive) datalink cue position noise: stationary variance
            // sigma^2 per axis, lag-m correlation exp(-m*dt/tau), uniform innovations via the
            // same kernel. Zero sigma is an exact no-op that consumes no RNG.
            Assert.Equal(0.0, legacyGrid.DatalinkTrackColoredNoiseSigmaM);
            Assert.Equal(1.0, legacyGrid.DatalinkTrackColoredNoiseTauS);
            var coloredRngZero = Xoroshiro128Plus.FromSeed(4321UL);
            var coloredRngReference = Xoroshiro128Plus.FromSeed(4321UL);
            Vec3d zeroColoredNoise = TerminalLethality.AdvanceDatalinkTrackColoredNoise(
                new Vec3d(100.0, -50.0, 20.0), 0.0, 0.5, 1.0 / 120.0, ref coloredRngZero);
            Assert.Equal(default, zeroColoredNoise);
            Assert.Equal(coloredRngReference.NextUInt64(), coloredRngZero.NextUInt64());

            var coloredRngStep = Xoroshiro128Plus.FromSeed(555UL);
            var coloredRngStepReference = Xoroshiro128Plus.FromSeed(555UL);
            Vec3d coloredStepped = TerminalLethality.AdvanceDatalinkTrackColoredNoise(
                new Vec3d(10.0, 20.0, 30.0), 25.0, 0.5, 1.0 / 120.0, ref coloredRngStep);
            Assert.NotEqual(new Vec3d(10.0, 20.0, 30.0), coloredStepped);
            double coloredStepBoundM = Math.Sqrt(3.0) * 25.0 + 1e-9;
            Assert.True(Math.Abs(coloredStepped.X) <= coloredStepBoundM);
            Assert.True(Math.Abs(coloredStepped.Y) <= coloredStepBoundM);
            Assert.True(Math.Abs(coloredStepped.Z) <= coloredStepBoundM);
            coloredRngStepReference.NextUInt64();
            coloredRngStepReference.NextUInt64();
            coloredRngStepReference.NextUInt64();
            Assert.Equal(coloredRngStepReference.NextUInt64(), coloredRngStep.NextUInt64());

            var coloredRngLongTau = Xoroshiro128Plus.FromSeed(556UL);
            Vec3d coloredLongTau = TerminalLethality.AdvanceDatalinkTrackColoredNoise(
                new Vec3d(10.0, 0.0, 0.0), 25.0, 1.0e9, 1.0 / 120.0, ref coloredRngLongTau);
            Assert.True(Math.Abs(coloredLongTau.X - 10.0) < 1e-3);
            Assert.True(Math.Abs(coloredLongTau.Y) < 1e-3);
            Assert.True(Math.Abs(coloredLongTau.Z) < 1e-3);
            var coloredRngShortTau = Xoroshiro128Plus.FromSeed(557UL);
            Vec3d coloredShortTau = TerminalLethality.AdvanceDatalinkTrackColoredNoise(
                new Vec3d(1000.0, -1000.0, 1000.0), 25.0, 1.0e-9, 1.0 / 120.0, ref coloredRngShortTau);
            Assert.True(Math.Abs(coloredShortTau.X) <= coloredStepBoundM);
            Assert.True(Math.Abs(coloredShortTau.Y) <= coloredStepBoundM);
            Assert.True(Math.Abs(coloredShortTau.Z) <= coloredStepBoundM);
            Assert.NotEqual(new Vec3d(1000.0, -1000.0, 1000.0), coloredShortTau);

            var coloredRngA = Xoroshiro128Plus.FromSeed(558UL);
            var coloredRngB = Xoroshiro128Plus.FromSeed(558UL);
            Vec3d coloredStateA = TerminalLethality.DrawDatalinkTrackCorrelatedBias(50.0, ref coloredRngA);
            Vec3d coloredStateB = TerminalLethality.DrawDatalinkTrackCorrelatedBias(50.0, ref coloredRngB);
            Assert.Equal(coloredStateA, coloredStateB);
            bool coloredChanged = false;
            double coloredSumSqX = 0.0;
            double coloredSumSqY = 0.0;
            double coloredSumSqZ = 0.0;
            const int coloredSamples = 4096;
            for (int k = 0; k < coloredSamples; k++)
            {
                Vec3d coloredPrevious = coloredStateA;
                coloredStateA = TerminalLethality.AdvanceDatalinkTrackColoredNoise(
                    coloredStateA, 50.0, 0.5, 1.0 / 120.0, ref coloredRngA);
                coloredStateB = TerminalLethality.AdvanceDatalinkTrackColoredNoise(
                    coloredStateB, 50.0, 0.5, 1.0 / 120.0, ref coloredRngB);
                Assert.Equal(coloredStateA, coloredStateB);
                if (!coloredStateA.Equals(coloredPrevious))
                {
                    coloredChanged = true;
                }

                coloredSumSqX += coloredStateA.X * coloredStateA.X;
                coloredSumSqY += coloredStateA.Y * coloredStateA.Y;
                coloredSumSqZ += coloredStateA.Z * coloredStateA.Z;
            }

            Assert.True(coloredChanged);
            const double coloredStationaryVariance = 50.0 * 50.0;
            Assert.True(coloredSumSqX / coloredSamples > 0.5 * coloredStationaryVariance && coloredSumSqX / coloredSamples < 1.6 * coloredStationaryVariance);
            Assert.True(coloredSumSqY / coloredSamples > 0.5 * coloredStationaryVariance && coloredSumSqY / coloredSamples < 1.6 * coloredStationaryVariance);
            Assert.True(coloredSumSqZ / coloredSamples > 0.5 * coloredStationaryVariance && coloredSumSqZ / coloredSamples < 1.6 * coloredStationaryVariance);

            DlzGridConfig zeroColoredGrid = DlzBaker.ParseGrid(CoarseGridYaml + "\ndatalink_track_colored_noise_sigma_m: 0.0\n");
            Assert.Equal(0.0, zeroColoredGrid.DatalinkTrackColoredNoiseSigmaM);
            Assert.Equal(1.0, zeroColoredGrid.DatalinkTrackColoredNoiseTauS);
            byte[] zeroColoredPack = DlzBaker.Bake(assets, "ord.simdef", "air.simdef", zeroColoredGrid, parallel: false);
            File.WriteAllBytes(Path.Combine(tempDir, "dlz.simdef"), zeroColoredPack);
            DlzRangeBracket zeroColoredHeadOn = SimDef.LoadDirectory(tempDir, PackFiles).DlzTables["dlz.simdef"].Evaluate(5000.0, 1.2, 5000.0, 0.8, 0.0);
            Assert.Equal(legacyHeadOn.RMaxM, zeroColoredHeadOn.RMaxM);
            Assert.Equal(legacyHeadOn.RNeM, zeroColoredHeadOn.RNeM);
            DlzGridConfig coloredGrid = DlzBaker.ParseGrid(
                CoarseGridYaml + "\ndatalink_track_colored_noise_sigma_m: 50.0\ndatalink_track_colored_noise_tau_s: 0.5\n");
            Assert.Equal(50.0, coloredGrid.DatalinkTrackColoredNoiseSigmaM, 12);
            Assert.Equal(0.5, coloredGrid.DatalinkTrackColoredNoiseTauS, 12);
            byte[] coloredPackA = DlzBaker.Bake(assets, "ord.simdef", "air.simdef", coloredGrid, parallel: false);
            byte[] coloredPackB = DlzBaker.Bake(assets, "ord.simdef", "air.simdef", coloredGrid, parallel: false);
            Assert.True(coloredPackA.AsSpan().SequenceEqual(coloredPackB), "Colored-noise DLZ bake should be deterministic for fixed cell seeds.");
            File.WriteAllBytes(Path.Combine(tempDir, "dlz.simdef"), coloredPackA);
            DlzRangeBracket coloredHeadOn = SimDef.LoadDirectory(tempDir, PackFiles).DlzTables["dlz.simdef"].Evaluate(5000.0, 1.2, 5000.0, 0.8, 0.0);
            Assert.True(coloredHeadOn.RMaxM != legacyHeadOn.RMaxM || coloredHeadOn.RNeM != legacyHeadOn.RNeM,
                "Expected colored datalink cue position noise to change the DLZ envelope versus the legacy zero-noise cue.");

            // Active-seeker colored (first-order autoregressive) track position noise uses the same
            // variance-stationary AR(1) kernel, applied only on seeker-locked ticks; zero sigma no RNG.
            Assert.Equal(0.0, legacyGrid.SeekerTrackColoredNoiseSigmaM);
            Assert.Equal(1.0, legacyGrid.SeekerTrackColoredNoiseTauS);
            var seekerColoredRngZero = Xoroshiro128Plus.FromSeed(6001UL);
            var seekerColoredRngReference = Xoroshiro128Plus.FromSeed(6001UL);
            Vec3d zeroSeekerColoredNoise = TerminalLethality.AdvanceSeekerTrackColoredNoise(
                new Vec3d(10.0, 20.0, 30.0), 0.0, 0.5, 1.0 / 120.0, ref seekerColoredRngZero);
            Assert.Equal(default, zeroSeekerColoredNoise);
            Assert.Equal(seekerColoredRngReference.NextUInt64(), seekerColoredRngZero.NextUInt64());

            var seekerColoredRngA = Xoroshiro128Plus.FromSeed(6002UL);
            var seekerColoredRngThree = Xoroshiro128Plus.FromSeed(6002UL);
            Vec3d seekerColoredStepped = TerminalLethality.AdvanceSeekerTrackColoredNoise(
                new Vec3d(10.0, 20.0, 30.0), 25.0, 0.5, 1.0 / 120.0, ref seekerColoredRngA);
            Assert.NotEqual(new Vec3d(10.0, 20.0, 30.0), seekerColoredStepped);
            double seekerColoredBoundM = Math.Sqrt(3.0) * 25.0 + 1e-9;
            Assert.True(Math.Abs(seekerColoredStepped.X) <= seekerColoredBoundM);
            Assert.True(Math.Abs(seekerColoredStepped.Y) <= seekerColoredBoundM);
            Assert.True(Math.Abs(seekerColoredStepped.Z) <= seekerColoredBoundM);
            seekerColoredRngThree.NextUInt64();
            seekerColoredRngThree.NextUInt64();
            seekerColoredRngThree.NextUInt64();
            Assert.Equal(seekerColoredRngThree.NextUInt64(), seekerColoredRngA.NextUInt64());

            var seekerColoredTrajRngA = Xoroshiro128Plus.FromSeed(6003UL);
            var seekerColoredTrajRngB = Xoroshiro128Plus.FromSeed(6003UL);
            Vec3d seekerColoredTrajA = TerminalLethality.DrawDatalinkTrackCorrelatedBias(50.0, ref seekerColoredTrajRngA);
            Vec3d seekerColoredTrajB = TerminalLethality.DrawDatalinkTrackCorrelatedBias(50.0, ref seekerColoredTrajRngB);
            Assert.Equal(seekerColoredTrajA, seekerColoredTrajB);
            Vec3d seekerColoredInitial = seekerColoredTrajA;
            bool seekerColoredChanged = false;
            for (int k = 0; k < 64; k++)
            {
                seekerColoredTrajA = TerminalLethality.AdvanceSeekerTrackColoredNoise(
                    seekerColoredTrajA, 50.0, 0.5, 1.0 / 120.0, ref seekerColoredTrajRngA);
                seekerColoredTrajB = TerminalLethality.AdvanceSeekerTrackColoredNoise(
                    seekerColoredTrajB, 50.0, 0.5, 1.0 / 120.0, ref seekerColoredTrajRngB);
                Assert.Equal(seekerColoredTrajA, seekerColoredTrajB);
                if (!seekerColoredTrajA.Equals(seekerColoredInitial))
                {
                    seekerColoredChanged = true;
                }
            }

            Assert.True(seekerColoredChanged);

            DlzGridConfig seekerColoredWithoutGateGrid = DlzBaker.ParseGrid(
                CoarseGridYaml + "\nseeker_track_colored_noise_sigma_m: 50.0\nseeker_track_colored_noise_tau_s: 0.5\n");
            Assert.Equal(50.0, seekerColoredWithoutGateGrid.SeekerTrackColoredNoiseSigmaM, 12);
            Assert.Equal(0.5, seekerColoredWithoutGateGrid.SeekerTrackColoredNoiseTauS, 12);
            byte[] seekerColoredWithoutGatePack = DlzBaker.Bake(assets, "ord.simdef", "air.simdef", seekerColoredWithoutGateGrid, parallel: false);
            File.WriteAllBytes(Path.Combine(tempDir, "dlz.simdef"), seekerColoredWithoutGatePack);
            DlzRangeBracket seekerColoredWithoutGateHeadOn = SimDef.LoadDirectory(tempDir, PackFiles).DlzTables["dlz.simdef"].Evaluate(5000.0, 1.2, 5000.0, 0.8, 0.0);
            Assert.Equal(legacyHeadOn.RMaxM, seekerColoredWithoutGateHeadOn.RMaxM);
            Assert.Equal(legacyHeadOn.RNeM, seekerColoredWithoutGateHeadOn.RNeM);
            DlzGridConfig seekerColoredGrid = DlzBaker.ParseGrid(
                CoarseGridYaml + "\nseeker_acquisition_range_m: 1500.0\nseeker_track_colored_noise_sigma_m: 50.0\nseeker_track_colored_noise_tau_s: 0.5\n");
            Assert.Equal(50.0, seekerColoredGrid.SeekerTrackColoredNoiseSigmaM, 12);
            Assert.Equal(0.5, seekerColoredGrid.SeekerTrackColoredNoiseTauS, 12);
            byte[] seekerColoredPackA = DlzBaker.Bake(assets, "ord.simdef", "air.simdef", seekerColoredGrid, parallel: false);
            byte[] seekerColoredPackB = DlzBaker.Bake(assets, "ord.simdef", "air.simdef", seekerColoredGrid, parallel: false);
            Assert.True(seekerColoredPackA.AsSpan().SequenceEqual(seekerColoredPackB), "Seeker colored-noise DLZ bake should be deterministic for fixed cell seeds.");
            File.WriteAllBytes(Path.Combine(tempDir, "dlz.simdef"), seekerColoredPackA);
            DlzRangeBracket seekerColoredHeadOn = SimDef.LoadDirectory(tempDir, PackFiles).DlzTables["dlz.simdef"].Evaluate(5000.0, 1.2, 5000.0, 0.8, 0.0);
            Assert.True(seekerColoredHeadOn.RMaxM != legacyHeadOn.RMaxM || seekerColoredHeadOn.RNeM != legacyHeadOn.RNeM,
                "Expected colored active-seeker track position noise inside a finite acquisition gate to change the DLZ envelope.");

            // B65: shot-correlated active-seeker track position bias. One random world-frame bias
            // vector is drawn lazily on the first active-seeker tick and held constant for the rest
            // of the shot/flyout (including across lock loss/reacquisition); zero sigma is an exact
            // no-op with no RNG advance, while positive sigma uses three draws. A shot with no
            // active-seeker tick never draws it, so positive sigma without a finite gate is legacy.
            Assert.Equal(0.0, legacyGrid.SeekerTrackCorrelatedBiasSigmaM);
            var seekerCorrRngZero = Xoroshiro128Plus.FromSeed(6501UL);
            var seekerCorrRngReference = Xoroshiro128Plus.FromSeed(6501UL);
            Vec3d zeroSeekerCorrBias = TerminalLethality.DrawSeekerTrackCorrelatedBias(0.0, ref seekerCorrRngZero);
            Assert.Equal(default, zeroSeekerCorrBias);
            Assert.Equal(seekerCorrRngReference.NextUInt64(), seekerCorrRngZero.NextUInt64());
            var seekerCorrRngA = Xoroshiro128Plus.FromSeed(6502UL);
            var seekerCorrRngB = Xoroshiro128Plus.FromSeed(6502UL);
            var seekerCorrRngThree = Xoroshiro128Plus.FromSeed(6502UL);
            Vec3d seekerCorrBiasA = TerminalLethality.DrawSeekerTrackCorrelatedBias(50.0, ref seekerCorrRngA);
            Vec3d seekerCorrBiasB = TerminalLethality.DrawSeekerTrackCorrelatedBias(50.0, ref seekerCorrRngB);
            Assert.Equal(seekerCorrBiasA, seekerCorrBiasB);
            Assert.NotEqual(default, seekerCorrBiasA);
            double seekerCorrBoundM = Math.Sqrt(3.0) * 50.0 + 1e-9;
            Assert.True(Math.Abs(seekerCorrBiasA.X) <= seekerCorrBoundM);
            Assert.True(Math.Abs(seekerCorrBiasA.Y) <= seekerCorrBoundM);
            Assert.True(Math.Abs(seekerCorrBiasA.Z) <= seekerCorrBoundM);
            seekerCorrRngThree.NextUInt64();
            seekerCorrRngThree.NextUInt64();
            seekerCorrRngThree.NextUInt64();
            Assert.Equal(seekerCorrRngThree.NextUInt64(), seekerCorrRngA.NextUInt64());

            DlzGridConfig seekerCorrWithoutGateGrid = DlzBaker.ParseGrid(
                CoarseGridYaml + "\nseeker_track_correlated_bias_sigma_m: 50.0\n");
            Assert.Equal(50.0, seekerCorrWithoutGateGrid.SeekerTrackCorrelatedBiasSigmaM, 12);
            byte[] seekerCorrWithoutGatePack = DlzBaker.Bake(assets, "ord.simdef", "air.simdef", seekerCorrWithoutGateGrid, parallel: false);
            File.WriteAllBytes(Path.Combine(tempDir, "dlz.simdef"), seekerCorrWithoutGatePack);
            DlzRangeBracket seekerCorrWithoutGateHeadOn = SimDef.LoadDirectory(tempDir, PackFiles).DlzTables["dlz.simdef"].Evaluate(5000.0, 1.2, 5000.0, 0.8, 0.0);
            Assert.Equal(legacyHeadOn.RMaxM, seekerCorrWithoutGateHeadOn.RMaxM);
            Assert.Equal(legacyHeadOn.RNeM, seekerCorrWithoutGateHeadOn.RNeM);
            DlzGridConfig seekerCorrGrid = DlzBaker.ParseGrid(
                CoarseGridYaml + "\nseeker_acquisition_range_m: 1500.0\nseeker_track_correlated_bias_sigma_m: 50.0\n");
            Assert.Equal(50.0, seekerCorrGrid.SeekerTrackCorrelatedBiasSigmaM, 12);
            byte[] seekerCorrPackA = DlzBaker.Bake(assets, "ord.simdef", "air.simdef", seekerCorrGrid, parallel: false);
            byte[] seekerCorrPackB = DlzBaker.Bake(assets, "ord.simdef", "air.simdef", seekerCorrGrid, parallel: false);
            Assert.True(seekerCorrPackA.AsSpan().SequenceEqual(seekerCorrPackB), "Seeker correlated-bias DLZ bake should be deterministic for fixed cell seeds.");
            File.WriteAllBytes(Path.Combine(tempDir, "dlz.simdef"), seekerCorrPackA);
            DlzRangeBracket seekerCorrHeadOn = SimDef.LoadDirectory(tempDir, PackFiles).DlzTables["dlz.simdef"].Evaluate(5000.0, 1.2, 5000.0, 0.8, 0.0);
            Assert.True(seekerCorrHeadOn.RMaxM != legacyHeadOn.RMaxM || seekerCorrHeadOn.RNeM != legacyHeadOn.RNeM,
                "Expected shot-correlated active-seeker track position bias inside a finite acquisition gate to change the DLZ envelope.");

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

            // B68: shot-correlated datalink cue velocity bias. One random world-frame velocity bias
            // vector is drawn per shot/flyout and held constant on every non-seeker tick; zero sigma
            // is an exact no-op with no RNG advance, while positive sigma uses three draws.
            Assert.Equal(0.0, legacyGrid.DatalinkTrackVelocityCorrelatedBiasSigmaMps);
            var velCorrRngZero = Xoroshiro128Plus.FromSeed(6801UL);
            var velCorrRngReference = Xoroshiro128Plus.FromSeed(6801UL);
            Vec3d zeroVelCorrBias = TerminalLethality.DrawDatalinkTrackVelocityCorrelatedBias(
                0.0, ref velCorrRngZero);
            Assert.Equal(default, zeroVelCorrBias);
            Assert.Equal(velCorrRngReference.NextUInt64(), velCorrRngZero.NextUInt64());
            var velCorrRngA = Xoroshiro128Plus.FromSeed(6802UL);
            var velCorrRngB = Xoroshiro128Plus.FromSeed(6802UL);
            var velCorrRngThree = Xoroshiro128Plus.FromSeed(6802UL);
            Vec3d velCorrBiasA = TerminalLethality.DrawDatalinkTrackVelocityCorrelatedBias(25.0, ref velCorrRngA);
            Vec3d velCorrBiasB = TerminalLethality.DrawDatalinkTrackVelocityCorrelatedBias(25.0, ref velCorrRngB);
            Assert.Equal(velCorrBiasA, velCorrBiasB);
            Assert.NotEqual(default, velCorrBiasA);
            double velCorrBoundMps = Math.Sqrt(3.0) * 25.0 + 1e-9;
            Assert.True(Math.Abs(velCorrBiasA.X) <= velCorrBoundMps);
            Assert.True(Math.Abs(velCorrBiasA.Y) <= velCorrBoundMps);
            Assert.True(Math.Abs(velCorrBiasA.Z) <= velCorrBoundMps);
            velCorrRngThree.NextUInt64();
            velCorrRngThree.NextUInt64();
            velCorrRngThree.NextUInt64();
            Assert.Equal(velCorrRngThree.NextUInt64(), velCorrRngA.NextUInt64());
            Vec3d corrShiftedCueVel = new Vec3d(210.0, 40.0, 0.0);
            TerminalLethality.ApplyDatalinkTrackVelocityBias(ref corrShiftedCueVel, velCorrBiasA);
            Assert.Equal(
                new Vec3d(210.0 + velCorrBiasA.X, 40.0 + velCorrBiasA.Y, velCorrBiasA.Z),
                corrShiftedCueVel);

            DlzGridConfig zeroVelCorrBiasGrid = DlzBaker.ParseGrid(
                CoarseGridYaml + "\ndatalink_track_velocity_correlated_bias_sigma_mps: 0.0\n");
            Assert.Equal(0.0, zeroVelCorrBiasGrid.DatalinkTrackVelocityCorrelatedBiasSigmaMps);
            byte[] zeroVelCorrBiasPack = DlzBaker.Bake(assets, "ord.simdef", "air.simdef", zeroVelCorrBiasGrid, parallel: false);
            Assert.True(zeroVelCorrBiasPack.AsSpan().SequenceEqual(legacyPack),
                "A zero velocity-correlated-bias sigma should reproduce legacy DLZ pack bytes exactly.");
            File.WriteAllBytes(Path.Combine(tempDir, "dlz.simdef"), zeroVelCorrBiasPack);
            DlzRangeBracket zeroVelCorrBiasHeadOn = SimDef.LoadDirectory(tempDir, PackFiles).DlzTables["dlz.simdef"].Evaluate(5000.0, 1.2, 5000.0, 0.8, 0.0);
            Assert.Equal(legacyHeadOn.RMaxM, zeroVelCorrBiasHeadOn.RMaxM);
            Assert.Equal(legacyHeadOn.RNeM, zeroVelCorrBiasHeadOn.RNeM);
            DlzGridConfig velCorrBiasGrid = DlzBaker.ParseGrid(
                CoarseGridYaml + "\ndatalink_track_velocity_correlated_bias_sigma_mps: 25.0\n");
            Assert.Equal(25.0, velCorrBiasGrid.DatalinkTrackVelocityCorrelatedBiasSigmaMps, 12);
            byte[] velCorrBiasPackA = DlzBaker.Bake(assets, "ord.simdef", "air.simdef", velCorrBiasGrid, parallel: false);
            byte[] velCorrBiasPackB = DlzBaker.Bake(assets, "ord.simdef", "air.simdef", velCorrBiasGrid, parallel: false);
            Assert.True(velCorrBiasPackA.AsSpan().SequenceEqual(velCorrBiasPackB),
                "Shot-correlated datalink velocity-bias DLZ bake should be deterministic for fixed cell seeds.");
            File.WriteAllBytes(Path.Combine(tempDir, "dlz.simdef"), velCorrBiasPackA);
            DlzRangeBracket velCorrBiasHeadOn = SimDef.LoadDirectory(tempDir, PackFiles).DlzTables["dlz.simdef"].Evaluate(5000.0, 1.2, 5000.0, 0.8, 0.0);
            Assert.True(velCorrBiasHeadOn.RMaxM != legacyHeadOn.RMaxM || velCorrBiasHeadOn.RNeM != legacyHeadOn.RNeM,
                "Expected shot-correlated random datalink cue velocity bias to change the DLZ envelope versus the legacy zero bias.");

            // B69: shot-correlated active-seeker track velocity bias. The random world-frame velocity
            // bias vector is drawn lazily on the first active-seeker tick and held for the rest of
            // the shot/flyout; zero sigma is an exact no-op with no RNG advance, and a shot with no
            // active-seeker tick never draws it, so positive sigma without a finite gate is legacy.
            Assert.Equal(0.0, legacyGrid.SeekerTrackVelocityCorrelatedBiasSigmaMps);
            var seekerVelCorrRngZero = Xoroshiro128Plus.FromSeed(6901UL);
            var seekerVelCorrRngReference = Xoroshiro128Plus.FromSeed(6901UL);
            Vec3d zeroSeekerVelCorrBias = TerminalLethality.DrawSeekerTrackVelocityCorrelatedBias(
                0.0, ref seekerVelCorrRngZero);
            Assert.Equal(default, zeroSeekerVelCorrBias);
            Assert.Equal(seekerVelCorrRngReference.NextUInt64(), seekerVelCorrRngZero.NextUInt64());
            var seekerVelCorrRngA = Xoroshiro128Plus.FromSeed(6902UL);
            var seekerVelCorrRngB = Xoroshiro128Plus.FromSeed(6902UL);
            var seekerVelCorrRngThree = Xoroshiro128Plus.FromSeed(6902UL);
            Vec3d seekerVelCorrBiasA = TerminalLethality.DrawSeekerTrackVelocityCorrelatedBias(
                25.0, ref seekerVelCorrRngA);
            Vec3d seekerVelCorrBiasB = TerminalLethality.DrawSeekerTrackVelocityCorrelatedBias(
                25.0, ref seekerVelCorrRngB);
            Assert.Equal(seekerVelCorrBiasA, seekerVelCorrBiasB);
            Assert.NotEqual(default, seekerVelCorrBiasA);
            double seekerVelCorrBoundMps = Math.Sqrt(3.0) * 25.0 + 1e-9;
            Assert.True(Math.Abs(seekerVelCorrBiasA.X) <= seekerVelCorrBoundMps);
            Assert.True(Math.Abs(seekerVelCorrBiasA.Y) <= seekerVelCorrBoundMps);
            Assert.True(Math.Abs(seekerVelCorrBiasA.Z) <= seekerVelCorrBoundMps);
            seekerVelCorrRngThree.NextUInt64();
            seekerVelCorrRngThree.NextUInt64();
            seekerVelCorrRngThree.NextUInt64();
            Assert.Equal(seekerVelCorrRngThree.NextUInt64(), seekerVelCorrRngA.NextUInt64());
            Vec3d corrShiftedSeekerVel = new Vec3d(210.0, 40.0, 0.0);
            TerminalLethality.ApplySeekerTrackVelocityBias(ref corrShiftedSeekerVel, seekerVelCorrBiasA);
            Assert.Equal(
                new Vec3d(210.0 + seekerVelCorrBiasA.X, 40.0 + seekerVelCorrBiasA.Y, seekerVelCorrBiasA.Z),
                corrShiftedSeekerVel);

            DlzGridConfig seekerVelCorrWithoutGateGrid = DlzBaker.ParseGrid(
                CoarseGridYaml + "\nseeker_track_velocity_correlated_bias_sigma_mps: 25.0\n");
            Assert.Equal(25.0, seekerVelCorrWithoutGateGrid.SeekerTrackVelocityCorrelatedBiasSigmaMps, 12);
            byte[] seekerVelCorrWithoutGatePack = DlzBaker.Bake(assets, "ord.simdef", "air.simdef", seekerVelCorrWithoutGateGrid, parallel: false);
            Assert.True(seekerVelCorrWithoutGatePack.AsSpan().SequenceEqual(legacyPack),
                "Positive seeker velocity-correlated-bias sigma without a finite acquisition gate should reproduce legacy pack bytes exactly (seeker never activates, no draw).");
            File.WriteAllBytes(Path.Combine(tempDir, "dlz.simdef"), seekerVelCorrWithoutGatePack);
            DlzRangeBracket seekerVelCorrWithoutGateHeadOn = SimDef.LoadDirectory(tempDir, PackFiles).DlzTables["dlz.simdef"].Evaluate(5000.0, 1.2, 5000.0, 0.8, 0.0);
            Assert.Equal(legacyHeadOn.RMaxM, seekerVelCorrWithoutGateHeadOn.RMaxM);
            Assert.Equal(legacyHeadOn.RNeM, seekerVelCorrWithoutGateHeadOn.RNeM);
            DlzGridConfig seekerVelCorrZeroGrid = DlzBaker.ParseGrid(
                CoarseGridYaml + "\nseeker_acquisition_range_m: 1500.0\nseeker_track_velocity_correlated_bias_sigma_mps: 0.0\n");
            Assert.Equal(0.0, seekerVelCorrZeroGrid.SeekerTrackVelocityCorrelatedBiasSigmaMps);
            byte[] seekerVelCorrZeroPack = DlzBaker.Bake(assets, "ord.simdef", "air.simdef", seekerVelCorrZeroGrid, parallel: false);
            File.WriteAllBytes(Path.Combine(tempDir, "dlz.simdef"), seekerVelCorrZeroPack);
            DlzRangeBracket seekerVelCorrZeroHeadOn = SimDef.LoadDirectory(tempDir, PackFiles).DlzTables["dlz.simdef"].Evaluate(5000.0, 1.2, 5000.0, 0.8, 0.0);
            Assert.Equal(legacyHeadOn.RMaxM, seekerVelCorrZeroHeadOn.RMaxM);
            Assert.Equal(legacyHeadOn.RNeM, seekerVelCorrZeroHeadOn.RNeM);
            DlzGridConfig seekerVelCorrGrid = DlzBaker.ParseGrid(
                CoarseGridYaml + "\nseeker_acquisition_range_m: 1500.0\nseeker_track_velocity_correlated_bias_sigma_mps: 25.0\n");
            Assert.Equal(25.0, seekerVelCorrGrid.SeekerTrackVelocityCorrelatedBiasSigmaMps, 12);
            byte[] seekerVelCorrPackA = DlzBaker.Bake(assets, "ord.simdef", "air.simdef", seekerVelCorrGrid, parallel: false);
            byte[] seekerVelCorrPackB = DlzBaker.Bake(assets, "ord.simdef", "air.simdef", seekerVelCorrGrid, parallel: false);
            Assert.True(seekerVelCorrPackA.AsSpan().SequenceEqual(seekerVelCorrPackB),
                "Seeker shot-correlated velocity-bias DLZ bake should be deterministic for fixed cell seeds.");
            File.WriteAllBytes(Path.Combine(tempDir, "dlz.simdef"), seekerVelCorrPackA);
            DlzRangeBracket seekerVelCorrHeadOn = SimDef.LoadDirectory(tempDir, PackFiles).DlzTables["dlz.simdef"].Evaluate(5000.0, 1.2, 5000.0, 0.8, 0.0);
            Assert.True(seekerVelCorrHeadOn.RMaxM != legacyHeadOn.RMaxM || seekerVelCorrHeadOn.RNeM != legacyHeadOn.RNeM,
                "Expected shot-correlated random active-seeker velocity bias inside a finite acquisition gate to change the DLZ envelope.");

            // B70: colored (first-order autoregressive) datalink cue velocity noise. Stationary
            // variance sigma^2 per axis, lag-m correlation exp(-m*dt/tau), uniform innovations via
            // the same kernel; zero sigma is an exact no-op that consumes no RNG.
            Assert.Equal(0.0, legacyGrid.DatalinkTrackVelocityColoredNoiseSigmaMps);
            Assert.Equal(1.0, legacyGrid.DatalinkTrackVelocityColoredNoiseTauS);
            var velColoredRngZero = Xoroshiro128Plus.FromSeed(7001UL);
            var velColoredRngReference = Xoroshiro128Plus.FromSeed(7001UL);
            Vec3d zeroVelColoredNoise = TerminalLethality.AdvanceDatalinkTrackVelocityColoredNoise(
                new Vec3d(100.0, -50.0, 20.0), 0.0, 0.5, 1.0 / 120.0, ref velColoredRngZero);
            Assert.Equal(default, zeroVelColoredNoise);
            Assert.Equal(velColoredRngReference.NextUInt64(), velColoredRngZero.NextUInt64());

            var velColoredRngStep = Xoroshiro128Plus.FromSeed(7002UL);
            var velColoredRngStepReference = Xoroshiro128Plus.FromSeed(7002UL);
            Vec3d velColoredStepped = TerminalLethality.AdvanceDatalinkTrackVelocityColoredNoise(
                new Vec3d(10.0, 20.0, 30.0), 25.0, 0.5, 1.0 / 120.0, ref velColoredRngStep);
            Assert.NotEqual(new Vec3d(10.0, 20.0, 30.0), velColoredStepped);
            double velColoredStepBoundMps = Math.Sqrt(3.0) * 25.0 + 1e-9;
            Assert.True(Math.Abs(velColoredStepped.X) <= velColoredStepBoundMps);
            Assert.True(Math.Abs(velColoredStepped.Y) <= velColoredStepBoundMps);
            Assert.True(Math.Abs(velColoredStepped.Z) <= velColoredStepBoundMps);
            velColoredRngStepReference.NextUInt64();
            velColoredRngStepReference.NextUInt64();
            velColoredRngStepReference.NextUInt64();
            Assert.Equal(velColoredRngStepReference.NextUInt64(), velColoredRngStep.NextUInt64());

            var velColoredRngLongTau = Xoroshiro128Plus.FromSeed(7003UL);
            Vec3d velColoredLongTau = TerminalLethality.AdvanceDatalinkTrackVelocityColoredNoise(
                new Vec3d(10.0, 0.0, 0.0), 25.0, 1.0e9, 1.0 / 120.0, ref velColoredRngLongTau);
            Assert.True(Math.Abs(velColoredLongTau.X - 10.0) < 1e-3);
            Assert.True(Math.Abs(velColoredLongTau.Y) < 1e-3);
            Assert.True(Math.Abs(velColoredLongTau.Z) < 1e-3);
            var velColoredRngShortTau = Xoroshiro128Plus.FromSeed(7004UL);
            Vec3d velColoredShortTau = TerminalLethality.AdvanceDatalinkTrackVelocityColoredNoise(
                new Vec3d(1000.0, -1000.0, 1000.0), 25.0, 1.0e-9, 1.0 / 120.0, ref velColoredRngShortTau);
            Assert.True(Math.Abs(velColoredShortTau.X) <= velColoredStepBoundMps);
            Assert.True(Math.Abs(velColoredShortTau.Y) <= velColoredStepBoundMps);
            Assert.True(Math.Abs(velColoredShortTau.Z) <= velColoredStepBoundMps);
            Assert.NotEqual(new Vec3d(1000.0, -1000.0, 1000.0), velColoredShortTau);

            var velColoredRngA = Xoroshiro128Plus.FromSeed(7005UL);
            var velColoredRngB = Xoroshiro128Plus.FromSeed(7005UL);
            Vec3d velColoredStateA = TerminalLethality.DrawDatalinkTrackVelocityCorrelatedBias(50.0, ref velColoredRngA);
            Vec3d velColoredStateB = TerminalLethality.DrawDatalinkTrackVelocityCorrelatedBias(50.0, ref velColoredRngB);
            Assert.Equal(velColoredStateA, velColoredStateB);
            bool velColoredChanged = false;
            double velColoredSumSqX = 0.0;
            double velColoredSumSqY = 0.0;
            double velColoredSumSqZ = 0.0;
            const int velColoredSamples = 4096;
            for (int k = 0; k < velColoredSamples; k++)
            {
                Vec3d velColoredPrevious = velColoredStateA;
                velColoredStateA = TerminalLethality.AdvanceDatalinkTrackVelocityColoredNoise(
                    velColoredStateA, 50.0, 0.5, 1.0 / 120.0, ref velColoredRngA);
                velColoredStateB = TerminalLethality.AdvanceDatalinkTrackVelocityColoredNoise(
                    velColoredStateB, 50.0, 0.5, 1.0 / 120.0, ref velColoredRngB);
                Assert.Equal(velColoredStateA, velColoredStateB);
                if (!velColoredStateA.Equals(velColoredPrevious))
                {
                    velColoredChanged = true;
                }

                velColoredSumSqX += velColoredStateA.X * velColoredStateA.X;
                velColoredSumSqY += velColoredStateA.Y * velColoredStateA.Y;
                velColoredSumSqZ += velColoredStateA.Z * velColoredStateA.Z;
            }

            Assert.True(velColoredChanged);
            const double velColoredStationaryVariance = 50.0 * 50.0;
            Assert.True(velColoredSumSqX / velColoredSamples > 0.5 * velColoredStationaryVariance && velColoredSumSqX / velColoredSamples < 1.6 * velColoredStationaryVariance);
            Assert.True(velColoredSumSqY / velColoredSamples > 0.5 * velColoredStationaryVariance && velColoredSumSqY / velColoredSamples < 1.6 * velColoredStationaryVariance);
            Assert.True(velColoredSumSqZ / velColoredSamples > 0.5 * velColoredStationaryVariance && velColoredSumSqZ / velColoredSamples < 1.6 * velColoredStationaryVariance);

            DlzGridConfig zeroVelColoredGrid = DlzBaker.ParseGrid(
                CoarseGridYaml + "\ndatalink_track_velocity_colored_noise_sigma_mps: 0.0\n");
            Assert.Equal(0.0, zeroVelColoredGrid.DatalinkTrackVelocityColoredNoiseSigmaMps);
            Assert.Equal(1.0, zeroVelColoredGrid.DatalinkTrackVelocityColoredNoiseTauS);
            byte[] zeroVelColoredPack = DlzBaker.Bake(assets, "ord.simdef", "air.simdef", zeroVelColoredGrid, parallel: false);
            Assert.True(zeroVelColoredPack.AsSpan().SequenceEqual(legacyPack),
                "Zero colored datalink velocity-noise sigma should reproduce legacy DLZ pack bytes exactly.");
            File.WriteAllBytes(Path.Combine(tempDir, "dlz.simdef"), zeroVelColoredPack);
            DlzRangeBracket zeroVelColoredHeadOn = SimDef.LoadDirectory(tempDir, PackFiles).DlzTables["dlz.simdef"].Evaluate(5000.0, 1.2, 5000.0, 0.8, 0.0);
            Assert.Equal(legacyHeadOn.RMaxM, zeroVelColoredHeadOn.RMaxM);
            Assert.Equal(legacyHeadOn.RNeM, zeroVelColoredHeadOn.RNeM);
            DlzGridConfig velColoredGrid = DlzBaker.ParseGrid(
                CoarseGridYaml + "\ndatalink_track_velocity_colored_noise_sigma_mps: 25.0\ndatalink_track_velocity_colored_noise_tau_s: 0.5\n");
            Assert.Equal(25.0, velColoredGrid.DatalinkTrackVelocityColoredNoiseSigmaMps, 12);
            Assert.Equal(0.5, velColoredGrid.DatalinkTrackVelocityColoredNoiseTauS, 12);
            byte[] velColoredPackA = DlzBaker.Bake(assets, "ord.simdef", "air.simdef", velColoredGrid, parallel: false);
            byte[] velColoredPackB = DlzBaker.Bake(assets, "ord.simdef", "air.simdef", velColoredGrid, parallel: false);
            Assert.True(velColoredPackA.AsSpan().SequenceEqual(velColoredPackB),
                "Colored velocity-noise DLZ bake should be deterministic for fixed cell seeds.");
            File.WriteAllBytes(Path.Combine(tempDir, "dlz.simdef"), velColoredPackA);
            DlzRangeBracket velColoredHeadOn = SimDef.LoadDirectory(tempDir, PackFiles).DlzTables["dlz.simdef"].Evaluate(5000.0, 1.2, 5000.0, 0.8, 0.0);
            Assert.True(velColoredHeadOn.RMaxM != legacyHeadOn.RMaxM || velColoredHeadOn.RNeM != legacyHeadOn.RNeM,
                "Expected colored datalink cue velocity noise to change the DLZ envelope versus the legacy noiseless cue velocity.");

            // B71: colored (first-order autoregressive) active-seeker track velocity noise uses the
            // same variance-stationary AR(1) kernel, initialized/advanced only on active-seeker ticks
            // and reset on non-seeker ticks; zero sigma consumes no RNG, and without a finite gate
            // positive sigma leaves legacy exact (seeker never activates, so no draw/state exists).
            Assert.Equal(0.0, legacyGrid.SeekerTrackVelocityColoredNoiseSigmaMps);
            Assert.Equal(1.0, legacyGrid.SeekerTrackVelocityColoredNoiseTauS);
            var seekerVelColoredRngZero = Xoroshiro128Plus.FromSeed(7101UL);
            var seekerVelColoredRngReference = Xoroshiro128Plus.FromSeed(7101UL);
            Vec3d zeroSeekerVelColoredNoise = TerminalLethality.AdvanceSeekerTrackVelocityColoredNoise(
                new Vec3d(10.0, 20.0, 30.0), 0.0, 0.5, 1.0 / 120.0, ref seekerVelColoredRngZero);
            Assert.Equal(default, zeroSeekerVelColoredNoise);
            Assert.Equal(seekerVelColoredRngReference.NextUInt64(), seekerVelColoredRngZero.NextUInt64());

            var seekerVelColoredRngStep = Xoroshiro128Plus.FromSeed(7102UL);
            var seekerVelColoredRngStepReference = Xoroshiro128Plus.FromSeed(7102UL);
            Vec3d seekerVelColoredStepped = TerminalLethality.AdvanceSeekerTrackVelocityColoredNoise(
                new Vec3d(10.0, 20.0, 30.0), 25.0, 0.5, 1.0 / 120.0, ref seekerVelColoredRngStep);
            Assert.NotEqual(new Vec3d(10.0, 20.0, 30.0), seekerVelColoredStepped);
            double seekerVelColoredStepBoundMps = Math.Sqrt(3.0) * 25.0 + 1e-9;
            Assert.True(Math.Abs(seekerVelColoredStepped.X) <= seekerVelColoredStepBoundMps);
            Assert.True(Math.Abs(seekerVelColoredStepped.Y) <= seekerVelColoredStepBoundMps);
            Assert.True(Math.Abs(seekerVelColoredStepped.Z) <= seekerVelColoredStepBoundMps);
            seekerVelColoredRngStepReference.NextUInt64();
            seekerVelColoredRngStepReference.NextUInt64();
            seekerVelColoredRngStepReference.NextUInt64();
            Assert.Equal(seekerVelColoredRngStepReference.NextUInt64(), seekerVelColoredRngStep.NextUInt64());

            var seekerVelColoredTrajRngA = Xoroshiro128Plus.FromSeed(7103UL);
            var seekerVelColoredTrajRngB = Xoroshiro128Plus.FromSeed(7103UL);
            Vec3d seekerVelColoredTrajA = TerminalLethality.DrawSeekerTrackVelocityCorrelatedBias(50.0, ref seekerVelColoredTrajRngA);
            Vec3d seekerVelColoredTrajB = TerminalLethality.DrawSeekerTrackVelocityCorrelatedBias(50.0, ref seekerVelColoredTrajRngB);
            Assert.Equal(seekerVelColoredTrajA, seekerVelColoredTrajB);
            Vec3d seekerVelColoredInitial = seekerVelColoredTrajA;
            bool seekerVelColoredChanged = false;
            for (int k = 0; k < 64; k++)
            {
                seekerVelColoredTrajA = TerminalLethality.AdvanceSeekerTrackVelocityColoredNoise(
                    seekerVelColoredTrajA, 50.0, 0.5, 1.0 / 120.0, ref seekerVelColoredTrajRngA);
                seekerVelColoredTrajB = TerminalLethality.AdvanceSeekerTrackVelocityColoredNoise(
                    seekerVelColoredTrajB, 50.0, 0.5, 1.0 / 120.0, ref seekerVelColoredTrajRngB);
                Assert.Equal(seekerVelColoredTrajA, seekerVelColoredTrajB);
                if (!seekerVelColoredTrajA.Equals(seekerVelColoredInitial))
                {
                    seekerVelColoredChanged = true;
                }
            }

            Assert.True(seekerVelColoredChanged);

            DlzGridConfig seekerVelColoredWithoutGateGrid = DlzBaker.ParseGrid(
                CoarseGridYaml + "\nseeker_track_velocity_colored_noise_sigma_mps: 50.0\nseeker_track_velocity_colored_noise_tau_s: 0.5\n");
            Assert.Equal(50.0, seekerVelColoredWithoutGateGrid.SeekerTrackVelocityColoredNoiseSigmaMps, 12);
            Assert.Equal(0.5, seekerVelColoredWithoutGateGrid.SeekerTrackVelocityColoredNoiseTauS, 12);
            byte[] seekerVelColoredWithoutGatePack = DlzBaker.Bake(assets, "ord.simdef", "air.simdef", seekerVelColoredWithoutGateGrid, parallel: false);
            Assert.True(seekerVelColoredWithoutGatePack.AsSpan().SequenceEqual(legacyPack),
                "Positive seeker colored velocity-noise sigma without a finite acquisition gate should reproduce legacy pack bytes exactly (seeker never activates, no draw).");
            File.WriteAllBytes(Path.Combine(tempDir, "dlz.simdef"), seekerVelColoredWithoutGatePack);
            DlzRangeBracket seekerVelColoredWithoutGateHeadOn = SimDef.LoadDirectory(tempDir, PackFiles).DlzTables["dlz.simdef"].Evaluate(5000.0, 1.2, 5000.0, 0.8, 0.0);
            Assert.Equal(legacyHeadOn.RMaxM, seekerVelColoredWithoutGateHeadOn.RMaxM);
            Assert.Equal(legacyHeadOn.RNeM, seekerVelColoredWithoutGateHeadOn.RNeM);
            DlzGridConfig seekerVelColoredZeroGrid = DlzBaker.ParseGrid(
                CoarseGridYaml + "\nseeker_acquisition_range_m: 1500.0\nseeker_track_velocity_colored_noise_sigma_mps: 0.0\nseeker_track_velocity_colored_noise_tau_s: 0.5\n");
            Assert.Equal(0.0, seekerVelColoredZeroGrid.SeekerTrackVelocityColoredNoiseSigmaMps);
            Assert.Equal(0.5, seekerVelColoredZeroGrid.SeekerTrackVelocityColoredNoiseTauS, 12);
            byte[] seekerVelColoredZeroPack = DlzBaker.Bake(assets, "ord.simdef", "air.simdef", seekerVelColoredZeroGrid, parallel: false);
            Assert.True(seekerVelColoredZeroPack.AsSpan().SequenceEqual(legacyPack),
                "Zero seeker colored velocity-noise sigma with a finite gate should reproduce legacy pack bytes exactly (tau inactive, no draw).");
            File.WriteAllBytes(Path.Combine(tempDir, "dlz.simdef"), seekerVelColoredZeroPack);
            DlzRangeBracket seekerVelColoredZeroHeadOn = SimDef.LoadDirectory(tempDir, PackFiles).DlzTables["dlz.simdef"].Evaluate(5000.0, 1.2, 5000.0, 0.8, 0.0);
            Assert.Equal(legacyHeadOn.RMaxM, seekerVelColoredZeroHeadOn.RMaxM);
            Assert.Equal(legacyHeadOn.RNeM, seekerVelColoredZeroHeadOn.RNeM);
            DlzGridConfig seekerVelColoredGrid = DlzBaker.ParseGrid(
                CoarseGridYaml + "\nseeker_acquisition_range_m: 1500.0\nseeker_track_velocity_colored_noise_sigma_mps: 50.0\nseeker_track_velocity_colored_noise_tau_s: 0.5\n");
            Assert.Equal(50.0, seekerVelColoredGrid.SeekerTrackVelocityColoredNoiseSigmaMps, 12);
            Assert.Equal(0.5, seekerVelColoredGrid.SeekerTrackVelocityColoredNoiseTauS, 12);
            byte[] seekerVelColoredPackA = DlzBaker.Bake(assets, "ord.simdef", "air.simdef", seekerVelColoredGrid, parallel: false);
            byte[] seekerVelColoredPackB = DlzBaker.Bake(assets, "ord.simdef", "air.simdef", seekerVelColoredGrid, parallel: false);
            Assert.True(seekerVelColoredPackA.AsSpan().SequenceEqual(seekerVelColoredPackB),
                "Seeker colored velocity-noise DLZ bake should be deterministic for fixed cell seeds.");
            File.WriteAllBytes(Path.Combine(tempDir, "dlz.simdef"), seekerVelColoredPackA);
            DlzRangeBracket seekerVelColoredHeadOn = SimDef.LoadDirectory(tempDir, PackFiles).DlzTables["dlz.simdef"].Evaluate(5000.0, 1.2, 5000.0, 0.8, 0.0);
            Assert.True(seekerVelColoredHeadOn.RMaxM != legacyHeadOn.RMaxM || seekerVelColoredHeadOn.RNeM != legacyHeadOn.RNeM,
                "Expected colored active-seeker track velocity noise inside a finite acquisition gate to change the DLZ envelope.");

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

            Assert.Throws<InvalidDataException>(() => DlzBaker.ParseGrid(CoarseGridYaml + "\nmax_battery_s: 0.0\n"));
            Assert.Throws<InvalidDataException>(() => DlzBaker.ParseGrid(CoarseGridYaml + "\nmax_battery_s: -1.0\n"));
            Assert.Throws<InvalidDataException>(() => DlzBaker.ParseGrid(CoarseGridYaml + "\nrequire_lethal_kill: maybe\n"));
            Assert.Throws<InvalidDataException>(() => DlzBaker.ParseGrid(CoarseGridYaml + "\ndatalink_latency_s: -0.1\n"));
            Assert.Throws<InvalidDataException>(() => DlzBaker.ParseGrid(CoarseGridYaml + "\nseeker_acquisition_range_m: 0.0\n"));
            Assert.Throws<InvalidDataException>(() => DlzBaker.ParseGrid(CoarseGridYaml + "\nseeker_acquisition_range_m: -500.0\n"));
            Assert.Throws<InvalidDataException>(() => DlzBaker.ParseGrid(CoarseGridYaml + "\nseeker_lock_time_s: -0.1\n"));
            Assert.Throws<InvalidDataException>(() => DlzBaker.ParseGrid(CoarseGridYaml + "\ndatalink_track_noise_m: -1.0\n"));
            Assert.Throws<InvalidDataException>(() => DlzBaker.ParseGrid(CoarseGridYaml + "\nseeker_track_noise_m: -0.5\n"));
            Assert.Throws<InvalidDataException>(() => DlzBaker.ParseGrid(CoarseGridYaml + "\ndatalink_track_bias_m: [1.0, 2.0]\n"));
            Assert.Throws<InvalidDataException>(() => DlzBaker.ParseGrid(CoarseGridYaml + "\ndatalink_track_bias_m: [1.0, NaN, 0.0]\n"));
            Assert.Throws<InvalidDataException>(() => DlzBaker.ParseGrid(CoarseGridYaml + "\ndatalink_track_bias_rate_mps: [1.0, 2.0]\n"));
            Assert.Throws<InvalidDataException>(() => DlzBaker.ParseGrid(CoarseGridYaml + "\ndatalink_track_bias_rate_mps: [1.0, Infinity, 0.0]\n"));
            Assert.Throws<InvalidDataException>(() => DlzBaker.ParseGrid(CoarseGridYaml + "\nseeker_track_bias_m: [1.0, 2.0]\n"));
            Assert.Throws<InvalidDataException>(() => DlzBaker.ParseGrid(CoarseGridYaml + "\nseeker_track_bias_m: [NaN, 0.0, 0.0]\n"));
            Assert.Throws<InvalidDataException>(() => DlzBaker.ParseGrid(CoarseGridYaml + "\ndatalink_track_velocity_bias_mps: [1.0, 2.0]\n"));
            Assert.Throws<InvalidDataException>(() => DlzBaker.ParseGrid(CoarseGridYaml + "\ndatalink_track_velocity_bias_mps: [Infinity, 0.0, 0.0]\n"));
            Assert.Throws<InvalidDataException>(() => DlzBaker.ParseGrid(CoarseGridYaml + "\nseeker_track_velocity_bias_mps: [1.0, 2.0]\n"));
            Assert.Throws<InvalidDataException>(() => DlzBaker.ParseGrid(CoarseGridYaml + "\nseeker_track_velocity_bias_mps: [0.0, Infinity, 0.0]\n"));
            Assert.Throws<InvalidDataException>(() => DlzBaker.ParseGrid(CoarseGridYaml + "\ndatalink_track_velocity_noise_mps: -1.0\n"));
            Assert.Throws<InvalidDataException>(() => DlzBaker.ParseGrid(CoarseGridYaml + "\ndatalink_track_velocity_noise_mps: Infinity\n"));
            Assert.Throws<InvalidDataException>(() => DlzBaker.ParseGrid(CoarseGridYaml + "\nseeker_track_velocity_noise_mps: -1.0\n"));
            Assert.Throws<InvalidDataException>(() => DlzBaker.ParseGrid(CoarseGridYaml + "\nseeker_track_velocity_noise_mps: Infinity\n"));
            Assert.Throws<InvalidDataException>(() => DlzBaker.ParseGrid(CoarseGridYaml + "\ndatalink_track_velocity_scale_error: -1.0\n"));
            Assert.Throws<InvalidDataException>(() => DlzBaker.ParseGrid(CoarseGridYaml + "\ndatalink_track_velocity_scale_error: Infinity\n"));
            Assert.Throws<InvalidDataException>(() => DlzBaker.ParseGrid(CoarseGridYaml + "\nseeker_track_velocity_scale_error: -1.0\n"));
            Assert.Throws<InvalidDataException>(() => DlzBaker.ParseGrid(CoarseGridYaml + "\nseeker_track_velocity_scale_error: Infinity\n"));
            Assert.Throws<InvalidDataException>(() => DlzBaker.ParseGrid(CoarseGridYaml + "\ndatalink_track_velocity_scale_error_rate_per_s: -0.01\n"));
            Assert.Throws<InvalidDataException>(() => DlzBaker.ParseGrid(CoarseGridYaml + "\ndatalink_track_velocity_scale_error_rate_per_s: Infinity\n"));
            Assert.Throws<InvalidDataException>(() => DlzBaker.ParseGrid(CoarseGridYaml + "\nseeker_track_velocity_scale_error_rate_per_s: -0.01\n"));
            Assert.Throws<InvalidDataException>(() => DlzBaker.ParseGrid(CoarseGridYaml + "\nseeker_track_velocity_scale_error_rate_per_s: Infinity\n"));
            Assert.Throws<InvalidDataException>(() => DlzBaker.ParseGrid(CoarseGridYaml + "\ndatalink_track_velocity_scale_error_quadratic_per_s2: -0.01\n"));
            Assert.Throws<InvalidDataException>(() => DlzBaker.ParseGrid(CoarseGridYaml + "\ndatalink_track_velocity_scale_error_quadratic_per_s2: Infinity\n"));
            Assert.Throws<InvalidDataException>(() => DlzBaker.ParseGrid(CoarseGridYaml + "\nseeker_track_velocity_scale_error_quadratic_per_s2: -0.01\n"));
            Assert.Throws<InvalidDataException>(() => DlzBaker.ParseGrid(CoarseGridYaml + "\nseeker_track_velocity_scale_error_quadratic_per_s2: Infinity\n"));
            Assert.Throws<InvalidDataException>(() => DlzBaker.ParseGrid(CoarseGridYaml + "\ndatalink_track_velocity_scale_error_cubic_per_s3: -0.01\n"));
            Assert.Throws<InvalidDataException>(() => DlzBaker.ParseGrid(CoarseGridYaml + "\ndatalink_track_velocity_scale_error_cubic_per_s3: Infinity\n"));
            Assert.Throws<InvalidDataException>(() => DlzBaker.ParseGrid(CoarseGridYaml + "\nseeker_track_velocity_scale_error_cubic_per_s3: -0.01\n"));
            Assert.Throws<InvalidDataException>(() => DlzBaker.ParseGrid(CoarseGridYaml + "\nseeker_track_velocity_scale_error_cubic_per_s3: Infinity\n"));
            Assert.Throws<InvalidDataException>(() => DlzBaker.ParseGrid(CoarseGridYaml + "\ndatalink_track_velocity_scale_error_quartic_per_s4: -0.01\n"));
            Assert.Throws<InvalidDataException>(() => DlzBaker.ParseGrid(CoarseGridYaml + "\ndatalink_track_velocity_scale_error_quartic_per_s4: Infinity\n"));
            Assert.Throws<InvalidDataException>(() => DlzBaker.ParseGrid(CoarseGridYaml + "\nseeker_track_velocity_scale_error_quartic_per_s4: -0.01\n"));
            Assert.Throws<InvalidDataException>(() => DlzBaker.ParseGrid(CoarseGridYaml + "\nseeker_track_velocity_scale_error_quartic_per_s4: Infinity\n"));
            Assert.Throws<InvalidDataException>(() => DlzBaker.ParseGrid(CoarseGridYaml + "\ndatalink_track_velocity_bias_decay_per_s: -0.01\n"));
            Assert.Throws<InvalidDataException>(() => DlzBaker.ParseGrid(CoarseGridYaml + "\ndatalink_track_velocity_bias_decay_per_s: Infinity\n"));
            Assert.Throws<InvalidDataException>(() => DlzBaker.ParseGrid(CoarseGridYaml + "\nseeker_track_velocity_bias_decay_per_s: -0.01\n"));
            Assert.Throws<InvalidDataException>(() => DlzBaker.ParseGrid(CoarseGridYaml + "\nseeker_track_velocity_bias_decay_per_s: Infinity\n"));
            Assert.Throws<InvalidDataException>(() => DlzBaker.ParseGrid(CoarseGridYaml + "\ndatalink_track_velocity_bias_oscillation_rad_per_s: -0.01\n"));
            Assert.Throws<InvalidDataException>(() => DlzBaker.ParseGrid(CoarseGridYaml + "\ndatalink_track_velocity_bias_oscillation_rad_per_s: Infinity\n"));
            Assert.Throws<InvalidDataException>(() => DlzBaker.ParseGrid(CoarseGridYaml + "\nseeker_track_velocity_bias_oscillation_rad_per_s: -0.01\n"));
            Assert.Throws<InvalidDataException>(() => DlzBaker.ParseGrid(CoarseGridYaml + "\nseeker_track_velocity_bias_oscillation_rad_per_s: Infinity\n"));
            Assert.Throws<InvalidDataException>(() => DlzBaker.ParseGrid(CoarseGridYaml + "\ndatalink_track_velocity_bias_oscillation_phase_rad: Infinity\n"));
            Assert.Throws<InvalidDataException>(() => DlzBaker.ParseGrid(CoarseGridYaml + "\nseeker_track_velocity_bias_oscillation_phase_rad: Infinity\n"));
            Assert.Throws<InvalidDataException>(() => DlzBaker.ParseGrid(CoarseGridYaml + "\ndatalink_track_velocity_scale_error_oscillation_amplitude: -0.01\n"));
            Assert.Throws<InvalidDataException>(() => DlzBaker.ParseGrid(CoarseGridYaml + "\ndatalink_track_velocity_scale_error_oscillation_amplitude: 1.01\n"));
            Assert.Throws<InvalidDataException>(() => DlzBaker.ParseGrid(CoarseGridYaml + "\ndatalink_track_velocity_scale_error_oscillation_amplitude: Infinity\n"));
            Assert.Throws<InvalidDataException>(() => DlzBaker.ParseGrid(CoarseGridYaml + "\nseeker_track_velocity_scale_error_oscillation_amplitude: -0.01\n"));
            Assert.Throws<InvalidDataException>(() => DlzBaker.ParseGrid(CoarseGridYaml + "\nseeker_track_velocity_scale_error_oscillation_amplitude: 1.01\n"));
            Assert.Throws<InvalidDataException>(() => DlzBaker.ParseGrid(CoarseGridYaml + "\nseeker_track_velocity_scale_error_oscillation_amplitude: Infinity\n"));
            Assert.Throws<InvalidDataException>(() => DlzBaker.ParseGrid(CoarseGridYaml + "\ndatalink_track_velocity_scale_error_oscillation_rad_per_s: -1.0\n"));
            Assert.Throws<InvalidDataException>(() => DlzBaker.ParseGrid(CoarseGridYaml + "\ndatalink_track_velocity_scale_error_oscillation_rad_per_s: Infinity\n"));
            Assert.Throws<InvalidDataException>(() => DlzBaker.ParseGrid(CoarseGridYaml + "\nseeker_track_velocity_scale_error_oscillation_rad_per_s: -1.0\n"));
            Assert.Throws<InvalidDataException>(() => DlzBaker.ParseGrid(CoarseGridYaml + "\nseeker_track_velocity_scale_error_oscillation_rad_per_s: Infinity\n"));
            Assert.Throws<InvalidDataException>(() => DlzBaker.ParseGrid(CoarseGridYaml + "\ndatalink_track_correlated_bias_sigma_m: -1.0\n"));
            Assert.Throws<InvalidDataException>(() => DlzBaker.ParseGrid(CoarseGridYaml + "\ndatalink_track_correlated_bias_sigma_m: Infinity\n"));
            Assert.Throws<InvalidDataException>(() => DlzBaker.ParseGrid(CoarseGridYaml + "\ndatalink_track_colored_noise_sigma_m: -1.0\n"));
            Assert.Throws<InvalidDataException>(() => DlzBaker.ParseGrid(CoarseGridYaml + "\ndatalink_track_colored_noise_sigma_m: Infinity\n"));
            Assert.Throws<InvalidDataException>(() => DlzBaker.ParseGrid(CoarseGridYaml + "\ndatalink_track_colored_noise_tau_s: 0.0\n"));
            Assert.Throws<InvalidDataException>(() => DlzBaker.ParseGrid(CoarseGridYaml + "\ndatalink_track_colored_noise_tau_s: -0.1\n"));
            Assert.Throws<InvalidDataException>(() => DlzBaker.ParseGrid(CoarseGridYaml + "\ndatalink_track_colored_noise_tau_s: Infinity\n"));
            Assert.Throws<InvalidDataException>(() => DlzBaker.ParseGrid(CoarseGridYaml + "\nseeker_track_colored_noise_sigma_m: -1.0\n"));
            Assert.Throws<InvalidDataException>(() => DlzBaker.ParseGrid(CoarseGridYaml + "\nseeker_track_colored_noise_sigma_m: Infinity\n"));
            Assert.Throws<InvalidDataException>(() => DlzBaker.ParseGrid(CoarseGridYaml + "\nseeker_track_colored_noise_tau_s: 0.0\n"));
            Assert.Throws<InvalidDataException>(() => DlzBaker.ParseGrid(CoarseGridYaml + "\nseeker_track_colored_noise_tau_s: -0.1\n"));
            Assert.Throws<InvalidDataException>(() => DlzBaker.ParseGrid(CoarseGridYaml + "\nseeker_track_colored_noise_tau_s: Infinity\n"));
            Assert.Throws<InvalidDataException>(() => DlzBaker.ParseGrid(CoarseGridYaml + "\nseeker_track_correlated_bias_sigma_m: -1.0\n"));
            Assert.Throws<InvalidDataException>(() => DlzBaker.ParseGrid(CoarseGridYaml + "\nseeker_track_correlated_bias_sigma_m: Infinity\n"));
            Assert.Throws<InvalidDataException>(() => DlzBaker.ParseGrid(CoarseGridYaml + "\nevasion_reaction_delay_s: -0.5\n"));
            Assert.Throws<InvalidDataException>(() => DlzBaker.ParseGrid(CoarseGridYaml + "\nevasion_reaction_delay_s: Infinity\n"));
            Assert.Throws<InvalidDataException>(() => DlzBaker.ParseGrid(CoarseGridYaml + "\nevasion_induced_drag_bleed_mps2_per_g2: -0.01\n"));
            Assert.Throws<InvalidDataException>(() => DlzBaker.ParseGrid(CoarseGridYaml + "\nevasion_induced_drag_bleed_mps2_per_g2: NaN\n"));
            Assert.Throws<InvalidDataException>(() => DlzBaker.ParseGrid(CoarseGridYaml + "\nevasion_induced_drag_bleed_mps2_per_g2: Infinity\n"));
            Assert.Throws<InvalidDataException>(() => DlzBaker.ParseGrid(CoarseGridYaml + "\ndatalink_track_velocity_correlated_bias_sigma_mps: -1.0\n"));
            Assert.Throws<InvalidDataException>(() => DlzBaker.ParseGrid(CoarseGridYaml + "\ndatalink_track_velocity_correlated_bias_sigma_mps: Infinity\n"));
            Assert.Throws<InvalidDataException>(() => DlzBaker.ParseGrid(CoarseGridYaml + "\nseeker_track_velocity_correlated_bias_sigma_mps: -1.0\n"));
            Assert.Throws<InvalidDataException>(() => DlzBaker.ParseGrid(CoarseGridYaml + "\nseeker_track_velocity_correlated_bias_sigma_mps: Infinity\n"));
            Assert.Throws<InvalidDataException>(() => DlzBaker.ParseGrid(CoarseGridYaml + "\ndatalink_track_velocity_colored_noise_sigma_mps: -1.0\n"));
            Assert.Throws<InvalidDataException>(() => DlzBaker.ParseGrid(CoarseGridYaml + "\ndatalink_track_velocity_colored_noise_sigma_mps: Infinity\n"));
            Assert.Throws<InvalidDataException>(() => DlzBaker.ParseGrid(CoarseGridYaml + "\ndatalink_track_velocity_colored_noise_tau_s: 0.0\n"));
            Assert.Throws<InvalidDataException>(() => DlzBaker.ParseGrid(CoarseGridYaml + "\ndatalink_track_velocity_colored_noise_tau_s: -0.1\n"));
            Assert.Throws<InvalidDataException>(() => DlzBaker.ParseGrid(CoarseGridYaml + "\ndatalink_track_velocity_colored_noise_tau_s: Infinity\n"));
            Assert.Throws<InvalidDataException>(() => DlzBaker.ParseGrid(CoarseGridYaml + "\nseeker_track_velocity_colored_noise_sigma_mps: -1.0\n"));
            Assert.Throws<InvalidDataException>(() => DlzBaker.ParseGrid(CoarseGridYaml + "\nseeker_track_velocity_colored_noise_sigma_mps: Infinity\n"));
            Assert.Throws<InvalidDataException>(() => DlzBaker.ParseGrid(CoarseGridYaml + "\nseeker_track_velocity_colored_noise_tau_s: 0.0\n"));
            Assert.Throws<InvalidDataException>(() => DlzBaker.ParseGrid(CoarseGridYaml + "\nseeker_track_velocity_colored_noise_tau_s: -0.1\n"));
            Assert.Throws<InvalidDataException>(() => DlzBaker.ParseGrid(CoarseGridYaml + "\nseeker_track_velocity_colored_noise_tau_s: Infinity\n"));
        }
        finally
        {
            try { Directory.Delete(tempDir, recursive: true); } catch (IOException) { } catch (UnauthorizedAccessException) { }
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
}
