using System;
using System.Collections.Generic;
using System.IO;
using SimCli;
using SimCore;
using SimCore.Contracts;
using Xunit;

namespace SimTests;

public sealed class OrdnanceClosedLoopTests
{
    private const double Dt = 1.0 / 120;
    private static readonly Quatd Identity = new(0, 0, 0, 1);

    [Fact]
    public void StationaryAndCrossingTargetsAreInterceptedInBoost()
    {
        (SimDefSet assets, string key) = GuidedAssets();
        var stationary = new TargetState(V(2000, 200, 1000), default, default);
        SimulationResult stationaryResult = Simulate(assets, key, Initial(), stationary, 15);
        Assert.True(stationaryResult.MissDistanceM < 5,
            $"stationary miss={stationaryResult.MissDistanceM} time={stationaryResult.MinTimeS}");

        var crossing = new TargetState(V(2500, 0, 1000), V(0, 150, 0), default);
        SimulationResult crossingResult = Simulate(assets, key, Initial(300), crossing, 15);
        Assert.True(crossingResult.MissDistanceM < 5,
            $"crossing miss={crossingResult.MissDistanceM} time={crossingResult.MinTimeS}");
    }

    [Fact]
    public void ManeuveringTargetIsInterceptedDuringPostBurnoutCoast()
    {
        (SimDefSet assets, string key) = GuidedAssets();
        var target = new TargetState(V(3500, 0, 1000), V(0, 120, 0), V(-20, 0, 0));
        SimulationResult result = Simulate(assets, key, Initial(300), target, 25);
        Assert.True(result.MinTimeS > 6.0, $"intercept time {result.MinTimeS}");
        Assert.True(result.MissDistanceM < 10,
            $"coast miss={result.MissDistanceM} time={result.MinTimeS}");
        Assert.True(result.FinalTimeS > 6.0);
    }

    [Fact]
    public void HighGSteeringBleedsEnergyThroughInducedDrag()
    {
        (SimDefSet assets, string key) = GuidedAssets();
        // Burnout state for both, so only aerodynamic steering and drag remain.
        OrdnanceState burnout = Initial(180) with { ElapsedS = 10 };
        SimWorld straight = SimWorld.CreateOrdnance(Dt, 7, 4, 4, assets, key, "air.simdef", burnout);
        SimWorld turning = SimWorld.CreateOrdnance(Dt, 7, 4, 4, assets, key, "air.simdef", burnout);
        turning.SetOrdnanceTargetTrack(new OrdnanceTargetTrack(V(0, 1500, 1000), default, default, true));
        for (int step = 0; step < 240; step++)
        {
            SimWorld.AdvanceSteps(ref straight, default, 1, Dt);
            SimWorld.AdvanceSteps(ref turning, default, 1, Dt);
        }

        double straightSpeed = Length(straight.Ordnance.VelocityMps);
        double turningSpeed = Length(turning.Ordnance.VelocityMps);
        Assert.True(straightSpeed - turningSpeed > 1.0,
            $"straight={straightSpeed} turning={turningSpeed}");
        Assert.True(double.Hypot(turning.Ordnance.FinYawRad, turning.Ordnance.FinPitchRad) > 0);
    }

    [Fact]
    public void Hobs120TurnsInLatchesAndDoesNotUturnAfterCpa()
    {
        (SimDefSet assets, string key) = GuidedAssets();
        double angle = 120 * Math.PI / 180;
        var target = new TargetState(V(1500 * Math.Cos(angle), 1500 * Math.Sin(angle), 1000), default, default);
        SimulationResult result = Simulate(assets, key, Initial(250), target, 40, stopAfterCpa: 2);
        Assert.True(result.InitialClosing < 0);
        Assert.True(result.Latched, "turn-in never latched");
        Assert.True(result.LatchTimeS > 0);
        Assert.True(result.CpaOccurred, "missile never passed the target");
        Assert.True(result.MissDistanceM < 800,
            $"hobs miss={result.MissDistanceM} time={result.MinTimeS} latch={result.LatchTimeS}");
        Assert.False(result.TurnInReactivatedAfterLatch);
        Assert.True(result.CommandAfterPassZero,
            $"command after pass={result.CommandAfterPassMagnitude} closing={result.FinalClosing} steps={result.StepsPastCpa}");
    }

    [Fact]
    public void GuidanceCadenceIsAnchoredAtNonDivisorRates()
    {
        (SimDefSet assets, string key) = GuidedAssets();

        var midcourseTrack = new OrdnanceTargetTrack(V(1000, 0, 1000), default, default, true);
        SimWorld midcourse = SimWorld.CreateOrdnance(Dt, 7, 4, 4, assets, key, "air.simdef",
            new OrdnanceState(V(0, 0, 1000), V(15, 0, 0), Identity, default), midcourseTrack);
        int midcourseUpdates = 0;
        double previousNext = midcourse.Ordnance.NextGuidanceTimeS;
        for (int step = 0; step < 480; step++)
        {
            SimWorld.AdvanceSteps(ref midcourse, default, 1, Dt);
            if (midcourse.Ordnance.NextGuidanceTimeS != previousNext)
            {
                midcourseUpdates++;
                previousNext = midcourse.Ordnance.NextGuidanceTimeS;
            }
        }

        Assert.Equal(100, midcourseUpdates);
        Near(4.0, midcourse.Ordnance.NextGuidanceTimeS, 1e-9);

        var terminalTrack = new OrdnanceTargetTrack(V(15, 0, 1000), default, default, true);
        SimWorld terminal = SimWorld.CreateOrdnance(Dt, 7, 4, 4, assets, key, "air.simdef",
            new OrdnanceState(V(0, 0, 1000), V(15, 0, 0), Identity, default), terminalTrack);
        int terminalUpdates = 0;
        previousNext = terminal.Ordnance.NextGuidanceTimeS;
        for (int step = 0; step < 48; step++)
        {
            SimWorld.AdvanceSteps(ref terminal, default, 1, Dt);
            if (terminal.Ordnance.NextGuidanceTimeS != previousNext)
            {
                terminalUpdates++;
                previousNext = terminal.Ordnance.NextGuidanceTimeS;
            }
        }

        Assert.Equal(30, terminalUpdates);
        Near(0.4, terminal.Ordnance.NextGuidanceTimeS, 1e-9);
    }

    private static OrdnanceState Initial(double speed = 250) =>
        new(new Vec3d(0, 0, 1000), new Vec3d(speed, 0, 0), Identity, default);

    private static SimulationResult Simulate(SimDefSet assets, string key, in OrdnanceState initial,
        TargetState target, double durationS, double stopAfterCpa = 0)
    {
        SimWorld world = SimWorld.CreateOrdnance(Dt, 7, 4, 4, assets, key, "air.simdef", initial,
            new OrdnanceTargetTrack(target.Position, target.Velocity, target.Acceleration, true));
        var result = new SimulationResult();
        Vec3d initialRelative = Subtract(target.Position, initial.PositionM);
        double initialRange = Length(initialRelative);
        Vec3d initialRelativeVelocity = Subtract(target.Velocity, initial.VelocityMps);
        result.InitialClosing = initialRange > 0 ? -Dot(initialRelative, initialRelativeVelocity) / initialRange : 0;
        Vec3d previousMissile = world.Ordnance.PositionM;
        Vec3d previousTarget = target.Position;
        int steps = (int)Math.Ceiling(durationS / Dt);
        bool passed = false;
        double passTime = 0;
        double previousNext = world.Ordnance.NextGuidanceTimeS;
        for (int step = 0; step < steps; step++)
        {
            world.SetOrdnanceTargetTrack(new OrdnanceTargetTrack(target.Position, target.Velocity,
                target.Acceleration, true));
            SimWorld.AdvanceSteps(ref world, default, 1, Dt);
            target.Velocity = Add(target.Velocity, Scale(target.Acceleration, Dt));
            target.Position = Add(target.Position, Scale(target.Velocity, Dt));
            OrdnanceState state = world.Ordnance;
            (double distance, double fraction) = SegmentDistance(previousMissile, state.PositionM,
                previousTarget, target.Position);
            if (distance < result.MissDistanceM)
            {
                result.MissDistanceM = distance;
                result.MinTimeS = (step + fraction) * Dt;
            }

            if (!result.Latched && state.TurnInLatched)
            {
                result.Latched = true;
                result.LatchTimeS = (step + 1) * Dt;
            }
            else if (result.Latched && !state.TurnInLatched)
            {
                result.TurnInReactivatedAfterLatch = true;
            }

            if (result.Latched)
            {
                Vec3d relative = Subtract(target.Position, state.PositionM);
                double range = Length(relative);
                Vec3d relativeVelocity = Subtract(target.Velocity, state.VelocityMps);
                double closing = range > 0 ? -Dot(relative, relativeVelocity) / range : 0;
                if (!passed && closing <= 0)
                {
                    passed = true;
                    passTime = (step + 1) * Dt;
                    result.CpaOccurred = true;
                }

                if (passed && stopAfterCpa > 0 && (step + 1) * Dt - passTime >= stopAfterCpa)
                {
                    result.CommandAfterPassMagnitude = Length(state.CommandedAccelerationMps2);
                    result.FinalClosing = closing;
                    result.StepsPastCpa++;
                }
            }

            if (result.Latched && state.NextGuidanceTimeS != previousNext)
            {
                previousNext = state.NextGuidanceTimeS;
            }

            result.FinalTimeS = (step + 1) * Dt;
        }

        if (stopAfterCpa > 0)
        {
            result.CommandAfterPassZero = result.CommandAfterPassMagnitude <= 1e-9 &&
                result.StepsPastCpa > 0;
        }

        result.FinalOrdnance = world.Ordnance;
        return result;
    }

    private static (double Distance, double Fraction) SegmentDistance(Vec3d a0, Vec3d a1, Vec3d b0, Vec3d b1)
    {
        Vec3d r0 = Subtract(b0, a0);
        Vec3d r1 = Subtract(b1, a1);
        Vec3d delta = Subtract(r1, r0);
        double denominator = Dot(delta, delta);
        double fraction = denominator > 0 ? Math.Clamp(-Dot(r0, delta) / denominator, 0, 1) : 0;
        Vec3d closest = Add(r0, Scale(delta, fraction));
        return (Length(closest), fraction);
    }

    private static (SimDefSet Assets, string Key) GuidedAssets()
    {
        var packs = new Dictionary<string, ReadOnlyMemory<byte>>
        {
            ["guided.simdef"] = ConfigBaker.Bake(Fixture("OrdnanceFixtures/guided-ordnance.yaml")),
            ["air.simdef"] = ConfigBaker.Bake(Fixture("FlightFixtures/air.yaml"))
        };
        return (SimDef.Load(packs), "guided.simdef");
    }

    private static string Fixture(string relative) =>
        File.ReadAllText(Path.Combine(AppContext.BaseDirectory, relative));

    private static Vec3d V(double x, double y, double z) => new(x, y, z);

    private static Vec3d Add(Vec3d a, Vec3d b) => new(a.X + b.X, a.Y + b.Y, a.Z + b.Z);

    private static Vec3d Subtract(Vec3d a, Vec3d b) => new(a.X - b.X, a.Y - b.Y, a.Z - b.Z);

    private static Vec3d Scale(Vec3d a, double s) => new(a.X * s, a.Y * s, a.Z * s);

    private static double Dot(Vec3d a, Vec3d b) => (a.X * b.X) + (a.Y * b.Y) + (a.Z * b.Z);

    private static double Length(Vec3d a) => double.Hypot(double.Hypot(a.X, a.Y), a.Z);

    private static void Near(double expected, double actual, double tolerance) =>
        Assert.InRange(Math.Abs(actual - expected), 0, tolerance);

    private sealed class TargetState(Vec3d position, Vec3d velocity, Vec3d acceleration)
    {
        public Vec3d Position { get; set; } = position;
        public Vec3d Velocity { get; set; } = velocity;
        public Vec3d Acceleration { get; } = acceleration;
    }

    private sealed class SimulationResult
    {
        public double MissDistanceM { get; set; } = double.PositiveInfinity;
        public double MinTimeS { get; set; }
        public double FinalTimeS { get; set; }
        public double InitialClosing { get; set; }
        public bool Latched { get; set; }
        public double LatchTimeS { get; set; }
        public bool CpaOccurred { get; set; }
        public bool TurnInReactivatedAfterLatch { get; set; }
        public double CommandAfterPassMagnitude { get; set; }
        public bool CommandAfterPassZero { get; set; }
        public double FinalClosing { get; set; }
        public int StepsPastCpa { get; set; }
        public OrdnanceState FinalOrdnance { get; set; }
    }
}
