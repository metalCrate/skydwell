using System;
using SimCore;
using SimCore.Contracts;

namespace SimCli;

internal static class Program
{
    private static void Main()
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
