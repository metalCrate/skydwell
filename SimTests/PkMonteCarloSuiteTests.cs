using System;
using SimCli;
using SimCore;
using Xunit;

namespace SimTests;

public sealed class PkMonteCarloSuiteTests
{
    private const int ScenarioCount = 19;
    private const int DrfmScenarioCount = 4;
    private const int ChaffScenarioCount = 3;
    private const int DwellsPerTrial = PkModel.DwellCount;

    [Fact]
    public void PkMatrixShowsBeamingChaffRgpoVgpoAndBurnThroughEmergingFromKernels()
    {
        PkSuiteResult result = PkMonteCarlo.Run(new PkRunOptions { Trials = 160, WarmupTrials = 4 });
        Assert.Equal(ScenarioCount, result.Scenarios.Length);

        // Baselines: a clean look-down head-on target and a clean non-coherent radar track are killed.
        PkScenarioResult lookDownHeadOn = result.Get("mprf-lookdown-headon");
        Assert.True(lookDownHeadOn.Pk >= 0.90, $"clean MPRF look-down baseline Pk={lookDownHeadOn.Pk:F3}");
        Assert.True(lookDownHeadOn.TrackedTrials >= 155);
        // Measured deterministic baseline at Trials=160, WarmupTrials=4: MeanPosErrorM = 3.9 m.
        // Honest ceiling = 2.0x baseline = 7.8 m (tightened from 100.0 m).
        Assert.True(lookDownHeadOn.MeanPosErrorM < 7.8, $"clean MPRF look-down terminal position error {lookDownHeadOn.MeanPosErrorM:F1} m");

        // Beaming: MPRF look-down target with zero radial velocity falls in the MLC notch -> no detections at all.
        PkScenarioResult beaming = result.Get("mprf-lookdown-beaming");
        Assert.Equal(0, beaming.Kills);
        Assert.Equal(0, beaming.TrackedTrials);
        Assert.True(result.Get("mprf-lookdown-headon").Pk - beaming.Pk >= 0.90);

        // Chaff vs non-Doppler radar: corridor shares the only (range) cell -> masking; control without chaff is killed.
        PkScenarioResult nonCoherentBaseline = result.Get("noncoh-lookup-baseline");
        PkScenarioResult nonCoherentChaff = result.Get("chaff-noncoh-lookup");
        Assert.True(nonCoherentBaseline.Pk >= 0.85, $"non-coherent no-chaff control Pk={nonCoherentBaseline.Pk:F3}");
        Assert.Equal(0, nonCoherentChaff.Kills);
        Assert.Equal(0, nonCoherentChaff.TrackedTrials);
        Assert.True(nonCoherentBaseline.Pk - nonCoherentChaff.Pk >= 0.80);

        // MPRF look-up (no MLC notch above the horizon): beaming alone is detected; chaff must share the Doppler cell to mask.
        PkScenarioResult lookUpHeadOnNoChaff = result.Get("mprf-lookup-headon-nochaff");
        PkScenarioResult lookUpHeadOnChaff = result.Get("mprf-lookup-headon-chaff");
        PkScenarioResult lookUpBeamingNoChaff = result.Get("mprf-lookup-beaming-nochaff");
        PkScenarioResult lookUpBeamingChaff = result.Get("mprf-lookup-beaming-chaff");
        Assert.True(lookUpHeadOnNoChaff.Pk >= 0.95, $"MPRF look-up head-on control Pk={lookUpHeadOnNoChaff.Pk:F3}");
        Assert.True(lookUpHeadOnChaff.Pk >= 0.95, $"chaff must not mask a non-beaming MPRF target; Pk={lookUpHeadOnChaff.Pk:F3}");
        Assert.True(lookUpBeamingNoChaff.Pk >= 0.95, $"MPRF look-up beaming no-chaff control Pk={lookUpBeamingNoChaff.Pk:F3}");
        Assert.Equal(0, lookUpBeamingChaff.Kills);
        Assert.Equal(0, lookUpBeamingChaff.TrackedTrials);
        Assert.True(lookUpBeamingNoChaff.Pk - lookUpBeamingChaff.Pk >= 0.90);
        Assert.True(lookUpHeadOnChaff.Pk - lookUpBeamingChaff.Pk >= 0.90);

        // RGPO: legacy designated track follows the walked-off range; LeadingEdge bounds the error and keeps the solution.
        PkScenarioResult rgpoLegacy = result.Get("rgpo-legacy");
        PkScenarioResult rgpoLeadingEdge = result.Get("rgpo-leading-edge");
        Assert.Equal(0, rgpoLegacy.Kills);
        Assert.Equal(160, rgpoLegacy.TrackedTrials); // the legacy track is never lost; it is walked off
        Assert.True(rgpoLegacy.MeanPosErrorM > 100.0, $"legacy RGPO terminal position error {rgpoLegacy.MeanPosErrorM:F1} m");
        Assert.True(rgpoLeadingEdge.Pk >= 0.95, $"LeadingEdge RGPO Pk={rgpoLeadingEdge.Pk:F3}");
        // Measured deterministic baseline at Trials=160, WarmupTrials=4: MeanPosErrorM = 31.6 m.
        // Ceiling 50.0 m (about 1.58x baseline, under the 2.0x / 63.2 m budget; tightened from 60.0 m).
        Assert.True(rgpoLeadingEdge.MeanPosErrorM < 50.0, $"LeadingEdge RGPO terminal position error {rgpoLeadingEdge.MeanPosErrorM:F1} m");

        // VGPO: legacy designated track follows the walked-off Doppler; RangeDopplerConsistency keeps velocity accurate.
        PkScenarioResult vgpoLegacy = result.Get("vgpo-legacy");
        PkScenarioResult vgpoRdc = result.Get("vgpo-rdc");
        Assert.Equal(0, vgpoLegacy.Kills);
        Assert.Equal(160, vgpoLegacy.TrackedTrials);
        Assert.True(vgpoLegacy.MeanVelErrorMps > 200.0, $"legacy VGPO terminal velocity error {vgpoLegacy.MeanVelErrorMps:F1} m/s");
        Assert.True(vgpoRdc.Pk >= 0.85, $"RangeDopplerConsistency VGPO Pk={vgpoRdc.Pk:F3}");
        // Measured deterministic baseline at Trials=160, WarmupTrials=4: MeanVelErrorMps = 27.8 m/s.
        // Honest ceiling = 2.0x baseline = 55.6 m/s (tightened from 60.0 m/s).
        Assert.True(vgpoRdc.MeanVelErrorMps < 55.6, $"RangeDopplerConsistency terminal velocity error {vgpoRdc.MeanVelErrorMps:F1} m/s");

        // Burn-through: at 48 km the stand-off noise jammer denies the shot while the no-jammer control is killed;
        // as the target closes the skin echo overtakes the jamming and Pk rises monotonically through the transition.
        PkScenarioResult farNoJam = result.Get("burnthrough-nojam-48km");
        PkScenarioResult farJammed = result.Get("burnthrough-soj-48km");
        Assert.True(farNoJam.Pk >= 0.90, $"48 km no-jammer control Pk={farNoJam.Pk:F3}");
        Assert.True(farJammed.Pk <= 0.02, $"48 km jammed Pk={farJammed.Pk:F3}");
        Assert.True(farNoJam.Pk - farJammed.Pk >= 0.85);

        string[] sweep =
        [
            "burnthrough-soj-14km",
            "burnthrough-soj-20km",
            "burnthrough-soj-26km",
            "burnthrough-soj-32km",
            "burnthrough-soj-40km",
            "burnthrough-soj-48km",
        ];
        for (int i = 0; i + 1 < sweep.Length; i++)
        {
            PkScenarioResult closer = result.Get(sweep[i]);
            PkScenarioResult farther = result.Get(sweep[i + 1]);
            // Measured deterministic baseline at Trials=160 (14/20/26/32/40/48 km):
            // Pk = 1.000, 0.969, 0.369, 0.037, 0.000, 0.000 (kills 160, 155, 59, 6, 0, 0).
            // The non-decreasing law holds at every pair without the old -0.02 slack; the
            // equal 0.000 values at 40 and 48 km are a true denied-shot plateau (both 0/160).
            Assert.True(closer.Pk >= farther.Pk, $"Pk must rise as the target closes: Pk({closer.Id})={closer.Pk:F3} < Pk({farther.Id})={farther.Pk:F3}");
        }

        PkScenarioResult inside = result.Get("burnthrough-soj-14km");
        PkScenarioResult transition = result.Get("burnthrough-soj-26km");
        Assert.True(inside.Pk >= 0.95, $"14 km (inside burn-through) Pk={inside.Pk:F3}");
        Assert.True(transition.Pk > 0.10 && transition.Pk < 0.80, $"26 km (transition) Pk={transition.Pk:F3} should be strictly between the two regimes");
        Assert.True(inside.Pk - transition.Pk >= 0.15);

        // Every exit-gate contrast is computed from the measured Pk values and is positive.
        Assert.Equal(8, result.Contrasts.Length);
        for (int i = 0; i < result.Contrasts.Length; i++)
        {
            PkContrast contrast = result.Contrasts[i];
            Assert.True(contrast.Delta > 0.5, $"contrast '{contrast.Label}' delta={contrast.Delta:F3}");
        }
    }

    [Fact]
    public void PkSuiteMeasuresZeroAllocatedBytesPerSubstepWithLiveAllocatingControl()
    {
        const int trials = 40;
        const int warmup = 8;
        PkSuiteResult result = PkMonteCarlo.Run(new PkRunOptions { Trials = trials, WarmupTrials = warmup, ControlSubsteps = 2048 });

        // Every measured substep bucket and the whole measured trial pass must allocate zero managed bytes.
        Assert.Equal(0L, result.RadarDwellAllocBytes);
        Assert.Equal(0L, result.EwrEwAllocBytes);
        Assert.Equal(0L, result.ChaffAllocBytes);
        Assert.Equal(0L, result.MeasuredTotalAllocBytes);

        // Substep accounting covers only measured trials (warm-up is excluded by ResetCounters).
        Assert.Equal(trials * ScenarioCount * DwellsPerTrial, result.RadarDwellSubsteps);
        Assert.Equal(trials * DrfmScenarioCount * DwellsPerTrial, result.EwrEwSubsteps);
        Assert.Equal(trials * ChaffScenarioCount * DwellsPerTrial, result.ChaffSubsteps);
        Assert.Equal(result.RadarDwellSubsteps + result.EwrEwSubsteps + result.ChaffSubsteps, result.MeasuredSubsteps);

        // The deliberately allocating control registers nonzero bytes on the same counter, proving the measurement is live.
        Assert.Equal(2048L, result.ControlSubsteps);
        Assert.True(result.ControlAllocBytes >= 8L * result.ControlSubsteps, $"allocating control reported only {result.ControlAllocBytes} B");
        Assert.True(result.AllocationGatePassed);
        Assert.True(result.TimingGatePassed, $"elapsed {result.ElapsedMs:F1} ms exceeds budget {result.TimingBudgetMs:F1} ms");
        Assert.True(result.ElapsedMs > 0.0);
    }

    [Fact]
    public void PkSuiteIsDeterministicForAFixedSeedAndRespondsToTheSeed()
    {
        var options = new PkRunOptions { Trials = 32, WarmupTrials = 2, ControlSubsteps = 256 };
        PkSuiteResult first = PkMonteCarlo.Run(options);
        PkSuiteResult second = PkMonteCarlo.Run(options);

        Assert.Equal(first.OutcomeDigest, second.OutcomeDigest);
        Assert.Equal(first.Scenarios.Length, second.Scenarios.Length);
        for (int i = 0; i < first.Scenarios.Length; i++)
        {
            Assert.Equal(first.Scenarios[i].Id, second.Scenarios[i].Id);
            Assert.Equal(first.Scenarios[i].Seed, second.Scenarios[i].Seed);
            Assert.Equal(first.Scenarios[i].Kills, second.Scenarios[i].Kills);
            Assert.Equal(first.Scenarios[i].TrackedTrials, second.Scenarios[i].TrackedTrials);
            Assert.Equal(first.Scenarios[i].OutcomeDigest, second.Scenarios[i].OutcomeDigest);
            if (first.Scenarios[i].TrackedTrials > 0)
            {
                Assert.Equal(first.Scenarios[i].MeanPosErrorM, second.Scenarios[i].MeanPosErrorM);
                Assert.Equal(first.Scenarios[i].MeanVelErrorMps, second.Scenarios[i].MeanVelErrorMps);
            }
            else
            {
                Assert.True(double.IsNaN(first.Scenarios[i].MeanPosErrorM));
                Assert.True(double.IsNaN(first.Scenarios[i].MeanVelErrorMps));
                Assert.True(double.IsNaN(second.Scenarios[i].MeanPosErrorM));
            }

            Assert.Equal(first.Get(first.Scenarios[i].Id).Kills, second.Scenarios[i].Kills);
        }

        // A different base seed changes the per-trial streams and the measured outcomes.
        PkSuiteResult reseeded = PkMonteCarlo.Run(new PkRunOptions
        {
            Trials = options.Trials,
            WarmupTrials = options.WarmupTrials,
            ControlSubsteps = options.ControlSubsteps,
            SeedBase = PkModel.DefaultSeedBase ^ 0xA5A5A5A5UL,
        });
        Assert.NotEqual(first.OutcomeDigest, reseeded.OutcomeDigest);
        bool anyKillsDiffer = false;
        for (int i = 0; i < first.Scenarios.Length; i++)
        {
            Assert.NotEqual(first.Scenarios[i].Seed, reseeded.Scenarios[i].Seed);
            anyKillsDiffer |= first.Scenarios[i].Kills != reseeded.Scenarios[i].Kills;
        }

        Assert.True(anyKillsDiffer, "Re-seeding must produce different Monte Carlo outcomes; Pk cannot be hard-coded.");
    }

    [Fact]
    public void ChaffInCellRcsIsDerivedFromBallisticCorridorAndDopplerResolution()
    {
        PkScenario[] scenarios = PkScenarioMatrix.Build();
        var options = new PkRunOptions { Trials = 1, WarmupTrials = 0 };

        PkEngagement nonCoherent = CreateEngagement(scenarios, "chaff-noncoh-lookup");
        _ = nonCoherent.RunTrial(0x1234UL, in options);
        Assert.True(nonCoherent.MaxChaffInCellRcsM2 > 0.0, "A non-Doppler radar must see the chaff corridor inside its range cell.");

        PkEngagement mprfHeadOn = CreateEngagement(scenarios, "mprf-lookup-headon-chaff");
        _ = mprfHeadOn.RunTrial(0x1234UL, in options);
        Assert.Equal(0.0, mprfHeadOn.MaxChaffInCellRcsM2); // chaff decelerates out of the closing target's Doppler cell

        PkEngagement mprfBeaming = CreateEngagement(scenarios, "mprf-lookup-beaming-chaff");
        _ = mprfBeaming.RunTrial(0x1234UL, in options);
        Assert.True(mprfBeaming.MaxChaffInCellRcsM2 > 100.0, $"Beaming target and chaff share the Doppler cell; in-cell RCS {mprfBeaming.MaxChaffInCellRcsM2:F1} m^2");
    }

    [Fact]
    public void PkConfidenceIntervalsAreWilsonNonzeroAtBoundariesAndBracketPk()
    {
        var allWins = new PkScenarioResult { Trials = 200, Kills = 200 };
        Assert.Equal(1.0, allWins.Pk);
        Assert.Equal(1.0, allWins.PkCi95High);
        Assert.InRange(allWins.PkCi95Low, 0.98, 0.99);
        Assert.True(allWins.PkCi95HalfWidth > 0.009, $"200/200 Wilson half-width was {allWins.PkCi95HalfWidth:F6}");

        var allLosses = new PkScenarioResult { Trials = 200, Kills = 0 };
        Assert.Equal(0.0, allLosses.Pk);
        Assert.Equal(0.0, allLosses.PkCi95Low);
        Assert.InRange(allLosses.PkCi95High, 0.018, 0.020);
        Assert.True(allLosses.PkCi95HalfWidth > 0.009, $"0/200 Wilson half-width was {allLosses.PkCi95HalfWidth:F6}");

        var mixed = new PkScenarioResult { Trials = 200, Kills = 120 };
        Assert.True(mixed.PkCi95Low < mixed.Pk && mixed.Pk < mixed.PkCi95High);
        Assert.InRange(mixed.PkCi95HalfWidth, 0.06, 0.07);

        var noTrials = new PkScenarioResult { Trials = 0, Kills = 0 };
        Assert.Equal(0.0, noTrials.PkCi95Low);
        Assert.Equal(1.0, noTrials.PkCi95High);
    }

    [Fact]
    public void PkReportPrintsTableDeterministicSummaryAndGateEvidence()
    {
        PkSuiteResult result = PkMonteCarlo.Run(new PkRunOptions { Trials = 24, WarmupTrials = 2, ControlSubsteps = 256 });
        string text = PkReport.Format(result);

        Assert.Contains("Monte Carlo Pk suite", text, StringComparison.Ordinal);
        Assert.Contains("Pk table", text, StringComparison.Ordinal);
        Assert.Contains("outcome-digest=0x" + result.OutcomeDigest.ToString("x16", System.Globalization.CultureInfo.InvariantCulture), text, StringComparison.Ordinal);
        Assert.Contains("allocating-control", text, StringComparison.Ordinal);
        Assert.Contains("allocation-gate: PASS", text, StringComparison.Ordinal);
        Assert.Contains("timing-gate: PASS", text, StringComparison.Ordinal);
        Assert.Contains("exit-gate contrasts", text, StringComparison.Ordinal);
        Assert.Contains("model=update-period 100.0 ms with emitted STT dwell 5.0 ms", text, StringComparison.Ordinal);
        Assert.Contains("95% CI (Wilson)", text, StringComparison.Ordinal);
        for (int i = 0; i < result.Scenarios.Length; i++)
        {
            PkScenarioResult row = result.Scenarios[i];
            Assert.Contains(row.Id, text, StringComparison.Ordinal);
            Assert.Contains(FormattableString.Invariant($"{row.Kills,5}  {row.Pk,6:F3}"), text, StringComparison.Ordinal);
            Assert.Contains(FormattableString.Invariant($"[{row.PkCi95Low,5:F3}, {row.PkCi95High,5:F3}]"), text, StringComparison.Ordinal);
        }

        Assert.Contains("Pk(mprf-lookdown-headon)", text, StringComparison.Ordinal);
        Assert.Contains("Pk(mprf-lookdown-beaming)", text, StringComparison.Ordinal);
    }

    private static PkEngagement CreateEngagement(PkScenario[] scenarios, string id)
    {
        for (int i = 0; i < scenarios.Length; i++)
        {
            if (string.Equals(scenarios[i].Id, id, StringComparison.Ordinal))
            {
                return new PkEngagement(scenarios[i]);
            }
        }

        throw new InvalidOperationException($"Unknown scenario '{id}'.");
    }
}
