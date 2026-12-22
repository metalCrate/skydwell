using System;
using System.Collections.Generic;
using System.Globalization;
using System.IO;
using System.Linq;
using System.Security.Cryptography;
using System.Text;
using SimCore;
using SimCore.Contracts;
using YamlDotNet.Core;
using YamlDotNet.Core.Events;
using YamlDotNet.RepresentationModel;

namespace SimCli;

// Strict authoring schema for the envelope acceptance runner. Every key is known, every number must be finite,
// and every gate band is declared in the spec. Unknown keys, missing keys and non-finite values are input errors.
internal sealed class EnvelopeSpec
{
    internal const int SupportedSchemaVersion = 1;
    internal const double MinimumMach = 0.01;
    internal const double DefaultQToleranceKpa = 0.25;
    internal const double DefaultTasToleranceMps = 0.2;
    internal const double DefaultPsToleranceMps = 1e-3;

    private static readonly string[] RootKeys =
    [
        "schema_version", "max_load_factor", "top_speed", "transonic", "sustained_turn", "installed_thrust",
        "dry_mil_sanity", "trim_sanity",
    ];

    private static readonly string[] TopSpeedKeys = ["sea_level", "high"];
    private static readonly string[] SeaLevelKeys =
    [
        "altitude_m", "mach_min", "mach_max", "q_kpa_min", "q_kpa_max", "q_tolerance_kpa", "ps_tolerance_mps",
    ];
    private static readonly string[] HighKeys =
    [
        "altitude_m", "mach_min", "mach_max", "tas_mps_min", "tas_mps_max", "tas_tolerance_mps", "ps_tolerance_mps",
    ];
    private static readonly string[] TransonicKeys =
    [
        "altitude_m", "from_mach", "to_mach", "mach_step", "min_ps_mps", "elapsed_s_min", "elapsed_s_max",
        "trim_knots", "max_trim_residual",
    ];
    private static readonly string[] SustainedTurnKeys =
    [
        "sea_level", "mid_altitude",
    ];
    private static readonly string[] TurnGateKeys =
    [
        "altitude_m", "max_load_factor", "turn_rate_deg_s_min", "turn_rate_deg_s_max", "force_nz_min",
        "force_nz_max",
    ];
    private static readonly string[] InstalledThrustKeys = ["ten_km", "eleven_km"];
    private static readonly string[] TenKmThrustKeys =
    [
        "altitude_m", "mach", "thrust_kn_min", "thrust_kn_max", "icas_central_kn", "nesc_reference_kn",
    ];
    private static readonly string[] ElevenKmThrustKeys =
    [
        "altitude_m", "mach", "thrust_kn_min", "thrust_kn_max", "icas_central_kn", "nesc_reference_kn",
        "max_ratio_to_icas",
    ];
    private static readonly string[] DryMilSanityKeys = ["top_speed", "ps_probes"];
    private static readonly string[] DryMilTopSpeedKeys = ["altitude_m", "mach_min", "mach_max"];
    private static readonly string[] DryMilPsProbeKeys = ["altitude_m", "mach", "min_ps_mps"];
    private static readonly string[] TrimSanityKeys = ["max_residual", "level_probes", "turn_probes", "gap_probe"];
    private static readonly string[] LevelProbeKeys = ["altitude_m", "mach", "branch"];
    private static readonly string[] TurnProbeKeys = ["altitude_m", "mach", "load_factor", "branch"];
    private static readonly string[] GapProbeKeys = ["altitude_m", "mach"];

    internal double MaxLoadFactor { get; private init; }
    internal SeaLevelTopSpeedSpec SeaLevelTopSpeed { get; private init; } = null!;
    internal HighTopSpeedSpec HighTopSpeed { get; private init; } = null!;
    internal TransonicSpec Transonic { get; private init; } = null!;
    internal SustainedTurnsSpec SustainedTurn { get; private init; } = null!;
    internal InstalledThrustSpec InstalledThrust { get; private init; } = null!;
    internal DryMilSanitySpec DryMilSanity { get; private init; } = null!;
    internal TrimSanitySpec TrimSanity { get; private init; } = null!;

    internal static EnvelopeSpec Parse(string source)
    {
        ArgumentNullException.ThrowIfNull(source);
        if (source.Length > 1_000_000)
        {
            throw new InvalidDataException("Envelope spec exceeds the supported size.");
        }

        YamlStream yaml;
        try
        {
            ValidateYamlStructure(source);
            yaml = new YamlStream();
            using var reader = new StringReader(source);
            yaml.Load(reader);
        }
        catch (YamlException error)
        {
            throw new InvalidDataException($"Envelope spec YAML is not well formed: {error.Message}", error);
        }
        catch (InvalidOperationException error)
        {
            // YamlDotNet's scanner/parser raises this for some malformed flow collections rather than YamlException.
            throw new InvalidDataException($"Envelope spec YAML is not well formed: {error.Message}", error);
        }
        catch (ArgumentException error)
        {
            // The representation model reports duplicate mapping keys as an argument error.
            throw new InvalidDataException($"Envelope spec YAML is not well formed: {error.Message}", error);
        }

        if (yaml.Documents.Count != 1 || yaml.Documents[0].RootNode is not YamlMappingNode root)
        {
            throw new InvalidDataException("Envelope spec YAML must contain exactly one mapping document.");
        }

        RejectUnknownKeys(root, RootKeys, "envelope spec root");
        int version = RequiredInt(root, "schema_version", "envelope spec root");
        if (version != SupportedSchemaVersion)
        {
            throw new InvalidDataException(
                $"Unsupported envelope spec schema_version {version}; expected {SupportedSchemaVersion}.");
        }

        double maxLoadFactor = RequiredNumber(root, "max_load_factor", "envelope spec root");
        if (!(maxLoadFactor >= 1))
        {
            throw new InvalidDataException("max_load_factor must be at least 1.");
        }

        YamlMappingNode topSpeed = RequiredMapping(root, "top_speed", "envelope spec root");
        RejectUnknownKeys(topSpeed, TopSpeedKeys, "top_speed");
        SeaLevelTopSpeedSpec seaLevel = ParseSeaLevel(RequiredMapping(topSpeed, "sea_level", "top_speed"));
        HighTopSpeedSpec high = ParseHigh(RequiredMapping(topSpeed, "high", "top_speed"));
        TransonicSpec transonic = ParseTransonic(RequiredMapping(root, "transonic", "envelope spec root"));
        SustainedTurnsSpec sustained = ParseSustainedTurn(
            RequiredMapping(root, "sustained_turn", "envelope spec root"), maxLoadFactor);
        InstalledThrustSpec installed = ParseInstalledThrust(RequiredMapping(root, "installed_thrust", "envelope spec root"));
        DryMilSanitySpec dryMil = ParseDryMilSanity(RequiredMapping(root, "dry_mil_sanity", "envelope spec root"));
        if (dryMil.TopSpeed.AltitudeM != high.AltitudeM)
        {
            throw new InvalidDataException(
                "dry_mil_sanity.top_speed.altitude_m must equal top_speed.high.altitude_m so the dry MIL level top speed is compared with the AB top speed at the same altitude.");
        }

        TrimSanitySpec trimSanity = ParseTrimSanity(RequiredMapping(root, "trim_sanity", "envelope spec root"));
        return new EnvelopeSpec
        {
            MaxLoadFactor = maxLoadFactor,
            SeaLevelTopSpeed = seaLevel,
            HighTopSpeed = high,
            Transonic = transonic,
            SustainedTurn = sustained,
            InstalledThrust = installed,
            DryMilSanity = dryMil,
            TrimSanity = trimSanity,
        };
    }

    private static SeaLevelTopSpeedSpec ParseSeaLevel(YamlMappingNode map)
    {
        const string context = "top_speed.sea_level";
        RejectUnknownKeys(map, SeaLevelKeys, context);
        double altitude = RequiredAltitude(map, "altitude_m", context);
        double machMin = RequiredMach(map, "mach_min", context);
        double machMax = RequiredMach(map, "mach_max", context);
        if (machMax < machMin)
        {
            throw new InvalidDataException($"{context}.mach_max must not be below mach_min.");
        }

        double qMin = RequiredNumber(map, "q_kpa_min", context);
        double qMax = RequiredNumber(map, "q_kpa_max", context);
        if (qMin < 0 || qMax < qMin)
        {
            throw new InvalidDataException($"{context} requires 0 <= q_kpa_min <= q_kpa_max.");
        }

        double qTolerance = OptionalNonnegative(map, "q_tolerance_kpa", context, DefaultQToleranceKpa);
        double psTolerance = OptionalNonnegative(map, "ps_tolerance_mps", context, DefaultPsToleranceMps);
        return new SeaLevelTopSpeedSpec
        {
            AltitudeM = altitude,
            MachMin = machMin,
            MachMax = machMax,
            QKpaMin = qMin,
            QKpaMax = qMax,
            QToleranceKpa = qTolerance,
            PsToleranceMps = psTolerance,
        };
    }

    private static HighTopSpeedSpec ParseHigh(YamlMappingNode map)
    {
        const string context = "top_speed.high";
        RejectUnknownKeys(map, HighKeys, context);
        double altitude = RequiredAltitude(map, "altitude_m", context);
        double machMin = RequiredMach(map, "mach_min", context);
        double machMax = RequiredMach(map, "mach_max", context);
        if (machMax < machMin)
        {
            throw new InvalidDataException($"{context}.mach_max must not be below mach_min.");
        }

        double tasMin = RequiredNumber(map, "tas_mps_min", context);
        double tasMax = RequiredNumber(map, "tas_mps_max", context);
        if (!(tasMin > 0) || tasMax < tasMin)
        {
            throw new InvalidDataException($"{context} requires 0 < tas_mps_min <= tas_mps_max.");
        }

        double tasTolerance = OptionalNonnegative(map, "tas_tolerance_mps", context, DefaultTasToleranceMps);
        double psTolerance = OptionalNonnegative(map, "ps_tolerance_mps", context, DefaultPsToleranceMps);
        return new HighTopSpeedSpec
        {
            AltitudeM = altitude,
            MachMin = machMin,
            MachMax = machMax,
            TasMpsMin = tasMin,
            TasMpsMax = tasMax,
            TasToleranceMps = tasTolerance,
            PsToleranceMps = psTolerance,
        };
    }

    private static TransonicSpec ParseTransonic(YamlMappingNode map)
    {
        const string context = "transonic";
        RejectUnknownKeys(map, TransonicKeys, context);
        double altitude = RequiredAltitude(map, "altitude_m", context);
        double fromMach = RequiredMach(map, "from_mach", context);
        double toMach = RequiredNumber(map, "to_mach", context);
        if (toMach < fromMach)
        {
            throw new InvalidDataException($"{context}.to_mach must not be below from_mach.");
        }

        double step = RequiredNumber(map, "mach_step", context);
        if (!(step > 0))
        {
            throw new InvalidDataException($"{context}.mach_step must be positive.");
        }

        if (toMach - fromMach > 10.0)
        {
            throw new InvalidDataException($"{context} spans more than Mach 10.");
        }

        double ratio = (toMach - fromMach) / step;
        double intervals = Math.Round(ratio);
        if (!double.IsFinite(intervals) || Math.Abs(ratio - intervals) > 1e-9 * Math.Max(1.0, Math.Abs(intervals)) ||
            intervals < 0 || intervals > 10_000)
        {
            throw new InvalidDataException(
                $"{context}: to_mach - from_mach must be an integer multiple of mach_step with at most 10001 samples.");
        }

        int sampleCount = (int)intervals + 1;
        double minPs = RequiredNumber(map, "min_ps_mps", context);
        double elapsedMin = RequiredNumber(map, "elapsed_s_min", context);
        double elapsedMax = RequiredNumber(map, "elapsed_s_max", context);
        if (elapsedMin < 0 || elapsedMax < elapsedMin)
        {
            throw new InvalidDataException($"{context} requires 0 <= elapsed_s_min <= elapsed_s_max.");
        }

        double maxResidual = RequiredNumber(map, "max_trim_residual", context);
        if (!(maxResidual >= 0))
        {
            throw new InvalidDataException($"{context}.max_trim_residual must be nonnegative.");
        }

        double[] knots = RequiredNumbers(map, "trim_knots", context);
        if (knots.Length == 0)
        {
            throw new InvalidDataException($"{context}.trim_knots must list at least one Mach number.");
        }

        if (knots.Length > 1024)
        {
            throw new InvalidDataException($"{context}.trim_knots lists too many Mach numbers.");
        }

        foreach (double knot in knots)
        {
            if (knot < MinimumMach)
            {
                throw new InvalidDataException($"{context}.trim_knots values must be at least Mach {MinimumMach}.");
            }
        }

        return new TransonicSpec
        {
            AltitudeM = altitude,
            FromMach = fromMach,
            ToMach = toMach,
            MachStep = step,
            SampleCount = sampleCount,
            MinPsMps = minPs,
            ElapsedSMin = elapsedMin,
            ElapsedSMax = elapsedMax,
            TrimKnots = knots,
            MaxTrimResidual = maxResidual,
        };
    }

    private static SustainedTurnsSpec ParseSustainedTurn(YamlMappingNode map, double declaredMaxLoadFactor)
    {
        const string context = "sustained_turn";
        RejectUnknownKeys(map, SustainedTurnKeys, context);
        TurnGateSpec seaLevel = ParseTurnGate(RequiredMapping(map, "sea_level", context), context + ".sea_level", declaredMaxLoadFactor);
        TurnGateSpec midAltitude = ParseTurnGate(RequiredMapping(map, "mid_altitude", context), context + ".mid_altitude", declaredMaxLoadFactor);
        return new SustainedTurnsSpec
        {
            SeaLevel = seaLevel,
            MidAltitude = midAltitude,
        };
    }

    private static TurnGateSpec ParseTurnGate(YamlMappingNode map, string context, double declaredMaxLoadFactor)
    {
        RejectUnknownKeys(map, TurnGateKeys, context);
        double altitude = RequiredAltitude(map, "altitude_m", context);
        double cap = RequiredNumber(map, "max_load_factor", context);
        if (!(cap >= 1))
        {
            throw new InvalidDataException($"{context}.max_load_factor must be at least 1.");
        }

        if (cap > declaredMaxLoadFactor)
        {
            throw new InvalidDataException(
                $"{context}.max_load_factor {cap.ToString("R", CultureInfo.InvariantCulture)} exceeds the declared max_load_factor {declaredMaxLoadFactor.ToString("R", CultureInfo.InvariantCulture)}.");
        }

        double rateMin = RequiredNumber(map, "turn_rate_deg_s_min", context);
        double rateMax = RequiredNumber(map, "turn_rate_deg_s_max", context);
        if (rateMin < 0 || rateMax < rateMin)
        {
            throw new InvalidDataException($"{context} requires 0 <= turn_rate_deg_s_min <= turn_rate_deg_s_max.");
        }

        double forceNzMin = RequiredNumber(map, "force_nz_min", context);
        double forceNzMax = RequiredNumber(map, "force_nz_max", context);
        if (forceNzMin < 0 || forceNzMax < forceNzMin)
        {
            throw new InvalidDataException($"{context} requires 0 <= force_nz_min <= force_nz_max.");
        }

        return new TurnGateSpec
        {
            AltitudeM = altitude,
            MaxLoadFactor = cap,
            TurnRateMinDegS = rateMin,
            TurnRateMaxDegS = rateMax,
            ForceNzMin = forceNzMin,
            ForceNzMax = forceNzMax,
        };
    }

    private static InstalledThrustSpec ParseInstalledThrust(YamlMappingNode map)
    {
        const string context = "installed_thrust";
        RejectUnknownKeys(map, InstalledThrustKeys, context);
        ThrustPointSpec tenKm = ParseThrustPoint(RequiredMapping(map, "ten_km", context), context + ".ten_km", requireRatio: false);
        ThrustPointSpec elevenKm = ParseThrustPoint(RequiredMapping(map, "eleven_km", context), context + ".eleven_km", requireRatio: true);
        return new InstalledThrustSpec
        {
            TenKm = tenKm,
            ElevenKm = elevenKm,
        };
    }

    private static ThrustPointSpec ParseThrustPoint(YamlMappingNode map, string context, bool requireRatio)
    {
        RejectUnknownKeys(map, requireRatio ? ElevenKmThrustKeys : TenKmThrustKeys, context);
        double altitude = RequiredAltitude(map, "altitude_m", context);
        double mach = RequiredMach(map, "mach", context);
        double thrustMin = RequiredNumber(map, "thrust_kn_min", context);
        double thrustMax = RequiredNumber(map, "thrust_kn_max", context);
        if (!(thrustMin > 0) || thrustMax < thrustMin)
        {
            throw new InvalidDataException($"{context} requires 0 < thrust_kn_min <= thrust_kn_max.");
        }

        double icas = RequiredNumber(map, "icas_central_kn", context);
        double nesc = RequiredNumber(map, "nesc_reference_kn", context);
        if (!(icas > 0) || !(nesc > 0))
        {
            throw new InvalidDataException($"{context} requires positive ICAS and NESC reference thrusts.");
        }

        double? maxRatio = null;
        if (requireRatio)
        {
            double ratio = RequiredNumber(map, "max_ratio_to_icas", context);
            if (!(ratio > 0))
            {
                throw new InvalidDataException($"{context}.max_ratio_to_icas must be positive.");
            }

            maxRatio = ratio;
        }

        return new ThrustPointSpec
        {
            AltitudeM = altitude,
            Mach = mach,
            ThrustKnMin = thrustMin,
            ThrustKnMax = thrustMax,
            IcasCentralKn = icas,
            NescReferenceKn = nesc,
            MaxRatioToIcas = maxRatio,
        };
    }

    private static DryMilSanitySpec ParseDryMilSanity(YamlMappingNode map)
    {
        const string context = "dry_mil_sanity";
        RejectUnknownKeys(map, DryMilSanityKeys, context);
        DryMilTopSpeedSpec topSpeed = ParseDryMilTopSpeed(RequiredMapping(map, "top_speed", context));
        DryMilPsProbeSpec[] probes = ParseDryMilPsProbes(RequiredSequence(map, "ps_probes", context));
        return new DryMilSanitySpec
        {
            TopSpeed = topSpeed,
            PsProbes = probes,
        };
    }

    private static DryMilTopSpeedSpec ParseDryMilTopSpeed(YamlMappingNode map)
    {
        const string context = "dry_mil_sanity.top_speed";
        RejectUnknownKeys(map, DryMilTopSpeedKeys, context);
        double altitude = RequiredAltitude(map, "altitude_m", context);
        double machMin = RequiredMach(map, "mach_min", context);
        double machMax = RequiredMach(map, "mach_max", context);
        if (machMax < machMin)
        {
            throw new InvalidDataException($"{context}.mach_max must not be below mach_min.");
        }

        if (machMin < EnvelopeAcceptance.DryMilRootScanMinMach || machMax > EnvelopeAcceptance.DryMilRootScanMaxMach)
        {
            throw new InvalidDataException(
                $"{context} must lie inside the dry MIL root scan range Mach {EnvelopeAcceptance.DryMilRootScanMinMach.ToString("F2", CultureInfo.InvariantCulture)} .. {EnvelopeAcceptance.DryMilRootScanMaxMach.ToString("F2", CultureInfo.InvariantCulture)}.");
        }

        return new DryMilTopSpeedSpec
        {
            AltitudeM = altitude,
            MachMin = machMin,
            MachMax = machMax,
        };
    }

    private static DryMilPsProbeSpec[] ParseDryMilPsProbes(YamlSequenceNode sequence)
    {
        const string context = "dry_mil_sanity.ps_probes";
        if (sequence.Children.Count == 0)
        {
            throw new InvalidDataException($"{context} must list at least one probe.");
        }

        if (sequence.Children.Count > 128)
        {
            throw new InvalidDataException($"{context} lists too many probes.");
        }

        var probes = new DryMilPsProbeSpec[sequence.Children.Count];
        for (int i = 0; i < probes.Length; i++)
        {
            string probeContext = $"{context}[{i}]";
            if (sequence.Children[i] is not YamlMappingNode probe)
            {
                throw new InvalidDataException($"{probeContext} must be a mapping.");
            }

            RejectUnknownKeys(probe, DryMilPsProbeKeys, probeContext);
            double altitude = RequiredAltitude(probe, "altitude_m", probeContext);
            double mach = RequiredMach(probe, "mach", probeContext);
            double minPs = RequiredNumber(probe, "min_ps_mps", probeContext);
            if (minPs < 0)
            {
                throw new InvalidDataException($"{probeContext}.min_ps_mps must be nonnegative.");
            }

            probes[i] = new DryMilPsProbeSpec
            {
                AltitudeM = altitude,
                Mach = mach,
                MinPsMps = minPs,
            };
        }

        return probes;
    }

    private static TrimSanitySpec ParseTrimSanity(YamlMappingNode map)
    {
        const string context = "trim_sanity";
        RejectUnknownKeys(map, TrimSanityKeys, context);
        double maxResidual = RequiredNumber(map, "max_residual", context);
        if (!(maxResidual >= 0))
        {
            throw new InvalidDataException($"{context}.max_residual must be nonnegative.");
        }

        TrimProbeSpec[] levelProbes = ParseProbes(RequiredSequence(map, "level_probes", context), context, turn: false);
        TrimProbeSpec[] turnProbes = ParseProbes(RequiredSequence(map, "turn_probes", context), context, turn: true);
        GapProbeSpec gapProbe = ParseGapProbe(RequiredMapping(map, "gap_probe", context));
        return new TrimSanitySpec
        {
            MaxResidual = maxResidual,
            LevelProbes = levelProbes,
            TurnProbes = turnProbes,
            GapProbe = gapProbe,
        };
    }

    private static TrimProbeSpec[] ParseProbes(YamlSequenceNode sequence, string parentContext, bool turn)
    {
        if (sequence.Children.Count > 256)
        {
            throw new InvalidDataException($"{parentContext} declares too many trim probes.");
        }

        var probes = new TrimProbeSpec[sequence.Children.Count];
        string key = turn ? "turn_probes" : "level_probes";
        for (int i = 0; i < probes.Length; i++)
        {
            string context = $"{parentContext}.{key}[{i}]";
            if (sequence.Children[i] is not YamlMappingNode probe)
            {
                throw new InvalidDataException($"{context} must be a mapping.");
            }

            RejectUnknownKeys(probe, turn ? TurnProbeKeys : LevelProbeKeys, context);
            double altitude = RequiredAltitude(probe, "altitude_m", context);
            double mach = RequiredMach(probe, "mach", context);
            double? loadFactor = turn ? RequiredNumber(probe, "load_factor", context) : null;
            if (loadFactor is { } n && !(n >= 1))
            {
                throw new InvalidDataException($"{context}.load_factor must be at least 1.");
            }

            string branch = RequiredBranch(probe, context);
            probes[i] = new TrimProbeSpec
            {
                AltitudeM = altitude,
                Mach = mach,
                LoadFactor = loadFactor,
                Branch = branch,
            };
        }

        return probes;
    }

    private static GapProbeSpec ParseGapProbe(YamlMappingNode map)
    {
        const string context = "trim_sanity.gap_probe";
        RejectUnknownKeys(map, GapProbeKeys, context);
        return new GapProbeSpec
        {
            AltitudeM = RequiredAltitude(map, "altitude_m", context),
            Mach = RequiredMach(map, "mach", context),
        };
    }

    private static string RequiredBranch(YamlMappingNode map, string context)
    {
        if (!map.Children.TryGetValue(new YamlScalarNode("branch"), out YamlNode? node) ||
            node is not YamlScalarNode { Value: string text } || (text != "dry" && text != "ab"))
        {
            throw new InvalidDataException($"Missing or invalid 'branch' in {context}; expected 'dry' or 'ab'.");
        }

        return text;
    }

    private static double RequiredAltitude(YamlMappingNode map, string key, string context)
    {
        double altitude = RequiredNumber(map, key, context);
        if (altitude < 0 || altitude > 86_000)
        {
            throw new InvalidDataException($"{context}.{key} must be within 0..86000 m.");
        }

        return altitude;
    }

    private static double RequiredMach(YamlMappingNode map, string key, string context)
    {
        double mach = RequiredNumber(map, key, context);
        if (!(mach >= MinimumMach))
        {
            throw new InvalidDataException($"{context}.{key} must be at least Mach {MinimumMach}.");
        }

        return mach;
    }

    private static double OptionalNonnegative(YamlMappingNode map, string key, string context, double fallback)
    {
        if (!map.Children.TryGetValue(new YamlScalarNode(key), out YamlNode? node))
        {
            return fallback;
        }

        if (node is not YamlScalarNode { Value: string text } ||
            !double.TryParse(text, NumberStyles.Float, CultureInfo.InvariantCulture, out double value) ||
            !double.IsFinite(value) || value < 0)
        {
            throw new InvalidDataException($"Invalid nonnegative finite number '{key}' in {context}.");
        }

        return value;
    }

    private static double RequiredNumber(YamlMappingNode map, string key, string context)
    {
        if (!map.Children.TryGetValue(new YamlScalarNode(key), out YamlNode? node) ||
            node is not YamlScalarNode { Value: string text } ||
            !double.TryParse(text, NumberStyles.Float, CultureInfo.InvariantCulture, out double value) ||
            !double.IsFinite(value))
        {
            throw new InvalidDataException($"Missing or invalid finite number '{key}' in {context}.");
        }

        return value;
    }

    private static int RequiredInt(YamlMappingNode map, string key, string context)
    {
        if (!map.Children.TryGetValue(new YamlScalarNode(key), out YamlNode? node) ||
            node is not YamlScalarNode { Value: string text } ||
            !int.TryParse(text, NumberStyles.Integer, CultureInfo.InvariantCulture, out int value))
        {
            throw new InvalidDataException($"Missing or invalid integer '{key}' in {context}.");
        }

        return value;
    }

    private static double[] RequiredNumbers(YamlMappingNode map, string key, string context)
    {
        YamlSequenceNode sequence = RequiredSequence(map, key, context);
        var values = new double[sequence.Children.Count];
        for (int i = 0; i < values.Length; i++)
        {
            if (sequence.Children[i] is not YamlScalarNode { Value: string text } ||
                !double.TryParse(text, NumberStyles.Float, CultureInfo.InvariantCulture, out double value) ||
                !double.IsFinite(value))
            {
                throw new InvalidDataException($"Invalid finite number in '{context}.{key}[{i}]'.");
            }

            values[i] = value;
        }

        return values;
    }

    private static YamlSequenceNode RequiredSequence(YamlMappingNode map, string key, string context)
    {
        if (!map.Children.TryGetValue(new YamlScalarNode(key), out YamlNode? node) || node is not YamlSequenceNode sequence)
        {
            throw new InvalidDataException($"Missing or invalid sequence '{key}' in {context}.");
        }

        return sequence;
    }

    private static YamlMappingNode RequiredMapping(YamlMappingNode map, string key, string context)
    {
        if (!map.Children.TryGetValue(new YamlScalarNode(key), out YamlNode? node) || node is not YamlMappingNode mapping)
        {
            throw new InvalidDataException($"Missing or invalid mapping '{key}' in {context}.");
        }

        return mapping;
    }

    private static void RejectUnknownKeys(YamlMappingNode map, string[] allowedKeys, string context)
    {
        foreach (YamlNode keyNode in map.Children.Keys)
        {
            if (keyNode is not YamlScalarNode { Value: string keyName })
            {
                throw new InvalidDataException($"Non-scalar key in {context}.");
            }

            if (Array.IndexOf(allowedKeys, keyName) < 0)
            {
                throw new InvalidDataException($"Unknown key '{keyName}' in {context}.");
            }
        }
    }

    // Same guard as the DLZ grid parser: no anchors, aliases or explicit tags, bounded nesting depth. Duplicate
    // mapping keys are rejected by the YAML loader and surface as an input error.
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
}

internal sealed class SeaLevelTopSpeedSpec
{
    internal double AltitudeM { get; init; }
    internal double MachMin { get; init; }
    internal double MachMax { get; init; }
    internal double QKpaMin { get; init; }
    internal double QKpaMax { get; init; }
    internal double QToleranceKpa { get; init; }
    internal double PsToleranceMps { get; init; }
}

internal sealed class HighTopSpeedSpec
{
    internal double AltitudeM { get; init; }
    internal double MachMin { get; init; }
    internal double MachMax { get; init; }
    internal double TasMpsMin { get; init; }
    internal double TasMpsMax { get; init; }
    internal double TasToleranceMps { get; init; }
    internal double PsToleranceMps { get; init; }
}

internal sealed class TransonicSpec
{
    internal double AltitudeM { get; init; }
    internal double FromMach { get; init; }
    internal double ToMach { get; init; }
    internal double MachStep { get; init; }
    internal int SampleCount { get; init; }
    internal double MinPsMps { get; init; }
    internal double ElapsedSMin { get; init; }
    internal double ElapsedSMax { get; init; }
    internal double[] TrimKnots { get; init; } = [];
    internal double MaxTrimResidual { get; init; }
}

internal sealed class SustainedTurnsSpec
{
    internal TurnGateSpec SeaLevel { get; init; } = null!;
    internal TurnGateSpec MidAltitude { get; init; } = null!;
}

internal sealed class TurnGateSpec
{
    internal double AltitudeM { get; init; }
    internal double MaxLoadFactor { get; init; }
    internal double TurnRateMinDegS { get; init; }
    internal double TurnRateMaxDegS { get; init; }
    internal double ForceNzMin { get; init; }
    internal double ForceNzMax { get; init; }
}

internal sealed class InstalledThrustSpec
{
    internal ThrustPointSpec TenKm { get; init; } = null!;
    internal ThrustPointSpec ElevenKm { get; init; } = null!;
}

internal sealed class ThrustPointSpec
{
    internal double AltitudeM { get; init; }
    internal double Mach { get; init; }
    internal double ThrustKnMin { get; init; }
    internal double ThrustKnMax { get; init; }
    internal double IcasCentralKn { get; init; }
    internal double NescReferenceKn { get; init; }
    internal double? MaxRatioToIcas { get; init; }
}

internal sealed class DryMilSanitySpec
{
    internal DryMilTopSpeedSpec TopSpeed { get; init; } = null!;
    internal DryMilPsProbeSpec[] PsProbes { get; init; } = [];
}

internal sealed class DryMilTopSpeedSpec
{
    internal double AltitudeM { get; init; }
    internal double MachMin { get; init; }
    internal double MachMax { get; init; }
}

internal sealed class DryMilPsProbeSpec
{
    internal double AltitudeM { get; init; }
    internal double Mach { get; init; }
    internal double MinPsMps { get; init; }
}

internal sealed class TrimProbeSpec
{
    internal double AltitudeM { get; init; }
    internal double Mach { get; init; }
    internal double? LoadFactor { get; init; }
    internal string Branch { get; init; } = "";
}

internal sealed class GapProbeSpec
{
    internal double AltitudeM { get; init; }
    internal double Mach { get; init; }
}

internal sealed class TrimSanitySpec
{
    internal double MaxResidual { get; init; }
    internal TrimProbeSpec[] LevelProbes { get; init; } = [];
    internal TrimProbeSpec[] TurnProbes { get; init; } = [];
    internal GapProbeSpec GapProbe { get; init; } = new();
}

internal sealed class EnvelopeResult
{
    internal EnvelopeResult(string report, bool passed, IReadOnlyList<string> failedGates)
    {
        Report = report;
        Passed = passed;
        FailedGates = failedGates;
    }

    internal string Report { get; }
    internal bool Passed { get; }
    internal IReadOnlyList<string> FailedGates { get; }
}

// Deterministic envelope-acceptance runner for the derived supersonic airframe. It drives the PerformanceSolver
// surface (plus ThrustAtThrottle/MapRequiredThrust for the light-off gap evidence and FlightDynamics.Evaluate at the
// solved turn state for the force-based Nz diagnostic), uses the built-in ISA still-air model and has no clock,
// RNG, culture or file-order inputs. The report text is a pure function of the pack bytes, the airframe
// definition, the gross mass and the spec.
internal static class EnvelopeAcceptance
{
    private const double GravityMps2 = 9.80665;
    private const double DegreesPerRadian = 180.0 / Math.PI;
    private const double KnotMergeTolerance = 1e-9;
    private const double LoadFactorCapTolerance = 1e-6;
    private const double TurnRateBandToleranceDegS = 1e-9;
    private const double ElapsedTimeBandToleranceS = 1e-9;
    private const double ThrustMatchRelTol = 1e-6;
    private const double ThrustCrossCheckRelTol = 1e-9;
    private const double DryMilRootThrustRelTol = 1e-6;
    private const int DryMilRootBisectionIterations = 80;

    // Fixed deterministic bracket for the dry MIL level top-speed root. The parser keeps the declared dry top-speed
    // Mach band inside this scan range so a measured root outside the band is reported with its actual value.
    internal const double DryMilRootScanMinMach = 0.50;
    internal const double DryMilRootScanMaxMach = 2.20;
    internal const double DryMilRootScanStepMach = 0.01;

    // CLI entry point for `envelope <packs-directory> <airframe-key> <gross-mass-kg> <spec.yaml> [report.md]`.
    // Prints the Markdown report to stdout, optionally writes the same text as UTF-8 without BOM using LF line
    // endings, and returns 0 only when every gate passes. Input errors throw and are turned into exit code 1 by
    // Program's existing catch; a missing or unknown command shape returns 2 from Program.
    internal static int RunCommand(string packsDirectory, string airframeKey, string grossMassText, string specPath,
        string? reportPath)
    {
        if (!double.TryParse(grossMassText, NumberStyles.Float, CultureInfo.InvariantCulture, out double grossKg) ||
            !double.IsFinite(grossKg))
        {
            throw new ArgumentException($"'{grossMassText}' is not a finite gross mass in kg.", nameof(grossMassText));
        }

        string root = Path.GetFullPath(packsDirectory);
        EnvelopeSpec spec = EnvelopeSpec.Parse(File.ReadAllText(specPath));
        SimDefSet set = SimDef.LoadDirectory(root, File.ReadLines(Path.Combine(root, "packs.txt")));
        string key = SimDef.NormalizePackPath(airframeKey);
        if (!set.Airframes.TryGetValue(key, out AirframeDefinition? definition) || definition is null)
        {
            throw new ArgumentException("The selected airframe pack is absent.", nameof(airframeKey));
        }

        string packPath = Path.Combine(root, key.Replace('/', Path.DirectorySeparatorChar));
        byte[] packBytes = File.ReadAllBytes(packPath);
        EnvelopeResult result = Evaluate(set, definition, key, packBytes, grossKg, spec);
        Console.Write(result.Report);
        if (reportPath is not null)
        {
            string? parent = Path.GetDirectoryName(Path.GetFullPath(reportPath));
            if (!string.IsNullOrEmpty(parent))
            {
                Directory.CreateDirectory(parent);
            }

            File.WriteAllText(reportPath, result.Report, new UTF8Encoding(encoderShouldEmitUTF8Identifier: false));
        }

        return result.Passed ? 0 : 1;
    }

    internal static EnvelopeResult Evaluate(SimDefSet set, AirframeDefinition definition, string airframeKey,
        byte[] packBytes, double grossKg, EnvelopeSpec spec)
    {
        var solver = PerformanceSolver.ForGrossMass(definition, grossKg);
        var atmosphere = new AtmosphereService(0, []);
        var gates = new List<Gate>();
        var report = new StringBuilder();

        double capacityKg = definition.Fuel is { } tank ? tank.CapacityKg : 0.0;
        double fuelKg = Math.Clamp(grossKg - definition.MassKg, 0.0, capacityKg);
        double ballastKg = solver.BallastKg(definition);
        string packSha256 = Convert.ToHexString(SHA256.HashData(packBytes)).ToLowerInvariant();

        report.Append("# Envelope acceptance report\n\n");
        report.Append("## Configuration\n\n");
        report.Append("- airframe pack: `").Append(airframeKey).Append("`\n");
        report.Append("- airframe pack sha256: `").Append(packSha256).Append("`\n");
        report.Append("- config-set hash: `0x").Append(set.ConfigSetHash.ToString("x16", CultureInfo.InvariantCulture)).Append("`\n");
        report.Append("- gross mass kg: ").Append(F(grossKg, 2)).Append('\n');
        report.Append("- fuel kg: ").Append(F(fuelKg, 2)).Append(" (tank capacity kg: ").Append(F(capacityKg, 2))
            .Append("; fuel = clamp(gross - declared empty mass, 0, capacity))\n");
        report.Append("- ballast kg: ").Append(F(ballastKg, 2))
            .Append(" (mass-only loading outside the tank: negative means mass removed from the declared empty airframe)\n");
        report.Append("- declared max load factor: ").Append(F(spec.MaxLoadFactor, 2)).Append('\n');
        report.Append("- atmosphere: built-in ISA still air, sampled at each stated altitude; no wind or turbulence\n");
        report.Append("- method: static bare-airframe performance from PerformanceSolver.ForGrossMass(airframe, gross mass); solved steady states only; no control laws, actuator dynamics, structural load limiting or fuel burn; full throttle for top-speed and transonic gates, the capped full-throttle fastest sustained turn for turn gates (force Nz from FlightDynamics.Evaluate at the solved turn state), baked-deck sampling cross-checked against ThrustAtThrottle for installed-thrust gates, full dry military thrust for dry-MIL sanity probes, and required-throttle trim for trim gates\n");
        report.Append("- determinism: fixed sample order and invariant formatting; no timestamps, RNG or wall-clock inputs\n\n");

        void Emit(Gate gate, string body)
        {
            gates.Add(gate);
            report.Append("## Gate `").Append(gate.Name).Append("` - ").Append(Status(gate.Passed)).Append("\n\n");
            report.Append(body);
            if (!gate.Passed)
            {
                report.Append("- failed checks:\n");
                foreach (string failure in gate.Failures)
                {
                    report.Append("  - ").Append(failure).Append('\n');
                }

                report.Append('\n');
            }
            else
            {
                report.Append('\n');
            }
        }

        var seaGate = new Gate("top_speed_sea_level");
        Emit(seaGate, EvaluateSeaLevelTopSpeed(seaGate, solver, atmosphere, spec.SeaLevelTopSpeed));

        var highGate = new Gate("top_speed_high");
        Emit(highGate, EvaluateHighTopSpeed(highGate, solver, atmosphere, spec.HighTopSpeed));

        var energyGate = new Gate("transonic_energy");
        Emit(energyGate, EvaluateTransonicEnergy(energyGate, solver, definition, atmosphere, spec.Transonic));

        var knotGate = new Gate("transonic_trim_knots");
        Emit(knotGate, EvaluateTransonicTrimKnots(knotGate, solver, definition, spec.Transonic));

        var turnSeaGate = new Gate("sustained_turn_sea_level");
        Emit(turnSeaGate, EvaluateSustainedTurn(turnSeaGate, solver, definition, atmosphere, spec.SustainedTurn.SeaLevel));

        var turnMidGate = new Gate("sustained_turn_mid_altitude");
        Emit(turnMidGate, EvaluateSustainedTurn(turnMidGate, solver, definition, atmosphere, spec.SustainedTurn.MidAltitude));

        var thrustGate = new Gate("installed_thrust_ab");
        Emit(thrustGate, EvaluateInstalledThrust(thrustGate, solver, definition, spec.InstalledThrust));

        var dryGate = new Gate("dry_mil_sanity");
        Emit(dryGate, EvaluateDryMilSanity(dryGate, solver, definition, atmosphere, spec.DryMilSanity, spec.HighTopSpeed));

        var probeGate = new Gate("trim_probes");
        Emit(probeGate, EvaluateTrimProbes(probeGate, solver, definition, spec.TrimSanity));

        var gapGate = new Gate("light_off_gap");
        Emit(gapGate, EvaluateLightOffGap(gapGate, solver, definition, spec.TrimSanity.GapProbe));

        report.Append("## Acceptance summary\n\n");
        report.Append("| gate | result | failed checks |\n| --- | --- | --- |\n");
        foreach (Gate gate in gates)
        {
            report.Append("| `").Append(gate.Name).Append("` | ").Append(Status(gate.Passed)).Append(" | ")
                .Append(gate.Passed ? "none" : gate.Failures.Count.ToString(CultureInfo.InvariantCulture)).Append(" |\n");
        }

        report.Append('\n');
        List<string> failed = gates.Where(gate => !gate.Passed).Select(gate => gate.Name).ToList();
        if (failed.Count == 0)
        {
            report.Append("acceptance: PASS\n");
        }
        else
        {
            report.Append("acceptance: FAIL (gates: ").Append(string.Join(", ", failed)).Append(")\n");
        }

        return new EnvelopeResult(report.ToString(), failed.Count == 0, failed);
    }

    // ------------------------------------------------------------------------------------------------------------
    // Gate 1: sea-level top speed. Mach is the primary band; dynamic pressure is banded with a rounding tolerance.
    // ------------------------------------------------------------------------------------------------------------
    private static string EvaluateSeaLevelTopSpeed(Gate gate, PerformanceSolver solver, AtmosphereService atmosphere,
        SeaLevelTopSpeedSpec spec)
    {
        var b = new StringBuilder();
        b.Append("- altitude m: ").Append(F(spec.AltitudeM, 2)).Append('\n');
        b.Append("- bands: Mach ").Append(F(spec.MachMin, 3)).Append(" .. ").Append(F(spec.MachMax, 3))
            .Append("; dynamic pressure ").Append(F(spec.QKpaMin, 3)).Append(" .. ").Append(F(spec.QKpaMax, 3))
            .Append(" kPa (+/- ").Append(F(spec.QToleranceKpa, 3)).Append(" kPa); full-throttle |Ps| <= ")
            .Append(F(spec.PsToleranceMps, 4)).Append(" m/s\n");
        if (ReadTopSpeed(solver, atmosphere, spec.AltitudeM) is not { } r)
        {
            gate.Fail("MaximumLevelSpeed returned null");
            b.Append("- maximum level speed: none\n- result: FAIL\n");
            return b.ToString();
        }

        b.Append("- maximum level speed TAS m/s: ").Append(F(r.SpeedMps, 3)).Append(" (ISA still air: a = ")
            .Append(F(r.SpeedOfSoundMps, 3)).Append(" m/s, rho = ").Append(F(r.DensityKgM3, 4)).Append(" kg/m3)\n");
        bool machOk = double.IsFinite(r.Mach) && r.Mach >= spec.MachMin && r.Mach <= spec.MachMax;
        gate.Check(machOk, $"Mach {F(r.Mach, 4)} outside band {F(spec.MachMin, 3)} .. {F(spec.MachMax, 3)}");
        b.Append("- Mach: ").Append(F(r.Mach, 4)).Append(" - band ").Append(F(spec.MachMin, 3)).Append(" .. ")
            .Append(F(spec.MachMax, 3)).Append(" - ").Append(Status(machOk)).Append('\n');

        bool qOk = double.IsFinite(r.DynamicPressureKpa) &&
            r.DynamicPressureKpa >= spec.QKpaMin - spec.QToleranceKpa &&
            r.DynamicPressureKpa <= spec.QKpaMax + spec.QToleranceKpa;
        gate.Check(qOk, $"dynamic pressure {F(r.DynamicPressureKpa, 4)} kPa outside {F(spec.QKpaMin, 3)} .. {F(spec.QKpaMax, 3)} +/- {F(spec.QToleranceKpa, 3)} kPa");
        b.Append("- dynamic pressure kPa: ").Append(F(r.DynamicPressureKpa, 4)).Append(" - band ").Append(F(spec.QKpaMin, 3))
            .Append(" .. ").Append(F(spec.QKpaMax, 3)).Append(" +/- ").Append(F(spec.QToleranceKpa, 3)).Append(" - ")
            .Append(Status(qOk)).Append('\n');

        AppendFullThrottlePs(gate, b, r, spec.PsToleranceMps);
        AppendPointHandling(gate, b, r);
        b.Append("- result: ").Append(Status(gate.Passed)).Append('\n');
        return b.ToString();
    }

    // ------------------------------------------------------------------------------------------------------------
    // Gate 2: high-altitude top speed. Mach is the primary band; TAS is banded with a rounding tolerance from M*a.
    // ------------------------------------------------------------------------------------------------------------
    private static string EvaluateHighTopSpeed(Gate gate, PerformanceSolver solver, AtmosphereService atmosphere,
        HighTopSpeedSpec spec)
    {
        var b = new StringBuilder();
        b.Append("- altitude m: ").Append(F(spec.AltitudeM, 2)).Append('\n');
        b.Append("- bands: Mach ").Append(F(spec.MachMin, 3)).Append(" .. ").Append(F(spec.MachMax, 3))
            .Append("; TAS ").Append(F(spec.TasMpsMin, 3)).Append(" .. ").Append(F(spec.TasMpsMax, 3))
            .Append(" m/s (+/- ").Append(F(spec.TasToleranceMps, 3)).Append(" m/s); full-throttle |Ps| <= ")
            .Append(F(spec.PsToleranceMps, 4)).Append(" m/s\n");
        if (ReadTopSpeed(solver, atmosphere, spec.AltitudeM) is not { } r)
        {
            gate.Fail("MaximumLevelSpeed returned null");
            b.Append("- maximum level speed: none\n- result: FAIL\n");
            return b.ToString();
        }

        b.Append("- maximum level speed TAS m/s: ").Append(F(r.SpeedMps, 3)).Append(" (ISA still air: a = ")
            .Append(F(r.SpeedOfSoundMps, 3)).Append(" m/s, rho = ").Append(F(r.DensityKgM3, 4)).Append(" kg/m3)\n");
        bool tasOk = double.IsFinite(r.SpeedMps) &&
            r.SpeedMps >= spec.TasMpsMin - spec.TasToleranceMps && r.SpeedMps <= spec.TasMpsMax + spec.TasToleranceMps;
        gate.Check(tasOk, $"TAS {F(r.SpeedMps, 4)} m/s outside {F(spec.TasMpsMin, 3)} .. {F(spec.TasMpsMax, 3)} +/- {F(spec.TasToleranceMps, 3)} m/s");
        b.Append("- TAS m/s: ").Append(F(r.SpeedMps, 4)).Append(" - band ").Append(F(spec.TasMpsMin, 3)).Append(" .. ")
            .Append(F(spec.TasMpsMax, 3)).Append(" +/- ").Append(F(spec.TasToleranceMps, 3)).Append(" - ")
            .Append(Status(tasOk)).Append('\n');

        bool machOk = double.IsFinite(r.Mach) && r.Mach >= spec.MachMin && r.Mach <= spec.MachMax;
        gate.Check(machOk, $"Mach {F(r.Mach, 4)} outside band {F(spec.MachMin, 3)} .. {F(spec.MachMax, 3)}");
        b.Append("- Mach: ").Append(F(r.Mach, 4)).Append(" - band ").Append(F(spec.MachMin, 3)).Append(" .. ")
            .Append(F(spec.MachMax, 3)).Append(" - ").Append(Status(machOk)).Append('\n');

        b.Append("- dynamic pressure kPa: ").Append(F(r.DynamicPressureKpa, 4)).Append(" (diagnostic)\n");
        AppendFullThrottlePs(gate, b, r, spec.PsToleranceMps);
        AppendPointHandling(gate, b, r);
        b.Append("- result: ").Append(Status(gate.Passed)).Append('\n');
        return b.ToString();
    }

    private static void AppendFullThrottlePs(Gate gate, StringBuilder b, TopSpeedReading r, double tolerance)
    {
        if (r.PsMps is { } ps && double.IsFinite(ps))
        {
            bool ok = Math.Abs(ps) <= tolerance;
            gate.Check(ok, $"|Ps| {F(Math.Abs(ps), 5)} m/s exceeds {F(tolerance, 4)} m/s");
            b.Append("- full-throttle Ps at that speed m/s: ").Append(F(ps, 4)).Append(" - |Ps| <= ")
                .Append(F(tolerance, 4)).Append(" - ").Append(Status(ok)).Append('\n');
        }
        else
        {
            gate.Fail("full-throttle Ps unavailable (Turning returned null or non-finite)");
            b.Append("- full-throttle Ps at that speed m/s: none (Turning returned null or non-finite) - FAIL\n");
        }
    }

    private static void AppendPointHandling(Gate gate, StringBuilder b, TopSpeedReading r)
    {
        b.Append("- alpha deg: ").Append(F(r.AlphaDeg, 3)).Append("; elevator %: ").Append(F(r.ElevatorPct, 2))
            .Append("; flyable: ").Append(YesNo(r.Flyable)).Append("; out-of-range: ").Append(Ranges(r.OutOfRange))
            .Append(" (diagnostic)\n");
        bool finiteOk = double.IsFinite(r.SpeedMps) && double.IsFinite(r.Mach) && double.IsFinite(r.DynamicPressureKpa) &&
            double.IsFinite(r.AlphaDeg) && double.IsFinite(r.ElevatorPct);
        gate.Check(finiteOk, "non-finite measured value");
        gate.Check(r.Flyable, "solved point is not flyable (alpha range or stick travel)");
        b.Append("- flyable (alpha range and stick travel) - ").Append(Status(r.Flyable)).Append('\n');
    }

    private readonly record struct TopSpeedReading(
        double SpeedMps, double Mach, double DynamicPressureKpa, double SpeedOfSoundMps, double DensityKgM3,
        double AlphaDeg, double ElevatorPct, bool Flyable, AeroRanges OutOfRange, double? PsMps);

    private static TopSpeedReading? ReadTopSpeed(PerformanceSolver solver, AtmosphereService atmosphere, double altitudeM)
    {
        if (solver.MaximumLevelSpeed(altitudeM) is not { } top)
        {
            return null;
        }

        AtmosphereSample air = atmosphere.Sample(new Vec3d(0, 0, altitudeM), 0);
        double sound = air.SpeedOfSoundMps;
        double mach = top.SpeedMps / sound;
        double qKpa = 0.5 * air.DensityKgM3 * top.SpeedMps * top.SpeedMps / 1000.0;
        double? ps = top.SpeedMps > 1
            ? solver.Turning(altitudeM, top.SpeedMps, 1)?.PsMps
            : null;
        return new TopSpeedReading(top.SpeedMps, mach, qKpa, sound, air.DensityKgM3, RadToDeg(top.AlphaRad),
            100 * top.PitchLin, solver.Flyable(top), solver.OutOfRange(altitudeM, top), ps);
    }

    // ------------------------------------------------------------------------------------------------------------
    // Gate 3: transonic energy. Full-throttle level turns at fixed load factor 1 from from_mach..to_mach, chained
    // with the previous solved point as seed. Every sample must be non-null, finite, strictly Ps > 0 and at or
    // above the declared floor. Elapsed time is the energy-height trapezoid over the sampled points and is gated
    // to [elapsed_s_min, elapsed_s_max]; a missing or non-finite Ps sample also fails the elapsed-time gate.
    // ------------------------------------------------------------------------------------------------------------
    private static string EvaluateTransonicEnergy(Gate gate, PerformanceSolver solver, AirframeDefinition definition,
        AtmosphereService atmosphere, TransonicSpec spec)
    {
        var b = new StringBuilder();
        double altitude = spec.AltitudeM;
        AtmosphereSample air = atmosphere.Sample(new Vec3d(0, 0, altitude), 0);
        double sound = air.SpeedOfSoundMps;
        int count = spec.SampleCount;
        var machs = new double[count];
        var speeds = new double[count];
        var psValues = new double[count];
        Array.Fill(psValues, double.NaN);
        for (int i = 0; i < count; i++)
        {
            machs[i] = i == count - 1 ? spec.ToMach : spec.FromMach + (i * spec.MachStep);
            speeds[i] = machs[i] * sound;
        }

        b.Append("- altitude m: ").Append(F(altitude, 2)).Append(" (ISA still air: a = ").Append(F(sound, 3))
            .Append(" m/s, rho = ").Append(F(air.DensityKgM3, 4)).Append(" kg/m3)\n");
        b.Append("- samples: ").Append(count.ToString(CultureInfo.InvariantCulture)).Append("; Mach ").Append(F(machs[0], 3))
            .Append(" .. ").Append(F(machs[^1], 3)).Append("; nominal step ").Append(F(spec.MachStep, 4))
            .Append("; last sample pinned to to_mach\n");
        b.Append("- full throttle (Turning(altitude, M*a, 1, previous point as seed)); require non-null, finite, Ps > 0 strictly and Ps >= floor ")
            .Append(F(spec.MinPsMps, 4)).Append(" m/s\n");
        b.Append("- elapsed time (energy-height trapezoid over the samples): band ").Append(F(spec.ElapsedSMin, 4))
            .Append(" .. ").Append(F(spec.ElapsedSMax, 4)).Append(" s; g = ").Append(F(GravityMps2, 5)).Append(" m/s2\n");

        // Start equilibrium: the transonic sweep begins from a trimmed level state at from_mach.
        double startSpeed = spec.FromMach * sound;
        PerformanceSolver.TrimEquilibrium? start = solver.TrimLevelEquilibrium(altitude, startSpeed);
        bool startOk = false;
        if (start is { } s)
        {
            string startBranch = BranchLabel(definition, s.Throttle);
            bool startFinite = double.IsFinite(s.ResidualNorm) && double.IsFinite(s.Throttle) &&
                double.IsFinite(s.RequiredThrustN) && double.IsFinite(s.DeliveredThrustN) &&
                double.IsFinite(s.Point.AlphaRad) && double.IsFinite(s.Point.PitchLin);
            startOk = startFinite && s.Status == PerformanceSolver.TrimStatus.Trimmed &&
                s.ResidualNorm <= spec.MaxTrimResidual;
            if (s.Status != PerformanceSolver.TrimStatus.Trimmed)
            {
                gate.Fail($"start trim at Mach {F(spec.FromMach, 3)}: status {s.Status}, expected Trimmed");
            }

            if (!(double.IsFinite(s.ResidualNorm) && s.ResidualNorm <= spec.MaxTrimResidual))
            {
                gate.Fail($"start trim at Mach {F(spec.FromMach, 3)}: residual {Sci(s.ResidualNorm)} exceeds {Sci(spec.MaxTrimResidual)}");
            }

            if (!startFinite)
            {
                gate.Fail($"start trim at Mach {F(spec.FromMach, 3)}: non-finite value");
            }

            b.Append("- start trim at Mach ").Append(F(spec.FromMach, 3)).Append(" (TAS ").Append(F(startSpeed, 2))
                .Append(" m/s): status ").Append(s.Status).Append(", branch ").Append(startBranch).Append(", throttle ")
                .Append(F(s.Throttle, 5)).Append(", required ").Append(F(s.RequiredThrustN, 4)).Append(" N, delivered ")
                .Append(F(s.DeliveredThrustN, 4)).Append(" N, residual ").Append(Sci(s.ResidualNorm)).Append(", alpha ")
                .Append(F(RadToDeg(s.Point.AlphaRad), 3)).Append(" deg, elevator ").Append(F(100 * s.Point.PitchLin, 2))
                .Append(" % - ").Append(Status(startOk)).Append('\n');
        }
        else
        {
            gate.Fail($"start trim at Mach {F(spec.FromMach, 3)}: TrimLevelEquilibrium returned null");
            b.Append("- start trim at Mach ").Append(F(spec.FromMach, 3)).Append(": none (TrimLevelEquilibrium returned null) - FAIL\n");
        }

        b.Append('\n');
        b.Append("| # | Mach | TAS m/s | Ps m/s | alpha deg | elevator % | out-of-range | result |\n");
        b.Append("| ---: | ---: | ---: | ---: | ---: | ---: | --- | --- |\n");
        PerformanceSolver.Point? seed = null;
        int passedSamples = 0;
        double minPs = double.PositiveInfinity;
        double minPsMach = double.NaN;
        for (int i = 0; i < count; i++)
        {
            double mach = machs[i];
            double speed = speeds[i];
            PerformanceSolver.EnergyPoint? found = solver.Turning(altitude, speed, 1, seed);
            seed = found?.Point;
            if (found is not { } point)
            {
                gate.Fail($"sample Mach {F(mach, 3)}: Turning returned null");
                b.Append("| ").Append(i.ToString(CultureInfo.InvariantCulture)).Append(" | ").Append(F(mach, 3)).Append(" | ")
                    .Append(F(speed, 2)).Append(" | none | - | - | - | FAIL |\n");
                continue;
            }

            bool finite = double.IsFinite(point.PsMps) && double.IsFinite(point.Point.SpeedMps) &&
                double.IsFinite(point.Point.AlphaRad) && double.IsFinite(point.Point.PitchLin) &&
                double.IsFinite(point.Point.RollLin) && double.IsFinite(point.Point.YawLin);
            bool positive = finite && point.PsMps > 0.0;
            bool floorOk = finite && point.PsMps >= spec.MinPsMps;
            bool ok = finite && positive && floorOk;
            if (!finite)
            {
                gate.Fail($"sample Mach {F(mach, 3)}: non-finite value");
            }
            else
            {
                psValues[i] = point.PsMps;
                if (point.PsMps < minPs)
                {
                    minPs = point.PsMps;
                    minPsMach = mach;
                }

                if (!(point.PsMps > 0.0))
                {
                    gate.Fail($"sample Mach {F(mach, 3)}: Ps {F(point.PsMps, 4)} m/s is not strictly positive");
                }

                if (!(point.PsMps >= spec.MinPsMps))
                {
                    gate.Fail($"sample Mach {F(mach, 3)}: Ps {F(point.PsMps, 4)} m/s is below the declared floor {F(spec.MinPsMps, 4)} m/s");
                }
            }

            if (ok)
            {
                passedSamples++;
            }

            b.Append("| ").Append(i.ToString(CultureInfo.InvariantCulture)).Append(" | ").Append(F(mach, 3)).Append(" | ")
                .Append(F(speed, 2)).Append(" | ").Append(F(point.PsMps, 4)).Append(" | ")
                .Append(F(RadToDeg(point.Point.AlphaRad), 3)).Append(" | ").Append(F(100 * point.Point.PitchLin, 2))
                .Append(" | ").Append(Ranges(solver.OutOfRange(altitude, point.Point))).Append(" | ").Append(Status(ok))
                .Append(" |\n");
        }

        // Energy-height trapezoid: dHe = (V_{i+1}^2 - V_i^2) / (2g); dt = sum dHe * 0.5 * (1/Ps_i + 1/Ps_{i+1}).
        bool elapsedOk = count >= 1;
        double elapsedS = 0.0;
        for (int i = 0; i + 1 < count; i++)
        {
            if (!double.IsFinite(psValues[i]) || !double.IsFinite(psValues[i + 1]))
            {
                elapsedOk = false;
                break;
            }

            double dHe = ((speeds[i + 1] * speeds[i + 1]) - (speeds[i] * speeds[i])) / (2.0 * GravityMps2);
            elapsedS += dHe * 0.5 * ((1.0 / psValues[i]) + (1.0 / psValues[i + 1]));
        }

        if (!double.IsFinite(elapsedS) || elapsedS < 0)
        {
            elapsedOk = false;
        }

        b.Append('\n');
        if (double.IsFinite(minPs))
        {
            bool minOk = minPs > 0.0 && minPs >= spec.MinPsMps;
            gate.Check(minOk, $"minimum Ps {F(minPs, 4)} m/s at Mach {F(minPsMach, 3)} violates strict positivity or floor {F(spec.MinPsMps, 4)} m/s");
            b.Append("- measured minimum Ps m/s: ").Append(F(minPs, 4)).Append(" at Mach ").Append(F(minPsMach, 3))
                .Append(" - strictly positive and >= floor ").Append(F(spec.MinPsMps, 4)).Append(" - ").Append(Status(minOk)).Append('\n');
        }
        else
        {
            gate.Fail("no finite Ps sample; measured minimum Ps is undefined");
            b.Append("- measured minimum Ps m/s: none - FAIL\n");
        }

        bool elapsedBandOk = elapsedOk && elapsedS >= spec.ElapsedSMin - ElapsedTimeBandToleranceS &&
            elapsedS <= spec.ElapsedSMax + ElapsedTimeBandToleranceS;
        if (elapsedOk)
        {
            b.Append("- transonic acceleration time (energy-height trapezoid, Mach ").Append(F(spec.FromMach, 3)).Append(" -> ")
                .Append(F(spec.ToMach, 3)).Append(", g = ").Append(F(GravityMps2, 5)).Append(" m/s2): ")
                .Append(F(elapsedS, 4)).Append(" s - band ").Append(F(spec.ElapsedSMin, 4)).Append(" .. ")
                .Append(F(spec.ElapsedSMax, 4)).Append(" s - ").Append(Status(elapsedBandOk)).Append('\n');
            gate.Check(elapsedBandOk, $"elapsed time {F(elapsedS, 4)} s outside band {F(spec.ElapsedSMin, 4)} .. {F(spec.ElapsedSMax, 4)} s");
        }
        else
        {
            gate.Fail("elapsed time unavailable: every sample needs a finite Ps");
            b.Append("- transonic acceleration time (energy-height trapezoid): n/a (requires every sample's Ps) - FAIL\n");
        }

        b.Append("- samples passing: ").Append(passedSamples.ToString(CultureInfo.InvariantCulture)).Append('/')
            .Append(count.ToString(CultureInfo.InvariantCulture)).Append('\n');
        b.Append("- result: ").Append(Status(gate.Passed)).Append('\n');
        return b.ToString();
    }

    // ------------------------------------------------------------------------------------------------------------
    // Gate 4: continuous level trim at every declared trim knot, every dual-regime Mach knot and every wave/ac
    // Mach knot in [0.80, 1.25], with Mach 1.0 always included. Sorted, deduped at 1e-9, Knot 1.0 kept exact.
    // ------------------------------------------------------------------------------------------------------------
    private static string EvaluateTransonicTrimKnots(Gate gate, PerformanceSolver solver, AirframeDefinition definition,
        TransonicSpec spec)
    {
        var b = new StringBuilder();
        double altitude = spec.AltitudeM;
        double sound = solver.SpeedOfSoundMps(altitude);
        double[] declared = spec.TrimKnots;
        double[] dualMachs = definition.DualRegimePropulsion is { } prop ? prop.Machs.ToArray() : [];
        var aeroAll = new List<double>();
        if (definition.MachCorrections is { } aero)
        {
            aeroAll.AddRange(aero.WaveMachs.ToArray());
            aeroAll.AddRange(aero.AcMachs.ToArray());
        }

        double[] dualInBand = DedupeKnots(dualMachs.Where(m => m >= 0.80 && m <= 1.25).ToList()).ToArray();
        double[] aeroInBand = DedupeKnots(aeroAll.Where(m => m >= 0.80 && m <= 1.25).ToList()).ToArray();
        var candidates = new List<double>();
        candidates.AddRange(declared);
        candidates.Add(1.0);
        candidates.AddRange(dualInBand);
        candidates.AddRange(aeroInBand);
        List<double> knots = DedupeKnots(candidates);

        b.Append("- altitude m: ").Append(F(altitude, 2)).Append(" (a = ").Append(F(sound, 3)).Append(" m/s)\n");
        b.Append("- declared trim_knots: ").Append(JoinMachs(declared)).Append('\n');
        b.Append("- dual-regime Mach knots in [0.800, 1.250]: ").Append(JoinMachs(dualInBand)).Append('\n');
        b.Append("- aero Mach knots (wave + ac) in [0.800, 1.250]: ").Append(JoinMachs(aeroInBand)).Append('\n');
        b.Append("- evaluated knots: ").Append(knots.Count.ToString(CultureInfo.InvariantCulture))
            .Append(" (sorted; merged within ").Append(Sci(KnotMergeTolerance, 0)).Append("; Mach 1.000 always included)\n");
        b.Append("- require TrimLevelEquilibrium non-null, status Trimmed, residual <= ").Append(Sci(spec.MaxTrimResidual))
            .Append(", required thrust == delivered thrust\n\n");

        string SourceLabel(double mach)
        {
            var labels = new List<string>();
            if (declared.Any(m => Math.Abs(m - mach) <= KnotMergeTolerance))
            {
                labels.Add("declared");
            }

            if (mach == 1.0)
            {
                labels.Add("always-1.0");
            }

            if (dualInBand.Any(m => Math.Abs(m - mach) <= KnotMergeTolerance))
            {
                labels.Add("dual");
            }

            if (aeroInBand.Any(m => Math.Abs(m - mach) <= KnotMergeTolerance))
            {
                labels.Add("aero");
            }

            return labels.Count == 0 ? "declared" : string.Join("+", labels);
        }

        b.Append("| Mach | source | status | branch | throttle | required N | delivered N | residual | alpha deg | elevator % | out-of-range | result |\n");
        b.Append("| ---: | --- | --- | --- | ---: | ---: | ---: | ---: | ---: | ---: | --- | --- |\n");
        int passed = 0;
        double worstResidual = double.NegativeInfinity;
        double worstResidualMach = double.NaN;
        foreach (double mach in knots)
        {
            double speed = mach * sound;
            PerformanceSolver.TrimEquilibrium? found = solver.TrimLevelEquilibrium(altitude, speed);
            if (found is not { } trim)
            {
                gate.Fail($"trim knot Mach {F(mach, 3)}: TrimLevelEquilibrium returned null");
                b.Append("| ").Append(F(mach, 3)).Append(" | ").Append(SourceLabel(mach))
                    .Append(" | none | - | - | - | - | - | - | - | - | FAIL |\n");
                continue;
            }

            bool finite = double.IsFinite(trim.ResidualNorm) && double.IsFinite(trim.Throttle) &&
                double.IsFinite(trim.RequiredThrustN) && double.IsFinite(trim.DeliveredThrustN) &&
                double.IsFinite(trim.Point.AlphaRad) && double.IsFinite(trim.Point.PitchLin);
            bool isTrimmed = trim.Status == PerformanceSolver.TrimStatus.Trimmed;
            bool residualOk = double.IsFinite(trim.ResidualNorm) && trim.ResidualNorm <= spec.MaxTrimResidual;
            double thrustTolerance = ThrustMatchRelTol * Math.Max(1.0, Math.Abs(trim.RequiredThrustN));
            bool thrustOk = double.IsFinite(trim.RequiredThrustN) && double.IsFinite(trim.DeliveredThrustN) &&
                Math.Abs(trim.RequiredThrustN - trim.DeliveredThrustN) <= thrustTolerance;
            bool throttleOk = double.IsFinite(trim.Throttle) && trim.Throttle >= 0.0 && trim.Throttle <= 1.0;
            bool ok = finite && isTrimmed && residualOk && thrustOk && throttleOk;
            if (!isTrimmed)
            {
                gate.Fail($"trim knot Mach {F(mach, 3)}: status {trim.Status}, expected Trimmed");
            }

            if (!residualOk)
            {
                gate.Fail($"trim knot Mach {F(mach, 3)}: residual {Sci(trim.ResidualNorm)} exceeds {Sci(spec.MaxTrimResidual)}");
            }

            if (!finite)
            {
                gate.Fail($"trim knot Mach {F(mach, 3)}: non-finite value");
            }

            if (!throttleOk)
            {
                gate.Fail($"trim knot Mach {F(mach, 3)}: throttle {Raw(trim.Throttle)} outside [0, 1]");
            }

            if (!thrustOk)
            {
                gate.Fail($"trim knot Mach {F(mach, 3)}: required {F(trim.RequiredThrustN, 4)} N != delivered {F(trim.DeliveredThrustN, 4)} N");
            }

            if (finite && trim.ResidualNorm > worstResidual)
            {
                worstResidual = trim.ResidualNorm;
                worstResidualMach = mach;
            }

            if (ok)
            {
                passed++;
            }

            b.Append("| ").Append(F(mach, 3)).Append(" | ").Append(SourceLabel(mach)).Append(" | ").Append(trim.Status)
                .Append(" | ").Append(BranchLabel(definition, trim.Throttle)).Append(" | ").Append(F(trim.Throttle, 5))
                .Append(" | ").Append(F(trim.RequiredThrustN, 3)).Append(" | ").Append(F(trim.DeliveredThrustN, 3))
                .Append(" | ").Append(Sci(trim.ResidualNorm)).Append(" | ").Append(F(RadToDeg(trim.Point.AlphaRad), 3))
                .Append(" | ").Append(F(100 * trim.Point.PitchLin, 2)).Append(" | ")
                .Append(Ranges(solver.OutOfRange(altitude, trim.Point))).Append(" | ").Append(Status(ok)).Append(" |\n");
        }

        b.Append('\n');
        b.Append("- knots passing: ").Append(passed.ToString(CultureInfo.InvariantCulture)).Append('/')
            .Append(knots.Count.ToString(CultureInfo.InvariantCulture));
        if (double.IsFinite(worstResidual))
        {
            b.Append("; worst residual: ").Append(Sci(worstResidual)).Append(" at Mach ").Append(F(worstResidualMach, 3));
        }

        b.Append('\n');
        b.Append("- result: ").Append(Status(gate.Passed)).Append('\n');
        return b.ToString();
    }

    private static List<double> DedupeKnots(List<double> candidates)
    {
        candidates.Sort();
        var result = new List<double>();
        int index = 0;
        while (index < candidates.Count)
        {
            int next = index + 1;
            bool hasExactOne = candidates[index] == 1.0;
            while (next < candidates.Count && candidates[next] - candidates[index] <= KnotMergeTolerance)
            {
                hasExactOne |= candidates[next] == 1.0;
                next++;
            }

            result.Add(hasExactOne ? 1.0 : candidates[index]);
            index = next;
        }

        return result;
    }

    // ------------------------------------------------------------------------------------------------------------
    // Gate 5/6: G-capped sustained turn (sea level and mid altitude). Uses the capped best-sustained sweep; the
    // legacy uncapped search is printed as a diagnostic only. Two load-factor definitions are reported separately:
    //   bank-g   = 1/cos(bank) = EnergyPoint.LoadFactor, the bank-derived cap quantity;
    //   force Nz = -ForceBodyN.Z/(m*g) from FlightDynamics.Evaluate at solver.State(altitude, point) with full
    //              throttle, a body-normal-force cross-check. It is not the cap quantity and is not expected to equal
    //              bank-g. The gate checks the turn-rate band, bank-g/EnergyPoint cap + 1e-6, sustained Ps >= 0,
    //              finite/flyable, and the force Nz plausible diagnostic band; the legacy uncapped turn is not gated.
    // ------------------------------------------------------------------------------------------------------------
    private static string EvaluateSustainedTurn(Gate gate, PerformanceSolver solver, AirframeDefinition definition,
        AtmosphereService atmosphere, TurnGateSpec spec)
    {
        var b = new StringBuilder();
        double altitude = spec.AltitudeM;
        double cap = spec.MaxLoadFactor;
        double sound = solver.SpeedOfSoundMps(altitude);
        b.Append("- altitude m: ").Append(F(altitude, 2)).Append(" (a = ").Append(F(sound, 3)).Append(" m/s)\n");
        b.Append("- load-factor cap: ").Append(F(cap, 4)).Append(" (declared max_load_factor ").Append(F(spec.MaxLoadFactor, 4))
            .Append(")\n");
        b.Append("- turn-rate band deg/s: ").Append(F(spec.TurnRateMinDegS, 4)).Append(" .. ").Append(F(spec.TurnRateMaxDegS, 4))
            .Append('\n');
        b.Append("- force Nz plausible diagnostic band g: ").Append(F(spec.ForceNzMin, 4)).Append(" .. ").Append(F(spec.ForceNzMax, 4))
            .Append(" (diagnostic cross-check; the cap is gated on bank-derived load factor)\n");
        b.Append("- method: BestSustainedTurnResult(altitude, cap), the capped full-throttle fastest sustained level turn; bank-g = 1/cos(bank); force Nz = -ForceBodyN.Z/(m*g) from FlightDynamics.Evaluate(def, atmosphere, solver.State(altitude, point), {ThrottleLin=1, PitchLin, RollLin, YawLin}, 0)\n");

        PerformanceSolver.EnergyPoint? capped = solver.BestSustainedTurnResult(altitude, cap);
        if (capped is not { } point)
        {
            gate.Fail($"BestSustainedTurnResult({F(altitude, 1)}, {F(cap, 4)}) returned null");
            b.Append("- g-capped result: none\n");
        }
        else
        {
            PerformanceSolver.Point p = point.Point;
            double bankG = 1.0 / Math.Cos(p.BankRad);
            double turnRateDegS = RadToDeg(p.TurnRateRadps);
            double mach = p.SpeedMps / sound;
            double bankDeg = RadToDeg(p.BankRad);
            double weightN = solver.MassKg * GravityMps2;
            FlightState state = solver.State(altitude, p);
            var input = new PlayerInput
            {
                ThrottleLin = 1.0,
                PitchLin = p.PitchLin,
                RollLin = p.RollLin,
                YawLin = p.YawLin,
            };
            FlightLoads loads = FlightDynamics.Evaluate(definition, atmosphere, state, input, 0);
            double forceNz = -loads.ForceBodyN.Z / weightN;
            bool finite = double.IsFinite(bankG) && double.IsFinite(point.LoadFactor) && double.IsFinite(turnRateDegS) &&
                double.IsFinite(point.PsMps) && double.IsFinite(p.SpeedMps) && double.IsFinite(mach) &&
                double.IsFinite(p.AlphaRad) && double.IsFinite(p.PitchLin) && double.IsFinite(p.BankRad) &&
                double.IsFinite(p.RollLin) && double.IsFinite(p.YawLin);
            if (!finite)
            {
                gate.Fail("non-finite value in the capped sustained-turn result");
            }

            bool flyable = solver.Flyable(p);
            bool forceFinite = double.IsFinite(weightN) && weightN > 0 && double.IsFinite(loads.ForceBodyN.Z) &&
                double.IsFinite(forceNz);
            if (!forceFinite)
            {
                gate.Fail("force-based Nz is non-finite (ForceBodyN.Z, weight or quotient)");
            }

            bool bankCapOk = finite && point.LoadFactor <= cap + LoadFactorCapTolerance;
            bool loadOk = finite && bankG <= cap + LoadFactorCapTolerance && bankCapOk;
            gate.Check(loadOk, $"bank-g {F(bankG, 6)} / EnergyPoint load factor {F(point.LoadFactor, 6)} exceeds cap {F(cap, 4)} + {Sci(LoadFactorCapTolerance, 0)}");
            bool rateOk = finite && turnRateDegS >= spec.TurnRateMinDegS - TurnRateBandToleranceDegS &&
                turnRateDegS <= spec.TurnRateMaxDegS + TurnRateBandToleranceDegS;
            gate.Check(rateOk, $"turn rate {F(turnRateDegS, 4)} deg/s outside band {F(spec.TurnRateMinDegS, 4)} .. {F(spec.TurnRateMaxDegS, 4)} deg/s");
            bool psOk = finite && point.PsMps >= 0.0;
            gate.Check(psOk, $"Ps {F(point.PsMps, 4)} m/s is negative; the capped result is not sustained");
            gate.Check(finite && flyable, "solved turn point is not flyable (alpha range or stick travel)");
            bool forceOk = forceFinite && forceNz >= spec.ForceNzMin && forceNz <= spec.ForceNzMax;
            gate.Check(forceOk, $"force Nz {F(forceNz, 6)} g outside plausible diagnostic band {F(spec.ForceNzMin, 4)} .. {F(spec.ForceNzMax, 4)} g");

            b.Append("- turn rate deg/s: ").Append(F(turnRateDegS, 4)).Append(" - band ").Append(F(spec.TurnRateMinDegS, 4))
                .Append(" .. ").Append(F(spec.TurnRateMaxDegS, 4)).Append(" - ").Append(Status(rateOk)).Append('\n');
            b.Append("- bank-g (1/cos(bank)): ").Append(F(bankG, 6)).Append(" - cap ").Append(F(cap, 4))
                .Append(" + ").Append(Sci(LoadFactorCapTolerance, 0)).Append(" - ").Append(Status(loadOk && bankG <= cap + LoadFactorCapTolerance)).Append('\n');
            b.Append("- load factor reported by EnergyPoint: ").Append(F(point.LoadFactor, 6)).Append(" - within cap + tolerance - ")
                .Append(Status(finite && bankCapOk)).Append('\n');
            b.Append("- force Nz = -Fz/(m*g) at solved trim point (full throttle): ").Append(F(forceNz, 6))
                .Append(" g - plausible diagnostic band ").Append(F(spec.ForceNzMin, 4)).Append(" .. ").Append(F(spec.ForceNzMax, 4))
                .Append(" g - ").Append(Status(forceOk)).Append(" (Fz = ").Append(F(loads.ForceBodyN.Z, 2)).Append(" N, m*g = ")
                .Append(F(weightN, 2)).Append(" N; diagnostic cross-check, not the cap quantity)\n");
            b.Append("- bank deg: ").Append(F(bankDeg, 4)).Append('\n');
            b.Append("- Ps m/s: ").Append(F(point.PsMps, 4)).Append(" - sustained (Ps >= 0) - ").Append(Status(psOk)).Append('\n');
            b.Append("- TAS m/s: ").Append(F(p.SpeedMps, 3)).Append("; Mach: ").Append(F(mach, 4)).Append('\n');
            b.Append("- alpha deg: ").Append(F(RadToDeg(p.AlphaRad), 3)).Append("; elevator %: ").Append(F(100 * p.PitchLin, 2))
                .Append("; flyable: ").Append(YesNo(flyable)).Append("; out-of-range: ")
                .Append(Ranges(solver.OutOfRange(altitude, p))).Append(" (diagnostic)\n");
            b.Append("- flyable (alpha range and stick travel) - ").Append(Status(finite && flyable)).Append('\n');
        }

        // Legacy uncapped fastest sustained turn: diagnostic only, never gated.
        PerformanceSolver.Point? legacy = solver.BestSustainedTurn(altitude);
        if (legacy is { } old)
        {
            double oldLoad = 1.0 / Math.Cos(old.BankRad);
            double oldMach = old.SpeedMps / sound;
            b.Append("- legacy uncapped BestSustainedTurn(altitude) diagnostic (not gated): turn rate ").Append(F(RadToDeg(old.TurnRateRadps), 4))
                .Append(" deg/s, load factor ").Append(F(oldLoad, 4)).Append(", TAS ").Append(F(old.SpeedMps, 3))
                .Append(" m/s, Mach ").Append(F(oldMach, 4)).Append(", alpha ").Append(F(RadToDeg(old.AlphaRad), 3))
                .Append(" deg, elevator ").Append(F(100 * old.PitchLin, 2)).Append(" %\n");
        }
        else
        {
            b.Append("- legacy uncapped BestSustainedTurn(altitude) diagnostic (not gated): none\n");
        }

        b.Append("- result: ").Append(Status(gate.Passed)).Append('\n');
        return b.ToString();
    }

    // ------------------------------------------------------------------------------------------------------------
    // Gate 7: installed full-afterburner thrust at the 10 km and 11 km M1.0 off-anchor points. T_ab_max and T_mil
    // are sampled from the baked DualRegimePropulsion deck at the exact altitude/Mach; ThrustAtThrottle at
    // throttle 1 and u_mil cross-checks the sampled values. The 10 km point is gated on its absolute kN band with
    // ICAS/NESC diagnostics; the 11 km point is gated on its absolute kN band and on model/ICAS <= max_ratio_to_icas
    // (the objective's no-+60% runaway ceiling is a looser ratio of 1.60; the declared ratio gate is tighter).
    // ------------------------------------------------------------------------------------------------------------
    private static string EvaluateInstalledThrust(Gate gate, PerformanceSolver solver, AirframeDefinition definition,
        InstalledThrustSpec spec)
    {
        var b = new StringBuilder();
        b.Append("- scope: installed full-afterburner thrust T_ab_max at fixed off-anchor points, sampled from the baked DualRegimePropulsion deck and cross-checked against ThrustAtThrottle; T_mil (dry) reported as a diagnostic\n");
        b.Append("- method: T_ab_max = DualRegimePropulsion.Sample(altitude, Mach).abMaxThrustN; T_mil = Sample(altitude, Mach).milThrustN; cross-check ThrustAtThrottle(altitude, Mach*a, 1) against T_ab_max and ThrustAtThrottle(altitude, Mach*a, u_mil) against T_mil within ")
            .Append(Sci(ThrustCrossCheckRelTol, 0)).Append(" relative; the absolute band is gated on T_ab_max in kN\n");
        b.Append("- reference caveat: ICAS 2008 Fig. 4 installed-thrust values are provisional repo-held coarse visual estimates from a screenshot (Belgian F-16A/B MLU F100, subsonic validated only), not flight-test truth; NESC values are a repo-held research reference deck, not flight test. They are cross-checks only.\n");
        if (definition.DualRegimePropulsion is not { } dual)
        {
            gate.Fail("airframe has no dual-regime propulsion; installed AB thrust cannot be evaluated");
            b.Append("- dual-regime propulsion: absent\n- result: FAIL\n");
            return b.ToString();
        }

        if (!dual.HasAfterburnerTables)
        {
            gate.Fail("military throttle is 1.0 (no afterburner tables); installed AB thrust cannot be evaluated");
            b.Append("- dual-regime propulsion: dry only (u_mil = ").Append(Raw(dual.MilThrottle))
                .Append("); installed AB thrust cannot be evaluated\n- result: FAIL\n");
            return b.ToString();
        }

        double uMil = dual.MilThrottle;
        (string Name, ThrustPointSpec Point)[] points = [("ten_km", spec.TenKm), ("eleven_km", spec.ElevenKm)];
        b.Append("- dual-regime engine at sample points: u_mil = ").Append(Raw(uMil)).Append(", ab_min_fraction = ").Append(Raw(dual.AbMinFraction)).Append('\n');
        b.Append("- 11 km ratio gate: model/ICAS <= max_ratio_to_icas; the objective's no-+60% runaway ceiling is ratio 1.600, so the declared ratio gate is the tighter cross-check\n\n");
        b.Append("| point | altitude m | Mach | TAS m/s | T_ab_max kN | ThrustAtThrottle(1) kN | T_mil dry kN | ThrustAtThrottle(u_mil) kN | ICAS central kN | model/ICAS | NESC ref kN | model/NESC | result |\n");
        b.Append("| --- | ---: | ---: | ---: | ---: | ---: | ---: | ---: | ---: | ---: | ---: | ---: | --- |\n");
        int passed = 0;
        foreach ((string name, ThrustPointSpec point) in points)
        {
            double sound = solver.SpeedOfSoundMps(point.AltitudeM);
            double speed = point.Mach * sound;
            dual.Sample(point.AltitudeM, point.Mach, out double idle, out double mil, out _, out double abMax, out _);
            double fullThrottle = solver.ThrustAtThrottle(point.AltitudeM, speed, 1.0);
            double military = solver.ThrustAtThrottle(point.AltitudeM, speed, uMil);
            double abKn = abMax / 1000.0;
            double milKn = mil / 1000.0;
            double fullKn = fullThrottle / 1000.0;
            double militaryKn = military / 1000.0;
            double ratioIcas = abKn / point.IcasCentralKn;
            double ratioNesc = abKn / point.NescReferenceKn;
            bool finite = double.IsFinite(idle) && double.IsFinite(mil) && double.IsFinite(abMax) && double.IsFinite(abKn) &&
                double.IsFinite(milKn) && double.IsFinite(fullThrottle) && double.IsFinite(military) &&
                double.IsFinite(ratioIcas) && double.IsFinite(ratioNesc) && idle >= 0 && mil > idle && abMax > mil;
            if (!finite)
            {
                gate.Fail($"{name}: non-finite or unordered engine deck sample at {F(point.AltitudeM, 1)} m, Mach {F(point.Mach, 3)}");
            }

            double abTol = ThrustCrossCheckRelTol * Math.Max(1.0, Math.Abs(abMax));
            double milTol = ThrustCrossCheckRelTol * Math.Max(1.0, Math.Abs(mil));
            bool crossAbOk = double.IsFinite(fullThrottle) && double.IsFinite(abMax) && Math.Abs(fullThrottle - abMax) <= abTol;
            bool crossMilOk = double.IsFinite(military) && double.IsFinite(mil) && Math.Abs(military - mil) <= milTol;
            if (!crossAbOk)
            {
                gate.Fail($"{name}: ThrustAtThrottle(1) {F(fullThrottle, 4)} N != sampled T_ab_max {F(abMax, 4)} N");
            }

            if (!crossMilOk)
            {
                gate.Fail($"{name}: ThrustAtThrottle(u_mil) {F(military, 4)} N != sampled T_mil {F(mil, 4)} N");
            }

            bool bandOk = finite && abKn >= point.ThrustKnMin && abKn <= point.ThrustKnMax;
            if (!bandOk)
            {
                gate.Fail($"{name}: T_ab_max {F(abKn, 4)} kN outside band {F(point.ThrustKnMin, 3)} .. {F(point.ThrustKnMax, 3)} kN");
            }

            bool ratioOk = true;
            if (point.MaxRatioToIcas is { } maxRatio)
            {
                ratioOk = finite && ratioIcas > 0 && ratioIcas <= maxRatio;
                if (!ratioOk)
                {
                    gate.Fail($"{name}: model/ICAS ratio {F(ratioIcas, 4)} exceeds {F(maxRatio, 4)} (ICAS central {F(point.IcasCentralKn, 3)} kN)");
                }
            }

            bool ok = finite && crossAbOk && crossMilOk && bandOk && ratioOk;
            if (ok)
            {
                passed++;
            }

            b.Append("| ").Append(name).Append(" | ").Append(F(point.AltitudeM, 1)).Append(" | ").Append(F(point.Mach, 3))
                .Append(" | ").Append(F(speed, 3)).Append(" | ").Append(F(abKn, 4)).Append(" | ").Append(F(fullKn, 4))
                .Append(" | ").Append(F(milKn, 4)).Append(" | ").Append(F(militaryKn, 4)).Append(" | ")
                .Append(F(point.IcasCentralKn, 4)).Append(" | ").Append(F(ratioIcas, 4)).Append(" | ")
                .Append(F(point.NescReferenceKn, 4)).Append(" | ").Append(F(ratioNesc, 4)).Append(" | ")
                .Append(Status(ok)).Append(" |\n");
        }

        b.Append('\n');
        foreach ((string name, ThrustPointSpec point) in points)
        {
            double sound = solver.SpeedOfSoundMps(point.AltitudeM);
            double speed = point.Mach * sound;
            dual.Sample(point.AltitudeM, point.Mach, out double idle, out double mil, out _, out double abMax, out _);
            double fullThrottle = solver.ThrustAtThrottle(point.AltitudeM, speed, 1.0);
            double military = solver.ThrustAtThrottle(point.AltitudeM, speed, uMil);
            double abKn = abMax / 1000.0;
            double milKn = mil / 1000.0;
            double ratioIcas = abKn / point.IcasCentralKn;
            double ratioNesc = abKn / point.NescReferenceKn;
            double abTol = ThrustCrossCheckRelTol * Math.Max(1.0, Math.Abs(abMax));
            double milTol = ThrustCrossCheckRelTol * Math.Max(1.0, Math.Abs(mil));
            bool crossAbOk = Math.Abs(fullThrottle - abMax) <= abTol;
            bool crossMilOk = Math.Abs(military - mil) <= milTol;
            bool bandOk = abKn >= point.ThrustKnMin && abKn <= point.ThrustKnMax;
            b.Append("- ").Append(name).Append(" (").Append(F(point.AltitudeM, 1)).Append(" m, Mach ").Append(F(point.Mach, 3))
                .Append(", TAS ").Append(F(speed, 3)).Append(" m/s): T_ab_max = ").Append(F(abKn, 4)).Append(" kN - band ")
                .Append(F(point.ThrustKnMin, 3)).Append(" .. ").Append(F(point.ThrustKnMax, 3)).Append(" kN - ").Append(Status(bandOk)).Append('\n');
            b.Append("  - ICAS central ").Append(F(point.IcasCentralKn, 4)).Append(" kN -> model/ICAS ratio ").Append(F(ratioIcas, 4));
            if (point.MaxRatioToIcas is { } maxRatio)
            {
                bool ratioOk = ratioIcas > 0 && ratioIcas <= maxRatio;
                b.Append(" - gate <= ").Append(F(maxRatio, 4)).Append(" (objective no-+60% runaway ceiling ratio 1.600; declared ratio gate is tighter) - ").Append(Status(ratioOk));
            }
            else
            {
                b.Append(" (diagnostic cross-check, not gated)");
            }

            b.Append("; NESC reference ").Append(F(point.NescReferenceKn, 4)).Append(" kN -> model/NESC ratio ")
                .Append(F(ratioNesc, 4)).Append(" (diagnostic)\n");
            b.Append("  - cross-check: DualRegimePropulsion.Sample T_ab_max ").Append(F(abMax, 4)).Append(" N vs ThrustAtThrottle(1) ")
                .Append(F(fullThrottle, 4)).Append(" N (|diff| ").Append(F(Math.Abs(fullThrottle - abMax), 6)).Append(" N <= ")
                .Append(F(abTol, 6)).Append(" N) - ").Append(Status(crossAbOk)).Append("; T_mil dry diagnostic ").Append(F(milKn, 4))
                .Append(" kN vs ThrustAtThrottle(u_mil) ").Append(F(military, 4)).Append(" N (|diff| ")
                .Append(F(Math.Abs(military - mil), 6)).Append(" N <= ").Append(F(milTol, 6)).Append(" N) - ").Append(Status(crossMilOk)).Append('\n');
        }

        b.Append("- points passing: ").Append(passed.ToString(CultureInfo.InvariantCulture)).Append('/')
            .Append(points.Length.ToString(CultureInfo.InvariantCulture)).Append('\n');
        b.Append("- result: ").Append(Status(gate.Passed)).Append('\n');
        return b.ToString();
    }

    // ------------------------------------------------------------------------------------------------------------
    // Gate 8: dry MIL sanity logs. These are reported and sanity-checked, not headline acceptance targets, so
    // off-design dry thrust cannot hide behind the top-speed anchors:
    //   * dry MIL level top speed at the declared altitude = highest Mach in the fixed scan bracket where full dry
    //     military thrust T_mil equals level-flight required thrust T_req (root of T_mil - T_req = 0, bisection on
    //     the TrimLevelEquilibrium required thrust). It must be finite, flyable on the dry branch, inside the
    //     declared broad Mach band and strictly below the solved AB high top speed at the same altitude.
    //   * dry MIL Ps at each declared probe = (T_mil - T_req) * V / (m*g), with T_req from TrimLevelEquilibrium at
    //     that altitude and Mach*a. The level trim must be Trimmed dry and flyable, and Ps finite and >= floor.
    // ------------------------------------------------------------------------------------------------------------
    private static string EvaluateDryMilSanity(Gate gate, PerformanceSolver solver, AirframeDefinition definition,
        AtmosphereService atmosphere, DryMilSanitySpec spec, HighTopSpeedSpec highTop)
    {
        var b = new StringBuilder();
        double weightN = solver.MassKg * GravityMps2;
        b.Append("- scope: reported + sanity-checked off-design dry (military, no afterburner) probes; these are sanity logs, not headline acceptance targets\n");
        b.Append("- method: full dry military thrust T_mil from DualRegimePropulsion.Sample(altitude, Mach); level-flight required thrust T_req from TrimLevelEquilibrium(altitude, Mach*a); dry Ps = (T_mil - T_req) * V / (m*g), m*g = ")
            .Append(F(weightN, 2)).Append(" N\n");
        if (definition.DualRegimePropulsion is not { } dual)
        {
            gate.Fail("airframe has no dual-regime propulsion; dry MIL sanity cannot be evaluated");
            b.Append("- dual-regime propulsion: absent\n- result: FAIL\n");
            return b.ToString();
        }

        if (!dual.HasAfterburnerTables)
        {
            gate.Fail("military throttle is 1.0 (no afterburner tables); the dry MIL top speed cannot be compared with an AB top speed");
            b.Append("- dual-regime propulsion: dry only (u_mil = ").Append(Raw(dual.MilThrottle))
                .Append(")\n- result: FAIL\n");
            return b.ToString();
        }

        double uMil = dual.MilThrottle;
        DryMilTopSpeedSpec topSpec = spec.TopSpeed;
        double altitude = topSpec.AltitudeM;
        double sound = solver.SpeedOfSoundMps(altitude);
        double DryPs(double mach)
        {
            double speed = mach * sound;
            PerformanceSolver.TrimEquilibrium? trim = solver.TrimLevelEquilibrium(altitude, speed);
            if (trim is not { } t)
            {
                return double.NaN;
            }

            dual.Sample(altitude, mach, out _, out double mil, out _, out _, out _);
            return (mil - t.RequiredThrustN) * speed / weightN;
        }

        // Deterministic fixed-step bracket scan for the highest + -> - crossing of dry Ps(Mach) = T_mil - T_req.
        int steps = (int)Math.Round((DryMilRootScanMaxMach - DryMilRootScanMinMach) / DryMilRootScanStepMach);
        double bracketLow = double.NaN;
        double bracketHigh = double.NaN;
        double previousMach = double.NaN;
        double previousPs = double.NaN;
        for (int i = 0; i <= steps; i++)
        {
            double mach = i == steps
                ? DryMilRootScanMaxMach
                : DryMilRootScanMinMach + (i * DryMilRootScanStepMach);
            double ps = DryPs(mach);
            if (double.IsFinite(ps) && double.IsFinite(previousPs) && previousPs >= 0.0 && ps < 0.0)
            {
                bracketLow = previousMach;
                bracketHigh = mach;
            }

            previousMach = mach;
            previousPs = ps;
        }

        b.Append("- dry MIL level top speed: highest Mach in ").Append(F(DryMilRootScanMinMach, 3)).Append(" .. ")
            .Append(F(DryMilRootScanMaxMach, 3)).Append(" where T_mil - T_req crosses from positive to negative (bisection on TrimLevelEquilibrium required thrust; dry branch, no AB)\n");
        double rootMach = double.NaN;
        if (double.IsFinite(bracketLow) && double.IsFinite(bracketHigh))
        {
            double lo = bracketLow;
            double hi = bracketHigh;
            bool bisectOk = true;
            for (int i = 0; i < DryMilRootBisectionIterations; i++)
            {
                double mid = 0.5 * (lo + hi);
                double ps = DryPs(mid);
                if (!double.IsFinite(ps))
                {
                    bisectOk = false;
                    break;
                }

                if (ps >= 0.0)
                {
                    lo = mid;
                }
                else
                {
                    hi = mid;
                }
            }

            if (bisectOk)
            {
                rootMach = 0.5 * (lo + hi);
            }
            else
            {
                gate.Fail("dry MIL top-speed bisection encountered a non-finite or missing level trim");
            }
        }
        else
        {
            gate.Fail($"no dry MIL level top-speed root found in Mach {F(DryMilRootScanMinMach, 3)} .. {F(DryMilRootScanMaxMach, 3)}");
        }

        double abTopMach = double.NaN;
        if (ReadTopSpeed(solver, atmosphere, highTop.AltitudeM) is { } abTop)
        {
            abTopMach = abTop.Mach;
        }
        else
        {
            gate.Fail("AB high top speed is unavailable (MaximumLevelSpeed returned null); dry-vs-AB ordering cannot be checked");
        }

        if (double.IsFinite(rootMach))
        {
            double rootSpeed = rootMach * sound;
            PerformanceSolver.TrimEquilibrium? rootTrim = solver.TrimLevelEquilibrium(altitude, rootSpeed);
            dual.Sample(altitude, rootMach, out _, out double rootMil, out _, out _, out _);
            bool inBand = rootMach >= topSpec.MachMin && rootMach <= topSpec.MachMax;
            gate.Check(inBand, $"dry MIL top speed Mach {F(rootMach, 4)} outside band {F(topSpec.MachMin, 3)} .. {F(topSpec.MachMax, 3)}");
            bool belowAb = double.IsFinite(abTopMach) && rootMach < abTopMach;
            gate.Check(belowAb, $"dry MIL top speed Mach {F(rootMach, 4)} is not strictly below AB top speed Mach {F(abTopMach, 4)}");
            b.Append("- dry MIL level top speed: TAS ").Append(F(rootSpeed, 3)).Append(" m/s, Mach ").Append(F(rootMach, 5))
                .Append(" - band ").Append(F(topSpec.MachMin, 3)).Append(" .. ").Append(F(topSpec.MachMax, 3)).Append(" - ")
                .Append(Status(inBand)).Append('\n');

            if (rootTrim is { } trim)
            {
                bool rootFinite = double.IsFinite(trim.RequiredThrustN) && double.IsFinite(trim.Throttle) &&
                    double.IsFinite(trim.Point.AlphaRad) && double.IsFinite(trim.Point.PitchLin);
                double thrustTol = DryMilRootThrustRelTol * Math.Max(1.0, Math.Abs(rootMil));
                double thrustDiff = Math.Abs(rootMil - trim.RequiredThrustN);
                bool thrustOk = rootFinite && double.IsFinite(rootMil) && thrustDiff <= thrustTol;
                bool rootFlyable = solver.Flyable(trim.Point);
                bool dryBranch = rootFinite && trim.Throttle <= uMil;
                gate.Check(rootFinite, "dry MIL top-speed root trim has a non-finite value");
                gate.Check(thrustOk, $"dry MIL root |T_mil - T_req| {F(thrustDiff, 4)} N exceeds {F(thrustTol, 4)} N");
                gate.Check(rootFinite && dryBranch, $"dry MIL root throttle {Raw(trim.Throttle)} is not on the dry branch (u_mil {Raw(uMil)})");
                gate.Check(rootFinite && rootFlyable, "dry MIL top-speed root trim is not flyable (alpha range or stick travel)");
                b.Append("- dry MIL root trim: status ").Append(trim.Status).Append(", branch ").Append(BranchLabel(definition, trim.Throttle))
                    .Append(", throttle ").Append(F(trim.Throttle, 5)).Append(", T_mil ").Append(F(rootMil, 4)).Append(" N, T_req ")
                    .Append(F(trim.RequiredThrustN, 4)).Append(" N, |T_mil - T_req| ").Append(F(thrustDiff, 6)).Append(" N <= ")
                    .Append(F(thrustTol, 6)).Append(" N - ").Append(Status(thrustOk)).Append("; alpha ").Append(F(RadToDeg(trim.Point.AlphaRad), 3))
                    .Append(" deg, elevator ").Append(F(100 * trim.Point.PitchLin, 2)).Append(" %, flyable: ").Append(YesNo(rootFlyable))
                    .Append(", out-of-range: ").Append(Ranges(solver.OutOfRange(altitude, trim.Point))).Append("; dry branch - ")
                    .Append(Status(rootFinite && dryBranch)).Append("; flyable - ").Append(Status(rootFinite && rootFlyable)).Append('\n');
            }
            else
            {
                gate.Fail("TrimLevelEquilibrium returned null at the dry MIL top-speed root");
                b.Append("- dry MIL root trim: none (TrimLevelEquilibrium returned null) - FAIL\n");
            }

            b.Append("- AB high top speed at ").Append(F(highTop.AltitudeM, 1)).Append(" m: Mach ").Append(F(abTopMach, 5))
                .Append("; dry MIL top Mach ").Append(F(rootMach, 5)).Append(" < AB top Mach ").Append(F(abTopMach, 5))
                .Append(" (margin ").Append(F(abTopMach - rootMach, 5)).Append(") - ").Append(Status(belowAb)).Append('\n');
        }
        else
        {
            b.Append("- dry MIL level top speed: none - FAIL\n");
            b.Append("- AB high top speed at ").Append(F(highTop.AltitudeM, 1)).Append(" m: Mach ").Append(F(abTopMach, 5)).Append('\n');
        }

        b.Append('\n');
        b.Append("| altitude m | Mach | TAS m/s | T_mil kN | T_req kN | dry Ps m/s | Ps floor m/s | trim status | branch | throttle | flyable | out-of-range | result |\n");
        b.Append("| ---: | ---: | ---: | ---: | ---: | ---: | ---: | --- | --- | ---: | --- | --- | --- |\n");
        int passed = 0;
        foreach (DryMilPsProbeSpec probe in spec.PsProbes)
        {
            double probeSound = solver.SpeedOfSoundMps(probe.AltitudeM);
            double probeSpeed = probe.Mach * probeSound;
            dual.Sample(probe.AltitudeM, probe.Mach, out _, out double mil, out _, out _, out _);
            PerformanceSolver.TrimEquilibrium? found = solver.TrimLevelEquilibrium(probe.AltitudeM, probeSpeed);
            string location = $"{F(probe.AltitudeM, 1)} m, Mach {F(probe.Mach, 3)}";
            if (found is not { } trim)
            {
                gate.Fail($"dry MIL Ps probe at {location}: TrimLevelEquilibrium returned null");
                b.Append("| ").Append(F(probe.AltitudeM, 1)).Append(" | ").Append(F(probe.Mach, 3))
                    .Append(" | ").Append(F(probeSpeed, 2)).Append(" | ").Append(F(mil / 1000.0, 3))
                    .Append(" | none | none | ").Append(F(probe.MinPsMps, 3)).Append(" | none | - | - | - | - | FAIL |\n");
                continue;
            }

            double psDry = (mil - trim.RequiredThrustN) * probeSpeed / weightN;
            bool finite = double.IsFinite(mil) && double.IsFinite(trim.RequiredThrustN) && double.IsFinite(psDry) &&
                double.IsFinite(trim.Throttle) && double.IsFinite(trim.Point.AlphaRad) && double.IsFinite(trim.Point.PitchLin);
            string branch = BranchLabel(definition, trim.Throttle);
            bool isTrimmed = trim.Status == PerformanceSolver.TrimStatus.Trimmed;
            bool dryBranch = branch == "dry";
            bool flyable = solver.Flyable(trim.Point);
            bool psOk = finite && psDry >= probe.MinPsMps;
            bool ok = finite && isTrimmed && dryBranch && flyable && psOk;
            if (!finite)
            {
                gate.Fail($"dry MIL Ps probe at {location}: non-finite value");
            }

            if (!isTrimmed)
            {
                gate.Fail($"dry MIL Ps probe at {location}: status {trim.Status}, expected Trimmed");
            }

            if (!dryBranch)
            {
                gate.Fail($"dry MIL Ps probe at {location}: throttle {F(trim.Throttle, 6)} is on branch {branch}, expected dry");
            }

            if (finite && !flyable)
            {
                gate.Fail($"dry MIL Ps probe at {location}: solved level trim is not flyable (alpha range or stick travel)");
            }

            if (!psOk)
            {
                gate.Fail($"dry MIL Ps probe at {location}: dry Ps {F(psDry, 4)} m/s below floor {F(probe.MinPsMps, 4)} m/s");
            }

            if (ok)
            {
                passed++;
            }

            b.Append("| ").Append(F(probe.AltitudeM, 1)).Append(" | ").Append(F(probe.Mach, 3)).Append(" | ").Append(F(probeSpeed, 2))
                .Append(" | ").Append(F(mil / 1000.0, 3)).Append(" | ").Append(F(trim.RequiredThrustN / 1000.0, 3)).Append(" | ")
                .Append(F(psDry, 3)).Append(" | ").Append(F(probe.MinPsMps, 3)).Append(" | ").Append(trim.Status).Append(" | ")
                .Append(branch).Append(" | ").Append(F(trim.Throttle, 5)).Append(" | ").Append(YesNo(flyable)).Append(" | ")
                .Append(Ranges(solver.OutOfRange(probe.AltitudeM, trim.Point))).Append(" | ").Append(Status(ok)).Append(" |\n");
        }

        b.Append('\n');
        b.Append("- dry Ps probes passing: ").Append(passed.ToString(CultureInfo.InvariantCulture)).Append('/')
            .Append(spec.PsProbes.Length.ToString(CultureInfo.InvariantCulture)).Append(" (each requires Trimmed dry level trim, flyable, finite dry Ps >= declared floor)\n");
        b.Append("- result: ").Append(Status(gate.Passed)).Append('\n');
        return b.ToString();
    }

    // ------------------------------------------------------------------------------------------------------------
    // Gate 9: smooth trim probes. Every declared level and turn probe must be non-null, Trimmed, within the residual
    // limit and on its declared dry/AB throttle branch. The gate additionally needs one passing dry probe and one
    // passing AB probe, so neither branch can silently fall out of the acceptance.
    // ------------------------------------------------------------------------------------------------------------
    private static string EvaluateTrimProbes(Gate gate, PerformanceSolver solver, AirframeDefinition definition,
        TrimSanitySpec spec)
    {
        var b = new StringBuilder();
        int levelCount = spec.LevelProbes.Length;
        int turnCount = spec.TurnProbes.Length;
        b.Append("- max residual: ").Append(Sci(spec.MaxResidual)).Append("; probes: ").Append(levelCount.ToString(CultureInfo.InvariantCulture))
            .Append(" level, ").Append(turnCount.ToString(CultureInfo.InvariantCulture)).Append(" turn\n");
        b.Append("- branch = dry when throttle <= u_mil, otherwise ab; each probe must match its declared branch\n");
        b.Append("- require non-null, status Trimmed, residual <= max_residual, required thrust == delivered thrust, delivered thrust == ThrustAtThrottle(throttle)\n\n");

        b.Append("| kind | altitude m | Mach | load factor | expected branch | status | branch | throttle | required N | delivered N | residual | alpha deg | elevator % | out-of-range | result |\n");
        b.Append("| --- | ---: | ---: | ---: | --- | --- | --- | ---: | ---: | ---: | ---: | ---: | ---: | --- | --- |\n");
        int passed = 0;
        int dryPass = 0;
        int abPass = 0;
        int index = 0;
        foreach (TrimProbeSpec probe in spec.LevelProbes)
        {
            index++;
            string name = $"level probe #{index} ({F(probe.AltitudeM, 1)} m, Mach {F(probe.Mach, 3)})";
            double sound = solver.SpeedOfSoundMps(probe.AltitudeM);
            double speed = probe.Mach * sound;
            PerformanceSolver.TrimEquilibrium? found = solver.TrimLevelEquilibrium(probe.AltitudeM, speed);
            EvaluateOneTrimProbe(gate, b, solver, definition, name, "level", probe, found, 1.0, spec.MaxResidual, ref passed, ref dryPass, ref abPass);
        }

        index = 0;
        foreach (TrimProbeSpec probe in spec.TurnProbes)
        {
            index++;
            string name = $"turn probe #{index} ({F(probe.AltitudeM, 1)} m, Mach {F(probe.Mach, 3)}, n {F(probe.LoadFactor ?? double.NaN, 2)})";
            double sound = solver.SpeedOfSoundMps(probe.AltitudeM);
            double speed = probe.Mach * sound;
            PerformanceSolver.TrimEquilibrium? found = solver.TrimTurnEquilibrium(probe.AltitudeM, speed, probe.LoadFactor ?? 1.0);
            EvaluateOneTrimProbe(gate, b, solver, definition, name, "turn", probe, found, probe.LoadFactor ?? 1.0, spec.MaxResidual, ref passed, ref dryPass, ref abPass);
        }

        if (levelCount + turnCount == 0)
        {
            gate.Fail("no trim probes declared; the gate needs at least one passing dry-branch probe and one passing AB-branch probe");
        }
        else
        {
            if (dryPass == 0)
            {
                gate.Fail("no trim probe passed on the dry branch; at least one declared dry-branch probe must be Trimmed");
            }

            if (abPass == 0)
            {
                gate.Fail("no trim probe passed on the AB branch; at least one declared AB-branch probe must be Trimmed");
            }
        }

        b.Append('\n');
        b.Append("- probes passing: ").Append(passed.ToString(CultureInfo.InvariantCulture)).Append('/')
            .Append((levelCount + turnCount).ToString(CultureInfo.InvariantCulture)).Append(" (dry: ")
            .Append(dryPass.ToString(CultureInfo.InvariantCulture)).Append(", ab: ").Append(abPass.ToString(CultureInfo.InvariantCulture))
            .Append("; at least one of each branch required)\n");
        b.Append("- result: ").Append(Status(gate.Passed)).Append('\n');
        return b.ToString();
    }

    private static void EvaluateOneTrimProbe(Gate gate, StringBuilder b, PerformanceSolver solver, AirframeDefinition definition,
        string name, string kind, TrimProbeSpec probe, PerformanceSolver.TrimEquilibrium? found, double loadFactor,
        double maxResidual, ref int passed, ref int dryPass, ref int abPass)
    {
        if (found is not { } trim)
        {
            gate.Fail($"{name}: {(kind == "level" ? "TrimLevelEquilibrium" : "TrimTurnEquilibrium")} returned null");
            b.Append("| ").Append(kind).Append(" | ").Append(F(probe.AltitudeM, 1)).Append(" | ").Append(F(probe.Mach, 3))
                .Append(" | ").Append(F(loadFactor, 2)).Append(" | ").Append(probe.Branch)
                .Append(" | none | - | - | - | - | - | - | - | - | FAIL |\n");
            return;
        }

        string branch = BranchLabel(definition, trim.Throttle);
        bool finite = double.IsFinite(trim.ResidualNorm) && double.IsFinite(trim.Throttle) &&
            double.IsFinite(trim.RequiredThrustN) && double.IsFinite(trim.DeliveredThrustN) &&
            double.IsFinite(trim.Point.AlphaRad) && double.IsFinite(trim.Point.PitchLin);
        bool isTrimmed = trim.Status == PerformanceSolver.TrimStatus.Trimmed;
        bool residualOk = double.IsFinite(trim.ResidualNorm) && trim.ResidualNorm <= maxResidual;
        bool branchOk = branch == probe.Branch;
        double thrustTolerance = ThrustMatchRelTol * Math.Max(1.0, Math.Abs(trim.RequiredThrustN));
        bool thrustOk = double.IsFinite(trim.RequiredThrustN) && double.IsFinite(trim.DeliveredThrustN) &&
            Math.Abs(trim.RequiredThrustN - trim.DeliveredThrustN) <= thrustTolerance;
        bool throttleOk = double.IsFinite(trim.Throttle) && trim.Throttle >= 0.0 && trim.Throttle <= 1.0;
        double cross = solver.ThrustAtThrottle(trim.AltitudeM, trim.Point.SpeedMps, trim.Throttle);
        bool crossOk = double.IsFinite(cross) && double.IsFinite(trim.DeliveredThrustN) &&
            Math.Abs(cross - trim.DeliveredThrustN) <= ThrustCrossCheckRelTol * Math.Max(1.0, Math.Abs(trim.DeliveredThrustN));
        bool ok = finite && isTrimmed && residualOk && branchOk && thrustOk && throttleOk && crossOk;
        if (!isTrimmed)
        {
            gate.Fail($"{name}: status {trim.Status}, expected Trimmed");
        }

        if (!residualOk)
        {
            gate.Fail($"{name}: residual {Sci(trim.ResidualNorm)} exceeds {Sci(maxResidual)}");
        }

        if (!finite)
        {
            gate.Fail($"{name}: non-finite value");
        }

        if (!branchOk)
        {
            gate.Fail($"{name}: throttle {F(trim.Throttle, 6)} is on branch {branch}, expected {probe.Branch}");
        }

        if (!throttleOk)
        {
            gate.Fail($"{name}: throttle {Raw(trim.Throttle)} outside [0, 1]");
        }

        if (!thrustOk)
        {
            gate.Fail($"{name}: required {F(trim.RequiredThrustN, 4)} N != delivered {F(trim.DeliveredThrustN, 4)} N");
        }

        if (!crossOk)
        {
            gate.Fail($"{name}: ThrustAtThrottle {F(cross, 4)} N != delivered {F(trim.DeliveredThrustN, 4)} N");
        }

        if (ok)
        {
            passed++;
            if (branch == "dry")
            {
                dryPass++;
            }
            else if (branch == "ab")
            {
                abPass++;
            }
        }

        b.Append("| ").Append(kind).Append(" | ").Append(F(probe.AltitudeM, 1)).Append(" | ").Append(F(probe.Mach, 3))
            .Append(" | ").Append(F(loadFactor, 2)).Append(" | ").Append(probe.Branch).Append(" | ").Append(trim.Status)
            .Append(" | ").Append(branch).Append(" | ").Append(F(trim.Throttle, 5)).Append(" | ").Append(F(trim.RequiredThrustN, 3))
            .Append(" | ").Append(F(trim.DeliveredThrustN, 3)).Append(" | ").Append(Sci(trim.ResidualNorm)).Append(" | ")
            .Append(F(RadToDeg(trim.Point.AlphaRad), 3)).Append(" | ").Append(F(100 * trim.Point.PitchLin, 2)).Append(" | ")
            .Append(Ranges(solver.OutOfRange(trim.AltitudeM, trim.Point))).Append(" | ").Append(Status(ok)).Append(" |\n");
    }

    // ------------------------------------------------------------------------------------------------------------
    // Gate 10: light-off gap evidence. The pure throttle inverse MapRequiredThrust and the delivered-thrust side
    // ThrustAtThrottle are cross-checked on and around the dry/AB joint at the gap probe:
    //   dry midpoint            -> Trimmed dry, throttle in (0, u_mil)
    //   T_mil                   -> Trimmed dry at u = u_mil
    //   midpoint(T_mil,T_min_ab)-> AfterburnerLightOffGap, projected to u_mil, delivered T_mil
    //   T_min_ab                -> AfterburnerLightOffGap, projected to u_mil, delivered T_mil
    //   next ulp above T_min_ab -> Trimmed AB, throttle > u_mil, delivered at that requirement
    //   T_ab_max                -> Trimmed at u = 1, delivered T_ab_max
    // with T_min_ab = T_mil + ab_min * (T_ab_max - T_mil).
    // ------------------------------------------------------------------------------------------------------------
    private static string EvaluateLightOffGap(Gate gate, PerformanceSolver solver, AirframeDefinition definition,
        GapProbeSpec probe)
    {
        var b = new StringBuilder();
        b.Append("- probe: altitude m ").Append(F(probe.AltitudeM, 2)).Append(", Mach ").Append(F(probe.Mach, 3)).Append('\n');
        double altitude = probe.AltitudeM;
        double sound = solver.SpeedOfSoundMps(altitude);
        double speed = probe.Mach * sound;
        b.Append("- probe TAS m/s: ").Append(F(speed, 3)).Append(" (a = ").Append(F(sound, 3)).Append(" m/s)\n");
        if (definition.DualRegimePropulsion is not { } dual)
        {
            gate.Fail("airframe has no dual-regime propulsion; the light-off gap cannot be evaluated");
            b.Append("- dual-regime propulsion: absent\n- result: FAIL\n");
            return b.ToString();
        }

        if (!dual.HasAfterburnerTables)
        {
            gate.Fail("military throttle is 1.0 (no afterburner tables); no light-off gap exists");
            b.Append("- dual-regime propulsion: dry only (u_mil = ").Append(Raw(dual.MilThrottle)).Append("); no light-off gap exists\n- result: FAIL\n");
            return b.ToString();
        }

        double uMil = dual.MilThrottle;
        double abMin = dual.AbMinFraction;
        if (!(abMin > 0.0 && abMin < 1.0))
        {
            gate.Fail($"continuous afterburner light-off required (0 < ab_min_fraction < 1); got {Raw(abMin)}");
            b.Append("- dual-regime propulsion: ab_min_fraction = ").Append(Raw(abMin))
                .Append("; the evidence rows require a continuous AB branch with a closed-right gap\n- result: FAIL\n");
            return b.ToString();
        }

        dual.Sample(altitude, probe.Mach, out double idle, out double mil, out _, out double abMax, out _);
        if (!(double.IsFinite(idle) && double.IsFinite(mil) && double.IsFinite(abMax)) || !(idle >= 0) || !(mil > idle) || !(abMax > mil))
        {
            gate.Fail("dual-regime thrust tables are not finite and ordered (0 <= idle < mil < abMax) at the probe");
            b.Append("- engine tables: invalid at the probe\n- result: FAIL\n");
            return b.ToString();
        }

        double tMinAb = mil + (abMin * (abMax - mil));
        double nextAboveMinAb = double.BitIncrement(tMinAb);
        double dryMidpoint = 0.5 * (idle + mil);
        double gapMidpoint = 0.5 * (mil + tMinAb);
        if (!(tMinAb > mil) || !(tMinAb < abMax) || !(nextAboveMinAb > tMinAb))
        {
            gate.Fail("T_min_ab = T_mil + ab_min * (T_ab_max - T_mil) is not strictly inside (T_mil, T_ab_max)");
            b.Append("- T_min_ab: invalid\n- result: FAIL\n");
            return b.ToString();
        }

        b.Append("- engine at probe: u_mil = ").Append(Raw(uMil)).Append(", ab_min_fraction = ").Append(Raw(abMin)).Append('\n');
        b.Append("- thrusts at probe N: T_idle = ").Append(F(idle, 4)).Append(", T_mil = ").Append(F(mil, 4))
            .Append(", T_min_ab = T_mil + ab_min * (T_ab_max - T_mil) = ").Append(F(tMinAb, 4))
            .Append(", T_ab_max = ").Append(F(abMax, 4)).Append('\n');
        b.Append("- boundary commands: T_mil -> u_mil (dry side); T_min_ab -> u_mil (gap, projected to dry side); next representable double above T_min_ab -> AB branch strictly above u_mil; T_ab_max -> u = 1\n");
        b.Append("- require status, throttle, branch and delivered thrust to match; cross-check DeliveredThrustN against ThrustAtThrottle(throttle); tolerances: match ")
            .Append(Sci(ThrustMatchRelTol, 0)).Append(" relative, cross-check ").Append(Sci(ThrustCrossCheckRelTol, 0)).Append(" relative\n\n");

        (string Name, double RequiredN, PerformanceSolver.TrimStatus ExpectedStatus, double ExpectedDeliveredN, bool DeliveredIsRequired,
            double? ExactThrottle, bool ExpectAb)[] cases =
        [
            ("dry_midpoint", dryMidpoint, PerformanceSolver.TrimStatus.Trimmed, dryMidpoint, true, null, false),
            ("t_mil", mil, PerformanceSolver.TrimStatus.Trimmed, mil, false, uMil, false),
            ("gap_midpoint", gapMidpoint, PerformanceSolver.TrimStatus.AfterburnerLightOffGap, mil, false, uMil, false),
            ("t_min_ab", tMinAb, PerformanceSolver.TrimStatus.AfterburnerLightOffGap, mil, false, uMil, false),
            ("t_min_ab_next_up", nextAboveMinAb, PerformanceSolver.TrimStatus.Trimmed, nextAboveMinAb, true, null, true),
            ("t_ab_max", abMax, PerformanceSolver.TrimStatus.Trimmed, abMax, false, 1.0, true),
        ];

        b.Append("| case | required N | expected status | status | throttle (round-trip) | delivered N | cross-check N | expected delivered | branch | result |\n");
        b.Append("| --- | ---: | --- | --- | ---: | ---: | ---: | --- | --- | --- |\n");
        int passed = 0;
        foreach ((string name, double requiredN, PerformanceSolver.TrimStatus expectedStatus, double expectedDeliveredN,
            bool deliveredIsRequired, double? exactThrottle, bool expectAb) in cases)
        {
            PerformanceSolver.TrimThrottle map = solver.MapRequiredThrust(altitude, speed, requiredN);
            double cross = solver.ThrustAtThrottle(altitude, speed, map.Throttle);
            var reasons = new List<string>();
            string prefix = $"{name}: ";
            if (map.Status != expectedStatus)
            {
                reasons.Add($"{prefix}status {map.Status}, expected {expectedStatus}");
            }

            bool finite = double.IsFinite(map.Throttle) && double.IsFinite(map.DeliveredThrustN) && double.IsFinite(cross);
            if (!finite)
            {
                reasons.Add($"{prefix}non-finite throttle or thrust");
            }

            if (!(map.Throttle >= 0.0 && map.Throttle <= 1.0))
            {
                reasons.Add($"{prefix}throttle {Raw(map.Throttle)} outside [0, 1]");
            }

            if (exactThrottle is { } exact && map.Throttle != exact)
            {
                reasons.Add($"{prefix}throttle {Raw(map.Throttle)} != expected command {Raw(exact)}");
            }

            bool isAb = map.Throttle > uMil;
            if (expectAb && !isAb)
            {
                reasons.Add($"{prefix}throttle {Raw(map.Throttle)} is not strictly above u_mil {Raw(uMil)} (expected AB branch)");
            }

            if (!expectAb && isAb)
            {
                reasons.Add($"{prefix}throttle {Raw(map.Throttle)} is above u_mil {Raw(uMil)} (expected dry side)");
            }

            double deliveredTolerance = ThrustMatchRelTol * Math.Max(1.0, Math.Abs(expectedDeliveredN));
            if (!(Math.Abs(map.DeliveredThrustN - expectedDeliveredN) <= deliveredTolerance))
            {
                reasons.Add($"{prefix}delivered {F(map.DeliveredThrustN, 4)} N is not within {F(deliveredTolerance, 4)} N of expected {F(expectedDeliveredN, 4)} N");
            }

            if (deliveredIsRequired)
            {
                double requiredTolerance = ThrustMatchRelTol * Math.Max(1.0, Math.Abs(requiredN));
                if (!(Math.Abs(map.DeliveredThrustN - requiredN) <= requiredTolerance))
                {
                    reasons.Add($"{prefix}delivered {F(map.DeliveredThrustN, 4)} N is not within {F(requiredTolerance, 4)} N of required {F(requiredN, 4)} N");
                }
            }

            if (Math.Abs(cross - map.DeliveredThrustN) > ThrustCrossCheckRelTol * Math.Max(1.0, Math.Abs(map.DeliveredThrustN)))
            {
                reasons.Add($"{prefix}ThrustAtThrottle {F(cross, 4)} N != DeliveredThrustN {F(map.DeliveredThrustN, 4)} N");
            }

            if (Math.Abs(cross - expectedDeliveredN) > deliveredTolerance)
            {
                reasons.Add($"{prefix}ThrustAtThrottle {F(cross, 4)} N is not within tolerance of expected {F(expectedDeliveredN, 4)} N");
            }

            if (expectedStatus == PerformanceSolver.TrimStatus.AfterburnerLightOffGap && !(requiredN > map.DeliveredThrustN))
            {
                reasons.Add($"{prefix}required {F(requiredN, 4)} N does not exceed delivered {F(map.DeliveredThrustN, 4)} N");
            }

            if (name == "t_min_ab_next_up" && !(map.DeliveredThrustN > mil))
            {
                reasons.Add($"{prefix}delivered {F(map.DeliveredThrustN, 4)} N is not strictly above T_mil {F(mil, 4)} N");
            }

            bool ok = reasons.Count == 0;
            foreach (string reason in reasons)
            {
                gate.Fail(reason);
            }

            if (ok)
            {
                passed++;
            }

            string expectedDelivered = deliveredIsRequired ? "required" : name switch
            {
                "t_ab_max" => "T_ab_max",
                _ => "T_mil",
            };
            b.Append("| ").Append(name).Append(" | ").Append(F(requiredN, 4)).Append(" | ").Append(expectedStatus).Append(" | ")
                .Append(map.Status).Append(" | ").Append(Raw(map.Throttle)).Append(" | ").Append(F(map.DeliveredThrustN, 4))
                .Append(" | ").Append(F(cross, 4)).Append(" | ").Append(expectedDelivered).Append(" | ")
                .Append(isAb ? "ab" : "dry").Append(" | ").Append(Status(ok)).Append(" |\n");
        }

        b.Append('\n');
        b.Append("- evidence rows passing: ").Append(passed.ToString(CultureInfo.InvariantCulture)).Append('/')
            .Append(cases.Length.ToString(CultureInfo.InvariantCulture)).Append('\n');
        b.Append("- result: ").Append(Status(gate.Passed)).Append('\n');
        return b.ToString();
    }

    // ------------------------------------------------------------------------------------------------------------
    // Helpers.
    // ------------------------------------------------------------------------------------------------------------
    private sealed class Gate
    {
        private readonly List<string> failures = [];

        internal Gate(string name) => Name = name;

        internal string Name { get; }
        internal bool Passed => failures.Count == 0;
        internal List<string> Failures => failures;
        internal void Fail(string reason) => failures.Add(reason);

        internal void Check(bool condition, string failure)
        {
            if (!condition)
            {
                failures.Add(failure);
            }
        }
    }

    private static string BranchLabel(AirframeDefinition definition, double throttle) =>
        definition.DualRegimePropulsion is { } prop
            ? throttle <= prop.MilThrottle ? "dry" : "ab"
            : "single-regime";

    private static string YesNo(bool value) => value ? "yes" : "no";

    private static string Status(bool passed) => passed ? "PASS" : "FAIL";

    private static string Ranges(AeroRanges ranges) => ranges == AeroRanges.None ? "None" : ranges.ToString().Replace(", ", "|", StringComparison.Ordinal);

    private static double RadToDeg(double radians) => radians * DegreesPerRadian;

    private static string F(double value, int decimals) =>
        value.ToString("F" + decimals.ToString(CultureInfo.InvariantCulture), CultureInfo.InvariantCulture);

    private static string Raw(double value) => value.ToString("R", CultureInfo.InvariantCulture);

    private static string Sci(double value, int decimals = 2) =>
        value.ToString("0." + new string('0', decimals) + "E+00", CultureInfo.InvariantCulture);

    private static string JoinMachs(double[] machs) =>
        machs.Length == 0 ? "none" : string.Join(", ", machs.Select(m => F(m, 3)));
}
