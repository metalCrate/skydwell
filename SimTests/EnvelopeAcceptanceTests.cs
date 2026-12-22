using System;
using System.Collections.Generic;
using System.Diagnostics;
using System.Globalization;
using System.IO;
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
// the passing case uses the real B2 generated asset with bands far wider than any plausible calibration, and the
// failing case tightens two bands on the same spec. A final test runs the committed envelope spec when present.
public sealed class EnvelopeAcceptanceTests : IClassFixture<EnvelopeAcceptancePackFixture>
{
    private const string AirframeKey = "f16a_supersonic.simdef";
    private const double GrossMassKg = 9300.0;

    private static readonly string[] GateNames =
    [
        "top_speed_sea_level", "top_speed_high", "transonic_energy", "transonic_trim_knots", "sustained_turn",
        "trim_probes", "light_off_gap",
    ];

    // Wide bands with the probe points of the committed acceptance spec, measured Trimmed on the final asset:
    //   level 10 km M0.90 -> dry, level 10 km M1.50 -> AB, level 4.6 km M0.80 -> dry,
    //   turn 4.6 km M0.80 n=3.0 -> dry, turn 4.6 km M0.80 n=7.0 -> AB.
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
  trim_knots: [0.80, 0.85, 0.90, 0.95, 1.00, 1.05, 1.10, 1.15, 1.20, 1.25]
  max_trim_residual: 1.0e-8
sustained_turn:
  altitude_m: 4600.0
  max_load_factor: 9.0
  turn_rate_deg_s_min: 0.0
  turn_rate_deg_s_max: 90.0
trim_sanity:
  max_residual: 1.0e-8
  level_probes:
    - { altitude_m: 10000.0, mach: 0.90, branch: dry }
    - { altitude_m: 10000.0, mach: 1.50, branch: ab }
    - { altitude_m: 4600.0, mach: 0.80, branch: dry }
  turn_probes:
    - { altitude_m: 4600.0, mach: 0.80, load_factor: 3.0, branch: dry }
    - { altitude_m: 4600.0, mach: 0.80, load_factor: 7.0, branch: ab }
  gap_probe: { altitude_m: 10000.0, mach: 1.00 }
""";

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

        // Every sample and probe table is present: 31 transonic rows, knot rows, turn evidence, 5 trim probes and
        // the 6 light-off-gap boundary rows.
        Assert.Contains("| 0 | 0.900 |", report, StringComparison.Ordinal);
        Assert.Contains("| 30 | 1.200 |", report, StringComparison.Ordinal);
        Assert.Contains("- samples passing: 31/31\n", report, StringComparison.Ordinal);
        Assert.Contains("- measured minimum Ps m/s:", report, StringComparison.Ordinal);
        Assert.Contains("- transonic acceleration time (energy-height trapezoid, Mach 0.900 -> 1.200, g = 9.80665 m/s2):", report, StringComparison.Ordinal);
        Assert.Contains("| Mach | source | status | branch | throttle | required N | delivered N | residual |", report, StringComparison.Ordinal);
        Assert.Contains("- knots passing: ", report, StringComparison.Ordinal);
        Assert.Contains("- turn rate deg/s:", report, StringComparison.Ordinal);
        Assert.Contains("- load factor (1/cos bank):", report, StringComparison.Ordinal);
        Assert.Contains("- legacy uncapped BestSustainedTurn(altitude) diagnostic (not gated):", report, StringComparison.Ordinal);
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
        // Narrow the sea-level Mach band above the measured top speed and lift the sustained-turn band above the
        // measured rate. No other band changes, so exactly these two gates fail on the wide-band fixture.
        string text = WideText
            .Replace("mach_min: 0.5\n    mach_max: 3.0\n    q_kpa_min: 0.0",
                "mach_min: 2.5\n    mach_max: 3.0\n    q_kpa_min: 0.0", StringComparison.Ordinal)
            .Replace("turn_rate_deg_s_min: 0.0", "turn_rate_deg_s_min: 30.0", StringComparison.Ordinal)
            .Replace("turn_rate_deg_s_max: 90.0", "turn_rate_deg_s_max: 31.0", StringComparison.Ordinal);
        Assert.NotEqual(WideText, text);
        string spec = WriteSpec("narrow.yaml", text);
        string reportPath = Path.Combine(scratch, "fail-report.md");
        CliResult result = RunCli("envelope", packs.PacksDirectory, AirframeKey, "9300", spec, reportPath);
        Assert.Equal(1, result.ExitCode);
        Assert.Equal("", result.StandardError);
        string report = result.StandardOutput;

        // The complete report is still printed; only the acceptance verdict and the two gates change.
        Assert.StartsWith("# Envelope acceptance report\n", report, StringComparison.Ordinal);
        Assert.EndsWith("acceptance: FAIL (gates: top_speed_sea_level, sustained_turn)\n", report, StringComparison.Ordinal);
        Assert.Contains("## Gate `top_speed_sea_level` - FAIL\n", report, StringComparison.Ordinal);
        Assert.Contains("## Gate `sustained_turn` - FAIL\n", report, StringComparison.Ordinal);
        Assert.Contains("| `top_speed_sea_level` | FAIL |", report, StringComparison.Ordinal);
        Assert.Contains("| `sustained_turn` | FAIL |", report, StringComparison.Ordinal);
        foreach (string gate in new[] { "top_speed_high", "transonic_energy", "transonic_trim_knots", "trim_probes", "light_off_gap" })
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

        // A FAIL run still writes its report file, byte-identical to stdout, and repeating it is deterministic.
        byte[] fileBytes = File.ReadAllBytes(reportPath);
        Assert.True(fileBytes.AsSpan().SequenceEqual(Encoding.UTF8.GetBytes(report)),
            "failing report file bytes must equal the stdout report as UTF-8 without BOM");
        CliResult repeat = RunCli("envelope", packs.PacksDirectory, AirframeKey, "9300", spec);
        Assert.Equal(1, repeat.ExitCode);
        Assert.Equal(report, repeat.StandardOutput);
    }

    public static IEnumerable<object[]> MalformedSpecs()
    {
        string wide = WideText;
        yield return ["unknown-root-key", wide + "\nextra_section: 1\n"];
        yield return ["unknown-probe-key", wide.Replace("mach: 0.90, branch: dry }", "mach: 0.90, branch: dry, extra: 1 }", StringComparison.Ordinal)];
        yield return ["unknown-sustained-turn-key", wide.Replace("  turn_rate_deg_s_max: 90.0\n", "  turn_rate_deg_s_max: 90.0\n  extra: 1\n", StringComparison.Ordinal)];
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
        yield return ["sustained-cap-above-declared-max", wide.Replace("  max_load_factor: 9.0\n", "  max_load_factor: 10.0\n", StringComparison.Ordinal)];
        yield return ["yaml-syntax-error", wide.Replace("schema_version: 1\n", "schema_version: [1\n", StringComparison.Ordinal)];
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

    // Runs the committed calibration/f16a_supersonic/envelope-acceptance.yaml against the committed generated asset
    // when the spec has been authored. This is the real acceptance gate; the wide-band tests above cover the runner
    // plumbing independently of calibration.
    [Fact]
    public void CommittedEnvelopeSpecPassesOnTheGeneratedAssetWhenPresent()
    {
        string? repository = FindRepositoryRoot();
        if (repository is null)
        {
            return;
        }

        string specPath = Path.Combine(repository, "calibration", "f16a_supersonic", "envelope-acceptance.yaml");
        if (!File.Exists(specPath))
        {
            return;
        }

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

    private readonly record struct CliResult(int ExitCode, string StandardOutput, string StandardError);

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
