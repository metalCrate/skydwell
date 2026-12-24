using System.Text.RegularExpressions;
using SimCli;
using SimCore;

namespace IirViewer;

/// <summary>
/// Loads the repository's canonical F-16A supersonic airframe, R-74M2 ordnance, and
/// standard-atmosphere YAML configs and bakes them at runtime through SimCli.ConfigBaker.
/// Only the spectral flare and diagnostic DIRCM pod remain viewer-owned synthetic fixtures.
/// Nothing here modifies any production config or SimCore/SimCli source file.
/// </summary>
internal static class ViewerAssets
{
    public const string AtmosphereAssetKey = "air.simdef";
    public const string AirframeAssetKey = "f16a_supersonic.simdef";
    public const string MissileAssetKey = "r74m2.simdef";
    public const string FlareAssetKey = "spectral.simdef";
    public const string PodAssetKey = "pod.simdef";
    public const string DircmAssetKey = "dircm.simdef";

    private const string AtmosphereRelPath = "configs/standard-atmosphere.yaml";
    private const string AirframeRelPath = "calibration/f16a_supersonic/generated/f16a_supersonic.yaml";
    private const string MissileRelPath = "configs/ordnance/r74m2.yaml";

    private const string AtmosphereBundledRelPath = "configs/standard-atmosphere.yaml";
    private const string AirframeBundledRelPath = "configs/f16a_supersonic.yaml";
    private const string MissileBundledRelPath = "configs/r74m2.yaml";

    private static readonly Regex CapabilityPresetLineRegex = new(
        @"^(?<indent>[ \t]*)capability_preset\s*:.*$",
        RegexOptions.Multiline | RegexOptions.Compiled);

    private const string SpectralFlareYaml = """
        role: ballistic
        kind: flare
        mass_kg: 0.25
        caliber_m: 0.05
        dispersion_rad: 0.01
        cd_curve:
          - [0.0, 0.6]
          - [1.0, 0.7]
          - [3.0, 0.9]
        decoy:
          bloom_time_s: 0.2
          bloom_area_multiplier: 4.0
          burn_time_s: 4.5
          peak_intensity: 1.0
        flare_thermal:
          rise_time_s: 0.08
          burn_time_s: 4.5
          min_mass_fraction: 0.35
          thruster_force_n: 80.0
          thruster_burn_s: 0.8
          uvc_peak_wsr: 0
          near_uv_peak_wsr: 0
          swir_peak_wsr: 400.0
          mwir_cont_peak_wsr: 246.0
          mwir_plume_peak_wsr: 0.0
          lwir_peak_wsr: 100.0
        """;

    // Viewer-owned firing platform for the DIRCM scenario. It is a real SimWorld ordnance entity
    // with a real DIRCM mount; the beam still comes from DircmKernel through SimWorld.
    private const string DircmPodYaml = """
        role: ordnance
        launch_mass_kg: 10.0
        inertia_kgm2: [0.05, 1.0]
        reference:
          area_m2: 0.01
          length_m: 0.5
        aero:
          cx_k_lin: 1.0
          dist_from_cm_to_stab_m: 0.1
          wdk_lin: [0.05, 0.1, 0.1]
          drag_curve:
            - [0.0, 0.3]
            - [1.0, 0.4]
            - [3.0, 0.5]
        sensor_mounts:
          - kind: dircm
            asset: dircm.simdef
            offset_body_m: [0.0, 0.0, 0.0]
            mount_to_body: [0.0, 0.0, 1.0, 0.0]
        """;

    private const string DircmYaml = """
        role: dircm
        kind: laser
        emission_bands: [mwir_cont]
        power_w: 1000.0
        jitter_sigma_rad: 0.0
        divergence_rad: 0.01
        max_slew_rate_radps: 20.0
        modulation_frequency_hz: 0.0
        """;

    private static readonly Dictionary<int, SimDefSet> Cache = new();

    public static string AtmosphereSourcePath { get; private set; } = string.Empty;
    public static string AirframeSourcePath { get; private set; } = string.Empty;
    public static string MissileSourcePath { get; private set; } = string.Empty;

    public static SimDefSet Load(IirCapabilityFlags caps)
    {
        int key = (int)caps;
        lock (Cache)
        {
            if (Cache.TryGetValue(key, out SimDefSet? cached))
            {
                return cached;
            }

            string atmospherePath = ResolveConfigPath(AtmosphereRelPath, AtmosphereBundledRelPath);
            string airframePath = ResolveConfigPath(AirframeRelPath, AirframeBundledRelPath);
            string missilePath = ResolveConfigPath(MissileRelPath, MissileBundledRelPath);

            AtmosphereSourcePath = atmospherePath;
            AirframeSourcePath = airframePath;
            MissileSourcePath = missilePath;

            string atmosphereYaml = File.ReadAllText(atmospherePath);
            string airframeYaml = File.ReadAllText(airframePath);
            string missileYaml = ApplyCapabilityOverride(File.ReadAllText(missilePath), caps);

            SimDefSet loaded = SimDef.Load(new Dictionary<string, ReadOnlyMemory<byte>>
            {
                [AtmosphereAssetKey] = ConfigBaker.Bake(atmosphereYaml),
                [AirframeAssetKey] = ConfigBaker.Bake(airframeYaml),
                [MissileAssetKey] = ConfigBaker.Bake(missileYaml),
                [FlareAssetKey] = ConfigBaker.Bake(SpectralFlareYaml),
                [PodAssetKey] = ConfigBaker.Bake(DircmPodYaml),
                [DircmAssetKey] = ConfigBaker.Bake(DircmYaml),
            });
            Cache.Add(key, loaded);
            return loaded;
        }
    }

    private static string ResolveConfigPath(string repoRelativePath, string bundledRelativePath)
    {
        string cwdCandidate = Path.Combine(Directory.GetCurrentDirectory(), repoRelativePath.Replace('/', Path.DirectorySeparatorChar));
        if (File.Exists(cwdCandidate))
        {
            return Path.GetFullPath(cwdCandidate);
        }

        string? dir = AppContext.BaseDirectory;
        for (int depth = 0; depth < 6 && !string.IsNullOrEmpty(dir); depth++)
        {
            string repoCandidate = Path.Combine(dir, repoRelativePath.Replace('/', Path.DirectorySeparatorChar));
            if (File.Exists(repoCandidate))
            {
                return Path.GetFullPath(repoCandidate);
            }

            dir = Directory.GetParent(dir)?.FullName;
        }

        string bundledCandidate = Path.Combine(AppContext.BaseDirectory, bundledRelativePath.Replace('/', Path.DirectorySeparatorChar));
        if (File.Exists(bundledCandidate))
        {
            return Path.GetFullPath(bundledCandidate);
        }

        throw new FileNotFoundException(
            $"Could not locate required Skydwell config '{repoRelativePath}' (or bundled '{bundledRelativePath}').");
    }

    private static string ApplyCapabilityOverride(string missileYaml, IirCapabilityFlags caps)
    {
        string capabilityList = caps == IirCapabilityFlags.None
            ? "[none]"
            : "[" + string.Join(", ", NamesFor(caps)) + "]";

        Match match = CapabilityPresetLineRegex.Match(missileYaml);
        if (!match.Success)
        {
            throw new InvalidDataException(
                "Expected 'ir_seeker.capability_preset' line in r74m2.yaml when applying in-memory IIR capability override.");
        }

        string indent = match.Groups["indent"].Value;
        return CapabilityPresetLineRegex.Replace(
            missileYaml,
            $"{indent}iir_capabilities: {capabilityList}",
            count: 1);
    }

    private static IEnumerable<string> NamesFor(IirCapabilityFlags caps)
    {
        if ((caps & IirCapabilityFlags.LocalBackgroundFilter) != 0) yield return "local_background_filter";
        if ((caps & IirCapabilityFlags.AgcIntegrationControl) != 0) yield return "agc_integration_control";
        if ((caps & IirCapabilityFlags.SilhouetteNcc) != 0) yield return "silhouette_ncc";
        if ((caps & IirCapabilityFlags.MultiBlobPersistence) != 0) yield return "multi_blob_persistence";
        if ((caps & IirCapabilityFlags.OpticalExpansionTgo) != 0) yield return "optical_expansion_tgo";
        if ((caps & IirCapabilityFlags.InsTerminalCoast) != 0) yield return "ins_terminal_coast";
        if ((caps & IirCapabilityFlags.DualBandSpectralGate) != 0) yield return "dual_band_spectral_gate";
    }
}
