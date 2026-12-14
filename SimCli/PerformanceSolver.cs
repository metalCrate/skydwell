using System;
using SimCore;
using SimCore.Contracts;

namespace SimCli;

// Steady-flight performance of the bare airframe in still standard air. Surfaces are solved directly,
// so control laws, actuator limits and load limiting are not applied.
internal sealed class PerformanceSolver
{
    private const double GravityMps2 = 9.80665;
    private const double SeaLevelDensity = 1.225;
    private const double Degree = Math.PI / 180;

    private readonly AirframeDefinition definition;
    private readonly AtmosphereService atmosphere = new(0, []);
    private readonly double burnedKg;

    internal PerformanceSolver(AirframeDefinition definition, double fuelKg)
    {
        double capacity = definition.Fuel is { } tank ? tank.CapacityKg : 0;
        if (!double.IsFinite(fuelKg) || fuelKg < 0 || fuelKg > capacity)
        {
            throw new ArgumentOutOfRangeException(nameof(fuelKg), "Fuel must be within the tank, or 0 without a tank.");
        }

        this.definition = definition;
        burnedKg = capacity - fuelKg;
    }

    private PerformanceSolver(PerformanceSolver source, AeroStation horizontalTail)
    {
        AirframeDefinition a = source.definition;
        definition = new AirframeDefinition(a.MassKg, a.InertiaKgM2, a.MaximumThrustN, a.RightWing, horizontalTail,
            a.VerticalTail, a.Fuselage, a.HorizontalTailLagS, a.VerticalTailLagS, a.ThrustLagS, a.Fuel, a.Control,
            a.ThrustTable);
        burnedKg = source.burnedKg;
    }

    internal double MassKg => FlightDynamics.Mass(definition, burnedKg).MassKg;

    // Surfaces are stick fractions in [-1, 1].
    internal readonly record struct Point(double SpeedMps, double AlphaRad, double PathRad, double BankRad,
        double TurnRateRadps, double PitchLin, double RollLin, double YawLin)
    {
        internal double ClimbMps => SpeedMps * Math.Sin(PathRad);
    }

    internal readonly record struct Stall(Point Point, bool ElevatorLimited);

    internal double EasPerTas(double altitudeM) =>
        Math.Sqrt(atmosphere.Sample(new Vec3d(0, 0, altitudeM), 0).DensityKgM3 / SeaLevelDensity);

    internal FlightState State(double altitudeM, in Point point)
    {
        double pitch = point.PathRad == 0
            ? Math.Atan(Math.Tan(point.AlphaRad) * Math.Cos(point.BankRad))
            : point.AlphaRad + point.PathRad;
        Quatd attitude = FrameRotation.BodyToWorld(0, pitch, point.BankRad);
        Vec3d velocity = FrameRotation.Rotate(attitude, new Vec3d(point.SpeedMps * Math.Cos(point.AlphaRad), 0,
            point.SpeedMps * Math.Sin(point.AlphaRad)));
        // A positive turn rate is a right turn, which is negative about the world's up axis.
        Vec3d rates = FrameRotation.Rotate(FrameRotation.Inverse(attitude), new Vec3d(0, 0, -point.TurnRateRadps));
        return new FlightState(new Vec3d(0, 0, altitudeM), velocity, attitude, rates) { FuelBurnedKg = burnedKg };
    }

    // Accelerations in g and moments per unit weight that a steady condition must zero.
    private void Residual(double altitudeM, double throttle, in Point point, Span<double> residual)
    {
        FlightState state = State(altitudeM, point);
        var input = new PlayerInput
        {
            ThrottleLin = throttle,
            PitchLin = point.PitchLin,
            RollLin = point.RollLin,
            YawLin = point.YawLin,
        };
        FlightLoads loads = FlightDynamics.Evaluate(definition, atmosphere, state, input, 0);
        var mass = FlightDynamics.Mass(definition, burnedKg);
        Vec3d force = FrameRotation.Rotate(state.BodyToWorld, loads.ForceBodyN);
        Vec3d v = state.VelocityMps;
        double omega = -point.TurnRateRadps;
        Vec3d w = state.BodyRatesRadps;
        Vec3d i = mass.InertiaKgM2;
        double weight = mass.MassKg * GravityMps2;
        residual[0] = ((force.X / mass.MassKg) + (omega * v.Y)) / GravityMps2;
        residual[1] = ((force.Y / mass.MassKg) - (omega * v.X)) / GravityMps2;
        residual[2] = (force.Z / mass.MassKg / GravityMps2) - 1;
        residual[3] = (loads.MomentBodyNm.X - (w.Y * w.Z * (i.Z - i.Y))) / weight;
        residual[4] = (loads.MomentBodyNm.Y - (w.Z * w.X * (i.X - i.Z))) / weight;
        residual[5] = (loads.MomentBodyNm.Z - (w.X * w.Y * (i.Y - i.X))) / weight;
    }

    private enum Variable { Speed, Alpha, Path, Bank, TurnRate, Pitch, Roll, Yaw }

    private static Point With(in Point p, Variable variable, double value) => variable switch
    {
        Variable.Speed => p with { SpeedMps = value },
        Variable.Alpha => p with { AlphaRad = value },
        Variable.Path => p with { PathRad = value },
        Variable.Bank => p with { BankRad = value },
        Variable.TurnRate => p with { TurnRateRadps = value },
        Variable.Pitch => p with { PitchLin = value },
        Variable.Roll => p with { RollLin = value },
        _ => p with { YawLin = value },
    };

    private static double Get(in Point p, Variable variable) => variable switch
    {
        Variable.Speed => p.SpeedMps,
        Variable.Alpha => p.AlphaRad,
        Variable.Path => p.PathRad,
        Variable.Bank => p.BankRad,
        Variable.TurnRate => p.TurnRateRadps,
        Variable.Pitch => p.PitchLin,
        Variable.Roll => p.RollLin,
        _ => p.YawLin,
    };

    // Damped Newton iteration over the listed variables and matching residual rows.
    private bool Solve(double altitudeM, double throttle, ReadOnlySpan<Variable> variables, ReadOnlySpan<int> rows,
        ref Point point)
    {
        int n = variables.Length;
        Span<double> all = stackalloc double[6];
        var matrix = new double[n, n + 1];
        Span<double> step = stackalloc double[6];
        Span<double> moved = stackalloc double[6];
        for (int iteration = 0; iteration < 40; iteration++)
        {
            Residual(altitudeM, throttle, point, all);
            double error = Norm(all, rows);
            if (error < 1e-9)
            {
                return true;
            }

            for (int r = 0; r < n; r++)
            {
                matrix[r, n] = -all[rows[r]];
            }

            for (int c = 0; c < n; c++)
            {
                const double h = 1e-6;
                double value = Get(point, variables[c]);
                Residual(altitudeM, throttle, With(point, variables[c], value + h), moved);
                for (int r = 0; r < n; r++)
                {
                    matrix[r, c] = (moved[rows[r]] - all[rows[r]]) / h;
                }
            }

            if (!Eliminate(matrix, step[..n]))
            {
                return false;
            }

            bool improved = false;
            for (double scale = 1; scale > 0.01 && !improved; scale /= 2)
            {
                Point next = point;
                for (int c = 0; c < n; c++)
                {
                    next = With(next, variables[c], Get(next, variables[c]) + (scale * step[c]));
                }

                if (next.SpeedMps is > 1 and < 600 && Math.Abs(next.AlphaRad) < 1.58 && Math.Abs(next.PathRad) < 1.5 &&
                    Math.Abs(next.BankRad) < 1.55 && Math.Abs(next.PitchLin) < 20)
                {
                    Residual(altitudeM, throttle, next, all);
                    if (Norm(all, rows) < error)
                    {
                        point = next;
                        improved = true;
                    }
                }
            }

            if (!improved)
            {
                return error < 1e-6;
            }
        }

        return false;
    }

    private static double Norm(ReadOnlySpan<double> residual, ReadOnlySpan<int> rows)
    {
        double sum = 0;
        foreach (int row in rows)
        {
            sum += residual[row] * residual[row];
        }

        return Math.Sqrt(sum);
    }

    private static bool Eliminate(double[,] m, Span<double> solution)
    {
        int n = solution.Length;
        for (int c = 0; c < n; c++)
        {
            int pivot = c;
            for (int r = c + 1; r < n; r++)
            {
                if (Math.Abs(m[r, c]) > Math.Abs(m[pivot, c]))
                {
                    pivot = r;
                }
            }

            if (Math.Abs(m[pivot, c]) < 1e-12)
            {
                return false;
            }

            for (int k = 0; k <= n; k++)
            {
                (m[c, k], m[pivot, k]) = (m[pivot, k], m[c, k]);
            }

            for (int r = c + 1; r < n; r++)
            {
                double factor = m[r, c] / m[c, c];
                for (int k = c; k <= n; k++)
                {
                    m[r, k] -= factor * m[c, k];
                }
            }
        }

        for (int r = n - 1; r >= 0; r--)
        {
            double value = m[r, n];
            for (int k = r + 1; k < n; k++)
            {
                value -= m[r, k] * solution[k];
            }

            solution[r] = value / m[r, r];
        }

        return true;
    }

    internal bool Flyable(in Point p) =>
        Math.Abs(p.AlphaRad) <= definition.RightWing.IncidenceLimitRad + 1e-9 && Math.Abs(p.PitchLin) <= 1 &&
        Math.Abs(p.RollLin) <= 1 && Math.Abs(p.YawLin) <= 1;

    private static readonly int[] Longitudinal = [1, 2, 4];

    // Straight flight heads north (world +Y), so the along-track force is row 1.
    private bool Straight(double altitudeM, double throttle, Variable third, ref Point point) =>
        Solve(altitudeM, throttle, [Variable.Alpha, Variable.Pitch, third], Longitudinal, ref point);

    internal Point? MaximumLevelSpeed(double altitudeM)
    {
        Point? best = null;
        foreach (double guess in new[] { 300.0, 220, 170, 130, 100, 70, 45, 30 })
        {
            var point = new Point(guess, 0.02, 0, 0, 0, 0, 0, 0);
            if (Straight(altitudeM, 1, Variable.Speed, ref point) && Flyable(point) &&
                (best is not { } held || point.SpeedMps > held.SpeedMps))
            {
                best = point;
            }
        }

        return best;
    }

    internal Point? Climb(double altitudeM, double speedMps)
    {
        var point = new Point(speedMps, 0.08, 0.02, 0, 0, 0, 0, 0);
        return Straight(altitudeM, 1, Variable.Path, ref point) && Flyable(point) ? point : null;
    }

    internal Point? BestClimb(double altitudeM)
    {
        if (MaximumLevelSpeed(altitudeM) is not { } top || MinimumSpeed(altitudeM) is not { } stall)
        {
            return null;
        }

        Point? best = null;
        for (double speed = stall.Point.SpeedMps + 1; speed <= top.SpeedMps; speed += 1)
        {
            if (Climb(altitudeM, speed) is { } point && (best is not { } held || point.ClimbMps > held.ClimbMps))
            {
                best = point;
            }
        }

        return best;
    }

    // Slowest power-off trimmed glide. Angle of attack is swept up to the wing incidence limit, where lift peaks.
    // The search stops early where the trim needs more than full elevator travel.
    internal Stall? MinimumSpeed(double altitudeM)
    {
        // Surfaces clamp at full travel, so trim on a copy with more elevator and compare against the real travel.
        const double widest = Math.PI / 2;
        double travel = definition.HorizontalTail.ControlLimitRad;
        var free = new PerformanceSolver(this, definition.HorizontalTail with { ControlLimitRad = widest });
        double limit = definition.RightWing.IncidenceLimitRad;
        Point? best = null;
        bool saturated = false;
        var seed = new Point(90, 0, -0.08, 0, 0, 0, 0, 0);
        int steps = (int)Math.Ceiling(limit / (0.1 * Degree));
        for (int i = 0; i <= steps; i++)
        {
            Point point = seed with { AlphaRad = Math.Min(i * 0.1 * Degree, limit) };
            if (!free.Solve(altitudeM, 0, [Variable.Speed, Variable.Pitch, Variable.Path], Longitudinal, ref point))
            {
                continue;
            }

            seed = point;
            double pitch = point.PitchLin * widest;
            if (Math.Abs(pitch) > travel + 1e-9)
            {
                if (best is null)
                {
                    continue;
                }

                saturated = true;
                break;
            }

            point = point with { PitchLin = travel > 0 ? pitch / travel : 0 };
            if (best is not { } held || point.SpeedMps < held.SpeedMps)
            {
                best = point;
            }
        }

        return best is { } found ? new Stall(found, saturated) : null;
    }

    // Fastest sustained level turn at full throttle.
    internal Point? BestSustainedTurn(double altitudeM)
    {
        if (MaximumLevelSpeed(altitudeM) is not { } top || MinimumSpeed(altitudeM) is not { } stall)
        {
            return null;
        }

        Point? best = null;
        for (double speed = stall.Point.SpeedMps + 2; speed < top.SpeedMps; speed += 2)
        {
            foreach (double bank in new[] { 0.5, 1.0, 1.3 })
            {
                var point = new Point(speed, 0.1, 0, bank, GravityMps2 * Math.Tan(bank) / speed, 0, 0, 0);
                if (Solve(altitudeM, 1, [Variable.Alpha, Variable.Bank, Variable.TurnRate, Variable.Pitch,
                    Variable.Roll, Variable.Yaw], [0, 1, 2, 3, 4, 5], ref point) && Flyable(point) &&
                    point.TurnRateRadps > 0 && (best is not { } held || point.TurnRateRadps > held.TurnRateRadps))
                {
                    best = point;
                }
            }
        }

        return best;
    }

    // Roll rate that balances full aileron about the roll axis alone, from a trimmed level condition.
    internal double? RollRate(double altitudeM, in Point level)
    {
        FlightState state = State(altitudeM, level);
        var input = new PlayerInput { ThrottleLin = 1, PitchLin = level.PitchLin, RollLin = 1 };
        double low = 0;
        double high = 40;
        double Moment(double rate) => FlightDynamics.Evaluate(definition, atmosphere,
            state with { BodyRatesRadps = new Vec3d(rate, 0, 0) }, input, 0).MomentBodyNm.X;
        if (!(Moment(low) > 0) || Moment(high) > 0)
        {
            return null;
        }

        for (int i = 0; i < 60; i++)
        {
            double middle = (low + high) / 2;
            (low, high) = Moment(middle) > 0 ? (middle, high) : (low, middle);
        }

        return low;
    }

    // Altitude at which the best rate of climb falls to 0.508 m/s (100 ft/min).
    internal double? ServiceCeiling()
    {
        bool Climbs(double altitude) => BestClimb(altitude) is { } point && point.ClimbMps >= 0.508;
        double low = 0;
        double high = 25_000;
        if (!Climbs(low) || Climbs(high))
        {
            return null;
        }

        while (high - low > 25)
        {
            double middle = (low + high) / 2;
            (low, high) = Climbs(middle) ? (middle, high) : (low, middle);
        }

        return low;
    }
}
