using System;
using System.IO;
using SimCore;
using SimCore.Contracts;
using YamlDotNet.Core;

namespace SimCli;

internal static class Program
{
    private static int Main(string[] args)
    {
        try
        {
            switch (args)
            {
                case []:
                    RunReplay();
                    return 0;
                case ["verify-configs", string source]:
                    PrintConfigSet(ConfigBaker.VerifyDirectory(source));
                    return 0;
                case ["bake-configs", string source, string destination]:
                    PrintConfigSet(ConfigBaker.PublishDirectory(source, destination));
                    return 0;
                default:
                    Console.Error.WriteLine("Usage: SimCli [verify-configs <yaml-directory> | bake-configs <yaml-directory> <new-output-directory>]");
                    return 2;
            }
        }
        catch (Exception error) when (error is InvalidDataException or IOException or ArgumentException or UnauthorizedAccessException or YamlException)
        {
            Console.Error.WriteLine(error.Message);
            return 1;
        }
    }

    private static void PrintConfigSet(SimDefSet set) => Console.WriteLine(FormattableString.Invariant(
        $"atmospheres={set.Atmospheres.Count} terrains={set.Terrains.Count} config-set-hash=0x{set.ConfigSetHash:x16}"));

    private static void RunReplay()
    {
        const double dt = 1.0 / 120;
        SimWorld world = new(dt, 1, 16, 16, 17);
        var input = new PlayerInput { ThrottleLin = 0.3 };
        SimWorld.AdvanceSteps(ref world, in input, 120, dt);
        Span<byte> digest = stackalloc byte[32];
        SimWorld.ComputeStateHash(in world, digest);
        Console.WriteLine(FormattableString.Invariant($"ticks={world.Tick} state-sha256={Convert.ToHexString(digest)}"));
    }
}
