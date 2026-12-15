using System;
using System.Collections.Generic;
using System.Globalization;
using System.IO;
using System.Text;
using System.Threading.Tasks;
using SimCore;
using SimCore.Contracts;
using YamlDotNet.RepresentationModel;

namespace SimCli;

public sealed class DlzGridConfig
{
    public required double[] LaunchAltitudesM { get; init; }
    public required double[] LaunchMachs { get; init; }
    public required double[] TargetAltitudesM { get; init; }
    public required double[] TargetMachs { get; init; }
    public required double[] TargetAspectsRad { get; init; }
    public required double MinRangeM { get; init; }
    public required double MaxRangeM { get; init; }
    public required int SearchSteps { get; init; }
    public required double MaxFlightS { get; init; }
    public required double Dt { get; init; }
    public required double EvasionAccelG { get; init; }
    public required WarheadParameters Warhead { get; init; }
}

public static class DlzBaker
{
    private const double GravityMps2 = 9.80665;

    public static DlzGridConfig ParseGrid(string yamlSource)
    {
        ArgumentNullException.ThrowIfNull(yamlSource);
        var yaml = new YamlStream();
        using var reader = new StringReader(yamlSource);
        yaml.Load(reader);
        if (yaml.Documents.Count != 1 || yaml.Documents[0].RootNode is not YamlMappingNode root)
        {
            throw new InvalidDataException("DLZ grid YAML must have a single mapping document.");
        }

        double[] launchAlts = ReadNumbers(root, "launch_altitudes_m");
        double[] launchMachs = ReadNumbers(root, "launch_machs");
        double[] targetAlts = ReadNumbers(root, "target_altitudes_m");
        double[] targetMachs = ReadNumbers(root, "target_machs");
        double[] targetAspects = ReadNumbers(root, "target_aspects_rad");

        double minRange = ReadNumber(root, "min_range_m");
        double maxRange = ReadNumber(root, "max_range_m");
        int searchSteps = (int)Math.Round(ReadNumber(root, "search_steps"));
        double maxFlightS = ReadNumber(root, "max_flight_s");
        double dt = ReadNumber(root, "dt");
        double evasionG = ReadNumber(root, "evasion_accel_g");

        if (!double.IsFinite(minRange) || minRange < 0 ||
            !double.IsFinite(maxRange) || maxRange <= minRange ||
            searchSteps < 1 || searchSteps > 32 ||
            !double.IsFinite(maxFlightS) || maxFlightS <= 0 ||
            !double.IsFinite(dt) || dt <= 0 ||
            !double.IsFinite(evasionG) || evasionG < 0)
        {
            throw new InvalidDataException("Invalid DLZ grid search parameters.");
        }

        if (!root.Children.TryGetValue(new YamlScalarNode("warhead"), out YamlNode? warheadNode) ||
            warheadNode is not YamlMappingNode warheadMap)
        {
            throw new InvalidDataException("Missing 'warhead' mapping in DLZ grid YAML.");
        }

        var warhead = new WarheadParameters(
            ReadNumber(warheadMap, "arming_delay_s"),
            ReadNumber(warheadMap, "proximity_radius_m"),
            ReadNumber(warheadMap, "frag_cone_half_angle_rad"),
            ReadNumber(warheadMap, "frag_mass_kg"),
            ReadNumber(warheadMap, "lethal_energy_threshold_j"),
            ReadNumber(warheadMap, "target_radius_m"));

        return new DlzGridConfig
        {
            LaunchAltitudesM = launchAlts,
            LaunchMachs = launchMachs,
            TargetAltitudesM = targetAlts,
            TargetMachs = targetMachs,
            TargetAspectsRad = targetAspects,
            MinRangeM = minRange,
            MaxRangeM = maxRange,
            SearchSteps = searchSteps,
            MaxFlightS = maxFlightS,
            Dt = dt,
            EvasionAccelG = evasionG,
            Warhead = warhead
        };
    }

    public static byte[] Bake(
        SimDefSet assets,
        string ordnanceKey,
        string atmosphereKey,
        DlzGridConfig grid,
        bool parallel = true)
    {
        ArgumentNullException.ThrowIfNull(assets);
        ArgumentNullException.ThrowIfNull(grid);

        string ordKey = SimDef.NormalizePackPath(ordnanceKey);
        string airKey = SimDef.NormalizePackPath(atmosphereKey);
        if (!assets.Ordnances.TryGetValue(ordKey, out OrdnanceDefinition? ord) || ord.Guidance is null)
        {
            throw new ArgumentException("DLZ baking requires a guided ordnance asset in the pack set.", nameof(ordnanceKey));
        }

        if (!assets.Atmospheres.TryGetValue(airKey, out AtmosphereService? atmosphere))
        {
            throw new ArgumentException("DLZ baking requires the specified atmosphere in the pack set.", nameof(atmosphereKey));
        }

        int n0 = grid.LaunchAltitudesM.Length;
        int n1 = grid.LaunchMachs.Length;
        int n2 = grid.TargetAltitudesM.Length;
        int n3 = grid.TargetMachs.Length;
        int n4 = grid.TargetAspectsRad.Length;
        int s3 = n4;
        int s2 = n3 * s3;
        int s1 = n2 * s2;
        int s0 = n1 * s1;
        int totalCells = checked(n0 * s0);

        var cells = new DlzRangeBracket[totalCells];
        int maxSteps = Math.Max(1, (int)Math.Ceiling(grid.MaxFlightS / grid.Dt));

        void ComputeSlot(int flat)
        {
            int i0 = flat / s0;
            int rem0 = flat - i0 * s0;
            int i1 = rem0 / s1;
            int rem1 = rem0 - i1 * s1;
            int i2 = rem1 / s2;
            int rem2 = rem1 - i2 * s2;
            int i3 = rem2 / s3;
            int i4 = rem2 - i3 * s3;

            cells[flat] = BakeCell(
                assets, ordKey, airKey, atmosphere, grid,
                grid.LaunchAltitudesM[i0], grid.LaunchMachs[i1],
                grid.TargetAltitudesM[i2], grid.TargetMachs[i3], grid.TargetAspectsRad[i4],
                maxSteps, (ulong)(flat + 1));
        }

        if (parallel)
        {
            Parallel.For(0, totalCells, ComputeSlot);
        }
        else
        {
            for (int i = 0; i < totalCells; i++)
            {
                ComputeSlot(i);
            }
        }

        // Validate through DlzTable constructor before encoding.
        var table = new DlzTable(
            grid.LaunchAltitudesM,
            grid.LaunchMachs,
            grid.TargetAltitudesM,
            grid.TargetMachs,
            grid.TargetAspectsRad,
            cells);

        return EncodeDlzPack(table);
    }

    private static DlzRangeBracket BakeCell(
        SimDefSet assets,
        string ordKey,
        string airKey,
        AtmosphereService atmosphere,
        DlzGridConfig grid,
        double launchAltM,
        double launchMach,
        double targetAltM,
        double targetMach,
        double targetAspectRad,
        int maxSteps,
        ulong cellSeed)
    {
        double launchCs = atmosphere.Sample(new Vec3d(0, 0, launchAltM), 0.0).SpeedOfSoundMps;
        double targetCs = atmosphere.Sample(new Vec3d(0, 0, targetAltM), 0.0).SpeedOfSoundMps;
        double launchSpeed = launchMach * launchCs;
        double targetSpeed = targetMach * targetCs;

        // Aspect: 0 = head-on (-X), pi/2 = beam (+Y), pi = tail-chase (+X).
        (double sinAspect, double cosAspect) = Math.SinCos(targetAspectRad);
        var nominalTargetVel = new Vec3d(-targetSpeed * cosAspect, targetSpeed * sinAspect, 0.0);

        bool TryHit(double slantRangeM, bool evading)
        {
            double dz = targetAltM - launchAltM;
            double horiz = slantRangeM * slantRangeM - dz * dz;
            if (horiz < 0)
            {
                return false;
            }

            double dx = Math.Sqrt(horiz);
            var targetPos = new Vec3d(dx, 0.0, targetAltM);
            Vec3d targetVel = nominalTargetVel;
            Vec3d targetAccel = default;
            if (evading)
            {
                // Turn cold (+X away from shooter) and pull evasion_accel_g.
                targetVel = new Vec3d(targetSpeed, 0.0, 0.0);
                targetAccel = new Vec3d(grid.EvasionAccelG * GravityMps2, 0.0, 0.0);
            }

            var initial = new OrdnanceState(
                new Vec3d(0.0, 0.0, launchAltM),
                new Vec3d(launchSpeed, 0.0, 0.0),
                new Quatd(0.0, 0.0, 0.0, 1.0),
                default,
                0.0);
            SimWorld world = SimWorld.CreateOrdnance(grid.Dt, cellSeed, 4, 8, assets, ordKey, airKey, in initial);
            var rng = Xoroshiro128Plus.FromSeed(cellSeed);
            WarheadParameters warhead = grid.Warhead;
            LethalityOutcome outcome = TerminalLethality.RunShot(
                ref world, in warhead, targetPos, targetVel, targetAccel, maxSteps, ref rng);
            return outcome.Detonated;
        }

        // 1. R_max: furthest launch range that hits non-maneuvering target.
        double rMax = 0.0;
        if (TryHit(grid.MinRangeM, evading: false))
        {
            double lo = grid.MinRangeM;
            double hi = grid.MaxRangeM;
            if (TryHit(hi, evading: false))
            {
                rMax = hi;
            }
            else
            {
                for (int s = 0; s < grid.SearchSteps; s++)
                {
                    double mid = 0.5 * (lo + hi);
                    if (TryHit(mid, evading: false))
                    {
                        lo = mid;
                    }
                    else
                    {
                        hi = mid;
                    }
                }

                rMax = lo;
            }
        }

        // 2. R_ne: furthest launch range in [MinRangeM, rMax] that hits an evading cold-turning target.
        double rNe = 0.0;
        if (rMax >= grid.MinRangeM && TryHit(grid.MinRangeM, evading: true))
        {
            double lo = grid.MinRangeM;
            double hi = rMax;
            if (TryHit(hi, evading: true))
            {
                rNe = hi;
            }
            else
            {
                for (int s = 0; s < grid.SearchSteps; s++)
                {
                    double mid = 0.5 * (lo + hi);
                    if (TryHit(mid, evading: true))
                    {
                        lo = mid;
                    }
                    else
                    {
                        hi = mid;
                    }
                }

                rNe = lo;
            }
        }

        // 3. R_min: closest launch range in [MinRangeM, rNe] (or rMax if rNe == 0) that arms and hits.
        double rMin = 0.0;
        double upper = rNe > 0 ? rNe : rMax;
        if (upper >= grid.MinRangeM)
        {
            if (TryHit(grid.MinRangeM, evading: false))
            {
                rMin = grid.MinRangeM;
            }
            else
            {
                double lo = grid.MinRangeM;
                double hi = upper;
                for (int s = 0; s < grid.SearchSteps; s++)
                {
                    double mid = 0.5 * (lo + hi);
                    if (TryHit(mid, evading: false))
                    {
                        hi = mid;
                    }
                    else
                    {
                        lo = mid;
                    }
                }

                rMin = Math.Min(hi, upper);
            }
        }

        rNe = Math.Clamp(rNe, rMin, rMax);
        return new DlzRangeBracket(rMin, rNe, rMax);
    }

    private static byte[] EncodeDlzPack(DlzTable table)
    {
        using var pack = new MemoryStream();
        using var writer = new BinaryWriter(pack, Encoding.UTF8, leaveOpen: true);

        writer.Write(SimDef.Magic);
        writer.Write((ushort)1);
        writer.Write((ushort)0);
        writer.Write((ushort)SimDefRole.Dlz);
        writer.Write((ushort)1);
        writer.Write(0u);
        writer.Write((ushort)1);
        writer.Write((ushort)1);
        writer.Write((ushort)1);
        writer.Write((ushort)0);
        writer.Write(0u);

        writer.Write((uint)table.LaunchAltitudesM.Length);
        writer.Write((uint)table.LaunchMachs.Length);
        writer.Write((uint)table.TargetAltitudesM.Length);
        writer.Write((uint)table.TargetMachs.Length);
        writer.Write((uint)table.TargetAspectsRad.Length);

        WriteAxis(writer, table.LaunchAltitudesM);
        WriteAxis(writer, table.LaunchMachs);
        WriteAxis(writer, table.TargetAltitudesM);
        WriteAxis(writer, table.TargetMachs);
        WriteAxis(writer, table.TargetAspectsRad);

        foreach (DlzRangeBracket cell in table.Cells)
        {
            writer.Write(cell.RMinM);
            writer.Write(cell.RNeM);
            writer.Write(cell.RMaxM);
        }

        uint totalLength = checked((uint)pack.Length);
        pack.Position = 16;
        writer.Write(totalLength - SimDef.HeaderSize);
        pack.Position = SimDef.HeaderSize + 8;
        writer.Write(totalLength - SimDef.HeaderSize - SimDef.SectionHeaderSize);
        return pack.ToArray();
    }

    private static void WriteAxis(BinaryWriter writer, ReadOnlySpan<double> axis)
    {
        for (int i = 0; i < axis.Length; i++)
        {
            writer.Write(axis[i]);
        }
    }

    private static double[] ReadNumbers(YamlMappingNode map, string key)
    {
        if (!map.Children.TryGetValue(new YamlScalarNode(key), out YamlNode? node) || node is not YamlSequenceNode seq)
        {
            throw new InvalidDataException($"Missing sequence '{key}' in DLZ grid YAML.");
        }

        var values = new double[seq.Children.Count];
        for (int i = 0; i < seq.Children.Count; i++)
        {
            if (seq.Children[i] is not YamlScalarNode { Value: string text } ||
                !double.TryParse(text, NumberStyles.Float, CultureInfo.InvariantCulture, out double v))
            {
                throw new InvalidDataException($"Invalid number in '{key}'.");
            }

            values[i] = v;
        }

        return values;
    }

    private static double ReadNumber(YamlMappingNode map, string key)
    {
        if (!map.Children.TryGetValue(new YamlScalarNode(key), out YamlNode? node) ||
            node is not YamlScalarNode { Value: string text } ||
            !double.TryParse(text, NumberStyles.Float, CultureInfo.InvariantCulture, out double v))
        {
            throw new InvalidDataException($"Missing or invalid number '{key}' in DLZ grid YAML.");
        }

        return v;
    }
}
