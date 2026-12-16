using System;
using System.Collections.Generic;
using System.IO;
using SimCli;
using System.Diagnostics;
using System.Reflection;
using SimCore;
using SimCore.Contracts;
using Xunit;
using Xunit.Abstractions;

namespace SimTests;

// Opt-in measurement: set SKYDWELL_BENCH=1. Not a gate. Reuses the private YAML fixtures of MultiBodyRfCombatTests via reflection.
public sealed class WorldBenchmark(ITestOutputHelper output)
{
    private const double Dt = 1.0 / 120.0;

    [Theory]
    [InlineData(20, false)]
    [InlineData(20, true)]
    [InlineData(60, false)]
    [InlineData(60, true)]
    [InlineData(130, false)]
    [InlineData(130, true)]
    public void TickCost(int count, bool radarsOn)
    {
        if (Environment.GetEnvironmentVariable("SKYDWELL_BENCH") != "1")
        {
            return;
        }

        Type t = typeof(MultiBodyRfCombatTests);
        const BindingFlags F = BindingFlags.NonPublic | BindingFlags.Static;
        string radarYaml = (string)t.GetMethod("BuildRadarYaml", F)!.Invoke(null, [true])!;
        string rwrYaml = (string)t.GetField("RwrYaml", F)!.GetValue(null)!;
        string airYaml = File.ReadAllText(Path.Combine(AppContext.BaseDirectory, "FlightFixtures", "air.yaml"));
        string basePlane = File.ReadAllText(Path.Combine(AppContext.BaseDirectory, "FlightFixtures", "synthetic-airframe.yaml"));
        string platformYaml = basePlane + "\nrcs:\n  nose_m2: 2.0\n  beam_m2: 10.0\n  tail_m2: 4.0\nsensor_mounts:\n  - kind: radar\n    asset: sensors/radar.simdef\n    offset_body_m: [4.0, 0.0, 0.0]\n  - kind: rwr\n    asset: sensors/rwr.simdef\n    offset_body_m: [-2.0, 0.0, 0.5]\n";
        SimDefSet assets = SimDef.Load(new Dictionary<string, ReadOnlyMemory<byte>>
        {
            ["air.simdef"] = ConfigBaker.Bake(airYaml),
            ["sensors/radar.simdef"] = ConfigBaker.Bake(radarYaml),
            ["sensors/rwr.simdef"] = ConfigBaker.Bake(rwrYaml),
            ["platform.simdef"] = ConfigBaker.Bake(platformYaml),
        });
        assets.VerifySensorMounts();

        const int Episodes = 24;
        const int EpTicks = 25;
        const int Ticks = Episodes * EpTicks;
        double[] ms = new double[Ticks];
        CausalEvent[] events = new CausalEvent[60000];
        long alloc = 0;
        int g0 = 0;
        double total = 0;
        for (int ep = 0; ep < Episodes; ep++)
        {
            SimWorld world = SimWorld.CreateMultiBody(Dt, 808UL + (ulong)ep, count, 60000, assets.ConfigSetHash);
            for (int i = 0; i < count; i++)
            {
                double angle = (2.0 * Math.PI * i) / count;
                double x = 8000.0 * Math.Cos(angle);
                double y = 8000.0 * Math.Sin(angle);
                double yaw = angle + Math.PI;
                Quatd q = new(Math.Cos(yaw * 0.5), 0.0, 0.0, Math.Sin(yaw * 0.5));
                EntityHandle h = world.SpawnAirframe(assets, "platform.simdef", "air.simdef", null,
                    new FlightState(new Vec3d(x, y, 5000.0), new Vec3d(200.0 * Math.Cos(yaw), 200.0 * Math.Sin(yaw), 0.0), q, default),
                    faction: (byte)((i % 2) + 1));
                if (radarsOn)
                {
                    world.SetRadarCommand(h, new RadarCommand { PowerOn = true, Mode = RfRadarMode.Rws, AzimuthHalfWidthRad = Math.PI * 0.5 });
                }
            }

            for (int i = 0; i < EpTicks; i++)
            {
                long a0 = GC.GetAllocatedBytesForCurrentThread();
                int c0 = GC.CollectionCount(0);
                long a = Stopwatch.GetTimestamp();
                SimWorld.AdvanceSteps(ref world, default, 1, Dt);
                double e = Stopwatch.GetElapsedTime(a).TotalMilliseconds;
                alloc += GC.GetAllocatedBytesForCurrentThread() - a0;
                g0 += GC.CollectionCount(0) - c0;
                ms[(ep * EpTicks) + i] = e;
                total += e;
                world.Events.Drain(events);
            }
        }

        double first = 0;
        double rest = 0;
        double restMax = 0;
        for (int i = 0; i < Ticks; i++)
        {
            if (i % EpTicks == 0) { first += ms[i]; }
            else { rest += ms[i]; restMax = Math.Max(restMax, ms[i]); }
        }

        output.WriteLine($"n={count} radars={radarsOn} firstTickMean={first / Episodes:F3}ms otherTicksMean={rest / (Ticks - Episodes):F3}ms otherTicksMax={restMax:F3}ms");
        Array.Sort(ms);
        output.WriteLine($"n={count} radars={radarsOn} mean={total / Ticks:F3}ms p50={ms[Ticks / 2]:F3} p99={ms[(int)(Ticks * 0.99)]:F3} max={ms[^1]:F3} budget@120Hz=8.333ms alloc={alloc}B gen0={g0}");
    }
}
