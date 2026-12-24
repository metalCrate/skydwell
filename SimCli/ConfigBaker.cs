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

    private static readonly string[] KnownComponentTypes =
    [
        "airframe_aero",
        "engine_thrust_table",
        "control_system",
        "landing_gear",
        "rcs_profile",
        "ordnance_aero",
        "ordnance_motor",
        "ordnance_guidance",
        "ordnance_seeker",
        "ballistic_decoy",
        "chaff_obscuration",
        "radar_aperture",
        "rf_waveform",
        "rf_receiver",
        "radar_tracker",
        "rf_front_end",
        "rf_ccm",
        "ew_jammer",
    ];

    private static readonly StringComparer ComponentPathComparer =
        OperatingSystem.IsWindows() ? StringComparer.OrdinalIgnoreCase : StringComparer.Ordinal;

    private const int MaxYamlCharacters = 1024 * 1024;
    private const int MaxComponentDepth = 4;

    // Schema-valid IMM values written into the fixed base tracker payload when `imm:` is
    // omitted for a non-IMM tier (alpha_beta / raw_blip). They keep the base binary layout
    // unchanged. AlphaBeta reuses cv_process_noise_m2ps3 as its predict inflation drive and
    // initial_vel_sigma_mps for initial velocity variance; RawBlip ignores all six, and the
    // other four fields remain inert for both non-IMM tiers.
    private const double NonImmDefaultCvProcessNoiseM2ps3 = 2.0;
    private const double NonImmDefaultCaProcessNoiseM2ps5 = 20.0;
    private const double NonImmDefaultTransitionCvToCv = 0.96;
    private const double NonImmDefaultTransitionCaToCa = 0.92;
    private const double NonImmDefaultInitialVelSigmaMps = 40.0;
    private const double NonImmDefaultInitialAccelSigmaMps2 = 20.0;

    public static SortedDictionary<string, ReadOnlyMemory<byte>> BakeDirectory(string sourceRoot)
    {
        string root = Path.GetFullPath(sourceRoot);
        Func<string, string> resolver = CreateFileComponentResolver(root);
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
                string source = ReadBoundedYaml(reader);
                YamlMappingNode rootNode = ParseRoot(source);
                string relative = Path.GetRelativePath(root, file);
                bool hasRole = HasMappingKey(rootNode, "role");
                bool hasComponent = HasMappingKey(rootNode, "component");
                if (hasRole == hasComponent)
                {
                    throw new InvalidDataException(hasRole
                        ? "A YAML asset cannot contain both 'role' and 'component'."
                        : "Each YAML asset must contain either 'role' or 'component'.");
                }

                if (hasComponent)
                {
                    var context = new ComponentResolutionContext(resolver);
                    context.ValidateStandaloneComponent(rootNode, SimDef.NormalizePackPath(relative));
                    continue;
                }

                string packPath = SimDef.NormalizePackPath(Path.ChangeExtension(relative, ".simdef"));
                if (!packs.TryAdd(packPath, BakeParsedRoot(rootNode, resolver)))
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

    private static string ReadBoundedYaml(TextReader reader)
    {
        var buffer = new char[MaxYamlCharacters + 1];
        int length = reader.ReadBlock(buffer, 0, buffer.Length);
        if (length > MaxYamlCharacters)
        {
            throw new InvalidDataException("YAML asset exceeds the supported size.");
        }

        return new string(buffer, 0, length);
    }

    private static YamlMappingNode ParseRoot(string source)
    {
        if (source.Length > MaxYamlCharacters)
        {
            throw new InvalidDataException("YAML asset exceeds the supported size.");
        }

        try
        {
            ValidateYamlStructure(source);
            var yaml = new YamlStream();
            yaml.Load(new StringReader(source));
            if (yaml.Documents.Count != 1)
            {
                throw new InvalidDataException("Each asset must contain exactly one YAML document.");
            }

            return yaml.Documents[0].RootNode as YamlMappingNode
                ?? throw new InvalidDataException("Expected a mapping.");
        }
        catch (YamlException error)
        {
            throw new InvalidDataException($"Invalid YAML: {error.Message}", error);
        }
    }

    private static Func<string, string> CreateFileComponentResolver(string root)
    {
        string fullRoot = Path.GetFullPath(root);
        return normalizedPath =>
        {
            try
            {
                string normalized = SimDef.NormalizePackPath(normalizedPath);
                if (!string.Equals(normalized, normalizedPath, StringComparison.Ordinal))
                {
                    throw new InvalidDataException("A component reference must already be normalized.");
                }

                FileAttributes rootAttributes = File.GetAttributes(fullRoot);
                if ((rootAttributes & FileAttributes.ReparsePoint) != 0)
                {
                    throw new InvalidDataException("The component source root must not be a link.");
                }

                if ((rootAttributes & FileAttributes.Directory) == 0)
                {
                    throw new InvalidDataException("The component source root must be a directory.");
                }

                string[] parts = normalized.Split('/');
                string current = fullRoot;
                for (int index = 0; index < parts.Length; index++)
                {
                    current = Path.Combine(current, parts[index]);
                    string full = Path.GetFullPath(current);
                    string relative = Path.GetRelativePath(fullRoot, full);
                    if (relative == "." || Path.IsPathRooted(relative) || relative == ".." ||
                        relative.StartsWith($"..{Path.DirectorySeparatorChar}", StringComparison.Ordinal) ||
                        relative.StartsWith($"..{Path.AltDirectorySeparatorChar}", StringComparison.Ordinal))
                    {
                        throw new InvalidDataException($"Component reference '{normalized}' escapes the authoring root.");
                    }

                    FileAttributes attributes = File.GetAttributes(full);
                    if ((attributes & FileAttributes.ReparsePoint) != 0)
                    {
                        throw new InvalidDataException($"Component reference '{normalized}' must not traverse links.");
                    }

                    bool directory = (attributes & FileAttributes.Directory) != 0;
                    if ((index < parts.Length - 1 && !directory) || (index == parts.Length - 1 && directory))
                    {
                        throw new InvalidDataException($"Component reference '{normalized}' is not a regular file under the authoring root.");
                    }

                    current = full;
                }

                using var reader = File.OpenText(current);
                string source = ReadBoundedYaml(reader);
                ValidateYamlStructure(source);
                return source;
            }
            catch (InvalidDataException)
            {
                throw;
            }
            catch (Exception error) when (error is IOException or UnauthorizedAccessException or ArgumentException or NotSupportedException or YamlException)
            {
                throw new InvalidDataException($"Unable to load component '{normalizedPath}': {error.Message}", error);
            }
        };
    }

    private static List<KeyValuePair<string, YamlNode>> GetMappingEntries(YamlMappingNode mapping)
    {
        var entries = new List<KeyValuePair<string, YamlNode>>();
        foreach (var pair in mapping.Children)
        {
            if (pair.Key is not YamlScalarNode { Value: string key })
            {
                throw new InvalidDataException("Expected scalar mapping keys.");
            }

            entries.Add(new KeyValuePair<string, YamlNode>(key, pair.Value));
        }

        return entries;
    }

    private static bool HasMappingKey(YamlMappingNode mapping, string name)
    {
        foreach (YamlNode keyNode in mapping.Children.Keys)
        {
            if (keyNode is YamlScalarNode { Value: string key } &&
                string.Equals(key, name, StringComparison.Ordinal))
            {
                return true;
            }
        }

        return false;
    }

    private static bool TryGetMappingScalar(YamlMappingNode mapping, string name, out string value)
    {
        foreach (var pair in mapping.Children)
        {
            if (pair.Key is YamlScalarNode { Value: string key } &&
                string.Equals(key, name, StringComparison.Ordinal))
            {
                if (pair.Value is YamlScalarNode { Value: string text })
                {
                    value = text;
                    return true;
                }

                value = string.Empty;
                return false;
            }
        }

        value = string.Empty;
        return false;
    }

    private static bool IsKnownComponentType(string type) => Array.IndexOf(KnownComponentTypes, type) >= 0;

    internal static void ValidateComponentReferenceDepth(int activeComponentCount)
    {
        if (activeComponentCount >= MaxComponentDepth)
        {
            throw new InvalidDataException($"Component nesting exceeds the maximum depth of {MaxComponentDepth}.");
        }
    }

    private static string? ExpectedComponentType(string ownerKind, string fieldKey) => (ownerKind, fieldKey) switch
    {
        ("airframe", "aerodynamics") => "airframe_aero",
        ("airframe", "thrust_table") => "engine_thrust_table",
        ("airframe", "control") => "control_system",
        ("airframe", "landing_gear") => "landing_gear",
        ("airframe", "rcs") => "rcs_profile",
        ("ordnance", "aero") => "ordnance_aero",
        ("ordnance", "motor") => "ordnance_motor",
        ("ordnance", "guidance") => "ordnance_guidance",
        ("ordnance", "seeker") => "ordnance_seeker",
        ("ordnance", "rcs") => "rcs_profile",
        ("ballistic", "rcs") => "rcs_profile",
        ("ballistic", "decoy") => "ballistic_decoy",
        ("ballistic", "chaff_obscuration") => "chaff_obscuration",
        ("radar", "aperture") => "radar_aperture",
        ("radar", "waveform") => "rf_waveform",
        ("radar", "receiver") => "rf_receiver",
        ("radar", "tracker") => "radar_tracker",
        ("radar", "front_end") => "rf_front_end",
        ("radar", "ccm") => "rf_ccm",
        ("rwr", "receiver") => "rf_receiver",
        ("rwr", "front_end") => "rf_front_end",
        ("ew_pod", "receiver") => "rf_receiver",
        ("ew_pod", "waveform") => "rf_waveform",
        ("ew_pod", "jammer") => "ew_jammer",
        ("ew_pod", "front_end") => "rf_front_end",
        ("ordnance_seeker", "receiver") => "rf_receiver",
        ("ordnance_seeker", "front_end") => "rf_front_end",
        ("ordnance_seeker", "ccm") => "rf_ccm",
        _ => null,
    };

    private static ComponentDocument ReadComponentDocument(YamlMappingNode rootNode)
    {
        bool hasRole = HasMappingKey(rootNode, "role");
        bool hasComponent = HasMappingKey(rootNode, "component");
        if (hasRole == hasComponent)
        {
            throw new InvalidDataException(hasRole
                ? "A YAML asset cannot contain both 'role' and 'component'."
                : "Each YAML asset must contain either 'role' or 'component'.");
        }

        if (hasRole)
        {
            throw new InvalidDataException("Expected a standalone component YAML file.");
        }

        string? componentType = null;
        YamlNode? specNode = null;
        foreach (var entry in GetMappingEntries(rootNode))
        {
            switch (entry.Key)
            {
                case "component":
                    componentType = entry.Value is YamlScalarNode { Value: string type } ? type : null;
                    break;
                case "spec":
                    specNode = entry.Value;
                    break;
                default:
                    throw new InvalidDataException($"Unknown root key '{entry.Key}' in a component YAML file.");
            }
        }

        if (string.IsNullOrEmpty(componentType) || !IsKnownComponentType(componentType))
        {
            throw new InvalidDataException($"Unknown component type '{componentType}'.");
        }

        if (specNode is not YamlMappingNode spec)
        {
            throw new InvalidDataException("A component YAML file requires a non-null 'spec' mapping.");
        }

        return new ComponentDocument(componentType, spec);
    }

    public static byte[] Bake(string source)
    {
        return BakeCore(source, null);
    }

    public static byte[] Bake(string source, string sourceRoot)
    {
        ArgumentNullException.ThrowIfNull(sourceRoot);
        string root = Path.GetFullPath(sourceRoot);
        return BakeCore(source, CreateFileComponentResolver(root));
    }

    public static byte[] Bake(string source, Func<string, string>? componentResolver)
    {
        return BakeCore(source, componentResolver);
    }

    private static byte[] BakeCore(string source, Func<string, string>? resolver)
    {
        ArgumentNullException.ThrowIfNull(source);
        return BakeParsedRoot(ParseRoot(source), resolver);
    }

    private static byte[] BakeParsedRoot(YamlMappingNode rootNode, Func<string, string>? resolver)
    {
        bool hasRole = HasMappingKey(rootNode, "role");
        bool hasComponent = HasMappingKey(rootNode, "component");
        if (hasRole == hasComponent)
        {
            throw new InvalidDataException(hasRole
                ? "A YAML asset cannot contain both 'role' and 'component'."
                : "Each YAML asset must contain either 'role' or 'component'.");
        }

        if (hasComponent)
        {
            throw new InvalidDataException("A standalone component YAML cannot be baked as a .simdef pack.");
        }

        if (!TryGetMappingScalar(rootNode, "role", out string roleName))
        {
            throw new InvalidDataException("Expected scalar 'role'.");
        }

        var context = new ComponentResolutionContext(resolver);
        var fields = new Fields(context.TransformOwnerMapping(rootNode, roleName));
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
            "ballistic" => (ushort)SimDefRole.Ballistic,
            "radar" => (ushort)SimDefRole.Radar,
            "rwr" => (ushort)SimDefRole.Rwr,
            "ew_pod" => (ushort)SimDefRole.EwPod,
            "dircm" => (ushort)SimDefRole.Dircm,
            "irst" => (ushort)SimDefRole.Irst,
            "maws" => (ushort)SimDefRole.Maws,
            "lwr" => (ushort)SimDefRole.Lwr,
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
        Fields? rcsFields = null;
        YamlSequenceNode? mountSeq = null;
        double? peakRcsM2 = null;
        SarhSeekerSpec? seekerSpec = null;
        double? unguidedCnAlpha = null;
        ChaffObscurationParameters? chaffObscuration = null;
        FlareThermalParameters? flareThermal = null;
        RwrCoverage? rwrCoverage = null;
        RwrMeasurementQuality? rwrQuality = null;
        RfTargetPropulsionKind? propulsionKind = null;
        EwPodLimits? ewPodLimits = null;
        CcmConfig? seekerCcm = null;
        FrontEndConfig? radarFrontEnd = null;
        CcmConfig? radarCcm = null;
        FrontEndConfig? rwrFrontEnd = null;
        FrontEndConfig? ewPodFrontEnd = null;
        FrontEndConfig? seekerFrontEnd = null;
        OrdnanceGuidanceDefinition? ordnanceGuidance = null;
        double maxBatteryS = double.PositiveInfinity;
        ThermalSourceProfile? thermalSource = null;
        DircmSpec? dircmSpec = null;
        IrSeekerSpec? irSeekerSpec = null;
        GainKnot[]? lateralGainSchedule = null;
        DualRegimePropulsion? dualRegimePropulsion = null;
        MachAeroCorrections? machCorrections = null;
        int? radarMaxTracks = null;
        RadarTrackerKind radarTrackerKind = RadarTrackerKind.ImmKalman;
        double radarAlphaGain = 0.0;
        double radarBetaGain = 0.0;
        RadarModeProfile[]? radarModeProfiles = null;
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
                rcsFields = fields.OptionalMapping("rcs");
                mountSeq = fields.OptionalSequence("sensor_mounts");
                propulsionKind = ReadOptionalAirframePropulsionKind(fields);
                thermalSource = ReadOptionalThermalSource(fields, defaultRocket: false);
                machCorrections = ReadOptionalMachAeroCorrections(fields);
                dualRegimePropulsion = ReadOptionalDualRegimePropulsion(fields);
                schema = WriteAirframe(encoding, fields, dualRegimePropulsion is not null, out lateralGainSchedule);
                break;
            case "ordnance":
                rcsFields = fields.OptionalMapping("rcs");
                mountSeq = fields.OptionalSequence("sensor_mounts");
                thermalSource = ReadOptionalThermalSource(fields, defaultRocket: true);
                schema = WriteOrdnance(
                    encoding,
                    fields,
                    out seekerSpec,
                    out unguidedCnAlpha,
                    out seekerCcm,
                    out seekerFrontEnd,
                    out ordnanceGuidance,
                    out irSeekerSpec,
                    out maxBatteryS);
                break;
            case "ballistic":
                rcsFields = fields.OptionalMapping("rcs");
                mountSeq = fields.OptionalSequence("sensor_mounts");
                peakRcsM2 = fields.OptionalNumber("peak_rcs_m2");
                WriteBallistic(encoding, fields, out chaffObscuration, out flareThermal);
                break;
            case "radar":
                ReadOptionalRadarStageConfigs(fields, out radarFrontEnd, out radarCcm);
                radarModeProfiles = ReadOptionalRadarModeProfiles(fields);
                radarMaxTracks = WriteRadar(encoding, fields, out radarTrackerKind, out radarAlphaGain, out radarBetaGain);
                break;
            case "rwr":
                rwrCoverage = ReadOptionalRwrCoverage(fields);
                rwrQuality = ReadOptionalRwrQuality(fields);
                rwrFrontEnd = ReadOptionalFrontEnd(fields, "front_end");
                WriteRwr(encoding, fields);
                break;
            case "ew_pod":
                rwrQuality = ReadOptionalRwrQuality(fields);
                ewPodFrontEnd = ReadOptionalFrontEnd(fields, "front_end");
                ewPodLimits = ReadOptionalEwPodLimits(fields, ReadReceiverSpecFields(fields.PeekMapping("receiver")).Antenna);
                WriteEwPod(encoding, fields);
                break;
            case "dircm":
                dircmSpec = ReadDircm(fields);
                bool writeFineTrack = dircmSpec.HasFineTrackCamera ||
                    dircmSpec.FineTrackFovRad != 0.035 ||
                    dircmSpec.FineTrackMaxRangeM != 8000.0 ||
                    dircmSpec.FineTrackMinIrradianceWm2 != 1e-10;
                WriteDircm(encoding, dircmSpec, writeFineTrack);
                schema = writeFineTrack ? (ushort)2 : (ushort)1;
                break;
            case "irst":
                IrstPersistence.Write(encoding, ReadIrst(fields));
                schema = 1;
                break;
            case "maws":
                schema = MawsPersistence.Write(encoding, ReadMaws(fields));
                break;
            case "lwr":
                LwrPersistence.Write(encoding, ReadLwr(fields));
                schema = 1;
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
        ushort sectionCount = 1;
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
            sectionCount++;
            pack.Position = 14;
            encoding.Write(sectionCount);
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
            sectionCount++;
            pack.Position = 14;
            encoding.Write(sectionCount);
            encoding.Write(checked((uint)pack.Length) - SimDef.HeaderSize);
        }

        if (rcsFields is not null)
        {
            pack.Position = pack.Length;
            encoding.Write((ushort)4);
            encoding.Write((ushort)1);
            encoding.Write((ushort)1);
            encoding.Write((ushort)0);
            encoding.Write(3u * sizeof(double));
            encoding.Write(rcsFields.Number("nose_m2"));
            encoding.Write(rcsFields.Number("beam_m2"));
            encoding.Write(rcsFields.Number("tail_m2"));
            rcsFields.Finish();
            sectionCount++;
            pack.Position = 14;
            encoding.Write(sectionCount);
            encoding.Write(checked((uint)pack.Length) - SimDef.HeaderSize);
        }

        if (mountSeq is not null)
        {
            pack.Position = pack.Length;
            long sectionStart = pack.Position;
            encoding.Write((ushort)5);
            encoding.Write((ushort)1);
            encoding.Write((ushort)1);
            encoding.Write((ushort)0);
            encoding.Write(0u);
            long payloadStart = pack.Position;
            WriteSensorMounts(encoding, mountSeq);
            uint payloadLen = checked((uint)(pack.Position - payloadStart));
            pack.Position = sectionStart + 8;
            encoding.Write(payloadLen);
            sectionCount++;
            pack.Position = 14;
            encoding.Write(sectionCount);
            encoding.Write(checked((uint)pack.Length) - SimDef.HeaderSize);
        }

        if (peakRcsM2 is { } peakRcs)
        {
            pack.Position = pack.Length;
            encoding.Write((ushort)6);
            encoding.Write((ushort)1);
            encoding.Write((ushort)1);
            encoding.Write((ushort)0);
            encoding.Write((uint)sizeof(double));
            encoding.Write(peakRcs);
            sectionCount++;
            pack.Position = 14;
            encoding.Write(sectionCount);
            encoding.Write(checked((uint)pack.Length) - SimDef.HeaderSize);
        }

        if (seekerSpec is not null)
        {
            // Role-local ordnance section 7: flags=1 (required), version 1.
            // Appended after any optional RCS/mounts sections; base payload
            // schema 1/2 and all packs without a seeker stay byte-identical.
            pack.Position = pack.Length;
            long sectionStart = pack.Position;
            encoding.Write((ushort)7);
            encoding.Write((ushort)1);
            encoding.Write((ushort)1);
            encoding.Write((ushort)0);
            encoding.Write(0u);
            long payloadStart = pack.Position;
            WriteSarhSeeker(encoding, seekerSpec);
            uint seekerPayloadLen = checked((uint)(pack.Position - payloadStart));
            pack.Position = sectionStart + 8;
            encoding.Write(seekerPayloadLen);
            sectionCount++;
            pack.Position = 14;
            encoding.Write(sectionCount);
            encoding.Write(checked((uint)pack.Length) - SimDef.HeaderSize);
        }

        if (unguidedCnAlpha is { } cnAlpha)
        {
            // Optional role-local ordnance section 8: linear unguided Cn_alpha.
            // flags=0 so older readers skip it; absent for legacy configs, keeping
            // their bytes and default drag-only behavior unchanged.
            pack.Position = pack.Length;
            encoding.Write((ushort)8);
            encoding.Write((ushort)0);
            encoding.Write((ushort)1);
            encoding.Write((ushort)0);
            encoding.Write((uint)sizeof(double));
            encoding.Write(cnAlpha);
            sectionCount++;
            pack.Position = 14;
            encoding.Write(sectionCount);
            encoding.Write(checked((uint)pack.Length) - SimDef.HeaderSize);
        }

        if (chaffObscuration is { } obscuration)
        {
            // Section 7, optional: chaff cloud volume/extinction parameters. Legacy packs omit it and load unchanged.
            pack.Position = pack.Length;
            encoding.Write((ushort)7);
            encoding.Write((ushort)0);
            encoding.Write((ushort)1);
            encoding.Write((ushort)0);
            encoding.Write((uint)ChaffObscurationParameters.PayloadBytes);
            encoding.Write(obscuration.InitialRadiusM);
            encoding.Write(obscuration.MaxCloudRadiusM);
            encoding.Write(obscuration.BloomTimeS);
            encoding.Write(obscuration.ExtinctionCrossSectionM2PerKg);
            encoding.Write(obscuration.BandExtinctionScale);
            encoding.Write(obscuration.ResonanceFrequencyHz);
            encoding.Write(obscuration.ResonanceHalfWidthHz);
            encoding.Write(obscuration.DopplerSpreadMps);
            sectionCount++;
            pack.Position = 14;
            encoding.Write(sectionCount);
            encoding.Write(checked((uint)pack.Length) - SimDef.HeaderSize);
        }

        if (rwrCoverage is { } coverage)
        {
            // Optional role-local RWR elevation coverage section 9 (flags=0):
            // min/max local elevation (radians) + has-elevation-measurement flag.
            // Absent for legacy RWR assets, keeping their bytes and full-sphere behavior unchanged.
            pack.Position = pack.Length;
            encoding.Write((ushort)9);
            encoding.Write((ushort)0);
            encoding.Write((ushort)1);
            encoding.Write((ushort)0);
            encoding.Write((uint)((2 * sizeof(double)) + sizeof(byte)));
            encoding.Write(coverage.MinElevationRad);
            encoding.Write(coverage.MaxElevationRad);
            encoding.Write((byte)(coverage.HasElevationMeasurement ? 1 : 0));
            sectionCount++;
            pack.Position = 14;
            encoding.Write(sectionCount);
            encoding.Write(checked((uint)pack.Length) - SimDef.HeaderSize);
        }

        if (rwrQuality is { } quality)
        {
            // Optional role-local RWR measurement quality section 10 (flags=0):
            // frequency sigma Hz, relative bandwidth sigma, relative PRI sigma.
            pack.Position = pack.Length;
            encoding.Write((ushort)10);
            encoding.Write((ushort)0);
            encoding.Write((ushort)1);
            encoding.Write((ushort)0);
            encoding.Write((uint)(3 * sizeof(double)));
            encoding.Write(quality.FrequencySigmaHz);
            encoding.Write(quality.BandwidthRelativeSigma);
            encoding.Write(quality.PriRelativeSigma);
            sectionCount++;
            pack.Position = 14;
            encoding.Write(sectionCount);
            encoding.Write(checked((uint)pack.Length) - SimDef.HeaderSize);
        }

        if (propulsionKind is { } kind)
        {
            // Optional airframe radar-signature section 11 (flags=0): target propulsion kind.
            pack.Position = pack.Length;
            encoding.Write((ushort)11);
            encoding.Write((ushort)0);
            encoding.Write((ushort)1);
            encoding.Write((ushort)0);
            encoding.Write((uint)sizeof(byte));
            encoding.Write((byte)kind);
            sectionCount++;
            pack.Position = 14;
            encoding.Write(sectionCount);
            encoding.Write(checked((uint)pack.Length) - SimDef.HeaderSize);
        }

        if (ewPodLimits is { } limits)
        {
            // Optional role-local EW pod limits section 12 (flags=0): receive FOV half-angle,
            // hold timeout, receive-while-transmitting flag, separate Tx antenna pattern.
            pack.Position = pack.Length;
            encoding.Write((ushort)12);
            encoding.Write((ushort)0);
            encoding.Write((ushort)1);
            encoding.Write((ushort)0);
            encoding.Write((uint)((2 * sizeof(double)) + sizeof(byte) + (3 * sizeof(double))));
            encoding.Write(limits.FieldOfViewHalfAngleRad);
            encoding.Write(limits.HoldTimeoutS);
            encoding.Write((byte)(limits.ReceiveWhileTransmitting ? 1 : 0));
            encoding.Write(limits.TxAntenna.MainlobeGainLin);
            encoding.Write(limits.TxAntenna.SidelobeGainLin);
            encoding.Write(limits.TxAntenna.HalfBeamwidthRad);
            sectionCount++;
            pack.Position = 14;
            encoding.Write(sectionCount);
            encoding.Write(checked((uint)pack.Length) - SimDef.HeaderSize);
        }

        if (seekerCcm is { } ccm)
        {
            // Optional role-local ordnance section 13 (flags=0): per-SARH-seeker CCM thresholds.
            pack.Position = pack.Length;
            encoding.Write((ushort)13);
            encoding.Write((ushort)0);
            encoding.Write((ushort)1);
            encoding.Write((ushort)0);
            encoding.Write((uint)((7 * sizeof(double)) + sizeof(byte)));
            encoding.Write(ccm.SlbGuardRatioLin);
            encoding.Write(ccm.SlcNullDepthLin);
            encoding.Write(ccm.LeadingEdgeRangeGateM);
            encoding.Write(ccm.RangeRateConsistencyTolMps);
            encoding.Write(ccm.ConicalScanAmSensitivityRad);
            encoding.Write(ccm.CrossEyeAngleScaleRad);
            encoding.Write(ccm.CrossEyePhaseAnomalyTolRad);
            encoding.Write((byte)(ccm.BypassCcmGates ? 1 : 0));
            sectionCount++;
            pack.Position = 14;
            encoding.Write(sectionCount);
            encoding.Write(checked((uint)pack.Length) - SimDef.HeaderSize);
        }

        if ((rwrFrontEnd ?? ewPodFrontEnd) is { } auxiliaryFrontEnd)
        {
            // Optional role-local RWR/EW-pod front-end section 15 (flags=0): same 74-byte body.
            pack.Position = pack.Length;
            encoding.Write((ushort)15);
            encoding.Write((ushort)0);
            encoding.Write((ushort)1);
            encoding.Write((ushort)0);
            encoding.Write((uint)((8 * sizeof(double)) + (2 * sizeof(int)) + 2));
            WriteFrontEndBody(encoding, in auxiliaryFrontEnd);
            sectionCount++;
            pack.Position = 14;
            encoding.Write(sectionCount);
            encoding.Write(checked((uint)pack.Length) - SimDef.HeaderSize);
        }

        if (seekerFrontEnd is { } seekerStageFrontEnd)
        {
            // Optional role-local ordnance section 16 (flags=0): SARH seeker front-end overrides.
            pack.Position = pack.Length;
            encoding.Write((ushort)16);
            encoding.Write((ushort)0);
            encoding.Write((ushort)1);
            encoding.Write((ushort)0);
            encoding.Write((uint)((8 * sizeof(double)) + (2 * sizeof(int)) + 2));
            WriteFrontEndBody(encoding, in seekerStageFrontEnd);
            sectionCount++;
            pack.Position = 14;
            encoding.Write(sectionCount);
            encoding.Write(checked((uint)pack.Length) - SimDef.HeaderSize);
        }

        if (role == "ordnance" && ordnanceGuidance is { HasNonDefaultCapabilities: true } guidanceWithCapabilities)
        {
            // Optional role-local ordnance section 17 (flags=0, version=1):
            // three capability enum bytes, one strict zero reserved byte, and nominal closing speed f64.
            // Omitted for legacy defaults so existing guided packs remain byte-identical.
            pack.Position = pack.Length;
            encoding.Write((ushort)17);
            encoding.Write((ushort)0);
            encoding.Write((ushort)1);
            encoding.Write((ushort)0);
            encoding.Write((uint)(4 + sizeof(double)));
            encoding.Write((byte)guidanceWithCapabilities.NavigationSuite);
            encoding.Write((byte)guidanceWithCapabilities.GuidanceLaw);
            encoding.Write((byte)guidanceWithCapabilities.HandoffMode);
            encoding.Write((byte)0);
            encoding.Write(guidanceWithCapabilities.NominalClosingSpeedMps);
            sectionCount++;
            pack.Position = 14;
            encoding.Write(sectionCount);
            encoding.Write(checked((uint)pack.Length) - SimDef.HeaderSize);
        }

        if (role == "ordnance" && ordnanceGuidance is { FinHingeQRefPa: > 0.0 } guidanceWithHingeDerating)
        {
            // Optional role-local ordnance section 19 (flags=0, version=1): one f64 dynamic-pressure
            // hinge-moment reference in Pa. Omitted when zero so legacy guided packs stay byte-identical.
            pack.Position = pack.Length;
            encoding.Write((ushort)19);
            encoding.Write((ushort)0);
            encoding.Write((ushort)1);
            encoding.Write((ushort)0);
            encoding.Write((uint)sizeof(double));
            encoding.Write(guidanceWithHingeDerating.FinHingeQRefPa);
            sectionCount++;
            pack.Position = 14;
            encoding.Write(sectionCount);
            encoding.Write(checked((uint)pack.Length) - SimDef.HeaderSize);
        }

        if (radarFrontEnd is not null || radarCcm is not null)
        {
            // Optional role-local radar section 14 (flags=0): per-radar front-end + CCM overrides.
            FrontEndConfig fe = radarFrontEnd ?? FrontEndConfig.LegacyRadarDefault;
            CcmConfig cc = radarCcm ?? CcmConfig.LegacyRadarDefault;
            const int StageBytes = (8 * sizeof(double)) + (2 * sizeof(int)) + 2 + (7 * sizeof(double)) + 1;
            pack.Position = pack.Length;
            encoding.Write((ushort)14);
            encoding.Write((ushort)0);
            encoding.Write((ushort)1);
            encoding.Write((ushort)0);
            encoding.Write((uint)StageBytes);
            WriteFrontEndBody(encoding, in fe);
            WriteCcmBody(encoding, in cc);
            sectionCount++;
            pack.Position = 14;
            encoding.Write(sectionCount);
            encoding.Write(checked((uint)pack.Length) - SimDef.HeaderSize);
        }

        if (radarMaxTracks is { } maxTracks && maxTracks != TrackerConfig.DefaultMaxTracks)
        {
            // Optional role-local radar section 18 (flags=0): per-radar TrackSlot capacity.
            // Omitted for the default 16 so legacy radar packs stay byte-identical.
            pack.Position = pack.Length;
            encoding.Write((ushort)18);
            encoding.Write((ushort)0);
            encoding.Write((ushort)1);
            encoding.Write((ushort)0);
            encoding.Write((uint)sizeof(int));
            encoding.Write(maxTracks);
            sectionCount++;
            pack.Position = 14;
            encoding.Write(sectionCount);
            encoding.Write(checked((uint)pack.Length) - SimDef.HeaderSize);
        }

        if (radarTrackerKind != RadarTrackerKind.ImmKalman)
        {
            // Optional role-local radar section 20 (flags=0, version=1, 17 bytes):
            // one tier byte, LE f64 resolved alpha gain, LE f64 resolved beta gain.
            // Omitted for imm_kalman so legacy radar packs remain byte-identical.
            pack.Position = pack.Length;
            encoding.Write((ushort)20);
            encoding.Write((ushort)0);
            encoding.Write((ushort)1);
            encoding.Write((ushort)0);
            encoding.Write((uint)(sizeof(byte) + (2 * sizeof(double))));
            encoding.Write((byte)radarTrackerKind);
            encoding.Write(radarAlphaGain);
            encoding.Write(radarBetaGain);
            sectionCount++;
            pack.Position = 14;
            encoding.Write(sectionCount);
            encoding.Write(checked((uint)pack.Length) - SimDef.HeaderSize);
        }

        if (radarModeProfiles is { Length: > 0 } profiles)
        {
            // Optional role-local radar section 21 (flags=0, version=1): per-mode waveform and
            // optional receiver/front-end/CCM processing overrides. Omitted when mode_profiles is
            // absent so legacy single-waveform radar packs remain byte-identical.
            pack.Position = pack.Length;
            long sectionStart = pack.Position;
            encoding.Write((ushort)21);
            encoding.Write((ushort)0);
            encoding.Write((ushort)1);
            encoding.Write((ushort)0);
            encoding.Write(0u);
            long payloadStart = pack.Position;
            encoding.Write((byte)profiles.Length);
            for (int i = 0; i < profiles.Length; i++)
            {
                RadarModeProfile profile = profiles[i];
                encoding.Write((byte)profile.Mode);
                byte overrideFlags = (byte)(
                    (profile.HasReceiverOverride ? 1 : 0) |
                    (profile.HasFrontEndOverride ? 2 : 0) |
                    (profile.HasCcmOverride ? 4 : 0));
                encoding.Write(overrideFlags);
                WaveformConfig profileWaveform = profile.Waveform;
                WriteWaveformConfig(encoding, in profileWaveform);
                if (profile.HasReceiverOverride)
                {
                    RfReceiverSpec profileReceiver = profile.Receiver;
                    WriteReceiverSpec(encoding, in profileReceiver);
                }

                if (profile.HasFrontEndOverride)
                {
                    FrontEndConfig profileFrontEnd = profile.FrontEnd;
                    WriteFrontEndBody(encoding, in profileFrontEnd);
                }

                if (profile.HasCcmOverride)
                {
                    CcmConfig profileCcm = profile.Ccm;
                    WriteCcmBody(encoding, in profileCcm);
                }
            }

            encoding.Flush();
            uint payloadLength = checked((uint)(pack.Position - payloadStart));
            pack.Position = sectionStart + 8;
            encoding.Write(payloadLength);
            sectionCount++;
            pack.Position = 14;
            encoding.Write(sectionCount);
            encoding.Write(checked((uint)pack.Length) - SimDef.HeaderSize);
        }

        if (flareThermal is { } thermal)
        {
            // Optional role-local ballistic section 22 (flags=0, version=1, 11 LE f64):
            // physical flare rise/burn envelope, mass burn, thruster and peak band intensities.
            // Omitted when flare_thermal is absent so legacy packs remain byte-identical.
            pack.Position = pack.Length;
            encoding.Write((ushort)22);
            encoding.Write((ushort)0);
            encoding.Write((ushort)1);
            encoding.Write((ushort)0);
            encoding.Write((uint)FlareThermalParameters.PayloadBytes);
            encoding.Write(thermal.RiseTimeS);
            encoding.Write(thermal.BurnTimeS);
            encoding.Write(thermal.MinMassFraction);
            encoding.Write(thermal.ThrusterForceN);
            encoding.Write(thermal.ThrusterBurnS);
            encoding.Write(thermal.UvcPeakWsr);
            encoding.Write(thermal.NearUvPeakWsr);
            encoding.Write(thermal.SwirPeakWsr);
            encoding.Write(thermal.MwirContPeakWsr);
            encoding.Write(thermal.MwirPlumePeakWsr);
            encoding.Write(thermal.LwirPeakWsr);
            sectionCount++;
            pack.Position = 14;
            encoding.Write(sectionCount);
            encoding.Write(checked((uint)pack.Length) - SimDef.HeaderSize);
        }

        if (role == "ordnance" && ordnanceGuidance is { HasNonDefaultGncExtensions: true } guidanceWithGnc)
        {
            // Optional role-local ordnance section 23 (flags=0, version=1, 6 bytes):
            // installed nav-sensor bitmask (LE u16), guidance-computer kind (u8),
            // closing-speed source (u8), and two strict zero reserved bytes. Omitted for
            // legacy section-17 defaults so existing guided packs remain byte-identical.
            pack.Position = pack.Length;
            encoding.Write((ushort)23);
            encoding.Write((ushort)0);
            encoding.Write((ushort)1);
            encoding.Write((ushort)0);
            encoding.Write((uint)(sizeof(ushort) + 4));
            encoding.Write((ushort)guidanceWithGnc.InstalledNavSensors);
            encoding.Write((byte)guidanceWithGnc.GuidanceComputerKind);
            encoding.Write((byte)guidanceWithGnc.ClosingSpeedSource);
            encoding.Write((ushort)0);
            sectionCount++;
            pack.Position = 14;
            encoding.Write(sectionCount);
            encoding.Write(checked((uint)pack.Length) - SimDef.HeaderSize);
        }

        if (role == "ordnance" && irSeekerSpec is { } irSpec)
        {
            // Optional role-local ordnance section 24 (flags=0, version=1, 268 bytes = 4 + 33 f64):
            // byte kind, byte preferred mode, LE u16 zero reserved, then 33 LE f64 knobs in
            // IrSeekerPersistence order. Emitted only when an ir_seeker block is authored.
            pack.Position = pack.Length;
            encoding.Write((ushort)24);
            encoding.Write((ushort)0);
            encoding.Write((ushort)1);
            encoding.Write((ushort)0);
            encoding.Write((uint)IrSeekerPersistence.PayloadBytes);
            IrSeekerPersistence.Write(encoding, irSpec);
            sectionCount++;
            pack.Position = 14;
            encoding.Write(sectionCount);
            encoding.Write(checked((uint)pack.Length) - SimDef.HeaderSize);
        }

        if (role is ("airframe" or "ordnance") && thermalSource is { } thermalProfile)
        {
            // Optional role-local section 25 (flags=0, version=1 or 2): static thermal-source
            // template emitted as blind RadiantPrimitive scene sources by the world. Emit v1 when
            // no geometry extension fields are used so existing packs stay byte-identical.
            bool useV2 = thermalProfile.HasGeometryExtensions;
            ushort thermalVersion = useV2 ? (ushort)2 : (ushort)1;
            uint thermalBytes = useV2
                ? (uint)ThermalSourcePersistence.V2PayloadBytes
                : (uint)ThermalSourcePersistence.PayloadBytes;
            pack.Position = pack.Length;
            encoding.Write((ushort)25);
            encoding.Write((ushort)0);
            encoding.Write(thermalVersion);
            encoding.Write((ushort)0);
            encoding.Write(thermalBytes);
            using (var thermalStream = new MemoryStream())
            using (var thermalWriter = new BinaryWriter(thermalStream, System.Text.Encoding.UTF8, leaveOpen: true))
            {
                if (useV2)
                {
                    ThermalSourcePersistence.WriteV2(thermalWriter, thermalProfile);
                }
                else
                {
                    ThermalSourcePersistence.Write(thermalWriter, thermalProfile);
                }

                thermalWriter.Flush();
                encoding.Write(thermalStream.GetBuffer(), 0, checked((int)thermalStream.Length));
            }

            sectionCount++;
            pack.Position = 14;
            encoding.Write(sectionCount);
            encoding.Write(checked((uint)pack.Length) - SimDef.HeaderSize);
        }

        if (role == "ordnance" && irSeekerSpec is { } detectorSpec)
        {
            IrSeekerSpec detectorDefaults = IrSeekerSpec.Default(detectorSpec.Kind, detectorSpec.PreferredMode);
            // A legacy section-24 pack authored before the scan/IFOV split reconstructs its
            // instantaneous IFOV as min(kind default, persisted scan FOV); IrSeekerPersistence.Read
            // applies that fallback. Emit section 26 only when the effective IFOV genuinely differs
            // from that reconstruction, so assets authoring only the legacy field_of_view_rad key
            // (including narrow-FOV Gen 3 assets at 0.033 rad) stay byte-identical.
            double reconstructedIfovRad = Math.Min(detectorDefaults.IfovRad, detectorSpec.FieldOfViewRad);
            if (detectorSpec.IfovRad != reconstructedIfovRad)
            {
                // Optional hardening section 26 (flags=0, version=1, 8 bytes): instantaneous
                // detector IFOV override. Omitted whenever section 24 alone reconstructs the
                // same effective IFOV, so legacy section-24 packs, narrow legacy FOV authoring
                // and all unmodified reference configs stay byte-identical.
                pack.Position = pack.Length;
                encoding.Write((ushort)26);
                encoding.Write((ushort)0);
                encoding.Write((ushort)1);
                encoding.Write((ushort)0);
                encoding.Write((uint)IrSeekerDetectorPersistence.PayloadBytes);
                IrSeekerDetectorPersistence.Write(encoding, detectorSpec.IfovRad);
                sectionCount++;
                pack.Position = 14;
                encoding.Write(sectionCount);
                encoding.Write(checked((uint)pack.Length) - SimDef.HeaderSize);
            }
        }

        if (role == "ordnance" && irSeekerSpec is { } iirSpec &&
            (iirSpec.Kind == IrSeekerKind.Gen4Iir || iirSpec.HasNonDefaultIirFields))
        {
            // Optional role-local ordnance section 27 (flags=0, version=1, 60 bytes):
            // Gen 4 composable IIR capability mask, reserved u16 and seven f64 knobs.
            // Emitted for every Gen 4 asset and for any legacy-kind asset that explicitly
            // authors non-default IIR fields; neutral Gen 1-3 assets emit no section 27
            // and remain byte-identical.
            pack.Position = pack.Length;
            encoding.Write((ushort)27);
            encoding.Write((ushort)0);
            encoding.Write((ushort)1);
            encoding.Write((ushort)0);
            encoding.Write((uint)IirSeekerPersistence.PayloadBytes);
            IirSeekerPersistence.Write(encoding, iirSpec);
            sectionCount++;
            pack.Position = 14;
            encoding.Write(sectionCount);
            encoding.Write(checked((uint)pack.Length) - SimDef.HeaderSize);
        }

        if (role == "airframe" && lateralGainSchedule is { Length: > 0 })
        {
            // Optional airframe section 28 (flags=0, version=1): u32 knot count
            // followed by LE f64 dynamic pressure and gain multiplier pairs.
            pack.Position = pack.Length;
            encoding.Write((ushort)28);
            encoding.Write((ushort)0);
            encoding.Write((ushort)1);
            encoding.Write((ushort)0);
            encoding.Write((uint)(sizeof(uint) + (lateralGainSchedule.Length * 2 * sizeof(double))));
            encoding.Write((uint)lateralGainSchedule.Length);
            foreach (GainKnot knot in lateralGainSchedule)
            {
                encoding.Write(knot.DynamicPressurePa);
                encoding.Write(knot.GainMultiplierLin);
            }

            sectionCount++;
            pack.Position = 14;
            encoding.Write(sectionCount);
            encoding.Write(checked((uint)pack.Length) - SimDef.HeaderSize);
        }

        if (role == "airframe" && machCorrections is not null)
        {
            // Required airframe section 29 (flags=1, version=1): whole-aircraft Mach corrections.
            pack.Position = pack.Length;
            long sectionStart = pack.Position;
            encoding.Write((ushort)29);
            encoding.Write((ushort)1);
            encoding.Write((ushort)1);
            encoding.Write((ushort)0);
            encoding.Write(0u);
            long payloadStart = pack.Position;
            WriteMachAeroCorrections(encoding, machCorrections);
            uint payloadLen = checked((uint)(pack.Position - payloadStart));
            pack.Position = sectionStart + 8;
            encoding.Write(payloadLen);
            sectionCount++;
            pack.Position = 14;
            encoding.Write(sectionCount);
            encoding.Write(checked((uint)pack.Length) - SimDef.HeaderSize);
        }

        if (role == "airframe" && dualRegimePropulsion is not null)
        {
            // Required airframe section 30 (flags=1, version=1): dual-regime thrust/TSFC tables and lags.
            pack.Position = pack.Length;
            long sectionStart = pack.Position;
            encoding.Write((ushort)30);
            encoding.Write((ushort)1);
            encoding.Write((ushort)1);
            encoding.Write((ushort)0);
            encoding.Write(0u);
            long payloadStart = pack.Position;
            WriteDualRegimePropulsion(encoding, dualRegimePropulsion);
            uint payloadLen = checked((uint)(pack.Position - payloadStart));
            pack.Position = sectionStart + 8;
            encoding.Write(payloadLen);
            sectionCount++;
            pack.Position = 14;
            encoding.Write(sectionCount);
            encoding.Write(checked((uint)pack.Length) - SimDef.HeaderSize);
        }

        if (role == "ordnance" && double.IsFinite(maxBatteryS))
        {
            // Optional role-local ordnance section 31 (flags=0, version=1, 8 bytes):
            // live battery lifetime from launch. Omitted for the unlimited legacy default
            // and for explicit +Infinity so legacy packs remain byte-identical.
            pack.Position = pack.Length;
            encoding.Write((ushort)31);
            encoding.Write((ushort)0);
            encoding.Write((ushort)1);
            encoding.Write((ushort)0);
            encoding.Write((uint)sizeof(double));
            encoding.Write(maxBatteryS);
            sectionCount++;
            pack.Position = 14;
            encoding.Write(sectionCount);
            encoding.Write(checked((uint)pack.Length) - SimDef.HeaderSize);
        }

        byte[] result = pack.ToArray();
        if (role is "airframe" or "ordnance" or "ballistic" or "radar" or "rwr" or "ew_pod" or "dircm" or "irst" or "maws" or "lwr" || gear is not null)
        {
            SimDef.Load(new Dictionary<string, ReadOnlyMemory<byte>> { [$"{role}.simdef"] = result });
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

        SimDefSet set = SimDef.Load(first);
        set.VerifySensorMounts();
        return set;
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
        expected.VerifySensorMounts();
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

        var yaml = new YamlStream();
        yaml.Load(new StringReader(source));
        foreach (YamlDocument document in yaml.Documents)
        {
            ValidateYamlMappingKeys(document.RootNode);
        }
    }

    private static void ValidateYamlMappingKeys(YamlNode node)
    {
        switch (node)
        {
            case YamlMappingNode mapping:
                var keys = new HashSet<string>(StringComparer.Ordinal);
                foreach (var pair in mapping.Children)
                {
                    if (pair.Key is not YamlScalarNode { Value: string key } || key == "<<" || !keys.Add(key))
                    {
                        throw new InvalidDataException("YAML mappings require unique scalar keys and no merge keys.");
                    }

                    ValidateYamlMappingKeys(pair.Value);
                }

                break;
            case YamlSequenceNode sequence:
                foreach (YamlNode child in sequence.Children)
                {
                    ValidateYamlMappingKeys(child);
                }

                break;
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

    private static ushort WriteOrdnance(BinaryWriter writer, Fields fields, out SarhSeekerSpec? seekerSpec,
        out double? unguidedCnAlpha, out CcmConfig? seekerCcm, out FrontEndConfig? seekerFrontEnd,
        out OrdnanceGuidanceDefinition? guidanceOut, out IrSeekerSpec? irSeekerOut, out double maxBatterySOut)
    {
        seekerSpec = null;
        unguidedCnAlpha = null;
        seekerCcm = null;
        seekerFrontEnd = null;
        guidanceOut = null;
        irSeekerOut = null;
        maxBatterySOut = double.PositiveInfinity;
        double launchMass = fields.Number("launch_mass_kg");
        double[] inertia = fields.Numbers("inertia_kgm2");
        if (inertia.Length != 2)
        {
            throw new InvalidDataException("Expected two inertia values [Ixx, Iyy_Izz] for 'inertia_kgm2'.");
        }

        Fields reference = fields.Mapping("reference");
        double area = reference.Number("area_m2");
        double length = reference.Number("length_m");
        reference.Finish();
        double? maxBatterySInput = fields.OptionalPositiveLifetimeSeconds("max_battery_s");

        Fields aero = fields.Mapping("aero");
        double cxK = aero.Number("cx_k_lin");
        double distFromCmToStab = aero.Number("dist_from_cm_to_stab_m");
        double? cnAlphaInput = aero.OptionalNumber("cn_alpha_per_rad");
        double[] wdKValues = aero.Numbers("wdk_lin");
        if (wdKValues.Length != 3)
        {
            throw new InvalidDataException("Expected three damping values [x, y, z] for 'wdk_lin'.");
        }

        var wdK = new Vec3d(wdKValues[0], wdKValues[1], wdKValues[2]);
        YamlSequenceNode dragSequence = aero.OptionalSequence("drag_curve")
            ?? throw new InvalidDataException("Missing key 'drag_curve'.");
        var dragCurve = new OrdnanceDragPoint[dragSequence.Children.Count];
        for (int i = 0; i < dragSequence.Children.Count; i++)
        {
            if (dragSequence.Children[i] is not YamlSequenceNode pair || pair.Children.Count != 2 ||
                pair.Children[0] is not YamlScalarNode { Value: string machText } ||
                pair.Children[1] is not YamlScalarNode { Value: string cdText } ||
                !double.TryParse(machText, NumberStyles.Float, CultureInfo.InvariantCulture, out double mach) ||
                !double.TryParse(cdText, NumberStyles.Float, CultureInfo.InvariantCulture, out double cd))
            {
                throw new InvalidDataException("Each 'drag_curve' entry must be a [mach, cd] number pair.");
            }

            dragCurve[i] = new OrdnanceDragPoint(mach, cd);
        }

        aero.Finish();

        OrdnanceMotorStage[] stages = [];
        Fields? motor = fields.OptionalMapping("motor");
        if (motor is not null)
        {
            YamlSequenceNode stageSequence = motor.OptionalSequence("stages")
                ?? throw new InvalidDataException("Missing key 'stages' in 'motor'.");
            if (stageSequence.Children.Count == 0)
            {
                throw new InvalidDataException("Ordnance 'motor.stages' must not be empty.");
            }

            stages = new OrdnanceMotorStage[stageSequence.Children.Count];
            for (int i = 0; i < stageSequence.Children.Count; i++)
            {
                var stage = new Fields(stageSequence.Children[i]);
                stages[i] = new OrdnanceMotorStage(
                    stage.Number("delay_s"),
                    stage.Number("burn_time_s"),
                    stage.Number("propellant_mass_kg"),
                    stage.Number("sea_level_thrust_n"),
                    stage.Number("vacuum_thrust_n"));
                stage.Finish();
            }

            motor.Finish();
        }

        OrdnanceGuidanceDefinition? guidance = null;
        Fields? guidanceFields = fields.OptionalMapping("guidance");
        if (guidanceFields is not null)
        {
            double midcourseHz = guidanceFields.Number("midcourse_hz");
            double terminalHz = guidanceFields.Number("terminal_hz");
            double pnGain = guidanceFields.Number("pn_gain");
            double apnGain = guidanceFields.Number("apn_gain");
            double cnAlpha = guidanceFields.Number("cn_alpha_per_rad");
            double cnMax = guidanceFields.Number("cn_max");
            double inducedDragK = guidanceFields.Number("induced_drag_k");
            double finCnPerRad = guidanceFields.Number("fin_cn_per_rad");
            double finArmM = guidanceFields.Number("fin_arm_m");
            double finMaxRad = guidanceFields.Number("fin_max_rad");
            double finRateRadps = guidanceFields.Number("fin_rate_radps");
            double tvcMaxRad = guidanceFields.Number("tvc_max_rad");
            double tvcRateRadps = guidanceFields.Number("tvc_rate_radps");
            double tvcArmM = guidanceFields.Number("tvc_arm_m");
            double maxAccelMps2 = guidanceFields.Number("max_accel_mps2");
            double maxAoaRad = guidanceFields.Number("max_aoa_rad");
            double maxRateRadps = guidanceFields.Number("max_rate_radps");
            double handoffConeRad = guidanceFields.Number("handoff_cone_rad");
            double rateKp = guidanceFields.Number("rate_kp");
            double aoaKp = guidanceFields.Number("aoa_kp");
            string navigationSuiteText = guidanceFields.OptionalText("navigation_suite") ?? "ins_gnss";
            string guidanceLawText = guidanceFields.OptionalText("guidance_law") ?? "pn_apn";
            string handoffModeText = guidanceFields.OptionalText("handoff_mode") ?? "omniscient_hobs";
            string guidanceComputerText = guidanceFields.OptionalText("guidance_computer") ?? "digital_hybrid_gnc";
            string closingSpeedSourceText = guidanceFields.OptionalText("closing_speed_source") ?? "none";
            YamlSequenceNode? navSensorsSequence = guidanceFields.OptionalSequence("nav_sensors");
            double nominalClosingSpeedMps = guidanceFields.OptionalNumber("nominal_closing_speed_mps") ?? 0.0;
            double finHingeQRefPa = guidanceFields.OptionalNumber("fin_hinge_q_ref_pa") ?? 0.0;
            guidanceFields.Finish();

            OrdnanceNavigationSuite navigationSuite = navigationSuiteText switch
            {
                "none" => OrdnanceNavigationSuite.None,
                "vertical_gyro" => OrdnanceNavigationSuite.VerticalGyro,
                "ins" => OrdnanceNavigationSuite.Ins,
                "ins_gnss" => OrdnanceNavigationSuite.InsGnss,
                _ => throw new InvalidDataException(
                    "Unsupported guidance.navigation_suite; expected none, vertical_gyro, ins, or ins_gnss."),
            };
            OrdnanceGuidanceLaw guidanceLaw = guidanceLawText switch
            {
                "pn_apn" => OrdnanceGuidanceLaw.PnApn,
                "angle_only_pn" => OrdnanceGuidanceLaw.AngleOnlyPn,
                "pure_pursuit" => OrdnanceGuidanceLaw.PurePursuit,
                _ => throw new InvalidDataException(
                    "Unsupported guidance.guidance_law; expected pn_apn, angle_only_pn, or pure_pursuit."),
            };
            OrdnanceHandoffMode handoffMode = handoffModeText switch
            {
                "omniscient_hobs" => OrdnanceHandoffMode.OmniscientHobs,
                "lobl_fov_only" => OrdnanceHandoffMode.LoblFovOnly,
                _ => throw new InvalidDataException(
                    "Unsupported guidance.handoff_mode; expected omniscient_hobs or lobl_fov_only."),
            };
            GuidanceComputerKind guidanceComputer = guidanceComputerText switch
            {
                "analog_rate_loop" => GuidanceComputerKind.AnalogRateLoop,
                "digital_hybrid_gnc" => GuidanceComputerKind.DigitalHybridGnc,
                _ => throw new InvalidDataException(
                    "Unsupported guidance.guidance_computer; expected analog_rate_loop or digital_hybrid_gnc."),
            };
            ClosingSpeedSource closingSpeedSource = closingSpeedSourceText switch
            {
                "none" => ClosingSpeedSource.None,
                "measured_doppler" => ClosingSpeedSource.MeasuredDoppler,
                "nominal_constant" => ClosingSpeedSource.NominalConstant,
                "ins_or_optical_expansion" => ClosingSpeedSource.InsOrOpticalExpansion,
                _ => throw new InvalidDataException(
                    "Unsupported guidance.closing_speed_source; expected none, measured_doppler, nominal_constant, or ins_or_optical_expansion."),
            };
            NavSensorMask? installedNavSensors = navSensorsSequence is null
                ? null
                : ParseNavSensorMask(navSensorsSequence);

            try
            {
                guidance = new OrdnanceGuidanceDefinition(
                    midcourseHz, terminalHz, pnGain, apnGain, cnAlpha, cnMax, inducedDragK,
                    finCnPerRad, finArmM, finMaxRad, finRateRadps, tvcMaxRad, tvcRateRadps, tvcArmM,
                    maxAccelMps2, maxAoaRad, maxRateRadps, handoffConeRad, rateKp, aoaKp,
                    navigationSuite, guidanceLaw, handoffMode, nominalClosingSpeedMps, finHingeQRefPa,
                    installedNavSensors, guidanceComputer, closingSpeedSource);
            }
            catch (ArgumentException error)
            {
                throw new InvalidDataException(error.Message, error);
            }

            guidanceOut = guidance;
        }

        Fields? seekerFields = fields.OptionalMapping("seeker");
        if (seekerFields is not null)
        {
            RfReceiverSpec receiver = ReadReceiverSpecFields(seekerFields.Mapping("receiver"));
            double gimbalLimitRad = seekerFields.Number("gimbal_limit_rad");
            double dopplerGateHalfWidthMps = seekerFields.Number("doppler_gate_half_width_mps");
            double minClosingSpeedMps = seekerFields.Number("min_closing_speed_mps");
            double coastDurationS = seekerFields.Number("coast_duration_s");
            double dropThresholdS = seekerFields.Number("drop_threshold_s");
            bool requireContinuousIllumination = seekerFields.Boolean("require_continuous_illumination");
            bool requireRearReference = seekerFields.Boolean("require_rear_reference");
            bool midcourseDatalinkEnabled = seekerFields.OptionalBoolean("midcourse_datalink") ?? false;
            double handoffRangeM = seekerFields.OptionalNumber("handoff_range_m") ?? 0.0;
            bool floodIllumination = seekerFields.OptionalBoolean("flood_illumination") ?? false;
            RfAntennaPattern rearAntenna = default;
            Fields? rearFields = seekerFields.OptionalMapping("rear_reference");
            if (rearFields is not null)
            {
                rearAntenna = ReadAntennaPatternFields(rearFields.Mapping("antenna"));
                rearFields.Finish();
            }

            CcmConfig? ccm = ReadOptionalSeekerCcm(seekerFields);
            FrontEndConfig? frontEnd = ReadOptionalFrontEnd(seekerFields, "front_end");
            seekerFields.Finish();
            try
            {
                seekerSpec = new SarhSeekerSpec(
                    receiver,
                    gimbalLimitRad,
                    dopplerGateHalfWidthMps,
                    minClosingSpeedMps,
                    coastDurationS,
                    dropThresholdS,
                    requireContinuousIllumination,
                    requireRearReference,
                    midcourseDatalinkEnabled,
                    handoffRangeM,
                    rearAntenna,
                    ccm,
                    floodIllumination,
                    frontEnd);
                seekerCcm = ccm;
                seekerFrontEnd = frontEnd;
            }
            catch (ArgumentException error)
            {
                throw new InvalidDataException(error.Message, error);
            }

            if (guidance is null)
            {
                throw new InvalidDataException("An ordnance 'seeker' block requires a 'guidance' block.");
            }
        }

        Fields? irSeekerFields = fields.OptionalMapping("ir_seeker");
        if (irSeekerFields is not null)
        {
            IrSeekerSpec parsed = ReadIrSeekerSpec(irSeekerFields);
            if (guidance is null)
            {
                throw new InvalidDataException("An ordnance 'ir_seeker' block requires a 'guidance' block.");
            }

            if (seekerSpec is not null && guidance.GuidanceComputerKind == GuidanceComputerKind.AnalogRateLoop)
            {
                throw new InvalidDataException("An AnalogRateLoop ordnance cannot declare both 'seeker' (SARH) and 'ir_seeker' blocks.");
            }

            irSeekerOut = parsed;
        }

        if (cnAlphaInput is { } cnAlphaValue)
        {
            if (guidance is not null)
            {
                throw new InvalidDataException("Ordnance 'aero.cn_alpha_per_rad' is only valid for unguided ordnance; guided ordnance uses 'guidance.cn_alpha_per_rad'.");
            }

            if (!double.IsFinite(cnAlphaValue) || cnAlphaValue < 0.0)
            {
                throw new InvalidDataException("Ordnance 'aero.cn_alpha_per_rad' must be finite and nonnegative.");
            }

            unguidedCnAlpha = cnAlphaValue;
        }

        try
        {
            _ = new OrdnanceDefinition(launchMass, inertia[0], inertia[1], area, length,
                cxK, distFromCmToStab, wdK, dragCurve, stages, guidance, cnAlphaInput ?? 0.0,
                maxBatterySInput ?? double.PositiveInfinity);
        }
        catch (ArgumentException error)
        {
            throw new InvalidDataException(error.Message, error);
        }

        writer.Write(launchMass);
        writer.Write(inertia[0]);
        writer.Write(inertia[1]);
        writer.Write(area);
        writer.Write(length);
        maxBatterySOut = maxBatterySInput ?? double.PositiveInfinity;
        writer.Write(cxK);
        writer.Write(distFromCmToStab);
        writer.Write(wdK.X);
        writer.Write(wdK.Y);
        writer.Write(wdK.Z);
        writer.Write((uint)dragCurve.Length);
        foreach (OrdnanceDragPoint point in dragCurve)
        {
            writer.Write(point.Mach);
            writer.Write(point.Cd);
        }

        writer.Write((uint)stages.Length);
        foreach (OrdnanceMotorStage stage in stages)
        {
            writer.Write(stage.DelayS);
            writer.Write(stage.BurnTimeS);
            writer.Write(stage.PropellantMassKg);
            writer.Write(stage.SeaLevelThrustN);
            writer.Write(stage.VacuumThrustN);
        }

        if (guidance is null)
        {
            return 1;
        }

        writer.Write(guidance.MidcourseHz);
        writer.Write(guidance.TerminalHz);
        writer.Write(guidance.PnGain);
        writer.Write(guidance.ApnGain);
        writer.Write(guidance.CnAlphaPerRad);
        writer.Write(guidance.CnMax);
        writer.Write(guidance.InducedDragK);
        writer.Write(guidance.FinCnPerRad);
        writer.Write(guidance.FinArmM);
        writer.Write(guidance.FinMaxRad);
        writer.Write(guidance.FinRateRadps);
        writer.Write(guidance.TvcMaxRad);
        writer.Write(guidance.TvcRateRadps);
        writer.Write(guidance.TvcArmM);
        writer.Write(guidance.MaxAccelMps2);
        writer.Write(guidance.MaxAoaRad);
        writer.Write(guidance.MaxRateRadps);
        writer.Write(guidance.HandoffConeRad);
        writer.Write(guidance.RateKp);
        writer.Write(guidance.AoaKp);
        return 2;
    }

    private static void WriteBallistic(
        BinaryWriter writer,
        Fields fields,
        out ChaffObscurationParameters? obscuration,
        out FlareThermalParameters? flareThermal)
    {
        obscuration = null;
        flareThermal = null;
        string kindText = fields.Text("kind");
        BallisticKind kind = kindText switch
        {
            "projectile" => BallisticKind.Projectile,
            "chaff" => BallisticKind.Chaff,
            "flare" => BallisticKind.Flare,
            _ => throw new InvalidDataException($"Unsupported ballistic kind '{kindText}'.")
        };

        double massKg = fields.Number("mass_kg");
        double caliberM = fields.Number("caliber_m");
        double dispersionRad = fields.Number("dispersion_rad");

        YamlSequenceNode cdSequence = fields.OptionalSequence("cd_curve")
            ?? throw new InvalidDataException("Missing key 'cd_curve'.");
        var cdCurve = new OrdnanceDragPoint[cdSequence.Children.Count];
        for (int i = 0; i < cdSequence.Children.Count; i++)
        {
            if (cdSequence.Children[i] is not YamlSequenceNode pair || pair.Children.Count != 2 ||
                pair.Children[0] is not YamlScalarNode { Value: string machText } ||
                pair.Children[1] is not YamlScalarNode { Value: string cdText } ||
                !double.TryParse(machText, NumberStyles.Float, CultureInfo.InvariantCulture, out double mach) ||
                !double.TryParse(cdText, NumberStyles.Float, CultureInfo.InvariantCulture, out double cd))
            {
                throw new InvalidDataException("Each 'cd_curve' entry must be a [mach, cd] number pair.");
            }

            cdCurve[i] = new OrdnanceDragPoint(mach, cd);
        }

        BallisticDecoyParameters? decoy = null;
        Fields? decoyFields = fields.OptionalMapping("decoy");
        if (decoyFields is not null)
        {
            decoy = new BallisticDecoyParameters(
                decoyFields.Number("bloom_time_s"),
                decoyFields.Number("bloom_area_multiplier"),
                decoyFields.Number("burn_time_s"),
                decoyFields.Number("peak_intensity"));
            decoyFields.Finish();
        }

        Fields? obscurationFields = fields.OptionalMapping("chaff_obscuration");
        if (obscurationFields is not null)
        {
            if (kind != BallisticKind.Chaff)
            {
                throw new InvalidDataException("'chaff_obscuration' is only valid for kind 'chaff'.");
            }

            obscuration = new ChaffObscurationParameters(
                obscurationFields.Number("initial_radius_m"),
                obscurationFields.Number("max_cloud_radius_m"),
                obscurationFields.Number("bloom_time_s"),
                obscurationFields.Number("extinction_cross_section_m2_per_kg"),
                obscurationFields.OptionalNumber("band_extinction_scale") ?? 1.0,
                obscurationFields.Number("resonance_frequency_hz"),
                obscurationFields.Number("resonance_half_width_hz"),
                obscurationFields.Number("doppler_spread_mps"));
            obscurationFields.Finish();
        }

        FlareThermalParameters? thermal = null;
        Fields? flareThermalFields = fields.OptionalMapping("flare_thermal");
        if (flareThermalFields is not null)
        {
            if (kind != BallisticKind.Flare)
            {
                throw new InvalidDataException("'flare_thermal' is only valid for kind 'flare'.");
            }

            thermal = new FlareThermalParameters(
                flareThermalFields.Number("rise_time_s"),
                flareThermalFields.Number("burn_time_s"),
                flareThermalFields.Number("min_mass_fraction"),
                flareThermalFields.Number("thruster_force_n"),
                flareThermalFields.Number("thruster_burn_s"),
                flareThermalFields.Number("uvc_peak_wsr"),
                flareThermalFields.Number("near_uv_peak_wsr"),
                flareThermalFields.Number("swir_peak_wsr"),
                flareThermalFields.Number("mwir_cont_peak_wsr"),
                flareThermalFields.Number("mwir_plume_peak_wsr"),
                flareThermalFields.Number("lwir_peak_wsr"));
            flareThermalFields.Finish();
        }

        try
        {
            BallisticDefinition definition = new BallisticDefinition(kind, massKg, caliberM, dispersionRad, cdCurve, decoy);
            if (obscuration is { } p)
            {
                _ = definition.WithChaffObscuration(in p);
            }

            if (thermal is { } t)
            {
                _ = definition.WithFlareThermal(in t);
            }
        }
        catch (ArgumentException error)
        {
            throw new InvalidDataException(error.Message, error);
        }

        flareThermal = thermal;
        writer.Write((byte)kind);
        writer.Write(massKg);
        writer.Write(caliberM);
        writer.Write(dispersionRad);
        if (decoy is { } d)
        {
            writer.Write((byte)1);
            writer.Write(d.BloomTimeS);
            writer.Write(d.BloomAreaMultiplier);
            writer.Write(d.BurnTimeS);
            writer.Write(d.PeakIntensity);
        }
        else
        {
            writer.Write((byte)0);
        }

        writer.Write((uint)cdCurve.Length);
        foreach (OrdnanceDragPoint point in cdCurve)
        {
            writer.Write(point.Mach);
            writer.Write(point.Cd);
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

    private static ushort WriteAirframe(BinaryWriter writer, Fields fields, bool hasDual, out GainKnot[]? lateralGainSchedule)
    {
        // A table airframe takes no station keys: any that are present stay unread and are rejected.
        if (fields.OptionalMapping("aerodynamics") is { } aerodynamics)
        {
            return WriteTableAirframe(writer, fields, aerodynamics, hasDual, out lateralGainSchedule);
        }

        lateralGainSchedule = null;
        writer.Write(fields.Number("mass_kg"));
        Fields inertia = fields.Mapping("inertia");
        writer.Write(inertia.Number("x_kg_m2"));
        writer.Write(inertia.Number("y_kg_m2"));
        writer.Write(inertia.Number("z_kg_m2"));
        double? productXz = inertia.OptionalNumber("xz_kg_m2");
        inertia.Finish();
        double? fullProductXz = null;
        if (hasDual)
        {
            ForbidDualLegacy(fields, "maximum_thrust_n", "thrust_lag_s", "thrust_lag_ms", "thrust_table");
            writer.Write(0.0);
        }
        else
        {
            writer.Write(fields.Number("maximum_thrust_n"));
        }

        double thrustLag = hasDual ? 0.0 : fields.OptionalTimeS("thrust_lag");
        if (thrustLag < 0)
        {
            throw new InvalidDataException("The thrust time constant must be nonnegative.");
        }

        Fields? fuel = fields.OptionalMapping("fuel");
        Fields? control = fields.OptionalMapping("control");
        Fields? thrustTable = hasDual ? null : fields.OptionalMapping("thrust_table");
        if (hasDual && fuel is null)
        {
            throw new InvalidDataException("dual_regime_propulsion requires fuel with capacity_kg > 0.");
        }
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
                WriteFuel(writer, fuel, hasDual);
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
                WriteControl(writer, control, out lateralGainSchedule);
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
                WriteFuel(writer, fuel, hasDual);
            }

            WriteControl(writer, control, out lateralGainSchedule);
            return 6;
        }

        if (fuel is not null)
        {
            writer.Write(horizontalLag);
            writer.Write(verticalLag);
            writer.Write(thrustLag);
            WriteFuel(writer, fuel, hasDual);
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
    private static ushort WriteTableAirframe(BinaryWriter writer, Fields fields, Fields aerodynamics, bool hasDual,
        out GainKnot[]? lateralGainSchedule)
    {
        writer.Write(fields.Number("mass_kg"));
        Fields inertia = fields.Mapping("inertia");
        writer.Write(inertia.Number("x_kg_m2"));
        writer.Write(inertia.Number("y_kg_m2"));
        writer.Write(inertia.Number("z_kg_m2"));
        double? productXz = inertia.OptionalNumber("xz_kg_m2");
        inertia.Finish();
        if (hasDual)
        {
            ForbidDualLegacy(fields, "maximum_thrust_n", "thrust_lag_s", "thrust_lag_ms", "thrust_table");
            writer.Write(0.0);
        }
        else
        {
            writer.Write(fields.Number("maximum_thrust_n"));
        }

        double thrustLag = hasDual ? 0.0 : fields.OptionalTimeS("thrust_lag");
        if (thrustLag < 0)
        {
            throw new InvalidDataException("The thrust time constant must be nonnegative.");
        }

        writer.Write(thrustLag);
        Fields? fuel = fields.OptionalMapping("fuel");
        Fields? control = fields.OptionalMapping("control");
        Fields? thrustTable = hasDual ? null : fields.OptionalMapping("thrust_table");
        if (hasDual && fuel is null)
        {
            throw new InvalidDataException("dual_regime_propulsion requires fuel with capacity_kg > 0.");
        }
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
            WriteFuel(writer, fuel, hasDual);
        }

        writer.Write((byte)(thrustTable is null ? 0 : 1));
        if (thrustTable is not null)
        {
            WriteThrustTable(writer, thrustTable);
        }

        Aerodynamics(aerodynamics).Write(writer);
        writer.Write((byte)(control is null ? 0 : 1));
        lateralGainSchedule = null;
        if (control is not null)
        {
            WriteControl(writer, control, out lateralGainSchedule);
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

    private static void ForbidDualLegacy(Fields fields, params string[] names)
    {
        foreach (string name in names)
        {
            if (fields.Has(name))
            {
                throw new InvalidDataException($"'{name}' is forbidden when dual_regime_propulsion is authored.");
            }
        }
    }

    private static MachAeroCorrections? ReadOptionalMachAeroCorrections(Fields fields)
    {
        bool hasAllowKey = fields.Has("allow_mach_term_stacking");
        bool allowStacking = fields.OptionalBoolean("allow_mach_term_stacking") ?? false;
        Fields? acFields = fields.OptionalMapping("mach_ac_shift");
        Fields? waveFields = fields.OptionalMapping("mach_wave_drag");
        if (acFields is null && waveFields is null)
        {
            if (hasAllowKey)
            {
                throw new InvalidDataException("allow_mach_term_stacking requires mach_ac_shift or mach_wave_drag.");
            }

            return null;
        }

        double[] acMachs = [];
        double[] deltaXAc = [];
        double[] deltaCm0 = [];
        if (acFields is not null)
        {
            acMachs = acFields.Numbers("mach");
            deltaXAc = acFields.Numbers("delta_x_ac_mac");
            deltaCm0 = acFields.Has("delta_cm0") ? acFields.Numbers("delta_cm0") : new double[acMachs.Length];
            acFields.Finish();
        }

        double[] waveMachs = [];
        double[] waveCls = [];
        double[] deltaCdWave = [];
        if (waveFields is not null)
        {
            waveCls = waveFields.Numbers("cl");
            YamlSequenceNode rows = waveFields.OptionalSequence("rows") ??
                throw new InvalidDataException("mach_wave_drag needs rows.");
            waveFields.Finish();
            var machList = new List<double>();
            var valueList = new List<double>();
            foreach (YamlNode node in rows.Children)
            {
                var row = new Fields(node);
                machList.Add(row.Number("mach"));
                double[] values = row.Numbers("delta_cd_wave");
                row.Finish();
                if (values.Length != waveCls.Length)
                {
                    throw new InvalidDataException("Each mach_wave_drag row needs one value per CL knot.");
                }

                valueList.AddRange(values);
            }

            waveMachs = machList.ToArray();
            deltaCdWave = valueList.ToArray();
        }

        try
        {
            return new MachAeroCorrections(acMachs, deltaXAc, deltaCm0, waveMachs, waveCls, deltaCdWave, allowStacking);
        }
        catch (ArgumentException error)
        {
            throw new InvalidDataException($"Invalid Mach corrections: {error.Message}", error);
        }
    }

    private static DualRegimePropulsion? ReadOptionalDualRegimePropulsion(Fields fields)
    {
        Fields? block = fields.OptionalMapping("dual_regime_propulsion");
        if (block is null)
        {
            return null;
        }

        Fields blockFields = block;
        double milThrottle = blockFields.Number("mil_throttle");
        double abMinFraction = blockFields.OptionalNumber("ab_min_fraction") ?? 0.0;
        double dryLagUp = blockFields.TimeS("dry_lag_up");
        double dryLagDown = blockFields.TimeS("dry_lag_down");
        // Afterburner lag constants are required only when afterburner tables exist (u_mil < 1).
        // A dry-only engine may omit them; baked and loaded as zero and never used.
        double abLagUp = milThrottle < 1.0 || blockFields.Has("ab_lag_up_s") || blockFields.Has("ab_lag_up_ms")
            ? blockFields.TimeS("ab_lag_up") : 0.0;
        double abLagDown = milThrottle < 1.0 || blockFields.Has("ab_lag_down_s") || blockFields.Has("ab_lag_down_ms")
            ? blockFields.TimeS("ab_lag_down") : 0.0;

        (double[] Machs, double[] Altitudes, double[] Values) ReadTable(string tableName, string valueKey)
        {
            Fields table = blockFields.Mapping(tableName);
            double[] machs = table.Numbers("mach");
            YamlSequenceNode rows = table.OptionalSequence("rows") ??
                throw new InvalidDataException($"dual_regime_propulsion.{tableName} needs rows.");
            table.Finish();
            if (rows.Children.Count < 2)
            {
                throw new InvalidDataException($"dual_regime_propulsion.{tableName} needs at least two altitude rows.");
            }

            var altitudes = new double[rows.Children.Count];
            var values = new List<double>();
            for (int index = 0; index < rows.Children.Count; index++)
            {
                var row = new Fields(rows.Children[index]);
                altitudes[index] = row.LengthM("altitude");
                double[] rowValues = row.Numbers(valueKey);
                row.Finish();
                if (rowValues.Length != machs.Length)
                {
                    throw new InvalidDataException($"dual_regime_propulsion.{tableName} needs one value per Mach knot.");
                }

                values.AddRange(rowValues);
            }

            return (machs, altitudes, values.ToArray());
        }

        var idle = ReadTable("dry_idle_thrust_table", "thrust_n");
        var mil = ReadTable("dry_mil_thrust_table", "thrust_n");
        var tsfcDry = ReadTable("tsfc_dry_kg_per_n_s_table", "tsfc_kg_per_n_s");
        (double[] Machs, double[] Altitudes, double[] Values)? abMax = null;
        (double[] Machs, double[] Altitudes, double[] Values)? tsfcAb = null;
        if (blockFields.Has("ab_max_thrust_table"))
        {
            abMax = ReadTable("ab_max_thrust_table", "thrust_n");
        }

        if (blockFields.Has("tsfc_ab_total_kg_per_n_s_table"))
        {
            tsfcAb = ReadTable("tsfc_ab_total_kg_per_n_s_table", "tsfc_kg_per_n_s");
        }

        blockFields.Finish();
        bool SameGrid((double[] Machs, double[] Altitudes, double[] Values) table) =>
            table.Machs.SequenceEqual(idle.Machs) && table.Altitudes.SequenceEqual(idle.Altitudes);
        if (!SameGrid(mil) || !SameGrid(tsfcDry))
        {
            throw new InvalidDataException("All dual_regime_propulsion tables must share identical Mach and altitude grids.");
        }

        if (abMax is { } abMaxTable && !SameGrid(abMaxTable))
        {
            throw new InvalidDataException("All dual_regime_propulsion tables must share identical Mach and altitude grids.");
        }

        if (tsfcAb is { } tsfcAbTable && !SameGrid(tsfcAbTable))
        {
            throw new InvalidDataException("All dual_regime_propulsion tables must share identical Mach and altitude grids.");
        }

        ReadOnlySpan<double> abMaxValues = abMax is { } startHit ? startHit.Values : default;
        ReadOnlySpan<double> tsfcAbValues = tsfcAb is { } abHit ? abHit.Values : default;
        try
        {
            return new DualRegimePropulsion(milThrottle, abMinFraction, dryLagUp, dryLagDown, abLagUp, abLagDown,
                idle.Altitudes, idle.Machs, idle.Values, mil.Values, tsfcDry.Values, abMaxValues, tsfcAbValues);
        }
        catch (ArgumentException error)
        {
            throw new InvalidDataException($"Invalid dual_regime_propulsion: {error.Message}", error);
        }
    }

    private static void WriteMachAeroCorrections(BinaryWriter writer, MachAeroCorrections corrections)
    {
        byte mask = 0;
        if (corrections.HasAcShift)
        {
            mask |= 0x01;
        }

        if (corrections.HasWaveDrag)
        {
            mask |= 0x02;
        }

        if (corrections.AllowMachTermStacking)
        {
            mask |= 0x04;
        }

        writer.Write(mask);
        if (corrections.HasAcShift)
        {
            writer.Write((uint)corrections.AcMachs.Length);
            foreach (double mach in corrections.AcMachs)
            {
                writer.Write(mach);
            }

            foreach (double value in corrections.DeltaXAcMac)
            {
                writer.Write(value);
            }

            foreach (double value in corrections.DeltaCm0)
            {
                writer.Write(value);
            }
        }

        if (corrections.HasWaveDrag)
        {
            writer.Write((uint)corrections.WaveMachs.Length);
            writer.Write((uint)corrections.WaveCls.Length);
            foreach (double mach in corrections.WaveMachs)
            {
                writer.Write(mach);
            }

            foreach (double cl in corrections.WaveCls)
            {
                writer.Write(cl);
            }

            foreach (double value in corrections.DeltaCdWave)
            {
                writer.Write(value);
            }
        }
    }

    private static void WriteDualRegimePropulsion(BinaryWriter writer, DualRegimePropulsion engine)
    {
        writer.Write(engine.MilThrottle);
        writer.Write(engine.AbMinFraction);
        writer.Write(engine.DryLagUpS);
        writer.Write(engine.DryLagDownS);
        writer.Write(engine.AbLagUpS);
        writer.Write(engine.AbLagDownS);
        writer.Write((uint)engine.Machs.Length);
        writer.Write((uint)engine.AltitudesM.Length);
        foreach (double mach in engine.Machs)
        {
            writer.Write(mach);
        }

        foreach (double altitude in engine.AltitudesM)
        {
            writer.Write(altitude);
        }

        foreach (double value in engine.DryIdleThrustN)
        {
            writer.Write(value);
        }

        foreach (double value in engine.DryMilThrustN)
        {
            writer.Write(value);
        }

        foreach (double value in engine.TsfcDryKgPerNs)
        {
            writer.Write(value);
        }

        if (engine.HasAfterburnerTables)
        {
            foreach (double value in engine.AbMaxThrustN)
            {
                writer.Write(value);
            }

            foreach (double value in engine.TsfcAbTotalKgPerNs)
            {
                writer.Write(value);
            }
        }
    }

    private static void WriteFuel(BinaryWriter writer, Fields fuel, bool hasDual = false)
    {
        writer.Write(fuel.Number("capacity_kg"));
        if (hasDual)
        {
            if (fuel.Has("maximum_flow_kg_per_s"))
            {
                throw new InvalidDataException("fuel.maximum_flow_kg_per_s is forbidden with dual_regime_propulsion.");
            }

            writer.Write(0.0);
        }
        else
        {
            writer.Write(fuel.Number("maximum_flow_kg_per_s"));
        }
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

    private static void WriteControl(BinaryWriter writer, Fields control, out GainKnot[]? lateralGainSchedule)
    {
        lateralGainSchedule = null;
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

        YamlSequenceNode? lateral = id == 0 ? null : control.OptionalSequence("lateral_gain_schedule");
        if (lateral is not null && lateral.Children.Count < 2)
        {
            throw new InvalidDataException(
                "A lateral gain schedule needs at least two knots; omit it to inherit the pitch schedule.");
        }

        if (lateral is not null)
        {
            var knots = new List<GainKnot>(lateral.Children.Count);
            double previousLateralPressure = -1;
            double previousLateralGain = double.PositiveInfinity;
            foreach (YamlNode node in lateral.Children)
            {
                var knot = new Fields(node);
                double pressure = knot.Number("dynamic_pressure_pa");
                double gain = knot.Number("gain_multiplier_lin");
                if (pressure < 0 || pressure <= previousLateralPressure || gain < 0 || gain >= previousLateralGain)
                {
                    throw new InvalidDataException(
                        "Lateral gain schedule requires nonnegative values, rising pressure and strictly falling gain.");
                }

                knots.Add(new GainKnot(pressure, gain));
                previousLateralPressure = pressure;
                previousLateralGain = gain;
                knot.Finish();
            }

            lateralGainSchedule = knots.ToArray();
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

    private static RadarModeProfile[]? ReadOptionalRadarModeProfiles(Fields fields)
    {
        YamlSequenceNode? sequence = fields.OptionalSequence("mode_profiles");
        if (sequence is null)
        {
            return null;
        }

        if (sequence.Children.Count == 0)
        {
            throw new InvalidDataException("'mode_profiles' must not be empty; omit it for a single-waveform radar asset.");
        }

        if (sequence.Children.Count > RadarDefinition.MaxModeProfiles)
        {
            throw new InvalidDataException(
                $"'mode_profiles' supports at most {RadarDefinition.MaxModeProfiles} entries.");
        }

        var profiles = new RadarModeProfile[sequence.Children.Count];
        ulong seenPairs = 0;
        for (int i = 0; i < profiles.Length; i++)
        {
            var entry = new Fields(sequence.Children[i]);
            RfRadarMode mode = ParseRadarMode(entry.Text("radar_mode"));
            WaveformConfig waveform = ReadWaveformConfigFields(entry.Mapping("waveform"));
            RfReceiverSpec receiver = default;
            bool hasReceiverOverride = false;
            Fields? receiverFields = entry.OptionalMapping("receiver");
            if (receiverFields is not null)
            {
                receiver = ReadReceiverSpecFields(receiverFields);
                hasReceiverOverride = true;
            }

            FrontEndConfig? frontEnd = ReadOptionalFrontEnd(entry, "front_end");
            CcmConfig? ccm = ReadOptionalRadarCcm(entry);
            entry.Finish();
            try
            {
                WaveformEmitter.ValidateWaveform(in waveform);
                if (hasReceiverOverride)
                {
                    RfDefinitionValidation.ValidateReceiverSpec(in receiver);
                    if (receiver.Role != RfReceiverRole.TwoWayRadar)
                    {
                        throw new InvalidDataException(
                            "Radar mode profile receiver override requires TwoWayRadar receiver role.");
                    }
                }
            }
            catch (ArgumentException error)
            {
                throw new InvalidDataException($"Invalid radar mode profile at index {i}: {error.Message}", error);
            }

            // ParseRadarMode and ParsePrfRegime have already restricted both values to their defined
            // enum members, so the (mode, prf) pair fits in bits 0..27 of the uniqueness mask.
            int pairBit = ((int)mode * 4) + (int)waveform.PrfRegime;
            ulong pairMask = 1UL << pairBit;
            if ((seenPairs & pairMask) != 0)
            {
                throw new InvalidDataException(
                    $"Duplicate radar mode profile for radar_mode '{mode}' and waveform.prf_regime '{waveform.PrfRegime}' at index {i}.");
            }

            seenPairs |= pairMask;
            profiles[i] = new RadarModeProfile
            {
                Mode = mode,
                Waveform = waveform,
                HasReceiverOverride = hasReceiverOverride,
                Receiver = receiver,
                HasFrontEndOverride = frontEnd.HasValue,
                FrontEnd = frontEnd ?? default,
                HasCcmOverride = ccm.HasValue,
                Ccm = ccm ?? default,
            };
        }

        return profiles;
    }

    private static RfRadarMode ParseRadarMode(string text) => text switch
    {
        "rws" => RfRadarMode.Rws,
        "vs" => RfRadarMode.Vs,
        "tws" => RfRadarMode.Tws,
        "sam" => RfRadarMode.Sam,
        "stt" => RfRadarMode.Stt,
        "acm" => RfRadarMode.Acm,
        "ram" => RfRadarMode.Ram,
        _ => throw new InvalidDataException($"Unknown radar mode '{text}'."),
    };

    private static int WriteRadar(
        BinaryWriter writer,
        Fields fields,
        out RadarTrackerKind kind,
        out double alphaGain,
        out double betaGain)
    {
        WriteApertureConfig(writer, fields.Mapping("aperture"));
        WriteWaveformConfig(writer, fields.Mapping("waveform"));
        WriteReceiverSpec(writer, fields.Mapping("receiver"));
        return WriteTrackerConfig(writer, fields.Mapping("tracker"), out kind, out alphaGain, out betaGain);
    }

    private static void WriteRwr(BinaryWriter writer, Fields fields)
    {
        WriteReceiverSpec(writer, fields.Mapping("receiver"));
    }

    private static RwrCoverage? ReadOptionalRwrCoverage(Fields fields)
    {
        Fields? coverageFields = fields.OptionalMapping("elevation_coverage");
        if (coverageFields is null)
        {
            return null;
        }

        double minEl = coverageFields.Number("min_elevation_rad");
        double maxEl = coverageFields.Number("max_elevation_rad");
        bool hasEl = coverageFields.OptionalBoolean("has_elevation_measurement") ?? true;
        coverageFields.Finish();
        var coverage = new RwrCoverage(minEl, maxEl, hasEl);
        try
        {
            coverage.Validate();
        }
        catch (ArgumentException error)
        {
            throw new InvalidDataException(error.Message, error);
        }

        return coverage;
    }

    private static RwrMeasurementQuality? ReadOptionalRwrQuality(Fields fields)
    {
        Fields? qualityFields = fields.OptionalMapping("measurement_quality");
        if (qualityFields is null)
        {
            return null;
        }

        var quality = new RwrMeasurementQuality(
            qualityFields.Number("frequency_sigma_hz"),
            qualityFields.Number("bandwidth_relative_sigma"),
            qualityFields.Number("pri_relative_sigma"));
        qualityFields.Finish();
        try
        {
            quality.Validate();
        }
        catch (ArgumentException error)
        {
            throw new InvalidDataException(error.Message, error);
        }

        return quality;
    }

    private static RfTargetPropulsionKind? ReadOptionalAirframePropulsionKind(Fields fields)
    {
        string? text = fields.OptionalText("propulsion_kind");
        if (text is null)
        {
            return null;
        }

        return text switch
        {
            "unknown" => RfTargetPropulsionKind.Unknown,
            "piston_propeller" or "piston" => RfTargetPropulsionKind.PistonPropeller,
            "jet" => RfTargetPropulsionKind.Jet,
            "none" => RfTargetPropulsionKind.None,
            _ => throw new InvalidDataException($"Unknown airframe propulsion_kind '{text}'."),
        };
    }

    private static ThermalSourceProfile? ReadOptionalThermalSource(Fields fields, bool defaultRocket)
    {
        Fields? src = fields.OptionalMapping("thermal_source");
        if (src is null)
        {
            return null;
        }

        string profileText = src.OptionalText("profile") ?? (defaultRocket ? "default_rocket_motor" : "default_aircraft");
        ThermalSourceProfile p = profileText switch
        {
            "default_aircraft" => ThermalSourceProfile.DefaultAircraft,
            "recessed_lo_aircraft" => ThermalSourceProfile.RecessedLoAircraft,
            "default_rocket_motor" => ThermalSourceProfile.DefaultRocketMotor,
            _ => throw new InvalidDataException(
                $"Unknown thermal_source.profile '{profileText}'; expected default_aircraft, recessed_lo_aircraft, or default_rocket_motor."),
        };
        string? kindText = src.OptionalText("kind");
        if (kindText is not null)
        {
            ThermalSourceKind kind = kindText switch
            {
                "aircraft" => ThermalSourceKind.Aircraft,
                "rocket_motor" => ThermalSourceKind.RocketMotor,
                _ => throw new InvalidDataException(
                    $"Unknown thermal_source.kind '{kindText}'; expected aircraft or rocket_motor."),
            };
            if (kind != p.Kind)
            {
                p = kind == ThermalSourceKind.RocketMotor
                    ? ThermalSourceProfile.DefaultRocketMotor
                    : ThermalSourceProfile.DefaultAircraft;
            }
        }

        p = p with
        {
            AfterburnerOn = src.OptionalBoolean("afterburner_on") ?? p.AfterburnerOn,
            LengthM = src.OptionalNumber("length_m") ?? p.LengthM,
            FuselageRadiusM = src.OptionalNumber("fuselage_radius_m") ?? p.FuselageRadiusM,
            NozzleExitAreaM2 = src.OptionalNumber("nozzle_exit_area_m2") ?? p.NozzleExitAreaM2,
            NozzleEmissivity = src.OptionalNumber("nozzle_emissivity") ?? p.NozzleEmissivity,
            NozzleIdleTemperatureK = src.OptionalNumber("nozzle_idle_temperature_k") ?? p.NozzleIdleTemperatureK,
            NozzleMilTemperatureK = src.OptionalNumber("nozzle_mil_temperature_k") ?? p.NozzleMilTemperatureK,
            NozzleAfterburnerTemperatureK = src.OptionalNumber("nozzle_afterburner_temperature_k") ?? p.NozzleAfterburnerTemperatureK,
            NozzleCavityHalfAngleRad = src.OptionalNumber("nozzle_cavity_half_angle_rad") ?? p.NozzleCavityHalfAngleRad,
            NozzleCavityExponent = src.OptionalNumber("nozzle_cavity_exponent") ?? p.NozzleCavityExponent,
            NozzleVentralMaskStart = src.OptionalNumber("nozzle_ventral_mask_start") ?? p.NozzleVentralMaskStart,
            NozzleVentralMaskEnd = src.OptionalNumber("nozzle_ventral_mask_end") ?? p.NozzleVentralMaskEnd,
            NozzleVentralMaskStrength = src.OptionalNumber("nozzle_ventral_mask_strength") ?? p.NozzleVentralMaskStrength,
            PlumeMwirPlumeMilWsr = src.OptionalNumber("plume_mwir_plume_mil_wsr") ?? p.PlumeMwirPlumeMilWsr,
            PlumeMwirPlumeAfterburnerWsr = src.OptionalNumber("plume_mwir_plume_afterburner_wsr") ?? p.PlumeMwirPlumeAfterburnerWsr,
            PlumeSwirMilWsr = src.OptionalNumber("plume_swir_mil_wsr") ?? p.PlumeSwirMilWsr,
            PlumeSwirAfterburnerWsr = src.OptionalNumber("plume_swir_afterburner_wsr") ?? p.PlumeSwirAfterburnerWsr,
            PlumeMwirContMilWsr = src.OptionalNumber("plume_mwir_cont_mil_wsr") ?? p.PlumeMwirContMilWsr,
            PlumeMwirContAfterburnerWsr = src.OptionalNumber("plume_mwir_cont_afterburner_wsr") ?? p.PlumeMwirContAfterburnerWsr,
            PlumePressureExponent = src.OptionalNumber("plume_pressure_exponent") ?? p.PlumePressureExponent,
            PlumeAspectBase = src.OptionalNumber("plume_aspect_base") ?? p.PlumeAspectBase,
            PlumeLengthM = src.OptionalNumber("plume_length_m") ?? p.PlumeLengthM,
            PlumeRadiusM = src.OptionalNumber("plume_radius_m") ?? p.PlumeRadiusM,
            PlumeOcclusionStrength = src.OptionalNumber("plume_occlusion_strength") ?? p.PlumeOcclusionStrength,
            SkinPlanformAreaM2 = src.OptionalNumber("skin_planform_area_m2") ?? p.SkinPlanformAreaM2,
            SkinFrontalAreaM2 = src.OptionalNumber("skin_frontal_area_m2") ?? p.SkinFrontalAreaM2,
            SkinSideAreaM2 = src.OptionalNumber("skin_side_area_m2") ?? p.SkinSideAreaM2,
            SkinSegmentCount = src.OptionalInt32("skin_segment_count", p.SkinSegmentCount),
            PlumeSegmentCount = src.OptionalInt32("plume_segment_count", p.PlumeSegmentCount),
            PlumeTaperRatio = src.OptionalNumber("plume_taper_ratio") ?? p.PlumeTaperRatio,
            PlumeFalloffExponent = src.OptionalNumber("plume_falloff_exponent") ?? p.PlumeFalloffExponent,
            WingSpanM = src.OptionalNumber("wing_span_m") ?? p.WingSpanM,
            WingAreaM2 = src.OptionalNumber("wing_area_m2") ?? p.WingAreaM2,
            SkinEmissivity = src.OptionalNumber("skin_emissivity") ?? p.SkinEmissivity,
            SkinRecoveryFactor = src.OptionalNumber("skin_recovery_factor") ?? p.SkinRecoveryFactor,
            IntakeCompressorAreaM2 = src.OptionalNumber("intake_compressor_area_m2") ?? p.IntakeCompressorAreaM2,
            IntakeCompressorTemperatureK = src.OptionalNumber("intake_compressor_temperature_k") ?? p.IntakeCompressorTemperatureK,
            IntakeEmissivity = src.OptionalNumber("intake_emissivity") ?? p.IntakeEmissivity,
            IntakeHalfAngleRad = src.OptionalNumber("intake_half_angle_rad") ?? p.IntakeHalfAngleRad,
            IntakeExponent = src.OptionalNumber("intake_exponent") ?? p.IntakeExponent,
            RocketMotorThrustN = src.OptionalNumber("rocket_motor_thrust_n") ?? p.RocketMotorThrustN,
            RocketMotorReferenceThrustN = src.OptionalNumber("rocket_motor_reference_thrust_n") ?? p.RocketMotorReferenceThrustN,
            RocketUvcPeakWsr = src.OptionalNumber("rocket_uvc_peak_wsr") ?? p.RocketUvcPeakWsr,
            RocketSwirPeakWsr = src.OptionalNumber("rocket_swir_peak_wsr") ?? p.RocketSwirPeakWsr,
            RocketMwirPlumePeakWsr = src.OptionalNumber("rocket_mwir_plume_peak_wsr") ?? p.RocketMwirPlumePeakWsr,
            RocketMwirContPeakWsr = src.OptionalNumber("rocket_mwir_cont_peak_wsr") ?? p.RocketMwirContPeakWsr,
            RocketLwirPeakWsr = src.OptionalNumber("rocket_lwir_peak_wsr") ?? p.RocketLwirPeakWsr,
            RocketPlumeLengthM = src.OptionalNumber("rocket_plume_length_m") ?? p.RocketPlumeLengthM,
            RocketPlumeRadiusM = src.OptionalNumber("rocket_plume_radius_m") ?? p.RocketPlumeRadiusM,
        };
        src.Finish();
        try
        {
            ThermalSignatureModel.ValidateProfile(in p);
        }
        catch (ArgumentException error)
        {
            throw new InvalidDataException($"Invalid thermal_source: {error.Message}", error);
        }

        return p;
    }

    private static EwPodLimits? ReadOptionalEwPodLimits(Fields fields, in RfAntennaPattern receiverAntenna)
    {
        Fields? limitFields = fields.OptionalMapping("pod_limits");
        if (limitFields is null)
        {
            return null;
        }

        double fovRad = limitFields.OptionalNumber("field_of_view_half_angle_rad") ?? Math.PI;
        bool receiveWhileTransmitting = limitFields.OptionalBoolean("receive_while_transmitting") ?? true;
        double holdTimeoutS = limitFields.OptionalNumber("hold_timeout_s") ?? 0.5;
        RfAntennaPattern txAntenna = receiverAntenna;
        Fields? txFields = limitFields.OptionalMapping("tx_antenna");
        if (txFields is not null)
        {
            txAntenna = ReadAntennaPatternFields(txFields);
        }

        limitFields.Finish();
        var limits = new EwPodLimits(fovRad, receiveWhileTransmitting, holdTimeoutS, txAntenna);
        try
        {
            limits.Validate();
        }
        catch (ArgumentException error)
        {
            throw new InvalidDataException(error.Message, error);
        }

        return limits;
    }

    private static CcmConfig? ReadOptionalSeekerCcm(Fields fields)
    {
        Fields? ccmFields = fields.OptionalMapping("ccm");
        if (ccmFields is null)
        {
            return null;
        }

        CcmConfig defaults = SarhSeekerKernel.DefaultCcmConfig;
        var ccm = new CcmConfig
        {
            SlbGuardRatioLin = ccmFields.OptionalNumber("slb_guard_ratio_lin") ?? defaults.SlbGuardRatioLin,
            SlcNullDepthLin = ccmFields.OptionalNumber("slc_null_depth_lin") ?? defaults.SlcNullDepthLin,
            LeadingEdgeRangeGateM = ccmFields.OptionalNumber("leading_edge_range_gate_m") ?? defaults.LeadingEdgeRangeGateM,
            RangeRateConsistencyTolMps = ccmFields.OptionalNumber("range_rate_consistency_tol_mps") ?? defaults.RangeRateConsistencyTolMps,
            ConicalScanAmSensitivityRad = ccmFields.OptionalNumber("conical_scan_am_sensitivity_rad") ?? defaults.ConicalScanAmSensitivityRad,
            CrossEyeAngleScaleRad = ccmFields.OptionalNumber("cross_eye_angle_scale_rad") ?? defaults.CrossEyeAngleScaleRad,
            CrossEyePhaseAnomalyTolRad = ccmFields.OptionalNumber("cross_eye_phase_anomaly_tol_rad") ?? defaults.CrossEyePhaseAnomalyTolRad,
            BypassCcmGates = ccmFields.OptionalBoolean("bypass_ccm_gates") ?? defaults.BypassCcmGates,
        };
        ccmFields.Finish();
        try
        {
            CounterCountermeasureGate.ValidateConfig(in ccm);
        }
        catch (ArgumentException error)
        {
            throw new InvalidDataException(error.Message, error);
        }

        return ccm;
    }

    private static void WriteEwPod(BinaryWriter writer, Fields fields)
    {
        WriteReceiverSpec(writer, fields.Mapping("receiver"));
        WriteWaveformConfig(writer, fields.Mapping("waveform"));
        WriteJammerParams(writer, fields.Mapping("jammer"));
    }

    private static void WriteSensorMounts(BinaryWriter writer, YamlSequenceNode seq)
    {
        if (seq.Children.Count > 256)
        {
            throw new InvalidDataException("Too many sensor mounts.");
        }

        writer.Write(checked((uint)seq.Children.Count));
        foreach (YamlNode node in seq.Children)
        {
            var mount = new Fields(node);
            SensorMountKind kind = ParseSensorMountKind(mount.Text("kind"));
            string rawAsset = mount.Text("asset");
            if (string.IsNullOrEmpty(rawAsset))
            {
                throw new InvalidDataException("Sensor mount 'asset' must not be empty.");
            }

            string assetPath;
            try
            {
                assetPath = SimDef.NormalizePackPath(rawAsset);
            }
            catch (ArgumentException ex)
            {
                throw new InvalidDataException(ex.Message, ex);
            }
            double[] offset = ReadFixedDoubleVector(
                mount.OptionalSequence("offset_body_m") ?? throw new InvalidDataException("Missing sequence 'offset_body_m'."),
                3, "offset_body_m");
            double[] quat = mount.OptionalSequence("mount_to_body") is { } qSeq
                ? ReadFixedDoubleVector(qSeq, 4, "mount_to_body")
                : [0.0, 0.0, 0.0, 1.0];
            mount.Finish();

            writer.Write((byte)kind);
            byte[] pathBytes = System.Text.Encoding.UTF8.GetBytes(assetPath);
            writer.Write(checked((uint)pathBytes.Length));
            writer.Write(pathBytes);
            writer.Write(offset[0]);
            writer.Write(offset[1]);
            writer.Write(offset[2]);
            writer.Write(quat[0]);
            writer.Write(quat[1]);
            writer.Write(quat[2]);
            writer.Write(quat[3]);
        }
    }

    private static double[] ReadFixedDoubleVector(YamlSequenceNode seq, int expectedCount, string name)
    {
        if (seq.Children.Count != expectedCount)
        {
            throw new InvalidDataException($"'{name}' requires exactly {expectedCount} numbers.");
        }

        var values = new double[expectedCount];
        for (int i = 0; i < expectedCount; i++)
        {
            if (seq.Children[i] is not YamlScalarNode scalar ||
                !double.TryParse(scalar.Value, NumberStyles.Float, CultureInfo.InvariantCulture, out double v) ||
                !double.IsFinite(v))
            {
                throw new InvalidDataException($"Expected finite number in '{name}'.");
            }

            values[i] = v;
        }

        return values;
    }

    private static void WriteAntennaPattern(BinaryWriter writer, Fields antenna)
    {
        writer.Write(antenna.Number("mainlobe_gain_lin"));
        writer.Write(antenna.Number("sidelobe_gain_lin"));
        writer.Write(antenna.Number("half_beamwidth_rad"));
        antenna.Finish();
    }

    private static void WriteReceiverSpec(BinaryWriter writer, Fields rx)
    {
        writer.Write((byte)ParseReceiverRole(rx.Text("role")));
        writer.Write((uint)ParseRfBandField(rx, "passband"));
        writer.Write((byte)ParseCoherence(rx.Text("coherence")));
        writer.Write((byte)ParseAngleTracker(rx.Text("angle_tracker")));
        writer.Write((byte)ParseSteering(rx.Text("steering")));
        writer.Write((byte)ParsePolarization(rx.Text("polarization")));
        writer.Write((uint)ParseEccmFlags(rx.OptionalSequence("eccm_flags")));
        writer.Write(rx.Number("center_frequency_hz"));
        writer.Write(rx.Number("bandwidth_hz"));
        writer.Write(rx.Number("noise_figure_lin"));
        writer.Write(rx.Number("min_detectable_signal_w"));
        writer.Write(rx.Number("system_loss_lin"));
        WriteAntennaPattern(writer, rx.Mapping("antenna"));
        rx.Finish();
    }

    private static void WriteReceiverSpec(BinaryWriter writer, in RfReceiverSpec rx)
    {
        writer.Write((byte)rx.Role);
        writer.Write((uint)rx.Passband);
        writer.Write((byte)rx.Coherence);
        writer.Write((byte)rx.AngleTracker);
        writer.Write((byte)rx.Steering);
        writer.Write((byte)rx.Polarization);
        writer.Write((uint)rx.EccmFlags);
        writer.Write(rx.CenterFrequencyHz);
        writer.Write(rx.BandwidthHz);
        writer.Write(rx.NoiseFigureLin);
        writer.Write(rx.MinDetectableSignalW);
        writer.Write(rx.SystemLossLin);
        writer.Write(rx.Antenna.MainlobeGainLin);
        writer.Write(rx.Antenna.SidelobeGainLin);
        writer.Write(rx.Antenna.HalfBeamwidthRad);
    }

    private static RfAntennaPattern ReadAntennaPatternFields(Fields antenna)
    {
        var pattern = new RfAntennaPattern
        {
            MainlobeGainLin = antenna.Number("mainlobe_gain_lin"),
            SidelobeGainLin = antenna.Number("sidelobe_gain_lin"),
            HalfBeamwidthRad = antenna.Number("half_beamwidth_rad"),
        };
        antenna.Finish();
        return pattern;
    }

    private static RfReceiverSpec ReadReceiverSpecFields(Fields rx)
    {
        var spec = new RfReceiverSpec
        {
            Role = ParseReceiverRole(rx.Text("role")),
            Passband = ParseRfBandField(rx, "passband"),
            Coherence = ParseCoherence(rx.Text("coherence")),
            AngleTracker = ParseAngleTracker(rx.Text("angle_tracker")),
            Steering = ParseSteering(rx.Text("steering")),
            Polarization = ParsePolarization(rx.Text("polarization")),
            EccmFlags = ParseEccmFlags(rx.OptionalSequence("eccm_flags")),
            CenterFrequencyHz = rx.Number("center_frequency_hz"),
            BandwidthHz = rx.Number("bandwidth_hz"),
            NoiseFigureLin = rx.Number("noise_figure_lin"),
            MinDetectableSignalW = rx.Number("min_detectable_signal_w"),
            SystemLossLin = rx.Number("system_loss_lin"),
            Antenna = ReadAntennaPatternFields(rx.Mapping("antenna")),
        };
        rx.Finish();
        return spec;
    }

    private static void WriteSarhSeeker(BinaryWriter writer, SarhSeekerSpec spec)
    {
        writer.Write((byte)OrdnanceSeekerKind.SemiActiveRadar);
        writer.Write(spec.FlagsByte);
        RfReceiverSpec rx = spec.Receiver;
        WriteReceiverSpec(writer, in rx);
        writer.Write(spec.GimbalLimitRad);
        writer.Write(spec.DopplerGateHalfWidthMps);
        writer.Write(spec.MinClosingSpeedMps);
        writer.Write(spec.CoastDurationS);
        writer.Write(spec.DropThresholdS);
        writer.Write(spec.HandoffRangeM);
        writer.Write(spec.RearReferenceAntenna.MainlobeGainLin);
        writer.Write(spec.RearReferenceAntenna.SidelobeGainLin);
        writer.Write(spec.RearReferenceAntenna.HalfBeamwidthRad);
    }

    private static void WriteApertureConfig(BinaryWriter writer, Fields ap)
    {
        writer.Write((byte)ParseSteering(ap.Text("steering")));
        writer.Write((byte)ParseAngleTracker(ap.Text("angle_tracker")));
        WriteAntennaPattern(writer, ap.Mapping("antenna"));
        writer.Write(ap.Number("azimuth_half_width_rad"));
        writer.Write(ap.Number("elevation_half_width_rad"));
        writer.Write(ParseByte(ap.Text("bar_count"), "bar_count"));
        writer.Write(ap.Number("mechanical_slew_rate_radps"));
        writer.Write(ap.Number("dwell_budget_s_per_sec"));
        writer.Write(ParseUShort(ap.Text("total_tr_modules"), "total_tr_modules"));
        writer.Write(ap.Number("nominal_dwell_s"));
        writer.Write(ap.Number("ram_dwell_s"));
        writer.Write(ap.Number("search_rate_hz"));
        writer.Write(ap.Number("track_rate_hz"));
        writer.Write(ap.Number("terminal_stt_rate_hz"));
        ap.Finish();
    }

    private static void WriteWaveformConfig(BinaryWriter writer, Fields wf)
    {
        WaveformConfig waveform = ReadWaveformConfigFields(wf);
        WriteWaveformConfig(writer, in waveform);
    }

    private static WaveformConfig ReadWaveformConfigFields(Fields wf)
    {
        var waveform = new WaveformConfig
        {
            Band = ParseRfBandField(wf, "band"),
            WaveformKind = ParseWaveformKind(wf.Text("kind")),
            Coherence = ParseCoherence(wf.Text("coherence")),
            PrfRegime = ParsePrfRegime(wf.Text("prf_regime")),
            Polarization = ParsePolarization(wf.Text("polarization")),
            EccmFlags = ParseEccmFlags(wf.OptionalSequence("eccm_flags")),
            CenterFrequencyHz = wf.Number("center_frequency_hz"),
            BandwidthHz = wf.Number("bandwidth_hz"),
            PrfHz = wf.Number("prf_hz"),
            PulseWidthS = wf.Number("pulse_width_s"),
            HopSetSize = wf.Unsigned("hop_set_size", 1) is var hops && hops <= ushort.MaxValue
                ? (ushort)hops
                : throw new InvalidDataException("'hop_set_size' exceeds ushort range."),
            PeakPowerW = wf.Number("peak_power_w"),
            SystemLossLin = wf.Number("system_loss_lin"),
        };
        if (wf.OptionalMapping("deception") is { } dec)
        {
            waveform = waveform with
            {
                Deception = new RfDeceptionParams
                {
                    RangeOffsetM = dec.OptionalNumber("range_offset_m") ?? 0.0,
                    DopplerOffsetMps = dec.OptionalNumber("doppler_offset_mps") ?? 0.0,
                    AmModDepth = dec.OptionalNumber("am_mod_depth") ?? 0.0,
                    CrossEyeGainRatio = dec.OptionalNumber("cross_eye_gain_ratio") ?? 0.0,
                    CrossEyePhaseRad = dec.OptionalNumber("cross_eye_phase_rad") ?? 0.0,
                },
            };
            dec.Finish();
        }

        wf.Finish();
        return waveform;
    }

    private static void WriteWaveformConfig(BinaryWriter writer, in WaveformConfig waveform)
    {
        writer.Write((uint)waveform.Band);
        writer.Write((byte)waveform.WaveformKind);
        writer.Write((byte)waveform.Coherence);
        writer.Write((byte)waveform.PrfRegime);
        writer.Write((byte)waveform.Polarization);
        writer.Write((uint)waveform.EccmFlags);
        writer.Write(waveform.CenterFrequencyHz);
        writer.Write(waveform.BandwidthHz);
        writer.Write(waveform.PrfHz);
        writer.Write(waveform.PulseWidthS);
        writer.Write(waveform.HopSetSize);
        writer.Write(waveform.PeakPowerW);
        writer.Write(waveform.SystemLossLin);
        writer.Write(waveform.Deception.RangeOffsetM);
        writer.Write(waveform.Deception.DopplerOffsetMps);
        writer.Write(waveform.Deception.AmModDepth);
        writer.Write(waveform.Deception.CrossEyeGainRatio);
        writer.Write(waveform.Deception.CrossEyePhaseRad);
    }

    private static int WriteTrackerConfig(
        BinaryWriter writer,
        Fields trk,
        out RadarTrackerKind kind,
        out double alphaGain,
        out double betaGain)
    {
        int maxTracks = TrackerConfig.DefaultMaxTracks;
        if (trk.Has("max_tracks"))
        {
            string rawMaxTracks = trk.Text("max_tracks");
            if (!int.TryParse(rawMaxTracks, NumberStyles.None, CultureInfo.InvariantCulture, out maxTracks) ||
                maxTracks < 1 || maxTracks > TrackerAndFusion.MaxTracks)
            {
                throw new InvalidDataException(
                    $"Expected integer in [1, {TrackerAndFusion.MaxTracks}] for 'max_tracks'.");
            }
        }

        string kindText = trk.OptionalText("kind") ?? "imm_kalman";
        kind = kindText switch
        {
            "imm_kalman" => RadarTrackerKind.ImmKalman,
            "alpha_beta" => RadarTrackerKind.AlphaBeta,
            "raw_blip" => RadarTrackerKind.RawBlip,
            _ => throw new InvalidDataException($"Unknown radar tracker kind '{kindText}'."),
        };
        alphaGain = 0.0;
        betaGain = 0.0;
        if (kind == RadarTrackerKind.AlphaBeta)
        {
            double resolvedAlpha = TrackerConfig.DefaultAlphaGain;
            if (trk.Has("alpha_gain"))
            {
                resolvedAlpha = trk.Number("alpha_gain");
                if (!double.IsFinite(resolvedAlpha) || resolvedAlpha <= 0.0 || resolvedAlpha > 1.0)
                {
                    throw new InvalidDataException("'alpha_gain' must be a finite number in (0, 1].");
                }
            }

            double resolvedBeta = TrackerConfig.DefaultBetaGain;
            if (trk.Has("beta_gain"))
            {
                resolvedBeta = trk.Number("beta_gain");
                if (!double.IsFinite(resolvedBeta) || resolvedBeta <= 0.0 || resolvedBeta > 1.0)
                {
                    throw new InvalidDataException("'beta_gain' must be a finite number in (0, 1].");
                }
            }

            alphaGain = resolvedAlpha;
            betaGain = resolvedBeta;
        }
        else if (trk.Has("alpha_gain") || trk.Has("beta_gain"))
        {
            throw new InvalidDataException("'alpha_gain' and 'beta_gain' are only valid when tracker.kind is 'alpha_beta'.");
        }

        writer.Write(ParseByte(trk.Text("init_m"), "init_m"));
        writer.Write(ParseByte(trk.Text("init_n"), "init_n"));
        writer.Write(trk.Number("coast_threshold_s"));
        writer.Write(trk.Number("drop_threshold_s"));
        writer.Write(trk.Number("gate_gamma"));
        writer.Write(trk.Number("default_angle_range_m"));
        writer.Write(trk.Number("accel_decay_tau_s"));
        Fields? imm = trk.OptionalMapping("imm");
        if (imm is null)
        {
            if (kind == RadarTrackerKind.ImmKalman)
            {
                throw new InvalidDataException("Missing key 'imm'.");
            }

            writer.Write(NonImmDefaultCvProcessNoiseM2ps3);
            writer.Write(NonImmDefaultCaProcessNoiseM2ps5);
            writer.Write(NonImmDefaultTransitionCvToCv);
            writer.Write(NonImmDefaultTransitionCaToCa);
            writer.Write(NonImmDefaultInitialVelSigmaMps);
            writer.Write(NonImmDefaultInitialAccelSigmaMps2);
        }
        else
        {
            writer.Write(imm.Number("cv_process_noise_m2ps3"));
            writer.Write(imm.Number("ca_process_noise_m2ps5"));
            writer.Write(imm.Number("transition_cv_to_cv"));
            writer.Write(imm.Number("transition_ca_to_ca"));
            writer.Write(imm.Number("initial_vel_sigma_mps"));
            writer.Write(imm.Number("initial_accel_sigma_mps2"));
            imm.Finish();
        }

        trk.Finish();
        return maxTracks;
    }

    private static void WriteJammerParams(BinaryWriter writer, Fields jam)
    {
        writer.Write(jam.Number("capture_time_s"));
        writer.Write(jam.Number("range_walk_off_rate_mps"));
        writer.Write(jam.Number("velocity_walk_off_rate_mps2"));
        writer.Write(jam.Number("max_range_offset_m"));
        writer.Write(jam.Number("max_velocity_offset_mps"));
        writer.Write(jam.Number("dump_duration_s"));
        jam.Finish();
    }

    private static byte ParseByte(string text, string name) =>
        byte.TryParse(text, NumberStyles.None, CultureInfo.InvariantCulture, out byte v)
            ? v : throw new InvalidDataException($"Expected unsigned byte for '{name}'.");

    private static ushort ParseUShort(string text, string name) =>
        ushort.TryParse(text, NumberStyles.None, CultureInfo.InvariantCulture, out ushort v)
            ? v : throw new InvalidDataException($"Expected unsigned 16-bit integer for '{name}'.");

    private static DircmSpec ReadDircm(Fields fields)
    {
        string kindText = fields.OptionalText("kind") ?? "arc_lamp";
        DircmKind kind = kindText switch
        {
            "arc_lamp" => DircmKind.ArcLamp,
            "laser" => DircmKind.Laser,
            _ => throw new InvalidDataException($"Unknown dircm.kind '{kindText}'; expected arc_lamp or laser."),
        };
        YamlSequenceNode? bandSequence = fields.OptionalSequence("emission_bands");
        SpectralBandMask emissionBands = bandSequence is null
            ? SpectralBandMask.Swir | SpectralBandMask.MwirCont
            : ParseSpectralBandMask(bandSequence);
        double powerW = fields.OptionalNumber("power_w") ?? 1000.0;
        double divergenceRad = fields.OptionalNumber("divergence_rad") ?? 0.002;
        double jitterSigmaRad = fields.OptionalNumber("jitter_sigma_rad") ?? 0.0004;
        double jitterCorrelationTimeS = fields.OptionalNumber("jitter_correlation_time_s") ?? 0.05;
        double maxSlewRateRadps = fields.OptionalNumber("max_slew_rate_radps") ?? 3.0;
        double azimuthMinRad = fields.OptionalNumber("azimuth_min_rad") ?? (-Math.PI / 3.0);
        double azimuthMaxRad = fields.OptionalNumber("azimuth_max_rad") ?? (Math.PI / 3.0);
        double elevationMinRad = fields.OptionalNumber("elevation_min_rad") ?? (-Math.PI / 6.0);
        double elevationMaxRad = fields.OptionalNumber("elevation_max_rad") ?? (Math.PI / 3.0);
        double modulationFrequencyHz = fields.OptionalNumber("modulation_frequency_hz") ??
            (kind == DircmKind.ArcLamp ? 275.0 : 0.0);
        double modulationPhaseOffsetRad = fields.OptionalNumber("modulation_phase_offset_rad") ?? Math.PI;
        bool hasFineTrackCamera = fields.OptionalBoolean("has_fine_track_camera") ?? false;
        double fineTrackFovRad = fields.OptionalNumber("fine_track_fov_rad") ?? 0.035;
        double fineTrackMaxRangeM = fields.OptionalNumber("fine_track_max_range_m") ?? 8000.0;
        double fineTrackMinIrradianceWm2 = fields.OptionalNumber("fine_track_min_irradiance_wm2") ?? 1e-10;
        fields.Finish();
        var spec = new DircmSpec
        {
            Kind = kind,
            EmissionBands = emissionBands,
            PowerW = powerW,
            DivergenceRad = divergenceRad,
            JitterSigmaRad = jitterSigmaRad,
            JitterCorrelationTimeS = jitterCorrelationTimeS,
            MaxSlewRateRadps = maxSlewRateRadps,
            AzimuthMinRad = azimuthMinRad,
            AzimuthMaxRad = azimuthMaxRad,
            ElevationMinRad = elevationMinRad,
            ElevationMaxRad = elevationMaxRad,
            ModulationFrequencyHz = modulationFrequencyHz,
            ModulationPhaseOffsetRad = modulationPhaseOffsetRad,
            HasFineTrackCamera = hasFineTrackCamera,
            FineTrackFovRad = fineTrackFovRad,
            FineTrackMaxRangeM = fineTrackMaxRangeM,
            FineTrackMinIrradianceWm2 = fineTrackMinIrradianceWm2,
        };
        try
        {
            spec.Validate();
        }
        catch (ArgumentException error)
        {
            throw new InvalidDataException($"Invalid dircm definition: {error.Message}", error);
        }

        return spec;
    }

    private static IrSeekerSpec ReadIrSeekerSpec(Fields fields)
    {
        string kindText = fields.Text("kind");
        IrSeekerKind kind = kindText switch
        {
            "gen1_reticle" => IrSeekerKind.Gen1Reticle,
            "gen2_rosette" => IrSeekerKind.Gen2Rosette,
            "gen3_two_color" => IrSeekerKind.Gen3TwoColor,
            "gen4_iir" => IrSeekerKind.Gen4Iir,
            _ => throw new InvalidDataException(
                $"Unknown ir_seeker.kind '{kindText}'; expected gen1_reticle, gen2_rosette, gen3_two_color, or gen4_iir."),
        };
        string preferredText = fields.OptionalText("preferred_mode") ?? "none";
        IrSeekerMode preferredMode = preferredText switch
        {
            "none" => IrSeekerMode.None,
            "reticle_am" => IrSeekerMode.ReticleAm,
            "rosette_fm" => IrSeekerMode.RosetteFm,
            "two_color_ratio" => IrSeekerMode.TwoColorRatio,
            "two_color_near_uv" => IrSeekerMode.TwoColorNearUv,
            "rosette_fallback" => IrSeekerMode.RosetteFallback,
            "imaging_fpa" => IrSeekerMode.ImagingFpa,
            _ => throw new InvalidDataException(
                $"Unknown ir_seeker.preferred_mode '{preferredText}'."),
        };
        if (fields.OptionalBoolean("midcourse_datalink") is true)
        {
            throw new InvalidDataException(
                "ir_seeker.midcourse_datalink is not supported: IR seekers are fire-and-forget and accept an external cue only (no LOAL/midcourse datalink fusion).");
        }

        IrSeekerSpec d = IrSeekerSpec.Default(kind, preferredMode);
        double? legacyFovRad = fields.OptionalNumber("field_of_view_rad");
        double? scanFovRad = fields.OptionalNumber("scan_fov_rad");
        if (legacyFovRad is not null && scanFovRad is not null)
        {
            throw new InvalidDataException("Specify only one of ir_seeker.field_of_view_rad (legacy alias) and ir_seeker.scan_fov_rad.");
        }

        double? authoredScanFovRad = scanFovRad ?? legacyFovRad;
        double? ifovRad = fields.OptionalNumber("ifov_rad");
        double? trackSnrRad = fields.OptionalNumber("track_snr_threshold");
        double? trackDropSnrRad = fields.OptionalNumber("track_drop_snr_threshold");
        if (trackSnrRad is not null && trackDropSnrRad is not null)
        {
            throw new InvalidDataException("Specify only one of ir_seeker.track_snr_threshold (legacy name) and ir_seeker.track_drop_snr_threshold.");
        }

        string? presetText = fields.OptionalText("capability_preset");
        YamlSequenceNode? capabilitiesNode = fields.OptionalSequence("iir_capabilities");
        if (presetText is not null && capabilitiesNode is not null)
        {
            throw new InvalidDataException("Specify only one of ir_seeker.capability_preset and ir_seeker.iir_capabilities.");
        }

        IirCapabilityFlags capabilities = d.IirCapabilityFlags;
        if (presetText is not null)
        {
            capabilities = presetText switch
            {
                "early_contrast_agm65d" or "early_contrast" => IirCapabilityPresets.EarlyContrastAgm65D,
                "modern_wvr_iir" or "modern_wvr" => IirCapabilityPresets.ModernWvrIir,
                "advanced_multi_blob_dual_band" or "advanced_multi_blob" => IirCapabilityPresets.AdvancedMultiBlobDualBand,
                _ => throw new InvalidDataException(
                    $"Unknown ir_seeker.capability_preset '{presetText}'; expected early_contrast_agm65d, modern_wvr_iir, or advanced_multi_blob_dual_band."),
            };
        }
        else if (capabilitiesNode is not null)
        {
            capabilities = ParseIirCapabilityFlags(capabilitiesNode);
        }

        double resolvedFovRad = authoredScanFovRad ?? d.FieldOfViewRad;
        double resolvedIfovRad = ifovRad ?? (kind == IrSeekerKind.Gen4Iir
            ? 2.0 * resolvedFovRad / 64.0
            : ((authoredScanFovRad is double authoredScan && authoredScan < d.IfovRad) ? authoredScan : d.IfovRad));

        IrSeekerSpec spec = d with
        {
            NoiseEquivalentIrradianceWm2 = fields.OptionalNumber("noise_equivalent_irradiance_wm2") ?? d.NoiseEquivalentIrradianceWm2,
            UncooledNoiseEquivalentIrradianceWm2 = fields.OptionalNumber("uncooled_noise_equivalent_irradiance_wm2") ?? d.UncooledNoiseEquivalentIrradianceWm2,
            CoolantDurationS = fields.OptionalNumber("coolant_duration_s") ?? d.CoolantDurationS,
            SwirBlipNoiseCoefficientWm2 = fields.OptionalNumber("swir_blip_noise_coefficient_wm2") ?? d.SwirBlipNoiseCoefficientWm2,
            MwirBlipNoiseCoefficientWm2 = fields.OptionalNumber("mwir_blip_noise_coefficient_wm2") ?? d.MwirBlipNoiseCoefficientWm2,
            NearUvBlipNoiseCoefficientWm2 = fields.OptionalNumber("near_uv_blip_noise_coefficient_wm2") ?? d.NearUvBlipNoiseCoefficientWm2,
            NearUvNoiseEquivalentIrradianceWm2 = fields.OptionalNumber("near_uv_noise_equivalent_irradiance_wm2") ?? d.NearUvNoiseEquivalentIrradianceWm2,
            FieldOfViewRad = resolvedFovRad,
            IfovRad = resolvedIfovRad,
            GimbalLimitRad = fields.OptionalNumber("gimbal_limit_rad") ?? d.GimbalLimitRad,
            MaxSlewRateRadps = fields.OptionalNumber("max_slew_rate_radps") ?? d.MaxSlewRateRadps,
            ReticleGainRadpsPerUnit = fields.OptionalNumber("reticle_gain_radps_per_unit") ?? d.ReticleGainRadpsPerUnit,
            AcquisitionSnrThreshold = fields.OptionalNumber("acquisition_snr_threshold") ?? d.AcquisitionSnrThreshold,
            TrackSnrThreshold = trackSnrRad ?? trackDropSnrRad ?? d.TrackSnrThreshold,
            MaxLosRateRadps = fields.OptionalNumber("max_los_rate_radps") ?? d.MaxLosRateRadps,
            ReticleSpinHz = fields.OptionalNumber("reticle_spin_hz") ?? d.ReticleSpinHz,
            DeadZoneRadius = fields.OptionalNumber("dead_zone_radius") ?? d.DeadZoneRadius,
            LinearZoneRadius = fields.OptionalNumber("linear_zone_radius") ?? d.LinearZoneRadius,
            IrccmBrightnessJumpEta = fields.OptionalNumber("irccm_brightness_jump_eta") ?? d.IrccmBrightnessJumpEta,
            IrccmBrightnessBaselineTauS = fields.OptionalNumber("irccm_brightness_baseline_tau_s") ?? d.IrccmBrightnessBaselineTauS,
            IrccmCentroidStepRad = fields.OptionalNumber("irccm_centroid_step_rad") ?? d.IrccmCentroidStepRad,
            IrccmCoastMinS = fields.OptionalNumber("irccm_coast_min_s") ?? d.IrccmCoastMinS,
            IrccmCoastMaxS = fields.OptionalNumber("irccm_coast_max_s") ?? d.IrccmCoastMaxS,
            IrccmCoastDurationS = fields.OptionalNumber("irccm_coast_duration_s") ?? d.IrccmCoastDurationS,
            IrccmNarrowGateRad = fields.OptionalNumber("irccm_narrow_gate_rad") ?? d.IrccmNarrowGateRad,
            IrccmCoastRateDecayPerS = fields.OptionalNumber("irccm_coast_rate_decay_per_s") ?? d.IrccmCoastRateDecayPerS,
            IrccmLampFrequencyToleranceHz = fields.OptionalNumber("irccm_lamp_frequency_tolerance_hz") ?? d.IrccmLampFrequencyToleranceHz,
            TwoColorRatioThreshold = fields.OptionalNumber("two_color_ratio_threshold") ?? d.TwoColorRatioThreshold,
            TwoColorNoiseFloorWm2 = fields.OptionalNumber("two_color_noise_floor_wm2") ?? d.TwoColorNoiseFloorWm2,
            NearUvNegativeThresholdWm2 = fields.OptionalNumber("near_uv_negative_threshold_wm2") ?? d.NearUvNegativeThresholdWm2,
            NearUvDaylightThresholdWm2 = fields.OptionalNumber("near_uv_daylight_threshold_wm2") ?? d.NearUvDaylightThresholdWm2,
            SunExclusionHalfAngleRad = fields.OptionalNumber("sun_exclusion_half_angle_rad") ?? d.SunExclusionHalfAngleRad,
            SunDazzleThresholdWm2 = fields.OptionalNumber("sun_dazzle_threshold_wm2") ?? d.SunDazzleThresholdWm2,
            LaserDazzleThresholdWm2 = fields.OptionalNumber("laser_dazzle_threshold_wm2") ?? d.LaserDazzleThresholdWm2,
            IirCapabilityFlags = capabilities,
            FpaUpdateHz = fields.OptionalNumber("fpa_update_hz") ?? d.FpaUpdateHz,
            SaturationIrradianceWm2 = fields.OptionalNumber("saturation_irradiance_wm2") ?? d.SaturationIrradianceWm2,
            NccBreakThreshold = fields.OptionalNumber("ncc_break_threshold") ?? d.NccBreakThreshold,
            NccAdaptAlpha = fields.OptionalNumber("ncc_adapt_alpha") ?? d.NccAdaptAlpha,
            VeilingGlareRadiusPx = fields.OptionalNumber("veiling_glare_radius_px") ?? d.VeilingGlareRadiusPx,
            VeilingGlareExponent = fields.OptionalNumber("veiling_glare_exponent") ?? d.VeilingGlareExponent,
            AgcHeadroomRatio = fields.OptionalNumber("agc_headroom_ratio") ?? d.AgcHeadroomRatio,
        };
        fields.Finish();
        try
        {
            spec.Validate();
        }
        catch (ArgumentException error)
        {
            throw new InvalidDataException($"Invalid ir_seeker definition: {error.Message}", error);
        }

        return spec;
    }

    private static IirCapabilityFlags ParseIirCapabilityFlags(YamlSequenceNode sequence)
    {
        IirCapabilityFlags flags = IirCapabilityFlags.None;
        bool sawNone = false;
        foreach (YamlNode node in sequence.Children)
        {
            if (node is not YamlScalarNode scalar || scalar.Value is null)
            {
                throw new InvalidDataException("ir_seeker.iir_capabilities entries must be scalar names.");
            }

            string token = scalar.Value.Trim();
            if (token == "none")
            {
                sawNone = true;
                continue;
            }

            flags |= token switch
            {
                "local_background_filter" => IirCapabilityFlags.LocalBackgroundFilter,
                "agc_integration_control" => IirCapabilityFlags.AgcIntegrationControl,
                "silhouette_ncc" => IirCapabilityFlags.SilhouetteNcc,
                "multi_blob_persistence" => IirCapabilityFlags.MultiBlobPersistence,
                "optical_expansion_tgo" => IirCapabilityFlags.OpticalExpansionTgo,
                "ins_terminal_coast" => IirCapabilityFlags.InsTerminalCoast,
                "dual_band_spectral_gate" => IirCapabilityFlags.DualBandSpectralGate,
                _ => throw new InvalidDataException($"Unknown ir_seeker.iir_capabilities entry '{token}'."),
            };
        }

        if (sawNone && flags != IirCapabilityFlags.None)
        {
            throw new InvalidDataException("ir_seeker.iir_capabilities cannot combine 'none' with enabled capability flags.");
        }

        return flags;
    }

    private static void WriteDircm(BinaryWriter encoding, DircmSpec spec, bool writeFineTrack)
    {
        encoding.Write((byte)spec.Kind);
        encoding.Write((ushort)spec.EmissionBands);
        encoding.Write((byte)0);
        encoding.Write(spec.PowerW);
        encoding.Write(spec.DivergenceRad);
        encoding.Write(spec.JitterSigmaRad);
        encoding.Write(spec.JitterCorrelationTimeS);
        encoding.Write(spec.MaxSlewRateRadps);
        encoding.Write(spec.AzimuthMinRad);
        encoding.Write(spec.AzimuthMaxRad);
        encoding.Write(spec.ElevationMinRad);
        encoding.Write(spec.ElevationMaxRad);
        encoding.Write(spec.ModulationFrequencyHz);
        encoding.Write(spec.ModulationPhaseOffsetRad);
        if (writeFineTrack)
        {
            encoding.Write((byte)(spec.HasFineTrackCamera ? 1 : 0));
            encoding.Write(spec.FineTrackFovRad);
            encoding.Write(spec.FineTrackMaxRangeM);
            encoding.Write(spec.FineTrackMinIrradianceWm2);
        }
    }

    private static SpectralBand ParseSingleSpectralBand(string text) => text switch
    {
        "uvc" => SpectralBand.Uvc,
        "near_uv" => SpectralBand.NearUv,
        "swir" => SpectralBand.Swir,
        "mwir_cont" => SpectralBand.MwirCont,
        "mwir_plume" => SpectralBand.MwirPlume,
        "lwir" => SpectralBand.Lwir,
        "laser_1064" => SpectralBand.Laser1064,
        "laser_1540" => SpectralBand.Laser1540,
        "laser_10600" => SpectralBand.Laser10600,
        _ => throw new InvalidDataException($"Unknown spectral band name '{text}'."),
    };

    private static IrstSpec ReadIrst(Fields fields)
    {
        YamlSequenceNode? bandSequence = fields.OptionalSequence("spectral_bands");
        SpectralBandMask mask = bandSequence is null
            ? SpectralBandMask.MwirCont | SpectralBandMask.MwirPlume | SpectralBandMask.Lwir
            : ParseSpectralBandMask(bandSequence);
        string? lrfBandText = fields.OptionalText("lrf_band");
        var spec = new IrstSpec
        {
            SpectralBandMask = mask,
            AzimuthMinRad = fields.OptionalNumber("azimuth_min_rad") ?? (-Math.PI / 3.0),
            AzimuthMaxRad = fields.OptionalNumber("azimuth_max_rad") ?? (Math.PI / 3.0),
            ElevationMinRad = fields.OptionalNumber("elevation_min_rad") ?? (-Math.PI / 12.0),
            ElevationMaxRad = fields.OptionalNumber("elevation_max_rad") ?? (Math.PI / 3.0),
            SolarExclusionHalfAngleRad = fields.OptionalNumber("solar_exclusion_half_angle_rad") ?? (4.0 * Math.PI / 180.0),
            SolarExclusionMinTransmittance = fields.OptionalNumber("solar_exclusion_min_transmittance") ?? 0.01,
            SearchFramePeriodS = fields.OptionalNumber("search_frame_period_s") ?? 2.0,
            SttRateHz = fields.OptionalNumber("stt_rate_hz") ?? 20.0,
            SttCueGateHalfAngleRad = fields.OptionalNumber("stt_cue_gate_half_angle_rad") ?? 0.06,
            SensitivityThresholdWm2 = fields.OptionalNumber("sensitivity_threshold_wm2") ?? 8.2e-8,
            LookDownClutterFactor = fields.OptionalNumber("look_down_clutter_factor") ?? 0.45,
            SearchAngleNoiseRad = fields.OptionalNumber("search_angle_noise_rad") ?? 0.0005,
            SttAngleNoiseRad = fields.OptionalNumber("stt_angle_noise_rad") ?? 0.0002,
            HasLrf = fields.OptionalBoolean("has_lrf") ?? false,
            LrfBand = lrfBandText is null ? SpectralBand.Laser1540 : ParseSingleSpectralBand(lrfBandText),
            LrfPeakPowerW = fields.OptionalNumber("lrf_peak_power_w") ?? 100000.0,
            LrfDivergenceRad = fields.OptionalNumber("lrf_divergence_rad") ?? 0.001,
            LrfPointingJitterRad = fields.OptionalNumber("lrf_pointing_jitter_rad") ?? 0.0002,
            LrfCooldownS = fields.OptionalNumber("lrf_cooldown_s") ?? 0.5,
            LrfMaxRangeM = fields.OptionalNumber("lrf_max_range_m") ?? 20000.0,
            LrfMinReturnIrradianceWm2 = fields.OptionalNumber("lrf_min_return_irradiance_wm2") ?? 1e-9,
            LrfSurfaceAlbedo = fields.OptionalNumber("lrf_surface_albedo") ?? 0.25,
        };
        fields.Finish();
        try
        {
            spec.Validate();
        }
        catch (ArgumentException error)
        {
            throw new InvalidDataException("Invalid IRST definition values.", error);
        }

        return spec;
    }

    private static MawsSpec ReadMaws(Fields fields)
    {
        string kindText = fields.OptionalText("kind") ?? "uvc_solar_blind";
        MawsKind kind = kindText switch
        {
            "uvc_solar_blind" => MawsKind.UvcSolarBlind,
            "ir_staring" => MawsKind.IrStaring,
            _ => throw new InvalidDataException($"Unknown maws.kind '{kindText}'; expected uvc_solar_blind or ir_staring."),
        };
        var spec = new MawsSpec
        {
            Kind = kind,
            MaxThreatSlots = fields.OptionalInt32("max_threat_slots", 6),
            ElevationMinRad = fields.OptionalNumber("elevation_min_rad") ?? (-Math.PI / 4.0),
            ElevationMaxRad = fields.OptionalNumber("elevation_max_rad") ?? (Math.PI / 4.0),
            AzimuthMinRad = fields.OptionalNumber("azimuth_min_rad") ?? -Math.PI,
            AzimuthMaxRad = fields.OptionalNumber("azimuth_max_rad") ?? Math.PI,
            DetectionThresholdWm2 = fields.OptionalNumber("detection_threshold_wm2") ?? 0.0,
            LookDownClutterFactor = fields.OptionalNumber("look_down_clutter_factor") ?? 0.45,
            CbiiMaxLosRateRadps = fields.OptionalNumber("cbii_max_los_rate_radps") ?? 0.015,
            CbiiMinGrowthRatePerS = fields.OptionalNumber("cbii_min_growth_rate_per_s") ?? 0.05,
            ConfirmHitsK = fields.OptionalInt32("confirm_hits_k", 3),
            ConfirmWindowN = fields.OptionalInt32("confirm_window_n", 5),
            FramePeriodS = fields.OptionalNumber("frame_period_s") ?? 0.4,
            DropTimeoutS = fields.OptionalNumber("drop_timeout_s") ?? 0.65,
            AssociationGateRad = fields.OptionalNumber("association_gate_rad") ?? 0.08,
            SolarExclusionHalfAngleRad = fields.OptionalNumber("solar_exclusion_half_angle_rad") ?? (3.0 * Math.PI / 180.0),
        };
        fields.Finish();
        try
        {
            spec.Validate();
        }
        catch (ArgumentException error)
        {
            throw new InvalidDataException("Invalid MAWS definition values.", error);
        }

        return spec;
    }

    private static LwrSpec ReadLwr(Fields fields)
    {
        YamlSequenceNode? bandSequence = fields.OptionalSequence("spectral_bands");
        SpectralBandMask mask = bandSequence is null
            ? SpectralBandMask.Laser1064 | SpectralBandMask.Laser1540
            : ParseSpectralBandMask(bandSequence);
        var spec = new LwrSpec
        {
            SpectralBandMask = mask,
            QuadrantCount = fields.OptionalInt32("quadrant_count", 4),
            ElevationHalfAngleRad = fields.OptionalNumber("elevation_half_angle_rad") ?? (Math.PI / 3.0),
            SensitivityThresholdWm2 = fields.OptionalNumber("sensitivity_threshold_wm2") ?? 1e-6,
            MainlobeAngleMultiplier = fields.OptionalNumber("mainlobe_angle_multiplier") ?? 1.5,
            AerosolScatterGain = fields.OptionalNumber("aerosol_scatter_gain") ?? 0.05,
        };
        fields.Finish();
        try
        {
            spec.Validate();
        }
        catch (ArgumentException error)
        {
            throw new InvalidDataException("Invalid LWR definition values.", error);
        }

        return spec;
    }

    private static SpectralBandMask ParseSpectralBandMask(YamlSequenceNode seq)
    {
        SpectralBandMask mask = SpectralBandMask.None;
        foreach (YamlNode node in seq.Children)
        {
            if (node is not YamlScalarNode { Value: string text })
            {
                throw new InvalidDataException("Each spectral band entry must be a scalar name.");
            }

            mask |= text switch
            {
                "uvc" => SpectralBandMask.Uvc,
                "near_uv" => SpectralBandMask.NearUv,
                "swir" => SpectralBandMask.Swir,
                "mwir_cont" => SpectralBandMask.MwirCont,
                "mwir_plume" => SpectralBandMask.MwirPlume,
                "lwir" => SpectralBandMask.Lwir,
                "laser_1064" => SpectralBandMask.Laser1064,
                "laser_1540" => SpectralBandMask.Laser1540,
                "laser_10600" => SpectralBandMask.Laser10600,
                "all_radiometric" => SpectralBandMask.AllRadiometric,
                _ => throw new InvalidDataException($"Unknown spectral band name '{text}'."),
            };
        }

        return mask;
    }

    private static SensorMountKind ParseSensorMountKind(string text) => text switch
    {
        "radar" => SensorMountKind.Radar,
        "rwr" => SensorMountKind.Rwr,
        "ew_pod" => SensorMountKind.EwPod,
        "irst" => SensorMountKind.Irst,
        "maws" => SensorMountKind.Maws,
        "lwr" => SensorMountKind.Lwr,
        "dircm" => SensorMountKind.Dircm,
        _ => throw new InvalidDataException($"Unknown sensor mount kind '{text}'."),
    };

    private static NavSensorMask ParseNavSensorMask(YamlSequenceNode seq)
    {
        NavSensorMask flags = NavSensorMask.None;
        bool sawNone = false;
        foreach (YamlNode node in seq.Children)
        {
            if (node is not YamlScalarNode { Value: string text })
            {
                throw new InvalidDataException("Each guidance.nav_sensors entry must be a scalar flag name.");
            }

            NavSensorMask bit = text switch
            {
                "none" => NavSensorMask.None,
                "roll_rate_damper" => NavSensorMask.RollRateDamper,
                "rate_gyro_3axis" => NavSensorMask.RateGyro3Axis,
                "vertical_reference" => NavSensorMask.VerticalReference,
                "imu_ins" => NavSensorMask.ImuIns,
                "gnss" => NavSensorMask.Gnss,
                "baro_altimeter" => NavSensorMask.BaroAltimeter,
                "radar_altimeter" => NavSensorMask.RadarAltimeter,
                _ => throw new InvalidDataException($"Unknown guidance.nav_sensors flag '{text}'."),
            };
            if (bit == NavSensorMask.None)
            {
                sawNone = true;
            }

            flags |= bit;
        }

        if (sawNone && flags != NavSensorMask.None)
        {
            throw new InvalidDataException("guidance.nav_sensors cannot combine 'none' with other flags.");
        }

        return flags;
    }

    private static RfReceiverRole ParseReceiverRole(string text) => text switch
    {
        "two_way_radar" => RfReceiverRole.TwoWayRadar,
        "one_way_intercept" => RfReceiverRole.OneWayIntercept,
        _ => throw new InvalidDataException($"Unknown RF receiver role '{text}'."),
    };

    private static RfCoherenceMode ParseCoherence(string text) => text switch
    {
        "non_coherent" => RfCoherenceMode.NonCoherent,
        "coherent_pulse_doppler" => RfCoherenceMode.CoherentPulseDoppler,
        _ => throw new InvalidDataException($"Unknown RF coherence mode '{text}'."),
    };

    private static RfAngleTrackerKind ParseAngleTracker(string text) => text switch
    {
        "conical_scan" => RfAngleTrackerKind.ConicalScan,
        "monopulse" => RfAngleTrackerKind.Monopulse,
        _ => throw new InvalidDataException($"Unknown RF angle tracker '{text}'."),
    };

    private static RfSteeringKind ParseSteering(string text) => text switch
    {
        "msa" => RfSteeringKind.Msa,
        "esa" => RfSteeringKind.Esa,
        _ => throw new InvalidDataException($"Unknown RF steering kind '{text}'."),
    };

    private static RfPolarization ParsePolarization(string text) => text switch
    {
        "vertical" => RfPolarization.Vertical,
        "horizontal" => RfPolarization.Horizontal,
        "circular" => RfPolarization.Circular,
        _ => throw new InvalidDataException($"Unknown RF polarization '{text}'."),
    };

    private static RfWaveformKind ParseWaveformKind(string text) => text switch
    {
        "non_coherent_pulse" => RfWaveformKind.NonCoherentPulse,
        "continuous_wave" => RfWaveformKind.ContinuousWave,
        "pulse_doppler_lprf" => RfWaveformKind.PulseDopplerLprf,
        "pulse_doppler_mprf" => RfWaveformKind.PulseDopplerMprf,
        "pulse_doppler_hprf" => RfWaveformKind.PulseDopplerHprf,
        "lpi_agile" => RfWaveformKind.LpiAgile,
        "noise_jammer" => RfWaveformKind.NoiseJammer,
        "drfm_repeater" => RfWaveformKind.DrfmRepeater,
        _ => throw new InvalidDataException($"Unknown RF waveform kind '{text}'."),
    };

    private static RfPrfRegime ParsePrfRegime(string text) => text switch
    {
        "lprf" => RfPrfRegime.Lprf,
        "mprf" => RfPrfRegime.Mprf,
        "hprf" => RfPrfRegime.Hprf,
        "cw" => RfPrfRegime.Cw,
        _ => throw new InvalidDataException($"Unknown RF PRF regime '{text}'."),
    };

    private static RfBand ParseRfBandSingle(string text) => text switch
    {
        "vhf" => RfBand.Vhf,
        "uhf" => RfBand.Uhf,
        "l" => RfBand.L,
        "s" => RfBand.S,
        "c" => RfBand.C,
        "x" => RfBand.X,
        "ku" => RfBand.Ku,
        "k" => RfBand.K,
        "ka" => RfBand.Ka,
        "w" => RfBand.W,
        "all" => RfBand.Vhf | RfBand.Uhf | RfBand.L | RfBand.S | RfBand.C | RfBand.X | RfBand.Ku | RfBand.K | RfBand.Ka | RfBand.W,
        _ => throw new InvalidDataException($"Unknown RF band '{text}'."),
    };

    private static RfBand ParseRfBandField(Fields fields, string name)
    {
        if (fields.IsSequence(name))
        {
            YamlSequenceNode seq = fields.OptionalSequence(name)!;
            RfBand combined = RfBand.None;
            foreach (YamlNode node in seq.Children)
            {
                if (node is not YamlScalarNode scalar || scalar.Value is null)
                {
                    throw new InvalidDataException($"Expected band scalar in '{name}'.");
                }

                combined |= ParseRfBandSingle(scalar.Value);
            }

            return combined;
        }

        return ParseRfBandSingle(fields.Text(name));
    }

    private static RfEccmCapabilities ParseEccmFlags(YamlSequenceNode? seq)
    {
        if (seq is null)
        {
            return RfEccmCapabilities.None;
        }

        RfEccmCapabilities flags = RfEccmCapabilities.None;
        foreach (YamlNode node in seq.Children)
        {
            if (node is not YamlScalarNode scalar || scalar.Value is null)
            {
                throw new InvalidDataException("Expected ECCM flag scalar.");
            }

            flags |= scalar.Value switch
            {
                "slb" or "sidelobe_blanking" => RfEccmCapabilities.SidelobeBlanking,
                "slc" or "sidelobe_cancellation" => RfEccmCapabilities.SidelobeCancellation,
                "leading_edge" or "rgpo_leading_edge" => RfEccmCapabilities.LeadingEdge,
                "range_doppler_consistency" or "vgpo_consistency" => RfEccmCapabilities.RangeDopplerConsistency,
                "phase_anomaly" => RfEccmCapabilities.PhaseAnomaly,
                "frequency_agility" or "freq_agility" => RfEccmCapabilities.FrequencyAgility,
                "lpi_waveform" => RfEccmCapabilities.LpiWaveform,
                "pri_jitter" => RfEccmCapabilities.PriJitter,
                "hoj" or "home_on_jam" => RfEccmCapabilities.HomeOnJam,
                "nctr_hrr" or "nctr_high_range_resolution" => RfEccmCapabilities.NctrHighRangeResolution,
                "nctr_jem" or "nctr_jet_engine_modulation" => RfEccmCapabilities.NctrJetEngineModulation,
                _ => throw new InvalidDataException($"Unknown ECCM flag '{scalar.Value}'."),
            };
        }

        return flags;
    }

    private static void WriteFrontEndBody(BinaryWriter encoding, in FrontEndConfig fe)
    {
        encoding.Write(fe.FalseAlarmProbabilityPfa);
        encoding.Write(fe.MlcNotchHalfWidthMps);
        encoding.Write(fe.BlindSpeedHalfWidthMps);
        encoding.Write(fe.MonopulseSlopeKm);
        encoding.Write(fe.GlintFactor);
        encoding.Write(fe.LookDownClutterSigma0Lin);
        encoding.Write(fe.ChaffInCellRcsM2);
        encoding.Write(fe.OriginAltitudeM);
        encoding.Write(fe.CfarReferenceCellsHalfN);
        encoding.Write(fe.NonCoherentIntegrationsN);
        encoding.Write((byte)(fe.BypassCoherentFilter ? 1 : 0));
        encoding.Write((byte)(fe.BypassCfarThreshold ? 1 : 0));
    }

    private static void WriteCcmBody(BinaryWriter encoding, in CcmConfig ccm)
    {
        encoding.Write(ccm.SlbGuardRatioLin);
        encoding.Write(ccm.SlcNullDepthLin);
        encoding.Write(ccm.LeadingEdgeRangeGateM);
        encoding.Write(ccm.RangeRateConsistencyTolMps);
        encoding.Write(ccm.ConicalScanAmSensitivityRad);
        encoding.Write(ccm.CrossEyeAngleScaleRad);
        encoding.Write(ccm.CrossEyePhaseAnomalyTolRad);
        encoding.Write((byte)(ccm.BypassCcmGates ? 1 : 0));
    }

    private static FrontEndConfig? ReadOptionalFrontEnd(Fields fields, string mappingName)
    {
        Fields? feFields = fields.OptionalMapping(mappingName);
        if (feFields is null)
        {
            return null;
        }

        FrontEndConfig feDefaults = FrontEndConfig.LegacyRadarDefault;
        var fe = new FrontEndConfig
        {
            FalseAlarmProbabilityPfa = feFields.OptionalNumber("false_alarm_probability_pfa") ?? feDefaults.FalseAlarmProbabilityPfa,
            CfarReferenceCellsHalfN = OptionalInteger(feFields, "cfar_reference_cells_half_n", feDefaults.CfarReferenceCellsHalfN),
            NonCoherentIntegrationsN = OptionalInteger(feFields, "non_coherent_integrations_n", feDefaults.NonCoherentIntegrationsN),
            MlcNotchHalfWidthMps = feFields.OptionalNumber("mlc_notch_half_width_mps") ?? feDefaults.MlcNotchHalfWidthMps,
            BlindSpeedHalfWidthMps = feFields.OptionalNumber("blind_speed_half_width_mps") ?? feDefaults.BlindSpeedHalfWidthMps,
            MonopulseSlopeKm = feFields.OptionalNumber("monopulse_slope_km") ?? feDefaults.MonopulseSlopeKm,
            GlintFactor = feFields.OptionalNumber("glint_factor") ?? feDefaults.GlintFactor,
            LookDownClutterSigma0Lin = feFields.OptionalNumber("look_down_clutter_sigma0_lin") ?? feDefaults.LookDownClutterSigma0Lin,
            ChaffInCellRcsM2 = feFields.OptionalNumber("chaff_in_cell_rcs_m2") ?? feDefaults.ChaffInCellRcsM2,
            OriginAltitudeM = feFields.OptionalNumber("origin_altitude_m") ?? feDefaults.OriginAltitudeM,
            BypassCoherentFilter = feFields.OptionalBoolean("bypass_coherent_filter") ?? feDefaults.BypassCoherentFilter,
            BypassCfarThreshold = feFields.OptionalBoolean("bypass_cfar_threshold") ?? feDefaults.BypassCfarThreshold,
        };
        feFields.Finish();
        try
        {
            FrontEndConfig.ValidateConfig(in fe);
        }
        catch (ArgumentException error)
        {
            throw new InvalidDataException(error.Message, error);
        }

        return fe;
    }

    private static void ReadOptionalRadarStageConfigs(Fields fields, out FrontEndConfig? frontEnd, out CcmConfig? ccm)
    {
        frontEnd = ReadOptionalFrontEnd(fields, "front_end");
        ccm = ReadOptionalRadarCcm(fields);
    }

    private static CcmConfig? ReadOptionalRadarCcm(Fields fields)
    {
        CcmConfig ccDefaults = CcmConfig.LegacyRadarDefault;
        Fields? ccmFields = fields.OptionalMapping("ccm");
        if (ccmFields is null)
        {
            return null;
        }

        var cc = new CcmConfig
        {
            SlbGuardRatioLin = ccmFields.OptionalNumber("slb_guard_ratio_lin") ?? ccDefaults.SlbGuardRatioLin,
            SlcNullDepthLin = ccmFields.OptionalNumber("slc_null_depth_lin") ?? ccDefaults.SlcNullDepthLin,
            LeadingEdgeRangeGateM = ccmFields.OptionalNumber("leading_edge_range_gate_m") ?? ccDefaults.LeadingEdgeRangeGateM,
            RangeRateConsistencyTolMps = ccmFields.OptionalNumber("range_rate_consistency_tol_mps") ?? ccDefaults.RangeRateConsistencyTolMps,
            ConicalScanAmSensitivityRad = ccmFields.OptionalNumber("conical_scan_am_sensitivity_rad") ?? ccDefaults.ConicalScanAmSensitivityRad,
            CrossEyeAngleScaleRad = ccmFields.OptionalNumber("cross_eye_angle_scale_rad") ?? ccDefaults.CrossEyeAngleScaleRad,
            CrossEyePhaseAnomalyTolRad = ccmFields.OptionalNumber("cross_eye_phase_anomaly_tol_rad") ?? ccDefaults.CrossEyePhaseAnomalyTolRad,
            BypassCcmGates = ccmFields.OptionalBoolean("bypass_ccm_gates") ?? ccDefaults.BypassCcmGates,
        };
        ccmFields.Finish();
        try
        {
            CounterCountermeasureGate.ValidateConfig(in cc);
        }
        catch (ArgumentException error)
        {
            throw new InvalidDataException(error.Message, error);
        }

        return cc;
    }

    private static int OptionalInteger(Fields fields, string name, int fallback)
    {
        double? value = fields.OptionalNumber(name);
        if (value is null)
        {
            return fallback;
        }

        double number = value.Value;
        if (number != Math.Truncate(number) || number < int.MinValue || number > int.MaxValue)
        {
            throw new InvalidDataException($"Expected integer value for '{name}'.");
        }

        return (int)number;
    }

    private sealed class ComponentDocument
    {
        public ComponentDocument(string componentType, YamlMappingNode spec)
        {
            ComponentType = componentType;
            Spec = spec;
        }

        public string ComponentType { get; }

        public YamlMappingNode Spec { get; }
    }

    private sealed class ComponentResolutionContext
    {
        private readonly Func<string, string>? resolver;
        private readonly Dictionary<string, ComponentDocument> cache = new(ComponentPathComparer);
        private readonly List<string> active = [];

        public ComponentResolutionContext(Func<string, string>? resolver)
        {
            this.resolver = resolver;
        }

        public void ValidateStandaloneComponent(YamlMappingNode rootNode, string normalizedPath)
        {
            ComponentDocument document = ReadComponentDocument(rootNode);
            active.Add(normalizedPath);
            try
            {
                _ = TransformOwnerMapping(document.Spec, document.ComponentType);
            }
            finally
            {
                active.RemoveAt(active.Count - 1);
            }
        }

        public YamlMappingNode TransformOwnerMapping(YamlMappingNode ownerMapping, string ownerKind)
        {
            var result = new YamlMappingNode();
            foreach (var entry in GetMappingEntries(ownerMapping))
            {
                string key = entry.Key;
                YamlNode value = entry.Value;
                if (key == "ref")
                {
                    throw new InvalidDataException("'ref' is only permitted inside an allowed component field.");
                }

                YamlNode resolved = ownerKind == "radar" && key == "mode_profiles" && value is YamlSequenceNode profileSequence
                    ? TransformRadarModeProfiles(profileSequence)
                    : TransformOwnerField(ownerKind, key, value);
                result.Add(new YamlScalarNode(key), resolved);
            }

            return result;
        }

        private YamlNode TransformOwnerField(string ownerKind, string key, YamlNode value)
        {
            string? expectedType = ExpectedComponentType(ownerKind, key);
            if (expectedType is not null)
            {
                if (value is YamlMappingNode fieldMapping && HasMappingKey(fieldMapping, "ref"))
                {
                    return ResolveReference(ownerKind, key, fieldMapping);
                }

                if (expectedType == "ordnance_seeker" && value is YamlMappingNode inlineSeeker)
                {
                    return TransformOwnerMapping(inlineSeeker, "ordnance_seeker");
                }
            }

            return ClonePlainField(value);
        }

        private YamlSequenceNode TransformRadarModeProfiles(YamlSequenceNode profiles)
        {
            var result = new YamlSequenceNode();
            foreach (YamlNode profileNode in profiles.Children)
            {
                if (profileNode is not YamlMappingNode profileMapping)
                {
                    result.Add(ClonePlainField(profileNode));
                    continue;
                }

                var transformedProfile = new YamlMappingNode();
                foreach (var entry in GetMappingEntries(profileMapping))
                {
                    string key = entry.Key;
                    if (key == "ref")
                    {
                        throw new InvalidDataException("'ref' is only permitted inside an allowed component field.");
                    }

                    // Only waveform/receiver/front_end/ccm accept modular components inside a profile;
                    // every other key (radar_mode and any unknown key) is copied verbatim so the
                    // strict field consumer in ConfigBaker can reject it.
                    YamlNode resolved = key is "waveform" or "receiver" or "front_end" or "ccm"
                        ? TransformOwnerField("radar", key, entry.Value)
                        : ClonePlainField(entry.Value);
                    transformedProfile.Add(new YamlScalarNode(key), resolved);
                }

                result.Add(transformedProfile);
            }

            return result;
        }

        private YamlNode ClonePlainField(YamlNode value)
        {
            ThrowOnActiveReferenceCycle(value);
            RejectNestedReferences(value);
            return CloneNode(value);
        }

        private void ThrowOnActiveReferenceCycle(YamlNode node)
        {
            switch (node)
            {
                case YamlMappingNode mapping:
                    foreach (var pair in mapping.Children)
                    {
                        if (pair.Key is YamlScalarNode { Value: string key })
                        {
                            if (key == "ref" && pair.Value is YamlScalarNode { Value: string raw } &&
                                IsValidatedComponentPath(raw, out string normalized) &&
                                active.Any(path => ComponentPathComparer.Equals(path, normalized)))
                            {
                                throw new InvalidDataException($"Circular component reference '{normalized}'.");
                            }

                            ThrowOnActiveReferenceCycle(pair.Value);
                        }
                    }

                    break;
                case YamlSequenceNode sequence:
                    foreach (YamlNode child in sequence.Children)
                    {
                        ThrowOnActiveReferenceCycle(child);
                    }

                    break;
            }
        }

        private static bool IsValidatedComponentPath(string raw, out string normalized)
        {
            normalized = string.Empty;
            if (string.IsNullOrEmpty(raw) ||
                !(raw.EndsWith(".yaml", StringComparison.Ordinal) || raw.EndsWith(".yml", StringComparison.Ordinal)))
            {
                return false;
            }

            try
            {
                normalized = SimDef.NormalizePackPath(raw);
                return true;
            }
            catch (Exception error) when (error is ArgumentException or InvalidDataException)
            {
                return false;
            }
        }

        private YamlMappingNode ResolveReference(string ownerKind, string fieldKey, YamlMappingNode referenceNode)
        {
            if (resolver is null)
            {
                throw new InvalidDataException("Component references require a source root or component resolver.");
            }

            string expectedType = ExpectedComponentType(ownerKind, fieldKey)
                ?? throw new InvalidDataException($"Field '{fieldKey}' on '{ownerKind}' does not accept component references.");
            string rawRef = ReadReferenceNode(referenceNode, out YamlMappingNode? overrideMapping);
            string normalized = NormalizeComponentReference(rawRef);
            if (active.Any(path => ComponentPathComparer.Equals(path, normalized)))
            {
                throw new InvalidDataException($"Circular component reference '{normalized}'.");
            }

            ValidateComponentReferenceDepth(active.Count);

            ComponentDocument document = LoadComponent(normalized);
            if (!string.Equals(document.ComponentType, expectedType, StringComparison.Ordinal))
            {
                throw new InvalidDataException(
                    $"Component '{normalized}' has type '{document.ComponentType}', expected '{expectedType}'.");
            }

            YamlMappingNode merged = CloneMapping(document.Spec);
            if (overrideMapping is not null)
            {
                MergeMappings(merged, overrideMapping);
            }

            active.Add(normalized);
            try
            {
                return TransformOwnerMapping(merged, document.ComponentType);
            }
            finally
            {
                active.RemoveAt(active.Count - 1);
            }
        }

        private ComponentDocument LoadComponent(string normalizedPath)
        {
            if (cache.TryGetValue(normalizedPath, out ComponentDocument? cached))
            {
                return cached;
            }

            if (resolver is null)
            {
                throw new InvalidDataException("Component references require a source root or component resolver.");
            }

            string? source;
            try
            {
                source = resolver(normalizedPath);
            }
            catch (InvalidDataException)
            {
                throw;
            }
            catch (Exception error) when (error is IOException or UnauthorizedAccessException or ArgumentException or NotSupportedException or YamlException)
            {
                throw new InvalidDataException($"Unable to load component '{normalizedPath}': {error.Message}", error);
            }

            if (source is null)
            {
                throw new InvalidDataException($"Component resolver returned no source for '{normalizedPath}'.");
            }

            ComponentDocument document = ReadComponentDocument(ParseRoot(source));
            cache.Add(normalizedPath, document);
            return document;
        }
    }

    private static string ReadReferenceNode(YamlMappingNode referenceNode, out YamlMappingNode? overrideMapping)
    {
        string? rawRef = null;
        overrideMapping = null;
        foreach (var pair in referenceNode.Children)
        {
            if (pair.Key is not YamlScalarNode { Value: string key })
            {
                throw new InvalidDataException("Expected scalar mapping keys.");
            }

            if (key == "ref")
            {
                if (pair.Value is not YamlScalarNode { Value: string text } || string.IsNullOrEmpty(text))
                {
                    throw new InvalidDataException("Component 'ref' must be a non-empty scalar path.");
                }

                rawRef = text;
            }
            else if (key == "override")
            {
                if (pair.Value is not YamlMappingNode mapping)
                {
                    throw new InvalidDataException("Component 'override' must be a non-null mapping.");
                }

                overrideMapping = mapping;
            }
            else
            {
                throw new InvalidDataException("A component reference permits only 'ref' and optional 'override'.");
            }
        }

        return rawRef ?? throw new InvalidDataException("Missing key 'ref'.");
    }

    private static string NormalizeComponentReference(string raw)
    {
        if (string.IsNullOrEmpty(raw) ||
            !(raw.EndsWith(".yaml", StringComparison.Ordinal) || raw.EndsWith(".yml", StringComparison.Ordinal)))
        {
            throw new InvalidDataException("A component reference must be a non-empty relative .yaml or .yml path.");
        }

        try
        {
            return SimDef.NormalizePackPath(raw);
        }
        catch (ArgumentException error)
        {
            throw new InvalidDataException("A component reference must be a non-empty relative file path.", error);
        }
    }

    private static void RejectNestedReferences(YamlNode node)
    {
        switch (node)
        {
            case YamlMappingNode mapping:
                foreach (var pair in mapping.Children)
                {
                    if (pair.Key is not YamlScalarNode { Value: string key })
                    {
                        throw new InvalidDataException("Expected scalar mapping keys.");
                    }

                    if (key == "ref")
                    {
                        throw new InvalidDataException("Component references are not permitted at this field.");
                    }

                    RejectNestedReferences(pair.Value);
                }

                break;
            case YamlSequenceNode sequence:
                foreach (YamlNode child in sequence.Children)
                {
                    RejectNestedReferences(child);
                }

                break;
        }
    }

    private static YamlNode CloneNode(YamlNode node) => node switch
    {
        YamlMappingNode mapping => CloneMapping(mapping),
        YamlSequenceNode sequence => CloneSequence(sequence),
        YamlScalarNode scalar => new YamlScalarNode(scalar.Value ?? string.Empty),
        _ => throw new InvalidDataException("Unsupported YAML node."),
    };

    private static YamlMappingNode CloneMapping(YamlMappingNode mapping)
    {
        var clone = new YamlMappingNode();
        foreach (var pair in mapping.Children)
        {
            clone.Add(CloneNode(pair.Key), CloneNode(pair.Value));
        }

        return clone;
    }

    private static YamlSequenceNode CloneSequence(YamlSequenceNode sequence)
    {
        var clone = new YamlSequenceNode();
        foreach (YamlNode child in sequence.Children)
        {
            clone.Add(CloneNode(child));
        }

        return clone;
    }

    private static void MergeMappings(YamlMappingNode target, YamlMappingNode overrides)
    {
        foreach (var entry in GetMappingEntries(overrides))
        {
            bool found = false;
            YamlNode? existing = null;
            foreach (var pair in target.Children)
            {
                if (pair.Key is YamlScalarNode { Value: string key } && key == entry.Key)
                {
                    found = true;
                    existing = pair.Value;
                    break;
                }
            }

            if (!found)
            {
                target.Add(new YamlScalarNode(entry.Key), CloneNode(entry.Value));
                continue;
            }

            if (existing is YamlMappingNode || entry.Value is YamlMappingNode)
            {
                if (existing is not YamlMappingNode targetMapping || entry.Value is not YamlMappingNode overrideMapping)
                {
                    throw new InvalidDataException(
                        $"Cannot override YAML {YamlKind(existing!)} with {YamlKind(entry.Value)} at '{entry.Key}'.");
                }

                MergeMappings(targetMapping, overrideMapping);
            }
            else
            {
                target.Children[new YamlScalarNode(entry.Key)] = CloneNode(entry.Value);
            }
        }
    }

    private static string YamlKind(YamlNode node) => node switch
    {
        YamlMappingNode => "mapping",
        YamlSequenceNode => "sequence",
        _ => "scalar",
    };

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

        public bool Boolean(string name) => Text(name) switch
        {
            "true" => true,
            "false" => false,
            _ => throw new InvalidDataException($"Expected boolean 'true' or 'false' for '{name}'."),
        };

        public double? OptionalNumber(string name)
        {
            if (!values.ContainsKey(name))
            {
                return null;
            }

            return Number(name);
        }

        public double? OptionalPositiveLifetimeSeconds(string name)
        {
            string? raw = OptionalText(name);
            if (raw is null)
            {
                return null;
            }

            string trimmed = raw.Trim();
            if (string.Equals(trimmed, "Infinity", StringComparison.OrdinalIgnoreCase) ||
                string.Equals(trimmed, "+Infinity", StringComparison.OrdinalIgnoreCase))
            {
                return double.PositiveInfinity;
            }

            if (!double.TryParse(trimmed, NumberStyles.Float, CultureInfo.InvariantCulture, out double value) ||
                !double.IsFinite(value) || value <= 0.0)
            {
                throw new InvalidDataException($"'{name}' must be a positive finite number or +Infinity.");
            }

            return value;
        }

        public bool? OptionalBoolean(string name) => values.ContainsKey(name) ? Boolean(name) : null;

        public int OptionalInt32(string name, int fallback)
        {
            double? raw = OptionalNumber(name);
            if (raw is null)
            {
                return fallback;
            }

            double value = raw.Value;
            if (value < int.MinValue || value > int.MaxValue || Math.Truncate(value) != value)
            {
                throw new InvalidDataException($"Expected an integer for '{name}'.");
            }

            return (int)value;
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

        public bool IsSequence(string name) => values.TryGetValue(name, out var node) && node is YamlSequenceNode;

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
