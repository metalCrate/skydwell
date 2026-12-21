using System;
using System.Collections.Generic;
using System.IO;
using System.Linq;
using SimCli;
using SimCore;
using SimCore.Contracts;
using Xunit;

namespace SimTests;

// MilSim Track B1: dual-regime dry/afterburner propulsion runtime (B1_3) and the whole-aircraft
// Mach correction wiring in FlightDynamics.AddTables. Legacy airframes without the dual block are
// covered by B1LegacyGoldenTests; the sanity checks here only guard the immediate code path.
public sealed class DualRegimePropulsionTests
{
    private const double Dt = 1.0 / 120;
    private const double SpeedOfSoundMps = 340.0;
    private const double GravityMps2 = 9.80665;

    // Dyadic TSFC and integer thrusts keep every bilinear blend and the thrust/fuel formulas exact
    // in binary floating point at the knots and at the half/quarter-knot test points.
    private static readonly double[] Altitudes = [0, 10000];
    private static readonly double[] Machs = [0.0, 1.0, 2.0];
    private static readonly double[] Idle = [3000, 3600, 4200, 1200, 1500, 1800];
    private static readonly double[] Mil = [9000, 10800, 12600, 3600, 4500, 5400];
    private static readonly double[] AbMax = [24000, 27000, 30000, 9600, 11400, 13200];
    private static readonly double[] TsfcDry =
        [6 / 65536.0, 7 / 65536.0, 8 / 65536.0, 5 / 65536.0, 6 / 65536.0, 7 / 65536.0];
    private static readonly double[] TsfcAb =
        [20 / 65536.0, 21 / 65536.0, 22 / 65536.0, 19 / 65536.0, 20 / 65536.0, 21 / 65536.0];
    private static readonly FuelSystem Tank = new(400, 0, new Vec3d(1800, 2300, 3400), 0.3);

    private static readonly double[] DenseMachs =
        [0.80, 0.85, 0.90, 0.95, 1.00, 1.05, 1.10, 1.15, 1.20, 1.25];

    // ---------------------------------------------------------------------------------------------
    // Throttle split and first-order power-fraction state.
    // ---------------------------------------------------------------------------------------------

    [Fact]
    public void CommandSplitIsSingleValuedAtDetentsAndClampsTheThrottle()
    {
        DualRegimePropulsion engine = Engine(0.8, 0.0);
        (double Throttle, double Dry, double Ab)[] cases =
        [
            (-0.5, 0.0, 0.0), (0.0, 0.0, 0.0), (0.2, 0.25, 0.0), (0.4, 0.5, 0.0), (0.799999, 0.99999875, 0.0),
            (0.8, 1.0, 0.0), (0.800001, 1.0, 0.000005), (0.85, 1.0, 0.25), (0.9, 1.0, 0.5), (0.95, 1.0, 0.75),
            (1.0, 1.0, 1.0), (1.5, 1.0, 1.0),
        ];
        foreach ((double throttle, double dry, double ab) in cases)
        {
            engine.CommandFractions(throttle, out double dryCmd, out double abCmd);
            Assert.Equal(dry, dryCmd, 12);
            Assert.Equal(ab, abCmd, 12);
        }

        // ab_min_fraction raises the first afterburner detent, never the dry side of u_mil.
        DualRegimePropulsion withFloor = Engine(0.8, 0.25);
        withFloor.CommandFractions(0.8, out double floorDryAtDetent, out double floorAbAtDetent);
        Assert.Equal(1.0, floorDryAtDetent, 12);
        Assert.Equal(0.0, floorAbAtDetent, 12);
        withFloor.CommandFractions(0.800000001, out double floorDry, out double floorAb);
        Assert.Equal(1.0, floorDry, 12);
        Assert.Equal(0.25, floorAb, 6);
        withFloor.CommandFractions(0.9, out _, out double floorMid);
        Assert.Equal(0.625, floorMid, 12);
        withFloor.CommandFractions(1.0, out _, out double floorFull);
        Assert.Equal(1.0, floorFull, 12);

        // A dry-only engine (u_mil == 1) never leaves the dry side.
        DualRegimePropulsion dryOnly = Engine(1.0, 0.0);
        dryOnly.CommandFractions(0.3, out double dryLow, out double abLow);
        Assert.Equal(0.3, dryLow, 12);
        Assert.Equal(0.0, abLow, 12);
        dryOnly.CommandFractions(1.0, out double dryHigh, out double abHigh);
        Assert.Equal(1.0, dryHigh, 12);
        Assert.Equal(0.0, abHigh, 12);
        dryOnly.CommandFractions(2.0, out double dryClamped, out double abClamped);
        Assert.Equal(1.0, dryClamped, 12);
        Assert.Equal(0.0, abClamped, 12);
    }

    [Fact]
    public void NoHysteresisAcrossTheMilitaryDetentInTheRuntime()
    {
        // dry up 0.5 / down 0.7, AB up 0.3 / down 0.4.
        DualRegimePropulsion engine = Engine();
        AirframeDefinition definition = DualAirframe(engine);
        var setup = new FlightSetup(definition, new TestAir(), "airframe.simdef", "air.simdef");

        // Sit just above the detent from idle: the AB fraction starts at its tiny command, not at ab_min.
        FlightState idle = State(new Vec3d(60, 0, 0));
        FlightState justAbove = FlightDynamics.Step(setup, idle, new PlayerInput { ThrottleLin = 0.800001 }, 0, Dt);
        double aboveCommand = 0.000005;
        Assert.Equal(1.0, justAbove.Engine.DryPowerFrac, 12);
        Assert.Equal(aboveCommand, justAbove.Engine.AbPowerFrac, 12);

        // Drop onto the detent itself: u_mil is dry power only, so AB decays toward zero, dry holds 1.
        FlightState onDetent = FlightDynamics.Step(setup, justAbove, new PlayerInput { ThrottleLin = 0.8 }, Dt, Dt);
        Assert.Equal(1.0, onDetent.Engine.DryPowerFrac, 12);
        double expectedDetentAb = justAbove.Engine.AbPowerFrac +
            ((0.0 - justAbove.Engine.AbPowerFrac) * (1 - Math.Exp(-Dt / 0.4)));
        Assert.Equal(expectedDetentAb, onDetent.Engine.AbPowerFrac, 15);

        // Cross back above the detent from the detent: AB rises again from its stored value with the up lag.
        FlightState backAbove = FlightDynamics.Step(setup, onDetent, new PlayerInput { ThrottleLin = 0.800001 }, 2 * Dt, Dt);
        double expectedAb = onDetent.Engine.AbPowerFrac + ((aboveCommand - onDetent.Engine.AbPowerFrac) * (1 - Math.Exp(-Dt / 0.3)));
        Assert.Equal(1.0, backAbove.Engine.DryPowerFrac, 12);
        Assert.Equal(expectedAb, backAbove.Engine.AbPowerFrac, 15);

        // The split is a pure function of the current throttle: repeating a sequence repeats the state.
        FlightState first = FlySequence(setup, State(new Vec3d(60, 0, 0)), [0.85, 0.75, 0.85, 0.9, 0.7]);
        FlightState second = FlySequence(setup, State(new Vec3d(60, 0, 0)), [0.85, 0.75, 0.85, 0.9, 0.7]);
        Assert.Equal(first.Engine, second.Engine);
        Assert.Equal(first.FuelBurnedKg, second.FuelBurnedKg);
    }

    [Fact]
    public void AbMinFractionRaisesTheFirstAfterburnerDetentInTheRuntime()
    {
        // ab_min = 0.25: the detent itself is still dry-only, the first AB command is 0.25, and full
        // throttle still reaches AB = 1.
        DualRegimePropulsion engine = Engine(0.8, 0.25);
        AirframeDefinition definition = DualAirframe(engine);
        var air = new TestAir();
        var setup = new FlightSetup(definition, air, "airframe.simdef", "air.simdef");

        FlightState detent = FlightDynamics.Step(setup, State(new Vec3d(60, 0, 0)), new PlayerInput { ThrottleLin = 0.8 }, 0, Dt);
        Assert.Equal(new DualRegimeState(true, 1.0, 0.0), detent.Engine);
        (double detentThrust, double detentFlow) = ExpectedAt(engine, State(new Vec3d(60, 0, 0)), 1.0, 0.0);
        Assert.Equal(detentThrust, FlightDynamics.Evaluate(definition, air, State(new Vec3d(60, 0, 0)), new PlayerInput { ThrottleLin = 0.8 }, 0).ForceBodyN.X, 9);
        Assert.Equal(detentFlow * Dt, detent.FuelBurnedKg, 15);

        // u = 0.9 commands dry 1 and AB 0.625; the first tick above the detent starts the AB lag from 0.
        FlightState above = FlightDynamics.Step(setup, detent, new PlayerInput { ThrottleLin = 0.9 }, Dt, Dt);
        double expectedAb = 0.625 * (1 - Math.Exp(-Dt / 0.3));
        Assert.Equal(1.0, above.Engine.DryPowerFrac, 12);
        Assert.Equal(expectedAb, above.Engine.AbPowerFrac, 15);
        (double aboveThrust, double aboveFlow) = ExpectedAt(engine, detent, 1.0, expectedAb);
        Assert.Equal(aboveThrust, engine.ThrustN(detent.PositionM.Z, Speed(detent) / SpeedOfSoundMps, 1.0, expectedAb), 9);
        Assert.Equal(aboveFlow * Dt, above.FuelBurnedKg - detent.FuelBurnedKg, 15);

        // Full throttle still reaches the full afterburner endpoint.
        FlightState full = FlightDynamics.Step(setup, above, new PlayerInput { ThrottleLin = 1.0 }, 2 * Dt, Dt);
        double expectedFullAb = expectedAb + ((1.0 - expectedAb) * (1 - Math.Exp(-Dt / 0.3)));
        Assert.Equal(1.0, full.Engine.DryPowerFrac, 12);
        Assert.Equal(expectedFullAb, full.Engine.AbPowerFrac, 15);
        (double fullThrust, double fullFlow) = ExpectedAt(engine, above, 1.0, expectedFullAb);
        Assert.Equal(fullThrust, engine.ThrustN(above.PositionM.Z, Speed(above) / SpeedOfSoundMps, 1.0, expectedFullAb), 9);
        Assert.Equal(fullFlow * Dt, full.FuelBurnedKg - above.FuelBurnedKg, 15);
        Assert.True(aboveThrust > detentThrust && fullThrust > aboveThrust);
    }

    [Fact]
    public void FirstTickStartsAtTheCommandThenIndependentDryAndAbLagsFollow()
    {
        const double dryUp = 0.5, dryDown = 0.7, abUp = 0.3, abDown = 0.4;
        DualRegimePropulsion engine = Engine(0.8, 0.0, dryUp, dryDown, abUp, abDown);
        AirframeDefinition definition = DualAirframe(engine);
        var air = new TestAir();
        var setup = new FlightSetup(definition, air, "airframe.simdef", "air.simdef");

        // Tick 0 from a fresh (uninitialized) state: the fractions equal the command split.
        FlightState state0 = State(new Vec3d(60, 0, 0));
        Assert.False(state0.Engine.Initialized);
        var input0 = new PlayerInput { ThrottleLin = 0.4 };
        FlightState state1 = FlightDynamics.Step(setup, state0, input0, 0, Dt);
        Assert.Equal(new DualRegimeState(true, 0.5, 0.0), state1.Engine);
        Assert.Equal(new ThrustSample(false, 0.0), state1.Thrust);
        Assert.Equal(0, state1.Control.PitchLin);
        (double thrust1, double flow1) = Expected(engine, 1000, 60 / SpeedOfSoundMps, 0.5, 0.0);
        double mass0 = 1000 + 400;
        Assert.Equal(60 + ((thrust1 / mass0) * Dt), state1.VelocityMps.X, 12);
        Assert.Equal(0.0, state1.VelocityMps.Y, 12);
        Assert.Equal(flow1 * Dt, state1.FuelBurnedKg, 15);
        Assert.True(thrust1 > 0);

        // Evaluate and Integrate share the pure advance: Evaluate on the same input predicts this tick.
        TailFlowState tail = state0.TailFlow;
        FlightLoads predicted = FlightDynamics.Evaluate(definition, air, state0, input0, 0, Dt, ref tail);
        Assert.Equal(thrust1, predicted.ForceBodyN.X, 9);

        // Tick 1: full afterburner command. Dry rises with dryUp, AB rises from zero with abUp.
        var input1 = new PlayerInput { ThrottleLin = 1.0 };
        FlightLoads loads1 = FlightDynamics.Evaluate(definition, air, state1, input1, Dt, Dt, ref tail);
        FlightState state2 = FlightDynamics.Step(setup, state1, input1, Dt, Dt);
        double dry2 = 0.5 + ((1.0 - 0.5) * (1 - Math.Exp(-Dt / dryUp)));
        double ab2 = 0.0 + ((1.0 - 0.0) * (1 - Math.Exp(-Dt / abUp)));
        Assert.Equal(dry2, state2.Engine.DryPowerFrac, 15);
        Assert.Equal(ab2, state2.Engine.AbPowerFrac, 15);
        Assert.True(state2.Engine.Initialized);
        // Distinct up/down constants: using the down constants here would give a different state.
        Assert.NotEqual(0.5 + ((1.0 - 0.5) * (1 - Math.Exp(-Dt / dryDown))), state2.Engine.DryPowerFrac, 12);
        Assert.NotEqual(0.0 + ((1.0 - 0.0) * (1 - Math.Exp(-Dt / abDown))), state2.Engine.AbPowerFrac, 12);
        // Both channels are mid-transient and differ from the command targets.
        Assert.True(state2.Engine.DryPowerFrac < 1.0 && state2.Engine.AbPowerFrac < 1.0);

        (double thrust2, double flow2) = ExpectedAt(engine, state1, dry2, ab2);
        Assert.Equal(thrust2, loads1.ForceBodyN.X, 9);
        Assert.Equal(thrust2, engine.ThrustN(state1.PositionM.Z, Speed(state1) / SpeedOfSoundMps, dry2, ab2), 9);
        double mass1 = 1000 + (400 - state1.FuelBurnedKg);
        Assert.Equal(state1.VelocityMps.X + ((thrust2 / mass1) * Dt), state2.VelocityMps.X, 12);
        Assert.Equal(flow2 * Dt, state2.FuelBurnedKg - state1.FuelBurnedKg, 15);
        // The fuel flow is the actual-fraction flow, not the full-AB command flow.
        (_, double commandFlow) = ExpectedAt(engine, state1, 1.0, 1.0);
        Assert.True(flow2 < commandFlow * 0.5);

        // Tick 2: back to dry 0.5 / AB 0. Both fall with their own down constants from the stored state.
        var input2 = new PlayerInput { ThrottleLin = 0.4 };
        FlightState state3 = FlightDynamics.Step(setup, state2, input2, 2 * Dt, Dt);
        double dry3 = dry2 + ((0.5 - dry2) * (1 - Math.Exp(-Dt / dryDown)));
        double ab3 = ab2 + ((0.0 - ab2) * (1 - Math.Exp(-Dt / abDown)));
        Assert.Equal(dry3, state3.Engine.DryPowerFrac, 15);
        Assert.Equal(ab3, state3.Engine.AbPowerFrac, 15);
        Assert.NotEqual(dry2 + ((0.5 - dry2) * (1 - Math.Exp(-Dt / dryUp))), state3.Engine.DryPowerFrac, 12);
        Assert.NotEqual(ab2 + ((0.0 - ab2) * (1 - Math.Exp(-Dt / abUp))), state3.Engine.AbPowerFrac, 12);
        (double thrust3, double flow3) = ExpectedAt(engine, state2, dry3, ab3);
        Assert.Equal(thrust3, engine.ThrustN(state2.PositionM.Z, Speed(state2) / SpeedOfSoundMps, dry3, ab3), 9);
        Assert.Equal(flow3 * Dt, state3.FuelBurnedKg - state2.FuelBurnedKg, 15);

        // Continue at the same command: both channels approach the command monotonically without overshoot.
        FlightState current = state3;
        for (int tick = 3; tick < 4000; tick++)
        {
            FlightState next = FlightDynamics.Step(setup, current, input2, tick * Dt, Dt);
            Assert.InRange(next.Engine.DryPowerFrac, 0.5, current.Engine.DryPowerFrac);
            Assert.InRange(next.Engine.AbPowerFrac, 0.0, current.Engine.AbPowerFrac);
            current = next;
        }

        Assert.Equal(0.5, current.Engine.DryPowerFrac, 9);
        Assert.Equal(0.0, current.Engine.AbPowerFrac, 9);
    }

    [Fact]
    public void ZeroLagConstantsSnapAndZeroDtHoldsInitializedFractionsSteady()
    {
        // All four constants zero: any command change is immediate, first tick still equals the command.
        DualRegimePropulsion instant = Engine(0.8, 0.0, 0.0, 0.0, 0.0, 0.0);
        AirframeDefinition instantDefinition = DualAirframe(instant);
        var instantSetup = new FlightSetup(instantDefinition, new TestAir(), "airframe.simdef", "air.simdef");
        FlightState first = FlightDynamics.Step(instantSetup, State(new Vec3d(60, 0, 0)), new PlayerInput { ThrottleLin = 0.4 }, 0, Dt);
        Assert.Equal(new DualRegimeState(true, 0.5, 0.0), first.Engine);
        FlightState snapped = FlightDynamics.Step(instantSetup, first, new PlayerInput { ThrottleLin = 0.9 }, Dt, Dt);
        Assert.Equal(new DualRegimeState(true, 1.0, 0.5), snapped.Engine);
        FlightState snappedDown = FlightDynamics.Step(instantSetup, snapped, new PlayerInput { ThrottleLin = 0.2 }, 2 * Dt, Dt);
        Assert.Equal(new DualRegimeState(true, 0.25, 0.0), snappedDown.Engine);

        // dt = 0 with an initialized engine holds the stored fractions, whatever the command says.
        DualRegimePropulsion engine = Engine();
        AirframeDefinition definition = DualAirframe(engine);
        var air = new TestAir();
        var setup = new FlightSetup(definition, air, "airframe.simdef", "air.simdef");
        var stored = new DualRegimeState(true, 0.37, 0.21);
        FlightState state = State(new Vec3d(60, 0, 0), 1000, 0, stored);
        var full = new PlayerInput { ThrottleLin = 1.0 };

        FlightLoads loads = FlightDynamics.Evaluate(definition, air, state, full, 0);
        double expectedThrust = engine.ThrustN(1000, 60 / SpeedOfSoundMps, 0.37, 0.21);
        Assert.Equal(expectedThrust, loads.ForceBodyN.X, 9);
        Assert.Equal(Expected(engine, 1000, 60 / SpeedOfSoundMps, 0.37, 0.21).ThrustN, loads.ForceBodyN.X, 9);
        Assert.NotEqual(engine.ThrustN(1000, 60 / SpeedOfSoundMps, 1.0, 1.0), loads.ForceBodyN.X, 3);

        FlightDynamics.DualRegimeTick tick = FlightDynamics.AdvanceDualRegime(engine, Tank, air, state, 1.0, 0, 0);
        Assert.Equal(stored, tick.State);
        Assert.Equal(engine.ThrustN(1000, 60 / SpeedOfSoundMps, 0.37, 0.21), tick.ThrustN);
        Assert.Equal(engine.MassFlowKgPerS(1000, 60 / SpeedOfSoundMps, 0.37, 0.21), tick.MassFlowKgPerS);
        Assert.True(tick.HasFuel);

        // A zero-dt Step is the trim evaluation: fractions, fuel and velocity stay put.
        FlightState steady = FlightDynamics.Step(setup, state, full, 0, 0);
        Assert.Equal(stored, steady.Engine);
        Assert.Equal(0.0, steady.FuelBurnedKg);
        Assert.Equal(state.VelocityMps.X, steady.VelocityMps.X);
        Assert.Equal(state.VelocityMps.Z, steady.VelocityMps.Z);

        // An uninitialized engine at dt = 0 still initializes to the command (spawn/trim convention).
        FlightDynamics.DualRegimeTick fresh = FlightDynamics.AdvanceDualRegime(engine, Tank, air, State(new Vec3d(60, 0, 0)), 0.4, 0, 0);
        Assert.Equal(new DualRegimeState(true, 0.5, 0.0), fresh.State);
    }

    // ---------------------------------------------------------------------------------------------
    // Actual thrust and fuel from post-lag fractions.
    // ---------------------------------------------------------------------------------------------

    [Theory]
    [InlineData(0.0, 0.0, 0.0)]
    [InlineData(0.0, 0.0, 0.4)]
    [InlineData(0.0, 0.0, 0.8)]
    [InlineData(0.0, 0.0, 0.9)]
    [InlineData(0.0, 0.0, 1.0)]
    [InlineData(10000.0, 2.0, 0.0)]
    [InlineData(10000.0, 2.0, 0.4)]
    [InlineData(10000.0, 2.0, 0.8)]
    [InlineData(10000.0, 2.0, 0.9)]
    [InlineData(10000.0, 2.0, 1.0)]
    [InlineData(5000.0, 0.5, 0.0)]
    [InlineData(5000.0, 0.5, 0.4)]
    [InlineData(5000.0, 0.5, 0.8)]
    [InlineData(5000.0, 0.5, 0.9)]
    [InlineData(5000.0, 0.5, 1.0)]
    [InlineData(2500.0, 1.5, 0.4)]
    [InlineData(2500.0, 1.5, 0.8)]
    [InlineData(2500.0, 1.5, 0.9)]
    [InlineData(2500.0, 1.5, 1.0)]
    public void ActualThrustAndFuelFollowThePostLagFractionsAtKnotsAndMidKnots(double altitudeM, double mach, double throttle)
    {
        DualRegimePropulsion engine = Engine();
        AirframeDefinition definition = DualAirframe(engine);
        var air = new TestAir();
        var setup = new FlightSetup(definition, air, "airframe.simdef", "air.simdef");
        engine.CommandFractions(throttle, out double dryCmd, out double abCmd);
        double speed = mach * SpeedOfSoundMps;
        var state = State(new Vec3d(speed, 0, 0), altitudeM, 0, new DualRegimeState(true, dryCmd, abCmd));
        var input = new PlayerInput { ThrottleLin = throttle };
        (double thrust, double flow) = Expected(engine, altitudeM, mach, dryCmd, abCmd);

        // Evaluate: body-X force is exactly the actual thrust; no legacy multiplier or extra term.
        FlightLoads loads = FlightDynamics.Evaluate(definition, air, state, input, 0);
        Assert.Equal(thrust, loads.ForceBodyN.X, 9);
        Assert.Equal(0.0, loads.ForceBodyN.Y, 12);
        Assert.Equal(0.0, loads.ForceBodyN.Z, 12);
        Assert.Equal(0.0, loads.MomentBodyNm.X, 12);
        Assert.Equal(0.0, loads.MomentBodyNm.Y, 12);
        Assert.Equal(0.0, loads.MomentBodyNm.Z, 12);
        // The engine's own contract methods agree with the runtime for the same fractions.
        Assert.Equal(engine.ThrustN(altitudeM, mach, dryCmd, abCmd), loads.ForceBodyN.X);
        Assert.Equal(engine.MassFlowKgPerS(altitudeM, mach, dryCmd, abCmd), flow);

        bool knot = (altitudeM == 0.0 || altitudeM == 10000.0) && (mach == 0.0 || mach == 1.0 || mach == 2.0);
        if (knot && throttle == 0.8)
        {
            // MIL at a knot: T = T_mil and mdot = TSFC_dry * T_mil exactly.
            double tMil = Bilinear(Mil, altitudeM, mach);
            double tsfcDry = Bilinear(TsfcDry, altitudeM, mach);
            Assert.Equal(tMil, thrust, 9);
            Assert.Equal(tsfcDry * tMil, flow, 15);
        }

        if (knot && throttle == 1.0)
        {
            // Full AB at a knot: T = T_ab_max and mdot = TSFC_ab_total * T_ab_max exactly.
            double tAbMax = Bilinear(AbMax, altitudeM, mach);
            double tsfcAb = Bilinear(TsfcAb, altitudeM, mach);
            Assert.Equal(tAbMax, thrust, 9);
            Assert.Equal(tsfcAb * tAbMax, flow, 15);
            Assert.True(flow > Bilinear(TsfcDry, altitudeM, mach) * Bilinear(Mil, altitudeM, mach));
        }

        // Step: the stored fractions hold steady at the command, fuel burns the actual mdot * dt and
        // the velocity increment is the actual thrust over the current mass.
        FlightState next = FlightDynamics.Step(setup, state, input, 0, Dt);
        Assert.Equal(state.Engine, next.Engine);
        double mass = 1000 + 400;
        Assert.Equal(speed + ((thrust / mass) * Dt), next.VelocityMps.X, 12);
        Assert.Equal(flow * Dt, next.FuelBurnedKg, 15);
        Assert.Equal(0.0 - (GravityMps2 * Dt), next.VelocityMps.Z, 12);
        Assert.Equal(0.0, next.FuelBurnedKg - (flow * Dt), 15);
        Assert.True(next.FuelBurnedKg > 0.0 || flow == 0.0);
    }

    [Fact]
    public void DryOnlyEngineIgnoresAnyStoredAbFractionAndNeverBurnsAbFlow()
    {
        // u_mil == 1 has no afterburner tables: tabMax = T_mil and tsfcAb = tsfcDry, so an AB fraction
        // contributes neither thrust nor fuel even if a crafted state carries one.
        DualRegimePropulsion engine = Engine(1.0);
        Assert.False(engine.HasAfterburnerTables);
        AirframeDefinition definition = DualAirframe(engine);
        var air = new TestAir();
        var setup = new FlightSetup(definition, air, "airframe.simdef", "air.simdef");

        // Commands never produce an AB fraction on this engine.
        FlightState fromIdle = FlightDynamics.Step(setup, State(new Vec3d(60, 0, 0)), new PlayerInput { ThrottleLin = 0.5 }, 0, Dt);
        Assert.Equal(new DualRegimeState(true, 0.5, 0.0), fromIdle.Engine);
        FlightState full = FlightDynamics.Step(setup, State(new Vec3d(60, 0, 0)), new PlayerInput { ThrottleLin = 1.0 }, 0, Dt);
        Assert.Equal(new DualRegimeState(true, 1.0, 0.0), full.Engine);

        double mach = 60 / SpeedOfSoundMps;
        (double dryThrust, double dryFlow) = Expected(engine, 1000, mach, 0.5, 0.0);
        Assert.Equal(dryThrust, engine.ThrustN(1000, mach, 0.5, 0.0), 9);
        Assert.Equal(Bilinear(Mil, 1000, mach), engine.ThrustN(1000, mach, 1.0, 0.0), 9);
        Assert.True(engine.ThrustN(1000, mach, 1.0, 0.0) < Bilinear(AbMax, 1000, mach));

        // Even a crafted AB fraction is ignored when there are no AB tables.
        var crafted = State(new Vec3d(60, 0, 0), 1000, 0, new DualRegimeState(true, 1.0, 0.8));
        FlightLoads loads = FlightDynamics.Evaluate(definition, air, crafted, new PlayerInput { ThrottleLin = 0.5 }, 0);
        Assert.Equal(Bilinear(Mil, 1000, mach), loads.ForceBodyN.X, 9);
        FlightDynamics.DualRegimeTick tick = FlightDynamics.AdvanceDualRegime(engine, Tank, air, crafted, 0.5, 0, 0);
        Assert.Equal(Bilinear(Mil, 1000, mach), tick.ThrustN, 9);
        Assert.Equal(Bilinear(TsfcDry, 1000, mach) * Bilinear(Mil, 1000, mach), tick.MassFlowKgPerS, 15);
        Assert.Equal(dryFlow, engine.MassFlowKgPerS(1000, mach, 0.5, 0.0), 15);
    }

    // ---------------------------------------------------------------------------------------------
    // Fuel capping, empty tank and the legacy placeholders.
    // ---------------------------------------------------------------------------------------------

    [Fact]
    public void BurnIsCappedByTankCapacityAndEmptyTanksGiveNoThrustWhileFractionsStillAdvance()
    {
        DualRegimePropulsion engine = Engine();
        AirframeDefinition definition = DualAirframe(engine);
        var air = new TestAir();
        var setup = new FlightSetup(definition, air, "airframe.simdef", "air.simdef");
        double mach = 60 / SpeedOfSoundMps;
        (double fullThrust, double fullFlow) = Expected(engine, 1000, mach, 1.0, 1.0);
        Assert.True(fullFlow * Dt > 0.01);

        // A nearly empty tank still delivers full thrust for that tick; the increment is capped at capacity.
        var nearlyEmpty = State(new Vec3d(60, 0, 0), 1000, 400 - 0.01, new DualRegimeState(true, 1.0, 1.0));
        var full = new PlayerInput { ThrottleLin = 1.0 };
        FlightState burnedOut = FlightDynamics.Step(setup, nearlyEmpty, full, 0, Dt);
        Assert.Equal(400.0, burnedOut.FuelBurnedKg);
        Assert.Equal(60 + ((fullThrust / (1000 + 0.01)) * Dt), burnedOut.VelocityMps.X, 12);
        Assert.Equal(new DualRegimeState(true, 1.0, 1.0), burnedOut.Engine);

        // Next tick on the empty tank: no thrust and no burn, yet the fractions follow the new command.
        var dryCommand = new PlayerInput { ThrottleLin = 0.4 };
        FlightLoads emptyLoads = FlightDynamics.Evaluate(definition, air, burnedOut, dryCommand, Dt);
        Assert.Equal(0.0, emptyLoads.ForceBodyN.X);
        FlightState coasting = FlightDynamics.Step(setup, burnedOut, dryCommand, Dt, Dt);
        Assert.Equal(400.0, coasting.FuelBurnedKg);
        Assert.Equal(burnedOut.VelocityMps.X, coasting.VelocityMps.X);
        Assert.Equal(burnedOut.VelocityMps.Y, coasting.VelocityMps.Y);
        double dryDown = 1.0 + ((0.5 - 1.0) * (1 - Math.Exp(-Dt / 0.7)));
        double abDown = 1.0 + ((0.0 - 1.0) * (1 - Math.Exp(-Dt / 0.4)));
        Assert.Equal(dryDown, coasting.Engine.DryPowerFrac, 15);
        Assert.Equal(abDown, coasting.Engine.AbPowerFrac, 15);
        Assert.True(coasting.Engine.Initialized);

        // The state keeps evolving while empty (continuous and hashable).
        FlightState coasting2 = FlightDynamics.Step(setup, coasting, dryCommand, 2 * Dt, Dt);
        Assert.Equal(400.0, coasting2.FuelBurnedKg);
        Assert.Equal(coasting.VelocityMps.X, coasting2.VelocityMps.X);
        Assert.True(coasting2.Engine.DryPowerFrac < coasting.Engine.DryPowerFrac);
        Assert.True(coasting2.Engine.AbPowerFrac < coasting.Engine.AbPowerFrac);
        Assert.NotEqual(coasting.Engine, coasting2.Engine);

        // Spawned on an empty tank: the first tick still initializes to the command, with no output.
        var empty = State(new Vec3d(60, 0, 0), 1000, 400);
        FlightState coldEmpty = FlightDynamics.Step(setup, empty, full, 0, Dt);
        Assert.Equal(new DualRegimeState(true, 1.0, 1.0), coldEmpty.Engine);
        Assert.Equal(400.0, coldEmpty.FuelBurnedKg);
        Assert.Equal(empty.VelocityMps.X, coldEmpty.VelocityMps.X);
        Assert.Equal(0.0, FlightDynamics.Evaluate(definition, air, empty, full, 0).ForceBodyN.X);

        // Legacy empty-tank parity: the legacy airframe also stops thrust and burn at capacity.
        FuelSystem legacyTank = new(200, 24, new Vec3d(2000, 2500, 4000), 0.5);
        AirframeDefinition legacy = LegacyAirframe(1800, 0.8, legacyTank);
        var legacySetup = new FlightSetup(legacy, air, "airframe.simdef", "air.simdef");
        var legacyFull = State(new Vec3d(60, 0, 0), 1000, 200);
        Assert.Equal(0.0, FlightDynamics.Evaluate(legacy, air, legacyFull, full, 0).ForceBodyN.X);
        FlightState legacyCoast = FlightDynamics.Step(legacySetup, legacyFull, full, 0, Dt);
        Assert.Equal(200.0, legacyCoast.FuelBurnedKg);
        Assert.Equal(legacyFull.VelocityMps.X, legacyCoast.VelocityMps.X);
        Assert.Equal(default, legacyCoast.Engine);
    }

    [Fact]
    public void ZeroLegacySlotsAreIgnoredByTheDualRuntime()
    {
        DualRegimePropulsion engine = Engine();
        AirframeDefinition definition = DualAirframe(engine);
        Assert.True(definition.HasDualRegimePropulsion);
        // The legacy slots are finite zero placeholders; reading any of them would silence the engine.
        Assert.Equal(0.0, definition.MaximumThrustN);
        Assert.Equal(0.0, definition.ThrustLagS);
        Assert.Null(definition.ThrustTable);
        Assert.NotNull(definition.Fuel);
        Assert.Equal(0.0, definition.Fuel!.Value.MaximumFlowKgPerS);

        var air = new TestAir();
        var setup = new FlightSetup(definition, air, "airframe.simdef", "air.simdef");
        double mach = 60 / SpeedOfSoundMps;

        // Idle: legacy slots would give zero thrust and zero fuel; the dual engine gives idle thrust and TSFC flow.
        FlightState idle = State(new Vec3d(60, 0, 0));
        FlightLoads idleLoads = FlightDynamics.Evaluate(definition, air, idle, default, 0);
        double idleThrust = Bilinear(Idle, 1000, mach);
        Assert.True(idleThrust > 0);
        Assert.Equal(idleThrust, idleLoads.ForceBodyN.X, 9);
        FlightState idleTick = FlightDynamics.Step(setup, idle, default, 0, Dt);
        Assert.Equal(Bilinear(TsfcDry, 1000, mach) * idleThrust * Dt, idleTick.FuelBurnedKg, 15);
        Assert.True(idleTick.FuelBurnedKg > 0);

        // Full throttle: the dual maximum thrust, not the zero legacy placeholder.
        FlightLoads fullLoads = FlightDynamics.Evaluate(definition, air, idle, new PlayerInput { ThrottleLin = 1.0 }, 0);
        Assert.Equal(Bilinear(AbMax, 1000, mach), fullLoads.ForceBodyN.X, 9);
        Assert.True(fullLoads.ForceBodyN.X > idleLoads.ForceBodyN.X);

        // A legacy airframe with zero thrust really does deliver zero: the guard is the dual block.
        // Zero legacy slots are legal only alongside the dual block; without it the definition is rejected.
        Assert.Throws<ArgumentException>(() => LegacyAirframe(0, 0, Tank));
        // A fuel-less zero-thrust glider predates dual regime and keeps its legacy zero-thrust meaning.
        AirframeDefinition glider = LegacyAirframe(0, 0, null);
        Assert.Equal(0.0, FlightDynamics.Evaluate(glider, air, idle, new PlayerInput { ThrottleLin = 1.0 }, 0).ForceBodyN.X);
        // A legacy positive-thrust tank keeps delivering its legacy maximum thrust and linear flow.
        FuelSystem legacyTank = new(200, 24, new Vec3d(2000, 2500, 4000), 0.5);
        AirframeDefinition legacy = LegacyAirframe(1000, 0, legacyTank);
        FlightState legacyTick = FlightDynamics.Step(new FlightSetup(legacy, air, "airframe.simdef", "air.simdef"),
            idle, new PlayerInput { ThrottleLin = 1.0 }, 0, Dt);
        Assert.Equal(1000.0, FlightDynamics.Evaluate(legacy, air, idle, new PlayerInput { ThrottleLin = 1.0 }, 0).ForceBodyN.X, 9);
        Assert.Equal(24 * Dt, legacyTick.FuelBurnedKg, 15);
    }

    [Fact]
    public void LegacyAirframeKeepsTheSpoolAndLinearFuelFlowPathAndNeverTouchesEngineState()
    {
        FuelSystem tank = new(200, 24, new Vec3d(2000, 2500, 4000), 0.5);
        const double tau = 0.8;
        AirframeDefinition legacy = LegacyAirframe(1800, tau, tank);
        Assert.False(legacy.HasDualRegimePropulsion);
        var air = new TestAir();
        var setup = new FlightSetup(legacy, air, "airframe.simdef", "air.simdef");

        // First tick starts the spool at the command: thrust = 1800 * 0.25, fuel = 24 * 0.25 * dt.
        FlightState state0 = State(new Vec3d(60, 0, 0));
        var input0 = new PlayerInput { ThrottleLin = 0.25 };
        FlightState state1 = FlightDynamics.Step(setup, state0, input0, 0, Dt);
        Assert.Equal(new ThrustSample(true, 0.25), state1.Thrust);
        Assert.Equal(default, state1.Engine);
        Assert.Equal(0.25 * Dt * 24, state1.FuelBurnedKg, 15);
        Assert.Equal(60 + (((1800 * 0.25) / 1200) * Dt), state1.VelocityMps.X, 12);

        // Second tick: the legacy first-order spool drives both the thrust and the linear fuel flow.
        var input1 = new PlayerInput { ThrottleLin = 1.5 };
        double spooled = 1 - (0.75 * Math.Exp(-Dt / tau));
        TailFlowState legacyTail = state1.TailFlow;
        FlightLoads loads = FlightDynamics.Evaluate(legacy, air, state1, input1, Dt, Dt, ref legacyTail);
        Assert.Equal(1800 * spooled, loads.ForceBodyN.X, 9);
        FlightState state2 = FlightDynamics.Step(setup, state1, input1, Dt, Dt);
        Assert.Equal(spooled, state2.Thrust.ThrottleLin, 12);
        Assert.Equal(default, state2.Engine);
        Assert.Equal((24 * spooled * Dt), state2.FuelBurnedKg - state1.FuelBurnedKg, 15);
        double mass1 = 1000 + (200 - state1.FuelBurnedKg);
        Assert.Equal(state1.VelocityMps.X + (((1800 * spooled) / mass1) * Dt), state2.VelocityMps.X, 12);
    }

    // ---------------------------------------------------------------------------------------------
    // Whole-aircraft Mach corrections wiring in AddTables.
    // ---------------------------------------------------------------------------------------------

    [Fact]
    public void MachCorrectionsAreAppliedOnTopOfTheBaseTablesOnlyWhenPresent()
    {
        const double Degree = Math.PI / 180;
        AerodynamicTables tables = BaseTables();
        double[] deltaX = [0.0, 0.01, 0.02, 0.03, 0.04, 0.05, 0.06, 0.07, 0.08, 0.09];
        double[] deltaCm0 = [0.0, 0.005, 0.010, 0.015, 0.020, 0.025, 0.030, 0.035, 0.040, 0.045];
        double[] waveCls = [-0.5, 0.0, 0.5, 1.0, 1.5];
        var wave = new double[DenseMachs.Length * waveCls.Length];
        for (int row = 0; row < DenseMachs.Length; row++)
        {
            for (int column = 0; column < waveCls.Length; column++)
            {
                wave[(row * waveCls.Length) + column] = 0.005 + (0.001 * row) + (0.002 * column);
            }
        }

        var corrections = new MachAeroCorrections(DenseMachs, deltaX, deltaCm0, DenseMachs, waveCls, wave);
        var inertia = new Vec3d(1600, 2100, 3200);
        var corrected = new AirframeDefinition(1000, inertia, 0, tables, machCorrections: corrections);
        var plain = new AirframeDefinition(1000, inertia, 0, tables);
        Assert.True(corrected.HasMachCorrections);
        Assert.False(plain.HasMachCorrections);

        var air = new TestAir();
        double alphaDeg = 5.0, betaDeg = 0.0, mach = 1.075; // mid-knot Mach between 1.05 and 1.10
        double speed = mach * SpeedOfSoundMps;
        var velocity = new Vec3d(speed * Math.Cos(alphaDeg * Degree), 0, speed * Math.Sin(alphaDeg * Degree));
        var state = State(velocity, 5000);
        var input = new PlayerInput { ThrottleLin = 0.5 };

        double alphaRad = alphaDeg * Degree;
        double betaRad = betaDeg * Degree;
        AeroCoefficients baseCoefficients = tables.Evaluate(new AeroInputs(alphaRad, betaRad, 0, 0, 0, mach, 0, 0, 0));
        AeroCoefficients expectedCoefficients = corrections.ApplyToBase(in baseCoefficients, alphaRad, betaRad, mach);

        // The correction really changes the coefficients at this point.
        Assert.NotEqual(baseCoefficients.Cm, expectedCoefficients.Cm, 9);
        Assert.NotEqual(baseCoefficients.Cx, expectedCoefficients.Cx, 9);

        double qs = 0.5 * 1.2 * speed * speed * tables.Reference.AreaM2;
        Vec3d arm = new(tables.MomentReferenceM.X, tables.MomentReferenceM.Y, tables.MomentReferenceM.Z);

        FlightLoads baseLoads = FlightDynamics.Evaluate(plain, air, state, input, 0);
        Assert.Equal(qs * baseCoefficients.Cx, baseLoads.ForceBodyN.X, 8);
        Assert.Equal(qs * baseCoefficients.Cz, baseLoads.ForceBodyN.Z, 8);
        double basePitch = (qs * tables.Reference.ChordM * baseCoefficients.Cm) +
            (arm.Z * (qs * baseCoefficients.Cx)) - (arm.X * (qs * baseCoefficients.Cz));
        Assert.Equal(basePitch, baseLoads.MomentBodyNm.Y, 8);

        FlightLoads correctedLoads = FlightDynamics.Evaluate(corrected, air, state, input, 0);
        Assert.Equal(qs * expectedCoefficients.Cx, correctedLoads.ForceBodyN.X, 8);
        Assert.Equal(qs * expectedCoefficients.Cy, correctedLoads.ForceBodyN.Y, 8);
        Assert.Equal(qs * expectedCoefficients.Cz, correctedLoads.ForceBodyN.Z, 8);
        Assert.Equal(qs * tables.Reference.SpanM * expectedCoefficients.Cl, correctedLoads.MomentBodyNm.X, 8);
        double expectedPitch = (qs * tables.Reference.ChordM * expectedCoefficients.Cm) +
            (arm.Z * (qs * expectedCoefficients.Cx)) - (arm.X * (qs * expectedCoefficients.Cz));
        Assert.Equal(expectedPitch, correctedLoads.MomentBodyNm.Y, 8);
        Assert.Equal(qs * tables.Reference.SpanM * expectedCoefficients.Cn, correctedLoads.MomentBodyNm.Z, 8);
        Assert.NotEqual(baseLoads.ForceBodyN.X, correctedLoads.ForceBodyN.X, 3);
        Assert.NotEqual(baseLoads.MomentBodyNm.Y, correctedLoads.MomentBodyNm.Y, 3);

        // The plain table airframe is the untouched base path; both report the same edge flags.
        Assert.Equal(AeroRanges.None, baseLoads.OutOfRange);
        Assert.Equal(AeroRanges.None, correctedLoads.OutOfRange);

        double outsideAlpha = 35.0 * Degree;
        var outsideVelocity = new Vec3d(speed * Math.Cos(outsideAlpha), 0, speed * Math.Sin(outsideAlpha));
        var outsideState = state with { VelocityMps = outsideVelocity };
        AeroCoefficients outsideBase = tables.Evaluate(new AeroInputs(outsideAlpha, 0, 0, 0, 0, mach, 0, 0, 0));
        AeroCoefficients outsideExpected = corrections.ApplyToBase(in outsideBase, outsideAlpha, 0, mach);
        FlightLoads outsideCorrected = FlightDynamics.Evaluate(corrected, air, outsideState, input, 0);
        FlightLoads outsidePlain = FlightDynamics.Evaluate(plain, air, outsideState, input, 0);
        Assert.Equal(AeroRanges.Alpha, outsideBase.OutOfRange);
        Assert.Equal(AeroRanges.Alpha, outsideExpected.OutOfRange);
        Assert.Equal(AeroRanges.Alpha, outsidePlain.OutOfRange);
        Assert.Equal(AeroRanges.Alpha, outsideCorrected.OutOfRange);
        Assert.Equal(qs * outsideExpected.Cx, outsideCorrected.ForceBodyN.X, 8);
        Assert.Equal(qs * outsideBase.Cx, outsidePlain.ForceBodyN.X, 8);
    }

    // ---------------------------------------------------------------------------------------------
    // YAML bake/load and world state parity (schema 19 single-body, schema 20 multi-body).
    // ---------------------------------------------------------------------------------------------

    [Fact]
    public void YamlBakesAndLoadsTheDualEngineWithZeroLegacySlots()
    {
        SimDefSet assets = DualAssets();
        AirframeDefinition definition = assets.Airframes["dual.simdef"];
        Assert.True(definition.HasDualRegimePropulsion);
        Assert.False(definition.HasMachCorrections);
        Assert.Equal(0.0, definition.MaximumThrustN);
        Assert.Equal(0.0, definition.ThrustLagS);
        Assert.Null(definition.ThrustTable);
        Assert.Equal(400.0, definition.Fuel!.Value.CapacityKg);
        Assert.Equal(0.0, definition.Fuel.Value.MaximumFlowKgPerS);
        Assert.Equal(0.3, definition.Fuel.Value.FullCgShiftXM);

        DualRegimePropulsion engine = definition.DualRegimePropulsion!;
        Assert.Equal(0.8, engine.MilThrottle);
        Assert.Equal(0.0, engine.AbMinFraction);
        Assert.Equal(0.5, engine.DryLagUpS);
        Assert.Equal(0.7, engine.DryLagDownS);
        Assert.Equal(0.3, engine.AbLagUpS);
        Assert.Equal(0.4, engine.AbLagDownS);
        Assert.True(engine.HasAfterburnerTables);
        Assert.Equal(Altitudes, engine.AltitudesM.ToArray());
        Assert.Equal(Machs, engine.Machs.ToArray());
        Assert.Equal(Idle, engine.DryIdleThrustN.ToArray());
        Assert.Equal(Mil, engine.DryMilThrustN.ToArray());
        Assert.Equal(TsfcDry, engine.TsfcDryKgPerNs.ToArray());
        Assert.Equal(AbMax, engine.AbMaxThrustN.ToArray());
        Assert.Equal(TsfcAb, engine.TsfcAbTotalKgPerNs.ToArray());

        // The loaded engine is the same object the runtime uses: mid-knot thrust and fuel match the raw tables.
        // A zero-velocity state at altitude 2500 m has Mach 0 and no aerodynamic force, so Evaluate reports
        // the propulsive body-X force alone even on this station airframe.
        AirframeDefinition direct = DualAirframe(engine);
        var air = new TestAir();
        var state = State(default, 2500, 0, new DualRegimeState(true, 1.0, 0.42));
        var input = new PlayerInput { ThrottleLin = 1.0 };
        FlightLoads bakedLoads = FlightDynamics.Evaluate(definition, air, state, input, 0);
        FlightLoads directLoads = FlightDynamics.Evaluate(direct, air, state, input, 0);
        (double expectedThrust, _) = Expected(engine, 2500, 0.0, 1.0, 0.42);
        Assert.True(expectedThrust > 0.0);
        Assert.Equal(expectedThrust, bakedLoads.ForceBodyN.X, 9);
        Assert.Equal(expectedThrust, directLoads.ForceBodyN.X, 9);
        var setup = new FlightSetup(definition, air, "dual.simdef", "air.simdef");
        FlightState next = FlightDynamics.Step(setup, state, input, 0, Dt);
        // The first Step advances the stored AB fraction from 0.42 toward the full-AB command (tau 0.3)
        // and burns the mass flow of those actual post-lag fractions.
        double abAfter = 0.42 + ((1.0 - 0.42) * (1 - Math.Exp(-Dt / 0.3)));
        (_, double expectedFlow) = Expected(engine, 2500, 0.0, 1.0, abAfter);
        Assert.Equal(1.0, next.Engine.DryPowerFrac, 12);
        Assert.Equal(abAfter, next.Engine.AbPowerFrac, 15);
        Assert.Equal(expectedFlow * Dt, next.FuelBurnedKg, 15);
    }

    [Fact]
    public void DryOnlyYamlBakesWithoutAfterburnerTables()
    {
        string source = File.ReadAllText(Path.Combine(AppContext.BaseDirectory, "FlightFixtures", "synthetic-airframe.yaml"));
        byte[] air = ConfigBaker.Bake(File.ReadAllText(Path.Combine(AppContext.BaseDirectory, "FlightFixtures", "air.yaml")));
        string drySource = source.Replace("maximum_thrust_n: 1800\n", string.Empty, StringComparison.Ordinal);
        string yaml = drySource + "\n" + FuelBlock + DryOnlyDualBlock;
        byte[] pack = ConfigBaker.Bake(yaml);
        AirframeDefinition definition = SimDef.Load(new Dictionary<string, ReadOnlyMemory<byte>>
        {
            ["dry.simdef"] = pack,
            ["plain.simdef"] = ConfigBaker.Bake(source),
            ["air.simdef"] = air,
        }).Airframes["dry.simdef"];
        Assert.True(definition.HasDualRegimePropulsion);
        Assert.False(definition.DualRegimePropulsion!.HasAfterburnerTables);
        Assert.Equal(1.0, definition.DualRegimePropulsion.MilThrottle);
        Assert.Equal(0.0, definition.DualRegimePropulsion.AbMinFraction);
        Assert.Equal(0.0, definition.DualRegimePropulsion.AbLagUpS);
        Assert.Equal(0.0, definition.DualRegimePropulsion.AbLagDownS);

        var setup = new FlightSetup(definition, new TestAir(), "dry.simdef", "air.simdef");
        // Zero velocity at 1000 m: no aerodynamic force, so the body-X force is the dry thrust alone.
        var airService = new TestAir();
        FlightState rest = State(default, 1000);
        FlightState state = FlightDynamics.Step(setup, rest, new PlayerInput { ThrottleLin = 1.0 }, 0, Dt);
        Assert.Equal(new DualRegimeState(true, 1.0, 0.0), state.Engine);
        double dryThrust = Bilinear(Mil, 1000, 0.0);
        double dryFlow = Bilinear(TsfcDry, 1000, 0.0) * dryThrust;
        // Evaluate at the zero-velocity rest state with the engine initialized: no aerodynamic force.
        FlightState restPowered = rest with { Engine = new DualRegimeState(true, 1.0, 0.0) };
        FlightLoads loads = FlightDynamics.Evaluate(definition, airService, restPowered, new PlayerInput { ThrottleLin = 1.0 }, 0);
        Assert.Equal(dryThrust, loads.ForceBodyN.X, 9);
        Assert.Equal(dryThrust, definition.DualRegimePropulsion!.ThrustN(1000, 0.0, 1.0, 0.0), 9);
        Assert.Equal(dryFlow * Dt, state.FuelBurnedKg, 15);
        // The dry-only engine has no afterburner tables: tabMax = T_mil, so full throttle is military thrust.
        Assert.True(loads.ForceBodyN.X < Bilinear(AbMax, 1000, 0.0));
    }

    [Fact]
    public void MillisecondLagAlternativesBakeIntoSameSecondsAndDriveTheRuntime()
    {
        string source = File.ReadAllText(Path.Combine(AppContext.BaseDirectory, "FlightFixtures", "synthetic-airframe.yaml"))
            .Replace("maximum_thrust_n: 1800\n", string.Empty, StringComparison.Ordinal);
        string dualMs = DualBlock
            .Replace("dry_lag_up_s: 0.5", "dry_lag_up_ms: 500", StringComparison.Ordinal)
            .Replace("dry_lag_down_s: 0.7", "dry_lag_down_ms: 700", StringComparison.Ordinal)
            .Replace("ab_lag_up_s: 0.3", "ab_lag_up_ms: 300", StringComparison.Ordinal)
            .Replace("ab_lag_down_s: 0.4", "ab_lag_down_ms: 400", StringComparison.Ordinal);
        string yaml = source + "\n" + FuelBlock + dualMs;
        byte[] pack = ConfigBaker.Bake(yaml);
        AirframeDefinition definition = SimDef.Load(new Dictionary<string, ReadOnlyMemory<byte>>
        {
            ["ms.simdef"] = pack,
            ["air.simdef"] = ConfigBaker.Bake(File.ReadAllText(Path.Combine(AppContext.BaseDirectory, "FlightFixtures", "air.yaml"))),
        }).Airframes["ms.simdef"];
        DualRegimePropulsion engine = definition.DualRegimePropulsion!;
        Assert.True(engine.HasAfterburnerTables);
        Assert.Equal(0.5, engine.DryLagUpS, 12);
        Assert.Equal(0.7, engine.DryLagDownS, 12);
        Assert.Equal(0.3, engine.AbLagUpS, 12);
        Assert.Equal(0.4, engine.AbLagDownS, 12);

        // u=0.8 (u_mil) commands dry=1 and AB=0. The first tick takes that command; a second tick at
        // u=0.9 commands AB=0.5 and follows the 300 ms AB-up lag from the baked millisecond constants.
        var setup = new FlightSetup(definition, new TestAir(), "ms.simdef", "air.simdef");
        var military = new PlayerInput { ThrottleLin = 0.8 };
        var aboveDetent = new PlayerInput { ThrottleLin = 0.9 };
        FlightState first = FlightDynamics.Step(setup, State(new Vec3d(100, 0, 0), 1000), military, 0, Dt);
        Assert.Equal(new DualRegimeState(true, 1.0, 0.0), first.Engine);
        FlightState second = FlightDynamics.Step(setup, first, aboveDetent, Dt, Dt);
        Assert.Equal(1.0, second.Engine.DryPowerFrac, 12);
        Assert.Equal(0.5 * (1.0 - Math.Exp(-Dt / 0.3)), second.Engine.AbPowerFrac, 12);
    }

    [Fact]
    public void SingleBodyDualStateHashSnapshotRestoreAndCloneParityUseSchema19()
    {
        SimDefSet assets = DualAssets();
        AirframeDefinition definition = assets.Airframes["dual.simdef"];
        FlightState initial = State(new Vec3d(80, 0, 0), 3000);

        SimWorld world = SimWorld.CreateFlight(Dt, 7, 8, 32, assets, "dual.simdef", "air.simdef", initial);
        var first = new PlayerInput { ThrottleLin = 0.4 };
        var afterburner = new PlayerInput { ThrottleLin = 1.0 };
        var partAb = new PlayerInput { ThrottleLin = 0.9 };
        var idle = new PlayerInput { ThrottleLin = 0.0 };
        SimWorld.AdvanceSteps(ref world, in first, 20, Dt);
        SimWorld.AdvanceSteps(ref world, in afterburner, 15, Dt);
        SimWorld.AdvanceSteps(ref world, in partAb, 10, Dt);
        SimWorld.AdvanceSteps(ref world, in idle, 5, Dt);
        Assert.Equal(50UL, world.Tick);
        // Mid-transient at capture: fractions are actual, initialized, and below the idle-decay limits.
        Assert.True(world.AirframeState.Engine.Initialized);
        Assert.InRange(world.AirframeState.Engine.DryPowerFrac, 0.0, 1.0);
        Assert.InRange(world.AirframeState.Engine.AbPowerFrac, 0.0, 1.0);
        Assert.True(world.AirframeState.FuelBurnedKg > 0.0);

        byte[] beforeCapture = Digest(in world);
        SimSnapshot snapshot = SimWorld.CaptureSnapshot(in world);
        Assert.Equal(19u, snapshot.Header.SchemaVersion);
        Assert.Equal(50UL, snapshot.Header.Tick);
        Assert.Equal(beforeCapture, Digest(in world));

        SimWorld restored = SimWorld.CreateFlight(Dt, 7, 8, 32, assets, "dual.simdef", "air.simdef", initial);
        Assert.True(SimWorld.TryRestoreSnapshot(in snapshot, ref restored));
        Assert.Equal(beforeCapture, Digest(in restored));
        Assert.Equal(world.AirframeState.Engine, restored.AirframeState.Engine);
        Assert.Equal(world.AirframeState.FuelBurnedKg, restored.AirframeState.FuelBurnedKg);

        SimWorld scratch = SimWorld.CreateFlight(Dt, 7, 8, 32, assets, "dual.simdef", "air.simdef", initial);
        SimWorld.CloneForScratch(in world, ref scratch);
        Assert.Equal(beforeCapture, Digest(in scratch));
        DualRegimeState capturedEngine = world.AirframeState.Engine;

        var maneuver = new PlayerInput { ThrottleLin = 0.85, PitchLin = 0.2 };
        SimWorld.AdvanceSteps(ref world, in maneuver, 25, Dt);
        SimWorld.AdvanceSteps(ref restored, in maneuver, 25, Dt);
        SimWorld.AdvanceSteps(ref scratch, in maneuver, 25, Dt);
        Assert.Equal(75UL, world.Tick);
        Assert.Equal(Digest(in world), Digest(in restored));
        Assert.Equal(Digest(in world), Digest(in scratch));
        Assert.NotEqual(beforeCapture, Digest(in world));

        // Restoring over an advanced world returns it to the captured state, including the fractions.
        Assert.True(SimWorld.TryRestoreSnapshot(in snapshot, ref scratch));
        Assert.Equal(beforeCapture, Digest(in scratch));
        Assert.Equal(capturedEngine, scratch.AirframeState.Engine);

        // The engine fractions are real hashed state: same kinematics and fuel, different power fractions.
        FlightState baseState = State(new Vec3d(80, 0, 0), 3000, 25.0, new DualRegimeState(true, 0.5, 0.0));
        SimWorld a = SimWorld.CreateFlight(Dt, 7, 8, 32, assets, "dual.simdef", "air.simdef", baseState);
        SimWorld b = SimWorld.CreateFlight(Dt, 7, 8, 32, assets, "dual.simdef", "air.simdef",
            baseState with { Engine = new DualRegimeState(true, 0.25, 0.0) });
        SimWorld c = SimWorld.CreateFlight(Dt, 7, 8, 32, assets, "dual.simdef", "air.simdef",
            baseState with { Engine = new DualRegimeState(true, 0.5, 0.1) });
        SimWorld uninitialized = SimWorld.CreateFlight(Dt, 7, 8, 32, assets, "dual.simdef", "air.simdef",
            baseState with { Engine = default });
        SimWorld initializedZero = SimWorld.CreateFlight(Dt, 7, 8, 32, assets, "dual.simdef", "air.simdef",
            baseState with { Engine = new DualRegimeState(true, 0.0, 0.0) });
        Assert.NotEqual(Digest(in a), Digest(in b));
        Assert.NotEqual(Digest(in a), Digest(in c));
        // Only the two fractions enter the digest; the initialization sentinel is not hashed, so an
        // uninitialized engine and an initialized zero-fraction engine hash the same at tick 0.
        Assert.Equal(Digest(in uninitialized), Digest(in initializedZero));

        // A restored fresh world continues identically to the live one from the snapshot.
        SimWorld live = SimWorld.CreateFlight(Dt, 7, 8, 32, assets, "dual.simdef", "air.simdef", initial);
        SimWorld fromSnapshot = SimWorld.CreateFlight(Dt, 7, 8, 32, assets, "dual.simdef", "air.simdef", initial);
        SimWorld.AdvanceSteps(ref live, in first, 20, Dt);
        SimWorld.AdvanceSteps(ref live, in afterburner, 15, Dt);
        SimSnapshot early = SimWorld.CaptureSnapshot(in live);
        Assert.True(SimWorld.TryRestoreSnapshot(in early, ref fromSnapshot));
        SimWorld.AdvanceSteps(ref live, in afterburner, 10, Dt);
        SimWorld.AdvanceSteps(ref fromSnapshot, in afterburner, 10, Dt);
        Assert.Equal(Digest(in live), Digest(in fromSnapshot));
        Assert.Equal(definition.DualRegimePropulsion, assets.Airframes["dual.simdef"].DualRegimePropulsion);
    }

    [Fact]
    public void MultiBodyDualStateHashSnapshotRestoreAndCloneParityUseSchema20()
    {
        SimDefSet assets = DualAssets();
        const ulong Seed = 23UL;
        FlightState dualInitial = State(new Vec3d(80, 0, 0), 3000);
        FlightState legacyInitial = State(new Vec3d(70, 0, 0), 3500);

        SimWorld world = SimWorld.CreateMultiBody(Dt, Seed, 8, 32, assets.ConfigSetHash);
        EntityHandle dual = world.SpawnAirframe(assets, "dual.simdef", "air.simdef", null, in dualInitial);
        EntityHandle legacy = world.SpawnAirframe(assets, "legacy.simdef", "air.simdef", null, in legacyInitial);
        var first = new PlayerInput { ThrottleLin = 0.4 };
        var afterburner = new PlayerInput { ThrottleLin = 1.0 };
        world.SetAirframeInput(dual, first);
        world.SetAirframeInput(legacy, new PlayerInput { ThrottleLin = 0.5 });
        SimWorld.AdvanceSteps(ref world, default, 20, Dt);
        world.SetAirframeInput(dual, afterburner);
        SimWorld.AdvanceSteps(ref world, default, 10, Dt);
        Assert.Equal(30UL, world.Tick);
        Assert.True(world.TryGetAirframeState(dual, out FlightState dualState, out _));
        Assert.True(dualState.Engine.Initialized);
        // 20 ticks at dry 0.5, then 10 ticks toward full afterburner: both channels are mid-transient.
        Assert.Equal(1 - (0.5 * Math.Exp(-10 * Dt / 0.5)), dualState.Engine.DryPowerFrac, 12);
        Assert.Equal(1 - Math.Exp(-10 * Dt / 0.3), dualState.Engine.AbPowerFrac, 12);
        Assert.True(dualState.Engine.DryPowerFrac < 1.0 && dualState.Engine.AbPowerFrac < 1.0);
        Assert.True(world.TryGetAirframeState(legacy, out FlightState legacyState, out _));
        Assert.Equal(default, legacyState.Engine);

        byte[] beforeCapture = Digest(in world);
        SimSnapshot snapshot = SimWorld.CaptureSnapshot(in world);
        Assert.Equal(20u, snapshot.Header.SchemaVersion);
        Assert.Equal(30UL, snapshot.Header.Tick);
        Assert.Equal(beforeCapture, Digest(in world));

        SimWorld restored = SimWorld.CreateMultiBody(Dt, Seed, 8, 32, assets.ConfigSetHash);
        Assert.True(SimWorld.TryRestoreSnapshot(in snapshot, ref restored));
        Assert.Equal(beforeCapture, Digest(in restored));
        Assert.True(restored.TryGetAirframeState(dual, out FlightState restoredDual, out _));
        Assert.Equal(dualState.Engine, restoredDual.Engine);

        SimWorld scratch = SimWorld.CreateMultiBody(Dt, Seed, 8, 32, assets.ConfigSetHash);
        SimWorld.CloneForScratch(in world, ref scratch);
        Assert.Equal(beforeCapture, Digest(in scratch));

        var nextDual = new PlayerInput { ThrottleLin = 0.8 };
        world.SetAirframeInput(dual, nextDual);
        restored.SetAirframeInput(dual, nextDual);
        scratch.SetAirframeInput(dual, nextDual);
        SimWorld.AdvanceSteps(ref world, default, 20, Dt);
        SimWorld.AdvanceSteps(ref restored, default, 20, Dt);
        SimWorld.AdvanceSteps(ref scratch, default, 20, Dt);
        Assert.Equal(50UL, world.Tick);
        Assert.Equal(Digest(in world), Digest(in restored));
        Assert.Equal(Digest(in world), Digest(in scratch));
        Assert.NotEqual(beforeCapture, Digest(in world));
        Assert.True(SimWorld.TryRestoreSnapshot(in snapshot, ref scratch));
        Assert.Equal(beforeCapture, Digest(in scratch));

        // Engine fractions are hashed for the dual entity: same kinematics and fuel, different fractions.
        SimWorld a = SimWorld.CreateMultiBody(Dt, Seed, 8, 32, assets.ConfigSetHash);
        SimWorld b = SimWorld.CreateMultiBody(Dt, Seed, 8, 32, assets.ConfigSetHash);
        FlightState powered = dualInitial with { Engine = new DualRegimeState(true, 0.5, 0.0) };
        FlightState other = dualInitial with { Engine = new DualRegimeState(true, 0.5, 0.2) };
        a.SpawnAirframe(assets, "dual.simdef", "air.simdef", null, in powered);
        b.SpawnAirframe(assets, "dual.simdef", "air.simdef", null, in other);
        Assert.NotEqual(Digest(in a), Digest(in b));

        // A legacy-only multi-body world keeps schema 18 and its legacy state unchanged.
        SimWorld legacyOnly = SimWorld.CreateMultiBody(Dt, Seed, 8, 32, assets.ConfigSetHash);
        EntityHandle onlyLegacy = legacyOnly.SpawnAirframe(assets, "legacy.simdef", "air.simdef", null, in legacyInitial);
        Assert.Equal(SimEntityKind.Airframe, legacyOnly.GetEntityKind(onlyLegacy));
        SimSnapshot legacySnapshot = SimWorld.CaptureSnapshot(in legacyOnly);
        Assert.Equal(18u, legacySnapshot.Header.SchemaVersion);
    }

    [Fact]
    public void WarmedDualTicksDoNotAllocateInSingleOrMultiBodyWorlds()
    {
        SimDefSet assets = DualAssets();
        FlightState initial = State(new Vec3d(80, 0, 0), 3000);
        var input = new PlayerInput { ThrottleLin = 0.85 };

        // Single body: warm the dual tick path, then measure a long run with a mid-run throttle change.
        SimWorld single = SimWorld.CreateFlight(Dt, 7, 8, 32, assets, "dual.simdef", "air.simdef", initial);
        SimWorld.AdvanceSteps(ref single, in input, 600, Dt);
        int singleGen0Before = GC.CollectionCount(0);
        long beforeSingle = GC.GetAllocatedBytesForCurrentThread();
        SimWorld.AdvanceSteps(ref single, in input, 600, Dt);
        long singleBytes = GC.GetAllocatedBytesForCurrentThread() - beforeSingle;
        int singleGen0Delta = GC.CollectionCount(0) - singleGen0Before;
        Assert.Equal(0L, singleBytes);
        Assert.Equal(0, singleGen0Delta);

        // Multi body: one dual airframe and one legacy airframe, warmed, then measured tick by tick.
        SimWorld multi = SimWorld.CreateMultiBody(Dt, 23UL, 8, 32, assets.ConfigSetHash);
        EntityHandle dual = multi.SpawnAirframe(assets, "dual.simdef", "air.simdef", null, in initial);
        EntityHandle legacy = multi.SpawnAirframe(assets, "legacy.simdef", "air.simdef", null, in initial);
        multi.SetAirframeInput(dual, input);
        multi.SetAirframeInput(legacy, new PlayerInput { ThrottleLin = 0.5 });
        for (int tick = 0; tick < 300; tick++)
        {
            SimWorld.AdvanceSteps(ref multi, default, 1, Dt);
        }

        int gen0Before = GC.CollectionCount(0);
        long beforeMulti = GC.GetAllocatedBytesForCurrentThread();
        for (int tick = 0; tick < 300; tick++)
        {
            SimWorld.AdvanceSteps(ref multi, default, 1, Dt);
        }

        long multiBytes = GC.GetAllocatedBytesForCurrentThread() - beforeMulti;
        int gen0Delta = GC.CollectionCount(0) - gen0Before;
        Assert.Equal(0L, multiBytes);
        Assert.Equal(0, gen0Delta);
        Assert.True(multi.TryGetAirframeState(dual, out FlightState dualState, out _));
        Assert.True(dualState.Engine.Initialized);
        Assert.True(dualState.Engine.DryPowerFrac > 0.99);
        // Throttle 0.85 commands dry 1 and AB 0.25, so the AB fraction settles at 0.25.
        Assert.InRange(dualState.Engine.AbPowerFrac, 0.249, 0.251);
    }

    // ---------------------------------------------------------------------------------------------
    // Helpers.
    // ---------------------------------------------------------------------------------------------

    private const string FuelBlock = """
        fuel:
          capacity_kg: 400
          full_inertia: { x_kg_m2: 1800, y_kg_m2: 2300, z_kg_m2: 3400 }
          full_cg_shift_x_m: 0.3

        """;

    private const string DualBlock = """
        dual_regime_propulsion:
          mil_throttle: 0.8
          ab_min_fraction: 0.0
          dry_lag_up_s: 0.5
          dry_lag_down_s: 0.7
          ab_lag_up_s: 0.3
          ab_lag_down_s: 0.4
          dry_idle_thrust_table:
            mach: [0.0, 1.0, 2.0]
            rows:
              - { altitude_m: 0, thrust_n: [3000, 3600, 4200] }
              - { altitude_m: 10000, thrust_n: [1200, 1500, 1800] }
          dry_mil_thrust_table:
            mach: [0.0, 1.0, 2.0]
            rows:
              - { altitude_m: 0, thrust_n: [9000, 10800, 12600] }
              - { altitude_m: 10000, thrust_n: [3600, 4500, 5400] }
          tsfc_dry_kg_per_n_s_table:
            mach: [0.0, 1.0, 2.0]
            rows:
              - { altitude_m: 0, tsfc_kg_per_n_s: [0.000091552734375, 0.0001068115234375, 0.0001220703125] }
              - { altitude_m: 10000, tsfc_kg_per_n_s: [0.0000762939453125, 0.000091552734375, 0.0001068115234375] }
          ab_max_thrust_table:
            mach: [0.0, 1.0, 2.0]
            rows:
              - { altitude_m: 0, thrust_n: [24000, 27000, 30000] }
              - { altitude_m: 10000, thrust_n: [9600, 11400, 13200] }
          tsfc_ab_total_kg_per_n_s_table:
            mach: [0.0, 1.0, 2.0]
            rows:
              - { altitude_m: 0, tsfc_kg_per_n_s: [0.00030517578125, 0.0003204345703125, 0.000335693359375] }
              - { altitude_m: 10000, tsfc_kg_per_n_s: [0.0002899169921875, 0.00030517578125, 0.0003204345703125] }

        """;

    private const string DryOnlyDualBlock = """
        dual_regime_propulsion:
          mil_throttle: 1.0
          dry_lag_up_s: 0.5
          dry_lag_down_s: 0.7
          dry_idle_thrust_table:
            mach: [0.0, 1.0, 2.0]
            rows:
              - { altitude_m: 0, thrust_n: [3000, 3600, 4200] }
              - { altitude_m: 10000, thrust_n: [1200, 1500, 1800] }
          dry_mil_thrust_table:
            mach: [0.0, 1.0, 2.0]
            rows:
              - { altitude_m: 0, thrust_n: [9000, 10800, 12600] }
              - { altitude_m: 10000, thrust_n: [3600, 4500, 5400] }
          tsfc_dry_kg_per_n_s_table:
            mach: [0.0, 1.0, 2.0]
            rows:
              - { altitude_m: 0, tsfc_kg_per_n_s: [0.000091552734375, 0.0001068115234375, 0.0001220703125] }
              - { altitude_m: 10000, tsfc_kg_per_n_s: [0.0000762939453125, 0.000091552734375, 0.0001068115234375] }

        """;

    private static DualRegimePropulsion Engine(double milThrottle = 0.8, double abMin = 0.0, double dryUp = 0.5,
        double dryDown = 0.7, double abUp = 0.3, double abDown = 0.4) => milThrottle < 1.0
        ? new DualRegimePropulsion(milThrottle, abMin, dryUp, dryDown, abUp, abDown, Altitudes, Machs, Idle, Mil,
            TsfcDry, AbMax, TsfcAb)
        : new DualRegimePropulsion(milThrottle, 0.0, dryUp, dryDown, abUp, abDown, Altitudes, Machs, Idle, Mil, TsfcDry);

    private static AirframeDefinition DualAirframe(DualRegimePropulsion engine, FuelSystem? tank = null)
    {
        var inert = new AeroStation(default, 1, 0, 0, 0, 0, 0, 0);
        return new AirframeDefinition(1000, new Vec3d(1600, 2100, 3200), 0,
            inert with { OffsetM = new Vec3d(0, 2, 0) }, inert, inert, inert,
            fuel: tank ?? Tank, dualRegimePropulsion: engine);
    }

    private static AirframeDefinition LegacyAirframe(double maximumThrustN, double thrustLagS, FuelSystem? tank)
    {
        var inert = new AeroStation(default, 1, 0, 0, 0, 0, 0, 0);
        return new AirframeDefinition(1000, new Vec3d(1600, 2100, 3200), maximumThrustN,
            inert with { OffsetM = new Vec3d(0, 2, 0) }, inert, inert, inert,
            thrustLagS: thrustLagS, fuel: tank);
    }

    private static AerodynamicTables BaseTables()
    {
        const double Degree = Math.PI / 180;
        AeroTerm[] terms =
        [
            new(AeroCoefficient.Cx, AeroRate.None, [], [-0.03]),
            new(AeroCoefficient.Cy, AeroRate.None, [], [0.0]),
            new(AeroCoefficient.Cz, AeroRate.None, [], [-0.3]),
            new(AeroCoefficient.Cl, AeroRate.None, [], [0.0]),
            new(AeroCoefficient.Cm, AeroRate.None, [], [0.04]),
            new(AeroCoefficient.Cn, AeroRate.None, [], [0.0]),
        ];
        return new AerodynamicTables(new ReferenceGeometry(16, 10, 1.6), new Vec3d(-0.5, 0, 0.2),
            new SurfaceLimits(20 * Degree, 25 * Degree, 25 * Degree), new AngleRange(-10 * Degree, 30 * Degree),
            new AngleRange(-20 * Degree, 20 * Degree), terms);
    }

    private static SimDefSet DualAssets()
    {
        string source = File.ReadAllText(Path.Combine(AppContext.BaseDirectory, "FlightFixtures", "synthetic-airframe.yaml"));
        string dualYaml = source.Replace("maximum_thrust_n: 1800\n", string.Empty, StringComparison.Ordinal) +
            "\n" + FuelBlock + DualBlock;
        string legacyYaml = source + "\n" + FuelBlock + "  maximum_flow_kg_per_s: 24\n";
        byte[] air = ConfigBaker.Bake(File.ReadAllText(Path.Combine(AppContext.BaseDirectory, "FlightFixtures", "air.yaml")));
        return SimDef.Load(new Dictionary<string, ReadOnlyMemory<byte>>
        {
            ["air.simdef"] = air,
            ["dual.simdef"] = ConfigBaker.Bake(dualYaml),
            ["legacy.simdef"] = ConfigBaker.Bake(legacyYaml),
            ["plain.simdef"] = ConfigBaker.Bake(source),
        });
    }

    private static FlightState State(Vec3d velocity, double altitudeM = 1000, double fuelBurnedKg = 0,
        DualRegimeState? engine = null) => new(new Vec3d(0, 0, altitudeM), velocity, new Quatd(0, 0, 0, 1), default)
        {
            FuelBurnedKg = fuelBurnedKg,
            Engine = engine ?? default,
        };

    private static FlightState FlySequence(FlightSetup setup, FlightState state, double[] throttles)
    {
        FlightState current = state;
        for (int tick = 0; tick < throttles.Length; tick++)
        {
            current = FlightDynamics.Step(setup, current, new PlayerInput { ThrottleLin = throttles[tick] }, tick * Dt, Dt);
        }

        return current;
    }

    // Independent bilinear lookup over the raw altitude-row / Mach-column test tables.
    private static double Bilinear(double[] values, double altitudeM, double mach)
    {
        int row = 0;
        while (row < Altitudes.Length - 2 && altitudeM > Altitudes[row + 1])
        {
            row++;
        }

        int column = 0;
        while (column < Machs.Length - 2 && mach > Machs[column + 1])
        {
            column++;
        }

        double rowWeight = Math.Clamp((altitudeM - Altitudes[row]) / (Altitudes[row + 1] - Altitudes[row]), 0, 1);
        double columnWeight = Math.Clamp((mach - Machs[column]) / (Machs[column + 1] - Machs[column]), 0, 1);
        int index = (row * Machs.Length) + column;
        double lower = values[index] + ((values[index + 1] - values[index]) * columnWeight);
        int below = index + Machs.Length;
        double upper = values[below] + ((values[below + 1] - values[below]) * columnWeight);
        return lower + ((upper - lower) * rowWeight);
    }

    private static (double ThrustN, double MassFlowKgPerS) Expected(DualRegimePropulsion engine, double altitudeM,
        double mach, double dry, double ab)
    {
        double tIdle = Bilinear(Idle, altitudeM, mach);
        double tMil = Bilinear(Mil, altitudeM, mach);
        double tsfcDry = Bilinear(TsfcDry, altitudeM, mach);
        double tDry = tIdle + (dry * (tMil - tIdle));
        if (!engine.HasAfterburnerTables)
        {
            return (tDry, tsfcDry * tDry);
        }

        double tAbMax = Bilinear(AbMax, altitudeM, mach);
        double tsfcAb = Bilinear(TsfcAb, altitudeM, mach);
        double tAb = ab * (tAbMax - tMil);
        double flow = (tsfcDry * tDry) + (ab * ((tsfcAb * tAbMax) - (tsfcDry * tMil)));
        return (tDry + tAb, flow);
    }

    private static double Speed(in FlightState state) =>
        Math.Sqrt((state.VelocityMps.X * state.VelocityMps.X) + (state.VelocityMps.Y * state.VelocityMps.Y) +
            (state.VelocityMps.Z * state.VelocityMps.Z));

    // Expected outputs at the state's actual position and wind-relative speed (the runtime samples there).
    private static (double ThrustN, double MassFlowKgPerS) ExpectedAt(DualRegimePropulsion engine, in FlightState state,
        double dry, double ab) => Expected(engine, state.PositionM.Z, Speed(state) / SpeedOfSoundMps, dry, ab);

    private static byte[] Digest(in SimWorld world)
    {
        var digest = new byte[32];
        SimWorld.ComputeStateHash(in world, digest);
        return digest;
    }

    private sealed class TestAir : IAtmosphereService
    {
        public AtmosphereSample Sample(Vec3d positionM, double simTimeS) => new()
        {
            TemperatureK = 288.15,
            DensityKgM3 = 1.2,
            SpeedOfSoundMps = SpeedOfSoundMps,
        };
    }
}
