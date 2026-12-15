using System;
using System.Collections.Generic;
using System.Globalization;
using System.IO;
using System.Linq;
using SimCore;
using SimCore.Contracts;
using YamlDotNet.Core;
using YamlDotNet.Core.Events;
using YamlDotNet.RepresentationModel;

namespace SimCli;

public static class ConfigBaker
{
    private static readonly string[] ControlModes = ["direct", "sas", "fbw"];

    private const int MaxYamlCharacters = 1024 * 1024;

    public static SortedDictionary<string, ReadOnlyMemory<byte>> BakeDirectory(string sourceRoot)
    {
        string root = Path.GetFullPath(sourceRoot);
        var packs = new SortedDictionary<string, ReadOnlyMemory<byte>>(StringComparer.Ordinal);
        foreach (string file in EnumerateAuthoringFiles(root))
        {
            if (Path.GetExtension(file) is not (".yaml" or ".yml"))
            {
                continue;
            }

            try
            {
                using var reader = File.OpenText(file);
                var buffer = new char[MaxYamlCharacters + 1];
                int length = reader.ReadBlock(buffer, 0, buffer.Length);
                if (length > MaxYamlCharacters)
                {
                    throw new InvalidDataException("YAML asset exceeds the supported size.");
                }

                string packPath = SimDef.NormalizePackPath(Path.ChangeExtension(Path.GetRelativePath(root, file), ".simdef"));
                if (!packs.TryAdd(packPath, Bake(new string(buffer, 0, length))))
                {
                    throw new InvalidDataException("Duplicate output pack path.");
                }
            }
            catch (Exception error) when (error is InvalidDataException or YamlException)
            {
                throw new InvalidDataException($"{Path.GetRelativePath(root, file)}: {error.Message}", error);
            }
        }

        return packs;
    }

    public static byte[] Bake(string source)
    {
        ArgumentNullException.ThrowIfNull(source);
        if (source.Length > MaxYamlCharacters)
        {
            throw new InvalidDataException("YAML asset exceeds the supported size.");
        }

        ValidateYamlStructure(source);
        var yaml = new YamlStream();
        yaml.Load(new StringReader(source));
        if (yaml.Documents.Count != 1)
        {
            throw new InvalidDataException("Each asset must contain exactly one YAML document.");
        }

        var fields = new Fields(yaml.Documents[0].RootNode);
        string role = fields.Text("role");
        using var pack = new MemoryStream();
        using var encoding = new BinaryWriter(pack);
        encoding.Write(SimDef.Magic);
        encoding.Write((ushort)1);
        encoding.Write((ushort)0);
        encoding.Write(role switch
        {
            "atmosphere" => (ushort)SimDefRole.Atmosphere,
            "terrain" => (ushort)SimDefRole.Terrain,
            "airframe" => (ushort)SimDefRole.Airframe,
            "ordnance" => (ushort)SimDefRole.Ordnance,
            _ => throw new InvalidDataException($"Unsupported asset role '{role}'.")
        });
        encoding.Write((ushort)1);
        encoding.Write(0u);
        encoding.Write((ushort)1);
        encoding.Write((ushort)1);
        encoding.Write((ushort)1);
        encoding.Write((ushort)0);
        encoding.Write(0u);

        ushort schema = 1;
        GroundEffect? groundEffect = null;
        Fields? gear = null;
        switch (role)
        {
            case "atmosphere":
                WriteAtmosphere(encoding, fields);
                break;
            case "terrain":
                WriteTerrain(encoding, fields);
                break;
            case "airframe":
                ValidateProvenance(fields.Mapping("meta"));
                groundEffect = ReadGroundEffect(fields);
                gear = fields.OptionalMapping("landing_gear");
                schema = WriteAirframe(encoding, fields);
                break;
            case "ordnance":
                ValidateProvenance(fields.Mapping("meta"));
                schema = WriteOrdnance(encoding, fields);
                break;
        }

        fields.Finish();
        uint length = checked((uint)pack.Length);
        pack.Position = 16;
        encoding.Write(length - SimDef.HeaderSize);
        pack.Position = SimDef.HeaderSize + 4;
        encoding.Write(schema);
        pack.Position = SimDef.HeaderSize + 8;
        encoding.Write(length - SimDef.HeaderSize - SimDef.SectionHeaderSize);
        if (groundEffect is { } effect)
        {
            // Section 2, required: span and lift gain. The definition section is unchanged.
            pack.Position = length;
            encoding.Write((ushort)2);
            encoding.Write((ushort)1);
            encoding.Write((ushort)1);
            encoding.Write((ushort)0);
            encoding.Write(2u * sizeof(double));
            encoding.Write(effect.SpanM);
            encoding.Write(effect.LiftGainLin);
            pack.Position = 14;
            encoding.Write((ushort)2);
            encoding.Write(checked((uint)pack.Length) - SimDef.HeaderSize);
        }

        if (gear is not null)
        {
            pack.Position = pack.Length;
            encoding.Write((ushort)3);
            encoding.Write((ushort)1);
            encoding.Write((ushort)1);
            encoding.Write((ushort)0);
            encoding.Write(12u * sizeof(double));
            foreach (string key in new[] { "nose", "right_main" })
            {
                Fields point = gear.Mapping(key);
                encoding.Write(point.LengthM("x"));
                encoding.Write(point.LengthM("y"));
                encoding.Write(point.LengthM("z"));
                point.Finish();
            }

            foreach (string key in new[] { "spring_n_per_m", "damping_ns_per_m", "mu_lin", "slip_mps", "area_m2", "delta_cd0_lin" })
            {
                encoding.Write(gear.Number(key));
            }

            gear.Finish();
            pack.Position = 14;
            encoding.Write((ushort)(groundEffect is null ? 2 : 3));
            encoding.Write(checked((uint)pack.Length) - SimDef.HeaderSize);
        }

        byte[] result = pack.ToArray();
        if (gear is not null)
        {
            SimDef.Load(new Dictionary<string, ReadOnlyMemory<byte>> { ["gear.simdef"] = result });
        }
        else if (role == "ordnance")
        {
            SimDef.Load(new Dictionary<string, ReadOnlyMemory<byte>> { ["ordnance.simdef"] = result });
        }

        return result;
    }

    public static SimDefSet VerifyDirectory(string sourceRoot)
    {
        var first = BakeDirectory(sourceRoot);
        var second = BakeDirectory(sourceRoot);
        if (first.Count != second.Count || first.Any(pair =>
                !second.TryGetValue(pair.Key, out var other) || !pair.Value.Span.SequenceEqual(other.Span)))
        {
            throw new InvalidDataException("Repeated bakes did not produce identical packs.");
        }

        return SimDef.Load(first);
    }

    public static SimDefSet PublishDirectory(string sourceRoot, string destination)
    {
        string fullDestination = Path.TrimEndingDirectorySeparator(Path.GetFullPath(destination));
        string root = Path.TrimEndingDirectorySeparator(Path.GetFullPath(sourceRoot));
        string relative = Path.GetRelativePath(root, fullDestination);
        if (!Path.IsPathRooted(relative) && relative != ".." &&
            !relative.StartsWith($"..{Path.DirectorySeparatorChar}", StringComparison.Ordinal))
        {
            throw new InvalidDataException("The destination must be outside the authoring directory.");
        }

        if (Path.Exists(fullDestination))
        {
            throw new IOException("The bake destination already exists.");
        }

        var packs = BakeDirectory(root);
        SimDefSet expected = SimDef.Load(packs);
        string temporary = Path.Combine(Path.GetDirectoryName(fullDestination)!, Path.GetRandomFileName());
        Directory.CreateDirectory(temporary);
        try
        {
            foreach (var pack in packs)
            {
                string file = Path.Combine(temporary, pack.Key);
                Directory.CreateDirectory(Path.GetDirectoryName(file)!);
                using var output = new FileStream(file, FileMode.CreateNew, FileAccess.Write, FileShare.None);
                output.Write(pack.Value.Span);
            }

            File.WriteAllText(Path.Combine(temporary, "packs.txt"), string.Join('\n', packs.Keys) + "\n");
            SimDefSet loaded = SimDef.LoadDirectory(temporary, packs.Keys);
            if (loaded.ConfigSetHash != expected.ConfigSetHash)
            {
                throw new InvalidDataException("Baked pack readback changed the config identity.");
            }

            Directory.Move(temporary, fullDestination);
            return loaded;
        }
        finally
        {
            if (Directory.Exists(temporary))
            {
                Directory.Delete(temporary, recursive: true);
            }
        }
    }

    private static IEnumerable<string> EnumerateAuthoringFiles(string root)
    {
        var pending = new Stack<string>();
        pending.Push(root);
        while (pending.TryPop(out string? directory))
        {
            foreach (string entry in Directory.EnumerateFileSystemEntries(directory))
            {
                FileAttributes attributes = File.GetAttributes(entry);
                if ((attributes & FileAttributes.ReparsePoint) != 0)
                {
                    if ((attributes & FileAttributes.Directory) != 0 ||
                        Path.GetExtension(entry) is ".yaml" or ".yml")
                    {
                        throw new InvalidDataException($"Linked authoring input '{Path.GetRelativePath(root, entry)}'.");
                    }

                    continue;
                }

                if ((attributes & FileAttributes.Directory) != 0)
                {
                    pending.Push(entry);
                }
                else
                {
                    yield return entry;
                }
            }
        }
    }

    private static void ValidateYamlStructure(string source)
    {
        var parser = new Parser(new StringReader(source));
        int depth = 0;
        while (parser.MoveNext())
        {
            switch (parser.Current)
            {
                case AnchorAlias:
                case NodeEvent node when !node.Anchor.IsEmpty || !node.Tag.IsEmpty:
                    throw new InvalidDataException("YAML aliases, anchors and explicit tags are unsupported.");
                case MappingStart or SequenceStart:
                    if (++depth > 16)
                    {
                        throw new InvalidDataException("YAML nesting exceeds the supported depth.");
                    }

                    break;
                case MappingEnd or SequenceEnd:
                    depth--;
                    break;
            }
        }
    }

    // Provenance is checked here and never written to the pack, so citation edits keep the config identity.
    private static void ValidateProvenance(Fields meta)
    {
        if (meta.Text("schema_version") != "1")
        {
            throw new InvalidDataException("meta.schema_version must be 1.");
        }

        string status = meta.Text("status");
        if (status is not ("draft" or "calibrated" or "locked"))
        {
            throw new InvalidDataException("meta.status must be draft, calibrated or locked.");
        }

        string[] sources = meta.Texts("sources");
        _ = meta.Texts("estimates");
        meta.Finish();
        if (status != "draft" && sources.Length == 0)
        {
            throw new InvalidDataException("A calibrated or locked asset must cite at least one source.");
        }
    }

    private static void WriteAtmosphere(BinaryWriter writer, Fields fields)
    {
        writer.Write(fields.LengthM("origin_altitude"));
        writer.Write(fields.Unsigned("seed", 0));
        Fields? gust = fields.OptionalMapping("gust");
        writer.Write(gust is null ? 0u : 1u);
        var wind = fields.OptionalSequence("wind");
        writer.Write((uint)(wind?.Children.Count ?? 0));
        if (wind is not null)
        {
            foreach (YamlNode node in wind.Children)
            {
                var knot = new Fields(node);
                writer.Write(knot.LengthM("altitude"));
                WriteVector(writer, knot.Mapping("velocity"), "mps");
                knot.Finish();
            }
        }

        if (gust is not null)
        {
            WriteVector(writer, gust.Mapping("min"), "m");
            WriteVector(writer, gust.Mapping("max"), "m");
            writer.Write(gust.TimeS("start"));
            writer.Write(gust.TimeS("end"));
            WriteVector(writer, gust.Mapping("amplitude"), "mps");
            gust.Finish();
        }
    }

    private static void WriteTerrain(BinaryWriter writer, Fields fields)
    {
        writer.Write(fields.LengthM("min_x"));
        writer.Write(fields.LengthM("min_y"));
        writer.Write(fields.LengthM("max_x"));
        writer.Write(fields.LengthM("max_y"));
        writer.Write(fields.LengthM("origin_height"));
        writer.Write(fields.Slope("slope_x"));
        writer.Write(fields.Slope("slope_y"));
        writer.Write(fields.LengthM("roughness"));
        string material = fields.Text("material");
        if (!Enum.TryParse(material, out SurfaceMaterialId id) ||
            !Enum.IsDefined(id) || !string.Equals(id.ToString(), material, StringComparison.Ordinal))
        {
            throw new InvalidDataException($"Unknown material '{material}'.");
        }

        writer.Write((byte)id);
    }

    // Station airframes only; a table airframe leaves the key unread, which rejects it.
    private static GroundEffect? ReadGroundEffect(Fields fields)
    {
        if (fields.Has("aerodynamics") || fields.OptionalMapping("ground_effect") is not { } block)
        {
            return null;
        }

        var effect = new GroundEffect(block.LengthM("span"), block.Number("lift_gain_lin"));
        block.Finish();
        if (!(effect.SpanM > 0) || !(effect.LiftGainLin >= 0 && effect.LiftGainLin <= 1))
        {
            throw new InvalidDataException("ground_effect needs a positive span and a lift gain from 0 to 1.");
        }

        return effect;
    }

    private static ushort WriteAirframe(BinaryWriter writer, Fields fields)
    {
        // A table airframe takes no station keys: any that are present stay unread and are rejected.
        if (fields.OptionalMapping("aerodynamics") is { } aerodynamics)
        {
            return WriteTableAirframe(writer, fields, aerodynamics);
        }

        writer.Write(fields.Number("mass_kg"));
        Fields inertia = fields.Mapping("inertia");
        writer.Write(inertia.Number("x_kg_m2"));
        writer.Write(inertia.Number("y_kg_m2"));
        writer.Write(inertia.Number("z_kg_m2"));
        double? productXz = inertia.OptionalNumber("xz_kg_m2");
        inertia.Finish();
        double? fullProductXz = null;
        writer.Write(fields.Number("maximum_thrust_n"));
        double thrustLag = fields.OptionalTimeS("thrust_lag");
        if (thrustLag < 0)
        {
            throw new InvalidDataException("The thrust time constant must be nonnegative.");
        }

        Fields? fuel = fields.OptionalMapping("fuel");
        Fields? control = fields.OptionalMapping("control");
        Fields? thrustTable = fields.OptionalMapping("thrust_table");
        string basis = fields.OptionalText("induced_drag_basis") ?? "lift_increment";
        if (basis is not ("lift_increment" or "total_lift"))
        {
            throw new InvalidDataException("induced_drag_basis must be lift_increment or total_lift.");
        }

        bool totalLift = basis == "total_lift";
        if (fuel is not null)
        {
            // Read here so that the product of inertia is stated for both fuel states or for neither.
            fullProductXz = fuel.PeekMapping("full_inertia").OptionalNumber("xz_kg_m2");
            if (productXz.HasValue != fullProductXz.HasValue)
            {
                throw new InvalidDataException("Give xz_kg_m2 in both inertia and fuel.full_inertia, or in neither.");
            }
        }

        bool coupled = (productXz ?? 0) != 0 || (fullProductXz ?? 0) != 0;
        using var extensions = new MemoryStream();
        using var extensionWriter = new BinaryWriter(extensions);
        Fields horizontal = fields.Mapping("horizontal_tail");
        Fields vertical = fields.Mapping("vertical_tail");
        double horizontalLag = horizontal.OptionalTimeS("flow_lag");
        double verticalLag = vertical.OptionalTimeS("flow_lag");
        if (horizontalLag < 0 || verticalLag < 0)
        {
            throw new InvalidDataException("Tail airflow time constants must be nonnegative.");
        }

        bool hasLag = horizontalLag > 0 || verticalLag > 0;
        bool hasExtensions = WriteStation(writer, extensionWriter, fields.Mapping("right_wing"), canLift: true);
        hasExtensions |= WriteStation(writer, extensionWriter, horizontal, canLift: true);
        hasExtensions |= WriteStation(writer, extensionWriter, vertical, canLift: true);
        hasExtensions |= WriteStation(writer, extensionWriter, fields.Mapping("fuselage"), canLift: false);
        if (hasExtensions || hasLag || thrustLag > 0 || fuel is not null || control is not null ||
            thrustTable is not null || totalLift || coupled)
        {
            writer.Write(extensions.GetBuffer().AsSpan(0, (int)extensions.Length));
        }

        if (thrustTable is not null || totalLift || coupled)
        {
            writer.Write(horizontalLag);
            writer.Write(verticalLag);
            writer.Write(thrustLag);
            writer.Write((byte)(fuel is null ? 0 : 1));
            if (fuel is not null)
            {
                WriteFuel(writer, fuel);
            }

            if (coupled)
            {
                writer.Write((byte)(totalLift ? 1 : 0));
            }

            if (totalLift || coupled)
            {
                writer.Write((byte)(thrustTable is null ? 0 : 1));
            }

            if (thrustTable is not null)
            {
                WriteThrustTable(writer, thrustTable);
            }

            writer.Write((byte)(control is null ? 0 : 1));
            if (control is not null)
            {
                WriteControl(writer, control);
            }

            if (coupled)
            {
                writer.Write(productXz ?? 0);
                writer.Write(fullProductXz ?? 0);
                return 9;
            }

            return totalLift ? (ushort)8 : (ushort)7;
        }

        if (control is not null)
        {
            writer.Write(horizontalLag);
            writer.Write(verticalLag);
            writer.Write(thrustLag);
            writer.Write((byte)(fuel is null ? 0 : 1));
            if (fuel is not null)
            {
                WriteFuel(writer, fuel);
            }

            WriteControl(writer, control);
            return 6;
        }

        if (fuel is not null)
        {
            writer.Write(horizontalLag);
            writer.Write(verticalLag);
            writer.Write(thrustLag);
            WriteFuel(writer, fuel);
            return 5;
        }

        if (thrustLag > 0)
        {
            writer.Write(horizontalLag);
            writer.Write(verticalLag);
            writer.Write(thrustLag);
            return 4;
        }

        if (hasLag)
        {
            writer.Write(horizontalLag);
            writer.Write(verticalLag);
            return 3;
        }

        return hasExtensions ? (ushort)2 : (ushort)1;
    }

    // Payload schema 10: mass, inertia, thrust and its lag, the two products of inertia, optional fuel and thrust
    // table, the aerodynamic tables and the optional control block.
    private static ushort WriteTableAirframe(BinaryWriter writer, Fields fields, Fields aerodynamics)
    {
        writer.Write(fields.Number("mass_kg"));
        Fields inertia = fields.Mapping("inertia");
        writer.Write(inertia.Number("x_kg_m2"));
        writer.Write(inertia.Number("y_kg_m2"));
        writer.Write(inertia.Number("z_kg_m2"));
        double? productXz = inertia.OptionalNumber("xz_kg_m2");
        inertia.Finish();
        writer.Write(fields.Number("maximum_thrust_n"));
        double thrustLag = fields.OptionalTimeS("thrust_lag");
        if (thrustLag < 0)
        {
            throw new InvalidDataException("The thrust time constant must be nonnegative.");
        }

        writer.Write(thrustLag);
        Fields? fuel = fields.OptionalMapping("fuel");
        Fields? control = fields.OptionalMapping("control");
        Fields? thrustTable = fields.OptionalMapping("thrust_table");
        double? fullProductXz = fuel?.PeekMapping("full_inertia").OptionalNumber("xz_kg_m2");
        if (fuel is not null && productXz.HasValue != fullProductXz.HasValue)
        {
            throw new InvalidDataException("Give xz_kg_m2 in both inertia and fuel.full_inertia, or in neither.");
        }

        writer.Write(productXz ?? 0);
        writer.Write(fullProductXz ?? 0);
        writer.Write((byte)(fuel is null ? 0 : 1));
        if (fuel is not null)
        {
            WriteFuel(writer, fuel);
        }

        writer.Write((byte)(thrustTable is null ? 0 : 1));
        if (thrustTable is not null)
        {
            WriteThrustTable(writer, thrustTable);
        }

        Aerodynamics(aerodynamics).Write(writer);
        writer.Write((byte)(control is null ? 0 : 1));
        if (control is not null)
        {
            WriteControl(writer, control);
        }

        return 10;
    }

    // The `aerodynamics` block on its own.
    internal static AerodynamicTables ReadAerodynamics(string yamlMapping)
    {
        ValidateYamlStructure(yamlMapping);
        var yaml = new YamlStream();
        yaml.Load(new StringReader(yamlMapping));
        if (yaml.Documents.Count != 1)
        {
            throw new InvalidDataException("Aerodynamics need exactly one YAML document.");
        }

        return Aerodynamics(new Fields(yaml.Documents[0].RootNode));
    }

    private static AerodynamicTables Aerodynamics(Fields fields)
    {
        Fields reference = fields.Mapping("reference");
        var geometry = new ReferenceGeometry(reference.Number("area_m2"), reference.LengthM("span"),
            reference.LengthM("chord"));
        reference.Finish();
        Fields point = fields.Mapping("moment_reference");
        var moment = new Vec3d(point.LengthM("x"), point.LengthM("y"), point.LengthM("z"));
        point.Finish();
        Fields travel = fields.Mapping("surface_limits");
        var limits = new SurfaceLimits(travel.AngleRad("roll"), travel.AngleRad("pitch"), travel.AngleRad("yaw"));
        travel.Finish();
        AngleRange Range(string name)
        {
            Fields range = fields.Mapping(name);
            var found = new AngleRange(range.AngleRad("minimum"), range.AngleRad("maximum"));
            range.Finish();
            return found;
        }

        AngleRange alpha = Range("alpha_range");
        AngleRange beta = Range("beta_range");
        YamlSequenceNode terms = fields.OptionalSequence("terms") ??
            throw new InvalidDataException("Aerodynamics need terms.");
        fields.Finish();
        if (terms.Children.Count > AerodynamicTables.MaximumTerms)
        {
            throw new InvalidDataException("Too many aerodynamic terms.");
        }

        AeroTerm[] read = terms.Children.Select(node => Term(new Fields(node))).ToArray();
        try
        {
            return new AerodynamicTables(geometry, moment, limits, alpha, beta, read);
        }
        catch (ArgumentException error)
        {
            throw new InvalidDataException(error.Message, error);
        }
    }

    private static AeroTerm Term(Fields term)
    {
        string name = term.Text("coefficient");
        int coefficient = Array.IndexOf(CoefficientNames, name);
        string rateName = term.OptionalText("rate") ?? "none";
        int rate = Array.IndexOf(RateNames, rateName);
        if (coefficient < 0 || rate < 0)
        {
            throw new InvalidDataException($"Unknown coefficient '{name}' or rate '{rateName}'.");
        }

        var axes = new List<AeroAxis>();
        foreach (YamlNode node in term.OptionalSequence("axes")?.Children ?? Enumerable.Empty<YamlNode>())
        {
            var axis = new Fields(node);
            string variable = axis.Text("variable");
            int id = Array.IndexOf(VariableNames, variable);
            if (id < 0)
            {
                throw new InvalidDataException($"Unknown table variable '{variable}'.");
            }

            double[] points = (AeroVariable)id == AeroVariable.Mach
                ? axis.Numbers("breakpoints_lin")
                : axis.Angles("breakpoints");
            axis.Finish();
            axes.Add(new AeroAxis((AeroVariable)id, points));
        }

        double[] values = term.Numbers("values");
        term.Finish();
        return new AeroTerm((AeroCoefficient)coefficient, (AeroRate)rate, axes.ToArray(), values);
    }

    private static readonly string[] CoefficientNames = ["cx", "cy", "cz", "cl", "cm", "cn"];
    private static readonly string[] RateNames = ["none", "roll", "pitch", "yaw"];
    private static readonly string[] VariableNames = ["alpha", "beta", "elevator", "aileron", "rudder", "mach"];

    private static ushort WriteOrdnance(BinaryWriter writer, Fields fields)
    {
        double mass = fields.Number("mass_kg");
        Fields inertia = fields.Mapping("inertia");
        double axial = inertia.Number("axial_kg_m2");
        double transverse = inertia.Number("transverse_kg_m2");
        inertia.Finish();
        double area = fields.Number("reference_area_m2");
        double length = fields.LengthM("reference_length");
        double cxK = fields.Number("cx_k_lin");
        OrdnanceDragCurve curve = ReadDragCurve(fields.OptionalSequence("drag_curve") ??
            throw new InvalidDataException("Missing key 'drag_curve'."));
        double distance = fields.LengthM("dist_from_cm_to_stab");
        Fields dampingFields = fields.Mapping("wdk");
        var damping = new Vec3d(dampingFields.Number("x_lin"), dampingFields.Number("y_lin"),
            dampingFields.Number("z_lin"));
        dampingFields.Finish();
        Fields? motorFields = fields.OptionalMapping("motor");
        OrdnanceMotor? motor = motorFields is null ? null : ReadMotor(motorFields);
        Fields? guidanceFields = fields.OptionalMapping("guidance");
        OrdnanceGuidance? guidance = guidanceFields is null ? null : ReadGuidance(guidanceFields);
        Fields? aerodynamicsFields = fields.OptionalMapping("aerodynamics");
        OrdnanceAerodynamics? aerodynamics = aerodynamicsFields is null ? null : ReadAerodynamics(aerodynamicsFields);
        OrdnanceDefinition definition;
        try
        {
            definition = new OrdnanceDefinition(mass, axial, transverse, area, length, cxK, curve, distance, damping,
                motor, guidance, aerodynamics);
        }
        catch (ArgumentException error)
        {
            throw new InvalidDataException(error.Message, error);
        }

        writer.Write(definition.MassKg);
        writer.Write(definition.InertiaAxialKgM2);
        writer.Write(definition.InertiaTransverseKgM2);
        writer.Write(definition.ReferenceAreaM2);
        writer.Write(definition.ReferenceLengthM);
        writer.Write(definition.CxKLin);
        writer.Write(definition.DistFromCmToStabM);
        writer.Write(definition.WdkLin.X);
        writer.Write(definition.WdkLin.Y);
        writer.Write(definition.WdkLin.Z);
        ReadOnlySpan<OrdnanceDragKnot> knots = definition.DragCurve.Knots;
        writer.Write((uint)knots.Length);
        for (int index = 0; index < knots.Length; index++)
        {
            writer.Write(knots[index].Mach);
            writer.Write(knots[index].CdLin);
        }

        writer.Write(definition.Motor is null ? (byte)0 : (byte)1);
        if (definition.Motor is { } burnedMotor)
        {
            ReadOnlySpan<OrdnanceMotorStage> stages = burnedMotor.Stages;
            writer.Write((uint)stages.Length);
            for (int index = 0; index < stages.Length; index++)
            {
                OrdnanceMotorStage stage = stages[index];
                writer.Write(stage.DelayS);
                writer.Write(stage.BurnTimeS);
                writer.Write(stage.PropellantKg);
                writer.Write(stage.ThrustSeaLevelN);
                writer.Write(stage.ThrustVacuumN);
            }
        }

        if (definition.Guidance is not { } guided || definition.Aerodynamics is not { } aero)
        {
            return 1;
        }

        writer.Write(aero.CnAlphaPerRad);
        writer.Write(aero.CnMaxLin);
        writer.Write(aero.InducedDragLin);
        writer.Write(aero.CnDeltaPerRad);
        writer.Write(aero.FinControlLimitRad);
        writer.Write(aero.FinLeverM);
        writer.Write(aero.FinSlewRateRadPerS);
        writer.Write((byte)guided.Mode);
        writer.Write(guided.NavigationConstantLin);
        writer.Write(guided.MaximumAccelerationMps2);
        writer.Write(guided.MidcourseRateHz);
        writer.Write(guided.TerminalRateHz);
        writer.Write(guided.AttitudeGainPerS);
        writer.Write(guided.RateTimeConstantS);
        writer.Write(guided.TvcMaximumAngleRad);
        writer.Write(guided.TvcSlewRateRadPerS);
        writer.Write(guided.TvcLeverM);
        return 3;
    }

    private static OrdnanceAerodynamics ReadAerodynamics(Fields fields)
    {
        double cnAlpha = fields.Number("cn_alpha_per_rad");
        double cnMax = fields.Number("cn_max_lin");
        double inducedDrag = fields.Number("induced_drag_lin");
        double cnDelta = fields.Number("cn_delta_per_rad");
        double finLimit = fields.AngleRad("fin_control_limit");
        double finLever = fields.LengthM("fin_lever");
        double finSlew = fields.Number("fin_slew_rate_rad_per_s");
        fields.Finish();
        try
        {
            return new OrdnanceAerodynamics(cnAlpha, cnMax, inducedDrag, cnDelta, finLimit, finLever, finSlew);
        }
        catch (ArgumentException error)
        {
            throw new InvalidDataException(error.Message, error);
        }
    }

    private static OrdnanceGuidance ReadGuidance(Fields fields)
    {
        string modeText = fields.Text("mode");
        GuidanceMode mode = modeText switch
        {
            "pn" => GuidanceMode.Pn,
            "apn" => GuidanceMode.Apn,
            _ => throw new InvalidDataException($"Unknown guidance mode '{modeText}'.")
        };
        double navigation = fields.Number("navigation_constant_lin");
        double maximumAcceleration = fields.Number("maximum_acceleration_mps2");
        double midcourseRate = fields.Number("midcourse_rate_hz");
        double terminalRate = fields.Number("terminal_rate_hz");
        double attitudeGain = fields.Number("attitude_gain_per_s");
        double rateTimeConstant = fields.TimeS("rate_time_constant");
        Fields tvc = fields.Mapping("tvc");
        double maximumAngle = tvc.AngleRad("maximum_angle");
        double slewRate = tvc.Number("slew_rate_rad_per_s");
        double lever = tvc.LengthM("lever");
        tvc.Finish();
        fields.Finish();
        try
        {
            return new OrdnanceGuidance(mode, navigation, maximumAcceleration, midcourseRate, terminalRate,
                attitudeGain, rateTimeConstant, maximumAngle, slewRate, lever);
        }
        catch (ArgumentException error)
        {
            throw new InvalidDataException(error.Message, error);
        }
    }

    private static OrdnanceDragCurve ReadDragCurve(YamlSequenceNode nodes)
    {
        var knots = new OrdnanceDragKnot[nodes.Children.Count];
        for (int index = 0; index < knots.Length; index++)
        {
            var knot = new Fields(nodes.Children[index]);
            knots[index] = new OrdnanceDragKnot(knot.Number("mach"), knot.Number("cd_lin"));
            knot.Finish();
        }

        try
        {
            return new OrdnanceDragCurve(knots);
        }
        catch (ArgumentException error)
        {
            throw new InvalidDataException(error.Message, error);
        }
    }

    private static OrdnanceMotor ReadMotor(Fields motor)
    {
        YamlSequenceNode stages = motor.OptionalSequence("stages") ??
            throw new InvalidDataException("A motor needs stages.");
        motor.Finish();
        var read = new OrdnanceMotorStage[stages.Children.Count];
        for (int index = 0; index < read.Length; index++)
        {
            var stage = new Fields(stages.Children[index]);
            read[index] = new OrdnanceMotorStage(stage.OptionalTimeS("delay"), stage.TimeS("burn_time"),
                stage.Number("propellant_kg"), stage.Number("thrust_sea_level_n"),
                stage.Number("thrust_vacuum_n"));
            stage.Finish();
        }

        try
        {
            return new OrdnanceMotor(read);
        }
        catch (ArgumentException error)
        {
            throw new InvalidDataException(error.Message, error);
        }
    }

    private static void WriteFuel(BinaryWriter writer, Fields fuel)
    {
        writer.Write(fuel.Number("capacity_kg"));
        writer.Write(fuel.Number("maximum_flow_kg_per_s"));
        Fields full = fuel.Mapping("full_inertia");
        writer.Write(full.Number("x_kg_m2"));
        writer.Write(full.Number("y_kg_m2"));
        writer.Write(full.Number("z_kg_m2"));
        full.OptionalNumber("xz_kg_m2");
        full.Finish();
        writer.Write(fuel.LengthM("full_cg_shift_x"));
        fuel.Finish();
    }

    private static void WriteThrustTable(BinaryWriter writer, Fields table)
    {
        double[] machs = table.Numbers("mach");
        YamlSequenceNode rows = table.OptionalSequence("rows") ??
            throw new InvalidDataException("A thrust table needs rows.");
        table.Finish();
        writer.Write((uint)rows.Children.Count);
        writer.Write((uint)machs.Length);
        foreach (double mach in machs)
        {
            writer.Write(mach);
        }

        foreach (YamlNode node in rows.Children)
        {
            var row = new Fields(node);
            writer.Write(row.LengthM("altitude"));
            double[] multipliers = row.Numbers("multiplier_lin");
            row.Finish();
            if (multipliers.Length != machs.Length)
            {
                throw new InvalidDataException("Each thrust table row needs one multiplier per Mach breakpoint.");
            }

            foreach (double multiplier in multipliers)
            {
                writer.Write(multiplier);
            }
        }
    }

    private static void WriteControl(BinaryWriter writer, Fields control)
    {
        string mode = control.Text("mode");
        int id = Array.IndexOf(ControlModes, mode);
        if (id < 0)
        {
            throw new InvalidDataException($"Unknown control mode '{mode}'.");
        }

        writer.Write((byte)id);
        Fields actuators = control.Mapping("actuators");
        writer.Write(actuators.Number("pitch_slew_rad_per_s"));
        writer.Write(actuators.Number("roll_slew_rad_per_s"));
        writer.Write(actuators.Number("yaw_slew_rad_per_s"));
        actuators.Finish();
        Fields? damping = id == 0 ? null : control.Mapping("damping");
        writer.Write(damping?.Number("pitch_s") ?? 0);
        writer.Write(damping?.Number("roll_s") ?? 0);
        writer.Write(damping?.Number("yaw_s") ?? 0);
        damping?.Finish();
        YamlSequenceNode? schedule = id == 0 ? null : control.OptionalSequence("gain_schedule");
        if (schedule?.Children.Count == 1)
        {
            throw new InvalidDataException("A gain schedule needs zero or at least two knots.");
        }

        double previousPressure = -1;
        double previousGain = double.PositiveInfinity;
        writer.Write((uint)(schedule?.Children.Count ?? 0));
        foreach (YamlNode node in schedule?.Children ?? Enumerable.Empty<YamlNode>())
        {
            var knot = new Fields(node);
            double pressure = knot.Number("dynamic_pressure_pa");
            double gain = knot.Number("gain_multiplier_lin");
            if (pressure < 0 || pressure <= previousPressure || gain < 0 || gain >= previousGain)
            {
                throw new InvalidDataException("Gain schedule requires nonnegative values, rising pressure and strictly falling gain.");
            }

            writer.Write(pressure);
            writer.Write(gain);
            previousPressure = pressure;
            previousGain = gain;
            knot.Finish();
        }

        if (id == 2)
        {
            Fields load = control.Mapping("load_factor");
            writer.Write(load.Number("maximum_lin"));
            writer.Write(load.Number("minimum_lin"));
            writer.Write(load.Number("knee_lin"));
            writer.Write(load.Number("proportional_lin"));
            writer.Write(load.Number("integral_per_s"));
            load.Finish();
            Fields alpha = control.Mapping("angle_of_attack");
            writer.Write(alpha.AngleRad("maximum"));
            writer.Write(alpha.AngleRad("minimum"));
            writer.Write(alpha.Number("knee_lin"));
            writer.Write(alpha.Number("gain_per_rad"));
            alpha.Finish();
        }

        control.Finish();
    }

    private static bool WriteStation(BinaryWriter writer, BinaryWriter extensionWriter, Fields fields, bool canLift)
    {
        WriteVector(writer, fields.Mapping("offset"), "m");
        writer.Write(fields.Number("area_m2"));
        writer.Write(canLift ? fields.Number("lift_zero_lin") : 0);
        writer.Write(canLift ? fields.Number("lift_slope_per_rad") : 0);
        writer.Write(fields.Number("drag_zero_lin"));
        writer.Write(canLift ? fields.Number("induced_drag_lin") : 0);
        writer.Write(canLift ? fields.AngleRad("incidence_limit") : 0);
        writer.Write(canLift ? fields.AngleRad("control_limit") : 0);
        Fields? stall = canLift ? fields.OptionalMapping("post_stall") : null;
        YamlSequenceNode? mach = fields.OptionalSequence("mach_curve");
        fields.Finish();
        if (mach is not null && mach.Children.Count < 2)
        {
            throw new InvalidDataException("A Mach curve must have at least two knots.");
        }

        extensionWriter.Write(stall is null ? (byte)0 : (byte)1);
        extensionWriter.Write((uint)(mach?.Children.Count ?? 0));
        if (stall is not null)
        {
            extensionWriter.Write(stall.AngleRad("plateau_incidence"));
            extensionWriter.Write(stall.Number("residual_lift_lin"));
            extensionWriter.Write(stall.Number("drag_rise_lin"));
            stall.Finish();
        }

        if (mach is not null)
        {
            foreach (YamlNode node in mach.Children)
            {
                var knot = new Fields(node);
                extensionWriter.Write(knot.Number("mach"));
                extensionWriter.Write(knot.Number("lift_multiplier_lin"));
                extensionWriter.Write(knot.Number("wave_drag_lin"));
                knot.Finish();
            }
        }

        return stall is not null || mach is not null;
    }

    private static void WriteVector(BinaryWriter writer, Fields fields, string unit)
    {
        foreach (string axis in new[] { "x", "y", "z" })
        {
            writer.Write(unit == "m" ? fields.LengthM(axis) : fields.Number($"{axis}_mps"));
        }

        fields.Finish();
    }

    private sealed class Fields
    {
        private readonly Dictionary<string, YamlNode> values = new(StringComparer.Ordinal);

        public Fields(YamlNode node)
        {
            if (node is not YamlMappingNode map)
            {
                throw new InvalidDataException("Expected a mapping.");
            }

            foreach (var field in map.Children)
            {
                if (field.Key is not YamlScalarNode { Value: string name } || !values.TryAdd(name, field.Value))
                {
                    throw new InvalidDataException("Expected unique scalar mapping keys.");
                }
            }
        }

        public string Text(string name) =>
            Take(name) is YamlScalarNode { Value: string value } ? value : throw new InvalidDataException($"Expected scalar '{name}'.");

        public string? OptionalText(string name) => values.ContainsKey(name) ? Text(name) : null;

        public double Number(string name) => ParseNumber(Text(name), name);

        public double? OptionalNumber(string name)
        {
            if (!values.ContainsKey(name))
            {
                return null;
            }

            return Number(name);
        }

        public double LengthM(string name) => Quantity(name, "m", "nm", 1852);

        public double TimeS(string name) => Quantity(name, "s", "ms", 0.001);

        public double OptionalTimeS(string name) =>
            values.ContainsKey($"{name}_s") || values.ContainsKey($"{name}_ms") ? TimeS(name) : 0;

        public double AngleRad(string name) => Quantity(name, "rad", "deg", Math.PI / 180);

        public double Slope(string name)
        {
            double radians = Quantity(name, "rad", "deg", Math.PI / 180);
            if (!(Math.Abs(radians) < Math.PI / 2))
            {
                throw new InvalidDataException($"'{name}' must be between vertical slopes.");
            }

            return Math.Tan(radians);
        }

        public ulong Unsigned(string name, ulong fallback)
        {
            if (!values.ContainsKey(name))
            {
                return fallback;
            }

            return ulong.TryParse(Text(name), NumberStyles.None, CultureInfo.InvariantCulture, out ulong value)
                ? value : throw new InvalidDataException($"Expected an unsigned integer for '{name}'.");
        }

        public Fields Mapping(string name) => new(Take(name));

        // Reads a mapping and leaves it to be consumed later.
        public Fields PeekMapping(string name) => values.TryGetValue(name, out var node)
            ? new Fields(node)
            : throw new InvalidDataException($"Missing key '{name}'.");

        public Fields? OptionalMapping(string name) => values.Remove(name, out var node) ? new Fields(node) : null;

        public string[] Texts(string name) =>
            (OptionalSequence(name) ?? throw new InvalidDataException($"Expected sequence '{name}'."))
            .Children.Select(node => node is YamlScalarNode { Value: string value } && !string.IsNullOrWhiteSpace(value)
                ? value
                : throw new InvalidDataException($"Expected non-empty text entries in '{name}'.")).ToArray();

        public double[] Numbers(string name) =>
            (OptionalSequence(name) ?? throw new InvalidDataException($"Expected sequence '{name}'."))
            .Children.Select(node => node is YamlScalarNode { Value: string value }
                ? ParseNumber(value, name)
                : throw new InvalidDataException($"Expected numbers in '{name}'.")).ToArray();

        // A list of angles in `name_rad` or `name_deg`.
        public double[] Angles(string name)
        {
            bool radians = values.ContainsKey($"{name}_rad");
            if (radians && values.ContainsKey($"{name}_deg"))
            {
                throw new InvalidDataException($"Multiple units supplied for '{name}'.");
            }

            return radians ? Numbers($"{name}_rad") : Numbers($"{name}_deg").Select(value => value * Math.PI / 180).ToArray();
        }

        // Looks without consuming the key.
        public bool Has(string name) => values.ContainsKey(name);

        public YamlSequenceNode? OptionalSequence(string name)
        {
            if (!values.Remove(name, out var node))
            {
                return null;
            }

            return node as YamlSequenceNode ?? throw new InvalidDataException($"Expected sequence '{name}'.");
        }

        public void Finish()
        {
            if (values.Count != 0)
            {
                throw new InvalidDataException($"Unknown key '{values.Keys.First()}'.");
            }
        }

        private YamlNode Take(string name) => values.Remove(name, out var node)
            ? node : throw new InvalidDataException($"Missing key '{name}'.");

        private double Quantity(string name, string baseUnit, string alternativeUnit, double factor)
        {
            string primary = $"{name}_{baseUnit}";
            string alternative = $"{name}_{alternativeUnit}";
            if (values.ContainsKey(primary))
            {
                if (values.ContainsKey(alternative))
                {
                    throw new InvalidDataException($"Multiple units supplied for '{name}'.");
                }

                return Number(primary);
            }

            double scaled = Number(alternative) * factor;
            return double.IsFinite(scaled) ? scaled : throw new InvalidDataException($"'{name}' overflows after SI conversion.");
        }

        private static double ParseNumber(string text, string name) =>
            double.TryParse(text, NumberStyles.Float, CultureInfo.InvariantCulture, out double value) && double.IsFinite(value)
                ? value : throw new InvalidDataException($"Expected a finite number for '{name}'.");
    }
}
