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
        WriteResidual(state, point, loads, residual);
    }

    // Residual rows of a load set. Rows 0..2 are world accelerations in g minus gravity, rows 3..5 are body moments
    // per unit weight.
    private void WriteResidual(in FlightState state, in Point point, in FlightLoads loads, Span<double> residual)
    {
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

                // The speed bound guards a speed being solved for. A fixed speed may lie above it. It allows
                // supersonic level speeds (Mach 2.1 at 11 km is about 620 m/s).
                if (next.SpeedMps > 1 && (next.SpeedMps < 900 || next.SpeedMps == point.SpeedMps) && Math.Abs(next.AlphaRad) < 1.58 && Math.Abs(next.PathRad) < 1.5 &&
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
        // Guesses above 300 m/s let the search reach Mach 2.05-2.2 at 11 km (about 605-650 m/s).
        foreach (double guess in new[] { 660.0, 600, 540, 480, 420, 360, 300, 220, 170, 130, 100, 70, 45, 30 })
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

    // Load-factor ceiling of the turn searches. A structural cap above it changes nothing.
    private const double MaximumTurnLoadFactor = 30;

    // Validates an optional structural load-factor cap and returns the effective search ceiling.
    private static double TurnLoadFactorCeiling(double? maxLoadFactor)
    {
        if (maxLoadFactor is not { } cap)
        {
            return MaximumTurnLoadFactor;
        }

        if (!double.IsFinite(cap) || cap < 1)
        {
            throw new ArgumentOutOfRangeException(nameof(maxLoadFactor), "Load factor cap must be finite and at least 1.");
        }

        return Math.Min(cap, MaximumTurnLoadFactor);
    }

    // The largest load factor that trims within surface travel and the alpha range. Structural and control-law
    // limits are not applied unless a cap is given. A cap only bounds the search: with one the search never steps
    // past min(cap, 30), tests the cap itself when it falls between grid steps, and returns that point when it trims.
    internal EnergyPoint? InstantaneousTurn(double altitudeM, double speedMps, double? maxLoadFactor = null) =>
        maxLoadFactor is null
            ? UncappedInstantaneousTurn(altitudeM, speedMps)
            : CappedInstantaneousTurn(altitudeM, speedMps, TurnLoadFactorCeiling(maxLoadFactor));

    // Legacy search, unchanged.
    private EnergyPoint? UncappedInstantaneousTurn(double altitudeM, double speedMps)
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

    // Legacy grid walk bounded by the effective ceiling. When the walk reaches the ceiling without failing and the
    // ceiling is not a multiple of the step, the ceiling itself is tested. If it trims it is the answer and no
    // bisection is left to do. If it fails, the bracket opens at the first untested grid load above the ceiling, which
    // is where the uncapped walk would have failed, so a cap above the trimmable limit leaves the legacy answer as is.
    private EnergyPoint? CappedInstantaneousTurn(double altitudeM, double speedMps, double ceiling)
    {
        const double step = 0.25;
        if (Turning(altitudeM, speedMps, 1) is not { } best)
        {
            return null;
        }

        double above = ceiling;
        bool stopped = false;
        for (double load = 1 + step; load <= ceiling; load += step)
        {
            if (Turning(altitudeM, speedMps, load, best.Point) is not { } next)
            {
                above = load;
                stopped = true;
                break;
            }

            best = next;
        }

        if (!stopped && best.LoadFactor < ceiling)
        {
            if (Turning(altitudeM, speedMps, ceiling, best.Point) is { } capped)
            {
                best = capped;
            }
            else
            {
                // The ceiling itself fails, so it lies above the trimmable limit. The uncapped walk would reject the
                // next grid load above the ceiling; bracketing from there keeps its result when the cap does not bind.
                above = best.LoadFactor + step;
            }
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

    // The load factor at which specific excess power reaches zero, or the instantaneous limit (the capped one when a
    // cap is given) if power is left over. Null when even level flight loses energy.
    internal EnergyPoint? SustainedTurn(double altitudeM, double speedMps, double? maxLoadFactor = null) =>
        maxLoadFactor is null
            ? UncappedSustainedTurn(altitudeM, speedMps)
            : CappedSustainedTurn(altitudeM, speedMps, TurnLoadFactorCeiling(maxLoadFactor));

    // Legacy search, unchanged.
    private EnergyPoint? UncappedSustainedTurn(double altitudeM, double speedMps)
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

    // Capped search: the capped instantaneous limit is the top of the bracket. When it still has excess power the cap
    // binds and it is returned as is (positive Ps); otherwise the zero-Ps root is bisected from level flight up to it.
    private EnergyPoint? CappedSustainedTurn(double altitudeM, double speedMps, double ceiling)
    {
        if (Turning(altitudeM, speedMps, 1) is not { PsMps: >= 0 } low ||
            CappedInstantaneousTurn(altitudeM, speedMps, ceiling) is not { } limit)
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

    // Fastest sustained level turn at full throttle, optionally limited to a structural load factor.
    internal Point? BestSustainedTurn(double altitudeM, double? maxLoadFactor = null) =>
        BestSustainedTurnResult(altitudeM, maxLoadFactor)?.Point;

    // Full energy point of the fastest sustained level turn. Without a cap this wraps the legacy bank-seeded search;
    // with a cap it sweeps SustainedTurn over speed instead, so the load-factor corner is found directly rather than
    // by filtering the legacy bank seeds. The sweep walks the same stall+2..top-2 range and refines locally around
    // its best speed.
    internal EnergyPoint? BestSustainedTurnResult(double altitudeM, double? maxLoadFactor = null)
    {
        if (maxLoadFactor is null)
        {
            return UncappedBestSustainedTurn(altitudeM) is { } point ? EnergyPointOf(altitudeM, point) : null;
        }

        double cap = TurnLoadFactorCeiling(maxLoadFactor);
        if (MaximumLevelSpeed(altitudeM) is not { } top || MinimumSpeed(altitudeM) is not { } stall)
        {
            return null;
        }

        const double step = 2;
        const double refineStep = 0.1;
        const int refineSteps = 20;
        EnergyPoint? best = null;
        double bestSpeed = 0;
        for (double speed = stall.Point.SpeedMps + 2; speed < top.SpeedMps; speed += step)
        {
            if (SustainedTurn(altitudeM, speed, cap) is { } held &&
                (best is not { } current || held.Point.TurnRateRadps > current.Point.TurnRateRadps))
            {
                best = held;
                bestSpeed = speed;
            }
        }

        if (best is null)
        {
            return null;
        }

        // Local refinement around the best grid speed. Candidates stay inside the coarse sweep's speed range.
        for (int i = -refineSteps; i <= refineSteps; i++)
        {
            double speed = bestSpeed + (i * refineStep);
            if (speed < stall.Point.SpeedMps + 2 || !(speed < top.SpeedMps))
            {
                continue;
            }

            if (SustainedTurn(altitudeM, speed, cap) is { } held &&
                (best is not { } current || held.Point.TurnRateRadps > current.Point.TurnRateRadps))
            {
                best = held;
            }
        }

        return best;
    }

    // Legacy fastest sustained level turn at full throttle, unchanged.
    private Point? UncappedBestSustainedTurn(double altitudeM)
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

    // Energy point of an already solved full-throttle turn: its load factor follows from the bank, and specific
    // excess power is the along-velocity force residual through the same projection TrimTurn uses.
    private EnergyPoint EnergyPointOf(double altitudeM, in Point point)
    {
        Span<double> residual = stackalloc double[6];
        Residual(altitudeM, 1, point, residual);
        Vec3d along = State(altitudeM, point).VelocityMps;
        return new EnergyPoint(point, 1 / Math.Cos(point.BankRad), (residual[0] * along.X) + (residual[1] * along.Y));
    }

    // ------------------------------------------------------------------------------------------------------------
    // Required-throttle equilibrium trim.
    //
    // Turning/MaximumLevelSpeed above stay full-throttle performance APIs with the along-path force free. The
    // trim APIs below hold specific excess power at zero. They solve the aerodynamic equilibrium with the total
    // required thrust as a free continuous unknown, then invert the piecewise throttle map analytically. That
    // avoids putting a throttle with a light-off jump or a zero-slope afterburner plateau inside Newton. A
    // required thrust outside the attainable range, or inside the light-off gap, is reported by Status and is
    // never Trimmed.
    // ------------------------------------------------------------------------------------------------------------

    internal enum TrimStatus
    {
        // An admissible throttle command realizes the required thrust exactly.
        Trimmed,
        // Required thrust is below idle; Throttle is projected to 0 and the engine delivers idle thrust.
        ThrottleSaturatedLow,
        // Required thrust is above maximum afterburner thrust (or above military thrust without an afterburner);
        // Throttle is projected to 1.
        ThrottleSaturatedHigh,
        // Required thrust lies in the light-off gap between dry military thrust and the minimum attainable
        // afterburner thrust; Throttle is projected to the dry-side boundary u_mil.
        AfterburnerLightOffGap,
    }

    // Result of projecting a required total thrust onto the throttle range. Throttle is always an admissible
    // command in [0, 1]: the exact command when Trimmed, the clamped boundary when saturated, and u_mil for a
    // light-off gap. DeliveredThrustN is the thrust the engine actually produces at that command.
    internal readonly record struct TrimThrottle(TrimStatus Status, double Throttle, double DeliveredThrustN);

    // Equilibrium at zero specific excess power. Point is the aerodynamic equilibrium for RequiredThrustN:
    // SpeedMps, PathRad = 0, BankRad = acos(1/LoadFactor), solved AlphaRad, TurnRateRadps, PitchLin, RollLin and
    // YawLin. Throttle is the actual command when Trimmed and the projected command in [0, 1] otherwise, with
    // DeliveredThrustN its thrust. ResidualNorm is the norm of the solved rows at Point evaluated with the
    // projected command: rows [1,2,4] for level trim and all six rows for turn trim. SymmetryResidualNorm is the
    // norm of rows [0,3,5] (the lateral/directional rows left out of the level solve; for turn trim they are part
    // of ResidualNorm). FullResidualNorm is the norm of all six rows. A Trimmed result has ResidualNorm <= 1e-8;
    // for saturated and gap results the delivered thrust differs from RequiredThrustN, so the residual shows the
    // shortfall or excess instead.
    internal readonly record struct TrimEquilibrium(
        Point Point,
        double AltitudeM,
        double LoadFactor,
        TrimStatus Status,
        double Throttle,
        double RequiredThrustN,
        double DeliveredThrustN,
        double ResidualNorm,
        double SymmetryResidualNorm,
        double FullResidualNorm,
        AeroRanges OutOfRange)
    {
        internal double SpeedMps => Point.SpeedMps;

        internal bool IsTrimmed => Status == TrimStatus.Trimmed;
    }

    private const double TrimResidualTarget = 1e-10;
    private const double TrimAcceptedResidual = 1e-8;

    private static readonly int[] TrimLongitudinal = [1, 2, 4];
    private static readonly int[] TrimAllRows = [0, 1, 2, 3, 4, 5];
    private static readonly int[] TrimSymmetryRows = [0, 3, 5];

    private enum TrimVariable { Alpha, TurnRate, Pitch, Roll, Yaw, Thrust }

    private static readonly TrimVariable[] TrimLevelVariables =
        [TrimVariable.Alpha, TrimVariable.Pitch, TrimVariable.Thrust];

    private static readonly TrimVariable[] TrimTurnVariables =
        [TrimVariable.Alpha, TrimVariable.TurnRate, TrimVariable.Pitch, TrimVariable.Roll, TrimVariable.Yaw,
            TrimVariable.Thrust];

    private static void ValidateTrimArguments(double altitudeM, double speedMps, double loadFactor)
    {
        if (!double.IsFinite(altitudeM) || altitudeM < 0 || altitudeM > 86_000)
        {
            throw new ArgumentOutOfRangeException(nameof(altitudeM),
                "Altitude must be finite and within the atmosphere model.");
        }

        if (!double.IsFinite(speedMps) || speedMps <= 1)
        {
            throw new ArgumentOutOfRangeException(nameof(speedMps), "Speed must be finite and above 1 m/s.");
        }

        if (!double.IsFinite(loadFactor) || loadFactor < 1)
        {
            throw new ArgumentOutOfRangeException(nameof(loadFactor), "Load factor must be finite and at least 1.");
        }
    }

    private double MachAt(double altitudeM, double speedMps) => speedMps / SpeedOfSoundMps(altitudeM);

    // Smallest double strictly above a finite value; used only to keep an afterburner command above u_mil when a
    // requirement exceeds the light-off minimum by less than one ulp of the throttle.
    private static double NextUp(double value)
    {
        if (double.IsNaN(value) || value == double.PositiveInfinity)
        {
            return value;
        }

        if (value == 0)
        {
            return double.Epsilon;
        }

        long bits = BitConverter.DoubleToInt64Bits(value);
        return BitConverter.Int64BitsToDouble(value > 0 ? bits + 1 : bits - 1);
    }

    // Thrust the engine actually delivers at a command throttle in steady state. With an empty tank nothing is
    // delivered, matching FlightDynamics. Legacy single-regime thrust is linear in throttle over [0, available].
    private double DeliveredThrust(double altitudeM, double speedMps, double throttle)
    {
        double mach = MachAt(altitudeM, speedMps);
        bool fueled = FlightDynamics.Mass(definition, burnedKg).HasFuel;
        if (definition.DualRegimePropulsion is { } prop)
        {
            if (!fueled)
            {
                return 0.0;
            }

            prop.CommandFractions(throttle, out double dryFrac, out double abFrac);
            return prop.ThrustN(altitudeM, mach, dryFrac, abFrac);
        }

        double available = definition.ThrustTable is { } table
            ? definition.MaximumThrustN * table.Evaluate(altitudeM, mach)
            : definition.MaximumThrustN;
        return (fueled ? available : 0.0) * Math.Clamp(throttle, 0.0, 1.0);
    }

    // Actual steady thrust at a command throttle: the delivered-thrust side of the throttle map. Trim never
    // differentiates the throttle across the dry/AB jump: it solves required thrust as a free variable and inverts
    // this map analytically. Tests use this method for one-sided delivered-thrust slopes at 0+, u_mil-, u_mil+ and 1-.
    internal double ThrustAtThrottle(double altitudeM, double speedMps, double throttle) =>
        DeliveredThrust(altitudeM, speedMps, throttle);

    // Pure inverse of the throttle map: classifies a total required thrust and returns the admissible command.
    // There is no Newton iteration here, so exact boundaries are decided by the formulas below:
    //   dual, u_mil < 1, 0 < ab_min < 1: dry attains [T_idle, T_mil]; gap is (T_mil, T_min_ab] including
    //       T_min_ab; AB attains (T_min_ab, T_ab_max]; T_ab_max pins u = 1.
    //   dual, u_mil < 1, ab_min == 1: every u > u_mil gives T_ab_max; gap is (T_mil, T_ab_max) open right;
    //       T_ab_max pins u = 1.0 without touching the zero-slope plateau.
    //   dual, u_mil < 1, ab_min == 0: branches meet at T_mil; T_mil is dry at u = u_mil.
    //   dual, u_mil == 1: no afterburner tables; only [T_idle, T_mil] is attainable.
    //   T_req == T_idle is Trimmed at u = 0; below idle is ThrottleSaturatedLow at u = 0.
    //   T_req == T_mil is Trimmed at u = u_mil; above the top of the range is ThrottleSaturatedHigh at u = 1.
    //   A light-off gap projects Throttle to u_mil (dry side). Legacy engines are linear on [0, available] with
    //   no idle floor and no gap.
    internal TrimThrottle MapRequiredThrust(double altitudeM, double speedMps, double requiredThrustN)
    {
        if (!double.IsFinite(requiredThrustN))
        {
            throw new ArgumentOutOfRangeException(nameof(requiredThrustN), "Required thrust must be finite.");
        }

        if (!double.IsFinite(altitudeM) || altitudeM < 0 || altitudeM > 86_000)
        {
            throw new ArgumentOutOfRangeException(nameof(altitudeM),
                "Altitude must be finite and within the atmosphere model.");
        }

        if (!double.IsFinite(speedMps) || speedMps <= 1)
        {
            throw new ArgumentOutOfRangeException(nameof(speedMps), "Speed must be finite and above 1 m/s.");
        }

        double mach = MachAt(altitudeM, speedMps);
        if (definition.DualRegimePropulsion is { } prop)
        {
            if (!FlightDynamics.Mass(definition, burnedKg).HasFuel)
            {
                // An empty tank delivers no thrust at any command.
                if (requiredThrustN > 0)
                {
                    return new(TrimStatus.ThrottleSaturatedHigh, 1.0, 0.0);
                }

                return requiredThrustN < 0
                    ? new(TrimStatus.ThrottleSaturatedLow, 0.0, 0.0)
                    : new(TrimStatus.Trimmed, 0.0, 0.0);
            }

            prop.Sample(altitudeM, mach, out double idle, out double mil, out _, out double abMax, out _);
            double uMil = prop.MilThrottle;
            double abMin = prop.AbMinFraction;
            TrimStatus status;
            double u;
            if (requiredThrustN <= idle)
            {
                status = requiredThrustN < idle ? TrimStatus.ThrottleSaturatedLow : TrimStatus.Trimmed;
                u = 0.0;
            }
            else if (requiredThrustN <= mil)
            {
                status = TrimStatus.Trimmed;
                u = requiredThrustN == mil ? uMil : uMil * ((requiredThrustN - idle) / (mil - idle));
            }
            else if (!prop.HasAfterburnerTables)
            {
                // u_mil == 1: dry only, so nothing above military thrust is attainable.
                status = TrimStatus.ThrottleSaturatedHigh;
                u = 1.0;
            }
            else if (abMin >= 1.0)
            {
                // Binary afterburner: every u > u_mil gives T_ab_max. The gap is (T_mil, T_ab_max) open on the
                // right; T_ab_max itself is Trimmed at u = 1.0, pinned analytically.
                if (requiredThrustN < abMax)
                {
                    status = TrimStatus.AfterburnerLightOffGap;
                    u = uMil;
                }
                else if (requiredThrustN > abMax)
                {
                    status = TrimStatus.ThrottleSaturatedHigh;
                    u = 1.0;
                }
                else
                {
                    status = TrimStatus.Trimmed;
                    u = 1.0;
                }
            }
            else if (requiredThrustN > abMax)
            {
                status = TrimStatus.ThrottleSaturatedHigh;
                u = 1.0;
            }
            else
            {
                // Continuous afterburner branch above the light-off minimum. With ab_min == 0 the branches meet
                // at T_mil, which is already handled as dry above; the joint is continuous from both sides.
                double tMinAb = mil + (abMin * (abMax - mil));
                if (abMin > 0 && requiredThrustN <= tMinAb)
                {
                    status = TrimStatus.AfterburnerLightOffGap;
                    u = uMil;
                }
                else
                {
                    status = TrimStatus.Trimmed;
                    if (requiredThrustN == abMax)
                    {
                        u = 1.0;
                    }
                    else
                    {
                        u = uMil + ((1.0 - uMil) * ((requiredThrustN - tMinAb) / (abMax - tMinAb)));
                        // The afterburner branch is open at T_min_ab. Keep a command above the light-off minimum
                        // strictly above u_mil even when the requirement exceeds T_min_ab by only an ulp.
                        if (u <= uMil)
                        {
                            u = NextUp(uMil);
                        }
                    }
                }
            }

            u = Math.Clamp(u, 0.0, 1.0);
            return new(status, u, DeliveredThrust(altitudeM, speedMps, u));
        }

        // Legacy single-regime engine: T = u * T_available over [0, T_available]; no idle floor or gap.
        if (requiredThrustN < 0)
        {
            return new(TrimStatus.ThrottleSaturatedLow, 0.0, 0.0);
        }

        double full = DeliveredThrust(altitudeM, speedMps, 1.0);
        if (full <= 0)
        {
            return requiredThrustN > 0
                ? new(TrimStatus.ThrottleSaturatedHigh, 1.0, 0.0)
                : new(TrimStatus.Trimmed, 0.0, 0.0);
        }

        if (requiredThrustN > full)
        {
            return new(TrimStatus.ThrottleSaturatedHigh, 1.0, full);
        }

        double command = requiredThrustN / full;
        return new(TrimStatus.Trimmed, command, DeliveredThrust(altitudeM, speedMps, command));
    }

    private static double GetTrim(in Point p, double thrustN, TrimVariable variable) => variable switch
    {
        TrimVariable.Alpha => p.AlphaRad,
        TrimVariable.TurnRate => p.TurnRateRadps,
        TrimVariable.Pitch => p.PitchLin,
        TrimVariable.Roll => p.RollLin,
        TrimVariable.Yaw => p.YawLin,
        _ => thrustN,
    };

    private static void SetTrim(ref Point p, ref double thrustN, TrimVariable variable, double value)
    {
        p = variable switch
        {
            TrimVariable.Alpha => p with { AlphaRad = value },
            TrimVariable.TurnRate => p with { TurnRateRadps = value },
            TrimVariable.Pitch => p with { PitchLin = value },
            TrimVariable.Roll => p with { RollLin = value },
            TrimVariable.Yaw => p with { YawLin = value },
            _ => p,
        };
        if (variable == TrimVariable.Thrust)
        {
            thrustN = value;
        }
    }

    // Residual with the total thrust required along body +X as a free continuous quantity. The virtual thrust is
    // injected through the engine's actual fractions where they can realize it, and the remaining difference is
    // added to body +X force. This is trim-evaluation only; runtime always goes through FlightDynamics.
    private void TrimResidual(double altitudeM, in Point point, double requiredThrustN, Span<double> residual)
    {
        FlightState state = State(altitudeM, point);
        if (definition.DualRegimePropulsion is { } prop)
        {
            double mach = MachAt(altitudeM, point.SpeedMps);
            prop.Sample(altitudeM, mach, out double idle, out double mil, out _, out double abMax, out _);
            double dryFrac;
            double abFrac;
            if (requiredThrustN <= mil)
            {
                dryFrac = Math.Clamp((requiredThrustN - idle) / (mil - idle), 0.0, 1.0);
                abFrac = 0.0;
            }
            else
            {
                dryFrac = 1.0;
                abFrac = prop.HasAfterburnerTables
                    ? Math.Clamp((requiredThrustN - mil) / (abMax - mil), 0.0, 1.0)
                    : 0.0;
            }

            state = state with { Engine = new DualRegimeState(true, dryFrac, abFrac) };
            // An initialized engine delivers exactly ThrustN(dryFrac, abFrac); an empty tank delivers nothing.
            double delivered = FlightDynamics.Mass(definition, burnedKg).HasFuel
                ? prop.ThrustN(altitudeM, mach, dryFrac, abFrac)
                : 0.0;
            ResidualWithThrust(state, point, delivered, requiredThrustN, residual);
            return;
        }

        // Legacy: throttle 0 delivers nothing, so the whole required thrust is the correction.
        ResidualWithThrust(state, point, 0.0, requiredThrustN, residual);
    }

    private void ResidualWithThrust(in FlightState state, in Point point, double deliveredThrustN,
        double requiredThrustN, Span<double> residual)
    {
        var input = new PlayerInput { ThrottleLin = 0, PitchLin = point.PitchLin, RollLin = point.RollLin, YawLin = point.YawLin };
        FlightLoads loads = FlightDynamics.Evaluate(definition, atmosphere, state, input, 0);
        double difference = requiredThrustN - deliveredThrustN;
        if (difference != 0)
        {
            Vec3d force = loads.ForceBodyN;
            loads = loads with { ForceBodyN = new Vec3d(force.X + difference, force.Y, force.Z) };
        }

        WriteResidual(state, point, loads, residual);
    }

    // Damped Newton over the listed aerodynamic unknowns plus the free required thrust, with matching rows.
    // Alpha, surface and rate columns use the same one-sided 1e-6 step as the existing solver. The thrust column
    // is linear in body +X force, so a 1 N one-sided step is exact well above roundoff. The throttle map is never
    // differentiated here: it is inverted analytically after convergence, which keeps the u_mil jump and the
    // binary afterburner plateau out of Newton entirely.
    private bool SolveTrim(double altitudeM, ReadOnlySpan<TrimVariable> variables, ReadOnlySpan<int> rows,
        ref Point point, ref double thrustN)
    {
        int n = variables.Length;
        Span<double> all = stackalloc double[6];
        var matrix = new double[n, n + 1];
        Span<double> step = stackalloc double[6];
        Span<double> moved = stackalloc double[6];
        for (int iteration = 0; iteration < 60; iteration++)
        {
            TrimResidual(altitudeM, point, thrustN, all);
            double error = Norm(all, rows);
            if (error <= TrimResidualTarget)
            {
                return true;
            }

            for (int r = 0; r < n; r++)
            {
                matrix[r, n] = -all[rows[r]];
            }

            for (int c = 0; c < n; c++)
            {
                TrimVariable variable = variables[c];
                double h = variable == TrimVariable.Thrust ? 1.0 : 1e-6;
                Point probePoint = point;
                double probeThrust = thrustN;
                SetTrim(ref probePoint, ref probeThrust, variable, GetTrim(point, thrustN, variable) + h);
                TrimResidual(altitudeM, probePoint, probeThrust, moved);
                for (int r = 0; r < n; r++)
                {
                    matrix[r, c] = (moved[rows[r]] - all[rows[r]]) / h;
                }
            }

            if (!Eliminate(matrix, step[..n]))
            {
                return false;
            }

            bool finite = true;
            for (int c = 0; c < n; c++)
            {
                finite &= double.IsFinite(step[c]);
            }

            if (!finite)
            {
                return false;
            }

            bool improved = false;
            for (double scale = 1; scale > 1e-4 && !improved; scale /= 2)
            {
                Point next = point;
                double nextThrust = thrustN;
                for (int c = 0; c < n; c++)
                {
                    TrimVariable variable = variables[c];
                    SetTrim(ref next, ref nextThrust, variable,
                        GetTrim(point, thrustN, variable) + (scale * step[c]));
                }

                if (double.IsFinite(nextThrust) && Math.Abs(next.AlphaRad) < 1.58 && Math.Abs(next.PitchLin) < 20 &&
                    Math.Abs(next.RollLin) < 20 && Math.Abs(next.YawLin) < 20 && Math.Abs(next.TurnRateRadps) < 50)
                {
                    TrimResidual(altitudeM, next, nextThrust, all);
                    if (Norm(all, rows) < error)
                    {
                        point = next;
                        thrustN = nextThrust;
                        improved = true;
                    }
                }
            }

            if (!improved)
            {
                return error <= 2e-9;
            }
        }

        return false;
    }

    private TrimEquilibrium? FinishTrim(double altitudeM, in Point point, double requiredThrustN, double loadFactor,
        ReadOnlySpan<int> rows)
    {
        TrimThrottle projection = MapRequiredThrust(altitudeM, point.SpeedMps, requiredThrustN);
        Span<double> delivered = stackalloc double[6];
        Residual(altitudeM, projection.Throttle, point, delivered);
        double residualNorm = Norm(delivered, rows);
        double symmetryNorm = Norm(delivered, TrimSymmetryRows);
        double fullNorm = Norm(delivered, TrimAllRows);
        // A Trimmed claim needs the attainable command to realize the equilibrium within the contract tolerance.
        if (projection.Status == TrimStatus.Trimmed && residualNorm > TrimAcceptedResidual)
        {
            return null;
        }

        return new TrimEquilibrium(point, altitudeM, loadFactor, projection.Status, projection.Throttle, requiredThrustN,
            projection.DeliveredThrustN, residualNorm, symmetryNorm, fullNorm, OutOfRange(altitudeM, point));
    }

    // Required-throttle level equilibrium: alpha, elevator stick fraction and required thrust solve rows [1,2,4]
    // at fixed altitude and speed with path, bank, turn rate and lateral surfaces zero. Null when no flyable
    // equilibrium is found inside the alpha range and surface travel.
    internal TrimEquilibrium? TrimLevelEquilibrium(double altitudeM, double speedMps)
    {
        ValidateTrimArguments(altitudeM, speedMps, 1.0);
        Point point = new(speedMps, 0.02, 0, 0, 0, 0, 0, 0);
        double requiredThrustN = 0;
        return TryTrimLevel(altitudeM, speedMps, ref point, ref requiredThrustN)
            ? FinishTrim(altitudeM, point, requiredThrustN, 1.0, TrimLongitudinal)
            : null;
    }

    private bool TryTrimLevel(double altitudeM, double speedMps, ref Point point, ref double requiredThrustN)
    {
        double weight = MassKg * GravityMps2;
        double lo = Math.Max(definition.MinimumAlphaRad, -1.45);
        double hi = Math.Min(definition.MaximumAlphaRad, 1.45);
        if (!(hi > lo))
        {
            return false;
        }

        double span = hi - lo;
        double[] alphaGuesses =
        [
            0.02, 0.06, 0.11, 0.18, 0.27, 0.38, -0.03, -0.1, 0.5,
            lo + (0.12 * span), lo + (0.32 * span), lo + (0.55 * span), lo + (0.8 * span),
        ];
        Span<double> seedResidual = stackalloc double[6];
        Span<double> probeResidual = stackalloc double[6];
        foreach (double guess in alphaGuesses)
        {
            double alpha = Math.Clamp(guess, lo, hi);
            var basePoint = new Point(speedMps, alpha, 0, 0, 0, 0, 0, 0);
            TrimResidual(altitudeM, basePoint, 0, seedResidual);
            // Required thrust along body X that balances the along-track force at this incidence.
            FlightState state = State(altitudeM, basePoint);
            double dirY = FrameRotation.Rotate(state.BodyToWorld, new Vec3d(1, 0, 0)).Y;
            if (Math.Abs(dirY) < 1e-4)
            {
                continue;
            }

            double thrustGuess = -(seedResidual[1] * weight) / dirY;
            if (!double.IsFinite(thrustGuess))
            {
                continue;
            }

            // Pitch that zeroes the pitching moment, from a one-sided probe of the elevator response.
            var raised = basePoint with { PitchLin = 0.1 };
            TrimResidual(altitudeM, raised, 0, probeResidual);
            double momentSlope = (probeResidual[4] - seedResidual[4]) / 0.1;
            double pitchGuess = Math.Abs(momentSlope) > 1e-9
                ? Math.Clamp(-seedResidual[4] / momentSlope, -2.5, 2.5)
                : 0.0;
            foreach (double pitch in new[] { pitchGuess, 0.0, 0.2, -0.2 })
            {
                Point candidate = basePoint with { PitchLin = pitch };
                double candidateThrust = thrustGuess;
                if (!SolveTrim(altitudeM, TrimLevelVariables, TrimLongitudinal, ref candidate, ref candidateThrust) ||
                    !Flyable(candidate))
                {
                    continue;
                }

                point = candidate;
                requiredThrustN = candidateThrust;
                return true;
            }
        }

        return false;
    }

    // Required-throttle level turn equilibrium at the load factor, bank = acos(1/loadFactor) as in Turning.
    // Alpha, turn rate, elevator, roll and yaw stick fractions plus the required thrust solve all six coupled
    // equations with Ps = 0. The load factor is walked up from level flight so high bank angles start from a
    // nearby equilibrium. Null when no flyable equilibrium exists.
    internal TrimEquilibrium? TrimTurnEquilibrium(double altitudeM, double speedMps, double loadFactor)
    {
        ValidateTrimArguments(altitudeM, speedMps, loadFactor);
        if (TrimLevelEquilibrium(altitudeM, speedMps) is not { } level)
        {
            return null;
        }

        Point current = level.Point;
        double currentThrust = level.RequiredThrustN;
        if (!TryTrimTurn(altitudeM, speedMps, 1.0, level.Point, level.RequiredThrustN, out current, out currentThrust))
        {
            return null;
        }

        double load = 1.0;
        double increment = 0.25;
        int guard = 0;
        while (load < loadFactor - 1e-12 && guard++ < 4000)
        {
            double next = Math.Min(loadFactor, load + increment);
            if (TryTrimTurn(altitudeM, speedMps, next, current, currentThrust, out Point candidate, out double candidateThrust))
            {
                load = next;
                current = candidate;
                currentThrust = candidateThrust;
                increment = Math.Min(0.25, increment * 1.5);
            }
            else
            {
                increment *= 0.5;
                if (increment < 1e-3)
                {
                    return null;
                }
            }
        }

        return load < loadFactor - 1e-12
            ? null
            : FinishTrim(altitudeM, current, currentThrust, loadFactor, TrimAllRows);
    }

    private bool TryTrimTurn(double altitudeM, double speedMps, double loadFactor, in Point seed, double seedThrustN,
        out Point point, out double thrustN)
    {
        double bank = Math.Acos(1.0 / loadFactor);
        double turnRate = loadFactor > 1 ? GravityMps2 * Math.Tan(bank) / speedMps : 0.0;
        Point candidate = seed with
        {
            SpeedMps = speedMps,
            PathRad = 0,
            BankRad = bank,
            TurnRateRadps = turnRate,
        };
        double candidateThrust = seedThrustN;
        if (!SolveTrim(altitudeM, TrimTurnVariables, TrimAllRows, ref candidate, ref candidateThrust) ||
            !Flyable(candidate))
        {
            point = default;
            thrustN = 0;
            return false;
        }

        point = candidate;
        thrustN = candidateThrust;
        return true;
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
        double thrust;
        if (definition.DualRegimePropulsion is { } prop)
        {
            // Maximum-power performance uses full throttle: full dry power plus full afterburner when fitted,
            // matching the throttle = 1 path through Evaluate. An empty tank delivers nothing.
            thrust = FlightDynamics.Mass(definition, burnedKg).HasFuel
                ? prop.ThrustN(altitudeM, mach, 1.0, prop.HasAfterburnerTables ? 1.0 : 0.0)
                : 0.0;
        }
        else
        {
            thrust = definition.MaximumThrustN *
                (definition.ThrustTable is { } table ? table.Evaluate(altitudeM, mach) : 1);
        }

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
