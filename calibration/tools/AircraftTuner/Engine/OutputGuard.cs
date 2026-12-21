using System;
using System.Collections.Generic;
using System.IO;
using System.Text;
using AircraftTuner.Model;

namespace AircraftTuner.Engine;

/// <summary>Path guard and all-or-nothing staged report writer. The tool never writes under configs/ or over its inputs.</summary>
public static class OutputGuard
{
    public static string ResolveAndValidate(TuningSpec spec, string? overrideDirectory, string baseDirectory)
    {
        string configured = string.IsNullOrWhiteSpace(overrideDirectory) ? spec.Output.Directory : overrideDirectory;
        string full;
        try
        {
            full = Path.IsPathRooted(configured) ? Path.GetFullPath(configured) : Path.GetFullPath(configured, baseDirectory);
        }
        catch (Exception error) when (error is ArgumentException or NotSupportedException or PathTooLongException)
        {
            throw new TuningSpecException($"output directory '{configured}' is invalid: {error.Message}", error);
        }

        ValidateProtectedPath(full, "output directory", spec);
        if (File.Exists(full))
        {
            throw new TuningSpecException($"output directory '{configured}' names an existing file");
        }

        string[] names = ["report.md", "summary.json", "scenarios.csv", "trials.csv", "sensitivity.csv"];
        foreach (string name in names)
        {
            ValidateProtectedPath(Path.Combine(full, name), $"report file '{name}'", spec);
        }

        return full;
    }

    public static void WriteAll(string outputDirectory, IReadOnlyDictionary<string, string> files)
    {
        Directory.CreateDirectory(outputDirectory);
        var staged = new List<(string FinalPath, string StagePath)>();
        var backups = new List<(string FinalPath, string? BackupPath)>();
        try
        {
            foreach ((string name, string content) in files)
            {
                string finalPath = Path.Combine(outputDirectory, name);
                string stagePath = finalPath + ".stage-" + Guid.NewGuid().ToString("N");
                File.WriteAllText(stagePath, content, new UTF8Encoding(encoderShouldEmitUTF8Identifier: false));
                staged.Add((finalPath, stagePath));
            }

            foreach ((string finalPath, string stagePath) in staged)
            {
                string? backup = null;
                if (File.Exists(finalPath))
                {
                    backup = finalPath + ".backup-" + Guid.NewGuid().ToString("N");
                    File.Move(finalPath, backup);
                }

                backups.Add((finalPath, backup));
                File.Move(stagePath, finalPath);
            }
        }
        catch
        {
            // Roll back committed targets in reverse order, then remove any remaining staged files.
            for (int index = backups.Count - 1; index >= 0; index--)
            {
                (string finalPath, string? backup) = backups[index];
                try
                {
                    if (File.Exists(finalPath))
                    {
                        File.Delete(finalPath);
                    }

                    if (backup is not null && File.Exists(backup))
                    {
                        File.Move(backup, finalPath);
                    }
                }
                catch (Exception rollbackError) when (rollbackError is IOException or UnauthorizedAccessException)
                {
                    // Best-effort rollback; preserve the original failure below.
                }
            }

            foreach ((_, string stagePath) in staged)
            {
                try
                {
                    if (File.Exists(stagePath))
                    {
                        File.Delete(stagePath);
                    }
                }
                catch (Exception cleanupError) when (cleanupError is IOException or UnauthorizedAccessException)
                {
                    // Best-effort cleanup.
                }
            }

            throw;
        }

        foreach ((_, string? backup) in backups)
        {
            if (backup is not null && File.Exists(backup))
            {
                try
                {
                    File.Delete(backup);
                }
                catch (Exception cleanupError) when (cleanupError is IOException or UnauthorizedAccessException)
                {
                    // A stale backup is harmless; the new report is already committed.
                }
            }
        }
    }

    private static void ValidateProtectedPath(string fullPath, string label, TuningSpec spec)
    {
        string? real = TryResolveRealPath(fullPath);
        if (real is null)
        {
            throw new TuningSpecException($"{label} '{fullPath}' could not be resolved through its existing path components");
        }

        string configRoot = Path.GetFullPath(spec.Aircraft.ConfigRoot);
        string realConfigRoot = TryResolveRealPath(configRoot) ?? configRoot;
        if (PathEquals(real, realConfigRoot) || IsSameOrUnder(real, realConfigRoot) || IsSameOrUnder(fullPath, configRoot))
        {
            throw new TuningSpecException($"{label} '{fullPath}' resolves inside config_root '{spec.Aircraft.ConfigRoot}'; choose an output outside the authoring tree");
        }

        if (HasConfigsSegment(real) || HasConfigsSegment(fullPath))
        {
            throw new TuningSpecException($"{label} '{fullPath}' resolves under a 'configs' directory; AircraftTuner never writes under configs/");
        }

        foreach ((string inputLabel, string inputPath) in new[]
                 {
                     ("airframe YAML", spec.Aircraft.AirframeYaml),
                     ("atmosphere YAML", spec.Aircraft.AtmosphereYaml),
                     ("tuning spec", spec.SpecPath),
                 })
        {
            string inputFull = Path.GetFullPath(inputPath);
            string? inputReal = TryResolveRealPath(inputFull) ?? inputFull;
            if (PathEquals(real, inputReal) || PathEquals(fullPath, inputFull))
            {
                throw new TuningSpecException($"{label} '{fullPath}' would overwrite the {inputLabel} input");
            }
        }
    }

    private static bool PathEquals(string left, string right) => string.Equals(left, right, StringComparison.OrdinalIgnoreCase);

    private static bool HasConfigsSegment(string path)
    {
        foreach (string segment in path.Split([Path.DirectorySeparatorChar, Path.AltDirectorySeparatorChar], StringSplitOptions.RemoveEmptyEntries))
        {
            if (string.Equals(segment, "configs", StringComparison.OrdinalIgnoreCase))
            {
                return true;
            }
        }

        return false;
    }

    private static bool IsSameOrUnder(string fullPath, string directory)
    {
        string relative = Path.GetRelativePath(directory, fullPath);
        return relative == "." ||
            (!Path.IsPathRooted(relative) && relative != ".." &&
                !relative.StartsWith(".." + Path.DirectorySeparatorChar, StringComparison.Ordinal) &&
                !relative.StartsWith(".." + Path.AltDirectorySeparatorChar, StringComparison.Ordinal));
    }

    private static string? TryResolveRealPath(string fullPath)
    {
        try
        {
            string current = Path.GetFullPath(fullPath);
            for (int pass = 0; pass < 32; pass++)
            {
                string next = ResolveExistingLinksOnce(current);
                if (string.Equals(next, current, StringComparison.Ordinal))
                {
                    return next;
                }

                current = next;
            }

            return null;
        }
        catch (Exception error) when (error is IOException or UnauthorizedAccessException or ArgumentException or NotSupportedException or PathTooLongException)
        {
            return null;
        }
    }

    private static string ResolveExistingLinksOnce(string fullPath)
    {
        string? root = Path.GetPathRoot(fullPath);
        if (string.IsNullOrEmpty(root))
        {
            return fullPath;
        }

        string[] parts = fullPath[root.Length..].Split([Path.DirectorySeparatorChar, Path.AltDirectorySeparatorChar], StringSplitOptions.RemoveEmptyEntries);
        string current = root;
        for (int index = 0; index < parts.Length; index++)
        {
            string candidate = Path.Combine(current, parts[index]);
            FileSystemInfo? info = TryGetFileSystemInfo(candidate);
            if (info is null)
            {
                string? danglingTarget = TryGetLinkTarget(candidate);
                if (danglingTarget is not null)
                {
                    current = Path.GetFullPath(danglingTarget, Path.GetDirectoryName(candidate) ?? current);
                    for (int tail = index + 1; tail < parts.Length; tail++)
                    {
                        current = Path.Combine(current, parts[tail]);
                    }

                    return Path.GetFullPath(current);
                }

                current = candidate;
                for (int tail = index + 1; tail < parts.Length; tail++)
                {
                    current = Path.Combine(current, parts[tail]);
                }

                return Path.GetFullPath(current);
            }

            FileSystemInfo? target;
            try
            {
                target = info.ResolveLinkTarget(returnFinalTarget: true);
            }
            catch (Exception error) when (error is IOException or UnauthorizedAccessException or NotSupportedException or ArgumentException)
            {
                target = null;
            }

            if (target is null)
            {
                string? rawTarget;
                try
                {
                    rawTarget = info.LinkTarget;
                }
                catch (Exception error) when (error is IOException or UnauthorizedAccessException or NotSupportedException or ArgumentException)
                {
                    rawTarget = null;
                }

                if (!string.IsNullOrEmpty(rawTarget))
                {
                    current = Path.GetFullPath(rawTarget, Path.GetDirectoryName(candidate) ?? current);
                    continue;
                }
            }

            current = target is not null ? Path.GetFullPath(target.FullName) : candidate;
        }

        return Path.GetFullPath(current);
    }

    private static FileSystemInfo? TryGetFileSystemInfo(string path)
    {
        try
        {
            FileAttributes attributes = File.GetAttributes(path);
            return (attributes & FileAttributes.Directory) != 0 ? new DirectoryInfo(path) : new FileInfo(path);
        }
        catch (Exception error) when (error is FileNotFoundException or DirectoryNotFoundException)
        {
            return null;
        }
        catch (Exception error) when (error is IOException or UnauthorizedAccessException)
        {
            return null;
        }
    }

    private static string? TryGetLinkTarget(string path)
    {
        try
        {
            string? target = new FileInfo(path).LinkTarget;
            if (!string.IsNullOrEmpty(target))
            {
                return target;
            }
        }
        catch (Exception error) when (error is IOException or UnauthorizedAccessException or ArgumentException or NotSupportedException)
        {
            // Not a readable file link; try the directory view.
        }

        try
        {
            string? target = new DirectoryInfo(path).LinkTarget;
            if (!string.IsNullOrEmpty(target))
            {
                return target;
            }
        }
        catch (Exception error) when (error is IOException or UnauthorizedAccessException or ArgumentException or NotSupportedException)
        {
            // Not a readable directory link either.
        }

        return null;
    }
}
