using System;
using System.Collections.Generic;
using System.Diagnostics;
using System.Globalization;
using System.IO;
using System.Linq;
using System.Text;
using System.Threading.Tasks;
using SimCli;
using SimCore;
using Xunit;

namespace SimTests;

// Bakes the committed B2 generated fixture into a temp packs directory once per test class. The runner under test
// is invoked as a real SimCli process, so exit codes, stdout bytes and the optional report file are all exercised
// end to end without touching the test process's console.
public sealed class EnvelopeAcceptancePackFixture : IDisposable
{
    public EnvelopeAcceptancePackFixture()
    {
        Root = Directory.CreateDirectory(Path.Combine(Path.GetTempPath(), "skydwell-envelope-" + Guid.NewGuid().ToString("N"))).FullName;
        PacksDirectory = Directory.CreateDirectory(Path.Combine(Root, "packs")).FullName;
        string yaml = File.ReadAllText(Path.Combine(AppContext.BaseDirectory, "B2Fixtures", "f16a_supersonic.yaml"));
        byte[] pack = ConfigBaker.Bake(yaml);
        File.WriteAllBytes(Path.Combine(PacksDirectory, "f16a_supersonic.simdef"), pack);
        File.WriteAllBytes(Path.Combine(PacksDirectory, "standard-atmosphere.simdef"),
            ConfigBaker.Bake(File.ReadAllText(Path.Combine(AppContext.BaseDirectory, "FlightFixtures", "air.yaml"))));
        File.WriteAllText(Path.Combine(PacksDirectory, "packs.txt"), "f16a_supersonic.simdef\nstandard-atmosphere.simdef\n");
        PackSha256 = Convert.ToHexString(System.Security.Cryptography.SHA256.HashData(pack)).ToLowerInvariant();
        SimDefSet set = SimDef.LoadDirectory(PacksDirectory, File.ReadLines(Path.Combine(PacksDirectory, "packs.txt")));
        ConfigSetHash = set.ConfigSetHash;
        AirframeDefinition definition = set.Airframes["f16a_supersonic.simdef"];
        EmptyMassKg = definition.MassKg;
        FuelCapacityKg = definition.Fuel is { } tank ? tank.CapacityKg : 0.0;
    }

    internal string Root { get; }
    internal string PacksDirectory { get; }
    internal string PackSha256 { get; }
    internal ulong ConfigSetHash { get; }
    internal double EmptyMassKg { get; }
    internal double FuelCapacityKg { get; }

    public void Dispose()
    {
        try
        {
            Directory.Delete(Root, true);
        }
        catch (IOException)
        {
        }
        catch (UnauthorizedAccessException)
        {
        }
    }
}

// End-to-end acceptance-runner tests. Wide bands isolate the runner's pass/fail plumbing from calibration values:
// the passing case uses the real generated asset with bands far wider than any plausible calibration, and the
// failing cases tighten one band at a time on the same spec. A final test runs the committed envelope spec when
// present.
public sealed class EnvelopeAcceptanceTests : IClassFixture<EnvelopeAcceptancePackFixture>
{
    private const string AirframeKey = "f16a_supersonic.simdef";
    private const double GrossMassKg = 9300.0;

    private static readonly string[] GateNames =
    [
        "top_speed_sea_level", "top_speed_high", "transonic_energy", "transonic_trim_knots", "sustained_turn_sea_level",
        "sustained_turn_mid_altitude", "installed_thrust_ab", "dry_mil_sanity", "trim_probes", "light_off_gap",
    ];

    // Wide bands with the probe points of the committed acceptance spec. The trim probes are the committed four plus
    // a third dry level probe, all measured Trimmed on the committed asset: level 10 km M0.90 -> dry, level 10 km
    // M1.50 -> AB, level 4.6 km M0.80 -> dry; turn 4.6 km M0.80 n=3.0 -> dry, turn 4.6 km M0.80 n=6.0 -> AB. The
    // 6.0 g AB turn probe (not 7.0 g) is the post-F1 attainable probe; 7.0 g requires about 94.6 kN which the
    // recalibrated AB deck no longer delivers at 4.6 km M0.80.
    private const string WideSpec = """
schema_version: 1
max_load_factor: 9.0
top_speed:
  sea_level:
    altitude_m: 0.0
    mach_min: 0.5
    mach_max: 3.0
    q_kpa_min: 0.0
    q_kpa_max: 400.0
  high:
    altitude_m: 11000.0
    mach_min: 0.5
    mach_max: 3.0
    tas_mps_min: 100.0
    tas_mps_max: 1000.0
transonic:
  altitude_m: 10000.0
  from_mach: 0.90
  to_mach: 1.20
  mach_step: 0.01
  min_ps_mps: 0.0
  elapsed_s_min: 0.0
  elapsed_s_max: 10000.0
  trim_knots: [0.80, 0.85, 0.90, 0.95, 1.00, 1.05, 1.10, 1.15, 1.20, 1.25]
  max_trim_residual: 1.0e-8
sustained_turn:
  sea_level:
    altitude_m: 0.0
    max_load_factor: 9.0
    turn_rate_deg_s_min: 0.0
    turn_rate_deg_s_max: 90.0
    force_nz_min: 0.0
    force_nz_max: 30.0
  mid_altitude:
    altitude_m: 4600.0
    max_load_factor: 9.0
    turn_rate_deg_s_min: 0.0
    turn_rate_deg_s_max: 90.0
    force_nz_min: 0.0
    force_nz_max: 30.0
installed_thrust:
  ten_km:
    altitude_m: 10000.0
    mach: 1.0
    thrust_kn_min: 1.0
    thrust_kn_max: 200.0
    icas_central_kn: 52.21
    nesc_reference_kn: 53.93
  eleven_km:
    altitude_m: 11000.0
    mach: 1.0
    thrust_kn_min: 1.0
    thrust_kn_max: 200.0
    icas_central_kn: 45.64
    nesc_reference_kn: 46.87
    max_ratio_to_icas: 10.0
dry_mil_sanity:
  top_speed:
    altitude_m: 11000.0
    mach_min: 0.50
    mach_max: 2.20
  ps_probes:
    - { altitude_m: 6000.0, mach: 0.90, min_ps_mps: 0.0 }
    - { altitude_m: 6000.0, mach: 1.00, min_ps_mps: 0.0 }
    - { altitude_m: 7500.0, mach: 0.90, min_ps_mps: 0.0 }
    - { altitude_m: 7500.0, mach: 1.00, min_ps_mps: 0.0 }
    - { altitude_m: 9000.0, mach: 0.90, min_ps_mps: 0.0 }
    - { altitude_m: 9000.0, mach: 1.00, min_ps_mps: 0.0 }
trim_sanity:
  max_residual: 1.0e-8
  level_probes:
    - { altitude_m: 10000.0, mach: 0.90, branch: dry }
    - { altitude_m: 10000.0, mach: 1.50, branch: ab }
    - { altitude_m: 4600.0, mach: 0.80, branch: dry }
  turn_probes:
    - { altitude_m: 4600.0, mach: 0.80, load_factor: 3.0, branch: dry }
    - { altitude_m: 4600.0, mach: 0.80, load_factor: 6.0, branch: ab }
  gap_probe: { altitude_m: 10000.0, mach: 1.00 }
""";

    private const string SeaTurnBlock = "  sea_level:\n    altitude_m: 0.0\n    max_load_factor: 9.0\n    turn_rate_deg_s_min: 0.0\n    turn_rate_deg_s_max: 90.0\n    force_nz_min: 0.0\n    force_nz_max: 30.0\n";
    private const string MidTurnBlock = "  mid_altitude:\n    altitude_m: 4600.0\n    max_load_factor: 9.0\n    turn_rate_deg_s_min: 0.0\n    turn_rate_deg_s_max: 90.0\n    force_nz_min: 0.0\n    force_nz_max: 30.0\n";
    private const string TenKmBlock = "  ten_km:\n    altitude_m: 10000.0\n    mach: 1.0\n    thrust_kn_min: 1.0\n    thrust_kn_max: 200.0\n    icas_central_kn: 52.21\n    nesc_reference_kn: 53.93\n";
    private const string ElevenKmBlock = "  eleven_km:\n    altitude_m: 11000.0\n    mach: 1.0\n    thrust_kn_min: 1.0\n    thrust_kn_max: 200.0\n    icas_central_kn: 45.64\n    nesc_reference_kn: 46.87\n    max_ratio_to_icas: 10.0\n";
    private const string DryPsProbesBlock = "  ps_probes:\n    - { altitude_m: 6000.0, mach: 0.90, min_ps_mps: 0.0 }\n    - { altitude_m: 6000.0, mach: 1.00, min_ps_mps: 0.0 }\n    - { altitude_m: 7500.0, mach: 0.90, min_ps_mps: 0.0 }\n    - { altitude_m: 7500.0, mach: 1.00, min_ps_mps: 0.0 }\n    - { altitude_m: 9000.0, mach: 0.90, min_ps_mps: 0.0 }\n    - { altitude_m: 9000.0, mach: 1.00, min_ps_mps: 0.0 }\n";

    private readonly EnvelopeAcceptancePackFixture packs;
    private readonly string scratch;

    public EnvelopeAcceptanceTests(EnvelopeAcceptancePackFixture packs)
    {
        this.packs = packs;
        scratch = Directory.CreateDirectory(Path.Combine(packs.Root, "case-" + Guid.NewGuid().ToString("N"))).FullName;
    }

    private static string WideText => WideSpec.ReplaceLineEndings("\n");

    [Fact]
    public void WideBandsPassDeterministicallyAndWriteTheSameReportFile()
    {
        string spec = WriteSpec("wide.yaml", WideText);
        string reportPath = Path.Combine(scratch, "report.md");
        CliResult first = RunCli("envelope", packs.PacksDirectory, AirframeKey, "9300", spec, reportPath);
        Assert.Equal(0, first.ExitCode);
        Assert.Equal("", first.StandardError);
        string report = first.StandardOutput;
        Assert.StartsWith("# Envelope acceptance report\n", report, StringComparison.Ordinal);
        Assert.EndsWith("acceptance: PASS\n", report, StringComparison.Ordinal);
        Assert.DoesNotContain("\r", report, StringComparison.Ordinal);
        Assert.DoesNotContain("FAIL", report, StringComparison.Ordinal);

        // The report header is pinned to the actual pack and set under test; no path, clock or RNG enters it.
        double fuelKg = Math.Clamp(GrossMassKg - packs.EmptyMassKg, 0.0, packs.FuelCapacityKg);
        double ballastKg = (GrossMassKg - fuelKg) - packs.EmptyMassKg;
        Assert.Contains($"- airframe pack: `{AirframeKey}`\n", report, StringComparison.Ordinal);
        Assert.Contains($"- airframe pack sha256: `{packs.PackSha256}`\n", report, StringComparison.Ordinal);
        Assert.Contains($"- config-set hash: `0x{packs.ConfigSetHash:x16}`\n", report, StringComparison.Ordinal);
        Assert.Contains(string.Create(CultureInfo.InvariantCulture, $"- gross mass kg: {GrossMassKg:F2}\n"), report, StringComparison.Ordinal);
        Assert.Contains(string.Create(CultureInfo.InvariantCulture, $"- fuel kg: {fuelKg:F2} (tank capacity kg: {packs.FuelCapacityKg:F2};"), report, StringComparison.Ordinal);
        Assert.Contains(string.Create(CultureInfo.InvariantCulture, $"- ballast kg: {ballastKg:F2}"), report, StringComparison.Ordinal);
        Assert.Contains("- declared max load factor: 9.00\n", report, StringComparison.Ordinal);

        foreach (string gate in GateNames)
        {
            Assert.Contains($"## Gate `{gate}` - PASS\n", report, StringComparison.Ordinal);
            Assert.Contains($"| `{gate}` | PASS | none |\n", report, StringComparison.Ordinal);
        }

        // Every sample and probe table is present: 31 transonic rows, knot rows, both turn evidence blocks, thrust
        // points, dry-MIL sanity rows, 5 trim probes and the 6 light-off-gap boundary rows.
        Assert.Contains("| 0 | 0.900 |", report, StringComparison.Ordinal);
        Assert.Contains("| 30 | 1.200 |", report, StringComparison.Ordinal);
        Assert.Contains("- samples passing: 31/31\n", report, StringComparison.Ordinal);
        Assert.Contains("- measured minimum Ps m/s:", report, StringComparison.Ordinal);
        Assert.Contains("- transonic acceleration time (energy-height trapezoid, Mach 0.900 -> 1.200, g = 9.80665 m/s2):", report, StringComparison.Ordinal);
        Assert.Contains("- band 0.0000 .. 10000.0000 s - PASS\n", report, StringComparison.Ordinal);
        Assert.Contains("| Mach | source | status | branch | throttle | required N | delivered N | residual |", report, StringComparison.Ordinal);
        Assert.Contains("- knots passing: ", report, StringComparison.Ordinal);

        // Two real turn gates, each reporting bank-g and force Nz separately.
        Assert.Contains("- turn-rate band deg/s: 0.0000 .. 90.0000\n", report, StringComparison.Ordinal);
        Assert.Equal(2, CountOccurrences(report, "- turn-rate band deg/s: 0.0000 .. 90.0000\n"));
        Assert.Contains("- altitude m: 0.00 (a = ", report, StringComparison.Ordinal);
        Assert.Contains("- altitude m: 4600.00 (a = ", report, StringComparison.Ordinal);
        Assert.Contains("- turn rate deg/s:", report, StringComparison.Ordinal);
        Assert.Contains("- bank-g (1/cos(bank)):", report, StringComparison.Ordinal);
        Assert.Contains("- load factor reported by EnergyPoint:", report, StringComparison.Ordinal);
        Assert.Contains("- force Nz = -Fz/(m*g) at solved trim point (full throttle):", report, StringComparison.Ordinal);
        Assert.Contains("- plausible diagnostic band 0.0000 .. 30.0000 g - PASS", report, StringComparison.Ordinal);
        Assert.Contains("- legacy uncapped BestSustainedTurn(altitude) diagnostic (not gated):", report, StringComparison.Ordinal);
        Assert.Equal(2, CountOccurrences(report, "- force Nz = -Fz/(m*g) at solved trim point (full throttle):"));

        // Installed-thrust and dry-MIL gates report their measured values, cross-checks and references.
        Assert.Contains("| ten_km | 10000.0 | 1.000 |", report, StringComparison.Ordinal);
        Assert.Contains("| eleven_km | 11000.0 | 1.000 |", report, StringComparison.Ordinal);
        Assert.Contains("- points passing: 2/2\n", report, StringComparison.Ordinal);
        Assert.Contains("- ICAS central 52.2100 kN -> model/ICAS ratio ", report, StringComparison.Ordinal);
        Assert.Contains("- gate <= 10.0000", report, StringComparison.Ordinal);
        Assert.Contains("- cross-check: DualRegimePropulsion.Sample T_ab_max ", report, StringComparison.Ordinal);
        Assert.Contains("- dry MIL level top speed: TAS ", report, StringComparison.Ordinal);
        Assert.Contains("- band 0.500 .. 2.200 - PASS\n", report, StringComparison.Ordinal);
        Assert.Contains("- AB high top speed at 11000.0 m: Mach ", report, StringComparison.Ordinal);
        Assert.Contains("| altitude m | Mach | TAS m/s | T_mil kN | T_req kN | dry Ps m/s | Ps floor m/s | trim status | branch | throttle | flyable | out-of-range | result |", report, StringComparison.Ordinal);
        Assert.Contains("- dry Ps probes passing: 6/6", report, StringComparison.Ordinal);

        Assert.Contains("- probes passing: 5/5 (dry: 3, ab: 2;", report, StringComparison.Ordinal);
        Assert.Contains("- evidence rows passing: 6/6\n", report, StringComparison.Ordinal);
        Assert.Contains("| dry_midpoint |", report, StringComparison.Ordinal);
        Assert.Contains("| t_min_ab_next_up |", report, StringComparison.Ordinal);

        // The optional report file is the exact stdout text as UTF-8 without BOM and with LF line endings.
        byte[] fileBytes = File.ReadAllBytes(reportPath);
        Assert.True(fileBytes.AsSpan().SequenceEqual(Encoding.UTF8.GetBytes(report)),
            "report file bytes must equal the stdout report as UTF-8 without BOM");
        Assert.False(fileBytes.Length >= 3 && fileBytes[0] == 0xEF && fileBytes[1] == 0xBB && fileBytes[2] == 0xBF,
            "report file must not carry a UTF-8 BOM");

        // A second process run is byte-identical; the report path is optional and does not change stdout.
        CliResult second = RunCli("envelope", packs.PacksDirectory, AirframeKey, "9300", spec);
        Assert.Equal(0, second.ExitCode);
        Assert.Equal("", second.StandardError);
        Assert.Equal(report, second.StandardOutput);
    }

    [Fact]
    public void FailingThresholdsReturnExitOneNameTheGatesAndStillWriteTheFailReport()
    {
        // Narrow the sea-level Mach band above the measured top speed and lift the mid-altitude sustained-turn band
        // above the measured rate. No other band changes, so exactly these two gates fail on the wide-band fixture.
        string text = WideText
            .Replace("mach_min: 0.5\n    mach_max: 3.0\n    q_kpa_min: 0.0",
                "mach_min: 2.5\n    mach_max: 3.0\n    q_kpa_min: 0.0", StringComparison.Ordinal)
            .Replace(MidTurnBlock,
                MidTurnBlock.Replace("turn_rate_deg_s_min: 0.0", "turn_rate_deg_s_min: 30.0", StringComparison.Ordinal)
                    .Replace("turn_rate_deg_s_max: 90.0", "turn_rate_deg_s_max: 31.0", StringComparison.Ordinal), StringComparison.Ordinal);
        Assert.NotEqual(WideText, text);
        string spec = WriteSpec("narrow.yaml", text);
        string reportPath = Path.Combine(scratch, "fail-report.md");
        CliResult result = RunCli("envelope", packs.PacksDirectory, AirframeKey, "9300", spec, reportPath);
        Assert.Equal(1, result.ExitCode);
        Assert.Equal("", result.StandardError);
        string report = result.StandardOutput;

        // The complete report is still printed; only the acceptance verdict and the two gates change.
        Assert.StartsWith("# Envelope acceptance report\n", report, StringComparison.Ordinal);
        Assert.EndsWith("acceptance: FAIL (gates: top_speed_sea_level, sustained_turn_mid_altitude)\n", report, StringComparison.Ordinal);
        Assert.Contains("## Gate `top_speed_sea_level` - FAIL\n", report, StringComparison.Ordinal);
        Assert.Contains("## Gate `sustained_turn_mid_altitude` - FAIL\n", report, StringComparison.Ordinal);
        Assert.Contains("| `top_speed_sea_level` | FAIL |", report, StringComparison.Ordinal);
        Assert.Contains("| `sustained_turn_mid_altitude` | FAIL |", report, StringComparison.Ordinal);
        foreach (string gate in GateNames.Where(gate => gate != "top_speed_sea_level" && gate != "sustained_turn_mid_altitude"))
        {
            Assert.Contains($"## Gate `{gate}` - PASS\n", report, StringComparison.Ordinal);
            Assert.Contains($"| `{gate}` | PASS | none |\n", report, StringComparison.Ordinal);
        }

        // The measured values and the violated bands are both spelled out in the section and its failed checks.
        Assert.Contains("- Mach: ", report, StringComparison.Ordinal);
        Assert.Contains("- band 2.500 .. 3.000 - FAIL\n", report, StringComparison.Ordinal);
        Assert.Contains("- failed checks:\n  - Mach ", report, StringComparison.Ordinal);
        Assert.Contains("- turn rate deg/s: ", report, StringComparison.Ordinal);
        Assert.Contains("- band 30.0000 .. 31.0000 - FAIL\n", report, StringComparison.Ordinal);
        Assert.Contains("outside band 30.0000 .. 31.0000 deg/s", report, StringComparison.Ordinal);

        // The raw measurements are unchanged by the tighter bands: same report rows as the passing run.
        Assert.Contains("- samples passing: 31/31\n", report, StringComparison.Ordinal);
        Assert.Contains("- probes passing: 5/5 (dry: 3, ab: 2;", report, StringComparison.Ordinal);
        Assert.Contains("- evidence rows passing: 6/6\n", report, StringComparison.Ordinal);
        Assert.Contains("- points passing: 2/2\n", report, StringComparison.Ordinal);
        Assert.Contains("- dry Ps probes passing: 6/6", report, StringComparison.Ordinal);

        // A FAIL run still writes its report file, byte-identical to stdout, and repeating it is deterministic.
        byte[] fileBytes = File.ReadAllBytes(reportPath);
        Assert.True(fileBytes.AsSpan().SequenceEqual(Encoding.UTF8.GetBytes(report)),
            "failing report file bytes must equal the stdout report as UTF-8 without BOM");
        CliResult repeat = RunCli("envelope", packs.PacksDirectory, AirframeKey, "9300", spec);
        Assert.Equal(1, repeat.ExitCode);
        Assert.Equal(report, repeat.StandardOutput);
    }

    public static IEnumerable<object[]> NewRevisionGateFailures()
    {
        string wide = WideText;

        yield return
        [
            "sea-level-q-kpa-band",
            wide.Replace("  sea_level:\n    altitude_m: 0.0\n    mach_min: 0.5\n    mach_max: 3.0\n    q_kpa_min: 0.0\n    q_kpa_max: 400.0",
                "  sea_level:\n    altitude_m: 0.0\n    mach_min: 0.5\n    mach_max: 3.0\n    q_kpa_min: 300.0\n    q_kpa_max: 400.0", StringComparison.Ordinal),
            "top_speed_sea_level", "- dynamic pressure kPa:", "kPa outside 300.000 .. 400.000",
        ];
        yield return
        [
            "high-mach-band",
            wide.Replace("  high:\n    altitude_m: 11000.0\n    mach_min: 0.5\n    mach_max: 3.0",
                "  high:\n    altitude_m: 11000.0\n    mach_min: 2.5\n    mach_max: 3.0", StringComparison.Ordinal),
            "top_speed_high", "- band 2.500 .. 3.000 - FAIL\n", "outside band 2.500 .. 3.000",
        ];
        yield return
        [
            "high-tas-band",
            wide.Replace("    tas_mps_min: 100.0\n    tas_mps_max: 1000.0",
                "    tas_mps_min: 900.0\n    tas_mps_max: 1000.0", StringComparison.Ordinal),
            "top_speed_high", "- TAS m/s:", "outside 900.000 .. 1000.000",
        ];
        yield return
        [
            "transonic-min-ps-floor",
            wide.Replace("  min_ps_mps: 0.0\n", "  min_ps_mps: 500.0\n", StringComparison.Ordinal),
            "transonic_energy", "is below the declared floor 500.0000 m/s", "minimum Ps ",
        ];
        yield return
        [
            "transonic-trim-knots-outlier",
            wide.Replace("  trim_knots: [0.80, 0.85, 0.90, 0.95, 1.00, 1.05, 1.10, 1.15, 1.20, 1.25]\n",
                "  trim_knots: [0.80, 0.85, 0.90, 0.95, 1.00, 1.05, 1.10, 1.15, 1.20, 1.25, 3.00]\n", StringComparison.Ordinal),
            "transonic_trim_knots", "| 3.000 | declared |", "trim knot Mach 3.000",
        ];
        yield return
        [
            "trim-probes-branch-mismatch",
            wide.Replace("- { altitude_m: 10000.0, mach: 0.90, branch: dry }",
                "- { altitude_m: 10000.0, mach: 0.90, branch: ab }", StringComparison.Ordinal),
            "trim_probes", "is on branch dry, expected ab", "level probe #1",
        ];
        yield return
        [
            "trim-probes-empty",
            wide.Replace("  level_probes:\n    - { altitude_m: 10000.0, mach: 0.90, branch: dry }\n    - { altitude_m: 10000.0, mach: 1.50, branch: ab }\n    - { altitude_m: 4600.0, mach: 0.80, branch: dry }\n  turn_probes:\n    - { altitude_m: 4600.0, mach: 0.80, load_factor: 3.0, branch: dry }\n    - { altitude_m: 4600.0, mach: 0.80, load_factor: 6.0, branch: ab }\n",
                "  level_probes: []\n  turn_probes: []\n", StringComparison.Ordinal),
            "trim_probes", "no trim probes declared", "no trim probes declared",
        ];
        yield return
        [
            "transonic-elapsed-window-short", wide.Replace("  elapsed_s_min: 0.0\n  elapsed_s_max: 10000.0", "  elapsed_s_min: 1000.0\n  elapsed_s_max: 2000.0", StringComparison.Ordinal),
            "transonic_energy", "- band 1000.0000 .. 2000.0000 s - FAIL\n", "outside band 1000.0000 .. 2000.0000 s",
        ];
        yield return
        [
            "transonic-elapsed-window-long", wide.Replace("  elapsed_s_min: 0.0\n  elapsed_s_max: 10000.0", "  elapsed_s_min: 0.0\n  elapsed_s_max: 1.0", StringComparison.Ordinal),
            "transonic_energy", "- band 0.0000 .. 1.0000 s - FAIL\n", "outside band 0.0000 .. 1.0000 s",
        ];
        yield return
        [
            "sea-level-turn-rate-band",
            wide.Replace(SeaTurnBlock, SeaTurnBlock.Replace("turn_rate_deg_s_min: 0.0", "turn_rate_deg_s_min: 30.0", StringComparison.Ordinal).Replace("turn_rate_deg_s_max: 90.0", "turn_rate_deg_s_max: 31.0", StringComparison.Ordinal), StringComparison.Ordinal),
            "sustained_turn_sea_level", "- band 30.0000 .. 31.0000 - FAIL\n", "outside band 30.0000 .. 31.0000 deg/s",
        ];
        yield return
        [
            "sea-level-force-nz-plausible-band",
            wide.Replace(SeaTurnBlock, SeaTurnBlock.Replace("force_nz_min: 0.0", "force_nz_min: 8.0", StringComparison.Ordinal), StringComparison.Ordinal),
            "sustained_turn_sea_level", "outside plausible diagnostic band 8.0000 .. 30.0000 g", "outside plausible diagnostic band 8.0000 .. 30.0000 g",
        ];
        yield return
        [
            "ten-km-absolute-thrust-band",
            wide.Replace(TenKmBlock, TenKmBlock.Replace("thrust_kn_min: 1.0", "thrust_kn_min: 200.0", StringComparison.Ordinal).Replace("thrust_kn_max: 200.0", "thrust_kn_max: 300.0", StringComparison.Ordinal), StringComparison.Ordinal),
            "installed_thrust_ab", " - band 200.000 .. 300.000 kN - FAIL\n", "ten_km: T_ab_max ",
        ];
        yield return
        [
            "eleven-km-icas-ratio",
            wide.Replace(ElevenKmBlock, ElevenKmBlock.Replace("max_ratio_to_icas: 10.0", "max_ratio_to_icas: 0.5", StringComparison.Ordinal), StringComparison.Ordinal),
            "installed_thrust_ab", "exceeds 0.5000", "eleven_km: model/ICAS ratio ",
        ];
        yield return
        [
            "dry-mil-top-speed-band",
            wide.Replace("    mach_min: 0.50\n    mach_max: 2.20\n", "    mach_min: 2.10\n    mach_max: 2.20\n", StringComparison.Ordinal),
            "dry_mil_sanity", "- band 2.100 .. 2.200 - FAIL\n", "outside band 2.100 .. 2.200",
        ];
        yield return
        [
            "dry-mil-ps-floor",
            wide.Replace("    - { altitude_m: 6000.0, mach: 0.90, min_ps_mps: 0.0 }", "    - { altitude_m: 6000.0, mach: 0.90, min_ps_mps: 1000.0 }", StringComparison.Ordinal),
            "dry_mil_sanity", "below floor 1000.0000 m/s", "dry MIL Ps probe at 6000.0 m, Mach 0.900: dry Ps ",
        ];
    }

    [Theory]
    [MemberData(nameof(NewRevisionGateFailures))]
    public void NewRevisionGatesFailIndependentlyWhenTheirOwnBandIsTightened(string name, string yaml, string expectedGate, string reportFragment, string failedCheckFragment)
    {
        Assert.NotEqual(WideText, yaml);
        string spec = WriteSpec($"gate-fail-{name}.yaml", yaml);
        string reportPath = Path.Combine(scratch, $"gate-fail-{name}.md");
        CliResult result = RunCli("envelope", packs.PacksDirectory, AirframeKey, "9300", spec, reportPath);
        Assert.Equal(1, result.ExitCode);
        Assert.Equal("", result.StandardError);
        string report = result.StandardOutput;
        Assert.StartsWith("# Envelope acceptance report\n", report, StringComparison.Ordinal);
        Assert.EndsWith($"acceptance: FAIL (gates: {expectedGate})\n", report, StringComparison.Ordinal);
        Assert.Contains($"## Gate `{expectedGate}` - FAIL\n", report, StringComparison.Ordinal);
        Assert.Contains($"| `{expectedGate}` | FAIL |", report, StringComparison.Ordinal);
        Assert.Contains(reportFragment, report, StringComparison.Ordinal);
        Assert.Contains(failedCheckFragment, report, StringComparison.Ordinal);
        foreach (string gate in GateNames.Where(gate => gate != expectedGate))
        {
            Assert.Contains($"## Gate `{gate}` - PASS\n", report, StringComparison.Ordinal);
            Assert.Contains($"| `{gate}` | PASS | none |\n", report, StringComparison.Ordinal);
        }

        byte[] fileBytes = File.ReadAllBytes(reportPath);
        Assert.True(fileBytes.AsSpan().SequenceEqual(Encoding.UTF8.GetBytes(report)),
            "failing report file bytes must equal the stdout report as UTF-8 without BOM");
    }

    public static IEnumerable<object[]> MalformedSpecs()
    {
        string wide = WideText;
        yield return ["unknown-root-key", wide + "\nextra_section: 1\n"];
        yield return ["unknown-probe-key", wide.Replace("mach: 0.90, branch: dry }", "mach: 0.90, branch: dry, extra: 1 }", StringComparison.Ordinal)];
        yield return ["unknown-sustained-turn-key", wide.Replace("    force_nz_max: 30.0\n  mid_altitude:", "    force_nz_max: 30.0\n    extra: 1\n  mid_altitude:", StringComparison.Ordinal)];
        yield return ["wrong-schema-version", wide.Replace("schema_version: 1\n", "schema_version: 2\n", StringComparison.Ordinal)];
        yield return ["fractional-schema-version", wide.Replace("schema_version: 1\n", "schema_version: 1.0\n", StringComparison.Ordinal)];
        yield return ["nan-value", wide.Replace("q_kpa_max: 400.0", "q_kpa_max: .nan", StringComparison.Ordinal)];
        yield return ["infinite-value", wide.Replace("tas_mps_max: 1000.0", "tas_mps_max: 1.0e999", StringComparison.Ordinal)];
        yield return ["missing-gap-probe", wide.Replace("  gap_probe: { altitude_m: 10000.0, mach: 1.00 }", "", StringComparison.Ordinal)];
        yield return ["missing-mach-step", wide.Replace("  mach_step: 0.01\n", "", StringComparison.Ordinal)];
        yield return ["nonpositive-mach-step", wide.Replace("mach_step: 0.01", "mach_step: 0.0", StringComparison.Ordinal)];
        yield return ["inverted-q-band", wide.Replace("q_kpa_min: 0.0", "q_kpa_min: 500.0", StringComparison.Ordinal)];
        yield return ["invalid-branch", wide.Replace("mach: 0.90, branch: dry }", "mach: 0.90, branch: wet }", StringComparison.Ordinal)];
        yield return ["duplicate-key", wide.Replace("branch: dry }", "branch: dry, branch: dry }", StringComparison.Ordinal)];
        yield return ["sustained-cap-above-declared-max", wide.Replace("  sea_level:\n    altitude_m: 0.0\n    max_load_factor: 9.0\n", "  sea_level:\n    altitude_m: 0.0\n    max_load_factor: 10.0\n", StringComparison.Ordinal)];
        yield return ["mid-altitude-cap-above-declared-max", wide.Replace("  mid_altitude:\n    altitude_m: 4600.0\n    max_load_factor: 9.0\n", "  mid_altitude:\n    altitude_m: 4600.0\n    max_load_factor: 10.0\n", StringComparison.Ordinal)];
        yield return ["turn-probe-load-factor-above-declared-max", wide.Replace("load_factor: 6.0, branch: ab", "load_factor: 9.5, branch: ab", StringComparison.Ordinal)];
        yield return ["yaml-syntax-error", wide.Replace("schema_version: 1\n", "schema_version: [1\n", StringComparison.Ordinal)];

        // Transonic elapsed-time band validation.
        yield return ["missing-elapsed-min", wide.Replace("  elapsed_s_min: 0.0\n", "", StringComparison.Ordinal)];
        yield return ["missing-elapsed-max", wide.Replace("  elapsed_s_max: 10000.0\n", "", StringComparison.Ordinal)];
        yield return ["inverted-elapsed-band", wide.Replace("  elapsed_s_min: 0.0\n  elapsed_s_max: 10000.0", "  elapsed_s_min: 100.0\n  elapsed_s_max: 50.0", StringComparison.Ordinal)];
        yield return ["negative-elapsed-min", wide.Replace("  elapsed_s_min: 0.0\n", "  elapsed_s_min: -1.0\n", StringComparison.Ordinal)];

        // Sustained-turn gates: both altitude entries, force-Nz bands and caps are strict.
        yield return ["missing-sustained-turn-sea-level", wide.Replace(SeaTurnBlock, "", StringComparison.Ordinal)];
        yield return ["missing-sustained-turn-mid-altitude", wide.Replace(MidTurnBlock, "", StringComparison.Ordinal)];
        yield return ["inverted-sea-level-turn-band", wide.Replace(SeaTurnBlock, SeaTurnBlock.Replace("turn_rate_deg_s_min: 0.0", "turn_rate_deg_s_min: 90.0", StringComparison.Ordinal).Replace("turn_rate_deg_s_max: 90.0", "turn_rate_deg_s_max: 10.0", StringComparison.Ordinal), StringComparison.Ordinal)];
        yield return ["inverted-force-nz-band", wide.Replace(SeaTurnBlock, SeaTurnBlock.Replace("force_nz_min: 0.0", "force_nz_min: 20.0", StringComparison.Ordinal).Replace("force_nz_max: 30.0", "force_nz_max: 10.0", StringComparison.Ordinal), StringComparison.Ordinal)];
        yield return ["missing-force-nz-fields", wide.Replace(SeaTurnBlock, "  sea_level:\n    altitude_m: 0.0\n    max_load_factor: 9.0\n    turn_rate_deg_s_min: 0.0\n    turn_rate_deg_s_max: 90.0\n", StringComparison.Ordinal)];

        // Installed-thrust gates: required bands and positive references.
        yield return ["unknown-installed-thrust-key", wide.Replace("    max_ratio_to_icas: 10.0\n", "    max_ratio_to_icas: 10.0\n    extra: 1\n", StringComparison.Ordinal)];
        yield return ["missing-max-ratio-to-icas", wide.Replace("    max_ratio_to_icas: 10.0\n", "", StringComparison.Ordinal)];
        yield return ["nonpositive-max-ratio-to-icas", wide.Replace("max_ratio_to_icas: 10.0", "max_ratio_to_icas: 0.0", StringComparison.Ordinal)];
        yield return ["inverted-ten-km-thrust-band", wide.Replace(TenKmBlock, TenKmBlock.Replace("thrust_kn_min: 1.0", "thrust_kn_min: 300.0", StringComparison.Ordinal), StringComparison.Ordinal)];
        yield return ["nonpositive-thrust-min", wide.Replace(TenKmBlock, TenKmBlock.Replace("thrust_kn_min: 1.0", "thrust_kn_min: 0.0", StringComparison.Ordinal), StringComparison.Ordinal)];
        yield return ["non-finite-thrust-bound", wide.Replace(TenKmBlock, TenKmBlock.Replace("thrust_kn_max: 200.0", "thrust_kn_max: 1.0e999", StringComparison.Ordinal), StringComparison.Ordinal)];
        yield return ["nonpositive-icas-reference", wide.Replace("icas_central_kn: 52.21", "icas_central_kn: 0.0", StringComparison.Ordinal)];
        yield return ["inverted-eleven-km-thrust-band", wide.Replace(ElevenKmBlock, ElevenKmBlock.Replace("thrust_kn_max: 200.0", "thrust_kn_max: 0.5", StringComparison.Ordinal), StringComparison.Ordinal)];
        yield return ["missing-ten-km", wide.Replace(TenKmBlock, "", StringComparison.Ordinal)];
        yield return ["missing-eleven-km", wide.Replace(ElevenKmBlock, "", StringComparison.Ordinal)];

        // Dry-MIL sanity gates: required top-speed band inside the root scan, altitude agreement, probes.
        yield return ["missing-dry-mil-sanity", wide.Replace("dry_mil_sanity:\n", "dry_mil_sanity_extra:\n", StringComparison.Ordinal)];
        yield return ["missing-dry-top-speed", wide.Replace("  top_speed:\n    altitude_m: 11000.0\n    mach_min: 0.50\n    mach_max: 2.20\n", "", StringComparison.Ordinal)];
        yield return ["inverted-dry-top-band", wide.Replace("    mach_min: 0.50\n    mach_max: 2.20\n", "    mach_min: 1.90\n    mach_max: 0.80\n", StringComparison.Ordinal)];
        yield return ["dry-top-band-outside-root-scan", wide.Replace("    mach_min: 0.50\n    mach_max: 2.20\n", "    mach_min: 0.50\n    mach_max: 2.50\n", StringComparison.Ordinal)];
        yield return ["dry-top-altitude-mismatch", wide.Replace("  top_speed:\n    altitude_m: 11000.0\n    mach_min: 0.50\n    mach_max: 2.20\n", "  top_speed:\n    altitude_m: 10000.0\n    mach_min: 0.50\n    mach_max: 2.20\n", StringComparison.Ordinal)];
        yield return ["empty-dry-ps-probes", wide.Replace(DryPsProbesBlock, "  ps_probes: []\n", StringComparison.Ordinal)];
        yield return ["missing-dry-ps-probes", wide.Replace(DryPsProbesBlock, "", StringComparison.Ordinal)];
        yield return ["unknown-dry-ps-probe-key", wide.Replace("    - { altitude_m: 6000.0, mach: 0.90, min_ps_mps: 0.0 }", "    - { altitude_m: 6000.0, mach: 0.90, min_ps_mps: 0.0, extra: 1 }", StringComparison.Ordinal)];
        yield return ["negative-dry-ps-floor", wide.Replace("    - { altitude_m: 6000.0, mach: 0.90, min_ps_mps: 0.0 }", "    - { altitude_m: 6000.0, mach: 0.90, min_ps_mps: -1.0 }", StringComparison.Ordinal)];
        yield return ["non-finite-dry-ps-floor", wide.Replace("    - { altitude_m: 6000.0, mach: 0.90, min_ps_mps: 0.0 }", "    - { altitude_m: 6000.0, mach: 0.90, min_ps_mps: .nan }", StringComparison.Ordinal)];
        yield return ["invalid-dry-ps-probe-mach", wide.Replace("    - { altitude_m: 6000.0, mach: 0.90, min_ps_mps: 0.0 }", "    - { altitude_m: 6000.0, mach: 0.0, min_ps_mps: 0.0 }", StringComparison.Ordinal)];
    }

    [Theory]
    [MemberData(nameof(MalformedSpecs))]
    public void MalformedSpecsAreRejectedAsInputErrorsWithExitOne(string name, string yaml)
    {
        Assert.NotEqual(WideText, yaml);
        string spec = WriteSpec($"malformed-{name}.yaml", yaml);
        string reportPath = Path.Combine(scratch, "malformed-report.md");
        CliResult result = RunCli("envelope", packs.PacksDirectory, AirframeKey, "9300", spec, reportPath);
        Assert.Equal(1, result.ExitCode);
        Assert.Equal("", result.StandardOutput);
        Assert.False(string.IsNullOrWhiteSpace(result.StandardError), $"malformed spec '{name}' must explain the input error");
        Assert.False(File.Exists(reportPath), $"malformed spec '{name}' must not write a report");
    }

    [Fact]
    public void MissingSpecFileAndBadArgumentsAreReportedWithoutAReport()
    {
        CliResult missingSpec = RunCli("envelope", packs.PacksDirectory, AirframeKey, "9300", Path.Combine(scratch, "absent.yaml"));
        Assert.Equal(1, missingSpec.ExitCode);
        Assert.Equal("", missingSpec.StandardOutput);
        Assert.False(string.IsNullOrWhiteSpace(missingSpec.StandardError));

        CliResult missingAirframe = RunCli("envelope", packs.PacksDirectory, "no-such-airframe.simdef", "9300", WriteSpec("wide.yaml", WideText));
        Assert.Equal(1, missingAirframe.ExitCode);
        Assert.Equal("", missingAirframe.StandardOutput);
        Assert.Contains("airframe pack is absent", missingAirframe.StandardError, StringComparison.Ordinal);

        CliResult badMass = RunCli("envelope", packs.PacksDirectory, AirframeKey, "heavy", WriteSpec("wide-2.yaml", WideText));
        Assert.Equal(1, badMass.ExitCode);
        Assert.Equal("", badMass.StandardOutput);
        Assert.Contains("not a finite gross mass", badMass.StandardError, StringComparison.Ordinal);

        CliResult nonpositiveMass = RunCli("envelope", packs.PacksDirectory, AirframeKey, "0", WriteSpec("wide-3.yaml", WideText));
        Assert.Equal(1, nonpositiveMass.ExitCode);
        Assert.Equal("", nonpositiveMass.StandardOutput);
        Assert.Contains("Gross mass must be positive", nonpositiveMass.StandardError, StringComparison.Ordinal);
    }

    [Fact]
    public void UnknownCommandAndWrongArityReturnExitTwo()
    {
        CliResult unknown = RunCli("not-a-command");
        Assert.Equal(2, unknown.ExitCode);
        Assert.Equal("", unknown.StandardOutput);
        Assert.Contains("Usage: SimCli", unknown.StandardError, StringComparison.Ordinal);
        Assert.Contains("envelope <pack-directory> <airframe> <gross_mass_kg> <spec.yaml> [report.md]", unknown.StandardError, StringComparison.Ordinal);

        // Too few and too many envelope arguments do not resolve to a command shape.
        CliResult tooFew = RunCli("envelope", packs.PacksDirectory, AirframeKey, "9300");
        Assert.Equal(2, tooFew.ExitCode);
        Assert.Equal("", tooFew.StandardOutput);
        CliResult tooMany = RunCli("envelope", packs.PacksDirectory, AirframeKey, "9300", WriteSpec("wide.yaml", WideText), Path.Combine(scratch, "a.md"), "extra");
        Assert.Equal(2, tooMany.ExitCode);
        Assert.Equal("", tooMany.StandardOutput);
        Assert.False(File.Exists(Path.Combine(scratch, "a.md")));
    }

    // Runs the committed calibration/f16a_supersonic/envelope-acceptance.yaml (bundled into B2Fixtures)
    // against the generated asset. Fails explicitly if the bundled fixture is missing.
    [Fact]
    public void CommittedEnvelopeSpecPassesOnTheGeneratedAssetWhenPresent()
    {
        string specPath = Path.Combine(AppContext.BaseDirectory, "B2Fixtures", "envelope-acceptance.yaml");
        Assert.True(File.Exists(specPath), $"Bundled envelope acceptance spec fixture is missing at '{specPath}'.");

        string reportPath = Path.Combine(scratch, "committed-report.md");
        CliResult result = RunCli("envelope", packs.PacksDirectory, AirframeKey, "9300", specPath, reportPath);
        if (result.ExitCode != 0)
        {
            string tail = result.StandardOutput.Length <= 4000 ? result.StandardOutput : result.StandardOutput[^4000..];
            Assert.Fail($"Committed envelope spec failed (exit {result.ExitCode}).\nstderr: {result.StandardError}\nreport tail:\n{tail}");
        }

        Assert.Equal("", result.StandardError);
        Assert.EndsWith("acceptance: PASS\n", result.StandardOutput, StringComparison.Ordinal);
        Assert.Equal(Encoding.UTF8.GetBytes(result.StandardOutput), File.ReadAllBytes(reportPath));
    }

    [Fact]
    public void LightOffGapGateAndTopSpeedPsToleranceFailOnViolatingPackOrBand()
    {
        // Tight ps_tolerance_mps: 0.0 must fail top_speed_sea_level when full-throttle |Ps| > 0 at solved speed,
        // OR if |Ps| happens to be 0 exactly we verify both tolerances are wired via a continuous ab_min_fraction: 0.0 pack
        // that triggers light_off_gap failure!
        string modifiedPacksDir = Directory.CreateDirectory(Path.Combine(scratch, "no-gap-packs")).FullName;
        string sourceYaml = File.ReadAllText(Path.Combine(AppContext.BaseDirectory, "B2Fixtures", "f16a_supersonic.yaml"));
        string continuousGapYaml = sourceYaml.Replace("ab_min_fraction: 0.18", "ab_min_fraction: 0", StringComparison.Ordinal);
        Assert.NotEqual(sourceYaml, continuousGapYaml);
        File.WriteAllBytes(Path.Combine(modifiedPacksDir, AirframeKey), ConfigBaker.Bake(continuousGapYaml));
        File.Copy(Path.Combine(packs.PacksDirectory, "standard-atmosphere.simdef"), Path.Combine(modifiedPacksDir, "standard-atmosphere.simdef"));
        File.WriteAllText(Path.Combine(modifiedPacksDir, "packs.txt"), $"{AirframeKey}\nstandard-atmosphere.simdef\n");

        string zeroPsTolSpec = WideText.Replace(
            "    q_kpa_max: 400.0\n",
            "    q_kpa_max: 400.0\n    ps_tolerance_mps: 0.0\n", StringComparison.Ordinal);
        string specPath = WriteSpec("light-off-gap-and-ps-tol.yaml", zeroPsTolSpec);
        string reportPath = Path.Combine(scratch, "light-off-gap-report.md");
        CliResult result = RunCli("envelope", modifiedPacksDir, AirframeKey, "9300", specPath, reportPath);
        Assert.Equal(1, result.ExitCode);
        Assert.Equal("", result.StandardError);
        Assert.Contains("## Gate `light_off_gap` - FAIL\n", result.StandardOutput, StringComparison.Ordinal);
        Assert.Contains("ab_min_fraction", result.StandardOutput, StringComparison.Ordinal);
        Assert.Contains("## Gate `top_speed_sea_level` - FAIL\n", result.StandardOutput, StringComparison.Ordinal);
        Assert.Contains("|Ps| <= 0.0000 - FAIL\n", result.StandardOutput, StringComparison.Ordinal);
        Assert.Equal(Encoding.UTF8.GetBytes(result.StandardOutput), File.ReadAllBytes(reportPath));
    }

    private readonly record struct CliResult(int ExitCode, string StandardOutput, string StandardError);

    private static int CountOccurrences(string text, string value)
    {
        int count = 0;
        int index = 0;
        while ((index = text.IndexOf(value, index, StringComparison.Ordinal)) >= 0)
        {
            count++;
            index += value.Length;
        }

        return count;
    }

    private static CliResult RunCli(params string[] arguments)
    {
        var start = new ProcessStartInfo("dotnet")
        {
            UseShellExecute = false,
            CreateNoWindow = true,
            RedirectStandardOutput = true,
            RedirectStandardError = true,
            StandardOutputEncoding = Encoding.UTF8,
            StandardErrorEncoding = Encoding.UTF8,
        };
        start.ArgumentList.Add(typeof(ConfigBaker).Assembly.Location);
        foreach (string argument in arguments)
        {
            start.ArgumentList.Add(argument);
        }

        using Process process = Process.Start(start) ?? throw new InvalidOperationException("Could not start the SimCli process.");
        Task<string> error = process.StandardError.ReadToEndAsync();
        string output = process.StandardOutput.ReadToEnd();
        process.WaitForExit();
        return new CliResult(process.ExitCode, output, error.GetAwaiter().GetResult());
    }

    private string WriteSpec(string name, string yaml)
    {
        string path = Path.Combine(scratch, name);
        File.WriteAllText(path, yaml, new UTF8Encoding(encoderShouldEmitUTF8Identifier: false));
        return path;
    }

    private static string? FindRepositoryRoot()
    {
        DirectoryInfo? directory = new(AppContext.BaseDirectory);
        for (int depth = 0; depth < 12 && directory is not null; depth++, directory = directory.Parent)
        {
            if (Directory.Exists(Path.Combine(directory.FullName, "calibration", "f16a_supersonic")))
            {
                return directory.FullName;
            }
        }

        return null;
    }
}
