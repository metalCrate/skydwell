using System;
using System.Collections.Generic;
using System.Globalization;
using System.IO;
using System.Security.Cryptography;
using System.Text;
using AircraftTuner.Model;
using SimCli;
using SimCore;

namespace AircraftTuner.Engine;

/// <summary>A candidate asset built entirely in memory and baked through the real ConfigBaker/SimDef path.</summary>
public sealed record CandidateAsset(
    string YamlText,
    byte[] PackBytes,
    SimDefSet Set,
    AirframeDefinition Definition,
    IReadOnlyDictionary<string, double> ParameterValues,
    bool IsDefaultControl);

/// <summary>Frozen baseline inputs and their validated identities.</summary>
public sealed class BaselineAssets
{
    internal BaselineAssets(
        TuningSpec spec,
        string rawAirframeYaml,
        byte[] rawAirframePack,
        byte[] rawAtmospherePack,
        AirframeDefinition definition,
        string airframeYamlSha256,
        string airframePackSha256,
        string atmospherePackSha256)
    {
        Spec = spec;
        RawAirframeYaml = rawAirframeYaml;
        RawAirframePack = rawAirframePack;
        RawAtmospherePack = rawAtmospherePack;
        Definition = definition;
        AirframeYamlSha256 = airframeYamlSha256;
        AirframePackSha256 = airframePackSha256;
        AtmospherePackSha256 = atmospherePackSha256;
    }

    public TuningSpec Spec { get; }

    public string RawAirframeYaml { get; }

    public byte[] RawAirframePack { get; }

    public byte[] RawAtmospherePack { get; }

    public AirframeDefinition Definition { get; }

    public string AirframeYamlSha256 { get; }

    public string AirframePackSha256 { get; }

    public string AtmospherePackSha256 { get; }

    /// <summary>Loads an immutable pack set containing exactly the candidate airframe and frozen atmosphere.</summary>
    public SimDefSet LoadSet(byte[] airframePack)
    {
        var packs = new Dictionary<string, ReadOnlyMemory<byte>>(StringComparer.Ordinal)
        {
            [Spec.Aircraft.AirframeKey] = airframePack,
            [Spec.Aircraft.AtmosphereKey] = RawAtmospherePack,
        };
        SimDefSet set = SimDef.Load(packs);
        if (!set.Airframes.ContainsKey(SimDef.NormalizePackPath(Spec.Aircraft.AirframeKey)))
        {
            throw new InvalidDataException($"baked pack set does not contain airframe key '{Spec.Aircraft.AirframeKey}'");
        }

        if (!set.Atmospheres.ContainsKey(SimDef.NormalizePackPath(Spec.Aircraft.AtmosphereKey)))
        {
            throw new InvalidDataException($"baked pack set does not contain atmosphere key '{Spec.Aircraft.AtmosphereKey}'");
        }

        return set;
    }
}

/// <summary>Loads and validates the frozen baseline assets; also used to compute spec authoring identities.</summary>
public static class BaselineLoader
{
    private const int MaxAssetCharacters = 1024 * 1024;

    public static BaselineAssets Load(TuningSpec spec)
    {
        string rawAirframe = ReadBoundedAsset(spec.Aircraft.AirframeYaml, "aircraft.airframe_yaml");
        string rawAtmosphere = ReadBoundedAsset(spec.Aircraft.AtmosphereYaml, "aircraft.atmosphere_yaml");
        byte[] rawAirframeBytes = File.ReadAllBytes(spec.Aircraft.AirframeYaml);
        byte[] rawAtmosphereBytes = File.ReadAllBytes(spec.Aircraft.AtmosphereYaml);
        string airframeYamlSha = Hex(SHA256.HashData(rawAirframeBytes));
        string atmosphereYamlSha = Hex(SHA256.HashData(rawAtmosphereBytes));
        _ = atmosphereYamlSha;
        string? mismatch = null;
        if (!string.Equals(airframeYamlSha, spec.Baseline.AirframeYamlSha256, StringComparison.Ordinal))
        {
            mismatch = $"baseline.airframe_yaml_sha256 mismatch: spec {spec.Baseline.AirframeYamlSha256}, actual {airframeYamlSha}";
        }

        byte[] airframePack;
        byte[] atmospherePack;
        try
        {
            airframePack = ConfigBaker.Bake(rawAirframe, spec.Aircraft.ConfigRoot);
            atmospherePack = ConfigBaker.Bake(rawAtmosphere, spec.Aircraft.ConfigRoot);
        }
        catch (Exception error) when (error is InvalidDataException or ArgumentException or IOException or YamlDotNet.Core.YamlException)
        {
            throw new TuningSpecException($"raw authored assets failed ConfigBaker.Bake: {error.Message}", error);
        }

        string airframePackSha = Hex(SHA256.HashData(airframePack));
        string atmospherePackSha = Hex(SHA256.HashData(atmospherePack));
        if (mismatch is not null)
        {
            throw new TuningSpecException(mismatch + "; run bake-identity to refresh baseline hashes after a reviewed asset change");
        }

        if (!string.Equals(airframePackSha, spec.Baseline.AirframePackSha256, StringComparison.Ordinal))
        {
            throw new TuningSpecException(
                $"baseline.airframe_pack_sha256 mismatch: spec {spec.Baseline.AirframePackSha256}, actual {airframePackSha}; run bake-identity to refresh after a reviewed asset change");
        }

        if (!string.Equals(atmospherePackSha, spec.Baseline.AtmospherePackSha256, StringComparison.Ordinal))
        {
            throw new TuningSpecException(
                $"baseline.atmosphere_pack_sha256 mismatch: spec {spec.Baseline.AtmospherePackSha256}, actual {atmospherePackSha}; run bake-identity to refresh after a reviewed asset change");
        }

        SimDefSet set;
        try
        {
            set = SimDef.Load(new Dictionary<string, ReadOnlyMemory<byte>>(StringComparer.Ordinal)
            {
                [spec.Aircraft.AirframeKey] = airframePack,
                [spec.Aircraft.AtmosphereKey] = atmospherePack,
            });
        }
        catch (Exception error) when (error is InvalidDataException or ArgumentException)
        {
            throw new TuningSpecException($"baked baseline packs failed SimDef.Load: {error.Message}", error);
        }

        string airframeKey = SimDef.NormalizePackPath(spec.Aircraft.AirframeKey);
        if (!set.Airframes.TryGetValue(airframeKey, out AirframeDefinition? definition))
        {
            throw new TuningSpecException($"aircraft.airframe_key '{spec.Aircraft.AirframeKey}' is not present in the baked baseline pack set");
        }

        if (!set.Atmospheres.ContainsKey(SimDef.NormalizePackPath(spec.Aircraft.AtmosphereKey)))
        {
            throw new TuningSpecException($"aircraft.atmosphere_key '{spec.Aircraft.AtmosphereKey}' is not present in the baked baseline pack set");
        }

        if (definition.Fuel is null)
        {
            double authoredMass = definition.MassKg;
            double tolerance = 1e-9 * Math.Max(1.0, Math.Abs(authoredMass));
            if (!double.IsFinite(spec.Aircraft.GrossMassKg) || Math.Abs(spec.Aircraft.GrossMassKg - authoredMass) > tolerance)
            {
                throw new TuningSpecException(
                    $"aircraft.gross_mass_kg ({Format(spec.Aircraft.GrossMassKg)}) must match the baked fixed-mass airframe's authored mass_kg ({Format(authoredMass)}); set it to the authored mass or use a fueled airframe whose gross mass is supplied by the spec");
            }
        }

        return new BaselineAssets(spec, rawAirframe, airframePack, atmospherePack, definition, airframeYamlSha, airframePackSha, atmospherePackSha);
    }

    /// <summary>Computes the identity triple without requiring a spec, for authoring new profiles.</summary>
    public static (string AirframeYamlSha256, string AirframePackSha256, string AtmospherePackSha256) ComputeIdentity(
        string airframeYamlPath,
        string atmosphereYamlPath,
        string configRoot)
    {
        string airframeYaml = Path.GetFullPath(airframeYamlPath);
        string atmosphereYaml = Path.GetFullPath(atmosphereYamlPath);
        string root = Path.GetFullPath(configRoot);
        string rawAirframe = ReadBoundedAsset(airframeYaml, "airframe_yaml");
        string rawAtmosphere = ReadBoundedAsset(atmosphereYaml, "atmosphere_yaml");
        string yamlSha = Hex(SHA256.HashData(File.ReadAllBytes(airframeYaml)));
        byte[] airframePack = ConfigBaker.Bake(rawAirframe, root);
        byte[] atmospherePack = ConfigBaker.Bake(rawAtmosphere, root);
        return (yamlSha, Hex(SHA256.HashData(airframePack)), Hex(SHA256.HashData(atmospherePack)));
    }

    private static string ReadBoundedAsset(string path, string label)
    {
        try
        {
            var info = new FileInfo(path);
            if (!info.Exists)
            {
                throw new TuningSpecException($"{label} not found: {path}");
            }

            if (info.Length > MaxAssetCharacters)
            {
                throw new TuningSpecException($"{label} '{path}' exceeds {MaxAssetCharacters} characters");
            }

            return File.ReadAllText(path, Encoding.UTF8);
        }
        catch (IOException error)
        {
            throw new TuningSpecException($"cannot read {label} '{path}': {error.Message}", error);
        }
        catch (UnauthorizedAccessException error)
        {
            throw new TuningSpecException($"cannot read {label} '{path}': {error.Message}", error);
        }
    }

    private static string Hex(byte[] hash) => Convert.ToHexString(hash).ToLowerInvariant();

    internal static string Format(double value) => value.ToString("R", CultureInfo.InvariantCulture);
}
