using System;
using SimCore;
using SimCore.Contracts;

namespace SimCli;

// Steady-flight performance of the bare airframe in still standard air. Surfaces are solved directly,
// so control laws, actuator limits and load limiting are not applied.
internal sealed class PerformanceSolver
{
    private const double GravityMps2 = 9.80665;
    private const double Degree = Math.PI / 180;

    private readonly AirframeDefinition definition;
    private readonly AtmosphereService atmosphere = new(0, []);
    private readonly double burnedKg;

    // Set when mass was removed from the empty airframe. Inertia and center of gravity then describe no real loading.
    internal bool MassOnly { get; private init; }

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

    private PerformanceSolver(PerformanceSolver source, double pitchLimitRad)
    {
        definition = source.definition.WithPitchLimit(pitchLimitRad);
        burnedKg = source.burnedKg;
    }

    // A gross mass outside what the tank covers is taken as payload or ballast added to or removed from the empty
    // airframe, with unchanged inertia and center of gravity.
    internal static PerformanceSolver ForGrossMass(AirframeDefinition definition, double grossKg)
    {
        double capacity = definition.Fuel is { } tank ? tank.CapacityKg : 0;
        if (!double.IsFinite(grossKg) || grossKg <= 0)
        {
            throw new ArgumentOutOfRangeException(nameof(grossKg), "Gross mass must be positive.");
        }

        double fuelKg = Math.Clamp(grossKg - definition.MassKg, 0, capacity);
        double emptyKg = grossKg - fuelKg;
        return new PerformanceSolver(emptyKg == definition.MassKg ? definition : definition.WithMass(emptyKg), fuelKg)
        {
            MassOnly = emptyKg < definition.MassKg,
        };
    }

    // Empty mass in use minus the mass the airframe declares.
    internal double BallastKg(AirframeDefinition declared) => definition.MassKg - declared.MassKg;

    internal double MassKg => FlightDynamics.Mass(definition, burnedKg).MassKg;

    // Surfaces are stick fractions in [-1, 1].
    internal readonly record struct Point(double SpeedMps, double AlphaRad, double PathRad, double BankRad,
        double TurnRateRadps, double PitchLin, double RollLin, double YawLin)
    {
        internal double ClimbMps => SpeedMps * Math.Sin(PathRad);
    }

    // Point is the aerodynamic stall with unrestricted elevator. ElevatorFraction is the travel it needs, above 1
    // when out of reach. Trimmable is the slowest glide the real elevator can trim, or null when none trims.
    internal readonly record struct Stall(Point Point, double ElevatorFraction, Point? Trimmable,
        double MaximumLiftToDrag, double LiftToDragAlphaRad)
    {
        internal bool ElevatorLimited => Math.Abs(ElevatorFraction) > 1 + 1e-9;

        // Table airframes only: lift was still rising at the end of the usable alpha range, so this is the slowest
        // glide inside it and not a stall.
        internal bool NotFound { get; init; }

        // Table variables held at an edge at the slowest glide and at the best-glide point.
        internal AeroRanges OutOfRange { get; init; }
        internal AeroRanges LiftToDragOutOfRange { get; init; }
        internal AeroRanges TrimmableOutOfRange { get; init; }
    }

    private const double SeaLevelPressurePa = 101_325;
    private const double SeaLevelSoundMps = 340.294;

    // Calibrated airspeed from the subsonic pitot relation. Indicated airspeed also carries instrument and position
    // errors, which are not modeled.
    internal double Cas(double altitudeM, double tasMps)
    {
        AtmosphereSample air = atmosphere.Sample(new Vec3d(0, 0, altitudeM), 0);
        double mach = tasMps / air.SpeedOfSoundMps;
        double impact = Pressure(air) * (Math.Pow(1 + (0.2 * mach * mach), 3.5) - 1);
        return SeaLevelSoundMps * Math.Sqrt(5 * (Math.Pow((impact / SeaLevelPressurePa) + 1, 2.0 / 7) - 1));
    }

    internal double TasFromCas(double altitudeM, double casMps)
    {
        AtmosphereSample air = atmosphere.Sample(new Vec3d(0, 0, altitudeM), 0);
        double ratio = casMps / SeaLevelSoundMps;
        double impact = SeaLevelPressurePa * (Math.Pow(1 + (0.2 * ratio * ratio), 3.5) - 1);
        return air.SpeedOfSoundMps * Math.Sqrt(5 * (Math.Pow((impact / Pressure(air)) + 1, 2.0 / 7) - 1));
    }

    internal double SpeedOfSoundMps(double altitudeM) =>
        atmosphere.Sample(new Vec3d(0, 0, altitudeM), 0).SpeedOfSoundMps;

    private static double Pressure(in AtmosphereSample air) =>
        air.DensityKgM3 * air.SpeedOfSoundMps * air.SpeedOfSoundMps / 1.4;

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
        double j = mass.ProductXzKgM2;
        residual[0] = ((force.X / mass.MassKg) + (omega * v.Y)) / GravityMps2;
        residual[1] = ((force.Y / mass.MassKg) - (omega * v.X)) / GravityMps2;
        residual[2] = (force.Z / mass.MassKg / GravityMps2) - 1;
        residual[3] = (loads.MomentBodyNm.X - (w.Y * w.Z * (i.Z - i.Y)) + (j * w.X * w.Y)) / weight;
        residual[4] = (loads.MomentBodyNm.Y - (w.Z * w.X * (i.X - i.Z)) - (j * ((w.X * w.X) - (w.Z * w.Z)))) / weight;
        residual[5] = (loads.MomentBodyNm.Z - (w.X * w.Y * (i.Y - i.X)) - (j * w.Y * w.Z)) / weight;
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

                // The speed bound guards a speed being solved for. A fixed speed may lie above it.
                if (next.SpeedMps > 1 && (next.SpeedMps < 600 || next.SpeedMps == point.SpeedMps) && Math.Abs(next.AlphaRad) < 1.58 && Math.Abs(next.PathRad) < 1.5 &&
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

    // Table variables held at an edge at a solved point. Such a point validates nothing.
    internal AeroRanges OutOfRange(double altitudeM, in Point point) => FlightDynamics.Evaluate(definition, atmosphere,
        State(altitudeM, point), new PlayerInput { PitchLin = point.PitchLin, RollLin = point.RollLin, YawLin = point.YawLin },
        0).OutOfRange;

    private bool WithinAlpha(double alphaRad) =>
        alphaRad >= definition.MinimumAlphaRad - 1e-9 && alphaRad <= definition.MaximumAlphaRad + 1e-9;

    internal bool FliesOnTables => definition.Aerodynamics is not null;

    internal bool Flyable(in Point p) =>
        WithinAlpha(p.AlphaRad) && Math.Abs(p.PitchLin) <= 1 &&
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
            bool level = Straight(altitudeM, 1, Variable.Speed, ref point);
            if (!level && definition.Aerodynamics is not null)
            {
                // Level flight can be near-singular from a poor incidence guess. Trim at this speed first.
                point = new Point(guess, 0.02, 0, 0, 0, 0, 0, 0);
                if (Straight(altitudeM, 1, Variable.Path, ref point))
                {
                    point = point with { PathRad = 0 };
                    level = Straight(altitudeM, 1, Variable.Speed, ref point);
                }
            }

            if (level && Flyable(point) &&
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

    // Power-off glides swept over angle of attack up to the wing incidence limit, where lift peaks. The elevator is
    // unrestricted so that the aerodynamic stall and the reach of the real elevator are reported separately.
    internal Stall? MinimumSpeed(double altitudeM)
    {
        // Surfaces clamp at full travel, so trim on a copy with more elevator and compare against the real travel.
        const double widest = Math.PI / 2;
        double travel = definition.ControlLimits.PitchRad;
        var free = new PerformanceSolver(this, widest);
        double limit = definition.MaximumAlphaRad;
        Point? aerodynamic = null;
        Point? trimmable = null;
        double required = 0;
        bool reachable = true;
        double bestRatio = 0;
        double bestRatioAlpha = 0;
        double highestAlpha = 0;
        var seed = new Point(90, 0, -0.08, 0, 0, 0, 0, 0);
        double first = Math.Max(0, definition.MinimumAlphaRad);
        AeroRanges slowestRanges = AeroRanges.None;
        AeroRanges bestRatioRanges = AeroRanges.None;
        AeroRanges trimmableRanges = AeroRanges.None;
        int steps = (int)Math.Ceiling((limit - first) / (0.1 * Degree));
        for (int i = 0; i <= steps; i++)
        {
            Point point = seed with { AlphaRad = Math.Min(first + (i * 0.1 * Degree), limit) };
            if (!free.Solve(altitudeM, 0, [Variable.Speed, Variable.Pitch, Variable.Path], Longitudinal, ref point))
            {
                continue;
            }

            seed = point;
            highestAlpha = point.AlphaRad;
            double deflection = point.PitchLin * widest;
            double fraction = travel > 0 ? deflection / travel :
                Math.Abs(deflection) > 1e-9 ? double.CopySign(double.PositiveInfinity, deflection) : 0;
            Point real = point with { PitchLin = travel > 0 ? deflection / travel : 0 };
            if (aerodynamic is not { } slowest || point.SpeedMps < slowest.SpeedMps)
            {
                aerodynamic = real;
                required = fraction;
                slowestRanges = free.OutOfRange(altitudeM, point);
            }

            if (Math.Abs(fraction) > 1 + 1e-9)
            {
                // Glides past the first elevator limit cannot be reached by flying there.
                reachable = trimmable is null;
                continue;
            }

            if (!reachable)
            {
                continue;
            }

            if (trimmable is not { } held || point.SpeedMps < held.SpeedMps)
            {
                trimmable = real;
                trimmableRanges = free.OutOfRange(altitudeM, point);
            }

            double ratio = point.PathRad < 0 ? -1 / Math.Tan(point.PathRad) : 0;
            if (ratio > bestRatio)
            {
                bestRatio = ratio;
                bestRatioAlpha = point.AlphaRad;
                bestRatioRanges = free.OutOfRange(altitudeM, point);
            }
        }

        return aerodynamic is { } found
            ? new Stall(found, required, trimmable, bestRatio, bestRatioAlpha)
            {
                // Also covers a sweep cut short because the elevator data ran out before the alpha range did.
                NotFound = definition.Aerodynamics is not null && found.AlphaRad >= highestAlpha,
                OutOfRange = slowestRanges,
                LiftToDragOutOfRange = bestRatioRanges,
                TrimmableOutOfRange = trimmableRanges,
            }
            : null;
    }

    internal readonly record struct RollSample(double TimeS, double AngleRad, double RateRadps, double AccelerationRadps2,
        double AlphaRad, double SideslipRad, double LeftIncidenceRad, double RightIncidenceRad, double RollMomentNm,
        double PitchMomentNm, double YawMomentNm, double AileronLin, double ElevatorLin, double LoadFactorLin)
    {
        internal AeroRanges OutOfRange { get; init; }
    }

    internal readonly record struct Roll(double TimeS, double AverageRadps, double PeakRadps)
    {
        internal AeroRanges OutOfRange { get; init; }
    }

    // Steady level left turn at the load factor, trimmed in lift and pitching moment; wings level at 1 g. Thrust is
    // not balanced. Null without a trim within elevator travel and the wing limit.
    internal (FlightState State, double PitchLin)? RollStart(double altitudeM, double speedMps, double loadFactor)
    {
        double bank = -Math.Acos(1 / loadFactor);
        double turnRate = GravityMps2 * Math.Tan(bank) / speedMps;
        var mass = FlightDynamics.Mass(definition, burnedKg);
        double weight = mass.MassKg * GravityMps2;
        double travel = definition.ControlLimits.PitchRad;
        AirframeDefinition free = definition.WithPitchLimit(Math.PI / 2);
        double alpha = 0.02;
        double elevator = 0;
        (double Load, double Moment) Error(double a, double e)
        {
            FlightState probe = State(altitudeM, new Point(speedMps, a, 0, bank, turnRate, 0, 0, 0));
            FlightLoads loads = FlightDynamics.Evaluate(free, atmosphere, probe, new PlayerInput { PitchLin = e }, 0);
            Vec3d w = probe.BodyRatesRadps;
            double gyroscopic = (w.Z * w.X * (mass.InertiaKgM2.X - mass.InertiaKgM2.Z)) +
                (mass.ProductXzKgM2 * ((w.X * w.X) - (w.Z * w.Z)));
            return ((-loads.ForceBodyN.Z / weight) - loadFactor, (loads.MomentBodyNm.Y - gyroscopic) / weight);
        }

        bool trimmed = false;
        for (int i = 0; i < 40 && !trimmed; i++)
        {
            (double load, double moment) = Error(alpha, elevator);
            trimmed = Math.Abs(load) + Math.Abs(moment) < 1e-8;
            if (!trimmed)
            {
                const double h = 1e-6;
                var (la, ma) = Error(alpha + h, elevator);
                var (le, me) = Error(alpha, elevator + h);
                double a = (la - load) / h, b = (le - load) / h, c = (ma - moment) / h, d = (me - moment) / h;
                double determinant = (a * d) - (b * c);
                if (Math.Abs(determinant) < 1e-12)
                {
                    return null;
                }

                alpha += ((b * moment) - (d * load)) / determinant;
                elevator += ((c * load) - (a * moment)) / determinant;
            }
        }

        double deflection = elevator * Math.PI / 2;
        if (!trimmed || Math.Abs(deflection) > travel + 1e-9 || !WithinAlpha(alpha))
        {
            return null;
        }

        double pitch = travel > 0 ? deflection / travel : 0;
        FlightState start = State(altitudeM, new Point(speedMps, alpha, 0, bank, turnRate, pitch, 0, 0)) with
        {
            Control = new ControlState(true, pitch, 0, 0, 0, loadFactor),
        };
        return (start, pitch);
    }

    // Full aileron from RollStart, banked away from the roll. Flown in the simulation tick with pitch and yaw held
    // until the roll reaches the angle. Null without a starting trim.
    internal Roll? FlyRoll(double altitudeM, double speedMps, double loadFactor, double angleRad,
        Action<RollSample>? trace = null)
    {
        if (!(loadFactor >= 1) || !(angleRad > 0) || !(speedMps > 1))
        {
            throw new ArgumentOutOfRangeException(nameof(loadFactor), "Load factor must be at least 1, speed and angle positive.");
        }

        if (MassOnly)
        {
            throw new ArgumentException("A roll needs inertia, which is unknown below the zero-fuel mass.");
        }

        if (RollStart(altitudeM, speedMps, loadFactor) is not { } entry)
        {
            return null;
        }

        (FlightState state, double pitch) = entry;
        // Stability and fly-by-wire laws are not applied, so only a direct actuator model is kept.
        AirframeDefinition flown = definition.Control is { Mode: not ControlMode.Direct }
            ? definition.WithoutControlSystem()
            : definition;
        // Throttle holds speed along the flight path at the start, or is full where the load factor cannot be sustained.
        double AlongPath(double throttle)
        {
            Vec3d force = FlightDynamics.Evaluate(definition, atmosphere, state,
                new PlayerInput { ThrottleLin = throttle, PitchLin = pitch }, 0).ForceBodyN;
            Vec3d v = FrameRotation.Rotate(FrameRotation.Inverse(state.BodyToWorld), state.VelocityMps);
            return ((force.X * v.X) + (force.Y * v.Y) + (force.Z * v.Z)) / speedMps;
        }

        double idle = AlongPath(0);
        double full = AlongPath(1);
        double held = full > idle ? Math.Clamp(-idle / (full - idle), 0, 1) : 1;
        var setup = new FlightSetup(flown, atmosphere, "", "");
        var input = new PlayerInput { ThrottleLin = held, PitchLin = pitch, RollLin = 1 };
        const double dt = 1.0 / 120;
        double rolled = 0;
        double peak = 0;
        AeroRanges outOfRange = AeroRanges.None;
        for (int tick = 0; tick < 120 * 60; tick++)
        {
            double before = state.BodyRatesRadps.X;
            state = FlightDynamics.Step(setup, state, input, tick * dt, dt, out AeroRanges ranges);
            outOfRange |= ranges;
            double rate = state.BodyRatesRadps.X;
            rolled += rate * dt;
            peak = Math.Max(peak, rate);
            bool done = rolled >= angleRad;
            if (trace is not null && (done || tick % 12 == 0))
            {
                trace(Sample(flown, state, pitch, held, (tick + 1) * dt, rolled, (rate - before) / dt));
            }

            if (done)
            {
                double time = (tick + 1) * dt;
                outOfRange |= Sample(flown, state, pitch, held, time, rolled, 0).OutOfRange;
                return new Roll(time, rolled / time, peak) { OutOfRange = outOfRange };
            }
        }

        return null;
    }

    private RollSample Sample(AirframeDefinition flown, in FlightState state, double pitch, double throttle, double timeS,
        double angle, double acceleration)
    {
        double aileron = flown.Control is null ? 1 : state.Control.RollLin;
        double elevator = flown.Control is null ? pitch : state.Control.PitchLin;
        FlightLoads loads = FlightDynamics.Evaluate(flown, atmosphere, state,
            new PlayerInput { ThrottleLin = throttle, PitchLin = elevator, RollLin = aileron }, timeS);
        Vec3d v = FrameRotation.Rotate(FrameRotation.Inverse(state.BodyToWorld), state.VelocityMps);
        Vec3d w = state.BodyRatesRadps;
        double cg = FlightDynamics.Mass(flown, state.FuelBurnedKg).CgXM;

        // Local wing incidence including rotation and aileron deflection. A table airframe has no wing stations.
        double Incidence(AeroStation station, double control)
        {
            double x = station.OffsetM.X - cg, y = station.OffsetM.Y, z = station.OffsetM.Z;
            double u = v.X + (w.Y * z) - (w.Z * y);
            double down = v.Z + (w.X * y) - (w.Y * x);
            return Math.Atan2(down, u) + (control * station.ControlLimitRad);
        }

        bool stations = flown.Aerodynamics is null;
        return new RollSample(timeS, angle, w.X, acceleration, Math.Atan2(v.Z, v.X),
            Math.Atan2(v.Y, double.Hypot(v.X, v.Z)), stations ? Incidence(flown.LeftWing, aileron) : double.NaN,
            stations ? Incidence(flown.RightWing, -aileron) : double.NaN, loads.MomentBodyNm.X, loads.MomentBodyNm.Y,
            loads.MomentBodyNm.Z, aileron, elevator, -loads.ForceBodyN.Z / (MassKg * GravityMps2))
        {
            OutOfRange = loads.OutOfRange,
        };
    }

    // A level turn at a fixed load factor and full throttle, trimmed in every axis except along the flight path.
    // The force left there gives the specific excess power.
    internal readonly record struct EnergyPoint(Point Point, double LoadFactor, double PsMps);

    private static readonly int[] TurnRows = [0, 2, 3, 4, 5];

    internal EnergyPoint? Turning(double altitudeM, double speedMps, double loadFactor, Point? seed = null)
    {
        if (!(loadFactor >= 1) || !(speedMps > 1))
        {
            throw new ArgumentOutOfRangeException(nameof(loadFactor), "Load factor is at least 1 and speed above 1 m/s.");
        }

        // High load factors are out of reach of a cold start, so walk up from level flight.
        if (seed is null)
        {
            for (double load = 1; load < loadFactor; load += 0.25)
            {
                if (TrimTurn(altitudeM, speedMps, load, seed) is not { } lower)
                {
                    return null;
                }

                seed = lower.Point;
            }
        }

        return TrimTurn(altitudeM, speedMps, loadFactor, seed);
    }

    private EnergyPoint? TrimTurn(double altitudeM, double speedMps, double loadFactor, Point? seed)
    {
        double bank = Math.Acos(1 / loadFactor);
        Point point = (seed ?? new Point(speedMps, 0.05, 0, 0, 0, 0, 0, 0)) with
        {
            SpeedMps = speedMps,
            BankRad = bank,
            TurnRateRadps = GravityMps2 * Math.Tan(bank) / speedMps,
        };
        if (!Solve(altitudeM, 1, [Variable.Alpha, Variable.TurnRate, Variable.Pitch, Variable.Roll, Variable.Yaw], TurnRows,
            ref point) || !Flyable(point))
        {
            return null;
        }

        Span<double> residual = stackalloc double[6];
        Residual(altitudeM, 1, point, residual);
        // In a banked turn the trimmed velocity is angled off north, so project on it. The centripetal terms cancel.
        Vec3d along = State(altitudeM, point).VelocityMps;
        return new EnergyPoint(point, loadFactor, (residual[0] * along.X) + (residual[1] * along.Y));
    }

    // The largest load factor that trims within surface travel and the alpha range. Structural and control-law
    // limits are not applied.
    internal EnergyPoint? InstantaneousTurn(double altitudeM, double speedMps)
    {
        const double step = 0.25;
        const double ceiling = 30;
        if (Turning(altitudeM, speedMps, 1) is not { } best)
        {
            return null;
        }

        double above = ceiling;
        for (double load = 1 + step; load <= ceiling; load += step)
        {
            if (Turning(altitudeM, speedMps, load, best.Point) is not { } next)
            {
                above = load;
                break;
            }

            best = next;
        }

        for (int i = 0; i < 20 && above - best.LoadFactor > 1e-4; i++)
        {
            double middle = (best.LoadFactor + above) / 2;
            if (Turning(altitudeM, speedMps, middle, best.Point) is { } found)
            {
                best = found;
            }
            else
            {
                above = middle;
            }
        }

        return best;
    }

    // The load factor at which specific excess power reaches zero, or the instantaneous limit if power is left over.
    // Null when even level flight loses energy.
    internal EnergyPoint? SustainedTurn(double altitudeM, double speedMps)
    {
        if (Turning(altitudeM, speedMps, 1) is not { PsMps: >= 0 } low ||
            InstantaneousTurn(altitudeM, speedMps) is not { } limit)
        {
            return null;
        }

        if (limit.PsMps >= 0)
        {
            return limit;
        }

        double above = limit.LoadFactor;
        for (int i = 0; i < 30 && above - low.LoadFactor > 1e-4; i++)
        {
            double middle = (low.LoadFactor + above) / 2;
            if (Turning(altitudeM, speedMps, middle, low.Point) is { PsMps: >= 0 } found)
            {
                low = found;
            }
            else
            {
                above = middle;
            }
        }

        return low;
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
    internal double? RollRate(double altitudeM, in Point level) => RollRate(altitudeM, level, out _);

    internal double? RollRate(double altitudeM, in Point level, out AeroRanges outOfRange)
    {
        outOfRange = AeroRanges.None;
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

        outOfRange = FlightDynamics.Evaluate(definition, atmosphere,
            state with { BodyRatesRadps = new Vec3d(low, 0, 0) }, input, 0).OutOfRange;
        return low;
    }

    // Edges held at the best climb that sets a ceiling.
    internal AeroRanges CeilingRanges(double? altitudeM) =>
        altitudeM is { } height && BestClimb(height) is { } point ? OutOfRange(height, point) : AeroRanges.None;

    // Thrust along the body axis and the drag it leaves along the flight path of a solved straight condition.
    internal (double ThrustN, double DragN) PathForces(double altitudeM, in Point point)
    {
        double mach = point.SpeedMps / atmosphere.Sample(new Vec3d(0, 0, altitudeM), 0).SpeedOfSoundMps;
        double thrust = definition.MaximumThrustN *
            (definition.ThrustTable is { } table ? table.Evaluate(altitudeM, mach) : 1);
        return (thrust, (thrust * Math.Cos(point.AlphaRad)) - (MassKg * GravityMps2 * Math.Sin(point.PathRad)));
    }

    internal const double ServiceRateMps = 0.508;

    // Highest altitude at which the best rate of climb still reaches the given rate. 0 gives the absolute ceiling.
    internal double? Ceiling(double rateMps)
    {
        bool Climbs(double altitude) => BestClimb(altitude) is { } point && point.ClimbMps >= rateMps;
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
