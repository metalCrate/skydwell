using System;
using SimCore.Contracts;

namespace SimCore;

internal readonly record struct FlightSetup(AirframeDefinition Definition, IAtmosphereService Atmosphere,
    string AirframePath, string AtmospherePath)
{
    // Set only for an airframe that uses the ground.
    public ITerrainService? Terrain { get; init; }
    public string? TerrainPath { get; init; }
}

internal readonly record struct FlightLoads(Vec3d ForceBodyN, Vec3d MomentBodyNm)
{
    // Which table variables were held at an edge. A report, not state.
    public AeroRanges OutOfRange { get; init; }
}

internal sealed record LandingGear(Vec3d Nose, Vec3d Main, double Spring, double Damping, double Mu,
    double SlipSpeed, double Area, double DeltaCd0);

internal static class FlightDynamics
{
    internal static FlightLoads Evaluate(AirframeDefinition definition, IAtmosphereService atmosphere,
        in FlightState state, in PlayerInput input, double timeS)
    {
        TailFlowState tail = state.TailFlow;
        return Evaluate(definition, atmosphere, state, input, timeS, 0, ref tail);
    }

    internal static FlightLoads Evaluate(AirframeDefinition definition, IAtmosphereService atmosphere,
        in FlightState state, in PlayerInput input, double timeS, double dt, ref TailFlowState tail,
        ITerrainService? terrain = null)
    {
        DualRegimeTick engine = definition.DualRegimePropulsion is { } dual
            ? AdvanceDualRegime(dual, definition.Fuel, atmosphere, state, input.ThrottleLin, timeS, dt)
            : default;
        return EvaluateCore(definition, atmosphere, state, input, timeS, dt, ref tail, terrain, in engine);
    }

    private static FlightLoads EvaluateCore(AirframeDefinition definition, IAtmosphereService atmosphere,
        in FlightState state, in PlayerInput input, double timeS, double dt, ref TailFlowState tail,
        ITerrainService? terrain, in DualRegimeTick engine)
    {
        MassProperties mass = Mass(definition, state.FuelBurnedKg);
        var query = new StationQuery(atmosphere, state, timeS, dt, mass.CgXM);
        Vec3d forceBodyN;
        if (definition.DualRegimePropulsion is not null)
        {
            // Dual regime: actual post-lag power fractions drive thrust; the legacy thrust, table and
            // lag slots are zero placeholders and never read. An empty tank gives no thrust.
            forceBodyN = new Vec3d(engine.ThrustN, 0, 0);
        }
        else
        {
            double throttle = definition.ThrustLagS > 0
                ? Spool(definition, state.Thrust, input, dt).ThrottleLin
                : Math.Clamp(input.ThrottleLin, 0, 1);
            if (!mass.HasFuel)
            {
                throttle = 0;
            }

            // The table scales the thrust of the running (spooled) throttle. Fuel flow does not follow it.
            double available = definition.ThrustTable is { } table
                ? definition.MaximumThrustN * TableMultiplier(table, atmosphere, state, timeS)
                : definition.MaximumThrustN;
            forceBodyN = new Vec3d(available * throttle, 0, 0);
        }

        var loads = new FlightLoads(forceBodyN, default);
        if (input.GearDown && definition.Gear is { } gear)
        {
            AtmosphereSample air = atmosphere.Sample(state.PositionM, timeS);
            Vec3d flow = FrameRotation.Rotate(FrameRotation.Inverse(state.BodyToWorld),
                Subtract(state.VelocityMps, air.WindMps));
            double drag = -0.5 * air.DensityKgM3 * Length(flow) * gear.Area * gear.DeltaCd0;
            loads = loads with { ForceBodyN = Add(loads.ForceBodyN, Scale(flow, drag)) };
            if (terrain is not null)
            {
                double brake = Math.Clamp(input.BrakeLin, 0, 1);
                Wheel(gear, gear.Nose, 0, query, terrain, ref loads);
                Wheel(gear, gear.Main, brake, query, terrain, ref loads);
                Wheel(gear, new Vec3d(gear.Main.X, -gear.Main.Y, gear.Main.Z), brake, query, terrain, ref loads);
            }
        }

        double roll = Math.Clamp(input.RollLin, -1, 1);
        double pitch = Math.Clamp(input.PitchLin, -1, 1);
        double yaw = Math.Clamp(input.YawLin, -1, 1);

        if (definition.Aerodynamics is { } tables)
        {
            var surfaces = new SurfaceLimits(roll * tables.Limits.RollRad, pitch * tables.Limits.PitchRad,
                yaw * tables.Limits.YawRad);
            return AddTables(definition, tables, surfaces, query, loads);
        }

        StationQuery wing = terrain is null ? query : query with { Terrain = terrain, GroundEffect = definition.GroundEffect };
        AddStation(definition.LeftWing, roll, false, wing, ref loads);
        AddStation(definition.RightWing, -roll, false, wing, ref loads);
        TailFlowSample horizontal = AddStation(definition.HorizontalTail, -pitch, false, query, ref loads,
            tail.Horizontal, definition.HorizontalTailLagS);
        TailFlowSample vertical = AddStation(definition.VerticalTail, yaw, true, query, ref loads,
            tail.Vertical, definition.VerticalTailLagS);
        AddStation(definition.Fuselage, 0, false, query, ref loads);
        tail = new TailFlowState(horizontal, vertical);
        return loads;
    }

    private static void Wheel(LandingGear gear, Vec3d point, double brake, in StationQuery query,
        ITerrainService terrain, ref FlightLoads loads)
    {
        FlightState state = query.State;
        Vec3d arm = Subtract(point, new Vec3d(query.CgXM, 0, 0));
        Vec3d position = Add(state.PositionM, FrameRotation.Rotate(state.BodyToWorld, arm));
        var surface = terrain.SampleSurface(position.X, position.Y);
        double depth = (surface.HeightM - position.Z) * surface.Normal.Z;
        if (depth <= 0)
        {
            return;
        }

        Quatd inverse = FrameRotation.Inverse(state.BodyToWorld);
        Vec3d normal = FrameRotation.Rotate(inverse, surface.Normal);
        Vec3d velocity = Add(FrameRotation.Rotate(inverse, state.VelocityMps), Cross(state.BodyRatesRadps, arm));
        double support = Math.Max(0, gear.Spring * depth - gear.Damping * Dot(velocity, normal));
        Vec3d side = SimMath.SafeNormalize(Cross(new Vec3d(1, 0, 0), normal));
        Vec3d forward = Cross(normal, side);
        double lateral = Math.Clamp(Dot(velocity, side) / gear.SlipSpeed, -1, 1);
        double longitudinal = brake * Math.Clamp(Dot(velocity, forward) / gear.SlipSpeed, -1, 1);
        Vec3d slip = Add(Scale(side, lateral), Scale(forward, longitudinal));
        double limit = Math.Max(1, double.Hypot(lateral, longitudinal));
        Vec3d force = Add(Scale(normal, support), Scale(slip, -gear.Mu * support / limit));
        loads = new FlightLoads(Add(loads.ForceBodyN, force), Add(loads.MomentBodyNm, Cross(arm, force)));
    }

    internal static int GearSteps(double dt) => (int)Math.Clamp(Math.Ceiling(dt * 120), 1, 1024);

    private static double Dot(Vec3d a, Vec3d b) => a.X * b.X + a.Y * b.Y + a.Z * b.Z;

    // Whole-aircraft coefficients act at the CG, with moments moved there from their reference exactly once.
    private static FlightLoads AddTables(AirframeDefinition definition, AerodynamicTables tables, SurfaceLimits surfaces,
        in StationQuery query, FlightLoads loads)
    {
        FlightState state = query.State;
        AtmosphereSample air = query.Atmosphere.Sample(state.PositionM, query.TimeS);
        Vec3d flow = FrameRotation.Rotate(FrameRotation.Inverse(state.BodyToWorld),
            Subtract(state.VelocityMps, air.WindMps));
        double speed = Length(flow);
        if (speed == 0)
        {
            return loads;
        }

        ReferenceGeometry size = tables.Reference;
        Vec3d rates = state.BodyRatesRadps;
        double half = 0.5 / speed;
        double alphaRad = Math.Atan2(flow.Z, flow.X);
        double betaRad = Math.Atan2(flow.Y, double.Hypot(flow.X, flow.Z));
        double mach = speed / air.SpeedOfSoundMps;
        AeroCoefficients c = tables.Evaluate(new AeroInputs(alphaRad, betaRad, surfaces.PitchRad, surfaces.RollRad,
            surfaces.YawRad, mach, rates.X * size.SpanM * half, rates.Y * size.ChordM * half,
            rates.Z * size.SpanM * half));
        if (definition.HasMachCorrections)
        {
            // Whole-aircraft Mach AC shift and wave drag, applied once on top of the base table result.
            c = definition.MachCorrections!.ApplyToBase(in c, alphaRad, betaRad, mach);
        }

        double pressureArea = 0.5 * air.DensityKgM3 * speed * speed * size.AreaM2;
        var force = new Vec3d(pressureArea * c.Cx, pressureArea * c.Cy, pressureArea * c.Cz);
        var moment = new Vec3d(pressureArea * size.SpanM * c.Cl, pressureArea * size.ChordM * c.Cm,
            pressureArea * size.SpanM * c.Cn);
        Vec3d arm = Subtract(tables.MomentReferenceM, new Vec3d(query.CgXM, 0, 0));
        return new FlightLoads(Add(loads.ForceBodyN, force),
            Add(loads.MomentBodyNm, Add(moment, Cross(arm, force))))
        { OutOfRange = c.OutOfRange };
    }

    internal static FlightState Step(FlightSetup setup, in FlightState state, in PlayerInput input, double timeS, double dt) =>
        Step(setup, state, input, timeS, dt, out _);

    internal static FlightState Step(FlightSetup setup, in FlightState state, in PlayerInput input, double timeS, double dt,
        out AeroRanges outOfRange)
    {
        int count = input.GearDown && setup.Definition.Gear is not null && setup.Terrain is not null
            ? GearSteps(dt) : 1;
        double h = dt / count;
        FlightState current = state;
        outOfRange = default;
        for (int i = 0; i < count; i++)
        {
            current = Integrate(setup, current, input, timeS + i * h, h, out AeroRanges ranges);
            outOfRange |= ranges;
        }

        return current;
    }

    private static FlightState Integrate(FlightSetup setup, in FlightState state, in PlayerInput input,
        double timeS, double dt, out AeroRanges outOfRange)
    {
        const double gravityMps2 = 9.80665;
        AirframeDefinition definition = setup.Definition;
        TailFlowState tail = state.TailFlow;
        ControlState control = default;
        PlayerInput surfaces = input;
        if (definition.Control is { } law)
        {
            control = ControlLaws.Update(law, definition, setup.Atmosphere, state, input, timeS, dt);
            surfaces = input with { PitchLin = control.PitchLin, RollLin = control.RollLin, YawLin = control.YawLin };
        }

        // One engine advance and one shared table sample per tick feeds both thrust and fuel burn.
        DualRegimeTick engine = definition.DualRegimePropulsion is { } dual
            ? AdvanceDualRegime(dual, definition.Fuel, setup.Atmosphere, state, input.ThrottleLin, timeS, dt)
            : default;
        FlightLoads loads = EvaluateCore(definition, setup.Atmosphere, state, surfaces, timeS, dt, ref tail,
            setup.Terrain, in engine);
        outOfRange = loads.OutOfRange;
        MassProperties mass = Mass(definition, state.FuelBurnedKg);
        Vec3d accelerationMps2 = Add(Scale(FrameRotation.Rotate(state.BodyToWorld, loads.ForceBodyN), 1 / mass.MassKg),
            new Vec3d(0, 0, -gravityMps2));
        Vec3d velocity = Add(state.VelocityMps, Scale(accelerationMps2, dt));
        if (definition.Control is not null)
        {
            // The next tick feeds back this tick's aerodynamic load factor.
            control = control with { LoadFactorLin = -loads.ForceBodyN.Z / (mass.MassKg * gravityMps2) };
        }

        Vec3d rates = AdvanceRates(mass, state.BodyRatesRadps, loads.MomentBodyNm, dt);
        double rate = Length(rates);
        double halfAngle = rate * (dt * 0.5);
        var attitude = state.BodyToWorld;
        if (rate > 0)
        {
            (double sine, double cosine) = Math.SinCos(halfAngle);
            var delta = new Quatd(sine * (rates.X / rate), sine * (rates.Y / rate), sine * (rates.Z / rate), cosine);
            attitude = Normalize(FrameRotation.Multiply(attitude, delta));
        }

        var next = new FlightState(Add(state.PositionM, Scale(velocity, dt)), velocity, attitude, rates)
        {
            TailFlow = tail,
            Control = control,
            Thrust = definition.ThrustLagS > 0 ? Spool(definition, state.Thrust, input, dt) : default,
            FuelBurnedKg = Burn(definition, state, input, dt, in engine),
            Engine = engine.State,
        };
        if (!IsFinite(next) || !double.IsFinite(halfAngle))
        {
            throw new InvalidOperationException("The airframe tick produced a nonfinite state.");
        }

        return next;
    }

    // One explicit step of Euler's equations. A zero product of inertia keeps the principal-axis arithmetic, so
    // existing replay digests stay bit-identical.
    internal static Vec3d AdvanceRates(in MassProperties mass, Vec3d rates, Vec3d momentNm, double dt)
    {
        Vec3d inertia = mass.InertiaKgM2;
        double product = mass.ProductXzKgM2;
        var momentum = new Vec3d(inertia.X * rates.X, inertia.Y * rates.Y, inertia.Z * rates.Z);
        if (product != 0)
        {
            momentum = new Vec3d(momentum.X - product * rates.Z, momentum.Y, momentum.Z - product * rates.X);
        }

        Vec3d torque = Subtract(momentNm, Cross(rates, momentum));
        if (product == 0)
        {
            return Add(rates, new Vec3d(dt * (torque.X / inertia.X), dt * (torque.Y / inertia.Y), dt * (torque.Z / inertia.Z)));
        }

        double determinant = inertia.X * inertia.Z - product * product;
        return Add(rates, new Vec3d(dt * ((inertia.Z * torque.X + product * torque.Z) / determinant),
            dt * (torque.Y / inertia.Y), dt * ((product * torque.X + inertia.X * torque.Z) / determinant)));
    }

    private static double TableMultiplier(ThrustTable table, IAtmosphereService atmosphere, in FlightState state,
        double timeS)
    {
        AtmosphereSample air = atmosphere.Sample(state.PositionM, timeS);
        double mach = Length(Subtract(state.VelocityMps, air.WindMps)) / air.SpeedOfSoundMps;
        return table.Evaluate(atmosphere.GeometricAltitudeM(state.PositionM), mach);
    }

    internal readonly record struct MassProperties(double MassKg, Vec3d InertiaKgM2, double CgXM, bool HasFuel,
        double ProductXzKgM2);

    // Engine state written back to FlightState.Engine and the body-X thrust / fuel flow it produced.
    internal readonly record struct DualRegimeTick(DualRegimeState State, double ThrustN, double MassFlowKgPerS,
        bool HasFuel);

    // Quasi-static: mass, inertia and CG follow the remaining fuel. Their rates of change are neglected.
    internal static MassProperties Mass(AirframeDefinition definition, double burnedKg)
    {
        if (definition.Fuel is not { } tank)
        {
            return new MassProperties(definition.MassKg, definition.InertiaKgM2, 0, true, definition.ProductXzKgM2);
        }

        double remainingKg = Math.Max(tank.CapacityKg - burnedKg, 0);
        double fraction = remainingKg / tank.CapacityKg;
        Vec3d empty = definition.InertiaKgM2;
        Vec3d full = tank.FullInertiaKgM2;
        return new MassProperties(definition.MassKg + remainingKg, new Vec3d(double.Lerp(empty.X, full.X, fraction),
            double.Lerp(empty.Y, full.Y, fraction), double.Lerp(empty.Z, full.Z, fraction)),
            tank.FullCgShiftXM * fraction, remainingKg > 0,
            double.Lerp(definition.ProductXzKgM2, definition.FullProductXzKgM2, fraction));
    }

    // Fuel flow is proportional to the throttle the engine is running at on the legacy path; on the dual
    // path it follows the TSFC mass flow of the actual post-lag power fractions.
    private static double Burn(AirframeDefinition definition, in FlightState state, in PlayerInput input, double dt,
        in DualRegimeTick engine)
    {
        if (definition.Fuel is not { } tank)
        {
            return 0;
        }

        if (definition.HasDualRegimePropulsion)
        {
            // The increment is capped by the remaining tank capacity; an empty tank has zero mass flow.
            return Math.Min(state.FuelBurnedKg + (engine.MassFlowKgPerS * dt), tank.CapacityKg);
        }

        double throttle = definition.ThrustLagS > 0
            ? Spool(definition, state.Thrust, input, dt).ThrottleLin
            : Math.Clamp(input.ThrottleLin, 0, 1);
        return Math.Min(state.FuelBurnedKg + (tank.MaximumFlowKgPerS * throttle * dt), tank.CapacityKg);
    }

    // Actual state and outputs of the dual-regime engine for one tick. The first tick starts at the
    // commanded split; later ticks follow the four first-order lag constants. A nonpositive dt with an
    // initialized engine holds the stored fractions, so a trim evaluation at dt = 0 is stationary.
    internal static DualRegimeTick AdvanceDualRegime(DualRegimePropulsion dual, FuelSystem? tank,
        IAtmosphereService atmosphere, in FlightState state, double throttleLin, double timeS, double dt)
    {
        dual.CommandFractions(throttleLin, out double dryCmd, out double abCmd);
        DualRegimeState previous = state.Engine;
        double dryFrac = previous.Initialized
            ? Lag(previous.DryPowerFrac, dryCmd, dt, dual.DryLagUpS, dual.DryLagDownS)
            : dryCmd;
        double abFrac = previous.Initialized
            ? Lag(previous.AbPowerFrac, abCmd, dt, dual.AbLagUpS, dual.AbLagDownS)
            : abCmd;

        // One shared bilinear sample over all five tables at the current geometric altitude and Mach.
        AtmosphereSample air = atmosphere.Sample(state.PositionM, timeS);
        double mach = Length(Subtract(state.VelocityMps, air.WindMps)) / air.SpeedOfSoundMps;
        double altitudeM = atmosphere.GeometricAltitudeM(state.PositionM);
        dual.Sample(altitudeM, mach, out double tIdle, out double tMil, out double tsfcDry, out double tabMax,
            out double tsfcAb);
        double dry = Math.Clamp(dryFrac, 0.0, 1.0);
        double ab = dual.HasAfterburnerTables ? Math.Clamp(abFrac, 0.0, 1.0) : 0.0;
        double tDry = tIdle + (dry * (tMil - tIdle));
        double tAb = dual.HasAfterburnerTables ? ab * (tabMax - tMil) : 0.0;
        double thrustN = tDry + tAb;
        double massFlowKgPerS = (tsfcDry * tDry) + (ab * ((tsfcAb * tabMax) - (tsfcDry * tMil)));

        // Mirror the legacy empty-tank rule: no thrust and no burn once no fuel remains, while the
        // fractions themselves keep following their commands so the state stays continuous and hashable.
        bool hasFuel = tank is { } fuel && Math.Max(fuel.CapacityKg - state.FuelBurnedKg, 0) > 0;
        return new DualRegimeTick(new DualRegimeState(true, dryFrac, abFrac),
            hasFuel ? thrustN : 0.0, hasFuel ? massFlowKgPerS : 0.0, hasFuel);
    }

    // First-order lag toward the command. The up and down time constants are independent; a zero time
    // constant snaps to the command, and an unchanged command or nonpositive dt keeps the fraction.
    private static double Lag(double previous, double command, double dt, double lagUpS, double lagDownS)
    {
        if (command == previous || !(dt > 0))
        {
            return previous;
        }

        double tau = command > previous ? lagUpS : lagDownS;
        if (!(tau > 0))
        {
            return command;
        }

        return double.Lerp(previous, command, -double.ExpM1(-dt / tau));
    }

    // First-order engine response. The first tick starts the engine at the commanded throttle.
    private static ThrustSample Spool(AirframeDefinition definition, ThrustSample previous, in PlayerInput input, double dt)
    {
        double command = Math.Clamp(input.ThrottleLin, 0, 1);
        return new ThrustSample(true, previous.Initialized
            ? double.Lerp(previous.ThrottleLin, command, -double.ExpM1(-dt / definition.ThrustLagS))
            : command);
    }

    internal static FlightState Prepare(in FlightState state)
    {
        if (!IsFinite(state))
        {
            throw new ArgumentOutOfRangeException(nameof(state));
        }

        return state with { BodyToWorld = Normalize(state.BodyToWorld) };
    }

    private readonly record struct StationQuery(IAtmosphereService Atmosphere, FlightState State, double TimeS, double Dt, double CgXM)
    {
        // Set for the wing halves of an airframe in ground effect.
        public ITerrainService? Terrain { get; init; }
        public GroundEffect? GroundEffect { get; init; }
    }

    // McCormick's induced-drag factor over height above the surface, and lift raised toward the declared gain.
    internal static (double Lift, double InducedDrag) GroundFactors(in GroundEffect effect, double heightM)
    {
        double ratio = 16 * Math.Max(heightM, 0) / effect.SpanM;
        double induced = ratio * ratio / (1 + (ratio * ratio));
        return (1 + (effect.LiftGainLin * (1 - induced)), induced);
    }

    private static TailFlowSample AddStation(AeroStation station, double control, bool vertical,
        in StationQuery query, ref FlightLoads loads, TailFlowSample previous = default, double lagS = 0)
    {
        FlightState state = query.State;
        Vec3d arm = Subtract(station.OffsetM, new Vec3d(query.CgXM, 0, 0));
        Vec3d samplePosition = Add(state.PositionM, FrameRotation.Rotate(state.BodyToWorld, arm));
        AtmosphereSample air = query.Atmosphere.Sample(samplePosition, query.TimeS);
        Vec3d flow = Add(FrameRotation.Rotate(FrameRotation.Inverse(state.BodyToWorld),
            Subtract(state.VelocityMps, air.WindMps)), Cross(state.BodyRatesRadps, arm));
        double speed = Length(flow);
        if (speed == 0)
        {
            return lagS > 0 ? previous : default;
        }

        double incidence = vertical ? Math.Atan2(flow.Y, double.Hypot(flow.X, flow.Z)) : Math.Atan2(flow.Z, flow.X);
        TailFlowSample filtered = default;
        if (lagS > 0)
        {
            double weight = -double.ExpM1(-query.Dt / lagS);
            if (previous.Initialized)
            {
                incidence = double.Lerp(previous.IncidenceRad, incidence, weight);
            }

            filtered = new TailFlowSample(true, incidence);
        }

        double effectiveIncidence = incidence + control * station.ControlLimitRad;
        double mach = station.Mach is null ? 0 : speed / air.SpeedOfSoundMps;
        PolarCoefficients polar = StationPolar.Evaluate(station, effectiveIncidence, mach);
        double pressureArea = 0.5 * air.DensityKgM3 * speed * speed * station.AreaM2;
        double lift = polar.Lift;
        double drag = polar.Drag;
        if (query.Terrain is { } ground && query.GroundEffect is { } effect)
        {
            double height = samplePosition.Z - ground.SampleSurface(samplePosition.X, samplePosition.Y).HeightM;
            (double liftFactor, double inducedFactor) = GroundFactors(effect, height);
            lift *= liftFactor;
            drag -= (1 - inducedFactor) * polar.Induced;
        }

        var flowUnit = new Vec3d(flow.X / speed, flow.Y / speed, flow.Z / speed);
        Vec3d liftDirection = vertical ? new Vec3d(flowUnit.Y, -flowUnit.X, 0) : new Vec3d(flowUnit.Z, 0, -flowUnit.X);
        Vec3d load = Add(Scale(flowUnit, -pressureArea * drag), Scale(SimMath.SafeNormalize(liftDirection), pressureArea * lift));
        loads = new FlightLoads(Add(loads.ForceBodyN, load), Add(loads.MomentBodyNm, Cross(arm, load)));
        return filtered;
    }

    private static bool IsFinite(in FlightState state) =>
        AtmosphereService.IsFinite(state.PositionM) && AtmosphereService.IsFinite(state.VelocityMps) &&
        AtmosphereService.IsFinite(state.BodyRatesRadps) && double.IsFinite(state.BodyToWorld.X) &&
        double.IsFinite(state.BodyToWorld.Y) && double.IsFinite(state.BodyToWorld.Z) && double.IsFinite(state.BodyToWorld.W) &&
        double.IsFinite(state.TailFlow.Horizontal.IncidenceRad) && double.IsFinite(state.TailFlow.Vertical.IncidenceRad) &&
        double.IsFinite(state.Thrust.ThrottleLin) && double.IsFinite(state.FuelBurnedKg) &&
        double.IsFinite(state.Engine.DryPowerFrac) && double.IsFinite(state.Engine.AbPowerFrac) &&
        double.IsFinite(state.Control.PitchLin) && double.IsFinite(state.Control.RollLin) &&
        double.IsFinite(state.Control.YawLin) && double.IsFinite(state.Control.PitchIntegralLin) &&
        double.IsFinite(state.Control.LoadFactorLin);

    private static Quatd Normalize(Quatd q)
    {
        double scale = Math.Max(Math.Max(Math.Abs(q.X), Math.Abs(q.Y)), Math.Max(Math.Abs(q.Z), Math.Abs(q.W)));
        if (scale == 0 || !double.IsFinite(scale))
        {
            throw new ArgumentOutOfRangeException(nameof(q), "The attitude must be finite and nonzero.");
        }

        double x = q.X / scale;
        double y = q.Y / scale;
        double z = q.Z / scale;
        double w = q.W / scale;
        double length = Math.Sqrt(x * x + y * y + z * z + w * w);
        return new Quatd(x / length, y / length, z / length, w / length);
    }

    private static double Length(Vec3d a) => double.Hypot(double.Hypot(a.X, a.Y), a.Z);

    private static Vec3d Add(Vec3d a, Vec3d b) => new(a.X + b.X, a.Y + b.Y, a.Z + b.Z);

    private static Vec3d Subtract(Vec3d a, Vec3d b) => new(a.X - b.X, a.Y - b.Y, a.Z - b.Z);

    private static Vec3d Scale(Vec3d a, double s) => new(a.X * s, a.Y * s, a.Z * s);

    private static Vec3d Cross(Vec3d a, Vec3d b) =>
        new(a.Y * b.Z - a.Z * b.Y, a.Z * b.X - a.X * b.Z, a.X * b.Y - a.Y * b.X);
}
