using System;
using System.Collections.Generic;
using System.Globalization;
using System.Reflection;
using AircraftTuner.Model;
using SimCli;
using SimCore;
using SimCore.Contracts;

namespace AircraftTuner.Engine;

internal readonly record struct ControlSample(bool Initialized, double PitchLin, double RollLin, double YawLin, double LoadFactorLin);

internal sealed record FlightSample(
    double TimeS,
    double AltitudeM,
    double TrueAirspeedMps,
    double LoadFactor,
    double PitchRateDps,
    double RollRateDps,
    double YawRateDps,
    double SideslipDeg,
    double AlphaDeg,
    double PitchSurface,
    double RollSurface,
    double YawSurface,
    bool ControlInitialized,
    double InputPitch,
    double InputRoll,
    double InputYaw)
{
    public bool InputSaturated => Math.Abs(InputPitch) >= 0.999 || Math.Abs(InputRoll) >= 0.999 || Math.Abs(InputYaw) >= 0.999;
}

internal sealed record ScenarioRunResult(
    ScenarioSpec Scenario,
    string Split,
    string ConditionId,
    string PerturbationId,
    IReadOnlyList<FlightSample> Samples,
    AeroRanges Flags,
    string AeroFlags,
    double DtS);

/// <summary>
/// Runs one deterministic handling protocol in a fresh SimWorld. All simulation state is local to the
/// call. Control positions and measured load factor are read from the simulator's existing state only;
/// SimCore is not modified.
/// </summary>
internal static class FlightSimulator
{
    private const double GravityMps2 = 9.80665;
    private const double Degree = Math.PI / 180.0;

    // FlightState.Control is internal to SimCore. Reading it keeps this tool from editing SimCore just to
    // expose telemetry; it is strictly read-only and never feeds a command or modifies simulator state.
    private static readonly PropertyInfo ControlProperty =
        typeof(FlightState).GetProperty("Control", BindingFlags.Instance | BindingFlags.NonPublic)
        ?? throw new InvalidOperationException("SimCore FlightState.Control diagnostic property was not found");

    private static readonly Dictionary<string, PropertyInfo> ControlProperties = new(StringComparer.Ordinal)
    {
        ["Initialized"] = RequireControlProperty("Initialized"),
        ["PitchLin"] = RequireControlProperty("PitchLin"),
        ["RollLin"] = RequireControlProperty("RollLin"),
        ["YawLin"] = RequireControlProperty("YawLin"),
        ["LoadFactorLin"] = RequireControlProperty("LoadFactorLin"),
    };

    public static ScenarioRunResult Run(
        TuningSpec spec,
        CandidateAsset asset,
        ScenarioSpec scenario,
        string split,
        string conditionId,
        PerturbationSpec? perturbation)
    {
        double dt = spec.Evaluation.DtS;
        string perturbationId = perturbation?.Id ?? "nominal";
        int durationTicks = (int)Math.Round(scenario.DurationS / dt, MidpointRounding.AwayFromZero);
        if (durationTicks < 1)
        {
            throw new InvalidOperationException($"scenario '{scenario.Id}' duration is shorter than one tick");
        }

        AirframeDefinition definition = asset.Definition;
        AtmosphereService atmosphere = asset.Set.Atmospheres[SimDef.NormalizePackPath(spec.Aircraft.AtmosphereKey)];
        double grossMass = definition.Fuel is null ? definition.MassKg : spec.Aircraft.GrossMassKg;
        var solver = PerformanceSolver.ForGrossMass(definition, grossMass);
        double speed = scenario.Mach * solver.SpeedOfSoundMps(scenario.AltitudeM);
        PerformanceSolver.EnergyPoint level = solver.Turning(scenario.AltitudeM, speed, 1.0)
            ?? throw new InvalidOperationException($"no level 1g trim exists at {scenario.AltitudeM.ToString("R", CultureInfo.InvariantCulture)} m, Mach {scenario.Mach.ToString("R", CultureInfo.InvariantCulture)}");
        AeroRanges trimFlags = solver.OutOfRange(scenario.AltitudeM, level.Point);
        FlightState initial = solver.State(scenario.AltitudeM, level.Point);

        double basePitch;
        double baseRoll;
        double baseYaw;
        if (scenario.Trim == ScenarioTrim.Trimmed)
        {
            if (trimFlags != AeroRanges.None)
            {
                throw new InvalidOperationException($"trim point for scenario '{scenario.Id}' lies outside the aerodynamic tables ({trimFlags})");
            }

            basePitch = level.Point.PitchLin;
            baseRoll = level.Point.RollLin;
            baseYaw = level.Point.YawLin;
        }
        else
        {
            basePitch = 0.0;
            baseRoll = 0.0;
            baseYaw = 0.0;
        }

        SimWorld world = SimWorld.CreateFlight(
            dt,
            scenario.Seed,
            4,
            4,
            asset.Set,
            spec.Aircraft.AirframeKey,
            spec.Aircraft.AtmosphereKey,
            initial);
        var samples = new List<FlightSample>(durationTicks + 1);
        AeroRanges flags = trimFlags;

        if (scenario.Trim == ScenarioTrim.Trimmed && scenario.SettleS > 0.0)
        {
            int settleTicks = (int)Math.Round(scenario.SettleS / dt, MidpointRounding.AwayFromZero);
            var settleInput = new PlayerInput
            {
                ThrottleLin = scenario.Throttle,
                PitchLin = basePitch,
                RollLin = baseRoll,
                YawLin = baseYaw,
            };
            for (int tick = 0; tick < settleTicks; tick++)
            {
                SimWorld.AdvanceSteps(ref world, in settleInput, 1, dt);
                flags |= world.LastAerodynamicRanges;
            }
        }

        samples.Add(Sample(world.AirframeState, atmosphere, 0.0, 1.0, basePitch, baseRoll, baseYaw));

        for (int tick = 1; tick <= durationTicks; tick++)
        {
            double time = tick * dt;
            double commandTime = (tick - 1) * dt + 1e-12;
            double incrementPitch = 0.0;
            double incrementRoll = 0.0;
            double incrementYaw = 0.0;
            foreach (StickSegment segment in scenario.Stick)
            {
                if (commandTime >= segment.FromS && commandTime < segment.ToS)
                {
                    incrementPitch += segment.Pitch;
                    incrementRoll += segment.Roll;
                    incrementYaw += segment.Yaw;
                }
            }

            double pitch = Math.Clamp(basePitch + incrementPitch, -1.0, 1.0);
            double roll = Math.Clamp(baseRoll + incrementRoll, -1.0, 1.0);
            double yaw = Math.Clamp(baseYaw + incrementYaw, -1.0, 1.0);
            var input = new PlayerInput
            {
                ThrottleLin = scenario.Throttle,
                PitchLin = pitch,
                RollLin = roll,
                YawLin = yaw,
            };
            SimWorld.AdvanceSteps(ref world, in input, 1, dt);
            flags |= world.LastAerodynamicRanges;
            samples.Add(Sample(world.AirframeState, atmosphere, time, dt, pitch, roll, yaw));
        }

        return new ScenarioRunResult(scenario, split, conditionId, perturbationId, samples, flags, flags.ToString(), dt);
    }

    private static FlightSample Sample(
        FlightState state,
        AtmosphereService atmosphere,
        double timeS,
        double dt,
        double inputPitch,
        double inputRoll,
        double inputYaw)
    {
        AtmosphereSample air = atmosphere.Sample(state.PositionM, timeS);
        var relative = new Vec3d(
            state.VelocityMps.X - air.WindMps.X,
            state.VelocityMps.Y - air.WindMps.Y,
            state.VelocityMps.Z - air.WindMps.Z);
        Vec3d flow = FrameRotation.Rotate(FrameRotation.Inverse(state.BodyToWorld), relative);
        double speed = Math.Sqrt((flow.X * flow.X) + (flow.Y * flow.Y) + (flow.Z * flow.Z));
        double alpha = speed > 1e-12 ? Math.Atan2(flow.Z, flow.X) / Degree : 0.0;
        double beta = speed > 1e-12 ? Math.Asin(Math.Clamp(flow.Y / speed, -1.0, 1.0)) / Degree : 0.0;
        ControlSample control = ReadControl(state);
        Vec3d rates = state.BodyRatesRadps;
        return new FlightSample(
            timeS,
            state.PositionM.Z,
            speed,
            control.Initialized ? control.LoadFactorLin : 1.0,
            rates.Y / Degree,
            rates.X / Degree,
            rates.Z / Degree,
            beta,
            alpha,
            control.Initialized ? control.PitchLin : 0.0,
            control.Initialized ? control.RollLin : 0.0,
            control.Initialized ? control.YawLin : 0.0,
            control.Initialized,
            inputPitch,
            inputRoll,
            inputYaw);
    }

    private static ControlSample ReadControl(FlightState state)
    {
        object boxed = ControlProperty.GetValue(state)
            ?? throw new InvalidOperationException("FlightState.Control returned null");
        return new ControlSample(
            (bool)(ControlProperties["Initialized"].GetValue(boxed) ?? throw new InvalidOperationException("ControlState.Initialized missing")),
            (double)(ControlProperties["PitchLin"].GetValue(boxed) ?? throw new InvalidOperationException("ControlState.PitchLin missing")),
            (double)(ControlProperties["RollLin"].GetValue(boxed) ?? throw new InvalidOperationException("ControlState.RollLin missing")),
            (double)(ControlProperties["YawLin"].GetValue(boxed) ?? throw new InvalidOperationException("ControlState.YawLin missing")),
            (double)(ControlProperties["LoadFactorLin"].GetValue(boxed) ?? throw new InvalidOperationException("ControlState.LoadFactorLin missing")));
    }

    private static PropertyInfo RequireControlProperty(string name) =>
        typeof(FlightState).Assembly.GetType("SimCore.ControlState")?.GetProperty(name, BindingFlags.Instance | BindingFlags.Public | BindingFlags.NonPublic)
        ?? throw new InvalidOperationException($"SimCore.ControlState.{name} diagnostic property was not found");
}
