using System;
using System.Collections.Generic;
using System.IO;
using SimCli;
using SimCore;
using SimCore.Contracts;
using Xunit;

namespace SimTests;

public sealed class OrdnancePhysicsLintTests
{
    [Fact]
    public void RepoConfigsOnlyFlagKnownLegacySarhMotorIsp()
    {
        SimDefSet assets = ConfigBaker.VerifyDirectory(RepoConfigRoot());
        IReadOnlyList<string> warnings = OrdnancePhysicsLint.CollectWarnings(assets);

        // r74m2 and arh-missile are clean; the frozen Cold War SARH reference pack has a
        // pre-existing 134.2 s vacuum Isp motor stage that is intentionally left untouched.
        Assert.DoesNotContain(warnings, w => w.Contains("ordnance/r74m2.simdef", StringComparison.Ordinal));
        Assert.DoesNotContain(warnings, w => w.Contains("reference/modern/arh-missile.simdef", StringComparison.Ordinal));
        string warning = Assert.Single(warnings);
        Assert.Contains("reference/cold-war/sarh-missile.simdef", warning, StringComparison.Ordinal);
        Assert.Contains("vacuum Isp", warning, StringComparison.Ordinal);
    }

    [Fact]
    public void DetectsSupersonicDragWallAndHighEffectiveCd()
    {
        OrdnanceDefinition wallDef = CreateOrdnance(
            cxK: 1.4,
            cdBreakpoints:
            [
                new(0.0, 0.33),
                new(0.8, 0.39),
                new(1.15, 0.80),
                new(2.0, 0.80),
                new(2.5, 1.15),
                new(3.0, 2.50),
                new(4.0, 2.75),
            ],
            burnTimeS: 6.5,
            propellantKg: 28.0,
            seaLevelThrustN: 9900.0,
            vacuumThrustN: 10500.0);

        SimDefSet set = Wrap("ordnance/drag-wall.simdef", wallDef);
        IReadOnlyList<string> warnings = OrdnancePhysicsLint.CollectWarnings(set);

        Assert.Contains(warnings, w => w.Contains("ordnance/drag-wall.simdef", StringComparison.Ordinal) && w.Contains("drag wall", StringComparison.Ordinal));
        Assert.Contains(warnings, w => w.Contains("ordnance/drag-wall.simdef", StringComparison.Ordinal) && w.Contains("magnitude", StringComparison.Ordinal));
    }

    [Fact]
    public void AllowsSmallWindTunnelBumpWithoutFalsePositive()
    {
        OrdnanceDefinition def = CreateOrdnance(
            cxK: 1.0,
            cdBreakpoints:
            [
                new(0.0, 0.35),
                new(1.15, 0.90),
                new(2.0, 0.72),
                new(2.5, 1.05), // 1.17x transonic peak (under 1.25x) and < 2.0
                new(3.0, 0.65),
                new(4.0, 0.50),
            ],
            burnTimeS: 6.5,
            propellantKg: 28.0,
            seaLevelThrustN: 9900.0,
            vacuumThrustN: 10500.0);

        Assert.Empty(OrdnancePhysicsLint.CollectWarnings(Wrap("ordnance/mild-bump.simdef", def)));
    }

    [Theory]
    [InlineData(5000.0)]  // ~118.4 s (< 150 s)
    [InlineData(15000.0)] // ~355.1 s (> 300 s)
    public void FlagsOutOfBandMotorVacuumIsp(double vacuumThrustN)
    {
        OrdnanceDefinition def = CreateOrdnance(
            cxK: 1.0,
            cdBreakpoints: [new(0.0, 0.35), new(1.15, 0.90), new(3.0, 0.55)],
            burnTimeS: 6.5,
            propellantKg: 28.0,
            seaLevelThrustN: vacuumThrustN * 0.94,
            vacuumThrustN: vacuumThrustN);

        IReadOnlyList<string> warnings = OrdnancePhysicsLint.CollectWarnings(Wrap("ordnance/bad-isp.simdef", def));
        Assert.Single(warnings);
        Assert.Contains("vacuum Isp", warnings[0], StringComparison.Ordinal);
    }

    private static OrdnanceDefinition CreateOrdnance(
        double cxK,
        OrdnanceDragPoint[] cdBreakpoints,
        double burnTimeS,
        double propellantKg,
        double seaLevelThrustN,
        double vacuumThrustN)
    {
        return new OrdnanceDefinition(
            launchMassKg: 117.0,
            axialInertiaKgM2: 0.36,
            transverseInertiaKgM2: 72.0,
            referenceAreaM2: 0.0227,
            referenceLengthM: 3.10,
            cxK: cxK,
            distFromCmToStabM: 0.25,
            wdK: new Vec3d(0.12, 0.25, 0.25),
            dragCurve: cdBreakpoints,
            motorStages: [new OrdnanceMotorStage(0.0, burnTimeS, propellantKg, seaLevelThrustN, vacuumThrustN)]);
    }

    private static SimDefSet Wrap(string key, OrdnanceDefinition def)
    {
        return new SimDefSet(
            atmospheres: new Dictionary<string, AtmosphereService>(),
            terrains: new Dictionary<string, PlanarTerrainService>(),
            airframes: new Dictionary<string, AirframeDefinition>(),
            ordnances: new Dictionary<string, OrdnanceDefinition>(StringComparer.Ordinal) { [key] = def },
            ballistics: new Dictionary<string, BallisticDefinition>(),
            dlzTables: new Dictionary<string, DlzTable>(),
            radars: new Dictionary<string, RadarDefinition>(),
            rwrs: new Dictionary<string, RwrDefinition>(),
            ewPods: new Dictionary<string, EwPodDefinition>(),
            dircms: new Dictionary<string, DircmSpec>(),
            configSetHash: 0UL);
    }

    private static string RepoConfigRoot()
    {
        foreach (string start in new[] { AppContext.BaseDirectory, Directory.GetCurrentDirectory() })
        {
            for (DirectoryInfo? directory = new(start); directory is not null; directory = directory.Parent)
            {
                string candidate = Path.Combine(directory.FullName, "configs");
                if (File.Exists(Path.Combine(candidate, "ordnance", "r74m2.yaml")))
                {
                    return candidate;
                }
            }
        }

        throw new DirectoryNotFoundException("Could not find configs/ from the test working directory.");
    }
}
