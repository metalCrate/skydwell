using System.Globalization;
using System.Net;
using System.Net.Sockets;
using System.Text;
using System.Text.Json;
using IirViewer;
using SimCore;

// Standalone Gen 4 IIR seeker viewer backed by the real multi-body SimWorld using the
// repository's F-16A supersonic airframe and R-74M2 ordnance configs.
// Serves a local HTML canvas UI over TcpListener with zero external web assets.
// --headless runs deterministically without binding a port or requiring UI/browser assets;
// pair it with --smoke, --matrix, --ablation, --ablation-grid, --trace, --probe, or --run.

if (args.Contains("--help", StringComparer.Ordinal) || args.Contains("-h", StringComparer.Ordinal))
{
    PrintUsage();
    return;
}

bool headlessOnly = args.Contains("--headless", StringComparer.Ordinal);
int port = 5044;
for (int i = 0; i < args.Length; i++)
{
    if (args[i] == "--port" && i + 1 < args.Length && int.TryParse(args[i + 1], out int parsedPort))
    {
        port = parsedPort;
    }
}

if (Array.IndexOf(args, "--ablation") is int ablationIdx and >= 0)
{
    string outPath = ablationIdx + 1 < args.Length && !args[ablationIdx + 1].StartsWith("--", StringComparison.Ordinal)
        ? args[ablationIdx + 1]
        : Path.Combine(Directory.GetCurrentDirectory(), "tools", "iir-viewer", "ablation_512.csv");
    RunAblation(outPath);
    return;
}

if (Array.IndexOf(args, "--ablation-grid") is int gridIdx and >= 0)
{
    string outPath = gridIdx + 1 < args.Length && !args[gridIdx + 1].StartsWith("--", StringComparison.Ordinal)
        ? args[gridIdx + 1]
        : Path.Combine(Directory.GetCurrentDirectory(), "tools", "iir-viewer", "ablation_all_vs_none.csv");
    RunAblationGrid(outPath);
    return;
}

if (Array.IndexOf(args, "--ablation-full") is int fullIdx and >= 0)
{
    string outPath = fullIdx + 1 < args.Length && !args[fullIdx + 1].StartsWith("--", StringComparison.Ordinal)
        ? args[fullIdx + 1]
        : Path.Combine(Directory.GetCurrentDirectory(), "tools", "iir-viewer", "ablation_full.csv");
    string capsMode = "128";
    int capsIdx = Array.IndexOf(args, "--caps");
    if (capsIdx >= 0)
    {
        if (capsIdx + 1 >= args.Length || args[capsIdx + 1].StartsWith("--", StringComparison.Ordinal))
        {
            throw new ArgumentException("--caps requires a value: 128, all_vs_none, all, none, presets, or loo_and_single.");
        }

        capsMode = args[capsIdx + 1].Trim().ToLowerInvariant();
    }

    int workers = Environment.ProcessorCount;
    int workersIdx = Array.IndexOf(args, "--workers");
    if (workersIdx >= 0)
    {
        if (workersIdx + 1 >= args.Length || !int.TryParse(args[workersIdx + 1], out int parsedWorkers) || parsedWorkers < 1)
        {
            throw new ArgumentException("--workers requires a positive integer.");
        }

        workers = Math.Clamp(parsedWorkers, 1, 64);
    }

    RunAblationFull(outPath, capsMode, workers);
    return;
}

if (args.Contains("--smoke", StringComparer.Ordinal))
{
    RunSmoke();
    return;
}

if (Array.IndexOf(args, "--trace") is int traceIdx and >= 0)
{
    string scenario = traceIdx + 1 < args.Length && !args[traceIdx + 1].StartsWith("--", StringComparison.Ordinal)
        ? args[traceIdx + 1]
        : "dircm_glare";
    var traceSim = new IirDemoSim();
    foreach (string line in traceSim.RunTrace(scenario, IirCapabilityPresets.AdvancedMultiBlobDualBand))
    {
        Console.WriteLine(line);
    }

    return;
}

if (args.Contains("--matrix", StringComparer.Ordinal))
{
    RunMatrix();
    return;
}

if (Array.IndexOf(args, "--probe") is int probeIdx and >= 0)
{
    RunProbe(args, probeIdx);
    return;
}

if (Array.IndexOf(args, "--run") is int runIdx and >= 0)
{
    string scenario = runIdx + 1 < args.Length && !args[runIdx + 1].StartsWith("--", StringComparison.Ordinal)
        ? args[runIdx + 1]
        : "ab_intercept";
    RunSingleHeadless(scenario);
    return;
}

if (headlessOnly)
{
    // --headless without an explicit sub-command runs the deterministic smoke suite
    // and never binds an HTTP listener or reads UI assets.
    RunSmoke();
    return;
}

string baseDir = AppContext.BaseDirectory;
string htmlPath = Path.Combine(baseDir, "index.html");
if (!File.Exists(htmlPath))
{
    htmlPath = Path.Combine(Directory.GetCurrentDirectory(), "index.html");
}

var sim = new IirDemoSim();
var gate = new object();

using var listener = new TcpListener(IPAddress.Loopback, port);
listener.Start();

Console.WriteLine($"Skydwell Gen 4 IIR Seeker Viewer (real SimWorld guidance) running at http://127.0.0.1:{port}/");
Console.WriteLine("Press Ctrl+C to stop.");

while (true)
{
    TcpClient client = await listener.AcceptTcpClientAsync();
    _ = Task.Run(() => HandleClient(client, sim, gate, htmlPath, baseDir));
}

static void PrintUsage()
{
    Console.WriteLine("Skydwell Gen 4 IIR Seeker Viewer (F-16A supersonic + R-74M2)");
    Console.WriteLine("Usage:");
    Console.WriteLine("  (no flags)                         Start local HTTP viewer on http://127.0.0.1:<port>/");
    Console.WriteLine("  --port <port>                      Override HTTP viewer port (default 5044)");
    Console.WriteLine("  --headless                         Run smoke suite without starting HTTP server or UI");
    Console.WriteLine("  --headless --smoke                 Run real SimWorld scenario validation");
    Console.WriteLine("  --headless --run <preset>          Run one named preset and print JSON summary");
    Console.WriteLine("  --headless --matrix                Run 3x2x3x4 engagement matrix");
    Console.WriteLine("  --headless --ablation [out.csv]    Sweep all 128 capability masks across presets");
    Console.WriteLine("  --headless --ablation-grid [csv]   Run 144-case all-vs-none builder grid");
    Console.WriteLine("  --headless --ablation-full [csv]   Parallel full grid: caps x aspect x AB x flares x behavior x DIRCM");
    Console.WriteLine("    --caps <128|all_vs_none|all|none|presets|loo_and_single>  Capability subset (default: 128)");
    Console.WriteLine("    --workers <n>                              Parallel worker threads (default: logical CPU count)");
    Console.WriteLine("  --headless --trace <preset>        Print frame-by-frame trace for a preset");
    Console.WriteLine("  --headless --probe <aspect> <on|off> <none|bursts|interval> <behavior>");
}

static void RunSingleHeadless(string scenario)
{
    var sim = new IirDemoSim();
    IirDemoSim.HeadlessResult r = sim.RunHeadless(scenario, IirCapabilityPresets.AdvancedMultiBlobDualBand);
    Console.WriteLine(JsonSerializer.Serialize(new
    {
        scenario,
        airframe = ViewerAssets.AirframeSourcePath,
        missile = ViewerAssets.MissileSourcePath,
        atmosphere = ViewerAssets.AtmosphereSourcePath,
        outcome = r.Outcome,
        fuze = r.Exploded,
        destroyed = r.PlaneHit,
        batteryExpired = r.BatteryExpired,
        kills = r.Kills,
        minRangeM = r.MinRangeM,
        cpaTimeS = r.CpaTimeS,
        simTimeS = r.SimTimeS,
        finalMissileSpeedMps = r.FinalMissileSpeedMps,
        everLocked = r.EverLocked,
        everResolved = r.EverResolved,
        everCoastSat = r.EverCoastSat,
        everCoastNcc = r.EverCoastNcc,
        flaresDispensed = r.FlaresDispensed,
        renderedFrames = r.RenderedFrames,
        targetTrackFrames = r.TargetTrackFrames,
        flareLockFrames = r.FlareLockFrames,
    }));
}

static void RunAblation(string outPath)
{
    IReadOnlyList<(string Key, string Label)> scenarios = IirDemoSim.AvailableScenarios;
    string[] flagNames =
    [
        "LocalBg",
        "Agc",
        "Ncc",
        "MultiBlob",
        "OptTgo",
        "InsCoast",
        "DualBand",
    ];

    Directory.CreateDirectory(Path.GetDirectoryName(Path.GetFullPath(outPath))!);
    using var writer = new StreamWriter(outPath, append: false, Encoding.UTF8);
    writer.WriteLine("scenario,caps_mask,caps_names,fuze_triggered,target_destroyed,target_kills,min_range_m,sim_time_s,coast_sat,coast_ncc");

    var sw = System.Diagnostics.Stopwatch.StartNew();
    var sim = new IirDemoSim();
    int total = 0;
    int destroyed = 0;
    int fuzed = 0;

    foreach ((string scenario, string _) in scenarios)
    {
        int scenDestroyed = 0;
        int scenFuzed = 0;
        for (int mask = 0; mask < 128; mask++)
        {
            var caps = (IirCapabilityFlags)(ushort)mask;
            var names = new List<string>(7);
            for (int b = 0; b < 7; b++)
            {
                if ((mask & (1 << b)) != 0)
                {
                    names.Add(flagNames[b]);
                }
            }

            string nameStr = names.Count == 0 ? "None" : string.Join("|", names);
            var r = sim.RunHeadless(scenario, caps);

            total++;
            if (r.Exploded) { fuzed++; scenFuzed++; }
            if (r.PlaneHit) { destroyed++; scenDestroyed++; }

            writer.WriteLine(string.Create(
                CultureInfo.InvariantCulture,
                $"{scenario},{mask},{nameStr},{(r.Exploded ? 1 : 0)},{(r.PlaneHit ? 1 : 0)},\"{r.Kills}\",{r.MinRangeM:F2},{r.SimTimeS:F3},{(r.EverCoastSat ? 1 : 0)},{(r.EverCoastNcc ? 1 : 0)}"));
        }

        Console.WriteLine($"{scenario,-18} destroyed={scenDestroyed,3}/128  fuze={scenFuzed,3}/128");
    }

    sw.Stop();
    Console.WriteLine($"DONE: {total} real SimWorld runs in {sw.Elapsed.TotalSeconds:F2}s | destroyed={destroyed}/{total} fuze={fuzed}/{total}");
    Console.WriteLine($"CSV: {Path.GetFullPath(outPath)}");
}

static void RunAblationGrid(string outPath)
{
    (string Key, string Label, IirCapabilityFlags Flags)[] capModes =
    [
        ("all", "AllDefined", IirCapabilityFlags.DefinedMask),
        ("none", "None", IirCapabilityFlags.None),
    ];

    Directory.CreateDirectory(Path.GetDirectoryName(Path.GetFullPath(outPath))!);
    using var writer = new StreamWriter(outPath, append: false, Encoding.UTF8);
    string[] outcomeKeys = ["Hit", "Miss_OnTarget", "Miss_FlareSeduced", "Miss_LostTrack"];
    writer.WriteLine("aspect,afterburner,flare_mode,behavior,caps_mode,caps_mask,caps_names,outcome,target_destroyed,fuze_triggered,target_kills,cpa_time_s,min_range_m,sim_time_s,rendered_frames,target_track_frames,flare_lock_frames,untracked_frames,miss_memory_frames,target_track_fraction,flare_lock_fraction,final_missile_speed_mps,flares_dispensed,first_flare_release_s,ever_locked,ever_resolved,coast_sat,coast_ncc,peak_target_roll_rate_radps,max_missile_g_load,max_plane_g_load,max_missile_lateral_g_load,max_plane_normal_g_load");

    var sw = System.Diagnostics.Stopwatch.StartNew();
    var sim = new IirDemoSim();
    var capsTotals = new Dictionary<string, (int Total, int Destroyed, int Fuzed, int Locked, int Resolved, int CoastNcc)>();
    var outcomeTotals = capModes.ToDictionary(m => m.Key, _ => outcomeKeys.ToDictionary(k => k, _ => 0));
    var truthTotals = capModes.ToDictionary(m => m.Key, _ => (Rendered: 0, Target: 0, Flare: 0));
    int total = 0;
    int destroyed = 0;
    int fuzed = 0;
    foreach ((string capsMode, string _, IirCapabilityFlags caps) in capModes)
    {
        capsTotals[capsMode] = (0, 0, 0, 0, 0, 0);
        foreach (StartAspect aspect in Enum.GetValues<StartAspect>())
        {
            foreach (bool afterburner in new[] { false, true })
            {
                foreach (FlareMode flares in Enum.GetValues<FlareMode>())
                {
                    foreach (PlaneBehavior behavior in Enum.GetValues<PlaneBehavior>())
                    {
                        var options = new ScenarioOptions(aspect, afterburner, flares, behavior);
                        IirDemoSim.HeadlessResult r = sim.RunHeadless(options, caps);
                        string capsNames = caps == IirCapabilityFlags.None
                            ? "None"
                            : "LocalBackgroundFilter|AgcIntegrationControl|SilhouetteNcc|MultiBlobPersistence|OpticalExpansionTgo|InsTerminalCoast|DualBandSpectralGate";
                        writer.WriteLine(string.Create(
                            CultureInfo.InvariantCulture,
                            $"{IirDemoSim.AspectKey(aspect)},{(afterburner ? "on" : "off")},{IirDemoSim.FlareKey(flares)},{IirDemoSim.BehaviorKey(behavior)},{capsMode},{(int)caps},{capsNames},{r.Outcome},{(r.PlaneHit ? 1 : 0)},{(r.Exploded ? 1 : 0)},\"{r.Kills}\",{r.CpaTimeS:F4},{r.MinRangeM:F2},{r.SimTimeS:F3},{r.RenderedFrames},{r.TargetTrackFrames},{r.FlareLockFrames},{r.UntrackedFrames},{r.MissMemoryFrames},{r.TargetTrackFraction:F5},{r.FlareLockFraction:F5},{r.FinalMissileSpeedMps:F1},{r.FlaresDispensed},{r.FirstFlareReleaseS:F3},{(r.EverLocked ? 1 : 0)},{(r.EverResolved ? 1 : 0)},{(r.EverCoastSat ? 1 : 0)},{(r.EverCoastNcc ? 1 : 0)},{r.PeakTargetRollRateRadps:F3},{r.PeakMissileGLoad:F1},{r.PeakPlaneGLoad:F1},{r.PeakMissileLateralGLoad:F1},{r.PeakPlaneNormalGLoad:F1}"));
                        total++;
                        if (r.PlaneHit) { destroyed++; }
                        if (r.Exploded) { fuzed++; }
                        var c = capsTotals[capsMode];
                        c.Total++;
                        if (r.PlaneHit) c.Destroyed++;
                        if (r.Exploded) c.Fuzed++;
                        if (r.EverLocked) c.Locked++;
                        if (r.EverResolved) c.Resolved++;
                        if (r.EverCoastNcc) c.CoastNcc++;
                        capsTotals[capsMode] = c;
                        outcomeTotals[capsMode][r.Outcome] = outcomeTotals[capsMode].GetValueOrDefault(r.Outcome) + 1;
                        var tt = truthTotals[capsMode];
                        tt.Rendered += r.RenderedFrames;
                        tt.Target += r.TargetTrackFrames;
                        tt.Flare += r.FlareLockFrames;
                        truthTotals[capsMode] = tt;
                        Console.WriteLine(string.Create(
                            CultureInfo.InvariantCulture,
                            $"{IirDemoSim.AspectKey(aspect),-5} AB={(afterburner ? "on " : "off")} flares={IirDemoSim.FlareKey(flares),-8} behavior={IirDemoSim.BehaviorKey(behavior),-10} caps={capsMode,-4} | outcome={r.Outcome,-18} hit={r.PlaneHit,-5} cpaT={r.CpaTimeS,6:F3}s min={r.MinRangeM,8:F2}m targetTrack={r.TargetTrackFraction,6:F3} ({r.TargetTrackFrames,3}/{r.RenderedFrames,3}) flareLock={r.FlareLockFraction,6:F3} ({r.FlareLockFrames,3}) missMemory={r.MissMemoryFrames,2} fl={r.FlaresDispensed,2} ncc={(r.EverCoastNcc ? 1 : 0)} vEnd={r.FinalMissileSpeedMps,5:F1} rollPk={r.PeakTargetRollRateRadps:F2} Gmissile={r.PeakMissileGLoad:F1} (lat {r.PeakMissileLateralGLoad:F1}) Gplane={r.PeakPlaneGLoad:F1} (normal {r.PeakPlaneNormalGLoad:F1})"));
                    }
                }
            }
        }
    }

    sw.Stop();
    foreach ((string mode, var t) in capsTotals)
    {
        var outcomes = outcomeTotals[mode];
        var tt = truthTotals[mode];
        double targetFraction = tt.Rendered > 0 ? (double)tt.Target / tt.Rendered : 0.0;
        double flareFraction = tt.Rendered > 0 ? (double)tt.Flare / tt.Rendered : 0.0;
        Console.WriteLine($"ABLATION caps={mode}: hit={outcomes["Hit"]}/{t.Total} miss_on_target={outcomes["Miss_OnTarget"]}/{t.Total} miss_flare_seduced={outcomes["Miss_FlareSeduced"]}/{t.Total} miss_lost_track={outcomes["Miss_LostTrack"]}/{t.Total} ever_locked={t.Locked}/{t.Total} resolved={t.Resolved}/{t.Total} coast_ncc={t.CoastNcc}/{t.Total}");
        Console.WriteLine(string.Create(CultureInfo.InvariantCulture, $"ABLATION caps={mode} rendered tracking: target_frames={tt.Target}/{tt.Rendered} ({targetFraction:P3}) flare_frames={tt.Flare}/{tt.Rendered} ({flareFraction:P3})"));
    }
    Console.WriteLine($"ABLATION GRID DONE: {total} real SimWorld runs in {sw.Elapsed.TotalSeconds:F2}s | fuze={fuzed}/{total} destroyed={destroyed}/{total}");
    Console.WriteLine($"CSV: {Path.GetFullPath(outPath)}");
}

static void RunAblationFull(string outPath, string capsMode, int workers)
{
    IirCapabilityFlags[] capMasks = capsMode switch
    {
        "128" or "full" => Enumerable.Range(0, 128).Select(m => (IirCapabilityFlags)(ushort)m).ToArray(),
        "all_vs_none" => [IirCapabilityFlags.None, IirCapabilityFlags.DefinedMask],
        "all" => [IirCapabilityFlags.DefinedMask],
        "none" => [IirCapabilityFlags.None],
        "presets" =>
        [
            IirCapabilityFlags.None,
            IirCapabilityPresets.EarlyContrastAgm65D,
            IirCapabilityPresets.ModernWvrIir,
            IirCapabilityPresets.AdvancedMultiBlobDualBand,
        ],
        "loo_and_single" => BuildLooAndSingleMasks(),
        _ => throw new ArgumentException($"Unknown --caps mode '{capsMode}'. Use: 128, all_vs_none, all, none, presets, or loo_and_single."),
    };

    static IirCapabilityFlags[] BuildLooAndSingleMasks()
    {
        var list = new List<IirCapabilityFlags>(16) { IirCapabilityFlags.None };
        for (int b = 0; b < 7; b++) list.Add((IirCapabilityFlags)(1 << b));
        for (int b = 0; b < 7; b++) list.Add(IirCapabilityFlags.DefinedMask & ~(IirCapabilityFlags)(1 << b));
        list.Add(IirCapabilityFlags.DefinedMask);
        return list.Distinct().ToArray();
    }

    string[] flagNames = ["LocalBg", "Agc", "Ncc", "MultiBlob", "OptTgo", "InsCoast", "DualBand"];
    string FormatCapsNames(IirCapabilityFlags caps)
    {
        if (caps == IirCapabilityFlags.None) return "None";
        int mask = (int)caps;
        var names = new List<string>(7);
        for (int b = 0; b < 7; b++)
        {
            if ((mask & (1 << b)) != 0) names.Add(flagNames[b]);
        }

        return string.Join("|", names);
    }

    // Pre-bake all requested capability SimDefSets on the main thread so workers hit the cache lock-free-fast.
    foreach (IirCapabilityFlags mask in capMasks)
    {
        ViewerAssets.Load(mask);
    }

    var jobs = new List<(ScenarioOptions Options, IirCapabilityFlags Caps)>(capMasks.Length * 144);
    foreach (IirCapabilityFlags caps in capMasks)
    {
        foreach (StartAspect aspect in Enum.GetValues<StartAspect>())
        {
            foreach (bool afterburner in new[] { false, true })
            {
                foreach (FlareMode flares in Enum.GetValues<FlareMode>())
                {
                    foreach (PlaneBehavior behavior in Enum.GetValues<PlaneBehavior>())
                    {
                        foreach (bool dircm in new[] { false, true })
                        {
                            jobs.Add((new ScenarioOptions(aspect, afterburner, flares, behavior, dircm), caps));
                        }
                    }
                }
            }
        }
    }

    int total = jobs.Count;
    var rows = new string[total];
    var results = new IirDemoSim.HeadlessResult[total];
    int completed = 0;
    int progressStep = Math.Max(1, Math.Min(500, total / 20));
    var sw = System.Diagnostics.Stopwatch.StartNew();

    Console.WriteLine($"ABLATION FULL START: {total} runs | caps={capsMode} ({capMasks.Length} masks) | workers={workers}");
    Parallel.For(
        0,
        total,
        new ParallelOptions { MaxDegreeOfParallelism = workers },
        () => new IirDemoSim(),
        (idx, _, sim) =>
        {
            (ScenarioOptions opts, IirCapabilityFlags caps) = jobs[idx];
            IirDemoSim.HeadlessResult r = sim.RunHeadless(opts, caps);
            results[idx] = r;
            string capsNames = FormatCapsNames(caps);
            rows[idx] = string.Create(
                CultureInfo.InvariantCulture,
                $"{IirDemoSim.AspectKey(opts.Aspect)},{(opts.Afterburner ? "on" : "off")},{IirDemoSim.FlareKey(opts.Flares)},{IirDemoSim.BehaviorKey(opts.Behavior)},{(opts.DircmPod ? "on" : "off")},{(int)caps},{capsNames},{r.Outcome},\"{r.FailureDetail}\",{(r.PlaneHit ? 1 : 0)},{(r.Exploded ? 1 : 0)},{(r.BatteryExpired ? 1 : 0)},\"{r.Kills}\",{r.CpaTimeS:F4},{r.MinRangeM:F2},{r.SimTimeS:F3},{r.RenderedFrames},{r.TargetTrackFrames},{r.FlareLockFrames},{r.UntrackedFrames},{r.MissMemoryFrames},{r.TargetTrackFraction:F5},{r.TerminalTargetTrackFraction:F5},{r.FlareLockFraction:F5},{r.CpaMissileSpeedMps:F1},{r.FinalMissileSpeedMps:F1},{r.FlaresDispensed},{r.FirstFlareReleaseS:F3},{(r.EverLocked ? 1 : 0)},{(r.EverResolved ? 1 : 0)},{(r.EverCoastSat ? 1 : 0)},{(r.EverCoastNcc ? 1 : 0)},{r.PeakTargetRollRateRadps:F3},{r.PeakMissileGLoad:F1},{r.PeakMissileLateralGLoad:F1},{r.CpaMissileLateralGLoad:F1},{r.PeakPlaneGLoad:F1},{r.PeakPlaneNormalGLoad:F1},{r.PeakGimbalOffBoresightDeg:F1},{r.PeakGimbalSlewDegS:F1},{r.PeakLosRateDegS:F1},{r.PeakCmdRateRadps:F2},{(r.EverFinSaturated ? 1 : 0)}");

            int done = Interlocked.Increment(ref completed);
            if (done % progressStep == 0 || done == total)
            {
                double elapsed = sw.Elapsed.TotalSeconds;
                double rate = elapsed > 0.0 ? done / elapsed : 0.0;
                double eta = rate > 0.0 ? (total - done) / rate : 0.0;
                Console.WriteLine(string.Create(
                    CultureInfo.InvariantCulture,
                    $"  progress {done,5}/{total} ({100.0 * done / total,5:F1}%) | {elapsed,6:F1}s elapsed | {rate,5:F1} runs/s | ETA {eta,5:F1}s"));
            }

            return sim;
        },
        _ => { });

    sw.Stop();
    Directory.CreateDirectory(Path.GetDirectoryName(Path.GetFullPath(outPath))!);
    using (var writer = new StreamWriter(outPath, append: false, Encoding.UTF8))
    {
        writer.WriteLine("aspect,afterburner,flare_mode,behavior,dircm,caps_mask,caps_names,outcome,failure_detail,target_destroyed,fuze_triggered,battery_expired,target_kills,cpa_time_s,min_range_m,sim_time_s,rendered_frames,target_track_frames,flare_lock_frames,untracked_frames,miss_memory_frames,target_track_fraction,terminal_target_track_fraction,flare_lock_fraction,cpa_missile_speed_mps,final_missile_speed_mps,flares_dispensed,first_flare_release_s,ever_locked,ever_resolved,coast_sat,coast_ncc,peak_target_roll_rate_radps,max_missile_g_load,max_missile_lateral_g_load,cpa_missile_lateral_g_load,max_plane_g_load,max_plane_normal_g_load,cpa_peak_gimbal_deg,cpa_peak_gimbal_slew_deg_s,cpa_peak_los_rate_deg_s,cpa_peak_cmd_rate_radps,cpa_fin_saturated");
        for (int i = 0; i < total; i++)
        {
            writer.WriteLine(rows[i]);
        }
    }

    var outcomeCounts = results
        .GroupBy(r => r.Outcome, StringComparer.Ordinal)
        .OrderByDescending(g => g.Count())
        .ThenBy(g => g.Key, StringComparer.Ordinal)
        .ToArray();
    Console.WriteLine($"ABLATION FULL DONE: {total} runs in {sw.Elapsed.TotalSeconds:F2}s ({total / Math.Max(sw.Elapsed.TotalSeconds, 1e-6):F1} runs/s)");
    Console.WriteLine("FAILURE-MODE BREAKDOWN (overall):");
    foreach (var g in outcomeCounts)
    {
        Console.WriteLine(string.Create(CultureInfo.InvariantCulture, $"  {g.Key,-24} {g.Count(),5}/{total} ({100.0 * g.Count() / total,5:F1}%)"));
    }

    foreach (bool dircm in new[] { false, true })
    {
        var subset = results.Where((_, i) => jobs[i].Options.DircmPod == dircm).ToArray();
        string summary = string.Join(" ", subset
            .GroupBy(r => r.Outcome, StringComparer.Ordinal)
            .OrderByDescending(g => g.Count())
            .Select(g => $"{g.Key}={g.Count()}"));
        Console.WriteLine($"  dircm={(dircm ? "on " : "off")} ({subset.Length}): {summary}");
    }

    Console.WriteLine($"CSV: {Path.GetFullPath(outPath)}");
}

static void RunSmoke()
{
    var sim = new IirDemoSim();
    var results = new Dictionary<string, IirDemoSim.HeadlessResult>();
    var defaultCaps = IirCapabilityPresets.AdvancedMultiBlobDualBand;
    foreach ((string key, string label) in IirDemoSim.AvailableScenarios)
    {
        IirDemoSim.HeadlessResult r = sim.RunHeadless(key, defaultCaps);
        results[key] = r;
        Console.WriteLine(string.Create(
            CultureInfo.InvariantCulture,
            $"{key,-18} fuze={r.Exploded,-5} destroyed={r.PlaneHit,-5} battExp={r.BatteryExpired,-5} kills={r.Kills,-38} minRange={r.MinRangeM,7:F2}m time={r.SimTimeS,6:F3}s coastSat={r.EverCoastSat,-5} coastNcc={r.EverCoastNcc}"));
        JsonDocument doc = JsonDocument.Parse(sim.SerializeFrameJson());
        JsonElement root = doc.RootElement;
        int width = root.GetProperty("width").GetInt32();
        int height = root.GetProperty("height").GetInt32();
        int pixels = root.GetProperty("frame").GetArrayLength();
        double minVal = root.GetProperty("minVal").GetDouble();
        double maxVal = root.GetProperty("maxVal").GetDouble();
        string phase = root.GetProperty("phase").GetString() ?? string.Empty;
        JsonElement guidance = root.GetProperty("guidance");
        bool initialized = guidance.GetProperty("initialized").GetBoolean();
        bool hybridValid = guidance.GetProperty("hybridValid").GetBoolean();
        int fusedChannels = guidance.GetProperty("fusedChannelCount").GetInt32();
        int activeSlot = guidance.GetProperty("activeSourceSlot").GetInt32();
        int flares = root.GetProperty("scene").GetProperty("flares").GetArrayLength();
        string activeNav = guidance.GetProperty("activeNavSensors").GetString() ?? string.Empty;
        Console.WriteLine($"  frame={width}x{height} pixels={pixels} phase={phase} radiance=[{minVal:E3},{maxVal:E3}] flares={flares} guidanceInitialized={initialized} hybridValid={hybridValid} fusedChannels={fusedChannels} activeSlot={activeSlot} nav={activeNav}");
        if (width != 64 || height != 64 || pixels != 4096 || !(maxVal > minVal))
        {
            throw new InvalidOperationException($"Smoke frame validation failed for {key}.");
        }

        if (!initialized || !r.EverLocked || activeSlot != 0 || !activeNav.Contains("ImuIns", StringComparison.Ordinal))
        {
            throw new InvalidOperationException($"Smoke did not observe real guided-ordnance navigation/GNC state for {key}.");
        }

        if (key == "ab_flare_salvo" && flares != 8)
        {
            throw new InvalidOperationException($"Two-burst scenario did not retain eight real dispensed flares at intercept (got {flares}).");
        }
    }

    IirDemoSim.HeadlessResult a = results["ab_intercept"];
    IirDemoSim.HeadlessResult b = sim.RunHeadless("ab_intercept", defaultCaps);
    if (a != b)
    {
        throw new InvalidOperationException("Real SimWorld baseline replay changed across identical resets.");
    }

    if (!a.Exploded || !a.PlaneHit)
    {
        throw new InvalidOperationException("Afterburning baseline did not intercept under real guidance.");
    }

    if (!(a.FinalMissileSpeedMps > 300.0 && a.FinalMissileSpeedMps < 1500.0))
    {
        throw new InvalidOperationException($"Unexpected R-74M2 terminal missile speed: {a.FinalMissileSpeedMps:F1} m/s.");
    }

    IirDemoSim.HeadlessResult dircm = results["dircm_glare"];
    if (!dircm.EverCoastSat)
    {
        throw new InvalidOperationException("DIRCM scenario did not exercise the real saturation coast path.");
    }

    IirCapabilityFlags noCoast = defaultCaps & ~IirCapabilityFlags.InsTerminalCoast;
    IirDemoSim.HeadlessResult dryNoCoast = sim.RunHeadless("mil_flare_coast", noCoast);
    Console.WriteLine(string.Create(
        CultureInfo.InvariantCulture,
        $"COUNTERFACTUAL    coast=off fuze={dryNoCoast.Exploded,-5} destroyed={dryNoCoast.PlaneHit,-5} minRange={dryNoCoast.MinRangeM,7:F2}m time={dryNoCoast.SimTimeS,6:F3}s coastNcc={dryNoCoast.EverCoastNcc}"));
    if (dryNoCoast.EverCoastNcc)
    {
        throw new InvalidOperationException("Removing InsTerminalCoast must disable the real NCC inertial coast.");
    }

    ScenarioOptions frontStraight = new(StartAspect.Front, true, FlareMode.None, PlaneBehavior.Straight);
    ScenarioOptions frontDefense = frontStraight with { Behavior = PlaneBehavior.ConstantRollPitchDefense };
    IirDemoSim.HeadlessResult frontStraightResult = sim.RunHeadless(frontStraight, defaultCaps);
    IirDemoSim.HeadlessResult frontDefenseResult = sim.RunHeadless(frontDefense, defaultCaps);
    Console.WriteLine(string.Create(
        CultureInfo.InvariantCulture,
        $"OPTIONS front/AB on/no flares: straight hit={frontStraightResult.PlaneHit} min={frontStraightResult.MinRangeM:F2}m coastNcc={frontStraightResult.EverCoastNcc} | roll+pitch hit={frontDefenseResult.PlaneHit} min={frontDefenseResult.MinRangeM:F2}m coastNcc={frontDefenseResult.EverCoastNcc}"));
    if (Math.Abs(frontStraightResult.MinRangeM - frontDefenseResult.MinRangeM) < 0.5)
    {
        throw new InvalidOperationException("Front-aspect straight versus roll+pitch defense did not produce distinct trajectories.");
    }

    ScenarioOptions rearDefense = new(StartAspect.Rear, true, FlareMode.None, PlaneBehavior.ConstantRollPitchDefense);
    IirDemoSim.HeadlessResult rearDefenseResult = sim.RunHeadless(rearDefense, defaultCaps);
    Console.WriteLine(string.Create(
        CultureInfo.InvariantCulture,
        $"OPTIONS rear/AB on/no flares: roll+pitch hit={rearDefenseResult.PlaneHit} min={rearDefenseResult.MinRangeM:F2}m t={rearDefenseResult.SimTimeS:F3}s peakRollRate={rearDefenseResult.PeakTargetRollRateRadps:F2}rad/s peakPlaneG={rearDefenseResult.PeakPlaneGLoad:F1}"));
    if (rearDefenseResult.PeakTargetRollRateRadps < 1.0)
    {
        throw new InvalidOperationException("Max roll+pitch defense did not achieve a vigorous FBW roll rate.");
    }

    ScenarioOptions sideTurnAway = new(StartAspect.Side, true, FlareMode.None, PlaneBehavior.TurnAway);
    IirDemoSim.HeadlessResult sideResult = sim.RunHeadless(sideTurnAway, defaultCaps);
    Console.WriteLine(string.Create(
        CultureInfo.InvariantCulture,
        $"OPTIONS side/AB on/no flares: turn-away lock={sideResult.EverLocked} hit={sideResult.PlaneHit} min={sideResult.MinRangeM:F2}m t={sideResult.SimTimeS:F3}s peakPlaneG={sideResult.PeakPlaneGLoad:F1}"));
    if (!sideResult.EverLocked)
    {
        throw new InvalidOperationException("Side-aspect turn-away option did not acquire through the real R-74M2 seeker.");
    }

    ScenarioOptions interval = new(StartAspect.Rear, true, FlareMode.ConstantInterval, PlaneBehavior.Straight);
    IirDemoSim.HeadlessResult intervalResult = sim.RunHeadless(interval, defaultCaps);
    Console.WriteLine(string.Create(
        CultureInfo.InvariantCulture,
        $"OPTIONS rear/AB on/constant interval: flares={intervalResult.FlaresDispensed} firstRelease={intervalResult.FirstFlareReleaseS:F3}s hit={intervalResult.PlaneHit} min={intervalResult.MinRangeM:F2}m missileVEnd={intervalResult.FinalMissileSpeedMps:F1}m/s"));
    if (intervalResult.FlaresDispensed != 20 || intervalResult.FirstFlareReleaseS != 0.0 || !intervalResult.PlaneHit)
    {
        throw new InvalidOperationException("Constant-interval flare mode did not begin at tick 0 or dispense its full 20-round schedule before the intercept.");
    }

    Console.WriteLine("SMOKE PASS: F-16A supersonic + R-74M2 SimWorld frames, dual-regime dry/AB, modular aspects/flares/FBW behaviors, saturation coast, navigation/GNC guidance, and no-coast counterfactual validated; replay deterministic.");
}

static void RunMatrix()
{
    var sim = new IirDemoSim();
    int total = 0;
    int destroyed = 0;
    int locked = 0;
    int withFlares = 0;
    var sw = System.Diagnostics.Stopwatch.StartNew();
    bool[] afterburnerChoices = [false, true];
    foreach (StartAspect aspect in Enum.GetValues<StartAspect>())
    {
        foreach (bool afterburner in afterburnerChoices)
        {
            foreach (FlareMode flares in Enum.GetValues<FlareMode>())
            {
                foreach (PlaneBehavior behavior in Enum.GetValues<PlaneBehavior>())
                {
                    var options = new ScenarioOptions(aspect, afterburner, flares, behavior);
                    IirDemoSim.HeadlessResult r = sim.RunHeadless(options, IirCapabilityPresets.ModernWvrIir);
                    total++;
                    if (r.PlaneHit) destroyed++;
                    if (r.EverLocked) locked++;
                    if (r.FlaresDispensed > 0) withFlares++;
                    Console.WriteLine(string.Create(
                        CultureInfo.InvariantCulture,
                        $"{IirDemoSim.AspectKey(aspect),-5} AB={(afterburner ? "on " : "off")} flares={IirDemoSim.FlareKey(flares),-8} behavior={IirDemoSim.BehaviorKey(behavior),-10} | lock={r.EverLocked,-5} resolved={r.EverResolved,-5} hit={r.PlaneHit,-5} min={r.MinRangeM,7:F2}m t={r.SimTimeS,6:F3}s vEnd={r.FinalMissileSpeedMps,4:F0}m/s fl={r.FlaresDispensed,2} coast=({(r.EverCoastSat ? "S" : "-")}{(r.EverCoastNcc ? "N" : "-")})"));
                }
            }
        }
    }

    sw.Stop();
    Console.WriteLine($"MATRIX DONE: {total} runs in {sw.Elapsed.TotalSeconds:F2}s | locked={locked}/{total} destroyed={destroyed}/{total} withFlares={withFlares}/{total}");
}

static void RunProbe(string[] args, int probeIdx)
{
    if (probeIdx + 4 >= args.Length ||
        !IirDemoSim.TryParseAspect(args[probeIdx + 1], out StartAspect aspect) ||
        !IirDemoSim.TryParseFlares(args[probeIdx + 3], out FlareMode flares) ||
        !IirDemoSim.TryParseBehavior(args[probeIdx + 4], out PlaneBehavior behavior))
    {
        throw new ArgumentException("Usage: --probe <rear|front|side> <on|off> <none|bursts|interval> <straight|turn_away|turn_toward|roll_pitch>");
    }

    bool afterburner = args[probeIdx + 2].ToLowerInvariant() is "on" or "true" or "1";
    var sim = new IirDemoSim();
    foreach (string line in sim.RunTrace(new ScenarioOptions(aspect, afterburner, flares, behavior), IirCapabilityPresets.AdvancedMultiBlobDualBand))
    {
        Console.WriteLine(line);
    }
}

static void HandleClient(TcpClient client, IirDemoSim sim, object gate, string htmlPath, string baseDir)
{
    using (client)
    {
        try
        {
            using NetworkStream stream = client.GetStream();
            stream.ReadTimeout = 5000;
            using var reader = new StreamReader(stream, Encoding.ASCII, detectEncodingFromByteOrderMarks: false, bufferSize: 1024, leaveOpen: true);

            string? requestLine = reader.ReadLine();
            if (string.IsNullOrEmpty(requestLine))
            {
                return;
            }

            string? line;
            while (!string.IsNullOrEmpty(line = reader.ReadLine()))
            {
            }

            string[] parts = requestLine.Split(' ');
            string rawTarget = parts.Length >= 2 ? parts[1] : "/";
            int qIdx = rawTarget.IndexOf('?');
            string path = qIdx >= 0 ? rawTarget[..qIdx] : rawTarget;
            string query = qIdx >= 0 ? rawTarget[(qIdx + 1)..] : string.Empty;

            if (path == "/" || path == "/index.html")
            {
                byte[] bytes = File.ReadAllBytes(htmlPath);
                WriteResponse(stream, "200 OK", "text/html; charset=utf-8", bytes);
                return;
            }

            if (TryReadViewerAsset(baseDir, path, out byte[] assetBytes, out string assetContentType))
            {
                WriteResponse(stream, "200 OK", assetContentType, assetBytes);
                return;
            }

            if (path == "/api/frame")
            {
                Dictionary<string, string> qs = ParseQuery(query);
                bool advance = !qs.TryGetValue("advance", out string? advanceParam) || advanceParam == "1" || advanceParam == "true";
                string json;
                lock (gate)
                {
                    if (advance && sim.Playing)
                    {
                        sim.StepFrame();
                    }

                    json = sim.SerializeFrameJson();
                }

                WriteResponse(stream, "200 OK", "application/json; charset=utf-8", Encoding.UTF8.GetBytes(json));
                return;
            }

            if (path == "/api/control")
            {
                Dictionary<string, string> qs = ParseQuery(query);
                lock (gate)
                {
                    if (qs.TryGetValue("scenario", out string? scenario) && !string.IsNullOrWhiteSpace(scenario))
                    {
                        sim.SetScenario(scenario);
                    }

                    ScenarioOptions nextOptions = sim.Options;
                    bool optionsChanged = false;
                    if (qs.TryGetValue("aspect", out string? aspectValue) &&
                        IirDemoSim.TryParseAspect(aspectValue, out StartAspect aspect))
                    {
                        nextOptions = nextOptions with { Aspect = aspect };
                        optionsChanged = true;
                    }

                    if (qs.TryGetValue("afterburner", out string? afterburnerValue) && TryParseToggle(afterburnerValue, out bool afterburner))
                    {
                        nextOptions = nextOptions with { Afterburner = afterburner };
                        optionsChanged = true;
                    }

                    if (qs.TryGetValue("flares", out string? flareValue) &&
                        IirDemoSim.TryParseFlares(flareValue, out FlareMode flareMode))
                    {
                        nextOptions = nextOptions with { Flares = flareMode };
                        optionsChanged = true;
                    }

                    if (qs.TryGetValue("behavior", out string? behaviorValue) &&
                        IirDemoSim.TryParseBehavior(behaviorValue, out PlaneBehavior behavior))
                    {
                        nextOptions = nextOptions with { Behavior = behavior };
                        optionsChanged = true;
                    }

                    if (qs.TryGetValue("dircm", out string? dircmValue) && TryParseToggle(dircmValue, out bool dircmPod))
                    {
                        nextOptions = nextOptions with { DircmPod = dircmPod };
                        optionsChanged = true;
                    }

                    if (optionsChanged)
                    {
                        sim.SetOptions(nextOptions);
                    }

                    if (qs.TryGetValue("caps", out string? caps) &&
                        int.TryParse(caps, NumberStyles.Integer, CultureInfo.InvariantCulture, out int mask) &&
                        mask >= 0 && mask <= (int)IirCapabilityFlags.DefinedMask)
                    {
                        sim.SetCapabilities((IirCapabilityFlags)(ushort)mask);
                    }

                    if (qs.TryGetValue("action", out string? action))
                    {
                        switch (action)
                        {
                            case "play":
                                sim.Playing = true;
                                break;
                            case "pause":
                                sim.Playing = false;
                                break;
                            case "toggle":
                                sim.Playing = !sim.Playing;
                                break;
                            case "step":
                                sim.Playing = false;
                                sim.StepFrame();
                                break;
                            case "reset":
                                sim.Reset();
                                break;
                        }
                    }
                }

                WriteResponse(stream, "200 OK", "application/json", Encoding.UTF8.GetBytes("{\"ok\":true}"));
                return;
            }

            if (path == "/api/health")
            {
                string health = JsonSerializer.Serialize(new
                {
                    ok = true,
                    backend = "SimCore.SimWorld + OrdnanceDynamics.StepGuided",
                    assets = new
                    {
                        airframe = ViewerAssets.AirframeSourcePath,
                        missile = ViewerAssets.MissileSourcePath,
                        atmosphere = ViewerAssets.AtmosphereSourcePath,
                    },
                    scenarios = IirDemoSim.AvailableScenarios.Select(s => new { id = s.Key, label = s.Label }).ToArray(),
                    options = new
                    {
                        aspects = new List<string> { "rear", "front", "side" },
                        afterburner = new List<bool> { false, true },
                        flares = new List<string> { "none", "bursts", "interval" },
                        behavior = new List<string> { "straight", "turn_away", "turn_toward", "roll_pitch" },
                        dircm = new List<bool> { false, true },
                    },
                });
                WriteResponse(stream, "200 OK", "application/json", Encoding.UTF8.GetBytes(health));
                return;
            }

            WriteResponse(stream, "404 Not Found", "text/plain", Encoding.UTF8.GetBytes("Not found"));
        }
        catch (Exception ex)
        {
            try
            {
                using NetworkStream stream = client.GetStream();
                byte[] err = Encoding.UTF8.GetBytes(JsonSerializer.Serialize(new { error = ex.Message }));
                WriteResponse(stream, "500 Internal Server Error", "application/json", err);
            }
            catch
            {
                // Client disconnected.
            }
        }
    }
}

static Dictionary<string, string> ParseQuery(string query)
{
    var dict = new Dictionary<string, string>(StringComparer.OrdinalIgnoreCase);
    if (string.IsNullOrEmpty(query))
    {
        return dict;
    }

    foreach (string pair in query.Split('&', StringSplitOptions.RemoveEmptyEntries))
    {
        int eq = pair.IndexOf('=');
        if (eq < 0)
        {
            dict[Uri.UnescapeDataString(pair)] = string.Empty;
        }
        else
        {
            dict[Uri.UnescapeDataString(pair[..eq])] = Uri.UnescapeDataString(pair[(eq + 1)..]);
        }
    }

    return dict;
}

static bool TryParseToggle(string value, out bool enabled)
{
    switch (value.Trim().ToLowerInvariant())
    {
        case "1":
        case "true":
        case "on":
        case "yes":
            enabled = true;
            return true;
        case "0":
        case "false":
        case "off":
        case "no":
            enabled = false;
            return true;
        default:
            enabled = false;
            return false;
    }
}

static bool TryReadViewerAsset(string baseDir, string path, out byte[] bytes, out string contentType)
{
    bytes = [];
    contentType = string.Empty;
    const string VendorPrefix = "/vendor/";
    const string ModelPrefix = "/assets/models/";
    bool allowed = path.StartsWith(VendorPrefix, StringComparison.Ordinal) ||
        path.StartsWith(ModelPrefix, StringComparison.Ordinal);
    if (!allowed || path.Contains("..", StringComparison.Ordinal) || path.Contains('\\'))
    {
        return false;
    }

    string relative = path.TrimStart('/').Replace('/', Path.DirectorySeparatorChar);
    string root = Path.TrimEndingDirectorySeparator(Path.GetFullPath(baseDir)) + Path.DirectorySeparatorChar;
    string full = Path.GetFullPath(Path.Combine(baseDir, relative));
    if (!full.StartsWith(root, StringComparison.OrdinalIgnoreCase) || !File.Exists(full))
    {
        return false;
    }

    string extension = Path.GetExtension(full);
    contentType = extension switch
    {
        ".js" => "text/javascript; charset=utf-8",
        ".fbx" => "application/octet-stream",
        ".png" => "image/png",
        _ => "application/octet-stream",
    };
    if (extension is not (".js" or ".fbx" or ".png"))
    {
        return false;
    }

    bytes = File.ReadAllBytes(full);
    return true;
}

static void WriteResponse(NetworkStream stream, string status, string contentType, byte[] body)
{
    string headers =
        $"HTTP/1.1 {status}\r\n" +
        $"Content-Type: {contentType}\r\n" +
        $"Content-Length: {body.Length}\r\n" +
        "Cache-Control: no-store\r\n" +
        "Connection: close\r\n\r\n";
    byte[] headerBytes = Encoding.ASCII.GetBytes(headers);
    stream.Write(headerBytes, 0, headerBytes.Length);
    stream.Write(body, 0, body.Length);
    stream.Flush();
}
