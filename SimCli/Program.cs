using System;
using System.IO;
using System.Globalization;
using System.Text;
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
                case ["run-airframe", string packs, string airframe, string atmosphere, string terrain, string count]:
                    RunAirframe(packs, airframe, atmosphere, terrain, count);
                    return 0;
                case ["performance", string packs, string airframe, string fuel, .. { Length: > 0 } points]:
                    PrintPerformance(packs, airframe, fuel, points);
                    return 0;
                default:
                    Console.Error.WriteLine("Usage: SimCli [verify-configs <yaml-directory> | bake-configs <yaml-directory> <new-output-directory> | run-airframe <pack-directory> <airframe> <atmosphere> <terrain> <steps> | performance <pack-directory> <airframe> <fuel_kg> <altitude_m[@climb_eas_mps]>...]");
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
        $"atmospheres={set.Atmospheres.Count} terrains={set.Terrains.Count} config-set-hash=0x{set.ConfigSetHash:x16} airframes={set.Airframes.Count}"));

    private static void RunAirframe(string directory, string airframe, string atmosphere, string terrain, string count)
    {
        if (!int.TryParse(count, NumberStyles.None, CultureInfo.InvariantCulture, out int steps))
        {
            throw new ArgumentException("Airframe steps must be a nonnegative integer.", nameof(count));
        }

        string root = Path.GetFullPath(directory);
        SimDefSet set = SimDef.LoadDirectory(root, File.ReadLines(Path.Combine(root, "packs.txt")));
        if (!set.Terrains.TryGetValue(SimDef.NormalizePackPath(terrain), out var ground))
        {
            throw new ArgumentException("The selected terrain pack is absent.", nameof(terrain));
        }

        const double dt = 1.0 / 120;
        double heightM = ground.SampleSurface(0, 0).HeightM + 1000;
        var initial = new FlightState(new Vec3d(0, 0, heightM), new Vec3d(0, 60, 0),
            FrameRotation.BodyToWorld(0, 0, 0), default);
        SimWorld world = SimWorld.CreateFlight(dt, 1, 16, 16, set, airframe, atmosphere, initial);
        var input = new PlayerInput { ThrottleLin = 0.4 };
        SimWorld.AdvanceSteps(ref world, in input, steps, dt);
        Span<byte> digest = stackalloc byte[32];
        SimWorld.ComputeStateHash(in world, digest);
        Vec3d position = world.AirframeState.PositionM;
        Console.WriteLine(FormattableString.Invariant(
            $"ticks={world.Tick} position-m=({position.X:R},{position.Y:R},{position.Z:R}) state-sha256={Convert.ToHexString(digest)}"));
    }

    private static void PrintPerformance(string directory, string airframe, string fuel, string[] points)
    {
        string root = Path.GetFullPath(directory);
        SimDefSet set = SimDef.LoadDirectory(root, File.ReadLines(Path.Combine(root, "packs.txt")));
        if (!set.Airframes.TryGetValue(SimDef.NormalizePackPath(airframe), out var definition))
        {
            throw new ArgumentException("The selected airframe pack is absent.", nameof(airframe));
        }

        var solver = new PerformanceSolver(definition, Number(fuel));
        double? ceiling = solver.ServiceCeiling();
        Console.WriteLine(FormattableString.Invariant($"mass-kg={solver.MassKg:F0} service-ceiling-m={(ceiling is { } found ? found.ToString("F0", CultureInfo.InvariantCulture) : "none")}"));
        foreach (string point in points)
        {
            string[] parts = point.Split('@');
            if (parts.Length > 2)
            {
                throw new ArgumentException($"Invalid point '{point}'.");
            }

            double altitude = Number(parts[0]);
            double eas = solver.EasPerTas(altitude);
            var line = new StringBuilder(FormattableString.Invariant($"altitude-m={altitude:F0}"));
            if (solver.MaximumLevelSpeed(altitude) is { } top)
            {
                line.Append(FormattableString.Invariant($" level-tas-mps={top.SpeedMps:F1}"));
                if (solver.RollRate(altitude, top) is { } roll)
                {
                    line.Append(FormattableString.Invariant($" roll-deg-per-s={roll * 180 / Math.PI:F0}"));
                }
            }

            if (solver.BestClimb(altitude) is { } climb)
            {
                line.Append(FormattableString.Invariant($" best-climb-mps={climb.ClimbMps:F1} best-climb-eas-mps={climb.SpeedMps * eas:F1}"));
            }

            if (parts.Length == 2 && solver.Climb(altitude, Number(parts[1]) / eas) is { } held)
            {
                line.Append(FormattableString.Invariant($" climb-at-{parts[1]}-eas-mps={held.ClimbMps:F1}"));
            }

            if (solver.BestSustainedTurn(altitude) is { } turn)
            {
                line.Append(FormattableString.Invariant($" turn-deg-per-s={turn.TurnRateRadps * 180 / Math.PI:F1} turn-tas-mps={turn.SpeedMps:F0} turn-g={1 / Math.Cos(turn.BankRad):F1}"));
            }

            if (solver.MinimumSpeed(altitude) is { } stall)
            {
                line.Append(FormattableString.Invariant($" stall-eas-mps={stall.Point.SpeedMps * eas:F1} stall-alpha-deg={stall.Point.AlphaRad * 180 / Math.PI:F1} stall-limit={(stall.ElevatorLimited ? "elevator" : "lift")}"));
            }

            Console.WriteLine(line.ToString());
        }
    }

    private static double Number(string text) =>
        double.TryParse(text, NumberStyles.Float, CultureInfo.InvariantCulture, out double value) && double.IsFinite(value)
            ? value
            : throw new ArgumentException($"'{text}' is not a finite number.");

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
