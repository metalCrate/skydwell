using System;
using System.IO;
using SimCli;
using SimCore;
using SimCore.Contracts;
using Xunit;

namespace SimTests;

public sealed class R74M2ConfigTests
{
    private const string R74M2Key = "ordnance/r74m2.simdef";

    [Fact]
    public void R74M2BallparkConfigBakesAsGen4IirOrdnance()
    {
        SimDefSet assets = ConfigBaker.VerifyDirectory(RepoConfigRoot());
        OrdnanceDefinition def = Assert.Contains(R74M2Key, assets.Ordnances);

        Assert.Equal(117.0, def.LaunchMassKg);
        Assert.Equal(89.0, def.DryMassKg, 12);
        Assert.Equal(0.36, def.AxialInertiaKgM2, 12);
        Assert.Equal(72.0, def.TransverseInertiaKgM2, 12);
        Assert.Equal(0.0227, def.ReferenceAreaM2, 12);
        Assert.Equal(3.10, def.ReferenceLengthM, 12);
        Assert.Equal(40.0, def.MaxBatteryS, 12);
        Assert.Equal(1.0, def.CxK, 12);
        Assert.Equal(0.25, def.DistFromCmToStabM, 12);
        Assert.Equal(0.12, def.WdK.X, 12);
        Assert.Equal(0.25, def.WdK.Y, 12);
        Assert.Equal(0.25, def.WdK.Z, 12);

        Assert.Equal(0.38, def.EvaluateCd(0.0), 12);
        Assert.Equal(0.40, def.EvaluateCd(0.5), 12);
        Assert.Equal(0.46, def.EvaluateCd(0.8), 12);
        Assert.Equal(0.78, def.EvaluateCd(1.0), 12);
        Assert.Equal(0.98, def.EvaluateCd(1.15), 12);
        Assert.Equal(0.82, def.EvaluateCd(1.5), 12);
        Assert.Equal(0.68, def.EvaluateCd(2.0), 12);
        Assert.Equal(0.59, def.EvaluateCd(2.5), 12);
        Assert.Equal(0.52, def.EvaluateCd(3.0), 12);
        Assert.Equal(0.45, def.EvaluateCd(4.0), 12);

        // Verify linear interpolation between breakpoints and high-Mach clamping.
        Assert.Equal(0.75, def.EvaluateCd(1.75), 12);
        Assert.Equal(0.45, def.EvaluateCd(5.0), 12);

        // Guard against unphysical supersonic drag walls: Cd0 peaks transonically
        // and decreases monotonically across the supersonic wave-drag regime.
        Assert.True(def.EvaluateCd(1.15) > def.EvaluateCd(0.8));
        Assert.True(def.EvaluateCd(1.5) < def.EvaluateCd(1.15));
        Assert.True(def.EvaluateCd(2.0) < def.EvaluateCd(1.5));
        Assert.True(def.EvaluateCd(2.5) < def.EvaluateCd(2.0));
        Assert.True(def.EvaluateCd(3.0) < def.EvaluateCd(2.5));
        Assert.True(def.EvaluateCd(4.0) < def.EvaluateCd(3.0));

        Assert.Equal(1, def.MotorStages.Length);
        OrdnanceMotorStage stage = def.MotorStages[0];
        Assert.Equal(0.0, stage.DelayS, 12);
        Assert.Equal(6.5, stage.BurnTimeS, 12);
        Assert.Equal(28.0, stage.PropellantMassKg, 12);
        Assert.Equal(9900.0, stage.SeaLevelThrustN, 12);
        Assert.Equal(10500.0, stage.VacuumThrustN, 12);

        double vacuumIspS = stage.VacuumThrustN * stage.BurnTimeS / (stage.PropellantMassKg * 9.80665);
        double seaLevelIspS = stage.SeaLevelThrustN * stage.BurnTimeS / (stage.PropellantMassKg * 9.80665);
        Assert.InRange(vacuumIspS, 230.0, 260.0);
        Assert.InRange(seaLevelIspS, 220.0, 245.0);
        Assert.Equal(9900.0, def.EvaluateThrustN(1.0, 101325.0), 6);
        Assert.Equal(10500.0, def.EvaluateThrustN(1.0, 0.0), 6);

        Assert.Equal(OrdnanceSeekerKind.IrGen4Iir, def.SeekerKind);
        Assert.Null(def.SarhSeeker);
        IrSeekerSpec seeker = Assert.IsType<IrSeekerSpec>(def.IrSeeker);
        Assert.Equal(IrSeekerKind.Gen4Iir, seeker.Kind);
        Assert.Equal(IrSeekerMode.ImagingFpa, seeker.PreferredMode);
        Assert.Equal(IirCapabilityPresets.AdvancedMultiBlobDualBand, seeker.IirCapabilityFlags);
        Assert.True(seeker.IirCapabilityFlags.HasFlag(IirCapabilityFlags.MultiBlobPersistence));
        Assert.True(seeker.IirCapabilityFlags.HasFlag(IirCapabilityFlags.InsTerminalCoast));
        Assert.True(seeker.IirCapabilityFlags.HasFlag(IirCapabilityFlags.DualBandSpectralGate));
        Assert.Equal(60.0, seeker.FpaUpdateHz, 12);
        Assert.Equal(1.3089969389957472, seeker.GimbalLimitRad, 12);
        Assert.Equal(1.0471975511965976, seeker.MaxSlewRateRadps, 12);
        Assert.Equal(0.0305432619099008, seeker.ScanFovRad, 12);
        Assert.Equal(2.0 * seeker.ScanFovRad / 64.0, seeker.IfovRad, 12);
        Assert.Equal(0.0, seeker.CoolantDurationS, 12);
        Assert.Equal(2.4e-8, seeker.NoiseEquivalentIrradianceWm2, 15);
        Assert.Equal(6.0, seeker.AcquisitionSnrThreshold, 12);
        Assert.Equal(3.0, seeker.TrackSnrThreshold, 12);

        string yamlPath = Path.Combine(RepoConfigRoot(), "ordnance", "r74m2.yaml");
        string yamlText = File.ReadAllText(yamlPath);
        Assert.Contains("midcourse_datalink: false", yamlText, StringComparison.Ordinal);
        Assert.DoesNotContain("midcourse_datalink: true", yamlText, StringComparison.Ordinal);
        Assert.Throws<InvalidDataException>(() => ConfigBaker.Bake(
            yamlText.Replace("midcourse_datalink: false", "midcourse_datalink: true", StringComparison.Ordinal)));

        OrdnanceGuidanceDefinition guidance = Assert.IsType<OrdnanceGuidanceDefinition>(def.Guidance);
        Assert.Equal(0.0, guidance.MidcourseHz, 12);
        Assert.Equal(60.0, guidance.TerminalHz, 12);
        Assert.Equal(4.0, guidance.PnGain, 12);
        Assert.Equal(24.0, guidance.CnAlphaPerRad, 12);
        Assert.Equal(10.0, guidance.CnMax, 12);
        Assert.Equal(0.08, guidance.InducedDragK, 12);
        Assert.Equal(0.18, guidance.TvcMaxRad, 12);
        Assert.Equal(60.0 * 9.80665, guidance.MaxAccelMps2, 12);
        Assert.Equal(40.0 * Math.PI / 180.0, guidance.MaxAoaRad, 12);
        Assert.Equal(75.0 * Math.PI / 180.0, guidance.HandoffConeRad, 12);
        Assert.Equal(OrdnanceNavigationSuite.Ins, guidance.NavigationSuite);
        Assert.Equal(OrdnanceGuidanceLaw.AngleOnlyPn, guidance.GuidanceLaw);
        Assert.Equal(OrdnanceHandoffMode.LoblFovOnly, guidance.HandoffMode);
        Assert.Equal(GuidanceComputerKind.DigitalHybridGnc, guidance.GuidanceComputerKind);
        Assert.Equal(ClosingSpeedSource.InsOrOpticalExpansion, guidance.ClosingSpeedSource);
        Assert.Equal(700.0, guidance.NominalClosingSpeedMps, 12);
        Assert.True(guidance.InstalledNavSensors.HasFlag(NavSensorMask.RollRateDamper));
        Assert.True(guidance.InstalledNavSensors.HasFlag(NavSensorMask.ImuIns));
        Assert.True(guidance.InstalledNavSensors.HasFlag(NavSensorMask.VerticalReference));
        Assert.False(guidance.InstalledNavSensors.HasFlag(NavSensorMask.Gnss));
    }

    [Fact]
    public void R74M2PhysicalMotorAndDragScalePeakMachWithAltitude()
    {
        SimDefSet assets = ConfigBaker.VerifyDirectory(RepoConfigRoot());

        // With a physical supersonic drag curve and ~248.6 s vac / ~234.4 s SL composite solid Isp,
        // peak Mach naturally rises with altitude as dynamic pressure drops (~M 2.13 SL, ~M 2.55 mid, ~M 3.19 high).
        (double lowLaunchMach, double lowPeakMps, double lowPeakMach) = PeakKinematics(assets, 100.0, 290.0);
        Assert.True(lowPeakMach > lowLaunchMach);
        Assert.InRange(lowPeakMach, 2.0, 2.3);
        Assert.InRange(lowPeakMps, 680.0, 780.0);

        (double midLaunchMach, double midPeakMps, double midPeakMach) = PeakKinematics(assets, 5000.0, 300.0);
        Assert.True(midPeakMach > midLaunchMach);
        Assert.InRange(midPeakMach, 2.45, 2.8);
        Assert.InRange(midPeakMps, 780.0, 880.0);

        (double highLaunchMach, double highPeakMps, double highPeakMach) = PeakKinematics(assets, 11100.0, 355.0);
        Assert.True(highPeakMach > highLaunchMach);
        Assert.InRange(highPeakMach, 3.0, 3.4);
        Assert.InRange(highPeakMps, 880.0, 1000.0);

        Assert.True(midPeakMach > lowPeakMach);
        Assert.True(highPeakMach > midPeakMach);
    }

    // Flows through StepGuided with no active track: gravity pulls -Z while the rate-damper holds
    // pitch attitude near horizontal, so speed includes a small induced-AoA/vertical-velocity contribution.
    private static (double LaunchMach, double PeakSpeedMps, double PeakMach) PeakKinematics(
        SimDefSet assets,
        double altitudeM,
        double launchSpeedMps)
    {
        AtmosphereService atmosphere = assets.Atmospheres["standard-atmosphere.simdef"];
        var initial = new OrdnanceState(
            new Vec3d(0, 0, altitudeM),
            new Vec3d(launchSpeedMps, 0, 0),
            new Quatd(0, 0, 0, 1),
            default,
            0.0);
        SimWorld world = SimWorld.CreateOrdnance(
            1.0 / 120.0, 1UL, 16, 16, assets, R74M2Key, "standard-atmosphere.simdef", in initial);
        double peakSpeed = launchSpeedMps;
        double initialSound = atmosphere.Sample(initial.PositionM, 0.0).SpeedOfSoundMps;
        double launchMach = launchSpeedMps / initialSound;
        double peakMach = launchMach;
        for (int tick = 0; tick < 10 * 120; tick++)
        {
            SimWorld.AdvanceSteps(ref world, default, 1, 1.0 / 120.0);
            double speed = Math.Sqrt(
                (world.OrdnanceState.VelocityMps.X * world.OrdnanceState.VelocityMps.X) +
                (world.OrdnanceState.VelocityMps.Y * world.OrdnanceState.VelocityMps.Y) +
                (world.OrdnanceState.VelocityMps.Z * world.OrdnanceState.VelocityMps.Z));
            double sound = atmosphere.Sample(world.OrdnanceState.PositionM, world.OrdnanceState.FlightTimeS)
                .SpeedOfSoundMps;
            peakSpeed = Math.Max(peakSpeed, speed);
            peakMach = Math.Max(peakMach, speed / sound);
        }

        return (launchMach, peakSpeed, peakMach);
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
