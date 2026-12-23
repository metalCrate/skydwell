using System;
using System.Collections.Generic;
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
                    SimDefSet verified = ConfigBaker.VerifyDirectory(source);
                    PrintConfigSet(verified);
                    foreach (string warning in OrdnancePhysicsLint.CollectWarnings(verified))
                    {
                        Console.Error.WriteLine(warning);
                    }

                    return 0;
                case ["bake-configs", string source, string destination]:
                    PrintConfigSet(ConfigBaker.PublishDirectory(source, destination));
                    return 0;
                case ["run-airframe", string packs, string airframe, string atmosphere, string terrain, string count]:
                    RunAirframe(packs, airframe, atmosphere, terrain, count);
                    return 0;
                case ["performance", string packs, string airframe, string mass, .. { Length: > 0 } points]:
                    PrintPerformance(packs, airframe, mass, points);
                    return 0;
                case ["em", string packs, string airframe, string mass, string altitude]:
                    PrintEnergy(packs, airframe, mass, altitude);
                    return 0;
                case ["envelope", string packs, string airframe, string mass, string spec]:
                    return EnvelopeAcceptance.RunCommand(packs, airframe, mass, spec, reportPath: null);
                case ["envelope", string packs, string airframe, string mass, string spec, string report]:
                    return EnvelopeAcceptance.RunCommand(packs, airframe, mass, spec, report);
                case ["roll", string packs, string airframe, string mass, string altitude, string cas, string load, string angle]:
                    PrintRoll(packs, airframe, mass, altitude, cas, load, angle, trace: false);
                    return 0;
                case ["roll", string packs, string airframe, string mass, string altitude, string cas, string load, string angle, "trace"]:
                    PrintRoll(packs, airframe, mass, altitude, cas, load, angle, trace: true);
                    return 0;
                case ["bake-dlz", string packDir, string ordnanceKey, string atmosphereKey, string gridYaml, string outputPack]:
                    BakeDlz(packDir, ordnanceKey, atmosphereKey, gridYaml, outputPack);
                    return 0;
                case ["monte-carlo-pk"]:
                    return RunMonteCarloPk(new PkRunOptions());
                case ["monte-carlo-pk", string trials]:
                    if (!int.TryParse(trials, NumberStyles.None, CultureInfo.InvariantCulture, out int trialCount))
                    {
                        throw new ArgumentException("Monte Carlo trials must be a positive integer.");
                    }

                    return RunMonteCarloPk(new PkRunOptions { Trials = trialCount });
                default:
                    Console.Error.WriteLine("Usage: SimCli [verify-configs <yaml-directory> | bake-configs <yaml-directory> <new-output-directory> | run-airframe <pack-directory> <airframe> <atmosphere> <terrain> <steps> | performance <pack-directory> <airframe> <gross_mass_kg> <altitude_m[@climb_cas_mps]>... | em <pack-directory> <airframe> <gross_mass_kg> <altitude_m> | envelope <pack-directory> <airframe> <gross_mass_kg> <spec.yaml> [report.md] | roll <pack-directory> <airframe> <gross_mass_kg> <altitude_m> <cas_mps> <load_factor> <angle_deg> [trace] | bake-dlz <pack-directory> <ordnance> <atmosphere> <grid-yaml> <output-simdef> | monte-carlo-pk [trials]]");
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

    private static int RunMonteCarloPk(PkRunOptions options)
    {
        PkSuiteResult result = PkMonteCarlo.Run(options);
        Console.Write(PkReport.Format(result));
        return result.AllocationGatePassed && result.TimingGatePassed ? 0 : 1;
    }

    private static void BakeDlz(string packDir, string ordnanceKey, string atmosphereKey, string gridYaml, string outputPack)
    {
        SimDefSet assets = SimDef.LoadDirectory(packDir, [ordnanceKey, atmosphereKey]);
        DlzGridConfig grid = DlzBaker.ParseGrid(File.ReadAllText(gridYaml));
        byte[] bytes = DlzBaker.Bake(assets, ordnanceKey, atmosphereKey, grid, parallel: true);
        File.WriteAllBytes(outputPack, bytes);
        Console.WriteLine(FormattableString.Invariant($"dlz_bytes={bytes.Length}"));
    }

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
        SimWorld world = SimWorld.CreateFlight(dt, 1, 16, 16, set, airframe, atmosphere, initial, terrain);
        var input = new PlayerInput { ThrottleLin = 0.4 };
        SimWorld.AdvanceSteps(ref world, in input, steps, dt);
        Span<byte> digest = stackalloc byte[32];
        SimWorld.ComputeStateHash(in world, digest);
        Vec3d position = world.AirframeState.PositionM;
        Console.WriteLine(FormattableString.Invariant(
            $"ticks={world.Tick} position-m=({position.X:R},{position.Y:R},{position.Z:R}) state-sha256={Convert.ToHexString(digest)}"));
    }

    private static AirframeDefinition LoadAirframe(string directory, string airframe)
    {
        string root = Path.GetFullPath(directory);
        SimDefSet set = SimDef.LoadDirectory(root, File.ReadLines(Path.Combine(root, "packs.txt")));
        return set.Airframes.TryGetValue(SimDef.NormalizePackPath(airframe), out var definition)
            ? definition
            : throw new ArgumentException("The selected airframe pack is absent.", nameof(airframe));
    }

    private static void PrintRoll(string directory, string airframe, string mass, string altitude, string cas,
        string load, string angle, bool trace)
    {
        var solver = PerformanceSolver.ForGrossMass(LoadAirframe(directory, airframe), Number(mass));
        double altitudeM = Number(altitude);
        // Table airframes get one more column naming the edges each row held.
        bool flagged = solver.FliesOnTables;
        if (trace)
        {
            Console.WriteLine("time-s,angle-deg,rate-deg-s,accel-deg-s2,alpha-deg,sideslip-deg,left-wing-deg,right-wing-deg,roll-nm,pitch-nm,yaw-nm,aileron-pct,elevator-pct,load-g" +
                (flagged ? ",out-of-range" : ""));
        }

        PerformanceSolver.Roll? roll = solver.FlyRoll(altitudeM, solver.TasFromCas(altitudeM, Number(cas)), Number(load),
            Number(angle) * Math.PI / 180, trace ? sample => PrintSample(sample, flagged) : null);
        Console.WriteLine(roll is { } found
            ? FormattableString.Invariant(
                $"average-roll-deg-per-s={Degrees(found.AverageRadps):F1} peak-roll-deg-per-s={Degrees(found.PeakRadps):F1} time-s={found.TimeS:F2}") +
                (found.OutOfRange == AeroRanges.None ? "" : $" out-of-range={found.OutOfRange}")
            : "average-roll-deg-per-s=none");
    }

    private static void PrintSample(PerformanceSolver.RollSample s, bool flagged) => Console.WriteLine(FormattableString.Invariant(
        $"{s.TimeS:F2},{Degrees(s.AngleRad):F1},{Degrees(s.RateRadps):F1},{Degrees(s.AccelerationRadps2):F0},{Degrees(s.AlphaRad):F2},{Degrees(s.SideslipRad):F2},{Degrees(s.LeftIncidenceRad):F2},{Degrees(s.RightIncidenceRad):F2},{s.RollMomentNm:F0},{s.PitchMomentNm:F0},{s.YawMomentNm:F0},{100 * s.AileronLin:F0},{100 * s.ElevatorLin:F0},{s.LoadFactorLin:F2}") + (flagged ? "," + s.OutOfRange.ToString().Replace(", ", "|", StringComparison.Ordinal) : ""));

    // Energy-maneuverability data as CSV: specific excess power over speed and whole load factors, then the
    // sustained and instantaneous turn at each speed.
    private static void PrintEnergy(string directory, string airframe, string mass, string altitude)
    {
        const double speedStepMps = 10;
        var solver = PerformanceSolver.ForGrossMass(LoadAirframe(directory, airframe), Number(mass));
        double altitudeM = Number(altitude);
        bool flagged = solver.FliesOnTables;
        double low = solver.MinimumSpeed(altitudeM) is { } slowest ? slowest.Point.SpeedMps : 30;
        double high = solver.MaximumLevelSpeed(altitudeM) is { } top ? top.SpeedMps : 300;
        double sound = solver.SpeedOfSoundMps(altitudeM);
        Console.WriteLine("kind,tas-mps,cas-mps,mach,load-factor,turn-rate-deg-s,ps-mps,alpha-deg,elevator-pct" +
            (flagged ? ",out-of-range" : ""));

        void Row(string kind, PerformanceSolver.EnergyPoint found)
        {
            PerformanceSolver.Point p = found.Point;
            string row = FormattableString.Invariant(
                $"{kind},{p.SpeedMps:F1},{solver.Cas(altitudeM, p.SpeedMps):F1},{p.SpeedMps / sound:F3},{found.LoadFactor:F2},{Degrees(p.TurnRateRadps):F2},{found.PsMps:F2},{Degrees(p.AlphaRad):F2},{100 * p.PitchLin:F0}");
            if (flagged)
            {
                row += "," + solver.OutOfRange(altitudeM, p).ToString().Replace(", ", "|", StringComparison.Ordinal);
            }

            Console.WriteLine(row);
        }

        // Round speeds, then the level top speed itself.
        var speeds = new List<double>();
        for (double speed = Math.Ceiling(low / speedStepMps) * speedStepMps; speed < high; speed += speedStepMps)
        {
            speeds.Add(speed);
        }

        speeds.Add(high);
        foreach (double speed in speeds)
        {
            if (solver.InstantaneousTurn(altitudeM, speed) is not { } limit)
            {
                continue;
            }

            PerformanceSolver.Point? seed = null;
            for (int load = 1; load < limit.LoadFactor; load++)
            {
                if (solver.Turning(altitudeM, speed, load, seed) is { } point)
                {
                    seed = point.Point;
                    Row("grid", point);
                }
            }

            Row("instantaneous", limit);
            if (solver.SustainedTurn(altitudeM, speed) is { } held)
            {
                Row("sustained", held);
            }
        }
    }

    private static void PrintPerformance(string directory, string airframe, string mass, string[] points)
    {
        AirframeDefinition definition = LoadAirframe(directory, airframe);
        var solver = PerformanceSolver.ForGrossMass(definition, Number(mass));
        double? service = solver.Ceiling(PerformanceSolver.ServiceRateMps);
        double? absolute = solver.Ceiling(0);
        AeroRanges ceilings = solver.CeilingRanges(service) | solver.CeilingRanges(absolute);
        var header = new StringBuilder(FormattableString.Invariant(
            $"mass-kg={solver.MassKg:F0} ballast-kg={solver.BallastKg(definition):F0} service-ceiling-m={Metres(service)} absolute-ceiling-m={Metres(absolute)}"));
        if (solver.MassOnly)
        {
            header.Append(" configuration=mass-only");
        }

        if (solver.MinimumSpeed(0) is { MaximumLiftToDrag: > 0 } glide)
        {
            ceilings |= glide.LiftToDragOutOfRange;
            header.Append(FormattableString.Invariant(
                $" max-lift-to-drag={glide.MaximumLiftToDrag:F1} max-lift-to-drag-alpha-deg={Degrees(glide.LiftToDragAlphaRad):F1}"));
        }

        if (ceilings != AeroRanges.None)
        {
            header.Append(" out-of-range=").Append(ceilings);
        }

        Console.WriteLine(header.ToString());
        foreach (string point in points)
        {
            string[] parts = point.Split('@');
            if (parts.Length > 2)
            {
                throw new ArgumentException($"Invalid point '{point}'.");
            }

            double altitude = Number(parts[0]);
            var line = new StringBuilder(FormattableString.Invariant($"altitude-m={altitude:F0}"));
            AeroRanges outside = AeroRanges.None;
            if (solver.MaximumLevelSpeed(altitude) is { } top)
            {
                outside |= solver.OutOfRange(altitude, top);
                line.Append(FormattableString.Invariant(
                    $" level-tas-mps={top.SpeedMps:F1} level-cas-mps={solver.Cas(altitude, top.SpeedMps):F1} level-alpha-deg={Degrees(top.AlphaRad):F1} level-elevator-pct={100 * top.PitchLin:F0}"));
                if (solver.RollRate(altitude, top, out AeroRanges rolling) is { } roll)
                {
                    outside |= rolling;
                    line.Append(FormattableString.Invariant($" steady-roll-deg-per-s={Degrees(roll):F0}"));
                }
            }

            if (solver.BestClimb(altitude) is { } climb)
            {
                outside |= solver.OutOfRange(altitude, climb);
                line.Append(FormattableString.Invariant(
                    $" best-climb-mps={climb.ClimbMps:F1} best-climb-cas-mps={solver.Cas(altitude, climb.SpeedMps):F1}"));
            }

            if (parts.Length == 2 && solver.Climb(altitude, solver.TasFromCas(altitude, Number(parts[1]))) is { } held)
            {
                (double thrust, double drag) = solver.PathForces(altitude, held);
                outside |= solver.OutOfRange(altitude, held);
                line.Append(FormattableString.Invariant(
                    $" climb-at-{parts[1]}-cas-mps={held.ClimbMps:F1} climb-tas-mps={held.SpeedMps:F1} thrust-n={thrust:F0} drag-n={drag:F0} climb-alpha-deg={Degrees(held.AlphaRad):F1} climb-pitch-deg={Degrees(held.AlphaRad + held.PathRad):F1} climb-elevator-pct={100 * held.PitchLin:F0}"));
            }

            if (solver.BestSustainedTurn(altitude) is { } turn)
            {
                outside |= solver.OutOfRange(altitude, turn);
                line.Append(FormattableString.Invariant(
                    $" turn-deg-per-s={Degrees(turn.TurnRateRadps):F1} turn-tas-mps={turn.SpeedMps:F0} turn-g={1 / Math.Cos(turn.BankRad):F1} turn-elevator-pct={100 * turn.PitchLin:F0} turn-aileron-pct={100 * turn.RollLin:F0} turn-rudder-pct={100 * turn.YawLin:F0}"));
            }

            PerformanceSolver.Stall? slowest = solver.MinimumSpeed(altitude);
            outside |= slowest?.OutOfRange ?? AeroRanges.None;
            if (slowest is { NotFound: true })
            {
                line.Append(" stall=not-found-within-alpha-range");
            }
            else if (slowest is { } stall)
            {
                line.Append(FormattableString.Invariant(
                    $" stall-cas-mps={solver.Cas(altitude, stall.Point.SpeedMps):F1} stall-alpha-deg={Degrees(stall.Point.AlphaRad):F1} stall-elevator-pct={100 * stall.ElevatorFraction:F0}"));
                if (stall.Trimmable is { } trimmed)
                {
                    outside |= stall.TrimmableOutOfRange;
                    line.Append(FormattableString.Invariant(
                        $" min-trim-cas-mps={solver.Cas(altitude, trimmed.SpeedMps):F1} elevator-limited={(stall.ElevatorLimited ? "yes" : "no")}"));
                }
            }

            if (outside != AeroRanges.None)
            {
                line.Append(" out-of-range=").Append(outside);
            }

            Console.WriteLine(line.ToString());
        }
    }

    private static string Metres(double? value) =>
        value is { } found ? found.ToString("F0", CultureInfo.InvariantCulture) : "none";

    private static double Degrees(double radians) => radians * 180 / Math.PI;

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
