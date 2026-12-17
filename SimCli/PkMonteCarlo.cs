using System;
using System.Diagnostics;
using System.Runtime.CompilerServices;

namespace SimCli;

/// <summary>Options for <see cref="PkMonteCarlo.Run"/>. Defaults describe the gate run (200 trials per row).</summary>
public sealed class PkRunOptions
{
    /// <summary>Number of independent fixed-seed trials per scenario row.</summary>
    public int Trials { get; init; } = 200;

    /// <summary>Warm-up trials per scenario, excluded from the measured kill statistics and allocation counters.</summary>
    public int WarmupTrials { get; init; } = 8;

    /// <summary>Base seed; scenario and trial streams are derived deterministically from it.</summary>
    public ulong SeedBase { get; init; } = PkModel.DefaultSeedBase;

    /// <summary>Number of deliberately allocating control substeps used to prove the allocation counter works.</summary>
    public int ControlSubsteps { get; init; } = 4096;

    /// <summary>Terminal position-error tolerance for a kill (metres).</summary>
    public double LethalRadiusM { get; init; } = PkModel.DefaultLethalRadiusM;

    /// <summary>Terminal velocity-error tolerance for a kill (m/s).</summary>
    public double MaxVelocityErrorMps { get; init; } = PkModel.DefaultMaxVelocityErrorMps;

    /// <summary>Wall-clock budget for the whole suite (milliseconds).</summary>
    public double TimingBudgetMs { get; init; } = PkModel.DefaultTimingBudgetMs;
}

/// <summary>Aggregated result for one scenario row.</summary>
public sealed class PkScenarioResult
{
    public string Id { get; init; } = string.Empty;
    public string Case { get; init; } = string.Empty;
    public string Description { get; init; } = string.Empty;
    public ulong Seed { get; init; }
    public int Trials { get; init; }
    public int Kills { get; init; }
    public int TrackedTrials { get; init; }

    /// <summary>Probability of kill = kills / trials, measured from seeded kernel trials.</summary>
    public double Pk => Trials > 0 ? (double)Kills / Trials : 0.0;

    /// <summary>Lower bound of the 95% Wilson score interval for <see cref="Pk"/>.</summary>
    public double PkCi95Low => WilsonBound(lower: true);

    /// <summary>Upper bound of the 95% Wilson score interval for <see cref="Pk"/>.</summary>
    public double PkCi95High => WilsonBound(lower: false);

    /// <summary>Half-width of the 95% Wilson score interval for <see cref="Pk"/> (nonzero at Pk=0 and Pk=1).</summary>
    public double PkCi95HalfWidth => 0.5 * (PkCi95High - PkCi95Low);

    private double WilsonBound(bool lower)
    {
        if (Trials <= 0)
        {
            return lower ? 0.0 : 1.0;
        }

        // 95% Wilson score interval: unlike the Wald normal approximation it does
        // not collapse to zero width when Pk is exactly 0 or 1.
        const double z = 1.959963984540054;
        double z2 = z * z;
        double n = Trials;
        double p = Pk;
        double denominator = 1.0 + (z2 / n);
        double center = (p + (z2 / (2.0 * n))) / denominator;
        double margin = (z / denominator) *
            Math.Sqrt((p * (1.0 - p) / n) + (z2 / (4.0 * n * n)));
        return lower ? Math.Max(0.0, center - margin) : Math.Min(1.0, center + margin);
    }

    /// <summary>Mean terminal position error over tracked trials (NaN when no trial held a track).</summary>
    public double MeanPosErrorM { get; init; }

    /// <summary>Mean terminal velocity error over tracked trials (NaN when no trial held a track).</summary>
    public double MeanVelErrorMps { get; init; }

    public ulong OutcomeDigest { get; init; }
    public long RadarDwellSubsteps { get; init; }
    public long EwrEwSubsteps { get; init; }
    public long ChaffSubsteps { get; init; }
}

/// <summary>A computed Pk difference between two matrix rows (no expected value is stored in the harness).</summary>
public sealed class PkContrast
{
    public string Label { get; init; } = string.Empty;
    public string HighId { get; init; } = string.Empty;
    public string LowId { get; init; } = string.Empty;
    public double HighPk { get; init; }
    public double LowPk { get; init; }
    public double Delta => HighPk - LowPk;
}

/// <summary>Full result of a Monte Carlo Pk run: per-row Pk, contrasts, digest, timing and allocation evidence.</summary>
public sealed class PkSuiteResult
{
    public int Trials { get; init; }
    public int WarmupTrials { get; init; }
    public ulong SeedBase { get; init; }
    public double LethalRadiusM { get; init; }
    public double MaxVelocityErrorMps { get; init; }
    public PkScenarioResult[] Scenarios { get; init; } = [];
    public PkContrast[] Contrasts { get; init; } = [];
    public ulong OutcomeDigest { get; init; }

    public long RadarDwellSubsteps { get; init; }
    public long RadarDwellAllocBytes { get; init; }
    public long EwrEwSubsteps { get; init; }
    public long EwrEwAllocBytes { get; init; }
    public long ChaffSubsteps { get; init; }
    public long ChaffAllocBytes { get; init; }
    public long MeasuredTotalAllocBytes { get; init; }
    public long MeasuredSubsteps => RadarDwellSubsteps + EwrEwSubsteps + ChaffSubsteps;
    public long ControlSubsteps { get; init; }
    public long ControlAllocBytes { get; init; }

    /// <summary>Consumed value of the allocating control (prevents dead-code elimination of the control loop).</summary>
    public double ControlSink { get; init; }

    public double ElapsedMs { get; init; }
    public double TimingBudgetMs { get; init; }

    /// <summary>Zero bytes in every measured substep bucket and across the whole measured pass, with a nonzero allocating control.</summary>
    public bool AllocationGatePassed =>
        RadarDwellAllocBytes == 0 &&
        EwrEwAllocBytes == 0 &&
        ChaffAllocBytes == 0 &&
        MeasuredTotalAllocBytes == 0 &&
        ControlSubsteps > 0 &&
        ControlAllocBytes > 0;

    public bool TimingGatePassed => ElapsedMs < TimingBudgetMs;

    public PkScenarioResult Get(string id)
    {
        for (int i = 0; i < Scenarios.Length; i++)
        {
            if (string.Equals(Scenarios[i].Id, id, StringComparison.Ordinal))
            {
                return Scenarios[i];
            }
        }

        throw new ArgumentException($"Unknown Pk scenario id '{id}'.", nameof(id));
    }
}

/// <summary>
/// Deliberately allocating control used to prove the per-thread allocation counter is live during measurement.
/// Never called from the measured simulation loop.
/// </summary>
public static class PkAllocationControl
{
    public static double Run(int substeps)
    {
        double sink = 0.0;
        for (int i = 0; i < substeps; i++)
        {
            sink += AllocateOne(i);
        }

        return sink;
    }

    [MethodImpl(MethodImplOptions.NoInlining)]
    private static double AllocateOne(int i)
    {
        double[] scratch = new double[8];
        scratch[0] = i * 0.5;
        scratch[7] = scratch[0] + 1.0;
        return scratch[7];
    }
}

/// <summary>Deterministic fixed-seed Monte Carlo Pk harness over the real RF/EW kernels.</summary>
public static class PkMonteCarlo
{
    private const ulong FnvOffsetBasis = 14695981039346656037UL;
    private const ulong FnvPrime = 1099511628211UL;

    public static PkSuiteResult Run(PkRunOptions? options = null)
    {
        options ??= new PkRunOptions();
        if (options.Trials <= 0)
        {
            throw new ArgumentOutOfRangeException(nameof(options), "Trials must be positive.");
        }

        if (options.WarmupTrials < 0)
        {
            throw new ArgumentOutOfRangeException(nameof(options), "WarmupTrials must be non-negative.");
        }

        if (options.ControlSubsteps <= 0)
        {
            throw new ArgumentOutOfRangeException(nameof(options), "ControlSubsteps must be positive.");
        }

        if (!double.IsFinite(options.LethalRadiusM) || options.LethalRadiusM <= 0.0)
        {
            throw new ArgumentOutOfRangeException(nameof(options), "LethalRadiusM must be finite and positive.");
        }

        if (!double.IsFinite(options.MaxVelocityErrorMps) || options.MaxVelocityErrorMps <= 0.0)
        {
            throw new ArgumentOutOfRangeException(nameof(options), "MaxVelocityErrorMps must be finite and positive.");
        }

        PkScenario[] scenarios = PkScenarioMatrix.Build(options.SeedBase);
        var results = new PkScenarioResult[scenarios.Length];
        ulong suiteDigest = FnvOffsetBasis;
        long radarSubsteps = 0;
        long radarBytes = 0;
        long ewrSubsteps = 0;
        long ewrBytes = 0;
        long chaffSubsteps = 0;
        long chaffBytes = 0;
        long measuredTotalBytes = 0;

        var stopwatch = Stopwatch.StartNew();
        for (int s = 0; s < scenarios.Length; s++)
        {
            PkScenario scenario = scenarios[s];
            var engagement = new PkEngagement(scenario);

            // Warm up every kernel branch before the measured allocation window.
            for (int w = 0; w < options.WarmupTrials; w++)
            {
                _ = engagement.RunTrial(PkModel.TrialSeed(scenario.Seed, PkModel.WarmupTrialIndexBase + (ulong)w), in options);
            }

            engagement.ResetCounters();
            int kills = 0;
            int trackedTrials = 0;
            double sumPosErrorM = 0.0;
            double sumVelErrorMps = 0.0;
            ulong scenarioDigest = FnvOffsetBasis;

            // The whole measured trial pass must be allocation-free, including harness bookkeeping.
            long measuredBefore = GC.GetAllocatedBytesForCurrentThread();
            for (int trial = 0; trial < options.Trials; trial++)
            {
                PkTrialOutcome outcome = engagement.RunTrial(PkModel.TrialSeed(scenario.Seed, (ulong)trial), in options);
                if (outcome.Kill)
                {
                    kills++;
                }

                if (outcome.Tracked)
                {
                    trackedTrials++;
                    sumPosErrorM += outcome.PosErrorM;
                    sumVelErrorMps += outcome.VelErrorMps;
                }

                scenarioDigest = Fold(scenarioDigest, outcome.Kill ? 1UL : 0UL);
                scenarioDigest = Fold(scenarioDigest, outcome.Tracked ? 1UL : 0UL);
                scenarioDigest = Fold(scenarioDigest, outcome.Tracked ? (ulong)BitConverter.DoubleToInt64Bits(outcome.PosErrorM) : 0UL);
                scenarioDigest = Fold(scenarioDigest, outcome.Tracked ? (ulong)BitConverter.DoubleToInt64Bits(outcome.VelErrorMps) : 0UL);
            }

            long measuredAfter = GC.GetAllocatedBytesForCurrentThread();
            measuredTotalBytes += measuredAfter - measuredBefore;

            radarSubsteps += engagement.RadarDwellSubsteps;
            radarBytes += engagement.RadarDwellAllocBytes;
            ewrSubsteps += engagement.EwrEwSubsteps;
            ewrBytes += engagement.EwrEwAllocBytes;
            chaffSubsteps += engagement.ChaffSubsteps;
            chaffBytes += engagement.ChaffAllocBytes;
            suiteDigest = Fold(suiteDigest, scenario.Seed);
            suiteDigest = Fold(suiteDigest, scenarioDigest);

            results[s] = new PkScenarioResult
            {
                Id = scenario.Id,
                Case = scenario.Case,
                Description = scenario.Description,
                Seed = scenario.Seed,
                Trials = options.Trials,
                Kills = kills,
                TrackedTrials = trackedTrials,
                MeanPosErrorM = trackedTrials > 0 ? sumPosErrorM / trackedTrials : double.NaN,
                MeanVelErrorMps = trackedTrials > 0 ? sumVelErrorMps / trackedTrials : double.NaN,
                OutcomeDigest = scenarioDigest,
                RadarDwellSubsteps = engagement.RadarDwellSubsteps,
                EwrEwSubsteps = engagement.EwrEwSubsteps,
                ChaffSubsteps = engagement.ChaffSubsteps,
            };
        }

        // Allocating control: proves GC.GetAllocatedBytesForCurrentThread is live in this run.
        long controlBefore = GC.GetAllocatedBytesForCurrentThread();
        double controlSink = PkAllocationControl.Run(options.ControlSubsteps);
        long controlAfter = GC.GetAllocatedBytesForCurrentThread();
        long controlBytes = controlAfter - controlBefore;
        stopwatch.Stop();

        return new PkSuiteResult
        {
            Trials = options.Trials,
            WarmupTrials = options.WarmupTrials,
            SeedBase = options.SeedBase,
            LethalRadiusM = options.LethalRadiusM,
            MaxVelocityErrorMps = options.MaxVelocityErrorMps,
            Scenarios = results,
            Contrasts = BuildContrasts(results),
            OutcomeDigest = suiteDigest,
            RadarDwellSubsteps = radarSubsteps,
            RadarDwellAllocBytes = radarBytes,
            EwrEwSubsteps = ewrSubsteps,
            EwrEwAllocBytes = ewrBytes,
            ChaffSubsteps = chaffSubsteps,
            ChaffAllocBytes = chaffBytes,
            MeasuredTotalAllocBytes = measuredTotalBytes,
            ControlSubsteps = options.ControlSubsteps,
            ControlAllocBytes = controlBytes,
            ElapsedMs = stopwatch.Elapsed.TotalMilliseconds,
            TimingBudgetMs = options.TimingBudgetMs,
            ControlSink = controlSink,
        };
    }

    private static PkContrast[] BuildContrasts(PkScenarioResult[] results)
    {
        (string Label, string High, string Low)[] pairs =
        [
            ("beaming / MLC notch", "mprf-lookdown-headon", "mprf-lookdown-beaming"),
            ("chaff vs non-Doppler radar", "noncoh-lookup-baseline", "chaff-noncoh-lookup"),
            ("chaff on MPRF: non-beaming vs beaming", "mprf-lookup-headon-chaff", "mprf-lookup-beaming-chaff"),
            ("chaff masking of a beaming target (look-up)", "mprf-lookup-beaming-nochaff", "mprf-lookup-beaming-chaff"),
            ("RGPO: LeadingEdge vs legacy", "rgpo-leading-edge", "rgpo-legacy"),
            ("VGPO: RangeDopplerConsistency vs legacy", "vgpo-rdc", "vgpo-legacy"),
            ("burn-through: no-jammer far control vs jammed far", "burnthrough-nojam-48km", "burnthrough-soj-48km"),
            ("burn-through: inside vs outside", "burnthrough-soj-20km", "burnthrough-soj-48km"),
        ];
        var contrasts = new PkContrast[pairs.Length];
        for (int i = 0; i < pairs.Length; i++)
        {
            PkScenarioResult high = Find(results, pairs[i].High);
            PkScenarioResult low = Find(results, pairs[i].Low);
            contrasts[i] = new PkContrast
            {
                Label = pairs[i].Label,
                HighId = high.Id,
                LowId = low.Id,
                HighPk = high.Pk,
                LowPk = low.Pk,
            };
        }

        return contrasts;
    }

    private static PkScenarioResult Find(PkScenarioResult[] results, string id)
    {
        for (int i = 0; i < results.Length; i++)
        {
            if (string.Equals(results[i].Id, id, StringComparison.Ordinal))
            {
                return results[i];
            }
        }

        throw new InvalidOperationException($"Pk contrast references unknown scenario '{id}'.");
    }

    private static ulong Fold(ulong hash, ulong value)
    {
        unchecked
        {
            hash ^= value;
            hash *= FnvPrime;
            return hash;
        }
    }
}
