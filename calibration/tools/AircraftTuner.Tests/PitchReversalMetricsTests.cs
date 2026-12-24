using System;
using System.Collections.Generic;
using System.Globalization;
using System.IO;
using System.Linq;
using System.Text.Json;
using AircraftTuner.Engine;
using AircraftTuner.Model;
using AircraftTuner.Spec;
using SimCore;
using Xunit;

namespace AircraftTuner.Tests;

public sealed class PitchReversalMetricsTests
{
    private static readonly string[] ReversalMetrics =
    [
        "pitch_elevator_reversal_count",
        "load_factor_step_overshoot_pct",
        "load_factor_step_overshoot_g",
        "load_factor_settling_time_from_reversal_s",
        "pitch_reversal_onset_s",
    ];

    // 9 g ceiling / -3 g floor with a 0.10 knee: full-stick shaped targets are 8.976159... g and -2.976159... g.
    private static readonly LoadFactorLaw StepLaw = new(9.0, -3.0, 0.10, 0.18, 0.8);
    private static readonly double ExpectedPositive = 8.9 + (0.1 * Math.Tanh(1.0));
    private static readonly double ExpectedNegative = -2.9 - (0.1 * Math.Tanh(1.0));

    private static ScenarioSpec Reversal(params StickSegment[] stick) =>
        new("unit_pitch_reversal", ScenarioProtocol.PitchReversal, 3000.0, 0.85, ScenarioTrim.Trimmed, 1.0, 0.4, 2.0, 1UL, stick, null);

    private static List<PitchReversalSample> Trace(params (double Time, double Load, double InputPitch, double Surface)[] rows)
    {
        var samples = new List<PitchReversalSample>(rows.Length);
        foreach ((double time, double load, double inputPitch, double surface) in rows)
        {
            samples.Add(new PitchReversalSample(time, load, inputPitch, surface));
        }

        return samples;
    }

    private static PitchReversalSample Surface(double surface, bool initialized = true) => new(0.0, 1.0, 0.0, surface, initialized);

    private static void AssertNeutral(PitchReversalResult result)
    {
        Assert.Equal(0.0, result.OnsetS);
        Assert.Equal(0.0, result.BeforeCommandG);
        Assert.Equal(0.0, result.TargetCommandG);
        Assert.Equal(0.0, result.StepG);
        Assert.Equal(0.0, result.OvershootG);
        Assert.Equal(0.0, result.OvershootPct);
        Assert.Equal(0.0, result.SettlingTimeS);
        Assert.Equal(0, result.ElevatorReversalCount);
    }

    [Fact]
    public void ShapedCommandMirrorsSoftCeilingFloorAtFullScaleAndBelowKnee()
    {
        Assert.Equal(8.9761594156, ExpectedPositive, 9);
        Assert.Equal(-2.9761594156, ExpectedNegative, 9);
        Assert.Equal(ExpectedPositive, PitchReversalCalculator.ShapedLoadFactorCommand(1.0, StepLaw), 12);
        Assert.Equal(ExpectedNegative, PitchReversalCalculator.ShapedLoadFactorCommand(-1.0, StepLaw), 12);
        Assert.Equal(8.976, PitchReversalCalculator.ShapedLoadFactorCommand(1.0, StepLaw), 3);
        Assert.Equal(-2.976, PitchReversalCalculator.ShapedLoadFactorCommand(-1.0, StepLaw), 3);

        // Below the knee the command is the plain linear expansion around 1 g.
        Assert.Equal(1.0, PitchReversalCalculator.ShapedLoadFactorCommand(0.0, StepLaw), 12);
        Assert.Equal(5.0, PitchReversalCalculator.ShapedLoadFactorCommand(0.5, StepLaw), 12);
        Assert.Equal(1.24, PitchReversalCalculator.ShapedLoadFactorCommand(0.03, StepLaw), 12);
        Assert.Equal(0.0, PitchReversalCalculator.ShapedLoadFactorCommand(-0.25, StepLaw), 12);

        // Inside the knee the tanh ceiling pulls the command below the raw 8.95 g request.
        double nearCeiling = PitchReversalCalculator.ShapedLoadFactorCommand(0.99375, StepLaw);
        Assert.Equal(8.9 + (0.1 * Math.Tanh(0.5)), nearCeiling, 12);
        Assert.True(nearCeiling < 8.95);
    }

    [Fact]
    public void FullNegativeToPositiveReversalComputesBeforeTargetStepOvershootAndSettling()
    {
        ScenarioSpec scenario = Reversal(
            new StickSegment(0.0, 0.5, -1.0, 0.0, 0.0),
            new StickSegment(0.5, 2.0, 1.0, 0.0, 0.0));
        List<PitchReversalSample> samples = Trace(
            (0.0, -2.90, -1.0, -0.40),
            (0.1, -2.85, -1.0, -0.40),
            (0.2, -2.80, -1.0, -0.40),
            (0.3, -2.80, -1.0, -0.40),
            (0.4, -2.85, -1.0, -0.40),
            (0.5, -2.10, 1.0, -0.38),
            (0.6, -0.50, 1.0, -0.30),
            (0.7, 2.00, 1.0, -0.16),
            (0.8, 5.00, 1.0, -0.02),
            (0.9, 7.50, 1.0, 0.10),
            (1.0, 8.80, 1.0, 0.18),
            (1.1, 9.30, 1.0, 0.20),
            (1.2, 9.50, 1.0, 0.20),
            (1.3, 9.40, 1.0, 0.20),
            (1.4, 9.10, 1.0, 0.20),
            (1.5, 8.99, 1.0, 0.20),
            (1.6, 8.97, 1.0, 0.20),
            (1.7, 8.976, 1.0, 0.20),
            (1.8, 8.976, 1.0, 0.20),
            (1.9, 8.976, 1.0, 0.20),
            (2.0, 8.976, 1.0, 0.20));

        PitchReversalResult result = PitchReversalCalculator.Compute(samples, scenario, StepLaw, 0.5);

        // Two-segment push then recovery: onset is the recovery start; before is the last pre-onset command.
        Assert.Equal(0.5, result.OnsetS, 12);
        Assert.Equal(ExpectedNegative, result.BeforeCommandG, 12);
        Assert.Equal(ExpectedPositive, result.TargetCommandG, 12);
        Assert.Equal(ExpectedPositive - ExpectedNegative, result.StepG, 12);
        Assert.Equal(11.9523, result.StepG, 4);
        Assert.InRange(0.08 * result.StepG, 0.9561, 0.9563); // 8 % of the shaped step is about 0.9562 g

        // Post-onset peak is 9.5 g at t=1.2: overshoot is measured above the 8.976 g shaped target.
        Assert.Equal(9.5 - ExpectedPositive, result.OvershootG, 12);
        Assert.Equal(100.0 * (9.5 - ExpectedPositive) / (ExpectedPositive - ExpectedNegative), result.OvershootPct, 12);
        Assert.InRange(result.OvershootPct, 4.38, 4.39);

        // |9.5 - 8.976| = 0.524 g is outside the 0.5 g band at t=1.2; 9.4 g at t=1.3 is inside.
        Assert.Equal(1.2 - 0.5, result.SettlingTimeS, 12);
        Assert.Equal(0.7, result.SettlingTimeS, 12);

        // The pitch surface starts negative and ends positive after crossing zero once.
        Assert.Equal(1, result.ElevatorReversalCount);
    }

    [Fact]
    public void PositiveToNegativeReversalOvershootsBelowTheShapedTarget()
    {
        ScenarioSpec scenario = Reversal(
            new StickSegment(0.0, 0.5, 1.0, 0.0, 0.0),
            new StickSegment(0.5, 2.0, -1.0, 0.0, 0.0));
        List<PitchReversalSample> samples = Trace(
            (0.0, 9.20, 1.0, 0.40),
            (0.1, 9.15, 1.0, 0.40),
            (0.2, 9.10, 1.0, 0.40),
            (0.3, 9.05, 1.0, 0.40),
            (0.4, 9.00, 1.0, 0.40),
            (0.5, 8.40, -1.0, 0.38),
            (0.6, 6.00, -1.0, 0.30),
            (0.7, 3.00, -1.0, 0.16),
            (0.8, 0.50, -1.0, 0.02),
            (0.9, -1.50, -1.0, -0.10),
            (1.0, -2.60, -1.0, -0.18),
            (1.1, -3.20, -1.0, -0.20),
            (1.2, -3.60, -1.0, -0.20),
            (1.3, -3.40, -1.0, -0.20),
            (1.4, -3.10, -1.0, -0.20),
            (1.5, -2.99, -1.0, -0.20),
            (1.6, -2.97, -1.0, -0.20),
            (1.7, -2.976, -1.0, -0.20),
            (1.8, -2.976, -1.0, -0.20),
            (1.9, -2.976, -1.0, -0.20),
            (2.0, -2.976, -1.0, -0.20));

        PitchReversalResult result = PitchReversalCalculator.Compute(samples, scenario, StepLaw, 0.5);

        Assert.Equal(0.5, result.OnsetS, 12);
        Assert.Equal(ExpectedPositive, result.BeforeCommandG, 12);
        Assert.Equal(ExpectedNegative, result.TargetCommandG, 12);
        Assert.Equal(ExpectedPositive - ExpectedNegative, result.StepG, 12);

        // Post-onset minimum is -3.6 g, below the -2.976 g target; the pre-onset +9.2 g must not count.
        Assert.Equal(ExpectedNegative - (-3.60), result.OvershootG, 12);
        Assert.Equal(100.0 * (ExpectedNegative - (-3.60)) / (ExpectedPositive - ExpectedNegative), result.OvershootPct, 12);
        Assert.InRange(result.OvershootPct, 5.21, 5.23);

        // -3.6 g at t=1.2 is outside the +/-0.5 g band around -2.976 g; -3.4 g at t=1.3 is inside.
        Assert.Equal(1.2 - 0.5, result.SettlingTimeS, 12);
        Assert.Equal(1, result.ElevatorReversalCount);
    }

    [Fact]
    public void PeakShortOfTargetAndZeroStepProduceZeroOvershoot()
    {
        // Positive step that never reaches the 8.976 g target: the peak is 8.8 g, so no overshoot.
        ScenarioSpec pushRecovery = Reversal(
            new StickSegment(0.0, 0.5, -1.0, 0.0, 0.0),
            new StickSegment(0.5, 2.0, 1.0, 0.0, 0.0));
        List<PitchReversalSample> shortfall = Trace(
            (0.0, -2.50, -1.0, -0.30),
            (0.1, -2.40, -1.0, -0.30),
            (0.2, -2.30, -1.0, -0.30),
            (0.3, -2.40, -1.0, -0.30),
            (0.4, -2.50, -1.0, -0.30),
            (0.5, -1.00, 1.0, -0.20),
            (0.6, 2.00, 1.0, -0.10),
            (0.7, 5.00, 1.0, 0.02),
            (0.8, 7.50, 1.0, 0.15),
            (0.9, 8.50, 1.0, 0.20),
            (1.0, 8.80, 1.0, 0.20));
        PitchReversalResult shortResult = PitchReversalCalculator.Compute(shortfall, pushRecovery, StepLaw, 0.5);
        Assert.Equal(ExpectedPositive, shortResult.TargetCommandG, 12);
        Assert.Equal(0.0, shortResult.OvershootG);
        Assert.Equal(0.0, shortResult.OvershootPct);

        // Negative step that bottoms out at -2.5 g, still above the -2.976 g target: no overshoot either.
        ScenarioSpec pullPush = Reversal(
            new StickSegment(0.0, 0.5, 1.0, 0.0, 0.0),
            new StickSegment(0.5, 2.0, -1.0, 0.0, 0.0));
        List<PitchReversalSample> shallow = Trace(
            (0.0, 9.00, 1.0, 0.30),
            (0.1, 9.00, 1.0, 0.30),
            (0.2, 9.00, 1.0, 0.30),
            (0.3, 9.00, 1.0, 0.30),
            (0.4, 9.00, 1.0, 0.30),
            (0.5, 8.00, -1.0, 0.25),
            (0.6, 4.00, -1.0, 0.10),
            (0.7, 0.00, -1.0, -0.05),
            (0.8, -1.50, -1.0, -0.15),
            (0.9, -2.40, -1.0, -0.20),
            (1.0, -2.50, -1.0, -0.20));
        PitchReversalResult shallowResult = PitchReversalCalculator.Compute(shallow, pullPush, StepLaw, 0.5);
        Assert.Equal(ExpectedNegative, shallowResult.TargetCommandG, 12);
        Assert.Equal(0.0, shallowResult.OvershootG);
        Assert.Equal(0.0, shallowResult.OvershootPct);

        // Round trip +0.4 -> -0.4 -> +0.4: onset is the first sign change, before == target, so there is no step.
        ScenarioSpec roundTrip = Reversal(
            new StickSegment(0.0, 0.5, 0.4, 0.0, 0.0),
            new StickSegment(0.5, 1.0, -0.4, 0.0, 0.0),
            new StickSegment(1.0, 2.0, 0.4, 0.0, 0.0));
        List<PitchReversalSample> flatCommand = Trace(
            (0.0, 4.20, 0.4, 0.40),
            (0.1, 4.20, 0.4, 0.40),
            (0.2, 4.20, 0.4, 0.40),
            (0.3, 4.20, 0.4, 0.40),
            (0.4, 4.20, 0.4, 0.40),
            (0.5, 4.00, -0.4, 0.30),
            (0.6, 3.80, -0.4, 0.10),
            (0.7, 4.00, -0.4, -0.10),
            (0.8, 4.10, -0.4, -0.25),
            (0.9, 4.20, -0.4, -0.30),
            (1.0, 4.20, 0.4, -0.10),
            (1.1, 4.20, 0.4, 0.20),
            (1.2, 4.20, 0.4, 0.40));
        PitchReversalResult flatResult = PitchReversalCalculator.Compute(flatCommand, roundTrip, StepLaw, 0.5);
        Assert.Equal(0.5, flatResult.OnsetS, 12);
        Assert.Equal(4.2, flatResult.BeforeCommandG, 12);
        Assert.Equal(4.2, flatResult.TargetCommandG, 12);
        Assert.Equal(0.0, flatResult.StepG, 12);
        Assert.Equal(0.0, flatResult.OvershootG, 12);
        Assert.Equal(0.0, flatResult.OvershootPct, 12);
        Assert.Equal(0.0, flatResult.SettlingTimeS, 12);

        // The round trip crosses zero twice on the pitch surface: + to - and back to +.
        Assert.Equal(2, flatResult.ElevatorReversalCount);
    }

    [Fact]
    public void ElevatorReversalCountIgnoresDeadbandChatterAndCountsCrossingsThroughZeroOnce()
    {
        // A full-slew recovery crosses zero through ticks inside the 0.01 deadband: exactly one reversal.
        Assert.Equal(1, PitchReversalCalculator.CountElevatorReversals(
        [
            Surface(-0.40), Surface(-0.30), Surface(-0.05), Surface(0.004), Surface(-0.003), Surface(0.02), Surface(0.10), Surface(0.25), Surface(0.30),
        ]));

        // Chatter that stays inside the deadband never registers a sign.
        Assert.Equal(0, PitchReversalCalculator.CountElevatorReversals(
        [
            Surface(0.30), Surface(0.28), Surface(0.006), Surface(-0.008), Surface(0.009), Surface(-0.004), Surface(0.30), Surface(0.25),
        ]));

        // Each retained sign change counts: + to -, then - back to +.
        Assert.Equal(2, PitchReversalCalculator.CountElevatorReversals(
        [
            Surface(0.30), Surface(0.10), Surface(-0.10), Surface(-0.30), Surface(-0.05), Surface(0.004), Surface(-0.004), Surface(0.05), Surface(0.30),
        ]));

        // Uninitialized samples are never compared and break the initialized run.
        Assert.Equal(1, PitchReversalCalculator.CountElevatorReversals(
        [
            Surface(-0.40, initialized: false), Surface(-0.30), Surface(-0.20), Surface(0.30),
        ]));
        Assert.Equal(1, PitchReversalCalculator.CountElevatorReversals(
        [
            Surface(0.30), Surface(-0.30), Surface(0.40, initialized: false), Surface(-0.40),
        ]));

        // A sign flip across a single uninitialized gap is not a consecutive initialized sign change.
        Assert.Equal(0, PitchReversalCalculator.CountElevatorReversals(
        [
            Surface(0.30), Surface(0.40, initialized: false), Surface(-0.40),
        ]));
    }

    [Fact]
    public void SettlingFromOnsetUsesTheLastSampleOutsideTheAbsoluteBand()
    {
        ScenarioSpec scenario = Reversal(
            new StickSegment(0.0, 0.5, -1.0, 0.0, 0.0),
            new StickSegment(0.5, 2.0, 1.0, 0.0, 0.0));

        // Pre-onset samples are far outside the band but do not count. Every post-onset sample stays
        // within 0.5 g of the 8.976 g target, so settling is zero.
        List<PitchReversalSample> neverOutside = Trace(
            (0.0, -2.90, -1.0, -0.30),
            (0.1, -2.80, -1.0, -0.30),
            (0.2, -2.90, -1.0, -0.30),
            (0.3, -2.80, -1.0, -0.30),
            (0.4, -2.90, -1.0, -0.30),
            (0.5, 8.60, 1.0, 0.00),
            (0.6, 9.30, 1.0, 0.10),
            (0.7, 8.976, 1.0, 0.20),
            (0.8, 8.976, 1.0, 0.20),
            (0.9, 8.976, 1.0, 0.20),
            (1.0, 8.976, 1.0, 0.20));
        Assert.Equal(0.0, PitchReversalCalculator.Compute(neverOutside, scenario, StepLaw, 0.5).SettlingTimeS, 12);

        // Inside, then outside at t=0.7, then inside again: the last outside sample sets settling.
        List<PitchReversalSample> lastOutside = Trace(
            (0.0, -2.90, -1.0, -0.30),
            (0.1, -2.80, -1.0, -0.30),
            (0.2, -2.90, -1.0, -0.30),
            (0.3, -2.80, -1.0, -0.30),
            (0.4, -2.90, -1.0, -0.30),
            (0.5, 8.80, 1.0, 0.00),
            (0.6, 9.00, 1.0, 0.10),
            (0.7, 9.60, 1.0, 0.20),
            (0.8, 9.10, 1.0, 0.20),
            (0.9, 8.976, 1.0, 0.20),
            (1.0, 8.976, 1.0, 0.20));
        PitchReversalResult late = PitchReversalCalculator.Compute(lastOutside, scenario, StepLaw, 0.5);
        Assert.Equal(0.7 - 0.5, late.SettlingTimeS, 12);
        Assert.Equal(0.2, late.SettlingTimeS, 12);

        // A trace that ends outside the band settles at duration - onset (3.0 - 0.5 = 2.5 s), which
        // deterministically exceeds a 2.0 s ceiling.
        ScenarioSpec longer = new(
            "unit_pitch_reversal_long",
            ScenarioProtocol.PitchReversal,
            3000.0,
            0.85,
            ScenarioTrim.Trimmed,
            1.0,
            0.4,
            3.0,
            2UL,
            [new StickSegment(0.0, 0.5, -1.0, 0.0, 0.0), new StickSegment(0.5, 3.0, 1.0, 0.0, 0.0)],
            null);
        List<PitchReversalSample> endsOutside = Trace(
            (0.0, -2.90, -1.0, -0.30),
            (0.1, -2.80, -1.0, -0.30),
            (0.2, -2.90, -1.0, -0.30),
            (0.3, -2.80, -1.0, -0.30),
            (0.4, -2.90, -1.0, -0.30),
            (0.5, 8.80, 1.0, 0.00),
            (0.6, 8.90, 1.0, 0.10),
            (0.7, 8.90, 1.0, 0.20),
            (1.0, 8.95, 1.0, 0.20),
            (2.0, 8.98, 1.0, 0.20),
            (3.0, 9.90, 1.0, 0.20));
        PitchReversalResult notSettled = PitchReversalCalculator.Compute(endsOutside, longer, StepLaw, 0.5);
        Assert.Equal(3.0 - 0.5, notSettled.SettlingTimeS, 12);
        Assert.Equal(2.5, notSettled.SettlingTimeS, 12);
        Assert.True(notSettled.SettlingTimeS > 2.0);
    }

    [Fact]
    public void ReversalSettleBandIsAbsoluteAndComesFromTheEvaluationSetting()
    {
        ScenarioSpec scenario = Reversal(
            new StickSegment(0.0, 0.5, -1.0, 0.0, 0.0),
            new StickSegment(0.5, 2.0, 1.0, 0.0, 0.0));
        // The 9.8 g peak at t=0.7 is 0.824 g above the 8.976 g target: outside a 0.5 g band, inside 1.0 g.
        List<PitchReversalSample> samples = Trace(
            (0.0, -2.90, -1.0, -0.30),
            (0.1, -2.80, -1.0, -0.30),
            (0.2, -2.90, -1.0, -0.30),
            (0.3, -2.80, -1.0, -0.30),
            (0.4, -2.90, -1.0, -0.30),
            (0.5, 8.80, 1.0, 0.00),
            (0.6, 9.20, 1.0, 0.10),
            (0.7, 9.80, 1.0, 0.20),
            (0.8, 9.10, 1.0, 0.20),
            (0.9, 8.976, 1.0, 0.20));
        Assert.Equal(0.7 - 0.5, PitchReversalCalculator.Compute(samples, scenario, StepLaw, 0.5).SettlingTimeS, 12);
        Assert.Equal(0.0, PitchReversalCalculator.Compute(samples, scenario, StepLaw, 1.0).SettlingTimeS, 12);
    }

    [Fact]
    public void NonReversalProtocolsMissingLawAndUnchangedPitchScriptsStayNeutral()
    {
        StickSegment[] reversalStick =
        [
            new StickSegment(0.0, 0.5, -1.0, 0.0, 0.0),
            new StickSegment(0.5, 2.0, 1.0, 0.0, 0.0),
        ];
        List<PitchReversalSample> samples = Trace(
            (0.0, -1.0, -1.0, -0.4),
            (0.1, -1.0, -1.0, -0.4),
            (0.2, -1.0, -1.0, -0.4),
            (0.3, -1.0, -1.0, -0.4),
            (0.4, -1.0, -1.0, -0.4),
            (0.5, 0.0, 1.0, -0.2),
            (0.6, 0.5, 1.0, 0.0),
            (0.7, 2.0, 1.0, 0.2),
            (0.8, 4.0, 1.0, 0.4),
            (0.9, 6.0, 1.0, 0.4),
            (1.0, 8.0, 1.0, 0.4));

        foreach (ScenarioProtocol protocol in new[]
                 {
                     ScenarioProtocol.PitchPull,
                     ScenarioProtocol.RollPulse,
                     ScenarioProtocol.YawDoublet,
                     ScenarioProtocol.OppositeStickReversal,
                     ScenarioProtocol.LoadedRollingPull,
                 })
        {
            ScenarioSpec other = Reversal(reversalStick) with { Protocol = protocol };
            AssertNeutral(PitchReversalCalculator.Compute(samples, other, StepLaw, 0.5));
        }

        // No FBW load-factor law (non-FBW or no control system): every reversal metric is neutral.
        ScenarioSpec reversal = Reversal(reversalStick);
        AssertNeutral(PitchReversalCalculator.Compute(samples, reversal, null, 0.5));

        // A pitch_reversal script whose nonzero pitch never changes sign has no reversal onset.
        ScenarioSpec sameSign = Reversal(
            new StickSegment(0.0, 0.5, -0.6, 0.0, 0.0),
            new StickSegment(0.5, 2.0, -0.2, 0.0, 0.0));
        AssertNeutral(PitchReversalCalculator.Compute(samples, sameSign, StepLaw, 0.5));
    }

    [Fact]
    public void ReversalOnsetIsTheFirstNonzeroPitchSignChangeSegment()
    {
        // Two-segment push then recovery: onset is the recovery start.
        Assert.True(PitchReversalCalculator.TryFindReversalOnsetS(
            [new StickSegment(0.0, 0.8, -1.0, 0.0, 0.0), new StickSegment(0.8, 4.0, 1.0, 0.0, 0.0)], out double twoSegment));
        Assert.Equal(0.8, twoSegment, 12);

        // Three-segment push, opposite push, reduced hold: onset is the sign-change segment (0.7), not the final hold.
        Assert.True(PitchReversalCalculator.TryFindReversalOnsetS(
            [new StickSegment(0.0, 0.7, 0.45, 0.0, 0.0), new StickSegment(0.7, 1.8, -0.35, 0.0, 0.0), new StickSegment(1.8, 4.5, -0.15, 0.0, 0.0)], out double threeSegment));
        Assert.Equal(0.7, threeSegment, 12);

        // Zero-pitch (for example roll-only) segments are skipped when comparing pitch signs.
        Assert.True(PitchReversalCalculator.TryFindReversalOnsetS(
            [new StickSegment(0.0, 0.4, -0.5, 0.0, 0.0), new StickSegment(0.4, 0.6, 0.0, 0.2, 0.0), new StickSegment(0.6, 2.0, 0.8, 0.0, 0.0)], out double withZero));
        Assert.Equal(0.6, withZero, 12);

        // The first sign change wins: + to - at 0.5, then - back to + at 1.0.
        Assert.True(PitchReversalCalculator.TryFindReversalOnsetS(
            [new StickSegment(0.0, 0.5, 0.4, 0.0, 0.0), new StickSegment(0.5, 1.0, -0.4, 0.0, 0.0), new StickSegment(1.0, 2.0, 0.2, 0.0, 0.0)], out double firstChange));
        Assert.Equal(0.5, firstChange, 12);

        // No sign change: a single nonzero-pitch segment or same-sign segments only.
        Assert.False(PitchReversalCalculator.TryFindReversalOnsetS([new StickSegment(0.0, 4.5, 0.45, 0.0, 0.0)], out double single));
        Assert.Equal(0.0, single);
        Assert.False(PitchReversalCalculator.TryFindReversalOnsetS(
            [new StickSegment(0.0, 0.7, 0.45, 0.0, 0.0), new StickSegment(0.7, 1.8, 0.20, 0.0, 0.0)], out double sameSign));
        Assert.Equal(0.0, sameSign);
    }

    [Theory]
    [InlineData("pitch_elevator_reversal_count", "count")]
    [InlineData("load_factor_step_overshoot_pct", "%")]
    [InlineData("load_factor_step_overshoot_g", "g")]
    [InlineData("load_factor_settling_time_from_reversal_s", "s")]
    [InlineData("pitch_reversal_onset_s", "s")]
    public void CatalogDeclaresReversalControlMetricsWithUnits(string name, string unit)
    {
        Assert.True(MetricCatalog.IsKnown(name));
        Assert.Contains(name, MetricCatalog.All);
        Assert.Equal(unit, MetricCatalog.UnitOf(name));
    }

    [Fact]
    public void MetricCatalogCountsEveryChannelAndControlMetricOnceWithADeclaredUnit()
    {
        // 6 channels x 16 suffixes = 96 channel metrics; 12 original + 5 reversal control metrics = 17.
        Assert.Equal((6 * 16) + 17, MetricCatalog.All.Count);
        Assert.Equal(MetricCatalog.All.Count, MetricCatalog.All.Distinct(StringComparer.Ordinal).Count());
        Assert.Equal(MetricCatalog.All.OrderBy(name => name, StringComparer.Ordinal).ToArray(), MetricCatalog.All.ToArray());
        foreach (string metric in ReversalMetrics)
        {
            Assert.Contains(metric, MetricCatalog.All);
        }

        foreach (string metric in MetricCatalog.All)
        {
            Assert.False(string.IsNullOrEmpty(MetricCatalog.UnitOf(metric)), metric + " has no declared unit");
        }
    }

    [Fact]
    public void EvaluationParserDefaultsReversalSettleBandToHalfAG()
    {
        TuningSpec spec = TuningSpecParser.Load(TestSupport.F16Spec, TestSupport.Root);
        Assert.Equal(0.5, spec.Evaluation.ReversalSettleBandG);
        Assert.Equal(EvaluationSpec.DefaultReversalSettleBandG, spec.Evaluation.ReversalSettleBandG);

        // Positional construction with the original three arguments still compiles and defaults the band.
        EvaluationSpec legacy = new(1.0 / 120.0, 1.0, 0.05);
        Assert.Equal(0.5, legacy.ReversalSettleBandG);
        Assert.Equal(0.5, (legacy with { ReversalSettleBandG = 0.5 }).ReversalSettleBandG);
        Assert.Equal(0.25, (legacy with { ReversalSettleBandG = 0.25 }).ReversalSettleBandG);
    }

    [Theory]
    [InlineData("0.25")]
    [InlineData("0.5")]
    [InlineData("1.0")]
    [InlineData("5.0")]
    public void EvaluationParserAcceptsOptionalReversalSettleBand(string value)
    {
        string mutated = WithEvaluationKey(TestSupport.ReadSpec(TestSupport.F16Spec), $"  reversal_settle_band_g: {value}\n");
        string temp = TestSupport.WriteTempFile(mutated);
        try
        {
            TuningSpec spec = TuningSpecParser.Load(temp, TestSupport.Root);
            Assert.Equal(double.Parse(value, CultureInfo.InvariantCulture), spec.Evaluation.ReversalSettleBandG, 12);
        }
        finally
        {
            File.Delete(temp);
        }
    }

    [Theory]
    [InlineData("0")]
    [InlineData("-0.25")]
    [InlineData("5.0001")]
    [InlineData(".nan")]
    [InlineData(".inf")]
    [InlineData("not-a-number")]
    public void EvaluationParserRejectsInvalidReversalSettleBand(string value)
    {
        string mutated = WithEvaluationKey(TestSupport.ReadSpec(TestSupport.F16Spec), $"  reversal_settle_band_g: {value}\n");
        string temp = TestSupport.WriteTempFile(mutated);
        try
        {
            TuningSpecException error = Assert.Throws<TuningSpecException>(() => TuningSpecParser.Load(temp, TestSupport.Root));
            Assert.Contains("evaluation", error.Message, StringComparison.Ordinal);
            Assert.Contains("reversal_settle_band_g", error.Message, StringComparison.Ordinal);
        }
        finally
        {
            File.Delete(temp);
        }
    }

    [Theory]
    [InlineData(3)]
    [InlineData(4)]
    [InlineData(6)]
    [InlineData(8)]
    public void ControllerParserAcceptsThreeToEightParameters(int count)
    {
        string spec = ResizeControllerParameters(TestSupport.ReadSpec(TestSupport.F16Spec), count);
        string temp = TestSupport.WriteTempFile(spec);
        try
        {
            TuningSpec parsed = TuningSpecParser.Load(temp, TestSupport.Root);
            Assert.Equal(count, parsed.Controller.Parameters.Count);
            Assert.Equal(count, parsed.Controller.Parameters.Select(p => p.Id).Distinct(StringComparer.Ordinal).Count());
            Assert.Equal(count, parsed.Controller.Parameters.Select(p => p.Target).Distinct(StringComparer.Ordinal).Count());
        }
        finally
        {
            File.Delete(temp);
        }
    }

    [Theory]
    [InlineData(2)]
    [InlineData(9)]
    public void ControllerParserRejectsParameterCountsOutsideThreeToEight(int count)
    {
        string spec = ResizeControllerParameters(TestSupport.ReadSpec(TestSupport.F16Spec), count);
        string temp = TestSupport.WriteTempFile(spec);
        try
        {
            TuningSpecException error = Assert.Throws<TuningSpecException>(() => TuningSpecParser.Load(temp, TestSupport.Root));
            Assert.Contains("controller.parameters", error.Message, StringComparison.Ordinal);
            Assert.Contains("3 to 8", error.Message, StringComparison.Ordinal);
            Assert.Contains(count.ToString(CultureInfo.InvariantCulture), error.Message, StringComparison.Ordinal);
        }
        finally
        {
            File.Delete(temp);
        }
    }

    [Fact]
    public void GateValidityRequiresEveryReversalMetricOnEveryScenario()
    {
        TuningRunResult run = TestSupport.F16Run.Value;
        TuningSpec spec = run.Session.Spec;
        ScenarioSpec reversal = spec.Scenarios.Train.Single(scenario => scenario.Protocol == ScenarioProtocol.PitchReversal);
        ScenarioEvaluation reversalEvaluation = run.BaselineEvaluation.Find("train", reversal.Id)!;
        Assert.True(reversalEvaluation.Passed);
        Assert.Empty(GateEngine.EvaluateScenario(reversal, "train", "train", "nominal", reversalEvaluation.Metrics, null, run.BaselineReference, spec.Gates));

        foreach (string metric in ReversalMetrics)
        {
            Assert.True(reversalEvaluation.Metrics.ContainsKey(metric), "missing " + metric);

            var missing = new Dictionary<string, double>(reversalEvaluation.Metrics, StringComparer.Ordinal);
            missing.Remove(metric);
            IReadOnlyList<GateFailure> missingFailures = GateEngine.EvaluateScenario(reversal, "train", "train", "nominal", missing, null, run.BaselineReference, spec.Gates);
            Assert.Contains(missingFailures, failure => failure.RuleId == "validity.finite_metrics" && failure.Message.Contains(metric, StringComparison.Ordinal));

            var nonFinite = new Dictionary<string, double>(reversalEvaluation.Metrics, StringComparer.Ordinal) { [metric] = double.NaN };
            IReadOnlyList<GateFailure> nonFiniteFailures = GateEngine.EvaluateScenario(reversal, "train", "train", "nominal", nonFinite, null, run.BaselineReference, spec.Gates);
            Assert.Contains(nonFiniteFailures, failure => failure.RuleId == "validity.finite_metrics" && failure.Message.Contains(metric, StringComparison.Ordinal));
        }

        // Non-reversal scenarios publish neutral zeros and still require the metrics for validity.
        ScenarioSpec pull = spec.Scenarios.Train.First(scenario => scenario.Protocol == ScenarioProtocol.PitchPull && scenario.Trim == ScenarioTrim.Trimmed);
        ScenarioEvaluation pullEvaluation = run.BaselineEvaluation.Find("train", pull.Id)!;
        foreach (string metric in ReversalMetrics)
        {
            Assert.Equal(0.0, pullEvaluation.Metrics[metric]);
        }

        var pullMissing = new Dictionary<string, double>(pullEvaluation.Metrics, StringComparer.Ordinal);
        pullMissing.Remove("pitch_elevator_reversal_count");
        Assert.Contains(
            GateEngine.EvaluateScenario(pull, "train", "train", "nominal", pullMissing, null, run.BaselineReference, spec.Gates),
            failure => failure.RuleId == "validity.finite_metrics" && failure.Message.Contains("pitch_elevator_reversal_count", StringComparison.Ordinal));
    }

    [Fact]
    public void SummaryAndReportExposeReversalSettleBandAndReversalKeyMetrics()
    {
        TuningRunResult run = TestSupport.F16Run.Value;
        IReadOnlyDictionary<string, string> files = ReportWriter.Render(run);
        using JsonDocument document = JsonDocument.Parse(files[ReportWriter.SummaryFile]);
        JsonElement evaluation = document.RootElement.GetProperty("evaluation");
        Assert.Equal(run.Session.Spec.Evaluation.ReversalSettleBandG, evaluation.GetProperty("reversal_settle_band_g").GetDouble(), 12);
        Assert.Equal(0.5, evaluation.GetProperty("reversal_settle_band_g").GetDouble(), 12);

        string report = files[ReportWriter.ReportFile];
        Assert.Contains("reversal_settle_band_g=0.5", report, StringComparison.Ordinal);
        Assert.Contains("Pitch-reversal evaluation:", report, StringComparison.Ordinal);
        foreach (string metric in ReversalMetrics)
        {
            Assert.Contains(metric + "=", report, StringComparison.Ordinal);
        }

        // Every scenario result in summary.json carries all new metrics; pitch_reversal rows are non-trivial.
        JsonElement[] rows = document.RootElement.GetProperty("scenario_results").EnumerateArray().ToArray();
        Assert.NotEmpty(rows);
        foreach (JsonElement row in rows)
        {
            JsonElement metrics = row.GetProperty("metrics");
            foreach (string metric in ReversalMetrics)
            {
                Assert.True(metrics.TryGetProperty(metric, out JsonElement value), $"{row.GetProperty("scenario").GetString()}: {metric}");
                Assert.Equal(JsonValueKind.Number, value.ValueKind);
                Assert.True(double.IsFinite(value.GetDouble()));
            }

            if (row.GetProperty("protocol").GetString() == "pitch_reversal" && row.GetProperty("condition").GetString() == "train")
            {
                Assert.Equal(0.7, metrics.GetProperty("pitch_reversal_onset_s").GetDouble(), 12);
                Assert.True(metrics.GetProperty("pitch_elevator_reversal_count").GetDouble() >= 1.0);
            }
        }

        JsonElement pitchPull = rows.First(row =>
            row.GetProperty("candidate").GetString() == "baseline" &&
            row.GetProperty("condition").GetString() == "train" &&
            row.GetProperty("protocol").GetString() == "pitch_pull");
        foreach (string metric in ReversalMetrics)
        {
            Assert.Equal(0.0, pitchPull.GetProperty("metrics").GetProperty(metric).GetDouble());
        }
    }

    [Fact]
    public void BaselinePitchReversalTracesProduceOrderedMetricsAndOtherScenariosStayNeutral()
    {
        TuningSession session = TestSupport.F16Session.Value;
        TuningSpec spec = session.Spec;
        foreach ((string split, IReadOnlyList<ScenarioSpec> scenarios) in new[]
                 {
                     ("train", spec.Scenarios.Train),
                     ("holdout", spec.Scenarios.Holdout),
                 })
        {
            foreach (ScenarioSpec scenario in scenarios)
            {
                ScenarioEvaluation evaluation = session.BaselineEvaluation.Find(split, scenario.Id)!;
                Assert.True(evaluation.Passed, scenario.Id + ": " + string.Join("; ", evaluation.Failures.Select(f => f.Message)));
                if (scenario.Protocol == ScenarioProtocol.PitchReversal)
                {
                    Assert.True(PitchReversalCalculator.TryFindReversalOnsetS(scenario.Stick, out double expectedOnset), scenario.Id);
                    Assert.Equal(expectedOnset, evaluation.Metrics["pitch_reversal_onset_s"], 12);
                    Assert.InRange(evaluation.Metrics["pitch_elevator_reversal_count"], 1.0, 2.0);
                    Assert.True(evaluation.Metrics["load_factor_step_overshoot_g"] >= 0.0, scenario.Id);
                    Assert.True(evaluation.Metrics["load_factor_step_overshoot_pct"] >= 0.0, scenario.Id);
                    Assert.True(evaluation.Metrics["load_factor_settling_time_from_reversal_s"] >= 0.0, scenario.Id);
                    Assert.True(evaluation.Metrics["pitch_reversal_onset_s"] < scenario.DurationS, scenario.Id);
                }
                else
                {
                    foreach (string metric in ReversalMetrics)
                    {
                        Assert.Equal(0.0, evaluation.Metrics[metric]);
                    }
                }
            }
        }
    }

    [Fact]
    public void EvaluationReversalSettleBandFlowsIntoTheReportedReversalMetric()
    {
        string mutated = WithEvaluationKey(TestSupport.ReadSpec(TestSupport.F16Spec), "  reversal_settle_band_g: 3.0\n");
        string temp = TestSupport.WriteTempFile(mutated);
        try
        {
            TuningSession widened = TuningSession.Load(temp, TestSupport.Root);
            Assert.Equal(3.0, widened.Spec.Evaluation.ReversalSettleBandG);
            ScenarioSpec scenario = widened.Spec.Scenarios.Train.Single(s => s.Protocol == ScenarioProtocol.PitchReversal);
            ScenarioEvaluation baseline = TestSupport.F16Session.Value.BaselineEvaluation.Find("train", scenario.Id)!;
            ScenarioEvaluation wide = widened.BaselineEvaluation.Find("train", scenario.Id)!;
            Assert.True(wide.Passed);

            // Same deterministic flight: the band changes only the reversal settling metric.
            Assert.Equal(baseline.Metrics["pitch_reversal_onset_s"], wide.Metrics["pitch_reversal_onset_s"], 12);
            Assert.Equal(baseline.Metrics["load_factor_step_overshoot_g"], wide.Metrics["load_factor_step_overshoot_g"], 12);
            Assert.Equal(baseline.Metrics["load_factor_step_overshoot_pct"], wide.Metrics["load_factor_step_overshoot_pct"], 12);
            Assert.Equal(baseline.Metrics["pitch_elevator_reversal_count"], wide.Metrics["pitch_elevator_reversal_count"], 12);
            Assert.True(baseline.Metrics["load_factor_settling_time_from_reversal_s"] > 0.0);

            // Every post-onset sample is within 3 g of the shaped target, so nothing is outside the band.
            Assert.Equal(0.0, wide.Metrics["load_factor_settling_time_from_reversal_s"]);
        }
        finally
        {
            File.Delete(temp);
        }
    }

    [Fact]
    public void ReversalMetricsFeedHardGatesWithOvershootSettlingAndCountCeilings()
    {
        TuningRunResult run = TestSupport.F16Run.Value;
        TuningSpec spec = run.Session.Spec;
        ScenarioSpec reversal = spec.Scenarios.Train.Single(scenario => scenario.Protocol == ScenarioProtocol.PitchReversal);
        ScenarioEvaluation baseline = run.BaselineEvaluation.Find("train", reversal.Id)!;
        GateRuleSpec[] extraRules =
        [
            new("envelope_reversal_step_overshoot_g", GateCategory.Envelope, "load_factor_step_overshoot_g", [ScenarioProtocol.PitchReversal], null, 0.96, null, null),
            new("handling_reversal_settling", GateCategory.Handling, "load_factor_settling_time_from_reversal_s", [ScenarioProtocol.PitchReversal], null, 2.0, null, null),
            new("handling_elevator_reversal_count", GateCategory.Handling, "pitch_elevator_reversal_count", [ScenarioProtocol.PitchReversal], null, 2.0, null, null),
        ];
        GateSpec gates = spec.Gates with { Rules = spec.Gates.Rules.Concat(extraRules).ToArray() };

        // The frozen baseline meets the 0.96 g overshoot, 2.0 s settling and 2-count ceilings.
        Assert.Empty(GateEngine.EvaluateScenario(reversal, "train", "train", "nominal", baseline.Metrics, null, run.BaselineReference, gates));

        var overOvershoot = new Dictionary<string, double>(baseline.Metrics, StringComparer.Ordinal) { ["load_factor_step_overshoot_g"] = 0.9601 };
        GateFailure overshootFailure = Assert.Single(GateEngine.EvaluateScenario(reversal, "train", "train", "nominal", overOvershoot, null, run.BaselineReference, gates));
        Assert.Equal("envelope_reversal_step_overshoot_g", overshootFailure.RuleId);
        Assert.Equal(GateCategory.Envelope, overshootFailure.Category);

        var notSettled = new Dictionary<string, double>(baseline.Metrics, StringComparer.Ordinal) { ["load_factor_settling_time_from_reversal_s"] = 2.0001 };
        GateFailure settlingFailure = Assert.Single(GateEngine.EvaluateScenario(reversal, "train", "train", "nominal", notSettled, null, run.BaselineReference, gates));
        Assert.Equal("handling_reversal_settling", settlingFailure.RuleId);
        Assert.Equal(GateCategory.Handling, settlingFailure.Category);

        var tooManyReversals = new Dictionary<string, double>(baseline.Metrics, StringComparer.Ordinal) { ["pitch_elevator_reversal_count"] = 3.0 };
        GateFailure countFailure = Assert.Single(GateEngine.EvaluateScenario(reversal, "train", "train", "nominal", tooManyReversals, null, run.BaselineReference, gates));
        Assert.Equal("handling_elevator_reversal_count", countFailure.RuleId);
        Assert.Equal(GateCategory.Handling, countFailure.Category);

        // Protocol-scoped reversal rules do not apply to a non-reversal scenario, even with forged values.
        ScenarioSpec pull = spec.Scenarios.Train.First(scenario => scenario.Protocol == ScenarioProtocol.PitchPull && scenario.Trim == ScenarioTrim.Trimmed);
        var pullMetrics = new Dictionary<string, double>(run.BaselineEvaluation.Find("train", pull.Id)!.Metrics, StringComparer.Ordinal)
        {
            ["load_factor_step_overshoot_g"] = 99.0,
            ["load_factor_settling_time_from_reversal_s"] = 99.0,
            ["pitch_elevator_reversal_count"] = 99.0,
        };
        Assert.Empty(GateEngine.EvaluateScenario(pull, "train", "train", "nominal", pullMetrics, null, run.BaselineReference, gates));
    }

    [Fact]
    public void ZeroStepDirectionZeroSettlingTimeIsZeroEvenWhenIntermediateTraceLeavesBand()
    {
        ScenarioSpec roundTrip = Reversal(
            new StickSegment(0.0, 0.5, 0.4, 0.0, 0.0),
            new StickSegment(0.5, 1.0, -0.4, 0.0, 0.0),
            new StickSegment(1.0, 2.0, 0.4, 0.0, 0.0));
        // Before and target are both 4.2 g (direction == 0), while intermediate load factor drops to 0.0 g
        // (far outside 4.2 +/- 0.5 g). Because there is no net step, settling time and overshoot must stay 0.
        List<PitchReversalSample> dipped = Trace(
            (0.0, 4.20, 0.4, 0.40),
            (0.4, 4.20, 0.4, 0.40),
            (0.5, 3.00, -0.4, 0.20),
            (0.8, 0.00, -0.4, -0.30),
            (1.0, 1.50, 0.4, -0.10),
            (1.5, 4.20, 0.4, 0.40),
            (2.0, 4.20, 0.4, 0.40));
        PitchReversalResult result = PitchReversalCalculator.Compute(dipped, roundTrip, StepLaw, 0.5);
        Assert.Equal(0.5, result.OnsetS, 12);
        Assert.Equal(4.2, result.BeforeCommandG, 12);
        Assert.Equal(4.2, result.TargetCommandG, 12);
        Assert.Equal(0.0, result.StepG, 12);
        Assert.Equal(0.0, result.OvershootG, 12);
        Assert.Equal(0.0, result.OvershootPct, 12);
        Assert.Equal(0.0, result.SettlingTimeS, 12);
    }

    [Fact]
    public void ZeroPitchSegmentImmediatelyBeforeReversalPreservesPrecedingNonzeroPitchCommand()
    {
        ScenarioSpec withZeroSegment = Reversal(
            new StickSegment(0.0, 0.4, -0.5, 0.0, 0.0),
            new StickSegment(0.4, 0.6, 0.0, 0.2, 0.0),
            new StickSegment(0.6, 2.0, 0.8, 0.0, 0.0));
        List<PitchReversalSample> samples = Trace(
            (0.0, -1.0, -0.5, -0.30),
            (0.3, -1.0, -0.5, -0.30),
            (0.4, 0.0, 0.0, -0.10),
            (0.5, 0.5, 0.0, -0.05),
            (0.6, 1.0, 0.8, 0.00),
            (1.0, 7.8, 0.8, 0.20),
            (1.5, 7.4, 0.8, 0.20),
            (2.0, 7.4, 0.8, 0.20));

        double expectedBefore = PitchReversalCalculator.ShapedLoadFactorCommand(-0.5, StepLaw);
        double expectedTarget = PitchReversalCalculator.ShapedLoadFactorCommand(0.8, StepLaw);
        PitchReversalResult result = PitchReversalCalculator.Compute(samples, withZeroSegment, StepLaw, 0.5);

        Assert.Equal(0.6, result.OnsetS, 12);
        Assert.Equal(expectedBefore, result.BeforeCommandG, 12);
        Assert.Equal(expectedTarget, result.TargetCommandG, 12);
        Assert.Equal(expectedTarget - expectedBefore, result.StepG, 12);
        Assert.Equal(7.8 - expectedTarget, result.OvershootG, 12);
        Assert.Equal(1, result.ElevatorReversalCount);
    }

    [Fact]
    public void NonFinitePitchSurfaceBreaksRunWithoutCountingAsNegativeSignFlip()
    {
        Assert.Equal(0, PitchReversalCalculator.CountElevatorReversals(
        [
            Surface(0.30), Surface(double.NaN), Surface(0.30),
        ]));
        Assert.Equal(0, PitchReversalCalculator.CountElevatorReversals(
        [
            Surface(0.30), Surface(double.NaN), Surface(-0.30),
        ]));
        Assert.Equal(0, PitchReversalCalculator.CountElevatorReversals(
        [
            Surface(0.30), Surface(double.PositiveInfinity), Surface(-0.30),
        ]));
        Assert.Equal(0, PitchReversalCalculator.CountElevatorReversals(
        [
            Surface(0.30), Surface(double.NegativeInfinity), Surface(-0.30),
        ]));
        Assert.Equal(1, PitchReversalCalculator.CountElevatorReversals(
        [
            Surface(double.NaN), Surface(-0.30), Surface(0.30),
        ]));
    }

    private static string WithEvaluationKey(string spec, string line)
    {
        const string anchor = "  settle_band_fraction: 0.05\n";
        Assert.Contains(anchor, spec, StringComparison.Ordinal);
        return spec.Replace(anchor, anchor + line, StringComparison.Ordinal);
    }

    private static string ResizeControllerParameters(string spec, int count)
    {
        const string blockStart = "  parameters:\n";
        const string blockEnd = "\nscenarios:\n";
        int start = spec.IndexOf(blockStart, StringComparison.Ordinal);
        int end = spec.IndexOf(blockEnd, start, StringComparison.Ordinal);
        Assert.True(start > 0 && end > start);
        int bodyStart = start + blockStart.Length;
        string body = spec[bodyStart..end];

        var starts = new List<int>();
        for (int index = body.IndexOf("    - id: ", StringComparison.Ordinal); index >= 0; index = body.IndexOf("    - id: ", index + 1, StringComparison.Ordinal))
        {
            starts.Add(index);
        }

        Assert.True(starts.Count >= 3);
        var existing = new List<string>();
        for (int index = 0; index < starts.Count; index++)
        {
            int from = starts[index];
            int to = index + 1 < starts.Count ? starts[index + 1] : body.Length;
            existing.Add(body[from..to].TrimEnd('\n'));
        }

        var chosen = new List<string>();
        for (int index = 0; index < count; index++)
        {
            chosen.Add(index < existing.Count
                ? existing[index]
                : string.Join('\n', new[]
                {
                    $"    - id: extra_parameter_{index}",
                    $"      target: extra.target.{index}",
                    "      min: 0.0",
                    "      max: 1.0",
                    "      default: 0.5",
                    "      scale: linear",
                    "      regularization_weight: 0.0",
                }));
        }

        return spec[..bodyStart] + string.Join('\n', chosen) + "\n" + spec[(end + 1)..];
    }
}
