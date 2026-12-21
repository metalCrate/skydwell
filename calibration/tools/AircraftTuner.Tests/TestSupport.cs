using System;
using System.Collections.Generic;
using System.Diagnostics;
using System.IO;
using System.Linq;
using System.Security.Cryptography;
using System.Text;
using AircraftTuner.Engine;
using AircraftTuner.Model;

namespace AircraftTuner.Tests;

internal static class TestSupport
{
    public static readonly Lazy<string> RepositoryRoot = new(FindRepositoryRoot);
    public static readonly Lazy<TuningSession> F16Session = new(() => TuningSession.Load(F16Spec, RepositoryRoot.Value));
    public static readonly Lazy<TuningRunResult> F16Run = new(() => F16Session.Value.RunTune(workersOverride: 1));
    public static readonly Lazy<TuningSession> SyntheticSession = new(() => TuningSession.Load(SyntheticSpec, RepositoryRoot.Value));
    public static readonly Lazy<TuningRunResult> SyntheticRun = new(() => SyntheticSession.Value.RunTune(workersOverride: 2));

    public static string Root => RepositoryRoot.Value;

    public static string F16Spec => Path.Combine(Root, "calibration", "tools", "AircraftTuner", "Samples", "f16-generic-fbw.tune.yaml");

    public static string SyntheticSpec => Path.Combine(Root, "calibration", "tools", "AircraftTuner", "Samples", "synthetic-generic-fbw.tune.yaml");

    public static string TunerDirectory => Path.Combine(Root, "calibration", "tools", "AircraftTuner");

    public static string RepoRelative(string path) => Path.GetRelativePath(Root, path).Replace('\\', '/');

    public static string ReadSpec(string path) => File.ReadAllText(path);

    public static string WriteTempFile(string content, string suffix = ".yaml")
    {
        string directory = Path.Combine(Root, "artifacts", "aircraft-tuning", "test-temp");
        Directory.CreateDirectory(directory);
        string file = Path.Combine(directory, Guid.NewGuid().ToString("N") + suffix);
        File.WriteAllText(file, content, new UTF8Encoding(false));
        return file;
    }

    public static string Sha256File(string path) => Convert.ToHexString(SHA256.HashData(File.ReadAllBytes(path))).ToLowerInvariant();

    public static string Sha256FileBytes(byte[] bytes) => Convert.ToHexString(SHA256.HashData(bytes)).ToLowerInvariant();

    public static string TreeHash(string directory)
    {
        var builder = new StringBuilder();
        foreach (string file in Directory.EnumerateFiles(directory, "*", SearchOption.AllDirectories).OrderBy(f => f, StringComparer.Ordinal))
        {
            string relative = Path.GetRelativePath(directory, file).Replace('\\', '/');
            builder.Append(relative).Append('=').Append(Sha256File(file)).Append('\n');
        }

        return Convert.ToHexString(SHA256.HashData(Encoding.UTF8.GetBytes(builder.ToString()))).ToLowerInvariant();
    }

    public static (int ExitCode, string StdOut, string StdErr) Git(params string[] arguments)
    {
        var start = new ProcessStartInfo("git")
        {
            WorkingDirectory = Root,
            RedirectStandardOutput = true,
            RedirectStandardError = true,
            UseShellExecute = false,
            CreateNoWindow = true,
        };
        foreach (string argument in arguments)
        {
            start.ArgumentList.Add(argument);
        }

        using Process process = Process.Start(start) ?? throw new InvalidOperationException("could not start git");
        string stdout = process.StandardOutput.ReadToEnd();
        string stderr = process.StandardError.ReadToEnd();
        process.WaitForExit();
        return (process.ExitCode, stdout, stderr);
    }

    public static double[] UnitForPhysical(TuningSession session, IReadOnlyDictionary<string, double> overrides)
    {
        double[] unit = (double[])session.Evaluator.DefaultUnit.Clone();
        foreach ((string id, double value) in overrides)
        {
            ParameterSpec parameter = session.Spec.Controller.Parameters.Single(p => p.Id == id);
            int index = session.Spec.Controller.Parameters.ToList().IndexOf(parameter);
            unit[index] = parameter.UnitFromPhysical(value);
        }

        return unit;
    }

    private static string FindRepositoryRoot()
    {
        foreach (string start in new[] { AppContext.BaseDirectory, Directory.GetCurrentDirectory() })
        {
            DirectoryInfo? current = new(start);
            while (current is not null)
            {
                if (File.Exists(Path.Combine(current.FullName, "Skydwell.sln")) &&
                    File.Exists(Path.Combine(current.FullName, "calibration", "tools", "AircraftTuner", "AircraftTuner.csproj")))
                {
                    return current.FullName;
                }

                current = current.Parent;
            }
        }

        throw new InvalidOperationException("could not locate repository root containing Skydwell.sln and AircraftTuner");
    }
}
