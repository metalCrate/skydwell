using System;
using System.Collections.Generic;
using System.Globalization;
using System.IO;
using System.Text.RegularExpressions;
using AircraftTuner.Model;
using YamlDotNet.Core;
using YamlDotNet.RepresentationModel;

namespace AircraftTuner.Spec;

/// <summary>Strict mapping reader that rejects unknown, duplicate and mistyped YAML keys.</summary>
internal sealed class SpecMapping
{
    private static readonly Regex IdentifierPattern = new("^[A-Za-z0-9][A-Za-z0-9_.-]*$", RegexOptions.CultureInvariant);
    private readonly Dictionary<string, YamlNode> values;
    private readonly string context;

    public SpecMapping(YamlNode node, string context)
    {
        this.context = context;
        if (node is not YamlMappingNode mapping)
        {
            throw new TuningSpecException($"{context} must be a mapping");
        }

        values = new Dictionary<string, YamlNode>(StringComparer.Ordinal);
        foreach (KeyValuePair<YamlNode, YamlNode> pair in mapping.Children)
        {
            if (pair.Key is not YamlScalarNode { Value: string key })
            {
                throw new TuningSpecException($"{context} has a non-scalar mapping key");
            }

            if (!values.TryAdd(key, pair.Value))
            {
                throw new TuningSpecException($"{context} has duplicate key '{key}'");
            }
        }
    }

    public string Context => context;

    public void RequireOnly(params string[] allowedKeys)
    {
        var allowed = new HashSet<string>(allowedKeys, StringComparer.Ordinal);
        foreach (string key in values.Keys)
        {
            if (!allowed.Contains(key))
            {
                throw new TuningSpecException($"unknown key '{key}' in {context}");
            }
        }
    }

    public bool Has(string key) => values.ContainsKey(key);

    public IReadOnlyList<string> Keys => new List<string>(values.Keys);

    public YamlNode RequireNode(string key)
    {
        if (!values.TryGetValue(key, out YamlNode? node))
        {
            throw new TuningSpecException($"{context}: missing required key '{key}'");
        }

        return node;
    }

    public string RequireString(string key)
    {
        if (!values.TryGetValue(key, out YamlNode? node))
        {
            throw new TuningSpecException($"{context}: missing required key '{key}'");
        }

        if (node is not YamlScalarNode { Value: string text })
        {
            throw new TuningSpecException($"{context}: key '{key}' must be a scalar string");
        }

        return text;
    }

    public string RequireNonEmptyString(string key)
    {
        string value = RequireString(key);
        if (string.IsNullOrWhiteSpace(value))
        {
            throw new TuningSpecException($"{context}: '{key}' must be a non-empty string");
        }

        return value;
    }

    public string RequireIdentifier(string key)
    {
        string value = RequireNonEmptyString(key);
        if (!IdentifierPattern.IsMatch(value))
        {
            throw new TuningSpecException($"{context}: '{key}' value '{value}' must match [A-Za-z0-9][A-Za-z0-9_.-]*");
        }

        return value;
    }

    public string OptionalString(string key, string fallback) => Has(key) ? RequireString(key) : fallback;

    public double RequireDouble(string key)
    {
        if (!values.TryGetValue(key, out YamlNode? node))
        {
            throw new TuningSpecException($"{context}: missing required key '{key}'");
        }

        if (node is not YamlScalarNode { Value: string text } ||
            !double.TryParse(text, NumberStyles.Float, CultureInfo.InvariantCulture, out double value) ||
            !double.IsFinite(value))
        {
            throw new TuningSpecException($"{context}: key '{key}' must be a finite number");
        }

        return value;
    }

    public double OptionalDouble(string key, double fallback) => Has(key) ? RequireDouble(key) : fallback;

    public double? OptionalNullableDouble(string key) => Has(key) ? RequireDouble(key) : null;

    public int RequireInt(string key)
    {
        if (!values.TryGetValue(key, out YamlNode? node))
        {
            throw new TuningSpecException($"{context}: missing required key '{key}'");
        }

        if (node is not YamlScalarNode { Value: string text } ||
            !int.TryParse(text, NumberStyles.AllowLeadingSign, CultureInfo.InvariantCulture, out int value))
        {
            throw new TuningSpecException($"{context}: key '{key}' must be an integer");
        }

        return value;
    }

    public int OptionalInt(string key, int fallback) => Has(key) ? RequireInt(key) : fallback;

    public ulong RequireULong(string key)
    {
        if (!values.TryGetValue(key, out YamlNode? node))
        {
            throw new TuningSpecException($"{context}: missing required key '{key}'");
        }

        if (node is not YamlScalarNode { Value: string text } ||
            !ulong.TryParse(text, NumberStyles.None, CultureInfo.InvariantCulture, out ulong value))
        {
            throw new TuningSpecException($"{context}: key '{key}' must be an unsigned integer");
        }

        return value;
    }

    public IReadOnlyList<SpecMapping> RequireMappingSequence(string key)
    {
        if (RequireNode(key) is not YamlSequenceNode sequence)
        {
            throw new TuningSpecException($"{context}: key '{key}' must be a sequence");
        }

        var items = new List<SpecMapping>(sequence.Children.Count);
        for (int index = 0; index < sequence.Children.Count; index++)
        {
            items.Add(new SpecMapping(sequence.Children[index], $"{context}.{key}[{index}]"));
        }

        return items;
    }

    public IReadOnlyList<string> RequireStringSequence(string key)
    {
        if (RequireNode(key) is not YamlSequenceNode sequence)
        {
            throw new TuningSpecException($"{context}: key '{key}' must be a sequence");
        }

        var items = new List<string>(sequence.Children.Count);
        for (int index = 0; index < sequence.Children.Count; index++)
        {
            if (sequence.Children[index] is not YamlScalarNode { Value: string text } || string.IsNullOrWhiteSpace(text))
            {
                throw new TuningSpecException($"{context}.{key}[{index}] must be a non-empty string");
            }

            items.Add(text);
        }

        return items;
    }
}

internal static class YamlStrictLoader
{
    private const int MaxSpecCharacters = 1024 * 1024;

    public static YamlMappingNode LoadRootMapping(string specPath)
    {
        string yaml;
        try
        {
            var info = new FileInfo(specPath);
            if (!info.Exists)
            {
                throw new TuningSpecException($"tuning spec not found: {specPath}");
            }

            if (info.Length > MaxSpecCharacters)
            {
                throw new TuningSpecException($"tuning spec '{specPath}' exceeds {MaxSpecCharacters} characters");
            }

            yaml = File.ReadAllText(specPath);
        }
        catch (IOException error)
        {
            throw new TuningSpecException($"cannot read tuning spec '{specPath}': {error.Message}", error);
        }
        catch (UnauthorizedAccessException error)
        {
            throw new TuningSpecException($"cannot read tuning spec '{specPath}': {error.Message}", error);
        }

        try
        {
            var stream = new YamlStream();
            stream.Load(new StringReader(yaml));
            if (stream.Documents.Count != 1)
            {
                throw new TuningSpecException($"tuning spec '{specPath}' must contain exactly one YAML document");
            }

            return stream.Documents[0].RootNode as YamlMappingNode
                ?? throw new TuningSpecException($"tuning spec '{specPath}' must have a mapping at the document root");
        }
        catch (YamlException error)
        {
            throw new TuningSpecException($"tuning spec '{specPath}' is not valid YAML: {error.Message}", error);
        }
        catch (ArgumentException error)
        {
            throw new TuningSpecException($"tuning spec '{specPath}' has duplicate or invalid mapping keys: {error.Message}", error);
        }
    }
}
