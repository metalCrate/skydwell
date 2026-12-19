using System;
using System.Globalization;
using System.IO;
using System.Text;

namespace RadarFitter.Tests;

/// <summary>Locates real repository inputs from the test output directory.</summary>
internal static class TestPaths
{
    public static string RepoRoot { get; } = FindRepoRoot();

    public static string ColdWarRadarYaml => Path.Combine(RepoRoot, "configs", "reference", "cold-war", "mprf-fighter-radar.yaml");

    public static string ConfigRoot => Path.Combine(RepoRoot, "configs");

    public static string SampleSpec => Path.Combine(RepoRoot, "calibration", "tools", "RadarFitter", "Samples", "cold-war-mprf-sample.fit.yaml");

    public static string ToYamlPath(string path) => path.Replace('\\', '/');

    private static string FindRepoRoot()
    {
        DirectoryInfo? directory = new(AppContext.BaseDirectory);
        while (directory is not null)
        {
            if (File.Exists(Path.Combine(directory.FullName, "Skydwell.sln")))
            {
                return directory.FullName;
            }

            directory = directory.Parent;
        }

        throw new InvalidOperationException("Could not locate the repository root (Skydwell.sln) above " + AppContext.BaseDirectory);
    }
}

/// <summary>A unique scratch directory outside the repository; removed on dispose.</summary>
internal sealed class TempDirectory : IDisposable
{
    public TempDirectory()
    {
        Path = System.IO.Path.Combine(System.IO.Path.GetTempPath(), "RadarFitterTests", Guid.NewGuid().ToString("N", CultureInfo.InvariantCulture));
        Directory.CreateDirectory(Path);
    }

    public string Path { get; }

    public string Combine(params string[] parts) => System.IO.Path.Combine([Path, .. parts]);

    public string Write(string relativePath, string content)
    {
        string full = Combine(relativePath.Split('/'));
        string? parent = System.IO.Path.GetDirectoryName(full);
        if (!string.IsNullOrEmpty(parent))
        {
            Directory.CreateDirectory(parent);
        }

        File.WriteAllText(full, content, new UTF8Encoding(encoderShouldEmitUTF8Identifier: false));
        return full;
    }

    public void Dispose()
    {
        try
        {
            if (Directory.Exists(Path))
            {
                Directory.Delete(Path, recursive: true);
            }
        }
        catch (IOException)
        {
            // Best-effort cleanup of a scratch directory only.
        }
        catch (UnauthorizedAccessException)
        {
            // Best-effort cleanup of a scratch directory only.
        }
    }
}

/// <summary>In-process CLI invocation and synthetic fit-spec builders.</summary>
internal static class Cli
{
    public static (int ExitCode, string Stdout, string Stderr) Run(params string[] args)
    {
        var stdout = new StringWriter(CultureInfo.InvariantCulture);
        var stderr = new StringWriter(CultureInfo.InvariantCulture);
        int exitCode = Program.Run(args, stdout, stderr);
        return (exitCode, stdout.ToString(), stderr.ToString());
    }
}

/// <summary>
/// Small fit specs against the real Cold War reference radar. They are intentionally tiny so
/// optimizer and CLI tests stay fast; the shipped sample spec is the broad end-to-end case.
/// </summary>
internal static class MiniSpecs
{
    private static string RadarYaml => TestPaths.ToYamlPath(TestPaths.ColdWarRadarYaml);

    private static string ConfigRoot => TestPaths.ToYamlPath(TestPaths.ConfigRoot);

    public static string Detection(double expectedRangeM, double toleranceM = 1500.0, int trials = 20, int maxEvaluations = 60, int restarts = 1, string method = "hybrid")
    {
        return $$"""
            radar_yaml: {{RadarYaml}}
            config_root: {{ConfigRoot}}
            seed: 123456789
            trials: {{trials.ToString(CultureInfo.InvariantCulture)}}
            optimizer:
              method: {{method}}
              max_evaluations: {{maxEvaluations.ToString(CultureInfo.InvariantCulture)}}
              restarts: {{restarts.ToString(CultureInfo.InvariantCulture)}}
              tolerance: 1.0e-4
            parameters:
              - path: waveform.system_loss_lin
                min: 1.2
                max: 6.0
                scale: linear
              - path: receiver.noise_figure_lin
                min: 1.6
                max: 8.0
                scale: linear
            anchors:
              - id: look-up-detection
                kind: detection_range
                radar_mode: rws
                geometry: look_up
                radar_alt_m: 6000.0
                target_alt_m: 9000.0
                target_rcs_m2: 5.0
                target_speed_mps: 250.0
                target_aspect_deg: 0.0
                swerling_case: 1
                target_pd: 0.50
                expected_range_m: {{expectedRangeM.ToString("R", CultureInfo.InvariantCulture)}}
                range_min_m: 5000.0
                range_max_m: 150000.0
                tolerance_m: {{toleranceM.ToString("R", CultureInfo.InvariantCulture)}}
                weight: 1.0
            """;
    }

    /// <summary>Single tunable (system loss) detection spec used by CLI/determinism tests.</summary>
    public static string SingleParameterDetection(double expectedRangeM, int trials = 16, int maxEvaluations = 36, int restarts = 1)
    {
        return $$"""
            radar_yaml: {{RadarYaml}}
            config_root: {{ConfigRoot}}
            seed: 987654321
            trials: {{trials.ToString(CultureInfo.InvariantCulture)}}
            optimizer:
              method: hybrid
              max_evaluations: {{maxEvaluations.ToString(CultureInfo.InvariantCulture)}}
              restarts: {{restarts.ToString(CultureInfo.InvariantCulture)}}
              tolerance: 1.0e-4
            parameters:
              - path: waveform.system_loss_lin
                min: 1.2
                max: 6.0
                scale: linear
            anchors:
              - id: look-up-detection
                kind: detection_range
                radar_mode: rws
                geometry: look_up
                radar_alt_m: 6000.0
                target_alt_m: 9000.0
                target_rcs_m2: 5.0
                target_speed_mps: 250.0
                target_aspect_deg: 0.0
                swerling_case: 1
                target_pd: 0.50
                expected_range_m: {{expectedRangeM.ToString("R", CultureInfo.InvariantCulture)}}
                range_min_m: 5000.0
                range_max_m: 150000.0
                tolerance_m: 1500.0
                weight: 1.0
            """;
    }

    /// <summary>One-parameter detection spec, used for hardware-freeze and bounds tests.</summary>
    public static string OneParameter(string path, double min, double max, string scale = "linear", string? radarYaml = null, string? configRoot = null)
    {
        return $$"""
            radar_yaml: {{(radarYaml is null ? RadarYaml : TestPaths.ToYamlPath(radarYaml))}}
            config_root: {{(configRoot is null ? ConfigRoot : TestPaths.ToYamlPath(configRoot))}}
            seed: 123456789
            trials: 20
            optimizer:
              method: hybrid
              max_evaluations: 40
              restarts: 1
              tolerance: 1.0e-4
            parameters:
              - path: {{path}}
                min: {{min.ToString("R", CultureInfo.InvariantCulture)}}
                max: {{max.ToString("R", CultureInfo.InvariantCulture)}}
                scale: {{scale}}
            anchors:
              - id: look-up-detection
                kind: detection_range
                radar_mode: rws
                geometry: look_up
                radar_alt_m: 6000.0
                target_alt_m: 9000.0
                target_rcs_m2: 5.0
                target_speed_mps: 250.0
                target_aspect_deg: 0.0
                swerling_case: 1
                target_pd: 0.50
                expected_range_m: 74080.0
                range_min_m: 5000.0
                range_max_m: 150000.0
                tolerance_m: 1500.0
                weight: 1.0
            """;
    }
}
